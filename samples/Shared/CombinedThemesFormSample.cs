using System.ComponentModel;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Themes;
using Gubb.Ui;

namespace Gubb.Playground;

internal enum OsAppearanceState { Light, Dark, NoPreference, Unavailable }

internal sealed class CombinedThemesFormSample : IDisposable
{
    private readonly (string Name, StyleSheet Sheet)[] _themes;
    private readonly ToolBar _toolbar;
    private readonly Label _status;
    private readonly Label _osAppearance;
    private readonly Button _counter;
    private readonly Button _disableScroll;
    private readonly Button _helpHeader;
    private readonly List<IDisposable> _galleryBindings = [];
    private readonly UiElement _contentSlot;
    private readonly UiElement[] _categoryPages;
    private readonly Button[] _categoryButtons;
    private readonly Expander _layoutExpander;
    private readonly ScrollPanel _scrollPanel;
    private readonly ScrollPanel _demoScroll;
    private PreparedUi? _preparedControlsLifetime;
    private readonly StyleSheet _layoutSheet;
    private CombinedThemesDialogSample? _openChild;
    private bool _applyingTheme;
    private readonly bool _messageBoxTestProof;
    private bool _closing;
    private bool _openRequested;
    private int _themeIndex = 2;
    private bool _followsOs;
    private bool _hasOsReport;
    private OsAppearanceState _osState = OsAppearanceState.Unavailable;
    private int _clicks;
    private UiWindow? _messageDialogOwner;
    private IDisposable? _messageDialogMenu;

    internal UiRoot Root { get; } = new();
    internal ContextMenuFormSample Menu { get; }
    internal event Action? OpenRequested;
    internal event Action? ThemeChanged;
    internal string CurrentThemeName => _followsOs ? "Follow OS" : _themes[_themeIndex].Name;

    internal void ToggleTabsExpanded()
    {
        SelectCategory("layout");
        _layoutExpander.IsExpanded = !_layoutExpander.IsExpanded;
    }

    internal CombinedThemesFormSample() : this(includeMessageBoxTestAction: false) { }

    internal CombinedThemesFormSample(bool includeMessageBoxTestAction, bool captionThemeSwitchTestProof = false)
    {
        _messageBoxTestProof = includeMessageBoxTestAction;
        var styles = LoadStyles();
        _themes = styles.Themes;
        if (captionThemeSwitchTestProof)
        {
            _themeIndex = Array.FindIndex(_themes, theme => theme.Name == "Windows XP Blue");
            if (_themeIndex < 0) throw new InvalidOperationException("The combined theme gallery does not include Windows XP Blue.");
        }
        _layoutSheet = styles.LayoutSheet;
        Menu = new ContextMenuFormSample(Root, includeEditorViews: false);
        var preparedControls = PrepareAuthoredControls(styles.Description);
        _scrollPanel = preparedControls.ScrollPanel;
        _toolbar = preparedControls.Toolbar;
        _counter = preparedControls.Counter;
        _disableScroll = preparedControls.DisableScroll;
        _helpHeader = preparedControls.HelpHeader;
        _status = preparedControls.Status;
        _osAppearance = preparedControls.ThemeReadout;
        _contentSlot = preparedControls.ContentSlot;
        _categoryPages = preparedControls.CategoryPages;
        _categoryButtons = preparedControls.CategoryButtons;
        _layoutExpander = preparedControls.LayoutExpander;
        _demoScroll = preparedControls.DemoScroll;
        BuildTree(_layoutSheet);
        Root.SetThemeStyleSheets([_themes[_themeIndex].Sheet]);
        SelectCategory("essentials");
    }

    internal void SelectNextTheme()
    {
        if (_closing || _applyingTheme || Root.IsDisposed) return;
        if (_followsOs)
        {
            _followsOs = false;
            SetTheme(0, "Gubb Light");
            return;
        }
        if (_themeIndex + 1 < _themes.Length)
        {
            int next = _themeIndex + 1;
            SetTheme(next, _themes[next].Name);
            return;
        }
        _followsOs = true;
        SetTheme(_osState == OsAppearanceState.Dark ? 1 : 0, "Follow OS");
    }

