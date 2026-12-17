using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>Intrinsic content dimensions supplied by a custom control to Gubb's layout engine.</summary>
/// <param name="MinContentWidth">The smallest content width at which the content remains valid, in logical units.</param>
/// <param name="PreferredContentWidth">The preferred content width, in logical units; it must be at least <paramref name="MinContentWidth"/>.</param>
/// <param name="Height">The content height at the width used for measurement, in logical units.</param>
public readonly record struct CustomContentMeasurement(double MinContentWidth, double PreferredContentWidth, double Height);

/// <summary>Identifies which intrinsic measurement the layout engine is requesting.</summary>
public enum CustomContentMeasurementRequest
{
    /// <summary>Measure minimum and preferred content widths.</summary>
    Width,
    /// <summary>Measure content height at the supplied available width.</summary>
    Height,
    /// <summary>Measure widths and height for the supplied available width.</summary>
    Both
}

/// <summary>Constraints and CSS style values supplied while measuring a custom element.</summary>
/// <remarks>The object is valid only during the measurement callback. Its base measurement is prepared lazily and cached for that callback.</remarks>
public sealed class CustomControlMeasureInput
{
    private Func<CustomContentMeasurement>? _baseMeasurement;
    private bool _hasBaseMeasurement;
    private CustomContentMeasurement _cachedBaseMeasurement;

    internal CustomControlMeasureInput(CustomContentMeasurementRequest request, double availableWidth,
        CustomControlStyleSnapshot styles, Func<CustomContentMeasurement> baseMeasurement)
    {
        Request = request;
        AvailableWidth = availableWidth;
        Styles = styles;
        _baseMeasurement = baseMeasurement;
    }

    /// <summary>Gets the dimensions requested by the current layout pass.</summary>
    public CustomContentMeasurementRequest Request { get; }
    /// <summary>Gets the available content width in logical units.</summary>
    public double AvailableWidth { get; }
    /// <summary>Gets the resolved style values captured for this measurement.</summary>
    public CustomControlStyleSnapshot Styles { get; }

    /// <summary>Gets the stock content measurement if the override chooses to retain it.</summary>
    public CustomContentMeasurement BaseMeasurement
    {
        get
        {
            if (_hasBaseMeasurement) return _cachedBaseMeasurement;
            Func<CustomContentMeasurement> prepare = _baseMeasurement ??
                throw new InvalidOperationException("The measurement callback has ended.");
            _cachedBaseMeasurement = prepare();
            _hasBaseMeasurement = true;
            return _cachedBaseMeasurement;
        }
    }

    internal void ClearCallbacks() => _baseMeasurement = null;
}

/// <summary>Resolved geometry and interaction state captured for a custom content drawing callback.</summary>
/// <remarks>The input describes one paint capture. Later paints receive a new capture.</remarks>
public sealed class CustomControlPaintInput
{
    internal CustomControlPaintInput(LogicalBounds contentBounds, LogicalBounds paddingBounds,
        double contentOriginX, double contentOriginY, bool isHovered, bool isPressed, bool isFocused,
        bool isEnabled, CustomControlStyleSnapshot styles, long paintTimestamp)
    {
        (ContentBounds, PaddingBounds, ContentOriginX, ContentOriginY, IsHovered, IsPressed, IsFocused, IsEnabled) =
            (contentBounds, paddingBounds, contentOriginX, contentOriginY, isHovered, isPressed, isFocused, isEnabled);
        Styles = styles;
        PaintTimestamp = paintTimestamp;
    }

    /// <summary>Gets the content rectangle in coordinates local to the element's content box.</summary>
    public LogicalBounds ContentBounds { get; }
    /// <summary>Gets the CSS padding box in content-local coordinates; its origin can be negative.</summary>
    public LogicalBounds PaddingBounds { get; }
    /// <summary>Gets the horizontal content origin measured from the padding-box origin.</summary>
    public double ContentOriginX { get; }
    /// <summary>Gets the vertical content origin measured from the padding-box origin.</summary>
    public double ContentOriginY { get; }
    /// <summary>Gets whether the pointer is currently over this element.</summary>
    public bool IsHovered { get; }
    /// <summary>Gets whether this element owns a pressed input interaction.</summary>
    public bool IsPressed { get; }
    /// <summary>Gets whether this element currently has keyboard focus.</summary>
    public bool IsFocused { get; }
    /// <summary>Gets whether this element is enabled for interaction.</summary>
    public bool IsEnabled { get; }
    /// <summary>Gets the monotonic <see cref="System.Diagnostics.Stopwatch.GetTimestamp"/> value for this drawing capture.</summary>
    /// <remarks>Use <see cref="System.Diagnostics.Stopwatch.GetElapsedTime(long, long)"/> to measure elapsed time from another timestamp. Controls in one window presentation capture share the same value.</remarks>
    public long PaintTimestamp { get; }
    /// <summary>Gets the resolved style values captured for this paint.</summary>
    public CustomControlStyleSnapshot Styles { get; }
}

