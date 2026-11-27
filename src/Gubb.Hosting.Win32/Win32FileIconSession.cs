using System.Threading.Channels;
using Gubb.Assets;
using Gubb.Hosting;

namespace Gubb.Hosting.Win32;

internal sealed class Win32FileIconSession : IUiNativeFileIconSession
{
    private readonly object _gate = new();
    private bool _disposed;

    public void RequestFolderIcon(Action<DecodedRasterImage?> completed)
    {
        ArgumentNullException.ThrowIfNull(completed);
        if (!IsAlive()) return;
        if (!Win32ShellIconWorker.TryQueue(() => Win32ShellIcon.GetFolderIcon(), completed, IsAlive))
            SafeComplete(completed, null);
    }

    public void RequestFileIcon(string? extension, Action<DecodedRasterImage?> completed)
    {
        ArgumentNullException.ThrowIfNull(completed);
        string? identity = NormaliseExtension(extension);
        if (identity is null) { SafeComplete(completed, null); return; }
        if (!IsAlive()) return;
        if (!Win32ShellIconWorker.TryQueue(() => Win32ShellIcon.GetFileIcon(identity), completed, IsAlive))
            SafeComplete(completed, null);
    }

    private static void SafeComplete(Action<DecodedRasterImage?> callback, DecodedRasterImage? image)
    {
        try { callback(image); }
        catch { }
    }

    private bool IsAlive()
    {
        lock (_gate) return !_disposed;
    }

    private static string? NormaliseExtension(string? extension)
    {
        if (string.IsNullOrWhiteSpace(extension)) return null;
        string value = extension.Trim();
        if (value.Length is < 2 or > 64 || value[0] != '.') return null;
        for (int i = 1; i < value.Length; i++)
        {
            char c = value[i];
            if (!(char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '+' or '-')) return null;
        }
        return value.ToLowerInvariant();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
        }
    }
}

internal static class Win32ShellIconWorker
{
    private const int QueueLimit = 128;
    private static readonly Channel<Action<bool>> Queue = Channel.CreateBounded<Action<bool>>(new BoundedChannelOptions(QueueLimit)
    {
        SingleReader = true,
        SingleWriter = false,
        FullMode = BoundedChannelFullMode.Wait
    });
    private static readonly Task Worker = Task.Factory.StartNew(Run, CancellationToken.None,
        TaskCreationOptions.LongRunning, TaskScheduler.Default);

    internal static bool TryQueue<T>(Func<T> lookup, Action<T> completed, Func<bool> shouldRun)
    {
        _ = Worker;
        return Queue.Writer.TryWrite(comAvailable =>
        {
            try { if (!shouldRun()) return; }
            catch { return; }
            if (!comAvailable)
            {
                try { completed(default!); }
                catch { }
                return;
            }
            T value;
            try { value = lookup(); }
            catch { value = default!; }
            try { completed(value); }
            catch { }
        });
    }

    private static void Run()
    {
        int result = CoInitializeEx(0, 0); // COINIT_MULTITHREADED
        bool comInitialised = result >= 0;
        try
        {
            while (Queue.Reader.WaitToReadAsync().AsTask().GetAwaiter().GetResult())
                while (Queue.Reader.TryRead(out Action<bool>? work)) work(comInitialised);
        }
        finally { if (comInitialised) CoUninitialize(); }
    }

    [System.Runtime.InteropServices.DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoInitializeEx(nint reserved, uint coInit);
    [System.Runtime.InteropServices.DllImport("ole32.dll", ExactSpelling = true)]
    private static extern void CoUninitialize();
}
