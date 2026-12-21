using Gubb.Styling;

namespace Gubb.Controls;

internal static class RgbHexParser
{
    internal static bool TryParse(string value, out RgbColor colour)
    {
        colour = default;
        if (value.Length != 7 || value[0] != '#') return false;
        for (int index = 1; index < value.Length; index++)
            if (!IsAsciiHex(value[index])) return false;

        colour = new RgbColor(
            (byte)(HexValue(value[1]) * 16 + HexValue(value[2])),
            (byte)(HexValue(value[3]) * 16 + HexValue(value[4])),
            (byte)(HexValue(value[5]) * 16 + HexValue(value[6])));
        return true;
    }

    private static bool IsAsciiHex(char value) => value is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F';

    private static int HexValue(char value) => value is >= '0' and <= '9' ? value - '0' :
        value is >= 'a' and <= 'f' ? value - 'a' + 10 : value - 'A' + 10;
}
