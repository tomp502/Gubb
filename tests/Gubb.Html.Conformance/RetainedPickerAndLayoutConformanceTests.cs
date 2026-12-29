using System.Text;
using System.Text.Json;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Html;
using Gubb.Ui;
using NUnit.Framework;
using static Gubb.Html.Conformance.AuthoredHtmlLoweringAssertions;

namespace Gubb.Html.Conformance;

[TestFixture]
public sealed class RetainedPickerAndLayoutConformanceTests
{
    internal const string OnePixelPng = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+/sXcAAAAASUVORK5CYII=";

    [Test]
    public void AuthoredPickerSelectionsRoundTripIntoTypedRetainedControls()
    {
        const string html = """
            <div>
              <gubb-time-picker id="time" selected-time="09:30:45"></gubb-time-picker>
              <gubb-colour-picker id="colour" selected-colour="#aBcDeF"></gubb-colour-picker>
              <gubb-calendar id="calendar" model='{"displayMonth":"2024-02-01","selectedDate":"2024-02-29"}'></gubb-calendar>
              <gubb-calendar id="empty-calendar" model='{"displayMonth":"2024-03-01","selectedDate":null}'></gubb-calendar>
            </div>
            """;

        CompiledUiDescription compiled = RoundTrip(HtmlUiCompiler.Compile(html));
        CompiledNodeDefinition timeDefinition = Node(compiled, "time");
        CompiledNodeDefinition colourDefinition = Node(compiled, "colour");
        CompiledNodeDefinition calendarDefinition = Node(compiled, "calendar");
        Assert.That(timeDefinition.Kind, Is.EqualTo("timepicker"));
        Assert.That(timeDefinition.Properties.Single(property => property.Key == "selected-time").Value.Value,
            Is.TypeOf<string>().And.EqualTo("09:30:45"));
        Assert.That(colourDefinition.Kind, Is.EqualTo("colourpicker"));
        Assert.That(colourDefinition.Properties.Single(property => property.Key == "selected-colour").Value.Value,
            Is.EqualTo(new RgbColor(0xAB, 0xCD, 0xEF)));
        Assert.That(calendarDefinition.Kind, Is.EqualTo("calendar"));
        using (JsonDocument model = JsonDocument.Parse(StringProperty(calendarDefinition, "model")))
            Assert.That(model.RootElement.GetProperty("selectedDate").GetString(), Is.EqualTo("2024-02-29"));

        using PreparedUi prepared = CompiledUiLoader.Prepare(compiled);
        TimePicker time = prepared.Instance.Find<TimePicker>("time")!;
        ColourPicker colour = prepared.Instance.Find<ColourPicker>("colour")!;
        Calendar calendar = prepared.Instance.Find<Calendar>("calendar")!;
        Calendar emptyCalendar = prepared.Instance.Find<Calendar>("empty-calendar")!;
        Assert.That(time.SelectedTime, Is.EqualTo(new TimeOnly(9, 30, 45)));
        Assert.That(colour.SelectedColour, Is.EqualTo(new RgbColor(0xAB, 0xCD, 0xEF)));
        Assert.That(calendar.DisplayMonth, Is.EqualTo(new DateOnly(2024, 2, 1)));
        Assert.That(calendar.SelectedDate, Is.EqualTo(new DateOnly(2024, 2, 29)));
        Assert.That(emptyCalendar.SelectedDate, Is.Null);

        TimePickerSelectionChangedEventArgs? timeChange = null;
        ColourPickerSelectedColourChangedEventArgs? colourChange = null;
        CalendarSelectionChangedEventArgs? calendarChange = null;
        time.SelectionChanged += (_, args) => timeChange = args;
        colour.SelectedColourChanged += (_, args) => colourChange = args;
        calendar.SelectionChanged += (_, args) => calendarChange = args;
        time.SelectedTime = new TimeOnly(10, 31, 46);
        colour.SelectedColour = new RgbColor(1, 2, 3);
        calendar.SelectedDate = new DateOnly(2024, 2, 28);
        Assert.That((timeChange!.OldTime, timeChange.NewTime), Is.EqualTo((new TimeOnly(9, 30, 45), new TimeOnly(10, 31, 46))));
        Assert.That((colourChange!.OldColour, colourChange.NewColour), Is.EqualTo((new RgbColor(0xAB, 0xCD, 0xEF), new RgbColor(1, 2, 3))));
        Assert.That((calendarChange!.OldDate, calendarChange.NewDate), Is.EqualTo(((DateOnly?)new DateOnly(2024, 2, 29), (DateOnly?)new DateOnly(2024, 2, 28))));
    }

