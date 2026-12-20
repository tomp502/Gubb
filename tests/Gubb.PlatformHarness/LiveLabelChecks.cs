using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Platform.Win32;
using Gubb.Styling;

internal static class LiveLabelChecks
{
    private static HostedLabelWindow CreateWindow(Label label, Action<LabelDrawing>? probe = null)
    {
        return HostedLabelWindow.Create(label, probe is null ? null : frame =>
        {
            if (frame.Controls[0].Drawing is not LabelDrawing drawing)
                throw new InvalidOperationException("The live-label frame did not contain a label drawing.");
            probe(drawing);
        });
    }
    private const uint WmClose = 0x0010;
    private const uint WmPaint = 0x000F;
    private const uint WmQuit = 0x0012;
    private const uint White = 0x00FFFFFF;
    private const uint ControlledBackground = 0x00342414;
    private const uint SwMinimize = 6;
    private const uint SwRestore = 9;
    private const int NullRegion = 1;
    private const int ClipScanAttempts = 3;
    private static readonly TimeSpan ClipRetryDelay = TimeSpan.FromMilliseconds(50);

    internal static void Run()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                RunOnWindowThread();
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        }) { IsBackground = true, Name = "Gubb live-label checks" };
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(30)))
        {
            throw new TimeoutException("The live-label checks did not finish within 30 seconds.");
        }

        if (failure is not null)
        {
            throw new InvalidOperationException("The live-label checks failed.", failure);
        }

        Console.WriteLine("Live label checks passed for updates, erasure, coalescing, minimize/restore, paint reentrancy, close, and detach.");
    }

    private static void RunOnWindowThread()
    {
        CheckFailedCreationDoesNotLeaveQuitMessage();

        var label = new Label
        {
            Text = "Initial live label",
            Foreground = RgbColor.White
        };
        label.LocalStyle.Set(StyleProperties.BackgroundColor, new RgbaColor(20, 36, 52, 255));
        int paintCount = 0;
        int paintDepth = 0;
        int maximumPaintDepth = 0;
        var snapshots = new List<LabelDrawing>();
        Action<LabelDrawing>? probeAction = null;
        HostedLabelWindow? window = null;
        void Probe(LabelDrawing snapshot)
        {
            paintCount++;
            int depth = ++paintDepth;
            maximumPaintDepth = Math.Max(maximumPaintDepth, depth);
            snapshots.Add(snapshot);
            try
            {
                Interlocked.Exchange(ref probeAction, null)?.Invoke(snapshot);
            }
            finally
            {
                paintDepth--;
            }
        }

        window = CreateWindow(label, Probe);
        try
        {
            nint handle = window.Handle;
            Require(handle != 0 && window.IsNativeWindow, "The live-label window was not created.");
            Require(snapshots.Count == 1 && snapshots[0].Text == "Initial live label", "Create did not capture and paint the initial label snapshot.");
            Require(HasPixel(handle, ControlledBackground), "The label fixture did not paint its controlled background.");
            Require(RightmostInkPixel(handle, White) >= 0, "The initial live label did not paint white glyph pixels in its label bounds.");

            // Font settings invalidate asynchronously; the next paint captures their current values.
            int before = paintCount;
            label.FontFamily = "Arial";
            label.FontSize = 30;
            Require(paintCount == before && GetUpdateRect(handle, 0, false), "Changing font configuration painted synchronously or failed to leave an update region pending.");

            label.Text = new string('W', 24);
            label.Foreground = new RgbColor(255, 32, 16);
            Require(paintCount == before && GetUpdateRect(handle, 0, false), "Idle setters painted synchronously or failed to leave an update region pending.");
            Update(window, handle);
            Require(paintCount == before + 1 && snapshots[^1].Text.Length == 24, "The pending long-text update did not paint once with the latest snapshot.");
            Require(snapshots[^1].FontFamily == "Arial" && snapshots[^1].FontSize == 30, "The live font configuration was not captured in the next snapshot.");
            Require(HasPixel(handle, 0x001020FF), "The updated foreground color was not visible in the client pixels.");
            Require(HasPixel(handle, ControlledBackground), "The label background did not remain visible behind the updated text.");
            int longRight = RightmostInkPixel(handle, 0x001020FF);
            Require(longRight >= 150, "The long label did not paint across the expected client region.");

            before = paintCount;
            label.Text = "I";
            label.Foreground = new RgbColor(255, 32, 16);
            label.Text = "I";
            Require(GetUpdateRect(handle, 0, false), "Assigning equal text or foreground cleared a real pending update.");
            Update(window, handle);
            Require(paintCount == before + 1 && snapshots[^1].Text == "I", "The short-text update did not use a fresh snapshot.");
            Require(HasPixel(handle, ControlledBackground), "The controlled background was not restored around the shorter text.");
            int shortRight = RightmostInkPixel(handle, 0x001020FF);
            Require(shortRight >= 0 && shortRight < longRight, "The short label did not erase the old long-text pixels.");

            before = paintCount;
            label.Text = string.Empty;
            Update(window, handle);
            Require(paintCount == before + 1 && snapshots[^1].Text.Length == 0, "The empty-text update did not use a fresh snapshot.");
            Require(HasPixel(handle, ControlledBackground), "Clearing the text did not leave the controlled background visible.");
            Require(RightmostInkPixel(handle, 0x001020FF) < 0, "Clearing the label left old foreground pixels in its label bounds.");

            before = paintCount;
            label.Text = string.Empty;
            Require(paintCount == before && !GetUpdateRect(handle, 0, false), "Assigning equal text created a redundant update region.");

            // Multiple idle changes coalesce in one pending region and paint only the final value.
            label.Text = "first";
            label.Text = "second";
            label.Text = "latest";
            Require(paintCount == before && GetUpdateRect(handle, 0, false), "Coalesced setters painted before the message pump ran.");
            Update(window, handle);
            Require(paintCount == before + 1 && snapshots[^1].Text == "latest", "Coalesced setters did not paint the latest value once.");

            // A label changed from the paint probe must retain the snapshot already captured for this frame.
            before = paintCount;
            probeAction = _ =>
            {
                int countDuringProbe = paintCount;
                label.Text = "from probe";
                label.Foreground = new RgbColor(40, 180, 220);
                Require(paintCount == countDuringProbe, "A setter synchronously entered another paint.");
                SendMessageW(handle, WmPaint, 0, 0);
            };
            InvalidateRect(handle, 0, true);
            Update(window, handle);
            Require(paintCount == before + 1 && snapshots[^1].Text == "latest", "The in-paint update replaced the snapshot already being painted.");
            Require(GetUpdateRect(handle, 0, false), "The nested WM_PAINT consumed the deferred update region.");
            PumpUntil(() => paintCount >= before + 2 && snapshots[^1].Text == "from probe", TimeSpan.FromSeconds(5), "the deferred in-paint update", window);
            Require(maximumPaintDepth == 1, "A nested WM_PAINT reentered the paint probe.");
            Require(HasPixel(handle, 0x00DCB428), "The in-paint foreground update was not applied on the follow-up paint.");

            // An invalidation while minimized stays pending until Windows makes the client drawable again.
            before = paintCount;
            Require(ShowWindow(handle, SwMinimize), "ShowWindow(SW_MINIMIZE) failed.");
            PumpUntil(() => IsIconic(handle), TimeSpan.FromSeconds(5), "the minimized window state", window);
            window.ThrowIfCallbackFailed();
            before = paintCount;
            bool dirtyWhileMinimized = GetUpdateRect(handle, 0, false);
            label.Text = "restored label";
            Require(paintCount == before && GetUpdateRect(handle, 0, false) == dirtyWhileMinimized, "A minimized label painted or changed the native update region.");
            ShowWindow(handle, SwRestore);
            PumpUntil(() => paintCount > before && snapshots[^1].Text == "restored label", TimeSpan.FromSeconds(5), "the restored label paint", window);

            // Reject a second attachment without disturbing the active window or its label.
            bool duplicateRejected = false;
            try
            {
                using HostedLabelWindow duplicate = CreateWindow(label);
            }
            catch (InvalidOperationException)
            {
                duplicateRejected = true;
            }

            Require(duplicateRejected, "A label attached to one window was attached to a second window.");
            label.Text = "after duplicate";
            Require(GetUpdateRect(handle, 0, false), "A failed duplicate attachment broke the original label's repaint callback.");
            Update(window, handle);
            Require(snapshots[^1].Text == "after duplicate", "The original window stopped observing its label after duplicate creation failed.");

            // Post a close from inside paint. It must run after the paint scope and must not trigger a follow-up paint.
            before = paintCount;
            probeAction = _ =>
            {
                label.Text = "closing update";
                Require(PostMessageW(handle, WmClose, 0, 0), "PostMessageW(WM_CLOSE) failed in the paint probe.");
                Require(window!.Handle == handle && window.IsNativeWindow, "A pending close destroyed the window before the paint scope unwound.");
            };
            InvalidateRect(handle, 0, true);
            Update(window, handle);
                Require(window!.Handle == handle, "The pending close ran synchronously inside the paint call.");
            PumpUntil(() => !window.IsNativeWindow, TimeSpan.FromSeconds(5), "the pending close", window);
            Require(!window.IsNativeWindow && paintCount == before + 1, "The pending close left the window alive or caused another paint.");
        }
        finally
        {
            window.Dispose();
        }

        CheckSynchronousCloseAndDispose();
        CheckDetachedLabel(label);
    }

    private static void CheckFailedCreationDoesNotLeaveQuitMessage()
    {
        var label = new Label { Text = "Retry label" };
        var injectedFailure = new InvalidOperationException("Injected startup paint failure.");
        bool failed = false;
        try
        {
            using HostedLabelWindow failedWindow = CreateWindow(label, _ => throw injectedFailure);
        }
        catch (Exception error) when (IsOnlyInjectedFailure(error, injectedFailure))
        {
            failed = true;
        }

        Require(failed, "A failed initial paint did not propagate its callback exception.");
        label.Text = "retry after failed create";
        Require(label.Text == "retry after failed create", "A failed create left its label attached.");

        // A failed first paint must not leave WM_QUIT in the shared test-thread queue.
        while (NativeMethods.PeekMessageW(out NativeMethods.Message message, 0, WmQuit, WmQuit, 1))
        {
            Require(message.Id != WmQuit, "A failed initial paint left a WM_QUIT message in the queue.");
        }

        using HostedLabelWindow retry = CreateWindow(label);
        Require(retry.Handle != 0, "The same label could not be attached after failed creation.");
        retry.Dispose();
    }

    private static void CheckSynchronousCloseAndDispose()
    {
        var label = new Label { Text = "Close test" };
        HostedLabelWindow? window = null;
        bool armed = false;
        bool closeDeferred = false;
        window = CreateWindow(label, _ =>
        {
            if (!armed)
            {
                return;
            }

            nint handle = window!.Handle;
            SendMessageW(handle, WmClose, 0, 0);
            closeDeferred = window.Handle == handle && IsWindow(handle);
        });
        try
        {
            armed = true;
            nint closeHandle = window.Handle;
            InvalidateRect(closeHandle, 0, true);
            UpdateWindow(closeHandle);
            window.ThrowIfCallbackFailed();
            Require(closeDeferred && !window.IsNativeWindow && !IsWindow(closeHandle), "Synchronous WM_CLOSE was not deferred until paint ended.");
        }
        finally
        {
            window.Dispose();
        }

        var disposeLabel = new Label { Text = "Dispose test" };
        HostedLabelWindow? disposeWindow = null;
        bool disposeArmed = false;
        bool disposeDeferred = false;
        disposeWindow = CreateWindow(disposeLabel, _ =>
        {
            if (!disposeArmed)
            {
                return;
            }

            nint handle = disposeWindow!.Handle;
            disposeWindow.Dispose();
            disposeDeferred = disposeWindow.Handle == handle && IsWindow(handle);
        });
        try
        {
            disposeArmed = true;
            nint disposeHandle = disposeWindow.Handle;
            InvalidateRect(disposeHandle, 0, true);
            UpdateWindow(disposeHandle);
            disposeWindow.ThrowIfCallbackFailed();
            Require(disposeDeferred && !disposeWindow.IsNativeWindow && !IsWindow(disposeHandle), "Dispose during paint was not deferred until paint ended.");
        }
        finally
        {
            disposeWindow.Dispose();
        }
    }

    private static void CheckDetachedLabel(Label label)
    {
        Exception? error = null;
        var worker = new Thread(() =>
        {
            try
            {
                Require(label.Text == "closing update", "The detached label did not retain its last text.");
                label.Text = "worker update";
                Require(label.Text == "worker update", "The detached label could not be changed from a worker thread.");
            }
            catch (Exception exception)
            {
                error = exception;
            }
        });
        worker.Start();
        Require(worker.Join(TimeSpan.FromSeconds(5)), "The detached-label worker did not finish.");
        if (error is not null)
        {
            throw new InvalidOperationException("The detached label was not available to a worker thread.", error);
        }
    }

    private static void PumpUntil(Func<bool> condition, TimeSpan timeout, string description, HostedLabelWindow? window = null)
    {
        var timer = Stopwatch.StartNew();
        while (!condition() && timer.Elapsed < timeout)
        {
            if (NativeMethods.PeekMessageW(out NativeMethods.Message message, 0, 0, 0, 1))
            {
                if (message.Id == WmQuit)
                {
                    throw new InvalidOperationException("Unexpected WM_QUIT while pumping live-label checks.");
                }

                NativeMethods.TranslateMessage(ref message);
                NativeMethods.DispatchMessageW(ref message);
                window?.ThrowIfCallbackFailed();
            }
            else
            {
                Thread.Yield();
            }
        }

        if (!condition())
        {
            throw new TimeoutException($"Timed out waiting for {description}.");
        }
    }

    private static void Update(HostedLabelWindow window, nint handle)
    {
        UpdateWindow(handle);
        window.ThrowIfCallbackFailed();
    }

    private static bool HasPixel(nint window, uint expected)
    {
        return ScanPixels(window, (_, _, color) => color == expected).Matched;
    }

    private static int RightmostInkPixel(nint window, uint expectedColor)
    {
        PixelScanResult scan = ScanPixels(window, (_, _, color) => IsNearColour(color, expectedColor), findRightmostMatch: true);
        return scan.RightmostMatch;
    }

    private static PixelScanResult ScanPixels(nint window, Func<int, int, uint, bool> match, bool findRightmostMatch = false)
    {
        if (!GetClientRect(window, out Rect client))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "GetClientRect failed in live-label checks.");
        }

        uint dpi = GetDpiForWindow(window);
        if (dpi == 0)
        {
            dpi = 96;
        }

        int scale = (int)dpi;
        int left = (24 * scale + 48) / 96;
        int top = left;
        int right = Math.Min(client.Right, (776 * scale + 48) / 96);
        int bottom = Math.Min(client.Bottom, (476 * scale + 48) / 96);
        string? unavailableClip = null;
        for (int attempt = 0; attempt < ClipScanAttempts; attempt++)
        {
            try
            {
                return ScanPixelsOnce(window, client, dpi, left, top, right, bottom, match, findRightmostMatch);
            }
            catch (ClientClipUnavailableException exception)
            {
                unavailableClip = exception.Message;
                if (attempt + 1 < ClipScanAttempts)
                {
                    Thread.Sleep(ClipRetryDelay);
                }
            }
        }

        throw new InvalidOperationException(
            $"The live-label pixel scan could not read the client clip after {ClipScanAttempts} fresh-DC attempts; " +
            $"the desktop clip remained unavailable. Last observation: {unavailableClip}");
    }

    private static PixelScanResult ScanPixelsOnce(nint window, Rect client, uint dpi, int left, int top,
        int right, int bottom,
        Func<int, int, uint, bool> match, bool findRightmostMatch)
    {
        nint dc = GetDC(window);
        if (dc == 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "GetDC failed in live-label checks.");
        }

        try
        {
            bool matched = false;
            int rightmostMatch = -1;
            for (int y = top; y < bottom; y++)
            {
                for (int x = left; x < right; x++)
                {
                    uint color = GetPixel(dc, x, y);
                    if (color == uint.MaxValue)
                    {
                        int pixelError = Marshal.GetLastPInvokeError();
                        int clipStatus = GetClipBox(dc, out Rect clip);
                        int clipError = Marshal.GetLastPInvokeError();
                        bool pointVisible = PtVisible(dc, x, y);
                        int visibilityError = Marshal.GetLastPInvokeError();
                        bool hasWindowBounds = GetWindowRect(window, out Rect windowBounds);
                        int boundsError = Marshal.GetLastPInvokeError();
                        bool minimised = IsIconic(window);
                        string actualWindowBounds = hasWindowBounds ? Format(windowBounds) : $"unavailable(error={boundsError})";
                        string actualClip = clipStatus != 0 ? $"status={clipStatus}, bounds={Format(clip)}" : $"status={clipStatus}, error={clipError}";
                        string diagnostic =
                            $"at ({x},{y}); client={Format(client)}, dpi={dpi}, clip={actualClip}, " +
                            $"PtVisible={pointVisible} (error={visibilityError}), window={actualWindowBounds}, minimised={minimised}, " +
                            $"GetPixelError={pixelError}";
                        if (pixelError == 0 && clipStatus == NullRegion && !pointVisible && !minimised)
                        {
                            throw new ClientClipUnavailableException(diagnostic);
                        }

                        throw new Win32Exception(pixelError,
                            $"GetPixel failed in live-label checks; {diagnostic}.");
                    }

                    if (match(x, y, color))
                    {
                        matched = true;
                        rightmostMatch = Math.Max(rightmostMatch, x);
                        if (!findRightmostMatch)
                        {
                            return new PixelScanResult(true, rightmostMatch);
                        }
                    }
                }
            }

            return new PixelScanResult(matched, rightmostMatch);
        }
        finally
        {
            ReleaseDC(window, dc);
        }
    }

    private static bool IsNearColour(uint actual, uint expected)
    {
        const int tolerance = 32;
        return Math.Abs((int)(actual & 0xFF) - (int)(expected & 0xFF)) <= tolerance &&
            Math.Abs((int)((actual >> 8) & 0xFF) - (int)((expected >> 8) & 0xFF)) <= tolerance &&
            Math.Abs((int)((actual >> 16) & 0xFF) - (int)((expected >> 16) & 0xFF)) <= tolerance;
    }

    private readonly record struct PixelScanResult(bool Matched, int RightmostMatch);

    private sealed class ClientClipUnavailableException(string message) : Exception(message) { }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static string Format(Rect rect) => $"[{rect.Left},{rect.Top},{rect.Right},{rect.Bottom}]";

    private static bool IsOnlyInjectedFailure(Exception error, Exception injectedFailure)
    {
        if (ReferenceEquals(error, injectedFailure)) return true;
        if (error is AggregateException aggregate)
            return aggregate.InnerExceptions.Count != 0 && aggregate.InnerExceptions.All(inner => IsOnlyInjectedFailure(inner, injectedFailure));
        return error.InnerException is { } innerException && IsOnlyInjectedFailure(innerException, injectedFailure);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        internal int Left;
        internal int Top;
        internal int Right;
        internal int Bottom;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InvalidateRect(nint window, nint rect, [MarshalAs(UnmanagedType.Bool)] bool erase);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateWindow(nint window);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetUpdateRect(nint window, nint rect, [MarshalAs(UnmanagedType.Bool)] bool erase);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SendMessageW(nint window, uint message, nuint wParam, nint lParam);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(nint window, uint message, nuint wParam, nint lParam);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(nint window);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(nint window);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(nint window, uint command);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(nint window, out Rect rect);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out Rect rect);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint window);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint GetDC(nint window);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int ReleaseDC(nint window, nint deviceContext);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern uint GetPixel(nint deviceContext, int x, int y);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern int GetClipBox(nint deviceContext, out Rect rect);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PtVisible(nint deviceContext, int x, int y);
}
