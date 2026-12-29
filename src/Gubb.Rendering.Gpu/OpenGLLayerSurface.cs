using System.Numerics;

namespace Gubb.Rendering.Gpu;

internal sealed unsafe partial class OpenGLSurface
{
    private const string LayerVertexSource = """
        #version 330 core
        uniform vec4 bounds;
        uniform vec4 clipBounds;
        uniform vec4 viewport;
        out vec2 uv;
        void main() {
            vec2 corner = vec2((gl_VertexID == 1 || gl_VertexID == 3) ? 1.0 : 0.0,
                              (gl_VertexID >= 2) ? 1.0 : 0.0);
            vec2 boundsEnd = bounds.xy + bounds.zw;
            vec2 visibleStart = max(min(bounds.xy, boundsEnd), clipBounds.xy);
            vec2 visibleEnd = min(max(bounds.xy, boundsEnd), clipBounds.xy + clipBounds.zw);
            if (any(lessThanEqual(visibleEnd, visibleStart)) || any(equal(bounds.zw, vec2(0.0)))) {
                gl_Position = vec4(-2.0, -2.0, 0.0, 1.0);
                uv = vec2(0.0);
                return;
            }
            vec2 uvStart = (visibleStart - bounds.xy) / bounds.zw;
            vec2 uvEnd = (visibleEnd - bounds.xy) / bounds.zw;
            vec2 pixel = mix(visibleStart, visibleEnd, corner);
            gl_Position = vec4(pixel.x / viewport.x * 2.0 - 1.0,
                               1.0 - pixel.y / viewport.y * 2.0, 0.0, 1.0);
            uv = mix(uvStart, uvEnd, corner);
        }
        """;

