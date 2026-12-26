using System.ComponentModel;
using System.Runtime.InteropServices;
using Gubb.Contracts.Hosting;
using Gubb.Rendering.Gpu;

namespace Gubb.Hosting.Win32;

internal sealed class Win32OpenGLContext : IOpenGLContext
{
    private const uint DrawToWindow = 0x00000004;
    private const uint SupportOpenGl = 0x00000020;
    private const uint DoubleBuffer = 0x00000001;
    private const byte PixelTypeRgba = 0;
    private const byte MainPlane = 0;
    private const int ContextMajorVersion = 0x2091;
    private const int ContextMinorVersion = 0x2092;
    private const int ContextProfileMask = 0x9126;
    private const int ContextCoreProfile = 0x00000001;

    private readonly int _ownerThread = Environment.CurrentManagedThreadId;
    private readonly nint _window;
    private nint _deviceContext;
    private nint _renderingContext;
    private bool _disposed;

    internal unsafe Win32OpenGLContext(UiNativeTarget target)
    {
        if (target.Kind != UiNativeTargetKind.Win32 || target.Window == 0)
            throw new ArgumentException("OpenGL rendering requires a valid Win32 window target.", nameof(target));

        _window = target.Window;
        nint deviceContext = GetDC(_window);
        if (deviceContext == 0)
            throw LastError("GetDC failed for an OpenGL window.");

        nint legacyContext = 0;
        nint renderingContext = 0;
        try
        {
            SetPixelFormat(deviceContext);
            legacyContext = wglCreateContext(deviceContext);
            if (legacyContext == 0)
                throw LastError("wglCreateContext failed for the OpenGL bootstrap context.");
            if (wglMakeCurrent(deviceContext, legacyContext) == 0)
                throw LastError("wglMakeCurrent failed for the OpenGL bootstrap context.");

            nint createContextAddress = wglGetProcAddress("wglCreateContextAttribsARB");
            if (IsInvalidProcedure(createContextAddress))
                throw new NotSupportedException("The Windows OpenGL driver does not provide wglCreateContextAttribsARB.");

            var createContext = Marshal.GetDelegateForFunctionPointer<CreateContextAttribs>(createContextAddress);
            int[] attributes =
            [
                ContextMajorVersion, 3,
                ContextMinorVersion, 3,
                ContextProfileMask, ContextCoreProfile,
                0
            ];
            fixed (int* attributePointer = attributes)
                renderingContext = createContext(deviceContext, 0, attributePointer);
            if (renderingContext == 0)
                throw LastError("wglCreateContextAttribsARB failed to create an OpenGL 3.3 core context.");

            if (wglMakeCurrent(0, 0) == 0)
                throw LastError("wglMakeCurrent failed while replacing the OpenGL bootstrap context.");
            if (wglDeleteContext(legacyContext) == 0)
                throw LastError("wglDeleteContext failed for the OpenGL bootstrap context.");
            legacyContext = 0;

            if (wglMakeCurrent(deviceContext, renderingContext) == 0)
                throw LastError("wglMakeCurrent failed for the OpenGL 3.3 core context.");

            _deviceContext = deviceContext;
            _renderingContext = renderingContext;
        }
        catch (Exception primary)
        {
            List<Exception> cleanupFailures = [];
            if (wglMakeCurrent(0, 0) == 0)
                cleanupFailures.Add(LastError("wglMakeCurrent failed while cleaning up an incomplete OpenGL context."));
            if (legacyContext != 0 && wglDeleteContext(legacyContext) == 0)
                cleanupFailures.Add(LastError("wglDeleteContext failed for the OpenGL bootstrap context."));
            if (renderingContext != 0 && wglDeleteContext(renderingContext) == 0)
                cleanupFailures.Add(LastError("wglDeleteContext failed for the incomplete OpenGL context."));
            if (ReleaseDC(_window, deviceContext) == 0)
                cleanupFailures.Add(LastError("ReleaseDC failed while cleaning up an incomplete OpenGL context."));

            if (cleanupFailures.Count != 0)
            {
                cleanupFailures.Insert(0, primary);
                throw new AggregateException("Windows OpenGL context creation and cleanup both failed.", cleanupFailures);
            }

            throw;
        }
    }

    public nint GetProcAddress(string name)
    {
        VerifyAccess();
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        nint address = wglGetProcAddress(name);
        if (IsInvalidProcedure(address))
        {
            nint module = GetModuleHandleW("opengl32.dll");
            if (module != 0)
                address = GetExportAddress(module, name);
        }
        if (IsInvalidProcedure(address))
            throw new EntryPointNotFoundException($"The Windows OpenGL driver could not resolve '{name}'.");
        return address;
    }

    public void MakeCurrent()
    {
        VerifyAccess();
        if (wglMakeCurrent(_deviceContext, _renderingContext) == 0)
            throw LastError("wglMakeCurrent failed for the OpenGL context.");
    }

