using Gubb.Hosting;
using Gubb.Contracts.Hosting;
using Gubb.Controls;
using Gubb.UiPilot;
using Gubb.UiPilot.Protocol;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class CaptionBoundaryTargetTests
{
    [TestCase(1d)]
    [TestCase(1.25d)]
    [TestCase(4d / 3d)]
    [TestCase(1.75d)]
    public void Grouped_caption_boundaries_use_integer_pixels_on_both_sides(double scale)
    {
        const double width = 144, height = 260, border = 1, titleHeight = 32;
        TestingWin32CaptionButtonState minimise = State(1, 8, scale, width, height, border, titleHeight,
            width - (border + 2 + 67 + 26), 0, 26, 19);
        TestingWin32CaptionButtonState maximise = State(2, 9, scale, width, height, border, titleHeight,
            width - (border + 2 + 43 + 24), 0, 24, 19);
        TestingWin32CaptionButtonState close = State(3, 20, scale, width, height, border, titleHeight,
            width - (border + 2 + 43), 0, 43, 19);
        int pixelWidth = (int)Math.Round(width * scale);
        int pixelHeight = (int)Math.Round(height * scale);

        Win32TestDesktop.CaptionBoundaryPoint[] points = Win32TestDesktop.DeriveGroupedCaptionBoundaryPoints(
            minimise, maximise, close, pixelWidth, pixelHeight);

        Assert.That(points.Select(point => point.Name), Is.EqualTo(new[]
        {
            "minimise-maximise-left", "minimise-maximise-right", "maximise-close-left",
            "maximise-close-right", "safe-title-left-of-buttons", "client-side-of-right-resize", "right-resize-edge"
        }));
        Assert.That(points.Select(point => point.ExpectedHitCode), Is.EqualTo(new[] { 8, 9, 9, 20, 2, 1, 11 }));
        AssertSides(points[0], points[1], minimise.Left + minimise.Width, scale);
        AssertSides(points[2], points[3], maximise.Left + maximise.Width, scale);
        Assert.That(points[4].ClientX / scale, Is.LessThan(minimise.Left));
        AssertSides(points[5], points[6], width - border, scale);
    }

    [Test]
    public void Caption_move_uses_one_committed_safe_title_point()
    {
        const double scale = 1.25;
        TestingWin32CaptionButtonState minimise = State(1, 8, scale, 144, 260, 1, 32,
            48, 0, 26, 19);

        Win32TestDesktop.CaptionBoundaryPoint grouped = Win32TestDesktop.DeriveCaptionTitlePoint(
            minimise, 180, 325);
        Win32TestDesktop.CaptionBoundaryPoint ordinary = Win32TestDesktop.DeriveCaptionTitlePoint(
            minimise with { CaptionLayout = CaptionLayout.Ordinary }, 180, 325);

        Assert.That(grouped.Name, Is.EqualTo("safe-title-left-of-buttons"));
        Assert.That(grouped.ClientX, Is.EqualTo(FramePixelEdge.Round(minimise.Left, scale) - 1));
        Assert.That(ordinary.Name, Is.EqualTo("ordinary-title-centre"));
        Assert.That(ordinary.ClientX, Is.EqualTo(90));
        Assert.That(grouped.ExpectedHitCode, Is.EqualTo(2));
        Assert.That(ordinary.ExpectedHitCode, Is.EqualTo(2));
    }

    [TestCase(1.25d)]
    [TestCase(1.75d)]
    public void Grouped_caption_hits_share_nearest_physical_slot_edges(double scale)
    {
        const double width = 420, border = 4, titleHeight = 32;
        LogicalBounds minimise = UiFrameChromeLayout.ButtonBounds(1, width, border, titleHeight,
            CaptionLayout.Grouped);
        LogicalBounds maximise = UiFrameChromeLayout.ButtonBounds(2, width, border, titleHeight,
            CaptionLayout.Grouped);
        LogicalBounds close = UiFrameChromeLayout.ButtonBounds(3, width, border, titleHeight,
            CaptionLayout.Grouped);
        int y = FramePixelEdge.Round(minimise.Y + minimise.Height / 2, scale);
        int minimiseMaximiseEdge = FramePixelEdge.Round(minimise.Right, scale);
        int maximiseCloseEdge = FramePixelEdge.Round(maximise.Right, scale);
        int closeLeft = FramePixelEdge.Round(close.X, scale);
        int closeRight = FramePixelEdge.Round(close.Right, scale);

        Assert.That(minimiseMaximiseEdge, Is.EqualTo(FramePixelEdge.Round(maximise.X, scale)));
        Assert.That(maximiseCloseEdge, Is.EqualTo(closeLeft));
        Assert.That(UiFrameChromeLayout.HitButtonPixels(minimiseMaximiseEdge - 1, y, scale,
            width, border, titleHeight, CaptionLayout.Grouped), Is.EqualTo(1));
        Assert.That(UiFrameChromeLayout.HitButtonPixels(minimiseMaximiseEdge, y, scale,
            width, border, titleHeight, CaptionLayout.Grouped), Is.EqualTo(2));
        Assert.That(UiFrameChromeLayout.HitButtonPixels(maximiseCloseEdge - 1, y, scale,
            width, border, titleHeight, CaptionLayout.Grouped), Is.EqualTo(2));
        Assert.That(UiFrameChromeLayout.HitButtonPixels(maximiseCloseEdge, y, scale,
            width, border, titleHeight, CaptionLayout.Grouped), Is.EqualTo(3));
        Assert.That(UiFrameChromeLayout.HitButtonPixels(closeRight - 1, y, scale,
            width, border, titleHeight, CaptionLayout.Grouped), Is.EqualTo(3));
        Assert.That(UiFrameChromeLayout.HitButtonPixels(closeRight, y, scale,
            width, border, titleHeight, CaptionLayout.Grouped), Is.Zero);
        Assert.That(UiFrameChromeLayout.HitButtonPixels(minimiseMaximiseEdge - 1,
            FramePixelEdge.Round(border, scale) - 1, scale,
            width, border, titleHeight, CaptionLayout.Grouped), Is.Zero);
    }

    [Test]
    public void Grouped_caption_boundary_mapping_refuses_non_finite_committed_geometry()
    {
        TestingWin32CaptionButtonState minimise = State(1, 8, double.NaN, 144, 260, 1, 32, 48, 0, 26, 19);
        TestingWin32CaptionButtonState maximise = State(2, 9, double.NaN, 144, 260, 1, 32, 74, 0, 24, 19);
        TestingWin32CaptionButtonState close = State(3, 20, double.NaN, 144, 260, 1, 32, 98, 0, 43, 19);
        Assert.Throws<InvalidOperationException>(() => Win32TestDesktop.DeriveGroupedCaptionBoundaryPoints(
            minimise, maximise, close, 192, 347));
    }

    [Test]
    public void Grouped_caption_boundary_mapping_refuses_stale_or_non_grouped_slots()
    {
        const double scale = 4d / 3d;
        TestingWin32CaptionButtonState minimise = State(1, 8, scale, 144, 260, 1, 32, 48, 0, 26, 19);
        TestingWin32CaptionButtonState maximise = State(2, 9, scale, 144, 260, 1, 32, 74, 0, 24, 19);
        TestingWin32CaptionButtonState close = State(3, 20, scale, 144, 260, 1, 32, 98, 0, 43, 19);

        Assert.Throws<InvalidOperationException>(() => Win32TestDesktop.DeriveGroupedCaptionBoundaryPoints(
            minimise, maximise with { LayoutRevision = 5 }, close, 192, 347));
        Assert.Throws<InvalidOperationException>(() => Win32TestDesktop.DeriveGroupedCaptionBoundaryPoints(
            minimise, maximise with { Left = maximise.Left + 1 }, close, 192, 347));
        Assert.Throws<InvalidOperationException>(() => Win32TestDesktop.DeriveGroupedCaptionBoundaryPoints(
            minimise, maximise, close with { CaptionLayout = Gubb.Hosting.CaptionLayout.Ordinary }, 192, 347));
    }

    [Test]
    public void Native_caption_movement_requires_exact_active_MoveSize_ownership()
    {
        nint target = (nint)0x1234;
        Assert.That(Win32TestDesktop.OwnsNativeSizingLoop(target,
            new Win32TestDesktop.NativeSizingState(target, true, 0)), Is.True);
        Assert.That(Win32TestDesktop.OwnsNativeSizingLoop(target,
            new Win32TestDesktop.NativeSizingState(target, true, target)), Is.True);
        Assert.That(Win32TestDesktop.OwnsNativeSizingLoop(target,
            new Win32TestDesktop.NativeSizingState((nint)0x5678, true, 0)), Is.False);
        Assert.That(Win32TestDesktop.OwnsNativeSizingLoop(target,
            new Win32TestDesktop.NativeSizingState(target, false, 0)), Is.False);
        Assert.That(Win32TestDesktop.OwnsNativeSizingLoop(target,
            new Win32TestDesktop.NativeSizingState(target, true, (nint)0x5678)), Is.False);
        Assert.That(Win32TestDesktop.OwnsNativeSizingLoop(0,
            new Win32TestDesktop.NativeSizingState(0, true, 0)), Is.False);
    }

    [Test]
    public void Native_pointer_move_allows_capture_only_start_for_caption_drags()
    {
        nint target = (nint)0x1234;
        var captureOnly = new Win32TestDesktop.NativeSizingState(0, false, target);

        Assert.That(Win32TestDesktop.CanMoveNativeSizingPointer(target, captureOnly,
            allowCaptionCaptureStart: true), Is.True);
        Assert.That(Win32TestDesktop.CanMoveNativeSizingPointer(target, captureOnly,
            allowCaptionCaptureStart: false), Is.False);
        Assert.That(Win32TestDesktop.CanMoveNativeSizingPointer(0, captureOnly,
            allowCaptionCaptureStart: true), Is.False);
        Assert.That(Win32TestDesktop.CanMoveNativeSizingPointer(target,
            new Win32TestDesktop.NativeSizingState(0, false, (nint)0x5678),
            allowCaptionCaptureStart: true), Is.False);
        Assert.That(Win32TestDesktop.CanMoveNativeSizingPointer(target,
            new Win32TestDesktop.NativeSizingState(target, true, target),
            allowCaptionCaptureStart: false), Is.True);
    }

    [Test]
    public void Native_sizing_release_uses_target_capture_or_exact_hit()
    {
        nint target = (nint)0x1234;
        Assert.That(Win32TestDesktop.CanRouteNativeSizingRelease(target,
            new Win32TestDesktop.NativeSizingState(0, false, target), expectedPointHitsTarget: false), Is.True);
        Assert.That(Win32TestDesktop.CanRouteNativeSizingRelease(target,
            new Win32TestDesktop.NativeSizingState(target, true, target), expectedPointHitsTarget: false), Is.True);
        Assert.That(Win32TestDesktop.CanRouteNativeSizingRelease(target,
            new Win32TestDesktop.NativeSizingState(0, false, 0), expectedPointHitsTarget: true), Is.True);
        Assert.That(Win32TestDesktop.CanRouteNativeSizingRelease(target,
            new Win32TestDesktop.NativeSizingState(0, false, 0), expectedPointHitsTarget: false), Is.False);
        Assert.That(Win32TestDesktop.CanRouteNativeSizingRelease(target,
            new Win32TestDesktop.NativeSizingState(0, false, (nint)0x5678), expectedPointHitsTarget: true), Is.False);
        Assert.That(Win32TestDesktop.CanRouteNativeSizingRelease(target,
            new Win32TestDesktop.NativeSizingState((nint)0x5678, true, target), expectedPointHitsTarget: false), Is.False);
        Assert.That(Win32TestDesktop.CanRouteNativeSizingRelease(target,
            new Win32TestDesktop.NativeSizingState(0, true, target), expectedPointHitsTarget: false), Is.False);
        Assert.That(Win32TestDesktop.CanRouteNativeSizingRelease(0,
            new Win32TestDesktop.NativeSizingState(0, false, 0), expectedPointHitsTarget: true), Is.False);
    }

    private static TestingWin32CaptionButtonState State(int button, int hit, double scale,
        double surfaceWidth, double surfaceHeight, double border, double titleHeight,
        double left, double top, double width, double height) =>
        new(button, hit, ThemeTreatment: 0, Maximised: false, Scale: scale,
            SurfaceWidth: surfaceWidth, SurfaceHeight: surfaceHeight, Border: border, TitleHeight: titleHeight,
            Left: left, Top: top, Width: width, Height: height, LayoutRevision: 4,
            CaptionLayout: Gubb.Hosting.CaptionLayout.Grouped);

    private static void AssertSides(Win32TestDesktop.CaptionBoundaryPoint before,
        Win32TestDesktop.CaptionBoundaryPoint after, double boundary, double scale)
    {
        int edge = FramePixelEdge.Round(boundary, scale);
        Assert.That(before.ClientX, Is.EqualTo(edge - 1), $"{before.Name} must be the pixel before the shared edge.");
        Assert.That(after.ClientX, Is.EqualTo(edge), $"{after.Name} must be the pixel at the shared edge.");
    }
}
