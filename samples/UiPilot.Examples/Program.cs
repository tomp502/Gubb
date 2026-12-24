using System.Text.Json;
using Gubb.UiPilot;

if (args.Length != 2)
{
    Console.Error.WriteLine("Usage: Gubb.UiPilot.Examples <Contacts.exe> <SearchField.Consumer.exe>");
    return 2;
}

try
{
    GubbTestReceipt contacts = await GubbTest.RunAsync(args[0], RunContactsAsync);
    WriteReceipt(contacts);

    GubbTestReceipt components = await GubbTest.RunAsync(args[1], RunComponentLayoutAsync,
        new GubbTestOptions { Arguments = ["--component-layout"] });
    WriteReceipt(components);
    return 0;
}
catch (Exception error)
{
    GubbTestReceipt? receipt = GubbTest.GetReceipt(error);
    if (receipt is not null) WriteReceipt(receipt);
    else Console.Error.WriteLine(JsonSerializer.Serialize(new { Outcome = "failed", Error = error.Message }));
    return 1;
}

static async Task RunContactsAsync(GubbTestApp app, CancellationToken token)
{
    GubbTestWindow window = app.MainWindow;
    GubbTestListBox contacts = window.ListBox("contacts");
    GubbTestListBoxState initial = await contacts.ReadStateAsync(token);
    Require(initial.Count >= 2, $"Contacts has only {initial.Count} rows.");

    GubbTestListBoxRow firstName = await contacts.ReadRowAsync(0, "name", token);
    GubbTestListBoxRow firstEmail = await contacts.ReadRowAsync(0, "email", token);
    GubbTestListBoxRow secondName = await contacts.ReadRowAsync(1, "name", token);
    GubbTestListBoxRow secondEmail = await contacts.ReadRowAsync(1, "email", token);
    Require(firstName.LabelText == "Alex Morgan" && secondName.LabelText == firstName.LabelText &&
        firstName.Identity == firstEmail.Identity && secondName.Identity == secondEmail.Identity &&
        firstName.Identity != secondName.Identity && firstEmail.LabelText != secondEmail.LabelText &&
        secondEmail.LabelText == "alex.second@example.test",
        $"The first two rows were not distinct Alex Morgan occurrences: first={firstName}/{firstEmail}; second={secondName}/{secondEmail}.");

    GubbTestListBoxRowLocator secondRow = await contacts.RowAsync(1, "email", token);
    await contacts.ClickAsync(secondRow, token);
    GubbTestListBoxRow selected = await contacts.ReadRowAsync(1, "email", token);
    Require(selected.Identity == secondName.Identity && selected.Selected && selected.Focused,
        $"Clicking the second Alex did not retain its selected, focused occurrence: {selected}.");
    Require((await contacts.ReadRowAsync(0, "email", token)).LabelText == firstEmail.LabelText &&
        selected.LabelText == secondEmail.LabelText,
        "Selecting the second Alex changed either duplicate email.");
    await RequireScopedTextAsync(window, "name", "Alex Morgan", token);
    await RequireScopedTextAsync(window, "email", "alex.second@example.test", token);

    await window.PressAsync(GubbTestKey.Space, token);
    GubbTestListBoxRow checkedAlex = await contacts.ReadRowAsync(1, "email", token);
    Require(checkedAlex.Identity == secondName.Identity && checkedAlex.Selected && checkedAlex.Checked,
        $"Space did not check the selected second Alex: {checkedAlex}.");

    await window.ById("move").ClickAsync(token);
    GubbTestListBoxState movedState = await contacts.ReadStateAsync(token);
    int lastIndex = movedState.Count - 1;
    GubbTestListBoxRow movedAlex = await contacts.ReadRowAsync(lastIndex, "email", token);
    Require(movedState.Count == initial.Count && movedState.SelectedIndexes.SequenceEqual([lastIndex]) &&
        movedAlex.Identity == secondName.Identity && movedAlex.Selected && movedAlex.Checked &&
        movedAlex.LabelText == secondEmail.LabelText,
        $"Move did not retain the selected checked Alex at the actual last index: state={movedState}; row={movedAlex}.");
}