/// <summary>Read-only resolved CSS and layout values available to custom measurement and drawing code.</summary>
/// <remarks>Lengths retain their <see cref="LayoutLength"/> units. Padding values are logical distances.</remarks>
public sealed class CustomControlStyleSnapshot
{
    internal CustomControlStyleSnapshot(string? fontFamily, double fontSize, FontWeight fontWeight,
        RgbColor color, RgbaColor? backgroundColor, double borderRadius,
        LayoutLength width, LayoutLength height, LayoutLength minWidth, LayoutLength maxWidth,
        LayoutLength minHeight, LayoutLength maxHeight, double paddingLeft, double paddingRight,
        double paddingTop, double paddingBottom, LayoutLength borderTopWidth, LayoutLength borderRightWidth,
        LayoutLength borderBottomWidth, LayoutLength borderLeftWidth, RgbColor? borderTopColor,
        RgbColor? borderRightColor, RgbColor? borderBottomColor, RgbColor? borderLeftColor)
    {
        FontFamily = fontFamily;
        FontSize = fontSize;
        FontWeight = fontWeight;
        Color = color;
        BackgroundColor = backgroundColor;
        BorderRadius = borderRadius;
        Width = width;
        Height = height;
        MinWidth = minWidth;
        MaxWidth = maxWidth;
        MinHeight = minHeight;
        MaxHeight = maxHeight;
        PaddingLeft = paddingLeft;
        PaddingRight = paddingRight;
        PaddingTop = paddingTop;
        PaddingBottom = paddingBottom;
        BorderTopWidth = borderTopWidth;
        BorderRightWidth = borderRightWidth;
        BorderBottomWidth = borderBottomWidth;
        BorderLeftWidth = borderLeftWidth;
        BorderTopColor = borderTopColor;
        BorderRightColor = borderRightColor;
        BorderBottomColor = borderBottomColor;
        BorderLeftColor = borderLeftColor;
    }

    /// <summary>Gets the resolved font family, or <see langword="null"/> when no family is selected.</summary>
    public string? FontFamily { get; }
    /// <summary>Gets the resolved font size in logical units.</summary>
    public double FontSize { get; }
    /// <summary>Gets the resolved font weight.</summary>
    public FontWeight FontWeight { get; }
    /// <summary>Gets the resolved text colour.</summary>
    public RgbColor Color { get; }
    /// <summary>Gets the optional resolved background colour, including alpha.</summary>
    public RgbaColor? BackgroundColor { get; }
    /// <summary>Gets the resolved corner radius in logical units.</summary>
    public double BorderRadius { get; }
    /// <summary>Gets the resolved width constraint.</summary>
    public LayoutLength Width { get; }
    /// <summary>Gets the resolved height constraint.</summary>
    public LayoutLength Height { get; }
    /// <summary>Gets the resolved minimum width constraint.</summary>
    public LayoutLength MinWidth { get; }
    /// <summary>Gets the resolved maximum width constraint.</summary>
    public LayoutLength MaxWidth { get; }
    /// <summary>Gets the resolved minimum height constraint.</summary>
    public LayoutLength MinHeight { get; }
    /// <summary>Gets the resolved maximum height constraint.</summary>
    public LayoutLength MaxHeight { get; }
    /// <summary>Gets the resolved left padding in logical units.</summary>
    public double PaddingLeft { get; }
    /// <summary>Gets the resolved right padding in logical units.</summary>
    public double PaddingRight { get; }
    /// <summary>Gets the resolved top padding in logical units.</summary>
    public double PaddingTop { get; }
    /// <summary>Gets the resolved bottom padding in logical units.</summary>
    public double PaddingBottom { get; }
    /// <summary>Gets the resolved top border width.</summary>
    public LayoutLength BorderTopWidth { get; }
    /// <summary>Gets the resolved right border width.</summary>
    public LayoutLength BorderRightWidth { get; }
    /// <summary>Gets the resolved bottom border width.</summary>
    public LayoutLength BorderBottomWidth { get; }
    /// <summary>Gets the resolved left border width.</summary>
    public LayoutLength BorderLeftWidth { get; }
    /// <summary>Gets the optional resolved top border colour.</summary>
    public RgbColor? BorderTopColor { get; }
    /// <summary>Gets the optional resolved right border colour.</summary>
    public RgbColor? BorderRightColor { get; }
    /// <summary>Gets the optional resolved bottom border colour.</summary>
    public RgbColor? BorderBottomColor { get; }
    /// <summary>Gets the optional resolved left border colour.</summary>
    public RgbColor? BorderLeftColor { get; }
}

