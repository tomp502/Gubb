using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using Gubb.Assets;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Hosting;
using Gubb.Hosting.Win32;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Themes;
using Gubb.TextLayout;
using Gubb.Ui;

namespace Gubb.Proofs.Win32;

/// <summary>Bounded, headless evidence for Win32 GDI text measurement and drawing.</summary>
internal static class GdiTextProof
{
    private const int MaximumFixtureLength = 256;
    private const uint Ink = 0x00FFFFFF;
    // COLORREF is 0x00BBGGRR; the DIB exposes the resulting 0x00RRGGBB channels.
    private static readonly RgbColor EditorForeground = new(24, 24, 24);
    private static readonly uint Selection = ColorRef(new RgbColor(0, 80, 220));

    internal static int Run()
    {
        var evidence = new List<object>();
        using var retainedSurface = new GdiTextProofSurface("Arial", 18, FontWeight.Normal, 96, 900, 430);
        object retainedFrame = RunRetainedCaretDamageReplay(retainedSurface);
        object rendererWarmup = WarmRendererRetirement();
        object typedGradientBox = RunTypedGradientBox(retainedSurface);
        object xpCaptionFrame = RunXpCaptionFrameProof();
        object groupedCaptionFrame = RunGroupedCaptionFrameProof();
        object frameGradientClip = RunFrameGradientClipProof();
        object frameSideBorders = RunFrameSideBorderProof();
        object nativeFamilyAliases = RunNativeFamilyAliasProof(retainedSurface);
        int beforeObjects = GdiTextProofSurface.LiveGdiObjects();
        var nativeWeightsByDpi = new Dictionary<uint, HashSet<int>>();
        foreach (string family in new[] { "Arial" })
        foreach (FontWeight weight in new[] { FontWeight.Normal, FontWeight.Bold })
        foreach (uint dpi in new uint[] { 96, 144 })
        {
            var timer = Stopwatch.StartNew();
            using var surface = new GdiTextProofSurface(family, 18, weight, dpi, 900, 430);
            Require(string.Equals(surface.Face, "Arial", StringComparison.OrdinalIgnoreCase),
                $"Requested Arial but selected face was '{surface.Face}'.");
            int expectedNativeWeight = weight == FontWeight.Bold ? 700 : 400;
            Require(surface.NativeWeight == expectedNativeWeight,
                $"Expected native font weight {expectedNativeWeight}, received {surface.NativeWeight}.");
            if (!nativeWeightsByDpi.TryGetValue(dpi, out HashSet<int>? weights))
                nativeWeightsByDpi.Add(dpi, weights = []);
            weights.Add(surface.NativeWeight);
            int createdObjects = GdiTextProofSurface.LiveGdiObjects();
            var item = new FixtureReceipt(family, weight.ToString(), dpi, surface.Face,
                surface.NativeWeight, surface.Ascent, surface.LineHeight, surface.Width, surface.Height,
                createdObjects - beforeObjects);

            try
            {
                RunDrawTiming(surface, item);
                RunFindAndPassword(surface, dpi, item);
                RunEditor(surface, dpi, item);
                RunCaretDamageReplay(surface, dpi, item);
                RunMessageLayout(surface, dpi, item);
                RunLifetimeAndInputChecks(surface, family, dpi, item);
                surface.Clear();
                int pixelCount = CountInk(surface.ReadPixels());
                item.TotalMilliseconds = timer.Elapsed.TotalMilliseconds;
                item.FinalPixels = pixelCount;
                item.LiveObjectsBeforeDispose = GdiTextProofSurface.LiveGdiObjects();
            }
            finally { surface.Dispose(); }
            item.LiveObjectsAfterDispose = GdiTextProofSurface.LiveGdiObjects();
            Require(item.LiveObjectsAfterDispose == beforeObjects,
                $"GDI object count did not return to baseline ({beforeObjects} before, {item.LiveObjectsAfterDispose} after).");
            evidence.Add(item);
        }
        Require(nativeWeightsByDpi.Values.All(weights => weights.SetEquals([400, 700])),
            "Regular and bold native weights were not both exercised at each DPI.");

        Console.WriteLine(JsonSerializer.Serialize(new
        {
            proof = "gdi-text",
            status = "passed",
            scope = "Latin only; bounded headless GDI surface; no window created",
            sources = new[] { "src/Gubb.Rendering.Text/PortableTextPreparation.cs", "src/Gubb.Hosting/UiWindow.MessageDialog.cs" },
            liveObjectsAtStart = beforeObjects,
            retainedFrame,
            rendererWarmup,
            typedGradientBox,
            xpCaptionFrame,
            groupedCaptionFrame,
            frameGradientClip,
            frameSideBorders,
            nativeFamilyAliases,
            fixtures = evidence
        }));
        return 0;
    }

    private static object RunXpCaptionFrameProof()
    {
        var receipts = new List<object>();
        int beforeObjects = GdiTextProofSurface.LiveGdiObjects();
        {
            using var sampler = new FrameThemeSampler();
            using var renderer = new GdiRenderSession(0);
            using var root = new UiRoot();
            root.SetThemeStyleSheets([]);
            using var coordinator = new ControlCoordinator(root, static () => { },
                prepareEditor: renderer.PrepareEditor, prepareTextBox: renderer.PrepareTextBox,
                measureText: renderer.MeasureText);
            foreach (uint dpi in new uint[] { 96, 120, 144 })
            foreach (var scenario in new[]
            {
                (Name: "restored", Width: 420d, ReferenceX: 80d, Height: 260d, TitleHeight: 32d, Border: 1d,
                    Maximised: false, Policy: UiFrameCaptionPolicy.Standard),
                (Name: "maximised", Width: 420d, ReferenceX: 80d, Height: 260d, TitleHeight: 32d, Border: 0d,
                    Maximised: true, Policy: UiFrameCaptionPolicy.Standard),
                (Name: "compact-close-only", Width: 420d, ReferenceX: 80d, Height: 160d, TitleHeight: 24d, Border: 1d,
                    Maximised: false, Policy: UiFrameCaptionPolicy.CloseOnly),
                (Name: "narrow-fractional", Width: 144d, ReferenceX: 8d, Height: 260d, TitleHeight: 32d, Border: 1d,
                    Maximised: false, Policy: UiFrameCaptionPolicy.Standard)
            })
            {
                double logicalWidth = scenario.Width;
                double scale = dpi / 96d;
                int pixelWidth = checked((int)Math.Round(logicalWidth * scale, MidpointRounding.AwayFromZero));
                int pixelHeight = checked((int)Math.Round(scenario.Height * scale, MidpointRounding.AwayFromZero));
                using var surface = new GdiTextProofSurface("Arial", 18, FontWeight.Normal, dpi, pixelWidth, pixelHeight);
                StyleSheet[] theme = [SuppliedThemes.WindowsXpBlue];
                FrameThemePalette palette = sampler.Sample(theme, UiNativeTargetKind.Win32, active: true,
                    hovered: 0, pressed: 0, contentWidth: logicalWidth, contentHeight: scenario.Height);
                Require(palette.Treatment == FrameThemeTreatment.WindowsXpBlue,
                    "The supplied XP theme did not select XP caption drawing.");
                double frameTopBorder = palette.Border?.Top?.Width ?? 0;
                FrameThemePartPalette captionBand = palette.CaptionBand ??
                    throw new InvalidOperationException("The XP theme did not provide an authored caption band.");
                double captionTopBorder = captionBand.Border?.Top?.Width ?? 0;
                double captionBottomBorder = captionBand.Border?.Bottom?.Width ?? 0;
                Require(frameTopBorder == 1 && captionTopBorder == 0 && captionBottomBorder == 1,
                    $"The XP frame edge geometry changed: outer top {frameTopBorder}px, caption top {captionTopBorder}px, " +
                    $"caption bottom {captionBottomBorder}px.");
                var frame = new UiFrameSnapshot(UiNativeTargetKind.Win32, string.Empty, true,
                    scenario.Maximised, 0, 0, scenario.Border, scenario.TitleHeight, palette, scenario.Policy);
                var viewport = new LogicalBounds(0, 0, logicalWidth, scenario.Height);
                var geometry = new UiGeometrySnapshot(new WindowGeometry(viewport, scale),
                    checked((uint)pixelWidth), checked((uint)pixelHeight), Frame: frame);
                coordinator.Update(viewport);
                surface.Clear();
                using (ControlFrame content = coordinator.Capture())
                    renderer.Draw(content, null, geometry, new UiNativePaintTarget(surface.DeviceContext));

                uint[] pixels = surface.ReadPixels();
                int referenceX = checked((int)Math.Floor(scenario.ReferenceX * scale));
                double upperBandEdge = frameTopBorder + captionTopBorder;
                double lowerBandEdge = scenario.TitleHeight - captionBottomBorder;
                int bandTop = checked((int)Math.Round(upperBandEdge * scale, MidpointRounding.AwayFromZero));
                int bandBottom = checked((int)Math.Round(lowerBandEdge * scale, MidpointRounding.AwayFromZero));
                var buttonReceipts = new List<object>();
                for (int button = 1; button <= 3; button++)
                {
                    if (!UiFrameChromeLayout.IsButtonPresent(button, scenario.Policy)) continue;
                    LogicalBounds slot = UiFrameChromeLayout.ButtonBounds(button, logicalWidth,
                        scenario.Maximised ? 0 : scenario.Border, scenario.TitleHeight, CaptionLayout.Ordinary);
                    Require(scenario.ReferenceX < slot.X,
                        $"The XP caption reference sample at logical x={scenario.ReferenceX} is not left of button {button} " +
                        $"at {dpi} DPI in {scenario.Name}.");
                    int buttonX = checked((int)Math.Round((slot.X + slot.Width / 2) * scale,
                        MidpointRounding.AwayFromZero));
                    int firstDifference = -1, lastDifference = -1;
                    for (int y = bandTop; y < bandBottom; y++)
                        if (pixels[y * pixelWidth + buttonX] != pixels[y * pixelWidth + referenceX])
                        {
                            if (firstDifference < 0) firstDifference = y;
                            lastDifference = y;
                        }
                    Require(firstDifference >= 0,
                        $"The XP caption button {button} had no visible face at {dpi} DPI in {scenario.Name}.");
                    int upperGap = firstDifference - bandTop;
                    int lowerGap = bandBottom - lastDifference - 1;
                    Require(upperGap > 0 && lowerGap > 0,
                        $"The XP caption button {button} touched an authored rim at {dpi} DPI in {scenario.Name}: " +
                        $"upper background gap {upperGap}px, lower background gap {lowerGap}px.");
                    Require(Math.Abs(upperGap - lowerGap) <= 1,
                        $"The XP caption button {button} has unbalanced rim gaps at {dpi} DPI in {scenario.Name}: " +
                        $"upper {upperGap}px, lower {lowerGap}px.");
                    buttonReceipts.Add(new { button, hitSlot = slot.ToString(), buttonX,
                        upperBackgroundGapPixels = upperGap, lowerBackgroundGapPixels = lowerGap });
                }
                Require(buttonReceipts.Count == (scenario.Policy == UiFrameCaptionPolicy.CloseOnly ? 1 : 3),
                    $"The {scenario.Name} caption did not draw its expected button set.");
                receipts.Add(new { scenario = scenario.Name, dpi, logicalWidth, logicalReferenceX = scenario.ReferenceX,
                    pixelWidth, dpiScale = scale, logicalTitleHeight = scenario.TitleHeight,
                    maximised = scenario.Maximised, captionPolicy = scenario.Policy.ToString(),
                    captionBandEdgesLogical = new { frameTopBorder, captionTopBorder, captionBottomBorder, upperBandEdge, lowerBandEdge },
                    buttons = buttonReceipts });
            }
        }
        int afterObjects = GdiTextProofSurface.LiveGdiObjects();
        Require(afterObjects == beforeObjects,
            $"XP caption DIB rendering changed live GDI objects: {beforeObjects} before, {afterObjects} after.");
        return new { fixture = "XP Blue caption rendered through GDI into an in-memory DIB", noWindow = true,
            scenarios = receipts, liveGdiObjectsBefore = beforeObjects,
            liveGdiObjectsAfter = afterObjects };
    }

