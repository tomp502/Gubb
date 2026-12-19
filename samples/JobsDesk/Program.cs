using Gubb.Hosting;
using Gubb.Hosting.Vulkan;
#if WINDOWS
using Gubb.Hosting.Win32;
#else
using Gubb.Hosting.Wayland;
#endif
using Gubb.Ui;

namespace Gubb.JobsDesk;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        JobsDeskView? view = null;
        UiContext? context = null;
        int exitCode = 1;
        bool contextDisposed = true;
        try
        {
            view = new JobsDeskView(QuoteDraft.CreateSamples());
#if WINDOWS
            context = Win32Hosting.CreateContext(VulkanHosting.CreateRendering(), new UiContextOptions());
#else
            context = WaylandHosting.CreateContext(VulkanHosting.CreateRendering(), new UiContextOptions());
#endif
            UiWindow window = context.OpenWindow(UiContent.Automatic(view.Root),
                new UiWindowOptions("Jobs Desk", 800, 550, Frame: UiFrameMode.GubbDrawn));
            window.GeometryChanged += (_, _) => view.MeasureViewportHeight();
            view.MeasureViewportHeight();
            using var testing = GubbTestHost.ConnectIfRequested(window);
            context.Run();
            exitCode = 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
        }
        finally
        {
            if (context is not null)
            {
                contextDisposed = false;
                try { context.Dispose(); contextDisposed = true; }
                catch (Exception error) { Console.Error.WriteLine(error); exitCode = 1; }
            }
            // The context borrows the view's root; release it only after the host disposes cleanly.
            if (contextDisposed)
            {
                try { view?.Dispose(); }
                catch (Exception error) { Console.Error.WriteLine(error); exitCode = 1; }
            }
        }
        return exitCode;
    }
}
