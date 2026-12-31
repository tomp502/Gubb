using System.Text.Json;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.FrameworkOperations;

internal static class Program
{
    private static readonly string[] OperationNames = ["label", "grid", "style", "layout", "text"];

    private static int Main(string[] args)
    {
        try
        {
            Options options = Options.Parse(args);
            if (File.Exists(options.OutputPath))
                throw new IOException($"Output already exists: {options.OutputPath}");

            string[] operations = options.Operation == "all" ? OperationNames : [options.Operation];
            var report = new Report(
                BuildFacts.Capture(),
                options.Count,
                options.Warmup,
                options.Repeats,
                operations.Select(name => Measure(name, options)).ToArray());

            Directory.CreateDirectory(Path.GetDirectoryName(options.OutputPath)!);
            using (var stream = new FileStream(options.OutputPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(stream, report, JsonOptions);
            Console.WriteLine($"Wrote {operations.Length} operation result(s) to {options.OutputPath}");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            return 2;
        }
    }

    private static OperationResult Measure(string name, Options options)
    {
        IOperation operation = Create(name);
        IReadOnlyList<BatchResult> batches = MeasurementLoop.Run(options.Count, options.Warmup, options.Repeats,
            operation.Apply, operation.Verify, () => operation.Result);
        return new OperationResult(name, operation.Description, batches);
    }

    private static IOperation Create(string name) => name switch
    {
        "label" => new LabelChanges(),
        "grid" => new GridSteps(),
        "style" => new StyleResolution(),
        "layout" => new LayoutCalculation(),
        "text" => new TextWork(),
        _ => throw new ArgumentException($"Unknown operation '{name}'.")
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private interface IOperation
    {
        string Description { get; }
        string Result { get; }
        void Apply(int index);
        void Verify(int lastIndex);
    }

    private sealed class LabelChanges : IOperation
    {
        private readonly Label _label = new() { Text = "label-a" };
        public string Description => "Assign alternating strings through Label.Text.";
        public string Result => _label.Text;
        public void Apply(int index) => _label.Text = (index & 1) == 0 ? "label-b" : "label-a";
        public void Verify(int lastIndex)
        {
            string expected = (lastIndex & 1) == 0 ? "label-b" : "label-a";
            if (_label.Text != expected)
                throw new InvalidOperationException($"Label text was '{_label.Text}', expected '{expected}'.");
        }
    }

    private sealed class GridSteps : IOperation
    {
        private readonly DataGrid _grid;
        private readonly string[] _keys;
        public GridSteps()
        {
            _keys = Enumerable.Range(0, 128).Select(index => $"row-{index}").ToArray();
            _grid = new DataGrid([new DataGridColumn("Value", 120)], []);
            if (!_grid.TrySetKeyedRows(_keys.Select(key => new DataGridKeyedRow(key, [key]))))
                throw new InvalidOperationException("Could not initialise keyed DataGrid rows.");
        }
        public string Description => "Select successive keyed DataGrid rows through TrySelectCell.";
        public string Result => _grid.SelectedRowKey ?? "none";
        public void Apply(int index)
        {
            string key = _keys[index % _keys.Length];
            if (!_grid.TrySelectCell(key, 0)) throw new InvalidOperationException($"Could not select DataGrid row '{key}'.");
        }
        public void Verify(int lastIndex)
        {
            string expected = _keys[lastIndex % _keys.Length];
            if (_grid.SelectedRowKey != expected || _grid.SelectedCell is not { Column: 0 } selection ||
                _grid.GetCellText(selection.Row, 0) != expected)
                throw new InvalidOperationException(
                    $"DataGrid selection was row '{_grid.SelectedRowKey}' at {_grid.SelectedCell}, expected '{expected}'.");
        }
    }

    private sealed class StyleResolution : IOperation
    {
        private readonly UiRoot _root = new();
        private readonly StyleResolver _resolver = new();
        private readonly StyleSheet[] _sheets;
        private readonly Label _label = new() { Id = "target", Text = "styled" };
        private int _lastSheet;

        public StyleResolution()
        {
            _root.AddChild(_label);
            _sheets = [
                Sheet(new RgbaColor(30, 60, 90, byte.MaxValue)),
                Sheet(new RgbaColor(90, 60, 30, byte.MaxValue))
            ];
        }

        public string Description => "Replace the root style sheet and resolve it against a live Label.";
        public string Result => _label.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> value)
            ? $"{value.Value.R},{value.Value.G},{value.Value.B}" : "unresolved";
        public void Apply(int index)
        {
            _lastSheet = index & 1;
            _root.SetStyleSheets([_sheets[_lastSheet]]);
            _resolver.Update(_root, 800, 600);
        }
        public void Verify(int lastIndex)
        {
            RgbaColor expected = _lastSheet == 0
                ? new(30, 60, 90, byte.MaxValue)
                : new(90, 60, 30, byte.MaxValue);
            if (!_label.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> value) ||
                value.Value != expected)
                throw new InvalidOperationException("Style resolution did not apply the selected colour.");
        }
        private static StyleSheet Sheet(RgbaColor colour) => new([
            new StyleRule("#target",
                new StyleDeclaration<RgbaColor>(StyleProperties.Color, StyleValue<RgbaColor>.From(colour)))
        ]);
    }

    private sealed class LayoutCalculation : IOperation
    {
        private readonly UiRoot _root = new();
        private readonly UiElement _target = new();
        private BlockLayoutResult? _last;

        public LayoutCalculation()
        {
            var panel = new UiElement();
            panel.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            panel.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(400));
            _root.AddChild(panel);
            _target.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            _target.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(150));
            _target.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
            panel.AddChild(_target);
            new StyleResolver().Update(_root);
        }

