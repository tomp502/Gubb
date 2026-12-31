using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.UiPilot.Protocol;
using Gubb.Ui;

namespace Gubb.Hosting;

internal interface IUiTestingWaylandWindow
{
    void StartTestingObservation(string marker, CancellationToken token);
    TestingWaylandObservation? ObserveTestingWayland(long? afterInputSequence, bool includeKeyboard);
    uint? TestingSurfaceId { get; }
    long TestingInputSequence { get; }
    (double X, double Y)? TestingPointerContentPosition { get; }
    TestingWaylandInputBatch? ReadRecentTestingInputReceipts();
}

internal interface IUiTestingX11Window
{
    void StartTestingObservation(string marker, CancellationToken token);
    TestingX11Observation? ObserveTestingX11(long? afterInputSequence, bool includeKeyboard);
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
        var x11 = _native as IUiTestingX11Window;
        string? marker = wayland is null && x11 is null
            ? null
            : Environment.GetEnvironmentVariable(TestingProtocol.WindowMarkerEnvironment);
        if (marker is not null && (marker.Length != 32 ||
            marker.Any(character => character is not (>= '0' and <= '9' or >= 'a' and <= 'f')) ||
            marker == hello.Session || marker == hello.Secret))
            throw new ArgumentException("The Linux test window marker must be 32 lowercase hexadecimal characters distinct from the session and secret.");

        if (Interlocked.Exchange(ref _testingHostRegistered, 1) != 0)
            throw new InvalidOperationException("The application has already registered a Gubb test window.");