/// <summary>Records supported drawing commands for a custom control's content.</summary>
/// <remarks>Gubb seals the builder when the drawing callback returns and paints the captured commands for that frame. Use it on the creating UI thread; do not retain it for a later paint.</remarks>
public sealed class CustomDrawingBuilder
{
    private static readonly IReadOnlyList<CustomDrawingCommand> EmptyCommands = Array.Empty<CustomDrawingCommand>();
    private static readonly IReadOnlyList<CustomDrawingCommand> BaseOnlyCommands = Array.AsReadOnly<CustomDrawingCommand>(
        [new CustomBaseContentMarker()]);
    private readonly int _ownerThreadId;
    private TextBoxGeometryPreparer? _prepareTextBox;
    private CustomControlStyleSnapshot? _styles;
    private List<CustomDrawingCommand>? _commands;
    private int _textLength;
    private int _baseMarkersBeforeFirstCommand;
    private bool _requestedNextFrame;
    private bool _sealed;

    internal CustomDrawingBuilder(int ownerThreadId, TextBoxGeometryPreparer? prepareTextBox = null,
        CustomControlStyleSnapshot? styles = null) =>
        (_ownerThreadId, _prepareTextBox, _styles) = (ownerThreadId, prepareTextBox, styles);

    /// <summary>Records an opaque rectangle.</summary>
    /// <param name="bounds">The rectangle in content-local logical coordinates.</param>
    /// <param name="colour">The rectangle's RGB colour.</param>
    public void FillRectangle(LogicalBounds bounds, RgbColor colour) => Add(new CustomFillRectangle(bounds, new RgbaColor(colour.R, colour.G, colour.B, 255)));

    /// <summary>Requests another window drawing after the current successful paint.</summary>
    /// <remarks>Call this on each drawing capture while an animation should continue. Only custom drawings in the window's ordinary content request frames; separately captured popup and status bar drawings, previews and drag representations remain passive. Requests are combined with Gubb's existing window redraw cadence and expire when no current visible, enabled custom drawing requests another frame.</remarks>
    /// <exception cref="InvalidOperationException">The builder is sealed or used from another thread.</exception>
    public void RequestNextFrame()
    {
        VerifyOpen();
        _requestedNextFrame = true;
    }

    /// <summary>Records a rectangle with an explicit alpha channel.</summary>
    /// <param name="bounds">The rectangle in content-local logical coordinates.</param>
    /// <param name="colour">The rectangle's RGBA colour.</param>
    public void FillRectangle(LogicalBounds bounds, RgbaColor colour) => Add(new CustomFillRectangle(bounds, colour));

    /// <summary>Records a rounded rectangle.</summary>
    /// <param name="bounds">The shape bounds in content-local logical coordinates.</param>
    /// <param name="radius">The corner radius in logical units.</param>
    /// <param name="background">The optional fill colour; <see langword="null"/> leaves the interior unfilled.</param>
    /// <param name="borderWidth">The border width in logical units.</param>
    /// <param name="borderColour">The optional border colour.</param>
    /// <param name="bottomBorderColour">An optional colour used for the bottom border edge.</param>
    /// <exception cref="ArgumentOutOfRangeException">A radius or border width is negative or non-finite.</exception>
    public void DrawRoundedBox(LogicalBounds bounds, double radius, RgbaColor? background, double borderWidth,
        RgbColor? borderColour, RgbColor? bottomBorderColour)
    {
        VerifyOpen();
        if (!double.IsFinite(radius) || radius < 0 || !double.IsFinite(borderWidth) || borderWidth < 0)
            throw new ArgumentOutOfRangeException(nameof(radius), "Rounded-box radius and border width must be finite and non-negative.");
        Add(new CustomRoundedBox(bounds, radius, background, borderWidth, borderColour, bottomBorderColour));
    }

