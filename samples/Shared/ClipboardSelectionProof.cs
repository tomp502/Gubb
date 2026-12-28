using Gubb.Controls;
using Gubb.Hosting;

namespace Gubb.Playground.Shared;

internal sealed class ClipboardSelectionProof
{
    private readonly UiWindow _window;
    private readonly string _originalText;
    private readonly string _replacementText;
    private readonly string _scope;
    private readonly Label _status;
    private readonly Func<bool> _isCurrent;
    private string? _copiedSelection;
    private int _verificationRevision;

    internal ClipboardSelectionProof(UiWindow window, string originalText, string replacementText,
        string scope, Label status, Func<bool> isCurrent)
    {
        _window = window;
        _originalText = originalText;
        _replacementText = replacementText;
        _scope = scope;
        _status = status;
        _isCurrent = isCurrent;
    }

    internal void Observe(string text, int selectionStart, int selectionLength, bool allowWholeOriginalSelection = false)
    {
        if (text == _originalText && selectionLength > 0 &&
            (selectionLength < text.Length || allowWholeOriginalSelection) &&
            selectionStart >= 0 && selectionStart + selectionLength <= text.Length)
        {
            _copiedSelection = text.Substring(selectionStart, selectionLength);
            return;
        }

        if (text == _replacementText && selectionLength == text.Length && selectionStart == 0)
        {
            VerifyPasteReadyClipboard();
            return;
        }

        bool replacementPrefix = text.Length > 0 && _replacementText.StartsWith(text, StringComparison.Ordinal);
        if (text != _originalText && !replacementPrefix)
            _copiedSelection = null;
    }

    private void VerifyPasteReadyClipboard()
    {
        string? expectedSelection = _copiedSelection;
        _copiedSelection = null;
        int revision = ++_verificationRevision;
        _status.Text = "Clipboard check pending.";

        if (expectedSelection is null)
        {
            _status.Text = $"Clipboard check refused for {_scope}.";
            return;
        }

        int ownerThread = Environment.CurrentManagedThreadId;
        UiPostHandle posts = _window.Posts;
        _ = ReadClipboardAsync(ownerThread, posts, expectedSelection, revision);
    }

    private async Task ReadClipboardAsync(int ownerThread, UiPostHandle posts,
        string expectedSelection, int revision)
    {
        ClipboardReadResult result;
        try
        {
            result = await _window.Clipboard.ReadTextAsync().ConfigureAwait(false);
        }
        catch
        {
            result = new(ClipboardStatus.Failed);
        }

        void Finish()
        {
            if (revision != _verificationRevision || !_isCurrent() || _window.State != UiWindowState.Open)
                return;

            _status.Text = result.Status == ClipboardStatus.Success && result.Text == expectedSelection
                ? $"Clipboard check succeeded for {_scope}."
                : $"Clipboard check refused for {_scope}.";
        }

        if (Environment.CurrentManagedThreadId == ownerThread)
        {
            Finish();
            return;
        }

        posts.TryPost(Finish);
    }
}
