using System.ComponentModel;
using System.Runtime.InteropServices;
using Gubb.Drawing;
using Gubb.Hosting;
using Gubb.Hosting.Win32;
using Gubb.Ui;

namespace Gubb.Proofs.Win32;

internal static class NativeCleanupLifetimeCheck
{
    internal static int Run()
    {
        int assertions = 0;
        assertions += RunWindowRetry();
        assertions += RunClassRetry();
        assertions += RunFailedOwnerTracking();
        assertions += RunUiContextRetry();
        assertions += RunTextResourceRetries();
        Console.WriteLine($"Native cleanup lifetime checks passed ({assertions} assertions; no HWND or native window calls).");
        return 0;
    }

    internal static int RunWindowRetry()
    {
        int assertions = 0;
        CheckWindowRetry(ref assertions);
        return assertions;
    }

    internal static int RunClassRetry()
    {
        int assertions = 0;
        CheckClassRetry(ref assertions);
        return assertions;
    }

    internal static int RunFailedOwnerTracking()
    {
        int assertions = 0;
        CheckFailedOwnerTracking(ref assertions);
        return assertions;
    }

    internal static int RunUiContextRetry()
    {
        int assertions = 0;
        CheckUiContextRetry(ref assertions);
        return assertions;
    }

    internal static int RunTextResourceRetries()
    {
        int assertions = 0;
        CheckTextResourceRetries(ref assertions);
        return assertions;
    }

    private static void CheckWindowRetry(ref int assertions)
    {
        nint hwnd = 0x1234;
        int destroyCalls = 0, isWindowCalls = 0;
        Exception? failure = Win32NativeContext.DestroyOwnedWindow(ref hwnd, _ =>
        {
            destroyCalls++;
            Marshal.SetLastPInvokeError(5);
            return false;
        }, _ => { isWindowCalls++; return true; }, "injected DestroyWindow failure");
        Check(failure is Win32Exception { NativeErrorCode: 5 }, "DestroyWindow failure code is preserved", ref assertions);
        Check(hwnd == 0x1234, "still-live HWND remains owned after failed destroy", ref assertions);

        failure = Win32NativeContext.DestroyOwnedWindow(ref hwnd, _ =>
        {
            destroyCalls++;
            if (destroyCalls == 2) { Marshal.SetLastPInvokeError(6); return false; }
            return true;
        },
            _ => { isWindowCalls++; return true; }, "injected DestroyWindow failure");
        Check(failure is Win32Exception { NativeErrorCode: 6 } && hwnd == 0x1234,
            "second DestroyWindow failure still retains the exact HWND", ref assertions);

        failure = Win32NativeContext.DestroyOwnedWindow(ref hwnd, _ => { destroyCalls++; return true; },
            _ => { isWindowCalls++; return true; }, "injected DestroyWindow failure");
        Check(failure is null && hwnd == 0, "successful retry clears the exact HWND", ref assertions);
        Check(destroyCalls == 3 && isWindowCalls == 2, "released HWND is not rechecked", ref assertions);

        hwnd = 0x5678;
        failure = Win32NativeContext.DestroyOwnedWindow(ref hwnd, _ =>
        {
            Marshal.SetLastPInvokeError(6);
            return false;
        }, _ => false, "injected DestroyWindow failure");
        Check(failure is null && hwnd == 0, "confirmed HWND absence retires the handle", ref assertions);
    }

    private static void CheckClassRetry(ref int assertions)
    {
        int calls = 0;
        bool registered = true;
        bool Unregister(string _, nint __)
        {
            calls++;
            if (calls <= 2) { Marshal.SetLastPInvokeError(calls == 1 ? 5 : 6); return false; }
            return true;
        }

        bool released = Win32NativeContext.UnregisterClassOrConfirmAbsent(Unregister, "injected.class", 1,
            "injected unregister failure", out Exception? failure);
        if (released) registered = false;
        Check(!released && registered && failure is Win32Exception { NativeErrorCode: 5 },
            "failed class unregister retains ownership and exact error", ref assertions);

        released = Win32NativeContext.UnregisterClassOrConfirmAbsent(Unregister, "injected.class", 1,
            "injected unregister failure", out failure);
        if (released) registered = false;
        Check(!released && registered && failure is Win32Exception { NativeErrorCode: 6 },
            "second class unregister failure still retains registration", ref assertions);

        released = Win32NativeContext.UnregisterClassOrConfirmAbsent(Unregister, "injected.class", 1,
            "injected unregister failure", out failure);
        if (released) registered = false;
        Check(released && !registered && failure is null && calls == 3,
            "class unregister retry releases the retained registration", ref assertions);

        released = Win32NativeContext.UnregisterClassOrConfirmAbsent((_, _) =>
        {
            Marshal.SetLastPInvokeError(1411);
            return false;
        }, "absent.class", 1, "class absent", out failure);
        Check(released && failure is null, "exact class absence is accepted", ref assertions);
    }

