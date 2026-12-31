using System.Reflection;
using Gubb.UiPilot;
using Gubb.UiPilot.Protocol;
using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Layout;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
internal sealed class ManagedGubbTestSessionCoverageTests
{
    private const string CompletedDashboardSummary = """
Run: a1b2c3d4 · mode one post per update
Workload: 64 rows × 3 price columns · requested aggregate 24/s · 30s · seed 1 · 24 extra burst arrivals
Feed: normal completion · generated 200 (24.0/s over 8.3s)
Feed counts: scheduled 200 · generated 200 · accepted 200 · applied 200
Feed stops: update-post rejects 0 · inbox-wake rejects 0 · cap stops 0
Queue drain: 4.21 ms, complete
Schedule slip: p95 (retained prefix)/max 0.00/0.00 ms · 1 kept, 0 omitted
Admission cap: 0.00 ms
Cap depth: 0.00 ms
Oldest admitted age: 0.00 ms
Peak logical outstanding: 1/64
Latency: median/p95/max 0.00/0.00/0.00 ms · 1 kept, 0 omitted
Toggle use: motion on · flash off
Diagnostics: benchmark trace on · window timing off · timing monitor off
Geometry: starting content 960×600 logical px at 1.00× · resize/mixed yes
Frames: frames 30.00s, 100 successful host draws (3.3/s), 0 host draw retries, 0 thrown, 0 stopped in flight
Paint→draw: p95/max 0.00/0.00 ms
Build: test
""";

    [Test]
    public async Task Performance_capture_actions_use_only_the_main_window_capture_protocol()
    {
        var window = Window("owner", 1, "Owner");
        var summary = System.Text.Json.JsonSerializer.SerializeToElement(new
        {
            RendererMetricsAvailable = true,
            SuccessfulHostDraws = 3
        });
        var result = System.Text.Json.JsonSerializer.SerializeToElement(new TestingPerformanceCapture(
            "complete", "UiPilot.Runner", summary));
        var session = new ScriptedSession(new TestingObservation("ok", window)
        {
            PerformanceCapture = System.Text.Json.JsonSerializer.SerializeToElement(
                new TestingPerformanceCapture("complete", "UiPilot.Runner"))
        }, new TestingObservation("ok", window) { PerformanceCapture = result });
        var tester = new GubbTestWindow(session);

        await tester.BeginPerformanceCaptureAsync(NoCancellation);
        System.Text.Json.JsonElement observed = await tester.EndPerformanceCaptureAsync(NoCancellation);

        Assert.That(session.Requests.Select(request => request.PerformanceCaptureOperation),
            Is.EqualTo(new[] { "begin", "end" }));
        Assert.That(observed.GetProperty("status").GetString(), Is.EqualTo("complete"));
        Assert.That(observed.GetProperty("owner").GetString(), Is.EqualTo("UiPilot.Runner"));
        Assert.That(observed.GetProperty("summary").GetProperty("RendererMetricsAvailable").GetBoolean(), Is.True);
    }

    private static readonly CancellationToken NoCancellation = CancellationToken.None;

    [Test]
    public void SliderAdmissionRequiresMatchingFiniteThumbWidthAndInclusiveOffset()
    {
        static TestingSliderActionAdmission Admission(double? width, double? offset) =>
            new TestingSliderActionAdmission("ok", true, 1, 1, 20, 60)
            { ThumbWidth = width, GrabOffset = offset };

        Assert.That(GubbTestSession.HasValidSliderThumbAdmission(Admission(40, 20)), Is.True);
        Assert.That(GubbTestSession.HasValidSliderThumbAdmission(Admission(40, 40)), Is.True);
        Assert.That(GubbTestSession.HasValidSliderThumbAdmission(Admission(12, 13)), Is.False);
        Assert.That(GubbTestSession.HasValidSliderThumbAdmission(Admission(null, 1)), Is.False);
        Assert.That(GubbTestSession.HasValidSliderThumbAdmission(Admission(0, 0)), Is.False);
        Assert.That(GubbTestSession.HasValidSliderThumbAdmission(Admission(double.NaN, 0)), Is.False);
        Assert.That(GubbTestSession.HasValidSliderThumbAdmission(Admission(40, double.PositiveInfinity)), Is.False);
    }

    [Test]
    public async Task OwnedWindowControlStateCarriesClosedDropDownListSelection()
    {
        var scope = new TestingOwnedWindowScope("panel-root", 71, 3, "child-window", 42, null, 41, null);
        var list = new DropDownList([
            new DropDownOption("First", "first"),
            new DropDownOption("Second", "second")
        ], selectedIndex: 1);
        TestingControlValue value = GubbTestHost.GetTestingControlValue(list) ??
            throw new AssertionException("DropDownList value state was not exposed.");
        var childWindow = Window("child", 42, "Panel");
        var controlState = new TestingControlState(18, 2, childWindow.Revision, childWindow.Id,
            Enabled: true, Visible: true, Focused: true, PointerCandidateEligible: true,
            Bounds: new TestingBounds(0, 0, 20, 20), ClipBounds: new TestingBounds(0, 0, 20, 20))
        { Value = value };
        var session = new ScriptedSession(new TestingObservation("ok", childWindow,
            new TestingElement("choices", "DropDownList", null, true, true, true, null, false,
                10, 10, 0, 0, 20, 20))
        {
            ControlStateProtocol = TestingProtocol.ControlStateProtocolName,
            ControlState = controlState,
            OwnedWindow = scope
        });
        var child = new GubbTestWindow(session, ownedWindowScope: scope);

        GubbTestControlState observed = await child.ById("choices").ReadStateAsync(NoCancellation);

        Assert.That(observed.Value?.SelectedIndex, Is.EqualTo(1));
        Assert.That(observed.Value?.ItemCount, Is.EqualTo(2));
        Assert.That(observed.Value?.SelectedItem, Is.EqualTo("second"));
        Assert.That(observed.Value?.ContentRevision, Is.EqualTo(list.SelectionRevision));
        Assert.That(session.Requests.Single().OwnedWindow, Is.EqualTo(new TestingOwnedWindowRequest("scope",
            scope.RootId, scope.RootIdentity, scope.RootAttachment, scope.WindowId, scope.Handle,
            scope.SurfaceId, scope.OwnerHandle, scope.OwnerSurfaceId)));
        Assert.That(session.Steps().Single().InsertedInputEvents, Is.Zero);
        session.VerifyScriptComplete();
    }

    [Test]
    public async Task Owned_window_open_reuses_the_scope_verified_during_Wayland_focus_handoff()
    {
        var scope = new TestingOwnedWindowScope("panel-root", 71, 3, "child-window", null, 42, null, 41);
        var childWindow = Window("child-window", 0, "Panel") with { Host = "Wayland" };
        var session = new ScriptedSession(new TestingObservation("ok", childWindow,
            new TestingElement("start", "Button", "Start", true, true, false, null, false,
                10, 10, 0, 0, 20, 20))
        {
            OwnedWindow = scope
        })
        {
            AcceptOwnedWindowOpenerClicks = true,
            HandoffScopeToReturn = scope
        };

        GubbTestWindow child = await session.OpenOwnedWindowAsync("open-panel", "panel-root", NoCancellation);
        _ = await child.ById("start").ObserveForCaseAsync(NoCancellation);

        Assert.That(session.Requests.Single().OwnedWindow, Is.EqualTo(new TestingOwnedWindowRequest("scope",
            scope.RootId, scope.RootIdentity, scope.RootAttachment, scope.WindowId, scope.Handle,
            scope.SurfaceId, scope.OwnerHandle, scope.OwnerSurfaceId)));
        session.VerifyScriptComplete();
    }

    [Test]
    public async Task Owned_window_open_uses_normal_selection_when_opener_did_not_observe_handoff()
    {
        var scope = new TestingOwnedWindowScope("panel-root", 71, 3, "child-window", null, 42, null, 41);
        var session = new ScriptedSession(new TestingObservation("ok",
            Window("child-window", 0, "Panel") with { Host = "Wayland" })
        {
            OwnedWindow = scope
        })
        {
            AcceptOwnedWindowOpenerClicks = true
        };

        _ = await session.OpenOwnedWindowAsync("open-panel", "panel-root", NoCancellation);

        Assert.That(session.Requests.Single().OwnedWindow,
            Is.EqualTo(new TestingOwnedWindowRequest("select", "panel-root")));
        session.VerifyScriptComplete();
    }

    [Test]
    public async Task ClosingOwnedWindowRepeatsOnlyTheScopedObservationAfterAllowedLayoutWait()
    {
        var scope = new TestingOwnedWindowScope("panel-root", 71, 3, "child-window", 42, null, 41, null);
        var session = new ScriptedSession(
            new TestingObservation("not-ready", Detail: "Waiting for completed window layout.")
            {
                LayoutWaitAllowed = true
            },
            new TestingObservation("stale", Detail: "The pinned window retired."));

        await session.CloseOwnedWindowAsync(scope, NoCancellation);

        Assert.That(session.CloseRequests, Is.EqualTo(new[] { scope }));
        Assert.That(session.Requests, Has.Count.EqualTo(2));
        Assert.That(session.Requests.Select(request => request.OwnedWindow?.RootIdentity),
            Is.EqualTo(new long?[] { scope.RootIdentity, scope.RootIdentity }));
        Assert.That(session.Steps().Single().InsertedInputEvents, Is.Zero);
        session.VerifyScriptComplete();
    }

    [Test]
    public async Task StaleOwnedWindowClickIsRefusedBeforeInput()
    {
        var scope = new TestingOwnedWindowScope("panel-root", 71, 3, "child-window", 42, null, 41, null);
        var session = new ScriptedSession(new TestingObservation("stale",
            Detail: "The selected owned window has closed or its root has detached."))
        { ResolveClickRequests = true };
        var child = new GubbTestWindow(session, ownedWindowScope: scope);

        InvalidOperationException? error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await child.ById("start").ClickAsync(NoCancellation))!;

