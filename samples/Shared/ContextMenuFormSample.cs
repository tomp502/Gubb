using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Playground;

internal sealed class ContextMenuFormSample : IDisposable
{
    private readonly Label _status = new() { Text = "Right-click the action button or focus it and press Shift+F10." };
    private readonly Button _target = new("Actions: all enabled");
    private readonly Button _restore = new("Restore target");
    private readonly TextEditor _firstEditor = new() { Text = "First editor: select text, then use Edit." };
    private readonly TextEditor _secondEditor = new() { Text = "Second editor is read-only; select text to copy." , IsReadOnly = true };
    private UiWindow? _window;
    private int _count;
    private int _actionMode;
    private bool _checkedChoice = true;
    private readonly bool _shortInitial;
    private readonly bool _compactMenuHeaders;
    private readonly bool _ownsRoot;
    private readonly bool _includeEditorViews;
    private readonly Button? _fileHeader;
    private readonly Button? _editHeader;
    private readonly Button? _viewHeader;
    private UiElement _targetContainer;

    internal UiRoot Root { get; }
    internal Button Target => _target;
    internal Button FileHeader => _fileHeader ?? throw new InvalidOperationException("The File menu header is available only in the menu-bar sample composition.");
    internal IReadOnlyList<UiMenuBarEntry> MenuBarEntries => _fileHeader is null || _editHeader is null || _viewHeader is null
        ? throw new InvalidOperationException("The menu bar is available only in the menu-bar sample composition.")
        : Array.AsReadOnly<UiMenuBarEntry>([
            new(_fileHeader, FileItems), new(_editHeader, EditItems), new(_viewHeader, ViewItems)]);
    internal Button Restore => _restore;
    internal TextEditor FirstEditor => _firstEditor;
    internal Label Status => _status;
    internal IReadOnlyList<ControlPlacement> InitialPlacements { get; }
    internal IReadOnlyList<UiMenuItem> Actions => CreateActions(includeEditCommands: false);

    private IReadOnlyList<UiMenuItem> FileItems() => CreateActions(_shortInitial);

