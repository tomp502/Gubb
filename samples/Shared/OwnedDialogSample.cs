using Gubb.Controls;
using Gubb.Styling;
using Gubb.Playground.Shared;

namespace Gubb.Playground;

internal sealed class OwnedDialogSample
{
    private readonly TextBox ownerText = new() { Text = "The owner remains editable while the dialog is open" };
    private readonly Button open = new("Open dialog");
    private readonly Button read = new("Read owner text");
    private readonly Label status = new() { Text = "Open a dialog, then accept, cancel or close it.", FontSize = 18 };
    private bool openRequested;
    private int completions;

    internal OwnedDialogSample()
    {
        open.Click += (_, _) => { openRequested = true; OpenRequested?.Invoke(); };
        read.Click += (_, _) => status.Text = ownerText.Text;
        Placements = Layout(new LogicalBounds(0, 0, 800, 500));
    }

    internal IReadOnlyList<ControlPlacement> Placements { get; }
    internal event Action? OpenRequested;
    internal Control SpaceTarget => open;
    internal bool TakeOpenRequest() { bool requested = openRequested; openRequested = false; return requested; }
    internal Dialog CreateDialog() => new();
    internal IReadOnlyList<ControlPlacement> Layout(LogicalBounds viewport) =>
    [
        new(ownerText, new(24, 24, Math.Max(0, viewport.Width - 48), 52)),
        new(open, new(24, 96, 200, 48)),
        new(read, new(248, 96, 220, 48)),
        new(status, new(24, 168, Math.Max(0, viewport.Width - 48), 72))
    ];

    internal void Complete(Result result, bool ownerAlive)
    {
        string text = result.Kind == OutcomeKind.Accepted ? $"Accepted: {result.Value}" : $"Cancelled: {result.Kind}";
        Console.WriteLine($"Dialog completion {++completions}: {text}; owner alive: {ownerAlive}.");
        if (ownerAlive) status.Text = text;
    }

    internal enum OutcomeKind { Accepted, Cancelled, UserClosed, OwnerClosed }
    internal sealed record Result(OutcomeKind Kind, string? Value);

    internal sealed class Dialog
    {
        private readonly TextBox text = new() { Text = "A copied dialog result" };
        private readonly Button accept = new("Accept");
        private readonly Button cancel = new("Cancel");
        private readonly Label hint = new() { Text = "Edit printable ASCII. Accept copies the value; Cancel discards it.", FontSize = 18 };

        internal Dialog()
        {
            accept.Click += (_, _) => TryComplete(OutcomeKind.Accepted, text.Text);
            cancel.Click += (_, _) => TryComplete(OutcomeKind.Cancelled);
            Placements = Layout(new LogicalBounds(0, 0, 800, 500));
        }

        internal IReadOnlyList<ControlPlacement> Placements { get; }
        internal Control SpaceTarget => accept;
        internal Result? Outcome { get; private set; }
        internal event Action? Completed;
        internal bool AcceptingInput => Outcome is null;
        internal bool TryComplete(OutcomeKind kind, string? value = null)
        {
            if (Outcome is not null) return false;
            Outcome = new Result(kind, kind == OutcomeKind.Accepted ? new string((value ?? "").AsSpan()) : null);
            Completed?.Invoke();
            return true;
        }
        internal void RequestOwnerClose() => TryComplete(OutcomeKind.OwnerClosed);
        internal IReadOnlyList<ControlPlacement> Layout(LogicalBounds viewport) =>
        [
            new(hint, new(24, 24, Math.Max(0, viewport.Width - 48), 48)),
            new(text, new(24, 88, Math.Max(0, viewport.Width - 48), 52)),
            new(accept, new(24, 164, 180, 48)),
            new(cancel, new(228, 164, 180, 48))
        ];
    }
}
