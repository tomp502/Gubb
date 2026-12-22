using System.ComponentModel;
using System.Runtime.InteropServices;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Platform.Win32;
using Gubb.Styling;
using Gubb.TextLayout;

namespace Gubb.Hosting.Win32;

internal delegate int ScriptFreeCacheOperation(ref nint cache);

internal sealed class GdiTextNativeOperations
{
    internal Func<nint, nint> CreateCompatibleDC { get; init; } = NativeMethods.CreateCompatibleDC;
    internal Func<nint, bool> DeleteObject { get; init; } = NativeMethods.DeleteObject;
    internal Func<nint, bool> DeleteDC { get; init; } = NativeMethods.DeleteDC;
    internal ScriptFreeCacheOperation ScriptFreeCache { get; init; } = GdiTextShapingProvider.FreeScriptCache;
}

// Owner-thread Uniscribe shaping and replay. The compatible DC and all native caches live with the session.
internal sealed class GdiTextShapingProvider : ITextShapingProvider
{
    private const int MaximumFaces = 32;
    private const int MaximumFontEntries = 64;
    private const int MaximumShapeCacheEntries = 2048;
    private const int ShapeCacheTextLength = 16;
    private const int ReplayBatchSize = 2048;
    private const int RtlFlag = 1 << 10;
    private const int ScriptNotInFont = unchecked((int)0x80040200);
    private const int MaximumScriptChunkLength = 30_000;
    private readonly int _threadId = Environment.CurrentManagedThreadId;
    private nint _dc;
    private readonly GdiTextNativeOperations _native;
    private readonly GdiFontFamilyResolver _families;
    private readonly Dictionary<(string? Family, FontWeight Weight), int> _faceIds = new(FaceKeyComparer.Instance);
    private readonly List<Face> _faces = [];
    private readonly Dictionary<FontKey, FontEntry> _fonts = [];
    private readonly Queue<FontKey> _fontOrder = [];
    private readonly Dictionary<Analysis, ushort> _analysisIds = [];
    private readonly List<Analysis> _analyses = [default];
    private readonly Dictionary<ShapeKey, ShapedText> _shapeCache = [];
    private readonly Queue<ShapeKey> _shapeOrder = [];
    private object? _familyRequestIdentity;
    private readonly ushort[] _drawGlyphs = new ushort[ReplayBatchSize];
    private readonly int[] _drawAdvances = new int[ReplayBatchSize];
    private readonly ScriptGoOffset[] _drawOffsets = new ScriptGoOffset[ReplayBatchSize];
    private uint _dpi = 96;
    private bool _disposed;

    // The caller supplies a compatible reference DC; this provider owns its private compatible DC.
    internal GdiTextShapingProvider(nint referenceDc, GdiFontFamilyResolver families, GdiTextNativeOperations? native = null)
    {
        if (referenceDc == 0) throw new ArgumentException("A compatible reference DC is required.", nameof(referenceDc));
        _families = families ?? throw new ArgumentNullException(nameof(families));
        _native = native ?? new GdiTextNativeOperations();
        _dc = _native.CreateCompatibleDC(referenceDc);
        if (_dc == 0) throw LastError("CreateCompatibleDC failed for native text shaping.");
    }

    internal void SetDpi(uint dpi)
    {
        VerifyAccess();
        _dpi = dpi == 0 ? 96 : dpi;
    }

    internal object? ExchangeFamilyRequestIdentity(object? identity)
    {
        VerifyAccess();
        object? previous = _familyRequestIdentity;
        _familyRequestIdentity = identity;
        return previous;
    }