    private IReadOnlyList<UiMenuItem> CreateActions(bool includeEditCommands)
    {
        IReadOnlyList<UiMenuItem> editGroup = includeEditCommands
            ? Array.AsReadOnly<UiMenuItem>([new UiMenuSeparator(), .. EditItems()])
            : Array.Empty<UiMenuItem>();

        return Array.AsReadOnly<UiMenuItem>([
        MenuAction("Update status", () => SetStatus($"Menu action invoked {++_count} time(s)."), first: true) with { IsChecked = _checkedChoice, IsCheckable = true },
        new UiMenuSeparator() with { Label = "ignored", Enabled = true },
        new UiSubmenu("Status and count", _actionMode != 2, Array.AsReadOnly<UiMenuItem>([
            MenuAction("Update status", () => SetStatus($"Menu action invoked {++_count} time(s)."), first: true) with { IsChecked = _checkedChoice, IsCheckable = true },
            new UiMenuSeparator(),
            new UiMenuSeparator(),
            MenuAction("Checked choice (callback leaves it unchanged)", () => SetStatus($"Checked choice remains {(_checkedChoice ? "checked" : "unchecked")}.")) with { IsChecked = _checkedChoice, IsCheckable = true },
            MenuAction("Toggle sample checked choice", () => { _checkedChoice = !_checkedChoice; SetStatus("Sample checked choice changed; reopen the menu to see it."); }) with { IsChecked = _checkedChoice, IsCheckable = true },
            MenuAction("Show current action count", () => SetStatus($"Menu actions invoked {_count} time(s).")),
            MenuAction("Record a sample change", () => SetStatus($"Sample change recorded {++_count} time(s).")),
            MenuAction("Reset action count", () => { _count = 0; SetStatus("Menu action count reset."); }),
            MenuAction("Add ten to action count", () => { _count += 10; SetStatus($"Menu action count is {_count}."); }),
            MenuAction("Subtract one from action count", () => { _count = Math.Max(0, _count - 1); SetStatus($"Menu action count is {_count}."); }),
            MenuAction("Clear status", () => SetStatus("Status cleared.")),
            MenuAction("Show action availability mode", ShowActionMode),
            MenuAction("Describe the current sample state", DescribeSample),
            MenuAction("Show target availability", ShowTargetState),
            MenuAction("Show a deliberately long sample status message", () => SetStatus("The long menu caption is clipped when the popup is constrained.")),
            MenuAction("Record target and action count", () => SetStatus($"Target: {(TargetAvailable ? "available" : "removed")}; action count: {_count}.")),
            MenuAction("Increment action count", () => SetStatus($"Menu action invoked {++_count} time(s).")),
            MenuAction("Show menu navigation help", () => SetStatus("Use Up and Down to select an action, then Enter to run it.")),
            new UiMenuSeparator()
        ])),
        new UiSubmenu("Target and window", _actionMode != 2, Array.AsReadOnly<UiMenuItem>([
            MenuAction("Show target state", ShowTargetState, first: true),
            MenuAction("Restore target", RestoreTarget),
            MenuAction("Remove target", RemoveTarget),
            MenuAction("Set all actions enabled", () => SetActionMode(0)),
            MenuAction("Disable the first action", () => SetActionMode(1)),
            MenuAction("Disable all actions", () => SetActionMode(2)),
            MenuAction("Show target caption", () => SetStatus($"Target caption: {_target.Caption}")),
            MenuAction("Set target caption to Actions", () => { _target.Caption = "Actions"; SetStatus("Target caption changed to Actions."); }),
            MenuAction("Restore the standard target caption", RestoreTargetCaption),
            MenuAction("Show restore button state", () => SetStatus(_restore.Parent is null ? "The restore button is detached." : "The restore button is available.")),
            MenuAction("Describe target parent", () => SetStatus($"Target parent: {(TargetAvailable ? "sample container" : "none")}.")),
            MenuAction("Record target availability", () => { _count++; ShowTargetState(); }),
            MenuAction("Explain target recovery", () => SetStatus("Use Restore target to put the Actions button back in the sample.")),
            MenuAction("Close window", () => CloseRequested?.Invoke())
        ])),
        new UiMenuSeparator(),
        new UiMenuSeparator(),
        MenuAction("Show current action count", () => SetStatus($"Menu actions invoked {_count} time(s).")),
        MenuAction("Record a sample change", () => SetStatus($"Sample change recorded {++_count} time(s).")),
        MenuAction("Show target state", ShowTargetState),
        MenuAction("Reset action count", () => { _count = 0; SetStatus("Menu action count reset."); }),
        MenuAction("Describe the current sample state", DescribeSample),
        MenuAction("Show a deliberately long sample status message", () => SetStatus("The long menu caption is clipped when the popup is constrained.")),
        MenuAction("Clear status", () => SetStatus("Status cleared.")),
        MenuAction("Add ten to action count", () => { _count += 10; SetStatus($"Menu action count is {_count}."); }),
        MenuAction("Show action availability mode", ShowActionMode),
        MenuAction("Restore target", RestoreTarget),
        .. editGroup,
        MenuAction("Show menu navigation help", () => SetStatus("Use Up and Down to select an action, then Enter to run it.")),
        MenuAction("Remove target", RemoveTarget),
        MenuAction("Close window", () => CloseRequested?.Invoke()),
        new UiMenuSeparator()
        ]);
    }
    internal event Action? CloseRequested;