    internal void ReportOsAppearance(OsAppearanceState state, string reason)
    {
        if (_closing || Root.IsDisposed) return;
        _hasOsReport = true;
        _osState = state;
        _ = reason;
        if (_followsOs) SetTheme(_osState == OsAppearanceState.Dark ? 1 : 0, "Follow OS");
        else UpdateAppearanceReadout();
    }

    private void SetTheme(int index, string selection)
    {
        _applyingTheme = true;
        try
        {
            bool changed = _themeIndex != index;
            _themeIndex = index;
            if (changed || Root.ThemeStyleSheets.Count == 0) Root.SetThemeStyleSheets([_themes[index].Sheet]);
            if (_closing || Root.IsDisposed) return;
            if (changed) _openChild?.ApplyTheme(_themes[index].Sheet);
            if (_closing || Root.IsDisposed) return;
            ThemeChanged?.Invoke();
            UpdateAppearanceReadout();
            SetStatus($"Theme: {selection}. Values, focus and editor undo history are retained.");
        }
        finally { _applyingTheme = false; }
    }

    private void UpdateAppearanceReadout()
    {
        if (!Root.IsDisposed)
            _osAppearance.Text = _hasOsReport
                ? $"Theme: {_themes[_themeIndex].Name} · OS: {_osState}"
                : $"Theme: {_themes[_themeIndex].Name}";
    }

    internal bool TakeOpenRequest()
    {
        bool requested = _openRequested;
        _openRequested = false;
        return requested;
    }

    internal CombinedThemesDialogSample CreateDialog()
    {
        if (_closing || Root.IsDisposed) throw new ObjectDisposedException(nameof(CombinedThemesFormSample));
        if (_openChild is not null) return _openChild;
        return _openChild = new(this, _themes[_themeIndex].Sheet, _layoutSheet);
    }

    internal void BeginClosing(CombinedThemesDialogSample child)
    {
        if (!ReferenceEquals(_openChild, child)) return;
        child.BeginClosing();
    }

    internal void DialogDisposed(CombinedThemesDialogSample child)
    {
        if (ReferenceEquals(_openChild, child)) _openChild = null;
    }

    internal void Complete(OwnedDialogSample.Result result, bool ownerAlive)
    {
        if (!ownerAlive) return;
        string text = result.Kind == OwnedDialogSample.OutcomeKind.Accepted
            ? $"Dialog accepted: {result.Value}"
            : $"Dialog ended: {result.Kind}";
        SetStatus(text);
    }

    internal void SetStatus(string text)
    {
        if (!Root.IsDisposed && _status.Parent is UiElement parent && parent.Children.Contains(_status)) _status.Text = text;
    }

