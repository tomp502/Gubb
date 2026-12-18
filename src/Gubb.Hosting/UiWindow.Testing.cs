using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.UiPilot.Protocol;
using Gubb.Ui;
using System.Security.Cryptography;
using System.Runtime.InteropServices;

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
    private static int _testingHostRegistered;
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
    internal ControlCoordinator? TestingCoordinator => _coordinator;
    internal bool IsRetainedForTesting => _context.IsRetained;
    internal bool CanWaitForTestingPrompt => _state == UiWindowState.Open && !_context.IsRetained &&
        _geometry is not null && _coordinator is not null && _renderSession is not null && _content.Arrange is null &&
        !_interactionsStopped && _ownerModalReservation is null && _filePickerRequest is null && _nativeClosing is null;

    internal bool IsTestingDialogPartVisible(UiWindow child, Control control, bool requireFullyVisible = false)
    {
        VerifyOwnerThread();
        if (!ReferenceEquals(child.Owner, this)) return false;
        child.VerifyOwnerThread();
        if (control.IsDisposed || !control.IsAttached || !GubbTestHost.IsVisibleForTesting(control) ||
            child._geometry is not { } geometry || child._coordinator is not { } coordinator ||
            !coordinator.TryGetDisplayPlacement(control, out LogicalBounds bounds, out LogicalBounds clip,
                completedLayoutOnly: true, requireEnabled: false)) return false;
        LogicalBounds visible = bounds.Intersect(clip).Intersect(geometry.Public.ContentBounds);
        return visible.Width > 0 && visible.Height > 0 && (!requireFullyVisible || visible == bounds);
    }

    internal bool TryGetCurrentTestingFilePicker(UiWindow child, out UiFilePickerOptions? options,
        out UiFilePickerBrowser? browser)
    {
        VerifyOwnerThread();
        if (_filePickerRequest is { Started: true, IsTerminal: false, Browser: { } currentBrowser, Child: { } requestChild } request &&
            ReferenceEquals(requestChild, child) && currentBrowser.IsCurrentFor(child))
        {
            options = request.Options;
            browser = currentBrowser;
            return true;
        }
        options = null;
        browser = null;
        return false;
    }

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
        if (GubbTestHost.ValidateRequestFields(request) is { } requestError) return requestError;
        bool requestingDataGrid = request.DataGridProtocol is not null;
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
        bool promptActionCandidate = allowTestingPromptAction && _testingHost is { } testingHost &&
            surfaceVisible && !IsTestingInputBlocked(coordinator, facts, allowTestingPromptActionBlock: true) &&
            testingHost.IsCurrentPromptAction(this, resolvedDialogControl, resolvedDialogPartIdentity);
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
            if (HasPendingMenuBarOpen)
                return new TestingObservation("not-ready", window, Detail: "A menu-bar popup is being opened.")
                    { MenuProtocol = menuProtocol, Wayland = wayland };
            ContextMenuSession? session = null;
            Button? header = null;
            bool menuBar = false;
            if (_menuBarOpenSession is { } barSession && barSession.IsOpen)
            {
                session = barSession;
                header = barSession.Target as Button;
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
        string? targetFailure = GubbTestHost.FindTestingTarget(_content.Root, resolvedDialogControl,
            request.Id, token, out found, out string? targetDetail);
        if (targetFailure == "error") return new TestingObservation("error", window, Detail: targetDetail)
            { CalendarDateProtocol = request.CalendarDateProtocol == TestingProtocol.CalendarDateProtocolName
                ? TestingProtocol.CalendarDateProtocolName : null, Wayland = wayland };
        if (targetFailure == "ambiguous") return new TestingObservation("ambiguous", window, Detail: targetDetail)
            { TextEditorHighlightingProtocol = request.TextEditorHighlightingProtocol == TestingProtocol.TextEditorHighlightingProtocolName
                ? TestingProtocol.TextEditorHighlightingProtocolName : null,
                ControlStateProtocol = request.ControlStateProtocol == TestingProtocol.ControlStateProtocolName ? TestingProtocol.ControlStateProtocolName : null,
                CalendarDateProtocol = request.CalendarDateProtocol == TestingProtocol.CalendarDateProtocolName
                    ? TestingProtocol.CalendarDateProtocolName : null,
                TreeViewActionProtocol = request.TreeViewActionProtocol == TestingProtocol.TreeViewActionProtocolName
                    ? TestingProtocol.TreeViewActionProtocolName : null,
                Wayland = wayland };
        if (targetFailure == "missing") return new TestingObservation("missing", window)
            { ControlStateProtocol = request.ControlStateProtocol == TestingProtocol.ControlStateProtocolName ? TestingProtocol.ControlStateProtocolName : null,
                CalendarDateProtocol = request.CalendarDateProtocol == TestingProtocol.CalendarDateProtocolName
                    ? TestingProtocol.CalendarDateProtocolName : null,
                TreeViewActionProtocol = request.TreeViewActionProtocol == TestingProtocol.TreeViewActionProtocolName
                    ? TestingProtocol.TreeViewActionProtocolName : null,
                Wayland = wayland };
        if (found is null)
            return new TestingObservation("missing", window)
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
            var dateElement = new TestingElement(request.Id!, found.TestingControlKind, GubbTestHost.GetTestingScope(found),
                ControlEnabledState.IsEnabled(found), GubbTestHost.IsVisibleForTesting(found), found.IsFocused,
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
            bool stateVisible = GubbTestHost.IsVisibleForTesting(found);
            bool pointerCandidateEligible = false;
            if (coordinator.TryGetObservationPlacement(found, out LogicalBounds placed, out LogicalBounds stateClip))
            {
                stateBounds = placed;
                LogicalBounds visibleBounds = placed.Intersect(stateClip).Intersect(viewport);
                clippedBounds = visibleBounds;
                if (found is Control stateControl && stateEnabled && stateVisible && !inputBlocked &&
                    visibleBounds.Width > 0 && visibleBounds.Height > 0)
                    pointerCandidateEligible = GubbTestHost.FindTestHit(coordinator, stateControl, visibleBounds, request) is not null;
            }
            static TestingBounds ToBounds(LogicalBounds value) => new(value.X, value.Y, value.Width, value.Height);
            long identity = GubbTestHost.TestingIdentity(found);
            bool stateFocused = GubbTestHost.IsTestingElementFocused(found, coordinator);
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
                Value = GubbTestHost.GetTestingControlValue(found),
                SliderAction = request.SliderActionTarget is { } admittedSliderAction
                    ? GubbTestHost.GetTestingSliderAction(this, admittedSliderAction, found, identity, found.AttachmentVersion,
                        stateEnabled, stateVisible, inputBlocked, stateBounds, clippedBounds, coordinator,
                        facts, surfaceVisible)
                    : null,
                ListViewResizeAction = request.ListViewResizeTarget is { } listViewResizeTarget
                    ? GubbTestHost.GetTestingListViewResizeAction(this, listViewResizeTarget, found, identity, found.AttachmentVersion,
                        stateEnabled, stateVisible, inputBlocked, coordinator, facts, surfaceVisible)
                    : null,
                SplitContainer = splitState,
                SplitDividerAction = request.SplitDividerTarget is { } splitDividerTarget
                    ? GubbTestHost.GetTestingSplitDividerAction(this, splitDividerTarget, found, identity, found.AttachmentVersion,
                        stateEnabled, stateVisible, inputBlocked, coordinator, facts, surfaceVisible, splitObservation, splitState)
                    : null
            };
            var stateElement = new TestingElement(request.Id, found.TestingControlKind, GubbTestHost.GetTestingScope(found),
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
        bool visible = GubbTestHost.IsVisibleForTesting(found);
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
                GubbTestHost.FindTestHit(coordinator, control, clipped.Value, request) is { } hit)
                (hitX, hitY) = hit;
        }

        var observedElement = new TestingElement(request.Id, found.TestingControlKind,
            GubbTestHost.GetTestingScope(found), enabled, visible, GubbTestHost.IsTestingElementFocused(found, coordinator), text,
            !requestingTypedState && found is Label, hitX, hitY,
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
            return GubbTestHost.ObserveTestingTabAction(this, window, observedElement, found, request, coordinator, viewport,
                facts, surfaceVisible, inputBlocked, wayland);
        if (request.TreeViewActionProtocol is not null)
            return GubbTestHost.ObserveTestingTreeViewAction(this, window, observedElement, found, request, coordinator, viewport,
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
                !GubbTestHost.IsVisibleForTesting(combo.Arrow))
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
                    GubbTestHost.FindTestHit(coordinator, combo.Arrow, arrowVisible, request) is { } exactHit &&
                    exactHit.X == disclosureHitX && exactHit.Y == disclosureHitY;
                disclosureAdmission = new TestingComboBoxDisclosureAdmission(admitted,
                    admitted ? null : "The ComboBox disclosure, hit geometry, focus or input route changed before click.");
            }
            else if (!CanAdmitTestingComboBoxDisclosure(coordinator, facts, surfaceVisible) ||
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
            TextEditorScrollBarMetrics scrollBarMetrics = editor.ScrollBarMetrics;
            LogicalBounds viewportBounds = editor.GetTextBounds(editorBounds, scrollBarMetrics);
            LogicalBounds viewportClip = viewportBounds.Intersect(editorClip).Intersect(viewport);
            if (!double.IsFinite(viewportBounds.X) || !double.IsFinite(viewportBounds.Y) ||
                !double.IsFinite(viewportBounds.Width) || !double.IsFinite(viewportBounds.Height) ||
                viewportBounds.Width <= 0 || viewportBounds.Height <= 0 || viewportClip.Width <= 0 || viewportClip.Height <= 0)
                return new TestingObservation("not-ready", window, observedElement);
            LogicalBounds effectiveEditorClip = editorClip.Intersect(viewport);
            bool verticalVisible = editor.TryGetScrollBarGeometry(ScrollBarOrientation.Vertical,
                editorBounds, effectiveEditorClip, out TextEditor.ScrollBarGeometry verticalGeometry);
            bool horizontalVisible = editor.TryGetScrollBarGeometry(ScrollBarOrientation.Horizontal,
                editorBounds, effectiveEditorClip, out TextEditor.ScrollBarGeometry horizontalGeometry);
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
                    ElementIdentity = GubbTestHost.TestingIdentity(editor),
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
            return GubbTestHost.ObserveTabState(window, observedElement, request.Id, tabView, wayland);
        }
        if (requestingDataGrid)
        {
            if (found is not DataGrid dataGrid)
                return new TestingObservation("unsupported", window, observedElement,
                    Detail: $"Control '{request.Id}' has kind '{observedElement.Kind}'; DataGrid state observation supports DataGrid.")
                    { DataGridProtocol = TestingProtocol.DataGridProtocolName, Wayland = wayland };
            TestingObservation gridObservation = GubbTestHost.ObserveTestingDataGrid(window, observedElement, dataGrid,
                request, coordinator, viewport, window.Revision, inputBlocked, wayland);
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

    private static string? SupportedMenuProtocol(string? protocol) => protocol is TestingProtocol.MenuV1 or TestingProtocol.MenuV2
        ? protocol : protocol is null ? null : TestingProtocol.MenuV1;

    internal bool IsTestingInputBlocked(ControlCoordinator coordinator, UiNativeInputFacts facts,
        bool allowPickerPromptBlock = false, bool allowTestingPromptActionBlock = false) =>
        _checkingClose || _interactionsStopped || _nativeClosing is not null || IsOwnerModalInputBlocked || facts.NativeGestureActive ||
        facts.NativeInputBlocked || coordinator.HasInputOwner || HasWindowInputOverlayPriority ||
        IsPromptInputBlocked && !allowPickerPromptBlock && !allowTestingPromptActionBlock ||
        _promptPointerReleaseDebt.Count != 0 || _promptActionPointerReleaseDebt.Count != 0;

    internal bool CanAdmitTestingTabAction(TabView tabs, ControlCoordinator coordinator,
        UiNativeInputFacts facts, bool surfaceVisible, bool inputBlocked) =>
        tabs.IsEnabled && !tabs.IsDisposed && !tabs.IsDetaching && !tabs.IsPageMutationInProgress &&
        _state == UiWindowState.Open && surfaceVisible && !inputBlocked && !_checkingClose && !_interactionsStopped &&
        _nativeClosing is null && facts.HostAlive && facts.Active && !facts.NativeGestureActive && !facts.NativeInputBlocked &&
        !coordinator.HasInputOwner;

    internal bool CanAdmitTestingTreeViewAction(TreeView tree, ControlCoordinator coordinator,
        UiNativeInputFacts facts, bool surfaceVisible, bool inputBlocked) =>
        tree.IsEnabled && !tree.IsDisposed && !tree.IsDetaching && _state == UiWindowState.Open &&
        surfaceVisible && !inputBlocked && !_checkingClose && !_interactionsStopped && _nativeClosing is null &&
        facts.HostAlive && facts.Active && !facts.NativeGestureActive && !facts.NativeInputBlocked &&
        !coordinator.HasInputOwner;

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
            HasWindowInputOverlayPriority || IsPromptInputBlocked ||
            _promptPointerReleaseDebt.Count != 0 || _promptActionPointerReleaseDebt.Count != 0 ||
            _dragDrop?.HasInputOperation == true || _toolTipAttempt is not null || _toolTipOverlay is not null ||
            HasFocusOverlayBlocker || _dropDownKeyReleaseDebt.Count != 0 ||
            !coordinator.TryGetTextEditorSelectionGesture(editor, target.GestureGeneration, out _) || !facts.HostAlive || !facts.Active ||
            !facts.KeyboardFocused || !facts.NativeInputBlocked || _native?.Target.Kind != UiNativeTargetKind.Win32 ||
            GubbTestHost.TestingIdentity(editor) != target.ElementIdentity || editor.AttachmentVersion != target.ElementAttachment ||
            coordinator.ContentRevision != target.ContentRevision ||
            _interactionGeometryRevision != target.LayoutRevision)
            return false;
        return true;
    }

    private static TestingTextEditorInputFocusState? CaptureTransientTextEditorInputFocus(string id,
        ControlCoordinator coordinator)
    {
        ControlCoordinator.MenuInputState focus = coordinator.CaptureMenuInputState();
        if (focus.Focus is not TextEditor editor || editor.IsDisposed || editor.IsDetaching || !editor.IsAttached ||
            !string.Equals(editor.Id, id, StringComparison.Ordinal) || focus.FocusAttachment != editor.AttachmentVersion)
            return null;
        return new TestingTextEditorInputFocusState(GubbTestHost.TestingIdentity(editor), editor.AttachmentVersion,
            focus.FocusRevision, focus.KeyboardFocused, editor.IsReadOnly);
    }

    private static TestingTextEditorInputFocusState CaptureTextEditorInputFocus(TextEditor editor,
        ControlCoordinator coordinator)
    {
        ControlCoordinator.MenuInputState focus = coordinator.CaptureMenuInputState();
        long identity = GubbTestHost.TestingIdentity(editor);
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
        !IsMenuBarModeActive && !HasPendingMenuBarOpen && _menuKeyDebt is null && _dropDownKeyReleaseDebt.Count == 0 &&
        _dragDrop?.HasInputOperation != true && !coordinator.HasInputOwner && _toolTipAttempt is null && _toolTipOverlay is null &&
        !session.HasTestingPointerOwner && !session.HasConsumedReleases &&
        _promptPointerReleaseDebt.Count == 0 && _promptActionPointerReleaseDebt.Count == 0 &&
        facts.HostAlive && facts.Active && facts.KeyboardFocused && !facts.NativeGestureActive && !facts.NativeInputBlocked;

    private bool CanAdmitTestingComboBoxDisclosure(ControlCoordinator coordinator, UiNativeInputFacts facts,
        bool surfaceVisible) => _state == UiWindowState.Open && surfaceVisible && !_checkingClose && !_interactionsStopped &&
        _nativeClosing is null && !_dropDownActivationInProgress && !IsOwnerModalInputBlocked && !IsPromptInputBlocked &&
        !IsDatePickerInputBlocked && _dropDownSession?.IsModal != true && _dropDownSession?.HasConsumedReleases != true &&
        _menuSession?.IsModal != true && _menuBarSession?.IsModal != true && _datePickerSession?.IsOpen != true &&
        !IsMenuBarModeActive && !HasPendingMenuBarOpen && _menuKeyDebt is null && _dropDownKeyReleaseDebt.Count == 0 &&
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
        _menuKeyDebt is null && !HasPendingMenuBarOpen && _dropDownKeyReleaseDebt.Count == 0 && !IsMenuBarModeActive &&
        _dragDrop?.HasInputOperation != true && !coordinator.HasInputOwner &&
        _toolTipAttempt is null && _toolTipOverlay is null &&
        _promptPointerReleaseDebt.Count == 0 && _promptActionPointerReleaseDebt.Count == 0 &&
        surfaceVisible && facts.HostAlive && facts.Active && facts.KeyboardFocused && !facts.NativeGestureActive &&
        !facts.NativeInputBlocked && (allowOpenSubmenu || !activeSession.HasOpenSubmenu);

    private bool CanAdmitResizeInput(UiNativeInputFacts facts, bool surfaceVisible) =>
        _state == UiWindowState.Open && surfaceVisible && !_checkingClose && !_interactionsStopped &&
        _nativeClosing is null && !IsOwnerModalInputBlocked && !HasWindowInputOverlayPriority && !IsPromptInputBlocked &&
        !IsDatePickerInputBlocked && _promptPointerReleaseDebt.Count == 0 && _promptActionPointerReleaseDebt.Count == 0 &&
        _dropDownSession?.IsModal != true && _menuSession?.IsModal != true && _menuBarSession?.IsModal != true &&
        _datePickerSession?.IsOpen != true && !IsMenuBarModeActive && !HasPendingMenuBarOpen && _menuKeyDebt is null &&
        _dropDownKeyReleaseDebt.Count == 0 && _dragDrop?.HasInputOperation != true &&
        _toolTipAttempt is null && _toolTipOverlay is null &&
        _native?.Target.Kind == UiNativeTargetKind.Win32 && facts.HostAlive && facts.Active && facts.KeyboardFocused &&
        !facts.NativeGestureActive;

    internal bool CanAdmitListViewResizeStart(ControlCoordinator coordinator, UiNativeInputFacts facts,
        bool surfaceVisible) => CanAdmitResizeInput(facts, surfaceVisible) &&
        !facts.NativeInputBlocked && !coordinator.HasInputOwner;

    internal bool CanAdmitListViewResizeCapture(ControlCoordinator coordinator, UiNativeInputFacts facts,
        bool surfaceVisible) => CanAdmitResizeInput(facts, surfaceVisible) &&
        facts.NativeInputBlocked && coordinator.HasMouseInteraction;

    internal bool CanAdmitSliderCaptureContinuation(ControlCoordinator coordinator, UiNativeInputFacts facts,
        bool surfaceVisible) => CanAdmitResizeInput(facts, surfaceVisible) &&
        facts.NativeInputBlocked && coordinator.HasSliderMouseInteraction;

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
            CaptionThemeSwitchProofArmed = _testingHost is not null && _testingCaptionButtonPressed is not null
        };
        return new TestingObservation("ok", window)
        {
            Win32CaptionButton = state,
            Win32CaptionButtonProtocol = TestingProtocol.Win32CaptionButtonProtocolName,
            Wayland = wayland
        };
    }

}
