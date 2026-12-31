using System.Runtime.CompilerServices;

namespace Gubb.Hosting;

/// <summary>Selects a renderer supported by the target desktop host.</summary>
public enum Renderer
{
    /// <summary>Uses Vulkan for window rendering.</summary>
    Vulkan = 0,
    /// <summary>Uses Gubb's CPU rasteriser for window rendering.</summary>
    Software = 1,
#if GUBB_DESKTOP_WIN32
    /// <summary>Uses GDI for window rendering on Windows.</summary>
    Gdi = 2,
    /// <summary>Uses Gubb's Direct3D 11 renderer on Windows.</summary>
    Direct3D11 = 3,
#endif
    /// <summary>Uses Gubb's desktop OpenGL renderer.</summary>
    OpenGL = 4,
#if GUBB_DESKTOP_WIN32
    /// <summary>Uses Gubb's Direct3D 12 renderer on Windows.</summary>
    Direct3D12 = 5
#endif
}

/// <summary>Runs a prepared <see cref="UiForm"/> on the desktop host selected for this target.</summary>
/// <remarks>
/// The desktop target selects Win32 on Windows or the current X11 or Wayland session on Linux.
/// Choose a <see cref="Renderer"/> or supply a <see cref="UiRendering"/> for that host. The default is Vulkan.
/// <c>Run</c> and <c>RunWithOptions</c> consume the single-use form and manage its context on the calling thread.
/// </remarks>
public static class GubbApplication
{
    /// <summary>Creates a rendering configuration for this desktop target.</summary>
    /// <remarks>
    /// Linux requires an X11 or Wayland display and supports Vulkan, Software and OpenGL.
    /// Windows also supports GDI, Direct3D 11 and Direct3D 12.
    /// </remarks>
    public static UiRendering CreateRendering(Renderer renderer)
    {
#if GUBB_DESKTOP_WIN32
        return CreateWindowsRendering(renderer);
#elif GUBB_DESKTOP_LINUX
        return CreateLinuxRendering(renderer, ResolveLinuxBackend());
#else
#error A desktop host target must be selected by its project.
#endif
    }

#if GUBB_DESKTOP_WIN32
    private static UiRendering CreateWindowsRendering(Renderer renderer) => renderer switch
    {
        Renderer.Vulkan => Vulkan.VulkanHosting.CreateRendering(),
        Renderer.Software => Win32.Win32Hosting.CreateSoftwareRendering(),
        Renderer.Gdi => Win32.Win32Hosting.CreateGdiRendering(),
        Renderer.Direct3D11 => Win32.Win32Hosting.CreateDirect3D11Rendering(),
        Renderer.Direct3D12 => Win32.Win32Hosting.CreateDirect3D12Rendering(),
        Renderer.OpenGL => Win32.Win32Hosting.CreateOpenGLRendering(),
        _ => throw new ArgumentOutOfRangeException(nameof(renderer), renderer,
            "The selected renderer is not supported by the Win32 desktop host.")
    };
#endif

#if GUBB_DESKTOP_LINUX
    internal static UiRendering CreateLinuxRendering(Renderer renderer, LinuxBackend backend) => renderer switch
    {
        Renderer.Vulkan => Vulkan.VulkanHosting.CreateRendering(),
        Renderer.Software => backend == LinuxBackend.X11
            ? X11.X11Hosting.CreateSoftwareRendering()
            : Wayland.WaylandHosting.CreateSoftwareRendering(),
        Renderer.OpenGL => backend == LinuxBackend.X11
            ? X11.X11Hosting.CreateOpenGLRendering()
            : Wayland.WaylandHosting.CreateOpenGLRendering(),
        _ => throw new ArgumentOutOfRangeException(nameof(renderer), renderer,
            "The selected renderer is not supported by the Linux desktop host.")
    };

    private static UiContext CreateLinuxContext(LinuxBackend backend, UiRendering rendering, UiContextOptions options)
    {
        return backend == LinuxBackend.X11
            ? X11.X11Hosting.CreateContext(rendering, options)
            : Wayland.WaylandHosting.CreateContext(rendering, options);
    }

