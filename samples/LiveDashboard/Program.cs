using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using Gubb.Hosting;
using Gubb.Hosting.Vulkan;
#if WINDOWS
using Gubb.Hosting.Win32;
#else
using Gubb.Hosting.Wayland;
#endif
using Gubb.Ui;

namespace Gubb.LiveDashboard;

internal static class Program
{
    private const int MaxOutstandingUpdates = 64;
    private const int MaxLatencySamples = 16_384;
    private const int MaxScheduleSlipSamples = 16_384;
    private const int MaxInboxItemsPerWake = 16;
    private const int MaxInboxWakeFailures = 8;
    private static readonly TimeSpan MaxInboxWorkPerWake = TimeSpan.FromMilliseconds(4);

    [STAThread]
    private static int Main(string[] args)
    {
#if WINDOWS
        if (!TryGetRenderer(args, out Renderer renderer, out string rendererName))
        {
            Console.Error.WriteLine("Usage: Gubb.LiveDashboard [--renderer gdi|d3d11|d3d12|opengl|software|vulkan]");
            return 2;
        }
#else
        if (!TryGetRenderer(args, out bool useGdi))
        {
            Console.Error.WriteLine("Usage: Gubb.LiveDashboard [--renderer gdi|vulkan]");
            return 2;
        }
        if (useGdi)
        {
            Console.Error.WriteLine("The GDI renderer is available only on Windows.");
            return 2;
        }
        string rendererName = "Wayland Vulkan";
#endif
        DashboardView? view = null;
        PriceFlashes? flashes = null;
        QuietPriceFeed? quiet = null;
        UiContext? context = null;
        RunSession? session = null;
        BenchmarkPanelView? panel = null;
        BenchmarkPanelView? failedPanel = null;
        UiWindow? panelWindow = null;
        TimingMonitorController? timingMonitor = null;
        string latestReceipt = "No benchmark receipt yet.";
        string mainStatus = "Ready · quiet feed active";
        string runStatus = "No benchmark run yet.";
        DashboardCase draftScenario = DashboardCase.Burst;
        BenchmarkUpdateMode draftUpdateMode = BenchmarkUpdateMode.PostPerUpdate;
        bool draftMotion = true;
        bool draftFlashes = false;
        int exitCode = 0;
        bool contextDisposed = true;
        bool scriptedBenchmarkEnabled = string.Equals(Environment.GetEnvironmentVariable("GUBB_BENCHMARK_SCRIPTED"), "1", StringComparison.Ordinal);
        bool benchmarkTraceEnabled = string.Equals(Environment.GetEnvironmentVariable("GUBB_BENCHMARK_TRACE"), "1", StringComparison.Ordinal);
        bool showTimingMonitorControls = string.Equals(Environment.GetEnvironmentVariable("GUBB_TIMING_MONITOR"), "1", StringComparison.Ordinal);
        bool showTimingDiagnostics = showTimingMonitorControls || string.Equals(Environment.GetEnvironmentVariable("GUBB_WINDOW_TIMING"), "1", StringComparison.Ordinal);

        try
        {
            view = new DashboardView(showTimingMonitorControls);
            view.SetRows(PriceSimulation.CreateRows(24));
#if WINDOWS
            context = Win32Hosting.CreateContext(GubbApplication.CreateRendering(renderer), new UiContextOptions());
#else
            context = WaylandHosting.CreateContext(VulkanHosting.CreateRendering(), new UiContextOptions());
#endif
            UiWindow window = context.OpenWindow(UiContent.Automatic(view.Root),
                new UiWindowOptions($"Live dashboard · {ShortBuildId()}", 960, 600, Frame: UiFrameMode.GubbDrawn)
                { ShowTimingDiagnostics = showTimingDiagnostics });
            using var testing = GubbTestHost.ConnectIfRequested(window);
            UiPostHandle posts = window.Posts;
            if (showTimingMonitorControls)
            {
                UiTimingReadHandle timingReadHandle = window.GetTimingReadHandle();
                timingMonitor = new TimingMonitorController(timingReadHandle, testing);
            }
            var priceFlashes = new PriceFlashes(view, posts);
            flashes = priceFlashes;
            var quietFeed = new QuietPriceFeed(view, posts, priceFlashes);
            quiet = quietFeed;
            view.SetMotionEnabled(false);
            priceFlashes.Reset(24);
            view.SetStatus(mainStatus);
            quietFeed.Resume();
            void RefreshPanel()
            {
                if (panel is null || panelWindow is null) return;
                panel.SetRunning(session is { IsRunning: true }, session is { IsRunning: true } ? mainStatus : runStatus);
                panel.SetSummary(latestReceipt);
            }
            void OpenPanel()
            {
                if (panelWindow is not null) return;
                var nextPanel = new BenchmarkPanelView(draftScenario, draftMotion, draftFlashes, draftUpdateMode);
                panel = nextPanel;
                nextPanel.SetRunning(session is { IsRunning: true }, session is { IsRunning: true } ? mainStatus : runStatus);
                nextPanel.SetSummary(latestReceipt);
                UiWindow nextWindow;
                try
                {
                    nextWindow = context.OpenWindow(UiContent.Automatic(nextPanel.Root),
                        new UiWindowOptions($"Benchmark · {ShortBuildId()}", 540, 440, Owner: window, Frame: UiFrameMode.GubbDrawn));
                }
                catch
                {
                    panel = null;
                    // OpenWindow may retain a root after a native cleanup failure.
                    failedPanel = nextPanel;
                    throw;
                }
                panelWindow = nextWindow;
                void PanelClosed(object? sender, EventArgs e)
                {
                    draftScenario = nextPanel.Scenario;
                    draftUpdateMode = nextPanel.UpdateMode;
                    draftMotion = nextPanel.MotionEnabled;
                    draftFlashes = nextPanel.FlashesEnabled;
                    nextWindow.Closed -= PanelClosed;
                    if (ReferenceEquals(panelWindow, nextWindow))
                    {
                        panelWindow = null;
                        panel = null;
                        view.SetBenchmarkPanelOpen(false);
                    }
                    nextPanel.StartRequested -= StartFromPanel;
                    nextPanel.Dispose();
                }
                nextWindow.Closed += PanelClosed;
                view.SetBenchmarkPanelOpen(true);
                void StartFromPanel(DashboardCase scenario, bool motionEnabled, bool flashesEnabled, BenchmarkUpdateMode updateMode)
                {
                    draftScenario = scenario;
                    draftUpdateMode = updateMode;
                    draftMotion = motionEnabled;
                    draftFlashes = flashesEnabled;
                    StartRun(scenario, motionEnabled, flashesEnabled, updateMode);
                }
                nextPanel.StartRequested += StartFromPanel;
                RefreshPanel();
            }
            void StartRun(DashboardCase scenario, bool motionEnabled, bool flashesEnabled, BenchmarkUpdateMode updateMode)
            {
                if (session is { IsRunning: true }) return;
                quietFeed.Pause();
                session?.JoinAndDispose();
                view.SetMotionEnabled(motionEnabled);
                priceFlashes.SetEnabled(flashesEnabled);
                int rowCount = PriceSimulation.RowCount(scenario);
                int requestedRate = PriceSimulation.RequestedRate(scenario);
                priceFlashes.Reset(rowCount);
                view.SetRows(PriceSimulation.CreateRows(rowCount));
                mainStatus = $"Running {rowCount} × 3 cells at {(scenario == DashboardCase.Burst ? $"{requestedRate}/s + burst" : $"{requestedRate}/s")} for 30 seconds";
                runStatus = mainStatus;
                var next = new RunSession(scenario, updateMode, motionEnabled, flashesEnabled,
                    scriptedBenchmarkEnabled: scriptedBenchmarkEnabled,
                    benchmarkTraceEnabled: benchmarkTraceEnabled,
                    windowTimingEnabled: showTimingDiagnostics,
                    timingMonitorEnabled: showTimingMonitorControls,
                    view, posts, priceFlashes,
                    window, rendererName, (status, receipt) =>
                {
                    runStatus = status;
                    mainStatus = "Ready · quiet feed active";
                    latestReceipt = receipt;
                    view.SetMotionEnabled(false);
                    priceFlashes.SetEnabled(true);
                    priceFlashes.Reset(24);
                    view.SetRows(PriceSimulation.CreateRows(24));
                    quietFeed.ResetPrices();
                    view.SetStatus(mainStatus);
                    quietFeed.Resume();
                    RefreshPanel();
                });
                session = next;
                view.SetStatus(mainStatus);
                RefreshPanel();
                next.Start();
            }
            view.BenchmarkRequested += OpenPanel;
            if (showTimingMonitorControls)
            {
                view.TimingMonitorRequested += () => timingMonitor?.Toggle();
                view.SourcePauseRequested += () =>
                {
                    if (session is { IsRunning: true } || window.State != UiWindowState.Open) return;
                    mainStatus = "Debug pause · source UI blocked for 2.5 seconds";
                    view.SetStatus(mainStatus);
                    Thread.Sleep(TimeSpan.FromMilliseconds(2500));
                    if (window.State == UiWindowState.Open)
                    {
                        mainStatus = "Ready · quiet feed active";
                        view.SetStatus(mainStatus);
                    }
                };
            }
            window.Closing += (_, _) =>
            {
                timingMonitor?.Stop();
                quietFeed.Dispose();
                priceFlashes.Stop();
                session?.Cancel();
            };
            if (scriptedBenchmarkEnabled)
            {
                Console.WriteLine("Scripted benchmark ready");
                try
                {
                    _ = Task.Run(() =>
                    {
                        string? command;
                        try { command = Console.ReadLine(); }
                        catch { return; }
                        if (!string.Equals(command, "start", StringComparison.Ordinal)) return;
                        try
                        {
                            posts.TryPost(() =>
                            {
                                if (window.State != UiWindowState.Open) return;
                                StartRun(DashboardCase.Rate96, true, false, BenchmarkUpdateMode.PostPerUpdate);
                            });
                        }
                        catch { }
                    });
                }
                catch { }
            }
            context.Run();

            session?.Join();
            if (session is not null)
            {
                latestReceipt = session.CreateCloseReceipt(Environment.MachineName);
                Console.WriteLine(session.CreateCloseOutputReceipt(latestReceipt));
                if (session.Fault is { } fault)
                {
                    Console.Error.WriteLine(fault);
                    exitCode = 1;
                }
            }
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            exitCode = 1;
        }
        finally
        {
            timingMonitor?.Stop();
            try { flashes?.Dispose(); }
            catch (Exception error) { Console.Error.WriteLine(error); exitCode = 1; }
            session?.Cancel();
            session?.JoinAndDispose();
            try { quiet?.Dispose(); }
            catch (Exception error) { Console.Error.WriteLine(error); exitCode = 1; }
            if (context is not null)
            {
                contextDisposed = false;
                try { context.Dispose(); contextDisposed = true; }
                catch (Exception error) { Console.Error.WriteLine(error); exitCode = 1; }
            }
            if (contextDisposed)
            {
                try { view?.Dispose(); }
                catch (Exception error) { Console.Error.WriteLine(error); exitCode = 1; }
            }
            timingMonitor?.JoinAtShutdown();
            GC.KeepAlive(failedPanel);
        }

        return exitCode;
    }

