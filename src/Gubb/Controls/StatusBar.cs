using System.Collections.ObjectModel;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>A fixed row of text panels.</summary>
/// <remarks>The labels and text runs are owned implementation details; do not mutate them through the inherited child tree.</remarks>
public sealed class StatusBar : UiElement
{
    internal const string PanelClassName = "gubb-status-bar-panel";
    internal static StatusBarLayoutMetrics LayoutMetrics => FrameworkStyleDefaults.StatusBarMetrics;
    private readonly List<StatusBarRow> _rows = [];
    private readonly Dictionary<StatusBarPanel, StatusBarRow> _rowsByPanel = new(ReferenceEqualityComparer.Instance);
    private ReadOnlyCollection<StatusBarPanel> _panels = Array.AsReadOnly(Array.Empty<StatusBarPanel>());
    private bool _partsReleased;
    private List<Action>? _hostStyleRestore;

    public StatusBar(IEnumerable<StatusBarPanel> panels)
    {
        ArgumentNullException.ThrowIfNull(panels);
        StatusBarPanel[] snapshot = ValidatePanels(panels);
        _panels = Array.AsReadOnly(snapshot);

        Tag = "footer";

        for (int index = 0; index < snapshot.Length; index++)
        {
            StatusBarPanel panel = snapshot[index];
            StatusBarRow row = CreateRow(panel, index == snapshot.Length - 1);
            _rows.Add(row);
            _rowsByPanel.Add(panel, row);
            Add(row.Label);
        }
        foreach (StatusBarPanel panel in snapshot) panel.Claim(this);
        RegisterBeforeDispose(ReleasePanels);
    }

    public IReadOnlyList<StatusBarPanel> Panels
    {
        get { VerifyPublicAccess(); return _panels; }
    }

    internal void SetHostingLayout(bool vertical, bool borderTop, bool borderBottom,
        bool borderLeft, bool borderRight)
        => SetHostingLayout(vertical, borderTop, borderBottom, borderLeft, borderRight, LayoutMetrics);

    internal void SetHostingLayout(bool vertical, bool borderTop, bool borderBottom,
        bool borderLeft, bool borderRight, StatusBarLayoutMetrics metrics)
    {
        VerifyPublicAccess();
        RestoreHostStyle();
        var restore = new List<Action>();
        Save(LocalStyle, LayoutProperties.Direction, restore);
        Save(LocalStyle, LayoutProperties.Width, restore);
        Save(LocalStyle, LayoutProperties.MinWidth, restore);
        Save(LocalStyle, LayoutProperties.Height, restore);
        Save(LocalStyle, LayoutProperties.MinHeight, restore);
        Save(LocalStyle, LayoutProperties.BorderTopWidth, restore);
        Save(LocalStyle, LayoutProperties.BorderBottomWidth, restore);
        Save(LocalStyle, LayoutProperties.BorderLeftWidth, restore);
        Save(LocalStyle, LayoutProperties.BorderRightWidth, restore);
        Save(LocalStyle, LayoutProperties.BorderTopStyle, restore);
        Save(LocalStyle, LayoutProperties.BorderBottomStyle, restore);
        Save(LocalStyle, LayoutProperties.BorderLeftStyle, restore);
        Save(LocalStyle, LayoutProperties.BorderRightStyle, restore);
        foreach (StatusBarRow row in _rows)
        {
            Save(row.Label.LocalStyle, LayoutProperties.FlexBasis, restore);
            Save(row.Label.LocalStyle, LayoutProperties.FlexGrow, restore);
            Save(row.Label.LocalStyle, LayoutProperties.FlexShrink, restore);
        }
        _hostStyleRestore = restore;
        LocalStyle.Set(LayoutProperties.Direction, vertical ? FlexDirection.Column : FlexDirection.Row);
        LocalStyle.Set(LayoutProperties.Width, vertical ? LayoutLength.Percentage(100) : LayoutLength.Auto);
        LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
        LocalStyle.Set(LayoutProperties.Height, vertical ? LayoutLength.Auto : LayoutLength.Percentage(100));
        LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        LocalStyle.Set(LayoutProperties.BorderTopWidth, LayoutLength.Pixels(borderTop ? metrics.BorderWidth : 0));
        LocalStyle.Set(LayoutProperties.BorderBottomWidth, LayoutLength.Pixels(borderBottom ? metrics.BorderWidth : 0));
        LocalStyle.Set(LayoutProperties.BorderLeftWidth, LayoutLength.Pixels(borderLeft ? metrics.BorderWidth : 0));
        LocalStyle.Set(LayoutProperties.BorderRightWidth, LayoutLength.Pixels(borderRight ? metrics.BorderWidth : 0));
        LocalStyle.Set(LayoutProperties.BorderTopStyle, borderTop ? LayoutBorderStyle.Solid : LayoutBorderStyle.None);
        LocalStyle.Set(LayoutProperties.BorderBottomStyle, borderBottom ? LayoutBorderStyle.Solid : LayoutBorderStyle.None);
        LocalStyle.Set(LayoutProperties.BorderLeftStyle, borderLeft ? LayoutBorderStyle.Solid : LayoutBorderStyle.None);
        LocalStyle.Set(LayoutProperties.BorderRightStyle, borderRight ? LayoutBorderStyle.Solid : LayoutBorderStyle.None);
        if (vertical)
            foreach (StatusBarRow row in _rows)
            {
                row.Label.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Auto);
                row.Label.LocalStyle.Set(LayoutProperties.FlexGrow, 0d);
                row.Label.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
            }

