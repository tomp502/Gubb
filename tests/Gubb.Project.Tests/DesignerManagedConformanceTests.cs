using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Gubb.Assets;
using Gubb.Compilation;
using Gubb.Contracts.Hosting;
using Gubb.Controls;
using Gubb.Designer;
using Gubb.Designer.CanvasProtocol;
using Gubb.Drawing;
using Gubb.Hosting;
using Gubb.Html;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Themes;
using Gubb.Ui;
using Gubb.Xaml;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class DesignerManagedConformanceTests
{
    private static void AssertResolvedCssEffects(UiElement element, double expectedOpacity)
    {
        Assert.That(element.TryGetEffectiveStyle(StyleProperties.Opacity, out EffectiveStyle<double> opacity), Is.True);
        Assert.That(opacity.Value, Is.EqualTo(expectedOpacity));
        Assert.That(element.TryGetEffectiveStyle(StyleProperties.Transform, out EffectiveStyle<TransformList> transform), Is.True);
        Assert.That(transform.Value.Resolve(100, 40), Is.EqualTo((1d, 1d, 12d, 0d)));
        Assert.That(element.TryGetEffectiveStyle(StyleProperties.FilterBlur, out EffectiveStyle<double?> filter), Is.True);
        Assert.That(filter.Value, Is.EqualTo(3));
        Assert.That(element.TryGetEffectiveStyle(StyleProperties.BackdropFilterBlur, out EffectiveStyle<double?> backdrop), Is.True);
        Assert.That(backdrop.Value, Is.EqualTo(4));
    }

    [Test]
    public void Compiled_css_variables_load_opacity_transform_and_blur_effects()
    {
        const string source = """
            <style>
              #parent { --fade: .5; --move: translateX(6px); --blur: blur(3px); --backdrop: blur(4px); }
              #target { --move: translateX(12px); opacity: var(--fade); transform: var(--move); filter: var(--blur); backdrop-filter: var(--backdrop); }
              #literal { opacity: .5; transform: translateX(12px); filter: blur(3px); backdrop-filter: blur(4px); }
            </style>
            <div id="parent"><div id="target"></div><div id="literal"></div></div>
            """;
        CompiledUiDescription compiled = HtmlUiCompiler.Compile(source, "effects.html");
        using var encoded = new MemoryStream();
        CompiledUiCodec.Write(encoded, compiled);
        encoded.Position = 0;
        CompiledUiDescription decoded = CompiledUiCodec.Read(encoded);
        using PreparedUi prepared = CompiledUiLoader.Prepare(decoded);
        using var root = new UiRoot();
        root.SetStyleSheets([prepared.StyleSheet]);
        root.AddChild(prepared.Instance);
        new StyleResolver().Update(root);

        AssertResolvedCssEffects(prepared.Instance.Find<UiElement>("target")!, 0.5);
        AssertResolvedCssEffects(prepared.Instance.Find<UiElement>("literal")!, 0.5);

        CompiledStyleValue invalid = new("opacity", StyleKeyword.Value, CompiledValue.From(0.5),
            DeclarationKind: CompiledStyleDeclarationKind.DeferredLonghand);
        CompiledUiDescription invalidDescription = new(compiled.Nodes,
            [.. compiled.Rules, new CompiledStyleRule(compiled.Rules[0].Selector, [invalid])], compiled.RootNodeIndex);
        Assert.Throws<InvalidDataException>(() => CompiledUiCodec.Write(Stream.Null, invalidDescription));

    }

    [Test]
    public void Designer_applies_an_unrelated_inline_edit_and_saves_all_css_effects()
    {
        System.Globalization.CultureInfo previousCulture = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("fr-FR");
        try
        {
            using var directory = new TemporaryDirectory();
            string path = Path.Combine(directory.Path, "effects.html");
            const string source = "<div id=\"form\"><div id=\"target\" style=\"opacity: .625; transform: translateX(12px); filter: blur(3px); backdrop-filter: blur(4px); width: 20px\"></div></div>";
            CompiledUiDescription original = HtmlUiCompiler.Compile(source, path);
            int targetIndex = IndexOf(original, "target");

            string edited = DesignerSourceEdits.SetInlineStyleProperty(source, original, targetIndex, "width", "25px");
            CompiledUiDescription applied = HtmlUiCompiler.Compile(edited, path);
            string inlineStyle = Program.HtmlSourceWriter.FormatDeclarations(applied.Nodes[targetIndex].InlineStyle);
            Assert.That(inlineStyle, Does.Contain("opacity: 0.625"));
            Assert.That(inlineStyle, Does.Contain("transform: translateX(12px)"));
            Assert.That(inlineStyle, Does.Contain("filter: blur(3px)"));
            Assert.That(inlineStyle, Does.Contain("backdrop-filter: blur(4px)"));

            string saved = Program.HtmlSourceWriter.Write(applied, targetIndex, inlineStyle);
            using (DesignerSourceFile.StagedFile staged = DesignerSourceFile.Stage(path, saved, hasBom: false, 1_000_000))
                staged.Replace();
            DesignerSourceFile.Snapshot reopenedSource = DesignerSourceFile.Capture(path, 1_000_000);
            CompiledUiDescription reopened = HtmlUiCompiler.Compile(reopenedSource.Source!, path);
            CompiledStyleValue width = reopened.Nodes[targetIndex].InlineStyle.Single(value => value.Key == "width");
            Assert.That(width.Value.Value, Is.EqualTo(LayoutLength.Pixels(25)));

            using PreparedUi prepared = CompiledUiLoader.Prepare(reopened);
            using var root = new UiRoot();
            root.SetStyleSheets([prepared.StyleSheet]);
            root.AddChild(prepared.Instance);
            new StyleResolver().Update(root);
            AssertResolvedCssEffects(prepared.Instance.Find<UiElement>("target")!, 0.625);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = previousCulture;
        }

    }

    [Test]
    public void Designer_keeps_css_variable_effects_when_saving_an_unrelated_edit()
    {
        using var directory = new TemporaryDirectory();
        string path = Path.Combine(directory.Path, "effects.html");
        const string source = """
            <style>
              #parent { --fade: .625; --move: translateX(12px); --blur: blur(3px); --backdrop: blur(4px); }
              #target { opacity: var(--fade); transform: var(--move); filter: var(--blur); backdrop-filter: var(--backdrop); }
            </style>
            <div id="parent"><div id="target" style="width: 20px"></div></div>
            """;
        CompiledUiDescription original = HtmlUiCompiler.Compile(source, path);
        int targetIndex = IndexOf(original, "target");
        string edited = DesignerSourceEdits.SetInlineStyleProperty(source, original, targetIndex, "width", "25px");
        CompiledUiDescription applied = HtmlUiCompiler.Compile(edited, path);
        string saved = Program.HtmlSourceWriter.Write(applied);

        Assert.That(saved, Does.Contain("opacity: var(--fade)"));
        Assert.That(saved, Does.Contain("transform: var(--move)"));
        Assert.That(saved, Does.Contain("filter: var(--blur)"));
        Assert.That(saved, Does.Contain("backdrop-filter: var(--backdrop)"));
        using (DesignerSourceFile.StagedFile staged = DesignerSourceFile.Stage(path, saved, hasBom: false, 1_000_000))
            staged.Replace();
        DesignerSourceFile.Snapshot reopenedSource = DesignerSourceFile.Capture(path, 1_000_000);
        CompiledUiDescription reopened = HtmlUiCompiler.Compile(reopenedSource.Source!, path);
        Assert.That(reopened.Nodes[targetIndex].InlineStyle.Single(value => value.Key == "width").Value.Value,
            Is.EqualTo(LayoutLength.Pixels(25)));

        using PreparedUi prepared = CompiledUiLoader.Prepare(reopened);
        using var root = new UiRoot();
        root.SetStyleSheets([prepared.StyleSheet]);
        root.AddChild(prepared.Instance);
        new StyleResolver().Update(root);
        UiElement target = prepared.Instance.Find<UiElement>("target")!;
        AssertResolvedCssEffects(target, 0.625);
    }

    [Test]
    public void Designer_colour_parser_preserves_short_and_long_alpha_forms()
    {
        MethodInfo parser = DesignerProgramType().GetMethod("ParseColour", BindingFlags.Static | BindingFlags.NonPublic)!;

        Assert.That(parser.Invoke(null, ["#abc"]), Is.EqualTo(new RgbaColor(170, 187, 204, 255)));
        Assert.That(parser.Invoke(null, ["#abcd"]), Is.EqualTo(new RgbaColor(170, 187, 204, 221)));
        Assert.That(parser.Invoke(null, ["#12345678"]), Is.EqualTo(new RgbaColor(18, 52, 86, 120)));
    }

    [Test]
    public void Designer_layout_errors_point_to_the_authored_overflow_source()
    {
        using var directory = new TemporaryDirectory();
        string htmlPath = Path.Combine(directory.Path, "form.html");
        const string childrenSource = """
            <div id="form">
              <div id="pane" style="height: 40px; overflow-y: auto">
                <div></div>
                <div></div>
              </div>
            </div>
            """;
        File.WriteAllText(htmlPath, childrenSource, new UTF8Encoding(false));
        CompiledUiDescription childrenDescription = HtmlUiCompiler.Compile(childrenSource, htmlPath,
            includeSourceMap: true);
        Exception childrenError = GetOverflowLayoutError(childrenDescription);

        string childrenMessage = FormatSourceError(childrenError, childrenDescription);
        Assert.That(childrenMessage, Does.StartWith($"{htmlPath}(2,"));
        Assert.That(childrenMessage, Does.Contain("Element UiElement#pane, property 'children'."));

        string cssPath = Path.Combine(directory.Path, "form.css");
        const string cssSource = """
            #pane { height: 40px; overflow-y: auto; }
            #content { min-height: 1px; }
            """;
        File.WriteAllText(cssPath, cssSource, new UTF8Encoding(false));
        const string cssHtml = """
            <link rel="stylesheet" href="form.css">
            <div id="form">
              <div id="pane"><div id="content"><div></div></div></div>
            </div>
            """;
        File.WriteAllText(htmlPath, cssHtml, new UTF8Encoding(false));
        CompiledUiDescription cssDescription = HtmlUiCompiler.CompileWithRelativeCss(cssHtml, htmlPath,
            includeSourceMap: true, projectRoot: directory.Path).Description;
        Exception cssError = GetOverflowLayoutError(cssDescription);

        string cssMessage = FormatSourceError(cssError, cssDescription);
        Assert.That(cssMessage, Does.StartWith($"{cssPath}(2,"));
        Assert.That(cssMessage, Does.Contain("Element UiElement#content, property 'min-height'."));

        CompiledUiDescription unannotatedDescription = HtmlUiCompiler.Compile(childrenSource, htmlPath,
            includeSourceMap: false);
        Exception unannotatedError = GetOverflowLayoutError(unannotatedDescription);
        Assert.That(FormatSourceError(unannotatedError, unannotatedDescription),
            Is.EqualTo(unannotatedError.Message));

        static Exception GetOverflowLayoutError(CompiledUiDescription description)
        {
            using var root = new UiRoot();
            using PreparedUi prepared = CompiledUiLoader.Prepare(description);
            root.SetStyleSheets([prepared.StyleSheet]);
            root.AddChild(prepared.Instance);
            using var coordinator = new ControlCoordinator(root, static () => { });
            return Assert.Throws<LayoutValidationException>(() =>
                coordinator.Update(new LogicalBounds(0, 0, 100, 80)))!;
        }

        static string FormatSourceError(Exception error, CompiledUiDescription description)
        {
            Type editorType = DesignerProgramType().GetNestedType("DesignerEditor", BindingFlags.NonPublic)!;
            MethodInfo format = editorType.GetMethod("FormatSourceError", BindingFlags.Static | BindingFlags.NonPublic)!;
            return (string)format.Invoke(null, [error, description])!;
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Designer_compiled_file_reader_preserves_bytes_and_releases_file(bool malformed)
    {
        using var directory = new TemporaryDirectory();
        string path = Path.Combine(directory.Path, "input.gubb");
        byte[] originalBytes;
        if (malformed)
        {
            originalBytes = [0, 0, 0, 0];
        }
        else
        {
            CompiledUiDescription description = HtmlUiCompiler.Compile(
                "<div id=\"form\"><label id=\"caption\">literal</label></div>", "form.html");
            using var encoded = new MemoryStream();
            CompiledUiCodec.Write(encoded, description);
            originalBytes = encoded.ToArray();
        }
        File.WriteAllBytes(path, originalBytes);

        MethodInfo reader = DesignerProgramType().GetMethod("ReadCompiledDescription",
            BindingFlags.Static | BindingFlags.NonPublic, binder: null, [typeof(string)], modifiers: null)!;
        if (malformed)
        {
            TargetInvocationException error = Assert.Throws<TargetInvocationException>(() => reader.Invoke(null, [path]))!;
            Assert.That(error.InnerException, Is.TypeOf<InvalidDataException>());
            Assert.That(error.InnerException!.Message, Is.EqualTo("The file is not a Gubb compiled UI."));
        }
        else
        {
            var decoded = (CompiledUiDescription)reader.Invoke(null, [path])!;
            using PreparedUi prepared = CompiledUiLoader.Prepare(decoded);
            Assert.That(prepared.Instance.Find<Label>("caption")!.Text, Is.EqualTo("literal"));
        }

        Assert.That(File.ReadAllBytes(path), Is.EqualTo(originalBytes));
        using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        byte[] reopenedBytes = new byte[originalBytes.Length];
        exclusive.ReadExactly(reopenedBytes);
        Assert.That(reopenedBytes, Is.EqualTo(originalBytes));
    }

    [Test]
    public void Relative_css_hover_winner_and_provenance_survive_html_xaml_and_mixed_compilation()
    {
        using var directory = new TemporaryDirectory();
        string styles = Path.Combine(directory.Path, "styles");
        string forms = Path.Combine(directory.Path, "forms");
        Directory.CreateDirectory(styles);
        Directory.CreateDirectory(forms);
        string cssPath = Path.Combine(styles, "shared.css");
        File.WriteAllText(cssPath, """
            #surface { display: block; width: 220px; height: 100px; }
            #action { display: block; width: 120px; height: 32px; color: #123456; }
            #action:hover { color: #abcdef; }
            """);
        string htmlPath = Path.Combine(forms, "form.html");
        File.WriteAllText(htmlPath, """
            <link rel="stylesheet" href="../styles/shared.css">
            <div id="surface"><button id="action" type="button">Run</button></div>
            """);
        string xamlPath = Path.Combine(forms, "form.xaml");
        const string xaml = """
            <View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  Css="../styles/shared.css">
              <Button x:Name="action" Text="Run" />
            </View>
            """;
        File.WriteAllText(xamlPath, xaml);
        string mixedPath = Path.Combine(forms, "mixed.xaml");
        const string mixed = """
            <View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  Css="../styles/shared.css">
              <View.Resources>
                <Style TargetType="Button"><Setter Property="Background" Value="#334455" /></Style>
              </View.Resources>
              <Button x:Name="action" Text="Run" />
            </View>
            """;
        File.WriteAllText(mixedPath, mixed);

        var html = HtmlUiCompiler.CompileWithRelativeCss(File.ReadAllText(htmlPath), htmlPath,
            includeSourceMap: true, projectRoot: directory.Path);
        var standardXaml = XamlUiCompiler.CompileRelativeXamlFile(xamlPath, "XAML source",
            includeSourceMap: true, projectRoot: directory.Path);
        var mixedXaml = XamlUiCompiler.CompileRelativeXamlFile(mixedPath, "XAML source",
            includeSourceMap: true, projectRoot: directory.Path);
        Assert.That(html.Inputs.Select(input => input.Path), Is.EqualTo(new[] { cssPath }));
        Assert.That(standardXaml.Inputs.Select(input => input.Path), Is.EqualTo(new[] { cssPath }));
        Assert.That(mixedXaml.Inputs.Select(input => input.Path), Is.EqualTo(new[] { cssPath }));

        foreach (Gubb.Compilation.CompiledUiDescription description in new[]
                 { html.Description, standardXaml.Description, mixedXaml.Description })
        {
            using PreparedUi prepared = CompiledUiLoader.Prepare(description);
            using var root = new UiRoot();
            root.SetStyleSheets([prepared.StyleSheet]);
            root.AddChild(prepared.Instance);
            using var coordinator = new ControlCoordinator(root, static () => { });
            coordinator.Update(new LogicalBounds(0, 0, 220, 100));
            Button action = prepared.Instance.Find<Button>("action")!;
            Assert.That(root.TryGetLayoutBounds(action, out LayoutBox layout), Is.True);
            Assert.That(layout.BorderBox.Width, Is.EqualTo(120));
            Assert.That(layout.BorderBox.Height, Is.EqualTo(32));

            coordinator.PointerMoved(layout.BorderBox.X + layout.BorderBox.Width / 2,
                layout.BorderBox.Y + layout.BorderBox.Height / 2);
            using ControlFrame hoverFrame = coordinator.Capture();


            Assert.That(action.IsHovered, Is.True);
            Assert.That(action.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> foreground), Is.True);
            Assert.That(foreground.Value, Is.EqualTo(new RgbaColor(0xab, 0xcd, 0xef, 255)));
            Assert.That(foreground.Source.Origin, Is.EqualTo(StyleOrigin.Author));
            Assert.That(foreground.Source.Selector, Is.EqualTo("#action:hover"));
            Assert.That(foreground.Source.RuleOrder, Is.EqualTo(2));
        }
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Compiled_authored_button_keeps_its_internal_theme_face_after_classes_are_loaded(bool windows7)
    {
        const string html = "<div id=\"form\"><button id=\"run\" class=\"app-action\" style=\"background-color: #1d4f91\">Run</button></div>";
        CompiledUiDescription description = HtmlUiCompiler.Compile(html, "button.html");
        using PreparedUi prepared = CompiledUiLoader.Prepare(description);
        using var root = new UiRoot();
        root.SetThemeStyleSheets([windows7 ? SuppliedThemes.Windows7 : SuppliedThemes.WindowsXpBlue]);
        root.AddChild(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);
        new StyleResolver().Update(root);

        Button button = prepared.Instance.Find<Button>("run")!;
        Assert.That(button.Classes, Is.EqualTo(new[] { "app-action" }));
        Assert.That(button.TryGetEffectiveStyle(StyleProperties.CompiledButtonFace, out EffectiveStyle<bool> face), Is.True);
        Assert.That(face.Value, Is.True);
        Assert.That(button.TryGetEffectiveStyle(StyleProperties.BackgroundImage, out EffectiveStyle<CssGradient?> image), Is.True);
        Assert.That(image.Value, Is.Not.Null);
        Assert.That(button.TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> background), Is.True);
        Assert.That(background.Value, Is.EqualTo(new RgbaColor(29, 79, 145, 255)));
    }

    [Test]
    public void Designer_prepared_node_index_maps_repeated_partial_ids_to_exact_elements_and_owners()
    {
        using var directory = new TemporaryDirectory();
        string partialPath = Path.Combine(directory.Path, "part.html");
        const string source = "<div id=\"form\"><div id=\"left-part\" gubb-include=\"part.html\"></div><div id=\"right-part\" gubb-include=\"part.html\"></div></div>";
        const string partial = "<div><button id=\"local-action\">Run</button><gubb-combo-box id=\"local-combo\" text=\"Alpha\"><option>Alpha</option></gubb-combo-box></div>";
        File.WriteAllText(partialPath, partial, new UTF8Encoding(false));
        string htmlPath = Path.Combine(directory.Path, "form.html");
        File.WriteAllText(htmlPath, source, new UTF8Encoding(false));

        CompiledUiDescription description = HtmlUiCompiler.CompileWithRelativeCss(source, htmlPath,
            includeSourceMap: true, projectRoot: directory.Path).Description;
        using var root = new UiRoot();
        using PreparedUi prepared = CompiledUiLoader.PrepareForDesignerForRoot(root, description);
        IReadOnlyList<UiElement> indexed = prepared.DesignerNodeIndex
            ?? throw new AssertionException("Designer preparation did not publish its exact node index.");
        Assert.That(indexed, Has.Count.EqualTo(description.Nodes.Count));
        Assert.That(indexed[description.RootNodeIndex], Is.SameAs(prepared.Instance));

        Button[] actions = prepared.Instance.FindAll<Button>("local-action").ToArray();
        ComboBox[] combos = prepared.Instance.FindAll<ComboBox>("local-combo").ToArray();
        UiInstance[] owners = prepared.Instance.FindAll<UiInstance>("left-part")
            .Concat(prepared.Instance.FindAll<UiInstance>("right-part")).ToArray();
        Assert.That(actions, Has.Length.EqualTo(2));
        Assert.That(combos, Has.Length.EqualTo(2));
        Assert.That(owners, Has.Length.EqualTo(2));
        Assert.That(actions[0], Is.Not.SameAs(actions[1]));
        Assert.That(combos[0], Is.Not.SameAs(combos[1]));

        int[] actionIndexes = Enumerable.Range(0, description.Nodes.Count)
            .Where(index => description.Nodes[index].Id == "local-action").ToArray();
        int[] comboIndexes = Enumerable.Range(0, description.Nodes.Count)
            .Where(index => description.Nodes[index].Id == "local-combo").ToArray();
        Assert.That(actionIndexes, Has.Length.EqualTo(2));
        Assert.That(comboIndexes, Has.Length.EqualTo(2));
        Assert.That(indexed[actionIndexes[0]], Is.SameAs(actions[0]));
        Assert.That(indexed[actionIndexes[1]], Is.SameAs(actions[1]));
        Assert.That(indexed[comboIndexes[0]], Is.SameAs(combos[0]));
        Assert.That(indexed[comboIndexes[1]], Is.SameAs(combos[1]));

        int leftIndex = Enumerable.Range(0, description.Nodes.Count)
            .Single(index => description.Nodes[index].Id == "left-part");
        int rightIndex = Enumerable.Range(0, description.Nodes.Count)
            .Single(index => description.Nodes[index].Id == "right-part");
        Assert.That(indexed[leftIndex], Is.SameAs(owners[0]));
        Assert.That(indexed[rightIndex], Is.SameAs(owners[1]));
    }

    [TestCase(SplitOrientation.LeftRight, 640, 360, 800, 420, 180, 70, 110, 10,
        180, 360, 450, 360, 180, 420, 610, 420)]
    [TestCase(SplitOrientation.TopBottom, 420, 300, 520, 400, 90, 40, 55, 8,
        420, 90, 420, 202, 520, 90, 520, 302)]
    public void Designer_compiled_split_panes_fill_hosts_across_viewport_resize(SplitOrientation orientation,
        double firstViewportWidth, double firstViewportHeight, double secondViewportWidth, double secondViewportHeight,
        double preferredFirstSize, double firstMinimum, double secondMinimum, double dividerThickness,
        double firstExpectedFirstWidth, double firstExpectedFirstHeight, double firstExpectedSecondWidth,
        double firstExpectedSecondHeight, double secondExpectedFirstWidth, double secondExpectedFirstHeight,
        double secondExpectedSecondWidth, double secondExpectedSecondHeight)
    {
        string orientationName = orientation == SplitOrientation.LeftRight ? "left-right" : "top-bottom";
        string source = $"<div id=\"form\" style=\"width:100%;height:100%\"><gubb-split-container id=\"split\" " +
            $"orientation=\"{orientationName}\" " +
            $"preferred-first-size=\"{preferredFirstSize}\" " +
            $"first-pane-minimum=\"{firstMinimum}\" " +
            $"second-pane-minimum=\"{secondMinimum}\" " +
            $"divider-thickness=\"{dividerThickness}\" style=\"width:100%;height:100%\">" +
            "<div id=\"first-pane\" style=\"width:100%;height:100%\"></div>" +
            "<div id=\"second-pane\" style=\"width:100%;height:100%\"></div>" +
            "</gubb-split-container></div>";
        CompiledUiDescription model = HtmlUiCompiler.Compile(source, "split.html");
        using IDisposable document = CreateDesignerApplicationDocument(model);
        UiRoot root = (UiRoot)document.GetType().GetProperty("Root", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(document)!;
        SplitContainer split = (SplitContainer)GetDesignerDocumentElement(document, IndexOf(model, "split"));
        UiElement firstPane = GetDesignerDocumentElement(document, IndexOf(model, "first-pane"));
        UiElement secondPane = GetDesignerDocumentElement(document, IndexOf(model, "second-pane"));
        Assert.That(split.Orientation, Is.EqualTo(orientation));
        Assert.That(split.PreferredFirstSize, Is.EqualTo(preferredFirstSize));
        Assert.That(split.FirstPaneMinimum, Is.EqualTo(firstMinimum).And.GreaterThan(0));
        Assert.That(split.SecondPaneMinimum, Is.EqualTo(secondMinimum).And.GreaterThan(0));
        Assert.That(split.DividerThickness, Is.EqualTo(dividerThickness).And.GreaterThan(0));

        UiElement firstHost = (UiElement)split.Children[0];
        UiElement secondHost = (UiElement)split.Children[2];
        UiElement divider = (UiElement)split.Children[1];
        using var coordinator = new ControlCoordinator(root, static () => { });
        coordinator.Update(new LogicalBounds(0, 0, firstViewportWidth, firstViewportHeight));
        AssertSplitLayout(firstViewportWidth, firstViewportHeight, firstExpectedFirstWidth, firstExpectedFirstHeight,
            firstExpectedSecondWidth, firstExpectedSecondHeight);
        coordinator.Update(new LogicalBounds(0, 0, secondViewportWidth, secondViewportHeight));
        AssertSplitLayout(secondViewportWidth, secondViewportHeight, secondExpectedFirstWidth, secondExpectedFirstHeight,
            secondExpectedSecondWidth, secondExpectedSecondHeight);

        void AssertSplitLayout(double viewportWidth, double viewportHeight, double expectedFirstWidth,
            double expectedFirstHeight, double expectedSecondWidth, double expectedSecondHeight)
        {
            Assert.That(root.TryGetLayoutBounds(split, out LayoutBox splitBox), Is.True);
            Assert.That((splitBox.BorderBox.Width, splitBox.BorderBox.Height), Is.EqualTo((viewportWidth, viewportHeight)));
            Assert.That(root.TryGetLayoutBounds(firstHost, out LayoutBox firstHostBox), Is.True);
            Assert.That(root.TryGetLayoutBounds(secondHost, out LayoutBox secondHostBox), Is.True);
            Assert.That(root.TryGetLayoutBounds(split.FirstPane, out LayoutBox firstWrapper), Is.True);
            Assert.That((firstWrapper.BorderBox.Width, firstWrapper.BorderBox.Height),
                Is.EqualTo((expectedFirstWidth, expectedFirstHeight)));
            Assert.That((firstWrapper.BorderBox.X, firstWrapper.BorderBox.Y,
                firstWrapper.BorderBox.Width, firstWrapper.BorderBox.Height),
                Is.EqualTo((firstHostBox.BorderBox.X, firstHostBox.BorderBox.Y,
                    firstHostBox.BorderBox.Width, firstHostBox.BorderBox.Height)));
            Assert.That(root.TryGetLayoutBounds(firstPane, out LayoutBox authoredFirstPane), Is.True);
            Assert.That((authoredFirstPane.BorderBox.X, authoredFirstPane.BorderBox.Y,
                authoredFirstPane.BorderBox.Width, authoredFirstPane.BorderBox.Height),
                Is.EqualTo((firstWrapper.BorderBox.X, firstWrapper.BorderBox.Y,
                    firstWrapper.BorderBox.Width, firstWrapper.BorderBox.Height)));
            Assert.That(root.TryGetLayoutBounds(split.SecondPane, out LayoutBox secondWrapper), Is.True);
            Assert.That((secondWrapper.BorderBox.Width, secondWrapper.BorderBox.Height),
                Is.EqualTo((expectedSecondWidth, expectedSecondHeight)));
            Assert.That((secondWrapper.BorderBox.X, secondWrapper.BorderBox.Y,
                secondWrapper.BorderBox.Width, secondWrapper.BorderBox.Height),
                Is.EqualTo((secondHostBox.BorderBox.X, secondHostBox.BorderBox.Y,
                    secondHostBox.BorderBox.Width, secondHostBox.BorderBox.Height)));
            Assert.That(root.TryGetLayoutBounds(secondPane, out LayoutBox authoredSecondPane), Is.True);
            Assert.That((authoredSecondPane.BorderBox.X, authoredSecondPane.BorderBox.Y,
                authoredSecondPane.BorderBox.Width, authoredSecondPane.BorderBox.Height),
                Is.EqualTo((secondWrapper.BorderBox.X, secondWrapper.BorderBox.Y,
                    secondWrapper.BorderBox.Width, secondWrapper.BorderBox.Height)));
            Assert.That(root.TryGetLayoutBounds(divider, out LayoutBox dividerBox), Is.True);
            Assert.That(dividerBox.BorderBox.Width,
                Is.EqualTo(orientation == SplitOrientation.LeftRight ? dividerThickness : viewportWidth));
            Assert.That(dividerBox.BorderBox.Height,
                Is.EqualTo(orientation == SplitOrientation.LeftRight ? viewportHeight : dividerThickness));
        }
    }

    [Test]
    public void Designer_compiled_split_wrapper_height_can_override_its_framework_default()
    {
        const string source = "<div id=\"form\" style=\"width:100%;height:100%\"><gubb-split-container id=\"split\" orientation=\"left-right\" preferred-first-size=\"180\" first-pane-minimum=\"70\" second-pane-minimum=\"110\" divider-thickness=\"10\" style=\"width:100%;height:100%\"><div id=\"first-pane\" style=\"width:100%;height:100%\"></div><div id=\"second-pane\" style=\"width:100%;height:100%\"></div></gubb-split-container></div>";
        CompiledUiDescription model = HtmlUiCompiler.Compile(source, "split.html");
        using IDisposable document = CreateDesignerApplicationDocument(model);
        UiRoot root = (UiRoot)document.GetType().GetProperty("Root", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(document)!;
        SplitContainer split = (SplitContainer)GetDesignerDocumentElement(document, IndexOf(model, "split"));
        UiElement firstPane = GetDesignerDocumentElement(document, IndexOf(model, "first-pane"));
        UiElement secondPane = GetDesignerDocumentElement(document, IndexOf(model, "second-pane"));
        Assert.That(split.FirstPane.TryGetEffectiveStyle(LayoutProperties.Height,
            out EffectiveStyle<LayoutLength> defaultHeight), Is.True);
        Assert.That(defaultHeight.Value, Is.EqualTo(LayoutLength.Percentage(100)));
        Assert.That(defaultHeight.Source.Origin, Is.EqualTo(StyleOrigin.Framework));

        split.FirstPane.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(47));
        using var coordinator = new ControlCoordinator(root, static () => { });
        coordinator.Update(new LogicalBounds(0, 0, 640, 360));

        UiElement firstHost = (UiElement)split.Children[0];
        Assert.That(root.TryGetLayoutBounds(firstHost, out LayoutBox firstHostBox), Is.True);
        Assert.That(firstHostBox.BorderBox.Height, Is.EqualTo(360));
        Assert.That(root.TryGetLayoutBounds(split.FirstPane, out LayoutBox firstWrapper), Is.True);
        Assert.That(firstWrapper.BorderBox.Height, Is.EqualTo(47));
        Assert.That(split.FirstPane.TryGetEffectiveStyle(LayoutProperties.Height,
            out EffectiveStyle<LayoutLength> authoredHeight), Is.True);
        Assert.That(authoredHeight.Value, Is.EqualTo(LayoutLength.Pixels(47)));
        Assert.That(authoredHeight.Source.Origin, Is.EqualTo(StyleOrigin.Local));
        Assert.That(root.TryGetLayoutBounds(firstPane, out LayoutBox firstPaneBox), Is.True);
        Assert.That(firstPaneBox.BorderBox.Height, Is.EqualTo(47));
        Assert.That(root.TryGetLayoutBounds(split.SecondPane, out LayoutBox secondWrapper), Is.True);
        Assert.That(secondWrapper.BorderBox.Height, Is.EqualTo(360));
        Assert.That(root.TryGetLayoutBounds(secondPane, out LayoutBox secondPaneBox), Is.True);
        Assert.That(secondPaneBox.BorderBox.Height, Is.EqualTo(360));
    }

    [Test]
    public void Authored_menu_model_keeps_live_actions_once_and_designer_projection_inert()
    {
        const string source = "<div id=\"root\"><gubb-menu-bar id=\"menu\" role=\"menubar\" aria-label=\"Application\"><li role=\"none\"><button type=\"button\" id=\"file\" role=\"menuitem\" aria-haspopup=\"menu\" aria-expanded=\"false\">File</button><ul role=\"menu\" aria-labelledby=\"file\" hidden><li role=\"none\"><button type=\"button\" role=\"menuitem\" gubb-command=\"open\">Open</button></li><li role=\"separator\"></li><li role=\"none\"><button type=\"button\" role=\"menuitem\" aria-haspopup=\"menu\" aria-expanded=\"false\">Recent</button><ul role=\"menu\" aria-label=\"Recent\" hidden><li role=\"none\"><button type=\"button\" role=\"menuitem\" gubb-command=\"recent.open\">Earlier file</button></li></ul></li></ul></li><li role=\"none\"><button type=\"button\" id=\"edit\" role=\"menuitem\" aria-haspopup=\"menu\" aria-expanded=\"false\">Edit</button><ul role=\"menu\" aria-labelledby=\"edit\" hidden><li role=\"none\"><button type=\"button\" role=\"menuitem\" gubb-command=\"copy\">Copy</button></li></ul></li></gubb-menu-bar></div>";
        CompiledUiDescription description = HtmlUiCompiler.Compile(source, "menus.html");
        using var root = new UiRoot();
        using PreparedUi prepared = CompiledUiLoader.PrepareForDesignerForRoot(root, description);
        IReadOnlyList<AuthoredMenuBinding> menus = prepared.AuthoredMenus;
        Assert.That(menus.Select(menu => menu.Model.Headers.Single().Id), Is.EqualTo(new[] { "file", "edit" }));

        int liveInvocations = 0;
        IReadOnlyList<UiMenuItem>[] live = menus.Select(menu => AuthoredMenuProjection.CreateItems(
            menu.Model.Headers.Single().Items,
            action => new UiMenuAction(action.Label, true, () => liveInvocations++))).ToArray();
        IReadOnlyList<UiMenuItem>[] designer = menus.Select(menu => AuthoredMenuProjection.CreateItems(
            menu.Model.Headers.Single().Items,
            action => new UiMenuAction(action.Label, true, static () => { }))).ToArray();

        Assert.That(live[0].Select(item => item.GetType()), Is.EqualTo(new[]
        {
            typeof(UiMenuAction), typeof(UiMenuSeparator), typeof(UiSubmenu)
        }));
        Assert.That(live[0].OfType<UiSubmenu>().Single().Items.Single(), Is.TypeOf<UiMenuAction>());
        Assert.That(live[1].Single(), Is.TypeOf<UiMenuAction>());
        ((UiMenuAction)live[0][0]).Invoke();
        Assert.That(liveInvocations, Is.EqualTo(1));
        ((UiMenuAction)designer[0][0]).Invoke();
        ((UiMenuAction)designer[0].OfType<UiSubmenu>().Single().Items.Single()).Invoke();
        Assert.That(liveInvocations, Is.EqualTo(1), "The Designer projection preserves structure while leaving commands inert.");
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
        Assert.That(colour.Value.Value, Is.EqualTo(new Gubb.Styling.RgbaColor(18, 52, 86, 255)));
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
    public void Designer_added_buttons_keep_the_authored_stylesheet_and_existing_source_styles()
    {
        using var directory = new TemporaryDirectory();
        string htmlPath = Path.Combine(directory.Path, "form.html");
        string cssPath = Path.Combine(directory.Path, "styles.css");
        const string source = "<link rel=\"stylesheet\" href=\"styles.css\"><div id=\"surface\"><button id=\"kept\" class=\"authored\" style=\"color: #123456;\">Keep</button></div>";
        File.WriteAllText(htmlPath, source, new UTF8Encoding(false));
        File.WriteAllText(cssPath, "button { display: block; height: 47px; }", new UTF8Encoding(false));
        var compilation = HtmlUiCompiler.CompileWithRelativeCss(source, htmlPath, includeSourceMap: true,
            projectRoot: directory.Path);
        CompiledUiDescription model = compilation.Description;
        int parentIndex = IndexOf(model, "surface");
        int existingIndex = IndexOf(model, "kept");

        foreach (bool usePositionedInsertion in new[] { false, true })
        {
            Type editorType = DesignerProgramType().GetNestedType("DesignerEditor", BindingFlags.NonPublic)!;
            MethodInfo operation = editorType.GetMethod(usePositionedInsertion ? "CreateAddedNodeAt" : "CreateAddedNode",
                BindingFlags.Static | BindingFlags.NonPublic)!;
            object?[] arguments;
            if (usePositionedInsertion)
            {
                Type positionType = operation.GetParameters()[4].ParameterType;
                arguments = [model, "button", parentIndex, null, Enum.Parse(positionType, "Append"), -1, null];
            }
            else
            {
                arguments = [model, "button", parentIndex, existingIndex, -1, null];
            }

            CompiledUiDescription added = (CompiledUiDescription)operation.Invoke(null, arguments)!;
            int addedIndex = (int)arguments[^2]!;
            CompiledNodeDefinition buttonNode = added.Nodes[addedIndex];
            Assert.That(buttonNode.Id, Is.Not.Null.And.Not.EqualTo("kept"));
            Assert.That(added.Nodes.Count(node => node.Id == buttonNode.Id), Is.EqualTo(1));
            Assert.That(buttonNode.Kind, Is.EqualTo("button"));
            Assert.That(buttonNode.Tag, Is.EqualTo("button"));
            Assert.That(buttonNode.InlineStyle, Is.Empty);
            Assert.That(buttonNode.Content.OfType<CompiledContent.Text>().Select(text => text.Value),
                Is.EqualTo(new[] { "New button" }));
            Assert.That(buttonNode.Events.Select(item => (item.EventKey, item.HandlerKey)),
                Is.EqualTo(new[] { ("Click", "designer-noop") }));

            int? afterIndex = usePositionedInsertion ? null : existingIndex;
            string edited = DesignerSourceEdits.InsertSubtree(source, model, parentIndex, afterIndex, added,
                addedIndex);
            Assert.That(edited, Does.Contain("<button id=\"kept\" class=\"authored\" style=\"color: #123456;\">Keep</button>"));
            CompiledUiDescription recompiled = HtmlUiCompiler.CompileWithRelativeCss(edited, htmlPath,
                includeSourceMap: true, projectRoot: directory.Path).Description;
            CompiledNodeDefinition recompiledButton = recompiled.Nodes.Single(node => node.Id == buttonNode.Id);
            Assert.That(recompiledButton.InlineStyle, Is.Empty);
            Assert.That(recompiledButton.Events.Select(item => (item.EventKey, item.HandlerKey)),
                Is.EqualTo(new[] { ("Click", "designer-noop") }));

            using IDisposable document = CreateDesignerApplicationDocument(recompiled,
                new Dictionary<string, EventHandler>(StringComparer.Ordinal) { ["designer-noop"] = static (_, _) => { } });
            Button loadedButton = (Button)GetDesignerDocumentElement(document, IndexOf(recompiled, buttonNode.Id));
            Assert.That(loadedButton.TryGetEffectiveStyle(LayoutProperties.Height, out EffectiveStyle<LayoutLength> height), Is.True);
            Assert.That(height.Value, Is.EqualTo(LayoutLength.Pixels(47)));
            Assert.That(height.Source.Origin, Is.EqualTo(StyleOrigin.Author));
        }
    }

    [Test]
    public void Hidden_css_queries_replace_their_diagnostics_and_designer_checks_the_hidden_declarations()
    {
        using var root = new UiRoot();
        for (int index = 0; index < 255; index++)
        {
            var visible = new UiElement();
            visible.AddClass("ordinary-error");
            root.AddChild(visible);
        }
        var hidden = new UiElement();
        hidden.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
        var ancestor = new UiElement();
        ancestor.AddClass("hidden-error");
        var target = new UiElement();
        target.AddClass("hidden-error");
        target.AddClass("query-width");
        hidden.AddChild(ancestor);
        ancestor.AddChild(target);
        root.AddChild(hidden);
        var sharedStyles = new StyleSheet([
            new StyleRule(".ordinary-error", CssDeferred("color", "invalid-colour")),
            new StyleRule(".hidden-error", CssDeferred("color", "invalid-colour")),
            new StyleRule(".query-width", CssDeferred("width", "invalid-width"))
        ]);
        root.SetStyleSheets([sharedStyles]);
        using (var coordinator = new ControlCoordinator(root, static () => { },
            prepareText: static (_, _, fontSize, width, _, _) => new PreparedTextLayout(fontSize, width, fontSize, []),
            prepareInline: static (_, _, fontSize, width, _, _, _, _) => new PreparedInlineTextLayout(
                new PreparedTextLayout(fontSize, width, fontSize, []), new Dictionary<int, IReadOnlyList<LogicalBounds>>())))
        {
            coordinator.Update(new LogicalBounds(0, 0, 120, 80));
            Assert.That(root.StyleDiagnostics, Has.Count.EqualTo(255));
            Assert.That(root.StyleDiagnosticsTruncated, Is.False);

            Assert.That(target.TryGetEffectiveStyle(StyleProperties.Color, out _), Is.True);
            Assert.That(root.StyleDiagnostics.Count, Is.EqualTo(256));
            Assert.That(root.StyleDiagnosticsTruncated, Is.True,
                "The ordinary report plus two hidden path errors exceeds the existing 256-entry limit.");

            Assert.That(target.TryGetEffectiveStyle(LayoutProperties.Width, out _), Is.True);
            Assert.That(root.StyleDiagnostics.Count, Is.EqualTo(256));
            Assert.That(root.StyleDiagnostics.Count(item => item.PropertyName == "width"), Is.EqualTo(1));
            Assert.That(root.StyleDiagnosticsTruncated, Is.False,
                "A smaller latest hidden query clears truncation caused only by the previous query.");

            Assert.That(target.TryGetEffectiveStyle(StyleProperties.FontSize, out _), Is.True);
            Assert.That(root.StyleDiagnostics.Count, Is.EqualTo(255));
            Assert.That(root.StyleDiagnostics.Any(item => ReferenceEquals(item.Element, target)), Is.False);
        }

        const string source = "<div><div id=\"ordinary\" class=\"ordinary-error\"></div><div id=\"hidden\" style=\"display:none\"><div id=\"ancestor\" class=\"hidden-error\"><div id=\"broken\" class=\"hidden-error query-width\"></div></div></div></div>";
        CompiledUiDescription compiled = HtmlUiCompiler.Compile(source, "hidden.html");
        using IDisposable document = CreateDesignerApplicationDocument(compiled);
        Type documentType = document.GetType();
        UiRoot designerRoot = (UiRoot)documentType.GetProperty("Root", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(document)!;
        designerRoot.SetStyleSheets([sharedStyles]);
        new StyleResolver().Update(designerRoot, 640, 480);
        UiElement designerOrdinary = GetDesignerDocumentElement(document, IndexOf(compiled, "ordinary"));
        UiElement designerAncestor = GetDesignerDocumentElement(document, IndexOf(compiled, "ancestor"));
        UiElement designerTarget = GetDesignerDocumentElement(document, IndexOf(compiled, "broken"));
        Assert.That(designerRoot.StyleDiagnostics.Count, Is.EqualTo(4));
        Assert.That(designerRoot.StyleDiagnosticsTruncated, Is.False);
        Assert.That(designerRoot.StyleDiagnostics.Count(item => item.PropertyName == "color"), Is.EqualTo(3));
        Assert.That(designerRoot.StyleDiagnostics.Any(item => item.PropertyName == "color" && ReferenceEquals(item.Element, designerOrdinary)), Is.True);
        Assert.That(designerRoot.StyleDiagnostics.Any(item => item.PropertyName == "color" && ReferenceEquals(item.Element, designerAncestor)), Is.True);
        Assert.That(designerRoot.StyleDiagnostics.Count(item => item.PropertyName == "color" && ReferenceEquals(item.Element, designerTarget)), Is.EqualTo(1));
        Assert.That(designerRoot.StyleDiagnostics.Any(item => item.PropertyName == "width" && ReferenceEquals(item.Element, designerTarget)), Is.True);
    }

    private static object CssDeferred(string property, string value) => CompiledUiRegistry.CreateDefault().MakeDeclaration(
        new CompiledStyleValue(property, StyleKeyword.Value, CompiledValue.From(value),
            DeclarationKind: CompiledStyleDeclarationKind.DeferredLonghand));

    [Test]
    public void Designer_writes_object_fit_as_an_authored_CSS_value()
    {
        string output = Program.HtmlSourceWriter.FormatDeclarations(
            [new CompiledStyleValue("object-fit", StyleKeyword.Value, CompiledValue.From("cover"))]);

        Assert.That(output, Is.EqualTo("object-fit: cover"));
    }

    [TestCase("linear-gradient(135deg, rgba(255, 255, 255, 0.9), rgba(255, 255, 255, 0) 54%, #1559a6)",
        "linear-gradient(135deg, #FFFFFFE6 0%, #FFFFFF00 54%, #1559A6 100%)")]
    [TestCase("radial-gradient(circle at top right, #ffffff, #1559a6)",
        "radial-gradient(circle at 100% 0%, #FFFFFF 0%, #1559A6 100%)")]
    [TestCase("linear-gradient(to bottom, #000000, #555555, #aaaaaa, #ffffff)",
        "linear-gradient(to bottom, #000000 0%, #555555, #AAAAAA, #FFFFFF 100%)")]
    [TestCase("none", "none")]
    public void Designer_writer_round_trips_gradient_geometry_and_fades(string authored, string expected)
    {
        CompiledUiDescription initial = HtmlUiCompiler.Compile(
            $"<div id=\"target\" style=\"background-image: {authored}\"></div>", "gradient.html");
        CompiledStyleValue original = initial.Nodes.Single(node => node.Id == "target").InlineStyle
            .Single(value => value.Key == "background-image");
        string written = Program.HtmlSourceWriter.FormatDeclarations([original]);
        CompiledUiDescription reopened = HtmlUiCompiler.Compile(
            $"<div id=\"target\" style=\"{written}\"></div>", "gradient.html");
        CompiledStyleValue roundTripped = reopened.Nodes.Single(node => node.Id == "target").InlineStyle
            .Single(value => value.Key == "background-image");

        Assert.That(written, Is.EqualTo($"background-image: {expected}"));
        Assert.That(roundTripped.Value, Is.EqualTo(original.Value));
    }

    [Test]
    public void Designer_writer_preserves_the_requested_numeric_font_weight()
    {
        const string source = "<div id=\"target\" style=\"font-weight: 625.250\"></div>";
        CompiledUiDescription initial = HtmlUiCompiler.Compile(source, "font-weight.html");
        CompiledStyleValue original = initial.Nodes.Single(node => node.Id == "target").InlineStyle
            .Single(value => value.Key == "font-weight");
        string written = Program.HtmlSourceWriter.FormatDeclarations([original]);
        CompiledUiDescription reopened = HtmlUiCompiler.Compile($"<div id=\"target\" style=\"{written}\"></div>", "font-weight.html");
        CompiledStyleValue roundTripped = reopened.Nodes.Single(node => node.Id == "target").InlineStyle
            .Single(value => value.Key == "font-weight");

        Assert.That(written, Is.EqualTo("font-weight: 625.25"));
        Assert.That(original.Value.Value, Is.EqualTo("625.25"));
        Assert.That(roundTripped.Value.Value, Is.EqualTo("625.25"));
    }

    [Test]
    public void Designer_writer_preserves_line_height_and_letter_spacing()
    {
        const string source = "<div id=\"target\" style=\"line-height: 1.25; letter-spacing: -0.5px\"></div>";
        CompiledUiDescription initial = HtmlUiCompiler.Compile(source, "text-spacing.html");
        CompiledStyleValue[] declarations = initial.Nodes.Single(node => node.Id == "target").InlineStyle.ToArray();
        string writtenStyle = Program.HtmlSourceWriter.FormatDeclarations(declarations);
        CompiledUiDescription reopened = HtmlUiCompiler.Compile($"<div id=\"target\" style=\"{writtenStyle}\"></div>", "text-spacing.html");
        CompiledStyleValue[] roundTripped = reopened.Nodes.Single(node => node.Id == "target").InlineStyle.ToArray();

        Assert.That(writtenStyle, Is.EqualTo("line-height: 1.25; letter-spacing: -0.5px"));
        Assert.That(roundTripped.Single(value => value.Key == "line-height").Value.Value, Is.EqualTo("1.25"));
        Assert.That(roundTripped.Single(value => value.Key == "letter-spacing").Value.Value, Is.EqualTo("-0.5px"));
    }

    [Test]
    public void Designer_writer_preserves_typed_spacing_units_and_auto_margin()
    {
        const string source = "<div id=\"target\" style=\"margin-left: auto; margin-top: -1.5em; padding: 1rem\"></div>";
        CompiledUiDescription initial = HtmlUiCompiler.Compile(source, "spacing.html");
        string saved = Program.HtmlSourceWriter.Write(initial);
        CompiledUiDescription reopened = HtmlUiCompiler.Compile(saved, "spacing.html");
        CompiledStyleValue[] declarations = reopened.Nodes.Single(node => node.Id == "target").InlineStyle.ToArray();

        CompiledStyleValue autoMargin = declarations.Single(value => value.Key == "margin-left");
        Assert.That(autoMargin.DeclarationKind, Is.EqualTo(CompiledStyleDeclarationKind.TypedSpacing));
        Assert.That(autoMargin.Value.Value, Is.EqualTo(LayoutLength.Auto));

        CompiledStyleValue negativeEm = declarations.Single(value => value.Key == "margin-top");
        Assert.That(negativeEm.DeclarationKind, Is.EqualTo(CompiledStyleDeclarationKind.TypedSpacing));
        Assert.That(negativeEm.Value.Value, Is.EqualTo(LayoutLength.Spacing(LayoutLengthKind.Em, -1.5)));

        foreach (string side in new[] { "top", "right", "bottom", "left" })
        {
            CompiledStyleValue padding = declarations.Single(value => value.Key == $"padding-{side}");
            Assert.That(padding.DeclarationKind, Is.EqualTo(CompiledStyleDeclarationKind.TypedSpacing));
            Assert.That(padding.Value.Value, Is.EqualTo(LayoutLength.Rem(1)));
        }
    }

    [Test]
    public void Designer_writer_preserves_progress_shadow_lists_and_none()
    {
        const string fillShadow = "inset 0 1px 3px rgba(0, 0, 0, 0.4), inset 0 0 0 1px #ffffff";
        const string source = "<div id=\"target\" style=\"-gubb-progress-fill-shadow: inset 0 1px 3px rgba(0, 0, 0, 0.4), inset 0 0 0 1px #ffffff; -gubb-progress-overlay-shadow: none\"></div>";
        CompiledUiDescription initial = HtmlUiCompiler.Compile(source, "progress-shadow.html");

        string saved = Program.HtmlSourceWriter.Write(initial);
        CompiledUiDescription reopened = HtmlUiCompiler.Compile(saved, "progress-shadow.html");
        CompiledStyleValue[] declarations = reopened.Nodes.Single(node => node.Id == "target").InlineStyle.ToArray();

        Assert.That(declarations.Single(value => value.Key == "-gubb-progress-fill-shadow").Value.Value,
            Is.EqualTo(BoxShadowList.Parse(fillShadow)?.ToString()));
        Assert.That(declarations.Single(value => value.Key == "-gubb-progress-overlay-shadow").Value.Value, Is.EqualTo("none"));
    }

    [Test]
    public void Designer_writer_preserves_calculated_width_and_aspect_ratio_in_loaded_layout()
    {
        const string source = """
            <div id="form">
              <div id="target" style="width: clamp(-8px, 100% - 48px, 480px); aspect-ratio: 16 / 9"></div>
              <div id="following" style="height: 12px"></div>
            </div>
            """;
        CompiledUiDescription initial = HtmlUiCompiler.Compile(source, "calculated-ratio.html");
        CompiledStyleValue originalWidthDeclaration = initial.Nodes.Single(node => node.Id == "target")
            .InlineStyle.Single(value => value.Key == "width");
        LayoutLength originalWidth = (LayoutLength)originalWidthDeclaration.Value.Value!;
        Assert.That(originalWidth.Kind, Is.EqualTo(LayoutLengthKind.Calculated));

        using var encoded = new MemoryStream();
        CompiledUiCodec.Write(encoded, initial);
        encoded.Position = 0;
        CompiledUiDescription decoded = CompiledUiCodec.Read(encoded);

        CompiledStyleValue decodedWidth = decoded.Nodes.Single(node => node.Id == "target")
            .InlineStyle.Single(value => value.Key == "width");
        Assert.That(decodedWidth.Value.Value, Is.EqualTo(originalWidth));

        string saved = Program.HtmlSourceWriter.Write(decoded);
        CompiledUiDescription reopened = HtmlUiCompiler.Compile(saved, "calculated-ratio.html");
        CompiledStyleValue reopenedWidth = reopened.Nodes.Single(node => node.Id == "target")
            .InlineStyle.Single(value => value.Key == "width");
        Assert.That(reopenedWidth.Value.Value, Is.EqualTo(originalWidth));
        Assert.That(reopened.Nodes.Single(node => node.Id == "target").InlineStyle
            .Single(value => value.Key == "aspect-ratio").Value.Value, Is.Not.Null);

        using PreparedUi prepared = CompiledUiLoader.Prepare(reopened);
        using var root = new UiRoot();
        root.SetStyleSheets([prepared.StyleSheet]);
        root.AddChild(prepared.Instance);
        using var coordinator = new ControlCoordinator(root, static () => { });

        AssertLayout(500, 452, 254.25);
        AssertLayout(600, 480, 270);

        void AssertLayout(double viewportWidth, double expectedWidth, double expectedHeight)
        {
            coordinator.Update(new LogicalBounds(0, 0, viewportWidth, 400));
            UiElement target = prepared.Instance.Find<UiElement>("target")!;
            UiElement following = prepared.Instance.Find<UiElement>("following")!;
            Assert.That(root.TryGetLayoutBounds(target, out LayoutBox targetBox), Is.True);
            Assert.That(root.TryGetLayoutBounds(following, out LayoutBox followingBox), Is.True);
            Assert.That(targetBox.BorderBox.Width, Is.EqualTo(expectedWidth).Within(0.001));
            Assert.That(targetBox.BorderBox.Height, Is.EqualTo(expectedHeight).Within(0.001));
            Assert.That(followingBox.BorderBox.Y, Is.EqualTo(targetBox.BorderBox.Bottom).Within(0.001));
        }
    }

    [Test]
    public void Compiled_calculated_flex_widths_are_definite_for_max_content_parents()
    {
        const string source = """
            <style>
              #form { width: max-content; font-size: 16px; }
              #row {
                display: flex;
                width: calc(84px + 1em);
                min-width: calc(74px + 1em);
                max-width: calc(104px + 1em);
                height: 20px;
              }
              .item { height: 20px; flex-shrink: 0; }
              #first { width: 30px; }
              #second { width: 50px; }
              @media (min-width: 600px) { #form { font-size: 20px; } }
            </style>
            <div id="form">
              <div id="row">
                <div id="first" class="item"></div>
                <div id="second" class="item"></div>
              </div>
            </div>
            """;
        CompiledUiDescription compiled = HtmlUiCompiler.Compile(source, "calculated-flex-width.html");
        using var encoded = new MemoryStream();
        CompiledUiCodec.Write(encoded, compiled);
        encoded.Position = 0;
        string saved = Program.HtmlSourceWriter.Write(CompiledUiCodec.Read(encoded));
        CompiledUiDescription reopened = HtmlUiCompiler.Compile(saved, "calculated-flex-width.html");

        using PreparedUi prepared = CompiledUiLoader.Prepare(reopened);
        using var root = new UiRoot();
        root.SetStyleSheets([prepared.StyleSheet]);
        root.AddChild(prepared.Instance);
        using var coordinator = new ControlCoordinator(root, static () => { });

        AssertRowWidth(500, 100);
        AssertRowWidth(700, 104);

        void AssertRowWidth(double viewportWidth, double expectedWidth)
        {
            coordinator.Update(new LogicalBounds(0, 0, viewportWidth, 100));
            UiElement form = prepared.Instance.Find<UiElement>("form")!;
            UiElement row = prepared.Instance.Find<UiElement>("row")!;
            Assert.That(root.TryGetLayoutBounds(form, out LayoutBox formBox), Is.True);
            Assert.That(root.TryGetLayoutBounds(row, out LayoutBox rowBox), Is.True);
            Assert.That(formBox.BorderBox.Width, Is.EqualTo(expectedWidth).Within(0.001));
            Assert.That(rowBox.BorderBox.Width, Is.EqualTo(expectedWidth).Within(0.001));
        }
    }

    [Test]
    public void Designer_save_preserves_container_queries_and_grid_column_thresholds()
    {
        const string source = """
            <style>
              #parent { width: 363px; }
              #pane {
                container-type: inline-size;
                width: clamp(220px, 100% - 40px, 324px);
              }
              #cards {
                display: grid;
                grid-template-columns: repeat(auto-fill, minmax(100px, 1fr));
                font-size: 16px;
                row-gap: 0;
              }
              .card { display: block; height: 20px; }
              #marker { display: block; height: 10px; }
              @media (min-width: 500px) {
                #cards { column-gap: 0.75em; }
              }
              @container (min-width: 324px) {
                #marker { height: 20px; }
              }
            </style>
            <div id="form">
              <div id="parent">
                <div id="pane">
                  <div id="cards">
                    <div id="first" class="card"></div>
                    <div id="second" class="card"></div>
                    <div id="third" class="card"></div>
                  </div>
                  <div id="marker"></div>
                </div>
              </div>
            </div>
            """;
        CompiledUiDescription initial = HtmlUiCompiler.Compile(source, "container-grid.html");
        using var encoded = new MemoryStream();
        CompiledUiCodec.Write(encoded, initial);
        encoded.Position = 0;
        CompiledUiDescription decoded = CompiledUiCodec.Read(encoded);
        string saved = Program.HtmlSourceWriter.Write(decoded);
        CompiledUiDescription reopened = HtmlUiCompiler.Compile(saved, "container-grid.html");

        using PreparedUi prepared = CompiledUiLoader.Prepare(reopened);
        using var root = new UiRoot();
        root.SetStyleSheets([prepared.StyleSheet]);
        root.AddChild(prepared.Instance);
        using var coordinator = new ControlCoordinator(root, static () => { });
        const double viewportWidth = 600;
        var viewport = new LogicalBounds(0, 0, viewportWidth, 200);
        UiElement parent = prepared.Instance.Find<UiElement>("parent")!;
        UiElement pane = prepared.Instance.Find<UiElement>("pane")!;
        UiElement cards = prepared.Instance.Find<UiElement>("cards")!;
        UiElement first = prepared.Instance.Find<UiElement>("first")!;
        UiElement second = prepared.Instance.Find<UiElement>("second")!;
        UiElement third = prepared.Instance.Find<UiElement>("third")!;
        UiElement marker = prepared.Instance.Find<UiElement>("marker")!;

        coordinator.Update(viewport);
        AssertLayout(323, secondRow: true, markerHeight: 10);

        parent.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(365));
        coordinator.Update(viewport);
        AssertLayout(324, secondRow: false, markerHeight: 20);

        parent.LocalStyle.Clear(LayoutProperties.Width);
        coordinator.Update(viewport);
        AssertLayout(323, secondRow: true, markerHeight: 10);

        void AssertLayout(double expectedPaneWidth, bool secondRow, double markerHeight)
        {
            Assert.That(root.TryGetLayoutBounds(pane, out LayoutBox paneBox), Is.True);
            Assert.That(root.TryGetLayoutBounds(cards, out LayoutBox cardsBox), Is.True);
            Assert.That(root.TryGetLayoutBounds(first, out LayoutBox firstBox), Is.True);
            Assert.That(root.TryGetLayoutBounds(second, out LayoutBox secondBox), Is.True);
            Assert.That(root.TryGetLayoutBounds(third, out LayoutBox thirdBox), Is.True);
            Assert.That(root.TryGetLayoutBounds(marker, out LayoutBox markerBox), Is.True);
            Assert.That(paneBox.BorderBox.Width, Is.EqualTo(expectedPaneWidth).Within(0.001));
            Assert.That(cardsBox.BorderBox.Width, Is.EqualTo(expectedPaneWidth).Within(0.001));
            Assert.That(secondBox.BorderBox.X - firstBox.BorderBox.Right, Is.EqualTo(12).Within(0.001));
            Assert.That(thirdBox.BorderBox.Y, Is.EqualTo(secondRow ? firstBox.BorderBox.Bottom : firstBox.BorderBox.Y)
                .Within(0.001));
            Assert.That(markerBox.BorderBox.Y, Is.EqualTo(cardsBox.BorderBox.Bottom).Within(0.001));
            Assert.That(markerBox.BorderBox.Height, Is.EqualTo(markerHeight).Within(0.001));
        }
    }

    [Test]
    public void Designer_image_fit_save_and_clear_keep_the_relative_png_bytes()
    {
        using var directory = new TemporaryDirectory();
        string htmlPath = Path.Combine(directory.Path, "form.html");
        string pngPath = Path.Combine(directory.Path, "photo.png");
        byte[] pngBytes = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+/sXcAAAAASUVORK5CYII=");
        byte[] expectedPixels;
        using (var png = new MemoryStream(pngBytes))
            expectedPixels = RasterImage.LoadPng(png).Decoded.RgbaPixels.ToArray();

        const string source = "<div id=\"form\"><img id=\"photo\" alt=\"Photo description\" src=\"photo.png\" style=\"object-fit: cover\"></div>";
        File.WriteAllBytes(pngPath, pngBytes);
        File.WriteAllText(htmlPath, source, new UTF8Encoding(false));

        CompiledUiDescription Compile(string html) => HtmlUiCompiler.CompileWithRelativeCss(
            html, htmlPath, includeSourceMap: true, projectRoot: directory.Path).Description;

        void SaveThroughDesigner(string authoredSource, CompiledUiDescription description)
        {
            string savedSource = Program.HtmlSourceWriter.Write(description,
                authoredSource: authoredSource, authoredDescription: description);
            using DesignerSourceFile.StagedFile staged = DesignerSourceFile.Stage(
                htmlPath, savedSource, hasBom: false, 1_000_000);
            staged.Replace();
        }

        void AssertSavedImage(bool hasAuthoredCover)
        {
            string savedSource = File.ReadAllText(htmlPath, Encoding.UTF8);
            Assert.That(savedSource, Does.Contain($"src=\"data:image/png;base64,{Convert.ToBase64String(pngBytes)}\""),
                "Designer writes the exact PNG payload back to the Image source.");
            Assert.That(savedSource, Does.Contain("alt=\"Photo description\""),
                "Source-preserving edits retain the Image alt text.");

            CompiledUiDescription reopened = Compile(savedSource);
            string embeddedPng = (string)reopened.Nodes.Single(node => node.Id == "photo").Properties
                .Single(property => property.Key == "png-base64").Value.Value!;
            Assert.That(embeddedPng, Is.EqualTo(Convert.ToBase64String(pngBytes)),
                "Recompiling the saved source retains the exact PNG bytes.");

            using PreparedUi prepared = CompiledUiLoader.Prepare(reopened);
            using var root = new UiRoot();
            root.SetStyleSheets([prepared.StyleSheet]);
            root.AddChild(prepared.Instance);
            new StyleResolver().Update(root);

            Image image = prepared.Instance.Find<Image>("photo")!;
            Assert.That(image.Fit, Is.EqualTo(hasAuthoredCover ? ImageFit.Cover : ImageFit.Contain));
            Assert.That(image.TryGetEffectiveStyle(LayoutProperties.Width,
                out EffectiveStyle<LayoutLength> width), Is.True);
            Assert.That(width.Value, Is.EqualTo(LayoutLength.Pixels(80)),
                "The supported Inspector width edit survives the Designer save.");
            Assert.That(image.Source, Is.Not.Null);
            Assert.That(image.Source!.Decoded.RgbaPixels.ToArray(), Is.EqualTo(expectedPixels),
                "The recompiled Image decodes the same PNG pixels.");
        }

        CompiledUiDescription initial = Compile(source);
        string savedCovered = DesignerSourceEdits.SetInlineStyleProperty(source, initial,
            IndexOf(initial, "photo"), "width", "80px");
        CompiledUiDescription editedDescription = Compile(savedCovered);
        SaveThroughDesigner(savedCovered, editedDescription);
        AssertSavedImage(hasAuthoredCover: true);

        string savedSource = File.ReadAllText(htmlPath, Encoding.UTF8);
        const string fitDeclaration = "object-fit: cover; ";
        Assert.That(savedSource, Does.Contain(fitDeclaration),
            "The Designer writer preserves the authored fit while saving an Inspector width edit.");
        string cleared = savedSource.Replace(fitDeclaration, string.Empty, StringComparison.Ordinal);
        Assert.That(cleared, Does.Not.Contain("object-fit"),
            "The ordinary HTML edit removes only the authored fit declaration.");

        CompiledUiDescription clearedDescription = Compile(cleared);
        SaveThroughDesigner(cleared, clearedDescription);
        AssertSavedImage(hasAuthoredCover: false);
        Assert.That(File.ReadAllBytes(pngPath), Is.EqualTo(pngBytes));
    }

    [Test]
    public void Compiled_only_designer_writer_refuses_content_it_cannot_preserve()
    {
        const string anchorSource = "<div><a id=\"target-link\" href=\"https://example.org/\">Example</a></div>";
        CompiledUiDescription anchor = HtmlUiCompiler.Compile(anchorSource, "anchor.html");
        InvalidDataException anchorError = Assert.Throws<InvalidDataException>(() =>
            Program.HtmlSourceWriter.Write(anchor))!;
        Assert.That(anchorError.Message, Does.Contain("does not retain the original href"));

        const string linkLabelSource = "<div><gubb-link-label id=\"action\" on-click=\"Show\">Show</gubb-link-label></div>";
        CompiledUiDescription linkLabel = HtmlUiCompiler.Compile(linkLabelSource, "link-label.html");
        string linkLabelOutput = Program.HtmlSourceWriter.Write(linkLabel);
        Assert.That(linkLabelOutput, Does.Contain("<gubb-link-label id=\"action\" on-click=\"Show\">Show</gubb-link-label>"));

        const string imageSource = "<div><img id=\"photo\" alt=\"Photo description\" src=\"data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+/sXcAAAAASUVORK5CYII=\"></div>";
        CompiledUiDescription image = HtmlUiCompiler.Compile(imageSource, "image.html");
        string imageOutput = Program.HtmlSourceWriter.Write(image);
        Assert.That(imageOutput, Does.Contain("alt=\"Photo description\""));
    }

    [Test]
    public void Designer_preserves_source_backed_css_and_range_form_associations()
    {
        const string formSource = "<style>\n#earlier { color: #123456; }\n@su\\70 ports (animation-timeline: --thumb) { #target { color: red; } }\n</style>\n<div><form id=\"sliders\"></form><input type=\"range\" id=\"level\" form=\"sliders\" /><label id=\"target\">Level</label><button id=\"run\">Run</button></div>";
        CompiledUiDescription form = HtmlUiCompiler.Compile(formSource, "form.html");
        string writtenForm = Program.HtmlSourceWriter.Write(form, authoredSource: formSource, authoredDescription: form);
        string stylesheetPrefix = formSource[..formSource.IndexOf("<div", StringComparison.Ordinal)];
        Assert.That(writtenForm.StartsWith(stylesheetPrefix, StringComparison.Ordinal), Is.True,
            "Source-backed writes retain the exact stylesheet prefix, including CSS the compiler skips.");
        Assert.That(writtenForm.IndexOf("#earlier", StringComparison.Ordinal),
            Is.EqualTo(writtenForm.LastIndexOf("#earlier", StringComparison.Ordinal)),
            "The original stylesheet prefix is written once.");
        Assert.That(writtenForm, Does.Contain("id=\"level\""));
        Assert.That(writtenForm, Does.Contain("form=\"sliders\""));
        Assert.That(writtenForm, Does.Contain("@su\\70 ports"));
        Assert.That(writtenForm, Does.Contain("<button id=\"run\">Run</button>"),
            "A source-backed button without a type keeps that omission.");

        CompiledUiDescription reopened = HtmlUiCompiler.Compile(writtenForm, "form.html");
        Assert.That(reopened.Rules, Has.Count.EqualTo(form.Rules.Count));

        int levelIndex = IndexOf(form, "level");
        string visualWrite = Program.HtmlSourceWriter.Write(form, levelIndex, "width: 60px",
            subtreeRootIndex: form.RootNodeIndex, authoredSource: formSource, authoredDescription: form);
        Assert.That(visualWrite.StartsWith(stylesheetPrefix, StringComparison.Ordinal), Is.True);
        Assert.That(visualWrite, Does.Contain("form=\"sliders\""));
        Assert.That(visualWrite, Does.Contain("width: 60px"));
        Assert.That(visualWrite, Does.Contain("#earlier { color: #123456; }"));

        const string twoRanges = "<div><form id=\"sliders\"></form><input type=\"range\" id=\"linked\" form=\"sliders\" /><input type=\"range\" id=\"plain\" /></div>";
        CompiledUiDescription original = HtmlUiCompiler.Compile(twoRanges, "ranges.html");
        int rootIndex = original.RootNodeIndex;
        CompiledNodeDefinition root = original.Nodes[rootIndex];
        CompiledNodeDefinition reorderedRoot = new(root.Kind, root.Id, root.Tag, root.Classes, root.Properties,
            root.InlineStyle, root.Content.Reverse().ToArray(), root.Events, root.IsInstanceBoundary);
        CompiledNodeDefinition[] reorderedNodes = original.Nodes.ToArray();
        reorderedNodes[rootIndex] = reorderedRoot;
        var reordered = new CompiledUiDescription(reorderedNodes, original.Rules, rootIndex, original.SourceMap);
        string reorderedOutput = Program.HtmlSourceWriter.Write(reordered,
            authoredSource: twoRanges, authoredDescription: original);
        Assert.That(reorderedOutput.IndexOf("id=\"plain\"", StringComparison.Ordinal),
            Is.LessThan(reorderedOutput.IndexOf("id=\"linked\"", StringComparison.Ordinal)));
        Assert.That(reorderedOutput, Does.Contain("form=\"sliders\""));

    }

    [Test]
    public void Designer_preserves_progress_value_omission_until_the_numeric_value_is_edited()
    {
        const string source = "<div><progress id=\"busy\" max=\"100\"></progress></div>";
        CompiledUiDescription model = HtmlUiCompiler.Compile(source, "progress.html");
        int index = IndexOf(model, "busy");

        string styled = DesignerSourceEdits.SetInlineStyleProperty(source, model, index, "color", "#123456");
        CompiledUiDescription styledModel = HtmlUiCompiler.Compile(styled, "progress.html");
        CompiledNodeDefinition styledBusy = styledModel.Nodes.Single(node => node.Id == "busy");
        Assert.That(styledBusy.Properties.Any(property => property.Key == "indeterminate"), Is.True);
        Assert.That(styled, Does.Contain("<progress id=\"busy\" max=\"100\" style=\"color: #123456\"></progress>"));

        string explicitZero = DesignerSourceEdits.SetNumericValue(source, model, index, 0);
        Assert.That(explicitZero, Does.Contain("value=\"0\""));
        CompiledNodeDefinition determinate = HtmlUiCompiler.Compile(explicitZero, "progress.html").Nodes
            .Single(node => node.Id == "busy");
        Assert.That(determinate.Properties.Any(property => property.Key == "indeterminate"), Is.False);

        CompiledPropertyValue[] busyProperties = styledBusy.Properties.Select(property => property.Key == "value"
            ? new CompiledPropertyValue("value", CompiledValue.From(5d)) : property).ToArray();
        var lossyNodes = styledModel.Nodes.ToArray();
        lossyNodes[index] = new CompiledNodeDefinition(styledBusy.Kind, styledBusy.Id, styledBusy.Tag,
            styledBusy.Classes, busyProperties, styledBusy.InlineStyle, styledBusy.Content, styledBusy.Events,
            styledBusy.IsInstanceBoundary);
        var lossyBusy = new CompiledUiDescription(lossyNodes, styledModel.Rules,
            styledModel.RootNodeIndex, styledModel.SourceMap);
        Assert.Throws<InvalidDataException>(() => Program.HtmlSourceWriter.Write(lossyBusy),
            "HTML omission cannot preserve a nonzero retained percentage in indeterminate mode.");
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
        const string source = "<div><gubb-tool-bar id=\"tools\">\n  <button id=\"one\" class=\"first\">One</button>\n  <button id=\"two\" class=\"second\">Two</button>\n</gubb-tool-bar><p>keep</p></div>";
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
    public void Designer_canvas_duplicate_remaps_only_scrollbar_links_inside_the_copied_pair()
    {
        using var directory = new TemporaryDirectory();
        string path = Path.Combine(directory.Path, "form.html");
        const string source = """
            <div id="form" style="display:block;width:500px;height:300px">
              <gubb-scroll-viewport id="external-viewport" style="display:block;height:100px"><div style="display:block"><div style="display:block;height:200px">External content</div></div></gubb-scroll-viewport>
              <div id="pair" style="display:block;width:280px;height:180px">
                <gubb-scroll-viewport id="local-viewport" style="display:block;height:120px"><div style="display:block"><div style="display:block;height:240px">Local content</div></div></gubb-scroll-viewport>
                <gubb-scroll-bar id="local-bar" viewport="local-viewport" orientation="vertical" style="display:block;width:14px;height:120px"></gubb-scroll-bar>
                <gubb-scroll-bar id="external-bar" viewport="external-viewport" orientation="vertical" style="display:block;width:14px;height:100px"></gubb-scroll-bar>
              </div>
            </div>
            """;
        File.WriteAllText(path, source, new UTF8Encoding(false));

        CompiledUiDescription original = HtmlUiCompiler.Compile(source, path);
        int pairIndex = IndexOf(original, "pair");
        var worker = CreateDesignerCanvasWorker();
        try
        {
            CanvasResponse rendered = RunDesignerCanvas(worker, new CanvasRequest
            {
                RequestId = 1,
                Operation = "render",
                FormPath = path,
                ProjectRoot = directory.Path,
                Html = source,
                Width = 500,
                Height = 300,
                Scale = 1
            });
            Assert.That(rendered.Success, Is.True, rendered.Error);

            CanvasResponse duplicated = RunDesignerCanvas(worker, new CanvasRequest
            {
                RequestId = 2,
                Operation = "structure",
                FormPath = path,
                ProjectRoot = directory.Path,
                Html = source,
                Width = 500,
                Height = 300,
                Scale = 1,
                FrameId = rendered.FrameId,
                NodeIndex = pairIndex,
                StructureEdit = new CanvasStructureEdit { Kind = "duplicate" }
            });
            Assert.That(duplicated.Success, Is.True, duplicated.Error);
            Assert.That(duplicated.Replacement, Is.Not.Null);

            string updatedSource = source.Remove(duplicated.Replacement!.Offset, duplicated.Replacement.Length)
                .Insert(duplicated.Replacement.Offset, duplicated.Replacement.Text);
            CompiledUiDescription updated = HtmlUiCompiler.Compile(updatedSource, path);
            Assert.That(updated.Nodes.Count(node => node.Id == "pair"), Is.EqualTo(1));
            Assert.That(updated.Nodes.Count(node => node.Id == "local-viewport"), Is.EqualTo(1));
            Assert.That(updated.Nodes.Count(node => node.Id == "local-bar"), Is.EqualTo(1));
            Assert.That(updated.Nodes.Count(node => node.Id == "external-viewport"), Is.EqualTo(1));
            Assert.That(updated.Nodes.Count(node => node.Id == "external-bar"), Is.EqualTo(1));

            CompiledNodeDefinition[] copiedNodes = updated.Nodes.Where(node => node.Id is not null &&
                node.Id.StartsWith("designer", StringComparison.Ordinal)).ToArray();
            CompiledNodeDefinition copiedPair = copiedNodes.Single(node => node.Kind == "element" && node.Tag == "div");
            Assert.That(copiedPair.Id, Does.StartWith("designer"));
            CompiledNodeDefinition copiedViewport = copiedNodes.Single(node => node.Kind == "scrollviewport");
            CompiledNodeDefinition copiedLocalBar = copiedNodes.Single(node => node.Kind == "scrollbar" &&
                Equals(node.Properties.Single(property => property.Key == "viewport-id").Value.Value,
                    copiedViewport.Id));
            CompiledNodeDefinition copiedExternalBar = copiedNodes.Single(node => node.Kind == "scrollbar" &&
                Equals(node.Properties.Single(property => property.Key == "viewport-id").Value.Value,
                    "external-viewport"));
            Assert.That(copiedExternalBar.Id, Is.Not.EqualTo("external-bar"));
            Assert.That(updated.Nodes.Single(node => node.Id == "external-bar").Properties
                .Single(property => property.Key == "viewport-id").Value.Value, Is.EqualTo("external-viewport"));

            using PreparedUi prepared = CompiledUiLoader.Prepare(updated);
            ScrollViewport originalViewport = prepared.Instance.Find<ScrollViewport>("local-viewport")!;
            ScrollBar originalBar = prepared.Instance.Find<ScrollBar>("local-bar")!;
            Assert.That(originalBar.Viewport, Is.SameAs(originalViewport));
            Assert.That(prepared.Instance.Find<ScrollBar>(copiedLocalBar.Id!)!.Viewport,
                Is.SameAs(prepared.Instance.Find<ScrollViewport>(copiedViewport.Id!)!));
            Assert.That(prepared.Instance.Find<ScrollBar>(copiedExternalBar.Id!)!.Viewport,
                Is.SameAs(prepared.Instance.Find<ScrollViewport>("external-viewport")!));
        }
        finally
        {
            worker.Dispose();
        }
    }

    [TestCase("display:block;width:260px;height:180px", false, false)]
    [TestCase("display:flex;flex-direction:row;width:260px;height:180px", true, false)]
    [TestCase("display:flex;flex-direction:row-reverse;width:260px;height:180px", true, true)]
    public void Designer_canvas_gap_probe_drop_and_move_use_the_same_insertion(
        string layoutStyle, bool horizontal, bool reverse)
    {
        using var directory = new TemporaryDirectory();
        string path = Path.Combine(directory.Path, "form.html");
        string source = $"""
            <div id="form" style="display:block;width:300px;height:220px">
              <div id="flow" style="{layoutStyle}">
                <div id="a" style="display:block;width:60px;height:30px;margin:10px">A</div>
                <div id="b" style="display:block;width:60px;height:30px;margin:10px">B</div>
                <div id="c" style="display:block;width:60px;height:30px;margin:10px">C</div>
              </div>
            </div>
            """;
        File.WriteAllText(path, source, new UTF8Encoding(false));
        CompiledUiDescription original = HtmlUiCompiler.Compile(source, path);
        int flowIndex = IndexOf(original, "flow");
        int aIndex = IndexOf(original, "a");
        int bIndex = IndexOf(original, "b");
        int cIndex = IndexOf(original, "c");
        var worker = CreateDesignerCanvasWorker();
        try
        {
            CanvasResponse rendered = RunDesignerCanvas(worker, new CanvasRequest
            {
                RequestId = 1,
                Operation = "render",
                FormPath = path,
                ProjectRoot = directory.Path,
                Html = source,
                Width = 300,
                Height = 220,
                Scale = 1
            });
            Assert.That(rendered.Success, Is.True, rendered.Error);

            CanvasSourceControl[] children = [
                rendered.SourceControls.Single(control => control.NodeIndex == aIndex),
                rendered.SourceControls.Single(control => control.NodeIndex == bIndex),
                rendered.SourceControls.Single(control => control.NodeIndex == cIndex)
            ];
            Assert.That(children, Has.All.Property(nameof(CanvasSourceControl.HasPlacement)).True);
            CanvasSourceControl[] physicalOrder = horizontal
                ? children.OrderBy(control => control.X).ToArray()
                : children.OrderBy(control => control.Y).ToArray();
            CanvasSourceControl physicalFirst = physicalOrder[0];
            CanvasSourceControl physicalSecond = physicalOrder[1];
            double firstEnd = horizontal ? physicalFirst.X + physicalFirst.Width : physicalFirst.Y + physicalFirst.Height;
            double secondStart = horizontal ? physicalSecond.X : physicalSecond.Y;
            Assert.That(secondStart, Is.GreaterThan(firstEnd), "The fixture must place the pointer in a real visible gap.");
            double dropX = horizontal
                ? (firstEnd + secondStart) / 2
                : physicalFirst.X + physicalFirst.Width / 2;
            double dropY = horizontal
                ? physicalFirst.Y + physicalFirst.Height / 2
                : (firstEnd + secondStart) / 2;
            CanvasSourceControl reference = reverse ? physicalFirst : physicalSecond;
            string referenceId = original.Nodes[reference.NodeIndex].Id!;

            CanvasRequest GapRequest(long requestId, string operation, int? nodeIndex = null,
                string? controlKind = null, CanvasStructureEdit? structureEdit = null) => new()
            {
                RequestId = requestId,
                Operation = operation,
                FormPath = path,
                ProjectRoot = directory.Path,
                Html = source,
                Width = 300,
                Height = 220,
                Scale = 1,
                FrameId = rendered.FrameId,
                DropX = dropX,
                DropY = dropY,
                NodeIndex = nodeIndex,
                ControlKind = controlKind ?? string.Empty,
                StructureEdit = structureEdit
            };

            CanvasResponse probe = RunDesignerCanvas(worker, GapRequest(2, "probe", controlKind: "button"));
            Assert.That(probe.Success, Is.True, probe.Error);
            Assert.That(probe.DropHint, Is.Not.Null);
            Assert.That(probe.DropHint!.Kind, Is.EqualTo("line"));

            CanvasResponse dropped = RunDesignerCanvas(worker, GapRequest(3, "drop", controlKind: "button"));
            Assert.That(dropped.Success, Is.True, dropped.Error);
            Assert.That(dropped.InsertionOffset, Is.EqualTo(probe.InsertionOffset));

            string insertedSource = source.Insert(dropped.InsertionOffset!.Value, dropped.InsertionMarkup);
            CompiledUiDescription inserted = HtmlUiCompiler.Compile(insertedSource, path);
            CompiledNodeDefinition[] insertedChildren = inserted.Nodes[flowIndex].Content
                .OfType<CompiledContent.Node>().Select(item => inserted.Nodes[item.Index]).ToArray();
            string[] expectedInsertedOrder = reverse ? ["a", "b", "button", "c"] : ["a", "button", "b", "c"];
            string[] actualInsertedOrder = insertedChildren.Select(node =>
                node.Id is "a" or "b" or "c" ? node.Id! : node.Tag!).ToArray();
            Assert.That(actualInsertedOrder, Is.EqualTo(expectedInsertedOrder));
            Assert.That(insertedChildren.Count(node => node.Tag == "button"), Is.EqualTo(1));
            int referencePosition = Array.FindIndex(insertedChildren, node => node.Id == referenceId);
            Assert.That(referencePosition, Is.GreaterThan(0));
            Assert.That(insertedChildren[referencePosition - 1].Tag, Is.EqualTo("button"));

            double referenceEdge = horizontal
                ? reverse ? reference.X + reference.Width : reference.X
                : reverse ? reference.Y + reference.Height : reference.Y;
            Assert.That(probe.DropHint.X, Is.EqualTo(horizontal ? referenceEdge - 1 : reference.X));
            Assert.That(probe.DropHint.Y, Is.EqualTo(horizontal ? reference.Y : referenceEdge - 1));
            Assert.That(probe.DropHint.Width, Is.EqualTo(horizontal ? 2 : reference.Width));
            Assert.That(probe.DropHint.Height, Is.EqualTo(horizontal ? reference.Height : 2));

            int movingIndex = physicalOrder[2].NodeIndex;
            CanvasResponse moveProbe = RunDesignerCanvas(worker, GapRequest(4, "move-probe", nodeIndex: movingIndex));
            Assert.That(moveProbe.Success, Is.True, moveProbe.Error);
            Assert.That(moveProbe.DropHint, Is.Not.Null);
            Assert.That(moveProbe.DropHint!.Kind, Is.EqualTo(probe.DropHint.Kind));
            Assert.That(moveProbe.DropHint!.X, Is.EqualTo(probe.DropHint.X));
            Assert.That(moveProbe.DropHint.Y, Is.EqualTo(probe.DropHint.Y));
            Assert.That(moveProbe.DropHint.Width, Is.EqualTo(probe.DropHint.Width));
            Assert.That(moveProbe.DropHint.Height, Is.EqualTo(probe.DropHint.Height));

            CanvasResponse moved = RunDesignerCanvas(worker, GapRequest(5, "structure", movingIndex,
                structureEdit: new CanvasStructureEdit { Kind = "move" }));
            Assert.That(moved.Success, Is.True, moved.Error);
            Assert.That(moved.NoChange, Is.False);
            Assert.That(moved.Replacement, Is.Not.Null);
            string movedSource = source.Remove(moved.Replacement!.Offset, moved.Replacement.Length)
                .Insert(moved.Replacement.Offset, moved.Replacement.Text);
            CompiledUiDescription movedDescription = HtmlUiCompiler.Compile(movedSource, path);
            string[] movedChildren = movedDescription.Nodes[flowIndex].Content.OfType<CompiledContent.Node>()
                .Select(item => movedDescription.Nodes[item.Index].Id!).ToArray();
            string[] expectedMovedOrder = reverse ? ["b", "a", "c"] : ["a", "c", "b"];
            Assert.That(movedChildren, Is.EqualTo(expectedMovedOrder));

            CanvasResponse unchangedProbe = RunDesignerCanvas(worker,
                GapRequest(6, "move-probe", nodeIndex: reference.NodeIndex));
            Assert.That(unchangedProbe.Success, Is.True, unchangedProbe.Error);

            CanvasResponse unchangedMove = RunDesignerCanvas(worker, GapRequest(7, "structure", reference.NodeIndex,
                structureEdit: new CanvasStructureEdit { Kind = "move" }));
            Assert.That(unchangedMove.Success, Is.True, unchangedMove.Error);
            Assert.That(unchangedMove.NoChange, Is.True);
            Assert.That(unchangedMove.Replacement, Is.Null);
        }
        finally
        {
            worker.Dispose();
        }
    }

    [Test]
    public void Designer_canvas_gap_probe_keeps_source_order_across_resolved_hidden_child()
    {
        using var directory = new TemporaryDirectory();
        string path = Path.Combine(directory.Path, "form.html");
        string source = """
            <div id="form" style="display:block;width:300px;height:220px">
              <div id="flow" style="display:flex;flex-direction:row;width:260px;height:180px">
                <div id="a" style="display:block;width:60px;height:30px;margin:10px">A</div>
                <div id="hidden" style="display:none">Hidden</div>
                <div id="b" style="display:block;width:60px;height:30px;margin:10px">B</div>
                <div id="c" style="display:block;width:60px;height:30px;margin:10px">C</div>
              </div>
            </div>
            """;
        File.WriteAllText(path, source, new UTF8Encoding(false));
        CompiledUiDescription original = HtmlUiCompiler.Compile(source, path);
        int flowIndex = IndexOf(original, "flow");
        var worker = CreateDesignerCanvasWorker();
        try
        {
            CanvasResponse rendered = RunDesignerCanvas(worker, new CanvasRequest
            {
                RequestId = 1,
                Operation = "render",
                FormPath = path,
                ProjectRoot = directory.Path,
                Html = source,
                Width = 300,
                Height = 220,
                Scale = 1
            });
            Assert.That(rendered.Success, Is.True, rendered.Error);
            CanvasSourceControl first = rendered.SourceControls.Single(control => control.NodeIndex == IndexOf(original, "a"));
            CanvasSourceControl second = rendered.SourceControls.Single(control => control.NodeIndex == IndexOf(original, "b"));
            Assert.That(first.HasPlacement && second.HasPlacement, Is.True);
            double dropX = (first.X + first.Width + second.X) / 2;
            double dropY = first.Y + first.Height / 2;

            CanvasResponse probe = RunDesignerCanvas(worker, new CanvasRequest
            {
                RequestId = 2,
                Operation = "probe",
                FormPath = path,
                ProjectRoot = directory.Path,
                Html = source,
                Width = 300,
                Height = 220,
                Scale = 1,
                FrameId = rendered.FrameId,
                DropX = dropX,
                DropY = dropY,
                ControlKind = "button"
            });
            Assert.That(probe.Success, Is.True, probe.Error);
            Assert.That(probe.DropHint, Is.Not.Null);
            Assert.That(probe.DropHint!.Kind, Is.EqualTo("line"));
            Assert.That(probe.DropHint.X, Is.EqualTo(second.X - 1));

            CanvasResponse dropped = RunDesignerCanvas(worker, new CanvasRequest
            {
                RequestId = 3,
                Operation = "drop",
                FormPath = path,
                ProjectRoot = directory.Path,
                Html = source,
                Width = 300,
                Height = 220,
                Scale = 1,
                FrameId = rendered.FrameId,
                DropX = dropX,
                DropY = dropY,
                ControlKind = "button"
            });
            Assert.That(dropped.Success, Is.True, dropped.Error);
            string insertedSource = source.Insert(dropped.InsertionOffset!.Value, dropped.InsertionMarkup);
            CompiledUiDescription inserted = HtmlUiCompiler.Compile(insertedSource, path);
            string[] insertedOrder = inserted.Nodes[flowIndex].Content.OfType<CompiledContent.Node>()
                .Select(item => inserted.Nodes[item.Index].Tag == "button"
                    ? "button"
                    : inserted.Nodes[item.Index].Id!).ToArray();
            Assert.That(insertedOrder, Is.EqualTo(new[] { "a", "hidden", "button", "b", "c" }));
        }
        finally
        {
            worker.Dispose();
        }
    }

    [TestCase(true, true)]
    [TestCase(false, false)]
    public void Designer_canvas_move_probe_matches_explicit_paragraph_source_range(bool hasExplicitEndTag, bool canMove)
    {
        using var directory = new TemporaryDirectory();
        string path = Path.Combine(directory.Path, "form.html");
        string paragraphClose = hasExplicitEndTag ? "</p>" : string.Empty;
        string source = $"""
            <div id="form" style="display:block;width:300px;height:220px">
              <p id="paragraph" style="display:block;width:120px;height:30px;margin:10px">Paragraph{paragraphClose}
              <div id="next" style="display:block;width:120px;height:30px;margin:10px">Next</div>
            </div>
            """;
        File.WriteAllText(path, source, new UTF8Encoding(false));
        CompiledUiDescription original = HtmlUiCompiler.Compile(source, path);
        int paragraphIndex = IndexOf(original, "paragraph");
        int nextIndex = IndexOf(original, "next");
        var worker = CreateDesignerCanvasWorker();
        try
        {
            CanvasResponse rendered = RunDesignerCanvas(worker, new CanvasRequest
            {
                RequestId = 1,
                Operation = "render",
                FormPath = path,
                ProjectRoot = directory.Path,
                Html = source,
                Width = 300,
                Height = 220,
                Scale = 1
            });
            Assert.That(rendered.Success, Is.True, rendered.Error);
            CanvasSourceControl next = rendered.SourceControls.Single(control => control.NodeIndex == nextIndex);
            CanvasResponse probe = RunDesignerCanvas(worker, new CanvasRequest
            {
                RequestId = 2,
                Operation = "move-probe",
                FormPath = path,
                ProjectRoot = directory.Path,
                Html = source,
                Width = 300,
                Height = 220,
                Scale = 1,
                FrameId = rendered.FrameId,
                NodeIndex = paragraphIndex,
                DropX = next.X + next.Width / 2,
                DropY = next.Y + next.Height / 2
            });
            Assert.That(probe.Success, Is.EqualTo(canMove), probe.Error);
            Assert.That(probe.DropHint is not null, Is.EqualTo(canMove));
        }
        finally
        {
            worker.Dispose();
        }
    }

    [TestCase("<gubb-split-container id=\"structure\" orientation=\"left-right\" style=\"display:block;width:160px;height:100px\"><div style=\"display:block;width:70px;height:100px\"></div><div style=\"display:block;width:70px;height:100px\"></div></gubb-split-container>")]
    [TestCase("<gubb-tab-view id=\"structure\" selected-index=\"0\" style=\"display:block;width:160px;height:100px\"><div gubb-tab-title=\"First\" style=\"display:block;width:160px;height:100px\"><div style=\"display:block;width:150px;height:80px\">First</div></div></gubb-tab-view>")]
    public void Designer_canvas_structural_move_probe_and_edit_refuse_the_same_target(string structureMarkup)
    {
        using var directory = new TemporaryDirectory();
        string path = Path.Combine(directory.Path, "form.html");
        string source = $"""
            <div id="form" style="display:block;width:320px;height:260px">
              {structureMarkup}
              <div id="target" style="display:block;width:180px;height:120px"></div>
            </div>
            """;
        File.WriteAllText(path, source, new UTF8Encoding(false));
        CompiledUiDescription model = HtmlUiCompiler.Compile(source, path);
        int structureIndex = IndexOf(model, "structure");
        int targetIndex = IndexOf(model, "target");
        var worker = CreateDesignerCanvasWorker();
        try
        {
            CanvasResponse rendered = RunDesignerCanvas(worker, new CanvasRequest
            {
                RequestId = 1,
                Operation = "render",
                FormPath = path,
                ProjectRoot = directory.Path,
                Html = source,
                Width = 320,
                Height = 260,
                Scale = 1
            });
            Assert.That(rendered.Success, Is.True, rendered.Error);
            CanvasSourceControl structure = rendered.SourceControls.Single(control => control.NodeIndex == structureIndex);
            CanvasSourceControl target = rendered.SourceControls.Single(control => control.NodeIndex == targetIndex);
            Assert.That(structure.HasPlacement, Is.True);
            Assert.That(target.HasPlacement, Is.True);
            double dropX = target.X + target.Width / 2;
            double dropY = target.Y + target.Height / 2;

            CanvasRequest MoveRequest(long requestId, string operation, int nodeIndex,
                CanvasStructureEdit? structureEdit = null) => new()
            {
                RequestId = requestId,
                Operation = operation,
                FormPath = path,
                ProjectRoot = directory.Path,
                Html = source,
                Width = 320,
                Height = 260,
                Scale = 1,
                FrameId = rendered.FrameId,
                NodeIndex = nodeIndex,
                DropX = dropX,
                DropY = dropY,
                StructureEdit = structureEdit
            };

            CanvasResponse controlProbe = RunDesignerCanvas(worker, new CanvasRequest
            {
                RequestId = 2,
                Operation = "probe",
                FormPath = path,
                ProjectRoot = directory.Path,
                Html = source,
                Width = 320,
                Height = 260,
                Scale = 1,
                FrameId = rendered.FrameId,
                ControlKind = "button",
                DropX = dropX,
                DropY = dropY
            });
            Assert.That(controlProbe.Success, Is.True, controlProbe.Error);
            Assert.That(controlProbe.DropHint, Is.Not.Null);

            CanvasResponse structuralProbe = RunDesignerCanvas(worker,
                MoveRequest(3, "move-probe", structureIndex));
            Assert.That(structuralProbe.Success, Is.False);
            Assert.That(structuralProbe.DropHint, Is.Null);
            Assert.That(structuralProbe.Replacement, Is.Null);

            CanvasResponse structuralMove = RunDesignerCanvas(worker, MoveRequest(4, "structure", structureIndex,
                new CanvasStructureEdit { Kind = "move" }));
            Assert.That(structuralMove.Success, Is.False);
            Assert.That(structuralMove.DropHint, Is.Null);
            Assert.That(structuralMove.Replacement, Is.Null);

            CanvasResponse selfMoveProbe = RunDesignerCanvas(worker,
                MoveRequest(5, "move-probe", targetIndex));
            Assert.That(selfMoveProbe.Success, Is.False);
            Assert.That(selfMoveProbe.DropHint, Is.Null);
            Assert.That(selfMoveProbe.Replacement, Is.Null);

            CanvasResponse selfMove = RunDesignerCanvas(worker, MoveRequest(6, "structure", targetIndex,
                new CanvasStructureEdit { Kind = "move" }));
            Assert.That(selfMove.Success, Is.False);
            Assert.That(selfMove.DropHint, Is.Null);
            Assert.That(selfMove.Replacement, Is.Null);
        }
        finally
        {
            worker.Dispose();
        }
    }

    [TestCase("width:90px;height:30px;color:#123456", 10, 10, "100px", "40px")]
    [TestCase("height:30px;color:#123456;width:90px", 10, 10, "100px", "40px")]
    [TestCase("width:90px;color:#123456", 10, 0, "100px", "")]
    [TestCase("height:30px;color:#123456", 0, 10, "", "40px")]
    public void Designer_canvas_resize_preserves_source_while_editing_each_authored_dimension(
        string style, double changeWidth, double changeHeight, string expectedWidth, string expectedHeight)
    {
        using var directory = new TemporaryDirectory();
        string path = Path.Combine(directory.Path, "form.html");
        string source = $"""
            <div id="form" style="display:block;width:300px;height:200px">
              <div id="resizable" style="{style}">Box</div>
              <p id="other">Keep this text.</p>
            </div>
            """;
        File.WriteAllText(path, source, new UTF8Encoding(false));
        CompiledUiDescription original = HtmlUiCompiler.Compile(source, path);
        int resizeIndex = IndexOf(original, "resizable");
        var worker = CreateDesignerCanvasWorker();
        try
        {
            CanvasResponse rendered = RunDesignerCanvas(worker, new CanvasRequest
            {
                RequestId = 1,
                Operation = "render",
                FormPath = path,
                ProjectRoot = directory.Path,
                Html = source,
                Width = 300,
                Height = 200,
                Scale = 1
            });
            Assert.That(rendered.Success, Is.True, rendered.Error);

            CanvasResponse resized = RunDesignerCanvas(worker, new CanvasRequest
            {
                RequestId = 2,
                Operation = "structure",
                FormPath = path,
                ProjectRoot = directory.Path,
                Html = source,
                Width = 300,
                Height = 200,
                Scale = 1,
                FrameId = rendered.FrameId,
                NodeIndex = resizeIndex,
                StructureEdit = new CanvasStructureEdit
                {
                    Kind = "resize",
                    ChangeWidth = changeWidth,
                    ChangeHeight = changeHeight
                }
            });
            Assert.That(resized.Success, Is.True, resized.Error);
            Assert.That(resized.Replacement, Is.Not.Null);

            string updatedSource = source.Remove(resized.Replacement!.Offset, resized.Replacement.Length)
                .Insert(resized.Replacement.Offset, resized.Replacement.Text);
            Assert.That(updatedSource, Does.Contain("<p id=\"other\">Keep this text.</p>"));
            CompiledUiDescription updated = HtmlUiCompiler.Compile(updatedSource, path);
            CompiledNodeDefinition node = updated.Nodes.Single(item => item.Id == "resizable");
            Assert.That(DesignerSourceEdits.InlineDimensionText(node, "width"), Is.EqualTo(expectedWidth));
            Assert.That(DesignerSourceEdits.InlineDimensionText(node, "height"), Is.EqualTo(expectedHeight));
            Assert.That(node.InlineStyle.Single(item => item.Key == "color").Value.Value,
                Is.EqualTo(new RgbaColor(0x12, 0x34, 0x56, 255)));
        }
        finally
        {
            worker.Dispose();
        }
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

        const string validMenu = "<div id=\"parent\"><gubb-menu-bar id=\"menu\" role=\"menubar\" aria-label=\"Application\"><li role=\"none\"><button type=\"button\" id=\"head\" role=\"menuitem\" aria-haspopup=\"menu\" aria-expanded=\"false\">Menu</button><ul role=\"menu\" aria-labelledby=\"head\" hidden><li role=\"none\"><button type=\"button\" role=\"menuitem\" gubb-command=\"run\">Run</button></li></ul></li></gubb-menu-bar></div>";
        const string menuAdditionSource = "<div id=\"parent\"><button id=\"new\">New</button></div>";
        CompiledUiDescription menuModel = HtmlUiCompiler.Compile(validMenu, "menu.html");
        CompiledUiDescription menuAddition = HtmlUiCompiler.Compile(menuAdditionSource, "new.html");
        InvalidDataException menuError = Assert.Throws<InvalidDataException>(() =>
            DesignerSourceEdits.InsertSubtree(validMenu, menuModel, IndexOf(menuModel, "parent"),
                IndexOf(menuModel, "menu"), menuAddition, IndexOf(menuAddition, "new")))!;
        Assert.That(menuError.Message, Does.Contain("Authored menu structure"));
    }

    [TestCase("block", "", "Vertical", false)]
    [TestCase("row", "flex-direction:row;", "Horizontal", false)]
    [TestCase("row", "flex-direction:row;white-space:nowrap;", "Horizontal", false)]
    [TestCase("column", "flex-direction:column;", "Vertical", false)]
    [TestCase("row-reverse", "flex-direction:row-reverse;", "Horizontal", true)]
    public void Formatted_designer_drop_slots_match_raw_compiled_content(string display, string direction,
        string expectedAxis, bool expectedReverse)
    {
        string containerStyle = display == "block"
            ? "display:block;"
            : $"display:flex;{direction}flex-wrap:nowrap;";
        string source = $"<div id=\"parent\" style=\"{containerStyle}\">\n  <button id=\"first\">First</button>\n  <button id=\"middle\">Middle</button>\n  <button id=\"last\">Last</button>\n</div>";
        CompiledUiDescription model = HtmlUiCompiler.Compile(source, "form.html");
        int parentIndex = IndexOf(model, "parent");
        int firstIndex = IndexOf(model, "first");
        int middleIndex = IndexOf(model, "middle");
        int lastIndex = IndexOf(model, "last");
        using IDisposable document = CreateDesignerApplicationDocument(model);
        UiElement parent = GetDesignerDocumentElement(document, parentIndex);

        Assert.That(model.Nodes[parentIndex].Content, Has.Count.EqualTo(7));
        Assert.That(model.Nodes[parentIndex].Content.Select(item => item.GetType()), Is.EqualTo(new[]
        {
            typeof(CompiledContent.Text), typeof(CompiledContent.Node), typeof(CompiledContent.Text),
            typeof(CompiledContent.Node), typeof(CompiledContent.Text), typeof(CompiledContent.Node), typeof(CompiledContent.Text)
        }));
        Assert.That(parent.Children, Has.Count.EqualTo(7));
        Assert.That(parent.Children[0], Is.TypeOf<UiText>().And.Property(nameof(UiText.Text)).EqualTo("\n  "));
        Assert.That(parent.Children[2], Is.TypeOf<UiText>().And.Property(nameof(UiText.Text)).EqualTo("\n  "));
        Assert.That(parent.Children[4], Is.TypeOf<UiText>().And.Property(nameof(UiText.Text)).EqualTo("\n  "));
        Assert.That(parent.Children[6], Is.TypeOf<UiText>().And.Property(nameof(UiText.Text)).EqualTo("\n"));

        Assert.That(TryDesignerInsertionLayout(document, model, parentIndex, parent, firstIndex,
            out int firstRawIndex, out string axis, out bool reverse), Is.True);
        Assert.That(firstRawIndex, Is.EqualTo(1));
        Assert.That(TryDesignerInsertionLayout(document, model, parentIndex, parent, middleIndex,
            out int middleRawIndex, out axis, out reverse), Is.True);
        Assert.That(middleRawIndex, Is.EqualTo(3));
        Assert.That(TryDesignerInsertionLayout(document, model, parentIndex, parent, lastIndex,
            out int lastRawIndex, out axis, out reverse), Is.True);
        Assert.That(lastRawIndex, Is.EqualTo(5));
        Assert.That(TryDesignerInsertionLayout(document, model, parentIndex, parent, null,
            out int appendRawIndex, out axis, out reverse), Is.True);
        Assert.That(appendRawIndex, Is.EqualTo(7));
        Assert.That(axis, Is.EqualTo(expectedAxis));
        Assert.That(reverse, Is.EqualTo(expectedReverse));
        Assert.That(TryDesignerInsertionLayout(document, model, parentIndex, parent, model.RootNodeIndex + 1000,
            out _, out _, out _), Is.False, "A requested node that is not a direct reference child has no insertion slot.");

        CompiledUiDescription addition = HtmlUiCompiler.Compile("<div id=\"parent\"><button id=\"new\">New</button></div>", "new.html");
        int newNode = IndexOf(addition, "new");
        string[] originalSpans = ["<div id=\"parent\"", "<button id=\"first\">First</button>",
            "<button id=\"middle\">Middle</button>", "<button id=\"last\">Last</button>", "</div>"];
        foreach ((string operation, int? afterIndex, int? beforeIndex, string[] expectedIds) in new[]
        {
            ("before", (int?)null, (int?)firstIndex, new[] { "new", "first", "middle", "last" }),
            ("between", (int?)firstIndex, (int?)null, new[] { "first", "new", "middle", "last" }),
            ("append", (int?)null, (int?)null, new[] { "first", "middle", "last", "new" })
        })
        {
            string edited = DesignerSourceEdits.InsertSubtree(source, model, parentIndex, afterIndex, addition,
                newNode, originalBeforeIndex: beforeIndex);
            int previous = -1;
            foreach (string span in originalSpans)
            {
                int current = edited.IndexOf(span, previous + 1, StringComparison.Ordinal);
                Assert.That(current, Is.GreaterThan(previous), $"{operation} changed or reordered authored source: {span}");
                previous = current;
            }
            CompiledUiDescription recompiled = HtmlUiCompiler.Compile(edited, "form.html");
            Assert.That(recompiled.Nodes[parentIndex].Content.OfType<CompiledContent.Node>()
                .Select(child => recompiled.Nodes[child.Index].Id), Is.EqualTo(expectedIds), operation);
        }
    }

    [Test]
    public void Formatted_designer_drop_slots_reject_content_and_tree_shapes_that_change_insertion_order()
    {
        foreach (string text in new[] { "word", "\u00a0" })
        {
            CompiledUiDescription model = HtmlUiCompiler.Compile(
                $"<div id=\"parent\" style=\"display:block;\">{text}<button id=\"child\">Child</button></div>", "form.html");
            using IDisposable document = CreateDesignerApplicationDocument(model);
            Assert.That(TryDesignerInsertionLayout(document, model, IndexOf(model, "parent"),
                GetDesignerDocumentElement(document, IndexOf(model, "parent")), null, out _, out _, out _), Is.False);
        }

        CompiledUiDescription preformatted = HtmlUiCompiler.Compile(
            "<div id=\"parent\" style=\"display:block;white-space:pre;\">\n  <button id=\"child\">Child</button>\n</div>", "form.html");
        using (IDisposable document = CreateDesignerApplicationDocument(preformatted))
            Assert.That(TryDesignerInsertionLayout(document, preformatted, IndexOf(preformatted, "parent"),
                GetDesignerDocumentElement(document, IndexOf(preformatted, "parent")), null, out _, out _, out _), Is.False);

        foreach (string childStyle in new[] { "position:absolute;", "order:1;" })
        {
            CompiledUiDescription model = HtmlUiCompiler.Compile(
                $"<div id=\"parent\" style=\"display:flex;flex-wrap:nowrap;\"><button id=\"child\" style=\"{childStyle}\">Child</button></div>", "form.html");
            using IDisposable document = CreateDesignerApplicationDocument(model);
            Assert.That(TryDesignerInsertionLayout(document, model, IndexOf(model, "parent"),
                GetDesignerDocumentElement(document, IndexOf(model, "parent")), null, out _, out _, out _), Is.False);
        }

        CompiledUiDescription wrapped = HtmlUiCompiler.Compile(
            "<div id=\"parent\" style=\"display:flex;flex-wrap:wrap;\"><button id=\"child\">Child</button></div>", "form.html");
        using (IDisposable wrappedDocument = CreateDesignerApplicationDocument(wrapped))
            Assert.That(TryDesignerInsertionLayout(wrappedDocument, wrapped, IndexOf(wrapped, "parent"),
                GetDesignerDocumentElement(wrappedDocument, IndexOf(wrapped, "parent")), null, out _, out _, out _), Is.False);

        CompiledUiDescription sameIds = HtmlUiCompiler.Compile(
            "<div id=\"parent\" style=\"display:block;\">\n  <button id=\"child\">Child</button>\n</div>", "form.html");
        using IDisposable originalDocument = CreateDesignerApplicationDocument(sameIds);
        using IDisposable replacementDocument = CreateDesignerApplicationDocument(sameIds);
        Assert.That(TryDesignerInsertionLayout(originalDocument, sameIds, IndexOf(sameIds, "parent"),
            GetDesignerDocumentElement(replacementDocument, IndexOf(sameIds, "parent")), null, out _, out _, out _), Is.False,
            "A different loaded element with the same authored ID is not the document's current child.");

        UiElement reorderedParent = GetDesignerDocumentElement(originalDocument, IndexOf(sameIds, "parent"));
        UiElement originalChild = (UiElement)GetDesignerDocumentElement(originalDocument, IndexOf(sameIds, "child"));
        Assert.That(reorderedParent.RemoveChild(originalChild), Is.True);
        reorderedParent.AddChild(originalChild);
        Assert.That(TryDesignerInsertionLayout(originalDocument, sameIds, IndexOf(sameIds, "parent"),
            reorderedParent, null, out _, out _, out _), Is.False,
            "Reordering a live child across formatting text invalidates the compiled insertion sequence.");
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

    [Test]
    public void Designer_frame_css_reader_reads_the_configured_file_again_and_reports_its_removal()
    {
        using var directory = new TemporaryDirectory();
        string path = Path.Combine(directory.Path, "brand-frame.css");
        const string source = ".gubb-frame-title { color: #13579b; }";
        File.WriteAllText(path, source, new UTF8Encoding(false));

        RelativeCssInput input = DesignerFrameConfiguration.ReadCssInput(path, "frame-theme");

        Assert.That(input.Identity, Is.EqualTo("frame-theme"));
        Assert.That(input.Path, Is.EqualTo(Path.GetFullPath(path)));
        Assert.That(input.Text, Is.EqualTo(source));
        Assert.That(input.IsValidUtf8, Is.True);
        Assert.That(input.IsSuppliedDraft, Is.False);
        var (description, sheet) = DesignerFrameConfiguration.CompileCss(input.Text, input.Path);
        Assert.That(description.Rules, Has.Count.EqualTo(1));

        using var preview = new DesignerFramePreview();
        var prepared = preview.PrepareConfiguration(UiFrameMode.GubbDrawn, [SuppliedThemes.GubbDark], [sheet],
            new LogicalBounds(0, 0, 480, 300), 1, "Reader proof", active: true, hoveredButton: 0, pressedButton: 0);
        preview.PublishConfiguration(prepared);
        Assert.That(prepared.Frame!.Palette!.Title, Is.EqualTo(new RgbaColor(0x13, 0x57, 0x9b, 255)));

        File.Delete(path);
        FileNotFoundException error = Assert.Throws<FileNotFoundException>(
            () => DesignerFrameConfiguration.ReadCssInput(path, "frame-theme"))!;
        Assert.That(error.FileName, Is.EqualTo(Path.GetFullPath(path)));
    }

    [Test]
    public void Designer_frame_preview_uses_shared_app_theme_after_frame_override_is_removed()
    {
        using var directory = new TemporaryDirectory();
        string overridePath = Path.Combine(directory.Path, "override-frame.css");
        File.WriteAllText(overridePath, ".gubb-frame-title { color: #c04d5e; }");
        RelativeCssInput overrideInput = DesignerFrameConfiguration.ReadCssInput(overridePath, "frame-theme");
        StyleSheet overrideSheet = DesignerFrameConfiguration.CompileCss(overrideInput.Text, overrideInput.Path).StyleSheet;
        StyleSheet appTheme = DesignerFrameConfiguration.CompileCss(
            ".gubb-frame-title { color: #2468ac; }", "shared-app-theme.css").StyleSheet;

        using var preview = new DesignerFramePreview();
        var overridden = preview.PrepareConfiguration(UiFrameMode.GubbDrawn, [appTheme], [overrideSheet],
            new LogicalBounds(0, 0, 480, 300), 1.25, "Theme fallback", active: true, hoveredButton: 0, pressedButton: 0);
        preview.PublishConfiguration(overridden);
        Assert.That(preview.Mode, Is.EqualTo(UiFrameMode.GubbDrawn));
        Assert.That(overridden.Frame!.Title, Is.EqualTo("Theme fallback"));
        Assert.That(overridden.Frame.Palette!.Title, Is.EqualTo(new RgbaColor(0xc0, 0x4d, 0x5e, 255)));
        Assert.That(preview.ClientBounds.Width, Is.EqualTo(480));
        Assert.That(preview.ClientBounds.Height, Is.EqualTo(300));

        File.Delete(overridePath);
        var fallback = preview.PrepareConfiguration(UiFrameMode.GubbDrawn, [appTheme], null,
            new LogicalBounds(0, 0, 480, 300), 1.25, "Theme fallback", active: true, hoveredButton: 0, pressedButton: 0);
        preview.PublishConfiguration(fallback);

        Assert.That(preview.Mode, Is.EqualTo(UiFrameMode.GubbDrawn));
        Assert.That(fallback.Frame!.Title, Is.EqualTo("Theme fallback"));
        Assert.That(fallback.Frame.Palette!.Title, Is.EqualTo(new RgbaColor(0x24, 0x68, 0xac, 255)));
        Assert.That(preview.ClientBounds.Width, Is.EqualTo(480));
        Assert.That(preview.ClientBounds.Height, Is.EqualTo(300));
    }

    [TestCase(UiFrameMode.Native)]
    [TestCase(UiFrameMode.Frameless)]
    [TestCase(UiFrameMode.GubbDrawn)]
    public void Designer_frame_preview_publishes_exact_fractional_client_pixels(UiFrameMode mode)
    {
        using var preview = new DesignerFramePreview();
        var prepared = preview.PrepareConfigurationWithClientPixels(mode, [SuppliedThemes.GubbDark], null,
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
        var accepted = first.PrepareConfiguration(UiFrameMode.GubbDrawn, [SuppliedThemes.GubbDark], null,
            new LogicalBounds(0, 0, 320, 240), 1.25, "Original", true, 0, 0);
        first.PublishConfiguration(accepted);
        LogicalBounds oldSurface = first.SurfaceBounds;
        var foreign = second.PrepareConfiguration(UiFrameMode.Frameless, [SuppliedThemes.GubbDark], null,
            new LogicalBounds(0, 0, 120, 90), 1, "Foreign", true, 0, 0);
        Assert.Throws<ArgumentException>(() => first.PublishConfiguration(foreign));
        Assert.Throws<ArgumentOutOfRangeException>(() => first.PrepareConfiguration(UiFrameMode.Native, [SuppliedThemes.GubbDark], null,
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
    public void Form_completion_replaces_the_whole_name_and_leaves_values_and_other_attributes_alone()
    {
        using var directory = new TemporaryDirectory();
        var project = new DesignerProject
        {
            IntermediateDirectory = directory.Path,
            HtmlCustomData = Path.Combine(directory.Path, "gubb-html.json")
        };
        Assert.That(Gubb.VisualStudio.GubbHtmlSuggestions.Read(project), Is.Null);
        File.WriteAllText(project.HtmlCustomData, HtmlCustomDataGenerator.GenerateJson());
        var declarations = new GubbComponentDeclarations([
            new("example.rating", "Example", "Example.Rating",
                [new ComponentMarkupName("html", "star-rating")],
                [new GubbBindableProperty("DisplayMode", null), new GubbBindableProperty("Score", "ScoreProperty"),
                 new GubbBindableProperty("Visible", "VisibilityProperty"), new GubbBindableProperty("IsEnabled", "EnabledProperty")])
        ]);
        using (var stream = File.Create(project.ComponentCatalogue))
            declarations.Write(stream);
        var data = Gubb.VisualStudio.GubbHtmlSuggestions.Read(project)!;
        string[] At(string source) => data.At(source.Replace("|", ""), source.IndexOf('|'))?
            .Choices.Select(item => item.Name).ToArray() ?? [];

        Assert.That(At("<gubb-|"), Does.Contain("gubb-scroll-panel"));
        Assert.That(At("<gubb-scroll-panel view|"), Does.Contain("viewport-height"));
        Assert.That(At("<button on-|"), Does.Contain("on-click").And.Not.Contain("on-text-changed"));
        Assert.That(At("<button bind-command='Remove' on-|"), Is.Empty);
        Assert.That(At("<input bind-value='Name' bind-|"), Does.Not.Contain("bind-value.one-way"));
        Assert.That(At("<input bind-|"), Does.Not.Contain("bind-checked").And.Not.Contain("bind-command"));
        Assert.That(At("<input type='checkbox' bind-|"), Does.Contain("bind-checked").And.Not.Contain("bind-value"));
        Assert.That(At("<input type='number' max|"), Is.EquivalentTo(new[] { "max" }));
        Assert.That(At("<input type='button' on-|"), Does.Contain("on-click"));
        Assert.That(At("<input type='button' on-click='Handle' bind-com|"), Does.Not.Contain("bind-command"));
        Assert.That(At("<input type='checkbox' gubb-|"), Does.Contain("gubb-three-state"));
        Assert.That(At("<img src='fixed.png' bind-source|"), Is.Empty);
        Assert.That(At("<gubb-data-grid bind-items='Rows' model|"), Is.Empty);
        Assert.That(At("<input placeholder='bind-|'>"), Is.Empty);
        Assert.That(At("<!-- <input bind-| -->"), Is.Empty);
        Assert.That(At("<star-rating bind-display-|"), Is.EquivalentTo(new[] { "bind-display-mode", "bind-display-mode.one-way" }));
        Assert.That(At("<star-rating bind-is-enabled.|"), Is.EqualTo(new[] { "bind-is-enabled.one-way" }));
        string visible = At("<star-rating bind-visible.|").Single();
        string score = At("<star-rating bind-score.two-|").Single();
        string form = Path.Combine(directory.Path, "Rating.html");
        File.WriteAllText(form, $"""
            <div id="form" gubb-model="Sample.Model">
              <star-rating id="rating" {visible}="Shown" {score}="Stars"></star-rating>
            </div>
            """);
        HtmlBindingPlan? componentPlan = null;
        HtmlUiCompiler.CompileRelativeHtmlFile(form, form, includeSourceMap: true, projectRoot: directory.Path,
            bindings: value => componentPlan = value, componentDeclarations: declarations);
        Assert.That(componentPlan!.Declarations.Select(binding => (binding.TargetKind, binding.Mode)),
            Is.EquivalentTo(new[] { ("visible", "one-way"), ("component-property", "two-way") }));
        Assert.That(At("<star-rating score|"), Is.Empty, "A binding descriptor does not declare a literal parameter.");

        const string draft = "<div id='form' gubb-model='App.Model'><input id='name'\n  bind-value.wrong='Name'></div>";
        int caret = draft.IndexOf(".wrong", StringComparison.Ordinal) + 1;
        var result = data.At(draft, caret)!;
        string attribute = result.Choices.Single(item => item.Name == "bind-value.one-way").Name;
        string completed = draft.Remove(result.Start, result.Length).Insert(result.Start, attribute);
        Assert.That(completed, Is.EqualTo(draft.Replace(".wrong", ".one-way")));
        HtmlBindingPlan? plan = null;
        HtmlUiCompiler.CompileWithBindings(completed, "form.html", true, value => plan = value);
        Assert.That(plan!.Declarations.Single().Mode, Is.EqualTo("one-way"));

        project.Forms.Add(new DesignerProject.Item { FullPath = project.HtmlCustomData, OutputFile = "StarRating.gubb" });
        Assert.That(Gubb.VisualStudio.GubbHtmlSuggestions.Read(project, project.HtmlCustomData)!.At("<star-", 6), Is.Null);
        project.Forms.Clear();
        File.Delete(project.ComponentCatalogue);
        var refreshed = Gubb.VisualStudio.GubbHtmlSuggestions.Read(project)!;
        Assert.That(refreshed.At("<star-", 6), Is.Null);
        Assert.That(refreshed.At("<gubb-", 6), Is.Not.Null);

        project.PackagedSdk = true;
        const string panel = "<gubb-scroll-panel></gubb-scroll-panel>";
        DesignerSourceEdits.CheckInsertion(project, panel);
        File.WriteAllText(project.HtmlCustomData, """{"tags":[]}""");
        Assert.Throws<InvalidDataException>(() => DesignerSourceEdits.CheckInsertion(project, panel));
        DesignerSourceEdits.CheckInsertion(project, "<button>OK</button>");
    }

    private static string SampleDirectory(string name)
    {
        for (DirectoryInfo? folder = new(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            string path = Path.Combine(folder.FullName, "samples", name);
            if (Directory.Exists(path)) return path;
        }
        throw new DirectoryNotFoundException(name);
    }

    [Test]
    public async Task Designer_search_field_preview_keeps_component_styles_private_and_application_overrides()
    {
        string root = SampleDirectory("SearchField.Consumer");
        string path = Path.Combine(root, "SearchFieldForm.html");
        string configuration = typeof(DesignerSourceEdits).Assembly
            .GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration ?? "Debug";
        DesignerProject project = await DesignerProject.ReadAsync(
            Path.Combine(root, "Gubb.SearchField.Consumer.csproj"), configuration, "Any CPU");
        string source = File.ReadAllText(path);
        var draft = DesignerFormCompiler.Compile(source, path, root, project, null);
        using IDisposable document = CreateDesignerApplicationDocument(draft.Description);
        using IDisposable worker = CreateDesignerCanvasWorker();

        CanvasResponse rendered = RunDesignerCanvas(worker, new CanvasRequest
        {
            Operation = "render",
            RequestId = 1,
            ProjectRoot = root,
            Project = project,
            FormPath = path,
            Html = source,
            Width = 640,
            Height = 480,
            Scale = 1
        });
        Assert.That(rendered.Success, Is.True, rendered.Error);

        int shippingIndex = IndexOf(draft.Description, "shipping-search");
        int ordersIndex = IndexOf(draft.Description, "orders-search");
        UiElement shipping = GetDesignerDocumentElement(document, shippingIndex);
        UiElement orders = GetDesignerDocumentElement(document, ordersIndex);
        Assert.That(shipping.Children.Single(), Is.InstanceOf<UiInstance>());
        UiElement shippingPrivateRoot = UiNode.EnumerateAllElements(shipping)
            .Single(element => element.HasClass("search-field"));
        UiElement ordersPrivateRoot = UiNode.EnumerateAllElements(orders)
            .Single(element => element.HasClass("search-field"));

        Assert.That(shippingPrivateRoot.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> shippingBackground), Is.True);
        Assert.That(shippingBackground.Value, Is.EqualTo(new RgbaColor(0x25, 0x37, 0x46, 255)));
        Assert.That(ordersPrivateRoot.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> ordersBackground), Is.True);
        Assert.That(ordersBackground.Value, Is.EqualTo(new RgbaColor(0x3d, 0x34, 0x2a, 255)));
        Assert.That(rendered.SourceControls.Single(control => control.NodeIndex == shippingIndex).Height, Is.EqualTo(52).Within(0.001));
        Assert.That(rendered.SourceControls.Single(control => control.NodeIndex == ordersIndex).Height, Is.EqualTo(52).Within(0.001));

        TextBox shippingQuery = UiNode.EnumerateAllElements(shipping).OfType<TextBox>()
            .Single(element => element.Id == "query");
        TextBox ordersQuery = UiNode.EnumerateAllElements(orders).OfType<TextBox>()
            .Single(element => element.Id == "query");
        Assert.That(shippingQuery, Is.Not.SameAs(ordersQuery));
        Assert.That(draft.Description.Nodes.Select(node => node.Id), Does.Not.Contain("query"));

        UiElement indicator = GetDesignerDocumentElement(document, IndexOf(draft.Description, "indicator"));
        UiElement indicatorPreview = UiNode.EnumerateAllElements(indicator)
            .Single(element => element.HasClass("indicator-button"));
        Assert.That(UiNode.EnumerateAllElements(indicatorPreview).SingleOrDefault(
            element => element.HasClass("indicator-button-preview-ring")), Is.Not.Null);

        const string addressSource = "<div><example-address-editor id=\"address\"></example-address-editor></div>";
        var addressDraft = DesignerFormCompiler.Compile(addressSource, path, root, project, null);
        using IDisposable addressDocument = CreateDesignerApplicationDocument(addressDraft.Description);
        UiElement address = GetDesignerDocumentElement(addressDocument, IndexOf(addressDraft.Description, "address"));
        Assert.That(UiNode.EnumerateAllElements(address).OfType<Label>()
            .Any(label => label.Text == "Preview · example.address-editor"), Is.True);
    }

    [Test]
    public async Task Contacts_draft_keeps_template_selection_and_command_through_source_edits()
    {
        string root = SampleDirectory("Contacts");
        string path = Path.Combine(root, "Form.html");
        DesignerProject project = await DesignerProject.ReadAsync(Path.Combine(root, "Gubb.Contacts.csproj"));
        string template = Path.Combine(root, "ContactCard.html");
        var cardDraft = DesignerFormCompiler.Compile(File.ReadAllText(template), template, root, project, null);
        using var cardPreview = CreateDesignerApplicationDocument(cardDraft.Description);
        string original = File.ReadAllText(path);
        var draft = DesignerFormCompiler.Compile(original, path, root, project, null);
        using var preview = CreateDesignerApplicationDocument(draft.Description);
        var spans = DesignerSourceEdits.ReadSourceSpans(original, draft.Description, path);
        int list = IndexOf(draft.Description, "contacts");
        int card = IndexOf(draft.Description, "selected-contact");
        Assert.That(original[spans[card].StartOffset..spans[card].EndOffset], Does.StartWith("<contact-card "));
        string edited = DesignerSourceEdits.SetInlineStyleProperty(original, draft.Description, list, "width", "240px");
        var changed = DesignerFormCompiler.Compile(edited, path, root, project, null);
        int button = IndexOf(changed.Description, "edit");
        edited = DesignerSourceEdits.SetInlineStyleProperty(edited, changed.Description, button, "width", "112px");
        var reopened = DesignerFormCompiler.Compile(edited, path, root, project, null);
        using var worker = CreateDesignerCanvasWorker();
        var response = RunDesignerCanvas(worker, new CanvasRequest
        {
            Operation = "render", RequestId = 1, ProjectRoot = root, Project = project, FormPath = path,
            Html = edited, Width = 840, Height = 500, Scale = 1
        });
        Assert.That(response.Success, Is.True, response.Error);
        Assert.That(response.SourceControls.Select(control => control.NodeIndex), Does.Contain(list).And.Contain(card));
        Assert.That(response.SourceControls.Single(control => control.NodeIndex == card).Caption, Does.StartWith("<contact-card>"));
        Assert.That(edited, Does.Contain("item-template=\"ContactCard.gubb\"").And.Contain("bind-selected-item=\"SelectedContact\""));
        Assert.That(edited, Does.Contain("bind-command-parameter=\"SelectedContact\"").And.Contain("bind-item=\"SelectedContact\""));
        Assert.That(reopened.BindingPlan!.Declarations.Select(item => (item.TargetId, item.PropertyName, item.Mode)),
            Is.EqualTo(draft.BindingPlan!.Declarations.Select(item => (item.TargetId, item.PropertyName, item.Mode))));
    }

    [TestCase("html")]
    [TestCase("xaml")]
    [TestCase("gubb")]
    public void Preferences_edits_belong_to_the_caller_of_each_wrapper_format(string extension)
    {
        using var directory = new TemporaryDirectory();
        string sample = Path.Combine(SampleDirectory("Preferences"), "Forms");
        string path = Path.Combine(sample, "Preferences", "Sections.html");
        string root = sample;
        string source = File.ReadAllText(path);
        string wrapper = Path.Combine(sample, "SettingsSection." + extension);
        if (extension == "gubb")
        {
            // The consumer has neither the producer's source nor its CSS.
            var definition = HtmlUiCompiler.CompileRelativeHtmlFile(Path.Combine(sample, "SettingsSection.html"),
                "SettingsSection", includeSourceMap: false, projectRoot: sample, wrapperDefinition: true);
            root = directory.Path;
            wrapper = Path.Combine(root, "SettingsSection.gubb");
            using (FileStream stream = File.Create(wrapper))
                CompiledUiCodec.Write(stream, definition.Description);
            Directory.CreateDirectory(Path.Combine(root, "Preferences"));
            Directory.CreateDirectory(Path.Combine(root, "styles"));
            File.Copy(Path.Combine(sample, "styles", "preferences.css"), Path.Combine(root, "styles", "preferences.css"));
            path = Path.Combine(root, "Preferences", "Sections.html");
            File.WriteAllText(path, source);
        }
        DesignerProject project = new()
        {
            IntermediateDirectory = directory.Path,
            Wrappers = [wrapper],
            Forms = [new DesignerProject.Item { FullPath = path, OutputFile = "Form.gubb", ResourceName = "Form.gubb" }]
        };
        var initial = DesignerFormCompiler.Compile(source, path, root, project, null);
        using var preview = CreateDesignerApplicationDocument(initial.Description);
        int account = IndexOf(initial.Description, "account");
        int greeting = IndexOf(initial.Description, "greeting");
        int body = DesignerFormCompiler.ContentIndex(initial.Description, account);
        var spans = DesignerSourceEdits.ReadSourceSpans(source, initial.Description, path);
        Assert.That(spans.ContainsKey(body), Is.False);
        Assert.That(source[spans[account].StartOffset..spans[account].EndOffset], Does.StartWith("<settings-section "));
        Assert.That(source[spans[greeting].StartOffset..spans[greeting].EndOffset], Does.Contain("bind-value=\"Greeting\""));
        string edited = DesignerSourceEdits.SetInlineStyleProperty(source, initial.Description, account, "width", "350px");
        var next = DesignerFormCompiler.Compile(edited, path, root, project, null);
        Assert.That(DesignerSourceEdits.InspectorCandidateMatches(initial.Description, next.Description,
            account, edited, "account", "", "350px", ""), Is.True);
        int offset = DesignerSourceEdits.ResolveInsertionOffset(edited, next.Description, account, greeting);
        string inserted = edited.Insert(offset, "<label id=\"note\">Details</label>");
        var candidate = DesignerFormCompiler.Compile(inserted, path, root, project, null);
        string restored = DesignerSourceEdits.RemoveSubtree(inserted, candidate.Description, IndexOf(candidate.Description, "note"));
        Assert.That(restored, Is.EqualTo(edited));
        Assert.That(edited, Does.Contain("caption=\"Account\"").And.Contain("caption=\"Editor\""));
    }

    [TestCase("html")]
    [TestCase("xaml")]
    [TestCase("gubb")]
    public void Wrapper_default_width_stays_inherited_when_the_caller_edits_its_class(string extension)
    {
        using var directory = new TemporaryDirectory();
        string root = directory.Path;
        string path = Path.Combine(root, "Form.html");
        string wrapperPath = Path.Combine(root, "SettingsSection." + extension);
        const string markup = "<div><settings-section id=\"account\"></settings-section></div>";
        if (extension == "html")
            File.WriteAllText(wrapperPath, "<div class=\"section\" style=\"width: 200px\"><div gubb-content></div></div>");
        else if (extension == "xaml")
            File.WriteAllText(wrapperPath, "<View xmlns=\"urn:gubb\"><Panel Class=\"section\" Style=\"width: 200px\"><Panel GubbContent=\"true\"/></Panel></View>");
        else
        {
            string definitionPath = Path.Combine(root, "SettingsSection.html");
            File.WriteAllText(definitionPath, "<div class=\"section\" style=\"width: 200px\"><div gubb-content></div></div>");
            CompiledUiDescription definition = HtmlUiCompiler.CompileRelativeHtmlFile(definitionPath,
                definitionPath, includeSourceMap: false, projectRoot: root, wrapperDefinition: true).Description;
            using var output = File.Create(wrapperPath);
            CompiledUiCodec.Write(output, definition);
        }
        File.WriteAllText(path, markup);
        var project = new DesignerProject
        {
            IntermediateDirectory = root,
            Wrappers = [wrapperPath],
            Forms = [new DesignerProject.Item { FullPath = path, OutputFile = "Form.gubb", ResourceName = "Form.gubb" }]
        };

        var initial = DesignerFormCompiler.Compile(markup, path, root, project, null);
        int account = IndexOf(initial.Description, "account");
        Assert.That(DesignerSourceEdits.InlineDimensionText(initial.Description, account, "width"), Is.Empty);
        Assert.That(DesignerSourceEdits.InlineDimensionText(initial.Description.Nodes[account], "width"), Is.EqualTo("200px"));

        string sized = DesignerSourceEdits.SetInlineStyleProperty(markup, initial.Description, account, "width", "240px");
        var sizedResult = DesignerFormCompiler.Compile(sized, path, root, project, null);
        Assert.That(DesignerSourceEdits.InlineDimensionText(sizedResult.Description, account, "width"), Is.EqualTo("240px"));

        string cleared = DesignerSourceEdits.SetInlineStyleProperty(sized, sizedResult.Description, account, "width", "");
        var clearedResult = DesignerFormCompiler.Compile(cleared, path, root, project, null);
        Assert.That(DesignerSourceEdits.InlineDimensionText(clearedResult.Description, account, "width"), Is.Empty);
        Assert.That(DesignerSourceEdits.InlineDimensionText(clearedResult.Description.Nodes[account], "width"), Is.EqualTo("200px"));

        string classChanged = DesignerSourceEdits.ApplyIdentitySizeFields(cleared, clearedResult.Description,
            account, "account", "caller", "", "",
            text => DesignerFormCompiler.Compile(text, path, root, project, null).Description);
        var classChangedResult = DesignerFormCompiler.Compile(classChanged, path, root, project, null);
        Assert.That(DesignerSourceEdits.InspectorCandidateMatches(clearedResult.Description,
            classChangedResult.Description, account, classChanged, "account", "caller", "", ""), Is.True);
        Assert.That(classChangedResult.Description.Nodes[account].Classes, Is.EqualTo(new[] { "section", "caller" }));
        Assert.That(DesignerSourceEdits.InlineDimensionText(classChangedResult.Description, account, "width"), Is.Empty);
    }

    [Test]
    public async Task Declared_component_has_a_passive_preview_and_keeps_literal_and_live_properties()
    {
        using var directory = new TemporaryDirectory();
        string path = Path.Combine(directory.Path, "Form.html");
        string projectPath = Path.Combine(directory.Path, "ComponentPreview.csproj");
        const string source = """
            <div id="form" gubb-model="App.Model" style="display: flex; flex-direction: row; align-items: center">
              <example-rating id="rating" gubb-param-caption="Score" bind-value.one-way="Score">
                <div id="caller">Caller content</div>
              </example-rating>
            </div>
            """;
        File.WriteAllText(path, source);
        File.WriteAllText(projectPath, """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0-windows</TargetFramework>
              </PropertyGroup>
              <ItemGroup>
                <GubbForm Include="Form.html" />
              </ItemGroup>
            </Project>
            """);
        string intermediateDirectory = Path.Combine(directory.Path, "obj", "Debug", "net10.0-windows");
        Directory.CreateDirectory(intermediateDirectory);
        var declarations = new GubbComponentDeclarations([
            new("example.rating", "NotLoaded", "Example.Rating", [new ComponentMarkupName("html", "example-rating")],
                [new GubbBindableProperty("Value", "ValueProperty")])
        ]);
        using (var stream = File.Create(Path.Combine(intermediateDirectory, "gubb-component-declarations.json")))
            declarations.Write(stream);

        DesignerProject project = await DesignerProject.ReadAsync(projectPath, "Debug", "Any CPU");
        var result = DesignerFormCompiler.Compile(source, path, directory.Path, project, null);
        using var preview = CreateDesignerApplicationDocument(result.Description);
        using var worker = CreateDesignerCanvasWorker();
        CanvasResponse rendered = RunDesignerCanvas(worker, new CanvasRequest
        {
            Operation = "render", RequestId = 1, ProjectRoot = directory.Path, Project = project, FormPath = path,
            Html = source, Width = 640, Height = 360, Scale = 1
        });
        Assert.That(rendered.Success, Is.True, rendered.Error);
        CanvasSourceControl caller = rendered.SourceControls.Single(control =>
            control.NodeIndex == IndexOf(result.Description, "caller"));
        Assert.That(caller.HasPlacement, Is.True);

        string edited = DesignerSourceEdits.SetInlineStyleProperty(source, result.Description,
            IndexOf(result.Description, "rating"), "width", "160px");
        var reopened = DesignerFormCompiler.Compile(edited, path, directory.Path, project, null);
        Assert.That(edited, Does.Contain("gubb-param-caption=\"Score\" bind-value.one-way=\"Score\""));
        Assert.That(reopened.BindingPlan!.Declarations.Single().ComponentPropertyName, Is.EqualTo("Value"));
        var error = Assert.Throws<HtmlCompilationException>(() => DesignerFormCompiler.Compile(
            edited.Replace("example-rating", "unknown-rating"), path, directory.Path, project, null));
        Assert.That(error!.Message, Does.Contain("unknown-rating"));
        Assert.That(File.ReadAllText(path), Is.EqualTo(source));
    }

    [Test]
    public void Designer_hides_click_edits_for_command_buttons_and_preserves_bound_grid_source()
    {
        const string source = """
            <div id="form" gubb-model="JobsDesk.Model">
              <button id="open" bind-command="OpenJob" bind-command-parameter="SelectedJob">Open</button>
              <button id="refresh" on-click="OldRefresh">Refresh</button>
              <gubb-data-grid id="jobs" bind-items="Jobs" bind-columns="JobColumns">
                <gubb-column header="Name" width="180"></gubb-column>
                <gubb-column header="Owner" width="120"></gubb-column>
              </gubb-data-grid>
            </div>
            """;
        CompiledUiDescription original = HtmlUiCompiler.CompileWithBindings(source, "jobs.html", includeSourceMap: true,
            bindings: _ => { });
        int buttonIndex = IndexOf(original, "open");

        Assert.That(DesignerSourceEdits.GetVisualStudioAuthoredEvents(source, original, buttonIndex), Is.Empty);
        Assert.Throws<InvalidDataException>(() => DesignerSourceEdits.SetEventHandler(
            source, original, buttonIndex, "Click", "OpenJobFromClick"));
        string replacedClick = DesignerSourceEdits.SetEventHandler(source, original,
            IndexOf(original, "refresh"), "Click", "RefreshJobs");
        Assert.That(replacedClick, Does.Contain("on-click=\"RefreshJobs\""));
        Assert.That(replacedClick, Does.Not.Contain("OldRefresh"));
        Assert.That(replacedClick, Does.Contain("bind-command=\"OpenJob\" bind-command-parameter=\"SelectedJob\""));

        CompiledUiDescription afterClickEdit = HtmlUiCompiler.CompileWithBindings(replacedClick, "jobs.html",
            includeSourceMap: true, bindings: _ => { });
        string edited = DesignerSourceEdits.SetInlineStyleProperty(replacedClick, afterClickEdit,
            IndexOf(afterClickEdit, "open"), "width", "96px");
        CompiledUiDescription candidate = HtmlUiCompiler.CompileWithBindings(edited, "jobs.html", includeSourceMap: true,
            bindings: _ => { });
        using var directory = new TemporaryDirectory();
        string path = Path.Combine(directory.Path, "jobs.html");
        using (DesignerSourceFile.StagedFile staged = DesignerSourceFile.Stage(path, edited, hasBom: false, 1_000_000))
            staged.Replace();
        DesignerSourceFile.Snapshot reopenedSource = DesignerSourceFile.Capture(path, 1_000_000);
        CompiledUiDescription reopened = HtmlUiCompiler.CompileWithBindings(reopenedSource.Source!, path,
            includeSourceMap: true, bindings: _ => { });

        Assert.That(reopenedSource.Source, Is.EqualTo(edited));
        Assert.That(edited, Does.Contain("bind-command=\"OpenJob\" bind-command-parameter=\"SelectedJob\""));
        Assert.That(edited, Does.Contain("<gubb-column header=\"Name\" width=\"180\"></gubb-column>"));
        Assert.That(edited, Does.Contain("<gubb-column header=\"Owner\" width=\"120\"></gubb-column>"));
        Assert.That(DesignerSourceEdits.SameCompiledNodes(candidate, reopened), Is.True);
    }

    [Test]
    public void Bound_source_edits_retain_declarations_and_literal_defaults()
    {
        const string source = "<div id=\"form\" gubb-model=\"Example.Model\"><label id=\"name\" bind-text=\"Name\">Default name</label><input id=\"entry\" type=\"text\" value=\"Initial value\" bind-value=\"Name\"></div>";
        HtmlBindingPlan? plan = null;
        CompiledUiDescription model = HtmlUiCompiler.CompileWithBindings(source, "form.html", includeSourceMap: true,
            bindings: observed => plan = observed);
        Assert.That(plan, Is.Not.Null);
        Assert.That(plan!.Declarations.Select(declaration => declaration.TargetId), Is.EqualTo(new[] { "name", "entry" }));

        string captionEdit = DesignerSourceEdits.ReplaceCaption(source, model, IndexOf(model, "name"), "Edited default");
        Assert.That(captionEdit, Does.Contain("bind-text=\"Name\">Edited default</label>"));
        Assert.That(HtmlUiCompiler.CompileWithBindings(captionEdit, "form.html", true, _ => { }).Nodes
            .Single(node => node.Id == "name").Content.OfType<CompiledContent.Text>().Single().Value, Is.EqualTo("Edited default"));

        CompiledUiDescription captionModel = HtmlUiCompiler.CompileWithBindings(captionEdit, "form.html", true, _ => { });
        string renamed = DesignerSourceEdits.SetAuthoredIdOrClass(captionEdit, captionModel, IndexOf(captionModel, "entry"), "id", "renamed-entry");
        Assert.That(renamed, Does.Contain("id=\"renamed-entry\" type=\"text\" value=\"Initial value\" bind-value=\"Name\""));

        CompiledUiDescription renamedModel = HtmlUiCompiler.CompileWithBindings(renamed, "form.html", true, _ => { });
        string removed = DesignerSourceEdits.RemoveSubtree(renamed, renamedModel, IndexOf(renamedModel, "renamed-entry"));
        Assert.That(removed, Does.Not.Contain("bind-value"));
        Assert.That(removed, Does.Contain("gubb-model=\"Example.Model\""));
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
        const string source = "<div id=\"order\" gubb-model=\"Example.OrderModel\"><label id=\"heading\">Order default</label><div id=\"address\" gubb-include=\"partials/address.html\" gubb-bind-model=\"ShippingAddress\"></div></div>";
        const string partial = "<div gubb-model=\"Example.AddressModel\"><input id=\"street\" type=\"text\" value=\"Street default\" bind-value=\"Street\"></div>";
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
        Assert.That(reopened.Source, Does.Contain("id=\"order\" gubb-model=\"Example.OrderModel\""));
        Assert.That(reopened.Source, Does.Contain("gubb-include=\"partials/address.html\" gubb-bind-model=\"ShippingAddress\""));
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
    public void Designer_writer_round_trips_standard_and_masked_picker_values()
    {
        const string source = """
            <div id="form">
              <gubb-date-picker id="date-standard" selected-date="2026-11-23"></gubb-date-picker>
              <gubb-date-picker id="date-masked" picker-mode="masked" selected-date="2026-11-24"></gubb-date-picker>
              <gubb-time-picker id="time-standard" selected-time="13:14:15"></gubb-time-picker>
              <gubb-time-picker id="time-masked" picker-mode="masked" selected-time="13:14:16"></gubb-time-picker>
              <gubb-time-picker id="time-minutes" time-precision="minutes" selected-time="13:14:00"></gubb-time-picker>
              <gubb-time-picker id="time-seconds" time-precision="seconds" selected-time="13:14:17"></gubb-time-picker>
            </div>
            """;
        var (_, saved, reopened) = DesignerModelRoundTrip(source);

        Assert.That(saved, Does.Contain("selected-date=\"2026-11-23\""));
        Assert.That(saved, Does.Contain("selected-date=\"2026-11-24\" picker-mode=\"masked\""));
        Assert.That(saved, Does.Contain("selected-time=\"13:14:15\""));
        Assert.That(saved, Does.Contain("selected-time=\"13:14:16\" picker-mode=\"masked\""));
        Assert.That(saved, Does.Contain("selected-time=\"13:14:00\" time-precision=\"minutes\""));
        Assert.That(saved, Does.Contain("selected-time=\"13:14:17\" time-precision=\"seconds\""));

        using PreparedUi prepared = CompiledUiLoader.Prepare(reopened);
        DatePicker standardDate = prepared.Instance.Find<DatePicker>("date-standard")!;
        DatePicker maskedDate = prepared.Instance.Find<DatePicker>("date-masked")!;
        TimePicker standardTime = prepared.Instance.Find<TimePicker>("time-standard")!;
        TimePicker maskedTime = prepared.Instance.Find<TimePicker>("time-masked")!;
        TimePicker minuteTime = prepared.Instance.Find<TimePicker>("time-minutes")!;
        TimePicker explicitSecondsTime = prepared.Instance.Find<TimePicker>("time-seconds")!;
        Assert.That(standardDate.IsMasked, Is.False);
        Assert.That(standardDate.SelectedDate, Is.EqualTo(new DateOnly(2026, 11, 23)));
        Assert.That(maskedDate.IsMasked, Is.True);
        Assert.That(maskedDate.SelectedDate, Is.EqualTo(new DateOnly(2026, 11, 24)));
        Assert.That(standardTime.IsMasked, Is.False);
        Assert.That(standardTime.SelectedTime, Is.EqualTo(new TimeOnly(13, 14, 15)));
        Assert.That(maskedTime.IsMasked, Is.True);
        Assert.That(maskedTime.SelectedTime, Is.EqualTo(new TimeOnly(13, 14, 16)));
        Assert.That(minuteTime.Precision, Is.EqualTo(TimePickerPrecision.Minutes));
        Assert.That(minuteTime.SelectedTime, Is.EqualTo(new TimeOnly(13, 14)));
        Assert.That(explicitSecondsTime.Precision, Is.EqualTo(TimePickerPrecision.Seconds));
        Assert.That(explicitSecondsTime.SelectedTime, Is.EqualTo(new TimeOnly(13, 14, 17)));
    }

    [Test]
    public void Designer_writer_round_trips_empty_and_selected_list_models()
    {
        const string source = """
            <div id="form">
              <gubb-domain-up-down id="domain-empty" model='{"items":[],"selectedIndex":-1}'></gubb-domain-up-down>
              <gubb-domain-up-down id="domain-selected" model='{"items":["North","South"],"selectedIndex":1}'></gubb-domain-up-down>
              <gubb-list-box id="list-empty"></gubb-list-box>
              <gubb-list-box id="list-selected" selected-index="1"><li>North</li><li>South</li></gubb-list-box>
            </div>
            """;
        var (_, saved, reopened) = DesignerModelRoundTrip(source);

        Assert.That(saved, Does.Contain("model=\"{&quot;items&quot;:[],&quot;selectedIndex&quot;:-1}\""));
        Assert.That(saved, Does.Contain("model=\"{&quot;items&quot;:[&quot;North&quot;,&quot;South&quot;],&quot;selectedIndex&quot;:1}\""));
        Assert.That(saved, Does.Contain("<gubb-list-box id=\"list-empty\""));
        Assert.That(saved, Does.Contain("<gubb-list-box id=\"list-selected\" selected-index=\"1\""));

        using PreparedUi prepared = CompiledUiLoader.Prepare(reopened);
        DomainUpDown emptyDomain = prepared.Instance.Find<DomainUpDown>("domain-empty")!;
        DomainUpDown selectedDomain = prepared.Instance.Find<DomainUpDown>("domain-selected")!;
        ListBox emptyList = prepared.Instance.Find<ListBox>("list-empty")!;
        ListBox selectedList = prepared.Instance.Find<ListBox>("list-selected")!;
        Assert.That(emptyDomain.Items, Is.Empty);
        Assert.That(emptyDomain.SelectedIndex, Is.EqualTo(-1));
        Assert.That(selectedDomain.Items, Is.EqualTo(new[] { "North", "South" }));
        Assert.That(selectedDomain.SelectedIndex, Is.EqualTo(1));
        Assert.That(emptyList.Items, Is.Empty);
        Assert.That(emptyList.SelectedItem, Is.Null);
        Assert.That(selectedList.Items.Select(item => item.Text), Is.EqualTo(new[] { "North", "South" }));
        Assert.That(selectedList.SelectedItem?.Text, Is.EqualTo("South"));
    }

    [Test]
    public void Designer_range_slider_inspector_edit_uses_clamped_source_and_rejects_stale_pairs()
    {
        const string source = "<div id=\"form\"><gubb-range-slider id=\"range\" minimum=\"0\" maximum=\"100\" lower-value=\"-5\" upper-value=\"80\"></gubb-range-slider></div>";
        CompiledUiDescription model = HtmlUiCompiler.Compile(source, "designer-range.html");
        int index = IndexOf(model, "range");

        string edited = DesignerSourceEdits.SetRangeSliderSelection(source, model, index, 20, 90);
        CompiledUiDescription reopened = HtmlUiCompiler.Compile(edited, "designer-range.html");
        (int minimum, int maximum, int lower, int upper) = CompiledUiCodec.ReadRangeSliderSelection(
            reopened.Nodes.Single(node => node.Id == "range"));
        Assert.That((minimum, maximum, lower, upper), Is.EqualTo((0, 100, 20, 90)));

        Assert.Throws<InvalidDataException>(() => DesignerSourceEdits.SetRangeSliderSelection(
            source.Replace("maximum=\"100\"", "maximum=\"120\"", StringComparison.Ordinal),
            model, index, 20, 90));
        Assert.Throws<InvalidDataException>(() => DesignerSourceEdits.SetRangeSliderSelection(
            source.Replace("upper-value=\"80\"", "upper-value=\"85\"", StringComparison.Ordinal),
            model, index, 20, 90));
        Assert.Throws<InvalidDataException>(() => DesignerSourceEdits.SetRangeSliderSelection(
            source.Replace("lower-value=\"-5\"", "lower-value=\"101\"", StringComparison.Ordinal),
            model, index, 20, 90));
        Assert.That(source, Does.Contain("lower-value=\"-5\""));
        Assert.That(source, Does.Contain("upper-value=\"80\""));
    }

    [Test]
    public void Designer_writer_round_trips_disabled_range_slider_and_split_button_autofocus()
    {
        const string rangeSource = "<div id=\"form\"><gubb-range-slider id=\"range\" is-enabled=\"false\" is-tab-stop=\"true\" autofocus></gubb-range-slider></div>";
        CompiledUiDescription initialRange = HtmlUiCompiler.Compile(rangeSource, "designer-range.html");
        string savedRange = Program.HtmlSourceWriter.Write(initialRange);
        CompiledUiDescription reopenedRange = HtmlUiCompiler.Compile(savedRange, "designer-range.html");

        Assert.That(savedRange, Does.Contain("is-enabled=\"false\""));
        Assert.That(savedRange, Does.Not.Contain(" disabled"));
        Assert.That(savedRange, Does.Contain("id=\"range\"").And.Contains("autofocus"));

        CompiledNodeDefinition rangeNode = reopenedRange.Nodes.Single(node => node.Id == "range");
        Assert.That(CompiledUiCodec.ReadRangeSliderSelection(rangeNode), Is.EqualTo((0, 100, 0, 100)));
        Assert.That(rangeNode.Properties.Single(property => property.Key == "is-enabled").Value.Value, Is.EqualTo(false));
        Assert.That(rangeNode.Properties.Any(property => property.Key == "autofocus"), Is.True);

        const string splitSource = "<div id=\"form\"><gubb-split-button id=\"save\" autofocus>Save</gubb-split-button></div>";
        CompiledUiDescription initialSplit = HtmlUiCompiler.Compile(splitSource, "designer-split.html");
        string savedSplit = Program.HtmlSourceWriter.Write(initialSplit);
        CompiledUiDescription reopenedSplit = HtmlUiCompiler.Compile(savedSplit, "designer-split.html");
        Assert.That(savedSplit, Does.Contain("<gubb-split-button").And.Contains("autofocus"));
        CompiledNodeDefinition splitNode = reopenedSplit.Nodes.Single(node => node.Id == "save");
        Assert.That(splitNode.Properties.Any(property => property.Key == "autofocus"), Is.True);
        using PreparedUi prepared = CompiledUiLoader.Prepare(reopenedRange);
        Assert.That(prepared.Instance.Find<RangeSlider>("range")!.IsEnabled, Is.False);
        using PreparedUi splitPrepared = CompiledUiLoader.Prepare(reopenedSplit);
        Assert.That(splitPrepared.InitialFocusTarget,
            Is.SameAs(splitPrepared.Instance.Find<SplitButton>("save")!.PrimaryButton));

        const string splitContainerSource = """
            <div id="form">
              <gubb-split-container id="split" collapsed-pane="second">
                <div id="first-pane"></div>
                <div id="second-pane"></div>
              </gubb-split-container>
            </div>
            """;
        CompiledUiDescription initialSplitContainer = HtmlUiCompiler.Compile(splitContainerSource, "designer-split-container.html");
        string savedSplitContainer = Program.HtmlSourceWriter.Write(initialSplitContainer);
        CompiledUiDescription reopenedSplitContainer = HtmlUiCompiler.Compile(savedSplitContainer, "designer-split-container.html");
        Assert.That(savedSplitContainer, Does.Contain("collapsed-pane=\"second\""));
        Assert.That(reopenedSplitContainer.Nodes.Single(node => node.Id == "split").Properties
            .Single(property => property.Key == "collapsed-pane").Value.Value, Is.EqualTo("second"));
        CompiledUiDescription omittedSplitContainer = HtmlUiCompiler.Compile(
            "<div id=\"form\"><gubb-split-container id=\"split\"><div></div><div></div></gubb-split-container></div>",
            "designer-split-container.html");
        string savedOmittedSplitContainer = Program.HtmlSourceWriter.Write(omittedSplitContainer);
        CompiledUiDescription reopenedOmittedSplitContainer = HtmlUiCompiler.Compile(savedOmittedSplitContainer, "designer-split-container.html");
        Assert.That(reopenedOmittedSplitContainer.Nodes.Single(node => node.Id == "split").Properties
            .Any(property => property.Key == "collapsed-pane"), Is.False);

        const string focusSource = "<div id=\"form\"><input id=\"first\"><input id=\"second\" autofocus></div>";
        CompiledUiDescription initialFocus = HtmlUiCompiler.Compile(focusSource, "designer-focus.html");
        string savedFocus = Program.HtmlSourceWriter.Write(initialFocus);
        CompiledUiDescription reopenedFocus = HtmlUiCompiler.Compile(savedFocus, "designer-focus.html");
        using PreparedUi focusPrepared = CompiledUiLoader.Prepare(reopenedFocus);
        Assert.That(focusPrepared.InitialFocusTarget,
            Is.SameAs(focusPrepared.Instance.Find<TextBox>("second")));
    }

    [Test]
    public void Designer_writer_round_trips_chart_property_rich_text_and_status_models()
    {
        const string source = """
            <div id="form">
              <gubb-bar-chart id="chart" model='{"maximum":100,"bars":[{"label":"At limit","value":100}]}'></gubb-bar-chart>
              <gubb-property-grid id="properties" model='{"items":[{"key":"version","name":"Version","value":"1.2","isReadOnly":true}]}'></gubb-property-grid>
              <gubb-rich-text-view id="rich" model='{"runs":[{"text":"Default style","foreground":null,"fontSize":null},{"text":"Sized","foreground":"#205080","fontSize":18}]}'></gubb-rich-text-view>
              <gubb-status-bar id="status" model='{"panels":[{"text":"Ready","width":72},{"text":"Fills remaining width","width":null}]}'></gubb-status-bar>
            </div>
            """;
        var (_, saved, reopened) = DesignerModelRoundTrip(source);

        Assert.That(saved, Does.Contain("model=\"{&quot;maximum&quot;:100,&quot;bars&quot;:[{&quot;label&quot;:&quot;At limit&quot;,&quot;value&quot;:100}]}\""));
        Assert.That(saved, Does.Contain("model=\"{&quot;items&quot;:[{&quot;key&quot;:&quot;version&quot;,&quot;name&quot;:&quot;Version&quot;,&quot;value&quot;:&quot;1.2&quot;,&quot;isReadOnly&quot;:true}]}\""));
        Assert.That(saved, Does.Contain("&quot;foreground&quot;:null,&quot;fontSize&quot;:null"));
        Assert.That(saved, Does.Contain("&quot;text&quot;:&quot;Fills remaining width&quot;,&quot;width&quot;:null"));

        using PreparedUi prepared = CompiledUiLoader.Prepare(reopened);
        BarChart chart = prepared.Instance.Find<BarChart>("chart")!;
        PropertyGrid properties = prepared.Instance.Find<PropertyGrid>("properties")!;
        RichTextView richText = prepared.Instance.Find<RichTextView>("rich")!;
        StatusBar status = prepared.Instance.Find<StatusBar>("status")!;
        Assert.That(chart.Maximum, Is.EqualTo(100));
        Assert.That(chart.Bars, Is.EqualTo(new[] { new BarChartBar("At limit", 100) }));
        Assert.That(properties.Items, Has.Count.EqualTo(1));
        Assert.That(properties.Items[0].Key, Is.EqualTo("version"));
        Assert.That(properties.Items[0].IsReadOnly, Is.True);
        Assert.That(richText.Runs, Has.Count.EqualTo(2));
        Assert.That(richText.Runs[0].Text, Is.EqualTo("Default style"));
        Assert.That(richText.Runs[0].Foreground, Is.Null);
        Assert.That(richText.Runs[0].FontSize, Is.Null);
        Assert.That(richText.Runs[1].Foreground, Is.EqualTo(new RgbColor(0x20, 0x50, 0x80)));
        Assert.That(richText.Runs[1].FontSize, Is.EqualTo(18));
        Assert.That(status.Panels.Select(panel => (panel.Text, panel.Width)),
            Is.EqualTo(new[] { ("Ready", (double?)72), ("Fills remaining width", (double?)null) }));
    }

    private static (CompiledUiDescription Initial, string Saved, CompiledUiDescription Reopened)
        DesignerModelRoundTrip(string source)
    {
        CompiledUiDescription initial = HtmlUiCompiler.Compile(source, "designer-model.html");
        string saved = Program.HtmlSourceWriter.Write(initial);
        CompiledUiDescription reopened = HtmlUiCompiler.Compile(saved, "designer-model.html");
        return (initial, saved, reopened);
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
    public void DataGrid_designer_preserves_checkbox_and_fixed_choice_column_definitions()
    {
        const string json = "{\"columns\":[{\"header\":\"Enabled\",\"width\":72,\"editor\":\"checkbox\"},{\"header\":\"Status\",\"width\":120,\"editor\":\"fixed-choice\",\"choices\":[\"New\",\"Sent\"]}],\"rows\":[[\"true\",\"Sent\"]]}";
        string source = DataGridSource(json);
        (CompiledUiDescription initial, string saved, CompiledUiDescription reopened) =
            DesignerModelRoundTrip(source);
        string expected = DataGridCompiledModel.Parse(json).ToCanonicalJson();

        Assert.That(DataGridModel(initial), Is.EqualTo(expected));
        Assert.That(DataGridModel(reopened), Is.EqualTo(expected));
        using JsonDocument canonical = JsonDocument.Parse(expected);
        Assert.That(canonical.RootElement.GetProperty("columns")[0].GetProperty("editor").GetString(), Is.EqualTo("checkbox"));
        Assert.That(canonical.RootElement.GetProperty("columns")[1].GetProperty("choices").EnumerateArray()
            .Select(choice => choice.GetString()), Is.EqualTo(new[] { "New", "Sent" }));
    }

    [Test]
    public void DataGrid_designer_writer_rejects_invalid_models_with_diagnostics()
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
            "{\"columns\":[{\"header\":\"Enabled\",\"width\":40,\"editor\":\"checkbox\"}],\"rows\":[[\"yes\"]]}",
            "{\"columns\":[{\"header\":\"Enabled\",\"width\":40,\"editor\":\"checkbox\",\"choices\":[\"yes\"]}],\"rows\":[]}",
            "{\"columns\":[{\"header\":\"Status\",\"width\":40,\"editor\":\"fixed-choice\",\"choices\":[\"New\",\"New\"]}],\"rows\":[]}",
            "{\"columns\":[{\"header\":\"Status\",\"width\":40,\"editor\":\"fixed-choice\",\"choices\":[\"New\",\"Sent\"]}],\"rows\":[[\"Unknown\"]]}",
            "{\"columns\":[{\"header\":\"Status\",\"width\":40,\"editor\":\"fixed-choice\"}],\"rows\":[]}",
            "{\"columns\":[{\"header\":\"" + new string('x', 1_048_577) + "\",\"width\":40}],\"rows\":[]}"
        ];
        for (int modelIndex = 0; modelIndex < invalidModels.Length; modelIndex++)
        {
            string invalid = invalidModels[modelIndex];
            CompiledUiDescription invalidDescription = WithDataGridModel(description, invalid);
            InvalidDataException error = Assert.Throws<InvalidDataException>(() =>
                Program.HtmlSourceWriter.Write(invalidDescription))!;

            if (modelIndex == invalidModels.Length - 1)
                Assert.That(error.Message, Is.EqualTo("A compiled DataGrid requires a nested gubb-data-grid, id, one model string, and no content, events or instance boundary."));
            else
                Assert.That(error.Message, Is.EqualTo("The compiled DataGrid model for 'grid' is invalid."));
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

    [Test]
    public void ScrollPanel_viewport_inspector_edits_fixed_and_automatic_without_changing_css_height()
    {
        const string source = "<div><gubb-scroll-panel id=\"panel\" class=\"custom\" style=\"height: 300px\"><div></div></gubb-scroll-panel></div>";
        CompiledUiDescription original = HtmlUiCompiler.Compile(source);
        int index = IndexOf(original, "panel");
        string fixedSource = DesignerSourceEdits.ApplyIdentitySizeFields(source, original, index,
            "panel", "custom", string.Empty, "300px", _ => throw new AssertionException("Identity did not change."), "120");
        CompiledUiDescription fixedDescription = HtmlUiCompiler.Compile(fixedSource);
        CompiledNodeDefinition fixedPanel = fixedDescription.Nodes[IndexOf(fixedDescription, "panel")];
        Assert.That(fixedPanel.Properties.Single(property => property.Key == "viewport-height").Value.Value, Is.EqualTo(120d));
        Assert.That(DesignerSourceEdits.InlineDimensionText(fixedPanel, "height"), Is.EqualTo("300px"));
        Assert.That(DesignerSourceEdits.InspectorCandidateMatches(original, fixedDescription, index,
            fixedSource, "panel", "custom", string.Empty, "300px", "120"), Is.True);

        string automaticSource = DesignerSourceEdits.ApplyIdentitySizeFields(fixedSource, fixedDescription, index,
            "panel", "custom", string.Empty, "300px", _ => throw new AssertionException("Identity did not change."), "Automatic");
        CompiledUiDescription automatic = HtmlUiCompiler.Compile(automaticSource);
        Assert.That(automatic.Nodes[IndexOf(automatic, "panel")].Properties, Is.Empty);
        Assert.That(automaticSource, Does.Not.Contain("viewport-height"));
        Assert.That(DesignerSourceEdits.InspectorCandidateMatches(fixedDescription, automatic,
            index, automaticSource, "panel", "custom", string.Empty, "300px", "Automatic"), Is.True);

        string horizontalSource = source.Replace("<gubb-scroll-panel",
            "<gubb-scroll-panel viewport-height=\"200\" horizontal-scroll-bar=\"true\"", StringComparison.Ordinal);
        CompiledUiDescription horizontal = HtmlUiCompiler.Compile(horizontalSource);
        string allocatedSource = DesignerSourceEdits.ApplyIdentitySizeFields(horizontalSource,
            horizontal, IndexOf(horizontal, "panel"), "panel", "custom", string.Empty, "300px",
            _ => throw new AssertionException("Identity did not change."), "Automatic");
        Assert.That(allocatedSource, Does.Not.Contain("viewport-height"));
        CompiledUiDescription allocatedHorizontal = HtmlUiCompiler.Compile(allocatedSource);
        Assert.That(allocatedHorizontal.Nodes[IndexOf(allocatedHorizontal, "panel")].Properties
            .Select(property => property.Key), Is.EqualTo(new[] { "horizontal-scroll-bar" }));
        Assert.That(Program.HtmlSourceWriter.Write(allocatedHorizontal),
            Does.Contain("horizontal-scroll-bar=\"true\""));

        string saved = Program.HtmlSourceWriter.Write(fixedDescription);
        Assert.That(saved, Does.Contain("viewport-height=\"120\""));
        CompiledUiDescription reopenedFixed = HtmlUiCompiler.Compile(saved);
        CompiledNodeDefinition reopenedFixedPanel = reopenedFixed.Nodes[IndexOf(reopenedFixed, "panel")];
        Assert.That(reopenedFixedPanel.Properties.Single(property => property.Key == "viewport-height").Value.Value,
            Is.EqualTo(120d));
        Assert.That(DesignerSourceEdits.InlineDimensionText(reopenedFixedPanel, "height"), Is.EqualTo("300px"));

        string savedAutomatic = Program.HtmlSourceWriter.Write(automatic);
        CompiledUiDescription reopenedAutomatic = HtmlUiCompiler.Compile(savedAutomatic);
        CompiledNodeDefinition reopenedAutomaticPanel = reopenedAutomatic.Nodes[IndexOf(reopenedAutomatic, "panel")];
        Assert.That(reopenedAutomaticPanel.Properties, Is.Empty);
        Assert.That(DesignerSourceEdits.InlineDimensionText(reopenedAutomaticPanel, "height"), Is.EqualTo("300px"));
    }

    [Test]
    public void ScrollPanel_writer_rejects_duplicate_false_and_invalid_property_records()
    {
        static CompiledUiDescription ScrollPanelWith(params CompiledPropertyValue[] properties) => new(
        [
            new CompiledNodeDefinition("element", tag: "form", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("scrollpanel", id: "results", tag: "div", properties: properties)
        ]);

        CompiledUiDescription[] invalidDescriptions =
        [
            ScrollPanelWith(new CompiledPropertyValue("viewport-height", CompiledValue.From(0d))),
            ScrollPanelWith(new CompiledPropertyValue("horizontal-scroll-bar", CompiledValue.From(1d))),
            ScrollPanelWith(
                new CompiledPropertyValue("horizontal-scroll-bar", CompiledValue.From(false)),
                new CompiledPropertyValue("horizontal-scroll-bar", CompiledValue.From(false)))
        ];

        foreach (CompiledUiDescription description in invalidDescriptions)
            Assert.Throws<InvalidDataException>(() => Program.HtmlSourceWriter.Write(description));
    }

    private static int IndexOf(CompiledUiDescription model, string? id) =>
        model.Nodes.Select((node, index) => (node, index)).Single(pair => pair.node.Id == id).index;

    private static IDisposable CreateDesignerCanvasWorker()
    {
        Type workerType = DesignerProgramType().GetNestedType("VisualStudioCanvasWorker", BindingFlags.NonPublic)!;
        return (IDisposable)Activator.CreateInstance(workerType, nonPublic: true)!;
    }

    private static CanvasResponse RunDesignerCanvas(IDisposable worker, CanvasRequest request)
    {
        MethodInfo handle = worker.GetType().GetMethod("Handle", BindingFlags.Instance | BindingFlags.NonPublic)!;
        return (CanvasResponse)handle.Invoke(worker, [request])!;
    }

    private static Type DesignerProgramType() => typeof(DesignerSourceEdits).Assembly.GetType("Gubb.Designer.Program", throwOnError: true)!;

    private static IDisposable CreateDesignerApplicationDocument(CompiledUiDescription model,
        IReadOnlyDictionary<string, EventHandler>? handlers = null)
    {
        Type programType = DesignerProgramType();
        Type documentType = programType.GetNestedType("ApplicationDocument", BindingFlags.NonPublic)!;
        MethodInfo browserFactoryMethod = programType.GetMethod("CreateFileBrowserPreview", BindingFlags.Static | BindingFlags.NonPublic)!;
        var browserFactory = (Func<UiElement>)browserFactoryMethod.CreateDelegate(typeof(Func<UiElement>));
        MethodInfo create = documentType.GetMethod("CreateForDesigner", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!;
        object document = create.Invoke(null, [model, handlers ?? new Dictionary<string, EventHandler>(StringComparer.Ordinal), browserFactory])!;
        PropertyInfo rootProperty = documentType.GetProperty("Root", BindingFlags.Instance | BindingFlags.NonPublic)!;
        new StyleResolver().Update((UiRoot)rootProperty.GetValue(document)!, 640, 480);
        return (IDisposable)document;
    }

    private static UiElement GetDesignerDocumentElement(IDisposable document, int index)
    {
        MethodInfo elementAt = document.GetType().GetMethod("ElementAt", BindingFlags.Instance | BindingFlags.NonPublic)!;
        return (UiElement)elementAt.Invoke(document, [index])!;
    }

    private static bool TryDesignerInsertionLayout(IDisposable document, CompiledUiDescription model, int parentIndex,
        UiElement parent, int? referenceNodeIndex, out int rawContentIndex, out string axis, out bool reverse)
    {
        Type editorType = DesignerProgramType().GetNestedType("DesignerEditor", BindingFlags.NonPublic)!;
        MethodInfo operation = editorType.GetMethod("TryGetSupportedInsertionLayout", BindingFlags.Static | BindingFlags.NonPublic)!;
        Type axisType = operation.GetParameters()[6].ParameterType.GetElementType()!;
        object?[] arguments = [document, model, parentIndex, parent, referenceNodeIndex, -1, Activator.CreateInstance(axisType), false];
        bool accepted = (bool)operation.Invoke(null, arguments)!;
        rawContentIndex = (int)arguments[5]!;
        axis = arguments[6]!.ToString()!;
        reverse = (bool)arguments[7]!;
        return accepted;
    }

    private static string DataGridSource(string json) =>
        "<div id=\"form\"><gubb-data-grid id=\"grid\" model=\"" + WebUtility.HtmlEncode(json) + "\"></gubb-data-grid></div>";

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
