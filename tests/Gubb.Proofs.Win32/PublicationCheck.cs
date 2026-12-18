using System.ComponentModel;
using Gubb.Controls;
using Gubb.Hosting;

namespace Gubb.Proofs.Win32;

internal static class PublicationCheck
{
    internal static int CheckPublication()
    {
        var checks = new List<(string Name, Action Run)>
        {
            ("burst-and-binding", CheckBurstAndBinding),
            ("generation-and-stale", CheckGenerationAndStale),
            ("follow-up-and-stop", CheckFollowUpAndStop),
            ("failures", CheckFailures)
        };
        int failures = 0;
        foreach (var (name, run) in checks)
        {
            try { run(); Console.WriteLine($"{{\"Type\":\"check\",\"Name\":\"{name}\",\"Passed\":true}}"); }
            catch (Exception error)
            {
                failures++;
                Console.WriteLine($"{{\"Type\":\"check\",\"Name\":\"{name}\",\"Passed\":false,\"Error\":\"{Escape(error.Message)}\"}}");
            }
        }
        Console.WriteLine($"{{\"Type\":\"summary\",\"Passed\":{checks.Count - failures},\"Failed\":{failures}}}");
        return failures == 0 ? 0 : 1;
    }

    private static void CheckBurstAndBinding()
    {
        var harness = new Harness();
        try
        {
            using var applyEntered = new ManualResetEventSlim();
            using var releaseApply = new ManualResetEventSlim();
            int modelEvents = 0;
            harness.Model.PropertyChanged += (_, _) =>
            {
                modelEvents++;
                Require(harness.Model.Second == harness.Model.First * 2, "model exposed a partial snapshot");
                if (modelEvents == 1)
                {
                    applyEntered.Set();
                    Require(releaseApply.Wait(TimeSpan.FromSeconds(5)), "worker was not released during apply");
                }
            };
            harness.Publisher.TryPublish(0, 1, new(1, 2));
            var worker = Task.Run(() =>
            {
                try
                {
                    Require(applyEntered.Wait(TimeSpan.FromSeconds(5)), "UI apply did not start");
                    for (int i = 2; i <= 20; i++) Require(harness.Publisher.TryPublish(0, i, new(i, i * 2)), "worker publication rejected");
                    Require(!harness.Publisher.TryPublish(0, 19, new(19, 38)), "older worker publication accepted");
                    Require(harness.Model.Snapshot == new Snapshot(1, 2), "UI model changed while worker publications were pending");
                }
                finally { releaseApply.Set(); }
            });
            try
            {
                harness.Drain();
                Require(modelEvents == 1 && harness.Queue.HasPending && harness.Publisher.HasPending,
                    "overlapping follow-up was not left pending after the first production batch");
                harness.Drain();
            }
            finally { applyEntered.Set(); releaseApply.Set(); Require(worker.Wait(TimeSpan.FromSeconds(5)), "overlap worker cleanup timed out"); }
            Require(worker.IsCompletedSuccessfully, "worker did not complete");
            Require(modelEvents == 2, "overlapping burst did not produce exactly one follow-up apply");
            Require(!harness.Queue.HasPending && harness.Model.Snapshot == new Snapshot(20, 40), "latest overlapping snapshot was not drained");
            Require(harness.First.Text == "20" && harness.Second.Text == "40", "bindings did not refresh to the latest snapshot");
        }
        finally { harness.Dispose(); }
    }

