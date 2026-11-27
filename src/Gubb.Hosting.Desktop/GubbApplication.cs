namespace Gubb.Hosting;

public static class GubbApplication
{
    public static void Run(UiForm form, UiRendering? rendering = null)
        => Run(form, rendering, null);

    public static void Run(UiForm form, UiRendering? rendering, string? waylandAppId)
    {
        RunWithOptions(form, new UiContextOptions { WaylandAppId = waylandAppId }, rendering);
    }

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