        static void Save<T>(LocalStyle style, StyleProperty<T> property, List<Action> restore)
        {
            bool hadValue = style.TryGet(property, out T oldValue);
            restore.Add(() => { if (hadValue) style.Set(property, oldValue); else style.Clear(property); });
        }
    }

    internal void RestoreHostStyle()
    {
        if (_hostStyleRestore is not { } restore) return;
        _hostStyleRestore = null;
        for (int index = restore.Count - 1; index >= 0; index--) restore[index]();
    }

    internal void VerifyPanelAccess(StatusBarPanel panel)
    {
        VerifyPublicAccess();
        if (!ReferenceEquals(panel.Owner, this) || !_rowsByPanel.ContainsKey(panel))
            throw new InvalidOperationException("The status panel is not owned by this bar.");
    }

    internal void SetPanelText(StatusBarPanel panel, string text)
    {
        VerifyPublicAccess();
        if (!ReferenceEquals(panel.Owner, this) || !_rowsByPanel.TryGetValue(panel, out StatusBarRow? row))
            throw new InvalidOperationException("The status panel is not owned by this bar.");
        if (string.Equals(panel.TextCore, text, StringComparison.Ordinal)) return;
        panel.SetTextCore(text);
        row.Caption.Text = text;
    }

    private StatusBarRow CreateRow(StatusBarPanel panel, bool isFinal)
    {
        var label = new Label { Target = null, IsTabStop = false };
        label.AddClass(PanelClassName);
        if (panel.WidthCore is double width)
        {
            LayoutLength size = LayoutLength.Pixels(width);
            label.LocalStyle.Set(LayoutProperties.Width, size);
            label.LocalStyle.Set(LayoutProperties.MinWidth, size);
            label.LocalStyle.Set(LayoutProperties.FlexBasis, size);
            label.LocalStyle.Set(LayoutProperties.FlexGrow, 0d);
            label.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        }
        else if (isFinal)
        {
            label.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(0));
            label.LocalStyle.Set(LayoutProperties.FlexGrow, 1d);
            label.LocalStyle.Set(LayoutProperties.FlexShrink, 1d);
            label.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
        }

        var caption = new UiText(panel.TextCore);
        label.Add(caption);
        return new StatusBarRow(panel, label, caption);
    }

    private static StatusBarPanel[] ValidatePanels(IEnumerable<StatusBarPanel> panels)
    {
        var result = new List<StatusBarPanel>();
        var seen = new HashSet<StatusBarPanel>(ReferenceEqualityComparer.Instance);
        foreach (StatusBarPanel? panel in panels)
        {
            if (panel is null) throw new ArgumentException("Panels cannot contain null.", nameof(panels));
            if (!seen.Add(panel)) throw new ArgumentException("The same panel cannot appear more than once.", nameof(panels));
            if (panel.Owner is not null) throw new InvalidOperationException("A status panel can belong to only one bar.");
            result.Add(panel);
        }
        if (result.Count == 0) throw new ArgumentException("A StatusBar requires at least one panel.", nameof(panels));
        for (int index = 0; index < result.Count - 1; index++)
            if (result[index].WidthCore is null)
                throw new ArgumentException("Only the final panel may omit its width.", nameof(panels));

        StatusBarPanel[] snapshot = result.ToArray();
        foreach (StatusBarPanel panel in snapshot)
            if (panel.Owner is not null) throw new InvalidOperationException("A panel was claimed while the panels were being enumerated.");
        return snapshot;
    }

    private void VerifyPublicAccess()
    {
        VerifyOwnerThread();
        if (IsDisposed || _partsReleased) throw new ObjectDisposedException(nameof(StatusBar));
    }

    private void ReleasePanels()
    {
        if (_partsReleased) return;
        _partsReleased = true;
        foreach (StatusBarRow row in _rows) row.Panel.Release(this);
        _rowsByPanel.Clear();
        _rows.Clear();
    }

    protected override void DisposeCore()
    {
        ReleasePanels();
        base.DisposeCore();
    }

    private sealed record StatusBarRow(StatusBarPanel Panel, Label Label, UiText Caption);
}

