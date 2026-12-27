using Gubb.Hosting;
using Gubb.Hosting.Vulkan;
using Gubb.Hosting.Wayland;
using Gubb.Layout;
using Gubb.Playground;
using Gubb.Proofs.Shared;
using System.Runtime.ExceptionServices;

try
{
    if (args.Length == 0)
        return RunContextWakeProof();
    if (args is ["--clipboard-options-check"])
    {
        if (!OperatingSystem.IsLinux())
        {
            Console.Error.WriteLine("The clipboard options check is supported only on Linux.");
            return 2;
        }
        return RunClipboardOptionsCheck();
    }
    if (args is ["--help"] or ["-h"])
    {
        Console.WriteLine("Gubb.Proofs.Wayland [no args: UiPilot sample-startup] | --clipboard-options-check | --geometry-form | --frame-proof [--client-frame] | --vulkan-child");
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
Console.Error.WriteLine("Use Gubb.Proofs.Wayland with no arguments for the UiPilot sample-startup case, or --clipboard-options-check, --geometry-form, --frame-proof [--client-frame], or --vulkan-child.");
return 2;

static int RunContextWakeProof()
{
    var previousContext = SynchronizationContext.Current;
    var sentinelContext = new SynchronizationContext();
    SynchronizationContext.SetSynchronizationContext(sentinelContext);

    IDisposable? testing = null;
    var form = new NativeAwaitingContextForm(window =>
    {
        testing = GubbTestHost.ConnectIfRequested(window);
        if (testing is not null) return;

        Console.Error.WriteLine("The context-wake proof requires an authenticated UiPilot connection.");
        window.RequestClose();
    });
    bool sentinelRestored;

    try
    {
        GubbApplication.Run(form, Renderer.Vulkan);
        sentinelRestored = ReferenceEquals(SynchronizationContext.Current, sentinelContext);
    }
    finally
    {
        form.CancelWakeTimeout();
        testing?.Dispose();
        SynchronizationContext.SetSynchronizationContext(previousContext);
    }

    if (testing is null)
    {
        Console.Error.WriteLine("The context-wake proof did not connect to UiPilot after successful completion.");
        return 1;
    }
    if (!form.Completion.IsCompletedSuccessfully)
    {
        Console.Error.WriteLine("The context-wake proof did not complete successfully.");
        return 1;
    }
    if (!sentinelRestored)
    {
        Console.Error.WriteLine("The context-wake proof did not restore its caller's synchronization context.");
        return 1;
    }
    if (form.WakeTimedOut || form.CallbackCount != 20 || !form.CallbacksRanOnOwnerThread || !form.AwaitResumedOnOwnerThread ||
        form.ResultText != "complete")
    {
        Console.Error.WriteLine($"The context-wake proof returned incomplete UI state: callbacks={form.CallbackCount}, " +
            $"callbacksOnOwner={form.CallbacksRanOnOwnerThread}, awaitOnOwner={form.AwaitResumedOnOwnerThread}, " +
            $"label={form.ResultText ?? "<null>"}.");
        return 1;
    }

    Console.WriteLine("PASS native context wake: 20 callbacks, owner-thread continuation, completed label, caller context restoration, and UiPilot connection.");
    return 0;
}

static int RunClipboardOptionsCheck()
{
    (string Name, UiContextOptions Options, string Parameter)[] cases =
    [
        ("clipboard maximum zero", new UiContextOptions { WaylandClipboardMaximumBytes = 0 }, "WaylandClipboardMaximumBytes"),
        ("clipboard maximum negative", new UiContextOptions { WaylandClipboardMaximumBytes = -1 }, "WaylandClipboardMaximumBytes"),
        ("clipboard maximum above array limit", new UiContextOptions { WaylandClipboardMaximumBytes = System.Array.MaxLength + 1L }, "WaylandClipboardMaximumBytes"),
        ("clipboard maximum beyond int range", new UiContextOptions { WaylandClipboardMaximumBytes = long.MaxValue }, "WaylandClipboardMaximumBytes"),
        ("clipboard timeout zero", new UiContextOptions { WaylandClipboardReadTimeout = TimeSpan.Zero }, "WaylandClipboardReadTimeout"),
        ("clipboard timeout negative", new UiContextOptions { WaylandClipboardReadTimeout = TimeSpan.FromTicks(-1) }, "WaylandClipboardReadTimeout")
    ];

    foreach ((string name, UiContextOptions options, string parameter) in cases)
    {
        try
        {
            using UiContext context = WaylandHosting.CreateContext(VulkanHosting.CreateRendering(), options);
            throw new InvalidOperationException($"The {name} value was accepted unexpectedly.");
        }
        catch (ArgumentOutOfRangeException error) when (error.ParamName == parameter)
        {
            Console.WriteLine($"PASS {name}: {error.ParamName}");
        }
    }

    Console.WriteLine("Clipboard options check passed: 6/6.");
    return 0;
}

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