    internal void ProcessSystemTextSettingsChange()
    {
        VerifyAccess();
        Exception? failure = null;
        foreach ((FontKey key, FontEntry font) in _fonts.ToArray())
        {
            try
            {
                int cacheResult = font.ScriptCache == 0 ? 0 : _native.ScriptFreeCache(ref font.ScriptCache);
                if (cacheResult < 0)
                    failure = Combine(failure, ScriptCacheFailure("ScriptFreeCache failed while refreshing native text settings.", cacheResult));
                if (font.ScriptCache == 0 && font.Handle != 0 && !_native.DeleteObject(font.Handle))
                    failure = Combine(failure, LastError("DeleteObject failed while refreshing native text settings."));
                else if (font.ScriptCache == 0 && font.Handle != 0)
                    font.Handle = 0;
                if (font.ScriptCache == 0 && font.Handle == 0) _fonts.Remove(key);
            }
            catch (Exception error) { failure = Combine(failure, error); }
        }

        FontKey[] priorFontOrder = _fontOrder.ToArray();
        _fontOrder.Clear();
        var ordered = new HashSet<FontKey>();
        foreach (FontKey key in priorFontOrder)
            if (_fonts.ContainsKey(key) && ordered.Add(key)) _fontOrder.Enqueue(key);
        foreach (FontKey key in _fonts.Keys)
            if (ordered.Add(key)) _fontOrder.Enqueue(key);
        _shapeCache.Clear();
        _shapeOrder.Clear();
        if (failure is not null) throw failure;
    }

    internal nint MeasurementDeviceContext
    {
        get { VerifyAccess(); return _dc; }
    }
    internal bool IsReleased => _dc == 0 && _fonts.Count == 0;

    internal IReadOnlyList<string> GetSupportedTextEditorFontFamilies()
    {
        VerifyAccess();
        return _families.EnumerateRepresentableFamilies(_dc);
    }

    internal bool TryPrepareTextEditorFontFamily(string family, double fontSize, FontWeight weight, bool needsBold,
        out string? canonicalFamily, out string? error)
    {
        VerifyAccess();
        ArgumentNullException.ThrowIfNull(family);
        canonicalFamily = null;
        error = null;
        double requestedSize26 = Math.Round(fontSize * 64d, MidpointRounding.AwayFromZero);
        if (!double.IsFinite(fontSize) || requestedSize26 < 1 || requestedSize26 > int.MaxValue)
        {
            error = "The TextEditor font size is outside the GDI shaping range.";
            return false;
        }
        string? resolvedFamily = _families.ResolveRepresentableFamily(_dc, family);
        if (resolvedFamily is null)
        {
            error = $"The GDI renderer does not report '{family}' as an available text family.";
            return false;
        }

        FontWeight[] requiredWeights = needsBold && weight == FontWeight.Normal
            ? [FontWeight.Normal, FontWeight.Bold] : [weight];
        int newFaces = requiredWeights.Count(required => !_faceIds.ContainsKey((resolvedFamily, required)));
        if (_faces.Count + newFaces > MaximumFaces)
        {
            error = $"The GDI text session uses {_faces.Count} of 32 retained font faces; selecting '{resolvedFamily}' needs {newFaces} new face(s).";
            return false;
        }

        try
        {
            int size = (int)requestedSize26;
            foreach (FontWeight required in requiredWeights)
            {
                int faceId = ResolveExactFaceId(resolvedFamily, required);
                ShapeResolved(" ", size, faceId);
            }
            canonicalFamily = resolvedFamily;
            return true;
        }
        catch (NotSupportedException refusal)
        {
            error = refusal.Message;
            return false;
        }
    }

    private int ResolveExactFaceId(string canonicalFamily, FontWeight weight)
    {
        if (!_families.IsFamilyAvailable(_dc, canonicalFamily))
            throw new NotSupportedException($"The GDI font family '{canonicalFamily}' is no longer available.");
        var key = (canonicalFamily, weight);
        if (_faceIds.TryGetValue(key, out int existing)) return existing;
        if (_faces.Count == MaximumFaces)
            throw new NotSupportedException("A GDI text session can retain at most 32 resolved font faces.");
        int id = _faces.Count + 1;
        _faces.Add(new Face(canonicalFamily, weight));
        _faceIds.Add(key, id);
        return id;
    }

    internal void AdoptFontForCleanupCheck(nint handle, nint scriptCache)
    {
        VerifyOwnerThread();
        if (handle == 0) throw new ArgumentException("A font handle is required.", nameof(handle));
        var key = new FontKey(-_fonts.Count - 1, 1, 96);
        _fonts.Add(key, new FontEntry(handle) { ScriptCache = scriptCache });
    }

