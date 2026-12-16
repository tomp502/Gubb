using Gubb.Assets;

namespace Gubb.Compilation;

/// <summary>Validates the canonical base64 form used for compiled SVG icon sources.</summary>
internal static class CanonicalSvgPayload
{
    internal const int MaximumDecodedBytes = SvgImage.MaximumSourceBytes;

    internal static bool IsValid(string value) => DecodeCanonical(value) is not null;

    internal static byte[] Decode(string value) => DecodeCanonical(value)
        ?? throw new InvalidDataException("The SVG payload must be non-empty canonical padded base64 within the supported size.");

    internal static SvgImage DecodeImage(string value) => SvgImage.LoadSvg(Decode(value));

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
}