    private static string ShortBuildId()
    {
        string full = typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unavailable";
        int metadata = full.IndexOf('+');
        string id = metadata >= 0 ? full[(metadata + 1)..] : full;
        return id.Length > 8 ? id[..8] : id;
    }

#if WINDOWS
    private static bool TryGetRenderer(string[] args, out Renderer renderer, out string rendererName)
    {
        (Renderer Renderer, string Name)? selection = args switch
        {
            [] or ["--renderer", "vulkan"] => (Renderer.Vulkan, "Win32 Vulkan"),
            ["--renderer", "gdi"] => (Renderer.Gdi, "Win32 GDI"),
            ["--renderer", "d3d11"] => (Renderer.Direct3D11, "Win32 Direct3D11"),
            ["--renderer", "d3d12"] => (Renderer.Direct3D12, "Win32 Direct3D12"),
            ["--renderer", "opengl"] => (Renderer.OpenGL, "Win32 OpenGL"),
            ["--renderer", "software"] => (Renderer.Software, "Win32 software"),
            _ => null
        };

        if (selection is not { } selected)
        {
            renderer = default;
            rendererName = string.Empty;
            return false;
        }

        renderer = selected.Renderer;
        rendererName = selected.Name;
        return true;
    }
#else
    private static bool TryGetRenderer(string[] args, out bool useGdi)
    {
        useGdi = false;
        if (args.Length == 0) return true;
        if (args is ["--renderer", "gdi"]) { useGdi = true; return true; }
        return args is ["--renderer", "vulkan"];
    }
#endif

