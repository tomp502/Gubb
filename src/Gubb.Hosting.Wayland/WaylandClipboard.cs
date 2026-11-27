using System.Runtime.InteropServices;
using System.Text;
using Gubb.Hosting;
using Gubb.Platform.Wayland;
using static Gubb.Platform.Wayland.WaylandProtocol;

namespace Gubb.Hosting.Wayland;

internal sealed partial class WaylandNativeContext
{
    private const string ClipboardMime = "text/plain;charset=utf-8";
    private const string FileDropMime = "text/uri-list";
    private const int MaxFileDropBytes = 65536;
    private const short PollIn = 1;
    private const short PollOut = 4;
    private const short PollError = 8 | 16 | 32;
    internal static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private nint clipboardManager, dataDevice;
    private uint clipboardManagerName;
    private readonly Dictionary<nint, ClipboardOffer> clipboardOffers = [];
    private readonly HashSet<ClipboardOffer> pendingOfferRetirement = [];
    private readonly HashSet<ClipboardSource> retiringSources = [];
    private ClipboardOffer? selectionOffer;
    private ClipboardOffer? dragOffer;
    private readonly WaylandFileDropWitness? fileDropWitness = WaylandFileDropWitness.TakeConfigured();
    private DropEnter? activeDropEnter;
    private DropRead? dropRead;
    // The seat selection survives the submitting window.
    private ClipboardSource? selectionSource;
    private readonly Dictionary<WaylandNativeWindow, ClipboardRead> clipboardReads = [];
    private readonly List<ClipboardWrite> clipboardWrites = [];
    private readonly Queue<Action> clipboardCallbacks = [];
    private nint dataDeviceListener;

    private void BindClipboardManager(uint name, nint interfaceName, uint version)
    {
        if (clipboardManager != 0 || version < 1) return;
        clipboardManager = Request(registry, 0, DataDeviceManager, 1,
            Arg.U(name), Arg.P(interfaceName), Arg.U(1), Arg.P(0));
        clipboardManagerName = name;
        EnsureClipboardDevice();
    }

    internal bool ClipboardDeviceMissing => dataDevice == 0;
    internal WaylandNativeWindow? KeyboardTarget => keyboardTarget;
    internal void DeliverClipboardResult(Action<ClipboardReadResult> completed, ClipboardReadResult result)
        => CompleteClipboardCallback(completed, result);
    internal bool HasClipboardWriteAuthority(WaylandNativeWindow window)
        => ReferenceEquals(keyboardTarget, window) || ReferenceEquals(pointerTarget, window);
    internal void NativeWindowKeyboardLost(WaylandNativeWindow window)
    {
        CancelClipboardRead(window, ClipboardStatus.Cancelled, "The window lost keyboard focus during the clipboard read.");
    }

    internal ClipboardWriteResult SubmitClipboardText(WaylandNativeWindow window, uint serial, byte[] bytes)
    {
        if (dataDevice == 0 || clipboardManager == 0 || seat == 0)
            return new(ClipboardStatus.Unavailable, "Wayland clipboard device is unavailable.");
        if (!HasClipboardWriteAuthority(window))
            return new(ClipboardStatus.NoInputAuthority, "The window has no current Wayland input authority.");
        if (bytes.Length > clipboardMaximumBytes)
            return new(ClipboardStatus.Failed, $"Clipboard text exceeds the configured limit of {clipboardMaximumBytes} UTF-8 bytes.");

        ClipboardSource? source = null;
        try
        {
            nint proxy = Request(clipboardManager, 0, DataSource, 1, Arg.P(0));
            var created = new ClipboardSource(proxy, bytes);
            source = created;
            created.Listener = Listen(proxy,
                new ClipboardStringEvent((_, _, _) => { }),
                new SourceSendEvent((_, _, mime, fd) => SourceSend(created, mime, fd)),
                new EmptyEvent((_, _) => SourceCancelled(created)),
                new EmptyEvent((_, _) => { }), new EmptyEvent((_, _) => { }),
                new UintEvent((_, _, _) => { }));
            Text(proxy, 0, ClipboardMime);
            Request(dataDevice, 1, args: [Arg.P(proxy), Arg.U(serial)]);
            ClipboardSource? previous = selectionSource;
            selectionSource = source;
            RetireClipboardSource(previous);
            return new(ClipboardStatus.Success, ClipboardMime);
        }
        catch (Exception error)
        {
            if (source is not null) RetireClipboardSource(source);
            return new(ClipboardStatus.Failed, error.Message);
        }
    }

