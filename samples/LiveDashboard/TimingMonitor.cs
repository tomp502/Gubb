using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Hosting.Vulkan;
#if WINDOWS
using Gubb.Hosting.Win32;
#else
using Gubb.Hosting.Wayland;
#endif
using Gubb.Themes;
using Gubb.Ui;

namespace Gubb.LiveDashboard;

internal sealed class TimingMonitorController(UiTimingReadHandle readHandle)
{
    private readonly int _sourceThread = Environment.CurrentManagedThreadId;
    private static readonly List<UiRoot> RetainedRoots = [];
    private static readonly object RetainedRootsGate = new();
    private readonly object _gate = new();
    private MonitorSession? _session;
    private MonitorPhase _phase;
    private bool _desiredOpen;
    private bool _sourceClosing;

    internal void Toggle()
    {
        lock (_gate)
        {
            if (_sourceClosing) return;
            _desiredOpen = !_desiredOpen;
            if (_desiredOpen)
            {
                if (_phase == MonitorPhase.Closed) StartLocked();
            }
            else if (_session is not null)
            {
                _phase = MonitorPhase.Stopping;
                _session.RequestStopLocked();
            }
        }
    }

    internal void Stop()
    {
        lock (_gate)
        {
            _sourceClosing = true;
            _desiredOpen = false;
            if (_session is null) return;
            _phase = MonitorPhase.Stopping;
            _session.RequestStopLocked();
        }
    }

    internal void JoinAtShutdown()
    {
        MonitorSession? session;
        lock (_gate) session = _session;
        if (session is not null && !session.Join(TimeSpan.FromSeconds(5)))
            Console.Error.WriteLine("Timing monitor did not retire within the five-second shutdown bound");
    }

    private void TitleClosed(MonitorSession session)
    {
        bool stopWasRequested = session.StopRequested;
        lock (_gate)
        {
            if (!ReferenceEquals(_session, session)) return;
            if (!stopWasRequested) _desiredOpen = false;
            _phase = MonitorPhase.Stopping;
        }
        if (!stopWasRequested)
            Console.WriteLine("Timing monitor title close cleared the requested-open state");
    }

    private void StartLocked()
    {
        var session = new MonitorSession(this, readHandle);
        _session = session;
        _phase = MonitorPhase.Starting;
        try { session.Start(); }
        catch (Exception error)
        {
            Console.Error.WriteLine($"Timing monitor thread start failed: {error}");
            _session = null;
            _phase = MonitorPhase.Closed;
            _desiredOpen = false;
        }
    }