    private sealed class RunSession(DashboardCase scenario, BenchmarkUpdateMode mode, bool motionEnabled, bool flashesEnabled,
        bool scriptedBenchmarkEnabled, bool benchmarkTraceEnabled, bool windowTimingEnabled, bool timingMonitorEnabled,
        DashboardView view, UiPostHandle posts, PriceFlashes flashes, UiWindow window, string renderer,
        Action<string, string> completed)
    {
        private readonly CancellationTokenSource _cancellation = new();
        private readonly ManualResetEvent _producerStop = new(false);
        private readonly AutoResetEvent _progress = new(false);
        private readonly List<double> _latencies = new(MaxLatencySamples);
        private readonly List<double> _scheduleSlips = new(MaxScheduleSlipSamples);
        private readonly object _sampleGate = new();
        private readonly object _admissionGate = new();
        private readonly object _inboxWakeGate = new();
        private readonly AdmittedPriceUpdate[] _admissions = new AdmittedPriceUpdate[MaxOutstandingUpdates];
        private readonly Queue<AdmittedPriceUpdate> _inbox = new(MaxOutstandingUpdates);
        private int _admissionHead;
        private int _admissionCount;
        private readonly string _runId = Guid.NewGuid().ToString("N")[..8];
        private int _latencyOmitted;
        private readonly bool _motionEnabledAtStart = motionEnabled;
        private readonly bool _flashesEnabledAtStart = flashesEnabled;
        private readonly WindowGeometry? _startingGeometry = window.Geometry;
        private readonly int[] _priceHistory = Enumerable.Range(0, PriceSimulation.RowCount(scenario) * PriceSimulation.PriceColumns)
            .Select(cell => PriceSimulation.InitialCents(cell / PriceSimulation.PriceColumns, cell % PriceSimulation.PriceColumns)).ToArray();
        private Thread? _producer;
        private int _peakInboxDepth;
        private int _inboxWakeOutstanding;
        private int _inboxWakePosts;
        private int _inboxWakeRejected;
        private int _inboxWakeFailureStreak;
        private int _inboxAbandoned;
        private Exception? _inboxWakeError;
        private int _inboxDrainSlices;
        private int _inboxDrainedItems;
        private long _inboxDrainWorkTicks;
        private long _inboxDrainMaximumTicks;
        private long _nextAdmissionId;
        private long _capTimestamp;
        private int _capDepth;
        private long _oldestAdmissionAtCap;
        private int _generated;
        private int _accepted;
        private int _applied;
        private int _hostRejected;
        private int _appCapStops;
        private int _scheduled;
        private int _peakOutstanding;
        private int _scheduleSlipOmitted;
        private double _maximumScheduleSlip;
        private int _summaryPublished;
        private int _disposed;
        private int _runReason;
        private string? _completedSummary;
        private long _startedAt;
        private long _producerFinishedAt;
        private long _queueDrainFinishedAt;
        private int _queueDrainState;
        private bool _resizeObserved;
        private bool _observingGeometry;
        private Exception? _fault;
        private UiFrameCapture? _frameCapture;
        private BenchmarkWorkTrace? _workTrace;

        internal bool IsRunning => Volatile.Read(ref _summaryPublished) != 1;
        internal Exception? Fault => Volatile.Read(ref _fault);

        internal void Start()
        {
            if (benchmarkTraceEnabled)
                _workTrace = new BenchmarkWorkTrace(window);
            _frameCapture = window.BeginFrameCapture();
            window.GeometryChanged += OnGeometryChanged;
            _observingGeometry = true;
            _startedAt = Stopwatch.GetTimestamp();
            _producer = new Thread(Produce) { IsBackground = true, Name = "Live dashboard price feed" };
            if (scriptedBenchmarkEnabled)
                Console.WriteLine(FormattableString.Invariant($"Scripted benchmark start {_runId} {_startedAt}"));
            _producer.Start();
        }

        internal void Cancel()
        {
            StopGeometryObservation();
            if (Volatile.Read(ref _summaryPublished) == 0)
            {
                int reason = Volatile.Read(ref _runReason);
                if (reason == (int)StopReason.None)
                    Interlocked.CompareExchange(ref _runReason, (int)StopReason.EarlyClose, (int)StopReason.None);
                else if (reason == (int)StopReason.Completed)
                    Interlocked.CompareExchange(ref _runReason, (int)StopReason.EarlyClose, (int)StopReason.Completed);
                _cancellation.Cancel();
            }
            _producerStop.Set();
            _progress.Set();
        }

        internal void Join() => _producer?.Join();

        internal void JoinAndDispose()
        {
            Join();
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _cancellation.Dispose();
                _producerStop.Dispose();
                _progress.Dispose();
            }
            PrintWorkTraceOnce();
        }

