using System.Globalization;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Html;
using Gubb.Layout;
using Gubb.Notifications;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Playground;

internal sealed class QuoteCalculatorSample : IDisposable
{
    private static readonly CultureInfo DisplayCulture = CultureInfo.GetCultureInfo("en-GB");
    private readonly UiRoot _root = new();
    private readonly RadioButtonGroup _totalSizeChoices;
    private readonly QuoteModel _first = new() { Quantity = 2, UnitPrice = 12.50m };
    private readonly QuoteModel _second = new() { Quantity = 5, UnitPrice = 7.99m };
    private readonly List<UiBindingAttachment<QuoteModel>> _bindings = [];
    private readonly PreparedUi _prepared;
    private UiInstance _instance = null!;
    private NumericUpDown _quantity = null!;
    private NumericUpDown _price = null!;
    private Label _preset = null!;
    private Label _validation = null!;
    private QuoteModel _current;
    private bool _firstIsCurrent = true;
    private bool _rejectedCommitPending;
    private int _labelWrites;
    private bool _bindingsDisconnected;

    internal UiRoot Root => _root;
    internal Button ChangeInactiveButton => Find<Button>("change-inactive");

    internal QuoteCalculatorSample()
    {
        _totalSizeChoices = new RadioButtonGroup(_root);
        _current = _first;
        const string resourceName = "Gubb.Playground.QuoteCalculator.quote-calculator.gubb";
        using var stream = typeof(QuoteCalculatorSample).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"The compiled quote resource '{resourceName}' is missing.");
        var registry = CompiledUiRegistry.CreateDefault();
        var description = CompiledUiCodec.Read(stream, registry);
        _prepared = CompiledUiLoader.Prepare(description, new Dictionary<string, EventHandler>(StringComparer.Ordinal)
        {
            ["select-a"] = (_, _) => SelectPreset(first: true),
            ["select-b"] = (_, _) => SelectPreset(first: false),
            ["apply"] = (_, _) => Apply(),
            ["change-inactive"] = (_, _) => ChangeInactive(),
            ["clear-rejected-commit"] = (_, _) => _rejectedCommitPending = false
        }, registry);
        try
        {
            _instance = _prepared.Instance;
            var content = Find<UiElement>("content");
            var split = Find<SplitContainer>("quote-split");
            var fields = Find<UiElement>("fields");
            var preview = Find<UiElement>("preview");
            content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            content.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
            content.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(382));
            content.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(382));
            content.LocalStyle.Set(LayoutProperties.FlexGrow, 0d);
            content.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
            content.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
            split.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
            split.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(382));
            split.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
            split.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
            fields.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
            fields.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(382));
            preview.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
            preview.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(382));
            var presets = Find<UiElement>("presets");
            var quantity = Find<NumericUpDown>("quantity");
            var price = Find<NumericUpDown>("price");
            var quantityRow = quantity.Parent!;
            var priceRow = price.Parent!;
            var actions = Find<UiElement>("actions");
            presets.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
            quantityRow.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
            priceRow.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
            actions.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
            quantity.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
            price.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
            _root.SetStyleSheets([_prepared.StyleSheet]);
            _root.AddChild(_instance);
            _quantity = quantity;
            _price = price;
            _quantity.MaxDecimalPlaces = 0;
            _price.MaxDecimalPlaces = 2;
            _preset = Find<Label>("preset");
            _validation = Find<Label>("validation");
            var subtotal = Find<Label>("subtotal");
            var tax = Find<Label>("tax");
            var total = Find<Label>("total");

            var standardRow = new UiElement { Tag = "div" };
            standardRow.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
            standardRow.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
            standardRow.LocalStyle.Set(LayoutProperties.AlignItems, FlexAlignItems.Center);
            standardRow.LocalStyle.Set(LayoutProperties.Gap, 6d);
            standardRow.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
            standardRow.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(24));
            standardRow.LocalStyle.Set(LayoutProperties.FlexGrow, 0d);
            standardRow.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
            standardRow.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
            var standardSize = new RadioButton(_totalSizeChoices);
            standardSize.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(20));
            standardSize.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(20));
            standardSize.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(20));
            standardSize.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
            standardSize.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
            standardSize.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
            var standardCaption = new Label { Text = "Standard total", Target = standardSize };
            standardCaption.LocalStyle.Set(StyleProperties.FontSize, 16d);
            standardCaption.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
            standardRow.AddChild(standardSize);
            standardRow.AddChild(standardCaption);

            var emphasisedRow = new UiElement { Tag = "div" };
            emphasisedRow.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
            emphasisedRow.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
            emphasisedRow.LocalStyle.Set(LayoutProperties.AlignItems, FlexAlignItems.Center);
            emphasisedRow.LocalStyle.Set(LayoutProperties.Gap, 6d);
            emphasisedRow.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
            emphasisedRow.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(24));
            emphasisedRow.LocalStyle.Set(LayoutProperties.FlexGrow, 0d);
            emphasisedRow.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
            emphasisedRow.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
            var emphasisedSize = new RadioButton(_totalSizeChoices);
            emphasisedSize.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(20));
            emphasisedSize.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(20));
            emphasisedSize.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(20));
            emphasisedSize.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
            emphasisedSize.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
            emphasisedSize.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
            var emphasisedCaption = new Label { Text = "Emphasised total", Target = emphasisedSize };
            emphasisedCaption.LocalStyle.Set(StyleProperties.FontSize, 16d);
            emphasisedCaption.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
            emphasisedRow.AddChild(emphasisedSize);
            emphasisedRow.AddChild(emphasisedCaption);
            var totalAppearance = new GroupBox { Caption = "Total appearance" };
            totalAppearance.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
            totalAppearance.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(144));
            totalAppearance.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(144));
            totalAppearance.LocalStyle.Set(LayoutProperties.FlexGrow, 0d);
            totalAppearance.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
            totalAppearance.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
            totalAppearance.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
            totalAppearance.Content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
            totalAppearance.Content.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
            totalAppearance.Content.LocalStyle.Set(LayoutProperties.Gap, 8d);
            totalAppearance.Content.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(56));
            totalAppearance.Content.AddChild(standardRow);
            totalAppearance.Content.AddChild(emphasisedRow);
            preview.AddChild(totalAppearance);
            _totalSizeChoices.SelectionChanged += (_, args) =>
            {
                if (args.NewButton is null) return;
                total.LocalStyle.Set(StyleProperties.FontSize, ReferenceEquals(args.NewButton, standardSize) ? 18d : 22d);
            };
            _totalSizeChoices.SelectedButton = emphasisedSize;

            _bindings.Add(UiBinding.BindOneWayAttachment(subtotal, _current, nameof(QuoteModel.Subtotal),
                model => model.Subtotal.ToString("C2", DisplayCulture), SetBoundLabel));
            _bindings.Add(UiBinding.BindOneWayAttachment(tax, _current, nameof(QuoteModel.Tax),
                model => model.Tax.ToString("C2", DisplayCulture), SetBoundLabel));
            _bindings.Add(UiBinding.BindOneWayAttachment(total, _current, nameof(QuoteModel.Total),
                model => model.Total.ToString("C2", DisplayCulture), SetBoundLabel));

            _quantity.CommitRejected += (_, args) => RejectCommit("Quantity", args);
            _price.CommitRejected += (_, args) => RejectCommit("Unit price", args);
            ReloadInputs();
            Console.WriteLine("Quote calculator: compiled source with two retained presets and three live preview Labels.");
        }
        catch (Exception setupError)
        {
            List<Exception> cleanupErrors = [];
            try { Dispose(); }
            catch (Exception cleanupError) { cleanupErrors.Add(cleanupError); }
            if (cleanupErrors.Count != 0)
            {
                cleanupErrors.Insert(0, setupError);
                throw new AggregateException("Quote sample setup and cleanup both failed.", cleanupErrors);
            }
            throw;
        }
    }

    internal void ReportAfterRun()
    {
        int writes = _labelWrites;
        _first.Quantity = _first.Quantity == 10000 ? 1 : _first.Quantity + 1;
        _second.Quantity = _second.Quantity == 10000 ? 1 : _second.Quantity + 1;
        Console.WriteLine(_labelWrites == writes
            ? "After Run, both retained quotes changed with no Label delivery."
            : "After Run, a retained quote still delivered to a Label.");
    }

    internal void DisconnectBindings()
    {
        if (_bindingsDisconnected) return;
        _bindingsDisconnected = true;
        Exception? error = null;
        foreach (var binding in _bindings)
        {
            try { binding.Dispose(); }
            catch (Exception failure) { error = error is null ? failure : new AggregateException(error, failure); }
        }
        if (error is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }

    internal IDisposable StartToolTipTestProof(UiWindow window, IDisposable toolTipRegistration, IDisposable testingConnection)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(toolTipRegistration);
        _root.SetThemeStyleSheets([]);
        UiPostHandle posts = window.Posts;
        return new ToolTipTestProof(this, window, posts, toolTipRegistration, testingConnection);
    }

    public void Dispose()
    {
        Exception? error = null;
        try { DisconnectBindings(); }
        catch (Exception failure) { error = failure; }
        try { _totalSizeChoices.Dispose(); }
        catch (Exception failure) { error = error is null ? failure : new AggregateException(error, failure); }
        try { _root.Dispose(); }
        catch (Exception failure) { error = error is null ? failure : new AggregateException(error, failure); }
        try { _prepared.Dispose(); }
        catch (Exception failure) { error = error is null ? failure : new AggregateException(error, failure); }
        if (error is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }

    private T Find<T>(string id) where T : UiElement =>
        _instance.Find<T>(id) ?? throw new InvalidOperationException($"The compiled quote control '{id}' is missing.");

    private void SelectPreset(bool first)
    {
        QuoteModel next = first ? _first : _second;
        foreach (var binding in _bindings)
            if (!binding.TryReplaceSource(next))
                throw new InvalidOperationException("A quote preview binding could not be replaced.");
        _firstIsCurrent = first;
        _current = next;
        _rejectedCommitPending = false;
        ReloadInputs();
        _validation.Text = string.Empty;
    }

    private void ReloadInputs()
    {
        _preset.Text = $"Current quote: Preset {(_firstIsCurrent ? "A" : "B")}";
        _quantity.Value = _current.Quantity;
        _price.Value = _current.UnitPrice;
    }

    private void Apply()
    {
        bool rejectedBeforeCommit = _rejectedCommitPending;
        bool quantityCommitted = _quantity.TryCommit();
        bool priceCommitted = _price.TryCommit();
        if (rejectedBeforeCommit || _rejectedCommitPending || !quantityCommitted || !priceCommitted)
        {
            _rejectedCommitPending = false;
            if (quantityCommitted && priceCommitted)
                _validation.Text += " Apply again to use the displayed values.";
            return;
        }

        decimal quantityValue = _quantity.Value;
        decimal price = _price.Value;
        bool quantityValid = quantityValue is >= 1m and <= 10000m && decimal.Truncate(quantityValue) == quantityValue;
        bool priceValid = price is >= 0m and <= 1000000m && decimal.Round(price, 2, MidpointRounding.ToEven) == price;
        if (!quantityValid || !priceValid)
        {
            _validation.Text = string.Join("; ", new[]
            {
                quantityValid ? null : "Quantity must be a whole number from 1 to 10,000.",
                priceValid ? null : "Unit price must be from 0 to 1,000,000 with at most two decimal places."
            }.Where(message => message is not null));
            return;
        }

        _current.Quantity = decimal.ToInt32(quantityValue);
        _current.UnitPrice = price;
        _validation.Text = "Applied. 20% tax is illustrative.";
    }

    private void ChangeInactive()
    {
        QuoteModel inactive = _firstIsCurrent ? _second : _first;
        inactive.Quantity = inactive.Quantity == 10000 ? 1 : inactive.Quantity + 1;
        _validation.Text = "Changed inactive quote; preview is unchanged.";
    }

    private void RejectCommit(string field, NumericCommitRejectedEventArgs args)
    {
        _rejectedCommitPending = true;
        _validation.Text = $"{field}: '{args.AttemptedText}' rejected ({args.Reason}).";
    }

    private void SetBoundLabel(Label target, string value)
    {
        _labelWrites++;
        target.Text = value;
    }

    private static StyleSheet CreateToolTipTestSheet(string foreground, string background)
    {
        CompiledUiDescription description = HtmlUiCompiler.Compile(
            $"<style>.gubb-tooltip {{ color: {foreground}; background-color: {background}; }}</style><div></div>",
            "quote-tooltip-test.html");
        return CompiledUiLoader.LoadStyleSheet(description, CompiledUiRegistry.CreateDefault());
    }

    private sealed class ToolTipTestProof : IDisposable
    {
        private readonly QuoteCalculatorSample _sample;
        private readonly UiWindow _window;
        private readonly UiPostHandle _posts;
        private readonly IDisposable _toolTipRegistration;
        private readonly IDisposable _testingConnection;
        private readonly Timer _timer;
        private int _phase;
        private bool _disposed;

        internal ToolTipTestProof(QuoteCalculatorSample sample, UiWindow window, UiPostHandle posts,
            IDisposable toolTipRegistration, IDisposable testingConnection)
        {
            _sample = sample;
            _window = window;
            _posts = posts;
            _toolTipRegistration = toolTipRegistration;
            _testingConnection = testingConnection;
            _timer = new Timer(_ => _posts.TryPost(Advance), null, 50, Timeout.Infinite);
        }

        private void Advance()
        {
            if (_disposed || _window.State != UiWindowState.Open) return;
            switch (_phase)
            {
                case 0:
                    if (GubbTestHost.ReadVisibleToolTipForTesting(_testingConnection, _sample.ChangeInactiveButton) is not { } baseline)
                    {
                        _timer.Change(50, Timeout.Infinite);
                        return;
                    }
                    ReportAppearance("baseline", baseline.Generation, baseline.Foreground, baseline.Background, "#181818", "#FFF8DC");
                    _phase++;
                    _timer.Change(1000, Timeout.Infinite);
                    return;
                case 1:
                    _sample.Root.SetThemeStyleSheets([ToolTipThemeTestSheet]);
                    Console.WriteLine("QUOTE_TOOLTIP compiled theme applied; expected foreground #FFFFFF, background #0057FF.");
                    _phase++;
                    _timer.Change(1000, Timeout.Infinite);
                    return;
                case 2:
                    if (GubbTestHost.ReadVisibleToolTipForTesting(_testingConnection, _sample.ChangeInactiveButton) is not { } theme)
                        throw new InvalidOperationException("The painted quote tooltip disappeared before the authored-sheet check.");
                    ReportAppearance("compiled theme", theme.Generation, theme.Foreground, theme.Background, "#FFFFFF", "#0057FF");
                    _sample.Root.SetStyleSheets([_sample._prepared.StyleSheet, ToolTipAuthorTestSheet]);
                    Console.WriteLine("QUOTE_TOOLTIP authored sheet applied after the compiled theme.");
                    _phase++;
                    _timer.Change(1000, Timeout.Infinite);
                    return;
                case 3:
                    if (GubbTestHost.ReadVisibleToolTipForTesting(_testingConnection, _sample.ChangeInactiveButton) is not { } authored)
                        throw new InvalidOperationException("The painted quote tooltip disappeared before the detach check.");
                    ReportAppearance("authored sheet", authored.Generation, authored.Foreground, authored.Background, "#FF00FF", "#FFFF00");
                    _sample.ChangeInactiveButton.Parent?.RemoveChild(_sample.ChangeInactiveButton);
                    _phase++;
                    _timer.Change(200, Timeout.Infinite);
                    return;
                default:
                    var afterDetach = GubbTestHost.ReadVisibleToolTipForTesting(_testingConnection, _sample.ChangeInactiveButton);
                    if (afterDetach is not null)
                        throw new InvalidOperationException("The quote tooltip remained visible after its target detached.");
                    Console.WriteLine("QUOTE_TOOLTIP dismissed after target detach.");
                    _timer.Change(Timeout.Infinite, Timeout.Infinite);
                    return;
            }
        }

        private static readonly StyleSheet ToolTipThemeTestSheet = CreateToolTipTestSheet("#FFFFFF", "#0057FF");
        private static readonly StyleSheet ToolTipAuthorTestSheet = CreateToolTipTestSheet("#FF00FF", "#FFFF00");

        private static void ReportAppearance(string phase, long generation, string foreground, string background,
            string expectedForeground, string expectedBackground)
        {
            Console.WriteLine($"QUOTE_TOOLTIP {phase} painted: generation={generation}, foreground={foreground}, background={background}; expected {expectedForeground} / {expectedBackground}.");
            if (!StringComparer.OrdinalIgnoreCase.Equals(foreground, expectedForeground) ||
                !StringComparer.OrdinalIgnoreCase.Equals(background, expectedBackground))
                throw new InvalidOperationException($"The painted quote tooltip {phase} appearance did not match the expected colours.");
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _timer.Dispose();
            List<Exception> failures = [];
            try { _toolTipRegistration.Dispose(); } catch (Exception error) { failures.Add(error); }
            try { _testingConnection.Dispose(); } catch (Exception error) { failures.Add(error); }
            if (failures.Count == 1) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failures[0]).Throw();
            if (failures.Count > 1) throw new AggregateException("Quote tooltip proof cleanup failed.", failures);
        }
    }
}

[NotifyChanges]
internal partial class QuoteModel
{
    [Notify]
    internal partial int Quantity { get; set; } = 1;

    [Notify]
    internal partial decimal UnitPrice { get; set; } = 0m;

    [DependsOn(nameof(Quantity), nameof(UnitPrice))]
    internal decimal Subtotal => Quantity * UnitPrice;

    [DependsOn(nameof(Subtotal))]
    internal decimal Tax => decimal.Round(Subtotal * 0.20m, 2, MidpointRounding.AwayFromZero);

    [DependsOn(nameof(Subtotal), nameof(Tax))]
    internal decimal Total => Subtotal + Tax;
}
