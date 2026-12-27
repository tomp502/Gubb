using System.Runtime.InteropServices;
using Gubb.Hosting;
using Gubb.Platform.X11;
using Gubb.Rendering.Gpu;

namespace Gubb.Hosting.X11;

internal sealed unsafe class X11OpenGLContext : IOpenGLContext
{
    private const int EglSurfaceType = 0x3033;
    private const int EglWindowBit = 0x0004;
    private const int EglRenderableType = 0x3040;
    private const int EglOpenGlBit = 0x0008;
    private const int EglRedSize = 0x3024;
    private const int EglGreenSize = 0x3023;
    private const int EglBlueSize = 0x3022;
    private const int EglNativeVisualId = 0x302E;
    private const int EglContextMajorVersion = 0x3098;
    private const int EglContextMinorVersion = 0x30FB;
    private const int EglContextOpenGlProfileMask = 0x30FD;
    private const int EglContextOpenGlCoreProfileBit = 0x0001;
    private const int EglNone = 0x3038;
    private const int EglExtensions = 0x3055;
    private const uint EglOpenGlApi = 0x30A2;
    private const uint EglPlatformXcb = 0x31DC;
    private const int EglPlatformXcbScreen = 0x31DE;

    private readonly int _ownerThread = Environment.CurrentManagedThreadId;
    private readonly nint _xcbWindow;
    private nint _eglDisplay;
    private nint _eglConfig;
    private nint _eglContext;
    private nint _eglSurface;
    private bool _disposed;

    internal X11OpenGLContext(UiNativeTarget target)
    {
        if (target.Kind != UiNativeTargetKind.X11 || target.Connection == 0 || target.Window == 0 ||
            (nuint)target.Window > uint.MaxValue)
            throw new ArgumentException("OpenGL X11 rendering requires a connected XCB display and valid XID.", nameof(target));

        _xcbWindow = target.Window;
        if (target.NativeVisual == 0 || target.NativeScreen < 0)
            throw new ArgumentException("OpenGL X11 rendering requires the selected X11 screen and root visual.", nameof(target));

        _eglDisplay = XcbEglDisplay.Acquire(target.Connection, target.NativeScreen);
        try
        {
            CreateContext(target.NativeVisual);
        }
        catch (Exception creationError)
        {
            try { ReleaseResources(); }
            catch (Exception cleanupError)
            {
                throw new AggregateException("X11 OpenGL context creation and cleanup both failed.", creationError, cleanupError);
            }
            throw;
        }
    }

    public nint GetProcAddress(string name)
    {
        VerifyAccess();
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        nint address = eglGetProcAddress(name);
        if (address == 0) throw new EntryPointNotFoundException($"EGL could not resolve OpenGL entry point '{name}'.");
        return address;
    }

    public void MakeCurrent()
    {
        VerifyAccess();
        if (eglMakeCurrent(_eglDisplay, _eglSurface, _eglSurface, _eglContext) == 0)
            throw EglError("make the X11 OpenGL context current");
    }

    public void Resize(int width, int height)
    {
        VerifyAccess();
        if (width < 1) throw new ArgumentOutOfRangeException(nameof(width));
        if (height < 1) throw new ArgumentOutOfRangeException(nameof(height));
        if (_eglSurface != 0) return;

        uint xcbWindow = checked((uint)(nuint)_xcbWindow);
        var createSurface = (delegate* unmanaged[Cdecl]<nint, nint, uint*, nint, nint>)eglGetProcAddress("eglCreatePlatformWindowSurfaceEXT");
        if (createSurface == null)
            throw new NotSupportedException("The EGL driver does not provide eglCreatePlatformWindowSurfaceEXT for EGL_EXT_platform_xcb.");
        _eglSurface = createSurface(_eglDisplay, _eglConfig, &xcbWindow, 0);
        if (_eglSurface == 0) throw EglError("create the X11 EGL window surface");
    }

