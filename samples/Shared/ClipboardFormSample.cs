using System.ComponentModel;
using System.Globalization;
using System.Text;
using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Layout;
using Gubb.Ui;

namespace Gubb.Playground.Shared;

internal sealed class ClipboardFormSample : IDisposable
{
    private const string Fixture = "café £ - punctuation: !?; (Latin text)\nSecond line with commas, stops, and apostrophes.";
    internal const string ShortcutProofSentinel = "GubbTest clipboard sentinel 1188.";
    internal const string ShortcutCopyPayload = "Gubb clipboard Copy payload 1188.";
    internal const string ShortcutCutPayload = "Gubb clipboard Cut payload 1188.";
    private readonly UiRoot _root = new();
    private readonly TextBox _editor;
    private readonly Button? _seedShortcutSentinel;
    private readonly Button? _restoreShortcutSentinel;
    private readonly Label _status = new()
    {
        Id = "clipboard-status",
        Text = "Copy submits text to the system clipboard; Paste reads its current text."
    };
    private readonly Label _output = new() { Id = "clipboard-result", Text = "Last successful paste: (none)" };
    private CancellationTokenSource? _readCancellation;
    private int _ownerThread;
    private string _lastSuccessfulPayload = string.Empty;
    private string? _knownClipboardTextToRestore;
    private bool _shortcutSentinelVerificationPending;
    private bool _clipboardRestoreVerificationPending;

    internal UiRoot Root => _root;
    internal IReadOnlyList<ControlPlacement> Placements { get; }
    internal string LastSuccessfulPayload => _lastSuccessfulPayload;

    internal ClipboardFormSample(bool shortcutProof = false, bool seedShortcutSentinel = false)
    {
        _editor = new TextBox
        {
            Id = "clipboard-editor",
            Text = shortcutProof ? ShortcutCopyPayload : "Editable ASCII text with punctuation for Copy."
        };
        var seed = new Button("Seed ASCII");
        var empty = new Button("Empty") { Id = "clipboard-empty" };
        var fixture = new Button("Copy fixture");
        var editorSized = new Button("Copy editor-sized");
        var copy = new Button("Copy") { Id = "clipboard-copy" };
        var paste = new Button("Paste") { Id = "clipboard-paste" };
        var cancelPaste = new Button("Cancel paste");
        _restoreShortcutSentinel = shortcutProof ? new Button("Restore clipboard sentinel") { Id = "clipboard-restore" } : null;
        _seedShortcutSentinel = seedShortcutSentinel
            ? new Button("Seed clipboard sentinel") { Id = "clipboard-seed-sentinel" }
            : null;
        Button? verifyCopy = shortcutProof ? new Button("Verify Copy") { Id = "clipboard-verify-copy" } : null;
        Button? verifyCut = shortcutProof ? new Button("Verify Cut / arm Paste") { Id = "clipboard-verify-cut" } : null;
        Button? verifyPaste = shortcutProof ? new Button("Verify Paste") { Id = "clipboard-verify-paste" } : null;
        seed.Click += (_, _) => _editor.Text = "Editable ASCII text with punctuation for Copy.";
        empty.Click += (_, _) => _editor.Text = string.Empty;
        fixture.Click += (_, _) => CopyText(Fixture);
        editorSized.Click += (_, _) => CopyText(CreateEditorSizedText());
        copy.Click += (_, _) => CopyText();
        paste.Click += (_, _) => ReadText();
        cancelPaste.Click += (_, _) => CancelRead();
        if (_restoreShortcutSentinel is not null) _restoreShortcutSentinel.Click += (_, _) => RestoreKnownClipboard();
        if (_seedShortcutSentinel is not null)
            _seedShortcutSentinel.Click += (_, _) => SeedShortcutSentinel();
        if (verifyCopy is not null) verifyCopy.Click += (_, _) => _ = VerifyClipboardAsync(ShortcutCopyPayload, "Copy");
        if (verifyCut is not null) verifyCut.Click += (_, _) => _ = VerifyClipboardAsync(ShortcutCutPayload, "Cut");
        if (verifyPaste is not null) verifyPaste.Click += (_, _) => _ = VerifyClipboardAsync(ShortcutCutPayload, "Paste");

        _root.AddChild(_editor);
        _root.AddChild(seed);
        _root.AddChild(empty);
        _root.AddChild(fixture);
        _root.AddChild(editorSized);
        _root.AddChild(copy);
        _root.AddChild(paste);
        _root.AddChild(_status);
        _root.AddChild(_output);
        _root.AddChild(cancelPaste);
        if (_restoreShortcutSentinel is not null) _root.AddChild(_restoreShortcutSentinel);
        if (_seedShortcutSentinel is not null) _root.AddChild(_seedShortcutSentinel);
        if (verifyCopy is not null) _root.AddChild(verifyCopy);
        if (verifyCut is not null) _root.AddChild(verifyCut);
        if (verifyPaste is not null) _root.AddChild(verifyPaste);
        var placements = new List<ControlPlacement>
        {
            new(_editor, new LogicalBounds(24, 24, 720, 56)),
            new(seed, new LogicalBounds(24, 96, 112, 40)),
            new(empty, new LogicalBounds(144, 96, 92, 40)),
            new(copy, new LogicalBounds(244, 96, 104, 40)),
            new(paste, new LogicalBounds(356, 96, 104, 40)),
            new(fixture, new LogicalBounds(24, 148, 144, 40)),
            new(editorSized, new LogicalBounds(176, 148, 184, 40)),
            new(cancelPaste, new LogicalBounds(368, 148, 136, 40)),
            new(_status, new LogicalBounds(24, 204, 720, 42)),
            new(_output, new LogicalBounds(24, 260, 720, 140))
        };
        if (_restoreShortcutSentinel is not null)
            placements.Add(new(_restoreShortcutSentinel, new LogicalBounds(512, 148, 208, 40)));
        if (verifyCopy is not null)
            placements.Add(new(verifyCopy, new LogicalBounds(24, 420, 132, 40)));
        if (verifyCut is not null)
            placements.Add(new(verifyCut, new LogicalBounds(164, 420, 188, 40)));
        if (verifyPaste is not null)
            placements.Add(new(verifyPaste, new LogicalBounds(360, 420, 132, 40)));
        if (_seedShortcutSentinel is not null)
            placements.Add(new(_seedShortcutSentinel, new LogicalBounds(468, 96, 208, 40)));
        Placements = Array.AsReadOnly<ControlPlacement>(placements.ToArray());
    }

