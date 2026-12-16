using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Hosting;
using Gubb.Hosting.Win32;
using Gubb.Platform.Win32;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class Win32GameWindowClientContractTests
{
    [TestCase(false, true)]
    [TestCase(true, false)]
    public void AccessibilityOffscreenChangeReportsTheUiAutomationProperty(bool oldValue, bool newValue)
    {
        LogicalBounds bounds = new(1, 2, 30, 40);
        var changes = new List<(int Property, object OldValue, object NewValue)>();

        Win32AccessibilitySession.RaiseOffscreenAndBoundsChanges(oldValue, newValue, bounds, bounds,
            (property, oldState, newState) => changes.Add((property, oldState, newState)));

        Assert.That(changes, Has.Count.EqualTo(1));
        Assert.That(changes[0].Property, Is.EqualTo(30022));
        Assert.That(changes[0].OldValue, Is.TypeOf<bool>());
        Assert.That(changes[0].OldValue, Is.EqualTo(oldValue));
        Assert.That(changes[0].NewValue, Is.TypeOf<bool>());
        Assert.That(changes[0].NewValue, Is.EqualTo(newValue));
    }

    [Test]
    public void AccessibilityBoundsChangeReportsExactIndependentScreenRectangles()
    {
        LogicalBounds oldBounds = new(1.25, 2.5, 30.75, 40.125);
        LogicalBounds newBounds = new(5.5, 6.25, 70.125, 80.75);
        var changes = new List<(int Property, object OldValue, object NewValue)>();

        Win32AccessibilitySession.RaiseOffscreenAndBoundsChanges(false, false, oldBounds, newBounds,
            (property, oldState, newState) => changes.Add((property, oldState, newState)));

        Assert.That(changes, Has.Count.EqualTo(1));
        Assert.That(changes[0].Property, Is.EqualTo(30001));
        Assert.That(changes[0].OldValue, Is.TypeOf<double[]>());
        Assert.That(changes[0].NewValue, Is.TypeOf<double[]>());
        Assert.That(changes[0].OldValue, Is.EqualTo(new[] { 1.25, 2.5, 30.75, 40.125 }));
        Assert.That(changes[0].NewValue, Is.EqualTo(new[] { 5.5, 6.25, 70.125, 80.75 }));
        Assert.That(changes[0].OldValue, Is.Not.SameAs(changes[0].NewValue));
    }

    [Test]
    public void AccessibilityOffscreenAndBoundsChangesAreRaisedInOrderAndUnchangedStateRaisesNothing()
    {
        LogicalBounds oldBounds = new(1, 2, 30, 40);
        LogicalBounds newBounds = new(5, 6, 70, 80);
        var changes = new List<(int Property, object OldValue, object NewValue)>();

        Win32AccessibilitySession.RaiseOffscreenAndBoundsChanges(false, true, oldBounds, newBounds,
            (property, oldState, newState) => changes.Add((property, oldState, newState)));

        Assert.That(changes.Select(change => change.Property), Is.EqualTo(new[] { 30022, 30001 }));
        Assert.That(changes[0].OldValue, Is.TypeOf<bool>().And.EqualTo(false));
        Assert.That(changes[0].NewValue, Is.TypeOf<bool>().And.EqualTo(true));
        Assert.That(changes[1].OldValue, Is.TypeOf<double[]>());
        Assert.That(changes[1].NewValue, Is.TypeOf<double[]>());
        Assert.That(changes[1].OldValue, Is.EqualTo(new[] { 1d, 2d, 30d, 40d }));
        Assert.That(changes[1].NewValue, Is.EqualTo(new[] { 5d, 6d, 70d, 80d }));
        Assert.That(changes[1].OldValue, Is.Not.SameAs(changes[1].NewValue));

        changes.Clear();
        Win32AccessibilitySession.RaiseOffscreenAndBoundsChanges(true, true, newBounds, newBounds,
            (property, oldState, newState) => changes.Add((property, oldState, newState)));
        Assert.That(changes, Is.Empty);
    }

    [Test]
    public void RetainedDropMessageFinishesTheOriginalNonzeroHandleOnce()
    {
        nint dropHandle = (nint)0x12345678;
        var finished = new List<nint>();

        bool handled = Win32NativeWindow.TryFinishRetainedFileDrop(0x0233, unchecked((nuint)dropHandle), finished.Add);

        Assert.That(handled, Is.True);
        Assert.That(finished, Is.EqualTo(new[] { dropHandle }));
    }

    [Test]
    public void RetainedDropMessageWithZeroHandleIsConsumedWithoutFinishing()
    {
        int finishCalls = 0;

        bool handled = Win32NativeWindow.TryFinishRetainedFileDrop(0x0233, 0, _ => finishCalls++);

        Assert.That(handled, Is.True);
        Assert.That(finishCalls, Is.Zero);
    }

    [Test]
    public void UnrelatedMessageDoesNotFinishItsNonzeroParameterAsAFileDrop()
    {
        int finishCalls = 0;

        bool handled = Win32NativeWindow.TryFinishRetainedFileDrop(0x000F, 0x12345678, _ => finishCalls++);

        Assert.That(handled, Is.False);
        Assert.That(finishCalls, Is.Zero);
    }

    [Test]
    public void AccessibilityHitTestFindsExpandedDescendantBelowParentCaptionAndRejectsUnavailablePoints()
    {
        var nativeContext = new DormantNativeContext();
        var rendering = new UiRendering(new DormantRenderFactory());
        using var context = new UiContext(nativeContext, rendering, new UiContextOptions(UiExitMode.Explicit));
        using var root = new UiRoot();
        var window = new UiWindow(context, rendering, UiContent.Automatic(root),
            new UiWindowOptions("accessibility tree", 100, 100), new DormantContentBinding());

        // HitTest only walks the supplied immutable nodes and allocates provider identities.
        // The session is constructor-initialised; its native collaborator is intentionally unused.
        var session = new Win32AccessibilitySession(null!, window, new Win32AccessibilityOptions());
        Win32AccessibleNode tree = Node(2, 1, [3], Win32AccessibleRole.Tree, new LogicalBounds(0, 0, 120, 80));
        Win32AccessibleNode parent = Node(3, 2, [4], Win32AccessibleRole.TreeItem,
            new LogicalBounds(0, 0, 80, 20), expanded: true);
        Win32AccessibleNode grandchild = Node(4, 3, [], Win32AccessibleRole.TreeItem,
            new LogicalBounds(8, 30, 60, 18));
        Win32AccessibleSnapshot snapshot = Snapshot(tree, parent, grandchild);

        Win32AccessibilityElement? hit = session.Root.HitTest(snapshot, tree, 12, 34);
        Assert.That(hit?.Id, Is.EqualTo(4), "Expanded tree descendants remain hit-testable below the parent's caption row.");

        Win32AccessibleSnapshot collapsed = Snapshot(tree, parent with { Expanded = false }, grandchild);
        Assert.That(session.Root.HitTest(collapsed, parent with { Expanded = false }, 12, 34), Is.Null,
            "A collapsed item must not expose its descendant.");
        Win32AccessibleSnapshot offscreen = Snapshot(tree, parent,
            grandchild with { IsOffscreen = true });
        Assert.That(session.Root.HitTest(offscreen, parent, 12, 34), Is.Null,
            "An offscreen descendant must not receive the point.");
        Assert.That(session.Root.HitTest(snapshot, parent, 110, 70), Is.Null,
            "A point outside the parent's accessible geometry has no element hit.");

        static Win32AccessibleNode Node(int id, int parentId, int[] children, Win32AccessibleRole role,
            LogicalBounds bounds, bool? expanded = null) => new(id, parentId, children, role,
                $"node {id}", true, false, bounds, false, expanded);

        static Win32AccessibleSnapshot Snapshot(params Win32AccessibleNode[] nodes) =>
            new(1, 0, 0, nodes.ToDictionary(node => node.Id));
    }

    [Test]
    public void GeometryRevisionChangesOnlyWhenObservedGeometryChanges()
    {
        var client = new Win32GameWindowClient("test", 100, 80);
        client.ObserveNativeGeometry(null);
        Assert.That(client.GeometryRevision, Is.Zero);

        UiGeometrySnapshot first = Geometry(100, 80, 1);
        client.ObserveNativeGeometry(first);
        long initialRevision = client.GeometryRevision;
        client.ObserveNativeGeometry(first with { });

        Assert.That(initialRevision, Is.EqualTo(1));
        Assert.That(client.GeometryRevision, Is.EqualTo(initialRevision));
        client.ObserveNativeGeometry(Geometry(120, 80, 1));
        Assert.That(client.GeometryRevision, Is.EqualTo(initialRevision + 1));
    }

    [Test]
    public void KeyPressQueueKeepsNewestSixtyFourInFifoOrder()
    {
        var client = new Win32GameWindowClient("test", 100, 80);
        for (uint key = 0; key < 65; key++) client.QueueKeyPress(new Win32KeyPress(key, false, false, false));

        Assert.That(client.TryReadKeyPress(out Win32KeyPress first), Is.True);
        Assert.That(first.VirtualKey, Is.EqualTo(1));
        for (uint expected = 2; expected < 65; expected++)
        {
            Assert.That(client.TryReadKeyPress(out Win32KeyPress next), Is.True);
            Assert.That(next.VirtualKey, Is.EqualTo(expected));
        }
        Assert.That(client.TryReadKeyPress(out _), Is.False);
    }

    private static UiGeometrySnapshot Geometry(uint pixelWidth, uint pixelHeight, double scale) =>
        new(new WindowGeometry(new LogicalBounds(0, 0, pixelWidth / scale, pixelHeight / scale), scale), pixelWidth, pixelHeight);

    private sealed class DormantNativeContext : IUiNativeContext
    {
        public void Open(IUiNativeWindowClient window) => throw new InvalidOperationException("Native opening is not part of this test.");
        public void Run(IUiNativeLoopClient context) => throw new InvalidOperationException("A native loop is not part of this test.");
        public bool Wake() => throw new InvalidOperationException("Native wake is not part of this test.");
        public void RetainUntilProcessExit() => throw new InvalidOperationException("Retention is not part of this test.");
        public void Dispose() { }
    }

    private sealed class DormantRenderFactory : IUiRenderFactory
    {
        private static InvalidOperationException Unexpected() => new("Rendering is not part of this test.");
        public void Validate(UiNativeTargetKind kind, UiFrameMode frame) => throw Unexpected();
        public void ValidatePreview(UiNativeTargetKind kind) => throw Unexpected();
        public void ValidatePreviewCompatible(IUiRenderFactory parentFactory, UiNativeTargetKind kind) => throw Unexpected();
        public IUiContentBinding PrepareContent(UiRoot root) => throw Unexpected();
        public IUiRenderSession Create(UiNativeTarget target, IUiContentBinding binding) => throw Unexpected();
        public IUiDirectRenderSession CreateDirect(UiNativeTarget target) => throw Unexpected();
        public IUiPreviewRenderSession CreatePreviewSession() => throw Unexpected();
    }

    private sealed class DormantContentBinding : IUiContentBinding
    {
        public void ValidateAttachment(Control control) => throw new InvalidOperationException("Attachment is not part of this test.");
        public Control? ContinuousControl => null;
        public void ReleaseReservation() { }
    }
}