    private static void CheckUiContextRetry(ref int assertions)
    {
        var factory = new FailFastRenderFactory();
        var native = new RetryNativeContext();
        var context = new UiContext(native, new UiRendering(factory), new UiContextOptions(UiExitMode.Explicit));
        native.Reenter = context.Dispose;

        Exception? failure = Capture(context.Dispose);
        Check(failure is Win32Exception { NativeErrorCode: 5 } && native.DisposeCalls == 1,
            "first native cleanup failure is surfaced and reentrant Dispose does not recurse", ref assertions);
        Check(factory.CallCount == 0, "native cleanup retry does not invoke rendering", ref assertions);

        Exception? wrongThread = Task.Run(() => Capture(context.Dispose)).GetAwaiter().GetResult();
        Check(wrongThread is InvalidOperationException && native.DisposeCalls == 1,
            "wrong-thread cleanup retry is refused before native work", ref assertions);

        failure = Capture(context.Dispose);
        Check(failure is Win32Exception { NativeErrorCode: 6 } && native.DisposeCalls == 2 && native.HasPendingCleanup,
            "second native cleanup failure remains pending", ref assertions);
        failure = Capture(context.Dispose);
        Check(failure is null && native.DisposeCalls == 3 && !native.HasPendingCleanup,
            "owner-thread retry completes native cleanup", ref assertions);
        failure = Capture(context.Dispose);
        Check(failure is null && native.DisposeCalls == 3,
            "successful native cleanup is not retried", ref assertions);

        var loopNative = new RetryNativeContext { WakeFailuresRemaining = 1, DisposeFailuresRemaining = 0 };
        var loopContext = new UiContext(loopNative, new UiRendering(new FailFastRenderFactory()),
            new UiContextOptions(UiExitMode.Explicit));
        Exception? firstDispose = null;
        Exception? secondDispose = null;
        Exception? thirdDispose = null;
        bool exitProcessed = false;
        bool exitRequestedAfterDrain = false;
        loopNative.RunLoop = loop =>
        {
            firstDispose = Capture(loopContext.Dispose);
            secondDispose = Capture(loopContext.Dispose);
            thirdDispose = Capture(loopContext.Dispose);
            if (loop.ExitRequestPending)
            {
                loop.ProcessExitRequest();
                exitProcessed = loop.ShouldExitNow;
            }
            exitRequestedAfterDrain = loop.ShouldExitNow;
        };
        loopContext.Run();
        Check(firstDispose is InvalidOperationException && secondDispose is null && thirdDispose is null,
            "an in-loop Dispose retries the failed wake once and later Dispose is inert", ref assertions);
        Check(loopNative.WakeCalls == 2 && exitProcessed && exitRequestedAfterDrain &&
            loopNative.DisposeCalls == 1 && !loopNative.HasPendingCleanup,
            "the accepted retry exits the same loop and tears native state down exactly once", ref assertions);

        var callbackNative = new CompletedNativeContext();
        var callbackContext = new UiContext(callbackNative, new UiRendering(new FailFastRenderFactory()),
            new UiContextOptions(UiExitMode.Explicit));
        var callbackFailure = new InvalidOperationException("injected managed callback failure");
        callbackContext.CaptureFailure(callbackFailure);
        failure = Capture(callbackContext.Dispose);
        Check(ReferenceEquals(failure, callbackFailure) && callbackNative.DisposeCalls == 1,
            "managed callback error is preserved after native teardown", ref assertions);
        failure = Capture(callbackContext.Dispose);
        Check(ReferenceEquals(failure, callbackFailure) && callbackNative.DisposeCalls == 1,
            "repeat Dispose preserves callback error without repeating completed teardown", ref assertions);

        var retainedNative = new RetryNativeContext { HasPendingCleanup = true };
        var retainedContext = new UiContext(retainedNative, new UiRendering(new FailFastRenderFactory()),
            new UiContextOptions(UiExitMode.Explicit));
        retainedContext.RetainUntilProcessExit(new object(), new InvalidOperationException("uncertain GPU completion"));
        _ = Capture(retainedContext.Dispose);
        Check(retainedNative.RetainCalls == 1 && retainedNative.DisposeCalls == 0,
            "uncertain GPU completion remains retained without native cleanup retry", ref assertions);
    }

