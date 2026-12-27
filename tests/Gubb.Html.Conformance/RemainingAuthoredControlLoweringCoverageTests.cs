using System.Reflection;
using System.Text.Json;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Html;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Html.Conformance;

[TestFixture]
public sealed class RemainingAuthoredControlLoweringCoverageTests
{
    [Test]
    public void PropertyGridDataGridAndRichTextViewRetainTypedModelFieldsAcrossCodec()
    {
        const string html = """
            <div>
              <div id="properties" data-gubb-propertygrid="true" data-gubb-propertygrid-model='{"items":[{"key":"","name":"Same","value":"first","isReadOnly":true},{"key":"second","name":"Same","value":"","isReadOnly":false}]}'></div>
              <div id="data" data-gubb-datagrid="true" data-gubb-datagrid-model='{"columns":[{"header":"Name","width":120},{"header":"Value","width":80}],"rows":[["A","1"],["B",""]]}'>
              </div>
              <div id="rich" data-gubb-richtextview="true" data-gubb-richtextview-model='{"runs":[{"text":"Hello","foreground":"#aabbcc","fontSize":14},{"text":" world","foreground":null,"fontSize":null}]}'></div>
            </div>
            """;

        CompiledUiDescription compiled = RoundTrip(HtmlUiCompiler.Compile(html));
        CompiledNodeDefinition properties = Node(compiled, "properties");
        CompiledNodeDefinition data = Node(compiled, "data");
        CompiledNodeDefinition rich = Node(compiled, "rich");
        Assert.That(properties.Kind, Is.EqualTo("propertygrid"));
        Assert.That(data.Kind, Is.EqualTo("datagrid"));
        Assert.That(rich.Kind, Is.EqualTo("richtextview"));
        Assert.That(properties.Content, Is.Empty);
        Assert.That(data.Content, Is.Empty);
        Assert.That(rich.Content, Is.Empty);

        using JsonDocument propertyModel = JsonDocument.Parse(StringProperty(properties, "model"));
        Assert.That(propertyModel.RootElement.GetProperty("items")[0].GetProperty("key").GetString(), Is.Empty);
        Assert.That(propertyModel.RootElement.GetProperty("items")[0].GetProperty("isReadOnly").GetBoolean(), Is.True);
        using JsonDocument dataModel = JsonDocument.Parse(StringProperty(data, "model"));
        Assert.That(dataModel.RootElement.GetProperty("columns")[1].GetProperty("width").GetDouble(), Is.EqualTo(80));
        Assert.That(dataModel.RootElement.GetProperty("rows")[1][1].GetString(), Is.Empty);
        using JsonDocument richModel = JsonDocument.Parse(StringProperty(rich, "model"));
        Assert.That(richModel.RootElement.GetProperty("runs")[0].GetProperty("foreground").GetString(), Is.EqualTo("#AABBCC"));
        Assert.That(richModel.RootElement.GetProperty("runs")[1].GetProperty("foreground").ValueKind, Is.EqualTo(JsonValueKind.Null));
        Assert.That(richModel.RootElement.GetProperty("runs")[1].GetProperty("fontSize").ValueKind, Is.EqualTo(JsonValueKind.Null));
    }

