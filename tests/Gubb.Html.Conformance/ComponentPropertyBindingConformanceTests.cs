using Gubb.Compilation;
using Gubb.Html;
using Gubb.Xaml;
using NUnit.Framework;

namespace Gubb.Html.Conformance;

[TestFixture]
public sealed class ComponentPropertyBindingConformanceTests
{
    private const string ComponentType = "Gubb.Html.Conformance.ComponentDeclarationTests.LibraryControl";

    [Test]
    public void Html_component_properties_generate_one_way_and_descriptor_bindings()
    {
        using var project = new TemporaryProject();
        string path = project.Write("Form.html", "<div id=\"form\" data-gubb-model=\"Sample.Model\"><div id=\"control\" data-gubb-component=\"library-control\" data-gubb-bind-caption=\"Caption\" data-gubb-bind-value=\"Count\"></div></div>");
        HtmlBindingPlan? plan = null;

        var result = HtmlUiCompiler.CompileRelativeHtmlFile(path, "Form.html", includeSourceMap: true,
            projectRoot: project.Root, bindings: bindingPlan => plan = bindingPlan,
            componentDeclarations: Declarations());
        string generated = plan!.GenerateCSharp("Example.ComponentBindings");

        Assert.That(result.Description.Nodes.Single(node => node.Id == "control").Properties
            .Single(property => property.Key == "component-key").Value.Value, Is.EqualTo("sample.library-control"));
        Assert.That(generated, Does.Contain($"form.Find<global::{ComponentType}>(\"control\")"));
        Assert.That(generated, Does.Contain("UiBinding.BindOneWayOwned"));
        Assert.That(generated, Does.Contain(".Caption = v"));
        Assert.That(generated, Does.Contain("UiBinding.BindTwoWayOwned"));
        Assert.That(generated, Does.Contain($"global::{ComponentType}.ValueProperty"));
    }

    [Test]
    public void Explicit_component_visible_property_takes_precedence_over_element_visibility()
    {
        using var project = new TemporaryProject();
        string path = project.Write("Form.html", "<div id=\"form\" data-gubb-model=\"Sample.Model\"><div id=\"control\" data-gubb-component=\"visibility-control\" data-gubb-bind-visible=\"Shown\"></div></div>");
        HtmlBindingPlan? plan = null;
        var declarations = new GubbComponentDeclarations(
        [new("sample.visibility-control", "Example", ComponentType, [], [new("Visible", "VisibilityProperty")])]);

        _ = HtmlUiCompiler.CompileRelativeHtmlFile(path, "Form.html", includeSourceMap: true,
            projectRoot: project.Root, bindings: bindingPlan => plan = bindingPlan,
            componentDeclarations: declarations);
        string generated = plan!.GenerateCSharp("Example.ComponentBindings");

        Assert.That(plan.Declarations.Single().TargetKind, Is.EqualTo("component-property"));
        Assert.That(generated, Does.Contain("BindTwoWayOwned"));
        Assert.That(generated, Does.Contain("VisibilityProperty"));
        Assert.That(generated, Does.Not.Contain("BindVisibleOwned"));
    }

    [Test]
    public void Button_bindings_reject_toggle_buttons_but_accept_button_inputs()
    {
        HtmlBindingPlan? plan = null;
        const string input = "<div id=\"form\" data-gubb-model=\"Samples.Model\"><input id=\"save\" type=\"button\" data-gubb-bind-caption=\"SaveCaption\" data-gubb-bind-command=\"SaveCommand\" /></div>";
        HtmlBindingPlan? inputPlan = null;
        _ = HtmlUiCompiler.CompileWithBindings(input, "Input.html", includeSourceMap: false,
            bindings: value => inputPlan = value);
        Assert.That(inputPlan!.Declarations.Select(item => item.TargetKind), Is.EqualTo(new[] { "button-caption", "button-command" }));

        const string toggle = "<div id=\"form\" data-gubb-model=\"Samples.Model\"><button id=\"save\" data-gubb-togglebutton=\"true\" data-gubb-bind-command=\"SaveCommand\">Save</button></div>";
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() =>
            HtmlUiCompiler.CompileWithBindings(toggle, "Toggle.html", includeSourceMap: true, bindings: value => plan = value))!;

