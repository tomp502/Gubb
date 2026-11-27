using System.Diagnostics;
using Gubb.Testing.Protocol;

namespace Gubb.Testing;

internal sealed partial class Win32GubbTestSession
{
    protected override async Task TransferTabPageCoreAsync(string sourceId, string destinationId,
        GubbTestTabPageLocator source, GubbTestTabPageLocator destination, bool abortAfterMove, ActionAttempt attempt,
        CancellationToken token)
    {
        TestingTabActionTarget sourceTarget = source.Target is { Action: "select" } sourceCandidate
            ? sourceCandidate : throw new InvalidOperationException("The source locator is not an exact generated page header.");
        TestingTabActionTarget destinationTarget = destination.Target is { Action: "select" } destinationCandidate
            ? destinationCandidate : throw new InvalidOperationException("The destination locator is not an exact generated page header.");
        if (source.WindowId != destination.WindowId || source.WindowId != WindowInfo?.Id ||
            sourceTarget.Index < 0 || destinationTarget.Index < 0 || sourceTarget.OwnerIdentity == destinationTarget.OwnerIdentity)
            throw new InvalidOperationException("Linked transfer requires two exact page headers in the current ordinary window; no input was sent.");
        nint targetWindow = TargetWindow(null);
        if (_initialWindow is not { } initialWindow || initialWindow.Id != source.WindowId ||
            targetWindow != (nint)initialWindow.Handle)
            throw new InvalidOperationException("The linked TabView locators belong to a replaced window; no input was sent.");

        Update(attempt, step => step with { Phase = "observe exact linked source and destination headers" });
        TestingObservation sourceObservation = await ObserveTabActionStateAsync(sourceId, attempt, token).ConfigureAwait(false);
        TestingObservation destinationObservation = await ObserveTabActionStateAsync(destinationId, attempt, token).ConfigureAwait(false);
        ValidateTransferPair(sourceObservation, destinationObservation, sourceTarget, destinationTarget);
        if (sourceObservation.Window is not { InputBlocked: false } || destinationObservation.Window is not { InputBlocked: false })
            throw new InvalidOperationException("Native input is blocked for one linked TabView endpoint; no input was sent.");
        if (sourceObservation.Window is not { } sourceWindow || destinationObservation.Window is not { } destinationWindow ||
            !SameDataGridWindow(sourceWindow, destinationWindow) || !SameDataGridWindow(sourceWindow, initialWindow))
            throw new InvalidOperationException("The linked TabViews do not share the current observed window geometry; no input was sent.");

        Win32TestDesktop.ClickPoint sourcePoint = Win32TestDesktop.GetClickPoint(sourceWindow, processId,
            sourceTarget.X, sourceTarget.Y);
        Win32TestDesktop.ClickPoint destinationPoint = Win32TestDesktop.GetClickPoint(destinationWindow, processId,
            destinationTarget.X, destinationTarget.Y);
        if (sourcePoint.Screen == destinationPoint.Screen)
            throw new InvalidOperationException("The exact linked source and destination header hits map to the same native point; no input was sent.");
        await EnsureForegroundAsync(targetWindow, processId, attempt, token).ConfigureAwait(false);
        _ = await ObserveAdmittedTabHeaderAsync(sourceId, sourceTarget, sourceWindow, attempt, token).ConfigureAwait(false);
        _ = await ObserveAdmittedTabHeaderAsync(destinationId, destinationTarget, destinationWindow, attempt, token).ConfigureAwait(false);

        Update(attempt, step => step with { Phase = "recheck exact linked headers before source pointer movement" });
        TestingObservation beforeMoveSource = await ObserveTabActionStateAsync(sourceId, attempt, token).ConfigureAwait(false);
        TestingObservation beforeMoveDestination = await ObserveTabActionStateAsync(destinationId, attempt, token).ConfigureAwait(false);
        ValidateTransferPair(beforeMoveSource, beforeMoveDestination, sourceTarget, destinationTarget);
        if (beforeMoveSource.Window is not { InputBlocked: false } || beforeMoveDestination.Window is not { InputBlocked: false })
            throw new InvalidOperationException("Native input became blocked before the source drag; no button was sent.");
        if (beforeMoveSource.Window is not { } beforeSourceWindow || beforeMoveDestination.Window is not { } beforeDestinationWindow ||
            !SameDataGridWindow(sourceWindow, beforeSourceWindow) || !SameDataGridWindow(destinationWindow, beforeDestinationWindow))
            throw new InvalidOperationException("The linked window or header geometry changed before pointer movement; no input was sent.");
        _ = await ObserveAdmittedTabHeaderAsync(sourceId, sourceTarget, beforeSourceWindow, attempt, token).ConfigureAwait(false);
        _ = await ObserveAdmittedTabHeaderAsync(destinationId, destinationTarget, beforeDestinationWindow, attempt, token).ConfigureAwait(false);
        sourcePoint = Win32TestDesktop.GetClickPoint(beforeSourceWindow, processId, sourceTarget.X, sourceTarget.Y);
        destinationPoint = Win32TestDesktop.GetClickPoint(beforeDestinationWindow, processId,
            destinationTarget.X, destinationTarget.Y);

        Update(attempt, step => step with { Phase = "move pointer to exact source TabView header" });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            if (TargetWindow(null) != targetWindow) throw new InvalidOperationException("The ordinary HWND changed before TabView drag input.");
            Win32TestDesktop.MovePointer(targetWindow, processId, sourcePoint.Screen);
        }
        Update(attempt, step => step with { Phase = "recheck exact source header and native pointer before drag down" });
        TestingObservation atSourceSource = await ObserveTabActionStateAsync(sourceId, attempt, token).ConfigureAwait(false);
        TestingObservation atSourceDestination = await ObserveTabActionStateAsync(destinationId, attempt, token).ConfigureAwait(false);
        ValidateTransferPair(atSourceSource, atSourceDestination, sourceTarget, destinationTarget);
        if (atSourceSource.Window is not { InputBlocked: false } || atSourceDestination.Window is not { InputBlocked: false } ||
            atSourceSource.Window is not { } atSourceSourceWindow || atSourceDestination.Window is not { } atSourceDestinationWindow ||
            !SameDataGridWindow(sourceWindow, atSourceSourceWindow) || !SameDataGridWindow(destinationWindow, atSourceDestinationWindow) ||
            !NativePointerAt(targetWindow, processId, atSourceSourceWindow, sourcePoint.Screen))
            throw new InvalidOperationException("The exact source header, endpoint pair or pointer changed before drag down; no button was sent.");
        _ = await ObserveAdmittedTabHeaderAsync(sourceId, sourceTarget, atSourceSourceWindow, attempt, token).ConfigureAwait(false);

