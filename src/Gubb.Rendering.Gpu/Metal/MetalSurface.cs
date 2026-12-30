using System.Collections.Generic;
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
    private const ulong TextureUsageRenderTarget = 1 << 2;
    private const ulong PrimitiveTypeTriangle = 3;
    private const ulong LoadActionClear = 2;
    private const ulong LoadActionLoad = 1;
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
            if (p.x < d.roundedClipBounds.x + tl.x && p.y < d.roundedClipBounds.y + tl.y &&
                outsideEllipse(p, d.roundedClipBounds.xy + tl, tl)) return true;
            if (p.x >= d.roundedClipBounds.x + size.x - tr.x && p.y < d.roundedClipBounds.y + tr.y &&
                outsideEllipse(p, float2(d.roundedClipBounds.x + size.x - tr.x, d.roundedClipBounds.y + tr.y), tr)) return true;
            if (p.x >= d.roundedClipBounds.x + size.x - br.x && p.y >= d.roundedClipBounds.y + size.y - br.y &&
                outsideEllipse(p, d.roundedClipBounds.xy + size - br, br)) return true;
            if (p.x < d.roundedClipBounds.x + bl.x && p.y >= d.roundedClipBounds.y + size.y - bl.y &&
                outsideEllipse(p, float2(d.roundedClipBounds.x + bl.x, d.roundedClipBounds.y + size.y - bl.y), bl)) return true;
            return false;
        }
        float3 gradientStop(float packed) {
            uint rgb = uint(packed);
            return float3((rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255);
        }
        float3 gradientColour(float position, constant Draw& d) {
            int stopCount = int(d.shape.w);
            float3 result = gradientStop(d.colour.x) / 255.0;
            if (position >= d.border[stopCount - 1]) {
                result = gradientStop(d.colour[stopCount - 1]) / 255.0;
            } else {
                for (int stop = 1; stop < stopCount; stop++) {
                    float startOffset = d.border[stop - 1];
                    float endOffset = d.border[stop];
                    if (position <= endOffset) {
                        float amount = clamp((position - startOffset) / (endOffset - startOffset), 0.0, 1.0);
                        float3 bytes = mix(gradientStop(d.colour[stop - 1]), gradientStop(d.colour[stop]), amount);
                        result = floor(bytes + 0.5) / 255.0;
                        break;
                    }
                }
            }
            return result;
        }
        float roundedGradientCoverage(float2 localPixel, constant Draw& d) {
            float2 size = d.roundedClipBounds.zw;
            float radius = d.clipTop.x;

            float pixelTop = floor(localPixel.y);
            float pixelLeft = floor(localPixel.x);
            bool straightRow = pixelTop >= d.roundedClipBounds.y + radius &&
                pixelTop + 1.0 <= d.roundedClipBounds.y + size.y - radius;
            if (straightRow) return 1.0;

            float coverage = 0.0;
            for (int sampleIndex = 0; sampleIndex < 4; sampleIndex++) {
                float sampleY = pixelTop + float(sampleIndex) * 0.25 + 0.125;
                float edgeDistance = min(max(sampleY - d.roundedClipBounds.y, 0.0),
                    max(d.roundedClipBounds.y + size.y - sampleY, 0.0));
                if (edgeDistance >= radius) {
                    // A straight sample covers the snapped row even when neighbouring samples curve.
                    coverage += 0.25;
                    continue;
                }
                float curveDistance = radius - edgeDistance;
                float horizontalInset = radius - sqrt(max(0.0, radius * radius - curveDistance * curveDistance));
                float left = d.roundedClipBounds.x + horizontalInset;
                float right = d.roundedClipBounds.x + size.x - horizontalInset;
                coverage += max(0.0, min(pixelLeft + 1.0, right) - max(pixelLeft, left)) * 0.25;
            }

            return clamp(coverage, 0.0, 1.0);
        }
        fragment float4 fragmentMain(Out i [[stage_in]], constant Draw& d [[buffer(0)]],
            texture2d<float> source [[texture(0)]]) {
            float2 p = i.position.xy;
            if (p.x < d.clipBounds.x || p.y < d.clipBounds.y || p.x >= d.clipBounds.x + d.clipBounds.z ||
                p.y >= d.clipBounds.y + d.clipBounds.w) discard_fragment();
            // Modes 5 and 6 use the clip fields for the gradient's own contour.
            bool roundedGradient = d.shape.z > 4.5 && d.shape.z < 6.5;
            if (!roundedGradient && outsideClip(p, d)) discard_fragment();
            constexpr sampler s(coord::normalized, address::clamp_to_edge, filter::nearest);
            if (d.shape.z > 2.5 && d.shape.z < 6.5) {
                float2 relative = i.local - d.borderBottom.xy;
                bool radial = (d.shape.z > 3.5 && d.shape.z < 4.5) || d.shape.z > 5.5;
                float position = radial
                    ? length(relative * d.borderBottom.zw)
                    : 0.5 + dot(relative, d.borderBottom.zw);
                float coverage = roundedGradient ? roundedGradientCoverage(i.local, d) : 1.0;
                if (coverage <= 0.0) discard_fragment();
                return float4(gradientColour(position, d), coverage);
            }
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
        struct LayerPass {
            float4 bounds, clip, roundedClip, clipTop, clipBottom, viewport, effect, mirrorBounds;
        };
        struct LayerOut { float4 position [[position]]; float2 uv; };
        vertex LayerOut vertexLayer(uint id [[vertex_id]], constant LayerPass& p [[buffer(0)]]) {
            float2 uv;
            if (id == 0 || id == 3) uv = float2(0, 0);
            else if (id == 1) uv = float2(1, 0);
            else if (id == 2 || id == 4) uv = float2(1, 1);
            else uv = float2(0, 1);
            float2 pixel = p.bounds.xy + uv * p.bounds.zw;
            LayerOut o;
            o.position = float4(pixel.x / p.viewport.x * 2.0 - 1.0,
                1.0 - pixel.y / p.viewport.y * 2.0, 0, 1);
            o.uv = uv;
            return o;
        }
        bool layerOutsideEllipse(float2 p, float2 centre, float2 radii) {
            if (radii.x <= 0 || radii.y <= 0) return false;
            float2 n = (p - centre) / radii;
            return dot(n, n) > 1.0;
        }
        bool layerOutsideRoundedClip(float2 p, constant LayerPass& d) {
            float2 size = d.roundedClip.zw;
            if (size.x < 0 || size.y < 0) return false;
            if (size.x <= 0 || size.y <= 0 || p.x < d.roundedClip.x || p.y < d.roundedClip.y ||
                p.x >= d.roundedClip.x + size.x || p.y >= d.roundedClip.y + size.y) return true;
            float2 tl = d.clipTop.xy, tr = d.clipTop.zw, br = d.clipBottom.xy, bl = d.clipBottom.zw;
            if (p.x < d.roundedClip.x + tl.x && p.y < d.roundedClip.y + tl.y &&
                layerOutsideEllipse(p, d.roundedClip.xy + tl, tl)) return true;
            if (p.x >= d.roundedClip.x + size.x - tr.x && p.y < d.roundedClip.y + tr.y &&
                layerOutsideEllipse(p, float2(d.roundedClip.x + size.x - tr.x, d.roundedClip.y + tr.y), tr)) return true;
            if (p.x >= d.roundedClip.x + size.x - br.x && p.y >= d.roundedClip.y + size.y - br.y &&
                layerOutsideEllipse(p, d.roundedClip.xy + size - br, br)) return true;
            if (p.x < d.roundedClip.x + bl.x && p.y >= d.roundedClip.y + size.y - bl.y &&
                layerOutsideEllipse(p, float2(d.roundedClip.x + bl.x, d.roundedClip.y + size.y - bl.y), bl)) return true;
            return false;
        }
        float4 layerSample(texture2d<float> tex, float2 pos, float2 size, bool transparent) {
            if (!transparent) pos = clamp(pos, 0.0, size - 1.0);
            int2 lo = int2(floor(pos));
            int2 hi = lo + 1;
            float2 f = pos - float2(lo);
            int2 maxp = int2(size) - 1;
            float4 a = 0;
            float4 b = 0;
            float4 c = 0;
            float4 e = 0;
            if (all(lo >= 0) && all(lo <= maxp)) a = tex.read(uint2(lo));
            if (hi.x >= 0 && hi.x <= maxp.x && lo.y >= 0 && lo.y <= maxp.y)
                b = tex.read(uint2(hi.x, lo.y));
            if (lo.x >= 0 && lo.x <= maxp.x && hi.y >= 0 && hi.y <= maxp.y)
                c = tex.read(uint2(lo.x, hi.y));
            if (all(hi >= 0) && all(hi <= maxp)) e = tex.read(uint2(hi));
            return mix(mix(a, b, f.x), mix(c, e, f.x), f.y);
        }
        float layerMirrorCoordinate(float p, float start, float extent) {
            if (extent <= 1.0) return start;
            float last = extent - 1.0;
            float period = 2.0 * last;
            float local = fmod(p - start, period);
            if (local < 0) local += period;
            return start + (local <= last ? local : period - local);
        }
        fragment float4 fragmentLayer(LayerOut i [[stage_in]], constant LayerPass& d [[buffer(0)]],
            texture2d<float> source [[texture(0)]], texture2d<float> original [[texture(1)]],
            texture2d<float> backdrop [[texture(2)]], texture2d<float> coverageMask [[texture(3)]]) {
            float2 p = i.position.xy;
            if (p.x < d.clip.x || p.y < d.clip.y || p.x >= d.clip.x + d.clip.z ||
                p.y >= d.clip.y + d.clip.w || layerOutsideRoundedClip(p, d)) discard_fragment();
            float2 centre = i.uv * d.viewport.zw - 0.5;
            if (d.effect.x == 0) {
                float4 foreground = layerSample(source, centre, d.viewport.zw, false);
                if (d.effect.z > 0.5) {
                    uint2 size = uint2(d.viewport.zw);
                    uint2 texel = min(uint2(i.uv * d.viewport.zw), size - 1u);
                    foreground *= coverageMask.read(texel).r;
                }
                return foreground * saturate(d.effect.y);
            }
            if (d.effect.x == 3) {
                float4 before = layerSample(original, centre, d.viewport.zw, false);
                float4 fore = layerSample(source, centre, d.viewport.zw, false);
                float4 back = layerSample(backdrop, centre, d.viewport.zw, false);
                return mix(before, fore + back * (1.0 - fore.a), saturate(d.effect.y));
            }
            float sigma = min(max(d.effect.z, 0.0), 1.0e20);
            if (sigma <= 0.0) {
                float2 sampleAt = centre;
                if (d.effect.w > 0.5) {
                    sampleAt.x = layerMirrorCoordinate(sampleAt.x, d.mirrorBounds.x, d.mirrorBounds.z);
                    sampleAt.y = layerMirrorCoordinate(sampleAt.y, d.mirrorBounds.y, d.mirrorBounds.w);
                }
                return layerSample(source, sampleAt, d.viewport.zw, true);
            }
            float support = min(3.0 * sigma, 3.0e20);
            int radius = min(int(ceil(min(support, 49.0))), 48);
            float spacing = support / radius;
            float2 axis = d.effect.x == 1 ? float2(1, 0) : float2(0, 1);
            float4 sum = 0;
            float total = 0;
            for (int offset = -radius; offset <= radius; offset++) {
                float distance = offset * spacing;
                float normal = distance / sigma;
                float weight = exp(-0.5 * normal * normal);
                float2 at = centre + axis * distance;
                if (d.effect.w > 0.5) {
                    at.x = layerMirrorCoordinate(at.x, d.mirrorBounds.x, d.mirrorBounds.z);
                    at.y = layerMirrorCoordinate(at.y, d.mirrorBounds.y, d.mirrorBounds.w);
                }
                sum += layerSample(source, at, d.viewport.zw, true) * weight;
                total += weight;
            }
            return sum / total;
        }
        """;

    private readonly int _ownerThread = Environment.CurrentManagedThreadId;
    private readonly nint _layer;
    private readonly bool _wasFramebufferOnly;
    private readonly nint _device;
    private readonly nint _queue;
    private readonly nint _pipeline;
    private readonly nint _layerPipeline;
    private readonly nint _layerBlendPipeline;
    private int _width;
    private int _height;
    private bool _drawing;
    private bool _disposed;
    private readonly List<MetalLayer> _frameLayers = new();
    private nint _commandBuffer;
    private nint _encoder;
    private nint _drawable;
    private nint _solidTexture;
    private nint _targetTexture;
    private int _targetWidth;
    private int _targetHeight;
    private static nint _objcMsgSend;
    private static nint _objcAutoreleasePoolPush;
    private static nint _objcAutoreleasePoolPop;

    internal MetalSurface(nint borrowedMetalLayer)
    {
        if (borrowedMetalLayer == 0) throw new ArgumentNullException(nameof(borrowedMetalLayer));
        _layer = borrowedMetalLayer;
        _wasFramebufferOnly = GetBool(_layer, "framebufferOnly");
        if (GetNUInt(_layer, "pixelFormat") != (nuint)PixelFormatBgra8Unorm)
            throw new InvalidOperationException("The borrowed CAMetalLayer must use BGRA8Unorm.");
        _device = SendObject(_layer, "device");
        if (_device == 0) throw new InvalidOperationException("The borrowed CAMetalLayer has no Metal device.");
        nint constructorPool = ((delegate* unmanaged[Cdecl]<nint>)_objcAutoreleasePoolPush)();

        nint queue = 0, library = 0, vertex = 0, fragment = 0, descriptor = 0, attachments = 0, attachment = 0;
        nint layerVertex = 0, layerFragment = 0, layerDescriptor = 0, layerAttachments = 0, layerAttachment = 0;
        try
        {
            if (_wasFramebufferOnly)
                SendVoid(_layer, "setFramebufferOnly:", false);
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
            layerVertex = SendObject(library, "newFunctionWithName:", CreateString("vertexLayer"));
            layerFragment = SendObject(library, "newFunctionWithName:", CreateString("fragmentLayer"));
            if (layerVertex == 0 || layerFragment == 0)
                throw new InvalidOperationException("The Metal library did not contain its layer entry points.");
            layerDescriptor = SendObject(Class("MTLRenderPipelineDescriptor"), "new");
            SendVoid(layerDescriptor, "setVertexFunction:", layerVertex);
            SendVoid(layerDescriptor, "setFragmentFunction:", layerFragment);
            layerAttachments = SendObject(layerDescriptor, "colorAttachments");
            layerAttachment = SendObject(layerAttachments, "objectAtIndexedSubscript:", (nuint)0);
            SendVoid(layerAttachment, "setPixelFormat:", (nuint)PixelFormatBgra8Unorm);
            error = 0;
            _layerPipeline = SendObjectWithError(_device, "newRenderPipelineStateWithDescriptor:error:", layerDescriptor, &error);
            if (_layerPipeline == 0) throw NativeError("Metal layer pipeline creation failed", error);
            SendVoid(layerAttachment, "setBlendingEnabled:", true);
            SendVoid(layerAttachment, "setSourceRGBBlendFactor:", (nuint)BlendFactorOne);
            SendVoid(layerAttachment, "setDestinationRGBBlendFactor:", (nuint)BlendFactorOneMinusSourceAlpha);
            SendVoid(layerAttachment, "setSourceAlphaBlendFactor:", (nuint)BlendFactorOne);
            SendVoid(layerAttachment, "setDestinationAlphaBlendFactor:", (nuint)BlendFactorOneMinusSourceAlpha);
            error = 0;
            _layerBlendPipeline = SendObjectWithError(_device, "newRenderPipelineStateWithDescriptor:error:", layerDescriptor, &error);
            if (_layerBlendPipeline == 0) throw NativeError("Metal layer blend pipeline creation failed", error);
            _queue = queue;
            queue = 0;
            _solidTexture = CreateTexture(1, 1, new byte[] { 0, 0, 0, 0 }, false);
        }
        catch
        {
            Release(_pipeline);
            Release(_layerPipeline);
            Release(_layerBlendPipeline);
            Release(_solidTexture);
            Release(_queue);
            if (_wasFramebufferOnly)
                SendVoid(_layer, "setFramebufferOnly:", true);
            throw;
        }
        finally
        {
            Release(descriptor);
            Release(layerDescriptor);
            Release(layerVertex);
            Release(layerFragment);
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
            _targetTexture = SendObject(_drawable, "texture");
            _targetWidth = _width;
            _targetHeight = _height;
            OpenEncoder(clear: true, opaqueClear: true);
            _drawing = true;
        }
        catch
        {
            if (_encoder != 0)
                SendVoid(_encoder, "endEncoding");
            Release(_encoder);
            Release(_drawable);
            Release(_commandBuffer);
            _encoder = _drawable = _commandBuffer = 0;
            _targetTexture = 0;
            throw;
        }
        finally
        {
            ((delegate* unmanaged[Cdecl]<nint, void>)_objcAutoreleasePoolPop)(pool);
        }
    }

    public IGpuLayer CreateLayer(int width, int height)
    {
        VerifyDrawing();
        if (width < 1 || height < 1) throw new ArgumentOutOfRangeException(nameof(width));
        nint pool = ((delegate* unmanaged[Cdecl]<nint>)_objcAutoreleasePoolPush)();
        nint descriptor = 0;
        nint texture = 0;
        try
        {
            descriptor = SendObject(Class("MTLTextureDescriptor"),
                "texture2DDescriptorWithPixelFormat:width:height:mipmapped:",
                (nuint)PixelFormatBgra8Unorm, (nuint)width, (nuint)height, false);
            if (descriptor == 0) throw new InvalidOperationException("Metal did not create a layer texture descriptor.");
            SendVoid(descriptor, "setUsage:", (nuint)(TextureUsageShaderRead | TextureUsageRenderTarget));
            texture = SendObject(_device, "newTextureWithDescriptor:", descriptor);
            if (texture == 0) throw new InvalidOperationException("Metal did not create a layer texture.");
            var layer = new MetalLayer(texture, width, height);
            _frameLayers.Add(layer);
            texture = 0;
            return layer;
        }
        finally
        {
            Release(texture);
            ((delegate* unmanaged[Cdecl]<nint, void>)_objcAutoreleasePoolPop)(pool);
        }
    }

    public void SetTarget(IGpuLayer? target, bool clear)
    {
        VerifyDrawing();
        MetalLayer? layer = target is null ? null : RequireLayer(target);
        EndEncoder();
        _targetTexture = layer?.Texture ?? SendObject(_drawable, "texture");
        _targetWidth = layer?.Width ?? _width;
        _targetHeight = layer?.Height ?? _height;
        OpenEncoder(clear, opaqueClear: layer is null);
    }

    public void CopyTarget(IGpuLayer destination, int x, int y)
    {
        VerifyDrawing();
        MetalLayer layer = RequireLayer(destination);
        if (x < 0 || y < 0 || (long)x + layer.Width > _targetWidth || (long)y + layer.Height > _targetHeight)
            throw new ArgumentOutOfRangeException(nameof(x), "The source region must fit inside the current Metal target.");

        EndEncoder();
        nint pool = ((delegate* unmanaged[Cdecl]<nint>)_objcAutoreleasePoolPush)();
        nint blit = 0;
        try
        {
            blit = Retain(SendObject(_commandBuffer, "blitCommandEncoder"));
            if (blit == 0) throw new InvalidOperationException("Metal did not create a blit encoder.");
            SendVoid(blit, "copyFromTexture:sourceSlice:sourceLevel:sourceOrigin:sourceSize:toTexture:destinationSlice:destinationLevel:destinationOrigin:",
                _targetTexture, (nuint)0, (nuint)0, new MTLOrigin { X = (nuint)x, Y = (nuint)y },
                new MTLSize((nuint)layer.Width, (nuint)layer.Height, 1), layer.Texture,
                (nuint)0, (nuint)0, default(MTLOrigin));
        }
        finally
        {
            try
            {
                if (blit != 0) SendVoid(blit, "endEncoding");
            }
            finally
            {
                Release(blit);
                ((delegate* unmanaged[Cdecl]<nint, void>)_objcAutoreleasePoolPop)(pool);
            }
        }

        OpenEncoder(clear: false);
    }

    public void DrawLayer(in GpuLayerPass pass, IGpuLayer source, IGpuLayer? original = null,
        IGpuLayer? backdrop = null, ReadOnlyMemory<byte>? coverageMask = null)
    {
        VerifyDrawing();
        MetalLayer sourceLayer = RequireLayer(source);
        MetalLayer? originalLayer = original is null ? null : RequireLayer(original);
        MetalLayer? backdropLayer = backdrop is null ? null : RequireLayer(backdrop);
        nint maskTexture = 0;
        try
        {
            if (coverageMask is { } mask)
            {
                if (mask.Length != checked(sourceLayer.Width * sourceLayer.Height))
                    throw new ArgumentException("A layer coverage mask must match the source layer dimensions.", nameof(coverageMask));
                maskTexture = CreateTexture(sourceLayer.Width, sourceLayer.Height, mask.Span, true);
            }
            GpuLayerPass constants = pass;
            SendVoid(_encoder, "setRenderPipelineState:", pass.Effect.X == 0 ? _layerBlendPipeline : _layerPipeline);
            SendVoid(_encoder, "setVertexBytes:length:atIndex:", &constants, (nuint)sizeof(GpuLayerPass), (nuint)0);
            SendVoid(_encoder, "setFragmentBytes:length:atIndex:", &constants, (nuint)sizeof(GpuLayerPass), (nuint)0);
            SendVoid(_encoder, "setFragmentTexture:atIndex:", sourceLayer.Texture, (nuint)0);
            SendVoid(_encoder, "setFragmentTexture:atIndex:", originalLayer?.Texture ?? sourceLayer.Texture, (nuint)1);
            SendVoid(_encoder, "setFragmentTexture:atIndex:", backdropLayer?.Texture ?? sourceLayer.Texture, (nuint)2);
            SendVoid(_encoder, "setFragmentTexture:atIndex:", maskTexture != 0 ? maskTexture : sourceLayer.Texture, (nuint)3);
            SendVoid(_encoder, "drawPrimitives:vertexStart:vertexCount:", (nuint)PrimitiveTypeTriangle, (nuint)0, (nuint)6);
            SendVoid(_encoder, "setRenderPipelineState:", _pipeline);
        }
        finally
        {
            Release(maskTexture);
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
            _targetTexture = 0;
            ReleaseFrameLayers();
        }
    }

    public void AbortDraw(Exception replayFailure)
    {
        ArgumentNullException.ThrowIfNull(replayFailure);
        VerifyDrawing();
        nint commandBuffer = _commandBuffer;
        try
        {
            if (_encoder != 0)
            {
                SendVoid(_encoder, "endEncoding");
                Release(_encoder);
                _encoder = 0;
            }
            if (commandBuffer != 0)
            {
                SendVoid(commandBuffer, "commit");
                SendVoid(commandBuffer, "waitUntilCompleted");
            }
        }
        finally
        {
            Release(_encoder);
            Release(_drawable);
            Release(commandBuffer);
            _encoder = _drawable = _commandBuffer = 0;
            _targetTexture = 0;
            _drawing = false;
            ReleaseFrameLayers();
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

    private void OpenEncoder(bool clear, bool opaqueClear = false)
    {
        nint pool = ((delegate* unmanaged[Cdecl]<nint>)_objcAutoreleasePoolPush)();
        try
        {
            nint pass = SendObject(Class("MTLRenderPassDescriptor"), "renderPassDescriptor");
            nint attachments = SendObject(pass, "colorAttachments");
            nint colour = SendObject(attachments, "objectAtIndexedSubscript:", (nuint)0);
            SendVoid(colour, "setTexture:", _targetTexture);
            SendVoid(colour, "setLoadAction:", (nuint)(clear ? LoadActionClear : LoadActionLoad));
            SendVoid(colour, "setStoreAction:", (nuint)StoreActionStore);
            if (clear) SendVoid(colour, "setClearColor:", new MTLClearColor(0, 0, 0, opaqueClear ? 1 : 0));
            _encoder = Retain(SendObject(_commandBuffer, "renderCommandEncoderWithDescriptor:", pass));
            if (_encoder == 0) throw new InvalidOperationException("Metal did not create a render encoder.");
            SendVoid(_encoder, "setRenderPipelineState:", _pipeline);
            SendVoid(_encoder, "setCullMode:", (nuint)0);
        }
        finally
        {
            ((delegate* unmanaged[Cdecl]<nint, void>)_objcAutoreleasePoolPop)(pool);
        }
    }

    private void EndEncoder()
    {
        SendVoid(_encoder, "endEncoding");
        Release(_encoder);
        _encoder = 0;
    }

    private MetalLayer RequireLayer(IGpuLayer layer) =>
        layer is MetalLayer native && _frameLayers.Contains(native) && native.Texture != 0
            ? native
            : throw new InvalidOperationException("A Metal surface can only use layers created during the current drawing pass.");

    private void ReleaseFrameLayers()
    {
        foreach (MetalLayer layer in _frameLayers)
            layer.Release();
        _frameLayers.Clear();
    }

    private sealed class MetalLayer(nint texture, int width, int height) : IGpuLayer
    {
        internal nint Texture { get; private set; } = texture;
        internal int Width { get; } = width;
        internal int Height { get; } = height;
        internal void Release()
        {
            MetalSurface.Release(Texture);
            Texture = 0;
        }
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
        try
        {
            if (_drawing)
            {
                AbortDraw(new ObjectDisposedException(nameof(MetalSurface)));
            }
        }
        finally
        {
            _disposed = true;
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
            Release(_layerPipeline);
            Release(_layerBlendPipeline);
            Release(_queue);
            ReleaseFrameLayers();
            if (_wasFramebufferOnly)
                SendVoid(_layer, "setFramebufferOnly:", true);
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
    private static void SendVoid(nint target, string selector, nint source, nuint sourceSlice, nuint sourceLevel,
        MTLOrigin sourceOrigin, MTLSize sourceSize, nint destination, nuint destinationSlice,
        nuint destinationLevel, MTLOrigin destinationOrigin) =>
        ((delegate* unmanaged[Cdecl]<nint, nint, nint, nuint, nuint, MTLOrigin, MTLSize, nint, nuint, nuint, MTLOrigin, void>)_objcMsgSend)(
            target, Selector(selector), source, sourceSlice, sourceLevel, sourceOrigin, sourceSize,
            destination, destinationSlice, destinationLevel, destinationOrigin);
    private static void SendVoid(nint target, string selector, CGSize size) => ((delegate* unmanaged[Cdecl]<nint, nint, CGSize, void>)_objcMsgSend)(target, Selector(selector), size);
    private static void SendVoid(nint target, string selector, MTLClearColor colour) => ((delegate* unmanaged[Cdecl]<nint, nint, MTLClearColor, void>)_objcMsgSend)(target, Selector(selector), colour);
    private static nuint GetNUInt(nint target, string selector) => ((delegate* unmanaged[Cdecl]<nint, nint, nuint>)_objcMsgSend)(target, Selector(selector));
    private static bool GetBool(nint target, string selector) =>
        ((delegate* unmanaged[Cdecl]<nint, nint, byte>)_objcMsgSend)(target, Selector(selector)) != 0;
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
