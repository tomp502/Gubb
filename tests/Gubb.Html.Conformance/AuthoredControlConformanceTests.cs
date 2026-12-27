using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Html;
using NUnit.Framework;

namespace Gubb.Html.Conformance;

[TestFixture]
public sealed class AuthoredControlConformanceTests
{
    [Test]
    public void TimePicker_minutes_precision_is_compiled_and_validated_with_its_time()
    {
        const string source = "<div id=\"form\"><div id=\"minutes\" data-gubb-timepicker=\"true\" data-gubb-selected-time=\"09:30:00\" data-gubb-time-precision=\"minutes\"></div></div>";
        CompiledUiDescription description = HtmlUiCompiler.Compile(source);
        using var stream = new MemoryStream();
        CompiledUiCodec.Write(stream, description);
        stream.Position = 0;
        CompiledUiDescription decoded = CompiledUiCodec.Read(stream);
        using PreparedUi prepared = CompiledUiLoader.Prepare(decoded);

        TimePicker picker = prepared.Instance.Find<TimePicker>("minutes")!;
        Assert.That(picker.Precision, Is.EqualTo(TimePickerPrecision.Minutes));
        Assert.That(picker.SelectedTime, Is.EqualTo(new TimeOnly(9, 30)));

        const string invalid = "<div id=\"form\"><div id=\"minutes\" data-gubb-timepicker=\"true\" data-gubb-time-precision=\"minutes\" data-gubb-selected-time=\"09:30:01\"></div></div>";
        Assert.That(() => HtmlUiCompiler.Compile(invalid), Throws.TypeOf<HtmlCompilationException>());
        const string badPrecision = "<div id=\"form\"><div id=\"minutes\" data-gubb-timepicker=\"true\" data-gubb-time-precision=\"hour\" data-gubb-selected-time=\"09:30:00\"></div></div>";
        Assert.That(() => HtmlUiCompiler.Compile(badPrecision), Throws.TypeOf<HtmlCompilationException>());
    }

    [Test]
    public void FileBrowser_compiles_only_as_an_empty_marked_div()
    {
        CompiledUiDescription emptyForm = HtmlUiCompiler.Compile("<div></div>");
        Assert.That(emptyForm.Nodes.Any(node => node.Kind == "filebrowser"), Is.False);

        CompiledUiDescription description = HtmlUiCompiler.Compile("<div><div id=\"files\" data-gubb-filebrowser=\"true\">\n</div></div>");
        CompiledNodeDefinition browser = description.Nodes.Single(node => node.Kind == "filebrowser");
        Assert.That(browser.Id, Is.EqualTo("files"));
        Assert.That(browser.Content, Is.Empty);

        const string twoBrowsers = "<div><div id=\"files-a\" data-gubb-filebrowser=\"true\"></div><div id=\"files-b\" data-gubb-filebrowser=\"true\"></div></div>";
        const string file = "filebrowser-count.html";
        HtmlCompilationException duplicate = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(twoBrowsers, file))!;
        Assert.That(duplicate.Message, Does.Contain("at most one FileBrowser"));
        Assert.That(duplicate.File, Is.EqualTo(file));
        Assert.That((duplicate.Line, duplicate.Column), Is.EqualTo((1,
            twoBrowsers.LastIndexOf("true", StringComparison.Ordinal) + 1)));

        string invalidSecondBrowser = "<div><div id=\"files-a\" data-gubb-filebrowser=\"true\"></div><div id=\"files-b\" data-gubb-filebrowser=\"true\" title=\"bad\"></div></div>";
        HtmlCompilationException structuralError = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(invalidSecondBrowser))!;
        Assert.That(structuralError.Message, Does.Contain("Unsupported attribute 'title' on FileBrowser."));
        Assert.That(structuralError.Message, Does.Not.Contain("at most one FileBrowser"));

        string invalidScrollBar = "<div><div id=\"files-a\" data-gubb-filebrowser=\"true\"></div><div id=\"files-b\" data-gubb-filebrowser=\"true\"></div><div id=\"bar\" data-gubb-scrollbar=\"true\" data-gubb-viewport=\"missing\" data-gubb-orientation=\"vertical\"></div></div>";
        HtmlCompilationException scrollBarError = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(invalidScrollBar))!;
        Assert.That(scrollBarError.Message, Does.Contain("must name a ScrollViewport in the same instance scope"));
        Assert.That(scrollBarError.Message, Does.Not.Contain("at most one FileBrowser"));

        CompiledUiDescription firstForm = HtmlUiCompiler.Compile("<div><div id=\"first\" data-gubb-filebrowser=\"true\"></div></div>");
        CompiledUiDescription secondForm = HtmlUiCompiler.Compile("<div><div id=\"second\" data-gubb-filebrowser=\"true\"></div></div>");
        Assert.That(firstForm.Nodes.Count(node => node.Kind == "filebrowser"), Is.EqualTo(1));
        Assert.That(secondForm.Nodes.Count(node => node.Kind == "filebrowser"), Is.EqualTo(1));

        foreach (string invalid in new[]
        {
            "<div><div id=\"files\" data-gubb-filebrowser=\"true\">authored</div></div>",
            "<div><div id=\"files\" data-gubb-filebrowser=\"true\"><span>x</span></div></div>",
            "<div><span id=\"files\" data-gubb-filebrowser=\"true\"></span></div>",
            "<div><div id=\"files\" data-gubb-filebrowser=\"yes\"></div></div>"
        }) Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(invalid));
    }

    [Test]
    public void FileBrowser_reports_hosted_only_load_requirement()
    {
        CompiledUiDescription description = HtmlUiCompiler.Compile("<div><div id=\"files\" data-gubb-filebrowser=\"true\"></div></div>");
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => CompiledUiLoader.Prepare(description))!;
        Assert.That(error.Message, Is.EqualTo("A compiled FileBrowser requires an ordinary hosted UiForm factory."));
    }

    [Test]
    public void Authored_textbox_read_only_and_tab_index_survive_codec()
    {
        CompiledUiDescription description = HtmlUiCompiler.Compile("<div><input type=\"text\" id=\"entry\" readonly tabindex=\"-1\"><textarea id=\"notes\" readonly tabindex=\"0\"></textarea></div>");
        using var stream = new MemoryStream();
        CompiledUiCodec.Write(stream, description);
        stream.Position = 0;
        CompiledUiDescription decoded = CompiledUiCodec.Read(stream);
        CompiledNodeDefinition entry = decoded.Nodes.Single(node => node.Id == "entry");
        CompiledNodeDefinition notes = decoded.Nodes.Single(node => node.Id == "notes");
        Assert.That(entry.Properties.Single(property => property.Key == "is-read-only").Value, Is.EqualTo(CompiledValue.From(true)));
        Assert.That(entry.Properties.Single(property => property.Key == "is-tab-stop").Value, Is.EqualTo(CompiledValue.From(false)));
        Assert.That(notes.Properties.Single(property => property.Key == "is-read-only").Value, Is.EqualTo(CompiledValue.From(true)));
        Assert.That(notes.Properties.Single(property => property.Key == "is-tab-stop").Value, Is.EqualTo(CompiledValue.From(true)));
    }
}
