using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Gubb.Controls;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.UiPilot.Protocol;
using Gubb.Ui;

namespace Gubb.Hosting;

internal sealed record TestingDialogPartLookup(string Status, Control? Control = null, bool? Selected = null,
    string? Identity = null, string? Detail = null, string? ActionId = null);

internal readonly record struct TestingFileRowLookup(string Status, Button? Control = null, bool? Selected = null,
    string? Identity = null, string? Detail = null);

/// <summary>Connects an opted-in window to a local UiPilot runner.</summary>
/// <remarks>On Wayland the runner can open and close a temporary test window to interrupt a held drag.</remarks>
public static partial class GubbTestHost
{
    internal readonly record struct TestingHit(double X, double Y, long ContentRevision);
    private static ReadOnlySpan<double> TestingHitFractions => [0.5, 0.125, 0.875];

    internal static void EnableToolTipTesting(IDisposable connection, Control target) =>
        RequireConnection(connection).EnableToolTipTesting(target);

    internal static (long Generation, string Foreground, string Background)? ReadVisibleToolTipForTesting(
        IDisposable connection, Control target) => RequireConnection(connection).ReadVisibleToolTipForTesting(target);

    internal static TestingDialogPartLookup ResolvePromptActionForTesting(UiWindow owner, string exactActionId,
        string exactLabel, string? expectedIdentity, bool freshObservation = false) =>
        Connection.ResolveTestingPromptAction(owner, exactActionId, exactLabel, expectedIdentity, freshObservation);

    internal static TestingDialogPartLookup ResolveDialogPartForTesting(UiWindow owner, UiWindow child,
        long expectedOwnerModalRevision, string part, string? label, string? expectedIdentity = null) =>
        Connection.ResolveTestingDialogPart(owner, child, expectedOwnerModalRevision, part, label, expectedIdentity);

    private static Connection RequireConnection(IDisposable connection) => connection as Connection ??
        throw new InvalidOperationException("The tool-tip proof requires the active Gubb test-host connection.");

    internal static TestingObservation ObserveLiveInspection(TestingWindow window,
        UiRoot windowRoot, ControlCoordinator coordinator, LogicalBounds viewport,
        TestingLiveInspectionRequest request, CancellationToken token, TestingWaylandObservation? wayland,
        TestingX11Observation? x11)
    {
        TestingObservation Reply(string status, string? detail = null, TestingLiveInspectionPage? page = null) =>
            LiveInspectionReply(status, window, detail, page) with { Wayland = wayland, X11 = x11 };

        UiElement? root = windowRoot;
        string pageScope = TestingProtocol.LiveInspectionWindowScopeName;
        if (request.Scope == TestingProtocol.LiveInspectionSubtreeScopeName)
        {
            pageScope = TestingProtocol.LiveInspectionSubtreeScopeName;
            if (request.TargetId is { } targetId)
            {
                string? targetFailure = TestingElementReader.FindTestingTarget(windowRoot, null, targetId, token,
                    out root, out string? targetDetail);
                if (targetFailure is not null)
                    return Reply(targetFailure, targetDetail);
            }
            else if (!TestingElementReader.TryFindLiveInspectionRoot(windowRoot, request.RootIdentity!.Value,
                request.RootAttachment!.Value, token, out root, out bool exceededLimit))
            {
                if (exceededLimit)
                    return Reply("overflow", "The live inspection root search exceeds the element limit.");

                return Reply("stale",
                    "The exact live inspection subtree root is no longer attached to this window.");
            }
        }
        else if (request.RootIdentity is long expectedRootIdentity &&
            (TestingElementReader.TestingIdentity(windowRoot) != expectedRootIdentity || windowRoot.AttachmentVersion != request.RootAttachment))
        {
            return Reply("stale",
                "The live inspection window root changed before the next page.");
        }

        if (root is null || root.IsDisposed || root.IsDetaching || root.OwnerThreadId is null)
            return Reply("stale", "The live inspection root is no longer attached.");

        long rootIdentity = TestingElementReader.TestingIdentity(root);
        long rootAttachment = root.AttachmentVersion;
        var envelopePage = new TestingLiveInspectionPage(pageScope, rootIdentity, rootAttachment,
            Array.Empty<TestingLiveInspectionElement>(), HasMore: true, long.MaxValue, long.MaxValue);
        int envelopeLength = JsonSerializer.SerializeToUtf8Bytes(Reply("ok", page: envelopePage)).Length;
        TestingLiveInspectionPage? page = TestingElementReader.ReadLiveInspectionPage(root, pageScope,
            rootIdentity, rootAttachment, coordinator, viewport, request, token,
            TestingProtocol.MaximumPayload - envelopeLength, out string? status, out string? detail);
        if (status != "ok") return Reply(status, detail);

        TestingObservation response = Reply("ok", page: page);
        return JsonSerializer.SerializeToUtf8Bytes(response).Length <= TestingProtocol.MaximumPayload
            ? response
            : Reply("overflow", "The live inspection page envelope cannot fit in the protocol message limit.");
    }

    internal static bool IsVisibleForTesting(UiElement element)
    {
        if (!ControlCoordinator.IsVisible(element)) return false;
        for (UiElement? ancestor = element; ancestor is not null; ancestor = ancestor.Parent)
            if (ancestor.TryGetEffectiveStyle(LayoutProperties.Display, out var display) && display.Value == LayoutDisplay.None)
                return false;
        return true;
    }

    private static bool IsAuthenticatedWaylandWindow(TestingWindow window, TestingWaylandObservation? wayland) =>
        window.Host == "Wayland" && window.Handle == 0 && !string.IsNullOrEmpty(window.Id) &&
        wayland is { SurfaceId: > 0, TitleRevision: 0 } &&
        wayland.Marker == wayland.RequestedTitle && wayland.Geometry.ConfigureGeneration > 0 &&
        wayland.Geometry.SurfaceWidth > 0 && wayland.Geometry.SurfaceHeight > 0;

    internal static (double X, double Y)? FindTestHit(ControlCoordinator coordinator, Control control,
        LogicalBounds clipped, TestingRequest request)
    {
        TestingHit? hit = FindTestHitWithRevision(coordinator, control, clipped, request);
        return hit is { } value ? (value.X, value.Y) : null;
    }

    internal static TestingHit? FindTestHitWithRevision(ControlCoordinator coordinator, Control control,
        LogicalBounds clipped, TestingRequest request, Func<double, double, bool>? additionalHitCheck = null)
    {
        bool TryHit(double x, double y, out TestingHit hit)
        {
            hit = default;
            if (!clipped.Contains(x, y) || additionalHitCheck is not null && !additionalHitCheck(x, y))
                return false;
            if (!coordinator.TryGetActualHitPlacement(x, y, out Control? actual,
                    out _, out _, out long contentRevision, completedLayoutOnly: true) || !ReferenceEquals(control, actual))
                return false;
            hit = new TestingHit(x, y, contentRevision);
            return true;
        }

        if (request.X is double requestedX && request.Y is double requestedY)
            return TryHit(requestedX, requestedY, out TestingHit exact) ? exact : null;

        foreach (double fy in TestingHitFractions)
        {
            double y = clipped.Y + clipped.Height * fy;
            foreach (double fx in TestingHitFractions)
            {
                double x = clipped.X + clipped.Width * fx;
                if (TryHit(x, y, out TestingHit candidate)) return candidate;
            }
        }
        return null;
    }

    internal static TestingControlValue? GetTestingControlValue(UiElement element) => element switch
    {
        Slider slider => new TestingControlValue("Slider", Value: slider.Value,
            Minimum: slider.Minimum, Maximum: slider.Maximum),
        Rating rating => new TestingControlValue("Rating", Value: rating.Value,
            Minimum: 0, Maximum: rating.Maximum),
        RangeSlider range => new TestingControlValue("RangeSlider", Minimum: range.Minimum, Maximum: range.Maximum,
            LowerValue: range.LowerValue, UpperValue: range.UpperValue),
        ProgressBar progress => new TestingControlValue("ProgressBar", Value: progress.Value,
            Minimum: 0, Maximum: 100),
        NumericUpDown numeric => new TestingControlValue("NumericUpDown", EditorFocused: numeric.Editor.IsFocused,
            DecimalValue: numeric.Value,
            DecimalMinimum: numeric.Minimum, DecimalMaximum: numeric.Maximum, Increment: numeric.Increment),
        DomainUpDown domain => TestingDomainUpDownValue(domain),
        ComboBox combo => TestingComboBoxValue(combo),
        DropDownList list => TestingDropDownListValue(list),
        CheckBox checkBox => new TestingControlValue("CheckBox", IsChecked: checkBox.IsChecked)
        {
            IsIndeterminate = checkBox.CheckState == CheckBoxCheckState.Indeterminate
        },
        RadioButton radioButton => new TestingControlValue("RadioButton", IsChecked: radioButton.IsChecked),
        ToggleButton toggleButton => new TestingControlValue("ToggleButton", IsChecked: toggleButton.IsChecked),
        _ => null
    };

    internal static TestingTextState CreateTestingTextState(TextBox textBox) => textBox.IsPassword
        ? new TestingTextState("TextBox", IsMasked: true, TextOmitted: true)
        : CreateTestingTextState("TextBox", textBox.Text, textBox.Caret, textBox.SelectionStart, textBox.SelectionLength);

    internal static TestingTextState CreateTestingTextState(TextEditor textEditor) =>
        CreateTestingTextState("TextEditor", textEditor.Text, textEditor.Caret, textEditor.SelectionStart, textEditor.SelectionLength);

    internal static TestingObservation ObserveTabState(TestingWindow window, TestingElement element,
        string? requestedId, TabView tabView, TestingWaylandObservation? wayland)
    {
        if (tabView.IsPendingCompiledLoad || tabView.IsPageMutationInProgress)
            return new TestingObservation("not-ready", window, element,
                Detail: "The TabView has no committed page state yet.")
            { Wayland = wayland };

        int pageCount = tabView.PageCount;
        if (pageCount > TestingProtocol.MaximumTabStatePageCount)
            return new TestingObservation("overflow", window,
                Detail: $"The TabView page count exceeds the {TestingProtocol.MaximumTabStatePageCount}-page observation limit.")
            { Wayland = wayland };
        IReadOnlyList<Button> headers = tabView.Headers;
        if (headers.Count != pageCount)
            return new TestingObservation("error", window, element,
                Detail: "The committed TabView header and page counts differ.")
            { Wayland = wayland };

        int selected = tabView.SelectedIndex;
        if (pageCount == 0 ? selected != -1 : selected < 0 || selected >= pageCount)
            return new TestingObservation("error", window, element,
                Detail: "The committed TabView selected index is outside its page range.")
            { Wayland = wayland };

        var pages = new TestingTabPage[pageCount];
        int textLength = 0;
        for (int index = 0; index < pageCount; index++)
        {
            string title = headers[index].Caption;
            string? pageId = tabView.GetPage(index).Id;
            int idLength = pageId?.Length ?? 0;
            if (title.Length > TestingProtocol.MaximumTabStateTextLength - textLength ||
                idLength > TestingProtocol.MaximumTabStateTextLength - textLength - title.Length)
                return new TestingObservation("overflow", window,
                    Detail: $"The TabView titles and page IDs exceed the {TestingProtocol.MaximumTabStateTextLength}-UTF-16-unit observation limit.")
                { Wayland = wayland };
            textLength += title.Length + idLength;
            pages[index] = new TestingTabPage(index, title, pageId);
        }
        var state = new TestingTabState(selected < 0 ? null : selected, Array.AsReadOnly(pages));
        return new TestingObservation("ok", window, element) { TabState = state, Wayland = wayland };
    }

    internal static bool IsCurrentCalendarDateTarget(Calendar calendar, TestingCalendarDateTarget target,
        DateOnly targetMonth, DateOnly targetDate, ControlCoordinator coordinator, LogicalBounds viewport,
        double? x, double? y, out LogicalBounds bounds, out LogicalBounds visible, out bool hit)
    {
        bounds = default;
        visible = default;
        hit = false;
        if (calendar.TestingIdentity != target.OwnerIdentity || calendar.AttachmentVersion != target.OwnerAttachment ||
            !calendar.IsOwnerEligible || !IsVisibleForTesting(calendar) ||
            calendar.MappingRevision != target.MappingRevision || calendar.DisplayMonth != targetMonth ||
            targetDate.Year != targetMonth.Year || targetDate.Month != targetMonth.Month) return false;
        return calendar.TryGetVisibleDayPlacement(targetDate, coordinator, viewport, x, y,
            out _, out bounds, out visible, out hit);
    }

    private static TestingTextState CreateTestingTextState(string kind, string text, int caretIndex,
        int selectionStart, int selectionLength)
    {
        bool textOmitted = text.Length > TestingProtocol.MaximumTextStateLength;
        return new TestingTextState(kind, IsMasked: false, TextOmitted: textOmitted)
        {
            Text = textOmitted ? null : text,
            TextLength = text.Length,
            CaretIndex = caretIndex,
            SelectionStart = selectionStart,
            SelectionLength = selectionLength
        };
    }

    private static TestingControlValue TestingDomainUpDownValue(DomainUpDown domain)
    {
        string? selected = domain.SelectedItem;
        bool omitted = selected is { Length: > TestingProtocol.MaximumControlValueTextLength };
        return new TestingControlValue("DomainUpDown", EditorFocused: domain.Editor.IsFocused)
        {
            SelectedIndex = domain.SelectedIndex,
            ItemCount = domain.Items.Count,
            SelectedItem = selected is null || omitted ? null : selected,
            SelectedItemLength = selected?.Length,
            SelectedItemOmitted = omitted,
            ContentRevision = domain.Revision
        };
    }

    private static TestingControlValue TestingComboBoxValue(ComboBox combo)
    {
        int selectedIndex = combo.SelectedIndex;
        string? selected = selectedIndex >= 0 ? combo.Items[selectedIndex] : null;
        bool omitted = selected is { Length: > TestingProtocol.MaximumControlValueTextLength };
        return new TestingControlValue("ComboBox")
        {
            SelectedIndex = selectedIndex,
            ItemCount = combo.Items.Count,
            SelectedItem = selected is null || omitted ? null : selected,
            SelectedItemLength = selected?.Length,
            SelectedItemOmitted = omitted,
            ContentRevision = combo.ValueRevision
        };
    }

    private static TestingControlValue TestingDropDownListValue(DropDownList list)
    {
        int selectedIndex = list.SelectedIndex;
        string? selected = list.SelectedValue;
        bool omitted = selected is { Length: > TestingProtocol.MaximumControlValueTextLength };
        return new TestingControlValue("DropDownList")
        {
            SelectedIndex = selectedIndex,
            ItemCount = list.Options.Count,
            SelectedItem = selected is null || omitted ? null : selected,
            SelectedItemLength = selected?.Length,
            SelectedItemOmitted = omitted,
            ContentRevision = list.SelectionRevision
        };
    }

    internal static bool TryGetHeaderPointerTraceBaseRequest(TestingRequest request, out TestingRequest baseRequest)
    {
        baseRequest = request with
        {
            Win32HeaderPointerRouteTraceProtocol = null,
            Win32HeaderPointerRouteTraceAction = null
        };
        return request.Win32HeaderPointerRouteTraceProtocol == TestingProtocol.Win32HeaderPointerRouteTraceProtocolName &&
            request.Id is { Length: > 0 } && request.Win32HeaderPointerRouteTraceAction switch
            {
                "arm" => request.X is null && request.Y is null && baseRequest == new TestingRequest(request.Id),
                "read" => request.X is double x && request.Y is double y && double.IsFinite(x) && double.IsFinite(y) &&
                    baseRequest == new TestingRequest(request.Id, x, y),
                _ => false
            };
    }

    internal static TestingObservation CompleteHeaderPointerTraceReply(TestingObservation observation,
        TestingWin32HeaderPointerRouteTrace trace) => observation with
        {
            Win32HeaderPointerRouteTraceProtocol = TestingProtocol.Win32HeaderPointerRouteTraceProtocolName,
            Win32HeaderPointerRouteTrace = trace
        };

    internal static TestingObservation CaptionObservation(TestingWindow window, string status,
        string? detail, TestingWaylandObservation? wayland, TestingWin32CaptionButtonState? caption = null) =>
        new(status, window, Detail: detail)
        {
            Win32CaptionButton = caption,
            Win32CaptionButtonProtocol = TestingProtocol.Win32CaptionButtonProtocolName,
            Wayland = wayland
        };

    internal static bool MatchesEditorScrollTarget(TestingTextEditorScrollContinuation target,
        long attachment, long contentRevision, long layoutRevision, long gestureId, string orientation, bool dragging) =>
        attachment == target.ElementAttachment && contentRevision == target.ContentRevision &&
        layoutRevision == target.LayoutRevision && gestureId == target.GestureId &&
        orientation == target.Orientation && dragging;

    internal static bool MatchesEditorSelectionTarget(TestingTextEditorSelectionContinuation target,
        long identity, long attachment, long contentRevision, long layoutRevision) =>
        identity == target.ElementIdentity && attachment == target.ElementAttachment &&
        contentRevision == target.ContentRevision && layoutRevision == target.LayoutRevision;

    /// <summary>Connects an open window to the local UiPilot runner when its three private connection variables are present.</summary>
    /// <param name="window">The open window to expose to the authenticated local test session.</param>
    /// <returns>A connection that should be disposed with the window, or null when the test runner did not supply all required variables.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="window"/> is null when the test environment is present.</exception>
    /// <exception cref="InvalidOperationException">The window cannot connect on its current state or owner thread.</exception>
    public static IDisposable? ConnectIfRequested(UiWindow window)
    {
        string? pipeName = Environment.GetEnvironmentVariable(TestingProtocol.PipeEnvironment);
        if (string.IsNullOrWhiteSpace(pipeName)) return null;
        string? session = Environment.GetEnvironmentVariable(TestingProtocol.SessionEnvironment);
        string? secret = Environment.GetEnvironmentVariable(TestingProtocol.SecretEnvironment);
        if (string.IsNullOrWhiteSpace(session) || string.IsNullOrWhiteSpace(secret)) return null;

        ArgumentNullException.ThrowIfNull(window);
        return window.ConnectTestingHost(pipeName, new TestingHello(TestingProtocol.Version, session, secret));
    }

    /// <summary>Registers an independently opened window with an authenticated test connection.</summary>
    /// <param name="connection">The connection returned by <see cref="ConnectIfRequested(UiWindow)"/>.</param>
    /// <param name="companion">An independent top-level window. Call this method on that window's UI thread.</param>
    /// <remarks>
    /// A Win32 or Wayland test connection can observe one companion at a time. Closing it releases the registration.
    /// Wayland registration sets the native title to a test marker and leaves the application's title unchanged.
    /// A null connection or a connection to another platform leaves the window unchanged.
    /// </remarks>
    public static void RegisterCompanionForTesting(IDisposable? connection, UiWindow companion)
    {
        ArgumentNullException.ThrowIfNull(companion);
        if (connection is Connection activeConnection)
            activeConnection.RegisterCompanion(companion);
    }

