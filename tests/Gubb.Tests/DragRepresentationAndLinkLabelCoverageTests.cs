using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class DragRepresentationCoverageTests
{
    private static readonly LogicalBounds Viewport = new(0, 0, 300, 100);

    [Test]
    public void RepresentationCapturesDetachedButtonAtThresholdAndTracksPointerWithViewportClip()
    {
        using var fixture = new Fixture();
        var prototype = new Button("snapshot caption");
        var placement = new ControlPlacement(prototype, new LogicalBounds(5, 6, 20, 30));
        fixture.DragDrop.RegisterSource(fixture.Source, static () => "payload", fixture.Completions.Add, placement);

        Assert.That(fixture.Coordinator.PointerPressed(10, 10), Is.True);
        fixture.Coordinator.PointerMoved(13, 10);
        Assert.That(fixture.DragDrop.CaptureVisual(Viewport), Is.Null);
        fixture.Coordinator.PointerMoved(14, 10);
        var captured = fixture.DragDrop.CaptureVisual(Viewport);
        Assert.That(captured, Is.Not.Null);
        Assert.That(captured!.Value.Bounds, Is.EqualTo(new LogicalBounds(19, 16, 20, 30)));
        Assert.That(captured.Value.Clip, Is.EqualTo(Viewport));
        Assert.That(captured.Value.Drawing, Is.TypeOf<ButtonDrawing>());
        Assert.That(((ButtonDrawing)captured.Value.Drawing!).Caption, Is.EqualTo("snapshot caption"));

        prototype.Caption = "mutated after capture";
        fixture.Coordinator.PointerMoved(24, 20);
        var moved = fixture.DragDrop.CaptureVisual(Viewport);
        Assert.That(moved!.Value.Bounds, Is.EqualTo(new LogicalBounds(29, 26, 20, 30)));
        Assert.That(((ButtonDrawing)moved.Value.Drawing!).Caption, Is.EqualTo("snapshot caption"));
        fixture.Coordinator.PointerReleased(24, 20);
        Assert.That(fixture.DragDrop.CaptureVisual(Viewport), Is.Null);
        Assert.That(fixture.Completions.Single().Kind, Is.EqualTo(DragCompletionKind.Rejected));
    }

    [Test]
    public void CancellingDragClearsCapturedRepresentationAndCompletesOnce()
    {
        using var fixture = new Fixture();
        var prototype = new Button("drag");
        fixture.DragDrop.RegisterSource(fixture.Source, static () => "payload", fixture.Completions.Add,
            new ControlPlacement(prototype, new LogicalBounds(0, 0, 20, 20)));
        fixture.Coordinator.PointerPressed(10, 10);
        fixture.Coordinator.PointerMoved(14, 10);
        Assert.That(fixture.DragDrop.CaptureVisual(Viewport), Is.Not.Null);

        fixture.DragDrop.Cancel(DragCompletionReason.Cancelled);

        Assert.That(fixture.DragDrop.CaptureVisual(Viewport), Is.Null);
        Assert.That(fixture.Completions, Is.EqualTo([new DragCompletion(DragCompletionKind.Cancelled, DragCompletionReason.Cancelled)]));
        Assert.That(fixture.CaptureReleases, Is.EqualTo(1));
    }

    [Test]
    public void SourceBelowThresholdDispatchesClickWithoutCreatingDragVisual()
    {
        using var fixture = new Fixture();
        int clicks = 0;
        fixture.DragDrop.RegisterSourceWithClick(fixture.Source, static () => "unused", () => clicks++, fixture.Completions.Add);
        fixture.Coordinator.PointerPressed(10, 10);
        fixture.Coordinator.PointerMoved(12, 10);
        Assert.That(fixture.DragDrop.CaptureVisual(Viewport), Is.Null);
        fixture.Coordinator.PointerReleased(12, 10);

        Assert.That(clicks, Is.EqualTo(1));
        Assert.That(fixture.Completions, Is.Empty);
        Assert.That(fixture.CaptureReleases, Is.EqualTo(1));
    }

    [Test]
    public void ExplicitRepresentationRejectsUnsupportedAttachedAndInvalidGeometry()
    {
        using var fixture = new Fixture();
        var unsupported = new LinkLabel("link");
        Assert.That(() => fixture.DragDrop.RegisterSource(fixture.Source, static () => "payload", null,
            new ControlPlacement(unsupported, new LogicalBounds(0, 0, 20, 20))), Throws.TypeOf<NotSupportedException>());

        var attached = new Button("attached");
        fixture.Root.Add(attached);
        Assert.That(() => fixture.DragDrop.RegisterSource(fixture.Source, static () => "payload", null,
            new ControlPlacement(attached, new LogicalBounds(0, 0, 20, 20))), Throws.ArgumentException);

        var zeroSize = new Button("zero");
        Assert.That(() => fixture.DragDrop.RegisterSource(fixture.Source, static () => "payload", null,
            new ControlPlacement(zeroSize, new LogicalBounds(0, 0, 0, 20))), Throws.ArgumentException);
    }

    private sealed class Fixture : IDisposable
    {
        internal UiRoot Root { get; } = new();
        internal Button Source { get; } = new("source");
        internal ControlCoordinator Coordinator { get; }
        internal UiDragDrop DragDrop { get; }
        internal List<DragCompletion> Completions { get; } = [];
        internal int CaptureReleases { get; private set; }

        internal Fixture()
        {
            Root.Add(Source);
            Coordinator = new ControlCoordinator([new(Source, new LogicalBounds(0, 0, 40, 40))], null, static () => { }, Root);
            Coordinator.Update(Viewport);
            DragDrop = new UiDragDrop(Root, Environment.CurrentManagedThreadId,
                () => CaptureReleases++, static _ => { }, static () => { });
            Coordinator.BindDragDrop(DragDrop);
        }

        public void Dispose()
        {
            DragDrop.Close();
            Coordinator.Dispose();
        }
    }
}