    private static LinuxBackend ResolveLinuxBackend() => ResolveLinuxBackend(
        Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"),
        Environment.GetEnvironmentVariable("WAYLAND_SOCKET"),
        Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"),
        Environment.GetEnvironmentVariable("DISPLAY"),
        Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR"));

    internal static LinuxBackend ResolveLinuxBackend(string? sessionType, string? waylandSocket,
        string? waylandDisplay, string? display, string? runtimeDirectory)
    {
        if (string.Equals(sessionType, "x11", StringComparison.OrdinalIgnoreCase))
            return LinuxBackend.X11;
        if (string.Equals(sessionType, "wayland", StringComparison.OrdinalIgnoreCase))
            return LinuxBackend.Wayland;

        if (!string.IsNullOrWhiteSpace(waylandSocket) || !string.IsNullOrWhiteSpace(waylandDisplay))
            return LinuxBackend.Wayland;

        if (!string.IsNullOrWhiteSpace(display))
            return LinuxBackend.X11;

        if (!string.IsNullOrWhiteSpace(runtimeDirectory) &&
            File.Exists(Path.Combine(runtimeDirectory, "wayland-0")))
            return LinuxBackend.Wayland;

        throw new InvalidOperationException(
            "No Linux desktop display was found. Set XDG_SESSION_TYPE to 'x11' or 'wayland', or provide a DISPLAY or Wayland socket endpoint.");
    }

    internal enum LinuxBackend
    {
        Wayland,
        X11
    }
#endif

    /// <summary>Creates a native UI context with the selected renderer and options.</summary>
    /// <returns>A context for the calling thread. Dispose it when you have finished using it.</returns>
    public static UiContext CreateContext(Renderer renderer, UiContextOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
#if GUBB_DESKTOP_WIN32
        return Win32.Win32Hosting.CreateContext(CreateWindowsRendering(renderer), options);
#elif GUBB_DESKTOP_LINUX
        LinuxBackend backend = ResolveLinuxBackend();
        UiRendering rendering = CreateLinuxRendering(renderer, backend);
        return CreateLinuxContext(backend, rendering, options);
#endif
    }

    /// <summary>Runs the form with the selected renderer and default context options.</summary>
    [OverloadResolutionPriority(-1)]
    public static void Run(UiForm form, Renderer renderer)
    {
        ArgumentNullException.ThrowIfNull(form);
#if GUBB_DESKTOP_WIN32
        Run(form, CreateWindowsRendering(renderer));
#elif GUBB_DESKTOP_LINUX
        LinuxBackend backend = ResolveLinuxBackend();
        RunLinux(form, new UiContextOptions(), CreateLinuxRendering(renderer, backend), backend);
#endif
    }

    /// <summary>Runs the form with the selected renderer and supplied context options.</summary>
    [OverloadResolutionPriority(-1)]
    public static void RunWithOptions(UiForm form, UiContextOptions options, Renderer renderer)
    {
        ArgumentNullException.ThrowIfNull(form);
        ArgumentNullException.ThrowIfNull(options);
#if GUBB_DESKTOP_WIN32
        RunWithOptions(form, options, CreateWindowsRendering(renderer));
#elif GUBB_DESKTOP_LINUX
        LinuxBackend backend = ResolveLinuxBackend();
        RunLinux(form, options, CreateLinuxRendering(renderer, backend), backend);
#endif
    }

    /// <summary>Runs the form with default context options and the selected desktop host.</summary>
    /// <param name="form">The form to prepare and run.</param>
    /// <param name="rendering">The renderer to use, or <see langword="null"/> to create the Vulkan renderer.</param>
    /// <exception cref="ArgumentNullException"><paramref name="form"/> is <see langword="null"/>.</exception>
    public static void Run(UiForm form, UiRendering? rendering = null)
        => Run(form, rendering, null);

    /// <summary>Runs the form with a Wayland application identifier and default context options otherwise.</summary>
    /// <param name="form">The form to prepare and run.</param>
    /// <param name="rendering">The renderer to use, or <see langword="null"/> to create the Vulkan renderer.</param>
    /// <param name="waylandAppId">The application identifier passed to the Wayland host; ignored by Win32 and X11.</param>
    /// <exception cref="ArgumentNullException"><paramref name="form"/> is <see langword="null"/>.</exception>
    public static void Run(UiForm form, UiRendering? rendering, string? waylandAppId)
    {
        RunWithOptions(form, new UiContextOptions { WaylandAppId = waylandAppId }, rendering);
    }

    /// <summary>Runs the form with the supplied native context options and selected desktop host.</summary>
    /// <param name="form">The form to prepare and run.</param>
    /// <param name="options">The options passed to the selected host when it creates the context.</param>
    /// <param name="rendering">The renderer to use, or <see langword="null"/> to create the Vulkan renderer.</param>
    /// <exception cref="ArgumentNullException"><paramref name="form"/> or <paramref name="options"/> is <see langword="null"/>.</exception>
    /// <remarks>The host creates and disposes the context. Supply a fresh form for each run.</remarks>
    public static void RunWithOptions(UiForm form, UiContextOptions options, UiRendering? rendering = null)
    {
        ArgumentNullException.ThrowIfNull(form);
        ArgumentNullException.ThrowIfNull(options);

#if GUBB_DESKTOP_WIN32
        form.Run(() => Win32.Win32Hosting.CreateContext(rendering ?? Vulkan.VulkanHosting.CreateRendering(), options));
#elif GUBB_DESKTOP_LINUX
        LinuxBackend backend = ResolveLinuxBackend();
        UiRendering selectedRendering = rendering ?? CreateLinuxRendering(Renderer.Vulkan, backend);
        RunLinux(form, options, selectedRendering, backend);
#endif
    }

#if GUBB_DESKTOP_LINUX
    private static void RunLinux(UiForm form, UiContextOptions options, UiRendering rendering, LinuxBackend backend)
    {
        form.Run(() => CreateLinuxContext(backend, rendering, options));
    }
#endif
}
