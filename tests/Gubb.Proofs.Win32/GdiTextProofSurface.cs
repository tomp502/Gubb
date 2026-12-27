using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Gubb.Drawing;
using Gubb.Styling;

namespace Gubb.Proofs.Win32;

/// <summary>A bounded, windowless GDI surface for the private native text comparison proof.</summary>
internal sealed class GdiTextProofSurface : IDisposable
{
    private const int MaxDimension = 4096;
    private const long MaxPixels = 16_777_216;
    private const int MaxTextLength = 4096;
    private const int MaxGlyphCount = 8192;
    private const uint BiRgb = 0;
    private const uint DibRgbColors = 0;
    private const int EtoClipped = 0x0004;

    private readonly int _threadId = Environment.CurrentManagedThreadId;
    private readonly nint _dc;
    private readonly nint _bitmap;
    private readonly nint _oldBitmap;
    private readonly nint _font;
    private readonly nint _oldFont;
    private readonly nint _pixels;
    private readonly double _logicalFontSize;
    private nint _scriptCache;
    private bool _disposed;

    internal GdiTextProofSurface(string family, double logicalFontSize, FontWeight weight,
        uint dpi, int width, int height)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(family);
        if (family.Length > 31) throw new ArgumentOutOfRangeException(nameof(family), "Font family names are limited to 31 UTF-16 code units.");
        if (!double.IsFinite(logicalFontSize) || logicalFontSize <= 0 || logicalFontSize > 256)
            throw new ArgumentOutOfRangeException(nameof(logicalFontSize), "Logical font size must be greater than 0 and at most 256 pixels.");
        if (weight != FontWeight.Normal && weight != FontWeight.Bold) throw new ArgumentOutOfRangeException(nameof(weight));
        if (dpi is 0 or > 9600) throw new ArgumentOutOfRangeException(nameof(dpi));
        if (width is <= 0 or > MaxDimension || height is <= 0 or > MaxDimension || (long)width * height > MaxPixels)
            throw new ArgumentOutOfRangeException(nameof(width), "The DIB must be at most 4096 pixels per side and 16,777,216 pixels total.");