        private void Produce()
        {
            try
            {
                IReadOnlyList<PriceArrival> schedule = PriceSimulation.CreateSchedule(scenario);
                Volatile.Write(ref _scheduled, schedule.Count);
                bool scheduleCompleted = true;
                foreach (PriceArrival arrival in schedule)
                {
                    if (_cancellation.IsCancellationRequested || _producerStop.WaitOne(0)) { scheduleCompleted = false; break; }
                    TimeSpan wait = PriceSimulation.WaitUntil(_startedAt, arrival.Due);
                    if (wait > TimeSpan.Zero && _producerStop.WaitOne(wait))
                    {
                        if (_cancellation.IsCancellationRequested)
                            SetStopReason(StopReason.EarlyClose);
                        scheduleCompleted = false;
                        break;
                    }
                    if (_cancellation.IsCancellationRequested || Volatile.Read(ref _runReason) != (int)StopReason.None)
                    { scheduleCompleted = false; break; }

                    long arrivalTimestamp = Stopwatch.GetTimestamp();
                    Interlocked.Increment(ref _generated);
                    RecordScheduleSlip(arrival, arrivalTimestamp);
                    var candidate = new AdmittedPriceUpdate(
                        Interlocked.Increment(ref _nextAdmissionId), arrival.Row, arrival.Column, arrival.Cents,
                        arrivalTimestamp);
                    if (!TryAdmit(candidate, out AdmittedPriceUpdate update))
                    {
                        Interlocked.Increment(ref _appCapStops);
                        StopProduction(StopReason.AppCap);
                        scheduleCompleted = false;
                        break;
                    }

                    // Compare one UI post per update with one post to drain a batch from the inbox.
                    if (mode == BenchmarkUpdateMode.PostPerUpdate)
                    {
                        if (!posts.TryPost(() => Apply(update)))
                        {
                            RollbackAdmission(update);
                            Interlocked.Increment(ref _hostRejected);
                            StopProduction(StopReason.HostRejected);
                            scheduleCompleted = false;
                            break;
                        }
                    }
                    else if (!TryQueueInboxWake())
                    {
                        scheduleCompleted = false;
                        break;
                    }
                }
                if (scheduleCompleted && !_cancellation.IsCancellationRequested && Volatile.Read(ref _runReason) == (int)StopReason.None)
                {
                    TimeSpan remaining = PriceSimulation.Duration - Stopwatch.GetElapsedTime(_startedAt);
                    if (remaining > TimeSpan.Zero && _producerStop.WaitOne(remaining) && _cancellation.IsCancellationRequested)
                        SetStopReason(StopReason.EarlyClose);
                }
            }
            catch (Exception error)
            {
                RecordFault(error);
                Interlocked.CompareExchange(ref _runReason, (int)StopReason.Fault, (int)StopReason.None);
            }
            finally
            {
                if (Volatile.Read(ref _runReason) == (int)StopReason.None)
                    Interlocked.CompareExchange(ref _runReason, (int)StopReason.Completed, (int)StopReason.None);
                Volatile.Write(ref _producerFinishedAt, Stopwatch.GetTimestamp());
                if (mode == BenchmarkUpdateMode.BoundedInbox)
                {
                    WaitForInboxDrainAndPublish();
                }
                else
                {
                    while (!_cancellation.IsCancellationRequested)
                    {
                        if (posts.TryPost(PublishAfterAcceptedQueue)) break;
                        _progress.WaitOne(TimeSpan.FromMilliseconds(100));
                    }
                }
            }
        }

        private bool TryAdmit(AdmittedPriceUpdate candidate, out AdmittedPriceUpdate update)
        {
            lock (_admissionGate)
            {
                if (_admissionCount >= MaxOutstandingUpdates)
                {
                    long capTimestamp = Stopwatch.GetTimestamp();
                    Volatile.Write(ref _capTimestamp, capTimestamp);
                    _capDepth = _admissionCount;
                    _oldestAdmissionAtCap = _admissionCount == 0 ? capTimestamp : _admissions[_admissionHead].ArrivalTimestamp;
                    _workTrace?.RecordCap(capTimestamp, _capDepth, _oldestAdmissionAtCap);
                    update = default;
                    return false;
                }

                update = candidate;
                int tail = (_admissionHead + _admissionCount) % MaxOutstandingUpdates;
                _admissions[tail] = update;
                _admissionCount++;
                if (mode == BenchmarkUpdateMode.BoundedInbox)
                {
                    _inbox.Enqueue(update);
                    if (_inbox.Count > _peakInboxDepth) _peakInboxDepth = _inbox.Count;
                }
                Interlocked.Increment(ref _accepted);
                UpdatePeakOutstanding(_admissionCount);
                return true;
            }
        }

        private void RollbackAdmission(AdmittedPriceUpdate update)
        {
            lock (_admissionGate)
            {
                int tail = (_admissionHead + _admissionCount - 1 + MaxOutstandingUpdates) % MaxOutstandingUpdates;
                if (_admissionCount != 0 && _admissions[tail].Id == update.Id)
                {
                    _admissions[tail] = default;
                    _admissionCount--;
                }
                Interlocked.Decrement(ref _accepted);
            }
            _progress.Set();
        }

        private bool TryQueueInboxWake()
        {
            lock (_inboxWakeGate) return TryQueueInboxWakeLocked();
        }

