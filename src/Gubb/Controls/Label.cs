using Gubb.Drawing;
using Gubb.Assets;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>Text and basic appearance data for a display-only label.</summary>
public sealed class Label : Control
{
    private object _fontFamilyRequestIdentity = new();
    private UiElement? _target;
    private long _associationGeneration;
    private string? _pendingTargetId;
    private RasterImage? _icon;

    public Label()
    {
        Tag = "label";
        SetEffectiveUntyped(StyleProperties.Color, new EffectiveStyle<RgbColor>(FrameworkStyleDefaults.Foreground, new StyleSource(StyleOrigin.Framework)));
        SetEffectiveUntyped(StyleProperties.FontSize, new EffectiveStyle<double>(FrameworkStyleDefaults.LabelFontSize.Value.Value, new StyleSource(StyleOrigin.Framework)));
    }

    public string Text
    {
        get => GetPlainTextContent();
        set
        {
            VerifyOwnerThread();
            ArgumentNullException.ThrowIfNull(value);
            PlainLabelAdmission.ValidateText(value, nameof(value));
            var children = InternalChildren;
            if (value.Length == 0 && children.Count == 0) return;
            if (value.Length > 0 && children.Count == 1 && children[0] is UiText text && text.Text.Length > 0)
            {
                text.Text = value;
                return;
            }
            SetPlainTextContent(value);
        }
    }

    /// <summary>Gets or sets the optional leading image shown beside the label text.</summary>
    public RasterImage? Icon
    {
        get { VerifyOwnerThread(); return _icon; }
        set
        {
            VerifyOwnerThread();
            if (ReferenceEquals(_icon, value)) return;
            bool slotChanged = (_icon is null) != (value is null);
            _icon = value;
            NotifyChanged(slotChanged ? Gubb.Ui.UiChangeKind.Layout : Gubb.Ui.UiChangeKind.Paint);
        }
    }

    /// <summary>The control activated when this label is pressed.</summary>
    public UiElement? Target
    {
        get { VerifyOwnerThread(); return _target; }
        set
        {
            VerifyOwnerThread();
            if (value is not null && value is not (CheckBox or RadioButton or TextBox or TextEditor or Slider or Button or DropDownList or NumericUpDown or ComboBox))
                throw new ArgumentException("A label target must be a CheckBox, RadioButton, TextBox, TextEditor, Slider, Button, DropDownList, NumericUpDown, or ComboBox.", nameof(value));
            if (ReferenceEquals(_target, value)) return;
            _target = value;
            unchecked { _associationGeneration++; }
            NotifyChanged(Gubb.Ui.UiChangeKind.State);
        }
    }

    internal long AssociationGeneration { get { VerifyOwnerThread(); return _associationGeneration; } }
    internal string? PendingTargetId { get { VerifyOwnerThread(); return _pendingTargetId; } }
    internal void StageTargetId(string id) { VerifyOwnerThread(); _pendingTargetId = id; }
    internal void ClearPendingTargetId() { VerifyOwnerThread(); _pendingTargetId = null; }

    protected override void DisposeCore()
    {
        _icon = null;
        _target = null;
        _pendingTargetId = null;
        unchecked { _associationGeneration++; }
        base.DisposeCore();
    }

    /// <summary>Font family override for drawing. Null uses the inherited CSS family, or the backend default when none is set.</summary>
    public string? FontFamily
    {
        get
        {
            VerifyOwnerThread();
            return LocalStyle.TryGet(StyleProperties.FontFamily, out string? family) ? family : null;
        }
        set
        {
            VerifyOwnerThread();
            if (value is null)
            {
                LocalStyle.Clear(StyleProperties.FontFamily);
                return;
            }
            if (LocalStyle.TryGet(StyleProperties.FontFamily, out string? current) && current == value) return;
            LocalStyle.SetLegacyLabelFontFamily(StyleProperties.FontFamily, value);
        }
    }

    internal string? ActiveFontFamily
    {
        get
        {
            VerifyOwnerThread();
            return LocalStyle.TryGet(StyleProperties.FontFamily, out string? localFamily)
                ? localFamily
                : TryGetEffective(StyleProperties.FontFamily, out var family) ? family.Value : null;
        }
    }

    internal bool HasLocalFontFamily
    {
        get { VerifyOwnerThread(); return LocalStyle.TryGet(StyleProperties.FontFamily, out _); }
    }

    internal void RotateFontFamilyRequestIdentity() => _fontFamilyRequestIdentity = new object();

    internal bool HasIcon { get { VerifyOwnerThread(); return _icon is not null; } }

