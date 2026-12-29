using Gubb.UiPilot;

internal static class ContactsCase
{
    internal static async Task RunAppearanceAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestListBox contacts = window.ListBox("contacts");
        GubbTestElement appearance = window.ById("appearance");

        await appearance.ClickAsync(token);
        await window.PressAsync(GubbTestKey.Tab, token);
        await window.PressAsync(GubbTestKey.Home, token);
        await window.PressAsync(GubbTestKey.Down, token);
        await window.PressAsync(GubbTestKey.Space, token);
        GubbTestListBoxState selectedState = await contacts.ReadStateAsync(token);
        if (!selectedState.SelectedIndexes.SequenceEqual([1]))
            throw new InvalidOperationException($"Keyboard navigation did not select the second contact: {selectedState}.");
        GubbTestListBoxRow compactRow = await contacts.ReadRowAsync(1, "email", token);
        if (!compactRow.Selected || !compactRow.Checked || !compactRow.Focused)
            throw new InvalidOperationException($"The second duplicate did not retain selected ListBox focus and check state: {compactRow}.");

        await window.PressAsync(GubbTestKey.F6, token);
        GubbTestListBoxRow expandedRow = await contacts.ReadRowAsync(1, "email", token);
        if ((expandedRow.Left, expandedRow.Top, expandedRow.Width, expandedRow.Height) ==
            (compactRow.Left, compactRow.Top, compactRow.Width, compactRow.Height) ||
            !expandedRow.Selected || !expandedRow.Checked || !expandedRow.Focused || expandedRow.Identity != compactRow.Identity)
        {
            throw new InvalidOperationException($"F6 did not change the selected duplicate's layout while retaining its state: before={compactRow}; after={expandedRow}.");
        }

        await window.PressAsync(GubbTestKey.F6, token);
        GubbTestListBoxRow restoredRow = await contacts.ReadRowAsync(1, "email", token);
        if ((restoredRow.Left, restoredRow.Top, restoredRow.Width, restoredRow.Height) !=
            (compactRow.Left, compactRow.Top, compactRow.Width, compactRow.Height) ||
            !restoredRow.Selected || !restoredRow.Checked || !restoredRow.Focused || restoredRow.Identity != compactRow.Identity)
        {
            throw new InvalidOperationException($"The second F6 did not restore the selected duplicate's layout and state: before={compactRow}; after={restoredRow}.");
        }

        GubbTestListBoxRow selectedRow = restoredRow;

        string originalEmail = "alex.second@example.test";
        await window.PressAsync(GubbTestKey.Tab, token);
        GubbTestElement edit = window.ById("edit");
        await edit.ExpectFocusedAsync(token);
        GubbTestDialog dialog;
        if (OperatingSystem.IsLinux())
        {
            dialog = await window.ClickAndWaitForDialogAsync(
                "edit", GubbTestDialogRole.UiForm, "Edit contact", token);
        }
        else
        {
            await window.PressAsync(GubbTestKey.Enter, token);
            dialog = await window.WaitForDialogAsync(GubbTestDialogRole.UiForm, "Edit contact", token);
        }

        GubbTestElement email = dialog.ById("email");
        await email.ClickAsync(token);
        await dialog.PressAsync(GubbTestKey.End, token);
        await dialog.PressAsync(GubbTestKey.Backspace, token);
        await dialog.PressChordAsync(GubbTestChord.ShiftHome, token);
        GubbTestTextState selectedDraft = await email.ReadTextStateAsync(token);
        if (selectedDraft.Text != "alex.second@example.tes" || selectedDraft.SelectionStart != 0 ||
            selectedDraft.SelectionLength != selectedDraft.Text.Length || selectedDraft.CaretIndex != 0)
        {
            throw new InvalidOperationException($"The dirty email draft did not retain its selected text and caret: {selectedDraft}.");
        }