        Dpi = dpi;
        _logicalFontSize = logicalFontSize;
        Width = width;
        Height = height;
        _dc = CreateCompatibleDC(0);
        if (_dc == 0) throw LastError("CreateCompatibleDC failed.");
        try
        {
            var info = new BitmapInfo
            {
                Header = new BitmapInfoHeader
                {
                    Size = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
                    Width = width,
                    Height = -height,
                    Planes = 1,
                    BitCount = 32,
                    Compression = BiRgb,
                    SizeImage = checked((uint)((long)width * height * 4))
                }
            };
            _bitmap = CreateDIBSection(_dc, ref info, DibRgbColors, out _pixels, 0, 0);
            if (_bitmap == 0 || _pixels == 0) throw LastError("CreateDIBSection failed.");
            _oldBitmap = SelectObject(_dc, _bitmap);
            if (_oldBitmap == 0 || _oldBitmap == -1) throw LastError("Selecting the proof DIB failed.");

            int pixelHeight = Math.Max(1, checked((int)Math.Round(logicalFontSize * dpi / 96d, MidpointRounding.AwayFromZero)));
            var font = new LogFont
            {
                Height = -pixelHeight,
                Weight = checked((int)weight.Value),
                CharSet = 1,
                Quality = 5,
                FaceName = family
            };
            _font = CreateFontIndirectW(ref font);
            if (_font == 0) throw LastError("CreateFontIndirectW failed.");
            _oldFont = SelectObject(_dc, _font);
            if (_oldFont == 0 || _oldFont == -1) throw LastError("Selecting the proof font failed.");

            if (!GetTextMetricsW(_dc, out TextMetric metrics)) throw LastError("GetTextMetricsW failed.");
            Ascent = metrics.Ascent;
            NativeWeight = metrics.Weight;
            LineHeight = checked(metrics.Ascent + metrics.Descent + metrics.ExternalLeading);
            Clear();
        }
        catch
        {
            ReleaseConstructionResources();
            throw;
        }
    }

    internal string Face => GetSelectedFace();
    internal int NativeWeight { get; }
    internal uint Dpi { get; }
    internal int Ascent { get; }
    internal int LineHeight { get; }
    internal int Width { get; }
    internal int Height { get; }
    internal nint DeviceContext => _dc;

    internal GdiTextProofRun Shape(string text)
    {
        CheckThreadAndLive();
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length > MaxTextLength) throw new ArgumentOutOfRangeException(nameof(text), "A proof run is limited to 4096 UTF-16 code units.");
        ValidateLatinText(text);
        var run = new GdiTextProofRun(this, text);
        if (text.Length == 0)
        {
            run.Initialise([], [0], 0, []);
        }
        else
        {
            ShapeCore(run);
        }
        return run;
    }

    internal void Draw(GdiTextProofRun run, int x, int baselineY, uint colorRef,
        int clipLeft, int clipTop, int clipRight, int clipBottom)
    {
        CheckThreadAndLive();
        ArgumentNullException.ThrowIfNull(run);
        run.CheckUsable(this);
        if (clipLeft < 0 || clipTop < 0 || clipRight > Width || clipBottom > Height || clipRight < clipLeft || clipBottom < clipTop)
            throw new ArgumentOutOfRangeException(nameof(clipLeft), "Clip rectangle must be ordered and inside the surface.");
        if (run.Text.Length == 0 || clipRight == clipLeft || clipBottom == clipTop) return;

        uint oldColor = SetTextColor(_dc, colorRef);
        if (oldColor == uint.MaxValue) throw LastError("SetTextColor failed.");
        int oldMode = SetBkMode(_dc, 1);
        if (oldMode == 0)
        {
            SetTextColor(_dc, oldColor);
            throw LastError("SetBkMode(TRANSPARENT) failed.");
        }
        var clip = new NativeRect { Left = clipLeft, Top = clipTop, Right = clipRight, Bottom = clipBottom };
        uint oldAlignment = SetTextAlign(_dc, 24); // TA_BASELINE | TA_LEFT | TA_NOUPDATECP
        if (oldAlignment == uint.MaxValue)
        {
            SetBkMode(_dc, oldMode);
            SetTextColor(_dc, oldColor);
            throw LastError("SetTextAlign(TA_BASELINE) failed.");
        }
        try
        {
            foreach (GdiTextProofRun.Item item in run.Items)
            {
                ScriptAnalysis analysis = item.Analysis;
                int hr = ScriptTextOut(_dc, ref _scriptCache, checked(x + item.XOffset), baselineY, EtoClipped,
                    ref clip, ref analysis, 0, 0, item.Glyphs, item.Glyphs.Length,
                    item.Advances, null, item.Offsets);
                if (hr < 0) throw new InvalidOperationException($"ScriptTextOut failed with HRESULT 0x{hr:X8}.");
            }
        }
        finally
        {
            SetBkMode(_dc, oldMode);
            SetTextColor(_dc, oldColor);
            SetTextAlign(_dc, oldAlignment);
        }
    }

    internal void Clear()
    {
        CheckThreadAndLive();
        if (!GdiFlush()) throw new InvalidOperationException("GdiFlush failed before clearing the proof DIB.");
        unsafe { new Span<byte>((void*)_pixels, checked(Width * Height * 4)).Clear(); }
    }

    internal void FillPixels(int left, int top, int right, int bottom, uint colour)
    {
        CheckThreadAndLive();
        if (left < 0 || top < 0 || right > Width || bottom > Height || right < left || bottom < top)
            throw new ArgumentOutOfRangeException(nameof(left), "Pixel rectangle must be ordered and inside the proof DIB.");
        if (!GdiFlush()) throw new InvalidOperationException("GdiFlush failed before editing the proof DIB.");
        unsafe
        {
            for (int y = top; y < bottom; y++)
                new Span<uint>((void*)(_pixels + checked((y * Width + left) * sizeof(uint))), right - left).Fill(colour);
        }
    }

    internal uint[] ReadPixels()
    {
        CheckThreadAndLive();
        var result = new uint[checked(Width * Height)];
        if (!GdiFlush()) throw new InvalidOperationException("GdiFlush failed before reading the proof DIB.");
        unsafe { new ReadOnlySpan<uint>((void*)_pixels, result.Length).CopyTo(result); }
        return result;
    }

    internal static int LiveGdiObjects()
    {
        using Process process = Process.GetCurrentProcess();
        return checked((int)GetGuiResources(process.Handle, 0));
    }

    public void Dispose()
    {
        if (_disposed) return;
        CheckThread();
        _disposed = true;
        int cacheResult = _scriptCache == 0 ? 0 : ScriptFreeCache(ref _scriptCache);
        ReleaseConstructionResources();
        GC.SuppressFinalize(this);
        if (cacheResult < 0) throw new InvalidOperationException($"ScriptFreeCache failed with HRESULT 0x{cacheResult:X8}.");
    }

    private void ShapeCore(GdiTextProofRun run)
    {
        int chars = run.Text.Length;
        int maxItems = Math.Max(2, chars);
        var items = new ScriptItem[checked(maxItems + 1)];
        if (ScriptItemize(run.Text, chars, maxItems, IntPtr.Zero, IntPtr.Zero, items, out int itemCount) < 0)
            throw new InvalidOperationException("ScriptItemize failed for the bounded Latin proof run.");
        if (itemCount < 0 || itemCount > maxItems) throw new InvalidOperationException("ScriptItemize returned an item count outside the proof bounds.");
        var output = new List<GdiTextProofRun.Item>();
        var prepared = new List<PreparedGlyph>();
        var positions = new int[chars + 1];
        int xOffset = 0;
        for (int itemIndex = 0; itemIndex < itemCount; itemIndex++)
        {
            int start = items[itemIndex].CharPosition;
            int end = items[itemIndex + 1].CharPosition;
            int itemChars = end - start;
            if (itemChars <= 0) continue;
            ScriptAnalysis analysis = items[itemIndex].Analysis;
            if ((analysis.ScriptAndFlags & (1 << 10)) != 0) throw new NotSupportedException("RTL shaping is outside this Latin proof helper.");
            int capacity = Math.Min(MaxGlyphCount, checked(itemChars * 3 / 2 + 16));
            var glyphs = new ushort[capacity];
            var logicalClusters = new ushort[itemChars];
            var visualAttributes = new ScriptVisAttr[capacity];
            int hr = ScriptShape(_dc, ref _scriptCache, run.Text.Substring(start, itemChars), itemChars,
                capacity, ref analysis, glyphs, logicalClusters, visualAttributes, out int glyphCount);
            if (hr < 0) throw new InvalidOperationException($"ScriptShape failed with HRESULT 0x{hr:X8}.");
            if (glyphCount < 0 || glyphCount > capacity || glyphCount > MaxGlyphCount)
                throw new InvalidOperationException("ScriptShape returned a glyph count outside the proof bounds.");
            Array.Resize(ref glyphs, glyphCount);
            Array.Resize(ref visualAttributes, glyphCount);
            var advances = new int[glyphCount];
            var offsets = new ScriptGoOffset[glyphCount];
            hr = ScriptPlace(_dc, ref _scriptCache, glyphs, glyphCount, visualAttributes, ref analysis,
                advances, offsets, out _);
            if (hr < 0) throw new InvalidOperationException($"ScriptPlace failed with HRESULT 0x{hr:X8}.");
            int itemWidth = advances.Sum();

            positions[start] = xOffset;
            for (int boundary = 1; boundary < itemChars; boundary++)
            {
                if (ScriptCPtoX(boundary, 0, itemChars, glyphCount, logicalClusters, visualAttributes,
                    advances, ref analysis, out int position) < 0)
                    throw new InvalidOperationException("ScriptCPtoX failed for a Latin source boundary.");
                positions[start + boundary] = checked(xOffset + position);
            }
            positions[end] = checked(xOffset + itemWidth);

            var glyphSources = new int[glyphCount];
            Array.Fill(glyphSources, -1);
            for (int charIndex = 0; charIndex < itemChars; charIndex++)
            {
                ushort clusterGlyph = logicalClusters[charIndex];
                if (clusterGlyph < glyphCount && glyphSources[clusterGlyph] < 0) glyphSources[clusterGlyph] = start + charIndex;
            }
            int lastSource = start;
            double toLogical = 96d / Dpi;
            for (int glyphIndex = 0; glyphIndex < glyphCount; glyphIndex++)
            {
                if (glyphSources[glyphIndex] >= 0) lastSource = glyphSources[glyphIndex];
                prepared.Add(new PreparedGlyph(glyphs[glyphIndex], advances[glyphIndex] * toLogical, 0,
                    offsets[glyphIndex].Du * toLogical, offsets[glyphIndex].Dv * toLogical,
                    lastSource, 0, 0, _logicalFontSize));
            }
            output.Add(new GdiTextProofRun.Item(analysis, glyphs, advances, offsets, xOffset));
            xOffset = checked(xOffset + itemWidth);
        }
        positions[chars] = xOffset;
        run.Initialise(output, positions, xOffset, prepared);
    }

    private string GetSelectedFace()
    {
        CheckThreadAndLive();
        var face = new StringBuilder(32);
        if (GetTextFaceW(_dc, face.Capacity, face) == 0) throw LastError("GetTextFaceW failed for the selected proof font.");
        return face.ToString();
    }

    private void CheckThreadAndLive()
    {
        CheckThread();
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    private void CheckThread()
    {
        if (Environment.CurrentManagedThreadId != _threadId)
            throw new InvalidOperationException("GDI proof surfaces and their runs are confined to their creating thread.");
    }

    private static void ValidateLatinText(string text)
    {
        foreach (char c in text)
        {
            if (c is '\t' or '\r' or '\n' || char.IsControl(c))
                throw new NotSupportedException("Tabs, line breaks and control characters must be split or masked by the fixture.");
            if (char.IsSurrogate(c)) throw new NotSupportedException("Non-BMP text is outside this Latin proof helper.");
            if (c is >= '\u0590' and <= '\u08ff' or >= '\ufb1d' and <= '\ufefc')
                throw new NotSupportedException("RTL text is outside this Latin proof helper.");
        }
    }

    private void ReleaseConstructionResources()
    {
        if (_dc != 0)
        {
            if (_oldFont != 0 && _oldFont != -1) SelectObject(_dc, _oldFont);
            if (_font != 0) DeleteObject(_font);
            if (_oldBitmap != 0 && _oldBitmap != -1) SelectObject(_dc, _oldBitmap);
            if (_bitmap != 0) DeleteObject(_bitmap);
            DeleteDC(_dc);
        }
    }

    private static Win32Exception LastError(string message) => new(Marshal.GetLastPInvokeError(), message);

    [StructLayout(LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private struct LogFont
    {
        internal int Height, Width, Escapement, Orientation, Weight;
        internal byte Italic, Underline, StrikeOut, CharSet, OutPrecision, ClipPrecision, Quality, PitchAndFamily;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] internal string FaceName;
    }
    [StructLayout(LayoutKind.Sequential)] private struct BitmapInfo { internal BitmapInfoHeader Header; internal uint Colors; }
    [StructLayout(LayoutKind.Sequential)] private struct BitmapInfoHeader
    {
        internal uint Size; internal int Width, Height; internal ushort Planes, BitCount; internal uint Compression, SizeImage;
        internal int XPelsPerMeter, YPelsPerMeter; internal uint ColorsUsed, ColorsImportant;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)] private struct TextMetric
    {
        internal int Height, Ascent, Descent, InternalLeading, ExternalLeading, AveCharWidth, MaxCharWidth, Weight, Overhang;
        internal int DigitizedAspectX, DigitizedAspectY;
        internal ushort FirstChar, LastChar, DefaultChar, BreakChar;
        internal byte Italic, Underlined, StruckOut, PitchAndFamily, CharSet;
    }
    [StructLayout(LayoutKind.Sequential)] internal struct ScriptAnalysis { internal ushort ScriptAndFlags, State; }
    [StructLayout(LayoutKind.Sequential)] private struct ScriptItem { internal int CharPosition; internal ScriptAnalysis Analysis; }
    [StructLayout(LayoutKind.Sequential)] internal struct ScriptVisAttr { internal ushort Value; }
    [StructLayout(LayoutKind.Sequential)] internal struct ScriptGoOffset { internal int Du, Dv; }
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { internal int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct ScriptABC { internal int A; internal uint B; internal int C; }

    [DllImport("gdi32.dll", SetLastError = true)] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern nint CreateDIBSection(nint dc, ref BitmapInfo info, uint usage, out nint bits, nint section, uint offset);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint CreateFontIndirectW(ref LogFont font);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)] private static extern bool GetTextMetricsW(nint dc, out TextMetric metrics);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern uint SetTextColor(nint dc, uint color);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern int SetBkMode(nint dc, int mode);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern uint SetTextAlign(nint dc, uint align);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)] private static extern int GetTextFaceW(nint dc, int count, StringBuilder face);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
    [DllImport("user32.dll", SetLastError = true)] private static extern uint GetGuiResources(nint process, uint flags);

    [DllImport("usp10.dll", CharSet = CharSet.Unicode)] private static extern int ScriptItemize(string text, int chars, int maxItems, nint control, nint state, [Out] ScriptItem[] items, out int itemCount);
    [DllImport("usp10.dll", CharSet = CharSet.Unicode)] private static extern int ScriptShape(nint dc, ref nint cache, string text, int chars, int maxGlyphs, ref ScriptAnalysis analysis, [Out] ushort[] glyphs, [Out] ushort[] clusters, [Out] ScriptVisAttr[] attributes, out int glyphCount);
    [DllImport("usp10.dll")] private static extern int ScriptPlace(nint dc, ref nint cache, [In] ushort[] glyphs, int glyphCount, [In] ScriptVisAttr[] attributes, ref ScriptAnalysis analysis, [Out] int[] advances, [Out] ScriptGoOffset[] offsets, out ScriptABC abc);
    [DllImport("usp10.dll")] private static extern int ScriptCPtoX(int cp, int trailing, int chars, int glyphCount, [In] ushort[] clusters, [In] ScriptVisAttr[] attributes, [In] int[] advances, ref ScriptAnalysis analysis, out int x);
    [DllImport("usp10.dll", CharSet = CharSet.Unicode)] private static extern int ScriptTextOut(nint dc, ref nint cache, int x, int y, int options, ref NativeRect clip, ref ScriptAnalysis analysis, nint reserved, int reserved2, [In] ushort[] glyphs, int glyphCount, [In] int[] advances, [In, Optional] int[]? justification, [In] ScriptGoOffset[] offsets);
    [DllImport("usp10.dll")] private static extern int ScriptFreeCache(ref nint cache);
}