        var connection = new GubbTestHost.Connection(this, Posts);
        connection.Start(pipeName, hello, wayland, x11, marker);
        return _testingHost = connection;
    }

    internal string TestingWindowTitle => _title;
    internal UiNativeTarget? TestingNativeTarget => _native?.Target;
    internal uint? TestingWaylandSurfaceId => (_native as IUiTestingWaylandWindow)?.TestingSurfaceId;
    internal bool StartTestingCompanionObservation(string marker, CancellationToken token,
        UiNativeTargetKind expectedHostKind)
    {
        VerifyOwnerThread();
        if (_state != UiWindowState.Open || _native?.Target.Kind != expectedHostKind)
            return false;

        if (expectedHostKind == UiNativeTargetKind.Wayland)
        {
            if (_native is not IUiTestingWaylandWindow wayland || TestingWaylandSurfaceId is not null)
                return false;

            wayland.StartTestingObservation(marker, token);
            return true;
        }

        return expectedHostKind == UiNativeTargetKind.Win32;
    }

    internal TestingX11Observation? ReadCurrentTestingX11(TestingRequest request) =>
        (_native as IUiTestingX11Window)?.ObserveTestingX11(request.AfterInputSequence,
            request.X11KeyboardProtocol == TestingProtocol.X11KeyboardProtocolName);

    internal Task<TestingSurfacePixels> CaptureLinuxSurfacePixelsForTestingAsync(CancellationToken token)
    {
        VerifyOwnerThread();
        if (_state != UiWindowState.Open || _testingHost is null ||
            _native is not (IUiTestingX11Window or IUiTestingWaylandWindow) ||
            _native.Target.Kind is not (UiNativeTargetKind.X11 or UiNativeTargetKind.Wayland) ||
            _renderSession is null)
            throw new InvalidOperationException("Surface pixel capture requires an open authenticated Linux main window.");

        Task<TestingSurfacePixels> capture = _renderSession.CaptureSurfacePixelsAsync(token);
        _native.Invalidate();
        return capture;
    }
    internal long TestingInteractionGeometryRevision => _interactionGeometryRevision;
    internal bool IsRetainedForTesting => _context.IsRetained;
    internal bool CanWaitForTestingPrompt => _state == UiWindowState.Open && !_context.IsRetained &&
        _geometry is not null && _coordinator is not null && _renderSession is not null && _content.Arrange is null &&
        !_interactionsStopped && _ownerModalReservation is null && _filePickerRequest is null && _nativeClosing is null;

    internal bool IsTestingDialogPartVisible(UiWindow child, Control control, bool requireFullyVisible = false)
    {
        VerifyOwnerThread();
        if (!ReferenceEquals(child, this) && !ReferenceEquals(child.Owner, this)) return false;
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
                out long retiredRevision, out nint retiredHandle, out uint? retiredSurfaceId) ||
            role != retiredRole || revision != retiredRevision || retiredHandle == 0 && retiredSurfaceId is null)
            return;

        _testingHost.RecordDialogRetirement(child, role, revision, retiredHandle, retiredSurfaceId);
    }

    internal void CaptureTestingDialogReceipts(UiWindow child, OwnerModalTestingRole role, long revision,
        uint surfaceId, long inputSequence, TestingWaylandInputBatch receipts)
    {
        VerifyOwnerThread();
        if (_state != UiWindowState.Open || _context.IsRetained || _testingHost is null ||
            !TryGetOwnerModalTestingChild(out UiWindow reservedChild, out OwnerModalTestingRole currentRole,
                out long currentRevision) || !ReferenceEquals(reservedChild, child) || currentRole != role ||
            currentRevision != revision)
            return;

        _testingHost.CaptureDialogReceipts(child, role, revision, surfaceId, inputSequence, receipts);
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
        TestingObservation observation = request.AnchoredPopupRootIdentity is null
            ? ObserveForTestingCore(windowId, request, token, resolvedDialogControl,
                resolvedDialogPartIdentity, resolvedDialogPartSelected, allowPickerOverwritePromptAction,
                resolvedPromptActionId, allowTestingPromptAction, null)
            : ObserveAnchoredPopupForTesting(windowId, request, token);

        if (_native is IUiTestingX11Window &&
            observation.X11 is null)
            observation = observation with
            {
                X11 = ReadCurrentTestingX11(request)
            };

        if (request.LiveInspectionProtocol == TestingProtocol.LiveInspectionProtocolName &&
            observation.LiveInspectionProtocol is null)
            return observation with { LiveInspectionProtocol = TestingProtocol.LiveInspectionProtocolName };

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

        return request.ExactTargetProtocol == TestingProtocol.ExactTargetProtocolName &&
            observation.ExactTargetProtocol is null
            ? observation with
            {
                ExactTargetProtocol = TestingProtocol.ExactTargetProtocolName,
                ExactTarget = request.ExactTarget
            }
            : observation;
    }

    private TestingObservation ObserveAnchoredPopupForTesting(string windowId, TestingRequest request,
        CancellationToken token)
    {
        if (GubbTestHost.ValidateRequestFields(request) is { } requestError)
            return requestError;

        if (_state != UiWindowState.Open || _context.IsRetained)
            return new TestingObservation("closed");

        bool receiptOnlyRequest = request.AnchoredPopupRootIdentity is > 0 &&
            request.AfterInputSequence.HasValue && request.Id is null;

        if (_popupSession is not AnchoredPopupSession { IsOpen: true } popup ||
            !ReferenceEquals(ActivePublicPopup, popup) || popup.Controls is not { } controls)
        {
            if (receiptOnlyRequest) return ObserveAnchoredPopupInputReceipts(windowId, request, token);
            return new TestingObservation("missing", Detail: "There is no current open anchored popup.");
        }

        UiRoot root = controls.Root;
        long rootIdentity = TestingElementReader.TestingIdentity(root);
        if (request.AnchoredPopupRootIdentity is long requestedIdentity && requestedIdentity > 0 &&
            requestedIdentity != rootIdentity)
        {
            if (receiptOnlyRequest) return ObserveAnchoredPopupInputReceipts(windowId, request, token);
            return new TestingObservation("stale", Detail: "The current anchored popup root does not match the pinned identity.")
            { AnchoredPopupRootIdentity = rootIdentity };
        }

        if (_native is null || _geometry is null || _coordinator is not { } mainCoordinator)
            return new TestingObservation("not-ready", Detail: "Waiting for completed anchored popup layout.");

        if (!popup.IsAnchorAttachedForTesting)
            return new TestingObservation("stale", Detail: "The anchored popup owner is no longer attached.")
            { AnchoredPopupRootIdentity = rootIdentity };

        if (!mainCoordinator.HasCompletedObservationLayout || !controls.HasCompletedObservationLayout)
        {
            TestingObservation waiting = ObserveForTestingCore(windowId, request, token, null, null, null,
                false, null, false, popup, validateRequestFields: false);
            return waiting with { AnchoredPopupRootIdentity = rootIdentity };
        }

        if (!popup.IsAnchorCurrentForTesting)
            return new TestingObservation("stale", Detail: "The anchored popup owner placement is no longer current.")
            { AnchoredPopupRootIdentity = rootIdentity };

        TestingObservation observation = ObserveForTestingCore(windowId, request, token, null, null, null,
            false, null, false, popup, validateRequestFields: false);

        if (!ReferenceEquals(_coordinator, mainCoordinator) || !ReferenceEquals(_popupSession, popup) ||
            !popup.IsOpen || !ReferenceEquals(popup.Controls, controls) ||
            !ReferenceEquals(controls.Root, root) || TestingElementReader.TestingIdentity(root) != rootIdentity)
            return new TestingObservation("stale", Detail: "The anchored popup changed while it was being observed.")
            { AnchoredPopupRootIdentity = rootIdentity };

        if (observation.Window is { InputBlocked: true } && observation.Status == "ok")
            observation = observation with
            {
                Status = "blocked",
                Detail = "The anchored popup is not currently available for test input."
            };
        return observation with { AnchoredPopupRootIdentity = rootIdentity };
    }

    private bool IsTestingAnchoredPopupInputBlocked(AnchoredPopupSession popup, ControlCoordinator controls,
        UiNativeInputFacts facts, bool surfaceVisible, ControlCoordinator mainCoordinator)
    {
        if (!surfaceVisible || _checkingClose || _interactionsStopped || _nativeClosing is not null ||
            IsOwnerModalInputBlocked || !facts.HostAlive || facts.NativeGestureActive || facts.NativeInputBlocked)
            return true;

        if (controls.HasInputOwner || mainCoordinator.HasInputOwner || popup.HasTrackedPointerPress || popup.HasConsumedReleases ||
            _nativePointerCaptureOwner is not null ||
            _retiredPopupCaptureGeneration.Keys.Any(session => session.HasConsumedReleases))
            return true;

        if (_menuSession?.IsModal == true || _menuBarSession?.IsModal == true || IsMenuBarModeActive ||
            HasPendingMenuBarOpen || _menuKeyDebt is not null || _popupKeyReleaseDebt.Count != 0 ||
            _popupActivationInProgress)
            return true;

        if (_dragDrop?.HasInputOperation == true || _toolTipAttempt is not null || _toolTipOverlay is not null ||
            IsPromptInputBlocked || _promptPointerReleaseDebt.Count != 0 || _promptActionPointerReleaseDebt.Count != 0)
            return true;

        return false;
    }

    private TestingObservation ObserveAnchoredPopupInputReceipts(string windowId, TestingRequest request,
        CancellationToken token)
    {
        TestingObservation observation = ObserveForTestingCore(windowId,
            request with { AnchoredPopupRootIdentity = null }, token, null, null, null,
            false, null, false, null);
        if (observation.Status == "ok")
            observation = observation with { Status = "retired-popup" };
        return observation with { AnchoredPopupRootIdentity = request.AnchoredPopupRootIdentity };
    }

    private TestingObservation ObserveForTestingCore(string windowId, TestingRequest request, CancellationToken token,
        Control? resolvedDialogControl, string? resolvedDialogPartIdentity,
        bool? resolvedDialogPartSelected, bool allowPickerOverwritePromptAction,
        string? resolvedPromptActionId, bool allowTestingPromptAction, AnchoredPopupSession? popupScope,
        bool validateRequestFields = true)
    {
        VerifyOwnerThread();
        if (_state != UiWindowState.Open || _context.IsRetained)
            return new TestingObservation("closed")
            {
                ControlStateProtocol = request.ControlStateProtocol == TestingProtocol.ControlStateProtocolName
                    ? TestingProtocol.ControlStateProtocolName : null,
                CalendarDateProtocol = request.CalendarDateProtocol == TestingProtocol.CalendarDateProtocolName
                    ? TestingProtocol.CalendarDateProtocolName : null,
                ListBoxProtocol = request.ListBoxProtocol == TestingProtocol.ListBoxProtocolName
                    ? TestingProtocol.ListBoxProtocolName : null
            };
        if (request.Win32HeaderPointerRouteTraceProtocol is not null || request.Win32HeaderPointerRouteTraceAction is not null)
            return ObserveWin32HeaderPointerRouteTrace(windowId, request, token,
                resolvedDialogControl, resolvedDialogPartIdentity, resolvedDialogPartSelected, allowPickerOverwritePromptAction);
        if (validateRequestFields && GubbTestHost.ValidateRequestFields(request) is { } requestError) return requestError;
        bool requestingDataGrid = request.DataGridProtocol is not null;
        TestingWaylandObservation? wayland = (_native as IUiTestingWaylandWindow)?
            .ObserveTestingWayland(request.AfterInputSequence,
                request.WaylandKeyboardProtocol == TestingProtocol.WaylandKeyboardProtocolName);
        bool hasX11TestingWindow = _native is IUiTestingX11Window;
        if (request.WaylandKeyboardProtocol is not null && wayland is null)
            return new TestingObservation("unsupported", Detail: "Wayland keyboard observation requires an active authenticated Wayland testing session.");
        if (request.X11KeyboardProtocol is not null && !hasX11TestingWindow)
            return new TestingObservation("unsupported", Detail: "X11 keyboard observation requires an active authenticated X11 testing session.");
        if (request.AfterInputSequence.HasValue && wayland is null && !hasX11TestingWindow)
            return new TestingObservation("invalid", Detail: "The window did not opt into native input receipts.");
        ControlCoordinator? mainCoordinator = _coordinator;
        ControlCoordinator? coordinator = popupScope is null ? mainCoordinator : popupScope.Controls;
        if (_native is not { } native || _geometry is not { } geometry || mainCoordinator is null ||
            coordinator is null || !mainCoordinator.HasCompletedObservationLayout || !coordinator.HasCompletedObservationLayout)
        {
            TestingObservation notReady = new TestingObservation("not-ready", Detail: "Waiting for completed window layout.")
            {
                LayoutWaitAllowed = true,
                MenuProtocol = SupportedMenuProtocol(request.MenuProtocol),
                ControlStateProtocol = request.ControlStateProtocol == TestingProtocol.ControlStateProtocolName
                    ? TestingProtocol.ControlStateProtocolName : null,
                CalendarDateProtocol = request.CalendarDateProtocol == TestingProtocol.CalendarDateProtocolName
                    ? TestingProtocol.CalendarDateProtocolName : null,
                TextEditorHighlightingProtocol = request.TextEditorHighlightingProtocol == TestingProtocol.TextEditorHighlightingProtocolName
                    ? TestingProtocol.TextEditorHighlightingProtocolName : null,
                ListBoxProtocol = request.ListBoxProtocol == TestingProtocol.ListBoxProtocolName
                    ? TestingProtocol.ListBoxProtocolName : null,
                Wayland = wayland
            };
            if (_native is not null && _geometry is not null &&
                coordinator is { HasCompletedObservationLayout: false } pendingCoordinator &&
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
        {
            CalendarDateProtocol = request.CalendarDateProtocol == TestingProtocol.CalendarDateProtocolName
                ? TestingProtocol.CalendarDateProtocolName : null,
            ListBoxProtocol = request.ListBoxProtocol == TestingProtocol.ListBoxProtocolName
                ? TestingProtocol.ListBoxProtocolName : null
        };
        bool surfaceVisible = native.IsTestingSurfaceVisible;
        if (request.Id is null && !surfaceVisible)
            return new TestingObservation("not-ready", Detail: "Waiting for a visible window surface.")
            {
                MenuProtocol = SupportedMenuProtocol(request.MenuProtocol),
                ControlStateProtocol = request.ControlStateProtocol == TestingProtocol.ControlStateProtocolName ? TestingProtocol.ControlStateProtocolName : null,
                TextEditorHighlightingProtocol = request.TextEditorHighlightingProtocol == TestingProtocol.TextEditorHighlightingProtocolName
                        ? TestingProtocol.TextEditorHighlightingProtocolName : null,
                ListBoxProtocol = request.ListBoxProtocol == TestingProtocol.ListBoxProtocolName
                    ? TestingProtocol.ListBoxProtocolName : null,
                Wayland = wayland
            };

        bool pickerPromptActionCandidate = allowPickerOverwritePromptAction &&
            GubbTestHost.Connection.IsCurrentTestingPickerOverwritePromptAction(this,
                resolvedDialogControl, resolvedDialogPartIdentity);
        bool promptActionCandidate = allowTestingPromptAction && _testingHost is { } testingHost &&
            surfaceVisible && !IsTestingInputBlocked(coordinator, facts, allowTestingPromptActionBlock: true) &&
            testingHost.IsCurrentPromptAction(this, resolvedDialogControl, resolvedDialogPartIdentity);
        bool inputBlocked = popupScope is not null
            ? IsTestingAnchoredPopupInputBlocked(popupScope, coordinator, facts, surfaceVisible, mainCoordinator) ||
                !facts.Active || !facts.KeyboardFocused
            : !surfaceVisible || IsTestingInputBlocked(coordinator, facts);
        UiNativeTarget target = native.Target;
        LogicalBounds windowViewport = geometry.Public.ContentBounds;
        var pointer = _native is IUiTestingWaylandWindow waylandWindow
            ? waylandWindow.TestingPointerContentPosition
            : coordinator.ObservedPointer;
        var window = new TestingWindow(windowId, target.Kind == UiNativeTargetKind.Win32 ? target.Window : 0,
            native.DiagnosticPlatform, _rendering.Factory.DiagnosticsName, native.DiagnosticFrameStatus, _title,
            geometry.Public.Scale, geometry.ContentOffsetX, geometry.ContentOffsetY,
            windowViewport.Width, windowViewport.Height,
            checked((int)geometry.PixelWidth), checked((int)geometry.PixelHeight), _interactionGeometryRevision,
            facts.KeyboardFocused)
        {
            PointerX = pointer?.X,
            PointerY = pointer?.Y,
            ContentPointerMoveMessageSerial = _native.ContentPointerMoveMessageSerial,
            ThemeAppearance = this.ThemeAppearance == Gubb.Styling.ThemeAppearance.Unspecified
                ? null
                : this.ThemeAppearance.ToString(),
            InputBlocked = inputBlocked
        };
        LogicalBounds viewport = popupScope is null
            ? windowViewport
            : windowViewport.Intersect(popupScope.Bounds);
        if (request.LiveInspection is { } liveInspection)
        {
            if (popupScope is not null || resolvedDialogControl is not null)
                return GubbTestHost.LiveInspectionReply("invalid", window,
                    "Live inspection supports the ordinary content window only.");

            TestingX11Observation? x11 = ReadCurrentTestingX11(request);
            return GubbTestHost.ObserveLiveInspection(window, _content.Root, coordinator,
                windowViewport, liveInspection, token, wayland, x11);
        }
        UiRoot targetRoot = popupScope is null ? _content.Root : popupScope.Controls!.Root;
        UiElement? exactTarget = null;
        if (request.ExactTarget is { } exactReference)
        {
            if (popupScope is not null || resolvedDialogControl is not null)
                return GubbTestHost.ExactTargetReply("invalid", window,
                    "Exact targets are available on the ordinary content window only.", exactReference);

            string? exactFailure = TestingElementReader.ResolveExactTarget(targetRoot, window.Id, exactReference, token,
                out exactTarget, out string? exactDetail);
            if (exactFailure is not null)
                return GubbTestHost.ExactTargetReply(exactFailure, window, exactDetail, exactReference) with
                {
                    Wayland = wayland
                };

            if (request.Id is not null && !string.Equals(request.Id, exactTarget!.Id, StringComparison.Ordinal))
                return GubbTestHost.ExactTargetReply("stale", window,
                    "The exact target's current ID differs from the ID in the request.", exactReference);
        }
        if (request.ComboBoxEditorOwnerId is { } comboOwnerId)
        {
            if (popupScope is not null || resolvedDialogControl is not null)
                return GubbTestHost.ComboBoxEditorReply("invalid", window,
                    "ComboBox editor discovery is available on the ordinary content window only.");

            string? ownerFailure = TestingElementReader.FindTestingTarget(targetRoot, null, comboOwnerId, token,
                out UiElement? ownerElement, out string? ownerDetail);
            if (ownerFailure is not null || ownerElement is not ComboBox)
                return GubbTestHost.ComboBoxEditorReply(ownerFailure ?? "missing", window,
                    ownerDetail ?? "The requested ID is not a current attached ComboBox with its owned editor.");

            ComboBox ownerCombo = (ComboBox)ownerElement;
            if (ownerCombo.IsDisposed || ownerCombo.IsDetaching || ownerCombo.Parent is null ||
                ownerCombo.Editor.IsDisposed || !ownerCombo.OwnsInputPart(ownerCombo.Editor))
                return GubbTestHost.ComboBoxEditorReply("stale", window,
                    "The requested ComboBox no longer owns an attached editor.");

            TextBox ownerEditor = ownerCombo.Editor;
            TestingExactTargetReference editorReference = new(windowId,
                TestingProtocol.LiveInspectionWindowScopeName, TestingElementReader.TestingIdentity(targetRoot),
                targetRoot.AttachmentVersion, TestingElementReader.TestingIdentity(ownerEditor), ownerEditor.AttachmentVersion,
                TestingElementReader.TestingIdentity(ownerCombo), TestingElementReader.FindNearestInstanceIdentity(ownerEditor),
                ComboBoxOwner: new TestingComboBoxOwnerReference(TestingElementReader.TestingIdentity(ownerCombo), ownerCombo.AttachmentVersion));
            bool keyboardAdmitted = IsComboBoxEditorKeyboardAdmitted(ownerCombo, ownerEditor, coordinator, facts, surfaceVisible);
            var editorElement = new TestingElement(ownerEditor.Id, ownerEditor.TestingControlKind,
                TestingElementReader.GetTestingScope(ownerEditor), ControlEnabledState.IsEnabled(ownerEditor),
                GubbTestHost.IsVisibleForTesting(ownerEditor), TestingElementReader.IsTestingElementFocused(ownerEditor, coordinator),
                null, false, null, null, null, null, null, null);
            return GubbTestHost.ComboBoxEditorReply("ok", window, exactTarget: editorReference,
                keyboardAdmitted: keyboardAdmitted, ownerId: comboOwnerId, element: editorElement) with { Wayland = wayland };
        }
        if (request.Win32CaptionButtonProtocol is not null)
            return ObserveWin32CaptionButton(window, request.Win32CaptionButton!.Value, geometry,
                native, coordinator, facts, surfaceVisible, inputBlocked, wayland);
        if (request.MenuProtocol is not null)
            return GubbTestHost.Connection.ObserveMenu(this, window, request, coordinator, facts,
                surfaceVisible, wayland);
        if (request.Id is null && exactTarget is null) return new TestingObservation("ok", window) { Wayland = wayland };

        UiElement? found = exactTarget ?? resolvedDialogControl;
        if (resolvedDialogControl is not null &&
            (request.Id is null || resolvedDialogControl.IsDisposed || !resolvedDialogControl.IsAttached))
            return new TestingObservation("missing", window, Detail: "The resolved dialog control is no longer attached.")
            {
                CalendarDateProtocol = request.CalendarDateProtocol == TestingProtocol.CalendarDateProtocolName
                    ? TestingProtocol.CalendarDateProtocolName : null,
                ListBoxProtocol = request.ListBoxProtocol == TestingProtocol.ListBoxProtocolName
                    ? TestingProtocol.ListBoxProtocolName : null,
                Wayland = wayland
            };
        string? targetDetail = null;
        string? targetFailure = exactTarget is not null
            ? null
            : TestingElementReader.FindTestingTarget(targetRoot, resolvedDialogControl,
                request.Id!, token, out found, out targetDetail);
        if (targetFailure == "error") return new TestingObservation("error", window, Detail: targetDetail)
        {
            CalendarDateProtocol = request.CalendarDateProtocol == TestingProtocol.CalendarDateProtocolName
                ? TestingProtocol.CalendarDateProtocolName : null,
            ListBoxProtocol = request.ListBoxProtocol == TestingProtocol.ListBoxProtocolName
                ? TestingProtocol.ListBoxProtocolName : null,
            Wayland = wayland
        };
        if (targetFailure == "ambiguous") return new TestingObservation("ambiguous", window, Detail: targetDetail)
        {
            TextEditorHighlightingProtocol = request.TextEditorHighlightingProtocol == TestingProtocol.TextEditorHighlightingProtocolName
                ? TestingProtocol.TextEditorHighlightingProtocolName : null,
            ControlStateProtocol = request.ControlStateProtocol == TestingProtocol.ControlStateProtocolName ? TestingProtocol.ControlStateProtocolName : null,
            CalendarDateProtocol = request.CalendarDateProtocol == TestingProtocol.CalendarDateProtocolName
                    ? TestingProtocol.CalendarDateProtocolName : null,
            TreeViewActionProtocol = request.TreeViewActionProtocol == TestingProtocol.TreeViewActionProtocolName
                    ? TestingProtocol.TreeViewActionProtocolName : null,
            ListBoxProtocol = request.ListBoxProtocol == TestingProtocol.ListBoxProtocolName
                    ? TestingProtocol.ListBoxProtocolName : null,
            Wayland = wayland
        };
        if (targetFailure == "missing") return new TestingObservation("missing", window)
        {
            ControlStateProtocol = request.ControlStateProtocol == TestingProtocol.ControlStateProtocolName ? TestingProtocol.ControlStateProtocolName : null,
            CalendarDateProtocol = request.CalendarDateProtocol == TestingProtocol.CalendarDateProtocolName
                    ? TestingProtocol.CalendarDateProtocolName : null,
            TreeViewActionProtocol = request.TreeViewActionProtocol == TestingProtocol.TreeViewActionProtocolName
                    ? TestingProtocol.TreeViewActionProtocolName : null,
            ListBoxProtocol = request.ListBoxProtocol == TestingProtocol.ListBoxProtocolName
                    ? TestingProtocol.ListBoxProtocolName : null,
            Wayland = wayland
        };
        if (found is null)
            return new TestingObservation("missing", window)
            {
                ControlStateProtocol = request.ControlStateProtocol == TestingProtocol.ControlStateProtocolName ? TestingProtocol.ControlStateProtocolName : null,
                CalendarDateProtocol = request.CalendarDateProtocol == TestingProtocol.CalendarDateProtocolName
                        ? TestingProtocol.CalendarDateProtocolName : null,
                TreeViewActionProtocol = request.TreeViewActionProtocol == TestingProtocol.TreeViewActionProtocolName
                        ? TestingProtocol.TreeViewActionProtocolName : null,
                ListBoxProtocol = request.ListBoxProtocol == TestingProtocol.ListBoxProtocolName
                        ? TestingProtocol.ListBoxProtocolName : null,
                Wayland = wayland
            };

        if (request.ControlInspectionProtocol == TestingProtocol.ControlInspectionProtocolName)
        {
            if (popupScope is not null || resolvedDialogControl is not null)
                return GubbTestHost.ControlInspectionReply("invalid", window, exactTarget: request.ExactTarget,
                    detail: "Control inspection is available on the ordinary content window only.") with { Wayland = wayland };

            TestingX11Observation? inspectionX11 = request.ControlInspectionRegionKey is null
                ? ReadCurrentTestingX11(request)
                : null;
            return GubbTestHost.ObserveControlInspection(window, targetRoot, coordinator, viewport,
                found, request, Environment.CurrentManagedThreadId, token, wayland, inspectionX11);
        }

        bool? comboEditorKeyboardAdmitted = null;
        if (request.ComboBoxEditorProtocol == TestingProtocol.ComboBoxEditorProtocolName &&
            request.ExactTarget?.ComboBoxOwner is { } comboOwner)
        {
            if (exactTarget is not TextBox pinnedEditor || pinnedEditor.Parent is not ComboBox pinnedOwner ||
                !ReferenceEquals(pinnedOwner.Editor, pinnedEditor) || !pinnedOwner.OwnsInputPart(pinnedEditor) ||
                TestingElementReader.TestingIdentity(pinnedOwner) != comboOwner.Identity ||
                pinnedOwner.AttachmentVersion != comboOwner.Attachment)
                return GubbTestHost.ComboBoxEditorReply("stale", window,
                    "The observed TextBox is no longer the same ComboBox's owned editor.", request.ExactTarget) with
                { Wayland = wayland };

            comboEditorKeyboardAdmitted = IsComboBoxEditorKeyboardAdmitted(pinnedOwner, pinnedEditor,
                coordinator, facts, surfaceVisible);
        }

        if (request.CalendarDateProtocol is not null)
            return GubbTestHost.Connection.ObserveCalendarDate(this, window, found, request,
                coordinator, viewport, resolvedDialogControl is not null, wayland);
        if (request.ControlStateProtocol is not null)
        {
            if (resolvedDialogControl is not null)
                return new TestingObservation("invalid", window,
                    Detail: "Control-state observation supports ordinary window controls, not scoped dialogs.")
                { ControlStateProtocol = TestingProtocol.ControlStateProtocolName, Wayland = wayland };
            TestingObservation controlState = GubbTestHost.Connection.ObserveControlState(this, window, found, request,
                coordinator, viewport, facts, surfaceVisible, inputBlocked, wayland);
            return comboEditorKeyboardAdmitted.HasValue
                ? controlState with
                {
                    ComboBoxEditorProtocol = TestingProtocol.ComboBoxEditorProtocolName,
                    ComboBoxEditorKeyboardAdmitted = comboEditorKeyboardAdmitted
                }
                : controlState;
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
            TestingElementReader.GetTestingScope(found), enabled, visible, TestingElementReader.IsTestingElementFocused(found, coordinator), text,
            !requestingTypedState && found is Label, hitX, hitY,
            clipped?.X, clipped?.Y, clipped?.Width, clipped?.Height)
        {
            MenuBarHeader = found is Button menuHeader && coordinator.IsMenuBarHeaderControl(menuHeader),
            MenuBarRegistrationId = found is Button registeredHeader && coordinator.IsMenuBarHeaderControl(registeredHeader)
                ? _menuBarRegistrationId : null,
            MenuBarAttachment = found is Button attachedHeader && coordinator.IsMenuBarHeaderControl(attachedHeader)
                ? attachedHeader.AttachmentVersion : null,
            MenuBarModeKeyAdmitted = found is Button modeHeader &&
                CanAdmitTestingMenuBarModeKey(modeHeader, coordinator, facts, surfaceVisible),
            DialogPartIdentity = resolvedDialogPartIdentity,
            Selected = resolvedDialogPartSelected,
            PickerPromptActionCandidate = allowPickerOverwritePromptAction ? pickerPromptActionCandidate : null,
            PickerPromptActionAdmitted = allowPickerOverwritePromptAction
                ? surfaceVisible && pickerPromptActionCandidate &&
                    !IsTestingInputBlocked(coordinator, facts, allowPickerPromptBlock: true) &&
                    request.X is double actionX && request.Y is double actionY && hitX == actionX && hitY == actionY
                : null,
            PromptActionId = promptActionCandidate ? resolvedPromptActionId : null,
            PromptActionCandidate = allowTestingPromptAction ? promptActionCandidate : null,
            PromptActionAdmitted = allowTestingPromptAction
                ? promptActionCandidate && !IsTestingInputBlocked(coordinator, facts, allowTestingPromptActionBlock: true) &&
                    request.X is double promptX && request.Y is double promptY && hitX == promptX && hitY == promptY
                : null
        };
        if (request.ListBoxProtocol is not null)
        {
            if (resolvedDialogControl is not null)
                return new TestingObservation("invalid", window, observedElement,
                    "ListBox row observations require an ordinary window scope.")
                { ListBoxProtocol = TestingProtocol.ListBoxProtocolName, Wayland = wayland };
            return GubbTestHost.ObserveTestingListBox(window, observedElement, found, request,
                coordinator, viewport, facts, surfaceVisible, inputBlocked, wayland);
        }
        TestingTextEditorInputFocusState? inputFocus =
            request.TextEditorScrollProtocol == TestingProtocol.TextEditorScrollDriverProtocolName && found is TextEditor inputEditor
                ? CaptureTextEditorInputFocus(inputEditor, coordinator) : null;
        TestingObservation dispatched = GubbTestHost.Connection.DispatchTypedObservation(this, window, observedElement, found, request,
            coordinator, viewport, facts, surfaceVisible, inputBlocked, resolvedDialogControl is not null,
            scrollContinuationAdmitted, selectionContinuationAdmitted, inputFocus,
            _native as IUiTestingKeyboardFactsWindow, wayland);
        if (comboEditorKeyboardAdmitted.HasValue)
            dispatched = dispatched with
            {
                ComboBoxEditorProtocol = TestingProtocol.ComboBoxEditorProtocolName,
                ComboBoxEditorKeyboardAdmitted = comboEditorKeyboardAdmitted
            };
        return dispatched;
    }

    private bool IsComboBoxEditorKeyboardAdmitted(ComboBox combo, TextBox editor,
        ControlCoordinator coordinator, UiNativeInputFacts facts, bool surfaceVisible)
    {
        if (!combo.OwnsInputPart(editor) || !combo.IsEnabled || editor.IsReadOnly || editor.IsPassword ||
            !TestingElementReader.IsTestingElementFocused(editor, coordinator) ||
            _dropDownSession is not { IsOpen: true } session || !ReferenceEquals(session.Owner, combo) ||
            !CanContinueSuggestionsEditorInput)
            return false;

        return CanAdmitTestingComboBoxPopup(session, coordinator, facts, surfaceVisible);
    }

    private TestingObservation ObserveWin32HeaderPointerRouteTrace(string windowId, TestingRequest request, CancellationToken token,
        Control? resolvedDialogControl, string? resolvedDialogPartIdentity, bool? resolvedDialogPartSelected,
        bool allowPickerOverwritePromptAction)
    {
        if (!GubbTestHost.TryGetHeaderPointerTraceBaseRequest(request, out TestingRequest baseRequest))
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
        return GubbTestHost.CompleteHeaderPointerTraceReply(observation, traceWindow.ReadTestingHeaderPointerRouteTrace());
    }

    private static string? SupportedMenuProtocol(string? protocol) => protocol is TestingProtocol.MenuV1 or TestingProtocol.MenuV2
        ? protocol : protocol is null ? null : TestingProtocol.MenuV1;

    internal bool IsTestingInputBlocked(ControlCoordinator coordinator, UiNativeInputFacts facts,
        bool allowPickerPromptBlock = false, bool allowTestingPromptActionBlock = false) =>
        _checkingClose || _interactionsStopped || _nativeClosing is not null || IsOwnerModalInputBlocked || facts.NativeGestureActive ||
        facts.NativeInputBlocked || coordinator.HasInputOwner || HasWindowInputOverlayPriority ||
        IsPromptInputBlocked && !allowPickerPromptBlock && !allowTestingPromptActionBlock ||
        _promptPointerReleaseDebt.Count != 0 || _promptActionPointerReleaseDebt.Count != 0;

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
            !coordinator.TryGetEditorScrollGesture(editor, out long gestureId, out ScrollBarOrientation orientation,
                out bool dragging) || !GubbTestHost.MatchesEditorScrollTarget(target, editor.AttachmentVersion,
                coordinator.ContentRevision, _interactionGeometryRevision, gestureId, orientation.ToString(), dragging))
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
            !coordinator.TryGetTextEditorSelectionGesture(editor, target.GestureGeneration, out _) || !facts.HostAlive || !facts.Active ||
            !facts.KeyboardFocused || !facts.NativeInputBlocked ||
            (_native?.Target.Kind is not (UiNativeTargetKind.Win32 or UiNativeTargetKind.Wayland)) ||
            !GubbTestHost.MatchesEditorSelectionTarget(target, TestingElementReader.TestingIdentity(editor),
                editor.AttachmentVersion, coordinator.ContentRevision, _interactionGeometryRevision))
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
        return new TestingTextEditorInputFocusState(TestingElementReader.TestingIdentity(editor), editor.AttachmentVersion,
            focus.FocusRevision, focus.KeyboardFocused, editor.IsReadOnly);
    }

    private static TestingTextEditorInputFocusState CaptureTextEditorInputFocus(TextEditor editor,
        ControlCoordinator coordinator)
    {
        ControlCoordinator.MenuInputState focus = coordinator.CaptureMenuInputState();
        long identity = TestingElementReader.TestingIdentity(editor);
        long attachment = editor.AttachmentVersion;
        return new TestingTextEditorInputFocusState(identity, attachment, focus.FocusRevision,
            focus.KeyboardFocused && ReferenceEquals(focus.Focus, editor) && focus.FocusAttachment == attachment,
            editor.IsReadOnly);
    }

    internal DropDownListSession? TestingDropDownSession => _dropDownSession;
    internal DatePickerSession? TestingDatePickerSession => _datePickerSession;
    internal ContextMenuSession? TestingMenuBarSession => _menuBarSession;
    internal ContextMenuSession? TestingMenuBarOpenSession => _menuBarOpenSession;
    internal ContextMenuSession? TestingContextMenuSession => _menuSession;
    internal bool TestingMenuBarOpenPending => HasPendingMenuBarOpen;
    internal bool TestingMenuBarRegistrationAlive => _menuBarRegistrationAlive;
    internal long TestingMenuBarRegistrationId => _menuBarRegistrationId;
    internal bool IsTestingRegisteredMenuBarHeader(Button header) =>
        _menuBarRegistrationToken?.FindMenuBarEntry(header) is not null;
    internal bool IsTestingContentControl(UiElement element) => BelongsToContent(element);
    internal bool IsTestingCurrentContentMenu(ContextMenuSession session) =>
        _activeContentMenuOpening is { } opening && ReferenceEquals(opening.Session, session) &&
        ReferenceEquals(_menuSession, session) && opening.IsCurrentIdentity(this);

    internal bool CanAdmitTestingComboBoxPopup(DropDownListSession session, ControlCoordinator coordinator,
        UiNativeInputFacts facts, bool surfaceVisible) => ReferenceEquals(_dropDownSession, session) && session.IsOpen &&
        _state == UiWindowState.Open && surfaceVisible && !_checkingClose && !_interactionsStopped && _nativeClosing is null &&
        !_popupActivationInProgress && !IsOwnerModalInputBlocked && !IsPromptInputBlocked &&
        !_retiredPopupCaptureGeneration.Keys.Any(retired => retired.HasConsumedReleases) &&
        _menuSession?.IsModal != true && _menuBarSession?.IsModal != true &&
        !IsMenuBarModeActive && !HasPendingMenuBarOpen && _menuKeyDebt is null && _popupKeyReleaseDebt.Count == 0 &&
        _dragDrop?.HasInputOperation != true && !coordinator.HasInputOwner && _toolTipAttempt is null && _toolTipOverlay is null &&
        !session.HasTestingPointerOwner && !session.HasConsumedReleases && _nativePointerCaptureOwner is null &&
        _promptPointerReleaseDebt.Count == 0 && _promptActionPointerReleaseDebt.Count == 0 &&
        facts.HostAlive && facts.Active && facts.KeyboardFocused && !facts.NativeGestureActive && !facts.NativeInputBlocked;

    internal bool CanAdmitTestingComboBoxDisclosure(ControlCoordinator coordinator, UiNativeInputFacts facts,
        bool surfaceVisible) => _state == UiWindowState.Open && surfaceVisible && !_checkingClose && !_interactionsStopped &&
        _nativeClosing is null && !_popupActivationInProgress && !IsOwnerModalInputBlocked && !IsPromptInputBlocked &&
        !IsPopupInputBlocked && _dropDownSession?.IsModal != true && _dropDownSession?.HasConsumedReleases != true &&
        _menuSession?.IsModal != true && _menuBarSession?.IsModal != true && _popupSession?.IsOpen != true &&
        !IsMenuBarModeActive && !HasPendingMenuBarOpen && _menuKeyDebt is null && _popupKeyReleaseDebt.Count == 0 &&
        _dragDrop?.HasInputOperation != true && !coordinator.HasInputOwner && _toolTipAttempt is null && _toolTipOverlay is null &&
        _promptPointerReleaseDebt.Count == 0 && _promptActionPointerReleaseDebt.Count == 0 &&
        facts.HostAlive && facts.Active && !facts.NativeGestureActive && !facts.NativeInputBlocked;

    internal bool CanAdmitTestingMenuEscape(ControlCoordinator coordinator, UiNativeInputFacts facts, bool surfaceVisible,
        ContextMenuSession activeSession, bool allowOpenSubmenu = false) =>
        (ReferenceEquals(activeSession, _menuBarOpenSession) ? _menuSession?.IsModal != true : _menuBarSession?.IsModal != true) &&
        CanAdmitTestingMenuKeyboardInput(coordinator, facts, surfaceVisible,
            allowActiveMenuBarMode: IsCurrentTestingMenuBarModeSession(activeSession)) &&
        (allowOpenSubmenu || !activeSession.HasOpenSubmenu);

    private bool CanAdmitTestingMenuKeyboardInput(ControlCoordinator coordinator, UiNativeInputFacts facts,
        bool surfaceVisible, bool allowActiveMenuBarMode) =>
        _state == UiWindowState.Open && !_checkingClose && !_interactionsStopped && _nativeClosing is null &&
        !_popupActivationInProgress && !IsOwnerModalInputBlocked && !IsPromptInputBlocked && !IsPopupInputBlocked &&
        _dropDownSession?.IsModal != true && _dropDownSession?.HasConsumedReleases != true &&
        _menuSession?.HasConsumedReleases != true && _menuBarSession?.HasConsumedReleases != true &&
        _menuKeyDebt is null && !HasPendingMenuBarOpen && _popupKeyReleaseDebt.Count == 0 &&
        (!IsMenuBarModeActive || allowActiveMenuBarMode) &&
        _dragDrop?.HasInputOperation != true && !coordinator.HasInputOwner &&
        _toolTipAttempt is null && _toolTipOverlay is null &&
        _promptPointerReleaseDebt.Count == 0 && _promptActionPointerReleaseDebt.Count == 0 &&
        surfaceVisible && facts.HostAlive && facts.Active && facts.KeyboardFocused && !facts.NativeGestureActive &&
        !facts.NativeInputBlocked;

    private bool CanAdmitTestingMenuBarModeKey(Button header, ControlCoordinator coordinator,
        UiNativeInputFacts facts, bool surfaceVisible)
    {
        if (!CanAdmitTestingMenuKeyboardInput(coordinator, facts, surfaceVisible, allowActiveMenuBarMode: true) ||
            _menuBarSession?.IsModal == true || _menuSession?.IsModal == true || !_menuBarRegistrationAlive ||
            _nativePointerCaptureOwner is not null ||
            _menuBarRegistrationToken is not { IsModeActive: true } registration ||
            !ReferenceEquals(registration.CurrentMenuBarHeader, header) ||
            !registration.IsMenuBarModeCurrent(coordinator.CaptureMenuInputState(), coordinator)) return false;

        return header.Id is not null &&
            coordinator.IsMenuBarHeaderControl(header) && ControlEnabledState.IsEnabled(header) &&
            _menuBarOpenSession?.IsOpen != true && _menuSession?.IsOpen != true && _popupSession?.IsOpen != true &&
            coordinator.TryGetDisplayPlacement(header, out _, out _, completedLayoutOnly: true);
    }

    private bool IsCurrentTestingMenuBarModeSession(ContextMenuSession session) =>
        IsMenuBarModeActive && _menuBarRegistrationAlive && _menuBarRegistrationToken is { } registration &&
        session.Target is Button header &&
        ReferenceEquals(session, _menuBarOpenSession) && session.TargetRegistrationId == _menuBarRegistrationId &&
        session.TargetAttachment == header.AttachmentVersion &&
        ReferenceEquals(registration.CurrentMenuBarHeader, header);

    private bool CanAdmitResizeInput(UiNativeInputFacts facts, bool surfaceVisible) =>
        _state == UiWindowState.Open && surfaceVisible && !_checkingClose && !_interactionsStopped &&
        _nativeClosing is null && !IsOwnerModalInputBlocked && !HasWindowInputOverlayPriority && !IsPromptInputBlocked &&
        _promptPointerReleaseDebt.Count == 0 && _promptActionPointerReleaseDebt.Count == 0 &&
        _popupSession?.IsOpen != true && _dragDrop?.HasInputOperation != true &&
        _toolTipAttempt is null && _toolTipOverlay is null &&
        (_native?.Target.Kind is UiNativeTargetKind.Win32 or UiNativeTargetKind.Wayland) &&
        facts.HostAlive && facts.Active && facts.KeyboardFocused &&
        !facts.NativeGestureActive;

    internal bool CanAdmitListViewResizeStart(ControlCoordinator coordinator, UiNativeInputFacts facts,
        bool surfaceVisible) => CanAdmitResizeInput(facts, surfaceVisible) &&
        !facts.NativeInputBlocked && !coordinator.HasInputOwner;

    internal bool CanAdmitListViewResizeCapture(ControlCoordinator coordinator, UiNativeInputFacts facts,
        bool surfaceVisible) => CanAdmitResizeInput(facts, surfaceVisible) &&
        facts.NativeInputBlocked && coordinator.HasMouseInteraction;

    internal bool CanAdmitSliderCaptureContinuation(UiNativeInputFacts facts, bool surfaceVisible) =>
        CanAdmitResizeInput(facts, surfaceVisible) && facts.NativeInputBlocked;

    private TestingObservation ObserveWin32CaptionButton(TestingWindow window, int button,
        UiGeometrySnapshot geometry, IUiNativeWindow native, ControlCoordinator coordinator,
        UiNativeInputFacts facts, bool surfaceVisible, bool inputBlocked, TestingWaylandObservation? wayland)
    {
        if (window.Host != "Win32" || window.Frame != "Gubb-drawn" || native.Target.Kind != UiNativeTargetKind.Win32 ||
            geometry.Frame is not { } frame)
            return GubbTestHost.CaptionObservation(window, "unsupported",
                "Exact caption button checks require the ordinary Win32 Gubb-drawn frame.", wayland);
        if (frame.CaptionLayout != EffectiveCaptionLayout)
            return GubbTestHost.CaptionObservation(window, "stale",
                "The presented caption layout is stale after a frame style change.", wayland);
        if (!UiFrameChromeLayout.IsButtonPresent(button, frame.CaptionPolicy))
            return GubbTestHost.CaptionObservation(window, "unsupported",
                "The requested caption button is not present under the current caption policy.", wayland);
        if (_state != UiWindowState.Open || !surfaceVisible || inputBlocked || !facts.HostAlive || !facts.Active ||
            facts.NativeGestureActive || facts.NativeInputBlocked || coordinator.HasInputOwner || _checkingClose ||
            _interactionsStopped || _nativeClosing is not null)
            return GubbTestHost.CaptionObservation(window, "blocked",
                "The exact ordinary Gubb-drawn window is not active and clear of input or close operations.", wayland);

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
            return GubbTestHost.CaptionObservation(window, "not-ready",
                "The committed caption button geometry is not positive and finite.", wayland);

        int expectedHitCode = button switch { 1 => 8, 2 => 9, 3 => 20, _ => 0 };
        var state = new TestingWin32CaptionButtonState(button, expectedHitCode, (int)treatment,
            frame.Maximised, geometry.Public.Scale, surfaceWidth, surfaceHeight, border, frame.TitleHeight,
            buttonBounds.X, buttonBounds.Y, buttonBounds.Width, buttonBounds.Height, _interactionGeometryRevision,
            frame.CaptionLayout)
        {
            CaptionThemeSwitchProofArmed = _testingHost is not null && _testingCaptionButtonPressed is not null
        };
        return GubbTestHost.CaptionObservation(window, "ok", null, wayland, state);
    }

}
