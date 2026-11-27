using System.Text.Json;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Styling;
using Gubb.Html;
using Gubb.Ui;
using NUnit.Framework;
using static Gubb.Html.Conformance.AuthoredHtmlLoweringAssertions;

namespace Gubb.Html.Conformance;

[TestFixture]
public sealed class RetainedPickerAndLayoutConformanceTests
{
    private const string OnePixelPng = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+/sXcAAAAASUVORK5CYII=";

    [Test]
    public void AuthoredPickerSelectionsRoundTripIntoTypedRetainedControls()
    {
        const string html = """
            <div>
              <div id="time" data-gubb-timepicker="true" data-gubb-selected-time="09:30:45"></div>
              <div id="colour" data-gubb-colourpicker="true" data-gubb-selected-colour="#ABCDEF"></div>
              <div id="calendar" data-gubb-calendar="true" data-gubb-calendar-model='{"displayMonth":"2024-02-01","selectedDate":"2024-02-29"}'></div>
              <div id="empty-calendar" data-gubb-calendar="true" data-gubb-calendar-model='{"displayMonth":"2024-03-01","selectedDate":null}'></div>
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

    [TestCase("<div><div id=\"time\" data-gubb-timepicker=\"true\" data-gubb-selected-time=\"9:30:00\"></div></div>", "data-gubb-selected-time must use exact 24-hour HH:mm:ss form")]
    [TestCase("<div><div id=\"colour\" data-gubb-colourpicker=\"true\" data-gubb-selected-colour=\"#abc\"></div></div>", "data-gubb-selected-colour must be exactly #RRGGBB")]
    [TestCase("<div><div id=\"calendar\" data-gubb-calendar=\"true\" data-gubb-calendar-model='{&quot;displayMonth&quot;:&quot;2024-02-01&quot;,&quot;selectedDate&quot;:&quot;2024-02-30&quot;}'></div></div>", "Calendar selectedDate must be a canonical date or null")]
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
              <div id="outer" data-gubb-splitcontainer="true" data-gubb-orientation="left-right"
                   data-gubb-preferred-first-size="320" data-gubb-first-pane-minimum="120"
                   data-gubb-second-pane-minimum="180" data-gubb-divider-thickness="9">
                <div id="first-pane">
                  <div id="inner" data-gubb-splitcontainer="true" data-gubb-orientation="top-bottom"
                       data-gubb-preferred-first-size="90" data-gubb-first-pane-minimum="30"
                       data-gubb-second-pane-minimum="40" data-gubb-divider-thickness="6">
                    <div id="inner-top"><div id="vertical-viewport" data-gubb-scrollviewport="true"><label id="vertical-content">Long vertical content</label></div></div>
                    <div id="inner-bottom"><div id="horizontal-viewport" data-gubb-scrollviewport="true"><label id="horizontal-content">Long horizontal content</label></div></div>
                  </div>
                </div>
                <div id="second-pane">
                  <div id="vertical-bar" data-gubb-scrollbar="true" data-gubb-viewport="vertical-viewport" data-gubb-orientation="vertical"></div>
                  <div id="horizontal-bar" data-gubb-scrollbar="true" data-gubb-viewport="horizontal-viewport" data-gubb-orientation="horizontal"></div>
                </div>
              </div>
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
        Assert.That(loadedOuter.PreferredFirstSize, Is.EqualTo(320));
        Assert.That(loadedInner, Is.Not.Null);
        Assert.That(loadedInner.Orientation, Is.EqualTo(SplitOrientation.TopBottom));
        Assert.That(verticalViewport, Is.Not.Null);
        Assert.That(horizontalViewport, Is.Not.Null);
        Assert.That(prepared.Instance.Find<ScrollBar>("vertical-bar"), Is.Not.Null);
        Assert.That(prepared.Instance.Find<ScrollBar>("horizontal-bar"), Is.Not.Null);
    }

    [TestCase("<div><div id=\"split\" data-gubb-splitcontainer=\"true\" data-gubb-orientation=\"diagonal\"><div></div><div></div></div></div>", "data-gubb-orientation must be exactly \"left-right\" or \"top-bottom\"")]
    [TestCase("<div><div id=\"split\" data-gubb-splitcontainer=\"true\"><div></div></div></div>", "A SplitContainer requires exactly two direct ordinary div panes")]
    [TestCase("<div><div id=\"bar\" data-gubb-scrollbar=\"true\" data-gubb-viewport=\"missing\" data-gubb-orientation=\"vertical\"></div></div>", "must name a ScrollViewport in the same instance scope")]
    public void InvalidSplitOrScrollBarLinkReportsItsSpecificDiagnostic(string html, string diagnostic)
    {
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(html))!;
        Assert.That(error.Message, Does.Contain(diagnostic));
    }

    [Test]
    public void DetailsSummaryAndFieldsetLegendBecomeExpanderAndGroupBoxCaptions()
    {
        const string html = """
            <div>
              <details id="details" open><summary>Advanced details</summary><label id="details-body">Details body</label></details>
              <fieldset id="fieldset"><legend>Account settings</legend><label id="fieldset-body">Fieldset body</label></fieldset>
              <div id="marked-group" data-gubb-groupbox="true" data-gubb-caption="Marked group"><label id="marked-body">Marked body</label></div>
              <div id="marked-expander" data-gubb-expander="true" data-gubb-caption="Marked expander" data-gubb-is-expanded="false"><label id="marked-details">Marked details</label></div>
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
        Expander expander = prepared.Instance.Find<Expander>("details")!;
        GroupBox fieldset = prepared.Instance.Find<GroupBox>("fieldset")!;
        Assert.That(expander.Caption, Is.EqualTo("Advanced details"));
        Assert.That(expander.IsExpanded, Is.True);
        Assert.That(expander.Content.Children.OfType<Label>().Single().Text, Is.EqualTo("Details body"));
        Assert.That(fieldset.Caption, Is.EqualTo("Account settings"));
        Assert.That(fieldset.Content.Children.OfType<Label>().Single().Text, Is.EqualTo("Fieldset body"));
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
    public void ButtonIconRequiresAnExplicitButtonTypeBeforeCompiledLoading()
    {
        string html = $"<div><button id=\"save\"><img src=\"data:image/png;base64,{OnePixelPng}\">Save</button></div>";

        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(html))!;

        Assert.That(error.Message, Does.Contain("A Button icon requires an ordinary <button type=\"button\">"));
    }
}