    /// <summary>Records text using Gubb's prepared text geometry.</summary>
    /// <param name="text">Text to draw; Gubb's text validation rules apply.</param>
    /// <param name="bounds">The text bounds in content-local logical coordinates.</param>
    /// <param name="alignment">Horizontal alignment within <paramref name="bounds"/>.</param>
    /// <param name="baseline">Optional baseline in content-local coordinates. When omitted, the prepared first-line baseline is used.</param>
    /// <remarks>Text is single-line, must contain well-formed UTF-16 and cannot contain control characters or line separators. It uses the captured font family, size, weight and colour. One builder can capture at most 65,536 UTF-16 code units.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="text"/> contains control characters, line separators, or malformed UTF-16.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The alignment or baseline is invalid, or the captured text limit is exceeded.</exception>
    /// <exception cref="InvalidOperationException">The builder is sealed, used from another thread, or text preparation is unavailable.</exception>
    public void DrawText(string text, LogicalBounds bounds, TextAlignment alignment = TextAlignment.Left,
        double? baseline = null)
    {
        VerifyOpen();
        ArgumentNullException.ThrowIfNull(text);
        if (!Enum.IsDefined(alignment)) throw new ArgumentOutOfRangeException(nameof(alignment));
        if (baseline is { } explicitBaseline && !double.IsFinite(explicitBaseline))
            throw new ArgumentOutOfRangeException(nameof(baseline), "A text baseline must be finite.");
        if (text.Length > 65_536 || _textLength > 65_536 - text.Length)
            throw new ArgumentOutOfRangeException(nameof(text), "Captured custom text is limited to 65,536 UTF-16 code units.");
        TextBox.Validate(text);
        if (text.Length == 0) return;
        if (_styles is null || _prepareTextBox is null)
            throw new InvalidOperationException("Captured text drawing requires the active control text preparer.");

        CustomControlStyleSnapshot styles = _styles;
        TextBoxGeometryPreparer prepareTextBox = _prepareTextBox;
        TextEditorGeometry geometry = prepareTextBox(text, styles.FontFamily, styles.FontSize,
            isPassword: false, weight: styles.FontWeight);
        if (geometry.Lines.Count == 0) return;
        TextEditorLineGeometry line = geometry.Lines[0];
        var layout = new PreparedTextLayout(styles.FontSize, bounds.Width, geometry.LineHeight,
            [new PreparedTextLine(baseline is { } y ? y - bounds.Y : line.Baseline,
                line.Glyphs, geometry.LineHeight)]);
        Add(new CustomDrawText(layout, styles.Color, bounds, alignment));
        _textLength += text.Length;
    }

    internal void DrawBaseContent()
    {
        VerifyOpen();
        if (_commands is null) _baseMarkersBeforeFirstCommand++;
        else Add(new CustomBaseContentMarker());
    }

    internal void AddTranslated(CustomDrawingCommand command, double offsetX, double offsetY)
    {
        VerifyOpen();
        Add(command switch
        {
            CustomFillRectangle fill => fill with { Bounds = Translate(fill.Bounds, offsetX, offsetY) },
            CustomRoundedBox rounded => rounded with { Bounds = Translate(rounded.Bounds, offsetX, offsetY) },
            CustomDrawText text => text with { Bounds = Translate(text.Bounds, offsetX, offsetY) },
            CustomBaseContentMarker marker => marker,
            _ => throw new InvalidOperationException("The custom drawing capture contains an unsupported command.")
        });
    }

    internal IReadOnlyList<CustomDrawingCommand> Freeze()
    {
        VerifyOpen();
        if (_commands is null)
        {
            Seal();
            return _baseMarkersBeforeFirstCommand switch
            {
                0 => EmptyCommands,
                1 => BaseOnlyCommands,
                _ => Array.AsReadOnly(Enumerable.Repeat<CustomDrawingCommand>(
                    new CustomBaseContentMarker(), _baseMarkersBeforeFirstCommand).ToArray())
            };
        }
        CustomDrawingCommand[] frozen = _commands.ToArray();
        Seal();
        return Array.AsReadOnly(frozen);
    }

