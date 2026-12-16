using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Hosting.Vulkan;
using Gubb.Hosting.Wayland;
using Gubb.Proofs.Shared;
using Gubb.Shortcuts;
using Gubb.Ui;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;

namespace Gubb.Proofs.Wayland;

internal static class WaylandChildVulkanProof
{
    internal static int Run(bool showDiagnostics = false)
    {
        UiContext? context = null;
        UiRoot? root = null;
        UiWindow? window = null;
        WaylandNativeChildAttachment? attachment = null;
        ChildVulkanWorker? worker = null;
        UiFrameCapture? capture = null;
        IDisposable? closeShortcut = null;
        var completion = new TaskCompletionSource<ChildVulkanStopResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool windowClosed = false;
        bool contextMustBeRetained = false;
        int stopRequested = 0;
        int completionObserved = 0;
        int exitCode = 0;
        Exception? failure = null;

        try
        {
            var sample = new WaylandChildVulkanSample();
            root = sample.Root;
            context = WaylandHosting.CreateContext(VulkanHosting.CreateRendering(), new UiContextOptions());
            window = context.OpenWindow(UiContent.Manual(root, sample.Layout),
                new UiWindowOptions("Gubb Wayland Vulkan Child Surface", 800, 560, Frame: UiFrameMode.Native)
                { ShowDiagnostics = showDiagnostics });
            capture = window.BeginFrameCapture();
            Console.WriteLine($"Wayland child Vulkan proof started on owner thread {Environment.CurrentManagedThreadId}.");

            void RequestWorkerStop()
            {
                Interlocked.Exchange(ref stopRequested, 1);
                if (worker is { } current)
                    _ = ForwardCompletion(current.StopAsync(), completion);
                else
                    completion.TrySetResult(new(ChildVulkanStopState.SafeToDestroyNativeChild, null, 0));
            }

            void OnGeometryChanged(WaylandNativeChildGeometry geometry)
            {
                sample.ReportGeometry(geometry);
                if (worker is null && geometry.IsDrawable && Volatile.Read(ref stopRequested) == 0)
                {
                    WaylandNativeChildAttachment attached = attachment
                        ?? throw new InvalidOperationException("The Wayland child attachment has not completed initialisation.");
                    nint display = attached.Display;
                    nint surface = attached.Surface;
                    worker = new ChildVulkanWorker(KhrWaylandSurface.ExtensionName,
                        (vk, instance) => CreateSurface(vk, instance, display, surface),
                        "Gubb Wayland child Vulkan presenter", startImmediately: false);
                    _ = ForwardCompletion(worker.Completion, completion);
                }

                if (worker is { } current && Volatile.Read(ref completionObserved) == 0)
                    current.Update(checked((uint)geometry.PixelWidth), checked((uint)geometry.PixelHeight),
                        geometry.IsDrawable, sample.IsPaused, committedGeometry: true);
            }

            attachment = WaylandNativeChildAttachment.Attach(context, window, sample.ChildBounds,
                OnGeometryChanged,
                () => worker?.QuiesceAsync() ?? Task.CompletedTask,
                RequestWorkerStop);

            sample.PauseChanged += (_, _) =>
            {
                WaylandNativeChildGeometry geometry = attachment.Geometry;
                worker?.Update(checked((uint)geometry.PixelWidth), checked((uint)geometry.PixelHeight),
                    geometry.IsDrawable, sample.IsPaused);
            };

            UiPostHandle posts = window.Posts;
            _ = ObserveCompletion(completion.Task, posts, result =>
            {
                Interlocked.Exchange(ref completionObserved, 1);
                Console.WriteLine($"Child Vulkan receipt: state={result.State}; presents={result.SuccessfulPresents}; {result.Diagnostic}");
                if (result.State == ChildVulkanStopState.SafeToDestroyNativeChild)
                {
                    bool spontaneous = Volatile.Read(ref stopRequested) == 0;
                    attachment.CompleteRetirement();
                    Console.WriteLine("The Wayland child surface was destroyed after worker retirement.");
                    if (spontaneous && window.State == UiWindowState.Open) window.RequestClose();
                    if (!string.IsNullOrWhiteSpace(result.Diagnostic))
                    {
                        Console.Error.WriteLine($"Child Vulkan worker exited with a safely retired error: {result.Diagnostic}");
                        exitCode = 1;
                    }
                }
                else
                {
                    contextMustBeRetained = true;
                    attachment.RetainIfNotRetired(new InvalidOperationException(result.Diagnostic));
                }
            });

            closeShortcut = Hotkeys.Register(window, new(Hotkey.F12), window.RequestClose);
            window.Closed += (_, _) =>
            {
                windowClosed = true;
                closeShortcut?.Dispose();
                closeShortcut = null;
                if (capture is not null)
                {
                    UiFrameCaptureSummary summary = capture.Summary;
                    Console.WriteLine($"Parent draw receipt: successful={summary.SuccessfulHostDraws}; retries={summary.HostDrawRetries}; " +
                        $"renderer draws={summary.RendererMetricsDraws}; elapsed={summary.Elapsed.TotalSeconds:0.##}s.");
                }
            };

            context.Run();
        }
        catch (Exception error)
        {
            failure = error;
            Console.Error.WriteLine(error);
            if (worker is not null && attachment is not null)
            {
                try { _ = ForwardCompletion(worker.StopAsync(), completion); }
                catch (Exception stopError) { failure = new AggregateException(error, stopError); }
                attachment.RetainIfNotRetired(failure);
                contextMustBeRetained = true;
            }
            exitCode = 1;
        }
        finally
        {
            closeShortcut?.Dispose();
            if (!contextMustBeRetained)
            {
                if (attachment is not null && worker is null)
                    attachment.CompleteRetirement();
                try { context?.Dispose(); }
                catch (Exception disposeError)
                {
                    if (failure is null) Console.Error.WriteLine(disposeError);
                    else Console.Error.WriteLine(new AggregateException(failure, disposeError));
                    exitCode = 1;
                }
                if (windowClosed || window is null)
                {
                    try { root?.Dispose(); }
                    catch (Exception rootError)
                    {
                        Console.Error.WriteLine(rootError);
                        exitCode = 1;
                    }
                }
            }
        }
        return exitCode;
    }

