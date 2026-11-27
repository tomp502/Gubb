using System.Collections.Concurrent;
using System.Diagnostics;
using Gubb.Hosting.Vulkan;
using Gubb.Playground.Shared;
using Silk.NET.Vulkan;

namespace Gubb.Proofs.Shared;

internal enum ChildVulkanStopState
{
    RetainedUnknown,
    SafeToDestroyNativeChild
}

internal readonly record struct ChildVulkanStopResult(
    ChildVulkanStopState State,
    string? Diagnostic,
    long SuccessfulPresents);

/// <summary>Dedicated presenter for an application-owned child surface.</summary>
internal sealed class ChildVulkanWorker
{
    private const int FrameIntervalMilliseconds = 16;
    private static readonly TimeSpan RetirementTimeout = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan StopWatchdogTimeout = TimeSpan.FromSeconds(5);
    private static readonly ConcurrentBag<ChildVulkanWorker> RetainedUnknownWorkers = [];

    private readonly object _gate = new();
    private readonly AutoResetEvent _changed = new(false);
    private readonly TaskCompletionSource<ChildVulkanStopResult> _completion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly string _surfaceExtension;
    private readonly Func<Vk, Instance, SurfaceKHR> _createSurface;
    private readonly string _threadName;
    private readonly bool _startImmediately;
    private uint _pixelWidth;
    private uint _pixelHeight;
    private bool _drawable;
    private bool _paused;
    private bool _quiesceRequested;
    private bool _quiesced;
    private bool _started;
    private TaskCompletionSource? _quiesceCompletion;
    private bool _stopRequested;
    private bool _watchdogExpired;
    private bool _startupCleanupRetentionFailed;
    private Timer? _watchdog;
    private AppVulkanRenderer? _renderer;
    private long _successfulPresents;

    /// <summary>Starts a dedicated presenter thread for the borrowed native surface inputs.</summary>
    internal ChildVulkanWorker(string surfaceExtension, Func<Vk, Instance, SurfaceKHR> createSurface,
        string threadName, bool startImmediately = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(surfaceExtension);
        ArgumentNullException.ThrowIfNull(createSurface);
        ArgumentException.ThrowIfNullOrWhiteSpace(threadName);
        _surfaceExtension = surfaceExtension;
        _createSurface = createSurface;
        _threadName = threadName;
        _startImmediately = startImmediately;
        if (_startImmediately)
            StartLocked();
    }

    /// <summary>Completes once with the terminal result; unknown retirement requires retaining native owners.</summary>
    internal Task<ChildVulkanStopResult> Completion => _completion.Task;

    /// <param name="committedGeometry">True only for geometry published after the owner commits it.</param>
    internal void Update(uint pixelWidth, uint pixelHeight, bool drawable, bool paused = false,
        bool committedGeometry = false)
    {
        lock (_gate)
        {
            if (_stopRequested || _completion.Task.IsCompleted)
                return;

            _pixelWidth = pixelWidth;
            _pixelHeight = pixelHeight;
            _drawable = drawable;
            _paused = paused;
            if (!_started && !_startImmediately && committedGeometry && drawable)
                StartLocked();
            if (_quiesced && drawable && committedGeometry)
            {
                _quiesced = false;
                _quiesceRequested = false;
                _quiesceCompletion = null;
            }
            _changed.Set();
        }
    }

    /// <summary>
    /// Stops admission of presents and completes at a worker-loop boundary after any current Vulkan call returns.
    /// A later drawable Update is required before presentation resumes.
    /// </summary>
    internal Task QuiesceAsync()
    {
        lock (_gate)
        {
            if (_completion.Task.IsCompleted)
                return CompletionAfterTerminal(_completion.Task);
            if (_stopRequested)
                return CompletionAfterTerminal(_completion.Task);
            if (!_started)
                return Task.CompletedTask;
            if (_quiesced)
                return Task.CompletedTask;
            if (_quiesceCompletion is null)
            {
                _quiesceCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
                _quiesceRequested = true;
                _changed.Set();
            }
            return _quiesceCompletion.Task;
        }
    }

    /// <summary>Closes update admission immediately and returns the same terminal completion task on every call.</summary>
    internal Task<ChildVulkanStopResult> StopAsync()
    {
        bool completeWithoutThread = false;
        lock (_gate)
        {
            if (_completion.Task.IsCompleted)
                return _completion.Task;
            if (!_stopRequested)
            {
                _stopRequested = true;
                if (_started)
                {
                    _watchdog = new Timer(static state => ((ChildVulkanWorker)state!).OnWatchdog(),
                        this, StopWatchdogTimeout, Timeout.InfiniteTimeSpan);
                    _changed.Set();
                }
                else
                {
                    completeWithoutThread = true;
                }
            }
        }
        if (completeWithoutThread)
            Complete(new ChildVulkanStopResult(ChildVulkanStopState.SafeToDestroyNativeChild, null, 0));
        return _completion.Task;
    }

    private void StartLocked()
    {
        if (_started || _stopRequested || _completion.Task.IsCompleted)
            return;
        _started = true;
        new Thread(Run) { IsBackground = true, Name = _threadName }.Start();
    }

