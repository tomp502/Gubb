namespace Gubb.Hosting;

/// <summary>Runs a prepared <see cref="UiForm"/> on the desktop host selected by the target project.</summary>
/// <remarks>
/// The target-specific Desktop.Win32 or Desktop.Wayland project selects the native host; Vulkan
/// rendering is used when no renderer is supplied. Running consumes the single-use form and manages
/// its context synchronously on the calling thread.
/// </remarks>
public static class GubbApplication
{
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
