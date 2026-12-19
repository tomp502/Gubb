using System.Security.Cryptography;
using System.Text;
using System.Text.Unicode;
using Gubb.Html;

namespace Gubb.Designer;

internal static class DesignerSourceFile
{
    internal enum EncodingKind { Utf8, Utf8Bom, Other, OtherWithUtf8Bom }

    internal sealed record Snapshot(string FullPath, byte[]? Digest, EncodingKind Encoding, string? Source)
    {
        internal bool Exists => Digest is not null;
        internal bool HasUtf8Bom => Encoding is EncodingKind.Utf8Bom or EncodingKind.OtherWithUtf8Bom;
        internal bool IsUtf8 => Encoding is EncodingKind.Utf8 or EncodingKind.Utf8Bom;
    }

    internal sealed class StagedFile : IDisposable
    {
        private string? _temporaryPath;

        internal StagedFile(string temporaryPath, Snapshot snapshot)
        {
            _temporaryPath = temporaryPath;
            Snapshot = snapshot;
        }

        internal Snapshot Snapshot { get; }

        internal Snapshot Replace()
        {
            string temporaryPath = _temporaryPath ?? throw new InvalidOperationException("The staged file has already been replaced or disposed.");
            PreserveExistingUnixAccess(temporaryPath, Snapshot.FullPath);
            File.Move(temporaryPath, Snapshot.FullPath, overwrite: true);
            _temporaryPath = null;
            return Snapshot;
        }

        public void Dispose()
        {
            string? temporaryPath = _temporaryPath;
            if (temporaryPath is null) return;
            File.Delete(temporaryPath);
            _temporaryPath = null;
        }
    }

    internal static Snapshot Capture(string path, int maximumBytes) => CaptureCore(path, maximumBytes, includeSource: true);

    internal static Snapshot CaptureStrictUtf8(string path, int maximumBytes)
    {
        if (maximumBytes < 0) throw new ArgumentOutOfRangeException(nameof(maximumBytes));
        string fullPath = Path.GetFullPath(path);
        ArraySegment<byte> bytes = BoundedSourceFile.Read(fullPath, maximumBytes,
            $"Source file exceeds the {maximumBytes:N0} byte file limit.", FileShare.ReadWrite | FileShare.Delete);
        ReadOnlySpan<byte> content = bytes.AsSpan();
        int offset = content.StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0;
        string source = new UTF8Encoding(false, true).GetString(content[offset..]);
        return CreateSnapshot(fullPath, content, source, Classify(content));
    }

    private static Snapshot CaptureCore(string path, int maximumBytes, bool includeSource)
    {
        if (maximumBytes < 0) throw new ArgumentOutOfRangeException(nameof(maximumBytes));
        string fullPath = Path.GetFullPath(path);
        ArraySegment<byte> bytes = BoundedSourceFile.Read(fullPath, maximumBytes, $"Source file exceeds the {maximumBytes:N0} byte file limit.",
            FileShare.ReadWrite | FileShare.Delete);
        return CreateSnapshot(fullPath, bytes.AsSpan(), includeSource ? BoundedSourceFile.Decode(bytes) : null, Classify(bytes.AsSpan()));
    }

    internal static Snapshot CaptureOptionalFingerprint(string path, int maximumBytes)
    {
        if (maximumBytes < 0) throw new ArgumentOutOfRangeException(nameof(maximumBytes));
        string fullPath = Path.GetFullPath(path);
        try { return CaptureCore(fullPath, maximumBytes, includeSource: false); }
        catch (FileNotFoundException) { return new Snapshot(fullPath, null, EncodingKind.Other, null); }
    }

    internal static Snapshot DescribeUtf8(string path, string source, bool hasBom)
    {
        byte[] bytes = Encode(source, hasBom, strict: false);
        return CreateSnapshot(Path.GetFullPath(path), bytes, source, hasBom ? EncodingKind.Utf8Bom : EncodingKind.Utf8);
    }