    private void Run()
    {
        Console.WriteLine($"Child Vulkan worker started on managed thread {Environment.CurrentManagedThreadId} ({_threadName}).");
        string? diagnostic = null;
        bool safeToDestroy = false;
        try
        {
            _renderer = AppVulkanRenderer.Create(_surfaceExtension, _createSurface,
                requirePresentationFences: true,
                retainAfterStartupCleanupFailure: renderer =>
                {
                    _renderer = renderer;
                    _startupCleanupRetentionFailed = true;
                },
                retirementTimeout: RetirementTimeout);

            var clock = Stopwatch.StartNew();
            while (true)
            {
                (uint width, uint height, bool drawable, bool paused, bool stopping, bool quiesceRequested,
                    bool quiesced) = ReadSnapshot();
                if (stopping)
                    break;
                if (quiesceRequested && !quiesced)
                {
                    AcknowledgeQuiesce();
                    continue;
                }
                if (quiesced)
                {
                    _changed.WaitOne();
                    continue;
                }

                if (drawable && !paused && width > 0 && height > 0)
                {
                    if (_renderer.TryDraw(width, height, clock.Elapsed.TotalSeconds))
                        Interlocked.Increment(ref _successfulPresents);
                    _changed.WaitOne(FrameIntervalMilliseconds);
                }
                else
                {
                    _changed.WaitOne();
                }
            }
        }
        catch (Exception error)
        {
            diagnostic = error.ToString();
        }
        finally
        {
            FailPendingQuiesce(diagnostic);
            if (!_startupCleanupRetentionFailed && _renderer is null)
            {
                safeToDestroy = true;
            }
            else if (!_startupCleanupRetentionFailed && _renderer is { } renderer)
            {
                try
                {
                    renderer.Dispose();
                    _renderer = null;
                    safeToDestroy = true;
                }
                catch (Exception error)
                {
                    diagnostic = diagnostic is null ? error.ToString() : diagnostic + Environment.NewLine + error;
                }
            }

            long presents = Interlocked.Read(ref _successfulPresents);
            ChildVulkanStopState state = safeToDestroy
                ? ChildVulkanStopState.SafeToDestroyNativeChild
                : ChildVulkanStopState.RetainedUnknown;
            if (Complete(new ChildVulkanStopResult(state, diagnostic, presents)))
            {
                Console.WriteLine($"Child Vulkan worker retired: {state}; successful presents={presents}"
                    + (diagnostic is null ? "." : $"; {diagnostic}"));
            }
        }
    }

    private (uint Width, uint Height, bool Drawable, bool Paused, bool Stopping, bool QuiesceRequested, bool Quiesced)
        ReadSnapshot()
    {
        lock (_gate)
            return (_pixelWidth, _pixelHeight, _drawable, _paused, _stopRequested, _quiesceRequested, _quiesced);
    }

    private void AcknowledgeQuiesce()
    {
        TaskCompletionSource? completion;
        lock (_gate)
        {
            if (!_quiesceRequested || _stopRequested)
                return;
            _quiesced = true;
            completion = _quiesceCompletion;
        }
        completion?.TrySetResult();
    }

    private void FailPendingQuiesce(string? diagnostic)
    {
        TaskCompletionSource? completion;
        lock (_gate)
        {
            completion = _quiesceCompletion;
            _quiesceCompletion = null;
            _quiesceRequested = false;
        }
        if (completion is null)
            return;
        completion.TrySetException(new InvalidOperationException(
            diagnostic ?? "The child Vulkan worker stopped before acknowledging quiescence."));
    }

    private static async Task CompletionAfterTerminal(Task<ChildVulkanStopResult> completion)
    {
        ChildVulkanStopResult result = await completion.ConfigureAwait(false);
        if (result.State != ChildVulkanStopState.SafeToDestroyNativeChild)
            throw new InvalidOperationException(result.Diagnostic ?? "The child Vulkan worker is not safely retired.");
    }

    private void OnWatchdog()
    {
        long? successfulPresents = null;
        lock (_gate)
        {
            if (_completion.Task.IsCompleted)
                return;
            _watchdogExpired = true;
            RetainedUnknownWorkers.Add(this);
            long presents = Interlocked.Read(ref _successfulPresents);
            var result = new ChildVulkanStopResult(ChildVulkanStopState.RetainedUnknown,
                $"Child Vulkan stop watchdog expired after {StopWatchdogTimeout.TotalSeconds:0} seconds; the worker may still be using the child surface.",
                presents);
            _completion.TrySetResult(result);
            _quiesceCompletion?.TrySetException(new InvalidOperationException(result.Diagnostic));
            successfulPresents = presents;
        }
        Console.Error.WriteLine($"Child Vulkan worker retirement timed out; retaining worker; successful presents={successfulPresents}.");
    }

    private bool Complete(ChildVulkanStopResult result)
    {
        lock (_gate)
        {
            _watchdog?.Dispose();
            _watchdog = null;
            _changed.Dispose();
            if (_watchdogExpired)
                return false;
            if (result.State == ChildVulkanStopState.RetainedUnknown)
                RetainedUnknownWorkers.Add(this);
            return _completion.TrySetResult(result);
        }
    }
}
