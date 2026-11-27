using Gubb.Testing.Protocol;
using static Gubb.Testing.Win32TestDesktop;

namespace Gubb.Testing;

internal sealed class WslgProjection
{
    private static readonly TimeSpan ObservationInterval = TimeSpan.FromMilliseconds(25);
    // Allow a surface-unit rounding difference. Clicks use the exact delivered point.
    private const double SurfacePointTolerance = 1 + 1 / 256d;
    private readonly List<WslgProjectionProbe> _probes = [];

    private WslgProjection(string marker, string distribution, WindowClient native, TestingWindow window, TestingWaylandObservation wayland)
    {
        Marker = marker;
        Distribution = distribution;
        Native = native;
        Window = window;
        Wayland = wayland;
    }

    internal string Marker { get; }
    internal string Distribution { get; }
    internal WindowClient Native { get; }
    internal TestingWindow Window { get; }
    internal TestingWaylandObservation Wayland { get; }
    internal IReadOnlyList<WslgProjectionProbe> Probes => _probes;

    internal static WindowClient? FindVisible(string marker, string distribution)
    {
        if (marker.Length != 32 || marker.Any(character => character is not (>= '0' and <= '9' or >= 'a' and <= 'f')))
            throw new ArgumentException("A WSLg launch marker must be 32 lowercase hexadecimal characters.", nameof(marker));
        ArgumentException.ThrowIfNullOrWhiteSpace(distribution);
        if (distribution.Contains('(') || distribution.Contains(')') || distribution.Contains('\0'))
            throw new ArgumentException("A WSL distribution name cannot contain title delimiters.", nameof(distribution));
        return FindVisibleWindowByTitles([marker, marker + " (" + distribution + ")"]);
    }

    internal static async Task<WslgProjection> CalibrateAsync(string marker, string distribution, WindowClient native, TestingObservation ready,
        Func<TestingRequest, CancellationToken, Task<TestingObservation>> observe,
        Action<WindowClient, PixelPoint, CancellationToken> movePointer, CancellationToken token)
    {
        if (ready is not { Status: "ok", Window: { } initialWindow, Wayland: { } initialWayland })
            throw new InvalidOperationException("The launched application did not report a ready Wayland window.");
        VerifyWaylandIdentity(marker, initialWayland, initialWayland);
        VerifyProjection(marker, distribution, native);

        // Foreground activation can cause a configure. Use the current geometry after activation.
        TestingObservation current;
        do
        {
            token.ThrowIfCancellationRequested();
            current = await observe(new TestingRequest(), token).ConfigureAwait(false);
            VerifyWaylandIdentity(marker, initialWayland, current.Wayland);
            VerifyProjection(marker, distribution, native);
            if (current.Status == "not-ready") await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        } while (current.Status == "not-ready");

        if (current is not { Status: "ok", Window: { } window, Wayland: { } wayland } ||
            !string.Equals(initialWindow.Id, window.Id, StringComparison.Ordinal))
            throw new InvalidOperationException("The ready Wayland window identity changed before calibration.");
        VerifyGeometry(window, wayland.Geometry);

        var projection = new WslgProjection(marker, distribution, native, window, wayland);
        projection.VerifyCurrentObservation(current);
        PixelPoint[] points =
        [
            projection.ClientPoint(window.ContentWidth * 0.25, window.ContentHeight * 0.25),
            projection.ClientPoint(window.ContentWidth * 0.75, window.ContentHeight * 0.45),
            projection.ClientPoint(window.ContentWidth * 0.45, window.ContentHeight * 0.75)
        ];
        for (int i = 1; i < points.Length; i++)
            for (int j = 0; j < i; j++)
                if (Math.Abs(points[i].X - points[j].X) * (double)wayland.Geometry.SurfaceWidth / native.Width <=
                        2 * SurfacePointTolerance ||
                    Math.Abs(points[i].Y - points[j].Y) * (double)wayland.Geometry.SurfaceHeight / native.Height <=
                        2 * SurfacePointTolerance)
                    throw new InvalidOperationException("The WSLg client is too small for three separated calibration points.");
        if (ReadPointerPosition() == projection.ScreenPoint(points[0]))
            (points[0], points[1]) = (points[1], points[0]);

        long after = wayland.InputSequence;
        foreach (PixelPoint point in points)
        {
            MotionObservation result = await projection.MoveAndObserveAsync(point, after, observe, movePointer, token).ConfigureAwait(false);
            projection._probes.Add(new WslgProjectionProbe(point, projection.ScreenPoint(point), result.Motion));
            after = result.Observation.Wayland!.InputSequence;
        }
        return projection;
    }

