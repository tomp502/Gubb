using System.ComponentModel;
using Gubb.Assets;
using Gubb.Controls;
using Gubb.Hosting;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class WindowPostQueueContractTests
{
    private const string OnePixelPng = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+/nWQAAAAASUVORK5CYII=";

    [Test]
    public void PostsDrainFifoInSixteenCallbackBatchesAndRewakeForRemainder()
    {
        int wakeCount = 0;
        var queue = new WindowPostQueue(() => { wakeCount++; return true; });
        var executed = new List<int>();
        for (int value = 0; value < 20; value++)
        {
            int captured = value;
            Assert.That(queue.TryPost(() => executed.Add(captured)), Is.True);
        }
        Assert.That(wakeCount, Is.EqualTo(1));

        queue.AcknowledgeWake(() => queue.RunBatch(callback => callback()));
        Assert.That(executed, Is.EqualTo(Enumerable.Range(0, 16)));
        Assert.That(queue.HasPending, Is.True);
        Assert.That(wakeCount, Is.EqualTo(2));

        queue.AcknowledgeWake(() => queue.RunBatch(callback => callback()));
        Assert.That(executed, Is.EqualTo(Enumerable.Range(0, 20)));
        Assert.That(queue.HasPending, Is.False);
        Assert.That(wakeCount, Is.EqualTo(2));
    }

    [Test]
    public void ReentrantPostWaitsForNextBatchAndUsesItsOwnWake()
    {
        int wakeCount = 0;
        var queue = new WindowPostQueue(() => { wakeCount++; return true; });
        var executed = new List<int>();
        queue.TryPost(() =>
        {
            executed.Add(1);
            Assert.That(queue.TryPost(() => executed.Add(2)), Is.True);
        });

        queue.AcknowledgeWake(() => queue.RunBatch(callback => callback()));
        Assert.That(executed, Is.EqualTo(new[] { 1 }));
        Assert.That(wakeCount, Is.EqualTo(2));
        queue.AcknowledgeWake(() => queue.RunBatch(callback => callback()));
        Assert.That(executed, Is.EqualTo(new[] { 1, 2 }));
    }

    [Test]
    public void WakeFailureRejectsInitialPostWithoutRetainingCallback()
    {
        var queue = new WindowPostQueue(() => false);
        Assert.That(queue.TryPost(() => Assert.Fail("Rejected post must not run.")), Is.False);
        Assert.That(queue.HasPending, Is.False);
    }

    [Test]
    public void SynchronizationContextPostDistinguishesWakeFailureFromStoppedQueue()
    {
        int wakeCount = 0;
        var queue = new WindowPostQueue(() => ++wakeCount > 1);
        var context = new UiContextSynchronizationContext(queue);
        int callbackCount = 0;

        Assert.Throws<InvalidOperationException>(() => context.Post(_ => callbackCount++, null));
        Assert.That(queue.HasPending, Is.False,
            "A live queue must not retain work when its first native wake fails.");

        context.Post(_ => callbackCount++, null);
        Assert.That(queue.HasPending, Is.True,
            "A later post can use the same live queue after its wake succeeds.");
        queue.AcknowledgeWake(() => queue.RunBatch(callback => callback()));
        Assert.That(callbackCount, Is.EqualTo(1));

        Task<Exception?> send = Task.Run(() =>
        {
            try
            {
                context.Send(_ => callbackCount++, null);
                return null;
            }
            catch (Exception error) { return error; }
        });
        Assert.That(send.Wait(TimeSpan.FromSeconds(2)), Is.True,
            "A worker-thread Send must fail promptly instead of blocking the UI loop.");
        Assert.That(send.GetAwaiter().GetResult(), Is.TypeOf<NotSupportedException>());
        Assert.That(callbackCount, Is.EqualTo(1));

        queue.Stop();
        int wakeCountAtStop = wakeCount;
        Assert.DoesNotThrow(() => context.Post(_ => callbackCount++, null),
            "A late post to a stopped context is discarded without waking native code.");
        Assert.That(wakeCount, Is.EqualTo(wakeCountAtStop));
        Assert.That(callbackCount, Is.EqualTo(1));
    }

    [Test]
    public void ImagePathBindingKeepsNewestPreviewWhenQueuedDeliveryArrivesOutOfOrder()
    {
        using var files = new ImageBindingFiles();
        using var posts = new ImageBindingPosts();
        using var contextScope = new UiSynchronizationContextScope(posts.Context);
        using var image = new Image();
        var model = new ImagePathModel();
        var faults = new List<UiBindingFault>();
        using IDisposable binding = UiBinding.BindImagePathOwned(image, model, "PhotoPath",
            source => source.PhotoPath, () => true, faults.Add);

        model.PhotoPath = files.WorkingPath;
        Action first = posts.CaptureNext();
        model.PhotoPath = files.MissingPath;
        Action failed = posts.CaptureNext();
        model.PhotoPath = files.WorkingPath;
        Action last = posts.CaptureNext();

        last();
        Assert.That(image.Source, Is.Not.Null);
        RasterImage latestPreview = image.Source!;
        failed();
        first();

        Assert.That(image.Source, Is.SameAs(latestPreview));
        Assert.That(faults, Is.Empty, "Stale failed and successful loads must not replace the newest preview or report a fault.");
    }

    [Test]
    public void ImagePathBindingReportsDecodeFaultAndRecoversForCorrectedPath()
    {
        using var files = new ImageBindingFiles();
        using var posts = new ImageBindingPosts();
        using var contextScope = new UiSynchronizationContextScope(posts.Context);
        using var image = new Image();
        var model = new ImagePathModel();
        var faults = new List<UiBindingFault>();
        using IDisposable binding = UiBinding.BindImagePathOwned(image, model, "PhotoPath",
            source => source.PhotoPath, () => true, faults.Add);

        model.PhotoPath = files.MissingPath;
        posts.RunNext();
        Assert.That(faults, Has.Count.EqualTo(1));
        Assert.That(faults[0].Direction, Is.EqualTo(UiBindingFaultDirection.ModelToTarget));
        Assert.That(faults[0].Error, Is.TypeOf<FileNotFoundException>());

        model.PhotoPath = files.WorkingPath;
        posts.RunNext();
        Assert.That(image.Source, Is.TypeOf<RasterImage>());
        Assert.That(faults, Has.Count.EqualTo(1));
    }

    [Test]
    public void ImagePathBindingDropsQueuedPreviewAfterOwnerRemovalOrBindingDisposal()
    {
        using var files = new ImageBindingFiles();
        using var posts = new ImageBindingPosts();
        using var contextScope = new UiSynchronizationContextScope(posts.Context);
        using var image = new Image();
        var model = new ImagePathModel();
        bool ownerCurrent = true;
        using IDisposable binding = UiBinding.BindImagePathOwned(image, model, "PhotoPath",
            source => source.PhotoPath, () => ownerCurrent, null);

        model.PhotoPath = files.WorkingPath;
        posts.WaitForPost();
        ownerCurrent = false;
        posts.Drain();
        Assert.That(image.Source, Is.Null);

        ownerCurrent = true;
        model.PhotoPath = null;
        model.PhotoPath = files.WorkingPath;
        posts.WaitForPost();
        binding.Dispose();
        posts.Drain();
        Assert.That(image.Source, Is.Null);
    }

    [Test]
    public void ImagePathBindingRejectsPlainSynchronizationContext()
    {
        using var image = new Image();
        var model = new ImagePathModel();
        using var contextScope = new UiSynchronizationContextScope(new SynchronizationContext());
        Assert.Throws<InvalidOperationException>(() => UiBinding.BindImagePathOwned(image, model,
            "PhotoPath", source => source.PhotoPath, () => true, null));
    }

    [Test]
    public void CallbackOrContinuationWakeFailureStopsAndClearsQueue()
    {
        int wakeCount = 0;
        var queue = new WindowPostQueue(() => ++wakeCount == 1);
        var executed = new List<int>();
        for (int value = 0; value < 17; value++)
        {
            int captured = value;
            Assert.That(queue.TryPost(() => executed.Add(captured)), Is.True);
        }

        Assert.Throws<InvalidOperationException>(() => queue.AcknowledgeWake(() => queue.RunBatch(callback => callback())));
        Assert.That(executed, Is.EqualTo(Enumerable.Range(0, 16)));
        Assert.That(queue.HasPending, Is.False);
        Assert.That(queue.TryPost(() => Assert.Fail("Stopped queue must reject posts.")), Is.False);

        var failing = new WindowPostQueue(() => true);
        failing.TryPost(() => throw new ApplicationException("callback"));
        failing.TryPost(() => Assert.Fail("Stop must drop queued work."));
        Assert.Throws<ApplicationException>(() => failing.AcknowledgeWake(() => failing.RunBatch(callback => callback())));
        Assert.That(failing.HasPending, Is.False);
        Assert.That(failing.TryPost(() => { }), Is.False);
    }

    internal sealed class ImageBindingPosts : IDisposable
    {
        private readonly ManualResetEventSlim _wake = new();
        private WindowPostQueue Queue { get; }
        internal UiContextSynchronizationContext Context { get; }

        internal ImageBindingPosts()
        {
            Queue = new WindowPostQueue(() =>
            {
                _wake.Set();
                return true;
            });
            Context = new UiContextSynchronizationContext(Queue);
        }

        internal void WaitForPost()
        {
            Assert.That(_wake.Wait(TimeSpan.FromSeconds(5)), Is.True,
                "The image worker did not wake the UI queue within the bounded wait.");
        }

        internal Action CaptureNext()
        {
            WaitForPost();
            Action? captured = null;
            Queue.AcknowledgeWake(() => Queue.RunBatch(callback => captured = callback));
            _wake.Reset();
            return captured ?? throw new InvalidOperationException("The queue did not provide a callback to capture.");
        }

        internal void RunNext() => CaptureNext()();

        internal void Drain()
        {
            Queue.AcknowledgeWake(() => Queue.RunBatch(callback => callback()));
            _wake.Reset();
        }

        public void Dispose()
        {
            Queue.Stop();
            _wake.Dispose();
        }
    }

    private sealed class ImageBindingFiles : IDisposable
    {
        private readonly string _directory = System.IO.Path.Combine(TestContext.CurrentContext.WorkDirectory,
            "image-binding-" + Guid.NewGuid().ToString("N"));

        internal string WorkingPath { get; }
        internal string MissingPath { get; }

        internal ImageBindingFiles()
        {
            Directory.CreateDirectory(_directory);
            WorkingPath = System.IO.Path.Combine(_directory, "working.png");
            MissingPath = System.IO.Path.Combine(_directory, "missing.png");
            File.WriteAllBytes(WorkingPath, Convert.FromBase64String(OnePixelPng));
        }

        public void Dispose() => Directory.Delete(_directory, recursive: true);
    }

    private sealed class ImagePathModel : INotifyPropertyChanged
    {
        private string? _photoPath;
        public event PropertyChangedEventHandler? PropertyChanged;

        internal string? PhotoPath
        {
            get => _photoPath;
            set
            {
                if (_photoPath == value) return;
                _photoPath = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PhotoPath)));
            }
        }
    }
}
