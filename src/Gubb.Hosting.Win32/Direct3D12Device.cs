using System.Runtime.InteropServices;

namespace Gubb.Hosting.Win32;

internal sealed unsafe class Direct3D12Device : IDisposable
{
    private const int R8G8B8A8Unorm = 28;
    private const uint DescriptorHeapRenderTarget = 2;
    private const uint ResourceBarrierTransition = 0;
    private const uint ResourceStatePresent = 0;
    private const uint ResourceStateRenderTarget = 4;
    private const uint ResourceStateCopySource = 0x800;
    private const uint ResourceStateCopyDestination = 0x400;
    private const uint ResourceStatePixelShaderResource = 0x80;
    private readonly int _ownerThread = Environment.CurrentManagedThreadId;
    private readonly nint _window;
    private nint _device, _queue, _swapChain, _allocator, _commands, _descriptorHeap, _fence;
    private nint _backBuffer0, _backBuffer1;
    private ulong _fenceValue;
    private uint _descriptorSize;
    private int _width, _height, _backBufferIndex;
    private Direct3D12Layer? _target;
    private PassState _passState;
    private bool _disposed;

    internal Direct3D12Device(nint window, int width, int height)
    {
        if (window == 0)
            throw new ArgumentException("A Direct3D 12 device requires a live Win32 window.", nameof(window));
        ValidateSize(width, height);
        _window = window;

        try
        {
            CreateDevice();
            CreateCommandObjects();
            CreateSwapChain(width, height);
            CreateRenderTargets();
            _width = width;
            _height = height;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal nint Device
    {
        get { VerifyAccess(); return _device; }
    }

    internal bool RequiresWindowRetention => !_disposed && _passState == PassState.Submitted;

    internal nint Commands
    {
        get
        {
            VerifyAccess();
            if (_passState != PassState.Recording)
                throw new InvalidOperationException("A Direct3D 12 drawing pass is not active.");
            return _commands;
        }
    }

    internal int Width => _width;
    internal int Height => _height;
    internal bool HasLayerTarget => _target is not null;

    internal bool SetTarget(Direct3D12Layer? target, bool clear)
    {
        VerifyRecording();
        if (target is not null)
            target.VerifyOwner(this);
        if (ReferenceEquals(_target, target) && !clear)
            return false;

        nint commands = _commands;
        if (_target is not null && !ReferenceEquals(_target, target))
        {
            Transition(commands, _target.Resource, ResourceStateRenderTarget, ResourceStatePixelShaderResource);
            _target.State = ResourceStatePixelShaderResource;
        }
        if (target is not null && !ReferenceEquals(_target, target))
        {
            Transition(commands, target.Resource, target.State, ResourceStateRenderTarget);
            target.State = ResourceStateRenderTarget;
        }

        _target = target;
        CpuDescriptorHandle handle = target is null ? RenderTargetHandle(_backBufferIndex) : target.RenderTarget;
        ((delegate* unmanaged[Stdcall]<nint, uint, CpuDescriptorHandle*, int, CpuDescriptorHandle*, void>)VTable(commands, 46))(
            commands, 1, &handle, 0, null);
        SetViewport(target?.Width ?? _width, target?.Height ?? _height);
        if (clear)
        {
            float* transparent = stackalloc float[4] { 0, 0, 0, 0 };
            ((delegate* unmanaged[Stdcall]<nint, CpuDescriptorHandle, float*, uint, Rect*, void>)VTable(commands, 48))(
                commands, handle, transparent, 0, null);
            if (target is not null)
                target.Initialised = true;
        }
        return true;
    }

    internal void CopyTarget(Direct3D12Layer destination, int x, int y)
    {
        VerifyRecording();
        destination.VerifyOwner(this);
        nint commands = _commands;
        nint source = _target is null ? CurrentBackBuffer : _target.Resource;
        if (_target is not null && ReferenceEquals(_target, destination))
            throw new InvalidOperationException("A Direct3D 12 layer cannot copy from itself.");

        uint sourceState = _target is null ? ResourceStateRenderTarget : _target.State;
        int sourceWidth = _target?.Width ?? _width;
        int sourceHeight = _target?.Height ?? _height;
        if (x < 0 || y < 0 || (long)x + destination.Width > sourceWidth || (long)y + destination.Height > sourceHeight)
            throw new ArgumentOutOfRangeException(nameof(x), "The Direct3D 12 layer copy rectangle must fit inside the current target.");
        if (_target is not null && sourceState != ResourceStateRenderTarget)
        {
            Transition(commands, source, sourceState, ResourceStateRenderTarget);
            _target.State = ResourceStateRenderTarget;
        }
        Transition(commands, source, ResourceStateRenderTarget, ResourceStateCopySource);
        Transition(commands, destination.Resource, destination.State, ResourceStateCopyDestination);

        TextureCopyLocation destinationLocation = new() { Resource = destination.Resource, Type = 0 };
        TextureCopyLocation sourceLocation = new() { Resource = source, Type = 0 };
        Box sourceBox = new() { Left = (uint)x, Top = (uint)y, Right = checked((uint)(x + destination.Width)),
            Bottom = checked((uint)(y + destination.Height)), Back = 1 };
        ((delegate* unmanaged[Stdcall]<nint, TextureCopyLocation*, uint, uint, uint, TextureCopyLocation*, Box*, void>)VTable(commands, 16))(
            commands, &destinationLocation, 0, 0, 0, &sourceLocation, &sourceBox);
        Transition(commands, destination.Resource, ResourceStateCopyDestination, ResourceStatePixelShaderResource);
        Transition(commands, source, ResourceStateCopySource, ResourceStateRenderTarget);
        if (_target is not null)
            _target.State = ResourceStateRenderTarget;
        destination.State = ResourceStatePixelShaderResource;
    }

    internal void DrawLayer(Direct3D12Layer source, Direct3D12Layer? original, Direct3D12Layer? backdrop,
        in Gubb.Rendering.Gpu.GpuLayerPass pass, nint pipeline, nint rootSignature,
        nint descriptorHeap, uint descriptorIncrement, uint descriptorIndex, ulong coverageAddress)
    {
        VerifyRecording();
        source.VerifyOwner(this);
        original?.VerifyOwner(this);
        backdrop?.VerifyOwner(this);
        if (_target is not null && _target.State != ResourceStateRenderTarget)
        {
            Transition(_commands, _target.Resource, _target.State, ResourceStateRenderTarget);
            _target.State = ResourceStateRenderTarget;
        }
        if (_target is not null && (ReferenceEquals(_target, source) || ReferenceEquals(_target, original) ||
            ReferenceEquals(_target, backdrop)))
            throw new InvalidOperationException("A Direct3D 12 layer cannot be sampled while it is the active render target.");
        TransitionLayerForSampling(source);
        if (original is not null)
            TransitionLayerForSampling(original);
        if (backdrop is not null)
            TransitionLayerForSampling(backdrop);

        ((delegate* unmanaged[Stdcall]<nint, uint, nint*, void>)VTable(_commands, 28))(_commands, 1, &descriptorHeap);
        ((delegate* unmanaged[Stdcall]<nint, nint, void>)VTable(_commands, 25))(_commands, pipeline);
        ((delegate* unmanaged[Stdcall]<nint, nint, void>)VTable(_commands, 30))(_commands, rootSignature);
        Gubb.Rendering.Gpu.GpuLayerPass constants = pass;
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, void*, uint, void>)VTable(_commands, 36))(
            _commands, 0, 32, &constants, 0);
        GpuDescriptorHandle table = default;
        ((delegate* unmanaged[Stdcall]<nint, GpuDescriptorHandle*, void>)VTable(descriptorHeap, 10))(
            descriptorHeap, &table);
        table.Pointer += (ulong)descriptorIndex * descriptorIncrement;
        ((delegate* unmanaged[Stdcall]<nint, uint, GpuDescriptorHandle, void>)VTable(_commands, 32))(
            _commands, 1, table);
        ((delegate* unmanaged[Stdcall]<nint, uint, ulong, void>)VTable(_commands, 40))(
            _commands, 2, coverageAddress);
        ((delegate* unmanaged[Stdcall]<nint, uint, void>)VTable(_commands, 20))(_commands, 4);
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, uint, uint, void>)VTable(_commands, 12))(
            _commands, 6, 1, 0, 0);
    }

    internal void Resize(int width, int height)
    {
        VerifyAccess();
        if (_passState != PassState.Idle)
            throw new InvalidOperationException("A Direct3D 12 device cannot resize during a drawing pass.");
        if (width < 1 || height < 1 || (width == _width && height == _height))
            return;

        Release(ref _backBuffer0);
        Release(ref _backBuffer1);
        Check(((delegate* unmanaged[Stdcall]<nint, uint, uint, uint, int, uint, int>)VTable(_swapChain, 13))(
            _swapChain, 2, (uint)width, (uint)height, R8G8B8A8Unorm, 0), "IDXGISwapChain.ResizeBuffers");
        _width = width;
        _height = height;
        CreateRenderTargets();
    }

    internal nint BeginDraw()
    {
        VerifyAccess();
        if (_passState != PassState.Idle)
            throw new InvalidOperationException("A Direct3D 12 drawing pass is already active.");

        _backBufferIndex = (int)((delegate* unmanaged[Stdcall]<nint, uint>)VTable(_swapChain, 36))(_swapChain);
        Check(((delegate* unmanaged[Stdcall]<nint, int>)VTable(_allocator, 8))(_allocator), "ID3D12CommandAllocator.Reset");
        Check(((delegate* unmanaged[Stdcall]<nint, nint, nint, int>)VTable(_commands, 10))(_commands, _allocator, 0),
            "ID3D12GraphicsCommandList.Reset");
        ResourceBarrier(ResourceStatePresent, ResourceStateRenderTarget);
        CpuDescriptorHandle target = RenderTargetHandle(_backBufferIndex);
        float* black = stackalloc float[4] { 0, 0, 0, 1 };
        ((delegate* unmanaged[Stdcall]<nint, CpuDescriptorHandle, float*, uint, Rect*, void>)VTable(_commands, 48))(
            _commands, target, black, 0, null);
        ((delegate* unmanaged[Stdcall]<nint, uint, CpuDescriptorHandle*, int, CpuDescriptorHandle*, void>)VTable(_commands, 46))(
            _commands, 1, &target, 0, null);
        _target = null;
        SetViewport(_width, _height);
        _passState = PassState.Recording;
        return _commands;
    }

    internal void EndDrawAndPresent()
    {
        VerifyAccess();
        if (_passState != PassState.Recording)
            throw new InvalidOperationException("A Direct3D 12 drawing pass is not active.");

        ResourceBarrier(ResourceStateRenderTarget, ResourceStatePresent);
        Check(((delegate* unmanaged[Stdcall]<nint, int>)VTable(_commands, 9))(_commands), "ID3D12GraphicsCommandList.Close");
        nint commandList = _commands;
        ((delegate* unmanaged[Stdcall]<nint, uint, nint*, void>)VTable(_queue, 10))(_queue, 1, &commandList);
        _passState = PassState.Submitted;

        int presentResult = ((delegate* unmanaged[Stdcall]<nint, uint, uint, int>)VTable(_swapChain, 8))(_swapChain, 1, 0);
        SignalAndWait();
        _passState = PassState.Idle;
        Check(presentResult, "IDXGISwapChain.Present");
    }

    internal void AbortDraw()
    {
        VerifyAccess();
        if (_passState != PassState.Recording)
            return;
        int result = ((delegate* unmanaged[Stdcall]<nint, int>)VTable(_commands, 9))(_commands);
        _target = null;
        _passState = PassState.Idle;
        Check(result, "ID3D12GraphicsCommandList.Close after replay failure");
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        if (Environment.CurrentManagedThreadId != _ownerThread)
            throw new InvalidOperationException("Direct3D 12 resources must be released on the creating thread.");

        if (_passState == PassState.Submitted)
        {
            try
            {
                SignalAndWait();
            }
            catch when (IsDeviceRemoved())
            {
                // A removed device cannot continue reading the upload pages.
            }
        }

        _disposed = true;
        Release(ref _backBuffer0);
        Release(ref _backBuffer1);
        Release(ref _swapChain);
        Release(ref _commands);
        Release(ref _allocator);
        Release(ref _descriptorHeap);
        Release(ref _fence);
        Release(ref _queue);
        Release(ref _device);
    }

    private void CreateDevice()
    {
        Guid deviceId = new("189819f1-1db6-4b57-be54-1821339b85f7");
        nint device = 0;
        Check(D3D12CreateDevice(0, 0xB000, &deviceId, &device), "D3D12CreateDevice");
        _device = device;
    }

    private void CreateSwapChain(int width, int height)
    {
        Guid factoryId = new("50c83a1c-e072-4c48-87b0-3630fa36a6d0");
        nint factory = 0;
        Check(CreateDXGIFactory2(0, &factoryId, &factory), "CreateDXGIFactory2");
        try
        {
            SwapChainDescription description = new()
            {
                Width = (uint)width,
                Height = (uint)height,
                Format = R8G8B8A8Unorm,
                SampleCount = 1,
                BufferUsage = 0x20,
                BufferCount = 2,
                Scaling = 0,
                SwapEffect = 3,
                AlphaMode = 0,
                Flags = 0
            };
            Guid swapChainId = new("94d99bdb-f1f8-4ab0-b236-7da0170edab1");
            nint swapChain1 = 0;
            Check(((delegate* unmanaged[Stdcall]<nint, nint, nint, SwapChainDescription*, void*, nint, nint*, int>)
                VTable(factory, 15))(factory, _queue, _window, &description, null, 0, &swapChain1),
                "IDXGIFactory2.CreateSwapChainForHwnd");
            try
            {
                nint swapChain3 = 0;
                Check(((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)VTable(swapChain1, 0))(
                    swapChain1, &swapChainId, &swapChain3), "IDXGISwapChain1.QueryInterface(IDXGISwapChain3)");
                _swapChain = swapChain3;
            }
            finally { Release(ref swapChain1); }
            Check(((delegate* unmanaged[Stdcall]<nint, nint, uint, int>)VTable(factory, 8))(
                factory, _window, 0x2), "IDXGIFactory.MakeWindowAssociation");
        }
        finally { Release(ref factory); }
    }

    private void CreateCommandObjects()
    {
        Guid queueId = new("0ec870a6-5d7e-4c22-8cfc-5baae07616ed");
        CommandQueueDescription queueDescription = new() { Type = 0, Priority = 0, Flags = 0, NodeMask = 0 };
        nint queue = 0;
        Check(((delegate* unmanaged[Stdcall]<nint, CommandQueueDescription*, Guid*, nint*, int>)VTable(_device, 8))(
            _device, &queueDescription, &queueId, &queue), "ID3D12Device.CreateCommandQueue");
        _queue = queue;

        Guid allocatorId = new("6102dee4-af59-4b09-b999-b44d73f09b24");
        nint allocator = 0;
        Check(((delegate* unmanaged[Stdcall]<nint, int, Guid*, nint*, int>)VTable(_device, 9))(
            _device, 0, &allocatorId, &allocator), "ID3D12Device.CreateCommandAllocator");
        _allocator = allocator;

        Guid listId = new("5b160d0f-ac1b-4185-8ba8-b3ae42a5a455");
        nint commands = 0;
        Check(((delegate* unmanaged[Stdcall]<nint, uint, int, nint, nint, Guid*, nint*, int>)VTable(_device, 12))(
            _device, 0, 0, _allocator, 0, &listId, &commands), "ID3D12Device.CreateCommandList");
        _commands = commands;
        Check(((delegate* unmanaged[Stdcall]<nint, int>)VTable(_commands, 9))(_commands), "ID3D12GraphicsCommandList.Close");

        Guid heapId = new("8efb471d-616c-4f49-90f7-127bb763fa51");
        DescriptorHeapDescription heapDescription = new() { Type = DescriptorHeapRenderTarget, NumDescriptors = 2 };
        nint heap = 0;
        Check(((delegate* unmanaged[Stdcall]<nint, DescriptorHeapDescription*, Guid*, nint*, int>)VTable(_device, 14))(
            _device, &heapDescription, &heapId, &heap), "ID3D12Device.CreateDescriptorHeap");
        _descriptorHeap = heap;
        _descriptorSize = ((delegate* unmanaged[Stdcall]<nint, uint, uint>)VTable(_device, 15))(_device, DescriptorHeapRenderTarget);

        Guid fenceId = new("0a753dcf-c4d8-4b91-adf6-be5a60d95a76");
        nint fence = 0;
        Check(((delegate* unmanaged[Stdcall]<nint, ulong, uint, Guid*, nint*, int>)VTable(_device, 36))(
            _device, 0, 0, &fenceId, &fence), "ID3D12Device.CreateFence");
        _fence = fence;
    }

    private void CreateRenderTargets()
    {
        Guid resourceId = new("696442be-a72e-4059-bc79-5b5c98040fad");
        nint buffer0 = 0;
        nint buffer1 = 0;
        Check(((delegate* unmanaged[Stdcall]<nint, uint, Guid*, nint*, int>)VTable(_swapChain, 9))(_swapChain, 0, &resourceId, &buffer0),
            "IDXGISwapChain.GetBuffer(0)");
        try
        {
            Check(((delegate* unmanaged[Stdcall]<nint, uint, Guid*, nint*, int>)VTable(_swapChain, 9))(_swapChain, 1, &resourceId, &buffer1),
                "IDXGISwapChain.GetBuffer(1)");
            _backBuffer0 = buffer0;
            _backBuffer1 = buffer1;
            buffer0 = 0;
            buffer1 = 0;
            CpuDescriptorHandle handle = DescriptorHeapStart();
            ((delegate* unmanaged[Stdcall]<nint, nint, void*, CpuDescriptorHandle, void>)VTable(_device, 20))(
                _device, _backBuffer0, null, handle);
            handle.Pointer += _descriptorSize;
            ((delegate* unmanaged[Stdcall]<nint, nint, void*, CpuDescriptorHandle, void>)VTable(_device, 20))(
                _device, _backBuffer1, null, handle);
        }
        finally
        {
            Release(ref buffer0);
            Release(ref buffer1);
        }
    }

    private CpuDescriptorHandle DescriptorHeapStart()
    {
        CpuDescriptorHandle handle = default;
        ((delegate* unmanaged[Stdcall]<nint, CpuDescriptorHandle*, void>)VTable(_descriptorHeap, 9))(_descriptorHeap, &handle);
        return handle;
    }

    private CpuDescriptorHandle RenderTargetHandle(int index)
    {
        CpuDescriptorHandle handle = DescriptorHeapStart();
        handle.Pointer += (nuint)(index * _descriptorSize);
        return handle;
    }

    private void ResourceBarrier(uint before, uint after)
    {
        ResourceTransition transition = new()
        {
            Resource = _backBufferIndex == 0 ? _backBuffer0 : _backBuffer1,
            Subresource = uint.MaxValue,
            StateBefore = before,
            StateAfter = after
        };
        ResourceBarrierDescription barrier = new() { Type = ResourceBarrierTransition, Flags = 0, Transition = transition };
        ((delegate* unmanaged[Stdcall]<nint, uint, ResourceBarrierDescription*, void>)VTable(_commands, 26))(
            _commands, 1, &barrier);
    }

    private void SetViewport(int width, int height)
    {
        Viewport viewport = new() { Width = width, Height = height, MaxDepth = 1 };
        ((delegate* unmanaged[Stdcall]<nint, uint, Viewport*, void>)VTable(_commands, 21))(_commands, 1, &viewport);
        Rect scissor = new() { Right = width, Bottom = height };
        ((delegate* unmanaged[Stdcall]<nint, uint, Rect*, void>)VTable(_commands, 22))(_commands, 1, &scissor);
    }

    private void TransitionLayerForSampling(Direct3D12Layer layer)
    {
        if (layer.State == ResourceStatePixelShaderResource)
            return;
        Transition(_commands, layer.Resource, layer.State, ResourceStatePixelShaderResource);
        layer.State = ResourceStatePixelShaderResource;
    }

    private nint CurrentBackBuffer => _backBufferIndex == 0 ? _backBuffer0 : _backBuffer1;

    private void VerifyRecording()
    {
        VerifyAccess();
        if (_passState != PassState.Recording)
            throw new InvalidOperationException("A Direct3D 12 drawing pass is not active.");
    }

    private static void Transition(nint commands, nint resource, uint before, uint after)
    {
        if (before == after)
            return;
        ResourceTransition transition = new()
        {
            Resource = resource,
            Subresource = uint.MaxValue,
            StateBefore = before,
            StateAfter = after
        };
        ResourceBarrierDescription barrier = new() { Type = ResourceBarrierTransition, Flags = 0, Transition = transition };
        ((delegate* unmanaged[Stdcall]<nint, uint, ResourceBarrierDescription*, void>)VTable(commands, 26))(
            commands, 1, &barrier);
    }

    private void SignalAndWait()
    {
        ulong value = ++_fenceValue;
        Check(((delegate* unmanaged[Stdcall]<nint, nint, ulong, int>)VTable(_queue, 14))(_queue, _fence, value),
            "ID3D12CommandQueue.Signal");

        ulong completed = ((delegate* unmanaged[Stdcall]<nint, ulong>)VTable(_fence, 8))(_fence);
        if (completed == ulong.MaxValue)
            throw new COMException("The Direct3D 12 device was removed while waiting for the queue.");
        if (completed < value)
        {
            // A null event handle blocks until the fence reaches this value.
            Check(((delegate* unmanaged[Stdcall]<nint, ulong, nint, int>)VTable(_fence, 9))(_fence, value, 0),
                "ID3D12Fence.SetEventOnCompletion");

            completed = ((delegate* unmanaged[Stdcall]<nint, ulong>)VTable(_fence, 8))(_fence);
            if (completed == ulong.MaxValue)
                throw new COMException("The Direct3D 12 device was removed while waiting for the queue.");
            if (completed < value)
                throw new InvalidOperationException("The Direct3D 12 queue wait returned before the requested fence value completed.");
        }
    }

    private bool IsDeviceRemoved()
    {
        return _fence != 0 && ((delegate* unmanaged[Stdcall]<nint, ulong>)VTable(_fence, 8))(_fence) == ulong.MaxValue;
    }

    private void VerifyAccess()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (Environment.CurrentManagedThreadId != _ownerThread)
            throw new InvalidOperationException("Direct3D 12 drawing must run on the window's creating thread.");
    }

    private static void ValidateSize(int width, int height)
    {
        if (width < 1)
            throw new ArgumentOutOfRangeException(nameof(width));
        if (height < 1)
            throw new ArgumentOutOfRangeException(nameof(height));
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

    private enum PassState
    {
        Idle,
        Recording,
        Submitted
    }

    [StructLayout(LayoutKind.Sequential)] private struct CommandQueueDescription { public int Type, Priority; public uint Flags, NodeMask; }
    [StructLayout(LayoutKind.Sequential)] internal struct DescriptorHeapDescription { public uint Type, NumDescriptors, Flags, NodeMask; }
    [StructLayout(LayoutKind.Sequential)] internal struct CpuDescriptorHandle { public nuint Pointer; }
    [StructLayout(LayoutKind.Sequential)] private struct GpuDescriptorHandle { public ulong Pointer; }
    [StructLayout(LayoutKind.Sequential)] private struct Viewport { public float X, Y, Width, Height, MinDepth, MaxDepth; }
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct ResourceTransition { public nint Resource; public uint Subresource, StateBefore, StateAfter; }
    [StructLayout(LayoutKind.Explicit, Size = 48)] private struct TextureCopyLocation
    {
        [FieldOffset(0)] public nint Resource;
        [FieldOffset(8)] public uint Type;
        [FieldOffset(16)] public uint SubresourceIndex;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Box { public uint Left, Top, Front, Right, Bottom, Back; }
    [StructLayout(LayoutKind.Explicit, Size = 32)] private struct ResourceBarrierDescription
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(4)] public uint Flags;
        [FieldOffset(8)] public ResourceTransition Transition;
    }
    [StructLayout(LayoutKind.Sequential)] private struct SwapChainDescription
    {
        public uint Width, Height;
        public int Format;
        public int Stereo;
        public uint SampleCount, SampleQuality, BufferUsage, BufferCount;
        public int Scaling, SwapEffect;
        public uint AlphaMode, Flags;
    }

    [DllImport("d3d12.dll", ExactSpelling = true)] private static extern int D3D12CreateDevice(
        nint adapter, int minimumFeatureLevel, Guid* interfaceId, nint* device);
    [DllImport("dxgi.dll", ExactSpelling = true)] private static extern int CreateDXGIFactory2(
        uint flags, Guid* interfaceId, nint* factory);
}