    public int ResolveFaceId(string? fontFamily, FontWeight weight = FontWeight.Normal)
    {
        VerifyAccess();
        if (!Enum.IsDefined(weight)) throw new ArgumentOutOfRangeException(nameof(weight));
        string? resolved = _families.Resolve(_dc, fontFamily, _familyRequestIdentity);
        var key = (resolved, weight);
        if (_faceIds.TryGetValue(key, out int face)) return face;
        if (_faces.Count == MaximumFaces)
            throw new NotSupportedException("A GDI text session can retain at most 32 resolved font faces.");
        int id = _faces.Count + 1;
        _faces.Add(new Face(resolved, weight));
        _faceIds.Add(key, id);
        return id;
    }

    public ShapedText Shape(string text, int size26Dot6, string? fontFamily = null, FontWeight weight = FontWeight.Normal)
    {
        VerifyText(text, size26Dot6);
        return ShapeResolved(text, size26Dot6, ResolveFaceId(fontFamily, weight));
    }

    public ShapedText ShapeLeftToRight(string text, int size26Dot6, string? fontFamily = "JetBrains Mono", FontWeight weight = FontWeight.Normal)
    {
        VerifyText(text, size26Dot6);
        return ShapeResolved(text, size26Dot6, ResolveFaceId(fontFamily, weight));
    }

    public ShapedText ShapeResolved(string text, int size26Dot6, int faceId)
    {
        VerifyAccess();
        VerifyText(text, size26Dot6);
        if (faceId <= 0 || faceId > _faces.Count) throw new ArgumentOutOfRangeException(nameof(faceId));
        var key = new ShapeKey(text, size26Dot6, faceId, _dpi);
        if (_shapeCache.TryGetValue(key, out ShapedText? cached)) return cached;
        FontEntry font = GetFont(faceId, size26Dot6);
        ShapedText shaped = ShapeCore(text, size26Dot6, faceId, font);
        if (text.Length <= ShapeCacheTextLength)
        {
            if (_shapeCache.Count == MaximumShapeCacheEntries)
                _shapeCache.Remove(_shapeOrder.Dequeue());
            _shapeCache.Add(key, shaped);
            _shapeOrder.Enqueue(key);
        }
        return shaped;
    }

