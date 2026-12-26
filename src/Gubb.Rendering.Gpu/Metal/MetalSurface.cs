using System.Runtime.InteropServices;
using System.Text;
using Gubb.Assets;
using Gubb.Rendering.Text;

namespace Gubb.Rendering.Gpu;

// The host owns the CAMetalLayer. This surface retains only Metal objects that it creates.
internal sealed unsafe class MetalSurface : IGpuSurface
{
    static MetalSurface()
    {
        NativeLibrary.Load("/System/Library/Frameworks/Metal.framework/Metal");
        NativeLibrary.Load("/System/Library/Frameworks/QuartzCore.framework/QuartzCore");
        NativeLibrary.Load("/System/Library/Frameworks/Foundation.framework/Foundation");
        nint objc = NativeLibrary.Load("/usr/lib/libobjc.A.dylib");
        _objcMsgSend = NativeLibrary.GetExport(objc, "objc_msgSend");
        _objcAutoreleasePoolPush = NativeLibrary.GetExport(objc, "objc_autoreleasePoolPush");
        _objcAutoreleasePoolPop = NativeLibrary.GetExport(objc, "objc_autoreleasePoolPop");
    }
    private const ulong PixelFormatBgra8Unorm = 80;
    private const ulong TextureUsageShaderRead = 1 << 0;
    private const ulong PrimitiveTypeTriangle = 3;
    private const ulong LoadActionClear = 2;
    private const ulong StoreActionStore = 1;
    private const ulong BlendFactorOne = 1;
    private const ulong BlendFactorSourceAlpha = 4;
    private const ulong BlendFactorOneMinusSourceAlpha = 5;