    internal static TestingObservation? ValidateRequestFields(TestingRequest request)
    {
        if (request.ControlInspectionProtocol is not null || request.ControlInspectionRegionKey is not null)
            return ValidateControlInspectionRequest(request);

        if (request.ComboBoxEditorProtocol is not null || request.ComboBoxEditorOwnerId is not null)
            return ValidateComboBoxEditorRequest(request);

        if (request.ExactTargetProtocol is not null || request.ExactTarget is not null)
            return ValidateExactTargetRequest(request);

        if (request.LiveInspectionProtocol is not null || request.LiveInspection is not null)
            return ValidateLiveInspectionRequest(request);

        if (request.AnchoredPopupRootIdentity is < 0)
            return new TestingObservation("invalid", Detail: "The anchored popup root identity cannot be negative.");
        if (request.AnchoredPopupRootIdentity is not null)
        {
            if (request.AnchoredPopupRootIdentity == 0 &&
                (request with { AnchoredPopupRootIdentity = null }) != new TestingRequest())
                return new TestingObservation("invalid", Detail: "Popup discovery accepts no fields other than the zero root identity.");

            TestingRequest allowedPopupRequest = new(request.Id, request.X, request.Y)
            {
                AnchoredPopupRootIdentity = request.AnchoredPopupRootIdentity,
                ControlStateProtocol = request.ControlStateProtocol,
                TextStateProtocol = request.TextStateProtocol,
                TextEditorScrollProtocol = request.TextEditorScrollProtocol,
                AfterInputSequence = request.AfterInputSequence,
                WaylandKeyboardProtocol = request.WaylandKeyboardProtocol,
                X11KeyboardProtocol = request.X11KeyboardProtocol
            };
            if (request != allowedPopupRequest)
                return new TestingObservation("invalid", Detail: "Anchored popup observation accepts only element, hit, control-state, text-state, editor-scroll and input-receipt fields.");

            if (request.AfterInputSequence.HasValue && request.Id is null &&
                (request with
                {
                    AnchoredPopupRootIdentity = null,
                    AfterInputSequence = null,
                    WaylandKeyboardProtocol = null,
                    X11KeyboardProtocol = null
                }) != new TestingRequest())
                return new TestingObservation("invalid", Detail: "A popup receipt-only continuation accepts only its pinned root identity, input sequence and optional Wayland keyboard request.");
        }

        if (request.WaylandKeyboardProtocol is not null)
        {
            if (request.WaylandKeyboardProtocol != TestingProtocol.WaylandKeyboardProtocolName)
                return new TestingObservation("unsupported", Detail: "The requested Wayland keyboard protocol is unsupported.");
            request = request with { WaylandKeyboardProtocol = null };
        }
        if (request.X11KeyboardProtocol is not null)
        {
            if (request.X11KeyboardProtocol != TestingProtocol.X11KeyboardProtocolName)
                return new TestingObservation("unsupported", Detail: "The requested X11 keyboard protocol is unsupported.");
            request = request with { X11KeyboardProtocol = null };
        }
        if (request.Id is "" || (request.X.HasValue != request.Y.HasValue) ||
            request.X is double x && (request.Id is null || !double.IsFinite(x) || !double.IsFinite(request.Y!.Value)))
            return new TestingObservation("invalid", Detail: "An exact hit requires an element ID and two finite coordinates.");
        if (request.Win32CaptionButtonProtocol is not null || request.Win32CaptionButton.HasValue)
        {
            TestingRequest ordinaryCaptionRequest = request with
            {
                Win32CaptionButtonProtocol = null,
                Win32CaptionButton = null
            };
            if (request.Win32CaptionButtonProtocol is null || request.Win32CaptionButton is not (1 or 2 or 3) ||
                ordinaryCaptionRequest != new TestingRequest())
                return new TestingObservation("invalid", Detail: "Caption hit observation requires one caption button and no element, hit, dialog or other typed protocol.")
                { Win32CaptionButtonProtocol = TestingProtocol.Win32CaptionButtonProtocolName };
            if (request.Win32CaptionButtonProtocol != TestingProtocol.Win32CaptionButtonProtocolName)
                return new TestingObservation("unsupported", Detail: "The requested Win32 caption button protocol is unsupported.")
                { Win32CaptionButtonProtocol = TestingProtocol.Win32CaptionButtonProtocolName };
        }
        if (request.TextStateProtocol is not null &&
            (request.Id is null || request.MenuProtocol is not null || request.X.HasValue))
            return new TestingObservation("invalid", Detail: "Text-state observation requires one element ID without hit-test or menu fields.");
        if (request.TextStateProtocol is not null && request.TabStateProtocol is not null)
            return new TestingObservation("invalid", Detail: "Only one typed state observation can be requested at a time.");
        if (ValidateCalendarRequest(request) is { } calendarRequestError) return calendarRequestError;
        if (request.ControlStateProtocol is not null &&
            (request.ControlStateProtocol != TestingProtocol.ControlStateProtocolName || request.Id is null || request.X.HasValue ||
             request.MenuProtocol is not null || request.TextStateProtocol is not null || request.TextEditorScrollProtocol is not null ||
             request.TextEditorHighlightingProtocol is not null || request.TabStateProtocol is not null || request.DataGridProtocol is not null ||
             request.ComboBoxPopupProtocol is not null || request.ComboBoxDisclosureProtocol is not null ||
             request.TabActionProtocol is not null || request.TabActionTarget is not null || request.DataGridActionTarget is not null ||
             request.DataGridLookup is not null || request.DataGridCells is not null || request.ReadKeyboardFacts ||
             request.MenuActionTarget is not null || request.ComboBoxPopupActionTarget is not null ||
             request.ComboBoxPopupKeyTarget is not null || request.ComboBoxPopupLabel is not null ||
             request.ComboBoxDisclosureTarget is not null || request.TextEditorHighlightingPositions is not null ||
             request.TextEditorScrollContinuation is not null || request.TextEditorSelectionContinuation is not null ||
             request.AfterInputSequence is not null ||
             request.DialogToken is not null || request.DialogProtocol is not null || request.DialogRole is not null ||
             request.DialogTitle is not null || request.DialogPart is not null || request.DialogLabel is not null ||
             request.DialogPartIdentity is not null))
            return new TestingObservation(request.ControlStateProtocol == TestingProtocol.ControlStateProtocolName ? "invalid" : "unsupported",
                Detail: "Control-state observation requires one ordinary element ID and the supported protocol without other state, hit-test or dialog fields.")
            { ControlStateProtocol = TestingProtocol.ControlStateProtocolName };
        if (request.SliderActionTarget is { } requestedSliderAction &&
            (request.ControlStateProtocol != TestingProtocol.ControlStateProtocolName || request.Id is null ||
             requestedSliderAction.Identity <= 0 || requestedSliderAction.Attachment <= 0 ||
             requestedSliderAction.LowerThumb && requestedSliderAction.OtherValue is null ||
             requestedSliderAction.ExpectedStartX.HasValue != requestedSliderAction.ExpectedStartY.HasValue ||
             requestedSliderAction.ExpectedEndX.HasValue != requestedSliderAction.ExpectedEndY.HasValue ||
             requestedSliderAction.ExpectedCaptureX.HasValue != requestedSliderAction.ExpectedCaptureY.HasValue ||
             requestedSliderAction.PreviousCaptureX.HasValue != requestedSliderAction.PreviousCaptureY.HasValue ||
             requestedSliderAction.ExpectedCaptureGeneration is <= 0 ||
             requestedSliderAction.ContinueCapture && (requestedSliderAction.ExpectedCaptureX is null ||
                 requestedSliderAction.ExpectedEndX is null || requestedSliderAction.ExpectedStartX is not null ||
                 requestedSliderAction.ExpectedGrabOffset is null) ||
             !requestedSliderAction.ContinueCapture && requestedSliderAction.ExpectedGrabOffset is not null ||
             !requestedSliderAction.ContinueCapture && (requestedSliderAction.ExpectedCaptureGeneration is not null ||
                 requestedSliderAction.PreviousCaptureX is not null) ||
             requestedSliderAction.ExpectedCaptureGeneration is null && requestedSliderAction.PreviousCaptureX is not null ||
             requestedSliderAction.ExpectedCaptureGeneration is not null && requestedSliderAction.PreviousCaptureX is null ||
             new[] { requestedSliderAction.ExpectedStartX, requestedSliderAction.ExpectedStartY,
                 requestedSliderAction.ExpectedEndX, requestedSliderAction.ExpectedEndY,
                 requestedSliderAction.ExpectedCaptureX, requestedSliderAction.ExpectedCaptureY,
                 requestedSliderAction.PreviousCaptureX, requestedSliderAction.PreviousCaptureY,
                 requestedSliderAction.ExpectedGrabOffset }
                 .Any(value => value.HasValue && !double.IsFinite(value.Value))))
            return new TestingObservation("invalid", Detail: "Slider input requires one ordinary ID, exact value-state protocol and positive control identity.")
            { ControlStateProtocol = TestingProtocol.ControlStateProtocolName };
        if (request.ListViewResizeTarget is { } requestedListViewResize &&
            (request.ControlStateProtocol != TestingProtocol.ControlStateProtocolName || request.Id is null ||
             request.SliderActionTarget is not null ||
             requestedListViewResize.Identity <= 0 || requestedListViewResize.Attachment <= 0 ||
             requestedListViewResize.ColumnIndex != 0 || string.IsNullOrEmpty(requestedListViewResize.ColumnCaption) ||
             requestedListViewResize.ColumnCaption.Length > 128 || requestedListViewResize.ColumnCaption.IndexOf('\0') >= 0 ||
             !double.IsFinite(requestedListViewResize.StartWidth) || requestedListViewResize.StartWidth <= 0 ||
             !double.IsFinite(requestedListViewResize.NeighbourWidth) || requestedListViewResize.NeighbourWidth <= 0 ||
             !double.IsFinite(requestedListViewResize.TargetWidth) || requestedListViewResize.TargetWidth <= 0 ||
             requestedListViewResize.TargetWidth == requestedListViewResize.StartWidth ||
             requestedListViewResize.ExpectedStartX.HasValue != requestedListViewResize.ExpectedStartY.HasValue ||
             requestedListViewResize.ExpectedEndX.HasValue != requestedListViewResize.ExpectedEndY.HasValue ||
             new[] { requestedListViewResize.ExpectedStartX, requestedListViewResize.ExpectedStartY,
                 requestedListViewResize.ExpectedEndX, requestedListViewResize.ExpectedEndY }
                 .Any(value => value.HasValue && !double.IsFinite(value.Value)) ||
             requestedListViewResize.ContinueCapture && requestedListViewResize.ExpectedStartX is null ||
             requestedListViewResize.ExpectRelease &&
                 (requestedListViewResize.ContinueCapture || requestedListViewResize.ExpectedOperationIdentity is null) ||
             requestedListViewResize.ExpectedOperationIdentity is <= 0))
            return new TestingObservation("invalid", Detail: "ListView divider input requires one ordinary ListView ID and a bounded exact resize target.")
            { ControlStateProtocol = TestingProtocol.ControlStateProtocolName };
        if (request.SplitDividerTarget is { } requestedSplitDivider &&
            (request.ControlStateProtocol != TestingProtocol.ControlStateProtocolName || request.Id is null ||
             request.SliderActionTarget is not null || request.ListViewResizeTarget is not null ||
             requestedSplitDivider.Identity <= 0 || requestedSplitDivider.Attachment <= 0 ||
             requestedSplitDivider.DividerIdentity <= 0 || requestedSplitDivider.DividerAttachment <= 0 ||
             requestedSplitDivider.FirstPaneIdentity <= 0 || requestedSplitDivider.FirstPaneAttachment <= 0 ||
             requestedSplitDivider.SecondPaneIdentity <= 0 || requestedSplitDivider.SecondPaneAttachment <= 0 ||
             requestedSplitDivider.Orientation is not ("left-right" or "top-bottom") ||
             !double.IsFinite(requestedSplitDivider.CurrentFirstSize) || requestedSplitDivider.CurrentFirstSize < 0 ||
             !double.IsFinite(requestedSplitDivider.TargetFirstSize) || requestedSplitDivider.TargetFirstSize < 0 ||
             requestedSplitDivider.ExpectedStartX.HasValue != requestedSplitDivider.ExpectedStartY.HasValue ||
             requestedSplitDivider.ExpectedEndX.HasValue != requestedSplitDivider.ExpectedEndY.HasValue ||
             new[] { requestedSplitDivider.ExpectedStartX, requestedSplitDivider.ExpectedStartY,
                 requestedSplitDivider.ExpectedEndX, requestedSplitDivider.ExpectedEndY }
                 .Any(value => value.HasValue && !double.IsFinite(value.Value)) ||
             requestedSplitDivider.ContinueCapture && (requestedSplitDivider.ExpectedStartX is null ||
                 requestedSplitDivider.ExpectedEndX is null) ||
             requestedSplitDivider.ExpectRelease && (requestedSplitDivider.ContinueCapture ||
                 requestedSplitDivider.ExpectedOperationIdentity is null) ||
             requestedSplitDivider.ExpectedOperationIdentity is <= 0))
            return new TestingObservation("invalid", Detail: "SplitContainer divider input requires one ordinary SplitContainer ID and a bounded exact target.")
            { ControlStateProtocol = TestingProtocol.ControlStateProtocolName };
        bool dataGridChoicePopup = request.ComboBoxPopupProtocol is not null &&
            request.DataGridProtocol == TestingProtocol.DataGridProtocolName && request.DataGridActionTarget is not null &&
            request.ComboBoxPopupLabel is null && request.ComboBoxPopupActionTarget is null;
        if (request.ComboBoxPopupProtocol is not null &&
            (request.ComboBoxPopupProtocol != TestingProtocol.ComboBoxPopupV1 || request.Id is null || request.MenuProtocol is not null ||
             request.TextStateProtocol is not null || request.TextEditorScrollProtocol is not null || request.TabStateProtocol is not null ||
             request.DataGridProtocol is not null && !dataGridChoicePopup || request.DialogToken is not null || request.X.HasValue != (request.ComboBoxPopupActionTarget is not null) ||
             request.ComboBoxPopupActionTarget is not null && request.ComboBoxPopupKeyTarget is not null ||
             request.ComboBoxPopupActionTarget is not null && request.ComboBoxPopupLabel is not null ||
             request.ComboBoxPopupLabel is null && request.ComboBoxPopupActionTarget is null && request.ComboBoxPopupKeyTarget is null && !dataGridChoicePopup ||
             request.ComboBoxPopupKeyTarget is not null && (request.ComboBoxPopupLabel is not null || request.X.HasValue) ||
             request.ComboBoxPopupLabel is { Length: > 512 } || request.ComboBoxPopupLabel?.IndexOf('\0') >= 0))
            return new TestingObservation("invalid", Detail: "ComboBox popup observation requires one ordinary ComboBox ID, an exact row label, and an optional complete action target.")
            { ComboBoxPopupProtocol = TestingProtocol.ComboBoxPopupV1 };
        if (request.ComboBoxDisclosureProtocol is not null &&
            (request.ComboBoxDisclosureProtocol != TestingProtocol.ComboBoxPopupV1 || request.Id is null || request.ComboBoxPopupProtocol is not null ||
             request.ComboBoxDisclosureTarget is not null && request.X.HasValue != true ||
             request.ComboBoxDisclosureTarget is null && request.X.HasValue || request.X.HasValue != request.Y.HasValue ||
             request.MenuProtocol is not null || request.TextStateProtocol is not null || request.TextEditorScrollProtocol is not null ||
             request.TabStateProtocol is not null || request.DataGridProtocol is not null || request.DialogToken is not null))
            return new TestingObservation("invalid", Detail: "ComboBox disclosure observation requires one ordinary ComboBox ID and an optional complete exact hit.")
            { ComboBoxDisclosureProtocol = TestingProtocol.ComboBoxPopupV1 };
        if (request.ComboBoxPopupActionTarget is { } comboAction &&
            (comboAction.OwnerIdentity <= 0 || comboAction.OwnerAttachment <= 0 || comboAction.PopupGeneration <= 0 || comboAction.Index < 0 ||
             string.IsNullOrEmpty(comboAction.Label) || comboAction.Label.Length > 512 || comboAction.RowAttachment <= 0 ||
             !double.IsFinite(comboAction.Left) || !double.IsFinite(comboAction.Top) || !double.IsFinite(comboAction.Width) || comboAction.Width <= 0 ||
             !double.IsFinite(comboAction.Height) || comboAction.Height <= 0 || !double.IsFinite(comboAction.ClipLeft) ||
             !double.IsFinite(comboAction.ClipTop) || !double.IsFinite(comboAction.ClipWidth) || comboAction.ClipWidth <= 0 ||
             !double.IsFinite(comboAction.ClipHeight) || comboAction.ClipHeight <= 0 ||
             !double.IsFinite(comboAction.AncestorClipLeft) || !double.IsFinite(comboAction.AncestorClipTop) ||
             !double.IsFinite(comboAction.AncestorClipWidth) || comboAction.AncestorClipWidth <= 0 ||
             !double.IsFinite(comboAction.AncestorClipHeight) || comboAction.AncestorClipHeight <= 0 ||
             !double.IsFinite(comboAction.X) || !double.IsFinite(comboAction.Y)))
            return new TestingObservation("invalid", Detail: "The ComboBox popup action identity or hit geometry is malformed.")
            { ComboBoxPopupProtocol = TestingProtocol.ComboBoxPopupV1 };
        if (request.ComboBoxPopupKeyTarget is { } comboKey &&
            (comboKey.OwnerIdentity <= 0 || comboKey.OwnerAttachment <= 0 || comboKey.PopupGeneration <= 0 || comboKey.Key is not ("Down" or "Escape")))
            return new TestingObservation("invalid", Detail: "The ComboBox popup key target is malformed.")
            { ComboBoxPopupProtocol = TestingProtocol.ComboBoxPopupV1 };
        if (request.ComboBoxDisclosureTarget is { } disclosure &&
            (disclosure.OwnerIdentity <= 0 || disclosure.OwnerAttachment <= 0 || disclosure.ArrowAttachment <= 0 ||
             !double.IsFinite(disclosure.Left) || !double.IsFinite(disclosure.Top) ||
             !double.IsFinite(disclosure.Width) || disclosure.Width <= 0 || !double.IsFinite(disclosure.Height) || disclosure.Height <= 0 ||
             !double.IsFinite(disclosure.ClipLeft) || !double.IsFinite(disclosure.ClipTop) ||
             !double.IsFinite(disclosure.ClipWidth) || disclosure.ClipWidth <= 0 ||
             !double.IsFinite(disclosure.ClipHeight) || disclosure.ClipHeight <= 0 ||
             !double.IsFinite(disclosure.AncestorClipLeft) || !double.IsFinite(disclosure.AncestorClipTop) ||
             !double.IsFinite(disclosure.AncestorClipWidth) || disclosure.AncestorClipWidth <= 0 ||
             !double.IsFinite(disclosure.AncestorClipHeight) || disclosure.AncestorClipHeight <= 0 ||
             !double.IsFinite(disclosure.X) || !double.IsFinite(disclosure.Y)))
            return new TestingObservation("invalid", Detail: "The ComboBox disclosure identity or geometry is malformed.")
            { ComboBoxDisclosureProtocol = TestingProtocol.ComboBoxPopupV1 };
        if (request.TextEditorScrollProtocol is not null &&
            (request.Id is null || request.MenuProtocol is not null ||
             request.TextStateProtocol is not null || request.TabStateProtocol is not null || request.DataGridProtocol is not null))
            return new TestingObservation("invalid", Detail: "Text editor scroll observation requires one element ID without another typed state or hit-test.");
        if (request.TextEditorHighlightingProtocol is not null &&
            (request.Id is null || request.DialogToken is not null || request.DialogPart is not null || request.MenuProtocol is not null || request.X.HasValue ||
             request.TextEditorHighlightingPositions is null || request.TextStateProtocol is not null ||
             request.TextEditorScrollProtocol is not null || request.TextEditorSelectionContinuation is not null || request.TabStateProtocol is not null || request.DataGridProtocol is not null ||
             request.ComboBoxPopupProtocol is not null || request.ComboBoxDisclosureProtocol is not null))
            return new TestingObservation("invalid", Detail: "Text editor highlighting observation requires one ordinary element ID, a bounded position list and no other typed state or hit-test.");
        if (request.TextEditorHighlightingProtocol is null && request.TextEditorHighlightingPositions is not null)
            return new TestingObservation("invalid", Detail: "Text editor highlighting positions require the highlighting protocol.");
        if (request.TextEditorHighlightingProtocol is { } highlightingProtocol && highlightingProtocol != TestingProtocol.TextEditorHighlightingProtocolName)
            return new TestingObservation("unsupported", Detail: "The requested text editor highlighting protocol is unsupported.");
        if (request.TextEditorHighlightingPositions is { Count: > TestingProtocol.MaximumTextEditorHighlightingPositions })
            return new TestingObservation("overflow", Detail: $"The requested highlighting position count exceeds the {TestingProtocol.MaximumTextEditorHighlightingPositions}-position limit.");
        if (request.TextEditorScrollProtocol is { } scrollProtocol &&
            scrollProtocol is not (TestingProtocol.TextEditorScrollProtocolName or TestingProtocol.TextEditorScrollDriverProtocolName))
            return new TestingObservation("unsupported", Detail: "The requested text editor scroll protocol is unsupported.");
        if (request.TextEditorScrollContinuation is { } scrollContinuation &&
            (request.TextEditorScrollProtocol != TestingProtocol.TextEditorScrollDriverProtocolName ||
             request.Id is null || !request.X.HasValue || !request.Y.HasValue || request.DialogToken is not null ||
             request.DialogPart is not null || request.MenuProtocol is not null || request.TextStateProtocol is not null ||
             request.TabStateProtocol is not null || request.DataGridProtocol is not null ||
             scrollContinuation.GestureId <= 0 || scrollContinuation.ElementAttachment <= 0 ||
             scrollContinuation.ContentRevision < 0 || scrollContinuation.LayoutRevision < 0 ||
             scrollContinuation.Orientation is not ("Vertical" or "Horizontal")))
            return new TestingObservation("invalid", Detail: "TextEditor scroll continuation requires a complete driver target for one ordinary element hit.");
        if (request.TextEditorSelectionContinuation is { } selectionContinuation &&
            (request.TextEditorScrollProtocol != TestingProtocol.TextEditorScrollDriverProtocolName ||
             request.TextEditorScrollContinuation is not null || request.Id is null || !request.X.HasValue || !request.Y.HasValue ||
             request.DialogToken is not null || request.DialogPart is not null || request.MenuProtocol is not null ||
             request.TextStateProtocol is not null || request.TabStateProtocol is not null || request.DataGridProtocol is not null ||
             selectionContinuation.ElementAttachment <= 0 || selectionContinuation.ContentRevision < 0 ||
             selectionContinuation.LayoutRevision < 0 || selectionContinuation.ElementIdentity <= 0 ||
             selectionContinuation.GestureGeneration <= 0))
            return new TestingObservation("invalid", Detail: "TextEditor selection continuation requires one complete driver target for one ordinary element hit.");
        if (request.TextStateProtocol is { } textStateProtocol && textStateProtocol != TestingProtocol.TextStateProtocolName)
            return new TestingObservation("unsupported", Detail: "The requested text-state protocol is unsupported.");
        if (request.TabStateProtocol is not null &&
            (request.Id is null || request.MenuProtocol is not null || request.X.HasValue))
            return new TestingObservation("invalid", Detail: "Tab-state observation requires one element ID without hit-test or menu fields.");
        if (request.TabStateProtocol is { } tabStateProtocol && tabStateProtocol != TestingProtocol.TabStateProtocolName)
            return new TestingObservation("unsupported", Detail: "The requested tab-state protocol is unsupported.");
        if (request.TabActionProtocol is not null &&
            (request.Id is null || request.MenuProtocol is not null || request.TextStateProtocol is not null ||
             request.TextEditorScrollProtocol is not null || request.TabStateProtocol is not null || request.DataGridProtocol is not null))
            return new TestingObservation("invalid", Detail: "TabView actions require one ordinary element ID and no other typed protocol.");
        if (request.TabActionProtocol is { } tabActionProtocol && tabActionProtocol != TestingProtocol.TabViewActionProtocolName)
            return new TestingObservation("unsupported", Detail: "The requested TabView action protocol is unsupported.");
        if (request.TreeViewActionProtocol is { } treeActionProtocol && treeActionProtocol != TestingProtocol.TreeViewActionProtocolName)
            return new TestingObservation("unsupported", Detail: "The requested TreeView action protocol is unsupported.");
        if (request.ListBoxProtocol is { } listBoxProtocol && listBoxProtocol != TestingProtocol.ListBoxProtocolName)
            return new TestingObservation("unsupported", Detail: "The requested ListBox protocol is unsupported.");
        if ((request.ListBoxProtocol is not null || request.ScopedLabelId is not null || request.ListBoxTarget is not null) &&
            (request.ListBoxProtocol is null || request.Id is null || request.X.HasValue ||
            request.AnchoredPopupRootIdentity is not null ||
            request.MenuProtocol is not null || request.TextStateProtocol is not null ||
            request.ControlStateProtocol is not null || request.TabStateProtocol is not null ||
            request.TreeViewActionProtocol is not null || request.DialogToken is not null || request.DialogPart is not null))
            return new TestingObservation("invalid", Detail: "ListBox row observation requires one ordinary host ID and one exact occurrence target.")
            { ListBoxProtocol = TestingProtocol.ListBoxProtocolName };
        if (request.ScopedLabelId is { Length: > 256 } || request.ScopedLabelId?.IndexOf('\0') >= 0 ||
            request.ScopedLabelId is not null && request.ListBoxTarget is not null)
            return new TestingObservation("invalid", Detail: "The scoped Label request is malformed.")
            { ListBoxProtocol = TestingProtocol.ListBoxProtocolName };
        if (request.ListBoxTarget is { } listTarget && (listTarget.Index < 0 || listTarget.RowIdentity < 0 ||
            listTarget.LabelId is { Length: > 256 } || listTarget.LabelId?.IndexOf('\0') >= 0 ||
            listTarget.X.HasValue != listTarget.Y.HasValue || listTarget.X is double listX &&
                (!double.IsFinite(listX) || !double.IsFinite(listTarget.Y!.Value)) ||
            listTarget.X.HasValue && listTarget.RowIdentity == 0))
            return new TestingObservation("invalid", Detail: "The ListBox occurrence or scoped Label target is malformed.")
            { ListBoxProtocol = TestingProtocol.ListBoxProtocolName };
        if (request.ListBoxTarget is not null && request.ListBoxProtocol is null)
            return new TestingObservation("invalid", Detail: "A ListBox target requires its protocol.");
        if (request.TreeViewActionProtocol is not null && (request.Id is null || request.X.HasValue || request.MenuProtocol is not null ||
            request.TextStateProtocol is not null || request.ControlStateProtocol is not null || request.TabStateProtocol is not null ||
            request.CalendarDateProtocol is not null || request.CalendarDateTarget is not null || request.TextEditorScrollProtocol is not null ||
            request.TextEditorHighlightingProtocol is not null || request.TabActionProtocol is not null || request.TabActionTarget is not null ||
            request.ComboBoxPopupProtocol is not null || request.ComboBoxDisclosureProtocol is not null || request.DataGridProtocol is not null ||
            request.DataGridActionTarget is not null || request.DataGridLookup is not null || request.DataGridCells is not null ||
            request.SliderActionTarget is not null || request.ListViewResizeTarget is not null || request.MenuActionTarget is not null ||
            request.TextEditorHighlightingPositions is not null || request.TextEditorScrollContinuation is not null ||
            request.TextEditorSelectionContinuation is not null || request.ComboBoxPopupActionTarget is not null ||
            request.ComboBoxPopupKeyTarget is not null || request.ComboBoxPopupLabel is not null ||
            request.ComboBoxDisclosureTarget is not null || request.ReadKeyboardFacts || request.AfterInputSequence is not null ||
            request.DialogToken is not null || request.DialogProtocol is not null || request.DialogRole is not null ||
            request.DialogTitle is not null || request.DialogPart is not null || request.DialogLabel is not null ||
            request.DialogPartIdentity is not null || request.TreeViewActionTarget is null))
            return new TestingObservation("invalid", Detail: "A TreeView row action requires one ordinary TreeView ID, exact path and no other observation scope.")
            { TreeViewActionProtocol = TestingProtocol.TreeViewActionProtocolName };
        if (request.TreeViewActionTarget is { } treeTarget &&
            (request.TreeViewActionProtocol != TestingProtocol.TreeViewActionProtocolName || treeTarget.Path is null ||
             treeTarget.Path.Count is < 1 or > 16 || treeTarget.Path.Any(segment => string.IsNullOrEmpty(segment) || segment.Length > 512 || segment.IndexOf('\0') >= 0) ||
             treeTarget.TreeIdentity < 0 || treeTarget.TreeAttachment < 0 || treeTarget.Revision < 0 ||
             treeTarget.CaptionIdentity < 0 || treeTarget.CaptionAttachment < 0 ||
             treeTarget.X.HasValue != treeTarget.Y.HasValue || treeTarget.X is double treeX &&
                (!double.IsFinite(treeX) || !double.IsFinite(treeTarget.Y!.Value)) ||
             treeTarget.ExpectedGeometry is { } treeGeometry &&
                (!double.IsFinite(treeGeometry.Left) || !double.IsFinite(treeGeometry.Top) ||
                 !double.IsFinite(treeGeometry.Width) || !double.IsFinite(treeGeometry.Height) ||
                 !double.IsFinite(treeGeometry.ClipLeft) || !double.IsFinite(treeGeometry.ClipTop) ||
                 !double.IsFinite(treeGeometry.ClipWidth) || !double.IsFinite(treeGeometry.ClipHeight) ||
                 !double.IsFinite(treeGeometry.HitX) || !double.IsFinite(treeGeometry.HitY) ||
                 treeGeometry.LayoutRevision < 0)))
            return new TestingObservation("invalid", Detail: "The TreeView row identity, path or geometry is malformed.")
            { TreeViewActionProtocol = TestingProtocol.TreeViewActionProtocolName };
        if (request.TreeViewActionTarget is not null && request.TreeViewActionProtocol is null)
            return new TestingObservation("invalid", Detail: "A TreeView row target requires its action protocol.");
        if (request.TabActionTarget is not null && request.TabActionProtocol is null)
            return new TestingObservation("invalid", Detail: "A TabView action target requires the TabView action protocol.");
        if (request.TabActionTarget is { } tabAction &&
            (tabAction.OwnerIdentity <= 0 || tabAction.OwnerAttachment <= 0 || tabAction.StructureRevision < 0 ||
             tabAction.Action is not ("select" or "add" or "close") || tabAction.ButtonIdentity <= 0 || tabAction.ButtonAttachment <= 0 ||
             !double.IsFinite(tabAction.X) || !double.IsFinite(tabAction.Y) ||
             !double.IsFinite(tabAction.ExpectedGeometry.Left) || !double.IsFinite(tabAction.ExpectedGeometry.Top) ||
             !double.IsFinite(tabAction.ExpectedGeometry.Width) || tabAction.ExpectedGeometry.Width <= 0 ||
             !double.IsFinite(tabAction.ExpectedGeometry.Height) || tabAction.ExpectedGeometry.Height <= 0 ||
             !double.IsFinite(tabAction.ExpectedGeometry.ClipLeft) || !double.IsFinite(tabAction.ExpectedGeometry.ClipTop) ||
             !double.IsFinite(tabAction.ExpectedGeometry.ClipWidth) || tabAction.ExpectedGeometry.ClipWidth <= 0 ||
             !double.IsFinite(tabAction.ExpectedGeometry.ClipHeight) || tabAction.ExpectedGeometry.ClipHeight <= 0 ||
             !double.IsFinite(tabAction.ExpectedGeometry.HitX) || !double.IsFinite(tabAction.ExpectedGeometry.HitY) ||
             tabAction.ExpectedGeometry.LayoutRevision < 0 ||
             tabAction.Action == "add" && (tabAction.Index != -1 || tabAction.PageIdentity != 0 || tabAction.PageAttachment != 0) ||
             tabAction.Action is "select" or "close" &&
                 (tabAction.Index < 0 || tabAction.PageIdentity <= 0 || tabAction.PageAttachment <= 0)))
            return new TestingObservation("invalid", Detail: "The TabView action identity or geometry is malformed.");
        bool requestingDataGrid = request.DataGridProtocol is not null;
        if (request.DataGridProtocol is { } dataGridProtocol && dataGridProtocol != TestingProtocol.DataGridProtocolName)
            return new TestingObservation("unsupported", Detail: "The requested DataGrid protocol is unsupported.");
        if (requestingDataGrid && (request.Id is null || request.MenuProtocol is not null ||
            request.TextStateProtocol is not null || request.TabStateProtocol is not null || request.DialogPart is not null))
            return new TestingObservation("invalid", Detail: "DataGrid observation requires one ordinary element ID and no other typed state or menu fields.");
        if (request.DataGridActionTarget is not null && !requestingDataGrid)
            return new TestingObservation("invalid", Detail: "A DataGrid cell action requires the DataGrid protocol.");
        if (request.ReadKeyboardFacts && (!requestingDataGrid || request.Id is null ||
            request.DataGridActionTarget is not null || request.DataGridLookup is not null ||
            request.DataGridCells is not { Count: 1 } || request.DialogToken is not null || request.DialogProtocol is not null))
            return new TestingObservation("invalid", Detail: "Keyboard facts require an ordinary single-cell DataGrid state observation.");
        if (!requestingDataGrid && (request.DataGridLookup is not null || request.DataGridCells is not null))
            return new TestingObservation("invalid", Detail: "DataGrid lookup and cell fields require the DataGrid protocol.");
        if (request.DataGridActionTarget is not null && (request.DataGridLookup is not null || request.DataGridCells is { Count: > 0 }))
            return new TestingObservation("invalid", Detail: "A DataGrid action cannot be combined with lookup or requested-cell fields.");
        if (request.DataGridCells is { Count: > TestingProtocol.MaximumDataGridCells })
            return new TestingObservation("overflow", Detail: "The requested DataGrid cell count exceeds its observation limit.");
        if (request.DataGridLookup is { } gridLookup &&
            (gridLookup.KeyHeader is null || gridLookup.DestinationHeader is null || gridLookup.ExactValue is null ||
             gridLookup.KeyHeader.Length > TestingProtocol.MaximumDataGridTextLength ||
             gridLookup.DestinationHeader.Length > TestingProtocol.MaximumDataGridTextLength ||
             gridLookup.ExactValue.Length > TestingProtocol.MaximumDataGridTextLength))
            return new TestingObservation("invalid", Detail: "The DataGrid lookup text exceeds its per-value limit.");
        if (request.DataGridActionTarget is { } gridAction &&
            (gridAction.GridIdentity <= 0 || gridAction.GridAttachment <= 0 || gridAction.RowGeneration < 0 ||
             gridAction.RowIdentity <= 0 || gridAction.Column < 0 || string.IsNullOrEmpty(gridAction.Header) ||
             gridAction.Header.Length > TestingProtocol.MaximumDataGridTextLength))
            return new TestingObservation("invalid", Detail: "The DataGrid action identity is malformed.");
        if (request.AfterInputSequence is < 0)
            return new TestingObservation("invalid", Detail: "The input receipt cursor must be non-negative.");

        return null;
    }