    private void CopyText()
        => CopyText(_editor.Text);

    private void CopyText(string text)
    {
        UiWindow window = _window!;
        ClipboardWriteResult result = window.Clipboard.WriteText(text);
        if (window.State != UiWindowState.Open) return;
        _status.Text = result.Status == ClipboardStatus.Success
            ? AppendDetail("Copy: Submitted", result.Detail)
            : FormatStatus("Copy", result.Status, result.Detail);
    }

    private UiWindow? _window;

    internal void Bind(UiWindow window)
    {
        _window = window;
        _ownerThread = Environment.CurrentManagedThreadId;
    }

    internal void BeginShortcutProof()
        => BeginShortcutProof(verifySentinel: true);

    private void BeginShortcutProof(bool verifySentinel)
    {
        UiWindow window = _window ?? throw new InvalidOperationException("The clipboard proof window is not open.");
        window.CloseRequested += RestoreKnownClipboardOnClose;
        if (verifySentinel)
            _ = VerifyShortcutProofSentinelAsync(window, window.Posts);
    }

    private void SeedShortcutSentinel()
    {
        if (_window is not { State: UiWindowState.Open } window || _seedShortcutSentinel is null)
            return;

        if (_shortcutSentinelVerificationPending)
        {
            _seedShortcutSentinel.IsEnabled = false;
            _ = VerifyShortcutProofSentinelAsync(window, window.Posts);
            return;
        }

        ClipboardWriteResult result = window.Clipboard.WriteText(ShortcutProofSentinel);
        if (result.Status != ClipboardStatus.Success)
        {
            _status.Text = "Clipboard shortcut proof: sentinel could not be seeded.";
            return;
        }

        _knownClipboardTextToRestore = ShortcutProofSentinel;
        _shortcutSentinelVerificationPending = true;
        _seedShortcutSentinel.Caption = "Verify clipboard sentinel";
        _status.Text = "Clipboard shortcut proof: sentinel submitted; click again to verify.";
        BeginShortcutProof(verifySentinel: false);
    }