    internal void AttachMessageDialogMenu(UiWindow window)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (_messageDialogMenu is not null) throw new InvalidOperationException("The message dialog menu is already attached.");
        _messageDialogOwner = window;
        _messageDialogMenu = window.RegisterMenuBar(_helpHeader, CreateMessageDialogActions);
        window.Closed += (_, _) =>
        {
            _messageDialogMenu?.Dispose();
            _messageDialogMenu = null;
            _messageDialogOwner = null;
        };
    }

    private IReadOnlyList<UiMenuItem> CreateMessageDialogActions() =>
    [
        new UiMenuAction("About Gubb", true, () => StartMessageDialog("About Gubb",
            "Gubb is a native GUI toolkit with HTML and CSS authoring.")),
        new UiMenuAction("Long report", true, () => StartMessageDialog("Build report",
            "Build report\n\nThe application owns its message text and decides what the report says. " +
            "This plain text wraps inside the owned window and keeps its OK action visible while the body scrolls.\n\n" +
            "The message can include explicit lines, such as the build version and a short explanation. " +
            "The window uses the owner theme and returns focus to the eligible control that opened Help.\n\n" +
            "The report remains ordinary text. It does not interpret markup or expose renderer failures.")),
        new UiMenuAction("Long error (OK/Cancel)", true, () => StartMessageBox(
            UiMessageBoxOptions.ForButtons("Build report", "The build reported an error.\n\n" +
                "This longer plain-text message wraps and scrolls while the action row stays available. " +
                "The message box uses the selected owner theme and reports an action ID after it closes.",
                UiMessageBoxKind.Error, UiMessageBoxButtonSet.OkCancel))),
        new UiMenuAction("Question (Yes/No)", true, StartConfirmationMessageBox),
        new UiMenuAction("App-labelled choices", true, () => StartMessageBox(new UiMessageBoxOptions(
            "Unsaved changes", "Choose what to do with the current document.", UiMessageBoxKind.Warning,
            [new UiPromptAction("save", "Save"), new UiPromptAction("discard", "Discard"), new UiPromptAction("cancel", "Cancel")],
            defaultActionId: "cancel", safeActionId: "cancel"))),
        new UiMenuAction("Check duplicate start", true, StartDuplicateMessageDialog)
    ];

    private void StartMessageDialog(string title, string message)
    {
        UiPromptStartResult result = _messageDialogOwner?.TryShowMessageDialog(title, message) ?? UiPromptStartResult.Unavailable;
        SetStatus(result switch
        {
            UiPromptStartResult.Started => "Message window started.",
            UiPromptStartResult.Busy => "Message window busy.",
            _ => "Message window unavailable."
        });
    }

    private void StartMessageBox(UiMessageBoxOptions options)
    {
        UiPromptStartResult result = _messageDialogOwner?.TryShowMessageBox(options,
            actionId => SetStatus($"Message box action: {actionId}.")) ?? UiPromptStartResult.Unavailable;
        SetStatus(result switch
        {
            UiPromptStartResult.Started => "Message box started.",
            UiPromptStartResult.Busy => "Message box busy.",
            _ => "Message box unavailable."
        });
    }

    private void StartConfirmationMessageBox() => StartMessageBox(
        UiMessageBoxOptions.ForButtons("Confirm operation", "Continue with the requested operation?",
            UiMessageBoxKind.Question, UiMessageBoxButtonSet.YesNo));

    private void StartDuplicateMessageDialog()
    {
        UiWindow? owner = _messageDialogOwner;
        if (owner is null) { SetStatus("Message window unavailable."); return; }
        UiPromptStartResult first = owner.TryShowMessageDialog("About Gubb", "Gubb is a native GUI toolkit.");
        UiPromptStartResult second = first == UiPromptStartResult.Started
            ? owner.TryShowMessageDialog("About Gubb", "This request should be busy while the first message window is open.")
            : first;
        SetStatus($"Message window {first}; second request {second}.");
    }

    public void Dispose()
    {
        _closing = true;
        _openChild?.BeginClosing();
        _openChild?.Dispose();
        Menu.Dispose();
        foreach (IDisposable binding in _galleryBindings) binding.Dispose();
        _galleryBindings.Clear();
        Root.Dispose();
        _preparedControlsLifetime?.Dispose();
        _preparedControlsLifetime = null;
    }

    private void BuildTree(StyleSheet layoutSheet)
    {
        try
        {
            BuildTreeCore(layoutSheet);
        }
        catch (Exception failure)
        {
            Exception? cleanupFailure = null;
            foreach (IDisposable binding in _galleryBindings)
            {
                try { binding.Dispose(); }
                catch (Exception error) { cleanupFailure = Combine(cleanupFailure, error); }
            }
            _galleryBindings.Clear();
            try { Root.Dispose(); }
            catch (Exception error) { cleanupFailure = Combine(cleanupFailure, error); }
            try { _preparedControlsLifetime?.Dispose(); }
            catch (Exception error) { cleanupFailure = Combine(cleanupFailure, error); }
            _preparedControlsLifetime = null;
            if (cleanupFailure is not null)
                throw new AggregateException("Combined theme setup failed and its prepared UI cleanup also failed.", failure, cleanupFailure);
            throw;
        }
    }

    private void BuildTreeCore(StyleSheet layoutSheet)
    {
        Root.AddClass("gubb-surface");
        Root.AddClass("combined-root");
        foreach (UiElement menuChild in new UiElement[] { (UiElement)Menu.Status, Menu.Target, Menu.Restore })
            Root.Remove(menuChild);
        Root.Add(_preparedControlsLifetime!.Instance);
        UiElement filesPage = _categoryPages[7];
        UiElement menuActions = _categoryPages[7].Children.OfType<UiElement>()
            .Single(element => element.Id == "gallery-menu-actions");
        menuActions.Add(Menu.Target);
        menuActions.Add(Menu.Restore);
        filesPage.Add(Menu.Status);
        Menu.SetTargetContainer(menuActions);
        Menu.Target.AddClass("combined-menu-target");
        Menu.Restore.AddClass("combined-menu-restore");
        Menu.Status.AddClass("combined-menu-status");
        Root.SetStyleSheets([layoutSheet]);
        UpdateAppearanceReadout();
        if (_messageBoxTestProof)
        {
            _toolbar.AddClass("combined-header-actions-proof");
            var messageBoxTest = new Button("Message box") { Id = "combined-message-box-test", Tag = "button" };
            messageBoxTest.AddClass("combined-button");
            messageBoxTest.AddClass("combined-header-button");
            messageBoxTest.Click += (_, _) => StartConfirmationMessageBox();
            _toolbar.Add(messageBoxTest);
        }
    }

    internal void MeasureViewportHeight()
    {
        if (_closing || Root.IsDisposed || !_scrollPanel.IsEnabled || !Root.TryGetLayout(_contentSlot, out LayoutBox box)) return;
        double height = Math.Max(1, box.ContentBox.Height);
        if (_scrollPanel.ViewportHeight != height) _scrollPanel.ViewportHeight = height;
    }

    private void SelectCategory(string key)
    {
        string[] keys = ["essentials", "text", "data", "pickers", "layout", "display", "binding", "files"];
        int selected = Array.IndexOf(keys, key);
        if (selected < 0) return;
        for (int i = 0; i < keys.Length; i++)
        {
            if (i == selected)
            {
                _categoryPages[i].RemoveClass("combined-gallery-page-inactive");
                _categoryButtons[i].AddClass("gallery-nav-selected");
            }
            else
            {
                _categoryPages[i].AddClass("combined-gallery-page-inactive");
                _categoryButtons[i].RemoveClass("gallery-nav-selected");
            }
        }
        if (!Root.IsDisposed) _scrollPanel.Viewport.ScrollTo(0);
    }

    private void AttachGallerySamples(UiInstance instance)
    {
        var model = new GalleryBindingModel();
        TextBox text = instance.Find<TextBox>("gallery-binding-text") ?? throw new InvalidDataException("The binding TextBox is missing.");
        CheckBox check = instance.Find<CheckBox>("gallery-binding-check") ?? throw new InvalidDataException("The binding CheckBox is missing.");
        Label readout = instance.Find<Label>("gallery-binding-readout") ?? throw new InvalidDataException("The binding Label is missing.");
        Button update = instance.Find<Button>("gallery-binding-update") ?? throw new InvalidDataException("The binding Button is missing.");
        Label buttonWitness = instance.Find<Label>("gallery-button-label") ?? throw new InvalidDataException("The gallery Button witness Label is missing.");
        Button galleryButton = instance.Find<Button>("gallery-button") ?? throw new InvalidDataException("The gallery Button is missing.");
        galleryButton.Click += (_, _) => buttonWitness.Text = "Applied";
        _galleryBindings.Add(UiBinding.BindText(text, model, nameof(GalleryBindingModel.Text), source => source.Text,
            (source, value) => source.Text = value));
        _galleryBindings.Add(UiBinding.BindChecked(check, model, nameof(GalleryBindingModel.Checked), source => source.Checked,
            (source, value) => source.Checked = value));
        _galleryBindings.Add(new SampleLabelBinding<GalleryBindingModel>(readout, model, nameof(GalleryBindingModel.Readout),
            source => source.Readout, (target, value) => target.Text = value));
        update.Click += (_, _) => { model.Text = "From model"; model.Checked = true; };

        UiElement fileBrowserSlot = instance.Find<UiElement>("gallery-file-browser")
            ?? throw new InvalidDataException("The FileBrowser starter slot is missing.");
        if (fileBrowserSlot.Parent is not UiElement parent || !parent.Remove(fileBrowserSlot))
            throw new InvalidDataException("The FileBrowser starter slot could not be replaced.");
        fileBrowserSlot.Dispose();
        var fileBrowser = new UiFileBrowser(AppContext.BaseDirectory) { Id = "gallery-file-browser" };
        fileBrowser.AddClass("combined-gallery-browser-frame");
        fileBrowser.AddClass("combined-composite");
        parent.Add(fileBrowser);
    }

    private sealed class GalleryBindingModel : INotifyPropertyChanged
    {
        private string _text = "Original";
        private bool _checked;
        public event PropertyChangedEventHandler? PropertyChanged;
        internal string Text
        {
            get => _text;
            set
            {
                if (_text == value) return;
                _text = value;
                PropertyChanged?.Invoke(this, new(nameof(Text)));
                PropertyChanged?.Invoke(this, new(nameof(Readout)));
            }
        }
        internal bool Checked
        {
            get => _checked;
            set
            {
                if (_checked == value) return;
                _checked = value;
                PropertyChanged?.Invoke(this, new(nameof(Checked)));
                PropertyChanged?.Invoke(this, new(nameof(Readout)));
            }
        }
        internal string Readout => $"{Text} | {(Checked ? "On" : "Off")}";
    }

    private static ( (string Name, StyleSheet Sheet)[] Themes, StyleSheet LayoutSheet, CompiledUiDescription Description) LoadStyles()
    {
        const string resourceName = "Gubb.Playground.CombinedThemes.CustomCombined.gubb";
        using var stream = typeof(CombinedThemesFormSample).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"The combined theme resource '{resourceName}' is missing.");
        var description = CompiledUiCodec.Read(stream);
        var registry = CompiledUiRegistry.CreateDefault();
        var layoutRules = description.Rules.Where(rule => rule.DiagnosticSelectorText is { } selector &&
            (selector.StartsWith(".combined-", StringComparison.Ordinal) || selector == ".gallery-nav-selected")).ToArray();
        if (layoutRules.Length == 0)
            throw new InvalidDataException("The combined stylesheet does not contain its authored layout rules.");
        var themeRules = description.Rules.Except(layoutRules).ToArray();
        var customTheme = CompiledUiLoader.LoadStyleSheet(new CompiledUiDescription(description.Nodes, themeRules), registry);
        var layout = CompiledUiLoader.LoadStyleSheet(new CompiledUiDescription(description.Nodes, layoutRules), registry);
        return (
        [
            ("Gubb Light", SuppliedThemes.GubbLight),
            ("Gubb Dark", SuppliedThemes.GubbDark),
            ("WinForms Light", SuppliedThemes.WinFormsLight),
            ("WinForms Dark", SuppliedThemes.WinFormsDark),
            ("Windows XP Blue", SuppliedThemes.WindowsXpBlue),
            ("Windows 7", SuppliedThemes.Windows7),
            ("Custom", customTheme),
            ("Gubb", SuppliedThemes.Gubb)
        ], layout, description);
    }

    private static Exception Combine(Exception? accumulated, Exception next) =>
        accumulated is null ? next : new AggregateException(accumulated, next);

    private (ToolBar Toolbar, Button ThemeButton, Button OpenDialog, Button Counter, Button HelpHeader,
        Label Status, Label ThemeReadout, UiElement ContentSlot, UiElement[] CategoryPages,
        Button[] CategoryButtons, Expander LayoutExpander, ScrollPanel ScrollPanel,
        Button DisableScroll, ScrollPanel DemoScroll)
        PrepareAuthoredControls(CompiledUiDescription description)
    {
        var handlers = new Dictionary<string, EventHandler>(StringComparer.Ordinal)
        {
            ["switch-theme"] = (_, _) => SelectNextTheme(),
            ["open-dialog"] = (_, _) =>
            {
                if (OpenRequested is null) _openRequested = true;
                else OpenRequested.Invoke();
            },
            ["counter"] = (_, _) => _counter.Caption = $"Clicks: {++_clicks}",
            ["disable-scroll"] = (_, _) =>
            {
                bool enabled = !_demoScroll.Viewport.IsEnabled;
                _demoScroll.Viewport.IsEnabled = enabled;
                _demoScroll.VerticalScrollBar.IsEnabled = enabled;
                _disableScroll.Caption = enabled ? "Disable scrollbar" : "Enable scrollbar";
                SetStatus(enabled ? "ScrollPanel enabled." : "ScrollPanel disabled by the application.");
            },
            ["gallery-link"] = (_, _) => SetStatus("Gallery LinkLabel activated."),
            ["gallery-essentials"] = (_, _) => SelectCategory("essentials"),
            ["gallery-text"] = (_, _) => SelectCategory("text"),
            ["gallery-data"] = (_, _) => SelectCategory("data"),
            ["gallery-pickers"] = (_, _) => SelectCategory("pickers"),
            ["gallery-layout"] = (_, _) => SelectCategory("layout"),
            ["gallery-display"] = (_, _) => SelectCategory("display"),
            ["gallery-binding"] = (_, _) => SelectCategory("binding"),
            ["gallery-files"] = (_, _) => SelectCategory("files")
        };
        var preparedDescription = new CompiledUiDescription(description.Nodes, [], description.RootNodeIndex);
        PreparedUi? prepared = null;
        try
        {
            prepared = CompiledUiLoader.PrepareForRoot(Root, preparedDescription, handlers);
            UiInstance instance = prepared.Instance;
            ToolBar toolbar = instance.Find<ToolBar>("combined-toolbar")
                ?? throw new InvalidDataException("The combined theme source did not prepare its header ToolBar.");
            ScrollPanel scrollPanel = instance.Find<ScrollPanel>("combined-scroll-panel")
                ?? throw new InvalidDataException("The combined theme source did not prepare its catalogue ScrollPanel.");
            UiElement contentSlot = instance.Find<UiElement>("combined-content-slot")
                ?? throw new InvalidDataException("The combined theme source did not prepare its content slot.");
            TabView tabs = instance.Find<TabView>("combined-tabs")
                ?? throw new InvalidDataException("The Layout page did not prepare its TabView.");
            Expander layoutExpander = instance.Find<Expander>("gallery-expander")
                ?? throw new InvalidDataException("The Layout page did not prepare its Expander.");
            layoutExpander.HeaderButton.Id = "gallery-expander-header";
            Button themeButton = instance.Find<Button>("theme-switch-button")
                ?? throw new InvalidDataException("The header did not prepare its theme Button.");
            Button openDialog = instance.Find<Button>("open-dialog-button")
                ?? throw new InvalidDataException("The header did not prepare its dialog Button.");
            Button counter = instance.Find<Button>("counter-button")
                ?? throw new InvalidDataException("The Essentials page did not prepare its counter Button.");
            Button disableScroll = instance.Find<Button>("scrollbar-button")
                ?? throw new InvalidDataException("The Layout page did not prepare its scrollbar Button.");
            Button helpHeader = instance.Find<Button>("combined-help")
                ?? throw new InvalidDataException("The header did not prepare its Help Button.");
            Label status = instance.Find<Label>("combined-status")
                ?? throw new InvalidDataException("The shell did not prepare its status Label.");
            Label themeReadout = instance.Find<Label>("combined-theme-readout")
                ?? throw new InvalidDataException("The header did not prepare its theme readout.");
            string[] keys = ["essentials", "text", "data", "pickers", "layout", "display", "binding", "files"];
            UiElement[] pages = keys.Select(key => instance.Find<UiElement>($"gallery-page-{key}")
                ?? throw new InvalidDataException($"The {key} category page is missing.")).ToArray();
            Button[] nav = keys.Select(key => instance.Find<Button>($"gallery-nav-{key}")
                ?? throw new InvalidDataException($"The {key} navigation Button is missing.")).ToArray();
            Button[] toolbarButtons = toolbar.Children.OfType<Button>().ToArray();
            if (tabs.PageCount != 2 || toolbarButtons.Length != 3 ||
                !ReferenceEquals(toolbarButtons[0], themeButton) || !ReferenceEquals(toolbarButtons[1], openDialog) ||
                !ReferenceEquals(toolbarButtons[2], helpHeader) ||
                !ReferenceEquals(themeButton.Parent, toolbar) || !ReferenceEquals(openDialog.Parent, toolbar) ||
                !ReferenceEquals(helpHeader.Parent, toolbar))
                throw new InvalidDataException("The authored header must keep its three direct ToolBar Buttons and the Layout demonstration must retain two TabView pages.");

            ScrollPanel demoScroll = instance.Find<ScrollPanel>("gallery-scroll")
                ?? throw new InvalidDataException("The Layout page did not prepare its ScrollPanel.");
            demoScroll.VerticalScrollBar.Id = "gallery-scroll-bar";
            UiElement?[] galleryControls =
            [
                instance.Find<Label>("gallery-readonly-label"), instance.Find<ComboBox>("gallery-choice"),
                instance.Find<TreeView>("gallery-tree"), instance.Find<DataGrid>("gallery-grid"),
                instance.Find<Image>("gallery-image"), instance.Find<ProgressBar>("gallery-progress"),
                instance.Find<BarChart>("gallery-chart"), instance.Find<RichTextView>("gallery-rich-text"),
                instance.Find<StatusBar>("gallery-status"), instance.Find<ToolBar>("gallery-toolbar"),
                instance.Find<Button>("gallery-button"), instance.Find<ToggleButton>("gallery-toggle"),
                instance.Find<CheckBox>("gallery-check"), instance.Find<RadioButton>("gallery-radio"),
                instance.Find<RadioButton>("gallery-radio-alternate"), instance.Find<Slider>("gallery-slider"),
                instance.Find<NumericUpDown>("gallery-number"), instance.Find<DomainUpDown>("gallery-domain"),
                instance.Find<TextEditor>("main_editor"), instance.Find<DropDownList>("gallery-dropdown"),
                instance.Find<ListBox>("gallery-list-box"), instance.Find<ListView>("gallery-list-view"),
                instance.Find<DatePicker>("gallery-date"), instance.Find<Calendar>("gallery-calendar"),
                instance.Find<TimePicker>("gallery-time"), instance.Find<ColourPicker>("gallery-colour-picker"),
                instance.Find<ColourField>("gallery-colour-field"), instance.Find<LinkLabel>("gallery-link"),
                instance.Find<GroupBox>("gallery-group"), instance.Find<SplitContainer>("gallery-split"),
                instance.Find<PropertyGrid>("gallery-property-grid"), demoScroll,
                instance.Find<ScrollBar>("gallery-scroll-bar")
            ];
            if (galleryControls.Any(control => control is null))
                throw new InvalidDataException("A control in the authored showcase was not prepared with its expected type.");

            SplitContainer split = instance.Find<SplitContainer>("gallery-split")!;
            split.FirstPane.AddClass("combined-gallery-pane");
            split.SecondPane.AddClass("combined-gallery-pane");
            if (instance.Find<ListBox>("gallery-list-box")!.Tag != "ul")
                throw new InvalidDataException("The showcase ListBox must retain its authored ul item grammar.");
            AttachGallerySamples(instance);
            scrollPanel.Viewport.LocalStyle.Set(LayoutProperties.OverflowX, OverflowMode.Auto);
            _preparedControlsLifetime = prepared;
            prepared = null;
            return (toolbar, themeButton, openDialog, counter, helpHeader, status, themeReadout, contentSlot,
                pages, nav, layoutExpander, scrollPanel, disableScroll, demoScroll);
        }
        catch (Exception failure)
        {
            Exception? cleanupFailure = null;
            foreach (IDisposable binding in _galleryBindings)
            {
                try { binding.Dispose(); }
                catch (Exception error) { cleanupFailure = Combine(cleanupFailure, error); }
            }
            _galleryBindings.Clear();
            try { prepared?.Dispose(); }
            catch (Exception error) { cleanupFailure = Combine(cleanupFailure, error); }
            if (cleanupFailure is not null)
                throw new AggregateException("Combined theme preparation failed and its attached binding or prepared UI cleanup also failed.", failure, cleanupFailure);
            throw;
        }
    }
}