    internal void DrawGlyphs(nint targetDc, uint dpi, ReadOnlySpan<PreparedGlyph> glyphs,
        double absoluteX, double baselineY, RgbColor colour)
    {
        VerifyAccess();
        if (targetDc == 0) throw new ArgumentException("A target DC is required.", nameof(targetDc));
        if (!double.IsFinite(absoluteX) || !double.IsFinite(baselineY)) throw new ArgumentOutOfRangeException(nameof(absoluteX));
        if (glyphs.IsEmpty) return;
        dpi = dpi == 0 ? 96 : dpi;
        uint oldColour = NativeMethods.SetTextColor(targetDc, ToColour(colour));
        if (oldColour == uint.MaxValue) throw LastError("SetTextColor failed before native text replay.");
        int oldMode = NativeMethods.SetBkMode(targetDc, NativeMethods.Transparent);
        if (oldMode == 0)
        {
            NativeMethods.SetTextColor(targetDc, oldColour);
            throw LastError("SetBkMode(TRANSPARENT) failed before native text replay.");
        }
        uint oldAlignment = SetTextAlign(targetDc, 24); // TA_BASELINE | TA_LEFT | TA_NOUPDATECP
        if (oldAlignment == uint.MaxValue)
        {
            NativeMethods.SetBkMode(targetDc, oldMode);
            NativeMethods.SetTextColor(targetDc, oldColour);
            throw LastError("SetTextAlign(TA_BASELINE) failed before native text replay.");
        }

        try
        {
            int cursor = 0;
            double currentX = absoluteX;
            while (cursor < glyphs.Length)
            {
                if (!glyphs[cursor].HasGlyph) { currentX += glyphs[cursor].XAdvance; cursor++; continue; }
                PreparedGlyph first = glyphs[cursor];
                int face = first.FaceId;
                int size = LogicalSize26(first.LogicalFontSize);
                ushort analysisSlot = (ushort)(first.Index >> 16);
                if (analysisSlot == 0) throw new InvalidOperationException("A native glyph has no retained SCRIPT_ANALYSIS identity.");
                FontEntry font = GetFont(face, size, dpi);
                int x = Pixel(currentX, dpi);
                int baseline = Pixel(baselineY, dpi);
                SelectFont(targetDc, font.Handle, out nint oldFont);
                try
                {
                    while (cursor < glyphs.Length)
                    {
                        PreparedGlyph item = glyphs[cursor];
                        if (!item.HasGlyph || item.FaceId != face || LogicalSize26(item.LogicalFontSize) != size ||
                            (ushort)(item.Index >> 16) != analysisSlot) break;
                        int end = cursor + 1;
                        while (end < glyphs.Length && end - cursor < ReplayBatchSize)
                        {
                            PreparedGlyph next = glyphs[end];
                            if (!next.HasGlyph || next.FaceId != face || LogicalSize26(next.LogicalFontSize) != size ||
                                (ushort)(next.Index >> 16) != analysisSlot) break;
                            end++;
                        }
                        int count = end - cursor;
                        for (int i = 0; i < count; i++)
                        {
                            PreparedGlyph glyph = glyphs[cursor + i];
                            _drawGlyphs[i] = checked((ushort)(glyph.Index & ushort.MaxValue));
                            _drawAdvances[i] = Pixel(glyph.XAdvance, dpi);
                            _drawOffsets[i] = new ScriptGoOffset(Pixel(glyph.XOffset, dpi), Pixel(glyph.YOffset, dpi));
                            currentX += glyph.XAdvance;
                        }
                        Analysis analysis = _analyses[analysisSlot];
                        int hr = ScriptTextOut(targetDc, ref font.ScriptCache, x, baseline, 0, 0,
                            ref analysis, 0, 0, _drawGlyphs, count, _drawAdvances, null, _drawOffsets);
                        if (hr < 0) throw new InvalidOperationException($"ScriptTextOut failed with HRESULT 0x{hr:X8}.");
                        for (int i = 0; i < count; i++) x = checked(x + _drawAdvances[i]);
                        cursor = end;
                    }
                }
                finally { RestoreFont(targetDc, oldFont); }
            }
        }
        finally
        {
            NativeMethods.SetBkMode(targetDc, oldMode);
            NativeMethods.SetTextColor(targetDc, oldColour);
            SetTextAlign(targetDc, oldAlignment);
        }
    }

