using Gubb.Assets;
using Gubb.Controls;
using Gubb.Layout;
using Gubb.Styling;

namespace Gubb.Hosting;

public enum UiFrameMode { Native = 0, GubbDrawn = 1, Frameless = 2 }
/// <summary>Which outer edge receives an optional application status bar.</summary>
public enum UiStatusBarEdge { Bottom = 0, Top = 1, Left = 2, Right = 3 }
internal enum UiFrameCaptionPolicy { Standard, CloseOnly }
internal enum CaptionLayout { Ordinary, Grouped }

public sealed record WindowGeometry(LogicalBounds ContentBounds, double Scale);

internal sealed record UiDiagnosticsFooter(string Platform, string Renderer, string Theme, string Frame,
    double Height, string? Resize = null, string? Timing = null);

public readonly record struct GameWindowPixelExtent(uint Width, uint Height);
/// <summary>A pixel rectangle in the surface; X and Y are its physical offsets from the surface origin.</summary>
public readonly record struct GameWindowPixelBounds(int X, int Y, uint Width, uint Height);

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
    public double Scale { get; }
    public GameWindowPixelExtent SurfaceExtent { get; }
    public GameWindowPixelBounds ContentPixelBounds { get; }
    public long GeometryRevision { get; }
}

internal enum UiNativeTargetKind { Win32, Wayland }
internal readonly record struct UiNativeTarget(UiNativeTargetKind Kind, nint Connection, nint Window);
internal readonly record struct UiNativePaintTarget(nint DeviceContext);
internal sealed record UiGeometrySnapshot(WindowGeometry Public, uint PixelWidth, uint PixelHeight,
    double ContentOffsetX = 0, double ContentOffsetY = 0, UiFrameSnapshot? Frame = null,
    uint ContentPixelWidth = 0, uint ContentPixelHeight = 0, UiDiagnosticsFooter? DiagnosticsFooter = null,
    double StatusBarHeight = 0, bool StatusBarAtTop = false, double StatusBarWidth = 0,
    bool StatusBarAtLeft = false, bool StatusBarAtRight = false)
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
    CaptionLayout CaptionLayout = CaptionLayout.Ordinary);

internal readonly record struct UiNativeGeometryObservation(bool Known, LogicalBounds SurfaceBounds,
    LogicalBounds ContentBounds, double ContentOffsetX, double ContentOffsetY, double Scale,
    uint RequestedPixelWidth, uint RequestedPixelHeight, long Revision);

internal readonly record struct FrameThemeButtonPalette(RgbColor Glyph, RgbaColor? Fill,
    CssVerticalGradient? FillGradient = null, bool FillWinner = false, bool ImageWinner = false, string? CloseArtwork = null,
    bool CloseArtworkWinner = false, double Radius = 0, FrameThemeBorder? Border = null,
    string? FrameArtwork = null, bool FrameArtworkWinner = false, double Width = 0, double Height = 0,
    double FontSize = 12, FontWeight GlyphWeight = global::Gubb.Styling.FontWeight.Normal);
internal readonly record struct FrameThemePartPalette(string? Artwork, bool ArtworkWinner,
    RgbaColor? Fill, bool FillWinner, CssVerticalGradient? FillGradient, bool ImageWinner,
    double Radius, FrameThemeBorder? Border, double PaddingTop = 0, double PaddingBottom = 0);
internal readonly record struct FrameThemeEdge(RgbColor Color, double Width);
internal readonly record struct FrameThemeBorder(FrameThemeEdge? Top, FrameThemeEdge? Right,
    FrameThemeEdge? Bottom, FrameThemeEdge? Left);
internal readonly record struct FrameThemePalette(RgbaColor? Surface, RgbColor Title,
    FrameThemeButtonPalette Minimise, FrameThemeButtonPalette Maximise, FrameThemeButtonPalette Close,
    FrameThemeTreatment Treatment = FrameThemeTreatment.Generic, FrameThemeBorder? Border = null,
    FrameThemePartPalette? SurfacePart = null, FrameThemePartPalette? CaptionBand = null,
    CaptionLayout CaptionLayout = CaptionLayout.Ordinary);
internal enum FrameThemeTreatment { Generic, WindowsXpBlue, Windows7 }
