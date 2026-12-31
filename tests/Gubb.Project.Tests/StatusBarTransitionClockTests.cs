using System.Diagnostics;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Windows.Input;
using Gubb.Assets;
using Gubb.Controls;
using Gubb.Designer;
using Gubb.Drawing;
using Gubb.Hosting;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Themes;
using Gubb.Ui;
using Gubb.Hosting.Vulkan;
using Gubb.Hosting.Win32;
using Gubb.Hosting.Wayland;
using Gubb.Rendering.Vulkan;
using Gubb.Platform.Win32;
using Gubb.UiPilot;
using Gubb.UiPilot.Protocol;
using NUnit.Framework;
using Category = NUnit.Framework.CategoryAttribute;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class StatusBarTransitionClockTests
{
    private sealed class FocusPartOwner : UiElement
    {
        internal Control? FocusPart { get; set; }

        protected override Control? GetFocusTarget() => FocusPart;
    }

    [Test]
    public void Public_capture_takes_over_a_test_capture_and_keeps_app_capture_exclusive()
    {
        using var fixture = new ManagedWindowFixture(openThroughContext: true);

        (UiFrameCapture testCapture, bool startedByTest) = fixture.Window.GetOrBeginTestingFrameCapture();
        UiFrameCapture applicationCapture = fixture.Window.BeginFrameCapture();

        Assert.That(startedByTest, Is.True);
        Assert.That(testCapture.IsStopped, Is.True);
        Assert.That(testCapture.InterruptedByApplication, Is.True);
        Assert.That(testCapture.Summary, Is.Not.Null);
        Assert.That(applicationCapture.IsStopped, Is.False);
        Assert.Throws<InvalidOperationException>(() => fixture.Window.BeginFrameCapture());

        applicationCapture.Stop();
    }

    [Test]
    public void Zero_draw_capture_reports_unsupported_renderer_metrics_as_unavailable()
    {
        using var fixture = new ManagedWindowFixture(openThroughContext: true);

        UiFrameCaptureSummary summary = fixture.Window.BeginFrameCapture().Stop();

        Assert.That(summary.SuccessfulHostDraws, Is.Zero);
        Assert.That(summary.RendererMetricsAvailable, Is.False);
        Assert.That(summary.RendererMetricsDraws, Is.Zero);
        Assert.That(summary.RendererRecordingTimeTotal, Is.Null);
        Assert.That(summary.DrawCommandsTotal, Is.Zero);
        Assert.That(summary.PreparedGlyphQuadsTotal, Is.Zero);
    }

    [Test]
    public void Testing_capture_borrows_an_active_application_capture_without_stopping_it()
    {
        using var fixture = new ManagedWindowFixture(openThroughContext: true);
        UiFrameCapture applicationCapture = fixture.Window.BeginFrameCapture();
        AttachTestHost(fixture.Window);

        (UiFrameCapture borrowedCapture, bool startedByTest) = fixture.Window.GetOrBeginTestingFrameCapture();

        Assert.That(startedByTest, Is.False);
        Assert.That(borrowedCapture, Is.SameAs(applicationCapture));
        Assert.That(applicationCapture.IsStopped, Is.False);
        Assert.Throws<InvalidOperationException>(() => fixture.Window.BeginFrameCapture());

        applicationCapture.Stop();
        Assert.That(applicationCapture.ProcessAllocatedBytes, Is.Null);
        Assert.That(applicationCapture.Summary, Is.Not.Null);
    }

    [Test]
    public void Composite_focus_follows_registered_trigger_to_primary()
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true);
        var owner = new FocusPartOwner { Tag = "div" };
        owner.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        owner.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        owner.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(220));
        owner.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(36));
        var primary = new Button("Primary");
        primary.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        primary.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        var trigger = new Button("Open");
        trigger.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        trigger.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        var other = new Button("Other");
        owner.AddChild(primary);
        owner.AddChild(trigger);
        fixture.Root.AddChild(owner);
        fixture.Root.AddChild(other);
        fixture.Window.PaintWithOutcome();

        ControlCoordinator coordinator = fixture.Window.Coordinator!;
        coordinator.SetKeyboardFocus(true);
        int providerCalls = 0;
        int primaryClicks = 0;
        int triggerClicks = 0;
        primary.Click += (_, _) => primaryClicks++;
        trigger.Click += (_, _) => triggerClicks++;
        using IDisposable registration = fixture.Window.RegisterAnchoredMenu(owner, primary, trigger, () =>
        {
            providerCalls++;
            return [new UiMenuAction("Run", true, static () => { })];
        });

        owner.FocusPart = trigger;
        Assert.That(fixture.Window.TryFocus(other), Is.True);
        Assert.That(fixture.Window.TryFocus(owner), Is.True,
            "Composite focus follows the registered trigger to its live primary.");
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(primary));
        Assert.That((primaryClicks, triggerClicks, providerCalls), Is.EqualTo((0, 0, 0)),
            "Choosing the registered primary does not invoke the button or open its menu.");
        Assert.That(fixture.Window.IsMenuInputBlocked, Is.False);
    }

    [Test]
    public void Window_close_stops_a_test_owned_capture()
    {
        using var fixture = new ManagedWindowFixture(openThroughContext: true);
        (UiFrameCapture capture, bool startedByTest) = fixture.Window.GetOrBeginTestingFrameCapture();

        fixture.Window.RequestClose();

        Assert.That(startedByTest, Is.True);
        Assert.That(capture.IsStopped, Is.True);
        Assert.That(capture.Summary, Is.Not.Null);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Performance_capture_reports_process_allocations_for_both_capture_owners(bool runnerOwned)
    {
        using var fixture = new ManagedWindowFixture(openThroughContext: true);
        GubbTestHost.Connection connection = AttachTestHost(fixture.Window);
        UiFrameCapture? applicationCapture = runnerOwned ? null : fixture.Window.BeginFrameCapture();
        byte[]? measuredAllocation = runnerOwned ? null : new byte[4_000_000];

        TestingObservation begin = ObservePerformanceCapture(connection, TestingProtocol.PerformanceCaptureBeginOperation);
        measuredAllocation ??= new byte[4_000_000];
        UiFrameCapture captureOwner = applicationCapture ?? fixture.Window.GetOrBeginTestingFrameCapture().Capture;
        if (applicationCapture is not null)
            applicationCapture.Stop();
        TestingObservation ended = ObservePerformanceCapture(connection, TestingProtocol.PerformanceCaptureEndOperation);
        long? capturedAllocationBytes = captureOwner.ProcessAllocatedBytes;
        UiFrameCaptureSummary stoppedSummary = captureOwner.Summary;
        _ = new byte[500_000];
        GC.KeepAlive(measuredAllocation);

        Assert.That(begin.Status, Is.EqualTo("ok"));
        Assert.That(ended.PerformanceCapture, Is.Not.Null);
        JsonElement capture = ended.PerformanceCapture!.Value;
        Assert.That(capture.GetProperty("status").GetString(), Is.EqualTo("complete"));
        Assert.That(capture.GetProperty("owner").GetString(),
            Is.EqualTo(runnerOwned ? "UiPilot.Runner" : "Application"));
        Assert.That(capture.GetProperty("processAllocatedBytes").GetInt64(), Is.GreaterThanOrEqualTo(3_000_000));
        Assert.That(captureOwner.Summary, Is.SameAs(stoppedSummary));
        Assert.That(captureOwner.ProcessAllocatedBytes, Is.EqualTo(capturedAllocationBytes));
        Assert.That(capture.GetProperty("summary").GetProperty("SuccessfulHostDraws").GetInt32(), Is.Zero);
    }

    [Test]
    public void Application_takeover_keeps_interrupted_performance_capture_without_allocation_value()
    {
        using var fixture = new ManagedWindowFixture(openThroughContext: true);
        GubbTestHost.Connection connection = AttachTestHost(fixture.Window);
        ObservePerformanceCapture(connection, TestingProtocol.PerformanceCaptureBeginOperation);

        using UiFrameCapture applicationCapture = fixture.Window.BeginFrameCapture();
        TestingObservation ended = ObservePerformanceCapture(connection, TestingProtocol.PerformanceCaptureEndOperation);

        Assert.That(ended.PerformanceCapture, Is.Not.Null);
        JsonElement capture = ended.PerformanceCapture!.Value;
        Assert.That(capture.GetProperty("status").GetString(), Is.EqualTo("incomplete"));
        Assert.That(!capture.TryGetProperty("processAllocatedBytes", out JsonElement allocatedBytes) ||
            allocatedBytes.ValueKind == JsonValueKind.Null, Is.True);
    }

    [Test]
    public void Clickable_element_keeps_exact_focus_through_keyboard_menu_and_prompt()
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true);
        var card = new KeyboardClickableCard();
        ConfigureAbsoluteElement(card, 24, 48, 180, 56);
        var edit = new Button("Edit");
        edit.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        edit.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(72));
        edit.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        card.AddChild(edit);
        fixture.Root.AddChild(card);
        var defaultButton = new Button("Default");
        ConfigureAbsoluteElement(defaultButton, 220, 48, 72, 32);
        fixture.Root.AddChild(defaultButton);
        fixture.Window.PaintWithOutcome();

        ControlCoordinator coordinator = fixture.Window.Coordinator!;
        coordinator.SetKeyboardFocus(true);
        int openCount = 0;
        int editCount = 0;
        int defaultCount = 0;
        bool moveFocusWhenOpen = false;
        card.Click += (_, _) =>
        {
            openCount++;
            if (moveFocusWhenOpen) fixture.Window.TryFocus(edit);
        };
        edit.Click += (_, _) => editCount++;
        defaultButton.Click += (_, _) => defaultCount++;
        using IDisposable contextMenu = fixture.Window.RegisterContextMenu(card,
            () => [new UiMenuAction("Inspect", true, static () => { })]);

        Assert.That(fixture.Window.TryFocus(card), Is.True);
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(card));
        Assert.That(fixture.Window.TryOpenContextMenu(keyboard: true, 0, 0), Is.True,
            "The Shift+F10 host route must keep the directly focused card as its source.");
        Assert.That(fixture.Window.RouteMenuKey(MenuKeyInput.Escape, repeat: false), Is.True);
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(card));

        var prompt = new UiPromptOptions("Inspect contact", [new UiPromptAction("cancel", "Cancel")], "cancel");
        Assert.That(fixture.Window.TryShowPrompt(prompt, static _ => { }), Is.EqualTo(UiPromptStartResult.Started));
        Assert.That(fixture.Window.RoutePromptKey(MenuKeyInput.Escape, repeat: false, UiKeyModifiers.None), Is.True);
        Assert.That(fixture.Window.ConsumePromptKeyRelease(MenuKeyInput.Escape), Is.True);
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(card));
        coordinator.SpacePressed(isRepeat: false);
        coordinator.SpaceReleased();
        Assert.That(openCount, Is.EqualTo(1));
        Assert.That(editCount, Is.Zero);

        Assert.That(fixture.Window.TryFocus(edit), Is.True);
        Assert.That(fixture.Window.TryOpenContextMenu(keyboard: true, 0, 0), Is.True,
            "The same host route must retain the separate Edit destination.");
        Assert.That(fixture.Window.RouteMenuKey(MenuKeyInput.Escape, repeat: false), Is.True);
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(edit));
        Assert.That(fixture.Window.TryShowPrompt(prompt, static _ => { }), Is.EqualTo(UiPromptStartResult.Started));
        Assert.That(fixture.Window.RoutePromptKey(MenuKeyInput.Escape, repeat: false, UiKeyModifiers.None), Is.True);
        Assert.That(fixture.Window.ConsumePromptKeyRelease(MenuKeyInput.Escape), Is.True);
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(edit));
        coordinator.SpacePressed(isRepeat: false);
        coordinator.SpaceReleased();
        Assert.That((openCount, editCount), Is.EqualTo((1, 1)),
            "Space on Edit must not invoke the card action or duplicate either action.");

        using IDisposable defaultRegistration = fixture.Window.RegisterDefaultButton(defaultButton);
        Assert.That(fixture.Window.TryFocus(card), Is.True);
        moveFocusWhenOpen = true;
        Assert.That(fixture.Window.TryHandleDefaultButtonEnter(repeat: false, characterFollows: false), Is.True);
        Assert.That(fixture.Window.ConsumeFormActionKeyRelease(MenuKeyInput.Enter), Is.True);
        Assert.That((openCount, editCount, defaultCount), Is.EqualTo((2, 1, 0)),
            "The focused card action wins once and a callback moving focus does not retry Enter on the default.");
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(edit));

        Assert.That(fixture.Window.TryFocus(card), Is.True);
        Assert.That(fixture.Window.TryShowPrompt(prompt, static _ => { }), Is.EqualTo(UiPromptStartResult.Started));
        Assert.That(fixture.Root.RemoveChild(card), Is.True);
        var replacement = new KeyboardClickableCard();
        ConfigureAbsoluteElement(replacement, 24, 48, 180, 56);
        replacement.Click += (_, _) => openCount++;
        fixture.Root.AddChild(replacement);
        Assert.That(fixture.Window.RoutePromptKey(MenuKeyInput.Escape, repeat: false, UiKeyModifiers.None), Is.True);
        Assert.That(fixture.Window.ConsumePromptKeyRelease(MenuKeyInput.Escape), Is.True);
        Assert.That(fixture.Window.IsPromptInputBlocked, Is.False);
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.Not.SameAs(card),
            "Prompt dismissal must not restore a detached element.");
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.Not.SameAs(replacement),
            "Prompt dismissal must not retarget the replacement element.");
        coordinator.SpacePressed(isRepeat: false);
        coordinator.SpaceReleased();
        Assert.That(openCount, Is.EqualTo(2));
    }

    private static GubbTestHost.Connection AttachTestHost(UiWindow window)
    {
        var connection = new GubbTestHost.Connection(window, window.Posts);
        typeof(UiWindow).GetField("_testingHost", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(window, connection);
        return connection;
    }

    private static TestingObservation ObservePerformanceCapture(GubbTestHost.Connection connection, string operation)
    {
        MethodInfo observe = typeof(GubbTestHost.Connection).GetMethod("ObservePerformanceCapture",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        return (TestingObservation)observe.Invoke(connection,
            [operation, new TestingRequest { PerformanceCaptureOperation = operation }])!;
    }

    [Test]
    public void Incomplete_window_layout_replies_keep_the_retry_flag_when_protocols_are_added()
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true);
        fixture.Root.AddChild(new Button("pending layout"));
        TestingObservation pending = fixture.Window.ObserveForTesting("test-window",
            new TestingRequest
            {
                LiveInspectionProtocol = TestingProtocol.LiveInspectionProtocolName,
                LiveInspection = new TestingLiveInspectionRequest(TestingProtocol.LiveInspectionWindowScopeName)
            }, CancellationToken.None);

        Assert.That(pending.Status, Is.EqualTo("not-ready"));
        Assert.That(pending.LayoutWaitAllowed, Is.True);
        Assert.That(pending.Detail, Is.Not.Empty);
        Assert.That(pending.LiveInspectionProtocol, Is.EqualTo(TestingProtocol.LiveInspectionProtocolName));

        byte[] json = JsonSerializer.SerializeToUtf8Bytes(pending);
        using JsonDocument parsed = JsonDocument.Parse(json);
        Assert.That(parsed.RootElement.GetProperty(nameof(TestingObservation.LayoutWaitAllowed)).GetBoolean(), Is.True);
        TestingObservation roundTrip = JsonSerializer.Deserialize<TestingObservation>(json)!;
        Assert.That(roundTrip.LayoutWaitAllowed, Is.True);

        byte[] olderHostJson = JsonSerializer.SerializeToUtf8Bytes(new TestingObservation("not-ready"));
        using JsonDocument olderHost = JsonDocument.Parse(olderHostJson);
        Assert.That(olderHost.RootElement.TryGetProperty(nameof(TestingObservation.LayoutWaitAllowed), out _), Is.False);

        fixture.Window.PaintWithOutcome();
        var field = new TextBox { Id = "typing-target", Text = "ready" };
        fixture.Root.AddChild(field);
        fixture.Window.PaintWithOutcome();

        TestingObservation discovered = fixture.Window.ObserveForTesting("test-window",
            new TestingRequest("typing-target"), CancellationToken.None);
        Assert.That(discovered.Status, Is.EqualTo("ok"));
        Assert.That(discovered.Element?.Id, Is.EqualTo("typing-target"));
        Assert.That(discovered.Element?.Kind, Is.EqualTo("TextBox"));

        fixture.Root.AddChild(new Button("layout changed after discovery"));
        TestingObservation waitingForState = fixture.Window.ObserveForTesting("test-window",
            new TestingRequest("typing-target")
            {
                ControlStateProtocol = TestingProtocol.ControlStateProtocolName
            }, CancellationToken.None);
        Assert.That(waitingForState.Status, Is.EqualTo("not-ready"));
        Assert.That(waitingForState.LayoutWaitAllowed, Is.True);
        Assert.That(waitingForState.ControlStateProtocol, Is.EqualTo(TestingProtocol.ControlStateProtocolName));
        Assert.That(Win32GubbTestSession.CanWaitForOrdinaryTextBoxState(waitingForState, null), Is.True);
        Assert.That(Win32GubbTestSession.CanWaitForOrdinaryTextBoxState(
            waitingForState with { ControlStateProtocol = null }, null), Is.False);
        Assert.That(Win32GubbTestSession.CanWaitForOrdinaryTextBoxState(
            waitingForState with { LayoutWaitAllowed = false }, null), Is.False);
        TestingExactTargetReference exactTarget = new("test-window", TestingProtocol.LiveInspectionWindowScopeName,
            1, 2, 3, 4, 1, null);
        TestingObservation exactWait = waitingForState with
        {
            ExactTargetProtocol = TestingProtocol.ExactTargetProtocolName,
            ExactTarget = exactTarget
        };
        Assert.That(Win32GubbTestSession.CanWaitForOrdinaryTextBoxState(exactWait, exactTarget), Is.True);
        Assert.That(Win32GubbTestSession.CanWaitForOrdinaryTextBoxState(exactWait,
            exactTarget with { Attachment = exactTarget.Attachment + 1 }), Is.False);

        fixture.Window.PaintWithOutcome();
        TestingObservation confirmedState = fixture.Window.ObserveForTesting("test-window",
            new TestingRequest("typing-target")
            {
                ControlStateProtocol = TestingProtocol.ControlStateProtocolName
            }, CancellationToken.None);
        Assert.That(confirmedState.Status, Is.EqualTo("ok"));
        Assert.That(confirmedState.ControlStateProtocol, Is.EqualTo(TestingProtocol.ControlStateProtocolName));
        Assert.That(confirmedState.Element?.Id, Is.EqualTo("typing-target"));
        Assert.That(confirmedState.ControlState?.Identity, Is.GreaterThan(0));
        Assert.That(confirmedState.ControlState?.Attachment, Is.GreaterThan(0));
        Assert.That(Win32GubbTestSession.CanWaitForOrdinaryTextBoxState(confirmedState, null), Is.False);
    }

    [Test]
    public void Colour_picker_first_slider_click_applies_after_committing_hex_draft()
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true);
        var picker = new ColourPicker(new RgbColor(0, 0, 0));
        picker.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        picker.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(240));
        picker.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(240));
        fixture.Root.AddChild(picker);
        fixture.Window.PaintWithOutcome();

        ControlCoordinator controls = fixture.Window.Coordinator!;
        controls.SetKeyboardFocus(true);
        TextBox editor = picker.InternalChildren.OfType<TextBox>().Single();
        Assert.That(controls.SetKeyboardTarget(editor), Is.True);
        editor.Text = " #804020 ";
        Slider red = picker.TestingRedChannel;
        Assert.That(controls.TryGetDisplayBounds(red, out LogicalBounds sliderBounds), Is.True);
        double x = sliderBounds.X + sliderBounds.Width * 0.75;
        double y = sliderBounds.Y + sliderBounds.Height / 2;
        var changes = new List<RgbColor>();
        picker.SelectedColourChanged += (_, args) =>
        {
            changes.Add(args.NewColour);
            Assert.That(editor.Text,
                Is.EqualTo($"#{picker.SelectedColour.R:X2}{picker.SelectedColour.G:X2}{picker.SelectedColour.B:X2}"));
            Assert.That(picker.InternalChildren.OfType<Rectangle>().Single().Colour, Is.EqualTo(picker.SelectedColour));
        };

        fixture.Window.HandleInput(coordinator => Assert.That(coordinator.PointerPressed(x, y), Is.True));
        fixture.Window.HandleInput(coordinator => coordinator.PointerReleased(x, y));

        Assert.That(picker.SelectedColour.R, Is.GreaterThan(128));
        Assert.That(picker.SelectedColour.G, Is.EqualTo(64));
        Assert.That(picker.SelectedColour.B, Is.EqualTo(32));
        Assert.That(editor.Text, Is.EqualTo($"#{picker.SelectedColour.R:X2}4020"));
        Assert.That(changes, Has.Count.EqualTo(2));
        Assert.That(changes[0], Is.EqualTo(new RgbColor(128, 64, 32)));
        Assert.That(changes[1], Is.EqualTo(picker.SelectedColour));
    }

    [Test]
    public void Live_inspection_reads_safe_captions_and_skips_hidden_and_editor_text()
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true);
        var count = new Label { Id = "count", Text = "Count: 8" };
        count.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        count.LocalStyle.Set(LayoutProperties.MarginLeft, 250d);
        count.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        count.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        fixture.MainTarget.AddChild(count);

        var remove = new Button("Remove\titem\nDetails") { Id = "remove", IsEnabled = false };
        remove.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        remove.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        remove.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        fixture.MainTarget.AddChild(remove);

        var empty = new Label { Id = "empty", Text = string.Empty };
        fixture.MainTarget.AddChild(empty);

        var overLimit = new Button(new string('x', TestingProtocol.MaximumControlValueTextLength + 1))
        {
            Id = "over-limit"
        };
        overLimit.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        overLimit.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        overLimit.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        fixture.MainTarget.AddChild(overLimit);

        var hidden = new UiElement { Id = "hidden" };
        hidden.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
        hidden.AddChild(new Label { Id = "hidden-text", Text = "Do not disclose" });
        fixture.MainTarget.AddChild(hidden);

        var password = new TextBox { Id = "password", IsPassword = true };
        password.Text = "private value";
        fixture.MainTarget.AddChild(password);

        var firstScope = new UiInstance { Id = "first" };
        firstScope.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        firstScope.AddChild(new Label { Id = "duplicate", Text = "First copy" });
        fixture.MainTarget.AddChild(firstScope);
        var secondScope = new UiInstance { Id = "second" };
        secondScope.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        secondScope.AddChild(new Label { Id = "duplicate", Text = "Second copy" });
        fixture.MainTarget.AddChild(secondScope);
        fixture.Window.PaintWithOutcome();

        TestingRequest request = LiveInspectionRequest(new TestingLiveInspectionRequest(
            TestingProtocol.LiveInspectionWindowScopeName));
        TestingObservation observed = fixture.Window.ObserveForTesting("test-window", request, CancellationToken.None);
        Assert.That(observed.Status, Is.EqualTo("ok"));
        Assert.That(observed.LiveInspectionProtocol, Is.EqualTo(TestingProtocol.LiveInspectionProtocolName));
        TestingLiveInspectionPage page = observed.LiveInspection!;
        TestingLiveInspectionElement countRow = page.Elements.Single(element => element.Id == "count");
        Assert.That(countRow.CaptionStatus, Is.EqualTo("exact"));
        Assert.That(countRow.Caption, Is.EqualTo("Count: 8"));
        Assert.That(countRow.LogicalBounds, Is.Not.Null);
        Assert.That(countRow.ClippedBounds, Is.Not.Null);
        byte[] inspectionJson = JsonSerializer.SerializeToUtf8Bytes(observed);
        TestingObservation roundTrip = JsonSerializer.Deserialize<TestingObservation>(inspectionJson)!;
        TestingLiveInspectionElement roundTripCount = roundTrip.LiveInspection!.Elements.Single(element => element.Id == "count");
        Assert.That(roundTripCount.LogicalBounds!.Left, Is.EqualTo(250).Within(0.001));
        Assert.That(roundTripCount.LogicalBounds.Width, Is.EqualTo(100).Within(0.001));
        Assert.That(roundTripCount.ClippedBounds!.Width, Is.LessThan(roundTripCount.LogicalBounds.Width));

        TestingLiveInspectionElement removeRow = page.Elements.Single(element => element.Id == "remove");
        Assert.That(removeRow.Enabled, Is.False);
        Assert.That(removeRow.CaptionStatus, Is.EqualTo("exact"));
        Assert.That(removeRow.Caption, Is.EqualTo("Remove item"));
        TestingLiveInspectionElement emptyRow = page.Elements.Single(element => element.Id == "empty");
        Assert.That(emptyRow.CaptionStatus, Is.EqualTo("empty"));
        Assert.That(emptyRow.Caption, Is.Empty);
        TestingLiveInspectionElement overLimitRow = page.Elements.Single(element => element.Id == "over-limit");
        Assert.That(overLimitRow.CaptionStatus, Is.EqualTo("over-limit"));
        Assert.That(overLimitRow.Caption, Is.Null);
        TestingLiveInspectionElement hiddenRow = page.Elements.Single(element => element.Id == "hidden");
        Assert.That(hiddenRow.Visible, Is.False);
        Assert.That(hiddenRow.CaptionStatus, Is.EqualTo("hidden"));
        Assert.That(page.Elements.Any(element => element.Id == "hidden-text"), Is.False);
        TestingLiveInspectionElement passwordRow = page.Elements.Single(element => element.Id == "password");
        Assert.That(passwordRow.CaptionStatus, Is.EqualTo("omitted"));
        Assert.That(passwordRow.Caption, Is.Null);
        Assert.That(page.Elements.Where(element => element.Id == "duplicate").Select(element => element.Identity)
            .Distinct().ToArray(), Has.Length.EqualTo(2));

        TestingObservation byUniqueId = fixture.Window.ObserveForTesting("test-window",
            LiveInspectionRequest(new TestingLiveInspectionRequest(TestingProtocol.LiveInspectionSubtreeScopeName,
                TargetId: "count")), CancellationToken.None);
        Assert.That(byUniqueId.Status, Is.EqualTo("ok"));
        Assert.That(byUniqueId.LiveInspection!.Scope, Is.EqualTo(TestingProtocol.LiveInspectionSubtreeScopeName));
        Assert.That(byUniqueId.LiveInspection.Elements.Select(element => element.Id), Is.EqualTo(new[] { "count" }));

        TestingObservation duplicate = fixture.Window.ObserveForTesting("test-window",
            LiveInspectionRequest(new TestingLiveInspectionRequest(TestingProtocol.LiveInspectionSubtreeScopeName,
                TargetId: "duplicate")), CancellationToken.None);
        Assert.That(duplicate.Status, Is.EqualTo("ambiguous"));

        TestingObservation direct = fixture.Window.ObserveForTesting("test-window", new TestingRequest("count")
        {
            ControlStateProtocol = TestingProtocol.ControlStateProtocolName
        }, CancellationToken.None);
        Assert.That(direct.ControlState!.CaptionStatus, Is.EqualTo("exact"));
        Assert.That(direct.ControlState.Caption, Is.EqualTo(count.Text));

        TestingObservation directOverLimit = fixture.Window.ObserveForTesting("test-window", new TestingRequest("over-limit")
        {
            ControlStateProtocol = TestingProtocol.ControlStateProtocolName
        }, CancellationToken.None);
        Assert.That(directOverLimit.ControlState!.CaptionStatus, Is.EqualTo("over-limit"));
        Assert.That(directOverLimit.ControlState.Caption, Is.Null);

        static TestingRequest LiveInspectionRequest(TestingLiveInspectionRequest live) => new()
        {
            LiveInspectionProtocol = TestingProtocol.LiveInspectionProtocolName,
            LiveInspection = live
        };
    }

    [Test]
    public void Live_inspection_descends_hidden_parents_but_stops_at_display_none()
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true);
        var hiddenParent = new UiElement { Id = "hidden-parent" };
        hiddenParent.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        hiddenParent.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(300));
        hiddenParent.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(120));
        hiddenParent.LocalStyle.Set(StyleProperties.Visibility, VisibilityMode.Hidden);
        var inheritedHidden = new Label { Id = "inherited-hidden", Text = "private hidden caption" };
        var visibleButton = new Button("Open status notes") { Id = "open-status-notes" };
        visibleButton.LocalStyle.Set(StyleProperties.Visibility, VisibilityMode.Visible);
        visibleButton.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        visibleButton.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        visibleButton.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        var hiddenInspectable = new InspectableButton { Id = "hidden-inspectable" };
        hiddenInspectable.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        hiddenInspectable.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        hiddenInspectable.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        hiddenInspectable.LocalStyle.Set(StyleProperties.Visibility, VisibilityMode.Hidden);
        hiddenParent.AddChild(inheritedHidden);
        for (int index = 0; index < 40; index++)
        {
            var visibleText = new Label { Id = $"visible-text-{index}", Text = new string('x', 1800) };
            visibleText.LocalStyle.Set(StyleProperties.Visibility, VisibilityMode.Visible);
            hiddenParent.AddChild(visibleText);
        }
        hiddenParent.AddChild(visibleButton);
        fixture.MainTarget.AddChild(hiddenParent);
        fixture.MainTarget.AddChild(hiddenInspectable);
        var displayNone = new UiElement { Id = "display-none" };
        displayNone.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
        var displayNoneChild = new Button("Do not find") { Id = "display-none-child" };
        displayNoneChild.LocalStyle.Set(StyleProperties.Visibility, VisibilityMode.Visible);
        displayNone.AddChild(displayNoneChild);
        fixture.MainTarget.AddChild(displayNone);
        fixture.Window.PaintWithOutcome();

        int pageCount = 0;
        TestingLiveInspectionPage windowPage = ReadAllPages(TestingProtocol.LiveInspectionWindowScopeName);
        int windowPageCount = pageCount;
        TestingLiveInspectionElement parentRow = windowPage.Elements.Single(element => element.Id == "hidden-parent");
        TestingLiveInspectionElement hiddenRow = windowPage.Elements.Single(element => element.Id == "inherited-hidden");
        TestingLiveInspectionElement buttonRow = windowPage.Elements.Single(element => element.Id == "open-status-notes");
        Assert.That(parentRow.Visible, Is.False);
        Assert.That(hiddenRow.Visible, Is.False);
        Assert.That(hiddenRow.CaptionStatus, Is.EqualTo("hidden"));
        Assert.That(hiddenRow.Caption, Is.Null);
        Assert.That(hiddenRow.LogicalBounds, Is.Not.Null);
        Assert.That(hiddenRow.ClippedBounds, Is.Not.Null);
        Assert.That(buttonRow.Visible, Is.True);
        Assert.That(buttonRow.Caption, Is.EqualTo("Open status notes"));
        Assert.That(buttonRow.LogicalBounds, Is.Not.Null);
        TestingLiveInspectionElement hiddenActionRow = windowPage.Elements.Single(element => element.Id == "hidden-inspectable");
        Assert.That(hiddenActionRow.Visible, Is.False);
        Assert.That(hiddenActionRow.LogicalBounds, Is.Not.Null);

        TestingObservation hiddenState = fixture.Window.ObserveForTesting("test-window",
            new TestingRequest("hidden-inspectable")
            {
                ControlStateProtocol = TestingProtocol.ControlStateProtocolName
            }, CancellationToken.None);
        Assert.That(hiddenState.ControlState!.Visible, Is.False);
        Assert.That(hiddenState.ControlState.CaptionStatus, Is.EqualTo("hidden"));
        Assert.That(hiddenState.ControlState.Caption, Is.Null);
        Assert.That(hiddenState.ControlState.Bounds, Is.EqualTo(hiddenActionRow.LogicalBounds));
        Assert.That(hiddenState.ControlState.ClipBounds, Is.EqualTo(hiddenActionRow.ClippedBounds));
        Assert.That(hiddenState.ControlState.PointerCandidateEligible, Is.False);

        TestingObservation hiddenDetails = fixture.Window.ObserveForTesting("test-window",
            new TestingRequest("hidden-inspectable")
            {
                ControlInspectionProtocol = TestingProtocol.ControlInspectionProtocolName
            }, CancellationToken.None);
        Assert.That(hiddenDetails.Element!.Visible, Is.False);
        Assert.That(hiddenDetails.Element.Left, Is.Not.Null);
        TestingControlInspectionRegion hiddenRegion = hiddenDetails.ControlInspection!.Regions.Single();
        Assert.That(hiddenRegion.ClippedBounds, Is.Not.Null);
        TestingObservation hiddenHit = fixture.Window.ObserveForTesting("test-window",
            new TestingRequest(null, hiddenRegion.ClippedBounds!.Left + 1, hiddenRegion.ClippedBounds.Top + 1)
            {
                ExactTargetProtocol = TestingProtocol.ExactTargetProtocolName,
                ExactTarget = hiddenDetails.ExactTarget,
                ControlInspectionProtocol = TestingProtocol.ControlInspectionProtocolName,
                ControlInspectionRegionKey = "value-hit"
            }, CancellationToken.None);
        Assert.That(hiddenHit.Status, Is.EqualTo("unavailable"));
        Assert.That(hiddenHit.Element?.HitX, Is.Null);

        TestingLiveInspectionPage subtreePage = ReadAllPages(TestingProtocol.LiveInspectionSubtreeScopeName,
            parentRow.Identity, parentRow.Attachment);
        Assert.That(windowPageCount, Is.GreaterThan(1));
        Assert.That(pageCount, Is.GreaterThan(windowPageCount));
        TestingLiveInspectionElement subtreeButton = subtreePage.Elements.Single(element => element.Id == "open-status-notes");
        Assert.That(subtreeButton, Is.EqualTo(buttonRow));
        Assert.That(subtreePage.Elements.Any(element => element.Id == "inherited-hidden"), Is.True);

        TestingExactTargetReference exact = TestingElementReader.CreateExactTargetReference("test-window", fixture.Root, visibleButton);
        Assert.That(TestingElementReader.ResolveExactTarget(fixture.Root, "test-window", exact, CancellationToken.None,
            out UiElement? exactTarget, out string? exactDetail), Is.Null, exactDetail);
        Assert.That(exactTarget, Is.SameAs(visibleButton));
        TestingObservation direct = fixture.Window.ObserveForTesting("test-window", new TestingRequest("open-status-notes")
        {
            ControlInspectionProtocol = TestingProtocol.ControlInspectionProtocolName
        }, CancellationToken.None);
        Assert.That(direct.Status, Is.EqualTo("ok"));
        Assert.That(direct.Element!.Visible, Is.True);
        Assert.That(direct.ControlInspection!.Status, Is.EqualTo("ok"));

        TestingObservation hiddenScoped = fixture.Window.ObserveForTesting("test-window", LiveInspectionRequest(
            new TestingLiveInspectionRequest(TestingProtocol.LiveInspectionSubtreeScopeName,
                TargetId: "display-none-child")), CancellationToken.None);
        Assert.That(hiddenScoped.Status, Is.EqualTo("ok"));
        Assert.That(hiddenScoped.LiveInspection!.Elements.Select(element => element.Id), Is.EqualTo(new[] { "display-none-child" }));
        Assert.That(hiddenScoped.LiveInspection.Elements[0].Visible, Is.False);
        Assert.That(hiddenScoped.LiveInspection.Elements[0].LogicalBounds, Is.Null);
        Assert.That(hiddenScoped.LiveInspection.Elements[0].ClippedBounds, Is.Null);
        TestingObservation displayNoneState = fixture.Window.ObserveForTesting("test-window",
            new TestingRequest("display-none-child")
            {
                ControlStateProtocol = TestingProtocol.ControlStateProtocolName
            }, CancellationToken.None);
        Assert.That(displayNoneState.ControlState!.Visible, Is.False);
        Assert.That(displayNoneState.ControlState.Bounds, Is.Null);
        Assert.That(displayNoneState.ControlState.ClipBounds, Is.Null);
        var displayNonePin = TestingElementReader.CreateExactTargetReference("test-window", fixture.Root, displayNoneChild);
        Assert.That(TestingElementReader.ResolveExactTarget(fixture.Root, "test-window", displayNonePin,
            CancellationToken.None, out _, out _), Is.EqualTo("stale"));

        hiddenParent.RemoveChild(visibleButton);
        var replacement = new Button("Open status notes") { Id = "open-status-notes" };
        replacement.LocalStyle.Set(StyleProperties.Visibility, VisibilityMode.Visible);
        hiddenParent.AddChild(replacement);
        fixture.Window.PaintWithOutcome();
        Assert.That(TestingElementReader.ResolveExactTarget(fixture.Root, "test-window", exact,
            CancellationToken.None, out _, out _), Is.EqualTo("stale"));

        TestingLiveInspectionPage ReadAllPages(string scope, long? rootIdentity = null, long? rootAttachment = null)
        {
            var elements = new List<TestingLiveInspectionElement>();
            TestingLiveInspectionPage? lastPage = null;
            while (true)
            {
                TestingLiveInspectionRequest liveRequest = lastPage is null
                    ? new TestingLiveInspectionRequest(scope, rootIdentity, rootAttachment)
                    : new TestingLiveInspectionRequest(scope, lastPage.RootIdentity, lastPage.RootAttachment,
                        ContinuationIdentity: lastPage.ContinuationIdentity,
                        ContinuationAttachment: lastPage.ContinuationAttachment);
                TestingObservation observation = fixture.Window.ObserveForTesting("test-window", LiveInspectionRequest(liveRequest),
                    CancellationToken.None);
                Assert.That(observation.Status, Is.EqualTo("ok"), observation.Detail);
                pageCount++;
                lastPage = observation.LiveInspection!;
                elements.AddRange(lastPage.Elements);
                if (!lastPage.HasMore) break;
            }
            return lastPage! with { Elements = elements };
        }

        static TestingRequest LiveInspectionRequest(TestingLiveInspectionRequest live) => new()
        {
            LiveInspectionProtocol = TestingProtocol.LiveInspectionProtocolName,
            LiveInspection = live
        };
    }

    [Test]
    public void Control_inspection_returns_the_current_element_and_reads_only_on_request()
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true);
        var probe = new InspectableButton { Id = "inspectable" };
        probe.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        probe.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        probe.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        probe.LocalStyle.Set(LayoutProperties.MarginLeft, 260d);
        fixture.MainTarget.AddChild(probe);
        fixture.Window.PaintWithOutcome();

        TestingObservation ordinary = fixture.Window.ObserveForTesting("test-window",
            new TestingRequest("inspectable"), CancellationToken.None);
        Assert.That(ordinary.Status, Is.EqualTo("ok"));
        Assert.That(probe.ReadCount, Is.Zero);

        TestingObservation observed = fixture.Window.ObserveForTesting("test-window",
            new TestingRequest("inspectable")
            {
                ControlInspectionProtocol = TestingProtocol.ControlInspectionProtocolName
            }, CancellationToken.None);
        Assert.That(observed.Status, Is.EqualTo("ok"));
        Assert.That(observed.Window?.Id, Is.EqualTo("test-window"));
        Assert.That(observed.Element?.Id, Is.EqualTo("inspectable"));
        Assert.That(observed.ExactTarget?.WindowId, Is.EqualTo("test-window"));
        Assert.That(observed.ControlInspection?.Status, Is.EqualTo("ok"));
        Assert.That(probe.ReadCount, Is.EqualTo(1));

        byte[] json = JsonSerializer.SerializeToUtf8Bytes(observed);
        Assert.That(json.Length, Is.LessThanOrEqualTo(TestingProtocol.MaximumPayload));
        TestingObservation roundTrip = JsonSerializer.Deserialize<TestingObservation>(json)!;
        Assert.That(roundTrip.Element?.Left, Is.GreaterThan(0));
        Assert.That(roundTrip.Element?.Width, Is.EqualTo(60).Within(0.001));
        Assert.That(roundTrip.ControlInspection?.Values.Single().Name, Is.EqualTo("value"));
    }

    [Test]
    public void Control_inspection_rejects_mixed_modes_and_reports_callback_detachment()
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true);
        var probe = new InspectableButton { Id = "inspectable" };
        probe.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        probe.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        probe.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        fixture.MainTarget.AddChild(probe);
        fixture.Window.PaintWithOutcome();

        TestingObservation invalid = fixture.Window.ObserveForTesting("test-window",
            new TestingRequest("inspectable")
            {
                ControlInspectionProtocol = TestingProtocol.ControlInspectionProtocolName,
                X = 1
            }, CancellationToken.None);
        Assert.That(invalid.Status, Is.EqualTo("invalid"));

        probe.DetachDuringInspection = true;
        TestingObservation stale = fixture.Window.ObserveForTesting("test-window",
            new TestingRequest("inspectable")
            {
                ControlInspectionProtocol = TestingProtocol.ControlInspectionProtocolName
            }, CancellationToken.None);
        Assert.That(stale.Status, Is.EqualTo("stale"));
        Assert.That(stale.Window?.Id, Is.EqualTo("test-window"));
        Assert.That(stale.Element?.Id, Is.EqualTo("inspectable"));
        Assert.That(stale.ExactTarget, Is.Not.Null);
    }

    [Test]
    public void Control_inspection_region_reports_clipping_and_admits_only_a_live_interior_hit()
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true);
        fixture.MainTarget.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(80));
        var probe = new InspectableButton { Id = "inspectable" };
        probe.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        probe.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(80));
        probe.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        probe.LocalStyle.Set(LayoutProperties.MarginLeft, 255d);
        probe.LocalStyle.Set(LayoutProperties.PaddingLeft, 0d);
        probe.LocalStyle.Set(LayoutProperties.PaddingRight, 0d);
        fixture.MainTarget.AddChild(probe);
        fixture.Window.HandleInput(coordinator => coordinator.SetKeyboardFocus(true));
        fixture.Window.PaintWithOutcome();

        TestingObservation ordinary = fixture.Window.ObserveForTesting("test-window",
            new TestingRequest("inspectable")
            {
                ControlInspectionProtocol = TestingProtocol.ControlInspectionProtocolName
            }, CancellationToken.None);
        TestingExactTargetReference pin = ordinary.ExactTarget!;
        TestingControlInspectionRegion described = ordinary.ControlInspection!.Regions.Single(region => region.Name == "value-hit");
        Assert.That(described.LocalBounds.Left, Is.EqualTo(60));
        Assert.That(described.LocalBounds.Width, Is.EqualTo(30));
        Assert.That(described.ClippedBounds, Is.Not.Null);
        Assert.That(described.ClippedBounds!.Left, Is.EqualTo(316).Within(0.001));
        Assert.That(described.ClippedBounds.Width, Is.EqualTo(4).Within(0.001));

        TestingObservation admitted = fixture.Window.ObserveForTesting("test-window",
            RegionRequest(pin, "value-hit", 318, 20), CancellationToken.None);
        Assert.That(admitted.Status, Is.EqualTo("ok"));
        Assert.That(admitted.ControlInspectionRegionKey, Is.EqualTo("value-hit"));
        Assert.That(admitted.Element?.HitX, Is.EqualTo(318));
        Assert.That(admitted.ControlInspection!.Values, Is.Empty);
        Assert.That(admitted.ControlInspection.Regions.Single().ClippedBounds?.Width, Is.EqualTo(4).Within(0.001));

        TestingObservation leadingEdge = fixture.Window.ObserveForTesting("test-window",
            RegionRequest(pin, "value-hit", 316, 20), CancellationToken.None);
        Assert.That(leadingEdge.Status, Is.EqualTo("unavailable"));
        Assert.That(leadingEdge.Element?.HitX, Is.Null);

        probe.IsEnabled = false;
        fixture.Window.PaintWithOutcome();
        TestingObservation disabled = fixture.Window.ObserveForTesting("test-window",
            RegionRequest(pin, "value-hit", 317.5, 20), CancellationToken.None);
        Assert.That(disabled.Status, Is.EqualTo("unavailable"));
        Assert.That(disabled.ControlInspectionRegionKey, Is.EqualTo("value-hit"));

        static TestingRequest RegionRequest(TestingExactTargetReference reference, string key, double x, double y) => new(null, x, y)
        {
            ExactTargetProtocol = TestingProtocol.ExactTargetProtocolName,
            ExactTarget = reference,
            ControlInspectionProtocol = TestingProtocol.ControlInspectionProtocolName,
            ControlInspectionRegionKey = key
        };
    }

    [Test]
    public void Control_inspection_region_uses_projected_content_and_hit_coordinates()
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true);
        fixture.MainTarget.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(80));
        var probe = new InspectableButton { Id = "transformed-inspectable" };
        probe.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        probe.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(80));
        probe.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        probe.LocalStyle.Set(LayoutProperties.PaddingLeft, 0d);
        probe.LocalStyle.Set(LayoutProperties.PaddingRight, 0d);
        probe.LocalStyle.Set(StyleProperties.Transform, new TransformList(
            TransformOperation.Translate(TransformLength.Pixels(50), TransformLength.Pixels(0)),
            TransformOperation.Scale(2, 1)));
        fixture.MainTarget.AddChild(probe);
        fixture.Window.HandleInput(coordinator => coordinator.SetKeyboardFocus(true));
        fixture.Window.PaintWithOutcome();

        TestingObservation observation = fixture.Window.ObserveForTesting("test-window",
            new TestingRequest("transformed-inspectable")
            {
                ControlInspectionProtocol = TestingProtocol.ControlInspectionProtocolName
            }, CancellationToken.None);
        Assert.That(observation.Status, Is.EqualTo("ok"));
        Assert.That(observation.Element?.Left, Is.GreaterThan(0));
        TestingControlInspectionRegion region = observation.ControlInspection!.Regions.Single(value => value.Name == "value-hit");
        Assert.That(region.LocalBounds.Left, Is.EqualTo(60));
        Assert.That(region.ClippedBounds, Is.Not.Null);
        Assert.That(region.ClippedBounds!.Width, Is.GreaterThan(0));

        TestingExactTargetReference pin = observation.ExactTarget!;
        double hitX = region.ClippedBounds.Left + region.ClippedBounds.Width / 2;
        double hitY = region.ClippedBounds.Top + region.ClippedBounds.Height / 2;
        TestingObservation hit = fixture.Window.ObserveForTesting("test-window",
            new TestingRequest(null, hitX, hitY)
            {
                ExactTargetProtocol = TestingProtocol.ExactTargetProtocolName,
                ExactTarget = pin,
                ControlInspectionProtocol = TestingProtocol.ControlInspectionProtocolName,
                ControlInspectionRegionKey = "value-hit"
            }, CancellationToken.None);

        Assert.That(hit.Status, Is.EqualTo("ok"));
        Assert.That(hit.ControlInspectionRegionKey, Is.EqualTo("value-hit"));
        Assert.That(hit.Element?.HitX, Is.EqualTo(hitX));
    }

    [Test]
    public void Control_inspection_region_distinguishes_missing_duplicate_and_stale_targets()
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true);
        var probe = new InspectableButton { Id = "inspectable" };
        probe.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        probe.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        probe.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        fixture.MainTarget.AddChild(probe);
        fixture.Window.PaintWithOutcome();

        TestingObservation observed = fixture.Window.ObserveForTesting("test-window",
            new TestingRequest("inspectable")
            {
                ControlInspectionProtocol = TestingProtocol.ControlInspectionProtocolName
            }, CancellationToken.None);
        TestingExactTargetReference pin = observed.ExactTarget!;

        TestingObservation missing = fixture.Window.ObserveForTesting("test-window",
            RegionRequest(pin, "missing", null, null), CancellationToken.None);
        Assert.That(missing.Status, Is.EqualTo("missing"));
        Assert.That(missing.ExactTarget, Is.EqualTo(pin));

        probe.DuplicateRegionDeclaration = true;
        TestingObservation duplicate = fixture.Window.ObserveForTesting("test-window",
            RegionRequest(pin, "value-hit", null, null), CancellationToken.None);
        Assert.That(duplicate.Status, Is.EqualTo("ambiguous"));
        Assert.That(duplicate.ControlInspectionRegionKey, Is.EqualTo("value-hit"));
        Assert.That(duplicate.ExactTarget, Is.EqualTo(pin));

        probe.DuplicateRegionDeclaration = false;
        probe.DetachDuringInspection = true;
        TestingObservation stale = fixture.Window.ObserveForTesting("test-window",
            RegionRequest(pin, "value-hit", null, null), CancellationToken.None);
        Assert.That(stale.Status, Is.EqualTo("stale"));
        Assert.That(stale.ControlInspectionRegionKey, Is.EqualTo("value-hit"));
        Assert.That(stale.ExactTarget, Is.EqualTo(pin));

        static TestingRequest RegionRequest(TestingExactTargetReference reference, string key, double? x, double? y) => new(null, x, y)
        {
            ExactTargetProtocol = TestingProtocol.ExactTargetProtocolName,
            ExactTarget = reference,
            ControlInspectionProtocol = TestingProtocol.ControlInspectionProtocolName,
            ControlInspectionRegionKey = key
        };
    }

    [Test]
    public void Rating_region_uses_resized_equal_cell_and_ordinary_pointer_activation()
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true);
        fixture.MainTarget.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(80));
        var scope = new UiInstance { Id = "rating-scope" };
        scope.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        scope.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        var rating = new RegionRating { Id = "rating" };
        rating.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        rating.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        scope.AddChild(rating);
        fixture.MainTarget.AddChild(scope);
        fixture.Window.HandleInput(coordinator => coordinator.SetKeyboardFocus(true));
        fixture.Window.PaintWithOutcome();

        TestingObservation tree = fixture.Window.ObserveForTesting("test-window", new TestingRequest
        {
            LiveInspectionProtocol = TestingProtocol.LiveInspectionProtocolName,
            LiveInspection = new TestingLiveInspectionRequest(TestingProtocol.LiveInspectionSubtreeScopeName,
                TargetId: "rating-scope")
        }, CancellationToken.None);
        TestingLiveInspectionPage page = tree.LiveInspection!;
        TestingLiveInspectionElement row = page.Elements.Single(element => element.Id == "rating");
        TestingExactTargetReference pin = new("test-window", page.Scope, page.RootIdentity, page.RootAttachment,
            row.Identity, row.Attachment, row.ParentIdentity, row.NearestInstanceIdentity);

        TestingObservation initial = fixture.Window.ObserveForTesting("test-window",
            new TestingRequest
            {
                ExactTargetProtocol = TestingProtocol.ExactTargetProtocolName,
                ExactTarget = pin,
                ControlInspectionProtocol = TestingProtocol.ControlInspectionProtocolName
            }, CancellationToken.None);
        TestingControlInspectionRegion initialFourth = initial.ControlInspection!.Regions.Single(region => region.Name == "star-4");
        Assert.That(initialFourth.LocalBounds.Left, Is.EqualTo(192).Within(0.001));
        Assert.That(initialFourth.LocalBounds.Width, Is.EqualTo(64).Within(0.001));

        WindowGeometry resized = new(new LogicalBounds(0, 0, 200, 240), 1.25);
        fixture.Native.SetGeometry(resized);
        fixture.Window.OnGeometryChanged();
        fixture.Window.PaintWithOutcome();

        TestingRequest fourthStar = new(null, 150, 16)
        {
            ExactTargetProtocol = TestingProtocol.ExactTargetProtocolName,
            ExactTarget = pin,
            ControlInspectionProtocol = TestingProtocol.ControlInspectionProtocolName,
            ControlInspectionRegionKey = "star-4"
        };
        TestingObservation edge = fixture.Window.ObserveForTesting("test-window",
            fourthStar with { X = 120 }, CancellationToken.None);
        Assert.That(edge.Status, Is.EqualTo("unavailable"));

        TestingObservation selected = fixture.Window.ObserveForTesting("test-window", fourthStar,
            CancellationToken.None);
        Assert.That(selected.Status, Is.EqualTo("ok"));
        Assert.That(selected.Element?.HitX, Is.EqualTo(150));
        Assert.That(selected.ControlInspection!.Regions.Single().LocalBounds.Left, Is.EqualTo(120).Within(0.001));

        double admittedX = selected.Element!.HitX!.Value;
        double admittedY = selected.Element.HitY!.Value;
        Assert.That(fixture.Window.RouteOrdinaryPointerDown(admittedX, admittedY,
            new MenuPointerButton(MenuPointerButtonKind.Left)), Is.False);
        fixture.Window.HandleInput(coordinator =>
        {
            Assert.That(coordinator.PointerPressed(admittedX, admittedY), Is.True);
            coordinator.PointerReleased(admittedX, admittedY);
        });
        Assert.That(rating.Score, Is.EqualTo(4), "The admitted off-centre point must commit the requested cell through ordinary custom-control input.");
    }

    [Test]
    public void Transformed_custom_control_activation_receives_source_local_pointer_position()
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true);
        fixture.MainTarget.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(80));
        var rating = new RegionRating { Id = "transformed-rating" };
        rating.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        rating.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(200));
        rating.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        rating.LocalStyle.Set(StyleProperties.Transform, new TransformList(
            TransformOperation.Translate(TransformLength.Pixels(40), TransformLength.Pixels(0)),
            TransformOperation.Scale(2, 1)));
        fixture.MainTarget.AddChild(rating);
        fixture.Window.HandleInput(coordinator => coordinator.SetKeyboardFocus(true));
        fixture.Window.PaintWithOutcome();

        int activated = 0;
        rating.Activated += (_, _) => activated++;
        fixture.Window.HandleInput(coordinator =>
        {
            Assert.That(coordinator.PointerPressed(270, 16), Is.True);
            coordinator.PointerReleased(270, 16);
        });

        Assert.That(rating.Score, Is.EqualTo(5));
        Assert.That(activated, Is.EqualTo(1));

        fixture.Window.HandleInput(coordinator =>
        {
            Assert.That(coordinator.PointerPressed(270, 16), Is.True);
            coordinator.PointerReleased(500, 16);
        });
        Assert.That((rating.Score, activated), Is.EqualTo((5, 1)),
            "Releasing outside the clipped control must not dispatch any activation.");

        fixture.Window.HandleInput(coordinator =>
        {
            Assert.That(coordinator.PointerPressed(270, 16), Is.True);
            rating.LocalStyle.Set(StyleProperties.Transform,
                new TransformList(TransformOperation.Scale(0, 1)));
            coordinator.PointerReleased(270, 16);
        });
        Assert.That((rating.Score, activated), Is.EqualTo((5, 1)),
            "A non-invertible transform installed while pressed must not turn release into keyboard activation.");

        rating.LocalStyle.Set(StyleProperties.Transform, new TransformList(
            TransformOperation.Translate(TransformLength.Pixels(40), TransformLength.Pixels(0)),
            TransformOperation.Scale(2, 1)));
        fixture.Window.PaintWithOutcome();
        fixture.Window.HandleInput(coordinator =>
        {
            Assert.That(coordinator.PointerPressed(270, 16), Is.True);
            coordinator.PointerReleased(270, 16);
        });
        Assert.That((rating.Score, activated), Is.EqualTo((5, 2)),
            "A later valid pointer activation remains available after both refused releases.");
    }

    [Test]
    public void Live_inspection_pages_by_escaped_utf8_and_rejects_a_removed_continuation()
    {
        var native = new FakeX11InspectionNativeWindow();
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true, nativeWindow: native);
        var labels = new List<Label>();
        var firstLabel = new Label
        {
            Id = "large-first",
            Text = new string('\\', TestingProtocol.MaximumTextStateLength)
        };
        fixture.MainTarget.AddChild(firstLabel);
        labels.Add(firstLabel);
        for (int index = 0; index < 200; index++)
        {
            var label = new Label { Id = $"short-{index}", Text = new string('\\', 24) };
            fixture.MainTarget.AddChild(label);
            labels.Add(label);
        }
        var lastLabel = new Label
        {
            Id = "large-last",
            Text = new string('\\', TestingProtocol.MaximumTextStateLength)
        };
        fixture.MainTarget.AddChild(lastLabel);
        labels.Add(lastLabel);
        fixture.Window.PaintWithOutcome();

        TestingObservation first = fixture.Window.ObserveForTesting("test-window", new TestingRequest
        {
            LiveInspectionProtocol = TestingProtocol.LiveInspectionProtocolName,
            LiveInspection = new TestingLiveInspectionRequest(TestingProtocol.LiveInspectionWindowScopeName)
        }, CancellationToken.None);
        Assert.That(first.Status, Is.EqualTo("ok"));
        Assert.That(first.X11, Is.Not.Null);
        Assert.That(native.ObservationCount, Is.EqualTo(1));
        int expectedObservationCount = 1;
        TestingLiveInspectionPage firstPage = first.LiveInspection!;
        Assert.That(firstPage.HasMore, Is.True);
        Assert.That(firstPage.Elements, Is.Not.Empty);
        Assert.That(JsonSerializer.SerializeToUtf8Bytes(first).Length, Is.LessThanOrEqualTo(TestingProtocol.MaximumPayload));
        TestingLiveInspectionElement shortRow = firstPage.Elements.First(element => element.Id == "short-0");
        Assert.That(JsonSerializer.SerializeToUtf8Bytes(first.X11).Length,
            Is.GreaterThan(JsonSerializer.SerializeToUtf8Bytes(shortRow).Length));
        TestingLiveInspectionPage page = firstPage;
        while (page.HasMore)
        {
            TestingObservation next = fixture.Window.ObserveForTesting("test-window", new TestingRequest
            {
                LiveInspectionProtocol = TestingProtocol.LiveInspectionProtocolName,
                LiveInspection = new TestingLiveInspectionRequest(TestingProtocol.LiveInspectionWindowScopeName,
                    page.RootIdentity, page.RootAttachment, ContinuationIdentity: page.ContinuationIdentity,
                    ContinuationAttachment: page.ContinuationAttachment)
            }, CancellationToken.None);
            Assert.That(next.Status, Is.EqualTo("ok"));
            Assert.That(JsonSerializer.SerializeToUtf8Bytes(next).Length, Is.LessThanOrEqualTo(TestingProtocol.MaximumPayload));
            expectedObservationCount++;
            Assert.That(native.ObservationCount, Is.EqualTo(expectedObservationCount));
            page = next.LiveInspection!;
        }

        TestingLiveInspectionElement continuation = firstPage.Elements[^1];
        Label removed = labels.Single(label => TestingElementReader.TestingIdentity(label) == continuation.Identity);
        Assert.That(ReferenceEquals(removed.Parent, fixture.MainTarget), Is.True);
        fixture.MainTarget.RemoveChild(removed);
        fixture.Window.PaintWithOutcome();

        TestingObservation stale = fixture.Window.ObserveForTesting("test-window", new TestingRequest
        {
            LiveInspectionProtocol = TestingProtocol.LiveInspectionProtocolName,
            LiveInspection = new TestingLiveInspectionRequest(TestingProtocol.LiveInspectionWindowScopeName,
                firstPage.RootIdentity, firstPage.RootAttachment, ContinuationIdentity: continuation.Identity,
                ContinuationAttachment: continuation.Attachment)
        }, CancellationToken.None);
        Assert.That(stale.Status, Is.EqualTo("stale"));
        Assert.That(stale.LiveInspectionProtocol, Is.EqualTo(TestingProtocol.LiveInspectionProtocolName));
        Assert.That(stale.X11, Is.Not.Null);
        expectedObservationCount++;
        Assert.That(native.ObservationCount, Is.EqualTo(expectedObservationCount));
    }

    [Test]
    public void Control_inspection_sizes_details_with_the_current_x11_observation()
    {
        var native = new FakeX11InspectionNativeWindow { RequestedTitle = new string('t', 10_200) };
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true, nativeWindow: native);
        var probe = new ManyValueInspectableButton(246) { Id = "large-inspection" };
        probe.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        probe.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        probe.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        fixture.MainTarget.AddChild(probe);
        fixture.Window.PaintWithOutcome();

        TestingObservation nearLimit = fixture.Window.ObserveForTesting("test-window",
            new TestingRequest("large-inspection")
            {
                ControlInspectionProtocol = TestingProtocol.ControlInspectionProtocolName
            }, CancellationToken.None);
        int nearLimitLength = JsonSerializer.SerializeToUtf8Bytes(nearLimit).Length;
        Assert.That(nearLimit.Status, Is.EqualTo("ok"));
        Assert.That(nearLimit.ControlInspection!.Status, Is.EqualTo("ok"));
        Assert.That(nearLimit.ControlInspection.Values, Has.Count.EqualTo(246));
        Assert.That(nearLimitLength, Is.LessThanOrEqualTo(TestingProtocol.MaximumPayload));
        Assert.That(nearLimitLength, Is.GreaterThan(TestingProtocol.MaximumPayload - 2_000));
        Assert.That(native.ObservationCount, Is.EqualTo(1));

        native.RequestedTitle = new string('t', 12_500);
        TestingObservation oversized = fixture.Window.ObserveForTesting("test-window",
            new TestingRequest("large-inspection")
            {
                ControlInspectionProtocol = TestingProtocol.ControlInspectionProtocolName
            }, CancellationToken.None);
        Assert.That(native.ObservationCount, Is.EqualTo(2));
        Assert.That(oversized.ControlInspection!.Status, Is.EqualTo("failed"));
        Assert.That(oversized.ControlInspection.Detail,
            Is.EqualTo("The selected control's inspection values exceed the protocol message limit."));
        Assert.That(JsonSerializer.SerializeToUtf8Bytes(oversized).Length,
            Is.LessThanOrEqualTo(TestingProtocol.MaximumPayload));

        TestingObservation unboundedDetails = oversized with
        {
            ControlInspection = nearLimit.ControlInspection!
        };
        Assert.That(JsonSerializer.SerializeToUtf8Bytes(unboundedDetails with { X11 = null }).Length,
            Is.LessThanOrEqualTo(TestingProtocol.MaximumPayload));
        Assert.That(JsonSerializer.SerializeToUtf8Bytes(unboundedDetails).Length,
            Is.GreaterThan(TestingProtocol.MaximumPayload));
    }

    [Test]
    public void Exact_inspection_target_pins_repeated_row_action_and_rejects_changed_caption_or_owner()
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true);
        var firstOwner = new UiInstance { Id = "tag-editor" };
        firstOwner.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var secondOwner = new UiInstance { Id = "other-editor" };
        secondOwner.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var row = new UiElement { Tag = "div" };
        row.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var lunch = new Label { Text = "lunch" };
        var firstRemove = new Button("Remove") { IsEnabled = false };
        var secondRemove = new Button("Remove");
        var clippedRemove = new Button("Remove");
        clippedRemove.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        clippedRemove.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(80));
        clippedRemove.LocalStyle.Set(LayoutProperties.MarginLeft, 500d);
        row.AddChild(lunch);
        row.AddChild(firstRemove);
        row.AddChild(secondRemove);
        row.AddChild(clippedRemove);
        firstOwner.AddChild(row);
        fixture.MainTarget.AddChild(firstOwner);
        fixture.MainTarget.AddChild(secondOwner);
        fixture.Window.PaintWithOutcome();

        TestingLiveInspectionPage page = fixture.Window.ObserveForTesting("test-window", LiveInspectionRequest(
            new TestingLiveInspectionRequest(TestingProtocol.LiveInspectionWindowScopeName)), CancellationToken.None)
            .LiveInspection!;
        TestingLiveInspectionElement target = page.Elements.Single(element =>
            element.Identity == TestingElementReader.TestingIdentity(secondRemove));
        TestingLiveInspectionElement marker = page.Elements.Single(element =>
            element.Identity == TestingElementReader.TestingIdentity(lunch));
        TestingExactTargetReference reference = Exact(target, marker, TestingProtocol.ExactTargetSameRowRelation);

        TestingObservation selected = fixture.Window.ObserveForTesting("test-window", ExactRequest(reference), CancellationToken.None);
        Assert.That(selected.Status, Is.EqualTo("ok"));
        Assert.That(selected.ExactTargetProtocol, Is.EqualTo(TestingProtocol.ExactTargetProtocolName));
        Assert.That(selected.ExactTarget, Is.EqualTo(reference));
        Assert.That(selected.Element!.Id, Is.Null);
        Assert.That(selected.Element.Kind, Is.EqualTo("Button"));
        TestingObservation wrongId = fixture.Window.ObserveForTesting("test-window", ExactRequest(reference) with
        {
            Id = "a-different-element"
        }, CancellationToken.None);
        Assert.That(wrongId.Status, Is.EqualTo("stale"));

        TestingLiveInspectionElement disabledTarget = page.Elements.Single(element =>
            element.Identity == TestingElementReader.TestingIdentity(firstRemove));
        TestingExactTargetReference disabledReference = Exact(disabledTarget, marker, TestingProtocol.ExactTargetSameRowRelation);
        TestingObservation disabled = fixture.Window.ObserveForTesting("test-window", ExactRequest(disabledReference) with
        {
            ControlStateProtocol = TestingProtocol.ControlStateProtocolName
        }, CancellationToken.None);
        Assert.That(disabled.Status, Is.EqualTo("ok"));
        Assert.That(disabled.ControlState!.Enabled, Is.False);
        Assert.That(disabled.ControlState.PointerCandidateEligible, Is.False);

        TestingLiveInspectionElement clippedTarget = page.Elements.Single(element =>
            element.Identity == TestingElementReader.TestingIdentity(clippedRemove));
        TestingObservation clipped = fixture.Window.ObserveForTesting("test-window",
            ExactRequest(Exact(clippedTarget, marker, TestingProtocol.ExactTargetSameRowRelation)) with
            {
                ControlStateProtocol = TestingProtocol.ControlStateProtocolName
            }, CancellationToken.None);
        Assert.That(clipped.Status, Is.EqualTo("ok"));
        Assert.That(clipped.ControlState!.ClipBounds, Is.Not.Null);
        Assert.That(clipped.ControlState.ClipBounds!.Width, Is.EqualTo(0));
        Assert.That(clipped.ControlState.PointerCandidateEligible, Is.False);

        lunch.Text = "lunch updated";
        fixture.Window.PaintWithOutcome();
        TestingObservation changedCaption = fixture.Window.ObserveForTesting("test-window", ExactRequest(reference), CancellationToken.None);
        Assert.That(changedCaption.Status, Is.EqualTo("stale"));
        Assert.That(changedCaption.ExactTarget, Is.EqualTo(reference));

        lunch.Text = "lunch";
        row.RemoveChild(secondRemove);
        row.AddChild(new Button("Remove"));
        fixture.Window.PaintWithOutcome();
        TestingObservation replacedTarget = fixture.Window.ObserveForTesting("test-window", ExactRequest(reference), CancellationToken.None);
        Assert.That(replacedTarget.Status, Is.EqualTo("stale"));
        Assert.That(replacedTarget.ExactTarget, Is.EqualTo(reference));

        firstOwner.RemoveChild(row);
        secondOwner.AddChild(row);
        fixture.Window.PaintWithOutcome();
        TestingObservation changedOwner = fixture.Window.ObserveForTesting("test-window", ExactRequest(reference), CancellationToken.None);
        Assert.That(changedOwner.Status, Is.EqualTo("stale"));
        Assert.That(changedOwner.ExactTarget, Is.EqualTo(reference));

        static TestingRequest LiveInspectionRequest(TestingLiveInspectionRequest request) => new()
        {
            LiveInspectionProtocol = TestingProtocol.LiveInspectionProtocolName,
            LiveInspection = request
        };

        static TestingRequest ExactRequest(TestingExactTargetReference reference) => new()
        {
            ExactTargetProtocol = TestingProtocol.ExactTargetProtocolName,
            ExactTarget = reference
        };

        TestingExactTargetReference Exact(TestingLiveInspectionElement target, TestingLiveInspectionElement marker,
            string relation) => new("test-window", page.Scope, page.RootIdentity, page.RootAttachment,
                target.Identity, target.Attachment, target.ParentIdentity, target.NearestInstanceIdentity,
                new TestingExactTargetMarker(marker.Identity, marker.Attachment, marker.Caption!, relation));
    }

    [Test]
    public void Exact_inspection_target_reads_the_observed_following_text_box_and_associated_label_target()
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true);
        var firstAddress = new UiInstance { Id = "first-address" };
        firstAddress.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var firstTownLabel = new Label { Text = "Town" };
        var firstTown = new TextBox { Text = "North" };
        firstAddress.AddChild(new Label { Text = "Street" });
        firstAddress.AddChild(new TextBox { Text = "One Road" });
        firstAddress.AddChild(firstTownLabel);
        firstAddress.AddChild(firstTown);
        var nextAddressLabel = new Label { Text = "Region" };
        firstAddress.AddChild(nextAddressLabel);

        var secondAddress = new UiInstance { Id = "second-address" };
        secondAddress.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var secondTownLabel = new Label { Text = "Town" };
        var secondTown = new TextBox { Text = "South" };
        secondAddress.AddChild(new Label { Text = "Street" });
        secondAddress.AddChild(new TextBox { Text = "Two Road" });
        secondAddress.AddChild(secondTownLabel);
        secondAddress.AddChild(secondTown);

        var associatedLabel = new Label { Text = "Area", Target = secondTown };
        secondAddress.AddChild(associatedLabel);
        fixture.MainTarget.AddChild(firstAddress);
        fixture.MainTarget.AddChild(secondAddress);
        fixture.Window.PaintWithOutcome();

        TestingLiveInspectionPage page = fixture.Window.ObserveForTesting("test-window", LiveInspectionRequest(),
            CancellationToken.None).LiveInspection!;
        TestingLiveInspectionElement townLabel = Element(page, firstTownLabel);
        TestingLiveInspectionElement townTarget = Element(page, firstTown);
        TestingExactTargetReference townReference = Exact(townTarget, townLabel,
            TestingProtocol.ExactTargetFollowingTextBoxRelation);
        TestingObservation town = fixture.Window.ObserveForTesting("test-window", ExactRequest(townReference) with
        {
            TextStateProtocol = TestingProtocol.TextStateProtocolName
        }, CancellationToken.None);
        Assert.That(town.Status, Is.EqualTo("ok"));
        Assert.That(town.Element!.Id, Is.Null);
        Assert.That(town.TextState!.Text, Is.EqualTo("North"));
        Assert.That(town.ExactTarget, Is.EqualTo(townReference));

        var extraTown = new TextBox { Text = "Ambiguous" };
        firstAddress.RemoveChild(nextAddressLabel);
        firstAddress.AddChild(extraTown);
        firstAddress.AddChild(nextAddressLabel);
        fixture.Window.PaintWithOutcome();
        TestingObservation ambiguousFollowingTextBox = fixture.Window.ObserveForTesting("test-window",
            ExactRequest(townReference) with { TextStateProtocol = TestingProtocol.TextStateProtocolName },
            CancellationToken.None);
        Assert.That(ambiguousFollowingTextBox.Status, Is.EqualTo("stale"));
        firstAddress.RemoveChild(extraTown);
        fixture.Window.PaintWithOutcome();

        TestingLiveInspectionElement secondTownLabelNode = Element(page, secondTownLabel);
        TestingLiveInspectionElement secondTownNode = Element(page, secondTown);
        TestingExactTargetReference secondTownReference = Exact(secondTownNode, secondTownLabelNode,
            TestingProtocol.ExactTargetFollowingTextBoxRelation);
        TestingObservation secondTownState = fixture.Window.ObserveForTesting("test-window",
            ExactRequest(secondTownReference) with { TextStateProtocol = TestingProtocol.TextStateProtocolName },
            CancellationToken.None);
        Assert.That(secondTownState.TextState!.Text, Is.EqualTo("South"));
        Assert.That(secondTownState.ExactTarget, Is.EqualTo(secondTownReference));

        TestingLiveInspectionElement associatedLabelNode = Element(page, associatedLabel);
        TestingLiveInspectionElement associatedTargetNode = Element(page, secondTown);
        Assert.That(associatedLabelNode.AssociatedTargetIdentity, Is.EqualTo(associatedTargetNode.Identity));
        Assert.That(associatedLabelNode.AssociatedTargetAttachment, Is.EqualTo(associatedTargetNode.Attachment));
        TestingExactTargetReference associatedReference = Exact(associatedTargetNode, associatedLabelNode,
            TestingProtocol.ExactTargetLabelTargetRelation);
        TestingObservation associatedTarget = fixture.Window.ObserveForTesting("test-window",
            ExactRequest(associatedReference), CancellationToken.None);
        Assert.That(associatedTarget.Status, Is.EqualTo("ok"));
        Assert.That(associatedTarget.ExactTarget, Is.EqualTo(associatedReference));

        static TestingRequest LiveInspectionRequest() => new()
        {
            LiveInspectionProtocol = TestingProtocol.LiveInspectionProtocolName,
            LiveInspection = new TestingLiveInspectionRequest(TestingProtocol.LiveInspectionWindowScopeName)
        };

        static TestingRequest ExactRequest(TestingExactTargetReference reference) => new()
        {
            ExactTargetProtocol = TestingProtocol.ExactTargetProtocolName,
            ExactTarget = reference
        };

        static TestingLiveInspectionElement Element(TestingLiveInspectionPage page, UiElement element) =>
            page.Elements.Single(item => item.Identity == TestingElementReader.TestingIdentity(element));

        TestingExactTargetReference Exact(TestingLiveInspectionElement target, TestingLiveInspectionElement marker,
            string relation) => new("test-window", page.Scope, page.RootIdentity, page.RootAttachment,
                target.Identity, target.Attachment, target.ParentIdentity, target.NearestInstanceIdentity,
                new TestingExactTargetMarker(marker.Identity, marker.Attachment, marker.Caption!, relation));
    }

    [Test]
    public void Public_anchored_popup_routes_choice_commits_after_release_and_direct_commit_can_open_successor()
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true);
        var anchor = new Button("Choose colour");
        anchor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        anchor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        anchor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        fixture.Root.AddChild(anchor);
        fixture.Window.PaintWithOutcome();
        ControlCoordinator controls = fixture.Window.Coordinator!;
        controls.SetKeyboardFocus(true);

        int commits = 0, factoryCalls = 0;
        Button? choiceButton = null;
        AnchoredPopup? firstHandle = null;
        anchor.Click += (_, _) => Assert.That(fixture.Window.TryOpenPopup(anchor, 168, 96, popup =>
        {
            factoryCalls++;
            firstHandle = popup;
            var content = new UiElement { Tag = "div" };
            content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            choiceButton = new Button("Blue");
            choiceButton.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            choiceButton.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(168));
            choiceButton.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
            choiceButton.Click += (_, _) => popup.Commit(() => commits++);
            content.AddChild(choiceButton);
            return content;
        }), Is.True);

        Assert.That(controls.TryGetDisplayBounds(anchor, out LogicalBounds anchorBounds), Is.True);
        double anchorX = anchorBounds.X + anchorBounds.Width / 2;
        double anchorY = anchorBounds.Y + anchorBounds.Height / 2;
        Assert.That(controls.PointerPressed(anchorX, anchorY), Is.True);
        controls.PointerReleased(anchorX, anchorY);
        fixture.Window.CompletePopupActivation(pointerReleaseCompleted: true);

        Assert.That(factoryCalls, Is.EqualTo(1));
        Assert.That(firstHandle!.IsOpen, Is.True);
        IPopupSession session = (IPopupSession)(typeof(UiWindow)
            .GetField("_popupSession", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(fixture.Window)!);
        Assert.That(session.Controls!.TryGetDisplayBounds(choiceButton!, out LogicalBounds choiceBounds), Is.True);
        double choiceX = choiceBounds.X + choiceBounds.Width / 2;
        double choiceY = choiceBounds.Y + choiceBounds.Height / 2;
        var left = new MenuPointerButton(MenuPointerButtonKind.Left);
        Assert.That(fixture.Window.RouteOrdinaryPointerDown(choiceX, choiceY, left), Is.True);
        Assert.That(commits, Is.Zero, "Commit waits until the choice's Click callback has returned and pointer release is routed.");
        Assert.That(fixture.Window.RouteOrdinaryPointerUp(choiceX, choiceY, left), Is.True);
        Assert.That(commits, Is.EqualTo(1));
        Assert.That(firstHandle.IsOpen, Is.False);
        Assert.That(controls.CaptureKeyboardFocus().Control, Is.SameAs(anchor));

        AnchoredPopup? directHandle = null, successorHandle = null;
        Assert.That(fixture.Window.TryOpenPopup(anchor, 120, 72, popup =>
        {
            directHandle = popup;
            return CreateBlockPopupContent();
        }), Is.True);
        directHandle!.Commit(() =>
        {
            commits++;
            Assert.That(fixture.Window.TryOpenPopup(anchor, 120, 72, popup =>
            {
                successorHandle = popup;
                return CreateBlockPopupContent();
            }), Is.True);
        });
        Assert.That(commits, Is.EqualTo(2));
        Assert.That(directHandle.IsOpen, Is.False);
        directHandle.Commit(() => Assert.Fail("A retired handle must not invoke a selection or close its successor."));
        Assert.That(successorHandle!.IsOpen, Is.True);
        Assert.That(fixture.Window.RoutePopupKey(PopupKey.Escape, repeat: false, UiKeyModifiers.None), Is.True);
        Assert.That(successorHandle.IsOpen, Is.False);
    }

    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public void Pointer_button_click_releases_capture_before_focus_callback(bool inToolbar,
        bool focusDuringCaptureRelease)
    {
        var native = new PointerCaptureNativeWindow();
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true, nativeWindow: native);
        PairedButton button = AddPairedButton(fixture, inToolbar);
        var editor = new TextBox { Text = "edit" };
        editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        fixture.Root.AddChild(editor);
        fixture.Window.PaintWithOutcome();
        fixture.Window.HandleInput(coordinator => coordinator.SetKeyboardFocus(true));
        Assert.That(fixture.Window.TryFocus(button), Is.True);

        int releaseFocusRequests = 0;
        bool releaseFocusAccepted = false;
        if (focusDuringCaptureRelease)
        {
            native.AfterContentCaptureReleased = () =>
            {
                releaseFocusRequests++;
                releaseFocusAccepted = fixture.Window.TryFocus(editor);
            };
        }

        bool captureHeldAtClick = false;
        bool editorFocusedAtClick = false;
        int clickFocusRequests = 0;
        bool clickFocusAccepted = false;
        int clicks = 0;
        button.Click += (_, _) =>
        {
            clicks++;
            captureHeldAtClick = native.ContentCaptureHeld;
            editorFocusedAtClick = fixture.Window.Coordinator!.CaptureKeyboardFocus().Control == editor;
            if (editorFocusedAtClick) return;

            clickFocusRequests++;
            clickFocusAccepted = fixture.Window.TryFocus(editor);
        };

        LogicalBounds bounds = ButtonBounds(fixture, button);
        double x = bounds.X + bounds.Width / 2;
        double y = bounds.Y + bounds.Height / 2;
        fixture.Window.HandleInput(coordinator => Assert.That(coordinator.PointerPressed(x, y), Is.True));
        native.BeginContentCapture();
        Assert.That(fixture.Window.TryFocus(editor), Is.False);
        Assert.That(fixture.Window.Coordinator!.CaptureKeyboardFocus().Control, Is.SameAs(button));
        fixture.Window.HandleInput(coordinator => coordinator.PointerReleased(x, y));
        bool editorFocused = fixture.Window.Coordinator!.CaptureKeyboardFocus().Control == editor;

        Assert.Multiple(() =>
        {
            Assert.That(clicks, Is.EqualTo(1));
            Assert.That(native.ContentCaptureReleaseCount, Is.EqualTo(1));
            Assert.That(captureHeldAtClick, Is.False);
            Assert.That(releaseFocusRequests, Is.EqualTo(focusDuringCaptureRelease ? 1 : 0));
            if (focusDuringCaptureRelease)
            {
                Assert.That(releaseFocusAccepted, Is.True);
                Assert.That(editorFocusedAtClick, Is.True,
                    "The host release callback must finish the focus transfer before Click starts.");
                Assert.That(clickFocusRequests, Is.Zero,
                    "The Click handler must not repeat a focus request already completed by host release.");
            }
            else
            {
                Assert.That(editorFocusedAtClick, Is.False);
                Assert.That(clickFocusRequests, Is.EqualTo(1));
                Assert.That(clickFocusAccepted, Is.True);
            }
            Assert.That(editorFocused, Is.True);
        });
    }

    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public void Button_popup_factory_waits_for_pointer_release_but_runs_during_keyboard_click(bool inToolbar,
        bool pointer)
    {
        var native = new PointerCaptureNativeWindow();
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true, nativeWindow: native);
        PairedButton button = AddPairedButton(fixture, inToolbar);
        fixture.Window.PaintWithOutcome();
        fixture.Window.HandleInput(coordinator => coordinator.SetKeyboardFocus(true));
        Assert.That(fixture.Window.TryFocus(button), Is.True);

        int clicks = 0;
        int factoryCalls = 0;
        int factoryCallsDuringClick = 0;
        bool captureHeldAtClick = false;
        bool openAccepted = false;
        bool clickHandlerActive = false;
        button.Click += (_, _) =>
        {
            clicks++;
            captureHeldAtClick = native.ContentCaptureHeld;
            clickHandlerActive = true;
            openAccepted = fixture.Window.TryOpenPopup(button, 120, 72, _ =>
            {
                factoryCalls++;
                if (clickHandlerActive) factoryCallsDuringClick++;
                return CreateBlockPopupContent();
            });
            clickHandlerActive = false;
        };

        if (pointer)
        {
            LogicalBounds bounds = ButtonBounds(fixture, button);
            double x = bounds.X + bounds.Width / 2;
            double y = bounds.Y + bounds.Height / 2;
            fixture.Window.HandleInput(coordinator => Assert.That(coordinator.PointerPressed(x, y), Is.True));
            native.BeginContentCapture();
            fixture.Window.HandleInput(coordinator => coordinator.PointerReleased(x, y));
            fixture.Window.CompletePopupActivation(pointerReleaseCompleted: true);
        }
        else
        {
            fixture.Window.HandleInput(coordinator =>
            {
                coordinator.SpacePressed(isRepeat: false);
                coordinator.SpaceReleased();
            });
        }

        bool dismissed = factoryCalls == 1 &&
            fixture.Window.RoutePopupKey(PopupKey.Escape, repeat: false, UiKeyModifiers.None);
        bool returnedToAnchor = dismissed && fixture.Window.Coordinator!.CaptureKeyboardFocus().Control == button;

        Assert.Multiple(() =>
        {
            Assert.That(clicks, Is.EqualTo(1));
            Assert.That(native.ContentCaptureHeld, Is.False);
            Assert.That(native.ContentCaptureReleaseCount, Is.EqualTo(pointer ? 1 : 0));
            Assert.That(captureHeldAtClick, Is.False);
            Assert.That(openAccepted, Is.True);
            Assert.That(factoryCallsDuringClick, Is.EqualTo(pointer ? 0 : 1));
            Assert.That(factoryCalls, Is.EqualTo(1));
            Assert.That(dismissed, Is.True);
            Assert.That(returnedToAnchor, Is.True);
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Registered_file_header_uses_one_menu_route_for_pointer_space_and_cancellation(bool inToolbar)
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true);
        PairedButton header = AddPairedButton(fixture, inToolbar);
        var editor = new TextBox { Text = "edit" };
        editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        fixture.Root.AddChild(editor);
        fixture.Window.PaintWithOutcome();

        ControlCoordinator coordinator = fixture.Window.Coordinator!;
        coordinator.SetKeyboardFocus(true);
        Assert.That(fixture.Window.TryFocus(editor), Is.True);

        int providerCalls = 0;
        int headerClicks = 0;
        header.Click += (_, _) => headerClicks++;
        using IDisposable registration = fixture.Window.RegisterMenuBar(header, () =>
        {
            providerCalls++;
            return [new UiMenuAction("Open", true, static () => { })];
        });

        LogicalBounds headerBounds = ButtonBounds(fixture, header);
        double headerX = headerBounds.X + headerBounds.Width / 2;
        double headerY = headerBounds.Y + headerBounds.Height / 2;
        Assert.That(coordinator.TryGetDisplayBounds(editor, out LogicalBounds editorBounds), Is.True);
        double outsideX = editorBounds.X + editorBounds.Width / 2;
        double outsideY = editorBounds.Y + editorBounds.Height / 2;

        Assert.That(coordinator.PointerPressed(headerX, headerY), Is.True);
        coordinator.PointerReleased(outsideX, outsideY);
        fixture.Window.CompleteMenuBarInput();
        Assert.Multiple(() =>
        {
            Assert.That(providerCalls, Is.Zero, "An outside release cancels the registered header press.");
            Assert.That(headerClicks, Is.Zero, "A recognised File press never falls through to Button.Click.");
            Assert.That(fixture.Window.IsMenuInputBlocked, Is.False);
        });

        Assert.That(coordinator.PointerPressed(headerX, headerY), Is.True);
        coordinator.CancelInput();
        coordinator.PointerReleased(headerX, headerY);
        fixture.Window.CompleteMenuBarInput();
        Assert.Multiple(() =>
        {
            Assert.That(providerCalls, Is.Zero, "A late release after CancelInput cannot open the registration.");
            Assert.That(headerClicks, Is.Zero, "A cancelled registered press cannot fall through to Button.Click.");
            Assert.That(fixture.Window.IsMenuInputBlocked, Is.False);
        });

        Assert.That(fixture.Window.TryFocus(editor), Is.True,
            "Pointer down focuses the header, so restore the editor before checking menu return focus.");
        Assert.That(coordinator.PointerPressed(headerX, headerY), Is.True);
        coordinator.PointerReleased(headerX, headerY);
        fixture.Window.CompleteMenuBarInput();
        Assert.That(providerCalls, Is.EqualTo(1), "The next inside release opens the provider once.");
        Assert.That(headerClicks, Is.EqualTo(1), "The valid menu gesture dispatches its one Button.Click callback.");
        Assert.That(fixture.Window.RouteMenuKey(MenuKeyInput.Escape, repeat: false), Is.True);
        fixture.Window.CompleteMenuBarInput();
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(editor),
            "Dismissing a pointer-opened menu returns focus to the control focused before opening.");

        Assert.That(coordinator.SetKeyboardTarget(header), Is.True);
        coordinator.SpacePressed(isRepeat: false);
        coordinator.SpaceReleased();
        fixture.Window.CompleteMenuBarInput();
        Assert.That(providerCalls, Is.EqualTo(2), "Space opens the same registration once.");
        Assert.That(headerClicks, Is.EqualTo(2), "Space dispatches one Button.Click callback, not a second ordinary fallback.");
        Assert.That(fixture.Window.RouteMenuKey(MenuKeyInput.Escape, repeat: false), Is.True);
        fixture.Window.CompleteMenuBarInput();
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(header),
            "Dismissing a Space-opened menu returns focus to its header.");
    }

    private static PairedButton AddPairedButton(ManagedWindowFixture fixture, bool inToolbar)
    {
        var button = new PairedButton("Open");
        button.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        button.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        if (!inToolbar)
        {
            fixture.Root.AddChild(button);
            return button;
        }

        var toolbar = new ToolBar();
        toolbar.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        toolbar.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        toolbar.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(160));
        toolbar.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        toolbar.AddChild(button);
        fixture.Root.AddChild(toolbar);
        return button;
    }

    private static LogicalBounds ButtonBounds(ManagedWindowFixture fixture, Button button)
    {
        Assert.That(fixture.Window.Coordinator!.TryGetDisplayBounds(button, out LogicalBounds bounds), Is.True);
        return bounds;
    }

    private sealed class PairedButton(string caption) : Button(caption);

    private sealed class PointerCaptureNativeWindow : FakeNativeWindow, IUiNativeWindow
    {
        internal bool ContentCaptureHeld { get; private set; }
        internal int ContentCaptureReleaseCount { get; private set; }
        internal Action? AfterContentCaptureReleased { get; set; }
        internal void BeginContentCapture() => ContentCaptureHeld = true;
        UiNativeInputFacts IUiNativeWindow.ReadInputFacts() => new(true, true, true,
            NativeGestureActive: ContentCaptureHeld, NativeInputBlocked: ContentCaptureHeld);
        void IUiNativeWindow.ReleaseContentPointerCapture() => ReleaseContentPointerCapture();
        void IUiNativeWindow.ReleaseHostedPointerCapture() => ReleaseContentPointerCapture();
        private void ReleaseContentPointerCapture()
        {
            ContentCaptureReleaseCount++;
            ContentCaptureHeld = false;
            AfterContentCaptureReleased?.Invoke();
        }
    }

    [Test]
    public void Anchored_menu_requires_trigger_release_and_current_registration_after_click()
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true);
        var owner = new UiElement { Tag = "div" };
        owner.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        owner.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        owner.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(220));
        owner.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(36));
        var primary = new Button("Primary");
        primary.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        primary.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        var trigger = new Button("Open");
        trigger.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        trigger.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        var other = new Button("Other");
        other.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        other.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        owner.AddChild(primary);
        owner.AddChild(trigger);
        fixture.Root.AddChild(owner);
        fixture.Root.AddChild(other);
        fixture.Window.PaintWithOutcome();

        ControlCoordinator coordinator = fixture.Window.Coordinator!;
        coordinator.SetKeyboardFocus(true);
        int providerCalls = 0;
        int primaryClicks = 0;
        int triggerClicks = 0;
        primary.Click += (_, _) => primaryClicks++;
        trigger.Click += (_, _) => triggerClicks++;
        IDisposable registration = fixture.Window.RegisterAnchoredMenu(owner, primary, trigger, () =>
        {
            providerCalls++;
            return [new UiMenuAction("Run", true, static () => { })];
        });

        Assert.That(coordinator.TryGetDisplayBounds(trigger, out LogicalBounds triggerBounds), Is.True);
        Assert.That(coordinator.TryGetDisplayBounds(primary, out LogicalBounds primaryBounds), Is.True);
        double triggerX = triggerBounds.X + triggerBounds.Width / 2;
        double triggerY = triggerBounds.Y + triggerBounds.Height / 2;
        double primaryX = primaryBounds.X + primaryBounds.Width / 2;
        double primaryY = primaryBounds.Y + primaryBounds.Height / 2;

        Assert.That(fixture.Window.TryFocus(other), Is.True);
        trigger.LocalStyle.Set(StyleProperties.Visibility, VisibilityMode.Hidden);
        fixture.Window.PaintWithOutcome();
        Assert.That(fixture.Window.TryFocus(trigger), Is.False,
            "A hidden registered trigger cannot redirect focus to its visible primary.");
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(other));
        trigger.LocalStyle.Set(StyleProperties.Visibility, VisibilityMode.Visible);
        fixture.Window.PaintWithOutcome();

        primary.IsEnabled = false;
        Assert.That(fixture.Window.TryFocus(trigger), Is.False,
            "A registered trigger cannot transfer focus to a disabled primary.");
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(other),
            "Refusing the disabled destination leaves the previous usable focus intact.");
        primary.IsEnabled = true;
        Assert.That(fixture.Window.TryFocus(trigger), Is.True,
            "A fresh request for the registered trigger succeeds when its primary receives focus.");
        Assert.Multiple(() =>
        {
            Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(primary));
            Assert.That((primaryClicks, triggerClicks, providerCalls), Is.EqualTo((0, 0, 0)),
                "Choosing the registered primary must not invoke either button or open its menu.");
            Assert.That(fixture.Window.IsMenuInputBlocked, Is.False);
        });
        Assert.That(fixture.Window.TryHandleDefaultButtonEnter(repeat: false, characterFollows: false), Is.True);
        Assert.That((primaryClicks, triggerClicks, providerCalls), Is.EqualTo((1, 0, 0)),
            "The next Enter invokes the focused primary once without opening the trigger menu.");
        Assert.That(fixture.Window.ConsumeFormActionKeyRelease(MenuKeyInput.Enter), Is.True);

        void PressTriggerAndReleaseAt(double releaseX, double releaseY)
        {
            fixture.Window.HandleInput(current =>
            {
                current.PointerMoved(triggerX, triggerY);
                Assert.That(current.PointerPressed(triggerX, triggerY), Is.True);
                current.PointerMoved(releaseX, releaseY);
                current.PointerReleased(releaseX, releaseY);
            });
            fixture.Window.ThrowIfCallbackFailed();
        }

        PressTriggerAndReleaseAt(primaryX, primaryY);
        fixture.Window.CompleteMenuBarInput();
        Assert.That(triggerClicks, Is.Zero, "Releasing away from the trigger must not complete its click.");
        Assert.That(providerCalls, Is.Zero, "A release over the primary face must not queue the trigger's menu.");
        Assert.That(fixture.Window.IsMenuInputBlocked, Is.False);

        PressTriggerAndReleaseAt(triggerX, triggerY);
        fixture.Window.CompleteMenuBarInput();
        fixture.Window.PaintWithOutcome();
        Assert.That((triggerClicks, providerCalls), Is.EqualTo((1, 1)),
            "A completed press and release on the trigger opens the menu once.");
        Assert.That(fixture.Window.IsMenuInputBlocked, Is.True);
        Assert.That(fixture.Window.RouteMenuKey(MenuKeyInput.Escape, repeat: false), Is.True);
        Assert.That(fixture.Window.IsMenuInputBlocked, Is.False);
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(primary),
            "Dismissing the menu returns keyboard focus to its registered primary face.");

        trigger.Click += (_, _) => registration.Dispose();
        PressTriggerAndReleaseAt(triggerX, triggerY);
        fixture.Window.CompleteMenuBarInput();
        Assert.That(triggerClicks, Is.EqualTo(2));
        Assert.That(providerCalls, Is.EqualTo(1),
            "Disposing the registration in the trigger callback must invalidate its already-captured dispatch before opening.");
        Assert.That(fixture.Window.IsMenuInputBlocked, Is.False);

        Assert.That(fixture.Window.TryFocus(other), Is.True);
        Assert.That(fixture.Window.TryFocus(trigger), Is.True,
            "After unregistering, the trigger is again an ordinary focus target.");
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(trigger));
        Assert.That((primaryClicks, triggerClicks, providerCalls), Is.EqualTo((1, 2, 1)),
            "Focusing the unregistered trigger does not invoke it or call the old provider.");

        var prompt = new UiPromptOptions("Confirm", [new UiPromptAction("cancel", "Cancel")], "cancel");
        Assert.That(fixture.Window.TryShowPrompt(prompt, static _ => { }), Is.EqualTo(UiPromptStartResult.Started));
        using IDisposable replacementRegistration = fixture.Window.RegisterAnchoredMenu(owner, primary, trigger, () =>
        {
            providerCalls++;
            return [new UiMenuAction("Run", true, static () => { })];
        });
        Assert.That(fixture.Window.RoutePromptKey(MenuKeyInput.Escape, repeat: false, UiKeyModifiers.None), Is.True);
        Assert.That(fixture.Window.ConsumePromptKeyRelease(MenuKeyInput.Escape), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.Not.SameAs(trigger),
                "Prompt dismissal refuses the saved trigger after its focus mapping changes.");
            Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.Not.SameAs(primary),
                "Exact prompt return must not follow the replacement mapping to the primary.");
            Assert.That((primaryClicks, triggerClicks, providerCalls), Is.EqualTo((1, 2, 1)));
            Assert.That(fixture.Window.IsPromptInputBlocked, Is.False);
        });

        replacementRegistration.Dispose();
        using IDisposable contextMenu = fixture.Window.RegisterContextMenu(trigger,
            () => [new UiMenuAction("Inspect", true, static () => { })]);
        Assert.That(fixture.Window.TryFocus(trigger), Is.True);
        Assert.That(fixture.Window.TryOpenContextMenu(keyboard: true, 0, 0), Is.True);
        UiElement? focusWhileMenuOpen = coordinator.CaptureKeyboardFocus().Control;
        using IDisposable returnMapping = fixture.Window.RegisterAnchoredMenu(owner, primary, trigger, () =>
            [new UiMenuAction("Run", true, static () => { })]);
        Assert.That(fixture.Window.RouteMenuKey(MenuKeyInput.Escape, repeat: false), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.Not.SameAs(trigger),
                "Refusing exact return must retire the saved button after it becomes a trigger.");
            Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.Not.SameAs(primary),
                "Exact menu return does not redirect to the trigger's new primary.");
        });
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.Not.SameAs(focusWhileMenuOpen),
            "The invalid saved focus cannot remain installed when keyboard input resumes.");
        Assert.That(fixture.Window.TryFocus(trigger), Is.True,
            "A later fresh request can still follow the live registration to its primary.");
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(primary));
        Assert.That(fixture.Window.TryHandleDefaultButtonEnter(repeat: false, characterFollows: false), Is.True);
        Assert.That(primaryClicks, Is.EqualTo(2), "The next Enter reaches the primary exactly once.");
        Assert.That(fixture.Window.ConsumeFormActionKeyRelease(MenuKeyInput.Enter), Is.True);
    }

    [Test]
    public void Toolbar_overflow_pointer_open_invokes_the_original_and_keeps_toolbar_context_registration()
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true);
        var toolbar = new ToolBar();
        toolbar.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        toolbar.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        toolbar.LocalStyle.Set(LayoutProperties.Wrap, FlexWrap.NoWrap);
        toolbar.LocalStyle.Set(LayoutProperties.ColumnGap, 0d);
        toolbar.LocalStyle.Set(LayoutProperties.PaddingLeft, 0d);
        toolbar.LocalStyle.Set(LayoutProperties.PaddingRight, 0d);
        toolbar.LocalStyle.Set(LayoutProperties.BorderLeftWidth, LayoutLength.Pixels(0));
        toolbar.LocalStyle.Set(LayoutProperties.BorderRightWidth, LayoutLength.Pixels(0));
        toolbar.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(300));
        toolbar.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        var save = new Button("Save");
        var unnamed = new Button("");
        unnamed.Icon = SvgImage.LoadSvg(Encoding.UTF8.GetBytes(
            "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 10 10\"><path d=\"M1 1 L9 1 L9 9 L1 9 Z\"/></svg>"));
        var export = new Button("");
        export.SetSemanticNameOverride("Export");
        var commandCalls = new List<string>();
        const string originalParameter = "original parameter";
        const string currentParameter = "current parameter";
        export.Command = new RecordingCommand("original", commandCalls);
        export.CommandParameter = originalParameter;
        var disabled = new Button("Unavailable") { IsEnabled = false };
        var hidden = new Button("Hidden");
        hidden.LocalStyle.Set(StyleProperties.Visibility, VisibilityMode.Hidden);
        foreach (Button button in new[] { save, unnamed, export, disabled, hidden })
        {
            SetButtonSize(button, 60);
            toolbar.AddChild(button);
        }
        toolbar.IsOverflowEnabled = true;
        Button more = toolbar.OverflowButton!;
        unnamed.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(40));
        SetButtonSize(more, 50);
        var beforeMore = new Button("Before More");
        var afterMore = new Button("After More");
        SetButtonSize(beforeMore, 80);
        SetButtonSize(afterMore, 80);
        fixture.Root.AddChild(beforeMore);
        fixture.Root.AddChild(toolbar);
        fixture.Root.AddChild(afterMore);
        fixture.Window.PaintWithOutcome();

        void SetButtonSize(Button button, double width)
        {
            button.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width));
            button.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
            button.LocalStyle.Set(LayoutProperties.BoxSizing, LayoutBoxSizing.BorderBox);
            button.LocalStyle.Set(LayoutProperties.MarginLeft, 0d);
            button.LocalStyle.Set(LayoutProperties.MarginRight, 0d);
            button.LocalStyle.Set(LayoutProperties.FlexShrink, 0);
        }

        void SetToolbarWidth(double width)
        {
            toolbar.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width));
            fixture.Window.PaintWithOutcome();
        }

        int exportClicks = 0;
        int unavailableClicks = 0;
        int toolbarMenuRequests = 0;
        int moreClicks = 0;
        more.Click += (_, _) => moreClicks++;
        export.Click += (_, _) =>
        {
            exportClicks++;
            commandCalls.Add("Click");
        };
        disabled.Click += (_, _) => unavailableClicks++;
        using IDisposable appContextMenu = fixture.Window.RegisterContextMenu(toolbar, () =>
        {
            toolbarMenuRequests++;
            return [new UiMenuAction("ToolBar settings", true, static () => { })];
        });
        ControlCoordinator coordinator = fixture.Window.Coordinator!;
        Assert.That(coordinator.HasPlacement(more), Is.False,
            "A wide toolbar keeps its More button out of the layout when its commands fit.");
        SetToolbarWidth(150);
        Assert.That(coordinator.HasPlacement(unnamed), Is.True,
            "An unnamed button needs no overflow label while it remains on the toolbar.");
        Assert.That(coordinator.HasPlacement(more), Is.True);
        coordinator.SetKeyboardFocus(true);

        void OpenOverflowMenuFromKeyboard()
        {
            Assert.That(coordinator.SetKeyboardTarget(more), Is.True);
            coordinator.SpacePressed(isRepeat: false);
            coordinator.SpaceReleased();
            fixture.Window.CompleteMenuBarInput();
            fixture.Window.ThrowIfCallbackFailed();
        }

        OpenOverflowMenuFromKeyboard();
        Assert.That(fixture.Window.IsMenuInputBlocked, Is.True);
        Assert.That(ReadActiveContentMenu(fixture.Window).Target, Is.SameAs(more));
        Assert.That(fixture.Window.RouteMenuKey(MenuKeyInput.Escape, repeat: false), Is.True);
        fixture.Window.CompleteMenuBarInput();
        Assert.That(fixture.Window.IsMenuInputBlocked, Is.False);
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(more),
            "Escape closes the overflow menu and restores keyboard focus to More.");

        OpenOverflowMenuFromKeyboard();
        Assert.That(fixture.Window.RouteMenuKey(MenuKeyInput.Tab, repeat: false), Is.True);
        fixture.Window.CompleteMenuBarInput();
        Assert.That(fixture.Window.IsMenuInputBlocked, Is.False);
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(afterMore),
            "Tab from More continues to the next distinct control after the toolbar.");

        OpenOverflowMenuFromKeyboard();
        bool focusTransferredDuringHandback = false;
        bool transferAccepted = false;
        fixture.Native.AfterInvalidate = () =>
        {
            if (fixture.Window.IsMenuInputBlocked ||
                !ReferenceEquals(coordinator.CaptureKeyboardFocus().Control, more)) return;

            fixture.Native.AfterInvalidate = null;
            focusTransferredDuringHandback = true;
            transferAccepted = fixture.Window.TryFocus(beforeMore);
        };
        Assert.That(fixture.Window.RouteMenuKey(MenuKeyInput.Tab, repeat: false), Is.True);
        fixture.Window.CompleteMenuBarInput();
        Assert.That(focusTransferredDuringHandback, Is.True,
            "The dismissal repaint observes More after its menu closes and before Tab traversal.");
        Assert.That(transferAccepted, Is.True);
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(beforeMore),
            "A focus transfer during handback wins without a second forward traversal.");

        OpenOverflowMenuFromKeyboard();
        Assert.That(fixture.Window.RouteMenuKey(MenuKeyInput.Tab, repeat: false, UiKeyModifiers.Shift), Is.True);
        fixture.Window.CompleteMenuBarInput();
        Assert.That(fixture.Window.IsMenuInputBlocked, Is.False);
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(beforeMore),
            "Shift+Tab from More continues to the previous distinct control before the toolbar.");

        void OpenOverflowMenu()
        {
            Assert.That(coordinator.TryGetDisplayBounds(more, out LogicalBounds bounds), Is.True);
            double x = bounds.X + bounds.Width / 2;
            double y = bounds.Y + bounds.Height / 2;
            int clicksBeforePointerRelease = moreClicks;
            try
            {
                fixture.Window.HandleInput(current =>
                {
                    current.PointerMoved(x, y);
                    Assert.That(current.PointerPressed(x, y), Is.True);
                    fixture.Native.NativeInputBlocked = true;
                    current.PointerReleased(x, y);
                });
            }
            finally
            {
                fixture.Native.NativeInputBlocked = false;
            }
            fixture.Window.ThrowIfCallbackFailed();
            Assert.That(moreClicks, Is.EqualTo(clicksBeforePointerRelease + 1),
                "The pointer release must dispatch the More click exactly once.");
            Assert.That(fixture.Window.IsMenuInputBlocked, Is.False,
                "The More click must wait for CompleteMenuBarInput rather than opening during native capture.");
            fixture.Window.CompleteMenuBarInput();
            fixture.Window.ThrowIfCallbackFailed();
            Assert.That(moreClicks, Is.EqualTo(clicksBeforePointerRelease + 1));
            Assert.That(fixture.Window.IsMenuInputBlocked, Is.True);
            fixture.Window.PaintWithOutcome();
        }

        OpenOverflowMenu();
        ContextMenuSession overflowMenu = ReadActiveContentMenu(fixture.Window);
        Assert.That(overflowMenu.Target, Is.SameAs(more));
        Assert.That(overflowMenu.TryGetTestingSnapshot(out PopupMenuTestingSnapshot? snapshot), Is.True);
        Assert.That(snapshot!.Rows.Select(row => (row.Label, row.Enabled)), Is.EqualTo(new[]
        {
            ("Export", true), ("Unavailable", false)
        }));
        Assert.That(export.Parent, Is.SameAs(toolbar));
        Assert.That(disabled.Parent, Is.SameAs(toolbar));
        Assert.That(hidden.Parent, Is.SameAs(toolbar));

        save.Caption = "Save changes";
        fixture.Window.ThrowIfCallbackFailed();
        Assert.That(fixture.Window.IsMenuInputBlocked, Is.True,
            "An unrelated visible button edit must leave the More menu open.");

        export.Command = new RecordingCommand("current", commandCalls);
        export.CommandParameter = currentParameter;
        PopupMenuTestingRow row = snapshot!.Rows.Single(item => item.Label == "Export");
        LogicalBounds visible = row.Bounds.Intersect(row.Clip).Intersect(row.PaneBounds);
        double hitX = visible.X + visible.Width / 2;
        double hitY = visible.Y + visible.Height / 2;
        var left = new MenuPointerButton(MenuPointerButtonKind.Left);
        Assert.That(fixture.Window.RouteMenuPointer(UiMenuPointerEvent.Press, left, hitX, hitY), Is.True);
        Assert.That(exportClicks, Is.Zero);
        Assert.That(fixture.Window.RouteMenuPointer(UiMenuPointerEvent.Release, left, hitX, hitY), Is.True);
        Assert.That(exportClicks, Is.EqualTo(1));
        Assert.That(commandCalls, Is.EqualTo(new[]
        {
            "Click", "current.CanExecute:current parameter", "current.Execute:current parameter"
        }), "The admitted click uses the command and parameter current at activation time.");
        Assert.That(unavailableClicks, Is.Zero);
        Assert.That(fixture.Window.IsMenuInputBlocked, Is.False);

        OpenOverflowMenu();
        export.IsEnabled = false;
        Assert.That(fixture.Window.IsMenuInputBlocked, Is.False,
            "Disabling an overflow command retires the open menu before its row can run.");
        Assert.That(commandCalls, Has.Count.EqualTo(3), "Disabling the command does not execute it.");
        export.IsEnabled = true;

        OpenOverflowMenu();
        Assert.That(ReadActiveContentMenu(fixture.Window).Target, Is.SameAs(more));
        export.Caption = "Export data";
        fixture.Window.ThrowIfCallbackFailed();
        Assert.That(fixture.Window.IsMenuInputBlocked, Is.False,
            "Changing an original overflow command must retire the menu snapshot before it can invoke stale text.");

        OpenOverflowMenu();
        SetToolbarWidth(300);
        Assert.That(coordinator.HasPlacement(more), Is.False);
        Assert.That(fixture.Window.IsMenuInputBlocked, Is.False,
            "Widening the toolbar until More is unnecessary closes its open menu.");
        SetToolbarWidth(150);
        Assert.That(coordinator.HasPlacement(more), Is.True);

        Assert.That(coordinator.TryGetDisplayBounds(more, out LogicalBounds moreBounds), Is.True);
        Assert.That(fixture.Window.TryOpenContextMenu(false,
            moreBounds.X + moreBounds.Width / 2, moreBounds.Y + moreBounds.Height / 2), Is.True);
        Assert.That(toolbarMenuRequests, Is.EqualTo(1),
            "The More button's private menu registration must not replace the application's ToolBar context menu.");
        Assert.That(ReadActiveContentMenu(fixture.Window).Target, Is.SameAs(toolbar));
        Assert.That(fixture.Window.RouteMenuPointer(UiMenuPointerEvent.Release,
            new MenuPointerButton(MenuPointerButtonKind.Right),
            moreBounds.X + moreBounds.Width / 2, moreBounds.Y + moreBounds.Height / 2), Is.True,
            "The right-button release that opened the application context menu is consumed by that menu.");
        Assert.That(fixture.Window.IsMenuInputBlocked, Is.True,
            "Consuming the opening release leaves the menu active until Escape dismisses it.");
        Assert.That(fixture.Window.RouteMenuKey(MenuKeyInput.Tab, repeat: false), Is.True,
            "Tab in the ordinary context menu over the toolbar remains a menu key.");
        Assert.That(fixture.Window.IsMenuInputBlocked, Is.True,
            "The ordinary toolbar context menu stays open when Tab is consumed by its menu.");
        Assert.That(ReadActiveContentMenu(fixture.Window).Target, Is.SameAs(toolbar));
        Assert.That(fixture.Window.RouteMenuKey(MenuKeyInput.Escape, repeat: false), Is.True);
        Assert.That(fixture.Window.IsMenuInputBlocked, Is.False);

        SetToolbarWidth(300);
        Assert.That(coordinator.HasPlacement(more), Is.False);
        SetToolbarWidth(150);
        Assert.That(coordinator.HasPlacement(more), Is.True);

        Assert.That(fixture.Root.RemoveChild(toolbar), Is.True);
        fixture.Root.AddChild(toolbar);
        fixture.Window.PaintWithOutcome();
        Assert.That(coordinator.HasPlacement(more), Is.True);
        OpenOverflowMenuFromKeyboard();
        Assert.That(fixture.Window.IsMenuInputBlocked, Is.True,
            "The reattached toolbar's keyboard registration opens More.");
        Assert.That(fixture.Window.RouteMenuKey(MenuKeyInput.Escape, repeat: false), Is.True);
        fixture.Window.CompleteMenuBarInput();

        int clicksBeforeReattachedOpen = moreClicks;
        OpenOverflowMenu();
        Assert.That(moreClicks, Is.EqualTo(clicksBeforeReattachedOpen + 1),
            "The reattached toolbar registers More once and opens the same menu.");
        Assert.That(ReadActiveContentMenu(fixture.Window).TryGetTestingSnapshot(out PopupMenuTestingSnapshot? reattachedSnapshot), Is.True);
        Assert.That(reattachedSnapshot!.Rows.Select(row => row.Label), Is.EqualTo(new[] { "Export data", "Unavailable" }));

        export.Caption = string.Empty;
        Assert.That(fixture.Window.IsMenuInputBlocked, Is.False,
            "Changing the label retires the open menu before another command can be chosen.");
        fixture.Window.PaintWithOutcome();
        OpenOverflowMenu();
        Assert.That(ReadActiveContentMenu(fixture.Window).TryGetTestingSnapshot(out PopupMenuTestingSnapshot? fallback), Is.True);
        Assert.That(fallback!.Rows[0].Label, Is.EqualTo("Export"));
        export.SetSemanticNameOverride(string.Empty);
        Assert.That(fixture.Window.IsMenuInputBlocked, Is.False,
            "Losing the final menu label retires the current snapshot without failing the window.");

        export.SetSemanticNameOverride("Export");
        fixture.Window.PaintWithOutcome();
        OpenOverflowMenu();
        Assert.That(ReadActiveContentMenu(fixture.Window).TryGetTestingSnapshot(out PopupMenuTestingSnapshot? beforeRemoval), Is.True);
        PopupMenuTestingRow removedRow = beforeRemoval!.Rows.Single(item => item.Label == "Export");
        LogicalBounds removedRowBounds = removedRow.Bounds.Intersect(removedRow.Clip).Intersect(removedRow.PaneBounds);
        double removedRowX = removedRowBounds.X + removedRowBounds.Width / 2;
        double removedRowY = removedRowBounds.Y + removedRowBounds.Height / 2;
        Assert.That(toolbar.RemoveChild(export), Is.True);
        Assert.That(fixture.Window.IsMenuInputBlocked, Is.False,
            "Removing a command retires the menu snapshot before the stale row can be selected.");
        int replacementClicks = 0;
        var replacement = new Button("Export");
        SetButtonSize(replacement, 60);
        replacement.Click += (_, _) => replacementClicks++;
        toolbar.AddChild(replacement);
        Assert.That(fixture.Window.RouteMenuPointer(UiMenuPointerEvent.Release,
            new MenuPointerButton(MenuPointerButtonKind.Left), removedRowX, removedRowY), Is.False);
        Assert.That(replacementClicks, Is.Zero,
            "The stale row must not select a same-caption command added at its old position.");
        Assert.That(exportClicks, Is.EqualTo(1));
        fixture.Window.PaintWithOutcome();
        OpenOverflowMenu();
        Assert.That(ReadActiveContentMenu(fixture.Window).TryGetTestingSnapshot(
            out PopupMenuTestingSnapshot? replacementSnapshot), Is.True);
        PopupMenuTestingRow replacementRow = replacementSnapshot!.Rows.Single(item => item.Label == "Export");
        LogicalBounds replacementBounds = replacementRow.Bounds
            .Intersect(replacementRow.Clip)
            .Intersect(replacementRow.PaneBounds);
        double replacementX = replacementBounds.X + replacementBounds.Width / 2;
        double replacementY = replacementBounds.Y + replacementBounds.Height / 2;
        Assert.That(fixture.Window.RouteMenuPointer(UiMenuPointerEvent.Press, left, replacementX, replacementY), Is.True);
        Assert.That(fixture.Window.RouteMenuPointer(UiMenuPointerEvent.Release, left, replacementX, replacementY), Is.True);
        Assert.That(replacementClicks, Is.EqualTo(1),
            "A new command with the same caption receives input only from its new menu row.");
        Assert.That(exportClicks, Is.EqualTo(1),
            "The removed command remains disconnected after same-caption replacement.");

        Assert.That(toolbar.RemoveChild(replacement), Is.True);
        fixture.Window.PaintWithOutcome();

        toolbar.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        fixture.Window.PaintWithOutcome();
        Assert.That(coordinator.HasPlacement(unnamed), Is.False,
            "The unnamed icon moves into More only after the toolbar no longer has room for it.");
        InvalidOperationException? missingName = Assert.Throws<InvalidOperationException>(OpenOverflowMenu,
            "The missing label is rejected only when More needs to display that unnamed icon.");
        Assert.That(missingName!.Message, Does.Contain("Overflow command 2"));
        Assert.That(missingName!.Message, Does.Contain("Set Button.Caption or call SetSemanticNameOverride"));
    }

    private sealed class RecordingCommand(string name, List<string> calls) : ICommand
    {
        public event EventHandler? CanExecuteChanged
        {
            add { }
            remove { }
        }

        public bool CanExecute(object? parameter)
        {
            calls.Add($"{name}.CanExecute:{parameter}");
            return true;
        }

        public void Execute(object? parameter) => calls.Add($"{name}.Execute:{parameter}");
    }

    [Test]
    public void Custom_popup_outside_press_consumes_its_release_without_clicking_through_or_stranding_capture()
    {
        var native = new CaptureTrackingNativeWindow();
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true, nativeWindow: native);
        var anchor = new Button("Open");
        anchor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        anchor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        anchor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(30));
        var neighbour = new Button("Neighbour");
        neighbour.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        neighbour.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        neighbour.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        neighbour.LocalStyle.Set(LayoutProperties.MarginLeft, 180d);
        fixture.Root.AddChild(anchor);
        fixture.Root.AddChild(neighbour);
        fixture.Window.PaintWithOutcome();
        fixture.Window.HandleInput(coordinator => coordinator.SetKeyboardFocus(true));

        int neighbourClicks = 0;
        neighbour.Click += (_, _) => neighbourClicks++;
        Assert.That(fixture.Window.TryFocus(anchor), Is.True);
        AnchoredPopup? popup = null;
        Assert.That(fixture.Window.TryOpenPopup(anchor, 120, 72, handle =>
        {
            popup = handle;
            return CreateBlockPopupContent();
        }), Is.True);
        Assert.That(popup!.IsOpen, Is.True);
        Assert.That(fixture.Window.HasTrackedOverlayPointerPressOrRelease, Is.False,
            "An open, idle popup does not represent a held pointer press or an owed release.");
        Assert.That(fixture.Window.RoutePopupPointer(PopupPointerEvent.Leave, default, -1, -1), Is.True);
        Assert.That(popup.IsOpen, Is.True, "Leaving an idle popup clears hover but does not dismiss it.");
        Assert.That(fixture.Window.HasTrackedOverlayPointerPressOrRelease, Is.False,
            "An ordinary leave must not turn idle popup capture into a press.");
        IPopupSession session = (IPopupSession)typeof(UiWindow)
            .GetField("_popupSession", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(fixture.Window)!;
        Assert.That(fixture.Window.Content.Root.TryGetLayoutBounds(neighbour, out LayoutBox neighbourBounds), Is.True);
        double x = neighbourBounds.BorderBox.X + neighbourBounds.BorderBox.Width / 2;
        double y = neighbourBounds.BorderBox.Y + neighbourBounds.BorderBox.Height / 2;
        Assert.That(session.Bounds.Contains(x, y), Is.False,
            "The underlying neighbour is outside the custom popup's actual bounds.");
        var left = new MenuPointerButton(MenuPointerButtonKind.Left);

        Assert.That(fixture.Window.RouteOrdinaryPointerDown(x, y, left), Is.True,
            "The outside press dismisses the popup and is consumed by its release debt.");
        Assert.That(popup.IsOpen, Is.False);
        Assert.That(session.HasConsumedReleases, Is.True);
        Assert.That(fixture.Window.HasTrackedOverlayPointerPressOrRelease, Is.True,
            "The dismissed popup still owes the matching release for its outside press.");
        Assert.That(neighbour.IsPressed, Is.False);
        Assert.That(neighbourClicks, Is.Zero, "The dismissal press cannot activate the underlying neighbour.");
        Assert.That(native.MenuPointerCaptureChanges, Is.EqualTo(new[] { true }));
        Assert.That(fixture.Window.RouteOrdinaryPointerUp(x, y, left), Is.True);
        Assert.That(session.HasConsumedReleases, Is.False);
        Assert.That(fixture.Window.HasTrackedOverlayPointerPressOrRelease, Is.False,
            "The matching release retires the popup's remaining pointer debt.");
        Assert.That(native.MenuPointerCaptureChanges, Is.EqualTo(new[] { true, false }));
        Assert.That(typeof(UiWindow).GetField("_nativePointerCaptureOwner", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(fixture.Window), Is.Null);

        Assert.That(fixture.Window.RouteOrdinaryPointerDown(x, y, left), Is.False);
        Assert.That(fixture.Window.RouteOrdinaryPointerUp(x, y, left), Is.False);
        bool ordinaryPress = false;
        fixture.Window.HandleInput(coordinator => ordinaryPress = coordinator.PointerPressed(x, y));
        Assert.That(ordinaryPress, Is.True, "The ordinary window route accepts a fresh press after popup dismissal.");
        fixture.Window.HandleInput(coordinator => coordinator.PointerReleased(x, y));
        Assert.That(neighbourClicks, Is.EqualTo(1), "The later ordinary click activates the neighbour.");
        Assert.That(typeof(UiWindow).GetField("_nativePointerCaptureOwner", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(fixture.Window), Is.Null, "The later ordinary click also leaves no capture owner behind.");
    }

    [Test]
    public void Text_editor_observation_matches_styled_input_geometry_and_keeps_range_when_horizontal_bar_is_hidden()
    {
        using var fixture = new ManagedWindowFixture(prepareEditor: (text, size, width, wrap, weight, runs, family, spacing) =>
            PrepareAccessibilityEditorGeometry(text, size, width, wrap, weight, runs, family, spacing));
        var editor = new TextEditor { Id = "styled-editor", Text = new string('W', 80), WordWrap = false };
        editor.ShowHorizontalScrollBar = true;
        editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(220));
        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(90));
        fixture.Root.AddChild(editor);
        fixture.Root.SetStyleSheets([new StyleSheet([
            new StyleRule("#styled-editor",
                new StyleDeclaration<double>(LayoutProperties.PaddingLeft, StyleValue<double>.From(7)),
                new StyleDeclaration<double>(LayoutProperties.PaddingRight, StyleValue<double>.From(19)),
                new StyleDeclaration<double>(LayoutProperties.PaddingTop, StyleValue<double>.From(5)),
                new StyleDeclaration<double>(LayoutProperties.PaddingBottom, StyleValue<double>.From(11)),
                new StyleDeclaration<LayoutBorderStyle>(LayoutProperties.BorderLeftStyle, StyleValue<LayoutBorderStyle>.From(LayoutBorderStyle.Solid)),
                new StyleDeclaration<LayoutBorderStyle>(LayoutProperties.BorderRightStyle, StyleValue<LayoutBorderStyle>.From(LayoutBorderStyle.Solid)),
                new StyleDeclaration<LayoutBorderStyle>(LayoutProperties.BorderTopStyle, StyleValue<LayoutBorderStyle>.From(LayoutBorderStyle.Solid)),
                new StyleDeclaration<LayoutBorderStyle>(LayoutProperties.BorderBottomStyle, StyleValue<LayoutBorderStyle>.From(LayoutBorderStyle.Solid)),
                new StyleDeclaration<LayoutLength>(LayoutProperties.BorderLeftWidth, StyleValue<LayoutLength>.From(LayoutLength.Pixels(2))),
                new StyleDeclaration<LayoutLength>(LayoutProperties.BorderRightWidth, StyleValue<LayoutLength>.From(LayoutLength.Pixels(4))),
                new StyleDeclaration<LayoutLength>(LayoutProperties.BorderTopWidth, StyleValue<LayoutLength>.From(LayoutLength.Pixels(3))),
                new StyleDeclaration<LayoutLength>(LayoutProperties.BorderBottomWidth, StyleValue<LayoutLength>.From(LayoutLength.Pixels(6))))
        ])]);
        Assert.That(fixture.Window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));

        TestingObservation Observe() => fixture.Window.ObserveForTesting("test-window", new TestingRequest("styled-editor")
        {
            TextEditorScrollProtocol = TestingProtocol.TextEditorScrollProtocolName
        }, CancellationToken.None);

        TestingObservation shown = Observe();
        Assert.That(shown.Status, Is.EqualTo("ok"));
        TestingTextEditorScrollState shownScroll = shown.TextEditorScroll!;
        Assert.That(shownScroll.HorizontalUpperBound, Is.GreaterThan(0));
        Assert.That(shownScroll.HorizontalBarVisible, Is.True);
        Assert.That(shownScroll.HorizontalTrack, Is.Not.Null);
        Assert.That(shownScroll.HorizontalThumb, Is.Not.Null);
        Assert.That(fixture.Window.Coordinator!.TryGetCompletedInputPlacement(editor, out LogicalBounds border,
            out LogicalBounds content, out LogicalBounds clip), Is.True);
        Assert.That(editor.TryGetEffectiveStyle(LayoutProperties.PaddingLeft, out EffectiveStyle<double> paddingLeft), Is.True);
        Assert.That(editor.TryGetEffectiveStyle(LayoutProperties.PaddingRight, out EffectiveStyle<double> paddingRight), Is.True);
        Assert.That((paddingLeft.Value, paddingRight.Value), Is.EqualTo((7d, 19d)));
        Assert.That((content.X, content.Y, content.Width, content.Height),
            Is.EqualTo((border.X + 9, border.Y + 8, border.Width - 32, border.Height - 25)),
            "The completed content box keeps the authored asymmetric border and padding edges.");
        LogicalBounds expectedViewport = editor.GetTextBounds(content, editor.ScrollBarMetrics);
        Assert.That((shownScroll.ViewportLeft, shownScroll.ViewportTop, shownScroll.ViewportWidth, shownScroll.ViewportHeight),
            Is.EqualTo((expectedViewport.X, expectedViewport.Y, expectedViewport.Width, expectedViewport.Height)));
        Assert.That(editor.TryGetScrollBarGeometry(ScrollBarOrientation.Horizontal, content, clip,
            out TextEditor.ScrollBarGeometry expectedBar), Is.True);
        LogicalBounds expectedTrackClip = expectedBar.Track.Intersect(clip);
        Assert.That(shownScroll.HorizontalTrack,
            Is.EqualTo(new TestingGeometry(expectedBar.Track.X, expectedBar.Track.Y, expectedBar.Track.Width,
                expectedBar.Track.Height, expectedTrackClip.X, expectedTrackClip.Y,
                expectedTrackClip.Width, expectedTrackClip.Height)));
        LogicalBounds expectedThumb = ScrollBar.ThumbBounds(expectedBar.Track, expectedBar.Extent,
            expectedBar.ViewportLength, editor.AccessibilityHorizontalScroll, ScrollBarOrientation.Horizontal,
            expectedBar.Metrics.MinimumThumbLength);
        LogicalBounds expectedThumbClip = expectedThumb.Intersect(clip);
        Assert.That(shownScroll.HorizontalThumb,
            Is.EqualTo(new TestingGeometry(expectedThumb.X, expectedThumb.Y, expectedThumb.Width,
                expectedThumb.Height, expectedThumbClip.X, expectedThumbClip.Y,
                expectedThumbClip.Width, expectedThumbClip.Height)));

        editor.ShowHorizontalScrollBar = false;
        Assert.That(fixture.Window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
        TestingObservation hidden = Observe();
        Assert.That(hidden.Status, Is.EqualTo("ok"));
        Assert.That(hidden.TextEditorScroll!.HorizontalUpperBound, Is.GreaterThan(0),
            "Hiding the horizontal bar does not discard the unwrapped document's scroll range.");
        Assert.That(hidden.TextEditorScroll.HorizontalBarVisible, Is.False);
        Assert.That(hidden.TextEditorScroll.HorizontalTrack, Is.Null);
        Assert.That(hidden.TextEditorScroll.HorizontalThumb, Is.Null);
    }

    [Test]
    public void Public_anchored_popup_uses_host_text_and_wheel_routes_to_finish_and_commit()
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true);
        var anchor = new Button("Edit");
        anchor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        anchor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        anchor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        fixture.Root.AddChild(anchor);
        fixture.Window.PaintWithOutcome();
        fixture.Window.HandleInput(coordinator => coordinator.SetKeyboardFocus(true));

        AnchoredPopup? handle = null;
        TextBox? editor = null;
        int textCommits = 0;
        Assert.That(fixture.Window.TryFocus(anchor), Is.True);
        Assert.That(fixture.Window.TryOpenPopup(anchor, 180, 100, popup =>
        {
            handle = popup;
            editor = new TextBox();
            editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(170));
            editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
            editor.TextChanged += (_, _) =>
            {
                if (editor.Text == "finish") popup.Commit(() => textCommits++);
            };
            return editor;
        }), Is.True);

        Assert.That(fixture.Window.RoutePopupText(" ", repeat: false, UiKeyModifiers.None), Is.True);
        Assert.That(editor!.Text, Is.EqualTo(" "));
        Assert.That(fixture.Window.RoutePopupText("x", repeat: true, UiKeyModifiers.None), Is.True);
        Assert.That(editor.Text, Is.EqualTo(" x"), "A held character still reaches editable popup content.");
        Assert.That(fixture.Window.RoutePopupKey(PopupKey.Backspace, repeat: false, UiKeyModifiers.None), Is.True);
        Assert.That(editor.Text, Is.EqualTo(" "));
        Assert.That(fixture.Window.RoutePopupKey(PopupKey.Backspace, repeat: false, UiKeyModifiers.None), Is.True);
        Assert.That(editor.Text, Is.Empty);
        editor.Text = "abc";
        editor.Select(editor.Text.Length, 0);
        Assert.That(fixture.Window.RoutePopupKey(PopupKey.Backspace, repeat: false, UiKeyModifiers.None), Is.True);
        Assert.That(fixture.Window.RoutePopupKey(PopupKey.Backspace, repeat: true, UiKeyModifiers.None), Is.True);
        Assert.That(editor.Text, Is.EqualTo("a"));
        editor.Select(0, 1);
        Assert.That(fixture.Window.RoutePopupKey(PopupKey.Delete, repeat: false, UiKeyModifiers.None), Is.True);
        Assert.That(editor.Text, Is.Empty);

        Assert.That(fixture.Window.RoutePopupText("finish", repeat: false, UiKeyModifiers.None), Is.True);
        Assert.That(textCommits, Is.EqualTo(1), "Text completion is returned to UiWindow and committed after the text callback unwinds.");
        Assert.That(handle!.IsOpen, Is.False);

        int wheelCommits = 0;
        AnchoredPopup? wheelHandle = null;
        Assert.That(fixture.Window.TryOpenPopup(anchor, 140, 100, popup =>
        {
            wheelHandle = popup;
            var content = new UiElement { Tag = "div" };
            content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            content.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(130));
            content.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(90));
            content.PointerWheel += (_, _) => popup.Commit(() => wheelCommits++);
            return content;
        }), Is.True);
        Assert.That(fixture.Window.Coordinator!.TryGetPopupOwnerPlacement(anchor, out _, out _), Is.True);
        var popupSession = (IPopupSession)typeof(UiWindow)
            .GetField("_popupSession", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(fixture.Window)!;
        double wheelX = popupSession.Bounds.X + 20;
        double wheelY = popupSession.Bounds.Y + 20;
        Assert.That(fixture.Window.RoutePopupWheel(wheelX, wheelY, 0, 1, shift: false), Is.True);
        Assert.That(wheelCommits, Is.EqualTo(1), "Wheel completion is returned to UiWindow and committed after its callback unwinds.");
        Assert.That(wheelHandle!.IsOpen, Is.False);
    }

    [Test]
    public void Public_popup_text_box_accepts_a_measured_caret_selection_and_submits_replacement()
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true,
            prepareTextBox: (text, _, fontSize, _, _, _) => PrepareSingleLineTextGeometry(text, fontSize));
        var anchor = CreatePopupAnchor(fixture);
        fixture.Window.PaintWithOutcome();
        fixture.Window.HandleInput(coordinator => coordinator.SetKeyboardFocus(true));

        var editor = new TextBox { Text = "hello" };
        editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(170));
        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        int submissions = 0;
        editor.Submitted += (_, _) => submissions++;
        Assert.That(fixture.Window.TryFocus(anchor), Is.True);
        Assert.That(fixture.Window.TryOpenPopup(anchor, 180, 72, _ => editor), Is.True);

        IPopupSession session = CurrentPopup(fixture.Window);
        Assert.That(session.Controls!.TryGetDisplayBounds(editor, out LogicalBounds editorBounds), Is.True);
        LogicalBounds editorContent = session.Controls.GetContentBounds(editor);
        int targetCaret = 3;
        double clickX = editorContent.X + targetCaret * 8d;
        double clickY = editorContent.Y + 9;
        var left = new MenuPointerButton(MenuPointerButtonKind.Left);
        Assert.That(fixture.Window.RouteOrdinaryPointerDown(clickX, clickY, left), Is.True);
        Assert.That(fixture.Window.RouteOrdinaryPointerUp(clickX, clickY, left), Is.True);
        Assert.That(editor.CaretIndex, Is.EqualTo(targetCaret),
            "The popup click places the caret using the renderer's measured text positions.");
        Assert.That(editorBounds.Contains(clickX, clickY), Is.True);

        Assert.That(fixture.Window.RoutePopupKey(PopupKey.Left, repeat: false, UiKeyModifiers.Shift), Is.True);
        Assert.That((editor.SelectionAnchor, editor.CaretIndex, editor.SelectionStart, editor.SelectionLength),
            Is.EqualTo((3, 2, 2, 1)));
        Assert.That(fixture.Window.RoutePopupText("Z", repeat: false, UiKeyModifiers.None), Is.True);
        Assert.That(editor.Text, Is.EqualTo("heZlo"));
        Assert.That((editor.SelectionStart, editor.SelectionLength), Is.EqualTo((3, 0)));
        Assert.That(submissions, Is.Zero);

        Assert.That(fixture.Window.RoutePopupKey(PopupKey.Enter, repeat: false, UiKeyModifiers.None,
            ordinaryRoute: (coordinator, key, repeat, shift, control, alt, super, stillCurrent) =>
            {
                if (key != PopupKey.Enter || !stillCurrent()) return false;
                var submitIntent = new NativeTextBoxSubmitIntent(repeat, shift, control, alt, super,
                    control && alt);
                return coordinator.HandleFocusedKey(EditorKey.Enter, repeat, shift, control, alt, super,
                    shortcut: control || alt || super, nativeSubmitIntent: submitIntent);
            }), Is.True);
        Assert.That(submissions, Is.EqualTo(1));
        Assert.That(editor.Text, Is.EqualTo("heZlo"));
        Assert.That(CurrentPopup(fixture.Window).IsOpen, Is.True,
            "Submitting an editor does not implicitly dismiss the popup.");
    }

    [Test]
    public void Public_popup_slider_navigation_updates_each_value_and_publishes_only_changes()
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true);
        var anchor = CreatePopupAnchor(fixture);
        fixture.Window.PaintWithOutcome();
        fixture.Window.HandleInput(coordinator => coordinator.SetKeyboardFocus(true));

        var slider = new Slider { SmallChange = 2, LargeChange = 15, Value = 40 };
        slider.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        slider.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(210));
        slider.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        var range = new RangeSlider { SmallChange = 2, LargeChange = 15 };
        range.SetSelection(20, 60);
        range.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        range.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(210));
        range.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        var content = CreateBlockPopupContent();
        content.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(90));
        content.AddChild(slider);
        content.AddChild(range);
        Assert.That(fixture.Window.TryFocus(anchor), Is.True);
        Assert.That(fixture.Window.TryOpenPopup(anchor, 220, 100, _ => content), Is.True);

        var sliderValues = new List<int>();
        slider.ValueChanged += (_, args) => sliderValues.Add(args.Value);
        Assert.That(CurrentPopup(fixture.Window).Controls!.FocusedControl, Is.SameAs(slider));
        Assert.That(RoutePopupRangeKey(fixture.Window, PopupKey.Right), Is.True);
        Assert.That(RoutePopupRangeKey(fixture.Window, PopupKey.PageUp), Is.True);
        Assert.That(RoutePopupRangeKey(fixture.Window, PopupKey.Home), Is.True);
        Assert.That(RoutePopupRangeKey(fixture.Window, PopupKey.End), Is.True);
        Assert.That(slider.Value, Is.EqualTo(100));
        Assert.That(sliderValues, Is.EqualTo(new[] { 42, 57, 0, 100 }));

        var selections = new List<(int Lower, int Upper)>();
        range.SelectionChanged += (_, args) => selections.Add((args.LowerValue, args.UpperValue));
        Assert.That(fixture.Window.RoutePopupKey(PopupKey.Tab, repeat: false, UiKeyModifiers.None), Is.True);
        Assert.That(CurrentPopup(fixture.Window).Controls!.FocusedControl, Is.SameAs(range));
        Assert.That(RoutePopupRangeKey(fixture.Window, PopupKey.Down), Is.True);
        Assert.That(RoutePopupRangeKey(fixture.Window, PopupKey.Right), Is.True);
        Assert.That(RoutePopupRangeKey(fixture.Window, PopupKey.PageDown), Is.True);
        Assert.That(RoutePopupRangeKey(fixture.Window, PopupKey.Home), Is.True);
        Assert.That(RoutePopupRangeKey(fixture.Window, PopupKey.End), Is.True);
        Assert.That((range.LowerValue, range.UpperValue), Is.EqualTo((60, 60)));
        Assert.That(selections, Is.EqualTo(new[] { (22, 60), (7, 60), (0, 60), (60, 60) }));
    }

    [Test]
    public void Public_popup_wheel_keeps_text_editor_and_scroll_panel_offsets_in_the_input_units()
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true,
            prepareEditor: PrepareMultilineTextGeometry);
        var anchor = CreatePopupAnchor(fixture);
        fixture.Window.PaintWithOutcome();
        fixture.Window.HandleInput(coordinator => coordinator.SetKeyboardFocus(true));
        Assert.That(fixture.Window.TryFocus(anchor), Is.True);

        var editor = new TextEditor
        {
            Text = string.Join('\n', Enumerable.Repeat(new string('x', 60), 10)),
            WordWrap = false,
            ShowVerticalScrollBar = true,
            ShowHorizontalScrollBar = true
        };
        editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(220));
        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(120));
        Assert.That(fixture.Window.TryOpenPopup(anchor, 230, 130, _ => editor), Is.True);
        IPopupSession editorPopup = CurrentPopup(fixture.Window);
        Assert.That(editorPopup.Controls!.TryGetDisplayBounds(editor, out LogicalBounds editorBounds), Is.True);
        double editorX = editorBounds.X + editorBounds.Width / 2;
        double editorY = editorBounds.Y + editorBounds.Height / 2;
        Assert.That(editor.AccessibilityHorizontalScroll, Is.Zero);
        Assert.That(editor.VerticalScroll, Is.Zero);

        Assert.That(fixture.Window.RoutePopupWheel(editorX, editorY, 0, 0, shift: false,
            nativeDelta: new PopupWheelDelta(-1, -1, PointerWheelDeltaUnit.Detents)), Is.True);
        Assert.That(editor.AccessibilityHorizontalScroll, Is.EqualTo(24));
        Assert.That(editor.VerticalScroll, Is.EqualTo(editor.AccessibilityGeometry!.LineHeight * 3));
        double editorHorizontalAfterDetent = editor.AccessibilityHorizontalScroll;
        double editorVerticalAfterDetent = editor.VerticalScroll;
        Assert.That(fixture.Window.RoutePopupWheel(editorX, editorY, 13, 17, shift: false), Is.True);
        Assert.That(editor.AccessibilityHorizontalScroll, Is.EqualTo(editorHorizontalAfterDetent + 13));
        Assert.That(editor.VerticalScroll, Is.EqualTo(editorVerticalAfterDetent + 17));
        Assert.That(fixture.Window.RoutePopupKey(PopupKey.Escape, repeat: false, UiKeyModifiers.None), Is.True);

        var panel = new ScrollPanel(110, horizontalScrollBar: true);
        panel.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(220));
        var panelContent = new UiElement { Tag = "div" };
        panelContent.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        panelContent.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(600));
        panelContent.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(600));
        panel.Content.AddChild(panelContent);
        Assert.That(fixture.Window.TryOpenPopup(anchor, 230, 140, _ => panel), Is.True);
        IPopupSession panelPopup = CurrentPopup(fixture.Window);
        Assert.That(panelPopup.Controls!.TryGetDisplayBounds(panel.Viewport, out LogicalBounds viewportBounds), Is.True);
        double panelX = viewportBounds.X + viewportBounds.Width / 2;
        double panelY = viewportBounds.Y + viewportBounds.Height / 2;

        panel.Viewport.ScrollTo(66, 66);
        fixture.Window.PaintWithOutcome();
        Assert.That(panel.Viewport.ScrollOffsetX, Is.GreaterThan(65),
            "The panel's content extends more than 65 logical pixels horizontally.");
        Assert.That(panel.Viewport.ScrollOffsetY, Is.GreaterThan(65),
            "The panel's content extends more than 65 logical pixels vertically.");
        panel.Viewport.ScrollTo(0, 0);
        fixture.Window.PaintWithOutcome();

        Assert.That(fixture.Window.RoutePopupWheel(panelX, panelY, 0, 0, shift: false,
            nativeDelta: new PopupWheelDelta(-1, -1, PointerWheelDeltaUnit.Detents)), Is.True);
        fixture.Window.PaintWithOutcome();
        Assert.That((panel.Viewport.ScrollOffsetX, panel.Viewport.ScrollOffsetY), Is.EqualTo((48d, 48d)));
        Assert.That(fixture.Window.RoutePopupWheel(panelX, panelY, 13, 17, shift: false), Is.True);
        fixture.Window.PaintWithOutcome();
        Assert.That((panel.Viewport.ScrollOffsetX, panel.Viewport.ScrollOffsetY), Is.EqualTo((61d, 65d)));
    }

    [Test]
    public void Public_anchored_popup_dismissed_by_a_throwing_click_retires_after_callback_unwinds()
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true);
        var anchor = new Button("Open");
        anchor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        anchor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        anchor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        fixture.Root.AddChild(anchor);
        fixture.Window.PaintWithOutcome();
        fixture.Window.HandleInput(coordinator => coordinator.SetKeyboardFocus(true));

        AnchoredPopup? handle = null;
        Button? action = null;
        var callbackError = new InvalidOperationException("popup click failed");
        Assert.That(fixture.Window.TryFocus(anchor), Is.True);
        Assert.That(fixture.Window.TryOpenPopup(anchor, 160, 80, popup =>
        {
            handle = popup;
            action = new Button("Close");
            action.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            action.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(150));
            action.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
            action.Click += (_, _) =>
            {
                popup.Dismiss();
                throw callbackError;
            };
            return action;
        }), Is.True);

        IPopupSession session = (IPopupSession)typeof(UiWindow)
            .GetField("_popupSession", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(fixture.Window)!;
        Assert.That(session.Controls!.TryGetDisplayBounds(action!, out LogicalBounds bounds), Is.True);
        double x = bounds.X + bounds.Width / 2;
        double y = bounds.Y + bounds.Height / 2;
        var left = new MenuPointerButton(MenuPointerButtonKind.Left);
        Assert.That(fixture.Window.RouteOrdinaryPointerDown(x, y, left), Is.True);
        InvalidOperationException actual = Assert.Throws<InvalidOperationException>(() =>
            fixture.Window.RouteOrdinaryPointerUp(x, y, left))!;
        Assert.That(actual, Is.SameAs(callbackError));
        Assert.That(handle!.IsOpen, Is.False);
        Assert.That(action!.IsDisposed, Is.True);
        Assert.That(typeof(UiWindow).GetField("_popupSession", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(fixture.Window), Is.Null);
    }

    [Test]
    public void Public_anchored_popup_enter_invokes_focused_button_and_consumes_its_release()
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true);
        var anchor = new Button("Open");
        anchor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        anchor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        anchor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        fixture.Root.AddChild(anchor);
        fixture.Window.PaintWithOutcome();
        fixture.Window.HandleInput(coordinator => coordinator.SetKeyboardFocus(true));

        AnchoredPopup? handle = null;
        Button? action = null;
        int clicks = 0, commits = 0;
        Assert.That(fixture.Window.TryFocus(anchor), Is.True);
        Assert.That(fixture.Window.TryOpenPopup(anchor, 160, 80, popup =>
        {
            handle = popup;
            action = new Button("Apply");
            action.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            action.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(150));
            action.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
            action.Click += (_, _) =>
            {
                clicks++;
                popup.Commit(() => commits++);
            };
            return action;
        }), Is.True);

        IPopupSession session = (IPopupSession)typeof(UiWindow)
            .GetField("_popupSession", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(fixture.Window)!;
        Assert.That(session.Controls!.SetKeyboardTarget(action!), Is.True);
        Assert.That(fixture.Window.RoutePopupKey(PopupKey.Enter, repeat: false, UiKeyModifiers.None), Is.True);
        Assert.That(clicks, Is.EqualTo(1));
        Assert.That(commits, Is.EqualTo(1));
        Assert.That(handle!.IsOpen, Is.False);
        Assert.That(action!.IsDisposed, Is.True);
        Assert.That(fixture.Window.HasPopupKeyReleaseDebt(PopupKey.Enter), Is.True);
        Assert.That(fixture.Window.ConsumePopupKeyRelease(PopupKey.Enter), Is.True);
    }

    [Test]
    public void Public_anchored_popup_click_can_close_its_window_after_callback_unwinds()
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true);
        var anchor = new Button("Open");
        anchor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        anchor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        anchor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        fixture.Root.AddChild(anchor);
        fixture.Window.PaintWithOutcome();
        fixture.Window.HandleInput(coordinator => coordinator.SetKeyboardFocus(true));

        AnchoredPopup? handle = null;
        Button? action = null;
        int clicks = 0;
        Assert.That(fixture.Window.TryFocus(anchor), Is.True);
        Assert.That(fixture.Window.TryOpenPopup(anchor, 160, 80, popup =>
        {
            handle = popup;
            action = new Button("Close window");
            action.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            action.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(150));
            action.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
            action.Click += (_, _) =>
            {
                clicks++;
                fixture.Window.RequestClose();
            };
            return action;
        }), Is.True);

        IPopupSession session = (IPopupSession)typeof(UiWindow)
            .GetField("_popupSession", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(fixture.Window)!;
        Assert.That(session.Controls!.TryGetDisplayBounds(action!, out LogicalBounds bounds), Is.True);
        double x = bounds.X + bounds.Width / 2;
        double y = bounds.Y + bounds.Height / 2;
        var left = new MenuPointerButton(MenuPointerButtonKind.Left);
        Assert.That(fixture.Window.RouteOrdinaryPointerDown(x, y, left), Is.True);
        Assert.That(fixture.Window.RouteOrdinaryPointerUp(x, y, left), Is.True);
        Assert.That(clicks, Is.EqualTo(1));
        Assert.That(fixture.Window.State, Is.EqualTo(UiWindowState.Closed));
        Assert.That(handle!.IsOpen, Is.False);
        Assert.That(action!.IsDisposed, Is.True);
        Assert.That(typeof(UiWindow).GetField("_popupSession", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(fixture.Window), Is.Null);
    }

    [Test]
    public void Public_anchored_popup_refuses_a_parented_factory_result_without_taking_foreign_content()
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true);
        var anchor = new Button("Open");
        anchor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        anchor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        anchor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        fixture.Root.AddChild(anchor);
        var foreignParent = new UiElement();
        var foreignContent = new UiElement();
        foreignParent.AddChild(foreignContent);
        fixture.Window.PaintWithOutcome();
        fixture.Window.HandleInput(coordinator => coordinator.SetKeyboardFocus(true));

        Assert.That(fixture.Window.TryOpenPopup(anchor, 120, 72, _ => foreignContent), Is.True);
        Assert.That(fixture.Window.Coordinator!.CaptureKeyboardFocus().Control, Is.SameAs(anchor));
        Assert.That(typeof(UiWindow).GetField("_popupSession", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(fixture.Window), Is.Null, "An inadmissible factory result retires the request.");
        Assert.That(foreignContent.Parent, Is.SameAs(foreignParent));
        Assert.That(foreignContent.IsDisposed, Is.False);
    }

    [Test]
    public void Public_anchored_popup_retires_accepted_content_when_the_factory_detaches_its_anchor()
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true);
        var anchor = new Button("Open");
        anchor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        anchor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        anchor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        fixture.Root.AddChild(anchor);
        fixture.Window.PaintWithOutcome();
        fixture.Window.HandleInput(coordinator => coordinator.SetKeyboardFocus(true));
        Assert.That(fixture.Window.TryFocus(anchor), Is.True);
        var returned = new UiElement();

        Assert.That(fixture.Window.TryOpenPopup(anchor, 120, 72, _ =>
        {
            fixture.Root.RemoveChild(anchor);
            return returned;
        }), Is.True, "Admission precedes the content factory; owner changes can still cancel opening.");
        Assert.That(returned.IsDisposed, Is.True,
            "A fresh detached tree transfers to Gubb when returned, so a later anchor cancellation retires it.");
        Assert.That(typeof(UiWindow).GetField("_popupSession", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(fixture.Window), Is.Null);
    }

    [Test]
    public void TextEditor_font_family_picker_uses_renderer_canonical_names_and_refuses_without_mutating_the_editor()
    {
        var prepared = new List<(string Family, double Size, FontWeight Weight, bool NeedsBold)>();
        var preparedGeometryFamilies = new List<string?>();
        using var fixture = new ManagedWindowFixture(prepareEditor: (text, size, _, _, _, _, fontFamily, spacing) =>
        {
            preparedGeometryFamilies.Add(fontFamily);
            return new TextEditorGeometry(size, 10, 5, []);
        },
            supportedFontFamilies: ["JetBrains Mono", "Fixture Serif"],
            prepareEditorFontFamily: (family, size, weight, needsBold) =>
            {
                prepared.Add((family, size, weight, needsBold));
                return family == "Fixture Serif" ? (true, null) : (false, "The renderer face budget is full.");
            });
        var editor = new TextEditor { Text = "unchanged text" };
        editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(30));
        editor.LocalStyle.Set(StyleProperties.FontSize, 14d);
        fixture.Root.AddChild(editor);
        fixture.Window.PaintWithOutcome();
        Assert.That(preparedGeometryFamilies, Does.Contain("JetBrains Mono"),
            "The framework default keeps the existing monospace editor appearance.");
        editor.Select(2, 4);

        IReadOnlyList<string> families = fixture.Window.GetSupportedTextEditorFontFamilies();
        Assert.That(families, Is.EqualTo(new[] { "JetBrains Mono", "Fixture Serif" }));
        Assert.That(prepared, Is.Empty, "Reading the catalogue must not prepare or allocate a font face.");
        Assert.That(families, Is.InstanceOf<IList<string>>());
        Assert.That(() => ((IList<string>)families)[0] = "changed", Throws.TypeOf<NotSupportedException>());
        TextEditorGeometry priorGeometry = editor.AccessibilityGeometry!;

        Assert.That(fixture.Window.TrySetTextEditorFontFamily(editor, "not a renderer family", out string? missingError), Is.False);
        Assert.That(missingError, Does.Contain("does not report"));
        Assert.That(prepared, Is.Empty, "An unsupported name must be refused before renderer preparation.");

        Assert.That(fixture.Window.TrySetTextEditorFontFamily(editor, "jetbrains mono", out string? refusal), Is.False);
        Assert.That(refusal, Is.EqualTo("The renderer face budget is full."));
        Assert.That(editor.LocalStyle.TryGet(StyleProperties.FontFamily, out string? refusedLocalFamily), Is.False);
        Assert.That(editor.Text, Is.EqualTo("unchanged text"));
        Assert.That((editor.SelectionStart, editor.SelectionLength), Is.EqualTo((2, 4)));
        Assert.That(editor.AccessibilityGeometry, Is.SameAs(priorGeometry));

        Assert.That(fixture.Window.TrySetTextEditorFontFamily(editor, "fixture serif", out string? acceptedError), Is.True);
        Assert.That(acceptedError, Is.Null);
        Assert.That(editor.LocalStyle.TryGet(StyleProperties.FontFamily, out string? localFamily), Is.True);
        Assert.That(localFamily, Is.EqualTo("\"Fixture Serif\""));
        fixture.Window.PaintWithOutcome();
        Assert.That(preparedGeometryFamilies[^1], Is.EqualTo("\"Fixture Serif\""),
            "The successful local request reaches the renderer geometry preparer as one quoted family.");
        Assert.That(editor.Text, Is.EqualTo("unchanged text"));
        Assert.That((editor.SelectionStart, editor.SelectionLength), Is.EqualTo((2, 4)));
        Assert.That(prepared, Is.EqualTo(new[] { ("JetBrains Mono", 14d, FontWeight.Normal, false),
            ("Fixture Serif", 14d, FontWeight.Normal, false) }));
        Assert.That(fixture.Window.Coordinator!.HasKeyboardFocus, Is.False,
            "Changing a font family does not require editor focus.");

        editor.LocalStyle.Clear(StyleProperties.FontFamily);
        fixture.Window.PaintWithOutcome();
        Assert.That(preparedGeometryFamilies[^1], Is.EqualTo("JetBrains Mono"),
            "Clearing the local request returns to the CSS-backed framework default.");
        Assert.That(editor.Text, Is.EqualTo("unchanged text"));
        Assert.That((editor.SelectionStart, editor.SelectionLength), Is.EqualTo((2, 4)));
    }

    [Test]
    public void Drawable_status_bar_transition_requests_paint_and_retires_when_the_band_is_removed()
    {
        using var fixture = new ManagedWindowFixture();
        fixture.Root.SetStyleSheets([TransitionSheet()]);
        var bar = new StatusBar([new StatusBarPanel("Ready")]);
        SetFromTransitionState(bar);
        fixture.Window.SetStatusBar(bar);
        fixture.Window.PaintWithOutcome();

        SetToTransitionState(bar);
        fixture.Window.PaintWithOutcome();

        Assert.That(fixture.Window.Coordinator!.HasActiveTransitions, Is.False);
        Assert.That(fixture.Native.LastContinuousRendering, Is.True,
            "The status band owns the only active transition, so it must keep frames scheduled.");

        bar.RemoveClass("clock-transition");
        bar.AddClass("clock-no-transition");
        fixture.Window.PaintWithOutcome();
        Assert.That(fixture.Native.LastContinuousRendering, Is.False,
            "Removing the transition must retire the status-band paint demand.");

        bar.RemoveClass("clock-to");
        bar.AddClass("clock-from");
        bar.AddClass("clock-no-transition");
        fixture.Window.PaintWithOutcome();
        bar.RemoveClass("clock-no-transition");
        bar.AddClass("clock-transition");
        SetToTransitionState(bar);
        fixture.Window.PaintWithOutcome();
        Assert.That(fixture.Native.LastContinuousRendering, Is.True);

        fixture.Window.SetStatusBar(new StatusBar([new StatusBarPanel("Replacement")]));
        fixture.Window.PaintWithOutcome();
        Assert.That(fixture.Native.LastContinuousRendering, Is.False,
            "Replacing the band must retire the previous coordinator's transition demand.");

        fixture.Window.SetStatusBar(null);
        fixture.Window.PaintWithOutcome();
        Assert.That(fixture.Native.LastContinuousRendering, Is.False);
    }

    [TestCase(UiStatusBarEdge.Top, 40d, 27d, 40d, 28d)]
    [TestCase(UiStatusBarEdge.Left, 27d, 40d, 28d, 40d)]
    public void Mapped_surface_points_keep_status_bands_outside_content(UiStatusBarEdge edge,
        double bandSurfaceX, double bandSurfaceY, double contentSurfaceX, double contentSurfaceY)
    {
        using var fixture = new ManagedWindowFixture();
        var statusBar = new StatusBar([new StatusBarPanel("Ready", 120)]);

        Assert.That(fixture.Window.SetStatusBar(statusBar, edge, thickness: 28), Is.Null);
        fixture.Window.PaintWithOutcome();

        (double bandX, double bandY) = fixture.Window.MapSurfacePointToContent(bandSurfaceX, bandSurfaceY);
        (double contentX, double contentY) = fixture.Window.MapSurfacePointToContent(contentSurfaceX, contentSurfaceY);
        Assert.That(fixture.Window.IsStatusBarBandPoint(bandX, bandY), Is.True);
        Assert.That(fixture.Window.IsStatusBarBandPoint(contentX, contentY), Is.False);
    }

    [Test]
    public void Status_bar_keyframe_clock_captures_start_midpoint_and_end_colour_before_demand_retires()
    {
        using var fixture = new ManagedWindowFixture();
        fixture.Root.SetStyleSheets([ClockColourAnimationSheet()]);
        var bar = new StatusBar([new StatusBarPanel("Ready")]);
        bar.AddClass("clock-band-animation");
        fixture.Window.SetStatusBar(bar);

        fixture.Window.PaintWithOutcome();

        Assert.That(fixture.Native.LastContinuousRendering, Is.True,
            "The current status-band keyframe keeps the host paint demand active.");
        long start = ReadBackgroundAnimationStart(bar);
        Assert.That(CaptureStatusBarBackground(fixture.Window, bar, start), Is.EqualTo(ClockFrom));
        Assert.That(CaptureStatusBarBackground(fixture.Window, bar, start + Stopwatch.Frequency / 2),
            Is.EqualTo(ClockMidpoint));
        Assert.That(CaptureStatusBarBackground(fixture.Window, bar, start + Stopwatch.Frequency), Is.EqualTo(ClockTo));
        Assert.That(bar.HasActiveBackgroundColorTransition, Is.False);
        fixture.Window.PaintWithOutcome();
        Assert.That(fixture.Native.LastContinuousRendering, Is.False,
            "The expired status-band keyframe no longer requests continuous frames.");

        fixture.Window.SetStatusBar(null);
        Assert.That(fixture.Native.LastContinuousRendering, Is.False,
            "Retiring the animated band clears its host paint demand.");
    }

    [Test]
    public void Tool_tip_keyframe_clock_captures_start_midpoint_and_end_colour_then_retires_demand()
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true);
        fixture.Root.SetStyleSheets([ClockColourAnimationSheet()]);
        fixture.MainTarget.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(100));
        var target = new Button("Target");
        target.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        target.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        target.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(28));
        fixture.MainTarget.AddChild(target);
        using IDisposable registration = fixture.Window.RegisterToolTip(target, "Clock tooltip");
        fixture.Window.PaintWithOutcome();
        Assert.That(fixture.Window.Coordinator!.TryGetDisplayBounds(target, out LogicalBounds bounds), Is.True);

        fixture.Window.ObserveToolTipPointerMove(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
        CompletePendingToolTipDelay(fixture.Window);
        Label label = CurrentToolTipLabel(fixture.Window);
        long start = ReadBackgroundAnimationStart(label);

        (RgbaColor Colour, bool Active) initial = CaptureToolTipBackground(fixture.Window, label, start);
        Assert.That(initial.Colour, Is.EqualTo(ClockFrom));
        Assert.That(initial.Active, Is.True);

        fixture.Window.PaintWithOutcome();
        Assert.That(fixture.Native.LastContinuousRendering, Is.True,
            "The drawable tooltip keyframe contributes to the host paint demand.");

        (RgbaColor Colour, bool Active) midpoint = CaptureToolTipBackground(
            fixture.Window, label, start + Stopwatch.Frequency / 2);
        Assert.That(midpoint.Colour, Is.EqualTo(ClockMidpoint));
        Assert.That(midpoint.Active, Is.True);

        (RgbaColor Colour, bool Active) endpoint = CaptureToolTipBackground(
            fixture.Window, label, start + Stopwatch.Frequency);
        Assert.That(endpoint.Colour, Is.EqualTo(ClockTo));
        Assert.That(endpoint.Active, Is.False);

        fixture.Window.PaintWithOutcome();
        Assert.That(fixture.Native.LastContinuousRendering, Is.False,
            "The expired tooltip keyframe no longer requests continuous frames.");
    }

    [Test]
    public void Tool_tip_leave_retires_the_attempt_before_its_delayed_completion_can_publish()
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true);
        fixture.MainTarget.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(100));
        var target = new Button("Target");
        target.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        target.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        target.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(28));
        fixture.MainTarget.AddChild(target);
        using IDisposable registration = fixture.Window.RegisterToolTip(target, "Cold tooltip");
        fixture.Window.PaintWithOutcome();
        Assert.That(fixture.Window.Coordinator!.TryGetDisplayBounds(target, out LogicalBounds bounds), Is.True);

        fixture.Window.ObserveToolTipPointerMove(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
        FieldInfo attemptField = typeof(UiWindow).GetField("_toolTipAttempt", BindingFlags.Instance | BindingFlags.NonPublic)!;
        object attempt = attemptField.GetValue(fixture.Window)
            ?? throw new InvalidOperationException("The first pointer move did not start the registered tooltip's delay.");
        long generation = (long)attempt.GetType().GetProperty("Generation", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(attempt)!;

        fixture.Window.ObserveToolTipPointerLeave();
        Assert.That(attemptField.GetValue(fixture.Window), Is.Null,
            "Leaving before the delay completes retires the pending attempt.");
        fixture.Window.ObserveToolTipPointerMove(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
        Assert.That(attemptField.GetValue(fixture.Window), Is.Not.Null,
            "Returning to the same registered control after leaving rearms its tooltip delay.");
        MethodInfo complete = typeof(UiWindow).GetMethod("CompleteToolTipDelay", BindingFlags.Instance | BindingFlags.NonPublic)!;
        complete.Invoke(fixture.Window, [generation]);
        Assert.That(CaptureVisibleToolTip(fixture.Window), Is.False,
            "A late wake for the retired attempt cannot publish a tooltip overlay.");
    }

    [Test]
    public void UiPilot_combo_popup_observation_admits_only_the_current_open_session()
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true);
        var combo = new ComboBox(["Alpha", "Beta"], text: "", suggestionsEnabled: false) { Id = "choice" };
        combo.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(160));
        combo.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(30));
        fixture.Root.AddChild(combo);
        fixture.Window.PaintWithOutcome();
        fixture.Window.HandleInput(coordinator => coordinator.SetKeyboardFocus(true));
        Assert.That(fixture.Window.TrySetAccessibilityDropDownExpanded(combo, expanded: true), Is.True,
            "Opening through the existing window route creates the real ComboBox popup session.");
        fixture.Window.PaintWithOutcome();

        TestingObservation initial = fixture.Window.ObserveForTesting("test-window", new TestingRequest("choice")
        {
            ComboBoxPopupProtocol = TestingProtocol.ComboBoxPopupV1,
            ComboBoxPopupLabel = "Alpha"
        }, CancellationToken.None);
        Assert.That(initial.Status, Is.EqualTo("ok"));
        TestingComboBoxPopupState state = initial.ComboBoxPopup!;
        Assert.That(state.Rows.Select(row => row.Label), Is.EqualTo(new[] { "Alpha" }),
            "The initial request resolves the exact visible label before key-target requests omit it.");
        var current = new TestingComboBoxPopupKeyTarget(state.OwnerIdentity, state.OwnerAttachment,
            state.PopupGeneration, "Escape");
        TestingObservation admitted = fixture.Window.ObserveForTesting("test-window", new TestingRequest("choice")
        {
            ComboBoxPopupProtocol = TestingProtocol.ComboBoxPopupV1,
            ComboBoxPopupKeyTarget = current
        }, CancellationToken.None);
        Assert.That(admitted.ComboBoxPopup?.Action?.Admitted, Is.True,
            "The test host admits a typed key target for the current open session.");

        TestingObservation stale = fixture.Window.ObserveForTesting("test-window", new TestingRequest("choice")
        {
            ComboBoxPopupProtocol = TestingProtocol.ComboBoxPopupV1,
            ComboBoxPopupKeyTarget = current with { PopupGeneration = current.PopupGeneration + 1 }
        }, CancellationToken.None);
        Assert.That(stale.ComboBoxPopup?.Action?.Admitted, Is.False,
            "A target from a different popup generation is refused even while the owner remains attached.");
    }

    [Test]
    public void UiPilot_DataGrid_choice_popup_key_admission_tracks_the_exact_draft_and_generation()
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true);
        var grid = new DataGrid([DataGridColumn.FixedChoice("Status", 140, ["New", "Sent"])],
            [(IReadOnlyList<string>)["New"]]) { Id = "choice-grid" };
        grid.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(220));
        grid.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(90));
        fixture.Root.AddChild(grid);
        fixture.Window.PaintWithOutcome();

        ControlCoordinator coordinator = fixture.Window.Coordinator!;
        coordinator.SetKeyboardFocus(true);
        Assert.That(grid.SelectCell(0, 0, beginEdit: true), Is.True);
        fixture.Window.PaintWithOutcome();
        Control? editor = grid.GetFocusCellTarget(0, 0);
        Assert.That(editor, Is.TypeOf<DropDownList>());
        Assert.That(coordinator.SetKeyboardTarget(editor!), Is.True);
        Assert.That(fixture.Window.TrySetAccessibilityDropDownExpanded(editor!, expanded: true), Is.True,
            "The existing host route opens the actual selected DropDownList popup session.");
        fixture.Window.PaintWithOutcome();

        (int Row, int Column, long RowIdentity) draft = grid.TestingDraftCell!.Value;
        var cell = new TestingDataGridActionTarget(grid.TestingIdentity, grid.TestingGridAttachment,
            grid.TestingRowGeneration, draft.RowIdentity, draft.Column, "Status");
        TestingRequest metadataRequest = new("choice-grid")
        {
            DataGridProtocol = TestingProtocol.DataGridProtocolName,
            DataGridActionTarget = cell,
            ComboBoxPopupProtocol = TestingProtocol.ComboBoxPopupV1
        };
        TestingObservation metadata = fixture.Window.ObserveForTesting("test-window", metadataRequest,
            CancellationToken.None);
        Assert.That(metadata.Status, Is.EqualTo("ok"));
        Assert.That(metadata.DataGrid?.DraftCell, Is.EqualTo(new TestingDataGridCellRef(draft.Row,
            draft.Column, draft.RowIdentity, "Status")));
        Assert.That(metadata.DataGrid?.DraftEditorFocused, Is.False,
            "The popup suspends keyboard focus on its owning draft editor while remaining attached to that cell.");
        Assert.That(metadata.ComboBoxPopup, Is.Not.Null);
        TestingComboBoxPopupState popup = metadata.ComboBoxPopup!;
        long editorAttachment = metadata.DataGrid!.Cells.Single().Geometry!.ElementAttachment;
        Assert.That(popup.OwnerIdentity, Is.EqualTo(grid.TestingIdentity));
        Assert.That(popup.OwnerAttachment, Is.EqualTo(editorAttachment));
        Assert.That(popup.PopupGeneration, Is.GreaterThan(0));

        Assert.That(fixture.Window.RoutePopupKey(PopupKey.Down, repeat: false, UiKeyModifiers.None), Is.True);
        fixture.Window.PaintWithOutcome();
        TestingObservation moved = fixture.Window.ObserveForTesting("test-window", metadataRequest,
            CancellationToken.None);
        Assert.That(moved.ComboBoxPopup?.PopupGeneration, Is.EqualTo(popup.PopupGeneration));
        Assert.That(moved.ComboBoxPopup?.TentativeIndex, Is.EqualTo(1));
        Assert.That(moved.DataGrid?.Cells.Single().CommittedText, Is.EqualTo("New"),
            "Popup navigation changes only the tentative choice until the user commits it.");

        var current = new TestingComboBoxPopupKeyTarget(grid.TestingIdentity, editorAttachment,
            popup.PopupGeneration, "Down");
        TestingObservation admitted = fixture.Window.ObserveForTesting("test-window", metadataRequest with
        {
            ComboBoxPopupKeyTarget = current
        }, CancellationToken.None);
        Assert.That(admitted.ComboBoxPopup?.Action?.Admitted, Is.True,
            "The key is admitted while this exact choice editor owns the open popup generation.");

        TestingObservation staleGeneration = fixture.Window.ObserveForTesting("test-window", metadataRequest with
        {
            ComboBoxPopupKeyTarget = current with { PopupGeneration = current.PopupGeneration + 1 }
        }, CancellationToken.None);
        Assert.That(staleGeneration.ComboBoxPopup?.Action?.Admitted, Is.False,
            "A key from an earlier popup generation is refused without affecting the active grid draft.");

        TestingObservation wrongOwner = fixture.Window.ObserveForTesting("test-window", metadataRequest with
        {
            ComboBoxPopupKeyTarget = current with { OwnerIdentity = current.OwnerIdentity + 1 }
        }, CancellationToken.None);
        Assert.That(wrongOwner.ComboBoxPopup?.Action?.Admitted, Is.False,
            "A popup key for a different owner cannot act on this DataGrid draft.");

        TestingObservation staleCell = fixture.Window.ObserveForTesting("test-window", metadataRequest with
        {
            DataGridActionTarget = cell with { RowGeneration = cell.RowGeneration + 1 },
            ComboBoxPopupKeyTarget = current
        }, CancellationToken.None);
        Assert.That(staleCell.Status, Is.EqualTo("stale"),
            "A popup key cannot fall through when its exact DataGrid cell generation is stale.");
    }

    [Test]
    public void UiPilot_combo_editor_reference_tracks_its_owner_and_only_admits_the_current_focused_editor()
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true);
        var first = new ComboBox(["Alpha"], text: "", suggestionsEnabled: true) { Id = "first-choice" };
        var second = new ComboBox(["Beta"], text: "", suggestionsEnabled: true) { Id = "second-choice" };
        first.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(160));
        first.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(30));
        second.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(160));
        second.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(30));
        fixture.Root.AddChild(first);
        fixture.Root.AddChild(second);
        fixture.Window.PaintWithOutcome();

        TestingObservation ownerLookup = fixture.Window.ObserveForTesting("test-window", new TestingRequest
        {
            ComboBoxEditorProtocol = TestingProtocol.ComboBoxEditorProtocolName,
            ComboBoxEditorOwnerId = "first-choice"
        }, CancellationToken.None);
        Assert.That(ownerLookup.Status, Is.EqualTo("ok"));
        Assert.That(ownerLookup.ComboBoxEditorProtocol, Is.EqualTo(TestingProtocol.ComboBoxEditorProtocolName));
        Assert.That(ownerLookup.ComboBoxEditorOwnerId, Is.EqualTo("first-choice"));
        Assert.That(ownerLookup.Element?.Kind, Is.EqualTo("TextBox"));
        Assert.That(ownerLookup.Element?.Id, Is.Null, "The editor pin does not invent a public editor ID.");
        TestingExactTargetReference reference = ownerLookup.ExactTarget!;
        Assert.That(reference.ComboBoxOwner?.Identity, Is.EqualTo(TestingElementReader.TestingIdentity(first)));
        Assert.That(reference.Identity, Is.EqualTo(TestingElementReader.TestingIdentity(first.Editor)));

        TestingObservation current = fixture.Window.ObserveForTesting("test-window", new TestingRequest
        {
            ComboBoxEditorProtocol = TestingProtocol.ComboBoxEditorProtocolName,
            ExactTargetProtocol = TestingProtocol.ExactTargetProtocolName,
            ExactTarget = reference
        }, CancellationToken.None);
        Assert.That(current.Status, Is.EqualTo("ok"));
        Assert.That(current.ComboBoxEditorProtocol, Is.EqualTo(TestingProtocol.ComboBoxEditorProtocolName));
        Assert.That(current.ComboBoxEditorKeyboardAdmitted, Is.False,
            "An editor without the focused owner's current suggestion session cannot use its keyboard exception.");
        fixture.Window.HandleInput(coordinator =>
        {
            coordinator.SetKeyboardFocus(true);
            Assert.That(coordinator.SetKeyboardTarget(first.Editor), Is.True);
        });
        fixture.Window.HandleInput(coordinator => coordinator.InputText("Al"));
        Assert.That(fixture.Window.IsAccessibilityDropDownExpanded(first), Is.True,
            "The real editor input route opens suggestions for this ComboBox.");
        fixture.Window.PaintWithOutcome();
        TestingObservation continued = fixture.Window.ObserveForTesting("test-window", new TestingRequest
        {
            ComboBoxEditorProtocol = TestingProtocol.ComboBoxEditorProtocolName,
            ExactTargetProtocol = TestingProtocol.ExactTargetProtocolName,
            ExactTarget = reference
        }, CancellationToken.None);
        Assert.That(continued.Window?.InputBlocked, Is.True,
            "Suggestions still block ordinary window input.");
        Assert.That(continued.ComboBoxEditorKeyboardAdmitted, Is.True,
            "The same focused and writable editor may continue typing through its own suggestions popup.");

        TestingObservation typed = fixture.Window.ObserveForTesting("test-window", new TestingRequest
        {
            ComboBoxEditorProtocol = TestingProtocol.ComboBoxEditorProtocolName,
            ExactTargetProtocol = TestingProtocol.ExactTargetProtocolName,
            ExactTarget = reference,
            ControlStateProtocol = TestingProtocol.ControlStateProtocolName
        }, CancellationToken.None);
        Assert.That(typed.Status, Is.EqualTo("ok"));
        Assert.That(typed.ControlState?.Focused, Is.True);
        Assert.That(typed.Window?.InputBlocked, Is.True);
        Assert.That(typed.ComboBoxEditorKeyboardAdmitted, Is.True,
            "Typed ControlState observations retain the editor-specific admission alongside the window blocker.");

        first.Editor.IsReadOnly = true;
        fixture.Window.PaintWithOutcome();
        TestingObservation readOnly = fixture.Window.ObserveForTesting("test-window", new TestingRequest
        {
            ComboBoxEditorProtocol = TestingProtocol.ComboBoxEditorProtocolName,
            ExactTargetProtocol = TestingProtocol.ExactTargetProtocolName,
            ExactTarget = reference
        }, CancellationToken.None);
        Assert.That(readOnly.Status, Is.EqualTo("ok"));
        Assert.That(readOnly.ComboBoxEditorKeyboardAdmitted, Is.False,
            "A read-only editor is not admitted for typing even when the owner pin is current.");

        first.Editor.IsReadOnly = false;
        fixture.Window.PaintWithOutcome();
        if (fixture.Window.IsAccessibilityDropDownExpanded(first))
            fixture.Window.RoutePopupKey(PopupKey.Escape, repeat: false, UiKeyModifiers.None);
        Assert.That(fixture.Window.TrySetAccessibilityDropDownExpanded(second, expanded: true), Is.True);
        fixture.Window.PaintWithOutcome();
        TestingObservation foreignPopup = fixture.Window.ObserveForTesting("test-window", new TestingRequest
        {
            ComboBoxEditorProtocol = TestingProtocol.ComboBoxEditorProtocolName,
            ExactTargetProtocol = TestingProtocol.ExactTargetProtocolName,
            ExactTarget = reference
        }, CancellationToken.None);
        Assert.That(foreignPopup.ComboBoxEditorKeyboardAdmitted, Is.False,
            "An open popup owned by a different ComboBox does not admit keyboard input to this editor.");

        first.Dispose();
        var replacement = new ComboBox(["Gamma"], text: "", suggestionsEnabled: true) { Id = "first-choice" };
        replacement.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(160));
        replacement.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(30));
        fixture.Root.AddChild(replacement);
        fixture.Window.PaintWithOutcome();
        TestingObservation replaced = fixture.Window.ObserveForTesting("test-window", new TestingRequest
        {
            ComboBoxEditorProtocol = TestingProtocol.ComboBoxEditorProtocolName,
            ExactTargetProtocol = TestingProtocol.ExactTargetProtocolName,
            ExactTarget = reference
        }, CancellationToken.None);
        Assert.That(replaced.Status, Is.EqualTo("stale"),
            "Reusing the public ID for a new owner does not revive the old editor reference.");
    }

    [TestCase(200d)]
    [TestCase(280d)]
    [TestCase(235d)]
    public void UiPilot_list_view_resize_release_requires_the_latest_real_operation(double viewWidth)
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true);
        var view = new ListView([new ListViewColumn("Name", 120), new ListViewColumn("Value", 100)])
        {
            Id = "resizable-list"
        };
        view.AddItem(new ListViewItem(["alpha", "one"]));
        view.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        view.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(viewWidth));
        view.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(100));
        fixture.Root.AddChild(view);
        fixture.Window.PaintWithOutcome();

        ControlCoordinator coordinator = fixture.Window.Coordinator!;
        Assert.That(coordinator.TryGetDisplayBounds(view.Header, out LogicalBounds header), Is.True);
        double firstStartX = header.X + view.ColumnWidths.Widths[0];
        double startY = header.Y + header.Height / 2;
        double firstEndX = firstStartX + 30;
        bool firstPressed = false;
        fixture.Window.HandleInput(windowCoordinator =>
            firstPressed = windowCoordinator.PointerPressed(firstStartX, startY));
        Assert.That(firstPressed, Is.True, "The current first divider starts an ordinary ListView resize.");
        Assert.That(view.TryGetTestingResizeCapture(coordinator, null, out long firstOperation, out _, out _,
            out _, out _, out _), Is.True);

        fixture.Window.HandleInput(windowCoordinator => windowCoordinator.PointerMoved(firstEndX, startY));
        fixture.Window.PaintWithOutcome();
        fixture.Window.HandleInput(windowCoordinator => windowCoordinator.PointerReleased(firstEndX, startY));
        fixture.Window.PaintWithOutcome();
        Assert.That(view.ColumnWidths.Widths, Is.EqualTo(new[] { 150d, 100d }));

        var originalReleaseRequest = new TestingRequest("resizable-list")
        {
            ControlStateProtocol = TestingProtocol.ControlStateProtocolName,
            ListViewResizeTarget = new TestingListViewResizeTarget(
                TestingElementReader.TestingIdentity(view), view.AttachmentVersion, 0, "Name", 120, 100, 150)
            {
                ExpectRelease = true,
                ExpectedOperationIdentity = firstOperation
            }
        };

        TestingObservation firstRelease = fixture.Window.ObserveForTesting("test-window", originalReleaseRequest,
            CancellationToken.None);
        Assert.That(firstRelease.Status, Is.EqualTo("ok"));
        Assert.That(firstRelease.ControlState?.ListViewResizeAction?.Status, Is.EqualTo("released"));
        Assert.That(firstRelease.ControlState?.ListViewResizeAction?.OperationIdentity, Is.EqualTo(firstOperation));
        Assert.That(firstRelease.ControlState?.ListViewResizeAction?.CurrentWidth, Is.EqualTo(150));
        Assert.That(firstRelease.ControlState?.ListViewResizeAction?.CurrentNeighbourWidth, Is.EqualTo(100));

        fixture.Window.PaintWithOutcome();
        Assert.That(coordinator.TryGetDisplayBounds(view.Header, out header), Is.True);
        double secondStartX = header.X + view.ColumnWidths.Widths[0];
        double widthsBeforeSecondGesture = view.ColumnWidths.Widths[0];
        bool secondPressed = false;
        fixture.Window.HandleInput(windowCoordinator =>
            secondPressed = windowCoordinator.PointerPressed(secondStartX, startY));
        Assert.That(secondPressed, Is.True, "The same divider remains available for a later ordinary resize.");
        Assert.That(view.TryGetTestingResizeCapture(coordinator, null, out long laterOperation, out _, out _,
            out _, out _, out _), Is.True);
        Assert.That(laterOperation, Is.GreaterThan(firstOperation));
        fixture.Window.HandleInput(windowCoordinator => windowCoordinator.PointerReleased(secondStartX, startY));
        fixture.Window.PaintWithOutcome();
        Assert.That(view.ColumnWidths.Widths, Is.EqualTo(new[] { widthsBeforeSecondGesture, 100d }),
            "The second press and release leaves both column widths unchanged.");

        TestingObservation repeatedRelease = fixture.Window.ObserveForTesting("test-window", originalReleaseRequest,
            CancellationToken.None);
        Assert.That(repeatedRelease.Status, Is.EqualTo("ok"));
        Assert.That(repeatedRelease.ControlState?.ListViewResizeAction?.Status, Is.EqualTo("stale"),
            "A later resize cannot make the earlier release observation current again just because widths match.");
        Assert.That(repeatedRelease.ControlState?.ListViewResizeAction?.Admitted, Is.False);
        Assert.That(repeatedRelease.ControlState?.ListViewResizeAction?.CurrentWidth, Is.EqualTo(150));
        Assert.That(repeatedRelease.ControlState?.ListViewResizeAction?.CurrentNeighbourWidth, Is.EqualTo(100));
    }

    [Test]
    public void UiPilot_list_view_resize_projects_translated_divider_and_refuses_scaled_drag()
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true);
        var view = new ListView([new ListViewColumn("Name", 120), new ListViewColumn("Value", 100)])
        {
            Id = "resizable-list"
        };
        view.AddItem(new ListViewItem(["alpha", "one"]));
        view.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        view.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(220));
        view.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(100));
        view.LocalStyle.Set(StyleProperties.Transform, new TransformList(
            TransformOperation.Translate(TransformLength.Pixels(-91.2), TransformLength.Pixels(0))));
        fixture.Root.AddChild(view);
        fixture.Window.PaintWithOutcome();

        ControlCoordinator coordinator = fixture.Window.Coordinator!;
        Assert.That(coordinator.TryGetDisplayBounds(view.Header, out LogicalBounds header), Is.True);
        double startX = 28.8;
        double startY = header.Y + header.Height / 2;
        TestingListViewResizeTarget target = new(TestingElementReader.TestingIdentity(view), view.AttachmentVersion,
            0, "Name", 120, 100, 150)
        {
            ExpectedStartX = startX,
            ExpectedStartY = startY,
            ExpectedEndX = startX + 30,
            ExpectedEndY = startY
        };
        TestingObservation admitted = fixture.Window.ObserveForTesting("test-window", new TestingRequest("resizable-list")
        {
            ControlStateProtocol = TestingProtocol.ControlStateProtocolName,
            ListViewResizeTarget = target
        }, CancellationToken.None);
        TestingListViewResizeAdmission action = admitted.ControlState!.ListViewResizeAction!;
        Assert.That(action.Admitted, Is.True);
        Assert.That(action.StartX, Is.EqualTo(startX));

        Assert.That(coordinator.PointerPressed(action.StartX!.Value, action.StartY!.Value), Is.True);
        fixture.Native.NativeInputBlocked = true;
        Assert.That(view.TryGetTestingResizeCapture(coordinator, null, out long operation,
            out double capturedPointerX, out double capturedStartX, out _, out _, out _), Is.True);
        Assert.That(capturedPointerX, Is.EqualTo(startX));
        Assert.That(capturedStartX, Is.EqualTo(startX),
            "The capture keeps the actual fractional window point used for admission.");
        TestingListViewResizeTarget continueTarget = target with
        {
            ContinueCapture = true,
            ExpectedOperationIdentity = operation
        };
        TestingObservation captureState = fixture.Window.ObserveForTesting("test-window", new TestingRequest("resizable-list")
        {
            ControlStateProtocol = TestingProtocol.ControlStateProtocolName,
            ListViewResizeTarget = continueTarget
        }, CancellationToken.None);
        Assert.That(captureState.ControlState!.ListViewResizeAction!.Status, Is.EqualTo("captured"),
            captureState.ControlState.ListViewResizeAction.Detail);
        coordinator.PointerMoved(action.EndX!.Value, action.EndY!.Value);
        fixture.Window.PaintWithOutcome();
        Assert.That(view.ColumnWidths.Widths[0], Is.EqualTo(150));
        TestingObservation movedState = fixture.Window.ObserveForTesting("test-window", new TestingRequest("resizable-list")
        {
            ControlStateProtocol = TestingProtocol.ControlStateProtocolName,
            ListViewResizeTarget = continueTarget with { ExpectTargetWidth = true }
        }, CancellationToken.None);
        Assert.That(movedState.Status, Is.EqualTo("ok"), movedState.Detail);
        Assert.That(movedState.ControlState!.ListViewResizeAction!.Status, Is.EqualTo("captured"));
        coordinator.PointerReleased(action.EndX.Value, action.EndY.Value);
        fixture.Native.NativeInputBlocked = false;

        view.LocalStyle.Set(StyleProperties.Transform, new TransformList(TransformOperation.Scale(2)));
        fixture.Window.PaintWithOutcome();
        Assert.That(coordinator.TryGetDisplayBounds(view.Header, out header), Is.True);
        double scaledX = header.X + view.ColumnWidths.Widths[0] * 2;
        double scaledY = header.Y + header.Height / 2;
        TestingListViewResizeTarget scaledTarget = new(TestingElementReader.TestingIdentity(view), view.AttachmentVersion,
            0, "Name", 150, 100, 180)
        {
            ExpectedStartX = scaledX,
            ExpectedStartY = scaledY,
            ExpectedEndX = scaledX + 30,
            ExpectedEndY = scaledY
        };
        TestingObservation refused = fixture.Window.ObserveForTesting("test-window", new TestingRequest("resizable-list")
        {
            ControlStateProtocol = TestingProtocol.ControlStateProtocolName,
            ListViewResizeTarget = scaledTarget
        }, CancellationToken.None);
        Assert.That(refused.ControlState!.ListViewResizeAction!.Status, Is.EqualTo("unsupported"));
        Assert.That(refused.ControlState.ListViewResizeAction.Admitted, Is.False);
        Assert.That(coordinator.HasMouseInteraction, Is.False,
            "The test route refuses scale before any pointer interaction starts.");
    }

    [Test]
    public void UiPilot_list_view_resize_cancelled_by_viewport_clip_restores_width_and_allows_a_fresh_gesture()
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true);
        var view = new ListView([new ListViewColumn("Name", 120), new ListViewColumn("Value", 100)])
        {
            Id = "resizable-list"
        };
        view.AddItem(new ListViewItem(["alpha", "one"]));
        view.SelectedItem = view.Items[0];
        view.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        view.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(280));
        view.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(100));
        fixture.Root.AddChild(view);
        fixture.Window.PaintWithOutcome();

        ControlCoordinator coordinator = fixture.Window.Coordinator!;
        Assert.That(coordinator.TryGetDisplayBounds(view.Header, out LogicalBounds header), Is.True);
        double dividerX = header.X + view.ColumnWidths.Widths[0];
        double pointerY = header.Y + header.Height / 2;
        fixture.Window.HandleInput(current => Assert.That(current.PointerPressed(dividerX, pointerY), Is.True));
        Assert.That(view.TryGetTestingResizeCapture(coordinator, null, out _, out _, out _, out _, out _, out _), Is.True);

        fixture.Window.HandleInput(current => current.PointerMoved(dividerX + 20, pointerY));
        fixture.Window.PaintWithOutcome();
        Assert.That(view.ColumnWidths.Widths, Is.EqualTo(new[] { 140d, 100d }));

        view.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(200));
        fixture.Window.PaintWithOutcome();
        Assert.That(view.ColumnWidths.Widths, Is.EqualTo(new[] { 120d, 100d }),
            "Clipping the header while the divider is held cancels the resize and restores its starting widths.");
        Assert.That(view.TryGetTestingResizeCapture(coordinator, null, out _, out _, out _, out _, out _, out _), Is.False);
        Assert.That(view.SelectedItem, Is.SameAs(view.Items[0]));

        fixture.Window.HandleInput(current => current.PointerReleased(dividerX + 20, pointerY));
        fixture.Window.PaintWithOutcome();
        Assert.That(coordinator.TryGetDisplayBounds(view.Header, out header), Is.True);
        double freshDividerX = header.X + view.ColumnWidths.Widths[0];
        fixture.Window.HandleInput(current => Assert.That(current.PointerPressed(freshDividerX, pointerY), Is.True));
        Assert.That(view.TryGetTestingResizeCapture(coordinator, null, out _, out _, out _, out _, out _, out _), Is.True);
        fixture.Window.HandleInput(current => current.PointerMoved(freshDividerX + 10, pointerY));
        fixture.Window.HandleInput(current => current.PointerReleased(freshDividerX + 10, pointerY));
        fixture.Window.PaintWithOutcome();
        Assert.That(view.ColumnWidths.Widths, Is.EqualTo(new[] { 130d, 100d }));
        Assert.That(view.SelectedItem, Is.SameAs(view.Items[0]));
    }

    [Test]
    public void UiPilot_ListBox_rows_are_scoped_by_occurrence_and_guarded_by_identity()
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true,
            nativeWindow: new FakeClipboardNativeWindow());
        var list = new ListBox { Id = "contacts" };
        list.CheckBoxes = true;
        list.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        list.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(260));
        list.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(50));
        var emailsByItem = new Dictionary<ListItem, string>(ReferenceEqualityComparer.Instance);
        list.SetItemTemplate(item =>
        {
            var card = new UiInstance();
            card.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            foreach ((string id, string value) in new[]
            {
                ("name", item.Text),
                ("email", emailsByItem[item]),
                ("telephone", "020 5550 0101")
            })
            {
                var label = new Label { Id = id, Text = value };
                label.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
                card.AddChild(label);
            }
            return card;
        });
        var source = new ObservableCollection<(string Name, string Email)>();
        using IDisposable binding = UiBinding.BindItems(list, source, contact =>
        {
            var item = new ListItem(contact.Name);
            emailsByItem.Add(item, contact.Email);
            return item;
        });
        var details = new UiElement { Id = "selected-contact", Tag = "div" };
        details.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        details.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(260));
        details.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(80));
        var detailsCard = new UiInstance();
        detailsCard.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var detailsEmail = new Label { Id = "email", Text = "second@example.test" };
        detailsEmail.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        detailsCard.AddChild(detailsEmail);
        details.AddChild(detailsCard);
        var plain = new ListBox { Id = "plain-list" };
        plain.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        plain.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(180));
        plain.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(50));
        plain.AddItem(new ListItem("Unlabelled item text"));
        var spacer = new UiElement { Tag = "div" };
        spacer.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        spacer.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(70));
        fixture.Root.AddChild(plain);
        fixture.Root.AddChild(spacer);
        fixture.Root.AddChild(list);
        fixture.Root.AddChild(details);
        fixture.Window.PaintWithOutcome();

        TestingObservation empty = fixture.Window.ObserveForTesting("test-window", new TestingRequest("contacts")
        {
            ListBoxProtocol = TestingProtocol.ListBoxProtocolName
        }, CancellationToken.None);
        Assert.That(empty.Status, Is.EqualTo("ok"));
        Assert.That(empty.ListBox?.Count, Is.Zero,
            "ListBox state does not require a fabricated row when the collection is empty.");

        source.Add(("Alex Morgan", "first@example.test"));
        source.Add(("Alex Morgan", "second@example.test"));
        fixture.Window.PaintWithOutcome();
        ListItem first = list.Items[0];
        ListItem second = list.Items[1];
        second.IsChecked = true;
        list.SelectedItem = second;
        fixture.Window.PaintWithOutcome();

        TestingObservation row = fixture.Window.ObserveForTesting("test-window", new TestingRequest("contacts")
        {
            ListBoxProtocol = TestingProtocol.ListBoxProtocolName,
            ListBoxTarget = new TestingListBoxTarget(1, 0, "email")
        }, CancellationToken.None);
        Assert.That(row.Status, Is.EqualTo("ok"));
        Assert.That(row.ListBox?.Row, Is.Not.Null);
        Assert.That(row.ListBox!.Row!.LabelText, Is.EqualTo("second@example.test"));
        Assert.That(row.ListBox.Row.Selected, Is.True);
        Assert.That(row.ListBox.Row.Checked, Is.True);
        Assert.That(row.ListBox.Row.Visible, Is.True);
        Assert.That(row.ListBox.Row.Identity, Is.Not.EqualTo(TestingElementReader.TestingIdentity(list.Row(first)!)));
        Assert.That(row.ListBox.Admitted, Is.True);
        Assert.That(row.Element?.HitX, Is.Not.Null);
        Assert.That(row.Element?.HitY, Is.Not.Null);
        Assert.That(fixture.Window.Coordinator!.TryGetActualHitPlacement(row.Element!.HitX!.Value,
            row.Element.HitY!.Value, out Control? actualHit, out _, out _, out _, completedLayoutOnly: true), Is.True);
        Assert.That(actualHit, Is.SameAs(list.Row(second)),
            "The reported native hit remains the actual owning ListBox row Button.");

        TestingObservation semanticRow = fixture.Window.ObserveForTesting("test-window", new TestingRequest("contacts")
        {
            ListBoxProtocol = TestingProtocol.ListBoxProtocolName,
            ListBoxTarget = new TestingListBoxTarget(1, row.ListBox.Row.Identity)
        }, CancellationToken.None);
        Assert.That(semanticRow.Status, Is.EqualTo("ok"));
        Assert.That(semanticRow.ListBox?.Row?.LabelText, Is.EqualTo("Alex Morgan"),
            "An unnamed read returns ListItem.Text rather than the card's email Label.");
        Assert.That(semanticRow.ListBox?.Row?.HitX, Is.Null);
        Assert.That(semanticRow.ListBox?.Row?.HitY, Is.Null);
        Assert.That(semanticRow.ListBox?.Admitted, Is.False,
            "An unnamed read cannot admit input through a card Label.");
        TestingObservation missingLabel = fixture.Window.ObserveForTesting("test-window", new TestingRequest("contacts")
        {
            ListBoxProtocol = TestingProtocol.ListBoxProtocolName,
            ListBoxTarget = new TestingListBoxTarget(1, row.ListBox.Row.Identity) { LabelId = "missing-label" }
        }, CancellationToken.None);
        Assert.That(missingLabel.Status, Is.EqualTo("missing"),
            "A missing named Label is still a refusal, not an unnamed row read.");
        Button secondRow = list.Row(second)!;
        Assert.That(fixture.Window.Coordinator!.TryGetDisplayPlacement(secondRow,
            out LogicalBounds secondRowBounds, out LogicalBounds secondRowClip, completedLayoutOnly: true), Is.True);
        LogicalBounds expectedVisibleRow = secondRowBounds.Intersect(secondRowClip)
            .Intersect(fixture.Window.CachedTestingGeometry!.Public.ContentBounds);
        Assert.That(expectedVisibleRow.Height, Is.GreaterThan(0));
        Assert.That(expectedVisibleRow.Height, Is.LessThan(secondRowBounds.Height), "The second row is partly clipped by the ListBox viewport.");
        TestingListBoxRow observedSemanticRow = semanticRow.ListBox!.Row!;
        Assert.That((observedSemanticRow.Left, observedSemanticRow.Top,
            observedSemanticRow.Width, observedSemanticRow.Height),
            Is.EqualTo((expectedVisibleRow.X, expectedVisibleRow.Y, expectedVisibleRow.Width, expectedVisibleRow.Height)));

        TestingObservation plainRow = fixture.Window.ObserveForTesting("test-window", new TestingRequest("plain-list")
        {
            ListBoxProtocol = TestingProtocol.ListBoxProtocolName,
            ListBoxTarget = new TestingListBoxTarget(0, 0)
        }, CancellationToken.None);
        Assert.That(plainRow.Status, Is.EqualTo("ok"));
        Assert.That(plainRow.ListBox?.Row?.LabelText, Is.EqualTo("Unlabelled item text"));
        Assert.That(plainRow.ListBox?.Row?.Visible, Is.True);
        Assert.That(plainRow.ListBox?.Row?.Width, Is.GreaterThan(0));
        Assert.That(plainRow.ListBox?.Row?.Height, Is.GreaterThan(0));
        Assert.That(plainRow.ListBox?.Row?.HitX, Is.Null);
        Assert.That(plainRow.ListBox?.Row?.HitY, Is.Null);
        Assert.That(plainRow.ListBox?.Admitted, Is.False);

        list.IsEnabled = false;
        fixture.Window.PaintWithOutcome();
        TestingObservation disabled = fixture.Window.ObserveForTesting("test-window", new TestingRequest("contacts")
        {
            ListBoxProtocol = TestingProtocol.ListBoxProtocolName,
            ListBoxTarget = new TestingListBoxTarget(1, row.ListBox.Row.Identity, "email")
        }, CancellationToken.None);
        Assert.That(disabled.ListBox?.Row?.LabelText, Is.EqualTo("second@example.test"));
        Assert.That(disabled.ListBox?.Row?.Visible, Is.True);
        Assert.That(disabled.ListBox?.Row?.Width, Is.GreaterThan(0));
        Assert.That(disabled.ListBox?.Row?.HitX, Is.Null);
        Assert.That(disabled.ListBox?.Admitted, Is.False);
        list.IsEnabled = true;
        fixture.Window.PaintWithOutcome();

        TestingObservation scoped = fixture.Window.ObserveForTesting("test-window", new TestingRequest("selected-contact")
        {
            ListBoxProtocol = TestingProtocol.ListBoxProtocolName,
            ScopedLabelId = "email"
        }, CancellationToken.None);
        Assert.That(scoped.ScopedLabel?.Text, Is.EqualTo("second@example.test"));
        Assert.That(fixture.Window.ObserveForTesting("test-window", new TestingRequest("email"), CancellationToken.None).Status,
            Is.EqualTo("ambiguous"), "Ordinary ById retains its existing ambiguity when row-local IDs repeat.");

        long movedIdentity = row.ListBox.Row.Identity;
        source.Move(1, 0);
        fixture.Window.PaintWithOutcome();
        TestingObservation moved = fixture.Window.ObserveForTesting("test-window", new TestingRequest("contacts")
        {
            ListBoxProtocol = TestingProtocol.ListBoxProtocolName,
            ListBoxTarget = new TestingListBoxTarget(0, movedIdentity, "email")
        }, CancellationToken.None);
        Assert.That(moved.Status, Is.EqualTo("ok"));
        Assert.That(moved.ListBox?.Row?.Identity, Is.EqualTo(movedIdentity),
            "A collection move retains the same row identity at its new occurrence index.");

        source.RemoveAt(0);
        fixture.Window.PaintWithOutcome();
        TestingObservation stale = fixture.Window.ObserveForTesting("test-window", new TestingRequest("contacts")
        {
            ListBoxProtocol = TestingProtocol.ListBoxProtocolName,
            ListBoxTarget = new TestingListBoxTarget(0, movedIdentity, "email")
        }, CancellationToken.None);
        Assert.That(stale.Status, Is.EqualTo("stale"),
            "Removing the occurrence cannot redirect a previously captured row identity to its replacement.");
        Assert.That(fixture.Window.ObserveForTesting("test-window", new TestingRequest("selected-contact")
        {
            ScopedLabelId = "email"
        }, CancellationToken.None).Status, Is.EqualTo("invalid"),
            "A scoped Label target cannot bypass its typed observation protocol.");
    }

    [Test]
    public void UiPilot_anchored_popup_scope_pins_same_id_controls_and_rejects_a_reopened_root()
    {
        var native = new FakeClipboardNativeWindow();
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true, nativeWindow: native);
        var ordinary = new Button("Window control") { Id = "shared-id" };
        ordinary.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        ordinary.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        ordinary.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        var anchor = CreatePopupAnchor(fixture);
        fixture.Root.AddChild(ordinary);
        fixture.Window.PaintWithOutcome();
        fixture.Window.HandleInput(coordinator => coordinator.SetKeyboardFocus(true));

        TextBox OpenPopup()
        {
            var editor = new TextBox { Id = "shared-id", Text = "popup value" };
            editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(160));
            editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
            Assert.That(fixture.Window.TryFocus(anchor), Is.True);
            Assert.That(fixture.Window.TryOpenPopup(anchor, 180, 72, _ => editor), Is.True);
            return editor;
        }

        TextBox firstEditor = OpenPopup();
        TestingObservation discovery = fixture.Window.ObserveForTesting("test-window",
            new TestingRequest { AnchoredPopupRootIdentity = 0 }, CancellationToken.None);
        Assert.That(discovery.Status, Is.EqualTo("ok"));
        Assert.That(discovery.Element, Is.Null,
            "Zero discovers only the current popup root and does not select an element.");
        long firstRootIdentity = discovery.AnchoredPopupRootIdentity!.Value;

        TestingObservation ordinaryObservation = fixture.Window.ObserveForTesting("test-window",
            new TestingRequest("shared-id"), CancellationToken.None);
        Assert.That(ordinaryObservation.Status, Is.EqualTo("ok"));
        Assert.That(ordinaryObservation.Element?.Kind, Is.EqualTo("Button"),
            "Without a popup identity, the same ID still resolves against the ordinary window tree.");
        Assert.That(ordinaryObservation.Window?.InputBlocked, Is.True);
        Assert.That(ordinaryObservation.Element?.HitX, Is.Null,
            "The ordinary window route cannot admit input through the open popup.");

        TestingObservation popupText = fixture.Window.ObserveForTesting("test-window",
            new TestingRequest("shared-id")
            {
                AnchoredPopupRootIdentity = firstRootIdentity,
                TextStateProtocol = TestingProtocol.TextStateProtocolName
            }, CancellationToken.None);
        Assert.That(popupText.Status, Is.EqualTo("ok"));
        Assert.That(popupText.Element?.Kind, Is.EqualTo("TextBox"));
        Assert.That(popupText.TextState?.Text, Is.EqualTo("popup value"));

        IPopupSession firstSession = CurrentPopup(fixture.Window);
        Assert.That(firstSession.Controls!.TryGetDisplayBounds(firstEditor, out LogicalBounds editorBounds), Is.True);
        double hitX = editorBounds.X + editorBounds.Width / 2;
        double hitY = editorBounds.Y + editorBounds.Height / 2;
        TestingObservation popupHit = fixture.Window.ObserveForTesting("test-window",
            new TestingRequest("shared-id", hitX, hitY)
            {
                AnchoredPopupRootIdentity = firstRootIdentity
            }, CancellationToken.None);
        Assert.That(popupHit.Status, Is.EqualTo("ok"));
        Assert.That(popupHit.Element?.Kind, Is.EqualTo("TextBox"));
        Assert.That((popupHit.Element?.HitX, popupHit.Element?.HitY), Is.EqualTo((hitX, hitY)));
        Assert.That(popupHit.Window?.InputBlocked, Is.False);

        ControlCoordinator firstCoordinator = firstSession.Controls!;
        var firstRepeatTarget = firstCoordinator.CaptureTextRepeatTarget();
        Assert.That(firstRepeatTarget.Control, Is.SameAs(firstEditor));
        firstEditor.Select(firstEditor.Text.Length, 0);
        Assert.That(fixture.Window.RepeatPopupTextInput(firstCoordinator, firstEditor,
            firstRepeatTarget.AttachmentVersion, firstRepeatTarget.FocusRevision,
            firstRepeatTarget.InteractionGeneration, "x", key: null, shift: false,
            static () => true, firstRepeatTarget.DisableStamp), Is.True);
        Assert.That(firstEditor.Text, Is.EqualTo("popup valuex"),
            "The captured text target accepts a repeat while its popup is current.");

        Assert.That(fixture.Window.RoutePopupKey(PopupKey.Escape, repeat: false, UiKeyModifiers.None), Is.True);
        TextBox secondEditor = OpenPopup();
        TestingObservation oldIdentity = fixture.Window.ObserveForTesting("test-window",
            new TestingRequest("shared-id")
            {
                AnchoredPopupRootIdentity = firstRootIdentity,
                TextStateProtocol = TestingProtocol.TextStateProtocolName
            }, CancellationToken.None);
        Assert.That(oldIdentity.Status, Is.EqualTo("stale"));
        Assert.That(oldIdentity.Element, Is.Null,
            "A stale pin cannot fall through to the ordinary tree or the newly opened popup.");
        Assert.That(oldIdentity.AnchoredPopupRootIdentity, Is.Not.EqualTo(firstRootIdentity));

        long secondRootIdentity = oldIdentity.AnchoredPopupRootIdentity!.Value;
        TestingObservation newIdentity = fixture.Window.ObserveForTesting("test-window",
            new TestingRequest("shared-id")
            {
                AnchoredPopupRootIdentity = secondRootIdentity,
                TextStateProtocol = TestingProtocol.TextStateProtocolName
            }, CancellationToken.None);
        Assert.That(newIdentity.Status, Is.EqualTo("ok"));
        Assert.That(newIdentity.TextState?.Text, Is.EqualTo(secondEditor.Text));

        string successorText = secondEditor.Text;
        Assert.That(fixture.Window.RepeatPopupTextInput(firstCoordinator, firstEditor,
            firstRepeatTarget.AttachmentVersion, firstRepeatTarget.FocusRevision,
            firstRepeatTarget.InteractionGeneration, "stale", key: null, shift: false,
            static () => true, firstRepeatTarget.DisableStamp), Is.False);
        Assert.That(secondEditor.Text, Is.EqualTo(successorText),
            "A repeat captured from the retired popup cannot edit the replacement with the same ID.");

        Assert.That(fixture.Window.RoutePopupText("fresh", repeat: false, UiKeyModifiers.None), Is.True);
        Assert.That(secondEditor.Text, Is.EqualTo(successorText + "fresh"),
            "Fresh input still reaches the replacement popup editor.");
    }

    [Test]
    public void Timing_read_handle_keeps_wrapped_samples_and_previous_reads_are_immutable()
    {
        const long start = 1;
        long spacing = Stopwatch.Frequency / 1000;
        var handle = new UiTimingReadHandle(start);

        for (int index = 0; index < 520; index++)
        {
            long at = Stopwatch.Frequency * 2L + index * spacing;
            handle.RecordDraw(at, at, at, succeeded: true);
        }
        long lastDrawAt = Stopwatch.Frequency * 2L + 519 * spacing;
        long firstObservedAt = lastDrawAt + Stopwatch.Frequency / 4;
        handle.RecordPostWait(25, firstObservedAt);
        UiTimingSnapshot first = handle.ReadLatest()!;

        Assert.That(first, Is.Not.Null);
        Assert.That(first.SuccessfulHostDrawsPerSecond, Is.EqualTo(256d),
            "The 512-entry ring reports its 2-second draw rate after wrapping.");
        Assert.That(first.DrawRateIsLowerBound, Is.True,
            "The oldest sample is still within the two-second window when the ring is full.");
        Assert.That(first.LastSuccessfulDrawTimestamp, Is.EqualTo(lastDrawAt));
        Assert.That(first.SampledPostWait, Is.EqualTo(UiTimingReadHandle.ToDuration(25)));

        long secondDrawStart = firstObservedAt + spacing;
        for (int index = 520; index < 820; index++)
        {
            long at = secondDrawStart + (index - 520) * spacing;
            handle.RecordDraw(at, at, at, succeeded: true);
        }
        long laterObservedAt = secondDrawStart + 299 * spacing + Stopwatch.Frequency / 4;
        handle.RecordPostWait(40, laterObservedAt);
        UiTimingSnapshot second = handle.ReadLatest()!;

        Assert.That(second, Is.Not.SameAs(first));
        Assert.That(second.PublishedAtTimestamp, Is.GreaterThan(first.PublishedAtTimestamp));
        Assert.That(first.LastSampledPostTimestamp, Is.EqualTo(firstObservedAt),
            "A later publication must not mutate a snapshot already returned to a reader.");
    }

    [Test]
    public void Custom_drawing_frame_demand_tracks_visible_content_and_stops_on_close()
    {
        using var fixture = new ManagedWindowFixture();
        var drawing = new FrameRequestDrawing { RequestsFrames = true };
        drawing.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        drawing.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(80));
        drawing.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(30));
        fixture.Root.AddChild(drawing);

        Assert.That(fixture.Window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
        Assert.That(fixture.Window.Coordinator!.TryGetDisplayBounds(drawing, out LogicalBounds bounds), Is.True);
        Assert.That(bounds.Width, Is.GreaterThan(0));
        Assert.That(bounds.Height, Is.GreaterThan(0));
        Assert.That(drawing.DrawCount, Is.GreaterThan(0), "The visible custom drawing must run in an ordinary window paint.");
        Assert.That(fixture.Native.LastContinuousRendering, Is.True,
            "A visible custom drawing that asks for its next frame keeps native painting active.");

        drawing.RequestsFrames = false;
        Assert.That(fixture.Window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
        Assert.That(fixture.Native.LastContinuousRendering, Is.False,
            "The demand ends when a later successful drawing stops asking for frames.");

        drawing.RequestsFrames = true;
        Assert.That(fixture.Window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
        Assert.That(fixture.Native.LastContinuousRendering, Is.True,
            "A visible request can start again after the prior demand has ended.");

        int drawsBeforeHide = drawing.DrawCount;
        drawing.LocalStyle.Set(StyleProperties.Visibility, VisibilityMode.Hidden);
        Assert.That(fixture.Window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
        Assert.That(drawing.DrawCount, Is.EqualTo(drawsBeforeHide), "Hidden content is not captured for drawing.");
        Assert.That(fixture.Native.LastContinuousRendering, Is.False,
            "A hidden drawing cannot keep native painting active.");

        drawing.LocalStyle.Set(StyleProperties.Visibility, VisibilityMode.Visible);
        Assert.That(fixture.Window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
        Assert.That(drawing.DrawCount, Is.GreaterThan(drawsBeforeHide));
        Assert.That(fixture.Native.LastContinuousRendering, Is.True,
            "A visible drawing can request frames again after it has been hidden.");

        fixture.Root.RemoveChild(drawing);
        Assert.That(fixture.Window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
        Assert.That(fixture.Native.LastContinuousRendering, Is.False,
            "A detached drawing cannot keep native painting active.");

        fixture.Root.AddChild(drawing);
        Assert.That(fixture.Window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
        Assert.That(fixture.Native.LastContinuousRendering, Is.True);
        fixture.Window.RequestClose();
        Assert.That(fixture.Native.LastContinuousRendering, Is.False,
            "Closing the window retires its outstanding custom drawing demand.");
    }

    [Test]
    public void Indeterminate_progress_shares_window_demand_and_stops_when_no_visible_bar_needs_frames()
    {
        using var fixture = new ManagedWindowFixture();
        ProgressBar first = CreateProgressBar("first", 0);
        ProgressBar second = CreateProgressBar("second", 20);
        fixture.Root.AddChild(first);
        fixture.Root.AddChild(second);

        Assert.That(fixture.Window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
        Assert.That(fixture.Native.LastContinuousRendering, Is.False,
            "Determinate bars do not request extra presentation frames.");

        ProgressBar translated = CreateProgressBar("translated", 0);
        LogicalBounds contentBounds = fixture.Window.CachedTestingGeometry!.Public.ContentBounds;
        translated.LocalStyle.Set(LayoutProperties.MarginLeft, contentBounds.Width + 80);
        translated.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(60));
        translated.LocalStyle.Set(StyleProperties.Transform,
            new TransformList(TransformOperation.TranslateX(TransformLength.Pixels(-contentBounds.Width - 40))));
        fixture.Root.AddChild(translated);

        first.Mode = ProgressBarMode.Indeterminate;
        second.Mode = ProgressBarMode.Indeterminate;
        Assert.That(fixture.Window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
        Assert.That(fixture.Native.LastContinuousRendering, Is.True,
            "Visible indeterminate bars use the window's existing presentation clock.");

        first.Mode = ProgressBarMode.Determinate;
        Assert.That(fixture.Window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
        Assert.That(fixture.Native.LastContinuousRendering, Is.True,
            "One bar stopping does not stop another visible bar's animation.");

        second.IsEnabled = false;
        Assert.That(fixture.Window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
        Assert.That(fixture.Native.LastContinuousRendering, Is.False,
            "A disabled indeterminate bar shows a static segment and no longer needs frames.");

        translated.Mode = ProgressBarMode.Indeterminate;
        Assert.That(fixture.Window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
        Assert.That(fixture.Native.LastContinuousRendering, Is.True,
            "A track starting beyond the content viewport requests frames after its transform moves it into view.");

        translated.LocalStyle.Set(StyleProperties.Transform,
            new TransformList(TransformOperation.TranslateX(TransformLength.Pixels(-contentBounds.Width - 200))));
        Assert.That(fixture.Window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
        Assert.That(fixture.Native.LastContinuousRendering, Is.False,
            "The next successful paint retires demand after the transformed track leaves the viewport.");

        second.IsEnabled = true;
        Assert.That(fixture.Window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
        Assert.That(fixture.Native.LastContinuousRendering, Is.True);
        second.LocalStyle.Set(StyleProperties.Visibility, VisibilityMode.Hidden);
        Assert.That(fixture.Window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
        Assert.That(fixture.Native.LastContinuousRendering, Is.False,
            "A hidden bar cannot keep native painting active.");

        second.LocalStyle.Set(StyleProperties.Visibility, VisibilityMode.Visible);
        Assert.That(fixture.Window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
        Assert.That(fixture.Native.LastContinuousRendering, Is.True);
        fixture.Root.RemoveChild(second);
        Assert.That(fixture.Window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
        Assert.That(fixture.Native.LastContinuousRendering, Is.False,
            "A detached bar cannot keep native painting active.");

        fixture.Root.AddChild(second);
        Assert.That(fixture.Window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
        Assert.That(fixture.Native.LastContinuousRendering, Is.True);
        fixture.Window.RequestClose();
        Assert.That(fixture.Native.LastContinuousRendering, Is.False,
            "Closing the window retires its outstanding progress demand.");

        static ProgressBar CreateProgressBar(string id, int value)
        {
            var progress = new ProgressBar { Id = id, Value = value };
            progress.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            progress.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
            progress.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(16));
            return progress;
        }
    }

    [Test]
    public void Tool_tip_width_and_padding_follow_framework_defaults_and_owner_author_rules()
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true);
        fixture.MainTarget.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(100));
        var target = new Button("Target");
        target.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        target.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        target.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(28));
        fixture.MainTarget.AddChild(target);
        fixture.Root.SetThemeStyleSheets([]);
        Assert.That(fixture.Root.ThemeStyleSheets, Is.Empty,
            "This fallback check must not inherit any owner theme sheets.");
        const string text = "alpha bravo charlie delta echo foxtrot golf hotel india juliet kilo lima";
        using IDisposable registration = fixture.Window.RegisterToolTip(target, text);

        Label defaultLabel = ShowToolTip(fixture, target);
        AssertToolTipLayout(defaultLabel, maxWidth: 320, left: 8, right: 8, StyleOrigin.Framework,
            fixture.Window, expectedColour: null, expectedOuterWidth: 320);
        Assert.That(defaultLabel.Text, Is.EqualTo(text));
        Assert.That(CaptureToolTipLabelDrawing(fixture.Window, defaultLabel).Foreground,
            Is.EqualTo(new RgbaColor(24, 24, 24, 255)), "The tooltip without owner styles keeps its fallback text colour.");
        Assert.That(CaptureToolTipBackground(fixture.Window, defaultLabel, Stopwatch.GetTimestamp()).Colour,
            Is.EqualTo(new RgbaColor(255, 248, 220, 255)), "The tooltip without owner styles keeps its fallback background colour.");

        RgbaColor authorColour = new(23, 51, 79, 255);
        fixture.Root.SetStyleSheets([ToolTipAuthorSheet(120, 12, 10, authorColour)]);
        Label authoredLabel = ShowToolTip(fixture, target);
        AssertToolTipLayout(authoredLabel, maxWidth: 120, left: 12, right: 10, StyleOrigin.Author,
            fixture.Window, authorColour, expectedOuterWidth: 120);
        Assert.That(authoredLabel.Text, Is.EqualTo(text));

        fixture.Root.SetStyleSheets([ToolTipAuthorSheet(480, 12, 10, authorColour)]);
        Label ownerCappedLabel = ShowToolTip(fixture, target);
        AssertToolTipLayout(ownerCappedLabel, maxWidth: 480, left: 12, right: 10, StyleOrigin.Author,
            fixture.Window, authorColour, expectedOuterWidth: 320);

        fixture.Root.SetStyleSheets([]);
        Label resetLabel = ShowToolTip(fixture, target);
        AssertToolTipLayout(resetLabel, maxWidth: 320, left: 8, right: 8, StyleOrigin.Framework,
            fixture.Window, expectedColour: null, expectedOuterWidth: 320);

        fixture.MainTarget.RemoveChild(target);
        fixture.Window.PaintWithOutcome();
        Assert.That(CaptureVisibleToolTip(fixture.Window), Is.False,
            "Detaching the registered target must retire its tooltip on the ordinary owner paint.");
    }

    [Test]
    public void Tool_tip_registration_unlinks_before_invalidate_failure_and_cannot_retire_same_target_successor()
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true);
        fixture.MainTarget.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(100));
        var target = new Button("Target");
        target.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        target.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        target.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(28));
        fixture.MainTarget.AddChild(target);
        IDisposable original = fixture.Window.RegisterToolTip(target, "Original tooltip");
        fixture.Window.PaintWithOutcome();
        Assert.That(fixture.Window.Coordinator!.TryGetDisplayBounds(target, out LogicalBounds bounds), Is.True);
        fixture.Window.ObserveToolTipPointerMove(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
        CompletePendingToolTipDelay(fixture.Window);
        Assert.That(CaptureVisibleToolTip(fixture.Window), Is.True,
            "The registration must own an actual current tooltip overlay before native invalidation is made to fail.");

        var sentinel = new InvalidOperationException("tooltip invalidate sentinel");
        fixture.Native.NextInvalidateFailure = sentinel;
        AssertSameException(() => original.Dispose(), sentinel);

        IDisposable successor = fixture.Window.RegisterToolTip(target, "Successor tooltip");
        Assert.That(() => original.Dispose(), Throws.Nothing);
        Assert.That(() => fixture.Window.RegisterToolTip(target, "Duplicate tooltip"), Throws.TypeOf<InvalidOperationException>());
        successor.Dispose();
        using IDisposable replacement = fixture.Window.RegisterToolTip(target, "Replacement tooltip");
    }

    [Test]
    public void Dynamic_tool_tip_reads_only_on_open_and_explicit_refresh_and_keeps_original_expiry()
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true);
        fixture.MainTarget.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(100));
        var target = new Button("Target");
        target.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        target.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        target.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(28));
        fixture.MainTarget.AddChild(target);

        int calls = 0;
        string? value = "Value before hover";
        bool tryRecursiveRefresh = false;
        bool recursiveRefreshResult = true;
        using IDisposable registration = fixture.Window.RegisterToolTip(target, () =>
        {
            calls++;
            if (calls == 1)
                target.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(140));
            if (tryRecursiveRefresh)
            {
                recursiveRefreshResult = fixture.Window.RefreshToolTip(target);
                target.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(180));
            }
            return value;
        });

        Assert.That(calls, Is.Zero, "Registration does not read application text.");
        fixture.Window.PaintWithOutcome();
        Assert.That(calls, Is.Zero, "Ordinary paint does not read application text.");
        Assert.That(fixture.Window.Coordinator!.TryGetDisplayBounds(target, out LogicalBounds bounds), Is.True);
        fixture.Window.ObserveToolTipPointerMove(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
        fixture.Window.ObserveToolTipPointerLeave();
        Assert.That(calls, Is.Zero, "Leaving before the delay completes does not read application text.");

        value = "Current value";
        fixture.Window.ObserveToolTipPointerMove(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
        CompletePendingToolTipDelay(fixture.Window);

        Assert.That(calls, Is.EqualTo(1));
        Assert.That(CurrentToolTipLabel(fixture.Window).Text, Is.EqualTo("Current value"));
        long generation = CurrentToolTipGeneration(fixture.Window);
        object expiry = CurrentToolTipExpiry(fixture.Window);

        fixture.Root.SetThemeStyleSheets([ToolTipAuthorSheet(180, 12, 10, new RgbaColor(23, 51, 79, 255))]);
        fixture.Window.PaintWithOutcome();
        Assert.That(calls, Is.EqualTo(1), "Theme and style recapture reuses the displayed string.");
        Assert.That(CurrentToolTipExpiry(fixture.Window), Is.SameAs(expiry));

        value = "A changed current value with a wider tooltip";
        Assert.That(fixture.Window.Coordinator.TryGetDisplayBounds(target, out LogicalBounds oldBounds), Is.True);
        tryRecursiveRefresh = true;
        Assert.That(fixture.Window.RefreshToolTip(target), Is.True);
        Assert.That(recursiveRefreshResult, Is.False, "A recursive refresh is refused without retiring the visible tip.");
        Assert.That(calls, Is.EqualTo(2));
        Assert.That(CurrentToolTipLabel(fixture.Window).Text, Is.EqualTo(value));
        Assert.That(fixture.Window.Coordinator.TryGetDisplayBounds(target, out LogicalBounds newBounds), Is.True);
        Assert.That(newBounds.Width, Is.GreaterThan(oldBounds.Width),
            "Refresh uses layout completed after the supplier changed the target width.");
        Assert.That(CurrentToolTipGeneration(fixture.Window), Is.EqualTo(generation));
        Assert.That(CurrentToolTipExpiry(fixture.Window), Is.SameAs(expiry));

        tryRecursiveRefresh = false;
        value = null;
        Assert.That(fixture.Window.RefreshToolTip(target), Is.True);
        Assert.That(calls, Is.EqualTo(3));
        Assert.That(CaptureVisibleToolTip(fixture.Window), Is.False);
        Assert.That(fixture.Window.RefreshToolTip(target), Is.False,
            "A dismissed tooltip has no visible text to refresh.");
        Assert.That(calls, Is.EqualTo(3));
    }

    [Test]
    public void Dynamic_tool_tip_invalid_text_uses_callback_reporting_and_retires_the_pending_open()
    {
        var native = new CallbackCapturingNativeWindow();
        using var fixture = new ManagedWindowFixture(nativeWindow: native, syntheticMeasurement: true);
        fixture.MainTarget.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(100));
        var target = new Button("Target");
        target.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        target.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        target.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(28));
        fixture.MainTarget.AddChild(target);

        int calls = 0;
        using IDisposable registration = fixture.Window.RegisterToolTip(target, () =>
        {
            calls++;
            return "First line\nSecond line";
        });

        Assert.That(fixture.Window.Coordinator!.TryGetDisplayBounds(target, out LogicalBounds bounds), Is.True);
        fixture.Window.ObserveToolTipPointerMove(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
        CompletePendingToolTipDelay(fixture.Window);

        Assert.That(calls, Is.EqualTo(1));
        Assert.That(native.CallbackErrors, Has.Count.EqualTo(1));
        Assert.That(native.CallbackErrors[0], Is.TypeOf<ArgumentException>());
        Assert.That(((ArgumentException)native.CallbackErrors[0]).ParamName, Is.EqualTo("text"));
        Assert.That(CaptureVisibleToolTip(fixture.Window), Is.False);
        Assert.That(fixture.Window.RefreshToolTip(target), Is.False,
            "Invalid opening text leaves no visible tooltip that can be refreshed.");
        Assert.That(calls, Is.EqualTo(1));
    }

    [Test]
    public void Dynamic_tool_tip_supplier_can_close_its_owner_before_the_pending_open_is_published()
    {
        var native = new CallbackCapturingNativeWindow();
        using var fixture = new ManagedWindowFixture(nativeWindow: native, syntheticMeasurement: true);
        fixture.MainTarget.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(100));
        var target = new Button("Target");
        target.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        target.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        target.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(28));
        fixture.MainTarget.AddChild(target);

        int calls = 0;
        using IDisposable registration = fixture.Window.RegisterToolTip(target, () =>
        {
            calls++;
            fixture.Window.RequestClose();
            return "No longer visible";
        });

        Assert.That(fixture.Window.Coordinator!.TryGetDisplayBounds(target, out LogicalBounds bounds), Is.True);
        fixture.Window.ObserveToolTipPointerMove(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
        CompletePendingToolTipDelay(fixture.Window);

        Assert.That(calls, Is.EqualTo(1));
        Assert.That(fixture.Window.State, Is.EqualTo(UiWindowState.Closed));
        Assert.That(fixture.Root.OwnerThreadId, Is.Null);
        Assert.That(target.OwnerThreadId, Is.Null);
        Assert.That(CaptureVisibleToolTip(fixture.Window), Is.False);
        Assert.That(native.CallbackErrors, Is.Empty);
        Assert.That(() => registration.Dispose(), Throws.Nothing,
            "The registration token remains safe to dispose after its owner closes.");
    }

    [Test]
    public void Dynamic_tool_tip_null_on_open_suppresses_repeated_reads_until_pointer_leaves()
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true);
        fixture.MainTarget.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(100));
        var target = new Button("Target");
        target.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        target.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        target.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(28));
        fixture.MainTarget.AddChild(target);
        int calls = 0;
        using IDisposable registration = fixture.Window.RegisterToolTip(target, () =>
        {
            calls++;
            return null;
        });

        Assert.That(fixture.Window.Coordinator!.TryGetDisplayBounds(target, out LogicalBounds bounds), Is.True);
        double x = bounds.X + bounds.Width / 2;
        double y = bounds.Y + bounds.Height / 2;
        fixture.Window.ObserveToolTipPointerMove(x, y);
        CompletePendingToolTipDelay(fixture.Window);
        Assert.That(calls, Is.EqualTo(1));
        Assert.That(CaptureVisibleToolTip(fixture.Window), Is.False);

        fixture.Window.ObserveToolTipPointerMove(x, y);
        Assert.That(calls, Is.EqualTo(1), "The pointer must leave before another delayed opening is admitted.");
        fixture.Window.ObserveToolTipPointerLeave();
        fixture.Window.ObserveToolTipPointerMove(x, y);
        CompletePendingToolTipDelay(fixture.Window);
        Assert.That(calls, Is.EqualTo(2));
    }

    [Test]
    public void Dynamic_tool_tip_refresh_cannot_retire_a_successor_registered_by_its_supplier()
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true);
        fixture.MainTarget.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(100));
        var target = new Button("Target");
        target.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        target.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        target.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(28));
        fixture.MainTarget.AddChild(target);

        IDisposable? registration = null;
        IDisposable? successor = null;
        bool replaceRegistration = false;
        registration = fixture.Window.RegisterToolTip(target, () =>
        {
            if (!replaceRegistration) return "Original dynamic tooltip";
            replaceRegistration = false;
            registration!.Dispose();
            successor = fixture.Window.RegisterToolTip(target, "Successor tooltip");
            return "Stale supplier result";
        });

        Assert.That(fixture.Window.Coordinator!.TryGetDisplayBounds(target, out LogicalBounds bounds), Is.True);
        double x = bounds.X + bounds.Width / 2;
        double y = bounds.Y + bounds.Height / 2;
        fixture.Window.ObserveToolTipPointerMove(x, y);
        CompletePendingToolTipDelay(fixture.Window);
        Assert.That(CurrentToolTipLabel(fixture.Window).Text, Is.EqualTo("Original dynamic tooltip"));

        replaceRegistration = true;
        Assert.That(fixture.Window.RefreshToolTip(target), Is.False);
        Assert.That(CaptureVisibleToolTip(fixture.Window), Is.False);

        fixture.Window.ObserveToolTipPointerLeave();
        fixture.Window.ObserveToolTipPointerMove(x, y);
        CompletePendingToolTipDelay(fixture.Window);
        Assert.That(CurrentToolTipLabel(fixture.Window).Text, Is.EqualTo("Successor tooltip"));

        successor?.Dispose();
    }

    [Test]
    public void Dynamic_tool_tip_refresh_uses_live_layout_after_an_unrelated_label_changes()
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true);
        fixture.MainTarget.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(100));
        var target = new Button("Target");
        target.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        target.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        target.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(28));
        fixture.MainTarget.AddChild(target);
        var unrelated = new Label { Text = "Before" };
        unrelated.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        fixture.Root.AddChild(unrelated);
        int calls = 0;
        string value = "Before refresh";
        using IDisposable registration = fixture.Window.RegisterToolTip(target, () =>
        {
            calls++;
            return value;
        });

        Assert.That(fixture.Window.Coordinator!.TryGetDisplayBounds(target, out LogicalBounds bounds), Is.True);
        fixture.Window.ObserveToolTipPointerMove(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
        CompletePendingToolTipDelay(fixture.Window);
        Assert.That(CurrentToolTipLabel(fixture.Window).Text, Is.EqualTo(value));

        unrelated.Text = "The unrelated label changed in the same application callback";
        value = "Current after the label changed";
        Assert.That(fixture.Window.RefreshToolTip(target), Is.True);
        Assert.That(calls, Is.EqualTo(2));
        Assert.That(CurrentToolTipLabel(fixture.Window).Text, Is.EqualTo(value));
    }

    [Test]
    public void Win32AccessibilityTextProjectionUsesTheAuthoredEditorFrameWidth()
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true,
            prepareEditor: PrepareAccessibilityEditorGeometry);
        var editor = new TextEditor { Text = "abcd", WordWrap = false };
        editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        editor.LocalStyle.Set(LayoutProperties.BoxSizing, LayoutBoxSizing.BorderBox);
        editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(60));
        editor.LocalStyle.Set(StyleProperties.TextEditorFrameWidth, 5);
        fixture.Root.AddChild(editor);

        fixture.Window.PaintWithOutcome();

        var projection = new Win32AccessibilityProjection(fixture.Window, new Win32AccessibilityOptions
        {
            Names = new Dictionary<UiElement, string> { [editor] = "Exact editor" }
        });
        Win32AccessibleSnapshot snapshot = projection.Capture();
        Win32AccessibleNode document = snapshot.Nodes.Values.Single(node =>
            node.Role == Win32AccessibleRole.Document && node.Name == "Exact editor");
        Assert.That(document.Text, Is.Not.Null);
        Assert.That(document.Text!.Geometry, Is.Not.Null,
            "The snapshot must carry the geometry prepared during the ordinary paint/layout pass.");
        Assert.That(document.Text.TextBounds, Is.EqualTo(new LogicalBounds(
            document.Bounds.X + 5, document.Bounds.Y + 5,
            document.Bounds.Width - 10, document.Bounds.Height - 10)));
        Assert.That((document.Text.OriginX, document.Text.OriginY),
            Is.EqualTo((document.Bounds.X + 5, document.Bounds.Y + 5)));
    }

    [Test]
    public void Win32AccessibilityTextProjectionMapsEditorBoundsButKeepsSourceTextOrigin()
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true,
            prepareEditor: PrepareAccessibilityEditorGeometry);
        var editor = new TextEditor { Text = "abcd", WordWrap = false };
        editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        editor.LocalStyle.Set(LayoutProperties.BoxSizing, LayoutBoxSizing.BorderBox);
        editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(60));
        editor.LocalStyle.Set(StyleProperties.TextEditorFrameWidth, 5);
        editor.LocalStyle.Set(StyleProperties.Transform, new TransformList(
            TransformOperation.Translate(TransformLength.Pixels(30), TransformLength.Pixels(0)),
            TransformOperation.Scale(1.5, 1)));
        fixture.Root.AddChild(editor);

        fixture.Window.PaintWithOutcome();

        ControlCoordinator coordinator = fixture.Window.Coordinator!;
        Assert.That(fixture.Root.TryGetLayoutBounds(editor, out LayoutBox sourceBox), Is.True);
        DisplayTransform transform = coordinator.GetDisplayTransform(editor);
        Assert.That(coordinator.TryGetDisplayPlacement(editor, out LogicalBounds displayedBounds,
            out LogicalBounds displayedClip, completedLayoutOnly: true), Is.True);
        Win32AccessibleSnapshot snapshot = new Win32AccessibilityProjection(fixture.Window,
            new Win32AccessibilityOptions { Names = new Dictionary<UiElement, string> { [editor] = "Scaled editor" } }).Capture();
        Win32AccessibleNode document = snapshot.Nodes.Values.Single(node =>
            node.Role == Win32AccessibleRole.Document && node.Name == "Scaled editor");

        Assert.That(document.Bounds, Is.EqualTo(displayedBounds));
        LogicalBounds sourceTextBounds = editor.GetTextBounds(sourceBox.ContentBox);
        Assert.That(document.Text!.TextBounds,
            Is.EqualTo(transform.Map(sourceTextBounds).Intersect(displayedBounds.Intersect(displayedClip))));
        Assert.That(document.Text.Transform, Is.EqualTo(transform));
        Assert.That(document.Text.OriginX, Is.EqualTo(sourceTextBounds.X - editor.AccessibilityHorizontalScroll));
        Assert.That(document.Text.OriginY, Is.EqualTo(sourceTextBounds.Y - editor.AccessibilityVerticalScroll));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void Win32AccessibilityTextProjectionUsesTheScrolledOuterClipWithEitherEditorGutter(bool gutterEnabled)
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true,
            prepareEditor: PrepareAccessibilityEditorGeometry);
        var viewport = new UiElement();
        viewport.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        viewport.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        viewport.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(80));
        viewport.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        var content = new UiElement();
        content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var spacer = new UiElement();
        spacer.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        spacer.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        var editor = new TextEditor
        {
            Id = "outer-scrolled-editor",
            Text = string.Join('\n', Enumerable.Repeat("one long editor line that exceeds the viewport width", 8)),
            WordWrap = false,
            ShowHorizontalScrollBar = gutterEnabled
        };
        editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(220));
        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(64));
        var trailingSpacer = new UiElement();
        trailingSpacer.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        trailingSpacer.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(100));
        content.AddChild(spacer);
        content.AddChild(editor);
        content.AddChild(trailingSpacer);
        viewport.AddChild(content);
        fixture.Root.AddChild(viewport);
        fixture.Window.PaintWithOutcome();
        viewport.ScrollTo(0, 54);
        fixture.Window.PaintWithOutcome();

        var projection = new Win32AccessibilityProjection(fixture.Window, new Win32AccessibilityOptions
        {
            Names = new Dictionary<UiElement, string> { [editor] = "Outer scrolled editor" }
        });
        Win32AccessibleNode document = projection.Capture().Nodes.Values.Single(node =>
            node.Role == Win32AccessibleRole.Document && node.Name == "Outer scrolled editor");
        Assert.That(fixture.Window.Coordinator!.TryGetCompletedInputPlacement(editor, out _, out LogicalBounds contentBox,
            out LogicalBounds editorClip), Is.True);
        LogicalBounds fullTextBounds = editor.GetTextBounds(contentBox);
        Assert.That(contentBox.Y, Is.LessThan(editorClip.Y), "The outer scroll clips the editor's top edge.");
        Assert.That(document.Text!.TextBounds, Is.EqualTo(fullTextBounds.Intersect(editorClip)));
        Assert.That(document.Text.OriginY, Is.EqualTo(fullTextBounds.Y - editor.AccessibilityVerticalScroll).Within(0.01));
        Assert.That(document.Text.OriginX, Is.EqualTo(fullTextBounds.X - editor.AccessibilityHorizontalScroll).Within(0.01));
        Assert.That(editor.HorizontalScrollBarGutterEnabled, Is.EqualTo(gutterEnabled));
    }

    [Test]
    public void Win32AccessibilityProjectionUsesCompletedClippedLayoutAndRetainsOffscreenRecords()
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true);
        var overlay = new UiElement();
        overlay.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        overlay.LocalStyle.Set(LayoutProperties.Position, PositionMode.Relative);
        overlay.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(140));
        overlay.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        var underlay = CreateButton("Underlay");
        underlay.IsEnabled = false;
        SetAbsoluteOrigin(underlay, top: 8);
        var overlayButton = CreateButton("Overlay");
        SetAbsoluteOrigin(overlayButton, top: 0);
        overlay.AddChild(underlay);
        overlay.AddChild(overlayButton);
        var viewport = new UiElement();
        viewport.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        viewport.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        viewport.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(48));
        viewport.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        var content = new UiElement();
        content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var visible = new Button("Visible");
        visible.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        visible.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        visible.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        var belowViewport = new Button("Below");
        belowViewport.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        belowViewport.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        belowViewport.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        var outsideViewport = new Button("Outside");
        outsideViewport.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        outsideViewport.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        outsideViewport.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        content.AddChild(visible);
        content.AddChild(belowViewport);
        content.AddChild(outsideViewport);
        viewport.AddChild(content);
        fixture.Root.AddChild(overlay);
        fixture.Root.AddChild(viewport);
        fixture.Window.PaintWithOutcome();

        var projection = new Win32AccessibilityProjection(fixture.Window, new Win32AccessibilityOptions
        {
            Names = new Dictionary<UiElement, string>
            {
                [underlay] = "Disabled underlay action",
                [overlayButton] = "Overlay action",
                [visible] = "Visible action",
                [belowViewport] = "Partly clipped action",
                [outsideViewport] = "Offscreen action"
            }
        });
        Win32AccessibleSnapshot snapshot = projection.Capture();
        Win32AccessibleNode root = snapshot.Nodes[1];
        Win32AccessibleNode underlayNode = snapshot.Nodes.Values.Single(node => node.Name == "Disabled underlay action");
        Win32AccessibleNode overlayNode = snapshot.Nodes.Values.Single(node => node.Name == "Overlay action");
        Win32AccessibleNode visibleNode = snapshot.Nodes.Values.Single(node => node.Name == "Visible action");
        Win32AccessibleNode clippedNode = snapshot.Nodes.Values.Single(node => node.Name == "Partly clipped action");
        Win32AccessibleNode offscreenNode = snapshot.Nodes.Values.Single(node => node.Name == "Offscreen action");
        Assert.That(fixture.Window.Coordinator!.TryGetCompletedInputPlacement(visible, out _, out _, out LogicalBounds visibleClip), Is.True);
        Assert.That(fixture.Window.Coordinator.TryGetCompletedInputPlacement(belowViewport, out LogicalBounds clippedBounds,
            out _, out LogicalBounds clippedClip), Is.True);
        Assert.That(root.Children.ToList().IndexOf(overlayNode.Id), Is.LessThan(root.Children.ToList().IndexOf(underlayNode.Id)),
            "The visually higher sibling appears first in reading order even though it paints last.");
        Assert.That(underlayNode.Enabled, Is.False);
        Assert.That(underlayNode.Name, Is.EqualTo("Disabled underlay action"));
        var session = new Win32AccessibilitySession(null!, fixture.Window, new Win32AccessibilityOptions());
        Assert.That(session.Root.HitTest(snapshot, root, overlayNode.Bounds.X + 4, overlayNode.Bounds.Y + 12)?.Id,
            Is.EqualTo(overlayNode.Id), "The later painted sibling receives the point despite appearing first in reading order.");
        Assert.That(session.Root.HitTest(snapshot, root, underlayNode.Bounds.X + 4, underlayNode.Bounds.Bottom - 2)?.Id,
            Is.EqualTo(underlayNode.Id), "The disabled underlay remains hit-testable in its visible strip and keeps its description.");
        Assert.That(visibleNode.IsOffscreen, Is.False);
        Assert.That(visibleNode.HitBounds, Is.EqualTo(visibleNode.Bounds.Intersect(visibleClip)));
        Assert.That(clippedNode.IsOffscreen, Is.False);
        Assert.That(clippedNode.HitBounds, Is.EqualTo(clippedBounds.Intersect(clippedClip)));
        Assert.That(clippedNode.HitBounds!.Value.Height, Is.GreaterThan(0).And.LessThan(clippedBounds.Height));
        double clippedY = clippedNode.HitBounds.Value.Y + clippedNode.HitBounds.Value.Height / 2;
        Assert.That(session.Root.HitTest(snapshot, root, clippedBounds.X + 8, clippedY)?.Id, Is.EqualTo(clippedNode.Id));
        Assert.That(session.Root.HitTest(snapshot, root, clippedBounds.X + 8,
            clippedNode.HitBounds.Value.Bottom + 1), Is.Null,
            "A point inside the child's layout box but outside its completed clip has no child hit.");
        Assert.That(offscreenNode.IsOffscreen, Is.True);
        Assert.That(snapshot.Nodes.ContainsKey(offscreenNode.Id), Is.True,
            "The completed projection retains the named control record even when layout clips it from view.");
        Assert.That(session.Root.HitTest(snapshot, root, offscreenNode.Bounds.X + 2, offscreenNode.Bounds.Y + 2), Is.Null);

        static Button CreateButton(string caption)
        {
            var button = new Button(caption);
            button.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            button.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
            button.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
            return button;
        }

        static void SetAbsoluteOrigin(Button button, double top)
        {
            button.LocalStyle.Set(LayoutProperties.Position, PositionMode.Absolute);
            button.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(0));
            button.LocalStyle.Set(LayoutProperties.Top, LayoutInset.Pixels(top));
        }
    }

    [Test]
    public void Win32AccessibilitySyntheticRadioGroupHitTestVisitsItsNamedMembers()
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true);
        using var group = new RadioButtonGroup(fixture.Root);
        var first = new RadioButton(group);
        first.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        first.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(160));
        first.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        var second = new RadioButton(group);
        second.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        second.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(160));
        second.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        fixture.Root.AddChild(first);
        fixture.Root.AddChild(second);
        fixture.Window.PaintWithOutcome();

        var projection = new Win32AccessibilityProjection(fixture.Window, new Win32AccessibilityOptions
        {
            Names = new Dictionary<UiElement, string>
            {
                [first] = "First choice",
                [second] = "Second choice"
            }
        });
        Win32AccessibleSnapshot snapshot = projection.Capture();
        Win32AccessibleNode groupNode = snapshot.Nodes.Values.Single(node => node.Role == Win32AccessibleRole.RadioGroup);
        Win32AccessibleNode secondNode = snapshot.Nodes.Values.Single(node => node.Name == "Second choice");
        var session = new Win32AccessibilitySession(null!, fixture.Window, new Win32AccessibilityOptions());

        Assert.That(groupNode.HitBounds!.Value.Width, Is.Zero,
            "The synthetic group has no independent hit area; its member bounds supply the hit targets.");
        Assert.That(session.Root.HitTest(snapshot, snapshot.Nodes[1], secondNode.Bounds.X + 8,
            secondNode.Bounds.Y + 8)?.Id, Is.EqualTo(secondNode.Id));
        Win32AccessibleSnapshot withoutPaintOrder = snapshot with { HitOrder = null };
        Assert.That(session.Root.HitTest(withoutPaintOrder, withoutPaintOrder.Nodes[1], secondNode.Bounds.X + 8,
            secondNode.Bounds.Y + 8)?.Id, Is.EqualTo(secondNode.Id),
            "The synthetic RadioGroup fallback visits a member outside the group's empty hit bounds.");
    }

    [Test]
    public void Win32AccessibilityHitTestFindsExpandedChoicesAboveAndBelowTheirOwners()
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true);
        var top = CreateCombo("Top A", "Top B");
        var spacer = new Button("Underlying content");
        spacer.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        spacer.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(160));
        spacer.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(135));
        var bottom = CreateCombo("Bottom A", "Bottom B");
        fixture.Root.AddChild(top);
        fixture.Root.AddChild(spacer);
        fixture.Root.AddChild(bottom);
        fixture.Window.PaintWithOutcome();
        var projection = new Win32AccessibilityProjection(fixture.Window, new Win32AccessibilityOptions
        {
            Names = new Dictionary<UiElement, string>
            {
                [top] = "Top choices",
                [spacer] = "Underlying content",
                [bottom] = "Bottom choices"
            }
        });
        var session = new Win32AccessibilitySession(null!, fixture.Window, new Win32AccessibilityOptions());
        fixture.Window.HandleInput(coordinator => coordinator.SetKeyboardFocus(true));

        Assert.That(fixture.Window.TrySetAccessibilityDropDownExpanded(top, expanded: true), Is.True);
        fixture.Window.PaintWithOutcome();
        Win32AccessibleSnapshot belowSnapshot = projection.Capture();
        Win32AccessibleNode topOwner = belowSnapshot.Nodes.Values.Single(node => node.Name == "Top choices");
        Win32AccessibleNode belowChoice = belowSnapshot.Nodes.Values.Single(node => node.Name == "Top B");
        Assert.That(belowChoice.IsOffscreen, Is.False);
        Assert.That(belowChoice.Bounds.Y, Is.GreaterThanOrEqualTo(topOwner.Bounds.Bottom));
        Assert.That(session.Root.HitTest(belowSnapshot, belowSnapshot.Nodes[1],
            belowChoice.Bounds.X + 4, belowChoice.Bounds.Y + 4)?.Id, Is.EqualTo(belowChoice.Id));
        double belowPointX = belowChoice.Bounds.X + 4;
        double belowPointY = belowChoice.Bounds.Y + 4;

        Assert.That(fixture.Window.TrySetAccessibilityDropDownExpanded(top, expanded: false), Is.True);
        fixture.Window.PaintWithOutcome();
        Assert.That(projection.Capture().Nodes.Values.Any(node => node.Name == "Top B"), Is.False,
            "Closing the dropdown removes its retired popup option from the next projection.");
        Win32AccessibleSnapshot dismissedBelowSnapshot = projection.Capture();
        Win32AccessibleNode underlyingNode = dismissedBelowSnapshot.Nodes.Values.Single(node => node.Name == "Underlying content");
        Assert.That(session.Root.HitTest(dismissedBelowSnapshot, dismissedBelowSnapshot.Nodes[1], belowPointX, belowPointY)?.Id,
            Is.EqualTo(underlyingNode.Id), "The underlying button receives the same point after popup dismissal.");

        Assert.That(fixture.Window.TrySetAccessibilityDropDownExpanded(bottom, expanded: true), Is.True);
        fixture.Window.PaintWithOutcome();
        Win32AccessibleSnapshot aboveSnapshot = projection.Capture();
        Win32AccessibleNode bottomOwner = aboveSnapshot.Nodes.Values.Single(node => node.Name == "Bottom choices");
        Win32AccessibleNode aboveChoice = aboveSnapshot.Nodes.Values.Single(node => node.Name == "Bottom B");
        Assert.That(aboveChoice.IsOffscreen, Is.False);
        Assert.That(aboveChoice.Bounds.Bottom, Is.LessThanOrEqualTo(bottomOwner.Bounds.Y));
        Assert.That(session.Root.HitTest(aboveSnapshot, aboveSnapshot.Nodes[1],
            aboveChoice.Bounds.X + 4, aboveChoice.Bounds.Y + 4)?.Id, Is.EqualTo(aboveChoice.Id));
        double abovePointX = aboveChoice.Bounds.X + 4;
        double abovePointY = aboveChoice.Bounds.Y + 4;
        Assert.That(fixture.Window.TrySetAccessibilityDropDownExpanded(bottom, expanded: false), Is.True);
        fixture.Window.PaintWithOutcome();
        Win32AccessibleSnapshot dismissedAboveSnapshot = projection.Capture();
        Assert.That(session.Root.HitTest(dismissedAboveSnapshot, dismissedAboveSnapshot.Nodes[1], abovePointX, abovePointY)?.Id,
            Is.EqualTo(underlyingNode.Id), "The underlying button receives the same point after the upper popup closes.");

        static ComboBox CreateCombo(string first, string second)
        {
            var combo = new ComboBox([first, second], text: first, suggestionsEnabled: false);
            combo.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(160));
            combo.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
            return combo;
        }
    }

    [Test]
    public void Win32AccessibilityProjectionNamesSameKindTextBoxesAndProtectsTheirValues()
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true);
        fixture.MainTarget.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(150));
        TextBox billing = AddAccessibilityTextBox(fixture, "billing@example.test");
        TextBox shipping = AddAccessibilityTextBox(fixture, "shipping@example.test", isReadOnly: true);
        TextBox password = AddAccessibilityTextBox(fixture, "secret-value", isPassword: true);
        fixture.Window.PaintWithOutcome();

        var projection = CreateTextBoxProjection(fixture.Window,
            (billing, "Billing email"), (shipping, "Shipping email"), (password, "Account password"));
        Win32AccessibleSnapshot snapshot = projection.Capture();
        Win32AccessibleNode billingNode = ProjectedTextBox(snapshot, "Billing email");
        Win32AccessibleNode shippingNode = ProjectedTextBox(snapshot, "Shipping email");
        Win32AccessibleNode passwordNode = ProjectedTextBox(snapshot, "Account password");

        Assert.That(billingNode.Role, Is.EqualTo(Win32AccessibleRole.Edit));
        Assert.That(shippingNode.Role, Is.EqualTo(Win32AccessibleRole.Edit));
        Assert.That(passwordNode.Role, Is.EqualTo(Win32AccessibleRole.Edit));
        Assert.That(new[] { billingNode.Id, shippingNode.Id, passwordNode.Id }.Distinct().Count(), Is.EqualTo(3));
        Assert.That(billingNode.Text!.Value, Is.EqualTo("billing@example.test"));
        Assert.That(shippingNode.Text!.Value, Is.EqualTo("shipping@example.test"));
        Assert.That(shippingNode.Text.IsReadOnly, Is.True);
        Assert.That(passwordNode.IsPassword, Is.True);
        Assert.That(passwordNode.Text, Is.Null, "A password field keeps its name and protected state but exposes no text value.");

        Assert.That(projection.TryAct(shippingNode.Id, Win32AccessibleAction.SetValue, snapshot.DocumentGeneration,
            textRevision: shippingNode.Text.Revision, value: "blocked@example.test"), Is.False);
        Assert.That(projection.TryAct(passwordNode.Id, Win32AccessibleAction.SetValue, snapshot.DocumentGeneration,
            textRevision: password.InputRevision, value: "replacement-secret"), Is.False);
        Assert.That(shipping.Text, Is.EqualTo("shipping@example.test"));
        Assert.That(password.Text, Is.EqualTo("secret-value"));

        Assert.That(projection.TryAct(billingNode.Id, Win32AccessibleAction.SetValue, snapshot.DocumentGeneration,
            textRevision: billingNode.Text.Revision, value: "billing+changed@example.test"), Is.True);
        Assert.That(billing.Text, Is.EqualTo("billing+changed@example.test"));
        Assert.That(shipping.Text, Is.EqualTo("shipping@example.test"));
        Assert.That(password.Text, Is.EqualTo("secret-value"));
        fixture.Window.PaintWithOutcome();
        Win32AccessibleNode updatedBilling = ProjectedTextBox(projection.Capture(), "Billing email");
        Assert.That(updatedBilling.Id, Is.EqualTo(billingNode.Id), "Changing one value keeps that attached field's identity.");
        Assert.That(updatedBilling.Text!.Value, Is.EqualTo("billing+changed@example.test"));
    }

    [Test]
    public void Win32AccessibilityProjectionRejectsDetachedTextBoxIdentityAfterReattach()
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true);
        fixture.MainTarget.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(80));
        TextBox field = AddAccessibilityTextBox(fixture, "before@example.test");
        fixture.Window.PaintWithOutcome();
        var projection = CreateTextBoxProjection(fixture.Window, (field, "Contact email"));
        Win32AccessibleNode original = ProjectedTextBox(projection.Capture(), "Contact email");
        int retiredId = original.Id;

        fixture.MainTarget.RemoveChild(field);
        fixture.Window.PaintWithOutcome();
        Win32AccessibleSnapshot detached = projection.Capture();
        Assert.That(detached.Nodes.ContainsKey(retiredId), Is.False);
        Assert.That(projection.TryAct(retiredId, Win32AccessibleAction.SetValue, detached.DocumentGeneration,
            textRevision: original.Text!.Revision, value: "stale@example.test"), Is.False);
        Assert.That(field.Text, Is.EqualTo("before@example.test"));

        fixture.MainTarget.AddChild(field);
        fixture.Window.PaintWithOutcome();
        Win32AccessibleSnapshot reattached = projection.Capture();
        Win32AccessibleNode current = ProjectedTextBox(reattached, "Contact email");
        Assert.That(current.Id, Is.Not.EqualTo(retiredId));
        Assert.That(current.Text!.Value, Is.EqualTo("before@example.test"));
        Assert.That(projection.TryAct(current.Id, Win32AccessibleAction.SetValue, reattached.DocumentGeneration,
            textRevision: current.Text.Revision, value: "current@example.test"), Is.True);
        Assert.That(field.Text, Is.EqualTo("current@example.test"));
        fixture.Window.PaintWithOutcome();
        Assert.That(ProjectedTextBox(projection.Capture(), "Contact email").Id, Is.EqualTo(current.Id));
    }

    private static TextBox AddAccessibilityTextBox(ManagedWindowFixture fixture, string value,
        bool isPassword = false, bool isReadOnly = false)
    {
        var textBox = new TextBox { Text = value, IsPassword = isPassword, IsReadOnly = isReadOnly };
        textBox.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        textBox.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(220));
        textBox.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        fixture.MainTarget.AddChild(textBox);
        return textBox;
    }

    private static Win32AccessibilityProjection CreateTextBoxProjection(UiWindow window,
        params (TextBox TextBox, string Name)[] namedTextBoxes) => new(window, new Win32AccessibilityOptions
        {
            Names = namedTextBoxes.ToDictionary(item => (UiElement)item.TextBox, item => item.Name)
        });

    private static Win32AccessibleNode ProjectedTextBox(Win32AccessibleSnapshot snapshot, string name) =>
        snapshot.Nodes.Values.Single(node => node.Role == Win32AccessibleRole.Edit && node.Name == name);

    [Test]
    public void Hidden_status_bar_transition_does_not_request_continuous_paint()
    {
        using var fixture = new ManagedWindowFixture();
        fixture.Root.SetStyleSheets([TransitionSheet()]);
        var bar = new StatusBar([new StatusBarPanel("Ready")]);
        bar.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
        SetFromTransitionState(bar);
        fixture.Window.SetStatusBar(bar);
        fixture.Window.PaintWithOutcome();
        SetToTransitionState(bar);

        fixture.Window.PaintWithOutcome();

        Assert.That(fixture.Native.LastContinuousRendering, Is.False);
    }

    [Test]
    public void Hidden_main_content_retires_its_transition_while_a_visible_sibling_runs_to_its_deadline()
    {
        using var fixture = new ManagedWindowFixture();
        fixture.Root.SetStyleSheets([TransitionSheet()]);
        fixture.MainTarget.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(120));
        var parent = new UiElement { Tag = "div" };
        parent.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        parent.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        var hiddenChild = new UiElement { Tag = "div" };
        hiddenChild.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        hiddenChild.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(20));
        SetFromTransitionState(hiddenChild);
        parent.AddChild(hiddenChild);
        var visibleSibling = new UiElement { Tag = "div" };
        visibleSibling.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        visibleSibling.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(20));
        SetFromTransitionState(visibleSibling);
        fixture.MainTarget.AddChild(parent);
        fixture.MainTarget.AddChild(visibleSibling);
        fixture.Window.PaintWithOutcome();
        Assert.That(fixture.Root.TryGetLayoutBounds(hiddenChild, out _), Is.True);
        Assert.That(fixture.Root.TryGetLayoutBounds(visibleSibling, out _), Is.True);

        SetToTransitionState(hiddenChild);
        SetToTransitionState(visibleSibling);
        fixture.Window.PaintWithOutcome();
        Assert.That(hiddenChild.HasActiveBackgroundColorTransition, Is.True);
        Assert.That(visibleSibling.HasActiveBackgroundColorTransition, Is.True);
        Assert.That(fixture.Window.Coordinator!.HasActiveTransitions, Is.True);
        long siblingStart = ReadBackgroundAnimationStart(visibleSibling);

        parent.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
        fixture.Window.PaintWithOutcome();
        Assert.That(fixture.Root.TryGetLayoutBounds(hiddenChild, out _), Is.False);
        Assert.That(hiddenChild.HasActiveBackgroundColorTransition, Is.False,
            "Omitting a subtree from the committed layout retires its old presentation transition.");
        Assert.That(visibleSibling.HasActiveBackgroundColorTransition, Is.True,
            "Hiding a sibling branch must not stop an independently visible transition.");
        Assert.That(fixture.Window.Coordinator!.HasActiveTransitions, Is.True);

        parent.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        fixture.Window.PaintWithOutcome();
        Assert.That(fixture.Root.TryGetLayoutBounds(hiddenChild, out _), Is.True);
        Assert.That(hiddenChild.HasActiveBackgroundColorTransition, Is.False,
            "Revealing the branch publishes its current target without reviving the retired transition.");
        Assert.That(hiddenChild.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> revealed), Is.True);
        Assert.That(revealed.Value, Is.EqualTo(new RgbaColor(112, 74, 38, 255)));
        Assert.That(visibleSibling.HasActiveBackgroundColorTransition, Is.True);

        fixture.Window.Coordinator!.AdvanceTransitions(siblingStart + Stopwatch.Frequency * 11L);
        Assert.That(visibleSibling.HasActiveBackgroundColorTransition, Is.False,
            "The visible sibling stops at the existing finite transition deadline.");
        Assert.That(fixture.Window.Coordinator!.HasActiveTransitions, Is.False);
        fixture.Window.PaintWithOutcome();
        Assert.That(fixture.Native.LastContinuousRendering, Is.False);
    }

    [Test]
    public void Main_and_status_bar_transitions_both_keep_the_same_paint_loop_active()
    {
        using var fixture = new ManagedWindowFixture();
        fixture.Root.SetStyleSheets([TransitionSheet()]);
        SetFromTransitionState(fixture.MainTarget);
        var bar = new StatusBar([new StatusBarPanel("Ready")]);
        SetFromTransitionState(bar);
        fixture.Window.SetStatusBar(bar);
        fixture.Window.PaintWithOutcome();

        SetToTransitionState(fixture.MainTarget);
        SetToTransitionState(bar);
        fixture.Window.PaintWithOutcome();

        Assert.That(fixture.Window.Coordinator!.HasActiveTransitions, Is.True);
        Assert.That(fixture.Native.LastContinuousRendering, Is.True);
    }

    [Test]
    public void Held_edge_drag_requests_continuous_paint_and_release_retires_the_last_demand()
    {
        using var fixture = new ManagedWindowFixture(syntheticMeasurement: true);
        var source = new Button("Drag source");
        source.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        source.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        var panel = new ScrollPanel(100);
        panel.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(180));
        for (int index = 0; index < 5; index++)
        {
            var row = new UiElement();
            row.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            row.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(36));
            panel.Content.AddChild(row);
        }

        fixture.Root.AddChild(source);
        fixture.Root.AddChild(panel);
        fixture.Window.PaintWithOutcome();
        Assert.That(fixture.Window.Coordinator!.TryGetDisplayBounds(source, out LogicalBounds sourceBounds), Is.True);
        Assert.That(fixture.Window.Coordinator.TryGetDisplayBounds(panel, out LogicalBounds panelBounds), Is.True);
        using IDisposable sourceRegistration = fixture.Window.DragDrop.RegisterSource(source, static () => "held value");
        using IDisposable targetRegistration = fixture.Window.DragDrop.RegisterTarget(panel, static _ => true,
            static _ => true);
        using IDisposable edgeRegistration = fixture.Window.DragDrop.RegisterEdgeScroll(panel);

        double sourceX = sourceBounds.X + sourceBounds.Width / 2;
        double sourceY = sourceBounds.Y + sourceBounds.Height / 2;
        double edgeX = panelBounds.X + panelBounds.Width / 2;
        double edgeY = panelBounds.Bottom - 2;
        fixture.Window.HandleInput(coordinator => Assert.That(coordinator.PointerPressed(sourceX, sourceY), Is.True));
        fixture.Window.HandleInput(coordinator => coordinator.PointerMoved(edgeX, edgeY));
        fixture.Window.PaintWithOutcome();

        Assert.That(fixture.Window.DragDrop.HasEdgeScrollDemand, Is.True);
        Assert.That(fixture.Native.LastContinuousRendering, Is.True,
            "A held drag in the panel edge band must keep native paint callbacks coming for edge scrolling.");

        fixture.Window.HandleInput(coordinator => coordinator.PointerReleased(edgeX, edgeY));
        fixture.Window.PaintWithOutcome();

        Assert.That(fixture.Window.DragDrop.HasEdgeScrollDemand, Is.False);
        Assert.That(fixture.Native.LastContinuousRendering, Is.False,
            "Once release removes the final edge-scroll demand, the native paint loop must stop.");
    }

    [Test]
    public void System_theme_pair_validates_both_slots_before_replacing_open_and_future_owned_window_themes()
    {
        using var fixture = new ManagedWindowFixture(UiSystemAppearance.Light, openThroughContext: true);
        StyleSheet light = PairTheme(ThemeAppearance.Light, 30);
        StyleSheet dark = PairTheme(ThemeAppearance.Dark, 60);
        fixture.Context.SetSystemThemePair(light, dark);
        AssertTheme(fixture.Root, light);

        StyleSheet invalidLight = InvalidPairTheme(ThemeAppearance.Light);
        StyleSheet invalidDark = InvalidPairTheme(ThemeAppearance.Dark);
        Assert.Throws<ArgumentException>(() => fixture.Context.SetSystemThemePair(invalidLight, dark),
            "the active light sheet must be validated before either pair member is published");
        AssertTheme(fixture.Root, light);
        Assert.Throws<ArgumentException>(() => fixture.Context.SetSystemThemePair(light, invalidDark),
            "the inactive dark sheet must be validated before either pair member is published");
        AssertTheme(fixture.Root, light);

        fixture.ReportSystemAppearance(UiSystemAppearance.Dark);
        AssertTheme(fixture.Root, dark);
        using var ownedRoot = new UiRoot();
        using var ownedWindow = fixture.OpenOwnedWindow(ownedRoot, "owned theme pair");
        AssertTheme(ownedRoot, dark);

        fixture.ReportSystemAppearance(UiSystemAppearance.Light);
        AssertTheme(fixture.Root, light);
        AssertTheme(ownedRoot, light);
        fixture.ReportSystemAppearance(UiSystemAppearance.Dark);
        AssertTheme(fixture.Root, dark);
        AssertTheme(ownedRoot, dark);

        StyleSheet replacementLight = PairTheme(ThemeAppearance.Light, 90);
        StyleSheet replacementDark = PairTheme(ThemeAppearance.Dark, 120);
        fixture.Context.SetSystemThemePair(replacementLight, replacementDark);
        AssertTheme(fixture.Root, replacementDark);
        AssertTheme(ownedRoot, replacementDark);

        fixture.ReportSystemAppearance(UiSystemAppearance.Light);
        AssertTheme(fixture.Root, replacementLight);
        AssertTheme(ownedRoot, replacementLight);
    }

    [Test]
    public void Inheriting_the_current_system_theme_does_not_notify_until_appearance_changes()
    {
        using var fixture = new ManagedWindowFixture(UiSystemAppearance.Light, openThroughContext: true);
        StyleSheet light = PairThemeWithStatusBar(ThemeAppearance.Light, 30,
            new RgbaColor(220, 230, 240, 255));
        StyleSheet dark = PairThemeWithStatusBar(ThemeAppearance.Dark, 60,
            new RgbaColor(20, 30, 40, 255));
        fixture.Context.SetSystemThemePair(light, dark);

        var bar = new StatusBar([new StatusBarPanel("Ready")]);
        fixture.Window.SetStatusBar(bar);
        fixture.Window.PaintWithOutcome();
        Assert.That(bar.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> initialBarBackground), Is.True);
        Assert.That(initialBarBackground.Value, Is.EqualTo(new RgbaColor(220, 230, 240, 255)));

        fixture.Root.SetThemeStyleSheets([light]);
        Assert.That(fixture.Root.ThemeStyleSheets[0], Is.SameAs(light),
            "The window is pinned to the same light sheet currently supplied by its context.");
        int appearanceChanges = 0;
        fixture.Window.ThemeAppearanceChanged += (_, _) => appearanceChanges++;

        fixture.Context.InheritContextTheme(fixture.Window);

        Assert.That(fixture.Root.ThemeStyleSheets[0], Is.SameAs(light));
        Assert.That(appearanceChanges, Is.Zero,
            "Removing the pin while inheriting the same light sheet does not report an appearance change.");

        fixture.ReportSystemAppearance(UiSystemAppearance.Dark);

        Assert.That(fixture.Root.ThemeStyleSheets[0], Is.SameAs(dark));
        Assert.That(appearanceChanges, Is.EqualTo(1));
        fixture.Window.PaintWithOutcome();
        Assert.That(bar.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> darkBarBackground), Is.True);
        Assert.That(darkBarBackground.Value, Is.EqualTo(new RgbaColor(20, 30, 40, 255)),
            "The attached StatusBar follows the next inherited system appearance change.");
    }

    [Test]
    public void System_theme_change_notifies_each_inherited_window_once_and_preserves_a_pinned_window_when_a_subscriber_throws()
    {
        using var fixture = new ManagedWindowFixture(UiSystemAppearance.Light, openThroughContext: true);
        StyleSheet light = PairThemeWithStatusBar(ThemeAppearance.Light, 30,
            new RgbaColor(220, 230, 240, 255));
        StyleSheet dark = PairThemeWithStatusBar(ThemeAppearance.Dark, 60,
            new RgbaColor(20, 30, 40, 255));
        fixture.Context.SetSystemThemePair(light, dark);
        using var secondRoot = new UiRoot();
        using var secondWindow = fixture.OpenRegisteredWindow(secondRoot, "second inherited");
        var secondBar = new StatusBar([new StatusBarPanel("Ready")]);
        secondWindow.SetStatusBar(secondBar);
        secondWindow.PaintWithOutcome();
        Assert.That(secondBar.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> initialBarBackground), Is.True);
        Assert.That(initialBarBackground.Value, Is.EqualTo(new RgbaColor(220, 230, 240, 255)));

        using var pinnedRoot = new UiRoot();
        StyleSheet pinned = PairTheme(ThemeAppearance.Unspecified, 90);
        pinnedRoot.SetThemeStyleSheets([pinned]);
        using var pinnedWindow = fixture.OpenRegisteredWindow(pinnedRoot, "pinned");

        int firstNotifications = 0, secondNotifications = 0, pinnedNotifications = 0;
        var sentinel = new InvalidOperationException("theme subscriber sentinel");
        fixture.Window.ThemeAppearanceChanged += (_, _) => { firstNotifications++; throw sentinel; };
        secondWindow.ThemeAppearanceChanged += (_, _) => secondNotifications++;
        pinnedWindow.ThemeAppearanceChanged += (_, _) => pinnedNotifications++;

        InvalidOperationException? observed = Assert.Throws<InvalidOperationException>(
            () => fixture.ReportSystemAppearance(UiSystemAppearance.Dark));

        Assert.That(observed, Is.SameAs(sentinel));
        Assert.That(firstNotifications, Is.EqualTo(1));
        Assert.That(secondNotifications, Is.EqualTo(1));
        Assert.That(pinnedNotifications, Is.Zero);
        AssertTheme(fixture.Root, dark);
        AssertTheme(secondRoot, dark);
        AssertTheme(pinnedRoot, pinned);
        secondWindow.PaintWithOutcome();
        Assert.That(secondBar.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> darkBarBackground), Is.True);
        Assert.That(darkBarBackground.Value, Is.EqualTo(new RgbaColor(20, 30, 40, 255)),
            "A separately hosted bar follows the inherited window theme even when another window subscriber throws.");
    }

    [Test]
    public void Context_theme_replacement_updates_the_attached_status_bar_when_appearance_stays_light()
    {
        using var fixture = new ManagedWindowFixture(openThroughContext: true);
        var bar = new StatusBar([new StatusBarPanel("Ready")]);
        fixture.Window.SetStatusBar(bar);
        StyleSheet first = StatusBarTheme(ThemeAppearance.Light, new RgbaColor(20, 40, 60, 255));
        StyleSheet replacement = StatusBarTheme(ThemeAppearance.Light, new RgbaColor(70, 90, 110, 255));

        fixture.Context.SetFixedThemeStyleSheets([first]);
        fixture.Window.PaintWithOutcome();
        Assert.That(bar.TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> firstBackground), Is.True);
        Assert.That(firstBackground.Value, Is.EqualTo(new RgbaColor(20, 40, 60, 255)));

        fixture.Context.SetFixedThemeStyleSheets([replacement]);
        fixture.Window.PaintWithOutcome();

        Assert.That(bar.TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> nextBackground), Is.True);
        Assert.That(nextBackground.Value, Is.EqualTo(new RgbaColor(70, 90, 110, 255)),
            "A different sheet with the same appearance still changes the separately hosted bar.");
    }

    [Test]
    public void Reentrant_fixed_theme_policy_from_first_window_subscriber_survives_old_system_theme_update()
    {
        using var fixture = new ManagedWindowFixture(UiSystemAppearance.Light, openThroughContext: true);
        var bar = new StatusBar([new StatusBarPanel("Ready")]);
        fixture.Window.SetStatusBar(bar);
        StyleSheet light = PairTheme(ThemeAppearance.Light, 30);
        StyleSheet dark = PairTheme(ThemeAppearance.Dark, 60);
        fixture.Context.SetSystemThemePair(light, dark);
        using var secondRoot = new UiRoot();
        using var secondWindow = fixture.OpenRegisteredWindow(secondRoot, "second inherited");
        StyleSheet newer = PairTheme(ThemeAppearance.Light, 120);
        int callbackCount = 0;
        EventHandler<UiWindowThemeAppearanceChangedEventArgs> handler = null!;
        handler = (_, _) =>
        {
            callbackCount++;
            fixture.Window.ThemeAppearanceChanged -= handler;
            fixture.Context.SetFixedThemeStyleSheets([newer]);
        };
        fixture.Window.ThemeAppearanceChanged += handler;

        fixture.ReportSystemAppearance(UiSystemAppearance.Dark);

        Assert.That(callbackCount, Is.EqualTo(1));
        Assert.That(fixture.Context.ThemeMode, Is.EqualTo(UiThemeMode.Fixed));
        AssertTheme(fixture.Root, newer);
        UiRoot statusBarRoot = (UiRoot)(typeof(UiWindow).GetField("_statusBarRoot", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(fixture.Window) ?? throw new InvalidOperationException("The status bar root was not retained."));
        Assert.That(statusBarRoot.ThemeStyleSheets, Is.EqualTo(new[] { newer }),
            "A callback that chooses a newer policy also refreshes the separately hosted bar to that policy.");
        AssertTheme(secondRoot, newer);
        using var ownedRoot = new UiRoot();
        using var ownedWindow = fixture.OpenOwnedWindow(ownedRoot, "newer fixed policy");
        AssertTheme(ownedRoot, newer);
    }

    [Test]
    public void Frame_corner_radius_tracks_native_resolution_without_cloning_cached_palette_or_old_captures()
    {
        var native = new FakeNativeWindow();
        using var fixture = new ManagedWindowFixture(nativeWindow: native);
        native.SetFrameGeometry(new UiFrameSnapshot(UiNativeTargetKind.Win32, "frame", true, false, 0, 0, 1, 24));
        fixture.Window.SetFrameThemeStyleSheets(Array.Empty<StyleSheet>());
        fixture.Window.OnGeometryChanged();

        UiFrameSnapshot roundedFrame = native.LastAppliedFrame!;
        FrameThemePalette palette = roundedFrame.Palette!;
        Assert.That(roundedFrame.CornerRadius, Is.EqualTo(8));

        native.FrameCornerRadiusOverride = 0;
        fixture.Window.OnGeometryChanged();
        UiFrameSnapshot squareFrame = native.LastAppliedFrame!;

        Assert.That(squareFrame.CornerRadius, Is.Zero);
        Assert.That(squareFrame.Palette, Is.SameAs(palette));
        Assert.That(roundedFrame.CornerRadius, Is.EqualTo(8), "A prior captured frame keeps its sampled radius.");

        native.FrameCornerRadiusOverride = null;
        fixture.Window.OnGeometryChanged();
        UiFrameSnapshot restoredFrame = native.LastAppliedFrame!;

        Assert.That(restoredFrame.CornerRadius, Is.EqualTo(8));
        Assert.That(restoredFrame.Palette, Is.SameAs(palette));
        Assert.That(squareFrame.CornerRadius, Is.Zero, "Restoring the native radius does not change an earlier capture.");
    }

    [Test]
    public void Frame_theme_setter_rejects_invalid_sheet_repeatedly_without_publishing_caption_state()
    {
        using var fixture = new ManagedWindowFixture(openThroughContext: true);
        fixture.Window.SetFrameThemeStyleSheets([SuppliedThemes.WindowsXpBlue]);
        Assert.That(fixture.Window.EffectiveCaptionLayout, Is.EqualTo(CaptionLayout.Ordinary));
        long generation = fixture.Window.CaptionLayoutGeneration;
        int invalidations = fixture.Native.InvalidateCount;
        int captionLayoutChanges = fixture.Native.CaptionLayoutChangeCount;
        StyleSheet invalid = InvalidPairTheme(ThemeAppearance.Light);

        Assert.Throws<ArgumentException>(() => fixture.Window.SetFrameThemeStyleSheets([invalid]));
        Assert.Throws<ArgumentException>(() => fixture.Window.SetFrameThemeStyleSheets([invalid]));
        Assert.That(fixture.Window.EffectiveCaptionLayout, Is.EqualTo(CaptionLayout.Ordinary));
        Assert.That(fixture.Window.CaptionLayoutGeneration, Is.EqualTo(generation));
        Assert.That(fixture.Native.InvalidateCount, Is.EqualTo(invalidations));
        Assert.That(fixture.Native.CaptionLayoutChangeCount, Is.EqualTo(captionLayoutChanges));

        fixture.Window.SetFrameThemeStyleSheets([SuppliedThemes.Windows7]);
        Assert.That(fixture.Window.EffectiveCaptionLayout, Is.EqualTo(CaptionLayout.Grouped));
        Assert.That(fixture.Window.CaptionLayoutGeneration, Is.EqualTo(generation + 1));
        Assert.That(fixture.Native.InvalidateCount, Is.EqualTo(invalidations + 1));
        Assert.That(fixture.Native.CaptionLayoutChangeCount, Is.EqualTo(captionLayoutChanges + 1));
        Assert.That(fixture.Native.LastCaptionLayoutGeneration, Is.EqualTo(generation + 1));
    }

    [Test]
    public void Geometry_changed_during_drawing_capture_skips_stale_frame_then_submits_current_geometry()
    {
        using var fixture = new ManagedWindowFixture();
        var client = new UiWindowNativeClient(fixture.Window);
        WindowGeometry updatedGeometry = new(new LogicalBounds(0, 0, 321, 240), 1);
        var control = new GeometryChangingControl(() =>
        {
            fixture.Native.SetGeometry(updatedGeometry);
            fixture.Window.OnGeometryChanged();
        });
        control.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        control.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(20));
        fixture.Root.AddChild(control);

        Assert.That(client.Paint(), Is.EqualTo(UiPaintOutcome.Skipped));
        Assert.That(control.CaptureCount, Is.EqualTo(1), "The change must happen during drawing capture.");
        Assert.That(fixture.Window.Geometry, Is.EqualTo(updatedGeometry),
            "The window must hold the new geometry after the callback returns.");
        Assert.That(fixture.DrawCount, Is.Zero, "A frame captured against stale geometry must not reach the renderer.");

        Assert.That(client.Paint(), Is.EqualTo(UiPaintOutcome.Submitted));
        Assert.That(fixture.DrawCount, Is.EqualTo(1), "The next paint should submit exactly once.");

        fixture.Window.Dispose();
        Assert.That(client.Paint(), Is.EqualTo(UiPaintOutcome.Terminal),
            "The native client reports the window's real closed state instead of requesting more paints.");
    }

    [Test]
    public void Focus_change_during_drawing_capture_keeps_the_previous_frame_until_retry()
    {
        using var fixture = new ManagedWindowFixture(nativeWindow: new FakeNativeWindow(noStatusBar: true));
        RgbaColor firstFocusColour = new(210, 60, 50, 255);
        RgbaColor secondFocusColour = new(45, 160, 95, 255);
        fixture.Root.SetStyleSheets([new StyleSheet([
            new StyleRule(":focus-visible",
                new StyleDeclaration<double>(StyleProperties.OutlineOffset, StyleValue<double>.From(-2d))),
            new StyleRule("#focus-first:focus-visible",
                new StyleDeclaration<OutlineStyle?>(StyleProperties.Outline,
                    StyleValue<OutlineStyle?>.From(new OutlineStyle(2, firstFocusColour)))),
            new StyleRule("#focus-second:focus-visible",
                new StyleDeclaration<OutlineStyle?>(StyleProperties.Outline,
                    StyleValue<OutlineStyle?>.From(new OutlineStyle(2, secondFocusColour))))
        ])]);

        var first = new Button("First") { Id = "focus-first" };
        var transfer = new FrameRequestDrawing();
        var second = new Button("Second") { Id = "focus-second" };
        var laterAuthor = new FrameRequestDrawing();
        AddDrawingControls(fixture, first, transfer, second, laterAuthor);

        List<(bool FirstFocused, bool SecondFocused)> submittedFocus = [];
        fixture.ObserveSubmittedFrame = frame => submittedFocus.Add((
            HasOutline(frame, firstFocusColour), HasOutline(frame, secondFocusColour)));

        ControlCoordinator coordinator = fixture.Window.Coordinator!;
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab, isRepeat: false,
            shift: false, control: false, alt: false, super: false), Is.True);
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(first),
            "The first Tab focuses the first public button before its complete frame is presented.");
        Assert.That(fixture.Window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
        Assert.That(submittedFocus, Is.EqualTo(new[] { (true, false) }),
            "The first complete frame contains only the first button's visible focus outline.");

        int drawsBeforeTransfer = fixture.DrawCount;
        int laterAuthorCallsBeforeTransfer = laterAuthor.DrawCount;
        int invalidationsBeforeTransfer = fixture.Native.InvalidateCount;
        bool focusRequestAccepted = false;
        int focusRequestCount = 0;
        transfer.OnDraw = () =>
        {
            focusRequestCount++;
            focusRequestAccepted = fixture.Window.TryFocus(second);
        };

        UiPaintOutcome transferOutcome = fixture.Window.PaintWithOutcome();

        Assert.That(focusRequestAccepted, Is.True,
            "The drawing author must transfer keyboard focus to the second button during capture.");
        Assert.That(focusRequestCount, Is.EqualTo(1),
            "The focus transfer is attempted once after the first button has already been captured.");
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(second),
            "The public focus request updates the live keyboard target even while frame capture is rejected.");
        Assert.That(submittedFocus, Is.EqualTo(new[] { (true, false) }),
            "Only the first button should show focus until the next complete frame.");
        Assert.That(transferOutcome, Is.AnyOf(UiPaintOutcome.Skipped, UiPaintOutcome.Retry),
            "A focus-changing capture does not produce a submitted frame.");
        Assert.That(fixture.DrawCount, Is.EqualTo(drawsBeforeTransfer),
            "The renderer is not called for the rejected mixed-focus capture.");
        Assert.That(fixture.Native.InvalidateCount > invalidationsBeforeTransfer ||
            transferOutcome == UiPaintOutcome.Retry, Is.True,
            "A rejected focus frame leaves a native invalidation or explicit retry for the new focused appearance.");
        Assert.That(laterAuthor.DrawCount, Is.EqualTo(laterAuthorCallsBeforeTransfer),
            "A rejected capture does not run drawing authors after the focus change.");

        Assert.That(fixture.Window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
        Assert.That(submittedFocus, Is.EqualTo(new[] { (true, false), (false, true) }),
            "The retry submits only the second button's focused appearance.");
        Assert.That(laterAuthor.DrawCount, Is.EqualTo(laterAuthorCallsBeforeTransfer + 1));
        Assert.That(fixture.Native.LastContinuousRendering, Is.False,
            "A focus-only retry does not leave a continuous redraw demand behind.");

        int firstActivations = 0;
        int secondActivations = 0;
        first.Click += (_, _) => firstActivations++;
        second.Click += (_, _) => secondActivations++;
        fixture.Window.HandleInput(current =>
        {
            current.SpacePressed(isRepeat: false);
            current.SpaceReleased();
        });

        Assert.That(firstActivations, Is.Zero);
        Assert.That(secondActivations, Is.EqualTo(1), "Space after the retry activates only the newly focused button.");
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(second));

        static bool HasOutline(ControlFrame frame, RgbaColor colour) => frame.DrawOrder.Any(entry => entry.Drawing switch
        {
            RoundedOutlineDrawing outline => outline.Colour == colour,
            RectangleDrawing edge => edge.Colour == colour,
            _ => false
        });
    }

    [Test]
    public void Application_drawing_error_after_focus_change_propagates_and_stops_frame_demand()
    {
        using var fixture = new ManagedWindowFixture(nativeWindow: new FakeNativeWindow(noStatusBar: true));
        var first = new Button("First");
        var drawing = new FrameRequestDrawing { RequestsFrames = true };
        var second = new Button("Second");
        AddDrawingControls(fixture, first, drawing, second);

        ControlCoordinator coordinator = fixture.Window.Coordinator!;
        coordinator.SetKeyboardFocus(true);
        Assert.That(fixture.Window.TryFocus(first), Is.True);
        Assert.That(fixture.Window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
        Assert.That(fixture.Native.LastContinuousRendering, Is.True,
            "The first submitted frame requests continued presentation.");
        int drawsBeforeFailure = fixture.DrawCount;
        var applicationError = new InvalidOperationException("Application drawing failed after focus changed.");
        bool focusRequestAccepted = false;
        drawing.OnDraw = () =>
        {
            focusRequestAccepted = fixture.Window.TryFocus(second);
            throw applicationError;
        };

        InvalidOperationException thrown = Assert.Throws<InvalidOperationException>(
            () => fixture.Window.PaintWithOutcome())!;

        Assert.That(focusRequestAccepted, Is.True);
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(second));
        Assert.That(thrown, Is.SameAs(applicationError),
            "A user's drawing exception remains the same application error after a successful focus request.");
        Assert.That(fixture.Native.LastContinuousRendering, Is.False,
            "The failed author cannot leave the previous frame's continuous demand active.");
        Assert.That(fixture.DrawCount, Is.EqualTo(drawsBeforeFailure),
            "The exception stops capture before another renderer draw.");
    }

    [TestCase(true)]
    [TestCase(false)]
    public void WholeSurfaceVulkanPaintTracksStationaryPointerHoverAcrossScroll(bool drawSucceeds)
    {
        var native = new FakeNativeWindow(targetHasConnection: true, noStatusBar: true);
        using var fixture = new ManagedWindowFixture(nativeWindow: native, replacesWholeSurface: true);
        var client = new UiWindowNativeClient(fixture.Window);
        (UiElement viewport, Button first, Button second) = AddScrollableButtonRows(fixture);

        Assert.That(client.Paint(new UiNativePaintTarget(1)), Is.EqualTo(UiPaintOutcome.Submitted));
        ControlCoordinator coordinator = fixture.Window.Coordinator!;
        Assert.That(coordinator.TryGetDisplayBounds(first, out LogicalBounds firstBounds), Is.True);
        double pointerX = firstBounds.X + firstBounds.Width / 2;
        double pointerY = firstBounds.Y + firstBounds.Height / 2;
        fixture.Window.HandleInput(current => current.PointerMoved(pointerX, pointerY));
        Assert.That(first.IsHovered, Is.True);
        Assert.That(second.IsHovered, Is.False);

        viewport.ScrollTo(0, 20);
        Assert.That(first.IsHovered, Is.True, "Scrolling leaves the last pointer position unchanged until paint prepares layout.");
        int invalidationsAfterScroll = native.InvalidateCount;
        fixture.NextDrawResult = drawSucceeds;

        UiPaintOutcome expectedOutcome = drawSucceeds ? UiPaintOutcome.Submitted : UiPaintOutcome.Retry;
        Assert.That(client.Paint(new UiNativePaintTarget(1)), Is.EqualTo(expectedOutcome));

        Assert.That(first.IsHovered, Is.False);
        Assert.That(second.IsHovered, Is.True,
            "Coordinator layout preparation must recompute the hovered control under the stationary pointer.");
        Assert.That(native.InvalidateCount, Is.EqualTo(invalidationsAfterScroll + (drawSucceeds ? 0 : 1)),
            "A submitted whole-surface frame consumes the hover invalidation; a failed draw requests another paint.");
        Assert.That(fixture.DrawCount, Is.EqualTo(2));
    }

    [Test]
    public void WholeSurfaceVulkanScrollStartsFirstStationaryHoverFadeFromIdleColour()
    {
        var native = new FakeNativeWindow(targetHasConnection: true, noStatusBar: true);
        using var fixture = new ManagedWindowFixture(nativeWindow: native, replacesWholeSurface: true);
        fixture.Root.SetStyleSheets([ScrollHoverTransitionSheet()]);
        (UiElement viewport, Button first, Button second) = AddScrollableButtonRows(fixture);
        first.AddClass("scroll-hover");

        Assert.That(fixture.Window.PaintWithOutcome(new UiNativePaintTarget(1)), Is.EqualTo(UiPaintOutcome.Submitted));
        ControlCoordinator coordinator = fixture.Window.Coordinator!;
        Assert.That(coordinator.TryGetDisplayBounds(first, out LogicalBounds firstBoundsBeforeScroll), Is.True);

        viewport.ScrollTo(0, 20);
        Assert.That(fixture.Window.PaintWithOutcome(new UiNativePaintTarget(1)), Is.EqualTo(UiPaintOutcome.Submitted));
        Assert.That(coordinator.TryGetDisplayBounds(second, out LogicalBounds scrolledSecondBounds), Is.True);
        Assert.That(viewport.ScrollOffsetY, Is.EqualTo(20));
        Assert.That(scrolledSecondBounds, Is.EqualTo(firstBoundsBeforeScroll));
        Assert.That(first.IsHovered || second.IsHovered, Is.False);
        Assert.That(coordinator.HasActiveTransitions, Is.False,
            "A settled scroll without a pointer or style change must not start CSS transitions.");

        double pointerX = scrolledSecondBounds.X + scrolledSecondBounds.Width / 2;
        double pointerY = scrolledSecondBounds.Y + scrolledSecondBounds.Height / 2;
        fixture.Window.HandleInput(current => current.PointerMoved(pointerX, pointerY));
        Assert.That(second.IsHovered, Is.True);
        Assert.That(coordinator.HasActiveTransitions, Is.False,
            "The second row has no transition, so hover changes there without starting an animation.");

        viewport.ScrollTo(0, 0);
        Assert.That(first.IsHovered, Is.False, "The stationary pointer is retargeted only when paint prepares layout.");
        Assert.That(fixture.Window.PaintWithOutcome(new UiNativePaintTarget(1)), Is.EqualTo(UiPaintOutcome.Submitted));
        Assert.That(first.IsHovered, Is.True);
        Assert.That(second.IsHovered, Is.False);
        long start = ReadBackgroundAnimationStart(first);
        Assert.That(CaptureTransitionBackground(coordinator, first, start), Is.EqualTo(ScrollHoverIdle));
        Assert.That(CaptureTransitionBackground(coordinator, first, start + Stopwatch.Frequency * 5L),
            Is.EqualTo(ScrollHoverMidpoint));

        Assert.That(CaptureTransitionBackground(coordinator, first, start + Stopwatch.Frequency * 11L),
            Is.EqualTo(ScrollHoverTarget));
        Assert.That(first.HasActiveBackgroundColorTransition, Is.False);
        Assert.That(coordinator.HasActiveTransitions, Is.False);
    }

    private static (UiElement Viewport, Button First, Button Second) AddScrollableButtonRows(
        ManagedWindowFixture fixture)
    {
        var viewport = new UiElement();
        viewport.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        viewport.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        viewport.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(20));
        viewport.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        var content = new UiElement();
        content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        content.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        var first = Button("first row");
        var second = Button("second row");
        content.AddChild(first);
        content.AddChild(second);
        viewport.AddChild(content);
        fixture.Root.AddChild(viewport);
        return (viewport, first, second);

        static Button Button(string caption)
        {
            var button = new Button(caption);
            button.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            button.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
            button.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(20));
            return button;
        }
    }

    [Test]
    public void WindowTitlePublishesOnlyAfterNativeSuccessAndSameValueIsANoOp()
    {
        using var fixture = new ManagedWindowFixture();
        string oldTitle = fixture.Window.Title;
        Assert.That(fixture.Native.Title, Is.EqualTo(oldTitle));
        int invalidations = fixture.Native.InvalidateCount;
        int accessibilityChanges = fixture.Native.AccessibilityChangeCount;
        int writes = fixture.Native.TitleWriteCount;
        var sentinel = new InvalidOperationException("injected SetTitle failure");
        fixture.Native.NextTitleFailure = sentinel;

        InvalidOperationException actual = Assert.Throws<InvalidOperationException>(() => fixture.Window.Title = "rejected")!;

        Assert.That(actual, Is.SameAs(sentinel));
        Assert.That(fixture.Window.Title, Is.EqualTo(oldTitle));
        Assert.That(fixture.Native.Title, Is.EqualTo(oldTitle));
        Assert.That(fixture.Native.TitleWriteCount, Is.EqualTo(writes + 1));
        Assert.That(fixture.Native.InvalidateCount, Is.EqualTo(invalidations));
        Assert.That(fixture.Native.AccessibilityChangeCount, Is.EqualTo(accessibilityChanges));

        fixture.Window.Title = "accepted";
        Assert.That(fixture.Window.Title, Is.EqualTo("accepted"));
        Assert.That(fixture.Native.Title, Is.EqualTo("accepted"));
        Assert.That(fixture.Native.TitleWriteCount, Is.EqualTo(writes + 2));
        Assert.That(fixture.Native.InvalidateCount, Is.EqualTo(invalidations + 1));
        Assert.That(fixture.Native.AccessibilityChangeCount, Is.EqualTo(accessibilityChanges + 1));

        fixture.Window.Title = "accepted";
        Assert.That(fixture.Native.TitleWriteCount, Is.EqualTo(writes + 2));
        Assert.That(fixture.Native.InvalidateCount, Is.EqualTo(invalidations + 1));
        Assert.That(fixture.Native.AccessibilityChangeCount, Is.EqualTo(accessibilityChanges + 1));
    }

    [Test]
    public void ReentrantNewerNativeTitleRemainsTheCommittedManagedTitle()
    {
        using var fixture = new ManagedWindowFixture();
        int invalidations = fixture.Native.InvalidateCount;
        int accessibilityChanges = fixture.Native.AccessibilityChangeCount;
        int writes = fixture.Native.TitleWriteCount;
        fixture.Native.AfterTitleWrite = title =>
        {
            if (title != "outer") return;
            fixture.Native.AfterTitleWrite = null;
            fixture.Window.Title = "newer";
        };

        fixture.Window.Title = "outer";

        Assert.That(fixture.Native.TitleWriteCount, Is.EqualTo(writes + 2));
        Assert.That(fixture.Native.Title, Is.EqualTo("newer"));
        Assert.That(fixture.Window.Title, Is.EqualTo("newer"));
        Assert.That(fixture.Native.InvalidateCount, Is.EqualTo(invalidations + 1));
        Assert.That(fixture.Native.AccessibilityChangeCount, Is.EqualTo(accessibilityChanges + 1));
    }

    [Test]
    public void Fixed_context_uses_the_validated_theme_snapshot_after_the_input_list_changes()
    {
        StyleSheet light = SuppliedThemes.GubbLight;
        StyleSheet dark = SuppliedThemes.GubbDark;
        var backing = new List<StyleSheet> { light };
        var supplied = new CountingStyleSheetList(backing);
        var options = new UiContextOptions(UiExitMode.Explicit)
        {
            Theme = new UiThemeOptions { Mode = UiThemeMode.Fixed, FixedStyleSheets = supplied }
        };

        StyleSheet[] snapshot = UiContext.ValidateOptions(options)!;
        Assert.That(snapshot, Has.Length.EqualTo(1));
        Assert.That(snapshot[0], Is.SameAs(light));
        Assert.That(supplied.EnumerationCount, Is.EqualTo(1));

        backing[0] = dark;
        var native = new FakeNativeContext(UiSystemAppearance.Unavailable);
        using var context = UiContext.CreateWithNative(() => native,
            new UiRendering(new FakeRenderFactory()), options, snapshot);
        using var root = new UiRoot();
        using var window = context.OpenWindow(UiContent.Automatic(root), new UiWindowOptions("fixed snapshot", 320, 240));

        Assert.That(root.ThemeStyleSheets, Has.Count.EqualTo(1));
        Assert.That(root.ThemeStyleSheets[0], Is.SameAs(light),
            "The opened root must receive the copied validated list, not the caller's later mutation.");
        Assert.That(supplied.EnumerationCount, Is.EqualTo(1));
    }

    [Test]
    public void Public_hosts_reject_null_fixed_theme_entries_before_platform_admission()
    {
        var options = new UiContextOptions(UiExitMode.Explicit)
        {
            Theme = new UiThemeOptions
            {
                Mode = UiThemeMode.Fixed,
                FixedStyleSheets = new StyleSheet[] { null! }
            }
        };
        var rendering = new UiRendering(new FakeRenderFactory());

        Assert.Throws<ArgumentException>(() => Win32Hosting.CreateContext(rendering, options));
        Assert.Throws<ArgumentException>(() => WaylandHosting.CreateContext(rendering, options));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Native_setup_failure_disposes_the_acquired_context_once(bool disposeAlsoFails)
    {
        var appearanceFailure = new InvalidOperationException("system appearance read sentinel");
        var disposeFailure = new InvalidOperationException("native disposal sentinel");
        var native = new FakeNativeContext(UiSystemAppearance.Unavailable)
        {
            AppearanceReadFailure = appearanceFailure,
            DisposeFailure = disposeAlsoFails ? disposeFailure : null
        };
        int factoryCalls = 0;

        Exception? observed = Assert.Catch(() => UiContext.CreateWithNative(() =>
        {
            factoryCalls++;
            return native;
        }, new UiRendering(new FakeRenderFactory()), new UiContextOptions(UiExitMode.Explicit), null));

        Assert.That(factoryCalls, Is.EqualTo(1));
        Assert.That(native.DisposeCount, Is.EqualTo(1));
        Assert.That(native.OpenCount, Is.Zero);
        Assert.That(native.HasPendingCleanup, Is.False);
        Assert.That(native.RetainCount, Is.Zero);
        if (!disposeAlsoFails)
        {
            Assert.That(observed, Is.SameAs(appearanceFailure));
            return;
        }

        Assert.That(observed, Is.TypeOf<AggregateException>());
        var aggregate = (AggregateException)observed!;
        Assert.That(aggregate.InnerExceptions, Has.Count.EqualTo(2));
        Assert.That(aggregate.InnerExceptions[0], Is.SameAs(appearanceFailure));
        Assert.That(aggregate.InnerExceptions[1], Is.SameAs(disposeFailure));
    }

    [Test]
    public void FileBrowserIconSessionIsRetiredWhenClosedSubscriberThrowsAndIgnoresLateCallbacks()
    {
        string directory = Directory.CreateTempSubdirectory("gubb-file-browser-icons-").FullName;
        var closedFailure = new InvalidOperationException("closed subscriber failure");
        ManagedWindowFixture? fixture = null;
        bool callbackFailureObserved = false;
        try
        {
            File.WriteAllText(Path.Combine(directory, "sample.txt"), "file");

            var native = new FakeIconNativeWindow();
            fixture = new ManagedWindowFixture(nativeWindow: native, supportsRasterImages: true);
            var browser = UiFileBrowser.CreateOwnedBrowser();
            browser.Navigate(directory);
            fixture.MainTarget.AddChild(browser);

            int rowsChanged = 0;
            browser.RowsChanged += () => rowsChanged++;
            fixture.Window.Closed += (_, _) => throw closedFailure;

            fixture.Window.MountFileBrowser(browser);
            Assert.That(SpinWait.SpinUntil(() => native.Posts.HasPending, TimeSpan.FromSeconds(5)), Is.True,
                "The initial directory listing should post through the existing window queue.");
            native.DrainPostedCallbacks(fixture.Window);

            var fileRow = browser.CurrentRows.Single(row => !row.Entry.IsDirectory);
            Assert.That(fileRow.Entry.Name, Is.EqualTo("sample.txt"));
            ListBox list = UiNode.EnumerateAllElements(browser).OfType<ListBox>().Single();
            Assert.That(list.TryGetAccessibilityRow(fileRow.Row, out Button fileButton), Is.True);
            Assert.That(native.SessionCreateCount, Is.EqualTo(1));
            Assert.That(native.Session.FileCallbacks, Has.Count.EqualTo(1));
            Assert.That(((ListBox.DecoratedRowButton)fileButton).RowImage, Is.Null);
            int rowsBeforeClose = rowsChanged;

            fixture.Window.RequestClose();
            AssertSameException(fixture.Context.ThrowIfCallbackFailed, closedFailure);
            callbackFailureObserved = true;

            Assert.That(fixture.Window.State, Is.EqualTo(UiWindowState.Closed));
            Assert.That(fixture.Root.OwnerThreadId, Is.Null);
            Assert.That(browser.OwnerThreadId, Is.Null);
            Assert.That(native.Session.DisposeCount, Is.EqualTo(1));

            native.Session.CompleteFile(0, new DecodedRasterImage(1, 1, [1, 2, 3, 255]));

            Assert.That(native.Posts.HasPending, Is.False);
            Assert.That(native.SessionCreateCount, Is.EqualTo(1));
            Assert.That(native.Session.DisposeCount, Is.EqualTo(1));
            Assert.That(rowsChanged, Is.EqualTo(rowsBeforeClose));
            Assert.That(((ListBox.DecoratedRowButton)fileButton).RowImage, Is.Null,
                "A callback retained by the retired native session must not update its former row.");
        }
        finally
        {
            try
            {
                if (fixture is not null)
                {
                    try { fixture.Window.Dispose(); }
                    finally
                    {
                        try { fixture.Context.Dispose(); }
                        catch (Exception error) when (callbackFailureObserved && ReferenceEquals(error, closedFailure)) { }
                        finally { fixture.Root.Dispose(); }
                    }
                }
            }
            finally
            {
                if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Test]
    public void FileBrowserIgnoresLateIconForReplacedRowAndDecoratesTheCurrentRow()
    {
        string directory = Directory.CreateTempSubdirectory("gubb-file-browser-late-row-icon-").FullName;
        string firstDirectory = Path.Combine(directory, "first");
        string secondDirectory = Path.Combine(directory, "second");
        Directory.CreateDirectory(firstDirectory);
        Directory.CreateDirectory(secondDirectory);
        File.WriteAllText(Path.Combine(firstDirectory, "old.txt"), "old");
        File.WriteAllText(Path.Combine(secondDirectory, "current.md"), "current");

        var native = new FakeIconNativeWindow();
        try
        {
            using (var fixture = new ManagedWindowFixture(nativeWindow: native, supportsRasterImages: true))
            {
                var browser = UiFileBrowser.CreateOwnedBrowser();
                browser.Navigate(firstDirectory);
                fixture.MainTarget.AddChild(browser);
                fixture.Window.MountFileBrowser(browser);

                Assert.That(SpinWait.SpinUntil(() => native.Posts.HasPending, TimeSpan.FromSeconds(5)), Is.True,
                    "The first directory listing should post through the window queue.");
                native.DrainPostedCallbacks(fixture.Window);

                ListItem oldRow = browser.CurrentRows.Single(row => row.Entry.Name == "old.txt").Row;
                Assert.That(native.Session.RequestedExtensions, Is.EqualTo(new string?[] { ".txt" }));

                browser.Navigate(secondDirectory);
                Assert.That(SpinWait.SpinUntil(() => native.Posts.HasPending, TimeSpan.FromSeconds(5)), Is.True,
                    "The second directory listing should post through the window queue.");
                native.DrainPostedCallbacks(fixture.Window);

                ListItem currentRow = browser.CurrentRows.Single(row => row.Entry.Name == "current.md").Row;
                Assert.That(currentRow, Is.Not.SameAs(oldRow));
                Assert.That(native.Session.RequestedExtensions, Is.EqualTo(new string?[] { ".txt", ".md" }));
                ListBox list = UiNode.EnumerateAllElements(browser).OfType<ListBox>().Single();
                Assert.That(list.TryGetAccessibilityRow(currentRow, out Button currentButton), Is.True);

                var staleIcon = new DecodedRasterImage(1, 1, [10, 20, 30, 255]);
                Assert.That(browser.SetRowIconIfCurrent(oldRow, staleIcon, folder: false), Is.False);
                native.Session.CompleteFile(0, staleIcon);
                Assert.That(native.Posts.HasPending, Is.True);
                native.DrainPostedCallbacks(fixture.Window);
                Assert.That(list.TryGetAccessibilityRow(currentRow, out currentButton), Is.True);
                Assert.That(((ListBox.DecoratedRowButton)currentButton).RowImage, Is.Null,
                    "The late result for the removed row must not decorate a different current row.");

                var currentIcon = new DecodedRasterImage(1, 1, [40, 50, 60, 255]);
                native.Session.CompleteFile(1, currentIcon);
                Assert.That(native.Posts.HasPending, Is.True);
                native.DrainPostedCallbacks(fixture.Window);
                Assert.That(list.TryGetAccessibilityRow(currentRow, out currentButton), Is.True);
                Assert.That(((ListBox.DecoratedRowButton)currentButton).RowImage, Is.SameAs(currentIcon),
                    "A fresh result still decorates the current row.");
            }

            Assert.That(native.Session.DisposeCount, Is.EqualTo(1),
                "Disposing the hosted window retires the native icon session.");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public void FileBrowserRetriesARefusedWakeAndDeliversTheOriginalDirectorySnapshotOnce()
    {
        string directory = Directory.CreateTempSubdirectory("gubb-file-browser-refused-wake-").FullName;
        string oldPath = Path.Combine(directory, "old.txt");
        string newPath = Path.Combine(directory, "new.txt");
        File.WriteAllText(oldPath, "original listing");

        int wakeCount = 0;
        Exception? wakeError = null;
        var native = new FakeNativeWindow
        {
            Posts = new WindowPostQueue(() =>
            {
                int attempt = Interlocked.Increment(ref wakeCount);
                if (attempt != 1)
                {
                    return true;
                }

                try
                {
                    File.Move(oldPath, newPath);
                }
                catch (Exception error)
                {
                    Interlocked.CompareExchange(ref wakeError, error, null);
                }

                return false;
            })
        };

        try
        {
            using var fixture = new ManagedWindowFixture(nativeWindow: native);
            var browser = UiFileBrowser.CreateOwnedBrowser();
            var statusChanges = new List<string>();
            browser.StatusChanged += statusChanges.Add;
            fixture.MainTarget.AddChild(browser);
            fixture.Window.MountFileBrowser(browser);
            browser.Navigate(directory);

            Assert.That(SpinWait.SpinUntil(() => Volatile.Read(ref wakeCount) >= 2 && native.Posts.HasPending,
                TimeSpan.FromSeconds(5)), Is.True,
                "After the first wake is refused, the same completed folder read must be offered again.");

            Assert.That(Volatile.Read(ref wakeError), Is.Null, "The wake callback must rename the file successfully.");
            native.DrainPostedCallbacks(fixture.Window);

            Assert.That(Volatile.Read(ref wakeCount), Is.EqualTo(2), "The refused wake is retried once after the next ordinary delay.");
            Assert.That(browser.CurrentDirectory, Is.EqualTo(directory));
            Assert.That(browser.CurrentRows.Select(row => row.Entry.Name), Is.EqualTo(new[] { "old.txt" }),
                "The accepted callback delivers the snapshot made before the file was renamed.");
            Assert.That(File.Exists(newPath), Is.True);
            Assert.That(File.Exists(oldPath), Is.False);
            Assert.That(statusChanges.Count(status => status == "1 entries."), Is.EqualTo(1),
                "One accepted callback completes the visible listing once.");
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public void File_browser_icon_limit_counts_only_extensions_the_provider_accepts()
    {
        string directory = Directory.CreateTempSubdirectory("gubb-file-browser-icon-limit-").FullName;
        try
        {
            for (int index = 0; index < 64; index++)
            {
                string unsupportedExtension = "." + new string('x', 65) + index.ToString("D2");
                File.WriteAllText(Path.Combine(directory, $"a{index:D2}{unsupportedExtension}"), "file");
            }
            File.WriteAllText(Path.Combine(directory, "z-valid.txt"), "file");

            var native = new FakeIconNativeWindow();
            using var fixture = new ManagedWindowFixture(nativeWindow: native, supportsRasterImages: true);
            var browser = UiFileBrowser.CreateOwnedBrowser();
            browser.Navigate(directory);
            fixture.MainTarget.AddChild(browser);
            fixture.Window.MountFileBrowser(browser);

            Assert.That(SpinWait.SpinUntil(() => native.Posts.HasPending, TimeSpan.FromSeconds(5)), Is.True,
                "The existing directory worker must publish its listing through the owner queue.");
            native.DrainPostedCallbacks(fixture.Window);

            Assert.That(native.Session.RequestedExtensions, Is.EqualTo(new[] { ".txt" }),
                "Unsupported extensions must not use the 64 supported-icon request slots ahead of a valid file.");
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public void DesignerFileIconAttachmentReusesPendingExtensionAndIgnoresOldDocumentAndLateResults()
    {
        var native = new FakeIconNativeWindow();
        using var fixture = new ManagedWindowFixture(nativeWindow: native, supportsRasterImages: true);
        var icons = new DesignerFileIconAttachment(fixture.Window);
        int oldCalls = 0, currentCalls = 0, lateCalls = 0;
        IconImage? currentImage = null;

        Assert.That(icons.GetFile(".html"), Is.Null);
        icons.RequestFile(".html", _ => oldCalls++);
        Assert.That(native.SessionCreateCount, Is.EqualTo(1));
        Assert.That(native.Session.FileCallbacks, Has.Count.EqualTo(1));

        icons.ClearPendingCallbacks(documentChanged: true);
        icons.RequestFile(".html", image => { currentCalls++; currentImage = image; });
        Assert.That(native.SessionCreateCount, Is.EqualTo(1), "A document switch reuses the existing native icon session.");
        Assert.That(native.Session.FileCallbacks, Has.Count.EqualTo(1), "The pending extension has one native request.");
        native.Session.CompleteFile(0, new DecodedRasterImage(1, 1, [1, 2, 3, 255]));
        native.DrainPostedCallbacks(fixture.Window);
        Assert.That(oldCalls, Is.Zero, "A callback from the previous document is discarded.");
        Assert.That(currentCalls, Is.EqualTo(1));
        Assert.That(currentImage, Is.Not.Null);
        Assert.That(icons.GetFile(".html"), Is.SameAs(currentImage));

        icons.RequestFile(".css", _ => lateCalls++);
        Assert.That(native.Session.FileCallbacks, Has.Count.EqualTo(2));
        fixture.Window.RequestClose();
        Assert.That(native.Session.DisposeCount, Is.EqualTo(1));
        native.Session.CompleteFile(1, new DecodedRasterImage(1, 1, [4, 5, 6, 255]));
        Assert.That(native.Posts.HasPending, Is.False);
        Assert.That(lateCalls, Is.Zero);
    }

    [Test]
    [Platform("Win")]
    [Apartment(ApartmentState.STA)]
    [Explicit("Opens real Win32 windows; run only in a selected native acceptance session.")]
    [Category("NativeInput")]
    [NonParallelizable]
    public void ReentrantNativeButtonPressKeepsNewPointerCaptureUntilItsRelease()
    {
        using var fixture = new Win32NativeMessageFixture("reentrant native pointer capture");
        var first = CreateNativeMessageButton("First");
        var second = CreateNativeMessageButton("Second");
        fixture.Root.AddChild(first);
        fixture.Root.AddChild(second);
        fixture.Paint();

        int firstClicks = 0, secondClicks = 0;
        first.Click += (_, _) =>
        {
            firstClicks++;
            SendMouse(fixture, WmLeftButtonDown, MkLeftButton, fixture.ContentPoint(second));
        };
        second.Click += (_, _) => secondClicks++;
        Assert.That(GetFocus(), Is.EqualTo(fixture.Handle), "The opened native window must own real thread focus before this message route.");
        Assert.That(GetCapture(), Is.EqualTo(IntPtr.Zero), "The test must begin without another HWND's mouse capture.");

        nint firstPoint = fixture.ContentPoint(first);
        SendMouse(fixture, WmLeftButtonDown, MkLeftButton, firstPoint);
        Assert.That(GetFocus(), Is.EqualTo(fixture.Handle));
        Assert.That(GetCapture(), Is.EqualTo(fixture.Handle));
        Assert.That(first.IsPressed, Is.True);

        SendMouse(fixture, WmLeftButtonUp, 0, firstPoint);
        fixture.Window.ThrowIfCallbackFailed();
        Assert.That(firstClicks, Is.EqualTo(1));
        Assert.That(secondClicks, Is.Zero);
        Assert.That(second.IsPressed, Is.True, "The nested native down must leave the successor button pressed after the outer up returns.");
        Assert.That(GetCapture(), Is.EqualTo(fixture.Handle), "The nested press owns capture after the outer release completes.");

        SendMouse(fixture, WmMouseMove, MkLeftButton, PackClientPoint(-12, -9));
        SendMouse(fixture, WmMouseMove, MkLeftButton, fixture.ContentPoint(second));
        Assert.That(GetCapture(), Is.EqualTo(fixture.Handle));
        SendMouse(fixture, WmLeftButtonUp, 0, fixture.ContentPoint(second));
        Assert.That(secondClicks, Is.EqualTo(1));
        Assert.That(second.IsPressed, Is.False);
        Assert.That(GetCapture(), Is.EqualTo(IntPtr.Zero));

        int firstClicksBeforeCaptureLoss = firstClicks;
        SendMouse(fixture, WmLeftButtonDown, MkLeftButton, firstPoint);
        Assert.That(GetCapture(), Is.EqualTo(fixture.Handle));
        Assert.That(ReleaseCapture(), Is.True, "ReleaseCapture must retire this test window's real capture.");
        Assert.That(GetCapture(), Is.EqualTo(IntPtr.Zero));
        SendMouse(fixture, WmLeftButtonUp, 0, firstPoint);
        Assert.That(firstClicks, Is.EqualTo(firstClicksBeforeCaptureLoss), "Capture loss must retire the press without invoking the button.");
        Assert.That(GetCapture(), Is.EqualTo(IntPtr.Zero));
    }

    [Test]
    [Platform("Win")]
    [Apartment(ApartmentState.STA)]
    [Explicit("Opens a real Win32 window; run only in a selected native acceptance session.")]
    [Category("NativeInput")]
    [NonParallelizable]
    public void Native_preview_click_releases_capture_before_handler_and_keeps_successor_capture()
    {
        using var previewRoot = new UiRoot();
        using var fixture = new Win32NativeMessageFixture("native preview capture retirement", useVulkanRendering: true);
        var previewAction = CreateNativeMessageButton("Preview action");
        previewRoot.AddChild(previewAction);
        UiPreview preview = VulkanHosting.CreateRendering().CreatePreview(previewRoot, new LogicalBounds(0, 0, 140, 36));
        preview.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        preview.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(140));
        preview.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(36));
        Button successor = CreateNativeMessageButton("Successor action");
        fixture.Root.AddChild(preview);
        fixture.Root.AddChild(successor);
        fixture.Paint();

        int clicked = 0;
        int successorClicks = 0;
        nint captureAtPreviewHandler = fixture.Handle;
        nint captureAfterSuccessorPress = IntPtr.Zero;
        preview.ElementClicked += (_, args) =>
        {
            clicked++;
            Assert.That(args.Element, Is.SameAs(previewAction));
            captureAtPreviewHandler = GetCapture();
            SendMouse(fixture, WmLeftButtonDown, MkLeftButton, fixture.ContentPoint(successor));
            captureAfterSuccessorPress = GetCapture();
        };
        successor.Click += (_, _) => successorClicks++;

        SendMouse(fixture, WmLeftButtonDown, MkLeftButton, fixture.ContentPoint(preview));
        Assert.That(GetCapture(), Is.EqualTo(fixture.Handle));
        SendMouse(fixture, WmLeftButtonUp, 0, fixture.ContentPoint(preview));
        fixture.Window.ThrowIfCallbackFailed();

        Assert.Multiple(() =>
        {
            Assert.That(clicked, Is.EqualTo(1));
            Assert.That(captureAtPreviewHandler, Is.EqualTo(IntPtr.Zero),
                "The native hosted capture must be released before the preview callback runs.");
            Assert.That(captureAfterSuccessorPress, Is.EqualTo(fixture.Handle));
            Assert.That(GetCapture(), Is.EqualTo(fixture.Handle),
                "The outer hosted release must not retire capture acquired by the callback's successor press.");
        });

        SendMouse(fixture, WmLeftButtonUp, 0, fixture.ContentPoint(successor));
        fixture.Window.ThrowIfCallbackFailed();
        Assert.Multiple(() =>
        {
            Assert.That(successorClicks, Is.EqualTo(1));
            Assert.That(GetCapture(), Is.EqualTo(IntPtr.Zero));
        });
    }

    [Test]
    [Platform("Win")]
    [Apartment(ApartmentState.STA)]
    [Explicit("Opens a real Win32 window; run only in a selected native acceptance session.")]
    [Category("NativeInput")]
    [NonParallelizable]
    public void NativeButtonClickCanFocusAnotherButtonBeforeTheReleaseReturns()
    {
        using var fixture = new Win32NativeMessageFixture("button click changes focus");
        var first = CreateNativeMessageButton("First");
        var second = CreateNativeMessageButton("Second");
        fixture.Root.AddChild(first);
        fixture.Root.AddChild(second);
        int firstClicks = 0, secondClicks = 0;
        first.Click += (_, _) =>
        {
            firstClicks++;
            Assert.That(fixture.Window.TryFocus(second), Is.True);
        };
        second.Click += (_, _) => secondClicks++;
        fixture.Paint();

        Assert.That(GetFocus(), Is.EqualTo(fixture.Handle));
        Assert.That(GetCapture(), Is.EqualTo(IntPtr.Zero));
        SendMouse(fixture, WmLeftButtonDown, MkLeftButton, fixture.ContentPoint(first));
        Assert.That(GetCapture(), Is.EqualTo(fixture.Handle));
        SendMouse(fixture, WmLeftButtonUp, 0, fixture.ContentPoint(first));
        fixture.Window.ThrowIfCallbackFailed();

        Assert.That(firstClicks, Is.EqualTo(1));
        Assert.That(secondClicks, Is.Zero);
        Assert.That(GetCapture(), Is.EqualTo(IntPtr.Zero));
        SendKey(fixture.Handle, WmKeyDown, VkReturn, KeyDownLParam);
        SendKey(fixture.Handle, WmKeyUp, VkReturn, KeyUpLParam);
        Assert.That(secondClicks, Is.EqualTo(1));
        Assert.That(firstClicks, Is.EqualTo(1));
    }

    [Test]
    [Platform("Win")]
    [Apartment(ApartmentState.STA)]
    [Explicit("Opens a real Win32 window; run only in a selected native acceptance session.")]
    [Category("NativeInput")]
    [NonParallelizable]
    public void NativeClickableCardReleasesCaptureBeforePromptAndNextEditAction()
    {
        using var fixture = new Win32NativeMessageFixture("native clickable card capture");
        var card = new NativeClickableCard();
        ConfigureAbsoluteElement(card, 16, 40, 140, 60);
        var edit = new Button("Edit");
        ConfigureAbsoluteElement(edit, 80, 8, 52, 32);
        card.AddChild(edit);
        fixture.Root.AddChild(card);
        var textBox = new TextBox();
        ConfigureAbsoluteElement(textBox, 180, 40, 120, 32);
        fixture.Root.AddChild(textBox);
        fixture.Paint();

        Assert.That(GetCapture(), Is.EqualTo(IntPtr.Zero));
        int cardClicks = 0;
        int editClicks = 0;
        int textBoxClicks = 0;
        nint captureAtCardHandler = -1;
        nint captureAtEditHandler = -1;
        nint captureAtTextBoxHandler = -1;
        UiPromptStartResult promptResult = UiPromptStartResult.Unavailable;
        var promptResults = new List<string>();
        card.Click += (_, _) =>
        {
            cardClicks++;
            captureAtCardHandler = GetCapture();
            if (cardClicks == 1)
                promptResult = fixture.Window.TryShowPrompt(PromptOptions(), promptResults.Add);
        };
        edit.Click += (_, _) =>
        {
            editClicks++;
            captureAtEditHandler = GetCapture();
        };
        textBox.Click += (_, _) =>
        {
            textBoxClicks++;
            captureAtTextBoxHandler = GetCapture();
        };

        nint textBoxPoint = fixture.ContentPoint(textBox);
        SendMouse(fixture, WmLeftButtonDown, MkLeftButton, textBoxPoint);
        Assert.That(GetCapture(), Is.EqualTo(fixture.Handle));
        SendMouse(fixture, WmLeftButtonUp, 0, textBoxPoint);
        fixture.Window.ThrowIfCallbackFailed();
        Assert.That((textBoxClicks, captureAtTextBoxHandler), Is.EqualTo((1, IntPtr.Zero)),
            "The TextBox Click handler runs after native capture is released.");

        Assert.That(fixture.Window.Coordinator!.TryGetDisplayBounds(card, out LogicalBounds cardBounds), Is.True);
        nint cardPoint = fixture.ContentPoint(cardBounds.X + cardBounds.Width / 2,
            cardBounds.Y + cardBounds.Height / 2);
        SendMouse(fixture, WmLeftButtonDown, MkLeftButton, cardPoint);
        Assert.That(GetCapture(), Is.EqualTo(fixture.Handle));
        SendMouse(fixture, WmLeftButtonUp, 0, cardPoint);
        fixture.Window.ThrowIfCallbackFailed();

        Assert.That((cardClicks, captureAtCardHandler, promptResult),
            Is.EqualTo((1, IntPtr.Zero, UiPromptStartResult.Started)),
            "The card's normal Click handler sees native capture retired before it opens a prompt.");
        Assert.That(fixture.Window.IsPromptInputBlocked, Is.True);
        SendKey(fixture.Handle, WmKeyDown, VkEscape, KeyDownLParam);
        SendKey(fixture.Handle, WmKeyUp, VkEscape, KeyUpLParam);
        fixture.Window.ThrowIfCallbackFailed();
        Assert.That(promptResults, Is.EqualTo(new[] { "cancel" }));
        Assert.That(fixture.Window.IsPromptInputBlocked, Is.False);

        nint editPoint = fixture.ContentPoint(edit);
        SendMouse(fixture, WmLeftButtonDown, MkLeftButton, editPoint);
        Assert.That(GetCapture(), Is.EqualTo(fixture.Handle));
        SendMouse(fixture, WmLeftButtonUp, 0, editPoint);
        fixture.Window.ThrowIfCallbackFailed();
        Assert.That((editClicks, captureAtEditHandler, cardClicks), Is.EqualTo((1, IntPtr.Zero, 1)),
            "The independent Edit action also runs after capture release and after prompt dismissal.");

        SendMouse(fixture, WmLeftButtonDown, MkLeftButton, cardPoint);
        SendMouse(fixture, WmLeftButtonUp, 0, cardPoint);
        fixture.Window.ThrowIfCallbackFailed();
        Assert.That(cardClicks, Is.EqualTo(2), "A fresh card click works after the modal prompt retires.");
        Assert.That(GetCapture(), Is.EqualTo(IntPtr.Zero));
    }

    [Test]
    [Platform("Win")]
    [Apartment(ApartmentState.STA)]
    [Explicit("Opens real Win32 windows; run only in a selected native acceptance session.")]
    [Category("NativeInput")]
    [NonParallelizable]
    public void ContextMenuPressReleasedOverStatusBandRetiresCaptureWithoutInvokingActions()
    {
        using var fixture = new Win32NativeMessageFixture("menu status-band pointer capture");
        var target = CreateNativeMessageButton("Menu target");
        var underlying = CreateNativeMessageButton("Underlying action");
        fixture.Root.AddChild(target);
        fixture.Root.AddChild(underlying);
        int providerCalls = 0, menuActions = 0, underlyingActions = 0;
        underlying.Click += (_, _) => underlyingActions++;
        Assert.That(fixture.Window.SetStatusBar(new StatusBar([new StatusBarPanel("Ready")]),
            UiStatusBarEdge.Bottom, thickness: 32), Is.Null);
        fixture.Paint();

        using IDisposable registration = fixture.Window.RegisterContextMenu(target, () =>
        {
            providerCalls++;
            return [new UiMenuAction("Run menu action", true, () => menuActions++)];
        });
        Assert.That(GetFocus(), Is.EqualTo(fixture.Handle), "The native menu route requires actual focus on its host HWND.");
        Assert.That(GetCapture(), Is.EqualTo(IntPtr.Zero), "The menu route must begin with no active native capture.");

        nint targetPoint = fixture.ContentPoint(target);
        SendMouse(fixture, WmRightButtonDown, MkRightButton, targetPoint);
        SendMouse(fixture, WmRightButtonUp, 0, targetPoint);
        fixture.Paint();
        Assert.That(providerCalls, Is.EqualTo(1));
        Assert.That(GetCapture(), Is.EqualTo(IntPtr.Zero), "The opening right-up is consumed and an idle menu releases native pointer capture.");

        ContextMenuSession session = ReadActiveContentMenu(fixture.Window);
        Assert.That(session.TryGetTestingSnapshot(out PopupMenuTestingSnapshot? snapshot), Is.True);
        PopupMenuTestingRow row = snapshot!.Rows.Single(item => item.Label == "Run menu action");
        Assert.That(row.Enabled, Is.True);
        nint menuItemPoint = fixture.ContentPoint(row.Bounds.X + row.Bounds.Width / 2, row.Bounds.Y + row.Bounds.Height / 2);
        SendMouse(fixture, WmLeftButtonDown, MkLeftButton, menuItemPoint);
        Assert.That(GetCapture(), Is.EqualTo(fixture.Handle), "The actual menu-row press must retain the host HWND capture.");
        Assert.That(menuActions, Is.Zero);
        Assert.That(underlyingActions, Is.Zero);

        UiGeometrySnapshot geometry = fixture.Window.CachedTestingGeometry
            ?? throw new InvalidOperationException("The native window has not published current geometry.");
        LogicalBounds statusBand = geometry.StatusBarBounds;
        Assert.That(statusBand.Height, Is.GreaterThan(0));
        nint statusPoint = fixture.ContentPoint(statusBand.X + statusBand.Width / 2,
            statusBand.Y + statusBand.Height / 2);
        SendMouse(fixture, WmMouseMove, MkLeftButton, statusPoint);
        Assert.That(GetCapture(), Is.EqualTo(fixture.Handle));
        SendMouse(fixture, WmLeftButtonUp, 0, statusPoint);
        Assert.That(menuActions, Is.Zero, "Releasing the menu-row gesture over the status band must not invoke its action.");
        Assert.That(underlyingActions, Is.Zero, "The modal menu gesture must not fall through to content beneath the status band.");
        Assert.That(GetCapture(), Is.EqualTo(IntPtr.Zero), "The completed gesture must retire this window's native capture.");

        if (fixture.Window.IsMenuInputBlocked)
        {
            Assert.That(GetFocus(), Is.EqualTo(fixture.Handle));
            SendKey(fixture.Handle, WmKeyDown, VkEscape, KeyDownLParam);
            SendKey(fixture.Handle, WmKeyUp, VkEscape, KeyUpLParam);
        }
        Assert.That(fixture.Window.IsMenuInputBlocked, Is.False);
        nint underlyingPoint = fixture.ContentPoint(underlying);
        SendMouse(fixture, WmLeftButtonDown, MkLeftButton, underlyingPoint);
        Assert.That(GetCapture(), Is.EqualTo(fixture.Handle));
        SendMouse(fixture, WmLeftButtonUp, 0, underlyingPoint);
        Assert.That(underlyingActions, Is.EqualTo(1), "A fresh ordinary content click must work after the menu closes.");
        Assert.That(menuActions, Is.Zero);
        Assert.That(GetCapture(), Is.EqualTo(IntPtr.Zero));
    }

    [Test]
    [Platform("Win")]
    [Apartment(ApartmentState.STA)]
    [Explicit("Opens a real Win32 window; run only in a selected native acceptance session.")]
    [Category("NativeInput")]
    [NonParallelizable]
    public void Win32DropdownRowReleaseOverStatusBandRetiresCaptureWithoutSelection()
    {
        using var fixture = new Win32NativeMessageFixture("dropdown status-band pointer capture");
        var choices = new DropDownList(
            [new DropDownOption("Route A", "A"), new DropDownOption("Route B", "B")], selectedIndex: 0);
        SetNativeAccessibilitySize(choices, 220, 32);
        fixture.Root.AddChild(choices);
        var statusBar = new StatusBar([new StatusBarPanel("Ready")]);
        Assert.That(fixture.Window.SetStatusBar(statusBar, UiStatusBarEdge.Bottom, thickness: 32), Is.Null);
        fixture.Paint();
        int selectionChanges = 0;
        choices.SelectionChanged += (_, _) => selectionChanges++;

        Assert.That(fixture.Window.TryFocus(choices), Is.True);
        SendKey(fixture.Handle, WmKeyDown, VkSpace, KeyDownLParam);
        SendKey(fixture.Handle, WmKeyUp, VkSpace, KeyUpLParam);
        fixture.Paint();
        DropDownListSession session = fixture.Window.TestingDropDownSession!;
        Assert.That(session.IsOpen, Is.True);
        Assert.That(fixture.Window.TryGetAccessibilityDropDownChoice(choices, 1, out string caption,
            out _, out LogicalBounds visible, out _, out _, out _), Is.True);
        Assert.That(caption, Is.EqualTo("Route B"));
        Assert.That(visible.Width, Is.GreaterThan(0));
        Assert.That(visible.Height, Is.GreaterThan(0));
        nint rowPoint = fixture.ContentPoint(visible.X + visible.Width / 2, visible.Y + visible.Height / 2);
        SendMouse(fixture, WmLeftButtonDown, MkLeftButton, rowPoint);
        Assert.That(GetCapture(), Is.EqualTo(fixture.Handle), "The real row press must acquire this window's native capture.");
        Assert.That(choices.SelectedIndex, Is.Zero);

        UiGeometrySnapshot geometry = fixture.Window.CachedTestingGeometry
            ?? throw new InvalidOperationException("The native window has not published current geometry.");
        LogicalBounds band = geometry.StatusBarBounds;
        Assert.That(band.Height, Is.GreaterThan(0));
        nint bandPoint = fixture.ContentPoint(band.X + band.Width / 2, band.Y + band.Height / 2);
        SendMouse(fixture, WmMouseMove, MkLeftButton, bandPoint);
        SendMouse(fixture, WmLeftButtonUp, 0, bandPoint);
        fixture.Window.ThrowIfCallbackFailed();

        Assert.That(choices.SelectedIndex, Is.Zero);
        Assert.That(selectionChanges, Is.Zero, "Releasing outside the popup must not commit its pressed row.");
        Assert.That(session.IsOpen, Is.True, "Releasing outside the popup clears the row press but leaves the list open.");
        Assert.That(GetCapture(), Is.EqualTo(IntPtr.Zero), "The status-band release must retire popup capture once.");

        fixture.Paint();
        DropDownListSession current = fixture.Window.TestingDropDownSession!;
        Assert.That(current, Is.SameAs(session));
        Assert.That(fixture.Window.TryGetAccessibilityDropDownChoice(choices, 1, out caption,
            out _, out visible, out _, out _, out _), Is.True);
        Assert.That(caption, Is.EqualTo("Route B"));
        nint reopenedPoint = fixture.ContentPoint(visible.X + visible.Width / 2, visible.Y + visible.Height / 2);
        SendMouse(fixture, WmLeftButtonDown, MkLeftButton, reopenedPoint);
        SendMouse(fixture, WmLeftButtonUp, 0, reopenedPoint);
        fixture.Window.ThrowIfCallbackFailed();
        Assert.That(choices.SelectedIndex, Is.EqualTo(1));
        Assert.That(selectionChanges, Is.EqualTo(1), "A fresh row click after the band release must commit normally.");
        Assert.That(GetCapture(), Is.EqualTo(IntPtr.Zero));
    }

    [Test]
    [Platform("Win")]
    [Apartment(ApartmentState.STA)]
    [Explicit("Opens a real Win32 window; run only in a selected native acceptance session.")]
    [Category("NativeRendering")]
    [NonParallelizable]
    public void Win32VulkanDropdownOverlayLeavesStatusBandPixelsUnchanged()
    {
        using var fixture = new Win32NativeMessageFixture(
            "Vulkan dropdown over status band", useVulkanRendering: true,
            frameMode: UiFrameMode.Native);
        var choices = new DropDownList(
            [new DropDownOption("Route A", "A"), new DropDownOption("Route B", "B")], selectedIndex: 0);
        SetNativeAccessibilitySize(choices, 220, 32);
        fixture.Root.AddChild(choices);
        Assert.That(fixture.Window.SetStatusBar(new StatusBar([new StatusBarPanel("Ready")]),
            UiStatusBarEdge.Bottom, thickness: 32), Is.Null);
        fixture.Paint();
        ActivateNativeFixtureWindow(fixture, "Vulkan dropdown over status band");

        UiGeometrySnapshot initialGeometry = fixture.Window.CachedTestingGeometry
            ?? throw new InvalidOperationException("The native window has not published current geometry.");
        NativeMethods.Rect frame = ReadVisibleDwmFrame(fixture.Handle);
        GubbTestScreenshot Capture()
        {
            Assert.That(ReadVisibleDwmFrame(fixture.Handle), Is.EqualTo(frame),
                "The window frame must not change between popup screenshots.");
            GubbTestScreenshot screenshot = Win32TestDesktop.CaptureScreenshot(fixture.Handle,
                (uint)Environment.ProcessId, checked((int)initialGeometry.PixelWidth),
                checked((int)initialGeometry.PixelHeight), initialGeometry.Public.Scale);
            Assert.That(ReadVisibleDwmFrame(fixture.Handle), Is.EqualTo(frame),
                "The window frame must not change while capturing a popup screenshot.");
            return screenshot;
        }
        GubbTestScreenshot beforeOpen = Capture();

        Assert.That(fixture.Window.TryFocus(choices), Is.True);
        SendKey(fixture.Handle, WmKeyDown, VkSpace, KeyDownLParam);
        SendKey(fixture.Handle, WmKeyUp, VkSpace, KeyUpLParam);
        fixture.Paint();

        Assert.That(fixture.Window.TryGetAccessibilityDropDownChoice(choices, 1, out string caption,
            out _, out LogicalBounds secondRow, out _, out _, out _), Is.True);
        Assert.That(caption, Is.EqualTo("Route B"));
        UiGeometrySnapshot openGeometry = fixture.Window.CachedTestingGeometry
            ?? throw new InvalidOperationException("The open dropdown has no completed window geometry.");
        LogicalBounds statusBand = openGeometry.StatusBarBounds;
        Assert.That(statusBand.Height, Is.GreaterThan(0));
        Assert.That(secondRow.Bottom, Is.LessThanOrEqualTo(statusBand.Y),
            "The visible second row must be above the bottom status band.");
        Assert.That(secondRow.Width, Is.GreaterThan(0));
        Assert.That(secondRow.Height, Is.GreaterThan(0));
        Assert.That(secondRow.X, Is.GreaterThanOrEqualTo(0));
        Assert.That(secondRow.Right, Is.LessThanOrEqualTo(openGeometry.Public.ContentBounds.Width));
        Assert.That(secondRow.Bottom, Is.LessThanOrEqualTo(openGeometry.Public.ContentBounds.Height));

        Assert.That(openGeometry.PixelWidth, Is.EqualTo(initialGeometry.PixelWidth));
        Assert.That(openGeometry.PixelHeight, Is.EqualTo(initialGeometry.PixelHeight));
        Assert.That(openGeometry.Public.Scale, Is.EqualTo(initialGeometry.Public.Scale));
        (double originX, double originY) = fixture.Window.ContentSurfaceOrigin(openGeometry);
        double scale = openGeometry.Public.Scale;
        var clientOrigin = new NativeMethods.Point();
        if (!ClientToScreen(fixture.Handle, ref clientOrigin))
            throw new Win32Exception(Marshal.GetLastPInvokeError(),
                "ClientToScreen failed while mapping Vulkan popup pixels.");

        bool RegionChanged(GubbTestScreenshot screenshot, LogicalBounds bounds)
        {
            int left = clientOrigin.X + checked((int)Math.Round((bounds.X + originX) * scale,
                MidpointRounding.AwayFromZero)) - frame.Left;
            int top = clientOrigin.Y + checked((int)Math.Round((bounds.Y + originY) * scale,
                MidpointRounding.AwayFromZero)) - frame.Top;
            int right = clientOrigin.X + checked((int)Math.Round((bounds.Right + originX) * scale,
                MidpointRounding.AwayFromZero)) - frame.Left;
            int bottom = clientOrigin.Y + checked((int)Math.Round((bounds.Bottom + originY) * scale,
                MidpointRounding.AwayFromZero)) - frame.Top;
            Assert.That(right, Is.GreaterThan(left), "The mapped screenshot region must have positive width.");
            Assert.That(bottom, Is.GreaterThan(top), "The mapped screenshot region must have positive height.");
            Assert.That(left, Is.GreaterThanOrEqualTo(0));
            Assert.That(top, Is.GreaterThanOrEqualTo(0));
            Assert.That(right, Is.LessThanOrEqualTo(screenshot.Width));
            Assert.That(bottom, Is.LessThanOrEqualTo(screenshot.Height));

            int rowLength = checked((right - left) * 4);
            for (int y = top; y < bottom; y++)
            {
                int offset = checked((y * screenshot.Width + left) * 4);
                if (!beforeOpen.Pixels.AsSpan(offset, rowLength).SequenceEqual(
                    screenshot.Pixels.AsSpan(offset, rowLength)))
                    return true;
            }
            return false;
        }

        void RequireCaptureDimensions(GubbTestScreenshot screenshot)
        {
            Assert.That(screenshot.Width, Is.EqualTo(beforeOpen.Width));
            Assert.That(screenshot.Height, Is.EqualTo(beforeOpen.Height));
        }

        Assert.That(beforeOpen.Width, Is.EqualTo(frame.Right - frame.Left));
        Assert.That(beforeOpen.Height, Is.EqualTo(frame.Bottom - frame.Top));

        Stopwatch presentationWait = Stopwatch.StartNew();
        GubbTestScreenshot withPopupOpen = Capture();
        RequireCaptureDimensions(withPopupOpen);
        bool dropdownPixelsChanged = RegionChanged(withPopupOpen, secondRow);
        while (!dropdownPixelsChanged && presentationWait.Elapsed < TimeSpan.FromSeconds(1))
        {
            fixture.DrainNativeEventsAndPostedCallbacks();
            withPopupOpen = Capture();
            RequireCaptureDimensions(withPopupOpen);
            dropdownPixelsChanged = RegionChanged(withPopupOpen, secondRow);
        }

        Assert.That(dropdownPixelsChanged, Is.True,
            "Opening the dropdown must change real HWND pixels in the visible second row.");
        Assert.That(RegionChanged(withPopupOpen, statusBand), Is.False,
            "The popup overlay must leave the real status-band pixels unchanged.");
    }

    [Test]
    [Platform("Win")]
    [Apartment(ApartmentState.STA)]
    [Explicit("Opens a real Win32 window; run only in a selected native acceptance session.")]
    [Category("NativeInput")]
    [NonParallelizable]
    public void Win32DatePickerDayReleaseOverStatusBandRetiresCaptureWithoutSelection()
    {
        using var fixture = new Win32NativeMessageFixture("calendar status-band pointer capture");
        var picker = new DatePicker(new DateOnly(2026, 12, 10));
        SetNativeAccessibilitySize(picker, 220, 32, block: false);
        fixture.Root.AddChild(picker);
        Assert.That(fixture.Window.SetStatusBar(new StatusBar([new StatusBarPanel("Ready")]),
            UiStatusBarEdge.Bottom, thickness: 32), Is.Null);
        fixture.Paint();
        int selectionChanges = 0;
        picker.SelectionChanged += (_, _) => selectionChanges++;
        DateOnly originalDate = picker.SelectedDate!.Value;

        Assert.That(fixture.Window.TryFocus(picker.Children.OfType<Button>().Single()), Is.True);
        SendKey(fixture.Handle, WmKeyDown, VkSpace, KeyDownLParam);
        SendKey(fixture.Handle, WmKeyUp, VkSpace, KeyUpLParam);
        fixture.Paint();
        DatePickerSession session = fixture.Window.TestingDatePickerSession!;
        Calendar calendar = session.TestingCalendar
            ?? throw new InvalidOperationException("The normal popup frame did not publish its calendar.");
        DateOnly targetDate = originalDate.AddDays(1);
        Assert.That(session.ValidateTestingDateLocator(picker.TestingIdentity, picker.AttachmentVersion,
            session.TestingPopupGeneration, calendar.MappingRevision, calendar.DisplayMonth, targetDate,
            null, null, out _, out LogicalBounds visible, out _), Is.True);
        nint dayPoint = fixture.ContentPoint(visible.X + visible.Width / 2, visible.Y + visible.Height / 2);
        SendMouse(fixture, WmLeftButtonDown, MkLeftButton, dayPoint);
        Assert.That(GetCapture(), Is.EqualTo(fixture.Handle), "The real calendar-day press must acquire native capture.");
        Assert.That(picker.SelectedDate, Is.EqualTo(originalDate));

        UiGeometrySnapshot geometry = fixture.Window.CachedTestingGeometry
            ?? throw new InvalidOperationException("The native window has not published current geometry.");
        LogicalBounds band = geometry.StatusBarBounds;
        Assert.That(band.Height, Is.GreaterThan(0));
        nint bandPoint = fixture.ContentPoint(band.X + band.Width / 2, band.Y + band.Height / 2);
        SendMouse(fixture, WmMouseMove, MkLeftButton, bandPoint);
        SendMouse(fixture, WmLeftButtonUp, 0, bandPoint);
        fixture.Window.ThrowIfCallbackFailed();

        Assert.That(picker.SelectedDate, Is.EqualTo(originalDate));
        Assert.That(selectionChanges, Is.Zero, "Releasing outside the calendar must not select the pressed day.");
        Assert.That(session.IsOpen, Is.True, "Releasing outside the calendar clears the day press but leaves the calendar open.");
        Assert.That(GetCapture(), Is.EqualTo(IntPtr.Zero), "The status-band release must retire calendar capture once.");

        fixture.Paint();
        DatePickerSession current = fixture.Window.TestingDatePickerSession!;
        Assert.That(current, Is.SameAs(session));
        Calendar reopenedCalendar = current.TestingCalendar
            ?? throw new InvalidOperationException("The reopened calendar did not publish its current layout.");
        DateOnly reopenedDate = originalDate.AddDays(2);
        Assert.That(current.ValidateTestingDateLocator(picker.TestingIdentity, picker.AttachmentVersion,
            current.TestingPopupGeneration, reopenedCalendar.MappingRevision, reopenedCalendar.DisplayMonth,
            reopenedDate, null, null, out _, out LogicalBounds reopenedVisible, out _), Is.True);
        nint reopenedDayPoint = fixture.ContentPoint(reopenedVisible.X + reopenedVisible.Width / 2,
            reopenedVisible.Y + reopenedVisible.Height / 2);
        SendMouse(fixture, WmLeftButtonDown, MkLeftButton, reopenedDayPoint);
        SendMouse(fixture, WmLeftButtonUp, 0, reopenedDayPoint);
        fixture.Window.ThrowIfCallbackFailed();
        Assert.That(picker.SelectedDate, Is.EqualTo(reopenedDate));
        Assert.That(selectionChanges, Is.EqualTo(1), "A fresh calendar click after the band release must commit normally.");
        Assert.That(GetCapture(), Is.EqualTo(IntPtr.Zero));
    }

    [Test]
    [Platform("Win")]
    [Apartment(ApartmentState.STA)]
    [Explicit("Opens a real Win32 window; run only in a selected native acceptance session.")]
    [Category("NativeInput")]
    [NonParallelizable]
    public void Win32DismissedDropdownRetainsReleaseOutsideClientAndCanReopen()
    {
        using var fixture = new Win32NativeMessageFixture("dropdown outside-window release");
        var choices = new DropDownList(
            [new DropDownOption("Route A", "A"), new DropDownOption("Route B", "B")], selectedIndex: 0);
        SetNativeAccessibilitySize(choices, 220, 32);
        fixture.Root.AddChild(choices);
        fixture.Paint();
        int selectionChanges = 0;
        choices.SelectionChanged += (_, _) => selectionChanges++;

        Assert.That(fixture.Window.TryFocus(choices), Is.True);
        SendKey(fixture.Handle, WmKeyDown, VkSpace, KeyDownLParam);
        SendKey(fixture.Handle, WmKeyUp, VkSpace, KeyUpLParam);
        fixture.Paint();
        DropDownListSession original = fixture.Window.TestingDropDownSession!;
        Assert.That(original.IsOpen, Is.True);

        nint blankPoint = fixture.ContentPoint(390, 300);
        SendMouse(fixture, WmLeftButtonDown, MkLeftButton, blankPoint);
        Assert.That(original.IsOpen, Is.False, "A press on blank form content must dismiss the dropdown.");
        Assert.That(GetCapture(), Is.EqualTo(fixture.Handle),
            "The dismissed session must retain capture for the matching release outside the client.");
        Assert.That(choices.SelectedIndex, Is.Zero);
        Assert.That(selectionChanges, Is.Zero, "The dismissal press must not select or click through to a row.");

        SendMouse(fixture, WmMouseMove, MkLeftButton, PackClientPoint(-12, -9));
        SendMouse(fixture, WmLeftButtonUp, 0, PackClientPoint(-12, -9));
        fixture.Window.ThrowIfCallbackFailed();
        Assert.That(GetCapture(), Is.EqualTo(IntPtr.Zero), "The matching outside release must retire native capture.");
        Assert.That(choices.SelectedIndex, Is.Zero);
        Assert.That(selectionChanges, Is.Zero);

        Assert.That(fixture.Window.TryFocus(choices), Is.True);
        SendKey(fixture.Handle, WmKeyDown, VkSpace, KeyDownLParam);
        SendKey(fixture.Handle, WmKeyUp, VkSpace, KeyUpLParam);
        fixture.Paint();
        DropDownListSession reopened = fixture.Window.TestingDropDownSession!;
        Assert.That(reopened, Is.Not.SameAs(original));
        Assert.That(reopened.IsOpen, Is.True, "A fresh opening must work after the outside release is consumed.");
        Assert.That(fixture.Window.TryGetAccessibilityDropDownChoice(choices, 1, out string caption,
            out _, out LogicalBounds visible, out _, out _, out _), Is.True);
        Assert.That(caption, Is.EqualTo("Route B"));
        nint rowPoint = fixture.ContentPoint(visible.X + visible.Width / 2, visible.Y + visible.Height / 2);
        SendMouse(fixture, WmLeftButtonDown, MkLeftButton, rowPoint);
        SendMouse(fixture, WmLeftButtonUp, 0, rowPoint);
        fixture.Window.ThrowIfCallbackFailed();
        Assert.That(choices.SelectedIndex, Is.EqualTo(1));
        Assert.That(selectionChanges, Is.EqualTo(1), "A fresh row click after the outside release must commit normally.");
        Assert.That(GetCapture(), Is.EqualTo(IntPtr.Zero));
    }

    [Test]
    [Platform("Win")]
    [Apartment(ApartmentState.STA)]
    [Explicit("Opens real Win32 windows; run only in a selected native acceptance session.")]
    [Category("NativeInput")]
    [NonParallelizable]
    public void PromptEscapeReleaseDebtIgnoresUnrelatedKeyUpAndClearsOnMatchingKeyUp()
    {
        using var fixture = new Win32NativeMessageFixture("prompt escape release debt", syntheticMeasurement: true);
        Assert.That(GetFocus(), Is.EqualTo(fixture.Handle), "The native prompt-key route requires actual focus on its host HWND.");
        Assert.That(GetCapture(), Is.EqualTo(IntPtr.Zero));
        var completed = new List<string>();
        UiPromptOptions options = PromptOptions();
        Assert.That(fixture.Window.TryShowPrompt(options, completed.Add), Is.EqualTo(UiPromptStartResult.Started));
        fixture.Paint();
        Assert.That(fixture.Window.IsPromptInputBlocked, Is.True);

        SendKey(fixture.Handle, WmKeyDown, VkEscape, KeyDownLParam);
        Assert.That(completed, Is.EqualTo(new[] { "cancel" }));
        Assert.That(fixture.Window.IsPromptInputBlocked, Is.False);
        Assert.That(fixture.Window.RoutePromptKey(MenuKeyInput.Escape, repeat: false, UiKeyModifiers.None), Is.True,
            "The cancelled prompt must retain its Escape release debt after retiring its overlay.");

        SendKey(fixture.Handle, WmKeyUp, VkA, KeyUpLParam);
        Assert.That(fixture.Window.RoutePromptKey(MenuKeyInput.Escape, repeat: true, UiKeyModifiers.None), Is.True,
            "An unrelated key-up must not clear the outstanding Escape debt.");
        SendKey(fixture.Handle, WmKeyDown, VkEscape, RepeatKeyDownLParam);
        Assert.That(completed, Has.Count.EqualTo(1), "A repeated Escape-down after dismissal must not complete the prompt twice.");

        SendKey(fixture.Handle, WmKeyUp, VkEscape, KeyUpLParam);
        Assert.That(fixture.Window.RoutePromptKey(MenuKeyInput.Escape, repeat: false, UiKeyModifiers.None), Is.False,
            "The matching Escape-up must clear the retired prompt's release debt.");

        Assert.That(GetFocus(), Is.EqualTo(fixture.Handle));
        Assert.That(fixture.Window.TryShowPrompt(options, completed.Add), Is.EqualTo(UiPromptStartResult.Started));
        fixture.Paint();
        SendKey(fixture.Handle, WmKeyDown, VkEscape, KeyDownLParam);
        Assert.That(completed, Is.EqualTo(new[] { "cancel", "cancel" }), "A fresh prompt must accept a normal Escape after the matching key-up.");
        SendKey(fixture.Handle, WmKeyUp, VkEscape, KeyUpLParam);
        Assert.That(fixture.Window.IsPromptInputBlocked, Is.False);
    }

    [Test]
    [Platform("Win")]
    [Apartment(ApartmentState.STA)]
    [Explicit("Opens real Win32 windows; run only in a selected native acceptance session.")]
    [Category("NativeRendering")]
    [NonParallelizable]
    public void Win32GdiTextBoxCaretDamageMatchesFullRepaintAcrossExposeAndResize()
    {
        using var fixture = new Win32NativeMessageFixture("native GDI caret repaint", useGdiRendering: true);
        var editor = new TextBox { Text = "caret damage" };
        editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(220));
        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(36));
        fixture.Root.AddChild(editor);
        fixture.Paint();

        GdiRenderSession renderer = ReadGdiRenderSession(fixture.Window);
        Assert.That(NativeMethods.GetClientRect(fixture.Handle, out NativeMethods.Rect initialClient), Is.True);
        int initialWidth = initialClient.Right - initialClient.Left;
        int initialHeight = initialClient.Bottom - initialClient.Top;
        Assert.That(initialWidth, Is.GreaterThan(0));
        Assert.That(initialHeight, Is.GreaterThan(0));
        Assert.That(fixture.Window.Coordinator!.TryGetDisplayBounds(editor, out LogicalBounds initialBounds), Is.True);
        Assert.That(initialBounds.Width, Is.EqualTo(220).Within(0.01));
        Assert.That(initialBounds.Height, Is.EqualTo(36).Within(0.01));
        AssertFullPaint(renderer, initialWidth, initialHeight);

        _ = NativeMethods.SetFocus(fixture.Handle);
        nint editorPoint = fixture.ContentPoint(editor);
        SendMouse(fixture, WmMouseMove, 0, editorPoint);
        SendMouse(fixture, WmLeftButtonDown, MkLeftButton, editorPoint);
        SendMouse(fixture, WmLeftButtonUp, 0, editorPoint);
        fixture.Paint();
        Assert.That(GetFocus(), Is.EqualTo(fixture.Handle));
        Assert.That(fixture.Window.Coordinator.CaptureKeyboardFocus().Control, Is.SameAs(editor));
        Assert.That(editor.IsFocusVisible, Is.False, "A mouse click must not show the keyboard focus cue.");
        int clickedCaret = editor.Caret;

        SendKey(fixture.Handle, WmKeyDown, NativeMethods.VkLeft, KeyDownLParam);
        SendKey(fixture.Handle, WmKeyUp, NativeMethods.VkLeft, KeyUpLParam);
        Assert.That(editor.IsFocusVisible, Is.True, "The first native keyboard input must show the focus cue.");
        Assert.That(editor.Caret, Is.LessThan(clickedCaret), "The native Left key must move the focused TextBox caret.");
        fixture.Paint();
        AssertFullPaint(renderer, initialWidth, initialHeight);

        int oldCaret = editor.Caret;
        Assert.That(editor.Geometry.TryLocate(oldCaret, out _, out double oldCaretX, out _, out _), Is.True,
            "The focused TextBox must publish the old caret's measured text geometry.");
        uint[] beforeMove = CaptureClientPixels(fixture.Handle, initialWidth, initialHeight);

        SendKey(fixture.Handle, WmKeyDown, NativeMethods.VkRight, KeyDownLParam);
        SendKey(fixture.Handle, WmKeyUp, NativeMethods.VkRight, KeyUpLParam);
        Assert.That(editor.Caret, Is.EqualTo(clickedCaret), "The native Right key must return the caret to its original position.");
        fixture.Paint();
        Assert.That(editor.Geometry.TryLocate(editor.Caret, out _, out double newCaretX, out _, out _), Is.True,
            "The moved caret must have current measured text geometry.");
        Assert.That(newCaretX, Is.Not.EqualTo(oldCaretX), "The Right key must move the caret along the measured line.");
        Assert.That(renderer.LastDamageReplayCount, Is.GreaterThan(0), "A caret-only frame must replay clipped GDI damage.");
        Assert.That(renderer.LastDamagePixelArea, Is.GreaterThan(0).And.LessThan((long)initialWidth * initialHeight / 16),
            "The admitted dirty rectangle must remain a small part of the client surface.");
        uint[] partialPixels = CaptureClientPixels(fixture.Handle, initialWidth, initialHeight);
        int changedPixels = 0, left = initialWidth, top = initialHeight, right = 0, bottom = 0;
        for (int y = 0; y < initialHeight; y++)
        for (int x = 0; x < initialWidth; x++)
            if (beforeMove[y * initialWidth + x] != partialPixels[y * initialWidth + x])
            {
                changedPixels++;
                left = Math.Min(left, x); top = Math.Min(top, y);
                right = Math.Max(right, x + 1); bottom = Math.Max(bottom, y + 1);
            }
        Assert.That(changedPixels, Is.GreaterThan(0), "The actual HWND client pixels must show the caret move.");
        Assert.That((long)(right - left) * (bottom - top), Is.LessThan((long)initialWidth * initialHeight / 16),
            "Changed client pixels must stay local to the old/new caret ink.");

        fixture.Paint();
        AssertFullPaint(renderer, initialWidth, initialHeight);
        uint[] fullReference = CaptureClientPixels(fixture.Handle, initialWidth, initialHeight);
        Assert.That(partialPixels, Is.EqualTo(fullReference),
            "The same caret state after full repaint must match the pixels presented by clipped replay.");

        fixture.Paint(); // InvalidateRect + UpdateWindow exercise an ordinary full-client exposure repaint.
        AssertFullPaint(renderer, initialWidth, initialHeight);
        Assert.That(CaptureClientPixels(fixture.Handle, initialWidth, initialHeight), Is.EqualTo(fullReference));

        const uint resizeFlags = 0x0002 | 0x0004 | 0x0010; // SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE
        Assert.That(NativeMethods.SetWindowPos(fixture.Handle, 0, 0, 0, initialWidth + 32, initialHeight + 24, resizeFlags), Is.True);
        fixture.Paint();
        Assert.That(NativeMethods.GetClientRect(fixture.Handle, out NativeMethods.Rect resizedClient), Is.True);
        int resizedWidth = resizedClient.Right - resizedClient.Left;
        int resizedHeight = resizedClient.Bottom - resizedClient.Top;
        Assert.That(resizedWidth, Is.GreaterThan(initialWidth));
        Assert.That(resizedHeight, Is.GreaterThan(initialHeight));
        AssertFullPaint(renderer, resizedWidth, resizedHeight);
        Assert.That(NativeMethods.SetWindowPos(fixture.Handle, 0, 0, 0, initialWidth, initialHeight, resizeFlags), Is.True);
        fixture.Paint();
        AssertFullPaint(renderer, initialWidth, initialHeight);
        Assert.That(fixture.Window.Coordinator.TryGetDisplayBounds(editor, out LogicalBounds restoredBounds), Is.True);
        Assert.That(restoredBounds, Is.EqualTo(initialBounds), "Restoring the client size must restore the same editor geometry.");
        Assert.That(CaptureClientPixels(fixture.Handle, initialWidth, initialHeight), Is.EqualTo(fullReference),
            "The restored window must repaint the same caret state without trails.");
        var custom = new EmptyCustomControl();
        custom.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        custom.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(80));
        custom.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        fixture.Root.AddChild(custom);
        fixture.Paint();

        using (ControlFrame frame = fixture.Window.Coordinator!.CaptureForPresentation())
        {
            Assert.That(frame.Controls, Is.Empty, "Presentation capture omits the logical controls list.");
            Assert.That(frame.DrawOrder.Any(entry => ReferenceEquals(entry.Origin, custom)), Is.True,
                "An empty custom drawing keeps its placeholder in the paint sequence.");
        }
        int caretBeforeMove = editor.Caret;
        SendKey(fixture.Handle, WmKeyDown, NativeMethods.VkLeft, KeyDownLParam);
        SendKey(fixture.Handle, WmKeyUp, NativeMethods.VkLeft, KeyUpLParam);
        fixture.Paint();
        Assert.That(editor.Caret, Is.Not.EqualTo(caretBeforeMove), "The focused stock TextBox remains eligible for caret updates.");
        Assert.That(ReadGdiRenderSession(fixture.Window).LastDamageReplayCount, Is.Zero,
            "A later empty custom origin makes GDI use a full repaint.");
    }

    [TestCase(false, "GDI")]
    [TestCase(true, "Vulkan")]
    [Platform("Win")]
    [Apartment(ApartmentState.STA)]
    [Explicit("Opens a real Win32 window and captures its rendered pixels; run only in a selected native acceptance session.")]
    [Category("NativeRendering")]
    [NonParallelizable]
    public void Win32TextBoxSelectionInkFollowsTheSelectedHalfOfAJoinedFi(bool useVulkan, string rendererName)
    {
        using var privateFont = useVulkan ? null : new PrivateGdiFont(
            Path.Combine(FindRepositoryRoot(), "src", "Gubb.Rendering.Text", "Assets", "NotoSans-Regular.ttf"));
        using var fixture = new Win32NativeMessageFixture(
            $"native {rendererName} joined TextBox selection ink",
            useGdiRendering: !useVulkan,
            useVulkanRendering: useVulkan,
            frameMode: UiFrameMode.Native);
        var editor = new TextBox { Text = "fi" };
        editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(56));
        editor.LocalStyle.Set(StyleProperties.FontFamily, "Noto Sans");
        editor.LocalStyle.Set(StyleProperties.FontSize, 32d);
        var normalInk = new RgbColor(20, 70, 220);
        var selectedInk = new RgbColor(230, 30, 20);
        var backgroundInk = new RgbColor(248, 248, 248);
        var selectionBackgroundInk = new RgbColor(190, 245, 200);
        editor.LocalStyle.Set(StyleProperties.Color, new RgbaColor(normalInk.R, normalInk.G, normalInk.B, byte.MaxValue));
        editor.LocalStyle.Set(StyleProperties.TextEditorSelectionColor, (RgbColor?)selectedInk);
        editor.LocalStyle.Set(StyleProperties.TextEditorSelectionBackgroundColor, selectionBackgroundInk);
        editor.LocalStyle.Set(StyleProperties.BackgroundColor,
            new RgbaColor(backgroundInk.R, backgroundInk.G, backgroundInk.B, byte.MaxValue));
        fixture.Root.AddChild(editor);
        fixture.PaintAndDrainAccessibility();
        ActivateNativeFixtureWindow(fixture, $"{rendererName} joined TextBox selection ink");
        editor.Select(1, 1);
        fixture.Paint();

        TextEditorLineGeometry line = editor.Geometry.Lines.Single();
        if (line.Glyphs.Count != 1 || line.Glyphs[0].SourceCluster != 0)
        {
            Assert.Ignore($"{rendererName} did not prepare the two source characters as one supported glyph cluster.");
        }
        Assert.That(line.Positions[1], Is.GreaterThan(0));
        Assert.That(line.Positions[2], Is.GreaterThan(line.Positions[1]));

        Assert.That(NativeMethods.GetClientRect(fixture.Handle, out NativeMethods.Rect client), Is.True);
        int width = client.Right - client.Left;
        int height = client.Bottom - client.Top;
        UiGeometrySnapshot windowGeometry = fixture.Window.CachedTestingGeometry
            ?? throw new InvalidOperationException("The native selection fixture has no current window geometry.");
        ControlCoordinator coordinator = fixture.Window.Coordinator!;
        Assert.That(coordinator.TryGetDisplayBounds(editor, out _), Is.True);
        LogicalBounds editorContent = coordinator.GetContentBounds(editor);
        (double originX, double originY) = fixture.Window.ContentSurfaceOrigin(windowGeometry);
        double textStart = editorContent.X + editor.TextInsetFor(editorContent.Width);
        int leftInkStart = ToClientPixel(originX + textStart + line.Positions[0] + 1.5);
        int selectionCut = ToClientPixel(originX + textStart + line.Positions[1]);
        int rightInkEnd = ToClientPixel(originX + textStart + line.Positions[2] - 1.5);
        int topInk = ToClientPixel(originY + editorContent.Y + 3);
        int bottomInk = ToClientPixel(originY + editorContent.Bottom - 3);
        int cutGap = Math.Max(1, checked((int)Math.Ceiling(windowGeometry.Public.Scale)));

        Assert.That(selectionCut - cutGap, Is.GreaterThan(leftInkStart), "The first glyph half must leave a sampleable interior away from its edge.");
        Assert.That(rightInkEnd, Is.GreaterThan(selectionCut + cutGap), "The second glyph half must leave a sampleable interior away from its edge.");
        Assert.That(bottomInk, Is.GreaterThan(topInk));

        Assert.That((editor.SelectionAnchor, editor.CaretIndex), Is.EqualTo((1, 2)));
        (GubbTestScreenshot? Screenshot, uint[]? ClientPixels, NativeMethods.Rect Frame) forwardSelected = WaitForSelectionBackground(
            selectionCut + cutGap, rightInkEnd, selectionBackgroundInk);
        Assert.That(CountPixels(forwardSelected, leftInkStart, selectionCut - cutGap, selectionBackgroundInk, 24), Is.Zero);

        Assert.That(fixture.Window.TryFocus(editor), Is.True);
        editor.Select(1, 0);
        bool reverseHandled = false;
        fixture.Window.HandleInput(coordinator => reverseHandled = coordinator.HandleFocusedKey(EditorKey.Left,
            repeat: false, shift: true, control: false, alt: false, super: false, shortcut: false));
        Assert.That(reverseHandled, Is.True);
        Assert.That((editor.SelectionAnchor, editor.CaretIndex), Is.EqualTo((1, 0)));
        fixture.PaintAndDrainAccessibility();
        (GubbTestScreenshot? Screenshot, uint[]? ClientPixels, NativeMethods.Rect Frame) reverseSelected = WaitForSelectionBackground(
            leftInkStart, selectionCut - cutGap, selectionBackgroundInk);
        Assert.That(CountPixels(reverseSelected, selectionCut + cutGap, rightInkEnd, selectionBackgroundInk, 24), Is.Zero);

        Assert.That(CountPixels(reverseSelected, leftInkStart, selectionCut - cutGap, selectedInk, 96), Is.GreaterThan(0),
            "Selecting f must colour ink inside the first half.");
        Assert.That(CountPixels(reverseSelected, leftInkStart, selectionCut - cutGap, normalInk, 96), Is.Zero);
        Assert.That(CountPixels(reverseSelected, selectionCut + cutGap, rightInkEnd, normalInk, 96), Is.GreaterThan(0),
            "Selecting f must leave ink inside the second half in its normal colour.");
        Assert.That(CountPixels(reverseSelected, selectionCut + cutGap, rightInkEnd, selectedInk, 96), Is.Zero);
        Assert.That(CountPixels(forwardSelected, leftInkStart, selectionCut - cutGap, normalInk, 96), Is.GreaterThan(0),
            "Selecting i must leave ink inside the first half in its normal colour.");
        Assert.That(CountPixels(forwardSelected, leftInkStart, selectionCut - cutGap, selectedInk, 96), Is.Zero);
        Assert.That(CountPixels(forwardSelected, selectionCut + cutGap, rightInkEnd, selectedInk, 96), Is.GreaterThan(0),
            "Selecting i must colour ink inside the second half.");
        Assert.That(CountPixels(forwardSelected, selectionCut + cutGap, rightInkEnd, normalInk, 96), Is.Zero);

        int ToClientPixel(double logicalCoordinate) =>
            checked((int)Math.Round(logicalCoordinate * windowGeometry.Public.Scale, MidpointRounding.AwayFromZero));

        (GubbTestScreenshot? Screenshot, uint[]? ClientPixels, NativeMethods.Rect Frame) CapturePixels()
        {
            if (!useVulkan)
                return (null, CaptureClientPixels(fixture.Handle, width, height), default);

            NativeMethods.Rect frame = ReadVisibleDwmFrame(fixture.Handle);
            GubbTestScreenshot screenshot = Win32TestDesktop.CaptureScreenshot(fixture.Handle,
                (uint)Environment.ProcessId, checked((int)windowGeometry.PixelWidth),
                checked((int)windowGeometry.PixelHeight), windowGeometry.Public.Scale);
            Assert.That(ReadVisibleDwmFrame(fixture.Handle), Is.EqualTo(frame),
                "The frame must stay fixed while the native TextBox pixels are captured.");
            return (screenshot, null, frame);
        }

        (GubbTestScreenshot? Screenshot, uint[]? ClientPixels, NativeMethods.Rect Frame) WaitForSelectionBackground(
            int left, int right, RgbColor expectedBackground)
        {
            fixture.PaintAndDrainAccessibility();
            var wait = Stopwatch.StartNew();
            (GubbTestScreenshot? Screenshot, uint[]? ClientPixels, NativeMethods.Rect Frame) capture = CapturePixels();
            while (CountPixels(capture, left, right, expectedBackground, 24) < 8 &&
                wait.Elapsed < TimeSpan.FromSeconds(1))
            {
                capture = CapturePixels();
            }

            Assert.That(CountPixels(capture, left, right, expectedBackground, 24), Is.GreaterThanOrEqualTo(8),
                "The captured frame must show the current selection background before checking ink.");
            return capture;
        }

        int CountPixels((GubbTestScreenshot? Screenshot, uint[]? ClientPixels, NativeMethods.Rect Frame) capture,
            int left, int right, RgbColor colour, int tolerance)
        {
            int matchingPixels = 0;
            for (int y = topInk; y < bottomInk; y++)
            for (int x = left; x < right; x++)
            {
                RgbColor actual = ReadCapturePixel(capture, x, y);
                if (ColourDistance(actual, colour) <= tolerance)
                {
                    matchingPixels++;
                }
            }

            return matchingPixels;
        }

        RgbColor ReadCapturePixel(
            (GubbTestScreenshot? Screenshot, uint[]? ClientPixels, NativeMethods.Rect Frame) capture, int x, int y)
        {
            if (capture.ClientPixels is { } pixels)
            {
                uint pixel = pixels[checked(y * width + x)];
                return new RgbColor((byte)(pixel >> 16), (byte)(pixel >> 8), (byte)pixel);
            }

            double contentX = x / windowGeometry.Public.Scale - originX;
            double contentY = y / windowGeometry.Public.Scale - originY;
            return ReadScreenshotPixel(fixture, windowGeometry,
                capture.Screenshot ?? throw new InvalidOperationException("The composed frame capture is missing."),
                capture.Frame, contentX, contentY);
        }
    }

    private static string FindRepositoryRoot()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Gubb.slnx")))
                return directory.FullName;
        throw new DirectoryNotFoundException("Could not locate Gubb.slnx.");
    }

    private sealed class PrivateGdiFont : IDisposable
    {
        private const uint PrivateFont = 0x10;
        private readonly string _path;
        private bool _registered;

        internal PrivateGdiFont(string path)
        {
            _path = path;
            if (AddFontResourceExW(_path, PrivateFont, 0) == 0)
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "AddFontResourceExW failed for the private GDI test font.");
            _registered = true;
        }

        public void Dispose()
        {
            if (!_registered) return;
            if (!RemoveFontResourceExW(_path, PrivateFont, 0))
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "RemoveFontResourceExW failed for the private GDI test font.");
            _registered = false;
        }

        [DllImport("gdi32.dll", EntryPoint = "AddFontResourceExW", CharSet = CharSet.Unicode,
            ExactSpelling = true, SetLastError = true)]
        private static extern int AddFontResourceExW(string fileName, uint flags, nint fontData);

        [DllImport("gdi32.dll", EntryPoint = "RemoveFontResourceExW", CharSet = CharSet.Unicode,
            ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool RemoveFontResourceExW(string fileName, uint flags, nint fontData);
    }

    private static void AssertFullPaint(GdiRenderSession renderer, int width, int height)
    {
        Assert.That(renderer.LastDamageReplayCount, Is.Zero, "This frame must use the full GDI draw fallback.");
        Assert.That(renderer.LastDamagePixelArea, Is.EqualTo((long)width * height));
    }

    private static GdiRenderSession ReadGdiRenderSession(UiWindow window)
    {
        FieldInfo field = typeof(UiWindow).GetField("_renderSession", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("The existing GDI render-session diagnostics are unavailable.");
        return field.GetValue(window) as GdiRenderSession
            ?? throw new InvalidOperationException("The native fixture did not create its expected GDI render session.");
    }

    private static uint[] CaptureClientPixels(nint window, int width, int height)
    {
        using var surface = new Win32ShellIcon.DibSurface(width, height, 0);
        if (!surface.IsValid)
            throw new InvalidOperationException("A DIB surface could not be created while capturing the real HWND client.");

        nint dc = NativeMethods.GetDC(window);
        if (dc == 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "GetDC failed while capturing the real HWND client.");
        try
        {
            if (!NativeMethods.BitBlt(surface.Dc, 0, 0, width, height, dc, 0, 0, NativeMethods.SrcCopy))
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "BitBlt failed while capturing the real HWND client.");
            if (!NativeMethods.GdiFlush())
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "GdiFlush failed after capturing the real HWND client.");

            uint[] pixels = MemoryMarshal.Cast<byte, uint>(surface.Pixels).ToArray();
            for (int pixel = 0; pixel < pixels.Length; pixel++)
            {
                pixels[pixel] &= 0x00FFFFFF;
            }
            return pixels;
        }
        finally
        {
            if (NativeMethods.ReleaseDC(window, dc) != 1)
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "ReleaseDC failed after capturing the real HWND client.");
        }
    }

    [Test]
    [Platform("Win")]
    [Apartment(ApartmentState.STA)]
    [Explicit("Opens real Win32 windows; run only in a selected native acceptance session.")]
    [Category("NativeAccessibility")]
    [NonParallelizable]
    public void NativeTextRangeScrollUsesTheLastIncludedLineAndRejectsItsRetiredRevision()
    {
        string[] paragraphs = Enumerable.Range(0, 20)
            .Select(index => $"Section{index:D2} alpha beta gamma delta echo foxtrot golf hotel")
            .ToArray();
        string text = string.Join('\n', paragraphs);
        using var fixture = new Win32NativeMessageFixture("native text-range scroll", useGdiRendering: true);
        var editor = CreateNativeAccessibilityEditor(text);
        fixture.Root.AddChild(editor);
        fixture.Paint();
        Win32AccessibilitySession session = EnableTextAccessibility(fixture, editor, "Long document");
        ITextProvider provider = TextPattern(session, "Long document", out Win32AccessibleNode initialNode);
        Win32AccessibleText initialText = initialNode.Text!;
        TextEditorGeometry geometry = initialText.Geometry!;
        LogicalBounds viewport = initialText.TextBounds!.Value;
        Assert.That(geometry.Lines.Count, Is.GreaterThan(Math.Floor(viewport.Height / geometry.LineHeight)),
            "The authored document must exceed the actual GDI-measured editor viewport.");

        const int firstParagraph = 3;
        const int nextParagraph = 13;
        int exclusiveStart = text.IndexOf(paragraphs[firstParagraph], StringComparison.Ordinal);
        int exclusiveEnd = text.IndexOf(paragraphs[nextParagraph], StringComparison.Ordinal);
        string requested = text[exclusiveStart..exclusiveEnd];
        Assert.That(requested.EndsWith('\n'), Is.True, "The range ends at the next paragraph's start.");
        ITextRangeProvider range = provider.DocumentRange.FindText(requested, backward: false, ignoreCase: false)
            ?? throw new AssertionException("The real text provider did not find the requested paragraph range.");
        Assert.That(range.GetText(-1), Is.EqualTo(requested));
        Assert.That(editor.SelectionStart, Is.Zero);
        Assert.That(editor.SelectionLength, Is.Zero);
        int originalFocus = session.Snapshot.FocusedId;
        long originalRevision = initialText.Revision;
        Assert.That(editor.AccessibilityVerticalScroll, Is.EqualTo(0), "The new editor must initially show its document start.");

        int firstIncludedLineIndex = Array.FindIndex(geometry.Lines.ToArray(), line => line.Start == exclusiveStart);
        Assert.That(firstIncludedLineIndex, Is.GreaterThan(0));
        double maximumScroll = Math.Max(0, geometry.ContentHeight - viewport.Height);
        double expectedTop = Math.Clamp(firstIncludedLineIndex * geometry.LineHeight, 0, maximumScroll);
        Assert.That(expectedTop, Is.GreaterThan(0));
        Assert.That(expectedTop, Is.LessThan(maximumScroll));

        range.ScrollIntoView(alignToTop: true);
        fixture.PaintAndDrainAccessibility();
        Assert.That(editor.AccessibilityVerticalScroll, Is.EqualTo(expectedTop).Within(0.01),
            "Top alignment must reveal the first included visual line at its measured position.");
        Assert.That(editor.SelectionStart, Is.Zero);
        Assert.That(editor.SelectionLength, Is.Zero);
        Assert.That(session.Snapshot.FocusedId, Is.EqualTo(originalFocus));

        TextEditorLineGeometry nextLine = geometry.Lines.Single(line => line.Start == exclusiveEnd);
        int nextLineIndex = Array.FindIndex(geometry.Lines.ToArray(), line => ReferenceEquals(line, nextLine));
        Assert.That(nextLineIndex, Is.GreaterThan(0));
        int lastIncludedLineIndex = nextLineIndex - 1;
        double expectedBottom = Math.Clamp(lastIncludedLineIndex * geometry.LineHeight + geometry.LineHeight - viewport.Height,
            0, maximumScroll);
        Assert.That(expectedBottom, Is.GreaterThan(0));
        Assert.That(expectedBottom, Is.LessThan(maximumScroll));

        range.ScrollIntoView(alignToTop: false);
        fixture.PaintAndDrainAccessibility();
        Assert.That(editor.AccessibilityVerticalScroll, Is.EqualTo(expectedBottom).Within(0.01),
            "Bottom alignment must use the line before the exclusive end at the next paragraph start.");
        Assert.That(session.Snapshot.FocusedId, Is.EqualTo(originalFocus));
        Assert.That(editor.SelectionStart, Is.Zero);
        Assert.That(editor.SelectionLength, Is.Zero);

        ITextRangeProvider stale = provider.DocumentRange.FindText(paragraphs[2], backward: false, ignoreCase: false)
            ?? throw new AssertionException("The provider did not find the text range retained for the revision check.");
        string changedText = text + "\nChanged after the range was captured.";
        editor.Text = changedText;
        fixture.PaintAndDrainAccessibility();
        ITextProvider updatedProvider = TextPattern(session, "Long document", out Win32AccessibleNode updatedNode);
        Assert.That(updatedNode.Text!.Revision, Is.Not.EqualTo(originalRevision));
        Assert.That(updatedProvider.DocumentRange.GetText(-1), Is.EqualTo(changedText));
        double beforeStaleAction = editor.AccessibilityVerticalScroll;
        COMException staleError = Assert.Throws<COMException>(() => stale.ScrollIntoView(alignToTop: false))!;
        Assert.That(staleError.HResult, Is.EqualTo(Win32AccessibilityConstants.UiaEElementNotAvailable));
        Assert.That(editor.AccessibilityVerticalScroll, Is.EqualTo(beforeStaleAction));
    }

    [TestCase(true)]
    [TestCase(false)]
    [Platform("Win")]
    [Apartment(ApartmentState.STA)]
    [Explicit("Opens a real Win32 window; run only in a selected native acceptance session.")]
    [Category("NativeAccessibility")]
    [NonParallelizable]
    public void NativeTextRangesUseTheScrolledAndClippedEditorOrigin(bool gutterEnabled)
    {
        const string targetText = "Line 12: visible target phrase";
        string text = string.Join('\n', Enumerable.Range(0, 18)
            .Select(index => $"Line {index:D2}: visible target phrase continues beyond the viewport"));
        using var fixture = new Win32NativeMessageFixture("native scrolled text ranges", useGdiRendering: true);
        var viewport = new UiElement();
        viewport.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        viewport.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        viewport.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(100));
        viewport.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        var content = new UiElement();
        content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var spacer = new UiElement();
        spacer.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        spacer.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(50));
        var trailingSpacer = new UiElement();
        trailingSpacer.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        trailingSpacer.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(100));
        var editor = CreateNativeAccessibilityEditor(text);
        editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(220));
        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(64));
        editor.WordWrap = false;
        editor.ShowHorizontalScrollBar = gutterEnabled;
        editor.ShowVerticalScrollBar = gutterEnabled;
        content.AddChild(spacer);
        content.AddChild(editor);
        content.AddChild(trailingSpacer);
        viewport.AddChild(content);
        fixture.Root.AddChild(viewport);
        fixture.Paint();

        Win32AccessibilitySession session = EnableTextAccessibility(fixture, editor, "Scrolled document");
        ITextProvider provider = TextPattern(session, "Scrolled document", out _);
        ITextRangeProvider target = provider.DocumentRange.FindText(targetText, backward: false, ignoreCase: false)
            ?? throw new AssertionException("The text provider did not find the target phrase.");
        target.ScrollIntoView(alignToTop: true);
        viewport.ScrollTo(0, 60);
        fixture.PaintAndDrainAccessibility();

        ITextProvider updated = TextPattern(session, "Scrolled document", out Win32AccessibleNode current);
        Assert.That(current.Text!.TextBounds, Is.Not.Null);
        Assert.That(current.Text.Geometry, Is.Not.Null);
        TextEditorGeometry currentGeometry = current.Text.Geometry!;
        LogicalBounds currentTextBounds = current.Text.TextBounds!.Value;
        Assert.That(fixture.Window.Coordinator!.TryGetCompletedInputPlacement(editor, out _, out LogicalBounds contentBox,
            out LogicalBounds editorClip), Is.True);
        LogicalBounds fullTextBounds = editor.GetTextBounds(contentBox);
        Assert.That(current.Text.TextBounds, Is.EqualTo(fullTextBounds.Intersect(editorClip)));
        Assert.That(editor.AccessibilityVerticalScroll, Is.GreaterThan(0), "The editor must scroll to the later target line.");
        Assert.That(contentBox.Y, Is.LessThan(editorClip.Y), "The outer viewport must clip the editor's top edge.");
        Assert.That(current.Text.OriginY, Is.EqualTo(fullTextBounds.Y - editor.AccessibilityVerticalScroll).Within(0.01),
            "The document origin subtracts the editor offset once; the outer offset is already in completed layout.");
        Assert.That(current.Text.OriginX, Is.EqualTo(fullTextBounds.X - editor.AccessibilityHorizontalScroll).Within(0.01));
        int targetStart = text.IndexOf(targetText, StringComparison.Ordinal);
        int targetLineIndex = currentGeometry.Lines.ToList().FindIndex(line => line.Start == targetStart);
        Assert.That(targetLineIndex, Is.GreaterThanOrEqualTo(0));
        TextEditorLineGeometry targetLine = currentGeometry.Lines[targetLineIndex];
        var targetLineBounds = new LogicalBounds(current.Text.OriginX!.Value + targetLine.XAt(targetStart),
            current.Text.OriginY!.Value + targetLineIndex * currentGeometry.LineHeight,
            targetLine.Width, currentGeometry.LineHeight);
        LogicalBounds clippedTargetLine = targetLineBounds.Intersect(currentTextBounds);
        Assert.That(clippedTargetLine.Height, Is.GreaterThan(0).And.LessThan(currentGeometry.LineHeight),
            "The first included line is partly clipped after both scroll offsets are applied.");

        ITextRangeProvider[] visibleRanges = updated.GetVisibleRanges();
        Assert.That(visibleRanges, Is.Not.Empty);
        ITextRangeProvider visibleTarget = visibleRanges.Single(range =>
            range.CompareEndpoints(Win32UiaTextEndpoint.Start, target, Win32UiaTextEndpoint.End) <= 0 &&
            range.CompareEndpoints(Win32UiaTextEndpoint.End, target, Win32UiaTextEndpoint.Start) >= 0);
        double[] rectangles = target.GetBoundingRectangles();
        Assert.That(rectangles.Length, Is.GreaterThanOrEqualTo(4));
        double pointX = rectangles[0] + rectangles[2] / 2;
        double pointY = rectangles[1] + rectangles[3] / 2;
        ITextRangeProvider pointRange = updated.RangeFromPoint(new Win32UiaPoint(pointX, pointY));
        Assert.That(pointRange.CompareEndpoints(Win32UiaTextEndpoint.Start, target, Win32UiaTextEndpoint.Start),
            Is.GreaterThanOrEqualTo(0));
        Assert.That(pointRange.CompareEndpoints(Win32UiaTextEndpoint.Start, target, Win32UiaTextEndpoint.End),
            Is.LessThanOrEqualTo(0));
        Assert.That(visibleTarget.GetBoundingRectangles(), Is.Not.Empty,
            "The visible range and point lookup must use the same clipped, scrolled text origin as range bounds.");
    }

    [Test]
    [Platform("Win")]
    [Apartment(ApartmentState.STA)]
    [Explicit("Opens real Win32 windows; run only in a selected native acceptance session.")]
    [Category("NativeAccessibility")]
    [NonParallelizable]
    public void NativeCollapsedTextRangesRevealTheirSoftWrapLineAndDocumentEnd()
    {
        string[] tokens = Enumerable.Range(0, 70).Select(index => $"token{index:D3}").ToArray();
        string text = string.Join(' ', tokens);
        using var fixture = new Win32NativeMessageFixture("native collapsed text-range affinity", useGdiRendering: true);
        var editor = CreateNativeAccessibilityEditor(text);
        fixture.Root.AddChild(editor);
        fixture.Paint();
        Win32AccessibilitySession session = EnableTextAccessibility(fixture, editor, "Wrapped document");
        ITextProvider provider = TextPattern(session, "Wrapped document", out Win32AccessibleNode initialNode);
        Win32AccessibleText initialText = initialNode.Text!;
        TextEditorGeometry geometry = initialText.Geometry!;
        LogicalBounds viewport = initialText.TextBounds!.Value;
        int visibleLines = (int)Math.Floor(viewport.Height / geometry.LineHeight);
        Assert.That(geometry.Lines.Count, Is.GreaterThan(visibleLines + 3));

        int boundaryLineIndex = Enumerable.Range(visibleLines + 1, geometry.Lines.Count - visibleLines - 2)
            .FirstOrDefault(index => geometry.Lines[index - 1].BreakEnd == geometry.Lines[index].Start &&
                geometry.Lines[index].Start > 0 && text[geometry.Lines[index].Start - 1] != '\n' &&
                tokens.Any(token => text.IndexOf(token, StringComparison.Ordinal) == geometry.Lines[index].Start), -1);
        Assert.That(boundaryLineIndex, Is.GreaterThan(visibleLines),
            "The measured text must contain a real soft-wrap boundary below the initial viewport.");
        TextEditorLineGeometry boundaryLine = geometry.Lines[boundaryLineIndex];
        string boundaryToken = tokens.Single(token => text.IndexOf(token, StringComparison.Ordinal) == boundaryLine.Start);
        ITextRangeProvider tokenRange = provider.DocumentRange.FindText(boundaryToken, backward: false, ignoreCase: false)
            ?? throw new AssertionException("The actual text provider did not find the token at the measured wrap boundary.");
        Assert.That(tokenRange.GetText(-1), Is.EqualTo(boundaryToken));
        tokenRange.MoveEndpointByRange(Win32UiaTextEndpoint.End, tokenRange, Win32UiaTextEndpoint.Start);
        Assert.That(tokenRange.GetText(-1), Is.Empty);

        int originalFocus = session.Snapshot.FocusedId;
        int originalSelectionStart = editor.SelectionStart;
        int originalSelectionLength = editor.SelectionLength;
        tokenRange.ScrollIntoView(alignToTop: true);
        fixture.PaintAndDrainAccessibility();
        AssertTextRangeCaretOnLine(session, tokenRange, editor, boundaryLineIndex);
        Assert.That(editor.AccessibilityVerticalScroll, Is.EqualTo(Math.Clamp(boundaryLineIndex * geometry.LineHeight,
            0, geometry.ContentHeight - viewport.Height)).Within(0.01));
        Assert.That(editor.SelectionStart, Is.EqualTo(originalSelectionStart));
        Assert.That(editor.SelectionLength, Is.EqualTo(originalSelectionLength));
        Assert.That(session.Snapshot.FocusedId, Is.EqualTo(originalFocus));

        ITextRangeProvider eof = provider.DocumentRange;
        eof.MoveEndpointByRange(Win32UiaTextEndpoint.Start, eof, Win32UiaTextEndpoint.End);
        Assert.That(eof.GetText(-1), Is.Empty);
        int finalLineIndex = geometry.Lines.Count - 1;
        eof.ScrollIntoView(alignToTop: true);
        fixture.PaintAndDrainAccessibility();
        AssertTextRangeCaretOnLine(session, eof, editor, finalLineIndex);
        Assert.That(editor.AccessibilityVerticalScroll, Is.EqualTo(Math.Clamp(finalLineIndex * geometry.LineHeight,
            0, geometry.ContentHeight - viewport.Height)).Within(0.01));
        Assert.That(editor.SelectionStart, Is.EqualTo(originalSelectionStart));
        Assert.That(editor.SelectionLength, Is.EqualTo(originalSelectionLength));
        Assert.That(session.Snapshot.FocusedId, Is.EqualTo(originalFocus));
    }

    [Test]
    [Platform("Win")]
    [Apartment(ApartmentState.STA)]
    [NonParallelizable]
    [Explicit("Opens real Win32 windows; run only in a selected native acceptance session.")]
    [Category("NativeAccessibility")]
    public void NativeEmptyTextRangeScrollKeepsTheEditorAtTheOrigin()
    {
        using var fixture = new Win32NativeMessageFixture("native empty text-range scroll", useGdiRendering: true);
        var editor = CreateNativeAccessibilityEditor(string.Empty);
        fixture.Root.AddChild(editor);
        fixture.Paint();
        Win32AccessibilitySession session = EnableTextAccessibility(fixture, editor, "Empty document");
        ITextProvider provider = TextPattern(session, "Empty document", out _);
        ITextRangeProvider document = provider.DocumentRange;

        Assert.That(document.GetText(-1), Is.Empty);
        Assert.That(editor.AccessibilityHorizontalScroll, Is.Zero);
        Assert.That(editor.AccessibilityVerticalScroll, Is.Zero);
        Assert.That(editor.SelectionStart, Is.Zero);
        Assert.That(editor.SelectionLength, Is.Zero);
        int originalFocus = session.Snapshot.FocusedId;

        document.ScrollIntoView(alignToTop: true);
        fixture.PaintAndDrainAccessibility();
        Assert.That(editor.AccessibilityHorizontalScroll, Is.Zero);
        Assert.That(editor.AccessibilityVerticalScroll, Is.Zero);
        Assert.That(editor.SelectionStart, Is.Zero);
        Assert.That(editor.SelectionLength, Is.Zero);
        Assert.That(session.Snapshot.FocusedId, Is.EqualTo(originalFocus));

        document.ScrollIntoView(alignToTop: false);
        fixture.PaintAndDrainAccessibility();
        Assert.That(editor.AccessibilityHorizontalScroll, Is.Zero);
        Assert.That(editor.AccessibilityVerticalScroll, Is.Zero);
        Assert.That(editor.SelectionStart, Is.Zero);
        Assert.That(editor.SelectionLength, Is.Zero);
        Assert.That(session.Snapshot.FocusedId, Is.EqualTo(originalFocus));
    }

    [Test]
    [Platform("Win")]
    [Apartment(ApartmentState.STA)]
    [Explicit("Opens a real Win32 window; run only in a selected native acceptance session.")]
    [Category("NativeAccessibility")]
    [NonParallelizable]
    public void NativeInvokeProvidersActivateOnlyTheirNamedButtonAndExposeReadyText()
    {
        using var fixture = new Win32NativeMessageFixture("native invoke providers", useGdiRendering: true);
        var first = CreateNativeMessageButton("First action");
        var second = CreateNativeMessageButton("Second action");
        var ready = new Label { Text = "Ready" };
        SetNativeAccessibilitySize(ready, 180, 28);
        int firstCalls = 0;
        int secondCalls = 0;
        first.Click += (_, _) => firstCalls++;
        second.Click += (_, _) => secondCalls++;
        fixture.Root.AddChild(first);
        fixture.Root.AddChild(second);
        fixture.Root.AddChild(ready);
        fixture.Paint();
        Win32AccessibilitySession session = EnableElementAccessibility(fixture,
            (first, "First action"), (second, "Second action"), (ready, "Ready"));

        Win32AccessibilityElement firstElement = AccessibilityElement(session, "First action", Win32AccessibleRole.Button);
        Win32AccessibilityElement secondElement = AccessibilityElement(session, "Second action", Win32AccessibleRole.Button);
        Win32AccessibilityElement readyElement = AccessibilityElement(session, "Ready", Win32AccessibleRole.Text);
        IInvokeProviderNative firstInvoke = AccessibilityPattern<IInvokeProviderNative>(firstElement,
            Win32AccessibilityConstants.PatternInvoke);
        IInvokeProviderNative secondInvoke = AccessibilityPattern<IInvokeProviderNative>(secondElement,
            Win32AccessibilityConstants.PatternInvoke);

        Assert.That(firstInvoke, Is.SameAs(firstElement));
        Assert.That(secondInvoke, Is.SameAs(secondElement));
        Assert.That(firstCalls, Is.Zero);
        Assert.That(secondCalls, Is.Zero);
        AssertElementProperty(readyElement, Win32AccessibilityConstants.PropertyControlType,
            Win32AccessibilityConstants.ControlTypeText);
        AssertElementProperty(readyElement, Win32AccessibilityConstants.PropertyName, "Ready");
        Assert.That(firstInvoke.Invoke(), Is.EqualTo(Win32AccessibilityConstants.S_OK));
        fixture.PaintAndDrainAccessibility();
        Assert.That((firstCalls, secondCalls), Is.EqualTo((1, 0)));
        Assert.That(secondInvoke.Invoke(), Is.EqualTo(Win32AccessibilityConstants.S_OK));
        fixture.PaintAndDrainAccessibility();
        Assert.That((firstCalls, secondCalls), Is.EqualTo((1, 1)));
    }

    [Test]
    [Platform("Win")]
    [Apartment(ApartmentState.STA)]
    [Explicit("Opens a real Win32 window; run only in a selected native acceptance session.")]
    [Category("NativeAccessibility")]
    [NonParallelizable]
    public void NativeTreeSelectionAndTextRangesStayWithTheirNamedOwners()
    {
        using var fixture = new Win32NativeMessageFixture("native tree and text providers", useGdiRendering: true);
        var firstTree = new TreeView();
        var firstSelected = new TreeNode("First selected");
        var firstChoice = new TreeNode("First choice");
        firstTree.AddNode(firstSelected);
        firstTree.AddNode(firstChoice);
        SetNativeAccessibilitySize(firstTree, 400, 88);

        var secondTree = new TreeView();
        var secondSelected = new TreeNode("Second selected");
        var secondChoice = new TreeNode("Second choice");
        secondTree.AddNode(secondSelected);
        secondTree.AddNode(secondChoice);
        SetNativeAccessibilitySize(secondTree, 400, 88);

        TextEditor firstEditor = CreateNativeAccessibilityEditor("First document");
        TextEditor secondEditor = CreateNativeAccessibilityEditor("Second document");
        firstEditor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(64));
        secondEditor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(64));
        fixture.Root.AddChild(firstTree);
        fixture.Root.AddChild(secondTree);
        fixture.Root.AddChild(firstEditor);
        fixture.Root.AddChild(secondEditor);
        firstTree.SelectedNode = firstSelected;
        secondTree.SelectedNode = secondSelected;
        fixture.Paint();
        Win32AccessibilitySession session = EnableElementAccessibility(fixture,
            (firstTree, "First tree"), (secondTree, "Second tree"),
            (firstEditor, "First document"), (secondEditor, "Second document"));

        Win32AccessibilityElement firstTreeElement = AccessibilityElement(session, "First tree", Win32AccessibleRole.Tree);
        Win32AccessibilityElement secondTreeElement = AccessibilityElement(session, "Second tree", Win32AccessibleRole.Tree);
        Win32AccessibilityElement firstSelectedElement = AccessibilityElement(session, "First selected", Win32AccessibleRole.TreeItem);
        Win32AccessibilityElement firstChoiceElement = AccessibilityElement(session, "First choice", Win32AccessibleRole.TreeItem);
        Win32AccessibilityElement secondSelectedElement = AccessibilityElement(session, "Second selected", Win32AccessibleRole.TreeItem);
        Win32AccessibilityElement secondChoiceElement = AccessibilityElement(session, "Second choice", Win32AccessibleRole.TreeItem);
        ITextProvider firstText = TextPattern(session, "First document", out Win32AccessibleNode firstDocumentNode);
        ITextProvider secondText = TextPattern(session, "Second document", out Win32AccessibleNode secondDocumentNode);
        Win32AccessibilityElement firstDocument = session.Element(firstDocumentNode.Id);
        Win32AccessibilityElement secondDocument = session.Element(secondDocumentNode.Id);
        Win32AccessibilityElement[] elements = [firstTreeElement, secondTreeElement, firstSelectedElement,
            firstChoiceElement, secondSelectedElement, secondChoiceElement, firstDocument, secondDocument];
        Assert.That(elements.Select(element => element.Id).Distinct().Count(), Is.EqualTo(elements.Length),
            "Each named tree, row and document must retain its own native element identity.");

        ISelectionProviderNative firstSelection = AccessibilityPattern<ISelectionProviderNative>(firstTreeElement,
            Win32AccessibilityConstants.PatternSelection);
        ISelectionProviderNative secondSelection = AccessibilityPattern<ISelectionProviderNative>(secondTreeElement,
            Win32AccessibilityConstants.PatternSelection);
        ISelectionItemProviderNative firstSelectedProvider = AccessibilityPattern<ISelectionItemProviderNative>(firstSelectedElement,
            Win32AccessibilityConstants.PatternSelectionItem);
        ISelectionItemProviderNative firstChoiceProvider = AccessibilityPattern<ISelectionItemProviderNative>(firstChoiceElement,
            Win32AccessibilityConstants.PatternSelectionItem);
        ISelectionItemProviderNative secondSelectedProvider = AccessibilityPattern<ISelectionItemProviderNative>(secondSelectedElement,
            Win32AccessibilityConstants.PatternSelectionItem);
        ISelectionItemProviderNative secondChoiceProvider = AccessibilityPattern<ISelectionItemProviderNative>(secondChoiceElement,
            Win32AccessibilityConstants.PatternSelectionItem);
        Assert.That(firstSelection, Is.SameAs(firstTreeElement));
        Assert.That(secondSelection, Is.SameAs(secondTreeElement));
        Assert.That(firstSelectedProvider, Is.SameAs(firstSelectedElement));
        Assert.That(firstChoiceProvider, Is.SameAs(firstChoiceElement));
        Assert.That(secondSelectedProvider, Is.SameAs(secondSelectedElement));
        Assert.That(secondChoiceProvider, Is.SameAs(secondChoiceElement));
        AssertTreeSelectionContainer(firstSelectedProvider, firstTreeElement);
        AssertTreeSelectionContainer(firstChoiceProvider, firstTreeElement);
        AssertTreeSelectionContainer(secondSelectedProvider, secondTreeElement);
        AssertTreeSelectionContainer(secondChoiceProvider, secondTreeElement);
        AssertTreeSelection(firstSelection, firstSelectedElement);
        AssertTreeSelection(secondSelection, secondSelectedElement);

        Assert.That(firstText, Is.SameAs(firstDocument));
        Assert.That(secondText, Is.SameAs(secondDocument));
        AssertElementProperty(firstDocument, Win32AccessibilityConstants.PropertyName, "First document");
        AssertElementProperty(secondDocument, Win32AccessibilityConstants.PropertyName, "Second document");
        Assert.That(firstEditor.Text, Is.EqualTo("First document"));
        Assert.That(secondEditor.Text, Is.EqualTo("Second document"));
        Assert.That((firstEditor.SelectionStart, firstEditor.SelectionLength), Is.EqualTo((0, 0)));
        Assert.That((secondEditor.SelectionStart, secondEditor.SelectionLength), Is.EqualTo((0, 0)));

        Assert.That(firstChoiceProvider.Select(), Is.EqualTo(Win32AccessibilityConstants.S_OK));
        fixture.PaintAndDrainAccessibility();
        Assert.That(firstTree.SelectedNode, Is.SameAs(firstChoice));
        Assert.That(secondTree.SelectedNode, Is.SameAs(secondSelected),
            "Selecting a row in the first tree must not change the second tree.");
        AssertTreeSelection(firstSelection, firstChoiceElement);
        AssertTreeSelection(secondSelection, secondSelectedElement);

        ITextRangeProvider firstRange = firstText.DocumentRange.FindText("First", backward: false, ignoreCase: false)
            ?? throw new AssertionException("The first document provider did not find its literal leading text.");
        firstRange.Select();
        fixture.PaintAndDrainAccessibility();
        Assert.That((firstEditor.SelectionStart, firstEditor.SelectionLength), Is.EqualTo((0, 5)));
        Assert.That((secondEditor.SelectionStart, secondEditor.SelectionLength), Is.EqualTo((0, 0)),
            "Selecting text in the first document must not change the second editor.");
        ITextRangeProvider[] firstTextSelection = firstText.GetSelection();
        Assert.That(firstTextSelection, Has.Length.EqualTo(1));
        Assert.That(firstTextSelection[0].GetText(-1), Is.EqualTo("First"));
    }

    private static void AssertTreeSelectionContainer(ISelectionItemProviderNative item, Win32AccessibilityElement tree)
    {
        Assert.That(item.get_SelectionContainer(out IRawElementProviderSimpleNative? container),
            Is.EqualTo(Win32AccessibilityConstants.S_OK));
        Assert.That(container, Is.SameAs(tree));
    }

    private static void AssertTreeSelection(ISelectionProviderNative tree, Win32AccessibilityElement selectedItem)
    {
        Assert.That(tree.GetSelection(out object[]? selection), Is.EqualTo(Win32AccessibilityConstants.S_OK));
        Assert.That(selection, Has.Length.EqualTo(1));
        Assert.That(selection![0], Is.SameAs(selectedItem));
    }

    [Test]
    [Platform("Win")]
    [Apartment(ApartmentState.STA)]
    [Explicit("Opens a real Win32 window; run only in a selected native acceptance session.")]
    [Category("NativeAccessibility")]
    [NonParallelizable]
    public void NativeCheckBoxProvidersOperateOnlyOnTheirCurrentEnabledOwner()
    {
        using var fixture = new Win32NativeMessageFixture("native checkbox providers", useGdiRendering: true);
        var first = new CheckBox();
        var sibling = new CheckBox();
        SetNativeAccessibilitySize(first, 180, 32);
        SetNativeAccessibilitySize(sibling, 180, 32);
        fixture.Root.AddChild(first);
        fixture.Root.AddChild(sibling);
        fixture.Paint();
        Win32AccessibilitySession session = EnableElementAccessibility(fixture,
            (first, "First checkbox"), (sibling, "Sibling checkbox"));
        Win32AccessibilityElement firstElement = AccessibilityElement(session, "First checkbox", Win32AccessibleRole.CheckBox);
        Win32AccessibilityElement siblingElement = AccessibilityElement(session, "Sibling checkbox", Win32AccessibleRole.CheckBox);
        IToggleProviderNative firstToggle = AccessibilityPattern<IToggleProviderNative>(firstElement,
            Win32AccessibilityConstants.PatternToggle);
        IToggleProviderNative siblingToggle = AccessibilityPattern<IToggleProviderNative>(siblingElement,
            Win32AccessibilityConstants.PatternToggle);

        Assert.That(first.IsChecked, Is.False);
        Assert.That(sibling.IsChecked, Is.False);
        Assert.That(firstToggle.Toggle(), Is.EqualTo(Win32AccessibilityConstants.S_OK));
        fixture.PaintAndDrainAccessibility();
        Assert.That(first.IsChecked, Is.True);
        Assert.That(sibling.IsChecked, Is.False, "The action must change only its named checkbox.");
        Assert.That(firstToggle.get_ToggleState(out int state), Is.EqualTo(Win32AccessibilityConstants.S_OK));
        Assert.That(state, Is.EqualTo(1));

        IRawElementProviderFragmentNative firstFragment = firstElement;
        Assert.That(firstFragment.SetFocus(), Is.EqualTo(Win32AccessibilityConstants.S_OK));
        fixture.PaintAndDrainAccessibility();
        AssertElementProperty(firstElement, Win32AccessibilityConstants.PropertyHasKeyboardFocus, true);
        AssertElementProperty(firstElement, Win32AccessibilityConstants.PropertyIsOffscreen, false);
        Assert.That(firstFragment.get_BoundingRectangle(out UiaRect bounds), Is.EqualTo(Win32AccessibilityConstants.S_OK));
        Assert.That(bounds.Width, Is.GreaterThan(0));
        Assert.That(bounds.Height, Is.GreaterThan(0));

        first.IsEnabled = false;
        fixture.PaintAndDrainAccessibility();
        Assert.That(firstToggle.Toggle(), Is.EqualTo(Win32AccessibilityConstants.UiaEElementNotEnabled));
        Assert.That(first.IsChecked, Is.True, "A disabled provider action must leave the control unchanged.");
        first.IsEnabled = true;
        fixture.PaintAndDrainAccessibility();

        UiMessageBoxOptions options = UiMessageBoxOptions.ForButtons("Block owner", "Owner input is blocked.",
            UiMessageBoxKind.Information, UiMessageBoxButtonSet.Ok);
        Assert.That(fixture.Window.TryShowMessageBox(options, _ => { }), Is.EqualTo(UiPromptStartResult.Started));
        Assert.That(fixture.Window.TryGetOwnerModalTestingChild(out UiWindow child,
            out OwnerModalTestingRole role, out _), Is.True);
        Assert.That(role, Is.EqualTo(OwnerModalTestingRole.MessageBox));
        Assert.That(firstToggle.Toggle(), Is.EqualTo(Win32AccessibilityConstants.UiaEElementNotEnabled));
        Assert.That(first.IsChecked, Is.True, "The owner-modal reservation must block provider input.");
        child.RequestClose();
        Assert.That(child.State, Is.EqualTo(UiWindowState.Closed));
        Assert.That(fixture.Window.IsOwnerModalInputBlocked, Is.False);
        fixture.PaintAndDrainAccessibility();
        Assert.That(firstToggle.Toggle(), Is.EqualTo(Win32AccessibilityConstants.S_OK));
        Assert.That(first.IsChecked, Is.False, "The same current provider works after the owner reservation retires.");
        Assert.That(sibling.IsChecked, Is.False);

        fixture.Root.RemoveChild(first);
        fixture.PaintAndDrainAccessibility();
        AssertProviderUnavailable(firstElement);
        Assert.That(firstToggle.Toggle(), Is.EqualTo(Win32AccessibilityConstants.UiaEElementNotAvailable));
        fixture.Root.AddChild(first);
        fixture.PaintAndDrainAccessibility();
        Win32AccessibilityElement replacement = AccessibilityElement(session, "First checkbox", Win32AccessibleRole.CheckBox);
        Assert.That(replacement.Id, Is.Not.EqualTo(firstElement.Id), "Reattachment must publish a new element identity.");
        IToggleProviderNative replacementToggle = AccessibilityPattern<IToggleProviderNative>(replacement,
            Win32AccessibilityConstants.PatternToggle);
        Assert.That(replacementToggle.Toggle(), Is.EqualTo(Win32AccessibilityConstants.S_OK));
        fixture.PaintAndDrainAccessibility();
        Assert.That(first.IsChecked, Is.True);
        Assert.That(sibling.IsChecked, Is.False);

        fixture.Window.RequestClose();
        AssertProviderUnavailable(replacement);
        Assert.That(replacementToggle.Toggle(), Is.EqualTo(Win32AccessibilityConstants.UiaEElementNotAvailable));
    }

    [Test]
    [Platform("Win")]
    [Apartment(ApartmentState.STA)]
    [Explicit("Opens a real Win32 window; run only in a selected native acceptance session.")]
    [Category("NativeAccessibility")]
    [NonParallelizable]
    public void NativeSelectionProvidersUpdateTheirExactRadioAndListOwners()
    {
        using var fixture = new Win32NativeMessageFixture("native selection providers", useGdiRendering: true);
        using var group = new RadioButtonGroup(fixture.Root);
        var standard = new RadioButton(group);
        var express = new RadioButton(group);
        group.SelectedButton = standard;
        var regions = new ListBox { SelectionMode = ListBoxSelectionMode.Single };
        ListItem north = new("North");
        ListItem south = new("South");
        regions.AddItem(north);
        regions.AddItem(south);
        regions.SelectedItem = north;
        SetNativeAccessibilitySize(standard, 180, 32);
        SetNativeAccessibilitySize(express, 180, 32);
        SetNativeAccessibilitySize(regions, 240, 100);
        fixture.Root.AddChild(standard);
        fixture.Root.AddChild(express);
        fixture.Root.AddChild(regions);
        fixture.Paint();
        Win32AccessibilitySession session = EnableElementAccessibility(fixture,
            (standard, "Standard"), (express, "Express"), (regions, "Regions"));

        Win32AccessibilityElement expressElement = AccessibilityElement(session, "Express", Win32AccessibleRole.RadioButton);
        ISelectionItemProviderNative expressItem = AccessibilityPattern<ISelectionItemProviderNative>(expressElement,
            Win32AccessibilityConstants.PatternSelectionItem);
        Win32AccessibilityElement groupElement = AccessibilityElement(session, "Options", Win32AccessibleRole.RadioGroup);
        ISelectionProviderNative groupSelection = AccessibilityPattern<ISelectionProviderNative>(groupElement,
            Win32AccessibilityConstants.PatternSelection);
        Assert.That(expressItem.get_SelectionContainer(out IRawElementProviderSimpleNative? radioContainer),
            Is.EqualTo(Win32AccessibilityConstants.S_OK));
        Assert.That(radioContainer, Is.SameAs(groupElement));
        Assert.That(standard.IsChecked, Is.True);
        Assert.That(express.IsChecked, Is.False);
        Assert.That(expressItem.Select(), Is.EqualTo(Win32AccessibilityConstants.S_OK));
        fixture.PaintAndDrainAccessibility();
        Assert.That(group.SelectedButton, Is.SameAs(express));
        Assert.That(standard.IsChecked, Is.False);
        Assert.That(express.IsChecked, Is.True);
        Assert.That(groupSelection.GetSelection(out object[]? radioSelection), Is.EqualTo(Win32AccessibilityConstants.S_OK));
        Assert.That(radioSelection, Has.Length.EqualTo(1));
        Assert.That(radioSelection![0], Is.SameAs(expressElement));

        Win32AccessibilityElement listElement = AccessibilityElement(session, "Regions", Win32AccessibleRole.List);
        Win32AccessibilityElement southElement = AccessibilityElement(session, "South", Win32AccessibleRole.ListItem);
        ISelectionProviderNative listSelection = AccessibilityPattern<ISelectionProviderNative>(listElement,
            Win32AccessibilityConstants.PatternSelection);
        ISelectionItemProviderNative southItem = AccessibilityPattern<ISelectionItemProviderNative>(southElement,
            Win32AccessibilityConstants.PatternSelectionItem);
        Assert.That(southItem.get_SelectionContainer(out IRawElementProviderSimpleNative? listContainer),
            Is.EqualTo(Win32AccessibilityConstants.S_OK));
        Assert.That(listContainer, Is.SameAs(listElement));
        Assert.That(regions.SelectedItem, Is.SameAs(north));
        Assert.That(southItem.Select(), Is.EqualTo(Win32AccessibilityConstants.S_OK));
        fixture.PaintAndDrainAccessibility();
        Assert.That(regions.SelectedItem, Is.SameAs(south));
        Assert.That(standard.IsChecked, Is.False);
        Assert.That(express.IsChecked, Is.True, "List selection must not alter the separate radio group.");
        Assert.That(listSelection.GetSelection(out object[]? listSelectionItems), Is.EqualTo(Win32AccessibilityConstants.S_OK));
        Assert.That(listSelectionItems, Has.Length.EqualTo(1));
        Assert.That(listSelectionItems![0], Is.SameAs(southElement));
    }

    [Test]
    [Platform("Win")]
    [Apartment(ApartmentState.STA)]
    [Explicit("Opens a real Win32 window; run only in a selected native acceptance session.")]
    [Category("NativeAccessibility")]
    [NonParallelizable]
    public void NativeDropDownProvidersExposeOnlyTheEditableValueAndRetirePopupRows()
    {
        RunNativeDropDownProviderSequence(usePhysicalSpace: false);
    }

    [Test]
    [Platform("Win")]
    [Apartment(ApartmentState.STA)]
    [Explicit("Inserts a real Space key pair into a selected Win32 acceptance window.")]
    [Category("NativeInput")]
    [NonParallelizable]
    public void NativeDropDownProviderOpensWithPhysicallyInsertedSpaceAfterExpandCollapseExpand()
    {
        RunNativeDropDownProviderSequence(usePhysicalSpace: true);
    }

    private static void RunNativeDropDownProviderSequence(bool usePhysicalSpace)
    {
        using var fixture = new Win32NativeMessageFixture("native dropdown providers", useGdiRendering: true);
        var route = new DropDownList([new DropDownOption("Route A", "A"), new DropDownOption("Route B", "B")], selectedIndex: 0);
        var editable = new ComboBox(["Draft", "Saved"], "Draft");
        SetNativeAccessibilitySize(route, 220, 32);
        SetNativeAccessibilitySize(editable, 240, 34, block: false);
        fixture.Root.AddChild(route);
        fixture.Root.AddChild(editable);
        fixture.Paint();
        Win32AccessibilitySession session = EnableElementAccessibility(fixture,
            (route, "Delivery route"), (editable, "Editable search"));

        Win32AccessibilityElement routeElement = AccessibilityElement(session, "Delivery route", Win32AccessibleRole.DropDownList);
        Win32AccessibilityElement editableElement = AccessibilityElement(session, "Editable search", Win32AccessibleRole.ComboBox);
        AssertPatternUnavailable(routeElement, Win32AccessibilityConstants.PatternValue);
        IValueProvider valuePattern = AccessibilityPattern<IValueProvider>(editableElement,
            Win32AccessibilityConstants.PatternValue);
        Assert.That(valuePattern, Is.SameAs(editableElement), "The supported editable Value pattern must return the actual provider.");
        Assert.That(valuePattern.Value, Is.EqualTo("Draft"));
        AssertElementProperty(editableElement, Win32AccessibilityConstants.PropertyValue, "Draft");
        Assert.That(route.SelectedIndex, Is.Zero);
        Assert.That(editable.Text, Is.EqualTo("Draft"));

        IExpandCollapseProviderNative expandCollapse = AccessibilityPattern<IExpandCollapseProviderNative>(routeElement,
            Win32AccessibilityConstants.PatternExpandCollapse);
        Assert.That(expandCollapse.Expand(), Is.EqualTo(Win32AccessibilityConstants.S_OK));
        fixture.PaintAndDrainAccessibility();
        Assert.That(expandCollapse.get_ExpandCollapseState(out int expandedState), Is.EqualTo(Win32AccessibilityConstants.S_OK));
        Assert.That(expandedState, Is.EqualTo(1));
        Win32AccessibilityElement popupChoice = AccessibilityElement(session, "Route B", Win32AccessibleRole.ComboBoxItem);
        Assert.That(popupChoice.RequireNode().IsOffscreen, Is.False, "The selected provider must represent the live visible popup row.");
        Win32AccessibilityElement firstPopupChoice = AccessibilityElement(session, "Route A", Win32AccessibleRole.ComboBoxItem);
        Assert.That(firstPopupChoice.RequireNode().IsOffscreen, Is.False);
        ISelectionItemProviderNative popupItem = AccessibilityPattern<ISelectionItemProviderNative>(popupChoice,
            Win32AccessibilityConstants.PatternSelectionItem);
        Assert.That(popupItem.get_SelectionContainer(out IRawElementProviderSimpleNative? container),
            Is.EqualTo(Win32AccessibilityConstants.S_OK));
        Assert.That(container, Is.SameAs(routeElement));

        Assert.That(expandCollapse.Collapse(), Is.EqualTo(Win32AccessibilityConstants.S_OK));
        fixture.PaintAndDrainAccessibility();
        Assert.That(expandCollapse.get_ExpandCollapseState(out int collapsedBeforeReopen),
            Is.EqualTo(Win32AccessibilityConstants.S_OK));
        Assert.That(collapsedBeforeReopen, Is.Zero);
        AssertProviderUnavailable(popupChoice);
        Assert.That(popupItem.Select(), Is.EqualTo(Win32AccessibilityConstants.UiaEElementNotAvailable));
        AssertProviderUnavailable(firstPopupChoice);

        Assert.That(expandCollapse.Expand(), Is.EqualTo(Win32AccessibilityConstants.S_OK));
        fixture.PaintAndDrainAccessibility();
        Assert.That(expandCollapse.get_ExpandCollapseState(out int expandedAgainState),
            Is.EqualTo(Win32AccessibilityConstants.S_OK));
        Assert.That(expandedAgainState, Is.EqualTo(1));
        Win32AccessibilityElement reopenedPopupChoice = AccessibilityElement(session, "Route B", Win32AccessibleRole.ComboBoxItem);
        Assert.That(reopenedPopupChoice, Is.Not.SameAs(popupChoice), "Reopening must publish a new provider for the live popup row.");
        Assert.That(reopenedPopupChoice.RequireNode().IsOffscreen, Is.False);
        ISelectionItemProviderNative reopenedPopupItem = AccessibilityPattern<ISelectionItemProviderNative>(reopenedPopupChoice,
            Win32AccessibilityConstants.PatternSelectionItem);
        Assert.That(reopenedPopupItem.Select(), Is.EqualTo(Win32AccessibilityConstants.S_OK));
        fixture.PaintAndDrainAccessibility();
        Assert.That(GetFocus(), Is.EqualTo(fixture.Handle));
        Assert.That(GetCapture(), Is.EqualTo(IntPtr.Zero));
        Assert.That(fixture.Window.Coordinator!.HasKeyboardFocus, Is.True);
        Assert.That(fixture.Window.Coordinator.TestingFocusedControl, Is.SameAs(route));
        Assert.That(route.SelectedIndex, Is.EqualTo(1));
        Assert.That(route.SelectedValue, Is.EqualTo("B"));
        Assert.That(expandCollapse.get_ExpandCollapseState(out int collapsedState), Is.EqualTo(Win32AccessibilityConstants.S_OK));
        Assert.That(collapsedState, Is.Zero);
        AssertProviderUnavailable(popupChoice);
        Assert.That(popupItem.Select(), Is.EqualTo(Win32AccessibilityConstants.UiaEElementNotAvailable));
        AssertProviderUnavailable(reopenedPopupChoice);
        Assert.That(reopenedPopupItem.Select(), Is.EqualTo(Win32AccessibilityConstants.UiaEElementNotAvailable));
        Assert.That(editable.Text, Is.EqualTo("Draft"), "Selecting a DropDownList row must not change the independent editable ComboBox.");

        Assert.That(GetFocus(), Is.EqualTo(fixture.Handle));
        Assert.That(GetCapture(), Is.EqualTo(IntPtr.Zero));
        if (usePhysicalSpace)
        {
            int requestedEvents = 0;
            int insertedEvents = 0;
            Win32TestDesktop.Press(fixture.Handle, (uint)Environment.ProcessId, (ushort)VkSpace,
                (requested, inserted) =>
                {
                    requestedEvents += requested;
                    insertedEvents += inserted;
                });
            Assert.That((requestedEvents, insertedEvents), Is.EqualTo((2, 2)));
        }
        else
        {
            SendKey(fixture.Handle, WmKeyDown, VkSpace, KeyDownLParam);
            SendKey(fixture.Handle, WmKeyUp, VkSpace, KeyUpLParam);
        }
        fixture.Window.ThrowIfCallbackFailed();
        if (usePhysicalSpace)
        {
            bool expandedBySpace = false;
            var wait = Stopwatch.StartNew();
            while (!expandedBySpace && wait.Elapsed < TimeSpan.FromSeconds(5))
            {
                fixture.PaintAndDrainAccessibility();
                Assert.That(expandCollapse.get_ExpandCollapseState(out int state),
                    Is.EqualTo(Win32AccessibilityConstants.S_OK));
                expandedBySpace = state == 1;
                if (!expandedBySpace) Thread.Sleep(10);
            }
            Assert.That(expandedBySpace, Is.True, "Physically inserted Space must open the same DropDownList through the focused native window.");
        }
        else
        {
            fixture.PaintAndDrainAccessibility();
            Assert.That(expandCollapse.get_ExpandCollapseState(out int expandedBySpace),
                Is.EqualTo(Win32AccessibilityConstants.S_OK));
            Assert.That(expandedBySpace, Is.EqualTo(1), "Space through the focused native window must open the same DropDownList.");
        }
        Win32AccessibilityElement spacePopupChoice = AccessibilityElement(session, "Route A", Win32AccessibleRole.ComboBoxItem);
        Assert.That(spacePopupChoice, Is.Not.SameAs(firstPopupChoice));
        Assert.That(spacePopupChoice.RequireNode().IsOffscreen, Is.False);
        SendKey(fixture.Handle, WmKeyDown, VkEscape, KeyDownLParam);
        SendKey(fixture.Handle, WmKeyUp, VkEscape, KeyUpLParam);
        fixture.Window.ThrowIfCallbackFailed();
        fixture.PaintAndDrainAccessibility();
        Assert.That(expandCollapse.get_ExpandCollapseState(out int collapsedAfterSpace),
            Is.EqualTo(Win32AccessibilityConstants.S_OK));
        Assert.That(collapsedAfterSpace, Is.Zero);
        AssertProviderUnavailable(spacePopupChoice);
    }

    [TestCase(false, false, "XP Blue GDI")]
    [TestCase(false, true, "XP Blue Vulkan")]
    [TestCase(true, false, "Windows 7 GDI")]
    [TestCase(true, true, "Windows 7 Vulkan")]
    [Platform("Win")]
    [Apartment(ApartmentState.STA)]
    [Explicit("Opens a real Win32 window; run only in a selected native acceptance session.")]
    [Category("NativeInput")]
    [NonParallelizable]
    public void NativeFileMenuKeyboardSkipsDisabledRowsAndReturnsFocus(
        bool useWindows7, bool useVulkanRendering, string renderer)
    {
        using var fixture = new Win32NativeMessageFixture(
            $"native file menu keyboard {renderer}", useGdiRendering: !useVulkanRendering,
            useVulkanRendering: useVulkanRendering);
        fixture.Root.SetThemeStyleSheets([
            useWindows7 ? SuppliedThemes.Windows7 : SuppliedThemes.WindowsXpBlue
        ]);
        var editor = new TextBox { Text = "Ready" };
        editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(180));
        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        var header = CreateNativeMessageButton("File");
        var toolbar = new ToolBar();
        toolbar.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(220));
        toolbar.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        toolbar.AddChild(header);
        fixture.Root.AddChild(toolbar);
        fixture.Root.AddChild(editor);
        fixture.Paint();
        ControlCoordinator coordinator = fixture.Window.Coordinator ??
            throw new InvalidOperationException("The native fixture must expose its control coordinator.");
        Assert.That(fixture.Window.TryFocus(editor), Is.True);

        int disabledCalls = 0;
        int openCalls = 0;
        int saveCalls = 0;
        int closeCalls = 0;
        using IDisposable registration = fixture.Window.RegisterMenuBar(header, () =>
        [
            new UiMenuAction("Open", true, () => openCalls++),
            new UiMenuAction("Checked option", false, () => disabledCalls++)
                { IsChecked = true, IsCheckable = true },
            new UiMenuSeparator(),
            new UiMenuAction("Save (Ctrl+S)", true, () => saveCalls++),
            new UiMenuAction("Close", true, () => closeCalls++)
        ]);

        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(editor));
        Assert.That(GetCapture(), Is.EqualTo(IntPtr.Zero));
        SendMouse(fixture, WmLeftButtonDown, MkLeftButton, fixture.ContentPoint(header));
        SendMouse(fixture, WmLeftButtonUp, 0, fixture.ContentPoint(header));
        fixture.Window.ThrowIfCallbackFailed();
        Assert.That(fixture.Window.IsMenuInputBlocked, Is.True);

        SendKey(fixture.Handle, WmKeyDown, 0x28, KeyDownLParam);
        SendKey(fixture.Handle, WmKeyUp, 0x28, KeyUpLParam);
        SendKey(fixture.Handle, WmKeyDown, VkReturn, KeyDownLParam);
        SendKey(fixture.Handle, WmChar, VkReturn, KeyDownLParam);
        SendKey(fixture.Handle, WmKeyUp, VkReturn, KeyUpLParam);
        fixture.Window.ThrowIfCallbackFailed();
        Assert.That(saveCalls, Is.EqualTo(1));
        Assert.That((openCalls, disabledCalls, closeCalls), Is.EqualTo((0, 0, 0)));
        Assert.That(fixture.Window.IsMenuInputBlocked, Is.False);
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(editor));
        Assert.That(GetCapture(), Is.EqualTo(IntPtr.Zero));

        SendMouse(fixture, WmLeftButtonDown, MkLeftButton, fixture.ContentPoint(header));
        SendMouse(fixture, WmLeftButtonUp, 0, fixture.ContentPoint(header));
        fixture.Window.ThrowIfCallbackFailed();
        Assert.That(fixture.Window.IsMenuInputBlocked, Is.True);
        SendKey(fixture.Handle, WmKeyDown, VkEscape, KeyDownLParam);
        SendKey(fixture.Handle, WmChar, VkEscape, KeyDownLParam);
        SendKey(fixture.Handle, WmKeyUp, VkEscape, KeyUpLParam);
        fixture.Window.ThrowIfCallbackFailed();
        Assert.That(fixture.Window.IsMenuInputBlocked, Is.False);
        Assert.That((openCalls, disabledCalls, saveCalls, closeCalls), Is.EqualTo((0, 0, 1, 0)));
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(editor));
        Assert.That(GetCapture(), Is.EqualTo(IntPtr.Zero));
    }

    [Test]
    [Platform("Win")]
    [Apartment(ApartmentState.STA)]
    [Explicit("Opens a real Win32 window; run only in a selected native acceptance session.")]
    [Category("NativeInput")]
    [NonParallelizable]
    public void NativeSystemF10TracksHandledPressesAndKeepsShiftContextMenuSeparate()
    {
        using var fixture = new Win32NativeMessageFixture("native system F10 menu access");
        var editor = new TextBox { Text = "Ready" };
        editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(180));
        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        var header = CreateNativeMessageButton("File");
        var toolbar = new ToolBar();
        toolbar.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(220));
        toolbar.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        toolbar.AddChild(header);
        fixture.Root.AddChild(toolbar);
        fixture.Root.AddChild(editor);
        fixture.Paint();
        Assert.That(fixture.Window.TryFocus(editor), Is.True);

        using IDisposable menuBar = fixture.Window.RegisterMenuBar(header,
            () => [new UiMenuAction("Open", true, static () => { })]);
        using IDisposable contextMenu = fixture.Window.RegisterContextMenu(editor,
            () => [new UiMenuAction("Edit", true, static () => { })]);

        SendKey(fixture.Handle, WmSysKeyDown, VkF10, KeyDownLParam);
        Assert.That(fixture.Window.Coordinator!.CaptureKeyboardFocus().Control, Is.SameAs(header));
        Assert.That(ReadPrivateField(fixture.NativeWindow, "_menuBarF10KeyIdentity"), Is.EqualTo((uint?)0));

        SendKey(fixture.Handle, WmSysKeyDown, VkF10, RepeatKeyDownLParam);
        Assert.That(fixture.Window.Coordinator.CaptureKeyboardFocus().Control, Is.SameAs(header),
            "A repeated system F10 press must not toggle menu-bar focus back to the editor.");

        nint differentScanRelease = unchecked((nint)((long)KeyUpLParam | (0x25L << 16)));
        SendKey(fixture.Handle, WmSysKeyUp, VkF10, differentScanRelease);
        Assert.That(ReadPrivateField(fixture.NativeWindow, "_menuBarF10KeyIdentity"), Is.EqualTo((uint?)0),
            "A release with a different key identity must leave the handled F10 press pending.");

        SendKey(fixture.Handle, WmSysKeyUp, VkF10, KeyUpLParam);
        Assert.That(ReadPrivateField(fixture.NativeWindow, "_menuBarF10KeyIdentity"), Is.Null,
            "The matching system F10 release retires its pending identity.");

        SendKey(fixture.Handle, WmSysKeyDown, VkF10, KeyDownLParam);
        Assert.That(fixture.Window.Coordinator.CaptureKeyboardFocus().Control, Is.SameAs(editor),
            "A new F10 press after release exits menu-bar mode and restores editor focus.");
        SendKey(fixture.Handle, WmSysKeyUp, VkF10, KeyUpLParam);

        SendKey(fixture.Handle, WmSysKeyDown, VkF10, KeyDownLParam);
        Assert.That(fixture.Window.Coordinator.CaptureKeyboardFocus().Control, Is.SameAs(header));
        SendKey(fixture.Handle, WmKillFocus, 0, 0);
        Assert.That(ReadPrivateField(fixture.NativeWindow, "_menuBarF10KeyIdentity"), Is.Null,
            "Losing keyboard focus clears the pending system F10 identity.");
        Assert.That(fixture.Window.Coordinator.CaptureMenuInputState().KeyboardFocused, Is.False);
        SendKey(fixture.Handle, WmSysKeyUp, VkF10, KeyUpLParam);

        SendKey(fixture.Handle, WmSetFocus, 0, 0);
        Assert.That(fixture.Window.TryFocus(editor), Is.True);
        SendKey(fixture.Handle, WmSysKeyDown, VkF10, KeyDownLParam);
        Assert.That(fixture.Window.Coordinator.CaptureKeyboardFocus().Control, Is.SameAs(header),
            "The same key identity is admitted again after focus loss retires its previous press.");
        SendKey(fixture.Handle, WmSysKeyUp, VkF10, KeyUpLParam);
        SendKey(fixture.Handle, WmSysKeyDown, VkF10, KeyDownLParam);
        Assert.That(fixture.Window.Coordinator.CaptureKeyboardFocus().Control, Is.SameAs(editor));
        SendKey(fixture.Handle, WmSysKeyUp, VkF10, KeyUpLParam);

        byte[] originalKeyboardState = new byte[256];
        Assert.That(GetKeyboardState(originalKeyboardState), Is.True);
        try
        {
            byte[] shiftedKeyboardState = (byte[])originalKeyboardState.Clone();
            shiftedKeyboardState[(int)VkShift] |= 0x80;
            Assert.That(SetKeyboardState(shiftedKeyboardState), Is.True);

            SendKey(fixture.Handle, WmSysKeyDown, VkF10, KeyDownLParam);
            Assert.That(fixture.Window.Coordinator.CaptureKeyboardFocus().Control, Is.SameAs(editor),
                "Shift+F10 opens a context menu without entering menu-bar access mode.");
            Assert.That(ReadActiveContentMenu(fixture.Window).Target, Is.SameAs(editor));

            SendKey(fixture.Handle, WmSysKeyUp, VkF10, KeyUpLParam);
            Assert.That(ReadPrivateField(fixture.NativeWindow, "_menuBarF10KeyIdentity"), Is.Null);
        }
        finally
        {
            Assert.That(SetKeyboardState(originalKeyboardState), Is.True);
        }

        SendKey(fixture.Handle, WmKeyDown, VkEscape, KeyDownLParam);
        SendKey(fixture.Handle, WmKeyUp, VkEscape, KeyUpLParam);
        Assert.That(fixture.Window.IsMenuInputBlocked, Is.False);
    }

    [Test]
    [Platform("Win")]
    [Apartment(ApartmentState.STA)]
    [Explicit("Opens a real Win32 window; run only in a selected native acceptance session.")]
    [Category("NativeInput")]
    [NonParallelizable]
    public void NativeMenuHeaderOutsideReleaseAndCaptureLossRetireThePress()
    {
        using var fixture = new Win32NativeMessageFixture("native menu header release");
        var header = CreateNativeMessageButton("File");
        var toolbar = new ToolBar();
        toolbar.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(220));
        toolbar.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        toolbar.AddChild(header);
        var outside = CreateNativeMessageButton("Outside");
        fixture.Root.AddChild(toolbar);
        fixture.Root.AddChild(outside);
        fixture.Paint();

        int providerCalls = 0;
        int menuActions = 0;
        using IDisposable registration = fixture.Window.RegisterMenuBar(header, () =>
        {
            providerCalls++;
            return [new UiMenuAction("Open", true, () => menuActions++)];
        });

        Assert.That(GetFocus(), Is.EqualTo(fixture.Handle), "The native menu route requires actual focus on its host HWND.");
        Assert.That(GetCapture(), Is.EqualTo(IntPtr.Zero), "The menu route must begin without native capture.");
        nint headerPoint = fixture.ContentPoint(header);
        nint outsidePoint = fixture.ContentPoint(outside);

        SendMouse(fixture, WmLeftButtonDown, MkLeftButton, headerPoint);
        fixture.Window.ThrowIfCallbackFailed();
        Assert.That(GetCapture(), Is.EqualTo(fixture.Handle));
        Assert.That(header.IsPressed, Is.True);
        SendMouse(fixture, WmMouseMove, MkLeftButton, outsidePoint);
        SendMouse(fixture, WmLeftButtonUp, 0, outsidePoint);
        fixture.Window.ThrowIfCallbackFailed();
        Assert.That(GetCapture(), Is.EqualTo(IntPtr.Zero));
        Assert.That(header.IsPressed, Is.False);
        Assert.That((providerCalls, menuActions), Is.EqualTo((0, 0)),
            "A header press released outside must not open its menu or invoke an action.");
        Assert.That(fixture.Window.IsMenuInputBlocked, Is.False);

        SendMouse(fixture, WmLeftButtonDown, MkLeftButton, headerPoint);
        fixture.Window.ThrowIfCallbackFailed();
        Assert.That(GetCapture(), Is.EqualTo(fixture.Handle));
        Assert.That(ReleaseCapture(), Is.True, "ReleaseCapture must retire this test window's native header capture.");
        fixture.Window.ThrowIfCallbackFailed();
        Assert.That(GetCapture(), Is.EqualTo(IntPtr.Zero));
        Assert.That(header.IsPressed, Is.False, "Native capture loss must retire the pressed header.");
        SendMouse(fixture, WmLeftButtonUp, 0, headerPoint);
        fixture.Window.ThrowIfCallbackFailed();
        Assert.That((providerCalls, menuActions), Is.EqualTo((0, 0)),
            "A late inside release after capture loss must not open the menu or invoke an action.");
        Assert.That(fixture.Window.IsMenuInputBlocked, Is.False);

        SendMouse(fixture, WmLeftButtonDown, MkLeftButton, headerPoint);
        fixture.Window.ThrowIfCallbackFailed();
        Assert.That(GetCapture(), Is.EqualTo(fixture.Handle));
        SendMouse(fixture, WmLeftButtonUp, 0, headerPoint);
        fixture.Window.ThrowIfCallbackFailed();
        Assert.That((providerCalls, menuActions), Is.EqualTo((1, 0)),
            "A fresh inside press and release opens the provider once without invoking its item.");
        Assert.That(fixture.Window.IsMenuInputBlocked, Is.True);

        SendKey(fixture.Handle, WmKeyDown, VkEscape, KeyDownLParam);
        SendKey(fixture.Handle, WmKeyUp, VkEscape, KeyUpLParam);
        fixture.Window.ThrowIfCallbackFailed();
        Assert.That(fixture.Window.IsMenuInputBlocked, Is.False);
        Assert.That(menuActions, Is.Zero);
    }

    [TestCase(false, "GDI")]
    [TestCase(true, "Vulkan")]
    [Platform("Win")]
    [Apartment(ApartmentState.STA)]
    [Explicit("Captures the real Win32 tab seam; run only in a selected native acceptance session.")]
    [Category("NativeRendering")]
    [NonParallelizable]
    public void NativeTabPageBorderOpensUnderTheSelectedHeaderWithClippedAndHiddenCloseButtons(
        bool useVulkanRendering, string renderer)
    {
        using var fixture = new Win32NativeMessageFixture(
            $"native tab seam {renderer}", useGdiRendering: !useVulkanRendering,
            useVulkanRendering: useVulkanRendering, frameMode: UiFrameMode.Native);
        var pages = new[]
        {
            new UiElement { Tag = "div", Id = "first-tab-page" },
            new UiElement { Tag = "div", Id = "build-configuration-page" },
            new UiElement { Tag = "div", Id = "diagnostics-page" },
            new UiElement { Tag = "div", Id = "history-page" }
        };
        var tabs = new TabView(pages.Select((page, index) =>
            (new[] { "Build configuration history", "Diagnostics and logging", "Recent history",
                "Selected configuration and diagnostic history tab" }[index], page)));
        tabs.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(360));
        tabs.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(250));
        tabs.ShowCloseButtons = true;

        RgbaColor borderColour = new(204, 32, 48, 255);
        RgbaColor pageColour = new(24, 176, 96, byte.MaxValue);
        var authoredSheet = new StyleSheet([
            new StyleRule(".gubb-tab-page-container",
                new StyleDeclaration<double>(StyleProperties.BorderRadius, StyleValue<double>.From(12)),
                new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor, StyleValue<RgbaColor?>.From(pageColour)),
                new StyleDeclaration<LayoutLength>(LayoutProperties.BorderTopWidth, StyleValue<LayoutLength>.From(LayoutLength.Pixels(4))),
                new StyleDeclaration<LayoutLength>(LayoutProperties.BorderRightWidth, StyleValue<LayoutLength>.From(LayoutLength.Pixels(4))),
                new StyleDeclaration<LayoutLength>(LayoutProperties.BorderBottomWidth, StyleValue<LayoutLength>.From(LayoutLength.Pixels(4))),
                new StyleDeclaration<LayoutLength>(LayoutProperties.BorderLeftWidth, StyleValue<LayoutLength>.From(LayoutLength.Pixels(4))),
                new StyleDeclaration<LayoutBorderStyle>(LayoutProperties.BorderTopStyle, StyleValue<LayoutBorderStyle>.From(LayoutBorderStyle.Solid)),
                new StyleDeclaration<LayoutBorderStyle>(LayoutProperties.BorderRightStyle, StyleValue<LayoutBorderStyle>.From(LayoutBorderStyle.Solid)),
                new StyleDeclaration<LayoutBorderStyle>(LayoutProperties.BorderBottomStyle, StyleValue<LayoutBorderStyle>.From(LayoutBorderStyle.Solid)),
                new StyleDeclaration<LayoutBorderStyle>(LayoutProperties.BorderLeftStyle, StyleValue<LayoutBorderStyle>.From(LayoutBorderStyle.Solid)),
                new StyleDeclaration<RgbaColor?>(LayoutProperties.BorderTopColor, StyleValue<RgbaColor?>.From(borderColour)),
                new StyleDeclaration<RgbaColor?>(LayoutProperties.BorderRightColor, StyleValue<RgbaColor?>.From(borderColour)),
                new StyleDeclaration<RgbaColor?>(LayoutProperties.BorderBottomColor, StyleValue<RgbaColor?>.From(borderColour)),
                new StyleDeclaration<RgbaColor?>(LayoutProperties.BorderLeftColor, StyleValue<RgbaColor?>.From(borderColour)))
        ]);
        fixture.Root.SetStyleSheets([authoredSheet]);
        fixture.Root.AddChild(tabs);
        fixture.PaintAndDrainAccessibility();
        ActivateNativeFixtureWindow(fixture, $"native tab seam {renderer}");
        tabs.SelectedIndex = 3;
        fixture.PaintAndDrainAccessibility();

        UiElement pageWrapper = FindTabPageWrapper(tabs, pages[3]);
        Assert.That(pageWrapper.TryGetEffectiveStyle(StyleProperties.BorderRadius, out EffectiveStyle<double> radius), Is.True);
        Assert.That(radius.Value, Is.EqualTo(12));
        Assert.That(radius.Source.Origin, Is.EqualTo(StyleOrigin.Author),
            "The visible opening must use the positive border radius supplied by the application style sheet.");
        Assert.That(tabs.TryGetSelectedHeaderParts(out UiElement? selectedPage, out Button? selectedHeader,
            out Button? selectedClose), Is.True);
        Assert.That(selectedPage, Is.SameAs(pages[3]));
        Assert.That(selectedHeader, Is.SameAs(tabs.Headers[3]));
        Assert.That(selectedClose, Is.Not.Null);

        ControlCoordinator coordinator = fixture.Window.Coordinator!;
        Assert.That(coordinator.TryGetDisplayPlacement(pageWrapper, out LogicalBounds pageBounds, out _), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(selectedHeader!, out LogicalBounds selectedHeaderBounds,
            out LogicalBounds selectedHeaderClip), Is.True);
        LogicalBounds selectedHeaderVisible = selectedHeaderBounds.Intersect(selectedHeaderClip);
        Assert.That(selectedHeaderVisible.Width, Is.GreaterThan(0));
        Assert.That(coordinator.TryGetLayoutPlacementForOwner(selectedClose!, null,
            out LayoutBox selectedCloseBox, out LogicalBounds selectedCloseClip), Is.True);
        LogicalBounds selectedCloseBounds = selectedCloseBox.BorderBox;
        LogicalBounds selectedCloseVisible = selectedCloseBounds.Intersect(selectedCloseClip);
        Assert.That(selectedCloseVisible.Width, Is.LessThan(selectedCloseBounds.Width - 1),
            "The selected close button itself must be clipped by the live header viewport.");

        RgbColor pagePixelColour = new(pageColour.R, pageColour.G, pageColour.B);
        RgbColor borderPixelColour = new(borderColour.R, borderColour.G, borderColour.B);
        AssertTabSeamPixels(fixture, pageBounds, selectedHeaderVisible,
            selectedCloseVisible.Width > 0 ? selectedCloseVisible : null,
            borderPixelColour, pagePixelColour, renderer);

        Button selectedCloseButton = selectedClose!;
        tabs.ShowCloseButtons = false;
        fixture.PaintAndDrainAccessibility();
        Assert.That(tabs.TryGetSelectedHeaderParts(out selectedPage, out selectedHeader, out selectedClose), Is.True);
        Assert.That(selectedClose, Is.Null, "The selected page must report no close part when close buttons are hidden.");
        Assert.That(coordinator.TryGetDisplayPlacement(selectedCloseButton, out _, out _), Is.False,
            "A hidden close button must have no visible placement.");
        Assert.That(coordinator.TryGetDisplayPlacement(pageWrapper, out pageBounds, out _), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(selectedHeader!, out selectedHeaderBounds,
            out selectedHeaderClip), Is.True);
        selectedHeaderVisible = selectedHeaderBounds.Intersect(selectedHeaderClip);
        AssertTabSeamPixels(fixture, pageBounds, selectedHeaderVisible, null,
            borderPixelColour, pagePixelColour, renderer + " hidden close");
    }

    public enum NativeTabOutlineTheme { GubbLight, GubbDark, WindowsXpBlue, Windows7 }

    [TestCase(false, NativeTabOutlineTheme.GubbLight, "GDI Light")]
    [TestCase(false, NativeTabOutlineTheme.GubbDark, "GDI Dark")]
    [TestCase(true, NativeTabOutlineTheme.GubbLight, "Vulkan Light")]
    [TestCase(true, NativeTabOutlineTheme.GubbDark, "Vulkan Dark")]
    [TestCase(false, NativeTabOutlineTheme.WindowsXpBlue, "GDI Windows XP Blue")]
    [TestCase(false, NativeTabOutlineTheme.Windows7, "GDI Windows 7")]
    [TestCase(true, NativeTabOutlineTheme.WindowsXpBlue, "Vulkan Windows XP Blue")]
    [TestCase(true, NativeTabOutlineTheme.Windows7, "Vulkan Windows 7")]
    [Platform("Win")]
    [Apartment(ApartmentState.STA)]
    [Explicit("Captures stock Win32 tab title and close outline pixels; run only in a selected native acceptance session.")]
    [Category("NativeRendering")]
    [NonParallelizable]
    public void NativeTabTitleAndCloseKeepTheStockOutlineContinuousAcrossHoverAndSelection(
        bool useVulkanRendering, NativeTabOutlineTheme theme, string label)
    {
        (StyleSheet Sheet, RgbColor HoverTop, RgbColor PressTop, RgbColor? PressFace,
            RgbColor SelectedRim, RgbColor? FocusBorder, RgbColor CloseHover, RgbColor ClosePress) themeFacts = theme switch
        {
            NativeTabOutlineTheme.GubbLight => (SuppliedThemes.GubbLight, new(97, 156, 232), new(37, 99, 235),
                null, new(255, 191, 77), null, new(196, 43, 28), new(142, 28, 19)),
            NativeTabOutlineTheme.GubbDark => (SuppliedThemes.GubbDark, new(120, 148, 165), new(183, 123, 92),
                null, new(197, 137, 102), null, new(196, 43, 28), new(142, 28, 19)),
            NativeTabOutlineTheme.WindowsXpBlue => (SuppliedThemes.WindowsXpBlue, new(255, 189, 105), new(49, 106, 197),
                new(245, 217, 152), new(172, 168, 153), new(229, 151, 0), new(200, 66, 58), new(146, 90, 94)),
            NativeTabOutlineTheme.Windows7 => (SuppliedThemes.Windows7, new(126, 180, 234), new(0, 103, 192),
                new(205, 230, 247), new(174, 186, 197), new(51, 153, 255), new(232, 17, 35), new(197, 15, 31)),
            _ => throw new ArgumentOutOfRangeException(nameof(theme))
        };
        using var fixture = new Win32NativeMessageFixture(
            $"native tab outline {label}", useGdiRendering: !useVulkanRendering,
            useVulkanRendering: useVulkanRendering, frameMode: UiFrameMode.Native);
        fixture.Root.SetThemeStyleSheets([themeFacts.Sheet]);

        var earlierPage = new UiElement { Tag = "div", Id = "earlier-tab-page" };
        var targetPage = new UiElement { Tag = "div", Id = "target-tab-page" };
        var pageEditor = new TextBox();
        pageEditor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        targetPage.AddChild(pageEditor);
        var tabs = new TabView([("Earlier tab", earlierPage), ("Current tab", targetPage)])
        {
            ShowCloseButtons = true
        };
        tabs.PageCloseRequested += (_, args) => tabs.RemovePage(args.Page);
        tabs.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(360));
        tabs.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(250));
        tabs.LocalStyle.Set(LayoutProperties.MarginLeft, 0.25);
        fixture.Root.AddChild(tabs);
        fixture.PaintAndDrainAccessibility();
        ActivateNativeFixtureWindow(fixture, label);

        ControlCoordinator coordinator = fixture.Window.Coordinator!;
        Assert.That(coordinator.TryGetDisplayBounds(tabs, out LogicalBounds tabBounds), Is.True);
        Assert.That(tabBounds.X - Math.Floor(tabBounds.X), Is.EqualTo(0.25).Within(0.01),
            $"{label}: the tab strip starts at a fractional logical position.");
        Button targetHeader = tabs.Headers[1];
        Button targetClose = tabs.TestingCloseButton(1);

        MoveNativePointer(fixture, targetHeader);
        nint titlePoint = fixture.ContentPoint(targetHeader);
        SendMouse(fixture, WmMouseMove, 0, titlePoint);
        fixture.PaintAndDrainAccessibility();
        Assert.That(targetHeader.IsHovered, Is.True, $"{label}: the inactive title hover state is active.");
        AssertTabTitleCloseTopEdge(fixture, targetHeader, targetClose,
            themeFacts.HoverTop, label + " title hover", checkInactiveBottomEdge: true);

        SendMouse(fixture, WmLeftButtonDown, MkLeftButton, titlePoint);
        fixture.PaintAndDrainAccessibility();
        Assert.That(targetHeader.IsPressed, Is.True, $"{label}: the title press state is active.");
        if (themeFacts.FocusBorder is not null)
            Assert.That(targetHeader.IsFocused, Is.True, $"{label}: pressing the legacy title gives it keyboard focus.");
        AssertTabTitleCloseTopEdge(fixture, targetHeader, targetClose,
            themeFacts.FocusBorder ?? themeFacts.PressTop, label + " title press",
            checkInteriorJoin: true, interiorFace: themeFacts.PressFace);
        SendMouse(fixture, WmLeftButtonUp, 0, titlePoint);
        fixture.PaintAndDrainAccessibility();
        Assert.That(GetCapture(), Is.EqualTo(IntPtr.Zero), $"{label}: title release ends native capture.");
        Assert.That(tabs.SelectedIndex, Is.EqualTo(1), $"{label}: releasing the title selects its page.");

        MoveNativePointer(fixture, pageEditor);
        SendMouse(fixture, WmMouseMove, 0, fixture.ContentPoint(pageEditor));
        fixture.PaintAndDrainAccessibility();
        Assert.That(fixture.Window.TryFocus(pageEditor), Is.True, $"{label}: the page editor can receive focus.");
        fixture.PaintAndDrainAccessibility();
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(pageEditor));
        Assert.That(targetHeader.IsHovered, Is.False, $"{label}: focus is in the page after leaving the title.");
        AssertTabTitleCloseTopEdge(fixture, targetHeader, targetClose,
            themeFacts.SelectedRim, label + " selected page focus");

        fixture.Window.HandleInput(controls => controls.SetShowFocusCues(true));
        Assert.That(fixture.Window.TryFocus(targetHeader), Is.True,
            $"{label}: the selected title can receive keyboard focus.");
        fixture.PaintAndDrainAccessibility();
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(targetHeader));
        if (themeFacts.FocusBorder is { } focusedBorder)
        {
            AssertTabTitleCloseTopEdge(fixture, targetHeader, targetClose, focusedBorder,
                label + " focused title and close");
        }
        else
        {
            RgbColor focusColour = theme == NativeTabOutlineTheme.GubbDark
                ? new(240, 198, 170)
                : new(29, 78, 216);
            AssertGubbFocusedTabPixelPair(fixture, targetHeader, targetClose, focusColour, label);
        }

        MoveNativePointer(fixture, pageEditor);
        SendMouse(fixture, WmMouseMove, 0, fixture.ContentPoint(pageEditor));
        fixture.PaintAndDrainAccessibility();
        Assert.That(fixture.Window.TryFocus(pageEditor), Is.True,
            $"{label}: focus returns to page content before close feedback is checked.");
        fixture.PaintAndDrainAccessibility();
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(pageEditor));

        MoveNativePointer(fixture, targetClose);
        nint closePoint = fixture.ContentPoint(targetClose);
        SendMouse(fixture, WmMouseMove, 0, closePoint);
        fixture.PaintAndDrainAccessibility();
        Assert.That(targetClose.IsHovered, Is.True, $"{label}: close hover is visible.");
        Assert.That(tabs.SelectedIndex, Is.EqualTo(1), $"{label}: hovering close preserves selection.");
        AssertTabTitleCloseTopEdge(fixture, targetHeader, targetClose,
            themeFacts.SelectedRim, label + " close hover", closeFace: themeFacts.CloseHover);

        SendMouse(fixture, WmLeftButtonDown, MkLeftButton, closePoint);
        fixture.PaintAndDrainAccessibility();
        Assert.That(targetClose.IsPressed, Is.True, $"{label}: close press is visible.");
        Assert.That(tabs.SelectedIndex, Is.EqualTo(1), $"{label}: pressing close preserves the selected rim.");
        if (themeFacts.FocusBorder is { } closeFocusBorder)
            Assert.That(targetClose.IsFocused, Is.True,
                $"{label}: pressing the close part gives it independent keyboard focus.");
        AssertTabTitleCloseTopEdge(fixture, targetHeader, targetClose,
            themeFacts.SelectedRim, label + " close press", closeFace: themeFacts.ClosePress,
            closeTopEdgeColour: themeFacts.FocusBorder);
        nint outsidePoint = fixture.ContentPoint(8, 320);
        SendMouse(fixture, WmMouseMove, MkLeftButton, outsidePoint);
        SendMouse(fixture, WmLeftButtonUp, 0, outsidePoint);
        fixture.PaintAndDrainAccessibility();
        Assert.That(GetCapture(), Is.EqualTo(IntPtr.Zero), $"{label}: close release ends native capture.");
        Assert.That(tabs.PageCount, Is.EqualTo(2), $"{label}: outside release does not remove a page.");

        Assert.That(coordinator.TryGetDisplayBounds(targetHeader, out LogicalBounds beforeEarlierClose), Is.True);
        Button earlierClose = tabs.TestingCloseButton(0);
        MoveNativePointer(fixture, earlierClose);
        nint earlierClosePoint = fixture.ContentPoint(earlierClose);
        SendMouse(fixture, WmMouseMove, 0, earlierClosePoint);
        fixture.PaintAndDrainAccessibility();
        Assert.That(earlierClose.IsHovered, Is.True, $"{label}: earlier close is hovered.");
        SendMouse(fixture, WmLeftButtonDown, MkLeftButton, earlierClosePoint);
        fixture.PaintAndDrainAccessibility();
        Assert.That(earlierClose.IsPressed, Is.True, $"{label}: earlier close press is visible.");
        SendMouse(fixture, WmLeftButtonUp, 0, earlierClosePoint);
        fixture.PaintAndDrainAccessibility();
        Assert.That(GetCapture(), Is.EqualTo(IntPtr.Zero), $"{label}: earlier close release ends capture.");
        Assert.That(tabs.PageCount, Is.EqualTo(1), $"{label}: close event removes the earlier page.");
        Assert.That(tabs.SelectedIndex, Is.Zero, $"{label}: the target remains selected after earlier close.");
        Assert.That(tabs.Headers[0], Is.SameAs(targetHeader));
        Assert.That(coordinator.TryGetDisplayBounds(targetHeader, out LogicalBounds afterEarlierClose), Is.True);
        Assert.That(afterEarlierClose.X, Is.LessThan(beforeEarlierClose.X),
            $"{label}: closing the earlier page shifts the target title left.");
        MoveNativePointer(fixture, pageEditor);
        SendMouse(fixture, WmMouseMove, 0, fixture.ContentPoint(pageEditor));
        fixture.PaintAndDrainAccessibility();
        Assert.That(fixture.Window.TryFocus(pageEditor), Is.True,
            $"{label}: focus returns to the selected page after removal.");
        fixture.PaintAndDrainAccessibility();
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(pageEditor));
        Assert.That(targetHeader.TryGetEffectiveStyle(LayoutProperties.BorderTopColor,
            out EffectiveStyle<RgbaColor?> shiftedTitleTop), Is.True,
            $"{label}: the shifted title has a resolved top border.");
        RgbColor rim = themeFacts.SelectedRim;
        Assert.That(shiftedTitleTop.Value, Is.EqualTo(new RgbaColor(rim.R, rim.G, rim.B, 255)),
            $"{label}: the shifted title's resolved selected rim is still correct before pixel capture.");
        AssertTabTitleCloseTopEdge(fixture, targetHeader, targetClose,
            themeFacts.SelectedRim, label + " shifted selected title");

        Assert.That(coordinator.TryGetDisplayBounds(targetClose, out LogicalBounds oldCloseBounds), Is.True);
        tabs.ShowCloseButtons = false;
        fixture.PaintAndDrainAccessibility();
        Assert.That(coordinator.TryGetDisplayPlacement(targetClose, out _, out _), Is.False,
            $"{label}: a hidden close button has no display placement.");
        Assert.That(coordinator.TryGetDisplayBounds(targetHeader, out LogicalBounds remainingBounds), Is.True);
        Assert.That(targetHeader.TryGetEffectiveStyle(LayoutProperties.BorderRightColor,
            out EffectiveStyle<RgbaColor?> remainingBorder), Is.True);
        Assert.That(remainingBorder.Value, Is.Not.Null);
        RgbaColor expectedRightEdge = remainingBorder.Value
            ?? throw new InvalidOperationException($"{label}: selected title border colour is null.");
        UiGeometrySnapshot hiddenGeometry = fixture.Window.CachedTestingGeometry
            ?? throw new InvalidOperationException($"{label}: no geometry after hiding close.");
        var hiddenCapture = CaptureTabWitness(fixture, hiddenGeometry,
            oldCloseBounds.X + oldCloseBounds.Width / 2, oldCloseBounds.Y,
            pixel => ColourDistance(pixel, themeFacts.SelectedRim) > 12,
            $"a pixel other than the selected rim {themeFacts.SelectedRim}", label + " hidden close witness");
        double outerEdgeX = remainingBounds.Right - 1 / hiddenGeometry.Public.Scale;
        double outerEdgeY = remainingBounds.Y + remainingBounds.Height / 2;
        RgbColor outerEdge = ReadScreenshotPixel(fixture, hiddenGeometry, hiddenCapture.Screenshot,
            hiddenCapture.Frame, outerEdgeX, outerEdgeY);
        Assert.That(ColourDistance(outerEdge,
            new RgbColor(expectedRightEdge.R, expectedRightEdge.G, expectedRightEdge.B)), Is.LessThanOrEqualTo(48),
            $"{label}: exposed title edge at ({outerEdgeX:F2}, {outerEdgeY:F2}) remained {outerEdge}; " +
            $"expected {expectedRightEdge} in the same frame as the hidden-close witness.");
    }

    private static void AssertGubbFocusedTabPixelPair(Win32NativeMessageFixture fixture,
        Button header, Button closeButton, RgbColor expected, string label)
    {
        ControlCoordinator coordinator = fixture.Window.Coordinator!;
        Assert.That(coordinator.TryGetDisplayBounds(header, out LogicalBounds titleBounds), Is.True);
        Assert.That(coordinator.TryGetDisplayBounds(closeButton, out LogicalBounds closeBounds), Is.True);
        UiGeometrySnapshot geometry = fixture.Window.CachedTestingGeometry
            ?? throw new InvalidOperationException($"{label}: keyboard focus has no completed geometry.");
        double inset = 1 / geometry.Public.Scale;
        double leftX = titleBounds.Right - inset;
        double rightX = closeBounds.X + inset;
        double y = titleBounds.Y + inset;
        var capture = CaptureTabWitness(fixture, geometry, leftX, y,
            pixel => ColourDistance(pixel, expected) <= 12,
            $"inset focus colour {expected}", label + " joined keyboard focus");
        RgbColor titlePixel = ReadScreenshotPixel(fixture, geometry, capture.Screenshot, capture.Frame, leftX, y);
        RgbColor closePixel = ReadScreenshotPixel(fixture, geometry, capture.Screenshot, capture.Frame, rightX, y);
        Assert.That(ColourDistance(titlePixel, expected), Is.LessThanOrEqualTo(12),
            $"{label}: the inset title-side focus pixel is {titlePixel}.");
        Assert.That(ColourDistance(closePixel, expected), Is.LessThanOrEqualTo(12),
            $"{label}: the inset close-side focus pixel is {closePixel}.");
    }

    private static void ActivateNativeFixtureWindow(Win32NativeMessageFixture fixture, string label)
    {
        uint processId = (uint)Environment.ProcessId;
        _ = Win32TestDesktop.TryActivate(fixture.Handle, processId);
        fixture.PaintAndDrainAccessibility();
        if (Win32TestDesktop.IsForeground(fixture.Handle, processId)) return;

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        TestingObservation observation = fixture.Window.ObserveForTesting("native-fixture",
            new TestingRequest(null), deadline.Token);
        Assert.That(observation.Status, Is.EqualTo("ok"),
            $"{label}: the native fixture window is ready before caption activation.");
        Assert.That(observation.Window, Is.Not.Null,
            $"{label}: the native fixture window publishes an authenticated observation.");
        TestingWindow current = observation.Window!;
        Assert.That(current.Handle, Is.EqualTo(fixture.Handle.ToInt64()),
            $"{label}: the observed HWND is the fixture window.");
        Assert.That(current.Host, Is.EqualTo("Win32"),
            $"{label}: the observed target is a Win32 window.");
        Assert.That(current.Frame, Is.EqualTo("native"),
            $"{label}: the observed target has the native caption required for guarded activation.");
        Assert.That(current.InputBlocked, Is.False,
            $"{label}: the target and foreground do not have blocked input.");

        int insertionAttempts = 0;
        int acceptedInsertions = 0;
        bool inserted = Win32TestDesktop.TryClickCaptionToActivate(fixture.Handle, processId, current,
            deadline.Token.ThrowIfCancellationRequested,
            (attempted, accepted) =>
            {
                insertionAttempts += attempted;
                acceptedInsertions += accepted;
            });
        if (inserted)
        {
            Assert.That(insertionAttempts, Is.EqualTo(2),
                $"{label}: caption activation inserts one mouse down/up pair.");
            Assert.That(acceptedInsertions, Is.EqualTo(2),
                $"{label}: Windows accepts both caption activation events.");
        }
        else
        {
            Assert.That(insertionAttempts, Is.Zero);
            Assert.That(acceptedInsertions, Is.Zero);
            Assert.That(Win32TestDesktop.IsForeground(fixture.Handle, processId), Is.True,
                $"{label}: a skipped caption click means the exact target became foreground.");
        }

        while (true)
        {
            deadline.Token.ThrowIfCancellationRequested();
            fixture.PaintAndDrainAccessibility();
            if (Win32TestDesktop.IsForeground(fixture.Handle, processId) &&
                Win32TestDesktop.IsCaptionActivationComplete(fixture.Handle, processId))
                return;
            Thread.Sleep(10);
        }
    }

    private static void AssertTabTitleCloseTopEdge(Win32NativeMessageFixture fixture, Button header,
        Button closeButton, RgbColor expected, string label, bool checkInactiveBottomEdge = false,
        RgbColor? closeFace = null, bool checkInteriorJoin = false, RgbColor? closeTopEdgeColour = null,
        RgbColor? interiorFace = null)
    {
        ControlCoordinator coordinator = fixture.Window.Coordinator!;
        Assert.That(coordinator.TryGetLayoutPlacementForOwner(header, null,
            out LayoutBox headerBox, out LogicalBounds headerClip), Is.True,
            $"{label}: title geometry is current.");
        Assert.That(coordinator.TryGetLayoutPlacementForOwner(closeButton, null,
            out LayoutBox closeBox, out LogicalBounds closeClip), Is.True,
            $"{label}: close geometry is current.");
        LogicalBounds visibleHeader = headerBox.BorderBox.Intersect(headerClip);
        LogicalBounds visibleClose = closeBox.BorderBox.Intersect(closeClip);
        Assert.That(visibleHeader.Width, Is.GreaterThan(0), $"{label}: title is visible.");
        Assert.That(visibleClose.Width, Is.GreaterThan(0), $"{label}: close is visible.");
        UiGeometrySnapshot geometry = fixture.Window.CachedTestingGeometry
            ?? throw new InvalidOperationException($"{label}: no completed window geometry.");
        Assert.That(Math.Abs(visibleHeader.Right - visibleClose.X),
            Is.LessThanOrEqualTo(1 / geometry.Public.Scale), $"{label}: title and close meet without a layout gap.");
        double seamX = (visibleHeader.Right + visibleClose.X) / 2;
        double witnessX = closeFace is null ? visibleHeader.X + visibleHeader.Width / 2 : visibleClose.X + 5;
        double witnessY = closeFace is null ? visibleHeader.Y : visibleClose.Y + visibleClose.Height / 2;
        RgbColor expectedWitness = closeFace ?? expected;
        var capture = CaptureTabWitness(fixture, geometry, witnessX, witnessY,
            pixel => ColourDistance(pixel, expectedWitness) <= 12,
            $"{expectedWitness} within 12 RGB steps", label);
        for (int pixelOffset = -3; pixelOffset <= 3; pixelOffset++)
        {
            double x = seamX + pixelOffset / geometry.Public.Scale;
            RgbColor actual = ReadScreenshotPixel(fixture, geometry, capture.Screenshot, capture.Frame,
                x, visibleHeader.Y);
            RgbColor expectedEdge = closeTopEdgeColour is { } closeEdge && x >= visibleClose.X
                ? closeEdge : expected;
            int expectedEdgeDistance = ColourDistance(actual, expectedEdge);
            if (pixelOffset == 0 && closeTopEdgeColour is { } boundaryCloseEdge)
            {
                int boundaryHeaderDistance = ColourDistance(actual, expected);
                int boundaryCloseDistance = ColourDistance(actual, boundaryCloseEdge);
                Assert.That(Math.Min(boundaryHeaderDistance, boundaryCloseDistance), Is.LessThanOrEqualTo(48),
                    $"{label}: shared top-edge pixel is {actual}; expected either {expected} or {boundaryCloseEdge}.");
            }
            else
            {
                Assert.That(expectedEdgeDistance, Is.LessThanOrEqualTo(48),
                    $"{label}: top-edge seam pixel {pixelOffset} is {actual}, expected {expectedEdge}.");
            }

            if (checkInactiveBottomEdge)
            {
                double bottomY = visibleHeader.Bottom - 1 / geometry.Public.Scale;
                RgbColor bottomPixel = ReadScreenshotPixel(fixture, geometry, capture.Screenshot, capture.Frame,
                    seamX + pixelOffset / geometry.Public.Scale, bottomY);
                Assert.That(ColourDistance(bottomPixel, expected), Is.LessThanOrEqualTo(48),
                    $"{label}: bottom-edge seam pixel {pixelOffset} is {bottomPixel}, expected {expected}.");
            }
        }

        if (checkInteriorJoin)
        {
            double interiorY = visibleHeader.Y + visibleHeader.Height / 2;
            RgbColor titleInterior = ReadScreenshotPixel(fixture, geometry, capture.Screenshot, capture.Frame,
                seamX - 2 / geometry.Public.Scale, interiorY);
            RgbColor closeInterior = ReadScreenshotPixel(fixture, geometry, capture.Screenshot, capture.Frame,
                seamX + 2 / geometry.Public.Scale, interiorY);
            Assert.That(ColourDistance(titleInterior, closeInterior), Is.LessThanOrEqualTo(24),
                $"{label}: held title and close interiors stay joined at the shared edge ({titleInterior}, {closeInterior}).");
            if (interiorFace is { } expectedFace)
            {
                Assert.That(ColourDistance(titleInterior, expectedFace), Is.LessThanOrEqualTo(24),
                    $"{label}: the title retains its independently expected held face {expectedFace}.");
                Assert.That(ColourDistance(closeInterior, expectedFace), Is.LessThanOrEqualTo(24),
                    $"{label}: the close retains its independently expected held face {expectedFace}.");
            }
        }
    }

    private static (GubbTestScreenshot Screenshot, NativeMethods.Rect Frame) CaptureTabWitness(
        Win32NativeMessageFixture fixture, UiGeometrySnapshot geometry, double x, double y,
        Func<RgbColor, bool> matches, string expected, string label)
    {
        NativeMethods.Rect frame = default;
        GubbTestScreenshot? screenshot = null;
        RgbColor actual = default;
        var wait = Stopwatch.StartNew();
        while (wait.Elapsed < TimeSpan.FromSeconds(1))
        {
            frame = ReadVisibleDwmFrame(fixture.Handle);
            screenshot = Win32TestDesktop.CaptureScreenshot(fixture.Handle,
                (uint)Environment.ProcessId, checked((int)geometry.PixelWidth),
                checked((int)geometry.PixelHeight), geometry.Public.Scale);
            Assert.That(ReadVisibleDwmFrame(fixture.Handle), Is.EqualTo(frame));
            actual = ReadScreenshotPixel(fixture, geometry, screenshot, frame, x, y);
            if (matches(actual)) return (screenshot, frame);

            fixture.DrainNativeEventsAndPostedCallbacks();
            System.Threading.Thread.Sleep(20);
        }
        Assert.Fail($"{label}: witness at ({x:F2}, {y:F2}) remained {actual}; expected {expected} within one second.");
        return (screenshot!, frame);
    }

    private static void MoveNativePointer(Win32NativeMessageFixture fixture, Control control)
    {
        ControlCoordinator coordinator = fixture.Window.Coordinator!;
        Assert.That(coordinator.TryGetDisplayBounds(control, out LogicalBounds bounds), Is.True,
            "The native pointer target has current display bounds.");
        UiGeometrySnapshot geometry = fixture.Window.CachedTestingGeometry
            ?? throw new InvalidOperationException("The native pointer target has no current window geometry.");
        (double originX, double originY) = fixture.Window.ContentSurfaceOrigin(geometry);
        var clientPoint = new NativeMethods.Point
        {
            X = checked((int)Math.Round((bounds.X + bounds.Width / 2 + originX) * geometry.Public.Scale,
                MidpointRounding.AwayFromZero)),
            Y = checked((int)Math.Round((bounds.Y + bounds.Height / 2 + originY) * geometry.Public.Scale,
                MidpointRounding.AwayFromZero))
        };
        if (!ClientToScreen(fixture.Handle, ref clientPoint))
            throw new Win32Exception(Marshal.GetLastPInvokeError(),
                "ClientToScreen failed while placing the native test pointer.");

        Win32TestDesktop.MovePointer(fixture.Handle, (uint)Environment.ProcessId,
            new Win32TestDesktop.PixelPoint(clientPoint.X, clientPoint.Y));
    }

    private static UiElement FindTabPageWrapper(TabView tabs, UiElement page) =>
        UiNode.EnumerateAllElements(tabs).Single(element => element.Classes.Contains("gubb-tab-page-container") &&
            element.InternalChildren.Count == 1 && ReferenceEquals(element.InternalChildren[0], page));

    [Test]
    [Platform("Win")]
    [Apartment(ApartmentState.STA)]
    [Explicit("Exercises direct Vulkan frame submission on a real Win32 target; run only in a selected native acceptance session.")]
    [Category("NativeRendering")]
    [NonParallelizable]
    public void NativeVulkanDirectSessionDeclinesZeroExtentAndPropagatesDrawingFailure()
    {
        using var fixture = new Win32NativeMessageFixture("native direct Vulkan submission");
        UiNativeTarget target = fixture.Window.TestingNativeTarget
            ?? throw new InvalidOperationException("The window has no native Vulkan target.");
        UiGeometrySnapshot geometry = fixture.Window.CachedTestingGeometry
            ?? throw new InvalidOperationException("The window has no completed geometry.");
        using IUiDirectRenderSession session = VulkanHosting.CreateRendering().Factory.CreateDirect(target);

        var declinedDrawing = new DirectVulkanDrawing();
        Assert.That(session.Draw(declinedDrawing, geometry with { PixelWidth = 0 }, null), Is.False,
            "A zero-width Win32 target declines the frame without submitting it.");
        Assert.That(declinedDrawing.DrawCount, Is.EqualTo(1),
            "The direct drawing callback runs once even when Vulkan declines the zero-extent frame.");
        AssertRecordedFrameWasCleared(declinedDrawing);

        var drawingFailure = new InvalidOperationException("Direct Vulkan drawing failed.");
        var throwingDrawing = new DirectVulkanDrawing(drawingFailure);
        InvalidOperationException observedFailure = Assert.Throws<InvalidOperationException>(
            () => session.Draw(throwingDrawing, geometry, null))!;
        Assert.That(observedFailure, Is.SameAs(drawingFailure),
            "The direct drawing failure must propagate without replacement or retry.");
        Assert.That(throwingDrawing.DrawCount, Is.EqualTo(1));
        AssertRecordedFrameWasCleared(throwingDrawing);

        var submittedDrawing = new DirectVulkanDrawing();
        Assert.That(session.Draw(submittedDrawing, geometry, null), Is.True,
            "A valid target can submit a direct frame after the declined and throwing calls.");
        Assert.That(submittedDrawing.DrawCount, Is.EqualTo(1));
        AssertRecordedFrameWasCleared(submittedDrawing);

        UiRetirementResult retirement = session.Retire();
        Assert.That(retirement.State, Is.EqualTo(UiRetirementState.Retired),
            "The direct renderer must retire before the native window is disposed.");
        Assert.That(retirement.Error, Is.Null);
    }

    [Test]
    [Platform("Win")]
    [Apartment(ApartmentState.STA)]
    [Explicit("Exercises captured Vulkan frame submission on a real Win32 target; run only in a selected native acceptance session.")]
    [Category("NativeRendering")]
    [NonParallelizable]
    public void NativeVulkanCapturedSessionReusesMatchingContextsAndDropsFailedReplayState()
    {
        using var fixture = new Win32NativeMessageFixture("native captured Vulkan submission",
            frameMode: UiFrameMode.GubbDrawn);
        UiNativeTarget target = fixture.Window.TestingNativeTarget
            ?? throw new InvalidOperationException("The window has no native Vulkan target.");
        UiGeometrySnapshot geometry = fixture.Window.CachedTestingGeometry
            ?? throw new InvalidOperationException("The window has no completed geometry.");
        using IUiRenderSession session = VulkanHosting.CreateRendering().Factory.Create(
            target, EmptyUiContentBinding.Instance);

        using var firstFrame = new CapturedVulkanDrawing(new RgbColor(48, 112, 176));
        Assert.That(session.Draw(firstFrame, null, geometry, null), Is.True);
        VulkanDrawingContext firstContext = firstFrame.Context!;
        Assert.That(firstFrame.RecordedColour, Is.EqualTo(new RgbaColor(48, 112, 176, 255)));
        Assert.That(firstFrame.RecordedBounds.Width, Is.GreaterThan(0));

        using var equivalentFrame = new CapturedVulkanDrawing(new RgbColor(48, 112, 176));
        UiGeometrySnapshot equivalentGeometry = geometry with
        {
            Public = new WindowGeometry(geometry.Public.ContentBounds, geometry.Public.Scale)
        };
        Assert.That(session.Draw(equivalentFrame, null, equivalentGeometry, null), Is.True);
        Assert.That(equivalentFrame.Context, Is.SameAs(firstContext),
            "Equivalent geometry reuses the session-owned content context.");

        UiGeometrySnapshot changedScale = geometry with
        {
            Public = geometry.Public with { Scale = geometry.Public.Scale * 1.25 }
        };
        using var scaleFrame = new CapturedVulkanDrawing(new RgbColor(48, 112, 176));
        Assert.That(session.Draw(scaleFrame, null, changedScale, null), Is.True);
        Assert.That(scaleFrame.Context, Is.Not.SameAs(firstContext), "A scale change replaces the context.");

        LogicalBounds bounds = changedScale.Public.ContentBounds;
        var narrower = new LogicalBounds(bounds.X, bounds.Y, bounds.Width - 8, bounds.Height);
        UiGeometrySnapshot changedViewport = changedScale with
        {
            Public = changedScale.Public with { ContentBounds = narrower }
        };
        using var viewportFrame = new CapturedVulkanDrawing(new RgbColor(48, 112, 176));
        Assert.That(session.Draw(viewportFrame, null, changedViewport, null), Is.True);
        Assert.That(viewportFrame.Context, Is.Not.SameAs(scaleFrame.Context), "A viewport change replaces the context.");

        UiGeometrySnapshot changedOffset = changedViewport with
        {
            ContentOffsetX = geometry.ContentOffsetX + 3,
            ContentOffsetY = geometry.ContentOffsetY + 4
        };
        using var offsetFrame = new CapturedVulkanDrawing(new RgbColor(48, 112, 176));
        Assert.That(session.Draw(offsetFrame, null, changedOffset, null), Is.True);
        Assert.That(offsetFrame.Context, Is.Not.SameAs(viewportFrame.Context), "An offset change replaces the context.");
        Assert.That(offsetFrame.RecordedBounds.X, Is.Not.EqualTo(viewportFrame.RecordedBounds.X));
        Assert.That(offsetFrame.RecordedBounds.Y, Is.Not.EqualTo(viewportFrame.RecordedBounds.Y));

        var replayFailure = new InvalidOperationException("Captured Vulkan drawing failed.");
        using var throwingFrame = new CapturedVulkanDrawing(new RgbColor(48, 112, 176), replayFailure);
        InvalidOperationException capturedFailure = Assert.Throws<InvalidOperationException>(
            () => session.Draw(throwingFrame, null, changedOffset, null))!;
        Assert.That(capturedFailure, Is.SameAs(replayFailure));
        Assert.That(throwingFrame.OperationsView, Is.Empty, "Recorded operations clear after failed replay.");

        using var recoveredFrame = new CapturedVulkanDrawing(new RgbColor(80, 152, 216));
        Assert.That(session.Draw(recoveredFrame, null, changedOffset, null), Is.True);
        Assert.That(recoveredFrame.Context, Is.Not.SameAs(offsetFrame.Context),
            "A failed replay drops its contexts before the next frame.");
        Assert.That(recoveredFrame.RecordedColour, Is.EqualTo(new RgbaColor(80, 152, 216, 255)));

        UiRetirementResult retirement = session.Retire();
        Assert.That(retirement.State, Is.EqualTo(UiRetirementState.Retired));
        Assert.That(retirement.Error, Is.Null);
        Assert.Throws<InvalidOperationException>(() => recoveredFrame.Context!.BeginControl(geometry.DrawingContentBounds),
            "Retirement disposes the retained context.");
    }

    private sealed class DirectVulkanDrawing(Exception? failure = null) : IUiDirectDrawing
    {
        internal int DrawCount { get; private set; }
        internal IControlDrawingContext? Context { get; private set; }
        internal IReadOnlyList<VulkanDrawOperation>? OperationsView { get; private set; }

        public void Draw(IControlDrawingContext drawing, LogicalBounds viewport)
        {
            DrawCount++;
            Context = drawing;
            using (drawing.BeginControl(viewport))
            {
                drawing.FillRectangle(new LogicalBounds(8, 8, 24, 24), new RgbColor(32, 144, 208));
            }

            var context = (VulkanDrawingContext)drawing;
            IReadOnlyList<VulkanDrawOperation> operations = context.Operations;
            OperationsView = operations;
            Assert.That(operations.Fills().Any(fill => fill.Colour == new RgbaColor(32, 144, 208, 255)), Is.True,
                "The callback's live view contains the fill recorded for this frame.");
            if (failure is not null) throw failure;
        }
    }

    private sealed class CapturedVulkanDrawing(RgbColor colour, Exception? failure = null) : ICapturedDrawingFrame
    {
        internal VulkanDrawingContext? Context { get; private set; }
        internal IReadOnlyList<VulkanDrawOperation>? OperationsView { get; private set; }
        internal PixelBounds RecordedBounds { get; private set; }
        internal RgbaColor RecordedColour { get; private set; }

        public void Draw(IControlDrawingContext drawing, LogicalBounds viewport)
        {
            Context = (VulkanDrawingContext)drawing;
            using (drawing.BeginControl(viewport))
                drawing.FillRectangle(new LogicalBounds(0, 0, 16, 16), colour);

            OperationsView = Context.Operations;
            VulkanDrawOperation fill = OperationsView[^1];
            Assert.That(fill.Kind, Is.EqualTo(VulkanDrawKind.Fill));
            RecordedBounds = fill.Bounds;
            RecordedColour = fill.Colour;
            if (failure is not null)
                throw failure;
        }

        public void Dispose() { }
    }

    private static void AssertRecordedFrameWasCleared(DirectVulkanDrawing drawing)
    {
        Assert.Throws<InvalidOperationException>(() => drawing.Context!.BeginControl(new LogicalBounds(0, 0, 1, 1)),
            "A direct callback cannot draw into the session after its paint has finished.");
        Assert.That(drawing.OperationsView, Is.Not.Null);
        Assert.That(drawing.OperationsView, Is.Empty,
            "The session clears its live command list on every draw exit.");
    }

    private static void AssertTabSeamPixels(Win32NativeMessageFixture fixture, LogicalBounds pageBounds,
        LogicalBounds visibleHeader, LogicalBounds? visibleClose,
        RgbColor expectedBorder, RgbColor expectedPage, string label)
    {
        double openingRight = visibleClose is { } close ? Math.Max(visibleHeader.Right, close.Right) : visibleHeader.Right;
        double openingSampleX = visibleHeader.X + visibleHeader.Width / 2;
        double borderSampleY = pageBounds.Y + 2;
        double minimumBorderX = openingRight + 8;
        double maximumBorderX = pageBounds.Right - 12 - 1;
        Assert.That(maximumBorderX, Is.GreaterThan(minimumBorderX),
            $"{label}: the measured page must leave a straight border segment beyond the selected opening and rounded corner.");
        double intactBorderX = (minimumBorderX + maximumBorderX) / 2;
        Assert.That(openingSampleX, Is.GreaterThan(pageBounds.X + 12));
        Assert.That(openingSampleX, Is.LessThan(openingRight));
        Assert.That(intactBorderX, Is.GreaterThan(minimumBorderX),
            $"{label}: the border sample must be beyond the selected title/close opening.");
        Assert.That(intactBorderX, Is.LessThan(maximumBorderX),
            $"{label}: the border sample must stay inside the rounded corner's straight segment.");

        UiGeometrySnapshot geometry = fixture.Window.CachedTestingGeometry
            ?? throw new InvalidOperationException("The tab seam has no completed window geometry.");
        var capture = CaptureTabWitness(fixture, geometry, openingSampleX, borderSampleY,
            pixel => ColourDistance(pixel, expectedPage) <= 48,
            $"opaque page fill {expectedPage} within 48 RGB steps", label + " opening pixel");

        RgbColor openingPixel = ReadScreenshotPixel(fixture, geometry, capture.Screenshot, capture.Frame,
            openingSampleX, borderSampleY);
        RgbColor intactBorderPixel = ReadScreenshotPixel(fixture, geometry, capture.Screenshot, capture.Frame,
            intactBorderX, borderSampleY);
        Assert.That(ColourDistance(openingPixel, expectedPage), Is.LessThanOrEqualTo(48),
            $"{label}: the opening pixel {openingPixel} must be within 48 RGB steps of the opaque page fill {expectedPage}.");
        Assert.That(ColourDistance(intactBorderPixel, expectedBorder), Is.LessThanOrEqualTo(48),
            $"{label}: the intact border pixel {intactBorderPixel} must be within 48 RGB steps of the authored border {expectedBorder}.");
    }

    private static RgbColor ReadScreenshotPixel(Win32NativeMessageFixture fixture, UiGeometrySnapshot geometry,
        GubbTestScreenshot screenshot, NativeMethods.Rect frame, double contentX, double contentY)
    {
        (double originX, double originY) = fixture.Window.ContentSurfaceOrigin(geometry);
        var point = new NativeMethods.Point
        {
            X = checked((int)Math.Round((contentX + originX) * geometry.Public.Scale, MidpointRounding.AwayFromZero)),
            Y = checked((int)Math.Round((contentY + originY) * geometry.Public.Scale, MidpointRounding.AwayFromZero))
        };
        if (!ClientToScreen(fixture.Handle, ref point))
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "ClientToScreen failed while mapping a tab seam pixel.");
        int x = point.X - frame.Left;
        int y = point.Y - frame.Top;
        if ((uint)x >= (uint)screenshot.Width || (uint)y >= (uint)screenshot.Height)
            throw new InvalidOperationException("A measured tab seam pixel lies outside the captured DWM frame.");
        int offset = checked((y * screenshot.Width + x) * 4);
        return new RgbColor(screenshot.Pixels[offset + 2], screenshot.Pixels[offset + 1], screenshot.Pixels[offset]);
    }

    private static NativeMethods.Rect ReadVisibleDwmFrame(nint window)
    {
        const int dwmExtendedFrameBounds = 9;
        var frame = new NativeMethods.Rect();
        int result = DwmGetWindowAttribute(window, dwmExtendedFrameBounds, out frame, Marshal.SizeOf<NativeMethods.Rect>());
        if (result < 0) throw new Win32Exception(result, "DwmGetWindowAttribute failed while mapping the captured frame.");
        return frame;
    }

    private static int ColourDistance(RgbColor actual, RgbColor expected) =>
        Math.Abs(actual.R - expected.R) + Math.Abs(actual.G - expected.G) + Math.Abs(actual.B - expected.B);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(nint window, ref NativeMethods.Point point);

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmGetWindowAttribute(nint window, int attribute, out NativeMethods.Rect value, int size);

    [Test]
    [Platform("Win")]
    [Apartment(ApartmentState.STA)]
    [Explicit("Opens a real Win32 window; run only in a selected native acceptance session.")]
    [Category("NativeInput")]
    [NonParallelizable]
    public void NativeFileBrowserEnterRefusalKeepsTheSelectedRowAndAllowsTheFormDefault()
    {
        string directory = Directory.CreateTempSubdirectory("gubb-file-browser-enter-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(directory, "sample.txt"), "file");
            using var fixture = new Win32NativeMessageFixture("native file browser Enter refusal", useGdiRendering: true);
            var browser = new RefusingFileBrowser(directory);
            browser.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(410));
            browser.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(280));
            Button defaultButton = CreateNativeMessageButton("Default action");
            fixture.Root.AddChild(browser);
            fixture.Root.AddChild(defaultButton);
            fixture.Paint();

            bool hasFileRow = false;
            var wait = Stopwatch.StartNew();
            while (!hasFileRow && wait.Elapsed < TimeSpan.FromSeconds(5))
            {
                fixture.PaintAndDrainAccessibility();
                hasFileRow = browser.CurrentRows.Any(row => !row.Entry.IsDirectory && row.Entry.Name == "sample.txt");
                if (!hasFileRow) Thread.Sleep(10);
            }
            Assert.That(hasFileRow, Is.True, "The ordinary mounted browser must publish the file from its directory scan.");

            ListBox list = UiNode.EnumerateAllElements(browser).OfType<ListBox>().Single();
            var fileRow = browser.CurrentRows.Single(row => !row.Entry.IsDirectory && row.Entry.Name == "sample.txt");
            Assert.That(list.TryGetAccessibilityRow(fileRow.Row, out Button fileButton), Is.True,
                "The file must have its real visible ListBox row button.");
            Assert.That(fixture.Window.Coordinator!.TryGetDisplayBounds(fileButton, out LogicalBounds rowBounds), Is.True);
            Assert.That(rowBounds.Width, Is.GreaterThan(0));
            Assert.That(rowBounds.Height, Is.GreaterThan(0));
            nint rowPoint = fixture.ContentPoint(fileButton);
            SendMouse(fixture, WmMouseMove, 0, rowPoint);
            SendMouse(fixture, WmLeftButtonDown, MkLeftButton, rowPoint);
            SendMouse(fixture, WmLeftButtonUp, 0, rowPoint);
            fixture.Window.ThrowIfCallbackFailed();
            Assert.That(GetFocus(), Is.EqualTo(fixture.Handle));
            Assert.That(GetCapture(), Is.EqualTo(IntPtr.Zero));
            Assert.That(fixture.Window.Coordinator.TestingFocusedControl, Is.SameAs(fileButton));
            Assert.That(list.SelectedItem, Is.SameAs(fileRow.Row));

            SendKey(fixture.Handle, WmKeyDown, VkReturn, KeyDownLParam);
            SendKey(fixture.Handle, WmKeyUp, VkReturn, KeyUpLParam);
            fixture.Window.ThrowIfCallbackFailed();
            Assert.That(browser.FileActivationCount, Is.EqualTo(1), "Enter must reach the real file activation owner once.");
            Assert.That(list.SelectedItem, Is.SameAs(fileRow.Row), "A declined file activation must retain its selected row.");
            Assert.That(browser.CurrentDirectory, Is.EqualTo(directory));
            Assert.That(list.TryGetAccessibilityRow(fileRow.Row, out Button stillCurrentFileButton), Is.True);
            Assert.That(stillCurrentFileButton, Is.SameAs(fileButton), "Declining Enter must retain the same live row button.");

            int defaultClicks = 0;
            defaultButton.Click += (_, _) => defaultClicks++;
            using IDisposable defaultRegistration = fixture.Window.RegisterDefaultButton(defaultButton);
            SendKey(fixture.Handle, WmKeyDown, VkReturn, KeyDownLParam);
            SendKey(fixture.Handle, WmKeyUp, VkReturn, KeyUpLParam);
            fixture.Window.ThrowIfCallbackFailed();
            Assert.That(browser.FileActivationCount, Is.EqualTo(2), "A fresh Enter must retry the same selected file exactly once.");
            Assert.That(defaultClicks, Is.EqualTo(1), "After the file owner declines Enter, the ordinary form default must run once.");
            Assert.That(list.SelectedItem, Is.SameAs(fileRow.Row));
            Assert.That(browser.CurrentDirectory, Is.EqualTo(directory));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    private static TextEditor CreateNativeAccessibilityEditor(string text)
    {
        var editor = new TextEditor { Text = text, WordWrap = true, ShowVerticalScrollBar = true };
        editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(230));
        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(88));
        return editor;
    }

    private static Win32AccessibilitySession EnableTextAccessibility(Win32NativeMessageFixture fixture,
        TextEditor editor, string name)
    {
        Win32Hosting.EnableAccessibility(fixture.Window, new Win32AccessibilityOptions
        {
            Names = new Dictionary<UiElement, string> { [editor] = name }
        });
        FieldInfo field = typeof(Win32NativeWindow).GetField("_accessibility", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("The actual native accessibility session field is unavailable.");
        return (Win32AccessibilitySession?)field.GetValue(fixture.NativeWindow)
            ?? throw new InvalidOperationException("Enabling accessibility did not install the window session.");
    }

    private static Win32AccessibilitySession EnableElementAccessibility(Win32NativeMessageFixture fixture,
        params (UiElement Element, string Name)[] namedElements)
    {
        Win32Hosting.EnableAccessibility(fixture.Window, new Win32AccessibilityOptions
        {
            Names = namedElements.ToDictionary(entry => entry.Element, entry => entry.Name)
        });
        FieldInfo field = typeof(Win32NativeWindow).GetField("_accessibility", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("The actual native accessibility session field is unavailable.");
        return (Win32AccessibilitySession?)field.GetValue(fixture.NativeWindow)
            ?? throw new InvalidOperationException("Enabling accessibility did not install the window session.");
    }

    private static void SetNativeAccessibilitySize(UiElement element, double width, double height, bool block = true)
    {
        if (block) element.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        element.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width));
        element.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height));
    }

    private static Win32AccessibilityElement AccessibilityElement(Win32AccessibilitySession session,
        string name, Win32AccessibleRole role)
    {
        Win32AccessibleNode node = session.Snapshot.Nodes.Values.Single(candidate =>
            candidate.Role == role && string.Equals(candidate.Name, name, StringComparison.Ordinal));
        return session.Element(node.Id);
    }

    private static T AccessibilityPattern<T>(IRawElementProviderSimpleNative element, int patternId) where T : class
    {
        Assert.That(element.GetPatternProvider(patternId, out object? provider), Is.EqualTo(Win32AccessibilityConstants.S_OK));
        Assert.That(provider, Is.Not.Null, "A supported pattern must return a provider instance.");
        Assert.That(provider, Is.InstanceOf<T>(), "The returned pattern must implement its declared native interface.");
        return (T)provider!;
    }

    private static void AssertPatternUnavailable(IRawElementProviderSimpleNative element, int patternId)
    {
        Assert.That(element.GetPatternProvider(patternId, out object? provider), Is.EqualTo(Win32AccessibilityConstants.S_OK));
        Assert.That(provider, Is.Null, "An unsupported pattern must not return an untyped provider.");
    }

    private static void AssertElementProperty(IRawElementProviderSimpleNative element, int propertyId, object expected)
    {
        Assert.That(element.GetPropertyValue(propertyId, out object? value), Is.EqualTo(Win32AccessibilityConstants.S_OK));
        Assert.That(value, Is.EqualTo(expected));
    }

    private static void AssertProviderUnavailable(IRawElementProviderSimpleNative element)
    {
        Assert.That(element.GetPropertyValue(Win32AccessibilityConstants.PropertyName, out _),
            Is.EqualTo(Win32AccessibilityConstants.UiaEElementNotAvailable));
    }

    private static ITextProvider TextPattern(Win32AccessibilitySession session, string name,
        out Win32AccessibleNode document)
    {
        document = session.Snapshot.Nodes.Values.Single(node => node.Role == Win32AccessibleRole.Document && node.Name == name);
        IRawElementProviderSimpleNative element = session.Element(document.Id);
        Assert.That(element.GetPatternProvider(Win32AccessibilityConstants.PatternText, out object? pattern),
            Is.EqualTo(Win32AccessibilityConstants.S_OK));
        return pattern as ITextProvider
            ?? throw new AssertionException("The actual Document element did not return its text provider.");
    }

    private static void AssertTextRangeCaretOnLine(Win32AccessibilitySession session, ITextRangeProvider range,
        TextEditor editor, int lineIndex)
    {
        Win32AccessibleText text = session.Snapshot.Nodes.Values.Single(node => node.Text is not null &&
            node.Role == Win32AccessibleRole.Document && node.Text.Value == editor.Text).Text!;
        TextEditorGeometry geometry = text.Geometry!;
        Assert.That(text.OriginY, Is.Not.Null);
        double expectedContentY = text.OriginY!.Value + lineIndex * geometry.LineHeight;
        LogicalBounds expectedScreen = session.ToScreen(new LogicalBounds(0, expectedContentY, 1, geometry.LineHeight));
        double[] rectangles = range.GetBoundingRectangles();
        Assert.That(rectangles, Has.Length.EqualTo(4), "The requested caret line must be inside the actual editor viewport.");
        Assert.That(rectangles[1], Is.EqualTo(expectedScreen.Y).Within(1), "The provider caret must resolve to the requested visual line.");
    }

    private static UiPromptOptions PromptOptions() => new("Confirm this action?",
        [new UiPromptAction("cancel", "Cancel"), new UiPromptAction("continue", "Continue")], "cancel");

    private static Button CreateNativeMessageButton(string text)
    {
        var button = new Button(text);
        button.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        button.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(140));
        button.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(36));
        return button;
    }

    private static void ConfigureAbsoluteElement(UiElement element, double x, double y, double width, double height)
    {
        element.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        element.LocalStyle.Set(LayoutProperties.Position, PositionMode.Absolute);
        element.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(x));
        element.LocalStyle.Set(LayoutProperties.Top, LayoutInset.Pixels(y));
        element.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width));
        element.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height));
    }

    private sealed class KeyboardClickableCard : UiElement
    {
        internal KeyboardClickableCard()
        {
            IsClickable = true;
            KeyboardActivation = true;
        }
    }

    private sealed class NativeClickableCard : UiElement
    {
        internal NativeClickableCard() => IsClickable = true;
    }

    private static ContextMenuSession ReadActiveContentMenu(UiWindow window)
    {
        FieldInfo field = typeof(UiWindow).GetField("_menuSession", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("The existing content-menu session snapshot is unavailable.");
        return (ContextMenuSession?)field.GetValue(window)
            ?? throw new InvalidOperationException("The registered content menu did not retain its active session.");
    }

    private static object? ReadPrivateField(object instance, string name)
    {
        FieldInfo field = instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"The private field '{name}' is unavailable.");
        return field.GetValue(instance);
    }

    private static void SendMouse(Win32NativeMessageFixture fixture, uint message, nuint buttons, nint packedPoint) =>
        SendMessageW(fixture.Handle, message, buttons, packedPoint);

    private static void SendKey(nint window, uint message, nuint key, nint lParam) =>
        SendMessageW(window, message, key, lParam);

    private static nint PackClientPoint(int x, int y)
    {
        uint packed = unchecked((ushort)(short)x | ((uint)(ushort)(short)y << 16));
        return unchecked((nint)packed);
    }

    private static nint SendMessageW(nint window, uint message, nuint wParam, nint lParam) =>
        NativeSendMessageW(window, message, wParam, lParam);

    private const uint WmMouseMove = 0x0200;
    private const uint WmLeftButtonDown = 0x0201;
    private const uint WmLeftButtonUp = 0x0202;
    private const uint WmRightButtonDown = 0x0204;
    private const uint WmRightButtonUp = 0x0205;
    private const uint WmKeyDown = 0x0100;
    private const uint WmChar = 0x0102;
    private const uint WmKeyUp = 0x0101;
    private const uint WmSetFocus = 0x0007;
    private const uint WmKillFocus = 0x0008;
    private const uint WmSysKeyDown = 0x0104;
    private const uint WmSysKeyUp = 0x0105;
    private const nuint MkLeftButton = 0x0001;
    private const nuint MkRightButton = 0x0002;
    private const nuint VkA = 0x41;
    private const nuint VkReturn = 0x0D;
    private const nuint VkSpace = 0x20;
    private const nuint VkEscape = 0x1B;
    private const nuint VkF10 = 0x79;
    private const nuint VkShift = 0x10;
    private static readonly nint KeyDownLParam = (nint)1;
    private static readonly nint RepeatKeyDownLParam = (nint)(1L | (1L << 30));
    private static readonly nint KeyUpLParam = unchecked((nint)(1L | (1L << 30) | (1L << 31)));

    [DllImport("user32.dll", EntryPoint = "SendMessageW", ExactSpelling = true)]
    private static extern nint NativeSendMessageW(nint window, uint message, nuint wParam, nint lParam);

    [DllImport("user32.dll", EntryPoint = "GetCapture", ExactSpelling = true)]
    private static extern nint GetCapture();

    [DllImport("user32.dll", EntryPoint = "GetFocus", ExactSpelling = true)]
    private static extern nint GetFocus();

    [DllImport("user32.dll", EntryPoint = "ReleaseCapture", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll", EntryPoint = "GetKeyboardState", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetKeyboardState([Out] byte[] keyboardState);

    [DllImport("user32.dll", EntryPoint = "SetKeyboardState", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetKeyboardState([In] byte[] keyboardState);

    private sealed class RefusingFileBrowser(string directory) : UiFileBrowser(directory)
    {
        internal int FileActivationCount { get; private set; }

        protected override bool OnFileActivated(UiFileBrowserEntryEventArgs args)
        {
            FileActivationCount++;
            return base.OnFileActivated(args);
        }
    }

    private sealed class EmptyCustomControl : CustomControl
    {
        protected override CustomContentMeasurement MeasureIntrinsicContent(CustomControlMeasureInput input) => new(0, 0, 24);

        protected override void BuildContentDrawing(CustomControlPaintInput input, CustomDrawingBuilder drawing) { }
    }

    private sealed class Win32NativeMessageFixture : IDisposable
    {
        private readonly Win32NativeContext _native;
        private readonly UiContext _context;
        private readonly UiRendering _rendering;
        private readonly UiRoot _root = new();
        private readonly nint _handle;

        internal UiRoot Root => _root;
        internal UiWindow Window { get; }
        internal Win32NativeWindow NativeWindow => Window.GetOpenNativeWindow<Win32NativeWindow>();
        internal nint Handle => _handle;

        internal Win32NativeMessageFixture(string title, bool syntheticMeasurement = true, bool useGdiRendering = false,
            bool useVulkanRendering = false, UiFrameMode frameMode = UiFrameMode.Frameless)
        {
            Win32NativeContext? native = null;
            UiContext? context = null;
            try
            {
                _native = native = new Win32NativeContext();
                if (useGdiRendering && useVulkanRendering)
                    throw new ArgumentException("Choose only one real renderer for the native-message fixture.");
                _rendering = useGdiRendering ? Win32Hosting.CreateGdiRendering() :
                    useVulkanRendering ? VulkanHosting.CreateRendering() :
                    new UiRendering(new FakeRenderFactory(syntheticMeasurement));
                _context = context = new UiContext(_native, _rendering, new UiContextOptions(UiExitMode.Explicit));
                Window = _context.OpenWindow(UiContent.Automatic(_root),
                    new UiWindowOptions(title, 440, 360, Frame: frameMode));
                _handle = Window.TestingNativeTarget is { Kind: UiNativeTargetKind.Win32 } target
                    ? target.Window : throw new InvalidOperationException("The opened window has no Win32 HWND.");
                Paint();
            }
            catch (Exception setupError)
            {
                List<Exception>? cleanupErrors = null;
                if (context is not null)
                {
                    try { context.Dispose(); }
                    catch (Exception cleanupError)
                    {
                        if (!ReferenceEquals(cleanupError, setupError)) (cleanupErrors ??= []).Add(cleanupError);
                    }
                }
                else if (native is not null)
                {
                    try { native.Dispose(); }
                    catch (Exception cleanupError)
                    {
                        if (!ReferenceEquals(cleanupError, setupError)) (cleanupErrors ??= []).Add(cleanupError);
                    }
                }

                try { _root.Dispose(); }
                catch (Exception cleanupError)
                {
                    if (!ReferenceEquals(cleanupError, setupError)) (cleanupErrors ??= []).Add(cleanupError);
                }

                if (cleanupErrors is null) throw;
                cleanupErrors.Insert(0, setupError);
                throw new AggregateException("Creating the Win32 native-message fixture and cleaning up its partial state both failed.", cleanupErrors);
            }
        }

        internal void PaintAndDrainAccessibility()
        {
            Paint();
            DrainNativeEventsAndPostedCallbacks();
        }

        internal void DrainNativeEventsAndPostedCallbacks()
        {
            _native.PumpGameEvents(64, out bool quitRequested);
            if (quitRequested) throw new InvalidOperationException("The owned UI context received WM_QUIT during the bounded post drain.");
            NativeWindow.RunPosted();
            Window.ThrowIfCallbackFailed();
        }

        internal void Paint()
        {
            if (!NativeMethods.InvalidateRect(_handle, 0, false))
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "InvalidateRect failed for the native-message fixture.");
            if (!NativeMethods.UpdateWindow(_handle))
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "UpdateWindow failed for the native-message fixture.");
            Window.ThrowIfCallbackFailed();
        }

        internal nint ContentPoint(Control control)
        {
            if (Window.Coordinator?.TryGetDisplayBounds(control, out LogicalBounds bounds) != true)
                throw new InvalidOperationException("The control has no current native display bounds.");
            return ContentPoint(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
        }

        internal nint ContentPoint(double x, double y)
        {
            UiGeometrySnapshot geometry = Window.CachedTestingGeometry
                ?? throw new InvalidOperationException("The native window has not published current geometry.");
            (double originX, double originY) = Window.ContentSurfaceOrigin(geometry);
            int pixelX = checked((int)Math.Round((x + originX) * geometry.Public.Scale, MidpointRounding.AwayFromZero));
            int pixelY = checked((int)Math.Round((y + originY) * geometry.Public.Scale, MidpointRounding.AwayFromZero));
            return PackClientPoint(pixelX, pixelY);
        }

        public void Dispose()
        {
            nint handle = Handle;
            if (handle != 0 && GetCapture() == handle) ReleaseCapture();
            try
            {
                if (Window.State == UiWindowState.Open) Window.RequestClose();
            }
            finally
            {
                try { _context.Dispose(); }
                finally { _root.Dispose(); }
            }
        }
    }

    private static void AddDrawingControls(ManagedWindowFixture fixture, params Control[] controls)
    {
        foreach (Control control in controls)
        {
            control.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            control.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
            control.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
            fixture.Root.AddChild(control);
        }
    }

    private sealed class FrameRequestDrawing : CustomControl
    {
        internal bool RequestsFrames { get; set; }
        internal Action? OnDraw { get; set; }
        internal int DrawCount { get; private set; }

        protected override CustomContentMeasurement MeasureIntrinsicContent(CustomControlMeasureInput input) =>
            new(0, 0, 30);

        protected override void BuildContentDrawing(CustomControlPaintInput input, CustomDrawingBuilder drawing)
        {
            DrawCount++;
            Action? onDraw = OnDraw;
            OnDraw = null;
            onDraw?.Invoke();
            drawing.FillRectangle(new LogicalBounds(0, 0, 20, 20), new RgbColor(30, 60, 90));
            if (RequestsFrames) drawing.RequestNextFrame();
        }
    }

    private static UiElement CreateBlockPopupContent()
    {
        var content = new UiElement { Tag = "div" };
        content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        return content;
    }

    private static Button CreatePopupAnchor(ManagedWindowFixture fixture)
    {
        var anchor = new Button("Open popup");
        anchor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        anchor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        anchor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        fixture.Root.AddChild(anchor);
        return anchor;
    }

    private static IPopupSession CurrentPopup(UiWindow window) =>
        (IPopupSession)(typeof(UiWindow).GetField("_popupSession", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(window) ?? throw new InvalidOperationException("The public popup is not open."));

    private static bool RoutePopupRangeKey(UiWindow window, PopupKey key)
    {
        return window.RoutePopupKey(key, repeat: false, UiKeyModifiers.None, ordinaryRoute:
            (coordinator, routedKey, repeat, shift, control, alt, super, stillCurrent) =>
            {
                if (!TryMapRangeKey(routedKey, out RangeControlKey rangeKey)) return false;
                if (!stillCurrent()) return false;
                if (coordinator.HasSliderFocus)
                    return coordinator.RouteFocusedRangeKey(rangeKey, repeat, shift, control, alt, super);
                if (routedKey is PopupKey.PageUp or PopupKey.PageDown &&
                    TryMapEditorKey(routedKey, out EditorKey pageKey))
                    return coordinator.KeyboardNavigationKeyPressed(pageKey, repeat, shift, control, alt, super);
                if (!TryMapEditorKey(routedKey, out EditorKey editorKey)) return false;
                return coordinator.HandleFocusedKey(editorKey, repeat, shift, control, alt, super,
                    shortcut: control || alt || super);
            });
    }

    private static bool TryMapRangeKey(PopupKey key, out RangeControlKey rangeKey)
    {
        rangeKey = key switch
        {
            PopupKey.Left => RangeControlKey.Left,
            PopupKey.Right => RangeControlKey.Right,
            PopupKey.Up => RangeControlKey.Up,
            PopupKey.Down => RangeControlKey.Down,
            PopupKey.PageUp => RangeControlKey.PageUp,
            PopupKey.PageDown => RangeControlKey.PageDown,
            PopupKey.Home => RangeControlKey.Home,
            PopupKey.End => RangeControlKey.End,
            _ => default
        };
        return key is PopupKey.Left or PopupKey.Right or PopupKey.Up or PopupKey.Down or
            PopupKey.PageUp or PopupKey.PageDown or PopupKey.Home or PopupKey.End;
    }

    private static bool TryMapEditorKey(PopupKey key, out EditorKey editorKey)
    {
        editorKey = key switch
        {
            PopupKey.Left => EditorKey.Left,
            PopupKey.Right => EditorKey.Right,
            PopupKey.Up => EditorKey.Up,
            PopupKey.Down => EditorKey.Down,
            PopupKey.PageUp => EditorKey.PageUp,
            PopupKey.PageDown => EditorKey.PageDown,
            PopupKey.Home => EditorKey.Home,
            PopupKey.End => EditorKey.End,
            _ => default
        };
        return key is PopupKey.Left or PopupKey.Right or PopupKey.Up or PopupKey.Down or
            PopupKey.PageUp or PopupKey.PageDown or PopupKey.Home or PopupKey.End;
    }

    private static TextEditorGeometry PrepareSingleLineTextGeometry(string text, double fontSize)
    {
        int[] boundaries = Enumerable.Range(0, text.Length + 1).ToArray();
        double[] positions = Enumerable.Range(0, text.Length + 1).Select(index => index * 8d).ToArray();
        var line = new TextEditorLineGeometry(0, text.Length, text.Length, fontSize,
            text.Length * 8d, boundaries, positions, Array.Empty<PreparedGlyph>());
        return new TextEditorGeometry(fontSize, fontSize * 1.25, 8, [line]);
    }

    private static TextEditorGeometry PrepareMultilineTextGeometry(string text, double fontSize,
        double availableWidth, bool wrap, FontWeight weight = default,
        IReadOnlyList<(int Start, int Length)>? boldRuns = null, string? fontFamily = "JetBrains Mono", TextSpacing spacing = default)
    {
        const double cellWidth = 8;
        double lineHeight = fontSize * 1.25;
        var lines = new List<TextEditorLineGeometry>();
        int start = 0;
        while (start < text.Length)
        {
            int newline = text.IndexOf('\n', start);
            bool hasNewline = newline >= 0;
            int end = hasNewline ? newline : text.Length;
            int length = end - start;
            int[] boundaries = Enumerable.Range(start, length + 1).ToArray();
            double[] positions = Enumerable.Range(0, length + 1).Select(index => index * cellWidth).ToArray();
            lines.Add(new TextEditorLineGeometry(start, end, hasNewline ? end + 1 : end,
                fontSize, length * cellWidth, boundaries, positions, Array.Empty<PreparedGlyph>(), lines.Count));
            if (!hasNewline) break;
            start = end + 1;
        }
        return new TextEditorGeometry(fontSize, lineHeight, cellWidth, lines);
    }
    private sealed class ManagedWindowFixture : IDisposable
    {
        private readonly FakeNativeContext _contextNative;
        private readonly FakeRenderFactory _factory;
        private readonly UiRoot _root = new();
        private readonly UiContext _context;
        private readonly UiRendering _rendering;

        internal FakeNativeWindow Native { get; }
        internal int DrawCount => _factory.DrawCount;
        internal Action<ControlFrame>? ObserveSubmittedFrame
        {
            get => _factory.ObserveSubmittedFrame;
            set => _factory.ObserveSubmittedFrame = value;
        }
        internal UiRoot Root => _root;
        internal UiContext Context => _context;
        internal bool NextDrawResult { set => _factory.NextDrawResult = value; }
        internal UiElement MainTarget { get; } = new() { Tag = "div" };
        internal UiWindow Window { get; }

        internal ManagedWindowFixture(UiSystemAppearance appearance = UiSystemAppearance.Unavailable,
            bool openThroughContext = false, bool syntheticMeasurement = false,
            TextEditorGeometryPreparer? prepareEditor = null, FakeNativeWindow? nativeWindow = null,
            bool supportsRasterImages = false, IReadOnlyList<string>? supportedFontFamilies = null,
            Func<string, double, FontWeight, bool, (bool Success, string? Error)>? prepareEditorFontFamily = null,
            bool replacesWholeSurface = false, TextBoxGeometryPreparer? prepareTextBox = null)
        {
            _contextNative = new FakeNativeContext(appearance);
            _factory = new FakeRenderFactory(syntheticMeasurement, prepareEditor, supportsRasterImages,
                supportedFontFamilies, prepareEditorFontFamily, replacesWholeSurface, prepareTextBox);
            MainTarget.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            MainTarget.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(20));
            _root.AddChild(MainTarget);
            _rendering = new UiRendering(_factory);
            _context = new UiContext(_contextNative, _rendering, new UiContextOptions(UiExitMode.Explicit));
            if (openThroughContext)
            {
                Window = _context.OpenWindow(UiContent.Automatic(_root), new UiWindowOptions("status band", 320, 240));
                Native = _contextNative.LastOpenedWindow ?? throw new InvalidOperationException("The context did not open the primary fake window.");
            }
            else
            {
                Native = nativeWindow ?? new FakeNativeWindow();
                Window = new UiWindow(_context, _rendering, UiContent.Automatic(_root),
                    new UiWindowOptions("status band", 320, 240), new EmptyBinding());
                Window.Initialise(Native);
            }
        }

        internal void ReportSystemAppearance(UiSystemAppearance appearance)
        {
            _contextNative.SetAppearance(appearance);
            _context.FollowSystemTheme();
        }

        internal UiWindow OpenRegisteredWindow(UiRoot root, string title, UiWindow? owner = null)
        {
            return _context.OpenWindow(UiContent.Automatic(root), new UiWindowOptions(title, 320, 240, owner));
        }

        internal UiWindow OpenOwnedWindow(UiRoot root, string title) => OpenRegisteredWindow(root, title, Window);

        public void Dispose()
        {
            Window.Dispose();
            _context.Dispose();
            _root.Dispose();
        }
    }

    [Test]
    public void DataGrid_copy_writes_the_selected_read_only_cell_only_with_native_input_authority()
    {
        var native = new FakeClipboardNativeWindow();
        using var fixture = new ManagedWindowFixture(nativeWindow: native, syntheticMeasurement: true);
        var grid = new DataGrid([new DataGridColumn("Value", 120)],
            [(IReadOnlyList<string>)[" kept whitespace "]]);
        fixture.Root.AddChild(grid);
        grid.SetCellReadOnly(0, 0, true);
        Assert.That(grid.IsCellReadOnly(0, 0), Is.True);

        ControlCoordinator coordinator = fixture.Window.Coordinator!;
        coordinator.SetKeyboardFocus(true);
        fixture.Window.PaintWithOutcome();
        Assert.That(grid.SelectCell(0, 0), Is.True);
        fixture.Window.PaintWithOutcome();
        Control target = grid.GetFocusCellTarget(0, 0)!;
        Assert.That(coordinator.SetKeyboardTarget(target), Is.True);
        Assert.That(coordinator.HasTextFocus, Is.False);
        Assert.That(coordinator.HasKeyboardFocus, Is.True);

        int changes = 0;
        grid.CellChanged += (_, _) => changes++;
        Assert.That(native.KeyboardFocused, Is.True);
        Assert.That(native.Writes, Is.Empty);
        Assert.That(fixture.Window.HandleEditorClipboardKey(coordinator, EditorKey.Copy), Is.True);
        Assert.That(native.Writes, Is.EqualTo(new[] { " kept whitespace " }));
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(target));
        Assert.That(grid.SelectedCell, Is.EqualTo((0, 0)));
        Assert.That(grid.GetCellText(0, 0), Is.EqualTo(" kept whitespace "));
        Assert.That(grid.HasPendingEdit, Is.False);
        Assert.That(grid.TestingMountedCellEditorCount, Is.Zero);
        Assert.That(changes, Is.Zero);

        native.KeyboardFocused = false;
        Assert.That(coordinator.HasKeyboardFocus, Is.True,
            "Changing only the native input facts does not move managed keyboard focus.");
        Assert.That(fixture.Window.HandleEditorClipboardKey(coordinator, EditorKey.Copy), Is.False);
        Assert.That(native.Writes, Is.EqualTo(new[] { " kept whitespace " }));
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(target));
        Assert.That(grid.SelectedCell, Is.EqualTo((0, 0)));
        Assert.That(grid.GetCellText(0, 0), Is.EqualTo(" kept whitespace "));
        Assert.That(grid.HasPendingEdit, Is.False);
        Assert.That(grid.TestingMountedCellEditorCount, Is.Zero);
        Assert.That(changes, Is.Zero);
    }

    private static bool CaptureVisibleToolTip(UiWindow window)
    {
        MethodInfo method = typeof(UiWindow).GetMethod("CaptureToolTipOverlay", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("The tool-tip capture method is unavailable.");
        object? capture = method.Invoke(window, [Stopwatch.GetTimestamp()]);
        if (capture is null) return false;
        ControlFrame frame = (ControlFrame)(capture.GetType().GetProperty("Frame", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(capture)
            ?? throw new InvalidOperationException("The tool-tip capture has no drawing frame."));
        using (frame) return frame.Controls.Any(item => item.Drawing is not null || item.Decoration is not null);
    }

    private static Label ShowToolTip(ManagedWindowFixture fixture, Control target)
    {
        fixture.Window.ObserveToolTipPointerLeave();
        fixture.Window.PaintWithOutcome();
        Assert.That(fixture.Window.Coordinator!.TryGetDisplayBounds(target, out LogicalBounds bounds), Is.True);
        fixture.Window.ObserveToolTipPointerMove(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
        CompletePendingToolTipDelay(fixture.Window);
        return CurrentToolTipLabel(fixture.Window);
    }

    private static void AssertToolTipLayout(Label label, double maxWidth, double left, double right,
        StyleOrigin expectedOrigin, UiWindow owner, RgbaColor? expectedColour, double expectedOuterWidth)
    {
        Assert.That(label.TryGetEffectiveStyle(LayoutProperties.MaxWidth, out EffectiveStyle<LayoutLength> width), Is.True);
        Assert.That(width.Value, Is.EqualTo(LayoutLength.Pixels(maxWidth)));
        Assert.That(width.Source.Origin, Is.EqualTo(expectedOrigin));
        Assert.That(label.TryGetEffectiveStyle(LayoutProperties.PaddingLeft, out EffectiveStyle<double> paddingLeft), Is.True);
        Assert.That(paddingLeft.Value, Is.EqualTo(left));
        Assert.That(paddingLeft.Source.Origin, Is.EqualTo(expectedOrigin));
        Assert.That(label.TryGetEffectiveStyle(LayoutProperties.PaddingRight, out EffectiveStyle<double> paddingRight), Is.True);
        Assert.That(paddingRight.Value, Is.EqualTo(right));
        Assert.That(paddingRight.Source.Origin, Is.EqualTo(expectedOrigin));
        Assert.That(label.TryGetEffectiveStyle(LayoutProperties.BoxSizing, out EffectiveStyle<LayoutBoxSizing> boxSizing), Is.True);
        Assert.That(boxSizing.Value, Is.EqualTo(LayoutBoxSizing.BorderBox));
        Assert.That(boxSizing.Source.Origin, Is.EqualTo(StyleOrigin.Framework));

        UiRoot overlayRoot = CurrentToolTipRoot(owner);
        Assert.That(overlayRoot.TryGetLayoutBounds(label, out LayoutBox box), Is.True);
        Assert.That(box.BorderBox.Width, Is.EqualTo(expectedOuterWidth).Within(0.001));
        Assert.That(box.ContentBox.Width, Is.EqualTo(expectedOuterWidth - left - right).Within(0.001));
        Assert.That(box.BorderBox.X, Is.GreaterThanOrEqualTo(0));
        Assert.That(box.BorderBox.Right, Is.LessThanOrEqualTo(320));
        Assert.That(box.BorderBox.Y, Is.GreaterThanOrEqualTo(0));
        Assert.That(box.BorderBox.Bottom, Is.LessThanOrEqualTo(240));

        if (expectedColour is { } colour)
        {
            Assert.That(label.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> foreground), Is.True);
            Assert.That(foreground.Value, Is.EqualTo(colour));
            Assert.That(foreground.Source.Origin, Is.EqualTo(StyleOrigin.Author));
            LabelDrawing drawing = CaptureToolTipLabelDrawing(owner, label);
            Assert.That(drawing.Text, Is.EqualTo(label.Text));
            Assert.That(drawing.Foreground, Is.EqualTo(colour));
        }
    }

    private static UiRoot CurrentToolTipRoot(UiWindow window)
    {
        FieldInfo overlayField = typeof(UiWindow).GetField("_toolTipOverlay", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("The current tooltip overlay is unavailable.");
        object overlay = overlayField.GetValue(window)
            ?? throw new InvalidOperationException("The pointer move did not create a tooltip overlay.");
        FieldInfo rootField = overlay.GetType().GetField("_root", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("The tooltip overlay root is unavailable.");
        return (UiRoot)(rootField.GetValue(overlay)
            ?? throw new InvalidOperationException("The tooltip overlay has no root."));
    }

    private static LabelDrawing CaptureToolTipLabelDrawing(UiWindow window, Label label)
    {
        MethodInfo method = typeof(UiWindow).GetMethod("CaptureToolTipOverlay", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("The tooltip capture method is unavailable.");
        object capture = method.Invoke(window, [Stopwatch.GetTimestamp()])
            ?? throw new InvalidOperationException("The current tooltip did not produce a capture.");
        ControlFrame frame = (ControlFrame)(capture.GetType().GetProperty("Frame", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(capture)
            ?? throw new InvalidOperationException("The tooltip capture has no drawing frame."));
        using (frame)
            return frame.Controls.Select(item => item.Drawing).OfType<LabelDrawing>().Single(drawing => drawing.Text == label.Text);
    }

    private static StyleSheet ToolTipAuthorSheet(double maxWidth, double left, double right, RgbaColor colour) => new([
        new StyleRule(".gubb-tooltip",
            new StyleDeclaration<LayoutLength>(LayoutProperties.MaxWidth, StyleValue<LayoutLength>.From(LayoutLength.Pixels(maxWidth))),
            new StyleDeclaration<double>(LayoutProperties.PaddingLeft, StyleValue<double>.From(left)),
            new StyleDeclaration<double>(LayoutProperties.PaddingRight, StyleValue<double>.From(right)),
            new StyleDeclaration<RgbaColor>(StyleProperties.Color, StyleValue<RgbaColor>.From(colour)))
    ]);

    private static (RgbaColor Colour, bool Active) CaptureToolTipBackground(UiWindow window, Label label, long timestamp)
    {
        FieldInfo overlayField = typeof(UiWindow).GetField("_toolTipOverlay", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("The current tooltip overlay is unavailable.");
        object overlay = overlayField.GetValue(window)
            ?? throw new InvalidOperationException("The pointer move did not create a tooltip overlay.");
        FieldInfo rootField = overlay.GetType().GetField("_root", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("The tooltip overlay root is unavailable.");
        UiRoot root = (UiRoot)(rootField.GetValue(overlay)
            ?? throw new InvalidOperationException("The tooltip overlay has no root."));
        Assert.That(root.TryGetLayoutBounds(label, out LayoutBox layout), Is.True,
            "The tooltip label must have current completed layout bounds.");
        LogicalBounds targetBounds = layout.BorderBox;

        MethodInfo method = typeof(UiWindow).GetMethod("CaptureToolTipOverlay", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("The tool-tip capture method is unavailable.");
        object capture = method.Invoke(window, [timestamp])
            ?? throw new InvalidOperationException("The current tooltip did not produce a capture.");
        ControlFrame frame = (ControlFrame)(capture.GetType().GetProperty("Frame", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(capture)
            ?? throw new InvalidOperationException("The tool-tip capture has no drawing frame."));
        using (frame)
        {
            CapturedControl labelBackground = frame.DrawOrder.Single(item => item.Bounds == targetBounds
                && CapturedBackground(item) is not null);
            RgbaColor colour = CapturedBackground(labelBackground)
                ?? throw new InvalidOperationException("The prepared tooltip frame has no captured background.");
            return (colour, frame.HasActiveTransitions);
        }
    }

    private static RgbaColor CaptureStatusBarBackground(UiWindow window, StatusBar bar, long timestamp)
    {
        FieldInfo rootField = typeof(UiWindow).GetField("_statusBarRoot", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("The current status-band root is unavailable.");
        UiRoot root = (UiRoot)(rootField.GetValue(window)
            ?? throw new InvalidOperationException("The window has no current status-band root."));
        Assert.That(root.TryGetLayoutBounds(bar, out LayoutBox layout), Is.True,
            "The status bar must have current completed layout bounds.");
        LogicalBounds targetBounds = layout.BorderBox;

        FieldInfo geometryField = typeof(UiWindow).GetField("_geometry", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("The current window geometry is unavailable.");
        object geometry = geometryField.GetValue(window)
            ?? throw new InvalidOperationException("The window has no current geometry.");
        MethodInfo method = typeof(UiWindow).GetMethod("CaptureWindowContentFrame", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("The window-content capture method is unavailable.");
        using ICapturedDrawingFrame frame = (ICapturedDrawingFrame)(method.Invoke(window, [geometry, timestamp, false, 0L])
            ?? throw new InvalidOperationException("The window produced no content frame."));
        FieldInfo bandField = frame.GetType().GetField("_band", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("The current status-band frame is unavailable.");
        ControlFrame band = (ControlFrame)(bandField.GetValue(frame)
            ?? throw new InvalidOperationException("The window frame contains no status band."));
        CapturedControl[] backgrounds = band.DrawOrder.Where(item => item.Bounds == targetBounds
            && CapturedBackground(item) is not null).ToArray();
        Assert.That(backgrounds, Is.Not.Empty, "The captured status band must contain a background at its committed bounds.");
        // The composite draws content first, then replays the band in draw-order. Its final matching opaque background is visible.
        CapturedControl captured = backgrounds[^1];
        Assert.That(captured.Clip.Intersect(targetBounds), Is.EqualTo(targetBounds),
            "The selected background must cover the committed status-bar bounds after clipping.");
        RgbaColor colour = CapturedBackground(captured)
            ?? throw new InvalidOperationException("The prepared status-band frame has no captured background.");
        Assert.That(colour.A, Is.EqualTo(byte.MaxValue));
        return colour;
    }

    private static RgbaColor CaptureTransitionBackground(ControlCoordinator coordinator, UiElement element,
        long timestamp)
    {
        Assert.That(coordinator.TryGetDisplayBounds(element, out LogicalBounds bounds), Is.True);
        coordinator.AdvanceTransitions(timestamp);
        using ControlFrame frame = coordinator.CaptureForPresentation(timestamp);
        CapturedControl captured = frame.DrawOrder.Single(item => item.Bounds == bounds
            && CapturedBackground(item) is not null);
        return CapturedBackground(captured)
            ?? throw new InvalidOperationException("The captured transition has no background colour.");
    }

    private static RgbaColor? CapturedBackground(CapturedControl item) =>
        item.Decoration?.Background ?? (item.Drawing as RectangleDrawing)?.Colour;

    private static Label CurrentToolTipLabel(UiWindow window)
    {
        object overlay = CurrentToolTipOverlay(window);
        FieldInfo labelField = overlay.GetType().GetField("_label", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("The tooltip overlay has no label.");
        return (Label)(labelField.GetValue(overlay) ?? throw new InvalidOperationException("The tooltip label is unavailable."));
    }

    private static long CurrentToolTipGeneration(UiWindow window)
    {
        object overlay = CurrentToolTipOverlay(window);
        return (long)(overlay.GetType().GetProperty("Generation", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(overlay)
            ?? throw new InvalidOperationException("The tooltip overlay has no generation."));
    }

    private static object CurrentToolTipExpiry(UiWindow window)
    {
        object overlay = CurrentToolTipOverlay(window);
        return overlay.GetType().GetField("_expiry", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(overlay)
            ?? throw new InvalidOperationException("The tooltip overlay has no original expiry.");
    }

    private static object CurrentToolTipOverlay(UiWindow window)
    {
        FieldInfo overlayField = typeof(UiWindow).GetField("_toolTipOverlay", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("The current tooltip overlay is unavailable.");
        return overlayField.GetValue(window)
            ?? throw new InvalidOperationException("The pointer move did not create a tooltip overlay.");
    }

    private static long ReadBackgroundAnimationStart(UiElement element)
    {
        FieldInfo transitionField = typeof(UiElement).GetField("_backgroundTransition", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("The background animation clock state is unavailable.");
        object transition = transitionField.GetValue(element)!;
        Type type = transition.GetType();
        bool active = (bool)(type.GetProperty("Active", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(transition)
            ?? throw new InvalidOperationException("The background animation state has no active flag."));
        Assert.That(active, Is.True, "The finite keyframe must be active after ordinary style publication.");
        return (long)(type.GetProperty("StartTimestamp", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(transition)
            ?? throw new InvalidOperationException("The background animation state has no start timestamp."));
    }

    private static void CompletePendingToolTipDelay(UiWindow window)
    {
        FieldInfo attemptField = typeof(UiWindow).GetField("_toolTipAttempt", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("The pending tool-tip attempt is unavailable.");
        object attempt = attemptField.GetValue(window)
            ?? throw new InvalidOperationException("The pointer move did not create a tool-tip attempt.");
        long generation = (long)(attempt.GetType().GetProperty("Generation", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(attempt)
            ?? throw new InvalidOperationException("The pending tool-tip attempt has no generation."));
        MethodInfo complete = typeof(UiWindow).GetMethod("CompleteToolTipDelay", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("The tool-tip delay completion method is unavailable.");
        complete.Invoke(window, [generation]);
    }
    private static void AssertSameException(Action action, Exception expected)
    {
        Exception? observed = null;
        try { action(); }
        catch (Exception exception) { observed = exception; }
        Assert.That(observed, Is.SameAs(expected));
    }

    private static TextEditorGeometry PrepareAccessibilityEditorGeometry(string text, double fontSize,
        double availableWidth, bool wrap, FontWeight weight = default,
        IReadOnlyList<(int Start, int Length)>? boldRuns = null, string? fontFamily = "JetBrains Mono", TextSpacing spacing = default)
    {
        int end = text.IndexOfAny(['\r', '\n']);
        if (end < 0) end = text.Length;
        int[] boundaries = Enumerable.Range(0, end + 1).ToArray();
        double[] positions = Enumerable.Range(0, end + 1).Select(index => index * 8d).ToArray();
        var line = new TextEditorLineGeometry(0, end, end, fontSize, end * 8d,
            boundaries, positions, Array.Empty<PreparedGlyph>());
        return new TextEditorGeometry(fontSize, fontSize * 1.25, 8, [line]);
    }

    private static StyleSheet TransitionSheet() => new([
        new StyleRule(".clock-from", new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
            StyleValue<RgbaColor?>.From(new RgbaColor(38, 74, 112, 255)))),
        new StyleRule(".clock-to", new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
            StyleValue<RgbaColor?>.From(new RgbaColor(112, 74, 38, 255)))),
        new StyleRule(".clock-transition", new StyleDeclaration<TransitionList>(StyleProperties.Transition,
            StyleValue<TransitionList>.From(new TransitionList(new TransitionEntry(TransitionProperty.BackgroundColor, 10, TransitionEasing.Linear))))),
        new StyleRule(".clock-no-transition", new StyleDeclaration<TransitionList>(StyleProperties.Transition,
            StyleValue<TransitionList>.From(TransitionList.None)))
    ]);

    private static readonly RgbaColor ScrollHoverIdle = new(30, 50, 70, 255);
    private static readonly RgbaColor ScrollHoverMidpoint = new(80, 100, 120, 255);
    private static readonly RgbaColor ScrollHoverTarget = new(130, 150, 170, 255);

    private static StyleSheet ScrollHoverTransitionSheet() => new([
        new StyleRule(".scroll-hover",
            new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
                StyleValue<RgbaColor?>.From(ScrollHoverIdle)),
            new StyleDeclaration<TransitionList>(StyleProperties.Transition,
                StyleValue<TransitionList>.From(new TransitionList(new TransitionEntry(TransitionProperty.BackgroundColor, 10, TransitionEasing.Linear))))),
        new StyleRule(".scroll-hover:hover",
            new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
                StyleValue<RgbaColor?>.From(ScrollHoverTarget)))
    ]);

    private static readonly RgbaColor ClockFrom = new(20, 40, 60, 255);
    private static readonly RgbaColor ClockMidpoint = new(70, 90, 110, 255);
    private static readonly RgbaColor ClockTo = new(120, 140, 160, 255);

    private static StyleSheet ClockColourAnimationSheet()
    {
        var animation = new BackgroundColorKeyframeAnimation("test-clock", 1,
            TransitionEasing.Linear, ClockFrom, ClockTo);
        IReadOnlyList<object> declarations = [
            new StyleDeclaration<BackgroundColorKeyframeAnimation?>(StyleProperties.BackgroundAnimation,
                StyleValue<BackgroundColorKeyframeAnimation?>.From(animation)),
            new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
                StyleValue<RgbaColor?>.From(ClockTo))
        ];
        return StyleSheetParser.Parse([
            (".clock-band-animation", declarations), (".gubb-tooltip", declarations)
        ]).StyleSheet;
    }

    private static StyleSheet PairTheme(ThemeAppearance appearance, byte blue) => new([
        new StyleRule(".pair-marker", new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
            StyleValue<RgbaColor?>.From(new RgbaColor(30, 60, blue, 255))))
    ], appearance);

    private static StyleSheet PairThemeWithStatusBar(ThemeAppearance appearance, byte blue, RgbaColor barBackground) => new([
        new StyleRule(".pair-marker", new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
            StyleValue<RgbaColor?>.From(new RgbaColor(30, 60, blue, 255)))),
        new StyleRule("footer", new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
            StyleValue<RgbaColor?>.From(barBackground)))
    ], appearance);

    private static StyleSheet StatusBarTheme(ThemeAppearance appearance, RgbaColor background) => new([
        new StyleRule("footer", new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
            StyleValue<RgbaColor?>.From(background)))
    ], appearance);

    private static StyleSheet InvalidPairTheme(ThemeAppearance appearance) => new([
        new StyleRule(".pair-invalid", new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
            StyleValue<RgbaColor?>.From(new RgbaColor(1, 2, 3, 255)), important: true))
    ], appearance);

    private static void AssertTheme(UiRoot root, StyleSheet expected) =>
        Assert.That(root.ThemeStyleSheets, Is.EqualTo(new[] { expected }));

    private static void SetFromTransitionState(UiElement element)
    {
        element.RemoveClass("clock-to");
        element.AddClass("clock-from");
        element.AddClass("clock-transition");
    }

    private static void SetToTransitionState(UiElement element)
    {
        element.RemoveClass("clock-from");
        element.AddClass("clock-to");
    }

    private sealed class FakeNativeContext : IUiNativeContext
    {
        private UiSystemAppearance _appearance;
        internal FakeNativeWindow? LastOpenedWindow { get; private set; }
        internal int OpenCount { get; private set; }
        internal int DisposeCount { get; private set; }
        internal int RetainCount { get; private set; }
        public bool HasPendingCleanup { get; set; }
        internal Exception? AppearanceReadFailure { get; set; }
        internal Exception? DisposeFailure { get; set; }

        internal FakeNativeContext(UiSystemAppearance appearance) => _appearance = appearance;
        public void Open(IUiNativeWindowClient window)
        {
            OpenCount++;
            var nativeWindow = new FakeNativeWindow();
            LastOpenedWindow = nativeWindow;
            window.Initialise(nativeWindow);
            window.Show();
        }
        public void Run(IUiNativeLoopClient context) => throw new InvalidOperationException("This fixture does not run a native loop.");
        public bool Wake() => true;
        public UiSystemAppearance ReadSystemAppearance() => AppearanceReadFailure is { } failure ? throw failure : _appearance;
        public void RetainUntilProcessExit()
        {
            RetainCount++;
            throw new InvalidOperationException("This fixture does not retain the process.");
        }
        internal void SetAppearance(UiSystemAppearance appearance) => _appearance = appearance;
        public void Dispose()
        {
            DisposeCount++;
            if (DisposeFailure is { } failure) throw failure;
        }
    }

    private sealed class CountingStyleSheetList(List<StyleSheet> values) : IReadOnlyList<StyleSheet>
    {
        internal int EnumerationCount { get; private set; }
        public int Count => values.Count;
        public StyleSheet this[int index] => values[index];
        public IEnumerator<StyleSheet> GetEnumerator()
        {
            EnumerationCount++;
            return values.GetEnumerator();
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private class FakeNativeWindow : IUiNativeWindow
    {
        private readonly bool _noStatusBar;
        private UiGeometrySnapshot _geometry;
        internal string? Title { get; private set; } = "status band";
        internal int TitleWriteCount { get; private set; }
        internal int InvalidateCount { get; private set; }
        internal int CaptionLayoutChangeCount { get; private set; }
        internal long LastCaptionLayoutGeneration { get; private set; }
        internal int AccessibilityChangeCount { get; private set; }
        internal Exception? NextTitleFailure { get; set; }
        internal Action<string>? AfterTitleWrite { get; set; }
        internal bool LastContinuousRendering { get; private set; }
        internal double? FrameCornerRadiusOverride { get; set; }
        internal UiFrameSnapshot? LastAppliedFrame { get; private set; }
        internal bool NativeInputBlocked { get; set; }
        internal Exception? NextInvalidateFailure { get; set; }
        internal Action? AfterInvalidate { get; set; }
        public WindowPostQueue Posts { get; init; } = new(() => true);
        public UiNativeTarget Target { get; }
        internal FakeNativeWindow(bool targetHasConnection = false, bool noStatusBar = false)
        {
            _noStatusBar = noStatusBar;
            Target = new(UiNativeTargetKind.Win32, targetHasConnection ? 1 : 0, 1);
            _geometry = CreateGeometry(320, noStatusBar);
        }
        internal void DrainPostedCallbacks(UiWindow window) => Posts.AcknowledgeWake(() => Posts.RunBatch(window.RunPosted));
        public UiGeometrySnapshot? ReadGeometry() => _geometry;
        internal void SetGeometry(WindowGeometry geometry) => _geometry = CreateGeometry((int)geometry.ContentBounds.Width,
            _noStatusBar, geometry);
        internal void SetFrameGeometry(UiFrameSnapshot frame) => _geometry = _geometry with { Frame = frame };
        public double ResolveFrameCornerRadius(double radius) => FrameCornerRadiusOverride ?? radius;
        public void ApplyFrameWindowRegion(UiGeometrySnapshot? geometry) => LastAppliedFrame = geometry?.Frame;
        private static UiGeometrySnapshot CreateGeometry(int width, bool noStatusBar, WindowGeometry? geometry = null) => new(
            geometry ?? new WindowGeometry(new LogicalBounds(0, 0, width, 240), 1), (uint)width, 268,
            ContentPixelWidth: (uint)width, ContentPixelHeight: 240, StatusBarHeight: noStatusBar ? 0 : 28);
        public void SetTitle(string title)
        {
            TitleWriteCount++;
            if (NextTitleFailure is { } failure)
            {
                NextTitleFailure = null;
                throw failure;
            }
            Title = title;
            AfterTitleWrite?.Invoke(title);
        }
        public void Show() { }
        public void Invalidate()
        {
            InvalidateCount++;
            if (NextInvalidateFailure is { } failure)
            {
                NextInvalidateFailure = null;
                throw failure;
            }
            AfterInvalidate?.Invoke();
        }
        public void CaptionLayoutChanged(long generation)
        {
            CaptionLayoutChangeCount++;
            LastCaptionLayoutGeneration = generation;
        }
        public void NotifyAccessibilityChanged() => AccessibilityChangeCount++;
        public void SetContinuousRendering(bool enabled) => LastContinuousRendering = enabled;
        public void Destroy() { }
        public void CaptureCallbackError(Exception error) => throw error;
        UiNativeInputFacts IUiNativeWindow.ReadInputFacts() => new(true, true, true,
            NativeGestureActive: false, NativeInputBlocked: NativeInputBlocked);
    }

    private sealed class FakeX11InspectionNativeWindow : FakeNativeWindow, IUiTestingX11Window
    {
        internal int ObservationCount { get; private set; }
        internal string RequestedTitle { get; set; } = "status band";

        public void StartTestingObservation(string marker, CancellationToken token) { }

        public TestingX11Observation? ObserveTestingX11(long? afterInputSequence, bool includeKeyboard)
        {
            ObservationCount++;
            return new TestingX11Observation("0123456789abcdef0123456789abcdef", RequestedTitle, 1, 1,
                new TestingX11Geometry(0, 0, 320, 240, 1920, 1080), true, false, 0, null)
            {
                FrameChrome = new TestingX11FrameChrome(false, 0, 0, 1, 320, 240, 1, 24,
                    null, null, 0,
                    [new(1, 272, 0, 24, 24), new(2, 296, 0, 24, 24), new(3, 248, 0, 24, 24)], 0)
            };
        }
    }

    private sealed class CaptureTrackingNativeWindow : FakeNativeWindow, IUiNativeWindow
    {
        internal List<bool> MenuPointerCaptureChanges { get; } = [];

        void IUiNativeWindow.SetMenuPointerCapture(bool required) => MenuPointerCaptureChanges.Add(required);
    }

    private sealed class CallbackCapturingNativeWindow : FakeNativeWindow, IUiNativeWindow
    {
        internal List<Exception> CallbackErrors { get; } = [];

        void IUiNativeWindow.CaptureCallbackError(Exception error) => CallbackErrors.Add(error);
    }

    private sealed class FakeIconNativeWindow : FakeNativeWindow, IUiNativeFileIconSource
    {
        internal FakeFileIconSession Session { get; } = new();
        internal int SessionCreateCount { get; private set; }

        public IUiNativeFileIconSession CreateFileIconSession()
        {
            SessionCreateCount++;
            return Session;
        }
    }

    private sealed class FakeClipboardNativeWindow : FakeNativeWindow, IUiNativeWindow, IUiNativeClipboard
    {
        internal List<string> Writes { get; } = [];
        internal bool KeyboardFocused { get; set; } = true;

        UiNativeInputFacts IUiNativeWindow.ReadInputFacts() =>
            new(true, true, KeyboardFocused, false, false);

        ClipboardWriteResult IUiNativeClipboard.WriteClipboardText(string text)
        {
            Writes.Add(text);
            return new(ClipboardStatus.Success);
        }

        void IUiNativeClipboard.ReadClipboardText(Action<ClipboardReadResult> completed) =>
            throw new InvalidOperationException("Clipboard reads are not part of this copy-only test.");
    }

    private sealed class FakeFileIconSession : IUiNativeFileIconSession
    {
        internal List<Action<DecodedRasterImage?>> FileCallbacks { get; } = [];
        internal List<string?> RequestedExtensions { get; } = [];
        internal int DisposeCount { get; private set; }

        public void RequestFolderIcon(Action<DecodedRasterImage?> completed) { }
        public void RequestFileIcon(string? extension, Action<DecodedRasterImage?> completed)
        {
            RequestedExtensions.Add(extension);
            FileCallbacks.Add(completed);
        }
        // Keep handed-off callbacks available after disposal to model late native completion.
        public void Dispose() => DisposeCount++;
        internal void CompleteFile(int index, DecodedRasterImage image) => FileCallbacks[index](image);
    }

    private sealed class FakeRenderFactory(bool syntheticMeasurement = false,
        TextEditorGeometryPreparer? prepareEditor = null, bool supportsRasterImages = false,
        IReadOnlyList<string>? supportedFontFamilies = null,
        Func<string, double, FontWeight, bool, (bool Success, string? Error)>? prepareEditorFontFamily = null,
        bool replacesWholeSurface = false, TextBoxGeometryPreparer? prepareTextBox = null) : IUiRenderFactory
    {
        internal int DrawCount { get; private set; }
        internal Action<ControlFrame>? ObserveSubmittedFrame { get; set; }
        internal bool NextDrawResult { get; set; } = true;
        public bool SupportsRasterImages => supportsRasterImages;
        public void Validate(UiNativeTargetKind kind, UiFrameMode frame) { }
        public void ValidatePreview(UiNativeTargetKind kind) { }
        public void ValidatePreviewCompatible(IUiRenderFactory parentFactory, UiNativeTargetKind kind) { }
        public IUiContentBinding PrepareContent(UiRoot root) => new EmptyBinding();
        public IUiRenderSession Create(UiNativeTarget target, IUiContentBinding binding) =>
            new FakeRenderSession(Draw, syntheticMeasurement, prepareEditor, supportedFontFamilies,
                prepareEditorFontFamily, replacesWholeSurface, prepareTextBox);
        public IUiDirectRenderSession CreateDirect(UiNativeTarget target) => throw new NotSupportedException();
        public IUiPreviewRenderSession CreatePreviewSession() => throw new NotSupportedException();

        private bool Draw(ICapturedDrawingFrame frame)
        {
            DrawCount++;
            bool result = NextDrawResult;
            NextDrawResult = true;
            if (result && frame is ControlFrame controlFrame) ObserveSubmittedFrame?.Invoke(controlFrame);
            return result;
        }
    }

    private sealed class EmptyBinding : IUiContentBinding
    {
        public void ValidateAttachment(Control control) { }
        public Control? ContinuousControl => null;
        public void ReleaseReservation() { }
    }

    private sealed class FakeRenderSession(Func<ICapturedDrawingFrame, bool> drew, bool syntheticMeasurement, TextEditorGeometryPreparer? prepareEditor,
        IReadOnlyList<string>? supportedFontFamilies,
        Func<string, double, FontWeight, bool, (bool Success, string? Error)>? prepareEditorFontFamily,
        bool replacesWholeSurface, TextBoxGeometryPreparer? prepareTextBox) : IUiRenderSession
    {
        public bool ReplacesWholeSurfaceIndependentlyOfPaintClip => replacesWholeSurface;
        public PlainTextPreparer? PrepareText => null;
        public InlineTextPreparer? PrepareInline => null;
        public TextEditorGeometryPreparer? PrepareEditor => prepareEditor;
        public IReadOnlyList<string> GetSupportedTextEditorFontFamilies() =>
            Array.AsReadOnly((supportedFontFamilies ?? Array.Empty<string>()).ToArray());
        public bool TryPrepareTextEditorFontFamily(string singleFamilyRequest, double fontSize, FontWeight weight,
            bool needsBold, out string? canonicalFamily, out string? error)
        {
            string? reportedFamily = supportedFontFamilies?.FirstOrDefault(name =>
                name.Equals(singleFamilyRequest, StringComparison.OrdinalIgnoreCase));
            if (reportedFamily is null)
            {
                canonicalFamily = null;
                error = $"The renderer does not report '{singleFamilyRequest}'.";
                return false;
            }
            if (prepareEditorFontFamily is null) { canonicalFamily = null; error = "No test font was configured."; return false; }
            var result = prepareEditorFontFamily(reportedFamily, fontSize, weight, needsBold);
            canonicalFamily = result.Success ? reportedFamily : null;
            error = result.Error;
            return result.Success;
        }
        public TextBoxGeometryPreparer? PrepareTextBox => prepareTextBox;
        public TextContentMeasurer? MeasureText => syntheticMeasurement
            ? (text, _, size, _, _, _, _, _) => new TextContentMetrics(text.Length * size * 0.5,
                text.Length * size * 0.5, size * 1.2)
            : null;
        public InlineTextMaxContentMeasurer? MeasureInlineMaxContent => null;
        public InlineTextIntrinsicMeasurer? MeasureInlineIntrinsic => null;
        public bool Draw(ICapturedDrawingFrame frame, ICapturedDrawingFrame? overlay,
            UiGeometrySnapshot geometry, UiNativePaintTarget? paintTarget)
            => drew(frame);
        public UiRetirementResult Retire() => new(UiRetirementState.Retired);
        public void Dispose() { }
    }

    private sealed class InspectableButton : Button
    {
        internal int ReadCount { get; private set; }
        internal bool DetachDuringInspection { get; set; }

        internal InspectableButton() : base("Inspect") { }

        protected override void DescribeInspection(ControlInspection inspection)
        {
            base.DescribeInspection(inspection);
            ReadCount++;
            inspection.Add("value", ReadCount);
            inspection.AddRegion("value-hit", new LogicalBounds(60, 10, 30, 20));
            if (DuplicateRegionDeclaration)
                inspection.AddRegion("value-hit", new LogicalBounds(60, 10, 30, 20));
            if (DetachDuringInspection && Parent is { } parent)
                parent.RemoveChild(this);
        }

        internal bool DuplicateRegionDeclaration { get; set; }
    }

    private sealed class ManyValueInspectableButton(int valueCount) : Button("Inspect")
    {
        protected override void DescribeInspection(ControlInspection inspection)
        {
            base.DescribeInspection(inspection);
            for (int index = 0; index < valueCount; index++)
                inspection.Add(CreateValueName(index), index);
        }

        private static string CreateValueName(int index) =>
            $"{index:D3}{new string('v', ControlInspectionLimits.MaximumNameLength - 3)}";
    }

    private sealed class RegionRating : CustomControl
    {
        internal int Score { get; private set; }
        internal int Maximum { get; } = 5;

        protected override CustomContentMeasurement MeasureIntrinsicContent(CustomControlMeasureInput input) =>
            new(0, 0, 32);

        protected override void BuildContentDrawing(CustomControlPaintInput input, CustomDrawingBuilder drawing)
        {
            foreach (var (_, _, cell) in StarCells(input.ContentBounds.Width, input.ContentBounds.Height))
                drawing.FillRectangle(cell, input.Styles.Color);
        }

        protected override void OnPointerActivated(CustomControlPointerPosition position)
        {
            Score = ValueAt(position.X, position.ContentWidth, position.ContentHeight);
            InvalidatePaint();
            base.OnPointerActivated(position);
        }

        protected override void DescribeInspection(ControlInspection inspection)
        {
            base.DescribeInspection(inspection);
            inspection.Add("Score", Score);
            if (inspection.ContentBounds is not { Width: > 0, Height: > 0 } content) return;

            foreach (var (_, name, cell) in StarCells(content.Width, content.Height))
                inspection.AddRegion(name, cell);
        }

        private IEnumerable<(int Value, string Name, LogicalBounds Bounds)> StarCells(double width, double height)
        {
            double cellWidth = width / Maximum;
            for (int index = 0; index < Maximum; index++)
                yield return (index + 1, $"star-{index + 1}", new LogicalBounds(index * cellWidth, 0,
                    index == Maximum - 1 ? width - index * cellWidth : cellWidth, height));
        }

        private int ValueAt(double x, double width, double height)
        {
            foreach (var (value, _, bounds) in StarCells(width, height))
                if (bounds.Contains(x, height / 2))
                    return value;
            return 0;
        }
    }

    private sealed class GeometryChangingControl(Action onCapture) : Control
    {
        internal int CaptureCount { get; private set; }

        internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default)
        {
            VerifyOwnerThread();
            CaptureCount++;
            if (CaptureCount == 1) onCapture();
            return new RectangleDrawing(new RgbaColor(1, 2, 3, 255));
        }
    }
}