    private const string LayerFragmentSource = """
        #version 330 core
        uniform vec4 bounds;
        uniform vec4 clipBounds;
        uniform vec4 roundedClipBounds;
        uniform vec4 clipTop;
        uniform vec4 clipBottom;
        uniform vec4 viewport;
        uniform vec4 effect;
        uniform vec4 mirrorBounds;
        uniform sampler2D sourceTexture;
        uniform sampler2D originalTexture;
        uniform sampler2D backdropTexture;
        uniform sampler2D coverageMaskTexture;
        in vec2 uv;
        out vec4 fragmentColour;
        bool outsideEllipse(vec2 p, vec2 centre, vec2 radii) {
            if (radii.x <= 0.0 || radii.y <= 0.0) return false;
            vec2 n = (p - centre) / radii;
            return dot(n, n) > 1.0;
        }
        bool outsideClip(vec2 p) {
            vec2 size = roundedClipBounds.zw;
            if (size.x < 0.0 || size.y < 0.0) return false;
            if (size.x <= 0.0 || size.y <= 0.0 || p.x < roundedClipBounds.x || p.y < roundedClipBounds.y ||
                p.x >= roundedClipBounds.x + size.x || p.y >= roundedClipBounds.y + size.y) return true;
            vec2 tl = clipTop.xy, tr = clipTop.zw, br = clipBottom.xy, bl = clipBottom.zw;
            if (p.x < roundedClipBounds.x + tl.x && p.y < roundedClipBounds.y + tl.y &&
                outsideEllipse(p, roundedClipBounds.xy + tl, tl)) return true;
            if (p.x >= roundedClipBounds.x + size.x - tr.x && p.y < roundedClipBounds.y + tr.y &&
                outsideEllipse(p, vec2(roundedClipBounds.x + size.x - tr.x, roundedClipBounds.y + tr.y), tr)) return true;
            if (p.x >= roundedClipBounds.x + size.x - br.x && p.y >= roundedClipBounds.y + size.y - br.y &&
                outsideEllipse(p, roundedClipBounds.xy + size - br, br)) return true;
            if (p.x < roundedClipBounds.x + bl.x && p.y >= roundedClipBounds.y + size.y - bl.y &&
                outsideEllipse(p, vec2(roundedClipBounds.x + bl.x, roundedClipBounds.y + size.y - bl.y), bl)) return true;
            return false;
        }
        float mirrorCoordinate(float point, float start, float extent) {
            if (extent <= 1.0) return start;
            float last = extent - 1.0;
            float period = 2.0 * last;
            float local = mod(point - start, period);
            return start + (local <= last ? local : period - local);
        }
        vec4 transparentSample(vec2 point) {
            vec2 size = viewport.zw;
            if (any(lessThan(point, vec2(-1.0))) || any(greaterThanEqual(point, size))) return vec4(0.0);
            vec2 lower = floor(point);
            vec2 fraction = point - lower;
            vec2 upper = lower + 1.0;
            vec4 a = all(greaterThanEqual(lower, vec2(0.0))) && all(lessThan(lower, size))
                ? texture(sourceTexture, vec2((lower.x + 0.5) / size.x, 1.0 - (lower.y + 0.5) / size.y)) : vec4(0.0);
            vec4 b = upper.x < size.x && lower.y >= 0.0 && lower.y < size.y
                ? texture(sourceTexture, vec2((upper.x + 0.5) / size.x, 1.0 - (lower.y + 0.5) / size.y)) : vec4(0.0);
            vec4 c = lower.x >= 0.0 && lower.x < size.x && upper.y < size.y
                ? texture(sourceTexture, vec2((lower.x + 0.5) / size.x, 1.0 - (upper.y + 0.5) / size.y)) : vec4(0.0);
            vec4 d = all(greaterThanEqual(upper, vec2(0.0))) && all(lessThan(upper, size))
                ? texture(sourceTexture, vec2((upper.x + 0.5) / size.x, 1.0 - (upper.y + 0.5) / size.y)) : vec4(0.0);
            return mix(mix(a, b, fraction.x), mix(c, d, fraction.x), fraction.y);
        }
        vec4 sampleBlur(vec2 point) {
            if (effect.w > 0.5) {
                point = vec2(mirrorCoordinate(point.x, mirrorBounds.x, mirrorBounds.z),
                             mirrorCoordinate(point.y, mirrorBounds.y, mirrorBounds.w));
            }
            return transparentSample(point);
        }
        void main() {
            vec2 p = vec2(gl_FragCoord.x, viewport.y - gl_FragCoord.y);
            if (p.x < clipBounds.x || p.y < clipBounds.y || p.x >= clipBounds.x + clipBounds.z ||
                p.y >= clipBounds.y + clipBounds.w || outsideClip(p)) discard;
            vec2 sourceSize = viewport.zw;
            vec2 sourcePoint = uv * sourceSize - 0.5;
            int mode = int(effect.x + 0.5);
            if (mode == 0) {
                fragmentColour = texture(sourceTexture, vec2(uv.x, 1.0 - uv.y)) * clamp(effect.y, 0.0, 1.0);
                if (effect.z > 0.5)
                    fragmentColour *= texture(coverageMaskTexture, uv).r;
                return;
            }
            if (mode == 1 || mode == 2) {
                float sigma = min(max(effect.z, 0.0), 1.0e20);
                if (sigma <= 0.0) {
                    fragmentColour = sampleBlur(sourcePoint);
                    return;
                }
                float support = 3.0 * sigma;
                int radius = min(int(ceil(min(support, 49.0))), 48);
                float spacing = support / float(radius);
                vec2 axis = mode == 1 ? vec2(1.0, 0.0) : vec2(0.0, 1.0);
                vec4 sum = vec4(0.0);
                float total = 0.0;
                for (int offset = -radius; offset <= radius; offset++) {
                    float distance = float(offset) * spacing;
                    float normalisedDistance = distance / sigma;
                    float weight = exp(-0.5 * normalisedDistance * normalisedDistance);
                    sum += sampleBlur(sourcePoint + axis * distance) * weight;
                    total += weight;
                }
                fragmentColour = sum / total;
                return;
            }
            vec2 textureCoordinate = vec2(uv.x, 1.0 - uv.y);
            vec4 original = texture(originalTexture, textureCoordinate);
            vec4 foreground = texture(sourceTexture, textureCoordinate);
            vec4 backdrop = texture(backdropTexture, textureCoordinate);
            vec4 group = foreground + backdrop * (1.0 - foreground.a);
            fragmentColour = mix(original, group, clamp(effect.y, 0.0, 1.0));
        }
        """;

