using Gubb.UiPilot;

internal static class TextEditorCaretClipCase
{
    private const string EditorId = "text-editor-theme-editor";
    private const byte CaretBlue = 255;
    private const byte CaretGreen = 0;
    private const byte CaretRed = 255;
    private const int FirstProofLineLength = 254;
    private const double CaretEdgeSearchWidth = 8;
    private const double FirstVisibleLineSearchHeight = 24;
    private const double MinimumCaretRunHeight = 4;

    internal static async Task RunAsync(GubbTestApp app, CancellationToken token, string? expectedRenderer = null)
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux())
            throw new PlatformNotSupportedException("The TextEditor caret pixel proof requires an authenticated Win32 or Wayland screenshot and scrollbar route.");

        GubbTestWindow window = app.MainWindow;
        GubbTestWindowGeometry geometry = await window.ReadGeometryAsync(token);
        string? expectedRendererName = expectedRenderer switch
        {
            null => null,
            "gdi" => "GDI",
            "software" => "Software",
            "d3d11" => "Direct3D11",
            "d3d12" => "Direct3D12",
            "vulkan" => "Vulkan",
            "opengl" => "OpenGL",
            _ => throw new ArgumentOutOfRangeException(nameof(expectedRenderer))
        };
        if (expectedRendererName is not null &&
            !string.Equals(geometry.Renderer, expectedRendererName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Expected the {geometry.Host} {expectedRendererName} TextEditor proof; observed renderer={geometry.Renderer}.");
        GubbTestElement editor = window.ById(EditorId);
        GubbTestTextEditorScrollState initial = await editor.ReadTextEditorScrollAsync(token);
        Require(initial.TextLength > 4096 && !initial.WordWrap && initial.HorizontalBarVisible && initial.VerticalBarVisible &&
            initial.VerticalOffset <= 1 && initial.HorizontalOffset <= 1,
            "The opted-in TextEditor did not start with the expected long buffer and unscrolled viewport.");
        string initialFingerprint = (await editor.ReadTextEditorScrollFingerprintAsync(token)).TextFingerprint;
        double firstLineX = initial.ViewportClipLeft - initial.ViewportLeft + 20;
        double firstLineY = initial.ViewportClipTop - initial.ViewportTop + 9;
        await editor.DoubleClickTextEditorAsync(firstLineX, firstLineY, token);
        await editor.ExpectFocusedAsync(token);

        await window.PressAsync(GubbTestKey.Home, token);
        GubbTestTextState leftCaret = await editor.ReadTextStateAsync(token);
        RequireUnselectedEditor(leftCaret, "Home");
        Require(leftCaret.CaretIndex == 0,
            "Home did not place the caret at the first character of the long first line.");
        List<string> pixelFailures = [];
        GubbTestTextEditorScrollState horizontal = await editor.ReadTextEditorScrollAsync(token);
        Require(horizontal.HorizontalBarVisible && horizontal.HorizontalUpperBound > 32 &&
            horizontal.HorizontalBar is not null,
            "The opted-in TextEditor did not expose the expected horizontal scroll range.");
        await CheckCaretPixelsAsync(window, horizontal, present: true, nearRightEdge: false,
            "visible caret at the line start", pixelFailures, token);

        GubbTestTextEditorScrollState leftClamped = await ClickTrackToEdgeAsync(editor, horizontal,
            leftCaret, atEnd: true, "scrolling the line start beyond the left edge", token);
        Require(leftClamped.HorizontalUpperBound - leftClamped.HorizontalOffset <= 1.5,
            "The horizontal scrollbar did not reach its committed right endpoint.");
        await CheckCaretPixelsAsync(window, leftClamped, present: false, nearRightEdge: false,
            "line-start caret outside the left edge", pixelFailures, token);

        GubbTestTextEditorScrollState restoredLeft = await ClickTrackToEdgeAsync(editor, leftClamped,
            leftCaret, atEnd: false, "restoring the line-start caret", token);
        Require(restoredLeft.HorizontalOffset <= 1.5,
            "The horizontal scrollbar did not return to its committed left endpoint.");
        await CheckCaretPixelsAsync(window, restoredLeft, present: true, nearRightEdge: false,
            "restored line-start caret", pixelFailures, token);

        await window.PressAsync(GubbTestKey.End, token);
        GubbTestTextState rightCaret = await editor.ReadTextStateAsync(token);
        RequireUnselectedEditor(rightCaret, "End");
        Require(rightCaret.CaretIndex == FirstProofLineLength,
            "End did not place the caret at the first newline after the long first line.");
        GubbTestTextEditorScrollState horizontalAtEnd = await editor.ReadTextEditorScrollAsync(token);
        await CheckCaretPixelsAsync(window, horizontalAtEnd, present: true, nearRightEdge: true,
            "visible caret at the line end", pixelFailures, token);

        GubbTestTextEditorScrollState rightClamped = await ClickTrackToEdgeAsync(editor, horizontalAtEnd,
            rightCaret, atEnd: false, "scrolling the line end beyond the right edge", token);
        Require(rightClamped.HorizontalOffset <= 1.5,
            "The horizontal scrollbar did not reach its committed left endpoint.");
        await CheckCaretPixelsAsync(window, rightClamped, present: false, nearRightEdge: true,
            "line-end caret outside the right edge", pixelFailures, token);

        GubbTestTextEditorScrollState restoredRight = await ClickTrackToEdgeAsync(editor, rightClamped,
            rightCaret, atEnd: true, "restoring the line-end caret", token);
        Require(restoredRight.HorizontalUpperBound - restoredRight.HorizontalOffset <= 1.5,
            "The horizontal scrollbar did not return to its committed right endpoint.");
        await CheckCaretPixelsAsync(window, restoredRight, present: true, nearRightEdge: true,
            "restored line-end caret", pixelFailures, token);
        if (OperatingSystem.IsWindows())
        {
            GubbTestWindowGeometry beforeResize = await window.ReadGeometryAsync(token);
            GubbTestWindowGeometry afterResize = await window.ResizeRightEdgeAsync(beforeResize.ContentWidth + 120, token);
            Require(afterResize.ContentWidth > beforeResize.ContentWidth + 40,
                $"The Win32 editor resize did not grow the content width enough: {beforeResize.ContentWidth} to {afterResize.ContentWidth}.");
            await RequireTextStateAsync(editor, rightCaret, "after resizing the renderer window", token);
            GubbTestTextEditorScrollState afterResizeScroll = await editor.ReadTextEditorScrollAsync(token);
            Require(afterResizeScroll.HorizontalBarVisible && afterResizeScroll.VerticalBarVisible,
                "Resizing removed the long TextEditor scrollbars.");
            await CheckCaretPixelsAsync(window, afterResizeScroll, present: true, nearRightEdge: true,
                "line-end caret after resizing", pixelFailures, token);
        }
        // The long document is omitted from text-state reads. A length check misses same-length edits.
        string finalFingerprint = (await editor.ReadTextEditorScrollFingerprintAsync(token)).TextFingerprint;
        Require(finalFingerprint == initialFingerprint, "Scrolling or resizing changed the editor contents.");
        if (pixelFailures.Count != 0)
            throw new InvalidOperationException(string.Join(Environment.NewLine, pixelFailures));

        if (OperatingSystem.IsWindows())
        {
            await window.PressAsync(GubbTestKey.F6, token);
            await editor.ExpectFocusedAsync(token);

            await window.PressChordAsync(GubbTestChord.ControlA, token);
            GubbTestTextState selected = await editor.ReadTextStateAsync(token);
            Require(selected.SelectionStart == 0 && selected.TextLength == initial.TextLength &&
                selected.SelectionLength == initial.TextLength,
                "Ctrl+A did not select all TextEditor contents.");

            const string replacement = "Renderer editing works.";
            await editor.TypeTextAsync(replacement, token);
            GubbTestTextState typed = await editor.ReadTextStateAsync(token);
            Require(typed.Text == replacement && typed.SelectionLength == 0 && typed.CaretIndex == replacement.Length,
                "Typing did not replace the selected TextEditor contents and place the caret after the replacement.");

            await window.PressChordAsync(GubbTestChord.ShiftF8, token);
            GubbTestPromptAction cancel = await window.ObservePromptActionAsync("cancel", "Cancel", token);
            await cancel.ClickAsync(token);
            GubbTestTextState afterPrompt = await editor.ReadTextStateAsync(token);
            Require(afterPrompt.Text == replacement && afterPrompt.CaretIndex == replacement.Length && afterPrompt.SelectionLength == 0,
                "Dismissing the Shift+F8 confirmation changed the edited TextEditor contents.");
        }
    }

    private static async Task<GubbTestTextEditorScrollState> ClickTrackToEdgeAsync(GubbTestElement editor,
        GubbTestTextEditorScrollState initial, GubbTestTextState expectedText, bool atEnd, string stage,
        CancellationToken token)
    {
        const int maximumPageClicks = 6;
        GubbTestTextEditorScrollState current = initial;
        double viewportWidth = current.ViewportClipWidth;
        Require(double.IsFinite(viewportWidth) && viewportWidth > 0,
            "The TextEditor has no usable clipped viewport width for bounded page scrolling.");
        int pageLimit = checked((int)Math.Ceiling(current.HorizontalUpperBound / viewportWidth) + 1);
        Require(pageLimit <= maximumPageClicks,
            $"The fixture needs {pageLimit} page clicks, above the {maximumPageClicks}-click bound.");

        for (int page = 0; page < pageLimit && !AtEdge(current, atEnd); page++)
        {
            GubbTestTextEditorScrollBar bar = current.HorizontalBar
                ?? throw new InvalidOperationException("The horizontal scrollbar geometry is missing.");
            GubbTestGeometry track = bar.Track;
            GubbTestGeometry thumb = bar.Thumb;
            double gapStart = atEnd ? thumb.Left + thumb.Width : track.Left;
            double gapEnd = atEnd ? track.Left + track.Width : thumb.Left;
            Require(gapEnd - gapStart > 2,
                $"No clear horizontal track gap remains before the requested endpoint while {stage}.");

            double x = gapStart + (gapEnd - gapStart) / 2;
            double y = track.Top + track.Height / 2;
            double previousOffset = current.HorizontalOffset;
            await editor.ClickTextEditorScrollTrackAsync(GubbTestScrollOrientation.Horizontal, x, y, token);
            await RequireTextStateAsync(editor, expectedText, $"while {stage}", token);
            current = await editor.ReadTextEditorScrollAsync(token);
            bool progressed = atEnd
                ? current.HorizontalOffset > previousOffset + 0.5
                : current.HorizontalOffset < previousOffset - 0.5;
            Require(progressed, $"A horizontal page click made no forward progress while {stage}.");
        }

        Require(AtEdge(current, atEnd), $"The horizontal scrollbar did not reach the requested endpoint while {stage}.");
        return current;
    }

    private static bool AtEdge(GubbTestTextEditorScrollState state, bool atEnd) => atEnd
        ? state.HorizontalUpperBound - state.HorizontalOffset <= 1.5
        : state.HorizontalOffset <= 1.5;

    private static async Task CheckCaretPixelsAsync(GubbTestWindow window, GubbTestTextEditorScrollState viewport,
        bool present, bool nearRightEdge, string stage,
        List<string> failures, CancellationToken token)
    {
        if (!present)
        {
            GubbTestScreenshot screenshot = await window.CaptureScreenshotAsync(token);
            byte[] pixels = screenshot.Pixels;
            if (pixels.Length != checked(screenshot.Width * screenshot.Height * 4))
                throw new InvalidDataException("The authenticated screenshot pixel buffer does not match its dimensions.");

            for (int index = 0; index < pixels.Length; index += 4)
            {
                if (pixels[index] == CaretBlue && pixels[index + 1] == CaretGreen && pixels[index + 2] == CaretRed)
                {
                    failures.Add($"The TextEditor caret's distinctive RGB ink remained in the authenticated screenshot: {stage}.");
                    return;
                }
            }

            return;
        }

        GubbTestWindowInfo content = window.WindowInfo
            ?? throw new InvalidDataException("The authenticated window content offset was not available for the caret patch.");
        var (geometry, stableScreenshot) = await RunnerScreenshotSupport.CaptureStableAsync(window, token);
        if (!double.IsFinite(viewport.ViewportClipWidth) || viewport.ViewportClipWidth <= 0 ||
            !double.IsFinite(viewport.ViewportClipHeight) || viewport.ViewportClipHeight <= 0)
            throw new InvalidDataException("The TextEditor did not report a usable clipped viewport for caret pixels.");

        double patchWidth = Math.Min(CaretEdgeSearchWidth, viewport.ViewportClipWidth);
        double patchHeight = Math.Min(FirstVisibleLineSearchHeight, viewport.ViewportClipHeight);
        double patchLeft = nearRightEdge
            ? viewport.ViewportClipLeft + viewport.ViewportClipWidth - patchWidth
            : viewport.ViewportClipLeft;
        RunnerScreenshotSupport.PixelPatch patch = RunnerScreenshotSupport.CapturePatch(stableScreenshot,
            geometry, content, patchLeft, viewport.ViewportClipTop, patchWidth, patchHeight);
        int requiredRunHeight = Math.Max(3, (int)Math.Ceiling(MinimumCaretRunHeight * geometry.Scale));
        RunnerScreenshotSupport.Rgb caretInk = new(CaretRed, CaretGreen, CaretBlue);
        if (!patch.ContainsVerticalRun(pixel => pixel == caretInk, requiredRunHeight))
            failures.Add($"The TextEditor caret's distinctive RGB ink did not form a {requiredRunHeight}-pixel vertical run near the " +
                $"{(nearRightEdge ? "right" : "left")} edge of the first visible line: {stage}.");
    }

    private static async Task RequireTextStateAsync(GubbTestElement editor, GubbTestTextState expected,
        string stage, CancellationToken token)
    {
        await editor.ExpectFocusedAsync(token);
        GubbTestTextState actual = await editor.ReadTextStateAsync(token);
        if (actual != expected)
            throw new InvalidOperationException($"Editor state changed {stage}. " +
                $"Length {expected.TextLength} to {actual.TextLength}, caret {expected.CaretIndex} to {actual.CaretIndex}, " +
                $"selection (start, length) ({expected.SelectionStart}, {expected.SelectionLength}) to " +
                $"({actual.SelectionStart}, {actual.SelectionLength}).");
    }

    private static void RequireUnselectedEditor(GubbTestTextState state, string key)
    {
        Require(state.Kind == "TextEditor" && state.CaretIndex is not null &&
            state.SelectionLength == 0 && state.SelectionStart == state.CaretIndex,
            $"{key} did not leave one unselected TextEditor caret.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