    public void Resize(int width, int height)
    {
        VerifyAccess();
        if (width < 1) throw new ArgumentOutOfRangeException(nameof(width));
        if (height < 1) throw new ArgumentOutOfRangeException(nameof(height));
    }

    public void SwapBuffers()
    {
        VerifyAccess();
        if (GdiSwapBuffers(_deviceContext) == 0)
            throw LastError("SwapBuffers failed for the OpenGL window.");
    }

    public void Dispose()
    {
        if (_disposed) return;
        VerifyAccess();
        _disposed = true;

        Exception? failure = null;
        if (wglMakeCurrent(0, 0) == 0)
            failure = LastError("wglMakeCurrent failed while releasing the OpenGL context.");
        if (wglDeleteContext(_renderingContext) == 0)
        {
            Exception error = LastError("wglDeleteContext failed for the OpenGL context.");
            failure = failure is null ? error : new AggregateException(failure, error);
        }
        if (ReleaseDC(_window, _deviceContext) == 0)
        {
            Exception error = LastError("ReleaseDC failed for the OpenGL window.");
            failure = failure is null ? error : new AggregateException(failure, error);
        }

        _renderingContext = 0;
        _deviceContext = 0;
        if (failure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static void SetPixelFormat(nint deviceContext)
    {
        var description = new PixelFormatDescriptor
        {
            Size = checked((ushort)Marshal.SizeOf<PixelFormatDescriptor>()),
            Version = 1,
            Flags = DrawToWindow | SupportOpenGl | DoubleBuffer,
            PixelType = PixelTypeRgba,
            ColourBits = 32,
            AlphaBits = 8,
            DepthBits = 24,
            StencilBits = 8,
            LayerType = MainPlane
        };
        int format = ChoosePixelFormat(deviceContext, ref description);
        if (format == 0)
            throw LastError("ChoosePixelFormat failed for the OpenGL window.");
        if (SetPixelFormatNative(deviceContext, format, ref description) == 0)
            throw LastError("SetPixelFormat failed for the OpenGL window.");
    }

    private static bool IsInvalidProcedure(nint address) =>
        address == 0 || address == 1 || address == 2 || address == 3 || address == -1;

    private void VerifyAccess()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (Environment.CurrentManagedThreadId != _ownerThread)
            throw new InvalidOperationException("The Windows OpenGL context is owner-thread-only.");
    }

    private static Win32Exception LastError(string operation) =>
        new(Marshal.GetLastWin32Error(), operation);

    [UnmanagedFunctionPointer(CallingConvention.Winapi, SetLastError = true)]
    private unsafe delegate nint CreateContextAttribs(nint deviceContext, nint shareContext, int* attributes);

    [StructLayout(LayoutKind.Sequential)]
    private struct PixelFormatDescriptor
    {
        public ushort Size;
        public ushort Version;
        public uint Flags;
        public byte PixelType;
        public byte ColourBits;
        public byte RedBits;
        public byte RedShift;
        public byte GreenBits;
        public byte GreenShift;
        public byte BlueBits;
        public byte BlueShift;
        public byte AlphaBits;
        public byte AlphaShift;
        public byte AccumulationBits;
        public byte AccumulationRedBits;
        public byte AccumulationGreenBits;
        public byte AccumulationBlueBits;
        public byte AccumulationAlphaBits;
        public byte DepthBits;
        public byte StencilBits;
        public byte AuxiliaryBuffers;
        public byte LayerType;
        public byte Reserved;
        public uint LayerMask;
        public uint VisibleMask;
        public uint DamageMask;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint GetDC(nint window);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int ReleaseDC(nint window, nint deviceContext);

    [DllImport("gdi32.dll", EntryPoint = "ChoosePixelFormat", SetLastError = true)]
    private static extern int ChoosePixelFormat(nint deviceContext, ref PixelFormatDescriptor descriptor);

    [DllImport("gdi32.dll", EntryPoint = "SetPixelFormat", SetLastError = true)]
    private static extern int SetPixelFormatNative(nint deviceContext, int format, ref PixelFormatDescriptor descriptor);

    [DllImport("gdi32.dll", EntryPoint = "SwapBuffers", SetLastError = true)]
    private static extern int GdiSwapBuffers(nint deviceContext);

    [DllImport("opengl32.dll", SetLastError = true)]
    private static extern nint wglCreateContext(nint deviceContext);

    [DllImport("opengl32.dll", SetLastError = true)]
    private static extern int wglDeleteContext(nint renderingContext);

    [DllImport("opengl32.dll", SetLastError = true)]
    private static extern int wglMakeCurrent(nint deviceContext, nint renderingContext);

    [DllImport("opengl32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
    private static extern nint wglGetProcAddress(string name);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint GetModuleHandleW(string moduleName);

    [DllImport("kernel32.dll", EntryPoint = "GetProcAddress", CharSet = CharSet.Ansi, SetLastError = true)]
    private static extern nint GetExportAddress(nint module, string name);
}
