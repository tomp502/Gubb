using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Playground;

internal sealed class InlineParagraphSample : IDisposable
{
    private readonly PreparedUi _prepared;
    private readonly UiInstance _instance;
    private readonly UiElement _paragraph;
    private readonly UiElement _span;
    private readonly UiText _before;
    private readonly UiText _inside;
    private readonly UiText _after;
    private int _caseIndex;
    private bool _warm;

    internal UiRoot Root { get; } = new();

    internal InlineParagraphSample()
    {
        var registry = CompiledUiRegistry.CreateDefault();
        string path = Path.Combine(AppContext.BaseDirectory, "inline-paragraph-form.gubb");
        using (var output = File.Create(path)) CompiledUiCodec.Write(output, CreateDescription(), registry);
        long bytes = new FileInfo(path).Length;
        CompiledUiDescription loaded;
        using (var input = File.OpenRead(path)) loaded = CompiledUiCodec.Read(input, registry);

        UiInstance? eventInstance = null;
        _prepared = CompiledUiLoader.Prepare(loaded, CreateHandlers(() => eventInstance), registry);
        _instance = _prepared.Instance;
        eventInstance = _instance;
        Root.SetStyleSheets([_prepared.StyleSheet]);
        Root.AddChild(_instance);
        _paragraph = _instance.Find<UiElement>("paragraph")!;
        _span = _instance.Find<UiElement>("span")!;
        _before = (UiText)_paragraph.Children[0];
        _inside = (UiText)_span.Children[0];
        _after = (UiText)_paragraph.Children[2];
        Console.WriteLine($"Inline paragraph: {path} ({bytes} bytes); prepared one instance from one file read.");
    }

    public void Dispose() => _prepared.Dispose();

    private IReadOnlyDictionary<string, EventHandler> CreateHandlers(Func<UiInstance?> getInstance)
    {
        EventHandler cycle = (_, _) =>
        {
            var instance = getInstance()!;
            var cases = new (string Before, string Span, string After)[]
            {
                ("Text wraps across the paragraph while ", "one coloured span", " keeps its source identity."),
                ("Whitespace crosses nodes", " ", " and collapses once without a boundary space."),
                ("The word crosses the colour boundary: ", "supercalifragilistic", "expialidocious."),
                ("An empty span has no geometry: ", "", " its neighbours remain."),
                ("", "", ""),
                ("An unbroken long word clips at the paragraph edge: ", "Supercalifragilisticexpialidocious", "and remains one word.")
            };
            var item = cases[++_caseIndex % cases.Length];
            _before.Text = item.Before; _inside.Text = item.Span; _after.Text = item.After;
            Root.UpdateLayout();
            instance.Find<Label>("status")!.Text = DescribeLayout(instance);
        };
        EventHandler recolour = (_, _) =>
        {
            _warm = !_warm;
            _span.InlineStyle.Set(StyleProperties.Color, StyleValue<RgbaColor>.From(_warm
                ? new RgbaColor(255, 191, 64, 255) : new RgbaColor(100, 205, 255, 255)));
        };
        EventHandler reportClick = (_, _) =>
        {
            var instance = getInstance()!;
            instance.Find<Label>("status")!.Text = $"Following Button clicked. {DescribeLayout(instance)}";
            string spanBounds = Root.TryGetLayoutBounds(_span, out var spanBox)
                ? $"{spanBox.BorderBox.X:0.#},{spanBox.BorderBox.Y:0.#} {spanBox.BorderBox.Width:0.#}×{spanBox.BorderBox.Height:0.#}"
                : "no geometry";
            Console.WriteLine($"Inline paragraph fragments: {FormatFragments(_paragraph)}; span bounds: {spanBounds}; span fragments: {FormatFragments(_span)}");
        };
        return new Dictionary<string, EventHandler>(StringComparer.Ordinal)
        {
            ["cycle-content"] = cycle,
            ["toggle-colour"] = recolour,
            ["following-click"] = reportClick
        };
    }

