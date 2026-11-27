using Gubb.Drawing;
using Gubb.Assets;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

public sealed class Button : Control
{
    internal const string ThemeFaceClassName = "gubb-button-face";
    internal const string MenuBarHeaderClassName = "gubb-menu-bar-header";
    internal const string MenuBarHeaderOpenClassName = "gubb-menu-bar-header-open";
    internal const string FileChooserRowClassName = "gubb-file-chooser-row";
    internal bool? CheckState { get; set; }
    internal bool IsTreeDisclosure { get; set; }
    private bool _menuBarHeaderRole;
    private bool _menuBarHeaderOpen;
    private bool _frameworkThemeFace = true;
    internal string? AuthoredMenuJson { get; set; }
    private EventHandler? _click;
    internal Func<Button, long>? ClickDispatching { get; set; }
    internal Action<Button, long, bool>? ClickDispatched { get; set; }
    private bool _isPressed;
    private RasterImage? _icon;
    private bool _reserveIconSlot;
    private string? _semanticNameOverride;
    internal Calendar? CalendarOwner { get; set; }
    internal DecodedRasterImage? ListRowImage { get; private set; }
    internal ListBoxRowDecorationKind? ListRowDecoration { get; private set; }
    private bool UsesPublicIcon => _icon is not null && ListRowDecoration is null && !IsTreeDisclosure &&
        !(Parent is ComboBox comboBox && ReferenceEquals(comboBox.Arrow, this));

    internal void SetListRowDecoration(DecodedRasterImage? image, ListBoxRowDecorationKind kind)
    {
        VerifyOwnerThread();
        bool firstRoleAssignment = ListRowDecoration is null;
        if (firstRoleAssignment)
        {
            LocalStyle.Set(StyleProperties.TextAlign, TextAlignment.Left);
            LocalStyle.Set(StyleProperties.Appearance, ControlAppearance.None);
            LocalStyle.Set(StyleProperties.BorderRadius, 0d);
            LocalStyle.Set(LayoutProperties.PaddingTop, 0d);
            LocalStyle.Set(LayoutProperties.PaddingBottom, 0d);
            LocalStyle.Set(LayoutProperties.MarginTop, 0d);
            LocalStyle.Set(LayoutProperties.MarginBottom, 0d);
        }
        if (ReferenceEquals(ListRowImage, image) && ListRowDecoration == kind) return;
        ListRowImage = image;
        ListRowDecoration = kind;
        NotifyChanged(firstRoleAssignment ? UiChangeKind.Style : UiChangeKind.Paint);
    }

    internal bool IsMenuBarHeaderRole { get { VerifyOwnerThread(); return _menuBarHeaderRole; } }
    internal bool IsMenuBarHeaderOpen { get { VerifyOwnerThread(); return _menuBarHeaderOpen; } }
    internal bool IsMenuBarHeaderPreRegistered { get { VerifyOwnerThread(); return _menuBarHeaderRole; } }

    internal bool HasFrameworkSelectorClass(string className)
    {
        VerifyOwnerThread();
        return className == ThemeFaceClassName ? _frameworkThemeFace && !_menuBarHeaderRole :
            className == MenuBarHeaderClassName ? _menuBarHeaderRole :
            className == MenuBarHeaderOpenClassName ? _menuBarHeaderRole && _menuBarHeaderOpen :
            className == FileChooserRowClassName && ListRowDecoration is not null;
    }

    internal bool SetMenuBarHeaderStyleState(bool role, bool open)
    {
        VerifyOwnerThread();
        open &= role;
        if (_menuBarHeaderRole == role && _menuBarHeaderOpen == open) return false;
        _menuBarHeaderRole = role;
        _menuBarHeaderOpen = open;
        NotifyChanged(UiChangeKind.Style);
        return true;
    }

    public Button(string caption = "Button")
    {
        ArgumentNullException.ThrowIfNull(caption);
        Tag = "button";
        SetPlainTextContent(caption);
    }

    internal void SetFrameworkThemeFace(bool enabled)
    {
        VerifyOwnerThread();
        if (_frameworkThemeFace == enabled) return;
        _frameworkThemeFace = enabled;
        NotifyChanged(UiChangeKind.Style);
    }

    public string Caption
    {
        get => GetPlainTextContent();
        set
        {
            VerifyOwnerThread();
            SetPlainTextContent(value);
        }
    }

    /// <summary>Gets or sets the optional leading image shown with the button caption.</summary>
    public RasterImage? Icon
    {
        get { VerifyOwnerThread(); return _icon; }
        set
        {
            VerifyOwnerThread();
            if (ReferenceEquals(_icon, value)) return;
            bool reservesSlot = (_icon is null) != (value is null) && !_reserveIconSlot;
            _icon = value;
            NotifyChanged(reservesSlot ? UiChangeKind.Layout : UiChangeKind.Paint);
        }
    }

    internal bool ReserveIconSlot
    {
        get { VerifyOwnerThread(); return _reserveIconSlot; }
        set
        {
            VerifyOwnerThread();
            if (_reserveIconSlot == value) return;
            bool oldReserved = _reserveIconSlot || _icon is not null;
            _reserveIconSlot = value;
            bool newReserved = _reserveIconSlot || _icon is not null;
            if (oldReserved != newReserved) NotifyChanged(UiChangeKind.Layout);
        }
    }

    internal string SemanticName
    {
        get { VerifyOwnerThread(); return _semanticNameOverride ?? Caption; }
    }

    public void SetSemanticNameOverride(string? name)
    {
        VerifyOwnerThread();
        _semanticNameOverride = name;
    }

    public bool IsPressed
    {
        get { VerifyOwnerThread(); return _isPressed; }
    }

