extern alias PlaygroundWin32;
extern alias PlaygroundWayland;

using System.Reflection;
using System.Text;
using System.Threading;
using Gubb.Assets;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Hosting;
using Gubb.Html;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.UiPilot.Protocol;
using Gubb.Themes;
using Gubb.TextLayout;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
[NonParallelizable]
public sealed class PlaygroundHostedSampleAcceptanceTests
{
    private sealed record Route(string Mode, string SampleType, bool Manual, double Width, double Height,
        string? ActionField = null, string? ExpectedActionText = null, bool RootFromPlacements = false,
        bool ActionChangesTheme = false, UiFrameMode Frame = UiFrameMode.Native, string? OutputFileName = null,
        string? ExpectedStateField = null, int? ExpectedSelectedTabIndex = null,
        string? ExpectedSelectedTabPageId = null, string? ActionInputProperty = null,
        string? ActionInputText = null, string? ExpectedHeightIncreaseId = null,
        string? FollowupActionField = null, string? ExpectedFollowupText = null,
        double? ExpectedFollowupFontSize = null, int? SelectTabIndexForCapture = null,
        string? ExpectedSelectedTabContent = null, int? ExpectedListBoxSelectionCount = null,
        string? ExpectedListBoxSelectedItemText = null, bool CheckFirstListViewRow = false,
        string? ExpectedProcessedLabelId = null, string? ExpectedProcessedLabelText = null);

    [Test]
    public void Published_scrollviewport_html_example_scrolls_to_both_document_edges_and_back()
    {
        const string html = """
            <div style="display:flex;gap:4px;height:160px">
              <gubb-scroll-bar viewport="log"
                   orientation="vertical" style="width:14px;min-width:14px;height:160px" id="bar"></gubb-scroll-bar>
              <div style="display:block;width:280px;min-width:280px;height:160px">
                <gubb-scroll-viewport id="log"
                     style="display:block;width:auto;height:160px;overflow-y:auto;overflow-x:auto">
                  <div style="display:block;width:auto;height:auto">
                    <div style="display:block;width:360px;height:360px">
                      <label id="log-line" style="display:block">Build log</label>
                    </div>
                  </div>
                </gubb-scroll-viewport>
              </div>
            </div>
            """;

        CompiledUiDescription compiled = HtmlUiCompiler.Compile(html, "scroll-viewport.html");
        using PreparedUi prepared = CompiledUiLoader.Prepare(compiled);
        using var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        root.AddChild(prepared.Instance);
        using var coordinator = new ControlCoordinator(root, static () => { },
            measureText: static (text, family, size, wrap, weight, identity, _, _) =>
                new TextContentMetrics(text.Length * size * 0.5, text.Length * size * 0.5, size * 1.2));
        var bounds = new LogicalBounds(0, 0, 564, 160);
        coordinator.Update(bounds);

        ScrollViewport viewport = prepared.Instance.Find<ScrollViewport>("log")!;
        Assert.That(prepared.Instance.Find<ScrollBar>("bar")!.Viewport, Is.SameAs(viewport));

        viewport.ScrollTo(double.MaxValue, double.MaxValue);
        coordinator.Update(bounds);
        Assert.That((viewport.ScrollOffsetX, viewport.ScrollOffsetY), Is.EqualTo((80d, 200d)));

        viewport.ScrollTo(0, 0);
        coordinator.Update(bounds);
        Assert.That((viewport.ScrollOffsetX, viewport.ScrollOffsetY), Is.EqualTo((0d, 0d)));
    }

    [TestCase("Win32")]
    [TestCase("Wayland")]
    public void Textarea_svg_label_activates_its_checkbox_through_hosted_pointer_input(string backend)
    {
        Assembly assembly = SampleAssembly(backend);
        using (Stream stream = assembly.GetManifestResourceStream("text-area.gubb")
            ?? throw new AssertionException($"{backend} TextArea compiled form resource is missing."))
        {
            CompiledUiDescription description = CompiledUiCodec.Read(stream);
            CompiledNodeDefinition labelNode = description.Nodes.Single(node => node.Id == "archive-option-label");
            Assert.That(labelNode.Properties.Any(property => property.Key == "icon-svg" && property.Value.Value is string), Is.True,
                $"{backend} TextArea must compile the authored label artwork as SVG.");
            Assert.That(labelNode.Properties.Any(property => property.Key == "icon-png"), Is.False);
        }

        object sample = CreateSample(assembly, "Gubb.Playground.Shared.TextAreaFormSample");
        UiRoot root = (UiRoot)Get(sample, "Root");
        CheckBox includeArchived = UiNode.EnumerateAllElements(root).OfType<CheckBox>()
            .Single(checkBox => checkBox.Id == "include-archived");
        Label label = UiNode.EnumerateAllElements(root).OfType<Label>()
            .Single(candidate => candidate.Id == "archive-option-label");
        Assert.That(label.Icon, Is.TypeOf<SvgImage>(),
            $"{backend} must load the authored SVG into the actual label before input.");
        var capture = new CapturedFrameReceipt();
        var context = new UiContext(new HostedTestNativeContext(800, 560,
                backend == "Win32" ? UiNativeTargetKind.Win32 : UiNativeTargetKind.Wayland),
            new UiRendering(new HostedTestRenderFactory(capture)), new UiContextOptions(UiExitMode.Explicit));
        UiWindow? window = null;
        try
        {
            window = context.OpenWindow(UiContent.Automatic(root),
                new UiWindowOptions($"TextArea SVG label {backend}", 800, 560));
            window.PaintWithOutcome();
            Assert.That(capture.Generation, Is.EqualTo(1));
            Assert.That(label.Target, Is.SameAs(includeArchived));
            Assert.That(root.TryGetLayoutBounds(label, out LayoutBox labelLayout), Is.True);
            Assert.That(root.TryGetLayoutBounds(includeArchived, out LayoutBox checkLayout), Is.True);
            Assert.That(labelLayout.BorderBox.Width, Is.GreaterThan(16));
            Assert.That(checkLayout.BorderBox.Width, Is.GreaterThan(0));

            double x = labelLayout.BorderBox.X + 8;
            double y = labelLayout.BorderBox.Y + labelLayout.BorderBox.Height / 2;
            ControlCoordinator coordinator = window.Coordinator
                ?? throw new AssertionException($"{backend} TextArea has no hosted coordinator.");
            Assert.That(coordinator.TryGetActualElementHitPlacement(x, y, out UiElement? hit,
                out LogicalBounds hitBounds, out LogicalBounds hitClip, out _, completedLayoutOnly: true), Is.True);
            Assert.That(hit, Is.SameAs(label));
            Assert.That(hitBounds.Contains(x, y) && hitClip.Contains(x, y), Is.True);
            Assert.That(includeArchived.IsChecked, Is.False);

            window.HandleInput(input => Assert.That(input.PointerPressed(x, y), Is.True));
            window.HandleInput(input => input.PointerReleased(x, y));

            Assert.That(includeArchived.IsChecked, Is.True,
                $"{backend} clicking the SVG in the authored label must activate its associated checkbox.");
        }
        finally
        {
            if (window is { State: UiWindowState.Open }) window.RequestClose();
            window?.Dispose();
            context.Dispose();
            if (sample is IDisposable disposable) disposable.Dispose();
        }
    }

    [TestCase("Win32")]
    [TestCase("Wayland")]
    public void Html_form_drag_uses_its_detached_svg_representation_for_drop_and_cancellation(string backend)
    {
        object sample = CreateSample(SampleAssembly(backend), "Gubb.Playground.Shared.HtmlFormSample");
        UiRoot root = (UiRoot)Get(sample, "Root");
        Button dragHandle = UiNode.EnumerateAllElements(root).OfType<Button>()
            .Single(button => button.Caption == "Drag first field value");
        TextBox sourceField = UiNode.EnumerateAllElements(root).OfType<TextBox>()
            .First(textBox => textBox.Id == "field");
        Label assignedValue = UiNode.EnumerateAllElements(root).OfType<Label>()
            .Single(label => label.Text == "Assigned value: (nothing yet)");
        UiElement dragTarget = assignedValue.Parent
            ?? throw new AssertionException("The Playground drag target label has no parent.");
        var capture = new CapturedFrameReceipt();
        var context = new UiContext(new HostedTestNativeContext(800, 500,
                backend == "Win32" ? UiNativeTargetKind.Win32 : UiNativeTargetKind.Wayland),
            new UiRendering(new HostedTestRenderFactory(capture)), new UiContextOptions(UiExitMode.Explicit));
        UiWindow? window = null;
        try
        {
            window = context.OpenWindow(UiContent.Automatic(root),
                new UiWindowOptions($"HtmlForm SVG drag {backend}", 800, 500));
            UiWindow activeWindow = window;
            sample.GetType().GetMethod("AttachDragDrop", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                binder: null, types: [typeof(UiDragDrop)], modifiers: null)!.Invoke(sample, [activeWindow.DragDrop]);

            (double TargetX, double TargetY) StartDragAndCheckVisual()
            {
                Assert.That(root.TryGetLayoutBounds(dragHandle, out LayoutBox sourceLayout), Is.True);
                Assert.That(root.TryGetLayoutBounds(dragTarget, out LayoutBox targetLayout), Is.True);
                double startX = sourceLayout.BorderBox.X + sourceLayout.BorderBox.Width / 2;
                double startY = sourceLayout.BorderBox.Y + sourceLayout.BorderBox.Height / 2;
                double targetX = targetLayout.BorderBox.X + targetLayout.BorderBox.Width / 2;
                double targetY = targetLayout.BorderBox.Y + targetLayout.BorderBox.Height / 2;
                ControlCoordinator coordinator = activeWindow.Coordinator
                    ?? throw new AssertionException($"{backend} HtmlForm has no hosted coordinator.");
                Assert.That(coordinator.TryGetActualElementHitPlacement(startX, startY, out UiElement? sourceHit,
                    out _, out _, out _, completedLayoutOnly: true), Is.True);
                Assert.That(sourceHit, Is.SameAs(dragHandle));
                Assert.That(coordinator.TryGetActualElementHitPlacement(targetX, targetY, out UiElement? targetHit,
                    out LogicalBounds targetHitBounds, out LogicalBounds targetHitClip, out _, completedLayoutOnly: true), Is.True);
                Assert.That(targetHitBounds.Contains(targetX, targetY) && targetHitClip.Contains(targetX, targetY), Is.True);
                Assert.That(UiNode.EnumerateAllElements(dragTarget), Does.Contain(targetHit),
                    "The admitted drop point may hit a child label; the registered target owns the drop operation.");

                activeWindow.HandleInput(input => Assert.That(input.PointerPressed(startX, startY), Is.True));
                activeWindow.HandleInput(input => input.PointerMoved(targetX, targetY));
                var visual = activeWindow.DragDrop.CaptureVisual(new LogicalBounds(0, 0, 800, 500));
                Assert.That(visual, Is.Not.Null);
                Assert.That(visual!.Value.Bounds, Is.EqualTo(new LogicalBounds(targetX + 12, targetY + 12, 24, 24)));
                CustomControlDrawing drawing = (CustomControlDrawing)visual.Value.Drawing!;
                CustomDrawImage image = drawing.Commands.ToArray().OfType<CustomDrawImage>().Single();
                Assert.That(image.Bounds, Is.EqualTo(new LogicalBounds(0, 0, 24, 24)));
                Assert.That(image.Image.Source, Is.TypeOf<SvgImage>());
                byte[] pixels = image.Image.Resolve(24, 24).RgbaPixels.ToArray();
                Assert.That(pixels.Where((_, index) => index % 4 == 3).Any(alpha => alpha != 0), Is.True,
                    $"{backend} must capture visible SVG artwork for the detached drag preview.");
                return (targetX, targetY);
            }

            sourceField.Text = "SVG drag value";
            activeWindow.PaintWithOutcome();
            (double targetX, double targetY) = StartDragAndCheckVisual();

            activeWindow.HandleInput(input => input.PointerReleased(targetX, targetY));
            Assert.That(assignedValue.Text, Is.EqualTo("Assigned value: SVG drag value"));
            Assert.That(activeWindow.DragDrop.CaptureVisual(new LogicalBounds(0, 0, 800, 500)), Is.Null);

            sourceField.Text = "Cancelled drag value";
            activeWindow.PaintWithOutcome();
            StartDragAndCheckVisual();
            activeWindow.DragDrop.Cancel(DragCompletionReason.Cancelled);
            Assert.That(activeWindow.DragDrop.CaptureVisual(new LogicalBounds(0, 0, 800, 500)), Is.Null);
            Assert.That(assignedValue.Text, Is.EqualTo("Assigned value: SVG drag value"),
                "Cancelling a second pickup must leave the successful assignment intact.");
        }
        finally
        {
            if (window is { State: UiWindowState.Open }) window.RequestClose();
            window?.Dispose();
            context.Dispose();
            if (sample is IDisposable disposable) disposable.Dispose();
        }
    }

    // These routes exercise the actual sample objects and their automatic/manual content routes.
    // The other modes are classified below as native-driver requirements, existing focused
    // managed cases, redirected proofs, or explicit coverage gaps.
    private static readonly Route[] HostedRoutes =
    [
        new("--domain-updown-form", "DomainUpDownFormSample", false, 800, 500, "_replaceItems", "Use first items", Frame: UiFrameMode.GubbDrawn),
        new("--bar-chart-form", "BarChartFormSample", false, 800, 500, "_replaceData", "Restore data", Frame: UiFrameMode.GubbDrawn),
        new("--status-bar-form", "StatusBarFormSample", false, 800, 500, "_updateText", "Saved", Frame: UiFrameMode.GubbDrawn),
        new("--tree-view", "Gubb.Playground.Shared.TreeViewFormSample", false, 800, 500, "#tree-view-use-checked", "Used: Alpha",
            ExpectedProcessedLabelId: "tree-view-used", ExpectedProcessedLabelText: "Used: Alpha"),
        new("--list-box", "ListBoxFormSample", false, 800, 500, "#list-box-set-selection", "Selected (1): Alpha",
            ExpectedListBoxSelectionCount: 1, ExpectedListBoxSelectedItemText: "Alpha", Frame: UiFrameMode.GubbDrawn),
        new("--list-view", "ListViewFormSample", false, 800, 500, "#list-view-use-checked", "Used checked: Alpha (Fruit)",
            CheckFirstListViewRow: true, ExpectedProcessedLabelId: "list-view-used", ExpectedProcessedLabelText: "Used checked: Alpha (Fruit)", Frame: UiFrameMode.GubbDrawn),
        new("--tabs-form", "TabsFormSample", false, 800, 500, "@Next page (external focus)", "Select Desktop", ExpectedSelectedTabIndex: 2, ExpectedSelectedTabPageId: "tree-page", Frame: UiFrameMode.GubbDrawn),
        new("--rich-text-view-form", "RichTextViewFormSample", false, 800, 500, "@Replace paragraph", "Replaced paragraph with"),
        new("--rich-text-editor-form", "RichTextEditorFormSample", false, 800, 500, "@Capture snapshot", "Snapshot captured"),
        new("--scroll-form", "ScrollFormSample", false, 800, 500, "@Shorten / restore content", ExpectedStateField: "_shortened", Frame: UiFrameMode.GubbDrawn),
        new("--wrap-form", "WrappingLabelSample", false, 800, 500, "#cycle", "Text changed to sample 2", OutputFileName: "wrap-form.gubb",
            ExpectedHeightIncreaseId: "target", FollowupActionField: "#font",
            ExpectedFollowupText: "Inherited label font size is now 30 px.", ExpectedFollowupFontSize: 30),
        new("--responsive-form", "ResponsiveFormSample", true, 800, 500, "ReadButton", "printable ASCII",
            RootFromPlacements: true, ActionInputProperty: "TextBox", ActionInputText: "printable ASCII"),
        new("--supplied-themes", "SuppliedThemesFormSample", false, 800, 500, "#supplied-themes-cycle", "Gubb Dark", ActionChangesTheme: true, Frame: UiFrameMode.GubbDrawn),
        new("--time-picker-form", "TimePickerFormSample", false, 800, 300, "_assign", "Selected: 17:05:42", Frame: UiFrameMode.GubbDrawn),
        new("--block-form", "BlockFormSample", false, 800, 500, "#read", "Field value: Type here", OutputFileName: "block-form.gubb"),
        new("--progress-bar-form", "ProgressBarFormSample", true, 800, 500, "_quarter", "Value: 25"),
        new("--theme-form", "ThemeFormSample", true, 800, 500, "_themeButton", ActionChangesTheme: true, Frame: UiFrameMode.GubbDrawn),
        new("--style-form", "StyleFormSample", true, 800, 500, "_target", "Clicks: 1"),
        new("--binding-form", "OneWayBindingSample", true, 800, 500, "_change", "Ada change 1", Frame: UiFrameMode.GubbDrawn),
        new("--notify-form", "GeneratedNotificationSample", true, 800, 500, "_change", Frame: UiFrameMode.GubbDrawn),
        new("--quote-form", "QuoteCalculatorSample", false, 800, 640, "#select-b", "Current quote: Preset B", Frame: UiFrameMode.GubbDrawn),
        new("--colour-picker-form", "ColourPickerFormSample", false, 800, 500, "_assignColour", "Selected colour: R 224, G 104, B 68", Frame: UiFrameMode.GubbDrawn),
        new("--textbox", "TextBoxSample", true, 800, 500, "ReadButton", "Latin words", RootFromPlacements: true),
        new("--binary-form", "BinaryFormSample", true, 800, 500, "#read", OutputFileName: "binary-form.gubb"),
        new("--inline-form", "InlineParagraphSample", false, 800, 500, "#cycle", OutputFileName: "inline-paragraph-form.gubb"),
        new("--html-form", "Gubb.Playground.Shared.HtmlFormSample", false, 800, 500, "#change"),
        new("--textarea", "Gubb.Playground.Shared.TextAreaFormSample", false, 800, 560, "#read",
            ExpectedActionText: "Record ; read 0 UTF-16 code units:"),
        new("--css-transitions-form", "Gubb.Playground.Shared.CssTransitionsFormSample", false, 800, 500, "#save-action", "Saved"),
        new("--css-blur-form", "Gubb.Playground.Shared.CssBlurFormSample", false, 800, 500,
            "#control-blur", "Control | centre | compact"),
        new("--tabs-themes", "TabsThemesFormSample", false, 800, 500, "#tabs-theme-cycle", "Gubb Dark", ActionChangesTheme: true, Frame: UiFrameMode.GubbDrawn),
        new("--tabs-reference", "StockTabsReferenceSample", false, 800, 500,
            SelectTabIndexForCapture: 1, ExpectedSelectedTabContent: "Application appearance", Frame: UiFrameMode.GubbDrawn),
    ];

    private static readonly HashSet<string> NativeDriverRequiredModes = new(StringComparer.Ordinal)
    {
        "--font-label", "--status-bar-band-form",
        "--context-menu-form", "--combined-themes",
        "--owned-dialog", "--tool-window", "--two-windows", "--post-result",
        "--clipboard-form", "--app-vulkan", "--hosted-vulkan", "--vulkan-canvas", "--client-frame"
    };

    // These modes have managed automatic-host coverage below; their native input, filesystem
    // interaction and compositor acceptance remains in the existing driver lanes.
    private static readonly HashSet<string> ManagedAndNativeSampleModes = new(StringComparer.Ordinal)
    {
        "--retained-tab-transfer-form", "--file-browser-form"
    };

    private static readonly HashSet<string> ExistingFocusedManagedModes = new(StringComparer.Ordinal)
    {
        "--button-semantics", "--slider-form", "--property-grid-form", "--combo-box", "--data-grid-form",
        "--text-editor-themes", "--image-form"
    };

    private static readonly HashSet<string> UncoveredModes = new(StringComparer.Ordinal)
    { };

    private static readonly HashSet<string> RedirectedModes = new(StringComparer.Ordinal)
    {
        "--frame-proof", "--vulkan-child", "--geometry-form", "--check-publication", "--check-binding-lifetimes"
    };

    public static IEnumerable<TestCaseData> CatalogueCases()
    {
        yield return new TestCaseData("Win32");
        yield return new TestCaseData("Wayland");
    }

    [TestCaseSource(nameof(CatalogueCases))]
    public void Every_runnable_catalogue_mode_has_a_hosted_route_or_recorded_driver_requirement_or_gap(string backend)
    {
        IEnumerable<object> samples = CatalogueSamples(backend);
        HashSet<string> modes = samples.Where(sample => (bool)Read(sample, backend == "Win32" ? "Win32" : "Wayland"))
            .Select(sample => (string)Read(sample, "Mode"))
            .Where(mode => !RedirectedModes.Contains(mode)).ToHashSet(StringComparer.Ordinal);
        HashSet<string> mapped = HostedRoutes.Select(route => route.Mode)
            .Concat(NativeDriverRequiredModes)
            .Concat(ManagedAndNativeSampleModes).Concat(ExistingFocusedManagedModes).Concat(UncoveredModes)
            .ToHashSet(StringComparer.Ordinal);

        Assert.That(modes.Except(mapped), Is.Empty, $"{backend} has catalogue modes without an acceptance classification.");
        string[] classified = HostedRoutes.Select(route => route.Mode).Concat(NativeDriverRequiredModes)
            .Concat(ManagedAndNativeSampleModes)
            .Concat(ExistingFocusedManagedModes).Concat(UncoveredModes).ToArray();
        Assert.That(classified.Distinct(StringComparer.Ordinal).Count(), Is.EqualTo(classified.Length),
            "A catalogue mode must have one clear acceptance classification.");
        Assert.That(HostedRoutes.Select(route => route.Mode).Distinct().Count(), Is.EqualTo(HostedRoutes.Length));
    }

