using Gubb.Assets;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.FrameworkOperations;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Themes;
using Gubb.Ui;

namespace Gubb.Tests;

internal static class FrameworkCssPaintBenchmark
{
    private static readonly LogicalBounds Viewport = new(0, 0, 176, 76);
    private static readonly LogicalBounds ButtonBounds = new(24, 20, 128, 36);

    internal static IReadOnlyList<FrameworkWorkloadOperation> Run(int count, int warmup, int repeats)
    {
        var results = new List<FrameworkWorkloadOperation>(6);
        results.Add(RunDraw("css-paint-dark-draw", SuppliedThemes.GubbDark, false, false,
            count, warmup, repeats, expectedShadow: false, expectedGradient: false));
        results.Add(RunDraw("css-paint-modern-draw", SuppliedThemes.GubbDarkModern, false, false,
            count, warmup, repeats, expectedShadow: true, expectedGradient: true));
        results.Add(RunDraw("css-paint-modern-no-shadow-draw", SuppliedThemes.GubbDarkModern, true, false,
            count, warmup, repeats, expectedShadow: false, expectedGradient: true));
        results.Add(RunDraw("css-paint-modern-no-gradient-draw", SuppliedThemes.GubbDarkModern, false, true,
            count, warmup, repeats, expectedShadow: true, expectedGradient: false));
        results.Add(RunHoverCapture("css-paint-dark-hover-capture", SuppliedThemes.GubbDark,
            count, warmup, repeats));
        results.Add(RunHoverCapture("css-paint-modern-hover-capture", SuppliedThemes.GubbDarkModern,
            count, warmup, repeats));
        return results;
    }

    private static FrameworkWorkloadOperation RunDraw(string name, StyleSheet theme, bool removeShadow,
        bool removeGradient, int count, int warmup, int repeats, bool expectedShadow, bool expectedGradient)
    {
        (ControlCoordinator coordinator, Button button) = CreateButton(theme, removeShadow, removeGradient);
        using (coordinator.Root)
        using (coordinator)
        using (ControlFrame frame = coordinator.Capture())
        {
            CapturedControl captured = ValidateDecorations(frame, button, expectedShadow, expectedGradient, name);
            ValidateGeometry(captured);

            var firstContext = CreateContext();
            frame.Draw(firstContext, Viewport);
            var secondContext = CreateContext();
            frame.Draw(secondContext, Viewport);
            int reusedImageCount = ValidateImages(firstContext, secondContext, expectedShadow || expectedGradient, name);

            ControlDrawingReplayTests.RecordingContext? context = null;
            int imageCount = 0;
            IReadOnlyList<BatchResult> batches = FrameworkControlCaptureBenchmark.RunOperationBatches(
                count, warmup, repeats,
                _ => context = CreateContext(),
                _ => frame.Draw(context!, Viewport),
                _ =>
                {
                    imageCount = context!.Images.Count;
                    ValidateImageCount(context, expectedShadow || expectedGradient, name);
                },
                () => $"controls=1;images={imageCount};shadow={expectedShadow};gradient={expectedGradient}");

            string description = $"Draw one 128 by 36 framework Button through a captured frame using {ThemeName(theme)}. " +
                "The recording context uses pixel scale 1 and supports raster images. Each measured draw gets a fresh context outside timing. " +
                $"Consecutive draws reused {reusedImageCount} raster images.";
            return new FrameworkWorkloadOperation(name, description, batches);
        }
    }

    private static FrameworkWorkloadOperation RunHoverCapture(string name, StyleSheet theme,
        int count, int warmup, int repeats)
    {
        (ControlCoordinator coordinator, Button button) = CreateButton(theme, removeShadow: false, removeGradient: false);
        using (coordinator.Root)
        using (coordinator)
        {
            int capturedControls = 0;
            bool capturedHoveredButton = false;
            IReadOnlyList<BatchResult> batches = FrameworkControlCaptureBenchmark.RunOperationBatches(
                count, warmup, repeats,
                _ =>
                {
                    coordinator.PointerMoved(Viewport.Right + 20, Viewport.Bottom + 20);
                    coordinator.Update(Viewport);
                },
                _ =>
                {
                    coordinator.PointerMoved(ButtonBounds.X + ButtonBounds.Width / 2,
                        ButtonBounds.Y + ButtonBounds.Height / 2);
                    coordinator.Update(Viewport);
                    using ControlFrame frame = coordinator.Capture();
                    capturedControls = frame.Controls.Count;
                    capturedHoveredButton = button.IsHovered && capturedControls == 1 &&
                        ReferenceEquals(frame.Controls[0].Origin, button);
                },
                _ =>
                {
                    if (capturedControls != 1 || !capturedHoveredButton)
                        throw new InvalidOperationException($"{name} captured {capturedControls} controls; expected the hovered Button as the only control.");
                },
                () => $"controls={capturedControls};hovered={capturedHoveredButton}");

            string description = $"Move the pointer onto one 128 by 36 framework Button, update the {ThemeName(theme)} coordinator, and capture then dispose its frame without drawing.";
            return new FrameworkWorkloadOperation(name, description, batches);
        }
    }