    private readonly HashSet<OpenGLLayer> _layers = [];
    private OpenGLLayer? _boundLayer;
    private int _layerBoundsLocation;
    private int _layerClipLocation;
    private int _layerRoundedClipLocation;
    private int _layerClipTopLocation;
    private int _layerClipBottomLocation;
    private int _layerViewportLocation;
    private int _layerEffectLocation;
    private int _layerMirrorBoundsLocation;
    private int _layerSourceLocation;
    private int _layerOriginalLocation;
    private int _layerBackdropLocation;
    private int _layerMaskLocation;

    private sealed class OpenGLLayer(uint texture, uint framebuffer, int width, int height) : IGpuLayer
    {
        internal uint Texture { get; } = texture;
        internal uint Framebuffer { get; } = framebuffer;
        internal int Width { get; } = width;
        internal int Height { get; } = height;
    }

    private uint CreateLayerProgram()
    {
        uint vertex = CompileShader(VertexShader, LayerVertexSource);
        uint fragment = 0;
        uint program = 0;
        try
        {
            fragment = CompileShader(FragmentShader, LayerFragmentSource);
            program = _gl.CreateProgram();
            _gl.AttachShader(program, vertex);
            _gl.AttachShader(program, fragment);
            _gl.LinkProgram(program);
            int status = 0;
            _gl.GetProgramiv(program, LinkStatus, &status);
            if (status == 0)
                throw new InvalidOperationException($"OpenGL layer shader link failed: {GetProgramLog(program)}");

            _layerBoundsLocation = LayerLocation(program, "bounds");
            _layerClipLocation = LayerLocation(program, "clipBounds");
            _layerRoundedClipLocation = LayerLocation(program, "roundedClipBounds");
            _layerClipTopLocation = LayerLocation(program, "clipTop");
            _layerClipBottomLocation = LayerLocation(program, "clipBottom");
            _layerViewportLocation = LayerLocation(program, "viewport");
            _layerEffectLocation = LayerLocation(program, "effect");
            _layerMirrorBoundsLocation = LayerLocation(program, "mirrorBounds");
            _layerSourceLocation = LayerLocation(program, "sourceTexture");
            _layerOriginalLocation = LayerLocation(program, "originalTexture");
            _layerBackdropLocation = LayerLocation(program, "backdropTexture");
            _layerMaskLocation = LayerLocation(program, "coverageMaskTexture");
            return program;
        }
        catch
        {
            if (program != 0)
                _gl.DeleteProgram(program);
            throw;
        }
        finally
        {
            _gl.DeleteShader(vertex);
            if (fragment != 0)
                _gl.DeleteShader(fragment);
        }
    }

    private int LayerLocation(uint program, string name)
    {
        byte[] encoded = System.Text.Encoding.UTF8.GetBytes(name + "\0");
        fixed (byte* pointer = encoded)
            return _gl.GetUniformLocation(program, pointer);
    }

