using System.Runtime.InteropServices;

namespace Gubb.Rendering.Text;

internal static unsafe class FreeTypeNative
{
    internal const int LoadDefault = 0;
    internal const int RenderModeNormal = 0;
    internal const byte PixelModeGray = 2;

    [StructLayout(LayoutKind.Sequential)]
    internal struct Generic
    {
        internal nint Data;
        internal nint Finalizer;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct BoundingBox
    {
        internal CLong XMin;
        internal CLong YMin;
        internal CLong XMax;
        internal CLong YMax;
    }

    // Fields before Glyph are retained to match FT_FaceRec on LP64, LLP64 and wasm32.
    [StructLayout(LayoutKind.Sequential)]
    internal struct FaceRecord
    {
        internal CLong NumberOfFaces;
        internal CLong FaceIndex;
        internal CLong FaceFlags;
        internal CLong StyleFlags;
        internal CLong NumberOfGlyphs;
        internal nint FamilyName;
        internal nint StyleName;
        internal int NumberOfFixedSizes;
        internal nint AvailableSizes;
        internal int NumberOfCharmaps;
        internal nint Charmaps;
        internal Generic Generic;
        internal BoundingBox Bounds;
        internal ushort UnitsPerEm;
        internal short Ascender;
        internal short Descender;
        internal short Height;
        internal short MaxAdvanceWidth;
        internal short MaxAdvanceHeight;
        internal short UnderlinePosition;
        internal short UnderlineThickness;
        internal nint Glyph;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Vector
    {
        internal CLong X;
        internal CLong Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct GlyphMetrics
    {
        internal CLong Width;
        internal CLong Height;
        internal CLong HorizontalBearingX;
        internal CLong HorizontalBearingY;
        internal CLong HorizontalAdvance;
        internal CLong VerticalBearingX;
        internal CLong VerticalBearingY;
        internal CLong VerticalAdvance;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Bitmap
    {
        internal uint Rows;
        internal uint Width;
        internal int Pitch;
        internal byte* Buffer;
        internal ushort NumberOfGrays;
        internal byte PixelMode;
        internal byte PaletteMode;
        internal nint Palette;
    }

    // Only fields through BitmapTop are read by the text rasteriser.
    [StructLayout(LayoutKind.Sequential)]
    internal struct GlyphSlotRecord
    {
        internal nint Library;
        internal nint Face;
        internal nint Next;
        internal uint GlyphIndex;
        internal Generic Generic;
        internal GlyphMetrics Metrics;
        internal CLong LinearHorizontalAdvance;
        internal CLong LinearVerticalAdvance;
        internal Vector Advance;
        internal int Format;
        internal Bitmap Bitmap;
        internal int BitmapLeft;
        internal int BitmapTop;
    }

    [DllImport("GubbFreeType", CallingConvention = CallingConvention.Cdecl, EntryPoint = "FT_Init_FreeType")]
    internal static extern int InitFreeType(out nint library);

    [DllImport("GubbFreeType", CallingConvention = CallingConvention.Cdecl, EntryPoint = "FT_New_Memory_Face")]
    internal static extern int NewMemoryFace(nint library, byte* fileBytes, CLong fileSize, CLong faceIndex, out nint face);

    [DllImport("GubbFreeType", CallingConvention = CallingConvention.Cdecl, EntryPoint = "FT_Library_Version")]
    internal static extern void LibraryVersion(nint library, out int major, out int minor, out int patch);

    [DllImport("GubbFreeType", CallingConvention = CallingConvention.Cdecl, EntryPoint = "FT_Set_Char_Size")]
    internal static extern int SetCharSize(nint face, CLong width, CLong height, uint horizontalResolution, uint verticalResolution);

    [DllImport("GubbFreeType", CallingConvention = CallingConvention.Cdecl, EntryPoint = "FT_Load_Glyph")]
    internal static extern int LoadGlyph(nint face, uint glyphIndex, int loadFlags);

    [DllImport("GubbFreeType", CallingConvention = CallingConvention.Cdecl, EntryPoint = "FT_Render_Glyph")]
    internal static extern int RenderGlyph(nint slot, int renderMode);

    [DllImport("GubbFreeType", CallingConvention = CallingConvention.Cdecl, EntryPoint = "FT_GlyphSlot_Oblique")]
    internal static extern void GlyphSlotOblique(nint slot);

    [DllImport("GubbFreeType", CallingConvention = CallingConvention.Cdecl, EntryPoint = "FT_Done_Face")]
    internal static extern int DoneFace(nint face);

    [DllImport("GubbFreeType", CallingConvention = CallingConvention.Cdecl, EntryPoint = "FT_Done_FreeType")]
    internal static extern int DoneFreeType(nint library);
}
