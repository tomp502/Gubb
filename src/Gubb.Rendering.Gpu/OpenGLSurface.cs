using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Gubb.Assets;
using Gubb.Rendering.Text;
using Gubb.UiPilot.Protocol;

namespace Gubb.Rendering.Gpu;

internal sealed unsafe partial class OpenGLSurface : IGpuSurface
{
    private const uint VertexShader = 0x8B31;
    private const uint FragmentShader = 0x8B30;
    private const uint CompileStatus = 0x8B81;
    private const uint LinkStatus = 0x8B82;
    private const uint InfoLogLength = 0x8B84;
    private const uint Version = 0x1F02;
    private const uint Renderer = 0x1F01;
    private const uint Texture2D = 0x0DE1;
    private const uint Framebuffer = 0x8D40;
    private const uint ColorAttachment0 = 0x8CE0;
    private const uint FramebufferComplete = 0x8CD5;
    private const uint Texture0 = 0x84C0;
    private const uint Rgba8 = 0x8058;
    private const uint R8 = 0x8229;
    private const uint Rgba = 0x1908;
    private const uint Red = 0x1903;
    private const uint UnsignedByte = 0x1401;
    private const uint Bgra = 0x80E1;
    private const uint PackAlignment = 0x0D05;
    private const uint ContextLost = 0x0507;
    private const uint OutOfMemory = 0x0505;
    private const uint TextureMinFilter = 0x2801;
    private const uint TextureMagFilter = 0x2800;
    private const int Nearest = 0x2600;
    private const int Linear = 0x2601;
    private const uint TextureWrapS = 0x2802;
    private const uint TextureWrapT = 0x2803;
    private const int ClampToEdge = 0x812F;
    private const uint Blend = 0x0BE2;
    private const uint SrcAlpha = 0x0302;
    private const uint OneMinusSrcAlpha = 0x0303;
    private const uint One = 1;
    private const uint TriStrip = 0x0005;

    private const string VertexSource = """
        #version 330 core
        uniform vec4 bounds;
        uniform vec2 viewport;
        out vec2 localPosition;
        out vec2 textureUv;
        void main() {
            vec2 uv = vec2((gl_VertexID == 1 || gl_VertexID == 3) ? 1.0 : 0.0,
                           (gl_VertexID >= 2) ? 1.0 : 0.0);
            vec2 pixel = bounds.xy + uv * bounds.zw;
            gl_Position = vec4(pixel.x / viewport.x * 2.0 - 1.0,
                               1.0 - pixel.y / viewport.y * 2.0, 0.0, 1.0);
            localPosition = uv * bounds.zw;
            textureUv = uv;
        }
        """;

