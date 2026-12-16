using Gubb.Controls;
using Gubb.Compilation;
using Gubb.Html;
using Gubb.Layout;
using Gubb.Ui;
using Gubb.Hosting;

namespace Gubb.Playground;

internal sealed class RetainedTabTransferSample : IDisposable
{
    private readonly UiRoot _root = new();
    private readonly PreparedUi _authored;
    private readonly TabView _leftTabs;
    private readonly TabView _rightTabs;
    private readonly bool _emptyRightGroup;
    private TabViewDockLink? _dockLink;
    private readonly Button _moveRight = new("Move selected page right") { Id = "dock-move-right" };
    private readonly Button _moveLeft = new("Move selected page left") { Id = "dock-move-left" };
    private readonly Label _status = new() { Id = "dock-status", Text = "Edit either document, select text, then move its page." };

    internal UiRoot Root => _root;

    internal RetainedTabTransferSample(bool emptyRightGroup = false)
    {
        _emptyRightGroup = emptyRightGroup;
        const string source = """
            <div id="authored-scope">
              <div id="dock-left-tabs" data-gubb-tabview="true" data-gubb-show-close-buttons="true" data-gubb-allow-reordering="true">
                <div id="page-editor-one" data-gubb-tab-title="Editor one"><textarea id="dock-editor-one">alpha beta gamma</textarea></div>
                <div id="page-notes" data-gubb-tab-title="Notes"><textarea id="dock-editor-notes">Notes stay in the authored group.</textarea></div>
              </div>
            </div>
            """;
        _authored = CompiledUiLoader.Prepare(HtmlUiCompiler.Compile(source));
        _leftTabs = _authored.Instance.Find<TabView>("dock-left-tabs")
            ?? throw new InvalidDataException("The authored left TabView is missing.");
        foreach (int index in Enumerable.Range(0, _leftTabs.PageCount))
        {
            UiElement page = _leftTabs.GetPage(index);
            page.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
            page.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
            page.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Percentage(100));
            if (emptyRightGroup)
            {
                page.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
                SetProofPageWrapperSizing(page);
            }
            TextEditor editor = _authored.Instance.Find<TextEditor>(index == 0 ? "dock-editor-one" : "dock-editor-notes")
                ?? throw new InvalidDataException("An authored transfer editor is missing.");
            editor.LocalStyle.Set(LayoutProperties.FlexGrow, 1d);
            editor.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
            editor.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        }
        _rightTabs = new TabView(emptyRightGroup
            ? []
            : [("Editor two", CreateEditorPage("Editor two", "delta epsilon zeta"))])
            { Id = "dock-right-tabs", ShowCloseButtons = true };
        if (!emptyRightGroup)
            _rightTabs.InsertPage(1, "Scratch", CreateEditorPage("Scratch", "This companion page stays in the right group."));
        if (emptyRightGroup)
        {
            _leftTabs.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(400));
            _leftTabs.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
            _rightTabs.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(400));
            _rightTabs.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        }
        else
        {
            _leftTabs.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Percentage(100));
            _rightTabs.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Percentage(100));
        }
        // Linking enables cross-group drag independently of same-group reordering.
        _rightTabs.AllowReordering = false;

        var heading = new Label { Text = "Retained tab transfer", FontSize = 24 };
        var instructions = new Label
        {
            Text = "Move the selected page between split groups. The editor document, selection and undo history stay attached."
        };
        var actions = new UiElement();
        actions.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        actions.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        actions.LocalStyle.Set(LayoutProperties.Gap, 8d);
        actions.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        _moveRight.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(200));
        _moveLeft.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(190));
        _moveRight.Click += (_, _) => Move(_leftTabs, "Moved selected page right.");
        _moveLeft.Click += (_, _) => Move(_rightTabs, "Moved selected page left.");
        actions.AddChild(_moveRight);
        actions.AddChild(_moveLeft);

        var split = new SplitContainer
        {
            Orientation = SplitOrientation.LeftRight,
            PreferredFirstSize = 440,
            FirstPaneMinimum = 180,
            SecondPaneMinimum = 180
        };
        split.FirstPane.Tag = "div";
        split.SecondPane.Tag = "div";
        if (!emptyRightGroup)
        {
            split.FirstPane.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Percentage(100));
            split.SecondPane.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Percentage(100));
        }
        split.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(0));
        _leftTabs.Parent?.RemoveChild(_leftTabs);
        split.FirstPane.AddChild(_leftTabs);
        split.SecondPane.AddChild(_rightTabs);
        split.LocalStyle.Set(LayoutProperties.FlexGrow, 1d);
        split.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
        split.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        _authored.Instance.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        _authored.Instance.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        _authored.Instance.LocalStyle.Set(LayoutProperties.FlexGrow, 1d);
        _authored.Instance.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
        _authored.Instance.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        _authored.Instance.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(0));

        _root.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        _root.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        _root.LocalStyle.Set(LayoutProperties.Gap, 10d);
        _root.LocalStyle.Set(LayoutProperties.PaddingTop, 16d);
        _root.LocalStyle.Set(LayoutProperties.PaddingRight, 16d);
        _root.LocalStyle.Set(LayoutProperties.PaddingBottom, 16d);
        _root.LocalStyle.Set(LayoutProperties.PaddingLeft, 16d);
        _root.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(940));
        _root.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(600));
        _root.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
        heading.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(34));
        heading.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        instructions.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(30));
        instructions.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        actions.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(38));
        actions.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        _status.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        _status.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        _root.AddChild(heading);
        _root.AddChild(instructions);
        _root.AddChild(actions);
        _root.AddChild(_status);
        _authored.Instance.AddChild(split);
        _root.AddChild(_authored.Instance);
    }

    public void Dispose()
    {
        _dockLink?.Dispose();
        _dockLink = null;
        _authored.Dispose();
        _root.Dispose();
    }

    internal void AttachWindow(UiWindow window) => _dockLink = window.LinkTabViews(_leftTabs, _rightTabs);

    internal void MoveLeftToRight() => Move(_leftTabs, "Moved selected page right.");
    internal void MoveRightToLeft() => Move(_rightTabs, "Moved selected page left.");

    private void Move(TabView source, string message)
    {
        if (source.SelectedIndex < 0)
        {
            _status.Text = "The source group is empty.";
            return;
        }
        UiElement page = source.GetPage(source.SelectedIndex);
        (_dockLink ?? throw new InvalidOperationException("The tab views are not linked to a window.")).MovePage(source, page);
        if (_emptyRightGroup)
            SetProofPageWrapperSizing(page);
        _status.Text = message;
    }

    private static void SetProofPageWrapperSizing(UiElement page)
    {
        UiElement wrapper = page.Parent ?? throw new InvalidOperationException("A transferred proof page has no TabView wrapper.");
        wrapper.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(0));
        wrapper.LocalStyle.Set(LayoutProperties.FlexGrow, 1d);
        wrapper.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
    }

    private static UiElement CreateEditorPage(string name, string text)
    {
        var page = new UiElement();
        page.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        page.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        page.LocalStyle.Set(LayoutProperties.Gap, 8d);
        page.LocalStyle.Set(LayoutProperties.PaddingTop, 8d);
        page.LocalStyle.Set(LayoutProperties.PaddingRight, 8d);
        page.LocalStyle.Set(LayoutProperties.PaddingBottom, 8d);
        page.LocalStyle.Set(LayoutProperties.PaddingLeft, 8d);
        page.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Percentage(100));
        page.LocalStyle.Set(LayoutProperties.BoxSizing, LayoutBoxSizing.BorderBox);
        var label = new Label { Text = name };
        var editor = new TextEditor { Text = text, Id = $"dock-editor-{name.Replace(' ', '-').ToLowerInvariant()}" };
        editor.LocalStyle.Set(LayoutProperties.FlexGrow, 1d);
        editor.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
        editor.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        page.AddChild(label);
        page.AddChild(editor);
        return page;
    }
}