    public void SwapBuffers()
    {
        VerifyAccess();
        if (eglSwapBuffers(_eglDisplay, _eglSurface) == 0)
            throw EglError("present the X11 OpenGL frame");
    }

    public void Dispose()
    {
        if (_disposed) return;
        VerifyAccess();
        _disposed = true;
        ReleaseResources();
    }

    private void CreateContext(uint rootVisual)
    {
        int[] configAttributes =
        [
            EglSurfaceType, EglWindowBit,
            EglRenderableType, EglOpenGlBit,
            EglRedSize, 8,
            EglGreenSize, 8,
            EglBlueSize, 8,
            EglNone
        ];
        if (eglBindAPI(EglOpenGlApi) == 0)
            throw EglError("select the desktop OpenGL API");
        if (eglChooseConfig(_eglDisplay, configAttributes, null, 0, out int configCount) == 0)
            throw EglError("choose an EGL window configuration matching the X11 root visual");
        if (configCount == 0)
            throw new NotSupportedException("The EGL driver provides no X11 window configuration for desktop OpenGL.");

        nint[] configs = new nint[configCount];
        if (eglChooseConfig(_eglDisplay, configAttributes, configs, configs.Length, out int returnedCount) == 0)
            throw EglError("enumerate EGL window configurations for the X11 root visual");
        for (int index = 0; index < returnedCount; index++)
        {
            if (eglGetConfigAttrib(_eglDisplay, configs[index], EglNativeVisualId, out int nativeVisualId) == 0)
                continue;
            if (unchecked((uint)nativeVisualId) != rootVisual)
                continue;
            _eglConfig = configs[index];
            break;
        }
        if (_eglConfig == 0)
            throw new NotSupportedException($"The EGL driver has no desktop OpenGL window configuration matching X11 root visual 0x{rootVisual:X8}.");

        int[] contextAttributes =
        [
            EglContextMajorVersion, 3,
            EglContextMinorVersion, 3,
            EglContextOpenGlProfileMask, EglContextOpenGlCoreProfileBit,
            EglNone
        ];
        _eglContext = eglCreateContext(_eglDisplay, _eglConfig, 0, contextAttributes);
        if (_eglContext == 0) throw EglError("create a desktop OpenGL 3.3 core context");
    }

    private void ReleaseResources()
    {
        Exception? failure = null;
        if (_eglDisplay != 0 && _eglContext != 0 && eglGetCurrentContext() == _eglContext &&
            eglMakeCurrent(_eglDisplay, 0, 0, 0) == 0)
            failure = EglError("release the current X11 OpenGL context");
        if (_eglSurface != 0)
        {
            if (eglDestroySurface(_eglDisplay, _eglSurface) == 0)
                failure = Combine(failure, EglError("destroy the EGL window surface"));
            _eglSurface = 0;
        }
        if (_eglContext != 0)
        {
            if (eglDestroyContext(_eglDisplay, _eglContext) == 0)
                failure = Combine(failure, EglError("destroy the EGL context"));
            _eglContext = 0;
        }
        if (_eglDisplay != 0)
        {
            XcbEglDisplay.Release(_eglDisplay);
            _eglDisplay = 0;
        }
        if (failure is not null) throw failure;
    }