    private string DescribeLayout(UiInstance instance)
    {
        Root.TryGetLayoutFragments(_paragraph, out var paragraphFragments);
        bool hasSpan = Root.TryGetLayoutFragments(_span, out var spanFragments);
        string spanInfo = hasSpan && Root.TryGetLayoutBounds(_span, out var box)
            ? $"span {spanFragments.Count} fragment(s), bounds {box.BorderBox.X:0.#},{box.BorderBox.Y:0.#} {box.BorderBox.Width:0.#}×{box.BorderBox.Height:0.#}"
            : "span has no geometry";
        return $"Paragraph {paragraphFragments.Count} line fragment(s); {spanInfo}. Click Toggle colour to recolour without reflow.";
    }

    private string FormatFragments(UiElement element)
    {
        if (!Root.TryGetLayoutFragments(element, out var fragments)) return "no geometry";
        return string.Join("; ", fragments.Select((item, index) => $"{index + 1}: {item.X:0.#},{item.Y:0.#} {item.Width:0.#}×{item.Height:0.#}"));
    }

    private static CompiledUiDescription CreateDescription()
    {
        var nodes = new CompiledNodeDefinition[]
        {
            new("element", id: "sample", classes: ["sample"], content:
            [CompiledContent.Child(1), CompiledContent.Child(2), CompiledContent.Child(5), CompiledContent.Child(6), CompiledContent.Child(3)]),
            new("element", id: "paragraph", classes: ["paragraph"], content:
            [CompiledContent.TextRun("Text wraps across the paragraph while "), CompiledContent.Child(4), CompiledContent.TextRun(" keeps its source identity.")]),
            new("button", id: "button", classes: ["button"], content: [CompiledContent.TextRun("Following Button")],
                events: [new("Click", "following-click")]),
            new("label", id: "status", classes: ["status"], content: [CompiledContent.TextRun("Resize, cycle content, and compare fragments with the span bounds.")]),
            new("element", id: "span", classes: ["span"], content: [CompiledContent.TextRun("one coloured span")]),
            new("button", id: "cycle", classes: ["button"], content: [CompiledContent.TextRun("Cycle paragraph cases")],
                events: [new("Click", "cycle-content")]),
            new("button", id: "colour", classes: ["button"], content: [CompiledContent.TextRun("Toggle colour")],
                events: [new("Click", "toggle-colour")])
        };
        var common = new[] { Block(), ContentBox(), Width(LayoutLength.Auto), Height(LayoutLength.Auto) };
        var rules = new CompiledStyleRule[]
        {
            Rule("*", common),
            Rule(".sample", FontSize(18)),
            Rule(".span", DisplayInline(), Color(new RgbaColor(100, 205, 255, 255))),
            Rule(".button", Height(LayoutLength.Pixels(38)), FontSize(14)),
            Rule(".status", Height(LayoutLength.Pixels(40)), FontSize(12))
        };
        return new CompiledUiDescription(nodes, rules);
    }

    private static CompiledStyleRule Rule(string selector, params CompiledStyleValue[] declarations) => new(Selector.Parse(selector), declarations, selector);
    private static CompiledStyleValue Block() => new("display", StyleKeyword.Value, CompiledValue.From("block"));
    private static CompiledStyleValue DisplayInline() => new("display", StyleKeyword.Value, CompiledValue.From("inline"));
    private static CompiledStyleValue ContentBox() => new("box-sizing", StyleKeyword.Value, CompiledValue.From("content-box"));
    private static CompiledStyleValue Width(LayoutLength value) => new("width", StyleKeyword.Value, CompiledValue.From(value));
    private static CompiledStyleValue Height(LayoutLength value) => new("height", StyleKeyword.Value, CompiledValue.From(value));
    private static CompiledStyleValue FontSize(double value) => new("font-size", StyleKeyword.Value, CompiledValue.From(value));
    private static CompiledStyleValue Color(RgbaColor value) => new("color", StyleKeyword.Value, CompiledValue.From(value));
}