    private const string ShaderSource = """
        #include <metal_stdlib>
        using namespace metal;
        struct Draw {
            float4 bounds, colour, clipBounds, roundedClipBounds, clipTop, clipBottom;
            float4 viewport, shape, border, borderBottom;
        };
        struct Out { float4 position [[position]]; float2 local; float2 uv; };
        vertex Out vertexMain(uint id [[vertex_id]], constant Draw& d [[buffer(0)]]) {
            float2 uv = id == 0 ? float2(0, 0) : id == 1 ? float2(1, 0) :
                id == 2 ? float2(1, 1) : id == 3 ? float2(0, 0) : id == 4 ? float2(1, 1) : float2(0, 1);
            float2 p = d.bounds.xy + uv * d.bounds.zw;
            Out o; o.position = float4(p.x / d.viewport.x * 2.0 - 1.0, 1.0 - p.y / d.viewport.y * 2.0, 0, 1);
            o.local = uv * d.bounds.zw; o.uv = uv; return o;
        }
        float roundedDistance(float2 p, float2 h, float r) {
            float2 q = abs(p) - h + r;
            return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r;
        }
        bool outsideEllipse(float2 p, float2 c, float2 r) {
            if (r.x <= 0 || r.y <= 0) return false;
            float2 n = (p - c) / r; return dot(n, n) > 1.0;
        }
        bool outsideClip(float2 p, constant Draw& d) {
            float2 size = d.roundedClipBounds.zw;
            if (size.x < 0 || size.y < 0) return false;
            if (size.x <= 0 || size.y <= 0 || p.x < d.roundedClipBounds.x || p.y < d.roundedClipBounds.y ||
                p.x >= d.roundedClipBounds.x + size.x || p.y >= d.roundedClipBounds.y + size.y) return true;
            float2 tl = d.clipTop.xy, tr = d.clipTop.zw, br = d.clipBottom.xy, bl = d.clipBottom.zw;
            if (p.x < d.roundedClipBounds.x + tl.x && p.y < d.roundedClipBounds.y + tl.y)
                return outsideEllipse(p, d.roundedClipBounds.xy + tl, tl);
            if (p.x >= d.roundedClipBounds.x + size.x - tr.x && p.y < d.roundedClipBounds.y + tr.y)
                return outsideEllipse(p, float2(d.roundedClipBounds.x + size.x - tr.x, d.roundedClipBounds.y + tr.y), tr);
            if (p.x >= d.roundedClipBounds.x + size.x - br.x && p.y >= d.roundedClipBounds.y + size.y - br.y)
                return outsideEllipse(p, d.roundedClipBounds.xy + size - br, br);
            if (p.x < d.roundedClipBounds.x + bl.x && p.y >= d.roundedClipBounds.y + size.y - bl.y)
                return outsideEllipse(p, float2(d.roundedClipBounds.x + bl.x, d.roundedClipBounds.y + size.y - bl.y), bl);
            return false;
        }
        fragment float4 fragmentMain(Out i [[stage_in]], constant Draw& d [[buffer(0)]],
            texture2d<float> source [[texture(0)]]) {
            float2 p = i.position.xy;
            if (p.x < d.clipBounds.x || p.y < d.clipBounds.y || p.x >= d.clipBounds.x + d.clipBounds.z ||
                p.y >= d.clipBounds.y + d.clipBounds.w || outsideClip(p, d)) discard_fragment();
            constexpr sampler s(coord::normalized, address::clamp_to_edge, filter::nearest);
            if (d.shape.z > 1.5) return source.sample(s, i.uv);
            if (d.shape.z > 0.5) { float a = source.sample(s, i.uv).r; return float4(d.colour.rgb, d.colour.a * a); }
            float2 halfSize = d.bounds.zw * 0.5, local = i.local - halfSize;
            float radius = min(d.shape.x, min(halfSize.x, halfSize.y));
            float edge = min(d.shape.y, min(halfSize.x, halfSize.y));
            float outer = clamp(0.5 - roundedDistance(local, halfSize, radius), 0.0, 1.0);
            float2 innerSize = halfSize - edge;
            float inner = min(innerSize.x, innerSize.y) <= 0 ? 0 :
                clamp(0.5 - roundedDistance(local, innerSize, max(0.0, radius - edge)), 0.0, 1.0);
            bool bottomSector = local.y >= 0 && halfSize.y - local.y <= halfSize.x - abs(local.x);
            bool hasBorder = bottomSector ? d.borderBottom.a > 0 : d.border.a > 0;
            float borderCoverage = edge > 0 && hasBorder ? max(0.0, outer - inner) : 0;
            float fillCoverage = (outer - borderCoverage) * d.colour.a;
            float coverage = borderCoverage + fillCoverage;
            float3 edgeColour = bottomSector && d.borderBottom.a > 0 ? d.borderBottom.rgb : d.border.rgb;
            float3 rgb = coverage > 0 ? (edgeColour * borderCoverage + d.colour.rgb * fillCoverage) / coverage : 0;
            return float4(rgb, coverage);
        }
        """;

    private readonly int _ownerThread = Environment.CurrentManagedThreadId;
    private readonly nint _layer;
    private readonly nint _device;
    private readonly nint _queue;
    private readonly nint _pipeline;
    private int _width;
    private int _height;
    private bool _drawing;
    private bool _disposed;
    private nint _commandBuffer;
    private nint _encoder;
    private nint _drawable;
    private nint _solidTexture;
    private static nint _objcMsgSend;
    private static nint _objcAutoreleasePoolPush;
    private static nint _objcAutoreleasePoolPop;