        Assert.That(error?.Message, Does.Contain("stale"));
        Assert.That(session.Requests.Single().OwnedWindow?.RootIdentity, Is.EqualTo(scope.RootIdentity));
        Assert.That(session.Requests.Single().OwnedWindow?.RootAttachment, Is.EqualTo(scope.RootAttachment));
        Assert.That(session.ClickCalls, Is.Empty);
        Assert.That(session.Steps().Single().AttemptedInputEvents, Is.Zero);
        Assert.That(session.Steps().Single().InsertedInputEvents, Is.Zero);
        Assert.Throws<InvalidOperationException>(() => session.VerifyScriptComplete());
    }

    [Test]
    public async Task ObservingStaleOwnedWindowClickAdmissionDoesNotBlockReplacementScopeActions()
    {
        var staleScope = new TestingOwnedWindowScope("panel-root", 71, 3, "child-window", 42, null, 41, null);
        var replacementScope = new TestingOwnedWindowScope("panel-root", 72, 4, "replacement-window", 43, null, 41, null);
        var replacementWindow = Window("replacement-window", 43, "Panel");
        var session = new ScriptedSession(
            new TestingObservation("stale", Detail: "The selected owned window has closed or its root has detached."),
            new TestingObservation("ok", replacementWindow,
                new TestingElement("status", "Label", "Ready", true, true, false, null, false,
                    10, 10, 0, 0, 20, 20))
            {
                OwnedWindow = replacementScope
            })
        { ResolveClickRequests = true };
        var stalePanel = new GubbTestWindow(session, ownedWindowScope: staleScope);
        var replacementPanel = new GubbTestWindow(session, ownedWindowScope: replacementScope);

        GubbTestStep refusal = await stalePanel.ObserveOwnedClickAdmissionAsync("start", NoCancellation);
        GubbTestElementObservation status = await replacementPanel.ById("status").ObserveForCaseAsync(NoCancellation);

        Assert.That(refusal.Status, Is.EqualTo("stale"));
        Assert.That(refusal.AttemptedInputEvents, Is.Zero);
        Assert.That(refusal.InsertedInputEvents, Is.Zero);
        Assert.That(status.Kind, Is.EqualTo("Label"));
        Assert.That(session.Requests[0].OwnedWindow?.RootIdentity, Is.EqualTo(staleScope.RootIdentity));
        Assert.That(session.Requests[1].OwnedWindow?.RootIdentity, Is.EqualTo(replacementScope.RootIdentity));
        Assert.That(session.Steps().Select(step => step.Phase), Is.All.EqualTo("complete"));
        session.VerifyScriptComplete();
    }

    [Test]
    public async Task ObservingLiveOwnedWindowClickAdmissionDoesNotSendInput()
    {
        var scope = new TestingOwnedWindowScope("panel-root", 71, 3, "child-window", 42, null, 41, null);
        var window = Window("child-window", 42, "Panel");
        var session = new ScriptedSession(new TestingObservation("ok", window,
            new TestingElement("start", "Button", "Start", true, true, true, null, false,
                10, 10, 0, 0, 20, 20))
        {
            OwnedWindow = scope
        });
        var child = new GubbTestWindow(session, ownedWindowScope: scope);

        GubbTestStep admission = await child.ObserveOwnedClickAdmissionAsync("start", NoCancellation);

        Assert.That(admission.Status, Is.EqualTo("ok"));
        Assert.That(session.ClickCalls, Is.Empty);
        Assert.That(admission.AttemptedInputEvents, Is.Zero);
        Assert.That(admission.InsertedInputEvents, Is.Zero);
        session.VerifyScriptComplete();
    }

    [Test]
    public void AttachReceipt_keeps_first_completed_arrow_action_when_same_exception_is_reused()
    {
        var error = new InvalidOperationException("The later assertion failed.");
        var step = new GubbTestStep("SplitButtonArrow", "save")
        {
            Phase = "arrow",
            AttemptedInputEvents = 2,
            InsertedInputEvents = 2
        };
        var completedReceipt = new GubbTestReceipt("failed", "script", error.Message,
            "gallery.exe", "D:/gallery", 42, 0, null, [step], false, false, [], "", "");
        var replacementReceipt = completedReceipt with
        {
            Steps = [new GubbTestStep("SplitButtonArrow", "save") { Phase = "assertion" }]
        };

        GubbTest.AttachReceipt(error, completedReceipt);
        GubbTest.AttachReceipt(error, replacementReceipt);

        GubbTestReceipt? attached = GubbTest.GetReceipt(error);
        Assert.That(attached, Is.SameAs(completedReceipt));
        Assert.That(attached!.Steps.Single().Phase, Is.EqualTo("arrow"));
        Assert.That(attached.Steps.Single().AttemptedInputEvents, Is.EqualTo(2));
        Assert.That(attached.Steps.Single().InsertedInputEvents, Is.EqualTo(2));
    }

    [Test]
    public async Task Terminal_escape_records_one_input_action_and_requests_close_after_delivery()
    {
        var session = new ScriptedSession { AcceptPresses = true };

        await new GubbTestWindow(session).PressTerminalEscapeAsync(NoCancellation);

        Assert.That(session.LastPressedKey, Is.EqualTo(GubbTestKey.Escape));
        Assert.That(session.LastPressedCode, Is.EqualTo((ushort)0x1B));
        Assert.That(session.TerminalCloseAttemptedDuringPress, Is.True);
        Assert.That(session.TerminalCloseRequestedDuringPress, Is.False);
        Assert.That(session.UserCloseAttempted, Is.True);
        Assert.That(session.UserCloseRequested, Is.True);
        Assert.That(session.Steps(), Has.Count.EqualTo(1));
        Assert.That(session.Steps().Single(), Is.EqualTo(new GubbTestStep("press", "Escape")
        {
            Phase = "complete",
            Status = "user-close-requested",
            AttemptedInputEvents = 2,
            InsertedInputEvents = 2
        }));
        session.VerifyScriptComplete();
    }

    [Test]
    public async Task Wheel_receipt_records_axis_and_signed_detents()
    {
        var session = new ScriptedSession();

        await new GubbTestWindow(session).ById("wheel-target")
            .WheelAsync(GubbTestWheelAxis.Horizontal, -3, NoCancellation);

        GubbTestStep step = session.Steps().Single();
        Assert.That(step.WheelAxis, Is.EqualTo("Horizontal"));
        Assert.That(step.WheelDetents, Is.EqualTo(-3));
        System.Text.Json.JsonElement receiptStep = System.Text.Json.JsonSerializer.SerializeToElement(step);
        Assert.That(receiptStep.GetProperty("WheelAxis").GetString(), Is.EqualTo("Horizontal"));
        Assert.That(receiptStep.GetProperty("WheelDetents").GetInt32(), Is.EqualTo(-3));

        System.Text.Json.JsonElement ordinaryStep = System.Text.Json.JsonSerializer.SerializeToElement(new GubbTestStep("click", "target"));
        Assert.That(ordinaryStep.TryGetProperty("WheelAxis", out _), Is.False);
        Assert.That(ordinaryStep.TryGetProperty("WheelDetents", out _), Is.False);
    }

    [Test]
    public void Slider_maximum_check_requires_the_delivered_arrow_before_the_next_reset()
    {
        Assembly runner = Assembly.Load("Gubb.UiPilot.Runner");
        Type sliderCase = runner.GetType("SliderValueCase", throwOnError: true)!;
        MethodInfo check = sliderCase.GetMethod("RequireMaximumArrowDelivered", BindingFlags.Static | BindingFlags.NonPublic)!;

        var tenArrowsOnly = SliderReceipt(SliderArrowSteps(10)
            .Append(new GubbTestStep("expect text", "readout") { ExpectedText = "Value: 100" }).ToArray());
        InvalidOperationException missingArrow = InvokeSliderMaximumCheck(check, tenArrowsOnly);

        Assert.That(GubbTest.GetReceipt(missingArrow), Is.SameAs(tenArrowsOnly));
        Assert.That(missingArrow.Message, Does.Contain("phase=missing"));

        var deliveredBoundaryArrow = SliderReceipt(SliderArrowSteps(10)
            .Append(new GubbTestStep("expect text", "readout") { ExpectedText = "Value: 100" })
            .Append(new GubbTestStep("press Slider arrow", "slider")
            {
                Phase = "complete",
                AttemptedInputEvents = 2,
                InsertedInputEvents = 2
            }).ToArray());

        Assert.DoesNotThrow(() => check.Invoke(null, [deliveredBoundaryArrow]));

        var arrowAfterReset = SliderReceipt(SliderArrowSteps(10)
            .Append(new GubbTestStep("expect text", "readout") { ExpectedText = "Value: 100" })
            .Append(new GubbTestStep("click", "slider-default-range"))
            .Append(new GubbTestStep("press Slider arrow", "slider")
            {
                Phase = "complete",
                AttemptedInputEvents = 2,
                InsertedInputEvents = 2
            }).ToArray());
        InvalidOperationException resetBoundaryArrow = InvokeSliderMaximumCheck(check, arrowAfterReset);

        Assert.That(GubbTest.GetReceipt(resetBoundaryArrow), Is.SameAs(arrowAfterReset));
        Assert.That(resetBoundaryArrow.Message, Does.Contain("phase=missing"));
    }

    [Test]
    public void Stale_tag_action_requires_a_delivered_click_and_normal_child_close()
    {
        Assembly runner = Assembly.Load("Gubb.UiPilot.Runner");
        Type sampleActions = runner.GetType("SampleActionsCase", throwOnError: true)!;
        MethodInfo check = sampleActions.GetMethod("IsExpectedStaleTagAction", BindingFlags.Static | BindingFlags.NonPublic)!;

        GubbTestStep[] steps =
        [
            new GubbTestStep("click inspected target", "remove-tag-2")
            {
                Phase = "complete",
                Status = "ok",
                ElementKind = "Button",
                AttemptedInputEvents = 2,
                InsertedInputEvents = 2
            },
            new GubbTestStep("inspect live window", "tag-editor") { Phase = "complete", Status = "ok" },
            new GubbTestStep("click inspected target", "remove-tag-2")
            {
                Phase = "locate click target",
                Status = "stale"
            }
        ];
        GubbTestReceipt receipt = new("failed", "script", "The old exact target was stale.",
            "gallery.exe", "D:/gallery", 42, 0, null, steps, true, false, [], "", "");
        bool Expected(GubbTestReceipt candidate) => check.Invoke(null, [candidate]) is true;

        Assert.That(Expected(receipt), Is.True);
        Assert.That(Expected(receipt with { CloseRequested = false }), Is.False);
        Assert.That(Expected(receipt with { UserCloseRequested = true }), Is.False);
        Assert.That(Expected(receipt with { ForcedTermination = true }), Is.False);
        Assert.That(Expected(receipt with { ChildExitCode = 1 }), Is.False);
        Assert.That(Expected(receipt with { Outcome = "passed" }), Is.False);
        Assert.That(Expected(receipt with { Phase = "cleanup" }), Is.False);

        Assert.That(Expected(receipt with
        {
            Steps = [steps[0] with { Status = "stale" }, steps[1], steps[2]]
        }), Is.False);
        Assert.That(Expected(receipt with
        {
            Steps = [steps[0], steps[1], steps[2] with { Phase = "complete" }]
        }), Is.False);
        Assert.That(Expected(receipt with
        {
            Steps = [steps[0], steps[1], steps[2] with { Status = "ok" }]
        }), Is.False);
        Assert.That(Expected(receipt with
        {
            Steps = [steps[0] with { Locator = "different-remove" }, steps[1], steps[2]]
        }), Is.False);
        Assert.That(Expected(receipt with
        {
            Steps = [steps[0] with { InsertedInputEvents = 1 }, steps[1], steps[2]]
        }), Is.False);
        Assert.That(Expected(receipt with
        {
            Steps = [steps[0] with { AttemptedInputEvents = 0, InsertedInputEvents = 0 }, steps[1], steps[2]]
        }), Is.False);
        Assert.That(Expected(receipt with
        {
            Steps = [steps[0], steps[1] with { Locator = "other-scope" }, steps[2]]
        }), Is.False);
        Assert.That(Expected(receipt with
        {
            Steps = [steps[0], steps[1], steps[2] with { Locator = "different-remove" }]
        }), Is.False);
        Assert.That(Expected(receipt with
        {
            Steps = [steps[0], steps[1], steps[2] with { AttemptedInputEvents = 2, InsertedInputEvents = 0 }]
        }), Is.False);
    }

    [Test]
    public void Dashboard_panel_receipt_requires_the_same_completed_run_and_real_draws()
    {
        Assembly runner = Assembly.Load("Gubb.UiPilot.Runner");
        Type caseType = runner.GetType("DashboardPanelCase", throwOnError: true)!;
        object dashboardCase = Activator.CreateInstance(caseType, nonPublic: true)!;
        FieldInfo latestReceipt = caseType.GetField("_completedPanelReceipt", BindingFlags.Instance | BindingFlags.NonPublic)!;
        MethodInfo verify = caseType.GetMethod("VerifyReceipt", BindingFlags.Instance | BindingFlags.NonPublic)!;
        MethodInfo readWorkloadFacts = caseType.GetMethod("ReadWorkloadFacts", BindingFlags.Static | BindingFlags.NonPublic)!;
        const string typingFixture = "updates retained";
        const string changedTypingFixture = "actions retained";
        Assert.That(changedTypingFixture.Length, Is.EqualTo(typingFixture.Length));
        Assert.That(changedTypingFixture, Is.Not.EqualTo(typingFixture));

        const string summary = CompletedDashboardSummary;
        latestReceipt.SetValue(dashboardCase, summary);
        var workloadFacts = (IReadOnlyDictionary<string, string>)readWorkloadFacts.Invoke(null,
            [summary, typingFixture])!;
        Assert.That(workloadFacts["mode"], Is.EqualTo("one post per update"));
        Assert.That(workloadFacts["rows"], Is.EqualTo("64"));
        Assert.That(workloadFacts["priceColumns"], Is.EqualTo("3"));
        Assert.That(workloadFacts["extraBurstArrivals"], Is.EqualTo("24"));
        Assert.That(workloadFacts["scheduled"], Is.EqualTo("200"));
        Assert.That(workloadFacts["applied"], Is.EqualTo("200"));
        Assert.That(workloadFacts["queueDrainOutcome"], Is.EqualTo("complete"));
        Assert.That(workloadFacts["resizeMixed"], Is.EqualTo("yes"));
        Assert.That(workloadFacts["typingFixture"], Is.EqualTo(typingFixture));
        Assert.That(workloadFacts["benchmarkTrace"], Is.EqualTo("on"));
        Assert.That(workloadFacts["windowTiming"], Is.EqualTo("off"));
        Assert.That(workloadFacts["timingMonitor"], Is.EqualTo("off"));
        var oldReceiptFacts = (IReadOnlyDictionary<string, string>)readWorkloadFacts.Invoke(null,
            [summary.Replace("\r\n", "\n", StringComparison.Ordinal)
                .Replace("Diagnostics: benchmark trace on · window timing off · timing monitor off\n", "", StringComparison.Ordinal),
                typingFixture])!;
        Assert.That(oldReceiptFacts["benchmarkTrace"], Is.EqualTo("unavailable"));
        var changedTypingFacts = (IReadOnlyDictionary<string, string>)readWorkloadFacts.Invoke(null,
            [summary, changedTypingFixture])!;
        Assert.That(changedTypingFacts["typingFixture"], Is.Not.EqualTo(workloadFacts["typingFixture"]));
        Assert.That(changedTypingFacts["typingFixture"], Is.EqualTo(changedTypingFixture));
        Assert.That(workloadFacts.Values, Does.Not.Contain("4.21 ms, complete"));
        Assert.DoesNotThrow(() => readWorkloadFacts.Invoke(null,
            [summary.Replace("\n", "\r\n", StringComparison.Ordinal), typingFixture]));
        TargetInvocationException malformedWorkload = Assert.Throws<TargetInvocationException>(() =>
            readWorkloadFacts.Invoke(null,
                [summary.Replace("scheduled 200", "scheduled many", StringComparison.Ordinal), typingFixture]))!;
        Assert.That(malformedWorkload.InnerException, Is.TypeOf<InvalidDataException>());
        Assert.That(malformedWorkload.InnerException!.Message, Does.Contain("invalid feed counts line"));
        TargetInvocationException malformedDiagnostics = Assert.Throws<TargetInvocationException>(() =>
            readWorkloadFacts.Invoke(null,
                [summary.Replace("benchmark trace on", "benchmark trace maybe", StringComparison.Ordinal), typingFixture]))!;
        Assert.That(malformedDiagnostics.InnerException, Is.TypeOf<InvalidDataException>());
        Assert.That(malformedDiagnostics.InnerException!.Message, Does.Contain("invalid diagnostics line"));
        GubbTestReceipt receipt = DashboardReceipt(summary,
            [new GubbTestStep("observe owned-window click admission", "start")
            {
                Phase = "locate click target",
                Status = "stale",
                Error = "Observation returned 'stale'. The selected owned window has closed or its root has detached.",
                AttemptedInputEvents = 0,
                InsertedInputEvents = 0
            }]);

        Assert.DoesNotThrow(() => verify.Invoke(dashboardCase, ["dashboard-panel", receipt]));
        Assert.Throws<TargetInvocationException>(() => verify.Invoke(dashboardCase,
            ["dashboard-panel", receipt with
            {
                Steps = [receipt.Steps.Single() with { AttemptedInputEvents = 2 }]
            }]));
        Assert.Throws<TargetInvocationException>(() => verify.Invoke(dashboardCase,
            ["dashboard-panel", receipt with
            {
                Steps = [receipt.Steps.Single() with { Status = "ok" }]
            }]));
        Assert.DoesNotThrow(() => verify.Invoke(dashboardCase,
            ["dashboard-panel", receipt with { StandardOutput = CorruptDashboardSeparators(summary) }]));
        Assert.Throws<TargetInvocationException>(() => verify.Invoke(dashboardCase,
            ["dashboard-panel", receipt with { StandardOutput = summary.Replace("Queue drain: 4.21 ms, complete", "Queue drain: 4.21 ms, incomplete", StringComparison.Ordinal) }]));
        Assert.Throws<TargetInvocationException>(() => verify.Invoke(dashboardCase,
            ["dashboard-panel", receipt with { StandardOutput = summary.Replace("successful host draws", "missing host draws", StringComparison.Ordinal) }]));

        const string monitorRunning = "Timing monitor running; source thread differs from monitor thread 9";
        const string monitorCleared = "Timing monitor title close cleared the requested-open state";
        const string monitorTitleClose = "Timing monitor title close on thread 9";
        const string monitorRetired = "Timing monitor retired on thread 9";
        GubbTestReceipt waylandMonitorReceipt = DashboardReceipt(
            $"{monitorRunning}\n{monitorCleared}\n{monitorTitleClose}\n{monitorRetired}", [], host: "Wayland");
        Assert.DoesNotThrow(() => verify.Invoke(dashboardCase, ["dashboard-timing-monitor", waylandMonitorReceipt]));
        Assert.Throws<TargetInvocationException>(() => verify.Invoke(dashboardCase,
            ["dashboard-timing-monitor", waylandMonitorReceipt with
            {
                StandardOutput = waylandMonitorReceipt.StandardOutput.Replace(monitorTitleClose, "", StringComparison.Ordinal)
            }]));

        GubbTestReceipt win32MonitorReceipt = DashboardReceipt($"{monitorRunning}\n{monitorRetired}", [], host: "Win32");
        Assert.DoesNotThrow(() => verify.Invoke(dashboardCase, ["dashboard-timing-monitor", win32MonitorReceipt]));

        const string boundedSummary = """
Run: f9e8d7c6 · mode bounded FIFO inbox
Workload: 64 rows × 3 price columns · requested aggregate 24/s · 30s · seed 1 · 24 extra burst arrivals
Feed: normal completion · generated 200 (24.0/s over 8.3s)
Feed counts: scheduled 200 · generated 200 · accepted 200 · applied 200
Feed stops: update-post rejects 0 · inbox-wake rejects 0 · cap stops 0
Queue drain: 4.21 ms, complete
Schedule slip: p95 (retained prefix)/max 0.00/0.00 ms · 1 kept, 0 omitted
Admission cap: 0.00 ms
Cap depth: 0.00 ms
Oldest admitted age: 0.00 ms
Peak logical outstanding: 1/64
Latency: median/p95/max 0.00/0.00/0.00 ms · 1 kept, 0 omitted
Toggle use: motion off · flash off
Geometry: starting content 960×600 logical px at 1.00× · resize/mixed no
Frames: frames 30.00s, 100 successful host draws (3.3/s), 0 host draw retries, 0 thrown, 0 stopped in flight
Build: test
""";
        latestReceipt.SetValue(dashboardCase, boundedSummary);
        Assert.DoesNotThrow(() => verify.Invoke(dashboardCase,
            ["dashboard-panel-bounded-inbox-flashes-off", DashboardReceipt(boundedSummary, [])]));
        Assert.Throws<TargetInvocationException>(() => verify.Invoke(dashboardCase,
            ["dashboard-panel-bounded-inbox-flashes-off", DashboardReceipt(
                boundedSummary.Replace("Toggle use: motion off · flash off", "Toggle use: motion on · flash off", StringComparison.Ordinal), [])]));

        string motionAndFlashesSummary = boundedSummary.Replace(
            "Toggle use: motion off · flash off", "Toggle use: motion on · flash on", StringComparison.Ordinal);
        latestReceipt.SetValue(dashboardCase, motionAndFlashesSummary);
        Assert.DoesNotThrow(() => verify.Invoke(dashboardCase,
            ["dashboard-panel-bounded-inbox-motion-flashes-on", DashboardReceipt(motionAndFlashesSummary, [])]));
        Assert.Throws<TargetInvocationException>(() => verify.Invoke(dashboardCase,
            ["dashboard-panel-bounded-inbox-motion-flashes-on", DashboardReceipt(
                motionAndFlashesSummary.Replace("Toggle use: motion on · flash on", "Toggle use: motion off · flash on", StringComparison.Ordinal), [])]));
    }

    [TestCase("complete", 100, true)]
    [TestCase("incomplete", 100, false)]
    [TestCase("complete", 0, false)]
    public async Task Dashboard_live_completion_wait_requires_a_drained_queue_and_successful_draws(
        string queueOutcome, int drawCount, bool expectedSuccess)
    {
        string summary = CompletedDashboardSummary
            .Replace("Queue drain: 4.21 ms, complete", $"Queue drain: 4.21 ms, {queueOutcome}", StringComparison.Ordinal)
            .Replace("100 successful host draws", $"{drawCount} successful host draws", StringComparison.Ordinal);
        var session = new ScriptedSession(
            new TestingObservation("ok", Window("owner", 1, "Owner"),
                new TestingElement("status", "Label", null, true, true, false, "normal completion", true,
                    null, null, 0, 0, 180, 20)),
            new TestingObservation("ok", Window("owner", 1, "Owner"),
                new TestingElement("receipt", "TextEditor", null, true, true, false, summary, true,
                    null, null, 0, 0, 500, 300))
            {
                TextStateProtocol = TestingProtocol.TextStateProtocolName,
                TextState = new TestingTextState("TextEditor", false, false)
                {
                    Text = summary,
                    TextLength = summary.Length,
                    CaretIndex = 0,
                    SelectionStart = 0,
                    SelectionLength = 0
                }
            });
        MethodInfo wait = Assembly.Load("Gubb.UiPilot.Runner")
            .GetType("DashboardPanelCase", throwOnError: true)!
            .GetMethod("WaitForCompletedReceiptAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
        var pending = (Task<string>)wait.Invoke(null,
            [new GubbTestWindow(session), "one post per update", TimeSpan.Zero, NoCancellation])!;

        if (expectedSuccess)
            Assert.That(await pending, Is.EqualTo(summary));
        else
            await Assert.ThrowsAsync<InvalidDataException>(async () => await pending);
        Assert.That(session.Requests.Select(request => request.Id), Is.EqualTo(new[] { "status", "receipt" }));
    }

    [Test]
    public void Dashboard_owner_close_receipt_identifies_its_interrupted_run_and_keeps_independent_counts()
    {
        Assembly runner = Assembly.Load("Gubb.UiPilot.Runner");
        Type caseType = runner.GetType("DashboardPanelCase", throwOnError: true)!;
        object dashboardCase = Activator.CreateInstance(caseType, nonPublic: true)!;
        FieldInfo latestReceipt = caseType.GetField("_completedPanelReceipt", BindingFlags.Instance | BindingFlags.NonPublic)!;
        MethodInfo verify = caseType.GetMethod("VerifyReceipt", BindingFlags.Instance | BindingFlags.NonPublic)!;
        latestReceipt.SetValue(dashboardCase, CompletedDashboardSummary);
        const string stdout = CompletedDashboardSummary + """
Close receipt · accepted/applied 72/68
Run: e5f6a7b8 · mode bounded FIFO inbox
Workload: 64 rows × 3 price columns · requested aggregate 24/s · 30s · seed 1 · 24 extra burst arrivals
Feed: early close · generated 80 (24.0/s over 3.3s)
Feed counts: scheduled 80 · generated 80 · accepted 72 · applied 68
Toggle use: motion off · flash on
Frames: frames 3.30s, 14 successful host draws (4.2/s), 0 host draw retries, 0 thrown, 0 stopped in flight
""";

        Assert.DoesNotThrow(() => verify.Invoke(dashboardCase,
            ["dashboard-panel-close-owner", DashboardReceipt(CorruptDashboardSeparators(stdout), [],
                closeRequested: false, userCloseRequested: true, host: "Win32")]));
        Assert.DoesNotThrow(() => verify.Invoke(dashboardCase,
            ["dashboard-panel-close-owner", DashboardReceipt(stdout, [],
                closeRequested: true, userCloseRequested: true, host: "Wayland")]));
        Assert.Throws<TargetInvocationException>(() => verify.Invoke(dashboardCase,
            ["dashboard-panel-close-owner", DashboardReceipt(stdout, [],
                closeRequested: false, userCloseRequested: true, host: "Wayland")]));
        Assert.Throws<TargetInvocationException>(() => verify.Invoke(dashboardCase,
            ["dashboard-panel-close-owner", DashboardReceipt(stdout, [],
                closeRequested: true, userCloseRequested: false, host: "Wayland")]));
        Assert.Throws<TargetInvocationException>(() => verify.Invoke(dashboardCase,
            ["dashboard-panel-close-owner", DashboardReceipt(
                stdout.Replace(CompletedDashboardSummary, string.Empty, StringComparison.Ordinal), [],
                closeRequested: false, userCloseRequested: true)]));
        Assert.Throws<TargetInvocationException>(() => verify.Invoke(dashboardCase,
            ["dashboard-panel-close-owner", DashboardReceipt(
                stdout.Replace("Queue drain: 4.21 ms, complete", "Queue drain: 4.21 ms, incomplete", StringComparison.Ordinal), [],
                closeRequested: false, userCloseRequested: true)]));
        Assert.Throws<TargetInvocationException>(() => verify.Invoke(dashboardCase,
            ["dashboard-panel-close-owner", DashboardReceipt(stdout, [])]));
        Assert.Throws<TargetInvocationException>(() => verify.Invoke(dashboardCase,
            ["dashboard-panel-close-owner", DashboardReceipt(stdout.Replace("accepted/applied 72/68", "accepted/applied 68/72", StringComparison.Ordinal), [],
                closeRequested: false, userCloseRequested: true)]));
        Assert.Throws<TargetInvocationException>(() => verify.Invoke(dashboardCase,
            ["dashboard-panel-close-owner", DashboardReceipt(stdout.Replace("e5f6a7b8", "a1b2c3d4", StringComparison.Ordinal), [],
                closeRequested: false, userCloseRequested: true)]));
    }

    private static GubbTestReceipt DashboardReceipt(string standardOutput, IReadOnlyList<GubbTestStep> steps,
        bool closeRequested = true, bool userCloseRequested = false, string? host = null) =>
        new("passed", "complete", null, "Gubb.LiveDashboard.exe", "D:/LiveDashboard", 42, 0,
            null, steps, closeRequested, false, [], standardOutput, string.Empty)
        {
            UserCloseRequested = userCloseRequested,
            Window = host is null ? null : new GubbTestWindowInfo("dashboard", host == "Win32" ? 1 : 0,
                host, "Vulkan", "Gubb-drawn", "Live Dashboard", 1, 0, 0, 800, 600, 800, 600, "unavailable")
        };

    private static string CorruptDashboardSeparators(string receipt) => receipt
        .Replace(" · ", " \uFFFD ", StringComparison.Ordinal)
        .Replace("×", "\uFFFD", StringComparison.Ordinal)
        .Replace("Paint→draw: p95/max", "Paint?draw: p95/max", StringComparison.Ordinal);

    private static GubbTestStep[] SliderArrowSteps(int count) => Enumerable.Range(0, count)
        .Select(_ => new GubbTestStep("press Slider arrow", "slider")
        {
            Phase = "complete",
            AttemptedInputEvents = 2,
            InsertedInputEvents = 2
        })
        .ToArray();

    private static GubbTestReceipt SliderReceipt(params GubbTestStep[] steps) => new("failed", "script",
        "The runner assertion failed.", "gallery.exe", "D:/gallery", 42, 0, null, steps,
        false, false, [], "", "");

    private static InvalidOperationException InvokeSliderMaximumCheck(MethodInfo check, GubbTestReceipt receipt)
    {
        TargetInvocationException error = Assert.Throws<TargetInvocationException>(() => check.Invoke(null, [receipt]))!;
        return (InvalidOperationException)error.InnerException!;
    }

    [TestCase("Calendar", false)]
    [TestCase("DatePicker", false)]
    [TestCase("DatePicker", true)]
    public async Task CalendarDateStateReturnsCanonicalTypedFactsForClosedAndOpenPopup(string kind, bool popupOpen)
    {
        bool hasMapping = kind == "Calendar" || popupOpen;
        var session = new ScriptedSession(CalendarDateObservation(kind, popupOpen,
            selectedDate: "2026-11-23", displayMonth: hasMapping ? "2026-11-01" : null,
            calendarSelectedDate: hasMapping ? "2026-11-23" : "",
            candidateDate: hasMapping ? "2026-11-24" : null));

        GubbTestCalendarDateState state = await new GubbTestWindow(session).CalendarDate("dates")
            .ReadStateAsync(NoCancellation);

        Assert.That(state.Kind, Is.EqualTo(kind));
        Assert.That(state.SelectedDate, Is.EqualTo(new DateOnly(2026, 11, 23)));
        Assert.That(state.MinimumDate, Is.EqualTo(new DateOnly(2020, 1, 1)));
        Assert.That(state.MaximumDate, Is.EqualTo(new DateOnly(2030, 12, 31)));
        Assert.That(state.PopupGeneration, Is.EqualTo(popupOpen ? 4L : null));
        Assert.That(state.MappingRevision, Is.EqualTo(hasMapping ? 8L : null));
        Assert.That(state.DisplayMonth, Is.EqualTo(hasMapping ? new DateOnly(2026, 11, 1) : null));
        Assert.That(state.CalendarSelectedDate, Is.EqualTo(hasMapping ? new DateOnly(2026, 11, 23) : null));
        Assert.That(state.CandidateDate, Is.EqualTo(hasMapping ? new DateOnly(2026, 11, 24) : null));
        Assert.That(session.Requests.Single().CalendarDateProtocol, Is.EqualTo(TestingProtocol.CalendarDateProtocolName));
        Assert.That(session.Requests.Single().Id, Is.EqualTo("dates"));
        Assert.That(session.Steps().Single().AttemptedInputEvents, Is.Zero);
        if (kind == "DatePicker" && !popupOpen)
            Assert.Throws<InvalidOperationException>(() => new GubbTestWindow(session).CalendarDate("dates")
                .Day(state, new DateOnly(2026, 11, 23)));
        session.VerifyScriptComplete();
    }

    [Test]
    public async Task CalendarDateStateRetriesNotReadyWithoutInputAndReturnsTheNextExactState()
    {
        var waiting = new TestingObservation("not-ready")
        {
            CalendarDateProtocol = TestingProtocol.CalendarDateProtocolName
        };
        var session = new ScriptedSession(waiting,
            CalendarDateObservation("DatePicker", false, selectedDate: "2026-11-23", displayMonth: null));

        GubbTestCalendarDateState state = await new GubbTestWindow(session).CalendarDate("dates")
            .ReadStateAsync(NoCancellation);

        Assert.That(state.Kind, Is.EqualTo("DatePicker"));
        Assert.That(state.SelectedDate, Is.EqualTo(new DateOnly(2026, 11, 23)));
        Assert.That(session.Requests, Has.Count.EqualTo(2));
        Assert.That(session.Requests.Select(request => (request.Id, request.CalendarDateProtocol)),
            Is.All.EqualTo(("dates", TestingProtocol.CalendarDateProtocolName)));
        Assert.That(session.Steps(), Has.Count.EqualTo(1));
        Assert.That(session.Steps().Single().Status, Is.EqualTo("ok"));
        Assert.That(session.Steps().Single().AttemptedInputEvents, Is.Zero);
        Assert.That(session.Steps().Single().InsertedInputEvents, Is.Zero);
        session.VerifyScriptComplete();
    }

    [TestCase(true, false)]
    [TestCase(false, true)]
    [TestCase(true, true)]
    [TestCase(false, false)]
    public async Task TextEditorScrollObservationAcceptsIndependentlyPresentTrackAndThumb(bool hasTrack, bool hasThumb)
    {
        TestingGeometry geometry = new(10, 20, 8, 90, 10, 20, 8, 90);
        var snapshot = new TestingTextEditorScrollState(0, 0, 160, 100, 0, 0, 160, 100,
            0, 40, 5, 6, 3, 4, 0, 0, string.Empty)
        {
            VerticalBarVisible = true,
            VerticalTrack = hasTrack ? geometry : null,
            VerticalThumb = hasThumb ? geometry with { Top = 30, Height = 20 } : null
        };
        var observation = new TestingObservation("ok", Window("owner", 41, "Owner"),
            new TestingElement("editor", "TextEditor", null, true, true, false, null, false,
                null, null, 0, 0, 160, 100))
        {
            TextEditorScrollProtocol = TestingProtocol.TextEditorScrollDriverProtocolName,
            TextEditorScroll = snapshot
        };
        var session = new ScriptedSession(observation);

        GubbTestTextEditorScrollState state = await new GubbTestWindow(session).ById("editor")
            .ReadTextEditorScrollAsync(NoCancellation);

        Assert.That(state.VerticalBarVisible, Is.True);
        Assert.That(state.VerticalBar, Is.EqualTo(hasTrack && hasThumb
            ? new GubbTestTextEditorScrollBar(
                new GubbTestGeometry(10, 20, 8, 90, 10, 20, 8, 90),
                new GubbTestGeometry(10, 30, 8, 20, 10, 20, 8, 90))
            : null));
        Assert.That(session.Requests.Single().TextEditorScrollProtocol,
            Is.EqualTo(TestingProtocol.TextEditorScrollDriverProtocolName));
        Assert.That(session.Steps().Single().AttemptedInputEvents, Is.Zero);
        Assert.That(session.Steps().Single().InsertedInputEvents, Is.Zero);
        session.VerifyScriptComplete();
    }

    [TestCase("track")]
    [TestCase("thumb")]
    public async Task TextEditorScrollObservationRejectsMalformedPresentBarWithoutInput(string part)
    {
        TestingGeometry valid = new(10, 20, 8, 90, 10, 20, 8, 90);
        TestingGeometry malformed = valid with { Width = 0 };
        var snapshot = new TestingTextEditorScrollState(0, 0, 160, 100, 0, 0, 160, 100,
            0, 40, 5, 6, 3, 4, 0, 0, string.Empty)
        {
            VerticalBarVisible = true,
            VerticalTrack = part == "track" ? malformed : null,
            VerticalThumb = part == "thumb" ? malformed : null
        };
        var observation = new TestingObservation("ok", Window("owner", 41, "Owner"),
            new TestingElement("editor", "TextEditor", null, true, true, false, null, false,
                null, null, 0, 0, 160, 100))
        {
            TextEditorScrollProtocol = TestingProtocol.TextEditorScrollDriverProtocolName,
            TextEditorScroll = snapshot
        };
        var session = new ScriptedSession(observation);

        await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await new GubbTestWindow(session).ById("editor").ReadTextEditorScrollAsync(NoCancellation));

        Assert.That(session.Steps().Single().Error, Does.Contain("invalid TextEditor scrollbar geometry"));
        Assert.That(session.Steps().Single().AttemptedInputEvents, Is.Zero);
        Assert.That(session.Steps().Single().InsertedInputEvents, Is.Zero);
        Assert.Throws<InvalidDataException>(() => session.VerifyScriptComplete());
    }

    [Test]
    public async Task CalendarDateLocatorChecksExactTargetAndRejectsForeignWrapperLocally()
    {
        var session = new ScriptedSession(
            CalendarDateObservation("DatePicker", true, selectedDate: "2026-11-23", displayMonth: "2026-11-01"),
            CalendarDateObservation("DatePicker", true, selectedDate: "2026-11-23", displayMonth: "2026-11-01",
                admission: true),
            CalendarDateObservation("DatePicker", true, selectedDate: "2026-11-23", displayMonth: "2026-12-01",
                admission: false, mappingRevision: 9));
        GubbTestCalendarDate dates = new GubbTestWindow(session).CalendarDate("dates");
        GubbTestCalendarDateState state = await dates.ReadStateAsync(NoCancellation);
        GubbTestCalendarDateLocator locator = dates.Day(state, new DateOnly(2026, 11, 23));

        Assert.That(await new GubbTestWindow(session).CalendarDate("other").IsCurrentAsync(locator, NoCancellation), Is.False);
        Assert.That(session.Requests, Has.Count.EqualTo(1), "a locator from another exact ID must be refused locally");
        Assert.That(await dates.IsCurrentAsync(locator, NoCancellation), Is.True);
        Assert.That(await dates.IsCurrentAsync(locator, NoCancellation), Is.False);
        TestingRequest request = session.Requests[1];
        Assert.That(request.Id, Is.EqualTo("dates"));
        Assert.That(request.CalendarDateProtocol, Is.EqualTo(TestingProtocol.CalendarDateProtocolName));
        TestingCalendarDateTarget oldTarget = new(73, 2, 4, 8, "owner", "2026-11-01", "2026-11-23");
        Assert.That(request.CalendarDateTarget, Is.EqualTo(oldTarget));
        Assert.That(session.Requests[2].CalendarDateTarget, Is.EqualTo(oldTarget));
        session.VerifyScriptComplete();
    }

    [TestCase("closed")]
    [TestCase("unsupported")]
    public async Task CalendarDateLocatorReturnsFalseForVerifiedTerminalStatus(string status)
    {
        var terminal = new TestingObservation(status, Window("owner", 1, "Owner"))
        {
            CalendarDateProtocol = TestingProtocol.CalendarDateProtocolName
        };
        var session = new ScriptedSession(
            CalendarDateObservation("DatePicker", true, selectedDate: "2026-11-23", displayMonth: "2026-11-01"),
            terminal);
        GubbTestCalendarDate dates = new GubbTestWindow(session).CalendarDate("dates");
        GubbTestCalendarDateState state = await dates.ReadStateAsync(NoCancellation);
        GubbTestCalendarDateLocator locator = dates.Day(state, new DateOnly(2026, 11, 23));

        Assert.That(await dates.IsCurrentAsync(locator, NoCancellation), Is.False);
        Assert.That(session.Requests, Has.Count.EqualTo(2));
        Assert.That(session.Requests[1].CalendarDateTarget,
            Is.EqualTo(new TestingCalendarDateTarget(73, 2, 4, 8, "owner", "2026-11-01", "2026-11-23")));
        Assert.That(session.Steps().SelectMany(step => new[] { step.AttemptedInputEvents, step.InsertedInputEvents }),
            Is.All.Zero);
        session.VerifyScriptComplete();
    }

    [Test]
    public async Task CalendarDateLocatorRejectsMalformedTerminalIdentityWithoutInput()
    {
        var malformed = new TestingObservation("unsupported", Window("successor", 2, "Owner"))
        {
            CalendarDateProtocol = TestingProtocol.CalendarDateProtocolName
        };
        var session = new ScriptedSession(
            CalendarDateObservation("DatePicker", true, selectedDate: "2026-11-23", displayMonth: "2026-11-01"),
            malformed);
        GubbTestCalendarDate dates = new GubbTestWindow(session).CalendarDate("dates");
        GubbTestCalendarDateState state = await dates.ReadStateAsync(NoCancellation);
        GubbTestCalendarDateLocator locator = dates.Day(state, new DateOnly(2026, 11, 23));

        await Assert.ThrowsAsync<InvalidDataException>(async () => await dates.IsCurrentAsync(locator, NoCancellation));
        Assert.That(session.Requests, Has.Count.EqualTo(2));
        Assert.That(session.Steps().SelectMany(step => new[] { step.AttemptedInputEvents, step.InsertedInputEvents }),
            Is.All.Zero);
        Assert.That(session.Steps().Last().Error, Does.Contain("unverified terminal Calendar date locator response"));
        Assert.Throws<InvalidDataException>(() => session.VerifyScriptComplete());
    }

    [Test]
    public async Task CalendarDateStateRejectsNonCanonicalAuthoritativeDates()
    {
        var session = new ScriptedSession(CalendarDateObservation("Calendar", false,
            selectedDate: "2026-2-03", displayMonth: null));

        await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await new GubbTestWindow(session).CalendarDate("dates").ReadStateAsync(NoCancellation));

        Assert.That(session.Requests.Single().CalendarDateProtocol, Is.EqualTo(TestingProtocol.CalendarDateProtocolName));
        Assert.That(session.Steps().Single().Error, Does.Contain("invalid Calendar date state"));
        Assert.That(session.Steps().Single().AttemptedInputEvents, Is.Zero);
        Assert.That(session.Steps().Single().InsertedInputEvents, Is.Zero);
        Assert.Throws<InvalidDataException>(() => session.VerifyScriptComplete());
    }

    [Test]
    public async Task ReadTabStateReturnsAnImmutableOrderedPublicSnapshot()
    {
        var session = new ScriptedSession(new TestingObservation("ok", Window("owner", 1, "Owner"), Element("tabs"))
        {
            TabStateProtocol = TestingProtocol.TabStateProtocolName,
            TabState = new TestingTabState(1,
            [
                new TestingTabPage(0, "Overview", "overview"),
                new TestingTabPage(1, "History", null)
            ])
        });

        GubbTestTabState state = await session.ReadTabStateAsync("tabs", NoCancellation);

        Assert.That(state.SelectedIndex, Is.EqualTo(1));
        Assert.That(state.Pages.Select(page => (page.Index, page.Title, page.Id)), Is.EqualTo(new[]
        {
            (0, "Overview", "overview"), (1, "History", null)
        }));
        Assert.That(session.Requests.Single().TabStateProtocol, Is.EqualTo(TestingProtocol.TabStateProtocolName));
        Assert.That(session.Steps().Single().Phase, Is.EqualTo("complete"));
        Assert.Throws<NotSupportedException>(() => ((IList<GubbTestTabPage>)state.Pages).Clear());
        session.VerifyScriptComplete();
    }

    [Test]
    public void TabActionAcceptsFractionalHeaderGeometryAndRejectsAClippedHeader()
    {
        using var root = new UiRoot();
        var tabs = new TabView([("Fractional header", new UiElement { Tag = "div" })]);
        tabs.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(300));
        tabs.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(180));
        tabs.LocalStyle.Set(LayoutProperties.MarginLeft, 200d);
        tabs.LocalStyle.Set(LayoutProperties.MarginTop, 24d);
        Button header = tabs.TestingHeader(0);
        header.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(75.1));
        header.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        root.AddChild(tabs);

        using var coordinator = new ControlCoordinator(root, static () => { },
            measureText: static (text, _, _, _, _, _, _, _) => new TextContentMetrics(text.Length * 7, 7, 14));
        LogicalBounds fullViewport = new(0, 0, 600, 250);
        coordinator.Update(fullViewport);
        Assert.That(coordinator.TryGetDisplayPlacement(header, out LogicalBounds bounds, out LogicalBounds clip), Is.True);
        Assert.That(GubbTestHost.FindTestHit(coordinator, header, bounds, new TestingRequest()), Is.Not.Null);

        TestingWindow window = Window("owner", 41, "Owner") with { Host = "Win32", Revision = 7 };
        TestingElement element = Element("tabs");
        UiNativeInputFacts facts = new(true, true, true, false, false);
        TestingRequest observe = new("tabs") { TabActionProtocol = TestingProtocol.TabViewActionProtocolName };
        TestingObservation available = GubbTestHost.ObserveTestingTabAction(window, element, tabs, observe,
            coordinator, fullViewport, facts, surfaceVisible: true, inputBlocked: false, wayland: null);

        TestingTabActionPage page = available.TabAction!.Pages.Single();
        TestingTabActionGeometry geometry = page.HeaderGeometry ??
            throw new AssertionException($"The visible title at {bounds} in {clip} must have selectable geometry.");
        Assert.That(geometry.Width, Is.EqualTo(bounds.Width));
        Assert.That(geometry.Width, Is.Not.EqualTo(Math.Truncate(geometry.Width)));
        Assert.That(geometry.HitX, Is.InRange(geometry.Left, geometry.Left + geometry.Width));
        Assert.That(geometry.HitY, Is.InRange(geometry.Top, geometry.Top + geometry.Height));

        TestingTabActionTarget target = new(available.TabAction.OwnerIdentity,
            available.TabAction.OwnerAttachment, available.TabAction.StructureRevision, 0,
            page.PageIdentity, page.PageAttachment, page.HeaderIdentity, page.HeaderAttachment,
            "select", geometry.HitX, geometry.HitY, geometry);
        TestingObservation admitted = GubbTestHost.ObserveTestingTabAction(window, element, tabs,
            observe with { TabActionTarget = target }, coordinator, fullViewport, facts,
            surfaceVisible: true, inputBlocked: false, wayland: null);
        Assert.That(admitted.TabAction!.Action, Is.EqualTo(new TestingTabActionAdmission(true, null, geometry)));

        double clippedRight = geometry.Left + geometry.Width - 0.1;
        LogicalBounds clippedViewport = new(fullViewport.X, fullViewport.Y,
            clippedRight - fullViewport.X, fullViewport.Height);
        TestingObservation clipped = GubbTestHost.ObserveTestingTabAction(window, element, tabs,
            observe with { TabActionTarget = target }, coordinator, clippedViewport, facts,
            surfaceVisible: true, inputBlocked: false, wayland: null);

        Assert.That(clipped.TabAction!.Action, Is.EqualTo(new TestingTabActionAdmission(false,
            "button-layout-or-hit-changed")));
    }

    [TestCase("missing")]
    [TestCase("ambiguous")]
    public async Task ReadTabStateSurfacesExplicitHostRefusals(string status)
    {
        var session = new ScriptedSession(new TestingObservation(status)
        {
            TabStateProtocol = TestingProtocol.TabStateProtocolName,
            Detail = "fixture refusal"
        });

        InvalidOperationException? error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await session.ReadTabStateAsync("tabs", NoCancellation));

        Assert.That(error!.Message, Does.Contain(status == "missing" ? "No live control" : "fixture refusal"));
        Assert.That(session.Steps().Single().Error, Is.Not.Null);
        Assert.Throws<InvalidOperationException>(() => session.VerifyScriptComplete());
    }

    [Test]
    public async Task ReadTabStateRejectsOutOfRangeSelectionAndMalformedPageOrder()
    {
        var session = new ScriptedSession(new TestingObservation("ok", Window("owner", 1, "Owner"), Element("tabs"))
        {
            TabStateProtocol = TestingProtocol.TabStateProtocolName,
            TabState = new TestingTabState(1, [new TestingTabPage(2, "Only page", "one")])
        });

        await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await session.ReadTabStateAsync("tabs", NoCancellation));
        Assert.That(session.Steps().Single().Error, Does.Contain("invalid TabView page count"));
    }

    [Test]
    public async Task ReadTabStateRejectsProtocolMismatchBeforeAcceptingSnapshot()
    {
        var session = new ScriptedSession(new TestingObservation("ok", Window("owner", 1, "Owner"), Element("tabs"))
        {
            TabStateProtocol = "other-protocol",
            TabState = new TestingTabState(null, [])
        });

        await Assert.ThrowsAsync<NotSupportedException>(async () =>
            await session.ReadTabStateAsync("tabs", NoCancellation));
        Assert.That(session.Requests.Single().Id, Is.EqualTo("tabs"));
    }

    [Test]
    public async Task ReadWindowGeometryRetriesNotReadyAndPreservesExactSnapshot()
    {
        TestingWindow window = Window("owner", 41, "Owner");
        var session = new ScriptedSession(
            GeometryObservation("not-ready", window), GeometryObservation("ok", window))
        {
            ExpectedWindowIdentity = (window.Id, window.Handle)
        };

        GubbTestWindowGeometry geometry = await session.ReadWindowGeometryAsync(NoCancellation);

        Assert.That(geometry, Is.EqualTo(new GubbTestWindowGeometry(window.Id, window.Handle, 73,
            window.Host, window.Renderer, window.Frame, window.Scale, window.ContentWidth,
            window.ContentHeight, window.PixelWidth, window.PixelHeight, window.Revision)));
        Assert.That(session.Requests, Has.Count.EqualTo(2));
        Assert.That(session.Requests.Select(request => request.Id), Is.All.Null);
        Assert.That(session.Steps().Single().Phase, Is.EqualTo("complete"));
        AssertNoGeometryInput(session);
        session.VerifyScriptComplete();
    }

    [Test]
    public async Task ReadWindowGeometryBoundsPersistentNotReadyByActionDeadline()
    {
        TestingWindow window = Window("owner", 41, "Owner");
        var session = new ScriptedSession(true, TimeSpan.FromMilliseconds(120), true,
            GeometryObservation("not-ready", window))
        {
            ExpectedWindowIdentity = (window.Id, window.Handle)
        };

        await Assert.ThrowsAsync<TimeoutException>(async () =>
            await session.ReadWindowGeometryAsync(NoCancellation));

        Assert.That(session.Requests.Count, Is.GreaterThan(1));
        Assert.That(session.Steps().Single().Status, Is.EqualTo("not-ready"));
        Assert.That(session.Steps().Single().Error, Does.Contain("timed out"));
        AssertNoGeometryInput(session);
        Assert.Throws<TimeoutException>(() => session.VerifyScriptComplete());
    }

    [Test]
    public async Task ReadWindowGeometryHonoursCallerCancellationDuringNotReadyRetry()
    {
        TestingWindow window = Window("owner", 41, "Owner");
        var session = new ScriptedSession(true, TimeSpan.FromSeconds(2), true,
            GeometryObservation("not-ready", window))
        {
            ExpectedWindowIdentity = (window.Id, window.Handle)
        };
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(120));

        await Assert.CatchAsync<OperationCanceledException>(async () =>
            await session.ReadWindowGeometryAsync(cancellation.Token));

        Assert.That(session.Requests.Count, Is.GreaterThan(0));
        Assert.That(session.Steps().Single().Status, Is.EqualTo("not-ready"));
        AssertNoGeometryInput(session);
        Assert.Catch<OperationCanceledException>(() => session.VerifyScriptComplete());
    }

    [TestCase("unsupported")]
    [TestCase("ok-without-window")]
    public async Task ReadWindowGeometryRefusesTerminalOrMalformedObservation(string outcome)
    {
        TestingObservation observation = outcome == "ok-without-window"
            ? new TestingObservation("ok")
            : GeometryObservation(outcome, Window("owner", 41, "Owner"));
        var session = new ScriptedSession(observation);

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await session.ReadWindowGeometryAsync(NoCancellation));

        Assert.That(session.Requests, Has.Count.EqualTo(1));
        AssertNoGeometryInput(session);
        Assert.Throws<InvalidOperationException>(() => session.VerifyScriptComplete());
    }

    [Test]
    public async Task ReadWindowGeometryRefusesChangedMainWindowIdentityDuringRetry()
    {
        var session = new ScriptedSession(
            GeometryObservation("not-ready", Window("owner", 41, "Owner")),
            GeometryObservation("ok", Window("successor", 42, "Owner")))
        {
            ExpectedWindowIdentity = ("owner", 41)
        };

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await session.ReadWindowGeometryAsync(NoCancellation));

        Assert.That(session.Requests, Has.Count.EqualTo(2));
        Assert.That(session.Steps().Single().Error, Does.Contain("window changed"));
        AssertNoGeometryInput(session);
        Assert.Throws<InvalidOperationException>(() => session.VerifyScriptComplete());
    }

    [Test]
    public async Task ObserveForCaseRetriesNotReadyAndPreservesExactElementSnapshot()
    {
        const string id = "workbench-status";
        var session = new ScriptedSession(
            new TestingObservation("not-ready", Detail: "layout pending"),
            CaseElementObservation(id, "Saved locally", left: 12, top: 24, width: 180, height: 20));

        GubbTestElementObservation actual = await new GubbTestWindow(session).ById(id)
            .ObserveForCaseAsync(NoCancellation);

        Assert.That(actual.Kind, Is.EqualTo("Label"));
        Assert.That(actual.Text, Is.EqualTo("Saved locally"));
        Assert.That(actual.Left, Is.EqualTo(12));
        Assert.That(actual.Top, Is.EqualTo(24));
        Assert.That(actual.Width, Is.EqualTo(180));
        Assert.That(actual.Height, Is.EqualTo(20));
        Assert.That(session.Requests.Select(request => request.Id), Is.EqualTo(new[] { id, id }));
        Assert.That(session.Steps().Single().Phase, Is.EqualTo("complete"));
        AssertNoGeometryInput(session);
        session.VerifyScriptComplete();
    }

    [Test]
    public async Task ComboBoxSelectionRetriesNotReadyAndPreservesCommittedSnapshot()
    {
        const string id = "gallery-choice";
        var session = new ScriptedSession(
            new TestingObservation("not-ready")
            {
                ControlStateProtocol = TestingProtocol.ControlStateProtocolName
            },
            ComboBoxSelectionObservation(id));

        GubbTestComboBoxSelection actual = await new GubbTestWindow(session).ById(id)
            .AsComboBox().ReadSelectionAsync(NoCancellation);

        Assert.That((actual.SelectedIndex, actual.SelectedItem, actual.SelectedItemLength, actual.SelectedItemOmitted),
            Is.EqualTo((1, "Second choice", 13, false)));
        Assert.That(session.Requests.Select(request => (request.Id, request.ControlStateProtocol)),
            Is.EqualTo(new[]
            {
                (id, TestingProtocol.ControlStateProtocolName),
                (id, TestingProtocol.ControlStateProtocolName)
            }));
        AssertNoGeometryInput(session);
        session.VerifyScriptComplete();
    }

    [TestCase("case-element")]
    [TestCase("combo-selection")]
    public async Task PendingElementObservationsStopAtTheExistingActionDeadline(string route)
    {
        const string id = "pending-target";
        TestingObservation notReady = route == "case-element"
            ? new TestingObservation("not-ready", Detail: "layout pending")
            : new TestingObservation("not-ready", Detail: "layout pending")
                { ControlStateProtocol = TestingProtocol.ControlStateProtocolName };
        var session = new ScriptedSession(true, TimeSpan.FromMilliseconds(120), true, notReady);

        TimeoutException? failure = await Assert.ThrowsAsync<TimeoutException>(async () =>
            await ReadObservationAsync(session, route, id, NoCancellation));

        Assert.That(failure!.Message, Does.Contain("timed out"));
        Assert.That(session.Requests.Count, Is.GreaterThan(1));
        Assert.That(session.Requests.Select(request => request.Id), Is.All.EqualTo(id));
        Assert.That(session.Steps().Single().Status, Is.EqualTo("not-ready"));
        AssertNoGeometryInput(session);
        Assert.Throws<TimeoutException>(() => session.VerifyScriptComplete());
    }

    [TestCase("case-element")]
    [TestCase("combo-selection")]
    public async Task PendingElementObservationsHonourCallerCancellation(string route)
    {
        const string id = "pending-target";
        TestingObservation notReady = route == "case-element"
            ? new TestingObservation("not-ready", Detail: "layout pending")
            : new TestingObservation("not-ready", Detail: "layout pending")
                { ControlStateProtocol = TestingProtocol.ControlStateProtocolName };
        var session = new ScriptedSession(true, TimeSpan.FromSeconds(2), true, notReady);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(120));

        await Assert.CatchAsync<OperationCanceledException>(async () =>
            await ReadObservationAsync(session, route, id, cancellation.Token));

        Assert.That(session.Requests.Count, Is.GreaterThan(0));
        Assert.That(session.Requests.Select(request => request.Id), Is.All.EqualTo(id));
        Assert.That(session.Steps().Single().Status, Is.EqualTo("not-ready"));
        AssertNoGeometryInput(session);
        Assert.Catch<OperationCanceledException>(() => session.VerifyScriptComplete());
    }

    [Test]
    public async Task CaseObservationRefusesWrongElementOnceAndLatchesFailureWithoutInput()
    {
        const string id = "workbench-status";
        var session = new ScriptedSession(CaseElementObservation("successor-status", "Wrong target"));

        InvalidOperationException? failure = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await new GubbTestWindow(session).ById(id).ObserveForCaseAsync(NoCancellation));

        Assert.That(failure!.Message, Does.Contain("different element ID"));
        Assert.That(session.Requests, Has.Count.EqualTo(1));
        AssertNoGeometryInput(session);
        Assert.Throws<InvalidOperationException>(() => session.VerifyScriptComplete());
    }

    [Test]
    public async Task ComboBoxSelectionRefusesWrongElementOnceAndLatchesFailureWithoutInput()
    {
        const string id = "gallery-choice";
        var session = new ScriptedSession(ComboBoxSelectionObservation("successor-choice"));

        InvalidOperationException? failure = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await new GubbTestWindow(session).ById(id).AsComboBox().ReadSelectionAsync(NoCancellation));

        Assert.That(failure!.Message, Does.Contain("different element ID"));
        Assert.That(session.Requests, Has.Count.EqualTo(1));
        AssertNoGeometryInput(session);
        Assert.Throws<InvalidOperationException>(() => session.VerifyScriptComplete());
    }

    [Test]
    public async Task ReadControlStatePreservesIdentityAndZeroSizeClippedGeometryWithoutText()
    {
        var session = new ScriptedSession(ControlObservation("ok", enabled: false, visible: false,
            bounds: new TestingBounds(10, 20, 90, 30), clip: new TestingBounds(100, 20, 0, 30)));

        GubbTestControlState state = await session.ReadControlStateAsync("target", null, NoCancellation);

        Assert.That(state.Status, Is.EqualTo(GubbTestControlStateStatus.Present));
        Assert.That(state.Kind, Is.EqualTo("Button"));
        Assert.That(state.Enabled, Is.False);
        Assert.That(state.Visible, Is.False);
        Assert.That(state.PointerCandidateEligible, Is.False);
        Assert.That(state.Identity, Is.EqualTo(73));
        Assert.That(state.Attachment, Is.EqualTo(2));
        Assert.That(state.WindowRevision, Is.EqualTo(9));
        Assert.That(state.WindowId, Is.EqualTo("owner"));
        Assert.That(state.Bounds, Is.EqualTo(new GubbTestBounds(10, 20, 90, 30)));
        Assert.That(state.ClipBounds, Is.EqualTo(new GubbTestBounds(100, 20, 0, 30)));
        Assert.That(session.Requests.Single().ControlStateProtocol, Is.EqualTo(TestingProtocol.ControlStateProtocolName));
        Assert.That(session.Requests.Single().X, Is.Null);
        Assert.That(session.Steps().Single().ObservedText, Is.Null);
        Assert.That(session.Steps().Single().AttemptedInputEvents, Is.Zero);
        Assert.That(session.Steps().Single().InsertedInputEvents, Is.Zero);
        Assert.That(session.Steps().Single().ElementIdentity, Is.EqualTo(73));
        Assert.That(session.Steps().Single().ElementWindowId, Is.EqualTo("owner"));
        Assert.That(session.Steps().Single().TargetClipWidth, Is.Zero);
        session.VerifyScriptComplete();
    }

    [Test]
    public async Task Component_bounds_reject_hidden_placed_labels_and_return_visible_label_bounds()
    {
        Assembly runner = Assembly.Load("Gubb.UiPilot.Runner");
        Type sampleActions = runner.GetType("SampleActionsCase", throwOnError: true)!;
        MethodInfo readBounds = sampleActions.GetMethod("ReadBoundsAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
        var readBoundsAsync = readBounds.CreateDelegate<Func<GubbTestWindow, string, CancellationToken, Task<GubbTestBounds>>>();

        var hiddenSession = new ScriptedSession(ControlObservation("ok", visible: false,
            bounds: new TestingBounds(10, 20, 90, 30), clip: new TestingBounds(10, 20, 90, 30), kind: "Label"));
        var hiddenWindow = new GubbTestWindow(hiddenSession);

        await Assert.ThrowsAsync<InvalidDataException>(() => readBoundsAsync(hiddenWindow, "target", NoCancellation));

        var visibleSession = new ScriptedSession(ControlObservation("ok",
            bounds: new TestingBounds(10, 20, 90, 30), clip: new TestingBounds(10, 20, 90, 30), kind: "Label"));
        var visibleWindow = new GubbTestWindow(visibleSession);
        GubbTestBounds bounds = await readBoundsAsync(visibleWindow, "target", NoCancellation);

        Assert.That(bounds, Is.EqualTo(new GubbTestBounds(10, 20, 90, 30)));
    }

    [Test]
    public async Task DirectControlStateProjectsCaptionAndKeepsOlderHostUnknown()
    {
        var exactSession = new ScriptedSession(ControlObservation("ok") with
        {
            ControlState = ControlObservation("ok").ControlState! with
            {
                CaptionStatus = "exact",
                Caption = "Save"
            }
        });
        GubbTestControlState exact = await exactSession.ReadControlStateAsync("target", null, NoCancellation);
        Assert.That((exact.CaptionStatus, exact.Caption), Is.EqualTo((GubbTestCaptionStatus.Exact, "Save")));

        var oldSession = new ScriptedSession(ControlObservation("ok"));
        GubbTestControlState old = await oldSession.ReadControlStateAsync("target", null, NoCancellation);
        Assert.That(old.CaptionStatus, Is.Null);
        Assert.That(old.Caption, Is.Null);

        var malformed = new ScriptedSession(ControlObservation("ok") with
        {
            ControlState = ControlObservation("ok").ControlState! with { CaptionStatus = "exact", Caption = null }
        });
        await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await malformed.ReadControlStateAsync("target", null, NoCancellation));
    }

    [Test]
    public async Task DeclaredControlDetailsReturnTypedZeroFalseAndExactCurrentTarget()
    {
        var session = new ScriptedSession(ControlDetailsObservation("target",
            new TestingControlInspection("ok",
            [
                new TestingControlInspectionValue("Score", "integer", "ok", IntegerValue: 0),
                new TestingControlInspectionValue("Maximum", "integer", "ok", IntegerValue: 5),
                new TestingControlInspectionValue("IsOn", "boolean", "ok", BooleanValue: false)
            ])));

        GubbTestControlDetails details = await new GubbTestWindow(session).ById("target")
            .ReadDetailsAsync(NoCancellation);

        Assert.That(details.GetInteger("Score"), Is.EqualTo(
            new GubbTestInspectionLookup<int>(GubbTestInspectionLookupStatus.Available, 0)));
        Assert.That(details.GetInteger("Maximum").Value, Is.EqualTo(5));
        Assert.That(details.GetBoolean("IsOn").Value, Is.False);
        Assert.That(details.GetInteger("IsOn").Status, Is.EqualTo(GubbTestInspectionLookupStatus.WrongType));
        Assert.That(details.GetInteger("Missing").Status, Is.EqualTo(GubbTestInspectionLookupStatus.Missing));
        Assert.That(details.Target.ExactTarget.Reference.Identity, Is.EqualTo(74));
        Assert.That(session.Requests.Single().ControlInspectionProtocol,
            Is.EqualTo(TestingProtocol.ControlInspectionProtocolName));
        Assert.That(session.Requests.Single().Id, Is.EqualTo("target"));
        AssertNoGeometryInput(session);
        session.VerifyScriptComplete();
    }

    [Test]
    public async Task DeclaredControlDetailsKeepUnavailableSeparateAndRejectMalformedReplies()
    {
        var unavailable = new ScriptedSession(ControlDetailsObservation("target", new TestingControlInspection("ok",
        [
            new TestingControlInspectionValue("Score", "integer", "unavailable")
        ])));
        GubbTestControlDetails details = await new GubbTestWindow(unavailable).ById("target")
            .ReadDetailsAsync(NoCancellation);
        Assert.That(details.GetInteger("Score").Status, Is.EqualTo(GubbTestInspectionLookupStatus.Unavailable));

        var failed = new ScriptedSession(ControlDetailsObservation("target", new TestingControlInspection("failed", [],
            "The control could not provide details.")));
        InvalidOperationException failure = (await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await new GubbTestWindow(failed).ById("target").ReadDetailsAsync(NoCancellation)))!;
        Assert.That(failure.Message, Does.Contain("could not provide details"));

        var duplicate = new ScriptedSession(ControlDetailsObservation("target", new TestingControlInspection("ok",
        [
            new TestingControlInspectionValue("Score", "integer", "ok", IntegerValue: 0),
            new TestingControlInspectionValue("Score", "integer", "ok", IntegerValue: 1)
        ])));
        await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await new GubbTestWindow(duplicate).ById("target").ReadDetailsAsync(NoCancellation));

        var wrongKindValue = new ScriptedSession(ControlDetailsObservation("target", new TestingControlInspection("ok",
        [
            new TestingControlInspectionValue("Score", "integer", "ok", BooleanValue: false)
        ])));
        await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await new GubbTestWindow(wrongKindValue).ById("target").ReadDetailsAsync(NoCancellation));

        var nullName = new ScriptedSession(ControlDetailsObservation("target", new TestingControlInspection("ok",
        [
            new TestingControlInspectionValue("Score\0Alias", "integer", "ok", IntegerValue: 0)
        ])));
        await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await new GubbTestWindow(nullName).ById("target").ReadDetailsAsync(NoCancellation));

        var olderHost = new ScriptedSession(ControlDetailsObservation("target", new TestingControlInspection("ok", [])) with
        {
            ControlInspectionProtocol = null
        });
        await Assert.ThrowsAsync<NotSupportedException>(async () =>
            await new GubbTestWindow(olderHost).ById("target").ReadDetailsAsync(NoCancellation));
    }

    [Test]
    public async Task DeclaredControlDetailsWaitForACompleteCurrentObservation()
    {
        TestingWindow window = Window("owner", 41, "Owner");
        var session = new ScriptedSession(new TestingObservation("not-ready", window)
        {
            ControlInspectionProtocol = TestingProtocol.ControlInspectionProtocolName
        }, ControlDetailsObservation("target", new TestingControlInspection("ok",
        [
            new TestingControlInspectionValue("Score", "integer", "ok", IntegerValue: 4)
        ])));

        GubbTestControlDetails details = await new GubbTestWindow(session).ById("target")
            .ReadDetailsAsync(NoCancellation);

        Assert.That(details.GetInteger("Score").Value, Is.EqualTo(4));
        Assert.That(session.Requests, Has.Count.EqualTo(2));
        Assert.That(session.Steps().Single().AttemptedInputEvents, Is.Zero);
        Assert.That(session.Steps().Single().InsertedInputEvents, Is.Zero);
        session.VerifyScriptComplete();
    }

    [Test]
    public async Task DeclaredControlRegionsReturnFullAndClippedBoundsAndClickOnlyTheRequestedRegion()
    {
        TestingExactTargetReference target = new("owner", "window", 73, 2, 74, 3, 73, null);
        var region = new TestingControlInspectionRegion("star-3",
            new TestingBounds(48, 0, 24, 28), new TestingBounds(48, 0, 12, 28));
        var details = ControlDetailsObservation("rating", new TestingControlInspection("ok",
            [new TestingControlInspectionValue("Score", "integer", "ok", IntegerValue: 2)])
        {
            Regions = [region]
        }) with
        {
            ExactTarget = target
        };
        var click = new TestingObservation("ok", Window("owner", 41, "Owner"),
            new TestingElement("rating", "RatingControl", null, true, true, false, null, false,
                54, 14, 0, 0, 120, 28))
        {
            ControlInspectionProtocol = TestingProtocol.ControlInspectionProtocolName,
            ControlInspectionRegionKey = "star-3",
            ControlInspection = new TestingControlInspection("ok", []) { Regions = [region] },
            ExactTargetProtocol = TestingProtocol.ExactTargetProtocolName,
            ExactTarget = target
        };
        var session = new ScriptedSession(details, click) { ResolveClickRequests = true };

        GubbTestControlDetails observed = await new GubbTestWindow(session).ById("rating")
            .ReadDetailsAsync(NoCancellation);
        Assert.That(observed.Regions.Single(), Is.EqualTo(new GubbTestControlDetailRegion("star-3",
            new GubbTestBounds(48, 0, 24, 28), new GubbTestBounds(48, 0, 12, 28))));
        await observed.Target.ClickRegionAsync("star-3", NoCancellation);

        TestingRequest clickRequest = session.Requests.Last();
        Assert.That(clickRequest.Id, Is.EqualTo("rating"));
        Assert.That(clickRequest.ControlInspectionProtocol,
            Is.EqualTo(TestingProtocol.ControlInspectionProtocolName));
        Assert.That(clickRequest.ExactTarget, Is.EqualTo(target));
        Assert.That(clickRequest.ControlInspectionRegionKey, Is.EqualTo("star-3"));
        Assert.That(session.Steps().Last().RequestedRegionKey, Is.EqualTo("star-3"));
        Assert.That((session.Steps().Last().LogicalHitX, session.Steps().Last().LogicalHitY), Is.EqualTo((54d, 14d)));
        Assert.That(session.Steps().Last().AttemptedInputEvents, Is.Zero);
        session.VerifyScriptComplete();
    }

    [TestCase("missing")]
    [TestCase("ambiguous")]
    [TestCase("stale")]
    [TestCase("unavailable")]
    [TestCase("unsupported")]
    [TestCase("blocked")]
    public async Task RegionClickRefusalsDoNotFallBackToTheControl(string status)
    {
        TestingExactTargetReference target = new("owner", "window", 73, 2, 74, 3, 73, null);
        var details = ControlDetailsObservation("rating", new TestingControlInspection("ok", [])) with
        {
            ExactTarget = target
        };
        var refusal = new TestingObservation(status, Window("owner", 41, "Owner"))
        {
            ControlInspectionProtocol = TestingProtocol.ControlInspectionProtocolName,
            ControlInspectionRegionKey = "star-3",
            ExactTargetProtocol = TestingProtocol.ExactTargetProtocolName,
            ExactTarget = target
        };
        var session = new ScriptedSession(details, refusal) { ResolveClickRequests = true };
        GubbTestControlDetails observed = await new GubbTestWindow(session).ById("rating")
            .ReadDetailsAsync(NoCancellation);

        if (status == "unsupported")
            await Assert.ThrowsAsync<NotSupportedException>(async () =>
                await observed.Target.ClickRegionAsync("star-3", NoCancellation));
        else
            await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await observed.Target.ClickRegionAsync("star-3", NoCancellation));
        Assert.That(session.Steps().Last().AttemptedInputEvents, Is.Zero);
    }

    [Test]
    public async Task RegionClickRejectsOldHostAndPointsOutsideItsVisibleRectangle()
    {
        TestingExactTargetReference target = new("owner", "window", 73, 2, 74, 3, 73, null);
        var details = ControlDetailsObservation("rating", new TestingControlInspection("ok", [])) with
        {
            ExactTarget = target
        };
        var oldHost = new ScriptedSession(details, new TestingObservation("ok", Window("owner", 41, "Owner"),
            new TestingElement("rating", "RatingControl", null, true, true, false, null, false,
                54, 14, 0, 0, 120, 28))
        {
            ExactTargetProtocol = TestingProtocol.ExactTargetProtocolName,
            ExactTarget = target
        }) { ResolveClickRequests = true };
        GubbTestControlDetails oldDetails = await new GubbTestWindow(oldHost).ById("rating")
            .ReadDetailsAsync(NoCancellation);
        await Assert.ThrowsAsync<NotSupportedException>(async () =>
            await oldDetails.Target.ClickRegionAsync("star-3", NoCancellation));

        var outside = new ScriptedSession(details, new TestingObservation("ok", Window("owner", 41, "Owner"),
            new TestingElement("rating", "RatingControl", null, true, true, false, null, false,
                61, 14, 0, 0, 120, 28))
        {
            ControlInspectionProtocol = TestingProtocol.ControlInspectionProtocolName,
            ControlInspectionRegionKey = "star-3",
            ControlInspection = new TestingControlInspection("ok", [])
            {
                Regions = [new TestingControlInspectionRegion("star-3", new TestingBounds(48, 0, 24, 28),
                    new TestingBounds(48, 0, 12, 28))]
            },
            ExactTargetProtocol = TestingProtocol.ExactTargetProtocolName,
            ExactTarget = target
        }) { ResolveClickRequests = true };
        GubbTestControlDetails outsideDetails = await new GubbTestWindow(outside).ById("rating")
            .ReadDetailsAsync(NoCancellation);
        await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await outsideDetails.Target.ClickRegionAsync("star-3", NoCancellation));
        Assert.That(outside.Steps().Last().AttemptedInputEvents, Is.Zero);

        var clippedOut = new ScriptedSession(details, new TestingObservation("ok", Window("owner", 41, "Owner"),
            new TestingElement("rating", "RatingControl", null, true, true, false, null, false,
                54, 14, 0, 0, 120, 28))
        {
            ControlInspectionProtocol = TestingProtocol.ControlInspectionProtocolName,
            ControlInspectionRegionKey = "star-3",
            ControlInspection = new TestingControlInspection("ok", [])
            {
                Regions = [new TestingControlInspectionRegion("star-3", new TestingBounds(48, 0, 24, 28),
                    new TestingBounds(48, 0, 0, 28))]
            },
            ExactTargetProtocol = TestingProtocol.ExactTargetProtocolName,
            ExactTarget = target
        }) { ResolveClickRequests = true };
        GubbTestControlDetails clippedDetails = await new GubbTestWindow(clippedOut).ById("rating")
            .ReadDetailsAsync(NoCancellation);
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await clippedDetails.Target.ClickRegionAsync("star-3", NoCancellation));
        Assert.That(clippedOut.Steps().Last().AttemptedInputEvents, Is.Zero);
    }

    [Test]
    public async Task ExactTargetDetailsRefuseAReplacementAtTheSameId()
    {
        TestingWindow window = Window("owner", 41, "Owner");
        TestingLiveInspectionElement root = new(73, 2, null, null, null, "UiRoot", true, true, false,
            "omitted", null, null, null);
        TestingLiveInspectionElement control = new(74, 3, 73, null, "target", "IndicatorButton", true, true, false,
            "omitted", null, null, null);
        var session = new ScriptedSession(new TestingObservation("ok", window)
        {
            LiveInspectionProtocol = TestingProtocol.LiveInspectionProtocolName,
            LiveInspection = new TestingLiveInspectionPage("window", 73, 2, [root, control], false)
        }, new TestingObservation("stale", window)
        {
            ControlInspectionProtocol = TestingProtocol.ControlInspectionProtocolName,
            ExactTargetProtocol = TestingProtocol.ExactTargetProtocolName,
            ExactTarget = new TestingExactTargetReference("owner", "window", 73, 2, 74, 3, 73, null)
        });
        GubbTestWindow tester = new(session);
        IReadOnlyList<GubbTestInspectionElement> elements = await tester.InspectAsync(cancellationToken: NoCancellation);

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await tester.Target(elements[1]).ReadDetailsAsync(NoCancellation));
        Assert.That(session.Requests.Last().ExactTarget, Is.EqualTo(
            new TestingExactTargetReference("owner", "window", 73, 2, 74, 3, 73, null)));
        Assert.Throws<InvalidOperationException>(() => session.VerifyScriptComplete());
    }

    [Test]
    public async Task ExactTargetDetailsKeepTheObservedSubtreeScopeAndRequestItsID()
    {
        TestingWindow window = Window("owner", 41, "Owner");
        var element = new TestingLiveInspectionElement(74, 3, 73, null, "target", "IndicatorButton", true, true, false,
            "omitted", null, null, null);
        var reference = new TestingExactTargetReference("owner", "subtree", 74, 3, 74, 3, 73, null);
        var session = new ScriptedSession(new TestingObservation("ok", window)
        {
            LiveInspectionProtocol = TestingProtocol.LiveInspectionProtocolName,
            LiveInspection = new TestingLiveInspectionPage("subtree", 74, 3, [element], false)
        }, new TestingObservation("ok", window,
            new TestingElement("target", "IndicatorButton", null, true, true, false, null, false,
                null, null, 10, 10, 80, 24))
        {
            ControlInspectionProtocol = TestingProtocol.ControlInspectionProtocolName,
            ControlInspection = new TestingControlInspection("ok",
                [new TestingControlInspectionValue("IsOn", "boolean", "ok", BooleanValue: true)]),
            ExactTargetProtocol = TestingProtocol.ExactTargetProtocolName,
            ExactTarget = reference
        });
        GubbTestWindow tester = new(session);
        IReadOnlyList<GubbTestInspectionElement> subtree = await tester.InspectAsync("target", NoCancellation);

        GubbTestControlDetails details = await tester.Target(subtree.Single()).ReadDetailsAsync(NoCancellation);

        Assert.That(details.GetBoolean("IsOn").Value, Is.True);
        Assert.That(session.Requests.Last().Id, Is.EqualTo("target"));
        Assert.That(session.Requests.Last().ExactTarget, Is.EqualTo(reference));
        Assert.That(session.Requests.Last().ExactTarget?.Scope, Is.EqualTo("subtree"));
        session.VerifyScriptComplete();
    }

    [Test]
    public async Task LiveInspectionReturnsCurrentTreeAndRequestsBoundedPagesWithoutInput()
    {
        TestingWindow window = Window("owner", 41, "Owner");
        var page = new TestingLiveInspectionPage("window", 73, 2,
            [
                new TestingLiveInspectionElement(73, 2, null, null, null, "UiRoot", true, true, false,
                    "empty", string.Empty, new TestingBounds(0, 0, 200, 100),
                    new TestingBounds(0, 0, 200, 100)),
                new TestingLiveInspectionElement(74, 3, 73, null, "save", "Button", true, true, false,
                    "exact", "Save", new TestingBounds(10, 10, 80, 24),
                    new TestingBounds(10, 10, 80, 24))
            ], false);
        var session = new ScriptedSession(new TestingObservation("ok", window)
        {
            LiveInspectionProtocol = TestingProtocol.LiveInspectionProtocolName,
            LiveInspection = page
        });

        IReadOnlyList<GubbTestInspectionElement> elements = await new GubbTestWindow(session)
            .InspectAsync(cancellationToken: NoCancellation);

        Assert.That(elements, Has.Count.EqualTo(2));
        Assert.That((elements[0].Kind, elements[0].CaptionStatus, elements[0].Caption),
            Is.EqualTo(("UiRoot", GubbTestCaptionStatus.Empty, string.Empty)));
        Assert.That((elements[1].Id, elements[1].ParentIdentity, elements[1].Caption, elements[1].Bounds),
            Is.EqualTo(("save", 73L, "Save", new GubbTestBounds(10, 10, 80, 24))));
        Assert.That(session.Requests.Single().LiveInspection?.Scope, Is.EqualTo("window"));
        Assert.That(session.Steps().Single().AttemptedInputEvents, Is.Zero);
        Assert.That(session.Steps().Single().InsertedInputEvents, Is.Zero);
        session.VerifyScriptComplete();
    }

    [Test]
    public async Task LiveInspectionRejectsAnUnobservedParentAndAChangedContinuation()
    {
        TestingWindow window = Window("owner", 41, "Owner");
        TestingLiveInspectionElement root = new(73, 2, null, null, null, "UiRoot", true, true, false,
            "omitted", null, null, null);
        TestingLiveInspectionPage wrongParent = new("window", 73, 2,
            [root, new TestingLiveInspectionElement(74, 3, 99, null, "save", "Button", true, true, false,
                "omitted", null, null, null)], false);
        var badParentSession = new ScriptedSession(new TestingObservation("ok", window)
        {
            LiveInspectionProtocol = TestingProtocol.LiveInspectionProtocolName,
            LiveInspection = wrongParent
        });
        await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await new GubbTestWindow(badParentSession).InspectAsync(cancellationToken: NoCancellation));

        TestingLiveInspectionPage vanishedContinuation = new("window", 73, 2, [], true, 74, 3);
        var staleSession = new ScriptedSession(new TestingObservation("ok", window)
        {
            LiveInspectionProtocol = TestingProtocol.LiveInspectionProtocolName,
            LiveInspection = new TestingLiveInspectionPage("window", 73, 2, [root with { Kind = "UiRoot" }], true, 73, 2)
        }, new TestingObservation("ok", window)
        {
            LiveInspectionProtocol = TestingProtocol.LiveInspectionProtocolName,
            LiveInspection = vanishedContinuation
        });
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await new GubbTestWindow(staleSession).InspectAsync(cancellationToken: NoCancellation));

        var wrongSubtree = new ScriptedSession(new TestingObservation("ok", window)
        {
            LiveInspectionProtocol = TestingProtocol.LiveInspectionProtocolName,
            LiveInspection = new TestingLiveInspectionPage("subtree", 73, 2,
                [root with { Id = "other" }], false)
        });
        await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await new GubbTestWindow(wrongSubtree).InspectAsync("wanted", NoCancellation));
    }

    [Test]
    public async Task ExactTargetReadsAnonymousAssociatedFieldFromItsInspectedLabel()
    {
        TestingWindow window = Window("owner", 41, "Owner");
        var label = new TestingLiveInspectionElement(74, 3, 73, null, null, "Label", true, true, false,
            "exact", "Town", null, null)
        {
            AssociatedTargetIdentity = 75,
            AssociatedTargetAttachment = 4
        };
        var field = new TestingLiveInspectionElement(75, 4, 73, null, null, "TextBox", true, true, true,
            "omitted", null, new TestingBounds(20, 10, 160, 24), new TestingBounds(20, 10, 160, 24));
        var exactReference = new TestingExactTargetReference("owner", "window", 73, 2,
            75, 4, 73, null, new TestingExactTargetMarker(74, 3, "Town", TestingProtocol.ExactTargetLabelTargetRelation));
        var session = new ScriptedSession(
            new TestingObservation("ok", window)
            {
                LiveInspectionProtocol = TestingProtocol.LiveInspectionProtocolName,
                LiveInspection = new TestingLiveInspectionPage("window", 73, 2,
                    [
                        new TestingLiveInspectionElement(73, 2, null, null, null, "UiRoot", true, true, false,
                            "omitted", null, null, null), label, field
                    ], false)
            },
            new TestingObservation("ok", window)
            {
                ExactTargetProtocol = TestingProtocol.ExactTargetProtocolName,
                ExactTarget = exactReference,
                TextStateProtocol = TestingProtocol.TextStateProtocolName,
                TextState = new TestingTextState("TextBox", false, false)
                {
                    Text = "York", TextLength = 4, CaretIndex = 4, SelectionStart = 4, SelectionLength = 0
                }
            });
        GubbTestWindow tester = new(session);
        IReadOnlyList<GubbTestInspectionElement> tree = await tester.InspectAsync(cancellationToken: NoCancellation);
        GubbTestTarget target = tester.Target(tree[2], tree[1], GubbTestTargetRelation.LabelTarget);
        var foreignSession = new ScriptedSession();
        Assert.Throws<InvalidOperationException>(() =>
            new GubbTestWindow(foreignSession).Target(tree[2]));
        Assert.That(foreignSession.Requests, Is.Empty);

        GubbTestTextState state = await target.ReadTextStateAsync(NoCancellation);

        Assert.That(state.Text, Is.EqualTo("York"));
        TestingRequest request = session.Requests[1];
        Assert.That(request.Id, Is.Null);
        Assert.That(request.ExactTargetProtocol, Is.EqualTo(TestingProtocol.ExactTargetProtocolName));
        Assert.That(request.ExactTarget, Is.EqualTo(exactReference));
        session.VerifyScriptComplete();
    }

    [Test]
    public async Task ComboBoxEditorTargetPinsItsOwnerAndReadsTheExactCurrentEditor()
    {
        TestingWindow window = Window("owner", 41, "Owner");
        TestingExactTargetReference exact = ComboBoxEditorTargetReference();
        var session = new ScriptedSession(ComboBoxEditorLookup(window, exact), new TestingObservation("ok",
            window with { InputBlocked = true },
            new TestingElement(null, "TextBox", null, true, true, true, null, false,
                null, null, null, null, null, null))
        {
            ExactTargetProtocol = TestingProtocol.ExactTargetProtocolName,
            ExactTarget = exact,
            ComboBoxEditorProtocol = TestingProtocol.ComboBoxEditorProtocolName,
            ComboBoxEditorKeyboardAdmitted = true,
            TextStateProtocol = TestingProtocol.TextStateProtocolName,
            TextState = new TestingTextState("TextBox", false, false)
            {
                Text = "York", TextLength = 4, CaretIndex = 4, SelectionStart = 4, SelectionLength = 0
            }
        });

        GubbTestTarget editor = await new GubbTestWindow(session).ById("combo").AsComboBox()
            .GetEditorAsync(NoCancellation);
        GubbTestTextState state = await editor.ReadTextStateAsync(NoCancellation);

        Assert.That(state.Text, Is.EqualTo("York"));
        Assert.That(session.Requests[0].Id, Is.Null);
        Assert.That(session.Requests[0].ComboBoxEditorOwnerId, Is.EqualTo("combo"));
        Assert.That(session.Requests[0].ComboBoxEditorProtocol, Is.EqualTo(TestingProtocol.ComboBoxEditorProtocolName));
        Assert.That(session.Requests[1].Id, Is.Null);
        Assert.That(session.Requests[1].ComboBoxEditorProtocol, Is.EqualTo(TestingProtocol.ComboBoxEditorProtocolName));
        Assert.That(session.Requests[1].ExactTarget, Is.EqualTo(exact));
        AssertNoGeometryInput(session);
        session.VerifyScriptComplete();
    }

    [Test]
    public async Task ComboBoxEditorTargetRefusesAnOldHostAndWrongOwnerEcho()
    {
        TestingWindow window = Window("owner", 41, "Owner");
        var oldHost = new ScriptedSession(new TestingObservation("unsupported", window));
        await Assert.ThrowsAsync<NotSupportedException>(async () =>
            await new GubbTestWindow(oldHost).ById("combo").AsComboBox().GetEditorAsync(NoCancellation));
        AssertNoGeometryInput(oldHost);

        var wrongOwner = new ScriptedSession(ComboBoxEditorLookup(window, ComboBoxEditorTargetReference(), "other"));
        await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await new GubbTestWindow(wrongOwner).ById("combo").AsComboBox().GetEditorAsync(NoCancellation));
        AssertNoGeometryInput(wrongOwner);
    }

    [Test]
    public async Task ComboBoxEditorTargetRefusesAChangedPinInsteadOfUsingAName()
    {
        TestingWindow window = Window("owner", 41, "Owner");
        TestingExactTargetReference exact = ComboBoxEditorTargetReference();
        var changedEditor = new ScriptedSession(ComboBoxEditorLookup(window, exact), new TestingObservation("ok", window,
            new TestingElement(null, "TextBox", null, true, true, true, null, false,
                null, null, null, null, null, null))
        {
            ExactTargetProtocol = TestingProtocol.ExactTargetProtocolName,
            ExactTarget = exact with { Identity = 103, Attachment = 5 },
            ComboBoxEditorProtocol = TestingProtocol.ComboBoxEditorProtocolName,
            ComboBoxEditorKeyboardAdmitted = true,
            TextStateProtocol = TestingProtocol.TextStateProtocolName,
            TextState = new TestingTextState("TextBox", false, false)
            {
                Text = "York", TextLength = 4, CaretIndex = 4, SelectionStart = 4, SelectionLength = 0
            }
        });
        GubbTestTarget target = await new GubbTestWindow(changedEditor).ById("combo").AsComboBox()
            .GetEditorAsync(NoCancellation);

        await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await target.ReadTextStateAsync(NoCancellation));
        Assert.That(changedEditor.Requests[1].Id, Is.Null);
        Assert.That(changedEditor.Requests[1].ExactTarget, Is.EqualTo(exact));
        AssertNoGeometryInput(changedEditor);
    }

    [Test]
    public async Task ComboBoxEditorKeyboardExceptionDoesNotAllowAnotherInputOwner()
    {
        TestingWindow window = Window("owner", 41, "Owner");
        TestingExactTargetReference exact = ComboBoxEditorTargetReference();
        var blocked = new ScriptedSession(ComboBoxEditorLookup(window, exact), new TestingObservation("ok",
            window with { InputBlocked = true },
            new TestingElement(null, "TextBox", null, true, true, true, null, false, null, null, null, null, null, null))
        {
            ExactTargetProtocol = TestingProtocol.ExactTargetProtocolName,
            ExactTarget = exact,
            ComboBoxEditorProtocol = TestingProtocol.ComboBoxEditorProtocolName,
            ComboBoxEditorKeyboardAdmitted = false,
            TextStateProtocol = TestingProtocol.TextStateProtocolName,
            TextState = new TestingTextState("TextBox", false, false)
            {
                Text = "York", TextLength = 4, CaretIndex = 4, SelectionStart = 4, SelectionLength = 0
            }
        });
        GubbTestTarget blockedTarget = await new GubbTestWindow(blocked).ById("combo").AsComboBox()
            .GetEditorAsync(NoCancellation);
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await blockedTarget.ReadTextStateAsync(NoCancellation));
        AssertNoGeometryInput(blocked);
    }

    private static TestingExactTargetReference ComboBoxEditorTargetReference() =>
        new("owner", TestingProtocol.LiveInspectionWindowScopeName, 101, 1, 102, 2, 201, null,
            ComboBoxOwner: new TestingComboBoxOwnerReference(201, 3));

    private static TestingObservation ComboBoxEditorLookup(TestingWindow window,
        TestingExactTargetReference exact, string? ownerId = "combo") =>
        new("ok", window, new TestingElement(null, "TextBox", null, true, true, false, null, false,
            null, null, null, null, null, null))
        {
            ExactTargetProtocol = TestingProtocol.ExactTargetProtocolName,
            ExactTarget = exact,
            ComboBoxEditorProtocol = TestingProtocol.ComboBoxEditorProtocolName,
            ComboBoxEditorOwnerId = ownerId,
            ComboBoxEditorKeyboardAdmitted = false
        };

    [Test]
    public async Task TypedSliderValueParsesThroughPublicExactIdReader()
    {
        var session = new ScriptedSession(ValueControlObservation("Slider", enabled: true, focused: true,
            new TestingControlValue("Slider", Value: 50, Minimum: -50, Maximum: 150)));

        GubbTestSliderState state = await new GubbTestWindow(session).ById("target").ReadSliderStateAsync(NoCancellation);

        Assert.That((state.Minimum, state.Maximum, state.Value, state.Enabled, state.Focused),
            Is.EqualTo((-50, 150, 50, true, true)));
        Assert.That(session.Steps().Single().AttemptedInputEvents, Is.Zero);
        Assert.That(session.Steps().Single().InsertedInputEvents, Is.Zero);
        session.VerifyScriptComplete();
    }

    [TestCase(20, 80)]
    [TestCase(50, 50)]
    public async Task TypedRangeSliderValueParsesThroughPublicExactIdReader(int lower, int upper)
    {
        var session = new ScriptedSession(ValueControlObservation("RangeSlider", enabled: true, focused: true,
            new TestingControlValue("RangeSlider", Minimum: 0, Maximum: 100,
                LowerValue: lower, UpperValue: upper)));

        GubbTestRangeSliderState state = await new GubbTestWindow(session).ById("target")
            .ReadRangeSliderStateAsync(NoCancellation);

        Assert.That((state.Minimum, state.Maximum, state.LowerValue, state.UpperValue, state.Enabled, state.Focused),
            Is.EqualTo((0, 100, lower, upper, true, true)));
        Assert.That(session.Requests.Single().ControlStateProtocol, Is.EqualTo(TestingProtocol.ControlStateProtocolName));
        Assert.That(session.Steps().Single().AttemptedInputEvents, Is.Zero);
        Assert.That(session.Steps().Single().InsertedInputEvents, Is.Zero);
        session.VerifyScriptComplete();
    }

    [TestCase("missing-lower")]
    [TestCase("missing-upper")]
    [TestCase("missing-both")]
    [TestCase("crossed")]
    [TestCase("below-minimum")]
    [TestCase("above-maximum")]
    [TestCase("slider-endpoints")]
    public async Task TypedRangeAndSliderReadersRejectInvalidEndpoints(string invalidCase)
    {
        string kind = invalidCase == "slider-endpoints" ? "Slider" : "RangeSlider";
        TestingControlValue value = invalidCase switch
        {
            "missing-lower" => new TestingControlValue(kind, Minimum: 0, Maximum: 100,
                UpperValue: 80),
            "missing-upper" => new TestingControlValue(kind, Minimum: 0, Maximum: 100,
                LowerValue: 20),
            "missing-both" => new TestingControlValue(kind, Minimum: 0, Maximum: 100),
            "crossed" => new TestingControlValue(kind, Minimum: 0, Maximum: 100,
                LowerValue: 81, UpperValue: 80),
            "below-minimum" => new TestingControlValue(kind, Minimum: 0, Maximum: 100,
                LowerValue: -1, UpperValue: 80),
            "above-maximum" => new TestingControlValue(kind, Minimum: 0, Maximum: 100,
                LowerValue: 20, UpperValue: 101),
            "slider-endpoints" => new TestingControlValue(kind, Value: 50, Minimum: 0, Maximum: 100,
                LowerValue: 20, UpperValue: 80),
            _ => throw new ArgumentOutOfRangeException(nameof(invalidCase))
        };
        var session = new ScriptedSession(ValueControlObservation(kind, enabled: true, focused: false, value));

        await Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            if (kind == "Slider")
                await new GubbTestWindow(session).ById("target").ReadSliderStateAsync(NoCancellation);
            else
                await new GubbTestWindow(session).ById("target").ReadRangeSliderStateAsync(NoCancellation);
        });

        Assert.That(session.Requests.Single().ControlStateProtocol, Is.EqualTo(TestingProtocol.ControlStateProtocolName));
        Assert.That(session.Steps().Single().Error, Does.Contain("invalid typed value state"));
        Assert.That(session.Steps().Single().AttemptedInputEvents, Is.Zero);
        Assert.That(session.Steps().Single().InsertedInputEvents, Is.Zero);
        Assert.Throws<InvalidDataException>(() => session.VerifyScriptComplete());
    }

    [Test]
    public async Task CompositeSpinnerValuesExposeEditorFocusAndBoundedDomainSelection()
    {
        var numeric = new ScriptedSession(ValueControlObservation("NumericUpDown", enabled: true, focused: false,
            new TestingControlValue("NumericUpDown", EditorFocused: true, DecimalValue: 4m,
                DecimalMinimum: 0m, DecimalMaximum: 100m, Increment: 1m)));
        GubbTestNumericUpDownState number = await new GubbTestWindow(numeric).ById("target")
            .ReadNumericUpDownStateAsync(NoCancellation);
        Assert.That((number.Value, number.Increment, number.Enabled, number.Focused, number.EditorFocused),
            Is.EqualTo((4m, 1m, true, false, true)));

        var domain = new ScriptedSession(ValueControlObservation("DomainUpDown", enabled: true, focused: false,
            new TestingControlValue("DomainUpDown", EditorFocused: true)
            {
                SelectedIndex = 0,
                ItemCount = 2,
                SelectedItem = "Local",
                SelectedItemLength = 5,
                SelectedItemOmitted = false,
                ContentRevision = 7
            }));
        GubbTestDomainUpDownState selection = await new GubbTestWindow(domain).ById("target")
            .ReadDomainUpDownStateAsync(NoCancellation);
        Assert.That((selection.SelectedIndex, selection.ItemCount, selection.SelectedItem,
            selection.ContentRevision, selection.EditorFocused, selection.Enabled),
            Is.EqualTo((0, 2, "Local", 7L, true, true)));
    }

    [Test]
    public async Task DisabledSliderArrowRefusalSendsNoInput()
    {
        var session = new ScriptedSession(ValueControlObservation("Slider", enabled: false, focused: false,
            new TestingControlValue("Slider", Value: 50, Minimum: 0, Maximum: 100)));

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await new GubbTestWindow(session).ById("target").PressSliderArrowAsync(GubbTestKey.Right, NoCancellation));

        Assert.That(session.Requests.Single().ControlStateProtocol, Is.EqualTo(TestingProtocol.ControlStateProtocolName));
        Assert.That(session.Steps().Single().AttemptedInputEvents, Is.Zero);
        Assert.That(session.Steps().Single().InsertedInputEvents, Is.Zero);
        Assert.That(session.Steps().Single().Error, Does.Contain("no key was sent"));
    }

    [TestCase("missing", GubbTestControlStateStatus.Missing)]
    [TestCase("not-ready", GubbTestControlStateStatus.NotReady)]
    public async Task ReadControlStateReturnsVerifiedMissingAndUnavailableStatuses(string hostStatus,
        GubbTestControlStateStatus expected)
    {
        TestingObservation response = hostStatus == "missing" ? MissingControlObservation() :
            new TestingObservation(hostStatus) { ControlStateProtocol = TestingProtocol.ControlStateProtocolName };
        var session = new ScriptedSession(response);

        GubbTestControlState state = await session.ReadControlStateAsync("target", null, NoCancellation);

        Assert.That(state.Status, Is.EqualTo(expected));
        Assert.That(session.Requests.Single().ControlStateProtocol, Is.EqualTo(TestingProtocol.ControlStateProtocolName));
        Assert.That(session.Steps().Single().Status, Is.EqualTo(hostStatus));
        Assert.That(session.Steps().Single().AttemptedInputEvents, Is.Zero);
        session.VerifyScriptComplete();
    }

    [Test]
    public async Task ReadControlStateRejectsAmbiguousAndOldProtocolResponses()
    {
        var ambiguous = new ScriptedSession(new TestingObservation("ambiguous", Detail: "duplicate exact ID")
            { ControlStateProtocol = TestingProtocol.ControlStateProtocolName });
        InvalidOperationException? duplicate = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await ambiguous.ReadControlStateAsync("target", null, NoCancellation));
        Assert.That(duplicate!.Message, Does.Contain("duplicate exact ID"));

        var oldKit = new ScriptedSession(new TestingObservation("missing"));
        await Assert.ThrowsAsync<NotSupportedException>(async () =>
            await oldKit.ReadControlStateAsync("target", null, NoCancellation));
        Assert.That(oldKit.Requests.Single().ControlStateProtocol, Is.EqualTo(TestingProtocol.ControlStateProtocolName));

        var stale = new ScriptedSession(new TestingObservation("stale", Detail: "route revoked")
            { ControlStateProtocol = TestingProtocol.ControlStateProtocolName });
        InvalidOperationException? revoked = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await stale.ReadControlStateAsync("target", null, NoCancellation));
        Assert.That(revoked!.Message, Does.Contain("route revoked"));

        var malformed = new ScriptedSession(new TestingObservation("missing")
            { ControlStateProtocol = TestingProtocol.ControlStateProtocolName });
        await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await malformed.ReadControlStateAsync("target", null, NoCancellation));
    }

    [Test]
    public async Task ControlStateRejectsCheckboxOnlyMixedFieldOnOtherKindsAndAcceptsOlderCheckboxReply()
    {
        var invalid = new ScriptedSession(ValueControlObservation("RadioButton", enabled: true, focused: false,
            new TestingControlValue("RadioButton") { IsChecked = false, IsIndeterminate = false }));
        InvalidDataException? error = await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await new GubbTestWindow(invalid).ById("target").ReadStateAsync(NoCancellation));
        Assert.That(error!.Message, Does.Contain("invalid typed value state"));
        Assert.That(invalid.Requests.Single().ControlStateProtocol, Is.EqualTo(TestingProtocol.ControlStateProtocolName));
        Assert.That(invalid.Steps().Single().AttemptedInputEvents, Is.Zero);

        var olderCheckbox = new ScriptedSession(ValueControlObservation("CheckBox", enabled: true, focused: false,
            new TestingControlValue("CheckBox") { IsChecked = true }));
        GubbTestControlState state = await new GubbTestWindow(olderCheckbox).ById("target")
            .ReadStateAsync(NoCancellation);
        Assert.That(state.Value?.IsChecked, Is.True);
        Assert.That(state.Value?.IsIndeterminate, Is.Null);
        Assert.That(olderCheckbox.Requests.Single().ControlStateProtocol, Is.EqualTo(TestingProtocol.ControlStateProtocolName));
        Assert.That(olderCheckbox.Steps().Single().AttemptedInputEvents, Is.Zero);
        olderCheckbox.VerifyScriptComplete();
    }

    [Test]
    public async Task ControlStateWaitHandlesAppearanceWithoutInputAndRejectsUnrequestedMissing()
    {
        var session = new ScriptedSession(
            MissingControlObservation(),
            ControlObservation("ok", focused: true));

        await session.ExpectControlStateAsync("target", null,
            new GubbTestControlStateExpectation(Focused: true, WaitForAppearance: true), NoCancellation);

        Assert.That(session.Requests.Count, Is.EqualTo(2));
        Assert.That(session.Requests.All(request => request.ControlStateProtocol == TestingProtocol.ControlStateProtocolName), Is.True);
        Assert.That(session.Steps().Single().Status, Is.EqualTo("ok"));
        Assert.That(session.Steps().Single().ElementFocused, Is.True);
        Assert.That(session.Steps().Single().AttemptedInputEvents, Is.Zero);
        Assert.That(session.Steps().Single().InsertedInputEvents, Is.Zero);
        session.VerifyScriptComplete();

        var missing = new ScriptedSession(MissingControlObservation());
        InvalidOperationException? error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await missing.ExpectControlStateAsync("target", null,
                new GubbTestControlStateExpectation(Focused: true), NoCancellation));
        Assert.That(error!.Message, Does.Contain("WaitForAppearance"));
        Assert.That(missing.Requests.Count, Is.EqualTo(1));
    }

    [Test]
    public async Task ControlStateWaitCanExpectAbsenceAndRejectsDialogScopeBeforeIo()
    {
        var missing = new ScriptedSession(MissingControlObservation());
        await missing.ExpectControlStateAsync("target", null,
            new GubbTestControlStateExpectation(Present: false), NoCancellation);
        Assert.That(missing.Requests.Count, Is.EqualTo(1));
        Assert.That(missing.Steps().Single().AttemptedInputEvents, Is.Zero);

        var scoped = new ScriptedSession();
        await Assert.ThrowsAsync<NotSupportedException>(async () =>
            await scoped.ReadControlStateAsync("target", "0123456789abcdef0123456789abcdef", NoCancellation));
        Assert.That(scoped.Requests, Is.Empty);

        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await scoped.ExpectControlStateAsync("target", null, new GubbTestControlStateExpectation(), NoCancellation));
        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await scoped.ExpectControlStateAsync("target", null,
                new GubbTestControlStateExpectation(Present: false, WaitForAppearance: true), NoCancellation));
        Assert.That(scoped.Requests, Is.Empty);
    }

    [Test]
    public async Task ControlStateWaitPreservesDeadlineAndCallerCancellation()
    {
        var timeout = new ScriptedSession(true, TimeSpan.FromMilliseconds(80), true,
            new TestingObservation("not-ready") { ControlStateProtocol = TestingProtocol.ControlStateProtocolName });
        await Assert.ThrowsAsync<TimeoutException>(async () => await timeout.ExpectControlStateAsync("target", null,
            new GubbTestControlStateExpectation(Present: true, WaitForAppearance: true), NoCancellation));
        Assert.That(timeout.Requests.Count, Is.GreaterThan(0));
        Assert.That(timeout.Steps().Single().AttemptedInputEvents, Is.Zero);

        var cancelled = new ScriptedSession(true, TimeSpan.FromSeconds(2), true,
            new TestingObservation("not-ready") { ControlStateProtocol = TestingProtocol.ControlStateProtocolName });
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(10));
        await Assert.CatchAsync<OperationCanceledException>(async () => await cancelled.ExpectControlStateAsync("target", null,
            new GubbTestControlStateExpectation(Focused: true, WaitForAppearance: true), cancellation.Token));
        Assert.That(cancelled.Requests.Count, Is.GreaterThan(0));
        Assert.That(cancelled.Steps().Single().AttemptedInputEvents, Is.Zero);
    }

    [TestCase("missing")]
    [TestCase("not-ready")]
    public async Task ControlStateWaitClearsOldFactsWhenLastPollHasNoCurrentElement(string lastStatus)
    {
        TestingObservation latest = lastStatus == "missing" ? MissingControlObservation() :
            new TestingObservation("not-ready") { ControlStateProtocol = TestingProtocol.ControlStateProtocolName };
        var session = new ScriptedSession(true, TimeSpan.FromMilliseconds(80), true,
            ControlObservation("ok", focused: true, bounds: new TestingBounds(1, 2, 30, 20),
                clip: new TestingBounds(1, 2, 30, 20)), latest);

        await Assert.ThrowsAsync<TimeoutException>(async () => await session.ExpectControlStateAsync("target", null,
            new GubbTestControlStateExpectation(Present: true, Focused: false, WaitForAppearance: true), NoCancellation));

        GubbTestStep step = session.Steps().Single();
        Assert.That(step.Status, Is.EqualTo(lastStatus));
        Assert.That(step.ElementKind, Is.Null);
        Assert.That(step.ElementIdentity, Is.Null);
        Assert.That(step.ElementWindowId, Is.Null);
        Assert.That(step.TargetLeft, Is.Null);
        Assert.That(step.TargetClipWidth, Is.Null);
        Assert.That(step.AttemptedInputEvents, Is.Zero);
    }

    [Test]
    public void TestingDispatcherRejectsControlStateMixedWithDialogMetadata()
    {
        const string token = "0123456789abcdef0123456789abcdef";
        var waylandTextBoxState = new TestingRequest("target")
        {
            ControlStateProtocol = TestingProtocol.ControlStateProtocolName,
            WaylandKeyboardProtocol = TestingProtocol.WaylandKeyboardProtocolName,
            DialogToken = token
        };

        foreach (TestingRequest request in new[]
        {
            new TestingRequest("target")
            {
                ControlStateProtocol = TestingProtocol.ControlStateProtocolName,
                DialogToken = token
            },
            new TestingRequest("target")
            {
                ControlStateProtocol = TestingProtocol.ControlStateProtocolName,
                DialogRole = "FilePicker"
            }
        })
        {
            TestingObservation? reply = GubbTestHost.Connection.RejectControlStateDialogMix(request);
            Assert.That(reply?.Status, Is.EqualTo("invalid"));
            Assert.That(reply?.ControlStateProtocol, Is.EqualTo(TestingProtocol.ControlStateProtocolName));
            Assert.That(reply?.Detail, Does.Contain("scoped dialog"));
        }

        Assert.That(GubbTestHost.Connection.RejectControlStateDialogMix(waylandTextBoxState), Is.Null);
        Assert.That(GubbTestHost.Connection.RejectControlStateDialogMix(waylandTextBoxState with { ReadKeyboardFacts = true })?.Status,
            Is.EqualTo("invalid"));
        Assert.That(GubbTestHost.Connection.RejectControlStateDialogMix(waylandTextBoxState with { SliderActionTarget = new(1, 1, 0, 0) })?.Status,
            Is.EqualTo("invalid"));
        Assert.That(GubbTestHost.Connection.RejectControlStateDialogMix(waylandTextBoxState with
            { WaylandKeyboardProtocol = "future-wayland-keyboard-v2" })?.Status, Is.EqualTo("invalid"));
        Assert.That(GubbTestHost.Connection.RejectControlStateDialogMix(new TestingRequest("target")
            { ControlStateProtocol = TestingProtocol.ControlStateProtocolName }), Is.Null);
    }

    [Test]
    public void ScopedControlStateRequiresAnAuthenticatedWaylandUiFormTextBoxEnvelope()
    {
        const string token = "0123456789abcdef0123456789abcdef";
        var request = new TestingRequest("name")
        {
            DialogToken = token,
            ControlStateProtocol = TestingProtocol.ControlStateProtocolName,
            WaylandKeyboardProtocol = TestingProtocol.WaylandKeyboardProtocolName
        };
        var waylandForm = new GubbTestHost.Connection.DialogBinding(token, "dialog", "UiForm", "Preferences", 7, 0,
            SurfaceId: 41);
        var windowsForm = waylandForm with { SurfaceId = null, Handle = 42 };
        var waylandPicker = waylandForm with { Role = "FilePicker" };
        var bindingWithoutWaylandSurface = waylandForm with { SurfaceId = null };

        Assert.That(GubbTestHost.Connection.IsWaylandUiFormTextBoxStateRequest(request, waylandForm), Is.True);
        Assert.That(GubbTestHost.Connection.IsWaylandUiFormTextBoxStateRequest(request with { Id = null }, waylandForm), Is.False);
        Assert.That(GubbTestHost.Connection.IsWaylandUiFormTextBoxStateRequest(request with { X = 2, Y = 3 }, waylandForm), Is.False);
        Assert.That(GubbTestHost.Connection.IsWaylandUiFormTextBoxStateRequest(request with { DialogToken = "bad" }, waylandForm), Is.False);
        Assert.That(GubbTestHost.Connection.IsWaylandUiFormTextBoxStateRequest(request with { ReadKeyboardFacts = true }, waylandForm), Is.False);
        Assert.That(GubbTestHost.Connection.IsWaylandUiFormTextBoxStateRequest(request with
            { SliderActionTarget = new(1, 1, 0, 0) }, waylandForm), Is.False);
        Assert.That(GubbTestHost.Connection.IsWaylandUiFormTextBoxStateRequest(request with
            { WaylandKeyboardProtocol = "future-wayland-keyboard-v2" }, waylandForm), Is.False);
        Assert.That(GubbTestHost.Connection.IsWaylandUiFormTextBoxStateRequest(request, windowsForm), Is.False);
        Assert.That(GubbTestHost.Connection.IsWaylandUiFormTextBoxStateRequest(request, waylandPicker), Is.False);
        Assert.That(GubbTestHost.Connection.IsWaylandUiFormTextBoxStateRequest(request, bindingWithoutWaylandSurface), Is.False);
    }

    [Test]
    public void LiveInspectionRequestValidationRequiresOneVersionedScopeAndMatchingReferences()
    {
        static TestingRequest Live(TestingLiveInspectionRequest request) => new()
        {
            LiveInspectionProtocol = TestingProtocol.LiveInspectionProtocolName,
            LiveInspection = request
        };

        Assert.That(GubbTestHost.ValidateRequestFields(Live(new TestingLiveInspectionRequest(
            TestingProtocol.LiveInspectionWindowScopeName))), Is.Null);
        Assert.That(GubbTestHost.ValidateRequestFields(Live(new TestingLiveInspectionRequest(
            TestingProtocol.LiveInspectionSubtreeScopeName, TargetId: "count"))), Is.Null);
        Assert.That(GubbTestHost.ValidateRequestFields(Live(new TestingLiveInspectionRequest(
            TestingProtocol.LiveInspectionSubtreeScopeName, RootIdentity: 8, RootAttachment: 3))), Is.Null);
        Assert.That(GubbTestHost.ValidateRequestFields(Live(new TestingLiveInspectionRequest(
            TestingProtocol.LiveInspectionWindowScopeName, RootIdentity: 2, RootAttachment: 4,
            ContinuationIdentity: 7, ContinuationAttachment: 5))), Is.Null);

        TestingObservation missing = GubbTestHost.ValidateRequestFields(new TestingRequest
        {
            LiveInspectionProtocol = TestingProtocol.LiveInspectionProtocolName
        })!;
        Assert.That(missing.Status, Is.EqualTo("invalid"));
        TestingObservation unsupported = GubbTestHost.ValidateRequestFields(new TestingRequest
        {
            LiveInspectionProtocol = "future-inspection-v2",
            LiveInspection = new TestingLiveInspectionRequest(TestingProtocol.LiveInspectionWindowScopeName)
        })!;
        Assert.That(unsupported.Status, Is.EqualTo("unsupported"));

        foreach (TestingRequest invalid in new[]
        {
            Live(new TestingLiveInspectionRequest(TestingProtocol.LiveInspectionWindowScopeName, RootIdentity: 2)),
            Live(new TestingLiveInspectionRequest(TestingProtocol.LiveInspectionSubtreeScopeName, TargetId: "")),
            Live(new TestingLiveInspectionRequest(TestingProtocol.LiveInspectionSubtreeScopeName,
                RootIdentity: 2, RootAttachment: 4, TargetId: "count")),
            Live(new TestingLiveInspectionRequest(TestingProtocol.LiveInspectionWindowScopeName,
                ContinuationIdentity: 7, ContinuationAttachment: 5)),
            Live(new TestingLiveInspectionRequest(TestingProtocol.LiveInspectionSubtreeScopeName,
                RootIdentity: 2, RootAttachment: 4, ContinuationIdentity: 7)),
            Live(new TestingLiveInspectionRequest(TestingProtocol.LiveInspectionWindowScopeName)) with { X = 12 },
            Live(new TestingLiveInspectionRequest(TestingProtocol.LiveInspectionWindowScopeName)) with
                { DialogToken = new string('0', 32) }
        })
            Assert.That(GubbTestHost.ValidateRequestFields(invalid)?.Status, Is.EqualTo("invalid"));
    }

    [Test]
    public void ExactTargetRequestValidationKeepsTheObservedReferenceAndOnlyPermittedModes()
    {
        var exact = new TestingExactTargetReference("test-window", TestingProtocol.LiveInspectionWindowScopeName,
            1, 2, 3, 4, 5, 6,
            new TestingExactTargetMarker(7, 8, "Town", TestingProtocol.ExactTargetFollowingTextBoxRelation));
        static TestingRequest Exact(TestingExactTargetReference target) => new()
        {
            ExactTargetProtocol = TestingProtocol.ExactTargetProtocolName,
            ExactTarget = target
        };

        Assert.That(GubbTestHost.ValidateRequestFields(Exact(exact)), Is.Null);
        Assert.That(GubbTestHost.ValidateRequestFields(Exact(exact) with
        {
            TextStateProtocol = TestingProtocol.TextStateProtocolName,
            AfterInputSequence = 5,
            WaylandKeyboardProtocol = TestingProtocol.WaylandKeyboardProtocolName
        }), Is.Null);
        Assert.That(GubbTestHost.ValidateRequestFields(Exact(exact) with
        {
            TextEditorScrollProtocol = TestingProtocol.TextEditorScrollDriverProtocolName
        }), Is.Null);

        foreach (TestingRequest invalid in new[]
        {
            Exact(exact) with { ExactTargetProtocol = null },
            Exact(exact) with { DialogToken = new string('0', 32) },
            Exact(exact) with { LiveInspectionProtocol = TestingProtocol.LiveInspectionProtocolName },
            Exact(exact) with { X = 2, Y = 3, TextStateProtocol = TestingProtocol.TextStateProtocolName },
            Exact(exact with { Marker = new TestingExactTargetMarker(7, 8, "Town", "nearest-label") }),
            Exact(exact with { Marker = new TestingExactTargetMarker(7, 8, null!, TestingProtocol.ExactTargetFollowingTextBoxRelation) })
        })
            Assert.That(GubbTestHost.ValidateRequestFields(invalid)?.Status, Is.EqualTo("invalid"));

        TestingObservation unsupported = GubbTestHost.ValidateRequestFields(Exact(exact) with
        {
            ExactTargetProtocol = "gubb-exact-target-v2"
        })!;
        Assert.That(unsupported.Status, Is.EqualTo("unsupported"));
        Assert.That(unsupported.ExactTargetProtocol, Is.Null);
    }

    [Test]
    public void ComboBoxEditorReferenceRequiresOneOwnerLookupOrOnePinnedEditorTarget()
    {
        var lookup = new TestingRequest
        {
            ComboBoxEditorProtocol = TestingProtocol.ComboBoxEditorProtocolName,
            ComboBoxEditorOwnerId = "choice"
        };
        Assert.That(GubbTestHost.ValidateRequestFields(lookup), Is.Null);
        Assert.That(GubbTestHost.ValidateRequestFields(lookup with { X = 1, Y = 2 })?.Status, Is.EqualTo("invalid"));
        Assert.That(GubbTestHost.ValidateRequestFields(lookup with { ExactTargetProtocol = TestingProtocol.ExactTargetProtocolName })?.Status,
            Is.EqualTo("invalid"));
        Assert.That(GubbTestHost.ValidateRequestFields(lookup with { ComboBoxEditorProtocol = "future-combo-editor" })?.Status,
            Is.EqualTo("unsupported"));

        var editor = new TestingExactTargetReference("test-window", TestingProtocol.LiveInspectionWindowScopeName,
            1, 2, 3, 4, 5, 6, ComboBoxOwner: new TestingComboBoxOwnerReference(7, 8));
        var pinned = new TestingRequest
        {
            ComboBoxEditorProtocol = TestingProtocol.ComboBoxEditorProtocolName,
            ExactTargetProtocol = TestingProtocol.ExactTargetProtocolName,
            ExactTarget = editor
        };
        Assert.That(GubbTestHost.ValidateRequestFields(pinned), Is.Null);
        Assert.That(GubbTestHost.ValidateRequestFields(pinned with
        {
            ExactTarget = editor with { ComboBoxOwner = null }
        })?.Status, Is.EqualTo("invalid"));
        Assert.That(GubbTestHost.ValidateRequestFields(new TestingRequest
        {
            ExactTargetProtocol = TestingProtocol.ExactTargetProtocolName,
            ExactTarget = editor
        })?.Status, Is.EqualTo("invalid"),
            "A ComboBox owner pin is accepted only when the matching editor protocol is present.");
    }

    [Test]
    public void DialogRetirementHostAcknowledgesOnlyExactRecordedTokensAcrossSuccessorReplacement()
    {
        const string oldToken = "0123456789abcdef0123456789abcdef";
        const string successorToken = "fedcba9876543210fedcba9876543210";
        var old = new GubbTestHost.Connection.DialogBinding(oldToken, "old-window", "FilePicker", "Open", 8, 41);
        var successor = new GubbTestHost.Connection.DialogBinding(successorToken, "new-window", "FilePicker", "Open", 9, 42);
        var request = new TestingRequest
        {
            DialogToken = oldToken,
            DialogRetirementProtocol = TestingProtocol.DialogRetirementProtocolName
        };
        var retired = new Dictionary<string, GubbTestHost.Connection.DialogBinding>(StringComparer.Ordinal)
        {
            [oldToken] = old
        };

        TestingObservation beforeSuccessorPoll = GubbTestHost.Connection.DialogRetirementReply(
            request, retired, null);
        TestingObservation afterSuccessorPoll = GubbTestHost.Connection.DialogRetirementReply(
            request, retired, successor);

        foreach (TestingObservation reply in new[] { beforeSuccessorPoll, afterSuccessorPoll })
        {
            Assert.That(reply.Status, Is.EqualTo("retired"));
            Assert.That(reply.DialogToken, Is.EqualTo(oldToken));
            Assert.That(reply.DialogRole, Is.EqualTo("FilePicker"));
        }

        TestingObservation unknown = GubbTestHost.Connection.DialogRetirementReply(
            request with { DialogToken = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa" }, retired, successor);
        Assert.That(unknown.Status, Is.EqualTo("stale"));
        TestingObservation malformed = GubbTestHost.Connection.DialogRetirementReply(
            request with { Id = "action" }, retired, successor);
        Assert.That(malformed.Status, Is.EqualTo("invalid"));

        TestingObservation live = GubbTestHost.Connection.DialogRetirementReply(
            request with { DialogToken = successorToken }, retired, successor);
        Assert.That(live.Status, Is.EqualTo("not-ready"));

        TestingObservation mixedAfterRetirement = GubbTestHost.Connection.DialogRetirementReply(request with
        {
            ControlStateProtocol = TestingProtocol.ControlStateProtocolName,
            WaylandKeyboardProtocol = TestingProtocol.WaylandKeyboardProtocolName
        }, retired, null);
        Assert.That(mixedAfterRetirement.Status, Is.EqualTo("invalid"));
    }

    [Test]
    public void DialogRetirementHostDoesNotInferReceiptsForVetoOwnerLossOrFailedDestroy()
    {
        var before = new UiNativeTarget(UiNativeTargetKind.Win32, 1, 41);
        var destroyed = new UiNativeTarget(UiNativeTargetKind.Win32, 1, 0);
        var stillLive = new UiNativeTarget(UiNativeTargetKind.Win32, 1, 41);

        Assert.That(GubbTestHost.Connection.IsVerifiedWin32Retirement(before, destroyed, cleanupSucceeded: true,
            exactStartedOwnerReservation: true), Is.True);
        Assert.That(GubbTestHost.Connection.IsVerifiedWin32Retirement(before, stillLive, cleanupSucceeded: false,
            exactStartedOwnerReservation: true), Is.False);
        Assert.That(GubbTestHost.Connection.IsVerifiedWin32Retirement(before, destroyed, cleanupSucceeded: false,
            exactStartedOwnerReservation: true), Is.False);
        Assert.That(GubbTestHost.Connection.IsVerifiedWin32Retirement(before, destroyed, cleanupSucceeded: true,
            exactStartedOwnerReservation: false), Is.False);
        Assert.That(GubbTestHost.Connection.IsVerifiedWin32Retirement(default, destroyed, cleanupSucceeded: true,
            exactStartedOwnerReservation: true), Is.False);
    }

    [Test]
    public void CommittedObservationGeometryRetainsZeroSizeClipForFullyClippedControls()
    {
        using var root = new UiRoot();
        var clipped = new Button("");
        clipped.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        clipped.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(20));
        clipped.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(20));
        clipped.LocalStyle.Set(LayoutProperties.MarginLeft, 100d);
        root.AddChild(clipped);
        using var coordinator = new ControlCoordinator(root, static () => { });
        coordinator.Update(new LogicalBounds(0, 0, 40, 40));

        Assert.That(coordinator.TryGetObservationPlacement(clipped, out LogicalBounds bounds, out LogicalBounds clip), Is.True);
        LogicalBounds effective = bounds.Intersect(clip).Intersect(new LogicalBounds(0, 0, 40, 40));
        Assert.That(bounds.X, Is.EqualTo(100));
        Assert.That(effective.X, Is.EqualTo(100));
        Assert.That(effective.Width, Is.Zero);
        Assert.That(effective.Height, Is.EqualTo(20));
        Assert.That(coordinator.TryGetDisplayPlacement(clipped, out _, out _, completedLayoutOnly: true), Is.False);
    }

    private static TestingObservation MissingControlObservation() =>
        new("missing", Window("owner", 1, "Owner") with { Revision = 9 })
        { ControlStateProtocol = TestingProtocol.ControlStateProtocolName };

    private static TestingObservation CaseElementObservation(string observedId, string text,
        double left = 12, double top = 24, double width = 180, double height = 20) =>
        new("ok", Window("owner", 1, "Owner"), new TestingElement(observedId, "Label", null,
            true, true, false, text, true, null, null, left, top, width, height));

    private static TestingObservation ComboBoxSelectionObservation(string observedId) =>
        new("ok", Window("owner", 1, "Owner") with { Revision = 9 },
            new TestingElement(observedId, "ComboBox", null, true, true, false, null, false,
                null, null, 0, 0, 100, 24))
        {
            ControlStateProtocol = TestingProtocol.ControlStateProtocolName,
            ControlState = new TestingControlState(73, 2, 9, "owner", true, true, false, false,
                new TestingBounds(0, 0, 100, 24), new TestingBounds(0, 0, 100, 24))
            {
                Value = new TestingControlValue("ComboBox")
                {
                    SelectedIndex = 1,
                    ItemCount = 3,
                    SelectedItem = "Second choice",
                    SelectedItemLength = 13,
                    SelectedItemOmitted = false,
                    ContentRevision = 7
                }
            }
        };

    private static async Task ReadObservationAsync(ScriptedSession session, string route, string id,
        CancellationToken token)
    {
        if (route == "case-element")
            _ = await new GubbTestWindow(session).ById(id).ObserveForCaseAsync(token);
        else
            _ = await new GubbTestWindow(session).ById(id).AsComboBox().ReadSelectionAsync(token);
    }

    private static TestingObservation ControlObservation(string status, bool enabled = true, bool visible = true,
        bool focused = false, bool pointerCandidateEligible = false, TestingBounds? bounds = null,
        TestingBounds? clip = null, string kind = "Button") =>
        new(status, Window("owner", 1, "Owner") with { Revision = 9 }, new TestingElement("target", kind, null,
            enabled, visible, focused, null, false, null, null, null, null, null, null))
        {
            ControlStateProtocol = TestingProtocol.ControlStateProtocolName,
            ControlState = new TestingControlState(73, 2, 9, "owner", enabled, visible, focused,
                pointerCandidateEligible, bounds, clip)
        };

    private static TestingObservation ControlDetailsObservation(string id, TestingControlInspection details,
        string status = "ok") =>
        new(status, Window("owner", 41, "Owner"),
            status == "ok"
                ? new TestingElement(id, "IndicatorButton", null, true, true, false, null, false,
                    null, null, 10, 10, 80, 24)
                : null)
        {
            ControlInspectionProtocol = TestingProtocol.ControlInspectionProtocolName,
            ControlInspection = details,
            ExactTargetProtocol = TestingProtocol.ExactTargetProtocolName,
            ExactTarget = new TestingExactTargetReference("owner", "window", 73, 2,
                74, 3, 73, null)
        };

    private static TestingObservation CalendarDateObservation(string kind, bool popupOpen, string? selectedDate,
        string? displayMonth, string? calendarSelectedDate = null, string? candidateDate = null,
        bool? admission = null, long mappingRevision = 8) =>
        new("ok", Window("owner", 1, "Owner") with { Revision = 9 },
            new TestingElement("dates", kind, null, true, true, false, null, false,
                null, null, null, null, null, null))
        {
            CalendarDateProtocol = TestingProtocol.CalendarDateProtocolName,
            CalendarDate = new TestingCalendarDateState(73, 2, 9, "owner", 11, selectedDate,
                "2020-01-01", "2030-12-31", true, true,
                kind == "DatePicker" && popupOpen ? 4 : null, displayMonth is null ? null : mappingRevision, displayMonth,
                calendarSelectedDate, candidateDate),
            CalendarDateAdmission = admission.HasValue
                ? new TestingCalendarDateAdmission(admission.Value, admission.Value ? null : "owner-popup-month-or-date-changed")
                : null
        };

    private static TestingObservation ValueControlObservation(string kind, bool enabled, bool focused,
        TestingControlValue value) =>
        new("ok", Window("owner", 1, "Owner") with { Revision = 9 }, new TestingElement("target", kind, null,
            enabled, true, focused, null, false, null, null, null, null, null, null))
        {
            ControlStateProtocol = TestingProtocol.ControlStateProtocolName,
            ControlState = new TestingControlState(73, 2, 9, "owner", enabled, true, focused, false,
                new TestingBounds(0, 0, 100, 20), new TestingBounds(0, 0, 100, 20)) { Value = value }
        };

    [Test]
    public async Task ScopedDialogIsBoundToReturnedIdentityAndRetirementClearsIt()
    {
        const string token = "0123456789abcdef0123456789abcdef";
        var session = new ScriptedSession(
            new TestingObservation("ok", Window("dialog-1", 41, "Open"))
            {
                DialogProtocol = "gubb-dialog-v1", DialogRole = "FilePicker", DialogToken = token
            },
            new TestingObservation("retired")
            {
                DialogProtocol = "gubb-dialog-v1", DialogRole = "FilePicker", DialogToken = token
            });

        GubbTestDialog dialog = await session.WaitForDialogAsync(GubbTestDialogRole.FilePicker, "Open", NoCancellation);
        Assert.That(dialog.Role, Is.EqualTo(GubbTestDialogRole.FilePicker));
        Assert.That(dialog.Title, Is.EqualTo("Open"));
        Assert.That(session.ReadDialogHandle(token), Is.EqualTo((nint)41));
        Assert.That(session.Requests[0].DialogTitle, Is.EqualTo("Open"));

        await session.WaitForDialogRetirementAsync(token, GubbTestDialogRole.FilePicker, NoCancellation);

        Assert.That(session.Requests[1].DialogRetirementProtocol,
            Is.EqualTo(TestingProtocol.DialogRetirementProtocolName));
        Assert.That(session.Requests[1].DialogToken, Is.EqualTo(token));
        Assert.Throws<InvalidOperationException>(() => session.ReadDialogHandle(token));
        Assert.That(session.RetiredTokens, Is.EqualTo(new[] { token }));
        session.VerifyScriptComplete();
    }

    [Test]
    public async Task ScopedDialogRetirementRejectsAcknowledgementForAnotherToken()
    {
        const string token = "0123456789abcdef0123456789abcdef";
        const string otherToken = "fedcba9876543210fedcba9876543210";
        var session = new ScriptedSession(
            new TestingObservation("ok", Window("dialog-1", 41, "Open"))
            {
                DialogProtocol = "gubb-dialog-v1", DialogRole = "FilePicker", DialogToken = token
            },
            new TestingObservation("retired")
            {
                DialogProtocol = "gubb-dialog-v1", DialogRole = "FilePicker", DialogToken = otherToken
            });

        await session.WaitForDialogAsync(GubbTestDialogRole.FilePicker, "Open", NoCancellation);
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await session.WaitForDialogRetirementAsync(token, GubbTestDialogRole.FilePicker, NoCancellation));

        Assert.That(session.ReadDialogHandle(token), Is.EqualTo((nint)41));
        Assert.That(session.RetiredTokens, Is.Empty);
    }

    [Test]
    public async Task OldDialogRetirementDoesNotClearSameTitleRoleSuccessor()
    {
        const string oldToken = "0123456789abcdef0123456789abcdef";
        const string successorToken = "fedcba9876543210fedcba9876543210";
        var session = new ScriptedSession(
            new TestingObservation("ok", Window("old-dialog", 41, "Open"))
            {
                DialogProtocol = "gubb-dialog-v1", DialogRole = "FilePicker", DialogToken = oldToken
            },
            new TestingObservation("ok", Window("successor-dialog", 42, "Open"))
            {
                DialogProtocol = "gubb-dialog-v1", DialogRole = "FilePicker", DialogToken = successorToken
            },
            new TestingObservation("retired")
            {
                DialogProtocol = "gubb-dialog-v1", DialogRole = "FilePicker", DialogToken = oldToken
            });

        GubbTestDialog oldDialog = await session.WaitForDialogAsync(GubbTestDialogRole.FilePicker, "Open", NoCancellation);
        GubbTestDialog successor = await session.WaitForDialogAsync(GubbTestDialogRole.FilePicker, "Open", NoCancellation);
        await oldDialog.WaitForRetirementAsync(NoCancellation);

        Assert.That(session.Requests[2].DialogToken, Is.EqualTo(oldToken));
        Assert.That(session.Requests[2].DialogRetirementProtocol,
            Is.EqualTo(TestingProtocol.DialogRetirementProtocolName));
        Assert.That(session.ReadDialogHandle(successorToken), Is.EqualTo((nint)42));
        Assert.Throws<InvalidOperationException>(() => session.ReadDialogHandle(oldToken));
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await oldDialog.ById("gubb-dialog-file-name").ClickAsync(NoCancellation));
        Assert.That(session.ReadDialogHandle(successorToken), Is.EqualTo((nint)42));
        Assert.That(session.RetiredTokens, Is.EqualTo(new[] { oldToken }));
    }

    [Test]
    public void WaylandTextBoxTypingAdmissionRequiresTheCurrentWritableChildAndPinsReplacementIdentity()
    {
        const string id = "quote-quantity";
        var window = new TestingWindow("ui-form-child", 0, "Wayland", "Software", "None", "Quote", 1,
            0, 0, 400, 300, 400, 300, 42, true);
        var element = new TestingElement(id, "TextBox", null, true, true, true, null, false,
            null, null, null, null, null, null);
        var state = new TestingControlState(73, 2, 42, window.Id, true, true, true, false, null, null)
        {
            TextReadOnly = false
        };

        TestingObservation Observation(TestingControlState current, TestingElement? currentElement = null,
            TestingWindow? currentWindow = null, string? protocol = TestingProtocol.ControlStateProtocolName) =>
            new("ok", currentWindow ?? window, currentElement ?? element)
            {
                ControlStateProtocol = protocol,
                ControlState = current
            };

        Assert.DoesNotThrow(() => LinuxGubbTestSession.RequireCurrentWritableTextBoxState(
            Observation(state), id, null));
        Assert.DoesNotThrow(() => LinuxGubbTestSession.RequireCurrentWritableTextBoxState(
            Observation(state), id, state));
        Assert.DoesNotThrow(() => LinuxGubbTestSession.RequireCurrentWritableTextBoxState(
            Observation(state with { WindowRevision = 43 }, currentWindow: window with { Revision = 43 }), id, state),
            "The state must match this observation's revision; the first admitted revision may advance while typing.");

        var sameIdReplacement = new TestingControlState(state.Identity + 1, state.Attachment, state.WindowRevision,
            state.WindowId, true, true, true, false, null, null) { TextReadOnly = false };
        InvalidOperationException replaced = Assert.Throws<InvalidOperationException>(() =>
            LinuxGubbTestSession.RequireCurrentWritableTextBoxState(Observation(sameIdReplacement), id, state))!;
        Assert.That(replaced.Message, Does.Contain("replaced"));

        var reattached = state with { Attachment = state.Attachment + 1 };
        InvalidOperationException reattachedFailure = Assert.Throws<InvalidOperationException>(() =>
            LinuxGubbTestSession.RequireCurrentWritableTextBoxState(Observation(reattached), id, state))!;
        Assert.That(reattachedFailure.Message, Does.Contain("replaced"));

        Assert.Throws<InvalidOperationException>(() => LinuxGubbTestSession.RequireCurrentWritableTextBoxState(
            Observation(state, currentElement: element with { Id = "other-id" }), id, state));
        Assert.Throws<InvalidOperationException>(() => LinuxGubbTestSession.RequireCurrentWritableTextBoxState(
            Observation(state with { WindowId = "another-child" }), id, state));
        Assert.Throws<InvalidOperationException>(() => LinuxGubbTestSession.RequireCurrentWritableTextBoxState(
            Observation(state with { WindowRevision = state.WindowRevision - 1 }), id, state));
        Assert.Throws<InvalidOperationException>(() => LinuxGubbTestSession.RequireCurrentWritableTextBoxState(
            Observation(state, currentElement: element with { Focused = false }), id, state));
        Assert.Throws<InvalidOperationException>(() => LinuxGubbTestSession.RequireCurrentWritableTextBoxState(
            Observation(state with { Focused = false }), id, state));
        Assert.Throws<InvalidOperationException>(() => LinuxGubbTestSession.RequireCurrentWritableTextBoxState(
            Observation(state with { Enabled = false }), id, state));
        Assert.Throws<InvalidOperationException>(() => LinuxGubbTestSession.RequireCurrentWritableTextBoxState(
            Observation(state with { Visible = false }), id, state));
        Assert.Throws<InvalidOperationException>(() => LinuxGubbTestSession.RequireCurrentWritableTextBoxState(
            Observation(state with { TextReadOnly = true }), id, state));
        Assert.Throws<InvalidOperationException>(() => LinuxGubbTestSession.RequireCurrentWritableTextBoxState(
            Observation(state, protocol: null), id, state));
    }

    [Test]
    public async Task ScopedDialogRejectsMismatchedTitleAndRecordsFailure()
    {
        var session = new ScriptedSession(new TestingObservation("ok", Window("dialog-1", 41, "Save"))
        {
            DialogProtocol = "gubb-dialog-v1", DialogRole = "FilePicker",
            DialogToken = "0123456789abcdef0123456789abcdef"
        });

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await session.WaitForDialogAsync(GubbTestDialogRole.FilePicker, "Open", NoCancellation));
        Assert.That(session.Steps().Single().Error, Does.Contain("Dialog selection returned 'ok'"));
    }

    [Test]
    public async Task MessageBoxNativeInputFactsRemainWin32Only()
    {
        const string token = "0123456789abcdef0123456789abcdef";
        var session = new ScriptedSession(new TestingObservation("ok", Window("dialog-1", 41, "Confirm operation"))
        {
            DialogProtocol = "gubb-dialog-v1", DialogRole = "MessageBox", DialogToken = token
        });
        GubbTestDialog dialog = await session.WaitForDialogAsync(GubbTestDialogRole.MessageBox,
            "Confirm operation", NoCancellation);

        await Assert.ThrowsAsync<NotSupportedException>(async () =>
            await dialog.ReadNativeInputFactsAsync(NoCancellation));

        Assert.That(session.Requests, Has.Count.EqualTo(1));
        Assert.That(session.Steps().Last().Action, Is.EqualTo("read owned message-box input facts"));
    }

    [Test]
    public async Task DialogValidationAndUnsupportedCapabilityDoNotConsumeObservations()
    {
        var unsupported = new ScriptedSession(false);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () =>
            await unsupported.WaitForDialogAsync((GubbTestDialogRole)99, "Title", NoCancellation));
        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await unsupported.WaitForDialogAsync(GubbTestDialogRole.FilePicker, "  ", NoCancellation));
        await Assert.ThrowsAsync<NotSupportedException>(async () =>
            await unsupported.WaitForDialogAsync(GubbTestDialogRole.FilePicker, "Title", NoCancellation));
        Assert.That(unsupported.Requests, Is.Empty);
    }

    [Test]
    public async Task PromptActionObservationWaitsForAnEmptyPendingReplyAndReturnsTheExactAction()
    {
        var session = new ScriptedSession(
            new TestingObservation("not-ready"),
            PromptActionObservation());

        GubbTestPromptAction action = await new GubbTestWindow(session)
            .ObservePromptActionAsync("ok", "OK", NoCancellation);

        Assert.That(action.ActionId, Is.EqualTo("ok"));
        Assert.That(action.Label, Is.EqualTo("OK"));
        Assert.That(action.Identity, Is.EqualTo("prompt:12:0:4"));
        Assert.That(action.ObservationElement.HitX, Is.EqualTo(48d));
        Assert.That(action.ObservationElement.HitY, Is.EqualTo(63d));
        Assert.That(action.ObservationElement.Left, Is.EqualTo(24d));
        Assert.That(action.ObservationElement.Top, Is.EqualTo(50d));
        Assert.That(action.ObservationElement.Width, Is.EqualTo(96d));
        Assert.That(action.ObservationElement.Height, Is.EqualTo(28d));
        Assert.That(session.Requests, Is.EqualTo(new[] { PromptActionRequest(), PromptActionRequest() }));
        AssertNoGeometryInput(session);
        session.VerifyScriptComplete();
    }

    [Test]
    public async Task PromptActionObservationRejectsTerminalStaleWithoutRetry()
    {
        var session = new ScriptedSession(new TestingObservation("stale", Detail: "Prompt retired."));

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await new GubbTestWindow(session).ObservePromptActionAsync("ok", "OK", NoCancellation));

        Assert.That(session.Requests, Is.EqualTo(new[] { PromptActionRequest() }));
        Assert.That(session.Steps().Single().Status, Is.EqualTo("stale"));
        AssertNoGeometryInput(session);
    }

    [TestCase("detail")]
    [TestCase("window")]
    public async Task PromptActionObservationRejectsNotReadyThatCarriesFactsWithoutRetry(string attachedFact)
    {
        TestingObservation response = attachedFact == "detail"
            ? new TestingObservation("not-ready", Detail: "Still pending.")
            : new TestingObservation("not-ready", Window("owner", 41, "Owner"));
        var session = new ScriptedSession(response);

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await new GubbTestWindow(session).ObservePromptActionAsync("ok", "OK", NoCancellation));

        Assert.That(session.Requests, Is.EqualTo(new[] { PromptActionRequest() }));
        Assert.That(session.Steps().Single().Status, Is.EqualTo("not-ready"));
        AssertNoGeometryInput(session);
    }

    [Test]
    public async Task PromptActionObservationHonoursItsActionDeadlineForPersistentEmptyPendingReplies()
    {
        var session = new ScriptedSession(true, TimeSpan.FromMilliseconds(120), true,
            new TestingObservation("not-ready"));

        await Assert.ThrowsAsync<TimeoutException>(async () =>
            await new GubbTestWindow(session).ObservePromptActionAsync("ok", "OK", NoCancellation));

        Assert.That(session.Requests.Count, Is.GreaterThan(1));
        Assert.That(session.Requests, Is.All.EqualTo(PromptActionRequest()));
        Assert.That(session.Steps().Single().Status, Is.EqualTo("not-ready"));
        AssertNoGeometryInput(session);
    }

    [Test]
    public async Task PromptActionObservationHonoursCallerCancellationWhileWaiting()
    {
        var session = new ScriptedSession(true, TimeSpan.FromSeconds(2), true,
            new TestingObservation("not-ready"));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await Assert.CatchAsync<OperationCanceledException>(async () =>
            await new GubbTestWindow(session).ObservePromptActionAsync("ok", "OK", cancellation.Token));

        Assert.That(session.Requests.Count, Is.GreaterThan(0));
        Assert.That(session.Requests, Is.All.EqualTo(PromptActionRequest()));
        Assert.That(session.Steps().Single().Status, Is.EqualTo("not-ready"));
        AssertNoGeometryInput(session);
    }

    [Test]
    public async Task FilePickerGeneratedPartLocatorsMatchSupportedPartsAndExactActions()
    {
        const string dialogToken = "0123456789abcdef0123456789abcdef";
        var session = new ScriptedSession(new TestingObservation("ok", Window("picker", 41, "Open"))
        {
            DialogProtocol = "gubb-dialog-v1",
            DialogToken = dialogToken,
            DialogRole = GubbTestDialogRole.FilePicker.ToString()
        });
        GubbTestDialog dialog = await session.WaitForDialogAsync(
            GubbTestDialogRole.FilePicker, "Open", NoCancellation);
        session.CaptureClicks = true;
        await dialog.ByFileName().ClickAsync();
        await dialog.ByLocation().ClickAsync();
        await dialog.FileRow("source.cs").ClickAsync();
        await dialog.ByButtonLabel("Open").ClickAsync();
        await dialog.OverwriteAction("Replace").ClickAsync();

        Assert.That(session.ClickCalls, Is.EqualTo(new[]
        {
            ("gubb-dialog-file-name", dialogToken, "FileName", (string?)null),
            ("gubb-dialog-file-picker-location", dialogToken, "FilePickerLocation", (string?)null),
            ("gubb-dialog-file-row", dialogToken, "FileRow", "source.cs"),
            ("gubb-dialog-button-label", dialogToken, "ButtonLabel", "Open"),
            ("gubb-dialog-picker-overwrite-action", dialogToken, "PickerOverwriteAction", "Replace")
        }));
        Assert.That(TestingProtocol.GeneratedDialogPartId("PromptAction"), Is.Null);
        Assert.That(TestingProtocol.GeneratedDialogPartId("Unknown"), Is.Null);

        TestingRequest location = ScriptedSession.MakeElementRequest(
            "gubb-dialog-file-picker-location", "FilePickerLocation", null);
        Assert.That(location.DialogPart, Is.EqualTo("FilePickerLocation"));
        Assert.That(location.DialogPartIdentity, Is.Null);

        foreach (string action in new[] { "Cancel", "Replace" })
        {
            TestingRequest overwrite = ScriptedSession.MakeElementRequest(
                "gubb-dialog-picker-overwrite-action", "PickerOverwriteAction", action);
            Assert.That(overwrite.DialogLabel, Is.EqualTo(action));
        }

        Assert.Throws<ArgumentException>(() => ScriptedSession.MakeElementRequest(
            "gubb-dialog-picker-overwrite-action", "PickerOverwriteAction", "Save"));
        Assert.Throws<ArgumentException>(() => ScriptedSession.MakeElementRequest(
            "gubb-dialog-file-picker-location", "FilePickerLocation", "Downloads"));
        Assert.Throws<ArgumentException>(() => ScriptedSession.MakeElementRequest(
            "gubb-dialog-file-name", "PickerOverwriteAction", "Cancel"));
        Assert.Throws<ArgumentException>(() => ScriptedSession.MakeElementRequest(
            "gubb-dialog-file-name", "Unknown", null));
    }

    [Test]
    public async Task FailedActionPoisonsLaterActionsAndScriptCompletion()
    {
        var session = new ScriptedSession(new TestingObservation("error", Detail: "scripted host error"));

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await session.ReadTabStateAsync("tabs", NoCancellation));
        Assert.Throws<InvalidOperationException>(() => session.VerifyScriptComplete());
        Assert.That(session.Steps().Single().Error, Does.Contain("scripted host error"));
    }

    private static TestingWindow Window(string id, long handle, string title) =>
        new(id, handle, "memory", "memory", "memory", title, 1, 0, 0, 400, 300, 400, 300, 1, true);

    private static TestingRequest PromptActionRequest() => new("gubb-dialog-prompt-action")
    {
        DialogPart = "PromptAction",
        DialogLabel = "OK",
        DialogActionId = "ok"
    };

    private static TestingObservation PromptActionObservation() =>
        new("ok", Window("owner", 41, "Owner") with { Host = "Win32" },
            new TestingElement("gubb-dialog-prompt-action", "Button", null, true, true, false, null, false,
                48, 63, 24, 50, 96, 28)
            {
                DialogPartIdentity = "prompt:12:0:4",
                PromptActionCandidate = true,
                PromptActionAdmitted = true,
                PromptActionId = "ok"
            });

    private static TestingObservation GeometryObservation(string status, TestingWindow window) =>
        new(status, window);

    private static void AssertNoGeometryInput(ScriptedSession session)
    {
        Assert.That(session.Steps().SelectMany(step => new[]
            { step.AttemptedInputEvents, step.InsertedInputEvents }), Is.All.Zero);
    }

    [Test]
    public void Layout_wait_requires_the_explicit_not_ready_flag_and_ignores_detail_text()
    {
        Assert.That(ScriptedSession.IsLayoutWaitReply(new TestingObservation("not-ready",
            Detail: "different diagnostic wording") { LayoutWaitAllowed = true }), Is.True);
        Assert.That(ScriptedSession.IsLayoutWaitReply(new TestingObservation("not-ready",
            Detail: "Waiting for completed window layout.")), Is.False);
        Assert.That(ScriptedSession.IsLayoutWaitReply(new TestingObservation("not-ready")
        {
            LayoutWaitAllowed = false
        }), Is.False);
        Assert.That(ScriptedSession.IsLayoutWaitReply(new TestingObservation("ok")
        {
            LayoutWaitAllowed = true
        }), Is.False);
    }

    [Test]
    public async Task TreeView_locator_waits_only_for_marked_layout_then_validates_the_ready_protocol()
    {
        const string treeId = "files";
        string[] path = ["Documents", "notes.txt"];
        TestingWindow window = Window("main", 41, "Files") with { Host = "Win32" };
        TestingTreeViewActionGeometry geometry = new(12, 28, 180, 22, 0, 0, 400, 300, 80, 39, 7);
        var ready = new TestingObservation("ok", window,
            new TestingElement(treeId, "TreeView", null, true, true, false, null, false,
                null, null, 12, 28, 180, 160))
        {
            TreeViewActionProtocol = TestingProtocol.TreeViewActionProtocolName,
            TreeViewAction = new TestingTreeViewActionState(5, 6, 7, path, 8, 9, geometry, true)
        };
        var session = new ScriptedSession(
            new TestingObservation("not-ready", Detail: "Waiting for completed window layout.")
            {
                LayoutWaitAllowed = true
            },
            ready);

        GubbTestTreeViewLeafLocator locator = await session.ReadTreeViewLeafLocatorAsync(treeId, path, NoCancellation);

        Assert.That(locator.Id, Is.EqualTo(treeId));
        Assert.That(locator.Path, Is.EqualTo(path));
        Assert.That(locator.WindowId, Is.EqualTo(window.Id));
        Assert.That(locator.Geometry, Is.EqualTo(geometry));
        Assert.That(session.Requests, Has.Count.EqualTo(2));
        Assert.That(session.Requests[0].TreeViewActionProtocol,
            Is.EqualTo(TestingProtocol.TreeViewActionProtocolName));
        Assert.That(session.Steps().SelectMany(step => new[]
            { step.AttemptedInputEvents, step.InsertedInputEvents }), Is.All.Zero);
        session.VerifyScriptComplete();

        var refused = new ScriptedSession(new TestingObservation("not-ready", Detail: "A different operation is pending.")
        {
            TreeViewActionProtocol = TestingProtocol.TreeViewActionProtocolName
        });
        InvalidOperationException? refusal = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await refused.ReadTreeViewLeafLocatorAsync(treeId, path, NoCancellation));
        Assert.That(refused.Requests, Has.Count.EqualTo(1));
        Assert.That(refused.Steps().SelectMany(step => new[]
            { step.AttemptedInputEvents, step.InsertedInputEvents }), Is.All.Zero);
        InvalidOperationException? retainedRefusal = Assert.Throws<InvalidOperationException>(refused.VerifyScriptComplete);
        Assert.That(retainedRefusal, Is.SameAs(refusal));
    }

    [Test]
    public void Initial_layout_wait_rejects_unexpected_observation_facts()
    {
        const long popupRootIdentity = 19;
        var bareWait = new TestingObservation("not-ready", Detail: "the layout is still pending")
        {
            LayoutWaitAllowed = true,
            AnchoredPopupRootIdentity = popupRootIdentity
        };

        Assert.That(ScriptedSession.IsInitialLayoutWaitReply(bareWait, popupRootIdentity), Is.True);
        Assert.That(ScriptedSession.IsInitialLayoutWaitReply(bareWait with { Detail = "different wording" }, popupRootIdentity), Is.True);
        Assert.That(ScriptedSession.IsInitialLayoutWaitReply(bareWait, popupRootIdentity + 1), Is.False);
        Assert.That(ScriptedSession.IsInitialLayoutWaitReply(bareWait with
        {
            Element = new TestingElement("unexpected", "Button", null, true, true, false, null, false,
                null, null, null, null, null, null)
        }, popupRootIdentity), Is.False);
        Assert.That(ScriptedSession.IsInitialLayoutWaitReply(bareWait with
        {
            ExactTargetProtocol = TestingProtocol.ExactTargetProtocolName
        }, popupRootIdentity), Is.False);
    }

    [Test]
    public void Headerless_menu_admission_checks_the_exact_selected_state()
    {
        var unselected = new TestingMenuSnapshot(null, 3, 5, false,
            [new TestingMenuRow(0, 0, "Save", "action", true, false, false)])
        {
            EscapeAdmission = true
        };
        var selected = unselected with
        {
            Rows = [new TestingMenuRow(0, 0, "Save", "action", true, false, true)]
        };

        Assert.That(ScriptedSession.HasHeaderlessAction(unselected, unselected, "Save", requireSelected: false), Is.True);
        Assert.That(ScriptedSession.HasHeaderlessAction(unselected, unselected, "Save", requireSelected: true), Is.False);
        Assert.That(ScriptedSession.HasHeaderlessAction(selected, unselected, "Save", requireSelected: true), Is.True);
        Assert.That(ScriptedSession.HasHeaderlessAction(selected, unselected, "Save", requireSelected: false), Is.False);
        Assert.That(ScriptedSession.HasHeaderlessAction(unselected with
        {
            Rows = [new TestingMenuRow(0, 0, "Save", "action", false, false, false)]
        }, unselected, "Save", requireSelected: false), Is.False);
        Assert.That(ScriptedSession.HasHeaderlessAction(unselected with
        {
            Rows =
            [
                new TestingMenuRow(0, 0, "Save", "action", true, false, false),
                new TestingMenuRow(1, 0, "Save", "action", true, false, false)
            ]
        }, unselected, "Save", requireSelected: false), Is.False);
    }

    private static TestingElement Element(string id) =>
        new(id, "TabView", null, true, true, false, null, false, null, null, 0, 0, 100, 30);

    private sealed class ScriptedSession : GubbTestSession
    {
        private readonly Queue<TestingObservation> _replies;
        private readonly bool _supportsOwnedDialogs;
        private readonly bool _repeatLast;
        private TestingObservation? _lastReply;

        internal ScriptedSession(params TestingObservation[] replies) : this(true, null, false, replies) { }
        internal ScriptedSession(bool supportsOwnedDialogs, params TestingObservation[] replies)
            : this(supportsOwnedDialogs, null, false, replies) { }

        internal ScriptedSession(bool supportsOwnedDialogs, TimeSpan? actionTimeout, bool repeatLast, params TestingObservation[] replies)
            : base(actionTimeout ?? TimeSpan.FromSeconds(2), NoCancellation, value => value)
        {
            _supportsOwnedDialogs = supportsOwnedDialogs;
            _repeatLast = repeatLast;
            _replies = new Queue<TestingObservation>(replies);
        }

        internal List<TestingRequest> Requests { get; } = [];
        internal List<(string? Id, string? DialogToken, string? DialogPart, string? DialogLabel)> ClickCalls { get; } = [];
        internal bool CaptureClicks { get; set; }
        internal bool ResolveClickRequests { get; set; }
        internal bool AcceptOwnedWindowOpenerClicks { get; set; }
        internal TestingOwnedWindowScope? HandoffScopeToReturn { get; set; }
        internal List<string> RetiredTokens { get; } = [];
        internal List<TestingOwnedWindowScope> CloseRequests { get; } = [];
        internal (string Id, long Handle)? ExpectedWindowIdentity { get; init; }
        internal GubbTestKey? LastPressedKey { get; private set; }
        internal ushort? LastPressedCode { get; private set; }
        internal bool TerminalCloseAttemptedDuringPress { get; private set; }
        internal bool TerminalCloseRequestedDuringPress { get; private set; }
        internal bool AcceptPresses { get; set; }
        internal nint ReadDialogHandle(string token) => base.DialogHandle(token);
        internal static bool IsLayoutWaitReply(TestingObservation observation) => IsLayoutWait(observation);
        internal static bool IsInitialLayoutWaitReply(TestingObservation observation, long? popupRootIdentity) =>
            IsInitialLayoutWait(observation, popupRootIdentity);
        internal static bool HasHeaderlessAction(TestingMenuSnapshot? current, TestingMenuSnapshot expected,
            string label, bool requireSelected) => HasHeaderlessMenuAction(current, expected, label, requireSelected);
        internal static TestingRequest MakeElementRequest(string id, string part, string? label) =>
            ElementRequest(id, part, label);

        internal override Task WaitForReadyAsync(CancellationToken token) => Task.CompletedTask;
        protected override bool SupportsOwnedDialogs => _supportsOwnedDialogs;
        protected override void VerifyDialogSelection(string token, TestingObservation observation)
        {
            TestingWindow window = observation.Window ?? throw new InvalidOperationException("Missing fixture window.");
            if (window.Handle <= 0) throw new InvalidOperationException("Invalid fixture handle.");
        }
        protected override void OnDialogRetired(string token) => RetiredTokens.Add(token);
        protected override Task<TestingObservation> ExchangeAsync(TestingRequest request, CancellationToken token)
        {
            Requests.Add(request);
            if (_replies.Count == 0)
            {
                if (_repeatLast && _lastReply is not null) return Task.FromResult(_lastReply);
                throw new InvalidOperationException("No scripted observation remains.");
            }
            _lastReply = _replies.Dequeue();
            return Task.FromResult(_lastReply);
        }
        protected override void ObserveWindow(TestingRequest request, TestingObservation observation)
        {
            if (ExpectedWindowIdentity is { } expected && observation.Window is { } window &&
                (window.Id != expected.Id || window.Handle != expected.Handle))
                throw new InvalidOperationException("The observed main window changed its exact identity.");
        }
        protected override Task RequestOwnedWindowCloseCoreAsync(TestingOwnedWindowScope scope,
            ActionAttempt attempt, CancellationToken token)
        {
            CloseRequests.Add(scope);
            return Task.CompletedTask;
        }
        protected override Task<GubbTestWindowGeometry> ReadWindowGeometryCoreAsync(TestingWindow window,
            ActionAttempt attempt, CancellationToken token) => Task.FromResult(new GubbTestWindowGeometry(
                window.Id, window.Handle, 73, window.Host, window.Renderer, window.Frame, window.Scale,
                window.ContentWidth, window.ContentHeight, window.PixelWidth, window.PixelHeight, window.Revision));
        protected override Task ClickAsync(string? id, string? dialogToken, string? dialogPart, string? dialogLabel,
            ActionAttempt attempt, CancellationToken token, bool requireMenuHeader = false,
            long? expectedMenuRegistrationId = null, long? expectedMenuAttachment = null,
            GubbTestDataGridCellLocator? dataGridCell = null)
        {
            if (attempt.OwnedWindowHandoffRootId is { } handoffRoot && AcceptOwnedWindowOpenerClicks)
            {
                if (HandoffScopeToReturn is { } handoffScope)
                {
                    if (handoffScope.RootId != handoffRoot)
                        throw new InvalidOperationException("The fixture handoff scope had the wrong root.");
                    attempt.OwnedWindowHandoffScope = handoffScope;
                }

                ClickCalls.Add((id, dialogToken, dialogPart, dialogLabel));
                return Task.CompletedTask;
            }
            if (CaptureClicks)
            {
                ClickCalls.Add((id, dialogToken, dialogPart, dialogLabel));
                return Task.CompletedTask;
            }
            if (ResolveClickRequests)
                return ResolveRegionClickAsync(id, dialogToken, dialogPart, dialogLabel, attempt, token);
            if (dialogToken is not null) _ = ReadDialogHandle(dialogToken);
            throw Unsupported();
        }

        private async Task ResolveRegionClickAsync(string? id, string? dialogToken, string? dialogPart,
            string? dialogLabel, ActionAttempt attempt, CancellationToken token)
        {
            TestingObservation observation = await ResolveClickAsync(id, attempt, token, dialogToken,
                dialogPart, dialogLabel).ConfigureAwait(false);
            if (observation is not { Status: "ok", Element: { HitX: not null, HitY: not null } element })
                throw new InvalidOperationException("The fixture did not receive an admitted region hit.");
            Update(attempt, step => step with
            {
                LogicalHitX = element.HitX,
                LogicalHitY = element.HitY
            });
            ClickCalls.Add((id, dialogToken, dialogPart, dialogLabel));
        }
        protected override Task WheelDataGridCellCoreAsync(string id, GubbTestDataGridCellLocator cell,
            GubbTestDataGridWheelAxis axis, int detents, ActionAttempt attempt, CancellationToken token) => throw Unsupported();
        protected override Task<double> WheelElementCoreAsync(string id, GubbTestWheelAxis axis, int amount,
            ActionAttempt attempt, CancellationToken token)
        {
            RecordInsertion(attempt, 1, 1);
            return Task.FromResult(0d);
        }
        protected override Task DoubleClickDataGridCellCoreAsync(string id, GubbTestDataGridCellLocator cell,
            ActionAttempt attempt, CancellationToken token) => throw Unsupported();
        protected override Task TypeLatinKeysDataGridCoreAsync(string id, GubbTestDataGridCellLocator cell,
            string text, ActionAttempt attempt, CancellationToken token) => throw Unsupported();
        protected override Task PressAsync(GubbTestKey key, ushort code, string? dialogToken,
            ActionAttempt attempt, CancellationToken token, Action? beforeDelivery = null)
        {
            if (!AcceptPresses) throw Unsupported();
            LastPressedKey = key;
            LastPressedCode = code;
            beforeDelivery?.Invoke();
            TerminalCloseAttemptedDuringPress = UserCloseAttempted;
            TerminalCloseRequestedDuringPress = UserCloseRequested;
            RecordInsertion(attempt, 2, 2);
            return Task.CompletedTask;
        }
        protected override Task PressChordAsync(GubbTestChord chord, string? dialogToken,
            ActionAttempt attempt, CancellationToken token) => throw Unsupported();
        protected override Task TypeTextAsync(string? id, string text, string? dialogToken, string? dialogPart,
            string? dialogLabel, ActionAttempt attempt, CancellationToken token) => throw Unsupported();
        protected override Task WheelFilePickerRowCoreAsync(string id, string dialogToken, string exactLabel,
            int detents, ActionAttempt attempt, CancellationToken token) => throw Unsupported();
        protected override Task PressMenuEscapeAsync(TestingMenuSnapshot expected, string? dialogToken,
            ActionAttempt attempt, CancellationToken token) => throw Unsupported();
        protected override Task WheelMenuCoreAsync(TestingMenuSnapshot expected, GubbTestMenuRow anchor, int detents,
            ActionAttempt attempt, CancellationToken token) => throw Unsupported();
        protected override Task<GubbTestMenuActionOutcome> ActivateMenuRowCoreAsync(string headerId, string? exactLabel,
            GubbTestMenuRow? row, ActionAttempt attempt, CancellationToken token) => throw Unsupported();

        private static NotSupportedException Unsupported() => new("This fixture does not issue input.");
    }
}
