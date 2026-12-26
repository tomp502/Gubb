using System.Buffers;
using System.Runtime.InteropServices;
using System.Text;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Hosting;
using Gubb.Platform.Wayland;
using Gubb.Rendering.Cpu;
using Gubb.Rendering.Gpu;
using Gubb.UiPilot.Protocol;
using Gubb.Ui;
using static Gubb.Platform.Wayland.WaylandProtocol;

namespace Gubb.Hosting.Wayland;

internal enum WaylandRepeatRoute
{
    Text,
    FocusedKey,
    RangeKey,
    PageNavigation
}

/// <summary>Creates Gubb UI contexts backed by a Wayland compositor.</summary>
public static class WaylandHosting
{
    internal const string DefaultAppId = "org.gubb";

    internal static UiRendering CreateSoftwareRendering() =>
        new(new CpuRenderFactory(static target => new WaylandCpuPresenter(target)));

    internal static UiRendering CreateOpenGLRendering() =>
        new(new GpuRenderFactory("OpenGL", UiNativeTargetKind.Wayland,
            static target => new OpenGLSurface(new WaylandOpenGLContext(target))));

    /// <summary>Creates a UI context on the current thread and connects it to the Wayland display.</summary>
    /// <param name="rendering">The renderer used for Gubb content.</param>
    /// <param name="options">Context options, including the Wayland application ID and clipboard limits.</param>
    /// <returns>A context whose native windows and event processing belong to the calling thread.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="rendering"/> or <paramref name="options"/> is null.</exception>
    /// <exception cref="PlatformNotSupportedException">The process is not running on Linux.</exception>
    /// <exception cref="NotSupportedException">The compositor lacks a required Wayland global.</exception>
    /// <exception cref="ArgumentException">The Wayland application ID is blank or contains invalid characters.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A clipboard limit or timeout is invalid.</exception>
    /// <remarks>Wayland decoration modes are requests. The compositor's later configure determines the effective mode; this method does not promise that a requested frame style will be honoured.</remarks>
    public static UiContext CreateContext(UiRendering rendering, UiContextOptions options)
    {
        ArgumentNullException.ThrowIfNull(rendering);
        var fixedThemeSheets = UiContext.ValidateOptions(options);
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("Wayland hosting requires Linux and a Wayland compositor.");
        string appId = ResolveAppId(options.WaylandAppId);
        if (options.WaylandClipboardMaximumBytes <= 0 || options.WaylandClipboardMaximumBytes > System.Array.MaxLength)
            throw new ArgumentOutOfRangeException(nameof(UiContextOptions.WaylandClipboardMaximumBytes), $"The Wayland clipboard byte limit must be positive and no greater than {System.Array.MaxLength}, the maximum representable byte-array length.");
        TimeSpan clipboardTimeout = options.WaylandClipboardReadTimeout;
        if (clipboardTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(UiContextOptions.WaylandClipboardReadTimeout), "The Wayland clipboard read timeout must be positive.");
        long timeoutTicks = clipboardTimeout.Ticks;
        long timeoutMilliseconds = timeoutTicks / TimeSpan.TicksPerMillisecond;
        if (timeoutTicks % TimeSpan.TicksPerMillisecond != 0) timeoutMilliseconds++;
        if (timeoutMilliseconds > long.MaxValue - Environment.TickCount64)
            throw new ArgumentOutOfRangeException(nameof(UiContextOptions.WaylandClipboardReadTimeout), "The Wayland clipboard read timeout cannot be represented as a monotonic deadline.");
        return UiContext.CreateWithNative(() => new WaylandNativeContext(appId,
            checked((int)options.WaylandClipboardMaximumBytes), timeoutMilliseconds), rendering, options, fixedThemeSheets);
    }

    internal static string ResolveAppId(string? appId)
    {
        if (appId is null) return DefaultAppId;
        if (string.IsNullOrWhiteSpace(appId) || appId.Contains('\0'))
            throw new ArgumentException("A Wayland application identifier must be nonblank and contain no NUL characters.", nameof(UiContextOptions.WaylandAppId));
        ReadOnlySpan<char> remaining = appId.AsSpan();
        while (!remaining.IsEmpty)
        {
            OperationStatus status = Rune.DecodeFromUtf16(remaining, out _, out int consumed);
            if (status != OperationStatus.Done)
                throw new ArgumentException("A Wayland application identifier must contain valid UTF-16.", nameof(UiContextOptions.WaylandAppId));
            remaining = remaining[consumed..];
        }
        return appId;
    }
}

internal sealed partial class WaylandNativeContext : IUiNativeContext
{
    private const short PollErrorEvents = 8 | 16 | 32;
    private readonly int ownerThread = Environment.CurrentManagedThreadId;
    private readonly object wakeGate = new();
    private readonly int clipboardMaximumBytes;
    private readonly long clipboardReadTimeoutMilliseconds;
    private readonly List<WaylandNativeWindow> windows = [];
    private readonly WaylandListenerTable listeners = new();
    private readonly Dictionary<uint, OutputState> outputs = [];
    private readonly WaylandKeymap keymap = new();
    private readonly WaylandPostWake wake = new();
    private WaylandSystemAppearance? desktopBus;
    private bool desktopBusAttempted;
    private nint display, registry, compositor, subcompositor, wm, decorationManager, seat, pointer, pointerListener, keyboard, keyboardListener, shm;
    private uint compositorName, wmName, seatName, seatVersion;
    private uint toplevelExporterName, toplevelExporterVersion;
    private nint toplevelExporter;
    private WaylandNativeWindow? pointerTarget, keyboardTarget;
    private WaylandTextRepeat? textRepeat;
    private WaylandComposeTarget? composeTarget;
    private WaylandCursor? cursor;
    private int repeatRate, repeatDelay;
    private Exception? callbackError;
    private bool disposed;
    private bool retained;
    internal bool IsRetained => retained;
    internal int ClipboardMaximumBytes => clipboardMaximumBytes;
    internal string DiagnosticPlatform => IsWslgEnvironment() ? "WSLg" : "Wayland";

    internal WaylandNativeContext() : this(WaylandHosting.DefaultAppId) { }

    internal WaylandNativeContext(string appId, int clipboardMaximumBytes = 16 * 1024 * 1024,
        long clipboardReadTimeoutMilliseconds = 30_000)
    {
        this.clipboardMaximumBytes = clipboardMaximumBytes;
        this.clipboardReadTimeoutMilliseconds = clipboardReadTimeoutMilliseconds;
        WaylandAppId = appId;
        try
        {
            display = wl_display_connect(0);
            if (display == 0) throw new InvalidOperationException("wl_display_connect failed. Check WAYLAND_DISPLAY, XDG_RUNTIME_DIR and compositor availability.");
            registry = Request(display, 1, Registry, 1, Arg.P(0));
            Listen(registry, new RegistryGlobal(Global), new RegistryRemove(GlobalRemoved));
            Roundtrip("discover Wayland globals");
            if (compositor == 0 || wm == 0) throw new NotSupportedException("Wayland hosting requires wl_compositor version 4 or later and xdg_wm_base version 1 or later.");
            Roundtrip("receive Wayland seat and output capabilities");
            cursor = new WaylandCursor(compositor, shm);
        }
        catch (Exception primary)
        {
            try { Cleanup(); }
            catch (Exception cleanup) { throw new AggregateException("Wayland context creation and cleanup both failed.", primary, cleanup); }
            throw;
        }
    }

    internal string WaylandAppId { get; }

    public bool Wake()
    {
        lock (wakeGate) return !disposed && wake.TrySignal();
    }
    private WaylandSystemAppearance? GetDesktopBus()
    {
        if (!desktopBusAttempted)
        {
            desktopBusAttempted = true;
            desktopBus = WaylandSystemAppearance.TryConnect();
        }
        return desktopBus;
    }

    public UiSystemAppearance ReadSystemAppearance() =>
        GetDesktopBus()?.ReadAppearance() ?? UiSystemAppearance.Unavailable;

    public bool TryGetSystemAppearanceChange(out UiSystemAppearance appearance)
    {
        if (desktopBus is { } source && source.TryTakeChange(out appearance)) return true;
        appearance = UiSystemAppearance.Unavailable;
        return false;
    }
    public void RetainUntilProcessExit()
    {
        retained = true;
        try { desktopBus?.Dispose(); }
        catch { }
        desktopBus = null;
    }

    public void Open(IUiNativeWindowClient window)
    {
        Verify();
        window.ValidateForOpen();
        window.ValidateNativeTarget(UiNativeTargetKind.Wayland);
        var native = new WaylandNativeWindow(this, window);
        bool transferred = false;
        try
        {
            native.Create();
            windows.Add(native);
            transferred = true;
            window.Initialise(native);
            window.Show();
            window.ThrowIfCallbackFailed();
        }
        catch (Exception primary)
        {
            if (!transferred)
            {
                try { native.Dispose(); }
                catch (Exception cleanup) { throw new AggregateException("Wayland window creation and cleanup both failed.", primary, cleanup); }
            }
            throw;
        }
    }

    internal WaylandNativeWindow OpenGame(WaylandGameWindowClient client)
    {
        Verify();
        client.ValidateForOpen();
        client.ValidateNativeTarget(UiNativeTargetKind.Wayland);
        var native = new WaylandNativeWindow(this, client);
        bool transferred = false;
        try
        {
            native.Create();
            windows.Add(native);
            transferred = true;
            client.Initialise(native);
            client.Show();
            long deadline = Environment.TickCount64 + 10000;
            while ((!native.IsConfigured || !client.Ready) && !client.CloseRequested)
            {
                int remaining = (int)Math.Clamp(deadline - Environment.TickCount64, 0, 100);
                if (remaining == 0) throw new TimeoutException("The compositor did not configure the xdg toplevel within 10 seconds.");
                PumpGameEvents(remaining);
                client.ThrowIfCallbackFailed();
            }
            if (client.CloseRequested) throw new InvalidOperationException("The Wayland window closed before its initial configure.");
            return native;
        }
        catch (Exception primary)
        {
            if (transferred) windows.Remove(native);
            try { native.Dispose(); }
            catch (Exception cleanup) { throw new AggregateException("Wayland game window creation and cleanup both failed.", primary, cleanup); }
            throw;
        }
    }

    internal void PumpGameEvents(int waitMs)
    {
        Verify();
        if (waitMs < -1) throw new ArgumentOutOfRangeException(nameof(waitMs));
        int dispatched = wl_display_dispatch_pending(display);
        if (dispatched < 0) throw DisplayError(display, "dispatch pending Wayland game events");
        if (callbackError is not null) throw new InvalidOperationException("Wayland context callback failed.", callbackError);
        foreach (WaylandNativeWindow window in windows.ToArray()) window.ThrowCallbackError();
        if (dispatched != 0) return;
        while (wl_display_prepare_read(display) != 0)
        {
            dispatched = wl_display_dispatch_pending(display);
            if (dispatched < 0) throw DisplayError(display, "dispatch pending before Wayland game poll");
            if (callbackError is not null) throw new InvalidOperationException("Wayland context callback failed.", callbackError);
            foreach (WaylandNativeWindow window in windows.ToArray()) window.ThrowCallbackError();
            if (dispatched != 0) return;
        }
        WaylandPreparedRead.Poll(display, waitMs);
        Dispatch();
    }

    public void Run(IUiNativeLoopClient context)
    {
        Verify();
        try
        {
            while (true)
            {
                Dispatch();
                ProcessSystemAppearanceSignals();
                if (context.ExitRequestPending) context.ProcessExitRequest();
                if (context.ShouldExitNow) return;
                context.ProcessSystemAppearanceChange();
                context.ThrowIfCallbackFailed();
                foreach (WaylandNativeWindow window in windows.ToArray()) window.RunPosted();
                context.ThrowIfCallbackFailed();
                if (context.ShouldExitNow) return;
                ExpireClipboardTransfers();
                ProcessTextRepeat();

                WaylandNativeWindow[] live = windows.Where(w => !w.IsDestroyed).ToArray();
                foreach (WaylandNativeWindow window in live)
                {
                    if (window.Paint()) context.ThrowIfCallbackFailed();
                    window.ThrowCallbackError();
                }
                if (clipboardCallbacks.Count != 0) continue;
                bool postedWorkPending = context.ExitRequestPending || live.Any(w => w.HasPostedWork);
                IReadOnlyList<WaylandTransferPollEntry> transfers = GetPollEntries();
                int timeout = postedWorkPending ? 0 : GetPollTimeout(live);
                int[] wakes = [wake.Descriptor];
                WaylandTransferPollResult[] ready;
                try { ready = WaylandPreparedRead.Poll([display], timeout, wakes, transfers); }
                catch (Exception error)
                {
                    if (desktopBus is { } bus) RetireFailedDesktopBus(bus, error);
                    throw;
                }
                if (transfers.Count != 0) Dispatch();
                ProcessClipboardPoll(ready);
                ProcessDesktopBusPoll(ready);
                wake.Drain();
                foreach (WaylandNativeWindow window in live) window.AcknowledgePostWake();
                context.ThrowIfCallbackFailed();
            }
        }
        catch
        {
            textRepeat = null;
            try { RetireClipboardSeat(); } catch { }
            FlushClipboardCallbacks();
            throw;
        }
    }

    private int GetPollTimeout(WaylandNativeWindow[] live)
    {
        // Preserve separate deadline reads before evaluating window timeouts.
        int timeout = ClipboardTimeout(Environment.TickCount64);
        timeout = EarlierTimeout(timeout, TextRepeatTimeout(Environment.TickCount64));
        if (desktopBus is { } bus)
        {
            try
            {
                timeout = EarlierTimeout(timeout, bus.TimeoutMilliseconds);
            }
            catch (Exception error) { RetireFailedDesktopBus(bus, error); }
        }
        foreach (WaylandNativeWindow window in live)
            timeout = EarlierTimeout(timeout, window.Timeout);
        return timeout;

        static int EarlierTimeout(int current, int candidate) =>
            candidate >= 0 && (current < 0 || candidate < current) ? candidate : current;
    }

    private void ProcessSystemAppearanceSignals()
    {
        if (desktopBus is not { } bus) return;
        try { bus.ProcessPending(); }
        catch (Exception error)
        {
            RetireFailedDesktopBus(bus, error);
        }
    }

    private IReadOnlyList<WaylandTransferPollEntry> GetPollEntries()
    {
        IReadOnlyList<WaylandTransferPollEntry> clipboard = GetClipboardPollEntries();
        if (desktopBus is not { } bus) return clipboard;
        var entries = new List<WaylandTransferPollEntry>(clipboard.Count + 1);
        entries.AddRange(clipboard);
        try { entries.Add(new(bus, bus.Descriptor, bus.Events)); }
        catch (Exception error)
        {
            RetireFailedDesktopBus(bus, error);
            return clipboard;
        }
        return entries;
    }

    private void RetireFailedDesktopBus(WaylandSystemAppearance bus, Exception failure)
    {
        desktopBus = null;
        bus.FailFolderRequests(failure);
        try { bus.Dispose(); }
        catch { }
    }

    private void ProcessDesktopBusPoll(IReadOnlyList<WaylandTransferPollResult> ready)
    {
        if (desktopBus is not { } bus) return;

        foreach (WaylandTransferPollResult result in ready)
        {
            if (!ReferenceEquals(result.Identity, bus)) continue;
            if ((result.Revents & PollErrorEvents) == 0) continue;

            RetireFailedDesktopBus(bus,
                new InvalidOperationException($"Polling the desktop message bus failed with events {result.Revents}."));
            return;
        }
    }

    internal nint Display => display;
    internal nint SharedMemory => shm;
    internal nint Compositor => compositor;
    internal nint Subcompositor => subcompositor;
    internal nint Wm => wm;
    internal nint DecorationManager => decorationManager;
    internal nint Seat => seat;
    internal WaylandKeymap Keymap => keymap;
    internal nint Pointer => pointer;
    internal WaylandCursor? Cursor => cursor;
    internal IReadOnlyDictionary<uint, OutputState> Outputs => outputs;
    internal bool CanRepeatKey(uint key) => repeatRate > 0 && keymap.IsRepeatable(key);
    internal void ArmTextRepeat(WaylandNativeWindow source, ControlCoordinator coordinator,
        (Control? Control, long AttachmentVersion, long FocusRevision, long InteractionGeneration,
            ControlCoordinator.DisableRevisionStamp? DisableStamp) before,
        uint key, string? text, EditorKey? action, bool shift)
    {
        if (!CanRepeatKey(key) || before.Control is not { } target || !target.AcceptsTextRepeat(text, action)) return;
        if (!coordinator.IsOrdinaryTextRepeatTarget(target, action) || coordinator.HasInputInteraction) return;
        bool acceptsKeymapText = target.AcceptsKeymapText(keymap.HasShortcutModifier, keymap.HasLevelThreeModifier,
            keymap.HasAltModifier, keymap.HasSuperModifier, out bool usesLevelThree);
        bool levelThreeText = text is not null && usesLevelThree;
        if (text is not null && (!acceptsKeymapText || levelThreeText && (keymap.HasAltModifier || keymap.HasSuperModifier))) return;
        if (before.DisableStamp is { IsCurrent: false }) return;
        var after = coordinator.CaptureTextRepeatTarget();
        if (!ReferenceEquals(after.Control, before.Control) || after.AttachmentVersion != before.AttachmentVersion ||
            after.FocusRevision != before.FocusRevision || after.InteractionGeneration != before.InteractionGeneration ||
            before.DisableStamp is { IsCurrent: false } || !source.IsKeyboardFocused || !ReferenceEquals(keyboardTarget, source)) return;
        uint keySymbol = keymap.KeysymForKey(key);
        if (!source.IsRepeatEligible(coordinator, key, keySymbol, text is not null, before.Control, levelThreeText,
            shift, action, text)) return;
        var verified = coordinator.CaptureTextRepeatTarget();
        if (!ReferenceEquals(verified.Control, before.Control) || verified.AttachmentVersion != before.AttachmentVersion ||
            verified.FocusRevision != before.FocusRevision || verified.InteractionGeneration != before.InteractionGeneration ||
            before.DisableStamp is { IsCurrent: false }) return;
        textRepeat = new(source, coordinator, before.Control, before.AttachmentVersion, before.FocusRevision,
            before.InteractionGeneration, before.DisableStamp, key, keySymbol, text is not null, text,
            text is null ? null : keymap.TextForKey(key), action, shift, levelThreeText,
            Environment.TickCount64 + Math.Max(0, repeatDelay));
    }

