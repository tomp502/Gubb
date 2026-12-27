using System.Runtime.InteropServices;
using Gubb.Assets;
using Gubb.Rendering.Text;
using Gubb.Rendering.Gpu;

namespace Gubb.Hosting.Win32;

// Owns the D3D11 swap chain and a small pixel-space quad pipeline. All pixels stay on the GPU.
internal sealed unsafe partial class Direct3D11Surface : IGpuSurface
{
    private const uint BgraSupport = 0x20;
    private const int Bgra8 = 87;
    private readonly int _ownerThread = Environment.CurrentManagedThreadId;
    private readonly nint _window;
    private readonly FrameResourceCache<GlyphBitmap, nint> _glyphViews;
    private readonly FrameRasterImageResourceCache<nint> _imageViews;
    private nint _device, _context, _swapChain, _backBuffer, _target;
    private nint _vertexShader, _pixelShader, _constants, _blendState, _rasterizerState;
    private int _width, _height;
    private bool _drawing, _disposed;

    internal Direct3D11Surface(nint window, int width, int height)
    {
        if (window == 0)
            throw new ArgumentException("A Direct3D11 surface requires a live Win32 window.", nameof(window));
        if (width < 1)
            throw new ArgumentOutOfRangeException(nameof(width));
        if (height < 1)
            throw new ArgumentOutOfRangeException(nameof(height));
        _window = window;
        _glyphViews = new FrameResourceCache<GlyphBitmap, nint>(CreateGlyphView, ReleaseResource);
        _imageViews = new FrameRasterImageResourceCache<nint>(CreateImageView, ReleaseResource);
        try
        {
            var desc = new SwapChainDescription
            {
                BufferDescription = new ModeDescription { Width = (uint)width, Height = (uint)height, Format = Bgra8,
                    RefreshRate = new Rational { Denominator = 1 } },
                SampleDescription = new SampleDescription { Count = 1 }, BufferUsage = 0x20, BufferCount = 2,
                OutputWindow = window, Windowed = 1, SwapEffect = 0
            };
            int result = D3D11CreateDeviceAndSwapChain(0, 1, 0, BgraSupport, null, 0, 7, &desc,
                out _swapChain, out _device, out _, out _context);
            Check(result, "D3D11CreateDeviceAndSwapChain");
            AssociateWindowWithFactory();
            _width = width;
            _height = height;
            CreateTarget();
            CreatePipeline();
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
            throw new InvalidOperationException("A Direct3D11 surface cannot resize during a drawing pass.");
        if (width < 1 || height < 1 || (width == _width && height == _height))
            return;
        UnbindTarget();
        Release(ref _target);
        Release(ref _backBuffer);
        int result = ((delegate* unmanaged[Stdcall]<nint, uint, uint, uint, int, uint, int>)VTable(_swapChain, 13))(
            _swapChain, 0, (uint)width, (uint)height, Bgra8, 0);
        Check(result, "IDXGISwapChain.ResizeBuffers");
        _width = width;
        _height = height;
        CreateTarget();
    }

    public void BeginDraw()
    {
        VerifyAccess();
        if (_drawing)
            throw new InvalidOperationException("A Direct3D11 drawing pass is already active.");
        _drawing = true;
        SetPipelineState();
        float* black = stackalloc float[4] { 0, 0, 0, 1 };
        ((delegate* unmanaged[Stdcall]<nint, nint, float*, void>)VTable(_context, 50))(_context, _target, black);
    }

    public void Draw(in GpuDrawParameters draw, GlyphBitmap? glyph, DecodedRasterImage? image)
    {
        VerifyDrawing();
        if (glyph is not null)
        {
            DrawPrepared(in draw, _glyphViews.GetOrCreate(glyph));
            return;
        }

        nint view = 0;
        bool releaseTemporary = false;
        if (image is not null)
            view = _imageViews.GetOrCreate(image, out releaseTemporary);
        try
        {
            DrawPrepared(in draw, view);
        }
        finally
        {
            if (releaseTemporary)
                _imageViews.ReleaseTemporary(view);
        }
    }

    public void EndDrawAndPresent()
    {
        VerifyDrawing();
        _drawing = false;
        try
        {
            int result = ((delegate* unmanaged[Stdcall]<nint, uint, uint, int>)VTable(_swapChain, 8))(_swapChain, 1, 0);
            Check(result, "IDXGISwapChain.Present");
        }
        finally
        {
            if (_activeLayer is not null)
            {
                UnbindLayerViews();
                _activeLayer = null;
                BindActiveTarget();
            }
            ReleaseLayers();
            _glyphViews.Clear();
            _imageViews.Clear();
        }
    }

    public void AbortDraw(Exception replayFailure)
    {
        ArgumentNullException.ThrowIfNull(replayFailure);
        VerifyDrawing();
        if (_activeLayer is not null)
        {
            UnbindLayerViews();
            _activeLayer = null;
            BindActiveTarget();
        }
        ReleaseLayers();
        _glyphViews.Clear();
        _imageViews.Clear();
        _drawing = false;
    }

    private void DrawPrepared(in GpuDrawParameters draw, nint view)
    {
        GpuDrawParameters values = draw;
        ((delegate* unmanaged[Stdcall]<nint, nint, uint, void*, void*, uint, uint, void>)VTable(_context, 48))(
            _context, _constants, 0, null, &values, 0, 0);
        if (view != 0)
        {
            ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)VTable(_context, 8))(_context, 0, 1, &view);
        }

