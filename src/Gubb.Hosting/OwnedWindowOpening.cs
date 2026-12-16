namespace Gubb.Hosting;

internal static class OwnedWindowOpening
{
    internal static TResult CreateAndOpen<TState, TResult>(Func<TState> create, Func<TState, TResult> open,
        Action<TState> dispose, string cleanupFailureMessage)
    {
        TState state = create();
        try
        {
            return open(state);
        }
        catch (Exception primary)
        {
            try
            {
                dispose(state);
            }
            catch (Exception cleanup)
            {
                throw new AggregateException(cleanupFailureMessage, primary, cleanup);
            }

            throw;
        }
    }
}