    internal void ReadClipboardText(WaylandNativeWindow owner, Action<ClipboardReadResult> completed)
    {
        if (clipboardManager == 0 || dataDevice == 0 || seat == 0)
        { CompleteClipboardCallback(completed, new(ClipboardStatus.Unavailable, Detail: "Wayland clipboard device is unavailable.")); return; }
        if (!ReferenceEquals(keyboardTarget, owner) || !owner.IsKeyboardFocused)
        { CompleteClipboardCallback(completed, new(ClipboardStatus.NoInputAuthority, Detail: "The window does not own Wayland keyboard focus.")); return; }
        CancelClipboardRead(owner, ClipboardStatus.Cancelled, "A newer clipboard read replaced this window's request.");
        ClipboardOffer? offer = selectionOffer;
        if (offer is null)
        { CompleteClipboardCallback(completed, new(ClipboardStatus.NoText)); return; }
        if (!offer.Mimes.Contains(ClipboardMime))
        { CompleteClipboardCallback(completed, new(ClipboardStatus.UnsupportedFormat, Detail: "The current offer does not provide text/plain;charset=utf-8.")); return; }

        long admittedAt = Environment.TickCount64;
        long totalDeadline = checked(admittedAt + clipboardReadTimeoutMilliseconds);
        int read = -1, write = -1;
        nint mimePointer = 0;
        ClipboardRead? pending = null;
        try
        {
            (read, write) = WaylandClipboardPipe.Create();
            var created = new ClipboardRead(owner, completed, read, totalDeadline);
            pending = created;
            mimePointer = Marshal.StringToCoTaskMemUTF8(ClipboardMime);
            Request(offer.Proxy, 1, args: [Arg.P(mimePointer), Arg.I(write)]);
            Marshal.FreeCoTaskMem(mimePointer); mimePointer = 0;
            clipboardReads.Add(owner, created);
            int sent = write;
            write = -1;
            WaylandClipboardPipe.Close(sent);
            read = -1;
        }
        catch (Exception error)
        {
            if (mimePointer != 0) Marshal.FreeCoTaskMem(mimePointer);
            if (pending is not null && clipboardReads.TryGetValue(owner, out ClipboardRead? current) && ReferenceEquals(current, pending)) clipboardReads.Remove(owner);
            if (read >= 0) try { WaylandClipboardPipe.Close(read); } catch { }
            if (write >= 0) try { WaylandClipboardPipe.Close(write); } catch { }
            CompleteClipboardCallback(completed, new(ClipboardStatus.Failed, Detail: error.Message));
        }
    }

    private void EnsureClipboardDevice()
    {
        if (clipboardManager == 0 || seat == 0 || dataDevice != 0) return;
        dataDevice = Request(clipboardManager, 1, DataDevice, 1, Arg.P(0), Arg.P(seat));
        dataDeviceListener = Listen(dataDevice, new DataOfferEvent(DataOfferReceived),
            new DataEnterEvent((d, p, serial, surface, x, y, offer) => Safe(() => DataEnter(d, p, serial, surface, x, y, offer))),
            new DataLeaveEvent((_, _) => Safe(DataLeave)), new DataMotionEvent((_, _, _, x, y) => Safe(() => DataMotion(x, y))),
            new DataDropEvent((_, _) => Safe(DataDropped)), new DataSelectionEvent(DataSelectionChanged));
    }

    private void RemoveClipboardManager(uint name)
    {
        if (name != clipboardManagerName) return;
        Exception? failure = null;
        try { RetireClipboardSeat(); } catch (Exception error) { failure = error; }
        try { Destroy(ref clipboardManager, false); } catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
        clipboardManagerName = 0;
        if (failure is not null) throw failure;
    }

