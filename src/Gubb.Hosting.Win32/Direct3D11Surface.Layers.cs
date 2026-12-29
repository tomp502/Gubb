using System.Runtime.InteropServices;
using Gubb.Rendering.Gpu;

namespace Gubb.Hosting.Win32;

internal sealed unsafe partial class Direct3D11Surface
{
    private const int LayerPassByteWidth = 128;
    private readonly List<D3D11Layer> _layers = new();
    private nint _layerVertexShader, _layerPixelShader, _layerConstants;
    private nint _layerCompositeBlend, _layerOverwriteBlend;
    private D3D11Layer? _activeLayer;

    public IGpuLayer CreateLayer(int width, int height)
    {
        VerifyDrawing();
        if (width < 1)
            throw new ArgumentOutOfRangeException(nameof(width));
        if (height < 1)
            throw new ArgumentOutOfRangeException(nameof(height));

        var description = new TextureDescription
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = Bgra8,
            Sample = new SampleDescription { Count = 1 },
            Usage = 0,
            BindFlags = 0x28
        };
        nint texture = 0;
        nint target = 0;
        nint view = 0;
        try
        {
            Check(((delegate* unmanaged[Stdcall]<nint, TextureDescription*, SubresourceData*, nint*, int>)VTable(_device, 5))(
                _device, &description, null, &texture), "ID3D11Device.CreateTexture2D(layer)");
            Check(((delegate* unmanaged[Stdcall]<nint, nint, void*, nint*, int>)VTable(_device, 9))(
                _device, texture, null, &target), "ID3D11Device.CreateRenderTargetView(layer)");
            view = CreateShaderResourceView(texture);

            var layer = new D3D11Layer(width, height, texture, target, view);
            texture = target = view = 0;
            _layers.Add(layer);
            return layer;
        }
        finally
        {
            Release(ref view);
            Release(ref target);
            Release(ref texture);
        }
    }

    public void SetTarget(IGpuLayer? target, bool clear)
    {
        VerifyDrawing();
        D3D11Layer? layer = target is null ? null : RequireLayer(target);
        UnbindLayerViews();
        _activeLayer = layer;
        BindActiveTarget();
        if (clear)
        {
            float* transparent = stackalloc float[4] { 0, 0, 0, 0 };
            ((delegate* unmanaged[Stdcall]<nint, nint, float*, void>)VTable(_context, 50))(
                _context, layer?.Target ?? _target, transparent);
        }
    }

    public void CopyTarget(IGpuLayer destination, int x, int y)
    {
        VerifyDrawing();
        D3D11Layer target = RequireLayer(destination);
        int sourceWidth = _activeLayer?.Width ?? _width;
        int sourceHeight = _activeLayer?.Height ?? _height;
        if (x < 0 || y < 0 || x > sourceWidth - target.Width || y > sourceHeight - target.Height)
            throw new ArgumentOutOfRangeException(nameof(x), "The requested source rectangle must fit in the current target.");

        UnbindLayerViews();
        nint source = _activeLayer?.Texture ?? _backBuffer;
        var sourceBox = new Box
        {
            Left = (uint)x,
            Top = (uint)y,
            Front = 0,
            Right = (uint)(x + target.Width),
            Bottom = (uint)(y + target.Height),
            Back = 1
        };
        ((delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, uint, nint, uint, Box*, void>)VTable(_context, 46))(
            _context, target.Texture, 0, 0, 0, 0, source, 0, &sourceBox);
    }

    public void DrawLayer(in GpuLayerPass pass, IGpuLayer source, IGpuLayer? original = null,
        IGpuLayer? backdrop = null, ReadOnlyMemory<byte>? coverageMask = null)
    {
        VerifyDrawing();
        D3D11Layer foreground = RequireLayer(source);
        D3D11Layer? originalLayer = original is null ? null : RequireLayer(original);
        D3D11Layer? backdropLayer = backdrop is null ? null : RequireLayer(backdrop);
        D3D11Layer? output = _activeLayer;
        if (output is not null && (ReferenceEquals(output, foreground) ||
            ReferenceEquals(output, originalLayer) || ReferenceEquals(output, backdropLayer)))
            throw new InvalidOperationException("A Direct3D11 layer pass cannot sample its active render target.");

        EnsureLayerPipeline();
        nint maskView = 0;
        try
        {
            if (coverageMask is { } mask)
            {
                if (mask.Length != checked(foreground.Width * foreground.Height))
                    throw new ArgumentException("A layer coverage mask must match the source layer dimensions.", nameof(coverageMask));
                maskView = CreateTextureView(foreground.Width, foreground.Height, mask.Span,
                    (uint)foreground.Width, 61);
            }

            BindActiveTarget();
            GpuLayerPass constants = pass;
            ((delegate* unmanaged[Stdcall]<nint, nint, uint, void*, void*, uint, uint, void>)VTable(_context, 48))(
                _context, _layerConstants, 0, null, &constants, 0, 0);
            nint constantBuffer = _layerConstants;
            ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)VTable(_context, 7))(
                _context, 0, 1, &constantBuffer);
            ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)VTable(_context, 16))(
                _context, 0, 1, &constantBuffer);
            nint vertexShader = _layerVertexShader;
            nint pixelShader = _layerPixelShader;
            ((delegate* unmanaged[Stdcall]<nint, nint, nint*, uint, void>)VTable(_context, 11))(
                _context, vertexShader, null, 0);
            ((delegate* unmanaged[Stdcall]<nint, nint, nint*, uint, void>)VTable(_context, 9))(
                _context, pixelShader, null, 0);
            nint* views = stackalloc nint[4]
            {
                foreground.View,
                originalLayer?.View ?? foreground.View,
                backdropLayer?.View ?? foreground.View,
                maskView != 0 ? maskView : foreground.View
            };
            ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)VTable(_context, 8))(_context, 0, 4, views);
            nint blend = pass.Effect.X == 0 ? _layerCompositeBlend : _layerOverwriteBlend;
            ((delegate* unmanaged[Stdcall]<nint, nint, float*, uint, void>)VTable(_context, 35))(
                _context, blend, null, uint.MaxValue);
            ((delegate* unmanaged[Stdcall]<nint, uint, void>)VTable(_context, 24))(_context, 4);
            ((delegate* unmanaged[Stdcall]<nint, uint, uint, void>)VTable(_context, 13))(_context, 6, 0);
        }
        finally
        {
            UnbindLayerViews();
            Release(ref maskView);
            RestoreOrdinaryPipeline();
        }
    }

    private void EnsureLayerPipeline()
    {
        if (_layerVertexShader != 0)
            return;

        try
        {
            byte[] vertex = ReadShader("Gubb.Hosting.Win32.Direct3DLayerVS.cso");
            byte[] pixel = ReadShader("Gubb.Hosting.Win32.Direct3DLayerPS.cso");
            fixed (byte* code = vertex)
            {
                nint shader = 0;
                Check(((delegate* unmanaged[Stdcall]<nint, void*, nuint, nint, nint*, int>)VTable(_device, 12))(
                    _device, code, (nuint)vertex.Length, 0, &shader), "ID3D11Device.CreateVertexShader(layer)");
                _layerVertexShader = shader;
            }
            fixed (byte* code = pixel)
            {
                nint shader = 0;
                Check(((delegate* unmanaged[Stdcall]<nint, void*, nuint, nint, nint*, int>)VTable(_device, 15))(
                    _device, code, (nuint)pixel.Length, 0, &shader), "ID3D11Device.CreatePixelShader(layer)");
                _layerPixelShader = shader;
            }

            var buffer = new BufferDescription { ByteWidth = LayerPassByteWidth, BindFlags = 4 };
            nint constants = 0;
            Check(((delegate* unmanaged[Stdcall]<nint, BufferDescription*, SubresourceData*, nint*, int>)VTable(_device, 3))(
                _device, &buffer, null, &constants), "ID3D11Device.CreateBuffer(layer constants)");
            _layerConstants = constants;
            _layerCompositeBlend = CreateLayerBlend(true);
            _layerOverwriteBlend = CreateLayerBlend(false);
        }
        catch
        {
            Release(ref _layerOverwriteBlend);
            Release(ref _layerCompositeBlend);
            Release(ref _layerConstants);
            Release(ref _layerPixelShader);
            Release(ref _layerVertexShader);
            throw;
        }
    }

    private nint CreateLayerBlend(bool composite)
    {
        var blend = new BlendDescription();
        ((RenderTargetBlendDescription*)blend.Data)[0].WriteMask = 15;
        if (composite)
        {
            ((RenderTargetBlendDescription*)blend.Data)[0] = new RenderTargetBlendDescription
            {
                BlendEnable = 1,
                SourceBlend = 2,
                DestinationBlend = 6,
                BlendOperation = 1,
                SourceBlendAlpha = 2,
                DestinationBlendAlpha = 6,
                BlendOperationAlpha = 1,
                WriteMask = 15
            };
        }

        nint state = 0;
        Check(((delegate* unmanaged[Stdcall]<nint, BlendDescription*, nint*, int>)VTable(_device, 20))(
            _device, &blend, &state), "ID3D11Device.CreateBlendState(layer)");
        return state;
    }

    private void BindActiveTarget()
    {
        nint target = _activeLayer?.Target ?? _target;
        int width = _activeLayer?.Width ?? _width;
        int height = _activeLayer?.Height ?? _height;
        ((delegate* unmanaged[Stdcall]<nint, uint, nint*, nint, void>)VTable(_context, 33))(_context, 1, &target, 0);
        var viewport = new Viewport { Width = width, Height = height, MaxDepth = 1 };
        ((delegate* unmanaged[Stdcall]<nint, uint, Viewport*, void>)VTable(_context, 44))(_context, 1, &viewport);
        ((delegate* unmanaged[Stdcall]<nint, nint, void>)VTable(_context, 43))(_context, _rasterizerState);
    }

    private void RestoreOrdinaryPipeline()
    {
        BindActiveTarget();
        ((delegate* unmanaged[Stdcall]<nint, nint, float*, uint, void>)VTable(_context, 35))(
            _context, _blendState, null, uint.MaxValue);
        nint vertexShader = _vertexShader;
        nint pixelShader = _pixelShader;
        ((delegate* unmanaged[Stdcall]<nint, nint, nint*, uint, void>)VTable(_context, 11))(
            _context, vertexShader, null, 0);
        ((delegate* unmanaged[Stdcall]<nint, nint, nint*, uint, void>)VTable(_context, 9))(
            _context, pixelShader, null, 0);
        nint constants = _constants;
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)VTable(_context, 7))(_context, 0, 1, &constants);
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)VTable(_context, 16))(_context, 0, 1, &constants);
        ((delegate* unmanaged[Stdcall]<nint, uint, void>)VTable(_context, 24))(_context, 4);
    }

    private void UnbindLayerViews()
    {
        nint* nullViews = stackalloc nint[4] { 0, 0, 0, 0 };
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)VTable(_context, 8))(_context, 0, 4, nullViews);
    }

    private D3D11Layer RequireLayer(IGpuLayer layer)
    {
        if (layer is not D3D11Layer native || !_layers.Contains(native))
            throw new ArgumentException("The layer belongs to another surface or drawing pass.", nameof(layer));
        return native;
    }

    private void ReleaseLayers()
    {
        foreach (D3D11Layer layer in _layers)
            layer.Dispose();
        _layers.Clear();
        _activeLayer = null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Box
    {
        public uint Left, Top, Front, Right, Bottom, Back;
    }

    private sealed class D3D11Layer(int width, int height, nint texture, nint target, nint view) : IGpuLayer
    {
        internal int Width { get; } = width;
        internal int Height { get; } = height;
        internal nint Texture = texture;
        internal nint Target = target;
        internal nint View = view;

        internal void Dispose()
        {
            Direct3D11Surface.Release(ref View);
            Direct3D11Surface.Release(ref Target);
            Direct3D11Surface.Release(ref Texture);
        }
    }
}