    private void VerifyAccess()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_ownerThread != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("X11 OpenGL contexts are owner-thread-only.");
    }

    private static Exception EglError(string operation) =>
        new InvalidOperationException($"Could not {operation} (EGL error 0x{eglGetError():X4}).");

    private static Exception Combine(Exception? current, Exception next) => current is null
        ? next
        : new AggregateException(current, next);

    [DllImport("libEGL.so.1", CallingConvention = CallingConvention.Cdecl)]
    private static extern int eglBindAPI(uint api);

    [DllImport("libEGL.so.1", CallingConvention = CallingConvention.Cdecl)]
    private static extern int eglChooseConfig(nint display, [In] int[] attributes, [Out] nint[]? configs, int configSize, out int count);

    [DllImport("libEGL.so.1", CallingConvention = CallingConvention.Cdecl)]
    private static extern int eglGetConfigAttrib(nint display, nint config, int attribute, out int value);

    [DllImport("libEGL.so.1", CallingConvention = CallingConvention.Cdecl)]
    private static extern nint eglCreateContext(nint display, nint config, nint shareContext, [In] int[] attributes);

    [DllImport("libEGL.so.1", CallingConvention = CallingConvention.Cdecl)]
    private static extern int eglDestroyContext(nint display, nint context);

    [DllImport("libEGL.so.1", CallingConvention = CallingConvention.Cdecl)]
    private static extern int eglDestroySurface(nint display, nint surface);

    [DllImport("libEGL.so.1", CallingConvention = CallingConvention.Cdecl)]
    private static extern int eglGetError();

    [DllImport("libEGL.so.1", CallingConvention = CallingConvention.Cdecl)]
    private static extern nint eglGetCurrentContext();

    [DllImport("libEGL.so.1", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
    private static extern nint eglGetProcAddress([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport("libEGL.so.1", CallingConvention = CallingConvention.Cdecl)]
    private static extern int eglInitialize(nint display, out int major, out int minor);

    [DllImport("libEGL.so.1", CallingConvention = CallingConvention.Cdecl)]
    private static extern int eglMakeCurrent(nint display, nint draw, nint read, nint context);

    [DllImport("libEGL.so.1", CallingConvention = CallingConvention.Cdecl)]
    private static extern nint eglQueryString(nint display, int name);

    [DllImport("libEGL.so.1", CallingConvention = CallingConvention.Cdecl)]
    private static extern int eglSwapBuffers(nint display, nint surface);

    [DllImport("libEGL.so.1", CallingConvention = CallingConvention.Cdecl)]
    private static extern int eglTerminate(nint display);

    private static class XcbEglDisplay
    {
        private static readonly object Gate = new();
        private static readonly Dictionary<nint, int> References = [];

        internal static nint Acquire(nint xcbConnection, int screenNumber)
        {
            lock (Gate)
            {
                string? clientExtensions = Marshal.PtrToStringAnsi(eglQueryString(0, EglExtensions));
                if (clientExtensions is null || !clientExtensions.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("EGL_EXT_platform_xcb"))
                    throw new NotSupportedException("The EGL driver does not provide EGL_EXT_platform_xcb.");

                nint getPlatformDisplayAddress = eglGetProcAddress("eglGetPlatformDisplayEXT");
                if (getPlatformDisplayAddress == 0)
                    throw new NotSupportedException("The EGL driver advertises EGL_EXT_platform_xcb but does not provide eglGetPlatformDisplayEXT.");
                int* attributes = stackalloc int[3];
                attributes[0] = EglPlatformXcbScreen;
                attributes[1] = screenNumber;
                attributes[2] = EglNone;
                var getPlatformDisplay = (delegate* unmanaged[Cdecl]<uint, nint, int*, nint>)getPlatformDisplayAddress;
                nint display = getPlatformDisplay(EglPlatformXcb, xcbConnection, attributes);
                if (display == 0) throw EglError("get an EGL display for the XCB connection");
                if (References.TryGetValue(display, out int count))
                {
                    References[display] = checked(count + 1);
                    return display;
                }

                if (eglInitialize(display, out _, out _) == 0)
                    throw EglError("initialise the EGL display");
                References.Add(display, 1);
                return display;
            }
        }

        internal static void Release(nint display)
        {
            lock (Gate)
            {
                int count = References[display];
                if (count > 1)
                {
                    References[display] = count - 1;
                    return;
                }
                References.Remove(display);
                if (eglTerminate(display) == 0)
                    throw EglError("terminate the shared EGL display");
            }
        }
    }
}
