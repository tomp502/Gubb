using Gubb.Controls;
using Gubb.Assets;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using Gubb.Compilation;
using Gubb.Html;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class ListViewSnapshotAcceptanceTests
{
    private static readonly LogicalBounds Viewport = new(0, 0, 92, 72);

    [Test]
    public void DividerInputPublishesOneSharedWidthSnapshotAndAbortRestoresOriginal()
    {
        using var fixture = new ResizeFixture();
        ListViewColumnWidths original = fixture.View.ColumnWidths;
        (double x, double y) = fixture.Divider;

        Assert.That(fixture.Coordinator.PointerPressed(x, y), Is.True);
        fixture.Coordinator.PointerMoved(x + 24, y);
        ListViewColumnWidths moved = fixture.View.ColumnWidths;
        Assert.That(moved, Is.Not.SameAs(original));
        Assert.That(moved.Widths, Is.EqualTo(new[] { 94d, 100d }));
        fixture.Coordinator.PointerMoved(x + 24, y);
        Assert.That(fixture.View.ColumnWidths, Is.SameAs(moved), "a repeated pointer position must not publish another snapshot");

        ListViewRowDrawing header = (ListViewRowDrawing)fixture.View.Header.CaptureDrawing();
        ListViewRowDrawing row = (ListViewRowDrawing)fixture.View.Row(fixture.Item)!.CaptureDrawing();
        Assert.That(header.Widths, Is.SameAs(moved.Widths));
        Assert.That(row.Widths, Is.SameAs(moved.Widths));
        Assert.That(header.Widths, Is.EqualTo(row.Widths));

        fixture.Coordinator.CancelInput();
        Assert.That(fixture.View.ColumnWidths, Is.SameAs(original));
        Assert.That(moved.Widths, Is.EqualTo(new[] { 94d, 100d }), "a retained pre-abort snapshot must remain immutable");
        Assert.That(fixture.Coordinator.HasMouseInteraction, Is.False);
    }

    [Test]
    public void NarrowLaidOutListViewCanResizeAtItsVisibleDividerAndScrollHorizontally()
    {
        using var root = new UiRoot();
        var view = new ListView([new ListViewColumn("Name", 70), new ListViewColumn("Value", 100)]) { Id = "resizable-list" };
        view.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(72));
        var item = new ListViewItem(["Alpha", "one"]);
        view.AddItem(item);
        root.AddChild(view);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);

        var wideViewport = new LogicalBounds(0, 0, 360, 200);
        coordinator.Update(wideViewport);
        Assert.That(view.TryGetEffectiveStyle(LayoutProperties.Width, out EffectiveStyle<LayoutLength> defaultWidth), Is.True);
        Assert.That(defaultWidth.Value, Is.EqualTo(LayoutLength.Percentage(100)));
        Assert.That(defaultWidth.Source.Origin, Is.EqualTo(StyleOrigin.Framework));
        Assert.That(root.TryGetLayoutBounds(view, out LayoutBox defaultLayout), Is.True);
        Assert.That(defaultLayout.BorderBox.Width, Is.EqualTo(wideViewport.Width));

        root.SetStyleSheets([new StyleSheet([
            new StyleRule("#resizable-list", new StyleDeclaration<LayoutLength>(LayoutProperties.Width,
                StyleValue<LayoutLength>.From(LayoutLength.Pixels(92))))
        ])]);
        coordinator.Update(Viewport);
        Assert.That(view.TryGetEffectiveStyle(LayoutProperties.Width, out EffectiveStyle<LayoutLength> authoredWidth), Is.True);
        Assert.That(authoredWidth.Value, Is.EqualTo(LayoutLength.Pixels(92)));
        Assert.That(authoredWidth.Source.Origin, Is.EqualTo(StyleOrigin.Author));
        Assert.That(root.TryGetLayoutBounds(view, out LayoutBox authoredLayout), Is.True);
        Assert.That(authoredLayout.BorderBox.Width, Is.EqualTo(92));

        view.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(128));
        coordinator.Update(wideViewport);
        Assert.That(root.TryGetLayoutBounds(view, out LayoutBox localLayout), Is.True);
        Assert.That(localLayout.BorderBox.Width, Is.EqualTo(128));
        Assert.That(view.LocalStyle.Clear(LayoutProperties.Width), Is.True);
        coordinator.Update(Viewport);
        Assert.That(view.TryGetEffectiveStyle(LayoutProperties.Width, out authoredWidth), Is.True);
        Assert.That(authoredWidth.Value, Is.EqualTo(LayoutLength.Pixels(92)));
        Assert.That(authoredWidth.Source.Origin, Is.EqualTo(StyleOrigin.Author));
        Assert.That(root.TryGetLayoutBounds(view, out authoredLayout), Is.True);
        Assert.That(authoredLayout.BorderBox.Width, Is.EqualTo(92));

        Assert.That(coordinator.TryGetDisplayPlacement(view.Header, out LogicalBounds header, out _, requireEnabled: false), Is.True);
        double dividerX = header.X + view.CurrentColumnWidths[0];
        double dividerY = header.Y + header.Height / 2;
        Assert.That(dividerX, Is.LessThan(Viewport.Width));
        Assert.That(coordinator.PointerPressed(dividerX, dividerY), Is.True);
        coordinator.PointerMoved(dividerX + 8, dividerY);
        coordinator.PointerReleased(dividerX + 8, dividerY);
        coordinator.Update(Viewport);
        Assert.That(view.CurrentColumnWidths, Is.EqualTo(new[] { 78d, 100d }));

        ScrollBarDrawing beforeScroll = (ScrollBarDrawing)view.HorizontalScrollBar.CaptureDrawing();
        Assert.That(beforeScroll.Extent, Is.GreaterThan(beforeScroll.ViewportLength));
        Assert.That(coordinator.SetKeyboardTarget(view.Row(item)!), Is.True);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.HandleFocusedKey(EditorKey.Right, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.True);
        coordinator.Update(Viewport);
        ScrollBarDrawing afterScroll = (ScrollBarDrawing)view.HorizontalScrollBar.CaptureDrawing();
        Assert.That(afterScroll.Offset, Is.GreaterThan(beforeScroll.Offset));
        ListViewColumnWidths widths = view.ColumnWidths;
        Assert.That(((ListViewRowDrawing)view.Header.CaptureDrawing()).Widths, Is.SameAs(widths.Widths));
        Assert.That(((ListViewRowDrawing)view.Row(item)!.CaptureDrawing()).Widths, Is.SameAs(widths.Widths));
    }

    [Test]
    public void WidthPublicationRejectsInvalidOrOverflowingTotalsWithoutReplacingSnapshot()
    {
        var view = new ListView([new ListViewColumn("Wide", 1e308), new ListViewColumn("Small", 1)]);
        ListViewColumnWidths original = view.ColumnWidths;
        Assert.That(view.TryPublishColumnWidth(0, double.NaN, original, out ListViewColumnWidths invalid), Is.False);
        Assert.That(invalid, Is.SameAs(original));
        Assert.That(view.TryPublishColumnWidth(1, 1e308, original, out ListViewColumnWidths overflow), Is.False);
        Assert.That(overflow, Is.SameAs(original));
        Assert.That(view.ColumnWidths, Is.SameAs(original));
        Assert.That(original.Widths, Is.EqualTo(new[] { 1e308, 1d }));
    }

    [Test]
    public void PublicColumnWidthsAreCopiedAndResetWithoutReplacingRowsOrSelection()
    {
        using var root = new UiRoot();
        var view = new ListView([new ListViewColumn("Name", 70), new ListViewColumn("Value", 100)]);
        view.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(92));
        view.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(72));
        var item = new ListViewItem(["Alpha", "one"]);
        view.AddItem(item);
        ListViewRow rowControl = view.Row(item)!;
        view.SelectedItem = item;
        root.AddChild(view);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        coordinator.Update(Viewport);

        ListViewColumnWidths original = view.ColumnWidths;
        double[] requested = [110, 150];
        Assert.That(view.SetColumnWidths(requested), Is.True);
        requested[0] = 999;

        ListViewColumnWidths applied = view.ColumnWidths;
        Assert.That(applied, Is.Not.SameAs(original));
        Assert.That(applied.Widths, Is.EqualTo(new[] { 110d, 150d }));
        Assert.That(view.SetColumnWidths(new[] { 110d, 150d }), Is.False);
        Assert.That(view.ColumnWidths, Is.SameAs(applied), "an equal write must not publish a new snapshot");

        coordinator.Update(Viewport);
        ListViewRowDrawing header = (ListViewRowDrawing)view.Header.CaptureDrawing();
        ListViewRowDrawing row = (ListViewRowDrawing)rowControl.CaptureDrawing();
        Assert.That(header.Widths, Is.SameAs(applied.Widths));
        Assert.That(row.Widths, Is.SameAs(applied.Widths));
        Assert.That(((ScrollBarDrawing)view.HorizontalScrollBar.CaptureDrawing()).Extent, Is.EqualTo(260));
        Assert.That(view.Items, Is.EqualTo(new[] { item }));
        Assert.That(view.SelectedItem, Is.SameAs(item));

        Assert.That(view.ResetColumnWidths(), Is.True);
        Assert.That(view.CurrentColumnWidths, Is.EqualTo(new[] { 70d, 100d }));
        Assert.That(view.SelectedItem, Is.SameAs(item));
        Assert.That(view.Row(item), Is.SameAs(rowControl));
        Assert.That(applied.Widths, Is.EqualTo(new[] { 110d, 150d }), "a retained snapshot must remain immutable after reset");
    }

    [Test]
    public void PublicColumnWidthsRejectInvalidInputBeforeReplacingTheSnapshot()
    {
        var view = new ListView([new ListViewColumn("Wide", 1e308), new ListViewColumn("Small", 1)]);
        ListViewColumnWidths original = view.ColumnWidths;

        Assert.Throws<ArgumentNullException>(() => view.SetColumnWidths(null!));
        Assert.Throws<ArgumentException>(() => view.SetColumnWidths([1]));
        Assert.Throws<ArgumentOutOfRangeException>(() => view.SetColumnWidths([double.NaN, 1]));
        Assert.Throws<ArgumentOutOfRangeException>(() => view.SetColumnWidths([1, double.PositiveInfinity]));
        Assert.Throws<ArgumentOutOfRangeException>(() => view.SetColumnWidths([0, 1]));
        Assert.Throws<ArgumentOutOfRangeException>(() => view.SetColumnWidths([-1, 1]));
        Assert.Throws<ArgumentException>(() => view.SetColumnWidths([1e308, 1e308]));

        Assert.That(view.ColumnWidths, Is.SameAs(original));
        Assert.That(original.Widths, Is.EqualTo(new[] { 1e308, 1d }));
    }

    [Test]
    public void PublicColumnWidthsRefuseAnActiveResizeWithoutCancellingIt()
    {
        using var fixture = new ResizeFixture();
        ListViewColumnWidths original = fixture.View.ColumnWidths;
        (double x, double y) = fixture.Divider;

        Assert.That(fixture.Coordinator.PointerPressed(x, y), Is.True);
        Assert.That(fixture.View.HasActiveColumnResizeOperation, Is.True);
        Assert.Throws<InvalidOperationException>(() => fixture.View.SetColumnWidths([90, 110]));

        Assert.That(fixture.View.ColumnWidths, Is.SameAs(original));
        Assert.That(fixture.View.HasActiveColumnResizeOperation, Is.True);
        Assert.That(fixture.Coordinator.HasMouseInteraction, Is.True);
        fixture.Coordinator.CancelInput();
        Assert.That(fixture.View.HasActiveColumnResizeOperation, Is.False);
    }

    [Test]
    public void ResizeReentryCancellingDuringLayoutCannotPublishAStaleWidth()
    {
        using var fixture = new ResizeFixture();
        ListViewColumnWidths original = fixture.View.ColumnWidths;
        (double x, double y) = fixture.Divider;
        Assert.That(fixture.Coordinator.PointerPressed(x, y), Is.True);
        fixture.DuringLayout = () => fixture.Coordinator.CancelInput();
        fixture.View.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(64));

        fixture.Coordinator.PointerMoved(x + 24, y);

        Assert.That(fixture.View.ColumnWidths, Is.SameAs(original));
        Assert.That(fixture.Coordinator.HasMouseInteraction, Is.False);
    }

    [Test]
    public void AuthoredListViewResizeKeepsHeaderAndRowsOnThePublishedWidths()
    {
        const string html = "<div><div id=\"rows\" data-gubb-listview=\"true\" data-gubb-listview-model='{&quot;columns&quot;:[{&quot;caption&quot;:&quot;Name&quot;,&quot;width&quot;:70},{&quot;caption&quot;:&quot;Value&quot;,&quot;width&quot;:100}],&quot;rows&quot;:[[&quot;Alpha&quot;,&quot;one&quot;],[&quot;Beta&quot;,&quot;two&quot;]],&quot;selectedIndex&quot;:0}'></div></div>";
        using PreparedUi prepared = CompiledUiLoader.Prepare(HtmlUiCompiler.Compile(html));
        using var root = new UiRoot();
        root.AddChild(prepared.Instance);
        var view = prepared.Instance.Find<ListView>("rows")!;
        ListViewItem[] items = view.Items.ToArray();
        var placements = new[]
        {
            new ControlPlacement(view.Header, new(0, 0, 170, 28)),
            new ControlPlacement(view.Row(items[0])!, new(0, 28, 170, 28)),
            new ControlPlacement(view.Row(items[1])!, new(0, 56, 170, 28)),
            new ControlPlacement(view.HorizontalScrollBar, new(0, 58, 92, 14))
        };
        using var coordinator = new ControlCoordinator(placements, null, static () => { }, root: root);
        coordinator.Update(Viewport, _ => placements);
        ListViewRowDrawing oldHeader = (ListViewRowDrawing)view.Header.CaptureDrawing();
        ListViewRowDrawing oldFirst = (ListViewRowDrawing)view.Row(items[0])!.CaptureDrawing();
        ListViewRowDrawing oldSecond = (ListViewRowDrawing)view.Row(items[1])!.CaptureDrawing();
        Assert.That(coordinator.TryGetDisplayPlacement(view.Header, out LogicalBounds headerBounds, out _, requireEnabled: false), Is.True);
        double x = headerBounds.X + view.CurrentColumnWidths[0];
        double y = headerBounds.Y + headerBounds.Height / 2;
        Assert.That(coordinator.PointerPressed(x, y), Is.True);
        coordinator.PointerMoved(x + 24, y);
        coordinator.PointerReleased(x + 24, y);
        items[0].SetCellText(0, "Changed");

        ListViewColumnWidths published = view.ColumnWidths;
        Assert.That(published.Widths, Is.EqualTo(new[] { 94d, 100d }));
        ListViewRowDrawing header = (ListViewRowDrawing)view.Header.CaptureDrawing();
        ListViewRowDrawing first = (ListViewRowDrawing)view.Row(items[0])!.CaptureDrawing();
        ListViewRowDrawing second = (ListViewRowDrawing)view.Row(items[1])!.CaptureDrawing();
        Assert.That(header.Widths, Is.SameAs(published.Widths));
        Assert.That(first.Widths, Is.SameAs(published.Widths));
        Assert.That(second.Widths, Is.SameAs(published.Widths));
        Assert.That(header.Cells, Is.SameAs(oldHeader.Cells));
        Assert.That(second.Cells, Is.SameAs(oldSecond.Cells));
        Assert.That(first.Cells, Is.Not.SameAs(oldFirst.Cells));
        Assert.That(oldFirst.Cells, Is.EqualTo(new[] { "Alpha", "one" }));
        Assert.That(first.Cells, Is.EqualTo(new[] { "Changed", "one" }));
        Assert.That(oldFirst.Widths, Is.EqualTo(new[] { 70d, 100d }));
        var oldFrameReplay = new RecordingContext();
        var newFrameReplay = new RecordingContext();
        oldFirst.Draw(oldFrameReplay, 170, 28);
        first.Draw(newFrameReplay, 194, 28);
        Assert.That(oldFrameReplay.Texts[0].Text, Is.EqualTo("Alpha"));
        Assert.That(newFrameReplay.Texts[0].Text, Is.EqualTo("Changed"));
    }

    [Test]
    public void CapturedCellVersionsAndDrawingsSurviveEditResizeSelectionAndDisposal()
    {
        var view = new ListView([new ListViewColumn("Name", 80), new ListViewColumn("Value", 70)]);
        var item = new ListViewItem(["Before", "v1"]);
        view.AddItem(item);
        view.SelectedItem = item;
        view.CheckBoxes = true;
        item.IsChecked = true;

        ListViewRow rowControl = view.Row(item)!;
        ListViewRowDrawing oldRow = (ListViewRowDrawing)rowControl.CaptureDrawing();
        ListViewRowDrawing sameRow = (ListViewRowDrawing)rowControl.CaptureDrawing();
        ListViewRowDrawing oldHeader = (ListViewRowDrawing)view.Header.CaptureDrawing();
        Assert.That(sameRow.Cells, Is.SameAs(oldRow.Cells));
        Assert.That(sameRow.Widths, Is.SameAs(oldRow.Widths));
        Assert.That(oldRow.Cells, Is.EqualTo(new[] { "Before", "v1" }));
        Assert.That(oldHeader.Cells, Is.EqualTo(new[] { "Name", "Value" }));
        Assert.That(oldRow.Selected, Is.True);
        Assert.That(oldRow.CheckState, Is.True);

        item.SetCellText(0, "After");
        Assert.That(view.TryPublishColumnWidth(0, 96, view.ColumnWidths, out _), Is.True);
        ListViewRowDrawing newRow = (ListViewRowDrawing)rowControl.CaptureDrawing();
        ListViewRowDrawing newHeader = (ListViewRowDrawing)view.Header.CaptureDrawing();
        Assert.That(newRow.Cells, Is.Not.SameAs(oldRow.Cells));
        Assert.That(newRow.Cells, Is.EqualTo(new[] { "After", "v1" }));
        Assert.That(newHeader.Cells, Is.SameAs(oldHeader.Cells));
        Assert.That(newRow.Widths, Is.SameAs(newHeader.Widths));
        Assert.That(oldRow.Widths, Is.Not.SameAs(newRow.Widths));
        Assert.That(oldRow.Widths, Is.EqualTo(new[] { 80d, 70d }));

        var oldReplay = new RecordingContext();
        var newReplay = new RecordingContext();
        oldRow.Draw(oldReplay, 150, 24);
        newRow.Draw(newReplay, 166, 24);
        Assert.That(oldReplay.Texts.Select(text => text.Text), Is.EqualTo(new[] { "Before", "v1" }));
        Assert.That(newReplay.Texts.Select(text => text.Text), Is.EqualTo(new[] { "After", "v1" }));
        Assert.That(oldReplay.Fills, Is.Not.Empty, "the checked marker and selected-row accent are part of the captured drawing");
        var narrowReplay = new RecordingContext();
        oldRow.Draw(narrowReplay, 90, 24);
        Assert.That(narrowReplay.Texts.All(text => text.Bounds.X >= 0 && text.Bounds.Right <= 90), Is.True);
        Assert.That(narrowReplay.Fills.All(fill => fill.Bounds.X >= 0 && fill.Bounds.Right <= 90), Is.True);

        var empty = new ListView([new ListViewColumn("Name", 80)]);
        ListViewRowDrawing placeholder = (ListViewRowDrawing)empty.EmptyRow.CaptureDrawing();
        Assert.That(placeholder.Cells, Is.EqualTo(new[] { "Empty list" }));
        empty.Dispose();
        var placeholderReplay = new RecordingContext();
        placeholder.Draw(placeholderReplay, 80, 24);
        Assert.That(placeholderReplay.Texts.Single().Text, Is.EqualTo("Empty list"));
        view.Dispose();
        var disposedReplay = new RecordingContext();
        oldRow.Draw(disposedReplay, 150, 24);
        Assert.That(disposedReplay.Texts.First().Text, Is.EqualTo("Before"));
    }

    [Test]
    public void RemovingSelectedRowRetiresItsControlAndKeepsRemainingRowOnCommittedGeometry()
    {
        using var view = new ListView([new ListViewColumn("Name", 80), new ListViewColumn("Value", 70)]);
        var removedItem = new ListViewItem(["Removed", "r"]);
        var remainingItem = new ListViewItem(["Remaining", "v"]);
        view.AddItem(removedItem);
        view.AddItem(remainingItem);
        view.SelectedItem = removedItem;
        Assert.That(view.TryPublishColumnWidth(0, 96, view.ColumnWidths, out ListViewColumnWidths published), Is.True);
        ListViewRow removedRow = view.Row(removedItem)!;
        ListViewRow remainingRow = view.Row(remainingItem)!;
        ListViewRowDrawing removedSnapshot = (ListViewRowDrawing)removedRow.CaptureDrawing();

        Assert.That(view.RemoveItem(removedItem), Is.True);

        Assert.That(removedItem.ListView, Is.Null);
        Assert.That(removedRow.IsDisposed, Is.True);
        Assert.That(view.Items, Is.EqualTo(new[] { remainingItem }));
        Assert.That(view.SelectedItem, Is.SameAs(remainingItem));
        Assert.That(view.Row(removedItem), Is.Null);
        Assert.That(view.Row(remainingItem), Is.SameAs(remainingRow));
        Assert.That(((ListViewRowDrawing)remainingRow.CaptureDrawing()).Widths, Is.SameAs(published.Widths));

        var replay = new RecordingContext();
        removedSnapshot.Draw(replay, 150, 24);
        Assert.That(replay.Texts.First().Text, Is.EqualTo("Removed"));
    }

    private sealed class ResizeFixture : IDisposable
    {
        internal UiRoot Root { get; } = new();
        internal ListView View { get; } = new([new ListViewColumn("Name", 70), new ListViewColumn("Value", 100)]);
        internal ListViewItem Item { get; } = new(["Alpha", "one"]);
        private readonly ControlPlacement[] _placements;
        internal ControlCoordinator Coordinator { get; }
        internal Action? DuringLayout { get; set; }
        internal (double X, double Y) Divider => (70, 14);

        internal ResizeFixture()
        {
            View.AddItem(Item);
            Root.AddChild(View);
            _placements = [
                new(View.Header, new(0, 0, 170, 28)),
                new(View.Row(Item)!, new(0, 28, 170, 28)),
                new(View.HorizontalScrollBar, new(0, 58, 92, 14))
            ];
            Coordinator = new(_placements, null, static () => { }, root: Root);
            Coordinator.Update(Viewport, _ =>
            {
                DuringLayout?.Invoke();
                DuringLayout = null;
                return _placements;
            });
        }

        public void Dispose()
        {
            Coordinator.Dispose();
            Root.Dispose();
        }
    }

    private static TextContentMetrics MeasureText(string text, string? family, double size, bool wrap,
        FontWeight weight = FontWeight.Normal, object? identity = null, bool includeBaseline = false) =>
        new(text.Length * size * 0.5, text.Length * size * 0.5, size * 1.25);

    private sealed class RecordingContext : IControlDrawingContext
    {
        internal List<(string Text, LogicalBounds Bounds)> Texts { get; } = [];
        internal List<(LogicalBounds Bounds, RgbColor Colour)> Fills { get; } = [];
        public IDisposable BeginControl(LogicalBounds bounds) => Scope.Empty;
        public IDisposable BeginControl(LogicalBounds bounds, LogicalBounds clip) => Scope.Empty;
        public void FillRectangle(LogicalBounds bounds, RgbColor colour) => Fills.Add((bounds, colour));
        public void DrawImage(DecodedRasterImage source, LogicalBounds bounds) { }
        public void DrawRoundedBox(LogicalBounds bounds, double radius, RgbaColor? background, double borderWidth, RgbColor? borderColour, RgbColor? bottomBorderColour) { }
        public void DrawText(string text, string? fontFamily, double fontSize, RgbColor foreground, LogicalBounds bounds,
            object? fontFamilyRequestIdentity = null, TextAlignment alignment = TextAlignment.Left, FontWeight fontWeight = FontWeight.Normal,
            bool verticalCenter = false) => Texts.Add((text, bounds));
        public void DrawPreparedText(PreparedTextLayout layout, RgbColor foreground, LogicalBounds bounds, TextAlignment alignment = TextAlignment.Left) => throw new NotSupportedException();
        public void DrawEditableTextLine(string text, double fontSize, RgbColor foreground, LogicalBounds bounds, bool showCaret,
            string? fontFamily, FontWeight fontWeight, RgbColor caretColour, double caretWidth) => throw new NotSupportedException();
        public void DrawTextEditor(TextEditorGeometry geometry, string text, int anchor, int caret, double scrollX, double scrollY,
            RgbColor foreground, RgbColor selectionBackground, LogicalBounds bounds, bool hasFocus,
            TextEditorHighlightingSnapshot? highlightingSnapshot, int caretVisualLine, RgbColor? selectedForeground,
            RgbColor caretColour, double caretWidth) => throw new NotSupportedException();

        private sealed class Scope : IDisposable
        {
            internal static Scope Empty { get; } = new();
            public void Dispose() { }
        }
    }
}