    private static TestingObservation? ValidateControlInspectionRequest(TestingRequest request)
    {
        if (request.ControlInspectionProtocol != TestingProtocol.ControlInspectionProtocolName)
            return ControlInspectionReply(request.ControlInspectionProtocol is null ? "invalid" : "unsupported",
                regionKey: request.ControlInspectionRegionKey,
                detail: request.ControlInspectionProtocol is null
                    ? "A control inspection requires its protocol marker."
                    : "The control inspection protocol is unsupported.");

        bool hasExactTarget = request.ExactTargetProtocol is not null || request.ExactTarget is not null;
        bool requestingRegion = request.ControlInspectionRegionKey is not null;
        if (request.ControlInspectionRegionKey is { } regionKey &&
            (regionKey.Length is 0 or > ControlInspectionLimits.MaximumNameLength || regionKey.IndexOf('\0') >= 0))
            return ControlInspectionReply("invalid", exactTarget: request.ExactTarget,
                regionKey: request.ControlInspectionRegionKey,
                detail: "The inspection region key is invalid.");

        if (hasExactTarget)
        {
            TestingRequest allowedExact = new(request.Id, request.X, request.Y)
            {
                ExactTargetProtocol = TestingProtocol.ExactTargetProtocolName,
                ExactTarget = request.ExactTarget,
                ControlInspectionProtocol = TestingProtocol.ControlInspectionProtocolName,
                ControlInspectionRegionKey = request.ControlInspectionRegionKey,
                AfterInputSequence = requestingRegion ? request.AfterInputSequence : null
            };
            if (request.ExactTargetProtocol != TestingProtocol.ExactTargetProtocolName ||
                request.ExactTarget is null || request != allowedExact ||
                request.X.HasValue != request.Y.HasValue || request.AfterInputSequence is < 0 ||
                !requestingRegion && (request.X.HasValue || request.AfterInputSequence.HasValue))
                return ControlInspectionReply("invalid", exactTarget: request.ExactTarget,
                    regionKey: request.ControlInspectionRegionKey,
                    detail: "A control inspection exact-target request cannot include other observation modes.");

            TestingObservation? exactError = ValidateExactTargetRequest(request);
            return exactError is null ? null : exactError with
            {
                ControlInspectionProtocol = TestingProtocol.ControlInspectionProtocolName,
                ControlInspectionRegionKey = request.ControlInspectionRegionKey
            };
        }

        TestingRequest allowed = new(request.Id)
        {
            ControlInspectionProtocol = TestingProtocol.ControlInspectionProtocolName
        };
        if (request.Id is not { Length: > 0 and <= 256 } id || id.IndexOf('\0') >= 0 || request != allowed)
            return ControlInspectionReply("invalid", regionKey: request.ControlInspectionRegionKey,
                detail: "A control inspection requires one valid element ID or an exact target.");

        return null;
    }

    internal static TestingObservation ControlInspectionReply(string status, TestingWindow? window = null,
        TestingElement? element = null, TestingExactTargetReference? exactTarget = null,
        TestingControlInspection? inspection = null, string? detail = null, string? regionKey = null) =>
        new(status, window, element, detail)
        {
            ExactTargetProtocol = exactTarget is null ? null : TestingProtocol.ExactTargetProtocolName,
            ExactTarget = exactTarget,
            ControlInspectionProtocol = TestingProtocol.ControlInspectionProtocolName,
            ControlInspectionRegionKey = regionKey,
            ControlInspection = inspection
        };

    internal static TestingObservation ObserveControlInspection(TestingWindow window, UiRoot root,
        ControlCoordinator coordinator, LogicalBounds viewport, UiElement target, TestingRequest request,
        int ownerThreadId, CancellationToken token, TestingWaylandObservation? wayland, TestingX11Observation? x11)
    {
        TestingExactTargetReference currentReference = request.ExactTarget ??
            TestingElementReader.CreateExactTargetReference(window.Id, root, target);
        bool enabled = ControlEnabledState.IsEnabled(target);
        bool visible = TestingElementReader.IsStoredVisibleForInspection(target);
        TestingBounds? clippedBounds = null;
        if (TestingElementReader.TryGetObservationPlacement(target, coordinator, viewport,
            out _, out _, out LogicalBounds clipped))
            clippedBounds = TestingElementReader.ToTestingBounds(clipped);

        var element = new TestingElement(request.Id, target.TestingControlKind, TestingElementReader.GetTestingScope(target),
            enabled, visible, TestingElementReader.IsTestingElementFocused(target, coordinator), null, false,
            null, null, clippedBounds?.Left, clippedBounds?.Top, clippedBounds?.Width, clippedBounds?.Height);

        string? requestedRegionKey = request.ControlInspectionRegionKey;
        TestingObservation Reply(string status, TestingControlInspection? inspection = null, string? detail = null) =>
            ControlInspectionReply(status, window, element, currentReference, inspection, detail, requestedRegionKey) with
            { Wayland = wayland, X11 = x11 };

        TestingElementReader.ControlInspectionRead read =
            TestingElementReader.CaptureControlInspection(root, target, currentReference, request.Id,
                ownerThreadId, coordinator, token);
        if (read.IsInsideTextEditor)
        {
            if (requestedRegionKey is not null)
                return Reply("unsupported", detail: "Inspection regions are unavailable inside a text editor.");
            return Reply("ok", new TestingControlInspection("failed", Array.Empty<TestingControlInspectionValue>(),
                "Inspection values are unavailable inside a text editor."));
        }

        if (read.IsStale)
            return Reply("stale", detail: "The selected control changed or detached during its inspection.");

        ControlInspectionSnapshot snapshot = read.Snapshot;
        string? failureDetail = read.FailureDetail;
        bool duplicateRegionName = read.DuplicateRegionName;

        if (requestedRegionKey is not null && duplicateRegionName)
            return Reply("ambiguous", detail: "The selected control declared this inspection region more than once.");

        if (failureDetail is not null && requestedRegionKey is not null)
            return Reply("unavailable", detail: failureDetail);

        if (failureDetail is not null)
            return Reply("ok", new TestingControlInspection("failed", Array.Empty<TestingControlInspectionValue>(), failureDetail));

        if (requestedRegionKey is not null)
            return ObserveControlInspectionRegion(window, root, coordinator, viewport, target, request,
                currentReference, element, snapshot, ownerThreadId, wayland);

        TestingControlInspectionValue[] values = snapshot.Values.Select(value => new TestingControlInspectionValue(
            value.Name, value.Kind, value.Status, value.IntegerValue, value.BooleanValue)).ToArray();
        TestingControlInspectionRegion[] regions = CreateInspectionRegions(snapshot, target, coordinator, viewport);
        TestingControlInspection inspection = new("ok", Array.AsReadOnly(values)) { Regions = Array.AsReadOnly(regions) };
        TestingObservation reply = Reply("ok", inspection);
        if (JsonSerializer.SerializeToUtf8Bytes(reply).Length <= TestingProtocol.MaximumPayload)
            return reply;

        return Reply("ok", new TestingControlInspection("failed", Array.Empty<TestingControlInspectionValue>(),
            "The selected control's inspection values exceed the protocol message limit."));

    }

    private static TestingObservation ObserveControlInspectionRegion(TestingWindow window, UiRoot root,
        ControlCoordinator coordinator, LogicalBounds viewport, UiElement target, TestingRequest request,
        TestingExactTargetReference exact, TestingElement element, ControlInspectionSnapshot snapshot,
        int ownerThreadId, TestingWaylandObservation? wayland)
    {
        string regionKey = request.ControlInspectionRegionKey!;
        TestingObservation Reply(string status, string? detail = null, TestingElement? currentElement = null,
            TestingControlInspection? inspection = null) =>
            ControlInspectionReply(status, window, currentElement ?? element, exact, inspection, detail, regionKey) with
            { Wayland = wayland };

        if (target is not Control control)
            return Reply("unsupported", "The selected element does not own control inspection regions.");
        ControlInspectionRegion? selectedRegion = snapshot.Regions.SingleOrDefault(region => region.Name == regionKey);
        if (selectedRegion is null)
            return Reply("missing", "The selected control did not declare this inspection region.");
        ControlInspectionRegion region = selectedRegion;
        if (!coordinator.HasCompletedObservationLayout)
            return Reply("unavailable", "The selected control has no current committed placement.");

        if (!TestingElementReader.TryGetInspectionRegionGeometry(control, region, coordinator, viewport,
            out LogicalBounds visibleRegion))
            return Reply("unavailable", "The selected control has no current committed region placement.");
        LogicalBounds localRegion = region.Bounds;
        if (!ControlEnabledState.IsEnabled(control) || !TestingElementReader.IsStoredVisibleForInspection(target) ||
            window.InputBlocked || !coordinator.TryGetDisplayPlacement(control, out _, out LogicalBounds hitClip,
                completedLayoutOnly: true))
            return Reply("unavailable", "The selected inspection region is not currently available for input.");

        visibleRegion = visibleRegion.Intersect(hitClip);
        if (visibleRegion.Width <= 0 || visibleRegion.Height <= 0)
            return Reply("unavailable", "The selected inspection region is outside the current visible area.");

        bool IsInsideDeclaredRegion(double x, double y) => IsStrictlyInside(x, y, visibleRegion);
        TestingHit? hit = GubbTestHost.FindTestHitWithRevision(coordinator, control, visibleRegion, request,
            IsInsideDeclaredRegion);
        if (hit is not { } admitted ||
            !coordinator.IsCurrentActualHit(control, admitted.X, admitted.Y, admitted.ContentRevision))
            return Reply("unavailable", "The requested point is not inside the current inspection region hit target.");

        if (control.IsDisposed || control.IsDetaching || control.AttachmentVersion != exact.Attachment ||
            TestingElementReader.TestingIdentity(control) != exact.Identity || control.OwnerThreadId != ownerThreadId ||
            !coordinator.HasCompletedObservationLayout || !IsWithinRoot(control, root) ||
            (control.Parent is { } currentParent ? TestingElementReader.TestingIdentity(currentParent) : null) != exact.ParentIdentity ||
            TestingElementReader.FindNearestInstanceIdentity(control) != exact.NearestInstanceIdentity ||
            !coordinator.TryGetDisplayPlacement(control, out _, out LogicalBounds currentClip, completedLayoutOnly: true) ||
            !currentClip.Contains(admitted.X, admitted.Y) ||
            !coordinator.IsCurrentActualHit(control, admitted.X, admitted.Y, admitted.ContentRevision))
            return Reply("stale", "The selected region changed before its hit point could be admitted.");

        var regionReply = new TestingControlInspection("ok", Array.Empty<TestingControlInspectionValue>())
        {
            Regions =
            [
                new TestingControlInspectionRegion(region.Name, TestingElementReader.ToTestingBounds(localRegion),
                    TestingElementReader.ToTestingBounds(visibleRegion))
            ]
        };
        TestingElement hitElement = element with { HitX = admitted.X, HitY = admitted.Y };
        return Reply("ok", currentElement: hitElement, inspection: regionReply);

        static bool IsStrictlyInside(double x, double y, LogicalBounds bounds) =>
            bounds.Width > 0 && bounds.Height > 0 && x > bounds.X && x < bounds.Right &&
            y > bounds.Y && y < bounds.Bottom;

        static bool IsWithinRoot(UiElement candidate, UiRoot candidateRoot)
        {
            for (UiNode? current = candidate; current is not null; current = current.Parent)
                if (ReferenceEquals(current, candidateRoot)) return true;
            return false;
        }
    }

    private static TestingControlInspectionRegion[] CreateInspectionRegions(ControlInspectionSnapshot snapshot,
        UiElement target, ControlCoordinator coordinator, LogicalBounds viewport)
    {
        if (target is not Control control)
            return snapshot.Regions.Select(region => new TestingControlInspectionRegion(region.Name,
                TestingElementReader.ToTestingBounds(region.Bounds), null)).ToArray();

        return snapshot.Regions.Select(region =>
        {
            bool hasPlacement = TestingElementReader.TryGetInspectionRegionGeometry(control, region, coordinator, viewport,
                out LogicalBounds clipped);
            return new TestingControlInspectionRegion(region.Name, TestingElementReader.ToTestingBounds(region.Bounds),
                hasPlacement ? TestingElementReader.ToTestingBounds(clipped) : null);
        }).ToArray();
    }

    private static TestingObservation? ValidateComboBoxEditorRequest(TestingRequest request)
    {
        if (request.ComboBoxEditorProtocol != TestingProtocol.ComboBoxEditorProtocolName)
            return ComboBoxEditorReply(request.ComboBoxEditorProtocol is null ? "invalid" : "unsupported",
                detail: request.ComboBoxEditorProtocol is null
                    ? "A ComboBox editor request requires its protocol marker."
                    : "The ComboBox editor protocol is unsupported.");

        if (request.ComboBoxEditorOwnerId is { } ownerId)
        {
            if (ownerId.Length is 0 or > 256 || ownerId.IndexOf('\0') >= 0 ||
                request with { ComboBoxEditorProtocol = null, ComboBoxEditorOwnerId = null } != new TestingRequest())
                return ComboBoxEditorReply("invalid", detail: "A ComboBox editor lookup requires one valid owner ID.");
            return null;
        }

        if (request.ExactTarget is not { ComboBoxOwner: { Identity: > 0, Attachment: > 0 } })
            return ComboBoxEditorReply("invalid", detail: "A ComboBox editor request requires an observed owner and editor reference.");

        return ValidateExactTargetRequest(request);
    }

    internal static TestingObservation ComboBoxEditorReply(string status, TestingWindow? window = null,
        string? detail = null, TestingExactTargetReference? exactTarget = null, bool? keyboardAdmitted = null,
        string? ownerId = null, TestingElement? element = null) =>
        new(status, window, element, detail)
        {
            ExactTargetProtocol = TestingProtocol.ExactTargetProtocolName,
            ExactTarget = exactTarget,
            ComboBoxEditorProtocol = TestingProtocol.ComboBoxEditorProtocolName,
            ComboBoxEditorOwnerId = ownerId,
            ComboBoxEditorKeyboardAdmitted = keyboardAdmitted
        };

    private static TestingObservation? ValidateExactTargetRequest(TestingRequest request)
    {
        if (request.ExactTargetProtocol != TestingProtocol.ExactTargetProtocolName)
        {
            return request.ExactTargetProtocol is null
                ? ExactTargetReply("invalid", detail: "An exact target requires its protocol marker.", exactTarget: request.ExactTarget)
                : new TestingObservation("unsupported", Detail: "The exact-target protocol is unsupported.");
        }

        if (request.ExactTarget is not { } exact)
            return ExactTargetReply("invalid", detail: "An exact-target request requires its observed reference.");

        bool validWindowId = exact.WindowId is { Length: > 0 and <= 256 } && exact.WindowId.IndexOf('\0') < 0;
        bool validScope = exact.Scope is TestingProtocol.LiveInspectionWindowScopeName or
            TestingProtocol.LiveInspectionSubtreeScopeName;
        bool validReference = validWindowId && validScope && exact.RootIdentity > 0 && exact.RootAttachment > 0 &&
            exact.Identity > 0 && exact.Attachment > 0 &&
            (exact.ParentIdentity is null or > 0) && (exact.NearestInstanceIdentity is null or > 0) &&
            (exact.ComboBoxOwner is null || exact.ComboBoxOwner.Identity > 0 && exact.ComboBoxOwner.Attachment > 0);
        if (!validReference)
            return ExactTargetReply("invalid", detail: "The exact target has an invalid window, scope or observed identity.", exactTarget: exact);

        if ((request.ComboBoxEditorProtocol == TestingProtocol.ComboBoxEditorProtocolName) !=
            (exact.ComboBoxOwner is not null))
            return ExactTargetReply("invalid", detail: "The ComboBox editor owner pin does not match the request protocol.", exactTarget: exact);

        if (request.Id is { Length: 0 or > 256 } || request.Id?.IndexOf('\0') >= 0 ||
            request.X.HasValue != request.Y.HasValue ||
            request.X is double x && (!double.IsFinite(x) || !double.IsFinite(request.Y!.Value)))
            return ExactTargetReply("invalid", detail: "The exact target request has an invalid ID or coordinate pair.", exactTarget: exact);

        if (request.TextStateProtocol is not null && request.TextStateProtocol != TestingProtocol.TextStateProtocolName ||
            request.ControlStateProtocol is not null && request.ControlStateProtocol != TestingProtocol.ControlStateProtocolName)
            return ExactTargetReply("unsupported", detail: "The exact target request uses an unsupported typed state protocol.", exactTarget: exact);

        if (request.TextEditorScrollProtocol is not null &&
            request.TextEditorScrollProtocol is not (TestingProtocol.TextEditorScrollProtocolName or
                TestingProtocol.TextEditorScrollDriverProtocolName))
            return ExactTargetReply("unsupported", detail: "The exact target request uses an unsupported TextEditor scroll protocol.", exactTarget: exact);
        if (request.WaylandKeyboardProtocol is not null &&
            request.WaylandKeyboardProtocol != TestingProtocol.WaylandKeyboardProtocolName)
            return ExactTargetReply("unsupported", detail: "The exact target request uses an unsupported Wayland keyboard protocol.", exactTarget: exact);
        if (request.X11KeyboardProtocol is not null &&
            request.X11KeyboardProtocol != TestingProtocol.X11KeyboardProtocolName)
            return ExactTargetReply("unsupported", detail: "The exact target request uses an unsupported X11 keyboard protocol.", exactTarget: exact);
        if (request.AfterInputSequence is < 0 || request.TextStateProtocol is not null &&
            (request.X.HasValue || request.TextEditorScrollProtocol is not null) ||
            request.ControlStateProtocol is not null &&
            (request.X.HasValue || request.TextStateProtocol is not null || request.TextEditorScrollProtocol is not null) ||
            request.TextEditorScrollProtocol is not null && (request.X.HasValue || request.TextStateProtocol is not null))
            return ExactTargetReply("invalid", detail: "The exact target combines incompatible typed state and hit-test fields.", exactTarget: exact);

        if (exact.Marker is { } marker)
        {
            if (marker.Identity <= 0 || marker.Attachment <= 0 ||
                marker.Caption is not { Length: > 0 and <= TestingProtocol.MaximumTextStateLength } ||
                marker.Caption.IndexOf('\0') >= 0 || marker.Relation is not (
                    TestingProtocol.ExactTargetSameRowRelation or TestingProtocol.ExactTargetFollowingTextBoxRelation or
                    TestingProtocol.ExactTargetLabelTargetRelation))
                return ExactTargetReply("invalid", detail: "The exact target's identifying label is invalid.", exactTarget: exact);
        }

        TestingRequest withoutExactTarget = request with { ExactTargetProtocol = null, ExactTarget = null };
        TestingRequest permitted = new(request.Id, request.X, request.Y)
        {
            ComboBoxEditorProtocol = request.ComboBoxEditorProtocol,
            ControlInspectionProtocol = request.ControlInspectionProtocol,
            ControlInspectionRegionKey = request.ControlInspectionRegionKey,
            TextStateProtocol = request.TextStateProtocol,
            ControlStateProtocol = request.ControlStateProtocol,
            TextEditorScrollProtocol = request.TextEditorScrollProtocol,
            AfterInputSequence = request.AfterInputSequence,
            WaylandKeyboardProtocol = request.WaylandKeyboardProtocol,
            X11KeyboardProtocol = request.X11KeyboardProtocol
        };
        if (withoutExactTarget != permitted)
            return ExactTargetReply("invalid", detail: "Exact targets support only ordinary element, coordinate, text-state and control-state requests.", exactTarget: exact);

        return null;
    }

    private static TestingObservation? ValidateLiveInspectionRequest(TestingRequest request)
    {
        if (request.LiveInspection is null)
            return new TestingObservation("invalid", Detail: "Live inspection requires its request fields.");
        if (request.LiveInspectionProtocol != TestingProtocol.LiveInspectionProtocolName)
            return new TestingObservation("unsupported", Detail: "The requested live inspection protocol is unsupported.");

        TestingLiveInspectionRequest live = request.LiveInspection;
        if (request with { LiveInspectionProtocol = null, LiveInspection = null } != new TestingRequest())
            return LiveInspectionReply("invalid", detail: "Live inspection cannot be combined with element, input or another observation mode.");

        bool rootIdentityPresent = live.RootIdentity.HasValue;
        bool rootAttachmentPresent = live.RootAttachment.HasValue;
        bool continuationIdentityPresent = live.ContinuationIdentity.HasValue;
        bool continuationAttachmentPresent = live.ContinuationAttachment.HasValue;
        bool hasRootReference = rootIdentityPresent && rootAttachmentPresent && live.RootIdentity > 0 && live.RootAttachment > 0;
        bool hasContinuation = continuationIdentityPresent && continuationAttachmentPresent &&
            live.ContinuationIdentity > 0 && live.ContinuationAttachment > 0;
        if (rootIdentityPresent != rootAttachmentPresent || continuationIdentityPresent != continuationAttachmentPresent ||
            rootIdentityPresent && !hasRootReference || continuationIdentityPresent && !hasContinuation)
            return LiveInspectionReply("invalid", detail: "Live inspection identities and attachment versions must be positive pairs.");

        bool validWindowScope = live.Scope == TestingProtocol.LiveInspectionWindowScopeName &&
            live.TargetId is null && (!hasContinuation || hasRootReference);
        bool validSubtreeById = live.Scope == TestingProtocol.LiveInspectionSubtreeScopeName &&
            live.TargetId is { Length: > 0 and <= 256 } targetId && targetId.IndexOf('\0') < 0 &&
            !hasRootReference && !hasContinuation;
        bool validSubtreeByReference = live.Scope == TestingProtocol.LiveInspectionSubtreeScopeName &&
            live.TargetId is null && hasRootReference;
        if (!validWindowScope && !validSubtreeById && !validSubtreeByReference)
            return LiveInspectionReply("invalid", detail: "Live inspection scope, root and continuation fields do not describe one current query.");

        return null;
    }

    internal static TestingObservation LiveInspectionReply(string status, TestingWindow? window = null,
        string? detail = null, TestingLiveInspectionPage? page = null) =>
        new(status, window, Detail: detail)
        {
            LiveInspectionProtocol = TestingProtocol.LiveInspectionProtocolName,
            LiveInspection = page
        };

    internal static TestingObservation ExactTargetReply(string status, TestingWindow? window = null,
        string? detail = null, TestingExactTargetReference? exactTarget = null) =>
        new(status, window, Detail: detail)
        {
            ExactTargetProtocol = TestingProtocol.ExactTargetProtocolName,
            ExactTarget = exactTarget
        };

    internal static TestingObservation? ValidateCalendarRequest(TestingRequest request)
    {
        if (request.CalendarDateKeyTarget is { } calendarKey &&
            (request.CalendarDateProtocol != TestingProtocol.CalendarDateProtocolName || request.Id is null ||
             request.X.HasValue || request.Y.HasValue || request.CalendarDateTarget is null ||
             calendarKey.Locator != request.CalendarDateTarget || calendarKey.Key is not ("Down" or "Escape")))
            return new TestingObservation("invalid", Detail: "Calendar and DatePicker state requires one ordinary runtime ID and no other typed protocol or dialog scope.")
            { CalendarDateProtocol = TestingProtocol.CalendarDateProtocolName };

        if (request.CalendarDateProtocol is not null &&
            (request.CalendarDateProtocol != TestingProtocol.CalendarDateProtocolName || request.Id is null ||
             request.X.HasValue && request.CalendarDateTarget is null ||
             request.MenuProtocol is not null || request.TextStateProtocol is not null || request.ControlStateProtocol is not null ||
             request.TextEditorScrollProtocol is not null || request.TextEditorHighlightingProtocol is not null ||
             request.TabStateProtocol is not null || request.DataGridProtocol is not null || request.ComboBoxPopupProtocol is not null ||
             request.ComboBoxDisclosureProtocol is not null || request.TabActionProtocol is not null || request.TabActionTarget is not null ||
             request.DataGridActionTarget is not null || request.DataGridLookup is not null || request.DataGridCells is not null ||
             request.SliderActionTarget is not null || request.ComboBoxPopupActionTarget is not null ||
             request.ComboBoxPopupKeyTarget is not null || request.ComboBoxPopupLabel is not null ||
             request.ComboBoxDisclosureTarget is not null || request.TextEditorHighlightingPositions is not null ||
             request.TextEditorScrollContinuation is not null || request.TextEditorSelectionContinuation is not null ||
             request.ReadKeyboardFacts || request.MenuActionTarget is not null || request.AfterInputSequence is not null ||
             request.DialogToken is not null || request.DialogProtocol is not null || request.DialogRole is not null ||
             request.DialogTitle is not null || request.DialogPart is not null || request.DialogLabel is not null ||
             request.DialogPartIdentity is not null))
            return new TestingObservation("invalid", Detail: "Calendar and DatePicker state requires one ordinary runtime ID and no other typed protocol or dialog scope.")
            { CalendarDateProtocol = TestingProtocol.CalendarDateProtocolName };

        if (request.CalendarDateTarget is { } date &&
            (request.CalendarDateProtocol != TestingProtocol.CalendarDateProtocolName || request.Id is null ||
             date.OwnerIdentity <= 0 || date.OwnerAttachment <= 0 || date.PopupGeneration is <= 0 || date.MappingRevision < 0 ||
             string.IsNullOrEmpty(date.WindowId) || date.WindowId.Length > 512 ||
             !IsCanonicalDate(date.DisplayMonth) || !IsCanonicalDate(date.Date) ||
             DateOnly.ParseExact(date.DisplayMonth, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture).Day != 1))
            return new TestingObservation("invalid", Detail: "Calendar date locator requires a complete exact owner, popup and current month mapping.")
            { CalendarDateProtocol = TestingProtocol.CalendarDateProtocolName };

        return null;
    }

