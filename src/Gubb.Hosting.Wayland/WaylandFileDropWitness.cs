using System.Text.Json;

namespace Gubb.Hosting.Wayland;

// Private HtmlForm fixture for bounded version-1 file URI receive evidence.
internal sealed class WaylandFileDropWitness
{
    private static WaylandFileDropWitness? configured;
    private readonly string receiptPath;
    private readonly List<Event> events = [];
    private string? writeFailure;
    private bool fileDataRequested;
    private string? receiveStatus;
    private string? receiveDetail;
    private string[]? decodedLocalFilePaths;

    private WaylandFileDropWitness(string receiptPath) => this.receiptPath = receiptPath;

    internal static void Configure(string receiptPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(receiptPath);
        if (!Path.IsPathFullyQualified(receiptPath))
            throw new ArgumentException("The file-drop witness receipt path must be absolute.", nameof(receiptPath));
        if (configured is not null) throw new InvalidOperationException("A Wayland file-drop witness is already configured.");
        configured = new WaylandFileDropWitness(Path.GetFullPath(receiptPath));
        configured.WriteReceipt();
    }

    internal static WaylandFileDropWitness? TakeConfigured()
    {
        WaylandFileDropWitness? result = configured;
        configured = null;
        return result;
    }

    internal void Record(string kind, uint serial, nint surface, nint offer, int x, int y,
        bool exactOrdinarySurface, IEnumerable<string>? offeredMimes, bool? receiveEligible = null)
    {
        if (kind == "enter")
        {
            fileDataRequested = false;
            receiveStatus = null;
            receiveDetail = null;
            decodedLocalFilePaths = null;
        }
        var current = new Event(kind, serial, surface.ToInt64(), offer.ToInt64(), x, y,
            exactOrdinarySurface, offeredMimes?.Order(StringComparer.Ordinal).ToArray() ?? [], receiveEligible);
        if (events.Count == 64) events.RemoveAt(0);
        events.Add(current);
        WriteReceipt();
    }

    internal void RecordReceiveStarted()
    {
        fileDataRequested = true;
        receiveStatus = "pending";
        receiveDetail = null;
        decodedLocalFilePaths = null;
        WriteReceipt();
    }

    internal void RecordReceiveResult(string status, string? detail, string[]? decodedPaths, bool dataWasRequested = true)
    {
        fileDataRequested |= dataWasRequested;
        receiveStatus = status;
        receiveDetail = detail;
        decodedLocalFilePaths = decodedPaths;
        WriteReceipt();
    }

    private void WriteReceipt()
    {
        try
        {
            string? directory = Path.GetDirectoryName(receiptPath);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            string temporary = receiptPath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(new Receipt(
                "gubb-wayland-file-drop-witness-v1", "private HtmlForm fixture; version 1 text/uri-list only",
                fileDataRequested, receiveStatus, receiveDetail, decodedLocalFilePaths,
                events.ToArray(), writeFailure)));
            File.Move(temporary, receiptPath, overwrite: true);
        }
        catch (Exception error)
        {
            writeFailure ??= error.Message;
        }
    }

    private sealed record Receipt(string Schema, string Mode, bool FileDataRequested, string? ReceiveStatus,
        string? ReceiveDetail, string[]? DecodedLocalFilePaths, Event[] Events, string? ReceiptWriteFailure);
    private sealed record Event(string Kind, uint EnterSerial, long Surface, long Offer, int X, int Y,
        bool ExactOrdinarySurface, string[] OfferedMimes, bool? ReceiveEligible);
}