    private ShapedText ShapeCore(string text, int size26Dot6, int faceId, FontEntry font)
    {
        SelectFont(_dc, font.Handle, out nint oldFont);
        try
        {
            TextMetric metrics = GetTextMetrics();
            double toLogical = 96d / _dpi;
            if (text.Length == 0)
                return new ShapedText(metrics.Ascent * (float)toLogical, -metrics.Descent * (float)toLogical,
                    metrics.ExternalLeading * (float)toLogical, []);

            var output = new List<ShapedGlyph>(text.Length);
            for (int chunkStart = 0; chunkStart < text.Length;)
            {
                int chunkEnd = chunkStart;
                bool oversizedElement = false;
                while (chunkEnd < text.Length)
                {
                    int elementLength = System.Globalization.StringInfo.GetNextTextElementLength(text, chunkEnd);
                    if (chunkEnd > chunkStart && chunkEnd + elementLength - chunkStart > MaximumScriptChunkLength) break;
                    if (chunkEnd == chunkStart && elementLength > MaximumScriptChunkLength) oversizedElement = true;
                    chunkEnd += elementLength;
                }
                if (oversizedElement)
                    AppendFallback(text.AsSpan(chunkStart, chunkEnd - chunkStart), chunkStart);
                else
                    ShapeChunk(text.Substring(chunkStart, chunkEnd - chunkStart), chunkStart);
                chunkStart = chunkEnd;
            }
            return new ShapedText(metrics.Ascent * (float)toLogical, -metrics.Descent * (float)toLogical,
                metrics.ExternalLeading * (float)toLogical, output.ToArray());

            void ShapeChunk(string chunk, int sourceBase)
            {
                int maxItems = Math.Max(2, checked(chunk.Length + 1));
                var items = new ScriptItem[checked(maxItems + 1)];
                int itemResult = ScriptItemize(chunk, chunk.Length, maxItems, 0, 0, items, out int itemCount);
                if (itemResult < 0)
                    throw new InvalidOperationException($"ScriptItemize failed with HRESULT 0x{itemResult:X8}.");
                if (itemCount < 1 || itemCount > maxItems || items[0].CharPosition != 0)
                    throw new InvalidOperationException("ScriptItemize returned an invalid item count or start position.");
                int previousPosition = 0;
                for (int itemIndex = 1; itemIndex <= itemCount; itemIndex++)
                {
                    int position = items[itemIndex].CharPosition;
                    if (position <= previousPosition || position > chunk.Length)
                        throw new InvalidOperationException("ScriptItemize returned discontinuous item positions.");
                    previousPosition = position;
                }
                if (previousPosition != chunk.Length)
                    throw new InvalidOperationException("ScriptItemize did not return a terminal item at the end of the chunk.");
                for (int itemIndex = 0; itemIndex < itemCount; itemIndex++)
                {
                    int start = items[itemIndex].CharPosition;
                    int end = items[itemIndex + 1].CharPosition;
                    int charCount = end - start;
                    Analysis analysis = items[itemIndex].Analysis;
                    if ((analysis.ScriptAndFlags & RtlFlag) != 0)
                    {
                        AppendFallback(chunk.AsSpan(start, charCount), sourceBase + start);
                        continue;
                    }
                    int capacity = checked(charCount * 3 / 2 + 16);
                    var nativeGlyphs = new ushort[capacity];
                    var clusters = new ushort[charCount];
                    var attributes = new ScriptVisAttr[capacity];
                    string run = chunk.Substring(start, charCount);
                    int hr = ScriptShape(_dc, ref font.ScriptCache, run, charCount, capacity, ref analysis,
                        nativeGlyphs, clusters, attributes, out int glyphCount);
                    if (hr == ScriptNotInFont)
                    {
                        AppendFallback(chunk.AsSpan(start, charCount), sourceBase + start);
                        continue;
                    }
                    if (hr < 0) throw new InvalidOperationException($"ScriptShape failed with HRESULT 0x{hr:X8}.");
                    if (glyphCount < 0 || glyphCount > capacity)
                        throw new InvalidOperationException("ScriptShape returned a glyph count outside its output buffer.");
                    Array.Resize(ref nativeGlyphs, glyphCount);
                    Array.Resize(ref attributes, glyphCount);
                    var advances = new int[glyphCount];
                    var offsets = new ScriptGoOffset[glyphCount];
                    hr = ScriptPlace(_dc, ref font.ScriptCache, nativeGlyphs, glyphCount, attributes,
                        ref analysis, advances, offsets, out _);
                    if (hr < 0) throw new InvalidOperationException($"ScriptPlace failed with HRESULT 0x{hr:X8}.");
                    ushort slot = GetAnalysisSlot(analysis);
                    var sources = new int[glyphCount];
                    Array.Fill(sources, -1);
                    for (int i = 0; i < charCount; i++)
                    {
                        ushort glyphIndex = clusters[i];
                        if (glyphIndex < glyphCount && sources[glyphIndex] < 0) sources[glyphIndex] = sourceBase + start + i;
                    }
                    int lastSource = sourceBase + start;
                    for (int i = 0; i < glyphCount; i++)
                    {
                        if (sources[i] >= 0) lastSource = sources[i];
                        uint packed = ((uint)slot << 16) | nativeGlyphs[i];
                        output.Add(new ShapedGlyph(packed, advances[i] * (float)toLogical, 0,
                            offsets[i].Du * (float)toLogical, offsets[i].Dv * (float)toLogical, lastSource, faceId));
                    }
                }
            }

            void AppendFallback(ReadOnlySpan<char> unsupported, int sourceStart)
            {
                if (text == "?") throw new NotSupportedException("The selected and system fonts cannot shape the native fallback character.");
                ShapedText fallback = ShapeResolved("?", size26Dot6, faceId);
                string fallbackSource = unsupported.ToString();
                for (int offset = 0; offset < unsupported.Length;)
                {
                    int elementLength = System.Globalization.StringInfo.GetNextTextElementLength(fallbackSource, offset);
                    foreach (ShapedGlyph glyph in fallback.Glyphs)
                        output.Add(glyph with { Cluster = sourceStart + offset });
                    offset += elementLength;
                }
            }
        }
        finally { RestoreFont(_dc, oldFont); }
    }