    private static void CheckFailedOwnerTracking(ref int assertions)
    {
        var owners = new Win32FailedCleanupOwners();
        object failedWindow = new(), healthyWindow = new();
        Check(!owners.HasUnresolvedOwners, "healthy windows do not create cleanup roots", ref assertions);

        owners.RegisterWindow(failedWindow);
        Check(owners.HasUnresolvedOwners && owners.WindowCount == 1 && owners.ContainsWindow(failedWindow),
            "a native cleanup failure retains its exact window owner", ref assertions);
        Check(!owners.ContainsWindow(healthyWindow), "unrelated healthy window is not recorded", ref assertions);

        owners.ReleaseWindow(healthyWindow);
        Check(owners.HasUnresolvedOwners && owners.WindowCount == 1 && owners.ContainsWindow(failedWindow),
            "releasing an unrelated window leaves the failure owner intact", ref assertions);
        owners.ReleaseWindow(failedWindow);
        Check(!owners.HasUnresolvedOwners && owners.WindowCount == 0,
            "successful retry removes the final cleanup root", ref assertions);

        owners.SetWakeWindowUnresolved(true);
        owners.RelinquishWakeWindow(classStillRegistered: true);
        Check(owners.HasUnresolvedOwners, "zero wake HWND still roots its registered class until unregister", ref assertions);
        owners.SetWakeClassUnresolved(false);
        Check(!owners.HasUnresolvedOwners, "wake class success clears the remaining root", ref assertions);
    }

    private static void CheckTextResourceRetries(ref int assertions)
    {
        int cacheCalls = 0, fontCalls = 0, dcCalls = 0;
        bool fontHandleCorrect = true, dcHandleCorrect = true;
        int fontError = 6;
        var operations = new GdiTextNativeOperations
        {
            CreateCompatibleDC = _ => 0x20,
            ScriptFreeCache = (ref nint cache) =>
            {
                cacheCalls++;
                if (cacheCalls == 1) return unchecked((int)0x80004005);
                cache = 0;
                return 0;
            },
            DeleteObject = handle =>
            {
                fontHandleCorrect &= handle == 0x30;
                fontCalls++;
                if (fontCalls == 1) { Marshal.SetLastPInvokeError(fontError); return false; }
                return true;
            },
            DeleteDC = handle =>
            {
                dcHandleCorrect &= handle == 0x20;
                dcCalls++;
                return true;
            }
        };
        var provider = new GdiTextShapingProvider(0x10, new GdiFontFamilyResolver(), operations);
        provider.AdoptFontForCleanupCheck(0x30, 0x40);

        Exception? failure = Capture(provider.Dispose);
        Check(failure is COMException { HResult: unchecked((int)0x80004005) },
            "ScriptFreeCache HRESULT is preserved", ref assertions);
        Check(cacheCalls == 1 && fontCalls == 0 && dcCalls == 1 && !provider.IsReleased,
            "cache failure keeps dependent font while independent DC retires", ref assertions);
        Check(fontHandleCorrect && dcHandleCorrect, "cleanup uses the exact original font and DC handles", ref assertions);

        failure = Capture(provider.Dispose);
        Check(failure is Win32Exception { NativeErrorCode: 6 }, "font deletion error is preserved on retry", ref assertions);
        Check(cacheCalls == 2 && fontCalls == 1 && dcCalls == 1 && !provider.IsReleased,
            "released cache and DC are skipped while the font remains owned", ref assertions);

        failure = Capture(provider.Dispose);
        Check(failure is null && provider.IsReleased, "font retry completes provider retirement", ref assertions);
        Check(cacheCalls == 2 && fontCalls == 2 && dcCalls == 1,
            "successful resources are not released twice", ref assertions);

        int independentDcCalls = 0;
        bool independentDcHandleCorrect = true;
        var dcFailureProvider = new GdiTextShapingProvider(0x11, new GdiFontFamilyResolver(), new GdiTextNativeOperations
        {
            CreateCompatibleDC = _ => 0x21,
            DeleteDC = handle =>
            {
                independentDcHandleCorrect &= handle == 0x21;
                independentDcCalls++;
                if (independentDcCalls == 1) { Marshal.SetLastPInvokeError(8); return false; }
                return true;
            }
        });
        failure = Capture(dcFailureProvider.Dispose);
        Check(failure is Win32Exception { NativeErrorCode: 8 } && !dcFailureProvider.IsReleased,
            "measurement DC failure preserves error and ownership", ref assertions);
        Check(independentDcHandleCorrect, "independent DC retry keeps its exact handle", ref assertions);
        failure = Capture(dcFailureProvider.Dispose);
        Check(failure is null && dcFailureProvider.IsReleased && independentDcCalls == 2,
            "measurement DC alone is retried after failure", ref assertions);
    }