    /// <summary>Font size in logical pixels at 96 DPI.</summary>
    public double FontSize
    {
        get
        {
            VerifyOwnerThread();
            if (LocalStyle.TryGet(StyleProperties.FontSize, out var local)) return local;
            return TryGetEffective(StyleProperties.FontSize, out var effective) ? effective.Value : FrameworkStyleDefaults.FontSizeFor(this);
        }
        set
        {
            VerifyOwnerThread();
            PlainLabelAdmission.ValidateFontSize(value, nameof(value));
            LocalStyle.Set(StyleProperties.FontSize, value);
        }
    }

    public RgbColor Foreground
    {
        get
        {
            VerifyOwnerThread();
            if (LocalStyle.TryGet(StyleProperties.Color, out var local)) return local;
            return TryGetEffective(StyleProperties.Color, out var effective) ? effective.Value : FrameworkStyleDefaults.Foreground;
        }
        set
        {
            VerifyOwnerThread();
            if (LocalStyle.TryGet(StyleProperties.Color, out var local) && local == value) return;
            LocalStyle.Set(StyleProperties.Color, value);
        }
    }

    public bool ClearForegroundOverride() => LocalStyle.Clear(StyleProperties.Color);
    public bool ClearFontSizeOverride() => LocalStyle.Clear(StyleProperties.FontSize);

    internal override ContentMeasurement MeasureContent(ContentMeasurementContext context, double availableWidth)
    {
        VerifyOwnerThread();
        string text = GetPlainTextContent();
        double fontSize = EffectiveFontSize;
        PreparedTextLayout? prepared = PrepareLayoutContent(context, availableWidth, text, fontSize);
        OverflowWrapMode overflowWrap = EffectiveOverflowWrap;
        TextContentMetrics metrics;
        if (overflowWrap == OverflowWrapMode.Anywhere)
        {
            InlineTextIntrinsicMeasurer measureInline = context.MeasureInlineIntrinsic
                ?? throw new NotSupportedException("Label overflow-wrap:anywhere requires an inline text measurement provider.");
            var run = new InlineTextRun(text, 0, FontFamily: ActiveFontFamily, FontSize: fontSize,
                Weight: EffectiveFontWeight, OverflowWrap: overflowWrap);
            InlineTextIntrinsicWidths widths = measureInline([run], ActiveFontFamily, fontSize,
                WhiteSpaceMode.Normal, EffectiveFontWeight);
            metrics = new TextContentMetrics(widths.MinContentWidth, widths.MaxContentWidth, prepared!.Height);
        }
        else
        {
            TextContentMeasurer measure = context.MeasureText
                ?? throw new NotSupportedException("Label intrinsic sizing requires a text measurement provider.");
            metrics = measure(text, ActiveFontFamily, fontSize, wrap: true, EffectiveFontWeight,
                HasLocalFontFamily ? _fontFamilyRequestIdentity : null);
        }
        double widthOffset = _icon is null ? 0 : IconSize + (HasVisibleCaption(text) ? IconGap : 0);
        return new ContentMeasurement(metrics.MinContentWidth + widthOffset, metrics.MaxContentWidth + widthOffset,
            Math.Max(prepared?.Height ?? metrics.LineHeight, _icon is null ? 0 : IconSize), prepared);
    }

    internal override PreparedTextLayout? PrepareLayoutContent(ContentMeasurementContext context, double availableWidth)
    {
        VerifyOwnerThread();
        string text = GetPlainTextContent();
        double fontSize = EffectiveFontSize;
        return PrepareLayoutContent(context, availableWidth, text, fontSize);
    }

    private PreparedTextLayout? PrepareLayoutContent(ContentMeasurementContext context, double availableWidth,
        string text, double fontSize)
    {
        ValidatePlainLabelAdmission(text, fontSize);
        OverflowWrapMode overflowWrap = EffectiveOverflowWrap;
        PreparedTextLayout prepared;
        if (overflowWrap == OverflowWrapMode.Anywhere)
        {
            InlineTextPreparer prepareInline = context.PrepareInline
                ?? throw new NotSupportedException("Label overflow-wrap:anywhere requires an inline text preparer.");
            var run = new InlineTextRun(text, 0, FontFamily: ActiveFontFamily, FontSize: fontSize,
                Weight: EffectiveFontWeight, OverflowWrap: overflowWrap);
            prepared = prepareInline([run], ActiveFontFamily, fontSize, TextWidth(availableWidth, text),
                TextAlignment.Left, WhiteSpaceMode.Normal, EffectiveFontWeight).Text;
        }
        else
        {
            if (context.PrepareText is null) return null;
            prepared = context.PrepareText(text, ActiveFontFamily, fontSize,
                TextWidth(availableWidth, text), EffectiveFontWeight)
                ?? throw new InvalidOperationException("Plain text preparation returned null.");
        }
        if (prepared.Width != TextWidth(availableWidth, text) || prepared.FontSize != fontSize)
            throw new InvalidOperationException("Prepared text dimensions do not match the requested width and font size.");
        return prepared;
    }

