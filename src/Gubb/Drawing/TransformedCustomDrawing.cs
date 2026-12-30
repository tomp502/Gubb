using Gubb.Assets;
using Gubb.Controls;
using Gubb.Styling;

namespace Gubb.Drawing;

internal static class TransformedCustomDrawing
{
    private const int TileSize = 256;
    private const int CoverageSamples = 4;

    internal static void Draw(IControlDrawingContext context, CustomDrawingCommand command,
        DrawingTransform transform, double offsetX, double offsetY)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(command);
        if (!double.IsFinite(offsetX) || !double.IsFinite(offsetY) || !transform.TryInverse(out DrawingTransform inverse))
            return;

        switch (command)
        {
            case CustomFillRectangle fill when IsRenderable(fill.Bounds):
                DrawShape(context, fill.Bounds, fill.Colour, 0, null, null, null, transform, inverse, offsetX, offsetY);
                break;
            case CustomRoundedBox rounded when IsRenderable(rounded.Bounds):
                DrawShape(context, rounded.Bounds, rounded.Background, rounded.Radius,
                    rounded.BorderWidth, rounded.BorderColour, rounded.BottomBorderColour,
                    transform, inverse, offsetX, offsetY);
                break;
            case CustomDrawImage image when IsRenderable(image.Bounds):
                DrawImage(context, image, inverse, transform, offsetX, offsetY);
                break;
            case CustomDrawText text when IsRenderable(text.Bounds):
                DrawText(context, text, inverse, transform, offsetX, offsetY);
                break;
        }
    }

    private static void DrawShape(IControlDrawingContext context, LogicalBounds bounds, RgbaColor? fill,
        double radius, double? borderWidth, RgbaColor? border, RgbaColor? bottomBorder,
        DrawingTransform transform, DrawingTransform inverse, double offsetX, double offsetY)
    {
        LogicalBounds mapped = MapBounds(bounds, transform, offsetX, offsetY);
        double edgeWidth = borderWidth.GetValueOrDefault();
        bool hasBorder = borderWidth is > 0 && (border is not null || bottomBorder is not null);
        RoundedBoxContour? outer = radius > 0 || hasBorder
            ? RoundedBoxContour.FromUniformRadius(bounds, radius)
            : null;
        RoundedBoxContour? inner = hasBorder
            ? outer.GetValueOrDefault().Inset(edgeWidth, edgeWidth, edgeWidth, edgeWidth)
            : null;
        LogicalBounds visible = GetCoverageBounds(context, mapped);
        DrawTiles(context, visible, (x, y) =>
        {
            LogicalPoint source = inverse.Map(new LogicalPoint(x - offsetX, y - offsetY));
            return ShapeColour(bounds, source, fill, outer, inner, border, bottomBorder) ?? default;
        });
    }

    private static RgbaColor? ShapeColour(LogicalBounds bounds, LogicalPoint point, RgbaColor? fill,
        RoundedBoxContour? outer, RoundedBoxContour? inner, RgbaColor? border, RgbaColor? bottomBorder)
    {
        if (outer is { } rounded)
        {
            if (!Contains(rounded, point.X, point.Y)) return null;
        }
        else if (!bounds.Contains(point.X, point.Y)) return null;
        if (inner is not { } inset || Contains(inset, point.X, point.Y)) return fill;

        LogicalBounds outerBounds = outer.GetValueOrDefault().Bounds;
        LogicalBounds innerBounds = inset.Bounds;
        double leftWidth = Math.Max(0, innerBounds.X - outerBounds.X);
        double topWidth = Math.Max(0, innerBounds.Y - outerBounds.Y);
        double rightWidth = Math.Max(0, outerBounds.Right - innerBounds.Right);
        double bottomWidth = Math.Max(0, outerBounds.Bottom - innerBounds.Bottom);
        double topRatio = topWidth > 0 ? (point.Y - outerBounds.Y) / topWidth : double.PositiveInfinity;
        double bottomRatio = bottomWidth > 0 ? (outerBounds.Bottom - point.Y) / bottomWidth : double.PositiveInfinity;
        double k = Math.Min(topRatio, bottomRatio);
        double leftCut = outerBounds.X + leftWidth * k;
        double rightCut = outerBounds.Right - rightWidth * k;
        RgbaColor? edgeColour;
        if (leftCut <= rightCut)
        {
            if (point.X < leftCut || point.X > rightCut) edgeColour = border;
            else edgeColour = topRatio <= bottomRatio ? border : bottomBorder ?? border;
        }
        else
        {
            edgeColour = border;
        }

        return edgeColour is { } edgeValue ? CompositeOver(edgeValue, fill) : fill;
    }

    private static RgbaColor CompositeOver(RgbaColor foreground, RgbaColor? background)
    {
        if (background is not { } under) return foreground;
        int alpha = foreground.A * 255 + under.A * (255 - foreground.A);
        if (alpha == 0) return default;

        byte outputAlpha = (byte)((alpha + 127) / 255);
        byte CompositeChannel(byte top, byte bottom) => (byte)(
            (top * foreground.A * 255 + bottom * under.A * (255 - foreground.A) + alpha / 2) / alpha);
        return new RgbaColor(CompositeChannel(foreground.R, under.R), CompositeChannel(foreground.G, under.G),
            CompositeChannel(foreground.B, under.B), outputAlpha);
    }

    private static bool Contains(RoundedBoxContour contour, double x, double y) =>
        contour.TryGetHorizontalSpan(y, out double left, out double right) && x >= left && x < right;

    private static void DrawImage(IControlDrawingContext context, CustomDrawImage command,
        DrawingTransform inverse, DrawingTransform transform, double offsetX, double offsetY)
    {
        double density = SourceDensity(context, transform, command.Bounds);
        int width = Math.Max(1, (int)Math.Ceiling(command.Bounds.Width * density));
        int height = Math.Max(1, (int)Math.Ceiling(command.Bounds.Height * density));
        DecodedRasterImage source = command.Image.Resolve(width, height);
        double scaleX = source.Width / command.Bounds.Width;
        double scaleY = source.Height / command.Bounds.Height;
        LogicalBounds mapped = MapBounds(command.Bounds, transform, offsetX, offsetY);
        LogicalBounds visible = GetCoverageBounds(context, mapped);
        DrawTiles(context, visible, (x, y) => SampleRaster(source, command.Bounds, inverse,
            x - offsetX, y - offsetY, null, scaleX, scaleY));
    }

    private static void DrawText(IControlDrawingContext context, CustomDrawText command,
        DrawingTransform inverse, DrawingTransform transform, double offsetX, double offsetY)
    {
        double density = TextDensity(context, transform, command.Layout.FontSize);
        LogicalBounds mapped = MapBounds(command.Bounds, transform, offsetX, offsetY);
        LogicalBounds visible = GetCoverageBounds(context, mapped);
        if (!IsRenderable(visible)) return;
        LogicalBounds sourceWindow = InverseBounds(visible, inverse, offsetX, offsetY).Intersect(command.Bounds);
        if (!IsRenderable(sourceWindow)) return;
        density = context.GetPreparedTextMaskRasterScale(density);
        sourceWindow = ExpandTextMaskBounds(sourceWindow, command.Bounds, density);
        DecodedRasterImage mask = context.RenderPreparedTextMask(command.Layout, command.Bounds, sourceWindow,
            command.Alignment, density);
        // A rounded-up mask may exceed the requested density; a size cap can make it smaller.
        double scaleX = Math.Min(density, mask.Width / sourceWindow.Width);
        double scaleY = Math.Min(density, mask.Height / sourceWindow.Height);
        double cropOffsetX = (sourceWindow.X - command.Bounds.X) * scaleX;
        double cropOffsetY = (sourceWindow.Y - command.Bounds.Y) * scaleY;
        // Uncapped crops align to the requested grid; discard floating-point residue from their pixel offsets.
        if (scaleX == density) cropOffsetX = Math.Round(cropOffsetX);
        if (scaleY == density) cropOffsetY = Math.Round(cropOffsetY);
        RgbaColor SampleText(double x, double y)
        {
            LogicalPoint point = inverse.Map(new LogicalPoint(x - offsetX, y - offsetY));
            if (!sourceWindow.Contains(point.X, point.Y)) return default;
            double px = (point.X - command.Bounds.X) * scaleX - cropOffsetX - .5;
            double py = (point.Y - command.Bounds.Y) * scaleY - cropOffsetY - .5;
            return SampleRasterPixels(mask, px, py, command.Foreground);
        }

        DrawTiles(context, visible, SampleText);
    }

    private static LogicalBounds ExpandTextMaskBounds(LogicalBounds visible, LogicalBounds textBounds,
        double density)
    {
        double leftPixels = (visible.X - textBounds.X) * density;
        double topPixels = (visible.Y - textBounds.Y) * density;
        double rightPixels = (visible.Right - textBounds.X) * density;
        double bottomPixels = (visible.Bottom - textBounds.Y) * density;
        if (!double.IsFinite(leftPixels) || !double.IsFinite(topPixels) ||
            !double.IsFinite(rightPixels) || !double.IsFinite(bottomPixels))
            return visible;

        // Align the crop to the text raster grid and keep one source pixel for edge interpolation.
        double left = Math.Floor(leftPixels) - 1;
        double top = Math.Floor(topPixels) - 1;
        double right = Math.Ceiling(rightPixels) + 1;
        double bottom = Math.Ceiling(bottomPixels) + 1;
        double x = Math.Max(textBounds.X, textBounds.X + left / density);
        double y = Math.Max(textBounds.Y, textBounds.Y + top / density);
        double endX = Math.Min(textBounds.Right, textBounds.X + right / density);
        double endY = Math.Min(textBounds.Bottom, textBounds.Y + bottom / density);
        return new LogicalBounds(x, y, endX - x, endY - y);
    }

    private static void DrawTiles(IControlDrawingContext context, LogicalBounds visible,
        Func<double, double, RgbaColor> sample)
    {
        if (!IsRenderable(visible)) return;
        double scale = PixelScale(context);
        long pixelWidth = Math.Max(0, (long)Math.Ceiling(visible.Width * scale));
        long pixelHeight = Math.Max(0, (long)Math.Ceiling(visible.Height * scale));
        for (long top = 0; top < pixelHeight; top += TileSize)
        for (long left = 0; left < pixelWidth; left += TileSize)
        {
            int width = (int)Math.Min(TileSize, pixelWidth - left);
            int height = (int)Math.Min(TileSize, pixelHeight - top);
            byte[] pixels = new byte[checked(width * height * 4)];
            double absolutePixelLeft = visible.X * scale + left;
            double absolutePixelTop = visible.Y * scale + top;
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                double hostX = (absolutePixelLeft + x + .5) / scale;
                double hostY = (absolutePixelTop + y + .5) / scale;
                double red = 0, green = 0, blue = 0, alpha = 0;
                for (int sampleY = 0; sampleY < CoverageSamples; sampleY++)
                for (int sampleX = 0; sampleX < CoverageSamples; sampleX++)
                {
                    double xOffset = ((sampleX + .5) / CoverageSamples - .5) / scale;
                    double yOffset = ((sampleY + .5) / CoverageSamples - .5) / scale;
                    RgbaColor ink = sample(hostX + xOffset, hostY + yOffset);
                    red += ink.R * ink.A / 255d;
                    green += ink.G * ink.A / 255d;
                    blue += ink.B * ink.A / 255d;
                    alpha += ink.A;
                }
                RgbaColor colour = Average(red, green, blue, alpha, CoverageSamples * CoverageSamples);
                int index = (y * width + x) * 4;
                pixels[index] = colour.R;
                pixels[index + 1] = colour.G;
                pixels[index + 2] = colour.B;
                pixels[index + 3] = colour.A;
            }

            var image = new DecodedRasterImage(width, height, pixels);
            context.DrawImage(image, new LogicalBounds(visible.X + left / scale,
                visible.Y + top / scale, width / scale, height / scale));
        }
    }

    private static LogicalBounds GetCoverageBounds(IControlDrawingContext context, LogicalBounds mapped)
    {
        if (!IsRenderable(mapped))
            return new LogicalBounds(mapped.X, mapped.Y, 0, 0);

        double scale = PixelScale(context);
        double halfPixel = 0.5 / scale;
        var coverageQuery = new LogicalBounds(mapped.X - halfPixel, mapped.Y - halfPixel,
            mapped.Width + halfPixel * 2, mapped.Height + halfPixel * 2);
        return context.GetVisiblePixelBounds(coverageQuery);
    }

    private static double PixelScale(IControlDrawingContext context)
    {
        double scale = context.PixelScale.GetValueOrDefault(1);
        return double.IsFinite(scale) && scale > 0 ? scale : 1;
    }

    private static RgbaColor SampleImage(DecodedRasterImage image, LogicalBounds bounds,
        LogicalPoint point, RgbaColor? tint, double scaleX, double scaleY)
    {
        if (!bounds.Contains(point.X, point.Y)) return default;
        double px = (point.X - bounds.X) * scaleX - .5;
        double py = (point.Y - bounds.Y) * scaleY - .5;
        return SampleRasterPixels(image, px, py, tint);
    }

    private static RgbaColor SampleRasterPixels(DecodedRasterImage image, double px, double py, RgbaColor? tint)
    {
        px = Math.Clamp(px, 0, image.Width - 1);
        py = Math.Clamp(py, 0, image.Height - 1);
        int left = (int)Math.Floor(px), top = (int)Math.Floor(py);
        int right = Math.Min(left + 1, image.Width - 1), bottom = Math.Min(top + 1, image.Height - 1);
        double fx = px - left, fy = py - top;
        (double r, double g, double b, double a) = Bilinear(image, left, top, right, bottom, fx, fy);
        if (tint is { } colour)
        {
            r = colour.R; g = colour.G; b = colour.B; a *= colour.A / 255d;
        }
        return a <= 0 ? default : new RgbaColor((byte)Math.Round(r), (byte)Math.Round(g),
            (byte)Math.Round(b), (byte)Math.Round(a));
    }

    private static (double R, double G, double B, double A) Bilinear(DecodedRasterImage image,
        int left, int top, int right, int bottom, double fx, double fy)
    {
        ReadOnlySpan<byte> p = image.RgbaPixels;
        int topLeft = (top * image.Width + left) * 4;
        int topRight = (top * image.Width + right) * 4;
        int bottomLeft = (bottom * image.Width + left) * 4;
        int bottomRight = (bottom * image.Width + right) * 4;
        double leftTopWeight = (1 - fx) * (1 - fy);
        double rightTopWeight = fx * (1 - fy);
        double leftBottomWeight = (1 - fx) * fy;
        double rightBottomWeight = fx * fy;
        double alpha = p[topLeft + 3] / 255d * leftTopWeight +
            p[topRight + 3] / 255d * rightTopWeight +
            p[bottomLeft + 3] / 255d * leftBottomWeight +
            p[bottomRight + 3] / 255d * rightBottomWeight;
        double red = p[topLeft] * p[topLeft + 3] / 255d * leftTopWeight +
            p[topRight] * p[topRight + 3] / 255d * rightTopWeight +
            p[bottomLeft] * p[bottomLeft + 3] / 255d * leftBottomWeight +
            p[bottomRight] * p[bottomRight + 3] / 255d * rightBottomWeight;
        double green = p[topLeft + 1] * p[topLeft + 3] / 255d * leftTopWeight +
            p[topRight + 1] * p[topRight + 3] / 255d * rightTopWeight +
            p[bottomLeft + 1] * p[bottomLeft + 3] / 255d * leftBottomWeight +
            p[bottomRight + 1] * p[bottomRight + 3] / 255d * rightBottomWeight;
        double blue = p[topLeft + 2] * p[topLeft + 3] / 255d * leftTopWeight +
            p[topRight + 2] * p[topRight + 3] / 255d * rightTopWeight +
            p[bottomLeft + 2] * p[bottomLeft + 3] / 255d * leftBottomWeight +
            p[bottomRight + 2] * p[bottomRight + 3] / 255d * rightBottomWeight;
        return alpha <= 0 ? (0, 0, 0, 0) : (red / alpha, green / alpha, blue / alpha, alpha * 255);
    }

    private static RgbaColor Average(double red, double green, double blue, double alpha, int count)
    {
        double a = alpha / (double)count;
        if (a <= 0) return default;
        return new RgbaColor((byte)Math.Clamp(Math.Round(red * 255d / alpha), 0, 255),
            (byte)Math.Clamp(Math.Round(green * 255d / alpha), 0, 255),
            (byte)Math.Clamp(Math.Round(blue * 255d / alpha), 0, 255),
            (byte)Math.Clamp(Math.Round(a), 0, 255));
    }

    private static RgbaColor SampleRaster(DecodedRasterImage image, LogicalBounds bounds,
        DrawingTransform inverse, double hostX, double hostY, RgbaColor? tint, double scaleX, double scaleY) =>
        SampleImage(image, bounds, inverse.Map(new LogicalPoint(hostX, hostY)), tint, scaleX, scaleY);

    private static double SourceDensity(IControlDrawingContext context, DrawingTransform transform,
        LogicalBounds bounds)
    {
        double scale = context.PixelScale.GetValueOrDefault(1);
        if (!double.IsFinite(scale) || scale <= 0) scale = 1;
        double density = Math.Max(1, scale * MaximumStretch(transform));
        double longestSide = Math.Max(bounds.Width, bounds.Height);
        if (longestSide > 0) density = Math.Min(density, 512 / longestSide);
        return Math.Max(double.Epsilon, density);
    }

    private static double TextDensity(IControlDrawingContext context, DrawingTransform transform, double fontSize)
    {
        double scale = context.PixelScale.GetValueOrDefault(1);
        if (!double.IsFinite(scale) || scale <= 0) scale = 1;
        double density = scale * MaximumStretch(transform);
        if (double.IsPositiveInfinity(density)) return double.MaxValue;
        return Math.Max(1 / (64 * fontSize), density);
    }

    private static LogicalBounds InverseBounds(LogicalBounds bounds, DrawingTransform inverse,
        double offsetX, double offsetY)
    {
        LogicalPoint a = inverse.Map(new LogicalPoint(bounds.X - offsetX, bounds.Y - offsetY));
        LogicalPoint b = inverse.Map(new LogicalPoint(bounds.Right - offsetX, bounds.Y - offsetY));
        LogicalPoint c = inverse.Map(new LogicalPoint(bounds.X - offsetX, bounds.Bottom - offsetY));
        LogicalPoint d = inverse.Map(new LogicalPoint(bounds.Right - offsetX, bounds.Bottom - offsetY));
        double left = Math.Min(Math.Min(a.X, b.X), Math.Min(c.X, d.X));
        double top = Math.Min(Math.Min(a.Y, b.Y), Math.Min(c.Y, d.Y));
        return new LogicalBounds(left, top, Math.Max(Math.Max(a.X, b.X), Math.Max(c.X, d.X)) - left,
            Math.Max(Math.Max(a.Y, b.Y), Math.Max(c.Y, d.Y)) - top);
    }

    private static LogicalBounds MapBounds(LogicalBounds bounds, DrawingTransform transform,
        double offsetX, double offsetY)
    {
        LogicalPoint a = transform.Map(new LogicalPoint(bounds.X, bounds.Y));
        LogicalPoint b = transform.Map(new LogicalPoint(bounds.Right, bounds.Y));
        LogicalPoint c = transform.Map(new LogicalPoint(bounds.X, bounds.Bottom));
        LogicalPoint d = transform.Map(new LogicalPoint(bounds.Right, bounds.Bottom));
        return new LogicalBounds(Math.Min(Math.Min(a.X, b.X), Math.Min(c.X, d.X)) + offsetX,
            Math.Min(Math.Min(a.Y, b.Y), Math.Min(c.Y, d.Y)) + offsetY,
            Math.Max(Math.Max(a.X, b.X), Math.Max(c.X, d.X)) - Math.Min(Math.Min(a.X, b.X), Math.Min(c.X, d.X)),
            Math.Max(Math.Max(a.Y, b.Y), Math.Max(c.Y, d.Y)) - Math.Min(Math.Min(a.Y, b.Y), Math.Min(c.Y, d.Y)));
    }

    private static double MaximumStretch(DrawingTransform transform)
    {
        double magnitude = Math.Max(Math.Max(Math.Abs(transform.M11), Math.Abs(transform.M12)),
            Math.Max(Math.Abs(transform.M21), Math.Abs(transform.M22)));
        if (magnitude == 0) return 0;
        if (!double.IsFinite(magnitude)) return double.MaxValue;
        double m11 = transform.M11 / magnitude, m12 = transform.M12 / magnitude;
        double m21 = transform.M21 / magnitude, m22 = transform.M22 / magnitude;
        double trace = m11 * m11 + m12 * m12 + m21 * m21 + m22 * m22;
        double determinant = m11 * m22 - m12 * m21;
        double stretch = magnitude * Math.Sqrt(Math.Max(0,
            (trace + Math.Sqrt(Math.Max(0, trace * trace - 4 * determinant * determinant))) / 2));
        return double.IsFinite(stretch) ? stretch : double.MaxValue;
    }

    private static bool IsRenderable(LogicalBounds bounds) =>
        double.IsFinite(bounds.X) && double.IsFinite(bounds.Y) &&
        double.IsFinite(bounds.Width) && double.IsFinite(bounds.Height) &&
        bounds.Width > 0 && bounds.Height > 0;
}
