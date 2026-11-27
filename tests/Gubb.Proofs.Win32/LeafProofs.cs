using Gubb.Hosting;
using Gubb.Hosting.Win32;
using Gubb.Hosting.Vulkan;
using Gubb.Layout;
using Gubb.Playground;
using Gubb.Platform.Win32;
using Gubb.Proofs.Shared;
using System.Runtime.ExceptionServices;

namespace Gubb.Proofs.Win32;

internal static class LeafProofs
{
    internal static int RunFrameProof(bool gdi)
    {
        UiRendering rendering = gdi ? Win32Hosting.CreateGdiRendering() : VulkanHosting.CreateRendering();
        Console.WriteLine($"Frame proof: {(gdi ? "GDI" : "Vulkan FIFO")}; click the rectangle or release Space to change colour.");
        return DirectFrameProof.Run(new Win32NativeContext(), rendering, UiNativeTargetKind.Win32, UiFrameMode.Native);
    }
    internal static int RunGeometry()
    {
        var sample = new GeometryFormSample();
        Console.WriteLine("Resize or maximise the window. The Label reports surface/content geometry, scale, requested pixels and host revision; the Button retains its click count.");
        UiContext context = Win32Hosting.CreateContext(VulkanHosting.CreateRendering(), new());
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
            try { context.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
            if (!context.IsRetained && (window is null || window.State == UiWindowState.Closed))
                try { sample.Root.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
        }
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
        return 0;
    }

    private static Exception Combine(Exception? first, Exception second) => first is null ? second : new AggregateException(first, second);
}
