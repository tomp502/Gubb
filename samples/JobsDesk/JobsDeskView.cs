using System.Globalization;
using System.Text.Json;
using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Ui;

namespace Gubb.JobsDesk;

internal sealed class JobsDeskView(IReadOnlyList<QuoteDraft> drafts)
    : UiForm("Gubb.JobsDesk.jobs-desk.gubb", new UiWindowOptions("Jobs Desk", 800, 550))
{
    private static readonly IReadOnlyList<UiFilePickerFilter> QuoteFilters =
        Array.AsReadOnly([new UiFilePickerFilter("JSON quote", [".json"])]);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private DataGrid _grid = null!;
    private Label _status = null!;
    private JobsDeskModel _model = null!;
    private UiWindow? _window;

    protected override void OnLoad(UiWindow window)
    {
        _window = window;
        var controls = new JobsDeskControls(Instance);
        _grid = controls.LineGrid;
        _status = controls.Status;
        _grid.CommitOnCellClick = true;

        _model = new JobsDeskModel(drafts, CommitPendingEdit, SaveQuote, OpenQuote);
        Own(_model);
        Own(JobsDeskFormBindings.Attach(Instance, _model));

        IDisposable? testing = GubbTestHost.ConnectIfRequested(window);
        if (testing is not null) Own(testing);
    }

    private bool CommitPendingEdit() => _grid.TryCommitEdit();

    private void SaveQuote()
    {
        if (!CommitPendingEdit()) return;
        StartFileAction(PickSaveQuoteAsync);
    }

    private void OpenQuote()
    {
        if (!CommitPendingEdit()) return;
        StartFileAction(PickOpenQuoteAsync);
    }

    private void StartFileAction(Func<UiWindow, UiPostHandle, Task> action)
    {
        UiWindow? window = _window;
        if (window is not { State: UiWindowState.Open } || _model.IsFileActionPending) return;
        _model.SetFileActionPending(true);
        _ = action(window, window.Posts);
    }

    private async Task PickSaveQuoteAsync(UiWindow window, UiPostHandle posts)
    {
        UiFilePickerResult? result = null;
        Exception? failure = null;
        try
        {
            result = await window.PickFileAsync(new UiFilePickerOptions(
                UiFilePickerMode.SaveAs, suggestedFileName: $"{_model.CurrentDraft.Customer.Id}.json", filters: QuoteFilters))
                .ConfigureAwait(false);
        }
        catch (Exception error)
        {
            failure = error;
        }
        posts.TryPost(() => CompleteSaveQuote(window, result, failure));
    }

    private void CompleteSaveQuote(UiWindow window, UiFilePickerResult? result, Exception? failure)
    {
        if (window.State != UiWindowState.Open || !ReferenceEquals(_window, window)) return;
        try
        {
            if (failure is not null) throw failure;
            if (!TryGetSelectedPath("saved", result, out string path)) return;

            QuoteDraft draft = _model.CurrentDraft;
            QuoteFile file = new(draft.Customer.Id,
                draft.Lines.Select(line => new QuoteFileLine(line.Description, line.Quantity, line.UnitPrice)).ToArray());
            WriteAtomically(path, file, result!.OverwriteConfirmed);
            draft.MarkSaved();
            SetStatus($"Saved {draft.Customer.Name} to {path}.");
        }
        catch (Exception error) { SetStatus($"The quote was not saved: {error.Message}"); }
        finally { _model.SetFileActionPending(false); }
    }

    private async Task PickOpenQuoteAsync(UiWindow window, UiPostHandle posts)
    {
        UiFilePickerResult? result = null;
        Exception? failure = null;
        try
        {
            result = await window.PickFileAsync(new UiFilePickerOptions(
                UiFilePickerMode.Open, filters: QuoteFilters)).ConfigureAwait(false);
        }
        catch (Exception error) { failure = error; }
        posts.TryPost(() => CompleteOpenQuote(window, result, failure));
    }

    private void CompleteOpenQuote(UiWindow window, UiFilePickerResult? result, Exception? failure)
    {
        if (window.State != UiWindowState.Open || !ReferenceEquals(_window, window)) return;
        bool promptOwnsBusyState = false;
        try
        {
            if (failure is not null) throw failure;
            if (!TryGetSelectedPath("opened", result, out string path)) return;

            QuoteFile file = ReadQuote(path);
            QuoteDraft? destination = _model.FindDraft(file.CustomerId);
            if (destination is null) throw new InvalidDataException($"The quote names an unknown customer '{file.CustomerId}'.");

            QuoteLine[] lines = file.Lines.Select(line => new QuoteLine(line.Description, line.Quantity, line.UnitPrice)).ToArray();
            if (!destination.IsDirty)
            {
                _model.ShowDraft(destination, lines);
                SetStatus($"Opened {destination.Customer.Name} from {path}.");
                return;
            }

            IReadOnlyList<UiPromptAction> actions = [new("discard", "Discard"), new("cancel", "Cancel")];
            UiPromptStartResult started = window.TryShowPrompt(
                new UiPromptOptions($"{destination.Customer.Name} has unsaved changes. Replace this quote?", actions, "cancel"),
                action => CompleteReplacePrompt(window, destination, lines, path, action));
            promptOwnsBusyState = started == UiPromptStartResult.Started;
            if (!promptOwnsBusyState) SetStatus("The quote was not opened because confirmation could not be shown.");
        }
        catch (Exception error) { SetStatus($"The quote was not opened: {error.Message}"); }
        finally { if (!promptOwnsBusyState) _model.SetFileActionPending(false); }
    }

    private void CompleteReplacePrompt(UiWindow window, QuoteDraft destination, QuoteLine[] lines,
        string sourcePath, string action)
    {
        if (window.State != UiWindowState.Open) return;
        try
        {
            if (action == "discard")
            {
                _model.ShowDraft(destination, lines);
                SetStatus($"Opened {destination.Customer.Name} from {sourcePath}; its previous draft was discarded.");
            }
            else
            {
                SetStatus("Opening the quote was cancelled; its existing draft remains.");
            }
        }
        finally { _model.SetFileActionPending(false); }
    }

    private void SetStatus(string message)
    {
        if (_window?.State == UiWindowState.Open) _status.Text = message;
    }

    private bool TryGetSelectedPath(string action, UiFilePickerResult? result, out string path)
    {
        if (result is null)
        {
            path = string.Empty;
            SetStatus($"The quote was not {action}: the picker returned no result.");
            return false;
        }

        if (result.Status == UiFilePickerStatus.Selected && result.Path is not null)
        {
            path = result.Path;
            return true;
        }

        path = string.Empty;
        string reason = result.Status switch
        {
            UiFilePickerStatus.Cancelled => result.Detail is null ? "cancelled." : $"cancelled: {result.Detail}",
            UiFilePickerStatus.Busy => result.Detail ?? "the window is busy.",
            UiFilePickerStatus.Unsupported => result.Detail ?? "file selection is unsupported.",
            UiFilePickerStatus.Selected => "the selected result contained no path.",
            _ => result.Detail ?? result.Status.ToString()
        };
        SetStatus($"The quote was not {action}: {reason}");
        return false;
    }

    internal static QuoteFile ReadQuote(string path)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
        JsonElement root = document.RootElement;
        RequireObjectKeys(root, "customerId", "lines");
        JsonElement customerIdElement = root.GetProperty("customerId");
        if (customerIdElement.ValueKind != JsonValueKind.String)
            throw new InvalidDataException("Customer ID must be text.");
        string customerId = customerIdElement.GetString() ?? throw new InvalidDataException("Customer ID is required.");
        JsonElement rows = root.GetProperty("lines");
        if (rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() > QuoteDraft.MaximumLineCount)
            throw new InvalidDataException($"The quote must contain an array of no more than {QuoteDraft.MaximumLineCount:N0} lines.");

        var lines = new List<QuoteFileLine>(rows.GetArrayLength());
        foreach (JsonElement row in rows.EnumerateArray())
        {
            RequireObjectKeys(row, "description", "quantity", "unitPrice");
            JsonElement descriptionElement = row.GetProperty("description");
            if (descriptionElement.ValueKind != JsonValueKind.String)
                throw new InvalidDataException("A line description must be text.");
            string description = descriptionElement.GetString() ??
                throw new InvalidDataException("A line description is required.");
            try { TextBox.ValidateSingleLineText(description); }
            catch (ArgumentException error) { throw new InvalidDataException("A line description must be single-line text.", error); }

            JsonElement quantityElement = row.GetProperty("quantity");
            if (quantityElement.ValueKind != JsonValueKind.Number ||
                !JobsDeskModel.TryParseQuantity(quantityElement.GetRawText(), out int quantity))
                throw new InvalidDataException("Each quantity must be a whole number from 1 to 10,000.");

            JsonElement unitPriceElement = row.GetProperty("unitPrice");
            if (unitPriceElement.ValueKind != JsonValueKind.Number ||
                !JobsDeskModel.TryParsePrice(unitPriceElement.GetRawText(), out decimal unitPrice))
                throw new InvalidDataException("Each unit price must be from £0.00 to £1,000,000.00 with up to two decimal places.");
            lines.Add(new QuoteFileLine(description, quantity, unitPrice));
        }

        return new QuoteFile(customerId, lines.ToArray());
    }

    private static void RequireObjectKeys(JsonElement element, params string[] expected)
    {
        if (element.ValueKind != JsonValueKind.Object) throw new InvalidDataException("The quote has an invalid object shape.");
        JsonProperty[] properties = element.EnumerateObject().ToArray();
        var names = properties.Select(property => property.Name).ToHashSet(StringComparer.Ordinal);
        if (properties.Length != expected.Length || names.Count != expected.Length || expected.Any(name => !names.Contains(name)))
            throw new InvalidDataException("The quote contains missing or unexpected fields.");
    }

    internal static void WriteAtomically(string path, QuoteFile file, bool overwriteConfirmed = false)
    {
        string directory = Path.GetDirectoryName(path) ?? throw new IOException("The destination has no parent directory.");
        string temporaryPath = Path.Combine(directory, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, file, JsonOptions);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporaryPath, path, overwrite: overwriteConfirmed);
        }
        finally
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
    }

    internal sealed record QuoteFile(string CustomerId, IReadOnlyList<QuoteFileLine> Lines);
    internal sealed record QuoteFileLine(string Description, int Quantity, decimal UnitPrice);
}