[TestFixture]
public sealed class LinkLabelInputCoverageTests
{
    [Test]
    public void PointerPressAndReleaseDispatchesOneLocalClickAndClearsPressedState()
    {
        using var fixture = new Fixture();
        int clicks = 0;
        fixture.Link.Click += (_, _) => clicks++;
        Assert.That(fixture.Coordinator.PointerPressed(5, 5), Is.True);
        Assert.That(fixture.Link.IsPressed, Is.True);
        fixture.Coordinator.PointerReleased(5, 5);
        Assert.That(fixture.Link.IsPressed, Is.False);
        Assert.That(clicks, Is.EqualTo(1));
    }

    [Test]
    public void PointerReleaseOutsideLabelDoesNotDispatchClick()
    {
        using var fixture = new Fixture();
        int clicks = 0; fixture.Link.Click += (_, _) => clicks++;
        fixture.Coordinator.PointerPressed(5, 5);
        fixture.Coordinator.PointerReleased(80, 50);
        Assert.That(clicks, Is.Zero);
        Assert.That(fixture.Link.IsPressed, Is.False);
    }

    [Test]
    public void DisablingLinkDuringPointerCaptureSuppressesClick()
    {
        using var fixture = new Fixture();
        int clicks = 0; fixture.Link.Click += (_, _) => clicks++;
        fixture.Coordinator.PointerPressed(5, 5);
        fixture.Link.IsEnabled = false;
        fixture.Coordinator.PointerReleased(5, 5);
        Assert.That(clicks, Is.Zero);
        Assert.That(fixture.Link.IsPressed, Is.False);
    }

    [Test]
    public void DetachingLinkDuringPointerCaptureSuppressesClick()
    {
        using var fixture = new Fixture();
        int clicks = 0; fixture.Link.Click += (_, _) => clicks++;
        fixture.Coordinator.PointerPressed(5, 5);
        fixture.Root.Remove(fixture.Link);
        fixture.Coordinator.PointerReleased(5, 5);
        Assert.That(clicks, Is.Zero);
        Assert.That(fixture.Link.IsPressed, Is.False);
    }

    [Test]
    public void SpaceActivationDispatchesClickForFocusedLinkLabel()
    {
        using var fixture = new Fixture();
        int clicks = 0; fixture.Link.Click += (_, _) => clicks++;
        fixture.Coordinator.SetKeyboardFocus(true);
        Assert.That(fixture.Coordinator.SetKeyboardTarget(fixture.Link), Is.True);
        fixture.Coordinator.SpacePressed(false);
        Assert.That(fixture.Link.IsPressed, Is.True);
        fixture.Coordinator.SpaceReleased();
        Assert.That(fixture.Link.IsPressed, Is.False);
        Assert.That(clicks, Is.EqualTo(1));
    }

    [Test]
    public void LinkLabelRejectsMultilineAndMalformedUtf16Text()
    {
        Assert.That(() => new LinkLabel("one\ntwo"), Throws.ArgumentException);
        var link = new LinkLabel("valid");
        Assert.That(() => link.Text = "bad\uD800", Throws.ArgumentException);
    }

    private sealed class Fixture : IDisposable
    {
        private static readonly LogicalBounds Viewport = new(0, 0, 120, 40);
        internal UiRoot Root { get; } = new();
        internal LinkLabel Link { get; } = new("Open locally") { IsTabStop = true };
        internal ControlCoordinator Coordinator { get; }

        internal Fixture()
        {
            Root.Add(Link);
            Coordinator = new ControlCoordinator([new(Link, new LogicalBounds(0, 0, 60, 24))], null, static () => { }, Root);
            Coordinator.Update(Viewport);
            Coordinator.SetKeyboardFocus(true);
        }

        public void Dispose() => Coordinator.Dispose();
    }
}
