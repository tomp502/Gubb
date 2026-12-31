using Gubb.UiPilot.Protocol;
using System.Diagnostics;
using System.Runtime.ExceptionServices;

namespace Gubb.UiPilot;

/// <summary>Runs the selected local Wayland actions over the authenticated child observation pipe.</summary>
internal sealed partial class LinuxGubbTestSession(Stream pipe, uint processId, string marker, TimeSpan actionTimeout,
    CancellationToken lifetime, Func<string, string> clean, LinuxUInputDevice input)
    : GubbTestSession(actionTimeout, lifetime, clean)
{
    private Exception? ReleasePointerIfHeld(ActionAttempt attempt, Exception? failure)
    {
        try
        {
            lock (InputGate)
            {
                if (input.IsPointerButtonDown)
                    input.PointerUp((attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
            }
        }
        catch (Exception cleanupError)
        {
            return failure is null ? cleanupError : new AggregateException(failure, cleanupError);
        }

        return failure;
    }

    private string? _windowId;
    private uint? _surfaceId;
    private string? _ownerWindowId;
    private uint? _ownerSurfaceId;
    private readonly Dictionary<string, (string WindowId, uint SurfaceId, string Title)> _dialogTargets = new(StringComparer.Ordinal);
    private TestingWaylandObservation? _wayland;
    private PointerMap? _map;
    private uint? _mapSurfaceId;
    private (int X, int Y)? _lastPointer;
    private bool _closeShortcutAttempted;
    private bool _pipeSynchronized = true;
    internal override bool PipeSynchronized => _pipeSynchronized;

    internal override async Task WaitForReadyAsync(CancellationToken token)
    {
        while (true)
        {
            TestingObservation observation = await ObserveAsync(new TestingRequest(), null, token).ConfigureAwait(false);
            if (observation is { Status: "ok", Window: { KeyboardFocused: true, InputBlocked: false } window,
                Wayland: { KeyboardEntered: true } wayland })
            {
                ValidateWindow(window, wayland);
                SaveWindowInfo(window, 0, processId);
                _ownerWindowId = window.Id;
                _ownerSurfaceId = wayland.SurfaceId;
                _wayland = wayland;
                return;
            }
            if (observation.Status is not ("not-ready" or "ok"))
                throw new InvalidOperationException($"Linux Wayland readiness returned '{observation.Status}'. {observation.Detail}");
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    protected override Task<TestingObservation> ExchangeAsync(TestingRequest request, CancellationToken token) =>
        ObservePipeAsync(request, token);

    internal Task CloseWaylandCompanionAsync(string title, CancellationToken token) =>
        StartActionAsync(new GubbTestStep("close authenticated Wayland companion", title), async (attempt, deadline) =>
        {
            TestingObservation registration = await ReadCompanionAsync(title, null, deadline).ConfigureAwait(false);

            TestingWaylandObservation registeredWayland = RequireWaylandCompanion(registration, title);
            TestingWindow registeredWindow = registration.Window!;
            string companionId = registeredWindow.Id;
            uint companionSurfaceId = registeredWayland.SurfaceId;
            if (companionId == _ownerWindowId || companionId == marker)
                throw new InvalidOperationException("The Wayland companion did not return a distinct authenticated registration.");

            Update(attempt, step => step with
            {
                Phase = "wait for exact Wayland companion keyboard focus",
                Status = "companion-registered",
                ObservedText = $"registration={companionId}; surface={companionSurfaceId}; focus pending"
            });

            TestingObservation before;
            while (true)
            {
                before = await ReadCompanionAsync(title, companionId, deadline).ConfigureAwait(false);
                TestingWaylandObservation currentWayland = RequireWaylandCompanion(before, title, companionId,
                    companionSurfaceId);
                RequireSafeCloseKeyboard(currentWayland.Keyboard);
                TestingWindow currentWindow = before.Window!;
                if (currentWindow.KeyboardFocused && !currentWindow.InputBlocked && currentWayland.KeyboardEntered)
                    break;

                await Task.Delay(ObservationInterval, deadline).ConfigureAwait(false);
            }

            lock (InputGate)
            {
                VerifyCanSendInput(deadline);
                input.PressCloseShortcut((attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
            }

            Update(attempt, step => step with
            {
                Phase = "GNOME compositor Wayland companion Alt+F4 close request",
                Status = "companion-close-requested",
                ObservedText = $"registration={companionId}; surface={companionSurfaceId}"
            });

            while (true)
            {
                TestingObservation retired = await ReadCompanionAsync(title, companionId, deadline)
                    .ConfigureAwait(false);
                if (retired.Status == "retired")
                    break;
                _ = RequireWaylandCompanion(retired, title, companionId, companionSurfaceId);

                await Task.Delay(ObservationInterval, deadline).ConfigureAwait(false);
            }

            TestingObservation owner = await WaitForOwnerFocusAsync(null, deadline).ConfigureAwait(false);
            Update(attempt, step => step with
            {
                Phase = "owner focus restored after Wayland companion retirement",
                Status = "companion-retired-owner-focus-restored",
                ObservedText = $"registration={companionId}; surface={companionSurfaceId}; " +
                    $"owner={owner.Window?.Id}; ownerSurface={owner.Wayland?.SurfaceId}; " +
                    $"keyboardFocused={owner.Window?.KeyboardFocused}; keyboardEntered={owner.Wayland?.KeyboardEntered}"
            });
        }, token);

    private static TestingWaylandObservation RequireWaylandCompanion(TestingObservation observation, string title,
        string? expectedId = null, uint? expectedSurfaceId = null)
    {
        if (observation.Status != "ok")
            throw new InvalidOperationException($"The Wayland companion did not return its exact authenticated registration ('{observation.Status}'). {observation.Detail}");

        if (observation.Window is not { Host: "Wayland", Handle: 0 } window || observation.Wayland is not { } wayland)
            throw new InvalidOperationException("The Wayland companion omitted its window or surface identity.");

        if (window.Title != title || string.IsNullOrEmpty(window.Id) || wayland.Marker != window.Id ||
            wayland.RequestedTitle != window.Id || wayland.TitleRevision != 0 || wayland.SurfaceId == 0)
            throw new InvalidOperationException("The Wayland companion title or authenticated surface identity changed.");

        if ((expectedId is not null && window.Id != expectedId) ||
            (expectedSurfaceId is uint surfaceId && wayland.SurfaceId != surfaceId))
            throw new InvalidOperationException("The authenticated Wayland companion identity or surface changed.");

        if (expectedId is null)
        {
            if (!Guid.TryParseExact(window.Id, "N", out Guid registrationId) ||
                registrationId.ToString("N") != window.Id)
                throw new InvalidOperationException("The Wayland companion registration is not a canonical GUID.");
        }

        return wayland;
    }

    protected override async Task<GubbTestScreenshot> CaptureScreenshotCoreAsync(
        GubbTestWindowGeometry expectedGeometry, ActionAttempt attempt, CancellationToken token)
    {
        if (expectedGeometry.Host != "Wayland" || expectedGeometry.Handle != 0 ||
            expectedGeometry.ProcessId != processId || _surfaceId is not > 0)
            throw new InvalidOperationException("Surface pixel capture requires the exact authenticated Wayland main window and process.");

        Update(attempt, step => step with { Phase = "capture rendered Wayland surface pixels" });
        bool binaryPayloadPending = false;
        try
        {
            var request = new TestingRequest
            {
                SurfaceScreenshotProtocol = TestingProtocol.SurfaceScreenshotProtocolName
            };
            TestingObservation observation;
            while (true)
            {
                observation = await ObservePipeAsync(request, token).ConfigureAwait(false);
                if (!IsLayoutWait(observation))
                    break;

                if (observation.Window is { } waitingWindow &&
                    (waitingWindow.Id != expectedGeometry.Id || waitingWindow.Host != "Wayland" ||
                     waitingWindow.Handle != 0 || waitingWindow.Renderer != expectedGeometry.Renderer))
                    throw new InvalidOperationException("The Wayland surface screenshot readiness wait changed the authenticated window.");
                if (observation.Wayland is { } waitingWayland && waitingWayland.SurfaceId != _surfaceId)
                    throw new InvalidOperationException("The Wayland surface screenshot readiness wait changed the authenticated surface.");

                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
            }

            binaryPayloadPending = observation.Status == "ok";
            if (observation.Status != "ok" || observation.Window is not { Host: "Wayland", Handle: 0 } window ||
                observation.Wayland is not { } wayland || observation.SurfaceScreenshot is not { } metadata)
                throw new InvalidOperationException($"Wayland surface screenshot returned '{observation.Status}'. {observation.Detail}");

            ValidateWindow(window, wayland);
            if (window.Id != expectedGeometry.Id || window.Renderer != expectedGeometry.Renderer ||
                window.Renderer is not ("Vulkan" or "OpenGL" or "Software") ||
                window.PixelWidth != expectedGeometry.PixelWidth || window.PixelHeight != expectedGeometry.PixelHeight ||
                (long)wayland.Geometry.SurfaceWidth * wayland.Geometry.BufferScale != expectedGeometry.PixelWidth ||
                (long)wayland.Geometry.SurfaceHeight * wayland.Geometry.BufferScale != expectedGeometry.PixelHeight ||
                metadata.Width != expectedGeometry.PixelWidth || metadata.Height != expectedGeometry.PixelHeight ||
                metadata.Format != "bgra8-premultiplied" ||
                metadata.ByteLength != checked(metadata.Width * metadata.Height * 4) ||
                metadata.ByteLength > TestingProtocol.MaximumSurfaceScreenshotBytes)
                throw new InvalidDataException("The rendered Wayland pixels do not match the authenticated surface geometry or pixel format.");

            var pixels = new byte[metadata.ByteLength];
            await TestingProtocol.ReadSurfacePixelsAsync(pipe, pixels, token).ConfigureAwait(false);
            binaryPayloadPending = false;
            return new GubbTestScreenshot(metadata.Width, metadata.Height, pixels,
                PremultipliedAlpha: true, RoundedFrameCorners: metadata.RoundedFrameCorners);
        }
        catch
        {
            if (binaryPayloadPending)
                _pipeSynchronized = false;
            throw;
        }
    }

    protected override Task<GubbTestWindowGeometry> ReadWindowGeometryCoreAsync(TestingWindow window,
        ActionAttempt attempt, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Update(attempt, step => step with { Phase = "verify committed Wayland main-window geometry" });

        if (_wayland is not { } wayland)
            throw new InvalidOperationException("The completed main-window observation omitted its Wayland surface geometry.");

        ValidateOwnerWindow(window, wayland);

        TestingWaylandGeometry native = wayland.Geometry;
        if (native.ConfigureGeneration <= 0 || native.SurfaceWidth <= 0 || native.SurfaceHeight <= 0 ||
            native.BufferScale <= 0)
            throw new InvalidOperationException("The completed Wayland surface has no positive committed configure geometry.");

        if (window.Handle != 0 || processId == 0 || window.Revision < 0 ||
            window.Scale != native.BufferScale || window.PixelWidth <= 0 || window.PixelHeight <= 0 ||
            (long)native.SurfaceWidth * native.BufferScale != window.PixelWidth ||
            (long)native.SurfaceHeight * native.BufferScale != window.PixelHeight)
            throw new InvalidOperationException("The completed Wayland surface does not match the window's scale and pixel dimensions.");

        if (!double.IsFinite(window.ContentWidth) || !double.IsFinite(window.ContentHeight) ||
            window.ContentWidth <= 0 || window.ContentHeight <= 0 ||
            native.ViewportWidth is not { } viewportWidth || native.ViewportHeight is not { } viewportHeight ||
            !double.IsFinite(viewportWidth) || !double.IsFinite(viewportHeight) || viewportWidth <= 0 ||
            viewportHeight <= 0 || viewportWidth != window.ContentWidth || viewportHeight != window.ContentHeight)
            throw new InvalidOperationException("The Wayland viewport does not match the committed content dimensions.");

        if (native.ContentX + native.ViewportX != window.ContentX ||
            native.ContentY + native.ViewportY != window.ContentY)
            throw new InvalidOperationException("The completed Wayland surface does not match the committed main-window geometry.");

        return Task.FromResult(new GubbTestWindowGeometry(window.Id, 0, processId, window.Host, window.Renderer,
            window.Frame, window.Scale, window.ContentWidth, window.ContentHeight, window.PixelWidth,
            window.PixelHeight, window.Revision) { ThemeAppearance = window.ThemeAppearance });
    }

    protected override void ObserveWindow(TestingRequest request, TestingObservation observation)
    {
        if (observation.Wayland is { } wayland)
        {
            if (request.OwnedWindow is { Operation: "scope" or "select" } ownedRequest &&
                observation.OwnedWindow is { } ownedScope)
            {
                ValidateOwnedWindow(ownedRequest, ownedScope, observation.Window, wayland);
                if (_mapSurfaceId != ownedScope.SurfaceId) _map = null;
                _windowId = ownedScope.WindowId;
                _surfaceId = ownedScope.SurfaceId;
                _wayland = wayland;
                return;
            }

            if (request.OwnedWindow is { Operation: "owner" } ownerRequest &&
                observation.OwnedWindow is { } ownerScope)
            {
                ValidateOwnedWindowOwner(ownerRequest, ownerScope, observation.Window, wayland);
                if (_mapSurfaceId != ownerScope.OwnerSurfaceId) _map = null;
                _windowId = _ownerWindowId;
                _surfaceId = ownerScope.OwnerSurfaceId;
                _wayland = wayland;
                return;
            }

            if (request.DialogProtocol == "gubb-dialog-v1" && observation.DialogToken is not null &&
                observation.Window is { } selectedWindow)
            {
                _windowId = selectedWindow.Id;
                _surfaceId = wayland.SurfaceId;
                _map = null;
                _mapSurfaceId = null;
                _wayland = wayland;
                return;
            }

            if (observation.Window is { } window && request.DialogToken is { } dialogToken &&
                _dialogTargets.TryGetValue(dialogToken, out var target))
            {
                ValidateDialogWindow(window, wayland, target);
                _windowId = target.WindowId;
                _surfaceId = target.SurfaceId;
                if (_mapSurfaceId != target.SurfaceId) _map = null;
                _wayland = wayland;
                return;
            }

            if (request.DialogToken is { } retiredToken &&
                _dialogTargets.TryGetValue(retiredToken, out var retiredTarget) &&
                observation.Window is null && wayland.SurfaceId == retiredTarget.SurfaceId &&
                wayland.Marker == retiredTarget.Title && wayland.RequestedTitle == retiredTarget.Title &&
                wayland.TitleRevision == 0)
            {
                _windowId = retiredTarget.WindowId;
                _surfaceId = retiredTarget.SurfaceId;
                if (_mapSurfaceId != retiredTarget.SurfaceId) _map = null;
                _wayland = wayland;
                return;
            }

            if (observation.Status == "not-ready" && observation.Window is null && _ownerSurfaceId is not null)
            {
                ValidateOwnerSurface(wayland);
                return;
            }

            if (observation.Window is { } ownerWindow)
            {
                ValidateOwnerWindow(ownerWindow, wayland);
                if (_mapSurfaceId != wayland.SurfaceId) _map = null;
                _windowId = ownerWindow.Id;
                _surfaceId = _ownerSurfaceId = wayland.SurfaceId;
                _wayland = wayland;
            }
            else
            {
                ValidateWayland(wayland);
            }
            _wayland = wayland;
        }
    }

    private void ValidateOwnedWindow(TestingOwnedWindowRequest request, TestingOwnedWindowScope scope,
        TestingWindow? window, TestingWaylandObservation wayland)
    {
        bool matchesRequest = request.Operation == "select" ? request.RootId == scope.RootId :
            MatchesOwnedScope(request, scope);
        if (!matchesRequest || scope.SurfaceId is not > 0 || scope.OwnerSurfaceId != _ownerSurfaceId ||
            scope.WindowId.Length == 0 || window is not { Host: "Wayland", Handle: 0 } ||
            window.Id != scope.WindowId || wayland.SurfaceId != scope.SurfaceId ||
            wayland.SurfaceId == scope.OwnerSurfaceId)
            throw new InvalidDataException("The scoped Wayland child or its authenticated owner identity changed.");
    }

    private void ValidateOwnedWindowOwner(TestingOwnedWindowRequest request, TestingOwnedWindowScope scope,
        TestingWindow? window, TestingWaylandObservation wayland)
    {
        if (!MatchesOwnedScope(request, scope) || scope.OwnerSurfaceId is not > 0 ||
            scope.OwnerSurfaceId != _ownerSurfaceId || scope.SurfaceId is not > 0 ||
            scope.SurfaceId == scope.OwnerSurfaceId || window is not { Host: "Wayland", Handle: 0 } ||
            window.Id != _ownerWindowId || wayland.SurfaceId != scope.OwnerSurfaceId)
            throw new InvalidDataException("The scoped Wayland owner or its authenticated child identity changed.");
    }

    private static bool MatchesOwnedScope(TestingOwnedWindowRequest request, TestingOwnedWindowScope scope) =>
        request.RootId == scope.RootId && request.RootIdentity == scope.RootIdentity &&
        request.RootAttachment == scope.RootAttachment && request.WindowId == scope.WindowId &&
        request.SurfaceId == scope.SurfaceId && request.OwnerSurfaceId == scope.OwnerSurfaceId;

    protected override bool SupportsOwnedDialogs => true;

    protected override void OnDialogSuperseded(string token) => _dialogTargets.Remove(token);

    protected override void OnDialogRetired(string token)
    {
        if (!_dialogTargets.Remove(token, out var retiredTarget) || _surfaceId != retiredTarget.SurfaceId)
            return;

        RestoreOwnerAfterRetirement();
    }

    protected override async Task OnOwnedWindowRetiredAsync(TestingOwnedWindowScope scope, ActionAttempt attempt,
        CancellationToken deadline)
    {
        if (scope.SurfaceId is not > 0 || scope.SurfaceId != _surfaceId || scope.WindowId != _windowId)
            throw new InvalidOperationException("The retired Wayland child no longer matches its pinned window.");

        if (scope.OwnerSurfaceId != _ownerSurfaceId || scope.WindowId == _ownerWindowId)
            throw new InvalidOperationException("The retired Wayland child no longer matches its pinned owner.");

        RestoreOwnerAfterRetirement();
        Update(attempt, step => step with
        {
            Phase = "wait for owner focus after child retirement",
            Status = "child-retired",
            ObservedText = $"ownerSurface={scope.OwnerSurfaceId}; childSurface={scope.SurfaceId}; focus pending"
        });
        await WaitForOwnerFocusAsync(attempt, deadline).ConfigureAwait(false);
    }

    private void RestoreOwnerAfterRetirement()
    {
        if (_ownerSurfaceId is not { } ownerSurface || _ownerWindowId is not { } ownerWindow)
            return;

        _windowId = ownerWindow;
        _surfaceId = ownerSurface;
        _map = null;
        _mapSurfaceId = null;
        _wayland = null;
    }

    protected override void VerifyDialogSelection(string token, TestingObservation observation)
    {
        if (observation.Window is not { Host: "Wayland", Handle: 0 } window ||
            observation.Wayland is not { SurfaceId: > 0, TitleRevision: 0 } wayland ||
            string.IsNullOrEmpty(window.Id) || window.Title != wayland.RequestedTitle ||
            wayland.Marker != wayland.RequestedTitle || _ownerSurfaceId is not { } ownerSurface ||
            wayland.SurfaceId == ownerSurface || _ownerWindowId is null)
            throw new InvalidOperationException("The selected dialog is not a distinct authenticated Wayland child surface.");

        _dialogTargets[token] = (window.Id, wayland.SurfaceId, window.Title);
        _windowId = window.Id;
        _surfaceId = wayland.SurfaceId;
        _map = null;
        _mapSurfaceId = null;
    }

    private void ValidateDialogWindow(TestingWindow window, TestingWaylandObservation wayland,
        (string WindowId, uint SurfaceId, string Title) expected)
    {
        if (window.Host != "Wayland" || window.Handle != 0 || window.Id != expected.WindowId ||
            window.Title != expected.Title || wayland.SurfaceId != expected.SurfaceId ||
            wayland.Marker != expected.Title || wayland.RequestedTitle != expected.Title || wayland.TitleRevision != 0)
            throw new InvalidOperationException("The scoped Wayland dialog changed its exact child title or surface identity.");
    }

    private void ValidateWayland(TestingWaylandObservation wayland)
    {
        if (wayland.SurfaceId == 0 || wayland.Marker != marker || wayland.RequestedTitle != marker || wayland.TitleRevision != 0 ||
            (_surfaceId is uint surface && surface != wayland.SurfaceId))
            throw new InvalidOperationException("The authenticated Linux observation does not belong to the launched Wayland surface.");
        _surfaceId = wayland.SurfaceId;
    }

    private void ValidateWindow(TestingWindow window, TestingWaylandObservation wayland)
    {
        ValidateWayland(wayland);
        if (window.Host != "Wayland" || window.Handle != 0 || window.Id.Length == 0 ||
            (_windowId is { } id && id != window.Id))
            throw new InvalidOperationException("The authenticated Linux observation does not belong to the launched Wayland window.");
        _windowId = window.Id;
    }

    private void ValidateOwnerWindow(TestingWindow window, TestingWaylandObservation wayland)
    {
        ValidateOwnerSurface(wayland);
        if (window.Host != "Wayland" || window.Handle != 0)
            throw new InvalidOperationException("The owner observation did not identify a Wayland window.");
        if (_ownerWindowId is { } expectedWindow && expectedWindow != window.Id)
            throw new InvalidOperationException("The owner observation changed window identity.");
        _ownerSurfaceId ??= wayland.SurfaceId;
        _ownerWindowId ??= window.Id;
    }

    private void ValidateOwnerSurface(TestingWaylandObservation wayland)
    {
        if (wayland.SurfaceId == 0 || wayland.Marker != marker || wayland.RequestedTitle != marker || wayland.TitleRevision != 0)
            throw new InvalidOperationException("The owner observation does not belong to the launched Wayland surface.");
        if (_ownerSurfaceId is uint expectedSurface && expectedSurface != wayland.SurfaceId)
            throw new InvalidOperationException("The owner observation changed Wayland surface identity.");
    }

    protected override async Task ClickAsync(string? id, string? dialogToken, string? dialogPart, string? dialogLabel,
        ActionAttempt attempt, CancellationToken token, bool requireMenuHeader = false,
        long? expectedMenuRegistrationId = null, long? expectedMenuAttachment = null,
        GubbTestDataGridCellLocator? dataGridCell = null)
    {
        if (dataGridCell is not null)
        {
            if (id is null)
                throw new InvalidOperationException("A DataGrid cell action requires its named grid.");
            await ClickDataGridCellAsync(id, dataGridCell, attempt, token).ConfigureAwait(false);
            return;
        }
        if (requireMenuHeader)
        {
            if (dialogToken is not null || expectedMenuRegistrationId is not { } registration ||
                expectedMenuAttachment is not { } attachment)
                throw new InvalidOperationException("The Wayland menu header has no current registered owner identity.");
            if (id is null)
                throw new InvalidOperationException("A menu header action requires its named menu.");
            await ClickMenuHeaderAsync(id, registration, attachment, attempt, token).ConfigureAwait(false);
            return;
        }
        await ClickCoreAsync(id, dialogToken, dialogPart, dialogLabel, attempt, token).ConfigureAwait(false);
    }

    protected override Task ClickPromptActionCoreAsync(GubbTestPromptAction action, ActionAttempt attempt,
        CancellationToken token) =>
        ClickCoreAsync("gubb-dialog-prompt-action", null, "PromptAction", action.Label, attempt, token, action);

    protected override async Task<GubbTestDialog> ClickAndWaitForDialogCoreAsync(string openerId,
        GubbTestDialogRole role, string exactTitle, ActionAttempt attempt, CancellationToken deadline)
    {
        await ClickCoreAsync(openerId, null, null, null, attempt, deadline, allowOwnerHandoff: true).ConfigureAwait(false);
        await RequireBlockedOwnerForDialogAsync(attempt, deadline).ConfigureAwait(false);
        return await WaitForDialogCoreAsync(role, exactTitle, attempt, deadline, reportDialogOpen: true).ConfigureAwait(false);
    }

    protected override async Task<GubbTestDialog> ActivateMenuRowAndWaitForDialogCoreAsync(string headerId,
        string exactLabel, GubbTestDialogRole role, string exactTitle, ActionAttempt attempt,
        CancellationToken deadline)
    {
        _ = await ActivateMenuRowCoreAsync(headerId, exactLabel, null, attempt, deadline, waitForOutcome: false)
            .ConfigureAwait(false);
        await RequireBlockedOwnerForDialogAsync(attempt, deadline).ConfigureAwait(false);
        return await WaitForDialogCoreAsync(role, exactTitle, attempt, deadline, reportDialogOpen: true).ConfigureAwait(false);
    }

    private async Task RequireBlockedOwnerForDialogAsync(ActionAttempt attempt, CancellationToken token)
    {
        TestingObservation owner = await ObserveAsync(new TestingRequest
        {
            WaylandKeyboardProtocol = TestingProtocol.WaylandKeyboardProtocolName
        }, attempt, token, allowBlocked: true, recordText: false).ConfigureAwait(false);
        if (!IsExactBlockedOwner(owner))
            throw new InvalidOperationException("The exact authenticated Wayland owner was not blocked by the opened dialog.");
    }

    private bool IsBlockedOwnerAfterLeave(TestingObservation observation, TestingWaylandObservation original)
    {
        if (observation is not { Status: "blocked" or "ok", Window: { Host: "Wayland", Handle: 0 } owner,
                Wayland: { } wayland } || owner.Id != _windowId)
            throw new InvalidOperationException("The authenticated Wayland owner changed during dialog handoff.");

        VerifySameSurfaceIdentity(original);
        if (!owner.InputBlocked && (!owner.KeyboardFocused || !wayland.KeyboardEntered))
            throw new InvalidOperationException("The Wayland owner lost focus before its dialog blocked input.");

        return owner.InputBlocked && !owner.KeyboardFocused && !wayland.KeyboardEntered;
    }

    private async Task ClickCoreAsync(string? id, string? dialogToken, string? dialogPart, string? dialogLabel,
        ActionAttempt attempt, CancellationToken token, GubbTestPromptAction? expectedPrompt = null,
        bool allowOwnerHandoff = false)
    {
        TestingObservation selected = await ResolveClickAsync(id, attempt, token, dialogToken, dialogPart, dialogLabel,
            expectedPrompt: expectedPrompt).ConfigureAwait(false);
        if (expectedPrompt is not null)
            ValidatePromptActionObservation(expectedPrompt, selected);
        if (selected is not { Status: "ok", Window: { } window, Wayland: { } wayland,
                Element: { Enabled: true, Visible: true, HitX: double hitX, HitY: double hitY } element } || element.Id != id)
            throw new InvalidOperationException("The selected Wayland element has no current eligible hit point.");
        PointerMap map = await CalibrateAsync(attempt, token, dialogToken,
            expectedPrompt is null ? null : selected).ConfigureAwait(false);
        selected = await ResolveClickAsync(id, attempt, token, dialogToken, dialogPart, dialogLabel,
            expectedPrompt: expectedPrompt).ConfigureAwait(false);
        if (expectedPrompt is not null)
            ValidatePromptActionObservation(expectedPrompt, selected);
        if (selected is not { Status: "ok", Window: { } currentWindow, Wayland: { } currentWayland,
                Element: { Enabled: true, Visible: true, HitX: double currentHitX, HitY: double currentHitY } currentElement } ||
            currentElement.Id != id || currentWindow.Id != window.Id)
            throw new InvalidOperationException("The selected Wayland element or owning window changed during local pointer calibration.");
        window = currentWindow;
        wayland = currentWayland;
        hitX = currentHitX;
        hitY = currentHitY;
        (int x, int y) = map.ToInput(hitX, hitY, currentWayland.Geometry);
        (TestingObservation before, double actualX, double actualY, TestingWaylandInputReceipt motion) =
            await ConfirmPointerTargetAsync(id, currentElement, hitX, hitY, window, wayland, attempt, token, x, y,
                dialogToken, dialogPart, dialogLabel, expectedPrompt)
            .ConfigureAwait(false);
        TestingWaylandObservation baseline = before.Wayland!;
        var evidence = new GubbTestWaylandInput("unconfirmed", baseline.InputSequence, 0x110,
            ToEvent(motion), []);
        Update(attempt, step => step with { Phase = "local Linux uinput click", LogicalHitX = actualX, LogicalHitY = actualY });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            VerifySameSurface(baseline);
            input.Click((attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
            _lastPointer = (x, y);
            Update(attempt, step => step with { WaylandInput = evidence });
        }
        bool allowBlockedPromptAdmission = expectedPrompt is not null && before.Window is { InputBlocked: true };
        bool allowBlockedPickerAdmission = dialogPart == "PickerOverwriteAction" &&
            before.Element is { PickerPromptActionCandidate: true, PickerPromptActionAdmitted: true };
        await ConfirmInputAsync(baseline, actualX, actualY, evidence, "pointer-button", attempt, token,
            [(0x110u, true), (0x110u, false)], allowBlockedAfterInput: true, dialogToken: dialogToken,
            allowRetiredAfterInput: dialogToken is not null,
            allowBlockedAtAdmission: allowBlockedPromptAdmission || allowBlockedPickerAdmission,
            allowOwnerHandoff: allowOwnerHandoff).ConfigureAwait(false);
    }

    private async Task<(TestingObservation Observation, double ActualX, double ActualY, TestingWaylandInputReceipt Motion)> ConfirmPointerTargetAsync(
        string? id, TestingElement selectedElement, double x, double y, TestingWindow window, TestingWaylandObservation wayland,
        ActionAttempt attempt, CancellationToken token, int inputX, int inputY, string? dialogToken,
        string? dialogPart, string? dialogLabel, GubbTestPromptAction? expectedPrompt = null)
    {
        Update(attempt, step => step with { Phase = "confirm local Wayland pointer mapping" });
        if (!window.KeyboardFocused && attempt.OwnedWindowScope is { } scope)
            await VerifyOwnedCounterpartFocusAsync(scope, attempt.OwnedWindowOwnerTarget, window, wayland, token)
                .ConfigureAwait(false);

        if (_lastPointer == (inputX, inputY))
        {
            int awayX = inputX <= 65279 ? inputX + 256 : inputX - 256;
            var away = await MoveAndObserveAsync(awayX, inputY, wayland, wayland.InputSequence, requireEntry: false, token,
                dialogToken, attempt).ConfigureAwait(false);
            wayland = away.Observation.Wayland ?? wayland;
        }
        var (moved, motion) = await MoveAndObserveAsync(inputX, inputY, wayland,
            wayland.InputSequence, requireEntry: true, token, dialogToken, attempt).ConfigureAwait(false);
        _lastPointer = (inputX, inputY);
        if (moved is not { Status: "ok", Window: { } current, Wayland: { PointerEntered: true } observed } ||
            current.Id != window.Id || current.KeyboardFocused != window.KeyboardFocused ||
            observed.KeyboardEntered != wayland.KeyboardEntered ||
            (!current.KeyboardFocused && attempt.OwnedWindowScope is null && !attempt.OwnedWindowOwnerTarget) ||
            current.PointerX is not double actualX || current.PointerY is not double actualY ||
            Math.Abs(actualX - x) > 1 || Math.Abs(actualY - y) > 1 || motion.ContentX is not double contentX ||
            motion.ContentY is not double contentY || Math.Abs(contentX - observed.Geometry.ViewportX - actualX) > 1 ||
            Math.Abs(contentY - observed.Geometry.ViewportY - actualY) > 1)
            throw new InvalidOperationException("The local Wayland pointer did not reach the selected point on the authenticated surface.");

        TestingRequest exactRequest;
        if (dialogPart is null)
        {
            exactRequest = new TestingRequest(id, actualX, actualY);
        }
        else
        {
            if (selectedElement.DialogPartIdentity is not { Length: > 0 } partIdentity)
                throw new InvalidDataException("The selected dialog part has no stable identity for its exact hit recheck.");
            exactRequest = attempt.ExactTarget is not null
                ? new TestingRequest(id, actualX, actualY)
                : ElementRequest(id!, dialogPart, dialogLabel, partIdentity, expectedPrompt?.ActionId) with
                {
                    X = actualX,
                    Y = actualY
                };
        }
        exactRequest = exactRequest with { AfterInputSequence = observed.InputSequence };
        TestingObservation exact;
        while (true)
        {
            exact = await ObserveTargetAsync(exactRequest, attempt, token, dialogToken: dialogToken).ConfigureAwait(false);
            if (ReadBatch(exact, observed.InputSequence).Length != 0)
                throw new InvalidOperationException("The Wayland pointer moved during the exact local hit recheck.");
            if (!IsLayoutWait(exact))
                break;

            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
        if (exact is not { Status: "ok", Window: { } exactWindow, Wayland: { PointerEntered: true } exactWayland,
                Element: { Enabled: true, Visible: true, HitX: double exactX, HitY: double exactY } target } ||
            exactWindow.Id != window.Id || expectedPrompt is not null && !SamePromptActionWindow(window, exactWindow) ||
            exactWindow.KeyboardFocused != window.KeyboardFocused ||
            exactWayland.KeyboardEntered != wayland.KeyboardEntered ||
            (!exactWindow.KeyboardFocused && attempt.OwnedWindowScope is null && !attempt.OwnedWindowOwnerTarget) ||
            target.Id != id || exactX != actualX || exactY != actualY ||
            exactWindow.PointerX != actualX || exactWindow.PointerY != actualY ||
            exactWayland.Geometry != observed.Geometry || target.Kind != selectedElement.Kind || target.Scope != selectedElement.Scope ||
            target.DialogPartIdentity != selectedElement.DialogPartIdentity ||
            target.Left != selectedElement.Left || target.Top != selectedElement.Top ||
            target.Width != selectedElement.Width || target.Height != selectedElement.Height)
            throw new InvalidOperationException("The delivered local Wayland point no longer hits the selected stable element.");

        bool admittedPickerOverwrite = dialogPart == "PickerOverwriteAction" &&
            target.PickerPromptActionCandidate == true && target.PickerPromptActionAdmitted == true;
        bool admittedPromptAction = dialogPart == "PromptAction" && expectedPrompt is not null &&
            target.PromptActionCandidate == true && target.PromptActionAdmitted == true &&
            target.PromptActionId == expectedPrompt.ActionId &&
            target.DialogPartIdentity == expectedPrompt.Identity;
        if (exactWindow.InputBlocked && !admittedPickerOverwrite && !admittedPromptAction)
            throw new InvalidOperationException("An input owner blocks the delivered local Wayland pointer target.");
        if (dialogPart == "PickerOverwriteAction" && !admittedPickerOverwrite)
            throw new InvalidOperationException("The exact current file-picker overwrite action no longer admits input.");
        if (dialogPart == "PromptAction" && !admittedPromptAction)
            throw new InvalidOperationException("The exact current blocking prompt action no longer admits input.");
        if (!exactWindow.KeyboardFocused && attempt.OwnedWindowScope is { } exactScope)
            await VerifyOwnedCounterpartFocusAsync(exactScope, attempt.OwnedWindowOwnerTarget,
                exactWindow, exactWayland, token).ConfigureAwait(false);
        VerifySameSurface(wayland);
        return (exact, actualX, actualY, motion);
    }

    private static void ValidatePromptActionObservation(GubbTestPromptAction expected, TestingObservation observation)
    {
        if (observation is not
            {
                Status: "ok",
                Window: { Host: "Wayland", Handle: 0 } window,
                Wayland: { SurfaceId: > 0 },
                Element:
                {
                    Id: "gubb-dialog-prompt-action",
                    Enabled: true,
                    Visible: true,
                    PromptActionCandidate: true,
                    PromptActionId: { } actionId,
                    DialogPartIdentity: { } identity
                } element
            } ||
            actionId != expected.ActionId || identity != expected.Identity ||
            !SamePromptActionWindow(expected.ObservationWindow, window) ||
            !SameTargetBounds(expected.ObservationElement, element) ||
            element.HitX != expected.ObservationElement.HitX ||
            element.HitY != expected.ObservationElement.HitY)
            throw new InvalidOperationException("The observed Wayland prompt action or its committed placement changed; no click was sent.");
    }

    private void RequirePromptCalibrationAdmission(TestingObservation observation)
    {
        if (observation is not
            {
                Status: "ok",
                Window: { Host: "Wayland", Handle: 0, KeyboardFocused: true } window,
                Wayland: { SurfaceId: > 0, KeyboardEntered: true } wayland,
                Element: { PromptActionCandidate: true, PromptActionId: { Length: > 0 }, DialogPartIdentity: { Length: > 0 } }
            } ||
            _ownerWindowId != window.Id || _ownerSurfaceId != wayland.SurfaceId)
            throw new InvalidOperationException("Pointer calibration requires the current authenticated blocking prompt and focused Wayland owner.");
        VerifySameSurface(wayland);
    }

    private async Task<(TestingObservation Observation, TestingWaylandInputReceipt Motion)> MoveAndObserveAsync(int x, int y,
        TestingWaylandObservation expected, long after, bool requireEntry, CancellationToken token,
        string? dialogToken = null, ActionAttempt? attempt = null, bool allowResizeConfigureAdvance = false)
    {
        token.ThrowIfCancellationRequested();
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            VerifySameSurface(expected, allowResizeConfigureAdvance);
            input.Move(x, y);
        }
        _lastPointer = (x, y);
        ActionAttempt? scopedAttempt = attempt is { OwnedWindowScope: not null } ||
            attempt?.AnchoredPopupRootIdentity is not null ? attempt : null;
        while (true)
        {
            TestingObservation observation = await ObserveAsync(new TestingRequest { AfterInputSequence = after }, scopedAttempt, token,
                dialogToken: dialogToken).ConfigureAwait(false);
            if (observation.Wayland is { } currentWayland)
            {
                VerifySameSurface(expected, allowResizeConfigureAdvance);
                if (TryGetUsableCurrentMotion(observation, expected, after, _windowId!, requireEntry,
                    out TestingWaylandInputReceipt motion, allowResizeConfigureAdvance))
                    return (observation, motion);
            }

            if (attempt is not null)
            {
                TestingWaylandObservation? observedWayland = observation.Wayland;
                TestingWaylandInputReceipt? lastReceipt = observedWayland?.Input?.Receipts.LastOrDefault();
                if (observedWayland?.Input?.Receipts.Length == 0) lastReceipt = null;

                string receipt = lastReceipt is { } currentReceipt
                    ? $"{currentReceipt.Kind}@{currentReceipt.Sequence} content=({currentReceipt.ContentX},{currentReceipt.ContentY}) viewport=({currentReceipt.Geometry.ViewportX},{currentReceipt.Geometry.ViewportY})"
                    : "none";
                string actual = "surface-viewport/projected=unavailable";
                if (lastReceipt is { } point && observedWayland is { } pointerObservation && observation.Window is { } window)
                {
                    double? viewportX = point.ContentX - pointerObservation.Geometry.ViewportX;
                    double? viewportY = point.ContentY - pointerObservation.Geometry.ViewportY;
                    actual = $"surface-viewport=({viewportX},{viewportY}) projected=({window.PointerX},{window.PointerY})";
                }
                string detail = $"Typed target motion: status={observation.Status}; expectedSequence>{after}; " +
                    $"currentSequence={observedWayland?.InputSequence}; lastReceipt={receipt}; " +
                    $"pointerEntered={observedWayland?.PointerEntered}; insideNativeContent={lastReceipt?.InsideNativeContent}; " +
                    $"insideViewport={lastReceipt?.InsideViewport}; {actual}.";
                string? boundedDetail = CleanNullable(detail);
                if (boundedDetail is { Length: > 512 }) boundedDetail = boundedDetail[..512];

                lock (InputGate)
                {
                    attempt.Step = attempt.Step with { Status = CleanNullable(observation.Status) };
                    attempt.LastObservationDetail = boundedDetail;
                }
            }
            if (observation.Status is not ("ok" or "not-ready"))
                throw new InvalidOperationException($"Local pointer mapping observation returned '{observation.Status}'. {observation.Detail}");
            if (observation.Wayland?.Input is { } inputBatch && inputBatch.Status != "ok")
                throw new InvalidOperationException($"Local pointer mapping input receipts returned '{inputBatch.Status}'.");
            if (observation.Status == "ok" && observation.Wayland?.Input is not { Status: "ok" })
                throw new InvalidOperationException("Wayland input receipts were unavailable during local pointer mapping.");
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    private async Task<TestingWaylandObservation> MoveAwayIfAlreadyAtAsync(int x, int y,
        TestingWaylandObservation expected, ActionAttempt attempt, CancellationToken token,
        string? dialogToken = null)
    {
        if (_lastPointer != (x, y)) return expected;

        int awayX = x <= 65279 ? x + 256 : x - 256;
        var away = await MoveAndObserveAsync(awayX, y, expected, expected.InputSequence,
            requireEntry: false, token, dialogToken, attempt).ConfigureAwait(false);
        if (away.Observation is not
            { Status: "ok", Window: { } window, Wayland: { } wayland } ||
            window.Id != _windowId || wayland.SurfaceId != expected.SurfaceId)
            throw new InvalidOperationException("The authenticated Wayland window changed while moving away from a repeated pointer point.");

        return wayland;
    }

    private bool TryGetUsableCurrentMotion(TestingObservation observation, TestingWaylandObservation expected,
        long after, string windowId, bool requireEntry, out TestingWaylandInputReceipt motion,
        bool allowResizeConfigureAdvance = false)
    {
        motion = default;
        if (observation.Wayland is not { Input: { Status: "ok" } } wayland) return false;
        TestingWaylandInputReceipt[] batch = ReadBatch(observation, after,
            validateGeometry: !allowResizeConfigureAdvance);
        if (allowResizeConfigureAdvance &&
            batch.Any(receipt => !HasSameGeometryAfterConfigureAdvance(expected.Geometry, receipt.Geometry)))
            throw new InvalidOperationException("The Wayland pointer receipt changed surface geometry during resize re-entry.");
        TestingWaylandInputReceipt? latestPointer = null;
        foreach (TestingWaylandInputReceipt receipt in batch)
        {
            if (receipt.Kind is "pointer-enter" or "pointer-motion" or "pointer-leave")
            {
                latestPointer = receipt;
                continue;
            }

            if (allowResizeConfigureAdvance && receipt.Kind is ("keyboard-enter" or "keyboard-leave"))
                continue;

            throw new InvalidOperationException("Unexpected input changed during local pointer movement.");
        }
        if (latestPointer is not { } latest || observation.Status != "ok" ||
            observation.Window is not { } window || window.Id != windowId)
            return false;

        VerifySameSurface(expected, allowResizeConfigureAdvance);
        motion = latest;
        if (latest.Kind == "pointer-leave")
            return !requireEntry && !wayland.PointerEntered;

        bool inside = latest.InsideNativeContent == true && latest.InsideViewport == true;
        if (!inside) return !requireEntry;
        if (!wayland.PointerEntered || window.PointerX is not { } pointerX || window.PointerY is not { } pointerY ||
            latest.ContentX is not { } contentX || latest.ContentY is not { } contentY ||
            contentX - wayland.Geometry.ViewportX != pointerX || contentY - wayland.Geometry.ViewportY != pointerY)
            return false;

        return true;
    }

    private async Task<PointerMap> CalibrateAsync(ActionAttempt attempt, CancellationToken token, string? dialogToken = null,
        TestingObservation? resolvedPromptObservation = null)
    {
        if (_map is { } current && _mapSurfaceId == _surfaceId)
        {
            if (resolvedPromptObservation is not null)
                RequirePromptCalibrationAdmission(resolvedPromptObservation);
            return current;
        }
        TestingObservation initial;
        TestingWindow window;
        TestingWaylandObservation wayland;
        while (true)
        {
            initial = resolvedPromptObservation ??
                await ObserveAsync(new TestingRequest(), attempt, token, dialogToken: dialogToken).ConfigureAwait(false);
            bool freshObservation = resolvedPromptObservation is null;
            bool layoutStillPending = freshObservation && IsLayoutWait(initial);
            bool dialogStillPending = freshObservation && initial.Status == "not-ready" && dialogToken is not null;
            if (layoutStillPending || dialogStillPending)
            {
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }
            if (initial is not { Status: "ok", Window: { } currentWindow, Wayland: { } currentWayland })
                throw new InvalidOperationException("The authenticated Wayland window is not ready for pointer calibration; no input was sent.");
            if (currentWindow.Id != _windowId)
                throw new InvalidOperationException("The authenticated Wayland pointer target changed before calibration.");
            if (resolvedPromptObservation is not null)
                RequirePromptCalibrationAdmission(resolvedPromptObservation);
            else if (currentWindow.InputBlocked)
                throw new InvalidOperationException("An input owner blocks the authenticated Wayland pointer target.");
            bool mayCalibrateUnfocusedOwnedWindow = attempt.OwnedWindowScope is not null &&
                !currentWindow.KeyboardFocused && !currentWayland.KeyboardEntered;
            if (currentWindow.KeyboardFocused && currentWayland.KeyboardEntered || mayCalibrateUnfocusedOwnedWindow)
            {
                if (mayCalibrateUnfocusedOwnedWindow && attempt.OwnedWindowScope is { } scope)
                    await VerifyOwnedCounterpartFocusAsync(scope, attempt.OwnedWindowOwnerTarget,
                        currentWindow, currentWayland, token).ConfigureAwait(false);
                window = currentWindow;
                wayland = currentWayland;
                break;
            }
            if (dialogToken is null)
                throw new InvalidOperationException("The authenticated Wayland window is not focused; no local pointer input was sent.");
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
        // After a right-edge resize the surface may no longer cover the desktop centre.
        // Move just left of the last point. Sending the same coordinate can give no motion receipt.
        (int X, int Y)? nearPointer = _lastPointer is { } last
            ? (last.X >= 256 ? last.X - 256 : last.X + 256, last.Y)
            : null;
        var acquisitionPoints = new (int X, int Y)?[]
        {
            nearPointer, (32768, 32768), (34816, 32768), (30720, 32768), (32768, 30720), (32768, 34816)
        };
        // A centred child can cover both the last pointer position and the centre probes.
        if (attempt.OwnedWindowScope is not null && attempt.OwnedWindowOwnerTarget)
            acquisitionPoints = [.. acquisitionPoints, (20480, 32768)];

        (TestingObservation Observation, TestingWaylandInputReceipt Motion, int X, int Y)? first = null;
        long cursor = wayland.InputSequence;
        foreach (var point in acquisitionPoints)
        {
            if (point is not { } candidate)
                continue;

            (int x, int y) = candidate;
            token.ThrowIfCancellationRequested();
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                VerifySameSurface(wayland);
                input.Move(x, y);
            }
            _lastPointer = (x, y);
            var sample = await WaitForAcquisitionMotionAsync(wayland, cursor, window.Id, token, dialogToken, attempt).ConfigureAwait(false);
            if (_wayland is { Input: { Status: "ok" } } validatedWayland)
                cursor = validatedWayland.InputSequence;
            if (sample is { } acquired)
            {
                first = (acquired.Observation, acquired.Motion, x, y);
                wayland = acquired.Observation.Wayland!;
                break;
            }
        }
        if (first is not { } origin || origin.Observation.Window is not { } originWindow ||
            originWindow.PointerX is not { } originX || originWindow.PointerY is not { } originY ||
            origin.Motion.ContentX is not { } originContentX || origin.Motion.ContentY is not { } originContentY ||
            origin.Observation.Wayland is not { } originWayland ||
            originContentX - originWayland.Geometry.ViewportX != originX ||
            originContentY - originWayland.Geometry.ViewportY != originY)
            throw new InvalidOperationException("Bounded movement-only probes did not enter the authenticated Wayland surface.");

        int xDelta = originX < originWindow.ContentWidth / 2 ? 256 : -256;
        int yDelta = originY < originWindow.ContentHeight / 2 ? 256 : -256;
        int xProbe = origin.X + xDelta;
        int yProbe = origin.Y + yDelta;
        if ((uint)xProbe > 65535 || (uint)yProbe > 65535)
            throw new InvalidOperationException("The Wayland surface has no room for separated local pointer mapping probes.");
        (TestingObservation anchorObservation, TestingWaylandInputReceipt anchorMotion) = await MoveAndObserveAsync(xProbe, origin.Y,
            originWayland, originWayland.InputSequence, requireEntry: true, token, dialogToken, attempt).ConfigureAwait(false);
        (TestingObservation xObservation, TestingWaylandInputReceipt xMotion) = await MoveAndObserveAsync(origin.X, origin.Y,
            anchorObservation.Wayland!, anchorObservation.Wayland!.InputSequence, requireEntry: true, token, dialogToken, attempt).ConfigureAwait(false);
        (TestingObservation yObservation, TestingWaylandInputReceipt yMotion) = await MoveAndObserveAsync(origin.X, yProbe,
            xObservation.Wayland!, xObservation.Wayland!.InputSequence, requireEntry: true, token, dialogToken, attempt).ConfigureAwait(false);
        if (anchorObservation.Window is not { } anchorWindow ||
            anchorObservation.Wayland is not { } anchorWayland ||
            xObservation.Window is not { } xWindow || yObservation.Window is not { } yWindow ||
            xObservation.Wayland is not { } xWayland || yObservation.Wayland is not { } yWayland ||
            anchorWindow.PointerX is not { } anchorSurface || anchorWindow.PointerY is not { } anchorPointerY ||
            xWindow.PointerX is not { } xSurface || xWindow.PointerY is not { } xPointerY ||
            yWindow.PointerX is not { } yPointerX || yWindow.PointerY is not { } ySurface ||
            anchorMotion.ContentX is not { } anchorContentX || anchorMotion.ContentY is not { } anchorContentY ||
            xMotion.ContentX is not { } xContentX || xMotion.ContentY is not { } xContentY ||
            yMotion.ContentX is not { } yContentX || yMotion.ContentY is not { } yContentY ||
            anchorContentX - anchorWayland.Geometry.ViewportX != anchorSurface ||
            anchorContentY - anchorWayland.Geometry.ViewportY != anchorPointerY ||
            xContentX - xWayland.Geometry.ViewportX != xSurface ||
            xContentY - xWayland.Geometry.ViewportY != xPointerY ||
            yContentX - yWayland.Geometry.ViewportX != yPointerX ||
            yContentY - yWayland.Geometry.ViewportY != ySurface ||
            Math.Abs(xPointerY - anchorPointerY) > 1 ||
            Math.Abs(yPointerX - xSurface) > 1 ||
            Math.Abs(xContentY - anchorContentY) > 1 ||
            Math.Abs(yContentX - xContentX) > 1)
            throw new InvalidOperationException($"The separated local pointer probes did not return current surface-local positions. " +
                $"origin input=({origin.X},{origin.Y}) content=({originContentX:R},{originContentY:R}) geometry={originWayland.Geometry}; " +
                $"anchor input=({xProbe},{origin.Y}) receipt={FormatProbe(anchorMotion)} projected=({anchorObservation.Window?.PointerX},{anchorObservation.Window?.PointerY}) geometry={anchorObservation.Wayland?.Geometry}; " +
                $"X input=({origin.X},{origin.Y}) receipt={FormatProbe(xMotion)} projected=({xObservation.Window?.PointerX},{xObservation.Window?.PointerY}) geometry={xObservation.Wayland?.Geometry}; " +
                $"Y input=({origin.X},{yProbe}) receipt={FormatProbe(yMotion)} projected=({yObservation.Window?.PointerX},{yObservation.Window?.PointerY}) geometry={yObservation.Wayland?.Geometry}.");
        double xScale = (xContentX - anchorContentX) / (origin.X - xProbe);
        double yScale = (yContentY - xContentY) / (yProbe - origin.Y);
        if (!double.IsFinite(xScale) || !double.IsFinite(yScale) || Math.Abs(xScale) < 0.000001 || Math.Abs(yScale) < 0.000001)
            throw new InvalidOperationException($"The movement-only local Wayland mapping probes were not separable on both axes. " +
                $"origin input=({origin.X},{origin.Y}) content=({originContentX:R},{originContentY:R}) geometry={originWayland.Geometry}; " +
                $"anchor input=({xProbe},{origin.Y}) receipt={FormatProbe(anchorMotion)} geometry={anchorObservation.Wayland?.Geometry}; " +
                $"X input=({origin.X},{origin.Y}) receipt={FormatProbe(xMotion)} geometry={xObservation.Wayland?.Geometry}; " +
                $"Y input=({origin.X},{yProbe}) receipt={FormatProbe(yMotion)} geometry={yObservation.Wayland?.Geometry}.");
        _map = new PointerMap(xScale, yScale,
            xContentX - origin.X * xScale, xContentY - origin.Y * yScale);
        _mapSurfaceId = wayland.SurfaceId;
        _lastPointer = (origin.X, yProbe);
        return _map;

        static string FormatProbe(TestingWaylandInputReceipt receipt) =>
            $"{receipt.Kind}@{receipt.Sequence} serial={receipt.Serial?.ToString() ?? "none"} " +
            $"time={receipt.Time?.ToString() ?? "none"} content=({receipt.ContentX?.ToString("R") ?? "none"},{receipt.ContentY?.ToString("R") ?? "none"})";
    }

    private async Task VerifyOwnedCounterpartFocusAsync(TestingOwnedWindowScope scope, bool targetIsOwner,
        TestingWindow targetWindow, TestingWaylandObservation targetWayland, CancellationToken token)
    {
        string operation = targetIsOwner ? "scope" : "owner";
        var request = new TestingRequest
        {
            OwnedWindow = new TestingOwnedWindowRequest(operation, scope.RootId, scope.RootIdentity,
                scope.RootAttachment, scope.WindowId, scope.Handle, scope.SurfaceId,
                scope.OwnerHandle, scope.OwnerSurfaceId)
        };

        try
        {
            while (true)
            {
                TestingObservation counterpart = await ObserveAsync(request, null, token, recordText: false)
                    .ConfigureAwait(false);
                if (counterpart.Status == "not-ready")
                {
                    await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                    continue;
                }

                string expectedId = targetIsOwner ? scope.WindowId : _ownerWindowId ?? string.Empty;
                uint? expectedSurface = targetIsOwner ? scope.SurfaceId : scope.OwnerSurfaceId;
                if (counterpart is not
                    {
                        Status: "ok",
                        Window: { InputBlocked: false, KeyboardFocused: true } window,
                        Wayland: { KeyboardEntered: true, SurfaceId: > 0 } wayland,
                        OwnedWindow: { } observedScope
                    } || observedScope != scope || window.Id != expectedId || wayland.SurfaceId != expectedSurface)
                    throw new InvalidOperationException("The exact paired Wayland window did not retain keyboard focus before pointer input.");

                return;
            }
        }
        finally
        {
            _windowId = targetWindow.Id;
            _surfaceId = targetWayland.SurfaceId;
            _wayland = targetWayland;
        }
    }

    private async Task<(TestingObservation Observation, TestingWaylandInputReceipt Motion)?> WaitForAcquisitionMotionAsync(
        TestingWaylandObservation expected, long after, string windowId, CancellationToken token, string? dialogToken,
        ActionAttempt attempt)
    {
        var deadline = Stopwatch.StartNew();
        ActionAttempt? scopedAttempt = attempt.OwnedWindowScope is not null ||
            attempt.AnchoredPopupRootIdentity is not null ? attempt : null;
        while (deadline.Elapsed < TimeSpan.FromMilliseconds(250))
        {
            TestingObservation observation = await ObserveAsync(new TestingRequest { AfterInputSequence = after }, scopedAttempt, token,
                dialogToken: dialogToken)
                .ConfigureAwait(false);
            if (observation.Wayland is { } wayland)
            {
                VerifySameSurface(expected);
                if (wayland.Input is { Status: "ok" })
                {
                    if (TryGetUsableCurrentMotion(observation, expected, after, windowId, requireEntry: true,
                        out TestingWaylandInputReceipt motion))
                    {
                        return (observation, motion);
                    }
                }
                else if (wayland.Input is { } inputBatch)
                    throw new InvalidOperationException($"Local pointer acquisition input receipts returned '{inputBatch.Status}'.");
                else if (observation.Status == "ok")
                    throw new InvalidOperationException("Wayland input receipts were unavailable during local pointer calibration.");
            }
            if (observation.Status is not ("ok" or "not-ready"))
                throw new InvalidOperationException($"Local pointer acquisition returned '{observation.Status}'. {observation.Detail}");
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
        return null;
    }

    protected override async Task PressAsync(GubbTestKey key, ushort code, string? dialogToken, ActionAttempt attempt,
        CancellationToken token, Action? beforeDelivery = null)
    {
        TestingObservation before = await ObserveKeyboardReadyAsync(null, attempt, token, dialogToken).ConfigureAwait(false);
        TestingWaylandObservation wayland = before.Wayland!;
        uint evdev = ResolveKey(key, wayland.Keyboard!);
        var expectedEvents = new (uint Code, bool Down)[] { (evdev, true), (evdev, false) };
        var evidence = new GubbTestWaylandInput("unconfirmed", wayland.InputSequence, evdev, null, []);
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            VerifySameSurface(wayland);
            beforeDelivery?.Invoke();
            input.Press(evdev, (attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
            Update(attempt, step => step with { Phase = "local Linux uinput key", WaylandInput = evidence });
        }
        await ConfirmInputAsync(wayland, null, null, evidence, "keyboard-key", attempt, token, expectedEvents,
            dialogToken: dialogToken, allowRetiredAfterInput: dialogToken is not null,
            allowEscapeKeyDownRetirement: dialogToken is not null && key == GubbTestKey.Escape)
            .ConfigureAwait(false);
    }

    protected override async Task HoldKeyCoreAsync(GubbTestKey key, TimeSpan duration, string? dialogToken,
        ActionAttempt attempt, CancellationToken token)
    {
        _ = await HoldKeyCoreAsync(key, duration, dialogToken, null, attempt, token).ConfigureAwait(false);
    }

    protected override async Task HoldShiftRightCoreAsync(TimeSpan duration, ActionAttempt attempt,
        CancellationToken token)
    {
        _ = await HoldKeyCoreAsync(GubbTestKey.Right, duration, null, null, attempt, token,
            holdShift: true).ConfigureAwait(false);
    }

    protected override async Task<GubbTestAnchoredPopupScope> HoldKeyIntoAnchoredPopupCoreAsync(GubbTestKey key,
        TimeSpan duration, string focusedElementId, ActionAttempt attempt, CancellationToken token) =>
        await HoldKeyCoreAsync(key, duration, null, focusedElementId, attempt, token).ConfigureAwait(false) ??
        throw new InvalidOperationException("The expected anchored popup was not admitted while the key was held.");

    private async Task<GubbTestAnchoredPopupScope?> HoldKeyCoreAsync(GubbTestKey key, TimeSpan duration,
        string? dialogToken, string? expectedFocusedElementId, ActionAttempt attempt, CancellationToken token,
        bool holdShift = false)
    {
        if (dialogToken is not null)
            throw new NotSupportedException("Held key input is currently supported only for the main Wayland window.");

        TestingExactTargetReference? exactComboBoxTarget = attempt.ExactTarget?.ComboBoxOwner is not null
            ? attempt.ExactTarget
            : null;
        bool allowComboBoxEditorKeyboard = exactComboBoxTarget is not null;
        TestingObservation before = exactComboBoxTarget is null
            ? await ObserveKeyboardReadyAsync(null, attempt, token).ConfigureAwait(false)
            : await ObserveKeyboardReadyAsync(null, attempt, token,
                textTargetKind: "TextBox", allowComboBoxEditorKeyboard: true).ConfigureAwait(false);
        TestingWaylandObservation wayland = before.Wayland!;
        if (exactComboBoxTarget is not null)
            ValidateExactComboBoxEditorHold(before, wayland, exactComboBoxTarget);
        uint evdev = ResolveKey(key, wayland.Keyboard!, holdShift ? 0xFF53u : null);
        uint? modifierEvdev = holdShift ? ResolveModifierCode(wayland.Keyboard!, 0xFFE1u) : null;
        var evidence = new GubbTestWaylandInput("unconfirmed", wayland.InputSequence, evdev, null, []);
        Exception? failure = null;
        Task holdTimer;
        Task? pendingAdmission = null;
        long heldKeyStarted = 0;
        long? heldKeyReleasedAt = null;
        long? firstPopupFocusedAt = null;

        try
        {
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                VerifySameSurface(wayland);
                if (modifierEvdev is uint shiftCode)
                    input.KeyDownSequence([shiftCode, evdev],
                        (attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
                else
                    input.KeyDown(evdev, (attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
                heldKeyStarted = Stopwatch.GetTimestamp();
                holdTimer = Task.Delay(duration, token);
                Update(attempt, step => step with { Phase = "local Linux uinput held key down", WaylandInput = evidence });
            }

            long receiptAfter = wayland.InputSequence;
            while (true)
            {
                if (holdTimer.IsCompleted)
                {
                    heldKeyReleasedAt = ReleaseHeldInput(evdev, modifierEvdev, attempt);
                    break;
                }

                Task<bool> admission = VerifyHeldKeyAdmissionAsync(wayland, evdev, modifierEvdev, receiptAfter,
                    holdTimer, attempt, token, expectedFocusedElementId);
                Task completed = await Task.WhenAny(holdTimer, admission).ConfigureAwait(false);
                if (completed == holdTimer)
                {
                    pendingAdmission = admission;
                    heldKeyReleasedAt = ReleaseHeldInput(evdev, modifierEvdev, attempt);
                    pendingAdmission = null;
                }

                bool popupFocused = await admission.ConfigureAwait(false);
                if (popupFocused && firstPopupFocusedAt is null)
                {
                    long observedAt = Stopwatch.GetTimestamp();
                    bool beforeReleaseDeadline = !holdTimer.IsCompleted &&
                        Stopwatch.GetElapsedTime(heldKeyStarted, observedAt) <= duration;
                    if (beforeReleaseDeadline) firstPopupFocusedAt = observedAt;
                }

                if (completed == holdTimer) break;

                Task pollInterval = Task.Delay(ObservationInterval, token);
                completed = await Task.WhenAny(holdTimer, pollInterval).ConfigureAwait(false);
                if (completed == holdTimer)
                {
                    heldKeyReleasedAt = ReleaseHeldInput(evdev, modifierEvdev, attempt);
                    break;
                }

                await pollInterval.ConfigureAwait(false);
            }

            TimeSpan? popupFocusOverlap = firstPopupFocusedAt is long popupFocusedAt &&
                heldKeyReleasedAt is long keyReleasedAt
                ? Stopwatch.GetElapsedTime(popupFocusedAt, keyReleasedAt)
                : null;
            if (expectedFocusedElementId is not null &&
                (popupFocusOverlap is not TimeSpan measuredOverlap || measuredOverlap < TimeSpan.FromMilliseconds(250)))
                throw new InvalidOperationException(
                    "The exact anchored popup target was not focused for 250 ms before the held-key release deadline.");

            var expectedEvents = modifierEvdev is uint heldShiftCode
                ? new (uint Code, bool Down)[]
                {
                    (heldShiftCode, true), (evdev, true), (evdev, false), (heldShiftCode, false)
                }
                : [(evdev, true), (evdev, false)];
            await ConfirmInputAsync(wayland, null, null, evidence, "keyboard-key", attempt, token,
                expectedEvents, expectedFocusedElementId,
                allowBlockedAfterInput: allowComboBoxEditorKeyboard,
                allowBlockedAtAdmission: allowComboBoxEditorKeyboard && before.Window?.InputBlocked == true &&
                    before.ComboBoxEditorKeyboardAdmitted == true,
                requireExactComboBoxEditorKeyboardAdmission: allowComboBoxEditorKeyboard).ConfigureAwait(false);

            if (expectedFocusedElementId is null) return null;
            long rootIdentity = attempt.AnchoredPopupRootIdentity ??
                throw new InvalidOperationException("The expected anchored popup did not produce a pinned opening identity.");
            Update(attempt, step => step with
            {
                ObservedText = CleanNullable(
                    $"popupRoot={rootIdentity}; focusedElement={expectedFocusedElementId}; overlapMs={popupFocusOverlap!.Value.TotalMilliseconds:F0}")
            });
            return new GubbTestAnchoredPopupScope(this, rootIdentity);
        }
        catch (Exception error)
        {
            failure = error;
        }
        finally
        {
            try
            {
                _ = ReleaseHeldInput(evdev, modifierEvdev, attempt,
                    "release Linux uinput held keys after failure");
            }
            catch (Exception releaseError)
            {
                failure = failure is null
                    ? releaseError
                    : new AggregateException("Wayland held-key input and key release both failed.", failure, releaseError);
            }

            if (pendingAdmission is { } admissionToDrain)
            {
                try
                {
                    await admissionToDrain.ConfigureAwait(false);
                }
                catch (Exception admissionError)
                {
                    failure = failure is null
                        ? admissionError
                        : new AggregateException("Wayland held-key input and its pending observation both failed.",
                            failure, admissionError);
                }
            }
        }

        ExceptionDispatchInfo.Capture(failure!).Throw();
        throw new InvalidOperationException("Unreachable held-key completion.");
    }
    private long? ReleaseHeldInput(uint heldKey, uint? heldModifier, ActionAttempt attempt,
        string phase = "local Linux uinput held key up")
    {
        uint[] heldCodes = heldModifier is uint modifier ? [modifier, heldKey] : [heldKey];
        Exception? failure = null;
        long? releasedAt = null;
        lock (InputGate)
        {
            if (!heldCodes.Any(input.IsKeyDown))
                return null;

            try
            {
                Update(attempt, step => step with { Phase = phase });
            }
            catch (Exception error)
            {
                failure = error;
            }

            try
            {
                input.ReleaseHeldKeySequence(heldCodes,
                    (attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
                releasedAt = Stopwatch.GetTimestamp();
            }
            catch (Exception error)
            {
                failure = failure is null
                    ? error
                    : new AggregateException("The held Wayland input could not be recorded or released.", failure, error);
            }
        }

        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
        return releasedAt;
    }

    private async Task<bool> VerifyHeldKeyAdmissionAsync(TestingWaylandObservation expected, uint heldKey,
        uint? heldModifier, long receiptAfter, Task holdTimer, ActionAttempt attempt, CancellationToken token,
        string? expectedFocusedElementId = null)
    {
        TestingObservation observation;
        bool focusedPopup = false;
        TestingExactTargetReference? exactComboBoxTarget = attempt.ExactTarget is { ComboBoxOwner: not null } target
            ? target
            : null;
        if (exactComboBoxTarget is not null)
        {
            observation = await ObserveTargetAsync(new TestingRequest(null)
            {
                WaylandKeyboardProtocol = TestingProtocol.WaylandKeyboardProtocolName,
                AfterInputSequence = receiptAfter,
                ControlStateProtocol = TestingProtocol.ControlStateProtocolName
            }, attempt, token, recordText: false, allowComboBoxEditorKeyboard: true).ConfigureAwait(false);
            ValidateExactComboBoxEditorHold(observation, expected, exactComboBoxTarget);
        }
        else if (expectedFocusedElementId is null)
        {
            observation = await ObserveAsync(new TestingRequest
            {
                WaylandKeyboardProtocol = TestingProtocol.WaylandKeyboardProtocolName,
                AfterInputSequence = receiptAfter
            }, attempt, token).ConfigureAwait(false);
            ValidateOrdinaryHeldKeyWindow(observation, expected);
        }
        else
        {
            if (attempt.AnchoredPopupRootIdentity is null)
            {
                observation = await ObserveAsync(new TestingRequest
                {
                    WaylandKeyboardProtocol = TestingProtocol.WaylandKeyboardProtocolName,
                    AfterInputSequence = receiptAfter
                }, attempt, token, allowBlocked: true, recordText: false).ConfigureAwait(false);
                VerifySameSurfaceIdentity(expected);

                bool ownerBlocked = observation.Status == "blocked" || observation.Window?.InputBlocked == true;
                if (!ownerBlocked)
                {
                    ValidateOrdinaryHeldKeyWindow(observation, expected);
                    return ValidateHeldKeyAdmission(observation, expected, heldKey, heldModifier, receiptAfter,
                        holdTimer.IsCompleted, expectedFocusedElementId, popupFocused: false);
                }

                TestingObservation discovery = await ObserveAsync(new TestingRequest
                {
                    AnchoredPopupRootIdentity = 0
                }, attempt, token, allowBlocked: true, recordText: false).ConfigureAwait(false);
                VerifySameSurfaceIdentity(expected);
                if (discovery.AnchoredPopupRootIdentity is not > 0 ||
                    discovery.Status is not ("ok" or "not-ready") || discovery.Wayland?.KeyboardEntered != true)
                    throw new InvalidOperationException("The blocked Wayland window did not admit one exact anchored popup root.");
                if (discovery.Window is { } discoveredWindow &&
                    (discoveredWindow is not
                        { Host: "Wayland", Handle: 0, KeyboardFocused: true, InputBlocked: false } ||
                     discoveredWindow.Id != _windowId))
                    throw new InvalidOperationException("The anchored popup changed the authenticated Wayland window.");
                if (discovery.Status == "ok" && discovery.Window is null)
                    throw new InvalidOperationException("Anchored popup discovery omitted the authenticated Wayland window.");
                attempt.PinAnchoredPopupRoot(discovery.AnchoredPopupRootIdentity.Value);
            }

            long rootIdentity = attempt.AnchoredPopupRootIdentity ??
                throw new InvalidOperationException("The expected anchored popup has no pinned opening identity.");
            observation = await ObserveTargetAsync(new TestingRequest(expectedFocusedElementId)
            {
                WaylandKeyboardProtocol = TestingProtocol.WaylandKeyboardProtocolName,
                AfterInputSequence = receiptAfter
            }, attempt, token, allowBlocked: true, recordText: false).ConfigureAwait(false);
            ValidatePinnedPopupTarget(observation, expected, rootIdentity, expectedFocusedElementId);
            focusedPopup = observation.Status == "ok";
        }

        return ValidateHeldKeyAdmission(observation, expected, heldKey, heldModifier, receiptAfter, holdTimer.IsCompleted,
            expectedFocusedElementId, focusedPopup, rejectOtherInput: exactComboBoxTarget is not null);
    }

    private void ValidateExactComboBoxEditorHold(TestingObservation observation,
        TestingWaylandObservation expected, TestingExactTargetReference exactTarget)
    {
        VerifySameSurfaceIdentity(expected);
        if (observation.Status != "ok")
            throw new InvalidOperationException("The exact ComboBox editor lost authenticated Wayland keyboard focus while Backspace was held.");

        if (observation.Window is not { Host: "Wayland", Handle: 0, KeyboardFocused: true } window ||
            window.Id != _windowId || observation.Wayland?.KeyboardEntered != true)
            throw new InvalidOperationException("The exact ComboBox editor lost authenticated Wayland keyboard focus while Backspace was held.");

        if (observation.ComboBoxEditorKeyboardAdmitted != true)
            throw new InvalidOperationException("The exact ComboBox editor no longer owns keyboard input while Backspace was held.");

        RequireCurrentWritableTextBoxState(observation, expectedId: null, expectedState: null);
        TestingControlState state = observation.ControlState!;

        if (state.Identity != exactTarget.Identity || state.Attachment != exactTarget.Attachment)
            throw new InvalidOperationException("The exact ComboBox editor changed or lost focus while Backspace was held.");
    }

    private bool ValidateHeldKeyAdmission(TestingObservation observation, TestingWaylandObservation expected,
        uint heldKey, uint? heldModifier, long receiptAfter, bool holdTimerCompleted,
        string? expectedFocusedElementId, bool popupFocused, bool rejectOtherInput = false)
    {
        if (observation.Wayland is not { } wayland || wayland.Keyboard is not { } keyboard)
            throw new NotSupportedException("The application host did not expose the active Wayland keymap while the key was held.");
        VerifySameSurfaceIdentity(expected);
        bool heldKeyDownObserved = ValidateHeldKeyReceipts(observation, wayland, heldKey, heldModifier,
            receiptAfter, holdTimerCompleted,
            rejectOtherInput: expectedFocusedElementId is not null || rejectOtherInput);

        bool shiftChangedDuringHold = !holdTimerCompleted && (heldModifier is null || heldKeyDownObserved) &&
            keyboard.Shift != heldModifier.HasValue;
        if (shiftChangedDuringHold || keyboard.Control || keyboard.Alt || keyboard.Super || keyboard.LevelThree)
            throw new InvalidOperationException("A Wayland keyboard modifier changed while the key was held.");

        return popupFocused;
    }

    private void ValidateOrdinaryHeldKeyWindow(TestingObservation observation, TestingWaylandObservation expected)
    {
        bool allowedLayoutWait = observation.Status == "not-ready" && observation.LayoutWaitAllowed == true;
        if ((!allowedLayoutWait && observation.Status != "ok") || observation.Wayland?.KeyboardEntered != true)
            throw new InvalidOperationException("The authenticated Wayland window lost keyboard admission while the key was held.");

        if (observation.Window is { } window &&
            (window is not { Host: "Wayland", KeyboardFocused: true, InputBlocked: false } || window.Id != _windowId))
            throw new InvalidOperationException("The authenticated Wayland window lost keyboard admission while the key was held.");
        if (!allowedLayoutWait && observation.Window is null)
            throw new InvalidOperationException("The authenticated Wayland window was omitted during held-key admission.");
        VerifySameSurfaceIdentity(expected);
    }

    private void ValidatePinnedPopupTarget(TestingObservation observation, TestingWaylandObservation expected,
        long rootIdentity, string focusedElementId)
    {
        VerifySameSurfaceIdentity(expected);
        if (observation.Status == "not-ready")
        {
            bool allowedLayoutWait = observation.LayoutWaitAllowed == true;
            if (!allowedLayoutWait || observation.Wayland?.KeyboardEntered != true ||
                observation.Window is { } waitingWindow &&
                (waitingWindow is not
                    { Host: "Wayland", Handle: 0, KeyboardFocused: true, InputBlocked: false } ||
                 waitingWindow.Id != _windowId))
                throw new InvalidOperationException("The authenticated Wayland window changed during anchored popup layout wait.");
            return;
        }

        if (observation.Status != "ok" || observation.AnchoredPopupRootIdentity != rootIdentity ||
            observation.Window is not { Host: "Wayland", Handle: 0, KeyboardFocused: true, InputBlocked: false } popupWindow ||
            popupWindow.Id != _windowId || observation.Wayland is not { KeyboardEntered: true } ||
            observation.Element is not { Enabled: true, Visible: true, Focused: true } element ||
            element.Id != focusedElementId)
            throw new InvalidOperationException("The pinned anchored popup or its exact focused target changed while the key was held.");
    }

    private bool ValidateHeldKeyReceipts(TestingObservation observation, TestingWaylandObservation wayland,
        uint heldKey, uint? heldModifier, long receiptAfter, bool holdTimerCompleted, bool rejectOtherInput)
    {
        if (wayland.Input is not { Status: "ok" })
            throw new InvalidOperationException("Ordered Wayland input receipts were unavailable while the key was held.");

        TestingWaylandInputReceipt[] receipts = ReadBatch(observation, receiptAfter);
        int keyDownCount = 0;
        int modifierDownCount = 0;
        foreach (TestingWaylandInputReceipt receipt in receipts)
        {
            bool expectedKey = receipt.Code == heldKey || heldModifier == receipt.Code;
            if (rejectOtherInput &&
                (receipt.Kind != "keyboard-key" || !expectedKey ||
                 receipt.Down != true && !holdTimerCompleted))
                throw new InvalidOperationException("Unexpected Wayland input arrived while the anchored popup key was held.");
            if (receipt.Kind is "keyboard-enter" or "keyboard-leave")
                throw new InvalidOperationException(
                    $"Wayland receipt '{receipt.Kind}' code {receipt.Code} arrived while a key was held.");
            if (receipt.Kind == "keyboard-key")
            {
                if (!expectedKey || receipt.Down != true && !holdTimerCompleted)
                    throw new InvalidOperationException(
                        $"Unexpected Wayland keyboard receipt code {receipt.Code} arrived while a key was held.");
                if (receipt.Down == true)
                {
                    if (receipt.Code == heldKey) keyDownCount++;
                    if (heldModifier == receipt.Code) modifierDownCount++;
                }
            }
        }

        if (keyDownCount > 1 || modifierDownCount > 1)
            throw new InvalidOperationException("Wayland reported more than one key-down for a held key.");

        return keyDownCount > 0;
    }

    private async Task<TestingObservation> ObserveKeyboardReadyAsync(string? id, ActionAttempt attempt, CancellationToken token,
        string? dialogToken = null, string? dialogPart = null, string? dialogLabel = null, string? dialogPartIdentity = null,
        string? textTargetKind = null, TestingControlState? expectedControlState = null,
        TestingTextEditorInputFocusState? expectedEditorFocus = null, bool allowComboBoxEditorKeyboard = false)
    {
        while (true)
        {
            var request = new TestingRequest(id)
            {
                WaylandKeyboardProtocol = TestingProtocol.WaylandKeyboardProtocolName,
                DialogPart = dialogPart,
                DialogLabel = dialogLabel,
                DialogPartIdentity = dialogPartIdentity,
                ControlStateProtocol = textTargetKind == "TextBox" ? TestingProtocol.ControlStateProtocolName : null,
                TextEditorScrollProtocol = textTargetKind == "TextEditor"
                    ? TestingProtocol.TextEditorScrollDriverProtocolName : null
            };
            bool hasElementTarget = id is not null || dialogPart is not null || attempt.ExactTarget is not null;
            TestingObservation observation = hasElementTarget
                ? await ObserveTargetAsync(request, attempt, token, dialogToken: dialogToken,
                    allowComboBoxEditorKeyboard: allowComboBoxEditorKeyboard).ConfigureAwait(false)
                : await ObserveAsync(request, attempt, token, dialogToken: dialogToken).ConfigureAwait(false);
            if (observation.Status == "ok" && observation.Wayland?.Keyboard is null)
                throw new NotSupportedException("The application host does not expose the active Wayland keymap for guarded input.");
            bool comboBoxKeyboardAdmitted = allowComboBoxEditorKeyboard &&
                observation.ComboBoxEditorKeyboardAdmitted == true;
            if (observation.Status == "ok" && observation.Window?.InputBlocked == true && !comboBoxKeyboardAdmitted)
                throw new InvalidOperationException("An input owner blocks the authenticated Wayland keyboard target.");
            if (observation is { Status: "ok", Window: { KeyboardFocused: true } window,
                    Wayland: { KeyboardEntered: true, Keyboard: { } keyboard } } &&
                (!window.InputBlocked || comboBoxKeyboardAdmitted))
            {
                if (keyboard.Shift || keyboard.Control || keyboard.Alt || keyboard.Super || keyboard.LevelThree)
                    throw new InvalidOperationException("The Wayland keyboard has a held modifier; no key was sent.");
                if (id is not null || attempt.ExactTarget is not null)
                {
                    if (observation.Element is not { Enabled: true, Visible: true, Focused: true } element)
                        throw new InvalidOperationException($"The exact text target '{CleanNullable(id)}' is not the focused enabled control.");
                    if (element.Kind is not ("TextBox" or "TextEditor"))
                        throw new InvalidOperationException("Typing is supported only for a focused TextBox or TextEditor.");
                    if (textTargetKind is not null && element.Kind != textTargetKind)
                        throw new InvalidOperationException("The text target changed kind during input; no further character was sent.");

                    if (textTargetKind == "TextBox")
                        RequireCurrentWritableTextBoxState(observation, id, expectedControlState);
                    else if (textTargetKind == "TextEditor")
                    {
                        if (observation.TextEditorScrollProtocol != TestingProtocol.TextEditorScrollDriverProtocolName ||
                            observation.TextEditorInputFocus is not
                                { ElementIdentity: > 0, ElementAttachment: > 0, Focused: true, IsReadOnly: false } editorFocus)
                            throw new InvalidOperationException("The exact TextEditor is no longer the writable focused Wayland editor.");
                        if (expectedEditorFocus is { } expected &&
                            (editorFocus.ElementIdentity != expected.ElementIdentity ||
                             editorFocus.ElementAttachment != expected.ElementAttachment))
                            throw new InvalidOperationException("The TextEditor was replaced during input; no further character was sent.");
                    }
                }
                return observation;
            }
            if (observation.Status is not ("ok" or "not-ready"))
                throw new InvalidOperationException($"Keyboard focus observation returned '{observation.Status}'. {observation.Detail}");
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    internal static void RequireCurrentWritableTextBoxState(TestingObservation observation, string? expectedId,
        TestingControlState? expectedState)
    {
        if (observation is not
            {
                Status: "ok",
                Window: { } window,
                Element: { Kind: "TextBox", Enabled: true, Visible: true, Focused: true } element,
                ControlStateProtocol: TestingProtocol.ControlStateProtocolName,
                ControlState: { } state
            } || expectedId is not null && element.Id != expectedId ||
            state.WindowId != window.Id || state.WindowRevision != window.Revision ||
            !state.Enabled || !state.Visible || !state.Focused || state.TextReadOnly != false ||
            state.Identity <= 0 || state.Attachment <= 0)
            throw new InvalidOperationException("The exact TextBox is not writable and focused with its current Wayland identity.");

        if (expectedState is { } expected &&
            (state.Identity != expected.Identity || state.Attachment != expected.Attachment))
            throw new InvalidOperationException("The TextBox was replaced during input; no further character was sent.");
    }

    private static uint ResolveKey(GubbTestKey key, TestingWaylandKeyboardState keyboard,
        uint? requiredShiftedKeysym = null)
    {
        if (key == GubbTestKey.Digit7) return RequireMappedText(keyboard, 8, "7", key);
        if (key == GubbTestKey.Z) return RequireMappedText(keyboard, 44, "z", key);
        if (key == GubbTestKey.Space) return RequireMappedText(keyboard, 57, " ", key);

        (uint? Keysym, string? Text) resolved = key switch
        {
            GubbTestKey.Enter => (0xFF0D, null), GubbTestKey.Escape => (0xFF1B, null),
            GubbTestKey.Tab => (0xFF09, null), GubbTestKey.Left => (0xFF51, null),
            GubbTestKey.Up => (0xFF52, null), GubbTestKey.Right => (0xFF53, null),
            GubbTestKey.Down => (0xFF54, null), GubbTestKey.Home => (0xFF50, null),
            GubbTestKey.End => (0xFF57, null), GubbTestKey.F2 => (0xFFBF, null),
            GubbTestKey.PageUp => (0xFF55, null), GubbTestKey.PageDown => (0xFF56, null),
            GubbTestKey.Backspace => (0xFF08, null),
            GubbTestKey.F3 => (0xFFC0, null), GubbTestKey.F6 => (0xFFC3, null),
            GubbTestKey.F8 => (0xFFC5, null),
            GubbTestKey.F10 => (0xFFC7, null),
            _ => throw new NotSupportedException($"Local Linux key '{key}' is not supported; no key was sent.")
        };
        uint? keysym = resolved.Keysym;
        string? text = resolved.Text;

        TestingWaylandKeyMapping? match = keyboard.Keys.Where(candidate =>
                keysym is uint wantedSymbol ? candidate.Keysym == wantedSymbol : candidate.Text == text)
            .Select(candidate => (TestingWaylandKeyMapping?)candidate).FirstOrDefault();
        if (match is null || keysym is not null && match.Value.Keysym == 0 || text is not null && match.Value.Text != text)
            throw new NotSupportedException($"The active Wayland keymap does not provide '{key}' as the required physical key.");
        if (requiredShiftedKeysym is uint shiftedKeysym && match.Value.ShiftedKeysym != shiftedKeysym)
            throw new NotSupportedException(
                $"The active Wayland keymap does not provide '{key}' with the required shifted keysym.");
        return match.Value.Code;
    }

    private static uint RequireMappedText(TestingWaylandKeyboardState keyboard, uint code, string text, GubbTestKey key)
    {
        TestingWaylandKeyMapping? match = keyboard.Keys.Where(candidate => candidate.Code == code)
            .Select(candidate => (TestingWaylandKeyMapping?)candidate).FirstOrDefault();
        if (match is null || match.Value.Text != text)
            throw new NotSupportedException($"The active Wayland keymap does not map the main keyboard '{key}' key as required.");
        return code;
    }

    protected override async Task RequestMainWindowCloseCoreAsync(ActionAttempt attempt, CancellationToken token)
    {
        TestingObservation before = await ObserveCloseReadyAsync(attempt, token).ConfigureAwait(false);
        if (before is not { Status: "ok", Window: { KeyboardFocused: true, InputBlocked: false }, Wayland: { KeyboardEntered: true } wayland })
            throw new InvalidOperationException("The authenticated Wayland window is not freshly keyboard-focused; normal close was not requested.");
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            VerifySameSurface(wayland);
            _closeShortcutAttempted = true;
            input.PressCloseShortcut((attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
        }
        Update(attempt, step => step with { Phase = "GNOME compositor Alt+F4 close request", Status = "compositor-close-requested" });
    }

    protected override async Task RequestOwnedWindowCloseCoreAsync(TestingOwnedWindowScope scope,
        ActionAttempt attempt, CancellationToken token)
    {
        if (scope.SurfaceId is not > 0 || scope.OwnerSurfaceId != _ownerSurfaceId ||
            scope.SurfaceId == scope.OwnerSurfaceId)
            throw new InvalidOperationException("The selected Wayland child does not have the exact authenticated owner and child surfaces.");

        TestingObservation before = await ObserveCloseReadyAsync(attempt, token).ConfigureAwait(false);
        if (before is not
            {
                Status: "ok",
                Window: { Host: "Wayland", Handle: 0, KeyboardFocused: true, InputBlocked: false } child,
                Wayland: { SurfaceId: > 0, KeyboardEntered: true } wayland,
                OwnedWindow: { } currentScope
            } || child.Id != scope.WindowId || wayland.SurfaceId != scope.SurfaceId ||
            currentScope.RootId != scope.RootId || currentScope.RootIdentity != scope.RootIdentity ||
            currentScope.RootAttachment != scope.RootAttachment || currentScope.OwnerSurfaceId != scope.OwnerSurfaceId)
            throw new InvalidOperationException("The exact scoped Wayland child is not freshly keyboard-focused; its close shortcut was skipped.");

        if (wayland.Keyboard is not { SafeAltF4: true })
            throw new NotSupportedException("The active Wayland keymap does not admit a plain physical Alt+F4 child close.");

        lock (InputGate)
        {
            VerifyCanSendInput(token);
            VerifySameSurface(wayland);
            input.PressCloseShortcut((attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
        }

        Update(attempt, step => step with { Phase = "GNOME compositor owned-child close request", Status = "child-close-requested" });
    }

    internal override async Task RequestCleanupCloseAsync(CancellationToken token)
    {
        if (_closeShortcutAttempted)
            throw new InvalidOperationException("The compositor close shortcut was already attempted; it will not be replayed.");
        if (!_pipeSynchronized) throw new InvalidOperationException("The observation pipe is not synchronised after a failed exchange; close input was skipped.");
        TestingObservation before;
        while (true)
        {
            before = await ObserveCloseStateAsync(null, token, allowBlocked: true).ConfigureAwait(false);
            if (before.Status != "not-ready")
                break;

            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }

        if (IsExactBlockedOwner(before) && CurrentDialogForCleanup is { Role: GubbTestDialogRole.MessageBox } dialog)
        {
            await CloseBlockingMessageBoxForCleanupAsync(dialog, token).ConfigureAwait(false);
            before = await WaitForOwnerFocusAsync(null, token).ConfigureAwait(false);
        }
        if (before is not { Status: "ok", Window: { KeyboardFocused: true, InputBlocked: false }, Wayland: { KeyboardEntered: true } wayland })
            throw new InvalidOperationException("Fresh authenticated keyboard focus was unavailable; the compositor close shortcut was not sent.");
        RequireSafeCloseKeyboard(wayland.Keyboard);
        lock (InputGate)
        {
            token.ThrowIfCancellationRequested();
            VerifySameSurface(wayland);
            _closeShortcutAttempted = true;
            input.PressCloseShortcut();
        }
    }

    private bool IsExactBlockedOwner(TestingObservation observation) =>
        observation is { Status: "ok" or "blocked", Window: { Host: "Wayland", Handle: 0, InputBlocked: true } window,
            Wayland: { } wayland } &&
        window.Id == _ownerWindowId && wayland.SurfaceId == _ownerSurfaceId &&
        wayland.Marker == marker && wayland.RequestedTitle == marker && wayland.TitleRevision == 0;

    private async Task CloseBlockingMessageBoxForCleanupAsync(
        (string Token, GubbTestDialogRole Role, string WindowId, string Title) dialog,
        CancellationToken token)
    {
        if (!MatchesDialogRole(dialog.Token, dialog.Role.ToString()))
            throw new InvalidOperationException("The selected MessageBox changed before Linux cleanup could close it.");
        if (!_dialogTargets.TryGetValue(dialog.Token, out var target) || target.WindowId != dialog.WindowId ||
            target.Title != dialog.Title)
            throw new InvalidOperationException("The selected MessageBox has no matching registered Wayland child target.");

        TestingWaylandObservation childWayland = await ObserveMessageBoxReadyForCleanupAsync(dialog.Token, target, token)
            .ConfigureAwait(false);
        RequireSafeCloseKeyboard(childWayland.Keyboard);

        lock (InputGate)
        {
            token.ThrowIfCancellationRequested();
            VerifySameSurface(childWayland);
            input.PressCloseShortcut();
        }

        await WaitForDialogRetirementCoreAsync(dialog.Token, dialog.Role, attempt: null, token).ConfigureAwait(false);
    }

    private async Task<TestingObservation> ObserveCloseReadyAsync(ActionAttempt? attempt, CancellationToken token)
    {
        TestingObservation observation;
        while (true)
        {
            observation = await ObserveCloseStateAsync(attempt, token).ConfigureAwait(false);
            if (!IsLayoutWait(observation))
                break;

            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }

        if (observation is not { Status: "ok", Window: { KeyboardFocused: true, InputBlocked: false },
                Wayland: { KeyboardEntered: true, Keyboard: { } keyboard } })
            throw new InvalidOperationException("Fresh authenticated Wayland keyboard state was unavailable; no close shortcut was sent.");
        RequireSafeCloseKeyboard(keyboard);
        return observation;
    }

    private Task<TestingObservation> ObserveCloseStateAsync(ActionAttempt? attempt, CancellationToken token,
        bool allowBlocked = false) =>
        ObserveAsync(new TestingRequest
        {
            WaylandKeyboardProtocol = TestingProtocol.WaylandKeyboardProtocolName
        }, attempt, token, allowBlocked: allowBlocked);

    private static void RequireSafeCloseKeyboard(TestingWaylandKeyboardState? keyboard)
    {
        if (keyboard is not { SafeAltF4: true })
            throw new InvalidOperationException("The active Wayland keymap does not admit a plain physical Alt+F4 close; no close shortcut was sent.");
    }

    private async Task<TestingObservation> WaitForOwnerFocusAsync(ActionAttempt? attempt,
        CancellationToken token)
    {
        long started = attempt is null ? 0 : Stopwatch.GetTimestamp();
        bool? firstObservedFocus = null;
        while (true)
        {
            TestingObservation observation = await ObserveCloseStateAsync(null, token, allowBlocked: true).ConfigureAwait(false);
            if (observation.Status == "not-ready")
            {
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }

            if (observation is not { Status: "ok", Window: { } window, Wayland: { } wayland })
                throw new InvalidOperationException("The authenticated Wayland owner changed while waiting for keyboard focus.");
            if (window.Id != _ownerWindowId || wayland.SurfaceId != _ownerSurfaceId ||
                wayland.Marker != marker || wayland.RequestedTitle != marker || wayland.TitleRevision != 0)
                throw new InvalidOperationException("The authenticated Wayland owner changed while waiting for keyboard focus.");

            bool focused = window.KeyboardFocused && wayland.KeyboardEntered;
            bool ready = focused && !window.InputBlocked;
            if (attempt is not null)
            {
                firstObservedFocus ??= focused;
                double elapsedMilliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                Update(attempt, step => step with
                {
                    Status = ready ? "owner-focus-restored" : "owner-focus-pending",
                    ObservedText =
                        $"ownerSurface={wayland.SurfaceId}; firstObservedFocus={firstObservedFocus}; " +
                        $"keyboardFocused={window.KeyboardFocused}; keyboardEntered={wayland.KeyboardEntered}; " +
                        $"inputBlocked={window.InputBlocked}; elapsedMs={elapsedMilliseconds:F0}"
                });
            }

            if (ready)
                return observation;

            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    private async Task<TestingWaylandObservation> ObserveMessageBoxReadyForCleanupAsync(string dialogToken,
        (string WindowId, uint SurfaceId, string Title) target, CancellationToken token)
    {
        while (true)
        {
            TestingObservation observation = await ObserveAsync(new TestingRequest
            {
                WaylandKeyboardProtocol = TestingProtocol.WaylandKeyboardProtocolName
            }, null, token,
                dialogToken: dialogToken).ConfigureAwait(false);
            if (observation.Status == "not-ready")
            {
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }

            if (observation is not { Status: "ok", Window: { } window, Wayland: { } wayland })
                throw new InvalidOperationException("The selected MessageBox changed before Linux cleanup could close it.");
            if (!MatchesDialogWindow(dialogToken, window) || window.Id != target.WindowId ||
                window.Title != target.Title || wayland.SurfaceId != target.SurfaceId ||
                wayland.Marker != target.Title || wayland.RequestedTitle != target.Title || wayland.TitleRevision != 0)
                throw new InvalidOperationException("The selected MessageBox changed before Linux cleanup could close it.");

            if (window.KeyboardFocused && !window.InputBlocked && wayland.KeyboardEntered)
                return wayland;

            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    private async Task ConfirmInputAsync(TestingWaylandObservation before, double? x, double? y,
        GubbTestWaylandInput evidence, string kind, ActionAttempt attempt, CancellationToken token,
        IReadOnlyList<(uint Code, bool Down)> expectedEvents, string? expectedFocusedElementId = null,
        List<GubbTestWaylandEvent>? cumulativeEvents = null, bool allowBlockedAfterInput = false,
        string? dialogToken = null, bool allowRetiredAfterInput = false, bool allowEscapeKeyDownRetirement = false,
        string? expectedFocusedDialogPart = null, string? expectedFocusedDialogLabel = null,
        string? expectedFocusedDialogPartIdentity = null, bool allowBlockedAtAdmission = false,
        bool allowOwnerHandoff = false, bool requireExactComboBoxEditorKeyboardAdmission = false)
    {
        bool allowOwnedWindowHandoff = attempt.OwnedWindowHandoffRootId is not null;
        bool allowScopedFocusTransfer = attempt.OwnedWindowScope is not null &&
            kind == "pointer-button" && !before.KeyboardEntered;
        if (x is not null && evidence.TargetMotion is null)
            throw new InvalidOperationException("The click has no authenticated pointer-motion receipt to bind its button pair.");
        long cursor = before.InputSequence;
        long receiptAfterSequence = cumulativeEvents is { Count: > 0 }
            ? cumulativeEvents[0].Sequence - 1
            : evidence.AfterSequence;
        GubbTestWaylandInput receiptEvidence = evidence with { AfterSequence = receiptAfterSequence };
        var events = new List<GubbTestWaylandEvent>(2);
        bool ownerKeyboardLeft = false;
        bool targetKeyboardEntered = false;
        while (true)
        {
            bool waitingForAdmittedPointerPair = kind == "pointer-button" && allowBlockedAtAdmission &&
                events.Count < expectedEvents.Count;
            bool waitingForAdmittedPopupKey = kind == "keyboard-key" && allowBlockedAfterInput &&
                allowBlockedAtAdmission && events.Count == 0;
            TestingObservation observed = await ObserveAsync(new TestingRequest
                { AfterInputSequence = cursor }, attempt, token, dialogToken: dialogToken,
                allowBlocked: allowBlockedAfterInput || waitingForAdmittedPointerPair || allowOwnerHandoff ||
                    allowOwnedWindowHandoff,
                allowVerifiedRetiredDialog: allowRetiredAfterInput,
                allowVerifiedRetiredPopup: dialogToken is null && attempt.AnchoredPopupRootIdentity is > 0)
                .ConfigureAwait(false);
            TestingWaylandInputReceipt[] batch;
            if (observed.Wayland?.Input is { Status: "ok" })
            {
                batch = ReadBatch(observed, cursor, kind == "pointer-button" ? before.Geometry : null,
                    validateGeometry: kind == "pointer-button" && !allowOwnerHandoff &&
                        !allowScopedFocusTransfer && !allowOwnedWindowHandoff);
                if ((allowScopedFocusTransfer || allowOwnedWindowHandoff) &&
                    (observed.Wayland is not { } ownerWayland ||
                     !HasSameGeometryAfterConfigureAdvance(before.Geometry, ownerWayland.Geometry) ||
                     batch.Any(receipt => !HasSameGeometryAfterConfigureAdvance(before.Geometry, receipt.Geometry))))
                    throw new InvalidOperationException("The authenticated Wayland owner geometry changed during input delivery confirmation.");
            }
            else if (observed.Wayland?.Input is { } inputBatch)
                throw new InvalidOperationException($"Wayland input receipts returned '{inputBatch.Status}' during delivery confirmation.");
            else if (observed.Status == "not-ready")
            {
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }
            else if (observed.Status == "blocked" && waitingForAdmittedPointerPair)
            {
                if (observed.Window is not { Host: "Wayland", Handle: 0 } ||
                    observed.Wayland is not { } blockedWayland || blockedWayland.SurfaceId != before.SurfaceId)
                    throw new InvalidOperationException("The authenticated Wayland window changed while awaiting its admitted pointer release.");
                VerifySameSurfaceIdentity(blockedWayland);
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }
            else if (observed.Status == "blocked" && waitingForAdmittedPopupKey)
            {
                if (observed.Window is not { Host: "Wayland", Handle: 0 } ||
                    observed.Wayland is not { } blockedWayland || blockedWayland.SurfaceId != before.SurfaceId)
                    throw new InvalidOperationException("The authenticated Wayland window changed while confirming the admitted ComboBox editor key.");
                VerifySameSurfaceIdentity(blockedWayland);
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }
            else throw new InvalidOperationException("Wayland input receipts were unavailable during delivery confirmation.");
            VerifySameSurfaceIdentity(before);
            bool pointerLeft = false;
            bool keyboardFocusChanged = false;
            foreach (TestingWaylandInputReceipt receipt in batch)
            {
                if (receipt.Kind == "pointer-leave")
                {
                    pointerLeft = true;
                    if (!allowRetiredAfterInput && !((allowOwnerHandoff || allowOwnedWindowHandoff) &&
                        events.Count == expectedEvents.Count))
                        throw new InvalidOperationException("The authenticated Wayland pointer left the surface during input delivery confirmation.");
                    if (allowOwnerHandoff || allowOwnedWindowHandoff) cursor = receipt.Sequence;
                    continue;
                }
                if (receipt.Kind == "keyboard-leave" && (allowOwnerHandoff || allowOwnedWindowHandoff) &&
                    events.Count == expectedEvents.Count)
                {
                    ownerKeyboardLeft = true;
                    cursor = receipt.Sequence;
                    continue;
                }
                if (receipt.Kind == "keyboard-leave" && allowScopedFocusTransfer && attempt.OwnedWindowOwnerTarget)
                    throw new InvalidOperationException("The authenticated Wayland owner lost keyboard focus during input delivery confirmation.");
                if (receipt.Kind == "keyboard-enter" && allowScopedFocusTransfer)
                {
                    if (targetKeyboardEntered)
                        throw new InvalidOperationException("The authenticated Wayland focus target received duplicate keyboard-enter receipts during input delivery confirmation.");

                    targetKeyboardEntered = true;
                    cursor = receipt.Sequence;
                    continue;
                }
                if (receipt.Kind is "keyboard-leave" or "keyboard-enter")
                {
                    keyboardFocusChanged = true;
                    if (!allowRetiredAfterInput) throw new InvalidOperationException("The authenticated Wayland keyboard focus changed during delivery confirmation.");
                    continue;
                }
                if (receipt.Kind != kind || receipt.Serial is null || receipt.Time is null ||
                    events.Count == expectedEvents.Count || receipt.Down != expectedEvents[events.Count].Down ||
                    receipt.Code != expectedEvents[events.Count].Code ||
                    kind == "pointer-button" && !allowScopedFocusTransfer && receipt.Geometry != before.Geometry ||
                    x is not null && (receipt.ContentX != evidence.TargetMotion?.ContentX ||
                        receipt.ContentY != evidence.TargetMotion?.ContentY || receipt.FixedX != evidence.TargetMotion?.FixedX ||
                        receipt.FixedY != evidence.TargetMotion?.FixedY))
                    throw new InvalidOperationException("The Wayland receipt did not contain one unambiguous matching input down/up pair.");
                var receivedEvent = new GubbTestWaylandEvent(receipt.Sequence, receipt.Kind, receipt.SurfaceId, receipt.Serial, receipt.Time,
                    receipt.Code, receipt.Down, receipt.FixedX, receipt.FixedY, receipt.ContentX, receipt.ContentY, receipt.Geometry.ConfigureGeneration);
                cursor = receipt.Sequence;
                events.Add(receivedEvent);
                cumulativeEvents?.Add(receivedEvent);
                GubbTestWaylandEvent[] retainedEvents = cumulativeEvents?.ToArray() ?? events.ToArray();
                Update(attempt, step => step with { WaylandInput = receiptEvidence with { Events = retainedEvents } });
            }
            if (allowScopedFocusTransfer && targetKeyboardEntered && events.Count == expectedEvents.Count)
            {
                GubbTestWaylandEvent[] completedEvents = cumulativeEvents?.ToArray() ?? events.ToArray();
                await ConfirmScopedFocusTransferAsync(before, attempt, cursor,
                    receiptEvidence with { Events = completedEvents }, cumulativeEvents, token)
                    .ConfigureAwait(false);
                return;
            }
            if (allowOwnedWindowHandoff && events.Count == expectedEvents.Count)
            {
                bool ownerIsAvailable = observed.Status == "ok"
                    ? observed.Window is { InputBlocked: false }
                    : observed.Status == "not-ready" && observed.Window?.InputBlocked != true;
                if (!ownerIsAvailable)
                    throw new InvalidOperationException("The authenticated Wayland owner changed during owned-window handoff.");

                if (observed.Status != "ok" || !ownerKeyboardLeft)
                {
                    await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                    continue;
                }

                string rootId = attempt.OwnedWindowHandoffRootId!;
                GubbTestWaylandInput retainedEvidence = receiptEvidence with
                {
                    Events = cumulativeEvents?.ToArray() ?? events.ToArray()
                };
                await ConfirmOwnedWindowHandoffAsync(rootId, retainedEvidence, attempt, token)
                    .ConfigureAwait(false);
                return;
            }
            if (allowScopedFocusTransfer)
            {
                if (!IsScopedFocusTransferPending(observed, before, attempt))
                    throw new InvalidOperationException("The authenticated Wayland focus target or pointer changed while awaiting its focus and button receipts.");

                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }
            if (observed.Status == "blocked" && waitingForAdmittedPopupKey && events.Count < expectedEvents.Count)
            {
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }
            if (observed.Status == "not-ready")
            {
                bool waitingForDialogHandoff = (allowOwnerHandoff || allowOwnedWindowHandoff) &&
                    events.Count == expectedEvents.Count;
                if (!waitingForDialogHandoff && kind == "pointer-button" && observed.Wayland?.PointerEntered == false)
                    throw new InvalidOperationException("The authenticated Wayland pointer left the surface during button delivery confirmation.");
                if (!waitingForDialogHandoff && observed.Wayland?.KeyboardEntered == false)
                    throw new InvalidOperationException("The authenticated Wayland keyboard focus was lost during input delivery confirmation.");
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }
            if (observed.Status == "retired")
            {
                bool completeInput = events.Count == expectedEvents.Count;
                bool closingEscapeDown = allowEscapeKeyDownRetirement && events.Count == 1 &&
                    expectedEvents.Count == 2 && expectedEvents[0].Down && events[0].Down == true &&
                    events[0].Code == expectedEvents[0].Code;
                if (!completeInput && !closingEscapeDown)
                    throw new InvalidOperationException("The Wayland dialog retired before its required input receipt was confirmed.");
                GubbTestWaylandEvent[] retainedEvents = cumulativeEvents?.ToArray() ?? events.ToArray();
                Update(attempt, step => step with { WaylandInput = receiptEvidence with { Status = "confirmed", Events = retainedEvents } });
                return;
            }
            if (allowOwnerHandoff && events.Count == expectedEvents.Count)
            {
                if (observed.Status == "not-ready")
                {
                    await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                    continue;
                }
                bool ownerBlockedAfterLeave = IsBlockedOwnerAfterLeave(observed, before);
                if (ownerKeyboardLeft && ownerBlockedAfterLeave)
                {
                    await ConfirmOwnerHandoffAsync(before, cursor,
                        receiptEvidence with { Events = cumulativeEvents?.ToArray() ?? events.ToArray() }, cumulativeEvents,
                        attempt, token).ConfigureAwait(false);
                    return;
                }
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }
            if (!allowOwnerHandoff && (pointerLeft || keyboardFocusChanged))
                throw new InvalidOperationException("The Wayland dialog lost pointer or keyboard focus without verified retirement.");
            bool retiredPopup = observed.Status == "retired-popup" &&
                attempt.AnchoredPopupRootIdentity is > 0;
            if (observed.Status != "ok" && !retiredPopup || observed.Window is not { } window || window.Id != _windowId)
                throw new InvalidOperationException("The authenticated Wayland window was unavailable during input delivery confirmation.");
            if (kind == "pointer-button" && observed.Wayland?.PointerEntered != true)
                throw new InvalidOperationException("The authenticated Wayland pointer left the surface during button delivery confirmation.");
            if (window.KeyboardFocused != true || observed.Wayland?.KeyboardEntered != true)
                throw new InvalidOperationException("The authenticated Wayland keyboard focus was lost during input delivery confirmation.");
            bool blocked = window.InputBlocked;
            bool pointerPairInProgress = kind == "pointer-button" && events.Count > 0 && events.Count <= expectedEvents.Count;
            bool allowedKeyboardPairStarted = kind == "keyboard-key" && allowBlockedAfterInput && events.Count > 0;
            if (blocked && !pointerPairInProgress && !waitingForAdmittedPointerPair && !allowedKeyboardPairStarted &&
                !waitingForAdmittedPopupKey)
                throw new InvalidOperationException("An input blocker appeared outside the confirmed pointer-button or explicitly allowed typed-key sequence.");
            if (events.Count == expectedEvents.Count && (!blocked || allowBlockedAfterInput))
            {
                bool hasFocusedTarget = expectedFocusedElementId is not null ||
                    kind == "keyboard-key" && attempt.ExactTarget is not null;
                while (true)
                {
                    TestingRequest request = expectedFocusedDialogPart is null
                        ? new TestingRequest(expectedFocusedElementId)
                        : ElementRequest(expectedFocusedElementId!, expectedFocusedDialogPart,
                            expectedFocusedDialogLabel, expectedFocusedDialogPartIdentity);
                    if (requireExactComboBoxEditorKeyboardAdmission)
                        request = request with { ControlStateProtocol = TestingProtocol.ControlStateProtocolName };
                    request = request with { AfterInputSequence = cursor };
                    bool allowVerifiedRetiredPopup = dialogToken is null && expectedFocusedElementId is null &&
                        attempt.AnchoredPopupRootIdentity is > 0;
                    TestingObservation final;
                    if (hasFocusedTarget)
                    {
                        final = await ObserveTargetAsync(request, attempt, token, dialogToken: dialogToken,
                            allowBlocked: allowBlockedAfterInput,
                            allowComboBoxEditorKeyboard: kind == "keyboard-key" && hasFocusedTarget &&
                                allowBlockedAfterInput &&
                                attempt.ExactTarget?.ComboBoxOwner is not null,
                            allowVerifiedRetiredDialog: allowRetiredAfterInput,
                            allowVerifiedRetiredPopup: allowVerifiedRetiredPopup).ConfigureAwait(false);
                    }
                    else
                    {
                        final = await ObserveAsync(request, attempt, token, dialogToken: dialogToken,
                            allowBlocked: allowBlockedAfterInput,
                            allowVerifiedRetiredDialog: allowRetiredAfterInput,
                            allowVerifiedRetiredPopup: allowVerifiedRetiredPopup).ConfigureAwait(false);
                    }
                    TestingWaylandInputReceipt[] finalBatch;
                    if (final.Wayland?.Input is { Status: "ok" }) finalBatch = ReadBatch(final, cursor);
                    else if (final.Wayland?.Input is { } finalInput)
                        throw new InvalidOperationException($"Wayland input receipts returned '{finalInput.Status}' during the final input check.");
                    else if (final.Status == "not-ready")
                    {
                        await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                        continue;
                    }
                    else throw new InvalidOperationException("Wayland input receipts were unavailable during the final input check.");
                    VerifySameSurfaceIdentity(before);
                    if (final.Status == "retired")
                    {
                        if (finalBatch.Any(receipt => receipt.Kind is not ("pointer-leave" or "keyboard-leave")))
                            throw new InvalidOperationException("Unexpected Wayland input followed the dialog action before verified retirement.");
                        GubbTestWaylandEvent[] finalRetainedEvents = cumulativeEvents?.ToArray() ?? events.ToArray();
                        Update(attempt, step => step with { WaylandInput = receiptEvidence with { Status = "confirmed", Events = finalRetainedEvents } });
                        return;
                    }
                    if (finalBatch.Any(receipt => receipt.Kind == "pointer-leave"))
                        throw new InvalidOperationException("The authenticated Wayland pointer left the surface during the final input check.");
                    if (finalBatch.Any(receipt => receipt.Kind is "keyboard-leave" or "keyboard-enter"))
                        throw new InvalidOperationException("The authenticated Wayland keyboard focus changed during the final input check.");
                    if (final.Status == "not-ready")
                    {
                        await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                        continue;
                    }
                    if (finalBatch.Length != 0)
                        throw new InvalidOperationException("Wayland input changed during the final local target recheck.");
                    if (requireExactComboBoxEditorKeyboardAdmission &&
                        attempt.ExactTarget is { ComboBoxOwner: not null } exactComboBoxTarget)
                        ValidateExactComboBoxEditorHold(final, before, exactComboBoxTarget);
                    bool targetFocusChanged = hasFocusedTarget &&
                        !IsFocusedElement(final.Element, expectedFocusedElementId);
                    bool comboBoxKeyboardAdmitted = kind == "keyboard-key" && hasFocusedTarget &&
                        attempt.ExactTarget?.ComboBoxOwner is not null &&
                        final.ComboBoxEditorKeyboardAdmitted == true;
                    bool blockedWindowAdmitted = allowBlockedAfterInput &&
                        (attempt.ExactTarget?.ComboBoxOwner is null || comboBoxKeyboardAdmitted);
                    bool finalRetiredPopup = final.Status == "retired-popup" &&
                        attempt.AnchoredPopupRootIdentity is > 0 && expectedFocusedElementId is null &&
                        events.Count == expectedEvents.Count;
                    if (final.Status != "ok" && !finalRetiredPopup || final.Window is not { } finalWindow ||
                        final.Wayland is not { } finalWayland ||
                        finalWindow.Id != _windowId || finalWindow.InputBlocked && !blockedWindowAdmitted ||
                        kind == "keyboard-key" && (finalWindow.KeyboardFocused != true || finalWayland.KeyboardEntered != true) ||
                        kind == "pointer-button" && finalWayland.PointerEntered != true ||
                        targetFocusChanged)
                        throw new InvalidOperationException("The delivered Wayland input left its authenticated surface, focus, or input state.");
                    GubbTestWaylandEvent[] retainedEvents = cumulativeEvents?.ToArray() ?? events.ToArray();
                    Update(attempt, step => step with { WaylandInput = receiptEvidence with { Status = "confirmed", Events = retainedEvents } });
                    return;
                }
            }
            if (observed.Status is not ("ok" or "not-ready") && !retiredPopup)
                throw new InvalidOperationException($"Wayland input receipt returned '{observed.Status}'. {observed.Detail}");
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    private bool IsScopedFocusTransferPending(TestingObservation observed, TestingWaylandObservation before,
        ActionAttempt attempt)
    {
        if (observed.Status is not ("ok" or "not-ready") || attempt.OwnedWindowScope is not { } scope ||
            scope.OwnerSurfaceId is not uint ownerSurfaceId || ownerSurfaceId != _ownerSurfaceId ||
            scope.SurfaceId is not uint childSurfaceId || childSurfaceId == ownerSurfaceId)
            return false;

        if (observed is not
            {
                Window: { Host: "Wayland", Handle: 0, InputBlocked: false } target,
                Wayland: { PointerEntered: true } wayland
            })
            return false;

        string? expectedWindowId = attempt.OwnedWindowOwnerTarget ? _ownerWindowId : scope.WindowId;
        return target.Id == expectedWindowId && wayland.SurfaceId == before.SurfaceId &&
            HasSameGeometryAfterConfigureAdvance(before.Geometry, wayland.Geometry);
    }

    private async Task ConfirmOwnerHandoffAsync(TestingWaylandObservation before, long cursor,
        GubbTestWaylandInput evidence, List<GubbTestWaylandEvent>? cumulativeEvents,
        ActionAttempt attempt, CancellationToken token)
    {
        while (true)
        {
            TestingObservation final = await ObserveAsync(new TestingRequest { AfterInputSequence = cursor },
                attempt, token, allowBlocked: true, recordText: false).ConfigureAwait(false);
            if (final.Status == "not-ready")
            {
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }
            if (final.Wayland?.Input is not { Status: "ok" })
                throw new InvalidOperationException("Wayland input receipts were unavailable during the final dialog handoff check.");

            TestingWaylandInputReceipt[] batch = ReadBatch(final, cursor, validateGeometry: false);
            foreach (TestingWaylandInputReceipt receipt in batch)
            {
                if (receipt.Kind is not ("pointer-leave" or "keyboard-leave"))
                    throw new InvalidOperationException("Wayland input changed after the opener release and owner leave during dialog handoff.");
            }

            VerifySameSurfaceIdentity(before);
            if (final is not { Status: "blocked" or "ok", Window: { Host: "Wayland", Handle: 0 } owner,
                    Wayland: { } ownerWayland } || owner.Id != _windowId || !owner.InputBlocked ||
                owner.KeyboardFocused == true || ownerWayland.KeyboardEntered)
                throw new InvalidOperationException("The authenticated owner changed during the final dialog handoff check.");

            if (batch.Length == 0 && ownerWayland.InputSequence == cursor)
            {
                GubbTestWaylandEvent[] retained = cumulativeEvents?.ToArray() ?? evidence.Events.ToArray();
                Update(attempt, step => step with
                {
                    WaylandInput = evidence with { Status = "confirmed", Events = retained }
                });
                return;
            }

            cursor = ownerWayland.InputSequence;
        }
    }

    private async Task ConfirmOwnedWindowHandoffAsync(string rootId, GubbTestWaylandInput evidence,
        ActionAttempt attempt, CancellationToken token)
    {
        while (true)
        {
            TestingObservation selected = await ObserveAsync(new TestingRequest
            {
                OwnedWindow = new TestingOwnedWindowRequest("select", rootId)
            }, attempt, token, recordText: false).ConfigureAwait(false);
            if (selected.Status == "not-ready")
            {
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }

            if (selected is not
                {
                    Status: "ok",
                    Window: { Host: "Wayland", Handle: 0 } child,
                    Wayland: { SurfaceId: > 0 } childWayland,
                    OwnedWindow: { } scope
                } || scope.RootId != rootId || scope.WindowId != child.Id ||
                scope.OwnerSurfaceId != _ownerSurfaceId || scope.SurfaceId != childWayland.SurfaceId ||
                scope.SurfaceId == scope.OwnerSurfaceId)
                throw new InvalidOperationException("The opener did not transfer keyboard focus to the exact unblocked owned Wayland child.");

            if (child.InputBlocked || !child.KeyboardFocused || !childWayland.KeyboardEntered)
            {
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }

            attempt.OwnedWindowHandoffScope = scope;
            Update(attempt, step => step with
            {
                WaylandInput = evidence with { Status = "confirmed" }
            });
            return;
        }
    }

    private async Task ConfirmScopedFocusTransferAsync(TestingWaylandObservation before, ActionAttempt attempt,
        long cursor,
        GubbTestWaylandInput evidence, List<GubbTestWaylandEvent>? cumulativeEvents, CancellationToken token)
    {
        if (attempt.OwnedWindowScope is not { } expectedScope)
            throw new InvalidOperationException("The Wayland focus transfer has no pinned owned-window scope.");
        bool ownerTarget = attempt.OwnedWindowOwnerTarget;
        string? expectedWindowId = ownerTarget ? _ownerWindowId : expectedScope.WindowId;

        while (true)
        {
            TestingObservation current = await ObserveAsync(new TestingRequest { AfterInputSequence = cursor },
                attempt, token, recordText: false).ConfigureAwait(false);
            if (current.Status == "not-ready")
            {
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }

            if (current.Wayland?.Input is not { Status: "ok" })
                throw new InvalidOperationException("The scoped Wayland focus target stopped returning input receipts after pointer activation.");

            if (ReadBatch(current, cursor).Length != 0)
                throw new InvalidOperationException("Wayland input changed after the scoped focus target received keyboard focus.");

            VerifySameSurfaceIdentity(before);

            if (current is not
                {
                    Status: "ok",
                    Window: { Host: "Wayland", Handle: 0, InputBlocked: false } target,
                    Wayland: { SurfaceId: > 0, PointerEntered: true } targetWayland,
                    OwnedWindow: { } scope
                } || scope != expectedScope || target.Id != expectedWindowId ||
                targetWayland.SurfaceId != before.SurfaceId || expectedScope.OwnerSurfaceId != _ownerSurfaceId ||
                !HasSameGeometryAfterConfigureAdvance(before.Geometry, targetWayland.Geometry))
                throw new InvalidOperationException("The exact scoped Wayland focus target did not retain its authenticated window and surface after pointer activation.");

            if (!target.KeyboardFocused || !targetWayland.KeyboardEntered)
            {
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }

            GubbTestWaylandEvent[] retained = cumulativeEvents?.ToArray() ?? evidence.Events.ToArray();
            Update(attempt, step => step with
            {
                WaylandInput = evidence with { Status = "confirmed", Events = retained }
            });
            return;
        }
    }

    private async Task<TestingObservation> ObservePipeAsync(TestingRequest request, CancellationToken token)
    {
        try
        {
            await TestingProtocol.WriteAsync(pipe, request, token).ConfigureAwait(false);
            return await TestingProtocol.ReadAsync<TestingObservation>(pipe, token).ConfigureAwait(false);
        }
        catch
        {
            _pipeSynchronized = false;
            throw;
        }
    }

    private void VerifySameSurface(TestingWaylandObservation expected, bool allowResizeConfigureAdvance = false)
    {
        if (_wayland is not { } current || current.SurfaceId != expected.SurfaceId || current.Marker != expected.Marker ||
            current.TitleRevision != expected.TitleRevision)
            throw new InvalidOperationException("The authenticated Wayland surface or geometry changed before local input.");

        if (current.Geometry != expected.Geometry &&
            (!allowResizeConfigureAdvance || !HasSameGeometryAfterConfigureAdvance(expected.Geometry, current.Geometry)))
            throw new InvalidOperationException("The authenticated Wayland surface or geometry changed before local input.");
    }

    private static bool HasSameGeometryAfterConfigureAdvance(TestingWaylandGeometry expected,
        TestingWaylandGeometry actual) =>
        actual.ConfigureGeneration >= expected.ConfigureGeneration &&
        (actual with { ConfigureGeneration = expected.ConfigureGeneration }) == expected;

    private void VerifySameSurfaceIdentity(TestingWaylandObservation expected)
    {
        if (_wayland is not { } current || current.SurfaceId != expected.SurfaceId || current.Marker != expected.Marker ||
            current.TitleRevision != expected.TitleRevision)
            throw new InvalidOperationException("The authenticated Wayland surface changed during input delivery.");
    }

    private TestingWaylandInputReceipt[] ReadBatch(TestingObservation observation, long after,
        TestingWaylandGeometry? expectedGeometry = null, bool validateGeometry = true)
    {
        if (observation.Wayland is not { Input: { Status: "ok" } batch } wayland ||
            after < 0 || wayland.InputSequence < after || wayland.InputSequence - after != batch.Receipts.Length)
            throw new InvalidOperationException("The Wayland input receipt cursor is unavailable or incomplete.");
        long sequence = after;
        foreach (TestingWaylandInputReceipt receipt in batch.Receipts)
            if (receipt.Sequence != ++sequence || receipt.SurfaceId != _surfaceId || receipt.TitleRevision != wayland.TitleRevision ||
                validateGeometry && receipt.Geometry != (expectedGeometry ?? wayland.Geometry))
                throw new InvalidOperationException("The Wayland input receipt sequence belongs to a changed surface or geometry.");
        return batch.Receipts;
    }

    private static GubbTestWaylandEvent ToEvent(TestingWaylandInputReceipt receipt) =>
        new(receipt.Sequence, receipt.Kind, receipt.SurfaceId, receipt.Serial, receipt.Time, receipt.Code, receipt.Down,
            receipt.FixedX, receipt.FixedY, receipt.ContentX, receipt.ContentY, receipt.Geometry.ConfigureGeneration)
        { Value = receipt.Value };

    private sealed record PointerMap(double ScaleX, double ScaleY, double OffsetX, double OffsetY)
    {
        internal (int X, int Y) ToInput(double viewportX, double viewportY, TestingWaylandGeometry geometry)
        {
            double contentX = viewportX + geometry.ViewportX;
            double contentY = viewportY + geometry.ViewportY;
            int x = checked((int)Math.Round((contentX - OffsetX) / ScaleX));
            int y = checked((int)Math.Round((contentY - OffsetY) / ScaleY));
            if ((uint)x > 65535 || (uint)y > 65535) throw new InvalidOperationException("The selected hit point is outside the calibrated uinput range.");
            return (x, y);
        }
    }

    protected override async Task PressChordAsync(GubbTestChord chord, string? dialogToken,
        ActionAttempt attempt, CancellationToken token)
    {
        TestingObservation before = await ObserveKeyboardReadyAsync(null, attempt, token, dialogToken).ConfigureAwait(false);
        TestingWaylandObservation wayland = before.Wayland!;
        (uint modifier, uint key) = ResolveChord(chord, wayland.Keyboard!);
        uint[] codes = [modifier, key];
        var expectedEvents = new (uint Code, bool Down)[]
        {
            (modifier, true), (key, true), (key, false), (modifier, false)
        };
        var evidence = new GubbTestWaylandInput("unconfirmed", wayland.InputSequence, key, null, []);
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            VerifySameSurface(wayland);
            input.Press(codes, (attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
            Update(attempt, step => step with { Phase = "local Linux uinput key chord", WaylandInput = evidence });
        }
        await ConfirmInputAsync(wayland, null, null, evidence, "keyboard-key", attempt, token, expectedEvents,
            dialogToken: dialogToken, allowRetiredAfterInput: dialogToken is not null)
            .ConfigureAwait(false);
    }

    protected override async Task TypeTextAsync(string? id, string text, string? dialogToken, string? dialogPart,
        string? dialogLabel, ActionAttempt attempt, CancellationToken token)
    {
        if (dialogToken is null && (dialogPart is not null || dialogLabel is not null))
            throw new InvalidOperationException("A generated file-picker part requires its scoped dialog token.");

        bool allowComboBoxEditorKeyboard = attempt.ExactTarget?.ComboBoxOwner is not null;
        TestingObservation initial = await ObserveKeyboardReadyAsync(id, attempt, token, dialogToken, dialogPart, dialogLabel,
            allowComboBoxEditorKeyboard: allowComboBoxEditorKeyboard)
            .ConfigureAwait(false);
        if (initial.Element?.Kind is not ("TextBox" or "TextEditor"))
            throw new InvalidOperationException("Typing is supported only for a focused TextBox or TextEditor.");

        string? targetKind = dialogPart is null ? initial.Element.Kind : null;
        bool scopedDialogTextBox = dialogToken is not null && id is not null && dialogPart is null && targetKind == "TextBox";
        if (scopedDialogTextBox && !MatchesDialogRole(dialogToken!, GubbTestDialogRole.UiForm.ToString()))
            throw new NotSupportedException("Wayland typing into a scoped dialog TextBox requires an authenticated UiForm identity.");

        string? partIdentity = dialogPart is null || initial.Element is not { } initialPart
            ? null
            : CheckPartIdentity(dialogPart, null, initialPart);
        TestingObservation firstInput = initial;
        if (targetKind is not null)
        {
            firstInput = await ObserveKeyboardReadyAsync(id, attempt, token, dialogToken: dialogToken,
                textTargetKind: targetKind, allowComboBoxEditorKeyboard: allowComboBoxEditorKeyboard)
                .ConfigureAwait(false);
        }

        TestingControlState? expectedControlState = targetKind == "TextBox"
            ? firstInput.ControlState ?? throw new InvalidDataException("The host omitted the typed TextBox identity.")
            : null;
        TestingTextEditorInputFocusState? expectedEditorFocus = targetKind == "TextEditor"
            ? firstInput.TextEditorInputFocus ?? throw new InvalidDataException("The host omitted the typed TextEditor focus identity.")
            : null;
        KeyStroke[] strokes = ResolveText(text, firstInput.Wayland!.Keyboard!);
        var confirmedEvents = new List<GubbTestWaylandEvent>();
        for (int index = 0; index < strokes.Length; index++)
        {
            TestingObservation before = index == 0 && !scopedDialogTextBox
                ? firstInput
                : await ObserveKeyboardReadyAsync(id, attempt, token, dialogToken, dialogPart, dialogLabel,
                    partIdentity, targetKind, expectedControlState, expectedEditorFocus,
                    allowComboBoxEditorKeyboard).ConfigureAwait(false);

            TestingWaylandObservation wayland = before.Wayland!;
            KeyStroke current = ResolveText(text[index].ToString(), wayland.Keyboard!)[0];
            if (current != strokes[index])
                throw new InvalidOperationException("The active Wayland keymap changed during text input; no further character was sent.");
            await SendKeyStrokeAsync(wayland, current, id, confirmedEvents, "local Linux uinput text",
                attempt, token, dialogToken, dialogPart, dialogLabel, partIdentity,
                allowBlockedAfterInput: allowComboBoxEditorKeyboard,
                allowBlockedAtAdmission: allowComboBoxEditorKeyboard && before.Window?.InputBlocked == true &&
                    before.ComboBoxEditorKeyboardAdmitted == true).ConfigureAwait(false);
        }
    }

    private async Task SendKeyStrokeAsync(TestingWaylandObservation wayland, KeyStroke stroke,
        string? expectedFocusedElementId, List<GubbTestWaylandEvent> confirmedEvents, string phase,
        ActionAttempt attempt, CancellationToken token, string? dialogToken = null, string? dialogPart = null,
        string? dialogLabel = null, string? dialogPartIdentity = null, bool allowBlockedAfterInput = false,
        bool allowBlockedAtAdmission = false)
    {
        uint[] codes = stroke.Shift
            ? [ResolveModifierCode(wayland.Keyboard!, 0xFFE1), stroke.Code]
            : [stroke.Code];
        var expectedEvents = new List<(uint Code, bool Down)>(codes.Length * 2);
        foreach (uint code in codes) expectedEvents.Add((code, true));
        for (int index = codes.Length - 1; index >= 0; index--) expectedEvents.Add((codes[index], false));

        long receiptAfterSequence = confirmedEvents.Count > 0
            ? confirmedEvents[0].Sequence - 1
            : wayland.InputSequence;
        var evidence = new GubbTestWaylandInput("unconfirmed", receiptAfterSequence, stroke.Code,
            null, confirmedEvents.ToArray());
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            VerifySameSurface(wayland);
            input.Press(codes, (attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
            Update(attempt, step => step with { Phase = phase, WaylandInput = evidence });
        }

        await ConfirmInputAsync(wayland, null, null, evidence, "keyboard-key", attempt, token,
            expectedEvents, expectedFocusedElementId, confirmedEvents, dialogToken: dialogToken,
            expectedFocusedDialogPart: dialogPart,
            expectedFocusedDialogLabel: dialogLabel,
            allowBlockedAfterInput: allowBlockedAfterInput,
            allowBlockedAtAdmission: allowBlockedAtAdmission,
            expectedFocusedDialogPartIdentity: dialogPartIdentity).ConfigureAwait(false);
    }

    private static (uint Modifier, uint Key) ResolveChord(GubbTestChord chord, TestingWaylandKeyboardState keyboard)
    {
        bool shift = chord is GubbTestChord.ShiftEnter or GubbTestChord.ShiftTab or GubbTestChord.ShiftF8 or
            GubbTestChord.ShiftF3 or GubbTestChord.ShiftHome or GubbTestChord.ShiftEnd;
        uint key = chord switch
        {
            GubbTestChord.ControlF or GubbTestChord.ControlS or GubbTestChord.ControlZ or GubbTestChord.ControlY or
            GubbTestChord.ControlA or GubbTestChord.ControlC or GubbTestChord.ControlX or GubbTestChord.ControlV =>
                ResolveLetterChord(chord, keyboard),
            GubbTestChord.ShiftEnter => ResolveKey(GubbTestKey.Enter, keyboard),
            GubbTestChord.ShiftTab => ResolveKey(GubbTestKey.Tab, keyboard),
            GubbTestChord.ShiftF8 => ResolveKey(GubbTestKey.F8, keyboard),
            GubbTestChord.ShiftF3 => ResolveKey(GubbTestKey.F3, keyboard),
            GubbTestChord.ShiftHome => ResolveKey(GubbTestKey.Home, keyboard),
            GubbTestChord.ShiftEnd => ResolveKey(GubbTestKey.End, keyboard),
            _ => throw new NotSupportedException($"Local Linux chord '{chord}' is not supported; no key was sent.")
        };
        uint modifier = ResolveModifierCode(keyboard, shift ? 0xFFE1u : 0xFFE3u);
        return (modifier, key);
    }

    private static uint ResolveLetterChord(GubbTestChord chord, TestingWaylandKeyboardState keyboard)
    {
        char letter = chord switch
        {
            GubbTestChord.ControlF => 'f', GubbTestChord.ControlS => 's', GubbTestChord.ControlZ => 'z',
            GubbTestChord.ControlY => 'y', GubbTestChord.ControlA => 'a', GubbTestChord.ControlC => 'c',
            GubbTestChord.ControlX => 'x', GubbTestChord.ControlV => 'v',
            _ => throw new ArgumentOutOfRangeException(nameof(chord))
        };
        TestingWaylandKeyMapping? match = keyboard.Keys.Where(candidate => candidate.Text.Length == 1 &&
                char.ToLowerInvariant(candidate.Text[0]) == letter)
            .Select(candidate => (TestingWaylandKeyMapping?)candidate).FirstOrDefault();
        if (match is null) throw new NotSupportedException($"The active Wayland keymap has no physical '{letter}' key.");
        return match.Value.Code;
    }

    private static uint ResolveModifierCode(TestingWaylandKeyboardState keyboard, uint expectedKeysym)
    {
        TestingWaylandKeyMapping? match = keyboard.Keys.Where(candidate => candidate.Keysym == expectedKeysym)
            .Select(candidate => (TestingWaylandKeyMapping?)candidate).FirstOrDefault();
        if (match is null) throw new NotSupportedException("The active Wayland keymap has no required left-side modifier key.");
        return match.Value.Code;
    }

    private static KeyStroke[] ResolveText(string text, TestingWaylandKeyboardState keyboard)
    {
        if (keyboard.CapsLock || keyboard.NumLock || keyboard.ScrollLock)
            throw new NotSupportedException("Local Linux text input requires Caps Lock, Num Lock, and Scroll Lock to be off; no text was inserted.");

        var strokes = new KeyStroke[text.Length];
        for (int index = 0; index < text.Length; index++)
        {
            if (text[index] is < '\u0020' or > '\u007E')
                throw new NotSupportedException("Local Linux text input supports printable ASCII only; no text was inserted.");
            string character = text[index].ToString();
            TestingWaylandKeyMapping? direct = keyboard.Keys.Where(candidate => candidate.Text == character)
                .Select(candidate => (TestingWaylandKeyMapping?)candidate).FirstOrDefault();
            if (direct is { } key)
            {
                strokes[index] = new KeyStroke(key.Code, false);
                continue;
            }
            TestingWaylandKeyMapping? shifted = keyboard.Keys.Where(candidate => candidate.ShiftedText == character)
                .Select(candidate => (TestingWaylandKeyMapping?)candidate).FirstOrDefault();
            if (shifted is { } shiftedKey)
            {
                strokes[index] = new KeyStroke(shiftedKey.Code, true);
                continue;
            }
            throw new NotSupportedException($"The active Wayland keymap cannot type U+{(int)text[index]:X4}; no text was inserted.");
        }
        return strokes;
    }

    private static bool IsFocusedElement(TestingElement? element, string? id) =>
        element is { Enabled: true, Visible: true, Focused: true } && (id is null || element.Id == id);

    private readonly record struct KeyStroke(uint Code, bool Shift);
    protected override Task WheelFilePickerRowCoreAsync(string id, string dialogToken, string exactLabel, int detents,
        ActionAttempt attempt, CancellationToken token) => Unsupported();
    private static Task Unsupported() => Task.FromException(new NotSupportedException("This Linux UiPilot operation is not yet supported."));

}