    private static void CheckGenerationAndStale()
    {
        var h = new Harness();
        h.Publisher.TryPublish(0, 5, new(5, 10)); h.Drain();
        Require(!h.Publisher.TryPublish(0, 4, new(4, 8)), "older completion accepted after apply");
        h.Publisher.TryPublish(0, 7, new(7, 14));
        bool rejected = false;
        h.Model.PropertyChanged += (_, _) => rejected = !h.Publisher.TryPublish(0, 6, new(6, 12));
        h.Drain();
        Require(rejected && h.Model.Snapshot == new Snapshot(7, 14), "older completion accepted during apply");
        try
        {
            using var captured = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
            long oldGeneration = 0, oldRevision = 9; bool oldAccepted = true;
            h.Publisher.TryPublish(oldGeneration, 8, new(8, 16));
            var worker = Task.Run(() => { long generation = oldGeneration, revision = oldRevision; captured.Set(); if (!release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("reset worker release timed out"); oldAccepted = h.Publisher.TryPublish(generation, revision, new(revision, revision * 2)); });
            try
            {
                Require(captured.Wait(TimeSpan.FromSeconds(5)), "reset worker did not capture its old generation");
                h.Publisher.ResetGeneration();
            }
            finally { release.Set(); Require(worker.Wait(TimeSpan.FromSeconds(5)), "reset worker cleanup timed out"); }
            Require(!oldAccepted, "old generation survived reset");
            Require(h.Publisher.TryPublish(1, 1, new(1, 2)), "new generation rejected its first revision"); h.Drain();
            Require(h.Model.Snapshot == new Snapshot(1, 2), "new generation did not reset revision watermark");
        }
        finally { h.Dispose(); }
    }

    private static void CheckFollowUpAndStop()
    {
        var h = new Harness();
        h.Publisher.TryPublish(0, 1, new(1, 2));
        bool once = false;
        int publications = 0;
        bool coherent = true;
        h.Model.PropertyChanged += (_, _) => { publications++; coherent &= h.Model.Second == h.Model.First * 2; };
        h.Model.PropertyChanged += (_, _) =>
        {
            if (once) return; once = true;
            h.Publisher.TryPublish(0, 3, new(3, 6));
            h.Publisher.TryPublish(0, 2, new(2, 4));
        };
        try
        {
            h.Drain();
            Require(h.Model.Snapshot == new Snapshot(1, 2) && h.Queue.HasPending && h.Publisher.HasPending,
                "follow-up was not left pending after the first production batch");
            h.Drain();
            Require(h.Model.Snapshot == new Snapshot(3, 6) && coherent && publications == 2, "follow-up lost the newer update or exposed a partial snapshot");
        }
        finally { h.Dispose(); }

        var stopped = new Harness();
        try
        {
            using var captured = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
            stopped.Publisher.TryPublish(0, 1, new(1, 2));
            int firstWrites = stopped.FirstWrites, secondWrites = stopped.SecondWrites;
            long stoppedGeneration = 0, stoppedRevision = 2;
            var worker = Task.Run(() => { long generation = stoppedGeneration, revision = stoppedRevision; captured.Set(); if (!release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("stop worker release timed out"); return stopped.Publisher.TryPublish(generation, revision, new(revision, revision * 2)); });
            try
            {
                Require(captured.Wait(TimeSpan.FromSeconds(5)), "stop worker did not capture state");
                stopped.CloseBindingsAndStopPublisher();
                stopped.First.Dispose(); stopped.Second.Dispose();
                release.Set();
                Require(worker.Wait(TimeSpan.FromSeconds(5)) && !worker.Result, "stopped publisher accepted worker result");
                stopped.Drain();
                Require(stopped.FirstWrites == firstWrites && stopped.SecondWrites == secondWrites, "queued drain wrote a closed target");
                Require(stopped.Model.SubscriberCount == 0 && !stopped.Publisher.HasPending, "stop left owned subscriptions or pending state");
                Console.WriteLine("Stop proof: closed targets received no writes; owned model subscriptions are zero.");
            }
            finally { release.Set(); Require(worker.Wait(TimeSpan.FromSeconds(5)), "stop worker cleanup timed out"); }
        }
        finally { stopped.Dispose(); }
    }

    private static void CheckFailures()
    {
        var first = new Harness(wake: () => false);
        bool threw = false;
        try { first.Publisher.TryPublish(0, 1, new(1, 2)); } catch (InvalidOperationException e) when (e.Message == "Initial publisher wake failed.") { threw = true; }
        Require(threw && first.Publisher.IsStopped, "initial wake failure not reported"); first.Dispose();
        var follow = new Harness();
        follow.Publisher.TryPublish(0, 1, new(1, 2));
        follow.Model.PropertyChanged += (_, _) =>
        {
            follow.Publisher.TryPublish(0, 2, new(2, 4));
            follow.WakeOk = false;
        };
        threw = false;
        try { follow.Drain(); } catch (InvalidOperationException) { threw = true; }
        Require(threw && follow.Publisher.IsStopped, "follow-up wake failure not propagated"); follow.Dispose();
        var apply = new Harness();
        apply.Publisher.TryPublish(0, 1, new(1, 2));
        apply.Model.PropertyChanged += (_, _) => throw new InvalidOperationException("apply failure sentinel");
        threw = false;
        try { apply.Drain(); } catch (InvalidOperationException e) when (e.Message == "apply failure sentinel") { threw = true; }
        Require(threw && apply.Publisher.IsStopped, "apply failure not propagated"); apply.Dispose();
    }

    private static string Escape(string value) => value.Replace("\\", "\\\\").Replace("\"", "\\\"");
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

    private sealed class Harness : IDisposable
    {
        internal bool WakeOk = true;
        internal readonly WindowPostQueue Queue;
        internal readonly LatestPublisher Publisher;
        internal readonly SnapshotModel Model = new();
        internal readonly Label First = new(), Second = new();
        private readonly IDisposable _firstBinding, _secondBinding;
        internal int FirstWrites { get; private set; }
        internal int SecondWrites { get; private set; }
        internal Harness(Func<bool>? wake = null)
        {
            Queue = new WindowPostQueue(wake ?? (() => WakeOk));
            Publisher = new LatestPublisher(Queue, Model);
            _firstBinding = UiBinding.BindOneWay(First, Model, nameof(SnapshotModel.First), m => m.First.ToString(), (l, s) => { FirstWrites++; l.Text = s; });
            _secondBinding = UiBinding.BindOneWay(Second, Model, nameof(SnapshotModel.Second), m => m.Second.ToString(), (l, s) => { SecondWrites++; l.Text = s; });
        }
        internal void Drain() => Queue.AcknowledgeWake(() => Queue.RunBatch(static action => action()));
        internal void CloseBindingsAndStopPublisher() { Publisher.Stop(); _firstBinding.Dispose(); _secondBinding.Dispose(); }
        public void Dispose() { CloseBindingsAndStopPublisher(); Queue.Stop(); }
    }

    private readonly record struct Snapshot(long First, long Second);

    private sealed class SnapshotModel : INotifyPropertyChanged
    {
        private Snapshot _snapshot;
        public event PropertyChangedEventHandler? PropertyChanged;
        internal int SubscriberCount => PropertyChanged?.GetInvocationList().Length ?? 0;
        internal Snapshot Snapshot => _snapshot;
        public long First => _snapshot.First;
        public long Second => _snapshot.Second;
        internal void Apply(Snapshot value) { _snapshot = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null)); }
    }