    private static object RunGroupedCaptionFrameProof()
    {
        int beforeObjects = GdiTextProofSurface.LiveGdiObjects();
        const double logicalWidth = 420, logicalHeight = 260, titleHeight = 32, border = 1;
        StyleSheet stock = SuppliedThemes.Windows7;
        StyleSheet copy = new(stock.Rules, ThemeAppearance.Light);
        var receipts = new List<object>();

        (uint[] Pixels, FrameThemePalette Palette, int Width, int Height) Draw(
            uint dpi, StyleSheet theme, UiFrameCaptionPolicy policy)
        {
            double scale = dpi / 96d;
            int pixelWidth = checked((int)Math.Round(logicalWidth * scale, MidpointRounding.AwayFromZero));
            int pixelHeight = checked((int)Math.Round(logicalHeight * scale, MidpointRounding.AwayFromZero));
            using var surface = new GdiTextProofSurface("Arial", 18, FontWeight.Normal, dpi, pixelWidth, pixelHeight);
            using var renderer = new GdiRenderSession(0);
            using var root = new UiRoot();
            root.SetThemeStyleSheets([theme]);
            using var coordinator = new ControlCoordinator(root, static () => { },
                prepareEditor: renderer.PrepareEditor, prepareTextBox: renderer.PrepareTextBox,
                measureText: renderer.MeasureText);
            using var sampler = new FrameThemeSampler();
            FrameThemePalette palette = sampler.Sample([theme], UiNativeTargetKind.Win32, active: true,
                hovered: 0, pressed: 0, contentWidth: logicalWidth, contentHeight: logicalHeight);
            Require(palette.CaptionLayout == CaptionLayout.Grouped,
                "The compiled Windows 7 sheet did not resolve the grouped caption shape.");
            var viewport = new LogicalBounds(0, 0, logicalWidth, logicalHeight);
            var frame = new UiFrameSnapshot(UiNativeTargetKind.Win32, string.Empty, true, false,
                0, 0, border, policy == UiFrameCaptionPolicy.CloseOnly ? 24 : titleHeight,
                palette, policy, CaptionLayout: palette.CaptionLayout);
            LogicalBounds contentBounds = new(0, 0, logicalWidth - border * 2,
                logicalHeight - frame.TitleHeight - border);
            var geometry = new UiGeometrySnapshot(new WindowGeometry(contentBounds, scale),
                checked((uint)pixelWidth), checked((uint)pixelHeight), border, frame.TitleHeight, Frame: frame);
            coordinator.Update(contentBounds);
            surface.Clear();
            using (ControlFrame content = coordinator.Capture())
                renderer.Draw(content, null, geometry, new UiNativePaintTarget(surface.DeviceContext));
            return (surface.ReadPixels(), palette, pixelWidth, pixelHeight);
        }

        foreach (uint dpi in new uint[] { 96, 120, 144, 168 })
        {
            (uint[] stockPixels, FrameThemePalette stockPalette, int pixelWidth, int pixelHeight) =
                Draw(dpi, stock, UiFrameCaptionPolicy.Standard);
            (uint[] copyPixels, FrameThemePalette copyPalette, _, _) = Draw(dpi, copy, UiFrameCaptionPolicy.Standard);
            Require(stockPalette.Treatment == FrameThemeTreatment.Windows7 &&
                copyPalette.Treatment == FrameThemeTreatment.Generic,
                "The copied caption sheet must not rely on supplied-theme identity.");
            Require(stockPixels.AsSpan().SequenceEqual(copyPixels),
                $"Stock and copied compiled caption paint differed at {dpi} DPI.");

            double scale = dpi / 96d;
            int px(double value) => checked((int)Math.Round(value * scale, MidpointRounding.AwayFromZero));
            LogicalBounds maximise = UiFrameChromeLayout.ButtonBounds(2, logicalWidth, border, titleHeight,
                stockPalette.CaptionLayout);
            int seamX = px(maximise.X), seamY = px(maximise.Y + maximise.Height / 2);
            RgbaColor seamColour = stockPalette.Maximise.Border?.Left?.Color ??
                stockPalette.Minimise.Border?.Right?.Color ?? throw new InvalidOperationException("Missing authored seam colour.");
            uint actualSeamPixel = stockPixels[seamY * pixelWidth + seamX];
            int beforeSeamHit = UiFrameChromeLayout.HitButtonPixels(seamX - 1, seamY, scale,
                logicalWidth, border, titleHeight, stockPalette.CaptionLayout);
            int seamHit = UiFrameChromeLayout.HitButtonPixels(seamX, seamY, scale,
                logicalWidth, border, titleHeight, stockPalette.CaptionLayout);
            int afterSeamHit = UiFrameChromeLayout.HitButtonPixels(seamX + 1, seamY, scale,
                logicalWidth, border, titleHeight, stockPalette.CaptionLayout);
            Require(beforeSeamHit == 1 && seamHit == 2 && afterSeamHit == 2,
                $"The {dpi} DPI caption seam hit map did not place the shared edge in the right-hand slot: " +
                $"hits={beforeSeamHit}/{seamHit}/{afterSeamHit}, pixels={seamX - 1}/{seamX}/{seamX + 1}.");
            string seamNeighbours = string.Join(" ", Enumerable.Range(-2, 5).Select(dx =>
            {
                int x = Math.Clamp(seamX + dx, 0, pixelWidth - 1);
                uint pixel = stockPixels[seamY * pixelWidth + x];
                return $"{dx:+#;-#;0}:{pixel:X8}";
            }));
            Require(actualSeamPixel == Pixel(seamColour),
                $"The single compiled vertical seam was absent at {dpi} DPI; slot={maximise}; expected={Pixel(seamColour):X8}; " +
                $"actual@({seamX},{seamY})={actualSeamPixel:X8}; neighbours={seamNeighbours}; " +
                $"sampled edges left={stockPalette.Maximise.Border?.Left?.Color}, right={stockPalette.Maximise.Border?.Right?.Color}, " +
                $"siblingRight={stockPalette.Minimise.Border?.Right?.Color}.");

            FrameThemeEdge outerTop = stockPalette.Border?.Top ??
                throw new InvalidOperationException("Missing outer caption rim.");
            Require(stockPixels[px(40)] == Pixel(outerTop.Color),
                $"The compiled outer top rim was absent at {dpi} DPI.");

            LogicalBounds close = UiFrameChromeLayout.ButtonBounds(3, logicalWidth, border, titleHeight,
                stockPalette.CaptionLayout);
            int closeBottom = px(close.Bottom) - 1;
            int closeLeft = px(close.X), closeRight = px(close.Right) - 1;
            int closeInterior = px(close.X + Math.Min(stockPalette.Close.Radius + 2, close.Width / 3));
            Require(stockPixels[closeBottom * pixelWidth + closeRight] != stockPixels[closeBottom * pixelWidth + closeInterior],
                $"The exposed right lower face corner was square at {dpi} DPI.");

            (uint[] compactPixels, FrameThemePalette compactPalette, int compactWidth, _) =
                Draw(dpi, stock, UiFrameCaptionPolicy.CloseOnly);
            LogicalBounds compactClose = UiFrameChromeLayout.ButtonBounds(3, logicalWidth, border, 24,
                compactPalette.CaptionLayout);
            int compactBottom = px(compactClose.Bottom) - 1;
            int compactLeft = px(compactClose.X), compactRight = px(compactClose.Right) - 1;
            int compactInteriorLeft = px(compactClose.X + compactPalette.Close.Radius + 2);
            int compactInteriorRight = px(compactClose.Right - compactPalette.Close.Radius - 2);
            Require(compactPixels[compactBottom * compactWidth + compactLeft] !=
                    compactPixels[compactBottom * compactWidth + compactInteriorLeft],
                $"The compact CloseOnly left corner was square at {dpi} DPI.");
            Require(compactPixels[compactBottom * compactWidth + compactRight] !=
                    compactPixels[compactBottom * compactWidth + compactInteriorRight],
                $"The compact CloseOnly right corner was square at {dpi} DPI.");

            receipts.Add(new { dpi, stockAndCopyPixelIdentical = true, groupedLayout = stockPalette.CaptionLayout.ToString(),
                seamLogicalBounds = new LogicalBounds(maximise.X, maximise.Y, stockPalette.Maximise.Border?.Left?.Width ?? 0, maximise.Height),
                seamPixels = new { before = seamX - 1, edge = seamX, after = seamX + 1,
                    hitCodes = new[] { beforeSeamHit, seamHit, afterSeamHit }, edgeColour = actualSeamPixel },
                outerTopColour = outerTop.Color, compactCloseBounds = compactClose,
                exposedLowerCorners = new[] { "left", "right" }, surface = "top-down DIB; no HWND" });
        }
        int afterObjects = GdiTextProofSurface.LiveGdiObjects();
        Require(afterObjects == beforeObjects,
            $"Grouped caption DIB rendering changed live GDI objects: {beforeObjects} before, {afterObjects} after.");
        return new { fixture = "compiled grouped caption rendered by GDI into an in-memory DIB", noWindow = true,
            scales = receipts, liveGdiObjectsBefore = beforeObjects, liveGdiObjectsAfter = afterObjects };
    }