    public IGpuLayer CreateLayer(int width, int height)
    {
        VerifyDrawing();
        if (width < 1 || height < 1)
            throw new ArgumentOutOfRangeException(nameof(width));

        uint texture = 0;
        uint framebuffer = 0;
        try
        {
            _gl.ActiveTexture(Texture0);
            _gl.GenTextures(1, &texture);
            _gl.BindTexture(Texture2D, texture);
            _gl.TexParameteri(Texture2D, TextureMinFilter, Linear);
            _gl.TexParameteri(Texture2D, TextureMagFilter, Linear);
            _gl.TexParameteri(Texture2D, TextureWrapS, ClampToEdge);
            _gl.TexParameteri(Texture2D, TextureWrapT, ClampToEdge);
            _gl.TexImage2D(Texture2D, 0, (int)Rgba8, width, height, 0, Rgba, UnsignedByte, null);
            _gl.GenFramebuffers(1, &framebuffer);
            _gl.BindFramebuffer(Framebuffer, framebuffer);
            _gl.FramebufferTexture2D(Framebuffer, ColorAttachment0, Texture2D, texture, 0);
            if (_gl.CheckFramebufferStatus(Framebuffer) != FramebufferComplete)
                throw new InvalidOperationException("OpenGL could not create a complete layer framebuffer.");

            var layer = new OpenGLLayer(texture, framebuffer, width, height);
            _layers.Add(layer);
            SetTarget(_boundLayer, clear: false);
            return layer;
        }
        catch
        {
            if (framebuffer != 0)
                _gl.DeleteFramebuffers(1, &framebuffer);
            if (texture != 0)
                _gl.DeleteTextures(1, &texture);
            SetTarget(_boundLayer, clear: false);
            throw;
        }
        finally
        {
            _gl.ActiveTexture(Texture0);
            _gl.BindTexture(Texture2D, 0);
        }
    }

    public void SetTarget(IGpuLayer? target, bool clear)
    {
        VerifyDrawing();
        OpenGLLayer? layer = target as OpenGLLayer;
        if (target is not null && (layer is null || !_layers.Contains(layer)))
            throw new ArgumentException("The layer was not created by this OpenGL drawing pass.", nameof(target));

        int targetWidth = layer?.Width ?? _width;
        int targetHeight = layer?.Height ?? _height;
        _boundLayer = layer;
        _gl.BindFramebuffer(Framebuffer, layer?.Framebuffer ?? 0);
        _gl.Viewport(0, 0, targetWidth, targetHeight);
        _gl.UseProgram(_program);
        Set2(_viewportLocation, new(targetWidth, targetHeight));
        if (clear)
        {
            _gl.ClearColor(0, 0, 0, 0);
            _gl.Clear(0x00004000);
        }
    }

    public void CopyTarget(IGpuLayer destination, int x, int y)
    {
        VerifyDrawing();
        if (destination is not OpenGLLayer layer || !_layers.Contains(layer))
            throw new ArgumentException("The destination layer was not created by this OpenGL drawing pass.", nameof(destination));
        if (ReferenceEquals(layer, _boundLayer))
            throw new InvalidOperationException("An OpenGL layer cannot copy from itself.");

        int sourceWidth = _boundLayer?.Width ?? _width;
        int sourceHeight = _boundLayer?.Height ?? _height;
        if (x < 0 || y < 0 || (long)x + layer.Width > sourceWidth || (long)y + layer.Height > sourceHeight)
            throw new ArgumentOutOfRangeException(nameof(x), "The copied rectangle must fit inside the current target.");

        _gl.ActiveTexture(Texture0);
        _gl.BindTexture(Texture2D, layer.Texture);
        _gl.CopyTexSubImage2D(Texture2D, 0, 0, 0, x, sourceHeight - y - layer.Height, layer.Width, layer.Height);
        _gl.BindTexture(Texture2D, 0);
    }

