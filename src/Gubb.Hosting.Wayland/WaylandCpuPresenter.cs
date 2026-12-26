using System.Buffers;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Gubb.Hosting;
using Gubb.Platform.Wayland;
using Gubb.Rendering.Cpu;
using static Gubb.Platform.Wayland.WaylandProtocol;

namespace Gubb.Hosting.Wayland;

internal interface IWaylandCpuBuffer : IDisposable
{
    int Width { get; }
    int Height { get; }
    nint Proxy { get; }
    Memory<byte> Pixels { get; }
    bool IsReleased { get; }
    void MarkSubmitted();
}

internal sealed class WaylandCpuPresenter : ICpuPresenter
{
    private const int MaximumBuffers = 2;
    private readonly int _ownerThread = Environment.CurrentManagedThreadId;
    private readonly Func<int, int, IWaylandCpuBuffer> _createBuffer;
    private readonly Action<IWaylandCpuBuffer, int, int> _present;
    private readonly List<IWaylandCpuBuffer> _buffers = [];
    private IWaylandCpuBuffer? _acquired;
    private bool _disposed;
    public bool SupportsTransparentFrameCorners => true;

    internal WaylandCpuPresenter(UiNativeTarget target)
    {
        if (target.Kind != UiNativeTargetKind.Wayland || target.Connection == 0 || target.Window == 0 || target.SharedMemory == 0)
            throw new ArgumentException("Software Wayland rendering requires a connected window and wl_shm target.", nameof(target));
        _createBuffer = (width, height) => WaylandShmBuffer.Create(target.SharedMemory, width, height);
        _present = (buffer, width, height) =>
        {
            Request(target.Window, 1, args: [Arg.P(buffer.Proxy), Arg.I(0), Arg.I(0)]);
            Request(target.Window, 2, args: [Arg.I(0), Arg.I(0), Arg.I(width), Arg.I(height)]);
            Request(target.Window, 6);
        };
    }

    internal WaylandCpuPresenter(Func<int, int, IWaylandCpuBuffer> createBuffer,
        Action<IWaylandCpuBuffer, int, int> present)
    {
        _createBuffer = createBuffer ?? throw new ArgumentNullException(nameof(createBuffer));
        _present = present ?? throw new ArgumentNullException(nameof(present));
    }

    public bool TryAcquire(int width, int height, UiNativePaintTarget? paintTarget, out Memory<byte> pixels)
    {
        VerifyAccess();
        pixels = Memory<byte>.Empty;
        _acquired = null;
        for (int index = 0; index < _buffers.Count; index++)
        {
            IWaylandCpuBuffer buffer = _buffers[index];
            if (buffer.Width == width && buffer.Height == height && buffer.IsReleased)
            {
                _acquired = buffer;
                break;
            }
            if (!buffer.IsReleased) continue;
            buffer.Dispose();
            _buffers.RemoveAt(index--);
        }

        if (_acquired is null && _buffers.Count < MaximumBuffers)
        {
            _acquired = _createBuffer(width, height);
            _buffers.Add(_acquired);
        }
        if (_acquired is null) return false;
        pixels = _acquired.Pixels;
        return true;
    }

    public void Present(int width, int height, UiNativePaintTarget? paintTarget)
    {
        VerifyAccess();
        IWaylandCpuBuffer buffer = _acquired
            ?? throw new InvalidOperationException("A Wayland software frame must acquire shared memory before presentation.");
        if (buffer.Width != width || buffer.Height != height)
            throw new InvalidOperationException("The acquired Wayland software buffer does not match the frame size.");

        _present(buffer, width, height);
        buffer.MarkSubmitted();
        _acquired = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        VerifyAccess();
        _disposed = true;
        _acquired = null;

        foreach (IWaylandCpuBuffer buffer in _buffers) buffer.Dispose();
        _buffers.Clear();
    }

    private void VerifyAccess()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_ownerThread != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("The Wayland software presenter is owner-thread-only.");
    }
}

internal sealed unsafe class WaylandShmBuffer : IWaylandCpuBuffer
{
    private const uint Argb8888 = 0;
    private const int MapShared = 1;
    private const int ReadWrite = 1 | 2;
    private static readonly BufferRelease ReleaseCallback = OnRelease;
    private static readonly nint ReleaseCallbackPointer = Marshal.GetFunctionPointerForDelegate(ReleaseCallback);
    private readonly int _fileDescriptor;
    private readonly MappedWaylandPixels _mapping;
    private readonly nint[] _listenerCallbacks;
    private GCHandle _selfHandle;
    private bool _releaseReceived = true;
    private bool _resourcesReleased;
    private nint _proxy;

