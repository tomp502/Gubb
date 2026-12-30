using System.Runtime.InteropServices;
using Gubb.Styling;
using HarfBuzzSharp;
using Gubb.TextLayout;

namespace Gubb.Rendering.Text;

internal sealed record GlyphBitmap(int Width, int Height, int Left, int Top, byte[] Coverage);

// Only shaping and grayscale raster data cross this replaceable internal boundary.
internal interface ITextProvider : ITextShapingProvider
{
    GlyphBitmap Rasterize(uint glyph, int size26Dot6, int faceId = 0, bool italic = false);
    IReadOnlyList<string> GetSupportedTextEditorFontFamilies() => Array.AsReadOnly(Array.Empty<string>());
}

internal sealed unsafe class HarfBuzzFreeTypeTextProvider : ITextProvider
{
    internal static bool IsJetBrainsMonoFaceId(int faceId) => faceId is 1 or 4;
    private sealed record FaceDefinition(int Id, int Family, FontWeight Weight, string? ResourceName, string? FileName);

    private static readonly FaceDefinition[] FaceDefinitions =
    [
        new(0, 0, FontWeight.Normal, "Gubb.Rendering.Text.NotoSans-Regular.ttf", null),
        new(1, 1, FontWeight.Normal, "Gubb.Rendering.Text.JetBrainsMonoNL-Regular.ttf", null),
        new(2, 2, FontWeight.Normal, null, "segoeui.ttf"),
        new(3, 0, FontWeight.Bold, "Gubb.Rendering.Text.NotoSans-Bold.ttf", null),
        new(4, 1, FontWeight.Bold, "Gubb.Rendering.Text.JetBrainsMonoNL-Bold.ttf", null),
        new(5, 2, FontWeight.Bold, null, "segoeuib.ttf"),
        new(6, 2, new FontWeight(600), null, "seguisb.ttf"),
        new(7, 2, new FontWeight(300), null, "segoeuil.ttf"),
        new(8, 2, new FontWeight(350), null, "segoeuisl.ttf"),
        new(9, 2, new FontWeight(900), null, "seguibl.ttf")
    ];
    private static readonly Lazy<(Dictionary<int, string?> Paths, Dictionary<int, FaceDefinition[]> Families)> AvailableFaces =
        new(FindAvailableFaces);
    private nint _library;
    private nint _face;
    private nint _fontBytes;
    private Blob? _blob;
    private Face? _shapingFace;
    private Font? _font;
    private readonly int _faceId;
    private readonly Dictionary<int, HarfBuzzFreeTypeTextProvider> _faces = [];
    private readonly Dictionary<int, string?> _availableFacePaths;
    private readonly Dictionary<int, FaceDefinition[]> _availableFamilyFaces;
    private bool _disposed;