    internal void VerifyCurrentProjection() => VerifyProjection(Marker, Distribution, Native);

    internal void VerifyCurrentObservation(TestingObservation observation, bool requireUnblocked = true)
    {
        VerifyWaylandIdentity(Marker, Wayland, observation.Wayland);
        if (observation.Wayland!.Geometry != Wayland.Geometry)
            ThrowChangedGeometry(Wayland.Geometry, observation.Wayland.Geometry);
        if (observation.Window is not { } current)
        {
            if (observation.Status == "not-ready") return;
            throw Changed("Gubb.Window", "present", observation.Status);
        }
        if (current.Id != Window.Id) throw ChangedIdentity("Gubb.Window.Id");
        if (current.Handle != Window.Handle) throw Changed("Gubb.Window.Handle", Window.Handle, current.Handle);
        if (current.Host != Window.Host) throw Changed("Gubb.Window.Host", Window.Host, current.Host);
        if (current.Renderer != Window.Renderer) throw Changed("Gubb.Window.Renderer", Window.Renderer, current.Renderer);
        if (current.Frame != Window.Frame) throw Changed("Gubb.Window.Frame", Window.Frame, current.Frame);
        if (current.Scale != Window.Scale) throw Changed("Gubb.Window.Scale", Window.Scale, current.Scale);
        if (current.Revision != Window.Revision) throw Changed("Gubb.Window.Revision", Window.Revision, current.Revision);
        if (current.ContentX != Window.ContentX) throw Changed("Gubb.Window.ContentX", Window.ContentX, current.ContentX);
        if (current.ContentY != Window.ContentY) throw Changed("Gubb.Window.ContentY", Window.ContentY, current.ContentY);
        if (current.ContentWidth != Window.ContentWidth) throw Changed("Gubb.Window.ContentWidth", Window.ContentWidth, current.ContentWidth);
        if (current.ContentHeight != Window.ContentHeight) throw Changed("Gubb.Window.ContentHeight", Window.ContentHeight, current.ContentHeight);
        if (current.PixelWidth != Window.PixelWidth) throw Changed("Gubb.Window.PixelWidth", Window.PixelWidth, current.PixelWidth);
        if (current.PixelHeight != Window.PixelHeight) throw Changed("Gubb.Window.PixelHeight", Window.PixelHeight, current.PixelHeight);
        if (requireUnblocked && current.InputBlocked)
            throw Changed("Gubb.Window.InputBlocked", false, true);
    }

    private static InvalidOperationException Changed(string field, object? expected, object? observed) =>
        new($"The WSLg projection changed at {field}: expected {Bound(expected)}, observed {Bound(observed)}.");

    private static InvalidOperationException ChangedIdentity(string field) =>
        new($"The WSLg projection changed at {field}; the exact identity no longer matches.");