    internal MetalSurface(nint borrowedMetalLayer)
    {
        if (borrowedMetalLayer == 0) throw new ArgumentNullException(nameof(borrowedMetalLayer));
        _layer = borrowedMetalLayer;
        if (GetNUInt(_layer, "pixelFormat") != (nuint)PixelFormatBgra8Unorm)
            throw new InvalidOperationException("The borrowed CAMetalLayer must use BGRA8Unorm.");
        _device = SendObject(_layer, "device");
        if (_device == 0) throw new InvalidOperationException("The borrowed CAMetalLayer has no Metal device.");
        nint constructorPool = ((delegate* unmanaged[Cdecl]<nint>)_objcAutoreleasePoolPush)();

        nint queue = 0, library = 0, vertex = 0, fragment = 0, descriptor = 0, attachments = 0, attachment = 0;
        try
        {
            queue = SendObject(_device, "newCommandQueue");
            if (queue == 0) throw new InvalidOperationException("Metal did not create a command queue.");
            nint source = CreateString(ShaderSource);
            nint error = 0;
            library = SendObjectWithError(_device, "newLibraryWithSource:options:error:", source, 0, &error);
            if (library == 0) throw NativeError("Metal shader compilation failed", error);
            vertex = SendObject(library, "newFunctionWithName:", CreateString("vertexMain"));
            fragment = SendObject(library, "newFunctionWithName:", CreateString("fragmentMain"));
            if (vertex == 0 || fragment == 0) throw new InvalidOperationException("The Metal library did not contain its drawing entry points.");
            descriptor = SendObject(Class("MTLRenderPipelineDescriptor"), "new");
            SendVoid(descriptor, "setVertexFunction:", vertex);
            SendVoid(descriptor, "setFragmentFunction:", fragment);
            attachments = SendObject(descriptor, "colorAttachments");
            attachment = SendObject(attachments, "objectAtIndexedSubscript:", (nuint)0);
            SendVoid(attachment, "setPixelFormat:", (nuint)PixelFormatBgra8Unorm);
            SendVoid(attachment, "setBlendingEnabled:", true);
            SendVoid(attachment, "setSourceRGBBlendFactor:", (nuint)BlendFactorSourceAlpha);
            SendVoid(attachment, "setDestinationRGBBlendFactor:", (nuint)BlendFactorOneMinusSourceAlpha);
            SendVoid(attachment, "setSourceAlphaBlendFactor:", (nuint)BlendFactorOne);
            SendVoid(attachment, "setDestinationAlphaBlendFactor:", (nuint)BlendFactorOneMinusSourceAlpha);
            error = 0;
            _pipeline = SendObjectWithError(_device, "newRenderPipelineStateWithDescriptor:error:", descriptor, &error);
            if (_pipeline == 0) throw NativeError("Metal pipeline creation failed", error);
            _queue = queue;
            queue = 0;
            _solidTexture = CreateTexture(1, 1, new byte[] { 0, 0, 0, 0 }, false);
        }
        catch
        {
            Release(_pipeline);
            Release(_solidTexture);
            Release(_queue);
            throw;
        }
        finally
        {
            Release(descriptor);
            Release(vertex);
            Release(fragment);
            Release(library);
            Release(queue);
            ((delegate* unmanaged[Cdecl]<nint, void>)_objcAutoreleasePoolPop)(constructorPool);
        }
    }

    public void Resize(int width, int height)
    {
        VerifyAccess();
        if (_drawing) throw new InvalidOperationException("A Metal surface cannot resize during a drawing pass.");
        if (width < 1 || height < 1 || (width == _width && height == _height)) return;
        SendVoid(_layer, "setDrawableSize:", new CGSize(width, height));
        _width = width;
        _height = height;
    }

    public void BeginDraw()
    {
        VerifyAccess();
        if (_drawing) throw new InvalidOperationException("A Metal drawing pass is already active.");
        nint pool = ((delegate* unmanaged[Cdecl]<nint>)_objcAutoreleasePoolPush)();
        try
        {
            _commandBuffer = Retain(SendObject(_queue, "commandBuffer"));
            if (_commandBuffer == 0) throw new InvalidOperationException("Metal did not create a command buffer.");
            _drawable = Retain(SendObject(_layer, "nextDrawable"));
            if (_drawable == 0) throw new InvalidOperationException("CAMetalLayer did not provide a drawable.");
            nint pass = SendObject(Class("MTLRenderPassDescriptor"), "renderPassDescriptor");
            nint attachments = SendObject(pass, "colorAttachments");
            nint colour = SendObject(attachments, "objectAtIndexedSubscript:", (nuint)0);
            SendVoid(colour, "setTexture:", SendObject(_drawable, "texture"));
            SendVoid(colour, "setLoadAction:", (nuint)LoadActionClear);
            SendVoid(colour, "setStoreAction:", (nuint)StoreActionStore);
            SendVoid(colour, "setClearColor:", new MTLClearColor(0, 0, 0, 1));
            _encoder = Retain(SendObject(_commandBuffer, "renderCommandEncoderWithDescriptor:", pass));
            if (_encoder == 0) throw new InvalidOperationException("Metal did not create a render encoder.");
            SendVoid(_encoder, "setRenderPipelineState:", _pipeline);
            SendVoid(_encoder, "setCullMode:", (nuint)0);
            _drawing = true;
        }
        catch
        {
            Release(_encoder);
            Release(_drawable);
            Release(_commandBuffer);
            _encoder = _drawable = _commandBuffer = 0;
            throw;
        }
        finally
        {
            ((delegate* unmanaged[Cdecl]<nint, void>)_objcAutoreleasePoolPop)(pool);
        }
    }

