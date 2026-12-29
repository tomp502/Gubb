using Gubb.Assets;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;

namespace Gubb.Hosting;

/// <summary>Selects whether the operating system or Gubb supplies the window frame.</summary>
public enum UiFrameMode
{
    /// <summary>Use the frame supplied by the window system.</summary>
    Native = 0,
    /// <summary>Draw the frame and caption controls with Gubb.</summary>
    GubbDrawn = 1,
    /// <summary>Draw no frame; the content occupies the client area.</summary>
    Frameless = 2
}
/// <summary>Which outer edge receives an optional application status bar.</summary>
public enum UiStatusBarEdge
{
    /// <summary>Place the status bar along the bottom edge.</summary>
    Bottom = 0,
    /// <summary>Place the status bar along the top edge.</summary>
    Top = 1,
    /// <summary>Place the status bar along the left edge.</summary>
    Left = 2,
    /// <summary>Place the status bar along the right edge.</summary>
    Right = 3
}
internal enum UiFrameCaptionPolicy { Standard, CloseOnly }
internal enum CaptionLayout { Ordinary, Grouped }

/// <summary>Describes the current logical content rectangle and logical-to-pixel scale.</summary>
/// <param name="ContentBounds">The content rectangle in logical units.</param>
/// <param name="Scale">The number of physical pixels per logical unit.</param>
public sealed record WindowGeometry(LogicalBounds ContentBounds, double Scale);

internal sealed record UiDiagnosticsFooter(string Platform, string Renderer, string Theme, string Frame,
    double Height, string? Resize = null, string? Timing = null);

/// <summary>The physical pixel dimensions of a game window's drawing surface.</summary>
/// <param name="Width">The surface width in pixels.</param>
/// <param name="Height">The surface height in pixels.</param>
public readonly record struct GameWindowPixelExtent(uint Width, uint Height);
/// <summary>A pixel rectangle in the surface; X and Y are its physical offsets from the surface origin.</summary>
/// <param name="X">The left offset in pixels.</param>
/// <param name="Y">The top offset in pixels.</param>
/// <param name="Width">The rectangle width in pixels.</param>
/// <param name="Height">The rectangle height in pixels.</param>
public readonly record struct GameWindowPixelBounds(int X, int Y, uint Width, uint Height);

/// <summary>A captured description of a game window's surface and content geometry.</summary>
/// <remarks>The frame is a snapshot. Read <see cref="GeometryRevision"/> to compare it with a later capture.</remarks>
public sealed class GameWindowFrame
{
    internal GameWindowFrame(UiGeometrySnapshot geometry, long geometryRevision)
    {
        Geometry = geometry;
        Scale = geometry.Public.Scale;
        SurfaceExtent = new(geometry.PixelWidth, geometry.PixelHeight);
        ContentPixelBounds = new(checked((int)Math.Round(geometry.ContentOffsetX * Scale, MidpointRounding.AwayFromZero)),
            checked((int)Math.Round(geometry.ContentOffsetY * Scale, MidpointRounding.AwayFromZero)),
            geometry.ContentPixelWidth, geometry.ContentPixelHeight);
        GeometryRevision = geometryRevision;
    }

    internal UiGeometrySnapshot Geometry { get; }
    /// <summary>Gets the number of physical pixels per logical unit for this frame.</summary>
    public double Scale { get; }
    /// <summary>Gets the full drawing surface size in physical pixels.</summary>
    public GameWindowPixelExtent SurfaceExtent { get; }
    /// <summary>Gets the content rectangle's pixel bounds relative to the surface origin.</summary>
    public GameWindowPixelBounds ContentPixelBounds { get; }
    /// <summary>Gets the geometry revision captured with this frame.</summary>
    public long GeometryRevision { get; }
}

internal enum UiNativeTargetKind { Win32, Wayland, X11 }
internal readonly record struct UiNativeTarget(UiNativeTargetKind Kind, nint Connection, nint Window,
    bool RoundedFrameRequested = false, nint SharedMemory = 0, uint NativeVisual = 0, int NativeScreen = 0);
