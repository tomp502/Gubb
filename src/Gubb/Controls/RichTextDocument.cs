namespace Gubb.Controls;

internal sealed class RichTextDocumentSnapshot
{
    internal RichTextDocumentSnapshot(string text, IEnumerable<(int Start, int Length)> boldRuns)
    {
        Text = text ?? throw new ArgumentNullException(nameof(text));
        ArgumentNullException.ThrowIfNull(boldRuns);
        BoldRuns = Array.AsReadOnly(boldRuns.ToArray());
    }

    private RichTextDocumentSnapshot(string text, IReadOnlyList<(int Start, int Length)> immutableBoldRuns)
    { Text = text; BoldRuns = immutableBoldRuns; }

    internal static RichTextDocumentSnapshot FromImmutableRuns(string text, IReadOnlyList<(int Start, int Length)> immutableBoldRuns) =>
        new(text, immutableBoldRuns);

    internal string Text { get; }
    internal IReadOnlyList<(int Start, int Length)> BoldRuns { get; }
}

internal sealed record RichTextEditorState(
    RichTextDocumentSnapshot Document, int Anchor, int Caret, bool TypingBold, bool TypingBoldOverride);

internal sealed class RichTextHistory
{
    private const int MaximumEntries = 100;
    private const long MaximumBytes = 8L * 1024 * 1024;
    private readonly List<(RichTextEditorState Before, RichTextEditorState After, long Bytes)> _entries = [];
    private int _cursor;
    private long _retainedBytes;

    internal bool CanRecord(RichTextEditorState before, RichTextEditorState after) => EntryBytes(before, after) <= MaximumBytes;

    internal void Record(RichTextEditorState before, RichTextEditorState after)
    {
        long bytes = EntryBytes(before, after);
        if (bytes > MaximumBytes) throw new InvalidOperationException("The edit exceeds the rich-text history limit.");
        if (_cursor < _entries.Count)
        {
            for (int i = _cursor; i < _entries.Count; i++) _retainedBytes -= _entries[i].Bytes;
            _entries.RemoveRange(_cursor, _entries.Count - _cursor);
        }
        _entries.Add((before, after, bytes));
        _retainedBytes += bytes;
        _cursor = _entries.Count;
        while (_entries.Count > MaximumEntries || _retainedBytes > MaximumBytes)
        {
            _retainedBytes -= _entries[0].Bytes;
            _entries.RemoveAt(0);
            _cursor = Math.Max(0, _cursor - 1);
        }
    }

    internal bool TryUndo(out RichTextEditorState state)
    {
        if (_cursor == 0) { state = null!; return false; }
        state = _entries[--_cursor].Before;
        return true;
    }

    internal bool TryRedo(out RichTextEditorState state)
    {
        if (_cursor == _entries.Count) { state = null!; return false; }
        state = _entries[_cursor++].After;
        return true;
    }

    internal void Clear()
    {
        _entries.Clear();
        _cursor = 0;
        _retainedBytes = 0;
    }

    private static long EntryBytes(RichTextEditorState before, RichTextEditorState after) =>
        checked(((long)before.Document.Text.Length + after.Document.Text.Length) * sizeof(char) +
            ((long)before.Document.BoldRuns.Count + after.Document.BoldRuns.Count) * sizeof(int) * 2 + 3 * sizeof(int) * 2 + 2 * sizeof(bool));
}