    private static async Task ForwardCompletion(Task<ChildVulkanStopResult> source,
        TaskCompletionSource<ChildVulkanStopResult> destination)
    {
        try { destination.TrySetResult(await source.ConfigureAwait(false)); }
        catch (Exception error)
        {
            destination.TrySetResult(new(ChildVulkanStopState.RetainedUnknown, error.ToString(), 0));
        }
    }

    private static async Task ObserveCompletion(Task<ChildVulkanStopResult> completion, UiPostHandle posts,
        Action<ChildVulkanStopResult> completed)
    {
        ChildVulkanStopResult result;
        try { result = await completion.ConfigureAwait(false); }
        catch (Exception error)
        {
            result = new(ChildVulkanStopState.RetainedUnknown, error.ToString(), 0);
        }

        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (posts.TryPost(() => completed(result))) return;
            await Task.Delay(25).ConfigureAwait(false);
        }

        Console.Error.WriteLine("The UI wake failed after bounded retries; the child remains attached and forced parent close retains its native owners.");
    }

    private static unsafe SurfaceKHR CreateSurface(Vk vk, Instance instance, nint display, nint surface)
    {
        if (!vk.TryGetInstanceExtension<KhrWaylandSurface>(instance, out var extension))
            throw new InvalidOperationException("VK_KHR_wayland_surface was not loaded.");
        using (extension)
        {
            var info = new WaylandSurfaceCreateInfoKHR
            {
                SType = StructureType.WaylandSurfaceCreateInfoKhr,
                Display = (nint*)display,
                Surface = (nint*)surface
            };
            Result result = extension.CreateWaylandSurface(instance, in info, null, out SurfaceKHR vulkanSurface);
            if (result != Result.Success)
                throw new InvalidOperationException($"vkCreateWaylandSurfaceKHR failed: {result}.");
            return vulkanSurface;
        }
    }
}

internal sealed class WaylandChildVulkanSample
{
    private readonly Button _pause = new("Pause");
    private readonly Label _status = new() { Text = "Vulkan child surface idle. Use Pause to stop and resume presents." };

    internal UiRoot Root { get; } = new();
    internal bool IsPaused { get; private set; }
    internal event EventHandler? PauseChanged;

    internal WaylandChildVulkanSample()
    {
        _pause.Click += (_, _) => TogglePause();
        Root.AddChild(_pause);
        Root.AddChild(_status);
    }

    internal void TogglePause()
    {
        IsPaused = !IsPaused;
        _pause.Caption = IsPaused ? "Resume" : "Pause";
        _status.Text = IsPaused ? "Child Vulkan presentation paused." : "Child Vulkan presentation resumed.";
        PauseChanged?.Invoke(this, EventArgs.Empty);
    }

    internal IReadOnlyList<ControlPlacement> Layout(LogicalBounds viewport)
    {
        const double margin = 20;
        return
        [
            new ControlPlacement(_pause, new LogicalBounds(margin, margin, 130, 38)),
            new ControlPlacement(_status, new LogicalBounds(margin + 150, margin, Math.Max(0, viewport.Width - margin * 2 - 150), 38))
        ];
    }

    internal LogicalBounds ChildBounds(LogicalBounds viewport)
    {
        const double margin = 20;
        return new LogicalBounds(margin, 76, Math.Max(0, viewport.Width - margin * 2), Math.Max(0, viewport.Height - 96));
    }

    internal void ReportGeometry(WaylandNativeChildGeometry geometry) =>
        Console.WriteLine($"Child geometry: logical={geometry.Bounds.Width:0.#}x{geometry.Bounds.Height:0.#}; " +
            $"pixels={geometry.PixelWidth}x{geometry.PixelHeight}; scale={geometry.Scale:0.###}; drawable={geometry.IsDrawable}.");
}