    internal ContextMenuFormSample(UiRoot? root = null, bool includeMenuBar = false, bool shortInitial = false,
        bool includeEditorViews = true, bool compactMenuHeaders = false)
    {
        _ownsRoot = root is null;
        _shortInitial = shortInitial;
        _compactMenuHeaders = compactMenuHeaders;
        _includeEditorViews = includeEditorViews;
        Root = root ?? new UiRoot();
        _targetContainer = Root;
        if (includeMenuBar)
        {
            _status.Text = "Use File for application actions, or right-click the action button for its context menu.";
            _fileHeader = new Button("File");
            _editHeader = new Button("Edit");
            _viewHeader = new Button("View");
            Root.AddChild(_fileHeader);
            Root.AddChild(_editHeader);
            Root.AddChild(_viewHeader);
        }
        if (shortInitial)
        {
            if (_fileHeader is not null) _fileHeader.Id = "file";
            if (_editHeader is not null) _editHeader.Id = "edit";
            _status.Id = "menu-status";
            _target.Id = "menu-target";
        }
        Root.AddChild(_status);
        Root.AddChild(_target);
        Root.AddChild(_restore);
        if (_includeEditorViews)
        {
            Root.AddChild(_firstEditor);
            Root.AddChild(_secondEditor);
        }
        _target.Click += (_, _) =>
        {
            _actionMode = (_actionMode + 1) % 3;
            _target.Caption = _actionMode switch { 0 => "Actions: all enabled", 1 => "Actions: first disabled", _ => "Actions: all disabled" };
            SetStatus(_actionMode switch { 0 => "All menu actions are enabled.", 1 => "The first menu action is disabled.", _ => "All menu actions are disabled." });
        };
        _restore.Click += (_, _) =>
        {
            if (!ReferenceEquals(_target.Parent, _targetContainer))
            {
                (_target.Parent as UiElement)?.RemoveChild(_target);
                _targetContainer.AddChild(_target);
            }
            SetStatus("Target restored.");
        };
        InitialPlacements = Layout(new LogicalBounds(0, 0, 800, shortInitial ? 400 : 500));
    }

    private bool TargetAvailable => ReferenceEquals(_target.Parent, _targetContainer);

    private IReadOnlyList<UiMenuItem> EditItems() => Array.AsReadOnly<UiMenuItem>([
        ClipboardAction("Copy first editor", _firstEditor, TextClipboardCommand.Copy),
        ClipboardAction("Cut first editor", _firstEditor, TextClipboardCommand.Cut),
        ClipboardAction("Paste first editor", _firstEditor, TextClipboardCommand.Paste),
        ClipboardAction("Copy second editor", _secondEditor, TextClipboardCommand.Copy),
        ClipboardAction("Cut second editor", _secondEditor, TextClipboardCommand.Cut),
        ClipboardAction("Paste second editor", _secondEditor, TextClipboardCommand.Paste),
        new UiMenuAction("Undo sample change", true, () => SetStatus("There is no sample change to undo.")),
        new UiMenuAction("Redo sample change", true, () => SetStatus("There is no sample change to redo.")),
        new UiMenuSeparator(),
        new UiMenuAction("Toggle checked choice", true, () => { _checkedChoice = !_checkedChoice; SetStatus("Checked choice changed; reopen the menu to see it."); }) { IsChecked = _checkedChoice, IsCheckable = true }]);

    private IReadOnlyList<UiMenuItem> ViewItems() => Array.AsReadOnly<UiMenuItem>([
        new UiMenuAction("Show action count", true, () => SetStatus($"Menu actions invoked {_count} time(s).")),
        new UiMenuAction("Show target state", true, ShowTargetState),
        new UiMenuSeparator(),
        new UiMenuAction("Show menu help", true, () => SetStatus("Use Left and Right to switch menus, Up and Down to select, and Escape to close."))]);

    private UiMenuAction MenuAction(string label, Action invoke, bool first = false) =>
        new(label, _actionMode != 2 && (!first || _actionMode != 1), invoke);

    private UiMenuAction ClipboardAction(string label, TextEditor editor, TextClipboardCommand command)
    {
        UiWindow? window = _window;
        bool enabled = window?.Clipboard.CanExecute(editor, command) == true;
        return new(label, enabled, () =>
        {
            bool admitted = _window?.Clipboard.TryExecute(editor, command) == true;
            SetStatus(admitted ? $"{label} admitted." : $"{label} was rejected as stale or ineligible.");
        });
    }

    internal void Bind(UiWindow window) => _window = window;
    private void DescribeSample() => SetStatus($"Action count: {_count}; target: {(TargetAvailable ? "available" : "removed")}.");

