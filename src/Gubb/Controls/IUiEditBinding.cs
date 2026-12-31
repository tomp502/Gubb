using System.Diagnostics.CodeAnalysis;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>Owns the bindings of a view and checks pending edits before the application saves.</summary>
public interface IUiEditBinding : IDisposable
{
    /// <summary>Whether an editor has unaccepted input, an active grid edit or a conflict.</summary>
    /// <remarks>This checks known edits only. A repeated view may still be missing a row after a failed collection update, so Save must call <see cref="TryCommitEdits"/>.</remarks>
    bool HasPendingEdits { get; }

    /// <summary>Commits current edits in form order, stopping at the first problem.</summary>
    /// <param name="error">Null on success. Otherwise, identifies the editor or owning view and explains the problem.</param>
    /// <returns><see langword="true"/> if every edit was accepted.
    /// Returns <see langword="false"/> if an editor refused an edit or the view is no longer current.</returns>
    /// <remarks>
    /// Call on the owning thread whenever Save is requested, even when <see cref="HasPendingEdits"/> is false.
    /// Earlier accepted edits remain applied after a later refusal.
    /// The application still validates the model and decides whether to persist it.
    /// </remarks>
    bool TryCommitEdits([NotNullWhen(false)] out UiEditError? error);
}

/// <summary>Reports whether generated child edits still describe the current form.</summary>
[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public interface IGeneratedEditReadiness
{
    /// <summary>Whether all scopes are bound and repeated rows match their current sources.</summary>
    bool IsReady { get; }
}

/// <summary>The first editor that needs attention and a message for the user.</summary>
/// <param name="Control">The editor or grid, or the owning view if its bindings changed during the check.</param>
/// <param name="Message">An explanation of the refusal.</param>
public sealed record UiEditError(UiElement Control, string Message);

/// <summary>One ordered edit registered by the generated form code.</summary>
[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public sealed record GeneratedEdit(int Index, string Group, string? Name, UiElement Control, IDisposable Binding)
{
    /// <summary>Checks for unfinished input without committing it.</summary>
    public bool Pending => !Control.IsDisposed && (Binding switch
    {
        UiTextDraftBinding draft => draft.IsDirty || draft.HasConflict,
        IUiEditBinding child => child.HasPendingEdits,
        _ when Control is DataGrid grid => grid.HasPendingEdit,
        _ => throw new InvalidOperationException("An edit requires a text draft, child view or grid.")
    });

    /// <summary>Whether a nested binding still describes its model and current children.</summary>
    public bool IsReady => Control.IsDisposed || Binding is not IGeneratedEditReadiness readiness || readiness.IsReady;

    private UiEditError? Commit()
    {
        if (Binding is IUiEditBinding child)
            return child.TryCommitEdits(out var error) ? null : error;

        if (!Pending)
            return null;

        if (Binding is UiTextDraftBinding draft)
        {
            if (draft.TryCommit())
                return null;

            string message = draft.HasConflict
                ? "The value changed elsewhere. Cancel the edit or restore the original value."
                : draft.ValidationError ?? "Check the edited value and try again.";
            return new(Control, message);
        }

        if (Control is DataGrid grid && !grid.TryCommitEdit())
            return new(Control, "Finish editing the current cell before saving.");

        return null;
    }

    /// <summary>Checks edits in authored order and verifies that later callbacks left earlier editors ready.</summary>
    public static bool TryCommitEdits(IReadOnlyList<GeneratedEdit> edits, UiElement owner, Func<bool> current,
        [NotNullWhen(false)] out UiEditError? error)
    {
        foreach (var edit in edits)
        {
            if (edit.Control.IsDisposed)
                continue;

            // A failed repeat can have no dirty editors and still be missing a row.
            error = edit.Commit();
            if (!current() || edit.Control.IsDisposed)
                error = new(owner, "The form changed during the check. Check the edits again.");
            if (error is not null)
                return false;
        }

        // A later setter may edit an earlier field. Leave that input for the next explicit Save.
        foreach (var edit in edits)
        {
            if (edit.Control.IsDisposed)
                continue;

            bool staleRows = !edit.IsReady;
            bool pending = !staleRows && edit.Pending;
            if (!current())
                error = new(owner, "The form changed during the check. Check the edits again.");
            else if (staleRows)
                error = new(edit.Control, "The items changed while saving. Check the current rows.");
            else if (pending)
                error = new(edit.Control, "An edit changed while saving. Check the current value.");
            else
                continue;

            return false;
        }

        error = null;
        return true;
    }
}
