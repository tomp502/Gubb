using System.Runtime.InteropServices;
using System.Text;
using Gubb.Hosting;
using Gubb.Platform.X11;

namespace Gubb.Hosting.X11;

/// <summary>Owns the context-wide X11 CLIPBOARD selection and transfers UTF-8 text.</summary>
internal sealed unsafe class X11ClipboardTransport : IUiNativeClipboard, IDisposable
{
    private const int MaximumBytes = 16 * 1024 * 1024;
    private const int IncrementalThresholdBytes = 64 * 1024;
    private const int TransferChunkBytes = 32 * 1024;
    private const int TransferTimeoutMilliseconds = 30_000;
    private const byte SelectionRequest = 30;
    private const byte SelectionNotify = 31;
    private const byte SelectionClear = 29;
    private const byte PropertyNotify = 28;
    private const byte PropertyNewValue = 0;
    private const byte PropertyDelete = 1;

    private readonly nint _connection;
    private readonly uint _screenRoot;
    private readonly uint _window;
    private readonly uint _clipboard;
    private readonly uint _targets;
    private readonly uint _utf8String;
    private readonly uint _incr;
    private readonly uint _readProperty;
    private readonly UTF8Encoding _utf8 = new(false, true);
    private readonly Dictionary<(uint Requestor, uint Property), OutgoingTransfer> _outgoing = [];
    private readonly Dictionary<uint, PendingRead> _reads = [];
    private byte[]? _ownedText;
    private int _disposed;

    internal X11ClipboardTransport(nint connection, Xcb.Screen screen)
    {
        _connection = connection;
        _screenRoot = screen.Root;
        _clipboard = Xcb.InternAtom(connection, "CLIPBOARD");
        _targets = Xcb.InternAtom(connection, "TARGETS");
        _utf8String = Xcb.InternAtom(connection, "UTF8_STRING");
        _incr = Xcb.InternAtom(connection, "INCR");
        _readProperty = Xcb.InternAtom(connection, "_GUBB_CLIPBOARD_READ");

        _window = GenerateId(connection);
        uint[] values = [1u << 22];
        fixed (uint* valuePointer = values)
        {
            Check(xcb_create_window_checked(connection, 0, _window, screen.Root, 0, 0, 1, 1, 0, 2,
                0, 1u << 11, valuePointer), "create clipboard window");
        }
    }

    public ClipboardWriteResult WriteClipboardText(string text)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        ArgumentNullException.ThrowIfNull(text);
        byte[] bytes;
        try
        {
            if (_utf8.GetByteCount(text) > MaximumBytes)
                return new(ClipboardStatus.InvalidText, $"Clipboard text exceeds the {MaximumBytes}-byte X11 limit.");
            bytes = _utf8.GetBytes(text);
        }
        catch (EncoderFallbackException error)
        {
            return new(ClipboardStatus.InvalidText, error.Message);
        }