    public IReadOnlyList<string> GetSupportedTextEditorFontFamilies()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var families = new List<string>(["JetBrains Mono", "Noto Sans"]);
        if (_availableFamilyFaces.ContainsKey(2)) families.Add("Segoe UI");
        return Array.AsReadOnly(families.ToArray());
    }

    internal HarfBuzzFreeTypeTextProvider(int faceId = 0, string resourceName = "Gubb.Rendering.Text.NotoSans-Regular.ttf",
        string? filePath = null)
    {
        _faceId = faceId;
        (_availableFacePaths, _availableFamilyFaces) = AvailableFaces.Value;
        try
        {
            using Stream stream = filePath is not null ? File.OpenRead(filePath) :
                typeof(HarfBuzzFreeTypeTextProvider).Assembly.GetManifestResourceStream(resourceName)
                ?? throw new InvalidOperationException($"The bundled font resource '{resourceName}' is missing.");
            int fontByteCount = checked((int)stream.Length);
            _fontBytes = Marshal.AllocHGlobal(fontByteCount);
            stream.ReadExactly(new Span<byte>((void*)_fontBytes, fontByteCount));
            Check(FreeTypeNative.InitFreeType(out nint library), "initialize FreeType");
            _library = library;
            Check(FreeTypeNative.NewMemoryFace(_library, (byte*)_fontBytes,
                new CLong(fontByteCount), new CLong(0), out nint face), "open font");
            _face = face;
            _blob = new Blob(_fontBytes, fontByteCount, MemoryMode.ReadOnly);
            _shapingFace = new Face(_blob, 0);
            _font = new Font(_shapingFace);
            _font.SetFunctionsOpenType();
            int major, minor, patch;
            FreeTypeNative.LibraryVersion(_library, out major, out minor, out patch);
            Console.WriteLine($"Gubb text: HarfBuzz {Marshal.PtrToStringUTF8(HarfBuzzVersion())}; FreeType {major}.{minor}.{patch}; {filePath ?? resourceName}; grayscale glyphs.");
        }
        catch (Exception creationError)
        {
            try { Dispose(); }
            catch (Exception cleanupError) { throw new AggregateException("Text initialization and cleanup failed.", creationError, cleanupError); }
            throw;
        }
    }

    public ShapedText Shape(string text, int size26Dot6, string? fontFamily = null, FontWeight weight = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        HarfBuzzFreeTypeTextProvider provider = Resolve(fontFamily, weight);
        return provider.Shape(text, size26Dot6, forceLeftToRight: false);
    }

    public int ResolveFaceId(string? fontFamily, FontWeight weight = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return Resolve(fontFamily, weight)._faceId;
    }

    public ShapedText ShapeResolved(string text, int size26Dot6, int faceId)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        HarfBuzzFreeTypeTextProvider provider = GetFace(faceId);
        return provider.Shape(text, size26Dot6, forceLeftToRight: false);
    }

    private HarfBuzzFreeTypeTextProvider Resolve(string? familyList, FontWeight weight = default)
    {
        if (familyList is null) return ForFamily(0, weight);
        foreach (string family in FontFamilyList.Parse(familyList))
        {
            if (family.Equals("Noto Sans", StringComparison.OrdinalIgnoreCase) || family.Equals("sans-serif", StringComparison.OrdinalIgnoreCase))
                return ForFamily(0, weight);
            if (family.Equals("monospace", StringComparison.OrdinalIgnoreCase) || family.Equals("JetBrains Mono", StringComparison.OrdinalIgnoreCase))
                return ForFamily(1, weight);
            if (family.Equals("Segoe UI", StringComparison.OrdinalIgnoreCase) && _availableFamilyFaces.ContainsKey(2))
            {
                return ForFamily(2, weight);
            }
        }
        throw new NotSupportedException($"No available Gubb font in '{familyList}'. Supported families are "
            + "installed Segoe UI on Windows, bundled Noto Sans (sans-serif), and bundled JetBrains Mono (monospace). "
            + "Add an explicit fallback family.");
    }

    private HarfBuzzFreeTypeTextProvider ForFamily(int family, FontWeight weight)
    {
        if (!_availableFamilyFaces.TryGetValue(family, out FaceDefinition[]? available))
            throw new NotSupportedException($"No available face for font family {family}.");
        Span<FontWeight> weights = stackalloc FontWeight[available.Length];
        for (int index = 0; index < available.Length; index++)
            weights[index] = available[index].Weight;

        FontWeight matchedWeight = weight.Match(weights);
        for (int index = 0; index < available.Length; index++)
        {
            if (available[index].Weight == matchedWeight)
                return GetFace(available[index].Id);
        }

        throw new InvalidOperationException("CSS font weight matching returned an unavailable face.");
    }

    public ShapedText ShapeLeftToRight(string text, int size26Dot6, string? fontFamily = "JetBrains Mono", FontWeight weight = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return Resolve(fontFamily, weight).Shape(text, size26Dot6, forceLeftToRight: true);
    }

    private HarfBuzzFreeTypeTextProvider GetFace(int faceId)
    {
        if (faceId == _faceId) return this;
        if (_faces.TryGetValue(faceId, out HarfBuzzFreeTypeTextProvider? cached)) return cached;
        FaceDefinition definition = FaceDefinitions.FirstOrDefault(face => face.Id == faceId)
            ?? throw new NotSupportedException($"Text font face {faceId} is unavailable.");
        if (!_availableFacePaths.ContainsKey(faceId)) throw new NotSupportedException($"Text font face {faceId} is unavailable.");

        string? path = _availableFacePaths[faceId];
        cached = new HarfBuzzFreeTypeTextProvider(faceId, definition.ResourceName ?? string.Empty, path);
        _faces.Add(faceId, cached);
        return cached;
    }

    private static (Dictionary<int, string?> Paths, Dictionary<int, FaceDefinition[]> Families) FindAvailableFaces()
    {
        var available = new Dictionary<int, string?>();
        string fonts = OperatingSystem.IsWindows()
            ? Environment.GetFolderPath(Environment.SpecialFolder.Fonts)
            : string.Empty;
        foreach (FaceDefinition definition in FaceDefinitions)
        {
            if (definition.FileName is null)
            {
                available.Add(definition.Id, null);
                continue;
            }

            if (!OperatingSystem.IsWindows()) continue;
            string path = Path.Combine(fonts, definition.FileName);
            try
            {
                using FileStream stream = File.OpenRead(path);
                if (stream.Length > 0 && stream.ReadByte() >= 0) available.Add(definition.Id, path);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        Dictionary<int, FaceDefinition[]> families = FaceDefinitions
            .Where(face => available.ContainsKey(face.Id))
            .GroupBy(face => face.Family)
            .ToDictionary(group => group.Key, group => group.ToArray());
        return (available, families);
    }

    private ShapedText Shape(string text, int size26Dot6, bool forceLeftToRight)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _font!.SetScale(size26Dot6, size26Dot6);
        using var buffer = new HarfBuzzSharp.Buffer();
        buffer.AddUtf16(text);
        buffer.GuessSegmentProperties();
        if (forceLeftToRight) buffer.Direction = Direction.LeftToRight;
        _font.Shape(buffer);
        var infos = buffer.GetGlyphInfoSpan();
        var positions = buffer.GetGlyphPositionSpan();
        var glyphs = new ShapedGlyph[infos.Length];
        for (int i = 0; i < glyphs.Length; i++)
            glyphs[i] = new(infos[i].Codepoint, positions[i].XAdvance / 64f, positions[i].YAdvance / 64f,
                positions[i].XOffset / 64f, positions[i].YOffset / 64f, checked((int)infos[i].Cluster), _faceId);
        if (!_font.TryGetHorizontalFontExtents(out FontExtents extents))
            throw new InvalidOperationException("The selected font has no horizontal metrics.");
        return new(extents.Ascender / 64f, extents.Descender / 64f, extents.LineGap / 64f, glyphs);
    }

    public GlyphBitmap Rasterize(uint glyph, int size26Dot6, int faceId = 0, bool italic = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (faceId != _faceId)
        {
            return GetFace(faceId).Rasterize(glyph, size26Dot6, faceId, italic);
        }
        Check(FreeTypeNative.SetCharSize(_face, new CLong(0), new CLong(size26Dot6), 72, 72),
            "set glyph size");
        Check(FreeTypeNative.LoadGlyph(_face, glyph, FreeTypeNative.LoadDefault), "load shaped glyph");
        FreeTypeNative.FaceRecord* face = (FreeTypeNative.FaceRecord*)_face;
        if (italic) FreeTypeNative.GlyphSlotOblique(face->Glyph);
        Check(FreeTypeNative.RenderGlyph(face->Glyph, FreeTypeNative.RenderModeNormal), "rasterize shaped glyph");
        FreeTypeNative.GlyphSlotRecord* slot = (FreeTypeNative.GlyphSlotRecord*)face->Glyph;
        FreeTypeNative.Bitmap bitmap = slot->Bitmap;
        int width = checked((int)bitmap.Width);
        int height = checked((int)bitmap.Rows);
        var pixels = new byte[checked(width * height)];
        if (width > 0 && height > 0)
        {
            if (bitmap.PixelMode != FreeTypeNative.PixelModeGray || bitmap.NumberOfGrays != 256)
                throw new NotSupportedException("The text renderer requires 256-level grayscale glyphs.");
            if (Math.Abs((long)bitmap.Pitch) < width)
                throw new InvalidOperationException("FreeType returned an invalid bitmap pitch.");
            for (int y = 0; y < height; y++)
            {
                // Signed pitch is the displacement to the next visual row.
                byte* row = bitmap.Buffer + (long)y * bitmap.Pitch;
                new ReadOnlySpan<byte>(row, width).CopyTo(pixels.AsSpan(y * width, width));
            }
        }
        return new(width, height, slot->BitmapLeft, slot->BitmapTop, pixels);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        var errors = new List<Exception>();
        try { _font?.Dispose(); } catch (Exception error) { errors.Add(error); }
        try { _shapingFace?.Dispose(); } catch (Exception error) { errors.Add(error); }
        try { _blob?.Dispose(); } catch (Exception error) { errors.Add(error); }
        foreach (HarfBuzzFreeTypeTextProvider face in _faces.Values)
            try { face.Dispose(); } catch (Exception error) { errors.Add(error); }
        void Cleanup(int result, string operation)
        {
            if (result == 0) return;
            var error = new InvalidOperationException($"FreeType {operation} failed: {result}.");
            Console.Error.WriteLine(error);
            errors.Add(error);
        }
        if (_face != 0)
        {
            Cleanup(FreeTypeNative.DoneFace(_face), "font cleanup");
            _face = 0;
        }

        if (_library != 0)
        {
            Cleanup(FreeTypeNative.DoneFreeType(_library), "library cleanup");
            _library = 0;
        }

        if (_fontBytes != 0)
        {
            Marshal.FreeHGlobal(_fontBytes);
            _fontBytes = 0;
        }
        if (errors.Count != 0) throw new AggregateException("Text cleanup failed.", errors);
    }

    private static void Check(int result, string operation)
    {
        if (result != 0) throw new InvalidOperationException($"FreeType failed to {operation}: {result}.");
    }

    [DllImport("libHarfBuzzSharp", CallingConvention = CallingConvention.Cdecl, EntryPoint = "hb_version_string")]
    private static extern nint HarfBuzzVersion();
}