static async Task RunComponentLayoutAsync(GubbTestApp app, CancellationToken token)
{
    GubbTestWindow window = app.MainWindow;
    IReadOnlyList<GubbTestInspectionElement> heading = await window.InspectAsync("heading", token);
    GubbTestInspectionElement headingLabel = heading.Single();
    Require(headingLabel.CaptionStatus == GubbTestCaptionStatus.Exact && headingLabel.Caption == "Work item",
        $"The component form heading was not Work item: {headingLabel.Caption ?? "unavailable"}.");

    GubbTestWindowGeometry before = await window.ReadGeometryAsync(token);
    Require(before.ContentWidth > 650,
        $"The component form did not start above its 650-unit layout breakpoint ({before.ContentWidth:0.##}).");
    IReadOnlyList<GubbTestInspectionElement> wideLayout = await window.InspectAsync("sample-grid", token);
    GubbTestInspectionElement wideSettings = wideLayout.Single(element => element.Id == "settings");
    GubbTestInspectionElement wideDetails = wideLayout.Single(element => element.Id == "details");
    GubbTestBounds wideSettingsBounds = wideSettings.Bounds
        ?? throw new InvalidDataException("The wide settings column has no committed bounds.");
    GubbTestBounds wideDetailsBounds = wideDetails.Bounds
        ?? throw new InvalidDataException("The wide details column has no committed bounds.");
    Require(wideSettingsBounds.Width > 0 && wideSettingsBounds.Height > 0 &&
        wideDetailsBounds.Width > 0 && wideDetailsBounds.Height > 0 &&
        wideDetailsBounds.Left > wideSettingsBounds.Left &&
        Math.Abs(wideDetailsBounds.Top - wideSettingsBounds.Top) <= 1,
        $"The wide component columns were not side by side: settings={wideSettingsBounds}; details={wideDetailsBounds}; width={before.ContentWidth:0.##}.");

    GubbTestControlState enabledBefore = await window.ById("rating").ReadStateAsync(token);
    Require(enabledBefore.Status == GubbTestControlStateStatus.Present && enabledBefore.Enabled == true,
        $"The Work item Rating is not present and enabled: {enabledBefore}.");
    GubbTestControlState disabledBefore = await window.ById("rating-disabled").ReadStateAsync(token);
    GubbTestControlDetails rating = await window.ById("rating").ReadDetailsAsync(token);
    RequireInteger(rating, "Score", 3);
    RequireInteger(rating, "Maximum", 5);
    GubbTestControlDetails disabledRating = await window.ById("rating-disabled").ReadDetailsAsync(token);
    Require(disabledBefore.Status == GubbTestControlStateStatus.Present && disabledBefore.Enabled == false,
        $"The neighbouring Rating is not present and disabled: state={disabledBefore}.");
    RequireInteger(disabledRating, "Score", 0);
    RequireInteger(disabledRating, "Maximum", 7);

    double targetWidth = Math.Min(before.ContentWidth - 80, 600);
    GubbTestWindowGeometry resized = await window.ResizeRightEdgeAsync(targetWidth, token);
    Require(resized.Id == before.Id && resized.Handle == before.Handle &&
        resized.Revision > before.Revision && resized.ContentWidth < 650,
        $"Resize did not publish newer geometry for the same window: before={before}; after={resized}.");
    IReadOnlyList<GubbTestInspectionElement> narrowLayout = await window.InspectAsync("sample-grid", token);
    GubbTestInspectionElement narrowSettings = narrowLayout.Single(element => element.Id == "settings");
    GubbTestInspectionElement narrowDetails = narrowLayout.Single(element => element.Id == "details");
    GubbTestBounds narrowSettingsBounds = narrowSettings.Bounds
        ?? throw new InvalidDataException("The narrow settings column has no committed bounds.");
    GubbTestBounds narrowDetailsBounds = narrowDetails.Bounds
        ?? throw new InvalidDataException("The narrow details column has no committed bounds.");
    Require(narrowSettingsBounds.Width > 0 && narrowSettingsBounds.Height > 0 &&
        narrowDetailsBounds.Width > 0 && narrowDetailsBounds.Height > 0 &&
        Math.Abs(narrowDetailsBounds.Left - narrowSettingsBounds.Left) <= 1 &&
        narrowDetailsBounds.Top >= narrowSettingsBounds.Top + narrowSettingsBounds.Height,
        $"The narrow component columns did not stack: settings={narrowSettingsBounds}; details={narrowDetailsBounds}; width={resized.ContentWidth:0.##}.");

    GubbTestControlDetails currentRating = await rating.Target.ReadDetailsAsync(token);
    GubbTestControlDetailRegion starFive = currentRating.Regions.SingleOrDefault(region => region.Name == "star-5")
        ?? throw new InvalidDataException("The current Rating no longer exposes its star-5 region.");
    Require(starFive.ClippedBounds is { Width: > 0, Height: > 0 },
        "The star-5 action region is not visible after resize.");
    await rating.Target.ClickRegionAsync("star-5", token);

    GubbTestControlDetails selectedRating = await rating.Target.ReadDetailsAsync(token);
    RequireInteger(selectedRating, "Score", 5);
    RequireInteger(selectedRating, "Maximum", 5);
    GubbTestControlState disabledAfter = await window.ById("rating-disabled").ReadStateAsync(token);
    GubbTestControlDetails disabledAfterRating = await window.ById("rating-disabled").ReadDetailsAsync(token);
    GubbTestControlState enabledAfter = await window.ById("rating").ReadStateAsync(token);
    Require(enabledAfter.Identity == enabledBefore.Identity && enabledAfter.Enabled == true,
        $"Selecting star 5 replaced or disabled the Work item Rating: before={enabledBefore}; after={enabledAfter}.");
    Require(disabledAfter.Identity == disabledBefore.Identity && disabledAfter.Enabled == false,
        $"Selecting the enabled Rating replaced or enabled its disabled neighbour: before={disabledBefore}; after={disabledAfter}.");
    RequireInteger(disabledAfterRating, "Score", 0);
    RequireInteger(disabledAfterRating, "Maximum", 7);

    GubbTestWindowGeometry restored = await window.ResizeRightEdgeAsync(before.ContentWidth, token);
    Require(restored.Id == before.Id && restored.Handle == before.Handle && restored.Revision > resized.Revision &&
        restored.ContentWidth > 650,
        $"The component window did not return to its original wide layout before editing the address: {restored}.");

    IReadOnlyList<GubbTestInspectionElement> address = await window.InspectAsync("address-editor", token);
    GubbTestInspectionElement townLabel = address.Single(element => element.Kind == "Label" &&
        element.CaptionStatus == GubbTestCaptionStatus.Exact && element.Caption == "Town");
    GubbTestInspectionElement townField = address.Single(element => element.Kind == "TextBox" &&
        element.Identity == townLabel.AssociatedTargetIdentity &&
        element.Attachment == townLabel.AssociatedTargetAttachment);
    Require(townField.Visible && townField.Enabled && townField.ClippedBounds is { Width: > 0, Height: > 0 },
        "The Town label's associated TextBox is not a visible, enabled target.");
    GubbTestTarget town = window.Target(townField, townLabel, GubbTestTargetRelation.LabelTarget);

    GubbTestInspectionElement streetLabel = address.Single(element => element.Kind == "Label" &&
        element.CaptionStatus == GubbTestCaptionStatus.Exact && element.Caption == "Street");
    GubbTestInspectionElement streetField = address.Single(element => element.Kind == "TextBox" &&
        element.Identity == streetLabel.AssociatedTargetIdentity &&
        element.Attachment == streetLabel.AssociatedTargetAttachment);
    GubbTestTarget street = window.Target(streetField, streetLabel, GubbTestTargetRelation.LabelTarget);
    string? streetText = (await street.ReadTextStateAsync(token)).Text;

    await town.ClickAsync(token);
    await town.ExpectFocusedAsync(token);
    await window.PressChordAsync(GubbTestChord.ControlA, token);
    await town.TypeTextAsync("York", token);
    Require((await town.ReadTextStateAsync(token)).Text == "York", "The associated Town field did not retain York.");
    Require((await street.ReadTextStateAsync(token)).Text == streetText,
        "Editing Town changed the associated Street field.");
}

static async Task RequireScopedTextAsync(GubbTestWindow window, string labelId, string expected,
    CancellationToken token)
{
    GubbTestScopedLabelState? label = await window.ReadScopedLabelAsync("selected-contact", labelId, token);
    Require(label is { Visible: true } && label.Text == expected,
        $"Selected contact {labelId} was '{label?.Text ?? "unavailable"}', expected '{expected}'.");
}

static void RequireInteger(GubbTestControlDetails details, string name, int expected)
{
    GubbTestInspectionLookup<int> value = details.GetInteger(name);
    Require(value.Status == GubbTestInspectionLookupStatus.Available && value.Value == expected,
        $"Rating {name} was {value.Value?.ToString() ?? value.Status.ToString()}, expected {expected}.");
}

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidDataException(message);
}

static void WriteReceipt(GubbTestReceipt receipt) =>
    Console.WriteLine(JsonSerializer.Serialize(receipt, new JsonSerializerOptions { WriteIndented = true }));
