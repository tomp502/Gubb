using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Playground;

internal sealed class WrappingLabelSample : IDisposable
{
    private readonly PreparedUi _prepared;
    private readonly UiInstance _instance;
    private readonly UiElement _sample;
    private readonly Label _status;
    private int _textIndex;
    private bool _largeFont;

    internal UiRoot Root { get; } = new();

    internal WrappingLabelSample()
    {
        var registry = CompiledUiRegistry.CreateDefault();
        string path = Path.Combine(AppContext.BaseDirectory, "wrap-form.gubb");
        using (var output = File.Create(path))
            CompiledUiCodec.Write(output, CreateDescription(), registry);
        long bytes = new FileInfo(path).Length;
        CompiledUiDescription loaded;
        using (var input = File.OpenRead(path))
            loaded = CompiledUiCodec.Read(input, registry);

        UiInstance? eventInstance = null;
        _prepared = CompiledUiLoader.Prepare(loaded, CreateHandlers(() => eventInstance), registry);
        _instance = _prepared.Instance;
        eventInstance = _instance;
        Root.SetStyleSheets([_prepared.StyleSheet]);
        Root.AddChild(_instance);
        _sample = _instance.Find<UiElement>("sample")!;
        _status = _instance.Find<Label>("status")!;
        Console.WriteLine($"Wrapping label: {path} ({bytes} bytes); prepared one instance from one file read.");
    }

    public void Dispose() => _prepared.Dispose();

    private IReadOnlyDictionary<string, EventHandler> CreateHandlers(Func<UiInstance?> getInstance)
    {
        EventHandler report = (_, _) =>
        {
            var instance = getInstance()!;
            var target = instance.Find<Label>("target")!;
            instance.Find<Label>("status")!.Text = $"Button clicked; label is {target.Text.Length} characters at {target.FontSize:0} px.";
        };
        EventHandler cycleText = (_, _) =>
        {
            var instance = getInstance()!;
            var target = instance.Find<Label>("target")!;
            string[] values =
            [
                "A short label fits on one line.",
                "This longer label wraps at ordinary word spaces as the window becomes narrower and grows to keep every line visible.",
                "",
                "AReallyLongUnbrokenWordStaysTogether"
            ];
            target.Text = values[++_textIndex % values.Length];
            instance.Find<Label>("status")!.Text = target.Text.Length == 0
                ? "Label is empty; click Cycle text to restore content."
                : $"Text changed to sample {_textIndex % values.Length + 1}; resize to change its line count.";
        };
        EventHandler toggleFont = (_, _) =>
        {
            var instance = getInstance()!;
            var sample = instance.Find<UiElement>("sample")!;
            _largeFont = !_largeFont;
            sample.LocalStyle.Set(StyleProperties.FontSize, _largeFont ? 30d : 18d);
            instance.Find<Label>("status")!.Text = $"Inherited label font size is now {(_largeFont ? 30 : 18)} px.";
        };
        return new Dictionary<string, EventHandler>(StringComparer.Ordinal)
        {
            ["report-click"] = report,
            ["cycle-text"] = cycleText,
            ["toggle-font"] = toggleFont
        };
    }

    private static CompiledUiDescription CreateDescription()
    {
        var nodes = new CompiledNodeDefinition[]
        {
            new("element", id: "sample", classes: ["sample"], content:
            [
                CompiledContent.Child(1), CompiledContent.Child(2), CompiledContent.Child(3),
                CompiledContent.Child(4), CompiledContent.Child(5)
            ]),
            new("label", id: "target", classes: ["target"],
                content: [CompiledContent.TextRun("A short label fits on one line.")]),
            new("button", id: "report", classes: ["button"], content: [CompiledContent.TextRun("Report button click")],
                events: [new("Click", "report-click")]),
            new("button", id: "cycle", classes: ["button"], content: [CompiledContent.TextRun("Cycle text: short / long / empty / long word")],
                events: [new("Click", "cycle-text")]),
            new("button", id: "font", classes: ["button"], content: [CompiledContent.TextRun("Toggle inherited font size")],
                events: [new("Click", "toggle-font")]),
            new("label", id: "status", classes: ["status"], content: [CompiledContent.TextRun("Resize the window, then try the buttons.")])
        };
        var universal = new[] { DisplayBlock(), BoxSizingContentBox(), Width(LayoutLength.Auto), Height(LayoutLength.Auto) };
        var rules = new CompiledStyleRule[]
        {
            Rule("*", universal),
            Rule(".sample", FontSize(18)),
            Rule(".target", new CompiledStyleValue("font-size", StyleKeyword.Inherit, default)),
            Rule(".button", Height(LayoutLength.Pixels(38)), FontSize(14)),
            Rule(".status", Height(LayoutLength.Pixels(28)), FontSize(12))
        };
        return new CompiledUiDescription(nodes, rules);
    }

    private static CompiledStyleRule Rule(string selector, params CompiledStyleValue[] declarations) =>
        new(Selector.Parse(selector), declarations, selector);
    private static CompiledStyleValue DisplayBlock() => new("display", StyleKeyword.Value, CompiledValue.From("block"));
    private static CompiledStyleValue BoxSizingContentBox() => new("box-sizing", StyleKeyword.Value, CompiledValue.From("content-box"));
    private static CompiledStyleValue Width(LayoutLength value) => new("width", StyleKeyword.Value, CompiledValue.From(value));
    private static CompiledStyleValue Height(LayoutLength value) => new("height", StyleKeyword.Value, CompiledValue.From(value));
    private static CompiledStyleValue FontSize(double value) => new("font-size", StyleKeyword.Value, CompiledValue.From(value));
}