    internal static StagedFile Stage(string path, string source, bool hasBom, int maximumBytes)
    {
        if (maximumBytes < 0) throw new ArgumentOutOfRangeException(nameof(maximumBytes));
        byte[] bytes = Encode(source, hasBom, strict: true);
        if (bytes.Length > maximumBytes)
            throw new InvalidDataException($"Source file exceeds the {maximumBytes:N0} byte file limit.");
        return StageBytes(path, source, bytes, hasBom);
    }

    internal static StagedFile StageStandalone(string path, string source, bool hasBom)
    {
        byte[] bytes = Encode(source, hasBom, strict: false);
        return StageBytes(path, source, bytes, hasBom);
    }

    private static StagedFile StageBytes(string path, string source, byte[] bytes, bool hasBom)
    {
        Snapshot snapshot = CreateSnapshot(Path.GetFullPath(path), bytes, source,
            hasBom ? EncodingKind.Utf8Bom : EncodingKind.Utf8);

        string directory = Path.GetDirectoryName(snapshot.FullPath)
            ?? throw new InvalidOperationException("The HTML destination has no parent directory.");
        string temporaryPath = Path.Combine(directory, $".{Path.GetFileName(snapshot.FullPath)}.{Guid.NewGuid():N}.tmp");
        FileStream file = CreateStagingFile(temporaryPath);
        try
        {
            using (file)
            {
                file.Write(bytes);
                file.Flush(flushToDisk: true);
            }
            return new StagedFile(temporaryPath, snapshot);
        }
        catch (Exception writeError)
        {
            try { File.Delete(temporaryPath); }
            catch (Exception cleanupError)
            {
                throw new AggregateException($"Staging the source failed: {writeError.Message} The temporary file could not be removed.", writeError, cleanupError);
            }
            throw;
        }
    }

    private static FileStream CreateStagingFile(string temporaryPath)
    {
        if (!OperatingSystem.IsLinux())
            return new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);

        const UnixFileMode ownerReadWrite = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            UnixCreateMode = ownerReadWrite
        };
        return new FileStream(temporaryPath, options);
    }

    private static void PreserveExistingUnixAccess(string temporaryPath, string destinationPath)
    {
        if (!OperatingSystem.IsLinux() || !File.Exists(destinationPath)) return;

        const UnixFileMode accessPermissions =
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
            UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
            UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
        UnixFileMode mode = File.GetUnixFileMode(destinationPath) & accessPermissions;
        File.SetUnixFileMode(temporaryPath, mode);
    }

    private static Snapshot CreateSnapshot(string fullPath, ReadOnlySpan<byte> bytes, string? source, EncodingKind encoding) =>
        new(fullPath, SHA256.HashData(bytes), encoding, source);

    private static EncodingKind Classify(ReadOnlySpan<byte> bytes)
    {
        bool valid = Utf8.IsValid(bytes);
        if (bytes.StartsWith(Encoding.UTF8.Preamble))
            return valid ? EncodingKind.Utf8Bom : EncodingKind.OtherWithUtf8Bom;
        return valid ? EncodingKind.Utf8 : EncodingKind.Other;
    }

    private static byte[] Encode(string source, bool hasBom, bool strict)
    {
        byte[] body;
        try { body = new UTF8Encoding(false, strict).GetBytes(source); }
        catch (EncoderFallbackException error) when (strict)
        {
            throw new InvalidDataException("Linked HTML Save requires text that can be encoded as UTF-8. Fix the unmatched UTF-16 surrogate and save again.", error);
        }
        if (!hasBom) return body;
        byte[] bytes = new byte[Encoding.UTF8.Preamble.Length + body.Length];
        Encoding.UTF8.Preamble.CopyTo(bytes.AsSpan());
        body.CopyTo(bytes, Encoding.UTF8.Preamble.Length);
        return bytes;
    }
}