    [Test]
    public void Authored_scrollpanel_horizontal_bar_loads_with_fixed_or_allocated_height()
    {
        const string html = """
            <div>
              <gubb-scroll-panel id="panel" viewport-height="80"
                   horizontal-scroll-bar="true">
                <div id="content" style="width: 600px; height: 240px"></div>
              </gubb-scroll-panel>
            </div>
            """;
        CompiledUiDescription compiled = RoundTrip(HtmlUiCompiler.Compile(html));
        CompiledNodeDefinition definition = Node(compiled, "panel");
        Assert.That(definition.Properties.Select(property => property.Key), Is.EquivalentTo(new[] { "viewport-height", "horizontal-scroll-bar" }));

        using PreparedUi prepared = CompiledUiLoader.Prepare(compiled);
        ScrollPanel panel = prepared.Instance.Find<ScrollPanel>("panel")!;
        Assert.That(panel.HorizontalScrollBar, Is.Not.Null);

        CompiledUiDescription derivedDescription = RoundTrip(HtmlUiCompiler.Compile(html));
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault()
            .UseControlFactory<DerivedScrollPanel>("scrollpanel", construction => new DerivedScrollPanel(construction));
        using PreparedUi derived = CompiledUiLoader.Prepare(derivedDescription, registry: registry);
        Assert.That(derived.Instance.Find<DerivedScrollPanel>("panel")!.HorizontalScrollBar, Is.Not.Null);

        const string allocatedHtml = "<div><gubb-scroll-panel id=\"panel\" " +
            "horizontal-scroll-bar=\"true\" style=\"width: 200px; height: 130px\">" +
            "<div id=\"content\" style=\"width: 400px; height: 300px\"></div></gubb-scroll-panel></div>";
        CompiledUiDescription allocatedDescription = RoundTrip(HtmlUiCompiler.Compile(allocatedHtml));
        Assert.That(Node(allocatedDescription, "panel").Properties.Select(property => property.Key),
            Is.EqualTo(new[] { "horizontal-scroll-bar" }));
        using PreparedUi allocated = CompiledUiLoader.Prepare(allocatedDescription);
        ScrollPanel allocatedPanel = allocated.Instance.Find<ScrollPanel>("panel")!;
        Assert.That(allocatedPanel.HorizontalScrollBar, Is.Not.Null);
        Assert.That(allocatedPanel.ViewportHeight, Is.Zero);

        using var allocatedRoot = new UiRoot();
        allocatedRoot.AddChild(allocated.Instance);
        allocatedRoot.SetStyleSheets([allocated.StyleSheet]);
        new StyleResolver().Update(allocatedRoot);
        BlockLayoutResult allocatedLayout = BlockLayout.Calculate(allocatedRoot, new LogicalBounds(0, 0, 200, 300));
        Assert.That(allocatedLayout.TryGetBounds(allocatedPanel, out LayoutBox panelBox), Is.True);
        Assert.That(allocatedLayout.TryGetBounds(allocatedPanel.Viewport, out LayoutBox viewportBox), Is.True);
        Assert.That(allocatedLayout.TryGetBounds(allocatedPanel.VerticalScrollBar, out LayoutBox verticalBarBox), Is.True);
        Assert.That(allocatedLayout.TryGetBounds(allocatedPanel.HorizontalScrollBar!, out LayoutBox horizontalBarBox), Is.True);
        Assert.That(panelBox.BorderBox.Height, Is.EqualTo(130).Within(0.001));
        Assert.That(viewportBox.BorderBox.Height, Is.EqualTo(116).Within(0.001));
        Assert.That(verticalBarBox.BorderBox.Height, Is.EqualTo(116).Within(0.001));
        Assert.That(horizontalBarBox.BorderBox.Height, Is.EqualTo(14).Within(0.001));
        Assert.That(horizontalBarBox.BorderBox.Bottom, Is.EqualTo(panelBox.BorderBox.Bottom).Within(0.001));

        using PreparedUi allocatedDerived = CompiledUiLoader.Prepare(allocatedDescription, registry: registry);
        Assert.That(allocatedDerived.Instance.Find<DerivedScrollPanel>("panel")!.HorizontalScrollBar, Is.Not.Null);
    }

    [Test]
    public void Xaml_scrollpanel_without_viewport_height_compiles_and_loads_allocated_mode()
    {
        const string source = """
            <View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <ScrollPanel x:Name="panel">
                <Panel Style="width:400px; height:300px">Scrollable content</Panel>
              </ScrollPanel>
            </View>
            """;
        CompiledUiDescription compiled = RoundTrip(Gubb.Xaml.XamlUiCompiler.Compile(source, "scroll-allocated.xaml"));
        Assert.That(Node(compiled, "panel").Properties.Select(property => property.Key), Does.Not.Contain("viewport-height"));

        using PreparedUi prepared = CompiledUiLoader.Prepare(compiled);
        ScrollPanel panel = prepared.Instance.Find<ScrollPanel>("panel")!;
        Assert.That(panel.ViewportHeight, Is.Zero, "The parameterless ScrollPanel reports no completed allocated height before layout.");
        Assert.That(panel.Content.Children.OfType<UiElement>().Count(), Is.EqualTo(1));
        Assert.That(panel.VerticalScrollBar, Is.Not.Null);
    }

    [Test]
    public void Authored_scrollpanel_horizontal_option_keeps_false_and_rejects_invalid_combinations()
    {
        CompiledUiDescription vertical = HtmlUiCompiler.Compile("""
            <div><gubb-scroll-panel id="panel" horizontal-scroll-bar="false">
              <div></div>
            </gubb-scroll-panel></div>
            """);
        Assert.That(Node(vertical, "panel").Properties, Is.Empty);

        HtmlCompilationException invalidBoolean = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile("""
            <div><gubb-scroll-panel id="panel" viewport-height="80"
              horizontal-scroll-bar="yes"></gubb-scroll-panel></div>
            """))!;
        Assert.That(invalidBoolean.Message, Does.Contain("must be exactly \"true\" or \"false\""));

