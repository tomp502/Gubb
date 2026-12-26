using System.Runtime.InteropServices;
using Gubb.Hosting;
using Gubb.Rendering.Gpu;

namespace Gubb.Hosting.Wayland;

internal sealed class WaylandOpenGLContext : IOpenGLContext
{
    private const int EglSurfaceType = 0x3033;
    private const int EglWindowBit = 0x0004;
    private const int EglRenderableType = 0x3040;
    private const int EglOpenGlBit = 0x0008;
    private const int EglRedSize = 0x3024;
    private const int EglGreenSize = 0x3023;
    private const int EglBlueSize = 0x3022;
    private const int EglAlphaSize = 0x3021;
    private const int EglContextMajorVersion = 0x3098;
    private const int EglContextMinorVersion = 0x30FB;
    private const int EglContextOpenGlProfileMask = 0x30FD;
    private const int EglContextOpenGlCoreProfileBit = 0x0001;
    private const int EglNone = 0x3038;
    private readonly int _ownerThread = Environment.CurrentManagedThreadId;
    private readonly nint _waylandSurface;
    private nint _eglDisplay;
    private nint _eglConfig;
    private nint _eglContext;
    private nint _eglSurface;
    private nint _waylandWindow;
    private bool _disposed;

    internal WaylandOpenGLContext(UiNativeTarget target)
    {
        if (target.Kind != UiNativeTargetKind.Wayland || target.Connection == 0 || target.Window == 0)
            throw new ArgumentException("OpenGL Wayland rendering requires a connected display and wl_surface.", nameof(target));

        _waylandSurface = target.Window;
        _eglDisplay = WaylandEglDisplay.Acquire(target.Connection);
        try
        {
            CreateContext();
        }
        catch (Exception primary)
        {
            try { ReleaseResources(); }
            catch (Exception cleanup) { throw new AggregateException("Wayland OpenGL context creation and cleanup both failed.", primary, cleanup); }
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
            throw EglError("make the Wayland OpenGL context current");
    }

    public void Resize(int width, int height)
    {
        VerifyAccess();
        if (width < 1) throw new ArgumentOutOfRangeException(nameof(width));
        if (height < 1) throw new ArgumentOutOfRangeException(nameof(height));
        if (_waylandWindow == 0)
        {
            _waylandWindow = wl_egl_window_create(_waylandSurface, width, height);
            if (_waylandWindow == 0) throw new InvalidOperationException("wl_egl_window_create failed.");
            nint windowSurface = eglCreateWindowSurface(_eglDisplay, _eglConfig, _waylandWindow, 0);
            if (windowSurface == 0) throw EglError("create the Wayland EGL window surface");
            _eglSurface = windowSurface;
            return;
        }
        wl_egl_window_resize(_waylandWindow, width, height, 0, 0);
    }

    public void SwapBuffers()
    {
        VerifyAccess();
        if (eglSwapBuffers(_eglDisplay, _eglSurface) == 0)
            throw EglError("present the Wayland OpenGL frame");
    }

    public void Dispose()
    {
        if (_disposed) return;
        VerifyAccess();
        _disposed = true;
        ReleaseResources();
    }

    private void CreateContext()
    {
        int[] configAttributes =
        [
            EglSurfaceType, EglWindowBit,
            EglRenderableType, EglOpenGlBit,
            EglRedSize, 8,
            EglGreenSize, 8,
            EglBlueSize, 8,
            EglAlphaSize, 8,
            EglNone
        ];
        nint[] configs = new nint[1];
        if (eglBindAPI(EglOpenGlApi) == 0)
            throw EglError("select the desktop OpenGL API");
        if (eglChooseConfig(_eglDisplay, configAttributes, configs, configs.Length, out int configCount) == 0 || configCount == 0)
            throw EglError("choose an EGL window configuration for desktop OpenGL");
        _eglConfig = configs[0];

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
            failure = EglError("release the current Wayland OpenGL context");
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
        if (_waylandWindow != 0)
        {
            wl_egl_window_destroy(_waylandWindow);
            _waylandWindow = 0;
        }
        if (_eglDisplay != 0)
        {
            WaylandEglDisplay.Release(_eglDisplay);
            _eglDisplay = 0;
        }
        if (failure is not null) throw failure;
    }

    private void VerifyAccess()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_ownerThread != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("Wayland OpenGL contexts are owner-thread-only.");
    }

    private static Exception EglError(string operation) =>
        new InvalidOperationException($"Could not {operation} (EGL error 0x{eglGetError():X4}).");

    private static Exception Combine(Exception? current, Exception next) => current is null
        ? next
        : new AggregateException(current, next);

    private const uint EglOpenGlApi = 0x30A2;

    [DllImport("libEGL.so.1", CallingConvention = CallingConvention.Cdecl)]
    private static extern int eglBindAPI(uint api);

    [DllImport("libEGL.so.1", CallingConvention = CallingConvention.Cdecl)]
    private static extern int eglChooseConfig(nint display, [In] int[] attributes, [Out] nint[] configs, int configSize, out int count);

    [DllImport("libEGL.so.1", CallingConvention = CallingConvention.Cdecl)]
    private static extern nint eglCreateContext(nint display, nint config, nint shareContext, [In] int[] attributes);

    [DllImport("libEGL.so.1", CallingConvention = CallingConvention.Cdecl)]
    private static extern nint eglCreateWindowSurface(nint display, nint config, nint nativeWindow, nint attributes);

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
    private static extern nint eglGetPlatformDisplay(uint platform, nint nativeDisplay, nint attributes);

    [DllImport("libEGL.so.1", CallingConvention = CallingConvention.Cdecl)]
    private static extern int eglInitialize(nint display, out int major, out int minor);

    [DllImport("libEGL.so.1", CallingConvention = CallingConvention.Cdecl)]
    private static extern int eglMakeCurrent(nint display, nint draw, nint read, nint context);

    [DllImport("libEGL.so.1", CallingConvention = CallingConvention.Cdecl)]
    private static extern int eglSwapBuffers(nint display, nint surface);

    [DllImport("libEGL.so.1", CallingConvention = CallingConvention.Cdecl)]
    private static extern int eglTerminate(nint display);

    [DllImport("libwayland-egl.so.1", CallingConvention = CallingConvention.Cdecl)]
    private static extern nint wl_egl_window_create(nint surface, int width, int height);

    [DllImport("libwayland-egl.so.1", CallingConvention = CallingConvention.Cdecl)]
    private static extern void wl_egl_window_destroy(nint window);

    [DllImport("libwayland-egl.so.1", CallingConvention = CallingConvention.Cdecl)]
    private static extern void wl_egl_window_resize(nint window, int width, int height, int dx, int dy);

    private static class WaylandEglDisplay
    {
        private static readonly object Gate = new();
        private static readonly Dictionary<nint, int> References = [];

        internal static nint Acquire(nint waylandDisplay)
        {
            lock (Gate)
            {
                nint display = eglGetPlatformDisplay(EglPlatformWayland, waylandDisplay, 0);
                if (display == 0) throw EglError("get an EGL display for the Wayland connection");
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

    private const uint EglPlatformWayland = 0x31D8;
}