    private WaylandShmBuffer(int width, int height, int fileDescriptor, MappedWaylandPixels mapping, nint proxy)
    {
        Width = width;
        Height = height;
        _fileDescriptor = fileDescriptor;
        _mapping = mapping;
        _proxy = proxy;
        _listenerCallbacks = GC.AllocateArray<nint>(1, pinned: true);
        _listenerCallbacks[0] = ReleaseCallbackPointer;
        _selfHandle = GCHandle.Alloc(this);
        fixed (nint* callbackPointer = _listenerCallbacks)
        {
            if (wl_proxy_add_listener(_proxy, (nint)callbackPointer, GCHandle.ToIntPtr(_selfHandle)) != 0)
            {
                _selfHandle.Free();
                throw new InvalidOperationException("Could not attach the wl_buffer release listener.");
            }
        }
    }

    public int Width { get; }
    public int Height { get; }
    public nint Proxy => _proxy;
    public Memory<byte> Pixels => _mapping.Memory;
    public bool IsReleased => _releaseReceived;

    internal static WaylandShmBuffer Create(nint sharedMemory, int width, int height)
    {
        if (width < 1) throw new ArgumentOutOfRangeException(nameof(width));
        if (height < 1) throw new ArgumentOutOfRangeException(nameof(height));
        int stride = checked(width * 4);
        int size = checked(stride * height);
        int fd = memfd_create("gubb-software-frame", 1);
        if (fd < 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not create Wayland frame storage.");

        MappedWaylandPixels? mapping = null;
        nint pool = 0;
        nint buffer = 0;
        try
        {
            if (ftruncate(fd, size) != 0)
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not size Wayland frame storage.");
            nint address = mmap(0, (nuint)size, ReadWrite, MapShared, fd, 0);
            if (address == new nint(-1))
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not map Wayland frame storage.");
            mapping = new MappedWaylandPixels(address, size);

            pool = Request(sharedMemory, 0, ShmPool, 1, Arg.P(0), Arg.I(fd), Arg.I(size));
            if (pool == 0) throw new InvalidOperationException("The compositor did not create a wl_shm_pool.");
            buffer = Request(pool, 0, WaylandProtocol.Buffer, 1, Arg.P(0), Arg.I(0), Arg.I(width), Arg.I(height), Arg.I(stride), Arg.U(Argb8888));
            if (buffer == 0) throw new InvalidOperationException("The compositor did not create a wl_buffer.");
            Destroy(ref pool, 1);
            var created = new WaylandShmBuffer(width, height, fd, mapping, buffer);
            mapping = null;
            buffer = 0;
            return created;
        }
        catch
        {
            if (pool != 0) Destroy(ref pool, 1);
            if (buffer != 0) Destroy(ref buffer);
            if (mapping is not null) ((IDisposable)mapping).Dispose();
            _ = close(fd);
            throw;
        }
    }

    public void MarkSubmitted() => _releaseReceived = false;

    public void Dispose()
    {
        if (_resourcesReleased) return;
        ReleaseResources();
    }

    private static void OnRelease(nint data, nint proxy)
    {
        var handle = GCHandle.FromIntPtr(data);
        if (handle.Target is not WaylandShmBuffer buffer) return;
        buffer._releaseReceived = true;
    }

    private void ReleaseResources()
    {
        if (_resourcesReleased) return;
        _resourcesReleased = true;
        Destroy(ref _proxy);
        ((IDisposable)_mapping).Dispose();
        _ = close(_fileDescriptor);
        if (_selfHandle.IsAllocated) _selfHandle.Free();
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void BufferRelease(nint data, nint proxy);

    private sealed class MappedWaylandPixels(nint address, int length) : MemoryManager<byte>
    {
        private nint _address = address;
        private readonly int _length = length;

        public override Span<byte> GetSpan()
        {
            ObjectDisposedException.ThrowIf(_address == 0, this);
            return new Span<byte>((void*)_address, _length);
        }

        public override MemoryHandle Pin(int elementIndex = 0)
        {
            ObjectDisposedException.ThrowIf(_address == 0, this);
            if ((uint)elementIndex > (uint)_length) throw new ArgumentOutOfRangeException(nameof(elementIndex));
            return new MemoryHandle((byte*)_address + elementIndex);
        }

        public override void Unpin() { }

        protected override void Dispose(bool disposing)
        {
            if (_address == 0) return;
            _ = munmap(_address, (nuint)_length);
            _address = 0;
        }
    }

    [DllImport("libc", CallingConvention = CallingConvention.Cdecl, EntryPoint = "memfd_create", SetLastError = true)]
    private static extern int memfd_create([MarshalAs(UnmanagedType.LPUTF8Str)] string name, uint flags);
    [DllImport("libc", CallingConvention = CallingConvention.Cdecl, SetLastError = true)]
    private static extern int ftruncate(int fileDescriptor, long length);
    [DllImport("libc", CallingConvention = CallingConvention.Cdecl, SetLastError = true)]
    private static extern nint mmap(nint address, nuint length, int protection, int flags, int fileDescriptor, long offset);
    [DllImport("libc", CallingConvention = CallingConvention.Cdecl, SetLastError = true)]
    private static extern int munmap(nint address, nuint length);
    [DllImport("libc", CallingConvention = CallingConvention.Cdecl, SetLastError = true)]
    private static extern int close(int fileDescriptor);
}