    private async Task VerifyShortcutProofSentinelAsync(UiWindow window, UiPostHandle posts)
    {
        ClipboardReadResult result;
        try
        {
            result = await window.Clipboard.ReadTextAsync().ConfigureAwait(false);
        }
        catch
        {
            result = new(ClipboardStatus.Failed);
        }

        void Finish()
        {
            if (!ReferenceEquals(_window, window) || window.State != UiWindowState.Open) return;
            if (result.Status == ClipboardStatus.Success && result.Text == ShortcutProofSentinel)
            {
                _knownClipboardTextToRestore = ShortcutProofSentinel;
                _shortcutSentinelVerificationPending = false;
                _status.Text = "Clipboard shortcut proof: armed.";
            }
            else
            {
                // Never expose an unknown clipboard value in the UI or test receipt.
                if (_shortcutSentinelVerificationPending && _seedShortcutSentinel is not null)
                    _seedShortcutSentinel.IsEnabled = true;
                _status.Text = "Clipboard shortcut proof: refused; set the documented sentinel.";
            }
        }

        if (Environment.CurrentManagedThreadId == _ownerThread) Finish();
        else posts.TryPost(Finish);
    }

    private async Task VerifyClipboardAsync(string expectedText, string operation)
    {
        if (_window is not { } window) return;
        UiPostHandle posts = window.Posts;
        ClipboardReadResult result;
        try { result = await window.Clipboard.ReadTextAsync().ConfigureAwait(false); }
        catch { result = new(ClipboardStatus.Failed); }

        void Finish()
        {
            if (!ReferenceEquals(_window, window) || window.State != UiWindowState.Open) return;
            _status.Text = result.Status == ClipboardStatus.Success && result.Text == expectedText
                ? $"Clipboard shortcut proof: {operation} verified."
                : $"Clipboard shortcut proof: {operation} mismatch or unavailable.";
        }

        if (Environment.CurrentManagedThreadId == _ownerThread) Finish();
        else posts.TryPost(Finish);
    }

    private void RestoreKnownClipboard()
    {
        if (_clipboardRestoreVerificationPending)
        {
            if (_restoreShortcutSentinel is not null)
                _restoreShortcutSentinel.IsEnabled = false;
            _ = VerifyKnownClipboardRestorationAsync();
            return;
        }

        if (_window is not { } window || _knownClipboardTextToRestore is not { } knownText)
        {
            _status.Text = "Clipboard shortcut proof: restoration is not armed.";
            return;
        }

        ClipboardWriteResult write = window.Clipboard.WriteText(knownText);
        if (write.Status != ClipboardStatus.Success)
        {
            _status.Text = "Clipboard shortcut proof: restoration failed.";
            return;
        }

        _clipboardRestoreVerificationPending = true;
        if (_restoreShortcutSentinel is not null)
            _restoreShortcutSentinel.Caption = "Verify clipboard restoration";
        _status.Text = "Clipboard shortcut proof: restoration submitted; click again to verify.";
    }

    private async Task VerifyKnownClipboardRestorationAsync()
    {
        if (_window is not { } window || _knownClipboardTextToRestore is not { } knownText)
        {
            _status.Text = "Clipboard shortcut proof: restoration is not armed.";
            return;
        }

        UiPostHandle posts = window.Posts;
        ClipboardReadResult read;
        try { read = await window.Clipboard.ReadTextAsync().ConfigureAwait(false); }
        catch { read = new(ClipboardStatus.Failed); }

        void Finish()
        {
            if (!ReferenceEquals(_window, window) || window.State != UiWindowState.Open) return;
            if (read.Status == ClipboardStatus.Success && read.Text == knownText)
            {
                _knownClipboardTextToRestore = null;
                _clipboardRestoreVerificationPending = false;
                if (_restoreShortcutSentinel is not null)
                {
                    _restoreShortcutSentinel.Caption = "Restore clipboard sentinel";
                    _restoreShortcutSentinel.IsEnabled = true;
                }
                _status.Text = "Clipboard shortcut proof: restored.";
            }
            else
            {
                if (_restoreShortcutSentinel is not null)
                    _restoreShortcutSentinel.IsEnabled = true;
                _status.Text = "Clipboard shortcut proof: restoration could not be verified.";
            }
        }

        if (Environment.CurrentManagedThreadId == _ownerThread) Finish();
        else posts.TryPost(Finish);
    }

