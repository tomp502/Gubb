using Gubb.Hosting;
using Gubb.Hosting.Vulkan;
using Gubb.Hosting.Wayland;
using Gubb.Layout;
using Gubb.Playground;
using Gubb.Proofs.Shared;
using System.Runtime.ExceptionServices;

try
{
    if (args is ["--help"] or ["-h"])
    {
        Console.WriteLine("Gubb.Proofs.Wayland --geometry-form | --frame-proof [--client-frame] | --vulkan-child");
        return 0;
    }
    if (args is ["--vulkan-child"])
        return Gubb.Proofs.Wayland.WaylandChildVulkanProof.Run(string.Equals(Environment.GetEnvironmentVariable("GUBB_WINDOW_DIAGNOSTICS"), "1", StringComparison.Ordinal));
    if (args.Length is 1 or 2 && args.Contains("--frame-proof", StringComparer.Ordinal) &&
        args.All(arg => arg is "--frame-proof" or "--client-frame") && args.Distinct(StringComparer.Ordinal).Count() == args.Length)
    {
        Console.WriteLine("Frame proof: click the rectangle to change colour.");
        return DirectFrameProof.Run(new WaylandNativeContext(), VulkanHosting.CreateRendering(), UiNativeTargetKind.Wayland,
            args.Length == 2 ? UiFrameMode.GubbDrawn : UiFrameMode.Native);
    }
    if (args is ["--geometry-form"])
        return RunGeometryProof();
}
catch (Exception error) { Console.Error.WriteLine(error); return 1; }
Console.Error.WriteLine("Use Gubb.Proofs.Wayland --geometry-form, --frame-proof [--client-frame], or --vulkan-child.");
return 2;

static int RunGeometryProof()
{
    var sample = new GeometryFormSample();
    Console.WriteLine("Resize or maximise the window. The Label reports surface/content geometry, scale, requested pixels and host revision; the Button retains its click count.");
    UiContext context = WaylandHosting.CreateContext(VulkanHosting.CreateRendering(), new());
    UiWindow? window = null;
    Exception? failure = null;
    try
    {
        window = context.OpenWindowObserved(UiContent.Manual(sample.Root, sample.Layout), new("Gubb geometry proof", 800, 500), observation =>
            sample.Observe(new HostGeometrySnapshot(observation.Known, observation.SurfaceBounds, observation.ContentBounds,
                observation.ContentOffsetX, observation.ContentOffsetY, observation.Scale,
                observation.RequestedPixelWidth, observation.RequestedPixelHeight, observation.Revision)));
        context.Run();
    }
    catch (Exception error) { failure = error; }
    if (!context.IsRetained)
    {
        try { context.Dispose(); } catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
        if (!context.IsRetained && (window is null || window.State == UiWindowState.Closed))
            try { sample.Root.Dispose(); } catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
    }
    if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    return 0;
}
