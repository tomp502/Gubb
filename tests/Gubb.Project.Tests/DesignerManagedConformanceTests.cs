using System.Net;
using System.Text;
using System.Text.Json;
using Gubb.Compilation;
using Gubb.Contracts.Hosting;
using Gubb.Controls;
using Gubb.Designer;
using Gubb.Drawing;
using Gubb.Hosting;
using Gubb.Html;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Themes;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class DesignerManagedConformanceTests
{
    [TestCase(false)]
    [TestCase(true)]
    public void Compiled_authored_button_keeps_its_internal_theme_face_after_classes_are_loaded(bool windows7)
    {
        const string html = "<div id=\"form\"><button id=\"run\" class=\"app-action\" style=\"background-color: #1d4f91\">Run</button></div>";
        CompiledUiDescription description = HtmlUiCompiler.Compile(html, "button.html");
        using PreparedUi prepared = CompiledUiLoader.Prepare(description);
        using var root = new UiRoot();
        root.SetThemeStyleSheets([windows7 ? SuppliedThemes.Windows7 : SuppliedThemes.WindowsXpBlue]);
        root.Add(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);
        new StyleResolver().Update(root);

        Button button = prepared.Instance.Find<Button>("run")!;
        Assert.That(button.Classes, Is.EqualTo(new[] { "app-action" }));
        Assert.That(button.TryGetEffective(StyleProperties.CompiledButtonFace, out EffectiveStyle<bool> face), Is.True);
        Assert.That(face.Value, Is.True);
        Assert.That(button.TryGetEffective(StyleProperties.BackgroundImage, out EffectiveStyle<CssVerticalGradient?> image), Is.True);
        Assert.That(image.Value, Is.Not.Null);
        Assert.That(button.TryGetEffective(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> background), Is.True);
        Assert.That(background.Value, Is.EqualTo(new RgbaColor(29, 79, 145, 255)));
    }

    [Test]
    public void Inline_style_edit_replaces_only_the_selected_authored_declaration()
    {
        const string source = "<div><button id=\"save\" class=\"action primary\" style=\" color: red ; width: 10px !important; \">Save</button></div>";
        CompiledUiDescription model = HtmlUiCompiler.Compile(source, "form.html");
        int index = IndexOf(model, "save");

        string edited = DesignerSourceEdits.SetInlineStyleProperty(source, model, index, "color", "#123456");

        Assert.That(edited, Does.Contain("width: 10px !important;"));
        Assert.That(edited, Does.Contain("class=\"action primary\""));
        Assert.That(edited, Does.Contain("Save</button>"));
        CompiledStyleValue colour = HtmlUiCompiler.Compile(edited, "form.html").Nodes[index].InlineStyle.Single(value => value.Key == "color");
        Assert.That(colour.Value.Value, Is.EqualTo(new Gubb.Styling.RgbColor(18, 52, 86)));
        Assert.That(colour.Important, Is.False);
    }

    [Test]
    public void Inline_style_addition_and_clear_preserve_other_style_text()
    {
        const string source = "<div><button id=\"save\" style=\"width: 10px !important; /*keep*/\">Save</button></div>";
        CompiledUiDescription model = HtmlUiCompiler.Compile(source, "form.html");
        int index = IndexOf(model, "save");
        string added = DesignerSourceEdits.SetInlineStyleProperty(source, model, index, "color", "blue");
        Assert.That(added, Does.Contain("width: 10px !important; /*keep*/"));
        Assert.That(HtmlUiCompiler.Compile(added, "form.html").Nodes[index].InlineStyle.Any(value => value.Key == "color"), Is.True);

        string cleared = DesignerSourceEdits.SetInlineStyleProperty(added, HtmlUiCompiler.Compile(added, "form.html"), index, "color", " ");
        Assert.That(cleared, Does.Contain("width: 10px !important; /*keep*/"));
        Assert.That(HtmlUiCompiler.Compile(cleared, "form.html").Nodes[index].InlineStyle.Any(value => value.Key == "color"), Is.False);
    }

    [Test]
    public void Caption_edit_encodes_text_and_preserves_attributes_and_unrelated_content()
    {
        const string source = "<div><button id=\"save\" class=\"primary\" disabled>Old &amp; text</button><label id=\"other\">Other</label></div>";
        CompiledUiDescription model = HtmlUiCompiler.Compile(source, "form.html");
        string edited = DesignerSourceEdits.ReplaceCaption(source, model, IndexOf(model, "save"), "Save <&>");
        CompiledUiDescription updated = HtmlUiCompiler.Compile(edited, "form.html");

        Assert.That(edited, Does.Contain("class=\"primary\" disabled"));
        Assert.That(edited, Does.Contain("Save &lt;&amp;&gt;"));
        Assert.That(updated.Nodes.Single(node => node.Id == "save").Content.OfType<CompiledContent.Text>().Single().Value, Is.EqualTo("Save <&>"));
        Assert.That(updated.Nodes.Single(node => node.Id == "other").Content.OfType<CompiledContent.Text>().Single().Value, Is.EqualTo("Other"));
    }

    [Test]
    public void Move_sibling_reorders_only_toolbar_buttons_and_keeps_their_authored_spans()
    {
        const string source = "<div><div id=\"tools\" data-gubb-toolbar=\"true\">\n  <button id=\"one\" class=\"first\">One</button>\n  <button id=\"two\" class=\"second\">Two</button>\n</div><p>keep</p></div>";
        CompiledUiDescription model = HtmlUiCompiler.Compile(source, "toolbar.html");
        string edited = DesignerSourceEdits.MoveSibling(source, model, IndexOf(model, "one"), IndexOf(model, "two"), before: false);
        CompiledUiDescription updated = HtmlUiCompiler.Compile(edited, "toolbar.html");

        Assert.That(Ids(updated), Is.EqualTo(new[] { null, "tools", "two", "one", null }));
        Assert.That(edited, Does.Contain("<button id=\"two\" class=\"second\">Two</button>\n  <button id=\"one\" class=\"first\">One</button>"));
        Assert.That(edited, Does.Contain("<p>keep</p>"));
    }

    [TestCase("before")]
    [TestCase("between")]
    [TestCase("after")]
    public void Insert_subtree_preserves_every_existing_source_span_and_parent_index(string position)
    {
        const string source = "<div id=\"outer\">\r\n  <div id=\"parent\">\r\n    <p id=\"first\">First</p>\r\n    <p id=\"last\">Last</p>\r\n  </div>\r\n  <footer>Outside</footer>\r\n</div>";
        CompiledUiDescription original = HtmlUiCompiler.Compile(source, "form.html");
        CompiledUiDescription addition = HtmlUiCompiler.Compile("<div id=\"outer\"><div id=\"parent\"><button id=\"new\">New</button></div></div>", "new.html");
        int parent = IndexOf(original, "parent");
        int first = IndexOf(original, "first");
        int newNode = IndexOf(addition, "new");
        string inserted = position switch
        {
            "before" => DesignerSourceEdits.InsertSubtree(source, original, parent, null, addition, newNode, originalBeforeIndex: first),
            "between" => DesignerSourceEdits.InsertSubtree(source, original, parent, first, addition, newNode),
            _ => DesignerSourceEdits.InsertSubtree(source, original, parent, null, addition, newNode)
        };
        string[] spans = ["<div id=\"outer\">", "<div id=\"parent\">", "<p id=\"first\">First</p>",
            "<p id=\"last\">Last</p>", "</div>\r\n  <footer>Outside</footer>", "<footer>Outside</footer>", "</div>"];
        int previous = -1;
        foreach (string span in spans)
        {
            int current = inserted.IndexOf(span, previous + 1, StringComparison.Ordinal);
            Assert.That(current, Is.GreaterThan(previous), $"Existing source span moved or changed: {span}");
            previous = current;
        }
        CompiledUiDescription result = HtmlUiCompiler.Compile(inserted, "form.html");
        int resultParent = IndexOf(result, "parent");
        string[] childIds = result.Nodes[resultParent].Content.OfType<CompiledContent.Node>()
            .Select(child => result.Nodes[child.Index].Id ?? "").ToArray();
        Assert.That(childIds, Is.EqualTo(position switch
        {
            "before" => new[] { "new", "first", "last" },
            "between" => new[] { "first", "new", "last" },
            _ => new[] { "first", "last", "new" }
        }));
        Assert.That(result.Nodes.Single(node => node.Id == "first").Content.OfType<CompiledContent.Text>().Single().Value, Is.EqualTo("First"));
        Assert.That(result.Nodes.Single(node => node.Id == "last").Content.OfType<CompiledContent.Text>().Single().Value, Is.EqualTo("Last"));
    }

    [Test]
    public void Insert_subtree_rejects_conflicting_non_direct_stale_and_menu_anchors()
    {
        const string source = "<div id=\"parent\"><section id=\"nested\"><p id=\"child\">Child</p></section><p id=\"sibling\">Sibling</p></div>";
        CompiledUiDescription original = HtmlUiCompiler.Compile(source, "form.html");
        CompiledUiDescription addition = HtmlUiCompiler.Compile("<div id=\"parent\"><button id=\"new\">New</button></div>", "new.html");
        int parent = IndexOf(original, "parent"), child = IndexOf(original, "child"), sibling = IndexOf(original, "sibling"), newNode = IndexOf(addition, "new");
        Assert.Throws<InvalidDataException>(() => DesignerSourceEdits.InsertSubtree(source, original, parent, sibling, addition, newNode, originalBeforeIndex: child));
        Assert.Throws<InvalidDataException>(() => DesignerSourceEdits.InsertSubtree(source, original, parent, child, addition, newNode));
        Assert.Throws<InvalidDataException>(() => DesignerSourceEdits.InsertSubtree(source.Replace("id=\"sibling\"", "id=\"changed\"", StringComparison.Ordinal), original, parent, sibling, addition, newNode));

        const string validMenu = "<div id=\"parent\"><ul id=\"menu\" data-gubb-menubar=\"true\" role=\"menubar\" aria-label=\"Application\"><li role=\"none\"><button type=\"button\" id=\"head\" role=\"menuitem\" aria-haspopup=\"menu\" aria-expanded=\"false\">Menu</button><ul role=\"menu\" aria-labelledby=\"head\" hidden><li role=\"none\"><button type=\"button\" role=\"menuitem\" data-gubb-command=\"run\">Run</button></li></ul></li></ul></div>";
        const string menuAdditionSource = "<div id=\"parent\"><button id=\"new\">New</button></div>";
        CompiledUiDescription menuModel = HtmlUiCompiler.Compile(validMenu, "menu.html");
        CompiledUiDescription menuAddition = HtmlUiCompiler.Compile(menuAdditionSource, "new.html");
        InvalidDataException menuError = Assert.Throws<InvalidDataException>(() =>
            DesignerSourceEdits.InsertSubtree(validMenu, menuModel, IndexOf(menuModel, "parent"),
                IndexOf(menuModel, "menu"), menuAddition, IndexOf(menuAddition, "new")))!;
        Assert.That(menuError.Message, Does.Contain("Authored menu structure"));
    }

    [Test]
    public void Designer_frame_configuration_compiles_css_and_rejects_important_declarations()
    {
        var (description, sheet) = DesignerFrameConfiguration.CompileCss(".caption { color: #123456; }", "frame.css");
        Assert.That(description.Rules, Has.Count.EqualTo(1));
        Assert.That(sheet, Is.Not.Null);
        InvalidDataException error = Assert.Throws<InvalidDataException>(() =>
            DesignerFrameConfiguration.CompileCss(".caption { color: red !important; }", "frame.css"))!;
        Assert.That(error.Message, Does.Contain("!important"));
        Assert.Throws<InvalidDataException>(() => DesignerFrameConfiguration.CompileCss(new string('x', 1_048_577), "large.css"));
    }

    [TestCase(UiFrameMode.Native)]
    [TestCase(UiFrameMode.Frameless)]
    [TestCase(UiFrameMode.GubbDrawn)]
    public void Designer_frame_preview_publishes_exact_fractional_client_pixels(UiFrameMode mode)
    {
        using var preview = new DesignerFramePreview();
        var prepared = preview.PrepareConfigurationWithClientPixels(mode, [SuppliedThemes.Gubb], null,
            101, 77, 1.25, "Preview", active: true, hoveredButton: 0, pressedButton: 0);
        preview.PublishConfiguration(prepared);

        Assert.That(preview.Mode, Is.EqualTo(mode));
        Assert.That(preview.ClientBounds.Width * 1.25, Is.EqualTo(101).Within(1e-10));
        Assert.That(preview.ClientBounds.Height * 1.25, Is.EqualTo(77).Within(1e-10));
        if (mode == UiFrameMode.GubbDrawn)
        {
            Assert.That(prepared.Geometry!.ContentPixelWidth, Is.EqualTo(101));
            Assert.That(prepared.Geometry.ContentPixelHeight, Is.EqualTo(77));
        }
        else Assert.That(prepared.Geometry, Is.Null);
    }

    [Test]
    public void Designer_frame_preview_rejects_foreign_or_invalid_candidates_without_replacing_current_state()
    {
        using var first = new DesignerFramePreview();
        using var second = new DesignerFramePreview();
        var accepted = first.PrepareConfiguration(UiFrameMode.GubbDrawn, [SuppliedThemes.Gubb], null,
            new LogicalBounds(0, 0, 320, 240), 1.25, "Original", true, 0, 0);
        first.PublishConfiguration(accepted);
        LogicalBounds oldSurface = first.SurfaceBounds;
        var foreign = second.PrepareConfiguration(UiFrameMode.Frameless, [SuppliedThemes.Gubb], null,
            new LogicalBounds(0, 0, 120, 90), 1, "Foreign", true, 0, 0);
        Assert.Throws<ArgumentException>(() => first.PublishConfiguration(foreign));
        Assert.Throws<ArgumentOutOfRangeException>(() => first.PrepareConfiguration(UiFrameMode.Native, [SuppliedThemes.Gubb], null,
            new LogicalBounds(0, 0, 1, 1), double.NaN, "Invalid", true, 0, 0));
        Assert.That(first.Mode, Is.EqualTo(UiFrameMode.GubbDrawn));
        Assert.That(first.SurfaceBounds, Is.EqualTo(oldSurface));
        Assert.Throws<InvalidOperationException>(() => Task.Run(() => _ = first.Mode).GetAwaiter().GetResult());
        first.Dispose();
        Assert.Throws<ObjectDisposedException>(() => _ = first.Mode);
    }

    [Test]
    public void Invalid_edits_fail_closed_for_unsupported_properties_and_nonmatching_operations()
    {
        const string source = "<div><button id=\"save\">Save</button><label id=\"label\">Label</label></div>";
        CompiledUiDescription model = HtmlUiCompiler.Compile(source, "form.html");

        Assert.Throws<InvalidDataException>(() => DesignerSourceEdits.SetInlineStyleProperty(source, model, IndexOf(model, "save"), "margin", "1px"));
        Assert.Throws<InvalidDataException>(() => DesignerSourceEdits.ReplaceCaption(source, model, IndexOf(model, null), "root caption"));
        Assert.Throws<InvalidDataException>(() => DesignerSourceEdits.MoveSibling(source, model, IndexOf(model, "save"), IndexOf(model, "label"), before: true));
        Assert.Throws<ArgumentException>(() => DesignerSourceEdits.ReplaceCaption(source, model, IndexOf(model, "save"), "bad\ud800"));
    }

    [Test]
    public void Bound_source_edits_retain_declarations_and_literal_defaults()
    {
        const string source = "<div id=\"form\" data-gubb-model=\"Example.Model\"><label id=\"name\" data-gubb-bind-text=\"Name\">Default name</label><input id=\"entry\" type=\"text\" value=\"Initial value\" data-gubb-bind-value=\"Name\"></div>";
        HtmlBindingPlan? plan = null;
        CompiledUiDescription model = HtmlUiCompiler.CompileWithBindings(source, "form.html", includeSourceMap: true,
            bindings: observed => plan = observed);
        Assert.That(plan, Is.Not.Null);
        Assert.That(plan!.Declarations.Select(declaration => declaration.TargetId), Is.EqualTo(new[] { "name", "entry" }));

        string captionEdit = DesignerSourceEdits.ReplaceCaption(source, model, IndexOf(model, "name"), "Edited default");
        Assert.That(captionEdit, Does.Contain("data-gubb-bind-text=\"Name\">Edited default</label>"));
        Assert.That(HtmlUiCompiler.CompileWithBindings(captionEdit, "form.html", true, _ => { }).Nodes
            .Single(node => node.Id == "name").Content.OfType<CompiledContent.Text>().Single().Value, Is.EqualTo("Edited default"));

        CompiledUiDescription captionModel = HtmlUiCompiler.CompileWithBindings(captionEdit, "form.html", true, _ => { });
        string renamed = DesignerSourceEdits.SetAuthoredIdOrClass(captionEdit, captionModel, IndexOf(captionModel, "entry"), "id", "renamed-entry");
        Assert.That(renamed, Does.Contain("id=\"renamed-entry\" type=\"text\" value=\"Initial value\" data-gubb-bind-value=\"Name\""));

        CompiledUiDescription renamedModel = HtmlUiCompiler.CompileWithBindings(renamed, "form.html", true, _ => { });
        string removed = DesignerSourceEdits.RemoveSubtree(renamed, renamedModel, IndexOf(renamedModel, "renamed-entry"));
        Assert.That(removed, Does.Not.Contain("data-gubb-bind-value"));
        Assert.That(removed, Does.Contain("data-gubb-model=\"Example.Model\""));
        Assert.That(HtmlUiCompiler.CompileWithBindings(removed, "form.html", true, _ => { }).Nodes
            .Single(node => node.Id == "name").Content.OfType<CompiledContent.Text>().Single().Value, Is.EqualTo("Edited default"));
    }

    [Test]
    public void Typed_partial_binding_survives_primary_document_edit_save_and_reopen()
    {
        using var directory = new TemporaryDirectory();
        string partialDirectory = Path.Combine(directory.Path, "partials");
        Directory.CreateDirectory(partialDirectory);
        string mainPath = Path.Combine(directory.Path, "order.html");
        string partialPath = Path.Combine(partialDirectory, "address.html");
        const string source = "<div id=\"order\" data-gubb-model=\"Example.OrderModel\"><label id=\"heading\">Order default</label><div id=\"address\" data-gubb-include=\"partials/address.html\" data-gubb-bind-model=\"ShippingAddress\"></div></div>";
        const string partial = "<div data-gubb-model=\"Example.AddressModel\"><input id=\"street\" type=\"text\" value=\"Street default\" data-gubb-bind-value=\"Street\"></div>";
        File.WriteAllText(mainPath, source, new UTF8Encoding(false));
        File.WriteAllText(partialPath, partial, new UTF8Encoding(false));
        byte[] originalPartialBytes = File.ReadAllBytes(partialPath);

        HtmlBindingPlan? initialPlan = null;
        var initial = HtmlUiCompiler.CompileWithRelativeCss(source, mainPath, includeSourceMap: true,
            projectRoot: directory.Path, bindings: plan => initialPlan = plan);
        Assert.That(initialPlan, Is.Not.Null);
        Assert.That(initialPlan!.RootId, Is.EqualTo("order"));
        Assert.That(initialPlan.ModelType, Is.EqualTo("Example.OrderModel"));
        Assert.That(initialPlan.Partials, Has.Count.EqualTo(1));
        Assert.That(initialPlan.Partials.Single().ModelMember, Is.EqualTo("ShippingAddress"));
        Assert.That(initialPlan.Partials.Single().Declarations.Single().TargetId, Is.EqualTo("street"));

        string edited = DesignerSourceEdits.ReplaceCaption(source, initial.Description, IndexOf(initial.Description, "heading"), "Edited order");
        using (DesignerSourceFile.StagedFile staged = DesignerSourceFile.Stage(mainPath, edited, hasBom: false, 1_000_000))
            staged.Replace();

        DesignerSourceFile.Snapshot reopened = DesignerSourceFile.Capture(mainPath, 1_000_000);
        Assert.That(reopened.Source, Is.EqualTo(edited));
        Assert.That(reopened.Source, Does.Contain("id=\"order\" data-gubb-model=\"Example.OrderModel\""));
        Assert.That(reopened.Source, Does.Contain("data-gubb-include=\"partials/address.html\" data-gubb-bind-model=\"ShippingAddress\""));
        Assert.That(reopened.Source, Does.Contain("Edited order</label>"));
        Assert.That(File.ReadAllBytes(partialPath), Is.EqualTo(originalPartialBytes));

        HtmlBindingPlan? reopenedPlan = null;
        var reopenedCompilation = HtmlUiCompiler.CompileWithRelativeCss(reopened.Source!, mainPath, includeSourceMap: true,
            projectRoot: directory.Path, bindings: plan => reopenedPlan = plan);
        Assert.That(reopenedPlan, Is.Not.Null);
        Assert.That(reopenedPlan!.Partials, Has.Count.EqualTo(1));
        HtmlBindingPlan.Partial address = reopenedPlan.Partials.Single();
        Assert.That(address.RootId, Is.EqualTo("address"));
        Assert.That(address.ModelMember, Is.EqualTo("ShippingAddress"));
        Assert.That(address.ModelType, Is.EqualTo("Example.AddressModel"));
        Assert.That(address.Declarations.Select(declaration => (declaration.TargetId, declaration.PropertyName)),
            Is.EqualTo(new[] { ("street", "Street") }));
        Assert.That(reopenedCompilation.Description.Nodes.Single(node => node.Id == "heading")
            .Content.OfType<CompiledContent.Text>().Single().Value, Is.EqualTo("Edited order"));
        Assert.That(File.ReadAllBytes(partialPath), Is.EqualTo(originalPartialBytes));
    }

    [Test]
    public void DataGrid_designer_save_round_trips_canonical_compiled_model()
    {
        const string json = "{ \"rows\" : [[\"<part>&\\\" item\", \"\"], [\"second\", \"third\"]], \"columns\" : [{ \"width\" : 40, \"header\" : \"Product <&>\" }, { \"header\" : \"Cost\", \"width\" : 90.5 }] }";
        string source = DataGridSource(json);
        CompiledUiDescription description = HtmlUiCompiler.Compile(source, "grid.html");
        string expected = DataGridCompiledModel.Parse(json).ToCanonicalJson();
        Assert.That(DataGridModel(description), Is.EqualTo(expected));

        using var directory = new TemporaryDirectory();
        string path = Path.Combine(directory.Path, "grid.html");
        File.WriteAllText(path, "<div id=\"old\"></div>", new UTF8Encoding(false));
        string saved = Program.HtmlSourceWriter.Write(description, authoredSource: source, authoredDescription: description);
        using (DesignerSourceFile.StagedFile staged = DesignerSourceFile.Stage(path, saved, hasBom: false, 1_000_000))
            staged.Replace();

        DesignerSourceFile.Snapshot reopened = DesignerSourceFile.Capture(path, 1_000_000);
        CompiledUiDescription reopenedDescription = HtmlUiCompiler.Compile(reopened.Source!, path);
        Assert.That(DataGridModel(reopenedDescription), Is.EqualTo(expected));
        using JsonDocument canonical = JsonDocument.Parse(expected);
        Assert.That(canonical.RootElement.GetProperty("columns")[0].GetProperty("header").GetString(), Is.EqualTo("Product <&>"));
        Assert.That(canonical.RootElement.GetProperty("rows")[0][0].GetString(), Is.EqualTo("<part>&\" item"));
        Assert.That(canonical.RootElement.GetProperty("rows")[0][1].GetString(), Is.Empty);
    }

    [Test]
    public void DataGrid_designer_rejects_invalid_models_without_replacing_destination()
    {
        const string valid = "{\"columns\":[{\"header\":\"A\",\"width\":40}],\"rows\":[[\"ok\"]]}";
        string source = DataGridSource(valid);
        CompiledUiDescription description = HtmlUiCompiler.Compile(source, "grid.html");
        string[] invalidModels =
        [
            "{\"columns\":[{\"header\":\"A\",\"width\":40}],\"columns\":[],\"rows\":[]}",
            "{\"Columns\":[{\"header\":\"A\",\"width\":40}],\"rows\":[]}",
            "{\"columns\":[{\"header\":\"A\",\"width\":0}],\"rows\":[]}",
            "{\"columns\":[{\"header\":\"A\",\"width\":40}],\"rows\":[[\"one\",\"extra\"]]}",
            "{\"columns\":[{\"header\":\"A\\nB\",\"width\":40}],\"rows\":[]}",
            "{\"columns\":[{\"header\":\"A\",\"width\":40}],\"rows\":[[7]]}",
            "{\"columns\":[{\"header\":\"" + new string('x', 1_048_577) + "\",\"width\":40}],\"rows\":[]}"
        ];
        using var directory = new TemporaryDirectory();
        string path = Path.Combine(directory.Path, "grid.html");
        byte[] sentinel = Encoding.UTF8.GetBytes("existing destination bytes");

        for (int modelIndex = 0; modelIndex < invalidModels.Length; modelIndex++)
        {
            string invalid = invalidModels[modelIndex];
            File.WriteAllBytes(path, sentinel);
            CompiledUiDescription invalidDescription = WithDataGridModel(description, invalid);
            InvalidDataException error = Assert.Throws<InvalidDataException>(() =>
            {
                string output = Program.HtmlSourceWriter.Write(invalidDescription);
                using DesignerSourceFile.StagedFile staged = DesignerSourceFile.Stage(path, output, hasBom: false, 1_000_000);
                staged.Replace();
            })!;

            if (modelIndex == invalidModels.Length - 1)
                Assert.That(error.Message, Is.EqualTo("A compiled DataGrid requires a nested div, id, one model string, and no content, events or instance boundary."));
            else
                Assert.That(error.Message, Is.EqualTo("The compiled DataGrid model for 'grid' is invalid."));
            Assert.That(File.ReadAllBytes(path), Is.EqualTo(sentinel));
        }
    }

    [Test]
    public void Source_capture_and_stage_preserve_utf8_bom_and_crlf_and_replace_only_when_committed()
    {
        using var directory = new TemporaryDirectory();
        string path = Path.Combine(directory.Path, "form.html");
        const string before = "<div>Before</div>\r\n";
        const string after = "<div>After</div>\r\n";
        byte[] original = [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(before)];
        File.WriteAllBytes(path, original);
        DesignerSourceFile.Snapshot captured = DesignerSourceFile.Capture(path, 1024);

        Assert.That(captured.Source, Is.EqualTo(before));
        Assert.That(captured.HasUtf8Bom, Is.True);
        using (DesignerSourceFile.StagedFile staged = DesignerSourceFile.Stage(path, after, hasBom: true, 1024))
        {
            Assert.That(File.ReadAllBytes(path), Is.EqualTo(original));
            Assert.That(staged.Snapshot.HasUtf8Bom, Is.True);
            staged.Replace();
        }

        Assert.That(File.ReadAllBytes(path), Is.EqualTo([.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(after)]));
        Assert.That(DesignerSourceFile.Capture(path, 1024).Source, Is.EqualTo(after));
    }

    [Test]
    [Platform("Win")]
    public void Staged_replace_failure_keeps_existing_destination_and_dispose_removes_temporary_file()
    {
        using var directory = new TemporaryDirectory();
        string path = Path.Combine(directory.Path, "form.html");
        byte[] original = "existing source"u8.ToArray();
        File.WriteAllBytes(path, original);
        string[] before = Directory.GetFiles(directory.Path);

        using (DesignerSourceFile.StagedFile staged = DesignerSourceFile.Stage(path, "replacement", hasBom: false, 1024))
        {
            Assert.That(Directory.GetFiles(directory.Path), Has.Length.EqualTo(before.Length + 1));
            using var denyDelete = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            Exception caughtException = Assert.Catch<Exception>(() => staged.Replace())!;
            Assert.That(caughtException, Is.TypeOf<IOException>().Or.TypeOf<UnauthorizedAccessException>());
            Assert.That(File.ReadAllBytes(path), Is.EqualTo(original));
        }

        Assert.That(Directory.GetFiles(directory.Path), Is.EqualTo(before));
        Assert.That(File.ReadAllBytes(path), Is.EqualTo(original));
    }

    private static int IndexOf(CompiledUiDescription model, string? id) =>
        model.Nodes.Select((node, index) => (node, index)).Single(pair => pair.node.Id == id).index;

    private static string DataGridSource(string json) =>
        "<div id=\"form\"><div id=\"grid\" data-gubb-datagrid=\"true\" data-gubb-datagrid-model=\"" + WebUtility.HtmlEncode(json) + "\"></div></div>";

    private static string DataGridModel(CompiledUiDescription description) =>
        (string)description.Nodes.Single(node => node.Id == "grid").Properties.Single(property => property.Key == "model").Value.Value!;

    private static CompiledUiDescription WithDataGridModel(CompiledUiDescription description, string json)
    {
        CompiledNodeDefinition[] nodes = description.Nodes.ToArray();
        int index = IndexOf(description, "grid");
        CompiledNodeDefinition node = nodes[index];
        CompiledPropertyValue[] properties = node.Properties.Select(property => property.Key == "model"
            ? new CompiledPropertyValue("model", CompiledValue.From(json)) : property).ToArray();
        nodes[index] = new CompiledNodeDefinition(node.Kind, node.Id, node.Tag, node.Classes, properties,
            node.InlineStyle, node.Content, node.Events, node.IsInstanceBoundary);
        return new CompiledUiDescription(nodes, description.Rules, description.RootNodeIndex, description.SourceMap);
    }

    private static string?[] Ids(CompiledUiDescription model) => model.Nodes.Select(node => node.Id).ToArray();

    private sealed class TemporaryDirectory : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("gubb-designer-");
        internal string Path => _directory.FullName;
        public void Dispose() => _directory.Delete(recursive: true);
    }
}
