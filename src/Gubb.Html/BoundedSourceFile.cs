using System.Text;

namespace Gubb.Html;

internal static class BoundedSourceFile
{
    internal static ArraySegment<byte> Read(string path, int maximumBytes, string fileLimitMessage,
        FileShare share = FileShare.Read, int remainingTotalBytes = int.MaxValue, string? totalLimitMessage = null)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, share, bufferSize: 1);
        long initialLength = file.Length;
        if (initialLength > maximumBytes) throw new InvalidDataException(fileLimitMessage);
        if (initialLength > remainingTotalBytes) throw new InvalidDataException(totalLimitMessage);

        int limit = Math.Min(maximumBytes, remainingTotalBytes);
        using var buffer = new MemoryStream((int)initialLength);
        Span<byte> chunk = stackalloc byte[8192];
        while (buffer.Length < limit)
        {
            int count = file.Read(chunk[..Math.Min(chunk.Length, limit - (int)buffer.Length)]);
            if (count == 0) break;
            int requiredCapacity = (int)buffer.Length + count;
            if (requiredCapacity > buffer.Capacity)
                buffer.Capacity = (int)Math.Min(limit, Math.Max(requiredCapacity, 2L * buffer.Capacity));
            buffer.Write(chunk[..count]);
        }
        if (buffer.Length == limit && file.ReadByte() != -1)
            throw new InvalidDataException(maximumBytes <= remainingTotalBytes ? fileLimitMessage : totalLimitMessage);
        return new ArraySegment<byte>(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    internal static string Decode(ArraySegment<byte> bytes)
    {
        using var stream = new MemoryStream(bytes.Array!, bytes.Offset, bytes.Count, writable: false);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }
}