    internal void ArmMovementRepeat(WaylandNativeWindow source, ControlCoordinator coordinator,
        (Control? Control, long AttachmentVersion, long FocusRevision, long InteractionGeneration,
            ControlCoordinator.DisableRevisionStamp? DisableStamp) before,
        uint key, WaylandRepeatRoute route, UiElement owner, EditorKey? action, RangeControlKey? rangeAction,
        MovementRepeatTarget movementTarget, ControlCoordinator.DisableRevisionStamp? ownerDisableStamp = null)
    {
        if (!CanRepeatKey(key) || movementTarget == MovementRepeatTarget.None || before.Control is not { } target ||
            keymap.HasShiftModifier || keymap.HasShortcutModifier || keymap.HasLevelThreeModifier ||
            keymap.HasAltModifier || keymap.HasSuperModifier) return;

        bool continuesWithinOwner = movementTarget == MovementRepeatTarget.Owner;
        ControlCoordinator.DisableRevisionStamp? repeatDisableStamp = continuesWithinOwner
            ? ownerDisableStamp : before.DisableStamp;
        if (continuesWithinOwner && repeatDisableStamp is not { IsCurrent: true }) return;
        if (!continuesWithinOwner && repeatDisableStamp is { IsCurrent: false }) return;

        if (!continuesWithinOwner)
        {
            UiElement beforeOwner = target.ResolveFocusedInputOwner() ?? target;
            if (!ReferenceEquals(beforeOwner, owner)) return;
        }

        var after = coordinator.CaptureTextRepeatTarget();
        if (after.Control is not { } currentTarget || repeatDisableStamp is { IsCurrent: false } ||
            !source.IsKeyboardFocused || !ReferenceEquals(keyboardTarget, source)) return;

        bool sameFocus = ReferenceEquals(currentTarget, target) && after.AttachmentVersion == before.AttachmentVersion &&
            after.FocusRevision == before.FocusRevision && after.InteractionGeneration == before.InteractionGeneration;
        if (!sameFocus && !continuesWithinOwner) return;

        UiElement afterOwner = currentTarget.ResolveFocusedInputOwner() ?? currentTarget;
        if (!ReferenceEquals(afterOwner, owner) ||
            !coordinator.IsCurrentKeyboardTargetForOwner(currentTarget, after.AttachmentVersion)) return;

        uint keySymbol = keymap.KeysymForKey(key);
        if (!source.IsMovementRepeatEligible(coordinator, key, keySymbol, after.FocusRevision,
            route, owner, action, rangeAction, movementTarget)) return;
        var verified = coordinator.CaptureTextRepeatTarget();
        if (!ReferenceEquals(verified.Control, currentTarget) || verified.AttachmentVersion != after.AttachmentVersion ||
            verified.FocusRevision != after.FocusRevision || verified.InteractionGeneration != after.InteractionGeneration ||
            repeatDisableStamp is { IsCurrent: false } ||
            !ReferenceEquals(verified.Control?.ResolveFocusedInputOwner() ?? verified.Control, owner)) return;
        if (!source.IsMovementRepeatEligible(coordinator, key, keySymbol, verified.FocusRevision,
            route, owner, action, rangeAction, movementTarget)) return;

        textRepeat = new(source, coordinator, currentTarget, verified.AttachmentVersion, verified.FocusRevision,
            verified.InteractionGeneration, repeatDisableStamp, key, keySymbol, false, null, null, action, false, false,
            Environment.TickCount64 + Math.Max(0, repeatDelay), route, owner, rangeAction, movementTarget);
    }
    internal string TextForInputKey(WaylandNativeWindow source, uint key, ControlCoordinator? inputCoordinator = null)
    {
        UiWindow? ordinary = source.Client.OrdinaryWindow;
        if (!source.IsKeyboardFocused || !ReferenceEquals(keyboardTarget, source) || ordinary?.IsOwnerModalInputBlocked == true)
        {
            ResetCompose();
            return keymap.TextForKey(key);
        }
        ControlCoordinator? coordinator = inputCoordinator ?? ordinary?.Coordinator;
        if (coordinator is null)
        {
            ResetCompose();
            return keymap.TextForKey(key);
        }
        var target = coordinator.CaptureTextRepeatTarget();
        if (target.Control is null)
        {
            ResetCompose();
            return keymap.TextForKey(key);
        }
        var current = new WaylandComposeTarget(source, target.Control, target.AttachmentVersion, target.FocusRevision,
            target.InteractionGeneration, target.DisableStamp, ordinary?.OwnerModalInputRevision ?? 0,
            coordinator.MenuOperationSerial);
        bool sameTarget = composeTarget is { } previous && ReferenceEquals(previous.Window, current.Window) &&
            ReferenceEquals(previous.Control, current.Control) && previous.AttachmentVersion == current.AttachmentVersion &&
            previous.FocusRevision == current.FocusRevision && previous.InteractionGeneration == current.InteractionGeneration &&
            previous.OwnerModalInputRevision == current.OwnerModalInputRevision &&
            previous.MenuOperationSerial == current.MenuOperationSerial &&
            previous.DisableStamp is not { IsCurrent: false } && current.DisableStamp is not { IsCurrent: false };
        if (!sameTarget)
        {
            keymap.ResetCompose();
        }
        composeTarget = current;
        if (current.DisableStamp is { IsCurrent: false })
        {
            ResetCompose();
            return keymap.TextForKey(key);
        }
        return keymap.TextForInputKey(key);
    }
    internal void ResetCompose()
    {
        keymap.ResetCompose();
        composeTarget = null;
    }
    internal bool CancelPendingComposeForKey(WaylandNativeWindow source, uint key,
        ControlCoordinator? inputCoordinator = null)
    {
        keymap.EnsureComposeLocaleCurrent();
        if (!keymap.HasPendingCompose) return false;
        if (keymap.HasShortcutModifier && !keymap.HasLevelThreeModifier)
        {
            ResetCompose();
            return false;
        }
        if (composeTarget is not { } target || !ReferenceEquals(target.Window, source) ||
            target.DisableStamp is { IsCurrent: false })
        {
            ResetCompose();
            return false;
        }
        ControlCoordinator? coordinator = inputCoordinator ?? source.Client.OrdinaryWindow?.Coordinator;
        if (coordinator is null)
        {
            ResetCompose();
            return false;
        }
        var current = coordinator.CaptureTextRepeatTarget();
        if (!ReferenceEquals(current.Control, target.Control) || current.AttachmentVersion != target.AttachmentVersion ||
            current.FocusRevision != target.FocusRevision || current.InteractionGeneration != target.InteractionGeneration ||
            source.Client.OrdinaryWindow?.OwnerModalInputRevision != target.OwnerModalInputRevision ||
            coordinator.MenuOperationSerial != target.MenuOperationSerial ||
            current.DisableStamp is { IsCurrent: false })
        {
            ResetCompose();
            return false;
        }
        _ = keymap.TextForInputKey(key);
        ResetCompose();
        return true;
    }
    internal void CancelTextRepeat(WaylandNativeWindow source, uint? key = null)
    {
        if (textRepeat is { } repeat && ReferenceEquals(repeat.Window, source) && (key is null || repeat.Key == key.Value))
            textRepeat = null;
    }

    private int TextRepeatTimeout(long now) => textRepeat is not { } repeat ? -1 :
        Math.Clamp((int)Math.Clamp(repeat.DueAt - now, 0, int.MaxValue), 0, int.MaxValue);

    private void ProcessTextRepeat()
    {
        if (textRepeat is not { } repeat) return;
        long now = Environment.TickCount64;
        if (now < repeat.DueAt) return;
        textRepeat = null;
        if (repeat.Route != WaylandRepeatRoute.Text)
        {
            ProcessMovementRepeat(repeat);
            return;
        }

        string? repeatedText = repeat.Text;
        string? currentKeyText = repeat.IsText ? keymap.TextForKey(repeat.Key) : null;
        if (repeatRate <= 0 || repeat.DisableStamp is { IsCurrent: false } || !keymap.IsRepeatable(repeat.Key) || !ReferenceEquals(keyboardTarget, repeat.Window) ||
            !repeat.Window.IsKeyboardFocused || !repeat.Window.IsKeyHeld(repeat.Key) ||
            repeat.Window.Client.OrdinaryWindow?.IsOwnerModalInputBlocked == true ||
            !string.Equals(currentKeyText, repeat.KeyText, StringComparison.Ordinal) ||
            !repeat.Window.IsRepeatEligible(repeat.Coordinator, repeat.Key, repeat.KeySymbol, repeat.IsText,
                repeat.Control, repeat.LevelThreeText, repeat.Shift, repeat.Action, repeatedText)) return;
        bool NativeEligibility()
        {
            string? currentKeyText = repeat.IsText ? keymap.TextForKey(repeat.Key) : null;
            if (repeat.DisableStamp is { IsCurrent: false } ||
                !string.Equals(currentKeyText, repeat.KeyText, StringComparison.Ordinal)) return false;
            if (repeatRate <= 0 || !keymap.IsRepeatable(repeat.Key) || !ReferenceEquals(keyboardTarget, repeat.Window) ||
                !repeat.Window.IsKeyboardFocused || !repeat.Window.IsKeyHeld(repeat.Key) ||
                repeat.Window.Client.OrdinaryWindow?.IsOwnerModalInputBlocked == true ||
                !repeat.Window.IsRepeatEligible(repeat.Coordinator, repeat.Key, repeat.KeySymbol, repeat.IsText,
                    repeat.Control, repeat.LevelThreeText, repeat.Shift, repeat.Action, repeat.Text) ||
                repeat.DisableStamp is { IsCurrent: false }) return false;
            var current = repeat.Coordinator.CaptureTextRepeatTarget();
            return ReferenceEquals(current.Control, repeat.Control) &&
                current.AttachmentVersion == repeat.AttachmentVersion && current.FocusRevision == repeat.FocusRevision &&
                current.InteractionGeneration == repeat.InteractionGeneration &&
                repeat.Window.IsRepeatRouteClear(repeat.Coordinator, repeat.Control, repeat.Text, repeat.Action);
        }
        if (!repeat.Window.RepeatTextInput(repeat.Coordinator, repeat.Control, repeat.AttachmentVersion,
                repeat.FocusRevision, repeat.InteractionGeneration, repeatedText, repeat.Action, repeat.Shift, NativeEligibility,
                repeat.DisableStamp)) return;

        string? postCallbackKeyText = repeat.IsText ? keymap.TextForKey(repeat.Key) : null;
        if (repeatRate <= 0 || repeat.DisableStamp is { IsCurrent: false } || !repeat.Window.IsRepeatEligible(repeat.Coordinator, repeat.Key, repeat.KeySymbol,
            repeat.IsText, repeat.Control, repeat.LevelThreeText, repeat.Shift, repeat.Action, repeat.Text) ||
            !string.Equals(postCallbackKeyText, repeat.KeyText, StringComparison.Ordinal)) return;
        if (repeat.DisableStamp is { IsCurrent: false }) return;

        // Do not catch up missed ticks after a slow callback; one loop iteration
        // can apply at most one mutation.
        long interval = Math.Max(1, (1000L + repeatRate - 1) / repeatRate);
        textRepeat = repeat with { DueAt = Environment.TickCount64 + interval };
    }

    private void ProcessMovementRepeat(WaylandTextRepeat repeat)
    {
        if (repeat.MovementOwner is not { } owner) return;

        bool Eligible(long focusRevision) => repeatRate > 0 && keymap.IsRepeatable(repeat.Key) &&
            ReferenceEquals(keyboardTarget, repeat.Window) && repeat.Window.IsKeyboardFocused &&
            repeat.Window.IsKeyHeld(repeat.Key) && repeat.DisableStamp is not { IsCurrent: false } &&
            repeat.Window.IsMovementRepeatEligible(repeat.Coordinator, repeat.Key, repeat.KeySymbol,
                focusRevision, repeat.Route, owner, repeat.Action, repeat.RangeAction, repeat.MovementTarget);

        if (!Eligible(repeat.FocusRevision)) return;
        if (!repeat.Window.RepeatMovementInput(repeat.Coordinator, owner, repeat.Route, repeat.FocusRevision,
            repeat.Action, repeat.RangeAction, revision => Eligible(revision), out long nextFocusRevision)) return;
        if (!Eligible(nextFocusRevision)) return;

        long interval = Math.Max(1, (1000L + repeatRate - 1) / repeatRate);
        textRepeat = repeat with { FocusRevision = nextFocusRevision, DueAt = Environment.TickCount64 + interval };
    }

    internal void Remove(WaylandNativeWindow window)
    {
        if (composeTarget is { } target && ReferenceEquals(target.Window, window)) ResetCompose();
        NativeWindowDropClosed(window);
        windows.Remove(window);
    }
    internal WaylandNativeWindow? FindWindow(UiWindow window) => windows.FirstOrDefault(candidate => ReferenceEquals(candidate.Client.OrdinaryWindow, window) && !candidate.IsDestroyed);
    internal void Dispatch()
    {
        if (wl_display_dispatch_pending(display) < 0) throw DisplayError(display, "dispatch pending Wayland events");
        if (callbackError is not null) throw new InvalidOperationException("Wayland context callback failed.", callbackError);
        foreach (WaylandNativeWindow window in windows.ToArray()) window.ThrowCallbackError();
        FlushClipboardCallbacks();
    }

    internal void Detach(WaylandNativeWindow window)
    {
        if (composeTarget is { } target && ReferenceEquals(target.Window, window)) ResetCompose();
        NativeWindowDropClosed(window);
        CancelTextRepeat(window);
        CancelClipboardRead(window, ClipboardStatus.Cancelled, "The owning window closed during the clipboard read.");
        if (ReferenceEquals(pointerTarget, window)) { pointerTarget = null; cursor?.Clear(0, 0); }
        if (ReferenceEquals(keyboardTarget, window)) keyboardTarget = null;
        window.CancelInput();
        windows.Remove(window);
    }

    private void Global(nint data, nint proxy, uint name, nint interfaceName, uint version) => Safe(() =>
    {
        string? kind = Marshal.PtrToStringUTF8(interfaceName);
        nint Bind(nint descriptor, uint selected) => Request(registry, 0, descriptor, selected, Arg.U(name), Arg.P(interfaceName), Arg.U(selected), Arg.P(0));
        switch (kind)
        {
            case "wl_compositor" when compositor == 0 && version >= 4: compositor = Bind(WaylandProtocol.Compositor, 4); compositorName = name; break;
            case "wl_subcompositor" when subcompositor == 0 && version >= 1: subcompositor = Bind(WaylandProtocol.Subcompositor, 1); break;
            case "xdg_wm_base" when wm == 0:
                wm = Bind(WaylandProtocol.WmBase, 1); wmName = name;
                Listen(wm, new SerialEvent((_, _, serial) => Safe(() => Request(wm, 3, args: [Arg.U(serial)])))); break;
            case "zxdg_decoration_manager_v1" when decorationManager == 0:
                decorationManager = Bind(WaylandProtocol.DecorationManager, 1); break;
            case "zxdg_exporter_v2" when toplevelExporterName == 0:
                toplevelExporterName = name;
                toplevelExporterVersion = version;
                break;
            case "wl_seat" when seat == 0:
                seatVersion = Math.Min(version, 4);
                seat = Bind(WaylandProtocol.Seat, seatVersion); seatName = name;
                Listen(seat, new UintEvent(SeatCapabilities), new StringEvent((_, _, _) => { }));
                break;
            case "wl_data_device_manager": BindClipboardManager(name, interfaceName, version); break;
            case "wl_shm" when shm == 0: shm = Bind(WaylandProtocol.Shm, 1); Listen(shm, new UintEvent((_, _, _) => { })); break;
            case "wl_output":
                var output = new OutputState { Proxy = Bind(WaylandProtocol.Output, Math.Min(version, 2)) };
                outputs.Add(name, output);
                output.Listener = Listen(output.Proxy, new OutputGeometry((_, _, _, _, _, _, _, _, _, _) => { }),
                    new OutputMode((_, _, _, _, _, _) => { }), new EmptyEvent((_, _) => Safe(UpdateScales)),
                    new IntEvent((_, _, scale) => Safe(() => { output.Scale = Math.Max(1, scale); UpdateScales(); })));
                break;
        }
    });