    [Test]
    public void AuthoredRangeProgressAndChoiceInputsLoadTheirDefaultsAndSelectedValues()
    {
        const string html = """
            <div>
              <input id="slider-default" type="range">
              <input id="slider-authored" type="range" min="5" max="95" value="27">
              <progress id="progress" value="31" max="100" data-gubb-is-enabled="false"></progress>
              <input id="check-default" type="checkbox">
              <input id="check-authored" type="checkbox" checked>
              <input id="radio-standard" type="radio" data-gubb-group="speed" style="border-radius: 3px">
              <input id="radio-fast" type="radio" data-gubb-group="speed" checked>
            </div>
            """;

        CompiledUiDescription compiled = RoundTrip(HtmlUiCompiler.Compile(html));
        using var owner = new UiRoot();
        using PreparedUi prepared = CompiledUiLoader.PrepareForRoot(owner, compiled);

        Slider defaultSlider = prepared.Instance.Find<Slider>("slider-default")!;
        Slider authoredSlider = prepared.Instance.Find<Slider>("slider-authored")!;
        ProgressBar progress = prepared.Instance.Find<ProgressBar>("progress")!;
        CheckBox defaultCheck = prepared.Instance.Find<CheckBox>("check-default")!;
        CheckBox authoredCheck = prepared.Instance.Find<CheckBox>("check-authored")!;
        RadioButton standardRadio = prepared.Instance.Find<RadioButton>("radio-standard")!;
        RadioButton fastRadio = prepared.Instance.Find<RadioButton>("radio-fast")!;

        Assert.That((defaultSlider.Minimum, defaultSlider.Maximum, defaultSlider.Value), Is.EqualTo((0, 100, 50)));
        Assert.That((authoredSlider.Minimum, authoredSlider.Maximum, authoredSlider.Value), Is.EqualTo((5, 95, 27)));
        Assert.That(progress.Value, Is.EqualTo(31));
        Assert.That(progress.IsEnabled, Is.False);
        Assert.That(defaultCheck.IsChecked, Is.False);
        Assert.That(authoredCheck.IsChecked, Is.True);
        Assert.That(standardRadio.IsChecked, Is.False);
        Assert.That(fastRadio.IsChecked, Is.True);
        owner.AddChild(prepared.Instance);
        owner.SetStyleSheets([prepared.StyleSheet]);
        new StyleResolver().Update(owner);
        Assert.That(standardRadio.TryGetEffectiveStyle(StyleProperties.BorderTopLeftRadius,
            out EffectiveStyle<double> standardTopLeftRadius), Is.True);
        Assert.That(standardRadio.TryGetEffectiveStyle(StyleProperties.BorderBottomRightRadius,
            out EffectiveStyle<double> standardBottomRightRadius), Is.True);
        Assert.That(standardTopLeftRadius.Value, Is.EqualTo(3));
        Assert.That(standardBottomRightRadius.Value, Is.EqualTo(3));
    }

    [Test]
    public void Progress_value_omission_is_indeterminate_but_explicit_zero_is_determinate()
    {
        const string html = "<div><progress id=\"busy\" max=\"100\"></progress><progress id=\"zero\" value=\"0\" max=\"100\"></progress></div>";
        CompiledUiDescription compiled = RoundTrip(HtmlUiCompiler.Compile(html));
        CompiledNodeDefinition busyNode = Node(compiled, "busy");
        CompiledNodeDefinition zeroNode = Node(compiled, "zero");
        Assert.That(busyNode.Properties.Single(property => property.Key == "value").Value.Value, Is.EqualTo(0d));
        Assert.That(busyNode.Properties.Single(property => property.Key == "indeterminate").Value.Value, Is.True);
        Assert.That(zeroNode.Properties.Single(property => property.Key == "value").Value.Value, Is.EqualTo(0d));
        Assert.That(zeroNode.Properties.Any(property => property.Key == "indeterminate"), Is.False);

        using var owner = new UiRoot();
        using PreparedUi prepared = CompiledUiLoader.PrepareForRoot(owner, compiled);
        ProgressBar busy = prepared.Instance.Find<ProgressBar>("busy")!;
        ProgressBar zero = prepared.Instance.Find<ProgressBar>("zero")!;
        Assert.That((busy.Mode, busy.Value), Is.EqualTo((ProgressBarMode.Indeterminate, 0)));
        Assert.That((zero.Mode, zero.Value), Is.EqualTo((ProgressBarMode.Determinate, 0)));
    }