    public void Draw(in GpuDrawParameters draw, GlyphBitmap? glyph, DecodedRasterImage? image)
    {
        VerifyDrawing();
        nint texture = 0;
        if (glyph is not null)
            texture = CreateTexture(glyph.Width, glyph.Height, glyph.Coverage, true);
        else if (image is not null)
            texture = CreateTexture(image.Width, image.Height, image.RgbaPixels, false);
        try { DrawPrepared(in draw, texture); }
        finally { Release(texture); }
    }

    public void EndDrawAndPresent()
    {
        VerifyDrawing();
        nint pool = ((delegate* unmanaged[Cdecl]<nint>)_objcAutoreleasePoolPush)();
        try
        {
            SendVoid(_encoder, "endEncoding");
            SendVoid(_commandBuffer, "presentDrawable:", _drawable);
            SendVoid(_commandBuffer, "commit");
            SendVoid(_commandBuffer, "waitUntilCompleted");
            nuint status = GetNUInt(_commandBuffer, "status");
            if (status == 5) throw NativeError("Metal command buffer failed", SendObject(_commandBuffer, "error"));
        }
        finally
        {
            ((delegate* unmanaged[Cdecl]<nint, void>)_objcAutoreleasePoolPop)(pool);
            Release(_encoder);
            Release(_drawable);
            Release(_commandBuffer);
            _encoder = 0;
            _drawable = 0;
            _commandBuffer = 0;
            _drawing = false;
        }
    }

    private void DrawPrepared(in GpuDrawParameters draw, nint texture)
    {
        GpuDrawParameters constants = draw;
        SendVoid(_encoder, "setVertexBytes:length:atIndex:", &constants, (nuint)sizeof(GpuDrawParameters), (nuint)0);
        SendVoid(_encoder, "setFragmentBytes:length:atIndex:", &constants, (nuint)sizeof(GpuDrawParameters), (nuint)0);
        SendVoid(_encoder, "setFragmentTexture:atIndex:", texture != 0 ? texture : _solidTexture, (nuint)0);
        SendVoid(_encoder, "drawPrimitives:vertexStart:vertexCount:", (nuint)PrimitiveTypeTriangle, (nuint)0, (nuint)6);
    }

    private nint CreateTexture(int width, int height, ReadOnlySpan<byte> pixels, bool coverage)
    {
        nint pool = ((delegate* unmanaged[Cdecl]<nint>)_objcAutoreleasePoolPush)();
        try
        {
            nint descriptor = SendObject(Class("MTLTextureDescriptor"), "texture2DDescriptorWithPixelFormat:width:height:mipmapped:",
                coverage ? (nuint)10 : (nuint)70, (nuint)width, (nuint)height, false);
            if (descriptor == 0) throw new InvalidOperationException("Metal did not create a texture descriptor.");
            SendVoid(descriptor, "setUsage:", (nuint)TextureUsageShaderRead);
            nint texture = SendObject(_device, "newTextureWithDescriptor:", descriptor);
            if (texture == 0) throw new InvalidOperationException("Metal did not create a source texture.");
            fixed (byte* bytes = pixels)
                SendVoid(texture, "replaceRegion:mipmapLevel:withBytes:bytesPerRow:",
                    new MTLRegion { Origin = default, Size = new MTLSize((nuint)width, (nuint)height, 1) }, (nuint)0,
                    bytes, (nuint)(width * (coverage ? 1 : 4)));
            return texture;
        }
        finally
        {
            ((delegate* unmanaged[Cdecl]<nint, void>)_objcAutoreleasePoolPop)(pool);
        }
    }

