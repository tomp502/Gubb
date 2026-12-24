namespace Gubb.Playground;

internal sealed partial class OwnedDialogSample
{
    internal enum OutcomeKind { Accepted, Cancelled, UserClosed, OwnerClosed }
    internal sealed record Result(OutcomeKind Kind, string? Value);
}