    private void RetireClipboardSeat()
    {
        Exception? failure = null;
        void Try(Action action) { try { action(); } catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); } }
        Try(() => CancelClipboardReads(ClipboardStatus.Cancelled, "Wayland seat or clipboard device was removed."));
        if (dropRead is { } pendingFileRead)
            CancelDropRead(pendingFileRead, "cancelled", "The Wayland seat was removed during the file-drop transfer.");
        if (activeDropEnter is { } entered)
        {
            fileDropWitness?.Record("seat-removed", entered.Serial, entered.Surface, entered.Offer?.Proxy ?? 0,
                entered.X, entered.Y, IsCurrentDropSurface(entered), entered.Offer?.Mimes);
            activeDropEnter = null;
        }
        try { Destroy(ref dataDevice, false); }
        catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
        if (dataDevice == 0)
        {
            Try(() => { listeners.Release(dataDeviceListener); dataDeviceListener = 0; });
        }
        Try(() => RetireClipboardSource(selectionSource));
        foreach (ClipboardSource source in retiringSources.ToArray()) Try(() => RetireClipboardSource(source));
        selectionOffer = null;
        dragOffer = null;
        foreach (ClipboardOffer offer in clipboardOffers.Values.ToArray()) Try(() => RetireClipboardOffer(offer));
        foreach (ClipboardWrite write in clipboardWrites.ToArray()) Try(() => RetireClipboardWrite(write));
        if (failure is not null) throw failure;
    }

    private void DataOfferReceived(nint data, nint proxy, nint offerProxy) => Safe(() =>
    {
        if (offerProxy == 0 || clipboardOffers.ContainsKey(offerProxy)) return;
        var offer = new ClipboardOffer(offerProxy);
        offer.Listener = Listen(offerProxy, new ClipboardStringEvent((_, _, mime) => Safe(() =>
        {
            string? value = Marshal.PtrToStringUTF8(mime);
            if (value is not null) offer.Mimes.Add(value);
        })), new UintEvent((_, _, _) => { }), new UintEvent((_, _, _) => { }));
        clipboardOffers.Add(offerProxy, offer);
    });

    private void DataSelectionChanged(nint data, nint proxy, nint offerProxy) => Safe(() =>
    {
        ClipboardOffer? next = offerProxy == 0 ? null : clipboardOffers.GetValueOrDefault(offerProxy);
        if (ReferenceEquals(selectionOffer, next)) return;
        CancelClipboardReads(ClipboardStatus.Cancelled, "Wayland clipboard selection changed during the read.");
        ClipboardOffer? previous = selectionOffer;
        selectionOffer = next;
        if (previous is not null && !ReferenceEquals(previous, next)) pendingOfferRetirement.Add(previous);
    });

    private void RetireClipboardOffer(ClipboardOffer offer, bool preserveIssuedDropRead = false)
    {
        if (!clipboardOffers.ContainsKey(offer.Proxy)) return;
        preserveIssuedDropRead |= offer.KeepIssuedDropRead;
        if (dropRead is { } read && ReferenceEquals(read.Offer, offer) && !(preserveIssuedDropRead && read.Requested))
            CancelDropRead(read, "cancelled", "The drag offer was retired before its file list completed.");
        nint proxy = offer.Proxy;
        nint offerProxy = offer.Proxy;
        nint listener = offer.Listener;
        try
        {
            try { Destroy(ref proxy, 2); }
            catch
            {
                if (proxy != 0) Destroy(ref proxy, false);
                throw;
            }
        }
        finally
        {
            if (proxy == 0)
            {
                listeners.Release(listener);
                offer.Listener = 0;
                offer.Proxy = 0;
                clipboardOffers.Remove(offerProxy);
                pendingOfferRetirement.Remove(offer);
            }
            else offer.Proxy = proxy;
        }
    }

    private void ClipboardFocusChanged(WaylandNativeWindow? previous, WaylandNativeWindow? next)
    {
        if (previous is not null && !ReferenceEquals(previous, next))
            CancelClipboardRead(previous, ClipboardStatus.Cancelled, "The window lost keyboard focus during the clipboard read.");
    }

    private IReadOnlyList<WaylandTransferPollEntry> GetClipboardPollEntries()
    {
        if (clipboardReads.Count == 0 && clipboardWrites.Count == 0 && dropRead is null) return System.Array.Empty<WaylandTransferPollEntry>();
        var entries = new List<WaylandTransferPollEntry>(clipboardWrites.Count + clipboardReads.Count + (dropRead is null ? 0 : 1));
        foreach (ClipboardRead read in clipboardReads.Values) entries.Add(new(read, read.Descriptor, PollIn));
        foreach (ClipboardWrite write in clipboardWrites) entries.Add(new(write, write.Descriptor, PollOut));
        if (dropRead is { } fileRead) entries.Add(new(fileRead, fileRead.Descriptor, PollIn));
        return entries;
    }

    private int ClipboardTimeout(long now)
    {
        long deadline = long.MaxValue;
        foreach (ClipboardRead read in clipboardReads.Values)
        {
            deadline = Math.Min(deadline, read.TotalDeadline);
            deadline = Math.Min(deadline, read.IdleDeadline);
        }
        foreach (ClipboardWrite write in clipboardWrites) deadline = Math.Min(deadline, write.Deadline);
        if (dropRead is { } fileRead) deadline = Math.Min(deadline, fileRead.Deadline);
        if (deadline == long.MaxValue) return -1;
        long remaining = deadline - now;
        return remaining <= 0 ? 0 : (int)Math.Min(remaining, 1000);
    }

    private void ProcessClipboardPoll(IReadOnlyList<WaylandTransferPollResult> ready)
    {
        foreach (WaylandTransferPollResult item in ready)
        {
            if (item.Revents == 0) continue;
            if (item.Identity is ClipboardRead read && clipboardReads.TryGetValue(read.Window, out ClipboardRead? currentRead) && ReferenceEquals(currentRead, read) &&
                read.Descriptor == item.Descriptor)
                ReadClipboardPipe(read, item.Revents);
            else if (item.Identity is ClipboardWrite write && clipboardWrites.Contains(write) &&
                write.Descriptor == item.Descriptor)
                WriteClipboardPipe(write, item.Revents);
            else if (item.Identity is DropRead fileRead && ReferenceEquals(dropRead, fileRead) &&
                fileRead.Descriptor == item.Descriptor)
                ReadFileDropPipe(fileRead, item.Revents);
        }
        ExpireClipboardTransfers();
    }

    private void ExpireClipboardTransfers()
    {
        long now = Environment.TickCount64;
        foreach (ClipboardRead read in clipboardReads.Values.ToArray())
        {
            if (now >= read.TotalDeadline)
                CancelClipboardRead(read.Window, ClipboardStatus.TimedOut, $"The clipboard read exceeded its configured total timeout of {clipboardReadTimeoutMilliseconds} milliseconds.");
            else if (now >= read.IdleDeadline)
                CancelClipboardRead(read.Window, ClipboardStatus.TimedOut, "No clipboard data arrived for five seconds.");
        }
        now = Environment.TickCount64;
        if (dropRead is { } fileRead && now >= fileRead.Deadline)
        {
            CancelDropRead(fileRead, "timed-out", "The file-drop source did not close the transfer within five seconds.");
            RetireDragOffer();
        }
        foreach (ClipboardWrite write in clipboardWrites.ToArray())
            if (now >= write.Deadline) RetireClipboardWrite(write);
    }

    private void ReadClipboardPipe(ClipboardRead read, short events)
    {
        byte[] buffer;
        try { buffer = new byte[8192]; }
        catch (Exception allocationError) { CancelClipboardRead(read.Window, ClipboardStatus.Failed, allocationError.Message); return; }
        int transferred = 0;
        while (clipboardReads.TryGetValue(read.Window, out ClipboardRead? current) && ReferenceEquals(current, read) && transferred < 65536)
        {
            long now = Environment.TickCount64;
            if (now >= read.TotalDeadline)
            {
                CancelClipboardRead(read.Window, ClipboardStatus.TimedOut, $"The clipboard read exceeded its configured total timeout of {clipboardReadTimeoutMilliseconds} milliseconds.");
                return;
            }
            if (now >= read.IdleDeadline)
            {
                CancelClipboardRead(read.Window, ClipboardStatus.TimedOut, "No clipboard data arrived for five seconds.");
                return;
            }
            int currentBytes = checked((int)read.Bytes.Length);
            int remaining = clipboardMaximumBytes - currentBytes;
            int readLength = remaining == 0 ? 1 : Math.Min(buffer.Length, remaining);
            readLength = Math.Min(readLength, 65536 - transferred);
            nint count;
            try { count = WaylandClipboardPipe.Read(read.Descriptor, buffer.AsSpan(0, readLength)); }
            catch (Exception readError) { CancelClipboardRead(read.Window, ClipboardStatus.Failed, readError.Message); return; }
            if (count > 0)
            {
                int received = checked((int)count);
                if (received > remaining)
                {
                    CancelClipboardRead(read.Window, ClipboardStatus.Failed,
                        $"Clipboard text exceeded the configured limit of {clipboardMaximumBytes} UTF-8 bytes.");
                    return;
                }
                try
                {
                    int requiredCapacity = checked(currentBytes + received);
                    if (read.Bytes.Capacity < requiredCapacity)
                    {
                        long doubled = Math.Max(256L, (long)read.Bytes.Capacity * 2);
                        int capacity = checked((int)Math.Min(clipboardMaximumBytes, Math.Max(requiredCapacity, doubled)));
                        read.Bytes.Capacity = capacity;
                    }
                    read.Bytes.Write(buffer, 0, received);
                }
                catch (Exception bufferError) { CancelClipboardRead(read.Window, ClipboardStatus.Failed, bufferError.Message); return; }
                read.IdleDeadline = Environment.TickCount64 + 5000;
                transferred += received;
                continue;
            }
            if (count == 0)
            {
                long completedAt = Environment.TickCount64;
                if (completedAt >= read.TotalDeadline)
                    CancelClipboardRead(read.Window, ClipboardStatus.TimedOut, $"The clipboard read exceeded its configured total timeout of {clipboardReadTimeoutMilliseconds} milliseconds.");
                else if (completedAt >= read.IdleDeadline)
                    CancelClipboardRead(read.Window, ClipboardStatus.TimedOut, "No clipboard data arrived for five seconds.");
                else
                    CompleteClipboardRead(read);
                return;
            }
            int readErrorCode = Marshal.GetLastPInvokeError();
            if (readErrorCode == 4) continue;
            if (readErrorCode == 11)
            {
                if ((events & PollError) != 0) CancelClipboardRead(read.Window, ClipboardStatus.Failed, $"Clipboard pipe closed with poll events {events}.");
                return;
            }
            CancelClipboardRead(read.Window, ClipboardStatus.Failed, $"Clipboard pipe read failed: errno {readErrorCode}.");
            return;
        }
    }

    private void CompleteClipboardRead(ClipboardRead read)
    {
        ClipboardReadResult result;
        try { result = new(ClipboardStatus.Success, StrictUtf8.GetString(read.Bytes.GetBuffer(), 0, checked((int)read.Bytes.Length)), ClipboardMime); }
        catch (DecoderFallbackException error) { result = new(ClipboardStatus.InvalidText, Detail: error.Message); }
        catch (Exception error) { result = new(ClipboardStatus.Failed, Detail: error.Message); }
        FinishClipboardRead(read, result);
    }

    private void CancelClipboardReads(ClipboardStatus status, string? detail)
    {
        foreach (ClipboardRead read in clipboardReads.Values.ToArray())
            FinishClipboardRead(read, new(status, Detail: detail));
    }

    private void CancelClipboardRead(WaylandNativeWindow window, ClipboardStatus status, string? detail)
    {
        if (clipboardReads.TryGetValue(window, out ClipboardRead? read))
            FinishClipboardRead(read, new(status, Detail: detail));
    }

    internal void CancelClipboardRead(WaylandNativeWindow window, Action<ClipboardReadResult> completed)
    {
        if (clipboardReads.TryGetValue(window, out ClipboardRead? read) && ReferenceEquals(read.Completed, completed))
            FinishClipboardRead(read, new(ClipboardStatus.Cancelled, Detail: "Clipboard read was cancelled by its caller."));
    }

    private void FinishClipboardRead(ClipboardRead read, ClipboardReadResult result)
    {
        if (!clipboardReads.TryGetValue(read.Window, out ClipboardRead? current) || !ReferenceEquals(current, read)) return;
        clipboardReads.Remove(read.Window);
        int descriptor = read.Descriptor;
        read.Descriptor = -1;
        Exception? closeError = null;
        try { WaylandClipboardPipe.Close(descriptor); } catch (Exception error) { closeError = error; }
        if (closeError is not null) result = new(ClipboardStatus.Failed, Detail: closeError.Message);
        CompleteClipboardCallback(read.Completed, result);
    }

    private void CompleteClipboardCallback(Action<ClipboardReadResult> callback, ClipboardReadResult result)
        => clipboardCallbacks.Enqueue(() => callback(result));

    private void FlushClipboardCallbacks()
    {
        Exception? retirementFailure = null;
        foreach (ClipboardOffer offer in pendingOfferRetirement.ToArray())
        {
            if (ReferenceEquals(offer, selectionOffer) || ReferenceEquals(offer, dragOffer)) continue;
            try { RetireClipboardOffer(offer); }
            catch (Exception error) { retirementFailure = retirementFailure is null ? error : new AggregateException(retirementFailure, error); }
        }
        while (clipboardCallbacks.TryDequeue(out Action? callback))
            try { callback(); } catch (Exception error) { callbackError ??= error; }
        if (retirementFailure is not null) callbackError ??= retirementFailure;
    }

    private void SourceSend(ClipboardSource source, nint mimePointer, int descriptor) => Safe(() =>
    {
        string? mime = Marshal.PtrToStringUTF8(mimePointer);
        if (descriptor < 0) return;
        if (source.Retired || !string.Equals(mime, ClipboardMime, StringComparison.Ordinal) || clipboardWrites.Count >= 2)
        {
            try { WaylandClipboardPipe.Close(descriptor); } catch { }
            return;
        }
        try { WaylandClipboardPipe.SetNonBlocking(descriptor); }
        catch
        {
            try { WaylandClipboardPipe.Close(descriptor); } catch { }
            return;
        }
        if (source.Bytes.Length == 0)
        {
            try { WaylandClipboardPipe.Close(descriptor); } catch { }
            return;
        }
        clipboardWrites.Add(new ClipboardWrite(descriptor, source.Bytes));
    });

    private void SourceCancelled(ClipboardSource source) => Safe(() => RetireClipboardSource(source));

    private void RetireClipboardSource(ClipboardSource? source)
    {
        if (source is null) return;
        source.Retired = true;
        retiringSources.Add(source);
        nint proxy = source.Proxy;
        nint listener = source.Listener;
        try
        {
            try { Destroy(ref proxy, 1); }
            catch
            {
                if (proxy != 0) Destroy(ref proxy, false);
                throw;
            }
        }
        finally
        {
            if (proxy == 0)
            {
                listeners.Release(listener);
                source.Listener = 0;
                source.Proxy = 0;
                retiringSources.Remove(source);
                if (ReferenceEquals(selectionSource, source)) selectionSource = null;
            }
            else source.Proxy = proxy;
        }
    }

    private void WriteClipboardPipe(ClipboardWrite write, short events)
    {
        if ((events & PollError) != 0 && (events & PollOut) == 0) { RetireClipboardWrite(write); return; }
        int transferred = 0;
        while (write.Offset < write.Bytes.Length && transferred < 65536)
        {
            nint count = WaylandClipboardPipe.WriteWithoutSigPipe(write.Descriptor,
                write.Bytes.AsSpan(write.Offset, Math.Min(write.Bytes.Length - write.Offset, 65536 - transferred)), out int error);
            if (count > 0)
            {
                write.Offset += checked((int)count);
                transferred += checked((int)count);
                write.Deadline = Environment.TickCount64 + 5000;
                continue;
            }
            if (count == 0) { RetireClipboardWrite(write); return; }
            if (error == 4) continue;
            if (error == 11) return;
            RetireClipboardWrite(write);
            return;
        }
        if (write.Offset == write.Bytes.Length) RetireClipboardWrite(write);
    }

    private void RetireClipboardWrite(ClipboardWrite write)
    {
        if (!clipboardWrites.Remove(write)) return;
        int descriptor = write.Descriptor;
        write.Descriptor = -1;
        try { WaylandClipboardPipe.Close(descriptor); }
        catch { }
    }

    private void DataEnter(nint data, nint proxy, uint serial, nint surface, int x, int y, nint offerProxy)
    {
        if (dropRead is { } replacedRead) CancelDropRead(replacedRead, "cancelled", "A new drag enter replaced the active file-drop transfer.");
        if (fileDropWitness is not null && activeDropEnter is { } prior)
            fileDropWitness.Record("replaced", prior.Serial, prior.Surface, prior.Offer?.Proxy ?? 0,
                prior.X, prior.Y, IsCurrentDropSurface(prior), prior.Offer?.Mimes);
        ClipboardOffer? previous = dragOffer;
        ClipboardOffer? next = clipboardOffers.GetValueOrDefault(offerProxy);
        dragOffer = next;
        if (fileDropWitness is not null)
        {
            WaylandNativeWindow? target = Find(surface);
            if (target?.Client.OrdinaryWindow is null) target = null;
            var current = new DropEnter(serial, surface, x, y, next, target);
            activeDropEnter = current;
            bool eligible = target is not null && next is { Proxy: not 0 } && !ReferenceEquals(next, selectionOffer) && next.Mimes.Contains(FileDropMime);
            if (eligible)
            {
                try
                {
                    SendFileDropAccept(next!, serial);
                    current.Accepted = true;
                }
                catch (Exception error)
                {
                    fileDropWitness.RecordReceiveResult("accept-failed", error.Message, null, false);
                }
            }
            fileDropWitness.Record("enter", serial, surface, offerProxy, x, y, target is not null, next?.Mimes, eligible && current.Accepted);
        }
        if (previous is not null && !ReferenceEquals(previous, next) && !ReferenceEquals(previous, selectionOffer))
        {
            pendingOfferRetirement.Add(previous);
            RetireClipboardOffer(previous);
        }
    }

    private void DataMotion(int x, int y)
    {
        if (activeDropEnter is not { } entered) return;
        entered.X = x;
        entered.Y = y;
    }

    private void DataLeave()
    {
        bool preserveIssuedRead = dropRead is { Requested: true };
        if (activeDropEnter is { } entered)
        {
            if (!preserveIssuedRead && dropRead is { } fileRead)
                CancelDropRead(fileRead, "cancelled", "The pointer left the entered surface before the file-drop receive was issued.");
            fileDropWitness?.Record("leave", entered.Serial, entered.Surface, entered.Offer?.Proxy ?? 0,
                entered.X, entered.Y, IsCurrentDropSurface(entered), entered.Offer?.Mimes);
        }
        RetireDragOffer(preserveIssuedRead);
    }

    private void DataDropped()
    {
        if (activeDropEnter is { } entered)
        {
            if (entered.DropSeen)
            {
                fileDropWitness?.Record("duplicate-drop", entered.Serial, entered.Surface, entered.Offer?.Proxy ?? 0,
                    entered.X, entered.Y, IsCurrentDropSurface(entered), entered.Offer?.Mimes, false);
                return;
            }
            entered.DropSeen = true;
            bool eligible = IsCurrentDropSurface(entered) && ReferenceEquals(entered.Offer, dragOffer) &&
                entered.Accepted && entered.Offer is { Proxy: not 0 } offer &&
                !ReferenceEquals(offer, selectionOffer) && offer.Mimes.Contains(FileDropMime);
            fileDropWitness?.Record("drop", entered.Serial, entered.Surface, entered.Offer?.Proxy ?? 0,
                entered.X, entered.Y, IsCurrentDropSurface(entered), entered.Offer?.Mimes, eligible);
            if (eligible && dropRead is { } activeRead)
            {
                fileDropWitness?.Record("duplicate-drop", entered.Serial, entered.Surface, activeRead.Offer.Proxy,
                    entered.X, entered.Y, IsCurrentDropSurface(entered), entered.Offer?.Mimes, false);
            }
            else if (eligible) BeginFileDropRead(entered);
            else RetireDragOffer();
        }
        else
        {
            fileDropWitness?.Record("drop-without-enter", 0, 0, 0, 0, 0, false, null, false);
            RetireDragOffer();
        }
    }

    private void SendFileDropAccept(ClipboardOffer offer, uint serial)
    {
        nint mime = Marshal.StringToCoTaskMemUTF8(FileDropMime);
        try { Request(offer.Proxy, 0, args: [Arg.U(serial), Arg.P(mime)]); }
        finally { Marshal.FreeCoTaskMem(mime); }
    }

    private void BeginFileDropRead(DropEnter entered)
    {
        if (!IsCurrentDropSurface(entered) || !ReferenceEquals(dragOffer, entered.Offer) ||
            entered.Offer is not { Proxy: not 0 } offer || ReferenceEquals(offer, selectionOffer))
        {
            fileDropWitness?.RecordReceiveResult("refused", "The entered surface or distinct drag offer was no longer current at drop.", null, false);
            RetireDragOffer();
            return;
        }

        int read = -1, write = -1;
        nint mime = 0;
        DropRead? pending = null;
        bool requested = false;
        try
        {
            (read, write) = WaylandClipboardPipe.Create();
            var created = new DropRead(entered, read);
            pending = created;
            dropRead = created;
            mime = Marshal.StringToCoTaskMemUTF8(FileDropMime);
            Request(offer.Proxy, 1, args: [Arg.P(mime), Arg.I(write)]);
            requested = true;
            pending.Requested = true;
            Marshal.FreeCoTaskMem(mime);
            mime = 0;
            int sent = write;
            write = -1;
            WaylandClipboardPipe.Close(sent);
            read = -1;
            fileDropWitness?.RecordReceiveStarted();
        }
        catch (Exception error)
        {
            if (mime != 0) Marshal.FreeCoTaskMem(mime);
            if (pending is not null && ReferenceEquals(dropRead, pending)) dropRead = null;
            if (pending is not null) pending.Descriptor = -1;
            if (read >= 0) try { WaylandClipboardPipe.Close(read); } catch { }
            if (write >= 0) try { WaylandClipboardPipe.Close(write); } catch { }
            pending?.Bytes.Dispose();
            fileDropWitness?.RecordReceiveResult("failed", error.Message, null, requested);
            RetireDragOffer();
        }
    }

    private void ReadFileDropPipe(DropRead read, short events)
    {
        byte[] buffer;
        try { buffer = new byte[8192]; }
        catch (Exception error) { CancelDropRead(read, "failed", error.Message); RetireDragOffer(); return; }
        while (ReferenceEquals(dropRead, read))
        {
            int remaining = MaxFileDropBytes + 1 - checked((int)read.Bytes.Length);
            if (remaining <= 0) { CancelDropRead(read, "too-large", $"The file URI list exceeded {MaxFileDropBytes} bytes."); RetireDragOffer(); return; }
            nint count;
            try { count = WaylandClipboardPipe.Read(read.Descriptor, buffer.AsSpan(0, Math.Min(buffer.Length, remaining))); }
            catch (Exception error) { CancelDropRead(read, "failed", error.Message); RetireDragOffer(); return; }
            if (count > 0)
            {
                int received = checked((int)count);
                if (read.Bytes.Length + received > MaxFileDropBytes)
                {
                    CancelDropRead(read, "too-large", $"The file URI list exceeded {MaxFileDropBytes} bytes.");
                    RetireDragOffer();
                    return;
                }
                try { read.Bytes.Write(buffer, 0, received); }
                catch (Exception error) { CancelDropRead(read, "failed", error.Message); RetireDragOffer(); return; }
                continue;
            }
            if (count == 0) { CompleteFileDropRead(read); return; }
            int errorCode = Marshal.GetLastPInvokeError();
            if (errorCode == 4) continue;
            if (errorCode == 11)
            {
                if ((events & PollError) != 0)
                {
                    CancelDropRead(read, "failed", $"The file-drop pipe closed with poll events {events}.");
                    RetireDragOffer();
                }
                return;
            }
            CancelDropRead(read, "failed", $"The file-drop pipe read failed: errno {errorCode}.");
            RetireDragOffer();
            return;
        }
    }

    private void CompleteFileDropRead(DropRead read)
    {
        if (!ReferenceEquals(dropRead, read)) return;
        dropRead = null;
        int descriptor = read.Descriptor;
        read.Descriptor = -1;
        try { WaylandClipboardPipe.Close(descriptor); }
        catch (Exception error)
        {
            read.Bytes.Dispose();
            fileDropWitness?.RecordReceiveResult("failed", $"Closing the file-drop pipe failed: {error.Message}", null);
            RetireDragOffer(preserveEnterForLeave: true);
            return;
        }

        try
        {
            byte[] bytes = read.Bytes.ToArray();
            if (TryDecodeFileUriList(bytes, out string[]? paths, out string? detail))
                fileDropWitness?.RecordReceiveResult("success", null, paths);
            else fileDropWitness?.RecordReceiveResult("rejected", detail, null);
        }
        catch (Exception error)
        {
            fileDropWitness?.RecordReceiveResult("failed", error.Message, null);
        }
        finally { read.Bytes.Dispose(); }
        RetireDragOffer(preserveEnterForLeave: true);
    }

    private void CancelDropRead(DropRead read, string status, string detail)
    {
        if (!ReferenceEquals(dropRead, read)) return;
        dropRead = null;
        int descriptor = read.Descriptor;
        read.Descriptor = -1;
        try { WaylandClipboardPipe.Close(descriptor); }
        catch (Exception error) { detail = $"{detail} Closing the file-drop pipe failed: {error.Message}"; status = "failed"; }
        read.Bytes.Dispose();
        fileDropWitness?.RecordReceiveResult(status, detail, null);
    }

    internal void NativeWindowDropClosed(WaylandNativeWindow window)
    {
        DropEnter? entered = activeDropEnter;
        if ((entered is null || !ReferenceEquals(entered.Window, window)) &&
            (dropRead is null || !ReferenceEquals(dropRead.Window, window))) return;
        if (dropRead is { } read) CancelDropRead(read, "cancelled", "The owning window closed during the file-drop transfer.");
        if (entered is not null && ReferenceEquals(entered.Window, window))
            fileDropWitness?.Record("owner-closed", entered.Serial, entered.Surface, entered.Offer?.Proxy ?? 0,
                entered.X, entered.Y, IsCurrentDropSurface(entered), entered.Offer?.Mimes);
        RetireDragOffer();
    }

    internal static bool TryDecodeFileUriList(byte[] bytes, out string[]? paths, out string? detail)
    {
        paths = null;
        detail = null;
        string text;
        try { text = StrictUtf8.GetString(bytes); }
        catch (DecoderFallbackException error) { detail = $"The file URI list is not strict UTF-8: {error.Message}"; return false; }
        if (text.Contains('\0')) { detail = "The file URI list contains a NUL character."; return false; }

        var decoded = new List<string>();
        string[] lines = text.Split('\n');
        for (int index = 0; index < lines.Length; index++)
        {
            string line = lines[index];
            if (line.EndsWith('\r')) line = line[..^1];
            if (line.Contains('\r')) { detail = $"The file URI list has a bare carriage return on line {index + 1}."; return false; }
            if (line.Length == 0 || line.StartsWith('#')) continue;
            if (line.Any(character => character <= 0x20 || character == 0x7f))
            { detail = $"The file URI list has unescaped whitespace or a control character on line {index + 1}."; return false; }
            if (!line.StartsWith("file:", StringComparison.OrdinalIgnoreCase) || line.Contains('\\'))
            { detail = $"The file URI list entry is not a literal file URI or contains a backslash on line {index + 1}."; return false; }
            if (!HasValidPercentEscapes(line))
            { detail = $"The file URI list has malformed percent escapes on line {index + 1}."; return false; }
            if (!Uri.TryCreate(line, UriKind.Absolute, out Uri? uri) || uri is null || !uri.IsFile || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
                uri.UserInfo.Length != 0 || !uri.IsDefaultPort ||
                (uri.Host.Length != 0 && !uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)))
            { detail = $"The file URI list contains a malformed or non-local file URI on line {index + 1}."; return false; }

            string path;
            try { path = DecodeEscapedUriPath(uri.AbsolutePath); }
            catch (DecoderFallbackException error)
            { detail = $"The file URI list has invalid escaped UTF-8 on line {index + 1}: {error.Message}"; return false; }
            catch (FormatException error)
            { detail = $"The file URI list has malformed path escaping on line {index + 1}: {error.Message}"; return false; }
            if (!path.StartsWith("/", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal) || path.Contains('\0'))
            { detail = $"The file URI list does not resolve to a local absolute path on line {index + 1}."; return false; }
            decoded.Add(path);
        }
        if (decoded.Count == 0) { detail = "The file URI list contains no file entries."; return false; }
        paths = decoded.ToArray();
        return true;
    }

    private static bool HasValidPercentEscapes(string value)
    {
        for (int index = 0; index < value.Length; index++)
        {
            if (value[index] != '%') continue;
            if (index + 2 >= value.Length || !Uri.IsHexDigit(value[index + 1]) || !Uri.IsHexDigit(value[index + 2])) return false;
            index += 2;
        }
        return true;
    }

    private static string DecodeEscapedUriPath(string escapedPath)
    {
        var decoded = new StringBuilder(escapedPath.Length);
        for (int index = 0; index < escapedPath.Length;)
        {
            if (escapedPath[index] != '%') { decoded.Append(escapedPath[index++]); continue; }
            var bytes = new List<byte>();
            while (index + 2 < escapedPath.Length && escapedPath[index] == '%')
            {
                bytes.Add((byte)((Uri.FromHex(escapedPath[index + 1]) << 4) | Uri.FromHex(escapedPath[index + 2])));
                index += 3;
            }
            decoded.Append(StrictUtf8.GetString(bytes.ToArray()));
        }
        return decoded.ToString();
    }

    private bool IsCurrentDropSurface(DropEnter entered)
        => entered.Window is { IsDestroyed: false } window && window.Surface == entered.Surface;

    private void RetireDragOffer(bool preserveIssuedDropRead = false, bool preserveEnterForLeave = false)
    {
        if (dropRead is { } fileRead && !(preserveIssuedDropRead && fileRead.Requested))
            CancelDropRead(fileRead, "cancelled", "The drag offer was retired during the file-drop transfer.");
        if (!preserveEnterForLeave) activeDropEnter = null;
        ClipboardOffer? offer = dragOffer;
        dragOffer = null;
        if (offer is not null && !ReferenceEquals(offer, selectionOffer))
        {
            if (preserveIssuedDropRead && dropRead is { Requested: true } read && ReferenceEquals(read.Offer, offer))
                offer.KeepIssuedDropRead = true;
            pendingOfferRetirement.Add(offer);
            RetireClipboardOffer(offer, preserveIssuedDropRead);
        }
    }

    private sealed class ClipboardOffer(nint proxy)
    {
        internal nint Proxy = proxy;
        internal nint Listener;
        internal bool KeepIssuedDropRead;
        internal readonly HashSet<string> Mimes = new(StringComparer.Ordinal);
    }
    private sealed class DropEnter(uint serial, nint surface, int x, int y, ClipboardOffer? offer, WaylandNativeWindow? window)
    {
        internal readonly uint Serial = serial;
        internal readonly nint Surface = surface;
        internal int X = x;
        internal int Y = y;
        internal readonly ClipboardOffer? Offer = offer;
        internal readonly WaylandNativeWindow? Window = window;
        internal bool Accepted;
        internal bool DropSeen;
    }
    private sealed class DropRead(DropEnter entered, int descriptor)
    {
        internal readonly DropEnter Entered = entered;
        internal readonly ClipboardOffer Offer = entered.Offer!;
        internal readonly WaylandNativeWindow Window = entered.Window!;
        internal readonly MemoryStream Bytes = new();
        internal int Descriptor = descriptor;
        internal bool Requested;
        internal readonly long Deadline = Environment.TickCount64 + 5000;
    }
    private sealed class ClipboardSource(nint proxy, byte[] bytes)
    {
        internal nint Proxy = proxy;
        internal readonly byte[] Bytes = bytes;
        internal nint Listener;
        internal bool Retired;
    }
    private sealed class ClipboardRead(WaylandNativeWindow window, Action<ClipboardReadResult> completed, int descriptor,
        long totalDeadline)
    {
        internal readonly WaylandNativeWindow Window = window;
        internal readonly Action<ClipboardReadResult> Completed = completed;
        internal readonly MemoryStream Bytes = new();
        internal int Descriptor = descriptor;
        internal readonly long TotalDeadline = totalDeadline;
        internal long IdleDeadline = Environment.TickCount64 + 5000;
    }
    private sealed class ClipboardWrite(int descriptor, byte[] bytes)
    {
        internal int Descriptor = descriptor;
        internal readonly byte[] Bytes = bytes;
        internal int Offset;
        internal long Deadline = Environment.TickCount64 + 5000;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void DataOfferEvent(nint d, nint p, nint offer);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void DataEnterEvent(nint d, nint p, uint serial, nint surface, int x, int y, nint offer);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void DataLeaveEvent(nint d, nint p);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void DataMotionEvent(nint d, nint p, uint time, int x, int y);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void DataDropEvent(nint d, nint p);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void DataSelectionEvent(nint d, nint p, nint offer);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void SourceSendEvent(nint d, nint p, nint mime, int fd);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void ClipboardStringEvent(nint d, nint p, nint value);
}

