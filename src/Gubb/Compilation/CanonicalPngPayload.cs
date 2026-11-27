using Gubb.Assets;

namespace Gubb.Compilation;

/// <summary>Validates the bounded canonical base64 form used by authored PNG images.</summary>
internal static class CanonicalPngPayload
{
    internal const int MaximumDecodedBytes = 786_432;

    internal static bool IsValid(string value) => DecodeCanonical(value) is not null;

    internal static byte[] Decode(string value) =>
        DecodeCanonical(value) ?? throw new InvalidDataException("The PNG payload must be non-empty canonical padded base64 within the supported size.");

    private static byte[]? DecodeCanonical(string value)
    {
        if (value.Length is 0 or > MaximumDecodedBytes * 4 / 3 + 4 || value.Length % 4 != 0)
            return null;
        try
        {
            byte[] bytes = Convert.FromBase64String(value);
            return bytes.Length is > 0 and <= MaximumDecodedBytes && Convert.ToBase64String(bytes) == value ? bytes : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    internal static RasterImage DecodeImage(string value)
    {
        byte[] bytes = Decode(value);
        using var stream = new MemoryStream(bytes, writable: false);
        return RasterImage.LoadPng(stream);
    }
}