    internal void Seal()
    {
        _commands = null;
        _styles = null;
        _prepareTextBox = null;
        _sealed = true;
    }

    internal bool RequestedNextFrame => _requestedNextFrame;

    private void Add(CustomDrawingCommand command)
    {
        VerifyOpen();
        if (_commands is null)
        {
            _commands = [];
            for (int index = 0; index < _baseMarkersBeforeFirstCommand; index++)
                _commands.Add(new CustomBaseContentMarker());
            _baseMarkersBeforeFirstCommand = 0;
        }
        _commands.Add(command);
    }

    private void VerifyOpen()
    {
        if (Environment.CurrentManagedThreadId != _ownerThreadId)
            throw new InvalidOperationException("Custom drawing commands must be recorded on the owning UI thread.");
        if (_sealed) throw new InvalidOperationException("The custom drawing capture has ended.");
    }

    private static LogicalBounds Translate(LogicalBounds bounds, double x, double y) =>
        new(bounds.X + x, bounds.Y + y, bounds.Width, bounds.Height);
}

internal abstract record CustomDrawingCommand;
internal sealed record CustomFillRectangle(LogicalBounds Bounds, RgbaColor Colour) : CustomDrawingCommand;
internal sealed record CustomRoundedBox(LogicalBounds Bounds, double Radius, RgbaColor? Background,
    double BorderWidth, RgbColor? BorderColour, RgbColor? BottomBorderColour) : CustomDrawingCommand;
internal sealed record CustomDrawText(PreparedTextLayout Layout, RgbColor Foreground, LogicalBounds Bounds,
    TextAlignment Alignment) : CustomDrawingCommand;
internal sealed record CustomBaseContentMarker : CustomDrawingCommand;
internal readonly record struct CustomContentPadding(double Left, double Right, double Top, double Bottom);
internal sealed record CustomContentDrawingCapture(CustomContentPadding Padding,
    IReadOnlyList<CustomDrawingCommand> Commands, bool RequestsNextFrame);
internal static class CustomContentDrawingParts
{
    internal static IReadOnlyList<IReadOnlyList<CustomDrawingCommand>?> Split(
        IReadOnlyList<CustomDrawingCommand> commands)
    {
        var parts = new List<IReadOnlyList<CustomDrawingCommand>?>();
        var segment = new List<CustomDrawingCommand>();
        foreach (CustomDrawingCommand command in commands)
        {
            if (command is CustomBaseContentMarker)
            {
                if (segment.Count != 0)
                {
                    parts.Add(Array.AsReadOnly(segment.ToArray()));
                    segment.Clear();
                }
                parts.Add(null);
            }
            else segment.Add(command);
        }
        if (segment.Count != 0) parts.Add(Array.AsReadOnly(segment.ToArray()));
        return Array.AsReadOnly(parts.ToArray());
    }
}

/// <summary>Base class for an application-defined, drawn leaf control with ordinary Gubb input and focus behaviour.</summary>
/// <remarks>Implement the measurement and drawing hooks. A custom control cannot contain child nodes, including text nodes; use the compiled component path for composites. These hooks replace content work while Gubb retains layout, input, focus, enabled-state and resource ownership.</remarks>
public abstract class CustomControl : Control, IActivationControl
{
    internal override bool CanDrawFocusOutline => true;
    internal override void CollectDisableDependencies(UiElement dependent,
        DisableRevisionDependencyContext context, Action<UiElement> add)
    {
        base.CollectDisableDependencies(dependent, context, add);
        if (!ReferenceEquals(this, dependent) || context != DisableRevisionDependencyContext.Direct) return;
        for (UiNode? node = Parent; node is not null; node = node.Parent)
            if (node is Control ancestor) add(ancestor);
    }

    internal override bool? EnabledSelectorState => IsEnabledForSelector;
    private EventHandler? _activated;
    private long _inputEligibilityRevision;
    private long _inputPressEligibilityRevision;

    /// <summary>Initialises a custom drawn leaf control.</summary>
    protected CustomControl() { }

    internal bool AcceptsKeyboardActivation(bool shift, bool control, bool alt) => !shift && !control && !alt;
    internal bool SuppressKeyboardActivationRepeat(bool repeat) => repeat;

