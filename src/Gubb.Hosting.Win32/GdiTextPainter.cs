using System.ComponentModel;
using System.Runtime.InteropServices;
using Gubb.Layout;
using Gubb.Platform.Win32;
using Gubb.Styling;

namespace Gubb.Hosting.Win32;

internal static class GdiTextPainter
{
    internal static void Draw(nint deviceContext, in NativeMethods.Rect bounds, uint dpi, GdiTextOptions options,
        GdiFontFamilyResolver familyResolver, object? familyRequestIdentity)
    {
        options.Validate();
        if (options.Text.Length == 0)
        {
            return;
        }

        if (dpi == 0)
        {
            dpi = 96;
        }

        nint font = CreateFont(deviceContext, dpi, options.FontFamily, options.FontSize, options.FontWeight,
            familyResolver, familyRequestIdentity, options.Italic);
        if (font == 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "CreateFontIndirectW failed for the control text.");
        }

        nint previousFont = 0;
        try
        {
            previousFont = NativeMethods.SelectObject(deviceContext, font);
            if (previousFont == 0 || previousFont == -1)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "SelectObject failed for the control text font.");
            }

            uint color = (uint)(options.ForegroundR | options.ForegroundG << 8 | options.ForegroundB << 16);
            uint previousColor = NativeMethods.SetTextColor(deviceContext, color);
            if (previousColor == uint.MaxValue)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "SetTextColor failed for the control text.");
            }

            int previousBackgroundMode = NativeMethods.SetBkMode(deviceContext, NativeMethods.Transparent);
            if (previousBackgroundMode == 0)
            {
                NativeMethods.SetTextColor(deviceContext, previousColor);
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "SetBkMode(TRANSPARENT) failed for the control text.");
            }

            try
            {
                if (bounds.Right > bounds.Left && bounds.Bottom > bounds.Top)
                {
                    NativeMethods.Rect textBounds = bounds;
                    uint alignment = options.Alignment switch
                    {
                        TextAlignment.Center => 0x0001,
                        TextAlignment.Right => 0x0002,
                        _ => NativeMethods.DtLeft
                    };
                    uint vertical = options.VerticalCenter ? NativeMethods.DtVCenter : NativeMethods.DtTop;
                    int result = NativeMethods.DrawTextW(deviceContext, options.Text, -1, ref textBounds,
                        vertical | alignment | NativeMethods.DtSingleLine | NativeMethods.DtNoPrefix);
                    if (result == 0)
                    {
                        throw new Win32Exception(Marshal.GetLastPInvokeError(), "DrawTextW failed for the control text.");
                    }
                }
            }
            finally
            {
                NativeMethods.SetBkMode(deviceContext, previousBackgroundMode);
                NativeMethods.SetTextColor(deviceContext, previousColor);
            }
        }
        finally
        {
            if (previousFont != 0 && previousFont != -1)
            {
                NativeMethods.SelectObject(deviceContext, previousFont);
            }

            if (!NativeMethods.DeleteObject(font))
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "DeleteObject failed for the control text font.");
            }
        }
    }

    internal static TextContentMetrics Measure(nint window, string text, string? fontFamily, double fontSize, FontWeight fontWeight,
        uint dpi, GdiFontFamilyResolver familyResolver, object? familyRequestIdentity, bool includeBaseline)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(familyResolver);
        if (window == 0) throw new ArgumentException("Text measurement requires a live Win32 window.", nameof(window));
        if (text.Length > 4096) throw new NotSupportedException("Measured text exceeds the GDI hosting limit.");
        if (!double.IsFinite(fontSize) || fontSize <= 0 || fontSize > 256)
            throw new NotSupportedException("The GDI host measures font sizes from 0 to 256 logical pixels.");
        if (text.Any(char.IsControl)) throw new NotSupportedException("GDI measurement supports single-line text without control characters.");
        if (dpi == 0) dpi = 96;

        nint deviceContext = NativeMethods.GetDC(window);
        if (deviceContext == 0)
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "GetDC failed while measuring control text.");

        try
        {
            nint font = CreateFont(deviceContext, dpi, fontFamily, fontSize, fontWeight, familyResolver, familyRequestIdentity);
            if (font == 0)
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "CreateFontIndirectW failed while measuring control text.");

            nint previousFont = 0;
            try
            {
                previousFont = NativeMethods.SelectObject(deviceContext, font);
                if (previousFont == 0 || previousFont == -1)
                    throw new Win32Exception(Marshal.GetLastPInvokeError(), "SelectObject failed while measuring control text.");

                string measured = text.Length == 0 ? "Mg" : text;
                var bounds = new NativeMethods.Rect();
                int result = NativeMethods.DrawTextW(deviceContext, measured, -1, ref bounds,
                    NativeMethods.DtTop | NativeMethods.DtSingleLine | NativeMethods.DtNoPrefix | NativeMethods.DtCalcRect);
                if (result == 0)
                    throw new Win32Exception(Marshal.GetLastPInvokeError(), "DrawTextW failed while measuring control text.");

                double toLogical = 96d / dpi;
                double width = text.Length == 0 ? 0 : (bounds.Right - bounds.Left) * toLogical;
                double height = (bounds.Bottom - bounds.Top) * toLogical;
                TextBaselineMetrics? baseline = includeBaseline ? SelectedFaceBaseline(deviceContext, toLogical) : null;
                return new TextContentMetrics(width, width, height, baseline);
            }
            finally
            {
                if (previousFont != 0 && previousFont != -1)
                    NativeMethods.SelectObject(deviceContext, previousFont);
                if (!NativeMethods.DeleteObject(font))
                    throw new Win32Exception(Marshal.GetLastPInvokeError(), "DeleteObject failed after measuring control text.");
            }
        }
        finally
        {
            if (NativeMethods.ReleaseDC(window, deviceContext) == 0)
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "ReleaseDC failed after measuring control text.");
        }
    }

    internal static TextContentMetrics MeasureOnDeviceContext(nint deviceContext, string text, string? fontFamily,
        double fontSize, FontWeight fontWeight, uint dpi, GdiFontFamilyResolver familyResolver,
        object? familyRequestIdentity, bool includeBaseline)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(familyResolver);
        if (deviceContext == 0) throw new ArgumentException("Text measurement requires a valid device context.", nameof(deviceContext));
        if (text.Length > 4096) throw new NotSupportedException("Measured text exceeds the GDI hosting limit.");
        if (!double.IsFinite(fontSize) || fontSize <= 0 || fontSize > 256)
            throw new NotSupportedException("The GDI host measures font sizes from 0 to 256 logical pixels.");
        if (text.Any(char.IsControl)) throw new NotSupportedException("GDI measurement supports single-line text without control characters.");
        if (dpi == 0) dpi = 96;

        int saved = NativeMethods.SaveDC(deviceContext);
        if (saved == 0)
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "SaveDC failed while measuring control text.");
        nint font = 0;
        Exception? primary = null;
        try
        {
            font = CreateFont(deviceContext, dpi, fontFamily, fontSize, fontWeight, familyResolver, familyRequestIdentity);
            if (font == 0)
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "CreateFontIndirectW failed while measuring control text.");
            nint previousFont = NativeMethods.SelectObject(deviceContext, font);
            if (previousFont == 0 || previousFont == -1)
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "SelectObject failed while measuring control text.");

            string measured = text.Length == 0 ? "Mg" : text;
            var bounds = new NativeMethods.Rect();
            int result = NativeMethods.DrawTextW(deviceContext, measured, -1, ref bounds,
                NativeMethods.DtTop | NativeMethods.DtSingleLine | NativeMethods.DtNoPrefix | NativeMethods.DtCalcRect);
            if (result == 0)
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "DrawTextW failed while measuring control text.");
            double toLogical = 96d / dpi;
            double width = text.Length == 0 ? 0 : (bounds.Right - bounds.Left) * toLogical;
            double height = (bounds.Bottom - bounds.Top) * toLogical;
            TextBaselineMetrics? baseline = includeBaseline ? SelectedFaceBaseline(deviceContext, toLogical) : null;
            return new TextContentMetrics(width, width, height, baseline);
        }
        catch (Exception error)
        {
            primary = error;
            throw;
        }
        finally
        {
            Exception? cleanup = null;
            if (!NativeMethods.RestoreDC(deviceContext, saved))
                cleanup = new Win32Exception(Marshal.GetLastPInvokeError(), "RestoreDC failed after measuring control text.");
            if (font != 0 && !NativeMethods.DeleteObject(font))
                cleanup ??= new Win32Exception(Marshal.GetLastPInvokeError(), "DeleteObject failed after measuring control text.");
            if (cleanup is not null)
                throw primary is null ? cleanup : new AggregateException("Text measurement and cleanup both failed.", primary, cleanup);
        }
    }

    private static nint CreateFont(nint deviceContext, uint dpi, string? requestedFamily, double fontSize, FontWeight fontWeight,
        GdiFontFamilyResolver familyResolver, object? familyRequestIdentity, bool italic = false)
    {
        NativeMethods.LogFont logFont = GetMessageFont(dpi);
        ResolvedFontFace resolvedFace = familyResolver.ResolveFace(deviceContext, requestedFamily, fontWeight,
            familyRequestIdentity, logFont.FaceName);
        logFont.FaceName = resolvedFace.Family;
        logFont.Height = -ScaleLogicalPixels(fontSize, dpi);
        logFont.Width = 0;
        logFont.Weight = (int)resolvedFace.Weight.Value;
        if (italic) logFont.Italic = 1;
        logFont.Quality = 0;
        return NativeMethods.CreateFontIndirectW(ref logFont);
    }

    private static TextBaselineMetrics SelectedFaceBaseline(nint deviceContext, double toLogical)
        => GdiTextShapingProvider.GetSelectedFaceBaseline(deviceContext, toLogical);

    internal static NativeMethods.LogFont GetMessageFont(uint dpi)
    {
        NativeMethods.NonClientMetrics metrics = NewMetrics();
        bool found = false;
        try
        {
            found = NativeMethods.SystemParametersInfoForDpi(NativeMethods.SpiGetNonClientMetrics,
                metrics.Size, ref metrics, 0, dpi);
        }
        catch (EntryPointNotFoundException)
        {
            // Older Windows versions have no DPI-specific system-parameter query.
        }

        if (found)
        {
            return metrics.MessageFont;
        }

        metrics = NewMetrics();
        if (NativeMethods.SystemParametersInfoW(NativeMethods.SpiGetNonClientMetrics, metrics.Size, ref metrics, 0))
        {
            return metrics.MessageFont;
        }

        // Segoe UI is the documented fallback when Windows cannot supply its message font.
        return new NativeMethods.LogFont { FaceName = "Segoe UI", CharacterSet = 1 };
    }

    private static NativeMethods.NonClientMetrics NewMetrics()
    {
        var emptyFont = new NativeMethods.LogFont { FaceName = string.Empty };
        return new NativeMethods.NonClientMetrics
        {
            Size = (uint)Marshal.SizeOf<NativeMethods.NonClientMetrics>(),
            CaptionFont = emptyFont,
            SmallCaptionFont = emptyFont,
            MenuFont = emptyFont,
            StatusFont = emptyFont,
            MessageFont = emptyFont
        };
    }

    private static int ScaleLogicalPixels(double logicalPixels, uint dpi)
    {
        double scaled = Math.Round(logicalPixels * dpi / 96d, MidpointRounding.AwayFromZero);
        if (scaled > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(logicalPixels), "Scaled text dimensions are outside the supported range.");
        }

        return Math.Max(1, (int)scaled);
    }
}
