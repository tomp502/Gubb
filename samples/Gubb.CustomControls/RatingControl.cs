using System.Globalization;
using Gubb.Assets;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;

namespace Gubb.CustomControls;

/// <summary>A small drawn rating control with the ordinary Gubb activation and binding routes.</summary>
[GubbComponent("example.rating")]
[GubbMarkupName("html", "example-rating")]
public sealed class RatingControl : CustomControl
{
    private const double DefaultStarSize = 24;
    private const double DefaultStarGap = 4;
    private const int DefaultMaximum = 5;
    private const int MaximumLimit = 10;
    private readonly record struct RatingPreview(int Score, RatingRow Row);
    private readonly record struct RatingRow(double X, double Y, double StarSize, double Gap, double Width, double Height)
    {
        internal double Step => StarSize + Gap;
    }

    /// <summary>Gets the typed CSS property for the filled star colour.</summary>
    public static readonly StyleProperty<RgbColor> FilledColour = new(
        "--rating-filled", new RgbColor(183, 121, 31), inherited: false, StyleEffect.Paint);
    /// <summary>Gets the typed CSS property for the empty star colour.</summary>
    public static readonly StyleProperty<RgbColor> EmptyColour = new(
        "--rating-empty", new RgbColor(152, 162, 179), inherited: false, StyleEffect.Paint);
    /// <summary>Gets the typed CSS property for the preferred star size.</summary>
    public static readonly StyleProperty<double> StarSize = new(
        "--rating-star-size", DefaultStarSize, inherited: false, StyleEffect.Layout,
        static value => double.IsFinite(value) && value > 0);

    private static readonly IconImage FilledStar = LoadStar("rating-star.svg");
    private static readonly IconImage EmptyStar = LoadStar("rating-star-outline.svg");
    private static readonly IReadOnlyList<StyleSheet> StyleSheets = ComponentLibraryStyleSheets.Load(nameof(RatingControl));

    private int _maximum = DefaultMaximum;
    private int _score;
    private RatingPreview? _preview;

    public RatingControl()
    {
        Tag = "div";
        AddClass("rating-control");
        UseCssVariable(FilledColour);
        UseCssVariable(EmptyColour);
        UseCssVariable(StarSize);
    }

    private RatingControl(IReadOnlyDictionary<string, string> parameters) : this()
    {
        if (parameters.Count != 2 ||
            !TryReadInteger(parameters, "maximum", out int maximum) ||
            !TryReadInteger(parameters, "score", out int score))
            throw new InvalidDataException("A Rating component requires valid integer maximum and score parameters.");

        Maximum = maximum;
        Score = score;
    }

    /// <summary>Describes the committed score for generated bindings and control inspection.</summary>
    public static UiBindingProperty<RatingControl, int> ScoreProperty { get; } = new(
        nameof(Score),
        static control => control.Score,
        static (control, score) => control.Score = score,
        static (control, changed) => control.SubscribeScore(changed));

    /// <summary>Raised once after the committed score changes.</summary>
    public event EventHandler? ScoreChanged;