internal readonly record struct StatusBarLayoutMetrics(double BandExtent, double PaddingLeft, double PaddingRight,
    double PaddingTop, double PaddingBottom, double Gap, double BorderWidth, double PanelHeight, double PanelMinHeight)
{
    internal static StatusBarLayoutMetrics Create(LayoutDisplay display, FlexDirection direction, FlexAlignItems alignItems,
        double flexShrink, LayoutBoxSizing boxSizing, LayoutLength bandHeight, LayoutLength bandMinHeight,
        double paddingLeft, double paddingRight, double paddingTop, double paddingBottom, double gap,
        LayoutLength borderWidth, LayoutBorderStyle borderStyle, LayoutDisplay panelDisplay,
        LayoutBoxSizing panelBoxSizing, LayoutLength panelHeight, LayoutLength panelMinHeight)
    {
        double bandExtent = Pixels(bandHeight, "height", allowZero: false);
        double bandMinimum = Pixels(bandMinHeight, "minimum height", allowZero: false);
        double border = Pixels(borderWidth, "top border width", allowZero: true);
        double panel = Pixels(panelHeight, "panel height", allowZero: false);
        double panelMinimum = Pixels(panelMinHeight, "panel minimum height", allowZero: false);
        if (display != LayoutDisplay.Flex || direction != FlexDirection.Row || alignItems != FlexAlignItems.Center ||
            flexShrink != 0 || boxSizing != LayoutBoxSizing.BorderBox || bandMinimum != bandExtent ||
            borderStyle != LayoutBorderStyle.Solid || panelDisplay != LayoutDisplay.Block || panelBoxSizing != LayoutBoxSizing.BorderBox ||
            panelMinimum > panel || panel + paddingTop + paddingBottom + border != bandExtent ||
            !double.IsFinite(paddingLeft) || paddingLeft < 0 || !double.IsFinite(paddingRight) || paddingRight < 0 ||
            !double.IsFinite(paddingTop) || paddingTop < 0 || !double.IsFinite(paddingBottom) || paddingBottom < 0 ||
            !double.IsFinite(gap) || gap < 0)
            throw new InvalidDataException("The compiled StatusBar layout defaults are inconsistent.");
        return new StatusBarLayoutMetrics(bandExtent, paddingLeft, paddingRight, paddingTop, paddingBottom,
            gap, border, panel, panelMinimum);
    }

    private static double Pixels(LayoutLength value, string name, bool allowZero)
    {
        if (value.Kind != LayoutLengthKind.Pixels || (allowZero ? value.Value < 0 : value.Value <= 0))
            throw new InvalidDataException($"The compiled StatusBar {name} must be a finite {(allowZero ? "non-negative" : "positive")} pixel value.");
        return value.Value;
    }
}

/// <summary>A text panel owned by at most one <see cref="StatusBar"/>.</summary>
public sealed class StatusBarPanel
{
    private string _text;
    private readonly double? _width;
    private StatusBar? _owner;

    public StatusBarPanel(string text, double? width = null)
    {
        ValidateText(text, nameof(text));
        if (width is double fixedWidth && (!double.IsFinite(fixedWidth) || fixedWidth <= 0))
            throw new ArgumentOutOfRangeException(nameof(width), "Width must be finite and positive.");
        _text = text;
        _width = width;
    }

    public string Text
    {
        get { VerifyAccess(); return _text; }
        set
        {
            ValidateText(value, nameof(value));
            if (_owner is { } owner) owner.SetPanelText(this, value);
            else _text = value;
        }
    }

    public double? Width { get { VerifyAccess(); return _width; } }

    internal string TextCore => _text;
    internal double? WidthCore => _width;
    internal StatusBar? Owner => _owner;

    internal void Claim(StatusBar owner)
    {
        if (_owner is not null) throw new InvalidOperationException("A status panel can belong to only one bar.");
        _owner = owner;
    }

    internal void SetTextCore(string text) => _text = text;
    internal void Release(StatusBar owner)
    {
        if (ReferenceEquals(_owner, owner)) _owner = null;
    }

    internal static void ValidateText(string text, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(text, parameterName);
        for (int index = 0; index < text.Length; index++)
        {
            char character = text[index];
            if (char.IsHighSurrogate(character))
            {
                if (index + 1 >= text.Length || !char.IsLowSurrogate(text[++index]))
                    throw new ArgumentException("Text must contain well-formed UTF-16.", parameterName);
            }
            else if (char.IsLowSurrogate(character) || char.IsControl(character) || character is '\u2028' or '\u2029')
                throw new ArgumentException("Text must be single-line and contain well-formed UTF-16.", parameterName);
        }
    }

    private void VerifyAccess()
    {
        if (_owner is { } owner) owner.VerifyPanelAccess(this);
    }
}
