using System.Runtime.ExceptionServices;

namespace Gubb.Controls;

/// <summary>Optional, bounded text-edit history shared by participating controls.</summary>
public sealed class UndoHistory
{
    private const int MaximumGroups = 100;
    private const long MaximumTextBytes = 8L * 1024 * 1024;
    private readonly List<EditGroup> _groups = [];
    private readonly int _ownerThreadId = Environment.CurrentManagedThreadId;
    private readonly Control? _owner;
    private int _undoCount;
    private long _retainedTextBytes;
    private long _mutationGeneration;

    private EventHandler? _changed;

    public UndoHistory() { }

    internal UndoHistory(Control owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        _owner = owner;
    }

    public event EventHandler? Changed
    {
        add { VerifyOwnerThread(); _changed += value; }
        remove { VerifyOwnerThread(); _changed -= value; }
    }
    public bool CanUndo { get { VerifyOwnerThread(); return _undoCount != 0; } }
    public bool CanRedo { get { VerifyOwnerThread(); return _undoCount < _groups.Count; } }
    internal long MutationGeneration { get { VerifyOwnerThread(); return _mutationGeneration; } }

    public void Undo()
        => Replay(undo: true, keyboard: false);

    public void Redo()
        => Replay(undo: false, keyboard: false);

    internal void UndoForKeyboard() => Replay(undo: true, keyboard: true);

    internal void RedoForKeyboard() => Replay(undo: false, keyboard: true);

    private void Replay(bool undo, bool keyboard)
    {
        VerifyOwnerThread();
        if (undo ? !CanUndo : !CanRedo) return;
        EditGroup group = _groups[undo ? _undoCount - 1 : _undoCount];
        Control? owner = group.Owner.TryGetTarget(out Control? target) && !target.IsDisposed ? target : null;
        owner?.VerifyOwnerThread();
        bool ownerIsReadOnly = owner switch
        {
            TextBox textBox => textBox.IsReadOnly,
            TextEditor textEditor => textEditor.IsReadOnly,
            _ => false
        };
        if (keyboard && ownerIsReadOnly) return;
        _undoCount += undo ? -1 : 1;
        long generation = AdvanceMutationGeneration();
        ExceptionDispatchInfo? firstFailure = null;
        try { if (owner is not null) Apply(owner, group, undo); }
        catch (Exception error) { firstFailure = ExceptionDispatchInfo.Capture(error); }
        if (_mutationGeneration == generation)
        {
            try { _changed?.Invoke(this, EventArgs.Empty); }
            catch (Exception error) { firstFailure ??= ExceptionDispatchInfo.Capture(error); }
        }
        firstFailure?.Throw();
    }

    internal void ValidateProspectiveOwnerThread(int ownerThreadId)
    {
        if (_owner is null && _ownerThreadId != ownerThreadId)
            throw new InvalidOperationException("A TextEditor with a supplied UndoHistory must be attached on the history's owning thread.");
    }

    public void Clear()
    {
        VerifyOwnerThread();
        if (ClearSilently()) PublishChanged();
    }

    internal bool ClearSilently()
    {
        VerifyOwnerThread();
        if (_groups.Count == 0) return false;
        _groups.Clear();
        _undoCount = 0;
        _retainedTextBytes = 0;
        AdvanceMutationGeneration();
        return true;
    }

    internal bool CanAccept(string removed, string inserted)
    {
        VerifyOwnerThread();
        return TextBytes(removed, inserted) <= MaximumTextBytes;
    }

    internal void RecordSilently(TextEditor owner, TextEditDelta delta, bool canGroup)
    {
        VerifyOwnerThread();
        long bytes = TextBytes(delta.Removed, delta.Inserted);
        if (bytes > MaximumTextBytes) throw new InvalidOperationException("The edit exceeds the text history limit.");
        RecordAcceptedEdit(owner, delta, canGroup, bytes);
    }

    internal void RecordSilently(TextBox owner, TextEditDelta delta, bool canGroup)
    {
        VerifyOwnerThread();
        long bytes = TextBytes(delta.Removed, delta.Inserted);
        if (bytes > MaximumTextBytes) { ClearSilently(); return; }
        RecordAcceptedEdit(owner, delta, canGroup, bytes);
    }

    private void RecordAcceptedEdit(Control owner, TextEditDelta delta, bool canGroup, long bytes)
    {
        if (_undoCount < _groups.Count)
        {
            for (int i = _undoCount; i < _groups.Count; i++)
                _retainedTextBytes -= _groups[i].TextBytes;
            _groups.RemoveRange(_undoCount, _groups.Count - _undoCount);
        }
        bool merge = canGroup && _undoCount > 0 &&
            _groups[^1].Owner.TryGetTarget(out Control? last) && ReferenceEquals(last, owner) &&
            _groups[^1].TextBytes + bytes <= MaximumTextBytes;
        EditGroup group = merge ? _groups[^1] : new EditGroup(owner);
        group.Deltas.Add(delta);
        group.TextBytes += bytes;
        if (!merge) _groups.Add(group);
        _retainedTextBytes += bytes;
        _undoCount = _groups.Count;
        Trim();
        AdvanceMutationGeneration();
    }

    private static void Apply(Control owner, EditGroup group, bool undo)
    {
        if (owner is TextEditor editor) editor.ApplyHistory(group, undo);
        else if (owner is TextBox textBox) textBox.ApplyHistory(group, undo);
    }

    internal void PublishChanged() { VerifyOwnerThread(); _changed?.Invoke(this, EventArgs.Empty); }

    private long AdvanceMutationGeneration()
    {
        unchecked { return ++_mutationGeneration; }
    }

    private void Trim()
    {
        while (_groups.Count > MaximumGroups || _retainedTextBytes > MaximumTextBytes)
        {
            _retainedTextBytes -= _groups[0].TextBytes;
            _groups.RemoveAt(0);
            _undoCount = Math.Max(0, _undoCount - 1);
        }
    }

    private static long TextBytes(string removed, string inserted) => checked(((long)removed.Length + inserted.Length) * sizeof(char));

    private void VerifyOwnerThread()
    {
        int? ownerThreadId = _owner is null ? _ownerThreadId : _owner.OwnerThreadId;
        if (ownerThreadId is int owner && owner != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("UndoHistory can only be accessed from its owning thread.");
    }
}

internal sealed class EditGroup(Control owner)
{
    internal WeakReference<Control> Owner { get; } = new(owner);
    internal List<TextEditDelta> Deltas { get; } = [];
    internal long TextBytes { get; set; }
    internal int BeforeAnchor => Deltas[0].BeforeAnchor;
    internal int BeforeCaret => Deltas[0].BeforeCaret;
    internal int AfterAnchor => Deltas[^1].AfterAnchor;
    internal int AfterCaret => Deltas[^1].AfterCaret;

    internal string ApplyToText(string text, bool undo)
    {
        if (undo)
        {
            for (int i = Deltas.Count - 1; i >= 0; i--)
            {
                TextEditDelta delta = Deltas[i];
                text = text.Remove(delta.Offset, delta.Inserted.Length).Insert(delta.Offset, delta.Removed);
            }
        }
        else
        {
            foreach (TextEditDelta delta in Deltas)
                text = text.Remove(delta.Offset, delta.Removed.Length).Insert(delta.Offset, delta.Inserted);
        }
        return text;
    }
}

internal readonly record struct TextEditDelta(int Offset, string Removed, string Inserted,
    int BeforeAnchor, int BeforeCaret, int AfterAnchor, int AfterCaret);