    internal override bool HandleFocusedKey(ControlCoordinator root, Control focusedPart, EditorKey key, bool repeat,
        bool shift, bool control, bool alt, bool super, bool shortcut)
    {
        if (!ReferenceEquals(focusedPart, this) || key != EditorKey.Enter) return false;
        root.VerifyOwnerThreadForOwner();
        if (!root.IsKeyboardFocusedForOwner || root.InputOwnerForOwner != 0 ||
            !ReferenceEquals(root.FocusedControlForOwner, this) ||
            !root.IsCurrentKeyboardTargetForOwner(this, AttachmentVersion) ||
            !AcceptsKeyboardActivation(shift, control || super, alt)) return false;
        if (SuppressKeyboardActivationRepeat(repeat)) return true;

        long attachment = AttachmentVersion;
        long focusRevision = root.KeyboardFocusRevisionForOwner;
        long inputRevision = root.InputRevisionForOwner;
        long interaction = root.InteractionGenerationForOwner;
        ControlCoordinator.DisableRevisionStamp disable = root.CaptureDisableRevisionStampForOwner(this);
        root.EnsureCurrentForOwner();
        if (root.IsDisposedForOwner || !disable.IsCurrent || !root.IsKeyboardFocusedForOwner ||
            root.InputOwnerForOwner != 0 || root.KeyboardFocusRevisionForOwner != focusRevision ||
            root.InputRevisionForOwner != inputRevision || root.InteractionGenerationForOwner != interaction ||
            IsDisposed || AttachmentVersion != attachment || !ReferenceEquals(root.FocusedControlForOwner, this) ||
            !root.IsCurrentKeyboardTargetForOwner(this, attachment)) return true;

        ((IActivationControl)this).DispatchActivation();
        return true;
    }

    /// <summary>Raised after Gubb accepts pointer or keyboard activation of this control.</summary>
    /// <remarks>Pointer activation completes on release over the control; keyboard activation uses Enter when this control owns focus.</remarks>
    public event EventHandler? Activated
    {
        add { VerifyOwnerThread(); _activated += value; }
        remove { VerifyOwnerThread(); _activated -= value; }
    }

    /// <summary>Gets whether an accepted input press has put the control in its pressed appearance.</summary>
    public bool IsPressed => IsInputPressPressed;
    internal override bool IsPressedForContentDrawing => IsPressed;

    internal override UiElement? ResolvePressTarget() => this;
    internal override UiElement? ResolveInputFocusTarget() => this;
    internal override bool ContinuePointerPressAfterFocus(bool focusRequestSucceeded) => focusRequestSucceeded;
    internal override bool CanContinueInputPress(Control? proposedFocusTarget) => ReferenceEquals(proposedFocusTarget, this);
    internal override bool CanContinueInputPress(long identity, InputPressRootStamp expected, InputPressRootStamp current) =>
        HasInputPressIdentity(identity) && _inputPressEligibilityRevision == _inputEligibilityRevision && expected == current;
    internal override bool CanActivateInputPress(long identity, bool hasKeyboardFocus) =>
        HasInputPressIdentity(identity) && _inputPressEligibilityRevision == _inputEligibilityRevision && hasKeyboardFocus;

    internal override bool TryBeginInputPressOwnerState(long identity)
    {
        _inputPressEligibilityRevision = _inputEligibilityRevision;
        return true;
    }

    internal override bool CanUpdateInputPress(long identity) =>
        _inputPressEligibilityRevision == _inputEligibilityRevision;
    internal override bool CanCompleteInputPress(long identity) =>
        _inputPressEligibilityRevision == _inputEligibilityRevision;
    internal override bool ActivateInputPress(long identity)
    {
        DispatchActivated();
        return true;
    }

    /// <summary>Invalidates the captured drawing after subclass-owned visual state changes.</summary>
    public new void InvalidatePaint() => base.InvalidatePaint();

    /// <summary>Requests layout and drawing after subclass-owned measured state changes.</summary>
    public new void InvalidateMeasure() => base.InvalidateMeasure();

    /// <summary>Measures the custom content for the current layout request.</summary>
    /// <param name="input">The request, available width and captured styles.</param>
    /// <returns>Minimum width, preferred width and height for the requested measurement.</returns>
    /// <remarks>Return finite, non-negative dimensions, with preferred width at least minimum width. Gubb applies CSS sizing, padding and layout constraints around this content measurement. The input is callback-scoped.</remarks>
    protected abstract override CustomContentMeasurement MeasureIntrinsicContent(CustomControlMeasureInput input);