    private static (ControlCoordinator Coordinator, Button Button) CreateButton(StyleSheet theme,
        bool removeShadow, bool removeGradient)
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([theme]);
        var button = new Button("Apply");
        button.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        button.LocalStyle.Set(LayoutProperties.Position, PositionMode.Absolute);
        button.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(ButtonBounds.X));
        button.LocalStyle.Set(LayoutProperties.Top, LayoutInset.Pixels(ButtonBounds.Y));
        button.LocalStyle.Set(LayoutProperties.BoxSizing, LayoutBoxSizing.BorderBox);
        button.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(ButtonBounds.Width));
        button.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(ButtonBounds.Height));
        if (removeShadow) button.LocalStyle.Set(StyleProperties.BoxShadow, null);
        if (removeGradient) button.LocalStyle.Set(StyleProperties.BackgroundImage, null);
        root.AddChild(button);

        var coordinator = new ControlCoordinator(root, static () => { });
        coordinator.Update(Viewport);
        return (coordinator, button);
    }

    private static CapturedControl FindButton(ControlFrame frame, Button button)
    {
        if (frame.Controls.Count != 1 || !ReferenceEquals(frame.Controls[0].Origin, button))
            throw new InvalidOperationException($"The CSS paint workload captured {frame.Controls.Count} controls instead of its one framework Button.");
        return frame.Controls[0];
    }

    private static CapturedControl ValidateDecorations(ControlFrame frame, Button button, bool expectedShadow,
        bool expectedGradient, string name)
    {
        CapturedControl buttonControl = FindButton(frame, button);
        int decorationEntries = 0;
        bool hasShadow = false;
        bool hasGradient = false;
        foreach (CapturedControl entry in frame.DrawOrder)
        {
            if (entry.Bounds != ButtonBounds || entry.Decoration is not { } decoration) continue;
            decorationEntries++;
            hasShadow |= decoration.Shadow is not null;
            hasGradient |= decoration.BackgroundImage is not null;
        }

        if (decorationEntries != 1 || hasShadow != expectedShadow || hasGradient != expectedGradient)
            throw new InvalidOperationException($"{name} captured {decorationEntries} Button decoration entries at {ButtonBounds} " +
                $"(shadow={hasShadow}, gradient={hasGradient}); expected one entry (shadow={expectedShadow}, gradient={expectedGradient}).");
        return buttonControl;
    }

    private static void ValidateGeometry(CapturedControl captured)
    {
        if (captured.Bounds != ButtonBounds)
            throw new InvalidOperationException($"CSS paint changed Button geometry from {ButtonBounds} to {captured.Bounds}.");
    }

    private static ControlDrawingReplayTests.RecordingContext CreateContext() =>
        new(pixelScale: 1) { SupportsRasterImages = true };

    private static int ValidateImages(ControlDrawingReplayTests.RecordingContext first,
        ControlDrawingReplayTests.RecordingContext second, bool expectedImages, string name)
    {
        ValidateImageCount(first, expectedImages, name);
        ValidateImageCount(second, expectedImages, name);
        if (first.Images.Count != second.Images.Count)
            throw new InvalidOperationException($"{name} changed its raster image count between consecutive draws.");

        int reusedImageCount = 0;
        for (int index = 0; index < first.Images.Count; index++)
        {
            (DecodedRasterImage firstImage, LogicalBounds firstBounds) = first.Images[index];
            (DecodedRasterImage secondImage, LogicalBounds secondBounds) = second.Images[index];
            bool pixelsMatch = firstImage.Width == secondImage.Width && firstImage.Height == secondImage.Height &&
                firstImage.RgbaPixels.SequenceEqual(secondImage.RgbaPixels);
            if (firstBounds != secondBounds || !pixelsMatch)
                throw new InvalidOperationException($"{name} raster image {index} changed between draws: " +
                    $"bounds {firstBounds} vs {secondBounds}, size {firstImage.Width}x{firstImage.Height} vs " +
                    $"{secondImage.Width}x{secondImage.Height}, pixelsMatch={pixelsMatch}.");
            if (ReferenceEquals(firstImage, secondImage)) reusedImageCount++;
        }
        return reusedImageCount;
    }

    private static void ValidateImageCount(ControlDrawingReplayTests.RecordingContext context,
        bool expectedImages, string name)
    {
        if ((context.Images.Count > 0) != expectedImages)
            throw new InvalidOperationException($"{name} recorded {context.Images.Count} raster images; expected images={expectedImages}.");
    }

    private static string ThemeName(StyleSheet theme) =>
        ReferenceEquals(theme, SuppliedThemes.GubbDarkModern) ? "Gubb Dark (Modern)" : "Gubb Dark";
}