    private static bool IsCanonicalDate(string value) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out DateOnly parsed) &&
        parsed.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) == value;
    internal sealed class Connection(UiWindow window, UiPostHandle posts) : IDisposable
    {
        private const int MaximumRetiredDialogBindings = 16;
        internal sealed record DialogBinding(string Token, string WindowId, string Role, string Title,
            long OwnerRevision, long Handle, uint? SurfaceId = null, TestingObservation? LastObservation = null,
            TestingWaylandInputReceipt[]? InputReceipts = null);

        private sealed class CompanionRegistration(UiWindow companion, string windowId, string title,
            bool testCreated)
        {
            internal UiWindow Window { get; } = companion;
            internal UiPostHandle Posts { get; } = companion.Posts;
            internal string WindowId { get; } = windowId;
            internal string Title { get; } = title;
            internal bool TestCreated { get; } = testCreated;
            internal TaskCompletionSource Closed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        private readonly string _windowId = Guid.NewGuid().ToString("N");
        private readonly object _gate = new();
        private readonly CancellationTokenSource _lifetime = new();
        private Task? _cancellation;
        private DialogBinding? _dialogBinding;
        private readonly Dictionary<string, DialogBinding> _retiredDialogBindings = new(StringComparer.Ordinal);
        private readonly Queue<string> _retiredDialogOrder = new();
        private Control? _toolTipTarget;
        private TestingToolTipAppearance? _toolTipAppearance;
        private string? _toolTipDiagnostic;
        private string? _linuxSurfaceMarker;
        private UiNativeTargetKind? _companionHostKind;
        private CompanionRegistration? _companion;
        private TestingCompanionRequest? _retiredCompanion;
        private UiFrameCapture? _performanceCapture;
        private volatile PerformanceCaptureOwner _performanceCaptureOwner;

        private enum PerformanceCaptureOwner
        {
            None,
            UiPilotRunner,
            Application
        }

        internal void Start(string pipeName, TestingHello hello, IUiTestingWaylandWindow? wayland,
            IUiTestingX11Window? x11, string? marker)
        {
            CancellationToken token = _lifetime.Token;
            try
            {
                _linuxSurfaceMarker = wayland is not null || x11 is not null ? marker : null;
                UiNativeTargetKind? hostKind = window.TestingNativeTarget?.Kind;
                _companionHostKind = hostKind is UiNativeTargetKind.Win32 or UiNativeTargetKind.Wayland
                    ? hostKind
                    : null;
                if (marker is not null)
                {
                    if (wayland is not null) wayland.StartTestingObservation(marker, token);
                    else x11!.StartTestingObservation(marker, token);
                }
                _ = Task.Run(() => RunAsync(pipeName, hello, token));
            }
            catch
            {
                _lifetime.Cancel();
                _lifetime.Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            _ = StopAsync();
        }

        internal void RegisterCompanion(UiWindow companion)
            => RegisterCompanion(companion, testCreated: false);

        private void RegisterCompanion(UiWindow companion, bool testCreated)
        {
            ArgumentNullException.ThrowIfNull(companion);
            if (_companionHostKind is not { } hostKind)
            {
                if (testCreated) throw new InvalidOperationException("A test-created companion requires an authenticated host.");
                return;
            }

            lock (_gate)
            {
                if (_lifetime.IsCancellationRequested)
                {
                    if (testCreated) throw new InvalidOperationException("The testing connection is closing.");
                    return;
                }
                if (_companion is not null)
                    throw new InvalidOperationException("A companion window is already registered.");
                if (ReferenceEquals(companion, window) || companion.Owner is not null)
                    throw new InvalidOperationException("A companion must be an independently opened top-level window.");
                string windowId = Guid.NewGuid().ToString("N");
                if (!companion.StartTestingCompanionObservation(windowId, _lifetime.Token, hostKind))
                    throw new InvalidOperationException("The companion must be open on its owner thread and not already observed.");

                var registration = new CompanionRegistration(companion, windowId, companion.TestingWindowTitle,
                    testCreated);
                void ClosedHandler(object? sender, EventArgs args)
                {
                    companion.Closed -= ClosedHandler;
                    RetireCompanion(registration);
                }
                _companion = registration;
                companion.Closed += ClosedHandler;
            }
        }

        private void RetireCompanion(CompanionRegistration registration)
        {
            lock (_gate)
            {
                if (ReferenceEquals(_companion, registration))
                {
                    _companion = null;
                    _retiredCompanion = new TestingCompanionRequest(registration.Title,
                        registration.WindowId);
                }
            }
            registration.Closed.TrySetResult();
        }

        internal void EnableToolTipTesting(Control target)
        {
            ArgumentNullException.ThrowIfNull(target);
            if (_lifetime.IsCancellationRequested || !window.IsTestingToolTipTargetRegistered(this, target))
                throw new InvalidOperationException("Tool-tip testing requires one registered target in an open, testing-connected window.");
            lock (_gate)
            {
                if (_toolTipTarget is not null && !ReferenceEquals(_toolTipTarget, target))
                    throw new InvalidOperationException("Only one tool-tip target can be enabled for testing in a connection.");
                _toolTipTarget = target;
                _toolTipAppearance = null;
                _toolTipDiagnostic = null;
            }
        }

        internal (long Generation, string Foreground, string Background)? ReadVisibleToolTipForTesting(Control target)
        {
            if (!ReferenceEquals(ReadToolTipTarget(), target) || string.IsNullOrEmpty(target.Id)) return null;
            TestingObservation observation = ObserveToolTipForTesting(new TestingRequest(target.Id)
            {
                ToolTipProtocol = TestingProtocol.ToolTipProtocolName
            }, CancellationToken.None);
            return observation.Status == "ok" && observation.ToolTip is { Admitted: true, Appearance: { } appearance }
                ? (appearance.Generation, appearance.Foreground, appearance.Background) : null;
        }

        internal void RecordToolTipDiagnostic(Control target, string stage)
        {
            lock (_gate)
                if (ReferenceEquals(_toolTipTarget, target)) _toolTipDiagnostic = stage;
        }

        internal void RecordToolTipRetired(Control target, long generation)
        {
            lock (_gate)
                if (ReferenceEquals(_toolTipTarget, target) &&
                    (_toolTipAppearance is null || _toolTipAppearance.Generation == generation))
                    _toolTipAppearance = null;
        }

        internal void RecordToolTipAppearance(Control target, long generation, TestingToolTipAppearance? appearance)
        {
            lock (_gate)
                if (ReferenceEquals(_toolTipTarget, target))
                    _toolTipAppearance = appearance is { } value && value.Generation == generation ? value : null;
        }

        private Task StopAsync()
        {
            CompanionRegistration? testCompanion;
            Task cancellation;
            lock (_gate)
            {
                _toolTipTarget = null;
                _toolTipAppearance = null;
                _toolTipDiagnostic = null;
                testCompanion = _companion is { TestCreated: true } registration ? registration : null;
                cancellation = _cancellation ??= _lifetime.CancelAsync();
            }

            if (testCompanion is not null)
                PostCompanionClose(testCompanion);

            return cancellation;
        }

        internal static TestingObservation? RejectControlStateDialogMix(TestingRequest request)
        {
            bool hasDialogMetadata = request.DialogToken is not null || request.DialogProtocol is not null ||
                request.DialogRole is not null || request.DialogTitle is not null || request.DialogPart is not null ||
                request.DialogLabel is not null || request.DialogPartIdentity is not null;
            return (request.ControlStateProtocol is not null || request.SliderActionTarget is not null) && hasDialogMetadata &&
                !IsExactWaylandDialogTextBoxStateRequest(request)
                ? new TestingObservation("invalid",
                    Detail: "Only the exact Wayland UiForm TextBox request may combine control state with scoped dialog metadata.")
                {
                    ControlStateProtocol = request.ControlStateProtocol == TestingProtocol.ControlStateProtocolName ||
                        request.SliderActionTarget is not null
                        ? TestingProtocol.ControlStateProtocolName : null
                }
                : null;
        }

        private static bool IsExactWaylandDialogTextBoxStateRequest(TestingRequest request) =>
            request.Id is { Length: > 0 and <= 256 } id && id.IndexOf('\0') < 0 &&
            request == new TestingRequest(id)
            {
                DialogToken = request.DialogToken,
                ControlStateProtocol = TestingProtocol.ControlStateProtocolName,
                WaylandKeyboardProtocol = TestingProtocol.WaylandKeyboardProtocolName
            };

        internal static bool IsWaylandUiFormTextBoxStateRequest(TestingRequest request, DialogBinding binding) =>
            binding.Role == nameof(OwnerModalTestingRole.UiForm) && binding.SurfaceId is > 0 &&
            string.Equals(request.DialogToken, binding.Token, StringComparison.Ordinal) &&
            IsExactWaylandDialogTextBoxStateRequest(request);

        private async Task RunAsync(string pipeName, TestingHello hello, CancellationToken token)
        {
            try
            {
                using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.ConnectAsync(5000, token).ConfigureAwait(false);
                await TestingProtocol.WriteAsync(pipe, hello, token).ConfigureAwait(false);

                while (!token.IsCancellationRequested)
                {
                    TestingRequest request = await TestingProtocol.ReadAsync<TestingRequest>(pipe, token).ConfigureAwait(false);
                    if (request.Companion is { DragAction: null })
                    {
                        TestingObservation companionObservation = await ObserveCompanionAsync(request, token)
                            .ConfigureAwait(false);
                        await TestingProtocol.WriteAsync(pipe, companionObservation, token).ConfigureAwait(false);
                        continue;
                    }
                    if (request.ComboBoxEditorProtocol is not null || request.ComboBoxEditorOwnerId is not null ||
                        request.ControlInspectionProtocol is not null || request.ControlInspectionRegionKey is not null)
                    {
                        if (ValidateRequestFields(request) is { } comboEditorError)
                        {
                            await TestingProtocol.WriteAsync(pipe, comboEditorError, token).ConfigureAwait(false);
                            continue;
                        }
                    }
                    if (request.SurfaceScreenshotProtocol is not null)
                    {
                        (TestingObservation screenshotObservation, TestingSurfacePixels? pixels) =
                            await CaptureSurfacePixelsAsync(request, token).ConfigureAwait(false);
                        await TestingProtocol.WriteAsync(pipe, screenshotObservation, token).ConfigureAwait(false);
                        if (pixels is not null)
                            await TestingProtocol.WriteSurfacePixelsAsync(pipe, pixels.Bytes, token).ConfigureAwait(false);
                        continue;
                    }

                    TestingObservation observation = await ObserveAsync(request, token).ConfigureAwait(false);
                    if (request.ComboBoxEditorProtocol == TestingProtocol.ComboBoxEditorProtocolName &&
                        observation.ComboBoxEditorProtocol is null)
                        observation = observation with { ComboBoxEditorProtocol = TestingProtocol.ComboBoxEditorProtocolName };
                    if (request.ControlInspectionProtocol == TestingProtocol.ControlInspectionProtocolName &&
                        (observation.ControlInspectionProtocol is null ||
                         observation.ControlInspectionRegionKey != request.ControlInspectionRegionKey))
                        observation = observation with
                        {
                            ControlInspectionProtocol = TestingProtocol.ControlInspectionProtocolName,
                            ControlInspectionRegionKey = request.ControlInspectionRegionKey
                        };
                    if (request.ControlStateProtocol == TestingProtocol.ControlStateProtocolName)
                        observation = observation with { ControlStateProtocol = TestingProtocol.ControlStateProtocolName };
                    if (request.TextStateProtocol == TestingProtocol.TextStateProtocolName)
                        observation = observation with { TextStateProtocol = TestingProtocol.TextStateProtocolName };
                    if (request.TextEditorScrollProtocol is TestingProtocol.TextEditorScrollProtocolName or TestingProtocol.TextEditorScrollDriverProtocolName)
                        observation = observation with { TextEditorScrollProtocol = request.TextEditorScrollProtocol };
                    if (request.TabStateProtocol == TestingProtocol.TabStateProtocolName)
                        observation = observation with { TabStateProtocol = TestingProtocol.TabStateProtocolName };
                    if (request.TabActionProtocol == TestingProtocol.TabViewActionProtocolName)
                        observation = observation with { TabActionProtocol = TestingProtocol.TabViewActionProtocolName };
                    if (request.DataGridProtocol == TestingProtocol.DataGridProtocolName)
                        observation = observation with { DataGridProtocol = TestingProtocol.DataGridProtocolName };
                    if (request.Win32HeaderPointerRouteTraceProtocol == TestingProtocol.Win32HeaderPointerRouteTraceProtocolName)
                        observation = observation with { Win32HeaderPointerRouteTraceProtocol = TestingProtocol.Win32HeaderPointerRouteTraceProtocolName };
                    if (request.ComboBoxPopupProtocol == TestingProtocol.ComboBoxPopupV1)
                        observation = observation with { ComboBoxPopupProtocol = TestingProtocol.ComboBoxPopupV1 };
                    if (request.ComboBoxDisclosureProtocol == TestingProtocol.ComboBoxPopupV1)
                        observation = observation with { ComboBoxDisclosureProtocol = TestingProtocol.ComboBoxPopupV1 };
                    try
                    {
                        await TestingProtocol.WriteAsync(pipe, observation, token).ConfigureAwait(false);
                    }
                    catch (InvalidDataException)
                    {
                        await TestingProtocol.WriteAsync(pipe, new TestingObservation("error",
                            Detail: "The observation exceeds the test protocol limit.")
                        {
                            MenuProtocol = request.MenuProtocol is TestingProtocol.MenuV1 or TestingProtocol.MenuV2
                                    ? request.MenuProtocol : null,
                            TextStateProtocol = request.TextStateProtocol == TestingProtocol.TextStateProtocolName
                                    ? TestingProtocol.TextStateProtocolName : null,
                            TextEditorScrollProtocol = request.TextEditorScrollProtocol is TestingProtocol.TextEditorScrollProtocolName or TestingProtocol.TextEditorScrollDriverProtocolName
                                    ? request.TextEditorScrollProtocol : null,
                            TabStateProtocol = request.TabStateProtocol == TestingProtocol.TabStateProtocolName
                                    ? TestingProtocol.TabStateProtocolName : null,
                            TabActionProtocol = request.TabActionProtocol == TestingProtocol.TabViewActionProtocolName
                                    ? TestingProtocol.TabViewActionProtocolName : null,
                            DataGridProtocol = request.DataGridProtocol == TestingProtocol.DataGridProtocolName
                                    ? TestingProtocol.DataGridProtocolName : null,
                            Win32HeaderPointerRouteTraceProtocol = request.Win32HeaderPointerRouteTraceProtocol == TestingProtocol.Win32HeaderPointerRouteTraceProtocolName
                                    ? TestingProtocol.Win32HeaderPointerRouteTraceProtocolName : null,
                            Win32CaptionButtonProtocol = request.Win32CaptionButtonProtocol == TestingProtocol.Win32CaptionButtonProtocolName
                                    ? TestingProtocol.Win32CaptionButtonProtocolName : null,
                            ControlStateProtocol = request.ControlStateProtocol == TestingProtocol.ControlStateProtocolName
                                    ? TestingProtocol.ControlStateProtocolName : null,
                            ComboBoxPopupProtocol = request.ComboBoxPopupProtocol == TestingProtocol.ComboBoxPopupV1
                                    ? TestingProtocol.ComboBoxPopupV1 : null,
                            ComboBoxDisclosureProtocol = request.ComboBoxDisclosureProtocol == TestingProtocol.ComboBoxPopupV1
                                    ? TestingProtocol.ComboBoxPopupV1 : null,
                            DialogProtocol = request.DialogProtocol == "gubb-dialog-v1" || request.DialogToken is not null
                                    ? "gubb-dialog-v1" : null,
                            DialogToken = observation.DialogToken,
                            DialogRole = observation.DialogRole
                        }, token).ConfigureAwait(false);
                    }
                }
            }
            catch (Exception error) when (error is OperationCanceledException or IOException or TimeoutException or
                UnauthorizedAccessException or ArgumentException or JsonException or NotSupportedException)
            {
                // A test connection failure is isolated from the application.
            }
            finally
            {
                try
                {
                    await StopAsync().ConfigureAwait(false);
                    StopOwnedPerformanceCapture();
                }
                finally { _lifetime.Dispose(); }
            }
        }

        private void StopOwnedPerformanceCapture()
        {
            if (_performanceCaptureOwner != PerformanceCaptureOwner.UiPilotRunner) return;

            posts.TryPost(() =>
            {
                if (_performanceCaptureOwner == PerformanceCaptureOwner.UiPilotRunner &&
                    _performanceCapture is { IsStopped: false } capture)
                    capture.Stop();
            });
        }

        private async Task<(TestingObservation Observation, TestingSurfacePixels? Pixels)> CaptureSurfacePixelsAsync(
            TestingRequest request, CancellationToken token)
        {
            const string protocol = TestingProtocol.SurfaceScreenshotProtocolName;
            if (request.SurfaceScreenshotProtocol != protocol ||
                (request with { SurfaceScreenshotProtocol = null }) != new TestingRequest())
                return (new TestingObservation("invalid", Detail: "Linux surface screenshot requests accept no other fields."), null);
            if (_linuxSurfaceMarker is null)
                return (new TestingObservation("unsupported", Detail: "Surface pixel capture is available only for an authenticated Linux window."), null);

            var reply = new TaskCompletionSource<(TestingObservation, TestingSurfacePixels?)>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            if (!posts.TryPost(() =>
            {
                if (token.IsCancellationRequested) return;
                try
                {
                    TestingObservation before = window.ObserveForTesting(_windowId, new TestingRequest(), token);
                    bool authenticatedWayland = _linuxSurfaceMarker is { } expectedWaylandMarker &&
                        before.Window is { Host: "Wayland", Handle: 0 } &&
                        before.Wayland is { SurfaceId: > 0 } wayland && wayland.Marker == expectedWaylandMarker &&
                        wayland.RequestedTitle == expectedWaylandMarker && wayland.TitleRevision == 0;
                    bool authenticatedX11 = IsAuthenticatedX11Window(before);
                    if (before.Status != "ok" || before.Window is not { } observedWindow ||
                        (!authenticatedWayland && !authenticatedX11))
                    {
                        reply.TrySetResult((before.Status == "ok"
                            ? before with { Status = "stale", Detail = "The authenticated Linux window changed before pixel capture." }
                            : before, null));
                        return;
                    }

                    Task<TestingSurfacePixels> capture = window.CaptureLinuxSurfacePixelsForTestingAsync(token);
                    _ = CompleteCaptureAsync(capture, before with { Window = observedWindow }, reply, token);
                }
                catch (Exception error)
                {
                    reply.TrySetResult((new TestingObservation("error",
                        Detail: $"The Wayland surface screenshot could not start ({error.GetType().Name})."), null));
                }
            }))
                return (new TestingObservation("closed", Detail: "The Wayland owner window has retired."), null);

            return await reply.Task.WaitAsync(token).ConfigureAwait(false);
        }

        private static async Task CompleteCaptureAsync(Task<TestingSurfacePixels> capture,
            TestingObservation observation,
            TaskCompletionSource<(TestingObservation, TestingSurfacePixels?)> reply, CancellationToken token)
        {
            try
            {
                TestingSurfacePixels pixels = await capture.ConfigureAwait(false);
                long expectedLength = (long)pixels.Width * pixels.Height * 4;
                if (pixels.Width <= 0 || pixels.Height <= 0 || expectedLength != pixels.Bytes.Length ||
                    expectedLength > TestingProtocol.MaximumSurfaceScreenshotBytes ||
                    pixels.Format != "bgra8-premultiplied")
                    throw new InvalidDataException("The renderer returned invalid or oversized surface screenshot pixels.");

                var metadata = new TestingSurfaceScreenshot(pixels.Width, pixels.Height, pixels.Format,
                    pixels.Bytes.Length, pixels.RoundedFrameCorners);
                reply.TrySetResult((observation with { SurfaceScreenshot = metadata }, pixels));
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                reply.TrySetCanceled(token);
            }
            catch (NotSupportedException error)
            {
                reply.TrySetResult((new TestingObservation("unsupported",
                    Detail: $"The active renderer does not support surface pixel readback ({error.GetType().Name})."), null));
            }
            catch (Exception error)
            {
                reply.TrySetResult((new TestingObservation("error",
                    Detail: $"The surface screenshot failed ({error.GetType().Name})."), null));
            }
        }

        private async Task<TestingObservation> ObserveCompanionAsync(TestingRequest request,
            CancellationToken token)
        {
            TestingCompanionRequest companionRequest = request.Companion!;
            if ((request with { Companion = null }) != new TestingRequest())
                return new TestingObservation("invalid", Detail: "Companion observation accepts no other request fields.");

            if (_companionHostKind is null)
                return new TestingObservation("unsupported", Detail: "Companion observation requires an authenticated Win32 or Wayland owner.");

            CompanionRegistration? registration;
            TestingCompanionRequest? retiredCompanion;
            lock (_gate)
            {
                registration = _companion;
                retiredCompanion = _retiredCompanion;
            }

            if (registration is null)
            {
                if (retiredCompanion is null)
                    return new TestingObservation("not-ready", Detail: "The companion has not registered yet.");

                return CompanionRetirementReply(retiredCompanion, companionRequest);
            }

            if (!MatchesCompanion(registration, companionRequest))
                return new TestingObservation("stale", Detail: "The requested companion title or window identity changed.");
            if (registration.Closed.Task.IsCompleted)
                return CompanionRetirementReply(new TestingCompanionRequest(registration.Title,
                    registration.WindowId), companionRequest);

            var reply = new TaskCompletionSource<TestingObservation>(TaskCreationOptions.RunContinuationsAsynchronously);
            bool posted = registration.Posts.TryPost(() =>
            {
                if (token.IsCancellationRequested)
                {
                    reply.TrySetCanceled(token);
                    return;
                }

                try
                {
                    TestingRequest observationRequest = _companionHostKind == UiNativeTargetKind.Wayland
                        ? new TestingRequest
                        {
                            WaylandKeyboardProtocol = TestingProtocol.WaylandKeyboardProtocolName,
                            AfterInputSequence = registration.TestCreated ? 0 : null
                        }
                        : new TestingRequest();
                    reply.TrySetResult(registration.Window.ObserveForTesting(registration.WindowId,
                        observationRequest, token));
                }
                catch (Exception error)
                {
                    reply.TrySetResult(new TestingObservation("error",
                        Detail: $"The companion could not be observed ({error.GetType().Name})."));
                }
            });

            if (!posted)
            {
                return registration.Closed.Task.IsCompleted
                    ? CompanionRetirementReply(new TestingCompanionRequest(registration.Title,
                        registration.WindowId), companionRequest)
                    : new TestingObservation("not-ready", Detail: "The companion is not accepting observations.");
            }

            Task completed;
            try
            {
                completed = await Task.WhenAny(reply.Task, registration.Closed.Task)
                    .WaitAsync(TimeSpan.FromSeconds(3), token).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                return new TestingObservation("not-ready", Detail: "The companion observation did not complete.");
            }
            if (completed == registration.Closed.Task)
                return CompanionRetirementReply(new TestingCompanionRequest(registration.Title,
                    registration.WindowId), companionRequest);

            TestingObservation result = await reply.Task.ConfigureAwait(false);
            lock (_gate)
            {
                if (!ReferenceEquals(_companion, registration))
                {
                    TestingCompanionRequest? retired = _retiredCompanion;
                    return retired is null
                        ? new TestingObservation("stale", Detail: "The registered companion changed during observation.")
                        : CompanionRetirementReply(retired, companionRequest);
                }
            }
            return result.Status == "closed"
                ? new TestingObservation("not-ready", Detail: "The companion is closing.")
                : result;
        }

        private TestingObservation HandleDragCompanionAction(TestingRequest request, CancellationToken token)
        {
            TestingCompanionRequest? companionRequest = request.Companion;
            if (companionRequest is null || (request with { Companion = null }) != new TestingRequest())
                return new TestingObservation("invalid", Detail: "A drag companion action accepts no other request fields.");

            string action = companionRequest.DragAction!;
            if (companionRequest.Title != TestingProtocol.DragCompanionTitle)
                return new TestingObservation("invalid", Detail: "The drag companion title does not match.");

            if (_companionHostKind != UiNativeTargetKind.Wayland)
                return new TestingObservation("unsupported", Detail: "Drag interruption requires a connected Wayland testing window.");

            if (action == "open")
            {
                if (companionRequest.WindowId != _windowId)
                    return new TestingObservation("stale", Detail: "Opening a drag companion requires the primary testing window identity.");

                return OpenDragCompanion(token);
            }

            if (action != "close" || companionRequest.WindowId is not { } windowId)
                return new TestingObservation("invalid", Detail: "The drag companion action or window identity is invalid.");

            CompanionRegistration? registration;
            lock (_gate) registration = _companion;
            if (registration is not { TestCreated: true } || registration.WindowId != windowId ||
                registration.Title != TestingProtocol.DragCompanionTitle)
                return new TestingObservation("stale", Detail: "The requested drag companion is not the current test-created window.");

            if (token.IsCancellationRequested)
                return new TestingObservation("not-ready", Detail: "The testing connection is closing.");

            if (registration.Window.State == UiWindowState.Open)
                registration.Window.RequestClose();

            return new TestingObservation("closing");
        }

        private TestingObservation OpenDragCompanion(CancellationToken token)
        {
            if (token.IsCancellationRequested)
                return new TestingObservation("not-ready", Detail: "The testing connection is closing.");

            lock (_gate)
                if (_companion is not null)
                    return new TestingObservation("busy", Detail: "A companion window is already registered.");

            TestingObservation current = window.ObserveForTesting(_windowId,
                new TestingRequest
                {
                    WaylandKeyboardProtocol = TestingProtocol.WaylandKeyboardProtocolName
                }, token);
            if (current.Status != "ok" || current.Window is not { KeyboardFocused: true, InputBlocked: true } ||
                current.Wayland is not { PointerEntered: true, KeyboardEntered: true } ||
                window.TestingNativeTarget?.Kind != UiNativeTargetKind.Wayland)
                return new TestingObservation("not-ready",
                    Detail: "The primary Wayland window must remain keyboard-focused with pointer and keyboard entered during the held drag.");

            var root = new UiRoot();
            UiWindow companion;
            try
            {
                companion = window.Context.OpenWindow(
                    UiContent.Automatic(root),
                    new UiWindowOptions(TestingProtocol.DragCompanionTitle, 160, 100));
            }
            catch (Exception error)
            {
                if (root.OwnerThreadId is null) root.Dispose();
                return new TestingObservation("error",
                    Detail: $"The drag companion could not be opened ({error.GetType().Name}).");
            }

            companion.Closed += DisposeRoot;
            try
            {
                RegisterCompanion(companion, testCreated: true);
            }
            catch (Exception error)
            {
                if (companion.State == UiWindowState.Open)
                    companion.RequestClose();

                return new TestingObservation("error",
                    Detail: $"The drag companion could not be registered ({error.GetType().Name}).");
            }

            return new TestingObservation("opened");

            void DisposeRoot(object? sender, EventArgs args)
            {
                companion.Closed -= DisposeRoot;
                root.Dispose();
            }
        }

        private static void PostCompanionClose(CompanionRegistration registration)
        {
            registration.Posts.TryPost(() =>
            {
                if (registration.Window.State == UiWindowState.Open)
                    registration.Window.RequestClose();
            });
        }

        private static bool MatchesCompanion(CompanionRegistration registration,
            TestingCompanionRequest request) => request.Title == registration.Title &&
            (request.WindowId is null || request.WindowId == registration.WindowId);

        private static TestingObservation CompanionRetirementReply(TestingCompanionRequest retired,
            TestingCompanionRequest request) => request.WindowId == retired.WindowId &&
                request.Title == retired.Title
            ? new TestingObservation("retired")
            : new TestingObservation("stale", Detail: "The requested companion identity does not match the retired window.");

        private async Task<TestingObservation> ObserveAsync(TestingRequest request, CancellationToken token)
        {
            var reply = new TaskCompletionSource<TestingObservation>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!posts.TryPost(() =>
            {
                if (token.IsCancellationRequested) return;
                try
                {
                    if (request.Companion is { DragAction: not null })
                    {
                        reply.SetResult(HandleDragCompanionAction(request, token));
                        return;
                    }

                    if (request.OwnedWindow is { } ownedWindow)
                    {
                        reply.SetResult(ObserveOwnedWindow(ownedWindow, request with { OwnedWindow = null }, token));
                        return;
                    }

                    if (request.PerformanceCaptureOperation is { } captureOperation)
                    {
                        reply.SetResult(ObservePerformanceCapture(captureOperation, request));
                        return;
                    }

                    if (request.LiveInspectionProtocol is not null || request.LiveInspection is not null ||
                        request.ControlInspectionProtocol is not null || request.ControlInspectionRegionKey is not null ||
                        request.ComboBoxEditorProtocol is not null || request.ComboBoxEditorOwnerId is not null ||
                        request.ExactTargetProtocol is not null || request.ExactTarget is not null)
                    {
                        if (GubbTestHost.ValidateRequestFields(request) is { } scopedInspectionError)
                        {
                            reply.SetResult(scopedInspectionError);
                            return;
                        }
                    }

                    if (request.AnchoredPopupRootIdentity is not null)
                    {
                        reply.SetResult(window.ObserveForTesting(_windowId, request, token));
                        return;
                    }

                    if (request.ToolTipProtocol is not null || request.ToolTipTarget is not null)
                    {
                        reply.SetResult(ObserveToolTipForTesting(request, token));
                        return;
                    }
                    bool hasDialogPartFields = request.DialogPart is not null || request.DialogLabel is not null ||
                        request.DialogPartIdentity is not null || request.DialogActionId is not null;
                    bool hasCaptionHitFields = request.Win32CaptionButtonProtocol is not null ||
                        request.Win32CaptionButton.HasValue;
                    bool ownedMessageBoxCaption = request.DialogToken is not null && hasCaptionHitFields;
                    if (hasCaptionHitFields && !ownedMessageBoxCaption && (request.DialogToken is not null || request.DialogProtocol is not null ||
                        request.DialogRole is not null || request.DialogTitle is not null || hasDialogPartFields))
                    {
                        reply.SetResult(new TestingObservation("invalid",
                            Detail: "Win32 caption hit checks are scoped to the ordinary main window, not owned or generated dialog windows.")
                        { Win32CaptionButtonProtocol = TestingProtocol.Win32CaptionButtonProtocolName });
                        return;
                    }
                    if (RejectControlStateDialogMix(request) is { } controlStateError)
                    {
                        reply.SetResult(controlStateError);
                        return;
                    }
                    if ((request.TreeViewActionProtocol is not null || request.TreeViewActionTarget is not null) &&
                        (request.DialogToken is not null || request.DialogProtocol is not null || hasDialogPartFields))
                    {
                        reply.SetResult(new TestingObservation("invalid",
                            Detail: "TreeView row input is available on the ordinary window only.")
                        {
                            TreeViewActionProtocol = request.TreeViewActionProtocol == TestingProtocol.TreeViewActionProtocolName
                                ? TestingProtocol.TreeViewActionProtocolName : null
                        });
                        return;
                    }
                    if (request.TextEditorHighlightingProtocol is not null &&
                        (request.DialogToken is not null || request.DialogProtocol is not null || hasDialogPartFields))
                    {
                        reply.SetResult(new TestingObservation("invalid",
                            Detail: "TextEditor highlighting observation supports ordinary runtime-ID controls, not scoped dialog controls.")
                        { TextEditorHighlightingProtocol = TestingProtocol.TextEditorHighlightingProtocolName });
                        return;
                    }
                    if (request.DialogRetirementProtocol is not null)
                    {
                        reply.SetResult(ObserveDialogRetirement(request));
                        return;
                    }
                    if (request.DialogToken is null && request.DialogPart == "PromptAction")
                    {
                        reply.SetResult(ObserveInClientPromptAction(request, token));
                        return;
                    }
                    if ((request.DialogToken is not null && (request.DialogProtocol is not null ||
                            request.DialogRole is not null || request.DialogTitle is not null)) ||
                        (request.DialogProtocol is null && (request.DialogRole is not null || request.DialogTitle is not null)) ||
                        (request.DialogProtocol is not null && hasDialogPartFields) ||
                        (request.DialogToken is null && hasDialogPartFields))
                    {
                        reply.SetResult(DialogReply("invalid", "Dialog selector and generated-part fields cannot be combined or used outside their scoped protocol."));
                        return;
                    }
                    reply.SetResult(request.DialogProtocol is not null
                        ? ObserveDialog(request, token)
                        : request.DialogToken is not null
                            ? ObserveScopedDialog(request, token)
                            : window.ObserveForTesting(_windowId, request, token));
                }
                catch (Exception error)
                {
                    reply.SetResult(new TestingObservation("error",
                        Detail: $"The window could not be observed ({error.GetType().Name}).")
                    {
                        ToolTipProtocol = request.ToolTipProtocol is not null || request.ToolTipTarget is not null
                            ? TestingProtocol.ToolTipProtocolName : null,
                        ControlStateProtocol = request.ControlStateProtocol == TestingProtocol.ControlStateProtocolName
                            ? TestingProtocol.ControlStateProtocolName : null,
                        DialogProtocol = request.DialogProtocol == "gubb-dialog-v1" || request.DialogToken is not null
                            ? "gubb-dialog-v1" : null
                    });
                }
            }))
                return request.DialogProtocol is not null || request.DialogToken is not null
                    ? DialogReply("stale", "The owner observation route has retired.")
                    : new TestingObservation("closed")
                    {
                        ToolTipProtocol = request.ToolTipProtocol is not null || request.ToolTipTarget is not null
                            ? TestingProtocol.ToolTipProtocolName : null,
                        ControlStateProtocol = request.ControlStateProtocol == TestingProtocol.ControlStateProtocolName
                            ? TestingProtocol.ControlStateProtocolName : null,
                        CalendarDateProtocol = request.CalendarDateProtocol == TestingProtocol.CalendarDateProtocolName
                            ? TestingProtocol.CalendarDateProtocolName : null
                    };

            return await reply.Task.WaitAsync(TimeSpan.FromSeconds(3), token).ConfigureAwait(false);
        }

        private TestingObservation ObserveOwnedWindow(TestingOwnedWindowRequest request,
            TestingRequest childRequest, CancellationToken token)
        {
            if (request.Operation == "select")
            {
                if (request.RootId is not { Length: > 0 } rootId || rootId.Length > 256 || rootId.IndexOf('\0') >= 0 ||
                    request.RootIdentity is not null || request.RootAttachment is not null || request.WindowId is not null ||
                    request.Handle is not null || request.SurfaceId is not null || request.OwnerHandle is not null ||
                    request.OwnerSurfaceId is not null || childRequest != new TestingRequest())
                    return new TestingObservation("invalid", Detail: "Owned-window selection requires one exact root ID.");

                string? selectionStatus = FindUniqueOwnedWindow(rootId, token,
                    out UiWindow? child, out UiElement? selectedRoot, out string? selectionDetail);
                if (selectionStatus == "missing") return new TestingObservation("not-ready");
                if (selectionStatus is not null)
                    return new TestingObservation(selectionStatus, Detail: selectionDetail);
                UiWindow childWindowOwner = child ?? throw new InvalidDataException("Owned-window selection omitted its unique child.");
                UiElement selectedRootElement = selectedRoot ?? throw new InvalidDataException("Owned-window selection omitted its exact root.");

                TestingObservation ownerObservation = window.ObserveForTesting(_windowId, new TestingRequest(), token);
                if (ownerObservation.Status == "not-ready")
                    return ownerObservation with { Detail = "The authenticated owner window is not ready. " + ownerObservation.Detail };
                if (ownerObservation.Status != "ok")
                    return ownerObservation with { Detail = "The authenticated owner observation returned " + ownerObservation.Status + ". " + ownerObservation.Detail };
                if (ownerObservation.Window is not { } owner)
                    return new TestingObservation("not-ready", Detail: "The authenticated owner observation has no window facts yet.");
                if (owner.InputBlocked)
                    return new TestingObservation("blocked", Detail: "The authenticated owner window is input-blocked.");
                if (!IsAuthenticatedOwnedNativeWindow(owner, ownerObservation.Wayland))
                    return new TestingObservation("unsupported", Detail: $"The authenticated owner did not expose a supported native target (host '{owner.Host}', handle {owner.Handle}, Wayland surface {ownerObservation.Wayland?.SurfaceId}).");

                string childWindowId = Guid.NewGuid().ToString("N");
                TestingObservation childObservation = childWindowOwner.ObserveForTesting(childWindowId, new TestingRequest(), token);
                if (childObservation.Status == "not-ready" || childObservation.Status == "closed")
                    return new TestingObservation("not-ready", Detail: "The owned window's native target is not ready yet. " + childObservation.Detail);
                if (childObservation.Status != "ok")
                    return childObservation with { Detail = "The owned-window observation returned " + childObservation.Status + ". " + childObservation.Detail };
                if (childObservation.Window is not { } childWindow)
                    return new TestingObservation("not-ready", Detail: "The owned-window observation has no window facts yet.");
                if (childWindow.InputBlocked)
                    return new TestingObservation("blocked", Detail: "The selected owned window is input-blocked.");
                if (!IsAuthenticatedOwnedNativeWindow(childWindow, childObservation.Wayland))
                    return new TestingObservation("unsupported", Detail: $"The owned window did not expose a supported native target (host '{childWindow.Host}', handle {childWindow.Handle}, Wayland surface {childObservation.Wayland?.SurfaceId}).");

                uint? ownerSurfaceId = owner.Host == "Wayland" ? ownerObservation.Wayland?.SurfaceId : null;
                uint? childSurfaceId = childWindow.Host == "Wayland" ? childObservation.Wayland?.SurfaceId : null;
                if (ownerSurfaceId is not null && childSurfaceId is not null && ownerSurfaceId == childSurfaceId)
                    return new TestingObservation("unsupported", Detail: "The owned Wayland window did not expose a distinct authenticated surface.");

                var scope = new TestingOwnedWindowScope(rootId, TestingElementReader.TestingIdentity(selectedRootElement), selectedRootElement.AttachmentVersion,
                    childWindowId, childWindow.Host == "Win32" ? childWindow.Handle : null, childSurfaceId,
                    owner.Host == "Win32" ? owner.Handle : null, ownerSurfaceId);
                return childObservation with { OwnedWindow = scope };
            }

            bool ownerTarget = request.Operation == "owner";
            if (request.Operation is not ("scope" or "owner") || request.RootId is not { Length: > 0 } selectedRootId ||
                request.RootIdentity is not > 0 || request.RootAttachment is not > 0 ||
                request.WindowId is not { Length: > 0 } childId ||
                (request.Handle is > 0) == (request.SurfaceId is > 0) ||
                (request.OwnerHandle is > 0) == (request.OwnerSurfaceId is > 0))
                return new TestingObservation("invalid", Detail: "The owned-window scope is incomplete.");

            string? currentSelection = FindUniqueOwnedWindow(selectedRootId, token,
                out UiWindow? selectedChild, out UiElement? currentRoot, out string? currentDetail);
            if (currentSelection == "missing")
                return new TestingObservation("stale", Detail: "The selected owned window has closed or its root has detached.");
            if (currentSelection is not null)
                return new TestingObservation(currentSelection, Detail: currentDetail);
            UiWindow selectedChildWindow = selectedChild ?? throw new InvalidDataException("Owned-window scope lookup omitted its unique child.");
            UiElement verifiedRoot = currentRoot ?? throw new InvalidDataException("Owned-window scope lookup omitted its exact root.");
            if (TestingElementReader.TestingIdentity(verifiedRoot) != request.RootIdentity || verifiedRoot.AttachmentVersion != request.RootAttachment)
                return new TestingObservation("stale", Detail: "The selected owned window root has been replaced.");

            TestingObservation ownerNow = window.ObserveForTesting(_windowId, new TestingRequest(), token);
            if (ownerNow.Status == "not-ready")
                return ownerNow with { Detail = "The authenticated owner window is not ready. " + ownerNow.Detail };
            if (ownerNow.Status != "ok")
                return ownerNow with { Detail = "The authenticated owner observation returned " + ownerNow.Status + ". " + ownerNow.Detail };
            if (ownerNow.Window is not { } currentOwner)
                return new TestingObservation("not-ready", Detail: "The authenticated owner observation has no window facts yet.");
            if (currentOwner.InputBlocked)
                return new TestingObservation("blocked", Detail: "The authenticated owner window is input-blocked.");
            if (!IsAuthenticatedOwnedNativeWindow(currentOwner, ownerNow.Wayland))
                return new TestingObservation("unsupported", Detail: $"The authenticated owner did not expose a supported native target (host '{currentOwner.Host}', handle {currentOwner.Handle}, Wayland surface {ownerNow.Wayland?.SurfaceId}).");
            if ((currentOwner.Host == "Win32" ? currentOwner.Handle : null) != request.OwnerHandle ||
                (ownerNow.Wayland?.SurfaceId > 0 ? ownerNow.Wayland.SurfaceId : null) != request.OwnerSurfaceId)
                return new TestingObservation("blocked", Detail: "The selected owned window is no longer attached to the authenticated unblocked owner.");

            if (ownerTarget)
            {
                TestingObservation childNow = selectedChildWindow.ObserveForTesting(childId, new TestingRequest(), token);
                if (childNow.Status == "closed") return new TestingObservation("stale", Detail: "The selected owned window has closed.");
                if (childNow.Status == "not-ready") return childNow;
                if (childNow.Status != "ok") return childNow;
                if (childNow.Window is not { } selectedChildFacts ||
                    !IsAuthenticatedOwnedNativeWindow(selectedChildFacts, childNow.Wayland) ||
                    (selectedChildFacts.Host == "Win32" ? selectedChildFacts.Handle : null) != request.Handle ||
                    (childNow.Wayland?.SurfaceId > 0 ? childNow.Wayland.SurfaceId : null) != request.SurfaceId)
                    return new TestingObservation("stale", Detail: "The selected owned window target changed or became blocked.");
                if (selectedChildFacts.InputBlocked)
                    return new TestingObservation("blocked", Detail: "The selected owned window is currently input-blocked.");
            }

            TestingObservation observed = ownerTarget
                ? window.ObserveForTesting(_windowId, childRequest, token)
                : selectedChildWindow.ObserveForTesting(childId, childRequest, token);
            if (observed.Status == "not-ready") return observed;
            if (observed.Status != "ok") return observed;
            if (!ownerTarget && (observed.Window is not { } currentChild ||
                !IsAuthenticatedOwnedNativeWindow(currentChild, observed.Wayland) ||
                (currentChild.Host == "Win32" ? currentChild.Handle : null) != request.Handle ||
                (observed.Wayland?.SurfaceId > 0 ? observed.Wayland.SurfaceId : null) != request.SurfaceId))
                return new TestingObservation("stale", Detail: "The selected owned window target changed or became blocked.");
            if (!ownerTarget && observed.Window!.InputBlocked)
                return new TestingObservation("blocked", Detail: "The selected owned window is currently input-blocked.");
            if (ownerTarget && (observed.Window is not { } observedOwner || observedOwner.InputBlocked ||
                !IsAuthenticatedOwnedNativeWindow(observedOwner, observed.Wayland) ||
                (observedOwner.Host == "Win32" ? observedOwner.Handle : null) != request.OwnerHandle ||
                (observed.Wayland?.SurfaceId > 0 ? observed.Wayland.SurfaceId : null) != request.OwnerSurfaceId))
                return new TestingObservation("blocked", Detail: "The authenticated owner target changed or is input-blocked.");

            return observed with
            {
                OwnedWindow = new TestingOwnedWindowScope(selectedRootId, request.RootIdentity.Value,
                    request.RootAttachment.Value, childId, request.Handle, request.SurfaceId,
                    request.OwnerHandle, request.OwnerSurfaceId)
            };
        }

        private string? FindUniqueOwnedWindow(string rootId, CancellationToken token,
            out UiWindow? selectedWindow, out UiElement? selectedRoot, out string? detail)
        {
            selectedWindow = null;
            selectedRoot = null;
            detail = null;
            int matches = 0;
            foreach (UiWindow candidate in window.OwnedWindows)
            {
                if (candidate.State != UiWindowState.Open || !ReferenceEquals(candidate.Owner, window) ||
                    candidate.IsOwnerModalChild) continue;
                string? failure = TestingElementReader.FindTestingTarget(candidate.Content.Root, null, rootId, token,
                    out UiElement? root, out string? candidateDetail);
                if (failure == "missing") continue;
                if (failure is not null)
                {
                    detail = candidateDetail;
                    return failure;
                }
                if (root is null) continue;
                selectedWindow = candidate;
                selectedRoot = root;
                matches++;
            }
            if (matches > 1)
            {
                selectedWindow = null;
                selectedRoot = null;
                detail = "More than one live non-modal owned window has that root ID.";
                return "ambiguous";
            }
            return matches == 0 ? "missing" : null;
        }

        private static bool IsAuthenticatedOwnedNativeWindow(TestingWindow candidate,
            TestingWaylandObservation? wayland) => candidate.Host == "Win32" && candidate.Handle != 0 ||
                IsAuthenticatedWaylandWindow(candidate, wayland);

        private TestingObservation ObservePerformanceCapture(string operation, TestingRequest request)
        {
            if (operation is not (TestingProtocol.PerformanceCaptureBeginOperation or TestingProtocol.PerformanceCaptureEndOperation) ||
                (request with { PerformanceCaptureOperation = null }) != new TestingRequest())
                return PerformanceCaptureReply(window.ObserveForTesting(_windowId, new TestingRequest(), CancellationToken.None),
                    "incomplete", "UiPilot.Runner", reason:
                    "The renderer frame capture request was invalid.");

            TestingObservation observed = window.ObserveForTesting(_windowId, new TestingRequest(), CancellationToken.None);

            if (operation == TestingProtocol.PerformanceCaptureBeginOperation)
            {
                if (_performanceCapture is { IsStopped: false })
                    return PerformanceCaptureReply(observed, "incomplete", _performanceCaptureOwner == PerformanceCaptureOwner.UiPilotRunner
                        ? "UiPilot.Runner" : "Application",
                        reason: "A renderer frame capture is already associated with this test session.");

                (UiFrameCapture activeCapture, bool startedByTest) = window.GetOrBeginTestingFrameCapture();
                _performanceCapture = activeCapture;
                _performanceCaptureOwner = startedByTest
                    ? PerformanceCaptureOwner.UiPilotRunner : PerformanceCaptureOwner.Application;
                return PerformanceCaptureReply(observed, startedByTest ? "complete" : "incomplete",
                    startedByTest ? "UiPilot.Runner" : "Application", reason: startedByTest
                        ? null : "An application-owned frame capture was already running.");
            }

            if (_performanceCapture is not { } capture || _performanceCaptureOwner == PerformanceCaptureOwner.None)
                return PerformanceCaptureReply(observed, "incomplete", "UiPilot.Runner",
                    reason: "No renderer frame capture was started for this test session.");

            bool runnerOwned = _performanceCaptureOwner == PerformanceCaptureOwner.UiPilotRunner;
            string owner = runnerOwned ? "UiPilot.Runner" : "Application";
            if (!capture.IsStopped && runnerOwned)
                capture.Stop();

            if (!capture.IsStopped)
            {
                _performanceCapture = null;
                _performanceCaptureOwner = PerformanceCaptureOwner.None;
                return PerformanceCaptureReply(observed, "incomplete", owner,
                    reason: "The application-owned frame capture is still running.");
            }

            bool interrupted = runnerOwned && capture.InterruptedByApplication;
            TestingObservation result = PerformanceCaptureReply(observed, interrupted ? "incomplete" : "complete", owner,
                JsonSerializer.SerializeToElement(capture.Summary), interrupted
                    ? "The application started its own frame capture and stopped the UiPilot capture early."
                    : null, interrupted ? null : capture.ProcessAllocatedBytes);
            _performanceCapture = null;
            _performanceCaptureOwner = PerformanceCaptureOwner.None;
            return result;
        }

        private static TestingObservation PerformanceCaptureReply(TestingObservation observed, string status, string owner,
            JsonElement? summary = null, string? reason = null, long? allocatedBytes = null)
        {
            return observed with
            {
                PerformanceCapture = JsonSerializer.SerializeToElement(
                    new TestingPerformanceCapture(status, owner, summary, reason, allocatedBytes))
            };
        }

        private TestingObservation ObserveToolTipForTesting(TestingRequest request, CancellationToken token)
        {
            const string protocol = TestingProtocol.ToolTipProtocolName;
            TestingRequest ordinary = request with { ToolTipProtocol = null, ToolTipTarget = null };
            if (ordinary != new TestingRequest(request.Id, request.X, request.Y) ||
                request.Id is null or "" || request.X.HasValue != request.Y.HasValue ||
                request.X is double x && (!double.IsFinite(x) || !double.IsFinite(request.Y!.Value)) ||
                request.ToolTipTarget is not null && !request.X.HasValue)
                return new TestingObservation("invalid", Detail: "Tool-tip observation requires one ordinary ID, optional paired hit coordinates for discovery, and no other request fields.")
                { ToolTipProtocol = protocol };
            if (request.ToolTipProtocol != protocol)
                return new TestingObservation("unsupported", Detail: "The requested tool-tip protocol is unsupported.")
                { ToolTipProtocol = protocol };

            TestingToolTipTarget? pin = request.ToolTipTarget;
            if (pin is { } malformed && (malformed.ElementIdentity <= 0 || malformed.Attachment <= 0 || malformed.GeometryRevision <= 0))
                return new TestingObservation("invalid", Detail: "The tool-tip continuation identity is malformed.")
                { ToolTipProtocol = protocol };
            Control? optedTarget = ReadToolTipTarget();
            if (optedTarget is null)
                return pin is null
                    ? new TestingObservation("unsupported", Detail: "This connection has no opted-in tool-tip target.")
                    { ToolTipProtocol = protocol }
                    : new TestingObservation("stale", Detail: "The pinned tool-tip target is no longer attached.")
                    { ToolTipProtocol = protocol };
            if (window.State != UiWindowState.Open)
                return new TestingObservation("closed") { ToolTipProtocol = protocol };

            TestingObservation baseline = window.ObserveForTesting(_windowId, ordinary, token);
            if (baseline.Status != "ok" || baseline.Element is null || baseline.Window is null)
            {
                if (pin is not null && baseline.Status == "missing")
                    return new TestingObservation("stale", Detail: "The pinned tool-tip target is no longer attached.")
                    { ToolTipProtocol = protocol };
                return baseline with { ToolTipProtocol = protocol };
            }
            if (!string.Equals(optedTarget.Id, request.Id, StringComparison.Ordinal) ||
                !string.Equals(baseline.Element.Id, optedTarget.Id, StringComparison.Ordinal) ||
                optedTarget.AttachmentVersion <= 0 || optedTarget.IsDisposed || !optedTarget.IsAttached ||
                !window.IsTestingToolTipTargetRegistered(this, optedTarget))
                return new TestingObservation(pin is null ? "denied" : "stale", baseline.Window, baseline.Element,
                    Detail: "Only the currently attached, explicitly registered tool-tip fixture target can be observed.")
                { ToolTipProtocol = protocol };

            long identity = TestingElementReader.TestingIdentity(optedTarget);
            long attachment = optedTarget.AttachmentVersion;
            long geometryRevision = baseline.Window.Revision;
            if (pin is { } expected && (expected.ElementIdentity != identity || expected.Attachment != attachment ||
                expected.GeometryRevision != geometryRevision))
                return new TestingObservation("stale", Detail: "The tool-tip target attachment or committed geometry changed.")
                { ToolTipProtocol = protocol };

            bool hit = baseline.Element.HitX is double hitX && baseline.Element.HitY is double hitY &&
                (request.X is null || hitX == request.X && hitY == request.Y);
            bool currentDrawable = window.HasCurrentDrawableToolTipForTesting(optedTarget, geometryRevision,
                request.X, request.Y, out long currentGeneration);
            bool eligible = hit && baseline.Element.Enabled && baseline.Element.Visible &&
                baseline.Window.KeyboardFocused && !baseline.Window.InputBlocked &&
                window.CanAdmitTestingToolTipTarget(optedTarget);
            TestingToolTipAppearance? appearance;
            string? diagnostic;
            lock (_gate)
            {
                appearance = eligible && currentDrawable && ReferenceEquals(_toolTipTarget, optedTarget) &&
                    _toolTipAppearance is { } observedAppearance && observedAppearance.Generation == currentGeneration
                    ? observedAppearance : null;
                diagnostic = currentDrawable && ReferenceEquals(_toolTipTarget, optedTarget) ? _toolTipDiagnostic : null;
            }
            var state = new TestingToolTipState(identity, attachment, geometryRevision, eligible, appearance, diagnostic);
            return baseline with
            {
                Status = eligible ? "ok" : "blocked",
                Detail = eligible ? null : "The exact target hit or window input state is not currently admissible.",
                ToolTipProtocol = protocol,
                ToolTip = state
            };
        }

        private Control? ReadToolTipTarget()
        {
            lock (_gate) return _toolTipTarget;
        }

        private bool IsAuthenticatedX11Window(TestingObservation observation) =>
            _linuxSurfaceMarker is { } marker &&
            observation.Window is { Host: "X11", Handle: 0 } &&
            observation.X11 is { WindowId: > 0, TitleRevision: 0 } x11 &&
            x11.Marker == marker && x11.RequestedTitle == marker;

        private TestingObservation ObserveInClientPromptAction(TestingRequest request, CancellationToken token)
        {
            UiNativeTargetKind? targetKind = window.TestingNativeTarget?.Kind;
            bool readX11 = targetKind == UiNativeTargetKind.X11 && _linuxSurfaceMarker is not null &&
                request.X is null && request.Y is null && request.AfterInputSequence is null;
            if (!readX11 && targetKind is not (UiNativeTargetKind.Win32 or UiNativeTargetKind.Wayland))
                return new TestingObservation("unsupported", Detail: "In-client prompt action input requires an authenticated Win32 or Wayland host.");
            bool coordinatesAreValid = request.X.HasValue == request.Y.HasValue &&
                (request.X is not double x || double.IsFinite(x) && double.IsFinite(request.Y!.Value));
            bool inputCursorIsValid = request.AfterInputSequence switch
            {
                null => true,
                >= 0 when targetKind == UiNativeTargetKind.Wayland && request.X.HasValue &&
                    request.DialogPartIdentity is not null => true,
                _ => false
            };
            if (request.Id != "gubb-dialog-prompt-action" || request.DialogLabel is not { Length: > 0 and <= 512 } label ||
                label.IndexOf('\0') >= 0 || request.DialogActionId is not { Length: > 0 and <= 512 } actionId ||
                actionId.IndexOf('\0') >= 0 || request.DialogPartIdentity is { Length: 0 or > 256 } ||
                !coordinatesAreValid || !inputCursorIsValid)
                return new TestingObservation("invalid", Detail: "The in-client prompt action request is invalid.");
            TestingRequest remaining = request with
            {
                X = null,
                Y = null,
                DialogPart = null,
                DialogLabel = null,
                DialogPartIdentity = null,
                DialogActionId = null
            };
            if (targetKind == UiNativeTargetKind.Wayland)
                remaining = remaining with { AfterInputSequence = null };
            if (readX11 && remaining.X11KeyboardProtocol == TestingProtocol.X11KeyboardProtocolName)
                remaining = remaining with { X11KeyboardProtocol = null };
            if (remaining != new TestingRequest("gubb-dialog-prompt-action"))
                return new TestingObservation("invalid", Detail: "The in-client prompt action request includes unsupported fields.");

            bool coordinateFreeLookup = request.X is null && request.Y is null;
            TestingDialogPartLookup lookup = ResolveTestingPromptAction(window, actionId, label,
                request.DialogPartIdentity, coordinateFreeLookup);
            if (lookup.Status != "ok" || lookup.Control is null || lookup.Identity is null || lookup.ActionId is null)
                return new TestingObservation(lookup.Status, Detail: lookup.Detail);
            TestingObservation observation = window.ObserveForTesting(_windowId,
                request with { DialogPart = null, DialogLabel = null, DialogPartIdentity = null, DialogActionId = null }, token,
                lookup.Control, lookup.Identity, resolvedPromptActionId: lookup.ActionId, allowTestingPromptAction: true);
            if (readX11 && observation.Status == "ok" && !IsAuthenticatedX11Window(observation))
                return new TestingObservation("stale", Detail: "The authenticated X11 window changed during prompt lookup.");

            return observation;
        }

        internal static TestingDialogPartLookup ResolveTestingPromptAction(UiWindow owner, string exactActionId,
            string exactLabel, string? expectedIdentity, bool coordinateFreeLookup)
        {
            UiWindow.PromptRequest? prompt = owner.CurrentPromptForTesting;
            if (prompt is null)
            {
                if (coordinateFreeLookup && expectedIdentity is null && owner.CanWaitForTestingPrompt)
                    return new("not-ready");

                return new("stale", Detail: "There is no current blocking in-client prompt.");
            }
            if (prompt.Retiring || prompt.TestingKind is not null || !prompt.Options.BlockOwnerInput ||
                owner.Coordinator is not { } coordinator || !prompt.IsCurrent(coordinator))
                return new("stale", Detail: "There is no current blocking in-client prompt.");

            int actionIndex = -1;
            int matches = 0;
            Button? actionButton = null;
            for (int index = 0; index < prompt.Options.Actions.Count; index++)
            {
                UiPromptAction action = prompt.Options.Actions[index];
                if (action.Id != exactActionId || action.Label != exactLabel ||
                    !prompt.TryGetActionButton(action.Id, out Button? button) || button is null ||
                    !string.Equals(button.Caption, action.Label, StringComparison.Ordinal) ||
                    !owner.IsTestingDialogPartVisible(owner, button, requireFullyVisible: true)) continue;
                actionIndex = index;
                actionButton = button;
                matches++;
            }
            if (matches == 0) return new("missing", Detail: "No visible current prompt action has the exact label.");
            if (matches > 1) return new("ambiguous", Detail: "More than one visible current prompt action has the exact label.");

            TestingDialogPartLookup result = CompleteTestingDialogPart(owner.TestingInteractionGeometryRevision,
                $"prompt:{prompt.Identity:X}:{actionIndex:X}:{actionButton!.AttachmentVersion:X}", actionButton, expectedIdentity);
            return result with { ActionId = exactActionId };
        }

        internal bool IsCurrentPromptAction(UiWindow owner, Control? control, string? expectedIdentity)
        {
            if (control is not Button button || expectedIdentity is null ||
                owner.CurrentPromptForTesting is not { Retiring: false, TestingKind: null, Options.BlockOwnerInput: true } prompt ||
                owner.Coordinator is not { } coordinator || !prompt.IsCurrent(coordinator)) return false;
            for (int index = 0; index < prompt.Options.Actions.Count; index++)
            {
                UiPromptAction action = prompt.Options.Actions[index];
                if (prompt.TryGetActionButton(action.Id, out Button? candidate) && ReferenceEquals(candidate, button))
                    return expectedIdentity == $"{owner.TestingInteractionGeometryRevision:X}:prompt:{prompt.Identity:X}:{index:X}:{button.AttachmentVersion:X}";
            }
            return false;
        }

        private TestingObservation ObserveDialog(TestingRequest request, CancellationToken token)
        {
            if (request.DialogProtocol != "gubb-dialog-v1" || request.DialogRole is null ||
                request.DialogTitle is null || request.DialogTitle.Length is 0 or > 512 ||
                request.DialogTitle.IndexOf('\0') >= 0 || request.DialogToken is not null || request.Id is not null ||
                request.X.HasValue || request.Y.HasValue || request.MenuProtocol is not null ||
                request.MenuActionTarget is not null || request.TextStateProtocol is not null ||
                request.TextEditorScrollProtocol is not null ||
                request.TabStateProtocol is not null || request.AfterInputSequence.HasValue ||
                request.CalendarDateKeyTarget is not null ||
                request.DialogPart is not null || request.DialogLabel is not null || request.DialogPartIdentity is not null)
                return DialogReply("invalid", "A dialog wait requires the supported protocol, role and exact title.");
            if (!Enum.TryParse(request.DialogRole, ignoreCase: false, out OwnerModalTestingRole expectedRole) ||
                !Enum.IsDefined(expectedRole))
                return DialogReply("invalid", "The dialog role is unsupported.");
            if (!window.TryGetOwnerModalTestingChild(out UiWindow child, out OwnerModalTestingRole role, out long revision))
                return DialogReply("not-ready");
            if (!string.Equals(child.TestingWindowTitle, request.DialogTitle, StringComparison.Ordinal))
                return DialogReply("wrong-target", "The active owner-modal child has a different exact title.");
            if (role != expectedRole)
                return DialogReply("wrong-target", "The active owner-modal child has a different dialog role.");
            string childWindowId = _dialogBinding is { } prior && prior.OwnerRevision == revision &&
                prior.Role == role.ToString() && prior.Title == request.DialogTitle ? prior.WindowId : Guid.NewGuid().ToString("N");
            TestingObservation observation = child.ObserveForTesting(childWindowId, new TestingRequest
            {
                WaylandKeyboardProtocol = request.WaylandKeyboardProtocol,
                X11KeyboardProtocol = request.X11KeyboardProtocol
            }, token);
            if (observation.Status == "closed") return DialogReply("not-ready");
            if (observation.Status != "ok")
                return observation with { DialogProtocol = "gubb-dialog-v1" };
            if (observation.Window is not { } childWindow)
                return DialogReply("not-ready");

            uint? childSurfaceId = null;
            if (childWindow.Host == "Wayland" && childWindow.Handle == 0 && observation.Wayland is { SurfaceId: > 0 } childWayland)
            {
                TestingObservation ownerObservation = window.ObserveForTesting(_windowId, new TestingRequest(), token);
                if (!IsAuthenticatedWaylandWindow(childWindow, childWayland) || ownerObservation.Status != "ok" ||
                    ownerObservation.Window is not { } ownerWindow ||
                    ownerObservation.Wayland is not { SurfaceId: > 0 } ownerWayland ||
                    !IsAuthenticatedWaylandWindow(ownerWindow, ownerWayland) ||
                    ownerWayland.SurfaceId == childWayland.SurfaceId)
                    return DialogReply("unsupported", "The owned Wayland child did not expose a distinct authenticated surface.");
                childSurfaceId = childWayland.SurfaceId;
            }
            else if (childWindow.Host != "Win32" || childWindow.Handle == 0)
            {
                return DialogReply("unsupported", "Scoped owned-dialog input requires a supported Win32 or authenticated Wayland child.");
            }

            DialogBinding? existing = _dialogBinding;
            bool sameBinding = existing is not null && existing.OwnerRevision == revision &&
                existing.Role == role.ToString() && existing.Title == request.DialogTitle &&
                existing.Handle == childWindow.Handle && existing.SurfaceId == childSurfaceId && existing.WindowId == childWindowId;
            DialogBinding binding = sameBinding ? existing! : new DialogBinding(Guid.NewGuid().ToString("N"),
                childWindowId, role.ToString(), request.DialogTitle, revision, childWindow.Handle,
                childSurfaceId, observation);
            if (sameBinding) binding = CaptureWaylandObservation(binding, observation);
            _dialogBinding = binding;
            return observation with { DialogToken = binding.Token, DialogRole = role.ToString(), DialogProtocol = "gubb-dialog-v1" };
        }

        internal void RecordDialogRetirement(UiWindow child, OwnerModalTestingRole role, long revision,
            nint handle, uint? surfaceId)
        {
            if (window.State != UiWindowState.Open || !ReferenceEquals(child.Owner, window) || handle == 0 && surfaceId is null ||
                !window.TryGetOwnerModalTestingChild(out UiWindow reservedChild, out OwnerModalTestingRole currentRole,
                    out long currentRevision) || !ReferenceEquals(reservedChild, child) || currentRole != role ||
                currentRevision != revision || _dialogBinding is not { } binding || binding.OwnerRevision != revision ||
                binding.Role != role.ToString() || binding.Title != child.TestingWindowTitle ||
                binding.Handle != handle || binding.SurfaceId != surfaceId)
                return;

            if (!_retiredDialogBindings.ContainsKey(binding.Token))
                _retiredDialogOrder.Enqueue(binding.Token);
            _retiredDialogBindings[binding.Token] = binding;
            while (_retiredDialogOrder.Count > MaximumRetiredDialogBindings)
                _retiredDialogBindings.Remove(_retiredDialogOrder.Dequeue());
        }

        internal void CaptureDialogReceipts(UiWindow child, OwnerModalTestingRole role, long revision,
            uint surfaceId, long inputSequence, TestingWaylandInputBatch receipts)
        {
            if (window.State != UiWindowState.Open || !ReferenceEquals(child.Owner, window) ||
                !window.TryGetOwnerModalTestingChild(out UiWindow reservedChild, out OwnerModalTestingRole currentRole,
                    out long currentRevision) || !ReferenceEquals(reservedChild, child) || currentRole != role ||
                currentRevision != revision || _dialogBinding is not { } binding || binding.OwnerRevision != revision ||
                binding.Role != role.ToString() || binding.Title != child.TestingWindowTitle ||
                binding.SurfaceId != surfaceId || binding.LastObservation is not { Wayland: { } wayland } lastObservation)
                return;

            TestingWaylandInputReceipt[] captured = (binding.InputReceipts ?? []).Concat(receipts.Receipts)
                .DistinctBy(receipt => receipt.Sequence)
                .OrderBy(receipt => receipt.Sequence)
                .TakeLast(64)
                .ToArray();
            TestingWaylandObservation frozen = wayland with { InputSequence = inputSequence };
            _dialogBinding = binding with
            {
                LastObservation = lastObservation with { Wayland = frozen },
                InputReceipts = captured
            };
        }

        private TestingObservation ObserveDialogRetirement(TestingRequest request)
        {
            DialogBinding? current = null;
            if (_dialogBinding is { } binding && window.TryGetOwnerModalTestingChild(out UiWindow child,
                    out OwnerModalTestingRole role, out long revision) && revision == binding.OwnerRevision &&
                role.ToString() == binding.Role && child.TestingWindowTitle == binding.Title &&
                IsCurrentDialogTarget(child, binding))
            {
                current = binding;
            }
            return DialogRetirementReply(request, _retiredDialogBindings, current);
        }

        private static bool IsCurrentDialogTarget(UiWindow child, DialogBinding binding)
        {
            if (binding.SurfaceId is uint surfaceId && child.TestingWaylandSurfaceId == surfaceId &&
                child.TestingNativeTarget is { Kind: UiNativeTargetKind.Wayland, Connection: not 0, Window: not 0 })
                return true;

            return binding.SurfaceId is null && binding.Handle != 0 &&
                child.TestingNativeTarget is { Kind: UiNativeTargetKind.Win32, Window: not 0 } target &&
                target.Window == binding.Handle;
        }

        internal static TestingObservation DialogRetirementReply(TestingRequest request,
            IReadOnlyDictionary<string, DialogBinding> retiredBindings, DialogBinding? currentBinding)
        {
            if (request.DialogRetirementProtocol != TestingProtocol.DialogRetirementProtocolName ||
                request.DialogToken is not { Length: 32 } tokenId || tokenId.Any(character =>
                    character is not (>= '0' and <= '9' or >= 'a' and <= 'f')) ||
                (request with { DialogToken = null, DialogRetirementProtocol = null, AfterInputSequence = null }) != new TestingRequest())
                return DialogReply("invalid", "Dialog retirement requires only the private protocol marker and an exact token.");

            if (retiredBindings.TryGetValue(tokenId, out DialogBinding? retired))
                return ReplyForRetiredDialog(retired, request.AfterInputSequence);
            if (currentBinding is { } current && current.Token == tokenId)
                return ScopedReply(current, "not-ready");

            return DialogReply("stale", "No verified retirement exists for this exact dialog token.");
        }

        internal static bool IsExactOwnedMessageBoxCloseCaptionRequest(TestingRequest request,
            DialogBinding binding) => binding.Role == "MessageBox" && request == new TestingRequest
            {
                DialogToken = binding.Token,
                Win32CaptionButtonProtocol = TestingProtocol.Win32CaptionButtonProtocolName,
                Win32CaptionButton = 3
            };

        internal static bool IsVerifiedWin32Retirement(UiNativeTarget before, UiNativeTarget after,
            bool cleanupSucceeded, bool exactStartedOwnerReservation) => cleanupSucceeded &&
            exactStartedOwnerReservation && before.Kind == UiNativeTargetKind.Win32 &&
            before.Window != 0 && after.Kind == UiNativeTargetKind.Win32 && after.Window == 0;

        internal static bool IsVerifiedWaylandRetirement(UiNativeTarget before, UiNativeTarget after,
            bool cleanupSucceeded) => cleanupSucceeded && before.Kind == UiNativeTargetKind.Wayland &&
            before.Connection != 0 && before.Window != 0 && after.Kind == UiNativeTargetKind.Wayland &&
            after.Connection == before.Connection && after.Window == 0;

        private TestingObservation ObserveScopedDialog(TestingRequest request, CancellationToken token)
        {
            if (request.DialogToken is not { Length: 32 } tokenId || tokenId.Any(character =>
                    character is not (>= '0' and <= '9' or >= 'a' and <= 'f')) ||
                request.DialogProtocol is not null || request.DialogRole is not null || request.DialogTitle is not null ||
                request.MenuProtocol is not null || request.MenuActionTarget is not null)
                return DialogReply("invalid", "A scoped dialog request requires only a valid token.");
            bool hasDialogPartFields = request.DialogPart is not null || request.DialogLabel is not null ||
                request.DialogPartIdentity is not null;
            if (request.DialogPart is null && hasDialogPartFields)
                return DialogReply("invalid", "Generated dialog labels and identities require a dialog part.");
            DialogBinding? binding = _dialogBinding;
            if (binding is null || !string.Equals(tokenId, binding.Token, StringComparison.Ordinal))
                return DialogReply("stale", "The scoped dialog token is stale or belongs to another child.");

            if (!window.TryGetOwnerModalTestingChild(out UiWindow child, out OwnerModalTestingRole role, out long revision))
            {
                if (window.HasOwnerModalTestingReservation) return ScopedReply(binding, "not-ready");
                if (binding.SurfaceId is not null && request.AfterInputSequence.HasValue)
                {
                    if ((request with { DialogToken = null, AfterInputSequence = null }) != new TestingRequest())
                        return DialogReply("invalid", "A retired Wayland dialog accepts only its exact token and input receipt cursor.");
                    if (_retiredDialogBindings.TryGetValue(tokenId, out DialogBinding? retired) &&
                        retired.Token == binding.Token && retired.SurfaceId == binding.SurfaceId)
                        return ReplyForRetiredDialog(retired, request.AfterInputSequence);
                }
                return DialogReply("stale", "The scoped child was replaced or its owner is no longer available.");
            }
            if (revision != binding.OwnerRevision || role.ToString() != binding.Role || child.TestingWindowTitle != binding.Title)
            {
                return DialogReply("stale", "The scoped child was replaced or changed identity.");
            }

            if (request.ControlStateProtocol is not null && !IsWaylandUiFormTextBoxStateRequest(request, binding))
                return ScopedReply(binding, "unsupported", "Control-state observation is available only for a by-ID TextBox in an authenticated Wayland UiForm dialog.")
                    with { ControlStateProtocol = TestingProtocol.ControlStateProtocolName };

            bool hasCaptionFields = request.Win32CaptionButtonProtocol is not null || request.Win32CaptionButton.HasValue;
            if (hasCaptionFields)
            {
                if (!IsExactOwnedMessageBoxCloseCaptionRequest(request, binding))
                    return ScopedCaptionReply(binding, "invalid", "Owned message-box caption observation accepts only its exact Close button request.");
                if (binding.Role != "MessageBox" || child.CreationOptions.CaptionPolicy != UiFrameCaptionPolicy.CloseOnly ||
                    child.CreationOptions.Frame != UiFrameMode.GubbDrawn ||
                    child.TestingNativeTarget is not { Kind: UiNativeTargetKind.Win32 })
                    return ScopedCaptionReply(binding, "unsupported", "Exact caption Close is available only on an owned MessageBox with the effective Win32 Gubb-drawn CloseOnly frame.");

                TestingObservation caption = child.ObserveForTesting(binding.WindowId, request with { DialogToken = null }, token);
                if (caption.Status == "closed") return ScopedCaptionReply(binding, "not-ready");
                if (caption.Status == "ok" && (caption.Window is not { Host: "Win32", Frame: "Gubb-drawn" } observed ||
                    observed.Handle != binding.Handle || caption.Win32CaptionButton is not { Button: 3, ExpectedHitCode: 20 }))
                    return ScopedCaptionReply(binding, "stale", "The owned MessageBox no longer has its bound Gubb-drawn Close caption.");
                return caption with { DialogToken = binding.Token, DialogRole = binding.Role, DialogProtocol = "gubb-dialog-v1" };
            }

            if (ValidateCalendarRequest(request) is { } calendarRequestError)
                return ScopedReply(binding, calendarRequestError.Status, calendarRequestError.Detail);
            TestingDialogPartLookup? partLookup = null;
            if (request.DialogPart is not null)
            {
                string? expectedId = TestingProtocol.GeneratedDialogPartId(request.DialogPart);
                bool labelRequired = request.DialogPart is "FileRow" or "PickerOverwriteAction" or "ButtonLabel";
                if (expectedId is null || request.Id != expectedId ||
                    labelRequired != (request.DialogLabel is not null) ||
                    request.DialogLabel is { Length: 0 or > 512 } || request.DialogLabel?.IndexOf('\0') >= 0 ||
                    request.DialogPartIdentity is { Length: 0 or > 256 } ||
                    request.TextStateProtocol is not null && request.TextStateProtocol != TestingProtocol.TextStateProtocolName ||
                    request.TextEditorScrollProtocol is not null ||
                    request.TabStateProtocol is not null || request.AfterInputSequence.HasValue && binding.SurfaceId is null)
                    return ScopedReply(binding, "invalid", "The generated dialog-part request envelope is invalid.");
                if (request.X.HasValue != request.Y.HasValue ||
                    request.X is double x && (!double.IsFinite(x) || !double.IsFinite(request.Y!.Value)))
                    return ScopedReply(binding, "invalid", "An exact dialog-part hit requires two finite coordinates.");

                partLookup = ResolveTestingDialogPart(window, child, binding.OwnerRevision,
                    request.DialogPart, request.DialogLabel, request.DialogPartIdentity);
                if (partLookup.Status != "ok")
                    return ScopedReply(binding, partLookup.Status, partLookup.Detail);
                if (partLookup.Control is null || partLookup.Identity is not { Length: > 0 and <= 256 })
                    return ScopedReply(binding, "error", "The generated dialog part did not resolve to a complete control identity.");
            }

            TestingObservation observation = child.ObserveForTesting(binding.WindowId, request with
            {
                DialogToken = null,
                DialogProtocol = null,
                DialogRole = null,
                DialogTitle = null,
                DialogPart = null,
                DialogLabel = null,
                DialogPartIdentity = null
            }, token, partLookup?.Control, partLookup?.Identity, partLookup?.Selected,
                allowPickerOverwritePromptAction: request.DialogPart == "PickerOverwriteAction");
            if (request.ControlStateProtocol is not null && observation.Status == "ok" &&
                observation.Element?.Kind != "TextBox")
                return ScopedReply(binding, "unsupported", "Scoped keyboard observation requires a TextBox control.")
                    with { ControlStateProtocol = TestingProtocol.ControlStateProtocolName };
            if (observation.Wayland is not null && binding.SurfaceId is not null)
                _dialogBinding = CaptureWaylandObservation(binding, observation);
            if (observation.Status == "closed") return ScopedReply(binding, "not-ready");
            if (observation.Status == "ok" && observation.Window is { } current &&
                (binding.SurfaceId is uint surfaceId
                    ? current.Handle != 0 || observation.Wayland?.SurfaceId != surfaceId
                    : current.Handle != binding.Handle))
            {
                return DialogReply("stale", "The scoped child native identity changed.");
            }
            return observation with
            {
                DialogToken = binding.Token,
                DialogRole = binding.Role,
                DialogProtocol = "gubb-dialog-v1"
            };
        }

        internal static TestingDialogPartLookup ResolveTestingDialogPart(UiWindow owner, UiWindow child,
            long expectedOwnerModalRevision, string part, string? label, string? expectedIdentity)
        {
            if (string.IsNullOrEmpty(part)) return new("error", Detail: "A generated dialog part is required.");
            if (!ReferenceEquals(child.Owner, owner))
                return new("wrong-owner", Detail: "The requested dialog child does not belong to this owner.");
            if (!owner.TryGetOwnerModalTestingChild(out UiWindow liveChild, out OwnerModalTestingRole role, out long revision) ||
                !ReferenceEquals(liveChild, child) || revision != expectedOwnerModalRevision ||
                child.State != UiWindowState.Open || child.IsRetainedForTesting)
                return new("stale", Detail: "The child or its owner-modal reservation changed after observation.");
            if (child.CachedTestingGeometry is null || child.Coordinator is not { HasCompletedObservationLayout: true })
                return new("not-ready", Detail: "The owned dialog has no committed control layout yet.");

            if (role == OwnerModalTestingRole.FilePicker)
            {
                if (!owner.TryGetCurrentTestingFilePicker(child, out UiFilePickerOptions? options,
                        out UiFilePickerBrowser? browser) || options is null || browser is null)
                    return new("error", Detail: "The file picker is no longer the current owner-modal request.");
                if (part == "FileName")
                {
                    if (label is not null) return new("error", Detail: "FileName does not accept a label.");
                    if (options.Mode == UiFilePickerMode.OpenFolder)
                        return new("unsupported", Detail: "File names are not shown when selecting a folder.");
                    Control control = browser.FileNameControl;
                    if (!owner.IsTestingDialogPartVisible(child, control)) return new("not-ready", Detail: "The file-name field has no visible committed placement.");
                    return CompleteTestingDialogPart(expectedOwnerModalRevision, $"n:{control.AttachmentVersion:X}", control, expectedIdentity);
                }
                if (part == "FilePickerLocation")
                {
                    if (label is not null) return new("error", Detail: "FilePickerLocation does not accept a label.");
                    Control control = browser.LocationControl;
                    if (!owner.IsTestingDialogPartVisible(child, control, requireFullyVisible: true))
                        return new("not-ready", Detail: "The file-picker location field has no fully visible committed placement.");
                    return CompleteTestingDialogPart(expectedOwnerModalRevision, $"l:{control.AttachmentVersion:X}", control, expectedIdentity);
                }
                if (part == "FileRow")
                {
                    if (string.IsNullOrEmpty(label)) return new("error", Detail: "FileRow requires an exact visible label.");
                    TestingFileRowLookup row = browser.ResolveTestingFileRow(label,
                        control => owner.IsTestingDialogPartVisible(child, control, requireFullyVisible: true));
                    if (row.Status != "ok" || row.Control is null)
                        return new(row.Status, Detail: row.Detail ?? (row.Status == "ambiguous"
                            ? "More than one current file row has the exact label." : "No current visible file row matches the exact label."));
                    return CompleteTestingDialogPart(expectedOwnerModalRevision, "r:" + row.Identity, row.Control, expectedIdentity, row.Selected);
                }
                if (part == "ButtonLabel")
                    return ResolveTestingDialogButton(owner, child, expectedOwnerModalRevision, browser.EnumerateTestingActionButtons(),
                        label, expectedIdentity, "picker");
                if (part == "PickerOverwriteAction")
                {
                    if (options.Mode != UiFilePickerMode.SaveAs)
                        return new("unsupported", Detail: "Overwrite actions exist only for a Save As picker.");
                    if (label is not ("Cancel" or "Replace"))
                        return new("missing", Detail: "The overwrite action must be exactly Cancel or Replace.");
                    return ResolveTestingPickerOverwriteAction(owner, child, expectedOwnerModalRevision, label, expectedIdentity);
                }
                return new("unsupported", Detail: $"Generated part '{part}' is not supported for a file picker.");
            }

            if (role is OwnerModalTestingRole.MessageDialog or OwnerModalTestingRole.MessageBox)
            {
                if (part != "ButtonLabel") return new("unsupported", Detail: $"Generated part '{part}' is not supported for a message dialog.");
                if (string.IsNullOrEmpty(label)) return new("error", Detail: "ButtonLabel requires an exact visible label.");
                if (child.Content.MessageDialog is not { } dialog)
                    return new("missing", Detail: "No visible message action has the exact label.");
                var buttons = new List<(int Index, Button Button)>();
                for (int index = 0; index < dialog.Actions.Count; index++)
                {
                    UiPromptAction action = dialog.Actions[index];
                    if (dialog.TryGetActionButton(action.Id, out Button? button) && button is not null &&
                        action.Label == label && button.Caption == action.Label && owner.IsTestingDialogPartVisible(child, button))
                        buttons.Add((index, button));
                }
                if (buttons.Count == 0) return new("missing", Detail: "No visible message action has the exact label.");
                if (buttons.Count > 1) return new("ambiguous", Detail: "More than one visible message action has the exact label.");
                (int actionIndex, Button actionButton) = buttons[0];
                return CompleteTestingDialogPart(expectedOwnerModalRevision,
                    $"m:{actionIndex:X}:{actionButton.AttachmentVersion:X}", actionButton, expectedIdentity);
            }
            return new("unsupported", Detail: "The current owned dialog role does not expose generated controls.");
        }

        private static TestingDialogPartLookup ResolveTestingDialogButton(UiWindow owner, UiWindow child, long revision,
            IEnumerable<Button> buttons, string? label, string? expectedIdentity, string identityPrefix)
        {
            if (string.IsNullOrEmpty(label)) return new("error", Detail: "ButtonLabel requires an exact visible label.");
            Button? match = null;
            int matchIndex = -1;
            int index = 0;
            foreach (Button button in buttons)
            {
                if (string.Equals(button.Caption, label, StringComparison.Ordinal) &&
                    owner.IsTestingDialogPartVisible(child, button))
                {
                    if (match is not null)
                        return new("ambiguous", Detail: "More than one visible generated button has the exact label.");
                    match = button;
                    matchIndex = index;
                }
                index++;
            }
            if (match is null) return new("missing", Detail: "No visible generated button has the exact label.");
            return CompleteTestingDialogPart(revision,
                $"{identityPrefix}:{matchIndex:X}:{match.AttachmentVersion:X}", match, expectedIdentity);
        }

        internal static bool IsCurrentTestingPickerOverwritePromptAction(UiWindow child, Control? control,
            string? expectedIdentity)
        {
            if (control is not Button action || expectedIdentity is null || child.Owner is not { } owner ||
                !owner.TryGetOwnerModalTestingChild(out UiWindow currentChild, out OwnerModalTestingRole role, out long revision) ||
                !ReferenceEquals(currentChild, child) || role != OwnerModalTestingRole.FilePicker) return false;
            TestingDialogPartLookup lookup = ResolveTestingPickerOverwriteAction(owner, child, revision,
                action.Caption, expectedIdentity);
            return lookup.Status == "ok" && ReferenceEquals(lookup.Control, action);
        }

        private static TestingDialogPartLookup ResolveTestingPickerOverwriteAction(UiWindow owner, UiWindow child,
            long revision, string exactLabel, string? expectedIdentity)
        {
            if (exactLabel is not ("Cancel" or "Replace") ||
                !owner.TryGetCurrentTestingFilePicker(child, out UiFilePickerOptions? options, out _) ||
                options?.Mode != UiFilePickerMode.SaveAs ||
                child.CurrentPromptForTesting is not
                {
                    Retiring: false, TestingKind: "file-picker-overwrite",
                    Options.BlockOwnerInput: true, Options.Actions.Count: 2, Options.SafeActionId: "cancel"
                } prompt ||
                child.Coordinator is not { } coordinator || !prompt.IsCurrent(coordinator) ||
                !prompt.Options.Actions.Any(action => action.Id == "cancel" && action.Label == "Cancel") ||
                !prompt.Options.Actions.Any(action => action.Id == "replace" && action.Label == "Replace"))
                return new("not-ready", Detail: "There is no current visible file-picker overwrite action with that identity.");

            string actionId = exactLabel == "Replace" ? "replace" : "cancel";
            for (int index = 0; index < prompt.Options.Actions.Count; index++)
            {
                UiPromptAction action = prompt.Options.Actions[index];
                if (action.Id != actionId || action.Label != exactLabel ||
                    !prompt.TryGetActionButton(action.Id, out Button? button) || button is null ||
                    button.Caption != action.Label || !child.IsTestingDialogPartVisible(child, button, requireFullyVisible: true)) continue;
                string partIdentity = $"p:{prompt.Identity:X}:{index:X}:{button.AttachmentVersion:X}";
                return CompleteTestingDialogPart(revision, partIdentity, button, expectedIdentity);
            }
            return new("not-ready", Detail: "There is no current visible file-picker overwrite action with that identity.");
        }

        private static TestingDialogPartLookup CompleteTestingDialogPart(long revision, string partIdentity,
            Control control, string? expectedIdentity, bool? selected = null)
        {
            string identity = $"{revision:X}:{partIdentity}";
            return expectedIdentity is not null && expectedIdentity != identity
                ? new("stale", Detail: "The generated control or its listing changed after observation.")
                : new("ok", control, selected, identity);
        }

        private static TestingObservation ObserveComboBoxDisclosure(UiWindow owner, TestingWindow window,
            TestingElement observedElement, UiElement found, TestingRequest request, ControlCoordinator coordinator,
            LogicalBounds viewport, UiNativeInputFacts facts, bool surfaceVisible, bool inputBlocked,
            TestingWaylandObservation? wayland)
        {
            if (request.ComboBoxDisclosureProtocol is not null)
            {
                if (found is not ComboBox combo)
                    return new TestingObservation("unsupported", window, observedElement,
                        Detail: "The requested control is not a live ordinary ComboBox with its disclosure button attached.")
                    { ComboBoxDisclosureProtocol = TestingProtocol.ComboBoxPopupV1, Wayland = wayland };
                if (combo.IsDisposed || combo.Arrow.IsDisposed || !combo.Arrow.IsAttached ||
                    !ReferenceEquals(combo.Arrow.Parent, combo) || !ControlEnabledState.IsEnabled(combo.Arrow) ||
                    !GubbTestHost.IsVisibleForTesting(combo.Arrow))
                    return new TestingObservation("unsupported", window, observedElement,
                        Detail: "The requested ComboBox is not live with its disclosure button attached.")
                    { ComboBoxDisclosureProtocol = TestingProtocol.ComboBoxPopupV1, Wayland = wayland };
                if (owner.TestingDropDownSession?.IsModal == true || owner.TestingDropDownSession?.HasConsumedReleases == true)
                {
                    if (request.ComboBoxDisclosureTarget is not null)
                        return new TestingObservation("ok", window, observedElement)
                        {
                            ComboBoxDisclosure = new TestingComboBoxDisclosureState(combo.TestingIdentity, combo.AttachmentVersion,
                                combo.Arrow.AttachmentVersion, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
                                new TestingComboBoxDisclosureAdmission(false, "The ComboBox already has an active popup.")),
                            ComboBoxDisclosureProtocol = TestingProtocol.ComboBoxPopupV1,
                            Wayland = wayland
                        };
                    return new TestingObservation("blocked", window, observedElement,
                        Detail: "The ComboBox already has an active popup.")
                    { ComboBoxDisclosureProtocol = TestingProtocol.ComboBoxPopupV1, Wayland = wayland };
                }
                if (!coordinator.TryGetDisplayPlacement(combo.Arrow, out LogicalBounds arrowBounds,
                        out LogicalBounds arrowClip, completedLayoutOnly: true))
                    return new TestingObservation("not-ready", window, observedElement,
                        Detail: "The ComboBox disclosure has no completed visible placement.")
                    { ComboBoxDisclosureProtocol = TestingProtocol.ComboBoxPopupV1, Wayland = wayland };
                LogicalBounds arrowVisible = arrowBounds.Intersect(arrowClip).Intersect(viewport);
                if (arrowVisible.Width <= 0 || arrowVisible.Height <= 0 || arrowVisible != arrowBounds)
                    return new TestingObservation("not-ready", window, observedElement,
                        Detail: "The ComboBox disclosure is clipped from the current viewport.")
                    { ComboBoxDisclosureProtocol = TestingProtocol.ComboBoxPopupV1, Wayland = wayland };
                TestingComboBoxDisclosureAdmission? disclosureAdmission = null;
                double disclosureHitX, disclosureHitY;
                if (request.ComboBoxDisclosureTarget is { } disclosureTarget)
                {
                    disclosureHitX = request.X!.Value;
                    disclosureHitY = request.Y!.Value;
                    bool admitted = owner.CanAdmitTestingComboBoxDisclosure(coordinator, facts, surfaceVisible) &&
                        disclosureTarget.OwnerIdentity == combo.TestingIdentity &&
                        disclosureTarget.OwnerAttachment == combo.AttachmentVersion &&
                        disclosureTarget.ArrowAttachment == combo.Arrow.AttachmentVersion &&
                        disclosureTarget.Left == arrowBounds.X && disclosureTarget.Top == arrowBounds.Y &&
                        disclosureTarget.Width == arrowBounds.Width && disclosureTarget.Height == arrowBounds.Height &&
                        disclosureTarget.ClipLeft == arrowVisible.X && disclosureTarget.ClipTop == arrowVisible.Y &&
                        disclosureTarget.ClipWidth == arrowVisible.Width && disclosureTarget.ClipHeight == arrowVisible.Height &&
                        disclosureTarget.AncestorClipLeft == arrowClip.X && disclosureTarget.AncestorClipTop == arrowClip.Y &&
                        disclosureTarget.AncestorClipWidth == arrowClip.Width && disclosureTarget.AncestorClipHeight == arrowClip.Height &&
                        arrowVisible.Contains(disclosureHitX, disclosureHitY) && window.PointerX == disclosureHitX && window.PointerY == disclosureHitY &&
                        GubbTestHost.FindTestHit(coordinator, combo.Arrow, arrowVisible, request) is { } exactHit &&
                        exactHit.X == disclosureHitX && exactHit.Y == disclosureHitY;
                    disclosureAdmission = new TestingComboBoxDisclosureAdmission(admitted,
                        admitted ? null : "The ComboBox disclosure, hit geometry, focus or input route changed before click.");
                }
                else if (!owner.CanAdmitTestingComboBoxDisclosure(coordinator, facts, surfaceVisible) ||
                    GubbTestHost.FindTestHit(coordinator, combo.Arrow, arrowVisible, request) is not { } hit)
                    return new TestingObservation("blocked", window, observedElement,
                        Detail: "The ComboBox disclosure has no unique current native hit admission.")
                    { ComboBoxDisclosureProtocol = TestingProtocol.ComboBoxPopupV1, Wayland = wayland };
                else (disclosureHitX, disclosureHitY) = hit;
                var disclosureState = new TestingComboBoxDisclosureState(combo.TestingIdentity, combo.AttachmentVersion,
                    combo.Arrow.AttachmentVersion, arrowBounds.X, arrowBounds.Y, arrowBounds.Width, arrowBounds.Height,
                    arrowVisible.X, arrowVisible.Y, arrowVisible.Width, arrowVisible.Height,
                    arrowClip.X, arrowClip.Y, arrowClip.Width, arrowClip.Height, disclosureHitX, disclosureHitY, disclosureAdmission);
                return new TestingObservation("ok", window, observedElement)
                { ComboBoxDisclosure = disclosureState, ComboBoxDisclosureProtocol = TestingProtocol.ComboBoxPopupV1, Wayland = wayland };
            }
            return new TestingObservation("unsupported", window, observedElement,
                Detail: "The requested ComboBox disclosure route is unsupported.")
            { ComboBoxDisclosureProtocol = TestingProtocol.ComboBoxPopupV1, Wayland = wayland };
        }

        internal static TestingObservation ObserveMenu(UiWindow owner, TestingWindow window, TestingRequest request,
            ControlCoordinator coordinator, UiNativeInputFacts facts, bool surfaceVisible,
            TestingWaylandObservation? wayland)
        {
            if (request.MenuProtocol is { } menuProtocol)
            {
                if (menuProtocol is not (TestingProtocol.MenuV1 or TestingProtocol.MenuV2))
                    return new TestingObservation("unsupported", window, Detail: "The requested menu observation protocol is unsupported.")
                    { MenuProtocol = TestingProtocol.MenuV1, Wayland = wayland };
                if (request.MenuActionTarget is not null && menuProtocol != TestingProtocol.MenuV2)
                    return new TestingObservation("invalid", window, Detail: "Menu row admission requires gubb-menu-v2.")
                    { MenuProtocol = menuProtocol, Wayland = wayland };
                if (owner.TestingMenuBarOpenPending)
                    return new TestingObservation("not-ready", window, Detail: "A menu-bar popup is being opened.")
                    { MenuProtocol = menuProtocol, Wayland = wayland };
                ContextMenuSession? session = null;
                Button? header = null;
                bool menuBar = false;
                if (owner.TestingMenuBarOpenSession is { } barSession && barSession.IsOpen)
                {
                    session = barSession;
                    header = barSession.Target as Button;
                    menuBar = true;
                }
                else if (owner.TestingContextMenuSession is { IsOpen: true } contextSession) session = contextSession;
                else if (owner.TestingMenuBarSession?.IsTransitioning == true || owner.TestingContextMenuSession?.IsTransitioning == true)
                    return new TestingObservation("not-ready", window, Detail: "A popup is transitioning.")
                    { MenuProtocol = menuProtocol, Wayland = wayland };
                else if (owner.TestingMenuBarOpenSession is not null || owner.TestingMenuBarSession?.IsModal == true || owner.TestingContextMenuSession?.IsModal == true)
                    return new TestingObservation("not-ready", window, Detail: "A popup is closing.")
                    { MenuProtocol = menuProtocol, Wayland = wayland };
                if (session is null)
                {
                    if (request.MenuActionTarget is not null)
                        return new TestingObservation("error", window, Detail: "There is no committed registered menu for row admission.")
                        { MenuProtocol = menuProtocol, Wayland = wayland };
                    return new TestingObservation("ok", window)
                    { MenuProtocol = menuProtocol, Wayland = wayland };
                }
                if (session.IsTransitioning || !session.IsOpen || coordinator is null)
                    return new TestingObservation("not-ready", window, Detail: "The popup has no stable committed snapshot yet.")
                    { MenuProtocol = menuProtocol, Wayland = wayland };
                if (!session.IsTestingSnapshotReady)
                    return new TestingObservation("not-ready", window, Detail: "Waiting for completed popup layout.")
                    { MenuProtocol = menuProtocol, Wayland = wayland };
                if (menuBar && (header is null || !ReferenceEquals(session, owner.TestingMenuBarOpenSession) || header.IsDisposed ||
                    !owner.TestingMenuBarRegistrationAlive || session.TargetRegistrationId != owner.TestingMenuBarRegistrationId ||
                    session.TargetAttachment != header.AttachmentVersion || !owner.IsTestingRegisteredMenuBarHeader(header) ||
                    !owner.IsTestingContentControl(header) || !coordinator.IsMenuBarHeaderControl(header) ||
                    !ControlEnabledState.IsEnabled(header) ||
                    !coordinator.TryGetDisplayPlacement(header, out _, out _, completedLayoutOnly: true) ||
                    string.IsNullOrEmpty(header.Id) || header.Id.Length > 256))
                    return new TestingObservation("error", window, Detail: "The open menu is no longer attached to its registered header.")
                    { MenuProtocol = menuProtocol, Wayland = wayland };
                if (!menuBar && (!owner.IsTestingCurrentContentMenu(session) ||
                    session.Target.IsDisposed || session.Target.AttachmentVersion != session.TargetAttachment || !owner.IsTestingContentControl(session.Target)))
                    return new TestingObservation("error", window, Detail: "The open context menu is no longer attached to its registered target.")
                    { MenuProtocol = menuProtocol, Wayland = wayland };
                bool includePaneIdentity = menuProtocol == TestingProtocol.MenuV2;
                TestingMenuSnapshot? menu = PopupTestingAdapter.CreateMenuSnapshot(session,
                    menuBar ? header!.Id : null, includePaneIdentity);
                if (menu is null || menu.SessionVersion <= 0 || menu.OperationSerial <= 0)
                    return new TestingObservation("error", window, Detail: "The live menu exceeds the observation limits or is incompatible.")
                    { MenuProtocol = menuProtocol, Wayland = wayland };
                bool escapeAdmission = owner.CanAdmitTestingMenuEscape(coordinator, facts, surfaceVisible, session) && !menu.HasOpenSubmenu;
                menu = menu with
                {
                    EscapeAdmission = escapeAdmission,
                    HeaderRegistrationId = menuBar ? session.TargetRegistrationId : null,
                    HeaderAttachment = menuBar ? session.TargetAttachment : null
                };
                if (includePaneIdentity)
                {
                    (double X, double Y)? popupPointer = PopupTestingAdapter.ReadMenuPointer(session);
                    window = window with { PointerX = popupPointer?.X, PointerY = popupPointer?.Y };
                    if (request.MenuActionTarget is { } actionTarget)
                    {
                        string? detail = null;
                        bool routeReady = menuBar && owner.CanAdmitTestingMenuEscape(coordinator, facts, surfaceVisible, session,
                            allowOpenSubmenu: true) && !session.HasTrackedPointerPress &&
                            actionTarget.HeaderId == header!.Id && actionTarget.RegistrationId == session.TargetRegistrationId &&
                            actionTarget.Attachment == session.TargetAttachment;
                        TestingMenuRowPlacement? placement = null;
                        bool candidateRequest = actionTarget.ExpectedPlacement is null && actionTarget.X is null && actionTarget.Y is null;
                        bool finalRequest = actionTarget.ExpectedPlacement is not null && actionTarget.X is not null && actionTarget.Y is not null;
                        bool candidateReady = routeReady && candidateRequest &&
                            PopupTestingAdapter.TryGetMenuActionPlacement(session, actionTarget, out placement, out detail);
                        PopupTestingActionValidation validation = routeReady && finalRequest
                            ? PopupTestingAdapter.ValidateMenuAction(session, actionTarget, actionTarget.ExpectedPlacement!,
                                actionTarget.X!.Value, actionTarget.Y!.Value, out detail)
                            : PopupTestingActionValidation.Refused;
                        bool admitted = validation == PopupTestingActionValidation.Admitted;
                        menu = menu with
                        {
                            ActionAdmission = new TestingMenuActionAdmission(candidateReady, admitted, placement,
                                candidateReady || admitted ? null :
                                detail ?? (menuBar ? "Another modal, capture, focus, gesture or close blocker prevents a menu row click."
                                    : "Only a registered menu-bar popup admits row activation."))
                            {
                                AwaitingPointer = validation == PopupTestingActionValidation.AwaitingPointer
                            }
                        };
                    }
                }
                return new TestingObservation("ok", window) { MenuProtocol = menuProtocol, Menu = menu, Wayland = wayland };
            }
            return new TestingObservation("unsupported", window, Detail: "The requested menu protocol is unsupported.")
            { MenuProtocol = TestingProtocol.MenuV1, Wayland = wayland };


        }

        internal static TestingObservation ObserveCalendarDate(UiWindow owner, TestingWindow window,
            UiElement found, TestingRequest request, ControlCoordinator coordinator, LogicalBounds viewport,
            bool isScopedDialog, TestingWaylandObservation? wayland)
        {
            if (isScopedDialog)
                return new TestingObservation("invalid", window, Detail: "Calendar and DatePicker state supports ordinary window controls only.")
                { CalendarDateProtocol = TestingProtocol.CalendarDateProtocolName, Wayland = wayland };
            Calendar? calendar = found as Calendar;
            DatePicker? picker = found as DatePicker;
            if (calendar is null && picker is null)
                return new TestingObservation("unsupported", window, Detail: "Typed date state supports Calendar and DatePicker controls only.")
                { CalendarDateProtocol = TestingProtocol.CalendarDateProtocolName, Wayland = wayland };
            DatePickerSession? activePicker = picker is not null && ReferenceEquals(owner.TestingDatePickerSession?.TestingOwner, picker)
                ? owner.TestingDatePickerSession : null;
            Calendar? draft = activePicker?.TestingCalendar;
            static string FormatDate(DateOnly? date) => date?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) ?? "";
            TestingCalendarDateState state = calendar is not null
                ? new TestingCalendarDateState(calendar.TestingIdentity, calendar.AttachmentVersion, window.Revision,
                    window.Id, calendar.MappingRevision, FormatDate(calendar.SelectedDate),
                    calendar.MinimumDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                    calendar.MaximumDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                    calendar.IsOwnerEligible, GubbTestHost.IsVisibleForTesting(calendar), null, calendar.MappingRevision,
                    calendar.DisplayMonth.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                    FormatDate(calendar.SelectedDate), calendar.CandidateDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture))
                : new TestingCalendarDateState(picker!.TestingIdentity, picker.AttachmentVersion, window.Revision,
                    window.Id, picker.ValueRevision, FormatDate(picker.SelectedDate),
                    picker.MinimumDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                    picker.MaximumDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                    ControlEnabledState.IsEnabled(picker), GubbTestHost.IsVisibleForTesting(picker),
                    draft is null ? null : activePicker!.TestingPopupGeneration,
                    draft?.MappingRevision,
                    draft?.DisplayMonth.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                    FormatDate(draft?.SelectedDate), draft?.CandidateDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
            TestingCalendarDateAdmission? admission = null;
            if (request.CalendarDateTarget is { } dateTarget)
            {
                DateOnly targetMonth = DateOnly.ParseExact(dateTarget.DisplayMonth, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
                DateOnly targetDate = DateOnly.ParseExact(dateTarget.Date, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
                LogicalBounds dateBounds = default, dateVisible = default;
                bool dateHit = false;
                (double X, double Y)? popupPointer = activePicker?.TestingPointer;
                bool admitted = dateTarget.WindowId == window.Id && (request.CalendarDateKeyTarget is not null
                    ? calendar is null && activePicker is not null && dateTarget.PopupGeneration is { } keyPopupGeneration &&
                      activePicker.ValidateTestingDateLocator(dateTarget.OwnerIdentity, dateTarget.OwnerAttachment,
                          keyPopupGeneration, dateTarget.MappingRevision, targetMonth, targetDate, null, null,
                          out dateBounds, out dateVisible, out dateHit)
                    : calendar is not null
                    ? dateTarget.PopupGeneration is null && GubbTestHost.IsCurrentCalendarDateTarget(calendar, dateTarget, targetMonth, targetDate, coordinator, viewport,
                        request.X, request.Y, out dateBounds, out dateVisible, out dateHit)
                    : activePicker is not null && dateTarget.PopupGeneration is { } popupGeneration &&
                      activePicker.ValidateTestingDateLocator(dateTarget.OwnerIdentity, dateTarget.OwnerAttachment,
                          popupGeneration, dateTarget.MappingRevision, targetMonth, targetDate, request.X, request.Y,
                          out dateBounds, out dateVisible, out dateHit));
                admission = new TestingCalendarDateAdmission(admitted, admitted ? null : "owner-popup-month-or-date-changed")
                {
                    Geometry = admitted ? new TestingGeometry(dateBounds.X, dateBounds.Y, dateBounds.Width, dateBounds.Height,
                        dateVisible.X, dateVisible.Y, dateVisible.Width, dateVisible.Height) : null,
                    Hit = admitted && dateHit,
                    PointerX = activePicker is not null ? popupPointer?.X : request.X.HasValue ? window.PointerX : null,
                    PointerY = activePicker is not null ? popupPointer?.Y : request.Y.HasValue ? window.PointerY : null
                };
            }
            var dateElement = new TestingElement(request.Id!, found.TestingControlKind, TestingElementReader.GetTestingScope(found),
                ControlEnabledState.IsEnabled(found), GubbTestHost.IsVisibleForTesting(found), found.IsFocused,
                null, false, null, null, null, null, null, null);
            return new TestingObservation("ok", window, dateElement)
            {
                CalendarDateProtocol = TestingProtocol.CalendarDateProtocolName,
                CalendarDate = state,
                CalendarDateAdmission = admission,
                Wayland = wayland
            };
        }

        internal static TestingObservation ObserveControlState(UiWindow owner, TestingWindow window,
            UiElement found, TestingRequest request, ControlCoordinator coordinator,
            LogicalBounds viewport, UiNativeInputFacts facts, bool surfaceVisible, bool inputBlocked,
            TestingWaylandObservation? wayland)
        {
            if (request.ControlStateProtocol is not null)
            {
                LogicalBounds? stateBounds = null;
                LogicalBounds? clippedBounds = null;
                bool stateEnabled = ControlEnabledState.IsEnabled(found);
                bool stateVisible = GubbTestHost.IsVisibleForTesting(found);
                (string captionStatus, string? caption) = TestingElementReader.GetLiveCaption(found, stateVisible);
                bool pointerCandidateEligible = false;
                if (TestingElementReader.TryGetObservationPlacement(found, coordinator, viewport,
                    out LogicalBounds placed, out _, out LogicalBounds visibleBounds))
                {
                    stateBounds = placed;
                    clippedBounds = visibleBounds;
                    if (found is Control stateControl && stateEnabled && stateVisible && !inputBlocked &&
                        visibleBounds.Width > 0 && visibleBounds.Height > 0)
                        pointerCandidateEligible = GubbTestHost.FindTestHit(coordinator, stateControl, visibleBounds, request) is not null;
                }
                static TestingBounds ToBounds(LogicalBounds value) => new(value.X, value.Y, value.Width, value.Height);
                long identity = TestingElementReader.TestingIdentity(found);
                bool stateFocused = TestingElementReader.IsTestingElementFocused(found, coordinator);
                SplitContainer.TestingObservation? splitObservation = found is SplitContainer observedSplitContainer &&
                    GubbTestHost.TryGetTestingSplitObservation(observedSplitContainer, coordinator, out SplitContainer.TestingObservation currentSplitObservation)
                        ? currentSplitObservation : null;
                TestingSplitContainerState? splitState = found is SplitContainer stateSplitContainer &&
                    splitObservation is { } currentSplitObservationForState
                        ? GubbTestHost.CreateTestingSplitContainerState(stateSplitContainer, currentSplitObservationForState) : null;
                TestingControlState state = new(identity, found.AttachmentVersion, window.Revision, window.Id,
                    stateEnabled, stateVisible, stateFocused, pointerCandidateEligible,
                    stateBounds is { } raw ? ToBounds(raw) : null,
                    clippedBounds is { } effective ? ToBounds(effective) : null)
                {
                    CaptionStatus = captionStatus,
                    Caption = caption,
                    TextReadOnly = (found as TextBox)?.IsReadOnly,
                    Value = GubbTestHost.GetTestingControlValue(found),
                    SliderAction = request.SliderActionTarget is { } admittedSliderAction
                        ? GubbTestHost.GetTestingSliderAction(owner, admittedSliderAction, found, identity, found.AttachmentVersion,
                            stateEnabled, stateVisible, inputBlocked, stateBounds, clippedBounds, coordinator,
                            facts, surfaceVisible)
                        : null,
                    ListViewResizeAction = request.ListViewResizeTarget is { } listViewResizeTarget
                        ? GubbTestHost.GetTestingListViewResizeAction(owner, listViewResizeTarget, found, identity, found.AttachmentVersion,
                            stateEnabled, stateVisible, inputBlocked, coordinator, facts, surfaceVisible)
                        : null,
                    SplitContainer = splitState,
                    SplitDividerAction = request.SplitDividerTarget is { } splitDividerTarget
                        ? GubbTestHost.GetTestingSplitDividerAction(owner, splitDividerTarget, found, identity, found.AttachmentVersion,
                            stateEnabled, stateVisible, inputBlocked, coordinator, facts, surfaceVisible, splitObservation, splitState)
                        : null
                };
                var stateElement = new TestingElement(request.Id, found.TestingControlKind, TestingElementReader.GetTestingScope(found),
                    stateEnabled, stateVisible, stateFocused, null, false, null, null,
                    clippedBounds?.X, clippedBounds?.Y, clippedBounds?.Width, clippedBounds?.Height);
                return new TestingObservation("ok", window, stateElement)
                { ControlState = state, ControlStateProtocol = TestingProtocol.ControlStateProtocolName, Wayland = wayland };
            }


            throw new InvalidOperationException("Control-state observation requires its protocol.");
        }

        internal static TestingObservation DispatchTypedObservation(UiWindow owner, TestingWindow window,
            TestingElement observedElement, UiElement found, TestingRequest request, ControlCoordinator coordinator,
            LogicalBounds viewport, UiNativeInputFacts facts, bool surfaceVisible, bool inputBlocked,
            bool scopedDialog, bool scrollContinuationAdmitted, bool selectionContinuationAdmitted,
            TestingTextEditorInputFocusState? inputFocus, IUiTestingKeyboardFactsWindow? keyboardFacts,
            TestingWaylandObservation? wayland)
        {
            if (request.TabActionProtocol is not null)
                return GubbTestHost.ObserveTestingTabAction(window, observedElement, found, request, coordinator, viewport,
                    facts, surfaceVisible, inputBlocked, wayland);
            if (request.TreeViewActionProtocol is not null)
                return GubbTestHost.ObserveTestingTreeViewAction(window, observedElement, found, request, coordinator, viewport,
                    facts, surfaceVisible, inputBlocked, wayland);
            if (request.ComboBoxDisclosureProtocol is not null || request.ComboBoxPopupProtocol is not null)
            {
                // Use the same X11 observation for admission and the input receipt.
                TestingX11Observation? x11 = window.Host == "X11" && found is ComboBox && !scopedDialog &&
                    request.DataGridActionTarget is null ? owner.ReadCurrentTestingX11(request) : null;
                bool authenticatedX11 = window.Handle == 0 && !string.IsNullOrEmpty(window.Id) &&
                    x11 is { WindowId: > 0, TitleRevision: 0, Marker.Length: 32 } && x11.Marker == x11.RequestedTitle;
                if (window.Host != "Win32" && !IsAuthenticatedWaylandWindow(window, wayland) && !authenticatedX11)
                    return new TestingObservation("unsupported", window, observedElement,
                        Detail: "The ComboBox requires a supported authenticated window.")
                    {
                        ComboBoxDisclosureProtocol = request.ComboBoxDisclosureProtocol,
                        ComboBoxPopupProtocol = request.ComboBoxPopupProtocol,
                        Wayland = wayland
                    };

                TestingObservation result = request.ComboBoxDisclosureProtocol is not null
                    ? ObserveComboBoxDisclosure(owner, window, observedElement, found, request,
                        coordinator, viewport, facts, surfaceVisible, inputBlocked, wayland)
                    : ObserveComboBoxPopup(owner, window, observedElement, found, request,
                        coordinator, viewport, facts, surfaceVisible, inputBlocked, wayland);
                return x11 is null ? result : result with { X11 = x11 };
            }

            if (request.TextStateProtocol is not null)
            {
                TestingTextState? state = found switch
                {
                    TextBox textBox => GubbTestHost.CreateTestingTextState(textBox),
                    TextEditor textEditor => GubbTestHost.CreateTestingTextState(textEditor),
                    _ => null
                };
                if (state is null)
                    return new TestingObservation("unsupported", window, observedElement,
                        Detail: $"Control '{request.Id}' has kind '{observedElement.Kind}'; text-state observation supports TextBox and TextEditor.");
                return new TestingObservation("ok", window, observedElement) { TextState = state, Wayland = wayland };
            }
            if (request.TextEditorScrollProtocol is not null)
                return ObserveTextEditorScroll(window, observedElement, found, request, coordinator,
                    viewport, scrollContinuationAdmitted, selectionContinuationAdmitted, inputFocus, wayland);
            if (request.TextEditorHighlightingProtocol is not null)
                return ObserveTextEditorHighlighting(window, observedElement, request, found, wayland);
            if (request.TabStateProtocol is not null)
            {
                if (found is not TabView tabView)
                    return new TestingObservation("unsupported", window, observedElement,
                        Detail: $"Control '{request.Id}' has kind '{observedElement.Kind}'; tab-state observation supports TabView.");
                return GubbTestHost.ObserveTabState(window, observedElement, request.Id, tabView, wayland);
            }
            if (request.DataGridProtocol is not null)
            {
                if (found is not DataGrid dataGrid)
                    return new TestingObservation("unsupported", window, observedElement,
                        Detail: $"Control '{request.Id}' has kind '{observedElement.Kind}'; DataGrid state observation supports DataGrid.")
                    { DataGridProtocol = TestingProtocol.DataGridProtocolName, Wayland = wayland };
                TestingObservation gridObservation = GubbTestHost.ObserveTestingDataGrid(window, observedElement, dataGrid,
                    request, coordinator, viewport, window.Revision, inputBlocked, wayland);
                if (!request.ReadKeyboardFacts || gridObservation.Status != "ok") return gridObservation;
                if (gridObservation.Window is not { Host: "Win32" } || keyboardFacts is null)
                    return new TestingObservation("unsupported", window, observedElement,
                        Detail: "Target-thread keyboard facts are available only for Win32 windows.")
                    { DataGridProtocol = TestingProtocol.DataGridProtocolName, Wayland = wayland };
                return gridObservation with { KeyboardFacts = keyboardFacts.ReadTestingKeyboardFacts() };
            }
            return new TestingObservation("ok", window, observedElement) { Wayland = wayland };
        }

        internal static TestingObservation ObserveTextEditorScroll(TestingWindow window,
            TestingElement observedElement, UiElement found, TestingRequest request, ControlCoordinator coordinator,
            LogicalBounds viewport, bool scrollContinuationAdmitted, bool selectionContinuationAdmitted,
            TestingTextEditorInputFocusState? inputFocus, TestingWaylandObservation? wayland)
        {
            if (request.TextEditorScrollProtocol == TestingProtocol.TextEditorScrollProtocolName &&
                found is TextEditor fingerprintEditor && fingerprintEditor.Text.Length > TestingProtocol.MaximumPrivateEditorTextLength)
                return new TestingObservation("overflow", window, observedElement,
                    Detail: "The private TextEditor snapshot exceeds its 16384 UTF-16-unit limit.");
            if (found is not TextEditor editor)
                return new TestingObservation("unsupported", window, observedElement,
                    Detail: $"Control '{request.Id}' has kind '{observedElement.Kind}'; TextEditor scroll observation supports TextEditor only.")
                { Wayland = wayland };
            if (!coordinator.TryGetCompletedInputPlacement(editor, out _, out LogicalBounds editorBounds,
                    out LogicalBounds editorClip) || editor.AccessibilityGeometry is not { } editorGeometry)
                return new TestingObservation("not-ready", window, observedElement);
            DisplayTransform displayTransform = coordinator.GetDisplayTransform(editor);
            if (!displayTransform.IsInvertible) return new TestingObservation("not-ready", window, observedElement);
            LogicalBounds displayedEditorClip = displayTransform.Map(editorClip);
            TextEditorScrollBarMetrics scrollBarMetrics = editor.ScrollBarMetrics;
            LogicalBounds viewportBounds = displayTransform.Map(editor.GetTextBounds(editorBounds, scrollBarMetrics));
            LogicalBounds viewportClip = viewportBounds.Intersect(displayedEditorClip).Intersect(viewport);
            if (!double.IsFinite(viewportBounds.X) || !double.IsFinite(viewportBounds.Y) ||
                !double.IsFinite(viewportBounds.Width) || !double.IsFinite(viewportBounds.Height) ||
                viewportBounds.Width <= 0 || viewportBounds.Height <= 0 || viewportClip.Width <= 0 || viewportClip.Height <= 0)
                return new TestingObservation("not-ready", window, observedElement);
            LogicalBounds effectiveEditorClip = editorClip.Intersect(displayTransform.InverseMap(viewport));
            bool verticalVisible = editor.TryGetScrollBarGeometry(ScrollBarOrientation.Vertical,
                editorBounds, effectiveEditorClip, out TextEditor.ScrollBarGeometry verticalGeometry);
            bool horizontalVisible = editor.TryGetScrollBarGeometry(ScrollBarOrientation.Horizontal,
                editorBounds, effectiveEditorClip, out TextEditor.ScrollBarGeometry horizontalGeometry);
            TestingGeometry? Geometry(LogicalBounds bounds)
            {
                LogicalBounds displayedBounds = displayTransform.Map(bounds);
                LogicalBounds clip = displayedBounds.Intersect(displayedEditorClip).Intersect(viewport);
                return clip.Width > 0 && clip.Height > 0
                    ? new TestingGeometry(displayedBounds.X, displayedBounds.Y, displayedBounds.Width, displayedBounds.Height,
                        clip.X, clip.Y, clip.Width, clip.Height)
                    : null;
            }
            return new TestingObservation("ok", window, observedElement)
            {
                TextEditorScroll = new TestingTextEditorScrollState(viewportBounds.X, viewportBounds.Y,
                    viewportBounds.Width, viewportBounds.Height, viewportClip.X, viewportClip.Y,
                    viewportClip.Width, viewportClip.Height, editor.AccessibilityVerticalScroll,
                    Math.Max(0, editorGeometry.ContentHeight - editor.TextViewportHeight(editorBounds, scrollBarMetrics)),
                    window.PointerX, window.PointerY, editor.AttachmentVersion,
                    coordinator.ContentRevision, window.Revision, editor.Text.Length,
                    request.TextEditorScrollProtocol == TestingProtocol.TextEditorScrollProtocolName
                        ? Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(editor.Text.AsSpan()))) : string.Empty)
                {
                    WordWrap = editor.WordWrap,
                    VerticalBarVisible = verticalVisible,
                    HorizontalBarVisible = horizontalVisible,
                    HorizontalOffset = editor.AccessibilityHorizontalScroll,
                    HorizontalUpperBound = editor.WordWrap ? 0 : Math.Max(0,
                        editorGeometry.ContentWidth - editor.TextViewportWidth(editorBounds, scrollBarMetrics)),
                    VerticalTrack = verticalVisible ? Geometry(verticalGeometry.Track) : null,
                    VerticalThumb = verticalVisible ? Geometry(ScrollBar.ThumbBounds(verticalGeometry.Track,
                        verticalGeometry.Extent, verticalGeometry.ViewportLength, editor.AccessibilityVerticalScroll,
                        ScrollBarOrientation.Vertical, verticalGeometry.Metrics.MinimumThumbLength)) : null,
                    HorizontalTrack = horizontalVisible ? Geometry(horizontalGeometry.Track) : null,
                    HorizontalThumb = horizontalVisible ? Geometry(ScrollBar.ThumbBounds(horizontalGeometry.Track,
                        horizontalGeometry.Extent, horizontalGeometry.ViewportLength, editor.AccessibilityHorizontalScroll,
                        ScrollBarOrientation.Horizontal, horizontalGeometry.Metrics.MinimumThumbLength)) : null,
                    ActiveScrollGestureId = coordinator.TryGetEditorScrollGesture(editor, out long gestureId,
                        out ScrollBarOrientation gestureOrientation, out bool gestureDragging) ? gestureId : null,
                    ActiveScrollGestureOrientation = gestureId == 0 ? null : gestureOrientation.ToString(),
                    ActiveScrollGestureDragging = gestureId == 0 ? null : gestureDragging,
                    ScrollContinuationAdmitted = scrollContinuationAdmitted,
                    SelectionContinuationAdmitted = selectionContinuationAdmitted,
                    ElementIdentity = TestingElementReader.TestingIdentity(editor),
                    SelectionGestureGeneration = coordinator.TryGetTextEditorSelectionGesture(editor, out long selectionGestureGeneration)
                        ? selectionGestureGeneration : null
                },
                TextEditorInputFocus = inputFocus,
                Wayland = wayland
            };
        }

        internal static TestingObservation ObserveTextEditorHighlighting(TestingWindow window,
            TestingElement observedElement, TestingRequest request, UiElement found,
            TestingWaylandObservation? wayland)
        {
            if (found is not TextEditor editor)
                return new TestingObservation("unsupported", window, observedElement,
                    Detail: $"Control '{request.Id}' has kind '{observedElement.Kind}'; highlighting observation supports ordinary TextEditor controls.")
                { TextEditorHighlightingProtocol = TestingProtocol.TextEditorHighlightingProtocolName, Wayland = wayland };
            IReadOnlyList<int> positions = request.TextEditorHighlightingPositions!;
            if (positions.Any(position => position < 0 || position > editor.Text.Length))
                return new TestingObservation("invalid", window, observedElement,
                    Detail: "A requested UTF-16 position is outside the current TextEditor document.")
                { TextEditorHighlightingProtocol = TestingProtocol.TextEditorHighlightingProtocolName, Wayland = wayland };
            var samples = new TestingTextEditorHighlightingPosition[positions.Count];
            for (int index = 0; index < positions.Count; index++)
            {
                int position = positions[index];
                string? foreground = editor.TryGetTestingHighlightingForeground(position, out var colour)
                    ? FormattableString.Invariant($"#{colour.R:X2}{colour.G:X2}{colour.B:X2}") : null;
                samples[index] = new TestingTextEditorHighlightingPosition(position, foreground);
            }
            var state = new TestingTextEditorHighlightingState(editor.TestingThemeAppearance.ToString(),
                editor.TestingHighlightingProfile, editor.TestingHighlightingPalette?.ToString(),
                editor.Text.Length, editor.HighlightingDiagnostic, Array.AsReadOnly(samples));
            return new TestingObservation("ok", window, observedElement)
            {
                TextEditorHighlighting = state,
                TextEditorHighlightingProtocol = TestingProtocol.TextEditorHighlightingProtocolName,
                Wayland = wayland
            };
        }

        private static TestingObservation ObserveComboBoxPopup(UiWindow owner, TestingWindow window,
            TestingElement observedElement, UiElement found, TestingRequest request, ControlCoordinator coordinator,
            LogicalBounds viewport, UiNativeInputFacts facts, bool surfaceVisible, bool inputBlocked,
            TestingWaylandObservation? wayland)
        {
            bool dataGridChoicePopup = request.DataGridActionTarget is not null;
            if (request.ComboBoxPopupProtocol is not null)
            {
                UiElement? popupOwner = found as ComboBox;
                long popupIdentity = popupOwner is ComboBox comboOwner ? comboOwner.TestingIdentity : 0;
                long popupAttachment = popupOwner?.AttachmentVersion ?? 0;
                DataGrid? choiceGrid = null;
                if (request.DataGridActionTarget is { } gridTarget)
                {
                    if (found is not DataGrid grid || !MatchesDataGridActionIdentity(grid, gridTarget) ||
                        !grid.TryGetTestingCellByIdentity(gridTarget.RowIdentity, gridTarget.Column,
                            out int gridRow, out Control? editor) ||
                        !string.Equals(gridTarget.Header, grid.TestingHeaders[gridTarget.Column], StringComparison.Ordinal) ||
                        editor is not DropDownList choice || !grid.IsSelectedEditor(choice) ||
                        grid.TestingDraftCell is not { } draft || draft.Row != gridRow ||
                        draft.RowIdentity != gridTarget.RowIdentity || draft.Column != gridTarget.Column)
                        return new TestingObservation("stale", window, observedElement,
                            Detail: "The DataGrid choice popup no longer belongs to the exact selected draft cell.")
                        { ComboBoxPopupProtocol = TestingProtocol.ComboBoxPopupV1, Wayland = wayland };
                    popupOwner = choice;
                    popupIdentity = grid.TestingIdentity;
                    popupAttachment = grid.TestingControlAttachment(choice);
                    choiceGrid = grid;
                }
                if (popupOwner is null)
                    return new TestingObservation("unsupported", window, observedElement,
                        Detail: "The private popup route supports ordinary ComboBox and selected DataGrid choice editors only.")
                    { ComboBoxPopupProtocol = TestingProtocol.ComboBoxPopupV1, Wayland = wayland };
                DropDownListSession? session = owner.TestingDropDownSession;
                if (!ReferenceEquals(session?.Owner, popupOwner) || session?.IsOpen != true)
                {
                    if (request.ComboBoxPopupActionTarget is not null || request.ComboBoxPopupKeyTarget is not null)
                    {
                        long generation = session?.IsOpen == true ? session.TestingPopupGeneration : 0;
                        long requestedGeneration = request.ComboBoxPopupActionTarget?.PopupGeneration ??
                            request.ComboBoxPopupKeyTarget?.PopupGeneration ?? 0;
                        string detail = generation > 0 && generation != requestedGeneration
                            ? "popup-generation-mismatch" : "popup-closed-or-replaced";
                        var refused = new TestingComboBoxPopupAdmission(false, false, null,
                            detail);
                        var retiredState = new TestingComboBoxPopupState(popupIdentity, popupAttachment, generation, -1, [], refused);
                        return new TestingObservation("ok", window, observedElement)
                        {
                            ComboBoxPopup = retiredState,
                            ComboBoxPopupProtocol = TestingProtocol.ComboBoxPopupV1,
                            Wayland = wayland
                        };
                    }
                    return new TestingObservation("closed", window, observedElement,
                        Detail: "The requested ComboBox does not own the current open popup.")
                    { ComboBoxPopupProtocol = TestingProtocol.ComboBoxPopupV1, Wayland = wayland };
                }
                if (!session.TestingObservationLayoutReady)
                    return new TestingObservation("not-ready", Detail: "Waiting for completed ComboBox popup layout.");
                bool popupAdmitted = owner.CanAdmitTestingComboBoxPopup(session, coordinator, facts, surfaceVisible);
                if (!popupAdmitted &&
                    (request.ComboBoxPopupActionTarget is not null || request.ComboBoxPopupKeyTarget is not null))
                {
                    var refused = new TestingComboBoxPopupAdmission(false, false, null,
                        "popup-admission-blocked");
                    return new TestingObservation("ok", window, observedElement,
                        Detail: "Another modal, gesture, capture, focus or input owner blocks the current popup route.")
                    {
                        ComboBoxPopup = new TestingComboBoxPopupState(popupIdentity, popupAttachment,
                            session.TestingPopupGeneration, session.TestingTentativeIndex, [], refused),
                        ComboBoxPopupProtocol = TestingProtocol.ComboBoxPopupV1,
                        Wayland = wayland
                    };
                }
                if (!popupAdmitted)
                    return new TestingObservation("blocked", window, observedElement,
                        Detail: "The current ComboBox popup is transitioning or another modal, gesture, capture or focus blocker is active.")
                    { ComboBoxPopupProtocol = TestingProtocol.ComboBoxPopupV1, Wayland = wayland };
                if (dataGridChoicePopup)
                {
                    TestingObservation gridObservation = ObserveTestingDataGrid(window, observedElement, choiceGrid!,
                        request, coordinator, viewport, window.Revision, inputBlocked, wayland);
                    if (request.ComboBoxPopupKeyTarget is { } gridKey &&
                        (gridKey.OwnerIdentity != choiceGrid!.TestingIdentity ||
                         gridKey.OwnerAttachment != popupAttachment ||
                         gridKey.PopupGeneration != session.TestingPopupGeneration))
                    {
                        var refused = new TestingComboBoxPopupAdmission(false, false, null,
                            "The DataGrid choice popup owner or generation changed before key input.");
                        return gridObservation with
                        {
                            ComboBoxPopup = new TestingComboBoxPopupState(popupIdentity,
                                popupAttachment, session.TestingPopupGeneration,
                                session.TestingTentativeIndex, [], refused),
                            ComboBoxPopupProtocol = TestingProtocol.ComboBoxPopupV1
                        };
                    }
                    TestingComboBoxPopupAdmission? gridAction = request.ComboBoxPopupKeyTarget is null ? null :
                        new TestingComboBoxPopupAdmission(false, true, null, null);
                    return gridObservation with
                    {
                        ComboBoxPopup = new TestingComboBoxPopupState(popupIdentity,
                            popupAttachment, session.TestingPopupGeneration,
                            session.TestingTentativeIndex, [], gridAction),
                        ComboBoxPopupProtocol = TestingProtocol.ComboBoxPopupV1
                    };
                }
                TestingComboBoxPopupRow? row = null;
                TestingComboBoxPopupAdmission? action = null;
                if (request.ComboBoxPopupActionTarget is { } comboTarget)
                {
                    bool validRow = PopupTestingAdapter.ValidateComboBoxRow(session, comboTarget, request.X!.Value, request.Y!.Value, out row,
                        out string? rowRefusal);
                    bool admitted = validRow;
                    string? refusal = admitted ? null : rowRefusal;
                    action = new TestingComboBoxPopupAdmission(false, admitted, row,
                        refusal);
                }
                else if (request.ComboBoxPopupKeyTarget is { } keyTarget)
                {
                    bool admitted = session.ValidateTestingPopup(keyTarget.OwnerIdentity, keyTarget.OwnerAttachment,
                        keyTarget.PopupGeneration);
                    action = new TestingComboBoxPopupAdmission(false, admitted, null,
                        admitted ? null : "The popup generation or owner attachment changed before key input.");
                }
                else
                {
                    if (!PopupTestingAdapter.TryGetComboBoxRow(session, request.ComboBoxPopupLabel!, out row))
                        return new TestingObservation("ambiguous", window, observedElement,
                            Detail: "The exact popup label is absent, duplicated or not visible in the clipped popup.")
                        { ComboBoxPopupProtocol = TestingProtocol.ComboBoxPopupV1, Wayland = wayland };
                }
                TestingComboBoxPopupState state = new(popupIdentity, popupAttachment, session.TestingPopupGeneration,
                    session.TestingTentativeIndex,
                    row is { } selectedRow ? [selectedRow] : [], action);
                return new TestingObservation("ok", window, observedElement)
                {
                    ComboBoxPopup = state,
                    ComboBoxPopupProtocol = TestingProtocol.ComboBoxPopupV1,
                    Wayland = wayland
                };
            }
            return new TestingObservation("unsupported", window, observedElement,
                Detail: "The requested ComboBox popup route is unsupported.")
            { ComboBoxPopupProtocol = TestingProtocol.ComboBoxPopupV1, Wayland = wayland };

        }

        private static TestingObservation DialogReply(string status, string? detail = null) =>
            new(status, Detail: detail) { DialogProtocol = "gubb-dialog-v1" };

        private static TestingObservation ScopedReply(DialogBinding binding, string status, string? detail = null) =>
            new(status, Detail: detail)
            {
                DialogToken = binding.Token,
                DialogRole = binding.Role,
                DialogProtocol = "gubb-dialog-v1"
            };

        private static TestingObservation ReplyForRetiredDialog(DialogBinding binding, long? afterInputSequence)
        {
            TestingObservation reply = ScopedReply(binding, "retired");
            if (afterInputSequence is not long cursor || binding.SurfaceId is null ||
                binding.LastObservation?.Wayland is not { } wayland)
                return reply;

            TestingWaylandInputReceipt[] receipts = binding.InputReceipts ?? [];
            long oldestSequence = receipts.Length == 0 ? wayland.InputSequence + 1 : receipts[0].Sequence;
            string status = cursor > wayland.InputSequence
                ? "stale"
                : cursor < oldestSequence - 1 ? "overflow" : "ok";
            TestingWaylandInputReceipt[] selected = status == "ok"
                ? receipts.Where(receipt => receipt.Sequence > cursor).ToArray()
                : [];
            TestingWaylandObservation frozen = wayland with
            {
                Input = new TestingWaylandInputBatch(status, oldestSequence, selected)
            };
            return reply with { Wayland = frozen };
        }

        private static DialogBinding CaptureWaylandObservation(DialogBinding binding, TestingObservation observation)
        {
            TestingWaylandInputReceipt[] incoming = observation.Wayland?.Input?.Receipts ?? [];
            TestingWaylandInputReceipt[] receipts = (binding.InputReceipts ?? []).Concat(incoming)
                .DistinctBy(receipt => receipt.Sequence)
                .OrderBy(receipt => receipt.Sequence)
                .TakeLast(64)
                .ToArray();
            return binding with { LastObservation = observation, InputReceipts = receipts };
        }

        private static TestingObservation ScopedCaptionReply(DialogBinding binding, string status, string? detail = null) =>
            ScopedReply(binding, status, detail) with
            {
                Win32CaptionButtonProtocol = TestingProtocol.Win32CaptionButtonProtocolName
            };
    }
}