    private static object RunFrameGradientClipProof()
    {
        int beforeObjects = GdiTextProofSurface.LiveGdiObjects();
        const int width = 420, height = 260;
        const double titleHeight = 32, border = 6;
        RgbColor surfaceTop = new(240, 32, 32), surfaceBottom = new(32, 32, 240);
        RgbColor bandTop = new(32, 220, 32), bandBottom = new(230, 220, 32);
        StyleSheet authored = CreateFrameGradientStyles();
        StyleSheet xpBase = new(SuppliedThemes.WindowsXpBlue.Rules, ThemeAppearance.Light);
        uint side, bottom, roundedBand, lowerBand, roundedCorner, client;
        {
            using var surface = new GdiTextProofSurface("Arial", 18, FontWeight.Normal, 96, width, height);
            using var renderer = new GdiRenderSession(0);
            using var root = new UiRoot();
            root.SetThemeStyleSheets([xpBase, authored]);
            using var coordinator = new ControlCoordinator(root, static () => { },
                prepareEditor: renderer.PrepareEditor, prepareTextBox: renderer.PrepareTextBox,
                measureText: renderer.MeasureText);
            using var sampler = new FrameThemeSampler();
            FrameThemePalette palette = sampler.Sample([xpBase, authored], UiNativeTargetKind.Win32, true, 0, 0, width, height);
            Require(palette.SurfacePart is { ArtworkWinner: true, Artwork: "xp-blue", ImageWinner: true } &&
                palette.CaptionBand is { ArtworkWinner: true, Artwork: "xp-blue", ImageWinner: true },
                "The XP frame and caption band did not retain their compiled gradient registrations.");
            var contentBounds = new LogicalBounds(0, 0, width - border * 2, height - titleHeight - border);
            var frame = new UiFrameSnapshot(UiNativeTargetKind.Win32, string.Empty, true, false,
                0, 0, border, titleHeight, palette, UiFrameCaptionPolicy.Standard, CaptionLayout: palette.CaptionLayout);
            var geometry = new UiGeometrySnapshot(new WindowGeometry(contentBounds, 1), width, height,
                border, titleHeight, Frame: frame);
            coordinator.Update(contentBounds);
            surface.Clear();
            using (ControlFrame content = coordinator.Capture())
                renderer.Draw(content, null, geometry, new UiNativePaintTarget(surface.DeviceContext));
            uint[] pixels = surface.ReadPixels();
            uint At(int x, int y) => pixels[checked(y * width + x)];
            side = At(3, (int)titleHeight + 1);
            bottom = At(12, height - 2);
            roundedBand = At(24, 5);
            lowerBand = At(24, 24);
            roundedCorner = At(0, 3);
            client = At(width / 2, (int)titleHeight + 30);
        }
        Require(side == Pixel(surfaceTop), $"The frame-root ramp did not use full-surface top colour in its side region: {side:X8}.");
        Require(bottom == Pixel(surfaceBottom), $"The frame-root ramp did not reach its lower stop at the bottom rail: {bottom:X8}.");
        Require(roundedBand == Pixel(bandTop) && lowerBand == Pixel(bandBottom),
            $"The caption band did not retain its independent ramp: top={roundedBand:X8}, lower={lowerBand:X8}.");
        Require(roundedCorner != Pixel(bandTop), "The caption gradient leaked through its rounded upper corner.");
        Require(client != Pixel(surfaceTop) && client != Pixel(surfaceBottom) && client != Pixel(bandTop) && client != Pixel(bandBottom),
            $"A frame gradient painted into the client: {client:X8}.");
        int afterObjects = GdiTextProofSurface.LiveGdiObjects();
        Require(afterObjects == beforeObjects,
            $"Frame-gradient DIB drawing changed live GDI objects: {beforeObjects} before, {afterObjects} after.");
        return new { fixture = "XP frame-root and caption-band gradients rendered into an in-memory DIB", noWindow = true,
            surfaceTop = side, surfaceBottom = bottom, bandTop = roundedBand, bandBottom = lowerBand,
            roundedCorner, client, liveGdiObjectsBefore = beforeObjects, liveGdiObjectsAfter = afterObjects };
    }

    private static object RunNativeFamilyAliasProof(GdiTextProofSurface retainedSurface)
    {
        const string sample = "Gubb Arial alias 0123";
        const int size26Dot6 = 18 * 64;
        int beforeObjects = GdiTextProofSurface.LiveGdiObjects();
        int normalFace, normalAliasFace, boldFace, boldAliasFace;
        ShapedText normal, normalAlias, bold, boldAlias;
        using (var provider = new GdiTextShapingProvider(retainedSurface.DeviceContext, new GdiFontFamilyResolver()))
        {
            normalFace = provider.ResolveFaceId("Arial", FontWeight.Normal);
            normalAliasFace = provider.ResolveFaceId("ARIAL", FontWeight.Normal);
            boldFace = provider.ResolveFaceId("Arial", FontWeight.Bold);
            boldAliasFace = provider.ResolveFaceId("ARIAL", FontWeight.Bold);
            Require(normalFace == normalAliasFace && boldFace == boldAliasFace,
                $"Case aliases did not resolve to stable native face ids: normal={normalFace}/{normalAliasFace}, bold={boldFace}/{boldAliasFace}.");
            Require(normalFace != boldFace,
                $"Normal and bold Arial shared a native face id ({normalFace}).");
            normal = provider.ShapeResolved(sample, size26Dot6, normalFace);
            normalAlias = provider.ShapeResolved(sample, size26Dot6, normalAliasFace);
            bold = provider.ShapeResolved(sample, size26Dot6, boldFace);
            boldAlias = provider.ShapeResolved(sample, size26Dot6, boldAliasFace);
        }
        int afterObjects = GdiTextProofSurface.LiveGdiObjects();
        Require(afterObjects == beforeObjects,
            $"Disposing the native GDI text provider changed live GDI objects: {beforeObjects} before, {afterObjects} after.");

        static bool SameShape(ShapedText first, ShapedText second) =>
            first.Ascender == second.Ascender && first.Descender == second.Descender && first.LineGap == second.LineGap &&
            first.Glyphs.Select(glyph => (glyph.Index, glyph.XAdvance, glyph.YAdvance))
                .SequenceEqual(second.Glyphs.Select(glyph => (glyph.Index, glyph.XAdvance, glyph.YAdvance)));

        Require(SameShape(normal, normalAlias), "Arial/ARIAL normal shaping differed in native glyph indices, advances or metrics.");
        Require(SameShape(bold, boldAlias), "Arial/ARIAL bold shaping differed in native glyph indices, advances or metrics.");
        return new { fixture = "actual GDI shaping-provider family alias resolution", sample, size26Dot6,
            normalFace, normalAliasFace, boldFace, boldAliasFace,
            normalGlyphs = normal.Glyphs.Length, boldGlyphs = bold.Glyphs.Length,
            normalAndBoldFaceIdsDistinct = normalFace != boldFace,
            caseAliasesMatchNativeShape = SameShape(normal, normalAlias) && SameShape(bold, boldAlias),
            liveGdiObjectsBefore = beforeObjects, liveGdiObjectsAfter = afterObjects, noWindow = true };
    }

    private static object RunFrameSideBorderProof()
    {
        const double logicalWidth = 420, logicalHeight = 260, titleHeight = 32, frameBorder = 4;
        var leftPink = new RgbColor(239, 45, 169);
        var rightBlue = new RgbColor(35, 91, 239);
        int beforeObjects = GdiTextProofSurface.LiveGdiObjects();
        var receipts = new List<object>();

        foreach (uint dpi in new uint[] { 96, 144 })
        foreach (bool leftOnly in new[] { true, false })
        {
            double scale = dpi / 96d;
            int pixelWidth = checked((int)Math.Round(logicalWidth * scale, MidpointRounding.AwayFromZero));
            int pixelHeight = checked((int)Math.Round(logicalHeight * scale, MidpointRounding.AwayFromZero));
            using var surface = new GdiTextProofSurface("Arial", 18, FontWeight.Normal, dpi, pixelWidth, pixelHeight);
            using var renderer = new GdiRenderSession(0);
            using var root = new UiRoot();
            root.SetThemeStyleSheets([]);
            using var coordinator = new ControlCoordinator(root, static () => { },
                prepareEditor: renderer.PrepareEditor, prepareTextBox: renderer.PrepareTextBox,
                measureText: renderer.MeasureText);
            using var sampler = new FrameThemeSampler();
            StyleSheet styles = CreateFrameSideBorderStyles(leftOnly);
            FrameThemePalette palette = sampler.Sample([styles], UiNativeTargetKind.Win32, true, 0, 0,
                logicalWidth, logicalHeight);
            FrameThemeEdge? selected = leftOnly ? palette.Border?.Left : palette.Border?.Right;
            FrameThemeEdge? opposite = leftOnly ? palette.Border?.Right : palette.Border?.Left;
            RgbaColor selectedColour = leftOnly ? Opaque(leftPink) : Opaque(rightBlue);
            double authoredWidth = leftOnly ? 3 : 5;
            double expectedLogicalWidth = Math.Min(frameBorder, authoredWidth);
            Require(selected is { } edge && edge.Width == authoredWidth && edge.Color == selectedColour,
                $"The authored {(leftOnly ? "left" : "right")} edge was not selected: {selected}.");
            Require(opposite is null && palette.Border?.Top is null && palette.Border?.Bottom is null,
                $"The {(leftOnly ? "left" : "right")}-only sheet retained an opposite or vertical edge.");

            var viewport = new LogicalBounds(0, 0, logicalWidth, logicalHeight);
            var frame = new UiFrameSnapshot(UiNativeTargetKind.Win32, string.Empty, true, false,
                0, 0, frameBorder, titleHeight, palette, UiFrameCaptionPolicy.Standard,
                CaptionLayout: palette.CaptionLayout);
            var contentBounds = new LogicalBounds(0, 0, logicalWidth - frameBorder * 2,
                logicalHeight - titleHeight - frameBorder);
            var geometry = new UiGeometrySnapshot(new WindowGeometry(contentBounds, scale),
                checked((uint)pixelWidth), checked((uint)pixelHeight), frameBorder, titleHeight, Frame: frame);
            coordinator.Update(contentBounds);
            surface.Clear();
            using (ControlFrame content = coordinator.Capture())
                renderer.Draw(content, null, geometry, new UiNativePaintTarget(surface.DeviceContext));

            uint[] pixels = surface.ReadPixels();
            uint At(int x, int y) => pixels[checked(y * pixelWidth + x)];
            int sampleY = checked((int)Math.Round(72 * scale, MidpointRounding.AwayFromZero));
            int expectedPixels = checked((int)Math.Round(expectedLogicalWidth * scale,
                MidpointRounding.AwayFromZero));
            int sampleX = leftOnly
                ? checked((int)Math.Round((expectedLogicalWidth / 2) * scale, MidpointRounding.AwayFromZero))
                : pixelWidth - checked((int)Math.Round((expectedLogicalWidth / 2) * scale,
                    MidpointRounding.AwayFromZero));
            uint expected = Pixel(selectedColour);
            uint selectedPixel = At(sampleX, sampleY);
            Require(selectedPixel == expected,
                $"The authored {(leftOnly ? "left" : "right")} edge missed its independent sample at {dpi} DPI: " +
                $"pixel=({sampleX},{sampleY}), expected={expected:X8}, actual={selectedPixel:X8}.");

            int outsideX = leftOnly ? expectedPixels : pixelWidth - expectedPixels - 1;
            uint outsideEdgePixel = At(outsideX, sampleY);
            int oppositeX = leftOnly ? pixelWidth - 2 : 1;
            uint oppositePixel = At(oppositeX, sampleY);
            int clientX = checked((int)Math.Round((leftOnly ? 12 : logicalWidth - 12) * scale,
                MidpointRounding.AwayFromZero));
            int clientY = checked((int)Math.Round(100 * scale, MidpointRounding.AwayFromZero));
            uint clientPixel = At(clientX, clientY);
            Require(outsideEdgePixel != expected && oppositePixel != expected && clientPixel != expected,
                $"The {(leftOnly ? "left" : "right")} edge leaked past its clipped strip at {dpi} DPI: " +
                $"outer={outsideEdgePixel:X8}, opposite={oppositePixel:X8}, client={clientPixel:X8}, expected={expected:X8}.");
            receipts.Add(new { dpi, side = leftOnly ? "left" : "right", authoredWidth,
                frameBorderClamp = frameBorder, expectedPixelWidth = expectedPixels,
                selectedPixel = new { x = sampleX, y = sampleY, colour = selectedPixel },
                clippedStripPixel = outsideEdgePixel, oppositeSidePixel = oppositePixel,
                clientPixel, expectedColour = expected });
        }