    private void VerifyAccess()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (Environment.CurrentManagedThreadId != _ownerThread) throw new InvalidOperationException("Metal drawing must run on the creating thread.");
    }
    private void VerifyDrawing() { VerifyAccess(); if (!_drawing) throw new InvalidOperationException("Metal drawing requires an active pass."); }

    public void Dispose()
    {
        if (_disposed) return;
        VerifyAccess();
        _disposed = true;
        try
        {
            if (_drawing)
            {
                SendVoid(_encoder, "endEncoding");
            }
        }
        finally
        {
            if (_drawing)
            {
                Release(_encoder);
                Release(_drawable);
                Release(_commandBuffer);
                _drawing = false;
            }
            _encoder = _drawable = _commandBuffer = 0;
            Release(_solidTexture);
            Release(_pipeline);
            Release(_queue);
        }
    }

    private static nint Class(string name) { byte[] bytes = Encoding.UTF8.GetBytes(name + "\0"); fixed (byte* p = bytes) return objc_getClass(p); }
    private static nint Selector(string name) { byte[] bytes = Encoding.UTF8.GetBytes(name + "\0"); fixed (byte* p = bytes) return sel_registerName(p); }
    private static nint CreateString(string value) { byte[] bytes = Encoding.UTF8.GetBytes(value + "\0"); fixed (byte* p = bytes) return SendObject(Class("NSString"), "stringWithUTF8String:", p); }
    private static nint Retain(nint value) => value == 0 ? 0 : SendObject(value, "retain");
    private static void Release(nint value) { if (value != 0) SendVoid(value, "release"); }
    private static nint SendObject(nint target, string selector) => ((delegate* unmanaged[Cdecl]<nint, nint, nint>)_objcMsgSend)(target, Selector(selector));
    private static nint SendObject(nint target, string selector, nint value) => ((delegate* unmanaged[Cdecl]<nint, nint, nint, nint>)_objcMsgSend)(target, Selector(selector), value);
    private static nint SendObject(nint target, string selector, byte* value) => ((delegate* unmanaged[Cdecl]<nint, nint, byte*, nint>)_objcMsgSend)(target, Selector(selector), value);
    private static nint SendObject(nint target, string selector, nuint value) => ((delegate* unmanaged[Cdecl]<nint, nint, nuint, nint>)_objcMsgSend)(target, Selector(selector), value);
    private static nint SendObject(nint target, string selector, nuint first, nuint second, nuint third, bool fourth) => ((delegate* unmanaged[Cdecl]<nint, nint, nuint, nuint, nuint, byte, nint>)_objcMsgSend)(target, Selector(selector), first, second, third, fourth ? (byte)1 : (byte)0);
    private static nint SendObject(nint target, string selector, nint first, nint second) => ((delegate* unmanaged[Cdecl]<nint, nint, nint, nint, nint>)_objcMsgSend)(target, Selector(selector), first, second);
    private static nint SendObjectWithError(nint target, string selector, nint first, nint second, nint* error) => ((delegate* unmanaged[Cdecl]<nint, nint, nint, nint, nint*, nint>)_objcMsgSend)(target, Selector(selector), first, second, error);
    private static nint SendObjectWithError(nint target, string selector, nint first, nint* error) => ((delegate* unmanaged[Cdecl]<nint, nint, nint, nint*, nint>)_objcMsgSend)(target, Selector(selector), first, error);
    private static void SendVoid(nint target, string selector) => ((delegate* unmanaged[Cdecl]<nint, nint, void>)_objcMsgSend)(target, Selector(selector));
    private static void SendVoid(nint target, string selector, nint value) => ((delegate* unmanaged[Cdecl]<nint, nint, nint, void>)_objcMsgSend)(target, Selector(selector), value);
    private static void SendVoid(nint target, string selector, nuint value) => ((delegate* unmanaged[Cdecl]<nint, nint, nuint, void>)_objcMsgSend)(target, Selector(selector), value);
    private static void SendVoid(nint target, string selector, bool value) => ((delegate* unmanaged[Cdecl]<nint, nint, byte, void>)_objcMsgSend)(target, Selector(selector), value ? (byte)1 : (byte)0);
    private static void SendVoid(nint target, string selector, nint first, nuint second) => ((delegate* unmanaged[Cdecl]<nint, nint, nint, nuint, void>)_objcMsgSend)(target, Selector(selector), first, second);
    private static void SendVoid(nint target, string selector, nint first, nuint second, nuint third) => ((delegate* unmanaged[Cdecl]<nint, nint, nint, nuint, nuint, void>)_objcMsgSend)(target, Selector(selector), first, second, third);
    private static void SendVoid(nint target, string selector, nuint first, nuint second, nuint third) => ((delegate* unmanaged[Cdecl]<nint, nint, nuint, nuint, nuint, void>)_objcMsgSend)(target, Selector(selector), first, second, third);
    private static void SendVoid(nint target, string selector, nint first, nint second, nuint third) => ((delegate* unmanaged[Cdecl]<nint, nint, nint, nint, nuint, void>)_objcMsgSend)(target, Selector(selector), first, second, third);
    private static void SendVoid(nint target, string selector, void* first, nuint second, nuint third) => ((delegate* unmanaged[Cdecl]<nint, nint, void*, nuint, nuint, void>)_objcMsgSend)(target, Selector(selector), first, second, third);
    private static void SendVoid(nint target, string selector, MTLRegion region, nuint level, byte* bytes, nuint rowBytes) => ((delegate* unmanaged[Cdecl]<nint, nint, MTLRegion, nuint, byte*, nuint, void>)_objcMsgSend)(target, Selector(selector), region, level, bytes, rowBytes);
    private static void SendVoid(nint target, string selector, CGSize size) => ((delegate* unmanaged[Cdecl]<nint, nint, CGSize, void>)_objcMsgSend)(target, Selector(selector), size);
    private static void SendVoid(nint target, string selector, MTLClearColor colour) => ((delegate* unmanaged[Cdecl]<nint, nint, MTLClearColor, void>)_objcMsgSend)(target, Selector(selector), colour);
    private static nuint GetNUInt(nint target, string selector) => ((delegate* unmanaged[Cdecl]<nint, nint, nuint>)_objcMsgSend)(target, Selector(selector));
    private static Exception NativeError(string prefix, nint error)
    {
        if (error == 0) return new InvalidOperationException(prefix);
        nint description = SendObject(error, "localizedDescription");
        byte* text = ((delegate* unmanaged[Cdecl]<nint, nint, byte*>)_objcMsgSend)(description, Selector("UTF8String"));
        return new InvalidOperationException($"{prefix}: {Marshal.PtrToStringUTF8((nint)text)}");
    }

    internal static GpuRenderSession CreateSession(nint borrowedMetalLayer) =>
        new("Metal", new MetalSurface(borrowedMetalLayer));

    [DllImport("/usr/lib/libobjc.A.dylib")] private static extern nint objc_getClass(byte* name);
    [DllImport("/usr/lib/libobjc.A.dylib")] private static extern nint sel_registerName(byte* name);

    [StructLayout(LayoutKind.Sequential)] private struct CGSize(double width, double height) { public double Width = width; public double Height = height; }
    [StructLayout(LayoutKind.Sequential)] private struct MTLSize(nuint width, nuint height, nuint depth) { public nuint Width = width; public nuint Height = height; public nuint Depth = depth; }
    [StructLayout(LayoutKind.Sequential)] private struct MTLOrigin { public nuint X, Y, Z; }
    [StructLayout(LayoutKind.Sequential)] private struct MTLRegion { public MTLOrigin Origin; public MTLSize Size; }
    [StructLayout(LayoutKind.Sequential)] private struct MTLClearColor(double red, double green, double blue, double alpha) { public double Red = red; public double Green = green; public double Blue = blue; public double Alpha = alpha; }
}
