using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

public enum SplitOrientation { LeftRight, TopBottom }

public sealed class SplitContainerPreferenceChangedEventArgs(double oldValue, double newValue) : EventArgs
{
    public double OldValue { get; } = oldValue;
    public double NewValue { get; } = newValue;
}

/// <summary>Two content panes separated by a keyboard and pointer adjustable divider.</summary>
public sealed class SplitContainer : UiElement
{
    private SplitOrientation _orientation;
    private double _preferredFirstSize = 240;
    private double _firstPaneMinimum = 80;
    private double _secondPaneMinimum = 80;
    private double _dividerThickness = 8;
    private bool _isSplitterTabStop = true;
    private bool _isResizingEnabled = true;
    private long _configurationRevision;
    private readonly UiElement _firstPane;
    private readonly UiElement _secondPane;
    private EventHandler<SplitContainerPreferenceChangedEventArgs>? _preferredFirstSizeChanged;

    public SplitContainer()
    {
        _firstPane = new UiElement();
        _secondPane = new UiElement();
        Divider = new SplitterControl(this);
        Add(FirstHost);
        Add(Divider);
        Add(SecondHost);
        FirstHost.Add(_firstPane);
        SecondHost.Add(_secondPane);
        RegisterBeforeDispose(() => _preferredFirstSizeChanged = null);
        ApplyStructure();
    }

    private UiElement FirstHost { get; } = new();
    private UiElement SecondHost { get; } = new();
    internal SplitterControl Divider { get; }
    internal UiElement FirstHostForCoordinator => FirstHost;
    internal UiElement SecondHostForCoordinator => SecondHost;
    public UiElement FirstPane { get { VerifyOwnerThread(); return _firstPane; } }
    public UiElement SecondPane { get { VerifyOwnerThread(); return _secondPane; } }

    public SplitOrientation Orientation
    {
        get { VerifyOwnerThread(); return _orientation; }
        set
        {
            VerifyOwnerThread();
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            if (_orientation == value) return;
            _orientation = value;
            ChangeConfiguration(ApplyStructure, UiChangeKind.Layout | UiChangeKind.Style);
        }
    }

    public double PreferredFirstSize
    {
        get { VerifyOwnerThread(); return _preferredFirstSize; }
        set
        {
            VerifyOwnerThread(); ValidateNonNegative(value, nameof(value));
            if (_preferredFirstSize == value) return;
            double old = _preferredFirstSize;
            _preferredFirstSize = value;
            long revision = unchecked(_configurationRevision + 1);
            _configurationRevision = revision;
            ApplyPreference();
            NotifyChanged(UiChangeKind.Layout | UiChangeKind.Style);
            if (!IsDisposed) _preferredFirstSizeChanged?.Invoke(this, new SplitContainerPreferenceChangedEventArgs(old, value));
        }
    }

    public double FirstPaneMinimum
    {
        get { VerifyOwnerThread(); return _firstPaneMinimum; }
        set { VerifyOwnerThread(); ValidateNonNegative(value, nameof(value)); if (_firstPaneMinimum == value) return; _firstPaneMinimum = value; ChangeConfiguration(ApplyStructure, UiChangeKind.Layout | UiChangeKind.Style); }
    }
    public double SecondPaneMinimum
    {
        get { VerifyOwnerThread(); return _secondPaneMinimum; }
        set { VerifyOwnerThread(); ValidateNonNegative(value, nameof(value)); if (_secondPaneMinimum == value) return; _secondPaneMinimum = value; ChangeConfiguration(ApplyStructure, UiChangeKind.Layout | UiChangeKind.Style); }
    }
    public double DividerThickness
    {
        get { VerifyOwnerThread(); return _dividerThickness; }
        set { VerifyOwnerThread(); if (!double.IsFinite(value) || value <= 0) throw new ArgumentOutOfRangeException(nameof(value)); if (_dividerThickness == value) return; _dividerThickness = value; ChangeConfiguration(ApplyStructure, UiChangeKind.Layout | UiChangeKind.Style); }
    }
    public bool IsSplitterTabStop
    {
        get { VerifyOwnerThread(); return _isSplitterTabStop; }
        set { VerifyOwnerThread(); if (_isSplitterTabStop == value) return; _isSplitterTabStop = value; NotifyChanged(UiChangeKind.State); }
    }
    public bool IsResizingEnabled
    {
        get { VerifyOwnerThread(); return _isResizingEnabled; }
        set { VerifyOwnerThread(); if (_isResizingEnabled == value) return; _isResizingEnabled = value; NotifyChanged(UiChangeKind.State); }
    }