        private bool TryQueueInboxWakeLocked()
        {
            if (mode != BenchmarkUpdateMode.BoundedInbox || _cancellation.IsCancellationRequested) return false;
            lock (_admissionGate)
            {
                if (_inbox.Count == 0) return true;
            }
            if (Volatile.Read(ref _inboxWakeOutstanding) != 0) return true;
            Volatile.Write(ref _inboxWakeOutstanding, 1);
            bool posted;
            try { posted = posts.TryPost(DrainInboxSlice); }
            catch (Exception error)
            {
                Interlocked.CompareExchange(ref _inboxWakeError, error, null);
                posted = false;
            }
            if (posted)
            {
                Volatile.Write(ref _inboxWakeFailureStreak, 0);
                Interlocked.Increment(ref _inboxWakePosts);
                return true;
            }

            Volatile.Write(ref _inboxWakeOutstanding, 0);
            Interlocked.Increment(ref _inboxWakeRejected);
            if (Interlocked.Increment(ref _inboxWakeFailureStreak) >= MaxInboxWakeFailures)
                AbandonQueuedInbox();
            StopProduction(StopReason.HostRejected);
            return false;
        }

        private void AbandonQueuedInbox()
        {
            int abandoned = 0;
            lock (_admissionGate)
            {
                abandoned = _inbox.Count;
                _inbox.Clear();
                Array.Clear(_admissions, 0, _admissions.Length);
                _admissionHead = 0;
                _admissionCount = 0;
            }
            if (abandoned != 0) Interlocked.Add(ref _inboxAbandoned, abandoned);
            _progress.Set();
        }

        private void StopProduction(StopReason reason)
        {
            SetStopReason(reason);
            _producerStop.Set();
        }

        private void SetStopReason(StopReason reason)
        {
            while (true)
            {
                int current = Volatile.Read(ref _runReason);
                if (current != (int)StopReason.None && current != (int)StopReason.Completed) return;
                if (Interlocked.CompareExchange(ref _runReason, (int)reason, current) == current) return;
            }
        }

        private void WaitForInboxDrainAndPublish()
        {
            while (!_cancellation.IsCancellationRequested)
            {
                bool inboxPending;
                bool allAdmissionsDrained;
                lock (_admissionGate)
                {
                    inboxPending = _inbox.Count != 0;
                    allAdmissionsDrained = _admissionCount == 0;
                }

                if (inboxPending) TryQueueInboxWake();
                if (allAdmissionsDrained && !inboxPending && Volatile.Read(ref _inboxWakeOutstanding) == 0 &&
                    posts.TryPost(PublishAfterAcceptedQueue)) return;
                _progress.WaitOne(TimeSpan.FromMilliseconds(100));
            }
        }

        private void UpdatePeakOutstanding(int reserved)
        {
            int peak = Volatile.Read(ref _peakOutstanding);
            while (reserved > peak)
            {
                int previous = Interlocked.CompareExchange(ref _peakOutstanding, reserved, peak);
                if (previous == peak) return;
                peak = previous;
            }
        }

        private void RecordScheduleSlip(PriceArrival arrival, long actualTimestamp)
        {
            double slip = Math.Max(0, (Stopwatch.GetElapsedTime(_startedAt, actualTimestamp) - arrival.Due).TotalMilliseconds);
            lock (_sampleGate)
            {
                if (slip > _maximumScheduleSlip) _maximumScheduleSlip = slip;
                if (_scheduleSlips.Count < MaxScheduleSlipSamples) _scheduleSlips.Add(slip);
                else _scheduleSlipOmitted++;
            }
        }

        private void DrainInboxSlice()
        {
            long startedAt = Stopwatch.GetTimestamp();
            int dequeued = 0;
            try
            {
                // Check both limits between updates so one wake does not monopolise the UI thread.
                // If the inbox still has work, queue another wake and return to the event loop.
                while (dequeued < MaxInboxItemsPerWake && !_cancellation.IsCancellationRequested)
                {
                    if (dequeued != 0 && Stopwatch.GetElapsedTime(startedAt) >= MaxInboxWorkPerWake) break;
                    AdmittedPriceUpdate update;
                    lock (_admissionGate)
                    {
                        if (_inbox.Count == 0) break;
                        update = _inbox.Dequeue();
                    }
                    Apply(update);
                    dequeued++;
                }
            }
            finally
            {
                long durationTicks = Stopwatch.GetTimestamp() - startedAt;
                Interlocked.Increment(ref _inboxDrainSlices);
                Interlocked.Add(ref _inboxDrainedItems, dequeued);
                Interlocked.Add(ref _inboxDrainWorkTicks, durationTicks);
                UpdateMaximum(ref _inboxDrainMaximumTicks, durationTicks);
                lock (_inboxWakeGate)
                {
                    Volatile.Write(ref _inboxWakeOutstanding, 0);
                    if (!_cancellation.IsCancellationRequested) TryQueueInboxWakeLocked();
                }
                _progress.Set();
            }
        }

        private void Apply(AdmittedPriceUpdate update)
        {
            try
            {
                int cell = update.Row * PriceSimulation.PriceColumns + update.Column;
                int oldCents = _priceHistory[cell];
                _priceHistory[cell] = update.Cents;
                view.SetPrice(update.Row, update.Column, PriceSimulation.FormatPrice(update.Cents));
                flashes.PriceChanged(update.Row, update.Column, oldCents, update.Cents);
                double latency = Stopwatch.GetElapsedTime(update.ArrivalTimestamp).TotalMilliseconds;
                Interlocked.Increment(ref _applied);
                lock (_sampleGate)
                {
                    if (_latencies.Count < MaxLatencySamples) _latencies.Add(latency);
                    else _latencyOmitted++;
                }
            }
            catch (Exception error)
            {
                RecordFault(error);
                Interlocked.CompareExchange(ref _runReason, (int)StopReason.Fault, (int)StopReason.None);
            }
            finally
            {
                ReleaseAdmission(update);
            }
        }

        private void ReleaseAdmission(AdmittedPriceUpdate update)
        {
            bool missing;
            lock (_admissionGate)
            {
                missing = _admissionCount == 0 || _admissions[_admissionHead].Id != update.Id;
                if (!missing)
                {
                    _admissions[_admissionHead] = default;
                    _admissionHead = (_admissionHead + 1) % MaxOutstandingUpdates;
                    _admissionCount--;
                }
            }
            if (missing) RecordFault(new InvalidOperationException("An applied price update was absent from the outstanding admission ledger."));
            _progress.Set();
        }