    private static void ThrowChangedGeometry(TestingWaylandGeometry expected, TestingWaylandGeometry observed)
    {
        if (expected.ConfigureGeneration != observed.ConfigureGeneration)
            throw Changed("Wayland.Geometry.ConfigureGeneration", expected.ConfigureGeneration, observed.ConfigureGeneration);
        if (expected.SurfaceWidth != observed.SurfaceWidth)
            throw Changed("Wayland.Geometry.SurfaceWidth", expected.SurfaceWidth, observed.SurfaceWidth);
        if (expected.SurfaceHeight != observed.SurfaceHeight)
            throw Changed("Wayland.Geometry.SurfaceHeight", expected.SurfaceHeight, observed.SurfaceHeight);
        if (expected.BufferScale != observed.BufferScale)
            throw Changed("Wayland.Geometry.BufferScale", expected.BufferScale, observed.BufferScale);
        if (expected.ContentX != observed.ContentX)
            throw Changed("Wayland.Geometry.ContentX", expected.ContentX, observed.ContentX);
        if (expected.ContentY != observed.ContentY)
            throw Changed("Wayland.Geometry.ContentY", expected.ContentY, observed.ContentY);
        if (expected.ContentWidth != observed.ContentWidth)
            throw Changed("Wayland.Geometry.ContentWidth", expected.ContentWidth, observed.ContentWidth);
        if (expected.ContentHeight != observed.ContentHeight)
            throw Changed("Wayland.Geometry.ContentHeight", expected.ContentHeight, observed.ContentHeight);
        if (expected.ViewportWidth != observed.ViewportWidth)
            throw Changed("Wayland.Geometry.ViewportWidth", expected.ViewportWidth, observed.ViewportWidth);
        if (expected.ViewportHeight != observed.ViewportHeight)
            throw Changed("Wayland.Geometry.ViewportHeight", expected.ViewportHeight, observed.ViewportHeight);
        if (expected.ViewportX != observed.ViewportX)
            throw Changed("Wayland.Geometry.ViewportX", expected.ViewportX, observed.ViewportX);
        if (expected.ViewportY != observed.ViewportY)
            throw Changed("Wayland.Geometry.ViewportY", expected.ViewportY, observed.ViewportY);
        throw new InvalidOperationException("The WSLg projection geometry changed after calibration.");
    }

    private static string Bound(object? value)
    {
        string text = Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "null";
        return text.Length <= 64 ? text : text[..61] + "...";
    }