        int afterObjects = GdiTextProofSurface.LiveGdiObjects();
        Require(afterObjects == beforeObjects,
            $"Frame side-border DIB rendering changed live GDI objects: {beforeObjects} before, {afterObjects} after.");
        return new { fixture = "authored one-sided frame borders rendered through GDI to a DIB", noWindow = true,
            scales = receipts, liveGdiObjectsBefore = beforeObjects, liveGdiObjectsAfter = afterObjects };
    }

    private static StyleSheet CreateFrameSideBorderStyles(bool leftOnly)
    {
        static StyleDeclaration<T> Value<T>(StyleProperty<T> property, T value) =>
            new(property, StyleValue<T>.From(value));

        var declarations = new List<object>
        {
            Value(LayoutProperties.BorderTopStyle, LayoutBorderStyle.None),
            Value(LayoutProperties.BorderRightStyle, LayoutBorderStyle.None),
            Value(LayoutProperties.BorderBottomStyle, LayoutBorderStyle.None),
            Value(LayoutProperties.BorderLeftStyle, LayoutBorderStyle.None)
        };
        if (leftOnly)
        {
            declarations.Add(Value(LayoutProperties.BorderLeftStyle, LayoutBorderStyle.Solid));
            declarations.Add(Value(LayoutProperties.BorderLeftWidth, LayoutLength.Pixels(3)));
            declarations.Add(Value(LayoutProperties.BorderLeftColor, (RgbaColor?)new(239, 45, 169, 255)));
        }
        else
        {
            declarations.Add(Value(LayoutProperties.BorderRightStyle, LayoutBorderStyle.Solid));
            declarations.Add(Value(LayoutProperties.BorderRightWidth, LayoutLength.Pixels(5)));
            declarations.Add(Value(LayoutProperties.BorderRightColor, (RgbaColor?)new(35, 91, 239, 255)));
        }
        return new StyleSheet([new StyleRule(".gubb-frame", [.. declarations])], ThemeAppearance.Light);
    }

    private static StyleSheet CreateFrameGradientStyles()
    {
        static StyleDeclaration<T> Value<T>(StyleProperty<T> property, T value) =>
            new(property, StyleValue<T>.From(value));
        static CssGradient Ramp(RgbaColor top, RgbaColor bottom) => new([
            new CssGradientStop(0, top), new CssGradientStop(.5, top),
            new CssGradientStop(.5, bottom), new CssGradientStop(1, bottom)]);

        var frame = new StyleRule(".gubb-frame",
            Value(StyleProperties.BackgroundImage, (CssGradient?)Ramp(new(240, 32, 32, 255), new(32, 32, 240, 255))));
        var band = new StyleRule(".gubb-frame-title-band",
            Value(StyleProperties.BackgroundImage, (CssGradient?)Ramp(new(32, 220, 32, 255), new(230, 220, 32, 255))),
            Value(LayoutProperties.BorderTopWidth, LayoutLength.Pixels(1)),
            Value(LayoutProperties.BorderTopStyle, LayoutBorderStyle.Solid),
            Value(LayoutProperties.BorderTopColor, (RgbaColor?)new(119, 119, 119, 255)),
            Value(LayoutProperties.BorderBottomWidth, LayoutLength.Pixels(1)),
            Value(LayoutProperties.BorderBottomStyle, LayoutBorderStyle.Solid),
            Value(LayoutProperties.BorderBottomColor, (RgbaColor?)new(119, 119, 119, 255)),
            Value(StyleProperties.BorderRadius, 7d));
        return new StyleSheet([frame, band], ThemeAppearance.Light);
    }

    private static uint Pixel(RgbaColor colour) => Pixel(ToOpaqueRgb(colour));

    private static RgbaColor Opaque(RgbColor colour) => new(colour.R, colour.G, colour.B, byte.MaxValue);

    private static RgbColor ToOpaqueRgb(RgbaColor colour)
    {
        Require(colour.A == byte.MaxValue, $"The native RGB proof boundary received alpha {colour.A}.");
        return new RgbColor(colour.R, colour.G, colour.B);
    }

    private static uint Pixel(RgbColor colour) => (uint)(colour.R << 16 | colour.G << 8 | colour.B);

    private static object RunTypedGradientBox(GdiTextProofSurface surface)
    {
        int before = GdiTextProofSurface.LiveGdiObjects();
        object first = DrawTypedGradientBox(surface);
        int afterFirst = GdiTextProofSurface.LiveGdiObjects();
        object second = DrawTypedGradientBox(surface);
        int afterSecond = GdiTextProofSurface.LiveGdiObjects();
        Require(afterFirst == afterSecond,
            $"Repeated typed-gradient draw changed live GDI objects: before={before}, afterFirst={afterFirst}, afterSecond={afterSecond}.");
        return new { liveGdiObjectsBefore = before, liveGdiObjectsAfterFirst = afterFirst,
            liveGdiObjectsAfterSecond = afterSecond, firstDraw = first, secondDraw = second };
    }