        Assert.That(error.Message, Does.Contain("binding declaration is unsupported for this element or property"));
        Assert.That(error.Message, Does.Contain("Toggle.html(1,"));
    }

    [Test]
    public void Component_inherited_enabled_binding_uses_the_stock_route_without_a_declaration()
    {
        const string html = "<div id=\"form\" data-gubb-model=\"Sample.Model\"><div id=\"control\" data-gubb-component=\"example.rating\" data-gubb-bind-is-enabled=\"CanEdit\"></div></div>";
        HtmlBindingPlan? plan = null;
        CompiledUiDescription description = HtmlUiCompiler.CompileWithBindings(html, "Form.html", includeSourceMap: false,
            bindings: value => plan = value);

        Assert.That(description.Nodes.Single(node => node.Id == "control").Properties
            .Single(property => property.Key == "component-key").Value.Value, Is.EqualTo("example.rating"));
        Assert.That(plan!.Declarations.Single().TargetKind, Is.EqualTo("enabled"));

        FormBuildResult result = new([], new FormBindings("Sample.Model", new("Form.html", 1, 1),
            [new("control", "enabled", "CanEdit", "one-way", new("Form.html", 1, 65))]));
        HtmlBindingPlan externalPlan = result.ValidateAndCreateBindingPlan(description)!;
        Assert.That(externalPlan.Declarations.Single().TargetKind, Is.EqualTo("enabled"));

        using var project = new TemporaryProject();
        string xamlPath = project.Write("Form.xaml", "<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' x:Name='form' Model='Sample.Model'><Component x:Name='control' Key='example.rating' BindIsEnabled='CanEdit'/></View>");
        HtmlBindingPlan? xamlPlan = null;
        _ = XamlUiCompiler.CompileRelativeXamlFile(xamlPath, "Form.xaml", includeSourceMap: false,
            projectRoot: project.Root, bindings: value => xamlPlan = value);
        Assert.That(xamlPlan!.Declarations.Single().TargetKind, Is.EqualTo("enabled"));

        const string duplicate = "<div id=\"form\" data-gubb-model=\"Sample.Model\"><div id=\"control\" data-gubb-component=\"example.rating\" data-gubb-bind-enabled=\"First\" data-gubb-bind-is-enabled=\"Second\"></div></div>";
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.CompileWithBindings(
            duplicate, "Duplicate.html", includeSourceMap: true, bindings: null))!;
        Assert.That(error.Message, Does.Contain("Binding slot 'enabled' is declared more than once"));
    }

    [TestCase("Enabled")]
    [TestCase("IsEnabled")]
    [TestCase("isEnabled")]
    public void Template_exports_cannot_normalise_to_the_inherited_enabled_slot(string exportName)
    {
        string source = $"<div data-gubb-template=\"true\"><button id=\"action\" data-gubb-action-click=\"{exportName}\">Run</button></div>";

        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() =>
            HtmlUiCompiler.CompileWithBindings(source, "Template.html", includeSourceMap: true, bindings: null))!;

        Assert.That(error.Message, Does.Contain("conflicts with the inherited enabled binding"));
        Assert.That(error.Message, Does.Contain("Rename the export"));
        Assert.That(error.Message, Does.Contain("Template.html(1,"));
    }

    [Test]
    public void Compiled_template_fields_reject_general_and_text_modes_together()
    {
        const string source = "<div data-gubb-template=\"true\"><label id=\"name\" data-gubb-bind-text=\"Name\" data-gubb-bind-mode=\"one-way\" data-gubb-bind-text-mode=\"one-way\"></label></div>";

        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() =>
            HtmlUiCompiler.CompileWithBindings(source, "Template.html", includeSourceMap: true, bindings: null))!;

        Assert.That(error.Message, Does.Contain("data-gubb-bind-text-mode cannot be combined with data-gubb-bind-mode"));
        const string modeName = "data-gubb-bind-text-mode";
        int modeValueOffset = source.IndexOf(modeName, StringComparison.Ordinal) + modeName.Length + 2;
        Assert.That(error.Column, Is.EqualTo(modeValueOffset + 1));
    }

    [TestCase("Enabled")]
    [TestCase("IsEnabled")]
    public void Compiled_template_inputs_reject_enabled_exports_at_the_shared_boundary(string exportName)
    {
        CompiledUiDescription host = CreateComponentResourceHost();
        var source = new FormSourceLocation("External.form.json", 1, 1);
        var result = new FormBuildResult([], new FormBindings("Sample.Model", source,
            [new("control", "enabled", "CanRun", "one-way", source)]));

        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() =>
            result.ValidateAndCreateBindingPlan(host, resolveComponentResource: _ => CreateActionComponent(exportName)))!;

        Assert.That(error.Message, Does.Contain("conflicts with the inherited enabled binding"));
        Assert.That(error.Message, Does.Contain("Rename the export"));
    }

    [Test]
    public void External_form_can_bind_enabled_and_a_separate_exported_action()
    {
        CompiledUiDescription singleHost = CreateComponentResourceHost();
        var source = new FormSourceLocation("External.form.json", 1, 1);
        var existingBindings = new FormBuildResult([], new FormBindings("Sample.Model", source,
            [new("control", "enabled", "CanRun", "one-way", source),
             new("control", "save", "SaveCommand", "one-way", source)]));

        HtmlBindingPlan existingPlan = existingBindings.ValidateAndCreateBindingPlan(singleHost,
            resolveComponentResource: _ => CreateActionComponent("Save"))!;

        Assert.That(existingPlan.Declarations.Select(declaration => declaration.TargetKind),
            Is.EqualTo(new[] { "enabled", "button-command" }));

        CompiledUiDescription host = CreateSiblingActionComponentResourceHost();
        CompiledUiDescription component = CreateActionComponent("Save");
        var firstPlacementSource = new FormSourceLocation("FirstPlacement.form.json", 2, 3);
        var secondPlacementSource = new FormSourceLocation("SecondPlacement.form.json", 4, 5);
        CompiledUiDescription? Resolve(string resourceName) => resourceName == "Example.Action.gubb" ? component : null;

        InvalidDataException missingWithoutBindingData = Assert.Throws<InvalidDataException>(() =>
            new FormBuildResult([]).ValidateAndCreateBindingPlan(host, resolveComponentResource: Resolve))!;
        Assert.That(missingWithoutBindingData.Message, Does.Contain("target 'control'"));

        var noDeclarations = new FormBuildResult([], new FormBindings("Sample.Model", source, []));
        HtmlCompilationException missingWithoutDeclarations = Assert.Throws<HtmlCompilationException>(() =>
            noDeclarations.ValidateAndCreateBindingPlan(host, resolveComponentResource: Resolve))!;
        Assert.That(missingWithoutDeclarations.Message, Does.Contain("External.form.json(1,1)"));
        Assert.That(missingWithoutDeclarations.Message, Does.Contain("target 'control'"));

        FormBindingPlacement secondAction = ActionPlacement("secondScope", secondPlacementSource);
        var oneWiredSibling = new FormBuildResult([], new FormBindings("Sample.Model", source,
            [new("status", "text", "Status", "one-way", source)])
        {
            Placements = [ActionPlacement("firstScope", firstPlacementSource, bindAction: false), secondAction]
        });
        HtmlCompilationException missingBesideWiredSibling = Assert.Throws<HtmlCompilationException>(() =>
            oneWiredSibling.ValidateAndCreateBindingPlan(host, resolveComponentResource: Resolve))!;
        Assert.That(missingBesideWiredSibling.Message, Does.Contain("FirstPlacement.form.json(2,3)"));
        Assert.That(missingBesideWiredSibling.Message, Does.Contain("target 'control'"));

        var firstWiredSibling = new FormBuildResult([], new FormBindings("Sample.Model", source,
            [new("status", "text", "Status", "one-way", source)])
        {
            Placements = [ActionPlacement("firstScope", firstPlacementSource),
                ActionPlacement("secondScope", secondPlacementSource, bindAction: false)]
        });
        HtmlCompilationException missingAtSecondSibling = Assert.Throws<HtmlCompilationException>(() =>
            firstWiredSibling.ValidateAndCreateBindingPlan(host, resolveComponentResource: Resolve))!;
        Assert.That(missingAtSecondSibling.Message, Does.Contain("SecondPlacement.form.json(4,5)"));
        Assert.That(missingAtSecondSibling.Message, Does.Contain("target 'control'"));

        var bothActionsWired = new FormBuildResult([], new FormBindings("Sample.Model", source,
            [new("status", "text", "Status", "one-way", source)])
        {
            Placements = [ActionPlacement("firstScope", firstPlacementSource), secondAction]
        });
        HtmlBindingPlan plan = bothActionsWired.ValidateAndCreateBindingPlan(host, resolveComponentResource: Resolve)!;

        Assert.That(plan.Declarations.Select(declaration => declaration.TargetId), Is.EqualTo(new[] { "status" }));
        Assert.That(plan.Partials.SelectMany(partial => partial.Declarations)
            .Select(declaration => (declaration.TargetId, declaration.TargetKind)),
            Is.EqualTo(new[] { ("control", "button-command"), ("control", "button-command") }));
    }

    private static FormBindingPlacement ActionPlacement(string instanceId, FormSourceLocation source, bool bindAction = true) =>
        new(instanceId, instanceId + "Model", source, "Sample.Model", source,
            bindAction ? [new("control", "save", "SaveCommand", "one-way", source)] : []);

    private static CompiledUiDescription CreateSiblingActionComponentResourceHost() => new(
    [
        new CompiledNodeDefinition("element", id: "form", tag: "div", content:
            [CompiledContent.Child(1), CompiledContent.Child(2), CompiledContent.Child(4)]),
        new CompiledNodeDefinition("label", id: "status", tag: "label", content: [CompiledContent.TextRun("Ready")]),
        new CompiledNodeDefinition("element", id: "firstScope", tag: "div", content: [CompiledContent.Child(3)], isInstanceBoundary: true),
        new CompiledNodeDefinition("element", id: "control", properties:
            [new("component-resource", CompiledValue.From("Example.Action.gubb"))]),
        new CompiledNodeDefinition("element", id: "secondScope", tag: "div", content: [CompiledContent.Child(5)], isInstanceBoundary: true),
        new CompiledNodeDefinition("element", id: "control", properties:
            [new("component-resource", CompiledValue.From("Example.Action.gubb"))])
    ]);

    private static CompiledUiDescription CreateActionComponent(string actionName) => new(
    [
        new CompiledNodeDefinition("element", id: "root", tag: "div", content: [CompiledContent.Child(1)]),
        new CompiledNodeDefinition("button", id: "action", properties:
            [new("component-action-click", CompiledValue.From(actionName))])
    ]);

    private static CompiledUiDescription CreateComponentResourceHost() => new(
    [
        new CompiledNodeDefinition("element", id: "form", tag: "div", content: [CompiledContent.Child(1)]),
        new CompiledNodeDefinition("element", id: "control", properties:
            [new("component-resource", CompiledValue.From("Example.Action.gubb"))])
    ]);

    [Test]
    public void Xaml_component_key_and_named_elements_share_component_binding_emission()
    {
        using var project = new TemporaryProject();
        const string source = "<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' x:Name='form' Model='Sample.Model'><Component x:Name='control' Key='library-control' BindCaption='Caption' BindValue='Count'/></View>";
        string path = project.Write("Form.xaml", source);
        HtmlBindingPlan? plan = null;

        var result = XamlUiCompiler.CompileRelativeXamlFile(path, "Form.xaml", includeSourceMap: true,
            projectRoot: project.Root, bindings: bindingPlan => plan = bindingPlan,
            componentDeclarations: Declarations());

        Assert.That(result.Description.Nodes.Single(node => node.Id == "control").Properties
            .Single(property => property.Key == "component-key").Value.Value, Is.EqualTo("sample.library-control"));
        Assert.That(plan!.GenerateCSharp("Example.XamlComponentBindings"), Does.Contain($"global::{ComponentType}.ValueProperty"));
    }

    [Test]
    public void Xaml_visible_binding_uses_the_existing_owned_hide_and_preserves_component_properties()
    {
        using var project = new TemporaryProject();
        string path = project.Write("Form.xaml", "<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' x:Name='form' Model='Sample.Model'><Label x:Name='status' BindVisible='Shown'/><ScrollPanel x:Name='pane' ViewportHeight='120' BindVisible='Shown' BindVisibleMode='one-way'><Label x:Name='inside'/></ScrollPanel><Component x:Name='control' Key='library-control' BindVisible='Shown'/><Component x:Name='declared' Key='visibility-control' BindVisible='Shown'/></View>");
        HtmlBindingPlan? plan = null;
        var declarations = new GubbComponentDeclarations(
        [
            new("sample.library-control", "Example", ComponentType, [], [new("Caption", null)]),
            new("sample.visibility-control", "Example", ComponentType, [], [new("Visible", "VisibilityProperty")])
        ]);

        _ = XamlUiCompiler.CompileRelativeXamlFile(path, "Form.xaml", includeSourceMap: true,
            projectRoot: project.Root, bindings: bindingPlan => plan = bindingPlan,
            componentDeclarations: declarations);

        Assert.That(plan!.Declarations.Select(binding => (binding.TargetId, binding.TargetKind, binding.PropertyName, binding.Mode)),
            Is.EqualTo(new[]
            {
                ("status", "visible", "Shown", "one-way"),
                ("pane", "visible", "Shown", "one-way"),
                ("control", "visible", "Shown", "one-way"),
                ("declared", "component-property", "Shown", "two-way")
            }));
        string generated = plan.GenerateCSharp("Example.XamlVisibilityBindings");
        Assert.That(generated, Does.Contain("UiBinding.BindVisibleOwned"));
        Assert.That(generated, Does.Contain("VisibilityProperty"));

        const string twoWaySource = "<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' x:Name='form' Model='Sample.Model'><Label x:Name='status' BindVisible='Shown' BindVisibleMode='two-way'/></View>";
        string twoWay = project.Write("TwoWay.xaml", twoWaySource);
        HtmlCompilationException modeError = Assert.Throws<HtmlCompilationException>(() =>
            XamlUiCompiler.CompileRelativeXamlFile(twoWay, "TwoWay.xaml", includeSourceMap: true, projectRoot: project.Root))!;
        Assert.That(modeError.Message, Does.Contain("does not support BindVisible in two-way mode"));
        Assert.That(modeError.Column, Is.EqualTo(twoWaySource.IndexOf("BindVisibleMode", StringComparison.Ordinal) + 1));

        var readOnlyVisible = new GubbComponentDeclarations(
        [new("sample.readonly-visible", "Example", ComponentType, [], [new("Visible", null)])]);
        const string componentModeSource = "<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' x:Name='form' Model='Sample.Model'><Component x:Name='control' Key='readonly-visible' BindVisible='Shown' BindVisibleMode='two-way'/></View>";
        string componentModePath = project.Write("ComponentMode.xaml", componentModeSource);
        HtmlCompilationException componentModeError = Assert.Throws<HtmlCompilationException>(() =>
            XamlUiCompiler.CompileRelativeXamlFile(componentModePath, "ComponentMode.xaml", includeSourceMap: true,
                projectRoot: project.Root, componentDeclarations: readOnlyVisible))!;
        Assert.That(componentModeError.Message, Does.Contain("has no two-way binding descriptor"));
        Assert.That(componentModeError.Column, Is.EqualTo(componentModeSource.IndexOf("BindVisibleMode", StringComparison.Ordinal) + 1));

        const string missingNameSource = "<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' x:Name='form' Model='Sample.Model'><Label BindVisible='Shown'/></View>";
        string missingName = project.Write("MissingName.xaml", missingNameSource);
        HtmlCompilationException nameError = Assert.Throws<HtmlCompilationException>(() =>
            XamlUiCompiler.CompileRelativeXamlFile(missingName, "MissingName.xaml", includeSourceMap: true, projectRoot: project.Root))!;
        Assert.That(nameError.Message, Does.Contain("requires x:Name"));

        string missingScope = project.Write("MissingScope.xaml", "<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' x:Name='form'><Label x:Name='status' BindVisible='Shown'/></View>");
        HtmlCompilationException scopeError = Assert.Throws<HtmlCompilationException>(() =>
            XamlUiCompiler.CompileRelativeXamlFile(missingScope, "MissingScope.xaml", includeSourceMap: true, projectRoot: project.Root))!;
        Assert.That(scopeError.Message, Does.Contain("Bindings require Model"));

        string unregisteredPath = project.Write("Unregistered.xaml", "<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' x:Name='form' Model='Sample.Model'><Component x:Name='control' Key='example.unregistered' BindVisible='Shown'/></View>");
        HtmlBindingPlan? unregisteredPlan = null;
        _ = XamlUiCompiler.CompileRelativeXamlFile(unregisteredPath, "Unregistered.xaml", includeSourceMap: false,
            projectRoot: project.Root, bindings: bindingPlan => unregisteredPlan = bindingPlan);
        Assert.That(unregisteredPlan!.Declarations.Single().TargetKind, Is.EqualTo("visible"));

        CompiledUiDescription asset = new(
        [
            new CompiledNodeDefinition("element", id: "private-root", tag: "div", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("textbox", id: "private-value", properties:
                [new("component-property-value", CompiledValue.From("Visible"))])
        ]);
        string exportedPath = project.Write("Exported.xaml", "<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' x:Name='form' Model='Sample.Model'><Component x:Name='control' Source='VisibleControl.gubb' BindVisible='Shown'/></View>");
        HtmlBindingPlan? exportedPlan = null;
        _ = XamlUiCompiler.CompileRelativeXamlFile(exportedPath, "Exported.xaml", includeSourceMap: false,
            projectRoot: project.Root, bindings: bindingPlan => exportedPlan = bindingPlan,
            resolveAsset: (_, _) => ("Example.VisibleControl", asset));
        Assert.That(exportedPlan!.Declarations.Single().TargetKind, Is.EqualTo("textbox"));
        Assert.That(exportedPlan.Declarations.Single().Export?.Name, Is.EqualTo("Visible"));
    }

    [Test]
    public void Xaml_rejects_general_and_property_modes_together_at_the_property_mode()
    {
        using var project = new TemporaryProject();
        const string source = "<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' x:Name='form' Model='Sample.Model'><TextBox x:Name='name' BindValue='Name' BindMode='one-way' BindValueMode='one-way'/></View>";
        string path = project.Write("Form.xaml", source);

        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() =>
            XamlUiCompiler.CompileRelativeXamlFile(path, "Form.xaml", includeSourceMap: true,
                projectRoot: project.Root))!;

        Assert.That(error.Message, Does.Contain("BindValueMode cannot be combined with BindMode"));
        Assert.That(error.Column, Is.EqualTo(source.IndexOf("BindValueMode", StringComparison.Ordinal) + 1));

        string orphanPath = project.Write("Orphan.xaml", "<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'><TextBox x:Name='name' BindMode='one-way'/></View>");
        HtmlCompilationException orphan = Assert.Throws<HtmlCompilationException>(() =>
            XamlUiCompiler.CompileRelativeXamlFile(orphanPath, "Orphan.xaml", includeSourceMap: true,
                projectRoot: project.Root))!;
        Assert.That(orphan.Message, Does.Contain("BindMode requires a binding declaration"));
    }

    [Test]
    public void Xaml_component_source_resolves_a_compiled_asset_without_importing_its_private_ids()
    {
        using var project = new TemporaryProject();
        string path = project.Write("Form.xaml", "<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' x:Name='form' Model='Example.SearchModel'><Component x:Name='search' Source='SearchBox.gubb' BindText='Query' BindSearch='SearchCommand' BindIsEnabled='CanSearch'/></View>");
        CompiledUiDescription asset = new(
        [
            new CompiledNodeDefinition("element", id: "private-root", tag: "div"),
            new CompiledNodeDefinition("textbox", id: "private-query", properties: [new("component-property-value", CompiledValue.From("Text"))]),
            new CompiledNodeDefinition("button", id: "search-button", properties: [new("component-action-click", CompiledValue.From("Search"))])
        ]);
        var resolutions = new List<(string File, string Reference)>();
        HtmlBindingPlan? plan = null;

        CompiledUiDescription result = XamlUiCompiler.CompileRelativeXamlFile(path, "Form.xaml", includeSourceMap: false,
            projectRoot: project.Root, bindings: value => plan = value, resolveAsset: (file, reference) =>
            {
                resolutions.Add((file, reference));
                return ("Example.SearchBox", asset);
            }).Description;

        CompiledNodeDefinition component = result.Nodes.Single(node => node.Id == "search");
        Assert.That(component.Kind, Is.EqualTo("element"));
        Assert.That(component.Properties.Single(property => property.Key == "component-resource").Value.Value,
            Is.EqualTo("Example.SearchBox"));
        Assert.That(result.Nodes.Any(node => node.Id == "private-query"), Is.False);
        Assert.That(resolutions, Is.EqualTo(new[] { (Path.GetFullPath(path), "SearchBox.gubb") }));
        Assert.That(plan!.Declarations.Select(declaration => (declaration.TargetKind, declaration.PropertyName, declaration.Mode,
                declaration.Export?.Name, declaration.Export?.TargetId)),
            Is.EqualTo(new[] { ("textbox", "Query", "two-way", "Text", "private-query"),
                ("button-command", "SearchCommand", "one-way", "Search", "search-button"),
                ("enabled", "CanSearch", "one-way", null, null) }));
        string generated = plan.GenerateCSharp("Example.SearchBindings");
        Assert.That(generated, Does.Contain("Find<global::Gubb.Controls.TextBox>(\"private-query\")"));
        Assert.That(generated, Does.Contain("Find<global::Gubb.Controls.Button>(\"search-button\")"));

        string conflict = project.Write("Conflict.xaml", "<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'><Component x:Name='search' Key='example.search' Source='SearchBox.gubb'/></View>");
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() =>
            XamlUiCompiler.CompileRelativeXamlFile(conflict, "Conflict.xaml", includeSourceMap: false,
                projectRoot: project.Root, resolveAsset: (_, _) => ("Example.SearchBox", asset)))!;
        Assert.That(error.Message, Does.Contain("exactly one of Key or Source"));

        string defaultMode = project.Write("DefaultMode.xaml", "<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' x:Name='form' Model='Example.SearchModel'><Component x:Name='search' Source='SearchBox.gubb' BindText='Query' BindTextMode='default' BindSearch='SearchCommand'/></View>");
        HtmlCompilationException modeError = Assert.Throws<HtmlCompilationException>(() =>
            XamlUiCompiler.CompileRelativeXamlFile(defaultMode, "DefaultMode.xaml", includeSourceMap: false,
                projectRoot: project.Root, resolveAsset: (_, _) => ("Example.SearchBox", asset)))!;
        Assert.That(modeError.Message, Does.Contain("BindMode must be one-way or two-way"));
    }

    [Test]
    public void Xaml_unique_and_prefixed_component_names_resolve_to_declared_keys()
    {
        using var project = new TemporaryProject();
        const string source = "<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' xmlns:acme='urn:gubb:acme' x:Name='form'><StarScore x:Name='plain'/><acme:Rating x:Name='qualified'/><Rating x:Name='builtin'/></View>";
        string path = project.Write("Names.xaml", source);

        var result = XamlUiCompiler.CompileRelativeXamlFile(path, "Names.xaml", includeSourceMap: false,
            projectRoot: project.Root, componentDeclarations: new GubbComponentDeclarations(
            [
                new("example.star-score", "Example", ComponentType, [], []),
                new("acme.rating", "Acme", ComponentType, [], [])
            ]));

        Assert.That(result.Description.Nodes.Where(node => node.Kind == "component")
            .Select(node => node.Properties.Single(property => property.Key == "component-key").Value.Value),
            Is.EqualTo(new object?[] { "example.star-score", "acme.rating" }));
        Assert.That(result.Description.Nodes.Single(node => node.Id == "builtin").Kind, Is.EqualTo("rating"));
    }

    [Test]
    public void Xaml_component_alias_suppresses_its_previous_short_element_name()
    {
        using var project = new TemporaryProject();
        var declarations = new GubbComponentDeclarations(
        [new("sample.library-control", "Example", ComponentType, [new("xaml", "LibraryControl")], [])])
            .ApplyAliases([new ComponentMarkupAlias("sample.library-control", "xaml", "RenamedControl")]);
        string path = project.Write("Alias.xaml", "<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' x:Name='form'><RenamedControl x:Name='renamed'/></View>");

        var result = XamlUiCompiler.CompileRelativeXamlFile(path, "Alias.xaml", includeSourceMap: false,
            projectRoot: project.Root, componentDeclarations: declarations);

        Assert.That(result.Description.Nodes.Single(node => node.Id == "renamed").Kind, Is.EqualTo("component"));

        string oldNamePath = project.Write("OldAlias.xaml", "<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' x:Name='form'><LibraryControl x:Name='old'/></View>");
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() =>
            XamlUiCompiler.CompileRelativeXamlFile(oldNamePath, "OldAlias.xaml", includeSourceMap: false,
                projectRoot: project.Root, componentDeclarations: declarations))!;
        Assert.That(error.Message, Does.Contain("No declared XAML component matches element 'LibraryControl'"));
    }

    [TestCase("data-gubb-bind-missing=\"Caption\"", "does not declare bindable property 'missing'")]
    [TestCase("data-gubb-bind-caption=\"Caption\" data-gubb-bind-caption-mode=\"two-way\"", "has no two-way binding descriptor")]
    public void Html_component_bindings_reject_unknown_properties_and_directions(string declaration, string diagnostic)
    {
        using var project = new TemporaryProject();
        string source = $"<div id=\"form\" data-gubb-model=\"Sample.Model\"><div id=\"control\" data-gubb-component=\"sample.library-control\" {declaration}></div></div>";
        string path = project.Write("Invalid.html", source);

        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() =>
            HtmlUiCompiler.CompileRelativeHtmlFile(path, "Invalid.html", includeSourceMap: true,
                projectRoot: project.Root, componentDeclarations: Declarations()))!;

        Assert.That(error.Message, Does.Contain(diagnostic));
        Assert.That(error.Message, Does.Contain("Invalid.html(1,"));
    }

    [Test]
    public void Html_component_aliases_cannot_write_one_property_twice()
    {
        using var project = new TemporaryProject();
        const string source = "<div id=\"form\" data-gubb-model=\"Sample.Model\"><div id=\"control\" data-gubb-component=\"sample.library-control\" data-gubb-bind-enabled=\"First\" data-gubb-bind-is-enabled=\"Second\"></div></div>";
        string path = project.Write("Duplicate.html", source);

        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() =>
            HtmlUiCompiler.CompileRelativeHtmlFile(path, "Duplicate.html", includeSourceMap: true,
                projectRoot: project.Root, componentDeclarations: Declarations()))!;

        Assert.That(error.Message, Does.Contain("Binding slot 'enabled' is declared more than once through different aliases."));
        Assert.That(error.Message, Does.Contain("Duplicate.html(1,"));
    }

    [Test]
    public void External_form_build_result_resolves_component_properties_from_supplied_declarations()
    {
        CompiledUiDescription description = HtmlUiCompiler.CompileWithBindings(
            "<div id=\"form\" data-gubb-model=\"Sample.Model\"><div id=\"control\" data-gubb-component=\"sample.library-control\"></div></div>",
            "Form.html", includeSourceMap: false, bindings: null);
        var source = new FormSourceLocation("Form.html", 1, 70);
        var result = new FormBuildResult([], new FormBindings("Sample.Model", source,
        [new("control", "value", "Count", "two-way", source)]));
        GubbComponentDeclarations declarations = Declarations();

        result.Validate(description, declarations);
        using var stream = new MemoryStream();
        result.Write(stream, description, declarations);

        Assert.That(stream.Length, Is.GreaterThan(0));
        Assert.That(System.Text.Encoding.UTF8.GetString(stream.ToArray()), Does.Not.Contain(ComponentType));
        HtmlBindingPlan plan = result.ValidateAndCreateBindingPlan(description, componentDeclarations: declarations)!;
        Assert.That(plan.GenerateCSharp("Example.ExternalBindings"), Does.Contain($"global::{ComponentType}.ValueProperty"));
    }

    private static GubbComponentDeclarations Declarations() => new(
    [
        new("sample.library-control", "Example", ComponentType, [],
        [
            new("Caption", null),
            new("Value", "ValueProperty"),
            new("IsEnabled", null)
        ])
    ]);

    private sealed class TemporaryProject : IDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("gubb-component-bindings-");
        internal string Root => directory.FullName;

        internal string Write(string name, string contents)
        {
            string path = Path.Combine(Root, name);
            File.WriteAllText(path, contents);
            return path;
        }

        public void Dispose() => directory.Delete(recursive: true);
    }
}
