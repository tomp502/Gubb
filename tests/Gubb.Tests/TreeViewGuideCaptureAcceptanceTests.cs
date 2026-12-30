using Gubb.Controls;
using Gubb.Assets;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class TreeViewGuideCaptureAcceptanceTests
{
    [Test]
    public void MixedNodeIconsReserveOneCaptionSlotAndReleaseItAfterLastIconIsCleared()
    {
        byte[] png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+/nWQAAAAASUVORK5CYII=");
        using var stream = new MemoryStream(png, writable: false);
        RasterImage icon = RasterImage.LoadPng(stream);
        var withIcon = new TreeNode("With icon", "with-icon") { Icon = icon };
        var plain = new TreeNode("Plain", "plain");
        using var fixture = CreateTree([withIcon, plain]);

        ButtonDrawing[] mixed = CaptureLabels(fixture);
        ButtonDrawing iconCaption = mixed.Single(drawing => drawing.Caption == "With icon");
        ButtonDrawing plainCaption = mixed.Single(drawing => drawing.Caption == "Plain");
        Assert.That(iconCaption.Icon, Is.Not.Null);
        Assert.That(plainCaption.Icon, Is.Null);
        Assert.That(iconCaption.IconSlotReserved, Is.True);
        Assert.That(plainCaption.IconSlotReserved, Is.True);

        withIcon.Icon = null;
        ButtonDrawing[] cleared = CaptureLabels(fixture);
        Assert.That(cleared.Select(drawing => drawing.Caption), Does.Contain("With icon"));
        Assert.That(cleared.Select(drawing => drawing.Caption), Does.Contain("Plain"));
        Assert.That(cleared.All(drawing => drawing.Icon is null), Is.True);
        Assert.That(cleared.All(drawing => !drawing.IconSlotReserved), Is.True);

        var ownedIcon = new TreeNode("Owned icon") { Icon = icon };
        var disposableTree = new TreeView();
        disposableTree.AddNode(ownedIcon);
        Assert.DoesNotThrow(disposableTree.Dispose);
        Assert.That(ownedIcon.TreeView, Is.Null);
    }

    [Test]
    public void AppOwnedIconDrawsForSelectedDisabledRowAfterDetachAndReattach()
    {
        byte[] png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+/nWQAAAAASUVORK5CYII=");
        using var stream = new MemoryStream(png, writable: false);
        RasterImage icon = RasterImage.LoadPng(stream);
        var node = new TreeNode("Application icon", "application-icon") { Icon = icon };
        using var fixture = CreateTree([node, new TreeNode("Plain", "plain")]);

        DecodedRasterImage originalDraw = AssertIconSurvivesCapture(fixture, node, icon);

        Assert.That(fixture.Tree.RemoveNode(node), Is.True);
        fixture.Tree.AddNode(node);
        Assert.That(AssertIconSurvivesCapture(fixture, node, icon), Is.SameAs(originalDraw));
    }

    private static DecodedRasterImage AssertIconSurvivesCapture(TreeFixture fixture, TreeNode node, RasterImage icon)
    {
        fixture.Tree.SelectedNode = node;
        Button caption = Elements(fixture.Tree).OfType<Button>().Single(button => button.Caption == node.Text);
        caption.IsEnabled = false;
        fixture.Coordinator.Update(new LogicalBounds(0, 0, 180, 80));

        using ControlFrame frame = fixture.Coordinator.Capture();
        ButtonDrawing drawing = frame.DrawOrder.Select(entry => entry.Drawing).OfType<ButtonDrawing>()
            .Single(value => value.Caption == node.Text);
        Assert.That(fixture.Tree.SelectedNode, Is.SameAs(node));
        Assert.That(caption.Classes, Does.Contain("tree-selected"));
        Assert.That(caption.IsEnabled, Is.False);
        Assert.That(caption.Icon, Is.SameAs(icon));
        Assert.That(drawing.Icon, Is.Not.Null);
        Assert.That(drawing.IconSlotReserved, Is.True);

        DecodedRasterImage decoded = drawing.Icon!.Value.Resolve(1, 1);
        var recorder = new FillRecorder();
        frame.Draw(recorder, new LogicalBounds(0, 0, 180, 80));
        Assert.That(recorder.Images.Select(image => image.Image), Does.Contain(decoded));
        Assert.That(recorder.Images.Single(image => ReferenceEquals(image.Image, decoded)).Bounds.Width,
            Is.EqualTo(FrameworkStyleDefaults.IconSlotHeightValue));
        return recorder.Images.Single(image => ReferenceEquals(image.Image, decoded)).Image;
    }

    [Test]
    public void EmptyAndSingleChildBranchesHaveExpectedGuideSnapshotsAndHaloReplayOrder()
    {
        using (var empty = CreateTree([]))
        {
            using ControlFrame frame = empty.Coordinator.Capture();
            Assert.That(Guides(frame), Is.Null);
        }
        var emptyParent = new TreeNode("Parent", "parent-empty") { IsExpanded = true };
        using (var emptyBranch = CreateTree([emptyParent]))
        {
            using ControlFrame frame = emptyBranch.Coordinator.Capture();
            Assert.That(Guides(frame), Is.Null);
        }

        var parent = new TreeNode("Parent", "parent") { IsExpanded = true };
        parent.AddNode(new TreeNode("Only child", "only"));
        using var single = CreateTree([parent]);
        using ControlFrame singleFrame = single.Coordinator.Capture();
        TreeViewBranchGuidesDrawing guides = Guides(singleFrame)!;
        Assert.That(guides.Cores, Has.Count.EqualTo(2));
        Assert.That(guides.Halos, Has.Count.EqualTo(2));
        Assert.That(guides.Cores.All(rect => rect.Width > 0 && rect.Height > 0), Is.True);
        Assert.That(guides.Halos.All(rect => rect.Width > 0 && rect.Height > 0), Is.True);

        var replay = new FillRecorder();
        guides.Draw(replay, 180, 80);
        Assert.That(replay.Fills.Take(guides.Halos.Count).Select(fill => fill.Colour),
            Is.All.EqualTo(new RgbColor(220, 230, 240)));
        Assert.That(replay.Fills.Skip(guides.Halos.Count).Select(fill => fill.Colour),
            Is.All.EqualTo(new RgbColor(30, 40, 50)));
        Assert.That(replay.Fills.Select(fill => fill.Bounds), Is.EqualTo(guides.Halos.Concat(guides.Cores)));
    }

    [Test]
    public void ManyNestedExpandedSiblingsKeepClippedGuideAndHaloRectangles()
    {
        var parent = new TreeNode("Parent", "parent") { IsExpanded = true };
        TreeNode nested = new("Nested", "nested") { IsExpanded = true };
        nested.AddNode(new TreeNode("Nested first", "nested-first"));
        nested.AddNode(new TreeNode("Nested second", "nested-second"));
        parent.AddNode(nested);
        for (int index = 1; index < 16; index++)
            parent.AddNode(new TreeNode($"Sibling {index}", $"sibling-{index}"));

        using var fixture = CreateTree([parent], height: 62);
        using ControlFrame frame = fixture.Coordinator.Capture();
        TreeViewBranchGuidesDrawing guides = Guides(frame)!;

        Assert.That(guides.Cores.Count, Is.GreaterThanOrEqualTo(4));
        Assert.That(guides.Halos.Count, Is.GreaterThanOrEqualTo(guides.Cores.Count),
            "the wider halo can intersect the clip when its narrower core does not");
        Assert.That(guides.Cores.Any(rect => rect.Height > 45), Is.True, "the clipped sibling trunk remains a continuous rectangle");
        Assert.That(guides.Cores.All(rect => rect.Width > 0 && rect.Height > 0), Is.True);
        Assert.That(guides.Halos.All(rect => rect.Width > 0 && rect.Height > 0), Is.True);
    }

    [Test]
    public void ScrolledTopMiddleBottomKeepContinuousTrunkAndHaloCanBeDisabled()
    {
        var parent = new TreeNode("Parent", "parent") { IsExpanded = true };
        for (int index = 0; index < 24; index++)
            parent.AddNode(new TreeNode($"Sibling {index}", $"sibling-{index}"));
        using var fixture = CreateTree([parent], height: 62);

        TreeViewBranchGuidesDrawing top = CaptureGuides(fixture);
        Assert.That(HasLongTrunk(top), Is.True);
        ScrollTree(fixture, 1);
        TreeViewBranchGuidesDrawing middle = CaptureGuides(fixture);
        Assert.That(middle.Cores, Is.Not.EqualTo(top.Cores), "a real vertical scroll should move the clipped branch joins");
        Assert.That(HasLongTrunk(middle), Is.True);

        ScrollTree(fixture, 80);
        TreeViewBranchGuidesDrawing bottom = CaptureGuides(fixture);
        Assert.That(bottom.Cores, Is.Not.EqualTo(middle.Cores));
        Assert.That(HasLongTrunk(bottom), Is.True);
        Assert.That(bottom.Halos.Count, Is.GreaterThan(0));

        fixture.Tree.LocalStyle.Set(StyleProperties.TreeViewBranchHaloColor, (RgbColor?)null);
        fixture.Coordinator.Update(new LogicalBounds(0, 0, 180, 62));
        TreeViewBranchGuidesDrawing withoutHalo = CaptureGuides(fixture);
        Assert.That(withoutHalo.HaloColour, Is.Null);
        Assert.That(withoutHalo.Halos, Is.Empty);

        parent.IsExpanded = false;
        fixture.Coordinator.Update(new LogicalBounds(0, 0, 180, 62));
        Assert.That(CaptureGuidesOrNull(fixture), Is.Null, "collapsing the sole expanded branch removes its guides");
    }

    [Test]
    public void ZeroWidthGroupGutterOmitsDegenerateGuides()
    {
        var parent = new TreeNode("Parent", "parent") { IsExpanded = true };
        parent.AddNode(new TreeNode("Child", "child"));
        using var fixture = CreateTree([parent]);
        Assert.That(CaptureGuidesOrNull(fixture), Is.Not.Null);

        foreach (UiElement group in Elements(fixture.Tree).Where(element => element.Classes.Contains("tree-group", StringComparer.Ordinal)))
            group.LocalStyle.Set(LayoutProperties.PaddingLeft, 0d);
        fixture.Coordinator.Update(new LogicalBounds(0, 0, 180, 80));

        Assert.That(CaptureGuidesOrNull(fixture), Is.Null);
    }

    private static TreeViewBranchGuidesDrawing CaptureGuides(TreeFixture fixture) =>
        CaptureGuidesOrNull(fixture) ?? throw new AssertionException("Expected branch guide drawing in the captured frame.");

    private static TreeViewBranchGuidesDrawing? CaptureGuidesOrNull(TreeFixture fixture)
    {
        using ControlFrame frame = fixture.Coordinator.Capture();
        return Guides(frame);
    }

    private static bool HasLongTrunk(TreeViewBranchGuidesDrawing guides) =>
        guides.Cores.Any(rectangle => rectangle.Width <= 2 && rectangle.Height > 40);

    private static void ScrollTree(TreeFixture fixture, int steps)
    {
        for (int index = 0; index < steps; index++)
        {
            fixture.Coordinator.PointerWheelDistance(40, 30, 0, 24);
            fixture.Coordinator.Update(new LogicalBounds(0, 0, 180, 62));
        }
    }

    private static IEnumerable<UiElement> Elements(UiElement element)
    {
        yield return element;
        foreach (UiNode child in element.InternalChildren)
            if (child is UiElement nested)
                foreach (UiElement descendant in Elements(nested)) yield return descendant;
    }

    private static TreeFixture CreateTree(IEnumerable<TreeNode> nodes, double height = 80)
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var tree = new TreeView();
        tree.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(180));
        tree.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height));
        tree.LocalStyle.Set(StyleProperties.TreeViewBranchLineColor, new RgbColor(30, 40, 50));
        tree.LocalStyle.Set(StyleProperties.TreeViewBranchHaloColor, new RgbColor(220, 230, 240));
        tree.LocalStyle.Set(StyleProperties.TreeViewBranchLineWidth, 1d);
        foreach (TreeNode node in nodes) tree.AddNode(node);
        root.AddChild(tree);
        InlineTextPreparer prepareInline = (runs, family, size, width, alignment, whiteSpace, weight, _) =>
            new PreparedInlineTextLayout(new PreparedTextLayout(size, width, 0, Array.Empty<PreparedTextLine>()),
                new Dictionary<int, IReadOnlyList<LogicalBounds>>());
        TextContentMeasurer measure = (text, family, size, wrap, weight, identity, _, _) => new TextContentMetrics(text.Length * 7, 7, 14);
        var coordinator = new ControlCoordinator(root, static () => { }, prepareInline: prepareInline, measureText: measure);
        coordinator.Update(new LogicalBounds(0, 0, 180, height));
        return new(root, coordinator, tree);
    }

    private static TreeViewBranchGuidesDrawing? Guides(ControlFrame frame) =>
        frame.DrawOrder.Select(entry => entry.Drawing).OfType<TreeViewBranchGuidesDrawing>().SingleOrDefault();

    private static ButtonDrawing[] CaptureLabels(TreeFixture fixture)
    {
        using ControlFrame frame = fixture.Coordinator.Capture();
        return frame.DrawOrder.Select(entry => entry.Drawing).OfType<ButtonDrawing>()
            .Where(drawing => drawing.Caption is "With icon" or "Plain").ToArray();
    }

    private sealed class TreeFixture(UiRoot root, ControlCoordinator coordinator, TreeView tree) : IDisposable
    {
        internal ControlCoordinator Coordinator { get; } = coordinator;
        internal TreeView Tree { get; } = tree;
        public void Dispose() { Coordinator.Dispose(); root.Dispose(); }
    }

    private sealed class FillRecorder : IControlDrawingContext
    {
        internal List<(LogicalBounds Bounds, RgbColor Colour)> Fills { get; } = [];
        internal List<(DecodedRasterImage Image, LogicalBounds Bounds)> Images { get; } = [];
        public bool SupportsRasterImages => true;
        public IDisposable BeginControl(LogicalBounds bounds) => Scope.Empty;
        public IDisposable BeginControl(LogicalBounds bounds, LogicalBounds clip) => Scope.Empty;
        public void FillRectangle(LogicalBounds bounds, RgbColor colour) => Fills.Add((bounds, colour));
        public void DrawImage(DecodedRasterImage source, LogicalBounds bounds) => Images.Add((source, bounds));
        public void DrawRoundedBox(LogicalBounds bounds, double radius, RgbaColor? background, double borderWidth, RgbColor? borderColour, RgbColor? bottomBorderColour) { }
        public void DrawPath(IRasterPath path, double offsetX, double offsetY, DrawingTransform? transform = null) =>
            throw new NotSupportedException("This tree view recorder does not accept custom polyline drawing.");
        public void DrawText(string text, string? fontFamily, double fontSize, RgbaColor foreground, LogicalBounds bounds,
            object? fontFamilyRequestIdentity = null, TextAlignment alignment = TextAlignment.Left, FontWeight fontWeight = default,
            bool verticalCenter = false, TextSpacing spacing = default) { }
        public void DrawPreparedText(PreparedTextLayout layout, RgbaColor foreground, LogicalBounds bounds, TextAlignment alignment = TextAlignment.Left) { }
        public void DrawEditableTextLine(string text, double fontSize, RgbaColor foreground, LogicalBounds bounds, bool showCaret,
            string? fontFamily, FontWeight fontWeight, RgbaColor caretColour, double caretWidth, TextSpacing spacing = default) => throw new NotSupportedException();
        public void DrawTextEditor(TextEditorGeometry geometry, string text, int anchor, int caret, double scrollX, double scrollY,
            RgbaColor foreground, RgbColor selectionBackground, LogicalBounds bounds, bool hasFocus,
            TextEditorHighlightingSnapshot? highlightingSnapshot, int caretVisualLine, RgbColor? selectedForeground,
            RgbaColor caretColour, double caretWidth) => throw new NotSupportedException();

        private sealed class Scope : IDisposable
        {
            internal static Scope Empty { get; } = new();
            public void Dispose() { }
        }
    }
}
