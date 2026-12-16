using System.Runtime.InteropServices;
using FreeTypeSharp;
using Gubb.Styling;
using HarfBuzzSharp;
using Gubb.TextLayout;
using static FreeTypeSharp.FT;

namespace Gubb.Rendering.Vulkan;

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
    private FT_LibraryRec_* _library;
    private FT_FaceRec_* _face;
    private nint _fontBytes;
    private Blob? _blob;
    private Face? _shapingFace;
    private Font? _font;
    private readonly int _faceId;
    private readonly int _familySlot;
    private readonly FontWeight _weight;
    private readonly Dictionary<(int Family, FontWeight Weight), HarfBuzzFreeTypeTextProvider> _faces = [];
    private bool _disposed;

    public IReadOnlyList<string> GetSupportedTextEditorFontFamilies()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var families = new List<string>(["JetBrains Mono", "Noto Sans"]);
        if (OperatingSystem.IsWindows())
        {
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "segoeui.ttf");
            try
            {
                using FileStream stream = File.OpenRead(path);
                if (stream.Length > 0 && stream.ReadByte() >= 0) families.Add("Segoe UI");
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return Array.AsReadOnly(families.ToArray());
    }

    internal HarfBuzzFreeTypeTextProvider(int faceId = 0, string resourceName = "Gubb.Rendering.Vulkan.NotoSans-Regular.ttf",
        string? filePath = null, int familySlot = 0, FontWeight weight = FontWeight.Normal)
    {
        _faceId = faceId;
        _familySlot = familySlot;
        _weight = weight;
        try
        {
            using Stream stream = filePath is not null ? File.OpenRead(filePath) :
                typeof(HarfBuzzFreeTypeTextProvider).Assembly.GetManifestResourceStream(resourceName)
                ?? throw new InvalidOperationException($"The bundled font resource '{resourceName}' is missing.");
            int fontByteCount = checked((int)stream.Length);
            _fontBytes = Marshal.AllocHGlobal(fontByteCount);
            stream.ReadExactly(new Span<byte>((void*)_fontBytes, fontByteCount));
            FT_LibraryRec_* library;
            Check(FT_Init_FreeType(&library), "initialize FreeType");
            _library = library;
            FT_FaceRec_* face;
            Check(FT_New_Memory_Face(_library, (byte*)_fontBytes, fontByteCount, 0, &face), "open font");
            _face = face;
            _blob = new Blob(_fontBytes, fontByteCount, MemoryMode.ReadOnly);
            _shapingFace = new Face(_blob, 0);
            _font = new Font(_shapingFace);
            _font.SetFunctionsOpenType();
            int major, minor, patch;
            FT_Library_Version(_library, &major, &minor, &patch);
            Console.WriteLine($"Vulkan text: HarfBuzz {Marshal.PtrToStringUTF8(HarfBuzzVersion())}; FreeType {major}.{minor}.{patch}; {filePath ?? resourceName}; grayscale glyphs.");
        }
        catch (Exception creationError)
        {
            try { Dispose(); }
            catch (Exception cleanupError) { throw new AggregateException("Text initialization and cleanup failed.", creationError, cleanupError); }
            throw;
        }
    }

    public ShapedText Shape(string text, int size26Dot6, string? fontFamily = null, FontWeight weight = FontWeight.Normal)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        HarfBuzzFreeTypeTextProvider provider = Resolve(fontFamily, weight);
        return provider.Shape(text, size26Dot6, forceLeftToRight: false);
    }

    public int ResolveFaceId(string? fontFamily, FontWeight weight = FontWeight.Normal)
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

    private HarfBuzzFreeTypeTextProvider Resolve(string? familyList, FontWeight weight = FontWeight.Normal)
    {
        if (familyList is null) return ForFamily(0, weight);
        foreach (string family in FontFamilyList.Parse(familyList))
        {
            if (family.Equals("Noto Sans", StringComparison.OrdinalIgnoreCase) || family.Equals("sans-serif", StringComparison.OrdinalIgnoreCase))
                return ForFamily(0, weight);
            if (family.Equals("monospace", StringComparison.OrdinalIgnoreCase) || family.Equals("JetBrains Mono", StringComparison.OrdinalIgnoreCase))
                return ForFamily(1, weight);
            if (family.Equals("Segoe UI", StringComparison.OrdinalIgnoreCase) && OperatingSystem.IsWindows())
            {
                try { return ForFamily(2, weight); }
                catch (FileNotFoundException) { continue; }
            }
        }
        throw new NotSupportedException($"No available Vulkan font in '{familyList}'. Supported families are "
            + "installed Segoe UI on Windows, bundled Noto Sans (sans-serif), and bundled JetBrains Mono (monospace). "
            + "Add an explicit fallback family.");
    }

    private HarfBuzzFreeTypeTextProvider ForFamily(int family, FontWeight weight, bool exact = false)
    {
        if (family == _familySlot && weight == _weight) return this;
        if (_faces.TryGetValue((family, weight), out HarfBuzzFreeTypeTextProvider? found)) return found;
        int id = family switch
        {
            0 => weight == FontWeight.Bold ? 3 : 0,
            1 => weight == FontWeight.Bold ? 4 : 1,
            _ => weight == FontWeight.Bold ? 5 : 2
        };
        string? path = null;
        string resource = family switch
        {
            0 => weight == FontWeight.Bold ? "Gubb.Rendering.Vulkan.NotoSans-Bold.ttf" : "Gubb.Rendering.Vulkan.NotoSans-Regular.ttf",
            1 => weight == FontWeight.Bold ? "Gubb.Rendering.Vulkan.JetBrainsMonoNL-Bold.ttf" : "Gubb.Rendering.Vulkan.JetBrainsMonoNL-Regular.ttf",
            _ => "Gubb.Rendering.Vulkan.SegoeUI-Bold.ttf"
        };
        if (family == 2)
        {
            string fonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
            path = Path.Combine(fonts, weight == FontWeight.Bold ? "segoeuib.ttf" : "segoeui.ttf");
            if (!File.Exists(path))
            {
                if (weight == FontWeight.Bold && !exact) return ForFamily(2, FontWeight.Normal);
                throw new FileNotFoundException("Installed Segoe UI is unavailable.", path);
            }
            resource = string.Empty;
        }
        // The same family and weight always map to the same face ID in each provider.
        found = new HarfBuzzFreeTypeTextProvider(id, resource, path, family, weight);
        _faces.Add((family, weight), found);
        return found;
    }

    public ShapedText ShapeLeftToRight(string text, int size26Dot6, string? fontFamily = "JetBrains Mono", FontWeight weight = FontWeight.Normal)
        => Resolve(fontFamily, weight).Shape(text, size26Dot6, forceLeftToRight: true);

    private HarfBuzzFreeTypeTextProvider GetFace(int faceId)
    {
        if (faceId == _faceId) return this;
        if (_faces.Values.FirstOrDefault(candidate => candidate._faceId == faceId) is { } cached) return cached;
        (int family, FontWeight weight) = faceId switch
        {
            0 => (0, FontWeight.Normal), 1 => (1, FontWeight.Normal), 2 => (2, FontWeight.Normal),
            3 => (0, FontWeight.Bold), 4 => (1, FontWeight.Bold), 5 => (2, FontWeight.Bold),
            _ => throw new NotSupportedException($"Text font face {faceId} is unavailable.")
        };
        if (family == _familySlot && weight == _weight) return this;
        return ForFamily(family, weight, exact: true);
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
        var infos = buffer.GlyphInfos;
        var positions = buffer.GlyphPositions;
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
        Check(FT_Set_Char_Size(_face, 0, size26Dot6, 72, 72), "set glyph size");
        Check(FT_Load_Glyph(_face, glyph, FT_LOAD.FT_LOAD_DEFAULT), "load shaped glyph");
        if (italic) FT_GlyphSlot_Oblique(_face->glyph);
        Check(FT_Render_Glyph(_face->glyph, FT_Render_Mode_.FT_RENDER_MODE_NORMAL), "rasterize shaped glyph");
        FT_Bitmap_ bitmap = _face->glyph->bitmap;
        int width = checked((int)bitmap.width), height = checked((int)bitmap.rows);
        var pixels = new byte[checked(width * height)];
        if (width > 0 && height > 0)
        {
            if (bitmap.pixel_mode != FT_Pixel_Mode_.FT_PIXEL_MODE_GRAY || bitmap.num_grays != 256)
                throw new NotSupportedException("The text renderer requires 256-level grayscale glyphs.");
            if (Math.Abs((long)bitmap.pitch) < width) throw new InvalidOperationException("FreeType returned an invalid bitmap pitch.");
            for (int y = 0; y < height; y++)
            {
                // Signed pitch is the displacement to the next visual row.
                byte* row = bitmap.buffer + (long)y * bitmap.pitch;
                new ReadOnlySpan<byte>(row, width).CopyTo(pixels.AsSpan(y * width, width));
            }
        }
        return new(width, height, _face->glyph->bitmap_left, _face->glyph->bitmap_top, pixels);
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
        void Cleanup(FT_Error result, string operation)
        {
            if ((int)result == 0) return;
            var error = new InvalidOperationException($"FreeType {operation} failed: {result}.");
            Console.Error.WriteLine(error);
            errors.Add(error);
        }
        if (_face != null) { Cleanup(FT_Done_Face(_face), "font cleanup"); _face = null; }
        if (_library != null) { Cleanup(FT_Done_FreeType(_library), "library cleanup"); _library = null; }
        if (_fontBytes != 0) { Marshal.FreeHGlobal(_fontBytes); _fontBytes = 0; }
        if (errors.Count != 0) throw new AggregateException("Text cleanup failed.", errors);
    }

    private static void Check(FT_Error result, string operation)
    {
        if ((int)result != 0) throw new InvalidOperationException($"FreeType failed to {operation}: {result}.");
    }

    [DllImport("libHarfBuzzSharp", CallingConvention = CallingConvention.Cdecl, EntryPoint = "hb_version_string")]
    private static extern nint HarfBuzzVersion();
}