        private static void UpdateMaximum(ref long maximum, long candidate)
        {
            long previous = Volatile.Read(ref maximum);
            while (candidate > previous)
            {
                long observed = Interlocked.CompareExchange(ref maximum, candidate, previous);
                if (observed == previous) return;
                previous = observed;
            }
        }

        private void RecordFault(Exception error)
        {
            Interlocked.CompareExchange(ref _fault, error, null);
            Interlocked.Exchange(ref _runReason, (int)StopReason.Fault);
            _producerStop.Set();
            _progress.Set();
        }

        private readonly record struct AdmittedPriceUpdate(
            long Id, int Row, int Column, int Cents, long ArrivalTimestamp);

        private void OnGeometryChanged(object? sender, EventArgs e)
        {
            WindowGeometry? geometry = window.Geometry;
            if (_startingGeometry is null || geometry is null ||
                geometry.ContentBounds != _startingGeometry.ContentBounds || geometry.Scale != _startingGeometry.Scale)
                _resizeObserved = true;
        }

        private void StopGeometryObservation()
        {
            if (!_observingGeometry) return;
            window.GeometryChanged -= OnGeometryChanged;
            _observingGeometry = false;
        }

        private void PublishAfterAcceptedQueue()
        {
            if (Interlocked.CompareExchange(ref _summaryPublished, -2, 0) != 0) return;
            StopGeometryObservation();
            long drainedAt = Stopwatch.GetTimestamp();
            long producerFinishedAt = Volatile.Read(ref _producerFinishedAt);
            if (producerFinishedAt != 0) Volatile.Write(ref _queueDrainFinishedAt, drainedAt);
            bool allAdmissionsDrained;
            bool inboxDrained;
            lock (_admissionGate)
            {
                allAdmissionsDrained = _admissionCount == 0;
                inboxDrained = _inbox.Count == 0;
            }
            bool queueDrained = Applied == Accepted && allAdmissionsDrained &&
                (mode != BenchmarkUpdateMode.BoundedInbox || inboxDrained && Volatile.Read(ref _inboxWakeOutstanding) == 0);
            Volatile.Write(ref _queueDrainState, queueDrained ? 1 : 2);
            UiFrameCaptureSummary? frameSummary = _frameCapture?.Stop();
            string summary = CreateSummary(Environment.MachineName, frameSummary);
            _completedSummary = summary;
            string status = $"{ReasonText()} · generated {Generated}, accepted {Accepted}, applied {Applied}, update-post rejects {HostRejected}, inbox-wake rejects {Volatile.Read(ref _inboxWakeRejected)}, app-cap stops {AppCapStops}";
            view.SetStatus(status);
            Console.WriteLine(summary);
            PrintWorkTraceOnce();
            Volatile.Write(ref _summaryPublished, 1);
            completed(status, summary);
        }