    /// <summary>Records this control's content drawing.</summary>
    /// <param name="input">The captured content geometry, styles and interaction state.</param>
    /// <param name="drawing">The builder for drawing commands.</param>
    /// <remarks>This hook records the custom control's entire content drawing. Gubb seals the builder when this method returns.</remarks>
    protected abstract override void BuildContentDrawing(CustomControlPaintInput input, CustomDrawingBuilder drawing);

    internal override ContentMeasurement MeasureContent(ContentMeasurementContext context, double availableWidth)
    {
        VerifyOwnerThread();
        VerifyLeaf();
        CustomContentMeasurementRequest request = context.IsIntrinsicWidthRequest
            ? CustomContentMeasurementRequest.Width : CustomContentMeasurementRequest.Both;
        var input = new CustomControlMeasureInput(request, availableWidth, CaptureExtensionStyles(),
            static () => new CustomContentMeasurement(0, 0, 0));
        CustomContentMeasurement result = MeasureExtensionContent(input);
        VerifyLeaf();
        if (!double.IsFinite(result.MinContentWidth) || !double.IsFinite(result.PreferredContentWidth) ||
            !double.IsFinite(result.Height) || result.MinContentWidth < 0 ||
            result.PreferredContentWidth < result.MinContentWidth || result.Height < 0)
            throw new InvalidOperationException("Custom intrinsic measurement must return finite, non-negative, ordered dimensions.");
        return new ContentMeasurement(result.MinContentWidth, result.PreferredContentWidth, result.Height);
    }

    internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default)
    {
        VerifyOwnerThread();
        VerifyLeaf();
        CustomContentDrawingCapture capture = CaptureContentDrawing(context.ContentBounds, context.PrepareTextBox,
            context.HasFocus, IsInputPressPressed, ControlEnabledState.IsEnabled(this));
        VerifyLeaf();
        return new CustomControlDrawing(capture.Commands, capture.Padding.Left, capture.Padding.Top);
    }

    internal override void OnEnabledChanged(bool previous, bool current)
    {
        unchecked { _inputEligibilityRevision++; }
        EndCurrentInputPress();
        if (!current) SetActivationPressed(false);
        base.OnEnabledChanged(previous, current);
    }

    internal override void OnDetaching()
    {
        unchecked { _inputEligibilityRevision++; }
        EndCurrentInputPress();
        SetActivationPressed(false);
        base.OnDetaching();
    }

    internal override void ReleaseOwnedResources()
    {
        _activated = null;
        unchecked { _inputEligibilityRevision++; }
        _inputPressEligibilityRevision = 0;
        ResetInputPressStateForDisposal();
        base.ReleaseOwnedResources();
    }

    bool IActivationControl.IsPressed => IsPressed;
    long IActivationControl.InputEligibilityRevision => _inputEligibilityRevision;
    void IActivationControl.SetPressed(bool pressed) => SetActivationPressed(pressed);
    void IActivationControl.DispatchActivation() => DispatchActivated();

    /// <summary>Raises <see cref="Activated"/> after an accepted activation.</summary>
    /// <remarks>Override to add activation behaviour. Call <c>base.OnActivated()</c> to notify registered <see cref="Activated"/> handlers.</remarks>
    protected virtual void OnActivated() => _activated?.Invoke(this, EventArgs.Empty);

    private void DispatchActivated() => OnActivated();

    private void SetActivationPressed(bool pressed)
    {
        VerifyOwnerThread();
        SetInputPressAppearance(pressed);
    }

    internal override bool IsEnabledForSelector
    {
        get
        {
            if (!ControlEnabledState.IsEnabledByDefault(this)) return false;
            for (UiElement? ancestor = Parent; ancestor is not null; ancestor = ancestor.Parent)
                if (ancestor is Control ancestorControl && (ancestorControl.IsDisposed || !ancestorControl.IsEnabled)) return false;
            return true;
        }
    }

    internal override bool IsInputEligible => IsEnabledForSelector;

    private void VerifyLeaf()
    {
        if (InternalChildren.Count != 0)
            throw new NotSupportedException("CustomControl is a leaf; use the compiled component path for composites.");
    }

    internal void VerifyLeafForContent() => VerifyLeaf();
}

internal interface IActivationControl
{
    bool IsPressed { get; }
    long InputEligibilityRevision { get; }
    void SetPressed(bool pressed);
    void DispatchActivation();
}
