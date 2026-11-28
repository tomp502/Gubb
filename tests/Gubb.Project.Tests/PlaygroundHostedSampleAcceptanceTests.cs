extern alias PlaygroundWin32;
extern alias PlaygroundWayland;

using System.Reflection;
using System.Text;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Hosting;
using Gubb.Layout;
using Gubb.Styling;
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
        new("--supplied-themes", "SuppliedThemesFormSample", false, 800, 500, "#supplied-themes-cycle", "Custom replacement", ActionChangesTheme: true, Frame: UiFrameMode.GubbDrawn),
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
        new("--textarea", "Gubb.Playground.Shared.TextAreaFormSample", false, 800, 500, "#read"),
        new("--css-transitions-form", "Gubb.Playground.Shared.CssTransitionsFormSample", false, 800, 500, "#save-action", "Saved"),
        new("--tabs-themes", "TabsThemesFormSample", false, 800, 500, "#tabs-theme-cycle", "Windows XP Blue", ActionChangesTheme: true, Frame: UiFrameMode.GubbDrawn),
        new("--tabs-reference", "StockTabsReferenceSample", false, 500, 360,
            SelectTabIndexForCapture: 1, ExpectedSelectedTabContent: "Application appearance", Frame: UiFrameMode.GubbDrawn),
    ];

    private static readonly HashSet<string> NativeDriverRequiredModes = new(StringComparer.Ordinal)
    {
        "--font-label", "--status-bar-band-form",
        "--context-menu-form", "--combined-themes",
        "--winforms-theme", "--owned-dialog", "--tool-window", "--two-windows", "--post-result",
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
        var context = new UiContext(new HostedTestNativeContext(width, height,
                backend == "Win32" ? UiNativeTargetKind.Win32 : UiNativeTargetKind.Wayland),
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

            window.Paint();
            Assert.That(capture.Generation, Is.EqualTo(1), $"{backend} {sampleType} did not publish an automatic first frame.");
            SplitContainer split = UiNode.EnumerateAllElements(root).OfType<SplitContainer>().Single();
            AssertCommittedSplitPanes(root, split, backend, sampleType);

            if (sampleType == "FileBrowserEmbeddingSample")
                ExerciseFileBrowserEmbedding(sample, root, split, window);
            else
                ExerciseRetainedTabTransfer(root, sample, split, window, emptyRightGroup, backend);

            window.Paint();
            Assert.That(root.TryGetLayout(split, out LayoutBox finalSplit), Is.True);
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

    private static void AssertCommittedSplitPanes(UiRoot root, SplitContainer split, string backend, string sampleType)
    {
        Assert.That(root.TryGetLayout(split, out LayoutBox splitBox), Is.True,
            $"{backend} {sampleType} did not commit the SplitContainer bounds.");
        Assert.That(splitBox.BorderBox.Width, Is.GreaterThan(0));
        Assert.That(splitBox.BorderBox.Height, Is.GreaterThan(0));
        Assert.That(root.TryGetLayout(split.FirstPane, out LayoutBox firstBox), Is.True,
            $"{backend} {sampleType} first pane has no committed bounds.");
        Assert.That(root.TryGetLayout(split.SecondPane, out LayoutBox secondBox), Is.True,
            $"{backend} {sampleType} second pane has no committed bounds.");
        foreach ((UiElement pane, LayoutBox box, string side) in new[]
                 { (split.FirstPane, firstBox, "first"), (split.SecondPane, secondBox, "second") })
        {
            Assert.That(pane.TryGetEffective(LayoutProperties.Display, out EffectiveStyle<LayoutDisplay> display), Is.True,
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

    private static void ExerciseFileBrowserEmbedding(object sample, UiRoot root, SplitContainer split, UiWindow window)
    {
        UiFileBrowser browser = UiNode.EnumerateAllElements(split.FirstPane).OfType<UiFileBrowser>().Single();
        Assert.That(root.TryGetLayout(browser, out LayoutBox browserBox), Is.True,
            "The embedded browser's percentage-sized layout did not commit.");
        Assert.That(browserBox.BorderBox.Width, Is.GreaterThan(0));
        Assert.That(browserBox.BorderBox.Height, Is.GreaterThan(0));
        Assert.That(root.TryGetLayout(split.FirstPane, out LayoutBox firstPane), Is.True);
        AssertBoundsContained(browserBox.BorderBox, firstPane.BorderBox, "embedded browser");
        UiElement rightPanel = split.SecondPane.Children.OfType<UiElement>().Single();
        Assert.That(root.TryGetLayout(rightPanel, out LayoutBox rightChild), Is.True);
        Assert.That(rightChild.BorderBox.Width, Is.GreaterThan(0));
        Assert.That(rightChild.BorderBox.Height, Is.GreaterThan(0));
        Assert.That(root.TryGetLayout(split.SecondPane, out LayoutBox rightPane), Is.True);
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
    }

    private static void ExerciseRetainedTabTransfer(UiRoot root, object sample, SplitContainer split, UiWindow window,
        bool emptyRightGroup, string backend)
    {
        TabView left = (TabView)sample.GetType().GetField("_leftTabs", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(sample)!;
        TabView right = (TabView)sample.GetType().GetField("_rightTabs", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(sample)!;
        Assert.That(split.FirstPane.Children, Does.Contain(left));
        Assert.That(split.SecondPane.Children, Does.Contain(right));
        Assert.That(left.SelectedIndex, Is.Zero);
        Assert.That(root.TryGetLayout(left.GetPage(0), out LayoutBox pageBox), Is.True);
        Assert.That(pageBox.BorderBox.Width, Is.GreaterThan(0));
        Assert.That(pageBox.BorderBox.Height, Is.GreaterThan(0));
        Assert.That(root.TryGetLayout(split.FirstPane, out LayoutBox leftPane), Is.True);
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
        window.Paint();
        Assert.That(root.TryGetLayout(right.GetPage(right.PageCount - 1), out LayoutBox movedBounds), Is.True);
        Assert.That(movedBounds.BorderBox.Width, Is.GreaterThan(0));
        Assert.That(movedBounds.BorderBox.Height, Is.GreaterThan(0));
        Assert.That(root.TryGetLayout(split.SecondPane, out LayoutBox rightPane), Is.True);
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

            firstWindow.Paint();
            secondWindow.Paint();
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

            window.Paint();
            Assert.That(capture.Generation, Is.EqualTo(1), $"{backend} {route.Mode} did not publish its first hosted frame.");
            Assert.That(capture.ControlCount, Is.GreaterThan(0), $"{backend} {route.Mode} painted no controls.");
            Assert.That(capture.VisibleText, Is.Not.Empty, $"{backend} {route.Mode} has no deterministic visible startup content witness.");
            Assert.That(root.IsDisposed, Is.False);

            if (route.SelectTabIndexForCapture is { } captureSelectedIndex)
            {
                TabView tabs = UiNode.EnumerateAllElements(root).OfType<TabView>().Single();
                tabs.SelectedIndex = captureSelectedIndex;
                window.Paint();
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
                window.Paint();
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
                    window.Paint();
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
        object sample = CreateSample(assembly, "CombinedThemesFormSample");
        UiRoot root = (UiRoot)Get(sample, "Root");
        TabView tabs = UiNode.EnumerateAllElements(root).OfType<TabView>().Single(view => view.Id == "combined-tabs");
        Button themeButton = UiNode.EnumerateAllElements(root).OfType<Button>().Single(button => button.Id == "theme-switch-button");
        string[] categoryKeys = ["essentials", "text", "data", "pickers", "layout", "display", "binding", "files"];
        UiElement[] categoryPages = categoryKeys.Select(key => UiNode.EnumerateAllElements(root)
            .Single(element => element.Id == $"gallery-page-{key}")).ToArray();
        Button[] categoryButtons = categoryKeys.Select(key => UiNode.EnumerateAllElements(root).OfType<Button>()
            .Single(button => button.Id == $"gallery-nav-{key}")).ToArray();
        TextBox firstTabField = UiNode.EnumerateAllElements(root).OfType<TextBox>().Single(element => element.Id == "first-tab-field");
        TextBox secondTabField = UiNode.EnumerateAllElements(root).OfType<TextBox>().Single(element => element.Id == "second-tab-field");
        Slider firstTabSlider = UiNode.EnumerateAllElements(root).OfType<Slider>().Single(element => element.Id == "first-tab-slider");
        string[] themeOrder = ["WinForms Light", "WinForms Dark", "Windows XP Blue", "Windows 7", "Custom", "Gubb", "Gubb Light", "Gubb Dark"];
        (string Id, Type ControlType, FlexDirection Direction, string Category)[] compositeRoles =
        [
            ("gallery-choice", typeof(ComboBox), FlexDirection.Row, "essentials"),
            ("gallery-number", typeof(NumericUpDown), FlexDirection.Row, "essentials"),
            ("gallery-domain", typeof(DomainUpDown), FlexDirection.Row, "essentials"),
            ("gallery-date", typeof(DatePicker), FlexDirection.Row, "pickers"),
            ("gallery-time", typeof(TimePicker), FlexDirection.Row, "pickers"),
            ("gallery-colour-picker", typeof(ColourPicker), FlexDirection.Column, "pickers"),
            ("gallery-scroll", typeof(ScrollPanel), FlexDirection.Row, "layout"),
            ("gallery-file-browser", typeof(UiFileBrowser), FlexDirection.Column, "files")
        ];
        double width = backend == "Win32" ? 960 : 800;
        double height = backend == "Win32" ? 660 : 500;
        var capture = new CapturedFrameReceipt();
        var context = new UiContext(new HostedTestNativeContext(width, height,
                backend == "Win32" ? UiNativeTargetKind.Win32 : UiNativeTargetKind.Wayland),
            new UiRendering(new HostedTestRenderFactory(capture)), new UiContextOptions(UiExitMode.Explicit));
        UiWindow? window = null;
        var attachments = new List<IDisposable>();
        try
        {
            Assert.That(Read(sample, "CurrentThemeName"), Is.EqualTo(themeOrder[0]));
            StyleSheet initialTheme = root.ThemeStyleSheets.Single();
            window = context.OpenWindow(UiContent.Automatic(root), new UiWindowOptions(
                $"Combined themes acceptance {backend}", width, height, Frame: UiFrameMode.GubbDrawn));
            AttachSample(sample, window, attachments);
            window.Paint();
            Assert.That(capture.Generation, Is.EqualTo(1));
            Assert.That(tabs.PageCount, Is.EqualTo(2));
            Assert.That(capture.HasControlFrom(categoryPages[0]), Is.True,
                $"{backend} initial Combined Themes capture did not publish the Essentials section.");
            Assert.That(categoryPages[0].TryGetEffective(LayoutProperties.Display, out EffectiveStyle<LayoutDisplay> initialEssentialsDisplay), Is.True);
            Assert.That(initialEssentialsDisplay.Value, Is.EqualTo(LayoutDisplay.Block));
            foreach (int hiddenIndex in Enumerable.Range(1, categoryPages.Length - 1))
            {
                UiElement hiddenPage = categoryPages[hiddenIndex];
                Assert.That(hiddenPage.TryGetEffective(LayoutProperties.Display, out EffectiveStyle<LayoutDisplay> initialHiddenDisplay), Is.True);
                Assert.That(initialHiddenDisplay.Value, Is.EqualTo(LayoutDisplay.None),
                    $"{backend} initial Combined Themes layout exposed {hiddenPage.Id} before navigation.");
                Assert.That(capture.HasControlFrom(hiddenPage), Is.False,
                    $"{backend} initial Combined Themes capture published hidden {hiddenPage.Id}.");
            }
            firstTabField.Text = "Managed first retained value";
            secondTabField.Text = "Managed second retained value";
            firstTabSlider.Value = firstTabSlider.Value < firstTabSlider.Maximum ? firstTabSlider.Value + 1 : firstTabSlider.Value - 1;
            int retainedSliderValue = firstTabSlider.Value;

            for (int themeIndex = 0; themeIndex < themeOrder.Length; themeIndex++)
            {
                Assert.That(Read(sample, "CurrentThemeName"), Is.EqualTo(themeOrder[themeIndex]),
                    $"{backend} Combined Themes is not using the expected theme before category traversal.");
                foreach (int categoryIndex in Enumerable.Range(0, categoryKeys.Length))
                {
                    string category = categoryKeys[categoryIndex];
                    categoryButtons[categoryIndex].DispatchClick();
                    window.Paint();
                    for (int sibling = 0; sibling < categoryPages.Length; sibling++)
                    {
                        UiElement siblingPage = categoryPages[sibling];
                        Assert.That(siblingPage.TryGetEffective(LayoutProperties.Display, out EffectiveStyle<LayoutDisplay> display), Is.True,
                            $"{backend} {themeOrder[themeIndex]} {category} has no published display for gallery-page-{categoryKeys[sibling]}.");
                        Assert.That(display.Value, Is.EqualTo(sibling == categoryIndex ? LayoutDisplay.Block : LayoutDisplay.None),
                            $"{backend} {themeOrder[themeIndex]} category {category} published the wrong visibility for gallery-page-{categoryKeys[sibling]}.");
                    }
                    UiElement selectedCategoryPage = categoryPages[categoryIndex];
                    Assert.That(capture.HasControlFrom(selectedCategoryPage), Is.True,
                        $"{backend} {themeOrder[themeIndex]} published no visible controls from category {category}.");

                    foreach (var role in compositeRoles.Where(candidate => candidate.Category == category))
                        AssertCombinedCompositeRole(root, role.Id, role.ControlType, role.Direction,
                            $"{backend} {themeOrder[themeIndex]} category {category}");
                    foreach (UiElement siblingPage in categoryPages.Where((_, index) => index != categoryIndex))
                        Assert.That(capture.HasControlFrom(siblingPage), Is.False,
                            $"{backend} {themeOrder[themeIndex]} published hidden sibling {siblingPage.Id}.");

                    if (category == "layout")
                    {
                        Assert.That(tabs.Headers.Count, Is.EqualTo(2));
                        for (int tabIndex = 0; tabIndex < 2; tabIndex++)
                        {
                            tabs.Headers[tabIndex].DispatchClick();
                            window.Paint();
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
                        window.Paint();
                        Assert.That(tabs.CommittedSelectedPage, Is.SameAs(tabs.GetPage(0)));
                    }
                }

                Assert.That(tabs.PageCount, Is.EqualTo(2), $"{backend} {themeOrder[themeIndex]} changed the retained Layout TabView page count.");
                Assert.That(tabs.SelectedIndex, Is.Zero, $"{backend} {themeOrder[themeIndex]} changed the initially selected First tab.");

                if (themeIndex == themeOrder.Length - 1) break;
                themeButton.DispatchClick();
                if (Read(sample, "CurrentThemeName") is "Follow OS") themeButton.DispatchClick();
                Assert.That(Read(sample, "CurrentThemeName"), Is.EqualTo(themeOrder[themeIndex + 1]),
                    $"{backend} theme action did not advance to the next requested theme.");
            }

            themeButton.DispatchClick();
            Assert.That(Read(sample, "CurrentThemeName"), Is.EqualTo(themeOrder[0]),
                $"{backend} theme traversal did not return to WinForms Light.");
            Assert.That(root.ThemeStyleSheets.Single(), Is.SameAs(initialTheme),
                $"{backend} theme traversal did not restore its original supplied stylesheet.");
            categoryButtons[Array.IndexOf(categoryKeys, "layout")].DispatchClick();
            window.Paint();
            Assert.That(tabs.SelectedIndex, Is.Zero);
            Assert.That(tabs.CommittedSelectedPage, Is.SameAs(tabs.GetPage(0)));
            categoryButtons[0].DispatchClick();
            window.Paint();
            Assert.That(categoryPages[0].TryGetEffective(LayoutProperties.Display, out EffectiveStyle<LayoutDisplay> essentialsDisplay), Is.True);
            Assert.That(essentialsDisplay.Value, Is.EqualTo(LayoutDisplay.Block));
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

    private static void AssertCombinedCompositeRole(UiRoot root, string id, Type expectedType, FlexDirection direction, string context)
    {
        UiElement control = UiNode.EnumerateAllElements(root).Single(element => element.Id == id);
        Assert.That(control, Is.TypeOf(expectedType), $"{context} {id} has the wrong prepared control type.");
        Assert.That(control.TryGetEffective(LayoutProperties.Display, out EffectiveStyle<LayoutDisplay> display), Is.True,
            $"{context} {id} has no published display style.");
        Assert.That(display.Value, Is.EqualTo(LayoutDisplay.Flex), $"{context} {id} lost its required flex display.");
        Assert.That(control.TryGetEffective(LayoutProperties.Direction, out EffectiveStyle<FlexDirection> actualDirection), Is.True,
            $"{context} {id} has no published flex direction.");
        Assert.That(actualDirection.Value, Is.EqualTo(direction), $"{context} {id} lost its required flex direction.");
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
            foreach (ControlPlacement placement in placements) root.Add(placement.Control);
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

    private sealed class HostedTestNativeContext(double width, double height, UiNativeTargetKind targetKind) : IUiNativeContext
    {
        private long _nextWindow;
        public void Open(IUiNativeWindowClient client)
        {
            client.Initialise(new HostedTestNativeWindow(width, height, targetKind,
                checked((nint)Interlocked.Increment(ref _nextWindow))));
            client.Show();
        }
        public void Run(IUiNativeLoopClient context) => throw new NotSupportedException("The acceptance fixture opens without starting a native loop.");
        public bool Wake() => true;
        public void RetainUntilProcessExit() => throw new NotSupportedException();
        public void Dispose() { }
    }

    private sealed class HostedTestNativeWindow(double width, double height, UiNativeTargetKind targetKind, nint windowId) : IUiNativeWindow
    {
        public WindowPostQueue Posts { get; } = new(() => true);
        public UiNativeTarget Target { get; } = new(targetKind, 0, windowId);
        public UiGeometrySnapshot? ReadGeometry() => new(new WindowGeometry(new LogicalBounds(0, 0, width, height), 1),
            (uint)width, (uint)height, ContentPixelWidth: (uint)width, ContentPixelHeight: (uint)height);
        public void SetTitle(string title) { }
        public void Show() { }
        public void Invalidate() { }
        public void SetContinuousRendering(bool enabled) { }
        public void Destroy() { }
        public void CaptureCallbackError(Exception error) => throw error;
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
        public TextContentMeasurer? MeasureText => (text, family, size, wrap, weight, _) => _text.MeasureText(text, family, size, wrap, weight);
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
        public ShapedText Shape(string text, int size26Dot6, string? fontFamily = null, FontWeight weight = FontWeight.Normal) => Build(text, size26Dot6, weight);
        public ShapedText ShapeResolved(string text, int size26Dot6, int faceId) => Build(text, size26Dot6,
            faceId == 2 ? FontWeight.Bold : FontWeight.Normal);
        public ShapedText ShapeLeftToRight(string text, int size26Dot6, string? fontFamily = "JetBrains Mono", FontWeight weight = FontWeight.Normal) => Build(text, size26Dot6, weight);
        public int ResolveFaceId(string? fontFamily, FontWeight weight = FontWeight.Normal) => weight == FontWeight.Bold ? 2 : 1;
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
