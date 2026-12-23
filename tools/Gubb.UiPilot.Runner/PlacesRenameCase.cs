using Gubb.UiPilot;

internal static class PlacesRenameCase
{
    internal static async Task RunAsync(GubbTestApp app, CancellationToken token, string? screenshotPath)
    {
        GubbTestWindow window = app.MainWindow;
        string lanternSummary = await ReadLabelAsync(window, "saved-summary", token);

        await window.ById("place-olive").ClickAsync(token);
        string originalOliveSummary = await ReadLabelAsync(window, "saved-summary", token);
        Require(originalOliveSummary.Contains("Olive Yard", StringComparison.Ordinal),
            "The Olive Yard saved summary was not displayed after selecting its record.");

        IReadOnlyList<GubbTestInspectionElement> initial = await window.InspectAsync(cancellationToken: token);
        if (screenshotPath is not null)
        {
            var (_, screenshot) = await RunnerScreenshotSupport.CaptureStableAsync(window, token);
            WindowScreenshotCase.PublishScreenshot(screenshotPath, screenshot, token);
        }

        await ReplaceTextAsync(window,
            window.Target(FindById(initial, "name")), "Olive Yard Draft", token);
        IReadOnlyList<GubbTestInspectionElement> afterNameEdit = await window.InspectAsync(cancellationToken: token);
        GubbTestTarget town = window.Target(FindFollowingTextBox(afterNameEdit, "Town"));
        await ReplaceTextAsync(window, town, "", token);
        await window.ById("save").ClickAsync(token);

        await window.ById("form-message").ExpectTextAsync(
            "Enter a town before saving. Your draft is still here.", token);
        Require(await ReadCaptionAsync(window, "place-olive", token) == "Olive Yard",
            "A save with a blank Town changed the saved Olive Yard button caption.");
        Require(await ReadLabelAsync(window, "saved-summary", token) == originalOliveSummary,
            "A save with a blank Town changed the saved Olive Yard summary.");
        Require(await ReadTextAsync(window.ById("name"), token) == "Olive Yard Draft",
            "The rejected save did not retain the edited name draft.");
        GubbTestTextState rejectedTown = await town.ReadTextStateAsync(token);
        Require(rejectedTown.Text is { Length: 0 },
            "The rejected save did not retain the blank Town draft.");

        await window.ById("revert").ClickAsync(token);
        Require(await ReadTextAsync(window.ById("name"), token) == "Olive Yard",
            "Revert did not restore Olive Yard's saved name.");
        town = window.Target(FindFollowingTextBox(await window.InspectAsync(cancellationToken: token), "Town"));
        Require(await ReadTextAsync(town, token) == "York",
            "Revert did not restore Olive Yard's saved Town.");
        Require(await ReadLabelAsync(window, "saved-summary", token) == originalOliveSummary,
            "Revert changed Olive Yard's saved summary.");

        IReadOnlyList<GubbTestInspectionElement> beforeRename = await window.InspectAsync(cancellationToken: token);
        await ReplaceTextAsync(window,
            window.Target(FindById(beforeRename, "name")), "Olive Yard East", token);
        await AddTagAsync(window, "patio", token);
        await window.ById("save").ClickAsync(token);

        Require(await ReadCaptionAsync(window, "place-olive", token) == "Olive Yard East",
            "A valid save did not update the Olive Yard button to its saved name.");
        string savedOliveSummary = await ReadLabelAsync(window, "saved-summary", token);
        Require(savedOliveSummary.Contains("Olive Yard East", StringComparison.Ordinal) &&
            savedOliveSummary.Contains("lunch, patio", StringComparison.Ordinal),
            $"The saved summary did not show the renamed Olive Yard and patio tag: {savedOliveSummary}");

        await window.ById("place-lantern").ClickAsync(token);
        Require(await ReadLabelAsync(window, "saved-summary", token) == lanternSummary,
            "Saving Olive Yard changed The Lantern's saved summary.");
        Require(await ReadTextAsync(window.ById("name"), token) == "The Lantern",
            "Selecting The Lantern did not restore its saved name.");

        await window.ById("place-olive").ClickAsync(token);
        Require(await ReadCaptionAsync(window, "place-olive", token) == "Olive Yard East",
            "The renamed Olive Yard button was not available for returning to the record.");
        Require(await ReadLabelAsync(window, "saved-summary", token) == savedOliveSummary,
            "Returning through the renamed button did not show the same saved Olive Yard summary.");
        Require(await ReadTextAsync(window.ById("name"), token) == "Olive Yard East",
            "Returning through the renamed button did not restore the saved Olive Yard name.");
        GubbTestInspectionElement savedTown = FindFollowingTextBox(
            await window.InspectAsync(cancellationToken: token), "Town");
        Require(await ReadTextAsync(window.Target(savedTown), token) == "York",
            "The valid Olive Yard Town was not retained after switching records and returning.");
        IReadOnlyList<GubbTestInspectionElement> savedTags = await window.InspectAsync(cancellationToken: token);
        string[] oliveTags = savedTags.Where(element => element.Visible && element.Kind == "Label" &&
                element.Caption is "lunch" or "patio")
            .Select(element => element.Caption!)
            .ToArray();
        string[] expectedTags = ["lunch", "patio"];
        Require(oliveTags.Order(StringComparer.Ordinal).SequenceEqual(expectedTags.Order(StringComparer.Ordinal)),
            $"The saved Olive Yard should retain its original lunch tag and exactly one submitted patio tag; observed [{string.Join(", ", oliveTags)}].");
    }