    public void DrawLayer(in GpuLayerPass pass, IGpuLayer source, IGpuLayer? original = null,
        IGpuLayer? backdrop = null, ReadOnlyMemory<byte>? coverageMask = null)
    {
        VerifyDrawing();
        OpenGLLayer sourceLayer = RequireLayer(source, nameof(source));
        OpenGLLayer? originalLayer = original is null ? null : RequireLayer(original, nameof(original));
        OpenGLLayer? backdropLayer = backdrop is null ? null : RequireLayer(backdrop, nameof(backdrop));
        if (ReferenceEquals(sourceLayer, _boundLayer) ||
            (originalLayer is not null && ReferenceEquals(originalLayer, _boundLayer)) ||
            (backdropLayer is not null && ReferenceEquals(backdropLayer, _boundLayer)))
        {
            throw new InvalidOperationException("An OpenGL layer cannot be sampled while it is the current target.");
        }

        uint maskTexture = 0;
        if (coverageMask is { } mask)
        {
            if (mask.Length != checked(sourceLayer.Width * sourceLayer.Height))
                throw new ArgumentException("A layer coverage mask must match the source layer dimensions.", nameof(coverageMask));
            maskTexture = CreateTexture(sourceLayer.Width, sourceLayer.Height, mask.Span, true);
        }

        int targetWidth = _boundLayer?.Width ?? _width;
        int targetHeight = _boundLayer?.Height ?? _height;
        try
        {
            _gl.Viewport(0, 0, targetWidth, targetHeight);
            _gl.BindVertexArray(_vertexArray);
            _gl.UseProgram(_layerProgram);
            Set4(_layerBoundsLocation, pass.Bounds);
            Set4(_layerClipLocation, pass.Clip);
            Set4(_layerRoundedClipLocation, pass.RoundedClip);
            Set4(_layerClipTopLocation, pass.ClipTop);
            Set4(_layerClipBottomLocation, pass.ClipBottom);
            Set4(_layerViewportLocation, pass.Viewport);
            Set4(_layerEffectLocation, pass.Effect);
            Set4(_layerMirrorBoundsLocation, pass.MirrorBounds);
            _gl.Uniform1(_layerSourceLocation, 0);
            _gl.Uniform1(_layerOriginalLocation, 1);
            _gl.Uniform1(_layerBackdropLocation, 2);
            _gl.Uniform1(_layerMaskLocation, 3);
            BindLayerTexture(0, sourceLayer);
            BindLayerTexture(1, originalLayer);
            BindLayerTexture(2, backdropLayer);
            _gl.ActiveTexture(Texture0 + 3);
            _gl.BindTexture(Texture2D, maskTexture);
            bool composite = pass.Effect.X < 0.5f;
            if (composite)
            {
                _gl.Enable(Blend);
                _gl.BlendFuncSeparate(One, OneMinusSrcAlpha, One, OneMinusSrcAlpha);
            }
            else
            {
                _gl.Disable(Blend);
            }
            _gl.DrawArrays(TriStrip, 0, 4);
        }
        finally
        {
            for (uint unit = 0; unit < 4; unit++)
            {
                _gl.ActiveTexture(Texture0 + unit);
                _gl.BindTexture(Texture2D, 0);
            }
            _gl.ActiveTexture(Texture0);
            _gl.Enable(Blend);
            _gl.BlendFuncSeparate(SrcAlpha, OneMinusSrcAlpha, One, OneMinusSrcAlpha);
            _gl.UseProgram(_program);
            _gl.BindVertexArray(_vertexArray);
            _gl.Viewport(0, 0, targetWidth, targetHeight);
            Set2(_viewportLocation, new(targetWidth, targetHeight));
            DeleteTexture(maskTexture);
        }
    }

    private OpenGLLayer RequireLayer(IGpuLayer layer, string parameterName) =>
        layer is OpenGLLayer native && _layers.Contains(native)
            ? native
            : throw new ArgumentException("The layer was not created by this OpenGL drawing pass.", parameterName);

    private void BindLayerTexture(uint unit, OpenGLLayer? layer)
    {
        _gl.ActiveTexture(Texture0 + unit);
        _gl.BindTexture(Texture2D, layer?.Texture ?? 0);
    }

    private void ReleaseLayers()
    {
        foreach (OpenGLLayer layer in _layers)
        {
            uint framebuffer = layer.Framebuffer;
            uint texture = layer.Texture;
            _gl.DeleteFramebuffers(1, &framebuffer);
            _gl.DeleteTextures(1, &texture);
        }
        _layers.Clear();
    }
}
