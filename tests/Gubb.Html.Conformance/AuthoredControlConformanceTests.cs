using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Html;
using Gubb.Xaml;
using NUnit.Framework;

namespace Gubb.Html.Conformance;

[TestFixture]
public sealed class AuthoredControlConformanceTests
{
    [Test]
    public void TimePicker_minutes_precision_is_compiled_and_validated_with_its_time()
    {
        const string source = "<div id=\"form\"><gubb-time-picker id=\"minutes\" selected-time=\"09:30:00\" time-precision=\"minutes\"></gubb-time-picker></div>";
        CompiledUiDescription description = HtmlUiCompiler.Compile(source);
        using var stream = new MemoryStream();
        CompiledUiCodec.Write(stream, description);
        stream.Position = 0;
        CompiledUiDescription decoded = CompiledUiCodec.Read(stream);
        using PreparedUi prepared = CompiledUiLoader.Prepare(decoded);

        TimePicker picker = prepared.Instance.Find<TimePicker>("minutes")!;
        Assert.That(picker.Precision, Is.EqualTo(TimePickerPrecision.Minutes));
        Assert.That(picker.SelectedTime, Is.EqualTo(new TimeOnly(9, 30)));

        const string invalid = "<div id=\"form\"><gubb-time-picker id=\"minutes\" time-precision=\"minutes\" selected-time=\"09:30:01\"></gubb-time-picker></div>";
        Assert.That(() => HtmlUiCompiler.Compile(invalid), Throws.TypeOf<HtmlCompilationException>());
        const string badPrecision = "<div id=\"form\"><gubb-time-picker id=\"minutes\" time-precision=\"hour\" selected-time=\"09:30:00\"></gubb-time-picker></div>";
        Assert.That(() => HtmlUiCompiler.Compile(badPrecision), Throws.TypeOf<HtmlCompilationException>());
    }

    [Test]
    public void FileBrowser_requires_one_empty_named_control()
    {
        CompiledUiDescription emptyForm = HtmlUiCompiler.Compile("<div></div>");
        Assert.That(emptyForm.Nodes.Any(node => node.Kind == "filebrowser"), Is.False);

        CompiledUiDescription description = HtmlUiCompiler.Compile("<div><gubb-file-browser id=\"files\">\n</gubb-file-browser></div>");
        CompiledNodeDefinition browser = description.Nodes.Single(node => node.Kind == "filebrowser");
        Assert.That(browser.Id, Is.EqualTo("files"));
        Assert.That(browser.Content, Is.Empty);

        const string twoBrowsers = "<div><gubb-file-browser id=\"files-a\"></gubb-file-browser><gubb-file-browser id=\"files-b\"></gubb-file-browser></div>";
        const string file = "filebrowser-count.html";
        HtmlCompilationException duplicate = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(twoBrowsers, file))!;
        Assert.That(duplicate.Message, Does.Contain("at most one FileBrowser"));
        Assert.That(duplicate.File, Is.EqualTo(file));
        Assert.That((duplicate.Line, duplicate.Column), Is.EqualTo((1,
            twoBrowsers.LastIndexOf("<gubb-file-browser", StringComparison.Ordinal) + 1)));

