namespace Gubb.Demos;

internal static class DemoTiming
{
    internal static Task PauseAsync(TimeSpan duration, CancellationToken cancellationToken = default)
    {
        if (duration < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(duration));
        return Task.Delay(duration, cancellationToken);
    }
}
