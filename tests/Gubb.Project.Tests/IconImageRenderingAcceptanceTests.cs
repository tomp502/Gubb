using System.Reflection;
using System.Text;
using Gubb.Assets;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Contracts.Hosting;
using Gubb.Drawing;
using Gubb.Hosting;
using Gubb.Hosting.Win32;
using Gubb.Platform.Win32;
using Gubb.Proofs.Win32;
using Gubb.Rendering.Cpu;
using Gubb.Rendering.Text;
using Gubb.Html;
using Gubb.Layout;
using Gubb.Rendering.Vulkan;
using Gubb.Styling;
using Gubb.TextLayout;
using Gubb.Themes;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class IconImageRenderingAcceptanceTests
{
    private const string PartialCurrentColourSvg = """
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 4 2">
          <path d="M0 0h2v2H0z" fill="currentColor" opacity=".5"/>
        </svg>
        """;

    [Test]
    public void CpuPolylinePixelsIncludeViewportControlAndContentOffsetsAndStayInsideTheClip()
    {
        const int width = 100;
        const int height = 80;
        const double scale = 1.5;
        const double viewportOffsetX = 3;
        const double viewportOffsetY = 5;
        var control = new LogicalBounds(12, 8, 24, 20);
        var clip = new LogicalBounds(14, 9, 18, 18);
        byte[] pixels = new byte[width * height * 4];
        for (int index = 3; index < pixels.Length; index += 4) pixels[index] = byte.MaxValue;
        using var provider = new HarfBuzzFreeTypeTextProvider();
        var context = new CpuDrawingContext(pixels, width, height, width * 4, provider,
            scale, viewportOffsetX, viewportOffsetY);
        var line = new Polyline([new LogicalPoint(-6, 4), new LogicalPoint(8, 14), new LogicalPoint(28, 4)]);

        using (context.BeginControl(control, clip))
        {
            context.DrawPath(new CustomDrawPolyline(line, 4, new RgbaColor(240, 20, 30, 128)), 2, 1);
            byte[] firstStroke = pixels.ToArray();
            context.DrawPath(new CustomDrawPolyline(line, 4, new RgbaColor(240, 20, 30, 128)), 2, 1);
            byte[] secondStroke = pixels.ToArray();

            AssertPolylinePixel(firstStroke, width, 37, 42, 120, "bend on first draw");
            AssertPolylinePixel(secondStroke, width, 37, 42, 180, "bend after independent overdraw");
            AssertPolylinePixel(firstStroke, width, 27, 34, 120, "straight arm on first draw");
            AssertPolylinePixel(secondStroke, width, 27, 34, 180, "straight arm after independent overdraw");
            AssertPolylinePixel(secondStroke, width, 23, 32, 0, "crossing stroke stays outside the clipped rectangle");
        }

        var roundedControl = new LogicalBounds(38, 28, 24, 20);
        var roundedContour = RoundedBoxContour.FromUniformRadius(new LogicalBounds(0, 0, 24, 20), 8);
        var cornerCrossing = new Polyline([new LogicalPoint(-4, 1), new LogicalPoint(10, 3)]);
        using (context.BeginControl(roundedControl, roundedControl, roundedContour))
        {
            context.DrawPath(new CustomDrawPolyline(cornerCrossing, 4, new RgbaColor(240, 20, 30, 255)), 0, 0);
            AssertPolylinePixel(pixels, width, 72, 54, 240, "stroke remains inside the rounded parent");
            AssertPolylinePixel(pixels, width, 63, 52, 0,
                "rounded parent removes stroke coverage at a corner inside its rectangular bounds");

            var markerStroke = new Polyline([new LogicalPoint(6, 10), new LogicalPoint(18, 10)]);
            context.DrawPath(new CustomDrawPolyline(markerStroke, 4, new RgbaColor(240, 20, 30, 255)), 0, 0);
            context.DrawRoundedBox(new LogicalBounds(9, 6, 8, 8), 4,
                new RgbaColor(20, 220, 40, 255), 0, null, null);
            context.DrawRoundedBox(new LogicalBounds(8, 5, 10, 10), 5,
                null, 1, new RgbColor(30, 80, 230), null);

            Assert.That(ReadBgra(pixels, width, 81, 65), Is.EqualTo(new byte[] { 40, 220, 20, 255 }),
                "The circular marker covers the stroke drawn beneath it.");
            Assert.That(ReadBgra(pixels, width, 81, 57), Is.EqualTo(new byte[] { 230, 80, 30, 255 }),
                "The circular selection ring is drawn over the marker edge.");
        }
    }

    [Test]
    public void CpuPolylinePixelsKeepTrackerCurveAndRoundedCompoundFillAtFractionalScale()
    {
        const int width = 440;
        const int height = 240;
        const double scale = 1.5;
        const double viewportOffsetX = 3;
        const double viewportOffsetY = 5;
        const int backgroundBlue = 40;
        const int backgroundGreen = 80;
        const int backgroundRed = 120;
        byte[] pixels = new byte[width * height * 4];
        for (int offset = 0; offset < pixels.Length; offset += 4)
        {
            pixels[offset] = backgroundBlue;
            pixels[offset + 1] = backgroundGreen;
            pixels[offset + 2] = backgroundRed;
            pixels[offset + 3] = byte.MaxValue;
        }

        using var provider = new HarfBuzzFreeTypeTextProvider();
        var context = new CpuDrawingContext(pixels, width, height, width * 4, provider,
            scale, viewportOffsetX, viewportOffsetY);
        var curveControl = new LogicalBounds(10, 10, 150, 140);
        var clippedCurve = new LogicalBounds(20, 20, 135, 125);
        RoundedBoxContour curveClip = RoundedBoxContour.FromUniformRadius(
            new LogicalBounds(0, 0, curveControl.Width, curveControl.Height), 14);
        LogicalPoint[] curvePoints = Enumerable.Range(0, 51)
            .Select(index =>
            {
                double parameter = index / 50d;
                return new LogicalPoint(100 * parameter, 200 * parameter * (1 - parameter));
            })
            .Append(new LogicalPoint(125, -50))
            .ToArray();
        var curve = new Polyline(curvePoints);
        var curveColour = new RgbaColor(240, 20, 30, 128);

        using (context.BeginControl(curveControl, clippedCurve, curveClip))
        {
            context.DrawPath(new CustomDrawPolyline(curve, 4, curveColour), 0, 65);

            LogicalPoint clippedPoint = curvePoints[4];
            int clippedX = (int)Math.Floor((curveControl.X + clippedPoint.X + viewportOffsetX) * scale);
            int clippedY = (int)Math.Floor((curveControl.Y + clippedPoint.Y + 65 + viewportOffsetY) * scale);
            Assert.That(ReadBgra(pixels, width, clippedX, clippedY),
                Is.EqualTo(new byte[] { backgroundBlue, backgroundGreen, backgroundRed, byte.MaxValue }),
                "The translated approach is clipped before its first fully visible route point.");

            for (int index = 6; index < curvePoints.Length; index++)
            {
                LogicalPoint point = curvePoints[index];
                int pixelX = (int)Math.Floor((curveControl.X + point.X + viewportOffsetX) * scale);
                int pixelY = (int)Math.Floor((curveControl.Y + point.Y + 65 + viewportOffsetY) * scale);

                Assert.That(ReadBgra(pixels, width, pixelX, pixelY)[2], Is.GreaterThan(backgroundRed),
                    $"The sampled quadratic and its tangent keep pixel coverage at route point {index}.");
            }

            int bendX = (int)Math.Floor((curveControl.X + curvePoints[25].X + viewportOffsetX) * scale);
            int bendY = (int)Math.Floor((curveControl.Y + curvePoints[25].Y + 65 + viewportOffsetY) * scale);
            Assert.That(ReadBgra(pixels, width, bendX, bendY),
                Is.EqualTo(new byte[] { 35, 50, 180, byte.MaxValue }),
                "The translucent bend is blended once, without a gap or a darker doubled joint.");
        }

        var fillControl = new LogicalBounds(180, 20, 80, 80);
        RoundedBoxContour roundedClip = RoundedBoxContour.FromUniformRadius(
            new LogicalBounds(0, 0, fillControl.Width, fillControl.Height), 12);
        Polyline outer = new([
            new LogicalPoint(0, 0), new LogicalPoint(80, 0),
            new LogicalPoint(80, 80), new LogicalPoint(0, 80)
        ]);
        Polyline oppositeHole = new([
            new LogicalPoint(30, 30), new LogicalPoint(30, 50),
            new LogicalPoint(50, 50), new LogicalPoint(50, 30)
        ]);
        var fillColour = new RgbaColor(240, 20, 30, 128);

        using (context.BeginControl(fillControl, fillControl, roundedClip))
        {
            context.DrawPath(new CustomDrawPolygon([outer, oppositeHole], fillColour), 0, 0);

            Assert.That(ReadBgra(pixels, width, 304, 67),
                Is.EqualTo(new byte[] { 35, 50, 180, byte.MaxValue }),
                "A covered pixel shows the translucent fill over the contrasting backdrop.");
            Assert.That(ReadBgra(pixels, width, 334, 97),
                Is.EqualTo(new byte[] { backgroundBlue, backgroundGreen, backgroundRed, byte.MaxValue }),
                "The opposite-winding hole leaves the contrasting backdrop untouched.");
            Assert.That(ReadBgra(pixels, width, 276, 39),
                Is.EqualTo(new byte[] { backgroundBlue, backgroundGreen, backgroundRed, byte.MaxValue }),
                "The rounded clip removes fill coverage from its corner.");

            context.DrawRoundedBox(new LogicalBounds(60, 60, 10, 10), 4,
                new RgbaColor(30, 220, 40, 255), 0, null, null);
            Assert.That(ReadBgra(pixels, width, 372, 135),
                Is.EqualTo(new byte[] { 40, 220, 30, byte.MaxValue }),
                "A normal draw after the compound fill keeps its own colour and order.");
        }
    }

    [Test]
    public void CpuTransformedImageReflectsAsymmetricColourAndHonoursOffsetsAndClip()
    {
        const int width = 100;
        const int height = 80;
        const double scale = 1.5;
        byte[] pixels = new byte[width * height * 4];
        string svg = "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 2 1\">" +
            "<path fill=\"#ff0000\" d=\"M0 0h1v1H0z\"/>" +
            "<path fill=\"#00ff00\" d=\"M1 0h1v1H1z\"/></svg>";
        CapturedIcon icon = SvgImage.LoadSvg(Encoding.UTF8.GetBytes(svg))
            .Capture(new RgbaColor(255, 255, 255, 255));
        using var provider = new HarfBuzzFreeTypeTextProvider();
        var context = new CpuDrawingContext(pixels, width, height, width * 4, provider,
            scale, offsetX: 3, offsetY: 5);
        LogicalBounds control = new(0, 0, 40, 30);
        LogicalBounds clip = new(14, 3, 6, 12);
        var reflection = new DrawingTransform(-1, 0, 0, 1, 20, 0);

        using (context.BeginControl(control, clip))
            TransformedCustomDrawing.Draw(context,
                new CustomDrawImage(icon, new LogicalBounds(2, 3, 8, 4)), reflection, 2, 1);

        Assert.That(ReadBgra(pixels, width, 33, 16), Is.EqualTo(new byte[] { 0, 0, 255, 255 }),
            "The left red half appears on the right after reflection and includes both offsets.");
        Assert.That(ReadBgra(pixels, width, 27, 16), Is.EqualTo(new byte[] { 0, 255, 0, 255 }),
            "The right green half appears on the left without losing its colour.");
        Assert.That(ReadBgra(pixels, width, 24, 16), Is.EqualTo(new byte[] { 0, 0, 0, 0 }),
            "The image does not draw beyond the parent's clipped edge.");
    }

    [Test]
    public void CpuReflectedHalfPixelShapeKeepsItsFractionalCoverage()
    {
        const int width = 8;
        const int height = 12;
        byte[] pixels = new byte[width * height * 4];
        using var provider = new HarfBuzzFreeTypeTextProvider();
        var context = new CpuDrawingContext(pixels, width, height, width * 4, provider);
        var bounds = new LogicalBounds(3, 2, 1, 8);
        var reflectionAndScale = new DrawingTransform(-0.5, 0, 0, 1, 3.5, 0);

        using (context.BeginControl(new LogicalBounds(0, 0, width, height)))
            TransformedCustomDrawing.Draw(context,
                new CustomFillRectangle(bounds, new RgbaColor(240, 30, 20, 255)),
                reflectionAndScale, 0, 0);

        byte[] edgePixel = ReadBgra(pixels, width, 1, 5);
        Assert.That(edgePixel[2], Is.InRange(118, 122),
            "The Cpu surface stores the half-covered red channel premultiplied.");
        Assert.That(edgePixel[3], Is.InRange(120, 136),
            "The half-pixel-wide reflected rectangle retains its expected partial coverage.");
        Assert.That(ReadBgra(pixels, width, 2, 5), Is.EqualTo(new byte[] { 0, 0, 0, 0 }),
            "The neighbouring pixel outside the transformed rectangle stays transparent.");
    }

    [Test]
    public void CpuTransformedRoundedBoxAndPreparedTextKeepCurvesSkewAndClip()
    {
        const int width = 80;
        const int height = 60;
        byte[] pixels = new byte[width * height * 4];
        using var provider = new HarfBuzzFreeTypeTextProvider();
        using var preparation = new TextPreparation(provider);
        PreparedTextLayout layout = preparation.Prepare("G", "Noto Sans", 12, 30);
        var context = new CpuDrawingContext(pixels, width, height, width * 4, provider);
        LogicalBounds control = new(0, 0, 50, 50);
        LogicalBounds clip = new(0, 0, 30, 50);
        var skew = new DrawingTransform(1, 0, .5, 1, -5, 0);
        var rotation = new DrawingTransform(0, 1, -1, 0, 22, 20);

        using (context.BeginControl(control, clip))
        {
            TransformedCustomDrawing.Draw(context,
                new CustomRoundedBox(new LogicalBounds(5, 5, 10, 10), 4,
                    new RgbaColor(20, 220, 40, 255), 0, null, null), skew, 0, 0);
            TransformedCustomDrawing.Draw(context,
                new CustomDrawText(layout, new RgbaColor(20, 40, 230, 255),
                    new LogicalBounds(5, 20, 30, 12), TextAlignment.Left), skew, 0, 0);
            TransformedCustomDrawing.Draw(context,
                new CustomDrawText(layout, new RgbaColor(230, 20, 30, 255),
                    new LogicalBounds(10, 10, 20, 12), TextAlignment.Left), rotation, 0, 0);
        }

        Assert.That(ReadBgra(pixels, width, 10, 10), Is.EqualTo(new byte[] { 40, 220, 20, 255 }),
            "The skewed rounded box keeps its opaque centre.");
        Assert.That(ReadBgra(pixels, width, 3, 5), Is.EqualTo(new byte[] { 0, 0, 0, 0 }),
            "The rounded box leaves its transformed curved corner empty.");
        bool skewedTextVisible = Enumerable.Range(20, 12).Any(y => Enumerable.Range(0, 30).Any(x =>
            pixels[(y * width + x) * 4] > pixels[(y * width + x) * 4 + 2]));
        bool rotatedTextVisible = Enumerable.Range(30, 20).Any(y => Enumerable.Range(0, 12).Any(x =>
            pixels[(y * width + x) * 4 + 2] > pixels[(y * width + x) * 4]));
        Assert.That(skewedTextVisible, Is.True, "The skewed prepared text has its own blue ink region.");
        Assert.That(rotatedTextVisible, Is.True, "The rotated prepared text has its own red ink region.");
        Assert.That(Enumerable.Range(33, width - 33).All(x => Enumerable.Range(0, height)
            .All(y => pixels[(y * width + x) * 4 + 3] == 0)), Is.True,
            "Prepared text stays within the parent's clipped edge.");
    }

    [Test]
    public void CpuTransformedRoundedBoxMatchesOrdinaryTranslucentBorderAndBottomEdge()
    {
        const int width = 60;
        const int height = 30;
        byte[] pixels = new byte[width * height * 4];
        using var provider = new HarfBuzzFreeTypeTextProvider();
        var context = new CpuDrawingContext(pixels, width, height, width * 4, provider);
        LogicalBounds control = new(0, 0, width, height);
        var sourceBounds = new LogicalBounds(10, 5, 12, 12);
        var transform = new DrawingTransform(-1.5, 0, 0, 1.5, 60, 0);
        var fill = new RgbaColor(10, 200, 20, 128);
        var border = new RgbaColor(220, 20, 30, 128);
        var bottom = new RgbaColor(20, 50, 230, 64);

        using (context.BeginControl(control))
        {
            ControlDrawing.DrawRoundedBox(context, sourceBounds, 3, fill, 2, border, bottom);
            TransformedCustomDrawing.Draw(context,
                new CustomRoundedBox(sourceBounds, 3, fill, 2, border, bottom), transform, 0, 0);
        }

        byte[] ordinaryFill = ReadBgra(pixels, width, 16, 11);
        byte[] transformedFill = ReadBgra(pixels, width, 36, 16);
        byte[] ordinarySide = ReadBgra(pixels, width, 10, 11);
        byte[] transformedSide = ReadBgra(pixels, width, 44, 17);
        byte[] ordinaryBottom = ReadBgra(pixels, width, 16, 16);
        byte[] transformedBottom = ReadBgra(pixels, width, 36, 24);
        byte[] transformedCornerAccent = ReadBgra(pixels, width, 42, 24);
        AssertBgraNear(transformedFill, ordinaryFill, 1, "The transformed face matches its ordinary counterpart.");
        Assert.That(transformedFill[3], Is.EqualTo(128));
        AssertBgraNear(transformedSide, ordinarySide, 1, "The reflected side border matches its ordinary counterpart.");
        Assert.That(transformedSide[3], Is.EqualTo(192));
        AssertBgraNear(transformedBottom, ordinaryBottom, 1, "The scaled bottom edge matches its ordinary counterpart.");
        Assert.That(transformedBottom[3], Is.EqualTo(160));
        Assert.That(transformedCornerAccent[3], Is.GreaterThan(0),
            "The reflected rounded corner has visible bottom-edge coverage.");
        Assert.That(transformedCornerAccent[0], Is.GreaterThan(transformedCornerAccent[2]),
            "The bottom-only colour, rather than the side border, reaches the rounded corner.");
        Assert.That(ReadBgra(pixels, width, 46, 8), Is.EqualTo(new byte[] { 0, 0, 0, 0 }),
            "The transformed rounded corner remains transparent.");
    }

    [Test]
    public void CpuDrawingCompositesCapturedSvgForegroundAndAlphaOverTheExistingSurface()
    {
        const int width = 8;
        const int height = 4;
        const byte backgroundRed = 100;
        const byte backgroundGreen = 80;
        const byte backgroundBlue = 60;
        byte[] pixels = new byte[width * height * 4];
        for (int offset = 0; offset < pixels.Length; offset += 4)
        {
            pixels[offset] = backgroundBlue;
            pixels[offset + 1] = backgroundGreen;
            pixels[offset + 2] = backgroundRed;
            pixels[offset + 3] = byte.MaxValue;
        }

        using var provider = new HarfBuzzFreeTypeTextProvider();
        var context = new CpuDrawingContext(pixels, width, height, width * 4, provider);
        var foreground = new RgbaColor(200, 100, 50, 255);
        CapturedIcon icon = SvgImage.LoadSvg(Encoding.UTF8.GetBytes(PartialCurrentColourSvg)).Capture(foreground);
        using (context.BeginControl(new LogicalBounds(0, 0, width, height)))
            context.DrawImage(icon, new LogicalBounds(2, 1, 4, 2));

        byte[] partial = ReadBgra(pixels, width, 2, 1);
        Assert.Multiple(() =>
        {
            Assert.That(partial[0], Is.InRange(54, 56));
            Assert.That(partial[1], Is.InRange(89, 91));
            Assert.That(partial[2], Is.InRange(149, 151), "currentColor contributes the captured red channel.");
            Assert.That(partial[3], Is.EqualTo(255));
        });
        Assert.That(ReadBgra(pixels, width, 4, 1), Is.EqualTo(new byte[] { backgroundBlue, backgroundGreen, backgroundRed, 255 }),
            "Transparent pixels in the SVG leave the destination untouched.");
        Assert.That(ReadBgra(pixels, width, 1, 1), Is.EqualTo(new byte[] { backgroundBlue, backgroundGreen, backgroundRed, 255 }),
            "Pixels outside the destination leave the surface untouched.");
    }

    [Test]
    public void ShippedFrameworkAndCaptionArtworkUsesManagedSvgSources()
    {
        Assembly themeAssembly = typeof(SuppliedThemes).Assembly;
        string[] themeResources = themeAssembly.GetManifestResourceNames()
            .Where(name => name.StartsWith("Gubb.Themes.", StringComparison.Ordinal) &&
                name.EndsWith(".gubb", StringComparison.Ordinal))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        const string frameworkDefaultsName = "Gubb.Themes.FrameworkDefaults.gubb";
        Assert.That(themeResources, Does.Contain(frameworkDefaultsName),
            "The embedded framework defaults must be included in the shipped theme resources.");
        Assert.That(themeResources, Does.Contain("Gubb.Themes.GubbVivid.gubb"),
            "The current Gubb Vivid theme must remain in the compiled artwork guard.");

        var requiredArtwork = new HashSet<(string Resource, string Selector, IStyleProperty Property)>
        {
            (frameworkDefaultsName, ".checkbox-checked-mark-image", StyleProperties.ChoiceMarkImage),
            (frameworkDefaultsName, ".radiobutton-checked-mark-image", StyleProperties.ChoiceMarkImage),
            (frameworkDefaultsName, ".listbox-file-image", StyleProperties.ListBoxFileImage),
            (frameworkDefaultsName, ".listbox-folder-image", StyleProperties.ListBoxFolderImage),
            (frameworkDefaultsName, ".tree-disclosure", StyleProperties.ButtonArtworkImage),
            (frameworkDefaultsName, ".tree-disclosure-expanded", StyleProperties.ButtonArtworkImage),
            ("Gubb.Hosting.FrameFallback.gubb", ".gubb-frame-button.gubb-frame-minimise", StyleProperties.CaptionArtworkImage)
        };

        foreach (string resourceName in themeResources)
            CheckSheet(themeAssembly, resourceName);
        CheckSheet(typeof(UiWindow).Assembly, "Gubb.Hosting.FrameFallback.gubb");

        Assert.That(requiredArtwork, Is.Empty,
            "Missing required artwork roles: " + string.Join(", ", requiredArtwork.Select(item =>
                $"{item.Resource}: {item.Selector} {PropertyName(item.Property)}")));

        void CheckSheet(Assembly assembly, string resourceName)
        {
            StyleSheet sheet = LoadStyleSheet(assembly, resourceName);
            foreach (StyleRule rule in sheet.Rules)
            foreach (IStyleDeclaration declaration in rule.Declarations)
            {
                IconImage? image = declaration.ValueUntyped switch
                {
                    IconImage icon => icon,
                    CssArtworkImage artwork => artwork.Image,
                    _ => null
                };
                if (image is null) continue;

                string detail = $"{resourceName}: {rule.SelectorText} {PropertyName(declaration.PropertyUntyped)}";
                bool required = requiredArtwork.Remove((resourceName, rule.SelectorText, declaration.PropertyUntyped));
                Assert.That(image, Is.TypeOf<SvgImage>(), required
                    ? $"{detail} must contain its required SVG source."
                    : $"{detail} must use the managed SVG reader.");
            }
        }

        StyleSheet LoadStyleSheet(Assembly assembly, string resourceName)
        {
            using Stream stream = assembly.GetManifestResourceStream(resourceName)
                ?? throw new AssertionException($"Missing compiled artwork resource '{resourceName}'.");
            return CompiledUiLoader.LoadStyleSheet(CompiledUiCodec.Read(stream));
        }

        static string PropertyName(IStyleProperty property) => property switch
        {
            StyleProperty<IconImage?> iconProperty => iconProperty.Name,
            StyleProperty<CssArtworkImage?> artworkProperty => artworkProperty.Name,
            _ => property.GetType().Name
        };
    }

    [Test]
    [Platform("Win")]
    public void GdiPolylinePixelsKeepTheClippedBendAcrossRepeatedSameSizeRasters()
    {
        using var surface = new GdiTextProofSurface("Arial", 12, FontWeight.Normal, 144, 100, 80);
        using var renderer = new GdiRenderSession(0);
        using var context = new GdiDrawingContext(surface.DeviceContext, 144,
            new NativeMethods.Rect { Right = surface.Width, Bottom = surface.Height },
            new GdiFontFamilyResolver(), renderer, offsetX: 3, offsetY: 5);
        var control = new LogicalBounds(12, 8, 24, 20);
        var clip = new LogicalBounds(14, 9, 18, 18);
        var line = new Polyline([new LogicalPoint(-6, 4), new LogicalPoint(8, 14), new LogicalPoint(28, 4)]);
        const uint background = 0xff000000;
        surface.FillPixels(0, 0, surface.Width, surface.Height, background);

        using (context.BeginControl(control, clip))
        {
            context.DrawPath(new CustomDrawPolyline(line, 4, new RgbaColor(240, 20, 30, 128)), 2, 1);
            uint[] firstStroke = surface.ReadPixels();
            context.DrawPath(new CustomDrawPolyline(line, 4, new RgbaColor(240, 20, 30, 128)), 2, 1);
            uint[] secondStroke = surface.ReadPixels();

            Assert.That(Channel(firstStroke[42 * surface.Width + 37], 16), Is.InRange(110, 130),
                "One raster covers the bend once over black.");
            Assert.That(Channel(secondStroke[42 * surface.Width + 37], 16), Is.InRange(170, 190),
                "A separate same-size stroke blends independently after its image is released.");
            Assert.That(Channel(firstStroke[34 * surface.Width + 27], 16), Is.InRange(110, 130),
                "The stroke remains visible on its straight arm.");
            Assert.That(secondStroke[32 * surface.Width + 23], Is.EqualTo(background),
                "The crossing stroke is clipped before blending outside the rectangular clip.");
            Assert.That(renderer.PendingAlphaSurfaceCount, Is.Zero,
                "Both same-size raster submissions released their GDI alpha surfaces without retirement work.");
        }
    }

    [Test]
    [Platform("Win")]
    public void GdiDrawingCompositesCapturedSvgForegroundAndAlphaOverTheMemorySurface()
    {
        using var surface = new GdiTextProofSurface("Arial", 12, FontWeight.Normal, 96, 8, 4);
        using var renderer = new GdiRenderSession(0);
        using var context = new GdiDrawingContext(surface.DeviceContext, 96,
            new NativeMethods.Rect { Right = surface.Width, Bottom = surface.Height },
            new GdiFontFamilyResolver(), renderer);
        const uint background = 0xff64503c;
        surface.FillPixels(0, 0, surface.Width, surface.Height, background);

        CapturedIcon icon = SvgImage.LoadSvg(Encoding.UTF8.GetBytes(PartialCurrentColourSvg))
            .Capture(new RgbaColor(200, 100, 50, 255));
        using (context.BeginControl(new LogicalBounds(0, 0, surface.Width, surface.Height)))
            context.DrawImage(icon, new LogicalBounds(2, 1, 4, 2));

        uint[] pixels = surface.ReadPixels();
        uint partial = pixels[1 * surface.Width + 2];
        Assert.Multiple(() =>
        {
            Assert.That(Channel(partial, 16), Is.InRange(149, 151), "currentColor contributes the captured red channel.");
            Assert.That(Channel(partial, 8), Is.InRange(89, 91));
            Assert.That(Channel(partial, 0), Is.InRange(54, 56));
            Assert.That(Channel(partial, 24), Is.EqualTo(255));
            Assert.That(pixels[1 * surface.Width + 4], Is.EqualTo(background), "Transparent SVG pixels preserve the backdrop.");
            Assert.That(pixels[1 * surface.Width + 1], Is.EqualTo(background), "Pixels outside the destination preserve the backdrop.");
        });
    }

    [Test]
    [Platform("Win")]
    public void GdiRotatedCaptionKeepsItsInkInsideTheHostClip()
    {
        var transform = new DrawingTransform(0, 1, -1, 0, 300, 16);
        var hostClip = new LogicalBounds(248, 96, 30, 110);
        AssertGdiCaptionClip("Gubb: Wide caption, rotated",
            layout => new LogicalBounds(24, 24, layout.Width + 4, layout.Height + 4),
            TextAlignment.Left, transform, hostClip, expectVerticalInk: true);
    }

    [TestCase(0)]
    [TestCase(40)]
    [Platform("Win")]
    public void GdiCaptionKeepsItsInkInsideTheHostClipAtApplicationZoom101(double clipLeft)
    {
        var applicationZoom = new DrawingTransform(1.01, 0, 0, 1.01, 0, 0);
        var hostClip = new LogicalBounds(clipLeft, 0, 90, 320);
        AssertGdiCaptionClip("Gubb: Wide caption, rotated",
            _ => new LogicalBounds(0, 0, 200, 24),
            TextAlignment.Left, applicationZoom, hostClip, expectVerticalInk: false);
    }

    [Test]
    [Platform("Win")]
    public void GdiRightAlignedCaptionKeepsItsInkInsideTheHostClipAtApplicationZoom101()
    {
        const string caption = "Wide caption, clipped on both sides";
        var applicationZoom = new DrawingTransform(1.01, 0, 0, 1.01, 0, 0);
        var hostClip = new LogicalBounds(16, 0, 90, 320);
        AssertGdiCaptionClip(caption,
            layout => new LogicalBounds(0, 0, layout.Lines[0].LogicalAdvance() + 12.5, 24),
            TextAlignment.Right, applicationZoom, hostClip, expectVerticalInk: false);
    }

    private static void AssertGdiCaptionClip(string caption,
        Func<PreparedTextLayout, LogicalBounds> getCaptionBounds, TextAlignment alignment,
        DrawingTransform transform, LogicalBounds hostClip, bool expectVerticalInk)
    {
        const int width = 320;
        const int height = 320;
        const uint background = 0xff182430;
        var foreground = new RgbaColor(240, 220, 60, 255);
        using var surface = new GdiTextProofSurface("Arial", 16, FontWeight.Normal, 96, width, height);
        var families = new GdiFontFamilyResolver();
        using var provider = new GdiTextShapingProvider(surface.DeviceContext, families);
        using var preparation = new TextPreparation(provider);
        PreparedTextLayout layout = preparation.PrepareSingleLine(caption, "Arial", 16);
        LogicalBounds captionBounds = getCaptionBounds(layout);
        var command = new CustomDrawText(layout, foreground, captionBounds, alignment);
        using var renderer = new GdiRenderSession(0);

        uint[] Render(LogicalBounds? clipBounds)
        {
            surface.FillPixels(0, 0, width, height, background);
            using (var context = new GdiDrawingContext(surface.DeviceContext, 96,
                new NativeMethods.Rect { Right = width, Bottom = height },
                families, renderer, provider, textPreparation: preparation))
            using (clipBounds is { } clip
                ? context.BeginControl(new LogicalBounds(0, 0, width, height), clip)
                : context.BeginControl(new LogicalBounds(0, 0, width, height)))
            {
                TransformedCustomDrawing.Draw(context, command, transform, 0, 0);
            }

            return surface.ReadPixels();
        }

        uint[] reference = Render(null);
        uint[] clipped = Render(hostClip);
        int referenceInkCount = 0;
        int referenceInkOutsideClipCount = 0;
        int clippedInkCount = 0;
        int differentPixels = 0;
        int inkTop = height;
        int inkBottom = 0;
        int inkLeft = width;
        int inkRight = 0;

        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int index = y * width + x;
            bool insideClip = x >= hostClip.X && x < hostClip.Right &&
                y >= hostClip.Y && y < hostClip.Bottom;
            bool referenceHasInk = reference[index] != background;
            bool clippedHasInk = clipped[index] != background;
            uint expected = insideClip ? reference[index] : background;
            if (clipped[index] != expected) differentPixels++;

            if (referenceHasInk)
            {
                referenceInkCount++;
                inkLeft = Math.Min(inkLeft, x);
                inkTop = Math.Min(inkTop, y);
                inkRight = Math.Max(inkRight, x);
                inkBottom = Math.Max(inkBottom, y);
                if (!insideClip) referenceInkOutsideClipCount++;
            }
            if (insideClip && clippedHasInk) clippedInkCount++;
        }

        Assert.Multiple(() =>
        {
            Assert.That(referenceInkCount, Is.GreaterThan(0), "The unclipped caption has visible ink.");
            if (expectVerticalInk)
                Assert.That(inkBottom - inkTop, Is.GreaterThan((inkRight - inkLeft) * 2),
                    "The long caption's ink is vertical after the quarter-turn.");
            Assert.That(referenceInkOutsideClipCount, Is.GreaterThan(0),
                "The clip removes visible parts of the unclipped caption.");
            Assert.That(clippedInkCount, Is.GreaterThan(0), "The clip retains visible caption ink.");
            Assert.That(differentPixels, Is.Zero,
                "The clipped output matches the unclipped caption inside the clip and keeps the background outside it.");
        });
    }

    [Test]
    public void CpuRotatedCaptionMatchesItsCropAtFractionalScale()
    {
        const int width = 400;
        const int height = 400;
        const double scale = 1.5;
        const string caption = "Rotated caption";

        using var provider = new HarfBuzzFreeTypeTextProvider();
        using var preparation = new TextPreparation(provider);
        PreparedTextLayout layout = preparation.PrepareSingleLine(caption, "Noto Sans", 16);
        var captionBounds = new LogicalBounds(15, 40, 195, layout.Height);
        var transform = new DrawingTransform(0, 1, -1, 0, 300, 16);
        var command = new CustomDrawText(layout, new RgbaColor(240, 220, 60, 255), captionBounds, TextAlignment.Left);

        byte[] Render(LogicalBounds hostClip)
        {
            byte[] pixels = new byte[width * height * 4];
            var context = new CpuDrawingContext(pixels, width, height, width * 4, provider, scale);
            using (context.BeginControl(new LogicalBounds(0, 0, width / scale, height / scale), hostClip))
                TransformedCustomDrawing.Draw(context, command, transform, 0, 0);

            return pixels;
        }

        var fullView = new LogicalBounds(0, 0, width / scale, height / scale);
        var hostClip = new LogicalBounds(0, 56, fullView.Width, 56);
        byte[] reference = Render(fullView);
        byte[] clipped = Render(hostClip);
        int clipTop = (int)Math.Round(hostClip.Y * scale, MidpointRounding.AwayFromZero);
        int clipBottom = (int)Math.Round(hostClip.Bottom * scale, MidpointRounding.AwayFromZero);
        int stride = width * 4;
        bool inkInsideClip = false;
        bool inkOutsideClip = false;

        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            if (reference[(y * width + x) * 4 + 3] == 0) continue;
            if (y >= clipTop && y < clipBottom) inkInsideClip = true;
            else inkOutsideClip = true;
        }

        Assert.That(inkInsideClip, Is.True, "The host clip retains visible caption ink.");
        Assert.That(inkOutsideClip, Is.True, "The host clip discards other visible caption ink.");

        reference.AsSpan(0, clipTop * stride).Clear();
        reference.AsSpan(clipBottom * stride).Clear();
        Assert.That(reference.AsSpan().SequenceEqual(clipped), Is.True,
            "The clipped caption matches the unclipped pixels within the host clip and draws nothing outside it.");
    }

    [Test]
    public void Compiled_html_checkbox_uses_current_colour_svg_and_can_reset_dark_marker_radius()
    {
        const string svg = "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 16 16\"><path fill=\"currentColor\" d=\"M4 4h8v8H4z\"/></svg>";
        string data = Convert.ToBase64String(Encoding.UTF8.GetBytes(svg));
        RgbaColor authorColour = new(18, 52, 86, 255);
        CompiledUiDescription source = HtmlUiCompiler.Compile($$"""
            <style>
              #choice { color: #123456;
                -gubb-choice-mark-image: url("data:image/svg+xml;base64,{{data}}");
                -gubb-checkbox-marker-radius: 0px; }
            </style>
            <div><input id="choice" type="checkbox" checked></div>
            """, "checkbox.html");
        using var encoded = new MemoryStream();
        CompiledUiCodec.Write(encoded, source);
        encoded.Position = 0;
        CompiledUiDescription roundTripped = CompiledUiCodec.Read(encoded);
        using PreparedUi prepared = CompiledUiLoader.Prepare(roundTripped);
        using var root = new UiRoot();
        root.SetThemeStyleSheets([SuppliedThemes.GubbDark]);
        root.AddChild(prepared.Instance);
        var resolver = new StyleResolver();
        resolver.Update(root);
        CheckBox checkBox = prepared.Instance.Find<CheckBox>("choice")!;
        Assert.That(checkBox.TryGetEffectiveStyle(StyleProperties.CheckBoxMarkerRadius,
            out EffectiveStyle<double> themedRadius), Is.True);
        Assert.That(themedRadius.Value, Is.EqualTo(3));
        CheckBoxDrawing themedDrawing = (CheckBoxDrawing)checkBox.CaptureDrawing();
        Assert.That(themedDrawing.ChoiceArtwork!.Value.MarkerRadius, Is.EqualTo(3));

        root.SetStyleSheets([prepared.StyleSheet]);
        resolver.Update(root);
        Assert.That(checkBox.TryGetEffectiveStyle(StyleProperties.CheckBoxMarkerRadius,
            out EffectiveStyle<double> authoredRadius), Is.True);
        Assert.That(authoredRadius.Value, Is.Zero);
        CheckBoxDrawing checkDrawing = (CheckBoxDrawing)checkBox.CaptureDrawing();
        Assert.That(checkDrawing.ChoiceArtwork!.Value.MarkerRadius, Is.Zero);
        CapturedIcon marker = checkDrawing.ChoiceArtwork!.Value.MarkImage!.Value;
        Assert.That(marker.Source, Is.TypeOf<SvgImage>());
        Assert.That(marker.Foreground, Is.EqualTo(authorColour));

        var themedImage = Render(themedDrawing);
        var authoredImage = Render(checkDrawing);
        Assert.That(authoredImage.Bounds, Is.EqualTo(themedImage.Bounds),
            "Resetting the radius keeps the checkbox tick in the same bounds.");
        ReadOnlySpan<byte> pixels = authoredImage.Payload.Source.RgbaPixels;
        int centrePixel = (authoredImage.Payload.Source.Height / 2 * authoredImage.Payload.Source.Width + authoredImage.Payload.Source.Width / 2) * 4;
        Assert.That(pixels[centrePixel], Is.EqualTo(authorColour.R));
        Assert.That(pixels[centrePixel + 1], Is.EqualTo(authorColour.G));
        Assert.That(pixels[centrePixel + 2], Is.EqualTo(authorColour.B));
        Assert.That(pixels[centrePixel + 3], Is.GreaterThan(0),
            "The rendered currentColor SVG uses the author's checkbox colour.");

        static VulkanDrawPayloadView<VulkanImageDraw> Render(CheckBoxDrawing drawing)
        {
            var bounds = new LogicalBounds(0, 0, 24, 24);
            using var context = new VulkanDrawingContext(1, 0, 0, bounds, new PixelBounds(0, 0, 24, 24));
            using (context.BeginControl(bounds, bounds))
                drawing.Draw(context, bounds.Width, bounds.Height);
            return context.Operations.Payloads<VulkanImageDraw>().Single();
        }
    }

    [Test]
    public void Captured_svg_button_keeps_its_source_and_colour_when_live_button_changes()
    {
        const string svg = """
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24">
              <path fill="currentColor" d="M0 0h24v24H0z"/>
            </svg>
            """;
        var originalIcon = SvgImage.LoadSvg(Encoding.UTF8.GetBytes(svg));
        var replacementIcon = SvgImage.LoadSvg(Encoding.UTF8.GetBytes(svg.Replace("24v24", "12v12", StringComparison.Ordinal)));
        using var root = new UiRoot();
        var button = new Button("Run") { Icon = originalIcon };
        button.AddClass("icon-snapshot");
        root.AddChild(button);

        RgbaColor originalColour = new(18, 52, 86, 255);
        RgbaColor replacementColour = new(170, 34, 51, 255);
        var resolver = new StyleResolver();
        StyleSheet Colours(RgbaColor colour) => new(
        [
            new StyleRule(".icon-snapshot", new StyleDeclaration<RgbaColor>(StyleProperties.Color,
                StyleValue<RgbaColor>.From(colour))),
            new StyleRule(".icon-snapshot", new StyleDeclaration<TextAlignment>(StyleProperties.TextAlign,
                StyleValue<TextAlignment>.From(TextAlignment.Left)))
        ]);
        root.SetStyleSheets([Colours(originalColour)]);
        resolver.Update(root, 120, 40);

        var captured = (ButtonDrawing)button.CaptureDrawing();
        CapturedIcon capturedIcon = captured.Icon!.Value;
        Assert.That(capturedIcon.Source, Is.SameAs(originalIcon));
        Assert.That(capturedIcon.Foreground, Is.EqualTo(originalColour));

        button.Icon = replacementIcon;
        root.SetStyleSheets([Colours(replacementColour)]);
        resolver.Update(root, 120, 40);

        using var drawing = new VulkanDrawingContext(1.5, 0, 0, new LogicalBounds(0, 0, 120, 40),
            new PixelBounds(4, 20, 12, 12));
        LogicalBounds control = new(0, 0, 120, 40);
        using (drawing.BeginControl(control, control))
            captured.Draw(drawing, control.Width, control.Height);

        var image = drawing.Operations.Payloads<VulkanImageDraw>().Single();
        Assert.That(image.Bounds.Width, Is.EqualTo(24));
        Assert.That(image.Bounds.Height, Is.EqualTo(24));
        Assert.That(image.Clip, Is.EqualTo(new PixelBounds(4, 20, 12, 12)));
        Assert.That(image.Payload.Source.Width, Is.EqualTo(24));
        Assert.That(image.Payload.Source.Height, Is.EqualTo(24));
        Assert.That(image.Payload.Source.RgbaPixels.ToArray().Chunk(4).All(pixel =>
            pixel[0] == originalColour.R && pixel[1] == originalColour.G && pixel[2] == originalColour.B && pixel[3] == 255), Is.True);
        Assert.That(capturedIcon.Resolve(24, 24), Is.SameAs(image.Payload.Source),
            "The SVG should reuse its most recent raster at the same destination size.");

        var current = (ButtonDrawing)button.CaptureDrawing();
        Assert.That(current.Icon!.Value.Source, Is.SameAs(replacementIcon));
        Assert.That(current.Icon.Value.Foreground, Is.EqualTo(replacementColour));
    }

    private static byte[] ReadBgra(byte[] pixels, int width, int x, int y)
    {
        int offset = (y * width + x) * 4;
        return pixels.AsSpan(offset, 4).ToArray();
    }

    private static void AssertBgraNear(byte[] actual, byte[] expected, int tolerance, string message)
    {
        for (int channel = 0; channel < actual.Length; channel++)
            Assert.That(actual[channel], Is.InRange(expected[channel] - tolerance, expected[channel] + tolerance),
                $"{message} (BGRA channel {channel}).");
    }

    private static void AssertPolylinePixel(byte[] pixels, int width, int x, int y, int expectedRed, string message)
    {
        int red = pixels[(y * width + x) * 4 + 2];
        Assert.That(red, Is.InRange(expectedRed - 12, expectedRed + 12), message);
    }

    private static byte Channel(uint argb, int shift) => (byte)(argb >> shift);
}
