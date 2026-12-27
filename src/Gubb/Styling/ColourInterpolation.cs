namespace Gubb.Styling;

internal static class ColourInterpolation
{
    internal static RgbaColor InterpolatePremultipliedSrgb(RgbaColor? from, RgbaColor? to, double progress)
    {
        RgbaColor left = from ?? new RgbaColor(0, 0, 0, 0);
        RgbaColor right = to ?? new RgbaColor(0, 0, 0, 0);
        if (left.A == byte.MaxValue && right.A == byte.MaxValue)
        {
            static byte InterpolateOpaque(byte first, byte second, double amount) =>
                (byte)Math.Clamp((int)Math.Round(first + (second - first) * amount,
                    MidpointRounding.AwayFromZero), 0, byte.MaxValue);

            return new RgbaColor(InterpolateOpaque(left.R, right.R, progress),
                InterpolateOpaque(left.G, right.G, progress), InterpolateOpaque(left.B, right.B, progress),
                byte.MaxValue);
        }

        double leftAlpha = left.A / 255d;
        double rightAlpha = right.A / 255d;
        double alpha = leftAlpha + (rightAlpha - leftAlpha) * progress;

        static double InterpolateChannel(byte first, double firstAlpha, byte second, double secondAlpha,
            double amount, double outputAlpha)
        {
            double firstPremultiplied = first / 255d * firstAlpha;
            double secondPremultiplied = second / 255d * secondAlpha;
            return outputAlpha <= 0 ? 0 :
                (firstPremultiplied + (secondPremultiplied - firstPremultiplied) * amount) / outputAlpha;
        }

        static byte ToByte(double value) =>
            (byte)Math.Clamp((int)Math.Round(value * 255d, MidpointRounding.AwayFromZero), 0, 255);

        return new RgbaColor(
            ToByte(InterpolateChannel(left.R, leftAlpha, right.R, rightAlpha, progress, alpha)),
            ToByte(InterpolateChannel(left.G, leftAlpha, right.G, rightAlpha, progress, alpha)),
            ToByte(InterpolateChannel(left.B, leftAlpha, right.B, rightAlpha, progress, alpha)),
            ToByte(alpha));
    }
}