internal readonly record struct UiNativePaintTarget(nint DeviceContext);
internal sealed record UiGeometrySnapshot(WindowGeometry Public, uint PixelWidth, uint PixelHeight,
    double ContentOffsetX = 0, double ContentOffsetY = 0, UiFrameSnapshot? Frame = null,
    uint ContentPixelWidth = 0, uint ContentPixelHeight = 0, UiDiagnosticsFooter? DiagnosticsFooter = null,
    double StatusBarHeight = 0, bool StatusBarAtTop = false, double StatusBarWidth = 0,
    bool StatusBarAtLeft = false, bool StatusBarAtRight = false,
    RoundedBoxContour? FrameCornerContour = null)
{
    internal LogicalBounds SurfaceBounds => new(0, 0, PixelWidth / Public.Scale, PixelHeight / Public.Scale);
    internal LogicalBounds FullContentBounds => new(-StatusBarLeftInset, StatusBarAtTop ? -StatusBarHeight : 0,
        Public.ContentBounds.Width + StatusBarWidth,
        Public.ContentBounds.Height + StatusBarHeight + (DiagnosticsFooter?.Height ?? 0));
    internal LogicalBounds StatusBarBounds => StatusBarWidth > 0
        ? new(StatusBarAtLeft ? -StatusBarWidth : Public.ContentBounds.Right, 0, StatusBarWidth, Public.ContentBounds.Height)
        : new(0, StatusBarAtTop ? -StatusBarHeight : Public.ContentBounds.Bottom, Public.ContentBounds.Width, StatusBarHeight);
    internal LogicalBounds DrawingContentBounds => new(StatusBarAtLeft ? -StatusBarWidth : 0,
        StatusBarAtTop ? -StatusBarHeight : 0,
        Public.ContentBounds.Width + StatusBarWidth, Public.ContentBounds.Height + StatusBarHeight);
    internal LogicalBounds DiagnosticsContentBounds => new(-StatusBarLeftInset, 0,
        Public.ContentBounds.Width + StatusBarWidth,
        Public.ContentBounds.Height + (StatusBarAtTop ? 0 : StatusBarHeight));
    internal double StatusBarTopInset => StatusBarAtTop ? StatusBarHeight : 0;
    internal double StatusBarLeftInset => StatusBarAtLeft ? StatusBarWidth : 0;
    internal double StatusBarThickness => StatusBarWidth > 0 ? StatusBarWidth : StatusBarHeight;
}
internal sealed record UiFrameSnapshot(UiNativeTargetKind Kind, string Title, bool Active, bool Maximised,
    int HoveredButton, int PressedButton, double Border, double TitleHeight, FrameThemePalette? Palette = null,
    UiFrameCaptionPolicy CaptionPolicy = UiFrameCaptionPolicy.Standard, DecodedRasterImage? Icon = null,
    CaptionLayout CaptionLayout = CaptionLayout.Ordinary, double? NativeCornerRadius = null)
{
    internal double CornerRadius => NativeCornerRadius ?? Palette?.SurfacePart?.Radius ?? 0;
}

internal readonly record struct UiNativeGeometryObservation(bool Known, LogicalBounds SurfaceBounds,
    LogicalBounds ContentBounds, double ContentOffsetX, double ContentOffsetY, double Scale,
    uint RequestedPixelWidth, uint RequestedPixelHeight, long Revision);

internal readonly record struct FrameThemeButtonPalette(RgbaColor Glyph, RgbaColor? Fill,
    CssGradient? FillGradient = null, bool FillWinner = false, bool ImageWinner = false, string? CloseArtwork = null,
    bool CloseArtworkWinner = false, double Radius = 0, FrameThemeBorder? Border = null,
    string? FrameArtwork = null, bool FrameArtworkWinner = false, double Width = 0, double Height = 0,
    double FontSize = 12, FontWeight GlyphWeight = default,
    CapturedIcon? GlyphImage = null, bool GlyphImageWinner = false);
internal readonly record struct FrameThemePartPalette(string? Artwork, bool ArtworkWinner,
    RgbaColor? Fill, bool FillWinner, CssGradient? FillGradient, bool ImageWinner,
    double Radius, FrameThemeBorder? Border, double PaddingTop = 0, double PaddingBottom = 0);
internal readonly record struct FrameThemeEdge(RgbaColor Color, double Width);
internal readonly record struct FrameThemeBorder(FrameThemeEdge? Top, FrameThemeEdge? Right,
    FrameThemeEdge? Bottom, FrameThemeEdge? Left);
internal sealed record FrameThemePalette(RgbaColor? Surface, RgbaColor Title,
    FrameThemeButtonPalette Minimise, FrameThemeButtonPalette Maximise, FrameThemeButtonPalette Close,
    FrameThemeTreatment Treatment = FrameThemeTreatment.Generic, FrameThemeBorder? Border = null,
    FrameThemePartPalette? SurfacePart = null, FrameThemePartPalette? CaptionBand = null,
    CaptionLayout CaptionLayout = CaptionLayout.Ordinary,
    string? TitleFontFamily = null, double TitleFontSize = 16,
    FontWeight TitleFontWeight = default, TextSpacing TitleSpacing = default);
internal enum FrameThemeTreatment { Generic, WindowsXpBlue, Windows7 }