internal sealed class CombinedThemesDialogSample : IDisposable
{
    private readonly CombinedThemesFormSample _owner;
    private readonly Label _hint = new() { Tag = "label", Text = "Edit printable ASCII. Space types in the field; Tab moves between controls." };
    private readonly TextBox _text = new() { Tag = "input", Text = "A copied dialog result" };
    private readonly Button _accept = new("Accept") { Tag = "button" };
    private readonly Button _cancel = new("Cancel") { Tag = "button" };
    private bool _closing;

    internal UiRoot Root { get; } = new();
    internal OwnedDialogSample.Result? Outcome { get; private set; }
    internal event Action? Completed;

    internal CombinedThemesDialogSample(CombinedThemesFormSample owner, StyleSheet initialTheme, StyleSheet layoutSheet)
    {
        _owner = owner;
        Root.AddClass("gubb-surface");
        Root.AddClass("combined-dialog-root");
        var surface = new UiElement { Tag = "div" };
        surface.AddClass("gubb-surface");
        surface.AddClass("combined-dialog-surface");
        surface.AddClass("combined-column");
        _hint.AddClass("combined-label");
        _text.AddClass("combined-field");
        _accept.AddClass("combined-button");
        _cancel.AddClass("combined-button");
        surface.Add(_hint);
        surface.Add(_text);
        surface.Add(_accept);
        surface.Add(_cancel);
        Root.SetStyleSheets([layoutSheet]);
        Root.SetThemeStyleSheets([initialTheme]);
        Root.Add(surface);
        _accept.Click += (_, _) => TryComplete(OwnedDialogSample.OutcomeKind.Accepted, _text.Text);
        _cancel.Click += (_, _) => TryComplete(OwnedDialogSample.OutcomeKind.Cancelled);
    }

    internal bool AcceptingInput => Outcome is null && !_closing;
    internal void ApplyTheme(StyleSheet theme)
    {
        if (AcceptingInput && !Root.IsDisposed) Root.SetThemeStyleSheets([theme]);
    }
    internal void BeginClosing() => _closing = true;
    internal bool TryComplete(OwnedDialogSample.OutcomeKind kind, string? value = null)
    {
        if (Outcome is not null) return false;
        Outcome = new OwnedDialogSample.Result(kind, kind == OwnedDialogSample.OutcomeKind.Accepted ? new string((value ?? string.Empty).AsSpan()) : null);
        Completed?.Invoke();
        return true;
    }
    internal void RequestOwnerClose() => TryComplete(OwnedDialogSample.OutcomeKind.OwnerClosed);
    public void Dispose()
    {
        Root.Dispose();
        _owner.DialogDisposed(this);
    }
}
