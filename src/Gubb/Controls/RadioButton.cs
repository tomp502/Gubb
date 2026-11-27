using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>Selection state shared by radio buttons in one UI root.</summary>
public sealed class RadioButtonGroup : IDisposable
{
    private readonly UiRoot _owner;
    private readonly IDisposable _beforeDispose;
    private RadioButton? _selectedButton;
    private EventHandler<RadioButtonSelectionChangedEventArgs>? _selectionChanged;
    private long _revision;
    internal string? CompiledKey { get; set; }
    private bool _retired;
    private bool _disposed;

    /// <summary>Creates a selection group owned by <paramref name="owner"/>.</summary>
    public RadioButtonGroup(UiRoot owner)
    {
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        owner.VerifyOwnerThread();
        _beforeDispose = owner.RegisterBeforeDispose(RetireSilently);
    }

    /// <summary>Gets or sets the group's live selected member; assigning a value does not move focus.</summary>
    public RadioButton? SelectedButton
    {
        get { VerifyOwnerThread(); return _selectedButton; }
        set
        {
            VerifyOwnerThread();
            if (value is not null && !IsLiveMember(value))
                throw new ArgumentException("The selected button must be a live member of this group.", nameof(value));
            SetSelection(value, notify: true);
        }
    }

    /// <summary>Raised after a committed selection change, with immutable old and new references.</summary>
    public event EventHandler<RadioButtonSelectionChangedEventArgs>? SelectionChanged
    {
        add { VerifyOwnerThread(); _selectionChanged += value; }
        remove { VerifyOwnerThread(); _selectionChanged -= value; }
    }

    internal UiRoot Owner { get { VerifyOwnerThread(); return _owner; } }
    internal bool IsRetired => _retired || _disposed;

    internal bool IsLiveMember(RadioButton button)
    {
        if (_retired || _disposed || _owner.IsDisposed) return false;
        _owner.VerifyOwnerThread();
        return !_retired && !_disposed && ReferenceEquals(button.Group, this) && !button.IsDisposed && !button.IsRetiring;
    }

    internal bool TryGetRevision(out long revision)
    {
        if (_retired || _disposed || _owner.IsDisposed) { revision = 0; return false; }
        _owner.VerifyOwnerThread();
        if (_retired || _disposed || _owner.IsDisposed) { revision = 0; return false; }
        revision = _revision;
        return true;
    }

    internal bool IsEligible(RadioButton button) => IsLiveMember(button) && button.IsEnabled &&
        !button.HasDetachingSubtree() && IsLogicallyVisible(button);

    internal RadioButton[] EnumerateButtons()
    {
        VerifyOwnerThread();
        return UiNode.EnumerateAllElements(_owner).OfType<RadioButton>()
            .Where(button => ReferenceEquals(button.Group, this)).ToArray();
    }

    internal void SetSelection(RadioButton? button, bool notify)
    {
        VerifyOwnerThread();
        if (_retired || _disposed) return;
        if (ReferenceEquals(_selectedButton, button)) return;
        RadioButton? old = _selectedButton;
        _selectedButton = button;
        unchecked { _revision++; }
        _owner.NotifyChanged(UiChangeKind.State);
        if (notify) _selectionChanged?.Invoke(this, new RadioButtonSelectionChangedEventArgs(old, button));
    }

    internal void RetireButton(RadioButton button)
    {
        if (_retired || _disposed || _owner.IsDisposed) return;
        _owner.VerifyOwnerThread();
        if (!ReferenceEquals(_selectedButton, button)) return;
        SetSelection(null, notify: true);
    }

    private static bool IsLogicallyVisible(UiElement element)
    {
        for (UiElement? current = element; current is not null; current = current.Parent)
        {
            if (current.TryGetEffective(LayoutProperties.Display, out EffectiveStyle<LayoutDisplay> display) && display.Value == LayoutDisplay.None)
                return false;
            if (current.TryGetEffective(StyleProperties.Visibility, out EffectiveStyle<VisibilityMode> visibility) && visibility.Value == VisibilityMode.Hidden)
                return false;
        }
        return true;
    }

    private void RetireSilently()
    {
        if (_retired || _disposed) return;
        _retired = true;
        _selectedButton = null;
        unchecked { _revision++; }
        _selectionChanged = null;
    }

    internal void VerifyOwnerThread()
    {
        _owner.VerifyOwnerThread();
        if (_disposed) throw new ObjectDisposedException(nameof(RadioButtonGroup));
    }

