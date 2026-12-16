using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using Gubb.Hosting;
using Gubb.Playground;

namespace Gubb.Playground.Win32;

internal enum OsAppearanceState { Light, Dark, NoPreference, Unavailable }

internal sealed class Win32AppearanceObserver : IDisposable
{
    private const string PersonalizePath = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string ThemesPath = @"Software\Microsoft\Windows\CurrentVersion\Themes";
    private const uint NotifyName = 0x00000001;
    private const uint NotifyLastSet = 0x00000004;
    private readonly UiPostHandle posts;
    private readonly Action<OsAppearanceState, string> report;
    private readonly object gate = new();
    private readonly ManualResetEvent stoppedEvent = new(false);
    private readonly Thread worker;
    private bool stopped;
    private bool workerEnded;
    private long generation;

    internal Win32AppearanceObserver(UiPostHandle posts, Action<OsAppearanceState, string> report)
    {
        this.posts = posts ?? throw new ArgumentNullException(nameof(posts));
        this.report = report ?? throw new ArgumentNullException(nameof(report));
        worker = new Thread(Work) { IsBackground = true, Name = "Gubb Win32 appearance observer" };
        try { worker.Start(); }
        catch { stoppedEvent.Dispose(); throw; }
    }

    private void Work()
    {
        try
        {
            using var changedEvent = new AutoResetEvent(false);
            using RegistryKey currentUser = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Default);
            while (!IsStopped())
            {
                using RegistryKey? key = OpenNearestWatchKey(currentUser, out string? failure);
                if (key is null)
                {
                    PublishUnavailable(failure ?? "Could not open a registry key for appearance notifications");
                    stoppedEvent.WaitOne();
                    return;
                }

                changedEvent.Reset();
                int result = RegNotifyChangeKeyValue(key.Handle, true, NotifyName | NotifyLastSet,
                    changedEvent.SafeWaitHandle, true);
                if (result != 0)
                {
                    PublishUnavailable($"RegNotifyChangeKeyValue failed: {new Win32Exception(result).Message}");
                    stoppedEvent.WaitOne();
                    return;
                }

                // Watch Themes, including its descendants, before reading Personalize.
                Publish(ReadAppearance());
                int signalled = WaitHandle.WaitAny([stoppedEvent, changedEvent]);
                if (signalled == 0) return;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException or Win32Exception)
        {
            PublishUnavailable(error.Message);
            stoppedEvent.WaitOne();
        }
        finally
        {
            lock (gate)
            {
                workerEnded = true;
                stoppedEvent.Dispose();
            }
        }
    }

    private static RegistryKey? OpenNearestWatchKey(RegistryKey currentUser, out string? failure)
    {
        string path = ThemesPath;
        failure = null;
        while (true)
        {
            try
            {
                RegistryKey? key = currentUser.OpenSubKey(path, writable: false);
                if (key is not null) return key;
                failure = $"Registry watch path '{path}' is missing";
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                failure = error.Message;
            }

            int separator = path.LastIndexOf('\\');
            if (separator < 0)
                return RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Default);
            path = path[..separator];
        }
    }

    private static (OsAppearanceState State, string Reason) ReadAppearance()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(PersonalizePath, writable: false);
            if (key is null) return (OsAppearanceState.Unavailable, "Personalize registry key is missing");
            if (!key.GetValueNames().Contains("AppsUseLightTheme", StringComparer.OrdinalIgnoreCase))
                return (OsAppearanceState.Unavailable, "AppsUseLightTheme registry value is missing");
            if (key.GetValueKind("AppsUseLightTheme") != RegistryValueKind.DWord ||
                key.GetValue("AppsUseLightTheme", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not int preference || preference is not (0 or 1))
                return (OsAppearanceState.Unavailable, "AppsUseLightTheme is malformed; expected DWORD 0 or 1");
            return (preference == 0 ? OsAppearanceState.Dark : OsAppearanceState.Light, "AppsUseLightTheme");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return (OsAppearanceState.Unavailable, error.Message);
        }
    }

    private void PublishUnavailable(string reason) => Publish(OsAppearanceState.Unavailable, reason);
    private void Publish((OsAppearanceState State, string Reason) value) => Publish(value.State, value.Reason);

    private void Publish(OsAppearanceState state, string reason)
    {
        lock (gate)
        {
            if (stopped) return;
            long token = generation;
            posts.TryPost(() =>
            {
                lock (gate)
                {
                    if (stopped || generation != token) return;
                    report(state, reason);
                }
            });
        }
    }

    private bool IsStopped() { lock (gate) return stopped; }

    public void Dispose()
    {
        lock (gate)
        {
            if (stopped) return;
            stopped = true;
            generation++;
            if (!workerEnded) stoppedEvent.Set();
        }
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegNotifyChangeKeyValue(SafeRegistryHandle key,
        [MarshalAs(UnmanagedType.Bool)] bool watchSubtree, uint filter, SafeWaitHandle eventHandle,
        [MarshalAs(UnmanagedType.Bool)] bool asynchronous);
}
