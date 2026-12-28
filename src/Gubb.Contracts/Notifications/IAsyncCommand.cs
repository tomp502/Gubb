using System.Threading.Tasks;

namespace Gubb.Notifications;

/// <summary>Executes a command and lets the caller await its completion.</summary>
/// <remarks>
/// The synchronous <see cref="System.Windows.Input.ICommand.Execute(object?)"/> entry point is
/// intended for UI dispatch and requires a dispatching <see cref="System.Threading.SynchronizationContext"/>.
/// Direct callers can await <see cref="ExecuteAsync(object?)"/> instead. Refusal returns
/// <see langword="false"/>; faults and cancellation propagate to the awaiting caller.
/// </remarks>
public interface IAsyncCommand : System.Windows.Input.ICommand
{
    /// <summary>Runs the command when it can execute.</summary>
    /// <param name="parameter">The command parameter, if the command accepts one.</param>
    /// <returns><see langword="true"/> if the command ran to completion; otherwise, <see langword="false"/> when it could not start.</returns>
    Task<bool> ExecuteAsync(object? parameter = null);
}