    private FontEntry GetFont(int faceId, int size26Dot6) => GetFont(faceId, size26Dot6, _dpi);

    private FontEntry GetFont(int faceId, int size26Dot6, uint dpi)
    {
        if (faceId <= 0 || faceId > _faces.Count) throw new ArgumentOutOfRangeException(nameof(faceId));
        var key = new FontKey(faceId, size26Dot6, dpi);
        if (_fonts.TryGetValue(key, out FontEntry? found)) return found;
        if (_fonts.Count == MaximumFontEntries) EvictOldestFont();
        Face face = _faces[faceId - 1];
        NativeMethods.LogFont logFont = face.Family is null ? GetMessageFont(dpi) : new NativeMethods.LogFont
        {
            FaceName = face.Family,
            CharacterSet = 1
        };
        logFont.Height = -ScaleLogicalPixels(size26Dot6 / 64d, dpi);
        logFont.Width = 0;
        logFont.Weight = (int)face.Weight;
        logFont.Quality = 0;
        nint handle = NativeMethods.CreateFontIndirectW(ref logFont);
        if (handle == 0) throw LastError("CreateFontIndirectW failed for native text shaping.");
        var entry = new FontEntry(handle);
        _fonts.Add(key, entry);
        _fontOrder.Enqueue(key);
        return entry;
    }

    private void EvictOldestFont()
    {
        FontKey key = _fontOrder.Peek();
        if (!_fonts.TryGetValue(key, out FontEntry? entry))
        {
            _fontOrder.Dequeue();
            return;
        }
        int cacheResult = entry.ScriptCache == 0 ? 0 : _native.ScriptFreeCache(ref entry.ScriptCache);
        if (cacheResult < 0) throw ScriptCacheFailure("ScriptFreeCache failed while retiring a native font.", cacheResult);
        if (!RetireFontHandle(entry))
            throw LastError("DeleteObject failed while retiring a native font.");
        _fonts.Remove(key);
        _fontOrder.Dequeue();
    }

    private bool RetireFontHandle(FontEntry entry)
    {
        if (entry.Handle == 0) return true;
        if (!_native.DeleteObject(entry.Handle)) return false;
        entry.Handle = 0;
        return true;
    }

    private ushort GetAnalysisSlot(Analysis analysis)
    {
        if (_analysisIds.TryGetValue(analysis, out ushort slot)) return slot;
        if (_analyses.Count > ushort.MaxValue)
            throw new NotSupportedException("The GDI text session exhausted its retained SCRIPT_ANALYSIS identities.");
        slot = checked((ushort)_analyses.Count);
        _analyses.Add(analysis);
        _analysisIds.Add(analysis, slot);
        return slot;
    }

    private TextMetric GetTextMetrics()
    {
        if (!GetTextMetricsW(_dc, out TextMetric metrics)) throw LastError("GetTextMetricsW failed during native text shaping.");
        return metrics;
    }