        private string CreateSummary(string machine, UiFrameCaptureSummary? frameSummary = null)
        {
            double[] samples;
            lock (_sampleGate) samples = _latencies.ToArray();
            Array.Sort(samples);
            double median = Median(samples);
            double p95 = Percentile(samples, 0.95);
            double max = samples.Length == 0 ? 0 : samples[^1];
            int latencyOmitted;
            string frames = FrameSummaryText(frameSummary ?? _frameCapture?.Summary);
            double[] slips;
            double maximumSlip;
            int omittedSlips;
            lock (_sampleGate)
            {
                latencyOmitted = _latencyOmitted;
                slips = _scheduleSlips.ToArray();
                maximumSlip = _maximumScheduleSlip;
                omittedSlips = _scheduleSlipOmitted;
            }
            Array.Sort(slips);
            double? slipP95 = slips.Length == 0 ? null : Percentile(slips, 0.95);
            double? slipMaximum = slips.Length == 0 && omittedSlips == 0 ? null : maximumSlip;
            long producerFinishedAt = Volatile.Read(ref _producerFinishedAt);
            TimeSpan producerElapsed = ProducerFeedElapsed(producerFinishedAt);
            double actualRate = producerElapsed.TotalSeconds > 0 ? Generated / producerElapsed.TotalSeconds : 0;
            string queueDrain = QueueDrainText();
            string motionUse = _motionEnabledAtStart ? "on" : "off";
            string flashUse = _flashesEnabledAtStart ? "on" : "off";
            string startingGeometry = _startingGeometry is { } geometry
                ? string.Create(CultureInfo.InvariantCulture,
                    $"{geometry.ContentBounds.Width:F0}×{geometry.ContentBounds.Height:F0} logical px at {geometry.Scale:F2}×")
                : "unavailable";
            string buildId = typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unavailable";
            long capTimestamp = Volatile.Read(ref _capTimestamp);
            string capTime = capTimestamp == 0
                ? "not reached"
                : string.Create(CultureInfo.InvariantCulture,
                    $"Stopwatch timestamp {capTimestamp} · run +{Stopwatch.GetElapsedTime(_startedAt, capTimestamp).TotalMilliseconds:F2} ms");
            string capDepth = capTimestamp == 0 ? "unavailable" : $"{_capDepth}/{MaxOutstandingUpdates} logical updates";
            string oldestAge = capTimestamp == 0
                ? "unavailable"
                : string.Create(CultureInfo.InvariantCulture,
                    $"{Stopwatch.GetElapsedTime(_oldestAdmissionAtCap, capTimestamp).TotalMilliseconds:F2} ms from oldest arrival to cap");
            double inboxWorkTotalMs = TimeSpan.FromSeconds(Volatile.Read(ref _inboxDrainWorkTicks) / (double)Stopwatch.Frequency).TotalMilliseconds;
            double inboxWorkMaximumMs = TimeSpan.FromSeconds(Volatile.Read(ref _inboxDrainMaximumTicks) / (double)Stopwatch.Frequency).TotalMilliseconds;
            var lines = new List<string>
            {
                $"Run: {_runId} · mode {UpdateModeText(mode)}",
                string.Create(CultureInfo.InvariantCulture, $"Workload: {PriceSimulation.RowCount(scenario)} rows × {PriceSimulation.PriceColumns} price columns · requested aggregate {PriceSimulation.RequestedRate(scenario)}/s · {PriceSimulation.Duration.TotalSeconds:F0}s · seed {PriceSimulation.Seed}{(scenario == DashboardCase.Burst ? " · 24 extra burst arrivals" : string.Empty)}"),
                string.Create(CultureInfo.InvariantCulture, $"Feed: {ReasonText()} · generated {Generated} ({actualRate:F1}/s over {ProducerRateWindow(producerElapsed)})"),
                string.Create(CultureInfo.InvariantCulture, $"Feed counts: scheduled {Volatile.Read(ref _scheduled)} · generated {Generated} · accepted {Accepted} · applied {Applied}"),
                string.Create(CultureInfo.InvariantCulture, $"Feed stops: update-post rejects {HostRejected} · inbox-wake rejects {Volatile.Read(ref _inboxWakeRejected)} · cap stops {AppCapStops}"),
                string.Create(CultureInfo.InvariantCulture, $"Schedule slip: p95 (retained prefix)/max {OptionalMilliseconds(slipP95)}/{OptionalMilliseconds(slipMaximum)} ms · {slips.Length} kept, {omittedSlips} omitted"),
                $"Admission cap: {capTime}",
                $"Cap depth: {capDepth}",
                $"Oldest admitted age: {oldestAge}",
                string.Create(CultureInfo.InvariantCulture, $"Peak logical outstanding: {Volatile.Read(ref _peakOutstanding)}/{MaxOutstandingUpdates}")
            };
            if (mode == BenchmarkUpdateMode.BoundedInbox)
            {
                lines.Add(string.Create(CultureInfo.InvariantCulture,
                    $"Inbox wakes: {Volatile.Read(ref _inboxWakePosts)} posted · {Volatile.Read(ref _inboxWakeRejected)} rejected"));
                lines.Add(string.Create(CultureInfo.InvariantCulture,
                    $"Inbox drain: {Volatile.Read(ref _inboxDrainSlices)} slices · {Volatile.Read(ref _inboxDrainedItems)} dequeued · {Volatile.Read(ref _inboxAbandoned)} abandoned"));
                lines.Add(string.Create(CultureInfo.InvariantCulture, $"Inbox peak queued depth: {Volatile.Read(ref _peakInboxDepth)}/{MaxOutstandingUpdates}"));
                lines.Add(string.Create(CultureInfo.InvariantCulture,
                    $"Inbox slice elapsed: total/max {inboxWorkTotalMs:F2}/{inboxWorkMaximumMs:F2} ms"));
                if (Volatile.Read(ref _inboxWakeError) is { } wakeError)
                    lines.Add($"Inbox wake exception: {wakeError.GetType().Name}: {wakeError.Message}");
            }
            else
            {
                lines.Add("Inbox: not used · one post per update");
            }
            lines.Add(string.Create(CultureInfo.InvariantCulture, $"Queue drain: {queueDrain}"));
            lines.AddRange(new[]
            {
                string.Create(CultureInfo.InvariantCulture, $"Latency: median/p95/max {median:F2}/{p95:F2}/{max:F2} ms · {samples.Length} kept, {latencyOmitted} omitted"),
                $"Toggle use: motion {motionUse} · flash {flashUse}",
                $"Diagnostics: benchmark trace {(benchmarkTraceEnabled ? "on" : "off")} · window timing {(windowTimingEnabled ? "on" : "off")} · timing monitor {(timingMonitorEnabled ? "on" : "off")}",
                string.Create(CultureInfo.InvariantCulture, $"Geometry: starting content {startingGeometry} · resize/mixed {(_resizeObserved ? "yes" : "no")}"),
                $"Frames: {frames}",
                $"Build: {buildId}",
                $"Host: {machine}, {Environment.OSVersion}, {Environment.ProcessorCount} logical CPUs · {renderer}"
            });
            return string.Join("\n", lines);
        }

        private static string UpdateModeText(BenchmarkUpdateMode value) => value switch
        {
            BenchmarkUpdateMode.PostPerUpdate => "one post per update",
            BenchmarkUpdateMode.BoundedInbox => "bounded FIFO inbox",
            _ => throw new ArgumentOutOfRangeException(nameof(value))
        };

        internal string CreateCloseReceipt(string machine)
        {
            string summary = _completedSummary ?? CreateSummary(machine, _frameCapture?.Summary);
            string receipt = $"Close receipt · accepted/applied {Accepted}/{Applied}\n{summary}";
            if (_completedSummary is null)
                Console.WriteLine(summary);
            return receipt;
        }

        internal string CreateCloseOutputReceipt(string receipt)
        {
            string trace = StopWorkTrace();
            if (string.IsNullOrEmpty(trace)) return receipt;
            return $"{receipt}\n{FormatWorkTrace(trace)}";
        }

        private void PrintWorkTraceOnce()
        {
            string trace = StopWorkTrace();
            if (string.IsNullOrEmpty(trace)) return;
            Console.WriteLine(FormatWorkTrace(trace));
        }

        private string StopWorkTrace()
        {
            BenchmarkWorkTrace? trace = Interlocked.Exchange(ref _workTrace, null);
            if (trace is null) return string.Empty;
            try { return trace.Stop(); }
            catch (Exception error)
            {
                Console.Error.WriteLine($"Work trace stop failed for run {_runId}: {error.Message}");
                return string.Empty;
            }
        }