    private void RestoreKnownClipboardOnClose(object? sender, CancelEventArgs args)
    {
        if (_window is not { } window || _knownClipboardTextToRestore is not { } knownText) return;
        ClipboardWriteResult result = window.Clipboard.WriteText(knownText);
        _knownClipboardTextToRestore = result.Status == ClipboardStatus.Success ? null : knownText;
        if (result.Status == ClipboardStatus.Success)
            _status.Text = "Clipboard shortcut proof: close restoration submitted but unverified.";
        else
        {
            _status.Text = "Clipboard shortcut proof: restoration failed during close.";
            Console.Error.WriteLine("GubbTest clipboard shortcut proof: restoration failed during close.");
        }
    }

    private void ReadText()
    {
        UiWindow window = _window!;
        UiPostHandle posts = window.Posts;
        var cancellation = new CancellationTokenSource();
        using CancellationTokenSource? previous = _readCancellation;
        _readCancellation = cancellation;
        previous?.Cancel();
        _status.Text = "Paste: Reading";
        _ = CompleteReadAsync(window, posts, cancellation);
    }

    private void CancelRead()
    {
        using CancellationTokenSource? cancellation = _readCancellation;
        if (cancellation is null) return;
        _readCancellation = null;
        _status.Text = "Paste: Cancelled";
        cancellation.Cancel();
    }

    private async Task CompleteReadAsync(UiWindow window, UiPostHandle posts,
        CancellationTokenSource cancellation)
    {
        ClipboardReadResult result;
        try
        {
            result = await window.Clipboard.ReadTextAsync(cancellation.Token).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            result = new(ClipboardStatus.Failed, Detail: error.Message);
        }

        void Finish()
        {
            if (!ReferenceEquals(_readCancellation, cancellation)) return;
            _readCancellation = null;
            cancellation.Dispose();
            if (!ReferenceEquals(_window, window) || window.State != UiWindowState.Open) return;
            _status.Text = FormatStatus("Paste", result.Status, result.Detail);
            if (result.Status != ClipboardStatus.Success || result.Text is null) return;
            _lastSuccessfulPayload = result.Text;
            _output.Text = FormatPayload(result.Text);
        }

        if (Environment.CurrentManagedThreadId == _ownerThread) Finish();
        // The owner retires the source even if a post is refused or discarded.
        else posts.TryPost(Finish);
    }

    private static string FormatStatus(string operation, ClipboardStatus status, string? detail) =>
        AppendDetail($"{operation}: {status}", detail);

    private static string AppendDetail(string text, string? detail)
    {
        if (string.IsNullOrWhiteSpace(detail)) return text;
        string singleLine = detail.Replace('\r', ' ').Replace('\n', ' ');
        if (singleLine.Length > 100) singleLine = singleLine[..100] + "...";
        return $"{text} - {singleLine}";
    }

    private static string FormatPayload(string text)
    {
        var preview = new StringBuilder();
        int count = 0, utf16Units = 0, offset = 0;
        bool truncated = false;
        while (offset < text.Length)
        {
            int elementLength = StringInfo.GetNextTextElementLength(text.AsSpan(offset));
            if (count == 96 || utf16Units + elementLength > 160)
            {
                truncated = true;
                break;
            }
            preview.Append(Escape(text.AsSpan(offset, elementLength)));
            offset += elementLength;
            utf16Units += elementLength;
            count++;
        }
        if (truncated) preview.Append("...");
        int bytes = Encoding.UTF8.GetByteCount(text);
        return $"Last successful paste ({text.Length} UTF-16 units, {bytes} UTF-8 bytes): {preview}";
    }

    private static string Escape(ReadOnlySpan<char> text)
    {
        var escaped = new StringBuilder(text.Length);
        foreach (char character in text)
        {
            switch (character)
            {
                case '\r': escaped.Append("\\r"); break;
                case '\n': escaped.Append("\\n"); break;
                case '\t': escaped.Append("\\t"); break;
                case '\u2028': escaped.Append("\\u2028"); break;
                case '\u2029': escaped.Append("\\u2029"); break;
                default:
                    if (char.IsControl(character)) escaped.Append($"\\u{(int)character:X4}");
                    else escaped.Append(character);
                    break;
            }
        }
        return escaped.ToString();
    }

    private static string CreateEditorSizedText() => string.Join('\n',
        Enumerable.Range(1, 160).Select(line => $"Line {line:D3}: Latin clipboard text with punctuation, cafe pounds, and several words."));

    public void Dispose()
    {
        _window = null;
        using CancellationTokenSource? cancellation = _readCancellation;
        _readCancellation = null;
        cancellation?.Cancel();
        _root.Dispose();
    }
}
