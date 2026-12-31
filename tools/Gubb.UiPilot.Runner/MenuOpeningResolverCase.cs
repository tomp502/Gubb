using Gubb.UiPilot;
using Gubb.UiPilot.Protocol;

internal static class MenuOpeningResolverCase
{
    private const string FileHeaderId = "file-menu";
    private const string DiagnosticId = "menu-diagnostic";
    private const string EditorId = "menu-focus-editor";

    internal static async Task RunCaseAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        string expectedHost = OperatingSystem.IsLinux() ? "Wayland" : "Win32";
        GubbTestWindowGeometry geometry = await window.ReadGeometryAsync(token);
        bool expectedFrame = OperatingSystem.IsLinux()
            ? geometry.Frame.StartsWith("Gubb-drawn", StringComparison.Ordinal)
            : geometry.Frame == "Gubb-drawn";
        if (geometry.Host != expectedHost || geometry.Renderer != "Vulkan" || !expectedFrame)
            throw new InvalidOperationException(
                $"Expected {expectedHost} Vulkan menu resolver proof; observed {geometry.Host} {geometry.Renderer} {geometry.Frame}.");

        GubbTestElement diagnostic = window.ById(DiagnosticId);
        GubbTestElement editor = window.ById(EditorId);
        GubbTestElement file = window.ById(FileHeaderId);
        await diagnostic.ExpectTextAsync("Menu resolver ready.", token);

        await editor.ClickAsync(token);
        await editor.ExpectFocusedAsync(token);

        GubbTestMenuSnapshot pointerMenu = await file.OpenMenuAsync(token);
        RequireHeader(pointerMenu, "The pointer opening did not resolve the File menu.");
        GubbTestMenuRow pointerRow = FindRow(pointerMenu, "Open project (opening 1)");

        GubbTestMenuActionResult pointerAction = await file.ActivateMenuRowAsync(pointerRow, token);
        RequireInvoked(pointerAction, "The pointer-opened project action did not retire its popup.");
        await diagnostic.ExpectTextAsync("Opened project from menu opening 1.", token);
        await editor.ExpectFocusedAsync(token);
        RequireSameWindow(geometry, await window.ReadGeometryAsync(token));

        GubbTestMenuSnapshot secondMenu = await file.OpenMenuAsync(token);
        RequireHeader(secondMenu, "The second pointer opening did not resolve the File menu.");
        GubbTestMenuRow secondRow = FindRow(secondMenu, "Open project (opening 2)");
        GubbTestMenuActionResult secondAction = await file.ActivateMenuRowAsync(secondRow, token);
        RequireInvoked(secondAction, "The second pointer-opened project action did not retire its popup.");
        await diagnostic.ExpectTextAsync("Opened project from menu opening 2.", token);
        await editor.ExpectFocusedAsync(token);
        RequireSameWindow(geometry, await window.ReadGeometryAsync(token));
        if (await window.ReadMenuAsync(token) is not null)
            throw new InvalidOperationException("The second pointer-opened menu remained active after its action.");

        GubbTestMenuSnapshot keyboardMenu = await window.OpenMenuByKeyboardAsync(FileHeaderId, token);
        RequireHeader(keyboardMenu, "The F10 opening did not resolve the File menu.");
        GubbTestMenuRow keyboardRow = FindRow(keyboardMenu, "Open project (opening 3)");
        GubbTestMenuActionResult keyboardAction = await file.ActivateMenuRowAsync(keyboardRow, token);
        RequireInvoked(keyboardAction, "The F10-opened project action did not retire its popup.");
        await diagnostic.ExpectTextAsync("Opened project from menu opening 3.", token);
        await editor.ExpectFocusedAsync(token);
        RequireSameWindow(geometry, await window.ReadGeometryAsync(token));
        if (await window.ReadMenuAsync(token) is not null)
            throw new InvalidOperationException("The F10-opened menu remained active after its action.");

        GubbTestMenuSnapshot escapeMenu = await file.OpenMenuAsync(token);
        RequireHeader(escapeMenu, "The File menu did not reopen for the Escape check.");
        await file.DismissMenuAsync(token);
        if (await window.ReadMenuAsync(token) is not null)
            throw new InvalidOperationException("Escape left the File menu open.");
        await editor.ExpectFocusedAsync(token);
        RequireSameWindow(geometry, await window.ReadGeometryAsync(token));

        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await editor.TypeTextAsync("Restored", token);
        GubbTestTextState restoredText = await editor.ReadTextStateAsync(token);
        if (restoredText.Text != "Restored")
            throw new InvalidOperationException($"Typing after Escape did not replace the focused editor text. Observed '{restoredText.Text ?? "unavailable"}'.");
    }

    private static GubbTestMenuRow FindRow(GubbTestMenuSnapshot menu, string caption) =>
        menu.Rows.SingleOrDefault(row => row.Level == 0 && row.Kind == "action" && row.Enabled && row.Label == caption)
        ?? throw new InvalidOperationException($"The resolved menu did not expose enabled action '{caption}'.");

    private static void RequireHeader(GubbTestMenuSnapshot menu, string error)
    {
        if (menu.HeaderId != FileHeaderId)
            throw new InvalidOperationException($"{error} Observed header '{menu.HeaderId ?? "none"}'.");
    }

    private static void RequireSameWindow(GubbTestWindowGeometry expected, GubbTestWindowGeometry actual)
    {
        if (actual.Id != expected.Id || actual.Handle != expected.Handle || actual.ProcessId != expected.ProcessId)
            throw new InvalidOperationException("The menu action did not return focus in the original application window.");
    }

    private static void RequireInvoked(GubbTestMenuActionResult result, string error)
    {
        if (result is not { Outcome: GubbTestMenuActionOutcome.PopupRetired,
            AttemptedInputEvents: 2, InsertedInputEvents: 2 })
            throw new InvalidOperationException(error);
    }
}