    internal async Task<WslgConfirmedClick> ConfirmClickAsync(string id, TestingObservation selected,
        Func<TestingRequest, CancellationToken, Task<TestingObservation>> observe,
        Action<WindowClient, PixelPoint, CancellationToken> movePointer, CancellationToken token,
        TestingRequest? exactRequestBase = null)
    {
        VerifyCurrentObservation(selected);
        if (selected is not { Status: "ok", Element: { Enabled: true, Visible: true, HitX: double x, HitY: double y } target } ||
            !string.Equals(id, target.Id, StringComparison.Ordinal))
            throw new InvalidOperationException("The selected Gubb element has no eligible click point.");

        PixelPoint point = ClientPoint(x, y);
        PixelPoint screen = ScreenPoint(point);
        long after = selected.Wayland!.InputSequence;
        if (ReadPointerPosition() == screen)
        {
            // A move to the current cursor position need not produce a Wayland event.
            PixelPoint spare = _probes.First(probe => probe.Client != point).Client;
            MotionObservation reset = await MoveAndObserveAsync(spare, after, observe, movePointer, token).ConfigureAwait(false);
            after = reset.Observation.Wayland!.InputSequence;
        }

        MotionObservation moved = await MoveAndObserveAsync(point, after, observe, movePointer, token).ConfigureAwait(false);
        double hitX = moved.Motion.ContentX!.Value - Wayland.Geometry.ViewportX;
        double hitY = moved.Motion.ContentY!.Value - Wayland.Geometry.ViewportY;
        after = moved.Observation.Wayland!.InputSequence;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            TestingRequest exactRequest = exactRequestBase is null
                ? new TestingRequest(id, hitX, hitY) { AfterInputSequence = after }
                : exactRequestBase with { Id = id, X = hitX, Y = hitY, AfterInputSequence = after };
            TestingObservation exact = await observe(exactRequest, token)
                .ConfigureAwait(false);
            VerifyCurrentObservation(exact);
            foreach (TestingWaylandInputReceipt receipt in ReadBatch(exact, after))
            {
                if (receipt.Kind is "pointer-leave" or "pointer-button" or "pointer-axis" or "keyboard-enter" or "keyboard-leave" or "keyboard-key" ||
                    (receipt.Kind is "pointer-enter" or "pointer-motion") &&
                    (receipt.ContentX != hitX + Wayland.Geometry.ViewportX ||
                     receipt.ContentY != hitY + Wayland.Geometry.ViewportY))
                    throw new InvalidOperationException("Physical input changed during the exact WSLg hit recheck.");
            }
            if (exact.Status == "not-ready")
            {
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }
            if (exact is not { Status: "ok", Window: { } current, Wayland.PointerEntered: true,
                    Element: { Enabled: true, Visible: true } hit } ||
                current.PointerX != hitX || current.PointerY != hitY || hit.HitX != hitX || hit.HitY != hitY ||
                hit.Id != target.Id || hit.Kind != target.Kind || hit.Scope != target.Scope ||
                hit.Left != target.Left || hit.Top != target.Top || hit.Width != target.Width || hit.Height != target.Height)
                throw new InvalidOperationException("The delivered Wayland point no longer hits the selected Gubb element.");

            VerifyCurrentProjection();
            VerifyPointerAt(Native.Handle, Native.ProcessId, screen);
            return new WslgConfirmedClick(screen, hitX, hitY, exact.Wayland!.InputSequence, moved.Motion, exact);
        }
    }

    private async Task<MotionObservation> MoveAndObserveAsync(PixelPoint client, long after,
        Func<TestingRequest, CancellationToken, Task<TestingObservation>> observe,
        Action<WindowClient, PixelPoint, CancellationToken> movePointer, CancellationToken token)
    {
        PixelPoint screen = ScreenPoint(client);
        VerifyCurrentProjection();
        token.ThrowIfCancellationRequested();
        movePointer(Native, screen, token);
        double expectedX = client.X * (double)Wayland.Geometry.SurfaceWidth / Native.Width;
        double expectedY = client.Y * (double)Wayland.Geometry.SurfaceHeight / Native.Height;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            VerifyCurrentProjection();
            VerifyPointerAt(Native.Handle, Native.ProcessId, screen);
            TestingObservation observed = await observe(new TestingRequest { AfterInputSequence = after }, token)
                .ConfigureAwait(false);
            VerifyCurrentObservation(observed);
            TestingWaylandInputReceipt? latestPoint = null;
            foreach (TestingWaylandInputReceipt receipt in ReadBatch(observed, after))
            {
                if (receipt.Kind is "pointer-button" or "keyboard-key")
                    throw new InvalidOperationException("Physical input changed while observing the WSLg pointer move.");
                if (receipt.Kind is "pointer-enter" or "pointer-motion") latestPoint = receipt;
                if (receipt.Kind == "pointer-leave") latestPoint = null;
            }
            if (observed is { Status: "ok", Window: { } window, Wayland.PointerEntered: true } &&
                latestPoint is { FixedX: int fx, FixedY: int fy, ContentX: double cx, ContentY: double cy,
                    InsideNativeContent: true, InsideViewport: true } motion &&
                Math.Abs(fx / 256d - expectedX) <= SurfacePointTolerance &&
                Math.Abs(fy / 256d - expectedY) <= SurfacePointTolerance &&
                cx == fx / 256d - Wayland.Geometry.ContentX && cy == fy / 256d - Wayland.Geometry.ContentY &&
                window.PointerX == cx - Wayland.Geometry.ViewportX &&
                window.PointerY == cy - Wayland.Geometry.ViewportY)
            {
                VerifyCurrentProjection();
                VerifyPointerAt(Native.Handle, Native.ProcessId, screen);
                return new MotionObservation(observed, motion);
            }
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    internal TestingWaylandInputReceipt[] ReadBatch(TestingObservation observation, long after)
    {
        if (observation.Wayland is not { Input: { Status: "ok" } batch } wayland)
            throw new InvalidOperationException($"The Wayland input receipt cursor is unavailable ({observation.Wayland?.Input?.Status ?? "absent"}).");
        if (after < 0 || wayland.InputSequence < after || wayland.InputSequence - after != batch.Receipts.Length)
            throw new InvalidOperationException("The Wayland input receipt batch is incomplete.");
        long sequence = after;
        foreach (TestingWaylandInputReceipt receipt in batch.Receipts)
            if (receipt.Sequence != ++sequence || receipt.SurfaceId != Wayland.SurfaceId ||
                receipt.TitleRevision != Wayland.TitleRevision || receipt.Geometry != Wayland.Geometry)
                throw new InvalidOperationException("The Wayland input receipt sequence belongs to a changed surface or geometry.");
        return batch.Receipts;
    }

    private PixelPoint ClientPoint(double contentX, double contentY)
    {
        if (contentX < 0 || contentX >= Window.ContentWidth || !double.IsFinite(contentX) ||
            contentY < 0 || contentY >= Window.ContentHeight || !double.IsFinite(contentY))
            throw new InvalidOperationException("The selected point is outside the Wayland content viewport.");
        TestingWaylandGeometry geometry = Wayland.Geometry;
        int x = checked((int)Math.Round((contentX + geometry.ContentX + geometry.ViewportX) * Native.Width / geometry.SurfaceWidth));
        int y = checked((int)Math.Round((contentY + geometry.ContentY + geometry.ViewportY) * Native.Height / geometry.SurfaceHeight));
        if (x < 0 || x >= Native.Width || y < 0 || y >= Native.Height)
            throw new InvalidOperationException("The selected point projects outside the Windows client area.");
        return new PixelPoint(x, y);
    }

    private PixelPoint ScreenPoint(PixelPoint client) =>
        new(checked(Native.Origin.X + client.X), checked(Native.Origin.Y + client.Y));

    private static void VerifyProjection(string marker, string distribution, WindowClient native)
    {
        if (FindVisible(marker, distribution) != native)
            throw new InvalidOperationException("The exact-marker Windows projection or its physical client geometry changed.");
        VerifyForeground(native.Handle, native.ProcessId);
    }

    private static void VerifyWaylandIdentity(string marker, TestingWaylandObservation original, TestingWaylandObservation? current)
    {
        if (current is null) throw Changed("Wayland", "present", "absent");
        if (current.SurfaceId == 0 || current.SurfaceId != original.SurfaceId)
            throw Changed("Wayland.SurfaceId", "the calibrated non-zero surface", "different or zero");
        if (current.InputSequence < 0 || current.InputSequence < original.InputSequence)
            throw Changed("Wayland.InputSequence", $">={original.InputSequence}", current.InputSequence);
        if (current.TitleRevision != original.TitleRevision || current.TitleRevision != 0)
            throw Changed("Wayland.TitleRevision", original.TitleRevision, current.TitleRevision);
        if (!string.Equals(current.Marker, marker, StringComparison.Ordinal)) throw ChangedIdentity("Wayland.Marker");
        if (!string.Equals(current.RequestedTitle, marker, StringComparison.Ordinal)) throw ChangedIdentity("Wayland.RequestedTitle");
    }

    private static void VerifyGeometry(TestingWindow window, TestingWaylandGeometry geometry)
    {
        if (window.Handle != 0 || window.Host is not ("Wayland" or "WSLg") || geometry.ConfigureGeneration == 0 ||
            geometry.SurfaceWidth <= 0 || geometry.SurfaceHeight <= 0 || geometry.BufferScale <= 0 ||
            geometry.BufferScale != window.Scale || (long)geometry.SurfaceWidth * geometry.BufferScale != window.PixelWidth ||
            (long)geometry.SurfaceHeight * geometry.BufferScale != window.PixelHeight ||
            geometry.ContentX + geometry.ViewportX != window.ContentX || geometry.ContentY + geometry.ViewportY != window.ContentY ||
            geometry.ViewportWidth != window.ContentWidth || geometry.ViewportHeight != window.ContentHeight ||
            geometry.ViewportX < 0 || geometry.ViewportY < 0 ||
            window.ContentWidth <= 0 || window.ContentHeight <= 0 || geometry.ContentX < 0 || geometry.ContentY < 0 ||
            window.ContentWidth > geometry.ContentWidth || window.ContentHeight > geometry.ContentHeight ||
            geometry.ViewportX + window.ContentWidth > geometry.ContentWidth ||
            geometry.ViewportY + window.ContentHeight > geometry.ContentHeight ||
            geometry.ContentX + geometry.ContentWidth > geometry.SurfaceWidth ||
            geometry.ContentY + geometry.ContentHeight > geometry.SurfaceHeight)
            throw new InvalidOperationException("The Wayland window did not report a consistent client, surface and viewport geometry.");
    }

    private sealed record MotionObservation(TestingObservation Observation, TestingWaylandInputReceipt Motion);
}

internal sealed record WslgProjectionProbe(PixelPoint Client, PixelPoint Screen, TestingWaylandInputReceipt Motion);

internal sealed record WslgConfirmedClick(PixelPoint Screen, double LogicalX, double LogicalY,
    long InputSequence, TestingWaylandInputReceipt Motion, TestingObservation Observation);