        bool leftDownInserted = false;
        bool leftUpInserted = false;
        long lastHostMoveSerial = atSourceSourceWindow.ContentPointerMoveMessageSerial ?? 0;
        void RecordLeftDown(int attempted, int inserted)
        {
            RecordInsertion(attempt, attempted, inserted);
            if (inserted > 0) leftDownInserted = true;
        }
        void RecordLeftUp(int attempted, int inserted)
        {
            RecordInsertion(attempt, attempted, inserted);
            if (inserted > 0) leftUpInserted = true;
        }
        void RecordKey(int attempted, int inserted) => RecordInsertion(attempt, attempted, inserted);

        try
        {
            Update(attempt, step => step with { Phase = "press exact source TabView generated header" });
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                if (TargetWindow(null) != targetWindow || Win32TestDesktop.GetClickPoint(beforeSourceWindow, processId,
                        sourceTarget.X, sourceTarget.Y).Screen != sourcePoint.Screen)
                    throw new InvalidOperationException("The source HWND or generated header hit changed before drag down.");
                Win32TestDesktop.SendLeftButtonDown(targetWindow, processId, sourcePoint.Screen, RecordLeftDown);
            }
            await WaitForWindowCaptureAsync(targetWindow, expected: true, token).ConfigureAwait(false);