    private static Exception? Capture(Action action)
    {
        try { action(); return null; }
        catch (Exception error) { return error; }
    }

    private static void Check(bool condition, string message, ref int assertions)
    {
        assertions++;
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class RetryNativeContext : IUiNativeContext
    {
        internal int DisposeCalls { get; private set; }
        internal int RetainCalls { get; private set; }
        internal Action? Reenter { get; set; }
        internal Action<IUiNativeLoopClient>? RunLoop { get; set; }
        internal int WakeFailuresRemaining { get; set; }
        internal int DisposeFailuresRemaining { get; set; } = 2;
        internal int WakeCalls { get; private set; }
        public bool HasPendingCleanup { get; set; } = true;
        public void Open(IUiNativeWindowClient window) => throw new InvalidOperationException("Unexpected native open.");
        public void Run(IUiNativeLoopClient context) => (RunLoop ?? throw new InvalidOperationException("Unexpected native run."))(context);
        public bool Wake()
        {
            WakeCalls++;
            if (WakeFailuresRemaining > 0) { WakeFailuresRemaining--; return false; }
            return true;
        }
        public void RetainUntilProcessExit() => RetainCalls++;
        public void Dispose()
        {
            DisposeCalls++;
            Reenter?.Invoke();
            if (DisposeFailuresRemaining > 0)
            {
                DisposeFailuresRemaining--;
                throw new Win32Exception(DisposeCalls == 1 ? 5 : 6, "injected cleanup failure");
            }
            HasPendingCleanup = false;
        }
    }

    private sealed class FailFastRenderFactory : IUiRenderFactory
    {
        internal int CallCount { get; private set; }
        private InvalidOperationException Unexpected() { CallCount++; return new("Rendering must not run during disposal retry."); }
        public void Validate(UiNativeTargetKind kind, UiFrameMode frame) => throw Unexpected();
        public void ValidatePreview(UiNativeTargetKind kind) => throw Unexpected();
        public void ValidatePreviewCompatible(IUiRenderFactory parentFactory, UiNativeTargetKind kind) => throw Unexpected();
        public IUiContentBinding PrepareContent(UiRoot root) => throw Unexpected();
        public IUiRenderSession Create(UiNativeTarget target, IUiContentBinding binding) => throw Unexpected();
        public IUiDirectRenderSession CreateDirect(UiNativeTarget target) => throw Unexpected();
        public IUiPreviewRenderSession CreatePreviewSession() => throw Unexpected();
    }

    private sealed class CompletedNativeContext : IUiNativeContext
    {
        internal int DisposeCalls { get; private set; }
        public void Open(IUiNativeWindowClient window) => throw new InvalidOperationException("Unexpected native open.");
        public void Run(IUiNativeLoopClient context) => throw new InvalidOperationException("Unexpected native run.");
        public bool Wake() => throw new InvalidOperationException("Unexpected native wake.");
        public void RetainUntilProcessExit() => throw new InvalidOperationException("Unexpected retain.");
        public void Dispose() => DisposeCalls++;
    }
}