    private sealed class LatestPublisher
    {
        private readonly object _gate = new();
        private readonly WindowPostQueue _queue;
        private readonly SnapshotModel _model;
        private readonly int _ownerThread = Environment.CurrentManagedThreadId;
        private Snapshot? _pending;
        private long _generation, _highestRevision;
        private bool _scheduled, _stopped;
        internal bool IsStopped { get { lock (_gate) return _stopped; } }
        internal bool HasPending { get { lock (_gate) return _pending.HasValue; } }
        internal LatestPublisher(WindowPostQueue queue, SnapshotModel model) { _queue = queue; _model = model; }
        internal bool TryPublish(long generation, long revision, Snapshot snapshot)
        {
            lock (_gate)
            {
                if (_stopped || generation != _generation || revision <= _highestRevision) return false;
                _highestRevision = revision; _pending = snapshot;
                if (_scheduled) return true;
                _scheduled = true;
                try
                {
                    if (_queue.TryPost(Drain)) return true;
                    _stopped = true; _pending = null; _scheduled = false;
                    throw new InvalidOperationException("Initial publisher wake failed.");
                }
                catch { _stopped = true; _pending = null; _scheduled = false; throw; }
            }
        }
        internal void ResetGeneration()
        {
            VerifyOwner();
            lock (_gate) { _generation++; _pending = null; _highestRevision = 0; }
        }
        internal void Stop() { VerifyOwner(); lock (_gate) { _stopped = true; _pending = null; _scheduled = false; } }
        private void Drain()
        {
            Snapshot value;
            lock (_gate)
            {
                if (_stopped || !_pending.HasValue) { _scheduled = false; return; }
                value = _pending.Value; _pending = null;
            }
            try { _model.Apply(value); }
            catch { Stop(); throw; }
            lock (_gate)
            {
                if (_stopped) return;
                if (_pending.HasValue)
                {
                    try
                    {
                        if (_queue.TryPost(Drain)) return;
                        _stopped = true; _pending = null; _scheduled = false;
                        throw new InvalidOperationException("Follow-up publisher wake failed.");
                    }
                    catch { _stopped = true; _pending = null; _scheduled = false; throw; }
                }
                _scheduled = false;
            }
        }
        private void VerifyOwner()
        {
            if (Environment.CurrentManagedThreadId != _ownerThread)
                throw new InvalidOperationException("Publisher lifecycle changes must run on its UI thread.");
        }
    }

}