        try
        {
            uint sequence = xcb_set_selection_owner_checked(_connection, _window, _clipboard, 0);
            Check(sequence, "claim clipboard ownership");
            if (GetSelectionOwner() != _window)
                return new(ClipboardStatus.Failed, "The X11 server did not grant clipboard ownership.");

            _ownedText = bytes;
            return new(ClipboardStatus.Success);
        }
        catch (Exception error)
        {
            return new(ClipboardStatus.Failed, error.Message);
        }
    }

    public void ReadClipboardText(Action<ClipboardReadResult> completed)
    {
        ArgumentNullException.ThrowIfNull(completed);
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        uint owner;
        try
        {
            owner = GetSelectionOwner();
        }
        catch (Exception error)
        {
            completed(new(ClipboardStatus.Failed, Detail: error.Message));
            return;
        }

        if (owner == 0)
        {
            completed(new(ClipboardStatus.NoText));
            return;
        }
        if (owner == _window)
        {
            completed(Decode(_ownedText ?? []));
            return;
        }

        uint readWindow = 0;
        try
        {
            readWindow = CreateReadWindow();
            var read = new PendingRead(completed, readWindow, Environment.TickCount + TransferTimeoutMilliseconds);
            _reads.Add(readWindow, read);
            Check(xcb_convert_selection_checked(_connection, readWindow, _clipboard, _utf8String, _readProperty, 0), "request clipboard text");
            Flush();
        }
        catch (Exception error)
        {
            if (_reads.Remove(readWindow, out PendingRead? read))
                DestroyReadWindow(readWindow);
            else if (readWindow != 0)
                DestroyReadWindow(readWindow);
            completed(new(ClipboardStatus.Failed, Detail: error.Message));
        }
    }

    public void CancelClipboardRead(Action<ClipboardReadResult> completed)
    {
        PendingRead? read = _reads.Values.FirstOrDefault(candidate => ReferenceEquals(candidate.Completed, completed));
        if (read is not null) FinishRead(read, new(ClipboardStatus.Cancelled));
    }

    internal bool ProcessEvent(byte response, nint eventData)
    {
        switch (response)
        {
            case SelectionRequest:
                if (ReadUInt32(eventData, 8) != _window) return false;
                HandleSelectionRequest(eventData);
                return true;
            case SelectionClear:
                if (ReadUInt32(eventData, 8) != _window || ReadUInt32(eventData, 12) != _clipboard) return false;
                _ownedText = null;
                return true;
            case SelectionNotify:
                uint requestor = ReadUInt32(eventData, 8);
                if (ReadUInt32(eventData, 12) != _clipboard || !_reads.TryGetValue(requestor, out PendingRead? read)) return false;
                HandleSelectionNotify(eventData, read);
                return true;
            case PropertyNotify:
                if (HandlePropertyNotify(eventData)) return true;
                return false;
            default:
                return false;
        }
    }

    internal void Tick()
    {
        int now = Environment.TickCount;
        foreach (PendingRead read in _reads.Values.ToArray())
        {
            if (now - read.Deadline >= 0)
                FinishRead(read, new(ClipboardStatus.TimedOut, Detail: "The X11 clipboard read timed out."));
        }

        foreach (var (key, transfer) in _outgoing.ToArray())
        {
            if (now - transfer.Deadline < 0) continue;
            FinishOutgoingTransfer(key);
            TryDeleteProperty(key.Requestor, key.Property);
        }
    }

    internal int PollTimeoutMilliseconds
    {
        get
        {
            int? nearest = null;
            foreach (PendingRead read in _reads.Values)
            {
                int remaining = Math.Max(0, read.Deadline - Environment.TickCount);
                nearest = nearest is null ? remaining : Math.Min(nearest.Value, remaining);
            }
            foreach (OutgoingTransfer transfer in _outgoing.Values)
            {
                int remaining = Math.Max(0, transfer.Deadline - Environment.TickCount);
                nearest = nearest is null ? remaining : Math.Min(nearest.Value, remaining);
            }
            return nearest ?? -1;
        }
    }

    private void HandleSelectionRequest(nint eventData)
    {
        uint requestor = ReadUInt32(eventData, 12);
        uint target = ReadUInt32(eventData, 20);
        uint property = ReadUInt32(eventData, 24);
        if (property == 0) property = target;

        bool accepted = false;
        if (_ownedText is not null && target == _targets)
        {
            uint[] targets = [_targets, _utf8String];
            accepted = ChangeProperty(requestor, property, 4, 32, targets);
        }
        else if (_ownedText is not null && target == _utf8String)
        {
            if (_ownedText.Length <= IncrementalThresholdBytes)
                accepted = ChangeProperty(requestor, property, _utf8String, 8, _ownedText);
            if (!accepted)
                accepted = BeginOutgoingTransfer(requestor, property);
        }

        SendSelectionNotify(requestor, ReadUInt32(eventData, 16), target, accepted ? property : 0,
            ReadUInt32(eventData, 4));
    }

    private bool BeginOutgoingTransfer(uint requestor, uint property)
    {
        var key = (requestor, property);
        if (_outgoing.ContainsKey(key) || _ownedText is null) return false;
        try
        {
            SelectPropertyChanges(requestor);
            uint[] length = [checked((uint)_ownedText.Length)];
            if (!ChangeProperty(requestor, property, _incr, 32, length))
            {
                StopWatchingRequestorIfIdle(requestor);
                return false;
            }
            _outgoing.Add(key, new(_ownedText, 0, Environment.TickCount + TransferTimeoutMilliseconds));
            return true;
        }
        catch
        {
            return false;
        }
    }

    private bool HandlePropertyNotify(nint eventData)
    {
        uint window = ReadUInt32(eventData, 4);
        uint property = ReadUInt32(eventData, 8);
        byte state = Marshal.ReadByte(eventData, 16);
        if (state == PropertyNewValue && property == _readProperty && _reads.TryGetValue(window, out PendingRead? read) && read.Incremental)
        {
            ReadIncomingChunk(read);
            return true;
        }

        if (state != PropertyDelete) return false;
        var key = (window, property);
        if (!_outgoing.TryGetValue(key, out OutgoingTransfer? transfer)) return false;
        SendOutgoingChunk(key, transfer);
        return true;
    }

    private void SendOutgoingChunk((uint Requestor, uint Property) key, OutgoingTransfer transfer)
    {
        try
        {
            int remaining = transfer.Bytes.Length - transfer.Offset;
            int count = Math.Min(TransferChunkBytes, Math.Max(0, remaining));
            ReadOnlySpan<byte> chunk = transfer.Bytes.AsSpan(transfer.Offset, count);
            if (!ChangeProperty(key.Requestor, key.Property, _utf8String, 8, chunk))
            {
                FinishOutgoingTransfer(key);
                return;
            }

            if (count == 0)
                FinishOutgoingTransfer(key);
            else
            {
                transfer.Offset += count;
                transfer.Deadline = Environment.TickCount + TransferTimeoutMilliseconds;
            }
        }
        catch
        {
            FinishOutgoingTransfer(key);
        }
    }

    private void FinishOutgoingTransfer((uint Requestor, uint Property) key)
    {
        if (!_outgoing.Remove(key)) return;
        StopWatchingRequestorIfIdle(key.Requestor);
    }

    private void StopWatchingRequestorIfIdle(uint requestor)
    {
        if (_outgoing.Keys.Any(key => key.Requestor == requestor)) return;
        try
        {
            uint mask = 0;
            Check(xcb_change_window_attributes_checked(_connection, requestor, 1u << 11, &mask),
                "stop watching clipboard requestor");
        }
        catch { }
    }

    private void HandleSelectionNotify(nint eventData, PendingRead read)
    {
        if (ReadUInt32(eventData, 16) != _utf8String) return;
        uint property = ReadUInt32(eventData, 20);
        if (property == 0)
        {
            FinishRead(read, new(ClipboardStatus.UnsupportedFormat, Detail: "The X11 clipboard owner did not provide UTF8_STRING."));
            return;
        }

        try
        {
            ReadPropertyResult result = GetProperty(read.Window, property, delete: true);
            if (result.Type == _incr)
            {
                read.Incremental = true;
                Flush();
                return;
            }
            FinishRead(read, DecodeProperty(result), propertyAlreadyDeleted: true);
        }
        catch (Exception error) { FinishRead(read, new(ClipboardStatus.Failed, Detail: error.Message)); }
    }

    private void ReadIncomingChunk(PendingRead read)
    {
        try
        {
            ReadPropertyResult result = GetProperty(read.Window, _readProperty, delete: true);
            if (result.Type == 0)
            {
                FinishRead(read, new(ClipboardStatus.Failed, Detail: "The X11 clipboard owner returned an empty property."), propertyAlreadyDeleted: true);
                return;
            }
            if (result.BytesAfter != 0)
            {
                FinishRead(read, new(ClipboardStatus.InvalidText, Detail: $"Clipboard text exceeds the {MaximumBytes}-byte X11 limit."), propertyAlreadyDeleted: true);
                return;
            }
            if (result.Value.Length == 0)
            {
                FinishRead(read, Decode(read.Bytes![..read.Count]), propertyAlreadyDeleted: true);
                return;
            }
            if (result.Type != _utf8String || result.Format != 8)
            {
                FinishRead(read, new(ClipboardStatus.UnsupportedFormat, Detail: "The X11 clipboard owner changed format during transfer."), propertyAlreadyDeleted: true);
                return;
            }
            if (result.Value.Length > MaximumBytes - read.Count)
            {
                FinishRead(read, new(ClipboardStatus.InvalidText, Detail: $"Clipboard text exceeds the {MaximumBytes}-byte X11 limit."), propertyAlreadyDeleted: true);
                return;
            }
            EnsureReadCapacity(read, read.Count + result.Value.Length);
            result.Value.CopyTo(read.Bytes!, read.Count);
            read.Count += result.Value.Length;
            Flush();
        }
        catch (Exception error)
        {
            FinishRead(read, new(ClipboardStatus.Failed, Detail: error.Message));
        }
    }

    private ClipboardReadResult DecodeProperty(ReadPropertyResult result)
    {
        if (result.Type == 0) return new(ClipboardStatus.NoText);
        if (result.Type != _utf8String || result.Format != 8)
            return new(ClipboardStatus.UnsupportedFormat, Detail: "The X11 clipboard owner did not provide UTF8_STRING.");
        if (result.BytesAfter != 0)
            return new(ClipboardStatus.InvalidText, Detail: $"Clipboard text exceeds the {MaximumBytes}-byte X11 limit.");
        return Decode(result.Value);
    }

    private ClipboardReadResult Decode(byte[] bytes)
    {
        try { return new(ClipboardStatus.Success, _utf8.GetString(bytes)); }
        catch (DecoderFallbackException error) { return new(ClipboardStatus.InvalidText, Detail: error.Message); }
    }

    private void FinishRead(PendingRead read, ClipboardReadResult result, bool propertyAlreadyDeleted = false)
    {
        if (!_reads.Remove(read.Window)) return;
        if (!propertyAlreadyDeleted) TryDeleteProperty(read.Window, _readProperty);
        DestroyReadWindow(read.Window);
        read.Completed(result);
    }

    private static void EnsureReadCapacity(PendingRead read, int required)
    {
        if (read.Bytes is { } bytes && bytes.Length >= required) return;

        int capacity = read.Bytes?.Length ?? Math.Min(TransferChunkBytes * 2, MaximumBytes);
        while (capacity < required)
            capacity = Math.Min(MaximumBytes, checked(capacity * 2));
        byte[]? updatedBytes = read.Bytes;
        Array.Resize(ref updatedBytes, capacity);
        read.Bytes = updatedBytes;
    }

    private uint GetSelectionOwner()
    {
        Cookie cookie = xcb_get_selection_owner(_connection, _clipboard);
        nint error = 0;
        nint reply = xcb_get_selection_owner_reply(_connection, cookie, &error);
        if (error != 0) NativeMemory.Free((void*)error);
        if (reply == 0) throw new InvalidOperationException("Could not query the X11 clipboard owner.");
        try { return ReadUInt32(reply, 8); }
        finally { NativeMemory.Free((void*)reply); }
    }

    private ReadPropertyResult GetProperty(uint window, uint property, bool delete)
    {
        Cookie cookie = xcb_get_property(_connection, delete ? (byte)1 : (byte)0, window, property,
            0, 0, MaximumBytes / 4 + 1);
        nint error = 0;
        nint reply = xcb_get_property_reply(_connection, cookie, &error);
        if (error != 0) NativeMemory.Free((void*)error);
        if (reply == 0) throw new InvalidOperationException("Could not read the X11 clipboard property.");
        try
        {
            byte format = Marshal.ReadByte(reply, 1);
            uint type = ReadUInt32(reply, 8);
            uint bytesAfter = ReadUInt32(reply, 12);
            uint valueLength = ReadUInt32(reply, 16);
            int byteLength = checked((int)(valueLength * (uint)(format / 8)));
            if (byteLength > MaximumBytes) return new(type, format, bytesAfter + (uint)byteLength, []);
            byte[] value = new byte[byteLength];
            if (byteLength > 0) Marshal.Copy(reply + 32, value, 0, byteLength);
            return new(type, format, bytesAfter, value);
        }
        finally { NativeMemory.Free((void*)reply); }
    }

    private bool ChangeProperty(uint window, uint property, uint type, byte format, byte[] bytes)
    {
        fixed (byte* pointer = bytes)
            return ChangeProperty(window, property, type, format, (void*)pointer, checked((uint)bytes.Length));
    }

    private bool ChangeProperty(uint window, uint property, uint type, byte format, uint[] values)
    {
        fixed (uint* pointer = values)
            return ChangeProperty(window, property, type, format, pointer, checked((uint)values.Length));
    }

    private bool ChangeProperty(uint window, uint property, uint type, byte format, ReadOnlySpan<byte> bytes)
    {
        fixed (byte* pointer = bytes)
            return ChangeProperty(window, property, type, format, (void*)pointer, checked((uint)bytes.Length));
    }

    private bool ChangeProperty(uint window, uint property, uint type, byte format, void* data, uint length)
    {
        try
        {
            Check(xcb_change_property_checked(_connection, 0, window, property, type, format, length, data), "write clipboard property");
            return true;
        }
        catch { return false; }
    }

    private void SelectPropertyChanges(uint window)
    {
        uint mask = 1u << 22;
        Check(xcb_change_window_attributes_checked(_connection, window, 1u << 11, &mask), "watch clipboard requestor");
    }

    private void DeleteProperty(uint window, uint property) =>
        Check(xcb_delete_property_checked(_connection, window, property), "delete clipboard property");

    private void TryDeleteProperty(uint window, uint property)
    {
        try { DeleteProperty(window, property); }
        catch { }
    }

    private void SendSelectionNotify(uint requestor, uint selection, uint target, uint property, uint time)
    {
        byte[] data = new byte[32];
        fixed (byte* pointer = data)
        {
            pointer[0] = SelectionNotify;
            Marshal.WriteInt32((nint)pointer, 4, unchecked((int)time));
            Marshal.WriteInt32((nint)pointer, 8, unchecked((int)requestor));
            Marshal.WriteInt32((nint)pointer, 12, unchecked((int)selection));
            Marshal.WriteInt32((nint)pointer, 16, unchecked((int)target));
            Marshal.WriteInt32((nint)pointer, 20, unchecked((int)property));
            try { Check(xcb_send_event_checked(_connection, 0, requestor, 0, pointer), "send clipboard response"); }
            catch { }
        }
    }

    private void Flush()
    {
        if (Xcb.xcb_flush(_connection) < 0) throw new InvalidOperationException("Could not flush X11 clipboard requests.");
    }

    private static uint ReadUInt32(nint pointer, int offset) => unchecked((uint)Marshal.ReadInt32(pointer, offset));

    private void Check(uint sequence, string operation)
    {
        nint error = xcb_request_check(_connection, new Cookie(sequence));
        if (error == 0) return;
        byte code = Marshal.ReadByte(error, 1);
        NativeMemory.Free((void*)error);
        throw new InvalidOperationException($"X11 {operation} failed (protocol error {code}).");
    }

    private static uint GenerateId(nint connection) => xcb_generate_id(connection);

    private uint CreateReadWindow()
    {
        uint window = GenerateId(_connection);
        uint[] values = [1u << 22];
        fixed (uint* valuePointer = values)
        {
            Check(xcb_create_window_checked(_connection, 0, window, _screenRoot, 0, 0, 1, 1, 0, 2,
                0, 1u << 11, valuePointer), "create clipboard read window");
        }
        return window;
    }

    private void DestroyReadWindow(uint window)
    {
        try { Check(xcb_destroy_window_checked(_connection, window), "destroy clipboard read window"); }
        catch { }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        foreach (PendingRead read in _reads.Values.ToArray())
            FinishRead(read, new(ClipboardStatus.Cancelled, Detail: "The X11 context closed."));
        foreach (var key in _outgoing.Keys.ToArray()) FinishOutgoingTransfer(key);
        try { Check(xcb_destroy_window_checked(_connection, _window), "destroy clipboard window"); }
        catch { }
    }

    private sealed class OutgoingTransfer(byte[] bytes, int offset, int deadline)
    {
        internal byte[] Bytes { get; } = bytes;
        internal int Offset { get; set; } = offset;
        internal int Deadline { get; set; } = deadline;
    }

    private sealed class PendingRead(Action<ClipboardReadResult> completed, uint window, int deadline)
    {
        internal Action<ClipboardReadResult> Completed { get; } = completed;
        internal uint Window { get; } = window;
        internal int Deadline { get; } = deadline;
        internal byte[]? Bytes { get; set; }
        internal int Count { get; set; }
        internal bool Incremental { get; set; }
    }

    private readonly record struct ReadPropertyResult(uint Type, byte Format, uint BytesAfter, byte[] Value);
    [StructLayout(LayoutKind.Sequential)] private struct Cookie
    {
        internal uint Sequence;
        internal Cookie(uint sequence) => Sequence = sequence;
    }

    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)] private static extern uint xcb_create_window_checked(nint c, byte depth, uint id, uint parent, short x, short y, ushort width, ushort height, ushort border, ushort kind, uint visual, uint mask, uint* values);
    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)] private static extern uint xcb_generate_id(nint c);
    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)] private static extern Cookie xcb_get_selection_owner(nint c, uint selection);
    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)] private static extern nint xcb_get_selection_owner_reply(nint c, Cookie cookie, nint* error);
    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)] private static extern uint xcb_set_selection_owner_checked(nint c, uint owner, uint selection, uint time);
    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)] private static extern uint xcb_convert_selection_checked(nint c, uint requestor, uint selection, uint target, uint property, uint time);
    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)] private static extern Cookie xcb_get_property(nint c, byte delete, uint window, uint property, uint type, uint offset, uint length);
    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)] private static extern nint xcb_get_property_reply(nint c, Cookie cookie, nint* error);
    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)] private static extern uint xcb_change_property_checked(nint c, byte mode, uint window, uint property, uint type, byte format, uint length, void* data);
    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)] private static extern uint xcb_change_window_attributes_checked(nint c, uint window, uint mask, uint* values);
    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)] private static extern uint xcb_delete_property_checked(nint c, uint window, uint property);
    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)] private static extern uint xcb_send_event_checked(nint c, byte propagate, uint destination, uint eventMask, byte* eventData);
    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)] private static extern uint xcb_destroy_window_checked(nint c, uint window);
    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)] private static extern nint xcb_request_check(nint c, Cookie cookie);
    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)] private static extern int xcb_flush(nint c);
}
