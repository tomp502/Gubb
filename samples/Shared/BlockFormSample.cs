using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using System.Runtime.ExceptionServices;

namespace Gubb.Playground;

internal sealed class BlockFormSample : IDisposable
{
    private readonly PreparedUi _prepared;
    private readonly UiRoot _root = new();
    private readonly UiInstance _instance;
    private readonly UiElement _panel;
    private readonly UiElement _fieldRow;
    private readonly TextBox _field;
    private readonly Label _status;
    private readonly int _fieldRowIndex;
    private bool _widePadding;
    private bool _rowDetached;

    internal UiRoot Root => _root;

    internal BlockFormSample()
    {
        var registry = CompiledUiRegistry.CreateDefault();
        string path = Path.Combine(AppContext.BaseDirectory, "block-form.gubb");
        var description = CreateDescription();
        using (var output = File.Create(path))
            CompiledUiCodec.Write(output, description, registry);
        long bytes = new FileInfo(path).Length;
        CompiledUiDescription loadedDescription;
        using (var input = File.OpenRead(path))
            loadedDescription = CompiledUiCodec.Read(input, registry);

        UiInstance? eventInstance = null;
        _prepared = CompiledUiLoader.Prepare(loadedDescription, CreateHandlers(() => eventInstance), registry);
        _instance = _prepared.Instance;
        eventInstance = _instance;
        _root.SetStyleSheets([_prepared.StyleSheet]);
        _root.AddChild(_instance);

        _panel = _instance.Find<UiElement>("panel")!;
        _fieldRow = _instance.Find<UiElement>("field-row")!;
        _field = _instance.Find<TextBox>("field")!;
        _status = _instance.Find<Label>("status")!;
        _fieldRowIndex = _panel.Children.ToList().FindIndex(child => ReferenceEquals(child, _fieldRow));
        Console.WriteLine($"Binary block form: {path} ({bytes} bytes); prepared one instance from a file read.");
    }