        try
        {
            ((delegate* unmanaged[Stdcall]<nint, uint, uint, void>)VTable(_context, 13))(_context, 6, 0);
        }
        finally
        {
            if (view != 0)
            {
                nint nullView = 0;
                ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)VTable(_context, 8))(_context, 0, 1, &nullView);
            }
        }
    }

    private nint CreateGlyphView(GlyphBitmap glyph)
        => CreateTextureView(glyph.Width, glyph.Height, glyph.Coverage, (uint)glyph.Width, 61);

    private nint CreateImageView(DecodedRasterImage image)
        => CreateTextureView(image.Width, image.Height, image.RgbaPixels, (uint)(image.Width * 4), 28);

    private nint CreateTextureView(int width, int height, ReadOnlySpan<byte> pixels, uint rowPitch, int format)
    {
        nint texture = CreateTexture(width, height, pixels, rowPitch, format);
        try
        {
            return CreateShaderResourceView(texture);
        }
        finally
        {
            Release(ref texture);
        }
    }

    private static void ReleaseResource(nint resource) => Release(ref resource);

    private void CreatePipeline()
    {
        byte[] vs = ReadShader("Gubb.Hosting.Win32.Direct3D11VS.cso");
        byte[] ps = ReadShader("Gubb.Hosting.Win32.Direct3D11PS.cso");
        fixed (byte* code = vs)
        {
            nint shader = 0;
            Check(((delegate* unmanaged[Stdcall]<nint, void*, nuint, nint, nint*, int>)VTable(_device, 12))(
                _device, code, (nuint)vs.Length, 0, &shader), "ID3D11Device.CreateVertexShader");
            _vertexShader = shader;
        }
        fixed (byte* code = ps)
        {
            nint shader = 0;
            Check(((delegate* unmanaged[Stdcall]<nint, void*, nuint, nint, nint*, int>)VTable(_device, 15))(
                _device, code, (nuint)ps.Length, 0, &shader), "ID3D11Device.CreatePixelShader");
            _pixelShader = shader;
        }
        var buffer = new BufferDescription { ByteWidth = (uint)sizeof(GpuDrawParameters), Usage = 0, BindFlags = 4 };
        nint constants = 0;
        Check(((delegate* unmanaged[Stdcall]<nint, BufferDescription*, SubresourceData*, nint*, int>)VTable(_device, 3))(
            _device, &buffer, null, &constants), "ID3D11Device.CreateBuffer");
        _constants = constants;
        var blend = new BlendDescription();
        byte* targetDescriptions = blend.Data;
        ((RenderTargetBlendDescription*)targetDescriptions)[0] = new RenderTargetBlendDescription
        {
            BlendEnable = 1, SourceBlend = 5, DestinationBlend = 6, BlendOperation = 1,
            SourceBlendAlpha = 2, DestinationBlendAlpha = 6, BlendOperationAlpha = 1, WriteMask = 15
        };
        nint blendState = 0;
        Check(((delegate* unmanaged[Stdcall]<nint, BlendDescription*, nint*, int>)VTable(_device, 20))(
            _device, &blend, &blendState), "ID3D11Device.CreateBlendState");
        _blendState = blendState;
        var rasterizer = new RasterizerDescription { FillMode = 3, CullMode = 1, DepthClipEnable = 1 };
        nint rasterizerState = 0;
        Check(((delegate* unmanaged[Stdcall]<nint, RasterizerDescription*, nint*, int>)VTable(_device, 22))(
            _device, &rasterizer, &rasterizerState), "ID3D11Device.CreateRasterizerState");
        _rasterizerState = rasterizerState;
    }

    private void SetPipelineState()
    {
        nint target = _target;
        ((delegate* unmanaged[Stdcall]<nint, uint, nint*, nint, void>)VTable(_context, 33))(_context, 1, &target, 0);
        var viewport = new Viewport { Width = _width, Height = _height, MaxDepth = 1 };
        ((delegate* unmanaged[Stdcall]<nint, uint, Viewport*, void>)VTable(_context, 44))(_context, 1, &viewport);
        ((delegate* unmanaged[Stdcall]<nint, nint, void>)VTable(_context, 43))(_context, _rasterizerState);
        ((delegate* unmanaged[Stdcall]<nint, nint, float*, uint, void>)VTable(_context, 35))(_context, _blendState, null, uint.MaxValue);
        ((delegate* unmanaged[Stdcall]<nint, nint, nint*, uint, void>)VTable(_context, 11))(_context, _vertexShader, null, 0);
        ((delegate* unmanaged[Stdcall]<nint, nint, nint*, uint, void>)VTable(_context, 9))(_context, _pixelShader, null, 0);
        nint constants = _constants;
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)VTable(_context, 7))(_context, 0, 1, &constants);
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)VTable(_context, 16))(_context, 0, 1, &constants);
        ((delegate* unmanaged[Stdcall]<nint, uint, void>)VTable(_context, 24))(_context, 4);
    }

    private nint CreateTexture(int width, int height, ReadOnlySpan<byte> pixels, uint rowPitch, int format = 28)
    {
        fixed (byte* data = pixels)
        {
            var desc = new TextureDescription { Width = (uint)width, Height = (uint)height, MipLevels = 1,
                ArraySize = 1, Format = format, Sample = new SampleDescription { Count = 1 }, Usage = 0, BindFlags = 8 };
            var initial = new SubresourceData { Data = data, RowPitch = rowPitch };
            nint texture = 0;
            Check(((delegate* unmanaged[Stdcall]<nint, TextureDescription*, SubresourceData*, nint*, int>)VTable(_device, 5))(
                _device, &desc, &initial, &texture), "ID3D11Device.CreateTexture2D");
            return texture;
        }
    }

    private nint CreateShaderResourceView(nint texture)
    {
        nint view = 0;
        Check(((delegate* unmanaged[Stdcall]<nint, nint, void*, nint*, int>)VTable(_device, 7))(
            _device, texture, null, &view), "ID3D11Device.CreateShaderResourceView");
        return view;
    }

    private void CreateTarget()
    {
        Guid textureId = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
        nint backBuffer = 0;
        Check(((delegate* unmanaged[Stdcall]<nint, uint, Guid*, nint*, int>)VTable(_swapChain, 9))(
            _swapChain, 0, &textureId, &backBuffer), "IDXGISwapChain.GetBuffer");
        _backBuffer = backBuffer;
        nint target = 0;
        Check(((delegate* unmanaged[Stdcall]<nint, nint, void*, nint*, int>)VTable(_device, 9))(
            _device, _backBuffer, null, &target), "ID3D11Device.CreateRenderTargetView");
        _target = target;
    }

    private void AssociateWindowWithFactory()
    {
        Guid factoryId = new("7b7166ec-21c7-44ae-b21a-c9ae321ae369");
        nint factory = 0;
        Check(((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)VTable(_swapChain, 6))(
            _swapChain, &factoryId, &factory), "IDXGIObject.GetParent");
        try
        {
            int result = ((delegate* unmanaged[Stdcall]<nint, nint, uint, int>)VTable(factory, 8))(
                factory, _window, 2);
            Check(result, "IDXGIFactory.MakeWindowAssociation");
        }
        finally { Release(ref factory); }
    }

    private static byte[] ReadShader(string name)
    {
        using Stream stream = typeof(Direct3D11Surface).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Embedded shader '{name}' was not found.");
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    private void UnbindTarget()
    {
        nint nullTarget = 0;
        ((delegate* unmanaged[Stdcall]<nint, uint, nint*, nint, void>)VTable(_context, 33))(_context, 1, &nullTarget, 0);
    }
    private void VerifyAccess()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (Environment.CurrentManagedThreadId != _ownerThread)
            throw new InvalidOperationException("Direct3D11 drawing must run on the window's creating thread.");
        if (_target == 0)
            throw new InvalidOperationException("The Direct3D11 surface has no render target.");
    }
    private void VerifyDrawing()
    {
        VerifyAccess();
        if (!_drawing)
            throw new InvalidOperationException("Direct3D11 drawing requires an active pass.");
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        if (Environment.CurrentManagedThreadId != _ownerThread)
            throw new InvalidOperationException("Direct3D11 resources must be released on the creating thread.");
        _disposed = true;
        if (_context != 0)
        {
            UnbindLayerViews();
            UnbindTarget();
        }
        _glyphViews.Clear();
        _imageViews.Clear();
        ReleaseLayers();
        Release(ref _target);
        Release(ref _backBuffer);
        Release(ref _swapChain);
        Release(ref _constants);
        Release(ref _blendState);
        Release(ref _rasterizerState);
        Release(ref _layerOverwriteBlend);
        Release(ref _layerCompositeBlend);
        Release(ref _layerConstants);
        Release(ref _layerPixelShader);
        Release(ref _layerVertexShader);
        Release(ref _pixelShader);
        Release(ref _vertexShader);
        Release(ref _context);
        Release(ref _device);
    }

    private static nint VTable(nint instance) => *(nint*)instance;
    private static nint VTable(nint instance, int slot) => ((nint*)VTable(instance))[slot];
    private static void Release(ref nint value)
    {
        nint current = value;
        value = 0;
        if (current != 0)
            ((delegate* unmanaged[Stdcall]<nint, uint>)VTable(current, 2))(current);
    }
    private static void Check(int result, string operation)
    {
        if (result < 0)
            throw new COMException($"{operation} failed with HRESULT 0x{result:X8}.", result);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rational
    {
        public uint Numerator;
        public uint Denominator;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ModeDescription
    {
        public uint Width;
        public uint Height;
        public Rational RefreshRate;
        public int Format;
        public uint ScanlineOrdering;
        public uint Scaling;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SampleDescription
    {
        public uint Count;
        public uint Quality;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SwapChainDescription
    {
        public ModeDescription BufferDescription;
        public SampleDescription SampleDescription;
        public uint BufferUsage;
        public uint BufferCount;
        public nint OutputWindow;
        public int Windowed;
        public int SwapEffect;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BufferDescription
    {
        public uint ByteWidth;
        public uint Usage;
        public uint BindFlags;
        public uint CpuAccessFlags;
        public uint MiscFlags;
        public uint StructureByteStride;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TextureDescription
    {
        public uint Width;
        public uint Height;
        public uint MipLevels;
        public uint ArraySize;
        public int Format;
        public SampleDescription Sample;
        public uint Usage;
        public uint BindFlags;
        public uint CpuAccessFlags;
        public uint MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SubresourceData
    {
        public void* Data;
        public uint RowPitch;
        public uint SlicePitch;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Viewport
    {
        public float X;
        public float Y;
        public float Width;
        public float Height;
        public float MinDepth;
        public float MaxDepth;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RasterizerDescription
    {
        public uint FillMode;
        public uint CullMode;
        public uint FrontCounterClockwise;
        public int DepthBias;
        public float DepthBiasClamp;
        public float SlopeScaledDepthBias;
        public uint DepthClipEnable;
        public uint ScissorEnable;
        public uint MultisampleEnable;
        public uint AntialiasedLineEnable;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RenderTargetBlendDescription
    {
        public int BlendEnable;
        public int SourceBlend;
        public int DestinationBlend;
        public int BlendOperation;
        public int SourceBlendAlpha;
        public int DestinationBlendAlpha;
        public int BlendOperationAlpha;
        public byte WriteMask;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BlendDescription
    {
        public int AlphaToCoverageEnable;
        public int IndependentBlendEnable;
        public fixed byte Data[256];
    }

    [DllImport("d3d11.dll", ExactSpelling = true)] private static extern int D3D11CreateDeviceAndSwapChain(
        nint adapter, int driverType, nint software, uint flags, void* featureLevels, uint featureLevelCount,
        uint sdkVersion, SwapChainDescription* description, out nint swapChain, out nint device,
        out int selectedFeatureLevel, out nint immediateContext);
}
