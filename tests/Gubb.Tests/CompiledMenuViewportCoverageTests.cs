using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class CompiledMenuViewportCoverageTests
{
    [TestCase(100, 50, true)]
    [TestCase(200, 100, true)]
    [TestCase(200, 101, false)]
    [TestCase(299, 40, false)]
    [TestCase(300, 40, true)]
    [TestCase(300, 41, false)]
    public void Codec_loaded_viewport_alternatives_resolve_inclusively(double width, double height, bool matches)
    {
        CompiledUiDescription description = ViewportDescription();
        CompiledUiDescription roundTrip = RoundTrip(description);
        using PreparedUi prepared = CompiledUiLoader.Prepare(roundTrip);
        var root = new UiRoot();
        root.AddChild(prepared.Instance);
        root.SetStyleSheets([CompiledUiLoader.LoadStyleSheet(roundTrip)]);
        UiElement target = UiNode.EnumerateAllElements(root).Single(element => element.Id == "target");

        var resolver = new StyleResolver();
        Assert.That(resolver.Update(root, width, height), Is.True);
        Assert.That(resolver.GetEffective(target, LayoutProperties.Width),
            Is.EqualTo(LayoutLength.Pixels(matches ? 77 : 33)));
    }

    [Test]
    public void Codec_loaded_authored_menu_retains_nested_actions_separator_and_disabled_header()
    {
        string menuJson = EquivalentMenuJson();
        var description = MenuDescription(menuJson);
        CompiledUiDescription roundTrip = RoundTrip(description);

        using PreparedUi prepared = CompiledUiLoader.Prepare(roundTrip);
        Assert.That(prepared.AuthoredMenus, Has.Count.EqualTo(1));
        AuthoredMenuBinding binding = prepared.AuthoredMenus[0];
        Assert.That(binding.Header.IsEnabled, Is.False);
        Assert.That(binding.Model.BarLabel, Is.EqualTo("Application commands"));
        Assert.That(binding.Model.BarLabelledBy, Is.EqualTo("file"));
        AuthoredMenuHeader header = binding.Model.Headers.Single();
        Assert.That((header.Id, header.Label, header.PopupLabel, header.PopupHidden),
            Is.EqualTo(("file", "File", "File commands", false)));
        Assert.That(header.Items[0], Is.TypeOf<AuthoredMenuAction>());
        Assert.That((((AuthoredMenuAction)header.Items[0]).Label, ((AuthoredMenuAction)header.Items[0]).CommandKey),
            Is.EqualTo(("Open", "file.open")));
        Assert.That(header.Items[1], Is.TypeOf<AuthoredMenuSeparator>());
        Assert.That(header.Items[2], Is.TypeOf<AuthoredMenuSubmenu>());
        var submenu = (AuthoredMenuSubmenu)header.Items[2];
        Assert.That((submenu.Label, submenu.AriaLabel, submenu.Hidden), Is.EqualTo(("Recent", "Recent files", true)));
        Assert.That((AuthoredMenuAction)submenu.Items.Single(), Is.EqualTo(new AuthoredMenuAction("Report", "file.open-recent")));
    }

    [Test]
    public void Authored_menu_reader_accepts_equivalent_json_and_writer_stays_canonical()
    {
        const string json = """
            { "headers" : [ { "items" : [ { "command":"file.open", "label":"Op\u0065n", "type":"action" } ],
              "popupHidden":true, "popupLabel":null, "label":"File", "id":"file" } ],
              "barLabelledBy":null, "barLabel":"Commands" }
            """;

        AuthoredMenuModel parsed = AuthoredMenuModel.Parse(json);
        var expected = new AuthoredMenuModel(
            [new AuthoredMenuHeader("file", "File", [new AuthoredMenuAction("Open", "file.open")])], "Commands");

        Assert.That(parsed.ToCanonicalJson(), Is.EqualTo(expected.ToCanonicalJson()));
    }

    [TestCase("missing", "missing menu field")]
    [TestCase("duplicate", "duplicate menu field")]
    [TestCase("extra", "extra menu field")]
    [TestCase("wrong-type", "wrong menu field type")]
    public void Authored_menu_reader_rejects_invalid_root_fields(string defect, string reason)
    {
        string json = ValidMenuJson();
        json = defect switch
        {
            "missing" => json.Replace("\"barLabel\":null,", string.Empty, StringComparison.Ordinal),
            "duplicate" => json.Replace("\"barLabel\":null,", "\"barLabel\":null,\"barLabel\":null,", StringComparison.Ordinal),
            "extra" => json[..^1] + ",\"extra\":true}",
            "wrong-type" => json.Replace("\"barLabel\":null", "\"barLabel\":7", StringComparison.Ordinal),
            _ => throw new ArgumentOutOfRangeException(nameof(defect))
        };

        Assert.That(() => AuthoredMenuModel.Parse(json), Throws.TypeOf<InvalidDataException>(), reason);
    }

    [Test]
    public void Authored_menu_reader_keeps_the_incoming_byte_limit()
    {
        string validMenu = EquivalentMenuJson().Replace("\"label\":\"Report\"", "\"label\":\"Café\"", StringComparison.Ordinal);
        string atLimit = validMenu + new string(' ', AuthoredMenuModel.MaximumBytes -
            System.Text.Encoding.UTF8.GetByteCount(validMenu));
        string overLimit = atLimit + " ";

        Assert.That(System.Text.Encoding.UTF8.GetByteCount(atLimit), Is.EqualTo(AuthoredMenuModel.MaximumBytes));
        Assert.That(atLimit.Length, Is.LessThan(AuthoredMenuModel.MaximumBytes));
        Assert.That(AuthoredMenuModel.IsBoundedJsonString(atLimit), Is.True);
        AuthoredMenuModel parsed = AuthoredMenuModel.Parse(atLimit);
        Assert.That(parsed.Headers, Has.Count.EqualTo(1));
        Assert.That(parsed.Headers.Single().Items.OfType<AuthoredMenuSubmenu>().Single().Items
            .OfType<AuthoredMenuAction>().Single().Label, Is.EqualTo("Café"));
        CompiledUiDescription roundTrip = RoundTrip(MenuDescription(atLimit));
        using (PreparedUi prepared = CompiledUiLoader.Prepare(roundTrip))
            Assert.That(prepared.AuthoredMenus, Has.Count.EqualTo(1));

        Assert.That(System.Text.Encoding.UTF8.GetByteCount(overLimit), Is.EqualTo(AuthoredMenuModel.MaximumBytes + 1));
        Assert.That(overLimit.Length, Is.EqualTo(AuthoredMenuModel.MaximumBytes));
        Assert.That(AuthoredMenuModel.IsBoundedJsonString(overLimit), Is.False);
        Assert.That(() => AuthoredMenuModel.Parse(overLimit), Throws.TypeOf<InvalidDataException>());
        Assert.That(() => RoundTrip(MenuDescription(overLimit)), Throws.TypeOf<InvalidDataException>());
    }

    private static string ValidMenuJson() => """
        {"barLabel":null,"barLabelledBy":null,"headers":[{"id":"file","label":"File","popupLabel":null,
        "popupHidden":true,"items":[{"type":"action","label":"Open","command":"file.open"}]}]}
        """.Trim();

    [TestCase("depth")]
    [TestCase("separator-only")]
    [TestCase("invalid-command")]
    public void Codec_rejects_invalid_authored_menu_action_shapes_with_specific_reason(string defect)
    {
        string json = defect switch
        {
            "depth" => "{\"barLabel\":null,\"barLabelledBy\":null,\"headers\":[{\"id\":\"file\",\"label\":\"File\",\"popupLabel\":null,\"popupHidden\":true,\"items\":[{\"type\":\"submenu\",\"label\":\"More\",\"ariaLabel\":null,\"hidden\":true,\"items\":[{\"type\":\"submenu\",\"label\":\"Too deep\",\"ariaLabel\":null,\"hidden\":true,\"items\":[{\"type\":\"action\",\"label\":\"Open\",\"command\":\"file.open\"}]}]}]}]}",
            "separator-only" => "{\"barLabel\":null,\"barLabelledBy\":null,\"headers\":[{\"id\":\"file\",\"label\":\"File\",\"popupLabel\":null,\"popupHidden\":true,\"items\":[{\"type\":\"separator\"}]}]}",
            _ => "{\"barLabel\":null,\"barLabelledBy\":null,\"headers\":[{\"id\":\"file\",\"label\":\"File\",\"popupLabel\":null,\"popupHidden\":true,\"items\":[{\"type\":\"action\",\"label\":\"Open\",\"command\":\"bad command\"}]}]}"
        };
        var description = MenuDescription(json);

        InvalidDataException error = Assert.Throws<InvalidDataException>(() => CompiledUiCodec.Write(Stream.Null, description))!;
        string expected = defect switch
        {
            "depth" => "one level deep",
            "separator-only" => "at least one action",
            _ => "command key is invalid"
        };
        Assert.That(error.Message, Does.Contain(expected));
    }

    [Test]
    public void Compiled_calendar_round_trip_loads_display_month_and_selected_date()
    {
        var description = new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", tag: "form", content: [CompiledContent.Child(1), CompiledContent.Child(2)]),
            new CompiledNodeDefinition("calendar", id: "calendar", tag: "div",
                properties: [new CompiledPropertyValue("model", CompiledValue.From(
                    "{\"displayMonth\":\"2025-03-01\",\"selectedDate\":\"2025-03-07\"}"))]),
            new CompiledNodeDefinition("calendar", id: "february", tag: "div",
                properties: [new CompiledPropertyValue("model", CompiledValue.From(
                    "{\"displayMonth\":\"2025-02-01\",\"selectedDate\":\"2025-01-31\"}"))])
        ]);

        using PreparedUi prepared = CompiledUiLoader.Prepare(RoundTrip(description));
        Calendar calendar = prepared.Instance.Find<Calendar>("calendar")!;
        Assert.That(calendar.DisplayMonth, Is.EqualTo(new DateOnly(2025, 3, 1)));
        Assert.That(calendar.SelectedDate, Is.EqualTo(new DateOnly(2025, 3, 7)));
        Assert.That(calendar.CandidateDate, Is.EqualTo(calendar.SelectedDate));

        Calendar february = prepared.Instance.Find<Calendar>("february")!;
        Assert.That(february.DisplayMonth, Is.EqualTo(new DateOnly(2025, 2, 1)));
        Assert.That(february.SelectedDate, Is.EqualTo(new DateOnly(2025, 1, 31)));
        Assert.That(february.CandidateDate, Is.EqualTo(new DateOnly(2025, 2, 28)));
        Assert.That(february.TryGetCandidateDay(out Button? candidate), Is.True);
        Assert.That(candidate!.IsTabStop, Is.True);
        Assert.That(candidate.Classes, Does.Not.Contain("calendar-day-selected"));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void Compiled_calendar_factory_loads_selected_or_unselected_state_and_resolves_flex_roles(bool hasSelection)
    {
        CompiledUiDescription roundTrip = RoundTrip(CalendarDescription(hasSelection));
        using PreparedUi prepared = CompiledUiLoader.Prepare(roundTrip);
        using var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        root.AddChild(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);

        Calendar calendar = UiNode.EnumerateAllElements(root).OfType<Calendar>().Single();
        DateOnly selectedDate = new(2025, 3, 7);
        Assert.That(calendar.DisplayMonth, Is.EqualTo(new DateOnly(2025, 3, 1)));
        Assert.That(calendar.SelectedDate, Is.EqualTo(hasSelection ? selectedDate : null));
        Assert.That(calendar.CandidateDate, Is.EqualTo(hasSelection ? selectedDate : calendar.DisplayMonth));
        Assert.That(calendar.TryGetVisibleDay(selectedDate, out Button? selectedDay), Is.True);
        Assert.That(selectedDay!.Classes.Contains("calendar-day-selected"), Is.EqualTo(hasSelection));
        Assert.That(calendar.TryGetVisibleDay(new DateOnly(2025, 3, 8), out Button? neighborDay), Is.True);
        Assert.That(neighborDay!.Classes, Does.Not.Contain("calendar-day-selected"));

        var header = (UiElement)calendar.InternalChildren[0];
        Button previous = (Button)header.InternalChildren[0];
        UiElement monthLabel = (UiElement)header.InternalChildren[1];
        Button next = (Button)header.InternalChildren[2];
        var resolver = new StyleResolver();
        Assert.That(resolver.Update(root), Is.True);

        Assert.That(resolver.GetEffective(monthLabel, LayoutProperties.FlexGrow), Is.EqualTo(3d));
        Assert.That(resolver.GetEffective(previous, LayoutProperties.FlexGrow), Is.EqualTo(1d));
        Assert.That(resolver.GetEffective(next, LayoutProperties.FlexGrow), Is.EqualTo(1d));
    }

    [Test]
    public void Compiled_calendar_factory_keeps_month_label_flex_growth()
    {
        CompiledUiDescription roundTrip = RoundTrip(CalendarDescription());
        Calendar? candidate = null;
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault();
        registry.Kinds["calendar"] = new CompiledUiRegistry.KindDefinition(() =>
        {
            candidate = new Calendar(new DateOnly(2025, 3, 1));
            var header = (UiElement)candidate.InternalChildren[0];
            ((UiElement)header.InternalChildren[1]).LocalStyle.Set(LayoutProperties.FlexGrow, 3d);
            return candidate;
        }, static element => element is Calendar);

        using PreparedUi prepared = CompiledUiLoader.Prepare(roundTrip, registry: registry);
        using var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        root.AddChild(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);

        Calendar loaded = UiNode.EnumerateAllElements(root).OfType<Calendar>().Single();
        Assert.That(loaded.DisplayMonth, Is.EqualTo(new DateOnly(2025, 3, 1)));
        DateOnly authoredDate = new(2025, 3, 7);
        Assert.That(loaded.SelectedDate, Is.EqualTo(authoredDate));
        Assert.That(loaded.TryGetVisibleDay(authoredDate, out Button? selectedDay), Is.True);
        Assert.That(selectedDay!.Classes, Does.Contain("calendar-day-selected"));
        var resolver = new StyleResolver();
        Assert.That(resolver.Update(root), Is.True);
        Assert.That(resolver.GetEffective((UiElement)loaded.InternalChildren[0].InternalChildren[1], LayoutProperties.FlexGrow), Is.EqualTo(3d));
        Assert.That(candidate, Is.Not.Null);
        Assert.That(candidate!.IsDisposed, Is.False);
    }

    [Test]
    public void Codec_rejects_calendar_model_with_non_first_display_month()
    {
        var description = new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", tag: "form", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("calendar", id: "calendar", tag: "div",
                properties: [new CompiledPropertyValue("model", CompiledValue.From(
                    "{\"displayMonth\":\"2025-03-07\",\"selectedDate\":null}"))])
        ]);

        InvalidDataException error = Assert.Throws<InvalidDataException>(() => CompiledUiCodec.Write(Stream.Null, description))!;
        Assert.That(error.Message, Does.Contain("one valid model String"));
    }

    private static CompiledUiDescription ViewportDescription()
    {
        var baseRule = new CompiledStyleRule(Selector.Parse(".target"),
            [new CompiledStyleValue("width", StyleKeyword.Value, CompiledValue.From(LayoutLength.Pixels(33)))]);
        var conditional = CompiledStyleRule.ForViewport(Selector.Parse(".target"),
            [new CompiledStyleValue("width", StyleKeyword.Value, CompiledValue.From(LayoutLength.Pixels(77)))],
            [new ViewportRange(minWidth: 100, maxWidth: 200, minHeight: 50, maxHeight: 100),
             new ViewportRange(minWidth: 300, maxHeight: 40)], ".target");
        return new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", tag: "div", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("element", id: "target", tag: "div", classes: ["target"])
        ], [baseRule, conditional]);
    }

    private static CompiledUiDescription MenuDescription(string menuJson) => new(
    [
        new CompiledNodeDefinition("element", id: "app", tag: "form", content: [CompiledContent.Child(1)]),
        new CompiledNodeDefinition("element", id: "menubar", tag: "ul",
            properties: [new CompiledPropertyValue("authored-menu-layout", CompiledValue.From("bar"))], content: [CompiledContent.Child(2)]),
        new CompiledNodeDefinition("element", id: "file-wrapper", tag: "li",
            properties: [new CompiledPropertyValue("authored-menu-layout", CompiledValue.From("item"))], content: [CompiledContent.Child(3)]),
        new CompiledNodeDefinition("button", id: "file", tag: "button",
            properties:
            [
                new CompiledPropertyValue("authored-menu", CompiledValue.From(menuJson)),
                new CompiledPropertyValue("is-enabled", CompiledValue.From(false))
            ], content: [CompiledContent.TextRun("File")])
    ]);

    private static CompiledUiDescription CalendarDescription(bool hasSelection = true) => new(
    [
        new CompiledNodeDefinition("element", tag: "form", content: [CompiledContent.Child(1)]),
        new CompiledNodeDefinition("calendar", id: "calendar", tag: "div",
            properties: [new CompiledPropertyValue("model", CompiledValue.From(
                hasSelection
                    ? "{\"displayMonth\":\"2025-03-01\",\"selectedDate\":\"2025-03-07\"}"
                    : "{\"displayMonth\":\"2025-03-01\",\"selectedDate\":null}"))])
    ]);

    private static string EquivalentMenuJson() => " " + """
        { "headers" : [ { "items" : [
          { "command":"file.open", "label":"Op\u0065n", "type":"action" },
          { "type":"separator" },
          { "items":[{"type":"action","command":"file.open-recent","label":"Report"}],
            "hidden":true,"ariaLabel":"Recent files","label":"Recent","type":"submenu" }
          ], "popupHidden":false,"popupLabel":"File commands","label":"File","id":"file" } ],
          "barLabelledBy":"file", "barLabel":"Application commands" }
        """;

    private static CompiledUiDescription RoundTrip(CompiledUiDescription description)
    {
        using var stream = new MemoryStream();
        CompiledUiCodec.Write(stream, description);
        stream.Position = 0;
        return CompiledUiCodec.Read(stream);
    }
}