        await dialog.PressAsync(GubbTestKey.F6, token);
        GubbTestTextState toggledDraft = await email.ReadTextStateAsync(token);
        GubbTestListBoxRow modalChangedOwnerRow = await contacts.ReadRowAsync(1, "email", token);
        await email.ExpectFocusedAsync(token);
        bool ownerLayoutChanged =
            (modalChangedOwnerRow.Left, modalChangedOwnerRow.Top, modalChangedOwnerRow.Width, modalChangedOwnerRow.Height) !=
            (compactRow.Left, compactRow.Top, compactRow.Width, compactRow.Height);
        bool ownerSelectionRetained = modalChangedOwnerRow.Identity == selectedRow.Identity &&
            modalChangedOwnerRow.LabelText == originalEmail;
        if (toggledDraft != selectedDraft || !ownerSelectionRetained || !ownerLayoutChanged)
        {
            throw new InvalidOperationException(
                $"F6 did not change the owner layout or preserve the dirty editor: owner={modalChangedOwnerRow}; before={selectedDraft}; after={toggledDraft}.");
        }

        await dialog.PressAsync(GubbTestKey.F6, token);
        GubbTestTextState restoredDraft = await email.ReadTextStateAsync(token);
        GubbTestListBoxRow modalRestoredOwnerRow = await contacts.ReadRowAsync(1, "email", token);
        await email.ExpectFocusedAsync(token);
        bool ownerLayoutRestored =
            (modalRestoredOwnerRow.Left, modalRestoredOwnerRow.Top, modalRestoredOwnerRow.Width, modalRestoredOwnerRow.Height) ==
            (compactRow.Left, compactRow.Top, compactRow.Width, compactRow.Height);
        if (restoredDraft != selectedDraft || !ownerLayoutRestored)
        {
            throw new InvalidOperationException(
                $"The second F6 did not restore the owner layout or preserve the dirty editor: owner={modalRestoredOwnerRow}; before={selectedDraft}; after={restoredDraft}.");
        }