internal sealed unsafe partial class WaylandNativeWindow
{
    private uint clipboardSerial;
    private bool hasClipboardSerial;

    ClipboardWriteResult IUiNativeClipboard.WriteClipboardText(string text)
    {
        if (context.IsRetained) return new(ClipboardStatus.Unavailable, "Wayland context is retained.");
        if (context.Seat == 0 || contextClipboardDeviceMissing) return new(ClipboardStatus.Unavailable, "Wayland clipboard device is unavailable.");
        if (!context.HasClipboardWriteAuthority(this) || !hasClipboardSerial)
            return new(ClipboardStatus.NoInputAuthority, "Clipboard writes require a triggering pointer or keyboard serial.");
        int byteCount;
        try { byteCount = WaylandNativeContext.StrictUtf8.GetByteCount(text); }
        catch (EncoderFallbackException)
        { return new(ClipboardStatus.InvalidText, "The text contains an invalid UTF-16 sequence."); }
        catch (OverflowException)
        { return new(ClipboardStatus.Failed, $"Clipboard text exceeds the configured limit of {context.ClipboardMaximumBytes} UTF-8 bytes."); }
        catch (ArgumentOutOfRangeException)
        { return new(ClipboardStatus.Failed, $"Clipboard text exceeds the configured limit of {context.ClipboardMaximumBytes} UTF-8 bytes."); }
        if (byteCount > context.ClipboardMaximumBytes)
            return new(ClipboardStatus.Failed, $"Clipboard text exceeds the configured limit of {context.ClipboardMaximumBytes} UTF-8 bytes.");
        byte[] bytes;
        try { bytes = WaylandNativeContext.StrictUtf8.GetBytes(text); }
        catch (OutOfMemoryException)
        { return new(ClipboardStatus.Failed, "There was not enough memory to prepare clipboard text."); }
        return context.SubmitClipboardText(this, clipboardSerial, bytes);
    }

