using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Hosting.Vulkan;
using Gubb.Hosting.Win32;
using Gubb.Proofs.Shared;
using Gubb.Ui;

namespace Gubb.Proofs.Win32;

internal static class Win32ChildVulkanProof
{
    internal static int Run(bool showDiagnostics = false)
    {
        UiContext? context = null;
        UiRoot? root = null;
        UiWindow? window = null;
        Win32NativeChildAttachment? attachment = null;
        Win32ChildVulkanWorker? worker = null;
        UiFrameCapture? capture = null;
        IDisposable? closeShortcut = null;
        bool workerConstructionStarted = false;
        bool contextMustBeRetained = false;
        bool windowClosed = false;
        int exitCode = 0;
        int stopRequested = 0;
        int completionObserved = 0;
        Exception? failure = null;

        try
        {
            var sample = new Win32ChildVulkanSample();
            root = sample.Root;
            context = Win32Hosting.CreateNativeChildContext(VulkanHosting.CreateRendering(), new UiContextOptions());
            window = context.OpenWindow(UiContent.Manual(root, sample.Layout),
                new UiWindowOptions("Gubb Vulkan Child Surface", 800, 560, Frame: UiFrameMode.Native)
                { ShowDiagnostics = showDiagnostics });
            capture = window.BeginFrameCapture();
            Console.WriteLine($"Win32 child Vulkan proof started on owner thread {Environment.CurrentManagedThreadId}.");

            void RequestWorkerStop()
            {
                Interlocked.Exchange(ref stopRequested, 1);
                worker?.StopAsync();
            }

            attachment = Win32NativeChildAttachment.Attach(context, window, sample.ChildBounds,
                geometry =>
                {
                    sample.ReportGeometry(geometry);
                    if (worker is not null && Volatile.Read(ref completionObserved) == 0)
                        worker.Update(checked((uint)geometry.PixelWidth), checked((uint)geometry.PixelHeight),
                            geometry.IsDrawable, sample.IsPaused);
                }, RequestWorkerStop);

            workerConstructionStarted = true;
            worker = new Win32ChildVulkanWorker(attachment.HInstance, attachment.Hwnd);
            worker.Update(checked((uint)attachment.Geometry.PixelWidth), checked((uint)attachment.Geometry.PixelHeight),
                attachment.Geometry.IsDrawable, sample.IsPaused);

            sample.PauseChanged += (_, _) =>
            {
                Win32NativeChildGeometry geometry = attachment.Geometry;
                worker.Update(checked((uint)geometry.PixelWidth), checked((uint)geometry.PixelHeight),
                    geometry.IsDrawable, sample.IsPaused);
            };

            UiPostHandle posts = window.Posts;
            _ = ObserveCompletion(worker.Completion, posts, result =>
            {
                Interlocked.Exchange(ref completionObserved, 1);
                Console.WriteLine($"Child Vulkan receipt: state={result.State}; presents={result.SuccessfulPresents}; {result.Diagnostic}");
                if (result.State == ChildVulkanStopState.SafeToDestroyNativeChild)
                {
                    bool spontaneous = Volatile.Read(ref stopRequested) == 0;
                    attachment.CompleteRetirement();
                    Console.WriteLine("The child HWND was destroyed after worker retirement.");
                    if (spontaneous && window.State == UiWindowState.Open) window.RequestClose();
                    if (!string.IsNullOrWhiteSpace(result.Diagnostic))
                    {
                        Console.Error.WriteLine($"Child Vulkan worker exited with a safely retired error: {result.Diagnostic}");
                        exitCode = 1;
                    }
                }
                else
                {
                    contextMustBeRetained = true;
                    attachment.RetainIfNotRetired(new InvalidOperationException(result.Diagnostic));
                }
            });

            closeShortcut = Gubb.Shortcuts.Hotkeys.Register(window,
                new(Gubb.Shortcuts.Hotkey.F12), window.RequestClose);
            window.Closed += (_, _) =>
            {
                windowClosed = true;
                closeShortcut?.Dispose();
                closeShortcut = null;
                if (capture is not null)
                {
                    UiFrameCaptureSummary summary = capture.Summary;
                    Console.WriteLine($"Parent draw receipt: successful={summary.SuccessfulHostDraws}; retries={summary.HostDrawRetries}; " +
                        $"renderer draws={summary.RendererMetricsDraws}; elapsed={summary.Elapsed.TotalSeconds:0.##}s.");
                }
            };

            context.Run();
        }
        catch (Exception error)
        {
            failure = error;
            Console.Error.WriteLine(error);
            if (workerConstructionStarted && attachment is not null)
            {
                try { worker?.StopAsync(); }
                catch (Exception stopError) { failure = new AggregateException(error, stopError); }
                attachment.RetainIfNotRetired(failure);
                contextMustBeRetained = true;
            }
            exitCode = 1;
        }
        finally
        {
            closeShortcut?.Dispose();
            if (!contextMustBeRetained)
            {
                if (attachment is not null && !workerConstructionStarted)
                    attachment.CompleteRetirement();
                try { context?.Dispose(); }
                catch (Exception disposeError)
                {
                    if (failure is null) Console.Error.WriteLine(disposeError);
                    else Console.Error.WriteLine(new AggregateException(failure, disposeError));
                    exitCode = 1;
                }
                if (windowClosed || window is null)
                {
                    try { root?.Dispose(); }
                    catch (Exception rootError)
                    {
                        Console.Error.WriteLine(rootError);
                        exitCode = 1;
                    }
                }
            }
        }
        return exitCode;
    }

