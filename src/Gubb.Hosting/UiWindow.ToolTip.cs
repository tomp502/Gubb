using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.UiPilot.Protocol;
using Gubb.Ui;

namespace Gubb.Hosting;

public sealed partial class UiWindow
{
    private readonly Dictionary<Control, ToolTipRegistration> _toolTipRegistrations = new(ReferenceEqualityComparer.Instance);
    private long _toolTipGeneration;
    private ToolTipAttempt? _toolTipAttempt;
    private ToolTipOverlaySession? _toolTipOverlay;
    private ToolTipOverlaySession? _retainedToolTipOverlay;
    private List<ToolTipOverlaySession>? _deferredToolTipOverlayDisposals;
    private int _toolTipOverlayCaptureDepth;
    private ToolTipRegistration? _toolTipObservedRegistration;
    /// <summary>Registers a tooltip for a live control in this window.</summary>
    /// <param name="target">The control whose visible placement triggers the tooltip.</param>
    /// <param name="text">The tooltip text.</param>
    /// <returns>A token that removes the tooltip when disposed.</returns>
    /// <remarks>The tooltip opens after an eligible pointer hover remains over the control for 500 milliseconds. This overload keeps the supplied text unchanged.</remarks>
    public IDisposable RegisterToolTip(Control target, string text)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(text);
        VerifyOpen();
        ValidateToolTipText(text);
        var registration = new ToolTipRegistration(this, target, text);
        AddToolTipRegistration(target, registration);
        return registration;
    }

    /// <summary>Registers a tooltip whose plain text is read when it opens or is explicitly refreshed.</summary>
    /// <param name="target">The control whose visible placement triggers the tooltip.</param>
    /// <param name="getText">Returns the current tooltip text, or <see langword="null"/> to suppress or dismiss it.</param>
    /// <returns>A token that removes the tooltip when disposed.</returns>
    /// <remarks>The supplier runs only when an eligible 500 millisecond hover is admitted or when its visible tooltip is explicitly refreshed. Paints and theme changes reuse the displayed text. Returning <see langword="null"/> suppresses or dismisses the tooltip until a new hover begins.</remarks>
    public IDisposable RegisterToolTip(Control target, Func<string?> getText)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(getText);
        VerifyOpen();
        var registration = new ToolTipRegistration(this, target, getText);
        AddToolTipRegistration(target, registration);
        return registration;
    }

    /// <summary>Refreshes the current visible tooltip by reading its registered text again.</summary>
    /// <param name="target">The control whose visible tooltip should be refreshed.</param>
    /// <returns><see langword="true"/> when the current tooltip was refreshed or dismissed; otherwise, <see langword="false"/>.</returns>
    /// <remarks>A successful refresh keeps the tooltip's original five-second expiry; it does not restart the timer.</remarks>
    public bool RefreshToolTip(Control target)
    {
        ArgumentNullException.ThrowIfNull(target);
        VerifyOwnerThread();
        if (_interactionsStopped || _context.IsRetained || _state != UiWindowState.Open ||
            _toolTipOverlay is not { } overlay ||
            !ReferenceEquals(overlay.Target, target))
            return false;
        if (overlay.Registration.IsResolving) return false;

        long generation = overlay.Generation;
        ToolTipRegistration registration = overlay.Registration;
        bool hasInitialHit = IsCurrentToolTipSession(overlay, generation) &&
            overlay.MainCoordinator.TryGetActualHitPlacement(overlay.PointerX, overlay.PointerY, out Control? initialHit,
                out _, out _, out _) &&
            ReferenceEquals(initialHit, target) && IsCurrentToolTipSession(overlay, generation);
        if (!hasInitialHit)
        {
            RetireToolTipOverlayIfCurrent(overlay, generation, dismissCurrentTarget: true);
            return false;
        }

        if (!TryResolveToolTipText(registration, out string? text))
        {
            RetireToolTipOverlayIfCurrent(overlay, generation, dismissCurrentTarget: true);
            return false;
        }

        if (!IsCurrentToolTipSession(overlay, generation))
        {
            RetireToolTipOverlayIfCurrent(overlay, generation, dismissCurrentTarget: true);
            return false;
        }
        bool hasCurrentHit = overlay.MainCoordinator.TryGetActualHitPlacement(overlay.PointerX, overlay.PointerY,
            out Control? refreshedHit, out LogicalBounds refreshedBounds, out LogicalBounds refreshedClip, out _);
        if (!hasCurrentHit || !ReferenceEquals(refreshedHit, target) ||
            !IsCurrentToolTipSession(overlay, generation))
        {
            RetireToolTipOverlayIfCurrent(overlay, generation, dismissCurrentTarget: true);
            return false;
        }
        if (text is null)
        {
            RetireToolTipOverlayIfCurrent(overlay, generation, dismissCurrentTarget: true);
            return true;
        }
        bool anchorChanged = refreshedBounds != overlay.TargetBounds || refreshedClip != overlay.TargetClip;
        if (string.Equals(overlay.Text, text, StringComparison.Ordinal) && !anchorChanged) return true;

        StyleSheet[] ownerThemes = Content.Root.ThemeStyleSheets.ToArray();
        StyleSheet[] ownerAuthorSheets = Content.Root.StyleSheets.ToArray();
        bool refreshed = TryRefreshToolTipOverlay(overlay, text, refreshedBounds, refreshedClip,
            ownerThemes, ownerAuthorSheets);
        if (!refreshed)
        {
            RetireToolTipOverlayIfCurrent(overlay, generation, dismissCurrentTarget: true);
            return false;
        }
        _native?.Invalidate();
        return true;
    }

    private void AddToolTipRegistration(Control target, ToolTipRegistration registration)
    {
        if (_interactionsStopped)
            throw new InvalidOperationException("Tool tips cannot be registered after window interactions have stopped.");
        if (target.IsDisposed || target.OwnerThreadId != _ownerThread || !BelongsToContent(target))
            throw new ArgumentException("The tool-tip target must be a live control in this window's content tree.", nameof(target));
        if (_toolTipRegistrations.ContainsKey(target))
            throw new InvalidOperationException("This control already has a tool tip registered in this window.");
        _toolTipRegistrations.Add(target, registration);
    }

    internal bool IsTestingToolTipTargetRegistered(GubbTestHost.Connection connection, Control target)
    {
        VerifyOwnerThread();
        return ReferenceEquals(_testingHost, connection) && _state == UiWindowState.Open && !_context.IsRetained &&
            !target.IsDisposed && target.IsAttached && BelongsToContent(target) &&
            _toolTipRegistrations.ContainsKey(target);
    }

    internal bool HasCurrentDrawableToolTipForTesting(Control target, long geometryRevision,
        double? requestedX, double? requestedY, out long generation)
    {
        VerifyOwnerThread();
        generation = 0;
        if (_toolTipOverlay is not { } overlay || !ReferenceEquals(overlay.Target, target) ||
            overlay.AttachmentVersion != target.AttachmentVersion || geometryRevision != _interactionGeometryRevision ||
            requestedX is double x && (x != overlay.PointerX || requestedY != overlay.PointerY) ||
            !IsCurrentDrawableToolTipOverlay(overlay, overlay.Generation)) return false;
        generation = overlay.Generation;
        return true;
    }

    internal bool CanAdmitTestingToolTipTarget(Control target)
    {
        VerifyOwnerThread();
        if (_native is not { } native || _coordinator is not { } coordinator ||
            _testingHost is not { } connection || !IsTestingToolTipTargetRegistered(connection, target)) return false;
        UiNativeInputFacts facts = native.ReadInputFacts();
        return native.IsTestingSurfaceVisible && facts.HostAlive && facts.Active && facts.KeyboardFocused &&
            !IsTestingInputBlocked(coordinator, facts);
    }

    private static void ValidateToolTipText(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new ArgumentException("Tool-tip text must not be whitespace.", nameof(text));
        for (int i = 0; i < text.Length; i++)
        {
            char value = text[i];
            if (char.IsControl(value) || value is '\u2028' or '\u2029')
                throw new ArgumentException("Tool-tip text must be a single paragraph without control characters.", nameof(text));
            if (char.IsHighSurrogate(value))
            {
                if (i + 1 >= text.Length || !char.IsLowSurrogate(text[i + 1]))
                    throw new ArgumentException("Tool-tip text must contain well-formed UTF-16.", nameof(text));
                i++;
            }
            else if (char.IsLowSurrogate(value))
                throw new ArgumentException("Tool-tip text must contain well-formed UTF-16.", nameof(text));
        }
    }

    private bool TryResolveToolTipText(ToolTipRegistration registration, out string? text)
    {
        text = registration.FixedText;
        Func<string?>? getText = registration.GetText;
        if (getText is null) return true;
        if (registration.IsResolving) return false;

        string? resolved = null;
        registration.IsResolving = true;
        try
        {
            bool succeeded = Invoke(() =>
            {
                resolved = getText();
                if (resolved is not null) ValidateToolTipText(resolved);
            });
            if (!succeeded) return false;
        }
        finally
        {
            registration.IsResolving = false;
        }

        text = resolved;
        return true;
    }

    private sealed class ToolTipRegistration : IDisposable
    {
        private readonly int _ownerThread;
        private UiWindow? _owner;
        private Control? _target;
        private readonly string? _fixedText;
        private Func<string?>? _getText;
        internal bool IsResolving { get; set; }
        private bool _disposed;

        internal ToolTipRegistration(UiWindow owner, Control target, string text)
        {
            _ownerThread = owner._ownerThread;
            _owner = owner;
            _target = target;
            _fixedText = text;
        }

        internal ToolTipRegistration(UiWindow owner, Control target, Func<string?> getText)
        {
            _ownerThread = owner._ownerThread;
            _owner = owner;
            _target = target;
            _getText = getText;
        }

        internal Control Target => _target ?? throw new ObjectDisposedException(nameof(ToolTipRegistration));
        internal string? FixedText => _fixedText;
        internal Func<string?>? GetText => _getText;
        internal bool IsDismissed { get; set; }
        public void Dispose()
        {
            if (Environment.CurrentManagedThreadId != _ownerThread)
                throw new InvalidOperationException("Tool-tip registrations are owner-thread-only.");
            if (_disposed) return;
            _disposed = true;
            UiWindow? owner = _owner;
            Control? target = _target;
            _owner = null;
            _target = null;
            _getText = null;
            IsDismissed = false;
            if (owner is not null && target is not null) owner.UnregisterToolTip(this, target);
        }
        internal void Detach()
        {
            _disposed = true;
            _owner = null;
            _target = null;
            _getText = null;
            IsDismissed = false;
        }
    }

    private sealed class ToolTipAttempt(long generation, ToolTipRegistration registration,
        ControlCoordinator coordinator, long attachmentVersion, long geometryRevision,
        double pointerX, double pointerY)
    {
        private readonly CancellationTokenSource _cancellation = new();
        internal long Generation { get; } = generation;
        internal ToolTipRegistration Registration { get; } = registration;
        internal Control Target { get; } = registration.Target;
        internal ControlCoordinator Coordinator { get; } = coordinator;
        internal long AttachmentVersion { get; } = attachmentVersion;
        internal long GeometryRevision { get; } = geometryRevision;
        internal double PointerX { get; private set; } = pointerX;
        internal double PointerY { get; private set; } = pointerY;

        internal void SetPointer(double x, double y) { PointerX = x; PointerY = y; }

        internal void StartDelay(UiPostHandle posts, Action<long> complete)
        {
            _ = DelayShow(posts, complete, Generation, _cancellation.Token);
        }

        internal void Cancel()
        {
            try { _cancellation.Cancel(); }
            catch (ObjectDisposedException) { }
            _cancellation.Dispose();
        }

        internal void Complete() => _cancellation.Dispose();

        private static async Task DelayShow(UiPostHandle posts, Action<long> complete, long generation,
            CancellationToken cancellationToken)
        {
            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken).ConfigureAwait(false);
                posts.TryPost(() => complete(generation));
            }
            catch (OperationCanceledException) { }
        }
    }

    private void UnregisterToolTip(ToolTipRegistration registration, Control target)
    {
        if (!_toolTipRegistrations.TryGetValue(target, out ToolTipRegistration? current) || !ReferenceEquals(current, registration))
        {
            registration.Detach();
            return;
        }
        _toolTipRegistrations.Remove(target);
        if (ReferenceEquals(_toolTipObservedRegistration, current)) _toolTipObservedRegistration = null;
        registration.Detach();
        if ((_toolTipAttempt is { } attempt && ReferenceEquals(attempt.Registration, current)) ||
            (_toolTipOverlay is { } overlay && ReferenceEquals(overlay.Registration, current))) RetireToolTipAttempt();

        if (_toolTipRegistrations.Count == 0)
        {
            _toolTipObservedRegistration = null;
        }
    }

    internal void ObserveToolTipPointerMove(double x, double y)
    {
        if (_toolTipRegistrations.Count == 0 || _state != UiWindowState.Open || _interactionsStopped ||
            _coordinator is not { } coordinator || _geometry is not { } geometry)
            return;
        if (!IsToolTipEnvironmentEligible(coordinator))
        {
            RetireToolTipAttempt(dismissCurrentTarget: true);
            return;
        }
        long generation = _toolTipGeneration;
        ToolTipRegistration? initialRegistration = null;
        Control? hit = null;
        Control? topmost = null;
        bool hasHit = coordinator.TryGetTopmostControl(x, y, out topmost, out long topmostRevision,
            out long topmostAttachment);
        if (hasHit && topmost is not null && _toolTipRegistrations.TryGetValue(topmost, out initialRegistration))
        {
            hasHit = coordinator.TryFinishActualHitPlacement(topmost, x, y, topmostRevision, topmostAttachment,
                out _, out _);
            if (hasHit) hit = topmost;
        }
        else if (hasHit)
        {
            hit = topmost;
        }
        if (!ReferenceEquals(coordinator, _coordinator) || _state != UiWindowState.Open || _toolTipGeneration != generation ||
            !ReferenceEquals(geometry, _geometry) || !IsToolTipEnvironmentEligible(coordinator) ||
            hit is not null && hit.AttachmentVersion != topmostAttachment) return;
        if (initialRegistration is not null &&
            (!_toolTipRegistrations.TryGetValue(topmost!, out ToolTipRegistration? currentRegistration) ||
             !ReferenceEquals(currentRegistration, initialRegistration))) return;
        if (initialRegistration is not null) RecordToolTipTestingDiagnostic(topmost!, "move-observed");

        if (!ReferenceEquals(initialRegistration, _toolTipObservedRegistration))
        {
            if (_toolTipObservedRegistration is { } previous) previous.IsDismissed = false;
            _toolTipObservedRegistration = initialRegistration;
            if (_toolTipAttempt is not null || _toolTipOverlay is not null) RetireToolTipAttempt();
        }

        if (!hasHit || hit is null || initialRegistration is null ||
            initialRegistration.IsDismissed || HasWindowInputOverlayPriority)
        {
            if (_toolTipAttempt is not null || _toolTipOverlay is not null) RetireToolTipAttempt();
            return;
        }
        if (_toolTipOverlay is { } visible && ReferenceEquals(visible.Registration, initialRegistration) &&
            visible.GeometryRevision == _interactionGeometryRevision)
        {
            visible.SetPointer(x, y);
            return;
        }
        if (_toolTipAttempt is { } existing && ReferenceEquals(existing.Registration, initialRegistration) &&
            existing.Generation == _toolTipGeneration)
        {
            existing.SetPointer(x, y);
            return;
        }

        RetireToolTipAttempt();
        if (_state != UiWindowState.Open || !ReferenceEquals(coordinator, _coordinator) ||
            !_toolTipRegistrations.TryGetValue(hit, out ToolTipRegistration? registration) ||
            !ReferenceEquals(registration, initialRegistration) || hit.IsDisposed || !hit.IsEnabled ||
            hit.AttachmentVersion != topmostAttachment || !ReferenceEquals(geometry, _geometry) ||
            !IsToolTipEnvironmentEligible(coordinator)) return;

        long attemptGeneration = ++_toolTipGeneration;
        var attempt = new ToolTipAttempt(attemptGeneration, registration, coordinator, hit.AttachmentVersion,
            _interactionGeometryRevision, x, y);
        _toolTipAttempt = attempt;
        RecordToolTipTestingDiagnostic(hit, "delay-pending-or-missed");
        attempt.StartDelay(_posts!, CompleteToolTipDelay);
    }

    internal void ObserveToolTipPointerLeave()
    {
        if (_toolTipObservedRegistration is { } previous) previous.IsDismissed = false;
        _toolTipObservedRegistration = null;
        if (_toolTipAttempt is not null || _toolTipOverlay is not null)
            RetireToolTipAttempt(diagnosticReason: "retired:pointer-leave");
    }

    private void CompleteToolTipDelay(long generation)
    {
        ToolTipAttempt? attempt = _toolTipAttempt;
        if (attempt is null || attempt.Generation != generation) return;
        if (!IsCurrentToolTipAttempt(attempt))
        {
            RecordToolTipTestingDiagnostic(attempt.Target, "delay-rejected:attempt-not-current");
            RetireToolTipAttemptIfCurrent(attempt, dismissCurrentTarget: true);
            return;
        }
        if (!attempt.Coordinator.TryGetActualHitPlacement(attempt.PointerX, attempt.PointerY, out Control? hit,
            out LogicalBounds bounds, out LogicalBounds clip, out _) ||
            !ReferenceEquals(hit, attempt.Target) ||
            !IsCurrentToolTipAttempt(attempt))
        {
            RecordToolTipTestingDiagnostic(attempt.Target, "delay-rejected:target-hit-or-placement-changed");
            RetireToolTipAttemptIfCurrent(attempt, dismissCurrentTarget: true);
            return;
        }
        if (!TryResolveToolTipText(attempt.Registration, out string? text) ||
            !IsCurrentToolTipAttempt(attempt) ||
            !attempt.Coordinator.TryGetActualHitPlacement(attempt.PointerX, attempt.PointerY, out hit,
                out LogicalBounds currentBounds, out LogicalBounds currentClip, out _) ||
            !ReferenceEquals(hit, attempt.Target) ||
            !IsCurrentToolTipAttempt(attempt))
        {
            RetireToolTipAttemptIfCurrent(attempt, dismissCurrentTarget: true);
            return;
        }
        if (text is null)
        {
            attempt.Registration.IsDismissed = true;
            RetireToolTipAttemptIfCurrent(attempt);
            return;
        }
        LogicalBounds content = _geometry!.Public.ContentBounds;
        StyleSheet[] ownerThemes = Content.Root.ThemeStyleSheets.ToArray();
        StyleSheet[] ownerAuthorSheets = Content.Root.StyleSheets.ToArray();
        ToolTipOverlaySession? candidate = ToolTipOverlaySession.TryCreate(attempt.Registration, attempt.Coordinator,
            attempt.Generation, attempt.GeometryRevision, text,
            content, currentBounds, currentClip, ownerThemes, ownerAuthorSheets,
            attempt.PointerX, attempt.PointerY, _renderSession!,
            () => IsCurrentToolTipAttemptAtPlacement(attempt, currentBounds, currentClip,
                ownerThemes, ownerAuthorSheets), out _);
        if (!IsCurrentToolTipAttempt(attempt) || candidate is null)
        {
            RecordToolTipTestingDiagnostic(attempt.Target, candidate is null
                ? "overlay-rejected:placement-or-style-preparation"
                : "overlay-rejected:attempt-retired");
            candidate?.Dispose();
            RetireToolTipAttemptIfCurrent(attempt, dismissCurrentTarget: true);
            return;
        }
        _toolTipOverlay = candidate;
        _toolTipAttempt = null;
        RecordToolTipTestingDiagnostic(attempt.Target, "overlay-created");
        attempt.Complete();
        candidate.StartExpiry(_posts!, ExpireToolTip);
        _native?.Invalidate();
    }

    private void ExpireToolTip(long generation)
    {
        if (_toolTipGeneration == generation && _toolTipOverlay is { } overlay && overlay.Generation == generation)
        {
            RetireToolTipAttempt(dismissCurrentTarget: true, diagnosticReason: "retired:expiry");
        }
    }

    private bool IsCurrentToolTipAttempt(ToolTipAttempt attempt) =>
        _state == UiWindowState.Open && !_interactionsStopped && _toolTipGeneration == attempt.Generation &&
        _toolTipAttempt?.Generation == attempt.Generation && ReferenceEquals(_toolTipAttempt.Registration, attempt.Registration) &&
        ReferenceEquals(_coordinator, attempt.Coordinator) && IsToolTipEnvironmentEligible(attempt.Coordinator) &&
        _interactionGeometryRevision == attempt.GeometryRevision && _geometry is not null &&
        _toolTipRegistrations.TryGetValue(attempt.Target, out ToolTipRegistration? registration) &&
        ReferenceEquals(registration, attempt.Registration) && !attempt.Target.IsDisposed && attempt.Target.IsEnabled &&
        attempt.Target.AttachmentVersion == attempt.AttachmentVersion && BelongsToContent(attempt.Target);

    private bool IsCurrentToolTipAttemptAtPlacement(ToolTipAttempt attempt, LogicalBounds targetBounds,
        LogicalBounds targetClip, StyleSheet[] ownerThemes, StyleSheet[] ownerAuthorSheets)
    {
        if (!IsCurrentToolTipAttempt(attempt) ||
            !ToolTipOverlaySession.SameStyleSheets(Content.Root.ThemeStyleSheets, ownerThemes) ||
            !ToolTipOverlaySession.SameStyleSheets(Content.Root.StyleSheets, ownerAuthorSheets)) return false;
        bool actualHit = attempt.Coordinator.TryGetActualHitPlacement(attempt.PointerX, attempt.PointerY,
            out Control? hit, out LogicalBounds currentBounds, out LogicalBounds currentClip, out _);
        return actualHit && ReferenceEquals(hit, attempt.Target) &&
            currentBounds == targetBounds && currentClip == targetClip &&
            ToolTipOverlaySession.SameStyleSheets(Content.Root.ThemeStyleSheets, ownerThemes) &&
            ToolTipOverlaySession.SameStyleSheets(Content.Root.StyleSheets, ownerAuthorSheets) &&
            IsCurrentToolTipAttempt(attempt);
    }

    private bool IsCurrentToolTipAttemptReference(ToolTipAttempt attempt) =>
        _toolTipGeneration == attempt.Generation && ReferenceEquals(_toolTipAttempt, attempt);

    private void RetireToolTipAttemptIfCurrent(ToolTipAttempt attempt, bool dismissCurrentTarget = false)
    {
        if (IsCurrentToolTipAttemptReference(attempt)) RetireToolTipAttempt(dismissCurrentTarget);
    }

    internal void RetireToolTipForInput() => RetireToolTipAttempt(dismissCurrentTarget: true,
        diagnosticReason: "retired:input");

    private void RetireToolTipAttempt(bool dismissCurrentTarget = false, string? diagnosticReason = null)
    {
        unchecked { _toolTipGeneration++; }
        ToolTipAttempt? attempt = _toolTipAttempt;
        ToolTipOverlaySession? overlay = _toolTipOverlay;
        if (attempt is not null) _testingHost?.RecordToolTipRetired(attempt.Target, attempt.Generation);
        else if (overlay is not null) _testingHost?.RecordToolTipRetired(overlay.Target, overlay.Generation);
        if (diagnosticReason is not null)
        {
            if (attempt is not null) RecordToolTipTestingDiagnostic(attempt.Target, diagnosticReason);
            else if (overlay is not null) RecordToolTipTestingDiagnostic(overlay.Target, diagnosticReason);
        }
        _toolTipAttempt = null;
        _toolTipOverlay = null;
        if (dismissCurrentTarget && (attempt is not null || overlay is not null))
            (attempt?.Registration ?? overlay!.Registration).IsDismissed = true;
        attempt?.Cancel();
        overlay?.CancelExpiry();
        if (!_context.IsRetained && overlay is not null)
        {
            if (_toolTipOverlayCaptureDepth != 0) (_deferredToolTipOverlayDisposals ??= []).Add(overlay);
            else
            {
                try { overlay.Dispose(); }
                catch (Exception error) { _context.CaptureFailure(error); }
            }
        }
        else if (overlay is not null) _retainedToolTipOverlay ??= overlay;
        if (overlay is not null && _state == UiWindowState.Open && !_context.IsRetained) _native?.Invalidate();
    }

    private void StopToolTipInteractions()
    {
        RetireToolTipAttempt();
        foreach (ToolTipRegistration registration in _toolTipRegistrations.Values) registration.Detach();
        _toolTipRegistrations.Clear();
        if (_toolTipObservedRegistration is { } observed) observed.IsDismissed = false;
        _toolTipObservedRegistration = null;
    }

    private void DisposeToolTipOverlay(ref Exception? failure)
    {
        ToolTipOverlaySession? overlay = _toolTipOverlay;
        ToolTipOverlaySession? retained = _retainedToolTipOverlay;
        _toolTipOverlay = null;
        _retainedToolTipOverlay = null;
        if (_toolTipOverlayCaptureDepth != 0)
        {
            if (overlay is not null) (_deferredToolTipOverlayDisposals ??= []).Add(overlay);
            if (retained is not null) (_deferredToolTipOverlayDisposals ??= []).Add(retained);
            return;
        }
        try { overlay?.Dispose(); }
        catch (Exception error) { failure = Combine(failure, error); }
        try { retained?.Dispose(); }
        catch (Exception error) { failure = Combine(failure, error); }
    }

    private bool IsToolTipEnvironmentEligible(ControlCoordinator coordinator)
    {
        if (_state != UiWindowState.Open || _interactionsStopped || _context.IsRetained ||
            !ReferenceEquals(_coordinator, coordinator) || coordinator.HasInputOwner || HasWindowInputOverlayPriority) return false;
        UiNativeInputFacts facts = _native?.ReadInputFacts() ?? default;
        return facts.HostAlive && facts.Active && facts.KeyboardFocused && !facts.NativeGestureActive && !facts.NativeInputBlocked;
    }

    private bool HasWindowInputOverlayPriority => _menuSession?.IsModal == true || _menuBarSession?.IsModal == true ||
        IsPopupInputBlocked || HasPendingMenuBarOpen || IsMenuBarModeActive || _menuKeyDebt is not null ||
        _popupActivationInProgress ||
        _popupKeyReleaseDebt.Count != 0 ||
        _menuSession?.HasConsumedReleases == true || _menuBarSession?.HasConsumedReleases == true;

    private void RecordToolTipTestingDiagnostic(Control target, string stage) =>
        _testingHost?.RecordToolTipDiagnostic(target, stage);

    private sealed record ToolTipOverlayCapture(ToolTipOverlaySession Session, long Generation,
        long ContentRevision, ControlFrame Frame);

    private ToolTipOverlayCapture? CaptureToolTipOverlay(long transitionTimestamp)
    {
        ToolTipOverlaySession? overlay = _toolTipOverlay;
        long generation = _toolTipGeneration;
        if (overlay is null) return null;
        if (!IsCurrentToolTipSession(overlay, generation))
        {
            RetireToolTipOverlayIfCurrent(overlay, generation, dismissCurrentTarget: true);
            return null;
        }

        bool actualHit = overlay.MainCoordinator.TryGetActualHitPlacement(overlay.PointerX, overlay.PointerY,
            out Control? hit, out LogicalBounds targetBounds, out LogicalBounds targetClip, out _);
        if (!IsCurrentToolTipSession(overlay, generation))
        {
            RetireToolTipOverlayIfCurrent(overlay, generation, dismissCurrentTarget: true);
            return null;
        }
        if (!actualHit || !ReferenceEquals(hit, overlay.Target) || targetBounds != overlay.TargetBounds ||
            targetClip != overlay.TargetClip)
        {
            RetireToolTipOverlayIfCurrent(overlay, generation, dismissCurrentTarget: true);
            return null;
        }
        IReadOnlyList<StyleSheet> currentThemes = Content.Root.ThemeStyleSheets;
        IReadOnlyList<StyleSheet> currentAuthorSheets = Content.Root.StyleSheets;
        bool stylesheetChanged = !overlay.HasStyles(currentThemes, currentAuthorSheets);
        if (stylesheetChanged)
        {
            StyleSheet[] ownerThemes = currentThemes.ToArray();
            StyleSheet[] ownerAuthorSheets = currentAuthorSheets.ToArray();
            if (!TryRefreshToolTipOverlay(overlay, overlay.Text, targetBounds, targetClip,
                ownerThemes, ownerAuthorSheets))
            {
                RetireToolTipOverlayIfCurrent(overlay, generation, dismissCurrentTarget: true);
                return null;
            }
            if (_toolTipGeneration != generation || _toolTipOverlay is not { } replacement) return null;
            overlay = replacement;
        }

        long frameContentRevision = overlay.MainCoordinator.ContentRevision;
        ControlFrame frame;
        _toolTipOverlayCaptureDepth++;
        try
        {
            if (ReferenceEquals(_toolTipOverlay, overlay) && _toolTipGeneration == generation &&
                overlay.Generation == generation && overlay.HasActiveTransitions && overlay.HasDrawablePlacement)
            {
                overlay.AdvanceTransitions(transitionTimestamp);
                if (_state != UiWindowState.Open || !ReferenceEquals(_toolTipOverlay, overlay) ||
                    _toolTipGeneration != generation || overlay.Generation != generation) return null;
            }
            frame = overlay.Capture();
        }
        finally
        {
            _toolTipOverlayCaptureDepth--;
            if (_toolTipOverlayCaptureDepth == 0) DisposeDeferredToolTipOverlays();
        }
        var capture = new ToolTipOverlayCapture(overlay, generation, frameContentRevision, frame);
        if (!IsCurrentToolTipCapture(capture))
        {
            frame.Dispose();
            RetireInvalidToolTipAfterCapture(capture);
            return null;
        }
        RecordToolTipTestingDiagnostic(overlay.Target, "overlay-captured");
        return capture;
    }

    private bool TryRefreshToolTipOverlay(ToolTipOverlaySession previous, string text, LogicalBounds targetBounds,
        LogicalBounds targetClip, StyleSheet[] ownerThemes, StyleSheet[] ownerAuthorSheets)
    {
        if (_geometry is null || _renderSession is null ||
            !IsCurrentToolTipStyleRefresh(previous, targetBounds, targetClip, ownerThemes, ownerAuthorSheets)) return false;
        LogicalBounds content = _geometry.Public.ContentBounds;
        ToolTipOverlaySession? replacement = ToolTipOverlaySession.TryRefresh(previous,
            previous.Generation, previous.GeometryRevision, text,
            content, targetBounds, targetClip, ownerThemes, ownerAuthorSheets, previous.PointerX, previous.PointerY, _renderSession,
            () => IsCurrentToolTipStyleRefresh(previous, targetBounds, targetClip, ownerThemes, ownerAuthorSheets),
            out _);
        if (replacement is null) return false;
        _toolTipOverlay = replacement;
        if (_toolTipOverlayCaptureDepth != 0) (_deferredToolTipOverlayDisposals ??= []).Add(previous);
        else
        {
            try { previous.Dispose(); }
            catch (Exception error) { _context.CaptureFailure(error); }
        }
        return ReferenceEquals(_toolTipOverlay, replacement) && _toolTipGeneration == replacement.Generation;
    }

    private bool IsCurrentToolTipCapture(ToolTipOverlayCapture capture)
    {
        ToolTipOverlaySession overlay = capture.Session;
        return capture.ContentRevision == overlay.MainCoordinator.ContentRevision &&
            IsCurrentDrawableToolTipOverlay(overlay, capture.Generation);
    }

    private bool IsCurrentDrawableToolTipOverlay(ToolTipOverlaySession overlay, long generation)
    {
        if (!IsCurrentToolTipSession(overlay, generation) || !overlay.HasDrawablePlacement) return false;
        return IsCurrentToolTipAnchor(overlay, completedLayoutOnly: true) && IsCurrentToolTipSession(overlay, generation);
    }

    private bool IsCurrentToolTipSession(ToolTipOverlaySession overlay, long generation) =>
        _state == UiWindowState.Open && !_interactionsStopped && !_context.IsRetained && _geometry is not null &&
        ReferenceEquals(_toolTipOverlay, overlay) && _toolTipGeneration == generation && overlay.Generation == generation &&
        ReferenceEquals(_coordinator, overlay.MainCoordinator) && overlay.GeometryRevision == _interactionGeometryRevision &&
        _toolTipRegistrations.TryGetValue(overlay.Target, out ToolTipRegistration? registration) &&
        ReferenceEquals(registration, overlay.Registration) && !overlay.Target.IsDisposed && overlay.Target.IsEnabled &&
        overlay.Target.AttachmentVersion == overlay.AttachmentVersion && BelongsToContent(overlay.Target) &&
        IsToolTipEnvironmentEligible(overlay.MainCoordinator);

    private bool IsCurrentToolTipAnchor(ToolTipOverlaySession overlay, bool completedLayoutOnly)
    {
        bool actualHit = overlay.MainCoordinator.TryGetActualHitPlacement(overlay.PointerX, overlay.PointerY,
            out Control? hit, out LogicalBounds bounds, out LogicalBounds clip, out _, completedLayoutOnly);
        return actualHit && ReferenceEquals(hit, overlay.Target) &&
            bounds == overlay.TargetBounds && clip == overlay.TargetClip;
    }

    private void RetireToolTipOverlayIfCurrent(ToolTipOverlaySession overlay, long generation,
        bool dismissCurrentTarget = false)
    {
        if (ReferenceEquals(_toolTipOverlay, overlay) && _toolTipGeneration == generation)
            RetireToolTipAttempt(dismissCurrentTarget);
    }

    private void RetireInvalidToolTipAfterCapture(ToolTipOverlayCapture capture)
    {
        ToolTipOverlaySession overlay = capture.Session;
        if (!ReferenceEquals(_toolTipOverlay, overlay) || _toolTipGeneration != capture.Generation) return;
        if (!IsCurrentToolTipSession(overlay, capture.Generation))
        {
            RetireToolTipOverlayIfCurrent(overlay, capture.Generation, dismissCurrentTarget: true);
            return;
        }
        if (capture.ContentRevision != overlay.MainCoordinator.ContentRevision) return;
        if (overlay.MainCoordinator.HasCompletedObservationLayout &&
            !IsCurrentToolTipAnchor(overlay, completedLayoutOnly: true))
            RetireToolTipOverlayIfCurrent(overlay, capture.Generation, dismissCurrentTarget: true);
    }

    private bool HasDrawableToolTipTransitionDemand()
    {
        ToolTipOverlaySession? overlay = _toolTipOverlay;
        long generation = _toolTipGeneration;
        return overlay is not null && overlay.HasActiveTransitions &&
            IsCurrentDrawableToolTipOverlay(overlay, generation) && overlay.HasActiveTransitions;
    }

    private bool IsCurrentToolTipStyleRefresh(ToolTipOverlaySession previous, LogicalBounds targetBounds,
        LogicalBounds targetClip, StyleSheet[] ownerThemes, StyleSheet[] ownerAuthorSheets)
    {
        if (!ReferenceEquals(_toolTipOverlay, previous) || _toolTipGeneration != previous.Generation ||
            !ReferenceEquals(_coordinator, previous.MainCoordinator) || _interactionGeometryRevision != previous.GeometryRevision ||
            _geometry is null || !IsToolTipEnvironmentEligible(previous.MainCoordinator) ||
            !_toolTipRegistrations.TryGetValue(previous.Target, out ToolTipRegistration? registration) ||
            !ReferenceEquals(registration, previous.Registration) || previous.Target.IsDisposed || !previous.Target.IsEnabled ||
            previous.Target.AttachmentVersion != previous.AttachmentVersion || !BelongsToContent(previous.Target)) return false;
        if (!ToolTipOverlaySession.SameStyleSheets(Content.Root.ThemeStyleSheets, ownerThemes) ||
            !ToolTipOverlaySession.SameStyleSheets(Content.Root.StyleSheets, ownerAuthorSheets)) return false;
        bool actualHit = previous.MainCoordinator.TryGetActualHitPlacement(previous.PointerX, previous.PointerY,
            out Control? hit, out LogicalBounds currentBounds, out LogicalBounds currentClip, out _);
        if (!actualHit || !ReferenceEquals(hit, previous.Target) ||
            currentBounds != targetBounds || currentClip != targetClip) return false;
        return IsToolTipEnvironmentEligible(previous.MainCoordinator) &&
            ToolTipOverlaySession.SameStyleSheets(Content.Root.ThemeStyleSheets, ownerThemes) &&
            ToolTipOverlaySession.SameStyleSheets(Content.Root.StyleSheets, ownerAuthorSheets) &&
            _toolTipRegistrations.TryGetValue(previous.Target, out registration) && ReferenceEquals(registration, previous.Registration) &&
            !previous.Target.IsDisposed && previous.Target.IsEnabled && previous.Target.AttachmentVersion == previous.AttachmentVersion &&
            BelongsToContent(previous.Target) && ReferenceEquals(_toolTipOverlay, previous) && _toolTipGeneration == previous.Generation;
    }

    private void DisposeDeferredToolTipOverlays()
    {
        List<ToolTipOverlaySession>? deferred = _deferredToolTipOverlayDisposals;
        _deferredToolTipOverlayDisposals = null;
        if (deferred is null) return;
        foreach (ToolTipOverlaySession overlay in deferred)
        {
            try { overlay.Dispose(); }
            catch (Exception error) { _context.CaptureFailure(error); }
        }
    }

    private sealed class ToolTipOverlaySession : IDisposable
    {
        private readonly UiRoot _root;
        private readonly ControlCoordinator _coordinator;
        private readonly StyleSheet[] _ownerThemes;
        private readonly StyleSheet[] _ownerAuthorSheets;
        private readonly Label _label;
        private bool _disposed;
        private CancellationTokenSource? _expiry;

        private ToolTipOverlaySession(ToolTipRegistration registration, ControlCoordinator mainCoordinator,
            UiRoot root, ControlCoordinator coordinator,
            long generation, long geometryRevision, LogicalBounds targetBounds, LogicalBounds targetClip,
            StyleSheet[] ownerThemes, StyleSheet[] ownerAuthorSheets, Label label, double pointerX, double pointerY)
        {
            Registration = registration;
            MainCoordinator = mainCoordinator;
            Target = registration.Target;
            AttachmentVersion = Target.AttachmentVersion;
            _root = root;
            _coordinator = coordinator;
            PointerX = pointerX;
            PointerY = pointerY;
            Generation = generation;
            GeometryRevision = geometryRevision;
            TargetBounds = targetBounds;
            TargetClip = targetClip;
            _ownerThemes = ownerThemes;
            _ownerAuthorSheets = ownerAuthorSheets;
            _label = label;
        }

        internal ToolTipRegistration Registration { get; }
        internal Control Target { get; }
        internal ControlCoordinator MainCoordinator { get; }
        internal long AttachmentVersion { get; }
        internal long Generation { get; }
        internal long GeometryRevision { get; }
        internal double PointerX { get; private set; }
        internal double PointerY { get; private set; }
        internal string Text => _label.Text;
        internal LogicalBounds TargetBounds { get; }
        internal LogicalBounds TargetClip { get; }
        internal bool HasActiveTransitions => !_disposed && _coordinator.HasActiveTransitions;
        internal bool HasDrawablePlacement => !_disposed &&
            _coordinator.TryGetDisplayPlacement(_label, out _, out _, completedLayoutOnly: true);
        internal void AdvanceTransitions(long timestamp) => _coordinator.AdvanceTransitions(timestamp);

        internal TestingToolTipAppearance? ReadAppearance()
        {
            if (_disposed || !_label.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> foreground) ||
                !_label.TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> background) ||
                background.Value is not { } fill) return null;
            string foregroundText = foreground.Value.A == byte.MaxValue
                ? $"#{foreground.Value.R:X2}{foreground.Value.G:X2}{foreground.Value.B:X2}"
                : $"#{foreground.Value.R:X2}{foreground.Value.G:X2}{foreground.Value.B:X2}{foreground.Value.A:X2}";
            string backgroundText = fill.A == byte.MaxValue
                ? $"#{fill.R:X2}{fill.G:X2}{fill.B:X2}"
                : $"#{fill.R:X2}{fill.G:X2}{fill.B:X2}{fill.A:X2}";
            return new TestingToolTipAppearance(Generation, foregroundText, backgroundText);
        }

        internal void SetExpiry(CancellationTokenSource? expiry) => _expiry = expiry;
        internal void SetPointer(double x, double y) { PointerX = x; PointerY = y; }
        internal void StartExpiry(UiPostHandle posts, Action<long> expire)
        {
            _expiry = new CancellationTokenSource();
            _ = DelayExpiry(posts, expire, Generation, _expiry.Token);
        }
        internal CancellationTokenSource? TakeExpiry()
        {
            CancellationTokenSource? expiry = _expiry;
            _expiry = null;
            return expiry;
        }
        internal void CancelExpiry()
        {
            CancellationTokenSource? expiry = TakeExpiry();
            try { expiry?.Cancel(); } catch (ObjectDisposedException) { }
            expiry?.Dispose();
        }

        internal static ToolTipOverlaySession? TryRefresh(ToolTipOverlaySession previous,
            long generation, long geometryRevision, string text, LogicalBounds content,
            LogicalBounds targetBounds, LogicalBounds targetClip, StyleSheet[] ownerThemes,
            StyleSheet[] ownerAuthorSheets, double pointerX, double pointerY,
            IUiRenderSession renderSession, Func<bool> stillCurrent, out LogicalBounds placement)
        {
            ToolTipOverlaySession? replacement = TryCreate(previous.Registration, previous.MainCoordinator,
                generation, geometryRevision, text, content, targetBounds, targetClip,
                ownerThemes, ownerAuthorSheets, pointerX, pointerY, renderSession, stillCurrent, out placement);
            if (replacement is null || !stillCurrent())
            {
                replacement?.Dispose();
                return null;
            }
            replacement.SetExpiry(previous.TakeExpiry());
            return replacement;
        }

        private static async Task DelayExpiry(UiPostHandle posts, Action<long> expire, long generation,
            CancellationToken cancellationToken)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false);
                posts.TryPost(() => expire(generation));
            }
            catch (OperationCanceledException) { }
        }

        internal bool HasStyles(IReadOnlyList<StyleSheet> ownerThemes, IReadOnlyList<StyleSheet> ownerAuthorSheets) =>
            SameStyleSheets(ownerThemes, _ownerThemes) && SameStyleSheets(ownerAuthorSheets, _ownerAuthorSheets);

        internal static bool SameStyleSheets(IReadOnlyList<StyleSheet> current, StyleSheet[] snapshot)
        {
            if (current.Count != snapshot.Length) return false;
            for (int i = 0; i < snapshot.Length; i++)
                if (!ReferenceEquals(current[i], snapshot[i])) return false;
            return true;
        }

        internal static ToolTipOverlaySession? TryCreate(ToolTipRegistration registration,
            ControlCoordinator mainCoordinator, long generation, long geometryRevision, string text, LogicalBounds content,
            LogicalBounds targetBounds, LogicalBounds targetClip, StyleSheet[] ownerThemes, StyleSheet[] ownerAuthorSheets,
            double pointerX, double pointerY, IUiRenderSession renderSession, Func<bool> stillCurrent,
            out LogicalBounds placement)
        {
            placement = default;
            if (content.Width <= 0 || content.Height <= 0) return null;

            var root = new UiRoot();
            root.AddClass("gubb-tooltip-overlay");
            ControlCoordinator? coordinator = null;
            bool transferred = false;
            try
            {
                root.SetThemeStyleSheets([RuntimePartsFallbackTheme.Sheet, .. ownerThemes]);
                root.SetStyleSheets(ownerAuthorSheets);
                var label = new Label { Text = text };
                label.AddClass("gubb-tooltip");
                label.InstallFrameworkStyleDefaults(
                    [FrameworkStyleDefaults.ToolTipDisplay, FrameworkStyleDefaults.ToolTipMaxWidth,
                        FrameworkStyleDefaults.ToolTipBoxSizing, FrameworkStyleDefaults.ToolTipPaddingLeft,
                        FrameworkStyleDefaults.ToolTipPaddingRight, FrameworkStyleDefaults.ToolTipPaddingTop,
                        FrameworkStyleDefaults.ToolTipPaddingBottom], discoverLayoutProperties: true);
                root.AddChild(label);
                coordinator = new ControlCoordinator(root, static () => { }, renderSession.PrepareText,
                    renderSession.PrepareInline, renderSession.PrepareEditor, renderSession.MeasureText,
                    renderSession.MeasureInlineMaxContent, renderSession.MeasureInlineIntrinsic, renderSession.PrepareTextBox);
                coordinator.Update(new LogicalBounds(content.X, content.Y, content.Width, content.Height));
                if (!stillCurrent()) return null;
                if (!label.TryGetEffectiveStyle(LayoutProperties.MaxWidth, out EffectiveStyle<LayoutLength> preferredWidthStyle) ||
                    !label.TryGetEffectiveStyle(LayoutProperties.PaddingLeft, out EffectiveStyle<double> paddingLeftStyle) ||
                    !label.TryGetEffectiveStyle(LayoutProperties.PaddingRight, out EffectiveStyle<double> paddingRightStyle)) return null;
                LayoutLength preferredWidth = preferredWidthStyle.Value;
                double preferredBubbleWidth = preferredWidth.Kind == LayoutLengthKind.Pixels && double.IsFinite(preferredWidth.Value)
                    ? Math.Min(preferredWidth.Value, content.Width) : content.Width;
                double horizontalPadding = paddingLeftStyle.Value + paddingRightStyle.Value;
                if (!double.IsFinite(horizontalPadding) || preferredBubbleWidth - horizontalPadding <= 0) return null;
                if (!coordinator.TryGetDisplayPlacement(label, out LogicalBounds measured, out _)) return null;
                if (!stillCurrent()) return null;
                if (!double.IsFinite(measured.Width) || !double.IsFinite(measured.Height) ||
                    measured.Width <= 0 || measured.Height <= 0 || measured.Width > content.Width || measured.Height > content.Height)
                    return null;
                LogicalBounds visibleTarget = targetBounds.Intersect(targetClip).Intersect(content);
                if (visibleTarget.Width <= 0 || visibleTarget.Height <= 0) return null;
                const double gap = 4;
                double x = Math.Clamp(visibleTarget.X, content.X, content.Right - measured.Width);
                double below = visibleTarget.Bottom + gap;
                double above = visibleTarget.Y - gap - measured.Height;
                double y;
                if (below + measured.Height <= content.Bottom) y = below;
                else if (above >= content.Y) y = above;
                else return null;

                coordinator.Update(new LogicalBounds(x, y, content.Width, content.Height));
                if (!stillCurrent()) return null;
                if (!coordinator.TryGetDisplayPlacement(label, out LogicalBounds finalPlacement, out _)) return null;
                if (!stillCurrent()) return null;
                if (finalPlacement.X < content.X || finalPlacement.Right > content.Right ||
                    finalPlacement.Y < content.Y || finalPlacement.Bottom > content.Bottom) return null;
                placement = finalPlacement;
                var session = new ToolTipOverlaySession(registration, mainCoordinator, root, coordinator,
                    generation, geometryRevision, targetBounds, targetClip, ownerThemes, ownerAuthorSheets, label,
                    pointerX, pointerY);
                transferred = true;
                return session;
            }
            finally
            {
                if (!transferred)
                {
                    try { coordinator?.Dispose(); }
                    finally { root.Dispose(); }
                }
            }
        }

        internal ControlFrame Capture() => _coordinator.Capture();

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            CancelExpiry();
            try { _coordinator.Dispose(); }
            finally { _root.Dispose(); }
        }
    }
}