        await dialog.PressAsync(GubbTestKey.Escape, token);
        await dialog.WaitForRetirementAsync(token);
        await edit.ExpectFocusedAsync(token);
        GubbTestListBoxRow retained = await contacts.ReadRowAsync(1, "email", token);
        if (retained.LabelText != originalEmail || retained.Identity != selectedRow.Identity || !retained.Selected)
            throw new InvalidOperationException($"Escape did not retain the original selected contact: {retained}.");
        Console.WriteLine("PASS F6 changes and restores compact layout, preserving a selected dirty contact draft until Escape.");
    }

    internal static async Task RunAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestListBox contacts = window.ListBox("contacts");

        await StepAsync("select the second duplicate contact by its email field", async () =>
        {
            GubbTestListBoxState initial = await contacts.ReadStateAsync(token);
            Require(initial.Count == 13 && initial.SelectedIndexes.SequenceEqual([0]),
                $"Unexpected initial ListBox state: {initial}.");
            GubbTestListBoxRow first = await contacts.ReadRowAsync(0, "email", token);
            GubbTestListBoxRow second = await contacts.ReadRowAsync(1, "email", token);
            Require(first.Identity != second.Identity, "Duplicate captions did not have distinct row identities.");
            Require(first.Selected, "The first seeded contact was not selected on launch.");
            await ExpectScopedTextAsync(window, "name", "Alex Morgan", token);
            await ExpectScopedTextAsync(window, "email", "alex.morgan@example.test", token);
            await ExpectScopedTextAsync(window, "telephone", "020 5550 0101", token);
            await ExpectScopedTextAsync(window, "note", "Discussed the renewal date and next steps.", token);
            GubbTestListBoxRowLocator secondHit = await contacts.RowAsync(1, "email", token);
            await contacts.ClickAsync(secondHit, token);
            GubbTestListBoxRow selected = await contacts.ReadRowAsync(1, "email", token);
            Require(selected.Selected && selected.Focused, $"Second duplicate was not selected and focused: {selected}.");
            await ExpectScopedTextAsync(window, "name", "Alex Morgan", token);
            await ExpectScopedTextAsync(window, "email", "alex.second@example.test", token);
            await ExpectScopedTextAsync(window, "telephone", "020 5550 0102", token);
            string[] rowOrder = await ReadRowFieldOrderAsync(contacts, 1, token);
            string[] detailsOrder = await ReadDetailsFieldOrderAsync(window, token);
            Require(rowOrder.SequenceEqual(detailsOrder),
                $"The row and selected details use different template field orders: row={string.Join(", ", rowOrder)}; details={string.Join(", ", detailsOrder)}.");
            Console.WriteLine($"INFO shared template field order={string.Join(", ", rowOrder)}");
            Console.WriteLine($"INFO second-row identity={selected.Identity}; visible-label-bounds={selected.Left},{selected.Top},{selected.Width},{selected.Height}");
        });

        await StepAsync("ListBox arrows, pages and check state", async () =>
        {
            await window.PressAsync(GubbTestKey.Space, token);
            Require((await contacts.ReadRowAsync(1, "name", token)).Checked, "Space did not check the selected contact.");
            await window.PressAsync(GubbTestKey.Down, token);
            Require((await contacts.ReadStateAsync(token)).SelectedIndexes.SequenceEqual([2]), "Down did not select occurrence 2.");
            await window.PressAsync(GubbTestKey.Up, token);
            Require((await contacts.ReadStateAsync(token)).SelectedIndexes.SequenceEqual([1]), "Up did not restore occurrence 1.");
            await window.PressAsync(GubbTestKey.PageDown, token);
            int pageDownIndex = (await contacts.ReadStateAsync(token)).SelectedIndexes.Single();
            Require(pageDownIndex > 1, $"PageDown did not advance selection: {pageDownIndex}.");
            await window.PressAsync(GubbTestKey.PageUp, token);
            Require((await contacts.ReadStateAsync(token)).SelectedIndexes.Single() < pageDownIndex,
                "PageUp did not move selection back towards the start.");
            GubbTestListBoxRowLocator second = await contacts.RowAsync(1, "email", token);
            await contacts.ClickAsync(second, token);
            Require((await contacts.ReadRowAsync(1, "name", token)).Checked, "The selected row lost its check state.");
        });

        await StepAsync("Edit Cancel leaves the selected contact unchanged", async () =>
        {
            GubbTestListBoxRow before = await contacts.ReadRowAsync(1, "name", token);
            await window.PressAsync(GubbTestKey.Tab, token);
            await window.ById("edit").ExpectFocusedAsync(token);
            await window.PressAsync(GubbTestKey.Enter, token);
            GubbTestDialog dialog = await window.WaitForDialogAsync(GubbTestDialogRole.UiForm, "Edit contact", token);
            await ReplaceAsync(dialog, "name", "Cancelled Morgan", token);
            await ReplaceAsync(dialog, "email", "cancelled@example.test", token);
            await ReplaceAsync(dialog, "telephone", "12345", token);
            await TypedTextBoxObservation.RequireAsync(dialog.ById("telephone"), "12345", token);
            await dialog.PressAsync(GubbTestKey.Escape, token);
            await dialog.WaitForRetirementAsync(token);
            await ExpectScopedTextAsync(window, "email", "alex.second@example.test", token);
            Require((await contacts.ReadRowAsync(1, "name", token)).LabelText == before.LabelText,
                "Cancel changed the row's displayed name.");
            Require((await contacts.ReadRowAsync(1, "email", token)).LabelText == "alex.second@example.test",
                "Cancel changed the row's displayed email.");
        });

        await StepAsync("Edit Save updates both compiled card copies", async () =>
        {
            GubbTestListBoxRow before = await contacts.ReadRowAsync(1, "name", token);
            await window.ById("edit").ExpectFocusedAsync(token);
            await window.PressAsync(GubbTestKey.Enter, token);
            GubbTestDialog dialog = await window.WaitForDialogAsync(GubbTestDialogRole.UiForm, "Edit contact", token);
            await TypedTextBoxObservation.RequireAsync(dialog.ById("name"), "Alex Morgan", token);
            await TypedTextBoxObservation.RequireAsync(dialog.ById("email"), "alex.second@example.test", token);
            await TypedTextBoxObservation.RequireAsync(dialog.ById("telephone"), "020 5550 0102", token);
            await ReplaceAsync(dialog, "name", "Zoe Morgan", token);
            await ReplaceAsync(dialog, "email", "zoe.morgan@example.test", token);
            await dialog.PressAsync(GubbTestKey.Enter, token);
            await dialog.WaitForRetirementAsync(token);
            await ExpectScopedTextAsync(window, "name", "Zoe Morgan", token);
            await ExpectScopedTextAsync(window, "email", "zoe.morgan@example.test", token);
            GubbTestListBoxRow after = await contacts.ReadRowAsync(1, "name", token);
            Require(after.LabelText == "Zoe Morgan" && after.Identity == before.Identity,
                "The row's compiled card copy did not update after Save.");
            Require((await contacts.ReadRowAsync(0, "name", token)).LabelText == "Alex Morgan",
                "Editing the second duplicate changed the first contact.");
            Require((await contacts.ReadRowAsync(1, "name", token)).Checked,
                "Editing the model lost the selected row check state.");
        });

        await StepAsync("Move retains the selected row identity and check", async () =>
        {
            GubbTestListBoxRow before = await contacts.ReadRowAsync(1, "name", token);
            await window.ById("move").ClickAsync(token);
            GubbTestListBoxState state = await contacts.ReadStateAsync(token);
            Require(state.Count == 13 && state.SelectedIndexes.SequenceEqual([12]), $"Move state was {state}.");
            GubbTestListBoxRow moved = await contacts.ReadRowAsync(12, "name", token);
            Require(moved.Identity == before.Identity && moved.Selected && moved.Checked,
                $"Move did not retain occurrence identity, selection and check: before={before}; after={moved}.");
            await ClickVisibleNameRowAsync(contacts, token);
            await window.PressAsync(GubbTestKey.End, token);
            GubbTestListBoxRow after = await contacts.ReadRowAsync(12, "name", token);
            Require(after.Identity == before.Identity && after.Selected && after.Checked,
                $"Move did not retain occurrence identity, selection and check: before={before}; after={after}.");
            GubbTestListBoxRowLocator endRow = await contacts.RowAsync(12, "name", token);
            await contacts.ClickAsync(endRow, token);
            await window.PressAsync(GubbTestKey.Home, token);
            await window.PressAsync(GubbTestKey.Z, token);
            Require((await contacts.ReadStateAsync(token)).SelectedIndexes.SequenceEqual([12]),
                "Z type-ahead did not find the renamed Zoe row.");
            await ExpectScopedTextAsync(window, "name", "Zoe Morgan", token);
        });

        await StepAsync("narrow resize keeps a visible clickable card Label", async () =>
        {
            GubbTestWindowGeometry before = await window.ReadGeometryAsync(token);
            GubbTestWindowGeometry after = await window.ResizeRightEdgeAsync(before.ContentWidth - 140, token);
            Require(after.Id == before.Id && after.Handle == before.Handle && after.ContentWidth < before.ContentWidth &&
                after.Revision > before.Revision, $"Resize did not publish fresh geometry: before={before}; after={after}.");
            IReadOnlyList<GubbTestInspectionElement> details = await window.InspectAsync("selected-contact", token);
            GubbTestInspectionElement detailsName = details.Single(element => element.Id == "name");
            GubbTestInspectionElement detailsEmail = details.Single(element => element.Id == "email");
            RequireFullyVisibleDetailsLabel(detailsName, "Zoe Morgan", after);
            RequireFullyVisibleDetailsLabel(detailsEmail, "zoe.morgan@example.test", after);
            GubbTestListBoxRow row = await contacts.ReadRowAsync(12, "email", token);
            Require(row.Visible && row.Width is > 0 && row.Height is > 0,
                $"The email Label has no visible clipped area after resize: {row}.");
            GubbTestListBoxRowLocator hit = await contacts.RowAsync(12, "email", token);
            await contacts.ClickAsync(hit, token);
            Require((await contacts.ReadStateAsync(token)).SelectedIndexes.SequenceEqual([12]),
                "The visible clipped Label hit did not select its occurrence.");
            await window.PressAsync(GubbTestKey.Home, token);
            GubbTestListBoxRow first = await contacts.ReadRowAsync(0, "name", token);
            Require(first.Visible && first.HitX is not null && first.HitY is not null,
                $"Home did not reveal a clickable first row before removal: {first}.");
        });

        static void RequireFullyVisibleDetailsLabel(GubbTestInspectionElement label, string expectedCaption,
            GubbTestWindowGeometry geometry)
        {
            Require(label.Kind == "Label" && label.Visible && label.Caption == expectedCaption &&
                label.Bounds is { Width: > 0, Height: > 0 } && label.ClippedBounds == label.Bounds,
                $"The selected-contact {label.Id} Label was clipped or changed after resize: {label}; geometry={geometry}.");
        }

        await StepAsync("Remove through empty and Add one contact back", async () =>
        {
            GubbTestListBoxState state = await contacts.ReadStateAsync(token);
            while (state.Count > 0)
            {
                int previousCount = state.Count;
                GubbTestListBoxRowLocator first = await contacts.RowAsync(0, "name", token);
                await contacts.ClickAsync(first, token);
                await window.ById("remove").ClickAsync(token);
                state = await contacts.ReadStateAsync(token);
                Require(state.Count == previousCount - 1,
                    $"Remove did not decrease the source collection exactly once: {previousCount} -> {state.Count}.");
                Require(state.SelectedIndexes.Count == 0,
                    $"Selection after Remove was {state}.");
            }
            Require(state.SelectedIndexes.Count == 0, $"Empty ListBox retained selection: {state}.");
            Require(await window.ReadScopedLabelAsync("selected-contact", "name", token) is null,
                "The details card remained mounted after removing the last contact.");
            await window.ById("edit").ExpectStateAsync(new GubbTestControlStateExpectation(Enabled: false), token);
            await window.ById("add").ClickAsync(token);
            state = await contacts.ReadStateAsync(token);
            Require(state.Count == 1, $"Add did not repopulate the empty ListBox: {state}.");
            GubbTestListBoxRowLocator row = await contacts.RowAsync(0, "name", token);
            await contacts.ClickAsync(row, token);
            await ExpectScopedTextAsync(window, "name", "New contact 1", token);
        });

        static async Task ReplaceAsync(GubbTestDialog dialog, string id, string value, CancellationToken token)
        {
            GubbTestElement field = dialog.ById(id);
            await field.ClickAsync(token);
            await dialog.Window.PressChordAsync(GubbTestChord.ControlA, token);
            await field.TypeTextAsync(value, token);
        }

        static async Task ClickVisibleNameRowAsync(GubbTestListBox contacts, CancellationToken token)
        {
            GubbTestListBoxState state = await contacts.ReadStateAsync(token);
            for (int index = 0; index < state.Count; index++)
            {
                GubbTestListBoxRow row = await contacts.ReadRowAsync(index, "name", token);
                if (!row.Visible || row.HitX is null || row.HitY is null) continue;

                GubbTestListBoxRowLocator locator = await contacts.RowAsync(index, "name", token);
                await contacts.ClickAsync(locator, token);
                return;
            }

            throw new InvalidOperationException("No visible clickable name Label was available to focus the ListBox.");
        }

        static async Task ExpectScopedTextAsync(GubbTestWindow window, string id, string text, CancellationToken token)
        {
            GubbTestScopedLabelState? label = await window.ReadScopedLabelAsync("selected-contact", id, token);
            Require(label is { Visible: true } && label.Text == text, $"Expected scoped Label '{id}'='{text}', observed {label}.");
        }

        static async Task<string[]> ReadRowFieldOrderAsync(GubbTestListBox contacts, int index, CancellationToken token)
        {
            var fields = new List<(string Id, double Top)>();
            foreach (string id in new[] { "name", "email", "telephone" })
            {
                GubbTestListBoxRow row = await contacts.ReadRowAsync(index, id, token);
                Require(row.Top is double top && row.Height is > 0, $"Row field '{id}' has no visible vertical position: {row}.");
                fields.Add((id, row.Top!.Value));
            }
            return fields.OrderBy(field => field.Top).Select(field => field.Id).ToArray();
        }

        static async Task<string[]> ReadDetailsFieldOrderAsync(GubbTestWindow window, CancellationToken token)
        {
            var fields = new List<(string Id, double Top)>();
            foreach (string id in new[] { "name", "email", "telephone" })
            {
                GubbTestScopedLabelState? label = await window.ReadScopedLabelAsync("selected-contact", id, token);
                Require(label is { Visible: true, Top: not null, Height: > 0 }, $"Details field '{id}' has no visible vertical position: {label}.");
                fields.Add((id, label!.Top!.Value));
            }
            return fields.OrderBy(field => field.Top).Select(field => field.Id).ToArray();
        }

        static void Require(bool condition, string detail)
        {
            if (!condition) throw new InvalidOperationException(detail);
        }

        static async Task StepAsync(string name, Func<Task> action)
        {
            try
            {
                await action();
                Console.WriteLine($"PASS {name}");
            }
            catch (Exception error)
            {
                throw new InvalidOperationException($"{name} failed: {error.Message}", error);
            }
        }
    }
}