    private void ShowTargetState() => SetStatus(TargetAvailable ? "The Actions button is available." : "The Actions button has been removed.");

    private void ShowActionMode() => SetStatus(_actionMode switch
    {
        0 => "All menu actions are enabled.",
        1 => "The first menu action is disabled.",
        _ => "All menu actions are disabled."
    });

    private void SetActionMode(int mode)
    {
        _actionMode = mode;
        _target.Caption = mode switch { 0 => "Actions: all enabled", 1 => "Actions: first disabled", _ => "Actions: all disabled" };
        ShowActionMode();
    }

    private void RestoreTarget()
    {
        if (!TargetAvailable)
        {
            (_target.Parent as UiElement)?.RemoveChild(_target);
            _targetContainer.AddChild(_target);
        }
        SetStatus("Target restored.");
    }

    private void RemoveTarget()
    {
        (_target.Parent as UiElement)?.RemoveChild(_target);
        SetStatus("Target removed; menu closed safely.");
    }

    private void RestoreTargetCaption()
    {
        _target.Caption = _actionMode switch { 0 => "Actions: all enabled", 1 => "Actions: first disabled", _ => "Actions: all disabled" };
        SetStatus("Target caption restored for the current action mode.");
    }

    internal IReadOnlyList<ControlPlacement> Layout(LogicalBounds viewport)
    {
        double width = Math.Min(360, viewport.Width);
        double editorWidth = Math.Max(0, Math.Min(600, viewport.Width - 32));
        double buttonWidth = Math.Min(150, width);
        double buttonY = Math.Min(90, Math.Max(0, viewport.Height - 92));
        double topOffset = _fileHeader is null ? 0 : _compactMenuHeaders ? 24 : 32;
        var placements = new List<ControlPlacement>();
        if (_fileHeader is not null)
            placements.Add(new(_fileHeader, _compactMenuHeaders
                ? new LogicalBounds(2, 2, 32, 20)
                : new LogicalBounds(8, 2, 56, 28)));
        if (_editHeader is not null)
            placements.Add(new(_editHeader, _compactMenuHeaders
                ? new LogicalBounds(34, 2, 34, 20)
                : new LogicalBounds(68, 2, 56, 28)));
        if (_viewHeader is not null)
            placements.Add(new(_viewHeader, _compactMenuHeaders
                ? new LogicalBounds(68, 2, 42, 20)
                : new LogicalBounds(128, 2, 56, 28)));
        placements.Add(new(_status, new LogicalBounds(16, 18 + topOffset, width, 34)));
        if (!Root.IsDisposed && ReferenceEquals(_target.Parent, Root))
            placements.Add(new(_target, new LogicalBounds(16, buttonY + topOffset, buttonWidth, 40)));
        placements.Add(new(_restore, new LogicalBounds(16, Math.Min(buttonY + 48 + topOffset, Math.Max(0, viewport.Height - 44)), buttonWidth, 40)));
        if (_includeEditorViews)
        {
            placements.Add(new(_firstEditor, new LogicalBounds(16, Math.Min(220 + topOffset, Math.Max(0, viewport.Height - 190)), editorWidth, 88)));
            placements.Add(new(_secondEditor, new LogicalBounds(16, Math.Min(324 + topOffset, Math.Max(0, viewport.Height - 94)), editorWidth, 88)));
        }
        return Array.AsReadOnly(placements.ToArray());
    }

    internal void SetStatus(string text)
    {
        if (!Root.IsDisposed && _status.Parent is UiElement parent && parent.Children.Contains(_status)) _status.Text = text;
    }

    internal void SetTargetContainer(UiElement container)
    {
        ArgumentNullException.ThrowIfNull(container);
        if (!ReferenceEquals(_target.Parent, container))
            throw new InvalidOperationException("The menu target must be moved into its container before updating the adapter.");
        _targetContainer = container;
    }

    public void Dispose()
    {
        if (!_includeEditorViews)
        {
            _firstEditor.Dispose();
            _secondEditor.Dispose();
        }
        if (_ownsRoot) Root.Dispose();
    }
}
