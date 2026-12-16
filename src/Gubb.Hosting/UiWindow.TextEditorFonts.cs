using Gubb.Controls;
using Gubb.Styling;

namespace Gubb.Hosting;

public sealed partial class UiWindow
{
    /// <summary>Gets the canonical TextEditor font families supported by this window's current renderer.</summary>
    /// <remarks>The returned snapshot does not reserve renderer resources or promise glyph coverage for every script.</remarks>
    public IReadOnlyList<string> GetSupportedTextEditorFontFamilies()
    {
        VerifyOpen();
        using var operation = EnterOperation();
        IUiRenderSession session = _renderSession ?? throw new InvalidOperationException("The window has no active text renderer.");
        return Array.AsReadOnly(session.GetSupportedTextEditorFontFamilies().ToArray());
    }

    /// <summary>Changes the local font-family request for an editor attached to this window when its renderer can prepare it.</summary>
    /// <remarks>Pass one canonical family name from <see cref="GetSupportedTextEditorFontFamilies"/>. A successful change does not imply focus or reserve future face capacity.</remarks>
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
        string? canonical = session.GetSupportedTextEditorFontFamilies()
            .FirstOrDefault(name => name.Equals(family, StringComparison.OrdinalIgnoreCase));
        if (canonical is null)
        {
            error = $"The current renderer does not report '{family}' as an available TextEditor font family.";
            return false;
        }

        coordinator.EnsureCurrentForOwner();
        if (_state != UiWindowState.Open || !ReferenceEquals(_coordinator, coordinator) ||
            !ReferenceEquals(_renderSession, session) || !IsCurrentEditor(editor, coordinator))
        {
            error = "The TextEditor or its renderer changed while current styles were being resolved.";
            return false;
        }

        bool needsBold = editor.StyledBoldRunsForLayout is { Count: > 0 };
        if (!session.TryPrepareTextEditorFontFamily(canonical, editor.FontSize, editor.FontWeight, needsBold, out error))
            return false;

        if (_state != UiWindowState.Open || !ReferenceEquals(_coordinator, coordinator) ||
            !ReferenceEquals(_renderSession, session) || !IsCurrentEditor(editor, coordinator))
        {
            error = "The TextEditor or its renderer changed while the font family was being prepared.";
            return false;
        }

        // Quote the single canonical name so punctuation is not interpreted as a family-list fallback.
        editor.LocalStyle.Set(StyleProperties.FontFamily, $"\"{canonical}\"");
        error = null;
        return true;
    }

    private bool IsCurrentEditor(TextEditor editor, ControlCoordinator? coordinator) =>
        coordinator is not null && editor.IsAttached && !editor.IsDetaching && coordinator.IsInRootForOwner(editor);
}
