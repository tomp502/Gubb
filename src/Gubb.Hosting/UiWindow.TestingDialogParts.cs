using Gubb.Controls;
using Gubb.Layout;

namespace Gubb.Hosting;

internal sealed record TestingDialogPartLookup(string Status, Control? Control = null, bool? Selected = null,
    string? Identity = null, string? Detail = null, string? ActionId = null);

internal readonly record struct TestingFileRowLookup(string Status, Button? Control = null, bool? Selected = null,
    string? Identity = null, string? Detail = null);

public sealed partial class UiWindow
{
    private Button[] _testingMessageActionButtons = [];
    private IReadOnlyList<UiPromptAction> _testingMessageActions = Array.Empty<UiPromptAction>();

    internal void SetTestingMessageActions(Button[] buttons, IReadOnlyList<UiPromptAction> actions)
    {
        ArgumentNullException.ThrowIfNull(buttons);
        ArgumentNullException.ThrowIfNull(actions);
        if (buttons.Length != actions.Count) throw new ArgumentException("Each message action button needs one action.", nameof(actions));
        _testingMessageActionButtons = buttons;
        _testingMessageActions = actions;
    }

    internal TestingDialogPartLookup ResolveTestingDialogPart(UiWindow child, long expectedOwnerModalRevision,
        string part, string? label, string? expectedIdentity = null)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(child);
        if (string.IsNullOrEmpty(part)) return new("error", Detail: "A generated dialog part is required.");
        if (!ReferenceEquals(child.Owner, this))
            return new("wrong-owner", Detail: "The requested dialog child does not belong to this owner.");
        if (!TryGetOwnerModalTestingChild(out UiWindow liveChild, out OwnerModalTestingRole role, out long revision))
            return new("stale", Detail: "There is no current live owner-modal testing target.");
        if (!ReferenceEquals(liveChild, child) || revision != expectedOwnerModalRevision ||
            child.State != UiWindowState.Open || child._context.IsRetained)
            return new("stale", Detail: "The child or its owner-modal reservation changed after observation.");
        if (child._geometry is null || child._coordinator is null || !child._coordinator.HasCompletedObservationLayout)
            return new("not-ready", Detail: "The owned dialog has no committed control layout yet.");

        if (role == OwnerModalTestingRole.FilePicker)
        {
            if (_filePickerRequest is not { Started: true, IsTerminal: false, Browser: { } browser, Child: { } requestChild } request ||
                !ReferenceEquals(requestChild, child) || !browser.IsCurrentFor(child))
                return new("error", Detail: "The file picker is no longer the current owner-modal request.");

            if (part == "FileName")
            {
                if (label is not null) return new("error", Detail: "FileName does not accept a label.");
                Control control = browser.FileNameControl;
                if (!IsTestingDialogPartVisible(child, control)) return new("not-ready", Detail: "The file-name field has no visible committed placement.");
                return CompleteTestingDialogPart(expectedOwnerModalRevision,
                    $"n:{control.AttachmentVersion:X}", control, expectedIdentity);
            }
            if (part == "FilePickerLocation")
            {
                if (label is not null) return new("error", Detail: "FilePickerLocation does not accept a label.");
                Control control = browser.LocationControl;
                if (!IsTestingDialogPartFullyVisible(child, control)) return new("not-ready", Detail: "The file-picker location field has no fully visible committed placement.");
                return CompleteTestingDialogPart(expectedOwnerModalRevision,
                    $"l:{control.AttachmentVersion:X}", control, expectedIdentity);
            }
            if (part == "FileRow")
            {
                if (string.IsNullOrEmpty(label)) return new("error", Detail: "FileRow requires an exact visible label.");
                TestingFileRowLookup row = browser.ResolveTestingFileRow(label,
                    control => IsTestingDialogPartFullyVisible(child, control));
                if (row.Status != "ok" || row.Control is null)
                    return new(row.Status, Detail: row.Detail ?? (row.Status == "ambiguous"
                        ? "More than one current file row has the exact label." : "No current visible file row matches the exact label."));
                TestingDialogPartLookup result = CompleteTestingDialogPart(expectedOwnerModalRevision,
                    "r:" + row.Identity, row.Control, expectedIdentity, row.Selected);
                return result;
            }
            if (part == "ButtonLabel")
                return ResolveTestingDialogButton(child, expectedOwnerModalRevision, browser.TestingButtons,
                    label, expectedIdentity, "picker");
            if (part == "PickerOverwriteAction")
            {
                if (request.Options.Mode != UiFilePickerMode.SaveAs)
                    return new("unsupported", Detail: "Overwrite actions exist only for a Save As picker.");
                if (label is not ("Cancel" or "Replace"))
                    return new("missing", Detail: "The overwrite action must be exactly Cancel or Replace.");
                if (!child.TryResolveFilePickerOverwriteAction(label, expectedIdentity: null,
                        out Button? action, out string? promptIdentity) || action is null || promptIdentity is null)
                    return new("not-ready", Detail: "There is no current visible file-picker overwrite action with that identity.");
                return CompleteTestingDialogPart(expectedOwnerModalRevision,
                    $"p:{promptIdentity}", action, expectedIdentity);
            }
            return new("unsupported", Detail: $"Generated part '{part}' is not supported for a file picker.");
        }

