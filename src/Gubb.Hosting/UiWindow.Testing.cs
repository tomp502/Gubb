using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.UiPilot.Protocol;
using Gubb.Ui;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;

namespace Gubb.Hosting;

internal interface IUiTestingWaylandWindow
{
    void StartTestingObservation(string marker, CancellationToken token);
    TestingWaylandObservation? ObserveTestingWayland(long? afterInputSequence);
}

internal interface IUiTestingKeyboardFactsWindow
{
    TestingKeyboardFacts ReadTestingKeyboardFacts();
}

internal interface IUiTestingWin32HeaderPointerRouteTraceWindow
{
    void ArmTestingHeaderPointerRouteTrace();
    TestingWin32HeaderPointerRouteTrace ReadTestingHeaderPointerRouteTrace();
}

public sealed partial class UiWindow
{
    private const int MaximumObservedElements = 16_384;
    private static ReadOnlySpan<double> TestingHitFractions => [0.5, 0.125, 0.875];
    private static int _testingHostRegistered;
    private sealed class TestingControlIdentity(long value) { internal long Value { get; } = value; }
    private static readonly ConditionalWeakTable<UiElement, TestingControlIdentity> TestingControlIdentities = new();
    private static long _nextTestingControlIdentity;
    private GubbTestHost.Connection? _testingHost;
    private Action<int, long>? _testingCaptionButtonPressed;

    internal void SetTestingCaptionButtonPressedCallback(Action<int, long>? callback)
    {
        VerifyOpen();
        if (callback is not null && _testingHost is null)
            throw new InvalidOperationException("The caption-button proof callback requires the opted-in read-only test host.");
        _testingCaptionButtonPressed = callback;
    }

    internal void NotifyTestingCaptionButtonPressed(int button, long layoutGeneration)
    {
        VerifyOwnerThread();
        if (_state != UiWindowState.Open || _testingHost is null || layoutGeneration != _captionLayoutGeneration)
            return;
        _testingCaptionButtonPressed?.Invoke(button, layoutGeneration);
    }

    internal IDisposable ConnectTestingHost(string pipeName, TestingHello hello)
    {
        VerifyOpen();
        var wayland = _native as IUiTestingWaylandWindow;
        string? marker = wayland is null ? null : Environment.GetEnvironmentVariable(TestingProtocol.WindowMarkerEnvironment);
        if (marker is not null && (marker.Length != 32 ||
            marker.Any(character => character is not (>= '0' and <= '9' or >= 'a' and <= 'f')) ||
            marker == hello.Session || marker == hello.Secret))
            throw new ArgumentException("The Wayland test window marker must be 32 lowercase hexadecimal characters distinct from the session and secret.");

        if (Interlocked.Exchange(ref _testingHostRegistered, 1) != 0)
            throw new InvalidOperationException("The application has already registered a Gubb test window.");

        var connection = new GubbTestHost.Connection(this, Posts);
        connection.Start(pipeName, hello, wayland, marker);
        return _testingHost = connection;
    }

    internal string TestingWindowTitle => _title;
    internal UiNativeTarget? TestingNativeTarget => _native?.Target;

    internal void RecordTestingDialogRetirement(UiWindow child)
    {
        VerifyOwnerThread();
        if (_state != UiWindowState.Open || _context.IsRetained || _context.FormOpeningCancelled ||
            child.Owner != this || _testingHost is null ||
            !TryGetOwnerModalTestingChild(out UiWindow reservedChild, out OwnerModalTestingRole role, out long revision) ||
            !ReferenceEquals(reservedChild, child) ||
            !child.TryGetVerifiedOwnerModalTestingRetirement(out OwnerModalTestingRole retiredRole,
                out long retiredRevision, out nint retiredHandle) ||
            role != retiredRole || revision != retiredRevision || retiredHandle == 0)
            return;

        _testingHost.RecordDialogRetirement(child, role, revision, retiredHandle);
    }

    private void StopTestingHost()
    {
        _testingCaptionButtonPressed = null;
        _testingHost?.Dispose();
    }
    internal UiGeometrySnapshot? CachedTestingGeometry => _geometry;