    private static object DrawTypedGradientBox(GdiTextProofSurface surface)
    {
        using var renderer = new GdiRenderSession(0);
        using var root = new UiRoot();
        var button = new Button(string.Empty);
        button.LocalStyle.Set(StyleProperties.BackgroundImage, new CssGradient([
            new(0, new RgbaColor(0, 0, 255, 255)), new(.5, new RgbaColor(0, 0, 255, 255)),
            new(.5, new RgbaColor(0, 255, 0, 255)), new(1, new RgbaColor(0, 255, 0, 255))]));
        button.LocalStyle.Set(StyleProperties.BorderRadius, 12d);
        button.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        button.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(64));
        button.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        button.LocalStyle.Set(LayoutProperties.BoxSizing, LayoutBoxSizing.BorderBox);
        button.LocalStyle.Set(LayoutProperties.MarginLeft, 120d);
        button.LocalStyle.Set(LayoutProperties.MarginTop, 72d);
        SetBorder(LayoutProperties.BorderTopWidth, LayoutProperties.BorderTopStyle, LayoutProperties.BorderTopColor);
        SetBorder(LayoutProperties.BorderRightWidth, LayoutProperties.BorderRightStyle, LayoutProperties.BorderRightColor);
        SetBorder(LayoutProperties.BorderBottomWidth, LayoutProperties.BorderBottomStyle, LayoutProperties.BorderBottomColor);
        SetBorder(LayoutProperties.BorderLeftWidth, LayoutProperties.BorderLeftStyle, LayoutProperties.BorderLeftColor);
        root.AddChild(button);
        var viewport = new LogicalBounds(0, 0, surface.Width, surface.Height);
        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareEditor: renderer.PrepareEditor, prepareTextBox: renderer.PrepareTextBox, measureText: renderer.MeasureText);
        coordinator.Update(viewport);
        Require(coordinator.TryGetPreviewBounds(button, out LogicalBounds bounds, out _),
            "The shared block layout did not produce visible bounds for the gradient Button.");
        Require(bounds == new LogicalBounds(120, 72, 120, 64),
            $"The shared block layout produced {bounds}, expected (120,72,120,64).");
        var geometry = new UiGeometrySnapshot(new WindowGeometry(viewport, surface.Dpi / 96d),
            checked((uint)surface.Width), checked((uint)surface.Height));
        surface.Clear();
        using (ControlFrame frame = coordinator.Capture())
            renderer.Draw(frame, null, geometry, new UiNativePaintTarget(surface.DeviceContext));

        uint[] pixels = surface.ReadPixels();
        uint Pixel(int x, int y) => pixels[checked(y * surface.Width + x)];
        uint corner = Pixel(120, 72);
        uint outside = Pixel(119, 72);
        uint beforeHardStop = Pixel(180, 103);
        uint afterHardStop = Pixel(180, 104);
        uint leftBorder = Pixel(120, 104);
        Require(corner == outside, $"Rounded gradient corner 0x{corner:X8} differs from adjacent outside background 0x{outside:X8}.");
        Require(beforeHardStop == 0x000000FF, $"Pixel before the repeated 50% stop was 0x{beforeHardStop:X8}, expected blue.");
        Require(afterHardStop == 0x0000FF00, $"Pixel after the repeated 50% stop was 0x{afterHardStop:X8}, expected green.");
        Require(leftBorder == 0x00222222, $"Rounded-box left border was 0x{leftBorder:X8}, expected #222222.");

        coordinator.Dispose();
        root.Dispose();
        UiRetirementResult retirement = renderer.Retire();
        Require(retirement.State == UiRetirementState.Retired && retirement.Error is null,
            $"The typed-gradient GDI session did not retire cleanly: {retirement.Error}");
        return new { fixture = "ordinary rounded Button with typed vertical gradient; repeated 50% hard stop", bounds = bounds.ToString(), corner = $"0x{corner:X8}", outside = $"0x{outside:X8}",
            beforeHardStop = $"0x{beforeHardStop:X8}", afterHardStop = $"0x{afterHardStop:X8}",
            leftBorder = $"0x{leftBorder:X8}", noWindow = true };

        void SetBorder(StyleProperty<LayoutLength> width, StyleProperty<LayoutBorderStyle> style,
            StyleProperty<RgbaColor?> colour)
        {
            button.LocalStyle.Set(width, LayoutLength.Pixels(2));
            button.LocalStyle.Set(style, LayoutBorderStyle.Solid);
            button.LocalStyle.Set(colour, new RgbaColor(34, 34, 34, 255));
        }
    }

    private static void RunFindAndPassword(GdiTextProofSurface surface, uint dpi, FixtureReceipt receipt)
    {
        string text = "Find cafe\u0301 now";
        string match = "cafe\u0301";
        int matchStart = text.IndexOf(match, StringComparison.Ordinal);
        double scale = dpi / 96d;
        int[] sourceBoundaries = StringInfo.ParseCombiningCharacters(text).Append(text.Length).ToArray();
        GdiTextProofRun findRun = surface.Shape(text);
        TextEditorGeometry find = GeometryFromWholeRun(findRun, text, sourceBoundaries, scale, surface, masked: false);
        TextEditorLineGeometry line = find.Lines[0];
        double x = line.XAt(matchStart);
        int located = find.HitTest(0, x + 0.1);
        Require(located == matchStart, $"Find x-to-source mapping returned {located}, expected {matchStart}.");
        int accentClusterStart = text.IndexOf("e\u0301", matchStart, StringComparison.Ordinal);
        int beforeAccent = find.HitTest(0, line.XAt(accentClusterStart));
        int afterAccent = find.HitTest(0, line.XAt(accentClusterStart + 2));
        Require(beforeAccent == accentClusterStart && afterAccent == accentClusterStart + 2,
            "Find x-to-source round trip split the combining grapheme.");

        int[] graphemes = StringInfo.ParseCombiningCharacters(text);
        string masked = new string('*', graphemes.Length);
        GdiTextProofRun maskedRun = surface.Shape(masked);
        TextEditorGeometry password = GeometryFromWholeRun(maskedRun, text, sourceBoundaries, scale, surface, masked: true);
        Require(password.Lines[0].Boundaries.Count == graphemes.Length + 1 && password.Lines[0].Boundaries[^1] == text.Length,
            "Password masking did not produce one display position per source grapheme.");
        surface.Clear();
        surface.Draw(findRun, 20, surface.Ascent + 12, Ink, 0, 0, surface.Width, surface.Height);
        surface.Draw(maskedRun, 20, surface.Ascent + surface.LineHeight + 12, Ink, 0, 0, surface.Width, surface.Height);
        int changed = CountInk(surface.ReadPixels());
        receipt.FindPassword = new { sourceLength = text.Length, sourceGraphemes = graphemes.Length,
            matchStart, mappedSource = located, maskedDisplayLength = masked.Length, textPixels = changed };
    }

    private static void RunEditor(GdiTextProofSurface surface, uint dpi, FixtureReceipt receipt)
    {
        string text = "if (cafe\u0301)\r\n\r\n\treturn \"ok\";";
        Require(text.Length <= MaximumFixtureLength, "Editor fixture exceeded its source bound.");
        TextEditorGeometry geometry = BuildGeometry(surface, dpi, text, 58, wrap: true, out List<EditorRow> drawRows);
        Require(geometry.Lines.Count >= 4, "Editor fixture did not create wrapped and blank rows.");
        int crlf = text.IndexOf("\r\n", StringComparison.Ordinal);
        Require(geometry.Lines.Any(row => row.BreakEnd - row.End == 2 && row.End == crlf),
            "CRLF was not represented as one two-code-unit hard break.");
        Require(geometry.Lines.Any(row => row.Start == row.End), "Blank hard-break row was lost.");
        int tabSource = text.IndexOf('\t');
        Require(geometry.Lines.Any(row => tabSource >= row.Start && tabSource < row.End &&
                row.Glyphs.Any(glyph => glyph.SourceCluster == tabSource - row.Start)),
            "Four-column tab did not retain its source cluster.");

        int softBoundary = geometry.Lines.Zip(geometry.Lines.Skip(1))
            .Where(pair => pair.First.BreakEnd == pair.Second.Start && pair.First.End == pair.Second.Start)
            .Select(pair => pair.First.End).FirstOrDefault(-1);
        if (softBoundary >= 0)
        {
            int previousRow = geometry.Lines.ToList().FindIndex(row => row.End == softBoundary && row.BreakEnd == softBoundary);
            int nextRow = geometry.Lines.ToList().FindIndex(row => row.Start == softBoundary);
            Require(previousRow >= 0 && nextRow > previousRow, "Soft-wrap source rows could not be resolved.");
            Require(geometry.TryLocate(softBoundary, out int previous, out _, out _, out _, preferredLine: previousRow) && previous == previousRow,
                "Preferred first-row affinity was not honoured at a soft boundary.");
            Require(geometry.TryLocate(softBoundary, out int next, out _, out _, out _, preferredLine: nextRow) && next == nextRow,
                "Preferred next-row affinity was not honoured at a soft boundary.");
        }
        else throw new InvalidOperationException("Editor fixture did not produce a soft-wrap boundary.");

        int selectionStart = text.IndexOf("cafe", StringComparison.Ordinal);
        int selectionEnd = text.IndexOf("return", StringComparison.Ordinal) + 3;
        int[] selectedRows = geometry.Lines.Select((row, index) => (row, index))
            .Where(item => item.row.End > selectionStart && item.row.Start < selectionEnd)
            .Select(item => item.index).ToArray();
        int selectionRows = selectedRows.Length;
        Require(selectionRows >= 2, "Selection did not span the wrapped editor rows.");
        TextEditorHighlightingSnapshot highlighting = TextEditorHighlighting
            .GetBuiltIn(TextEditorLanguage.CSharp, TextEditorHighlightingPalette.Light).CreateSnapshot(text);
        string? coldDiagnostic = highlighting.Diagnostic;
        int highlightAttempts = 1;
        if (highlighting.Diagnostic is not null)
        {
            highlighting = TextEditorHighlighting
                .GetBuiltIn(TextEditorLanguage.CSharp, TextEditorHighlightingPalette.Light).CreateSnapshot(text);
            highlightAttempts++;
        }
        Require(highlighting.Diagnostic is null, $"Built-in C# highlighting fell back after the bounded warm pass: {highlighting.Diagnostic}");

        surface.Clear();
        int baseline = surface.Ascent + 8;
        var syntaxColours = new HashSet<uint>();
        var selectionColours = new HashSet<uint>();
        for (int rowIndex = 0; rowIndex < geometry.Lines.Count; rowIndex++)
        {
            TextEditorLineGeometry row = geometry.Lines[rowIndex];
            int rowY = baseline + (int)Math.Round(rowIndex * geometry.LineHeight * dpi / 96d);
            foreach (EditorSegment segment in drawRows[rowIndex].Segments)
            {
                uint color = ColorRef(ToOpaqueRgb(highlighting.GetForeground(segment.SourceStart, Opaque(EditorForeground))));
                surface.Draw(segment.Run, 8 + segment.X, rowY, color, 0, 0, surface.Width, surface.Height);
                syntaxColours.Add(color);
                if (segment.SourceStart >= selectionStart && segment.SourceStart < selectionEnd)
                {
                    surface.Draw(segment.Run, 8 + segment.X, rowY, Selection, 0, 0, surface.Width, surface.Height);
                    selectionColours.Add(Selection);
                }
            }
        }
        int editorPixels = CountInk(surface.ReadPixels());
        uint keywordColor = ColorRef(ToOpaqueRgb(highlighting.GetForeground(text.IndexOf("if", StringComparison.Ordinal), Opaque(EditorForeground))));
        uint stringColor = ColorRef(ToOpaqueRgb(highlighting.GetForeground(text.IndexOf("ok", StringComparison.Ordinal), Opaque(EditorForeground))));
        Require(editorPixels > 0 && syntaxColours.Contains(keywordColor) && syntaxColours.Contains(stringColor) && keywordColor != stringColor,
            "Built-in C# highlighting did not provide distinct keyword and string spans.");
        Require(selectionRows >= 2 && selectionColours.Contains(Selection), "Selection did not draw across its wrapped source rows.");
        uint[] editorPixelsRaw = surface.ReadPixels();
        Require(HasDominant(editorPixelsRaw, keywordColor) && HasDominant(editorPixelsRaw, stringColor) && HasDominant(editorPixelsRaw, Selection),
            "Built-in syntax colours or selected ink were absent from DIB pixels.");
        receipt.Editor = new { sourceLength = text.Length, rows = geometry.Lines.Count,
            rowGeometry = geometry.Lines.Select(row => new { row.Start, row.End, row.BreakEnd, width = row.Width }).ToArray(),
            softBoundary, affinityRows = new[] { geometry.Lines.ToList().FindIndex(row => row.End == softBoundary && row.BreakEnd == softBoundary),
                geometry.Lines.ToList().FindIndex(row => row.Start == softBoundary) }, selectionStart, selectionEnd, selectionRows,
            highlighting = "built-in C# light palette", highlightAttempts, coldDiagnostic,
            selectionRendering = "selected ink fragments; background not represented", selectedRows,
            syntaxColours = new { keywordColor, stringColor,
                keywordPixels = CountColour(editorPixelsRaw, keywordColor), stringPixels = CountColour(editorPixelsRaw, stringColor),
                selectedPixels = CountColour(editorPixelsRaw, Selection) }, selectedEditorPixels = editorPixels };
    }

    private static void RunCaretDamageReplay(GdiTextProofSurface surface, uint dpi, FixtureReceipt receipt)
    {
        const string text = "ordinary textbox caret";
        const int originX = 32, top = 240;
        double scale = dpi / 96d;
        GdiTextProofRun run = surface.Shape(text);
        int[] boundaries = StringInfo.ParseCombiningCharacters(text).Append(text.Length).ToArray();
        TextEditorGeometry geometry = GeometryFromWholeRun(run, text, boundaries, scale, surface, masked: false);
        TextEditorLineGeometry line = geometry.Lines[0];
        int oldCaret = 13, newCaret = 14;
        int oldX = checked((int)Math.Round(originX + line.XAt(oldCaret) * scale, MidpointRounding.AwayFromZero));
        int newX = checked((int)Math.Round(originX + line.XAt(newCaret) * scale, MidpointRounding.AwayFromZero));
        int bottom = Math.Min(surface.Height, top + surface.LineHeight);
        int dirtyLeft = Math.Max(0, Math.Min(oldX, newX));
        int dirtyRight = Math.Min(surface.Width, Math.Max(oldX, newX) + 1);
        Require(dirtyRight > dirtyLeft && dirtyRight - dirtyLeft < surface.Width / 16,
            "Caret damage did not stay within the small-area admission bound.");

        surface.Clear();
        surface.Draw(run, originX, top + surface.Ascent, Ink, 0, 0, surface.Width, surface.Height);
        surface.FillPixels(oldX, top, oldX + 1, bottom, Ink);
        uint[] previous = surface.ReadPixels();

        surface.FillPixels(dirtyLeft, top, dirtyRight, bottom, 0);
        surface.Draw(run, originX, top + surface.Ascent, Ink, dirtyLeft, top, dirtyRight, bottom);
        surface.FillPixels(Math.Max(dirtyLeft, newX), top, Math.Min(dirtyRight, newX + 1), bottom, Ink);
        uint[] partial = surface.ReadPixels();

        surface.Clear();
        surface.Draw(run, originX, top + surface.Ascent, Ink, 0, 0, surface.Width, surface.Height);
        surface.FillPixels(newX, top, newX + 1, bottom, Ink);
        uint[] full = surface.ReadPixels();
        Require(previous.Length == full.Length && partial.SequenceEqual(full),
            "The clipped caret replay differed from the full TextBox redraw.");
        receipt.CaretDamage = new { oldCaret, newCaret, dirtyPixelArea = (dirtyRight - dirtyLeft) * (bottom - top),
            fullAndPartialBuffersMatch = true, surface = "top-down DIB; no HWND" };
    }

    private static object RunRetainedCaretDamageReplay(GdiTextProofSurface surface)
    {
        int beforeRendererObjects = GdiTextProofSurface.LiveGdiObjects();
        var viewport = new LogicalBounds(0, 0, surface.Width, surface.Height);
        var geometry = new UiGeometrySnapshot(new WindowGeometry(viewport, surface.Dpi / 96d),
            checked((uint)surface.Width), checked((uint)surface.Height));
        var fullOnly = RunFullOnlyRetainedReplay(surface, viewport, geometry);
        int afterFullOnlyRetirement = fullOnly.AfterRetire;
        var gdiObjectSamples = new List<int>();
        using var renderer = new GdiRenderSession(0);
        var root = new UiRoot();
        var background = new Rectangle { Colour = new RgbColor(32, 80, 140) };
        var textBox = new TextBox { Text = "retained caret sample" };
        textBox.LocalStyle.Set(StyleProperties.BackgroundColor, new RgbaColor(220, 220, 220, 128));
        var button = new Button("Button");
        var label = new Label { Text = "Label" };
        root.AddChild(background); root.AddChild(textBox); root.AddChild(button); root.AddChild(label);
        ControlPlacement[] placements =
        [
            new(background, new LogicalBounds(88, 45, 76, 46)),
            new(textBox, new LogicalBounds(32, 45, 320, 46)),
            new(button, new LogicalBounds(480, 45, 100, 36)),
            new(label, new LogicalBounds(610, 45, 120, 36))
        ];
        using var coordinator = new ControlCoordinator(root, _ => placements, static () => { },
            prepareEditor: renderer.PrepareEditor, prepareTextBox: renderer.PrepareTextBox, measureText: renderer.MeasureText);
        coordinator.Update(viewport, _ => placements);
        coordinator.SetKeyboardFocus(true);
        Require(coordinator.PointerPressed(38, 54), "The retained GDI fixture could not focus its TextBox.");
        coordinator.PointerReleased(38, 54);
        textBox.Select(5, 0);

        using (ControlFrame first = coordinator.Capture())
        {
            renderer.Draw(first, null, geometry, new UiNativePaintTarget(surface.DeviceContext));
            gdiObjectSamples.Add(GdiTextProofSurface.LiveGdiObjects());
            Require(renderer.LastDamageReplayCount == 0, "The first retained GDI frame did not use a full draw.");
            uint[] firstFull = surface.ReadPixels();
            int afterFirstFull = GdiTextProofSurface.LiveGdiObjects();
            Require(firstFull.SequenceEqual(fullOnly.Pixels),
                "The clipped session's initial full frame did not match the retired full-only renderer on the same DIB.");
            Require(afterFirstFull >= afterFullOnlyRetirement,
                "The clipped session's first full draw reduced the warmed GDI count below the retired reference count.");
        }

        Require(coordinator.EditorKeyPressed(EditorKey.Right, false, false, expectedTarget: textBox),
            "The retained GDI fixture did not accept a plain Right key.");
        int partialReplayCount;
        long partialDamageArea;
        using (ControlFrame moved = coordinator.Capture())
        {
            Require(moved.CaretDamage is { } candidate && candidate.Control == textBox && candidate.OldCaret == 5 && candidate.NewCaret == 6,
                "The ordinary coordinator route did not emit the exact TextBox caret candidate.");
            renderer.Draw(moved, null, geometry, new UiNativePaintTarget(surface.DeviceContext));
            gdiObjectSamples.Add(GdiTextProofSurface.LiveGdiObjects());
            Require(renderer.LastDamageReplayCount > 0 && renderer.LastDamagePixelArea < surface.Width * surface.Height / 16,
                $"The retained TextBox caret move was not admitted as a small partial replay (entries={renderer.LastDamageReplayCount}, area={renderer.LastDamagePixelArea}).");
            partialReplayCount = renderer.LastDamageReplayCount;
            partialDamageArea = renderer.LastDamagePixelArea;
            uint[] partial = surface.ReadPixels();
            renderer.Draw(moved, null, geometry, new UiNativePaintTarget(surface.DeviceContext));
            gdiObjectSamples.Add(GdiTextProofSurface.LiveGdiObjects());
            Require(renderer.LastDamageReplayCount == 0 && partial.SequenceEqual(surface.ReadPixels()),
                "The retained partial frame did not match a subsequent full replay with overlapping alpha content.");
        }

        Require(coordinator.EditorKeyPressed(EditorKey.Right, false, false, expectedTarget: textBox),
            "The retained GDI fixture did not accept a second plain Right key.");
        label.Text = "mixed paint";
        using (ControlFrame mixed = coordinator.Capture())
        {
            Require(mixed.CaretDamage is null, "A mixed caret and label change retained the caret-only candidate.");
            renderer.Draw(mixed, null, geometry, new UiNativePaintTarget(surface.DeviceContext));
            gdiObjectSamples.Add(GdiTextProofSurface.LiveGdiObjects());
            Require(renderer.LastDamageReplayCount == 0, "A mixed caret and label change did not use a full draw.");
        }

        button.Caption = "Changed";
        using (ControlFrame buttonChanged = coordinator.Capture())
        {
            renderer.Draw(buttonChanged, null, geometry, new UiNativePaintTarget(surface.DeviceContext));
            gdiObjectSamples.Add(GdiTextProofSurface.LiveGdiObjects());
            Require(renderer.LastDamageReplayCount == 0, "A Button chrome change used partial replay.");
        }
        label.Text = "Changed";
        using (ControlFrame labelChanged = coordinator.Capture())
        {
            renderer.Draw(labelChanged, null, geometry, new UiNativePaintTarget(surface.DeviceContext));
            gdiObjectSamples.Add(GdiTextProofSurface.LiveGdiObjects());
            Require(renderer.LastDamageReplayCount == 0, "A Label change used partial replay.");
        }
        textBox.Text = "text changed";
        using (ControlFrame textChanged = coordinator.Capture())
        {
            renderer.Draw(textChanged, null, geometry, new UiNativePaintTarget(surface.DeviceContext));
            gdiObjectSamples.Add(GdiTextProofSurface.LiveGdiObjects());
            Require(renderer.LastDamageReplayCount == 0, "A TextBox text change used partial replay.");
        }

        coordinator.Dispose();
        root.Dispose();
        UiRetirementResult retirement = renderer.Retire();
        Require(retirement.State == UiRetirementState.Retired && retirement.Error is null,
            $"The windowless GDI session did not retire cleanly: {retirement.Error}");
        int afterRendererRetirement = GdiTextProofSurface.LiveGdiObjects();
        Require(afterRendererRetirement == afterFullOnlyRetirement,
            $"The clipped session did not retire to the full-only reference count ({afterFullOnlyRetirement} to {afterRendererRetirement}).");
        return new { entries = "overlapping background rectangle + TextBox + Button + Label", focusedInput = "Right",
            partialReplayCount, partialDamageArea, mixedChangeFullFallback = true, buttonLabelTextChangesFullFallback = true,
            dpi = surface.Dpi, noWindow = true, gdiObjectSamples, beforeRendererObjects,
            fullOnlyAfterDraw = fullOnly.AfterDraw, fullOnlyAfterRetirement = afterFullOnlyRetirement,
            clippedAfterFirstFull = gdiObjectSamples[0], afterRendererRetirement,
            initialSessionRetainedGdiObjects = afterFullOnlyRetirement - beforeRendererObjects,
            clippedSessionRetainedGdiObjects = afterRendererRetirement - afterFullOnlyRetirement };
    }

    private static object WarmRendererRetirement()
    {
        int initial = GdiTextProofSurface.LiveGdiObjects();
        using (var first = new GdiRenderSession(0))
        {
            UiRetirementResult retirement = first.Retire();
            Require(retirement.State == UiRetirementState.Retired && retirement.Error is null,
                $"The first empty GDI renderer did not retire cleanly: {retirement.Error}");
        }
        int afterFirst = GdiTextProofSurface.LiveGdiObjects();
        using (var second = new GdiRenderSession(0))
        {
            UiRetirementResult retirement = second.Retire();
            Require(retirement.State == UiRetirementState.Retired && retirement.Error is null,
                $"The repeated empty GDI renderer did not retire cleanly: {retirement.Error}");
        }
        int afterSecond = GdiTextProofSurface.LiveGdiObjects();
        Require(afterSecond == afterFirst,
            $"Repeated empty GDI renderer retirement grew the GDI object count ({afterFirst} to {afterSecond}).");
        return new { initial, afterFirst, afterSecond, repeatedSessionGrowth = afterSecond - afterFirst };
    }

    private static (uint[] Pixels, int AfterDraw, int AfterRetire) RunFullOnlyRetainedReplay(
        GdiTextProofSurface surface, LogicalBounds viewport, UiGeometrySnapshot geometry)
    {
        using var renderer = new GdiRenderSession(0);
        var root = new UiRoot();
        var background = new Rectangle { Colour = new RgbColor(32, 80, 140) };
        var textBox = new TextBox { Text = "retained caret sample" };
        textBox.LocalStyle.Set(StyleProperties.BackgroundColor, new RgbaColor(220, 220, 220, 128));
        var button = new Button("Button");
        var label = new Label { Text = "Label" };
        root.AddChild(background); root.AddChild(textBox); root.AddChild(button); root.AddChild(label);
        ControlPlacement[] placements =
        [
            new(background, new LogicalBounds(88, 45, 76, 46)),
            new(textBox, new LogicalBounds(32, 45, 320, 46)),
            new(button, new LogicalBounds(480, 45, 100, 36)),
            new(label, new LogicalBounds(610, 45, 120, 36))
        ];
        using var coordinator = new ControlCoordinator(root, _ => placements, static () => { },
            prepareEditor: renderer.PrepareEditor, prepareTextBox: renderer.PrepareTextBox, measureText: renderer.MeasureText);
        coordinator.Update(viewport, _ => placements);
        coordinator.SetKeyboardFocus(true);
        Require(coordinator.PointerPressed(38, 54), "The repeated full-only fixture could not focus its TextBox.");
        coordinator.PointerReleased(38, 54);
        textBox.Select(5, 0);
        using (ControlFrame frame = coordinator.Capture())
        {
            renderer.Draw(frame, null, geometry, new UiNativePaintTarget(surface.DeviceContext));
            Require(renderer.LastDamageReplayCount == 0, "The repeated renderer did not use a full-only draw.");
        }
        uint[] pixels = surface.ReadPixels();
        int afterDraw = GdiTextProofSurface.LiveGdiObjects();
        coordinator.Dispose();
        root.Dispose();
        UiRetirementResult retirement = renderer.Retire();
        Require(retirement.State == UiRetirementState.Retired && retirement.Error is null,
            $"The repeated full-only GDI session did not retire cleanly: {retirement.Error}");
        return (pixels, afterDraw, GdiTextProofSurface.LiveGdiObjects());
    }

    private static void RunMessageLayout(GdiTextProofSurface surface, uint dpi, FixtureReceipt receipt)
    {
        const string message = "A longunspacedmessagepiece wraps anywhere\r\nsecond line";
        double logicalWidth = 172;
        (PreparedTextLayout layout, string[] rowText, GdiTextProofRun[][] rowRuns, int[][] rowOffsets) = BuildPreparedMessage(surface, dpi, message, logicalWidth);
        Require(layout.Lines.Count >= 3, "PreWrap/Anywhere message did not wrap its long token and hard break.");
        Require(layout.Lines.All(line => line.Glyphs.Count != 0), "Message layout contains an empty output row.");
        surface.Clear();
        for (int i = 0; i < layout.Lines.Count; i++)
        {
            PreparedTextLine line = layout.Lines[i];
            int baseline = (int)Math.Round(line.Baseline * dpi / 96d);
            for (int n = 0; n < rowRuns[i].Length; n++)
                surface.Draw(rowRuns[i][n], 12 + rowOffsets[i][n], baseline, Ink, 0, 0, surface.Width, surface.Height);
        }
        int pixels = CountInk(surface.ReadPixels());
        Require(pixels > 0, "Prepared message layout produced no pixels.");
        Require(rowText[0] == "A " && rowText.Any(row => row.Contains(' ')) && rowText.Any(row => row.Contains("second", StringComparison.Ordinal)),
            "PreWrap/Anywhere did not preserve the leading word space or the hard-break continuation.");
        Require(rowText[^1] == "second line", "The message hard break did not begin a distinct preserved line.");
        if (surface.NativeWeight == 400)
            Require(rowText.Any(row => row.EndsWith("gepiece wraps ", StringComparison.Ordinal)) && rowText.Contains("anywhere", StringComparer.Ordinal),
                "An oversized token's final fragment was not reused for the following word before wrapping.");
        receipt.Message = new { sourceLength = message.Length, whiteSpace = "PreWrap", overflowWrap = "Anywhere",
            layoutWidth = layout.Width, layoutHeight = layout.Height, rows = layout.Lines.Count,
            rowText, pixelEvidence = pixels, mapsTo = nameof(PreparedTextLayout) };
    }

    private static void RunLifetimeAndInputChecks(GdiTextProofSurface surface, string family, uint dpi, FixtureReceipt receipt)
    {
        bool invalidRejected = false;
        try { surface.Shape("line\nbreak"); }
        catch (NotSupportedException) { invalidRejected = true; }
        Require(invalidRejected, "Native shaping accepted a line break outside its bounded run contract.");

        using var foreignSurface = new GdiTextProofSurface(family, 18, FontWeight.Normal, dpi == 96 ? 144u : 96u, 120, 60);
        GdiTextProofRun foreign = foreignSurface.Shape("foreign");
        bool foreignRejected = false;
        try { surface.Draw(foreign, 0, 30, Ink, 0, 0, surface.Width, surface.Height); }
        catch (ArgumentException) { foreignRejected = true; }
        Require(foreignRejected, "A foreign surface accepted a shaped run.");

        var disposed = new GdiTextProofSurface(family, 18, FontWeight.Normal, dpi, 120, 60);
        GdiTextProofRun stale = disposed.Shape("stale");
        disposed.Dispose();
        bool staleRejected = false;
        try { disposed.Draw(stale, 0, 30, Ink, 0, 0, 120, 60); }
        catch (ObjectDisposedException) { staleRejected = true; }
        Require(staleRejected, "A disposed surface accepted an old run.");
        receipt.Lifetime = new { invalidShapeRejected = invalidRejected,
            foreignRunRejected = foreignRejected, disposedRunRejected = staleRejected };
    }

    private static TextEditorGeometry BuildGeometry(GdiTextProofSurface surface, uint dpi, string text,
        double availableWidth, bool wrap, out List<EditorRow> drawRows)
    {
        if (text.Length > MaximumFixtureLength) throw new ArgumentOutOfRangeException(nameof(text));
        double scale = dpi / 96d;
        double lineHeight = surface.LineHeight / scale;
        double baseline = surface.Ascent / scale;
        double cellWidth = Measure(surface, " ") / scale;
        var rows = new List<TextEditorLineGeometry>();
        var renderedRows = new List<EditorRow>();
        drawRows = renderedRows;
        int hardStart = 0;
        while (true)
        {
            int hardEnd = hardStart;
            while (hardEnd < text.Length && text[hardEnd] is not ('\r' or '\n')) hardEnd++;
            int breakEnd = hardEnd < text.Length
                ? hardEnd + (text[hardEnd] == '\r' && hardEnd + 1 < text.Length && text[hardEnd + 1] == '\n' ? 2 : 1)
                : hardEnd;
            var tokens = Tokenise(text, hardStart, hardEnd, surface, dpi);
            if (!wrap) AddRow(tokens, 0, tokens.Count, hardStart, hardEnd, breakEnd);
            else
            {
                int begin = 0;
                do
                {
                    double width = 0; int end = begin; int preferred = -1;
                    while (end < tokens.Count)
                    {
                        double advance = tokens[end].Width;
                        if (tokens[end].Text == "\t") advance = cellWidth * (4 - (int)Math.Round(width / Math.Max(cellWidth, 1e-6), MidpointRounding.AwayFromZero) % 4);
                        if (end > begin && width + advance > availableWidth)
                        { if (preferred > begin) end = preferred; break; }
                        width += advance; end++;
                        if (tokens[end - 1].Text is " " or "\t") preferred = end;
                    }
                    if (end == begin && begin < tokens.Count) end++;
                    int rowStart = begin < tokens.Count ? tokens[begin].Start : hardEnd;
                    int rowEnd = end > begin ? tokens[end - 1].End : hardEnd;
                    AddRow(tokens, begin, end, rowStart, rowEnd, end == tokens.Count ? breakEnd : rowEnd);
                    begin = end;
                } while (begin < tokens.Count);
            }
            if (hardEnd == text.Length) break;
            hardStart = breakEnd;
        }
        return new TextEditorGeometry(18, lineHeight, cellWidth, rows);

        void AddRow(List<Token> tokens, int firstToken, int lastToken, int start, int end, int rowBreakEnd)
        {
            var boundaries = new List<int> { start };
            var positions = new List<double> { 0 };
            var glyphs = new List<PreparedGlyph>();
            var segments = new List<EditorSegment>();
            double x = 0;
            for (int i = firstToken; i < lastToken; i++)
            {
                Token token = tokens[i];
                string display = token.Text == "\t" ? new string(' ', Math.Max(1,
                    4 - (int)Math.Round(x / Math.Max(cellWidth, 1e-6), MidpointRounding.AwayFromZero) % 4)) : token.Text;
                GdiTextProofRun run = surface.Shape(display);
                foreach (PreparedGlyph glyph in run.Glyphs)
                    glyphs.Add(glyph with { SourceCluster = token.Start - start, LogicalFontSize = 18 });
                segments.Add(new EditorSegment(token.Start, checked((int)Math.Round(x * scale)), run));
                double logicalGlyphWidth = run.Glyphs.Sum(glyph => glyph.XAdvance);
                Require(Math.Abs(logicalGlyphWidth - run.Width / scale) <= 1,
                    "Logical GDI glyph advances disagreed with the physical run width after DPI scaling.");
                x += logicalGlyphWidth;
                boundaries.Add(token.End); positions.Add(x);
            }
            rows.Add(new TextEditorLineGeometry(start, end, rowBreakEnd, baseline, x, boundaries, positions, glyphs));
            renderedRows.Add(new EditorRow(segments));
        }
    }

    private static List<Token> Tokenise(string text, int start, int end, GdiTextProofSurface surface, uint dpi)
    {
        var tokens = new List<Token>();
        for (int position = start; position < end;)
        {
            int length = StringInfo.GetNextTextElementLength(text, position);
            string element = text.Substring(position, length);
            string display = element == "\t" ? " " : element;
            tokens.Add(new Token(position, position + length, element, Measure(surface, display) / (dpi / 96d)));
            position += length;
        }
        return tokens;
    }

    private static (PreparedTextLayout Layout, string[] RowText, GdiTextProofRun[][] RowRuns, int[][] RowOffsets) BuildPreparedMessage(GdiTextProofSurface surface, uint dpi, string text, double width)
    {
        var rows = new List<PreparedTextLine>();
        var rowText = new List<string>();
        var rowRuns = new List<GdiTextProofRun[]>();
        var rowOffsets = new List<int[]>();
        double lineHeight = surface.LineHeight / (dpi / 96d), ascent = surface.Ascent / (dpi / 96d);
        int start = 0;
        while (start <= text.Length)
        {
            int end = start;
            while (end < text.Length && text[end] is not ('\r' or '\n')) end++;
            int next = end < text.Length ? end + (text[end] == '\r' && end + 1 < text.Length && text[end + 1] == '\n' ? 2 : 1) : end;
            var elements = new List<(string Text, PreparedGlyph[] Glyphs, double Width, GdiTextProofRun Run)>();
            for (int offset = start; offset < end;)
            {
                int length = StringInfo.GetNextTextElementLength(text, offset);
                string part = text.Substring(offset, length);
                GdiTextProofRun shape = surface.Shape(part);
                double logicalWidth = shape.Width / (dpi / 96d);
                Require(Math.Abs(shape.Glyphs.Sum(glyph => glyph.XAdvance) - logicalWidth) <= 1,
                    "Prepared message glyph advances disagreed with the measured run width after DPI scaling.");
                elements.Add((part, shape.Glyphs.ToArray(), logicalWidth, shape));
                offset += length;
            }
            int cursor = 0;
            var current = new List<int>();
            double currentWidth = 0;
            while (cursor < elements.Count)
            {
                int groupStart = cursor;
                while (cursor < elements.Count && !string.IsNullOrWhiteSpace(elements[cursor].Text)) cursor++;
                while (cursor < elements.Count && string.IsNullOrWhiteSpace(elements[cursor].Text)) cursor++;
                int groupEnd = cursor;
                if (groupEnd == groupStart) groupEnd = ++cursor;
                double groupWidth = elements.Skip(groupStart).Take(groupEnd - groupStart).Sum(element => element.Width);
                if (current.Count > 0 && currentWidth + groupWidth > width)
                {
                    AddMessageRow(current);
                    current.Clear(); currentWidth = 0;
                }
                if (groupWidth <= width)
                {
                    for (int i = groupStart; i < groupEnd; i++) current.Add(i);
                    currentWidth += groupWidth;
                    continue;
                }
                if (current.Count > 0)
                {
                    AddMessageRow(current);
                    current.Clear(); currentWidth = 0;
                }
                int partStart = groupStart;
                while (partStart < groupEnd)
                {
                    int partEnd = partStart; double partWidth = 0;
                    while (partEnd < groupEnd && (partEnd == partStart || partWidth + elements[partEnd].Width <= width))
                    { partWidth += elements[partEnd].Width; partEnd++; }
                    List<int> fragment = Enumerable.Range(partStart, partEnd - partStart).ToList();
                    if (partEnd == groupEnd)
                    {
                        current.AddRange(fragment);
                        currentWidth = partWidth;
                    }
                    else AddMessageRow(fragment);
                    partStart = partEnd;
                }
            }
            if (current.Count > 0 || elements.Count == 0) AddMessageRow(current);

            void AddMessageRow(IReadOnlyList<int> indices)
            {
                var glyphs = new List<PreparedGlyph>();
                var shown = new System.Text.StringBuilder();
                var runs = new List<GdiTextProofRun>(); var offsets = new List<int>(); double x = 0;
                foreach (int index in indices)
                {
                    glyphs.AddRange(elements[index].Glyphs.Select(g => g with { SourceCluster = shown.Length + g.SourceCluster, LogicalFontSize = 18 }));
                    runs.Add(elements[index].Run); offsets.Add((int)Math.Round(x * dpi / 96d));
                    x += elements[index].Width; shown.Append(elements[index].Text);
                }
                rows.Add(new PreparedTextLine(ascent + rows.Count * lineHeight, glyphs, lineHeight));
                rowText.Add(shown.ToString());
                rowRuns.Add(runs.ToArray()); rowOffsets.Add(offsets.ToArray());
            }
            if (end == text.Length) break;
            start = next;
        }
        return (new PreparedTextLayout(18, width, rows.Count * lineHeight, rows), rowText.ToArray(), rowRuns.ToArray(), rowOffsets.ToArray());
    }

    private static void RunDrawTiming(GdiTextProofSurface surface, FixtureReceipt receipt)
    {
        GdiTextProofRun run = null!;
        var prepare = Stopwatch.StartNew(); run = surface.Shape("first draw then reuse"); prepare.Stop();
        surface.Clear();
        var first = Stopwatch.StartNew(); surface.Draw(run, 10, surface.Ascent + 8, Ink, 0, 0, surface.Width, surface.Height);
        Require(GdiFlush(), "GdiFlush failed after the first draw."); uint[] firstImage = surface.ReadPixels(); first.Stop();
        int firstPixels = CountInk(firstImage);
        surface.Clear();
        var repeat = Stopwatch.StartNew(); surface.Draw(run, 10, surface.Ascent + 8, Ink, 0, 0, surface.Width, surface.Height);
        Require(GdiFlush(), "GdiFlush failed after the repeated draw."); uint[] repeatImage = surface.ReadPixels(); repeat.Stop();
        int repeatPixels = CountInk(repeatImage);
        surface.Clear();
        surface.Draw(run, 10, 45, Ink, 20, 25, 85, 55);
        Require(GdiFlush(), "GdiFlush failed after the clipped draw."); uint[] clipped = surface.ReadPixels();
        int inside = CountInsideBounds(clipped, surface.Width, 20, 25, 85, 55);
        int outside = CountOutsideBounds(clipped, surface.Width, surface.Height, 20, 25, 85, 55);
        Require(firstPixels > 0 && repeatPixels > 0 && firstImage.SequenceEqual(repeatImage),
            "First and repeated draws did not produce identical non-empty pixels.");
        Require(inside > 0 && outside == 0, "Native text drawing escaped its requested clip rectangle.");
        receipt.DrawTiming = new { firstPrepareMilliseconds = prepare.Elapsed.TotalMilliseconds,
            firstDrawMilliseconds = first.Elapsed.TotalMilliseconds, repeatDrawMilliseconds = repeat.Elapsed.TotalMilliseconds,
            firstPixels, repeatPixels, identicalImages = firstImage.SequenceEqual(repeatImage), clipInsidePixels = inside, clipOutsidePixels = outside,
            liveGdiObjects = GdiTextProofSurface.LiveGdiObjects() };
    }

    private static TextEditorGeometry GeometryFromWholeRun(GdiTextProofRun run, string sourceText, int[] sourceBoundaries,
        double scale, GdiTextProofSurface surface, bool masked)
    {
        if (run.Positions.Count != run.Text.Length + 1 || sourceBoundaries[0] != 0 || sourceBoundaries[^1] != sourceText.Length ||
            (masked ? sourceBoundaries.Length != run.Text.Length + 1 : run.Text.Length != sourceText.Length))
            throw new InvalidOperationException("Shaped run positions do not cover every source UTF-16 boundary.");
        var points = sourceBoundaries.Select((boundary, index) => run.Positions[masked ? index : boundary] / scale).ToArray();
        Require(Math.Abs(run.Glyphs.Sum(glyph => glyph.XAdvance) - run.Width / scale) <= 1,
            "Whole-run glyph advances disagreed with its measured width after DPI scaling.");
        PreparedGlyph[] glyphs = masked ? run.Glyphs.Select(glyph => glyph with
        {
            SourceCluster = glyph.SourceCluster >= 0 && glyph.SourceCluster < sourceBoundaries.Length - 1
                ? sourceBoundaries[glyph.SourceCluster] : sourceText.Length
        }).ToArray() : run.Glyphs.ToArray();
        var line = new TextEditorLineGeometry(0, sourceText.Length, sourceText.Length,
            surface.Ascent / scale, run.Width / scale, sourceBoundaries, points, glyphs);
        return new TextEditorGeometry(18, surface.LineHeight / scale,
            sourceText.Length == 0 ? 0 : run.Width / (scale * sourceText.Length), [line]);
    }

    private static double Measure(GdiTextProofSurface surface, string text) => surface.Shape(text).Width;
    private static uint ColorRef(RgbColor colour) => (uint)(colour.R | colour.G << 8 | colour.B << 16);
    private static int CountInk(uint[] pixels) => pixels.Count(pixel => (pixel & 0x00FFFFFF) != 0);
    private static bool HasDominant(IEnumerable<uint> pixels, uint color) => CountColour(pixels, color) > 0;
    private static int CountColour(IEnumerable<uint> pixels, uint color) =>
        pixels.Count(pixel => ChannelDistance(pixel & 0x00FFFFFF, DibColor(color)) < 70);
    private static uint DibColor(uint colorRef) =>
        ((colorRef & 0x000000FF) << 16) | (colorRef & 0x0000FF00) | ((colorRef & 0x00FF0000) >> 16);
    private static int ChannelDistance(uint left, uint right) =>
        Math.Abs((int)((left >> 16) & 0xFF) - (int)((right >> 16) & 0xFF)) +
        Math.Abs((int)((left >> 8) & 0xFF) - (int)((right >> 8) & 0xFF)) +
        Math.Abs((int)(left & 0xFF) - (int)(right & 0xFF));
    private static int CountInsideBounds(uint[] pixels, int width, int left, int top, int right, int bottom)
    {
        int count = 0;
        for (int y = top; y < bottom; y++) for (int x = left; x < right; x++)
            if ((pixels[y * width + x] & 0x00FFFFFF) != 0) count++;
        return count;
    }
    private static int CountOutsideBounds(uint[] pixels, int width, int height, int left, int top, int right, int bottom)
    {
        int count = 0;
        for (int y = 0; y < height; y++) for (int x = 0; x < width; x++)
            if ((x < left || x >= right || y < top || y >= bottom) && (pixels[y * width + x] & 0x00FFFFFF) != 0) count++;
        return count;
    }
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GdiFlush();

    private sealed record Token(int Start, int End, string Text, double Width);
    private sealed record EditorSegment(int SourceStart, int X, GdiTextProofRun Run);
    private sealed record EditorRow(IReadOnlyList<EditorSegment> Segments);

    private sealed class FixtureReceipt(string family, string weight, uint dpi, string face,
        int nativeWeight, double ascent, double lineHeight, int width, int height, int objectsCreated)
    {
        public string Family { get; } = family;
        public string Weight { get; } = weight;
        public uint Dpi { get; } = dpi;
        public string Face { get; } = face;
        public int NativeWeight { get; } = nativeWeight;
        public double Ascent { get; } = ascent;
        public double LineHeight { get; } = lineHeight;
        public int Width { get; } = width;
        public int Height { get; } = height;
        public int ObjectsCreated { get; } = objectsCreated;
        public double TotalMilliseconds { get; set; }
        public int FinalPixels { get; set; }
        public int LiveObjectsBeforeDispose { get; set; }
        public int LiveObjectsAfterDispose { get; set; }
        public object? FindPassword { get; set; }
        public object? Editor { get; set; }
        public object? CaretDamage { get; set; }
        public object? Message { get; set; }
        public object? Lifetime { get; set; }
        public object? DrawTiming { get; set; }
    }
}
