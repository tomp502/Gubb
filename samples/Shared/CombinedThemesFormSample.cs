using System.ComponentModel;
using System.Text;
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
    private readonly UiElement _surface = new() { Tag = "div" };
    private readonly ToolBar _toolbar;
    private readonly Label _title = new() { Tag = "label", Text = "Combined theme gallery" };
    private readonly Label _status = new() { Id = "combined-status", Tag = "label", Text = "Theme: WinForms Light. OS appearance reports are informational until Follow OS is selected. Type, move controls, scroll, then switch with F6." };
    private readonly Label _osAppearance = new() { Tag = "label", Text = "Selection: WinForms Light; OS appearance: Reading (informational until Follow OS is selected); effective theme: WinForms Light" };
    private readonly Button _themeButton;
    private readonly Button _openDialog;
    private readonly Button _counter;
    private readonly Button _disableScroll;
    private readonly Button _galleryNextPage = new("Next page") { Id = "gallery-next-page", Tag = "button" };
    private readonly List<IDisposable> _galleryBindings = [];
    private readonly Button _helpHeader = new("Help") { Id = "combined-help", Tag = "button" };
    private readonly TextBox _field = new() { Id = "combined-field", Tag = "input", Text = "Editable field; retained across theme changes" };
    private readonly Slider _slider = new() { Value = 38 };
    private readonly TextEditor _editor = new(new UndoHistory())
    {
        Text = "First line\nSecond line\nThird line\nFourth line\nFifth line\nSixth line\nSeventh line\nEighth line"
    };
    private readonly Label _sliderReadout = new() { Tag = "label", Text = "Slider: 38" };
    private readonly Expander _tabsExpander;
    private readonly ScrollPanel _scrollPanel;
    private PreparedUi? _preparedControlsLifetime;
    private readonly UiElement _content;
    private readonly TabView _tabs;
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
    private string _osReason = "Reading";
    private int _clicks;
    private UiWindow? _messageDialogOwner;
    private IDisposable? _messageDialogMenu;

    internal UiRoot Root { get; } = new();
    internal ContextMenuFormSample Menu { get; }
    internal event Action? OpenRequested;
    internal event Action? ThemeChanged;
    internal string CurrentThemeName => _followsOs ? "Follow OS" : _themes[_themeIndex].Name;

    internal void ToggleTabsExpanded() => _tabsExpander.IsExpanded = !_tabsExpander.IsExpanded;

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
        _content = _scrollPanel.Content;
        (_toolbar, _themeButton, _openDialog, _counter, _disableScroll, _tabsExpander, _tabs) =
            (preparedControls.Toolbar, preparedControls.ThemeButton, preparedControls.OpenDialog, preparedControls.Counter,
                preparedControls.DisableScroll, preparedControls.TabsExpander, preparedControls.Tabs);
        BuildTree(_layoutSheet);
        if (includeMessageBoxTestAction)
        {
            var messageBoxTest = new Button("Open message-box proof")
            {
                Id = "combined-message-box-test",
                Tag = "button"
            };
            messageBoxTest.AddClass("combined-button");
            messageBoxTest.AddClass("combined-column");
            messageBoxTest.Click += (_, _) => StartConfirmationMessageBox();
            _toolbar.Add(messageBoxTest);
        }
        _slider.ValueChanged += (_, args) => _sliderReadout.Text = $"Slider: {args.Value}";
        _tabsExpander.ExpandedChanged += (_, args) =>
        {
            SetStatus(args.NewValue ? "Tabs restored; scroll content should overflow." : "Tabs hidden; scroll content should fit.");
        };
        Root.SetThemeStyleSheets([_themes[_themeIndex].Sheet]);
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
        _osReason = reason;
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
        if (!Root.IsDisposed) _osAppearance.Text = $"Selection: {CurrentThemeName}; OS appearance: {(_hasOsReport ? $"{_osState} - {EscapeReadoutText(_osReason)}" : "Reading")}; effective theme: {_themes[_themeIndex].Name}";
    }

    private static string EscapeReadoutText(string value)
    {
        const int displayLimit = 256;
        int length = Math.Min(value.Length, displayLimit);
        var escaped = new StringBuilder(length + (value.Length > displayLimit ? 3 : 0));
        for (int i = 0; i < length; i++)
        {
            char character = value[i];
            if (character is >= ' ' and <= '~') escaped.Append(character);
            else escaped.Append("\\u").Append(((int)character).ToString("X4"));
        }
        if (value.Length > displayLimit) escaped.Append("...");
        return escaped.ToString();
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
            bool cleanDetachedRoots = false;
            try
            {
                cleanDetachedRoots = !_surface.IsDisposed && _surface.Parent is null;
            }
            catch (Exception inspectionFailure)
            {
                cleanupFailure = inspectionFailure;
            }
            if (cleanDetachedRoots)
            {
                foreach (UiElement detachedRoot in new UiElement[] { _toolbar, _scrollPanel })
                {
                    bool isDisposed;
                    UiElement? parent;
                    try
                    {
                        isDisposed = detachedRoot.IsDisposed;
                        if (isDisposed) continue;
                        parent = detachedRoot.Parent;
                    }
                    catch (Exception inspectionFailure)
                    {
                        cleanupFailure = cleanupFailure is null
                            ? inspectionFailure
                            : new AggregateException(cleanupFailure, inspectionFailure);
                        continue;
                    }
                    if (!ReferenceEquals(parent, _surface) && parent is not null) continue;
                    if (ReferenceEquals(parent, _surface))
                    {
                        try { _surface.Remove(detachedRoot); }
                        catch (Exception cleanupException)
                        {
                            cleanupFailure = cleanupFailure is null
                                ? cleanupException
                                : new AggregateException(cleanupFailure, cleanupException);
                        }
                    }
                    bool canDispose;
                    try { canDispose = !detachedRoot.IsDisposed && detachedRoot.Parent is null; }
                    catch (Exception inspectionFailure)
                    {
                        cleanupFailure = cleanupFailure is null
                            ? inspectionFailure
                            : new AggregateException(cleanupFailure, inspectionFailure);
                        continue;
                    }
                    if (canDispose)
                    {
                        try { detachedRoot.Dispose(); }
                        catch (Exception cleanupException)
                        {
                            cleanupFailure = cleanupFailure is null
                                ? cleanupException
                                : new AggregateException(cleanupFailure, cleanupException);
                        }
                    }
                }
            }
            if (cleanupFailure is not null)
                throw new AggregateException("Combined theme setup failed and detached-root cleanup also failed.", failure, cleanupFailure);
            throw;
        }
    }

    private void BuildTreeCore(StyleSheet layoutSheet)
    {
        Root.AddClass("gubb-surface");
        Root.AddClass("combined-root");
        _surface.AddClass("gubb-surface");
        _surface.AddClass("combined-surface");
        _surface.AddClass("combined-column");
        _title.AddClass("combined-title");
        _status.AddClass("combined-status");
        _field.AddClass("combined-field");
        _slider.AddClass("combined-slider");
        _sliderReadout.AddClass("combined-label");
        _tabsExpander.HeaderButton.AddClass("combined-button");
        _tabsExpander.HeaderButton.AddClass("combined-overflow-button");
        _editor.AddClass("combined-editor");
        _scrollPanel.AddClass("combined-scroll-row");
        _scrollPanel.Viewport.AddClass("combined-viewport");
        _content.AddClass("combined-content");

        _content.Add(_title);
        if (!_messageBoxTestProof) _content.Add(_field);
        _content.Add(_sliderReadout);
        _content.Add(_slider);
        _content.Add(_editor);

        foreach (UiElement menuChild in new UiElement[] { (UiElement)Menu.Status, Menu.Target, Menu.Restore })
            Root.Remove(menuChild);
        _surface.Add(_toolbar);
        _toolbar.Add(Menu.Target);
        _toolbar.Add(Menu.Restore);
        _toolbar.Add(_helpHeader);
        Menu.SetTargetContainer(_toolbar);
        _surface.Add(_status);
        _osAppearance.AddClass("combined-status");
        _surface.Add(_osAppearance);
        _surface.Add(Menu.Status);
        _galleryNextPage.AddClass("combined-button");
        _galleryNextPage.AddClass("combined-next-page");
        _galleryNextPage.Click += (_, _) => SelectNextGalleryPage();
        _surface.Add(_galleryNextPage);
        if (_messageBoxTestProof) _surface.Add(_field);
        _surface.Add(_scrollPanel);
        foreach (UiElement child in new UiElement[] { _themeButton, _openDialog, _counter, _disableScroll, Menu.Target, Menu.Restore, _helpHeader })
            child.AddClass("combined-column");
        _helpHeader.AddClass("combined-button");
        Menu.Target.AddClass("combined-menu-target");
        Menu.Restore.AddClass("combined-menu-restore");
        Menu.Status.AddClass("combined-menu-status");
        _surface.AddClass("combined-content-surface");
        Root.SetStyleSheets([layoutSheet]);
        Root.Add(_surface);
    }

    private void SelectNextGalleryPage()
    {
        int selectedIndex = _tabs.SelectedIndex >= _tabs.PageCount - 1 ? 0 : _tabs.SelectedIndex + 1;
        _tabs.SelectedIndex = selectedIndex;
        _scrollPanel.Viewport.ScrollTo(0);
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
        var fileBrowser = new UiFileBrowser(Path.GetTempPath()) { Id = "gallery-file-browser" };
        fileBrowser.AddClass("combined-gallery-box");
        fileBrowser.AddClass("combined-gallery-composite");
        fileBrowser.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
        fileBrowser.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Percentage(100));
        fileBrowser.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
        fileBrowser.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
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

    private static void ConfigureTabs(TabView tabs)
    {
        tabs.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(330));
        tabs.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(330));
        tabs.HeaderRowStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(34));
        tabs.HeaderRowStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(34));
        tabs.HeaderRowStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(34));
        for (int i = 0; i < tabs.PageCount; i++)
        {
            tabs.GetPageContainerStyle(i).Set(LayoutProperties.FlexGrow, 1d);
            tabs.GetPageContainerStyle(i).Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(296));
            tabs.GetPageContainerStyle(i).Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        }
        for (int i = 0; i < tabs.PageCount; i++)
        {
            LocalStyle header = tabs.GetHeaderStyle(i);
            header.Set(LayoutProperties.Height, LayoutLength.Pixels(34));
            header.Set(LayoutProperties.Width, LayoutLength.Pixels(140));
            header.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
            header.Set(LayoutProperties.PaddingLeft, 0d);
            header.Set(LayoutProperties.PaddingRight, 0d);
            header.Set(LayoutProperties.PaddingTop, 0d);
            header.Set(LayoutProperties.PaddingBottom, 0d);
            header.Set(LayoutProperties.MarginLeft, 0d);
            header.Set(LayoutProperties.MarginRight, 0d);
            header.Set(LayoutProperties.MarginTop, 0d);
            header.Set(LayoutProperties.MarginBottom, 0d);
            header.Set(StyleProperties.FontSize, 14d);
            header.Set(StyleProperties.FontFamily, "sans-serif");
            header.Set(StyleProperties.TextAlign, TextAlignment.Center);
            header.Set(StyleProperties.BorderRadius, 0d);
            SetFixedHeaderBorder(header, LayoutProperties.BorderTopStyle, LayoutProperties.BorderRightStyle,
                LayoutProperties.BorderBottomStyle, LayoutProperties.BorderLeftStyle, LayoutBorderStyle.Solid);
            SetFixedHeaderBorder(header, LayoutProperties.BorderTopWidth, LayoutProperties.BorderRightWidth,
                LayoutProperties.BorderBottomWidth, LayoutProperties.BorderLeftWidth, LayoutLength.Pixels(3));
        }
    }
    private static void SetFixedHeaderBorder<T>(LocalStyle header, StyleProperty<T> top, StyleProperty<T> right,
        StyleProperty<T> bottom, StyleProperty<T> left, T value)
    {
        header.Set(top, value);
        header.Set(right, value);
        header.Set(bottom, value);
        header.Set(left, value);
    }

    private static ( (string Name, StyleSheet Sheet)[] Themes, StyleSheet LayoutSheet, CompiledUiDescription Description) LoadStyles()
    {
        const string resourceName = "Gubb.Playground.CombinedThemes.CustomCombined.gubb";
        using var stream = typeof(CombinedThemesFormSample).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"The combined theme resource '{resourceName}' is missing.");
        var description = CompiledUiCodec.Read(stream);
        var registry = CompiledUiRegistry.CreateDefault();
        string[] layoutSelectors = [".combined-root", ".combined-surface", ".combined-column", ".combined-toolbar", ".combined-scroll-row", ".combined-viewport-wrap", ".combined-viewport", ".combined-content", ".combined-title", ".combined-status", ".combined-menu-status", ".combined-button", ".combined-theme-button", ".combined-open-button", ".combined-counter-button", ".combined-scroll-button", ".combined-overflow-button", ".combined-next-page", ".combined-menu-target", ".combined-menu-restore", ".combined-label", ".combined-field", ".combined-slider", ".combined-editor", ".combined-tabs", ".combined-tab-page", ".combined-gallery-page", ".combined-gallery-page-wide", ".combined-gallery-browser-page", ".combined-gallery-browser-frame", ".combined-gallery-row", ".combined-gallery-row-compact", ".combined-gallery-row-image", ".combined-gallery-row-controls", ".combined-gallery-row-tall", ".combined-gallery-row-list", ".combined-gallery-pane", ".combined-gallery-field", ".combined-gallery-caption", ".combined-gallery-text", ".combined-gallery-combo", ".combined-gallery-tree", ".combined-gallery-grid", ".combined-gallery-grid input", ".combined-gallery-item", ".combined-gallery-composite", ".combined-gallery-image", ".combined-gallery-slider", ".combined-gallery-box", ".combined-gallery-editor", ".combined-gallery-binding-readout", ".combined-gallery-calendar", ".combined-dialog-root", ".combined-dialog-surface", ".combined-dialog-surface .combined-label", ".combined-dialog-surface .combined-field", ".combined-dialog-surface .combined-button"];
        var layoutRules = description.Rules.Where(rule => layoutSelectors.Contains(rule.DiagnosticSelectorText, StringComparer.Ordinal)).ToArray();
        if (layoutRules.Length != layoutSelectors.Length)
            throw new InvalidDataException("The combined stylesheet must contain every named gallery layout rule.");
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

    private (ToolBar Toolbar, Button ThemeButton, Button OpenDialog, Button Counter, Button DisableScroll, ScrollPanel ScrollPanel, Expander TabsExpander, TabView Tabs) PrepareAuthoredControls(CompiledUiDescription description)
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
                bool enabled = !_scrollPanel.Viewport.IsEnabled;
                _scrollPanel.Viewport.IsEnabled = enabled;
                _scrollPanel.VerticalScrollBar.IsEnabled = enabled;
                _disableScroll.Caption = enabled ? "Disable scrollbar" : "Enable scrollbar";
                SetStatus(enabled ? "Scrollbar enabled." : "Scrollbar disabled by the application.");
            },
            ["gallery-link"] = (_, _) => SetStatus("Gallery LinkLabel activated.")
        };
        var preparedDescription = new CompiledUiDescription(description.Nodes, [], description.RootNodeIndex);
        ToolBar? detachedToolbar = null;
        ScrollPanel? detachedScrollPanel = null;
        PreparedUi? prepared = null;
        bool preparedDisposeAttempted = false;
        try
        {
            prepared = CompiledUiLoader.PrepareForRoot(Root, preparedDescription, handlers);
            ToolBar toolbar = prepared.Instance.Find<ToolBar>("combined-toolbar")
                ?? throw new InvalidDataException("The combined theme source did not prepare its ToolBar.");
            ScrollPanel scrollPanel = prepared.Instance.Find<ScrollPanel>("combined-scroll-panel")
                ?? throw new InvalidDataException("The combined theme source did not prepare its ScrollPanel.");
            Expander expander = prepared.Instance.Find<Expander>("combined-tabs-expander")
                ?? throw new InvalidDataException("The combined theme source did not prepare its Expander.");
            TabView tabs = prepared.Instance.Find<TabView>("combined-tabs")
                ?? throw new InvalidDataException("The combined theme source did not prepare its TabView.");
            Button themeButton = prepared.Instance.Find<Button>("theme-switch-button")
                ?? throw new InvalidDataException("The combined theme source did not prepare its theme Button.");
            Button openDialog = prepared.Instance.Find<Button>("open-dialog-button")
                ?? throw new InvalidDataException("The combined theme source did not prepare its dialog Button.");
            Button counter = prepared.Instance.Find<Button>("counter-button")
                ?? throw new InvalidDataException("The combined theme source did not prepare its counter Button.");
            Button disableScroll = prepared.Instance.Find<Button>("scrollbar-button")
                ?? throw new InvalidDataException("The combined theme source did not prepare its scrollbar Button.");
            if (tabs.PageCount != 12)
                throw new InvalidDataException("The combined theme TabView must contain its three retained pages and nine gallery pages.");
            toolbar.LocalStyle.Set(LayoutProperties.OverflowX, OverflowMode.Auto);
            toolbar.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
            foreach (Button button in toolbar.Children.OfType<Button>().Concat([Menu.Target, Menu.Restore]))
                button.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
            UiElement[] rootControls = prepared.Instance.Children.OfType<UiElement>().ToArray();
            UiElement[] firstPageControls = tabs.GetPage(0).Children.OfType<UiElement>().ToArray();
            UiElement[] secondPageControls = tabs.GetPage(1).Children.OfType<UiElement>().ToArray();
            TreeView galleryTree = prepared.Instance.Find<TreeView>("gallery-tree")
                ?? throw new InvalidDataException("The controls page did not prepare its TreeView.");
            DataGrid galleryGrid = prepared.Instance.Find<DataGrid>("gallery-grid")
                ?? throw new InvalidDataException("The controls page did not prepare its DataGrid.");
            if (!ReferenceEquals(toolbar.Parent, prepared.Instance)
                || rootControls.Length != 2
                || !ReferenceEquals(rootControls[0], toolbar)
                || !ReferenceEquals(rootControls[1], scrollPanel)
                || !ReferenceEquals(scrollPanel.Parent, prepared.Instance)
                || scrollPanel.Content.Children.Count != 1
                || !ReferenceEquals(scrollPanel.Content.Children[0], expander)
                || !ReferenceEquals(expander.Parent, scrollPanel.Content)
                || expander.Content.Children.Count != 1
                || !ReferenceEquals(expander.Content.Children[0], tabs)
                || !ReferenceEquals(tabs.Parent, expander.Content)
                || firstPageControls.Length != 3
                || firstPageControls[0] is not Label
                || firstPageControls[1] is not TextBox
                || firstPageControls[2] is not Slider
                || secondPageControls.Length != 3
                || secondPageControls[0] is not Label
                || secondPageControls[1] is not TextBox
                || secondPageControls[2] is not Slider
                || toolbar.Children.Count != 4
                || !ReferenceEquals(toolbar.Children[0], themeButton)
                || !ReferenceEquals(toolbar.Children[1], openDialog)
                || !ReferenceEquals(toolbar.Children[2], counter)
                || !ReferenceEquals(toolbar.Children[3], disableScroll)
                || !ReferenceEquals(themeButton.Parent, toolbar)
                || !ReferenceEquals(openDialog.Parent, toolbar)
                || !ReferenceEquals(counter.Parent, toolbar)
                || !ReferenceEquals(disableScroll.Parent, toolbar))
                throw new InvalidDataException("The combined theme source must prepare its ToolBar and ScrollPanel as ordered root children, with twelve authored pages in the panel TabView and four authored Buttons in source order.");

            galleryGrid.LocalStyle.Clear(LayoutProperties.Width);
            ScrollPanel layoutScrollPanel = prepared.Instance.Find<ScrollPanel>("gallery-scroll")
                ?? throw new InvalidDataException("The Layout page did not prepare its ScrollPanel.");
            layoutScrollPanel.VerticalScrollBar.Id = "gallery-scroll-bar";
            galleryTree.ViewportStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(78));
            galleryGrid.SetAllocatedHeight(78);
            UiElement?[] galleryControls =
            [
                prepared.Instance.Find<Image>("gallery-image"), prepared.Instance.Find<ProgressBar>("gallery-progress"),
                prepared.Instance.Find<BarChart>("gallery-chart"), prepared.Instance.Find<RichTextView>("gallery-rich-text"),
                prepared.Instance.Find<StatusBar>("gallery-status"), prepared.Instance.Find<ToolBar>("gallery-toolbar"),
                prepared.Instance.Find<Button>("gallery-button"), prepared.Instance.Find<ToggleButton>("gallery-toggle"),
                prepared.Instance.Find<CheckBox>("gallery-check"), prepared.Instance.Find<RadioButton>("gallery-radio"),
                prepared.Instance.Find<Slider>("gallery-slider"), prepared.Instance.Find<NumericUpDown>("gallery-number"),
                prepared.Instance.Find<DomainUpDown>("gallery-domain"), prepared.Instance.Find<TextEditor>("gallery-text-editor"),
                prepared.Instance.Find<DropDownList>("gallery-dropdown"), prepared.Instance.Find<ListBox>("gallery-list-box"),
                prepared.Instance.Find<ListView>("gallery-list-view"), prepared.Instance.Find<DatePicker>("gallery-date"),
                prepared.Instance.Find<Calendar>("gallery-calendar"), prepared.Instance.Find<TimePicker>("gallery-time"),
                prepared.Instance.Find<ColourPicker>("gallery-colour-picker"), prepared.Instance.Find<ColourField>("gallery-colour-field"),
                prepared.Instance.Find<LinkLabel>("gallery-link"), prepared.Instance.Find<GroupBox>("gallery-group"),
                prepared.Instance.Find<SplitContainer>("gallery-split"), prepared.Instance.Find<PropertyGrid>("gallery-property-grid"),
                prepared.Instance.Find<ScrollPanel>("gallery-scroll"), prepared.Instance.Find<ScrollBar>("gallery-scroll-bar")
            ];
            if (galleryControls.Any(control => control is null))
                throw new InvalidDataException("A combined theme gallery control was not prepared with its expected CLR type.");
            RadioButton galleryRadio = prepared.Instance.Find<RadioButton>("gallery-radio")
                ?? throw new InvalidDataException("The Input page did not prepare its RadioButton.");
            if (galleryRadio.Parent is not UiElement radioField || radioField.Parent is not UiElement radioRow ||
                !radioField.HasClass("combined-gallery-field") || !radioRow.HasClass("combined-gallery-row") ||
                !radioRow.HasClass("combined-gallery-row-compact"))
                throw new InvalidDataException("The gallery RadioButton must remain in its compact, flexible input row.");
            var alternateRadioField = new UiElement { Tag = "div" };
            alternateRadioField.AddClass("combined-gallery-field");
            var alternateRadioLabel = new Label { Id = "gallery-radio-alternate-label", Text = "Alternate mode" };
            alternateRadioLabel.AddClass("combined-gallery-caption");
            var alternateRadio = new RadioButton(galleryRadio.Group) { Id = "gallery-radio-alternate" };
            alternateRadio.AddClass("combined-gallery-item");
            alternateRadioField.Add(alternateRadioLabel);
            alternateRadioField.Add(alternateRadio);
            // The 44px row leaves room for each field's 18px caption, 2px gap and 20px radio control.
            radioRow.Add(alternateRadioField);
            if (!galleryRadio.IsChecked || alternateRadio.IsChecked)
                throw new InvalidDataException("The existing gallery radio must remain the initially selected member of its group.");

            Expander galleryExpander = prepared.Instance.Find<Expander>("gallery-expander")
                ?? throw new InvalidDataException("The Layout page did not prepare its Expander.");
            galleryExpander.HeaderButton.Id = "gallery-expander-header";

            ListBox galleryListBox = prepared.Instance.Find<ListBox>("gallery-list-box")
                ?? throw new InvalidDataException("The Selection page did not prepare its ListBox.");
            // The authored ul tag describes the source item grammar; runtime layout sees the generated viewport and rows.
            galleryListBox.Tag = "list-box";
            SplitContainer gallerySplit = prepared.Instance.Find<SplitContainer>("gallery-split")
                ?? throw new InvalidDataException("The Layout page did not prepare its SplitContainer.");
            gallerySplit.FirstPane.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            gallerySplit.SecondPane.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            Image galleryImage = prepared.Instance.Find<Image>("gallery-image")
                ?? throw new InvalidDataException("The Display page did not prepare its Image.");
            galleryImage.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(96));
            galleryImage.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(64));
            galleryImage.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(64));
            galleryImage.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
            galleryImage.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
            Slider gallerySlider = prepared.Instance.Find<Slider>("gallery-slider")
                ?? throw new InvalidDataException("The Input page did not prepare its Slider.");
            gallerySlider.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(180));
            gallerySlider.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(28));
            gallerySlider.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(28));
            gallerySlider.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
            gallerySlider.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
            AttachGallerySamples(prepared.Instance);
            galleryTree.ViewportStyle.Set(LayoutProperties.OverflowX, OverflowMode.Auto);
            scrollPanel.Viewport.LocalStyle.Set(LayoutProperties.OverflowX, OverflowMode.Auto);
            ConfigureTabs(tabs);
            detachedToolbar = toolbar;
            if (!prepared.Instance.Remove(toolbar))
                throw new InvalidDataException("The prepared combined theme root did not release its ToolBar.");
            detachedScrollPanel = scrollPanel;
            if (!prepared.Instance.Remove(scrollPanel))
                throw new InvalidDataException("The prepared combined theme root did not release its ScrollPanel.");
            _preparedControlsLifetime = prepared;
            prepared = null;
            return (toolbar, themeButton, openDialog, counter, disableScroll, scrollPanel, expander, tabs);
        }
        catch (Exception failure)
        {
            Exception? cleanupFailure = null;
            if (prepared is not null && !preparedDisposeAttempted)
            {
                preparedDisposeAttempted = true;
                try { prepared.Dispose(); }
                catch (Exception cleanupException) { cleanupFailure = cleanupException; }
            }
            try
            {
                if (detachedToolbar is not null)
                {
                    bool canDispose;
                    try { canDispose = !detachedToolbar.IsDisposed && detachedToolbar.Parent is null; }
                    catch (Exception inspectionFailure)
                    {
                        cleanupFailure = cleanupFailure is null ? inspectionFailure : new AggregateException(cleanupFailure, inspectionFailure);
                        canDispose = false;
                    }
                    if (canDispose) detachedToolbar.Dispose();
                }
            }
            catch (Exception cleanupException)
            {
                cleanupFailure = cleanupFailure is null
                    ? cleanupException
                    : new AggregateException(cleanupFailure, cleanupException);
            }
            try
            {
                if (detachedScrollPanel is not null)
                {
                    bool canDispose;
                    try { canDispose = !detachedScrollPanel.IsDisposed && detachedScrollPanel.Parent is null; }
                    catch (Exception inspectionFailure)
                    {
                        cleanupFailure = cleanupFailure is null ? inspectionFailure : new AggregateException(cleanupFailure, inspectionFailure);
                        canDispose = false;
                    }
                    if (canDispose) detachedScrollPanel.Dispose();
                }
            }
            catch (Exception cleanupException)
            {
                cleanupFailure = cleanupFailure is null
                    ? cleanupException
                    : new AggregateException(cleanupFailure, cleanupException);
            }
            if (cleanupFailure is not null)
                throw new AggregateException("Combined theme preparation failed and detached-root cleanup also failed.", failure, cleanupFailure);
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