    internal TestingObservation ObserveForTesting(string windowId, TestingRequest request, CancellationToken token,
        Control? resolvedDialogControl = null, string? resolvedDialogPartIdentity = null,
        bool? resolvedDialogPartSelected = null, bool allowPickerOverwritePromptAction = false,
        string? resolvedPromptActionId = null, bool allowTestingPromptAction = false)
    {
        VerifyOwnerThread();
        if (request.ToolTipProtocol is not null || request.ToolTipTarget is not null)
            return ObserveToolTipForTesting(windowId, request, token, resolvedDialogControl,
                resolvedDialogPartIdentity, resolvedDialogPartSelected);
        if (_state != UiWindowState.Open || _context.IsRetained)
            return new TestingObservation("closed")
            {
                ControlStateProtocol = request.ControlStateProtocol == TestingProtocol.ControlStateProtocolName
                    ? TestingProtocol.ControlStateProtocolName : null,
                CalendarDateProtocol = request.CalendarDateProtocol == TestingProtocol.CalendarDateProtocolName
                    ? TestingProtocol.CalendarDateProtocolName : null
            };
        if (request.Win32HeaderPointerRouteTraceProtocol is not null || request.Win32HeaderPointerRouteTraceAction is not null)
            return ObserveWin32HeaderPointerRouteTrace(windowId, request, token,
                resolvedDialogControl, resolvedDialogPartIdentity, resolvedDialogPartSelected, allowPickerOverwritePromptAction);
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
        if (request.CalendarDateProtocol is not null &&
            (request.CalendarDateProtocol != TestingProtocol.CalendarDateProtocolName || request.Id is null ||
             request.X.HasValue && request.CalendarDateTarget is null ||
             request.CalendarDateKeyTarget is { } calendarKey &&
                (request.X.HasValue || request.Y.HasValue || request.CalendarDateTarget is null ||
                 calendarKey.Locator != request.CalendarDateTarget || calendarKey.Key is not ("Down" or "Escape")) ||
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
        if (request.CalendarDateTarget is { } requestedCalendarDate &&
            (request.CalendarDateProtocol != TestingProtocol.CalendarDateProtocolName || request.Id is null ||
             requestedCalendarDate.OwnerIdentity <= 0 || requestedCalendarDate.OwnerAttachment <= 0 ||
             requestedCalendarDate.PopupGeneration is <= 0 || requestedCalendarDate.MappingRevision < 0 ||
             string.IsNullOrEmpty(requestedCalendarDate.WindowId) || requestedCalendarDate.WindowId.Length > 512 ||
             !IsCanonicalDate(requestedCalendarDate.DisplayMonth) || !IsCanonicalDate(requestedCalendarDate.Date) ||
             DateOnly.ParseExact(requestedCalendarDate.DisplayMonth, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture).Day != 1))
            return new TestingObservation("invalid", Detail: "Calendar date locator requires a complete exact owner, popup and current month mapping.")
                { CalendarDateProtocol = TestingProtocol.CalendarDateProtocolName };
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
        if (request.ComboBoxPopupProtocol is not null &&
            (request.ComboBoxPopupProtocol != TestingProtocol.ComboBoxPopupV1 || request.Id is null || request.MenuProtocol is not null ||
             request.TextStateProtocol is not null || request.TextEditorScrollProtocol is not null || request.TabStateProtocol is not null ||
             request.DataGridProtocol is not null || request.DialogToken is not null || request.X.HasValue != (request.ComboBoxPopupActionTarget is not null) ||
             request.ComboBoxPopupActionTarget is not null && request.ComboBoxPopupKeyTarget is not null ||
             request.ComboBoxPopupActionTarget is not null && request.ComboBoxPopupLabel is not null ||
             request.ComboBoxPopupLabel is null && request.ComboBoxPopupActionTarget is null && request.ComboBoxPopupKeyTarget is null ||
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

        TestingWaylandObservation? wayland = (_native as IUiTestingWaylandWindow)?
            .ObserveTestingWayland(request.AfterInputSequence);
        if (request.AfterInputSequence.HasValue && wayland is null)
            return new TestingObservation("invalid", Detail: "The window did not opt into Wayland input receipts.");
        if (_native is not { } native || _geometry is not { } geometry || _coordinator is not { } coordinator ||
            !coordinator.HasCompletedObservationLayout)
        {
            TestingObservation notReady = new TestingObservation("not-ready", Detail: "Waiting for completed window layout.")
            {
                MenuProtocol = SupportedMenuProtocol(request.MenuProtocol),
                ControlStateProtocol = request.ControlStateProtocol == TestingProtocol.ControlStateProtocolName
                    ? TestingProtocol.ControlStateProtocolName : null,
                CalendarDateProtocol = request.CalendarDateProtocol == TestingProtocol.CalendarDateProtocolName
                    ? TestingProtocol.CalendarDateProtocolName : null,
                TextEditorHighlightingProtocol = request.TextEditorHighlightingProtocol == TestingProtocol.TextEditorHighlightingProtocolName
                    ? TestingProtocol.TextEditorHighlightingProtocolName : null,
                Wayland = wayland
            };
            if (_native is not null && _geometry is not null && _coordinator is { } pendingCoordinator &&
                !pendingCoordinator.HasCompletedObservationLayout &&
                request.TextEditorScrollProtocol == TestingProtocol.TextEditorScrollDriverProtocolName &&
                request.DialogToken is null && request.DialogPart is null && request.Id is { } editorId)
                notReady = notReady with
                {
                    TextEditorScrollProtocol = TestingProtocol.TextEditorScrollDriverProtocolName,
                    TextEditorInputFocus = CaptureTransientTextEditorInputFocus(editorId, pendingCoordinator)
                };
            return notReady;
        }

        UiNativeInputFacts facts = native.ReadInputFacts();
        if (!facts.HostAlive) return new TestingObservation("closed")
            { CalendarDateProtocol = request.CalendarDateProtocol == TestingProtocol.CalendarDateProtocolName
                ? TestingProtocol.CalendarDateProtocolName : null };
        bool surfaceVisible = native.IsTestingSurfaceVisible;
        if (request.Id is null && !surfaceVisible)
            return new TestingObservation("not-ready", Detail: "Waiting for a visible window surface.")
                { MenuProtocol = SupportedMenuProtocol(request.MenuProtocol),
                    ControlStateProtocol = request.ControlStateProtocol == TestingProtocol.ControlStateProtocolName ? TestingProtocol.ControlStateProtocolName : null,
                    TextEditorHighlightingProtocol = request.TextEditorHighlightingProtocol == TestingProtocol.TextEditorHighlightingProtocolName
                        ? TestingProtocol.TextEditorHighlightingProtocolName : null,
                    Wayland = wayland };

        bool pickerPromptActionCandidate = allowPickerOverwritePromptAction &&
            IsCurrentPickerOverwritePromptAction(resolvedDialogControl, resolvedDialogPartIdentity, out _);
        bool promptActionCandidate = allowTestingPromptAction &&
            surfaceVisible && !IsTestingInputBlocked(coordinator, facts, allowTestingPromptActionBlock: true) &&
            IsCurrentTestingPromptAction(resolvedDialogControl, resolvedDialogPartIdentity);
        bool inputBlocked = !surfaceVisible || IsTestingInputBlocked(coordinator, facts);
        UiNativeTarget target = native.Target;
        LogicalBounds viewport = geometry.Public.ContentBounds;
        var pointer = coordinator.ObservedPointer;
        var window = new TestingWindow(windowId, target.Kind == UiNativeTargetKind.Win32 ? target.Window : 0,
            native.DiagnosticPlatform, _rendering.Factory.DiagnosticsName, native.DiagnosticFrameStatus, _title,
            geometry.Public.Scale, geometry.ContentOffsetX, geometry.ContentOffsetY, viewport.Width, viewport.Height,
            checked((int)geometry.PixelWidth), checked((int)geometry.PixelHeight), _interactionGeometryRevision,
            facts.KeyboardFocused)
        {
            PointerX = pointer?.X,
            PointerY = pointer?.Y,
            ContentPointerMoveMessageSerial = _native.ContentPointerMoveMessageSerial,
            InputBlocked = inputBlocked
        };
        if (request.Win32CaptionButtonProtocol is not null)
            return ObserveWin32CaptionButton(window, request.Win32CaptionButton!.Value, geometry,
                native, coordinator, facts, surfaceVisible, inputBlocked, wayland);
        if (request.MenuProtocol is { } menuProtocol)
        {
            if (menuProtocol is not (TestingProtocol.MenuV1 or TestingProtocol.MenuV2))
                return new TestingObservation("unsupported", window, Detail: "The requested menu observation protocol is unsupported.")
                    { MenuProtocol = TestingProtocol.MenuV1, Wayland = wayland };
            if (request.MenuActionTarget is not null && menuProtocol != TestingProtocol.MenuV2)
                return new TestingObservation("invalid", window, Detail: "Menu row admission requires gubb-menu-v2.")
                    { MenuProtocol = menuProtocol, Wayland = wayland };
            if (_pendingMenuBarOpen is not null)
                return new TestingObservation("not-ready", window, Detail: "A menu-bar popup is being opened.")
                    { MenuProtocol = menuProtocol, Wayland = wayland };
            ContextMenuSession? session = null;
            Button? header = null;
            bool menuBar = false;
            if (_menuBarOpenSession is { } barSession && barSession.IsOpen)
            {
                session = barSession;
                header = _menuBarOpenHeader;
                menuBar = true;
            }
            else if (_menuSession is { IsOpen: true } contextSession) session = contextSession;
            else if (_menuBarSession?.IsTransitioning == true || _menuSession?.IsTransitioning == true)
                return new TestingObservation("not-ready", window, Detail: "A popup is transitioning.")
                    { MenuProtocol = menuProtocol, Wayland = wayland };
            else if (_menuBarOpenSession is not null || _menuBarSession?.IsModal == true || _menuSession?.IsModal == true)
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
            if (session.IsTransitioning || !session.IsOpen || _coordinator is null)
                return new TestingObservation("not-ready", window, Detail: "The popup has no stable committed snapshot yet.")
                    { MenuProtocol = menuProtocol, Wayland = wayland };
            if (!session.IsTestingSnapshotReady)
                return new TestingObservation("not-ready", window, Detail: "Waiting for completed popup layout.")
                    { MenuProtocol = menuProtocol, Wayland = wayland };
            if (menuBar && (header is null || !ReferenceEquals(session, _menuBarSession) || header.IsDisposed ||
                !_menuBarRegistrationAlive || session.TargetRegistrationId != _menuBarRegistrationId ||
                session.TargetAttachment != header.AttachmentVersion || _menuBarRegistrationToken?.FindMenuBarEntry(header) is null ||
                !BelongsToContent(header) || !_coordinator.IsMenuBarHeaderControl(header) ||
                !ControlEnabledState.IsEnabled(header) ||
                !_coordinator.TryGetDisplayPlacement(header, out _, out _, completedLayoutOnly: true) ||
                string.IsNullOrEmpty(header.Id) || header.Id.Length > 256))
                return new TestingObservation("error", window, Detail: "The open menu is no longer attached to its registered header.")
                    { MenuProtocol = menuProtocol, Wayland = wayland };
            if (!menuBar && (_activeContentMenuOpening is not { } contentOpening ||
                !ReferenceEquals(session, _menuSession) || !ReferenceEquals(contentOpening.Session, session) ||
                !IsCurrentContentMenuOpeningIdentity(contentOpening) ||
                session.Target.IsDisposed || session.Target.AttachmentVersion != session.TargetAttachment || !BelongsToContent(session.Target)))
                return new TestingObservation("error", window, Detail: "The open context menu is no longer attached to its registered target.")
                    { MenuProtocol = menuProtocol, Wayland = wayland };
            bool includePaneIdentity = menuProtocol == TestingProtocol.MenuV2;
            TestingMenuSnapshot? menu = PopupTestingAdapter.CreateMenuSnapshot(session,
                menuBar ? header!.Id : null, includePaneIdentity);
            if (menu is null || menu.SessionVersion <= 0 || menu.OperationSerial <= 0)
                return new TestingObservation("error", window, Detail: "The live menu exceeds the observation limits or is incompatible.")
                    { MenuProtocol = menuProtocol, Wayland = wayland };
            bool escapeAdmission = CanAdmitTestingMenuEscape(coordinator, facts, surfaceVisible, session) && !menu.HasOpenSubmenu;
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
                    bool routeReady = menuBar && CanAdmitTestingMenuEscape(coordinator, facts, surfaceVisible, session,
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
        if (request.Id is null) return new TestingObservation("ok", window) { Wayland = wayland };

        UiElement? found = resolvedDialogControl;
        if (resolvedDialogControl is not null &&
            (request.Id is null || resolvedDialogControl.IsDisposed || !resolvedDialogControl.IsAttached))
            return new TestingObservation("missing", window, Detail: "The resolved dialog control is no longer attached.")
                { CalendarDateProtocol = request.CalendarDateProtocol == TestingProtocol.CalendarDateProtocolName
                    ? TestingProtocol.CalendarDateProtocolName : null, Wayland = wayland };
        int count = 0;
        foreach (UiElement candidate in resolvedDialogControl is null
            ? UiNode.EnumerateAllElements(_content.Root)
            : Array.Empty<UiElement>())
        {
            if (++count > MaximumObservedElements)
                return new TestingObservation("error", window, Detail: "The live tree exceeds the observation limit.")
                    { CalendarDateProtocol = request.CalendarDateProtocol == TestingProtocol.CalendarDateProtocolName
                        ? TestingProtocol.CalendarDateProtocolName : null, Wayland = wayland };
            token.ThrowIfCancellationRequested();
            if (candidate.IsDisposed || candidate.IsDetaching || !string.Equals(candidate.Id, request.Id, StringComparison.Ordinal))
                continue;
            if (found is not null)
                return new TestingObservation("ambiguous", window,
                    Detail: $"The ID occurs in both {DescribeTestingScope(found)} and {DescribeTestingScope(candidate)}.")
                { TextEditorHighlightingProtocol = request.TextEditorHighlightingProtocol == TestingProtocol.TextEditorHighlightingProtocolName
                    ? TestingProtocol.TextEditorHighlightingProtocolName : null,
                    ControlStateProtocol = request.ControlStateProtocol == TestingProtocol.ControlStateProtocolName ? TestingProtocol.ControlStateProtocolName : null,
                    CalendarDateProtocol = request.CalendarDateProtocol == TestingProtocol.CalendarDateProtocolName
                        ? TestingProtocol.CalendarDateProtocolName : null,
                    TreeViewActionProtocol = request.TreeViewActionProtocol == TestingProtocol.TreeViewActionProtocolName
                        ? TestingProtocol.TreeViewActionProtocolName : null,
                    Wayland = wayland };
            found = candidate;
        }
        if (found is null) return new TestingObservation("missing", window)
            { ControlStateProtocol = request.ControlStateProtocol == TestingProtocol.ControlStateProtocolName ? TestingProtocol.ControlStateProtocolName : null,
                CalendarDateProtocol = request.CalendarDateProtocol == TestingProtocol.CalendarDateProtocolName
                    ? TestingProtocol.CalendarDateProtocolName : null,
                TreeViewActionProtocol = request.TreeViewActionProtocol == TestingProtocol.TreeViewActionProtocolName
                    ? TestingProtocol.TreeViewActionProtocolName : null,
                Wayland = wayland };

        if (request.CalendarDateProtocol is not null)
        {
            if (resolvedDialogControl is not null)
                return new TestingObservation("invalid", window, Detail: "Calendar and DatePicker state supports ordinary window controls only.")
                    { CalendarDateProtocol = TestingProtocol.CalendarDateProtocolName, Wayland = wayland };
            Calendar? calendar = found as Calendar;
            DatePicker? picker = found as DatePicker;
            if (calendar is null && picker is null)
                return new TestingObservation("unsupported", window, Detail: "Typed date state supports Calendar and DatePicker controls only.")
                    { CalendarDateProtocol = TestingProtocol.CalendarDateProtocolName, Wayland = wayland };
            DatePickerSession? activePicker = picker is not null && ReferenceEquals(_datePickerSession?.TestingOwner, picker)
                ? _datePickerSession : null;
            Calendar? draft = activePicker?.TestingCalendar;
            static string FormatDate(DateOnly? date) => date?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) ?? "";
            TestingCalendarDateState state = calendar is not null
                ? new TestingCalendarDateState(calendar.TestingIdentity, calendar.AttachmentVersion, window.Revision,
                    window.Id, calendar.MappingRevision, FormatDate(calendar.SelectedDate),
                    calendar.MinimumDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                    calendar.MaximumDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                    calendar.IsOwnerEligible, IsVisibleForTesting(calendar), null, calendar.MappingRevision,
                    calendar.DisplayMonth.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                    FormatDate(calendar.SelectedDate), calendar.CandidateDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture))
                : new TestingCalendarDateState(picker!.TestingIdentity, picker.AttachmentVersion, window.Revision,
                    window.Id, picker.ValueRevision, FormatDate(picker.SelectedDate),
                    picker.MinimumDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                    picker.MaximumDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                    ControlEnabledState.IsEnabled(picker), IsVisibleForTesting(picker),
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
                    ? dateTarget.PopupGeneration is null && IsCurrentCalendarDateTarget(calendar, dateTarget, targetMonth, targetDate, coordinator, viewport,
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
            var dateElement = new TestingElement(request.Id!, found.TestingControlKind, GetTestingScope(found),
                ControlEnabledState.IsEnabled(found), IsVisibleForTesting(found), found.IsFocused,
                null, false, null, null, null, null, null, null);
            return new TestingObservation("ok", window, dateElement)
                { CalendarDateProtocol = TestingProtocol.CalendarDateProtocolName, CalendarDate = state,
                    CalendarDateAdmission = admission, Wayland = wayland };
        }

        if (request.ControlStateProtocol is not null)
        {
            if (resolvedDialogControl is not null)
                return new TestingObservation("invalid", window,
                    Detail: "Control-state observation supports ordinary window controls, not scoped dialogs.")
                    { ControlStateProtocol = TestingProtocol.ControlStateProtocolName, Wayland = wayland };
            LogicalBounds? stateBounds = null;
            LogicalBounds? clippedBounds = null;
            bool stateEnabled = ControlEnabledState.IsEnabled(found);
            bool stateVisible = IsVisibleForTesting(found);
            bool pointerCandidateEligible = false;
            if (coordinator.TryGetObservationPlacement(found, out LogicalBounds placed, out LogicalBounds stateClip))
            {
                stateBounds = placed;
                LogicalBounds visibleBounds = placed.Intersect(stateClip).Intersect(viewport);
                clippedBounds = visibleBounds;
                if (found is Control stateControl && stateEnabled && stateVisible && !inputBlocked &&
                    visibleBounds.Width > 0 && visibleBounds.Height > 0)
                    pointerCandidateEligible = FindTestHit(coordinator, stateControl, visibleBounds, request) is not null;
            }
            static TestingBounds ToBounds(LogicalBounds value) => new(value.X, value.Y, value.Width, value.Height);
            long identity = TestingControlIdentities.GetValue(found,
                _ => new TestingControlIdentity(Interlocked.Increment(ref _nextTestingControlIdentity))).Value;
            bool stateFocused = found.IsFocused;
            TestingControlState state = new(identity, found.AttachmentVersion, window.Revision, window.Id,
                stateEnabled, stateVisible, stateFocused, pointerCandidateEligible,
                stateBounds is { } raw ? ToBounds(raw) : null,
                clippedBounds is { } effective ? ToBounds(effective) : null)
            {
                Value = GetTestingControlValue(found),
                SliderAction = request.SliderActionTarget is { } admittedSliderAction
                    ? GetTestingSliderAction(admittedSliderAction, found, identity, found.AttachmentVersion,
                        stateEnabled, stateVisible, inputBlocked, stateBounds, clippedBounds, coordinator,
                        facts, surfaceVisible)
                    : null,
                ListViewResizeAction = request.ListViewResizeTarget is { } listViewResizeTarget
                    ? GetTestingListViewResizeAction(listViewResizeTarget, found, identity, found.AttachmentVersion,
                        stateEnabled, stateVisible, inputBlocked, coordinator, facts, surfaceVisible)
                    : null,
                SplitContainer = found is SplitContainer splitContainer
                    ? GetTestingSplitContainerState(splitContainer, coordinator)
                    : null,
                SplitDividerAction = request.SplitDividerTarget is { } splitDividerTarget
                    ? GetTestingSplitDividerAction(splitDividerTarget, found, identity, found.AttachmentVersion,
                        stateEnabled, stateVisible, inputBlocked, coordinator, facts, surfaceVisible)
                    : null
            };
            var stateElement = new TestingElement(request.Id, found.TestingControlKind, GetTestingScope(found),
                stateEnabled, stateVisible, stateFocused, null, false, null, null,
                clippedBounds?.X, clippedBounds?.Y, clippedBounds?.Width, clippedBounds?.Height);
            return new TestingObservation("ok", window, stateElement)
            { ControlState = state, ControlStateProtocol = TestingProtocol.ControlStateProtocolName, Wayland = wayland };
        }

        bool requestingTextState = request.TextStateProtocol is not null;
        bool requestingTabState = request.TabStateProtocol is not null;
        bool requestingHighlighting = request.TextEditorHighlightingProtocol is not null;
        bool requestingTypedState = requestingTextState || requestingTabState || requestingDataGrid || requestingHighlighting;
        string? text = requestingTypedState ? null : (found as Label)?.Text;
        bool enabled = ControlEnabledState.IsEnabled(found);
        bool visible = IsVisibleForTesting(found);
        bool scrollContinuationAdmitted = false;
        if (request.TextEditorScrollContinuation is { } continuation)
        {
            if (found is not TextEditor continuationEditor)
                return new TestingObservation("unsupported", window,
                    Detail: $"Control '{request.Id}' has kind '{found.GetType().Name}'; scroll continuation supports TextEditor only.")
                    { Wayland = wayland };
            scrollContinuationAdmitted = CanAdmitTextEditorScrollContinuation(continuationEditor,
                coordinator, facts, surfaceVisible, continuation);
            if (!scrollContinuationAdmitted)
                return new TestingObservation("blocked", window,
                    Detail: "The exact TextEditor thumb gesture cannot continue while another input, frame, focus, close, overlay or prompt blocker is active.")
                    { Wayland = wayland };
        }
        bool selectionContinuationAdmitted = false;
        if (request.TextEditorSelectionContinuation is { } selectionTarget)
        {
            if (found is not TextEditor selectionEditor)
                return new TestingObservation("unsupported", window,
                    Detail: $"Control '{request.Id}' has kind '{found.GetType().Name}'; selection continuation supports TextEditor only.")
                    { Wayland = wayland };
            selectionContinuationAdmitted = CanAdmitTextEditorSelectionContinuation(selectionEditor,
                coordinator, facts, surfaceVisible, selectionTarget);
            if (!selectionContinuationAdmitted)
                return new TestingObservation("blocked", window,
                    Detail: "The exact TextEditor selection gesture no longer owns native capture or its current editor input interaction.")
                    { Wayland = wayland };
        }
        LogicalBounds? clipped = null;
        double? hitX = null, hitY = null;
        if (found is Control control && enabled && visible &&
            coordinator.TryGetDisplayPlacement(control, out LogicalBounds bounds, out LogicalBounds clip, completedLayoutOnly: true))
        {
            clipped = bounds.Intersect(clip).Intersect(viewport);
            if ((!inputBlocked || pickerPromptActionCandidate || promptActionCandidate || scrollContinuationAdmitted || selectionContinuationAdmitted) &&
                FindTestHit(coordinator, control, clipped.Value, request) is { } hit)
                (hitX, hitY) = hit;
        }

        var observedElement = new TestingElement(request.Id, found.TestingControlKind,
            GetTestingScope(found), enabled, visible, found.IsFocused, text, !requestingTypedState && found is Label, hitX, hitY,
            clipped?.X, clipped?.Y, clipped?.Width, clipped?.Height)
        {
            MenuBarHeader = found is Button menuHeader && coordinator.IsMenuBarHeaderControl(menuHeader),
            MenuBarRegistrationId = found is Button registeredHeader && coordinator.IsMenuBarHeaderControl(registeredHeader)
                ? _menuBarRegistrationId : null,
            MenuBarAttachment = found is Button attachedHeader && coordinator.IsMenuBarHeaderControl(attachedHeader)
                ? attachedHeader.AttachmentVersion : null,
            DialogPartIdentity = resolvedDialogPartIdentity,
            Selected = resolvedDialogPartSelected,
            PickerPromptActionCandidate = allowPickerOverwritePromptAction ? pickerPromptActionCandidate : null,
            PickerPromptActionAdmitted = allowPickerOverwritePromptAction
                ? pickerPromptActionCandidate && !IsTestingInputBlocked(coordinator, facts, allowPickerPromptBlock: true) &&
                    request.X is double actionX && request.Y is double actionY && hitX == actionX && hitY == actionY
                : null,
            PromptActionId = promptActionCandidate ? resolvedPromptActionId : null,
            PromptActionCandidate = allowTestingPromptAction ? promptActionCandidate : null,
            PromptActionAdmitted = allowTestingPromptAction
                ? promptActionCandidate && !IsTestingInputBlocked(coordinator, facts, allowTestingPromptActionBlock: true) &&
                    request.X is double promptX && request.Y is double promptY && hitX == promptX && hitY == promptY
                : null
        };
        if (request.TabActionProtocol is not null)
            return ObserveTestingTabAction(window, observedElement, found, request, coordinator, viewport,
                facts, surfaceVisible, inputBlocked, wayland);
        if (request.TreeViewActionProtocol is not null)
            return ObserveTestingTreeViewAction(window, observedElement, found, request, coordinator, viewport,
                facts, surfaceVisible, inputBlocked, wayland);
        if (request.ComboBoxDisclosureProtocol is not null)
        {
            if (window.Host != "Win32")
                return new TestingObservation("unsupported", window, observedElement,
                    Detail: "The private ComboBox disclosure route currently requires the Win32 host.")
                    { ComboBoxDisclosureProtocol = TestingProtocol.ComboBoxPopupV1, Wayland = wayland };
            if (found is not ComboBox combo)
                return new TestingObservation("unsupported", window, observedElement,
                    Detail: "The requested control is not a live ordinary ComboBox with its disclosure button attached.")
                    { ComboBoxDisclosureProtocol = TestingProtocol.ComboBoxPopupV1, Wayland = wayland };
            if (combo.IsDisposed || combo.Arrow.IsDisposed || !combo.Arrow.IsAttached ||
                !ReferenceEquals(combo.Arrow.Parent, combo) || !ControlEnabledState.IsEnabled(combo.Arrow) ||
                !IsVisibleForTesting(combo.Arrow))
                return new TestingObservation("unsupported", window, observedElement,
                    Detail: "The requested ComboBox is not live with its disclosure button attached.")
                    { ComboBoxDisclosureProtocol = TestingProtocol.ComboBoxPopupV1, Wayland = wayland };
            if (_dropDownSession?.IsModal == true || _dropDownSession?.HasConsumedReleases == true)
            {
                if (request.ComboBoxDisclosureTarget is not null)
                    return new TestingObservation("ok", window, observedElement)
                    {
                        ComboBoxDisclosure = new TestingComboBoxDisclosureState(combo.TestingIdentity, combo.AttachmentVersion,
                            combo.Arrow.AttachmentVersion, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
                            new TestingComboBoxDisclosureAdmission(false, "The ComboBox already has an active popup.")),
                        ComboBoxDisclosureProtocol = TestingProtocol.ComboBoxPopupV1, Wayland = wayland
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
                bool admitted = CanAdmitTestingComboBoxDisclosure(coordinator, facts, surfaceVisible) &&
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
                    FindTestHit(coordinator, combo.Arrow, arrowVisible, request) is { } exactHit &&
                    exactHit.X == disclosureHitX && exactHit.Y == disclosureHitY;
                disclosureAdmission = new TestingComboBoxDisclosureAdmission(admitted,
                    admitted ? null : "The ComboBox disclosure, hit geometry, focus or input route changed before click.");
            }
            else if (!CanAdmitTestingComboBoxDisclosure(coordinator, facts, surfaceVisible) ||
                FindTestHit(coordinator, combo.Arrow, arrowVisible, request) is not { } hit)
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
        if (request.ComboBoxPopupProtocol is not null)
        {
            if (window.Host != "Win32")
                return new TestingObservation("unsupported", window, observedElement,
                    Detail: "The private ComboBox popup click case currently requires the Win32 host.")
                    { ComboBoxPopupProtocol = TestingProtocol.ComboBoxPopupV1, Wayland = wayland };
            if (found is not ComboBox combo)
                return new TestingObservation("unsupported", window, observedElement,
                    Detail: "The private popup route supports ordinary ComboBox only.")
                    { ComboBoxPopupProtocol = TestingProtocol.ComboBoxPopupV1, Wayland = wayland };
            DropDownListSession? session = _dropDownSession;
            if (!ReferenceEquals(session?.Owner, combo) || session?.IsOpen != true)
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
                    var retiredState = new TestingComboBoxPopupState(combo.TestingIdentity, combo.AttachmentVersion, generation, -1, [], refused);
                    return new TestingObservation("ok", window, observedElement) { ComboBoxPopup = retiredState,
                        ComboBoxPopupProtocol = TestingProtocol.ComboBoxPopupV1, Wayland = wayland };
                }
                return new TestingObservation("closed", window, observedElement,
                    Detail: "The requested ComboBox does not own the current open popup.")
                    { ComboBoxPopupProtocol = TestingProtocol.ComboBoxPopupV1, Wayland = wayland };
            }
            if (!session.TestingObservationLayoutReady)
                return new TestingObservation("not-ready", Detail: "Waiting for completed ComboBox popup layout.");
            if (!CanAdmitTestingComboBoxPopup(session, coordinator, facts, surfaceVisible) &&
                (request.ComboBoxPopupActionTarget is not null || request.ComboBoxPopupKeyTarget is not null))
            {
                var refused = new TestingComboBoxPopupAdmission(false, false, null,
                    "popup-admission-blocked");
                return new TestingObservation("ok", window, observedElement,
                    Detail: "Another modal, gesture, capture, focus or input owner blocks the current popup route.")
                {
                    ComboBoxPopup = new TestingComboBoxPopupState(combo.TestingIdentity, combo.AttachmentVersion,
                        session.TestingPopupGeneration, session.TestingTentativeIndex, [], refused),
                    ComboBoxPopupProtocol = TestingProtocol.ComboBoxPopupV1, Wayland = wayland
                };
            }
            if (!CanAdmitTestingComboBoxPopup(session, coordinator, facts, surfaceVisible))
                return new TestingObservation("blocked", window, observedElement,
                    Detail: "The current ComboBox popup is transitioning or another modal, gesture, capture or focus blocker is active.")
                    { ComboBoxPopupProtocol = TestingProtocol.ComboBoxPopupV1, Wayland = wayland };
            TestingComboBoxPopupRow? row = null;
            TestingComboBoxPopupAdmission? action = null;
            if (request.ComboBoxPopupActionTarget is { } comboTarget)
            {
                bool validRow = PopupTestingAdapter.ValidateComboBoxRow(session, comboTarget, request.X!.Value, request.Y!.Value, out row,
                    out string? rowRefusal);
                bool admitted = validRow &&
                    CanAdmitTestingComboBoxPopup(session, coordinator, facts, surfaceVisible);
                string? refusal = admitted ? null :
                    !validRow ? rowRefusal :
                    comboTarget.OwnerIdentity != combo.TestingIdentity || comboTarget.OwnerAttachment != combo.AttachmentVersion
                        ? "owner-identity-mismatch" :
                    comboTarget.PopupGeneration != session.TestingPopupGeneration ? "popup-generation-mismatch" :
                    "popup-admission-blocked";
                action = new TestingComboBoxPopupAdmission(false, admitted, row,
                    refusal);
                if (!admitted && refusal == "popup-admission-blocked")
                    return new TestingObservation("ok", window, observedElement,
                        Detail: "Popup admission changed before row input.")
                    {
                        ComboBoxPopup = new TestingComboBoxPopupState(combo.TestingIdentity, combo.AttachmentVersion,
                            session.TestingPopupGeneration, session.TestingTentativeIndex, row is { } currentRow ? [currentRow] : [], action),
                        ComboBoxPopupProtocol = TestingProtocol.ComboBoxPopupV1, Wayland = wayland
                    };
            }
            else if (request.ComboBoxPopupKeyTarget is { } keyTarget)
            {
                bool admitted = session.ValidateTestingPopup(keyTarget.OwnerIdentity, keyTarget.OwnerAttachment, keyTarget.PopupGeneration) &&
                    CanAdmitTestingComboBoxPopup(session, coordinator, facts, surfaceVisible);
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
            TestingComboBoxPopupState state = new(combo.TestingIdentity, combo.AttachmentVersion, session.TestingPopupGeneration,
                session.TestingTentativeIndex,
                row is { } selectedRow ? [selectedRow] : [], action);
            return new TestingObservation("ok", window, observedElement) { ComboBoxPopup = state,
                ComboBoxPopupProtocol = TestingProtocol.ComboBoxPopupV1, Wayland = wayland };
        }
        if (requestingTextState)
        {
            TestingTextState? state = found switch
            {
                TextBox textBox => CreateTestingTextState(textBox),
                TextEditor textEditor => CreateTestingTextState(textEditor),
                _ => null
            };
            if (state is null)
                return new TestingObservation("unsupported", window, observedElement,
                    Detail: $"Control '{request.Id}' has kind '{observedElement.Kind}'; text-state observation supports TextBox and TextEditor.");
            return new TestingObservation("ok", window, observedElement) { TextState = state, Wayland = wayland };
        }
        if (request.TextEditorScrollProtocol is not null)
        {
            if (request.TextEditorScrollProtocol == TestingProtocol.TextEditorScrollProtocolName &&
                found is TextEditor fingerprintEditor && fingerprintEditor.Text.Length > TestingProtocol.MaximumPrivateEditorTextLength)
                return new TestingObservation("overflow", window, observedElement,
                    Detail: "The private TextEditor snapshot exceeds its 16384 UTF-16-unit limit.");
            if (found is not TextEditor editor)
                return new TestingObservation("unsupported", window, observedElement,
                    Detail: $"Control '{request.Id}' has kind '{observedElement.Kind}'; TextEditor scroll observation supports TextEditor only.")
                    { Wayland = wayland };
            if (!coordinator.TryGetDisplayPlacement(editor, out LogicalBounds editorBounds,
                    out LogicalBounds editorClip, completedLayoutOnly: true) || editor.AccessibilityGeometry is not { } editorGeometry)
                return new TestingObservation("not-ready", window, observedElement);
            TextEditorScrollBarMetrics scrollBarMetrics = editor.ScrollBarMetrics;
            LogicalBounds viewportBounds = editor.GetTextBounds(editorBounds, scrollBarMetrics);
            LogicalBounds viewportClip = viewportBounds.Intersect(editorClip).Intersect(viewport);
            if (!double.IsFinite(viewportBounds.X) || !double.IsFinite(viewportBounds.Y) ||
                !double.IsFinite(viewportBounds.Width) || !double.IsFinite(viewportBounds.Height) ||
                viewportBounds.Width <= 0 || viewportBounds.Height <= 0 || viewportClip.Width <= 0 || viewportClip.Height <= 0)
                return new TestingObservation("not-ready", window, observedElement);
            TextEditorScrollBarLayout verticalLayout = TextEditorDrawing.GetVerticalScrollBarLayout(
                editorBounds, editor.ShowVerticalScrollBar, editor.HorizontalScrollBarGutterEnabled,
                editor.Text.Length != 0, editorGeometry.ContentHeight, scrollBarMetrics);
            TextEditorScrollBarLayout horizontalLayout = TextEditorDrawing.GetHorizontalScrollBarLayout(
                editorBounds, editor.HorizontalScrollBarGutterEnabled, editor.ShowVerticalScrollBar,
                editor.Text.Length != 0, editorGeometry.ContentWidth, scrollBarMetrics);
            bool verticalVisible = verticalLayout.IsVisible;
            bool horizontalVisible = horizontalLayout.IsVisible;
            TestingGeometry? Geometry(LogicalBounds bounds)
            {
                LogicalBounds clip = bounds.Intersect(editorClip).Intersect(viewport);
                return clip.Width > 0 && clip.Height > 0
                    ? new TestingGeometry(bounds.X, bounds.Y, bounds.Width, bounds.Height,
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
                    coordinator.ContentRevision, _interactionGeometryRevision, editor.Text.Length,
                    request.TextEditorScrollProtocol == TestingProtocol.TextEditorScrollProtocolName
                        ? Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(editor.Text.AsSpan()))) : string.Empty)
                {
                    WordWrap = editor.WordWrap,
                    VerticalBarVisible = verticalVisible,
                    HorizontalBarVisible = horizontalVisible,
                    HorizontalOffset = editor.AccessibilityHorizontalScroll,
                    HorizontalUpperBound = editor.WordWrap ? 0 : horizontalLayout.Range,
                    VerticalTrack = verticalVisible ? Geometry(verticalLayout.Track) : null,
                    VerticalThumb = verticalVisible ? Geometry(ScrollBar.ThumbBounds(verticalLayout.Track,
                        verticalLayout.Extent, verticalLayout.ViewportLength, editor.AccessibilityVerticalScroll,
                        ScrollBarOrientation.Vertical, scrollBarMetrics.MinimumThumbLength)) : null,
                    HorizontalTrack = horizontalVisible ? Geometry(horizontalLayout.Track) : null,
                    HorizontalThumb = horizontalVisible ? Geometry(ScrollBar.ThumbBounds(horizontalLayout.Track,
                        horizontalLayout.Extent, horizontalLayout.ViewportLength, editor.AccessibilityHorizontalScroll,
                        ScrollBarOrientation.Horizontal, scrollBarMetrics.MinimumThumbLength)) : null,
                    ActiveScrollGestureId = coordinator.TryGetEditorScrollGesture(editor, out long gestureId,
                        out ScrollBarOrientation gestureOrientation, out bool gestureDragging) ? gestureId : null,
                    ActiveScrollGestureOrientation = gestureId == 0 ? null : gestureOrientation.ToString(),
                    ActiveScrollGestureDragging = gestureId == 0 ? null : gestureDragging,
                    ScrollContinuationAdmitted = scrollContinuationAdmitted,
                    SelectionContinuationAdmitted = selectionContinuationAdmitted,
                    ElementIdentity = TestingIdentity(editor),
                    SelectionGestureGeneration = coordinator.TryGetTextEditorSelectionGesture(editor, out long selectionGestureGeneration)
                        ? selectionGestureGeneration : null
                },
                TextEditorInputFocus = request.TextEditorScrollProtocol == TestingProtocol.TextEditorScrollDriverProtocolName
                    ? CaptureTextEditorInputFocus(editor, coordinator) : null,
                Wayland = wayland
            };
        }
        if (requestingHighlighting)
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
        if (requestingTabState)
        {
            if (found is not TabView tabView)
                return new TestingObservation("unsupported", window, observedElement,
                    Detail: $"Control '{request.Id}' has kind '{observedElement.Kind}'; tab-state observation supports TabView.");
            if (tabView.IsPendingCompiledLoad || tabView.IsPageMutationInProgress)
                return new TestingObservation("not-ready", window, observedElement,
                    Detail: "The TabView has no committed page state yet.") { Wayland = wayland };

            int pageCount = tabView.PageCount;
            if (pageCount > TestingProtocol.MaximumTabStatePageCount)
                return new TestingObservation("overflow", window, observedElement,
                    Detail: $"The TabView page count exceeds the {TestingProtocol.MaximumTabStatePageCount}-page observation limit.")
                    { Wayland = wayland };
            IReadOnlyList<Button> headers = tabView.Headers;
            if (headers.Count != pageCount)
                return new TestingObservation("error", window, observedElement,
                    Detail: "The committed TabView header and page counts differ.") { Wayland = wayland };

            int selected = tabView.SelectedIndex;
            if (pageCount == 0 ? selected != -1 : selected < 0 || selected >= pageCount)
                return new TestingObservation("error", window, observedElement,
                    Detail: "The committed TabView selected index is outside its page range.") { Wayland = wayland };

            var pages = new TestingTabPage[pageCount];
            int textLength = 0;
            for (int index = 0; index < pageCount; index++)
            {
                string title = headers[index].Caption;
                string? pageId = tabView.GetPage(index).Id;
                int idLength = pageId?.Length ?? 0;
                if (title.Length > TestingProtocol.MaximumTabStateTextLength - textLength ||
                    idLength > TestingProtocol.MaximumTabStateTextLength - textLength - title.Length)
                    return new TestingObservation("overflow", window, observedElement,
                        Detail: $"The TabView titles and page IDs exceed the {TestingProtocol.MaximumTabStateTextLength}-UTF-16-unit observation limit.")
                        { Wayland = wayland };
                textLength += title.Length + idLength;
                pages[index] = new TestingTabPage(index, title, pageId);
            }
            var state = new TestingTabState(selected < 0 ? null : selected, Array.AsReadOnly(pages));
            return new TestingObservation("ok", window, observedElement) { TabState = state, Wayland = wayland };
        }
        if (requestingDataGrid)
        {
            if (found is not DataGrid dataGrid)
                return new TestingObservation("unsupported", window, observedElement,
                    Detail: $"Control '{request.Id}' has kind '{observedElement.Kind}'; DataGrid state observation supports DataGrid.")
                    { DataGridProtocol = TestingProtocol.DataGridProtocolName, Wayland = wayland };
            TestingObservation gridObservation = ObserveTestingDataGrid(window, observedElement, dataGrid,
                request, coordinator, viewport, inputBlocked, wayland);
            if (!request.ReadKeyboardFacts || gridObservation.Status != "ok") return gridObservation;
            if (gridObservation.Window is not { Host: "Win32" } || _native is not IUiTestingKeyboardFactsWindow keyboardFacts)
                return new TestingObservation("unsupported", window, observedElement,
                    Detail: "Target-thread keyboard facts are available only for Win32 windows.")
                    { DataGridProtocol = TestingProtocol.DataGridProtocolName, Wayland = wayland };
            return gridObservation with { KeyboardFacts = keyboardFacts.ReadTestingKeyboardFacts() };
        }
        return new TestingObservation("ok", window, observedElement) { Wayland = wayland };
    }

    private TestingObservation ObserveWin32HeaderPointerRouteTrace(string windowId, TestingRequest request, CancellationToken token,
        Control? resolvedDialogControl, string? resolvedDialogPartIdentity, bool? resolvedDialogPartSelected,
        bool allowPickerOverwritePromptAction)
    {
        TestingRequest baseRequest = request with
        {
            Win32HeaderPointerRouteTraceProtocol = null,
            Win32HeaderPointerRouteTraceAction = null
        };
        bool validEnvelope = request.Win32HeaderPointerRouteTraceProtocol == TestingProtocol.Win32HeaderPointerRouteTraceProtocolName &&
            request.Id is { Length: > 0 } && request.Win32HeaderPointerRouteTraceAction switch
            {
                "arm" => request.X is null && request.Y is null && baseRequest == new TestingRequest(request.Id),
                "read" => request.X is double x && request.Y is double y && double.IsFinite(x) && double.IsFinite(y) &&
                    baseRequest == new TestingRequest(request.Id, x, y),
                _ => false
            };
        if (!validEnvelope)
            return new TestingObservation("invalid", Detail: "The Win32 header pointer route trace request is invalid.");
        if (_native is not IUiTestingWin32HeaderPointerRouteTraceWindow traceWindow)
            return new TestingObservation("unsupported", Detail: "The native window does not expose the Win32 testing route trace.")
            { Win32HeaderPointerRouteTraceProtocol = TestingProtocol.Win32HeaderPointerRouteTraceProtocolName };
        TestingObservation observation;
        if (request.Win32HeaderPointerRouteTraceAction == "arm")
        {
            observation = ObserveForTesting(windowId, baseRequest, token, resolvedDialogControl,
                resolvedDialogPartIdentity, resolvedDialogPartSelected, allowPickerOverwritePromptAction);
            bool exactWindow = observation.Window?.Id == windowId;
            bool exactRegisteredHeader = exactWindow && observation is
                { Status: "ok", Element: { MenuBarHeader: true, MenuBarRegistrationId: > 0, MenuBarAttachment: > 0 } };
            bool exactOrdinaryTarget = exactWindow && observation is
                { Status: "ok", Element: { Id: var id, Enabled: true, Visible: true, MenuBarHeader: false } } &&
                id == request.Id;
            if (exactRegisteredHeader || exactOrdinaryTarget)
                traceWindow.ArmTestingHeaderPointerRouteTrace();
            else
                return observation;
        }
        else observation = ObserveForTesting(windowId, baseRequest, token, resolvedDialogControl,
            resolvedDialogPartIdentity, resolvedDialogPartSelected, allowPickerOverwritePromptAction);
        return observation with
        {
            Win32HeaderPointerRouteTraceProtocol = TestingProtocol.Win32HeaderPointerRouteTraceProtocolName,
            Win32HeaderPointerRouteTrace = traceWindow.ReadTestingHeaderPointerRouteTrace()
        };
    }

    private static TestingTextState CreateTestingTextState(TextBox textBox)
    {
        if (textBox.IsPassword) return new TestingTextState("TextBox", IsMasked: true, TextOmitted: true);
        string text = textBox.Text;
        return CreateTestingTextState("TextBox", text, textBox.Caret, textBox.SelectionStart, textBox.SelectionLength);
    }

    private static TestingTextState CreateTestingTextState(TextEditor textEditor)
    {
        string text = textEditor.Text;
        return CreateTestingTextState("TextEditor", text, textEditor.Caret, textEditor.SelectionStart, textEditor.SelectionLength);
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

    private static string? SupportedMenuProtocol(string? protocol) => protocol is TestingProtocol.MenuV1 or TestingProtocol.MenuV2
        ? protocol : protocol is null ? null : TestingProtocol.MenuV1;

    private bool IsTestingInputBlocked(ControlCoordinator coordinator, UiNativeInputFacts facts,
        bool allowPickerPromptBlock = false, bool allowTestingPromptActionBlock = false) =>
        _checkingClose || _interactionsStopped || _nativeClosing is not null || IsOwnerModalInputBlocked || facts.NativeGestureActive ||
        facts.NativeInputBlocked || coordinator.HasInputOwner || HasWindowInputOverlayPriority ||
        IsPromptInputBlocked && !allowPickerPromptBlock && !allowTestingPromptActionBlock ||
        _promptPointerReleaseDebt.Count != 0 || _promptActionPointerReleaseDebt.Count != 0;

    private bool IsCurrentPickerOverwritePromptAction(Control? control, string? expectedIdentity, out string? promptIdentity)
    {
        promptIdentity = null;
        if (control is not Button action || expectedIdentity is null || Owner is not { } owner ||
            !owner.TryGetOwnerModalTestingChild(out UiWindow currentChild, out OwnerModalTestingRole role, out long revision) ||
            !ReferenceEquals(currentChild, this) || role != OwnerModalTestingRole.FilePicker ||
            !TryResolveFilePickerOverwriteAction(action.Caption, expectedIdentity: null,
                out Button? resolved, out promptIdentity) || !ReferenceEquals(resolved, action)) return false;
        string identity = $"{revision:X}:p:{promptIdentity}";
        return string.Equals(identity, expectedIdentity, StringComparison.Ordinal);
    }

    private bool CanAdmitTextEditorScrollContinuation(TextEditor editor, ControlCoordinator coordinator,
        UiNativeInputFacts facts, bool surfaceVisible, TestingTextEditorScrollContinuation target)
    {
        if (_state != UiWindowState.Open || !surfaceVisible || _checkingClose || _interactionsStopped ||
            _nativeClosing is not null || IsOwnerModalInputBlocked || facts.NativeGestureActive ||
            HasWindowInputOverlayPriority || IsPromptInputBlocked || _promptPointerReleaseDebt.Count != 0 ||
            _promptActionPointerReleaseDebt.Count != 0 || _dragDrop?.HasInputOperation == true ||
            _toolTipAttempt is not null || _toolTipOverlay is not null || !coordinator.HasInputOwner ||
            !facts.HostAlive || !facts.Active || !facts.KeyboardFocused || !facts.NativeInputBlocked ||
            _native?.Target.Kind != UiNativeTargetKind.Win32 ||
            editor.AttachmentVersion != target.ElementAttachment ||
            coordinator.ContentRevision != target.ContentRevision || _interactionGeometryRevision != target.LayoutRevision ||
            !coordinator.TryGetEditorScrollGesture(editor, out long gestureId, out ScrollBarOrientation orientation,
                out bool dragging) || gestureId != target.GestureId || orientation.ToString() != target.Orientation || !dragging)
            return false;
        return true;
    }

    private bool CanAdmitTextEditorSelectionContinuation(TextEditor editor, ControlCoordinator coordinator,
        UiNativeInputFacts facts, bool surfaceVisible, TestingTextEditorSelectionContinuation target)
    {
        if (_state != UiWindowState.Open || !surfaceVisible || _checkingClose || _interactionsStopped ||
            _nativeClosing is not null || IsOwnerModalInputBlocked || facts.NativeGestureActive ||
            HasWindowInputOverlayPriority || IsPromptInputBlocked || IsDatePickerInputBlocked ||
            _promptPointerReleaseDebt.Count != 0 || _promptActionPointerReleaseDebt.Count != 0 ||
            _dragDrop?.HasInputOperation == true || _toolTipAttempt is not null || _toolTipOverlay is not null ||
            _dropDownActivationInProgress || _dropDownSession?.IsModal == true ||
            _menuSession?.IsModal == true || _menuBarSession?.IsModal == true || _datePickerSession?.IsOpen == true ||
            IsMenuBarModeActive || _pendingMenuBarOpen is not null || _menuKeyDebt is not null || _dropDownKeyReleaseDebt.Count != 0 ||
            !coordinator.TryGetTextEditorSelectionGesture(editor, target.GestureGeneration, out _) || !facts.HostAlive || !facts.Active ||
            !facts.KeyboardFocused || !facts.NativeInputBlocked || _native?.Target.Kind != UiNativeTargetKind.Win32 ||
            TestingIdentity(editor) != target.ElementIdentity || editor.AttachmentVersion != target.ElementAttachment ||
            coordinator.ContentRevision != target.ContentRevision ||
            _interactionGeometryRevision != target.LayoutRevision)
            return false;
        return true;
    }

    private static long TestingIdentity(UiElement element) => TestingControlIdentities.GetValue(element,
        _ => new TestingControlIdentity(Interlocked.Increment(ref _nextTestingControlIdentity))).Value;

    private static TestingTextEditorInputFocusState? CaptureTransientTextEditorInputFocus(string id,
        ControlCoordinator coordinator)
    {
        ControlCoordinator.MenuInputState focus = coordinator.CaptureMenuInputState();
        if (focus.Focus is not TextEditor editor || editor.IsDisposed || editor.IsDetaching || !editor.IsAttached ||
            !string.Equals(editor.Id, id, StringComparison.Ordinal) || focus.FocusAttachment != editor.AttachmentVersion)
            return null;
        return new TestingTextEditorInputFocusState(TestingIdentity(editor), editor.AttachmentVersion,
            focus.FocusRevision, focus.KeyboardFocused, editor.IsReadOnly);
    }

    private static TestingTextEditorInputFocusState CaptureTextEditorInputFocus(TextEditor editor,
        ControlCoordinator coordinator)
    {
        ControlCoordinator.MenuInputState focus = coordinator.CaptureMenuInputState();
        long identity = TestingIdentity(editor);
        long attachment = editor.AttachmentVersion;
        return new TestingTextEditorInputFocusState(identity, attachment, focus.FocusRevision,
            focus.KeyboardFocused && ReferenceEquals(focus.Focus, editor) && focus.FocusAttachment == attachment,
            editor.IsReadOnly);
    }

    private bool CanAdmitTestingComboBoxPopup(DropDownListSession session, ControlCoordinator coordinator,
        UiNativeInputFacts facts, bool surfaceVisible) => ReferenceEquals(_dropDownSession, session) && session.IsOpen &&
        _state == UiWindowState.Open && surfaceVisible && !_checkingClose && !_interactionsStopped && _nativeClosing is null &&
        !_dropDownActivationInProgress && !IsOwnerModalInputBlocked && !IsPromptInputBlocked && !IsDatePickerInputBlocked &&
        _menuSession?.IsModal != true && _menuBarSession?.IsModal != true && _datePickerSession?.IsOpen != true &&
        !IsMenuBarModeActive && _pendingMenuBarOpen is null && _menuKeyDebt is null && _dropDownKeyReleaseDebt.Count == 0 &&
        _dragDrop?.HasInputOperation != true && !coordinator.HasInputOwner && _toolTipAttempt is null && _toolTipOverlay is null &&
        !session.HasTestingPointerOwner && !session.HasConsumedReleases &&
        _promptPointerReleaseDebt.Count == 0 && _promptActionPointerReleaseDebt.Count == 0 &&
        facts.HostAlive && facts.Active && facts.KeyboardFocused && !facts.NativeGestureActive && !facts.NativeInputBlocked;

    private bool CanAdmitTestingComboBoxDisclosure(ControlCoordinator coordinator, UiNativeInputFacts facts,
        bool surfaceVisible) => _state == UiWindowState.Open && surfaceVisible && !_checkingClose && !_interactionsStopped &&
        _nativeClosing is null && !_dropDownActivationInProgress && !IsOwnerModalInputBlocked && !IsPromptInputBlocked &&
        !IsDatePickerInputBlocked && _dropDownSession?.IsModal != true && _dropDownSession?.HasConsumedReleases != true &&
        _menuSession?.IsModal != true && _menuBarSession?.IsModal != true && _datePickerSession?.IsOpen != true &&
        !IsMenuBarModeActive && _pendingMenuBarOpen is null && _menuKeyDebt is null && _dropDownKeyReleaseDebt.Count == 0 &&
        _dragDrop?.HasInputOperation != true && !coordinator.HasInputOwner && _toolTipAttempt is null && _toolTipOverlay is null &&
        _promptPointerReleaseDebt.Count == 0 && _promptActionPointerReleaseDebt.Count == 0 &&
        facts.HostAlive && facts.Active && !facts.NativeGestureActive && !facts.NativeInputBlocked;

    private bool CanAdmitTestingMenuEscape(ControlCoordinator coordinator, UiNativeInputFacts facts, bool surfaceVisible,
        ContextMenuSession activeSession, bool allowOpenSubmenu = false) =>
        (ReferenceEquals(activeSession, _menuBarSession) ? _menuSession?.IsModal != true : _menuBarSession?.IsModal != true) &&
        _state == UiWindowState.Open && !_checkingClose && !_interactionsStopped && _nativeClosing is null &&
        !_dropDownActivationInProgress && !IsOwnerModalInputBlocked && !IsPromptInputBlocked && !IsDatePickerInputBlocked &&
        _dropDownSession?.IsModal != true && _dropDownSession?.HasConsumedReleases != true &&
        _menuSession?.HasConsumedReleases != true && _menuBarSession?.HasConsumedReleases != true &&
        _menuKeyDebt is null && _pendingMenuBarOpen is null && _dropDownKeyReleaseDebt.Count == 0 && !IsMenuBarModeActive &&
        _dragDrop?.HasInputOperation != true && !coordinator.HasInputOwner &&
        _toolTipAttempt is null && _toolTipOverlay is null &&
        _promptPointerReleaseDebt.Count == 0 && _promptActionPointerReleaseDebt.Count == 0 &&
        surfaceVisible && facts.HostAlive && facts.Active && facts.KeyboardFocused && !facts.NativeGestureActive &&
        !facts.NativeInputBlocked && (allowOpenSubmenu || !activeSession.HasOpenSubmenu);

    private static (double X, double Y)? FindTestHit(ControlCoordinator coordinator, Control control,
        LogicalBounds clipped, TestingRequest request)
    {
        bool Hits(double x, double y) => clipped.Contains(x, y) &&
            coordinator.TryGetActualHitPlacement(x, y, out Control? hit, out _, out _, out _,
                completedLayoutOnly: true) && ReferenceEquals(control, hit);

        if (request.X is double requestedX && request.Y is double requestedY)
            return Hits(requestedX, requestedY) ? (requestedX, requestedY) : null;

        foreach (double fy in TestingHitFractions)
        {
            double y = clipped.Y + clipped.Height * fy;
            foreach (double fx in TestingHitFractions)
            {
                double x = clipped.X + clipped.Width * fx;
                if (Hits(x, y)) return (x, y);
            }
        }
        return null;
    }

    private static bool IsVisibleForTesting(UiElement element)
    {
        if (!ControlCoordinator.IsVisible(element)) return false;
        for (UiElement? ancestor = element; ancestor is not null; ancestor = ancestor.Parent)
            if (ancestor.TryGetEffectiveStyle(LayoutProperties.Display, out var display) && display.Value == LayoutDisplay.None)
                return false;
        return true;
    }

    private static TestingControlValue? GetTestingControlValue(UiElement element) => element switch
    {
        Slider slider => new TestingControlValue("Slider", Value: slider.Value,
            Minimum: slider.Minimum, Maximum: slider.Maximum),
        ProgressBar progress => new TestingControlValue("ProgressBar", Value: progress.Value,
            Minimum: 0, Maximum: 100),
        NumericUpDown numeric => new TestingControlValue("NumericUpDown", EditorFocused: numeric.Editor.IsFocused,
            DecimalValue: numeric.Value,
            DecimalMinimum: numeric.Minimum, DecimalMaximum: numeric.Maximum, Increment: numeric.Increment),
        DomainUpDown domain => TestingDomainUpDownValue(domain),
        ComboBox combo => TestingComboBoxValue(combo),
        CheckBox checkBox => new TestingControlValue("CheckBox", IsChecked: checkBox.IsChecked)
        {
            IsIndeterminate = checkBox.CheckState == CheckBoxCheckState.Indeterminate
        },
        RadioButton radioButton => new TestingControlValue("RadioButton", IsChecked: radioButton.IsChecked),
        ToggleButton toggleButton => new TestingControlValue("ToggleButton", IsChecked: toggleButton.IsChecked),
        _ => null
    };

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

    private TestingSliderActionAdmission GetTestingSliderAction(TestingSliderActionTarget target,
        UiElement element, long identity, long attachment, bool enabled, bool visible, bool inputBlocked,
        LogicalBounds? bounds, LogicalBounds? clippedBounds, ControlCoordinator coordinator,
        UiNativeInputFacts facts, bool surfaceVisible)
    {
        if (element is not Slider slider)
            return new TestingSliderActionAdmission("unsupported", false, identity, attachment,
                target.CurrentValue, target.TargetValue, Detail: "Selected drag input supports Slider only.");
        if (target.Identity != identity || target.Attachment != attachment ||
            !target.ContinueCapture && target.CurrentValue != slider.Value)
            return new TestingSliderActionAdmission("stale", false, identity, attachment,
                target.CurrentValue, target.TargetValue, Detail: "The selected Slider identity, attachment or current value changed.");
        if (target.TargetValue < slider.Minimum || target.TargetValue > slider.Maximum)
            return new TestingSliderActionAdmission("invalid", false, identity, attachment,
                target.CurrentValue, target.TargetValue, Detail: "The target value is outside the current Slider range.");
        if (!target.ContinueCapture && target.TargetValue == slider.Value)
            return new TestingSliderActionAdmission("no-op", false, identity, attachment,
                target.CurrentValue, target.TargetValue, Detail: "The target is already the current Slider value.");
        if (!enabled || !visible || !coordinator.TryGetSliderTestingContentBounds(slider, attachment, out LogicalBounds content,
                out LogicalBounds contentClip) || contentClip.Width <= 0 || contentClip.Height <= 0)
            return new TestingSliderActionAdmission("blocked", false, identity, attachment,
                target.CurrentValue, target.TargetValue, Detail: "The Slider is disabled, hidden, clipped or has no committed content bounds.");

        if (target.ContinueCapture)
        {
            if (!facts.NativeInputBlocked)
                return new TestingSliderActionAdmission(target.ExpectedCaptureGeneration is null ? "not-ready" : "stale",
                    false, identity, attachment, target.CurrentValue, target.TargetValue,
                    Detail: target.ExpectedCaptureGeneration is null
                        ? "The native window capture has not reached the Slider owner yet."
                        : "The native window capture ended before the admitted Slider move completed.");
            if (!coordinator.HasSliderMouseInteraction)
            {
                if (target.ExpectedCaptureGeneration is null && !coordinator.HasInputOwner)
                    return new TestingSliderActionAdmission("not-ready", false, identity, attachment,
                        target.CurrentValue, target.TargetValue, Detail: "The native down event has not reached the control coordinator yet.");
                return new TestingSliderActionAdmission("stale", false, identity, attachment,
                    target.CurrentValue, target.TargetValue, Detail: "The native capture is no longer owned by a Slider interaction.");
            }
            if (!CanAdmitSliderCaptureContinuation(coordinator, facts, surfaceVisible) ||
                !coordinator.TryGetCurrentSliderCapture(slider, attachment, out double captureX, out double captureY,
                    out long captureGeneration) ||
                target.ExpectedCaptureX is not { } expectedCaptureX || target.ExpectedCaptureY is not { } expectedCaptureY ||
                target.ExpectedCaptureGeneration is { } expectedGeneration && captureGeneration != expectedGeneration)
                return new TestingSliderActionAdmission("stale", false, identity, attachment,
                    target.CurrentValue, target.TargetValue, Detail: "The exact Slider no longer owns the expected native capture point.");

            bool atExpected = Math.Abs(captureX - expectedCaptureX) <= 1e-6 && Math.Abs(captureY - expectedCaptureY) <= 1e-6;
            if (!atExpected)
            {
                bool stillAtPrevious = target.ExpectedCaptureGeneration is not null &&
                    target.PreviousCaptureX is { } previousX && target.PreviousCaptureY is { } previousY &&
                    Math.Abs(captureX - previousX) <= 1e-6 && Math.Abs(captureY - previousY) <= 1e-6;
                if (stillAtPrevious)
                    return new TestingSliderActionAdmission("not-ready", false, identity, attachment,
                        slider.Value, target.TargetValue, Detail: "The captured pointer move is still pending.")
                    { CaptureActive = true, CaptureX = captureX, CaptureY = captureY, CaptureGeneration = captureGeneration };
                return new TestingSliderActionAdmission("stale", false, identity, attachment,
                    target.CurrentValue, target.TargetValue, Detail: "The captured pointer moved to an unexpected point.");
            }

            if (!TryGetSliderTargetCoordinates(target, slider, content, out double destinationX, out double destinationY) ||
                target.ExpectedGrabOffset is not { } expectedGrabOffset || expectedGrabOffset < 0 || expectedGrabOffset > slider.EffectiveThumbSize ||
                slider.ValueFromPoint(destinationX - expectedGrabOffset + slider.EffectiveThumbSize / 2, content) != target.TargetValue ||
                FindTestHit(coordinator, slider, content.Intersect(contentClip),
                    new TestingRequest(null, destinationX, destinationY)) is null)
                return new TestingSliderActionAdmission("blocked", false, identity, attachment,
                    target.CurrentValue, target.TargetValue, Detail: "The realised Slider destination is no longer admitted by the live hit test.");
            return new TestingSliderActionAdmission("captured", true, identity, attachment,
                slider.Value, target.TargetValue, EndX: destinationX, EndY: destinationY)
            { CaptureActive = true, CaptureX = captureX, CaptureY = captureY,
                CaptureGeneration = captureGeneration, GrabOffset = target.ExpectedGrabOffset };
        }

        if (inputBlocked || target.ExpectedCaptureX.HasValue || target.ExpectedCaptureY.HasValue)
            return new TestingSliderActionAdmission("blocked", false, identity, attachment,
                target.CurrentValue, target.TargetValue, Detail: "A fresh Slider drag cannot start while input is owned or capture coordinates were supplied.");

        double thumbSize = slider.EffectiveThumbSize;
        double travel = content.Width - thumbSize;
        long range = (long)slider.Maximum - slider.Minimum;
        if (!double.IsFinite(travel) || travel <= 0 || range <= 0 || content.Height <= 0)
            return new TestingSliderActionAdmission("blocked", false, identity, attachment,
                target.CurrentValue, target.TargetValue, Detail: "The Slider has no usable thumb track.");
        double startNormal = ((long)slider.Value - slider.Minimum) / (double)range;
        double endNormal = ((long)target.TargetValue - slider.Minimum) / (double)range;
        double thumbLeft = content.X + travel * startNormal;
        double thumbTop = content.Y + Math.Max(0, (content.Height - thumbSize) / 2);
        double startX = target.ExpectedStartX ?? thumbLeft + thumbSize / 2;
        double hitY = target.ExpectedStartY ?? thumbTop + Math.Min(thumbSize, content.Height) / 2;
        double endX = target.ExpectedEndX ?? content.X + thumbSize / 2 + travel * endNormal;
        double endY = target.ExpectedEndY ?? content.Y + content.Height / 2;
        bool startOnThumb = startX >= thumbLeft && startX <= thumbLeft + thumbSize &&
            hitY >= thumbTop && hitY <= thumbTop + Math.Min(thumbSize, content.Height);
        double grabOffset = startX - thumbLeft;
        double valueX = endX - grabOffset + thumbSize / 2;
        bool reachableValue = slider.ValueFromPoint(valueX, content) == target.TargetValue;
        bool startHit = startOnThumb && FindTestHit(coordinator, slider, content.Intersect(contentClip),
            new TestingRequest(null, startX, hitY)) is not null;
        bool endHit = FindTestHit(coordinator, slider, content.Intersect(contentClip),
            new TestingRequest(null, endX, endY)) is not null;
        return startHit && endHit && reachableValue
            ? new TestingSliderActionAdmission("ok", true, identity, attachment,
                target.CurrentValue, target.TargetValue, startX, hitY, endX, endY)
            { GrabOffset = grabOffset }
            : new TestingSliderActionAdmission("blocked", false, identity, attachment,
                target.CurrentValue, target.TargetValue,
                Detail: "The realised thumb or target point is not admitted, or it cannot produce the requested integer value.");
    }

    private TestingSplitContainerState? GetTestingSplitContainerState(SplitContainer split,
        ControlCoordinator coordinator)
    {
        if (!TryGetTestingSplitObservation(split, coordinator, out SplitContainer.TestingObservation observation)) return null;
        static TestingBounds ToBounds(LogicalBounds value) => new(value.X, value.Y, value.Width, value.Height);
        return new TestingSplitContainerState(split.Orientation == SplitOrientation.LeftRight ? "left-right" : "top-bottom",
            TestingControlIdentities.GetValue(split.Divider,
                _ => new TestingControlIdentity(Interlocked.Increment(ref _nextTestingControlIdentity))).Value,
            split.Divider.AttachmentVersion,
            TestingControlIdentities.GetValue(split.FirstPane,
                _ => new TestingControlIdentity(Interlocked.Increment(ref _nextTestingControlIdentity))).Value,
            split.FirstPane.AttachmentVersion,
            TestingControlIdentities.GetValue(split.SecondPane,
                _ => new TestingControlIdentity(Interlocked.Increment(ref _nextTestingControlIdentity))).Value,
            split.SecondPane.AttachmentVersion,
            ToBounds(observation.ContainerBounds), ToBounds(observation.ContainerClip),
            ToBounds(observation.DividerBounds), ToBounds(observation.DividerClip),
            observation.FirstSize, observation.SecondSize, split.PreferredFirstSize, split.FirstPaneMinimum,
            split.SecondPaneMinimum, split.DividerThickness, observation.CaptureActive, observation.OperationIdentity,
            observation.PointerX, observation.PointerY);
    }

    private static bool TryGetTestingSplitObservation(SplitContainer split, ControlCoordinator coordinator,
        out SplitContainer.TestingObservation observation)
    {
        observation = default;
        if (!coordinator.TryGetCompletedOwnerLayout(split, split.Divider, out BlockLayoutResult layout)) return false;
        (LogicalBounds viewport, bool hasHostViewport, _, double pointerX, double pointerY) = coordinator.TestingPointerRouteState;
        bool active = coordinator.TryGetActivePhysicalPointerOperation(split, split.Divider, out object? token);
        return split.TryGetTestingObservation(layout, hasHostViewport ? viewport : null, active ? split : null, token,
            (ControlCoordinator.InputOwner)coordinator.CurrentInputOwner, pointerX, pointerY,
            coordinator, out observation);
    }

    private TestingSplitDividerAdmission GetTestingSplitDividerAction(TestingSplitDividerTarget target,
        UiElement element, long identity, long attachment, bool enabled, bool visible, bool inputBlocked,
        ControlCoordinator coordinator, UiNativeInputFacts facts, bool surfaceVisible)
    {
        TestingSplitDividerAdmission Refused(string status, string detail) => new(status, false,
            identity, attachment, target.Orientation, target.CurrentFirstSize, target.TargetFirstSize,
            null, null, Detail: detail);
        if (element is not SplitContainer split)
            return Refused("unsupported", "Scoped divider input supports SplitContainer only.");
        if (target.Identity != identity || target.Attachment != attachment || split.AttachmentVersion != attachment ||
            target.Orientation != (split.Orientation == SplitOrientation.LeftRight ? "left-right" : "top-bottom"))
            return Refused("stale", "The selected SplitContainer identity, attachment or orientation changed.");
        if (!enabled || !visible || !split.CanResize)
            return Refused("blocked", "The SplitContainer is disabled or hidden.");
        if (!TryGetTestingSplitObservation(split, coordinator, out SplitContainer.TestingObservation observation))
            return Refused("not-ready", "The SplitContainer has no current committed divider geometry.");
        LogicalBounds containerClip = observation.ContainerClip;
        LogicalBounds dividerBounds = observation.DividerBounds;
        LogicalBounds dividerClip = observation.DividerClip;
        double firstSize = observation.FirstSize, secondSize = observation.SecondSize;
        bool captureActive = observation.CaptureActive;
        long? captureOperation = observation.OperationIdentity;
        double? pointerX = observation.PointerX, pointerY = observation.PointerY;

        if (Math.Abs(firstSize - target.CurrentFirstSize) > 1e-6 &&
            !((target.ContinueCapture || target.ExpectRelease) && Math.Abs(firstSize - target.TargetFirstSize) <= 1e-6))
            return Refused("stale", "The committed first-pane size changed from the expected operation state.");
        TestingSplitContainerState? exactSplit = GetTestingSplitContainerState(split, coordinator);
        if (exactSplit is null || exactSplit.DividerIdentity != target.DividerIdentity ||
            exactSplit.DividerAttachment != target.DividerAttachment ||
            exactSplit.FirstPaneIdentity != target.FirstPaneIdentity || exactSplit.FirstPaneAttachment != target.FirstPaneAttachment ||
            exactSplit.SecondPaneIdentity != target.SecondPaneIdentity || exactSplit.SecondPaneAttachment != target.SecondPaneAttachment)
            return Refused("stale", "The exact SplitContainer divider or pane identity changed.");
        if (target.ExpectRelease)
        {
            bool released = target.ExpectedOperationIdentity is { } releasedIdentity && releasedIdentity > 0 &&
                split.LastReleasedPointerOperationIdentity == releasedIdentity && !coordinator.HasInputOwner &&
                !captureActive && Math.Abs(firstSize - target.TargetFirstSize) <= 1e-6;
            return released
                ? new TestingSplitDividerAdmission("released", true, identity, attachment, target.Orientation,
                    firstSize, target.TargetFirstSize, null, null,
                    CurrentSecondSize: secondSize, OperationIdentity: target.ExpectedOperationIdentity)
                : Refused("not-ready", "The exact SplitContainer divider release is still pending.");
        }
        if (target.ContinueCapture)
        {
            if (!CanAdmitListViewResizeCapture(coordinator, facts, surfaceVisible) || !captureActive ||
                target.ExpectedOperationIdentity is { } expectedOperation && captureOperation != expectedOperation)
                return Refused(target.ExpectedOperationIdentity is null ? "not-ready" : "stale",
                    "The exact SplitContainer divider capture ended or another input owner took over.");
            double requestedX = Math.Abs((pointerX ?? double.NaN) - target.ExpectedEndX!.Value) <= 1e-6
                ? target.ExpectedEndX.Value : target.ExpectedStartX!.Value;
            double requestedY = Math.Abs((pointerY ?? double.NaN) - target.ExpectedEndY!.Value) <= 1e-6
                ? target.ExpectedEndY.Value : target.ExpectedStartY!.Value;
            if (Math.Abs((pointerX ?? double.NaN) - requestedX) > 1e-6 ||
                Math.Abs((pointerY ?? double.NaN) - requestedY) > 1e-6)
                return Refused("stale", "The active SplitContainer divider capture moved to an unexpected point.");
            return new TestingSplitDividerAdmission("captured", true, identity, attachment,
                target.Orientation, firstSize, target.TargetFirstSize,
                new(dividerBounds.X, dividerBounds.Y, dividerBounds.Width, dividerBounds.Height),
                new(dividerClip.X, dividerClip.Y, dividerClip.Width, dividerClip.Height),
                target.ExpectedStartX, target.ExpectedStartY, target.ExpectedEndX, target.ExpectedEndY,
                captureOperation, secondSize);
        }
        if (inputBlocked || !CanAdmitListViewResizeStart(coordinator, facts, surfaceVisible))
            return Refused("blocked", "Another native gesture, capture, modal or close blocker prevents a divider drag.");
        if (observation.PointerGeometry is not { } geometry)
            return Refused("blocked", "stage=preconditions");
        if (Math.Abs(geometry.UsedFirstSize - firstSize) > 1e-6 ||
            Math.Abs(geometry.UsedFirstSize - target.CurrentFirstSize) > 1e-6 ||
            target.TargetFirstSize < split.FirstPaneMinimum || target.TargetFirstSize > geometry.MaximumFirstSize ||
            Math.Abs(target.TargetFirstSize - geometry.UsedFirstSize) < 1e-6)
            return Refused("blocked", "stage=preconditions");

        LogicalBounds b = geometry.Divider;
        LogicalBounds visibleContainer = geometry.Container.Intersect(containerClip);
        LogicalBounds visibleDivider = b.Intersect(dividerClip);
        double left = visibleDivider.X, top = visibleDivider.Y;
        double right = visibleDivider.Right, bottom = visibleDivider.Bottom;
        double startX = target.ExpectedStartX ?? left + (right - left) / 2;
        double startY = target.ExpectedStartY ?? top + (bottom - top) / 2;
        bool horizontal = split.Orientation == SplitOrientation.LeftRight;
        double grabOffset = horizontal ? startX - b.X : startY - b.Y;
        double endX = target.ExpectedEndX ?? (horizontal ? geometry.Container.X + target.TargetFirstSize + grabOffset : startX);
        double endY = target.ExpectedEndY ?? (horizontal ? startY : geometry.Container.Y + target.TargetFirstSize + grabOffset);
        string stage = "coordinates";
        TestingSplitDividerAdmission RefusedPoint()
        {
            string detail = FormattableString.Invariant(
                $"stage={stage}; divider=({b.X:R},{b.Y:R},{b.Width:R},{b.Height:R}); clip=({visibleDivider.X:R},{visibleDivider.Y:R},{visibleDivider.Width:R},{visibleDivider.Height:R}); start=({startX:R},{startY:R}); end=({endX:R},{endY:R})");
            return Refused("blocked", detail);
        }
        if (!double.IsFinite(startX) || !double.IsFinite(startY) ||
            !double.IsFinite(endX) || !double.IsFinite(endY)) return RefusedPoint();
        stage = "visible-clip";
        if (visibleDivider.Width <= 0 || visibleDivider.Height <= 0) return RefusedPoint();
        stage = "start-hit";
        if (startX < left || startX >= right || startY < top || startY >= bottom ||
            !coordinator.TryGetActualHitPlacement(startX, startY,
                out Control? hit, out _, out _, out _, completedLayoutOnly: true) ||
            !ReferenceEquals(hit, split.Divider)) return RefusedPoint();
        stage = "destination-clip";
        if (endX < visibleContainer.X || endX >= visibleContainer.Right ||
            endY < visibleContainer.Y || endY >= visibleContainer.Bottom) return RefusedPoint();
        stage = "target";
        double actualTarget = split.PreferredAtPointerForTesting(geometry, endX, endY, grabOffset);
        if (!double.IsFinite(actualTarget) || Math.Abs(actualTarget - target.TargetFirstSize) > 1e-6)
            return RefusedPoint();
        return new TestingSplitDividerAdmission("ok", true, identity, attachment, target.Orientation,
            firstSize, target.TargetFirstSize,
            new(b.X, b.Y, b.Width, b.Height),
            new(visibleDivider.X, visibleDivider.Y, visibleDivider.Width, visibleDivider.Height),
            startX, startY, endX, endY, CurrentSecondSize: secondSize);
    }

    private TestingListViewResizeAdmission GetTestingListViewResizeAction(TestingListViewResizeTarget target,
        UiElement element, long identity, long attachment, bool enabled, bool visible, bool inputBlocked,
        ControlCoordinator coordinator, UiNativeInputFacts facts, bool surfaceVisible)
    {
        if (element is not ListView view)
            return new("unsupported", false, identity, attachment, target.ColumnIndex, target.ColumnCaption,
                target.StartWidth, target.NeighbourWidth, target.TargetWidth, null, null,
                Detail: "Scoped divider input supports ListView only.");
        if (target.Identity != identity || target.Attachment != attachment || view.AttachmentVersion != attachment)
            return new("stale", false, identity, attachment, target.ColumnIndex, target.ColumnCaption,
                target.StartWidth, target.NeighbourWidth, target.TargetWidth, null, null,
                Detail: "The selected ListView identity or attachment changed.");
        if (view.Columns.Count != 2 || target.ColumnIndex != 0 || view.Columns[0].Caption != target.ColumnCaption ||
            view.ColumnWidths.Widths.Count != 2 ||
            !target.ContinueCapture && !target.ExpectRelease &&
                (view.ColumnWidths.Widths[0] != target.StartWidth || view.ColumnWidths.Widths[1] != target.NeighbourWidth))
            return new("stale", false, identity, attachment, target.ColumnIndex, target.ColumnCaption,
                target.StartWidth, target.NeighbourWidth, target.TargetWidth, null, null,
                Detail: "The expected first-column identity or initial two-column widths changed.");
        if (!enabled || !visible)
            return new("blocked", false, identity, attachment, target.ColumnIndex, target.ColumnCaption,
                target.StartWidth, target.NeighbourWidth, target.TargetWidth, null, null,
                Detail: "The ListView is disabled or hidden.");

        if (target.ExpectRelease)
        {
            bool released = view.IsTestingResizeReleased(coordinator, attachment,
                target.ExpectedOperationIdentity!.Value) && view.Columns.Count == 2 && target.ColumnIndex == 0 &&
                view.Columns[0].Caption == target.ColumnCaption && view.ColumnWidths.Widths.Count == 2 &&
                view.ColumnWidths.Widths[0] == target.TargetWidth &&
                view.ColumnWidths.Widths[1] == target.NeighbourWidth;
            if (!released)
            {
                if (facts.NativeInputBlocked)
                    return new("not-ready", false, identity, attachment, target.ColumnIndex, target.ColumnCaption,
                        target.StartWidth, target.NeighbourWidth, target.TargetWidth, null, null,
                        CurrentWidth: view.ColumnWidths.Widths[0], CurrentNeighbourWidth: view.ColumnWidths.Widths[1],
                        OperationIdentity: target.ExpectedOperationIdentity, Detail: "The ListView divider release is still pending.");
                return new("stale", false, identity, attachment, target.ColumnIndex, target.ColumnCaption,
                    target.StartWidth, target.NeighbourWidth, target.TargetWidth, null, null,
                    CurrentWidth: view.ColumnWidths.Widths[0], CurrentNeighbourWidth: view.ColumnWidths.Widths[1],
                    Detail: "The exact ListView resize operation did not finish at the requested width.");
            }
            return new("released", true, identity, attachment, target.ColumnIndex, target.ColumnCaption,
                target.StartWidth, target.NeighbourWidth, target.TargetWidth, null, null,
                CurrentWidth: view.ColumnWidths.Widths[0], CurrentNeighbourWidth: view.ColumnWidths.Widths[1],
                OperationIdentity: target.ExpectedOperationIdentity);
        }

        if (target.ContinueCapture)
        {
            if (!facts.NativeInputBlocked || !CanAdmitListViewResizeCapture(coordinator, facts, surfaceVisible))
                return new(target.ExpectedOperationIdentity is null ? "not-ready" : "stale", false,
                    identity, attachment, target.ColumnIndex, target.ColumnCaption, target.StartWidth,
                    target.NeighbourWidth, target.TargetWidth, null, null,
                    Detail: target.ExpectedOperationIdentity is null
                        ? "The native divider down has not reached the ListView coordinator yet."
                        : "The native ListView resize capture ended or another input owner took over.");
            if (!view.TryGetTestingResizeCapture(coordinator, target.ExpectedOperationIdentity,
                out long operationIdentity, out double pointerX, out double capturedStartX,
                out int capturedColumn, out ListViewColumnWidths startWidths, out ListViewColumnWidths currentWidths) ||
                view.Columns.Count != 2 || target.ColumnIndex != 0 || view.Columns[0].Caption != target.ColumnCaption ||
                capturedColumn != target.ColumnIndex ||
                startWidths.Widths.Count != 2 || startWidths.Widths[0] != target.StartWidth ||
                startWidths.Widths[1] != target.NeighbourWidth || capturedStartX != target.ExpectedStartX!.Value ||
                currentWidths.Widths.Count != 2)
                return new(target.ExpectedOperationIdentity is null ? "not-ready" : "stale", false,
                    identity, attachment, target.ColumnIndex, target.ColumnCaption, target.StartWidth,
                    target.NeighbourWidth, target.TargetWidth, null, null,
                    Detail: target.ExpectedOperationIdentity is null
                        ? "The ListView has not started the expected first-column resize operation yet."
                        : "The active ListView resize operation, divider or capture point changed.");
            double expectedPointerX = target.ExpectedEndX is { } requestedEndX &&
                Math.Abs(pointerX - requestedEndX) <= 1e-6 ? requestedEndX : target.ExpectedStartX.Value;
            double expectedWidth = expectedPointerX == target.ExpectedStartX.Value
                ? target.StartWidth : target.TargetWidth;
            if (target.ExpectTargetWidth && expectedPointerX == target.ExpectedStartX.Value &&
                currentWidths.Widths[0] == target.StartWidth && currentWidths.Widths[1] == target.NeighbourWidth)
                return new("not-ready", false, identity, attachment, target.ColumnIndex, target.ColumnCaption,
                    target.StartWidth, target.NeighbourWidth, target.TargetWidth, null, null,
                    CurrentWidth: currentWidths.Widths[0], CurrentNeighbourWidth: currentWidths.Widths[1],
                    OperationIdentity: operationIdentity,
                    Detail: "The admitted ListView resize operation has not reached its requested divider yet.");
            if (Math.Abs(pointerX - expectedPointerX) > 1e-6 || currentWidths.Widths[0] != expectedWidth ||
                currentWidths.Widths[1] != target.NeighbourWidth)
                return new("stale", false, identity, attachment, target.ColumnIndex, target.ColumnCaption,
                    target.StartWidth, target.NeighbourWidth, target.TargetWidth, null, null,
                    CurrentWidth: currentWidths.Widths[0], CurrentNeighbourWidth: currentWidths.Widths[1],
                    OperationIdentity: operationIdentity,
                    Detail: "The active ListView resize operation moved to an unexpected divider or changed another column.");
            return new("captured", true, identity, attachment, target.ColumnIndex, target.ColumnCaption,
                target.StartWidth, target.NeighbourWidth, target.TargetWidth, null, null,
                CurrentWidth: currentWidths.Widths[0], CurrentNeighbourWidth: currentWidths.Widths[1],
                OperationIdentity: operationIdentity);
        }

        if (inputBlocked || !CanAdmitListViewResizeStart(coordinator, facts, surfaceVisible))
            return new("blocked", false, identity, attachment, target.ColumnIndex, target.ColumnCaption,
                target.StartWidth, target.NeighbourWidth, target.TargetWidth, null, null,
                Detail: "Another native gesture, capture, modal or close blocker prevents a divider drag.");
        if (!view.TryGetTestingResizeSnapshot(coordinator,
            out ListView.TestingResizeGeometrySnapshot snapshot, out bool hasCompletedPlacement))
            return new("blocked", false, identity, attachment, target.ColumnIndex, target.ColumnCaption,
                target.StartWidth, target.NeighbourWidth, target.TargetWidth, null, null,
                Detail: "stage=preconditions");
        if (!hasCompletedPlacement)
            return new("blocked", false, identity, attachment, target.ColumnIndex, target.ColumnCaption,
                target.StartWidth, target.NeighbourWidth, target.TargetWidth, null, null,
                Detail: "stage=header-geometry");

        LogicalBounds headerBounds = snapshot.HeaderBounds;
        LogicalBounds drawingBounds = snapshot.DrawingBounds;
        LogicalBounds completedClip = snapshot.Clip;
        LogicalBounds clip = completedClip;
        LogicalBounds hostViewport = snapshot.HostViewport;
        bool hasHostViewport = snapshot.HasHostViewport;
        ListViewColumnWidths widths = snapshot.Widths;
        long revision = snapshot.Revision;
        long currentAttachment = snapshot.AttachmentVersion;
        double left = Math.Max(headerBounds.X, clip.X), top = Math.Max(headerBounds.Y, clip.Y);
        double right = Math.Min(headerBounds.Right, clip.Right), bottom = Math.Min(headerBounds.Bottom, clip.Bottom);
        if (hasHostViewport)
        {
            left = Math.Max(left, hostViewport.X); top = Math.Max(top, hostViewport.Y);
            right = Math.Min(right, hostViewport.Right); bottom = Math.Min(bottom, hostViewport.Bottom);
        }
        double divider = drawingBounds.X + target.StartWidth;
        double startX = target.ExpectedStartX ?? divider;
        double startY = target.ExpectedStartY ?? top + (bottom - top) / 2;
        double endX = target.ExpectedEndX ?? startX + target.TargetWidth - target.StartWidth;
        double endY = target.ExpectedEndY ?? startY;
        LogicalBounds visibleClip = new(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
        string stage = "coordinates";
        if (!double.IsFinite(divider) || !double.IsFinite(startX) || !double.IsFinite(startY) ||
            !double.IsFinite(endX) || !double.IsFinite(endY)) goto Refused;
        stage = "visible-clip";
        if (right <= left || bottom <= top) goto Refused;
        stage = "start-clip";
        if (startX < left || startX > right) goto Refused;
        stage = "end-clip";
        if (endX < left || endX >= right) goto Refused;
        stage = "start-clip";
        if (startY < top || startY >= bottom) goto Refused;
        stage = "end-clip";
        if (endY < top || endY >= bottom) goto Refused;
        stage = "start-divider";
        if (Math.Abs(startX - divider) > 4) goto Refused;
        if (Math.Abs((target.StartWidth + (endX - startX)) - target.TargetWidth) > 1e-6) goto Refused;
        if (widths.Widths.Count != 2 || widths.Widths[0] != target.StartWidth ||
            widths.Widths[1] != target.NeighbourWidth || currentAttachment != attachment || view.Revision != revision)
        {
            stage = "preconditions";
            goto Refused;
        }
        stage = "start-divider";
        if (!view.IsTestingResizeDivider(coordinator, target.ColumnIndex, startX, startY,
                snapshot)) goto Refused;
        stage = "start-hit";
        if (!view.IsTestingResizeHeaderHit(coordinator, snapshot, startX, startY)) goto Refused;
        stage = "end-hit";
        if (!view.IsTestingResizeHeaderHit(coordinator, snapshot, endX, endY)) goto Refused;
        return new("ok", true, identity, attachment, target.ColumnIndex, target.ColumnCaption,
            target.StartWidth, target.NeighbourWidth, target.TargetWidth,
            new(headerBounds.X, headerBounds.Y, headerBounds.Width, headerBounds.Height),
            new(visibleClip.X, visibleClip.Y, visibleClip.Width, visibleClip.Height), startX, startY, endX, endY,
            CurrentWidth: view.ColumnWidths.Widths[0], CurrentNeighbourWidth: view.ColumnWidths.Widths[1]);

    Refused:
        string rejectionDetail = FormattableString.Invariant(
            $"stage={stage}; header=({headerBounds.X:R},{headerBounds.Y:R},{headerBounds.Width:R},{headerBounds.Height:R}); clip=({visibleClip.X:R},{visibleClip.Y:R},{visibleClip.Width:R},{visibleClip.Height:R}); start=({startX:R},{startY:R}); end=({endX:R},{endY:R})");
        return new("blocked", false, identity, attachment, target.ColumnIndex, target.ColumnCaption,
            target.StartWidth, target.NeighbourWidth, target.TargetWidth, null, null, Detail: rejectionDetail);
    }

    private bool CanAdmitListViewResizeStart(ControlCoordinator coordinator, UiNativeInputFacts facts,
        bool surfaceVisible) => _state == UiWindowState.Open && surfaceVisible && !_checkingClose && !_interactionsStopped &&
        _nativeClosing is null && !IsOwnerModalInputBlocked && !HasWindowInputOverlayPriority && !IsPromptInputBlocked &&
        !IsDatePickerInputBlocked && _promptPointerReleaseDebt.Count == 0 && _promptActionPointerReleaseDebt.Count == 0 &&
        _dropDownSession?.IsModal != true && _menuSession?.IsModal != true && _menuBarSession?.IsModal != true &&
        _datePickerSession?.IsOpen != true && !IsMenuBarModeActive && _pendingMenuBarOpen is null && _menuKeyDebt is null &&
        _dropDownKeyReleaseDebt.Count == 0 && _dragDrop?.HasInputOperation != true &&
        _toolTipAttempt is null && _toolTipOverlay is null &&
        _native?.Target.Kind == UiNativeTargetKind.Win32 && facts.HostAlive && facts.Active && facts.KeyboardFocused &&
        !facts.NativeGestureActive && !facts.NativeInputBlocked && !coordinator.HasInputOwner;

    private bool CanAdmitListViewResizeCapture(ControlCoordinator coordinator, UiNativeInputFacts facts,
        bool surfaceVisible) => _state == UiWindowState.Open && surfaceVisible && !_checkingClose && !_interactionsStopped &&
        _nativeClosing is null && !IsOwnerModalInputBlocked && !HasWindowInputOverlayPriority && !IsPromptInputBlocked &&
        !IsDatePickerInputBlocked && _promptPointerReleaseDebt.Count == 0 && _promptActionPointerReleaseDebt.Count == 0 &&
        _dropDownSession?.IsModal != true && _menuSession?.IsModal != true && _menuBarSession?.IsModal != true &&
        _datePickerSession?.IsOpen != true && !IsMenuBarModeActive && _pendingMenuBarOpen is null && _menuKeyDebt is null &&
        _dropDownKeyReleaseDebt.Count == 0 && _dragDrop?.HasInputOperation != true &&
        _toolTipAttempt is null && _toolTipOverlay is null &&
        _native?.Target.Kind == UiNativeTargetKind.Win32 && facts.HostAlive && facts.Active && facts.KeyboardFocused &&
        !facts.NativeGestureActive && facts.NativeInputBlocked && coordinator.HasMouseInteraction;

    private bool CanAdmitSliderCaptureContinuation(ControlCoordinator coordinator, UiNativeInputFacts facts,
        bool surfaceVisible) => _state == UiWindowState.Open && surfaceVisible && !_checkingClose && !_interactionsStopped &&
        _nativeClosing is null && !IsOwnerModalInputBlocked && !HasWindowInputOverlayPriority && !IsPromptInputBlocked &&
        !IsDatePickerInputBlocked && _promptPointerReleaseDebt.Count == 0 && _promptActionPointerReleaseDebt.Count == 0 &&
        _dropDownSession?.IsModal != true && _menuSession?.IsModal != true && _menuBarSession?.IsModal != true &&
        _datePickerSession?.IsOpen != true && !IsMenuBarModeActive && _pendingMenuBarOpen is null && _menuKeyDebt is null &&
        _dropDownKeyReleaseDebt.Count == 0 && _dragDrop?.HasInputOperation != true &&
        _toolTipAttempt is null && _toolTipOverlay is null &&
        _native?.Target.Kind == UiNativeTargetKind.Win32 && facts.HostAlive && facts.Active && facts.KeyboardFocused &&
        !facts.NativeGestureActive && facts.NativeInputBlocked && coordinator.HasSliderMouseInteraction;

    private static bool TryGetSliderTargetCoordinates(TestingSliderActionTarget target, Slider slider,
        LogicalBounds content, out double x, out double y)
    {
        x = target.ExpectedEndX ?? 0;
        y = target.ExpectedEndY ?? 0;
        return target.Identity > 0 && target.Attachment == slider.AttachmentVersion &&
            target.TargetValue >= slider.Minimum && target.TargetValue <= slider.Maximum &&
            target.ExpectedEndX is { } requestedX && double.IsFinite(requestedX) &&
            target.ExpectedEndY is { } requestedY && double.IsFinite(requestedY);
    }

    private static string DescribeTestingScope(UiElement element) => GetTestingScope(element) ?? "the window root";

    private static bool IsCanonicalDate(string value) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out DateOnly parsed) &&
        parsed.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) == value;

    private TestingObservation ObserveWin32CaptionButton(TestingWindow window, int button,
        UiGeometrySnapshot geometry, IUiNativeWindow native, ControlCoordinator coordinator,
        UiNativeInputFacts facts, bool surfaceVisible, bool inputBlocked, TestingWaylandObservation? wayland)
    {
        if (window.Host != "Win32" || window.Frame != "Gubb-drawn" || native.Target.Kind != UiNativeTargetKind.Win32 ||
            geometry.Frame is not { } frame)
            return new TestingObservation("unsupported", window,
                Detail: "Exact caption button checks require the ordinary Win32 Gubb-drawn frame.")
                { Win32CaptionButtonProtocol = TestingProtocol.Win32CaptionButtonProtocolName, Wayland = wayland };
        if (frame.CaptionLayout != EffectiveCaptionLayout)
            return new TestingObservation("stale", window,
                Detail: "The presented caption layout is stale after a frame style change.")
                { Win32CaptionButtonProtocol = TestingProtocol.Win32CaptionButtonProtocolName, Wayland = wayland };
        if (!UiFrameChromeLayout.IsButtonPresent(button, frame.CaptionPolicy))
            return new TestingObservation("unsupported", window,
                Detail: "The requested caption button is not present under the current caption policy.")
                { Win32CaptionButtonProtocol = TestingProtocol.Win32CaptionButtonProtocolName, Wayland = wayland };
        if (_state != UiWindowState.Open || !surfaceVisible || inputBlocked || !facts.HostAlive || !facts.Active ||
            facts.NativeGestureActive || facts.NativeInputBlocked || coordinator.HasInputOwner || _checkingClose ||
            _interactionsStopped || _nativeClosing is not null)
            return new TestingObservation("blocked", window,
                Detail: "The exact ordinary Gubb-drawn window is not active and clear of input or close operations.")
                { Win32CaptionButtonProtocol = TestingProtocol.Win32CaptionButtonProtocolName, Wayland = wayland };

        double surfaceWidth = geometry.PixelWidth / geometry.Public.Scale;
        double surfaceHeight = geometry.PixelHeight / geometry.Public.Scale;
        double border = frame.Maximised ? 0 : frame.Border;
        FrameThemeTreatment treatment = frame.Palette?.Treatment ?? FrameThemeTreatment.Generic;
        LogicalBounds buttonBounds = UiFrameChromeLayout.ButtonBounds(button, surfaceWidth, border,
            frame.TitleHeight, frame.CaptionLayout);
        if (!double.IsFinite(surfaceWidth) || !double.IsFinite(surfaceHeight) || surfaceWidth <= 0 || surfaceHeight <= 0 ||
            !double.IsFinite(buttonBounds.X) || !double.IsFinite(buttonBounds.Y) ||
            !double.IsFinite(buttonBounds.Width) || !double.IsFinite(buttonBounds.Height) ||
            buttonBounds.Width <= 0 || buttonBounds.Height <= 0)
            return new TestingObservation("not-ready", window,
                Detail: "The committed caption button geometry is not positive and finite.")
                { Win32CaptionButtonProtocol = TestingProtocol.Win32CaptionButtonProtocolName, Wayland = wayland };

        int expectedHitCode = button switch { 1 => 8, 2 => 9, 3 => 20, _ => 0 };
        var state = new TestingWin32CaptionButtonState(button, expectedHitCode, (int)treatment,
            frame.Maximised, geometry.Public.Scale, surfaceWidth, surfaceHeight, border, frame.TitleHeight,
            buttonBounds.X, buttonBounds.Y, buttonBounds.Width, buttonBounds.Height, _interactionGeometryRevision,
            frame.CaptionLayout)
        {
            CaptionThemeSwitchProofArmed = button == 2 && _testingHost is not null &&
                _testingCaptionButtonPressed is not null && treatment == FrameThemeTreatment.WindowsXpBlue &&
                !frame.Maximised && frame.CaptionLayout == CaptionLayout.Ordinary
        };
        return new TestingObservation("ok", window)
        {
            Win32CaptionButton = state,
            Win32CaptionButtonProtocol = TestingProtocol.Win32CaptionButtonProtocolName,
            Wayland = wayland
        };
    }

    private static bool IsCurrentCalendarDateTarget(Calendar calendar, TestingCalendarDateTarget target,
        DateOnly targetMonth, DateOnly targetDate, ControlCoordinator coordinator, LogicalBounds viewport,
        double? x, double? y, out LogicalBounds bounds, out LogicalBounds visible, out bool hit)
    {
        bounds = default;
        visible = default;
        hit = false;
        if (calendar.TestingIdentity != target.OwnerIdentity || calendar.AttachmentVersion != target.OwnerAttachment ||
            !calendar.IsOwnerEligible || !IsVisibleForTesting(calendar) ||
            calendar.MappingRevision != target.MappingRevision || calendar.DisplayMonth != targetMonth ||
            targetDate.Year != targetMonth.Year || targetDate.Month != targetMonth.Month ||
            targetDate < calendar.MinimumDate || targetDate > calendar.MaximumDate ||
            !calendar.TryGetVisibleDay(targetDate, out Button? day) || day is not { IsEnabled: true, IsDisposed: false } ||
            !day.IsAttached || !calendar.IsPartAvailable(day) ||
            !coordinator.TryGetDisplayPlacement(day, out bounds, out LogicalBounds clip, completedLayoutOnly: true)) return false;
        visible = bounds.Intersect(clip).Intersect(viewport);
        if (visible.Width <= 0 || visible.Height <= 0) return false;
        if (x is null && y is null) return true;
        if (x is not { } hitX || y is not { } hitY || !visible.Contains(hitX, hitY) ||
            !coordinator.TryGetActualHitPlacement(hitX, hitY, out Control? actual, out _, out _, out _, completedLayoutOnly: true)) return false;
        hit = ReferenceEquals(actual, day);
        return hit;
    }

    private static string? GetTestingScope(UiElement element)
    {
        var scopes = new Stack<string>();
        for (UiElement? current = element; current is not null; current = current.Parent)
            if (current is UiInstance scope) scopes.Push(scope.Id ?? "(unnamed instance)");
        return scopes.Count == 0 ? null : string.Join("/", scopes);
    }
}