    private void SeatCapabilities(nint data, nint proxy, uint capabilities) => Safe(() =>
    {
        if ((capabilities & 1) != 0 && pointer == 0)
        {
            if (pointerListener != 0) ReleasePointer();
            pointer = Request(seat, 0, WaylandProtocol.Pointer, seatVersion, Arg.P(0));
            pointerListener = Listen(pointer,
                new PointerEnter((d, p, serial, surface, x, y) => Safe(() =>
                {
                    WaylandNativeWindow? next = Find(surface);
                    next?.ActiveTestingEvidence?.PointerEnter(surface, serial, x, y);
                    WaylandNativeWindow? previous = pointerTarget;
                    if (!ReferenceEquals(previous, next)) previous?.PointerTransferredAway();
                    pointerTarget = Find(surface);
                    pointerTarget?.PointerEntered(serial, x, y);
                })),
                new PointerLeave((d, p, serial, surface) => Safe(() =>
                {
                    Find(surface)?.ActiveTestingEvidence?.PointerLeave(surface, serial);
                    if (pointerTarget?.Surface == surface) pointerTarget.PointerLeft();
                })),
                new PointerMotion((d, p, time, x, y) => Safe(() =>
                {
                    pointerTarget?.ActiveTestingEvidence?.PointerMotion(pointerTarget, time, x, y);
                    pointerTarget?.PointerMoved(x, y);
                })),
                new PointerButton((d, p, serial, time, button, state) => Safe(() =>
                {
                    WaylandNativeWindow? target = pointerTarget;
                    if (target is null) return;
                    target.ActiveTestingEvidence?.PointerButton(target, serial, time, button, state);
                    bool down = state != 0;
                    target.WithClipboardSerial(serial, !down, () => target.PointerButton(serial, time, button, down));
                })),
                new PointerAxis((d, p, time, axis, value) => Safe(() =>
                {
                    pointerTarget?.ActiveTestingEvidence?.PointerAxis(pointerTarget, time, axis, value);
                    pointerTarget?.PointerWheel(axis, value);
                })));
        }
        else if ((capabilities & 1) == 0 && pointer != 0) { ReleasePointer(); pointerTarget?.CancelInput(); pointerTarget = null; }
        if ((capabilities & 2) != 0 && keyboard == 0)
        {
            if (keyboardListener != 0) ReleaseKeyboard();
            keyboard = Request(seat, 1, WaylandProtocol.Keyboard, seatVersion, Arg.P(0));
            Delegate[] keyboardHandlers =
            [
                new KeyboardKeymap((_, _, format, fd, size) => Safe(() =>
                {
                    WaylandNativeWindow? target = keyboardTarget;
                    textRepeat = null;
                    foreach (WaylandNativeWindow window in windows.ToArray()) window.CancelKeyboard();
                    keymap.Replace(format, fd, size);
                    composeTarget = null;
                    target?.RestoreKeyboardFocus();
                })),
                new KeyboardEnter((_, _, serial, surface, keys) => Safe(() =>
                {
                    Find(surface)?.ActiveTestingEvidence?.KeyboardEnter(surface, serial);
                    textRepeat = null;
                    WaylandNativeWindow? previous = keyboardTarget;
                    ResetCompose();
                    previous?.CancelKeyboard();
                    keyboardTarget = Find(surface);
                    ClipboardFocusChanged(previous, keyboardTarget);
                    keyboardTarget?.KeyboardEnter(keys);
                })),
                new PointerLeave((_, _, serial, surface) => Safe(() =>
                {
                    Find(surface)?.ActiveTestingEvidence?.KeyboardLeave(surface, serial);
                    if (keyboardTarget?.Surface != surface) return;
                    WaylandNativeWindow previous = keyboardTarget;
                    ResetCompose();
                    CancelTextRepeat(previous);
                    previous.KeyboardLeave(); keyboardTarget = null;
                    ClipboardFocusChanged(previous, null);
                })),
                new KeyboardKey((_, _, serial, time, key, state) => Safe(() =>
                {
                    WaylandNativeWindow? target = keyboardTarget;
                    if (target is null) return;
                    target.ActiveTestingEvidence?.KeyboardKey(target, serial, time, key, state);
                    bool down = state != 0;
                    if (!down) CancelTextRepeat(target, key);
                    target.WithClipboardSerial(serial, true, () => target.Key(key, down));
                })),
                new KeyboardModifiers((_, _, _, depressed, latched, locked, group) => Safe(() =>
                {
                    keymap.Modifiers(depressed, latched, locked, group);
                    if (textRepeat is { } repeat)
                    {
                        string? keyText = repeat.IsText ? keymap.TextForKey(repeat.Key) : null;
                        bool eligible = repeat.Route == WaylandRepeatRoute.Text
                            ? repeat.Window.IsRepeatEligible(repeat.Coordinator, repeat.Key, repeat.KeySymbol,
                                repeat.IsText, repeat.Control, repeat.LevelThreeText, repeat.Shift, repeat.Action, repeat.Text)
                            : repeat.Window.IsMovementRepeatEligible(repeat.Coordinator, repeat.Key, repeat.KeySymbol,
                                repeat.FocusRevision, repeat.Route, repeat.MovementOwner, repeat.Action, repeat.RangeAction,
                                repeat.MovementTarget);
                        if (!string.Equals(keyText, repeat.KeyText, StringComparison.Ordinal) || !eligible)
                            textRepeat = null;
                    }
                }))
            ];
            if (seatVersion >= 4)
                keyboardHandlers = [.. keyboardHandlers, new KeyboardRepeatInfo((_, _, rate, delay) => Safe(() =>
                {
                    if (rate < 0 || delay < 0)
                        throw new NotSupportedException($"Wayland supplied invalid keyboard repeat values: rate {rate}, delay {delay}.");
                    repeatRate = rate;
                    repeatDelay = delay;
                    textRepeat = null;
                }))];
            keyboardListener = Listen(keyboard, keyboardHandlers);
        }
        else if ((capabilities & 2) == 0 && keyboard != 0)
        {
            WaylandNativeWindow? previous = keyboardTarget;
            textRepeat = null; repeatRate = repeatDelay = 0;
            ReleaseKeyboard(); previous?.CancelKeyboard(); keyboardTarget = null;
            ClipboardFocusChanged(previous, null);
        }
        EnsureClipboardDevice();
    });

    private void GlobalRemoved(nint data, nint proxy, uint name) => Safe(() =>
    {
        if (name == compositorName || name == wmName) throw new InvalidOperationException("The compositor removed a required Wayland global.");
        if (name == toplevelExporterName)
        {
            toplevelExporterName = 0;
            toplevelExporterVersion = 0;
        }
        if (name == seatName)
        {
            textRepeat = null; repeatRate = repeatDelay = 0;
            ClipboardFocusChanged(keyboardTarget, null);
            RetireClipboardSeat();
            ReleasePointer(); ReleaseKeyboard(); Destroy(ref seat, false); seatVersion = 0;
            pointerTarget = keyboardTarget = null; cursor?.Clear(0, 0);
            foreach (WaylandNativeWindow window in windows.ToArray()) { window.CancelInput(); window.CancelKeyboard(); }
        }
        RemoveClipboardManager(name);
        if (outputs.TryGetValue(name, out OutputState? output))
        {
            if (output.Proxy != 0)
                foreach (WaylandNativeWindow window in windows) window.RemoveOutput(output.Proxy);
            RetireOutput(output);
            if (output.Proxy == 0 && output.Listener == 0) outputs.Remove(name);
            UpdateScales();
        }
    });

    private WaylandNativeWindow? Find(nint surface) => windows.FirstOrDefault(w => w.Surface == surface && !w.IsDestroyed);
    private void UpdateScales() { foreach (WaylandNativeWindow window in windows.ToArray()) window.UpdateScale(); }
    private void Roundtrip(string operation)
    {
        bool done = false;
        nint callback = Request(display, 0, Callback, 1, Arg.P(0));
        Listen(callback, new UintEvent((_, _, _) => done = true));
        long deadline = Environment.TickCount64 + 10000;
        try
        {
            while (!done)
            {
                if (wl_display_dispatch_pending(display) < 0) throw DisplayError(display, operation);
                if (callbackError is not null) throw new InvalidOperationException("Wayland initialisation callback failed.", callbackError);
                if (done) break;
                if (Environment.TickCount64 >= deadline) throw new TimeoutException($"Timed out trying to {operation}.");
                WaylandPreparedRead.Poll([display], 100);
            }
        }
        finally { Destroy(ref callback, false); }
    }
    private nint Listen(nint proxy, params Delegate[] handlers) => listeners.Listen(proxy, handlers);
    private void Safe(Action action) { try { action(); } catch (Exception error) { callbackError ??= error; } }
    private void Verify() { ObjectDisposedException.ThrowIf(disposed, this); if (ownerThread != Environment.CurrentManagedThreadId) throw new InvalidOperationException("Wayland context is owner-thread-only."); }

    public void Dispose()
    {
        if (retained) return;
        Verify();
        lock (wakeGate) { disposed = true; }
        Exception? failure = null;
        foreach (WaylandNativeWindow window in windows.ToArray()) try { window.Dispose(); } catch (Exception e) { failure = Combine(failure, e); }
        try { Cleanup(); } catch (Exception e) { failure = Combine(failure, e); }
        if (failure is not null) throw failure;
    }
    private void Cleanup()
    {
        if (retained) return;
        textRepeat = null;
        Exception? failure = null;
        void Try(Action action) { try { action(); } catch (Exception e) { failure = Combine(failure, e); } }
        Try(RetireClipboardSeat);
        Try(() => desktopBus?.Dispose()); desktopBus = null;
        Try(FlushClipboardCallbacks);
        Try(() => cursor?.Dispose()); cursor = null;
        ReleasePointer(); ReleaseKeyboard(); Destroy(ref seat, false); seatVersion = 0; Destroy(ref shm, false);
        Try(() => Destroy(ref clipboardManager, false)); clipboardManagerName = 0;
        Try(keymap.Dispose);
        foreach (OutputState output in outputs.Values.ToArray()) RetireOutput(output);
        outputs.Clear(); Destroy(ref toplevelExporter); Destroy(ref decorationManager); Destroy(ref wm); Destroy(ref subcompositor); Destroy(ref compositor, false); Destroy(ref registry, false);
        if (display != 0)
        {
            wl_display_flush(display);
            wl_display_disconnect(display);
            display = 0;
        }
        listeners.Dispose();
        Try(wake.Dispose);
        if (failure is not null) throw failure;
    }
    private void ReleasePointer()
    {
        if (pointer == 0 && pointerListener == 0) return;
        nint proxy = pointer, listener = pointerListener;
        if (proxy != 0) pointerTarget?.ActiveTestingEvidence?.LosePointer();
        RetireSeatInput(ref pointer, ref pointerListener, proxy, listener, 1);
    }
    private void ReleaseKeyboard()
    {
        if (keyboard == 0 && keyboardListener == 0) return;
        nint proxy = keyboard, listener = keyboardListener;
        if (proxy != 0) keyboardTarget?.ActiveTestingEvidence?.LoseKeyboard();
        RetireSeatInput(ref keyboard, ref keyboardListener, proxy, listener, 0);
    }
    private void RetireSeatInput(ref nint proxySlot, ref nint listenerSlot, nint originalProxy, nint originalListener, uint releaseOpcode)
        => RetireSeatInput(ref proxySlot, ref listenerSlot, originalProxy, originalListener, releaseOpcode,
            wl_proxy_get_version,
            (ref nint value, uint opcode) => Destroy(ref value, opcode),
            (ref nint value) => Destroy(ref value, false),
            listeners.Release);

    internal delegate void RefDestroy(ref nint proxy);
    internal delegate void RefDestroyWithOpcode(ref nint proxy, uint opcode);