    private double EffectiveFontSize => TryGetEffective(StyleProperties.FontSize, out EffectiveStyle<double> effectiveFontSize)
        ? effectiveFontSize.Value : FrameworkStyleDefaults.FontSizeFor(this);
    private FontWeight EffectiveFontWeight => TryGetEffective(StyleProperties.FontWeight, out EffectiveStyle<FontWeight> weight) ? weight.Value : FontWeight.Normal;
    private OverflowWrapMode EffectiveOverflowWrap => TryGetEffective(StyleProperties.OverflowWrap, out EffectiveStyle<OverflowWrapMode> wrap)
        ? wrap.Value : StyleProperties.OverflowWrap.InitialValue;

    internal override bool HasCollapsibleEmptyContent
    {
        get
        {
            VerifyOwnerThread();
            return _icon is null && GetPlainTextContent().All(character => character is ' ' or '\t' or '\r' or '\n' or '\f');
        }
    }

    internal override void ValidateLayoutContent()
    {
        VerifyOwnerThread();
        if (InternalChildren.Any(child => child is not UiText))
            throw new NotSupportedException("Label controls can contain text runs only.");
    }

    internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default)
    {
        VerifyOwnerThread();
        ValidatePlainLabelAdmission(GetPlainTextContent(), EffectiveFontSize);
        var foreground = TryGetEffective(StyleProperties.Color, out var effectiveForeground)
            ? effectiveForeground.Value
            : LocalStyle.TryGet(StyleProperties.Color, out var localForeground) ? localForeground : FrameworkStyleDefaults.Foreground;
        RgbaColor? background = TryGetEffective(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> effectiveBackground)
            ? effectiveBackground.Value : null;
        if (context.SeparateBlockDecoration) background = null;
        var alignment = TryGetEffective(StyleProperties.TextAlign, out var effectiveAlignment)
            ? effectiveAlignment.Value : TextAlignment.Left;
        if (context.PreparedText is { } prepared)
        {
            if (_icon is null) return new PreparedLabelDrawing(prepared, foreground, background, alignment);
            string text = GetPlainTextContent();
            return new PreparedLabelDrawing(prepared, foreground, background, alignment, _icon.Decoded, TextOffset(text));
        }
        var fontSize = TryGetEffective(StyleProperties.FontSize, out var effectiveFontSize)
            ? effectiveFontSize.Value
            : LocalStyle.TryGet(StyleProperties.FontSize, out var localFontSize) ? localFontSize : FrameworkStyleDefaults.FontSizeFor(this);
        string? fontFamily = ActiveFontFamily;
        object fontFamilyRequestIdentity = HasLocalFontFamily ? _fontFamilyRequestIdentity : (object?)fontFamily ?? _fontFamilyRequestIdentity;
        string caption = GetPlainTextContent();
        return _icon is null
            ? new LabelDrawing(caption, fontFamily, fontSize, foreground, background, fontFamilyRequestIdentity, alignment, EffectiveFontWeight)
            : new LabelDrawing(caption, fontFamily, fontSize, foreground, background,
                fontFamilyRequestIdentity, alignment, EffectiveFontWeight, _icon.Decoded, TextOffset(caption));
    }

    private const double IconSize = Button.IconSlotHeight;
    private const double IconGap = Button.IconSlotWidth - Button.IconSlotHeight;
    private double TextOffset(string text) => _icon is null ? 0 : IconSize + (HasVisibleCaption(text) ? IconGap : 0);
    private double TextWidth(double width, string text) => _icon is null ? width : Math.Max(0, width - TextOffset(text));
    private static bool HasVisibleCaption(string text) => !string.IsNullOrWhiteSpace(text);

    private void ValidatePlainLabelAdmission(string text, double fontSize)
    {
        PlainLabelAdmission.ValidateText(text, nameof(Text));
        if (!PlainLabelAdmission.IsValidFontSize(fontSize))
        {
            string source = "effective font-size";
            if (TryGetEffective(StyleProperties.FontSize, out EffectiveStyle<double> effective))
                source = effective.Source.Selector is { Length: > 0 } selector
                    ? $"font-size from selector '{selector}'"
                    : $"font-size from {effective.Source.Origin}";
            throw new InvalidOperationException($"Label {source} must be positive, finite and no greater than {PlainLabelAdmission.MaximumFontSize} logical pixels.");
        }
    }

}
