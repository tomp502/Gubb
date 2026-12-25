using Gubb.Controls;
using Gubb.Styling;

namespace Gubb.Hosting;

public sealed partial class UiWindow
{
    /// <summary>Gets the canonical TextEditor font families supported by this window's current renderer.</summary>
    /// <returns>A read-only snapshot of the renderer's canonical family names.</returns>
    /// <remarks>The returned snapshot does not reserve renderer resources or promise glyph coverage for every script.</remarks>
    /// <exception cref="InvalidOperationException">The window is not open or has no active text renderer.</exception>
    public IReadOnlyList<string> GetSupportedTextEditorFontFamilies()
    {
        VerifyOpen();
        using var operation = EnterOperation();
        IUiRenderSession session = _renderSession ?? throw new InvalidOperationException("The window has no active text renderer.");
        return Array.AsReadOnly(session.GetSupportedTextEditorFontFamilies().ToArray());
    }

    /// <summary>Changes the local font-family request for an attached editor when the current renderer can prepare it.</summary>
    /// <param name="editor">The TextEditor currently attached to this window.</param>
    /// <param name="family">One canonical family name from <see cref="GetSupportedTextEditorFontFamilies"/>.</param>
    /// <param name="error">Receives the preparation or current-style error when the method returns false, or null on success.</param>
    /// <returns><see langword="true"/> when the renderer prepared and the editor accepted the family request.</returns>
    /// <remarks>A successful change does not move keyboard focus or reserve renderer capacity for future font requests.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="editor"/> or <paramref name="family"/> is null.</exception>
    /// <exception cref="ObjectDisposedException"><paramref name="editor"/> is disposed.</exception>
    /// <exception cref="ArgumentException"><paramref name="editor"/> is not attached to this window.</exception>
    /// <exception cref="InvalidOperationException">The window is not open or the call is not on its owner thread.</exception>
    public bool TrySetTextEditorFontFamily(TextEditor editor, string family, out string? error)
    {
        ArgumentNullException.ThrowIfNull(editor);
        ArgumentNullException.ThrowIfNull(family);
        VerifyOpen();
        if (editor.IsDisposed) throw new ObjectDisposedException(nameof(editor));
        if (!IsCurrentEditor(editor, _coordinator))
            throw new ArgumentException("The TextEditor must be attached to this window.", nameof(editor));

        using var operation = EnterOperation();
        ControlCoordinator coordinator = _coordinator!;
        IUiRenderSession session = _renderSession ?? throw new InvalidOperationException("The window has no active text renderer.");
        coordinator.EnsureCurrentForOwner();
        if (_state != UiWindowState.Open || !ReferenceEquals(_coordinator, coordinator) ||
            !ReferenceEquals(_renderSession, session) || !IsCurrentEditor(editor, coordinator))
        {
            error = "The TextEditor or its renderer changed while current styles were being resolved.";
            return false;
        }

        bool needsBold = editor.HasStyledBoldRuns;
        if (!session.TryPrepareTextEditorFontFamily(family, editor.FontSize, editor.FontWeight, needsBold,
            out string? canonical, out error))
            return false;

        if (_state != UiWindowState.Open || !ReferenceEquals(_coordinator, coordinator) ||
            !ReferenceEquals(_renderSession, session) || !IsCurrentEditor(editor, coordinator))
        {
            error = "The TextEditor or its renderer changed while the font family was being prepared.";
            return false;
        }

        // Quote the single canonical name so punctuation is not interpreted as a family-list fallback.
        editor.LocalStyle.Set(StyleProperties.FontFamily, $"\"{canonical!}\"");
        error = null;
        return true;
    }

    private bool IsCurrentEditor(TextEditor editor, ControlCoordinator? coordinator) =>
        coordinator is not null && editor.IsAttached && !editor.IsDetaching && coordinator.IsInRootForOwner(editor);
}