    public event EventHandler? Click
    {
        add { VerifyOwnerThread(); _click += value; }
        remove { VerifyOwnerThread(); _click -= value; }
    }

    private string? EffectiveFontFamily => TryGetEffective(StyleProperties.FontFamily, out var family) ? family.Value : null;
    private FontWeight EffectiveFontWeight => TryGetEffective(StyleProperties.FontWeight, out EffectiveStyle<FontWeight> weight) ? weight.Value : FontWeight.Normal;

    internal override ContentMeasurement MeasureContent(ContentMeasurementContext context, double availableWidth)
    {
        VerifyOwnerThread();
        string caption = FirstLine(GetPlainTextContent());
        bool usesIcon = UsesPublicIcon || _reserveIconSlot;
        double fontSize = TryGetEffective(StyleProperties.FontSize, out EffectiveStyle<double> font)
            ? font.Value : FrameworkStyleDefaults.FontSizeFor(this);
        (double captionAdvance, double lineHeight) = MeasureFirstLine(context.MeasureText, caption,
            EffectiveFontFamily, fontSize, EffectiveFontWeight, "Button intrinsic sizing requires a text measurement provider.");
        double width = captionAdvance;
        if (usesIcon) width += IconSlotWidth;
        if (CheckState.HasValue)
        {
            width += 24;
            return new ContentMeasurement(width, width, Math.Max(24, Math.Max(lineHeight, usesIcon ? IconSlotHeight : 0)));
        }
        return new ContentMeasurement(width, width, Math.Max(lineHeight, usesIcon ? IconSlotHeight : 0));
    }

    internal override void ValidateLayoutContent()
    {
        VerifyOwnerThread();
        if (InternalChildren.Any(child => child is not UiText))
            throw new NotSupportedException("Button controls can contain text runs only.");
    }

    internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default)
    {
        VerifyOwnerThread();
        RgbColor foreground = TryGetEffective(StyleProperties.Color, out EffectiveStyle<RgbColor> color) ? color.Value : FrameworkStyleDefaults.Foreground;
        double fontSize = TryGetEffective(StyleProperties.FontSize, out EffectiveStyle<double> font) ? font.Value : FrameworkStyleDefaults.FontSizeFor(this);
        RgbaColor? background = TryGetEffective(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> effectiveBackground)
            ? effectiveBackground.Value : FrameworkStyleDefaults.BackgroundFor(this);
        string caption = GetPlainTextContent();
        DecodedRasterImage? icon = UsesPublicIcon ? _icon!.Decoded : null;
        bool reserveIconSlot = _reserveIconSlot || icon is not null;
        TextAlignment alignment = TryGetEffective(StyleProperties.TextAlign, out var effectiveAlignment)
            ? effectiveAlignment.Value : TextAlignment.Left;
        double? captionAdvance = !reserveIconSlot || alignment == TextAlignment.Left ? null : MeasureFirstLine(context.MeasureText, FirstLine(caption),
            EffectiveFontFamily, fontSize, EffectiveFontWeight, "Button icon drawing requires a text measurement provider.").Advance;
        return new ButtonDrawing(caption, foreground, fontSize,
            context.SeparateBlockDecoration ? null : background, EffectiveFontFamily,
            alignment, CheckState,
            IsTreeDisclosure,
            Parent is ComboBox comboBox && ReferenceEquals(comboBox.Arrow, this), EffectiveFontWeight,
            ListRowImage, ListRowDecoration, icon, captionAdvance, reserveIconSlot, context.ChoiceArtwork);
    }

    internal void Press()
    {
        VerifyOwnerThread();
        if (_isPressed) return;
        _isPressed = true;
        NotifyChanged(UiChangeKind.State);
    }

    internal void Release(bool activate, Func<bool>? activationCurrent = null)
    {
        VerifyOwnerThread();
        if (_isPressed)
        {
            _isPressed = false;
            NotifyChanged(UiChangeKind.State);
        }
        if (activate && (activationCurrent?.Invoke() ?? true)) DispatchClick();
    }

    internal void DispatchClick()
    {
        long dispatchId = ClickDispatching?.Invoke(this) ?? 0;
        bool completed = false;
        try
        {
            _click?.Invoke(this, EventArgs.Empty);
            completed = true;
        }
        finally { ClickDispatched?.Invoke(this, dispatchId, completed); }
    }

    internal void Cancel() => Release(activate: false);

    internal override void OnDetaching()
    {
        SetMenuBarHeaderStyleState(role: false, open: false);
        Cancel();
        base.OnDetaching();
    }

    protected override void DisposeCore()
    {
        _click = null;
        ClickDispatching = null;
        ClickDispatched = null;
        _isPressed = false;
        _semanticNameOverride = null;
        _icon = null;
        _reserveIconSlot = false;
        ListRowImage = null;
        ListRowDecoration = null;
    }

    internal const double IconSlotWidth = 20;
    internal const double IconSlotHeight = 16;

    internal static string FirstLine(string caption)
    {
        int newline = caption.IndexOfAny(['\r', '\n']);
        return newline >= 0 ? caption[..newline] : caption;
    }

    private static (double Advance, double LineHeight) MeasureFirstLine(TextContentMeasurer? measure, string caption,
        string? fontFamily, double fontSize, FontWeight weight, string missingProviderMessage)
    {
        TextContentMeasurer provider = measure
            ?? throw new NotSupportedException(missingProviderMessage);
        TextContentMetrics metrics = provider(caption.Length == 0 ? "0" : caption, fontFamily,
            fontSize, wrap: false, weight);
        return (caption.Length == 0 ? 0 : metrics.MaxContentWidth, metrics.LineHeight);
    }
}