    private static async Task AddTagAsync(GubbTestWindow window, string tag, CancellationToken token)
    {
        IReadOnlyList<GubbTestInspectionElement> elements = await window.InspectAsync(cancellationToken: token);
        GubbTestInspectionElement addButton = Unique(elements,
            element => element.Visible && element.Kind == "Button" && element.Caption == "Add",
            "visible TagEditor Add button");
        GubbTestInspectionElement editor = Unique(elements,
            element => element.Visible && element.Kind == "TextBox" && element.ParentIdentity == addButton.ParentIdentity,
            "TagEditor text field beside Add");

        await ReplaceTextAsync(window, window.Target(editor), tag, token);

        elements = await window.InspectAsync(cancellationToken: token);
        addButton = Unique(elements,
            element => element.Visible && element.Enabled && element.Kind == "Button" && element.Caption == "Add",
            "current visible TagEditor Add button");
        await window.Target(addButton).ClickAsync(token);

        elements = await window.InspectAsync(cancellationToken: token);
        Require(elements.Any(element => element.Visible && element.Kind == "Label" && element.Caption == tag),
            $"The submitted '{tag}' tag was not visible in Olive Yard's draft.");
    }

    private static async Task ReplaceTextAsync(GubbTestWindow window, GubbTestTarget target,
        string value, CancellationToken token)
    {
        await target.ClickAsync(token);
        await target.ExpectFocusedAsync(token);
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        if (value.Length == 0)
            await window.PressAsync(GubbTestKey.Backspace, token);
        else
            await target.TypeTextAsync(value, token);
        GubbTestTextState state = await target.ReadTextStateAsync(token);
        Require(state.Text == value,
            $"The text field did not retain the replacement value '{value}'.");
    }

    private static async Task<string?> ReadTextAsync(GubbTestElement element, CancellationToken token) =>
        (await element.ReadTextStateAsync(token)).Text;

    private static async Task<string?> ReadTextAsync(GubbTestTarget target, CancellationToken token) =>
        (await target.ReadTextStateAsync(token)).Text;

    private static async Task<string> ReadCaptionAsync(GubbTestWindow window, string id, CancellationToken token)
    {
        GubbTestControlState state = await window.ById(id).ReadStateAsync(token);
        Require(state.Status == GubbTestControlStateStatus.Present && state.CaptionStatus == GubbTestCaptionStatus.Exact,
            $"The current caption for '{id}' was not available.");
        return state.Caption!;
    }

    private static async Task<string> ReadLabelAsync(GubbTestWindow window, string id, CancellationToken token)
    {
        IReadOnlyList<GubbTestInspectionElement> elements = await window.InspectAsync(cancellationToken: token);
        GubbTestInspectionElement label = Unique(elements,
            element => element.Id == id && element.Kind == "Label" && element.Visible,
            $"visible Label '{id}'");
        if (label.CaptionStatus != GubbTestCaptionStatus.Exact || label.Caption is null)
        {
            throw new InvalidOperationException($"The current text for visible Label '{id}' was not available.");
        }
        return label.Caption;
    }

    private static GubbTestInspectionElement FindById(IEnumerable<GubbTestInspectionElement> elements, string id) =>
        Unique(elements, element => element.Id == id && element.Visible, $"visible element '{id}'");

    private static GubbTestInspectionElement FindFollowingTextBox(
        IReadOnlyList<GubbTestInspectionElement> elements, string labelCaption)
    {
        GubbTestInspectionElement label = Unique(elements,
            element => element.Visible && element.Kind == "Label" && element.Caption == labelCaption,
            $"visible '{labelCaption}' label");
        return elements.Where(element => element.ParentIdentity == label.ParentIdentity)
            .SkipWhile(element => element.Identity != label.Identity || element.Attachment != label.Attachment)
            .Skip(1)
            .TakeWhile(element => element.Kind != "Label")
            .Single(element => element.Visible && element.Kind == "TextBox");
    }

    private static GubbTestInspectionElement Unique(IEnumerable<GubbTestInspectionElement> elements,
        Func<GubbTestInspectionElement, bool> predicate, string description)
    {
        GubbTestInspectionElement[] matches = elements.Where(predicate).ToArray();
        if (matches.Length != 1)
            throw new InvalidOperationException($"Expected one {description}; found {matches.Length}.");
        return matches[0];
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
