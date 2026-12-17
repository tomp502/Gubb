using System.Collections.ObjectModel;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>A fixed row of text panels.</summary>
/// <remarks>The labels and text runs are owned implementation details; do not mutate them through the inherited child tree.
/// Hosted edge borders can be styled with <c>.gubb-status-bar-border-top</c>,
/// <c>.gubb-status-bar-border-right</c>, <c>.gubb-status-bar-border-bottom</c>, and
/// <c>.gubb-status-bar-border-left</c>.</remarks>
public class StatusBar : UiElement
{
    internal override string TestingControlKind => "StatusBar";
    internal override bool AddFrameworkStyleContribution(UiElement element, StyleResolver.FrameworkStyleContribution contribution)
    {
        if (ReferenceEquals(element, this))
        {
            contribution.Discover(LayoutProperties.Display);
            contribution.Discover(LayoutProperties.Direction);
            contribution.Discover(LayoutProperties.AlignItems);
            contribution.Discover(LayoutProperties.FlexShrink);
            contribution.Discover(LayoutProperties.BoxSizing);
            contribution.Discover(LayoutProperties.Height);
            contribution.Discover(LayoutProperties.MinHeight);
            contribution.Discover(LayoutProperties.PaddingLeft);
            contribution.Discover(LayoutProperties.PaddingRight);
            contribution.Discover(LayoutProperties.PaddingTop);
            contribution.Discover(LayoutProperties.PaddingBottom);
            contribution.Discover(LayoutProperties.Gap);
            contribution.Discover(LayoutProperties.BorderTopWidth);
            contribution.Discover(LayoutProperties.BorderTopStyle);
            contribution.Discover(LayoutProperties.BorderRightWidth);
            contribution.Discover(LayoutProperties.BorderRightStyle);
            contribution.Discover(LayoutProperties.BorderBottomWidth);
            contribution.Discover(LayoutProperties.BorderBottomStyle);
            contribution.Discover(LayoutProperties.BorderLeftWidth);
            contribution.Discover(LayoutProperties.BorderLeftStyle);
            contribution.Discover(LayoutProperties.BorderTopColor);
            contribution.Discover(LayoutProperties.BorderBottomColor);
            contribution.Discover(LayoutProperties.BorderLeftColor);
            contribution.Discover(LayoutProperties.BorderRightColor);
            contribution.Add(FrameworkStyleDefaults.StatusBarDisplay);
            contribution.Add(FrameworkStyleDefaults.StatusBarDirection);
            contribution.Add(FrameworkStyleDefaults.StatusBarAlignItems);
            contribution.Add(FrameworkStyleDefaults.StatusBarFlexShrink);
            contribution.Add(FrameworkStyleDefaults.StatusBarBoxSizing);
            contribution.Add(FrameworkStyleDefaults.StatusBarHeight);
            contribution.Add(FrameworkStyleDefaults.StatusBarMinHeight);
            contribution.Add(FrameworkStyleDefaults.StatusBarPaddingLeft);
            contribution.Add(FrameworkStyleDefaults.StatusBarPaddingRight);
            contribution.Add(FrameworkStyleDefaults.StatusBarPaddingTop);
            contribution.Add(FrameworkStyleDefaults.StatusBarPaddingBottom);
            contribution.AddProperty(FrameworkStyleDefaults.StatusBarGap);
            if (HasClass(TopBorderClass))
            {
                contribution.Add(FrameworkStyleDefaults.StatusBarBorderTopWidth);
                contribution.Add(FrameworkStyleDefaults.StatusBarBorderTopStyle);
            }
            else if (_hostClassRestore is null)
            {
                contribution.Add(FrameworkStyleDefaults.StatusBarTopBorderWidth);
                contribution.Add(FrameworkStyleDefaults.StatusBarTopBorderStyle);
            }
            if (HasClass(RightBorderClass))
            {
                contribution.Add(FrameworkStyleDefaults.StatusBarBorderRightWidth);
                contribution.Add(FrameworkStyleDefaults.StatusBarBorderRightStyle);
            }
            if (HasClass(BottomBorderClass))
            {
                contribution.Add(FrameworkStyleDefaults.StatusBarBorderBottomWidth);
                contribution.Add(FrameworkStyleDefaults.StatusBarBorderBottomStyle);
            }
            if (HasClass(LeftBorderClass))
            {
                contribution.Add(FrameworkStyleDefaults.StatusBarBorderLeftWidth);
                contribution.Add(FrameworkStyleDefaults.StatusBarBorderLeftStyle);
            }
            contribution.Add(FrameworkStyleDefaults.StatusBarTopEdgeColor);
            contribution.Add(FrameworkStyleDefaults.StatusBarBottomEdgeColor);
            contribution.Add(FrameworkStyleDefaults.StatusBarLeftSeparatorColor);
            contribution.Add(FrameworkStyleDefaults.StatusBarRightSeparatorColor);
        }
        else if (element is Label label && _rows.Any(row => ReferenceEquals(row.Label, label)))
        {
            contribution.Discover(LayoutProperties.Display);
            contribution.Discover(LayoutProperties.BoxSizing);
            contribution.Discover(LayoutProperties.Height);
            contribution.Discover(LayoutProperties.MinHeight);
            contribution.Discover(StyleProperties.FontSize);
            contribution.Add(FrameworkStyleDefaults.StatusBarPanelDisplay);
            contribution.Add(FrameworkStyleDefaults.StatusBarPanelBoxSizing);
            contribution.Add(FrameworkStyleDefaults.StatusBarPanelHeight);
            contribution.Add(FrameworkStyleDefaults.StatusBarPanelMinHeight);
            contribution.Add(FrameworkStyleDefaults.StatusBarPanelFontSize);
        }
        return false;
    }