    /// <summary>Gets the number of selectable score cells.</summary>
    public int Maximum
    {
        get
        {
            VerifyOwnerThreadAccess();
            return _maximum;
        }
        set
        {
            VerifyOwnerThreadAccess();
            if (value < 1 || value > MaximumLimit)
                throw new ArgumentOutOfRangeException(nameof(value), value, $"Expected a maximum from 1 to {MaximumLimit}.");
            if (_maximum == value) return;

            int nextScore = Math.Min(_score, value);
            bool scoreChanged = nextScore != _score;
            _maximum = value;
            _score = nextScore;
            _preview = null;
            InvalidateMeasure();

            if (scoreChanged)
                ScoreChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Gets or sets the committed score from zero through <see cref="Maximum"/>.</summary>
    [GubbBindable(nameof(ScoreProperty))]
    public int Score
    {
        get
        {
            VerifyOwnerThreadAccess();
            return _score;
        }
        set
        {
            VerifyOwnerThreadAccess();
            if (value < 0 || value > _maximum)
                throw new ArgumentOutOfRangeException(nameof(value), value, $"Expected a score from 0 to {_maximum}.");
            if (_score == value) return;

            _score = value;
            InvalidatePaint();
            ScoreChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Gets the compiled default stylesheet for this component.</summary>
    public static IReadOnlyList<StyleSheet> DefaultStyleSheets => StyleSheets;

    /// <summary>Registers this control for compiled HTML forms.</summary>
    public static CompiledComponentRegistration ComponentRegistration { get; } = new(
        "example.rating",
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["maximum"] = "5",
            ["score"] = "0"
        },
        static parameters => new RatingControl(parameters), DefaultStyleSheets);

    protected override CustomContentMeasurement MeasureIntrinsicContent(CustomControlMeasureInput input)
    {
        (double size, double gap, double preferredWidth) = GetPreferredGeometry();
        return new(size * _maximum, preferredWidth, size);
    }

    protected override void BuildContentDrawing(CustomControlPaintInput input, CustomDrawingBuilder drawing)
    {
        RatingRow row = GetFittedRow(input.ContentBounds.Width, input.ContentBounds.Height);
        if (_preview is { } preview && preview.Row != row) _preview = null;

        if (row.StarSize > 0)
        {
            int shownScore = input.IsEnabled && input.IsHovered ? _preview?.Score ?? _score : _score;
            RgbColor filledColour = TryGetEffectiveStyle(FilledColour, out EffectiveStyle<RgbColor> effectiveFilled)
                ? effectiveFilled.Value : FilledColour.InitialValue;
            RgbColor emptyColour = TryGetEffectiveStyle(EmptyColour, out EffectiveStyle<RgbColor> effectiveEmpty)
                ? effectiveEmpty.Value : EmptyColour.InitialValue;
            for (int index = 0; index < _maximum; index++)
            {
                LogicalBounds artwork = new(row.X + index * row.Step, row.Y, row.StarSize, row.StarSize);
                drawing.DrawImage(index < shownScore ? FilledStar : EmptyStar, artwork,
                    tintWithCurrentColor: false, foreground: index < shownScore ? filledColour : emptyColour);
            }
        }
    }

    protected override void DescribeInspection(ControlInspection inspection)
    {
        base.DescribeInspection(inspection);
        inspection.Add(ScoreProperty);
        inspection.Add(nameof(Maximum), Maximum);

        if (inspection.ContentBounds is not { } content || content.Width <= 0 || content.Height <= 0)
            return;

        RatingRow row = GetFittedRow(content.Width, content.Height);
        for (int index = 0; index < _maximum; index++)
            inspection.AddRegion($"star-{index + 1}", GetCellBounds(index, row));
    }

    protected override void ObserveResolvedPointerPosition(CustomControlPointerPosition position)
    {
        RatingRow row = GetFittedRow(position.ContentWidth, position.ContentHeight);
        SetPreview(GetScoreAt(position, row), row);
    }

    protected override void OnHoverChanged(bool hovered)
    {
        base.OnHoverChanged(hovered);
        if (!hovered)
            // UiElement already invalidates the hover change; avoid a second paint notification here.
            _preview = null;
    }

    protected override void OnPointerActivated(CustomControlPointerPosition position)
    {
        int? score = GetScoreAt(position);
        if (score is null) return;

        SetPreview(null);
        Score = score.Value;
        if (!IsDisposed)
            base.OnPointerActivated(position);
    }

    protected override void OnActivated()
    {
        SetPreview(null);
        base.OnActivated();
    }

    protected override bool OnNavigationKey(ControlNavigationKeyInput input)
    {
        if (input.Shift || input.Control || input.Alt || input.Super)
            return false;

        int? nextScore = input.Key switch
        {
            ControlNavigationKey.Left => Math.Max(0, _score - 1),
            ControlNavigationKey.Right => Math.Min(_maximum, _score + 1),
            ControlNavigationKey.Home => 0,
            ControlNavigationKey.End => _maximum,
            _ => null
        };

        if (nextScore is null)
            return base.OnNavigationKey(input);

        SetPreview(null);
        Score = nextScore.Value;
        return true;
    }

    private void SetPreview(int? preview, RatingRow? geometry = null)
    {
        RatingPreview? next = preview is { } score && geometry is { } row
            ? new RatingPreview(score, row)
            : null;
        if (_preview == next) return;

        _preview = next;
        InvalidatePaint();
    }

    private int? GetScoreAt(CustomControlPointerPosition position)
    {
        RatingRow row = GetFittedRow(position.ContentWidth, position.ContentHeight);
        return GetScoreAt(position, row);
    }

    private int? GetScoreAt(CustomControlPointerPosition position, RatingRow row)
    {
        if (row.StarSize <= 0 || position.X < row.X || position.X >= row.X + row.Width ||
            position.Y < row.Y || position.Y >= row.Y + row.Height)
            return null;

        double indexPosition = (position.X - row.X + row.Gap / 2) / row.Step;
        return Math.Min(_maximum, 1 + (int)Math.Floor(indexPosition));
    }

    private RatingRow GetFittedRow(double availableWidth, double availableHeight)
    {
        (double preferredSize, double gap, double preferredWidth) = GetPreferredGeometry();

        if (!double.IsFinite(availableWidth) || availableWidth <= 0 ||
            !double.IsFinite(availableHeight) || availableHeight <= 0 ||
            !double.IsFinite(preferredSize) || preferredSize <= 0 ||
            !double.IsFinite(gap) || gap < 0)
            return default;

        double scale = Math.Min(1, Math.Min(availableWidth / preferredWidth, availableHeight / preferredSize));
        if (!double.IsFinite(scale) || scale <= 0)
            return default;

        double starSize = preferredSize * scale;
        double fittedGap = gap * scale;
        double rowWidth = starSize * _maximum + fittedGap * (_maximum - 1);
        double rowHeight = starSize;
        return new((availableWidth - rowWidth) / 2, (availableHeight - rowHeight) / 2,
            starSize, fittedGap, rowWidth, rowHeight);
    }

    private (double StarSize, double Gap, double PreferredWidth) GetPreferredGeometry()
    {
        double size = TryGetEffectiveStyle(StarSize, out EffectiveStyle<double> effectiveSize)
            ? effectiveSize.Value : StarSize.InitialValue;
        double gap = TryGetEffectiveStyle(LayoutProperties.ColumnGap, out EffectiveStyle<double> effectiveGap)
            ? effectiveGap.Value : DefaultStarGap;
        if (_maximum == 1) gap = 0;
        return (size, gap, size * _maximum + gap * (_maximum - 1));
    }

    private LogicalBounds GetCellBounds(int index, RatingRow row)
    {
        if (row.StarSize <= 0 || index < 0 || index >= _maximum)
            return default;

        double left = index == 0 ? row.X : row.X + index * row.Step - row.Gap / 2;
        double right = index == _maximum - 1
            ? row.X + row.Width
            : row.X + (index + 1) * row.Step - row.Gap / 2;
        return new(left, row.Y, right - left, row.Height);
    }

    private Action SubscribeScore(Action changed)
    {
        EventHandler listener = (_, _) => changed();
        ScoreChanged += listener;
        return () => ScoreChanged -= listener;
    }

    private static bool TryReadInteger(IReadOnlyDictionary<string, string> parameters, string name, out int value)
    {
        value = 0;
        return parameters.TryGetValue(name, out string? text) &&
            int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    private static IconImage LoadStar(string fileName)
    {
        string fullName = $"{typeof(RatingControl).Namespace}.{fileName}";
        using Stream stream = typeof(RatingControl).Assembly.GetManifestResourceStream(fullName)
            ?? throw new InvalidOperationException($"The packaged rating artwork was not embedded: {fullName}");
        return SvgImage.LoadSvg(stream);
    }

}