    private void Retired(MonitorSession session, bool cleanupSucceeded)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_session, session)) return;
            if (!cleanupSucceeded) _desiredOpen = false;
            _phase = MonitorPhase.Stopping;
        }
        bool queued = ThreadPool.QueueUserWorkItem(_ =>
        {
            session.Join(Timeout.InfiniteTimeSpan);
            lock (_gate)
            {
                if (!ReferenceEquals(_session, session)) return;
                _session = null;
                _phase = MonitorPhase.Closed;
                if (_sourceClosing) _desiredOpen = false;
                if (_desiredOpen) StartLocked();
            }
        });
        if (!queued) Console.Error.WriteLine("Timing monitor retirement continuation could not be queued; monitor will not reopen");
    }

    private enum MonitorPhase { Closed, Starting, Open, Stopping }

    private sealed class MonitorSession(TimingMonitorController owner, UiTimingReadHandle readHandle)
    {
        private UiContext? _context;
        private Thread? _thread;
        private int _stopRequested;
        private int _retired;
        internal bool StopRequested => Volatile.Read(ref _stopRequested) != 0;

        internal void Start()
        {
            _thread = new Thread(Run)
            {
                IsBackground = true,
                Name = "LiveDashboard timing monitor"
            };
            Console.WriteLine($"Timing monitor starting; source thread {owner._sourceThread}");
            _thread.Start();
        }

        internal void RequestStopLocked()
        {
            if (Interlocked.Exchange(ref _stopRequested, 1) == 0)
                Console.WriteLine($"Timing monitor stop requested from source thread {owner._sourceThread}");
            UiContext? context = _context;
            if (context is null) return;
            try { context.RequestExit(); }
            catch (ObjectDisposedException) { }
            catch (Exception error) { Console.Error.WriteLine($"Timing monitor exit request failed: {error.Message}"); }
        }

        internal bool Join(TimeSpan timeout) => _thread?.Join(timeout) ?? true;

        private void Run()
        {
            int monitorThread = Environment.CurrentManagedThreadId;
            Console.WriteLine($"Timing monitor thread {monitorThread} starting");
            UiContext? context = null;
            UiRoot? root = null;
            UiWindow? window = null;
            Timer? refreshTimer = null;
            object refreshGate = new();
            bool refreshStopped = true;
            bool pending = false;
            bool contextRetired = false;
            bool rootDisposed = false;
            bool closed = false;
            bool runFailed = false;
            bool openAttempted = false;
            try
            {
                var view = new TimingMonitorView(owner._sourceThread);
                root = view.Root;
#if WINDOWS
                context = Win32Hosting.CreateContext(VulkanHosting.CreateRendering(), new UiContextOptions());
#else
                context = WaylandHosting.CreateContext(VulkanHosting.CreateRendering(), new UiContextOptions());
#endif
                lock (owner._gate)
                {
                    _context = context;
                    if (Volatile.Read(ref _stopRequested) != 0)
                    {
                        try { context.RequestExit(); }
                        catch (Exception error) { Console.Error.WriteLine($"Timing monitor latched exit failed: {error.Message}"); }
                    }
                }
                lock (owner._gate)
                {
                    if (Volatile.Read(ref _stopRequested) != 0 || owner._sourceClosing) return;
                }
                openAttempted = true;
                window = context.OpenWindow(UiContent.Automatic(root),
                    new UiWindowOptions("Live dashboard · timing monitor", 520, 330, Frame: UiFrameMode.Native));
                var posts = window.Posts;
                void StopRefresh()
                {
                    lock (refreshGate)
                    {
                        refreshStopped = true;
                        refreshTimer?.Dispose();
                    }
                }
                void Refresh()
                {
                    try
                    {
                        bool canRefresh;
                        lock (refreshGate) canRefresh = !refreshStopped;
                        if (canRefresh && window.State == UiWindowState.Open)
                        {
                            try { view.Show(readHandle.ReadLatest(), monitorThread); }
                            catch (Exception error) { Console.Error.WriteLine($"Timing monitor refresh failed: {error.Message}"); }
                        }
                    }
                    finally
                    {
                        lock (refreshGate) pending = false;
                    }
                }
                refreshStopped = false;
                refreshTimer = new Timer(_ =>
                {
                    lock (refreshGate)
                    {
                        if (refreshStopped || pending) return;
                        pending = true;
                    }
                    try
                    {
                        if (!posts.TryPost(Refresh))
                        {
                            lock (refreshGate) pending = false;
                        }
                    }
                    catch (Exception error)
                    {
                        lock (refreshGate) pending = false;
                        if (!refreshStopped) Console.Error.WriteLine($"Timing monitor refresh post failed: {error.Message}");
                    }
                }, null, TimeSpan.Zero, TimeSpan.FromMilliseconds(250));
                window.Closing += (_, _) =>
                {
                    StopRefresh();
                    owner.TitleClosed(this);
                    Console.WriteLine($"Timing monitor title close on thread {Environment.CurrentManagedThreadId}");
                };
                window.Closed += (_, _) => closed = true;
                lock (owner._gate)
                {
                    if (ReferenceEquals(owner._session, this) && owner._phase == MonitorPhase.Starting)
                        owner._phase = MonitorPhase.Open;
                    if (Volatile.Read(ref _stopRequested) != 0)
                    {
                        try { context.RequestExit(); }
                        catch (Exception error) { Console.Error.WriteLine($"Timing monitor startup exit failed: {error.Message}"); }
                    }
                }
                view.Show(readHandle.ReadLatest(), monitorThread);
                Console.WriteLine($"Timing monitor running; source thread differs from monitor thread {monitorThread}");
                context.Run();
                StopRefresh();
            }
            catch (Exception error)
            {
                runFailed = true;
                lock (owner._gate) owner._desiredOpen = false;
                Console.Error.WriteLine($"Timing monitor failed on thread {monitorThread}: {error}");
            }
            finally
            {
                try
                {
                    lock (refreshGate)
                    {
                        refreshStopped = true;
                        refreshTimer?.Dispose();
                    }
                    lock (owner._gate) _context = null;
                    if (context is not null)
                    {
                        context.Dispose();
                        contextRetired = true;
                    }
                }
                catch (Exception error)
                {
                    Console.Error.WriteLine($"Timing monitor context retirement failed; retaining its root: {error}");
                }
                bool rootOwnershipReturned = !openAttempted || closed;
                if (rootOwnershipReturned)
                {
                    try { root?.Dispose(); rootDisposed = true; }
                    catch (Exception error) { Console.Error.WriteLine($"Timing monitor root disposal failed: {error}"); }
                }
                else if (root is not null)
                {
                    RetainRoot(root);
                    Console.Error.WriteLine("Timing monitor root retained because window ownership return was uncertain");
                }
                if (Interlocked.Exchange(ref _retired, 1) == 0)
                {
                    bool success = rootOwnershipReturned && rootDisposed && (context is null || contextRetired) && !runFailed;
                    if (!rootDisposed && rootOwnershipReturned && root is not null) RetainRoot(root);
                    Console.WriteLine($"Timing monitor {(success ? "retired" : "retirement failed")} on thread {monitorThread}");
                    owner.Retired(this, success);
                }
            }
        }

        private static void RetainRoot(UiRoot root)
        {
            lock (RetainedRootsGate)
            {
                if (!RetainedRoots.Contains(root)) RetainedRoots.Add(root);
            }
        }
    }
}

