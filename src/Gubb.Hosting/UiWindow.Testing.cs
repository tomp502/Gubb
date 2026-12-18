using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.UiPilot.Protocol;
using Gubb.Ui;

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
        {
            CalendarDateProtocol = request.CalendarDateProtocol == TestingProtocol.CalendarDateProtocolName
                ? TestingProtocol.CalendarDateProtocolName : null
        };
        bool surfaceVisible = native.IsTestingSurfaceVisible;
        if (request.Id is null && !surfaceVisible)
            return new TestingObservation("not-ready", Detail: "Waiting for a visible window surface.")
            {
                MenuProtocol = SupportedMenuProtocol(request.MenuProtocol),
                ControlStateProtocol = request.ControlStateProtocol == TestingProtocol.ControlStateProtocolName ? TestingProtocol.ControlStateProtocolName : null,
                TextEditorHighlightingProtocol = request.TextEditorHighlightingProtocol == TestingProtocol.TextEditorHighlightingProtocolName
                        ? TestingProtocol.TextEditorHighlightingProtocolName : null,
                Wayland = wayland
            };

        bool pickerPromptActionCandidate = allowPickerOverwritePromptAction &&
            GubbTestHost.Connection.IsCurrentTestingPickerOverwritePromptAction(this,
                resolvedDialogControl, resolvedDialogPartIdentity);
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
        if (request.MenuProtocol is not null)
            return GubbTestHost.Connection.ObserveMenu(this, window, request, coordinator, facts,
                surfaceVisible, wayland);
        if (request.Id is null) return new TestingObservation("ok", window) { Wayland = wayland };

        UiElement? found = resolvedDialogControl;
        if (resolvedDialogControl is not null &&
            (request.Id is null || resolvedDialogControl.IsDisposed || !resolvedDialogControl.IsAttached))
            return new TestingObservation("missing", window, Detail: "The resolved dialog control is no longer attached.")
            {
                CalendarDateProtocol = request.CalendarDateProtocol == TestingProtocol.CalendarDateProtocolName
                    ? TestingProtocol.CalendarDateProtocolName : null,
                Wayland = wayland
            };
        string? targetFailure = GubbTestHost.FindTestingTarget(_content.Root, resolvedDialogControl,
            request.Id, token, out found, out string? targetDetail);
        if (targetFailure == "error") return new TestingObservation("error", window, Detail: targetDetail)
        {
            CalendarDateProtocol = request.CalendarDateProtocol == TestingProtocol.CalendarDateProtocolName
                ? TestingProtocol.CalendarDateProtocolName : null,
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
            Wayland = wayland
        };
        if (targetFailure == "missing") return new TestingObservation("missing", window)
        {
            ControlStateProtocol = request.ControlStateProtocol == TestingProtocol.ControlStateProtocolName ? TestingProtocol.ControlStateProtocolName : null,
            CalendarDateProtocol = request.CalendarDateProtocol == TestingProtocol.CalendarDateProtocolName
                    ? TestingProtocol.CalendarDateProtocolName : null,
            TreeViewActionProtocol = request.TreeViewActionProtocol == TestingProtocol.TreeViewActionProtocolName
                    ? TestingProtocol.TreeViewActionProtocolName : null,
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
                Wayland = wayland
            };

        if (request.CalendarDateProtocol is not null)
            return GubbTestHost.Connection.ObserveCalendarDate(this, window, found, request,
                coordinator, viewport, resolvedDialogControl is not null, wayland);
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
        if (request.ControlStateProtocol is not null)
        {
            if (resolvedDialogControl is not null)
                return new TestingObservation("invalid", window,
                    Detail: "Control-state observation supports ordinary window controls, not scoped dialogs.")
                { ControlStateProtocol = TestingProtocol.ControlStateProtocolName, Wayland = wayland };
            return GubbTestHost.Connection.ObserveControlState(this, window, observedElement, found, request,
                coordinator, viewport, facts, surfaceVisible, inputBlocked, wayland);
        }
        if (request.TabActionProtocol is not null)
            return GubbTestHost.ObserveTestingTabAction(this, window, observedElement, found, request, coordinator, viewport,
                facts, surfaceVisible, inputBlocked, wayland);
        if (request.TreeViewActionProtocol is not null)
            return GubbTestHost.ObserveTestingTreeViewAction(this, window, observedElement, found, request, coordinator, viewport,
                facts, surfaceVisible, inputBlocked, wayland);
        if (request.ComboBoxDisclosureProtocol is not null)
            return GubbTestHost.Connection.ObserveComboBoxDisclosure(this, window, observedElement, found, request,
                coordinator, viewport, facts, surfaceVisible, inputBlocked, wayland);
        if (request.ComboBoxPopupProtocol is not null)
            return GubbTestHost.Connection.ObserveComboBoxPopup(this, window, observedElement, found, request,
                coordinator, viewport, facts, surfaceVisible, inputBlocked, wayland);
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
            TestingTextEditorInputFocusState? inputFocus =
                request.TextEditorScrollProtocol == TestingProtocol.TextEditorScrollDriverProtocolName && found is TextEditor inputEditor
                    ? CaptureTextEditorInputFocus(inputEditor, coordinator) : null;
            return GubbTestHost.Connection.ObserveTextEditorScroll(window, observedElement, found, request,
                coordinator, viewport, scrollContinuationAdmitted, selectionContinuationAdmitted, inputFocus, wayland);
        }
        if (requestingHighlighting)
            return GubbTestHost.Connection.ObserveTextEditorHighlighting(window, observedElement, request,
                found, wayland);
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
        ReferenceEquals(_menuSession, session) && IsCurrentContentMenuOpeningIdentity(opening);

    internal bool CanAdmitTestingComboBoxPopup(DropDownListSession session, ControlCoordinator coordinator,
        UiNativeInputFacts facts, bool surfaceVisible) => ReferenceEquals(_dropDownSession, session) && session.IsOpen &&
        _state == UiWindowState.Open && surfaceVisible && !_checkingClose && !_interactionsStopped && _nativeClosing is null &&
        !_dropDownActivationInProgress && !IsOwnerModalInputBlocked && !IsPromptInputBlocked &&
        !_retiredPopupCaptureGeneration.Keys.Any(retired => retired.HasConsumedReleases) &&
        _menuSession?.IsModal != true && _menuBarSession?.IsModal != true &&
        !IsMenuBarModeActive && !HasPendingMenuBarOpen && _menuKeyDebt is null && _dropDownKeyReleaseDebt.Count == 0 &&
        _dragDrop?.HasInputOperation != true && !coordinator.HasInputOwner && _toolTipAttempt is null && _toolTipOverlay is null &&
        !session.HasTestingPointerOwner && !session.HasConsumedReleases && _nativePointerCaptureOwner is null &&
        _promptPointerReleaseDebt.Count == 0 && _promptActionPointerReleaseDebt.Count == 0 &&
        facts.HostAlive && facts.Active && facts.KeyboardFocused && !facts.NativeGestureActive && !facts.NativeInputBlocked;

    internal bool CanAdmitTestingComboBoxDisclosure(ControlCoordinator coordinator, UiNativeInputFacts facts,
        bool surfaceVisible) => _state == UiWindowState.Open && surfaceVisible && !_checkingClose && !_interactionsStopped &&
        _nativeClosing is null && !_dropDownActivationInProgress && !IsOwnerModalInputBlocked && !IsPromptInputBlocked &&
        !IsPopupInputBlocked && _dropDownSession?.IsModal != true && _dropDownSession?.HasConsumedReleases != true &&
        _menuSession?.IsModal != true && _menuBarSession?.IsModal != true && _popupSession?.IsOpen != true &&
        !IsMenuBarModeActive && !HasPendingMenuBarOpen && _menuKeyDebt is null && _dropDownKeyReleaseDebt.Count == 0 &&
        _dragDrop?.HasInputOperation != true && !coordinator.HasInputOwner && _toolTipAttempt is null && _toolTipOverlay is null &&
        _promptPointerReleaseDebt.Count == 0 && _promptActionPointerReleaseDebt.Count == 0 &&
        facts.HostAlive && facts.Active && !facts.NativeGestureActive && !facts.NativeInputBlocked;

    internal bool CanAdmitTestingMenuEscape(ControlCoordinator coordinator, UiNativeInputFacts facts, bool surfaceVisible,
        ContextMenuSession activeSession, bool allowOpenSubmenu = false) =>
        (ReferenceEquals(activeSession, _menuBarOpenSession) ? _menuSession?.IsModal != true : _menuBarSession?.IsModal != true) &&
        _state == UiWindowState.Open && !_checkingClose && !_interactionsStopped && _nativeClosing is null &&
        !_dropDownActivationInProgress && !IsOwnerModalInputBlocked && !IsPromptInputBlocked && !IsPopupInputBlocked &&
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
        !IsPopupInputBlocked && _promptPointerReleaseDebt.Count == 0 && _promptActionPointerReleaseDebt.Count == 0 &&
        _dropDownSession?.IsModal != true && _menuSession?.IsModal != true && _menuBarSession?.IsModal != true &&
        _popupSession?.IsOpen != true && !IsMenuBarModeActive && !HasPendingMenuBarOpen && _menuKeyDebt is null &&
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