    public event EventHandler<SplitContainerPreferenceChangedEventArgs>? PreferredFirstSizeChanged
    {
        add { VerifyOwnerThread(); _preferredFirstSizeChanged += value; }
        remove { VerifyOwnerThread(); _preferredFirstSizeChanged -= value; }
    }

    internal long ConfigurationRevision { get { VerifyOwnerThread(); return _configurationRevision; } }
    internal bool CanResize => !IsDisposed && OwnerThreadId.HasValue && _isResizingEnabled && IsEnabled;
    internal bool IsTabStopForDivider => _isSplitterTabStop;
    internal bool SetPreferredFromInput(double value, long expectedRevision)
    {
        VerifyOwnerThread();
        ValidateNonNegative(value, nameof(value));
        if (unchecked(_configurationRevision + 1) != expectedRevision || _preferredFirstSize == value) return false;
        double old = _preferredFirstSize;
        long configurationBefore = _configurationRevision;
        int? ownerThreadId = OwnerThreadId;
        long attachment = AttachmentVersion;
        UiElement? parent = Parent;
        long parentLinkRevision = ParentLinkRevision;
        SplitOrientation orientation = _orientation;
        FirstHost.BeginLocalStyleMutationCapture();
        UiElement.LocalStyleMutationBatch firstBatch;
        UiElement.LocalStyleMutationBatch secondBatch;
        try
        {
            SecondHost.BeginLocalStyleMutationCapture();
            _preferredFirstSize = value;
            _configurationRevision = expectedRevision;
            ApplyPreference();
            firstBatch = FirstHost.EndLocalStyleMutationCapture();
            secondBatch = SecondHost.EndLocalStyleMutationCapture();
        }
        catch
        {
            FirstHost.CancelLocalStyleMutationCapture();
            SecondHost.CancelLocalStyleMutationCapture();
            throw;
        }
        var notification = new UiElement.LocalGeometryStyleNotification(this,
            Array.AsReadOnly(new[] { firstBatch, secondBatch }), this, ownerThreadId, attachment, parent,
            parentLinkRevision, configurationBefore, expectedRevision, orientation);
        NotifyChangedWithLocalGeometryStyle(UiChangeKind.Layout | UiChangeKind.Style, notification);
        notification.Complete();
        if (!IsDisposed) _preferredFirstSizeChanged?.Invoke(this, new SplitContainerPreferenceChangedEventArgs(old, value));
        return true;
    }

    internal bool IsCurrent(long attachmentVersion, long revision) => !IsDisposed && OwnerThreadId.HasValue &&
        AttachmentVersion == attachmentVersion && _configurationRevision == revision;

    protected override void DisposeCore() => _preferredFirstSizeChanged = null;

    private void ChangeConfiguration(Action update, UiChangeKind kind)
    {
        _configurationRevision++;
        update();
        NotifyChanged(kind);
    }

    private void ApplyStructure()
    {
        bool horizontal = _orientation == SplitOrientation.LeftRight;
        Set(FirstHost.LocalStyle, LayoutProperties.Display, LayoutDisplay.Block);
        Set(SecondHost.LocalStyle, LayoutProperties.Display, LayoutDisplay.Block);
        Set(LocalStyle, LayoutProperties.Display, LayoutDisplay.Flex);
        Set(LocalStyle, LayoutProperties.Wrap, FlexWrap.NoWrap);
        Set(LocalStyle, LayoutProperties.Direction, horizontal ? FlexDirection.Row : FlexDirection.Column);
        Set(LocalStyle, LayoutProperties.Gap, 0);
        SetEdgesZero(FirstHost.LocalStyle); SetEdgesZero(SecondHost.LocalStyle);
        SetEdgesZero(Divider.LocalStyle);
        SetBasis(Divider.LocalStyle, _dividerThickness);
        SetMinimum(Divider.LocalStyle, horizontal, _dividerThickness);
        SetFlex(Divider.LocalStyle, 0, 0);
        ApplyPreference();
    }