    internal static TextBaselineMetrics GetSelectedFaceBaseline(nint deviceContext, double toLogical)
    {
        if (!GetTextMetricsW(deviceContext, out TextMetric metrics))
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "GetTextMetricsW failed while measuring control text.");
        double ascent = metrics.Ascent * toLogical;
        double centered = (metrics.Ascent + metrics.ExternalLeading / 2d) * toLogical;
        double lineHeight = (metrics.Ascent + metrics.Descent + metrics.ExternalLeading) * toLogical;
        if (!double.IsFinite(ascent) || ascent <= 0 || !double.IsFinite(centered) || centered <= 0 ||
            !double.IsFinite(lineHeight) || lineHeight <= 0)
            throw new NotSupportedException("The selected GDI font returned invalid text line metrics.");
        return new TextBaselineMetrics(ascent, centered, lineHeight);
    }

    private static NativeMethods.LogFont GetMessageFont(uint dpi)
    {
        NativeMethods.NonClientMetrics metrics = NewMetrics();
        bool found = false;
        try { found = SystemParametersInfoForDpi(NativeMethods.SpiGetNonClientMetrics, metrics.Size, ref metrics, 0, dpi); }
        catch (EntryPointNotFoundException) { }
        if (!found)
        {
            metrics = NewMetrics();
            if (!NativeMethods.SystemParametersInfoW(NativeMethods.SpiGetNonClientMetrics, metrics.Size, ref metrics, 0))
                return new NativeMethods.LogFont { FaceName = "Segoe UI", CharacterSet = 1 };
        }
        return metrics.MessageFont;
    }

    private static NativeMethods.NonClientMetrics NewMetrics()
    {
        var empty = new NativeMethods.LogFont { FaceName = string.Empty };
        return new NativeMethods.NonClientMetrics
        {
            Size = (uint)Marshal.SizeOf<NativeMethods.NonClientMetrics>(),
            CaptionFont = empty, SmallCaptionFont = empty, MenuFont = empty, StatusFont = empty, MessageFont = empty
        };
    }

    private static void SelectFont(nint dc, nint font, out nint previous)
    {
        previous = NativeMethods.SelectObject(dc, font);
        if (previous == 0 || previous == -1) throw LastError("SelectObject failed for a native text font.");
    }

    private static void RestoreFont(nint dc, nint previous)
    {
        nint restored = NativeMethods.SelectObject(dc, previous);
        if (restored == 0 || restored == -1) throw LastError("SelectObject failed while restoring a native text font.");
    }

    private static int ScaleLogicalPixels(double value, uint dpi)
    {
        double pixels = Math.Round(value * dpi / 96d, MidpointRounding.AwayFromZero);
        if (!double.IsFinite(pixels) || pixels > int.MaxValue) throw new ArgumentOutOfRangeException(nameof(value));
        return Math.Max(1, (int)pixels);
    }

    private static int LogicalSize26(double logicalSize)
    {
        double size = Math.Round(logicalSize * 64d, MidpointRounding.AwayFromZero);
        if (!double.IsFinite(size) || size < 1 || size > int.MaxValue) throw new NotSupportedException("The GDI logical font size is outside the supported shaping range.");
        return (int)size;
    }

    private static int Pixel(double logical, uint dpi)
    {
        double physical = Math.Round(logical * dpi / 96d, MidpointRounding.AwayFromZero);
        if (!double.IsFinite(physical) || physical < int.MinValue || physical > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(logical), "Native text coordinates exceed the GDI integer range.");
        return (int)physical;
    }

    private static void VerifyText(string text, int size26Dot6)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (size26Dot6 <= 0) throw new ArgumentOutOfRangeException(nameof(size26Dot6));
        if (text.Length > (int.MaxValue / 2)) throw new NotSupportedException("Text exceeds the native shaping range.");
    }

    private void VerifyAccess()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(GdiTextShapingProvider));
        VerifyOwnerThread();
    }

    private void VerifyOwnerThread()
    {
        if (Environment.CurrentManagedThreadId != _threadId)
            throw new InvalidOperationException("Native text shaping is confined to its creating UI thread.");
    }

    private static uint ToColour(RgbColor colour) => (uint)(colour.R | colour.G << 8 | colour.B << 16);
    private static Win32Exception LastError(string message) => new(Marshal.GetLastPInvokeError(), message);

    public void Dispose()
    {
        VerifyOwnerThread();
        _disposed = true;
        Exception? failure = null;
        foreach ((FontKey key, FontEntry font) in _fonts.ToArray())
        {
            int cacheResult = font.ScriptCache == 0 ? 0 : _native.ScriptFreeCache(ref font.ScriptCache);
            if (cacheResult < 0)
                failure = Combine(failure, ScriptCacheFailure("ScriptFreeCache failed while disposing a native font.", cacheResult));
            if (font.ScriptCache == 0 && font.Handle != 0 && !_native.DeleteObject(font.Handle))
                failure = Combine(failure, LastError("DeleteObject failed while disposing a native font."));
            else if (font.ScriptCache == 0 && font.Handle != 0)
                font.Handle = 0;
            if (font.ScriptCache == 0 && font.Handle == 0) _fonts.Remove(key);
        }
        if (_dc != 0)
        {
            if (!_native.DeleteDC(_dc)) failure = Combine(failure, LastError("DeleteDC failed while disposing native text shaping."));
            else _dc = 0;
        }
        if (failure is not null) throw failure;
    }

    private static Exception Combine(Exception? first, Exception next) => first is null ? next : new AggregateException(first, next);
    internal static int FreeScriptCache(ref nint cache) => ScriptFreeCache(ref cache);
    private static COMException ScriptCacheFailure(string message, int hresult) => new(message, hresult);

    private sealed record Face(string? Family, FontWeight Weight);
    private sealed class FaceKeyComparer : IEqualityComparer<(string? Family, FontWeight Weight)>
    {
        internal static FaceKeyComparer Instance { get; } = new();

        public bool Equals((string? Family, FontWeight Weight) x, (string? Family, FontWeight Weight) y) =>
            x.Weight == y.Weight && StringComparer.OrdinalIgnoreCase.Equals(x.Family, y.Family);

        public int GetHashCode((string? Family, FontWeight Weight) value) =>
            HashCode.Combine(value.Family is null ? 0 : StringComparer.OrdinalIgnoreCase.GetHashCode(value.Family), value.Weight);
    }
    private sealed class FontEntry(nint handle) { internal nint Handle { get; set; } = handle; internal nint ScriptCache; }
    private readonly record struct FontKey(int FaceId, int Size26Dot6, uint Dpi);
    private readonly record struct ShapeKey(string Text, int Size26Dot6, int FaceId, uint Dpi);
    [StructLayout(LayoutKind.Sequential)] private readonly record struct Analysis(ushort ScriptAndFlags, ushort State);
    [StructLayout(LayoutKind.Sequential)] private struct ScriptItem { internal int CharPosition; internal Analysis Analysis; }
    [StructLayout(LayoutKind.Sequential)] private struct ScriptVisAttr { internal ushort Value; }
    [StructLayout(LayoutKind.Sequential)] private readonly record struct ScriptGoOffset(int Du, int Dv);
    [StructLayout(LayoutKind.Sequential)] private struct ScriptABC { internal int A; internal uint B; internal int C; }
    [StructLayout(LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)] private struct TextMetric
    {
        internal int Height, Ascent, Descent, InternalLeading, ExternalLeading, AveCharWidth, MaxCharWidth, Weight, Overhang;
        internal int DigitizedAspectX, DigitizedAspectY;
        internal ushort FirstChar, LastChar, DefaultChar, BreakChar;
        internal byte Italic, Underlined, StruckOut, PitchAndFamily, CharSet;
    }

    [DllImport("usp10.dll", CharSet = CharSet.Unicode)] private static extern int ScriptItemize(string text, int chars,
        int maxItems, nint control, nint state, [Out] ScriptItem[] items, out int itemCount);
    [DllImport("usp10.dll", CharSet = CharSet.Unicode)] private static extern int ScriptShape(nint dc, ref nint cache,
        string text, int chars, int maxGlyphs, ref Analysis analysis, [Out] ushort[] glyphs, [Out] ushort[] clusters,
        [Out] ScriptVisAttr[] attributes, out int glyphCount);
    [DllImport("usp10.dll")] private static extern int ScriptPlace(nint dc, ref nint cache, [In] ushort[] glyphs,
        int glyphCount, [In] ScriptVisAttr[] attributes, ref Analysis analysis, [Out] int[] advances,
        [Out] ScriptGoOffset[] offsets, out ScriptABC abc);
    [DllImport("usp10.dll")] private static extern int ScriptTextOut(nint dc, ref nint cache, int x, int y,
        int options, nint clip, ref Analysis analysis, nint reserved, int reserved2, [In] ushort[] glyphs,
        int glyphCount, [In] int[] advances, [In, Optional] int[]? justification, [In] ScriptGoOffset[] offsets);
    [DllImport("usp10.dll")] private static extern int ScriptFreeCache(ref nint cache);
    [DllImport("gdi32.dll", EntryPoint = "GetTextMetricsW", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetTextMetricsW(nint dc, out TextMetric metrics);
    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoForDpi", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SystemParametersInfoForDpi(uint action,
        uint parameter, ref NativeMethods.NonClientMetrics metrics, uint update, uint dpi);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern uint SetTextAlign(nint dc, uint alignment);
}
