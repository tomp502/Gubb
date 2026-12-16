using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Playground;

internal sealed class BinaryFormSample : IDisposable
{
    private readonly PreparedUi _first;
    private readonly PreparedUi _second;
    private readonly UiRoot _root = new();
    private readonly Label _firstHeading = new() { Text = "Instance 1", FontSize = 15 };
    private readonly Label _secondHeading = new() { Text = "Instance 2", FontSize = 15 };

    internal UiRoot Root => _root;
    internal IReadOnlyList<ControlPlacement> InitialPlacements { get; }

    internal BinaryFormSample()
    {
        var registry = CompiledUiRegistry.CreateDefault();
        var description = CreateDescription();
        string path = Path.Combine(AppContext.BaseDirectory, "binary-form.gubb");
        using (var output = File.Create(path))
            CompiledUiCodec.Write(output, description, registry);
        long bytes = new FileInfo(path).Length;

        PreparedUi? first = null;
        PreparedUi? second = null;
        try
        {
            var firstDescription = ReadFile(path, registry);
            UiInstance? firstInstance = null;
            first = CompiledUiLoader.Prepare(firstDescription, CreateHandlers(() => firstInstance), registry);
            firstInstance = first.Instance;
            var secondDescription = ReadFile(path, registry);
            UiInstance? secondInstance = null;
            second = CompiledUiLoader.Prepare(secondDescription, CreateHandlers(() => secondInstance), registry);
            secondInstance = second.Instance;

            _first = first;
            _second = second;
            _root.SetStyleSheets([_first.StyleSheet]);
            _root.AddChild(_first.Instance);
            _root.AddChild(_second.Instance);
            _root.AddChild(_firstHeading);
            _root.AddChild(_secondHeading);
            InitialPlacements = Layout(new LogicalBounds(0, 0, 800, 500));
            Console.WriteLine($"Binary UI: {path} ({bytes} bytes); prepared 2 independent instances from two file reads.");
        }
        catch
        {
            second?.Dispose();
            first?.Dispose();
            throw;
        }
    }

    internal IReadOnlyList<ControlPlacement> Layout(LogicalBounds viewport)
    {
        double x = 24;
        double width = Math.Max(1, viewport.Width - 48);
        double groupHeight = Math.Max(110, (viewport.Height - 48) / 2);
        var placements = new List<ControlPlacement>(8);
        AddInstance(_first.Instance, _firstHeading, 12, groupHeight);
        AddInstance(_second.Instance, _secondHeading, 24 + groupHeight, groupHeight);
        return Array.AsReadOnly(placements.ToArray());

        void AddInstance(UiInstance instance, Label heading, double top, double height)
        {
            var echo = instance.Find<Label>("echo")!;
            var read = instance.Find<Button>("read")!;
            var field = instance.Find<TextBox>("field")!;
            double rowTop = top + Math.Max(28, (height - 80) / 2);
            double buttonWidth = Math.Min(132, Math.Max(1, width * 0.28));
            double fieldWidth = Math.Max(1, width - buttonWidth - 12);
            placements.Add(new(heading, new LogicalBounds(x, top, width, 22)));
            placements.Add(new(echo, new LogicalBounds(x, rowTop, width, 24)));
            placements.Add(new(field, new LogicalBounds(x, rowTop + 30, fieldWidth, 38)));
            placements.Add(new(read, new LogicalBounds(x + fieldWidth + 12, rowTop + 30, buttonWidth, 38)));
        }
    }

    public void Dispose()
    {
        _second.Dispose();
        _first.Dispose();
    }

    private static CompiledUiDescription ReadFile(string path, CompiledUiRegistry? registry = null)
    {
        using var input = File.OpenRead(path);
        return CompiledUiCodec.Read(input, registry);
    }

    private static CompiledUiDescription CreateDescription()
    {
        var nodes = new CompiledNodeDefinition[]
        {
            new("element", content: [CompiledContent.Child(1), CompiledContent.Child(2), CompiledContent.Child(3)]),
            new("label", id: "echo", content: [CompiledContent.TextRun("Click Read to show this instance's field value.")],
                inlineStyle: [FontSize(18)]),
            new("button", id: "read", content: [CompiledContent.TextRun("Read")],
                events: [new("Click", "read-field")],
                inlineStyle: [FontSize(15)]),
            new("textbox", id: "field", properties: [new("text", CompiledValue.From("Type here"))])
        };
        var rules = new CompiledStyleRule[]
        {
            Rule("#field", FontSize(16))
        };
        return new CompiledUiDescription(nodes, rules);
    }

    private static IReadOnlyDictionary<string, EventHandler> CreateHandlers(Func<UiInstance?> getInstance)
    {
        EventHandler read = (_, _) =>
        {
            var instance = getInstance()!;
            var value = instance.Find<TextBox>("field")!.Text;
            instance.Find<Label>("echo")!.Text = $"Field value: {value}";
        };
        return new Dictionary<string, EventHandler>(StringComparer.Ordinal) { ["read-field"] = read };
    }

    private static CompiledStyleRule Rule(string selector, params CompiledStyleValue[] declarations) =>
        new(Selector.Parse(selector), declarations, selector);

    private static CompiledStyleValue FontSize(double value) =>
        new("font-size", StyleKeyword.Value, CompiledValue.From(value));
}