        CompiledUiDescription duplicateKey = new(
        [
            new CompiledNodeDefinition("element", tag: "div", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("scrollpanel", id: "panel", tag: "div",
                properties:
                [
                    new CompiledPropertyValue("horizontal-scroll-bar", CompiledValue.From(true)),
                    new CompiledPropertyValue("viewport-height", CompiledValue.From(80d)),
                    new CompiledPropertyValue("horizontal-scroll-bar", CompiledValue.From(true))
                ])
        ]);
        Assert.Throws<InvalidDataException>(() => CompiledUiCodec.Write(Stream.Null, duplicateKey));

        CompiledUiDescription invalidBinary = new(
        [
            new CompiledNodeDefinition("element", tag: "div", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("scrollpanel", id: "panel", tag: "div",
                properties: [new CompiledPropertyValue("horizontal-scroll-bar", CompiledValue.From("true"))])
        ]);
        Assert.Throws<InvalidDataException>(() => CompiledUiCodec.Write(Stream.Null, invalidBinary));
    }

    private sealed class DerivedScrollPanel(CompiledControlConstruction construction) : ScrollPanel(construction)
    {
    }

    [Test]
    public void AuthoredCalendarLoadsASelectedDateOutsideItsDisplayedMonth()
    {
        const string html = """
            <div>
              <gubb-calendar id="calendar"
                   model='{"displayMonth":"2026-11-01","selectedDate":"2026-10-23"}'></gubb-calendar>
            </div>
            """;

        CompiledUiDescription compiled = RoundTrip(HtmlUiCompiler.Compile(html, "cross-month-calendar.html"));
        using PreparedUi prepared = CompiledUiLoader.Prepare(compiled);

        Calendar calendar = prepared.Instance.Find<Calendar>("calendar")!;
        Assert.That(calendar.DisplayMonth, Is.EqualTo(new DateOnly(2026, 11, 1)));
        Assert.That(calendar.SelectedDate, Is.EqualTo(new DateOnly(2026, 10, 23)));
    }

    [Test]
    public void Compiled_components_copy_defaults_merge_empty_overrides_and_reject_undeclared_parameters_before_factory()
    {
        const string key = "sample.caption";
        const string source = """
            <div>
              <div id="caption-only" gubb-component="sample.caption" caption="First"></div>
              <div id="empty-values" gubb-component="sample.caption" caption="" hint=""></div>
              <div id="default-values" gubb-component="sample.caption"></div>
            </div>
            """;
        var defaults = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["caption"] = "Default",
            ["hint"] = "Hint"
        };
        var factoryMaps = new List<IReadOnlyDictionary<string, string>>();
        static UiElement CreateComponentRoot(string text)
        {
            var componentRoot = new UiElement();
            var privateScope = new UiInstance();
            privateScope.AddChild(new Label { Id = "value", Text = text });
            componentRoot.AddChild(privateScope);
            return componentRoot;
        }
        var registration = new CompiledComponentRegistration(key, defaults, parameters =>
        {
            factoryMaps.Add(parameters);
            return CreateComponentRoot($"{parameters["caption"]}|{parameters["hint"]}");
        });
        defaults["caption"] = "Changed after registration";
        defaults["hint"] = "Changed too";
        CompiledUiDescription decoded = RoundTrip(HtmlUiCompiler.Compile(source));
        var registry = CompiledUiRegistry.CreateDefault().RegisterComponent(registration);

        using (PreparedUi prepared = CompiledUiLoader.Prepare(decoded, registry: registry))
        {
            UiElement captionOnlyRoot = prepared.Instance.Find<UiElement>("caption-only")!;
            UiElement emptyValuesRoot = prepared.Instance.Find<UiElement>("empty-values")!;
            UiElement defaultValuesRoot = prepared.Instance.Find<UiElement>("default-values")!;
            Label captionOnly = captionOnlyRoot.Children.OfType<UiInstance>().Single().Find<Label>("value")!;
            Label emptyValues = emptyValuesRoot.Children.OfType<UiInstance>().Single().Find<Label>("value")!;
            Label defaultValues = defaultValuesRoot.Children.OfType<UiInstance>().Single().Find<Label>("value")!;
            Assert.That(captionOnly.Text, Is.EqualTo("First|Hint"));
            Assert.That(emptyValues.Text, Is.EqualTo("|"));
            Assert.That(defaultValues.Text, Is.EqualTo("Default|Hint"));
            Assert.That(captionOnly, Is.Not.SameAs(emptyValues));
            Assert.That(captionOnly, Is.Not.SameAs(defaultValues));
            Assert.That(emptyValues, Is.Not.SameAs(defaultValues));
            Assert.That(factoryMaps, Has.Count.EqualTo(3));
            Assert.That(factoryMaps[0], Is.Not.SameAs(factoryMaps[1]));
            Assert.That(factoryMaps[0], Is.EquivalentTo(new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["caption"] = "First", ["hint"] = "Hint"
            }));
            Assert.That(factoryMaps[1], Is.EquivalentTo(new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["caption"] = "", ["hint"] = ""
            }));
            Assert.That(factoryMaps[2], Is.EquivalentTo(new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["caption"] = "Default", ["hint"] = "Hint"
            }));
            Assert.Throws<NotSupportedException>(() => ((IDictionary<string, string>)factoryMaps[0])["caption"] = "mutated");
        }

        UiElement directFactoryResult = registration.Factory();
        try
        {
            Label directFactoryLabel = directFactoryResult.Children.OfType<UiInstance>().Single().Find<Label>("value")!;
            Assert.That(directFactoryLabel.Text, Is.EqualTo("Default|Hint"));
            Assert.That(factoryMaps, Has.Count.EqualTo(4));
            Assert.That(factoryMaps[3], Is.Not.SameAs(factoryMaps[0]));
            Assert.That(factoryMaps[3], Is.Not.SameAs(factoryMaps[1]));
            Assert.That(factoryMaps[3], Is.EquivalentTo(new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["caption"] = "Default", ["hint"] = "Hint"
            }));
        }
        finally { directFactoryResult.Dispose(); }
    }

    [Test]
    [TestCase(true)]
    [TestCase(false)]
    public void Compiled_component_unknown_parameter_names_its_reference_and_fails_before_factory_invocation(bool includeSourceMap)
    {
        const string key = "sample.caption";
        const string source = """
            <div>
              <div id="valid-first" gubb-component="sample.caption" caption="Valid"></div>
              <div id="invalid-second" gubb-component="sample.caption" caption="Also valid" undeclared="Rejected"></div>
            </div>
            """;
        int factoryCalls = 0;
        static UiElement CreateComponentRoot()
        {
            var componentRoot = new UiElement();
            var privateScope = new UiInstance();
            privateScope.AddChild(new Label { Id = "value", Text = "Unexpected" });
            componentRoot.AddChild(privateScope);
            return componentRoot;
        }
        var registration = new CompiledComponentRegistration(key,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["caption"] = "Default" },
            _ => { factoryCalls++; return CreateComponentRoot(); });
        CompiledUiDescription decoded = RoundTrip(HtmlUiCompiler.Compile(source, "component-parameters.html", includeSourceMap));
        var registry = CompiledUiRegistry.CreateDefault().RegisterComponent(registration);
        InvalidDataException error = Assert.Throws<InvalidDataException>(() => CompiledUiLoader.Prepare(decoded, registry: registry))!;

        Assert.That(error.Message, Does.Contain("undeclared"));
        Assert.That(error.Message, Does.Contain(key));
        Assert.That(error.Message, Does.Contain("invalid-second"));
        Assert.That(error.Message, Does.Contain("node 2"));
        Assert.That(error.Message, Does.Contain(includeSourceMap ? "component-parameters.html(" : "node 2"));
        Assert.That(factoryCalls, Is.Zero);
    }

    [Test]
    public void Compiled_component_missing_registration_names_its_reference_before_any_factory_runs()
    {
        const string source = "<div><div id=\"first\" gubb-component=\"sample.caption\"></div><div id=\"missing\" gubb-component=\"sample.unknown\"></div></div>";
        int factoryCalls = 0;
        var registration = new CompiledComponentRegistration("sample.caption", () =>
        {
            factoryCalls++;
            return new UiElement();
        });
        var registry = CompiledUiRegistry.CreateDefault().RegisterComponent(registration);
        CompiledUiDescription decoded = RoundTrip(HtmlUiCompiler.Compile(source, "component-registration.html"));

        InvalidDataException error = Assert.Throws<InvalidDataException>(() => CompiledUiLoader.Prepare(decoded, registry: registry))!;

        Assert.That(error.Message, Does.Contain("sample.unknown"));
        Assert.That(error.Message, Does.Contain("missing"));
        Assert.That(error.Message, Does.Contain("component-registration.html("));
        Assert.That(factoryCalls, Is.Zero);
    }

    [Test]
    public void Compiled_component_rejected_factory_result_names_its_reference()
    {
        UiElement? returned = null;
        Label? privateChild = null;
        CompiledUiDescription decoded = RoundTrip(HtmlUiCompiler.Compile(
            "<div><div id=\"invalid-return\" gubb-component=\"sample.caption\"></div></div>",
            "component-return.html"));
        var registry = CompiledUiRegistry.CreateDefault().RegisterComponent(
            new CompiledComponentRegistration("sample.caption", () =>
            {
                returned = new UiElement();
                privateChild = new Label { Id = "leaked-id" };
                returned.AddChild(privateChild);
                return returned;
            }));

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => CompiledUiLoader.Prepare(decoded, registry: registry))!;

        Assert.That(error.Message, Does.Contain("sample.caption"));
        Assert.That(error.Message, Does.Contain("invalid-return"));
        Assert.That(error.Message, Does.Contain("node 1"));
        Assert.That(error.Message, Does.Contain("component-return.html("));
        Assert.That(returned!.IsDisposed, Is.True);
        Assert.That(privateChild!.IsDisposed, Is.True);
    }

    [Test]
    public void Compiled_component_null_factory_result_names_its_reference()
    {
        CompiledUiDescription decoded = RoundTrip(HtmlUiCompiler.Compile(
            "<div><div id=\"null-return\" gubb-component=\"sample.caption\"></div></div>",
            "component-null.html"));
        var registry = CompiledUiRegistry.CreateDefault().RegisterComponent(
            new CompiledComponentRegistration("sample.caption", static () => null!));

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => CompiledUiLoader.Prepare(decoded, registry: registry))!;

        Assert.That(error.Message, Does.Contain("sample.caption"));
        Assert.That(error.Message, Does.Contain("null-return"));
        Assert.That(error.Message, Does.Contain("node 1"));
        Assert.That(error.Message, Does.Contain("component-null.html("));
        Assert.That(error.Message, Does.Contain("factory returned null"));
    }

    [Test]
    public void Compiled_component_uses_the_registry_supplied_for_preparation()
    {
        const string key = "sample.caption";
        const string source = "<div><div id=\"caption\" gubb-component=\"sample.caption\"></div></div>";
        static CompiledComponentRegistration Registration(string value) => new(key,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["caption"] = value }, parameters =>
            {
                var root = new UiElement();
                var scope = new UiInstance();
                scope.AddChild(new Label { Id = "value", Text = parameters["caption"] });
                root.AddChild(scope);
                return root;
            });

        CompiledUiDescription compiled = HtmlUiCompiler.Compile(source);
        var readRegistry = CompiledUiRegistry.CreateDefault().RegisterComponent(Registration("read"));
        using var bytes = new MemoryStream();
        CompiledUiCodec.Write(bytes, compiled, readRegistry);
        bytes.Position = 0;
        CompiledUiDescription decoded = CompiledUiCodec.Read(bytes, readRegistry);

        var prepareRegistry = CompiledUiRegistry.CreateDefault().RegisterComponent(Registration("prepared"));
        using PreparedUi prepared = CompiledUiLoader.Prepare(decoded, registry: prepareRegistry);

        UiElement component = prepared.Instance.Find<UiElement>("caption")!;
        Assert.That(component.Children.OfType<UiInstance>().Single().Find<Label>("value")!.Text, Is.EqualTo("prepared"));
    }

    [Test]
    public void Compiled_component_registration_accepts_parameter_name_and_default_count_boundaries()
    {
        string longestName = new('a', 128);
        var defaults = new Dictionary<string, string>(StringComparer.Ordinal) { [longestName] = "boundary" };
        for (int index = 0; index < 31; index++) defaults[$"p{index}"] = $"value-{index}";

        int observedCount = 0;
        string? observedBoundary = null;
        var accepted = new CompiledComponentRegistration("sample.bounds", defaults, parameters =>
        {
            observedCount = parameters.Count;
            observedBoundary = parameters[longestName];
            return new UiElement();
        });
        using (UiElement created = accepted.Factory()) { }
        Assert.That(observedCount, Is.EqualTo(32));
        Assert.That(observedBoundary, Is.EqualTo("boundary"));

        var overlongName = new Dictionary<string, string>(StringComparer.Ordinal) { [new string('a', 129)] = "x" };
        ArgumentException nameLengthError = Assert.Throws<ArgumentException>(() =>
            new CompiledComponentRegistration("sample.bounds", overlongName, _ => new UiElement()))!;
        Assert.That(nameLengthError.Message, Does.Contain("valid component parameter name"));

        var invalidGrammar = new Dictionary<string, string>(StringComparer.Ordinal) { ["Bad-name"] = "x" };
        ArgumentException grammarError = Assert.Throws<ArgumentException>(() =>
            new CompiledComponentRegistration("sample.bounds", invalidGrammar, _ => new UiElement()))!;
        Assert.That(grammarError.Message, Does.Contain("valid component parameter name"));

        defaults["p31"] = "too many";
        ArgumentException countError = Assert.Throws<ArgumentException>(() =>
            new CompiledComponentRegistration("sample.bounds", defaults, _ => new UiElement()))!;
        Assert.That(countError.Message, Does.Contain("at most 32 parameters"));
    }

    [Test]
    public void Compiled_component_parameter_values_accept_exact_utf8_limit_and_reject_overflow_or_invalid_utf16()
    {
        string acceptedValue = string.Create(349526, 0, static (characters, _) =>
        {
            for (int index = 0; index < 349525; index++) characters[index] = '€';
            characters[^1] = 'a';
        });
        Assert.That(Encoding.UTF8.GetByteCount(acceptedValue), Is.EqualTo(1024 * 1024));

        (int Length, char Last) observed = default;
        var accepted = new CompiledComponentRegistration("sample.bounds",
            new Dictionary<string, string>(StringComparer.Ordinal) { ["payload"] = acceptedValue }, parameters =>
            {
                string value = parameters["payload"];
                observed = (value.Length, value[^1]);
                return new UiElement();
            });
        using (UiElement created = accepted.Factory()) { }
        Assert.That(observed, Is.EqualTo((acceptedValue.Length, 'a')));

        string overLimitValue = acceptedValue + "b";
        ArgumentException sizeError = Assert.Throws<ArgumentException>(() =>
            new CompiledComponentRegistration("sample.bounds",
                new Dictionary<string, string>(StringComparer.Ordinal) { ["payload"] = overLimitValue }, _ => new UiElement()))!;
        Assert.That(sizeError.Message, Does.Contain("payload").And.Contain("compiled string limit"));

        ArgumentException utf16Error = Assert.Throws<ArgumentException>(() =>
            new CompiledComponentRegistration("sample.bounds",
                new Dictionary<string, string>(StringComparer.Ordinal) { ["payload"] = "bad\uD800value" }, _ => new UiElement()))!;
        Assert.That(utf16Error.Message, Does.Contain("payload").And.Contain("well-formed UTF-16"));
    }

    [Test]
    public void Authored_component_parameter_attributes_reject_duplicate_names_and_more_than_32_parameters()
    {
        const string duplicate = "<div><div id=\"duplicate\" gubb-component=\"sample.bounds\" name=\"first\" gubb-param-name=\"second\"></div></div>";
        HtmlCompilationException duplicateError = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(duplicate))!;
        Assert.That(duplicateError.Message, Does.Contain("repeated"));
        Assert.That(duplicateError.Message, Does.Contain("name"));

        string parameters = string.Join(" ", Enumerable.Range(0, 33).Select(index => $"p{index}=\"v\""));
        string excessive = $"<div><div id=\"excessive\" gubb-component=\"sample.bounds\" {parameters}></div></div>";
        HtmlCompilationException countError = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(excessive))!;
        Assert.That(countError.Message, Does.Contain("32"));
    }

    [TestCase("<div><gubb-time-picker id=\"time\" selected-time=\"9:30:00\"></gubb-time-picker></div>", "selected-time must use exact 24-hour HH:mm:ss form")]
    [TestCase("<div><gubb-colour-picker id=\"colour\" selected-colour=\"#abc\"></gubb-colour-picker></div>", "selected-colour must be exactly #RRGGBB")]
    [TestCase("<div><gubb-calendar id=\"calendar\" model='{&quot;displayMonth&quot;:&quot;2024-02-01&quot;,&quot;selectedDate&quot;:&quot;2024-02-30&quot;}'></gubb-calendar></div>", "Calendar selectedDate must be a canonical date or null")]
    public void InvalidPickerSelectionHasOneSpecificDiagnostic(string html, string diagnostic)
    {
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(html))!;
        Assert.That(error.Message, Does.Contain(diagnostic));
    }

    [Test]
    public void NestedSplitContainersAndScrollBarsRetainPaneOptionsAndExactViewportPairs()
    {
        const string html = """
            <div>
              <gubb-split-container id="outer" orientation="left-right" collapsed-pane="first"
                   preferred-first-size="320" first-pane-minimum="120"
                   second-pane-minimum="180" divider-thickness="9">
                <div id="first-pane">
                  <gubb-split-container id="inner" orientation="top-bottom"
                       preferred-first-size="90" first-pane-minimum="30"
                       second-pane-minimum="40" divider-thickness="6">
                    <div id="inner-top"><gubb-scroll-viewport id="vertical-viewport"><label id="vertical-content">Long vertical content</label></gubb-scroll-viewport></div>
                    <div id="inner-bottom"><gubb-scroll-viewport id="horizontal-viewport"><label id="horizontal-content">Long horizontal content</label></gubb-scroll-viewport></div>
                  </gubb-split-container>
                </div>
                <div id="second-pane">
                  <gubb-scroll-bar id="vertical-bar" viewport="vertical-viewport" orientation="vertical"></gubb-scroll-bar>
                  <gubb-scroll-bar id="horizontal-bar" viewport="horizontal-viewport" orientation="horizontal"></gubb-scroll-bar>
                </div>
              </gubb-split-container>
            </div>
            """;

        CompiledUiDescription compiled = RoundTrip(HtmlUiCompiler.Compile(html));
        CompiledNodeDefinition outer = Node(compiled, "outer");
        CompiledNodeDefinition inner = Node(compiled, "inner");
        Assert.That(outer.Kind, Is.EqualTo("splitcontainer"));
        Assert.That(inner.Kind, Is.EqualTo("splitcontainer"));
        Assert.That(outer.Content.OfType<CompiledContent.Node>().Select(child => compiled.Nodes[child.Index].Id),
            Is.EqualTo(new[] { "first-pane", "second-pane" }));
        Assert.That(StringProperty(outer, "orientation"), Is.EqualTo("left-right"));
        Assert.That(StringProperty(outer, "collapsed-pane"), Is.EqualTo("first"));
        Assert.That(NumberProperty(outer, "preferred-first-size"), Is.EqualTo(320));
        Assert.That(NumberProperty(outer, "first-pane-minimum"), Is.EqualTo(120));
        Assert.That(NumberProperty(outer, "second-pane-minimum"), Is.EqualTo(180));
        Assert.That(NumberProperty(outer, "divider-thickness"), Is.EqualTo(9));
        Assert.That(StringProperty(inner, "orientation"), Is.EqualTo("top-bottom"));
        Assert.That(NumberProperty(inner, "preferred-first-size"), Is.EqualTo(90));
        Assert.That(NumberProperty(inner, "divider-thickness"), Is.EqualTo(6));

        CompiledNodeDefinition verticalBar = Node(compiled, "vertical-bar");
        CompiledNodeDefinition horizontalBar = Node(compiled, "horizontal-bar");
        Assert.That(verticalBar.Kind, Is.EqualTo("scrollbar"));
        Assert.That(StringProperty(verticalBar, "viewport-id"), Is.EqualTo("vertical-viewport"));
        Assert.That(StringProperty(verticalBar, "orientation"), Is.EqualTo("vertical"));
        Assert.That(StringProperty(horizontalBar, "viewport-id"), Is.EqualTo("horizontal-viewport"));
        Assert.That(StringProperty(horizontalBar, "orientation"), Is.EqualTo("horizontal"));

        using PreparedUi prepared = CompiledUiLoader.Prepare(compiled);
        SplitContainer loadedOuter = prepared.Instance.Find<SplitContainer>("outer")!;
        SplitContainer loadedInner = prepared.Instance.Find<SplitContainer>("inner")!;
        ScrollViewport verticalViewport = prepared.Instance.Find<ScrollViewport>("vertical-viewport")!;
        ScrollViewport horizontalViewport = prepared.Instance.Find<ScrollViewport>("horizontal-viewport")!;
        Assert.That(loadedOuter.Orientation, Is.EqualTo(SplitOrientation.LeftRight));
        Assert.That(loadedOuter.CollapsedPane, Is.EqualTo(SplitPaneCollapse.First));
        Assert.That(prepared.Instance.Find<UiElement>("first-pane")!.Parent, Is.SameAs(loadedOuter.FirstPane));
        Assert.That(prepared.Instance.Find<UiElement>("second-pane")!.Parent, Is.SameAs(loadedOuter.SecondPane));
        Assert.That(loadedInner.CollapsedPane, Is.EqualTo(SplitPaneCollapse.None));
        Assert.That(loadedOuter.PreferredFirstSize, Is.EqualTo(320));
        Assert.That(loadedInner, Is.Not.Null);
        Assert.That(loadedInner.Orientation, Is.EqualTo(SplitOrientation.TopBottom));
        Assert.That(verticalViewport, Is.Not.Null);
        Assert.That(horizontalViewport, Is.Not.Null);
        Assert.That(prepared.Instance.Find<ScrollBar>("vertical-bar"), Is.Not.Null);
        Assert.That(prepared.Instance.Find<ScrollBar>("horizontal-bar"), Is.Not.Null);
    }

    [TestCase("<div><gubb-split-container id=\"split\" orientation=\"diagonal\"><div></div><div></div></gubb-split-container></div>", "orientation must be exactly \"left-right\" or \"top-bottom\"")]
    [TestCase("<div><gubb-split-container id=\"split\" collapsed-pane=\"other\"><div></div><div></div></gubb-split-container></div>", "collapsed-pane must be exactly")]
    [TestCase("<div><gubb-split-container id=\"split\"><div></div></gubb-split-container></div>", "A SplitContainer requires exactly two direct ordinary div panes")]
    [TestCase("<div><gubb-scroll-bar id=\"bar\" viewport=\"missing\" orientation=\"vertical\"></gubb-scroll-bar></div>", "must name a ScrollViewport in the same instance scope")]
    public void InvalidSplitOrScrollBarLinkReportsItsSpecificDiagnostic(string html, string diagnostic)
    {
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(html))!;
        Assert.That(error.Message, Does.Contain(diagnostic));
    }

    [Test]
    public void DetailsSummaryAndFieldsetLegendBecomeControlsWithDefaultAndAuthoredLayout()
    {
        const string html = """
            <style>
              fieldset.authored { display: none; }
            </style>
            <div>
              <details id="details" open><summary>Advanced details</summary><label id="details-body">Details body</label></details>
              <fieldset id="fieldset"><legend>Account settings</legend><label id="fieldset-body">Fieldset body</label></fieldset>
              <fieldset id="authored-fieldset" class="authored"><legend>Custom layout</legend></fieldset>
              <gubb-group-box id="marked-group" caption="Marked group"><label id="marked-body">Marked body</label></gubb-group-box>
              <gubb-expander id="marked-expander" caption="Marked expander" is-expanded="false"><label id="marked-details">Marked details</label></gubb-expander>
            </div>
            """;

        CompiledUiDescription compiled = RoundTrip(HtmlUiCompiler.Compile(html));
        Assert.That(Node(compiled, "details").Kind, Is.EqualTo("expander"));
        Assert.That(StringProperty(Node(compiled, "details"), "caption"), Is.EqualTo("Advanced details"));
        Assert.That(BoolProperty(Node(compiled, "details"), "is-expanded"), Is.True);
        Assert.That(Node(compiled, "fieldset").Kind, Is.EqualTo("groupbox"));
        Assert.That(StringProperty(Node(compiled, "fieldset"), "caption"), Is.EqualTo("Account settings"));
        Assert.That(StringProperty(Node(compiled, "marked-group"), "caption"), Is.EqualTo("Marked group"));
        Assert.That(StringProperty(Node(compiled, "marked-expander"), "caption"), Is.EqualTo("Marked expander"));
        Assert.That(BoolProperty(Node(compiled, "marked-expander"), "is-expanded"), Is.False);

        using PreparedUi prepared = CompiledUiLoader.Prepare(compiled);
        using var root = new UiRoot();
        root.AddChild(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);
        new StyleResolver().Update(root);

        Expander expander = prepared.Instance.Find<Expander>("details")!;
        GroupBox fieldset = prepared.Instance.Find<GroupBox>("fieldset")!;
        GroupBox authoredFieldset = prepared.Instance.Find<GroupBox>("authored-fieldset")!;
        Assert.That(expander.Caption, Is.EqualTo("Advanced details"));
        Assert.That(expander.IsExpanded, Is.True);
        Assert.That(expander.Content.Children.OfType<Label>().Single().Text, Is.EqualTo("Details body"));
        Assert.That(fieldset.Caption, Is.EqualTo("Account settings"));
        Assert.That(fieldset.Content.Children.OfType<Label>().Single().Text, Is.EqualTo("Fieldset body"));
        Assert.That(fieldset.TryGetEffectiveStyle(LayoutProperties.Display, out EffectiveStyle<LayoutDisplay> defaultDisplay), Is.True);
        Assert.That(defaultDisplay.Value, Is.EqualTo(LayoutDisplay.Block));
        Assert.That(authoredFieldset.TryGetEffectiveStyle(LayoutProperties.Display, out EffectiveStyle<LayoutDisplay> authoredDisplay), Is.True);
        Assert.That(authoredDisplay.Value, Is.EqualTo(LayoutDisplay.None));
    }

    [TestCase("<div><details id=\"details\"><label>Missing summary</label></details></div>", "A <details> requires one leading <summary>")]
    [TestCase("<div><fieldset id=\"group\"><legend><b>Not plain text</b></legend></fieldset></div>", "A <legend> can contain only plain text.")]
    public void InvalidDetailsOrLegendStructureReportsItsSingleDefect(string html, string diagnostic)
    {
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(html))!;
        Assert.That(error.Message, Does.Contain(diagnostic));
    }

    [Test]
    public void LeadingButtonAndLabelPngIconsSurviveCompilationCodecAndRetainedLoad()
    {
        string html = $"<div><button id=\"save\" type=\"button\"><img src=\"data:image/png;base64,{OnePixelPng}\" alt=\"\">Save</button><label id=\"caption\"><img src=\"data:image/png;base64,{OnePixelPng}\" alt=\"\">Caption</label></div>";

        CompiledUiDescription compiled = RoundTrip(HtmlUiCompiler.Compile(html));
        Assert.That(StringProperty(Node(compiled, "save"), "icon-png"), Is.EqualTo(OnePixelPng));
        Assert.That(StringProperty(Node(compiled, "caption"), "icon-png"), Is.EqualTo(OnePixelPng));
        using PreparedUi prepared = CompiledUiLoader.Prepare(compiled);
        Button button = prepared.Instance.Find<Button>("save")!;
        Label label = prepared.Instance.Find<Label>("caption")!;
        Assert.That(button.Caption, Is.EqualTo("Save"));
        Assert.That(button.Icon, Is.Not.Null);
        Assert.That(label.Text, Is.EqualTo("Caption"));
        Assert.That(label.Icon, Is.Not.Null);
    }

    [Test]
    public void AuthoredNaturalColumnMatchesEquivalentCSharpTreeAcrossWidthAndFontChanges()
    {
        const string html = """
            <style>
              #form { display: flex; flex-direction: column; width: 100%; }
              #fields { display: flex; flex-direction: column; flex-grow: 0; flex-shrink: 0; flex-basis: auto; white-space: nowrap; }
              #first { display: block; height: 1.5em; flex-shrink: 0; }
              #second { display: block; height: 2.4em; flex-shrink: 0; }
            </style>
            <div id="form"><div id="fields"><div id="first"></div><div id="second"></div></div></div>
            """;
        using PreparedUi authored = CompiledUiLoader.Prepare(RoundTrip(HtmlUiCompiler.Compile(html, "natural-field-column.html")));
        using var authoredRoot = new UiRoot();
        authoredRoot.AddChild(authored.Instance);
        authoredRoot.SetStyleSheets([authored.StyleSheet]);
        UiElement authoredForm = authored.Instance.Find<UiElement>("form")!;
        UiElement authoredFields = authored.Instance.Find<UiElement>("fields")!;
        UiElement authoredFirst = authored.Instance.Find<UiElement>("first")!;
        UiElement authoredSecond = authored.Instance.Find<UiElement>("second")!;

        using var csharpRoot = new UiRoot();
        var csharpForm = new UiElement { Id = "form" };
        csharpForm.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        csharpForm.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        csharpForm.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
        var csharpFields = new UiElement { Id = "fields" };
        csharpFields.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        csharpFields.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        csharpFields.LocalStyle.Set(LayoutProperties.FlexGrow, 0d);
        csharpFields.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        csharpFields.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Auto);
        csharpFields.LocalStyle.Set(StyleProperties.WhiteSpace, WhiteSpaceMode.NoWrap);
        var csharpFirst = NaturalField("first", 1.5);
        var csharpSecond = NaturalField("second", 2.4);
        csharpRoot.AddChild(csharpForm);
        csharpForm.AddChild(csharpFields);
        csharpFields.AddChild(csharpFirst);
        csharpFields.AddChild(csharpSecond);

        static UiElement NaturalField(string id, double emHeight)
        {
            var field = new UiElement { Id = id };
            field.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            field.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Em(emHeight));
            field.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
            return field;
        }

        static (LayoutBox Fields, LayoutBox First, LayoutBox Second) Place(UiRoot root, UiElement form,
            UiElement fields, UiElement first, UiElement second, double width, double fontSize)
        {
            form.LocalStyle.Set(StyleProperties.FontSize, fontSize);
            new StyleResolver().Update(root);
            BlockLayoutResult layout = BlockLayout.Calculate(root, new LogicalBounds(0, 0, width, 200));
            Assert.That(layout.TryGetBounds(fields, out LayoutBox fieldsBox), Is.True);
            Assert.That(layout.TryGetBounds(first, out LayoutBox firstBox), Is.True);
            Assert.That(layout.TryGetBounds(second, out LayoutBox secondBox), Is.True);
            return (fieldsBox, firstBox, secondBox);
        }

        foreach ((double Width, double FontSize) sample in new[] { (120d, 10d), (60d, 10d), (60d, 16d) })
        {
            var authoredLayout = Place(authoredRoot, authoredForm, authoredFields, authoredFirst, authoredSecond,
                sample.Width, sample.FontSize);
            var csharpLayout = Place(csharpRoot, csharpForm, csharpFields, csharpFirst, csharpSecond,
                sample.Width, sample.FontSize);
            double expectedHeight = (1.5 + 2.4) * sample.FontSize;

            Assert.That(authoredLayout.Fields.BorderBox.Width, Is.EqualTo(sample.Width).Within(0.0001));
            Assert.That(authoredLayout.Fields.BorderBox.Height, Is.EqualTo(expectedHeight).Within(0.0001));
            Assert.That(authoredLayout.First.BorderBox.Height, Is.EqualTo(1.5 * sample.FontSize).Within(0.0001));
            Assert.That(authoredLayout.Second.BorderBox.Y - authoredLayout.Fields.BorderBox.Y,
                Is.EqualTo(1.5 * sample.FontSize).Within(0.0001));
            Assert.That(csharpLayout.Fields.BorderBox, Is.EqualTo(authoredLayout.Fields.BorderBox));
            Assert.That(csharpLayout.First.BorderBox, Is.EqualTo(authoredLayout.First.BorderBox));
            Assert.That(csharpLayout.Second.BorderBox, Is.EqualTo(authoredLayout.Second.BorderBox));
        }
    }

    [Test]
    public void AuthoredLabelOverflowDeclarationsRoundTripResolveAndRestoreAfterLocalClear()
    {
        const string html = """
            <style>
              #group { text-overflow: ellipsis; }
              #caption { white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
            </style>
            <div id="group">
              <label id="caption">alpha beta</label>
              <label id="ordinary">one two</label>
            </div>
            """;
        CompiledUiDescription decoded = RoundTrip(HtmlUiCompiler.Compile(html, "label-overflow.html"));
        using PreparedUi prepared = CompiledUiLoader.Prepare(decoded);
        using var root = new UiRoot();
        root.AddChild(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);
        var resolver = new StyleResolver();
        resolver.Update(root);

        Label caption = prepared.Instance.Find<Label>("caption")!;
        Label ordinary = prepared.Instance.Find<Label>("ordinary")!;
        Assert.That(caption.Text, Is.EqualTo("alpha beta"));
        Assert.That(ordinary.Text, Is.EqualTo("one two"));
        Assert.That(resolver.GetEffective(caption, StyleProperties.WhiteSpace), Is.EqualTo(WhiteSpaceMode.NoWrap));
        Assert.That(resolver.GetEffective(caption, LayoutProperties.OverflowX), Is.EqualTo(OverflowMode.Hidden));
        Assert.That(resolver.GetEffective(caption, LayoutProperties.OverflowY), Is.EqualTo(OverflowMode.Hidden));
        Assert.That(resolver.GetEffective(caption, StyleProperties.TextOverflow), Is.EqualTo(TextOverflowMode.Ellipsis));

        Assert.That(resolver.GetEffective(ordinary, StyleProperties.WhiteSpace), Is.EqualTo(WhiteSpaceMode.Normal));
        Assert.That(resolver.GetEffective(ordinary, LayoutProperties.OverflowX), Is.EqualTo(OverflowMode.Visible));
        Assert.That(resolver.GetEffective(ordinary, LayoutProperties.OverflowY), Is.EqualTo(OverflowMode.Visible));
        Assert.That(resolver.GetEffective(ordinary, StyleProperties.TextOverflow), Is.EqualTo(TextOverflowMode.Clip),
            "The group text-overflow declaration is not inherited by its sibling Label.");

        caption.LocalStyle.Set(StyleProperties.TextOverflow, TextOverflowMode.Clip);
        resolver.Update(root);
        Assert.That(resolver.GetEffective(caption, StyleProperties.TextOverflow), Is.EqualTo(TextOverflowMode.Clip));
        Assert.That(caption.LocalStyle.Clear(StyleProperties.TextOverflow), Is.True);
        resolver.Update(root);
        Assert.That(resolver.GetEffective(caption, StyleProperties.TextOverflow), Is.EqualTo(TextOverflowMode.Ellipsis));
        Assert.That(caption.Text, Is.EqualTo("alpha beta"));
    }

    [Test]
    public void ButtonIconRequiresAnExplicitButtonTypeBeforeCompiledLoading()
    {
        string html = $"<div><button id=\"save\"><img src=\"data:image/png;base64,{OnePixelPng}\">Save</button></div>";

        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(html))!;

        Assert.That(error.Message, Does.Contain("A Button icon requires an ordinary <button type=\"button\">"));
    }
}
