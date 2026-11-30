using Gubb.Controls;
using Gubb.Assets;
using LayoutPolicy = Gubb.Hosting.CaptionLayout;

namespace Gubb.Hosting;

internal static class UiFrameChromeLayout
{
    internal const double StandardTitleHeight = 32;
    internal const double ToolWindowTitleHeight = 24;
    internal const int DrawnFrameBorder = 4;
    private const double GenericButtonWidth = 32;
    private const double Windows7ButtonHeight = 19;
    internal const double CaptionIconSize = 16;
    internal const double CaptionIconGap = 8;
    private const double MinimumTitleWidthWithIcon = 16;

    internal static double TitleHeight(UiWindowOptions options) => options.ToolWindow
        ? ToolWindowTitleHeight : StandardTitleHeight;

    internal static (LogicalBounds? Icon, LogicalBounds Title) CaptionLayout(DecodedRasterImage? icon,
        double surfaceWidth, double surfaceHeight, double border, double titleHeight, LayoutPolicy captionLayout,
        UiFrameCaptionPolicy captionPolicy) => CaptionLayoutCore(icon, surfaceWidth, surfaceHeight, border,
            titleHeight, captionLayout, captionPolicy);

    private static (LogicalBounds? Icon, LogicalBounds Title) CaptionLayoutCore(DecodedRasterImage? icon,
        double surfaceWidth, double surfaceHeight, double border, double titleHeight, LayoutPolicy captionLayout,
        UiFrameCaptionPolicy captionPolicy)
    {
        double titleY = captionPolicy == UiFrameCaptionPolicy.CloseOnly &&
            titleHeight < StandardTitleHeight ? (titleHeight - 20) / 2 : 7;
        double titleWidth = Math.Max(0, surfaceWidth - border * 2 - TitleButtonClearance(captionLayout, captionPolicy));
        var title = new LogicalBounds(border + 8, titleY, titleWidth, 20);
        if (icon is null || surfaceHeight < CaptionIconSize || titleHeight < CaptionIconSize ||
            titleWidth < CaptionIconSize + CaptionIconGap + MinimumTitleWidthWithIcon)
            return (null, title);

        double slotY = (titleHeight - CaptionIconSize) / 2;
        double scale = Math.Min(CaptionIconSize / icon.Width, CaptionIconSize / icon.Height);
        double imageWidth = icon.Width * scale, imageHeight = icon.Height * scale;
        var iconBounds = new LogicalBounds(title.X + (CaptionIconSize - imageWidth) / 2,
            slotY + (CaptionIconSize - imageHeight) / 2, imageWidth, imageHeight);
        return (iconBounds, new LogicalBounds(title.X + CaptionIconSize + CaptionIconGap, titleY,
            Math.Max(0, titleWidth - CaptionIconSize - CaptionIconGap), title.Height));
    }

    internal static LogicalBounds ButtonBounds(int button, double surfaceWidth, double border,
        double titleHeight, LayoutPolicy captionLayout)
    {
        if (button is < 1 or > 3) throw new ArgumentOutOfRangeException(nameof(button));
        if (captionLayout != LayoutPolicy.Grouped)
            return new(surfaceWidth - border - (4 - button) * GenericButtonWidth, border,
                GenericButtonWidth, Math.Max(0, titleHeight - border));

        double width = button switch { 1 => 26, 2 => 24, _ => 43 };
        double rightInset = border > 0 ? border + 2 : 0;
        double rightWidths = button switch { 1 => 24 + 43, 2 => 43, _ => 0 };
        return new(surfaceWidth - rightInset - rightWidths - width, 0, width,
            Math.Min(Windows7ButtonHeight, Math.Max(0, titleHeight)));
    }

    internal static int HitButton(double x, double y, double surfaceWidth, double border,
        double titleHeight, LayoutPolicy captionLayout,
        UiFrameCaptionPolicy captionPolicy = UiFrameCaptionPolicy.Standard)
    {
        if (captionLayout == LayoutPolicy.Grouped && y < border) return 0;
        for (int button = 1; button <= 3; button++)
        {
            if (!IsButtonPresent(button, captionPolicy)) continue;
            LogicalBounds bounds = ButtonBounds(button, surfaceWidth, border, titleHeight, captionLayout);
            if (bounds.Contains(x, y)) return button;
        }
        return 0;
    }

    internal static int HitButtonPixels(int pixelX, int pixelY, double scale, double surfaceWidth,
        double border, double titleHeight, LayoutPolicy captionLayout,
        UiFrameCaptionPolicy captionPolicy = UiFrameCaptionPolicy.Standard)
    {
        if (!double.IsFinite(scale) || scale <= 0)
            throw new ArgumentOutOfRangeException(nameof(scale));
        if (captionLayout == LayoutPolicy.Grouped &&
            pixelY < Gubb.Contracts.Hosting.FramePixelEdge.Round(border, scale)) return 0;
        for (int button = 1; button <= 3; button++)
        {
            if (!IsButtonPresent(button, captionPolicy)) continue;
            LogicalBounds bounds = ButtonBounds(button, surfaceWidth, border, titleHeight, captionLayout);
            int left = Gubb.Contracts.Hosting.FramePixelEdge.Round(bounds.X, scale);
            int top = Gubb.Contracts.Hosting.FramePixelEdge.Round(bounds.Y, scale);
            int right = Gubb.Contracts.Hosting.FramePixelEdge.Round(bounds.Right, scale);
            int bottom = Gubb.Contracts.Hosting.FramePixelEdge.Round(bounds.Bottom, scale);
            if (pixelX >= left && pixelX < right && pixelY >= top && pixelY < bottom) return button;
        }
        return 0;
    }

    internal static bool IsButtonPresent(int button, UiFrameCaptionPolicy captionPolicy) =>
        button is >= 1 and <= 3 && (captionPolicy == UiFrameCaptionPolicy.Standard ||
            captionPolicy == UiFrameCaptionPolicy.CloseOnly && button == 3);

    internal static double TitleButtonClearance(LayoutPolicy captionLayout, UiFrameCaptionPolicy captionPolicy) =>
        captionPolicy == UiFrameCaptionPolicy.Standard ? 112 :
        captionLayout == LayoutPolicy.Grouped ? 59 : 48;

    internal static double ButtonSpan(LayoutPolicy captionLayout, UiFrameCaptionPolicy captionPolicy) =>
        captionPolicy == UiFrameCaptionPolicy.Standard ? 96 :
        captionLayout == LayoutPolicy.Grouped ? 43 : 32;

    internal static bool IsTitleArea(double x, double y, double surfaceWidth, double border,
        double titleHeight, LayoutPolicy captionLayout, UiFrameCaptionPolicy captionPolicy)
    {
        if (captionLayout == LayoutPolicy.Grouped)
            return IsGroupedTitleDragArea(x, y, surfaceWidth, border, titleHeight, captionLayout, captionPolicy);
        return x >= border && x < surfaceWidth - border - ButtonSpan(captionLayout, captionPolicy) &&
            y >= border && y < titleHeight && HitButton(x, y, surfaceWidth, border, titleHeight, captionLayout, captionPolicy) == 0;
    }

    internal static bool IsGroupedTitleDragArea(double x, double y, double surfaceWidth, double border,
        double titleHeight, LayoutPolicy captionLayout,
        UiFrameCaptionPolicy captionPolicy = UiFrameCaptionPolicy.Standard) => captionLayout == LayoutPolicy.Grouped &&
        x >= border && x < surfaceWidth - border && y >= border && y < titleHeight &&
        HitButton(x, y, surfaceWidth, border, titleHeight, captionLayout, captionPolicy) == 0;
}