internal sealed class TimingMonitorView
{
    private readonly int _sourceThread;
    private readonly UiRoot _root = new();
    private readonly Label _status;
    private readonly Label _published;
    private readonly Label _drawRate;
    private readonly Label _draw;
    private readonly Label _post;
    private readonly Label _durations;

    internal TimingMonitorView(int sourceThread)
    {
        _sourceThread = sourceThread;
        PreparedUi? prepared = null;
        try
        {
            using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Gubb.LiveDashboard.timing-monitor.gubb")
                ?? throw new InvalidOperationException("The embedded timing monitor UI resource is missing.");
            CompiledUiDescription description = CompiledUiCodec.Read(stream);
            prepared = CompiledUiLoader.PrepareForRoot(_root, description);
            _root.SetThemeStyleSheets([SuppliedThemes.GubbLight]);
            _root.SetStyleSheets([prepared.StyleSheet]);
            _root.AddChild(prepared.Instance);

            UiInstance ui = prepared.Instance;
            _status = ui.Find<Label>("status")
                ?? throw new InvalidOperationException("The authored timing monitor status label is missing.");
            _published = ui.Find<Label>("published")
                ?? throw new InvalidOperationException("The authored timing monitor snapshot label is missing.");
            _drawRate = ui.Find<Label>("draw-rate")
                ?? throw new InvalidOperationException("The authored timing monitor draw-rate label is missing.");
            _draw = ui.Find<Label>("draw")
                ?? throw new InvalidOperationException("The authored timing monitor draw label is missing.");
            _post = ui.Find<Label>("post")
                ?? throw new InvalidOperationException("The authored timing monitor post label is missing.");
            _durations = ui.Find<Label>("durations")
                ?? throw new InvalidOperationException("The authored timing monitor durations label is missing.");
        }
        catch
        {
            try { _root.Dispose(); }
            finally { prepared?.Dispose(); }
            throw;
        }
    }

    internal UiRoot Root => _root;

    internal void Show(UiTimingSnapshot? snapshot, int monitorThread)
    {
        if (snapshot is null)
        {
            _status.Text = "No sample yet · waiting for source timing publication";
            _published.Text = $"Source thread {_sourceThread} · monitor thread {monitorThread}";
            _drawRate.Text = "Successful host draws: no sample";
            _draw.Text = "Last successful draw age: no sample";
            _post.Text = "Last sampled post age: no sample";
            _durations.Text = "Paint prep / draw / sampled post wait: no sample";
            return;
        }
        long now = Stopwatch.GetTimestamp();
        double publishedAge = AgeSeconds(snapshot.PublishedAtTimestamp, now);
        double? drawAge = snapshot.LastSuccessfulDrawTimestamp is { } drawAt ? AgeSeconds(drawAt, now) : null;
        double? postAge = snapshot.LastSampledPostTimestamp is { } postAt ? AgeSeconds(postAt, now) : null;
        string state = publishedAge > 2 ? "Stale snapshot" :
            drawAge is null && postAge is null ? "No samples" :
            drawAge > 2 || postAge > 2 ? "Idle · last activity is old" : "Live";
        _status.Text = $"{state} · source timing snapshot";
        _published.Text = $"Snapshot age: {Duration(publishedAge)} · source thread {_sourceThread} · monitor thread {monitorThread}";
        _drawRate.Text = snapshot.SuccessfulHostDrawsPerSecond is { } rate
            ? $"Successful host draws: {rate.ToString("F2", CultureInfo.InvariantCulture)}/s{(snapshot.DrawRateIsLowerBound ? " or more" : "")}"
            : "Successful host draws: no rate yet";
        _draw.Text = $"Last successful draw age: {Age(drawAge)} · gap {Span(snapshot.LastSuccessfulDrawGap)}";
        _post.Text = $"Last sampled post age: {Age(postAge)}";
        _durations.Text = $"Paint prep {Span(snapshot.PaintPreparation)} · draw {Span(snapshot.DrawDuration)} · sampled post wait {Span(snapshot.SampledPostWait)}";
    }

    private static double AgeSeconds(long timestamp, long now) => Math.Max(0, Stopwatch.GetElapsedTime(timestamp, now).TotalSeconds);
    private static string Age(double? seconds) => seconds is null ? "no sample" : Duration(seconds.Value);
    private static string Duration(double seconds) => seconds < 1 ? $"{seconds * 1000:F0} ms" : $"{seconds:F1} s";
    private static string Span(TimeSpan? value) => value is null ? "no sample" : $"{value.Value.TotalMilliseconds:F2} ms";

}