    [TestCase("Win32", "TimePickerFormSample", "time-picker-minute-increment")]
    [TestCase("Wayland", "TimePickerFormSample", "time-picker-minute-increment")]
    [TestCase("Win32", "ColourPickerFormSample", "colour-picker-red-channel")]
    [TestCase("Wayland", "ColourPickerFormSample", "colour-picker-red-channel")]
    public void Hosted_picker_private_parts_follow_public_owner_disable_and_replacement(
        string backend, string sampleType, string partId)
    {
        Assembly assembly = SampleAssembly(backend);
        Type sampleClass = assembly.GetType("Gubb.Playground." + sampleType, throwOnError: true)!;
        object sample = sampleClass.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            null, [typeof(bool)], null)!.Invoke([true]);
        UiRoot root = (UiRoot)Get(sample, "Root");
        TimePicker? timePicker = UiNode.EnumerateAllElements(root).OfType<TimePicker>().SingleOrDefault();
        ColourPicker? colourPicker = UiNode.EnumerateAllElements(root).OfType<ColourPicker>().SingleOrDefault();
        UiElement owner = (UiElement?)timePicker ?? colourPicker!;
        object valueBefore = timePicker is not null ? timePicker.SelectedTime : colourPicker!.SelectedColour;
        const double width = 800;
        const double height = 500;
        var capture = new CapturedFrameReceipt();
        var context = new UiContext(new HostedTestNativeContext(width, height,
                backend == "Win32" ? UiNativeTargetKind.Win32 : UiNativeTargetKind.Wayland),
            new UiRendering(new HostedTestRenderFactory(capture)), new UiContextOptions(UiExitMode.Explicit));
        UiWindow? window = null;
        ColourPicker? replacementColourPicker = null;
        var attachments = new List<IDisposable>();
        try
        {
            window = context.OpenWindow(UiContent.Automatic(root), new UiWindowOptions(
                $"{sampleType} private part acceptance {backend}", width, height, Frame: UiFrameMode.GubbDrawn));
            AttachSample(sample, window, attachments);
            window.PaintWithOutcome();
            Assert.That(capture.Generation, Is.EqualTo(1));

            TestingObservation ready = ObservePart(window, partId);
            Assert.That(ready.Status, Is.EqualTo("ok"), ready.Detail);
            Assert.That(ready.Element!.Kind, Is.EqualTo(timePicker is not null ? "Button" : "Slider"));
            TestingControlState readyState = ready.ControlState!;
            if (colourPicker is not null)
            {
                TextBox hexEditor = UiNode.EnumerateAllElements(colourPicker).OfType<TextBox>().Single();
                AssertUnclipped(hexEditor);
                Label[] threeDigitChannels = UiNode.EnumerateAllElements(colourPicker).OfType<Label>()
                    .Where(label => label.Text.Length == 3)
                    .ToArray();
                Assert.That(threeDigitChannels, Has.Length.EqualTo(2));
                foreach (Label label in threeDigitChannels) AssertUnclipped(label);
            }
            Assert.That(readyState.Enabled, Is.True);
            Assert.That(readyState.Visible, Is.True);
            Assert.That(readyState.PointerCandidateEligible, Is.True,
                "The current private part must be an actual hit-test candidate under its public owner.");
            Assert.That(readyState.Bounds, Is.Not.Null);
            TestingObservation readyHit = ObserveHit(window, partId);
            Assert.That(readyHit.Status, Is.EqualTo("ok"), readyHit.Detail);
            Assert.That(readyHit.Element!.HitX, Is.Not.Null);
            Assert.That(readyHit.Element.HitY, Is.Not.Null);

            owner.IsEnabled = false;
            window.PaintWithOutcome();
            Assert.That(capture.Generation, Is.EqualTo(2));
            TestingObservation disabled = ObservePart(window, partId);
            Assert.That(disabled.Status, Is.EqualTo("ok"), disabled.Detail);
            Assert.That(disabled.ControlState!.Enabled, Is.False);
            Assert.That(disabled.ControlState.PointerCandidateEligible, Is.False);
            TestingObservation disabledHit = ObserveHit(window, partId);
            Assert.That(disabledHit.Status, Is.EqualTo("ok"), disabledHit.Detail);
            Assert.That(disabledHit.Element!.HitX, Is.Null);
            Assert.That(disabledHit.Element.HitY, Is.Null);
            AssertPickerValue(timePicker, colourPicker, valueBefore);

            owner.IsEnabled = true;
            window.PaintWithOutcome();
            Assert.That(capture.Generation, Is.EqualTo(3));
            TestingObservation reenabled = ObservePart(window, partId);
            Assert.That(reenabled.Status, Is.EqualTo("ok"), reenabled.Detail);
            Assert.That(reenabled.ControlState!.Enabled, Is.True);
            Assert.That(reenabled.ControlState.PointerCandidateEligible, Is.True);
            TestingObservation reenabledHit = ObserveHit(window, partId);
            Assert.That(reenabledHit.Status, Is.EqualTo("ok"), reenabledHit.Detail);
            Assert.That(reenabledHit.Element!.HitX, Is.Not.Null);
            Assert.That(reenabledHit.Element.HitY, Is.Not.Null);
            AssertPickerValue(timePicker, colourPicker, valueBefore);

            Assert.That(root.RemoveChild(owner), Is.True);
            if (timePicker is not null)
            {
                window.PaintWithOutcome();
                TestingObservation missing = ObservePart(window, partId);
                Assert.That(missing.Status, Is.EqualTo("missing"), missing.Detail);
            }
            else
            {
                TestingObservation oldSlider = reenabled;
                TestingControlState oldState = oldSlider.ControlState!;
                Slider oldPart = UiNode.EnumerateAllElements(owner).OfType<Slider>().Single(slider => slider.Id == partId);
                int currentValue = oldPart.Value;
                var target = new TestingSliderActionTarget(oldState.Identity, oldState.Attachment,
                    currentValue, currentValue == oldPart.Maximum ? currentValue - 1 : currentValue + 1);

                replacementColourPicker = new ColourPicker(colourPicker!.SelectedColour) { Id = owner.Id };
                replacementColourPicker.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
                replacementColourPicker.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(240));
                replacementColourPicker.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(240));
                replacementColourPicker.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
                replacementColourPicker.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
                replacementColourPicker.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
                Slider replacementPart = replacementColourPicker.TestingRedChannel;
                replacementPart.Id = partId;
                root.AddChild(replacementColourPicker);
                window.PaintWithOutcome();
                TestingObservation replaced = window.ObserveForTesting("w",
                    new TestingRequest(partId)
                    {
                        ControlStateProtocol = TestingProtocol.ControlStateProtocolName,
                        SliderActionTarget = target
                    }, CancellationToken.None);
                Assert.That(replaced.Status, Is.EqualTo("ok"), replaced.Detail);
                Assert.That(replaced.ControlState!.Identity, Is.Not.EqualTo(oldState.Identity));
                Assert.That(replaced.ControlState.Attachment, Is.GreaterThan(0));
                Assert.That(replaced.ControlState.SliderAction!.Status, Is.EqualTo("stale"));
            }
            AssertPickerValue(timePicker, colourPicker, valueBefore);
        }
        finally
        {
            if (window is { State: UiWindowState.Open }) window.RequestClose();
            foreach (IDisposable attachment in attachments) attachment.Dispose();
            window?.Dispose();
            context.Dispose();
            if (replacementColourPicker is { Parent: not null }) root.RemoveChild(replacementColourPicker);
            replacementColourPicker?.Dispose();
            if (owner.Parent is null && !owner.IsDisposed) owner.Dispose();
            if (sample is IDisposable disposable) disposable.Dispose();
            if (!root.IsDisposed) root.Dispose();
        }

        static TestingObservation ObservePart(UiWindow window, string id) => window.ObserveForTesting("w",
            new TestingRequest(id) { ControlStateProtocol = TestingProtocol.ControlStateProtocolName },
            CancellationToken.None);

        static TestingObservation ObserveHit(UiWindow window, string id) => window.ObserveForTesting("w",
            new TestingRequest(id), CancellationToken.None);

        void AssertUnclipped(UiElement element)
        {
            Assert.That(window!.Coordinator!.TryGetDisplayPlacement(element,
                out LogicalBounds bounds, out LogicalBounds clip), Is.True, element.GetType().Name);
            var viewport = new LogicalBounds(0, 0, width, height);
            Assert.That(bounds.Intersect(clip).Intersect(viewport), Is.EqualTo(bounds),
                $"{element.GetType().Name} is clipped by its parent or the hosted viewport.");
        }

        static void AssertPickerValue(TimePicker? time, ColourPicker? colour, object expected)
        {
            object actual = time is not null ? time.SelectedTime : colour!.SelectedColour;
            Assert.That(actual, Is.EqualTo(expected), "Observing or disabling a private picker part must not change the whole picker value.");
        }
    }

    [TestCase("Win32")]
    [TestCase("Wayland")]
    public void Hosted_range_slider_admission_checks_thumb_and_other_end_without_input(string backend)
    {
        var root = new UiRoot();
        var range = new RangeSlider { Id = "range-admission" };
        range.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(320));
        range.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        range.SetSelection(20, 80);
        root.AddChild(range);

        const double width = 800;
        const double height = 500;
        var capture = new CapturedFrameReceipt();
        var context = new UiContext(new HostedTestNativeContext(width, height,
                backend == "Win32" ? UiNativeTargetKind.Win32 : UiNativeTargetKind.Wayland),
            new UiRendering(new HostedTestRenderFactory(capture)), new UiContextOptions(UiExitMode.Explicit));
        UiWindow? window = null;
        try
        {
            UiWindow hostedWindow = context.OpenWindow(UiContent.Automatic(root), new UiWindowOptions(
                $"RangeSlider admission acceptance {backend}", width, height, Frame: UiFrameMode.GubbDrawn));
            window = hostedWindow;
            hostedWindow.PaintWithOutcome();

            TestingObservation initial = hostedWindow.ObserveForTesting("w",
                new TestingRequest(range.Id) { ControlStateProtocol = TestingProtocol.ControlStateProtocolName },
                CancellationToken.None);
            Assert.That(initial.Status, Is.EqualTo("ok"), initial.Detail);
            TestingControlState state = initial.ControlState!;
            TestingControlValue value = state.Value!;
            Assert.That(value.LowerValue, Is.EqualTo(20));
            Assert.That(value.UpperValue, Is.EqualTo(80));

            ControlCoordinator coordinator = hostedWindow.Coordinator!;
            LogicalBounds content = coordinator.GetContentBounds(range);
            RangeSliderDrawing drawing = (RangeSliderDrawing)capture.ControlFor(range).Drawing!;
            LogicalBounds lowerThumb = range.GetPointerThumbBounds(content, lower: true, drawing.ThumbSize);
            double startX = lowerThumb.X + lowerThumb.Width / 2;
            double startY = lowerThumb.Y + lowerThumb.Height / 2;

            TestingSliderActionAdmission ObserveLowerThumb(int targetValue, int otherValue)
            {
                TestingObservation observation = hostedWindow.ObserveForTesting("w",
                    new TestingRequest(range.Id)
                    {
                        ControlStateProtocol = TestingProtocol.ControlStateProtocolName,
                        SliderActionTarget = new TestingSliderActionTarget(
                            state.Identity, state.Attachment, 20, targetValue)
                        {
                            LowerThumb = true,
                            OtherValue = otherValue,
                            ExpectedStartX = startX,
                            ExpectedStartY = startY
                        }
                    }, CancellationToken.None);
                Assert.That(observation.Status, Is.EqualTo("ok"), observation.Detail);
                return observation.ControlState!.SliderAction!;
            }

            TestingSliderActionAdmission noOp = ObserveLowerThumb(20, 80);
            Assert.That(noOp.Status, Is.EqualTo("no-op"));
            Assert.That(noOp.Admitted, Is.False);
            Assert.That((range.LowerValue, range.UpperValue), Is.EqualTo((20, 80)));
            Assert.That(coordinator.CurrentInputOwner, Is.EqualTo(ControlCoordinator.InputOwner.None));

            TestingSliderActionAdmission crossing = ObserveLowerThumb(81, 80);
            Assert.That(crossing.Status, Is.EqualTo("invalid"));
            Assert.That(crossing.Admitted, Is.False);
            Assert.That((range.LowerValue, range.UpperValue), Is.EqualTo((20, 80)));
            Assert.That(coordinator.CurrentInputOwner, Is.EqualTo(ControlCoordinator.InputOwner.None));

            range.UpperValue = 79;
            hostedWindow.PaintWithOutcome();
            TestingSliderActionAdmission changedOtherEnd = ObserveLowerThumb(30, 80);
            Assert.That(changedOtherEnd.Status, Is.EqualTo("stale"));
            Assert.That(changedOtherEnd.Admitted, Is.False);
            Assert.That((range.LowerValue, range.UpperValue), Is.EqualTo((20, 79)));
            Assert.That(coordinator.CurrentInputOwner, Is.EqualTo(ControlCoordinator.InputOwner.None));

            content = coordinator.GetContentBounds(range);
            drawing = (RangeSliderDrawing)capture.ControlFor(range).Drawing!;
            lowerThumb = range.GetPointerThumbBounds(content, lower: true, drawing.ThumbSize);
            startX = lowerThumb.X + lowerThumb.Width / 2;
            startY = lowerThumb.Y + lowerThumb.Height / 2;
            TestingSliderActionAdmission validStart = ObserveLowerThumb(30, 79);
            Assert.That(validStart.Status, Is.EqualTo("ok"), validStart.Detail);
            Assert.That(validStart.Admitted, Is.True);
            Assert.That(validStart.StartX, Is.EqualTo(startX));
            Assert.That(validStart.StartY, Is.EqualTo(startY));
            Assert.That(validStart.ThumbWidth, Is.EqualTo(drawing.ThumbSize));
            Assert.That((range.LowerValue, range.UpperValue), Is.EqualTo((20, 79)));
            Assert.That(coordinator.CurrentInputOwner, Is.EqualTo(ControlCoordinator.InputOwner.None));
        }
        finally
        {
            if (window is { State: UiWindowState.Open }) window.RequestClose();
            window?.Dispose();
            context.Dispose();
            if (!root.IsDisposed) root.Dispose();
        }
    }

    [Test]
    public void Colour_picker_clipboard_check_pastes_verified_copy_and_refuses_unrelated_text()
    {
        Assembly assembly = SampleAssembly("Win32");
        Type sampleClass = assembly.GetType("Gubb.Playground.ColourPickerFormSample", throwOnError: true)!;
        object sample = sampleClass.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            null, [typeof(bool)], null)!.Invoke([true]);
        UiRoot root = (UiRoot)Get(sample, "Root");

        string clipboardText = string.Empty;
        bool returnUnrelatedText = false;
        const string unrelatedText = "synthetic unrelated clipboard text";
        ClipboardWriteResult WriteClipboard(string text)
        {
            clipboardText = text;
            return new(ClipboardStatus.Success);
        }
        ClipboardReadResult ReadClipboard() => new(ClipboardStatus.Success,
            returnUnrelatedText ? unrelatedText : clipboardText);

        const double width = 800;
        const double height = 500;
        var context = new UiContext(new HostedTestNativeContext(width, height,
                UiNativeTargetKind.Win32,
                WriteClipboard, ReadClipboard),
            new UiRendering(new HostedTestRenderFactory(new CapturedFrameReceipt())),
            new UiContextOptions(UiExitMode.Explicit));
        UiWindow? window = null;
        var attachments = new List<IDisposable>();
        try
        {
            window = context.OpenWindow(UiContent.Automatic(root), new UiWindowOptions(
                "Colour picker clipboard check", width, height, Frame: UiFrameMode.GubbDrawn));
            AttachSample(sample, window, attachments);
            window.PaintWithOutcome();

            TextBox editor = UiNode.EnumerateAllElements(root).OfType<TextBox>()
                .Single(element => element.Id == "colour-picker-hex-editor");
            Label status = UiNode.EnumerateAllElements(root).OfType<Label>()
                .Single(element => element.Id == "colour-picker-proof-heading");
            ControlCoordinator coordinator = window.Coordinator
                ?? throw new AssertionException("Colour picker has no coordinator.");

            void SelectAllWithKeyboard()
            {
                bool handled = coordinator.HandleFocusedKey(EditorKey.SelectAll, repeat: false, shift: false,
                    control: true, alt: false, super: false, shortcut: true, allowTextSelectAllFallback: true);
                Assert.That(handled, Is.True);
                Assert.That((editor.SelectionStart, editor.SelectionLength), Is.EqualTo((0, editor.Text.Length)));
            }

            window.HandleInput(owner => owner.SetKeyboardFocus(true));
            Assert.That(window.TryFocus(editor), Is.True, "The colour hex editor accepts focus.");
            editor.Text = "#804020";
            SelectAllWithKeyboard();
            Assert.That(window.HandleEditorClipboardKey(coordinator, EditorKey.Copy), Is.True,
                "Ctrl+C writes the fully selected source through the clipboard service.");
            Assert.That(clipboardText, Is.EqualTo("#804020"));

            editor.Text = "#010203";
            SelectAllWithKeyboard();
            Assert.That(status.Text, Is.EqualTo("Clipboard check succeeded for colour picker."));
            Assert.That(window.HandleEditorClipboardKey(coordinator, EditorKey.Paste), Is.True,
                "Ctrl+V reads the verified clipboard into the selected destination.");
            Assert.That(editor.Text, Is.EqualTo("#804020"));

            returnUnrelatedText = true;
            editor.Text = "#804020";
            SelectAllWithKeyboard();
            Assert.That(window.HandleEditorClipboardKey(coordinator, EditorKey.Copy), Is.True);
            editor.Text = "#010203";
            SelectAllWithKeyboard();
            Assert.That(status.Text, Is.EqualTo("Clipboard check refused for colour picker."));
            Assert.That(editor.Text, Is.EqualTo("#010203"),
                "A refused clipboard read leaves the selected destination unchanged.");
            Assert.That(status.Text, Does.Not.Contain(unrelatedText));
            Assert.That(status.Text, Does.Not.Contain(clipboardText));
        }
        finally
        {
            if (window is { State: UiWindowState.Open }) window.RequestClose();
            foreach (IDisposable attachment in attachments) attachment.Dispose();
            window?.Dispose();
            context.Dispose();
            if (sample is IDisposable disposable) disposable.Dispose();
            if (!root.IsDisposed) root.Dispose();
        }
    }

    public static IEnumerable<TestCaseData> SplitPaneHostedSampleCases()
    {
        foreach (string backend in new[] { "Win32", "Wayland" })
        {
            yield return new TestCaseData(backend, "FileBrowserEmbeddingSample", false)
                .SetName($"{backend}_file_browser_split_panes_hosted_lifecycle");
            yield return new TestCaseData(backend, "RetainedTabTransferSample", false)
                .SetName($"{backend}_retained_tab_split_panes_hosted_lifecycle");
            yield return new TestCaseData(backend, "RetainedTabTransferSample", true)
                .SetName($"{backend}_retained_tab_empty_right_split_panes_hosted_lifecycle");
        }
    }

    [TestCaseSource(nameof(SplitPaneHostedSampleCases))]
    public void Split_pane_samples_publish_block_panes_and_keep_existing_managed_behaviour(
        string backend, string sampleType, bool emptyRightGroup)
    {
        Assembly assembly = SampleAssembly(backend);
        object sample = sampleType == "RetainedTabTransferSample"
            ? assembly.GetType("Gubb.Playground.RetainedTabTransferSample", throwOnError: true)!
                .GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                    null, [typeof(bool)], null)!.Invoke([emptyRightGroup])
            : CreateSample(assembly, sampleType);
        UiRoot root = (UiRoot)Get(sample, "Root");
        UiFileBrowser? browserForDisposal = sampleType == "FileBrowserEmbeddingSample"
            ? UiNode.EnumerateAllElements(root).OfType<UiFileBrowser>().Single()
            : null;
        double width = sampleType == "FileBrowserEmbeddingSample" ? 1000 : 960;
        const double height = 640;
        var capture = new CapturedFrameReceipt();
        var nativeContext = new HostedTestNativeContext(width, height,
            backend == "Win32" ? UiNativeTargetKind.Win32 : UiNativeTargetKind.Wayland);
        var context = new UiContext(nativeContext,
            new UiRendering(new HostedTestRenderFactory(capture)), new UiContextOptions(UiExitMode.Explicit));
        UiWindow? window = null;
        var attachments = new List<IDisposable>();
        try
        {
            window = context.OpenWindow(UiContent.Automatic(root),
                new UiWindowOptions($"{sampleType} split acceptance {backend}", width, height, Frame: UiFrameMode.GubbDrawn));
            if (sampleType == "FileBrowserEmbeddingSample")
                sample.GetType().GetMethod("Attach", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(sample, [window]);
            else AttachSample(sample, window, attachments);

            window.PaintWithOutcome();
            Assert.That(capture.Generation, Is.EqualTo(1), $"{backend} {sampleType} did not publish an automatic first frame.");
            SplitContainer split = UiNode.EnumerateAllElements(root).OfType<SplitContainer>().Single();
            AssertCommittedSplitPanes(root, split, backend, sampleType);

            if (sampleType == "FileBrowserEmbeddingSample")
                ExerciseFileBrowserEmbedding(sample, root, split, window, nativeContext, capture);
            else
                ExerciseRetainedTabTransfer(root, sample, split, window, emptyRightGroup, backend);

            window.PaintWithOutcome();
            Assert.That(root.TryGetLayoutBounds(split, out LayoutBox finalSplit), Is.True);
            Assert.That(finalSplit.BorderBox.Width, Is.GreaterThan(0));
            Assert.That(finalSplit.BorderBox.Height, Is.GreaterThan(0));
            window.RequestClose();
            Assert.That(window.State, Is.EqualTo(UiWindowState.Closed),
                $"{backend} {sampleType} did not complete the normal hosted close path.");
        }
        finally
        {
            if (window is { State: UiWindowState.Open }) window.RequestClose();
            foreach (IDisposable attachment in attachments) attachment.Dispose();
            window?.Dispose();
            context.Dispose();
            if (sample is IDisposable disposable) disposable.Dispose();
            if (!root.IsDisposed) root.Dispose();
        }
        Assert.That(root.IsDisposed, Is.True, $"{backend} {sampleType} host fixture did not retire its root.");
        if (browserForDisposal is not null)
            Assert.That(browserForDisposal.IsDisposed, Is.True, $"{backend} embedded browser survived root disposal.");
    }

    [Test]
    public void Split_divider_testing_uses_the_visible_translated_sliver_and_refuses_scaled_dragging()
    {
        using var root = new UiRoot();
        var split = new SplitContainer
        {
            PreferredFirstSize = 100,
            FirstPaneMinimum = 50.6,
            SecondPaneMinimum = 80,
            DividerThickness = 8
        };
        split.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(300));
        split.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(100));
        split.LocalStyle.Set(StyleProperties.Transform,
            new TransformList(TransformOperation.Translate(
                TransformLength.Pixels(-50), TransformLength.Pixels(0))));
        root.AddChild(split);

        var capture = new CapturedFrameReceipt();
        using var context = new UiContext(new HostedTestNativeContext(55, 100, UiNativeTargetKind.Win32),
            new UiRendering(new HostedTestRenderFactory(capture)), new UiContextOptions(UiExitMode.Explicit));
        UiWindow? window = null;
        try
        {
            window = context.OpenWindow(UiContent.Automatic(root),
                new UiWindowOptions("Split divider test", 55, 100, Frame: UiFrameMode.GubbDrawn));
            window.PaintWithOutcome();
            ControlCoordinator coordinator = window.Coordinator ??
                throw new AssertionException("The hosted divider fixture has no coordinator.");

            Assert.That(GubbTestHost.TryGetTestingSplitObservation(split, coordinator,
                out SplitContainer.TestingObservation observation), Is.True);
            TestingSplitContainerState splitState = GubbTestHost.CreateTestingSplitContainerState(split, observation);
            Assert.That(coordinator.TryGetDisplayPlacement(split, out LogicalBounds generalBounds,
                out _, completedLayoutOnly: true), Is.True);
            Assert.That(splitState.Bounds, Is.EqualTo(new TestingBounds(generalBounds.X, generalBounds.Y,
                generalBounds.Width, generalBounds.Height)));
            Assert.That(splitState.DividerBounds.Left, Is.EqualTo(50));
            Assert.That(splitState.DividerClipBounds.Width, Is.EqualTo(5));
            Assert.That(splitState.FirstSize, Is.EqualTo(100));

            long identity = TestingElementReader.TestingIdentity(split);
            double startX = splitState.DividerClipBounds.Left + 2;
            double startY = splitState.DividerClipBounds.Top + splitState.DividerClipBounds.Height / 2;
            TestingSplitDividerTarget target = CreateTarget(splitState, 80, startX, startY, startX - 20, startY);
            TestingSplitDividerAdmission admitted = Admit(target, observation, splitState, coordinator, window);
            Assert.That(admitted.Admitted, Is.True, admitted.Detail);
            Assert.That((admitted.StartX, admitted.EndX, admitted.TargetFirstSize), Is.EqualTo((startX, startX - 20, 80d)));

            TestingSplitDividerTarget roundedMinimum = CreateTarget(splitState, 50.6,
                startX, startY, 2.4, startY);
            TestingSplitDividerAdmission minimumAdmission = Admit(roundedMinimum, observation, splitState,
                coordinator, window);
            Assert.That(minimumAdmission.Admitted, Is.True, minimumAdmission.Detail);
            Assert.That(minimumAdmission.TargetFirstSize, Is.EqualTo(50.6));

            TestingSplitDividerTarget wrongMinimum = CreateTarget(splitState, 50.8,
                startX, startY, 2.4, startY);
            TestingSplitDividerAdmission wrongMinimumRefusal = Admit(wrongMinimum, observation, splitState,
                coordinator, window);
            Assert.That(wrongMinimumRefusal.Admitted, Is.False,
                "The rounded endpoint cannot report a pane size above its clamped minimum.");

            double hiddenStartX = splitState.DividerClipBounds.Left + splitState.DividerClipBounds.Width + 1;
            TestingSplitDividerTarget clippedStart = CreateTarget(splitState, 80,
                hiddenStartX, startY, hiddenStartX - 20, startY);
            TestingSplitDividerAdmission refused = Admit(clippedStart, observation, splitState, coordinator, window);
            Assert.That(refused.Admitted, Is.False, "A point beyond the visible divider clip cannot start a drag.");

            TestingSplitDividerTarget aboveMaximum = CreateTarget(splitState, 213, startX, startY, startX + 113, startY);
            TestingSplitDividerAdmission maxRefusal = Admit(aboveMaximum, observation, splitState, coordinator, window);
            Assert.That(maxRefusal.Admitted, Is.False);
            Assert.That(maxRefusal.Detail, Does.Contain("stage=preconditions"));

            split.LocalStyle.Set(StyleProperties.Transform, new TransformList(TransformOperation.Scale(2)));
            window.PaintWithOutcome();
            Assert.That(GubbTestHost.TryGetTestingSplitObservation(split, coordinator,
                out SplitContainer.TestingObservation scaledObservation), Is.True);
            TestingSplitContainerState scaledState = GubbTestHost.CreateTestingSplitContainerState(split, scaledObservation);
            Assert.That(scaledState.Bounds.Width, Is.EqualTo(600));
            TestingSplitDividerTarget scaledTarget = CreateTarget(scaledState, 80,
                scaledState.DividerClipBounds.Left + 4,
                scaledState.DividerClipBounds.Top + scaledState.DividerClipBounds.Height / 2,
                scaledState.DividerClipBounds.Left - 16,
                scaledState.DividerClipBounds.Top + scaledState.DividerClipBounds.Height / 2);
            TestingSplitDividerAdmission scaledRefusal = Admit(scaledTarget, scaledObservation, scaledState,
                coordinator, window);
            Assert.That(scaledRefusal.Admitted, Is.False);
            Assert.That(scaledRefusal.Status, Is.EqualTo("unsupported"));

            TestingSplitDividerTarget CreateTarget(TestingSplitContainerState state, double targetSize,
                double fromX, double fromY, double toX, double toY) =>
                new(identity, split.AttachmentVersion, "left-right", state.FirstSize, targetSize)
                {
                    DividerIdentity = state.DividerIdentity,
                    DividerAttachment = state.DividerAttachment,
                    FirstPaneIdentity = state.FirstPaneIdentity,
                    FirstPaneAttachment = state.FirstPaneAttachment,
                    SecondPaneIdentity = state.SecondPaneIdentity,
                    SecondPaneAttachment = state.SecondPaneAttachment,
                    ExpectedStartX = fromX,
                    ExpectedStartY = fromY,
                    ExpectedEndX = toX,
                    ExpectedEndY = toY
                };

            TestingSplitDividerAdmission Admit(TestingSplitDividerTarget request,
                SplitContainer.TestingObservation currentObservation, TestingSplitContainerState state,
                ControlCoordinator currentCoordinator, UiWindow currentWindow) =>
                GubbTestHost.GetTestingSplitDividerAction(currentWindow, request, split, identity,
                    split.AttachmentVersion, enabled: true, visible: true, inputBlocked: false,
                    currentCoordinator, new UiNativeInputFacts(true, true, true, false, false),
                    surfaceVisible: true, currentObservation, state);
        }
        finally
        {
            if (window is { State: UiWindowState.Open }) window.RequestClose();
            window?.Dispose();
        }
    }

    [Test]
    public void Hosted_combo_suggestions_continue_typing_and_commit_original_item_indices()
    {
        using var root = new UiRoot();
        var combo = new ComboBox(["Alpha", "beta", "ALpine", "Alpha", "Gamma"])
        {
            SuggestionsEnabled = true
        };
        combo.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(240));
        combo.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(36));
        root.AddChild(combo);
        var capture = new CapturedFrameReceipt();
        var nativeContext = new HostedTestNativeContext(500, 240, UiNativeTargetKind.Win32);
        var context = new UiContext(nativeContext,
            new UiRendering(new HostedTestRenderFactory(capture)), new UiContextOptions(UiExitMode.Explicit));
        UiWindow? window = null;
        try
        {
            window = context.OpenWindow(UiContent.Automatic(root),
                new UiWindowOptions("ComboBox suggestions", 500, 240, Frame: UiFrameMode.GubbDrawn));
            window.PaintWithOutcome();
            window.HandleInput(coordinator =>
            {
                coordinator.SetKeyboardFocus(true);
                Assert.That(coordinator.SetKeyboardTarget(combo.Editor), Is.True);
            });

            window.HandleInput(coordinator => coordinator.InputText("Al"));
            Assert.That(window.IsAccessibilityDropDownExpanded(combo), Is.True);
            Assert.That(VisibleChoices(window, combo, [0, 2, 3]), Is.EqualTo(new[] { "Alpha", "ALpine", "Alpha" }));
            Assert.That(window.TryGetAccessibilityDropDownChoice(combo, 1, out _, out _, out _, out _, out _, out _),
                Is.False, "A filtered-out source index must not be mistaken for a visible ordinal.");

            Assert.That(window.RoutePopupText("p", repeat: false, UiKeyModifiers.None), Is.False,
                "A printable key in suggestion mode must continue to the focused editor.");
            window.HandleInput(coordinator => coordinator.InputText("p"));
            Assert.That(combo.Editor.Text, Is.EqualTo("Alp"));
            Assert.That(window.IsAccessibilityDropDownExpanded(combo), Is.True,
                "Typing into the editor must replace the suggestion snapshot without closing the popup.");
            Assert.That(VisibleChoices(window, combo, [0, 2, 3]), Is.EqualTo(new[] { "Alpha", "ALpine", "Alpha" }));

            Assert.That(window.RoutePopupKey(PopupKey.Down, repeat: false, UiKeyModifiers.None), Is.True);
            Assert.That(window.RoutePopupKey(PopupKey.Down, repeat: false, UiKeyModifiers.None), Is.True);
            Assert.That(window.RoutePopupKey(PopupKey.Enter, repeat: false, UiKeyModifiers.None), Is.True);
            Assert.That(combo.SelectedIndex, Is.EqualTo(3), "The duplicate caption must commit its original item index.");
            Assert.That(combo.Text, Is.EqualTo("Alpha"));

            window.HandleInput(_ => combo.Text = "missing");
            Assert.That(combo.Text, Is.EqualTo("missing"));
            Assert.That(combo.SelectedIndex, Is.EqualTo(-1));
            Assert.That(window.IsAccessibilityDropDownExpanded(combo), Is.False,
                "A no-match query keeps free text and opens no empty suggestion popup.");

            window.HandleInput(_ => combo.Text = string.Empty);
            Assert.That(window.IsAccessibilityDropDownExpanded(combo), Is.True);
            Assert.That(VisibleChoices(window, combo, [0, 1, 2, 3, 4]), Is.EqualTo(new[] { "Alpha", "beta", "ALpine", "Alpha", "Gamma" }));
            Assert.That(window.RoutePopupKey(PopupKey.Escape, repeat: false, UiKeyModifiers.None), Is.True);
            Assert.That(combo.Text, Is.Empty);
            Assert.That(combo.SelectedIndex, Is.EqualTo(-1));

            Assert.That(window.RoutePopupKey(PopupKey.Down, repeat: false, UiKeyModifiers.Alt), Is.True,
                "Alt+Down from the closed editor must explicitly open the full list.");
            Assert.That(window.IsAccessibilityDropDownExpanded(combo), Is.True);
            Assert.That(VisibleChoices(window, combo, [0, 1, 2, 3, 4]), Is.EqualTo(new[] { "Alpha", "beta", "ALpine", "Alpha", "Gamma" }));
            Assert.That(window.RoutePopupKey(PopupKey.Escape, repeat: false, UiKeyModifiers.None), Is.True);

            combo.SuggestionsEnabled = false;
            window.HandleInput(coordinator => coordinator.InputText("b"));
            Assert.That(combo.Text, Is.EqualTo("b"));
            Assert.That(window.IsAccessibilityDropDownExpanded(combo), Is.False,
                "Typing remains ordinary free text when suggestions are left opt-out.");

            combo.SuggestionsEnabled = true;
            combo.Text = string.Empty;
            combo.ValueChanged += (_, change) =>
            {
                if (change.NewText == "Al")
                    Assert.That(combo.ReplaceItems(["Alice", "Alison"], -1), Is.True);
            };
            window.HandleInput(coordinator => coordinator.InputText("Al"));
            Assert.That(window.IsAccessibilityDropDownExpanded(combo), Is.True,
                "Items supplied by ValueChanged must be used for this edit's suggestion request.");
            Assert.That(VisibleChoices(window, combo, [0, 1]), Is.EqualTo(new[] { "Alice", "Alison" }));
            Assert.That((combo.Text, combo.SelectedIndex), Is.EqualTo(("Al", -1)));
        }
        finally
        {
            if (window is { State: UiWindowState.Open }) window.RequestClose();
            window?.Dispose();
            context.Dispose();
        }

        static string[] VisibleChoices(UiWindow window, ComboBox combo, int[] originalIndices)
        {
            var captions = new string[originalIndices.Length];
            for (int index = 0; index < originalIndices.Length; index++)
            {
                Assert.That(window.TryGetAccessibilityDropDownChoice(combo, originalIndices[index], out captions[index],
                    out _, out _, out _, out _, out _), Is.True, $"Suggestion choice {index} was not current.");
            }
            return captions;
        }
    }

    [Test]
    public void Win32_combo_box_sample_clears_dependent_choices_for_unmatched_text()
    {
        object sample = CreateSample(SampleAssembly("Win32"), "ComboBoxFormSample");
        UiRoot root = (UiRoot)Get(sample, "Root");
        try
        {
            ComboBox primary = UiNode.EnumerateAllElements(root).OfType<ComboBox>().Single(control => control.Id == "combo-box-primary");
            ComboBox dependent = UiNode.EnumerateAllElements(root).OfType<ComboBox>().Single(control => control.Id == "combo-box-dependent");
            DropDownList route = UiNode.EnumerateAllElements(root).OfType<DropDownList>().Single(control => control.Id == "combo-box-dependent-route");
            Label output = UiNode.EnumerateAllElements(root).OfType<Label>().Single(control => control.Id == "combo-box-selection");

            primary.SelectedIndex = 3;
            Assert.That(primary.SelectedIndex, Is.EqualTo(3));
            Assert.That(output.Text, Is.EqualTo("Text: \"Beta\"; SelectedIndex: 3"));
            Assert.That(dependent.Text, Is.EqualTo("South depot"));
            Assert.That(dependent.SelectedIndex, Is.EqualTo(0));
            Assert.That(route.SelectedIndex, Is.EqualTo(0));
            Assert.That(route.SelectedValue, Is.EqualTo("South-A"));

            primary.Text = "bex";
            Assert.That(primary.SelectedIndex, Is.EqualTo(-1));
            Assert.That(output.Text, Is.EqualTo("Text: \"bex\"; SelectedIndex: -1"));
            Assert.That(dependent.Text, Is.Empty);
            Assert.That(dependent.SelectedIndex, Is.EqualTo(-1));
            Assert.That(route.SelectedIndex, Is.EqualTo(0));
            Assert.That(route.SelectedValue, Is.Empty);

            primary.SelectedIndex = 5;
            Assert.That(primary.SelectedIndex, Is.EqualTo(5));
            Assert.That(output.Text, Is.EqualTo("Text: \"Cedar\"; SelectedIndex: 5"));
            Assert.That(dependent.Text, Is.EqualTo("South depot"));
            Assert.That(dependent.SelectedIndex, Is.EqualTo(0));
            Assert.That(route.SelectedIndex, Is.EqualTo(0));
            Assert.That(route.SelectedValue, Is.EqualTo("South-A"));
        }
        finally
        {
            root.Dispose();
            (sample as IDisposable)?.Dispose();
        }
    }

    [Test]
    public void Win32_text_box_sample_reports_selection_after_select_replace_and_undo()
    {
        object sample = CreateSample(SampleAssembly("Win32"), "TextBoxSample");
        IReadOnlyList<ControlPlacement> placements = (IReadOnlyList<ControlPlacement>)Get(sample, "Placements");
        UiRoot root = RootForPlacements(placements);
        try
        {
            TextBox editor = (TextBox)Get(sample, "TextBox");
            Label selection = placements.Select(placement => placement.Control).OfType<Label>()
                .Single(label => label.Text.StartsWith("Selection: ", StringComparison.Ordinal));
            const string originalText = "Latin words, punctuation, and spaces";
            editor.Select(2, 3);
            Assert.That(selection.Text, Is.EqualTo("Selection: 2 + 3"));
            ((Button)Get(sample, "SelectButton")).DispatchClick();
            Assert.That(selection.Text, Is.EqualTo("Selection: 0 + 5"));

            ((Button)Get(sample, "ReplaceButton")).DispatchClick();
            Assert.That(editor.Text, Is.EqualTo("Gubb words, punctuation, and spaces"));
            Assert.That(selection.Text, Is.EqualTo("Selection: 4 + 0"));

            Assert.That(editor.HandleKey(EditorKey.Undo, shift: false, control: true), Is.True);
            Assert.That(editor.Text, Is.EqualTo(originalText));
            Assert.That(selection.Text, Is.EqualTo("Selection: 0 + 5"));
        }
        finally
        {
            root.Dispose();
            (sample as IDisposable)?.Dispose();
        }
    }

    [Test]
    public void Hosted_combo_accessibility_selection_maps_filtered_source_index_and_rejects_stale_row()
    {
        using var root = new UiRoot();
        var combo = new ComboBox(["Alpha", "beta", "ALpine", "Alpha"])
        {
            SuggestionsEnabled = true
        };
        combo.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(240));
        combo.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(36));
        root.AddChild(combo);
        var capture = new CapturedFrameReceipt();
        var nativeContext = new HostedTestNativeContext(500, 240, UiNativeTargetKind.Win32);
        var context = new UiContext(nativeContext,
            new UiRendering(new HostedTestRenderFactory(capture)), new UiContextOptions(UiExitMode.Explicit));
        UiWindow? window = null;
        try
        {
            window = context.OpenWindow(UiContent.Automatic(root),
                new UiWindowOptions("ComboBox filtered accessibility selection", 500, 240, Frame: UiFrameMode.GubbDrawn));
            window.PaintWithOutcome();
            window.HandleInput(coordinator =>
            {
                coordinator.SetKeyboardFocus(true);
                Assert.That(coordinator.SetKeyboardTarget(combo.Editor), Is.True);
            });
            window.HandleInput(coordinator => coordinator.InputText("Al"));

            Assert.That(combo.Editor.Text, Is.EqualTo("Al"));
            Assert.That(window.IsAccessibilityDropDownExpanded(combo), Is.True);
            Assert.That(window.TryGetAccessibilityDropDownChoice(combo, 2, out string caption,
                out _, out LogicalBounds visible, out long rowAttachment, out long popupGeneration,
                out long sessionVersion), Is.True);
            Assert.That(caption, Is.EqualTo("ALpine"));
            Assert.That(visible.Width, Is.GreaterThan(0));
            Assert.That(visible.Height, Is.GreaterThan(0));

            Assert.That(window.TrySelectAccessibilityDropDownChoice(combo, 2, rowAttachment,
                popupGeneration, sessionVersion), Is.True,
                "The current source index must select its filtered visible row, not the same-numbered visible ordinal.");
            Assert.That(combo.SelectedIndex, Is.EqualTo(2));
            Assert.That(combo.Text, Is.EqualTo("ALpine"));
            Assert.That(window.IsAccessibilityDropDownExpanded(combo), Is.False);

            Assert.That(window.TrySelectAccessibilityDropDownChoice(combo, 2, rowAttachment,
                popupGeneration, sessionVersion), Is.False,
                "A row identity from the retired popup cannot be selected again.");
            Assert.That(combo.SelectedIndex, Is.EqualTo(2));
            Assert.That(combo.Text, Is.EqualTo("ALpine"));
        }
        finally
        {
            if (window is { State: UiWindowState.Open }) window.RequestClose();
            window?.Dispose();
            context.Dispose();
        }
    }

    [Test]
    public void Hosted_combo_suggestions_keep_undo_and_redo_with_the_focused_editor()
    {
        using var root = new UiRoot();
        var combo = new ComboBox(["Alpha", "Alpine", "Atlas", "Beta"])
        {
            SuggestionsEnabled = true
        };
        combo.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(240));
        combo.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(36));
        root.AddChild(combo);
        var capture = new CapturedFrameReceipt();
        var nativeContext = new HostedTestNativeContext(500, 240, UiNativeTargetKind.Win32);
        var context = new UiContext(nativeContext,
            new UiRendering(new HostedTestRenderFactory(capture)), new UiContextOptions(UiExitMode.Explicit));
        UiWindow? window = null;
        int undoRequested = 0;
        int redoRequested = 0;
        try
        {
            window = context.OpenWindow(UiContent.Automatic(root),
                new UiWindowOptions("ComboBox suggestions undo", 500, 240, Frame: UiFrameMode.GubbDrawn));
            window.PaintWithOutcome();
            bool focusedEditor = false;
            window.HandleInput(coordinator =>
            {
                coordinator.SetKeyboardFocus(true);
                focusedEditor = coordinator.SetKeyboardTarget(combo.Editor);
            });

            Assert.That(focusedEditor, Is.True);
            window.HandleInput(coordinator => coordinator.InputText("Al"));
            Assert.That(combo.Text, Is.EqualTo("Al"));
            Assert.That(window.IsAccessibilityDropDownExpanded(combo), Is.True);
            Assert.That(window.TryGetAccessibilityDropDownChoice(combo, 1, out string caption,
                out _, out _, out _, out _, out _), Is.True);
            Assert.That(caption, Is.EqualTo("Alpine"));

            window.UndoRequested += (_, _) => undoRequested++;
            window.RedoRequested += (_, _) => redoRequested++;
            Assert.That(window.DispatchUndoRedo(redo: false), Is.False,
                "The open suggestions list must leave Undo to the focused editor.");
            Assert.That(undoRequested, Is.Zero);
            Assert.That(redoRequested, Is.Zero);

            bool undoHandled = false;
            window.HandleInput(coordinator => undoHandled = coordinator.HandleFocusedKey(
                EditorKey.Undo, repeat: false, shift: false, control: true, alt: false, super: false, shortcut: true));
            Assert.That(undoHandled, Is.True);
            Assert.That(combo.Text, Is.Empty);
            Assert.That(window.IsAccessibilityDropDownExpanded(combo), Is.True,
                "Undo to the empty prefix must keep the ordinary full suggestion list open.");
            Assert.That(window.TryGetAccessibilityDropDownChoice(combo, 2, out caption,
                out _, out _, out _, out _, out _), Is.True);
            Assert.That(caption, Is.EqualTo("Atlas"));
            Assert.That(window.Coordinator?.FocusedControl, Is.SameAs(combo.Editor));

            Assert.That(window.DispatchUndoRedo(redo: true), Is.False,
                "The open suggestions list must leave Redo to the focused editor.");
            Assert.That(undoRequested, Is.Zero);
            Assert.That(redoRequested, Is.Zero);
            bool redoHandled = false;
            window.HandleInput(coordinator => redoHandled = coordinator.HandleFocusedKey(
                EditorKey.Redo, repeat: false, shift: false, control: true, alt: false, super: false, shortcut: true));
            Assert.That(redoHandled, Is.True);
            Assert.That(combo.Text, Is.EqualTo("Al"));
            Assert.That(window.IsAccessibilityDropDownExpanded(combo), Is.True);
            Assert.That(window.Coordinator?.FocusedControl, Is.SameAs(combo.Editor));
            Assert.That(undoRequested, Is.Zero);
            Assert.That(redoRequested, Is.Zero);

            Assert.That(window.RoutePopupKey(PopupKey.Escape, repeat: false, UiKeyModifiers.None), Is.True);
            Assert.That(window.IsAccessibilityDropDownExpanded(combo), Is.False);
            Assert.That(window.DispatchUndoRedo(redo: false), Is.True);
            Assert.That(undoRequested, Is.EqualTo(1));
            Assert.That(window.DispatchUndoRedo(redo: true), Is.True);
            Assert.That(redoRequested, Is.EqualTo(1));
            Assert.That(combo.Text, Is.EqualTo("Al"), "Window-level handlers must not edit the ComboBox text.");
        }
        finally
        {
            if (window is { State: UiWindowState.Open }) window.RequestClose();
            window?.Dispose();
            context.Dispose();
        }
    }

    private static void AssertCommittedSplitPanes(UiRoot root, SplitContainer split, string backend, string sampleType)
    {
        Assert.That(root.TryGetLayoutBounds(split, out LayoutBox splitBox), Is.True,
            $"{backend} {sampleType} did not commit the SplitContainer bounds.");
        Assert.That(splitBox.BorderBox.Width, Is.GreaterThan(0));
        Assert.That(splitBox.BorderBox.Height, Is.GreaterThan(0));
        Assert.That(root.TryGetLayoutBounds(split.FirstPane, out LayoutBox firstBox), Is.True,
            $"{backend} {sampleType} first pane has no committed bounds.");
        Assert.That(root.TryGetLayoutBounds(split.SecondPane, out LayoutBox secondBox), Is.True,
            $"{backend} {sampleType} second pane has no committed bounds.");
        foreach ((UiElement pane, LayoutBox box, string side) in new[]
                 { (split.FirstPane, firstBox, "first"), (split.SecondPane, secondBox, "second") })
        {
            Assert.That(pane.TryGetEffectiveStyle(LayoutProperties.Display, out EffectiveStyle<LayoutDisplay> display), Is.True,
                $"{backend} {sampleType} {side} pane has no resolved display.");
            Assert.That(display.Value, Is.EqualTo(LayoutDisplay.Block),
                $"{backend} {sampleType} {side} pane did not resolve the compiled block-pane rule.");
            Assert.That(double.IsFinite(box.BorderBox.X) && double.IsFinite(box.BorderBox.Y) &&
                        double.IsFinite(box.BorderBox.Width) && double.IsFinite(box.BorderBox.Height), Is.True);
            Assert.That(box.BorderBox.Width, Is.GreaterThan(0), $"{backend} {sampleType} {side} pane collapsed horizontally.");
            Assert.That(box.BorderBox.Height, Is.GreaterThan(0), $"{backend} {sampleType} {side} pane collapsed vertically.");
            Assert.That(box.BorderBox.X, Is.GreaterThanOrEqualTo(splitBox.BorderBox.X));
            Assert.That(box.BorderBox.Y, Is.GreaterThanOrEqualTo(splitBox.BorderBox.Y));
            Assert.That(box.BorderBox.X + box.BorderBox.Width,
                Is.LessThanOrEqualTo(splitBox.BorderBox.X + splitBox.BorderBox.Width + 0.01));
            Assert.That(box.BorderBox.Y + box.BorderBox.Height,
                Is.LessThanOrEqualTo(splitBox.BorderBox.Y + splitBox.BorderBox.Height + 0.01));
        }
        Assert.That(firstBox.BorderBox.X, Is.LessThan(secondBox.BorderBox.X),
            $"{backend} {sampleType} horizontal split panes overlap or reversed their order.");
    }

    private static void ExerciseFileBrowserEmbedding(object sample, UiRoot root, SplitContainer split, UiWindow window,
        HostedTestNativeContext nativeContext, CapturedFrameReceipt capture)
    {
        UiFileBrowser browser = UiNode.EnumerateAllElements(split.FirstPane).OfType<UiFileBrowser>().Single();
        Assert.That(root.TryGetLayoutBounds(browser, out LayoutBox browserBox), Is.True,
            "The embedded browser's percentage-sized layout did not commit.");
        Assert.That(browserBox.BorderBox.Width, Is.GreaterThan(0));
        Assert.That(browserBox.BorderBox.Height, Is.GreaterThan(0));
        Assert.That(root.TryGetLayoutBounds(split.FirstPane, out LayoutBox firstPane), Is.True);
        AssertBoundsContained(browserBox.BorderBox, firstPane.BorderBox, "embedded browser");
        UiElement rightPanel = split.SecondPane.Children.OfType<UiElement>().Single();
        Assert.That(root.TryGetLayoutBounds(rightPanel, out LayoutBox rightChild), Is.True);
        Assert.That(rightChild.BorderBox.Width, Is.GreaterThan(0));
        Assert.That(rightChild.BorderBox.Height, Is.GreaterThan(0));
        Assert.That(root.TryGetLayoutBounds(split.SecondPane, out LayoutBox rightPane), Is.True);
        AssertBoundsContained(rightChild.BorderBox, rightPane.BorderBox, "file browser application pane");

        Button sibling = UiNode.EnumerateAllElements(split.SecondPane).OfType<Button>()
            .Single(button => button.Caption.StartsWith("Sibling button (", StringComparison.Ordinal));
        sibling.DispatchClick();
        Assert.That(sibling.Caption, Is.EqualTo("Sibling button (1)"), "The application sibling button must remain active beside the mounted browser.");

        TextBox siblingText = UiNode.EnumerateAllElements(split.SecondPane).OfType<TextBox>().Single();
        int submitted = 0;
        TextBoxSubmittedEventArgs? lastSubmission = null;
        EventHandler<TextBoxSubmittedEventArgs> handler = (_, args) => { submitted++; lastSubmission = args; };
        siblingText.Submitted += handler;
        try
        {
            siblingText.Text = "managed text input";
            Assert.That(siblingText.RaiseSubmitted(shift: false), Is.True);
            Assert.That(submitted, Is.EqualTo(1));
            Assert.That(lastSubmission!.Shift, Is.False);
            Assert.That(siblingText.Text, Is.EqualTo("managed text input"));
            Label siblingResult = (Label)sample.GetType().GetField("_siblingResult", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(sample)!;
            Assert.That(siblingResult.Text, Is.EqualTo("Sibling Enter submissions: 1"),
                "The sample's sibling text-submission handler must remain connected.");
        }
        finally { siblingText.Submitted -= handler; }

        Button mountButton = UiNode.EnumerateAllElements(split.SecondPane).OfType<Button>()
            .Single(button => button.Caption == "Detach browser");
        mountButton.DispatchClick();
        Assert.That(browser.Parent, Is.Null, "The sample's detach action must remove the browser from its first pane.");
        Assert.That(mountButton.Caption, Is.EqualTo("Remount browser"));
        mountButton.DispatchClick();
        Assert.That(browser.Parent, Is.SameAs(split.FirstPane), "The sample's remount action must restore the browser to its pane.");
        Assert.That(mountButton.Caption, Is.EqualTo("Detach browser"));
        Assert.That(window.State, Is.EqualTo(UiWindowState.Open));

        VerifyFileBrowserIcons(browser, window, nativeContext, capture);
    }

    private static void VerifyFileBrowserIcons(UiFileBrowser browser, UiWindow window,
        HostedTestNativeContext nativeContext, CapturedFrameReceipt capture)
    {
        var list = UiNode.EnumerateAllElements(browser).OfType<ListBox>().Single();
        bool HasFixtureRows() => browser.CurrentRows.Any(row => row.Entry.Name == "nested folder") &&
            browser.CurrentRows.Any(row => row.Entry.Name == "sample 01.txt") &&
            browser.CurrentRows.Any(row => row.Entry.Name == "sample 02.md");
        Assert.That(SpinWait.SpinUntil(() =>
        {
            nativeContext.DrainPostedCallbacks();
            return HasFixtureRows();
        }, TimeSpan.FromSeconds(5)), Is.True, "The mounted disposable directory did not publish its initial rows.");

        var folderBefore = BrowserIcon(0x11, 0x22, 0x33);
        var textBefore = BrowserIcon(0x44, 0x55, 0x66);
        var markdownBefore = BrowserIcon(0x77, 0x88, 0x99);
        ApplyAndAssertFileBrowserIcons(browser, list, folderBefore, textBefore, markdownBefore);
        var oldText = browser.CurrentRows.Single(row => row.Entry.Name == "sample 01.txt");
        Assert.That(list.TryGetAccessibilityRow(oldText.Row, out Button oldTextButton), Is.True);
        window.PaintWithOutcome();
        ButtonDrawing oldCapturedDrawing = (ButtonDrawing)(capture.ControlFor(oldTextButton).Drawing ??
            throw new InvalidOperationException("The retained browser row has no captured drawing."));
        Assert.That(oldCapturedDrawing.LeadingArtwork?.Image, Is.SameAs(textBefore));

        bool refreshed = false;
        Action onRowsChanged = () => refreshed = true;
        browser.RowsChanged += onRowsChanged;
        try
        {
            browser.Refresh();
            Assert.That(SpinWait.SpinUntil(() =>
            {
                nativeContext.DrainPostedCallbacks();
                return refreshed;
            }, TimeSpan.FromSeconds(5)), Is.True, "The mounted browser did not publish its refreshed rows.");
        }
        finally { browser.RowsChanged -= onRowsChanged; }

        var currentText = browser.CurrentRows.Single(row => row.Entry.Name == "sample 01.txt");
        Assert.That(currentText.Row, Is.Not.SameAs(oldText.Row), "A completed refresh publishes a new row snapshot.");
        var folderAfter = BrowserIcon(0xaa, 0xbb, 0xcc);
        var textAfter = BrowserIcon(0xdd, 0xee, 0xff);
        var markdownAfter = BrowserIcon(0x21, 0x43, 0x65);
        browser.ApplyFolderIcon(folderAfter);
        browser.ApplyFileIcon(".TXT", textAfter);
        var currentFolder = browser.CurrentRows.Single(row => row.Entry.Name == "nested folder");
        Assert.That(list.TryGetAccessibilityRow(currentFolder.Row, out Button currentFolderButton), Is.True);
        Assert.That(((ListBox.DecoratedRowButton)currentFolderButton).RowImage, Is.SameAs(folderAfter));
        Assert.That(list.TryGetAccessibilityRow(currentText.Row, out Button currentTextButton), Is.True);
        Assert.That(((ListBox.DecoratedRowButton)currentTextButton).RowImage, Is.SameAs(textAfter));
        Assert.That(oldCapturedDrawing.LeadingArtwork?.Image, Is.SameAs(textBefore),
            "Direct icon application changes current rows without mutating an already captured drawing.");

        ApplyAndAssertFileBrowserIcons(browser, list, folderAfter, textAfter, markdownAfter);
        Assert.That(list.TryGetAccessibilityRow(currentText.Row, out currentTextButton), Is.True);
        window.PaintWithOutcome();
        ButtonDrawing currentCapturedDrawing = (ButtonDrawing)(capture.ControlFor(currentTextButton).Drawing ??
            throw new InvalidOperationException("The refreshed browser row has no captured drawing."));
        Assert.That(currentCapturedDrawing.LeadingArtwork?.Image, Is.SameAs(textAfter));
        Assert.That(oldCapturedDrawing.LeadingArtwork?.Image, Is.SameAs(textBefore),
            "A retained captured drawing keeps its original immutable file icon after refresh.");

        string fixturePath = browser.CurrentDirectory
            ?? throw new InvalidOperationException("The embedded browser has no current fixture directory.");
        File.Move(Path.Combine(fixturePath, "sample 12.type01"), Path.Combine(fixturePath, "sample 12.tar.gz"));
        browser.Refresh();
        VerifyFileBrowserCriteria(browser, list, nativeContext);
    }

    private static void VerifyFileBrowserCriteria(UiFileBrowser browser, ListBox list,
        HostedTestNativeContext nativeContext)
    {
        Assert.That(SpinWait.SpinUntil(() =>
        {
            nativeContext.DrainPostedCallbacks();
            return browser.CurrentRows.Any(row => row.Entry.Name == "sample 12.tar.gz");
        }, TimeSpan.FromSeconds(5)), Is.True, "The renamed compound-suffix fixture file was not published.");
        string[] initialNames = CurrentNames();
        Assert.That(initialNames, Does.Contain("nested folder"));
        Assert.That(initialNames, Does.Contain("sample 01.txt"));
        Assert.That(initialNames, Does.Contain("sample 02.md"));
        Assert.That(initialNames, Does.Not.Contain("sample 12.type01"));

        var callerExtensions = new List<string> { ".TXT" };
        browser.SetFilterExtensions(callerExtensions);
        callerExtensions[0] = ".md";
        Assert.That(() => browser.SetFilterExtensions(["TXT"]), Throws.ArgumentException);
        string[] textNames = ["nested folder", "sample 01.txt", "sample 04.txt", "sample 07.txt", "sample 10.txt"];
        WaitForNames(textNames, "The copied .TXT filter must retain matching files and directories only.");
        Assert.That(CurrentNames(), Is.EqualTo(Sorted(textNames)));

        browser.SetNameQuery("SAMPLE");
        string[] queriedTextNames = ["sample 01.txt", "sample 04.txt", "sample 07.txt", "sample 10.txt"];
        WaitForNames(queriedTextNames, "The literal case-insensitive name query must filter matching files and directories.");
        Assert.That(CurrentNames(), Is.EqualTo(Sorted(queriedTextNames)));

        browser.SetNameQuery(string.Empty);
        WaitForNames(textNames, "Clearing the name query must restore the suffix-filtered listing.");
        ListItem selectedText = browser.CurrentRows.Single(row => row.Entry.Name == "sample 01.txt").Row;
        list.SelectedItem = selectedText;
        Assert.That(browser.SelectedEntry?.Name, Is.EqualTo("sample 01.txt"));

        browser.SetFilterExtensions(Array.Empty<string>());
        browser.SetNameQuery("02.md");
        WaitForNames(["sample 02.md"], "The query applies to files after clearing the suffix filter.");
        Assert.That(browser.SelectedEntry, Is.Null,
            "Filtering out the selected file must clear the public single selection.");
        Assert.That(list.SelectedItem, Is.Null);

        browser.SetNameQuery(string.Empty);
        WaitForNames(initialNames, "Clearing both criteria must restore the original listing.");
        Assert.That(CurrentNames(), Is.EqualTo(initialNames));
        Assert.That(browser.SelectedEntry, Is.Null,
            "A cleared filter must not select a file that was selected before it was filtered out.");
        Assert.That(list.SelectedItem, Is.Null);

        var compoundExtensions = new List<string> { ".TAR.GZ" };
        browser.SetFilterExtensions(compoundExtensions);
        compoundExtensions[0] = ".md";
        string[] compoundNames = ["nested folder", "sample 12.tar.gz"];
        WaitForNames(compoundNames, "A copied case-insensitive compound suffix must retain its file and directories.");
        Assert.That(CurrentNames(), Is.EqualTo(Sorted(compoundNames)));

        browser.SetFilterExtensions(Array.Empty<string>());
        WaitForNames(initialNames, "Clearing the compound suffix filter must restore the exact original listing.");
        Assert.That(CurrentNames(), Is.EqualTo(initialNames));
        Assert.That(browser.SelectedEntry, Is.Null,
            "Clearing the compound suffix filter must not resurrect a previous selection.");
        Assert.That(list.SelectedItem, Is.Null);

        string[] CurrentNames() => Sorted(browser.CurrentRows.Select(row => row.Entry.Name));

        void WaitForNames(IEnumerable<string> expected, string message)
        {
            string[] sortedExpected = Sorted(expected);
            Assert.That(SpinWait.SpinUntil(() =>
            {
                nativeContext.DrainPostedCallbacks();
                return CurrentNames().SequenceEqual(sortedExpected, StringComparer.Ordinal);
            }, TimeSpan.FromSeconds(5)), Is.True, message);
        }

        static string[] Sorted(IEnumerable<string> names) => names.OrderBy(name => name, StringComparer.Ordinal).ToArray();
    }

    private static void ApplyAndAssertFileBrowserIcons(UiFileBrowser browser, ListBox list,
        DecodedRasterImage folder, DecodedRasterImage text, DecodedRasterImage markdown)
    {
        browser.RefreshIcons(() => folder, extension => extension.ToLowerInvariant() switch
        {
            ".txt" => text,
            ".md" => markdown,
            _ => null
        });
        foreach ((ListItem item, FilePickerDirectoryEntry entry) in browser.CurrentRows)
        {
            Assert.That(list.TryGetAccessibilityRow(item, out Button row), Is.True);
            DecodedRasterImage? expected = entry.IsDirectory ? folder : Path.GetExtension(entry.Name).ToLowerInvariant() switch
            {
                ".txt" => text,
                ".md" => markdown,
                _ => null
            };
            var decoratedRow = (ListBox.DecoratedRowButton)row;
            Assert.That(decoratedRow.Decoration, Is.EqualTo(entry.IsDirectory
                ? ListBoxRowDecorationKind.Folder : ListBoxRowDecorationKind.File));
            Assert.That(decoratedRow.RowImage, Is.SameAs(expected), entry.Name);
        }
    }

    private static DecodedRasterImage BrowserIcon(byte red, byte green, byte blue) =>
        new(1, 1, new byte[] { red, green, blue, 0xff });

    private static void ExerciseRetainedTabTransfer(UiRoot root, object sample, SplitContainer split, UiWindow window,
        bool emptyRightGroup, string backend)
    {
        TabView left = (TabView)sample.GetType().GetField("_leftTabs", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(sample)!;
        TabView right = (TabView)sample.GetType().GetField("_rightTabs", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(sample)!;
        Assert.That(split.FirstPane.Children, Does.Contain(left));
        Assert.That(split.SecondPane.Children, Does.Contain(right));
        Assert.That(left.SelectedIndex, Is.Zero);
        Assert.That(root.TryGetLayoutBounds(left.GetPage(0), out LayoutBox pageBox), Is.True);
        Assert.That(pageBox.BorderBox.Width, Is.GreaterThan(0));
        Assert.That(pageBox.BorderBox.Height, Is.GreaterThan(0));
        Assert.That(root.TryGetLayoutBounds(split.FirstPane, out LayoutBox leftPane), Is.True);
        AssertBoundsContained(pageBox.BorderBox, leftPane.BorderBox, "retained tab page");

        TextEditor editor = UiNode.EnumerateAllElements(left.GetPage(0)).OfType<TextEditor>().Single();
        string original = editor.Text;
        editor.Select(6, 4);
        editor.ReplaceSelection("BETA");
        Assert.That(editor.Text, Is.EqualTo("alpha BETA gamma"));
        editor.Select(6, 4);
        Assert.That(editor.SelectionStart, Is.EqualTo(6));
        Assert.That(editor.SelectionLength, Is.EqualTo(4));
        object movedPage = left.GetPage(0);

        Button moveRight = UiNode.EnumerateAllElements(root).OfType<Button>().Single(button => button.Id == "dock-move-right");
        moveRight.DispatchClick();
        Assert.That(left.PageCount, Is.EqualTo(1));
        Assert.That(right.GetPage(right.PageCount - 1), Is.SameAs(movedPage));
        Assert.That(editor.Text, Is.EqualTo("alpha BETA gamma"));
        Assert.That(editor.SelectionStart, Is.EqualTo(6));
        Assert.That(editor.SelectionLength, Is.EqualTo(4));
        window.PaintWithOutcome();
        Assert.That(root.TryGetLayoutBounds(right.GetPage(right.PageCount - 1), out LayoutBox movedBounds), Is.True);
        Assert.That(movedBounds.BorderBox.Width, Is.GreaterThan(0));
        Assert.That(movedBounds.BorderBox.Height, Is.GreaterThan(0));
        Assert.That(root.TryGetLayoutBounds(split.SecondPane, out LayoutBox rightPane), Is.True);
        AssertBoundsContained(movedBounds.BorderBox, rightPane.BorderBox, "transferred tab page");

        Assert.That(editor.HandleKey(EditorKey.Undo, shift: false, control: true), Is.True);
        Assert.That(editor.Text, Is.EqualTo(original), $"{backend} retained editor lost its undo history after transfer (empty-right={emptyRightGroup}).");
        Assert.That(editor.HandleKey(EditorKey.Redo, shift: false, control: true), Is.True);
        Assert.That(editor.Text, Is.EqualTo("alpha BETA gamma"));

        int movedIndex = Enumerable.Range(0, right.PageCount).Single(index => ReferenceEquals(right.GetPage(index), movedPage));
        right.SelectedIndex = movedIndex;
        Button moveLeft = UiNode.EnumerateAllElements(root).OfType<Button>().Single(button => button.Id == "dock-move-left");
        moveLeft.DispatchClick();
        Assert.That(Enumerable.Range(0, left.PageCount).Any(index => ReferenceEquals(left.GetPage(index), movedPage)), Is.True);
        Assert.That(editor.Text, Is.EqualTo("alpha BETA gamma"));
        Assert.That(editor.HandleKey(EditorKey.Undo, shift: false, control: true), Is.True);
        Assert.That(editor.Text, Is.EqualTo(original), "The transferred editor must retain history after returning to its original group.");
    }

    private static void AssertBoundsContained(LogicalBounds child, LogicalBounds parent, string description)
    {
        const double tolerance = 0.01;
        Assert.That(child.X, Is.GreaterThanOrEqualTo(parent.X - tolerance), $"{description} extends left of its pane.");
        Assert.That(child.Y, Is.GreaterThanOrEqualTo(parent.Y - tolerance), $"{description} extends above its pane.");
        Assert.That(child.X + child.Width, Is.LessThanOrEqualTo(parent.X + parent.Width + tolerance), $"{description} extends right of its pane.");
        Assert.That(child.Y + child.Height, Is.LessThanOrEqualTo(parent.Y + parent.Height + tolerance), $"{description} extends below its pane.");
    }

    public static IEnumerable<TestCaseData> HostedSampleCases()
    {
        foreach (string backend in new[] { "Win32", "Wayland" })
            foreach (Route route in HostedRoutes)
                if (CatalogueSamples(backend).Any(sample => (string)Read(sample, "Mode") == route.Mode && (bool)Read(sample, backend)))
                    yield return new TestCaseData(backend, route.Mode).SetName($"{backend}_{route.Mode.TrimStart('-')}_hosted_lifecycle");
    }

    [Test]
    public void Win32_no_argument_route_opens_two_real_samples_and_closes_either_sibling_independently()
    {
        Assembly assembly = SampleAssembly("Win32");
        object first = CreateSample(assembly, "CombinedAcceptanceSample");
        object second = assembly.GetType("Gubb.Playground.ResponsiveFormSample", throwOnError: true)!
            .GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, [typeof(string)], null)!
            .Invoke(["B"]);
        UiRoot firstRoot = RootForPlacements((IReadOnlyList<ControlPlacement>)Get(first, "InitialPlacements"));
        UiRoot secondRoot = RootForPlacements((IReadOnlyList<ControlPlacement>)Get(second, "InitialPlacements"));
        var capture = new CapturedFrameReceipt();
        var context = new UiContext(new HostedTestNativeContext(800, 500, UiNativeTargetKind.Win32),
            new UiRendering(new HostedTestRenderFactory(capture)), new UiContextOptions(UiExitMode.Explicit));
        UiWindow? firstWindow = null;
        UiWindow? secondWindow = null;
        try
        {
            var firstLayout = (Func<LogicalBounds, IReadOnlyList<ControlPlacement>>)first.GetType()
                .GetMethod("Layout", BindingFlags.Instance | BindingFlags.NonPublic)!.CreateDelegate(typeof(Func<LogicalBounds, IReadOnlyList<ControlPlacement>>), first);
            var secondLayout = (Func<LogicalBounds, IReadOnlyList<ControlPlacement>>)second.GetType()
                .GetMethod("Layout", BindingFlags.Instance | BindingFlags.NonPublic)!.CreateDelegate(typeof(Func<LogicalBounds, IReadOnlyList<ControlPlacement>>), second);
            firstWindow = context.OpenWindow(UiContent.Manual(firstRoot, firstLayout), new UiWindowOptions("Gubb Two Windows — A", 800, 500));
            secondWindow = context.OpenWindow(UiContent.Manual(secondRoot, secondLayout), new UiWindowOptions("Gubb Two Windows — B", 800, 500));
            first.GetType().GetMethod("AttachPosts", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(first, [new Func<Action, bool>(action => firstWindow.Posts.TryPost(action))]);

            firstWindow.PaintWithOutcome();
            secondWindow.PaintWithOutcome();
            Assert.That(capture.Generation, Is.EqualTo(2), "Both actual hosted windows must publish an initial frame.");
            Assert.That(capture.VisibleText, Does.Contain("B:"), "The second window must show its own sample identity.");
            object firstTextBox = Get(first, "TextBox");
            string secondEchoBefore = (string)Get(second, "Echo").GetType().GetProperty("Text")!.GetValue(Get(second, "Echo"))!;
            ((Button)Get(first, "ReadButton")).DispatchClick();
            Assert.That(Get(first, "Echo").GetType().GetProperty("Text")!.GetValue(Get(first, "Echo")),
                Is.EqualTo(firstTextBox.GetType().GetProperty("Text")!.GetValue(firstTextBox)));
            Assert.That(Get(second, "Echo").GetType().GetProperty("Text")!.GetValue(Get(second, "Echo")), Is.EqualTo(secondEchoBefore));

            firstWindow.RequestClose();
            Assert.That(firstWindow.State, Is.EqualTo(UiWindowState.Closed));
            Assert.That(secondWindow.State, Is.EqualTo(UiWindowState.Open), "Closing window A must retain window B.");
            ((Button)Get(second, "ReadButton")).DispatchClick();
            Assert.That(Get(second, "Echo").GetType().GetProperty("Text")!.GetValue(Get(second, "Echo")),
                Is.EqualTo(Get(second, "TextBox").GetType().GetProperty("Text")!.GetValue(Get(second, "TextBox"))));
            secondWindow.RequestClose();
            Assert.That(secondWindow.State, Is.EqualTo(UiWindowState.Closed));
        }
        finally
        {
            if (firstWindow is { State: UiWindowState.Open }) firstWindow.RequestClose();
            if (secondWindow is { State: UiWindowState.Open }) secondWindow.RequestClose();
            firstWindow?.Dispose();
            secondWindow?.Dispose();
            context.Dispose();
            firstRoot.Dispose();
            secondRoot.Dispose();
            if (first is IDisposable firstDisposable) firstDisposable.Dispose();
        }
    }

    [TestCaseSource(nameof(HostedSampleCases))]
    public void Actual_sample_opens_lays_out_publishes_its_initial_view_and_closes(string backend, string mode)
    {
        Route route = HostedRoutes.Single(candidate => candidate.Mode == mode);
        Assembly assembly = SampleAssembly(backend);
        string? isolatedOutput = null;
        object sample;
        if (route.OutputFileName is not null)
        {
            isolatedOutput = Path.Combine(Path.GetTempPath(), $"gubb-playground-output-{Guid.NewGuid():N}");
            Directory.CreateDirectory(isolatedOutput);
            sample = CreateWithBaseDirectory(assembly, route.SampleType, isolatedOutput);
        }
        else sample = CreateSample(assembly, route.SampleType);
        UiRoot root = route.RootFromPlacements ? RootFromPlacements(sample, route) : (UiRoot)Get(sample, "Root");
        var capture = new CapturedFrameReceipt();
        UiNativeTargetKind targetKind = backend == "Win32" ? UiNativeTargetKind.Win32 : UiNativeTargetKind.Wayland;
        var context = new UiContext(new HostedTestNativeContext(route.Width, route.Height, targetKind),
            new UiRendering(new HostedTestRenderFactory(capture)), new UiContextOptions(UiExitMode.Explicit));
        UiWindow? window = null;
        var attachments = new List<IDisposable>();
        try
        {
            UiContent content = route.Manual
                ? UiContent.Manual(root, viewport => Layout(sample, route, viewport))
                : UiContent.Automatic(root);
            window = context.OpenWindow(content,
                new UiWindowOptions($"Playground acceptance {route.Mode}", route.Width, route.Height, Frame: route.Frame));
            Assert.That(window.State, Is.EqualTo(UiWindowState.Open), $"{backend} {route.Mode} did not open.");
            AttachSample(sample, window, attachments);
            if (route.OutputFileName is { } outputName)
                Assert.That(new FileInfo(Path.Combine(isolatedOutput!, outputName)).Length, Is.GreaterThan(0),
                    $"{backend} {route.Mode} must write its sample output inside the private test directory.");

            window.PaintWithOutcome();
            Assert.That(capture.Generation, Is.EqualTo(1), $"{backend} {route.Mode} did not publish its first hosted frame.");
            Assert.That(capture.ControlCount, Is.GreaterThan(0), $"{backend} {route.Mode} painted no controls.");
            Assert.That(capture.VisibleText, Is.Not.Empty, $"{backend} {route.Mode} has no deterministic visible startup content witness.");
            Assert.That(root.IsDisposed, Is.False);

            if (route.SelectTabIndexForCapture is { } captureSelectedIndex)
            {
                TabView tabs = UiNode.EnumerateAllElements(root).OfType<TabView>().Single();
                tabs.SelectedIndex = captureSelectedIndex;
                window.PaintWithOutcome();
                Assert.That(tabs.SelectedIndex, Is.EqualTo(captureSelectedIndex));
                Assert.That(capture.Generation, Is.EqualTo(2));
                Assert.That(capture.VisibleText, Does.Contain(route.ExpectedSelectedTabContent));
                UiElement selectedPage = (UiElement)typeof(TabView).GetProperty("SelectedPage", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .GetValue(tabs)!;
                Label selectedContent = UiNode.EnumerateAllElements(root).OfType<Label>()
                    .Single(label => label.Text == route.ExpectedSelectedTabContent);
                Assert.That(UiNode.EnumerateAllElements(selectedPage), Does.Contain(selectedContent),
                    "The selected application appearance must be in the selected page capture.");
            }

            if (route.ActionField is { } actionField)
            {
                object control = FindActionControl(root, sample, actionField);
                Assert.That(control, Is.TypeOf<Button>(), $"{backend} {route.Mode} demonstration action is not a Button.");
                if (route.ActionInputProperty is { } inputProperty)
                    ((TextBox)Get(sample, inputProperty)).Text = route.ActionInputText!;
                UiElement? heightTarget = route.ExpectedHeightIncreaseId is { } heightId
                    ? UiNode.EnumerateAllElements(root).Single(element => element.Id == heightId)
                    : null;
                double oldHeight = heightTarget is null ? 0 : capture.ControlFor(heightTarget).Bounds.Height;
                if (route.ExpectedListBoxSelectionCount is not null)
                    Assert.That(UiNode.EnumerateAllElements(root).OfType<ListBox>().Single().SelectedItems, Is.Empty,
                        "The ListBox sample starts without a selected row.");
                if (route.CheckFirstListViewRow)
                    UiNode.EnumerateAllElements(root).OfType<ListView>().Single().Items[0].IsChecked = true;
                StyleSheet[] previousAuthorSheets = root.StyleSheets.ToArray();
                StyleSheet[] previousThemeSheets = root.ThemeStyleSheets.ToArray();
                string previousText = capture.VisibleText;
                ((Button)control).DispatchClick();
                window.PaintWithOutcome();
                Assert.That(capture.Generation, Is.EqualTo(2), $"{backend} {route.Mode} did not publish after its demonstration action.");
                if (route.ActionChangesTheme)
                    Assert.That(!root.StyleSheets.SequenceEqual(previousAuthorSheets, ReferenceEqualityComparer.Instance) ||
                                !root.ThemeStyleSheets.SequenceEqual(previousThemeSheets, ReferenceEqualityComparer.Instance),
                        $"{backend} {route.Mode} theme action did not change author or theme stylesheet composition.");
                if (route.ExpectedActionText is { } expected)
                    Assert.That(capture.VisibleText, Does.Contain(expected), $"{backend} {route.Mode} action outcome was not visible in the hosted capture.");
                else if (!route.ActionChangesTheme && route.ExpectedStateField is null)
                    Assert.That(capture.VisibleText, Is.Not.EqualTo(previousText),
                        $"{backend} {route.Mode} demonstration action did not change its visible outcome.");
                if (route.ExpectedStateField is { } expectedStateField)
                    Assert.That(sample.GetType().GetField(expectedStateField, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(sample),
                        Is.EqualTo(true), $"{backend} {route.Mode} did not commit its sample state change.");
                if (heightTarget is not null)
                    Assert.That(capture.ControlFor(heightTarget).Bounds.Height, Is.GreaterThan(oldHeight),
                        $"{backend} {route.Mode} did not commit the wrapped label's increased height.");
                if (route.ExpectedListBoxSelectionCount is { } selectedCount)
                {
                    IReadOnlyList<ListItem> selectedItems = UiNode.EnumerateAllElements(root).OfType<ListBox>().Single().SelectedItems;
                    Assert.That(selectedItems, Has.Count.EqualTo(selectedCount));
                    Assert.That(selectedItems.Single().Text, Is.EqualTo(route.ExpectedListBoxSelectedItemText));
                }
                if (route.ExpectedProcessedLabelId is { } processedLabelId)
                {
                    Label processed = UiNode.EnumerateAllElements(root).OfType<Label>().Single(label => label.Id == processedLabelId);
                    Assert.That(processed.Text, Is.EqualTo(route.ExpectedProcessedLabelText));
                    if (route.CheckFirstListViewRow)
                        Assert.That(UiNode.EnumerateAllElements(root).OfType<ListView>().Single().Items[0].IsChecked, Is.True);
                }
                if (route.ExpectedSelectedTabIndex is { } selectedIndex)
                {
                    TabView tabs = UiNode.EnumerateAllElements(root).OfType<TabView>().Single();
                    Assert.That(tabs.SelectedIndex, Is.EqualTo(selectedIndex), $"{backend} {route.Mode} selected the wrong page.");
                    UiElement selectedPage = (UiElement)typeof(TabView).GetProperty("SelectedPage", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .GetValue(tabs)!;
                    UiElement expectedPage = UiNode.EnumerateAllElements(root).OfType<UiInstance>()
                        .Single(instance => instance.Id == route.ExpectedSelectedTabPageId);
                    Assert.That(selectedPage, Is.SameAs(expectedPage), $"{backend} {route.Mode} did not reveal the Tree page instance.");
                }
                if (route.FollowupActionField is { } followupField)
                {
                    Button followup = (Button)FindActionControl(root, sample, followupField);
                    followup.DispatchClick();
                    window.PaintWithOutcome();
                    Assert.That(capture.Generation, Is.EqualTo(3));
                    Assert.That(capture.VisibleText, Does.Contain(route.ExpectedFollowupText));
                    if (route.ExpectedFollowupFontSize is { } expectedFontSize)
                    {
                        Label target = UiNode.EnumerateAllElements(root).OfType<Label>().Single(label => label.Id == "target");
                        Assert.That(capture.ControlFor(target).Drawing, Is.TypeOf<PreparedLabelDrawing>());
                        Assert.That(((PreparedLabelDrawing)capture.ControlFor(target).Drawing!).Layout.FontSize, Is.EqualTo(expectedFontSize));
                    }
                }
            }

            window.RequestClose();
            Assert.That(window.State, Is.EqualTo(UiWindowState.Closed), $"{backend} {route.Mode} did not close normally.");
        }
        finally
        {
            if (window is { State: UiWindowState.Open }) window.RequestClose();
            foreach (IDisposable attachment in attachments) attachment.Dispose();
            window?.Dispose();
            context.Dispose();
            if (sample is IDisposable disposable) disposable.Dispose();
            if (!root.IsDisposed) root.Dispose();
            if (isolatedOutput is not null && Directory.Exists(isolatedOutput)) Directory.Delete(isolatedOutput, recursive: true);
        }
    }

    [TestCase("Win32")]
    [TestCase("Wayland")]
    public void Combined_themes_host_visits_every_page_and_preserves_composite_flex_roles_across_themes(string backend)
    {
        Assembly assembly = SampleAssembly(backend);
        Type sampleType = assembly.GetType("Gubb.Playground.CombinedThemesFormSample", throwOnError: true)!;
        ConstructorInfo sourceOnlyConstructor = sampleType.GetConstructor(
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            binder: null, types: [typeof(bool), typeof(bool)], modifiers: null)!;
        object sample = sourceOnlyConstructor.Invoke([false, false]);
        UiRoot root = (UiRoot)Get(sample, "Root");
        LogicalBounds Bounds(UiElement element)
        {
            Assert.That(root.TryGetLayoutBounds(element, out LayoutBox box), Is.True,
                $"{backend} {element.Id} has no completed layout bounds.");
            return box.BorderBox;
        }
        void AssertNoThemeButtonDecoration(Button button, string description)
        {
            Assert.That(button.TryGetEffectiveStyle(StyleProperties.BackgroundImage,
                out EffectiveStyle<CssGradient?> image), Is.True, $"{description} has no resolved background image.");
            Assert.That(image.Value, Is.Null, $"{description} retained a theme gradient.");
            Assert.That(button.TryGetEffectiveStyle(StyleProperties.BoxShadow,
                out EffectiveStyle<BoxShadowList?> shadow), Is.True, $"{description} has no resolved box shadow.");
            Assert.That(shadow.Value, Is.Null, $"{description} retained a theme shadow.");
        }

        void AssertDarkEnabledButton(Button button, string description)
        {
            Assert.That(button.TryGetEffectiveStyle(StyleProperties.BackgroundImage,
                out EffectiveStyle<CssGradient?> image), Is.True, $"{description} has no resolved background image.");
            Assert.That(image.Value, Is.Not.Null, $"{description} has no theme gradient.");
            Assert.That(button.TryGetEffectiveStyle(StyleProperties.BoxShadow,
                out EffectiveStyle<BoxShadowList?> shadow), Is.True, $"{description} has no resolved box shadow.");
            Assert.That(shadow.Value, Is.Not.Null, $"{description} has no soft outer shadow.");
            Assert.That(shadow.Value![0].Inset, Is.False, $"{description} shadow is inset.");
            Assert.That(shadow.Value[0].Blur, Is.GreaterThan(0), $"{description} shadow has no blur.");
        }

        void AssertDarkStripGradient(UiElement element, string description)
        {
            Assert.That(element.TryGetEffectiveStyle(StyleProperties.BackgroundImage,
                out EffectiveStyle<CssGradient?> image), Is.True, $"{description} has no resolved background image.");
            Assert.That(image.Value, Is.Not.Null, $"{description} has no Dark strip gradient.");
        }
        void AssertDarkStatusStrip(UiElement element, string description)
        {
            Assert.That(element.TryGetEffectiveStyle(StyleProperties.BackgroundImage,
                out EffectiveStyle<CssGradient?> image), Is.True, $"{description} has no resolved background image.");
            Assert.That(image.Value, Is.Null, $"{description} retained a Dark strip gradient.");
            Assert.That(element.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
                out EffectiveStyle<RgbaColor?> background), Is.True, $"{description} has no resolved background colour.");
            Assert.That(background.Value, Is.EqualTo(new RgbaColor(0x11, 0x1e, 0x2b, byte.MaxValue)),
                $"{description} does not use the Gubb Dark root colour.");
        }

        TreeView tree = UiNode.EnumerateAllElements(root).OfType<TreeView>().Single(view => view.Id == "gallery-control-tree");
        DropDownList themeSelect = UiNode.EnumerateAllElements(root).OfType<DropDownList>().Single(list => list.Id == "gallery-theme-select");
        TabView tabs = UiNode.EnumerateAllElements(root).OfType<TabView>().Single(view => view.Id == "combined-tabs");
        UiElement preview = UiNode.EnumerateAllElements(root).Single(element => element.Id == "combined-preview");
        string[] controlKeys =
        [
            "button", "split-button", "toggle-button", "check-box", "radio-button", "segmented-choice", "slider", "rating", "range-slider", "numeric-up-down", "domain-up-down",
            "combo-box", "drop-down-list", "text-box", "text-editor", "tree-view", "list-box", "list-view", "data-grid",
            "date-picker", "calendar", "time-picker", "colour-picker", "colour-field", "group-box", "split-container",
            "expander", "tab-view", "scroll-panel", "scroll-bar", "progress-bar", "bar-chart", "rich-text-view",
            "status-bar", "tool-bar", "link-label", "image", "property-grid", "label", "file-browser", "menus", "binding"
        ];
        TreeNode[] controlNodes = controlKeys.Select(key => tree.FindNode(key)
            ?? throw new AssertionException($"The control TreeView has no node keyed '{key}'.")).ToArray();
        UiElement[] controlPages = controlKeys.Select(key => UiNode.EnumerateAllElements(root)
            .Single(element => element.Id == $"gallery-page-{key}")).ToArray();
        IEnumerable<TreeNode> EnumerateNodes(IEnumerable<TreeNode> nodes)
        {
            foreach (TreeNode node in nodes)
            {
                yield return node;
                foreach (TreeNode child in EnumerateNodes(node.Nodes)) yield return child;
            }
        }
        string[] actualKeys = EnumerateNodes(tree.Nodes).Where(node => node.Key is not null)
            .Select(node => node.Key!).Order(StringComparer.Ordinal).ToArray();
        Assert.That(actualKeys, Is.EqualTo(controlKeys.Order(StringComparer.Ordinal)), "The control TreeView must contain exactly the authored keyed entries.");
        string[] actualPageIds = UiNode.EnumerateAllElements(root)
            .Where(element => element.Id?.StartsWith("gallery-page-", StringComparison.Ordinal) == true)
            .Select(element => element.Id!).Order(StringComparer.Ordinal).ToArray();
        Assert.That(actualPageIds, Is.EqualTo(controlKeys.Select(key => $"gallery-page-{key}").Order(StringComparer.Ordinal)),
            "The preview must contain one actual page per control key and no hidden category pages.");
        TextBox firstTabField = UiNode.EnumerateAllElements(root).OfType<TextBox>().Single(element => element.Id == "first-tab-field");
        TextBox secondTabField = UiNode.EnumerateAllElements(root).OfType<TextBox>().Single(element => element.Id == "second-tab-field");
        Slider firstTabSlider = UiNode.EnumerateAllElements(root).OfType<Slider>().Single(element => element.Id == "first-tab-slider");
        Label previewTitle = UiNode.EnumerateAllElements(root).OfType<Label>().Single(label => label.Id == "gallery-preview-title");
        string[] themeOrder = ["Gubb Light", "Gubb Dark", "Windows XP Blue", "Windows 7"];
        RgbaColor[] shellBackgrounds =
        [
            new(0xf3, 0xf4, 0xf6, byte.MaxValue), new(0x11, 0x1e, 0x2b, byte.MaxValue),
            new(0xec, 0xe9, 0xd8, byte.MaxValue), new(0xf0, 0xf0, 0xf0, byte.MaxValue)
        ];
        RgbaColor[] previewBackgrounds =
        [
            new(0xf3, 0xf4, 0xf6, byte.MaxValue), new(0x18, 0x2a, 0x39, byte.MaxValue),
            new(0xec, 0xe9, 0xd8, byte.MaxValue), new(0xf0, 0xf0, 0xf0, byte.MaxValue)
        ];
        StyleSheet[] themes =
        [
            SuppliedThemes.GubbLight, SuppliedThemes.GubbDark,
            SuppliedThemes.WindowsXpBlue, SuppliedThemes.Windows7
        ];
        (string Key, string Id, Type ControlType, FlexDirection Direction)[] compositeRoles =
        [
            ("combo-box", "gallery-choice", typeof(ComboBox), FlexDirection.Row),
            ("numeric-up-down", "gallery-number", typeof(NumericUpDown), FlexDirection.Row),
            ("domain-up-down", "gallery-domain", typeof(DomainUpDown), FlexDirection.Row),
            ("date-picker", "gallery-date", typeof(DatePicker), FlexDirection.Row),
            ("time-picker", "gallery-time", typeof(TimePicker), FlexDirection.Row),
            ("colour-picker", "gallery-colour-picker", typeof(ColourPicker), FlexDirection.Column),
            ("scroll-panel", "gallery-scroll", typeof(ScrollPanel), FlexDirection.Row),
            ("file-browser", "gallery-file-browser", typeof(UiFileBrowser), FlexDirection.Column)
        ];
        const double width = 1200;
        const double height = 800;
        var capture = new CapturedFrameReceipt();
        var context = new UiContext(new HostedTestNativeContext(width, height,
                backend == "Win32" ? UiNativeTargetKind.Win32 : UiNativeTargetKind.Wayland),
            new UiRendering(new HostedTestRenderFactory(capture)), new UiContextOptions(UiExitMode.Explicit));
        UiWindow? window = null;
        var attachments = new List<IDisposable>();
        try
        {
            Assert.That(Read(sample, "CurrentThemeName"), Is.EqualTo("Gubb Dark"));
            Assert.That(themeSelect.Options.Select(option => option.Text), Is.EqualTo(themeOrder));
            Assert.That(themeSelect.SelectedIndex, Is.EqualTo(1));
            Assert.That(tree.SelectedNode?.Key, Is.EqualTo("button"), "The sample must start on its Button page.");
            StyleSheet initialTheme = root.ThemeStyleSheets.Single();
            Assert.That(initialTheme, Is.SameAs(SuppliedThemes.GubbDark), "The preview starts with Gubb Dark.");
            StyleSheet[] shellStyleSheets = root.StyleSheets.ToArray();
            window = context.OpenWindow(UiContent.Automatic(root), new UiWindowOptions(
                $"Combined themes acceptance {backend}", width, height, Frame: UiFrameMode.GubbDrawn));
            AttachSample(sample, window, attachments);
            window.SetFrameThemeStyleSheets([SuppliedThemes.GubbDark]);
            window.PaintWithOutcome();
            Assert.That(capture.Generation, Is.EqualTo(1));
            Button restoreTarget = UiNode.EnumerateAllElements(root).OfType<Button>()
                .Single(button => button.Caption == "Restore target");
            Assert.That(restoreTarget.TryGetEffectiveStyle(LayoutProperties.Width,
                out EffectiveStyle<LayoutLength> restoreTargetWidth), Is.True);
            Assert.That(restoreTargetWidth.Value, Is.EqualTo(LayoutLength.Auto),
                "The Restore target action keeps its intrinsic width so its full caption fits.");
            Assert.That(tabs.PageCount, Is.EqualTo(2));
            UiElement contentSlot = UiNode.EnumerateAllElements(root).Single(element => element.Id == "combined-content-slot");
            ScrollPanel galleryScroll = UiNode.EnumerateAllElements(root).OfType<ScrollPanel>()
                .Single(panel => panel.Id == "combined-scroll-panel");
            ScrollPanel demoScroll = UiNode.EnumerateAllElements(root).OfType<ScrollPanel>()
                .Single(panel => panel.Id == "gallery-scroll");
            Button scrollToggle = UiNode.EnumerateAllElements(root).OfType<Button>()
                .Single(button => button.Id == "scrollbar-button");
            Label setupCaption = UiNode.EnumerateAllElements(root).OfType<Label>()
                .Single(label => label.Id == "gallery-rating-setup-caption");
            Label combinedStatus = UiNode.EnumerateAllElements(root).OfType<Label>()
                .Single(label => label.Id == "combined-status");
            Assert.That(root.TryGetLayoutBounds(contentSlot, out LayoutBox contentSlotBox), Is.True,
                $"{backend} the preview content slot has no committed layout bounds at {width}x{height}.");
            Assert.That(root.TryGetLayoutBounds(preview, out LayoutBox previewBox), Is.True,
                $"{backend} the live preview has no committed layout bounds at {width}x{height}.");
            Assert.That(root.TryGetLayoutBounds(galleryScroll, out LayoutBox scrollBox), Is.True,
                $"{backend} the preview scroll panel has no committed layout bounds at {width}x{height}.");
            Assert.That(previewBox.BorderBox.Width, Is.GreaterThan(0));
            Assert.That(previewBox.BorderBox.Height, Is.GreaterThan(0));
            Assert.That(scrollBox.BorderBox.Width, Is.GreaterThan(0));
            Assert.That(scrollBox.BorderBox.Height, Is.GreaterThan(0));
            AssertBoundsContained(previewBox.BorderBox, contentSlotBox.ContentBox, $"{backend} preview at {width}x{height}");
            AssertBoundsContained(scrollBox.BorderBox, previewBox.ContentBox, $"{backend} preview scroll panel at {width}x{height}");
            AssertGalleryControlPage(root, capture, controlKeys, controlPages, "button", $"{backend} initial");
            firstTabField.Text = "Managed first retained value";
            secondTabField.Text = "Managed second retained value";
            firstTabSlider.Value = firstTabSlider.Value < firstTabSlider.Maximum ? firstTabSlider.Value + 1 : firstTabSlider.Value - 1;
            int retainedSliderValue = firstTabSlider.Value;

            int[] themeIndices = [1, 0, 2, 3];
            foreach (int themeIndex in themeIndices)
            {
                Assert.That(Read(sample, "CurrentThemeName"), Is.EqualTo(themeOrder[themeIndex]),
                    $"{backend} preview is not using the selected theme before control traversal.");
                Assert.That(themeSelect.SelectedIndex, Is.EqualTo(themeIndex));
                Assert.That(root.ThemeStyleSheets.Single(), Is.SameAs(themes[themeIndex]),
                    $"{backend} preview did not apply the selected supplied stylesheet.");
                Assert.That(root.StyleSheets, Is.EqualTo(shellStyleSheets),
                    $"{backend} theme selection changed the authored Gallery layout stylesheet.");
                Assert.That(root.TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> shellBackground), Is.True,
                    $"{backend} Gallery window has no resolved background under {themeOrder[themeIndex]}.");
                Assert.That(shellBackground.Value, Is.EqualTo(shellBackgrounds[themeIndex]),
                    $"{backend} the selected theme was not applied to the whole Gallery window.");
                Assert.That(((IReadOnlyList<StyleSheet>)Read(sample, "FrameThemeStyleSheets")).Single(), Is.SameAs(themes[themeIndex]),
                    $"{backend} frame did not follow the selected Gallery theme.");
                Assert.That(preview.TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> previewBackground), Is.True,
                    $"{backend} preview has no resolved background under {themeOrder[themeIndex]}.");
                Assert.That(previewBackground.Value, Is.EqualTo(previewBackgrounds[themeIndex]),
                    $"{backend} preview did not resolve the selected theme's surface colour.");
                for (int controlIndex = 0; controlIndex < controlKeys.Length; controlIndex++)
                {
                    string key = controlKeys[controlIndex];
                    tree.SelectedNode = controlNodes[controlIndex];
                    window.PaintWithOutcome();
                    Assert.That(tree.SelectedNode, Is.SameAs(controlNodes[controlIndex]),
                        $"{backend} {themeOrder[themeIndex]} did not select the actual TreeNode for '{key}'.");
                    Assert.That(previewTitle.Text, Is.EqualTo(controlNodes[controlIndex].Text),
                        $"{backend} {themeOrder[themeIndex]} did not update the preview title for '{key}'.");
                    AssertGalleryControlPage(root, capture, controlKeys, controlPages, key,
                        $"{backend} {themeOrder[themeIndex]}");

                    if (key == "button" && themeIndex == 1)
                    {
                        Button enabledButton = UiNode.EnumerateAllElements(controlPages[controlIndex])
                            .OfType<Button>().Single(button => button.Id == "gallery-button");
                        Button disabledButton = UiNode.EnumerateAllElements(controlPages[controlIndex])
                            .OfType<Button>().Single(button => button.Id == "gallery-button-disabled");
                        AssertDarkEnabledButton(enabledButton, $"{backend} Dark enabled Gallery button");
                        AssertNoThemeButtonDecoration(disabledButton,
                            $"{backend} Dark disabled Gallery button");
                    }

                    if (themeIndex == 1 && key == "status-bar")
                    {
                        UiElement status = UiNode.EnumerateAllElements(controlPages[controlIndex])
                            .Single(element => element.Id == "gallery-status");
                        AssertDarkStatusStrip(status, $"{backend} Dark Gallery status strip");
                    }

                    if (themeIndex == 1 && key == "tool-bar")
                    {
                        UiElement toolbar = UiNode.EnumerateAllElements(controlPages[controlIndex])
                            .Single(element => element.Id == "gallery-toolbar");
                        AssertDarkStripGradient(toolbar, $"{backend} Dark Gallery toolbar");
                    }

                    if (themeIndex == 1 && key == "progress-bar")
                    {
                        ProgressBar stock = UiNode.EnumerateAllElements(controlPages[controlIndex])
                            .OfType<ProgressBar>().Single(progress => progress.Id == "gallery-progress");
                        ProgressBar square = UiNode.EnumerateAllElements(controlPages[controlIndex])
                            .OfType<ProgressBar>().Single(progress => progress.Id == "gallery-progress-square");
                        ProgressBarDrawing stockDrawing = (ProgressBarDrawing)(capture.ControlFor(stock).Drawing ??
                            throw new AssertionException($"{backend} Dark stock progress has no captured drawing."));
                        ProgressBarDrawing squareDrawing = (ProgressBarDrawing)(capture.ControlFor(square).Drawing ??
                            throw new AssertionException($"{backend} Dark square progress has no captured drawing."));
                        Assert.That(stockDrawing.Radius, Is.GreaterThan(0),
                            $"{backend} Dark stock progress did not keep its rounded track.");
                        Assert.That(stockDrawing.FillGradient?.Kind, Is.EqualTo(CssGradientKind.Linear));
                        Assert.That(stockDrawing.FillGradient?.AngleDegrees, Is.EqualTo(90),
                            $"{backend} Dark stock progress fill is not horizontal.");
                        Assert.That(squareDrawing.Radius, Is.Zero,
                            $"{backend} Dark Gallery's authored square progress became rounded.");
                    }

                    UiElement page = controlPages[controlIndex];
                    string pageDescription = $"{backend} {themeOrder[themeIndex]} control {key}";
                    UiElement intro = UiNode.EnumerateAllElements(page)
                        .First(element => element.Classes.Contains("combined-page-intro"));
                    UiElement live = UiNode.EnumerateAllElements(page)
                        .Single(element => element.Classes.Contains("gallery-live"));
                    LogicalBounds pageBounds = Bounds(page);
                    LogicalBounds titleBounds = Bounds(previewTitle);
                    LogicalBounds introBounds = Bounds(intro);
                    LogicalBounds liveBounds = Bounds(live);
                    LogicalBounds setupBounds = Bounds(setupCaption);
                    double liveToSetupGap = setupBounds.Y - liveBounds.Bottom;

                    if (key == "rich-text-view")
                    {
                        Assert.That(capture.VisibleText, Does.Contain("Release notes"),
                            $"{pageDescription} published no prepared inline text drawing.");
                    }
                    else
                    {
                        Assert.That(capture.HasControlFrom(live), Is.True,
                            $"{pageDescription} published no live control drawing.");
                    }
                    Assert.That(introBounds.X, Is.EqualTo(titleBounds.X).Within(1),
                        $"{pageDescription} title and introduction are not left aligned.");
                    Assert.That(introBounds.Y - titleBounds.Bottom, Is.InRange(0, 8),
                        $"{pageDescription} introduction is not close below the title.");

                    Assert.That(liveBounds.Y, Is.GreaterThanOrEqualTo(introBounds.Bottom),
                        $"{pageDescription} live surface overlaps its introduction.");
                    Assert.That(liveBounds.Width, Is.GreaterThan(0),
                        $"{pageDescription} live surface has no visible width.");
                    Assert.That(liveBounds.Height, Is.GreaterThan(0),
                        $"{pageDescription} live surface has no visible height.");
                    Assert.That(liveToSetupGap, Is.InRange(8, 12),
                        $"{pageDescription} Setup starts {liveToSetupGap:F1}px after the live preview; expected about 10px with no overlap.");
                    AssertBoundsContained(liveBounds, pageBounds, pageDescription);
                    Assert.That(root.TryGetLayoutBounds(live, out LayoutBox liveLayout), Is.True,
                        $"{pageDescription} has no completed live surface layout.");
                    foreach (UiElement child in live.Children.OfType<UiElement>())
                    {
                        if (!root.TryGetLayoutBounds(child, out LayoutBox childLayout)) continue;
                        Assert.That(childLayout.BorderBox.X,
                            Is.GreaterThanOrEqualTo(liveLayout.ContentBox.X - 1),
                            $"{pageDescription} {child.Id} extends left of the live surface content.");
                        Assert.That(childLayout.BorderBox.Right,
                            Is.LessThanOrEqualTo(liveLayout.ContentBox.Right + 1),
                            $"{pageDescription} {child.Id} extends right of the live surface content.");
                    }

                    Assert.That(live.TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> liveBackground), Is.True);
                    RgbaColor expectedLiveBackground = themeIndex == 1
                        ? new RgbaColor(29, 48, 64, byte.MaxValue)
                        : previewBackgrounds[themeIndex];
                    Assert.That(liveBackground.Value, Is.EqualTo(expectedLiveBackground),
                        $"{pageDescription} live surface did not use the selected theme surface.");
                    Assert.That(liveBackground.Source.Origin, Is.EqualTo(StyleOrigin.Theme),
                        $"{pageDescription} live surface background did not come from the selected theme.");
                    Assert.That(liveBackground.Value!.Value.A, Is.EqualTo(byte.MaxValue),
                        $"{pageDescription} live surface background is not opaque.");
                    Assert.That(live.TryGetEffectiveStyle(StyleProperties.BorderRadius, out EffectiveStyle<double> liveRadius), Is.True);
                    Assert.That(liveRadius.Value, Is.GreaterThan(0), $"{pageDescription} live surface is not rounded.");

                    if (key == "toggle-button")
                    {
                        UiElement toggle = UiNode.EnumerateAllElements(live).Single(element => element.Id == "gallery-toggle");
                        LogicalBounds toggleBounds = Bounds(toggle);
                        double leftGap = toggleBounds.X - liveBounds.X;
                        double rightGap = liveBounds.Right - toggleBounds.Right;
                        Assert.That(leftGap, Is.InRange(8, 22), $"{pageDescription} ToggleButton does not fit a compact live surface.");
                        Assert.That(rightGap, Is.InRange(8, 22), $"{pageDescription} ToggleButton does not fit a compact live surface.");
                        Assert.That(Math.Abs(leftGap - rightGap), Is.LessThanOrEqualTo(3),
                            $"{pageDescription} ToggleButton is not centred in its compact live surface.");
                    }

                    if (key == "time-picker")
                    {
                        TimePicker timePicker = UiNode.EnumerateAllElements(live).OfType<TimePicker>()
                            .Single(picker => picker.Id == "gallery-time");
                        UiElement secondsColumn = timePicker.Children.OfType<UiElement>()
                            .Single(column => column.Classes.Contains("time-picker-column") &&
                                column.Children.OfType<Label>().Any(label => label.Text == "Seconds"));
                        AssertBoundsContained(Bounds(secondsColumn), Bounds(timePicker),
                            $"{pageDescription} seconds column");
                    }

                    if (key == "scroll-panel")
                    {
                        Assert.That(scrollToggle.Caption, Is.EqualTo("Disable scrolling"));
                        Assert.That(demoScroll.Viewport.IsEnabled, Is.True);
                        Assert.That(demoScroll.VerticalScrollBar.IsEnabled, Is.True);

                        scrollToggle.DispatchClick();
                        window.PaintWithOutcome();
                        Assert.That(scrollToggle.Caption, Is.EqualTo("Enable scrolling"));
                        Assert.That(demoScroll.Viewport.IsEnabled, Is.False);
                        Assert.That(demoScroll.VerticalScrollBar.IsEnabled, Is.False);
                        Assert.That(combinedStatus.Text,
                            Is.EqualTo("ScrollPanel scrolling disabled by the application."));

                        scrollToggle.DispatchClick();
                        window.PaintWithOutcome();
                        Assert.That(scrollToggle.Caption, Is.EqualTo("Disable scrolling"));
                        Assert.That(demoScroll.Viewport.IsEnabled, Is.True);
                        Assert.That(demoScroll.VerticalScrollBar.IsEnabled, Is.True);
                        Assert.That(combinedStatus.Text, Is.EqualTo("ScrollPanel scrolling enabled."));
                    }

                    foreach (var role in compositeRoles.Where(candidate => candidate.Key == key))
                        AssertCombinedCompositeRole(root, role.Id, role.ControlType, role.Direction,
                            $"{backend} {themeOrder[themeIndex]} control {key}");

                    if (key == "tab-view")
                    {
                        Assert.That(tabs.Headers.Count, Is.EqualTo(2));
                        for (int tabIndex = 0; tabIndex < 2; tabIndex++)
                        {
                            tabs.Headers[tabIndex].DispatchClick();
                            window.PaintWithOutcome();
                            UiElement tabPage = tabs.GetPage(tabIndex);
                            Assert.That(tabs.SelectedIndex, Is.EqualTo(tabIndex));
                            Assert.That(tabs.CommittedSelectedPage, Is.SameAs(tabPage),
                                $"{backend} {themeOrder[themeIndex]} did not commit Layout tab {tabIndex}.");
                            Assert.That(capture.HasControlFrom(tabPage), Is.True,
                                $"{backend} {themeOrder[themeIndex]} published no content from Layout tab {tabIndex}.");
                            Assert.That(firstTabField.Text, Is.EqualTo("Managed first retained value"));
                            Assert.That(secondTabField.Text, Is.EqualTo("Managed second retained value"));
                            Assert.That(firstTabSlider.Value, Is.EqualTo(retainedSliderValue));
                        }
                        tabs.Headers[0].DispatchClick();
                        window.PaintWithOutcome();
                        Assert.That(tabs.CommittedSelectedPage, Is.SameAs(tabs.GetPage(0)));
                    }
                }

                Assert.That(tabs.PageCount, Is.EqualTo(2), $"{backend} {themeOrder[themeIndex]} changed the retained Layout TabView page count.");
                Assert.That(tabs.SelectedIndex, Is.Zero, $"{backend} {themeOrder[themeIndex]} changed the initially selected First tab.");
                if (themeIndex != themeIndices[^1])
                {
                    int nextPosition = Array.IndexOf(themeIndices, themeIndex) + 1;
                    themeSelect.SelectedIndex = themeIndices[nextPosition];
                    window.PaintWithOutcome();
                    Assert.That(Read(sample, "CurrentThemeName"), Is.EqualTo(themeOrder[themeIndices[nextPosition]]),
                        $"{backend} theme selection did not apply its actual dropdown option.");
                }
            }

            themeSelect.SelectedIndex = 1;
            window.PaintWithOutcome();
            Assert.That(Read(sample, "CurrentThemeName"), Is.EqualTo("Gubb Dark"));
            Assert.That(root.ThemeStyleSheets.Single(), Is.SameAs(initialTheme));
            Assert.That(root.StyleSheets, Is.EqualTo(shellStyleSheets));
            Assert.That(preview.TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> restoredPreviewBackground), Is.True);
            Assert.That(restoredPreviewBackground.Value, Is.EqualTo(previewBackgrounds[1]));
            Assert.That(tabs.SelectedIndex, Is.Zero);
            Assert.That(tabs.CommittedSelectedPage, Is.SameAs(tabs.GetPage(0)));
            tree.SelectedNode = controlNodes[0];
            window.PaintWithOutcome();
            AssertGalleryControlPage(root, capture, controlKeys, controlPages, "button", $"{backend} restored");
            Button restoredButton = UiNode.EnumerateAllElements(controlPages[0])
                .OfType<Button>().Single(button => button.Id == "gallery-button");
            AssertDarkEnabledButton(restoredButton, $"{backend} restored Gubb Dark enabled Gallery button");
        }
        finally
        {
            if (window is { State: UiWindowState.Open }) window.RequestClose();
            foreach (IDisposable attachment in attachments) attachment.Dispose();
            window?.Dispose();
            context.Dispose();
            if (sample is IDisposable disposable) disposable.Dispose();
            if (!root.IsDisposed) root.Dispose();
        }
    }

    [TestCase("Win32", "Rating")]
    [TestCase("Wayland", "Rating")]
    [TestCase("Win32", "RatingRelease")]
    [TestCase("Wayland", "RatingRelease")]
    [TestCase("Win32", "RangeSlider")]
    [TestCase("Wayland", "RangeSlider")]
    [TestCase("Win32", "SplitButton")]
    [TestCase("Wayland", "SplitButton")]
    [TestCase("Win32", "SegmentedChoice")]
    [TestCase("Wayland", "SegmentedChoice")]
    [TestCase("Win32", "DataGrid")]
    public void Combined_themes_host_drives_new_controls_through_actual_pointer_and_keyboard_input(
        string backend, string controlCase)
    {
        object sample = CreateSample(SampleAssembly(backend), "CombinedThemesFormSample");
        UiRoot root = (UiRoot)Get(sample, "Root");
        TreeView navigator = UiNode.EnumerateAllElements(root).OfType<TreeView>()
            .Single(element => element.Id == "gallery-control-tree");
        var capture = new CapturedFrameReceipt();
        var copiedSources = new List<string>();
        bool clipboardAvailable = false;
        ClipboardWriteResult WriteClipboard(string text)
        {
            if (!clipboardAvailable) return new(ClipboardStatus.Unavailable);
            copiedSources.Add(text);
            return new(ClipboardStatus.Success);
        }
        var context = new UiContext(new HostedTestNativeContext(1200, 800,
                backend == "Win32" ? UiNativeTargetKind.Win32 : UiNativeTargetKind.Wayland, WriteClipboard),
            new UiRendering(new HostedTestRenderFactory(capture)), new UiContextOptions(UiExitMode.Explicit));
        UiWindow? window = null;
        IDisposable? splitMenu = null;
        var attachments = new List<IDisposable>();
        try
        {
            window = context.OpenWindow(UiContent.Automatic(root), new UiWindowOptions(
                $"Combined themes control input acceptance {backend}", 1200, 800, Frame: UiFrameMode.GubbDrawn));
            AttachSample(sample, window, attachments);
            window.SetFrameThemeStyleSheets([SuppliedThemes.GubbDark]);
            window.PaintWithOutcome();
            window.HandleInput(coordinator => coordinator.SetKeyboardFocus(true));
            window.PaintWithOutcome();

            ControlCoordinator Coordinator() => window.Coordinator
                ?? throw new AssertionException($"{backend} combined Gallery has no control coordinator.");

            LogicalBounds Bounds(UiElement element)
            {
                Assert.That(root.TryGetLayoutBounds(element, out LayoutBox layout), Is.True,
                    $"{backend} {element.Id} has no committed layout bounds.");
                return layout.BorderBox;
            }

            (double X, double Y) AdmittedPoint(UiElement target, double x, double y)
            {
                ControlCoordinator coordinator = Coordinator();
                Assert.That(coordinator.TryGetActualElementHitPlacement(x, y, out UiElement? hit,
                    out LogicalBounds hitBounds, out LogicalBounds hitClip, out _, completedLayoutOnly: true), Is.True,
                    $"{backend} the selected point is not admitted by completed layout.");
                Assert.That(hit, Is.SameAs(target), $"{backend} the point did not hit {target.Id}.");
                Assert.That(hitBounds.Contains(x, y) && hitClip.Contains(x, y), Is.True,
                    $"{backend} the hit for {target.Id} is outside its current clip.");
                return (x, y);
            }

            void MovePointer(double x, double y) => window.HandleInput(coordinator => coordinator.PointerMoved(x, y));

            bool Press(double x, double y)
            {
                bool accepted = false;
                window.HandleInput(coordinator => accepted = coordinator.PointerPressed(x, y));
                return accepted;
            }

            void Release(double x, double y) => window.HandleInput(coordinator => coordinator.PointerReleased(x, y));

            void ClickAt(UiElement target, double x, double y)
            {
                _ = AdmittedPoint(target, x, y);
                MovePointer(x, y);
                Assert.That(Press(x, y), Is.True, $"{backend} the press on {target.Id} was refused.");
                Release(x, y);
                window.PaintWithOutcome();
            }

            bool Key(EditorKey key)
            {
                bool handled = false;
                window.HandleInput(coordinator =>
                {
                    RangeControlKey? rangeKey = key switch
                    {
                        EditorKey.Left => RangeControlKey.Left,
                        EditorKey.Right => RangeControlKey.Right,
                        EditorKey.Up => RangeControlKey.Up,
                        EditorKey.Down => RangeControlKey.Down,
                        EditorKey.Home => RangeControlKey.Home,
                        EditorKey.End => RangeControlKey.End,
                        _ => null
                    };
                    handled = rangeKey is { } mapped && coordinator.RouteFocusedRangeKey(mapped,
                        isRepeat: false, shift: false, control: false, alt: false, super: false);
                    if (!handled && key is (EditorKey.PageUp or EditorKey.PageDown))
                        handled = coordinator.KeyboardNavigationKeyPressed(key, isRepeat: false,
                            shift: false, control: false, alt: false, super: false);
                    if (!handled) handled = coordinator.HandleFocusedKey(key,
                        repeat: false, shift: false, control: false, alt: false, super: false, shortcut: false);
                });
                return handled;
            }

            void SelectPage(string key)
            {
                navigator.SelectedNode = navigator.FindNode(key)
                    ?? throw new AssertionException($"{backend} Gallery has no page node '{key}'.");
                window.PaintWithOutcome();
            }

            // Hover changes the captured star images without changing the value. Only release commits.
            if (controlCase == "Rating")
            {
                SelectPage("rating");
                Rating rating = UiNode.EnumerateAllElements(root).OfType<Rating>()
                    .Single(control => control.Id == "gallery-rating");
                Label ratingReadout = UiNode.EnumerateAllElements(root).OfType<Label>()
                    .Single(label => label.Id == "gallery-rating-value");
                UiInstance galleryInstance = root.Children.OfType<UiInstance>().Single();
                Type galleryControlsType = SampleAssembly(backend)
                    .GetType("Gubb.Playground.GalleryControls", throwOnError: true)!;
                object galleryControls = Activator.CreateInstance(galleryControlsType, galleryInstance)!;
                Assert.That(galleryControlsType.GetProperty("GalleryRating")?.GetValue(galleryControls), Is.SameAs(rating));
                Assert.That(galleryControlsType.GetProperty("GalleryRatingValue")?.GetValue(galleryControls), Is.SameAs(ratingReadout));
                UiElement ratingPage = UiNode.EnumerateAllElements(root)
                    .Single(element => element.Id == "gallery-page-rating");
                UiElement sourceViewer = UiNode.EnumerateAllElements(root)
                    .Single(element => element.Id == "gallery-source-viewer");
                DropDownList themeSelect = UiNode.EnumerateAllElements(root).OfType<DropDownList>()
                    .Single(list => list.Id == "gallery-theme-select");
                UiElement ratingStrip = UiNode.EnumerateAllElements(root)
                    .Single(element => element.Id == "gallery-rating-live");
                Label previewTitle = UiNode.EnumerateAllElements(root).OfType<Label>()
                    .Single(label => label.Id == "gallery-preview-title");
                Label ratingIntro = UiNode.EnumerateAllElements(root).OfType<Label>()
                    .Single(label => label.Id == "gallery-static-label-rating");
                Label themeLabel = UiNode.EnumerateAllElements(root).OfType<Label>()
                    .Single(label => label.Id == "gallery-static-label-001");
                Label setupCaption = UiNode.EnumerateAllElements(root).OfType<Label>()
                    .Single(label => label.Id == "gallery-rating-setup-caption");
                TextEditor setupEditor = UiNode.EnumerateAllElements(root).OfType<TextEditor>()
                    .Single(editor => editor.Id == "gallery-rating-setup-source");
                TextEditor usageEditor = UiNode.EnumerateAllElements(root).OfType<TextEditor>()
                    .Single(editor => editor.Id == "gallery-rating-usage-source");
                Button setupCopy = UiNode.EnumerateAllElements(root).OfType<Button>()
                    .Single(button => button.Id == "gallery-rating-setup-copy");
                Button usageCopy = UiNode.EnumerateAllElements(root).OfType<Button>()
                    .Single(button => button.Id == "gallery-rating-usage-copy");
                Label setupStatus = UiNode.EnumerateAllElements(root).OfType<Label>()
                    .Single(label => label.Id == "gallery-rating-setup-source-status");
                Label usageStatus = UiNode.EnumerateAllElements(root).OfType<Label>()
                    .Single(label => label.Id == "gallery-rating-usage-source-status");
                RadioButton htmlSource = UiNode.EnumerateAllElements(root).OfType<RadioButton>()
                    .Single(button => button.Id == "gallery-rating-source-html");
                RadioButton xamlSource = UiNode.EnumerateAllElements(root).OfType<RadioButton>()
                    .Single(button => button.Id == "gallery-rating-source-xaml");
                RadioButton qtSource = UiNode.EnumerateAllElements(root).OfType<RadioButton>()
                    .Single(button => button.Id == "gallery-rating-source-qt");
                RadioButton csharpSource = UiNode.EnumerateAllElements(root).OfType<RadioButton>()
                    .Single(button => button.Id == "gallery-rating-source-cs");
                RadioButton cssSource = UiNode.EnumerateAllElements(root).OfType<RadioButton>()
                    .Single(button => button.Id == "gallery-rating-source-css");
                Label htmlSourceLabel = UiNode.EnumerateAllElements(root).OfType<Label>()
                    .Single(label => label.Id == "gallery-rating-source-html-label");
                Label xamlSourceLabel = UiNode.EnumerateAllElements(root).OfType<Label>()
                    .Single(label => label.Id == "gallery-rating-source-xaml-label");
                Label qtSourceLabel = UiNode.EnumerateAllElements(root).OfType<Label>()
                    .Single(label => label.Id == "gallery-rating-source-qt-label");
                Label csharpSourceLabel = UiNode.EnumerateAllElements(root).OfType<Label>()
                    .Single(label => label.Id == "gallery-rating-source-cs-label");
                Assert.That(cssSource.Classes.Contains("gallery-selection-hidden"), Is.True,
                    $"{backend} Rating keeps its original four setup tabs.");

                RgbaColor? RatingStripBackground()
                {
                    Assert.That(ratingStrip.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
                        out EffectiveStyle<RgbaColor?> background), Is.True,
                        $"{backend} the live Rating strip has no resolved background.");
                    return background.Value;
                }

                Assert.That(Read(sample, "CurrentThemeName"), Is.EqualTo("Gubb Dark"));
                Assert.That(RatingStripBackground(), Is.EqualTo(new RgbaColor(29, 48, 64, 255)),
                    $"{backend} the Rating strip uses its Gubb Dark colour.");
                themeSelect.SelectedIndex = 0;
                window.PaintWithOutcome();
                Assert.That(RatingStripBackground(), Is.EqualTo(new RgbaColor(243, 244, 246, 255)),
                    $"{backend} the Rating strip switches to its Gubb Light colour.");
                themeSelect.SelectedIndex = 1;
                window.PaintWithOutcome();
                Assert.That(RatingStripBackground(), Is.EqualTo(new RgbaColor(29, 48, 64, 255)),
                    $"{backend} the Rating strip returns to its Gubb Dark colour.");

                void AssertRatingEditor(bool focused, RgbColor frameColour)
                {
                    CapturedControl editor = capture.ControlFor(setupEditor);
                    TextEditorDrawing drawing = (TextEditorDrawing)(editor.Drawing
                        ?? throw new AssertionException($"{backend} the Rating source editor has no captured drawing."));
                    Assert.That(drawing.HasFocus, Is.EqualTo(focused));
                    Assert.That(drawing.FrameColor, Is.EqualTo(frameColour));

                    // The 7px corner sits outside a 1px border and 9px horizontal, 5px vertical padding.
                    Assert.That(editor.RoundedClip?.TopLeft, Is.EqualTo(new RoundedCornerRadii(6, 6)));
                    Assert.That(drawing.RoundedFrameContour?.TopLeft, Is.EqualTo(new RoundedCornerRadii(0, 1)));
                    Assert.That(drawing.FrameWidth, Is.Zero);
                    Assert.That(drawing.RoundedContentClip, Is.EqualTo(drawing.RoundedFrameContour));
                }

                AssertRatingEditor(focused: false, new RgbColor(82, 103, 119));

                LogicalBounds stripBounds = Bounds(ratingStrip);
                LogicalBounds ratingBounds = Bounds(rating);
                LogicalBounds ratingReadoutBounds = Bounds(ratingReadout);
                double leftStripPadding = ratingBounds.X - stripBounds.X;
                double rightStripPadding = stripBounds.Right - ratingReadoutBounds.Right;
                Assert.That(leftStripPadding, Is.EqualTo(14).Within(1));
                Assert.That(rightStripPadding, Is.EqualTo(14).Within(1));
                Assert.That(ratingStrip.TryGetEffectiveStyle(StyleProperties.BorderRadius,
                    out EffectiveStyle<double> stripRadius), Is.True);
                Assert.That(stripRadius.Value, Is.EqualTo(8));

                LogicalBounds themeLabelBounds = Bounds(themeLabel);
                LogicalBounds themeSelectBounds = Bounds(themeSelect);
                PreparedLabelDrawing themeLabelDrawing = (PreparedLabelDrawing)(capture.ControlFor(themeLabel).Drawing
                    ?? throw new AssertionException($"{backend} the Theme label has no prepared drawing."));
                Assert.That(Math.Abs((themeLabelBounds.Y + themeLabelDrawing.Layout.Height / 2) -
                    (themeSelectBounds.Y + themeSelectBounds.Height / 2)), Is.LessThanOrEqualTo(2),
                    $"{backend} the Theme label is vertically centred alongside the theme dropdown.");

                LogicalBounds titleBounds = Bounds(previewTitle);
                LogicalBounds introBounds = Bounds(ratingIntro);
                LogicalBounds setupEditorBounds = Bounds(setupEditor);
                LogicalBounds usageEditorBounds = Bounds(usageEditor);
                Assert.That(introBounds.X, Is.EqualTo(titleBounds.X));
                Assert.That(setupEditorBounds.X, Is.EqualTo(titleBounds.X));
                Assert.That(usageEditorBounds.X, Is.EqualTo(titleBounds.X));
                Assert.That(introBounds.Y - titleBounds.Bottom, Is.InRange(0, 8),
                    $"{backend} the description sits close beneath the preview title.");
                Assert.That(root.TryGetLayoutBounds(setupCaption, out LayoutBox setupCaptionLayout), Is.True);
                Assert.That(root.TryGetLayoutBounds(htmlSourceLabel, out LayoutBox htmlSourceLayout), Is.True);
                Assert.That(setupCaptionLayout.ContentBox.Y, Is.EqualTo(htmlSourceLayout.ContentBox.Y).Within(0.01),
                    $"{backend} Setup text aligns with the HTML tab text.");

                Assert.That(UiNode.EnumerateAllElements(root).OfType<Rating>().Single(), Is.SameAs(rating),
                    $"{backend} the preview keeps one live HTML Rating.");
                Assert.That((rating.Value, ratingReadout.Text), Is.EqualTo((3, "3 of 5")));
                Assert.That(root.TryGetLayoutBounds(rating, out LayoutBox compiledLayout), Is.True);
                Assert.That(root.TryGetLayoutBounds(ratingPage, out LayoutBox initialPageLayout), Is.True);
                Assert.That(initialPageLayout.BorderBox.Height, Is.GreaterThan(0));
                Assert.That(setupEditor.IsReadOnly, Is.True);
                Assert.That(usageEditor.IsReadOnly, Is.True);
                Assert.That(setupEditor.Text, Does.Contain("<gubb-rating"));
                Assert.That(setupEditor.TestingHighlightingProfile, Is.EqualTo("built-in"));
                Assert.That(setupEditor.TryGetTestingHighlightingForeground(
                    setupEditor.Text.IndexOf("<gubb-rating", StringComparison.Ordinal), out _), Is.True,
                    $"{backend} the HTML attribute receives syntax colouring.");
                Assert.That(usageEditor.Text, Does.Contain("ValueChanged"));
                Assert.That(usageEditor.Text, Does.Contain("UpdateRatingValue(rating.Value)"));
                Assert.That(usageEditor.TestingHighlightingProfile, Is.EqualTo("built-in"));
                void ResizeHeight(double newHeight)
                {
                    window.GetOpenNativeWindow<HostedTestNativeWindow>().SetHeight(newHeight);
                    window.OnGeometryChanged();
                    window.PaintWithOutcome();
                }

                void AssertButtonSetupGap(UiElement buttonLive, double windowHeight)
                {
                    double gap = Bounds(setupCaption).Y - Bounds(buttonLive).Bottom;
                    Assert.That(gap, Is.InRange(8, 12),
                        $"{backend} Button Setup is {gap:F1}px below the live preview at 1200x{windowHeight}; expected about 10px.");
                }

                List<int> ratingChanges = [];
                rating.ValueChanged += (_, args) => ratingChanges.Add(args.Value);

                CustomDrawImage[] RatingImages() => ((CustomControlDrawing)(capture.ControlFor(rating).Drawing
                    ?? throw new AssertionException($"{backend} Rating has no captured custom drawing.")))
                    .Commands.ToArray().OfType<CustomDrawImage>().ToArray();

                (double X, double Y) RatingStarPoint(int index)
                {
                    CustomDrawImage image = RatingImages()[index];
                    Assert.That(root.TryGetLayoutBounds(rating, out LayoutBox layout), Is.True);
                    return (layout.ContentBox.X + image.Bounds.X + image.Bounds.Width / 2,
                        layout.ContentBox.Y + image.Bounds.Y + image.Bounds.Height / 2);
                }

                CustomDrawImage[] committedImages = RatingImages();
                Assert.That(committedImages, Has.Length.EqualTo(5));
                Assert.That(committedImages.Take(3).All(image => ReferenceEquals(image.Image.Source, committedImages[0].Image.Source)), Is.True);
                Assert.That(committedImages.Skip(3).All(image => ReferenceEquals(image.Image.Source, committedImages[3].Image.Source)), Is.True);
                Assert.That(ReferenceEquals(committedImages[0].Image.Source, committedImages[3].Image.Source), Is.False);

                (double ratingX, double ratingY) fifthStar = RatingStarPoint(4);
                _ = AdmittedPoint(rating, fifthStar.ratingX, fifthStar.ratingY);
                MovePointer(fifthStar.ratingX, fifthStar.ratingY);
                window.PaintWithOutcome();
                CustomDrawImage[] previewImages = RatingImages();
                Assert.That(previewImages, Has.Length.EqualTo(5));
                Assert.That(previewImages.All(image => ReferenceEquals(image.Image.Source, committedImages[0].Image.Source)), Is.True,
                    $"{backend} hovering the fifth star must preview five filled stars.");
                Assert.That(rating.Value, Is.EqualTo(3), $"{backend} hover must not commit Rating.Value.");
                Assert.That(ratingReadout.Text, Is.EqualTo("3 of 5"));
                Assert.That(ratingChanges, Is.Empty);

                MovePointer(-10, -10);
                window.PaintWithOutcome();
                CustomDrawImage[] restoredImages = RatingImages();
                Assert.That(restoredImages.Select(image => image.Image.Source),
                    Is.EqualTo(committedImages.Select(image => image.Image.Source)),
                    $"{backend} leaving the Rating must restore the committed star drawing.");
                Assert.That(rating.Value, Is.EqualTo(3));

                _ = AdmittedPoint(rating, fifthStar.ratingX, fifthStar.ratingY);
                MovePointer(fifthStar.ratingX, fifthStar.ratingY);
                Assert.That(Press(fifthStar.ratingX, fifthStar.ratingY), Is.True,
                    $"{backend} pressing the fifth Rating star must start a pointer operation.");
                Assert.That(rating.Value, Is.EqualTo(3), $"{backend} pressing must not commit the preview.");
                Assert.That(ratingChanges, Is.Empty, $"{backend} pressing must not publish a rating change.");
                Release(fifthStar.ratingX, fifthStar.ratingY);
                window.PaintWithOutcome();
                Assert.That(rating.Value, Is.EqualTo(5));
                Assert.That(ratingReadout.Text, Is.EqualTo("5 of 5"));
                Assert.That(ratingChanges, Is.EqualTo(new[] { 5 }),
                    $"{backend} pointer release must publish one committed rating.");
                Assert.That(Coordinator().CurrentInputOwner, Is.EqualTo(ControlCoordinator.InputOwner.None));
                Assert.That(Coordinator().IsFocusedControlForOwner(rating), Is.True);
                Assert.That(Key(EditorKey.Left), Is.True, $"{backend} the focused Rating must handle Left.");
                window.PaintWithOutcome();
                Assert.That((rating.Value, ratingReadout.Text), Is.EqualTo((4, "4 of 5")));
                Assert.That(ratingChanges, Is.EqualTo(new[] { 5, 4 }));
                CustomDrawImage[] keyboardImages = RatingImages();
                Assert.That(keyboardImages.Take(4).All(image =>
                    ReferenceEquals(image.Image.Source, committedImages[0].Image.Source)), Is.True);
                Assert.That(ReferenceEquals(keyboardImages[4].Image.Source, committedImages[3].Image.Source), Is.True);

                ClickAt(xamlSourceLabel, Bounds(xamlSourceLabel).X + 8, Bounds(xamlSourceLabel).Y + 8);
                Assert.That(xamlSource.Group.SelectedButton, Is.SameAs(xamlSource));
                _ = Gubb.Xaml.XamlUiCompiler.Compile(setupEditor.Text,
                    "samples/Shared/CombinedThemes/Rating.xaml", includeSourceMap: false);
                Assert.That(setupEditor.Text, Does.Contain("<View"));
                Assert.That(setupEditor.Text, Does.Contain("<Rating x:Name=\"gallery-rating\""));
                Assert.That(setupEditor.Text, Does.Contain("<Label x:Name=\"gallery-rating-value\""));
                Assert.That(setupEditor.TryGetTestingHighlightingForeground(
                    setupEditor.Text.IndexOf("x:Name", StringComparison.Ordinal), out _), Is.True);

                ClickAt(qtSourceLabel, Bounds(qtSourceLabel).X + 8, Bounds(qtSourceLabel).Y + 8);
                Assert.That(qtSource.Group.SelectedButton, Is.SameAs(qtSource));
                Assert.That(setupEditor.TestingHighlightingProfile, Is.EqualTo("built-in"));
                Assert.That(setupEditor.TryGetTestingHighlightingForeground(
                    setupEditor.Text.IndexOf("GubbRating", StringComparison.Ordinal), out _), Is.True,
                    $"{backend} the Qt widget class receives markup syntax colouring.");
                Assert.That(setupEditor.Text, Does.Contain("<widget class=\"GubbRating\""));
                using var qtInput = new MemoryStream(Encoding.UTF8.GetBytes(setupEditor.Text));
                CompiledUiDescription qtDescription = Gubb.Qt.QtUiCompiler.Compile(qtInput, "Rating.ui", includeSourceMap: false);
                using var qtEncoded = new MemoryStream();
                CompiledUiCodec.Write(qtEncoded, qtDescription);
                qtEncoded.Position = 0;
                CompiledUiDescription qtRoundTrip = CompiledUiCodec.Read(qtEncoded);
                using var qtRoot = new UiRoot();
                using var qtPrepared = CompiledUiLoader.PrepareForRoot(qtRoot, qtRoundTrip,
                    new Dictionary<string, EventHandler>());
                qtRoot.AddChild(qtPrepared.Instance);
                qtRoot.SetStyleSheets([qtPrepared.StyleSheet]);
                Rating compiledQtRating = qtPrepared.Instance.Find<Rating>("gallery_rating")!;
                Label compiledQtReadout = qtPrepared.Instance.Find<Label>("gallery_rating_value")!;
                Assert.That((compiledQtRating.Maximum, compiledQtRating.Value, compiledQtReadout.Text),
                    Is.EqualTo((5, 3, "3 of 5")));
                Assert.That((rating.Value, ratingReadout.Text), Is.EqualTo((4, "4 of 5")),
                    $"{backend} switching Setup to Qt must retain the live HTML Rating.");

                ClickAt(csharpSourceLabel, Bounds(csharpSourceLabel).X + 8, Bounds(csharpSourceLabel).Y + 8);
                Assert.That(csharpSource.Group.SelectedButton, Is.SameAs(csharpSource));
                Assert.That(setupEditor.Text, Is.EqualTo("var rating = new Rating { Maximum = 5, Value = 3 };"));
                Assert.That(setupEditor.TryGetTestingHighlightingForeground(
                    setupEditor.Text.IndexOf("var", StringComparison.Ordinal), out var varForeground), Is.True);
                Assert.That(setupEditor.TryGetTestingHighlightingForeground(
                    setupEditor.Text.IndexOf("new", StringComparison.Ordinal), out var newForeground), Is.True);
                Assert.That(varForeground, Is.EqualTo(newForeground),
                    $"{backend} var uses the same C# keyword colour as new.");
                Assert.That(usageEditor.Text, Does.Contain("ValueChanged"),
                    $"{backend} switching Setup leaves the independent usage example in place.");
                Assert.That((rating.Value, ratingReadout.Text), Is.EqualTo((4, "4 of 5")),
                    $"{backend} source changes do not replace or reset the live Rating.");

                clipboardAvailable = true;
                string expectedCsharpSource = setupEditor.Text;
                string expectedUsageSource = usageEditor.Text;
                ClickAt(setupCopy, Bounds(setupCopy).X + 8, Bounds(setupCopy).Y + 8);
                Assert.That(copiedSources, Is.EqualTo(new[] { expectedCsharpSource }));
                Assert.That(setupStatus.Text, Is.EqualTo("Source copied. The live controls and values are unchanged."));
                ClickAt(usageCopy, Bounds(usageCopy).X + 8, Bounds(usageCopy).Y + 8);
                Assert.That(copiedSources, Is.EqualTo(new[] { expectedCsharpSource, expectedUsageSource }));
                Assert.That(usageStatus.Text, Is.EqualTo("Source copied. The live controls and values are unchanged."));

                Assert.That((rating.Value, ratingReadout.Text), Is.EqualTo((4, "4 of 5")));

                ClickAt(setupEditor, Bounds(setupEditor).X + 8, Bounds(setupEditor).Y + 8);
                AssertRatingEditor(focused: true, new RgbColor(240, 198, 170));
                clipboardAvailable = false;

                ClickAt(htmlSourceLabel, Bounds(htmlSourceLabel).X + 8, Bounds(htmlSourceLabel).Y + 8);
                Assert.That(htmlSource.Group.SelectedButton, Is.SameAs(htmlSource));
                Assert.That(setupEditor.Text, Does.Contain("<gubb-rating"));
                Assert.That((rating.Value, ratingReadout.Text), Is.EqualTo((4, "4 of 5")));

                SelectPage("binding");
                string bindingUsageSource = usageEditor.Text;
                Assert.That(bindingUsageSource, Does.Contain("Gubb.Notifications"));
                Assert.That(bindingUsageSource, Does.Contain("[GubbBindingsFor(typeof(GalleryBindingModel))]"));
                Assert.That(bindingUsageSource, Does.Contain("<GubbGenerateBindings>true</GubbGenerateBindings>"));
                Assert.That(bindingUsageSource, Does.Contain("GalleryBindingModel model"));
                Assert.That(bindingUsageSource, Does.Contain("[NotifyChanges]"));
                Assert.That(bindingUsageSource, Does.Contain("[Notify]"));
                Assert.That(bindingUsageSource, Does.Contain("[DependsOn(nameof(Text), nameof(Checked))]"));
                Assert.That(bindingUsageSource, Does.Contain("GalleryBindingModelBindings.Text"));
                Assert.That(bindingUsageSource, Does.Contain("GalleryBindingModelBindings.Checked"));
                Assert.That(bindingUsageSource, Does.Contain("GalleryBindingModelBindings.Readout"));
                clipboardAvailable = true;
                ClickAt(usageCopy, Bounds(usageCopy).X + 8, Bounds(usageCopy).Y + 8);
                Assert.That(copiedSources, Has.Count.EqualTo(3));
                Assert.That(copiedSources[2], Is.EqualTo(bindingUsageSource),
                    $"{backend} Copy submits the entire displayed Binding usage example.");
                Assert.That(usageStatus.Text, Is.EqualTo("Source copied. The live controls and values are unchanged."));
                clipboardAvailable = false;

                SelectPage("button");
                UiElement buttonPage = UiNode.EnumerateAllElements(root)
                    .Single(element => element.Id == "gallery-page-button");
                UiElement buttonLive = UiNode.EnumerateAllElements(buttonPage)
                    .Single(element => element.Classes.Contains("gallery-live"));
                double initialSetupHeight = root.TryGetLayoutBounds(setupEditor, out LayoutBox initialSetupLayout)
                    ? initialSetupLayout.ContentBox.Height
                    : throw new AssertionException($"{backend} Button Setup has no committed editor bounds at 800px.");
                double initialUsageHeight = root.TryGetLayoutBounds(usageEditor, out LayoutBox initialUsageLayout)
                    ? initialUsageLayout.ContentBox.Height
                    : throw new AssertionException($"{backend} Button Usage has no committed editor bounds at 800px.");

                ResizeHeight(1000);
                AssertButtonSetupGap(buttonLive, 1000);
                Assert.That(root.TryGetLayoutBounds(setupEditor, out LayoutBox grownSetupLayout), Is.True);
                Assert.That(root.TryGetLayoutBounds(usageEditor, out LayoutBox grownUsageLayout), Is.True);
                Assert.That(grownSetupLayout.ContentBox.Height, Is.EqualTo(initialSetupHeight + 100).Within(2),
                    $"{backend} Button Setup must gain about half of the 200px window growth.");
                Assert.That(grownUsageLayout.ContentBox.Height, Is.EqualTo(initialUsageHeight + 100).Within(2),
                    $"{backend} Button Usage must gain about half of the 200px window growth.");

                ResizeHeight(650);
                AssertButtonSetupGap(buttonLive, 650);
                Assert.That(root.TryGetLayoutBounds(sourceViewer, out LayoutBox shortSourceViewerLayout), Is.True);
                Assert.That(root.TryGetLayoutBounds(setupEditor, out LayoutBox shortSetupLayout), Is.True);
                Assert.That(root.TryGetLayoutBounds(usageEditor, out LayoutBox shortUsageLayout), Is.True);
                Assert.That(shortSetupLayout.ContentBox.Height, Is.LessThan(grownSetupLayout.ContentBox.Height));
                Assert.That(shortUsageLayout.ContentBox.Height, Is.LessThan(grownUsageLayout.ContentBox.Height));
                Assert.That(shortSetupLayout.ContentBox.Height, Is.GreaterThanOrEqualTo(52));
                Assert.That(shortUsageLayout.ContentBox.Height, Is.GreaterThanOrEqualTo(52));
                Assert.That(shortSetupLayout.BorderBox.Bottom, Is.LessThanOrEqualTo(shortSourceViewerLayout.ContentBox.Bottom + 1));
                Assert.That(shortUsageLayout.BorderBox.Bottom, Is.LessThanOrEqualTo(shortSourceViewerLayout.ContentBox.Bottom + 1));
                Assert.That(root.TryGetLayoutBounds(usageStatus, out LayoutBox shortUsageStatusLayout), Is.True);
                Assert.That(shortUsageStatusLayout.BorderBox.Bottom, Is.LessThanOrEqualTo(shortSourceViewerLayout.ContentBox.Bottom + 1));
                ClickAt(setupCopy, Bounds(setupCopy).X + 8, Bounds(setupCopy).Y + 8);
                Assert.That(setupStatus.Text, Is.EqualTo("Copy failed: Unavailable."));
                Assert.That(usageStatus.Text, Does.StartWith("Source:"));
                ClickAt(usageCopy, Bounds(usageCopy).X + 8, Bounds(usageCopy).Y + 8);
                Assert.That(usageStatus.Text, Is.EqualTo("Copy failed: Unavailable."));
                Assert.That(setupStatus.Text, Is.EqualTo("Copy failed: Unavailable."));
                Assert.That((rating.Value, ratingReadout.Text), Is.EqualTo((4, "4 of 5")));

                ResizeHeight(800);
                Assert.That((rating.Value, ratingReadout.Text), Is.EqualTo((4, "4 of 5")));

                SelectPage("text-box");
                TextBox combinedField = UiNode.EnumerateAllElements(root).OfType<TextBox>()
                    .Single(element => element.Id == "combined-field");
                string textBoxHtml = setupEditor.Text;
                Assert.That(textBoxHtml, Does.Contain("combined-field"),
                    $"{backend} selecting TextBox shows its own live markup in the shared source viewer.");
                Assert.That(usageEditor.Text, Does.Contain("GalleryControls"),
                    $"{backend} the TextBox usage shows the generated controls helper.");
                Assert.That(csharpSource.Classes.Contains("gallery-selection-hidden"), Is.False,
                    $"{backend} TextBox's C# setup is available in the shared source tabs.");
                LogicalBounds combinedFieldBounds = Bounds(combinedField);
                ClickAt(combinedField, combinedFieldBounds.X + 8, combinedFieldBounds.Y + 8);
                window.HandleInput(coordinator => coordinator.InputText("Draft"));
                window.PaintWithOutcome();
                Assert.That(combinedField.Text, Does.Contain("Draft"),
                    $"{backend} the visible TextBox accepts input before changing source tabs.");
                Label cssSourceLabel = UiNode.EnumerateAllElements(root).OfType<Label>()
                    .Single(label => label.Id == "gallery-rating-source-css-label");
                ClickAt(csharpSourceLabel, Bounds(csharpSourceLabel).X + 8, Bounds(csharpSourceLabel).Y + 8);
                Assert.That(setupEditor.Text, Is.Not.EqualTo(textBoxHtml));
                Assert.That(setupStatus.Text, Does.Contain("GalleryExamples.cs"));
                Assert.That(combinedField.Text, Does.Contain("Draft"),
                    $"{backend} switching the TextBox source leaves the live draft intact.");
                SelectPage("rating");
                Assert.That((rating.Value, ratingReadout.Text), Is.EqualTo((4, "4 of 5")),
                    $"{backend} switching previews and source files does not reset the live Rating.");

                SelectPage("segmented-choice");
                Assert.That(cssSource.Classes.Contains("gallery-selection-hidden"), Is.False,
                    $"{backend} the segmented choice exposes its authored CSS.");
                ClickAt(cssSourceLabel, Bounds(cssSourceLabel).X + 8, Bounds(cssSourceLabel).Y + 8);
                Assert.That(setupEditor.Text, Does.Contain(".gallery-segmented-choice"));
                Assert.That(setupEditor.TestingHighlightingProfile, Is.EqualTo("built-in"));
                Assert.That(setupEditor.TryGetTestingHighlightingForeground(
                    setupEditor.Text.IndexOf("display", StringComparison.Ordinal), out _), Is.True,
                    $"{backend} the authored CSS uses CSS syntax highlighting.");
                Assert.That(setupStatus.Text, Does.Contain("CustomCombined.html"));
                SelectPage("rating");
                Assert.That((rating.Value, ratingReadout.Text), Is.EqualTo((4, "4 of 5")),
                    $"{backend} viewing another control's CSS does not reset the live Rating.");

                rating.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(80));
                rating.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
                window.PaintWithOutcome();
                Assert.That(Bounds(ratingStrip).Width, Is.LessThan(stripBounds.Width),
                    $"{backend} the Rating strip shrinks around its narrower Rating.");
                CustomDrawImage[] narrowImages = RatingImages();
                Assert.That(narrowImages, Has.Length.EqualTo(5));
                Assert.That(narrowImages.All(image => image.Bounds.Right <= 80), Is.True);

                (double X, double Y) fourth = RatingStarPoint(3);
                (double X, double Y) fifth = RatingStarPoint(4);
                _ = AdmittedPoint(rating, fourth.X, fourth.Y);
                _ = AdmittedPoint(rating, fifth.X, fifth.Y);
                rating.Value = 3;
                window.PaintWithOutcome();
                MovePointer(fourth.X, fourth.Y);
                window.PaintWithOutcome();
                CustomDrawImage[] narrowPreview = RatingImages();
                Assert.That(narrowPreview.Take(4).All(image =>
                    ReferenceEquals(image.Image.Source, narrowImages[0].Image.Source)), Is.True);
                Assert.That(ReferenceEquals(narrowPreview[4].Image.Source, narrowImages[4].Image.Source), Is.True);
                Assert.That((rating.Value, ratingReadout.Text), Is.EqualTo((3, "3 of 5")));
                Assert.That(Press(fourth.X, fourth.Y), Is.True);
                Release(fifth.X, fifth.Y);
                window.PaintWithOutcome();
                Assert.That((rating.Value, ratingReadout.Text), Is.EqualTo((5, "5 of 5")));
                Assert.That(ratingChanges, Is.EqualTo(new[] { 5, 4, 3, 5 }));

                rating.Maximum = int.MaxValue;
                window.PaintWithOutcome();
                Assert.That(RatingImages(), Has.Length.LessThanOrEqualTo(80));
            }
            else if (controlCase == "RatingRelease")
            {
                SelectPage("rating");
                Rating rating = UiNode.EnumerateAllElements(root).OfType<Rating>()
                    .Single(control => control.Id == "gallery-rating");
                Label ratingReadout = UiNode.EnumerateAllElements(root).OfType<Label>()
                    .Single(label => label.Id == "gallery-rating-value");
                CustomDrawImage[] StarImages() => ((CustomControlDrawing)(capture.ControlFor(rating).Drawing
                    ?? throw new AssertionException($"{backend} Rating has no captured custom drawing.")))
                    .Commands.ToArray().OfType<CustomDrawImage>().ToArray();
                (double X, double Y) StarPoint(int index)
                {
                    CustomDrawImage image = StarImages()[index];
                    Assert.That(root.TryGetLayoutBounds(rating, out LayoutBox layout), Is.True);
                    return (layout.ContentBox.X + image.Bounds.X + image.Bounds.Width / 2,
                        layout.ContentBox.Y + image.Bounds.Y + image.Bounds.Height / 2);
                }

                List<int> values = [];
                int activated = 0;
                bool callbackSawPressed = true;
                bool callbackSawInputOwner = true;
                rating.ValueChanged += (_, args) =>
                {
                    values.Add(args.Value);
                    callbackSawPressed = rating.IsPressed;
                    callbackSawInputOwner = Coordinator().HasInputOwner;
                };
                rating.Activated += (_, _) => activated++;
                (double X, double Y) start = StarPoint(1);
                (double X, double Y) finish = StarPoint(4);
                _ = AdmittedPoint(rating, start.X, start.Y);
                _ = AdmittedPoint(rating, finish.X, finish.Y);
                MovePointer(start.X, start.Y);
                Assert.That(Press(start.X, start.Y), Is.True);
                Assert.That(rating.IsPressed, Is.True);
                Assert.That(Coordinator().HasInputOwner, Is.True);
                // PointerReleased receives the new hit directly; no PointerMoved is sent between these calls.
                Release(finish.X, finish.Y);
                window.PaintWithOutcome();
                Assert.That((rating.Value, ratingReadout.Text, activated), Is.EqualTo((5, "5 of 5", 1)));
                Assert.That(values, Is.EqualTo(new[] { 5 }),
                    $"{backend} release over the fifth star must commit and activate once.");
                Assert.That(callbackSawPressed, Is.False,
                    $"{backend} ValueChanged must run after the Rating's pressed state is cleared.");
                Assert.That(callbackSawInputOwner, Is.False,
                    $"{backend} ValueChanged must run after the pointer input owner is retired.");
                Assert.That(Coordinator().CurrentInputOwner, Is.EqualTo(ControlCoordinator.InputOwner.None));

                (double X, double Y) outsideStart = StarPoint(0);
                _ = AdmittedPoint(rating, outsideStart.X, outsideStart.Y);
                MovePointer(outsideStart.X, outsideStart.Y);
                Assert.That(Press(outsideStart.X, outsideStart.Y), Is.True);
                Release(-10, -10);
                window.PaintWithOutcome();
                Assert.That((rating.Value, ratingReadout.Text, activated), Is.EqualTo((5, "5 of 5", 1)));
                Assert.That(values, Is.EqualTo(new[] { 5 }),
                    $"{backend} releasing outside the Rating must not commit or activate.");

                MovePointer(outsideStart.X, outsideStart.Y);
                Assert.That(Press(outsideStart.X, outsideStart.Y), Is.True);
                Assert.That(rating.IsPressed, Is.True);
                window.HandleInput(coordinator => coordinator.CancelInputAndClearHover());
                window.PaintWithOutcome();
                Assert.That((rating.Value, ratingReadout.Text, activated), Is.EqualTo((5, "5 of 5", 1)));
                Assert.That(values, Is.EqualTo(new[] { 5 }),
                    $"{backend} cancelling an active Rating press must not commit or activate.");
                Assert.That(Coordinator().CurrentInputOwner, Is.EqualTo(ControlCoordinator.InputOwner.None));
            }

            else if (controlCase == "DataGrid")
            {
                SelectPage("data-grid");
                DataGrid grid = UiNode.EnumerateAllElements(root).OfType<DataGrid>()
                    .Single(control => control.Id == "gallery-grid");
                Assert.That(grid.RowCount, Is.EqualTo(3));
                Assert.That(grid.GetCellText(2, 0), Is.EqualTo("Input"));
                Assert.That(grid.GetCellText(2, 1), Is.EqualTo("Review"));

                Control stateCell = grid.GetFocusCellTarget(2, 1)
                    ?? throw new AssertionException($"{backend} the Input row's State cell has no target.");
                LogicalBounds stateCellBounds = Bounds(stateCell);
                double stateCellX = stateCellBounds.X + stateCellBounds.Width / 2;
                double stateCellY = stateCellBounds.Y + stateCellBounds.Height / 2;
                ClickAt(stateCell, stateCellX, stateCellY);
                ClickAt(stateCell, stateCellX, stateCellY);
                Assert.That(grid.SelectedCell, Is.EqualTo((2, 1)));

                Assert.That(grid.GetFocusCellEditor(2, 1), Is.Not.Null,
                    $"{backend} a double-click must create the State cell editor.");
                window.HandleInput(coordinator => coordinator.InputText("!"));
                window.PaintWithOutcome();
                string? firstDraft = grid.TestingDraftText;
                Assert.That(firstDraft, Is.Not.Null,
                    $"{backend} text input must create a DataGrid draft.");
                Assert.That(firstDraft, Is.Not.EqualTo("Review"));

                LogicalBounds gridBounds = Bounds(grid);
                double emptySpaceY = stateCellBounds.Bottom + 6;
                Assert.That(emptySpaceY, Is.LessThan(gridBounds.Bottom),
                    $"{backend} the DataGrid has no empty space below the Input row to click.");
                double emptySpaceX = stateCellBounds.X + stateCellBounds.Width - 3;
                MovePointer(emptySpaceX, emptySpaceY);
                _ = Press(emptySpaceX, emptySpaceY);
                Release(emptySpaceX, emptySpaceY);
                window.PaintWithOutcome();

                Assert.That(grid.HasPendingEdit, Is.True,
                    $"{backend} an empty-space click must leave the unresolved draft pending.");
                Assert.That(grid.TestingDraftText, Is.EqualTo(firstDraft));
                Assert.That(grid.GetCellText(2, 1), Is.EqualTo("Review"));

                Control workItemCell = grid.GetFocusCellTarget(2, 0)
                    ?? throw new AssertionException($"{backend} the Input row's Work item cell has no target.");
                LogicalBounds workItemBounds = Bounds(workItemCell);
                ClickAt(workItemCell, workItemBounds.X + workItemBounds.Width / 2,
                    workItemBounds.Y + workItemBounds.Height / 2);
                Assert.That(grid.HasPendingEdit, Is.False,
                    $"{backend} clicking another cell must cancel the pending draft by default.");
                Assert.That(grid.GetCellText(2, 1), Is.EqualTo("Review"));

                stateCell = grid.GetFocusCellTarget(2, 1)
                    ?? throw new AssertionException($"{backend} the State cell has no target after cancellation.");
                stateCellBounds = Bounds(stateCell);
                ClickAt(stateCell, stateCellBounds.X + stateCellBounds.Width / 2,
                    stateCellBounds.Y + stateCellBounds.Height / 2);
                ClickAt(stateCell, stateCellBounds.X + stateCellBounds.Width / 2,
                    stateCellBounds.Y + stateCellBounds.Height / 2);
                Assert.That(grid.GetFocusCellEditor(2, 1), Is.Not.Null,
                    $"{backend} the State cell must be editable again after cancellation.");
                window.HandleInput(coordinator => coordinator.InputText("?"));
                window.PaintWithOutcome();
                string? secondDraft = grid.TestingDraftText;
                Assert.That(secondDraft, Is.Not.Null);
                Assert.That(secondDraft, Is.Not.EqualTo("Review"));
                Assert.That(grid.TryCommitEdit(), Is.True,
                    $"{backend} the reopened State cell draft must commit through normal validation.");
                Assert.That(grid.HasPendingEdit, Is.False);
                Assert.That(grid.GetCellText(2, 1), Is.EqualTo(secondDraft));
            }

            // Drag the lower end to the upper end, then pull it apart again without crossing.
            else if (controlCase == "RangeSlider")
            {
                SelectPage("range-slider");
                RangeSlider range = UiNode.EnumerateAllElements(root).OfType<RangeSlider>()
                    .Single(control => control.Id == "gallery-range-slider");
                Label rangeReadout = UiNode.EnumerateAllElements(root).OfType<Label>()
                    .Single(label => label.Id == "gallery-range-slider-readout");
                List<(int Lower, int Upper)> rangeChanges = [];
                range.SelectionChanged += (_, args) => rangeChanges.Add((args.LowerValue, args.UpperValue));
                Assert.That((range.LowerValue, range.UpperValue, rangeReadout.Text), Is.EqualTo((20, 80, "20–80")));

                (double X, double Y) RangePoint(int value)
                {
                    RangeSliderDrawing drawing = (RangeSliderDrawing)(capture.ControlFor(range).Drawing
                        ?? throw new AssertionException($"{backend} RangeSlider has no captured drawing."));
                    LogicalBounds bounds = Bounds(range);
                    double x = bounds.X + SliderTrackGeometry.ThumbCentre(value, range.Minimum, range.Maximum,
                        bounds.Width, drawing.ThumbSize);
                    return (x, bounds.Y + bounds.Height / 2);
                }

                void DragRange(int from, int to)
                {
                    (double X, double Y) start = RangePoint(from);
                    (double X, double Y) finish = RangePoint(to);
                    _ = AdmittedPoint(range, start.X, start.Y);
                    _ = AdmittedPoint(range, finish.X, finish.Y);
                    MovePointer(start.X, start.Y);
                    Assert.That(Press(start.X, start.Y), Is.True, $"{backend} the RangeSlider press was refused.");
                    MovePointer(finish.X, finish.Y);
                    Release(finish.X, finish.Y);
                    window.PaintWithOutcome();
                }

                DragRange(20, 80);
                Assert.That((range.LowerValue, range.UpperValue, rangeReadout.Text), Is.EqualTo((80, 80, "80–80")));
                Assert.That(Coordinator().CurrentInputOwner, Is.EqualTo(ControlCoordinator.InputOwner.None),
                    $"{backend} releasing the RangeSlider pointer must retire its input owner.");
                Assert.That(rangeChanges, Is.EqualTo(new[] { (80, 80) }),
                    $"{backend} meeting the two endpoints must publish one ordered pair.");
                DragRange(80, 60);
                Assert.That((range.LowerValue, range.UpperValue, rangeReadout.Text), Is.EqualTo((60, 80, "60–80")));
                Assert.That(Coordinator().CurrentInputOwner, Is.EqualTo(ControlCoordinator.InputOwner.None),
                    $"{backend} releasing the RangeSlider pointer must retire its input owner.");
                Assert.That(rangeChanges, Is.EqualTo(new[] { (80, 80), (60, 80) }),
                    $"{backend} pulling the lower endpoint apart must publish one pair without crossing.");

                bool rangeFocused = false;
                window.HandleInput(coordinator =>
                {
                    coordinator.SetKeyboardFocus(true);
                    rangeFocused = coordinator.SetKeyboardTarget(range);
                });
                Assert.That(rangeFocused, Is.True, $"{backend} the RangeSlider must accept keyboard focus.");
                Assert.That(Key(EditorKey.Up), Is.True, $"{backend} Up must select the upper endpoint.");
                Assert.That(Key(EditorKey.Right), Is.True, $"{backend} Right must adjust the selected upper endpoint.");
                window.PaintWithOutcome();
                Assert.That((range.LowerValue, range.UpperValue, rangeReadout.Text), Is.EqualTo((60, 81, "60–81")));
                Assert.That(Key(EditorKey.Down), Is.True, $"{backend} Down must select the lower endpoint.");
                Assert.That(Key(EditorKey.Right), Is.True, $"{backend} Right must adjust the selected lower endpoint.");
                window.PaintWithOutcome();
                Assert.That((range.LowerValue, range.UpperValue, rangeReadout.Text), Is.EqualTo((61, 81, "61–81")));
                Assert.That(rangeChanges, Is.EqualTo(new[] { (80, 80), (60, 80), (60, 81), (61, 81) }),
                    $"{backend} each changed range must publish one pair; endpoint selection alone publishes none.");

                bool changedSteps = false;
                EventHandler<RangeSliderSelectionChangedEventArgs> updateSteps = (_, _) =>
                {
                    if (changedSteps) return;
                    changedSteps = true;
                    range.SmallChange = 2;
                    range.LargeChange = 12;
                };
                range.SelectionChanged += updateSteps;
                (double X, double Y) start = RangePoint(61);
                (double X, double Y) firstMove = RangePoint(50);
                (double X, double Y) release = RangePoint(40);
                _ = AdmittedPoint(range, start.X, start.Y);
                MovePointer(start.X, start.Y);
                Assert.That(Press(start.X, start.Y), Is.True,
                    $"{backend} the lower RangeSlider thumb press was refused.");
                MovePointer(firstMove.X, firstMove.Y);
                Assert.That(changedSteps, Is.True,
                    $"{backend} the first selection notification must update the keyboard steps.");
                MovePointer(release.X, release.Y);
                Release(release.X, release.Y);
                window.PaintWithOutcome();
                range.SelectionChanged -= updateSteps;
                Assert.That((range.LowerValue, range.UpperValue), Is.EqualTo((40, 81)),
                    $"{backend} changing only keyboard steps during a drag must preserve the grabbed lower end through release.");
                Assert.That(Coordinator().CurrentInputOwner, Is.EqualTo(ControlCoordinator.InputOwner.None));
                Assert.That(Key(EditorKey.Right), Is.True);
                Assert.That(Key(EditorKey.PageUp), Is.True);
                window.PaintWithOutcome();
                Assert.That((range.LowerValue, range.UpperValue), Is.EqualTo((54, 81)),
                    $"{backend} the next arrow and Page keys must use the updated increments.");
            }

            // The primary face is a Save action. The private arrow opens its own menu and returns focus.
            else if (controlCase == "SplitButton")
            {
                SelectPage("split-button");
                SplitButton split = UiNode.EnumerateAllElements(root).OfType<SplitButton>()
                    .Single(control => control.Id == "gallery-split-save");
                Assert.That(split.PrimaryButton.Id, Is.Null,
                    $"{backend} an ordinary Gallery launch must not name the private SplitButton primary part for UiPilot.");
                Assert.That(split.ArrowButton.Id, Is.Null,
                    $"{backend} an ordinary Gallery launch must not name the private SplitButton arrow part for UiPilot.");
                Label splitReadout = UiNode.EnumerateAllElements(root).OfType<Label>()
                    .Single(label => label.Id == "gallery-split-status");
                Label splitCommandCount = UiNode.EnumerateAllElements(root).OfType<Label>()
                    .Single(label => label.Id == "gallery-split-command-count");
                int splitClicks = 0;
                split.Click += (_, _) => splitClicks++;
                splitMenu = (IDisposable)(sample.GetType().GetMethod("RegisterSplitButtonMenu",
                    BindingFlags.Instance | BindingFlags.NonPublic)?.Invoke(sample, [window])
                    ?? throw new AssertionException($"{backend} the Gallery did not register its SplitButton menu provider."));
                window.PaintWithOutcome();
                Assert.That(splitReadout.Text, Is.EqualTo("No command run"));
                LogicalBounds splitSurfaceBounds = Bounds(split.Parent!);
                LogicalBounds splitBounds = Bounds(split);
                Assert.That(root.TryGetLayoutBounds(split.Parent!, out LayoutBox splitSurfaceLayout), Is.True);
                Assert.That(splitSurfaceLayout.ContentBox.X - splitSurfaceBounds.X, Is.EqualTo(14).Within(1));
                Assert.That(splitSurfaceBounds.Right - splitSurfaceLayout.ContentBox.Right, Is.EqualTo(14).Within(1));
                LogicalBounds splitReadoutBounds = Bounds(splitReadout);
                LogicalBounds splitCommandCountBounds = Bounds(splitCommandCount);
                Assert.That(splitReadoutBounds.Y - splitBounds.Bottom, Is.EqualTo(4).Within(1));
                Assert.That(splitCommandCountBounds.Y, Is.EqualTo(splitReadoutBounds.Y).Within(1));
                Assert.That(splitCommandCountBounds.X - splitReadoutBounds.Right, Is.EqualTo(8).Within(1));
                double readoutsWidth = splitCommandCountBounds.Right - splitReadoutBounds.X;
                Assert.That(splitSurfaceLayout.ContentBox.Width,
                    Is.EqualTo(Math.Max(splitBounds.Width, readoutsWidth)).Within(1),
                    $"{backend} the SplitButton surface must fit its wider content plus normal padding.");
                AssertBoundsContained(splitBounds, splitSurfaceLayout.ContentBox, $"{backend} SplitButton");
                AssertBoundsContained(splitReadoutBounds, splitSurfaceLayout.ContentBox, $"{backend} SplitButton status");
                AssertBoundsContained(splitCommandCountBounds, splitSurfaceLayout.ContentBox, $"{backend} SplitButton count");

                LogicalBounds primaryBounds = Bounds(split.PrimaryButton);
                (double X, double Y) primaryPoint = AdmittedPoint(split.PrimaryButton,
                    primaryBounds.X + primaryBounds.Width / 2, primaryBounds.Y + primaryBounds.Height / 2);
                ClickAt(split.PrimaryButton, primaryPoint.X, primaryPoint.Y);
                Assert.That((splitClicks, splitReadout.Text), Is.EqualTo((1, "Save")),
                    $"{backend} clicking the main face must invoke Save once without opening a menu action.");
                Assert.That(Coordinator().IsFocusedControlForOwner(split.PrimaryButton), Is.True,
                    $"{backend} the primary face is the physical keyboard target of the SplitButton.");

                (double X, double Y) ArrowPoint()
                {
                    window.PaintWithOutcome();
                    LogicalBounds arrowBounds = Bounds(split.ArrowButton);
                    return AdmittedPoint(split.ArrowButton, arrowBounds.X + arrowBounds.Width / 2,
                        arrowBounds.Y + arrowBounds.Height / 2);
                }

                void OpenArrowMenu()
                {
                    (double X, double Y) arrow = ArrowPoint();
                    ClickAt(split.ArrowButton, arrow.X, arrow.Y);
                    window.CompleteMenuBarInput();
                    Assert.That(splitClicks, Is.EqualTo(1), $"{backend} opening the arrow menu must not invoke the Save face.");
                }

                OpenArrowMenu();
                Assert.That(window.RouteMenuKey(MenuKeyInput.Escape, repeat: false), Is.True,
                    $"{backend} Escape must dismiss the arrow menu.");
                Assert.That(splitReadout.Text, Is.EqualTo("Save"));
                Assert.That(Coordinator().IsFocusedControlForOwner(split.PrimaryButton), Is.True,
                    $"{backend} dismissing the arrow menu returns focus to the primary face.");

                OpenArrowMenu();
                Assert.That(window.RouteMenuKey(MenuKeyInput.Enter, repeat: false), Is.True);
                Assert.That(window.ConsumeMenuBarEnterRelease(characterFollows: false), Is.True,
                    $"{backend} managed Enter delivery must retire its menu release debt.");
                Assert.That((splitClicks, splitReadout.Text), Is.EqualTo((1, "Save As")));
                Assert.That(Coordinator().IsFocusedControlForOwner(split.PrimaryButton), Is.True,
                    $"{backend} completing Save As returns focus to the primary face.");

                OpenArrowMenu();
                Assert.That(window.RouteMenuKey(MenuKeyInput.Down, repeat: false), Is.True);
                Assert.That(window.RouteMenuKey(MenuKeyInput.Enter, repeat: false), Is.True);
                Assert.That(window.ConsumeMenuBarEnterRelease(characterFollows: false), Is.True,
                    $"{backend} managed Enter delivery must retire its menu release debt.");
                Assert.That((splitClicks, splitReadout.Text), Is.EqualTo((1, "Save All")));
                Assert.That(Coordinator().IsFocusedControlForOwner(split.PrimaryButton), Is.True,
                    $"{backend} completing Save All returns focus to the primary face.");

                Assert.That(window.RoutePopupKey(PopupKey.Down, repeat: false, UiKeyModifiers.None), Is.True,
                    $"{backend} Down on the focused primary face must open the registered menu.");
                Assert.That(splitReadout.Text, Is.EqualTo("Save All"),
                    $"{backend} opening the menu from the keyboard must not invoke Save.");
                Assert.That(splitClicks, Is.EqualTo(1));
                Assert.That(window.RouteMenuKey(MenuKeyInput.Escape, repeat: false), Is.True);
                Assert.That(Coordinator().IsFocusedControlForOwner(split.PrimaryButton), Is.True);

                // This managed route checks modifier-aware dispatch; Win32 WM_SYSKEYDOWN remains a separate native check.
                Assert.That(window.RoutePopupKey(PopupKey.Down, repeat: false, UiKeyModifiers.Alt), Is.True,
                    $"{backend} Alt+Down on the focused primary face must open the registered menu.");
                Assert.That(splitReadout.Text, Is.EqualTo("Save All"),
                    $"{backend} Alt+Down must open the menu without invoking Save.");
                Assert.That(splitClicks, Is.EqualTo(1));
                Assert.That(window.RouteMenuKey(MenuKeyInput.Enter, repeat: false), Is.True);
                Assert.That(window.ConsumeMenuBarEnterRelease(characterFollows: false), Is.True,
                    $"{backend} managed Enter delivery must retire its menu release debt.");
                Assert.That((splitClicks, splitReadout.Text), Is.EqualTo((1, "Save As")));
                Assert.That(Coordinator().IsFocusedControlForOwner(split.PrimaryButton), Is.True);

                sample.GetType().GetMethod("SetSplitButtonUiPilotIds", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(sample, null);
                Assert.That((split.PrimaryButton.Id, split.ArrowButton.Id),
                    Is.EqualTo(("gallery-split-primary", "gallery-split-arrow")),
                    $"{backend} the opted-in Gallery UiPilot setup names both real SplitButton actions.");
            }

            // Clicking the padded Label selects its associated radio; arrows move within that group.
            else if (controlCase == "SegmentedChoice")
            {
                SelectPage("segmented-choice");
                RadioButton day = UiNode.EnumerateAllElements(root).OfType<RadioButton>()
                    .Single(control => control.Id == "gallery-segment-day");
                RadioButton week = UiNode.EnumerateAllElements(root).OfType<RadioButton>()
                    .Single(control => control.Id == "gallery-segment-week");
                RadioButton month = UiNode.EnumerateAllElements(root).OfType<RadioButton>()
                    .Single(control => control.Id == "gallery-segment-month");
                RadioButton disabled = UiNode.EnumerateAllElements(root).OfType<RadioButton>()
                    .Single(control => control.Id == "gallery-segment-unavailable");
                Label periodReadout = UiNode.EnumerateAllElements(root).OfType<Label>()
                    .Single(label => label.Id == "gallery-segment-readout");
                List<(string? Old, string? New)> periodChanges = [];
                week.Group.SelectionChanged += (_, args) => periodChanges.Add((args.OldButton?.Id, args.NewButton?.Id));
                Assert.That(ReferenceEquals(week.Group.SelectedButton, week), Is.True);
                Assert.That(periodReadout.Text, Is.EqualTo("Period: Week"));

                Label dayLabel = UiNode.EnumerateAllElements(root).OfType<Label>()
                    .Single(label => label.Id == "gallery-segment-day-label");
                LogicalBounds dayLabelBounds = Bounds(dayLabel);
                double paddedX = dayLabelBounds.X + 5;
                double paddedY = dayLabelBounds.Y + dayLabelBounds.Height / 2;
                _ = AdmittedPoint(dayLabel, paddedX, paddedY);
                ClickAt(dayLabel, paddedX, paddedY);
                Assert.That((day.Group.SelectedButton, day.IsChecked, week.IsChecked, month.IsChecked, periodReadout.Text),
                    Is.EqualTo(((RadioButton?)day, true, false, false, "Period: Day")),
                    $"{backend} clicking the Label's padded face selects only its associated radio.");
                Assert.That(Coordinator().IsFocusedControlForOwner(day), Is.True,
                    $"{backend} clicking the associated Label focuses its radio.");
                Assert.That(Key(EditorKey.Right), Is.True, $"{backend} Right must advance the focused radio group.");
                window.PaintWithOutcome();
                Assert.That((day.IsChecked, week.IsChecked, month.IsChecked, periodReadout.Text),
                    Is.EqualTo((false, true, false, "Period: Week")));
                Assert.That(periodChanges, Is.EqualTo(new[] { ((string?)"gallery-segment-week", (string?)"gallery-segment-day"),
                    ("gallery-segment-day", "gallery-segment-week") }));

                Label monthLabel = UiNode.EnumerateAllElements(root).OfType<Label>()
                    .Single(label => label.Id == "gallery-segment-month-label");
                LogicalBounds monthBounds = Bounds(monthLabel);
                ClickAt(monthLabel, monthBounds.X + monthBounds.Width / 2, monthBounds.Y + monthBounds.Height / 2);
                Assert.That((day.IsChecked, week.IsChecked, month.IsChecked, periodReadout.Text),
                    Is.EqualTo((false, false, true, "Period: Month")));
                Assert.That(periodChanges, Has.Count.EqualTo(3));

                Label disabledLabel = UiNode.EnumerateAllElements(root).OfType<Label>()
                    .Single(label => label.Id == "gallery-segment-unavailable-label");
                LogicalBounds disabledBounds = Bounds(disabledLabel);
                double disabledX = disabledBounds.X + 5;
                double disabledY = disabledBounds.Y + disabledBounds.Height / 2;
                _ = AdmittedPoint(disabledLabel, disabledX, disabledY);
                MovePointer(disabledX, disabledY);
                _ = Press(disabledX, disabledY);
                Release(disabledX, disabledY);
                window.PaintWithOutcome();
                Assert.That(disabled.Group.SelectedButton, Is.Null,
                    $"{backend} clicking a disabled choice's padded Label must not select its radio.");
                Assert.That((month.IsChecked, periodReadout.Text), Is.EqualTo((true, "Period: Month")));
                Assert.That(periodChanges, Has.Count.EqualTo(3),
                    $"{backend} the disabled choice must not publish a selection change.");
            }
            else
                Assert.Fail($"Unknown combined-theme control selector '{controlCase}'.");
        }
        finally
        {
            splitMenu?.Dispose();
            if (window is { State: UiWindowState.Open }) window.RequestClose();
            foreach (IDisposable attachment in attachments) attachment.Dispose();
            window?.Dispose();
            context.Dispose();
            if (sample is IDisposable disposable) disposable.Dispose();
            if (!root.IsDisposed) root.Dispose();
        }
    }

    [TestCase("Win32")]
    [TestCase("Wayland")]
    public void Combined_themes_host_routes_gallery_wheel_through_visible_text_controls(string backend)
    {
        object sample = CreateSample(SampleAssembly(backend), "CombinedThemesFormSample");
        UiRoot root = (UiRoot)Get(sample, "Root");
        TreeView tree = UiNode.EnumerateAllElements(root).OfType<TreeView>().Single(view => view.Id == "gallery-control-tree");
        var capture = new CapturedFrameReceipt();
        // Leave the source pane and a hit-testable preview while preserving content overflow.
        var context = new UiContext(new HostedTestNativeContext(1200, 480,
                backend == "Win32" ? UiNativeTargetKind.Win32 : UiNativeTargetKind.Wayland),
            new UiRendering(new HostedTestRenderFactory(capture)), new UiContextOptions(UiExitMode.Explicit));
        UiWindow? window = null;
        var attachments = new List<IDisposable>();
        try
        {
            window = context.OpenWindow(UiContent.Automatic(root), new UiWindowOptions(
                $"Combined themes wheel acceptance {backend}", 1200, 480, Frame: UiFrameMode.GubbDrawn));
            AttachSample(sample, window, attachments);
            window.SetFrameThemeStyleSheets([SuppliedThemes.GubbDark]);
            window.PaintWithOutcome();

            ScrollPanel galleryScroll = UiNode.EnumerateAllElements(root).OfType<ScrollPanel>()
                .Single(panel => panel.Id == "combined-scroll-panel");
            LogicalBounds VisiblePoint(UiElement target, string description)
            {
                Assert.That(root.TryGetLayoutBounds(target, out LayoutBox targetBox), Is.True,
                    $"{backend} {description} has no committed bounds.");
                Assert.That(root.TryGetLayoutBounds(galleryScroll.Viewport, out LayoutBox viewportBox), Is.True,
                    $"{backend} the Gallery viewport has no committed bounds.");
                LogicalBounds bounds = targetBox.BorderBox;
                LogicalBounds viewportBounds = viewportBox.BorderBox;
                double left = Math.Max(bounds.X, viewportBounds.X);
                double top = Math.Max(bounds.Y, viewportBounds.Y);
                double right = Math.Min(bounds.X + bounds.Width, viewportBounds.X + viewportBounds.Width);
                double bottom = Math.Min(bounds.Y + bounds.Height, viewportBounds.Y + viewportBounds.Height);
                Assert.That(right, Is.GreaterThan(left), $"{backend} {description} is outside the Gallery viewport's clipped visible region.");
                Assert.That(bottom, Is.GreaterThan(top), $"{backend} {description} is outside the Gallery viewport's clipped visible region.");
                return new LogicalBounds((left + right) / 2, (top + bottom) / 2, 0, 0);
            }

            void WheelAt(UiElement target, string description)
            {
                LogicalBounds point = VisiblePoint(target, description);
                double before = galleryScroll.Viewport.Offset;
                Assert.That(galleryScroll.Viewport.Extent - galleryScroll.Viewport.ViewportHeight - before, Is.GreaterThan(0),
                    $"{backend} the Gallery viewport has no remaining scroll range at {description}.");
                Assert.That(window.Coordinator!.TryGetActualElementHitPlacement(point.X, point.Y,
                    out UiElement? actualHit, out LogicalBounds hitBounds, out LogicalBounds hitClip, out _, completedLayoutOnly: true), Is.True,
                    $"{backend} the selected {description} point is not an admitted hit in the completed layout.");
                Assert.That(actualHit, Is.SameAs(target), $"{backend} the selected {description} point hit a different element.");
                Assert.That(hitBounds.Contains(point.X, point.Y) && hitClip.Contains(point.X, point.Y), Is.True,
                    $"{backend} the selected {description} hit is outside its committed clip.");
                window.HandleInput(coordinator => coordinator.PointerWheel(point.X, point.Y, 0, -1));
                window.PaintWithOutcome();
                Assert.That(galleryScroll.Viewport.Offset, Is.GreaterThan(before),
                    $"{backend} a wheel over visible {description} did not scroll the overflowing Gallery viewport.");
            }

            tree.SelectedNode = tree.FindNode("text-box");
            window.PaintWithOutcome();
            TextBox combinedField = UiNode.EnumerateAllElements(root).OfType<TextBox>().Single(element => element.Id == "combined-field");
            WheelAt(combinedField, "combined-field");

            galleryScroll.Viewport.ScrollTo(0);
            tree.SelectedNode = tree.FindNode("text-editor");
            window.PaintWithOutcome();
            TextEditor mainEditor = UiNode.EnumerateAllElements(root).OfType<TextEditor>().Single(element => element.Id == "main_editor");
            Assert.That(root.TryGetLayoutBounds(mainEditor, out LayoutBox editorBox), Is.True);
            Assert.That(mainEditor.AccessibilityGeometry, Is.Not.Null);
            double editorMaximum = Math.Max(0, mainEditor.AccessibilityGeometry!.ContentHeight - mainEditor.TextViewportHeight(editorBox.BorderBox));
            Assert.That(mainEditor.AccessibilityVerticalScroll, Is.EqualTo(editorMaximum),
                $"{backend} main_editor must be at its actual internal downward scroll limit before wheel input.");
            double editorOffsetAtLimit = mainEditor.AccessibilityVerticalScroll;
            WheelAt(mainEditor, "main_editor");
            Assert.That(mainEditor.AccessibilityVerticalScroll, Is.EqualTo(editorOffsetAtLimit),
                $"{backend} a wheel at main_editor's downward limit changed the editor's own scroll position.");
        }
        finally
        {
            if (window is { State: UiWindowState.Open }) window.RequestClose();
            foreach (IDisposable attachment in attachments) attachment.Dispose();
            window?.Dispose();
            context.Dispose();
            if (sample is IDisposable disposable) disposable.Dispose();
            if (!root.IsDisposed) root.Dispose();
        }
    }

    [Test]
    public void Hosted_rich_text_replaces_scrolled_runs_and_reflows_at_new_width()
    {
        string firstLongRun = "LONG-START " + string.Join(' ', Enumerable.Range(0, 32).Select(index => $"first-{index:D2}"));
        string secondLongRun = string.Join(' ', Enumerable.Range(32, 32).Select(index => $"second-{index:D2}")) + " LONG-END";
        var view = new RichTextView(
        [
            new RichTextRun(firstLongRun, new RgbColor(105, 190, 255)),
            new RichTextRun(secondLongRun, new RgbColor(255, 195, 95))
        ]);
        view.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        view.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(480));
        view.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(200));
        view.LocalStyle.Set(StyleProperties.FontSize, 16);
        var root = new UiRoot();
        root.AddChild(view);
        var capture = new CapturedFrameReceipt();
        var context = new UiContext(new HostedTestNativeContext(600, 320, UiNativeTargetKind.Win32),
            new UiRendering(new HostedTestRenderFactory(capture)), new UiContextOptions(UiExitMode.Explicit));
        UiWindow? window = null;
        try
        {
            window = context.OpenWindow(UiContent.Automatic(root), new UiWindowOptions(
                "Hosted rich text replacement", 600, 320, Frame: UiFrameMode.GubbDrawn));
            window.PaintWithOutcome();

            ScrollViewport viewport = UiNode.EnumerateAllElements(view).OfType<ScrollViewport>().Single();
            Assert.That(viewport.MaximumScrollOffsetY, Is.GreaterThan(0),
                "The long formatted runs must extend below the viewport.");
            Assert.That(capture.VisibleText, Does.Contain("LONG-START"));

            Assert.That(root.TryGetLayoutBounds(viewport, out LayoutBox viewportLayout), Is.True);
            double hitX = viewportLayout.BorderBox.X + 12;
            double hitY = viewportLayout.BorderBox.Y + 12;
            Assert.That(window.Coordinator!.TryGetActualElementHitPlacement(hitX, hitY,
                out UiElement? hit, out LogicalBounds hitBounds, out LogicalBounds hitClip, out _,
                completedLayoutOnly: true), Is.True,
                "Visible rich text must admit its current retained hit target.");
            var viewElements = new HashSet<UiElement>(UiNode.EnumerateAllElements(view), ReferenceEqualityComparer.Instance);
            Assert.That(viewElements.Contains(hit!), Is.True);
            Assert.That(hitBounds.Contains(hitX, hitY) && hitClip.Contains(hitX, hitY), Is.True);

            double initialOffset = viewport.Offset;
            window.HandleInput(coordinator => coordinator.PointerWheel(hitX, hitY, 0, -1));
            window.PaintWithOutcome();
            Assert.That(viewport.Offset, Is.GreaterThan(initialOffset),
                "Wheel input over visible rich text must move its paragraph viewport.");

            viewport.ScrollTo(double.MaxValue);
            window.PaintWithOutcome();
            Assert.That(viewport.Offset, Is.EqualTo(viewport.MaximumScrollOffsetY),
                "The long paragraph scroll offset must clamp to its completed range.");

            view.SetRuns([new RichTextRun("CURRENT SHORT"), new RichTextRun(" replacement")]);
            window.PaintWithOutcome();
            Assert.That(view.Runs.Select(run => run.Text), Is.EqualTo(new[] { "CURRENT SHORT", " replacement" }));
            AssertReplacementDrawn();
            Assert.That(viewport.MaximumScrollOffsetY, Is.Zero);
            Assert.That(viewport.Offset, Is.Zero,
                "Replacing the scrolled paragraph with short runs must clamp its old offset.");

            view.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(240));
            window.PaintWithOutcome();
            Assert.That(root.TryGetLayoutBounds(view, out LayoutBox narrowLayout), Is.True);
            Assert.That(narrowLayout.BorderBox.Width, Is.EqualTo(240));
            AssertReplacementDrawn();

            view.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(480));
            window.PaintWithOutcome();
            Assert.That(root.TryGetLayoutBounds(view, out LayoutBox restoredLayout), Is.True);
            Assert.That(restoredLayout.BorderBox.Width, Is.EqualTo(480));
            AssertReplacementDrawn();

            Assert.That(root.TryGetLayoutBounds(viewport, out LayoutBox restoredViewport), Is.True);
            hitX = restoredViewport.BorderBox.X + 12;
            hitY = restoredViewport.BorderBox.Y + 12;
            Assert.That(window.Coordinator!.TryGetActualElementHitPlacement(hitX, hitY,
                out UiElement? restoredHit, out LogicalBounds restoredHitBounds, out LogicalBounds restoredHitClip,
                out _, completedLayoutOnly: true), Is.True);
            Assert.That(restoredHit, Is.Not.Null);
            // Inline runs share a paragraph drawing, but input targets the run under the pointer.
            string hitText = string.Concat(restoredHit!.Children.OfType<UiText>().Select(text => text.Text));
            Assert.That(hitText, Is.EqualTo("CURRENT SHORT"),
                "The pointer at the paragraph start must hit the first replacement run.");
            Assert.That(restoredHitBounds.Contains(hitX, hitY) && restoredHitClip.Contains(hitX, hitY), Is.True);

            void AssertReplacementDrawn()
            {
                Assert.That(capture.VisibleText, Does.Contain("CURRENT SHORT"));
                Assert.That(capture.VisibleText, Does.Contain("replacement"));
                Assert.That(capture.VisibleText, Does.Not.Contain("LONG-START"));
                Assert.That(capture.VisibleText, Does.Not.Contain("LONG-END"));
            }
        }
        finally
        {
            if (window is { State: UiWindowState.Open }) window.RequestClose();
            window?.Dispose();
            context.Dispose();
            if (!root.IsDisposed) root.Dispose();
        }
    }

    [Test]
    public void Combined_themes_gallery_placeholder_reset_changes_drawing_without_changing_text()
    {
        object sample = CreateSample(SampleAssembly("Win32"), "CombinedThemesFormSample");
        UiRoot root = (UiRoot)Get(sample, "Root");
        TextBox search = UiNode.EnumerateAllElements(root).OfType<TextBox>()
            .Single(element => element.Id == "gallery-control-search");
        StyleSheet[] retainedGallerySheets = root.StyleSheets.ToArray();
        var capture = new CapturedFrameReceipt();
        var context = new UiContext(new HostedTestNativeContext(1200, 800, UiNativeTargetKind.Win32),
            new UiRendering(new HostedTestRenderFactory(capture)), new UiContextOptions(UiExitMode.Explicit));
        UiWindow? window = null;
        var attachments = new List<IDisposable>();
        try
        {
            window = context.OpenWindow(UiContent.Automatic(root), new UiWindowOptions(
                "Combined themes placeholder reset acceptance", 1200, 800, Frame: UiFrameMode.GubbDrawn));
            AttachSample(sample, window, attachments);
            window.PaintWithOutcome();
            Assert.That(search.Placeholder, Is.EqualTo("Find a control"));

            StyleSheet placeholderItalic = CompileGallerySheet(
                "#gallery-control-search { -gubb-text-box-placeholder-italic: true; }");
            root.SetStyleSheets([.. retainedGallerySheets, placeholderItalic]);
            search.Text = "button";
            window.PaintWithOutcome();
            Assert.That(capture.ControlFor(search).Drawing, Is.TypeOf<TextBoxDrawing>());
            TextBoxDrawing entered = (TextBoxDrawing)capture.ControlFor(search).Drawing!;
            Assert.That(entered.Text, Is.EqualTo("button"));
            Assert.That(entered.Placeholder, Is.EqualTo("Find a control"));
            Assert.That(entered.PlaceholderItalic, Is.True);

            StyleSheet placeholderInitial = CompileGallerySheet(
                "#gallery-control-search { -gubb-text-box-placeholder-italic: initial; }");
            root.SetStyleSheets([.. retainedGallerySheets, placeholderInitial]);
            window.PaintWithOutcome();
            Assert.That(UiNode.EnumerateAllElements(root).OfType<TextBox>()
                .Single(element => element.Id == "gallery-control-search"), Is.SameAs(search));
            Assert.That(search.Text, Is.EqualTo("button"));
            Assert.That(capture.ControlFor(search).Drawing, Is.TypeOf<TextBoxDrawing>());
            TextBoxDrawing retainedText = (TextBoxDrawing)capture.ControlFor(search).Drawing!;
            Assert.That((retainedText.Text, retainedText.Placeholder, retainedText.PlaceholderItalic),
                Is.EqualTo(("button", "Find a control", false)));

            search.Text = string.Empty;
            window.PaintWithOutcome();
            TextBoxDrawing placeholder = (TextBoxDrawing)capture.ControlFor(search).Drawing!;
            Assert.That((placeholder.Text, placeholder.Placeholder, placeholder.PlaceholderItalic),
                Is.EqualTo((string.Empty, "Find a control", false)));
        }
        finally
        {
            if (window is { State: UiWindowState.Open }) window.RequestClose();
            foreach (IDisposable attachment in attachments) attachment.Dispose();
            window?.Dispose();
            context.Dispose();
            if (sample is IDisposable disposable) disposable.Dispose();
            if (!root.IsDisposed) root.Dispose();
        }

        static StyleSheet CompileGallerySheet(string rule)
        {
            CompiledUiDescription description = HtmlUiCompiler.Compile($"<style>{rule}</style><div></div>", "gallery-placeholder.css");
            return CompiledUiLoader.LoadStyleSheet(description);
        }
    }

    [TestCase("Win32")]
    [TestCase("Wayland")]
    public void Combined_themes_dialog_loads_accepts_cancels_and_closes_with_its_owner(string backend)
    {
        object sample = CreateSample(SampleAssembly(backend), "CombinedThemesFormSample");
        UiRoot ownerRoot = (UiRoot)Get(sample, "Root");
        UiNativeTargetKind targetKind = backend == "Win32" ? UiNativeTargetKind.Win32 : UiNativeTargetKind.Wayland;
        var capture = new CapturedFrameReceipt();
        using var context = new UiContext(new HostedTestNativeContext(1200, 800, targetKind),
            new UiRendering(new HostedTestRenderFactory(capture)), new UiContextOptions(UiExitMode.Explicit));
        var attachments = new List<IDisposable>();
        UiWindow? owner = null;
        UiWindow? child = null;
        object? dialog = null;
        UiRoot? dialogRoot = null;
        try
        {
            owner = context.OpenWindow(UiContent.Automatic(ownerRoot), new UiWindowOptions(
                $"Combined themes dialog acceptance {backend}", 1200, 800, Frame: UiFrameMode.GubbDrawn));
            AttachSample(sample, owner, attachments);
            IReadOnlyList<StyleSheet> frameStyles = (IReadOnlyList<StyleSheet>)Read(sample, "FrameThemeStyleSheets");
            Assert.That(frameStyles, Has.Count.EqualTo(1));
            Assert.That(frameStyles[0], Is.SameAs(SuppliedThemes.GubbDark));
            owner.SetFrameThemeStyleSheets(frameStyles);
            owner.PaintWithOutcome();
            Assert.That(Read(sample, "CurrentThemeName"), Is.EqualTo("Gubb Dark"));

            owner.Closing += (_, _) =>
            {
                if (child is not { State: UiWindowState.Open } || dialog is null) return;
                sample.GetType().GetMethod("BeginClosing", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(sample, [dialog]);
                dialog.GetType().GetMethod("RequestOwnerClose", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(dialog, null);
            };

            void OpenDialog()
            {
                object currentDialog = sample.GetType().GetMethod("CreateDialog", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(sample, null)!;
                UiRoot currentRoot = (UiRoot)Get(currentDialog, "Root");
                dialog = currentDialog;
                dialogRoot = currentRoot;
                UiWindow next = context.OpenWindow(UiContent.Automatic(currentRoot), new UiWindowOptions(
                    $"Combined themes dialog {backend}", 800, 500, Owner: owner, Frame: UiFrameMode.GubbDrawn));
                child = next;
                next.SetFrameThemeStyleSheets((IReadOnlyList<StyleSheet>)Read(sample, "FrameThemeStyleSheets"));
                next.Closing += (_, _) =>
                {
                    sample.GetType().GetMethod("BeginClosing", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .Invoke(sample, [currentDialog]);
                    if (Read(currentDialog, "Outcome") is null)
                    {
                        Type outcomeKind = currentDialog.GetType().Assembly.GetType("Gubb.Playground.OwnedDialogSample+OutcomeKind", throwOnError: true)!;
                        object userClosed = Enum.Parse(outcomeKind, owner!.State == UiWindowState.Closing ? "OwnerClosed" : "UserClosed");
                        currentDialog.GetType().GetMethod("TryComplete", BindingFlags.Instance | BindingFlags.NonPublic)!
                            .Invoke(currentDialog, [userClosed, null]);
                    }
                };
                next.Closed += (_, _) =>
                {
                    object? outcome = Get(currentDialog, "Outcome");
                    ((IDisposable)currentDialog).Dispose();
                    if (outcome is not null)
                        sample.GetType().GetMethod("Complete", BindingFlags.Instance | BindingFlags.NonPublic)!
                            .Invoke(sample, [outcome, owner!.State == UiWindowState.Open]);
                    child = null;
                    dialog = null;
                };
                currentDialog.GetType().GetEvent("Completed", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .GetAddMethod(nonPublic: true)!.Invoke(currentDialog,
                        [(Action)(() => { if (next.State == UiWindowState.Open) next.RequestClose(); })]);
            }

            RgbaColor darkBackground = new(0x11, 0x1e, 0x2b, byte.MaxValue);
            RgbaColor lightBackground = new(0xf3, 0xf4, 0xf6, byte.MaxValue);
            void AssertDialogTheme(UiRoot currentRoot, StyleSheet expectedTheme, RgbaColor expectedBackground)
            {
                Assert.That(currentRoot.ThemeStyleSheets, Is.EqualTo(new[] { expectedTheme }));
                UiElement surface = UiNode.EnumerateAllElements(currentRoot).Single(element => element.Id == "gallery-dialog-root");
                Assert.That(surface.TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> background), Is.True);
                Assert.That(background.Value, Is.EqualTo(expectedBackground));
            }

            OpenDialog();
            child!.PaintWithOutcome();
            UiRoot acceptedRoot = dialogRoot!;
            object acceptedDialog = dialog!;
            TextBox acceptedText = UiNode.EnumerateAllElements(acceptedRoot).OfType<TextBox>()
                .Single(element => element.Id == "gallery-dialog-text");
            Button accept = UiNode.EnumerateAllElements(acceptedRoot).OfType<Button>()
                .Single(element => element.Id == "gallery-dialog-accept");
            Button cancel = UiNode.EnumerateAllElements(acceptedRoot).OfType<Button>()
                .Single(element => element.Id == "gallery-dialog-cancel");
            Assert.That(acceptedText.Text, Is.EqualTo("A copied dialog result"));
            AssertDialogTheme(acceptedRoot, SuppliedThemes.GubbDark, darkBackground);
            DropDownList themeSelect = UiNode.EnumerateAllElements(ownerRoot).OfType<DropDownList>()
                .Single(element => element.Id == "gallery-theme-select");
            themeSelect.SelectedIndex = 0;
            owner.PaintWithOutcome();
            child.PaintWithOutcome();
            Assert.That(ownerRoot.ThemeStyleSheets, Is.EqualTo(new[] { SuppliedThemes.GubbLight }));
            Assert.That(Read(sample, "CurrentThemeName"), Is.EqualTo("Gubb Light"));
            Assert.That(((IReadOnlyList<StyleSheet>)Read(sample, "FrameThemeStyleSheets")).Single(), Is.SameAs(SuppliedThemes.GubbLight));
            AssertDialogTheme(acceptedRoot, SuppliedThemes.GubbDark, darkBackground);

            const string acceptedValue = "Accepted from the control gallery";
            acceptedText.Text = acceptedValue;
            accept.DispatchClick();
            object acceptedOutcome = Read(acceptedDialog, "Outcome")!;
            Assert.That(Read(acceptedOutcome, "Kind").ToString(), Is.EqualTo("Accepted"));
            Assert.That(Read(acceptedOutcome, "Value"), Is.EqualTo(acceptedValue));
            Assert.That(child, Is.Null, "The completion callback must close and retire the child window.");
            Assert.That(acceptedRoot.IsDisposed, Is.True);
            Assert.That(((Label)UiNode.EnumerateAllElements(ownerRoot).Single(element => element.Id == "combined-status")).Text,
                Is.EqualTo($"Dialog accepted: {acceptedValue}"));

            OpenDialog();
            child!.PaintWithOutcome();
            UiRoot cancelledRoot = dialogRoot!;
            object cancelledDialog = dialog!;
            AssertDialogTheme(cancelledRoot, SuppliedThemes.GubbLight, lightBackground);
            cancel = UiNode.EnumerateAllElements(cancelledRoot).OfType<Button>()
                .Single(element => element.Id == "gallery-dialog-cancel");
            cancel.DispatchClick();
            object cancelledOutcome = Read(cancelledDialog, "Outcome")!;
            Assert.That(Read(cancelledOutcome, "Kind").ToString(), Is.EqualTo("Cancelled"));
            Assert.That(Read(cancelledOutcome, "Value"), Is.Null,
                "Cancel must close without publishing an accepted text value.");
            Assert.That(child, Is.Null);
            Assert.That(cancelledRoot.IsDisposed, Is.True);
            Assert.That(((Label)UiNode.EnumerateAllElements(ownerRoot).Single(element => element.Id == "combined-status")).Text,
                Is.EqualTo("Dialog ended: Cancelled"));

            OpenDialog();
            child!.PaintWithOutcome();
            UiRoot ownerCloseRoot = dialogRoot!;
            object ownerCloseDialog = dialog!;
            owner.RequestClose();
            object ownerCloseOutcome = Read(ownerCloseDialog, "Outcome")!;
            Assert.That(Read(ownerCloseOutcome, "Kind").ToString(), Is.EqualTo("OwnerClosed"));
            Assert.That(Read(ownerCloseOutcome, "Value"), Is.Null);
            Assert.That(child, Is.Null, "Closing the owner must close and retire its open dialog first.");
            Assert.That(ownerCloseRoot.IsDisposed, Is.True);
            Assert.That(owner.State, Is.EqualTo(UiWindowState.Closed));
        }
        finally
        {
            if (child is { State: UiWindowState.Open }) child.RequestClose();
            if (owner is { State: UiWindowState.Open }) owner.RequestClose();
            if (dialog is IDisposable unclosedDialog) unclosedDialog.Dispose();
            foreach (IDisposable attachment in attachments) attachment.Dispose();
            owner?.Dispose();
            if (sample is IDisposable disposable) disposable.Dispose();
            if (!ownerRoot.IsDisposed) ownerRoot.Dispose();
        }
        Assert.That(ownerRoot.IsDisposed, Is.True, $"{backend} gallery dialog owner root was not disposed.");
    }

    private static void AssertGalleryControlPage(UiRoot root, CapturedFrameReceipt capture,
        string[] keys, UiElement[] pages, string selectedKey, string context)
    {
        Assert.That(pages.Length, Is.EqualTo(keys.Length));
        for (int index = 0; index < keys.Length; index++)
        {
            UiElement page = pages[index];
            Assert.That(page.Classes, Does.Contain("gallery-control-page"), $"{context} {page.Id} lost the shared page class.");
            Assert.That(page.TryGetEffectiveStyle(LayoutProperties.Display, out EffectiveStyle<LayoutDisplay> display), Is.True,
                $"{context} {page.Id} has no published display.");
            if (keys[index] == selectedKey)
            {
                Assert.That(display.Value, Is.AnyOf(LayoutDisplay.Block, LayoutDisplay.Flex),
                    $"{context} did not display selected page '{selectedKey}' at {page.Id}.");
                Assert.That(root.TryGetLayoutBounds(page, out LayoutBox pageBox), Is.True,
                    $"{context} selected page {page.Id} has no committed bounds.");
                Assert.That(pageBox.BorderBox.Width, Is.GreaterThan(0), $"{context} selected page {page.Id} has no width.");
                Assert.That(pageBox.BorderBox.Height, Is.GreaterThan(0), $"{context} selected page {page.Id} has no height.");
            }
            else
            {
                Assert.That(display.Value, Is.EqualTo(LayoutDisplay.None),
                    $"{context} kept hidden page '{page.Id}' visible for '{selectedKey}'.");
            }
            Assert.That(capture.HasControlFrom(page), Is.EqualTo(keys[index] == selectedKey),
                $"{context} captured the wrong page for '{selectedKey}' at {page.Id}.");
        }
        Assert.That(UiNode.EnumerateAllElements(root).Single(element => element.Id == $"gallery-page-{selectedKey}"),
            Is.SameAs(pages[Array.IndexOf(keys, selectedKey)]));
    }

    [TestCase("Win32")]
    [TestCase("Wayland")]
    public void Tabs_themes_header_override_buttons_update_and_restore_effective_header_colours(string backend)
    {
        object sample = CreateSample(SampleAssembly(backend), "TabsThemesFormSample");
        UiRoot root = (UiRoot)Get(sample, "Root");
        TabView tabs = UiNode.EnumerateAllElements(root).OfType<TabView>().Single(view => view.Id == "tabs-theme-view");
        TextBox firstField = UiNode.EnumerateAllElements(root).OfType<TextBox>()
            .Single(field => field.Id == "tabs-general-preferences-field");
        Button setOverride = UiNode.EnumerateAllElements(root).OfType<Button>()
            .Single(button => button.Id == "tabs-set-header-override");
        Button clearOverride = UiNode.EnumerateAllElements(root).OfType<Button>()
            .Single(button => button.Id == "tabs-clear-header-override");
        Button secondHeader = tabs.Headers[1];
        UiElement[] originalPages = Enumerable.Range(0, tabs.PageCount).Select(tabs.GetPage).ToArray();
        UiElement originalSelectedPage = originalPages[0];
        const string retainedText = "Retained first-page text";
        firstField.Text = retainedText;

        double width = 800;
        double height = 500;
        var capture = new CapturedFrameReceipt();
        UiNativeTargetKind targetKind = backend == "Win32" ? UiNativeTargetKind.Win32 : UiNativeTargetKind.Wayland;
        using var context = new UiContext(new HostedTestNativeContext(width, height, targetKind),
            new UiRendering(new HostedTestRenderFactory(capture)), new UiContextOptions(UiExitMode.Explicit));
        UiWindow? window = null;
        var attachments = new List<IDisposable>();
        try
        {
            window = context.OpenWindow(UiContent.Automatic(root), new UiWindowOptions(
                $"Tabs themes header colour acceptance {backend}", width, height, Frame: UiFrameMode.GubbDrawn));
            AttachSample(sample, window, attachments);
            window.PaintWithOutcome();
            Assert.That(capture.Generation, Is.EqualTo(1));
            Assert.That(tabs.SelectedIndex, Is.Zero);
            Assert.That(tabs.CommittedSelectedPage, Is.SameAs(originalSelectedPage));
            Assert.That(secondHeader.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> initialForeground), Is.True);
            Assert.That(secondHeader.TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> initialBackground), Is.True);
            RgbaColor originalForeground = initialForeground.Value;
            RgbaColor? originalBackground = initialBackground.Value;

            setOverride.DispatchClick();
            window.PaintWithOutcome();
            Assert.That(capture.Generation, Is.EqualTo(2));
            Assert.That(secondHeader.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> overriddenForeground), Is.True);
            Assert.That(overriddenForeground.Value, Is.EqualTo(new RgbaColor(24, 57, 65, 255)));
            Assert.That(secondHeader.TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> overriddenBackground), Is.True);
            Assert.That(overriddenBackground.Value, Is.EqualTo(new RgbaColor(243, 201, 105, byte.MaxValue)));

            clearOverride.DispatchClick();
            window.PaintWithOutcome();
            Assert.That(capture.Generation, Is.EqualTo(3));
            Assert.That(secondHeader.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> restoredForeground), Is.True);
            Assert.That(restoredForeground.Value, Is.EqualTo(originalForeground));
            Assert.That(secondHeader.TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> restoredBackground), Is.True);
            Assert.That(restoredBackground.Value, Is.EqualTo(originalBackground));

            Assert.That(tabs.SelectedIndex, Is.Zero);
            Assert.That(tabs.CommittedSelectedPage, Is.SameAs(originalSelectedPage));
            Assert.That(tabs.PageCount, Is.EqualTo(originalPages.Length));
            for (int index = 0; index < originalPages.Length; index++)
                Assert.That(tabs.GetPage(index), Is.SameAs(originalPages[index]), $"{backend} replaced page {index}.");
            Assert.That(firstField.Text, Is.EqualTo(retainedText));
        }
        finally
        {
            if (window is { State: UiWindowState.Open }) window.RequestClose();
            foreach (IDisposable attachment in attachments) attachment.Dispose();
            window?.Dispose();
            if (sample is IDisposable disposable) disposable.Dispose();
            if (!root.IsDisposed) root.Dispose();
        }
        Assert.That(root.IsDisposed, Is.True, $"{backend} sample root was not disposed.");
    }

    [TestCase("Win32")]
    [TestCase("Wayland")]
    public void Tabs_themes_close_request_removes_exact_page_and_retains_first_page_state(string backend)
    {
        object sample = CreateSample(SampleAssembly(backend), "TabsThemesFormSample");
        UiRoot root = (UiRoot)Get(sample, "Root");
        TabView tabs = UiNode.EnumerateAllElements(root).OfType<TabView>().Single(view => view.Id == "tabs-theme-view");
        TextBox firstField = UiNode.EnumerateAllElements(root).OfType<TextBox>()
            .Single(field => field.Id == "tabs-general-preferences-field");
        string[] expectedTitles =
        [
            "General preferences", "Build configuration", "Source control history", "Editor and formatting",
            "Keyboard shortcuts", "Application appearance", "Files and directories", "Diagnostics and logging"
        ];
        string[] expectedPageIds =
        [
            "tabs-general-preferences", "tabs-build-configuration", "tabs-source-control-history-page",
            "tabs-editor-formatting-page", "tabs-keyboard-shortcuts-page", "tabs-application-appearance-page",
            "tabs-files-and-directories-page", "tabs-diagnostics-and-logging-page"
        ];
        UiElement[] originalPages = Enumerable.Range(0, tabs.PageCount).Select(tabs.GetPage).ToArray();
        UiElement firstPage = originalPages[0];
        UiElement removedPage = originalPages[1];
        var closeRequests = new List<(UiElement Page, int Index)>();
        tabs.PageCloseRequested += (_, args) => closeRequests.Add((args.Page, args.PageIndex));

        double width = 800;
        double height = 500;
        var capture = new CapturedFrameReceipt();
        UiNativeTargetKind targetKind = backend == "Win32" ? UiNativeTargetKind.Win32 : UiNativeTargetKind.Wayland;
        using var context = new UiContext(new HostedTestNativeContext(width, height, targetKind),
            new UiRendering(new HostedTestRenderFactory(capture)), new UiContextOptions(UiExitMode.Explicit));
        UiWindow? window = null;
        var attachments = new List<IDisposable>();
        try
        {
            window = context.OpenWindow(UiContent.Automatic(root), new UiWindowOptions(
                $"Tabs themes close acceptance {backend}", width, height, Frame: UiFrameMode.GubbDrawn));
            AttachSample(sample, window, attachments);
            window.PaintWithOutcome();
            Assert.That(capture.Generation, Is.EqualTo(1));
            Assert.That(tabs.PageCount, Is.EqualTo(8));
            Assert.That(tabs.Headers.Select(header => header.Caption), Is.EqualTo(expectedTitles));
            Assert.That(originalPages.Select(page => page.Id), Is.EqualTo(expectedPageIds));
            Assert.That(tabs.SelectedIndex, Is.Zero);
            Assert.That(tabs.CommittedSelectedPage, Is.SameAs(firstPage));

            const string retainedText = "First page edit survives another page closing";
            firstField.Text = retainedText;
            Assert.That(firstField.Text, Is.EqualTo(retainedText));

            Button closeButton = UiNode.EnumerateAllElements(tabs).OfType<Button>().Single(button =>
                TabView.TryGetCloseButtonOwner(button, out TabView owner, out int index) &&
                ReferenceEquals(owner, tabs) && index == 1);
            Assert.That(TabView.TryGetCloseButtonOwner(closeButton, out TabView closeOwner, out int closeIndex), Is.True);
            Assert.That(closeOwner, Is.SameAs(tabs));
            Assert.That(closeIndex, Is.EqualTo(1));
            Assert.That(tabs.GetPage(closeIndex), Is.SameAs(removedPage));
            Assert.That(root.TryGetLayoutBounds(closeButton, out LayoutBox closeLayout), Is.True,
                "The selected page's neighbour has an authored visible close button layout.");
            ControlCoordinator coordinator = window.Coordinator
                ?? throw new AssertionException("The actual sample window has no content coordinator.");
            Assert.That(coordinator.TryGetDisplayPlacement(closeButton, out LogicalBounds closeBounds,
                out LogicalBounds closeClip), Is.True,
                "The close target must have current visible placement before the ordinary pointer gesture.");
            LogicalBounds hit = closeBounds.Intersect(closeClip);
            Assert.That(hit.Width, Is.GreaterThan(0));
            Assert.That(hit.Height, Is.GreaterThan(0));
            Assert.That(closeLayout.BorderBox.Intersect(closeClip).Width, Is.GreaterThan(0));
            Assert.That(closeLayout.BorderBox.Intersect(closeClip).Height, Is.GreaterThan(0));
            double x = hit.X + hit.Width / 2;
            double y = hit.Y + hit.Height / 2;
            Assert.That(coordinator.PointerPressed(x, y), Is.True,
                "The close-button press must pass normal coordinator admission.");
            coordinator.PointerReleased(x, y);

            Assert.That(closeRequests, Has.Count.EqualTo(1));
            Assert.That(closeRequests.Single(), Is.EqualTo((removedPage, 1)),
                "The sample close handler raises one request for the exact page and original index.");
            Assert.That(tabs.PageCount, Is.EqualTo(7));
            Assert.That(Enumerable.Range(0, tabs.PageCount).Select(tabs.GetPage),
                Is.EqualTo(originalPages.Where((_, index) => index != 1)));
            Assert.That(tabs.SelectedIndex, Is.Zero);
            Assert.That(tabs.CommittedSelectedPage, Is.SameAs(firstPage));
            Assert.That(tabs.GetPage(0), Is.SameAs(firstPage));
            Assert.That(firstField.IsDisposed, Is.False);
            Assert.That(firstField.Text, Is.EqualTo(retainedText));
            Assert.That(firstField.OwnerThreadId.HasValue, Is.True);
            Assert.That(firstField.OwnerThreadId, Is.EqualTo(root.OwnerThreadId));
            Assert.That(UiNode.EnumerateAllElements(firstPage), Does.Contain(firstField));
        }
        finally
        {
            if (window is { State: UiWindowState.Open }) window.RequestClose();
            foreach (IDisposable attachment in attachments) attachment.Dispose();
            window?.Dispose();
            context.Dispose();
            if (sample is IDisposable disposable) disposable.Dispose();
            if (!root.IsDisposed) root.Dispose();
        }
        Assert.That(root.IsDisposed, Is.True, $"{backend} sample root was not disposed.");
    }

    private static void AssertCombinedCompositeRole(UiRoot root, string id, Type expectedType, FlexDirection direction, string context)
    {
        UiElement control = UiNode.EnumerateAllElements(root).Single(element => element.Id == id);
        Assert.That(control, Is.TypeOf(expectedType), $"{context} {id} has the wrong prepared control type.");
        Assert.That(control.TryGetEffectiveStyle(LayoutProperties.Display, out EffectiveStyle<LayoutDisplay> display), Is.True,
            $"{context} {id} has no published display style.");
        Assert.That(display.Value, Is.EqualTo(LayoutDisplay.Flex), $"{context} {id} lost its required flex display.");
        Assert.That(control.TryGetEffectiveStyle(LayoutProperties.Direction, out EffectiveStyle<FlexDirection> actualDirection), Is.True,
            $"{context} {id} has no published flex direction.");
        Assert.That(actualDirection.Value, Is.EqualTo(direction), $"{context} {id} lost its required flex direction.");
        Assert.That(root.TryGetLayoutBounds(control, out LayoutBox bounds), Is.True,
            $"{context} {id} has no committed layout bounds.");
        Assert.That(bounds.BorderBox.Width, Is.GreaterThan(0), $"{context} {id} has no committed width.");
        Assert.That(bounds.BorderBox.Height, Is.GreaterThan(0), $"{context} {id} has no committed height.");
    }

    private static object CreateWithBaseDirectory(Assembly assembly, string sampleType, string baseDirectory)
    {
        const string key = "APP_CONTEXT_BASE_DIRECTORY";
        object? previous = AppContext.GetData(key);
        try
        {
            AppContext.SetData(key, Path.TrimEndingDirectorySeparator(baseDirectory) + Path.DirectorySeparatorChar);
            Assert.That(AppContext.BaseDirectory, Is.EqualTo(Path.TrimEndingDirectorySeparator(baseDirectory) + Path.DirectorySeparatorChar),
                "The wrapper-form output path must be isolated before constructing its production sample.");
            return CreateSample(assembly, sampleType);
        }
        catch
        {
            if (Directory.Exists(baseDirectory)) Directory.Delete(baseDirectory, recursive: true);
            throw;
        }
        finally { AppContext.SetData(key, previous); }
    }

    private static void AttachSample(object sample, UiWindow window, ICollection<IDisposable> attachments)
    {
        MethodInfo? attach = sample.GetType().GetMethod("AttachWindow", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            binder: null, types: [typeof(UiWindow)], modifiers: null);
        if (attach?.Invoke(sample, [window]) is IDisposable disposable) attachments.Add(disposable);
        if (sample.GetType().GetProperty("BindingLifetime", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?.GetValue(sample) is IDisposable lifetime)
            window.Closing += (_, _) => lifetime.Dispose();
        MethodInfo? disconnect = sample.GetType().GetMethod("DisconnectBindings", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            binder: null, types: Type.EmptyTypes, modifiers: null);
        if (disconnect is not null) window.Closing += (_, _) => disconnect.Invoke(sample, null);
    }

    private static Assembly SampleAssembly(string backend) => backend == "Win32"
        ? typeof(PlaygroundWin32::Gubb.Playground.QuoteModel).Assembly
        : typeof(PlaygroundWayland::Gubb.Playground.QuoteModel).Assembly;

    private static IEnumerable<object> CatalogueSamples(string backend)
    {
        Type catalogue = SampleAssembly(backend).GetType("Gubb.Playground.Shared.PlaygroundSample", throwOnError: true)!;
        FieldInfo samplesField = catalogue.GetField("Samples", BindingFlags.Static | BindingFlags.NonPublic)!;
        return ((IEnumerable<object>)samplesField.GetValue(null)!).ToArray();
    }

    private static object CreateSample(Assembly assembly, string sampleType)
    {
        string fullName = sampleType.StartsWith("Gubb.Playground.", StringComparison.Ordinal)
            ? sampleType
            : "Gubb.Playground." + sampleType;
        Type type = assembly.GetType(fullName, throwOnError: true)!;
        ConstructorInfo constructor = type.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Single(candidate => candidate.GetParameters().All(parameter => parameter.IsOptional));
        object?[] arguments = constructor.GetParameters().Select(parameter => Type.Missing).ToArray();
        return constructor.Invoke(arguments);
    }

    private static IReadOnlyList<ControlPlacement> Layout(object sample, Route route, LogicalBounds viewport)
    {
        MethodInfo? layout = sample.GetType().GetMethod("Layout", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            binder: null, types: [typeof(LogicalBounds)], modifiers: null);
        if (layout is not null) return (IReadOnlyList<ControlPlacement>)layout.Invoke(sample, [viewport])!;
        foreach (string propertyName in new[] { "InitialPlacements", "Placements" })
            if (sample.GetType().GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) is { } property)
                return (IReadOnlyList<ControlPlacement>)property.GetValue(sample)!;
        throw new AssertionException($"Manual sample {route.Mode} has no current sample layout route.");
    }

    private static UiRoot RootFromPlacements(object sample, Route route)
    {
        IReadOnlyList<ControlPlacement> placements = Layout(sample, route, new LogicalBounds(0, 0, route.Width, route.Height));
        return RootForPlacements(placements);
    }

    private static UiRoot RootForPlacements(IReadOnlyList<ControlPlacement> placements)
    {
        var root = new UiRoot();
        try
        {
            foreach (ControlPlacement placement in placements) root.AddChild(placement.Control);
            return root;
        }
        catch
        {
            root.Dispose();
            throw;
        }
    }

    private static object Get(object instance, string propertyName) => instance.GetType()
        .GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
        .GetValue(instance) ?? throw new AssertionException($"{instance.GetType().Name}.{propertyName} returned null.");

    private static object FindActionControl(UiRoot root, object sample, string actionField) => actionField.StartsWith('#')
        ? UiNode.EnumerateAllElements(root).OfType<Button>().First(button => button.Id == actionField[1..])
        : actionField.StartsWith('@')
            ? UiNode.EnumerateAllElements(root).OfType<Button>().First(button => button.Caption == actionField[1..])
            : sample.GetType().GetField(actionField, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(sample)
                ?? sample.GetType().GetProperty(actionField, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
                    .GetValue(sample)!;

    private static object Read(object instance, string propertyName) => instance.GetType()
        .GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
        .GetValue(instance)!;

    private sealed class CapturedFrameReceipt
    {
        private readonly Dictionary<UiElement, CapturedControl> _controls = new(ReferenceEqualityComparer.Instance);
        internal long Generation { get; private set; }
        internal int ControlCount { get; private set; }
        internal string VisibleText { get; private set; } = string.Empty;

        internal CapturedControl ControlFor(UiElement element) => _controls.TryGetValue(element, out CapturedControl control)
            ? control : throw new AssertionException($"No published control capture exists for {element.GetType().Name}#{element.Id}.");

        internal bool HasControlFrom(UiElement page)
        {
            HashSet<UiElement> descendants = new(UiNode.EnumerateAllElements(page), ReferenceEqualityComparer.Instance);
            return _controls.Keys.Any(descendants.Contains);
        }

        internal void Publish(ICapturedDrawingFrame frame)
        {
            if (frame is not ControlFrame controls) return;
            Generation++;
            _controls.Clear();
            foreach (CapturedControl control in controls.DrawOrder)
                if (control.Origin is UiElement element) _controls[element] = control;
            ControlCount = controls.DrawOrder.Count;
            VisibleText = string.Join(" | ", controls.DrawOrder.Select(control => control.Drawing switch
            {
                LabelDrawing label => label.Text,
                PreparedLabelDrawing label => PreparedTextContent(label.Layout),
                PreparedInlineDrawing inline => PreparedTextContent(inline.Layout.Text),
                ButtonDrawing button => button.Caption,
                _ => string.Empty
            }).Where(text => !string.IsNullOrWhiteSpace(text)));
        }

        private static string PreparedTextContent(PreparedTextLayout layout) => string.Join("\n", layout.Lines.Select(line =>
            string.Concat(line.Glyphs.Where(glyph => glyph.HasGlyph && Rune.IsValid(checked((int)glyph.Index)))
                .Select(glyph => new Rune(checked((int)glyph.Index)).ToString()))));
    }

    private sealed class HostedTestNativeContext(double width, double height, UiNativeTargetKind targetKind,
        Func<string, ClipboardWriteResult>? writeClipboardText = null,
        Func<ClipboardReadResult>? readClipboardText = null) : IUiNativeContext
    {
        private long _nextWindow;
        private HostedTestNativeWindow? OpenedWindow { get; set; }
        internal void DrainPostedCallbacks() => OpenedWindow?.DrainPostedCallbacks();
        public void Open(IUiNativeWindowClient client)
        {
            nint windowId = checked((nint)Interlocked.Increment(ref _nextWindow));
            HostedTestNativeWindow window = writeClipboardText is null && readClipboardText is null
                ? new HostedTestNativeWindow(width, height, targetKind, windowId)
                : new HostedClipboardTestNativeWindow(width, height, targetKind, windowId,
                    writeClipboardText, readClipboardText);
            OpenedWindow = window;
            client.Initialise(window);
            client.Show();
        }
        public void Run(IUiNativeLoopClient context) => throw new NotSupportedException("The acceptance fixture opens without starting a native loop.");
        public bool Wake() => true;
        public void RetainUntilProcessExit() => throw new NotSupportedException();
        public void Dispose() { }
    }

    private class HostedTestNativeWindow(double width, double height, UiNativeTargetKind targetKind,
        nint windowId) : IUiNativeWindow
    {
        private double _height = height;

        public WindowPostQueue Posts { get; } = new(() => true);
        internal void DrainPostedCallbacks() => Posts.AcknowledgeWake(() =>
            Posts.RunBatch(static callback => callback()));
        public UiNativeTarget Target { get; } = new(targetKind, 0, windowId);
        public UiGeometrySnapshot? ReadGeometry() => new(new WindowGeometry(new LogicalBounds(0, 0, width, _height), 1),
            (uint)width, (uint)_height, ContentPixelWidth: (uint)width, ContentPixelHeight: (uint)_height);
        internal void SetHeight(double value) => _height = value;
        public void SetTitle(string title) { }
        public void Show() { }
        public void Invalidate() { }
        public void SetContinuousRendering(bool enabled) { }
        public void Destroy() { }
        public void CaptureCallbackError(Exception error) =>
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }

    private sealed class HostedClipboardTestNativeWindow(double width, double height, UiNativeTargetKind targetKind,
        nint windowId, Func<string, ClipboardWriteResult>? writeClipboardText,
        Func<ClipboardReadResult>? readClipboardText)
        : HostedTestNativeWindow(width, height, targetKind, windowId), IUiNativeClipboard
    {
        ClipboardWriteResult IUiNativeClipboard.WriteClipboardText(string text) =>
            writeClipboardText?.Invoke(text) ?? new(ClipboardStatus.Unavailable);
        void IUiNativeClipboard.ReadClipboardText(Action<ClipboardReadResult> completed) =>
            completed(readClipboardText?.Invoke() ?? new(ClipboardStatus.Unavailable));
    }

    private sealed class HostedTestRenderFactory(CapturedFrameReceipt capture) : IUiRenderFactory
    {
        public void Validate(UiNativeTargetKind kind, UiFrameMode frame) { }
        public void ValidatePreview(UiNativeTargetKind kind) { }
        public void ValidatePreviewCompatible(IUiRenderFactory parentFactory, UiNativeTargetKind kind) { }
        public IUiContentBinding PrepareContent(UiRoot root) => new HostedEmptyBinding();
        public IUiRenderSession Create(UiNativeTarget target, IUiContentBinding binding) => new HostedTestRenderSession(capture);
        public IUiDirectRenderSession CreateDirect(UiNativeTarget target) => throw new NotSupportedException();
        public IUiPreviewRenderSession CreatePreviewSession() => throw new NotSupportedException();
    }

    private sealed class HostedEmptyBinding : IUiContentBinding
    {
        public void ValidateAttachment(Control control) { }
        public Control? ContinuousControl => null;
        public void ReleaseReservation() { }
    }

    private sealed class HostedTestRenderSession(CapturedFrameReceipt capture) : IUiRenderSession
    {
        private readonly TextPreparation _text = new(new HostedDeterministicTextShaper());
        public PlainTextPreparer? PrepareText => _text.Prepare;
        public InlineTextPreparer? PrepareInline => _text.PrepareInline;
        public TextEditorGeometryPreparer? PrepareEditor => _text.PrepareEditor;
        public TextBoxGeometryPreparer? PrepareTextBox => _text.PrepareTextBox;
        public TextContentMeasurer? MeasureText => (text, family, size, wrap, weight, _, includeBaseline, spacing) =>
            _text.MeasureText(text, family, size, wrap, weight, includeBaseline: includeBaseline, spacing: spacing);
        public InlineTextMaxContentMeasurer? MeasureInlineMaxContent => _text.MeasureInlineMaxContent;
        public InlineTextIntrinsicMeasurer? MeasureInlineIntrinsic => _text.MeasureInlineIntrinsic;
        public bool Draw(ICapturedDrawingFrame frame, ICapturedDrawingFrame? overlay, UiGeometrySnapshot geometry,
            UiNativePaintTarget? paintTarget)
        {
            capture.Publish(frame);
            return true;
        }
        public UiRetirementResult Retire() => new(UiRetirementState.Retired);
        public void Dispose() => _text.Dispose();
    }

    private sealed class HostedDeterministicTextShaper : ITextShapingProvider
    {
        public ShapedText Shape(string text, int size26Dot6, string? fontFamily = null, FontWeight weight = default) => Build(text, size26Dot6, weight);
        public ShapedText ShapeResolved(string text, int size26Dot6, int faceId) => Build(text, size26Dot6,
            faceId == 2 ? FontWeight.Bold : FontWeight.Normal);
        public ShapedText ShapeLeftToRight(string text, int size26Dot6, string? fontFamily = "JetBrains Mono", FontWeight weight = default) => Build(text, size26Dot6, weight);
        public int ResolveFaceId(string? fontFamily, FontWeight weight = default) => weight == FontWeight.Bold ? 2 : 1;
        public void Dispose() { }

        private static ShapedText Build(string text, int size26Dot6, FontWeight weight)
        {
            double size = size26Dot6 / 64d;
            float advance = (float)(size * (weight == FontWeight.Bold ? .58 : .56));
            var glyphs = new List<ShapedGlyph>();
            int cluster = 0;
            foreach (Rune rune in text.EnumerateRunes())
            {
                float glyphAdvance = rune.Value == ' ' || rune.Value == '\t' ? advance * .5f : advance;
                glyphs.Add(new ShapedGlyph((uint)rune.Value, glyphAdvance, 0, 0, 0, cluster,
                    weight == FontWeight.Bold ? 2 : 1));
                cluster += rune.Utf16SequenceLength;
            }
            return new ShapedText((float)(size * .8), (float)(size * -.2), (float)(size * .2), glyphs.ToArray());
        }
    }
}