        string invalidSecondBrowser = "<div><gubb-file-browser id=\"files-a\"></gubb-file-browser><gubb-file-browser id=\"files-b\" title=\"bad\"></gubb-file-browser></div>";
        HtmlCompilationException structuralError = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(invalidSecondBrowser))!;
        Assert.That(structuralError.Message, Does.Contain("Unsupported attribute 'title' on <gubb-file-browser>."));
        Assert.That(structuralError.Message, Does.Not.Contain("at most one FileBrowser"));

        string invalidScrollBar = "<div><gubb-file-browser id=\"files-a\"></gubb-file-browser><gubb-file-browser id=\"files-b\"></gubb-file-browser><gubb-scroll-bar id=\"bar\" viewport=\"missing\" orientation=\"vertical\"></gubb-scroll-bar></div>";
        HtmlCompilationException scrollBarError = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(invalidScrollBar))!;
        Assert.That(scrollBarError.Message, Does.Contain("must name a ScrollViewport in the same instance scope"));
        Assert.That(scrollBarError.Message, Does.Not.Contain("at most one FileBrowser"));

        CompiledUiDescription firstForm = HtmlUiCompiler.Compile("<div><gubb-file-browser id=\"first\"></gubb-file-browser></div>");
        CompiledUiDescription secondForm = HtmlUiCompiler.Compile("<div><gubb-file-browser id=\"second\"></gubb-file-browser></div>");
        Assert.That(firstForm.Nodes.Count(node => node.Kind == "filebrowser"), Is.EqualTo(1));
        Assert.That(secondForm.Nodes.Count(node => node.Kind == "filebrowser"), Is.EqualTo(1));

        foreach (string invalid in new[]
        {
            "<div><gubb-file-browser id=\"files\">authored</gubb-file-browser></div>",
            "<div><gubb-file-browser id=\"files\"><span>x</span></gubb-file-browser></div>",
            "<div><span id=\"files\" data-gubb-filebrowser=\"true\"></span></div>",
            "<div><div id=\"files\" data-gubb-filebrowser=\"yes\"></div></div>"
        }) Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(invalid));
    }

    [Test]
    public void FileBrowser_reports_hosted_only_load_requirement()
    {
        CompiledUiDescription description = HtmlUiCompiler.Compile("<div><gubb-file-browser id=\"files\"></gubb-file-browser></div>");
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

    [Test]
    public void ToggleButton_compilers_preserve_omission_and_emit_explicit_choices()
    {
        CompiledUiDescription html = HtmlUiCompiler.Compile("""
            <div>
              <gubb-toggle-button id="implicit">Implicit</gubb-toggle-button>
              <gubb-toggle-button id="explicit" is-checked="true" is-enabled="false" is-tab-stop="false">Explicit</gubb-toggle-button>
            </div>
            """);
        CompiledNodeDefinition htmlImplicit = html.Nodes.Single(node => node.Id == "implicit");
        CompiledNodeDefinition htmlExplicit = html.Nodes.Single(node => node.Id == "explicit");
        Assert.That(htmlImplicit.Properties.Any(property => property.Key is "is-checked" or "is-enabled" or "is-tab-stop"), Is.False);
        Assert.That(htmlExplicit.Properties.Single(property => property.Key == "is-checked").Value.Value, Is.True);
        Assert.That(htmlExplicit.Properties.Single(property => property.Key == "is-enabled").Value.Value, Is.False);
        Assert.That(htmlExplicit.Properties.Single(property => property.Key == "is-tab-stop").Value.Value, Is.False);

        CompiledUiDescription xaml = XamlUiCompiler.Compile("""
            <View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <ToggleButton x:Name="implicit" Text="Implicit" />
              <ToggleButton x:Name="explicit" Text="Explicit" IsChecked="true" IsEnabled="false" IsTabStop="false" />
            </View>
            """);
        CompiledNodeDefinition xamlImplicit = xaml.Nodes.Single(node => node.Id == "implicit");
        CompiledNodeDefinition xamlExplicit = xaml.Nodes.Single(node => node.Id == "explicit");
        Assert.That(xamlImplicit.Properties.Any(property => property.Key is "is-checked" or "is-enabled" or "is-tab-stop"), Is.False);
        Assert.That(xamlExplicit.Properties.Single(property => property.Key == "is-checked").Value.Value, Is.True);
        Assert.That(xamlExplicit.Properties.Single(property => property.Key == "is-enabled").Value.Value, Is.False);
        Assert.That(xamlExplicit.Properties.Single(property => property.Key == "is-tab-stop").Value.Value, Is.False);
    }
}