    internal static void RetireSeatInput(ref nint proxySlot, ref nint listenerSlot, nint originalProxy, nint originalListener,
        uint releaseOpcode, Func<nint, uint> getVersion, RefDestroyWithOpcode destroyWithOpcode, RefDestroy destroy,
        Action<nint> releaseListener)
    {
        nint proxy = originalProxy;
        if (proxy != 0)
        {
            if (getVersion(proxy) >= 3) destroyWithOpcode(ref proxy, releaseOpcode);
            else destroy(ref proxy);
        }
        if (proxy == 0)
        {
            if (proxySlot == originalProxy) proxySlot = 0;
            if (originalListener != 0)
            {
                releaseListener(originalListener);
                if (listenerSlot == originalListener) listenerSlot = 0;
            }
        }
    }
    private void RetireOutput(OutputState output)
    {
        nint originalProxy = output.Proxy;
        nint originalListener = output.Listener;
        nint proxy = originalProxy;
        if (proxy != 0) Destroy(ref proxy, false);
        if (proxy != 0) return;

        if (output.Proxy == originalProxy) output.Proxy = 0;
        if (originalListener != 0)
        {
            listeners.Release(originalListener);
            if (output.Listener == originalListener) output.Listener = 0;
        }
    }
    private static bool IsWslgEnvironment()
    {
        if (!OperatingSystem.IsLinux() || !Directory.Exists("/mnt/wslg")) return false;
        string? runtimeDirectory = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        string? display = Environment.GetEnvironmentVariable("WAYLAND_DISPLAY");
        return runtimeDirectory?.StartsWith("/mnt/wslg/", StringComparison.OrdinalIgnoreCase) == true ||
            display?.StartsWith("/mnt/wslg/", StringComparison.OrdinalIgnoreCase) == true;
    }
    private static Exception Combine(Exception? first, Exception next) => first is null ? next : new AggregateException(first, next);
    internal sealed class OutputState { internal nint Proxy, Listener; internal int Scale = 1; }
    internal sealed class WaylandWindowCallbackException(Exception inner)
        : InvalidOperationException("Wayland window callback failed.", inner);
    private sealed record WaylandTextRepeat(WaylandNativeWindow Window, ControlCoordinator Coordinator, Control Control,
        long AttachmentVersion, long FocusRevision, long InteractionGeneration, ControlCoordinator.DisableRevisionStamp? DisableStamp,
        uint Key, uint KeySymbol,
        bool IsText, string? Text, string? KeyText, EditorKey? Action, bool Shift, bool LevelThreeText, long DueAt,
        WaylandRepeatRoute Route = WaylandRepeatRoute.Text, UiElement? MovementOwner = null,
        RangeControlKey? RangeAction = null, MovementRepeatTarget MovementTarget = MovementRepeatTarget.None);
    private sealed record WaylandComposeTarget(WaylandNativeWindow Window, Control Control, long AttachmentVersion, long FocusRevision,
        long InteractionGeneration, ControlCoordinator.DisableRevisionStamp? DisableStamp, long OwnerModalInputRevision,
        long MenuOperationSerial);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void RegistryGlobal(nint d,nint p,uint n,nint i,uint v);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void RegistryRemove(nint d,nint p,uint n);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void SerialEvent(nint d,nint p,uint s);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void UintEvent(nint d,nint p,uint v);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void StringEvent(nint d,nint p,nint value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void IntEvent(nint d,nint p,int v);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void EmptyEvent(nint d,nint p);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void OutputGeometry(nint d,nint p,int x,int y,int w,int h,int sub,nint make,nint model,int transform);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void OutputMode(nint d,nint p,uint flags,int w,int h,int refresh);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void PointerEnter(nint d,nint p,uint serial,nint surface,int x,int y);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void PointerLeave(nint d,nint p,uint serial,nint surface);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void PointerMotion(nint d,nint p,uint time,int x,int y);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void PointerButton(nint d,nint p,uint serial,uint time,uint button,uint state);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void PointerAxis(nint d,nint p,uint time,uint axis,int value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void KeyboardKeymap(nint d,nint p,uint format,int fd,uint size);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void KeyboardEnter(nint d,nint p,uint serial,nint surface,nint keys);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void KeyboardKey(nint d,nint p,uint serial,uint time,uint key,uint state);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void KeyboardModifiers(nint d,nint p,uint serial,uint depressed,uint latched,uint locked,uint group);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void KeyboardRepeatInfo(nint d,nint p,int rate,int delay);
}

internal sealed unsafe partial class WaylandNativeWindow : IUiNativeWindow, IUiNativeClipboard,
    IUiNativeFolderPicker, IDisposable
{
    private const uint DecorationModeClientSide = 1;
    private const uint DecorationModeServerSide = 2;
    private readonly WaylandNativeContext context;
    private readonly IUiNativeWindowClient window;
    private readonly WaylandListenerTable listeners = new();
    private readonly WindowPostQueue posts;
    private readonly HashSet<nint> enteredOutputs = [];
    private nint surface, shellSurface, toplevel, decoration, frameCallback, frameListener;
    private bool configured, dirty = true, submitted, destroyed, destroyPending, inCallback, disposed, continuousDemand;
    private bool clientFrame, pendingClientFrame, maximised, pendingMaximised, active, pendingActive, pointerInside, keyboardFocused;
    private int width, height, chosenContentWidth, chosenContentHeight, scale = 1, pendingWidth, pendingHeight;
    private int savedNormalContentWidth, savedNormalContentHeight;
    private LogicalBounds contentArea;
    private (int Width, int Height)? sentMinimumSize;
    private double pointerX, pointerY;
    private uint enterSerial;
    private int pressedButton;
    private long pressedFrameLayoutGeneration;
    private bool pendingTitleMove, hasLastTitleClick, frameGesture, nativeFrameGesture, pointerContent, contentGesture;
    private long configureGeneration;
    private uint pendingTitleSerial, pendingTitleTime, lastTitleClickTime;
    private double pendingTitleX, pendingTitleY, lastTitleClickX, lastTitleClickY;
    private uint? spaceKey;
    private Exception? callbackError;
    private long configureDeadline;
    private long retryPaintAt;
    private long nextContinuousFrameAt;
    private WaylandNativeChildAttachment? nativeChild;
    private readonly HashSet<uint> heldKeys = [];
    private readonly UiFrameMode requestedFrame;
    private readonly bool decorationProtocolAvailable;
    private readonly bool frameProofEnabled;
    private uint? pendingDecorationMode, configuredDecorationMode, effectiveDecorationMode;
    private RoundedBoxContour? _appliedFrameWindowContour;
    private string? lastReportedDecorationProof;

    internal WaylandNativeWindow(WaylandNativeContext context, IUiNativeWindowClient window)
    {
        this.context = context; this.window = window; posts = new WindowPostQueue(context.Wake,
            window.OrdinaryWindow is { } ordinary ? System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(ordinary) : null);
        requestedFrame = window.CreationOptions.Frame;
        decorationProtocolAvailable = context.DecorationManager != 0;
        frameProofEnabled = Environment.GetEnvironmentVariable("GUBB_FRAME_PROOF") == "1";
        pendingClientFrame = requestedFrame == UiFrameMode.GubbDrawn ||
            requestedFrame == UiFrameMode.Native && !decorationProtocolAvailable;
        clientFrame = pendingClientFrame;
        ValidateRestoredMinimumSize();
        chosenContentWidth = checked((int)Math.Ceiling(window.CreationOptions.Width));
        chosenContentHeight = checked((int)Math.Ceiling(window.CreationOptions.Height));
        savedNormalContentWidth = chosenContentWidth;
        savedNormalContentHeight = chosenContentHeight;
        UpdateSurfaceSize(0, 0);
    }
    public WindowPostQueue Posts => posts;
    internal IUiNativeWindowClient Client => window;
    internal WaylandNativeContext Context => context;
    public string DiagnosticPlatform => context.DiagnosticPlatform;
    public string DiagnosticResizeStatus => "live";
    public string DiagnosticFrameStatus
    {
        get
        {
            string request = requestedFrame switch
            {
                UiFrameMode.Native => "Native",
                UiFrameMode.GubbDrawn => "Gubb-drawn",
                _ => requestedFrame.ToString()
            };
            if (!configured) return $"{request} -> pending";

            string chrome = (clientFrame, requestedFrame) switch
            {
                (false, _) => "no Gubb chrome",
                (true, UiFrameMode.GubbDrawn) => "Gubb chrome",
                _ => "Gubb fallback"
            };
            return configuredDecorationMode switch
            {
                DecorationModeServerSide when requestedFrame == UiFrameMode.Native => "Native (server-side)",
                DecorationModeServerSide => $"{request} -> server-side",
                DecorationModeClientSide when clientFrame && requestedFrame == UiFrameMode.GubbDrawn => "Gubb-drawn (client-side)",
                DecorationModeClientSide when !clientFrame && requestedFrame == UiFrameMode.Frameless => "Frameless (client-side)",
                DecorationModeClientSide => $"{request} -> {chrome} (client-side)",
                _ => $"{request} -> {chrome} (unreported)"
            };
        }
    }
    internal nint Toplevel => toplevel;
    public UiNativeTarget Target => new(UiNativeTargetKind.Wayland, context.Display, surface,
        window.OrdinaryWindow is not null && requestedFrame == UiFrameMode.GubbDrawn, context.SharedMemory);
    internal nint Surface => surface;
    internal bool IsDestroyed => destroyed;
    internal bool IsConfigured => configured;
    internal bool IsKeyHeld(uint key) => heldKeys.Contains(key);
    internal bool CanPresent => configured && !destroyed && !submitted && width > 0 && height > 0;
    internal bool IsMaximised => maximised;
    public bool SupportsRoundedFrameCorners => window.OrdinaryWindow is not null &&
        requestedFrame == UiFrameMode.GubbDrawn && clientFrame && !maximised;
    internal int BoundGameWait(int waitMs) => frameCallback != 0 && !submitted && waitMs != 0
        ? waitMs < 0 ? 16 : Math.Min(waitMs, 16)
        : waitMs;
    internal long ConfigureGeneration => configureGeneration;
    internal bool HasPostedWork => posts.HasPending;
    public ValueTask<UiFilePickerResult> PickFolderAsync(UiWindow owner, UiFilePickerOptions options,
        CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
            return ValueTask.FromResult(UiFilePickerResult.Create(UiFilePickerStatus.Cancelled));

        var operation = new WaylandNativeFolderPickerOperation(context, this, owner, options, cancellationToken);
        operation.Start();
        return new ValueTask<UiFilePickerResult>(operation.Task);
    }
    internal int Timeout => context.IsRetained || destroyed ? -1 : nativeChild?.HasPendingTransition == true ? 250 : configured
        ? submitted ? -1 : dirty ? Math.Clamp((int)(Math.Max(retryPaintAt, continuousDemand ? nextContinuousFrameAt : retryPaintAt) - Environment.TickCount64), 0, 16) : -1
        : Math.Clamp((int)(configureDeadline - Environment.TickCount64), 0, 16);
    internal void CheckTimeout() { if (!configured && Environment.TickCount64 >= configureDeadline) throw new TimeoutException("The compositor did not configure the xdg toplevel within 10 seconds."); }

    internal void Create()
    {
        surface = Request(context.Compositor, 0, WaylandProtocol.Surface, 4, Arg.P(0));
        Listen(surface, new SurfaceOutput((_, _, output) => Safe(() => { enteredOutputs.Add(output); UpdateScale(); })),
            new SurfaceOutput((_, _, output) => Safe(() => { enteredOutputs.Remove(output); UpdateScale(); })));
        shellSurface = Request(context.Wm, 2, WaylandProtocol.XdgSurface, 1, Arg.P(0), Arg.P(surface));
        Listen(shellSurface, new SerialEvent((_, _, serial) => Safe(() => Configure(serial))));
        Func<nint>? resolveParent = window.CreationOptions.Owner is { } owner
            ? () => (context.FindWindow(owner)
                ?? throw new InvalidOperationException("The Wayland owner has no live native toplevel in this context.")).Toplevel
            : null;
        CreateToplevel(ref toplevel,
            () => Request(shellSurface, 1, WaylandProtocol.Toplevel, 1, Arg.P(0)),
            resolveParent,
            (child, parent) => Request(child, 1, args: [Arg.P(parent)]));
        Listen(toplevel, new ToplevelConfigure((_, _, w, h, states) => Safe(() =>
        {
            pendingWidth = w; pendingHeight = h; pendingMaximised = false; pendingActive = false;
            var array = (WaylandProtocol.Array*)states;
            for (nuint offset = 0; offset + 4 <= array->Size; offset += 4)
            {
                uint state = *(uint*)((byte*)array->Data + offset);
                if (state == 1) pendingMaximised = true;
                if (state == 4) pendingActive = true;
            }
        })),
            new EmptyEvent((_, _) => Safe(() => window.OnCloseRequest())));
        Text(toplevel, 2, window.Title);
        if (window.CreationOptions.Owner is { } testingOwner &&
            context.FindWindow(testingOwner)?.ActiveTestingEvidence is { } ownerEvidence)
            StartOwnedTestingObservation(window.Title, ownerEvidence.Token);
        Text(toplevel, 3, window is WaylandGameWindowClient gameClient ? gameClient.AppId : context.WaylandAppId);
        if (context.DecorationManager != 0)
        {
            decoration = Request(context.DecorationManager, 1, WaylandProtocol.Decoration, 1, Arg.P(0), Arg.P(toplevel));
            Listen(decoration, new UintEvent((_, _, mode) => Safe(() =>
            {
                if (mode != DecorationModeClientSide && mode != DecorationModeServerSide)
                    throw new NotSupportedException($"Unsupported xdg decoration mode {mode}.");
                pendingDecorationMode = mode;
                pendingClientFrame = requestedFrame != UiFrameMode.Frameless && mode == DecorationModeClientSide;
            })));
            Request(decoration, 1, args: [Arg.U(requestedFrame is UiFrameMode.GubbDrawn or UiFrameMode.Frameless
                ? DecorationModeClientSide : DecorationModeServerSide)]);
        }
        SendMinimumSize();
        Request(surface, 6); // xdg-shell requires an initial bufferless commit.
        configureDeadline = Environment.TickCount64 + 10000;
    }
    public void Show() { }
    public void SetTitle(string title)
    {
        if (toplevel == 0) return;
        Text(toplevel, 2, title);
        ActiveTestingEvidence?.TitleChanged(title);
    }
    internal void RequestMaximised(bool value) { if (toplevel != 0) Request(toplevel, value ? 9u : 10u); }
    internal void RequestClose() => window.OnCloseRequest();
    public void CaptionLayoutChanged(long generation)
    {
        if (destroyed) return;
        pendingTitleMove = false;
        hasLastTitleClick = false;
        dirty = true;
        UpdateCursor();
        context.Wake();
    }
    public void Invalidate() => dirty = true;
    public void NotifyHostedChildGeometryChanged() => nativeChild?.ParentGeometryChanged();
    public void PrepareWindowMinimumContentSizeChange()
    {
        SendMinimumSize();
    }
    public UiNativeInputFacts ReadInputFacts() => new(!destroyed && surface != 0, active, keyboardFocused,
        frameGesture || nativeFrameGesture || pendingTitleMove,
        frameGesture || nativeFrameGesture || pendingTitleMove || contentGesture);
    public void EndMenuNativeOwnership() { }
    public void SetMenuPointerCapture(bool required) { }
    public void ReleaseHostedPointerCapture() => contentGesture = false;

    private void Configure(uint serial)
    {
        bool wasActive = active;
        Request(shellSurface, 4, args: [Arg.U(serial)]);
        configuredDecorationMode = pendingDecorationMode;
        if (!maximised && pendingMaximised)
        {
            savedNormalContentWidth = chosenContentWidth;
            savedNormalContentHeight = chosenContentHeight;
        }
        else if (maximised && !pendingMaximised)
        {
            chosenContentWidth = savedNormalContentWidth;
            chosenContentHeight = savedNormalContentHeight;
        }
        maximised = pendingMaximised; active = pendingActive; clientFrame = pendingClientFrame;
        UpdateSurfaceSize(pendingWidth, pendingHeight);
        pendingWidth = pendingHeight = 0;
        if (wasActive != active) window.DirectFrameInput?.ActivationChanged(active);
        if (!active)
        {
            CancelNativeInput(clearPointer: false, clearKeyboard: true);
        }
        else if (window.OrdinaryWindow is not null && !HasVisibleContent)
        {
            CancelContentGesture();
        }
        Request(shellSurface, 3, args: [Arg.I(0), Arg.I(0), Arg.I(width), Arg.I(height)]);
        configured = true;
        configureGeneration++;
        if (window is WaylandGameWindowClient gameClient)
            gameClient.ConfigureAccepted(configureGeneration, configuredDecorationMode, decorationProtocolAvailable);
        dirty = true;
        retryPaintAt = Environment.TickCount64;
        UpdateCursor();
        window.OnGeometryChanged();
        window.OrdinaryWindow?.RestoreOwnerModalFocusIfEligible();
        nativeChild?.ParentGeometryChanged();
        window.OnNativeDrawableChanged(width > 0 && height > 0);
    }
    private void PublishDecorationProof()
    {
        if (!frameProofEnabled) return;
        string outcome = requestedFrame switch
        {
            _ when effectiveDecorationMode == DecorationModeServerSide => "ServerDecorated",
            UiFrameMode.Frameless when !decorationProtocolAvailable => "Frameless (Gubb chrome zero; native compositor frame unverified)",
            UiFrameMode.Frameless when effectiveDecorationMode == DecorationModeClientSide => "Frameless",
            UiFrameMode.Frameless => "Unreported",
            UiFrameMode.GubbDrawn when effectiveDecorationMode == DecorationModeClientSide => "GubbDrawn",
            UiFrameMode.GubbDrawn => "GubbDrawn",
            _ when !decorationProtocolAvailable => "GubbFallback",
            _ when effectiveDecorationMode == DecorationModeClientSide => "GubbDrawn",
            _ => "Unreported"
        };
        string report = $"requested={requestedFrame}; mode={effectiveDecorationMode?.ToString() ?? "unreported"}; effective={outcome}; xdg-decoration={decorationProtocolAvailable}";
        if (report == lastReportedDecorationProof) return;
        Console.WriteLine($"Wayland frame proof: {report}.");
        lastReportedDecorationProof = report;
    }
    public UiGeometrySnapshot? ReadGeometry()
    {
        if (destroyed || !configured) { window.ObserveNativeGeometry(null); return null; }
        UiFrameSnapshot? frame = clientFrame
            ? new(UiNativeTargetKind.Wayland, window.Title, active, maximised, FrameButton,
                pressedFrameLayoutGeneration == (window.OrdinaryWindow?.CaptionLayoutGeneration ?? 0) ? pressedButton : 0, FrameBorder, FrameTitleHeight,
                CaptionPolicy: window.CreationOptions.CaptionPolicy, CaptionLayout: EffectiveCaptionLayout)
            : null;
        var geometry = new UiGeometrySnapshot(
            new WindowGeometry(new LogicalBounds(0, 0, contentArea.Width, contentArea.Height), scale),
            checked((uint)(width * scale)), checked((uint)(height * scale)), contentArea.X, contentArea.Y, frame,
            checked((uint)(contentArea.Width * scale)), checked((uint)(contentArea.Height * scale)));
        window.ObserveNativeGeometry(geometry);
        return geometry;
    }

    public double ResolveFrameCornerRadius(double radius) => SupportsRoundedFrameCorners ? radius : 0;

    internal TestingWaylandFrameChrome? ReadTestingFrameChrome(double? currentPointerX, double? currentPointerY)
    {
        if (destroyed || !clientFrame || window.OrdinaryWindow is not { } ordinary)
            return null;

        int button = FrameButton;
        TestingWaylandFrameButtonBounds[] buttons = Enumerable.Range(1, 3)
            .Where(candidate => UiFrameChromeLayout.IsButtonPresent(candidate, window.CreationOptions.CaptionPolicy))
            .Select(candidate =>
            {
                LogicalBounds bounds = UiFrameChromeLayout.ButtonBounds(candidate, width, FrameBorder,
                    FrameTitleHeight, EffectiveCaptionLayout);
                return new TestingWaylandFrameButtonBounds(candidate, bounds.X, bounds.Y, bounds.Width, bounds.Height);
            })
            .ToArray();

        return new TestingWaylandFrameChrome(maximised, (int)window.CreationOptions.CaptionPolicy,
            (int)EffectiveCaptionLayout, ordinary.CaptionLayoutGeneration, width, height,
            FrameBorder, FrameTitleHeight, currentPointerX, currentPointerY, button, buttons,
            ResizeEdge(), IsTitleArea, pressedButton,
            pressedFrameLayoutGeneration == ordinary.CaptionLayoutGeneration,
            nativeFrameGesture);
    }

    public void ApplyFrameWindowRegion(UiGeometrySnapshot? geometry)
    {
        if (surface == 0) return;

        RoundedBoxContour? next = SupportsRoundedFrameCorners ? geometry?.FrameCornerContour : null;
        if (_appliedFrameWindowContour == next) return;

        if (next is not { IsRounded: true } contour)
        {
            Request(surface, 5, args: [Arg.P(0)]);
            _appliedFrameWindowContour = null;
            return;
        }

        nint region = 0;
        try
        {
            region = Request(context.Compositor, 1, WaylandProtocol.Region, 1, Arg.P(0));
            if (region == 0)
                throw new InvalidOperationException("wl_compositor.create_region returned a null region.");

            int pixelHeight = checked((int)Math.Ceiling(contour.Bounds.Height));
            int offsetY = checked((int)Math.Ceiling(contour.Bounds.Y));
            int runX = 0;
            int runWidth = 0;
            int runY = 0;
            int runHeight = 0;
            for (int row = 0; row < pixelHeight; row++)
            {
                double centreY = contour.Bounds.Y + row + 0.5;
                bool hasSpan = contour.TryGetHorizontalSpan(centreY, out double left, out double right);
                int firstX = hasSpan ? checked((int)Math.Ceiling(left - 0.5)) : 0;
                int endX = hasSpan ? checked((int)Math.Ceiling(right - 0.5)) : 0;
                int width = endX - firstX;
                if (width <= 0)
                {
                    AddRegionRun();
                    continue;
                }

                if (runWidth == width && runX == firstX)
                {
                    runHeight++;
                    continue;
                }
                AddRegionRun();
                runX = firstX;
                runWidth = width;
                runY = row;
                runHeight = 1;
            }

            AddRegionRun();

            void AddRegionRun()
            {
                if (runWidth == 0) return;
                Request(region, 1, args: [Arg.I(runX), Arg.I(offsetY + runY), Arg.I(runWidth), Arg.I(runHeight)]);
                runWidth = 0;
                runHeight = 0;
            }

            Request(surface, 5, args: [Arg.P(region)]);
            _appliedFrameWindowContour = contour;
        }
        finally
        {
            WaylandProtocol.Destroy(ref region);
        }
    }

    internal bool PrepareGameFrame(GameWindowFrame frame)
    {
        if (destroyed || !configured || !CanPresent || window is not WaylandGameWindowClient game) return false;
        UiGeometrySnapshot? currentGeometry = ReadGeometry();
        if (currentGeometry is null || !game.IsCurrent(frame, configureGeneration, currentGeometry)) return false;
        EnsureFrameCallback();
        game.SetPrepared(frame);
        return true;
    }

    internal void CompleteGameFrame(GameWindowFrame frame, bool presentQueued)
    {
        if (window is not WaylandGameWindowClient game || !game.IsPrepared(frame))
            throw new InvalidOperationException("The Wayland game frame was not prepared or is no longer current.");
        game.SetPrepared(null);
        if (presentQueued)
        {
            submitted = true;
        }
    }

    private int FrameBorder => clientFrame && !maximised ? 4 : 0;
    private int FrameTitleHeight => clientFrame ? checked((int)UiFrameChromeLayout.TitleHeight(window.CreationOptions)) : 0;
    private CaptionLayout EffectiveCaptionLayout => window.OrdinaryWindow?.EffectiveCaptionLayout ?? CaptionLayout.Ordinary;
    private static int ChromeWidth(bool drawn, bool maximised) => drawn && !maximised ? 8 : 0;
    private static int ChromeHeight(bool drawn, bool maximised, int titleHeight) => drawn ? titleHeight + (maximised ? 0 : 4) : 0;
    private void ValidateRestoredMinimumSize()
    {
        if (window.OrdinaryWindow is not { } ordinary ||
            !(pendingClientFrame || decorationProtocolAvailable && requestedFrame != UiFrameMode.Frameless)) return;
        ValidateWindowMinimumContentSize(ordinary.EffectiveMinimumContentWidth, ordinary.EffectiveMinimumContentHeight);
    }

    public void ValidateWindowMinimumContentSize(double? minimumWidth, double? minimumHeight)
    {
        bool restoredChromeCanOccur = pendingClientFrame ||
            decorationProtocolAvailable && requestedFrame != UiFrameMode.Frameless;
        UiWindowOptions options = window.CreationOptions;
        int titleHeight = restoredChromeCanOccur ? checked((int)UiFrameChromeLayout.TitleHeight(options)) : FrameTitleHeight;
        Validate(minimumWidth, restoredChromeCanOccur
            ? ChromeWidth(drawn: true, maximised: false) : ChromeWidth(clientFrame, maximised: false),
            nameof(UiWindowOptions.MinimumContentWidth));
        Validate(minimumHeight, restoredChromeCanOccur
            ? ChromeHeight(drawn: true, maximised: false, titleHeight: titleHeight)
            : ChromeHeight(clientFrame, maximised: false, titleHeight: titleHeight),
            nameof(UiWindowOptions.MinimumContentHeight));

        static void Validate(double? minimum, int chrome, string optionName)
        {
            if (minimum is not double value) return;
            int maximum = int.MaxValue - chrome;
            if (Math.Ceiling(value) > maximum)
                throw new ArgumentOutOfRangeException(optionName, value,
                    $"The minimum content dimension's ceiling must not exceed {maximum} on Wayland when restored Gubb frame chrome can occur.");
        }
    }
    private void SendMinimumSize()
    {
        if (toplevel == 0 || window.OrdinaryWindow is not { } ordinary) return;
        double? minimumWidth = ordinary.EffectiveMinimumContentWidth;
        double? minimumHeight = ordinary.EffectiveMinimumContentHeight;
        if (minimumWidth is null && minimumHeight is null) return;
        var minimum = (
            Width: minimumWidth is double width ? checked((int)Math.Ceiling(width) + ChromeWidth(clientFrame, maximised: false)) : 0,
            Height: minimumHeight is double height ? checked((int)Math.Ceiling(height) + ChromeHeight(clientFrame, maximised: false, titleHeight: FrameTitleHeight)) : 0);
        if (sentMinimumSize == minimum) return;
        Request(toplevel, 8, args: [Arg.I(minimum.Width), Arg.I(minimum.Height)]);
        sentMinimumSize = minimum;
    }
    private void UpdateSurfaceSize(int suggestedWidth, int suggestedHeight)
    {
        int chromeWidth = ChromeWidth(clientFrame, maximised);
        int chromeHeight = ChromeHeight(clientFrame, maximised, FrameTitleHeight);
        int minimumContentWidth = window.OrdinaryWindow?.EffectiveMinimumContentWidth is double minWidth
            ? checked((int)Math.Ceiling(minWidth)) : 1;
        int minimumContentHeight = window.OrdinaryWindow?.EffectiveMinimumContentHeight is double minHeight
            ? checked((int)Math.Ceiling(minHeight)) : 1;
        width = suggestedWidth > 0 ? suggestedWidth : checked(Math.Max(chosenContentWidth, minimumContentWidth) + chromeWidth);
        height = suggestedHeight > 0 ? suggestedHeight : checked(Math.Max(chosenContentHeight, minimumContentHeight) + chromeHeight);
        contentArea = new LogicalBounds(Math.Min(width, FrameBorder), Math.Min(height, FrameTitleHeight),
            Math.Max(0, width - chromeWidth), Math.Max(0, height - chromeHeight));

        // A zero suggestion uses the previous client choice with the newly negotiated chrome.
        if (suggestedWidth > 0) chosenContentWidth = Math.Max(1, width - chromeWidth);
        if (suggestedHeight > 0) chosenContentHeight = Math.Max(1, height - chromeHeight);
    }

    private bool PointerOnFrameSurface => pointerInside && clientFrame && (window.OrdinaryWindow is null ||
        pointerX >= 0 && pointerX < width && pointerY >= 0 && pointerY < height);

    private int FrameButton
    {
        get => !PointerOnFrameSurface ? 0 :
            UiFrameChromeLayout.HitButton(pointerX, pointerY, width, FrameBorder, FrameTitleHeight, EffectiveCaptionLayout,
                window.CreationOptions.CaptionPolicy);
    }

    private uint ResizeEdge()
    {
        int border = FrameBorder;
        if (!pointerInside || !clientFrame || border == 0 || pointerX < 0 || pointerY < 0 || pointerX >= width || pointerY >= height) return 0;
        bool left = pointerX < border, right = pointerX >= width - border;
        bool top = pointerY < border, bottom = pointerY >= height - border;
        return (top ? 1u : bottom ? 2u : 0u) + (left ? 4u : right ? 8u : 0u);
    }

    private bool IsTitleArea => PointerOnFrameSurface && UiFrameChromeLayout.IsTitleArea(pointerX, pointerY, width,
        FrameBorder, FrameTitleHeight, EffectiveCaptionLayout, window.CreationOptions.CaptionPolicy);

    private void EnsureFrameCallback()
        => EnsureFrameCallback(ref frameCallback, ref frameListener,
            () => Request(surface, 3, WaylandProtocol.Callback, 1, Arg.P(0)),
            candidate => Listen(candidate, new UintEvent(FrameDone)),
            (candidate, listener) => wl_proxy_add_listener(candidate, listener, 0),
            (ref nint candidate) => WaylandProtocol.Destroy(ref candidate, false));

    internal delegate void RefDestroy(ref nint proxy);

    internal static void EnsureFrameCallback(ref nint frameCallback, ref nint frameListener, Func<nint> requestCallback,
        Func<nint, nint> listen, Func<nint, nint, int> addListener, RefDestroy destroy)
    {
        if (frameCallback != 0) return;
        nint candidate = requestCallback();
        if (candidate == 0) throw new InvalidOperationException("wl_surface frame callback creation failed.");

        nint candidateListener = 0;
        bool ownsListener = frameListener == 0;
        try
        {
            if (ownsListener) candidateListener = listen(candidate);
            else
            {
                candidateListener = frameListener;
                if (addListener(candidate, candidateListener) != 0)
                    throw new InvalidOperationException("wl_callback listener registration failed.");
            }
        }
        catch (Exception error)
        {
            Exception? cleanupError = null;
            try { destroy(ref candidate); }
            catch (Exception failure) { cleanupError = failure; }
            if (cleanupError is not null)
                throw new AggregateException("Wayland frame callback reservation failed and cleanup also failed.", error, cleanupError);
            throw;
        }

        if (ownsListener) frameListener = candidateListener;
        frameCallback = candidate;
    }

    internal static void CreateToplevel(ref nint toplevel, Func<nint> create, Func<nint>? resolveParent,
        Action<nint, nint> setParent)
    {
        toplevel = create();
        if (toplevel == 0) throw new InvalidOperationException("xdg_toplevel creation failed.");
        if (resolveParent is not null) setParent(toplevel, resolveParent());
    }

    private void UpdateCursor()
    {
        if (!pointerInside || context.Pointer == 0 || context.Cursor is null) return;
        string name = ResizeEdge() switch
        {
            1 => "n-resize", 2 => "s-resize", 4 => "w-resize", 8 => "e-resize",
            5 => "nw-resize", 9 => "ne-resize", 6 => "sw-resize", 10 => "se-resize",
            _ => "left_ptr"
        };
        context.Cursor.Set(context.Pointer, enterSerial, name, scale);
    }

    internal bool Paint()
    {
        if (window is WaylandGameWindowClient) return false;
        if (context.IsRetained || destroyed || !window.IsOpen) { dirty = false; return false; }
        CheckTimeout();
        long now = Environment.TickCount64;
        if (!configured) return false;
        if (nativeChild is { HasPendingTransition: true } child && !child.PrepareParentPaint())
        {
            return false;
        }
        if (nativeChild is { HasPendingTransition: true }) dirty = true;
        if (submitted) return false;
        if (!dirty || now < retryPaintAt || continuousDemand && now < nextContinuousFrameAt) return false;
        SendMinimumSize();
        EnsureFrameCallback();
        dirty = false;
        using var operation = new UiNativeClientOperation(window);
        nint attemptedFrameCallback = frameCallback;
        UiPaintOutcome outcome;
        try
        {
            if (window.OrdinaryWindow is { } ordinary)
            {
                outcome = ordinary.PaintWithOutcome();
            }
            else
            {
                bool drawn = window.Paint();
                outcome = drawn ? UiPaintOutcome.Submitted
                    : context.IsRetained || destroyed || !window.IsOpen ? UiPaintOutcome.Terminal
                    : UiPaintOutcome.Retry;
            }
        }
        catch (Exception error)
        {
            Exception failure = error;
            try { RetireUncommittedFrameCallback(attemptedFrameCallback); }
            catch (Exception cleanupError) { failure = new AggregateException(error, cleanupError); }
            continuousDemand = false;
            dirty = false;
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            throw;
        }
        if (outcome == UiPaintOutcome.Submitted)
        {
            submitted = true;
            nativeChild?.ParentPaintQueued();
            effectiveDecorationMode = configuredDecorationMode;
            PublishDecorationProof();
            if (continuousDemand) nextContinuousFrameAt = Environment.TickCount64 + 16;
        }
        else
        {
            RetireUncommittedFrameCallback(attemptedFrameCallback);
            if (outcome == UiPaintOutcome.Terminal || context.IsRetained || destroyed || !window.IsOpen) dirty = false;
            else { dirty = true; retryPaintAt = Environment.TickCount64 + 16; }
        }
        return true;
    }
    private void FrameDone(nint d, nint p, uint time) => Safe(() =>
    {
        if (p != frameCallback) return;
        WaylandProtocol.Destroy(ref frameCallback, false); submitted = false;
        if (continuousDemand) { dirty = true; nextContinuousFrameAt = Environment.TickCount64 + 16; }
    });

    private void RetireUncommittedFrameCallback(nint attempted)
    {
        if (attempted == 0 || frameCallback != attempted || submitted) return;
        WaylandProtocol.Destroy(ref frameCallback, false);
        listeners.Release(frameListener);
        frameListener = 0;
    }

    internal void PointerEntered(uint serial, int x, int y)
        => Safe(() =>
    {
        if (nativeFrameGesture)
        {
            window.OrdinaryWindow?.CancelMenuInput(restoreFocus: false);
            window.DirectFrameInput?.CancelInput();
            nativeFrameGesture = frameGesture = pendingTitleMove = false;
            pressedButton = 0;
        }
        pointerInside = true; enterSerial = serial; pointerX = x / 256d; pointerY = y / 256d;
        context.Cursor?.Clear(0, 0);
        UpdateCursor();
        if (window.OrdinaryWindow?.IsOwnerModalInputBlocked == true)
        {
            window.OrdinaryWindow.RetireToolTipForInput();
            UpdatePointerRoute();
            dirty = true;
            return;
        }
        UpdatePointerRoute();
        dirty = true;
    });
    internal void PointerLeft() => Safe(ClearPointerLeave);

    internal void PointerTransferredAway() => Safe(() =>
    {
        if (pointerInside) ClearPointerLeave();
        if (destroyed || destroyPending) return;

        bool frameGestureActive = pendingTitleMove || frameGesture || nativeFrameGesture;
        bool pointerGestureActive = pressedButton != 0 || frameGestureActive || contentGesture;
        bool overlayGestureActive = window.OrdinaryWindow?.HasTrackedOverlayPointerPressOrRelease == true;
        if (pointerGestureActive || overlayGestureActive)
        {
            CancelNativeInput(clearPointer: false, clearKeyboard: false);
            return;
        }

        window.OrdinaryWindow?.CancelMiddleClickGesture();
        hasLastTitleClick = false;
    });

    private void ClearPointerLeave()
    {
        window.OrdinaryWindow?.ObserveToolTipPointerLeave();
        bool modalBlocked = window.OrdinaryWindow?.IsOwnerModalInputBlocked == true;
        bool promptHandled = !modalBlocked && window.OrdinaryWindow?.RoutePromptPointerLeave() == true;
        bool menuHandled = !modalBlocked && !promptHandled && window.OrdinaryWindow?.RouteMenuPointer(UiMenuPointerEvent.Leave, default, 0, 0) == true;
        bool dropDownHandled = !modalBlocked && !promptHandled && window.OrdinaryWindow?.RoutePopupPointer(PopupPointerEvent.Leave, default, 0, 0) == true;
        pointerInside = false; enterSerial = 0; pointerContent = false; context.Cursor?.Clear(0, 0);
        if (!modalBlocked && !promptHandled && !menuHandled && !dropDownHandled) window.HandleInput(c => c.PointerLeft());
        if (pendingTitleMove)
        {
            if (Math.Abs(pointerX - pendingTitleX) > 8 || Math.Abs(pointerY - pendingTitleY) > 8) BeginTitleMove();
            else { pendingTitleMove = false; hasLastTitleClick = false; frameGesture = false; }
        }
        dirty = true;
    }
    internal void PointerMoved(int x, int y) => Safe(() =>
    {
        int oldButton = FrameButton;
        pointerX = x / 256d; pointerY = y / 256d;
        if (pendingTitleMove && (Math.Abs(pointerX - pendingTitleX) > 8 || Math.Abs(pointerY - pendingTitleY) > 8)) BeginTitleMove();
        UpdatePointerRoute();
        if (pressedButton != 0 || oldButton != FrameButton) dirty = true;
        UpdateCursor();
    });

    private double ContentX => window.OrdinaryWindow?.MapSurfacePointToContent(pointerX - contentArea.X,
        pointerY - contentArea.Y).X ?? pointerX - contentArea.X;
    private double ContentY => window.OrdinaryWindow?.MapSurfacePointToContent(pointerX - contentArea.X,
        pointerY - contentArea.Y).Y ?? pointerY - contentArea.Y;
    private bool HasVisibleContent => contentArea.Width > 0 && contentArea.Height > 0;
    private UiWindow? VisibleContentWindow => HasVisibleContent ? window.OrdinaryWindow : null;
    private bool PointerHitsContent => pointerInside && (window.OrdinaryWindow is null
        ? !IsFrameTarget()
        : contentArea.Contains(pointerX, pointerY));
    private bool IsFrameTarget() => IsTitleArea || ResizeEdge() != 0 || FrameButton != 0;
    private void UpdatePointerRoute()
    {
        UiWindow? ordinary = window.OrdinaryWindow;
        if (ordinary?.IsOwnerModalInputBlocked == true)
        {
            ordinary.MiddleClickPointerMoved(ContentX, ContentY);
            pointerContent = false;
            ordinary.ObserveToolTipPointerLeave();
            return;
        }
        if (!contentGesture && ordinary?.IsStatusBarBandPoint(ContentX, ContentY) == true)
        {
            pointerContent = false;
            ordinary.MiddleClickPointerMoved(ContentX, ContentY);
            bool overlayHandled = ordinary.RouteOrdinaryPointerMove(ContentX, ContentY,
                out bool statusPromptHandled, out _);
            if (statusPromptHandled) return;
            ordinary.RetireToolTipForInput();
            if (!overlayHandled) window.HandleInput(c => c.PointerLeft());
            return;
        }
        bool contentHit = PointerHitsContent;
        bool promptHandled = false;
        bool ordinaryOverlayHandled = VisibleContentWindow is { } contentWindow &&
            contentWindow.RouteOrdinaryPointerMove(ContentX, ContentY, out promptHandled, out _);
        if (promptHandled || !ordinaryOverlayHandled) ordinary?.MiddleClickPointerMoved(ContentX, ContentY);
        if (promptHandled)
        {
            pointerContent = false;
            return;
        }
        if (ordinaryOverlayHandled) { window.OrdinaryWindow?.RetireToolTipForInput(); return; }
        if (!frameGesture && !nativeFrameGesture && pressedButton == 0 && (contentGesture || contentHit))
        {
            pointerContent = contentHit;
            window.HandleInput(c => c.PointerMoved(ContentX, ContentY));
            window.OrdinaryWindow?.ObserveToolTipPointerMove(ContentX, ContentY);
        }
        else if (pointerContent)
        {
            pointerContent = false;
            if (contentHit) window.OrdinaryWindow?.RetireToolTipForInput();
            else window.OrdinaryWindow?.ObserveToolTipPointerLeave();
            window.HandleInput(c => c.PointerLeft());
        }
        else if (contentHit) window.OrdinaryWindow?.RetireToolTipForInput();
        else window.OrdinaryWindow?.ObserveToolTipPointerLeave();
    }
    private void CancelContentGesture()
    {
        window.OrdinaryWindow?.CancelMiddleClickGesture();
        if (!pointerContent && !contentGesture) return;
        pointerContent = contentGesture = false;
        if (window.OrdinaryWindow?.IsOwnerModalInputBlocked == true) return;
        window.HandleInput(c => { c.CancelInput(); c.PointerLeft(); });
    }
    private bool IsTitleDoubleClick(uint time) => hasLastTitleClick && unchecked(time - lastTitleClickTime) <= 500 &&
        Math.Abs(pointerX - lastTitleClickX) <= 8 && Math.Abs(pointerY - lastTitleClickY) <= 8;
    private void BeginTitleMove()
    {
        pendingTitleMove = false;
        window.OrdinaryWindow?.CancelMenuInput(restoreFocus: false);
        nativeFrameGesture = true;
        hasLastTitleClick = false;
        Request(toplevel, 5, args: [Arg.P(context.Seat), Arg.U(pendingTitleSerial)]);
    }

    internal void PointerButton(uint serial, uint time, uint button, bool down)
        => Safe(() =>
    {
        if (button != 0x110) window.OrdinaryWindow?.Coordinator?.InvalidateTextWordClickCandidate();
        if (down) window.OrdinaryWindow?.NoteUserInput(preserveMiddleClick: button == 0x112);
        window.OrdinaryWindow?.RetireToolTipForInput();
        if (down && button is 0x111 or 0x112) window.OrdinaryWindow?.InvalidatePendingInputActivations();
        if (window.OrdinaryWindow?.IsOwnerModalInputBlocked == true)
        {
            window.OrdinaryWindow.CancelMiddleClickGesture();
            bool closeFrameButton = button == 0x110 && !PointerHitsContent && FrameButton == 3;
            if (!closeFrameButton)
            {
                if (!down) { pressedButton = 0; contentGesture = false; pointerContent = false; }
                return;
            }
        }
        if (button == 0x111)
        {
            UiWindow? ordinary = down ? VisibleContentWindow : window.OrdinaryWindow;
            if (down && ordinary?.RoutePromptPointerDown(ContentX, ContentY, primary: false, button: MenuPointerButtonKind.Right) == true) return;
            if (!down)
            {
                if (ordinary?.RoutePromptPointerUp(ContentX, ContentY, MenuPointerButtonKind.Right) == true) return;
                bool wasModal = ordinary?.IsMenuInputBlocked == true;
                if (ordinary?.RouteMenuPointer(UiMenuPointerEvent.Release, new MenuPointerButton(MenuPointerButtonKind.Right), ContentX, ContentY) == true) return;
                if (ordinary?.RoutePopupPointer(PopupPointerEvent.Release, new MenuPointerButton(MenuPointerButtonKind.Right), ContentX, ContentY) == true) return;
                if (wasModal) return;
                if (PointerHitsContent && !frameGesture && !nativeFrameGesture && !pendingTitleMove && pressedButton == 0 && spaceKey is null &&
                    ordinary?.TryOpenContextMenu(false, ContentX, ContentY) == true)
                    ordinary.RouteMenuPointer(UiMenuPointerEvent.Release, new MenuPointerButton(MenuPointerButtonKind.Right), ContentX, ContentY);
                return;
            }
            if (ordinary?.RouteMenuPointer(UiMenuPointerEvent.Press, new MenuPointerButton(MenuPointerButtonKind.Right), ContentX, ContentY) != true)
                ordinary?.RoutePopupPointer(PopupPointerEvent.Press, new MenuPointerButton(MenuPointerButtonKind.Right), ContentX, ContentY);
            if (down && ordinary?.IsStatusBarBandPoint(ContentX, ContentY) == true) return;
            return;
        }
        if (button == 0x112)
        {
            if (down)
            {
                UiWindow? ordinary = VisibleContentWindow;
                if (ordinary is null)
                    window.OrdinaryWindow?.CancelMiddleClickGesture();
                else if (ordinary.RoutePromptPointerDown(ContentX, ContentY, primary: false, button: MenuPointerButtonKind.Other) ||
                    !PointerHitsContent || ordinary.IsStatusBarBandPoint(ContentX, ContentY) || frameGesture || nativeFrameGesture)
                    ordinary?.CancelMiddleClickGesture();
                else ordinary?.MiddleClickPointerPressed(ContentX, ContentY);
            }
            else if (window.OrdinaryWindow is { } ordinary)
            {
                if (ordinary.ConsumePromptPointerRelease(MenuPointerButtonKind.Other)) ordinary.CancelMiddleClickGesture();
                else ordinary.MiddleClickPointerReleased(ContentX, ContentY);
            }
            return;
        }
        if (button != 0x110) return;
        if (down)
        {
            if (frameGesture || nativeFrameGesture || pressedButton != 0) return;
            if (!PointerHitsContent) window.OrdinaryWindow?.Coordinator?.InvalidateTextWordClickCandidate();
            if (VisibleContentWindow is { } contentWindow && contentWindow.RouteOrdinaryPointerDown(ContentX, ContentY,
                new MenuPointerButton(MenuPointerButtonKind.Left), context.Keymap.HasShiftModifier,
                context.Keymap.HasControlModifier, context.Keymap.HasAltModifier, context.Keymap.HasSuperModifier,
                new PointerClickInfo(time, 500, 8, 8))) return;
            if (window.OrdinaryWindow?.IsDiagnosticsFooterPoint(ContentX, ContentY) == true)
            { window.OrdinaryWindow.Coordinator?.InvalidateTextWordClickCandidate(); return; }
            if (window.OrdinaryWindow?.IsStatusBarBandPoint(ContentX, ContentY) == true)
            { window.OrdinaryWindow.Coordinator?.InvalidateTextWordClickCandidate(); return; }
            if (!IsFrameTarget())
            {
                if (window.OrdinaryWindow is not null && !PointerHitsContent) return;
                pointerContent = contentGesture = true;
                if (window.DirectFrameInput is { } direct)
                { direct.PointerPressed(ContentX, ContentY); }
                else window.HandleInput(c => c.PointerPressed(ContentX, ContentY,
                    context.Keymap.HasShiftModifier, context.Keymap.HasControlModifier,
                    context.Keymap.HasAltModifier, context.Keymap.HasSuperModifier,
                    new PointerClickInfo(time, 500, 8, 8)));
                return;
            }
            CancelContentGesture();
            window.OrdinaryWindow?.CancelMenuInput(restoreFocus: false);
            window.DirectFrameInput?.CancelInput();
            if (pressedButton != 0) return;
            if (spaceKey is not null)
            {
                spaceKey = null;
                window.HandleInput(c => c.CancelInput());
            }
            frameGesture = true;
            if (ResizeEdge() is uint edge && edge != 0)
            {
                hasLastTitleClick = false;
                nativeFrameGesture = true;
                Request(toplevel, 6, args: [Arg.P(context.Seat), Arg.U(serial), Arg.U(edge)]);
            }
            else if (FrameButton != 0)
            {
                hasLastTitleClick = false; pressedButton = FrameButton;
                pressedFrameLayoutGeneration = window.OrdinaryWindow?.CaptionLayoutGeneration ?? 0;
                dirty = true;
                if (pressedButton == 2 && active && window.OrdinaryWindow is { } ordinary &&
                    ordinary.CaptionLayoutGeneration == pressedFrameLayoutGeneration && FrameButton == 2)
                    ordinary.NotifyTestingCaptionButtonPressed(pressedButton, pressedFrameLayoutGeneration);
            }
            else if (IsTitleArea)
            {
                if (IsTitleDoubleClick(time))
                {
                    hasLastTitleClick = false;
                    if (window.CreationOptions.CaptionPolicy == UiFrameCaptionPolicy.Standard)
                        Request(toplevel, maximised ? 10u : 9u);
                }
                else
                {
                    pendingTitleMove = true; pendingTitleSerial = serial; pendingTitleTime = time;
                    pendingTitleX = pointerX; pendingTitleY = pointerY;
                }
            }
            return;
        }
        if (pressedButton != 0)
        {
            int hit = FrameButton;
            if (hit == pressedButton && pressedFrameLayoutGeneration == (window.OrdinaryWindow?.CaptionLayoutGeneration ?? 0))
            {
                if (UiFrameChromeLayout.IsButtonPresent(hit, window.CreationOptions.CaptionPolicy))
                {
                    if (hit == 1) Request(toplevel, 13);
                    else if (hit == 2) Request(toplevel, maximised ? 10u : 9u);
                    else if (hit == 3) window.OnCloseRequest();
                }
            }
            pressedButton = 0; frameGesture = false; dirty = true;
            return;
        }
        if (pendingTitleMove)
        {
            if (IsTitleArea && Math.Abs(pointerX - pendingTitleX) <= 8 && Math.Abs(pointerY - pendingTitleY) <= 8)
            {
                hasLastTitleClick = true; lastTitleClickTime = pendingTitleTime;
                lastTitleClickX = pendingTitleX; lastTitleClickY = pendingTitleY;
            }
            else hasLastTitleClick = false;
            pendingTitleMove = false; frameGesture = false; dirty = true;
            return;
        }
        if (frameGesture || nativeFrameGesture) { frameGesture = nativeFrameGesture = false; return; }
        if (window.OrdinaryWindow?.RouteOrdinaryPointerUp(ContentX, ContentY,
            new MenuPointerButton(MenuPointerButtonKind.Left), context.Keymap.HasShiftModifier,
            context.Keymap.HasControlModifier, context.Keymap.HasAltModifier, context.Keymap.HasSuperModifier) == true) return;
        if (contentGesture)
        {
            contentGesture = false;
            window.HandleInput(c => c.PointerReleased(ContentX, ContentY, context.Keymap.HasShiftModifier,
                context.Keymap.HasControlModifier, context.Keymap.HasAltModifier, context.Keymap.HasSuperModifier));
            window.OrdinaryWindow?.CompletePopupActivation(pointerReleaseCompleted: true);
            window.OrdinaryWindow?.CompleteMenuBarInput();
        }
    });
    internal void PointerWheel(uint axis, int value) => Safe(() =>
    {
        window.OrdinaryWindow?.NoteUserInput();
        window.OrdinaryWindow?.RetireToolTipForInput();
        if (window.OrdinaryWindow?.IsOwnerModalInputBlocked == true) return;
        if (!HasVisibleContent) return;
        double distance = value / 256d;
        double horizontal = axis == 1 ? distance : 0;
        double vertical = axis == 0 ? distance : 0;
        if (window.OrdinaryWindow?.RoutePromptWheel(ContentX, ContentY, horizontal, vertical,
            context.Keymap.HasShiftModifier, distance: true) == true) return;
        if (window.OrdinaryWindow?.RouteMenuWheel(ContentX, ContentY, horizontal, vertical, context.Keymap.HasShiftModifier) == true) return;
        if (window.OrdinaryWindow?.RoutePopupWheel(ContentX, ContentY, horizontal, vertical,
            context.Keymap.HasShiftModifier, context.Keymap.HasControlModifier,
            context.Keymap.HasAltModifier, context.Keymap.HasSuperModifier) == true) return;
        if (window.OrdinaryWindow?.IsMenuInputBlocked == true) return;
        if (axis is 0 or 1 && PointerHitsContent &&
            window.OrdinaryWindow?.IsStatusBarBandPoint(ContentX, ContentY) != true &&
            !frameGesture && !nativeFrameGesture && pressedButton == 0)
            window.HandleInput(c => c.PointerWheelDistance(ContentX, ContentY, horizontal, vertical,
                context.Keymap.HasShiftModifier, context.Keymap.HasControlModifier,
                context.Keymap.HasAltModifier, context.Keymap.HasSuperModifier,
                nativeEligibility: () => window.OrdinaryWindow!.IsPointerWheelInputCurrent(c)));
    });
    internal void Key(uint key, bool down)
        => Safe(() =>
    {
        if (down) window.OrdinaryWindow?.Coordinator?.InvalidateTextWordClickCandidate();
        UiWindow? keyWindow = window.OrdinaryWindow;
        if (down)
        {
            bool autoScrollEscape = context.Keymap.IsEscape(key) &&
                keyWindow?.TryConsumeMiddleClickAutoScrollEscapeKeyDown() == true;
            keyWindow?.NoteUserInput();
            if (autoScrollEscape) { context.CancelTextRepeat(this, key); return; }
        }
        else if (context.Keymap.IsEscape(key) && keyWindow?.ConsumeMiddleClickAutoScrollEscapeKeyUp() == true)
        {
            heldKeys.Remove(key);
            return;
        }
        if (!down)
        {
            heldKeys.Remove(key);
            if (window.OrdinaryWindow?.IsOwnerModalInputBlocked == true)
            {
                if (spaceKey == key) spaceKey = null;
                return;
            }
            MenuKeyInput releasedKey = context.Keymap.IsReturn(key) ? MenuKeyInput.Enter :
                context.Keymap.IsEscape(key) ? MenuKeyInput.Escape : context.Keymap.IsSpace(key) ? MenuKeyInput.Space : MenuKeyInput.Other;
            if (window.OrdinaryWindow?.ConsumePromptKeyRelease(releasedKey) == true) return;
            if (context.Keymap.IsReturn(key) && window.OrdinaryWindow?.ConsumeMenuBarEnterRelease(characterFollows: false) == true)
            {
                window.OrdinaryWindow.CompleteMenuBarInput();
                return;
            }
            if (context.Keymap.IsSpace(key) && window.OrdinaryWindow?.ConsumePopupKeyRelease(PopupKey.Space) == true)
            {
                if (spaceKey == key) spaceKey = null;
                return;
            }
            if (context.Keymap.IsReturn(key) && window.OrdinaryWindow?.ConsumePopupKeyRelease(PopupKey.Enter) == true)
                return;
            if ((context.Keymap.IsReturn(key) && window.OrdinaryWindow?.ConsumeFormActionKeyRelease(MenuKeyInput.Enter) == true) ||
                (context.Keymap.IsEscape(key) && window.OrdinaryWindow?.ConsumeFormActionKeyRelease(MenuKeyInput.Escape) == true))
                return;
            if (spaceKey == key)
            {
                spaceKey = null;
                window.HandleInput(c => c.SpaceReleased());
                window.OrdinaryWindow?.CompleteMenuBarInput();
            }
            return;
        }
        window.OrdinaryWindow?.RetireToolTipForInput();
        if (!heldKeys.Add(key)) return;
        if (window is WaylandGameWindowClient game)
            game.QueueKeyPress(new WaylandKeyPress(context.Keymap.KeysymForKey(key), context.Keymap.HasShiftModifier,
                context.Keymap.HasControlModifier, context.Keymap.HasAltModifier));
        if (frameGesture || nativeFrameGesture || pressedButton != 0) return;
        UiWindow? ordinary = window.OrdinaryWindow;
        void CancelRepeatForConsumedInput(bool resetCompose = true)
        {
            context.CancelTextRepeat(this);
            if (resetCompose && context.Keymap.HasPendingCompose) context.ResetCompose();
        }
        bool shiftDown = context.Keymap.HasShiftModifier;
        bool controlDown = context.Keymap.HasControlModifier;
        bool altDown = context.Keymap.HasAltModifier;
        bool superDown = context.Keymap.HasSuperModifier;
        MenuKeyInput menuKey = context.Keymap.IsEscape(key) ? MenuKeyInput.Escape :
            context.Keymap.IsUp(key) ? MenuKeyInput.Up : context.Keymap.IsDown(key) ? MenuKeyInput.Down :
            context.Keymap.IsLeft(key) ? MenuKeyInput.Left : context.Keymap.IsRight(key) ? MenuKeyInput.Right :
            context.Keymap.IsReturn(key) ? MenuKeyInput.Enter : context.Keymap.IsTab(key) ? MenuKeyInput.Tab :
            context.Keymap.IsSpace(key) ? MenuKeyInput.Space : MenuKeyInput.Other;
        PopupKey dropDownKey = context.Keymap.IsSpace(key) ? PopupKey.Space :
            context.Keymap.IsReturn(key) ? PopupKey.Enter : context.Keymap.IsEscape(key) ? PopupKey.Escape :
            context.Keymap.IsUp(key) ? PopupKey.Up : context.Keymap.IsDown(key) ? PopupKey.Down :
            context.Keymap.IsLeft(key) ? PopupKey.Left : context.Keymap.IsRight(key) ? PopupKey.Right :
            context.Keymap.IsHome(key) ? PopupKey.Home : context.Keymap.IsEnd(key) ? PopupKey.End :
            context.Keymap.IsBackspace(key) ? PopupKey.Backspace : context.Keymap.IsDelete(key) ? PopupKey.Delete :
            context.Keymap.KeysymForKey(key) == 0xFF55 ? PopupKey.PageUp : context.Keymap.KeysymForKey(key) == 0xFF56 ? PopupKey.PageDown :
            context.Keymap.IsTab(key) ? PopupKey.Tab : PopupKey.Other;
        UiKeyModifiers dropDownModifiers = (shiftDown ? UiKeyModifiers.Shift : UiKeyModifiers.None) |
            (controlDown ? UiKeyModifiers.Control : UiKeyModifiers.None) | (altDown ? UiKeyModifiers.Alt : UiKeyModifiers.None) |
            (superDown ? UiKeyModifiers.Super : UiKeyModifiers.None);
        ControlCoordinator? activePopupCoordinator = ordinary?.PublicPopupCoordinatorForInput;
        string? translatedText = null;
        string TextForKeyOnce(ControlCoordinator? coordinator = null) =>
            translatedText ??= context.TextForInputKey(this, key, coordinator);
        (EditorKey Key, Control? Focus, long Attachment, long FocusRevision)? focusedKeyOffer = null;
        if (ordinary?.IsOwnerModalInputBlocked == true) { context.ResetCompose(); CancelRepeatForConsumedInput(); return; }
        if ((context.Keymap.IsLeft(key) || context.Keymap.IsRight(key)) &&
            activePopupCoordinator is null &&
            ordinary?.PickerHistoryKeyPressed(repeat: false, modifiers: dropDownModifiers, backward: context.Keymap.IsLeft(key)) == true)
        { CancelRepeatForConsumedInput(); return; }
        if (ordinary?.RoutePromptKey(menuKey, repeat: false, dropDownModifiers) == true)
        { CancelRepeatForConsumedInput(); return; }
        uint activeKeysym = context.Keymap.KeysymForKey(key);
        if (activePopupCoordinator is null && ordinary is not null && !context.Keymap.HasLevelThreeModifier && activeKeysym is 0x44 or 0x64 &&
            ordinary.PickerEditShortcutPressed(checked((char)activeKeysym), dropDownModifiers, repeat: false))
        { CancelRepeatForConsumedInput(); return; }
        bool RouteCoordinatorInput(ControlCoordinator coordinator, bool publicPopup, Func<bool>? stillCurrent,
            (EditorKey Key, Control? Focus, long Attachment, long FocusRevision)? offeredKey)
        {
            bool IsCurrent() => stillCurrent?.Invoke() ?? true;
            if (!IsCurrent()) return true;

            EditorKey? ownerKey = context.Keymap.IsTab(key) ? EditorKey.Tab :
                context.Keymap.IsLeft(key) ? EditorKey.Left : context.Keymap.IsRight(key) ? EditorKey.Right :
                context.Keymap.IsUp(key) ? EditorKey.Up : context.Keymap.IsDown(key) ? EditorKey.Down :
                context.Keymap.IsHome(key) ? EditorKey.Home : context.Keymap.IsEnd(key) ? EditorKey.End :
                context.Keymap.IsReturn(key) ? EditorKey.Enter : context.Keymap.IsEscape(key) ? EditorKey.Escape :
                context.Keymap.FunctionNumber(key) == 2 ? EditorKey.F2 : null;
            if (publicPopup && ownerKey is EditorKey offeredOwnerKey)
            {
                Control? focused = coordinator.FocusedControlForOwner;
                long attachment = focused?.AttachmentVersion ?? 0;
                long focusRevision = coordinator.KeyboardFocusRevisionForOwner;
                offeredKey = (offeredOwnerKey, focused, attachment, focusRevision);
                bool handled = coordinator.HandleFocusedKey(offeredOwnerKey, repeat: false,
                    shiftDown || offeredOwnerKey == EditorKey.Tab && context.Keymap.IsBackTab(key),
                    controlDown, altDown, superDown, context.Keymap.HasShortcutModifier, ownerOnly: true);
                if (handled)
                {
                    CancelRepeatForConsumedInput(resetCompose: false);
                    return true;
                }

                bool focusCurrent = focused is null
                    ? coordinator.FocusedControlForOwner is null && coordinator.KeyboardFocusRevisionForOwner == focusRevision
                    : coordinator.IsFocusedKeyOfferCurrent(focused, attachment, focusRevision);
                if (!IsCurrent() || !focusCurrent) return true;

                if (offeredOwnerKey is EditorKey.Enter or EditorKey.Escape)
                {
                    if (coordinator.PriorityCommandKeyPressed(offeredOwnerKey, repeat: false, shiftDown,
                        controlDown, altDown, superDown))
                    {
                        CancelRepeatForConsumedInput(resetCompose: false);
                        return true;
                    }
                    if (!IsCurrent() || !coordinator.IsFocusedKeyOfferCurrent(focused, attachment, focusRevision))
                        return true;
                }
            }

            if (controlDown && !shiftDown && !altDown && !superDown && !context.Keymap.HasLevelThreeModifier)
            {
                EditorKey? clipboardKey = context.Keymap.IsCopyKey(key) ? EditorKey.Copy :
                    context.Keymap.IsCutKey(key) ? EditorKey.Cut : context.Keymap.IsPasteKey(key) ? EditorKey.Paste : null;
                if (clipboardKey is EditorKey value && ordinary?.HandleEditorClipboardKey(coordinator, value,
                    stillAdmissible: publicPopup ? IsCurrent : null) == true)
                {
                    CancelRepeatForConsumedInput(resetCompose: false);
                    return true;
                }
                if (publicPopup && !IsCurrent()) return true;
            }

            bool control = context.Keymap.HasControlModifier;
            bool shift = context.Keymap.HasShiftModifier;
            bool super = context.Keymap.HasSuperModifier;
            bool printableEditorLevelThreeText = false;
            bool keymapTextAccepted = false;
            bool usesLevelThree = false;
            if (coordinator.HasTextFocus && context.Keymap.HasLevelThreeModifier)
            {
                keymapTextAccepted = coordinator.AcceptsFocusedKeymapText(
                    context.Keymap.HasShortcutModifier, context.Keymap.HasLevelThreeModifier,
                    context.Keymap.HasAltModifier, context.Keymap.HasSuperModifier, out usesLevelThree);
                if (keymapTextAccepted && usesLevelThree && !context.Keymap.HasAltModifier && !context.Keymap.HasSuperModifier)
                {
                    string text = TextForKeyOnce(coordinator);
                    printableEditorLevelThreeText = text.Length != 0 && !text.Any(char.IsControl) &&
                        !text.Contains('\u2028') && !text.Contains('\u2029');
                }
                if (!IsCurrent()) return true;
            }

            if (context.Keymap.IsSelectAllKey(key) && coordinator.HandleFocusedKey(EditorKey.SelectAll, repeat: false,
                shift, control, context.Keymap.HasAltModifier, super, context.Keymap.HasShortcutModifier,
                allowTextSelectAllFallback: control && !context.Keymap.HasAltModifier && !super &&
                    !printableEditorLevelThreeText))
            {
                if (publicPopup) CancelRepeatForConsumedInput(resetCompose: false);
                return true;
            }
            if (!IsCurrent()) return true;

            uint pageSymbol = context.Keymap.KeysymForKey(key);
            if (pageSymbol is 0xFF55 or 0xFF56)
            {
                EditorKey pageAction = pageSymbol == 0xFF55 ? EditorKey.PageUp : EditorKey.PageDown;
                var repeatBefore = coordinator.CaptureTextRepeatTarget();
                Control? pageFocus = coordinator.FocusedControlForOwner;
                UiElement? pageOwner = pageFocus?.ResolveFocusedInputOwner() ?? pageFocus;
                MovementRepeatTarget pageRepeatTarget = pageFocus is not null && pageOwner is not null
                    ? pageOwner.GetMovementRepeatTarget(pageFocus, pageAction) : MovementRepeatTarget.None;
                ControlCoordinator.DisableRevisionStamp? pageDisableStamp = pageRepeatTarget == MovementRepeatTarget.Owner
                    ? ControlCoordinator.CaptureUiElementDisableRevisionStamp(pageOwner!) : null;
                if (coordinator.KeyboardNavigationKeyPressed(pageAction, isRepeat: false, shiftDown,
                    controlDown, altDown, superDown))
                {
                    CancelRepeatForConsumedInput(resetCompose: publicPopup);
                    if (!publicPopup && pageOwner is not null)
                        context.ArmMovementRepeat(this, coordinator, repeatBefore, key,
                            WaylandRepeatRoute.PageNavigation, pageOwner, pageAction, null,
                            pageRepeatTarget, pageDisableStamp);
                    return true;
                }
            }
            if (!IsCurrent()) return true;

            RangeControlKey? rangeKey = context.Keymap.IsLeft(key) ? RangeControlKey.Left : context.Keymap.IsRight(key) ? RangeControlKey.Right :
                context.Keymap.IsUp(key) ? RangeControlKey.Up : context.Keymap.IsDown(key) ? RangeControlKey.Down :
                context.Keymap.IsHome(key) ? RangeControlKey.Home : context.Keymap.IsEnd(key) ? RangeControlKey.End : null;
            if (rangeKey is RangeControlKey rangeAction)
            {
                if (offeredKey is { } rangeOffer &&
                    !coordinator.IsFocusedKeyOfferCurrent(rangeOffer.Focus, rangeOffer.Attachment, rangeOffer.FocusRevision))
                    return true;
                var repeatBefore = coordinator.CaptureTextRepeatTarget();
                Control? rangeFocus = coordinator.FocusedControlForOwner;
                UiElement? rangeOwner = rangeFocus?.ResolveFocusedInputOwner() ?? rangeFocus;
                MovementRepeatTarget rangeRepeatTarget = rangeOwner?.GetMovementRepeatTarget(rangeAction) ??
                    MovementRepeatTarget.None;
                ControlCoordinator.DisableRevisionStamp? rangeDisableStamp = rangeRepeatTarget == MovementRepeatTarget.Owner
                    ? ControlCoordinator.CaptureUiElementDisableRevisionStamp(rangeOwner!) : null;
                if (coordinator.RouteFocusedRangeKey(rangeAction, false, shiftDown, controlDown, altDown, superDown))
                {
                    CancelRepeatForConsumedInput(resetCompose: publicPopup);
                    if (!publicPopup && rangeOwner is not null)
                        context.ArmMovementRepeat(this, coordinator, repeatBefore, key,
                            WaylandRepeatRoute.RangeKey, rangeOwner, null, rangeAction,
                            rangeRepeatTarget, rangeDisableStamp);
                    return true;
                }
                if (!IsCurrent()) return true;
            }

            bool composeCancelKey = context.Keymap.IsBackspace(key) || context.Keymap.IsDelete(key) ||
                context.Keymap.IsEscape(key) || context.Keymap.IsReturn(key) || context.Keymap.IsTab(key) ||
                context.Keymap.IsLeft(key) || context.Keymap.IsRight(key) || context.Keymap.IsUp(key) || context.Keymap.IsDown(key) ||
                context.Keymap.IsHome(key) || context.Keymap.IsEnd(key) || pageSymbol is 0xFF55 or 0xFF56;
            if (composeCancelKey && context.CancelPendingComposeForKey(this, key, coordinator))
            {
                context.CancelTextRepeat(this);
                return true;
            }

            if (!publicPopup && context.Keymap.IsEscape(key) && !shiftDown && !controlDown && !altDown && !superDown &&
                coordinator.OwnedPointerOperationEscapePressed())
            {
                CancelRepeatForConsumedInput();
                return true;
            }
            if (!publicPopup && context.Keymap.IsEscape(key) && !shiftDown && !controlDown && !altDown && !superDown)
            {
                if (ordinary?.TryHandleCancelButtonEscape(repeat: false) == true ||
                    ordinary is { IsOwnerModalChild: true } && ordinary.CloseOwnerModalChildOnEscape(repeat: false, dropDownModifiers))
                {
                    CancelRepeatForConsumedInput();
                    return true;
                }
                if (!IsCurrent()) return true;
            }

            if (control && !context.Keymap.HasAltModifier && !printableEditorLevelThreeText)
            {
                bool undoKey = context.Keymap.IsUndoKey(key);
                bool redoKey = context.Keymap.IsRedoKey(key);
                if (undoKey || redoKey)
                {
                    bool redo = redoKey || shift;
                    if (!publicPopup && window.OrdinaryWindow?.DispatchUndoRedo(redo) == true)
                    {
                        CancelRepeatForConsumedInput();
                        return true;
                    }
                    coordinator.HandleFocusedKey(redo ? EditorKey.Redo : EditorKey.Undo, repeat: false, shift,
                        control: true, context.Keymap.HasAltModifier, super, shortcut: true);
                    return true;
                }
                if (!context.Keymap.HasAltModifier && !context.Keymap.HasSuperModifier && coordinator.HasTextFocus)
                {
                    EditorKey? controlEditKey = context.Keymap.IsLeft(key) ? EditorKey.Left : context.Keymap.IsRight(key) ? EditorKey.Right :
                        context.Keymap.IsHome(key) ? EditorKey.Home : context.Keymap.IsEnd(key) ? EditorKey.End :
                        context.Keymap.IsBackspace(key) ? EditorKey.Backspace : context.Keymap.IsDelete(key) ? EditorKey.Delete : null;
                    if (controlEditKey is EditorKey controlValue)
                    {
                        if (offeredKey is { } controlOffer && controlOffer.Key == controlValue)
                            coordinator.HandlePreviouslyOfferedTextCommandFallback(controlOffer.Focus, controlOffer.Attachment,
                                controlOffer.FocusRevision, controlValue, shift, control: true, nativeSubmitIntent: null,
                                out _, out _, out _);
                        else
                            coordinator.HandleFocusedKey(controlValue, repeat: false, shift, control: true,
                                alt: false, super: false, shortcut: true);
                        return true;
                    }
                    return true;
                }
            }

            if (context.Keymap.IsTab(key) && !context.Keymap.HasShortcutModifier &&
                coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab, isRepeat: false,
                    context.Keymap.HasShiftModifier, context.Keymap.HasControlModifier,
                    context.Keymap.HasAltModifier, context.Keymap.HasSuperModifier, context.Keymap.IsBackTab(key)))
            {
                if (publicPopup) CancelRepeatForConsumedInput(resetCompose: false);
                return true;
            }

            if (coordinator.HasTextFocus)
            {
                if (context.Keymap.HasShortcutModifier && !(keymapTextAccepted && printableEditorLevelThreeText))
                    return true;
                if (context.Keymap.IsBackspace(key))
                {
                    var repeatBefore = coordinator.CaptureTextRepeatTarget();
                    bool handled = coordinator.HandleFocusedKey(EditorKey.Backspace, repeat: false, shift, control,
                        altDown, super, context.Keymap.HasShortcutModifier);
                    if (handled && !controlDown && !altDown && !superDown && !context.Keymap.HasLevelThreeModifier)
                        context.ArmTextRepeat(this, coordinator, repeatBefore, key, null, EditorKey.Backspace, shiftDown);
                    return true;
                }

                EditorKey? editKey = context.Keymap.IsLeft(key) ? EditorKey.Left : context.Keymap.IsRight(key) ? EditorKey.Right :
                    context.Keymap.IsUp(key) ? EditorKey.Up : context.Keymap.IsDown(key) ? EditorKey.Down :
                    context.Keymap.IsHome(key) ? EditorKey.Home : context.Keymap.IsEnd(key) ? EditorKey.End :
                    context.Keymap.IsDelete(key) ? EditorKey.Delete : context.Keymap.IsReturn(key) ? EditorKey.Enter : null;
                if (editKey is EditorKey editingCommand)
                {
                    var repeatBefore = coordinator.CaptureTextRepeatTarget();
                    NativeTextBoxSubmitIntent? submitIntent = context.Keymap.IsReturn(key)
                        ? new NativeTextBoxSubmitIntent(false, shiftDown, controlDown, altDown, superDown,
                            context.Keymap.HasLevelThreeModifier)
                        : null;
                    bool textCommandHandled;
                    bool defaultActionEligible;
                    bool originalFocusCurrent = true;
                    bool handled;
                    if (offeredKey is { } textOffer && textOffer.Key == editingCommand)
                        handled = coordinator.HandlePreviouslyOfferedTextCommandFallback(textOffer.Focus,
                            textOffer.Attachment, textOffer.FocusRevision, editingCommand, shift, control: false,
                            submitIntent, out _, out textCommandHandled, out defaultActionEligible, out originalFocusCurrent);
                    else
                        handled = coordinator.HandleFocusedKey(editingCommand, out _, out textCommandHandled,
                            out defaultActionEligible, repeat: false, shift, control: false, altDown, super,
                            context.Keymap.HasShortcutModifier, submitIntent);
                    if (!IsCurrent()) return true;
                    if (!publicPopup && editingCommand == EditorKey.Enter && textCommandHandled && originalFocusCurrent)
                        ordinary?.TryHandleDefaultButtonAfterTextEnter(defaultActionEligible);
                    if (handled && editingCommand != EditorKey.Enter && !controlDown && !altDown && !superDown &&
                        !context.Keymap.HasLevelThreeModifier)
                        context.ArmTextRepeat(this, coordinator, repeatBefore, key, null, editingCommand, shiftDown);
                    return publicPopup && editingCommand == EditorKey.Enter ? handled : true;
                }

                if (coordinator.HasTextBoxFocus)
                {
                    string text = TextForKeyOnce(coordinator);
                    if (text.Length != 0)
                    {
                        var repeatBefore = coordinator.CaptureTextRepeatTarget();
                        coordinator.InputText(text);
                        if (!IsCurrent()) return true;
                        if (!controlDown && !altDown && !superDown)
                            context.ArmTextRepeat(this, coordinator, repeatBefore, key, text, null, shiftDown);
                    }
                }
                else
                {
                    string text = TextForKeyOnce(coordinator);
                    if (text.Length != 0 && !text.Any(char.IsControl) && !text.Contains('\u2028') && !text.Contains('\u2029'))
                    {
                        var repeatBefore = coordinator.CaptureTextRepeatTarget();
                        coordinator.InputText(text);
                        if (!IsCurrent()) return true;
                        context.ArmTextRepeat(this, coordinator, repeatBefore, key, text, null, shiftDown);
                    }
                }
                return true;
            }

            if (!context.Keymap.HasShortcutModifier && !context.Keymap.IsSpace(key) && coordinator.HasTypeAheadFocus)
            {
                string text = TextForKeyOnce(coordinator);
                if (text.Length != 0) coordinator.TypeAheadText(text);
                return true;
            }
            if (context.Keymap.IsSpace(key))
            {
                if (spaceKey is not null || coordinator.HasMouseInteraction) return true;
                spaceKey = key;
                coordinator.SpacePressed(isRepeat: false, control: control, alt: context.Keymap.HasAltModifier, super: super);
                return true;
            }

            return false;
        }
        if (context.Keymap.HasPendingCompose && context.Keymap.HasShortcutModifier && !context.Keymap.HasLevelThreeModifier)
            context.ResetCompose();
        if (activePopupCoordinator is null && context.Keymap.IsF10(key) && !shiftDown && !controlDown && !altDown && !superDown &&
            ordinary?.HandleMenuBarAccess(repeat: false) == true)
        { CancelRepeatForConsumedInput(); return; }
        if (activePopupCoordinator is null && ordinary?.RouteMenuKey(menuKey, false, dropDownModifiers) == true)
        { CancelRepeatForConsumedInput(); return; }
        if (activePopupCoordinator is null && ordinary?.HandleMenuBarModeKey(menuKey, false, dropDownModifiers) == true)
        { CancelRepeatForConsumedInput(); return; }
        if (ordinary?.IsModalInputBlocked == true)
        {
            if (activePopupCoordinator is not null)
            {
                context.CancelTextRepeat(this);
                bool routed = ordinary.RoutePopupKey(dropDownKey, repeat: false, dropDownModifiers,
                    ordinaryRoute: (coordinator, _, _, _, _, _, _, stillCurrent) =>
                        RouteCoordinatorInput(coordinator, publicPopup: true, stillCurrent, offeredKey: null));
                if (routed)
                {
                    if (context.Keymap.IsEscape(key) || context.Keymap.IsTab(key)) context.ResetCompose();
                    return;
                }
            }
            else
            {
                if (dropDownKey == PopupKey.Other && !controlDown && !altDown && !superDown)
                {
                    string text = TextForKeyOnce();
                    if (text.Length != 0 && !text.Any(char.IsControl) &&
                        !text.Contains('\u2028') && !text.Contains('\u2029') && ordinary.RoutePopupText(text, false, dropDownModifiers))
                    { CancelRepeatForConsumedInput(); return; }
                }
                if (ordinary.RoutePopupKey(dropDownKey, repeat: false, dropDownModifiers))
                { CancelRepeatForConsumedInput(); return; }
            }
        }
        if (ordinary is { CanRouteOrdinaryKeyInput: false })
        { CancelRepeatForConsumedInput(); return; }
        if (ordinary?.HasEnterShortcutReleaseDebt == true && context.Keymap.IsReturn(key))
        { CancelRepeatForConsumedInput(); return; }
        EditorKey? focusedKey = context.Keymap.IsTab(key) ? EditorKey.Tab :
            context.Keymap.IsLeft(key) ? EditorKey.Left : context.Keymap.IsRight(key) ? EditorKey.Right :
            context.Keymap.IsUp(key) ? EditorKey.Up : context.Keymap.IsDown(key) ? EditorKey.Down :
            context.Keymap.IsHome(key) ? EditorKey.Home : context.Keymap.IsEnd(key) ? EditorKey.End :
            context.Keymap.IsReturn(key) ? EditorKey.Enter : context.Keymap.IsEscape(key) ? EditorKey.Escape :
            context.Keymap.FunctionNumber(key) == 2 ? EditorKey.F2 : null;
        bool focusedKeyHandled = false;
        ControlCoordinator? focusedRepeatCoordinator = null;
        ControlCoordinator.DisableRevisionStamp? focusedRepeatOwnerDisableStamp = null;
        MovementRepeatTarget focusedRepeatTarget = MovementRepeatTarget.None;
        (Control? Control, long AttachmentVersion, long FocusRevision, long InteractionGeneration,
            ControlCoordinator.DisableRevisionStamp? DisableStamp) focusedRepeatBefore = default;
        UiElement? focusedRepeatOwner = null;
        bool DeclinedFocusOfferIsCurrent()
        {
            if (focusedKeyOffer is not { } offer || ordinary?.Coordinator is not { } current ||
                current.KeyboardFocusRevisionForOwner != offer.FocusRevision ||
                !ReferenceEquals(current.FocusedControlForOwner, offer.Focus)) return false;
            return offer.Focus is null || current.IsFocusedKeyOfferCurrent(offer.Focus, offer.Attachment, offer.FocusRevision);
        }
        if (focusedKey is EditorKey ownerKey)
            window.HandleInput(c =>
            {
                Control? focused = c.FocusedControlForOwner;
                var repeatBefore = c.CaptureTextRepeatTarget();
                focusedKeyOffer = (ownerKey, focused, focused?.AttachmentVersion ?? 0,
                    c.KeyboardFocusRevisionForOwner);
                focusedRepeatOwner = focused?.ResolveFocusedInputOwner() ?? focused;
                focusedRepeatTarget = focused is not null && focusedRepeatOwner is not null
                    ? focusedRepeatOwner.GetMovementRepeatTarget(focused, ownerKey) : MovementRepeatTarget.None;
                if (focusedRepeatTarget == MovementRepeatTarget.Owner)
                    focusedRepeatOwnerDisableStamp = ControlCoordinator.CaptureUiElementDisableRevisionStamp(focusedRepeatOwner!);
                focusedKeyHandled = c.HandleFocusedKey(ownerKey, repeat: false,
                    shiftDown || ownerKey == EditorKey.Tab && context.Keymap.IsBackTab(key),
                    controlDown, altDown, superDown, context.Keymap.HasShortcutModifier, ownerOnly: true);
                if (focusedKeyHandled)
                {
                    focusedRepeatCoordinator = c;
                    focusedRepeatBefore = repeatBefore;
                }
            });
        if (focusedKeyHandled)
        {
            CancelRepeatForConsumedInput();
            if (focusedRepeatCoordinator is not null && focusedRepeatOwner is not null)
                context.ArmMovementRepeat(this, focusedRepeatCoordinator, focusedRepeatBefore, key,
                    WaylandRepeatRoute.FocusedKey, focusedRepeatOwner, focusedKey, null,
                    focusedRepeatTarget, focusedRepeatOwnerDisableStamp);
            return;
        }
        if (focusedKeyOffer is not null && !DeclinedFocusOfferIsCurrent())
        { CancelRepeatForConsumedInput(); return; }
        bool priorityCommandHandled = false;
        if (context.Keymap.IsReturn(key) || context.Keymap.IsEscape(key))
        {
            window.HandleInput(c => priorityCommandHandled = c.PriorityCommandKeyPressed(
                context.Keymap.IsReturn(key) ? EditorKey.Enter : EditorKey.Escape, false, shiftDown,
                context.Keymap.HasControlModifier, context.Keymap.HasAltModifier, context.Keymap.HasSuperModifier));
        }
        if (priorityCommandHandled) { CancelRepeatForConsumedInput(); return; }
        if (ordinary is not null && !context.Keymap.HasLevelThreeModifier && activeKeysym is 0x4C or 0x6C &&
            ordinary.PickerEditShortcutPressed(checked((char)activeKeysym), dropDownModifiers, repeat: false))
        { CancelRepeatForConsumedInput(); return; }
        char? controlSymbol = activeKeysym switch
        {
            0x2B or 0xFFAB => '+', // plus or keypad Add
            0x2D or 0xFFAD => '-', // minus or keypad Subtract
            0x30 or 0xFFB0 => '0', // zero or keypad zero (not keypad Insert)
            _ => null
        };
        if (ordinary is not null && controlSymbol is { } symbol && controlDown && !altDown && !superDown &&
            !context.Keymap.HasLevelThreeModifier &&
            ordinary.DispatchControlShortcut(symbol,
                UiKeyModifiers.Control | (shiftDown ? UiKeyModifiers.Shift : UiKeyModifiers.None), repeat: false))
        { CancelRepeatForConsumedInput(); return; }
        if (ordinary is not null && controlDown && !altDown && !superDown && !context.Keymap.HasLevelThreeModifier &&
            activeKeysym is >= 0x41 and <= 0x5A or >= 0x61 and <= 0x7A)
        {
            UiKeyModifiers letterModifiers = UiKeyModifiers.Control | (shiftDown ? UiKeyModifiers.Shift : UiKeyModifiers.None);
            if (ordinary.DispatchControlShortcut(checked((char)activeKeysym), letterModifiers, repeat: false))
            { CancelRepeatForConsumedInput(); return; }
        }
        int namedShortcut = context.Keymap.IsReturn(key) ? 13 :
            context.Keymap.IsEscape(key) ? 14 : context.Keymap.IsBackspace(key) ? 15 : 0;
        if (namedShortcut != 0 &&
            !shiftDown && !controlDown && !altDown && !superDown &&
            ordinary?.DispatchFunctionKey(namedShortcut, UiKeyModifiers.None, repeat: false) == true)
        { CancelRepeatForConsumedInput(); return; }
        if ((context.Keymap.IsF10(key) && shiftDown && !controlDown && !altDown && !superDown) ||
            (context.Keymap.IsMenuKey(key) && !controlDown && !altDown && !superDown))
        { CancelRepeatForConsumedInput(); ordinary?.TryOpenContextMenu(true, 0, 0); return; }
        int functionNumber = context.Keymap.FunctionNumber(key);
        if (functionNumber != 0 && ordinary is not null)
        {
            UiKeyModifiers modifiers = (context.Keymap.HasShiftModifier ? UiKeyModifiers.Shift : UiKeyModifiers.None) |
                (context.Keymap.HasControlModifier ? UiKeyModifiers.Control : UiKeyModifiers.None) |
                (context.Keymap.HasAltModifier ? UiKeyModifiers.Alt : UiKeyModifiers.None) |
                (context.Keymap.HasSuperModifier ? UiKeyModifiers.Super : UiKeyModifiers.None);
            if (ordinary.DispatchFunctionKey(functionNumber, modifiers, repeat: false))
            { CancelRepeatForConsumedInput(); return; }
        }
        if (ordinary?.HasCharacterShortcuts == true && !controlDown && !altDown && !superDown)
        {
            string text = TextForKeyOnce();
            if (text.Length == 1 && text[0] is >= '!' and <= '~' &&
                ordinary.DispatchCharacterShortcut(text[0], shiftDown ? UiKeyModifiers.Shift : UiKeyModifiers.None, repeat: false))
            { CancelRepeatForConsumedInput(); return; }
        }
        if (ordinary is { IsModalInputBlocked: false } &&
            ordinary.RoutePopupKey(dropDownKey, repeat: false, dropDownModifiers))
        { CancelRepeatForConsumedInput(); return; }
        bool composeCancelKey = context.Keymap.IsBackspace(key) || context.Keymap.IsDelete(key) ||
            context.Keymap.IsEscape(key) || context.Keymap.IsReturn(key) || context.Keymap.IsTab(key) ||
            context.Keymap.IsLeft(key) || context.Keymap.IsRight(key) || context.Keymap.IsUp(key) || context.Keymap.IsDown(key) ||
            context.Keymap.IsHome(key) || context.Keymap.IsEnd(key) || context.Keymap.KeysymForKey(key) is 0xFF55 or 0xFF56;
        if (composeCancelKey && context.CancelPendingComposeForKey(this, key))
        {
            context.CancelTextRepeat(this);
            return;
        }
        if (context.Keymap.IsReturn(key) && !shiftDown && !controlDown && !altDown && !superDown &&
            ordinary?.TryHandleDefaultButtonEnter(repeat: false, characterFollows: false) == true)
        { CancelRepeatForConsumedInput(); return; }
        window.HandleInput(c =>
        {
            RouteCoordinatorInput(c, publicPopup: false, stillCurrent: null, offeredKey: focusedKeyOffer);
        });
    });
    internal void KeyboardEnter(nint keys) => Safe(() => { context.ResetCompose(); keyboardFocused = true; heldKeys.Clear(); if (window.OrdinaryWindow?.IsOwnerModalInputBlocked != true) { window.HandleInput(c => c.SetKeyboardFocus(true)); window.OrdinaryWindow?.RestoreOwnerModalFocusIfEligible(); } var array = (WaylandProtocol.Array*)keys; for (nuint offset = 0; offset + 4 <= array->Size; offset += 4) heldKeys.Add(*(uint*)((byte*)array->Data + offset)); });
    internal void RestoreKeyboardFocus() => Safe(() => { context.ResetCompose(); keyboardFocused = true; if (window.OrdinaryWindow?.IsOwnerModalInputBlocked != true) { window.HandleInput(c => c.SetKeyboardFocus(true)); window.OrdinaryWindow?.RestoreOwnerModalFocusIfEligible(); } });
    internal void KeyboardLeave() => Safe(() => { context.ResetCompose(); keyboardFocused = false; context.NativeWindowKeyboardLost(this); window.OrdinaryWindow?.ClearMiddleClickAutoScrollEscapeKeyState(); window.OrdinaryWindow?.ClearPromptKeyReleaseDebtOnKeyboardFocusLoss(); window.OrdinaryWindow?.ClearFormActionKeyDebts(); CancelNativeInput(clearPointer: false, clearKeyboard: true); window.HandleInput(c => c.SetKeyboardFocus(false)); });
    internal void CancelKeyboard() => KeyboardLeave();
    internal void CancelInput() => Safe(() => CancelNativeInput(clearPointer: true, clearKeyboard: false));
    private void CancelNativeInput(bool clearPointer, bool clearKeyboard)
    {
        window.OrdinaryWindow?.CancelMiddleClickGesture();
        if (clearKeyboard) { context.CancelTextRepeat(this); context.ResetCompose(); }
        window.OrdinaryWindow?.CancelMenuInput(restoreFocus: false);
        window.DirectFrameInput?.CancelInput();
        if (clearKeyboard) { heldKeys.Clear(); spaceKey = null; }
        pressedButton = 0; pendingTitleMove = frameGesture = nativeFrameGesture = contentGesture = false; hasLastTitleClick = false;
        bool clearHover = clearPointer || pointerContent;
        pointerContent = false;
        if (clearPointer)
        {
            pointerInside = false; enterSerial = 0; context.Cursor?.Clear(0, 0);
        }
        bool suppressPromptLeave = clearHover && window.OrdinaryWindow?.IsPromptInputBlocked == true;
        window.HandleInput(c =>
        {
            c.CancelInput();
            if (clearHover && !suppressPromptLeave) c.PointerLeft();
        });
        dirty = true;
    }

    internal bool IsRepeatEligible(ControlCoordinator coordinator, uint key, uint keySymbol, bool isText,
        Control target, bool levelThreeText, bool shift, EditorKey? action, string? text)
    {
        if (!context.Keymap.IsRepeatable(key)) return false;
        UiWindow? ordinary = window.OrdinaryWindow;
        if (ordinary is null || !ordinary.IsTextRepeatCoordinatorCurrent(coordinator)) return false;
        bool publicPopup = ordinary.IsPublicPopupCoordinator(coordinator);

        bool comboEditor = IsComboBoxEditor(target);
        bool continuingSuggestions = comboEditor && action == EditorKey.Backspace &&
            ordinary.CanContinueSuggestionsEditorInput;
        if (ordinary.IsPromptInputBlocked && !continuingSuggestions) return false;
        if (!publicPopup && (ordinary.IsMenuInputBlocked || ordinary.IsModalInputBlocked) && !continuingSuggestions) return false;
        if (coordinator.HasInputInteraction || !coordinator.IsOrdinaryTextRepeatTarget(target, action)) return false;
        if (!publicPopup && action == EditorKey.Backspace && !context.Keymap.HasShiftModifier && !context.Keymap.HasControlModifier &&
            !context.Keymap.HasAltModifier && !context.Keymap.HasSuperModifier &&
            ordinary.DispatchFunctionKey(15, UiKeyModifiers.None, repeat: true)) return false;
        if (!isText)
        {
            if (context.Keymap.KeysymForKey(key) != keySymbol || context.Keymap.HasShortcutModifier ||
                context.Keymap.HasLevelThreeModifier || context.Keymap.HasShiftModifier != shift) return false;
            return action switch
            {
                EditorKey.Backspace => context.Keymap.IsBackspace(key),
                EditorKey.Delete => context.Keymap.IsDelete(key),
                EditorKey.Left => context.Keymap.IsLeft(key),
                EditorKey.Right => context.Keymap.IsRight(key),
                EditorKey.Up => context.Keymap.IsUp(key),
                EditorKey.Down => context.Keymap.IsDown(key),
                EditorKey.Home => context.Keymap.IsHome(key),
                EditorKey.End => context.Keymap.IsEnd(key),
                _ => false
            };
        }
        if (string.IsNullOrEmpty(text) || text.Any(char.IsControl) || text.Contains('\u2028') || text.Contains('\u2029')) return false;
        bool acceptsKeymapText = target.AcceptsKeymapText(context.Keymap.HasShortcutModifier,
            context.Keymap.HasLevelThreeModifier, context.Keymap.HasAltModifier, context.Keymap.HasSuperModifier,
            out bool usesLevelThree);
        if (!acceptsKeymapText || levelThreeText && !usesLevelThree) return false;
        return publicPopup || context.Keymap.HasShortcutModifier || text.Length != 1 ||
            text[0] is < '!' or > '~' || !ordinary.HasCharacterShortcut(text[0]);
    }

    internal bool IsMovementRepeatEligible(ControlCoordinator coordinator, uint key, uint keySymbol,
        long focusRevision, WaylandRepeatRoute route, UiElement? owner, EditorKey? action,
        RangeControlKey? rangeAction, MovementRepeatTarget movementTarget)
    {
        if (owner is null) return false;
        if (!context.Keymap.IsRepeatable(key) || context.Keymap.KeysymForKey(key) != keySymbol ||
            context.Keymap.HasShiftModifier || context.Keymap.HasShortcutModifier ||
            context.Keymap.HasLevelThreeModifier || context.Keymap.HasAltModifier || context.Keymap.HasSuperModifier)
            return false;
        if (coordinator.HasInputInteraction) return false;

        UiWindow? ordinary = window.OrdinaryWindow;
        if (ordinary is null || !ordinary.IsTextRepeatCoordinatorCurrent(coordinator) ||
            ordinary.IsOwnerModalInputBlocked || ordinary.IsPromptInputBlocked || ordinary.IsMenuInputBlocked ||
            ordinary.IsModalInputBlocked) return false;

        Control? currentFocus = coordinator.FocusedControlForOwner;
        if (currentFocus is null || coordinator.KeyboardFocusRevisionForOwner != focusRevision ||
            !coordinator.IsCurrentKeyboardTargetForOwner(currentFocus, currentFocus.AttachmentVersion))
            return false;

        UiElement currentOwner = currentFocus.ResolveFocusedInputOwner() ?? currentFocus;
        if (!ReferenceEquals(currentOwner, owner) || owner.IsDisposed) return false;
        MovementRepeatTarget currentMovementTarget = route switch
        {
            WaylandRepeatRoute.FocusedKey or WaylandRepeatRoute.PageNavigation when action is { } editorKey =>
                owner.GetMovementRepeatTarget(currentFocus, editorKey),
            WaylandRepeatRoute.RangeKey when rangeAction is { } rangeKey =>
                owner.GetMovementRepeatTarget(rangeKey),
            _ => MovementRepeatTarget.None
        };
        if (currentMovementTarget == MovementRepeatTarget.None || currentMovementTarget != movementTarget) return false;

        return route switch
        {
            WaylandRepeatRoute.FocusedKey when action is { } editorKey => KeyMatches(editorKey, key),
            WaylandRepeatRoute.RangeKey when rangeAction is { } rangeKey => RangeKeyMatches(rangeKey, key),
            WaylandRepeatRoute.PageNavigation when action is { } pageKey &&
                pageKey is (EditorKey.PageUp or EditorKey.PageDown) =>
                KeyMatches(pageKey, key),
            _ => false
        };
    }

    internal bool RepeatMovementInput(ControlCoordinator coordinator, UiElement owner, WaylandRepeatRoute route,
        long focusRevision, EditorKey? action, RangeControlKey? rangeAction,
        Func<long, bool> stillEligible, out long nextFocusRevision)
    {
        bool handled = false;
        long observedFocusRevision = focusRevision;
        window.HandleInput(current =>
        {
            if (!ReferenceEquals(current, coordinator)) return;
            if (current.KeyboardFocusRevisionForOwner != focusRevision) return;
            Control? focused = current.FocusedControlForOwner;
            UiElement? currentOwner = focused?.ResolveFocusedInputOwner() ?? focused;
            if (!ReferenceEquals(currentOwner, owner)) return;
            if (!stillEligible(focusRevision)) return;

            handled = route switch
            {
                WaylandRepeatRoute.FocusedKey when action is { } key =>
                    current.HandleFocusedKey(key, repeat: true, shift: false, control: false, alt: false, super: false,
                        shortcut: false, ownerOnly: true),
                WaylandRepeatRoute.RangeKey when rangeAction is { } key =>
                    current.RouteFocusedRangeKey(key, isRepeat: true, shift: false, control: false, alt: false, super: false),
                WaylandRepeatRoute.PageNavigation when action is { } key =>
                    current.KeyboardNavigationKeyPressed(key, isRepeat: true, shift: false, control: false,
                        alt: false, super: false),
                _ => false
            };
            if (handled) observedFocusRevision = current.KeyboardFocusRevisionForOwner;
        });
        nextFocusRevision = observedFocusRevision;
        return handled;
    }

    private bool RangeKeyMatches(RangeControlKey key, uint nativeKey) => key switch
    {
        RangeControlKey.Left => context.Keymap.IsLeft(nativeKey),
        RangeControlKey.Right => context.Keymap.IsRight(nativeKey),
        RangeControlKey.Up => context.Keymap.IsUp(nativeKey),
        RangeControlKey.Down => context.Keymap.IsDown(nativeKey),
        _ => false
    };

    private bool KeyMatches(EditorKey key, uint nativeKey) => key switch
    {
        EditorKey.Left => context.Keymap.IsLeft(nativeKey),
        EditorKey.Right => context.Keymap.IsRight(nativeKey),
        EditorKey.Up => context.Keymap.IsUp(nativeKey),
        EditorKey.Down => context.Keymap.IsDown(nativeKey),
        EditorKey.PageUp => context.Keymap.KeysymForKey(nativeKey) == 0xFF55,
        EditorKey.PageDown => context.Keymap.KeysymForKey(nativeKey) == 0xFF56,
        _ => false
    };

    private static bool IsComboBoxEditor(Control target) =>
        target is TextBox editor && editor.Parent is ComboBox combo && combo.OwnsInputPart(editor);

    internal bool IsRepeatRouteClear(ControlCoordinator coordinator, Control target, string? text, EditorKey? action)
    {
        UiWindow? ordinary = window.OrdinaryWindow;
        if (ordinary is null) return false;

        bool publicPopup = ordinary.IsPublicPopupCoordinator(coordinator);
        bool continuingSuggestions = IsComboBoxEditor(target) &&
            action == EditorKey.Backspace && ordinary.CanContinueSuggestionsEditorInput;
        bool modalRouteClear = publicPopup ||
            (!ordinary.IsMenuInputBlocked && !ordinary.IsModalInputBlocked) || continuingSuggestions;
        bool shortcutRouteClear = publicPopup || string.IsNullOrEmpty(text) || text.Length != 1 ||
            text[0] is < '!' or > '~' || !ordinary.HasCharacterShortcut(text[0]);
        return (!ordinary.IsPromptInputBlocked || continuingSuggestions) &&
            ordinary.IsTextRepeatCoordinatorCurrent(coordinator) && modalRouteClear && shortcutRouteClear;
    }

    internal bool RepeatTextInput(ControlCoordinator coordinator, Control target, long attachment, long focusRevision,
        long interactionGeneration, string? text, EditorKey? action, bool shift, Func<bool> nativeEligibility,
        ControlCoordinator.DisableRevisionStamp? disableStamp)
    {
        bool current = false;
        UiWindow? ordinary = window.OrdinaryWindow;
        if (ordinary?.IsPublicPopupCoordinator(coordinator) == true)
            return ordinary.RepeatPopupTextInput(coordinator, target, attachment, focusRevision,
                interactionGeneration, text, action, shift, nativeEligibility, disableStamp);
        window.HandleInput(c =>
        {
            if (ReferenceEquals(c, coordinator))
                current = c.RepeatTextInput(target, attachment, focusRevision, interactionGeneration, text, action, shift,
                    nativeEligibility, disableStamp);
        });
        return current;
    }
    internal void RemoveOutput(nint proxy) => enteredOutputs.Remove(proxy);
    internal void UpdateScale() => Safe(() =>
    {
        int next = context.Outputs.Values.Where(o => enteredOutputs.Contains(o.Proxy)).Select(o => o.Scale).DefaultIfEmpty(1).Max();
        if (surface == 0 || next == scale) return;
        scale = next; Request(surface, 8, args: [Arg.I(scale)]); dirty = true;
        UpdateCursor();
        window.OnGeometryChanged();
        nativeChild?.ParentGeometryChanged();
    });

    internal void AttachNativeChild(WaylandNativeChildAttachment attachment)
    {
        if (nativeChild is not null) throw new InvalidOperationException("This Wayland window already has a native child surface.");
        nativeChild = attachment;
    }

    internal void DetachNativeChild(WaylandNativeChildAttachment attachment)
    {
        if (ReferenceEquals(nativeChild, attachment)) nativeChild = null;
    }

    internal void InvalidateForChildTransition()
    {
        dirty = true;
        retryPaintAt = Environment.TickCount64;
        context.Wake();
    }

    internal void RunPosted() => posts.RunBatch(window.RunPosted);
    internal void AcknowledgePostWake() => posts.AcknowledgeWake(static () => { });
    internal void ThrowCallbackError() => WaylandCallbackFailure.ThrowIfCallbackFailed(window, callbackError);
    public void CaptureCallbackError(Exception error)
    {
        continuousDemand = false;
        dirty = false;
        window.CaptureNativeFailure(error);
        context.Wake();
    }
    private void CaptureSafeCallbackError(Exception error)
    {
        continuousDemand = false;
        dirty = false;
        WaylandCallbackFailure.CaptureSafeCallbackError(window, error);
        context.Wake();
    }
    public void SetContinuousRendering(bool enabled) { continuousDemand = enabled; if (enabled) { dirty = true; nextContinuousFrameAt = Environment.TickCount64; } }
    public void Destroy() { if (context.IsRetained) { posts.Stop(); return; } posts.Stop(); destroyPending = true; if (!inCallback) DestroyCore(); }
    private void DestroyCore()
    {
        if (context.IsRetained) return;
        if (destroyed) return;
        window.OnNativeDrawableChanged(false);
        destroyed = true;
        context.Detach(this);
        WaylandProtocol.Destroy(ref frameCallback, false); WaylandProtocol.Destroy(ref decoration); WaylandProtocol.Destroy(ref toplevel); WaylandProtocol.Destroy(ref shellSurface); WaylandProtocol.Destroy(ref surface);
        listeners.Dispose();
    }
    private nint Listen(nint proxy, params Delegate[] handlers) => listeners.Listen(proxy, handlers);
    private void Safe(Action action)
    {
        if (context.IsRetained) return;
        try
        {
            using var operation = new UiNativeClientOperation(window);
            inCallback = true;
            try { action(); }
            catch (Exception error)
            {
                if (window.OrdinaryWindow is null) callbackError ??= error;
                CaptureSafeCallbackError(error);
            }
            finally { inCallback = false; if (destroyPending) DestroyCore(); }
        }
        catch (Exception error)
        {
            try { CaptureSafeCallbackError(error); } catch { }
        }
    }
    public void Dispose()
    {
        if (context.IsRetained) { posts.Stop(); return; }
        if (disposed) return;
        disposed = true; posts.Stop();
        if (!destroyed) DestroyCore();
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void UintEvent(nint d,nint p,uint v);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void EmptyEvent(nint d,nint p);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void SurfaceOutput(nint d,nint p,nint output);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void SerialEvent(nint d,nint p,uint serial);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void ToplevelConfigure(nint d,nint p,int w,int h,nint states);
}