    public void Dispose()
    {
        if (_disposed) return;
        if (_owner.IsDisposed)
        {
            _retired = true;
            _selectedButton = null;
            _selectionChanged = null;
            _disposed = true;
            _beforeDispose.Dispose();
            return;
        }
        VerifyOwnerThread();
        bool notifyRoot = !_retired;
        _retired = true;
        _disposed = true;
        _selectedButton = null;
        unchecked { _revision++; }
        _selectionChanged = null;
        _beforeDispose.Dispose();
        if (notifyRoot) _owner.NotifyChanged(UiChangeKind.State);
    }
}

/// <summary>A drawn radio option belonging to one explicit selection group.</summary>
public sealed class RadioButton : Control
{
    private readonly IDisposable _beforeDispose;
    private bool _isPressed;
    private bool _isRetiring;
    internal bool CompiledInitialChecked { get; private set; }
    private readonly string? _compiledGroupKey;

    /// <summary>Creates a drawn option with a fixed association to <paramref name="group"/>.</summary>
    public RadioButton(RadioButtonGroup group)
        : this(group, null) { }

    internal RadioButton(RadioButtonGroup group, string? compiledGroupKey)
    {
        Group = group ?? throw new ArgumentNullException(nameof(group));
        group.VerifyOwnerThread();
        if (group.IsRetired) throw new ObjectDisposedException(nameof(group));
        _compiledGroupKey = compiledGroupKey;
        Tag = "input";
        AddClass("gubb-choice");
        _beforeDispose = RegisterBeforeDispose(BeginRetirement);
    }

    /// <summary>Gets the fixed group that owns this option.</summary>
    public RadioButtonGroup Group { get; }
    internal void VerifyCompiledGroupKey(string key)
    {
        if (!string.Equals(_compiledGroupKey, key, StringComparison.Ordinal) ||
            !string.Equals(Group.CompiledKey, key, StringComparison.Ordinal))
            throw new InvalidDataException("The RadioButton factory group does not match its compiled group-key.");
    }
    internal void StageCompiledInitialChecked(bool value) => CompiledInitialChecked = value;
    /// <summary>Gets whether this live option is the selected member of its group.</summary>
    public bool IsChecked { get { VerifyOwnerThread(); return Group.IsLiveMember(this) && ReferenceEquals(Group.SelectedButton, this); } }

    internal bool IsPressed { get { VerifyOwnerThread(); return _isPressed; } }
    internal bool IsRetiring { get { VerifyOwnerThread(); return _isRetiring; } }
    internal bool IsEnabledForSelector => Group.IsLiveMember(this) && IsEnabled;
    internal bool TryGetGroupRevision(out long revision) => Group.TryGetRevision(out revision);
    internal bool IsInputEligible => Group.IsEligible(this);

    internal void SetPressed(bool pressed)
    {
        VerifyOwnerThread();
        if (_isPressed == pressed) return;
        _isPressed = pressed;
        NotifyChanged(UiChangeKind.State);
    }

    internal void SelectFromInput()
    {
        VerifyOwnerThread();
        if (Group.IsEligible(this)) Group.SetSelection(this, notify: true);
    }

    internal override ContentMeasurement MeasureContent(ContentMeasurementContext context, double availableWidth)
    {
        VerifyOwnerThread();
        return new ContentMeasurement(20, 20, 20);
    }

    internal override void ValidateLayoutContent()
    {
        VerifyOwnerThread();
        if (InternalChildren.Count != 0) throw new NotSupportedException("RadioButton controls cannot contain child content.");
    }

    internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default)
    {
        VerifyOwnerThread();
        RgbColor foreground = TryGetEffective(StyleProperties.Color, out EffectiveStyle<RgbColor> colour)
            ? colour.Value : FrameworkStyleDefaults.Foreground;
        RgbaColor? background = TryGetEffective(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> fill)
            ? fill.Value : FrameworkStyleDefaults.BackgroundFor(this);
        RgbColor? focusOutline = TryGetEffective(StyleProperties.SliderFocusOutlineColor, out EffectiveStyle<RgbColor> outline) &&
            outline.Source.Origin != StyleOrigin.Initial ? outline.Value : null;
        return new RadioButtonDrawing(IsChecked, _isPressed, context.HasFocus, foreground, background,
            focusOutline, context.ChoiceArtwork);
    }

    internal override void OnDetaching() => SetPressed(false);

    private void BeginRetirement()
    {
        _isRetiring = true;
        Group.RetireButton(this);
    }

    protected override void DisposeCore()
    {
        _isRetiring = true;
        _isPressed = false;
        _beforeDispose.Dispose();
        Group.RetireButton(this);
        base.DisposeCore();
    }
}

public sealed class RadioButtonSelectionChangedEventArgs(RadioButton? oldButton, RadioButton? newButton) : EventArgs
{
    public RadioButton? OldButton { get; } = oldButton;
    public RadioButton? NewButton { get; } = newButton;
}
