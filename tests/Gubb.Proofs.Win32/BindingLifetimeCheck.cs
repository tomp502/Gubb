using System.ComponentModel;
using Gubb.Controls;
using Gubb.Ui;

namespace Gubb.Proofs.Win32;

internal static class BindingLifetimeCheck
{
    internal static int CheckLifetimes()
    {
        int failures = 0;
        void Check(string name, Action action)
        {
            try { action(); Console.WriteLine($"{{\"Type\":\"check\",\"Name\":\"{name}\",\"Passed\":true}}"); }
            catch (Exception error)
            {
                failures++;
                Console.WriteLine($"{{\"Type\":\"check\",\"Name\":\"{name}\",\"Passed\":false,\"Error\":\"{error.Message.Replace("\\", "\\\\").Replace("\"", "\\\"")}\"}}");
            }
        }

        var root = new UiRoot();
        var reads = new LifetimeCounts();
        var a1 = new LifetimeModel(1, "page A one");
        var a2 = new LifetimeModel(2, "page A two");
        var b1 = new LifetimeModel(3, "page B one");
        var b2 = new LifetimeModel(4, "page B two");
        var sameIdReplacement = new LifetimeModel(4, "replacement instance");
        var first = new BindingSlot(root, reads);
        var second = new BindingSlot(root, reads);
        int peakActiveBindings = 0;
        try
        {
            Assign(first, a1); Assign(second, a2);
            Require(first.Label.Text == "page A one" && second.Label.Text == "page A two", "page A assignment failed");
            Require(ActiveCount(a1, a2, b1, b2, sameIdReplacement) == 2, "page A did not own two subscriptions");

            int beforePageB = reads.Getter + reads.Formatter + reads.TargetWrites;
            foreach (var model in new[] { b1, b2 }) { model.Name += " before assignment"; model.Notify(null); model.Notify(string.Empty); }
            Check("unassigned-models-stay-inactive", () => Require(beforePageB == reads.Getter + reads.Formatter + reads.TargetWrites,
                "an unassigned model caused binding work"));

            Assign(first, b1); Assign(second, b2);
            Require(first.Label.Text == b1.Name && second.Label.Text == b2.Name, "page B assignment failed");
            Require(ActiveCount(a1, a2, b1, b2, sameIdReplacement) <= 2, "more than two subscriptions were active");
            int readsBeforeOldChanges = reads.Getter + reads.Formatter + reads.TargetWrites;
            foreach (var model in new[] { a1, a2 }) { model.Name += " changed"; model.Notify(null); model.Notify(string.Empty); }
            Require(readsBeforeOldChanges == reads.Getter + reads.Formatter + reads.TargetWrites,
                "a retired model reached a binding getter, formatter, or target setter");
            Check("retired-models-stay-inactive", () => Require(readsBeforeOldChanges == reads.Getter + reads.Formatter + reads.TargetWrites,
                "a retired model caused binding work"));

            Assign(first, a1); Assign(second, a2);
            Require(first.Label.Text == a1.Name && second.Label.Text == a2.Name, "returning to page A did not apply current values immediately");
            Check("page-switch-and-return", () => Require(first.Label.Text == a1.Name && second.Label.Text == a2.Name, "page return values incorrect"));

            Assign(second, null);
            Require(second.Label.Text == string.Empty && a2.SubscriberCount == 0, "short page did not clear and unsubscribe second slot");
            Assign(second, b2);
            Require(second.Label.Text == b2.Name && b2.SubscriberCount == 1, "retired slot did not create one fresh binding");
            Check("short-page-retire-and-reassign", () => Require(second.Label.Text == b2.Name && b2.SubscriberCount == 1 && a2.SubscriberCount == 0,
                "slot reassignment subscription state incorrect"));

            Assign(first, b2); // Deliberately exercise moving the same item between the two slots.
            Assign(second, b1);
            Assign(first, b1); Assign(second, b2);
            Require(first.Label.Text == b1.Name && second.Label.Text == b2.Name, "reordered items did not reach their final slots");
            Assign(first, b2);
            Assign(first, sameIdReplacement);
            Require(first.Label.Text == sameIdReplacement.Name && b2.SubscriberCount == 1 && sameIdReplacement.SubscriberCount == 1,
                "same stable ID replacement did not retarget the object reference");
            Check("reorder-and-same-id-replacement", () => Require(sameIdReplacement.StableId == b2.StableId && first.Label.Text == sameIdReplacement.Name && b2.SubscriberCount == 1 && sameIdReplacement.SubscriberCount == 1,
                "final source mapping incorrect"));

            var beforeWrongThread = second.Label.Text;
            bool assignRejected = Task.Run(() => RejectsWrongThread(() => second.Assign(a2))).GetAwaiter().GetResult();
            bool retireRejected = Task.Run(() => RejectsWrongThread(second.Retire)).GetAwaiter().GetResult();
            Require(assignRejected && retireRejected && second.Label.Text == beforeWrongThread && b2.SubscriberCount == 1,
                "wrong-thread operation was not rejected before mutation");
            Check("wrong-thread-rejected-before-mutation", () => Require(assignRejected && retireRejected && second.Label.Text == beforeWrongThread,
                "wrong-thread operation mutated slot state"));

            // Detaching controls from the logical tree does not retire their explicit slot assignments.
            root.RemoveChild(first.Label); root.RemoveChild(second.Label);
            Require(sameIdReplacement.SubscriberCount == 1 && b2.SubscriberCount == 1, "tree detach paused a slot binding");
            root.AddChild(first.Label); root.AddChild(second.Label);
        }
        finally
        {
            first.Dispose(); second.Dispose(); root.Dispose();
        }
        Require(ActiveCount(a1, a2, b1, b2, sameIdReplacement) == 0, "slot close left model subscribers");
        int writesAfterClose = reads.Getter + reads.Formatter + reads.TargetWrites;
        foreach (var model in new[] { a1, a2, b1, b2, sameIdReplacement }) { model.Name += " after close"; model.Notify(null); }
        Check("close-clears-subscriptions", () => Require(ActiveCount(a1, a2, b1, b2, sameIdReplacement) == 0 &&
            writesAfterClose == reads.Getter + reads.Formatter + reads.TargetWrites, "closed slots retained subscriptions or did UI work"));
        Check("active-binding-bound", () => Require(peakActiveBindings <= 2, "more than two bindings were active after an assignment"));
        Check("getter-replacement-skips-stale-setter", CheckGetterReplacement);
        Check("getter-disposal-skips-target", CheckGetterTargetDisposal);
        Check("getter-failure-retains-binding", () => CheckFailure(getterFailure: true));
        Check("setter-failure-retains-binding", () => CheckFailure(getterFailure: false));
        Console.WriteLine($"{{\"Type\":\"summary\",\"Passed\":{12 - failures},\"Failed\":{failures},\"PeakActiveBindings\":{peakActiveBindings},\"GetterCalls\":{reads.Getter},\"FormatterCalls\":{reads.Formatter},\"TargetWrites\":{reads.TargetWrites}}}");
        return failures == 0 ? 0 : 1;

        void Assign(BindingSlot slot, LifetimeModel? item)
        {
            slot.Assign(item);
            int active = ActiveCount(a1, a2, b1, b2, sameIdReplacement);
            peakActiveBindings = Math.Max(peakActiveBindings, active);
            Require(active <= 2, "more than two bindings were active after an assignment");
        }
        static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
        static int ActiveCount(params LifetimeModel[] models) => models.Sum(model => model.SubscriberCount);
        static bool RejectsWrongThread(Action action)
        {
            try { action(); return false; }
            catch (InvalidOperationException) { return true; }
        }

        static void CheckGetterReplacement()
        {
            var old = new LifetimeModel(10, "old"); var next = new LifetimeModel(11, "new"); var target = new Label();
            UiBindingAttachment<LifetimeModel>? binding = null; int setterCalls = 0;
            try
            {
                binding = UiBinding.BindOneWayAttachment(target, old, nameof(LifetimeModel.Name), model =>
                {
                    if (model == old && binding is not null)
                        return binding.TryReplaceSource(next) ? "stale" : model.Name;
                    return model.Name;
                }, (label, value) => { setterCalls++; label.Text = value; });
                // The constructor getter cannot replace before the binding variable is assigned; trigger it now.
                int beforeReentry = setterCalls;
                old.Notify(nameof(LifetimeModel.Name));
                int afterReplacement = setterCalls;
                old.Notify(nameof(LifetimeModel.Name)); old.Notify(null); old.Notify(string.Empty);
                Require(afterReplacement == beforeReentry + 1 && setterCalls == afterReplacement && target.Text == "new" && old.SubscriberCount == 0 && next.SubscriberCount == 1,
                    "stale getter result reached the setter or source subscriptions were incorrect");
            }
            finally { binding?.Dispose(); target.Dispose(); }
        }

        static void CheckGetterTargetDisposal()
        {
            var model = new LifetimeModel(12, "value"); var target = new Label(); IDisposable? binding = null; int setters = 0;
            try
            {
                binding = UiBinding.BindOneWay(target, model, nameof(LifetimeModel.Name), source =>
                {
                    if (binding is not null) target.Dispose();
                    return source.Name;
                }, (_, _) => setters++);
                int beforeDisposeReentry = setters;
                model.Notify(nameof(LifetimeModel.Name));
                model.Notify(null); model.Notify(string.Empty);
                Require(setters == beforeDisposeReentry && model.SubscriberCount == 0, "disposed target received a setter or retained its subscription");
            }
            finally { binding?.Dispose(); target.Dispose(); }
        }

        static void CheckFailure(bool getterFailure)
        {
            var sentinel = new InvalidOperationException(getterFailure ? "getter sentinel" : "setter sentinel");
            var model = new LifetimeModel(13, "before"); var target = new Label();
            IDisposable? binding = null; bool armed = false; int getters = 0, setters = 0;
            try
            {
                binding = UiBinding.BindOneWay(target, model, nameof(LifetimeModel.Name), source =>
                {
                    getters++;
                    if (armed && getterFailure) throw sentinel;
                    return source.Name;
                }, (label, value) => { setters++; label.Text = value; if (armed && !getterFailure) throw sentinel; });
                armed = true;
                Exception? caught = null;
                try { model.Name = "committed"; } catch (Exception error) { caught = error; }
                Require(ReferenceEquals(caught, sentinel), "binding did not propagate the original failure instance");
                Require(model.Name == "committed" && model.SubscriberCount == 1, "failure rolled back the model or retired the established binding");
                Require(target.Text == (getterFailure ? "before" : "committed"), "failure target state did not match the setter execution");
                Require(getters == 2 && setters == (getterFailure ? 1 : 2), "failure call counts did not match the initial transfer and one failed update");

                int afterFailureGetters = getters, afterFailureSetters = setters;
                armed = false;
                model.Name = "recovered";
                Require(target.Text == "recovered" && model.SubscriberCount == 1,
                    "the established binding did not update after the callback error");
                Require(getters == afterFailureGetters + 1 && setters == afterFailureSetters + 1,
                    "recovery did not perform exactly one getter and setter call");

                binding.Dispose();
                Require(model.SubscriberCount == 0, "disposing the binding retained its model subscription");
                int afterDisposeGetters = getters, afterDisposeSetters = setters;
                model.Notify(nameof(LifetimeModel.Name)); model.Notify(null); model.Notify(string.Empty);
                Require(getters == afterDisposeGetters && setters == afterDisposeSetters, "disposed binding did work after notification");
            }
            finally { binding?.Dispose(); target.Dispose(); }
        }
    }

    private sealed class LifetimeCounts
    {
        internal int Getter, Formatter, TargetWrites;
    }

    private sealed class LifetimeModel(int stableId, string name) : INotifyPropertyChanged
    {
        private string _name = name;
        internal int StableId { get; } = stableId;
        internal int SubscriberCount => PropertyChanged?.GetInvocationList().Length ?? 0;
        internal string Name
        {
            get => _name;
            set { if (StringComparer.Ordinal.Equals(_name, value)) return; _name = value; Notify(nameof(Name)); }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
        internal void Notify(string? propertyName) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    private sealed class BindingSlot : IDisposable
    {
        private readonly int _threadId = Environment.CurrentManagedThreadId;
        private readonly LifetimeCounts _counts;
        private readonly UiRoot _root;
        private UiBindingAttachment<LifetimeModel>? _binding;
        private LifetimeModel? _item;
        private bool _disposed;
        internal Label Label { get; } = new();

        internal BindingSlot(UiRoot root, LifetimeCounts counts) { _root = root; _counts = counts; root.AddChild(Label); }

        internal void Assign(LifetimeModel? item)
        {
            VerifyThread();
            if (_disposed) throw new ObjectDisposedException(nameof(BindingSlot));
            if (item is null) { RetireCore(); return; }
            if (_binding is null)
                _binding = UiBinding.BindOneWayAttachment(Label, item, nameof(LifetimeModel.Name),
                    model => { _counts.Getter++; return model.Name; },
                    (target, value) => { _counts.Formatter++; var formatted = value; _counts.TargetWrites++; target.Text = formatted; });
            else if (!_binding.TryReplaceSource(item)) throw new InvalidOperationException("The one-way binding refused a clean source replacement.");
            _item = item;
        }

        internal void Retire()
        {
            VerifyThread();
            if (_disposed) throw new ObjectDisposedException(nameof(BindingSlot));
            RetireCore();
        }

        private void RetireCore()
        {
            var binding = _binding;
            _binding = null;
            _item = null;
            binding?.Dispose();
            Label.Text = string.Empty;
        }

        public void Dispose()
        {
            VerifyThread();
            if (_disposed) return;
            _disposed = true;
            var binding = _binding;
            _binding = null;
            _item = null;
            binding?.Dispose();
            _root.RemoveChild(Label);
            Label.Dispose();
        }

        private void VerifyThread()
        {
            if (Environment.CurrentManagedThreadId != _threadId)
                throw new InvalidOperationException("A binding slot can only be changed from its creating UI thread.");
        }
    }

}
