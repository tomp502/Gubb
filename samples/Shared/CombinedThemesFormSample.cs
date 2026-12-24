using System.ComponentModel;
using System.Globalization;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Themes;
using Gubb.Ui;

namespace Gubb.Playground;

internal sealed class CombinedThemesFormSample : IDisposable
{
    private sealed record GalleryEntry(string Key, string Name, string Group);
    private static readonly GalleryEntry[] GalleryEntries =
    [
        new("button", "Button", "Basics"), new("split-button", "SplitButton", "Basics"), new("toggle-button", "ToggleButton", "Basics"),
        new("check-box", "CheckBox", "Basics"), new("radio-button", "RadioButton", "Basics"),
        new("segmented-choice", "Segmented choice", "Basics"),
        new("label", "Label", "Basics"), new("text-box", "TextBox", "Text"),
        new("text-editor", "TextEditor", "Text"), new("slider", "Slider", "Input"),
        new("rating", "Rating", "Input"), new("range-slider", "RangeSlider", "Input"),
        new("numeric-up-down", "NumericUpDown", "Input"), new("domain-up-down", "DomainUpDown", "Input"),
        new("combo-box", "ComboBox", "Input"), new("drop-down-list", "DropDownList", "Input"),
        new("tree-view", "TreeView", "Collections"), new("list-box", "ListBox", "Collections"),
        new("list-view", "ListView", "Collections"), new("data-grid", "DataGrid", "Collections"),
        new("date-picker", "DatePicker", "Date & colour"), new("calendar", "Calendar", "Date & colour"),
        new("time-picker", "TimePicker", "Date & colour"), new("colour-picker", "ColourPicker", "Date & colour"),
        new("colour-field", "ColourField", "Date & colour"), new("group-box", "GroupBox", "Layout"),
        new("expander", "Expander", "Layout"), new("tab-view", "TabView", "Layout"),
        new("split-container", "SplitContainer", "Layout"), new("scroll-panel", "ScrollPanel", "Layout"),
        new("scroll-bar", "ScrollBar", "Layout"), new("progress-bar", "ProgressBar", "Display"),
        new("bar-chart", "BarChart", "Display"), new("rich-text-view", "RichTextView", "Display"),
        new("status-bar", "StatusBar", "Application"), new("tool-bar", "ToolBar", "Application"),
        new("link-label", "LinkLabel", "Application"), new("image", "Image", "Display"),
        new("property-grid", "PropertyGrid", "Application"), new("file-browser", "FileBrowser", "Application"),
        new("binding", "Binding", "Application"), new("menus", "Menus & dialogs", "Application")
    ];
    private readonly (string Name, StyleSheet Sheet)[] _themes;
    private readonly ToolBar _toolbar;
    private readonly StatusBarPanel _statusPanel;
    private readonly Label _statusLabel;
    private SplitButton? _splitButton;
    private Label? _splitButtonStatus;
    private Label? _splitButtonCommandReadout;
    private int _splitButtonCommandCount;
    private readonly Label _themeReadout;
    private readonly Button _counter;
    private readonly Button _disableScroll;
    private readonly Button _helpHeader;
    private readonly Button _fileHeader;
    private readonly TextBox _search;
    private readonly TreeView _navigator;
    private readonly DropDownList _themeSelect;
    private readonly Label _previewTitle;
    private readonly Expander _layoutExpander;
    private readonly List<IDisposable> _galleryBindings = [];
    private readonly ScrollPanel _scrollPanel;
    private readonly ScrollPanel _demoScroll;
    private readonly Dictionary<string, UiElement> _pages = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string?> _gallerySourceResources = new(StringComparer.Ordinal);
    private string? _selectedGalleryKey;
    private PreparedUi? _preparedControlsLifetime;
    private Label? _rangeSliderReadout;
    private UiWindow? _window;
    private CombinedThemesDialogSample? _openChild;
    private bool _applyingTheme;
    private readonly bool _messageBoxTestProof;
    private readonly bool _captionThemeSwitchTestProof;
    private bool _closing;
    private int _themeIndex = 1;
    private int _clicks;
    private UiWindow? _messageDialogOwner;
    private IDisposable? _messageDialogMenu;

    internal UiRoot Root { get; } = new();
    internal ContextMenuFormSample Menu { get; }
    internal event Action? OpenRequested;
    internal event Action? ThemeChanged;
    internal string CurrentThemeName => _themes[_themeIndex].Name;
    internal bool CaptionThemeSwitchTestProof => _captionThemeSwitchTestProof;
    internal IReadOnlyList<StyleSheet> FrameThemeStyleSheets =>
        [_themes[_themeIndex].Sheet];