internal sealed class GdiTextProofRun
{
    private readonly GdiTextProofSurface _owner;
    internal string Text { get; }
    internal int Width { get; private set; }
    internal IReadOnlyList<int> Positions { get; private set; } = Array.Empty<int>();
    internal IReadOnlyList<PreparedGlyph> Glyphs { get; private set; } = Array.Empty<PreparedGlyph>();
    internal IReadOnlyList<Item> Items { get; private set; } = Array.Empty<Item>();

    internal GdiTextProofRun(GdiTextProofSurface owner, string text) => (_owner, Text) = (owner, text);
    internal void Initialise(IReadOnlyList<Item> items, int[] positions, int width, IReadOnlyList<PreparedGlyph> glyphs)
    {
        Items = Array.AsReadOnly(items.ToArray());
        Positions = Array.AsReadOnly(positions);
        Width = width;
        Glyphs = Array.AsReadOnly(glyphs.ToArray());
    }
    internal void CheckUsable(GdiTextProofSurface owner)
    {
        if (!ReferenceEquals(owner, _owner)) throw new ArgumentException("Shaped run belongs to a different GDI proof surface.");
    }
    internal readonly record struct Item( GdiTextProofSurface.ScriptAnalysis Analysis, ushort[] Glyphs,
        int[] Advances, GdiTextProofSurface.ScriptGoOffset[] Offsets, int XOffset);
}