    void IUiNativeClipboard.ReadClipboardText(Action<ClipboardReadResult> completed)
    {
        if (context.IsRetained) { context.DeliverClipboardResult(completed, new(ClipboardStatus.Unavailable, Detail: "Wayland context is retained.")); return; }
        if (!keyboardFocused || !contextHasKeyboardAuthority)
        { context.DeliverClipboardResult(completed, new(ClipboardStatus.NoInputAuthority, Detail: "Clipboard reads require a focused window.")); return; }
        context.ReadClipboardText(this, completed);
    }

    void IUiNativeClipboard.CancelClipboardRead(Action<ClipboardReadResult> completed)
        => context.CancelClipboardRead(this, completed);

    private bool contextClipboardDeviceMissing => context.ClipboardDeviceMissing;
    private bool contextHasKeyboardAuthority => context.KeyboardTarget == this;

    internal void WithClipboardSerial(uint serial, bool valid, Action action)
    {
        uint previousSerial = clipboardSerial;
        bool previousValidity = hasClipboardSerial;
        clipboardSerial = serial;
        hasClipboardSerial = valid;
        try { action(); }
        finally { clipboardSerial = previousSerial; hasClipboardSerial = previousValidity; }
    }

    internal bool IsKeyboardFocused => keyboardFocused;
}
