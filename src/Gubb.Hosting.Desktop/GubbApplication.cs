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

/// <summary>Runs a prepared <see cref="UiForm"/> on the desktop host selected by the target project.</summary>
/// <remarks>
/// The target-specific Desktop.Win32 or Desktop.Wayland project selects the native host; Vulkan
/// rendering is used when no renderer is supplied. Running consumes the single-use form and manages
/// its context synchronously on the calling thread.
/// </remarks>
public static class GubbApplication
{
    /// <summary>Creates a rendering configuration for the selected renderer.</summary>
    public static UiRendering CreateRendering(Renderer renderer) => renderer switch
    {
        Renderer.Vulkan => Vulkan.VulkanHosting.CreateRendering(),
#if GUBB_DESKTOP_WIN32
        Renderer.Software => Win32.Win32Hosting.CreateSoftwareRendering(),
#elif GUBB_DESKTOP_WAYLAND
        Renderer.Software => Wayland.WaylandHosting.CreateSoftwareRendering(),
#endif
#if GUBB_DESKTOP_WIN32
        Renderer.Gdi => Win32.Win32Hosting.CreateGdiRendering(),
        Renderer.Direct3D11 => Win32.Win32Hosting.CreateDirect3D11Rendering(),
        Renderer.Direct3D12 => Win32.Win32Hosting.CreateDirect3D12Rendering(),
        Renderer.OpenGL => Win32.Win32Hosting.CreateOpenGLRendering(),
#elif GUBB_DESKTOP_WAYLAND
        Renderer.OpenGL => Wayland.WaylandHosting.CreateOpenGLRendering(),
#endif
        _ => throw new ArgumentOutOfRangeException(nameof(renderer), renderer,
            "The selected renderer is not supported by this desktop host.")
    };

    /// <summary>Creates a native UI context with the selected renderer and options.</summary>
    public static UiContext CreateContext(Renderer renderer, UiContextOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        UiRendering rendering = CreateRendering(renderer);
#if GUBB_DESKTOP_WIN32
        return Win32.Win32Hosting.CreateContext(rendering, options);
#elif GUBB_DESKTOP_WAYLAND
        return Wayland.WaylandHosting.CreateContext(rendering, options);
#else
#error A desktop host target must be selected by its project.
#endif
    }

    /// <summary>Runs the form with the selected renderer and default context options.</summary>
    [OverloadResolutionPriority(-1)]
    public static void Run(UiForm form, Renderer renderer)
    {
        ArgumentNullException.ThrowIfNull(form);
        Run(form, CreateRendering(renderer));
    }

    /// <summary>Runs the form with the selected renderer and supplied context options.</summary>
    [OverloadResolutionPriority(-1)]
    public static void RunWithOptions(UiForm form, UiContextOptions options, Renderer renderer)
    {
        ArgumentNullException.ThrowIfNull(form);
        ArgumentNullException.ThrowIfNull(options);
        RunWithOptions(form, options, CreateRendering(renderer));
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
    /// <param name="waylandAppId">The application identifier passed to the Wayland host; ignored by the Win32 host.</param>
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
    public static void RunWithOptions(UiForm form, UiContextOptions options, UiRendering? rendering = null)
    {
        ArgumentNullException.ThrowIfNull(form);
        ArgumentNullException.ThrowIfNull(options);

#if GUBB_DESKTOP_WIN32
        form.Run(() => Win32.Win32Hosting.CreateContext(rendering ?? Vulkan.VulkanHosting.CreateRendering(), options));
#elif GUBB_DESKTOP_WAYLAND
        form.Run(() => Wayland.WaylandHosting.CreateContext(rendering ?? Vulkan.VulkanHosting.CreateRendering(), options));
#else
#error A desktop host target must be selected by its project.
#endif
    }
}