    [Test]
    public void Progress_keeps_integral_value_and_rejects_invalid_value_maximum_and_content()
    {
        CompiledUiDescription negative = RoundTrip(HtmlUiCompiler.Compile(
            "<div><progress id=\"progress\" value=\"-4\" max=\"100\"></progress></div>"));
        using var owner = new UiRoot();
        using PreparedUi prepared = CompiledUiLoader.PrepareForRoot(owner, negative);
        ProgressBar progress = prepared.Instance.Find<ProgressBar>("progress")!;
        Assert.That((progress.Mode, progress.Value), Is.EqualTo((ProgressBarMode.Determinate, 0)),
            "A present signed Int32 remains determinate even when the live value clamps.");

        Assert.That(Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(
            "<div><progress id=\"progress\" value=\"\" max=\"100\"></progress></div>"))!.Message,
            Does.Contain("integral Int32"));
        Assert.That(Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(
            "<div><progress id=\"progress\" max=\"10\"></progress></div>"))!.Message,
            Does.Contain("max=\"100\""));
        Assert.That(Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(
            "<div><progress id=\"progress\" max=\"100\">Loading</progress></div>"))!.Message,
            Does.Contain("cannot contain fallback content"));
    }

    [Test]
    public void Rating_accepts_formatting_whitespace_as_empty_content()
    {
        const string html = "<div><div id=\"rating\" data-gubb-rating=\"true\"> \n\t </div></div>";

        CompiledNodeDefinition rating = Node(HtmlUiCompiler.Compile(html), "rating");

        Assert.That(rating.Content, Is.Empty);
    }

    [TestCase("Review")]
    [TestCase("<span id=\"child\">Review</span>")]
    public void Rating_rejects_authored_text_and_child_elements(string content)
    {
        string html = $"<div><div id=\"rating\" data-gubb-rating=\"true\">{content}</div></div>";

        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(html))!;

        Assert.That(error.Message, Does.Contain("Rating accepts only ASCII formatting whitespace"));
    }

    [Test]
    public void RangeSlider_and_SplitButton_autofocus_share_the_single_control_rule()
    {
        const string html = "<div><div id=\"range\" data-gubb-rangeslider=\"true\" autofocus></div><button id=\"save\" data-gubb-splitbutton=\"true\" autofocus>Save</button></div>";

        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(html))!;

        Assert.That(error.Message, Does.Contain("A form can have only one autofocus control"));
    }

    [Test]
    public void RangeSlider_and_SplitButton_lower_their_autofocus_markers()
    {
        CompiledNodeDefinition range = Node(RoundTrip(HtmlUiCompiler.Compile(
            "<div><div id=\"range\" data-gubb-rangeslider=\"true\" autofocus></div></div>")), "range");
        CompiledNodeDefinition split = Node(RoundTrip(HtmlUiCompiler.Compile(
            "<div><button id=\"save\" data-gubb-splitbutton=\"true\" autofocus>Save</button></div>")), "save");

        Assert.That(StringProperty(range, "autofocus"), Is.EqualTo("autofocus"));
        Assert.That(StringProperty(split, "autofocus"), Is.EqualTo("autofocus"));
    }

    [Test]
    public void AuthoredDateNumericAndColourValuesSurviveCompileCodecAndRetainedLoad()
    {
        const string html = """
            <div>
              <div id="date" data-gubb-datepicker="true" data-gubb-selected-date="2024-02-29"></div>
              <div id="amount" data-gubb-numericupdown="true" data-gubb-value="12.50" data-gubb-minimum="0.25" data-gubb-maximum="30" data-gubb-increment="0.25"></div>
              <div id="colour" data-gubb-colourfield="true" data-gubb-text="#12AB34"></div>
            </div>
            """;

        CompiledUiDescription compiled = RoundTrip(HtmlUiCompiler.Compile(html));
        using PreparedUi prepared = CompiledUiLoader.Prepare(compiled);

        DatePicker date = prepared.Instance.Find<DatePicker>("date")!;
        NumericUpDown amount = prepared.Instance.Find<NumericUpDown>("amount")!;
        ColourField colour = prepared.Instance.Find<ColourField>("colour")!;

        Assert.That(date.SelectedDate, Is.EqualTo(new DateOnly(2024, 2, 29)));
        Assert.That((amount.Minimum, amount.Maximum, amount.Increment, amount.Value),
            Is.EqualTo((0.25m, 30m, 0.25m, 12.50m)));
        Assert.That(colour.Editor.Text, Is.EqualTo("#12AB34"));
    }

    [Test]
    public void NumericUpDownAuthoredStateAndValueChangedHandlerSurviveCompileAndLoad()
    {
        const string html = """
            <div>
              <div id="amount" data-gubb-numericupdown="true" data-gubb-value="12.5" data-gubb-minimum="0" data-gubb-maximum="30" data-gubb-increment="0.25" data-gubb-on-value-changed="amount.changed"></div>
              <div id="disabled-amount" data-gubb-numericupdown="true" data-gubb-value="3" data-gubb-is-enabled="false" data-gubb-is-tab-stop="false"></div>
            </div>
            """;
        int calls = 0;
        object? observedSender = null;
        NumericValueChangedEventArgs? observedArgs = null;
        var handlers = new Dictionary<string, EventHandler>(StringComparer.Ordinal)
        {
            ["amount.changed"] = (sender, args) =>
            {
                calls++;
                observedSender = sender;
                observedArgs = (NumericValueChangedEventArgs)args;
            }
        };

        CompiledUiDescription compiled = RoundTrip(HtmlUiCompiler.Compile(html));
        CompiledNodeDefinition amountDefinition = Node(compiled, "amount");
        Assert.That(amountDefinition.Events, Is.EqualTo(new[] { new CompiledEventBinding("ValueChanged", "amount.changed") }));
        using PreparedUi prepared = CompiledUiLoader.Prepare(compiled, handlers);

        NumericUpDown amount = prepared.Instance.Find<NumericUpDown>("amount")!;
        NumericUpDown disabledAmount = prepared.Instance.Find<NumericUpDown>("disabled-amount")!;
        Assert.That(amount.Value, Is.EqualTo(12.5m));
        Assert.That(calls, Is.Zero, "Loading the authored value binds the handler without raising ValueChanged.");
        Assert.That((disabledAmount.IsEnabled, disabledAmount.IsTabStop), Is.EqualTo((false, false)));

        amount.Value = 17.75m;

        Assert.That(calls, Is.EqualTo(1));
        Assert.That(observedSender, Is.SameAs(amount));
        Assert.That(observedArgs, Is.Not.Null);
        Assert.That((observedArgs!.OldValue, observedArgs.NewValue), Is.EqualTo((12.5m, 17.75m)));
    }

    [Test]
    public void TextBoxAuthoredLengthSizeAndTextChangedHandlerSurviveCompileAndLoad()
    {
        const string html = """
            <div>
              <input id="limited" type="text" value="start" maxlength="8" size="6" data-gubb-on-text-changed="text.changed">
              <input id="defaulted" type="text">
            </div>
            """;
        int calls = 0;
        object? observedSender = null;
        var handlers = new Dictionary<string, EventHandler>(StringComparer.Ordinal)
        {
            ["text.changed"] = (sender, _) =>
            {
                calls++;
                observedSender = sender;
            }
        };

        CompiledUiDescription compiled = RoundTrip(HtmlUiCompiler.Compile(html));
        CompiledNodeDefinition limitedDefinition = Node(compiled, "limited");
        Assert.That(limitedDefinition.Events, Is.EqualTo(new[] { new CompiledEventBinding("TextChanged", "text.changed") }));
        using PreparedUi prepared = CompiledUiLoader.Prepare(compiled, handlers);

        TextBox limited = prepared.Instance.Find<TextBox>("limited")!;
        TextBox defaulted = prepared.Instance.Find<TextBox>("defaulted")!;
        Assert.That((limited.MaxLength, limited.SizeInCharacters, limited.Text), Is.EqualTo(((int?)8, 6, "start")));
        Assert.That((defaulted.MaxLength, defaulted.SizeInCharacters), Is.EqualTo(((int?)null, 20)));
        Assert.That(calls, Is.Zero, "Loading authored text does not raise TextChanged.");

        limited.Text = "updated";

        Assert.That(calls, Is.EqualTo(1));
        Assert.That(observedSender, Is.SameAs(limited));
    }

    [Test]
    public void AuthoredScrollTabToggleAndLinkRoutesLoadStructureStateAndHandler()
    {
        const string html = """
            <div>
              <div id="scroll" data-gubb-scrollpanel="true" data-gubb-viewport-height="84"><label id="scroll-content">Scrollable</label></div>
              <div id="tabs" data-gubb-tabview="true" data-gubb-selected-index="1">
                <div data-gubb-tab-title="First"><label id="first-page">First page</label></div>
                <div data-gubb-tab-title="Second"><label id="second-page">Second page</label></div>
              </div>
              <button id="toggle" data-gubb-togglebutton="true" data-gubb-is-checked="true">Pinned</button>
              <span id="link" data-gubb-linklabel="true" data-gubb-on-click="OpenHelp">Help</span>
            </div>
            """;
        int openHelpCalls = 0;
        var handlers = new Dictionary<string, EventHandler>(StringComparer.Ordinal)
        {
            ["OpenHelp"] = (_, _) => openHelpCalls++
        };

        CompiledUiDescription compiled = RoundTrip(HtmlUiCompiler.Compile(html));
        CompiledNodeDefinition linkDefinition = Node(compiled, "link");
        Assert.That(linkDefinition.Events, Is.EqualTo(new[] { new CompiledEventBinding("Click", "OpenHelp") }));
        using PreparedUi prepared = CompiledUiLoader.Prepare(compiled, handlers);

        ScrollPanel scroll = prepared.Instance.Find<ScrollPanel>("scroll")!;
        TabView tabs = prepared.Instance.Find<TabView>("tabs")!;
        ToggleButton toggle = prepared.Instance.Find<ToggleButton>("toggle")!;
        LinkLabel link = prepared.Instance.Find<LinkLabel>("link")!;

        Assert.That(scroll.ViewportHeight, Is.EqualTo(84));
        Assert.That(scroll.Content.Children.OfType<Label>().Single().Text, Is.EqualTo("Scrollable"));
        Assert.That((tabs.PageCount, tabs.SelectedIndex), Is.EqualTo((2, 1)));
        Assert.That(tabs.GetPage(0).Children.OfType<Label>().Single().Text, Is.EqualTo("First page"));
        Assert.That(tabs.GetPage(1).Children.OfType<Label>().Single().Text, Is.EqualTo("Second page"));
        Assert.That((toggle.Caption, toggle.IsChecked), Is.EqualTo(("Pinned", true)));
        Assert.That(link.Text, Is.EqualTo("Help"));
        Assert.That(openHelpCalls, Is.Zero, "Loading binds the LinkLabel action without invoking it.");
        typeof(LinkLabel).GetMethod("DispatchClick", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(link, null);
        Assert.That(openHelpCalls, Is.EqualTo(1), "The loaded LinkLabel dispatches its authored handler once.");
    }

    [TestCase("data-gubb-propertygrid", "data-gubb-propertygrid-model", "{&quot;items&quot;:[{&quot;key&quot;:&quot;k&quot;,&quot;name&quot;:&quot;A&quot;,&quot;value&quot;:&quot;1&quot;,&quot;isReadOnly&quot;:false},{&quot;key&quot;:&quot;k&quot;,&quot;name&quot;:&quot;B&quot;,&quot;value&quot;:&quot;2&quot;,&quot;isReadOnly&quot;:true}]}", "Compiled model has invalid fields or values")]
    [TestCase("data-gubb-datagrid", "data-gubb-datagrid-model", "{&quot;columns&quot;:[{&quot;header&quot;:&quot;A&quot;,&quot;width&quot;:10}],&quot;rows&quot;:[[&quot;one&quot;,&quot;extra&quot;]]}", "Compiled model has invalid fields or values")]
    [TestCase("data-gubb-richtextview", "data-gubb-richtextview-model", "{&quot;runs&quot;:[{&quot;text&quot;:&quot;A&quot;,&quot;foreground&quot;:&quot;red&quot;,&quot;fontSize&quot;:12}]}", "Compiled model has invalid fields or values")]
    public void Invalid_data_control_model_reports_its_single_defect(string marker, string modelAttribute, string model, string diagnostic)
    {
        string html = $"<div><div id=\"control\" {marker}=\"true\" {modelAttribute}='{model}'></div></div>";
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(html))!;
        Assert.That(error.Message, Does.Contain(diagnostic));
    }

    [Test]
    public void DomainUpDownModelPreservesDuplicateCaptionsAndInitialIndex()
    {
        const string html = """
            <div><div id="domain" data-gubb-domainupdown="true" data-gubb-domainupdown-model='{"items":["Same","Same",""],"selectedIndex":1}'></div></div>
            """;
        CompiledNodeDefinition domain = Node(RoundTrip(HtmlUiCompiler.Compile(html)), "domain");
        Assert.That(domain.Kind, Is.EqualTo("domainupdown"));
        using JsonDocument model = JsonDocument.Parse(StringProperty(domain, "model"));
        Assert.That(model.RootElement.GetProperty("items").EnumerateArray().Select(item => item.GetString()),
            Is.EqualTo(new[] { "Same", "Same", "" }));
        Assert.That(model.RootElement.GetProperty("selectedIndex").GetInt32(), Is.EqualTo(1));
    }

    [TestCase("{&quot;items&quot;:[],&quot;selectedIndex&quot;:0}", "selectedIndex")]
    [TestCase("{&quot;items&quot;:[&quot;A&quot;],&quot;selectedIndex&quot;:2}", "selectedIndex")]
    public void Invalid_domainupdown_selection_is_rejected(string model, string diagnostic)
    {
        string html = $"<div><div id=\"domain\" data-gubb-domainupdown=\"true\" data-gubb-domainupdown-model='{model}'></div></div>";
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(html))!;
        Assert.That(error.Message, Does.Contain(diagnostic));
    }

    [Test]
    public void PasswordInputAutofocusLabelAndSoftWrapTextareaLowerToExistingProperties()
    {
        const string html = "<div><label id=\"label\" for=\"secret\">Password</label><input type=\"password\" id=\"secret\" autofocus><textarea id=\"notes\" wrap=\"soft\">Notes</textarea></div>";
        CompiledUiDescription compiled = RoundTrip(HtmlUiCompiler.Compile(html));
        CompiledNodeDefinition label = Node(compiled, "label");
        CompiledNodeDefinition secret = Node(compiled, "secret");
        CompiledNodeDefinition notes = Node(compiled, "notes");
        Assert.That(label.Properties.Single(property => property.Key == "label-for").Value.Value, Is.EqualTo("secret"));
        Assert.That(secret.Kind, Is.EqualTo("textbox"));
        Assert.That(BoolProperty(secret, "is-password"), Is.True);
        Assert.That(StringProperty(secret, "autofocus"), Is.EqualTo("autofocus"));
        Assert.That(BoolProperty(notes, "word-wrap"), Is.True);
    }

    [Test]
    public void AutofocusRejectsMoreThanOneSupportedControl()
    {
        const string html = "<div><input type=\"text\" id=\"first\" autofocus><textarea id=\"second\" autofocus></textarea></div>";
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(html))!;
        Assert.That(error.Message, Does.Contain("A form can have only one autofocus control"));
    }

    [Test]
    public void TableCompilesOrderedColumnAndRowGroupsIncludingDisplayNoneCells()
    {
        const string html = """
            <div>
              <table id="table">
                <colgroup id="columns"><col id="name-column" style="width: 120px"><col id="value-column" span="2"></colgroup>
                <thead id="head"><tr id="head-row"><th id="title" colspan="3">Title</th></tr></thead>
                <tbody id="body"><tr id="data-row"><td id="shown">A</td><td id="hidden" style="display: none">X</td><td id="last">B</td></tr></tbody>
                <tfoot id="foot"><tr><td id="summary" colspan="3">Summary</td></tr></tfoot>
              </table>
            </div>
            """;
        CompiledUiDescription compiled = RoundTrip(HtmlUiCompiler.Compile(html));
        CompiledNodeDefinition table = Node(compiled, "table");
        string[] children = table.Content.OfType<CompiledContent.Node>()
            .Select(child => compiled.Nodes[child.Index].Tag!)
            .ToArray();
        Assert.That(children, Is.EqualTo(new[] { "colgroup", "thead", "tbody", "tfoot" }));
        CompiledNodeDefinition hidden = Node(compiled, "hidden");
        Assert.That(hidden.Tag, Is.EqualTo("td"));
        Assert.That(hidden.InlineStyle.Single(style => style.Key == "display").Value.Value, Is.EqualTo("none"));
        Assert.That(Node(compiled, "value-column").Tag, Is.EqualTo("col"));
        Assert.That(Node(compiled, "summary").Properties.Single(property => property.Key == "table-column-span").Value.Value, Is.EqualTo(3d));
    }

    [TestCase("<div><table><tbody><tr><td>A</td></tr></tbody><colgroup><col></colgroup></table></div>", "colgroup elements must precede table rows and row groups")]
    [TestCase("<div><table><tfoot><tr><td>A</td></tr></tfoot><tbody><tr><td>B</td></tr></tbody></table></div>", "tbody groups must precede the optional tfoot")]
    [TestCase("<div><table><tr><td>A</td></tr><tbody><tr><td>B</td></tr></tbody></table></div>", "table accepts column groups followed by rows or row groups, but not a mixture")]
    [TestCase("<div><table><colgroup span=\"2\"><col></colgroup><tr><td>A</td></tr></table></div>", "colgroup span cannot be used when the group contains col elements")]
    public void Invalid_table_group_structure_is_rejected(string html, string diagnostic)
    {
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(html))!;
        Assert.That(error.Message, Does.Contain(diagnostic));
    }

    private static CompiledNodeDefinition Node(CompiledUiDescription description, string id) =>
        description.Nodes.Single(node => node.Id == id);

    private static string StringProperty(CompiledNodeDefinition node, string key) =>
        (string)node.Properties.Single(property => property.Key == key).Value.Value!;

    private static bool BoolProperty(CompiledNodeDefinition node, string key) =>
        (bool)node.Properties.Single(property => property.Key == key).Value.Value!;

    private static CompiledUiDescription RoundTrip(CompiledUiDescription description)
    {
        using var stream = new MemoryStream();
        CompiledUiCodec.Write(stream, description);
        stream.Position = 0;
        return CompiledUiCodec.Read(stream);
    }
}