    internal void AttachWindow(UiWindow window) => _window = window;

    internal void ToggleTabsExpanded()
    {
        if (_search.Text.Length != 0) _search.Text = string.Empty;
        _navigator.SelectedNode = _navigator.FindNode("expander");
        _layoutExpander.IsExpanded = !_layoutExpander.IsExpanded;
    }

    internal CombinedThemesFormSample() : this(includeMessageBoxTestAction: false) { }

    internal CombinedThemesFormSample(bool includeMessageBoxTestAction, bool captionThemeSwitchTestProof = false)
    {
        _messageBoxTestProof = includeMessageBoxTestAction;
        _captionThemeSwitchTestProof = captionThemeSwitchTestProof;
        _themes = LoadThemes();
        if (captionThemeSwitchTestProof)
        {
            _themeIndex = Array.FindIndex(_themes, theme => theme.Name == "Windows XP Blue");
            if (_themeIndex < 0) throw new InvalidOperationException("The combined theme gallery does not include Windows XP Blue.");
        }
        CompiledUiDescription description = LoadDescription();
        Root.AddClass("gubb-surface");
        Menu = new ContextMenuFormSample(Root, includeEditorViews: false);
        var preparedControls = PrepareAuthoredControls(description);
        _scrollPanel = preparedControls.ScrollPanel;
        _toolbar = preparedControls.Toolbar;
        _counter = preparedControls.Counter;
        _disableScroll = preparedControls.DisableScroll;
        _helpHeader = preparedControls.HelpHeader;
        _fileHeader = preparedControls.FileHeader;
        _statusPanel = preparedControls.StatusPanel;
        _statusLabel = preparedControls.StatusLabel;
        _themeReadout = preparedControls.ThemeReadout;
        _search = preparedControls.Search;
        _navigator = preparedControls.Navigator;
        _themeSelect = preparedControls.ThemeSelect;
        _previewTitle = preparedControls.PreviewTitle;
        _layoutExpander = preparedControls.Expander;
        _demoScroll = preparedControls.DemoScroll;
        foreach (var page in preparedControls.Pages) _pages.Add(page.Key, page.Value);
        BuildTree();
        ApplyGalleryTheme(_themes[_themeIndex].Sheet);
        Root.SetStyleSheets([_preparedControlsLifetime!.StyleSheet]);
        _themeSelect.SelectedIndex = _themeIndex;
        _themeSelect.SelectionChanged += (_, args) => SetTheme(args.NewIndex);
        _search.TextChanged += (_, _) => RebuildControlTree();
        _navigator.SelectionChanged += (_, args) =>
        {
            if (args.NewNode?.Key is { } key) SelectControl(key);
        };
        RebuildControlTree();
        if (_messageBoxTestProof) ShowMenusPage();
    }

    internal void SelectNextTheme()
    {
        if (_closing || _applyingTheme || Root.IsDisposed || !_captionThemeSwitchTestProof) return;
        int next = _themeIndex + 1;
        if (next >= _themes.Length) next = 0;
        _themeSelect.SelectedIndex = next;
    }

    private void SetTheme(int index)
    {
        if ((uint)index >= (uint)_themes.Length || _closing || Root.IsDisposed) return;
        _applyingTheme = true;
        try
        {
            bool changed = _themeIndex != index;
            _themeIndex = index;
            if (changed || Root.ThemeStyleSheets.Count == 0) ApplyGalleryTheme(_themes[index].Sheet);
            if (_closing || Root.IsDisposed) return;
            if (changed) ThemeChanged?.Invoke();
            UpdateAppearanceReadout();
            SetStatus($"Theme: {_themes[index].Name}. Control values and selections are retained.");
        }
        finally { _applyingTheme = false; }
    }

    private void UpdateAppearanceReadout()
    {
        if (!Root.IsDisposed) _themeReadout.Text = $"Theme: {_themes[_themeIndex].Name}";
    }

    private void ApplyGalleryTheme(StyleSheet sheet)
    {
        if (sheet.ThemeAppearance == ThemeAppearance.Dark) Root.AddClass("gallery-dark");
        else Root.RemoveClass("gallery-dark");
        Root.SetThemeStyleSheets([sheet]);
    }

    internal CombinedThemesDialogSample CreateDialog()
    {
        if (_closing || Root.IsDisposed) throw new ObjectDisposedException(nameof(CombinedThemesFormSample));
        if (_openChild is not null) return _openChild;
        return _openChild = new(this, _themes[_themeIndex].Sheet);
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
        if (!Root.IsDisposed && _statusLabel.Parent is UiElement parent && parent.Children.Contains(_statusLabel))
            _statusPanel.Text = text;
    }

