using System.Text.Json;
using Gubb.Compilation;
using Gubb.Controls;
using NUnit.Framework;

namespace Gubb.Html.Conformance;

[TestFixture]
public sealed class FormCompilerPublicModelsTests
{
    private const string OnePixelPng = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+/sXcAAAAASUVORK5CYII=";

    [Test]
    public void ListBox_factory_returns_the_existing_compiled_model_property()
    {
        CompiledPropertyValue property = FormControlModels.ListBox(["Same", "", "Same"], 2);

        Assert.That(property.Key, Is.EqualTo("model"));
        using JsonDocument model = JsonDocument.Parse((string)property.Value.Value!);
        Assert.That(model.RootElement.GetProperty("items").EnumerateArray().Select(item => item.GetString()),
            Is.EqualTo(new[] { "Same", "", "Same" }));
        Assert.That(model.RootElement.GetProperty("selectedIndex").GetInt32(), Is.EqualTo(2));
    }

    [Test]
    public void ListBox_factory_rejects_invalid_text_and_selection()
    {
        Assert.Throws<InvalidDataException>(() => FormControlModels.ListBox(["valid", "\u2028"]));
        Assert.Throws<InvalidDataException>(() => FormControlModels.ListBox(["one"], 1));

        InvalidDataException tooLong = Assert.Throws<InvalidDataException>(() =>
            FormControlModels.ListBox([new string('x', 1024 * 1024)]))!;
        Assert.That(tooLong.Message, Does.Contain("String limit"));
    }

    [Test]
    public void DataGrid_factory_returns_a_valid_empty_compiled_model_and_component_parameters()
    {
        CompiledPropertyValue grid = FormControlModels.DataGrid(
            [new DataGridColumn("Name", 120), DataGridColumn.CheckBox("Ready", 40)]);
        Assert.That(grid.Key, Is.EqualTo("model"));
        using JsonDocument model = JsonDocument.Parse((string)grid.Value.Value!);
        Assert.That(model.RootElement.GetProperty("rows").GetArrayLength(), Is.Zero);
        Assert.That(model.RootElement.GetProperty("columns").GetArrayLength(), Is.EqualTo(2));

        CompiledPropertyValue parameters = FormControlModels.ComponentParameters(
            new Dictionary<string, string> { ["caption"] = "Work" });
        Assert.That(parameters.Key, Is.EqualTo("component-parameters"));
        using JsonDocument values = JsonDocument.Parse((string)parameters.Value.Value!);
        Assert.That(values.RootElement.GetProperty("caption").GetString(), Is.EqualTo("Work"));

        Assert.Throws<InvalidDataException>(() => FormControlModels.DataGrid([]));
        Assert.Throws<InvalidDataException>(() => FormControlModels.DataGrid([new DataGridColumn("Qty", double.NaN)]));
        Assert.Throws<InvalidDataException>(() => FormControlModels.DataGrid([new DataGridColumn("\uD800", 10)]));
        Assert.Throws<InvalidDataException>(() => FormControlModels.DataGrid([new DataGridColumn("bad\u2028header", 10)]));
    }

    [Test]
    public void Image_reader_resolves_slash_paths_and_rejects_escape_or_malformed_png()
    {
        DirectoryInfo project = Directory.CreateTempSubdirectory("gubb-form-image-");
        try
        {
            Directory.CreateDirectory(Path.Combine(project.FullName, "forms"));
            Directory.CreateDirectory(Path.Combine(project.FullName, "assets"));
            File.WriteAllText(Path.Combine(project.FullName, "forms", "main.xaml"), "<View />");
            File.WriteAllBytes(Path.Combine(project.FullName, "assets", "pixel.png"), Convert.FromBase64String(OnePixelPng));
            File.WriteAllText(Path.Combine(project.FullName, "assets", "bad.png"), "not a PNG");

            var reader = new FormImageReader(project.FullName, @"forms\main.xaml");
            (string input, CompiledPropertyValue property) = reader.ReadPng("forms/main.xaml", "../assets/pixel.png");

            Assert.That(input, Is.EqualTo("assets/pixel.png"));
            Assert.That(property.Key, Is.EqualTo("png-base64"));
            Assert.That(property.Value.Value, Is.EqualTo(OnePixelPng));
            (string backslashInput, _) = reader.ReadPng("forms/main.xaml", @"..\assets\pixel.png");
            Assert.That(backslashInput, Is.EqualTo("assets/pixel.png"));
            Assert.Throws<InvalidDataException>(() => reader.ReadPng("forms/main.xaml", "../../outside.png"));
            Assert.Throws<InvalidDataException>(() => reader.ReadPng("forms/main.xaml", "../assets/bad.png"));
            Assert.Throws<InvalidDataException>(() => reader.ReadPng("forms/main.xaml", @"C:\assets\pixel.png"));
            InvalidDataException unsupportedExtension = Assert.Throws<InvalidDataException>(() =>
                reader.ReadPng("forms/main.xaml", "../assets/missing.svg"))!;
            Assert.That(unsupportedExtension.Message, Does.Contain("not a PNG"));

            if (!OperatingSystem.IsWindows())
            {
                string literalBackslashFile = Path.Combine(project.FullName, "forms\\odd.xaml");
                File.WriteAllText(literalBackslashFile, "<View />");
                Assert.Throws<InvalidDataException>(() => new FormImageReader(project.FullName, literalBackslashFile));
            }
        }
        finally
        {
            project.Delete(recursive: true);
        }
    }
}