            Update(attempt, step => step with { Phase = "recheck linked source and destination before captured move" });
            TestingObservation afterDownSource = await ObserveTabActionStateAsync(sourceId, attempt, token).ConfigureAwait(false);
            TestingObservation afterDownDestination = await ObserveTabActionStateAsync(destinationId, attempt, token).ConfigureAwait(false);
            ValidateTransferPair(afterDownSource, afterDownDestination, sourceTarget, destinationTarget);
            if (afterDownSource.Window is not { } afterDownSourceWindow || afterDownDestination.Window is not { } afterDownDestinationWindow ||
                !SameDataGridWindow(sourceWindow, afterDownSourceWindow) || !SameDataGridWindow(destinationWindow, afterDownDestinationWindow))
                throw new InvalidOperationException("The exact linked endpoints or window changed after source down; drag cancelled.");
            lastHostMoveSerial = afterDownDestinationWindow.ContentPointerMoveMessageSerial ?? lastHostMoveSerial;
            destinationPoint = Win32TestDesktop.GetClickPoint(afterDownDestinationWindow, processId,
                destinationTarget.X, destinationTarget.Y);

            Update(attempt, step => step with { Phase = "move captured pointer to exact destination TabView header" });
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                if (TargetWindow(null) != targetWindow) throw new InvalidOperationException("The HWND changed during the captured TabView drag.");
                Win32TestDesktop.MoveCapturedPointer(targetWindow, processId, destinationPoint.Screen, token);
            }
            await WaitForWindowCaptureAsync(targetWindow, expected: true, token).ConfigureAwait(false);
            if (afterDownDestination.Window?.ContentPointerMoveMessageSerial is not { } moveSerial)
                throw new InvalidOperationException("The host did not expose a pointer move serial before the captured TabView move.");
            Update(attempt, step => step with { Phase = "wait for exact host acknowledgement of destination pointer" });
            TestingObservation beforeDropDestination = await WaitForTabPointerAcknowledgementAsync(destinationId,
                destinationPoint.LogicalX, destinationPoint.LogicalY, moveSerial, targetWindow,
                destinationPoint.Screen, attempt, token).ConfigureAwait(false);
            lastHostMoveSerial = beforeDropDestination.Window!.ContentPointerMoveMessageSerial!.Value;
            TestingObservation beforeDropSource = await ObserveTabActionStateAsync(sourceId, attempt, token).ConfigureAwait(false);
            ValidateTransferPair(beforeDropSource, beforeDropDestination, sourceTarget, destinationTarget);
            if (beforeDropSource.Window is not { } beforeDropSourceWindow || beforeDropDestination.Window is not { } beforeDropDestinationWindow ||
                !SameDataGridWindow(sourceWindow, beforeDropSourceWindow) || !SameDataGridWindow(destinationWindow, beforeDropDestinationWindow) ||
                !NativePointerAt(targetWindow, processId, beforeDropDestinationWindow, destinationPoint.Screen) ||
                beforeDropDestinationWindow.PointerX != destinationPoint.LogicalX ||
                beforeDropDestinationWindow.PointerY != destinationPoint.LogicalY)
                throw new InvalidOperationException("The exact destination drop or native window changed before release; drag cancelled.");
            Win32TestDesktop.VerifyForeground(targetWindow, processId);
            await WaitForWindowCaptureAsync(targetWindow, expected: true, token).ConfigureAwait(false);

            if (abortAfterMove)
            {
                await CancelAndReleaseTabTransferAsync(targetWindow, sourcePoint.Screen, attempt,
                    sourceId, sourceTarget, sourceWindow, sourcePoint.LogicalX, sourcePoint.LogicalY,
                    lastHostMoveSerial, RecordKey, RecordLeftUp).ConfigureAwait(false);
            }
            else
            {
                Update(attempt, step => step with { Phase = "release exact linked TabView transfer at admitted destination" });
                lock (InputGate)
                {
                    VerifyCanSendInput(token);
                    if (TargetWindow(null) != targetWindow) throw new InvalidOperationException("The HWND changed before TabView transfer release.");
                    Win32TestDesktop.VerifyWindowCapture(targetWindow);
                    if (Win32TestDesktop.GetClickPoint(beforeDropDestinationWindow, processId,
                            destinationTarget.X, destinationTarget.Y).Screen != destinationPoint.Screen ||
                        !NativePointerAt(targetWindow, processId, beforeDropDestinationWindow, destinationPoint.Screen))
                        throw new InvalidOperationException("The exact destination header or native pointer changed before transfer release.");
                    Win32TestDesktop.SendLeftButtonUp(RecordLeftUp);
                }
                await WaitForWindowCaptureAsync(targetWindow, expected: false, CancellationToken.None).ConfigureAwait(false);
                Win32TestDesktop.VerifyNoNativeCapture();
            }
        }
        catch (Exception actionError)
        {
            if (leftDownInserted && !leftUpInserted)
            {
                try
                {
                    await CancelAndReleaseTabTransferAsync(targetWindow, sourcePoint.Screen, attempt,
                        sourceId, sourceTarget, sourceWindow, sourcePoint.LogicalX, sourcePoint.LogicalY,
                        lastHostMoveSerial, RecordKey, RecordLeftUp).ConfigureAwait(false);
                }
                catch (Exception cleanupError)
                {
                    throw new AggregateException("The TabView transfer failed and its owned drag cleanup also failed.",
                        actionError, cleanupError);
                }
            }
            throw;
        }

        Update(attempt, step => step with { Phase = "verify transferred page identity and both committed orders" });
        TestingObservation finalSource = await ObserveTabActionStateAsync(sourceId, attempt, token).ConfigureAwait(false);
        TestingObservation finalDestination = await ObserveTabActionStateAsync(destinationId, attempt, token).ConfigureAwait(false);
        if (abortAfterMove)
        {
            if (finalSource.TabAction is not { } abortedSource || finalDestination.TabAction is not { } abortedDestination ||
                finalSource.Window is not { } abortedSourceWindow || finalDestination.Window is not { } abortedDestinationWindow ||
                !SameDataGridWindow(sourceWindow, abortedSourceWindow) || !SameDataGridWindow(destinationWindow, abortedDestinationWindow) ||
                abortedSource.StructureRevision != sourceTarget.StructureRevision ||
                abortedDestination.StructureRevision != destinationTarget.StructureRevision ||
                abortedSource.Pages.Count(page => page.PageIdentity == sourceTarget.PageIdentity) != 1 ||
                abortedDestination.Pages.Any(page => page.PageIdentity == sourceTarget.PageIdentity))
                throw new InvalidOperationException("The cancelled linked drag did not preserve the source page or changed the destination.");
            return;
        }
        if (finalSource.TabAction is not { } sourceState || finalDestination.TabAction is not { } destinationState ||
            finalSource.Window is not { } finalSourceWindow || finalDestination.Window is not { } finalDestinationWindow ||
            !SameDataGridWindow(sourceWindow, finalSourceWindow) || !SameDataGridWindow(destinationWindow, finalDestinationWindow) ||
            sourceState.Pages.Any(page => page.PageIdentity == sourceTarget.PageIdentity) ||
            destinationState.Pages.Count(page => page.PageIdentity == sourceTarget.PageIdentity) != 1)
            throw new InvalidOperationException("The linked drag released, but the exact page did not move once under the same logical identity into the destination.");
    }

    private async Task CancelAndReleaseTabTransferAsync(nint window, Win32TestDesktop.PixelPoint sourcePoint, ActionAttempt attempt,
        string sourceId, TestingTabActionTarget sourceTarget, TestingWindow expectedSourceWindow,
        double sourceX, double sourceY, long previousMoveSerial,
        Action<int, int> recordKey, Action<int, int> recordLeftUp)
    {
        Update(attempt, step => step with { Phase = "cancel owned TabView drag with Escape" });
        Exception? escapeFailure = null;
        bool unexpectedCaptureLoss = false;
        lock (InputGate)
        {
            if (TargetWindow(null) != window) throw new InvalidOperationException("The HWND changed before owned TabView drag cancellation.");
            bool exactCapture = Win32TestDesktop.HasWindowCapture(window);
            if (exactCapture)
            {
                try { Win32TestDesktop.PressEscapeDuringCapturedLeftDrag(window, processId, recordKey); }
                catch (Exception error) { escapeFailure = error; }
            }
            else if (!Win32TestDesktop.HasNativeCapture())
            {
                unexpectedCaptureLoss = true;
            }
            else
            {
                throw new InvalidOperationException("A different HWND owns native capture; the TabView driver will not send cancellation or release input there.");
            }
        }
        Exception? captureRetirementFailure = null;
        try { await WaitForTabCaptureRetiredAsync(window).ConfigureAwait(false); }
        catch (TimeoutException error) { captureRetirementFailure = error; }
        bool captureRetired = !Win32TestDesktop.HasNativeCapture();
        if (!captureRetired && Win32TestDesktop.HasWindowCapture(window) &&
            (escapeFailure is not null || captureRetirementFailure is not null))
        {
            try
            {
                if (TargetWindow(null) != window)
                    throw new InvalidOperationException("The ordinary HWND changed before emergency TabView capture cancellation.");
                Win32TestDesktop.CancelCapturedWindowInput(window, processId);
            }
            catch (Exception error)
            {
                captureRetirementFailure = captureRetirementFailure is null ? error :
                    new AggregateException("Escape/capture retirement failed and bounded WM_CANCELMODE cleanup also failed.",
                        captureRetirementFailure, error);
            }
            try { await WaitForTabCaptureRetiredAsync(window).ConfigureAwait(false); }
            catch (TimeoutException error)
            {
                captureRetirementFailure = captureRetirementFailure is null ? error :
                    new AggregateException("The TabView capture did not retire after bounded emergency cancellation.",
                        captureRetirementFailure, error);
            }
            captureRetired = !Win32TestDesktop.HasNativeCapture();
        }
        if (!captureRetired)
        {
            if (Win32TestDesktop.HasNativeCapture() && !Win32TestDesktop.HasWindowCapture(window))
                throw new InvalidOperationException("A different HWND owns native capture; the TabView driver will not release the drag input.");
            Exception? failure = escapeFailure is null ? captureRetirementFailure :
                captureRetirementFailure is null ? escapeFailure :
                new AggregateException("Escape insertion and TabView capture retirement both failed.", escapeFailure, captureRetirementFailure);
            throw new InvalidOperationException("Native capture remains on the TabView HWND; the driver will not release while the drag could still commit.",
                failure);
        }
        Update(attempt, step => step with { Phase = "return owned pointer to source header for cleanup release" });
        Exception? sourceAcknowledgementFailure = null;
        if (TargetWindow(null) != window)
            throw new InvalidOperationException("The ordinary HWND changed after TabView capture retired; the driver will not release input.");
        Win32TestDesktop.MoveOwnedPointerForRelease(window, processId, sourcePoint);
        try
        {
            using var acknowledgementDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            TestingObservation sourceAck = await WaitForTabPointerAcknowledgementAsync(sourceId, sourceX, sourceY, previousMoveSerial,
                window, sourcePoint, attempt, acknowledgementDeadline.Token).ConfigureAwait(false);
            RequireExactSourceReleaseTarget(sourceAck, sourceTarget, expectedSourceWindow);
        }
        catch (Exception error) { sourceAcknowledgementFailure = error; }
        Update(attempt, step => step with { Phase = "release left button owned by cancelled TabView drag" });
        lock (InputGate)
        {
            if (TargetWindow(null) != window)
                throw new InvalidOperationException("The ordinary HWND changed before releasing the cancelled TabView drag input.");
            Win32TestDesktop.ReleaseOwnedLeftButton(window, processId, sourcePoint, recordLeftUp);
        }
        await WaitForTabCaptureRetiredAsync(window).ConfigureAwait(false);
        if (escapeFailure is not null || captureRetirementFailure is not null)
        {
            Exception failure = escapeFailure is null ? captureRetirementFailure! :
                captureRetirementFailure is null ? escapeFailure :
                new AggregateException("Escape insertion and TabView capture retirement both failed.", escapeFailure, captureRetirementFailure);
            throw new InvalidOperationException("TabView cancellation failed; bounded cleanup retired capture before releasing the owned button.",
                failure);
        }
        if (unexpectedCaptureLoss)
            throw new InvalidOperationException("Native capture was unexpectedly lost before Escape; the owned left button was safely released after capture ended.");
        if (sourceAcknowledgementFailure is not null)
            throw new InvalidOperationException("The host did not acknowledge the returned source pointer; the owned left button was released at the native source hit.", sourceAcknowledgementFailure);
    }

    private static async Task WaitForTabCaptureRetiredAsync(nint window)
    {
        long start = Stopwatch.GetTimestamp();
        TimeSpan timeout = TimeSpan.FromSeconds(2);
        while (Win32TestDesktop.HasNativeCapture())
        {
            if (!Win32TestDesktop.HasWindowCapture(window))
                throw new InvalidOperationException("A different HWND owns native capture during TabView cleanup.");
            if (Stopwatch.GetElapsedTime(start) >= timeout)
                throw new TimeoutException("The captured TabView drag did not retire within two seconds.");
            await Task.Delay(10, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static void RequireExactSourceReleaseTarget(TestingObservation observation,
        TestingTabActionTarget sourceTarget, TestingWindow expectedSourceWindow)
    {
        if (observation.TabAction is not { } state || observation.Window is not { } window ||
            !SameDataGridWindow(expectedSourceWindow, window) || !MatchesTransferPage(state, sourceTarget, requireTransferable: true))
            throw new InvalidOperationException("The source header identity, attachment, placement or window changed before owned release.");
    }

    private async Task<TestingObservation> ObserveAdmittedTabHeaderAsync(string id,
        TestingTabActionTarget target, TestingWindow expectedWindow, ActionAttempt attempt,
        CancellationToken token)
    {
        Win32TestDesktop.ClickPoint point = Win32TestDesktop.GetClickPoint(expectedWindow, processId,
            target.X, target.Y);
        TestingTabActionTarget projected = target with { X = point.LogicalX, Y = point.LogicalY };
        TestingObservation observation = await ObserveAsync(new TestingRequest(id, projected.X, projected.Y)
        {
            TabActionProtocol = TestingProtocol.TabViewActionProtocolName,
            TabActionTarget = projected
        }, attempt, token, allowUnsupported: true, allowAmbiguous: true, recordText: false).ConfigureAwait(false);
        if (!IsAdmitted(observation) || observation.TabAction is not { Action: { Geometry: { } geometry } } ||
            !SameActionGeometry(target.ExpectedGeometry, geometry) || observation.Window is not { } currentWindow ||
            !SameDataGridWindow(expectedWindow, currentWindow))
            throw Refused(observation, "The exact projected TabView header hit is not admitted; no input was sent.");
        return observation;
    }

    private async Task<TestingObservation> WaitForTabPointerAcknowledgementAsync(string id, double x, double y,
        long previousMoveSerial, nint window, Win32TestDesktop.PixelPoint screenPoint,
        ActionAttempt attempt, CancellationToken token)
    {
        long started = Stopwatch.GetTimestamp();
        while (true)
        {
            TestingObservation observation = await ObserveTabActionStateAsync(id, attempt, token).ConfigureAwait(false);
            if (observation.Window is { } current && current.ContentPointerMoveMessageSerial is { } serial &&
                serial > previousMoveSerial && current.PointerX == x && current.PointerY == y &&
                NativePointerAt(window, processId, current, screenPoint))
                return observation;
            if (Stopwatch.GetElapsedTime(started) >= TimeSpan.FromSeconds(2))
                throw new InvalidOperationException("The host did not acknowledge the exact destination TabView pointer within two seconds; drag cancelled.");
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    private static bool NativePointerAt(nint window, uint processId, TestingWindow observation,
        Win32TestDesktop.PixelPoint screenPoint)
    {
        Win32TestDesktop.PointerEvidence pointer = Win32TestDesktop.ReadPointerEvidence(window, processId, observation);
        return pointer.Screen == screenPoint && pointer.HitWindow == window && pointer.ForegroundWindow == window;
    }

    private async Task<TestingObservation> ObserveTabActionStateAsync(string id, ActionAttempt attempt,
        CancellationToken token)
    {
        TestingObservation observation = await ObserveAsync(new TestingRequest(id)
        {
            TabActionProtocol = TestingProtocol.TabViewActionProtocolName
        }, attempt, token, allowUnsupported: true, allowAmbiguous: true, recordText: false).ConfigureAwait(false);
        if (observation.TabActionProtocol != TestingProtocol.TabViewActionProtocolName || observation.TabAction is null)
            throw new NotSupportedException("The application host does not support linked TabView transfer observation.");
        if (observation.Status != "ok")
            throw new InvalidOperationException($"Linked TabView endpoint observation returned '{CleanNullable(observation.Status)}'. {CleanNullable(observation.Detail)}");
        return observation;
    }

    private static void ValidateTransferPair(TestingObservation sourceObservation, TestingObservation destinationObservation,
        TestingTabActionTarget sourceTarget, TestingTabActionTarget destinationTarget)
    {
        if (sourceObservation.TabAction is not { } source || destinationObservation.TabAction is not { } destination ||
            sourceObservation.Window is not { Host: "Win32" } ||
            destinationObservation.Window is not { Host: "Win32" } ||
            source.DockLinkIdentity <= 0 || source.DockLinkIdentity != destination.DockLinkIdentity ||
            source.PeerOwnerIdentity != destination.OwnerIdentity || destination.PeerOwnerIdentity != source.OwnerIdentity ||
            source.PeerOwnerAttachment != destination.OwnerAttachment || destination.PeerOwnerAttachment != source.OwnerAttachment ||
            source.PeerStructureRevision != destination.StructureRevision || destination.PeerStructureRevision != source.StructureRevision ||
            !source.CanTransferPages ||
            !MatchesTransferPage(source, sourceTarget, requireTransferable: true) ||
            !MatchesTransferPage(destination, destinationTarget, requireTransferable: false))
            throw new InvalidOperationException("The exact TabView pages are not current endpoints of one live linked transfer pair.");
    }

    private static bool MatchesTransferPage(TestingTabActionState state, TestingTabActionTarget target,
        bool requireTransferable)
    {
        if (state.OwnerIdentity != target.OwnerIdentity || state.OwnerAttachment != target.OwnerAttachment ||
            state.StructureRevision != target.StructureRevision || (uint)target.Index >= (uint)state.Pages.Count) return false;
        TestingTabActionPage page = state.Pages[target.Index];
        return page.PageIdentity == target.PageIdentity && page.PageAttachment == target.PageAttachment &&
            page.HeaderIdentity == target.ButtonIdentity && page.HeaderAttachment == target.ButtonAttachment &&
            (!requireTransferable || page.Transferable) && page.HeaderGeometry is { } geometry &&
            SameActionGeometry(target.ExpectedGeometry, geometry) &&
            geometry.HitX == target.X && geometry.HitY == target.Y;
    }
}