    internal void AttachMessageDialogMenu(UiWindow window)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (_messageDialogMenu is not null) throw new InvalidOperationException("The message dialog menu is already attached.");
        _messageDialogOwner = window;
        _messageDialogMenu = window.RegisterMenuBar(
        [
            new UiMenuBarEntry(_fileHeader, CreateFileActions),
            new UiMenuBarEntry(_helpHeader, CreateMessageDialogActions)
        ]);
        window.Closed += (_, _) =>
        {
            _messageDialogMenu?.Dispose();
            _messageDialogMenu = null;
            _messageDialogOwner = null;
        };
    }

    internal IDisposable RegisterSplitButtonMenu(UiWindow window)
    {
        ArgumentNullException.ThrowIfNull(window);
        SplitButton button = _splitButton ?? throw new InvalidOperationException("The Gallery SplitButton is not prepared.");
        return window.RegisterSplitButton(button, () =>
        [
            new UiMenuAction("Save As…", true, () => SetSplitButtonStatus("Save As")),
            new UiMenuAction("Save All", true, () => SetSplitButtonStatus("Save All"))
        ]);
    }

    private void SetSplitButtonStatus(string command)
    {
        _splitButtonCommandCount++;
        if (_splitButtonStatus is { IsDisposed: false } status)
            status.Text = command;
        if (_splitButtonCommandReadout is { IsDisposed: false } readout)
            readout.Text = $"Commands: {_splitButtonCommandCount}";
    }

    private IReadOnlyList<UiMenuItem> CreateFileActions() =>
    [
        new UiMenuAction("Open dialog…", true, RequestOpen),
        new UiMenuSeparator(),
        new UiMenuAction("Close", true, () => _messageDialogOwner?.RequestClose())
    ];

    private void RequestOpen()
    {
        OpenRequested?.Invoke();
    }

    private void ShowMenusPage()
    {
        if (_search.Text.Length != 0) _search.Text = string.Empty;
        _navigator.SelectedNode = _navigator.FindNode("menus");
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
        _rangeSliderReadout = null;
        Root.Dispose();
        _preparedControlsLifetime?.Dispose();
        _preparedControlsLifetime = null;
    }

    private void BuildTree()
    {
        try
        {
            BuildTreeCore();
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
            _rangeSliderReadout = null;
            try { Root.Dispose(); }
            catch (Exception error) { cleanupFailure = cleanupFailure is null ? error : new AggregateException(cleanupFailure, error); }
            try { _preparedControlsLifetime?.Dispose(); }
            catch (Exception error) { cleanupFailure = cleanupFailure is null ? error : new AggregateException(cleanupFailure, error); }
            _preparedControlsLifetime = null;
            if (cleanupFailure is not null)
                throw new AggregateException("Combined theme setup failed and its prepared UI cleanup also failed.", failure, cleanupFailure);
            throw;
        }
    }

    private void BuildTreeCore()
    {
        foreach (UiElement menuChild in new UiElement[] { (UiElement)Menu.Status, Menu.Target, Menu.Restore })
            Root.RemoveChild(menuChild);
        UiInstance instance = _preparedControlsLifetime!.Instance;
        Root.AddChild(instance);
        UiElement menuActions = instance.GetControl<UiElement>("gallery-menu-actions");
        UiElement menusLive = instance.GetControl<UiElement>("gallery-menus-live");
        menuActions.AddChild(Menu.Target);
        menuActions.AddChild(Menu.Restore);
        menusLive.AddChild(Menu.Status);
        Menu.SetTargetContainer(menuActions);
        Menu.Target.AddClass("combined-menu-target");
        Menu.Restore.AddClass("combined-menu-restore");
        Menu.Status.AddClass("combined-menu-status");
        UpdateAppearanceReadout();
        if (_messageBoxTestProof)
        {
            var messageBoxTest = new Button("Message box") { Id = "combined-message-box-test", Tag = "button" };
            messageBoxTest.Click += (_, _) => StartConfirmationMessageBox();
            _toolbar.AddChild(messageBoxTest);
        }
    }

    private void SelectControl(string key)
    {
        if (!_pages.TryGetValue(key, out UiElement? selectedPage)) return;
        foreach (GalleryEntry entry in GalleryEntries)
        {
            UiElement page = _pages[entry.Key];
            if (ReferenceEquals(page, selectedPage)) page.RemoveClass("gallery-page-inactive");
            else page.AddClass("gallery-page-inactive");
        }
        GalleryEntry? selected = GalleryEntries.FirstOrDefault(entry => entry.Key == key);
        if (selected is not null)
        {
            _previewTitle.Text = selected.Name;
            _selectedGalleryKey = selected.Key;
            SelectGallerySources(selected);
        }
        if (!Root.IsDisposed) _scrollPanel.Viewport.ScrollTo(0);
    }

    private void SelectGallerySources(GalleryEntry selected)
    {
        UiInstance instance = _preparedControlsLifetime?.Instance
            ?? throw new InvalidOperationException("The Gallery controls are not prepared.");
        string[] sourceSuffixes = [".html", ".xaml", ".qt", ".cs"];
        UiElement viewer = instance.GetControl<UiElement>("gallery-source-viewer");
        var availableKeys = new List<string>();
        foreach (string suffix in sourceSuffixes)
        {
            string key = selected.Key + suffix;
            if (HasGallerySource(key)) availableKeys.Add(key);
        }
        if (availableKeys.Count == 0)
        {
            viewer.AddClass("gallery-selection-hidden");
            instance.GetControl<UiElement>("gallery-source-usage").AddClass("gallery-selection-hidden");
            return;
        }

        viewer.RemoveClass("gallery-selection-hidden");
        foreach (string suffix in sourceSuffixes)
        {
            string format = suffix[1..];
            RadioButton choice = instance.GetControl<RadioButton>($"gallery-rating-source-{format}");
            Label caption = instance.GetControl<Label>($"gallery-rating-source-{format}-label");
            bool available = availableKeys.Contains(selected.Key + suffix, StringComparer.Ordinal);
            if (available)
            {
                choice.RemoveClass("gallery-selection-hidden");
                caption.RemoveClass("gallery-selection-hidden");
            }
            else
            {
                choice.AddClass("gallery-selection-hidden");
                caption.AddClass("gallery-selection-hidden");
            }
        }

        string firstAvailableKey = availableKeys[0];
        string selectedSuffix = firstAvailableKey[selected.Key.Length..];
        RadioButton selectedChoice = instance.GetControl<RadioButton>($"gallery-rating-source-{selectedSuffix[1..]}");
        if (ReferenceEquals(selectedChoice.Group.SelectedButton, selectedChoice))
            SetGallerySource(instance, "rating-setup", firstAvailableKey);
        else
            selectedChoice.Group.SelectedButton = selectedChoice;
        if (HasGallerySource(selected.Key + ".usage"))
        {
            instance.GetControl<UiElement>("gallery-source-usage").RemoveClass("gallery-selection-hidden");
            instance.GetControl<Label>("gallery-rating-usage-caption").Text =
                $"Using {selected.Name} in C# · Gubb.Playground.GalleryControls is the ControlsClass for CustomCombined.html";
            SetGalleryUsage(instance, selected.Key);
        }
        else instance.GetControl<UiElement>("gallery-source-usage").AddClass("gallery-selection-hidden");
    }

    private void RebuildControlTree()
    {
        if (_closing || Root.IsDisposed) return;
        string query = _search.Text.Trim();
        string? previousKey = _navigator.SelectedNode?.Key;
        var filtered = GalleryEntries.Where(entry =>
            string.IsNullOrEmpty(query) || entry.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            entry.Group.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        _navigator.ClearNodes();
        foreach (IGrouping<string, GalleryEntry> group in filtered.GroupBy(entry => entry.Group))
        {
            var groupNode = new TreeNode(group.Key);
            foreach (GalleryEntry entry in group)
                groupNode.AddNode(new TreeNode(entry.Name, entry.Key));
            groupNode.IsExpanded = true;
            _navigator.AddNode(groupNode);
        }
        GalleryEntry? selected = filtered.FirstOrDefault(entry => entry.Key == previousKey) ?? filtered.FirstOrDefault();
        if (selected is null)
        {
            foreach (UiElement page in _pages.Values) page.AddClass("gallery-page-inactive");
            _selectedGalleryKey = null;
            UiInstance instance = _preparedControlsLifetime!.Instance;
            instance.GetControl<UiElement>("gallery-source-viewer").AddClass("gallery-selection-hidden");
            instance.GetControl<UiElement>("gallery-source-usage").AddClass("gallery-selection-hidden");
            _previewTitle.Text = "No controls found";
            SetStatus("No controls match this search.");
        }
        else _navigator.SelectedNode = _navigator.FindNode(selected.Key);
    }

    private void AttachGallerySamples(UiInstance instance)
    {
        var model = new GalleryBindingModel();
        TextBox text = instance.GetControl<TextBox>("gallery-binding-text");
        CheckBox check = instance.GetControl<CheckBox>("gallery-binding-check");
        Label readout = instance.GetControl<Label>("gallery-binding-readout");
        Button update = instance.GetControl<Button>("gallery-binding-update");
        Label buttonWitness = instance.GetControl<Label>("gallery-button-label");
        Button galleryButton = instance.GetControl<Button>("gallery-button");
        galleryButton.Click += (_, _) => buttonWitness.Text = "Applied";
        // gallery-source:rating.usage:start
        var rating = instance.GetControl<Rating>("gallery-rating");
        Label ratingValue = instance.GetControl<Label>("gallery-rating-value");

        void UpdateRatingValue(int value) => ratingValue.Text = $"{value} of {rating.Maximum}";
        UpdateRatingValue(rating.Value);
        rating.ValueChanged += (_, args) => UpdateRatingValue(args.Value);
        // gallery-source:rating.usage:end

        RadioButton sourceChoice = instance.GetControl<RadioButton>("gallery-rating-source-html");
        sourceChoice.Group.SelectionChanged += (_, args) =>
        {
            const string sourceChoicePrefix = "gallery-rating-source-";
            string? choiceId = args.NewButton?.Id;
            if (_selectedGalleryKey is not { } key || choiceId is null || !choiceId.StartsWith(sourceChoicePrefix, StringComparison.Ordinal))
                return;

            string exampleKey = key + "." + choiceId[sourceChoicePrefix.Length..];
            if (HasGallerySource(exampleKey))
                SetGallerySource(instance, "rating-setup", exampleKey);
        };
        _splitButton = instance.Find<SplitButton>("gallery-split-save") ?? throw new InvalidDataException("The gallery SplitButton is missing.");
        _splitButtonStatus = instance.Find<Label>("gallery-split-status") ?? throw new InvalidDataException("The gallery SplitButton status label is missing.");
        _splitButtonCommandReadout = instance.Find<Label>("gallery-split-command-count")
            ?? throw new InvalidDataException("The gallery SplitButton command-count Label is missing.");
        _splitButtonCommandReadout.Text = "Commands: 0";
        RadioButton day = instance.Find<RadioButton>("gallery-segment-day")
            ?? throw new InvalidDataException("The segmented choice Day radio is missing.");
        RadioButton week = instance.Find<RadioButton>("gallery-segment-week")
            ?? throw new InvalidDataException("The segmented choice Week radio is missing.");
        RadioButton month = instance.Find<RadioButton>("gallery-segment-month")
            ?? throw new InvalidDataException("The segmented choice Month radio is missing.");
        Label periodReadout = instance.Find<Label>("gallery-segment-readout")
            ?? throw new InvalidDataException("The segmented choice readout is missing.");
        RadioButtonGroup period = week.Group;
        string PeriodText(RadioButton? selected) => selected == day ? "Period: Day"
            : selected == week ? "Period: Week"
            : selected == month ? "Period: Month" : "Period: none";
        periodReadout.Text = PeriodText(period.SelectedButton);
        period.SelectionChanged += (_, args) => periodReadout.Text = PeriodText(args.NewButton);
        _galleryBindings.Add(UiBinding.BindText(text, model, nameof(GalleryBindingModel.Text), source => source.Text,
            (source, value) => source.Text = value));
        _galleryBindings.Add(UiBinding.BindChecked(check, model, nameof(GalleryBindingModel.Checked), source => source.Checked,
            (source, value) => source.Checked = value));
        _galleryBindings.Add(UiBinding.BindOneWay(readout, model, nameof(GalleryBindingModel.Readout),
            source => source.Readout, (target, value) => target.Text = value));
        update.Click += (_, _) => { model.Text = "From model"; model.Checked = true; };

        DatePicker maskedDate = instance.GetControl<DatePicker>("gallery-date-masked");
        TextBox maskedDateEditor = maskedDate.Children.OfType<TextBox>().Single();
        maskedDateEditor.Id = "gallery-date-masked-editor";
        Label committedDate = instance.GetControl<Label>("gallery-date-masked-committed");
        maskedDate.SelectionChanged += (_, args) =>
            committedDate.Text = $"Committed date: {args.NewDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "<none>"}";

        TimePicker maskedTime = instance.GetControl<TimePicker>("gallery-time-masked");
        TextBox maskedTimeEditor = maskedTime.Children.OfType<TextBox>().Single();
        maskedTimeEditor.Id = "gallery-time-masked-editor";
        Label committedTime = instance.GetControl<Label>("gallery-time-masked-committed");
        maskedTime.SelectionChanged += (_, args) =>
            committedTime.Text = $"Committed time: {args.NewTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture)}";

        ColourField colourField = instance.GetControl<ColourField>("gallery-colour-field");
        colourField.Editor.Id = "gallery-colour-field-editor";
        Label swatchReadout = instance.GetControl<Label>("gallery-colour-field-swatch");
        void UpdateSwatchReadout()
        {
            colourField.Swatch.LocalStyle.TryGet(StyleProperties.BackgroundColor, out RgbaColor? background);
            swatchReadout.Text = background is { } colour
                ? $"Swatch: #{colour.R:x2}{colour.G:x2}{colour.B:x2}"
                : "Swatch: none";
        }
        UpdateSwatchReadout();
        colourField.Editor.TextChanged += (_, _) => UpdateSwatchReadout();

        UiElement fileBrowserFrame = instance.Find<UiElement>("gallery-file-browser-frame")
            ?? throw new InvalidDataException("The FileBrowser frame is missing.");
        var fileBrowser = new UiFileBrowser(AppContext.BaseDirectory) { Id = "gallery-file-browser" };
        fileBrowser.AddClass("combined-gallery-browser-frame");
        fileBrowserFrame.AddChild(fileBrowser);
    }

    private static Rating CreateRating()
    {
        // gallery-source:rating.cs:start
        var rating = new Rating { Maximum = 5, Value = 3 };
        // gallery-source:rating.cs:end
        return rating;
    }

    private static string GalleryElementId(string pageKey, string elementName) => $"gallery-{pageKey}-{elementName}";

    private void SetGallerySource(UiInstance instance, string pageKey, string exampleKey)
    {
        TextEditor sourceEditor = instance.GetControl<TextEditor>(GalleryElementId(pageKey, "source"));
        string samplePath = GalleryExampleSource.SamplePath(exampleKey);
        if (!TryGetGallerySource(exampleKey, out string source))
            throw new InvalidDataException($"The Gallery source example '{exampleKey}' is missing from '{samplePath}'.");
        sourceEditor.Text = source;
        TextEditorLanguage language = samplePath.EndsWith(".cs", StringComparison.Ordinal)
            ? TextEditorLanguage.CSharp
            : TextEditorLanguage.Html;
        sourceEditor.Highlighting = TextEditorHighlighting.FollowTheme(language);
        instance.GetControl<Label>(GalleryElementId(pageKey, "source-status")).Text =
            $"Source: {samplePath}";
    }

    private void SetGalleryUsage(UiInstance instance, string controlKey) =>
        SetGallerySource(instance, "rating-usage", controlKey + ".usage");

    private bool TryGetGallerySource(string key, out string source)
    {
        string resourceName = GalleryExampleSource.ResourceName(key);
        if (!TryGetGallerySourceResource(resourceName, out string? resource) ||
            resource is null || !GalleryExampleSource.HasExample(key, resource))
        {
            source = string.Empty;
            return false;
        }

        source = GalleryExampleSource.Read(key, resource);
        return true;
    }

    private bool HasGallerySource(string key)
    {
        string resourceName = GalleryExampleSource.ResourceName(key);
        return TryGetGallerySourceResource(resourceName, out string? resource) &&
            resource is not null && GalleryExampleSource.HasExample(key, resource);
    }

    private bool TryGetGallerySourceResource(string resourceName, out string? resource)
    {
        if (_gallerySourceResources.TryGetValue(resourceName, out resource)) return resource is not null;

        using Stream? stream = typeof(CombinedThemesFormSample).Assembly.GetManifestResourceStream(resourceName);
        if (stream is null)
        {
            _gallerySourceResources.Add(resourceName, null);
            resource = null;
            return false;
        }

        using var reader = new StreamReader(stream);
        resource = reader.ReadToEnd();
        _gallerySourceResources.Add(resourceName, resource);
        return true;
    }

    private void CopyGallerySource(UiInstance instance, string pageKey)
    {
        if (_window is not { State: UiWindowState.Open } window)
        {
            instance.GetControl<Label>(GalleryElementId(pageKey, "source-status")).Text = "Copy is unavailable while the Gallery window is closed.";
            return;
        }

        TextEditor sourceEditor = instance.GetControl<TextEditor>(GalleryElementId(pageKey, "source"));
        ClipboardWriteResult result = window.Clipboard.WriteText(sourceEditor.Text);
        instance.GetControl<Label>(GalleryElementId(pageKey, "source-status")).Text = result.Status == ClipboardStatus.Success
            ? "Source copied. The live controls and values are unchanged."
            : $"Copy failed: {result.Status}.";
    }

    internal void SetSplitButtonUiPilotIds()
    {
        SplitButton button = _splitButton ?? throw new InvalidOperationException("The Gallery SplitButton is not prepared.");
        button.PrimaryButton.Id = "gallery-split-primary";
        button.ArrowButton.Id = "gallery-split-arrow";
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

    private static (string Name, StyleSheet Sheet)[] LoadThemes() =>
    [
        ("Gubb Light", SuppliedThemes.GubbLight), ("Gubb Dark", SuppliedThemes.GubbDark),
        ("Windows XP Blue", SuppliedThemes.WindowsXpBlue), ("Windows 7", SuppliedThemes.Windows7)
    ];

    private static CompiledUiDescription LoadDescription()
    {
        const string resourceName = "Gubb.Playground.CombinedThemes.CustomCombined.gubb";
        using var stream = typeof(CombinedThemesFormSample).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"The combined theme resource '{resourceName}' is missing.");
        return CompiledUiCodec.Read(stream);
    }

    private static Exception Combine(Exception? accumulated, Exception next) =>
        accumulated is null ? next : new AggregateException(accumulated, next);

    private (ToolBar Toolbar, Button Counter, Button HelpHeader, Button FileHeader, Button DisableScroll,
        StatusBarPanel StatusPanel, Label StatusLabel,
        Label ThemeReadout, Label PreviewTitle, TextBox Search, TreeView Navigator, DropDownList ThemeSelect,
        ScrollPanel ScrollPanel, ScrollPanel DemoScroll, Expander Expander, Dictionary<string, UiElement> Pages)
        PrepareAuthoredControls(CompiledUiDescription description)
    {
        UiInstance? instance = null;
        var handlers = new Dictionary<string, EventHandler>(StringComparer.Ordinal)
        {
            ["open-dialog"] = (_, _) =>
                RequestOpen(),
            ["show-menus"] = (_, _) => ShowMenusPage(),
            ["about-dialog"] = (_, _) => StartMessageDialog("About Gubb",
                "Gubb is a native GUI toolkit with HTML and CSS authoring."),
            ["counter"] = (_, _) => _counter.Caption = $"Clicks: {++_clicks}",
            ["gallery-split-save"] = (_, _) => SetSplitButtonStatus("Save"),
            ["gallery-rating-setup-copy"] = (_, _) => CopyGallerySource(instance!, "rating-setup"),
            ["gallery-rating-usage-copy"] = (_, _) => CopyGallerySource(instance!, "rating-usage"),
            ["gallery-toolbar-refresh"] = (_, _) => SetStatus("Preview toolbar: Refreshed."),
            ["gallery-toolbar-open"] = (_, _) => SetStatus("Preview toolbar: Open selected."),
            ["gallery-toolbar-save"] = (_, _) => SetStatus("Preview toolbar: Saved."),
            ["disable-scroll"] = (_, _) =>
            {
                bool enabled = !_demoScroll.Viewport.IsEnabled;
                _demoScroll.Viewport.IsEnabled = enabled;
                _demoScroll.VerticalScrollBar.IsEnabled = enabled;
                _disableScroll.Caption = enabled ? "Disable scrolling" : "Enable scrolling";
                SetStatus(enabled ? "ScrollPanel scrolling enabled." : "ScrollPanel scrolling disabled by the application.");
            },
            ["gallery-link"] = (_, _) => SetStatus("Gallery LinkLabel activated."),
            ["range-slider-readout"] = (_, args) =>
            {
                if (args is RangeSliderSelectionChangedEventArgs selection &&
                    _rangeSliderReadout is { IsDisposed: false } readout)
                    readout.Text = $"{selection.LowerValue}–{selection.UpperValue}";
            }
        };
        PreparedUi? prepared = null;
        try
        {
            prepared = CompiledUiLoader.PrepareForRoot(Root, description, handlers);
            instance = prepared.Instance;
            ToolBar toolbar = instance.GetControl<ToolBar>("combined-toolbar");
            _rangeSliderReadout = instance.GetControl<Label>("gallery-range-slider-readout");
            ScrollPanel scrollPanel = instance.GetControl<ScrollPanel>("combined-scroll-panel");
            _ = instance.GetControl<UiElement>("combined-preview");
            instance.GetControl<TabView>("combined-tabs");
            Expander expander = instance.GetControl<Expander>("gallery-expander");
            expander.HeaderButton.Id = "gallery-expander-header";
            Button openDialog = instance.GetControl<Button>("open-dialog-button");
            Button counter = instance.GetControl<Button>("gallery-counter");
            Button disableScroll = instance.GetControl<Button>("scrollbar-button");
            Button helpHeader = instance.GetControl<Button>("combined-help");
            Button fileHeader = instance.GetControl<Button>("combined-file-header");
            StatusBar statusBar = instance.GetControl<StatusBar>("combined-status-bar");
            StatusBarPanel statusPanel = statusBar.Panels.Single();
            Label status = statusBar.Children.OfType<Label>().Single();
            status.Id = "combined-status";
            Label themeReadout = instance.GetControl<Label>("combined-theme-readout");
            Label previewTitle = instance.GetControl<Label>("gallery-preview-title");
            TextBox search = instance.GetControl<TextBox>("gallery-control-search");
            TreeView navigator = instance.GetControl<TreeView>("gallery-control-tree");
            navigator.ViewportStyle.Set(LayoutProperties.Height, LayoutLength.Percentage(100));
            TreeView previewTree = instance.GetControl<TreeView>("gallery-tree");
            previewTree.ViewportStyle.Set(LayoutProperties.Height, LayoutLength.Percentage(100));
            DropDownList themeSelect = instance.GetControl<DropDownList>("gallery-theme-select");
            ScrollPanel demoScroll = instance.GetControl<ScrollPanel>("gallery-scroll");
            demoScroll.VerticalScrollBar.Id = "gallery-scroll-bar";
            instance.GetControl<ListBox>("gallery-list-box");
            instance.GetControl<TextEditor>("gallery-editor-highlighted").Highlighting =
                TextEditorHighlighting.FollowTheme(TextEditorLanguage.CSharp, TextEditorHighlightingPalette.Dark);
            var pages = GalleryEntries.ToDictionary(entry => entry.Key,
                entry => instance.GetControl<UiElement>($"gallery-page-{entry.Key}"), StringComparer.Ordinal);
            SplitContainer split = instance.GetControl<SplitContainer>("gallery-split");
            split.FirstPane.AddClass("combined-gallery-pane");
            split.SecondPane.AddClass("combined-gallery-pane");
            AttachGallerySamples(instance);
            _preparedControlsLifetime = prepared;
            prepared = null;
            return (toolbar, counter, helpHeader, fileHeader, disableScroll, statusPanel, status, themeReadout, previewTitle,
                search, navigator, themeSelect, scrollPanel, demoScroll, expander, pages);
        }
        catch (Exception failure)
        {
            _rangeSliderReadout = null;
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
    private readonly TextBox _text;
    private readonly Button _accept;
    private readonly Button _cancel;
    private PreparedUi? _prepared;
    private bool _closing;

    internal UiRoot Root { get; } = new();
    internal OwnedDialogSample.Result? Outcome { get; private set; }
    internal event Action? Completed;

    internal CombinedThemesDialogSample(CombinedThemesFormSample owner, StyleSheet initialTheme)
    {
        _owner = owner;
        CompiledUiDescription description = LoadDialogDescription();
        PreparedUi? prepared = null;
        try
        {
            prepared = CompiledUiLoader.PrepareForRoot(Root, description);
            UiInstance instance = prepared.Instance;
            _text = instance.GetControl<TextBox>("gallery-dialog-text");
            _accept = instance.GetControl<Button>("gallery-dialog-accept");
            _cancel = instance.GetControl<Button>("gallery-dialog-cancel");
            Root.SetStyleSheets([prepared.StyleSheet]);
            Root.SetThemeStyleSheets([initialTheme]);
            Root.AddChild(instance);
            _prepared = prepared;
            prepared = null;
        }
        catch (Exception failure)
        {
            Exception? cleanupFailure = null;
            try { Root.Dispose(); }
            catch (Exception error) { cleanupFailure = error; }
            try { prepared?.Dispose(); }
            catch (Exception error) { cleanupFailure = cleanupFailure is null ? error : new AggregateException(cleanupFailure, error); }
            if (cleanupFailure is not null)
                throw new AggregateException("Gallery dialog setup failed and its prepared UI cleanup also failed.", failure, cleanupFailure);
            throw;
        }
        _accept.Click += (_, _) => TryComplete(OwnedDialogSample.OutcomeKind.Accepted, _text.Text);
        _cancel.Click += (_, _) => TryComplete(OwnedDialogSample.OutcomeKind.Cancelled);
    }

    private static CompiledUiDescription LoadDialogDescription()
    {
        const string resourceName = "Gubb.Playground.CombinedThemes.GalleryDialog.gubb";
        using Stream stream = typeof(CombinedThemesDialogSample).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"The Gallery dialog resource '{resourceName}' is missing.");
        return CompiledUiCodec.Read(stream);
    }

    internal bool AcceptingInput => Outcome is null && !_closing;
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
        Exception? failure = null;
        try { Root.Dispose(); }
        catch (Exception error) { failure = error; }
        PreparedUi? prepared = _prepared;
        _prepared = null;
        try { prepared?.Dispose(); }
        catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
        try { _owner.DialogDisposed(this); }
        catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