    public void Dispose()
    {
        Exception? failure = null;
        try { _root.Dispose(); }
        catch (Exception error)
        {
            if (!_root.IsDisposed) throw;
            failure = error;
        }
        if (_rowDetached) try { _fieldRow.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
        try { _prepared.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static Exception Combine(Exception? first, Exception second) => first is null
        ? second
        : new AggregateException(first, second);

    private IReadOnlyDictionary<string, EventHandler> CreateHandlers(Func<UiInstance?> getInstance)
    {
        EventHandler read = (_, _) =>
        {
            var instance = getInstance()!;
            var echo = instance.Find<Label>("echo")!;
            if (_rowDetached)
                echo.Text = "Field row is detached.";
            else
                echo.Text = $"Field value: {_field.Text}";
        };

        EventHandler changeSpacing = (_, _) =>
        {
            _ = BoundsText(_panel);
            _widePadding = !_widePadding;
            double padding = _widePadding ? 22 : 12;
            _panel.LocalStyle.Set(LayoutProperties.Width,
                _widePadding ? LayoutLength.Pixels(460) : LayoutLength.Auto);
            _panel.LocalStyle.Set(LayoutProperties.PaddingLeft, padding);
            _panel.LocalStyle.Set(LayoutProperties.PaddingRight, padding);
            _panel.LocalStyle.Set(LayoutProperties.PaddingTop, padding);
            _panel.LocalStyle.Set(LayoutProperties.PaddingBottom, padding);
            string last = BoundsText(_panel);
            _root.UpdateLayout();
            string fresh = BoundsText(_panel);
            _status.Text = $"Panel last {last}; fresh {fresh}; row {BoundsText(_fieldRow)}.";
        };

        EventHandler detachRestore = (_, _) =>
        {
            if (_rowDetached)
            {
                _panel.InsertChild(_fieldRowIndex, _fieldRow);
                _rowDetached = false;
                _status.Text = "Field row restored; its text is retained.";
            }
            else
            {
                _panel.RemoveChild(_fieldRow);
                _rowDetached = true;
                _status.Text = "Field row detached; press Read to check retained state.";
            }
        };

        return new Dictionary<string, EventHandler>(StringComparer.Ordinal)
        {
            ["read-field"] = read,
            ["change-spacing"] = changeSpacing,
            ["detach-restore"] = detachRestore
        };
    }

    private string BoundsText(UiElement element) => _root.TryGetLayoutBounds(element, out LayoutBox box)
        ? $"({box.BorderBox.X:0},{box.BorderBox.Y:0} {box.BorderBox.Width:0}x{box.BorderBox.Height:0})"
        : "unavailable";

    private static CompiledUiDescription CreateDescription()
    {
        var nodes = new CompiledNodeDefinition[]
        {
            new("element", content: [CompiledContent.Child(1), CompiledContent.Child(2)]),
            new("label", id: "title", classes: ["title"], content: [CompiledContent.TextRun("Block layout form")]),
            new("element", id: "panel", classes: ["panel"], content:
            [
                CompiledContent.Child(3), CompiledContent.Child(4), CompiledContent.Child(6),
                CompiledContent.Child(7), CompiledContent.Child(8), CompiledContent.Child(9)
            ]),
            new("label", id: "echo", classes: ["echo"], content: [CompiledContent.TextRun("Type in the field, then read its value.")]),
            new("element", id: "field-row", classes: ["field-row"], content: [CompiledContent.Child(5)]),
            new("textbox", id: "field", classes: ["field"], properties: [new("text", CompiledValue.From("Type here"))]),
            new("button", id: "read", classes: ["button"], content: [CompiledContent.TextRun("Read field")],
                events: [new("Click", "read-field")]),
            new("button", id: "spacing", classes: ["button"], content: [CompiledContent.TextRun("Change panel width and padding")],
                events: [new("Click", "change-spacing")]),
            new("button", id: "detach", classes: ["button"], content: [CompiledContent.TextRun("Detach / restore field")],
                events: [new("Click", "detach-restore")]),
            new("label", id: "status", classes: ["status"], content: [CompiledContent.TextRun("Bounds appear here after an action.")])
        };

        var universal = new[]
        {
            DisplayBlock(), BoxSizingContentBox(), Width(LayoutLength.Auto), Height(LayoutLength.Auto)
        };
        var rules = new CompiledStyleRule[]
        {
            Rule("*", universal),
            Rule(".title", Height(LayoutLength.Pixels(30)), FontSize(22)),
            Rule(".panel", Padding("padding-left", 12), Padding("padding-right", 12),
                Padding("padding-top", 12), Padding("padding-bottom", 12)),
            Rule(".echo", Height(LayoutLength.Pixels(28)), FontSize(15)),
            Rule(".field-row", Width(LayoutLength.Pixels(480)), Padding("padding-left", 8), Padding("padding-right", 8),
                Padding("padding-top", 6), Padding("padding-bottom", 6)),
            Rule(".field", Height(LayoutLength.Pixels(40)), FontSize(16)),
            Rule(".button", Height(LayoutLength.Pixels(38)), FontSize(15)),
            Rule(".status", Height(LayoutLength.Pixels(38)), FontSize(11))
        };
        return new CompiledUiDescription(nodes, rules);
    }

    private static CompiledStyleRule Rule(string selector, params CompiledStyleValue[] declarations) =>
        new(Selector.Parse(selector), declarations, selector);

    private static CompiledStyleValue DisplayBlock() =>
        new("display", StyleKeyword.Value, CompiledValue.From("block"));

    private static CompiledStyleValue BoxSizingContentBox() =>
        new("box-sizing", StyleKeyword.Value, CompiledValue.From("content-box"));

    private static CompiledStyleValue Width(LayoutLength value) =>
        new("width", StyleKeyword.Value, CompiledValue.From(value));

    private static CompiledStyleValue Height(LayoutLength value) =>
        new("height", StyleKeyword.Value, CompiledValue.From(value));

    private static CompiledStyleValue Padding(string key, double value) =>
        new(key, StyleKeyword.Value, CompiledValue.From(value));

    private static CompiledStyleValue FontSize(double value) =>
        new("font-size", StyleKeyword.Value, CompiledValue.From(value));
}