    internal const string PanelClassName = "gubb-status-bar-panel";
    private const string TopBorderClass = "gubb-status-bar-border-top";
    private const string RightBorderClass = "gubb-status-bar-border-right";
    private const string BottomBorderClass = "gubb-status-bar-border-bottom";
    private const string LeftBorderClass = "gubb-status-bar-border-left";
    internal static StatusBarLayoutMetrics LayoutMetrics => FrameworkStyleDefaults.StatusBarMetrics;
    private readonly List<StatusBarRow> _rows = [];
    private readonly Dictionary<StatusBarPanel, StatusBarRow> _rowsByPanel = new(ReferenceEqualityComparer.Instance);
    private ReadOnlyCollection<StatusBarPanel> _panels = Array.AsReadOnly(Array.Empty<StatusBarPanel>());
    private bool _partsReleased;
    private List<Action>? _hostStyleRestore;
    private string[]? _hostClassRestore;

    /// <summary>Creates a status bar from one or more text panels.</summary>
    /// <param name="panels">Panels in display order. Only the final panel may omit its fixed width.</param>
    /// <exception cref="ArgumentNullException"><paramref name="panels"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">There are no panels, a panel is null or repeated, or a non-final panel has no fixed width.</exception>
    /// <exception cref="InvalidOperationException">A panel already belongs to another status bar or is claimed while the sequence is being enumerated.</exception>
    /// <remarks>Panels are owned by this bar until it is disposed; their text and width are exposed through <see cref="Panels"/>.</remarks>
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
            AddChild(row.Label);
        }
        foreach (StatusBarPanel panel in snapshot) panel.Claim(this);
        RegisterBeforeDisposeCallback(ReleasePanels);
    }

    /// <summary>Initialises a derived status bar from panel data in a compiled control construction.</summary>
    /// <param name="construction">The construction supplied by the compiled-control factory.</param>
    protected StatusBar(Gubb.Compilation.CompiledControlConstruction construction)
        : this(construction.GetData<StatusBarCompiledModel>().Panels.Select(panel => new StatusBarPanel(panel.Text, panel.Width))) { }

    /// <summary>Gets the panels in display order as a read-only snapshot.</summary>
    /// <remarks>The panels remain owned by this bar while it is alive.</remarks>
    public IReadOnlyList<StatusBarPanel> Panels
    {
        get { VerifyPublicAccess(); return _panels; }
    }

    internal bool HasOwnedFactoryStructure()
    {
        if (IsDisposed || _partsReleased || _rows.Count == 0 || _rows.Count != _panels.Count ||
            InternalChildren.Count != _rows.Count) return false;
        for (int index = 0; index < _rows.Count; index++)
        {
            StatusBarRow row = _rows[index];
            if (!ReferenceEquals(_panels[index], row.Panel) || !ReferenceEquals(row.Panel.Owner, this) ||
                !_rowsByPanel.TryGetValue(row.Panel, out StatusBarRow? mapped) || !ReferenceEquals(mapped, row) ||
                !ReferenceEquals(InternalChildren[index], row.Label) || !ReferenceEquals(row.Label.Parent, this) ||
                row.Label.ChildStructureRevision != 1 || row.Label.InternalChildren.Count != 1 ||
                !ReferenceEquals(row.Label.InternalChildren[0], row.Caption) || !ReferenceEquals(row.Caption.Parent, row.Label))
                return false;
        }
        return true;
    }

    internal void SetHostingLayout(bool vertical, bool borderTop, bool borderBottom,
        bool borderLeft, bool borderRight)
    {
        VerifyPublicAccess();
        RestoreHostStyle();
        var restore = new List<Action>();
        Save(LocalStyle, LayoutProperties.Direction, restore);
        Save(LocalStyle, LayoutProperties.Width, restore);
        Save(LocalStyle, LayoutProperties.MinWidth, restore);
        Save(LocalStyle, LayoutProperties.Height, restore);
        Save(LocalStyle, LayoutProperties.MinHeight, restore);
        foreach (StatusBarRow row in _rows)
        {
            Save(row.Label.LocalStyle, LayoutProperties.FlexBasis, restore);
            Save(row.Label.LocalStyle, LayoutProperties.FlexGrow, restore);
            Save(row.Label.LocalStyle, LayoutProperties.FlexShrink, restore);
        }
        _hostStyleRestore = restore;
        _hostClassRestore = Classes.ToArray();
        SetClasses(_hostClassRestore.Concat(
            (borderTop ? new[] { TopBorderClass } : Array.Empty<string>())
            .Concat(borderRight ? new[] { RightBorderClass } : Array.Empty<string>())
            .Concat(borderBottom ? new[] { BottomBorderClass } : Array.Empty<string>())
            .Concat(borderLeft ? new[] { LeftBorderClass } : Array.Empty<string>())));
        LocalStyle.Set(LayoutProperties.Direction, vertical ? FlexDirection.Column : FlexDirection.Row);
        LocalStyle.Set(LayoutProperties.Width, vertical ? LayoutLength.Percentage(100) : LayoutLength.Auto);
        LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
        LocalStyle.Set(LayoutProperties.Height, vertical ? LayoutLength.Auto : LayoutLength.Percentage(100));
        LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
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
        if (_hostClassRestore is { } classes)
        {
            _hostClassRestore = null;
            SetClasses(classes);
        }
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
        label.AddChild(caption);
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

    internal override void ReleaseOwnedResources()
    {
        ReleasePanels();
        base.ReleaseOwnedResources();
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

/// <summary>Single-line text and optional fixed width for one <see cref="StatusBar"/> panel.</summary>
/// <remarks>A panel can belong to only one bar at a time. The bar releases its panels when disposed.</remarks>
public sealed class StatusBarPanel
{
    private string _text;
    private readonly double? _width;
    private StatusBar? _owner;

    /// <summary>Creates a panel with the supplied text and optional fixed width.</summary>
    /// <param name="text">The single-line text displayed in the panel.</param>
    /// <param name="width">An optional finite, positive width in logical pixels. Omit it only for the final panel in a bar.</param>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="text"/> is not single-line well-formed UTF-16.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="width"/> is supplied but is not finite and positive.</exception>
    public StatusBarPanel(string text, double? width = null)
    {
        ValidateText(text, nameof(text));
        if (width is double fixedWidth && (!double.IsFinite(fixedWidth) || fixedWidth <= 0))
            throw new ArgumentOutOfRangeException(nameof(width), "Width must be finite and positive.");
        _text = text;
        _width = width;
    }

    /// <summary>Gets or sets the panel's single-line text.</summary>
    /// <remarks>When the panel belongs to a bar, changing the text updates its displayed label.</remarks>
    /// <exception cref="ArgumentNullException">The assigned text is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The text is not single-line well-formed UTF-16.</exception>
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

    /// <summary>Gets the optional fixed width in logical pixels.</summary>
    /// <remarks>The width cannot be changed after construction. A panel without a width must be the final panel in its bar.</remarks>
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