    private const string FragmentSource = """
        #version 330 core
        uniform vec4 bounds;
        uniform vec2 viewport;
        uniform vec4 colour;
        uniform vec4 clipBounds;
        uniform vec4 roundedClipBounds;
        uniform vec4 clipTop;
        uniform vec4 clipBottom;
        uniform vec4 shape;
        uniform vec4 border;
        uniform vec4 borderBottom;
        uniform sampler2D sourceTexture;
        in vec2 localPosition;
        in vec2 textureUv;
        out vec4 fragmentColour;
        float roundedDistance(vec2 p, vec2 halfSize, float radius) {
            vec2 q = abs(p) - halfSize + radius;
            return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - radius;
        }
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
        vec3 gradientStop(float packedRgb) {
            uint rgb = uint(packedRgb);
            return vec3((rgb >> 16) & 255u, (rgb >> 8) & 255u, rgb & 255u);
        }
        vec3 gradientColour(float position) {
            int stopCount = int(shape.w);
            vec3 result = gradientStop(colour.x) / 255.0;
            if (position >= border[stopCount - 1]) {
                result = gradientStop(colour[stopCount - 1]) / 255.0;
            } else {
                for (int stop = 1; stop < stopCount; stop++) {
                    float startOffset = border[stop - 1];
                    float endOffset = border[stop];
                    if (position <= endOffset) {
                        float amount = clamp((position - startOffset) / (endOffset - startOffset), 0.0, 1.0);
                        vec3 bytes = mix(gradientStop(colour[stop - 1]), gradientStop(colour[stop]), amount);
                        result = floor(bytes + 0.5) / 255.0;
                        break;
                    }
                }
            }
            return result;
        }
        float roundedGradientCoverage(vec2 localPixel) {
            vec2 size = roundedClipBounds.zw;
            float radius = clipTop.x;

            float pixelTop = floor(localPixel.y);
            float pixelLeft = floor(localPixel.x);
            bool straightRow = pixelTop >= roundedClipBounds.y + radius &&
                pixelTop + 1.0 <= roundedClipBounds.y + size.y - radius;
            if (straightRow) return 1.0;

            float coverage = 0.0;
            for (int sampleIndex = 0; sampleIndex < 4; sampleIndex++) {
                float sampleY = pixelTop + float(sampleIndex) * 0.25 + 0.125;
                float edgeDistance = min(max(sampleY - roundedClipBounds.y, 0.0),
                    max(roundedClipBounds.y + size.y - sampleY, 0.0));
                if (edgeDistance >= radius) {
                    // A straight sample covers the snapped row even when neighbouring samples curve.
                    coverage += 0.25;
                    continue;
                }
                float curveDistance = radius - edgeDistance;
                float horizontalInset = radius - sqrt(max(0.0, radius * radius - curveDistance * curveDistance));
                float left = roundedClipBounds.x + horizontalInset;
                float right = roundedClipBounds.x + size.x - horizontalInset;
                coverage += max(0.0, min(pixelLeft + 1.0, right) - max(pixelLeft, left)) * 0.25;
            }

            return clamp(coverage, 0.0, 1.0);
        }
        void main() {
            vec2 p = vec2(gl_FragCoord.x, viewport.y - gl_FragCoord.y);
            if (p.x < clipBounds.x || p.y < clipBounds.y || p.x >= clipBounds.x + clipBounds.z ||
                p.y >= clipBounds.y + clipBounds.w) discard;
            // Modes 5 and 6 use the clip fields for the gradient's own contour.
            bool roundedGradient = shape.z > 4.5 && shape.z < 6.5;
            if (!roundedGradient && outsideClip(p)) discard;
            if (shape.z > 2.5 && shape.z < 6.5) {
                vec2 relative = localPosition - borderBottom.xy;
                bool radial = (shape.z > 3.5 && shape.z < 4.5) || shape.z > 5.5;
                float position = radial
                    ? length(relative * borderBottom.zw)
                    : 0.5 + dot(relative, borderBottom.zw);
                float coverage = roundedGradient ? roundedGradientCoverage(localPosition) : 1.0;
                if (coverage <= 0.0) discard;
                fragmentColour = vec4(gradientColour(position), coverage);
                return;
            }
            if (shape.z > 1.5) {
                fragmentColour = texture(sourceTexture, textureUv);
                return;
            }
            if (shape.z > 0.5) {
                float coverage = texture(sourceTexture, textureUv).r;
                fragmentColour = vec4(colour.rgb, colour.a * coverage);
                return;
            }
            vec2 halfSize = bounds.zw * 0.5;
            vec2 local = localPosition - halfSize;
            float radius = min(shape.x, min(halfSize.x, halfSize.y));
            float edge = min(shape.y, min(halfSize.x, halfSize.y));
            float outer = clamp(0.5 - roundedDistance(local, halfSize, radius), 0.0, 1.0);
            vec2 innerSize = halfSize - edge;
            float inner = min(innerSize.x, innerSize.y) <= 0.0 ? 0.0 :
                clamp(0.5 - roundedDistance(local, innerSize, max(0.0, radius - edge)), 0.0, 1.0);
            bool bottomSector = local.y >= 0.0 && halfSize.y - local.y <= halfSize.x - abs(local.x);
            bool hasBorder = bottomSector ? borderBottom.a > 0.0 : border.a > 0.0;
            float borderCoverage = edge > 0.0 && hasBorder ? max(0.0, outer - inner) : 0.0;
            float fillCoverage = (outer - borderCoverage) * colour.a;
            float coverage = borderCoverage + fillCoverage;
            vec3 edgeColour = bottomSector && borderBottom.a > 0.0 ? borderBottom.rgb : border.rgb;
            vec3 rgb = coverage > 0.0 ? (edgeColour * borderCoverage + colour.rgb * fillCoverage) / coverage : vec3(0.0);
            fragmentColour = vec4(rgb, coverage);
        }
        """;

