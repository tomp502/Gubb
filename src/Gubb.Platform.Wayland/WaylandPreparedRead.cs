using System.Runtime.InteropServices;

namespace Gubb.Platform.Wayland;

internal readonly record struct WaylandTransferPollEntry(object Identity, int Descriptor, short Events);
internal readonly record struct WaylandTransferPollResult(object Identity, int Descriptor, short Revents);

internal static class WaylandPreparedRead
{
    internal static WaylandTransferPollResult[] Poll(IReadOnlyList<nint> displays, int timeout, IReadOnlyList<int>? wakeDescriptors = null,
        IReadOnlyList<WaylandTransferPollEntry>? transferDescriptors = null)
    {
        if (displays.Count == 0) return [];
        var prepared = new bool[displays.Count];
        try
        {
            // A failed prepare means this display has pending events. Drain them and
            // return to the runner so it can update the live-window set before waiting.
            for (int i = 0; i < displays.Count; i++)
            {
                if (WaylandProtocol.wl_display_prepare_read(displays[i]) == 0) { prepared[i] = true; continue; }
                CancelPrepared(displays, prepared);
                if (WaylandProtocol.wl_display_dispatch_pending(displays[i]) < 0)
                    throw WaylandProtocol.DisplayError(displays[i], "dispatch pending events before combined poll");
                return [];
            }

            int wakeCount = wakeDescriptors?.Count ?? 0;
            int transferCount = transferDescriptors?.Count ?? 0;
            var fds = new WaylandProtocol.PollFd[displays.Count + wakeCount + transferCount];
            for (int i = 0; i < displays.Count; i++)
            {
                int flushed = WaylandProtocol.wl_display_flush(displays[i]);
                int flushError = flushed < 0 ? Marshal.GetLastPInvokeError() : 0;
                if (flushed < 0 && flushError != 11)
                    throw WaylandProtocol.DisplayError(displays[i], $"flush Wayland requests (errno {flushError})");
                fds[i] = new WaylandProtocol.PollFd
                {
                    Fd = WaylandProtocol.wl_display_get_fd(displays[i]),
                    Events = (short)(1 | (flushError == 11 ? 4 : 0))
                };
            }

            for (int i = 0; i < wakeCount; i++)
                fds[displays.Count + i] = new WaylandProtocol.PollFd { Fd = wakeDescriptors![i], Events = 1 };
            for (int i = 0; i < transferCount; i++)
            {
                WaylandTransferPollEntry transfer = transferDescriptors![i];
                fds[displays.Count + wakeCount + i] = new WaylandProtocol.PollFd { Fd = transfer.Descriptor, Events = transfer.Events };
            }

            int result = WaylandProtocol.poll(fds, (nuint)fds.Length, timeout);
            if (result < 0)
            {
                int error = Marshal.GetLastPInvokeError();
                if (error == 4) return [];
                throw new InvalidOperationException($"poll Wayland displays failed: errno {error}.");
            }
            for (int i = 0; i < displays.Count; i++)
                if ((fds[i].Revents & (8 | 16 | 32)) != 0)
                    throw WaylandProtocol.DisplayError(displays[i], $"combined poll returned {fds[i].Revents}");
            for (int i = displays.Count; i < displays.Count + wakeCount; i++)
                if ((fds[i].Revents & (8 | 16 | 32)) != 0)
                    throw new InvalidOperationException($"Combined poll wake fd {fds[i].Fd} returned {fds[i].Revents}.");
            WaylandTransferPollResult[] transferRevents = transferCount == 0 ? [] : new WaylandTransferPollResult[transferCount];
            for (int i = 0; i < transferCount; i++)
            {
                WaylandProtocol.PollFd transfer = fds[displays.Count + wakeCount + i];
                transferRevents[i] = new(transferDescriptors![i].Identity, transfer.Fd, transfer.Revents);
            }
            for (int i = 0; i < displays.Count; i++)
            {
                if ((fds[i].Revents & 1) == 0) continue;
                prepared[i] = false;
                if (WaylandProtocol.wl_display_read_events(displays[i]) < 0)
                    throw WaylandProtocol.DisplayError(displays[i], "read Wayland events");
            }
            return transferRevents;
        }
        // The caller may drain eventfds, invoke application work or dispose windows
        // only after this scope has read or cancelled every prepared display.
        finally { CancelPrepared(displays, prepared); }
    }

    private static void CancelPrepared(IReadOnlyList<nint> displays, bool[] prepared)
    {
        for (int i = 0; i < prepared.Length; i++)
        {
            if (!prepared[i]) continue;
            prepared[i] = false;
            WaylandProtocol.wl_display_cancel_read(displays[i]);
        }
    }

    internal static void Poll(nint display, int timeout)
    {
        bool prepared = true;
        try
        {
            int flushed = WaylandProtocol.wl_display_flush(display);
            int flushError = flushed < 0 ? Marshal.GetLastPInvokeError() : 0;
            if (flushed < 0 && flushError != 11)
                throw WaylandProtocol.DisplayError(display, $"flush Wayland requests (errno {flushError})");

            var fd = new WaylandProtocol.PollFd
            {
                Fd = WaylandProtocol.wl_display_get_fd(display),
                Events = (short)(1 | (flushError == 11 ? 4 : 0))
            };
            int result = WaylandProtocol.poll(ref fd, 1, timeout);
            if (result < 0)
            {
                int error = Marshal.GetLastPInvokeError();
                if (error == 4) return;
                throw new InvalidOperationException($"poll Wayland display failed: errno {error}.");
            }

            if ((fd.Revents & (8 | 16 | 32)) != 0)
                throw WaylandProtocol.DisplayError(display, $"poll Wayland display returned {fd.Revents}");
            if ((fd.Revents & 1) != 0)
            {
                prepared = false;
                if (WaylandProtocol.wl_display_read_events(display) < 0)
                    throw WaylandProtocol.DisplayError(display, "read Wayland events");
            }
        }
        finally
        {
            if (prepared) WaylandProtocol.wl_display_cancel_read(display);
        }
    }
}