    private void ApplyPreference()
    {
        bool horizontal = _orientation == SplitOrientation.LeftRight;
        ApplyPanePreference(FirstHost.LocalStyle, horizontal, _preferredFirstSize, 0, _firstPaneMinimum);
        ApplyPanePreference(SecondHost.LocalStyle, horizontal, 0, 1, _secondPaneMinimum);
    }

    private static void ApplyPanePreference(LocalStyle style, bool horizontal, double basis, double grow, double minimum)
    {
        SetPreference(style, LayoutProperties.FlexBasis, LayoutLength.Pixels(basis));
        SetPreference(style, LayoutProperties.FlexGrow, grow);
        SetPreference(style, LayoutProperties.FlexShrink, 1d);
        SetPreference(style, horizontal ? LayoutProperties.MinWidth : LayoutProperties.MinHeight, LayoutLength.Pixels(minimum));
        SetPreference(style, horizontal ? LayoutProperties.MinHeight : LayoutProperties.MinWidth, LayoutLength.Pixels(0));
    }

    private static void SetPreference<T>(LocalStyle style, StyleProperty<T> property, T value) where T : IEquatable<T>
    {
        if (!style.TryGet(property, out T current) || !current.Equals(value))
            style.SetWithoutNotification(property, value);
    }

    private static void SetBasis(LocalStyle style, double value) => style.SetWithoutNotification(LayoutProperties.FlexBasis, LayoutLength.Pixels(value));
    private static void Set<T>(LocalStyle style, StyleProperty<T> property, T value) => style.SetWithoutNotification(property, value);
    private static void SetFlex(LocalStyle style, double grow, double shrink)
    { style.SetWithoutNotification(LayoutProperties.FlexGrow, grow); style.SetWithoutNotification(LayoutProperties.FlexShrink, shrink); }
    private static void SetMinimum(LocalStyle style, bool horizontal, double value)
    {
        if (horizontal) style.SetWithoutNotification(LayoutProperties.MinWidth, LayoutLength.Pixels(value));
        else style.SetWithoutNotification(LayoutProperties.MinHeight, LayoutLength.Pixels(value));
        if (horizontal) style.SetWithoutNotification(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        else style.SetWithoutNotification(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
    }
    private static void SetEdgesZero(LocalStyle style)
    {
        style.SetWithoutNotification(LayoutProperties.MarginLeft, 0); style.SetWithoutNotification(LayoutProperties.MarginRight, 0);
        style.SetWithoutNotification(LayoutProperties.MarginTop, 0); style.SetWithoutNotification(LayoutProperties.MarginBottom, 0);
        style.SetWithoutNotification(LayoutProperties.PaddingLeft, 0); style.SetWithoutNotification(LayoutProperties.PaddingRight, 0);
        style.SetWithoutNotification(LayoutProperties.PaddingTop, 0); style.SetWithoutNotification(LayoutProperties.PaddingBottom, 0);
        style.SetWithoutNotification(LayoutProperties.BorderLeftWidth, LayoutLength.Pixels(0)); style.SetWithoutNotification(LayoutProperties.BorderRightWidth, LayoutLength.Pixels(0));
        style.SetWithoutNotification(LayoutProperties.BorderTopWidth, LayoutLength.Pixels(0)); style.SetWithoutNotification(LayoutProperties.BorderBottomWidth, LayoutLength.Pixels(0));
    }
    private static void ValidateNonNegative(double value, string name)
    { if (!double.IsFinite(value) || value < 0) throw new ArgumentOutOfRangeException(name); }
}
