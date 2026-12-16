using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Playground;

internal sealed class DomainUpDownFormSample : IDisposable
{
    private static readonly string[] FirstItems = ["One", "Two", "Two", "Three"];
    private static readonly string[] SecondItems = ["Red", "Green", "Two", "Two", "Amber"];

    private readonly UiRoot _root = new();
    private readonly DomainUpDown _selector = new(FirstItems, selectedIndex: 2);
    private readonly Label _selection = new();
    private readonly Label _eventReadout = new() { Text = "Arm the held-press check, then press a spinner within 1.5 seconds." };
    private readonly Button _replaceItems = new("Replace items");
    private readonly Button _clearSelection = new("Clear selection");
    private readonly Button _armHeldPressCheck = new("Arm held-press check");
    private bool _showFirstItems = true;
    private UiWindow? _window;
    private CancellationTokenSource? _heldPressCancellation;
    private long _heldPressGeneration;

    internal UiRoot Root => _root;

    internal DomainUpDownFormSample()
    {
        var heading = new Label { Text = "DomainUpDown", FontSize = 24 };
        var actions = new UiElement();

        _root.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        _root.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        _root.LocalStyle.Set(LayoutProperties.Gap, 8d);
        _root.LocalStyle.Set(LayoutProperties.PaddingTop, 16d);
        _root.LocalStyle.Set(LayoutProperties.PaddingRight, 16d);
        _root.LocalStyle.Set(LayoutProperties.PaddingBottom, 16d);
        _root.LocalStyle.Set(LayoutProperties.PaddingLeft, 16d);
        _root.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(480));
        _root.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));

        SetFixedHeight(heading, 32);
        StyleReadout(_selection);
        StyleReadout(_eventReadout);

        _selector.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
        _selector.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(72));
        _selector.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(72));
        _selector.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
        _selector.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        _selector.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);

        actions.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        actions.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        actions.LocalStyle.Set(LayoutProperties.Gap, 8d);
        actions.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        actions.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(40));
        actions.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(40));
        actions.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        SetFixedHeight(_replaceItems, 38);
        SetFixedHeight(_clearSelection, 38);
        SetFixedHeight(_armHeldPressCheck, 38);
        _replaceItems.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(130));
        _clearSelection.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        _armHeldPressCheck.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(180));

        _selector.SelectionChanged += (_, args) =>
        {
            _selection.Text = $"Current: {Format(args.NewIndex, args.NewItem)}";
            _eventReadout.Text = $"Changed: {Format(args.OldIndex, args.OldItem)} → {Format(args.NewIndex, args.NewItem)}";
        };
        _replaceItems.Click += (_, _) => ReplaceItems();
        _clearSelection.Click += (_, _) => _selector.SelectedIndex = -1;
        _armHeldPressCheck.Click += (_, _) => ArmHeldPressCheck();

        UpdateSelectionReadout();
        actions.AddChild(_replaceItems);
        actions.AddChild(_clearSelection);
        actions.AddChild(_armHeldPressCheck);
        _root.AddChild(heading);
        _root.AddChild(_selection);
        _root.AddChild(_selector);
        _root.AddChild(_eventReadout);
        _root.AddChild(actions);
    }

    internal void AttachWindow(UiWindow window)
    {
        ArgumentNullException.ThrowIfNull(window);
        _window = window;
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_window, window)) _window = null;
            CancelHeldPressCheck();
        };
    }

    private void ArmHeldPressCheck()
    {
        UiWindow? window = _window;
        if (window is null || window.State != UiWindowState.Open) return;
        CancelHeldPressCheck();
        var cancellation = new CancellationTokenSource();
        _heldPressCancellation = cancellation;
        long generation = unchecked(++_heldPressGeneration);
        UiPostHandle posts = window.Posts;
        _eventReadout.Text = "Press and hold a spinner now; items will be replaced once after 1.5 seconds.";
        _ = CompleteHeldPressCheckAsync(window, posts, cancellation, generation);
    }

    private async Task CompleteHeldPressCheckAsync(UiWindow window, UiPostHandle posts,
        CancellationTokenSource cancellation, long generation)
    {
        try { await Task.Delay(TimeSpan.FromMilliseconds(1500), cancellation.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) { return; }

        if (!posts.TryPost(() =>
        {
            if (window.State != UiWindowState.Open || generation != _heldPressGeneration ||
                !ReferenceEquals(_heldPressCancellation, cancellation)) return;
            _heldPressCancellation = null;
            cancellation.Dispose();
            ReplaceItems();
            _eventReadout.Text = "Items replaced.";
        })) cancellation.Dispose();
    }

    private void CancelHeldPressCheck()
    {
        CancellationTokenSource? cancellation = _heldPressCancellation;
        _heldPressCancellation = null;
        _heldPressGeneration = unchecked(_heldPressGeneration + 1);
        if (cancellation is null) return;
        try { cancellation.Cancel(); }
        catch (ObjectDisposedException) { }
        cancellation.Dispose();
    }

    private void ReplaceItems()
    {
        _showFirstItems = !_showFirstItems;
        _selector.SetItems(_showFirstItems ? FirstItems : SecondItems, selectedIndex: 2);
        _replaceItems.Caption = _showFirstItems ? "Replace items" : "Use first items";
        UpdateSelectionReadout();
    }

    private void UpdateSelectionReadout() => _selection.Text =
        $"Current: {Format(_selector.SelectedIndex, _selector.SelectedItem)}";

    private static string Format(int index, string? item) =>
        index < 0 ? "none" : $"index {index}, ‘{item}’";

    private static void StyleReadout(Label label)
    {
        label.FontSize = 15;
        SetFixedHeight(label, 22);
    }

    private static void SetFixedHeight(UiElement element, double height)
    {
        element.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        element.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height));
        element.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(height));
        element.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(height));
        element.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
    }

    public void Dispose()
    {
        CancelHeldPressCheck();
        _root.Dispose();
    }
}