    private static async Task ObserveCompletion(Task<ChildVulkanStopResult> completion, UiPostHandle posts,
        Action<ChildVulkanStopResult> completed)
    {
        ChildVulkanStopResult result;
        try { result = await completion.ConfigureAwait(false); }
        catch (Exception error)
        {
            result = new(ChildVulkanStopState.RetainedUnknown, error.ToString(), 0);
        }

        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (posts.TryPost(() => completed(result))) return;
            await Task.Delay(25).ConfigureAwait(false);
        }

        Console.Error.WriteLine("The UI wake failed after bounded retries; the child remains attached and forced parent close retains its native owners.");
    }
}

internal sealed class Win32ChildVulkanSample
{
    private readonly Button _pause = new("Pause");
    private readonly Label _status = new() { Text = "Vulkan child surface idle. Use Pause to stop and resume presents." };

    internal UiRoot Root { get; } = new();
    internal bool IsPaused { get; private set; }
    internal event EventHandler? PauseChanged;

    internal Win32ChildVulkanSample()
    {
        _pause.Click += (_, _) => TogglePause();
        Root.AddChild(_pause);
        Root.AddChild(_status);
    }

    internal void TogglePause()
    {
        IsPaused = !IsPaused;
        _pause.Caption = IsPaused ? "Resume" : "Pause";
        _status.Text = IsPaused ? "Child Vulkan presentation paused." : "Child Vulkan presentation resumed.";
        PauseChanged?.Invoke(this, EventArgs.Empty);
    }

    internal IReadOnlyList<ControlPlacement> Layout(LogicalBounds viewport)
    {
        const double margin = 20;
        return
        [
            new ControlPlacement(_pause, new LogicalBounds(margin, margin, 130, 38)),
            new ControlPlacement(_status, new LogicalBounds(margin + 150, margin, Math.Max(0, viewport.Width - margin * 2 - 150), 38))
        ];
    }

    internal LogicalBounds ChildBounds(LogicalBounds viewport)
    {
        const double margin = 20;
        return new LogicalBounds(margin, 76, Math.Max(0, viewport.Width - margin * 2), Math.Max(0, viewport.Height - 96));
    }

    internal void ReportGeometry(Win32NativeChildGeometry geometry) =>
        Console.WriteLine($"Child geometry: logical={geometry.Bounds.Width:0.#}x{geometry.Bounds.Height:0.#}; " +
            $"pixels={geometry.PixelWidth}x{geometry.PixelHeight}; scale={geometry.Scale:0.###}; drawable={geometry.IsDrawable}.");
}