        public string Description => "Calculate shared block layout for a fixed public UI tree.";
        public string Result => _last is not null && _last.TryGetBounds(_target, out LayoutBox box)
            ? $"{box.BorderBox.X},{box.BorderBox.Y},{box.BorderBox.Width},{box.BorderBox.Height}" : "missing";
        public void Apply(int index) => _last = BlockLayout.Calculate(_root, new LogicalBounds(0, 0, 800, 600));
        public void Verify(int lastIndex)
        {
            if (_last is null || !_last.TryGetBounds(_target, out LayoutBox box) ||
                box.BorderBox != new LogicalBounds(0, 0, 150, 24))
            {
                string actual = _last is not null && _last.TryGetBounds(_target, out LayoutBox actualBox)
                    ? actualBox.BorderBox.ToString() : "no bounds";
                throw new InvalidOperationException($"Layout produced {actual}; expected 0,0,150,24.");
            }
        }
    }

    private sealed class TextWork : IOperation
    {
        private readonly TextEditor _editor = new();
        private const string First = "Western text workload alpha.";
        private const string Second = "Western text workload bravo.";
        private int _lastValue;

        public TextWork() => _editor.Text = First;
        public string Description => "Select the document and replace it through TextEditor.Select and ReplaceSelection.";
        public string Result => _editor.Text;
        public void Apply(int index)
        {
            _lastValue = index & 1;
            _editor.Select(0, _editor.Text.Length);
            _editor.ReplaceSelection(_lastValue == 0 ? Second : First);
        }
        public void Verify(int lastIndex)
        {
            string expected = _lastValue == 0 ? Second : First;
            if (_editor.Text != expected) throw new InvalidOperationException("TextEditor did not retain the replacement text.");
        }
    }

    private sealed record OperationResult(string Name, string Description, IReadOnlyList<BatchResult> Batches);

    private sealed record Report(BuildFacts Build, int Count, int Warmup, int Repeats,
        IReadOnlyList<OperationResult> Operations);

    private sealed record Options(string Operation, int Count, int Warmup, int Repeats, string OutputPath)
    {
        internal static Options Parse(string[] args)
        {
            string operation = "all";
            int count = 10_000;
            int warmup = 2_000;
            int repeats = 5;
            string? output = null;
            for (int index = 0; index < args.Length; index++)
            {
                string value = index + 1 < args.Length ? args[++index] : throw new ArgumentException($"Missing value for {args[index]}.");
                switch (args[index - 1])
                {
                    case "--operation": operation = value; break;
                    case "--count": count = ParsePositive(value, "--count"); break;
                    case "--warmup": warmup = ParseNonNegative(value, "--warmup"); break;
                    case "--repeats": repeats = ParsePositive(value, "--repeats"); break;
                    case "--output": output = value; break;
                    default: throw new ArgumentException($"Unknown option '{args[index - 1]}'.");
                }
            }
            if (operation != "all" && !OperationNames.Contains(operation, StringComparer.Ordinal))
                throw new ArgumentException($"Operation must be all or one of: {string.Join(", ", OperationNames)}.");
            if (string.IsNullOrWhiteSpace(output)) throw new ArgumentException("--output <fresh.json> is required.");
            return new Options(operation, count, warmup, repeats, Path.GetFullPath(output));
        }

        private static int ParsePositive(string value, string option) =>
            int.TryParse(value, out int parsed) && parsed > 0 ? parsed : throw new ArgumentException($"{option} must be a positive integer.");

        private static int ParseNonNegative(string value, string option) =>
            int.TryParse(value, out int parsed) && parsed >= 0 ? parsed : throw new ArgumentException($"{option} must be a non-negative integer.");
    }
}