        if (role is OwnerModalTestingRole.MessageDialog or OwnerModalTestingRole.MessageBox)
        {
            if (part != "ButtonLabel")
                return new("unsupported", Detail: $"Generated part '{part}' is not supported for a message dialog.");
            if (string.IsNullOrEmpty(label)) return new("error", Detail: "ButtonLabel requires an exact visible label.");
            int actionIndex = -1;
            int actionMatches = 0;
            for (int index = 0; index < child._testingMessageActions.Count; index++)
            {
                UiPromptAction action = child._testingMessageActions[index];
                Button button = child._testingMessageActionButtons[index];
                if (!string.Equals(action.Label, label, StringComparison.Ordinal) ||
                    !string.Equals(button.Caption, action.Label, StringComparison.Ordinal) ||
                    !IsTestingDialogPartVisible(child, button)) continue;
                actionIndex = index;
                actionMatches++;
            }
            if (actionMatches == 0) return new("missing", Detail: "No visible message action has the exact label.");
            if (actionMatches > 1) return new("ambiguous", Detail: "More than one visible message action has the exact label.");
            Button actionButton = child._testingMessageActionButtons[actionIndex];
            return CompleteTestingDialogPart(expectedOwnerModalRevision,
                $"m:{actionIndex:X}:{actionButton.AttachmentVersion:X}", actionButton, expectedIdentity);
        }

        return new("unsupported", Detail: "The current owned dialog role does not expose generated controls.");
    }

    private TestingDialogPartLookup ResolveTestingDialogButton(UiWindow child, long revision,
        IReadOnlyList<Button> buttons, string? label, string? expectedIdentity, string identityPrefix)
    {
        if (string.IsNullOrEmpty(label)) return new("error", Detail: "ButtonLabel requires an exact visible label.");
        Button? match = null;
        int matchIndex = -1;
        int matches = 0;
        for (int index = 0; index < buttons.Count; index++)
        {
            Button button = buttons[index];
            if (!string.Equals(button.Caption, label, StringComparison.Ordinal) ||
                !IsTestingDialogPartVisible(child, button)) continue;
            match = button;
            matchIndex = index;
            matches++;
        }
        if (matches == 0) return new("missing", Detail: "No visible generated button has the exact label.");
        if (matches > 1) return new("ambiguous", Detail: "More than one visible generated button has the exact label.");
        return CompleteTestingDialogPart(revision,
            $"{identityPrefix}:{matchIndex:X}:{match!.AttachmentVersion:X}", match, expectedIdentity);
    }

    private TestingDialogPartLookup CompleteTestingDialogPart(long revision, string partIdentity,
        Control control, string? expectedIdentity, bool? selected = null)
    {
        string identity = $"{revision:X}:{partIdentity}";
        if (expectedIdentity is not null && !string.Equals(expectedIdentity, identity, StringComparison.Ordinal))
            return new("stale", Detail: "The generated control or its listing changed after observation.");
        return new("ok", control, selected, identity);
    }

    private static bool IsTestingDialogPartVisible(UiWindow child, Control control)
    {
        if (control.IsDisposed || !control.IsAttached || !IsVisibleForTesting(control) ||
            child._geometry is not { } geometry || child._coordinator is not { } coordinator ||
            !coordinator.TryGetDisplayPlacement(control, out LogicalBounds bounds, out LogicalBounds clip,
                completedLayoutOnly: true, requireEnabled: false)) return false;
        LogicalBounds visible = bounds.Intersect(clip).Intersect(geometry.Public.ContentBounds);
        return visible.Width > 0 && visible.Height > 0;
    }

    private static bool IsTestingDialogPartFullyVisible(UiWindow child, Control control)
    {
        if (!IsTestingDialogPartVisible(child, control) || child._geometry is not { } geometry ||
            child._coordinator is not { } coordinator ||
            !coordinator.TryGetDisplayPlacement(control, out LogicalBounds bounds, out LogicalBounds clip,
                completedLayoutOnly: true, requireEnabled: false)) return false;
        return bounds.Intersect(clip).Intersect(geometry.Public.ContentBounds) == bounds;
    }
}