    private readonly IOpenGLContext _context;
    private readonly int _ownerThread = Environment.CurrentManagedThreadId;
    private readonly GlApi _gl;
    private readonly FrameResourceCache<GlyphBitmap, uint> _glyphTextures;
    private readonly FrameRasterImageResourceCache<uint> _imageTextures;
    private readonly int _boundsLocation;
    private readonly int _viewportLocation;
    private readonly int _colourLocation;
    private readonly int _clipBoundsLocation;
    private readonly int _roundedClipBoundsLocation;
    private readonly int _clipTopLocation;
    private readonly int _clipBottomLocation;
    private readonly int _shapeLocation;
    private readonly int _borderLocation;
    private readonly int _borderBottomLocation;
    private readonly int _sourceTextureLocation;
    private uint _program;
    private uint _layerProgram;
    private uint _vertexArray;
    private int _width;
    private int _height;
    private bool _drawing;
    private bool _disposed;
    private SurfaceCapture? _surfaceCapture;

    private sealed class SurfaceCapture
    {
        internal TaskCompletionSource<TestingSurfacePixels> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal CancellationTokenRegistration Cancellation { get; set; }
    }

    internal OpenGLSurface(IOpenGLContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _glyphTextures = new FrameResourceCache<GlyphBitmap, uint>(CreateGlyphTexture, DeleteTexture);
        _imageTextures = new FrameRasterImageResourceCache<uint>(CreateImageTexture, DeleteTexture);
        try
        {
            _context.MakeCurrent();
            _gl = new GlApi(_context.GetProcAddress);
            _program = CreateProgram();
            _layerProgram = CreateLayerProgram();
            _boundsLocation = Location("bounds");
            _viewportLocation = Location("viewport");
            _colourLocation = Location("colour");
            _clipBoundsLocation = Location("clipBounds");
            _roundedClipBoundsLocation = Location("roundedClipBounds");
            _clipTopLocation = Location("clipTop");
            _clipBottomLocation = Location("clipBottom");
            _shapeLocation = Location("shape");
            _borderLocation = Location("border");
            _borderBottomLocation = Location("borderBottom");
            _sourceTextureLocation = Location("sourceTexture");
            uint vertexArray = 0;
            _gl.GenVertexArrays(1, &vertexArray);
            _vertexArray = vertexArray;
            _gl.BindVertexArray(_vertexArray);
            _width = 0;
            _height = 0;
            if (Environment.GetEnvironmentVariable("GUBB_WINDOW_DIAGNOSTICS") == "1")
                Console.Error.WriteLine($"OpenGL {GetString(Version)} ({GetString(Renderer)})");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Resize(int width, int height)
    {
        VerifyAccess();
        if (_drawing)
            throw new InvalidOperationException("An OpenGL surface cannot resize during a drawing pass.");
        if (width < 1 || height < 1 || (width == _width && height == _height))
            return;
        _context.MakeCurrent();
        _context.Resize(width, height);
        _width = width;
        _height = height;
    }

    public void BeginDraw()
    {
        VerifyAccess();
        if (_drawing)
            throw new InvalidOperationException("An OpenGL drawing pass is already active.");
        _context.MakeCurrent();
        _drawing = true;
        _gl.Viewport(0, 0, _width, _height);
        _gl.ClearColor(0, 0, 0, 1);
        _gl.Clear(0x00004000);
        _gl.Enable(Blend);
        _gl.BlendFuncSeparate(SrcAlpha, OneMinusSrcAlpha, 1, OneMinusSrcAlpha);
        _gl.ActiveTexture(Texture0);
        _gl.BindTexture(Texture2D, 0);
        _gl.BindVertexArray(_vertexArray);
        _gl.UseProgram(_program);
        Set2(_viewportLocation, new(_width, _height));
        _gl.Uniform1(_sourceTextureLocation, 0);
    }

    public void Draw(in GpuDrawParameters draw, GlyphBitmap? glyph, DecodedRasterImage? image)
    {
        VerifyDrawing();
        if (glyph is not null)
        {
            DrawPrepared(in draw, _glyphTextures.GetOrCreate(glyph));
            return;
        }

        uint texture = 0;
        bool releaseTemporary = false;
        if (image is not null)
            texture = _imageTextures.GetOrCreate(image, out releaseTemporary);
        try { DrawPrepared(in draw, texture); }
        finally
        {
            if (releaseTemporary)
                _imageTextures.ReleaseTemporary(texture);
        }
    }

    public void EndDrawAndPresent()
    {
        VerifyDrawing();
        _drawing = false;
        SurfaceCapture? capture = _surfaceCapture;
        try
        {
            uint error = _gl.GetError();
            if (error != 0)
                throw new InvalidOperationException($"OpenGL drawing failed with error 0x{error:X4}.");

            if (capture is { Completion.Task.IsCompleted: false })
            {
                (TestingSurfacePixels? pixels, Exception? captureError) =
                    CaptureAndPresent(ReadSurfacePixels, _context.SwapBuffers);
                CompleteSurfaceCapture(capture, pixels, captureError);
            }
            else
            {
                _context.SwapBuffers();
            }
        }
        catch (Exception error)
        {
            if (capture is not null)
                CompleteSurfaceCapture(capture, null, error);
            throw;
        }
        finally
        {
            _glyphTextures.Clear();
            _imageTextures.Clear();
            ReleaseLayers();
            _boundLayer = null;
            _gl.BindFramebuffer(Framebuffer, 0);
            _gl.Viewport(0, 0, _width, _height);
        }
    }

    public void AbortDraw(Exception replayFailure)
    {
        ArgumentNullException.ThrowIfNull(replayFailure);
        VerifyDrawing();
        if (_surfaceCapture is { } capture)
            CompleteSurfaceCapture(capture, null, replayFailure);
        _glyphTextures.Clear();
        _imageTextures.Clear();
        ReleaseLayers();
        _boundLayer = null;
        _gl.BindFramebuffer(Framebuffer, 0);
        _gl.Viewport(0, 0, _width, _height);
        _drawing = false;
    }

    public Task<TestingSurfacePixels> CaptureSurfacePixelsAsync(CancellationToken token)
    {
        VerifyAccess();
        token.ThrowIfCancellationRequested();
        if (_surfaceCapture is not null)
            throw new InvalidOperationException("An OpenGL surface screenshot is already pending.");

        var capture = new SurfaceCapture();
        _surfaceCapture = capture;
        if (token.CanBeCanceled)
            capture.Cancellation = token.Register(() =>
            {
                Interlocked.CompareExchange(ref _surfaceCapture, null, capture);
                capture.Completion.TrySetCanceled(token);
            });
        return capture.Completion.Task;
    }

    private TestingSurfacePixels ReadSurfacePixels()
    {
        int byteLength = GetScreenshotByteLength(_width, _height);

        var bytes = new byte[byteLength];
        _gl.PixelStorei(PackAlignment, 1);
        fixed (byte* destination = bytes)
            _gl.ReadPixels(0, 0, _width, _height, Bgra, UnsignedByte, destination);

        uint error = _gl.GetError();
        if (error == ContextLost || error == OutOfMemory)
            throw new FatalOpenGLReadbackException($"OpenGL surface readback encountered native error 0x{error:X4}.");
        if (error != 0)
            throw new InvalidOperationException($"OpenGL surface readback failed with error 0x{error:X4}.");

        int rowLength = checked(_width * 4);
        for (int top = 0, bottom = _height - 1; top < bottom; top++, bottom--)
        {
            Span<byte> topRow = bytes.AsSpan(top * rowLength, rowLength);
            Span<byte> bottomRow = bytes.AsSpan(bottom * rowLength, rowLength);
            for (int column = 0; column < rowLength; column++)
                (topRow[column], bottomRow[column]) = (bottomRow[column], topRow[column]);
        }

        return new TestingSurfacePixels(_width, _height, "bgra8-premultiplied", bytes, false);
    }

    internal static int GetScreenshotByteLength(int width, int height)
    {
        int byteLength = checked(width * height * 4);
        if (byteLength > TestingProtocol.MaximumSurfaceScreenshotBytes)
            throw new InvalidOperationException("The OpenGL surface exceeds the 64 MiB screenshot limit.");

        return byteLength;
    }

    internal static (TestingSurfacePixels? Pixels, Exception? Error) CaptureAndPresent(
        Func<TestingSurfacePixels> readback, Action present)
    {
        TestingSurfacePixels? pixels = null;
        Exception? captureError = null;
        try
        {
            pixels = readback();
        }
        catch (Exception error) when (error is not FatalOpenGLReadbackException)
        {
            captureError = error;
        }

        present();
        return (pixels, captureError);
    }

    internal sealed class FatalOpenGLReadbackException(string message) : InvalidOperationException(message);

    private void CompleteSurfaceCapture(SurfaceCapture capture, TestingSurfacePixels? pixels, Exception? error = null)
    {
        if (ReferenceEquals(_surfaceCapture, capture))
            _surfaceCapture = null;
        capture.Cancellation.Dispose();
        if (error is not null)
            capture.Completion.TrySetException(error);
        else if (pixels is not null)
            capture.Completion.TrySetResult(pixels);
    }

    private void DrawPrepared(in GpuDrawParameters draw, uint texture)
    {
        Set4(_boundsLocation, draw.Bounds);
        Set4(_colourLocation, draw.Colour);
        Set4(_clipBoundsLocation, draw.Clip);
        Set4(_roundedClipBoundsLocation, draw.RoundedClip);
        Set4(_clipTopLocation, draw.ClipTop);
        Set4(_clipBottomLocation, draw.ClipBottom);
        Set4(_shapeLocation, draw.Shape);
        Set4(_borderLocation, draw.Border);
        Set4(_borderBottomLocation, draw.BorderBottom);
        try
        {
            if (texture != 0)
            {
                _gl.BindTexture(Texture2D, texture);
            }

            _gl.DrawArrays(TriStrip, 0, 4);
        }
        finally
        {
            if (texture != 0)
                _gl.BindTexture(Texture2D, 0);
        }
    }

    private uint CreateTexture(int width, int height, ReadOnlySpan<byte> pixels, bool coverage)
    {
        uint texture = 0;
        _gl.GenTextures(1, &texture);
        try
        {
            _gl.BindTexture(Texture2D, texture);
            _gl.TexParameteri(Texture2D, TextureMinFilter, Nearest);
            _gl.TexParameteri(Texture2D, TextureMagFilter, Nearest);
            _gl.TexParameteri(Texture2D, TextureWrapS, ClampToEdge);
            _gl.TexParameteri(Texture2D, TextureWrapT, ClampToEdge);
            _gl.PixelStorei(0x0CF5, 1);
            fixed (byte* data = pixels)
            {
                _gl.TexImage2D(Texture2D, 0, coverage ? (int)R8 : (int)Rgba8, width, height, 0,
                    coverage ? Red : Rgba, UnsignedByte, data);
            }
            _gl.BindTexture(Texture2D, 0);
            return texture;
        }
        catch
        {
            _gl.DeleteTextures(1, &texture);
            throw;
        }
    }

    private uint CreateGlyphTexture(GlyphBitmap glyph) =>
        CreateTexture(glyph.Width, glyph.Height, glyph.Coverage, true);

    private uint CreateImageTexture(DecodedRasterImage image) =>
        CreateTexture(image.Width, image.Height, image.RgbaPixels, false);

    private void DeleteTexture(uint texture)
    {
        if (texture == 0)
            return;

        _gl.DeleteTextures(1, &texture);
    }

    private uint CreateProgram()
    {
        uint vertex = CompileShader(VertexShader, VertexSource);
        uint fragment = 0;
        uint program = 0;
        try
        {
            fragment = CompileShader(FragmentShader, FragmentSource);
            program = _gl.CreateProgram();
            _gl.AttachShader(program, vertex);
            _gl.AttachShader(program, fragment);
            _gl.LinkProgram(program);
            int status = 0;
            _gl.GetProgramiv(program, LinkStatus, &status);
            if (status == 0)
                throw new InvalidOperationException($"OpenGL shader link failed: {GetProgramLog(program)}");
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

    private uint CompileShader(uint type, string source)
    {
        uint shader = _gl.CreateShader(type);
        byte[] bytes = Encoding.UTF8.GetBytes(source);
        fixed (byte* code = bytes)
        {
            byte* sourcePointer = code;
            int length = bytes.Length;
            _gl.ShaderSource(shader, 1, &sourcePointer, &length);
        }
        _gl.CompileShader(shader);
        int status = 0;
        _gl.GetShaderiv(shader, CompileStatus, &status);
        if (status != 0)
            return shader;
        string log = GetShaderLog(shader);
        _gl.DeleteShader(shader);
        throw new InvalidOperationException($"OpenGL shader compilation failed: {log}");
    }

    private string GetShaderLog(uint shader)
    {
        int length = 0;
        _gl.GetShaderiv(shader, InfoLogLength, &length);
        if (length <= 1)
            return "No shader log was returned.";
        byte[] log = new byte[length];
        fixed (byte* buffer = log)
        {
            int written = 0;
            _gl.GetShaderInfoLog(shader, length, &written, buffer);
            return Encoding.UTF8.GetString(log, 0, Math.Max(0, written));
        }
    }

    private string GetProgramLog(uint program)
    {
        int length = 0;
        _gl.GetProgramiv(program, InfoLogLength, &length);
        if (length <= 1)
            return "No program log was returned.";
        byte[] log = new byte[length];
        fixed (byte* buffer = log)
        {
            int written = 0;
            _gl.GetProgramInfoLog(program, length, &written, buffer);
            return Encoding.UTF8.GetString(log, 0, Math.Max(0, written));
        }
    }

    private string GetString(uint name)
    {
        byte* value = _gl.GetString(name);
        return value == null ? "unknown" : Marshal.PtrToStringAnsi((nint)value) ?? "unknown";
    }

    private void Set2(int location, Vector2 value) => _gl.Uniform2(location, value.X, value.Y);
    private void Set4(int location, Vector4 value) => _gl.Uniform4(location, value.X, value.Y, value.Z, value.W);

    private int Location(string name)
    {
        byte[] encoded = Encoding.UTF8.GetBytes(name + "\0");
        fixed (byte* pointer = encoded)
            return _gl.GetUniformLocation(_program, pointer);
    }

    private void VerifyAccess()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (Environment.CurrentManagedThreadId != _ownerThread)
            throw new InvalidOperationException("OpenGL drawing must run on the context's creating thread.");
    }

    private void VerifyDrawing()
    {
        VerifyAccess();
        if (!_drawing)
            throw new InvalidOperationException("OpenGL drawing requires an active pass.");
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        if (Environment.CurrentManagedThreadId != _ownerThread)
            throw new InvalidOperationException("OpenGL resources must be released on the creating thread.");
        _disposed = true;
        if (_surfaceCapture is { } capture)
            CompleteSurfaceCapture(capture, null, new ObjectDisposedException(nameof(OpenGLSurface)));
        try
        {
            _context.MakeCurrent();
            _glyphTextures.Clear();
            _imageTextures.Clear();
            ReleaseLayers();
            if (_vertexArray != 0)
            {
                uint vertexArray = _vertexArray;
                _gl.DeleteVertexArrays(1, &vertexArray);
            }
            if (_program != 0)
                _gl.DeleteProgram(_program);
            if (_layerProgram != 0)
                _gl.DeleteProgram(_layerProgram);
        }
        finally
        {
            _context.Dispose();
        }
    }

    private sealed class GlApi
    {
        internal readonly delegate* unmanaged[Cdecl]<int, int, int, int, void> Viewport;
        internal readonly delegate* unmanaged[Cdecl]<float, float, float, float, void> ClearColor;
        internal readonly delegate* unmanaged[Cdecl]<uint, void> Clear;
        internal readonly delegate* unmanaged[Cdecl]<uint, void> Enable;
        internal readonly delegate* unmanaged[Cdecl]<uint, void> Disable;
        internal readonly delegate* unmanaged[Cdecl]<uint, uint, uint, uint, void> BlendFuncSeparate;
        internal readonly delegate* unmanaged[Cdecl]<uint, void> UseProgram;
        internal readonly delegate* unmanaged[Cdecl]<uint, int, int, void> DrawArrays;
        internal readonly delegate* unmanaged[Cdecl]<uint, void> ActiveTexture;
        internal readonly delegate* unmanaged[Cdecl]<uint, uint, void> BindTexture;
        internal readonly delegate* unmanaged[Cdecl]<int, uint*, void> GenTextures;
        internal readonly delegate* unmanaged[Cdecl]<int, uint*, void> DeleteTextures;
        internal readonly delegate* unmanaged[Cdecl]<uint, uint, int, void> TexParameteri;
        internal readonly delegate* unmanaged[Cdecl]<uint, int, int, int, int, int, uint, uint, void*, void> TexImage2D;
        internal readonly delegate* unmanaged[Cdecl]<uint, int, void> PixelStorei;
        internal readonly delegate* unmanaged[Cdecl]<int, int, int, int, uint, uint, void*, void> ReadPixels;
        internal readonly delegate* unmanaged[Cdecl]<uint, uint> CreateShader;
        internal readonly delegate* unmanaged[Cdecl]<uint, int, byte**, int*, void> ShaderSource;
        internal readonly delegate* unmanaged[Cdecl]<uint, void> CompileShader;
        internal readonly delegate* unmanaged[Cdecl]<uint, uint, int*, void> GetShaderiv;
        internal readonly delegate* unmanaged[Cdecl]<uint, int, int*, byte*, void> GetShaderInfoLog;
        internal readonly delegate* unmanaged[Cdecl]<uint, void> DeleteShader;
        internal readonly delegate* unmanaged[Cdecl]<uint> CreateProgram;
        internal readonly delegate* unmanaged[Cdecl]<uint, uint, void> AttachShader;
        internal readonly delegate* unmanaged[Cdecl]<uint, void> LinkProgram;
        internal readonly delegate* unmanaged[Cdecl]<uint, uint, int*, void> GetProgramiv;
        internal readonly delegate* unmanaged[Cdecl]<uint, int, int*, byte*, void> GetProgramInfoLog;
        internal readonly delegate* unmanaged[Cdecl]<uint, void> DeleteProgram;
        internal readonly delegate* unmanaged[Cdecl]<uint, byte*, int> GetUniformLocation;
        internal readonly delegate* unmanaged[Cdecl]<int, int, void> Uniform1;
        internal readonly delegate* unmanaged[Cdecl]<int, float, float, void> Uniform2;
        internal readonly delegate* unmanaged[Cdecl]<int, float, float, float, float, void> Uniform4;
        internal readonly delegate* unmanaged[Cdecl]<uint, byte*> GetString;
        internal readonly delegate* unmanaged[Cdecl]<uint> GetError;
        internal readonly delegate* unmanaged[Cdecl]<int, uint*, void> GenVertexArrays;
        internal readonly delegate* unmanaged[Cdecl]<int, uint*, void> DeleteVertexArrays;
        internal readonly delegate* unmanaged[Cdecl]<uint, void> BindVertexArray;
        internal readonly delegate* unmanaged[Cdecl]<int, uint*, void> GenFramebuffers;
        internal readonly delegate* unmanaged[Cdecl]<int, uint*, void> DeleteFramebuffers;
        internal readonly delegate* unmanaged[Cdecl]<uint, uint, void> BindFramebuffer;
        internal readonly delegate* unmanaged[Cdecl]<uint, uint, uint, uint, int, void> FramebufferTexture2D;
        internal readonly delegate* unmanaged[Cdecl]<uint, uint> CheckFramebufferStatus;
        internal readonly delegate* unmanaged[Cdecl]<uint, int, int, int, int, int, int, int, void> CopyTexSubImage2D;

        internal GlApi(Func<string, nint> getProcAddress)
        {
            Viewport = (delegate* unmanaged[Cdecl]<int, int, int, int, void>)Load(getProcAddress, "glViewport");
            ClearColor = (delegate* unmanaged[Cdecl]<float, float, float, float, void>)Load(getProcAddress, "glClearColor");
            Clear = (delegate* unmanaged[Cdecl]<uint, void>)Load(getProcAddress, "glClear");
            Enable = (delegate* unmanaged[Cdecl]<uint, void>)Load(getProcAddress, "glEnable");
            Disable = (delegate* unmanaged[Cdecl]<uint, void>)Load(getProcAddress, "glDisable");
            BlendFuncSeparate = (delegate* unmanaged[Cdecl]<uint, uint, uint, uint, void>)Load(getProcAddress, "glBlendFuncSeparate");
            UseProgram = (delegate* unmanaged[Cdecl]<uint, void>)Load(getProcAddress, "glUseProgram");
            DrawArrays = (delegate* unmanaged[Cdecl]<uint, int, int, void>)Load(getProcAddress, "glDrawArrays");
            ActiveTexture = (delegate* unmanaged[Cdecl]<uint, void>)Load(getProcAddress, "glActiveTexture");
            BindTexture = (delegate* unmanaged[Cdecl]<uint, uint, void>)Load(getProcAddress, "glBindTexture");
            GenTextures = (delegate* unmanaged[Cdecl]<int, uint*, void>)Load(getProcAddress, "glGenTextures");
            DeleteTextures = (delegate* unmanaged[Cdecl]<int, uint*, void>)Load(getProcAddress, "glDeleteTextures");
            TexParameteri = (delegate* unmanaged[Cdecl]<uint, uint, int, void>)Load(getProcAddress, "glTexParameteri");
            TexImage2D = (delegate* unmanaged[Cdecl]<uint, int, int, int, int, int, uint, uint, void*, void>)Load(getProcAddress, "glTexImage2D");
            PixelStorei = (delegate* unmanaged[Cdecl]<uint, int, void>)Load(getProcAddress, "glPixelStorei");
            ReadPixels = (delegate* unmanaged[Cdecl]<int, int, int, int, uint, uint, void*, void>)Load(getProcAddress, "glReadPixels");
            CreateShader = (delegate* unmanaged[Cdecl]<uint, uint>)Load(getProcAddress, "glCreateShader");
            ShaderSource = (delegate* unmanaged[Cdecl]<uint, int, byte**, int*, void>)Load(getProcAddress, "glShaderSource");
            CompileShader = (delegate* unmanaged[Cdecl]<uint, void>)Load(getProcAddress, "glCompileShader");
            GetShaderiv = (delegate* unmanaged[Cdecl]<uint, uint, int*, void>)Load(getProcAddress, "glGetShaderiv");
            GetShaderInfoLog = (delegate* unmanaged[Cdecl]<uint, int, int*, byte*, void>)Load(getProcAddress, "glGetShaderInfoLog");
            DeleteShader = (delegate* unmanaged[Cdecl]<uint, void>)Load(getProcAddress, "glDeleteShader");
            CreateProgram = (delegate* unmanaged[Cdecl]<uint>)Load(getProcAddress, "glCreateProgram");
            AttachShader = (delegate* unmanaged[Cdecl]<uint, uint, void>)Load(getProcAddress, "glAttachShader");
            LinkProgram = (delegate* unmanaged[Cdecl]<uint, void>)Load(getProcAddress, "glLinkProgram");
            GetProgramiv = (delegate* unmanaged[Cdecl]<uint, uint, int*, void>)Load(getProcAddress, "glGetProgramiv");
            GetProgramInfoLog = (delegate* unmanaged[Cdecl]<uint, int, int*, byte*, void>)Load(getProcAddress, "glGetProgramInfoLog");
            DeleteProgram = (delegate* unmanaged[Cdecl]<uint, void>)Load(getProcAddress, "glDeleteProgram");
            GetUniformLocation = (delegate* unmanaged[Cdecl]<uint, byte*, int>)Load(getProcAddress, "glGetUniformLocation");
            Uniform1 = (delegate* unmanaged[Cdecl]<int, int, void>)Load(getProcAddress, "glUniform1i");
            Uniform2 = (delegate* unmanaged[Cdecl]<int, float, float, void>)Load(getProcAddress, "glUniform2f");
            Uniform4 = (delegate* unmanaged[Cdecl]<int, float, float, float, float, void>)Load(getProcAddress, "glUniform4f");
            GetString = (delegate* unmanaged[Cdecl]<uint, byte*>)Load(getProcAddress, "glGetString");
            GetError = (delegate* unmanaged[Cdecl]<uint>)Load(getProcAddress, "glGetError");
            GenVertexArrays = (delegate* unmanaged[Cdecl]<int, uint*, void>)Load(getProcAddress, "glGenVertexArrays");
            DeleteVertexArrays = (delegate* unmanaged[Cdecl]<int, uint*, void>)Load(getProcAddress, "glDeleteVertexArrays");
            BindVertexArray = (delegate* unmanaged[Cdecl]<uint, void>)Load(getProcAddress, "glBindVertexArray");
            GenFramebuffers = (delegate* unmanaged[Cdecl]<int, uint*, void>)Load(getProcAddress, "glGenFramebuffers");
            DeleteFramebuffers = (delegate* unmanaged[Cdecl]<int, uint*, void>)Load(getProcAddress, "glDeleteFramebuffers");
            BindFramebuffer = (delegate* unmanaged[Cdecl]<uint, uint, void>)Load(getProcAddress, "glBindFramebuffer");
            FramebufferTexture2D = (delegate* unmanaged[Cdecl]<uint, uint, uint, uint, int, void>)Load(getProcAddress, "glFramebufferTexture2D");
            CheckFramebufferStatus = (delegate* unmanaged[Cdecl]<uint, uint>)Load(getProcAddress, "glCheckFramebufferStatus");
            CopyTexSubImage2D = (delegate* unmanaged[Cdecl]<uint, int, int, int, int, int, int, int, void>)Load(getProcAddress, "glCopyTexSubImage2D");
        }

        private static nint Load(Func<string, nint> getProcAddress, string name) =>
            getProcAddress(name) is nint address && address != 0
                ? address
                : throw new InvalidOperationException($"The OpenGL context did not provide {name}.");
    }
}
