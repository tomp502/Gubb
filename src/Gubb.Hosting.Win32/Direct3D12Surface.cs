using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Gubb.Assets;
using Gubb.Rendering.Gpu;
using Gubb.Rendering.Text;

namespace Gubb.Hosting.Win32;

[SupportedOSPlatform("windows")]
internal sealed unsafe class Direct3D12Surface : IGpuSurface
{
    private const int Rgba8Unorm = 28;
    private const int NormalUploadPageSize = 65536;
    private readonly Direct3D12Device _device;
    private readonly List<UploadPage> _uploadPages = new();
    private readonly FrameResourceCache<GlyphBitmap, ulong> _glyphAddresses;
    private readonly FrameRasterImageResourceCache<ulong> _imageAddresses;
    private nint _rootSignature;
    private nint _pipeline;
    private ulong _emptyAddress;

    public bool RequiresWindowRetention => _device.RequiresWindowRetention;

    internal Direct3D12Surface(nint window, int width, int height)
    {
        if (IntPtr.Size != 8)
            throw new PlatformNotSupportedException("Direct3D12Surface requires a 64-bit process.");
        _glyphAddresses = new FrameResourceCache<GlyphBitmap, ulong>(glyph =>
            CreatePackedCoverageUpload(glyph.Width, glyph.Height, glyph.Coverage));
        _imageAddresses = new FrameRasterImageResourceCache<ulong>(image =>
            CreateUpload(image.Width, image.Height, image.RgbaPixels));
        _device = new Direct3D12Device(window, width, height);
        try
        {
            CreateRootSignature();
            CreatePipeline();
            _emptyAddress = CreateUploadBuffer(new byte[4]);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Resize(int width, int height)
    {
        _device.Resize(width, height);
    }

    public void BeginDraw()
    {
        nint commands = _device.BeginDraw();
        foreach (UploadPage page in _uploadPages)
            page.Cursor = 0;
        ((delegate* unmanaged[Stdcall]<nint, nint, void>)VTable(commands, 25))(commands, _pipeline);
        ((delegate* unmanaged[Stdcall]<nint, nint, void>)VTable(commands, 30))(commands, _rootSignature);
        ((delegate* unmanaged[Stdcall]<nint, uint, void>)VTable(commands, 20))(commands, 4);
    }

    public void Draw(in GpuDrawParameters draw, GlyphBitmap? glyph, DecodedRasterImage? image)
    {
        nint commands = _device.Commands;
        ulong sourceAddress = 0;
        if (glyph is not null)
            sourceAddress = _glyphAddresses.GetOrCreate(glyph);
        else if (image is not null)
            sourceAddress = _imageAddresses.GetOrCreate(image, out _);
        DrawPrepared(commands, in draw, sourceAddress);
    }

    public void EndDrawAndPresent()
    {
        try
        {
            _device.EndDrawAndPresent();
            ReleaseUnusedOversizedPages();
        }
        finally
        {
            ClearFrameAddresses();
        }
    }

    public void AbortDraw(Exception replayFailure)
    {
        ClearFrameAddresses();
    }

    private void ReleaseUnusedOversizedPages()
    {
        for (int index = _uploadPages.Count - 1; index >= 0; index--)
        {
            UploadPage page = _uploadPages[index];
            if (page.Size == NormalUploadPageSize || page.Cursor != 0)
                continue;

            ReleaseUploadPage(page);
            _uploadPages.RemoveAt(index);
        }
    }

    private static void ReleaseUploadPage(UploadPage page)
    {
        ((delegate* unmanaged[Stdcall]<nint, uint, Range*, void>)VTable(page.Resource, 9))(page.Resource, 0, null);
        nint resource = page.Resource;
        Release(ref resource);
    }

    private void DrawPrepared(nint commands, in GpuDrawParameters draw, ulong sourceAddress)
    {
        GpuDrawParameters constants = draw;
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, void*, uint, void>)VTable(commands, 36))(
            commands, 0, 40, &constants, 0);
        ulong address = sourceAddress == 0 ? _emptyAddress : sourceAddress;
        ((delegate* unmanaged[Stdcall]<nint, uint, ulong, void>)VTable(commands, 40))(
            commands, 1, address);
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, uint, uint, void>)VTable(commands, 12))(
            commands, 6, 1, 0, 0);
    }

    private void CreateRootSignature()
    {
        var parameters = stackalloc RootParameter[2];
        parameters[0] = new RootParameter { Type = 1, Constants = new RootConstants { ShaderRegister = 0, ValueCount = 40 }, Visibility = 0 };
        parameters[1] = new RootParameter { Type = 3, Descriptor = new RootDescriptor { ShaderRegister = 0 }, Visibility = 5 };
        var description = new RootSignatureDescription { ParameterCount = 2, Parameters = parameters };
        nint blob = 0;
        nint errors = 0;
        int result = D3D12SerializeRootSignature(&description, 1, out blob, out errors);
        if (result < 0)
        {
            string detail = errors == 0 ? string.Empty : Marshal.PtrToStringAnsi((nint)
                ((delegate* unmanaged[Stdcall]<nint, void*>)VTable(errors, 3))(errors)) ?? string.Empty;
            Release(ref errors);
            Check(result, $"D3D12SerializeRootSignature {detail}");
        }
        try
        {
            nint signature = 0;
            var id = new Guid("c54a6b66-72df-4ee8-8be5-a946a1429214");
            void* serialized = ((delegate* unmanaged[Stdcall]<nint, void*>)VTable(blob, 3))(blob);
            nuint serializedLength = ((delegate* unmanaged[Stdcall]<nint, nuint>)VTable(blob, 4))(blob);
            Check(((delegate* unmanaged[Stdcall]<nint, uint, void*, nuint, Guid*, nint*, int>)VTable(_device.Device, 16))(
                _device.Device, 0, serialized, serializedLength, &id, &signature),
                "ID3D12Device.CreateRootSignature");
            _rootSignature = signature;
        }
        finally
        {
            Release(ref blob);
        }
    }

    private void CreatePipeline()
    {
        byte[] vertex = ReadShader("Gubb.Hosting.Win32.Direct3D12VS.cso");
        byte[] pixel = ReadShader("Gubb.Hosting.Win32.Direct3D12PS.cso");
        fixed (byte* vertexBytes = vertex)
        fixed (byte* pixelBytes = pixel)
        {
            var description = new GraphicsPipelineDescription
            {
                RootSignature = _rootSignature,
                VertexShader = new ShaderBytecode { Bytecode = vertexBytes, Length = (nuint)vertex.Length },
                PixelShader = new ShaderBytecode { Bytecode = pixelBytes, Length = (nuint)pixel.Length },
                Blend = BlendDescription.Create(),
                SampleMask = uint.MaxValue,
                Rasterizer = new RasterizerDescription { FillMode = 3, CullMode = 1, DepthClipEnable = 1 },
                DepthStencil = new DepthStencilDescription(),
                PrimitiveTopologyType = 3,
                RenderTargetCount = 1,
                RenderTargetFormats = new RenderTargetFormats { First = Rgba8Unorm },
                SampleDescription = new SampleDescription { Count = 1 }
            };
            nint pipeline = 0;
            Guid pipelineStateId = PipelineStateId;
            Check(((delegate* unmanaged[Stdcall]<nint, GraphicsPipelineDescription*, Guid*, nint*, int>)VTable(_device.Device, 10))(
                _device.Device, &description, &pipelineStateId, &pipeline), "ID3D12Device.CreateGraphicsPipelineState");
            _pipeline = pipeline;
        }
    }

    private ulong CreateUpload(int width, int height, ReadOnlySpan<byte> pixels)
    {
        if (pixels.Length != checked(width * height * 4))
            throw new ArgumentException("RGBA image data must contain four bytes per pixel.", nameof(pixels));
        return CreateUploadBuffer(pixels);
    }

    private ulong CreatePackedCoverageUpload(int width, int height, ReadOnlySpan<byte> coverage)
    {
        if (coverage.Length != checked(width * height))
            throw new ArgumentException("Glyph coverage must contain one byte per pixel.", nameof(coverage));
        return CreateUploadBuffer(coverage);
    }

    private ulong CreateUploadBuffer(ReadOnlySpan<byte> pixels)
    {
        int allocationSize = checked((pixels.Length + 15) & ~15);
        int pageSize = Math.Max(NormalUploadPageSize, allocationSize);
        UploadPage? page = null;
        int offset = 0;
        foreach (UploadPage candidate in _uploadPages)
        {
            if (candidate.Size != pageSize || candidate.Size - candidate.Cursor < allocationSize)
                continue;

            page = candidate;
            offset = candidate.Cursor;
            break;
        }
        if (page is null)
        {
            page = CreateUploadPage(pageSize);
            _uploadPages.Add(page);
        }
        fixed (byte* source = pixels)
            Buffer.MemoryCopy(source, page.Mapped + offset, allocationSize, pixels.Length);
        new Span<byte>(page.Mapped + offset + pixels.Length, allocationSize - pixels.Length).Clear();
        page.Cursor = offset + allocationSize;
        return page.Address + (ulong)offset;
    }

    private UploadPage CreateUploadPage(int size)
    {
        var heap = new HeapProperties { Type = 2, CreationNodeMask = 1, VisibleNodeMask = 1 };
        var description = new ResourceDescription { Dimension = 1, Width = (ulong)size,
            Height = 1, DepthOrArraySize = 1, MipLevels = 1, Sample = new SampleDescription { Count = 1 }, Layout = 1 };
        nint resource = 0;
        Guid resourceId = ResourceId;
        Check(((delegate* unmanaged[Stdcall]<nint, HeapProperties*, int, ResourceDescription*, int, void*, Guid*, nint*, int>)VTable(_device.Device, 27))(
            _device.Device, &heap, 0, &description, 0xAC3, null, &resourceId, &resource), "ID3D12Device.CreateCommittedResource");
        try
        {
            void* mapped = null;
            var readRange = new Range { End = 0 };
            Check(((delegate* unmanaged[Stdcall]<nint, uint, Range*, void**, int>)VTable(resource, 8))(resource, 0, &readRange, &mapped),
                "ID3D12Resource.Map");
            ulong address = ((delegate* unmanaged[Stdcall]<nint, ulong>)VTable(resource, 11))(resource);
            var page = new UploadPage(resource, (byte*)mapped, address, size);
            resource = 0;
            return page;
        }
        finally
        {
            Release(ref resource);
        }
    }

    private static byte[] ReadShader(string name)
    {
        using Stream stream = typeof(Direct3D12Surface).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Embedded shader '{name}' was not found.");
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    public void Dispose()
    {
        _device.Dispose();
        ClearFrameAddresses();
        foreach (UploadPage page in _uploadPages)
            ReleaseUploadPage(page);
        _uploadPages.Clear();
        Release(ref _pipeline);
        Release(ref _rootSignature);
    }

    private void ClearFrameAddresses()
    {
        _glyphAddresses.Clear();
        _imageAddresses.Clear();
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

    private static readonly Guid PipelineStateId = new("765a30f3-f624-4c6f-a828-ace948622445");
    private static readonly Guid ResourceId = new("696442be-a72e-4059-bc79-5b5c98040fad");

    private sealed class UploadPage(nint resource, byte* mapped, ulong address, int size)
    {
        public nint Resource { get; } = resource;
        public byte* Mapped { get; } = mapped;
        public ulong Address { get; } = address;
        public int Size { get; } = size;
        public int Cursor { get; set; }
    }

    [DllImport("d3d12.dll", ExactSpelling = true)]
    private static extern int D3D12SerializeRootSignature(RootSignatureDescription* description, int version, out nint blob, out nint errorBlob);

    [StructLayout(LayoutKind.Sequential)] private struct RootConstants { public uint ShaderRegister, RegisterSpace, ValueCount; }
    [StructLayout(LayoutKind.Sequential)] private struct RootDescriptor { public uint ShaderRegister, RegisterSpace; }
    [StructLayout(LayoutKind.Explicit, Size = 32)] private struct RootParameter
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public RootConstants Constants;
        [FieldOffset(8)] private RootDescriptor DescriptorValue;
        [FieldOffset(24)] public uint Visibility;
        public RootDescriptor Descriptor { readonly get => DescriptorValue; set => DescriptorValue = value; }
    }
    [StructLayout(LayoutKind.Sequential)] private struct RootSignatureDescription
    {
        public uint ParameterCount;
        public RootParameter* Parameters;
        public uint StaticSamplerCount;
        public nint StaticSamplers;
        public uint Flags;
    }
    [StructLayout(LayoutKind.Sequential)] private struct ShaderBytecode { public void* Bytecode; public nuint Length; }
    [StructLayout(LayoutKind.Sequential)] private struct RenderTargetBlend
    {
        public int BlendEnable;
        public int LogicOpEnable;
        public uint SourceBlend, DestinationBlend, BlendOperation;
        public uint SourceBlendAlpha, DestinationBlendAlpha, BlendOperationAlpha;
        public uint LogicOperation;
        public byte WriteMask;
    }
    [StructLayout(LayoutKind.Sequential)] private unsafe struct BlendDescription
    {
        public int AlphaToCoverageEnable, IndependentBlendEnable;
        public fixed byte Targets[8 * 40];
        public static BlendDescription Create()
        {
            var result = new BlendDescription();
            var target = (RenderTargetBlend*)result.Targets;
            *target = new RenderTargetBlend { BlendEnable = 1, SourceBlend = 5, DestinationBlend = 6,
                BlendOperation = 1, SourceBlendAlpha = 2, DestinationBlendAlpha = 6, BlendOperationAlpha = 1, WriteMask = 15 };
            return result;
        }
    }
    [StructLayout(LayoutKind.Sequential)] private struct RasterizerDescription
    {
        public uint FillMode, CullMode, FrontCounterClockwise;
        public int DepthBias;
        public float DepthBiasClamp, SlopeScaledDepthBias;
        public uint DepthClipEnable, MultisampleEnable, AntialiasedLineEnable, ForcedSampleCount, ConservativeRaster;
    }
    [StructLayout(LayoutKind.Sequential)] private struct StencilOperationDescription { public uint Fail, DepthFail, Pass, Function; }
    [StructLayout(LayoutKind.Sequential)] private struct DepthStencilDescription
    {
        public uint DepthEnable, DepthWriteMask, DepthFunction, StencilEnable;
        public byte StencilReadMask, StencilWriteMask;
        public StencilOperationDescription FrontFace, BackFace;
    }
    [StructLayout(LayoutKind.Sequential)] private struct SampleDescription { public uint Count, Quality; }
    [StructLayout(LayoutKind.Sequential)] private struct RenderTargetFormats { public int First; public fixed int Rest[7]; }
    [StructLayout(LayoutKind.Sequential)] private struct StreamOutputDescription
    {
        public nint Declarations;
        public uint DeclarationCount;
        public nint Strides;
        public uint StrideCount, RasterizedStream;
    }
    [StructLayout(LayoutKind.Sequential)] private struct InputLayout { public nint Elements; public uint Count; }
    [StructLayout(LayoutKind.Sequential)] private struct CachedPipeline { public nint Data; public nuint Size; }
    [StructLayout(LayoutKind.Sequential)] private struct GraphicsPipelineDescription
    {
        public nint RootSignature;
        public ShaderBytecode VertexShader, PixelShader, DomainShader, HullShader, GeometryShader;
        public StreamOutputDescription StreamOutput;
        public BlendDescription Blend;
        public uint SampleMask;
        public RasterizerDescription Rasterizer;
        public DepthStencilDescription DepthStencil;
        public InputLayout InputLayout;
        public uint StripCutValue, PrimitiveTopologyType, RenderTargetCount;
        public RenderTargetFormats RenderTargetFormats;
        public int DepthStencilFormat;
        public SampleDescription SampleDescription;
        public uint NodeMask;
        public CachedPipeline CachedPipeline;
        public uint Flags;
    }
    [StructLayout(LayoutKind.Sequential)] private struct HeapProperties
    {
        public int Type, CpuPageProperty, MemoryPoolPreference;
        public uint CreationNodeMask, VisibleNodeMask;
    }
    [StructLayout(LayoutKind.Sequential)] private struct ResourceDescription
    {
        public uint Dimension;
        public ulong Alignment, Width;
        public uint Height;
        public ushort DepthOrArraySize, MipLevels;
        public int Format;
        public SampleDescription Sample;
        public uint Layout, Flags;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Range { public nuint Begin, End; }
}
