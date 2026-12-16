using System.Security.Cryptography;
using System.Text;
using System.Text.Unicode;

namespace Gubb.Html;

internal sealed class CssCatalogueFileReader
{
    private const int MaximumFileBytes = 1_048_576;
    private const int MaximumTotalBytes = 4_194_304;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private int _totalBytes;
    private readonly string _totalLimitMessage;

    internal CssCatalogueFileReader(int initialTotalBytes = 0, string totalLimitMessage = "Explicit inputs exceed the 4 MiB total input limit.")
    {
        if (initialTotalBytes is < 0 or > MaximumTotalBytes) throw new ArgumentOutOfRangeException(nameof(initialTotalBytes));
        ArgumentNullException.ThrowIfNull(totalLimitMessage);
        _totalBytes = initialTotalBytes;
        _totalLimitMessage = totalLimitMessage;
    }

    internal static string ResolveCssPath(string path) =>
        RejectPhysicalSpelling(Path.GetFullPath(RejectPhysicalSpelling(path)));

    internal string Read(string path, string label) => BoundedSourceFile.Decode(ReadBytes(path, label));

    internal ArraySegment<byte> ReadBinary(string path, string label, int maximumBytes)
    {
        if (maximumBytes <= 0 || maximumBytes > MaximumFileBytes) throw new ArgumentOutOfRangeException(nameof(maximumBytes));
        return ReadBytes(path, label, maximumBytes);
    }

    internal string ReadStrictUtf8(string path, string label)
    {
        ReadOnlySpan<byte> bytes = ReadBytes(path, label).AsSpan();
        if (bytes.StartsWith(Encoding.UTF8.Preamble)) bytes = bytes[Encoding.UTF8.Preamble.Length..];
        try { return StrictUtf8.GetString(bytes); }
        catch (DecoderFallbackException error) { throw new InvalidDataException($"{label} is not valid UTF-8 text.", error); }
    }

    internal CssCatalogueFileReadResult ReadWithProvenance(string path, string label)
    {
        ArraySegment<byte> bytes = ReadBytes(path, label);
        ReadOnlySpan<byte> data = bytes.AsSpan();
        bool hasUtf8Bom = data.StartsWith(Encoding.UTF8.Preamble);
        return new CssCatalogueFileReadResult(BoundedSourceFile.Decode(bytes), SHA256.HashData(data),
            Utf8.IsValid(data), hasUtf8Bom);
    }

    internal CssCatalogueFileReadResult ReadDraft(RelativeCssDraft draft, string label)
    {
        ArgumentNullException.ThrowIfNull(draft);
        int byteCount;
        try { byteCount = checked(StrictUtf8.GetByteCount(draft.Text) + (draft.HasUtf8Bom ? Encoding.UTF8.Preamble.Length : 0)); }
        catch (EncoderFallbackException error) { throw new InvalidDataException($"{label} is not valid UTF-8 text.", error); }
        if (byteCount > MaximumFileBytes) throw new InvalidDataException($"{label} exceeds the 1 MiB input limit.");
        if (byteCount > MaximumTotalBytes - _totalBytes) throw new InvalidDataException(_totalLimitMessage);
        _totalBytes += byteCount;
        return new CssCatalogueFileReadResult(draft.Text, null, true, draft.HasUtf8Bom);
    }

    private ArraySegment<byte> ReadBytes(string path, string label, int maximumBytes = MaximumFileBytes)
    {
        string limitMessage = maximumBytes == MaximumFileBytes
            ? $"{label} exceeds the 1 MiB input limit."
            : $"{label} exceeds the supported {maximumBytes}-byte input limit.";
        ArraySegment<byte> bytes = BoundedSourceFile.Read(path, maximumBytes, limitMessage,
            remainingTotalBytes: MaximumTotalBytes - _totalBytes, totalLimitMessage: _totalLimitMessage);
        _totalBytes += bytes.Count;
        return bytes;
    }

    private static string RejectPhysicalSpelling(string path)
    {
        int colon = path.IndexOf(':');
        bool scheme = colon > 1 && char.IsAsciiLetter(path[0]) && path[..colon].All(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '-' or '.');
        static bool Separator(char c) => c is '/' or '\\';
        bool unc = path.Length >= 2 && Separator(path[0]) && Separator(path[1]);
        static bool ReservedDevice(string component)
        {
            string normal = component.TrimEnd(' ', '.');
            int dot = normal.IndexOf('.');
            string stem = (dot < 0 ? normal : normal[..dot]).TrimEnd(' ', '.');
            return stem.Equals("CON", StringComparison.OrdinalIgnoreCase) || stem.Equals("PRN", StringComparison.OrdinalIgnoreCase) ||
                stem.Equals("AUX", StringComparison.OrdinalIgnoreCase) || stem.Equals("NUL", StringComparison.OrdinalIgnoreCase) ||
                stem.Equals("CONIN$", StringComparison.OrdinalIgnoreCase) || stem.Equals("CONOUT$", StringComparison.OrdinalIgnoreCase) ||
                stem.Length == 4 && (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) &&
                    (stem[3] is >= '1' and <= '9' or '\u00b9' or '\u00b2' or '\u00b3');
        }
        bool device = path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries).Any(ReservedDevice);
        bool ntPath = path.StartsWith("\\??\\", StringComparison.OrdinalIgnoreCase);
        if (scheme || unc || ntPath || device) throw new ArgumentException("CSS file arguments must be ordinary physical paths.");
        return path;
    }
}

internal sealed record CssCatalogueFileReadResult(string Text, byte[]? Sha256, bool IsValidUtf8, bool HasUtf8Bom);