        private string FormatWorkTrace(string trace) => $"Work trace · run {_runId}\n{trace}";

        private TimeSpan ProducerFeedElapsed(long producerFinishedAt)
        {
            if (producerFinishedAt == 0) return TimeSpan.Zero;
            if ((StopReason)Volatile.Read(ref _runReason) == StopReason.Completed) return PriceSimulation.Duration;
            return Stopwatch.GetElapsedTime(_startedAt, producerFinishedAt);
        }

        private string ProducerRateWindow(TimeSpan elapsed) =>
            (StopReason)Volatile.Read(ref _runReason) == StopReason.Completed
                ? $"{PriceSimulation.Duration.TotalSeconds:F1}s scheduled window"
                : $"{elapsed.TotalSeconds:F2}s to stop";

        private string QueueDrainText()
        {
            long producerFinishedAt = Volatile.Read(ref _producerFinishedAt);
            if (producerFinishedAt == 0) return "unavailable (producer has not finished)";
            int state = Volatile.Read(ref _queueDrainState);
            long drainedAt = Volatile.Read(ref _queueDrainFinishedAt);
            TimeSpan elapsed = Stopwatch.GetElapsedTime(producerFinishedAt, drainedAt == 0 ? Stopwatch.GetTimestamp() : drainedAt);
            int notApplied = Math.Max(0, Accepted - Applied);
            return state == 1
                ? $"{elapsed.TotalMilliseconds:F1} ms, complete"
                : $"{elapsed.TotalMilliseconds:F1} ms, incomplete ({notApplied} accepted updates not applied)";
        }

        private static string OptionalMilliseconds(double? milliseconds) => milliseconds.HasValue
            ? milliseconds.Value.ToString("F2", CultureInfo.InvariantCulture)
            : "unavailable";

        private string ReasonText() => (StopReason)Volatile.Read(ref _runReason) switch
        {
            StopReason.Completed => "normal completion",
            StopReason.HostRejected => "host rejected a post",
            StopReason.AppCap => "overload: logical outstanding cap reached",
            StopReason.EarlyClose => "early close",
            StopReason.Fault => "producer or callback fault",
            _ => "running"
        };

        private static double Percentile(double[] sorted, double percentile)
        {
            if (sorted.Length == 0) return 0;
            int index = Math.Clamp((int)Math.Ceiling(percentile * sorted.Length) - 1, 0, sorted.Length - 1);
            return sorted[index];
        }

        private static double Median(double[] sorted)
        {
            if (sorted.Length == 0) return 0;
            int middle = sorted.Length / 2;
            return sorted.Length % 2 == 0 ? (sorted[middle - 1] + sorted[middle]) / 2 : sorted[middle];
        }

        private static string FrameSummaryText(UiFrameCaptureSummary? summary)
        {
            if (summary is null) return "frames unavailable";
            double drawRate = summary.Elapsed.TotalSeconds > 0 ? summary.SuccessfulHostDraws / summary.Elapsed.TotalSeconds : 0;
            string commandsPerFrame = summary.RendererMetricsAvailable && summary.RendererMetricsDraws > 0
                ? (summary.DrawCommandsTotal / (double)summary.RendererMetricsDraws).ToString("F1", CultureInfo.InvariantCulture)
                : "unavailable";
            var lines = new List<string>
            {
                string.Create(CultureInfo.InvariantCulture, $"frames {summary.Elapsed.TotalSeconds:F2}s, {summary.SuccessfulHostDraws} successful host draws ({drawRate:F1}/s), {summary.HostDrawRetries} host draw retries, {summary.ThrownDraws} thrown, {summary.StoppedInFlightDraws} stopped in flight"),
                string.Create(CultureInfo.InvariantCulture, $"Paint→draw: p95/max {StatisticText(summary.PaintToDrawStart)} ms"),
                string.Create(CultureInfo.InvariantCulture, $"Draw: p95/max {StatisticText(summary.DrawDuration)} ms"),
                string.Create(CultureInfo.InvariantCulture, $"Successful-draw gap: p95/max {StatisticText(summary.SuccessfulDrawGap)} ms")
            };
            if (!summary.RendererMetricsAvailable)
            {
                lines.Add("Renderer metrics: unavailable");
                return string.Join("\n", lines);
            }

            lines.Add(string.Create(CultureInfo.InvariantCulture, $"Renderer metric coverage: {summary.RendererMetricsDraws}/{summary.SuccessfulHostDraws} successful draws, {summary.RendererMetricsOmitted} invalid"));
            lines.Add(string.Create(CultureInfo.InvariantCulture, $"Gubb draw commands: {summary.DrawCommandsTotal} total, {commandsPerFrame} per measured successful frame"));
            lines.Add(string.Create(CultureInfo.InvariantCulture, $"Prepared glyph quads: {summary.PreparedGlyphQuadsTotal} total"));
            lines.Add(string.Create(CultureInfo.InvariantCulture, $"RecordFrame CPU: p95/max {StatisticText(summary.RendererRecordingTime)} ms"));
            return string.Join("\n", lines);
        }

        private static string StatisticText(UiFrameCaptureStatistic statistic) => statistic.P95Milliseconds.HasValue
            ? $"{statistic.P95Milliseconds.Value.ToString("F2", CultureInfo.InvariantCulture)}/{statistic.MaximumMilliseconds!.Value.ToString("F2", CultureInfo.InvariantCulture)} ({statistic.RecordedSamples} kept, {statistic.OmittedSamples} omitted)"
            : "unavailable";

        private enum StopReason { None, Completed, HostRejected, AppCap, EarlyClose, Fault }

        private int Generated => Volatile.Read(ref _generated);
        private int Accepted => Volatile.Read(ref _accepted);
        private int Applied => Volatile.Read(ref _applied);
        private int HostRejected => Volatile.Read(ref _hostRejected);
        private int AppCapStops => Volatile.Read(ref _appCapStops);
    }
}
