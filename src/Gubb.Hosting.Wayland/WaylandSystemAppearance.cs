using System.Runtime.InteropServices;
using System.Text;
using Gubb.Hosting;

namespace Gubb.Hosting.Wayland;

/// <summary>Owns the user message bus for desktop appearance and the FileChooser portal.</summary>
internal sealed class WaylandSystemAppearance : IDisposable
{
    private const string BusName = "org.freedesktop.portal.Desktop";
    private const string ObjectPath = "/org/freedesktop/portal/desktop";
    private const string InterfaceName = "org.freedesktop.portal.Settings";
    private const string Namespace = "org.freedesktop.appearance";
    private const string Key = "color-scheme";
    private const string FileChooserInterface = "org.freedesktop.portal.FileChooser";
    private const string RequestInterface = "org.freedesktop.portal.Request";
    private const string PortalPath = "/org/freedesktop/portal/desktop";
    private const string BusInterface = "org.freedesktop.DBus";
    private const string BusPath = "/org/freedesktop/DBus";
    private const ulong NoTimeout = ulong.MaxValue;

    private readonly nint bus;
    private readonly MessageHandler appearanceHandler;
    private readonly List<PortalFolderRequest> folderRequests = [];
    private nint appearanceSlot;
    private UiSystemAppearance current = UiSystemAppearance.Unavailable;
    private UiSystemAppearance? pending;
    private bool appearanceAttempted;
    private bool disposed;

    private WaylandSystemAppearance(nint bus)
    {
        this.bus = bus;
        appearanceHandler = HandleSettingChanged;
    }

    internal static WaylandSystemAppearance? TryConnect()
    {
        nint bus = 0;
        WaylandSystemAppearance? result = null;
        try
        {
            Check(sd_bus_open_user(out bus), "connect to the user message bus");
            result = new WaylandSystemAppearance(bus);
            bus = 0;
            return result;
        }
        catch
        {
            result?.Dispose();
            if (bus != 0) sd_bus_unref(bus);
            return null;
        }
    }

    internal UiSystemAppearance ReadAppearance()
    {
        if (disposed || appearanceAttempted) return current;

        appearanceAttempted = true;
        string match = $"type='signal',sender='{BusName}'," +
            $"path='{ObjectPath}',interface='{InterfaceName}',member='SettingChanged'";
        try
        {
            Check(sd_bus_add_match(bus, out appearanceSlot, match, appearanceHandler, 0),
                "subscribe to desktop appearance changes");
            UiSystemAppearance initial = ReadInitialValue();
            if (pending is null) current = initial;
        }
        catch
        {
            if (appearanceSlot != 0) sd_bus_slot_unref(appearanceSlot);
            appearanceSlot = 0;
        }

        return current;
    }

    internal bool TryTakeChange(out UiSystemAppearance appearance)
    {
        if (pending is { } next)
        {
            pending = null;
            appearance = next;
            return true;
        }

        appearance = UiSystemAppearance.Unavailable;
        return false;
    }

    internal int Descriptor => checked((int)Check(sd_bus_get_fd(bus), "get the user message bus descriptor"));
    internal short Events => checked((short)Check(sd_bus_get_events(bus), "get user message bus events"));

    internal int TimeoutMilliseconds
    {
        get
        {
            int result = sd_bus_get_timeout(bus, out ulong deadlineUsec);
            if (result < 0)
                throw new InvalidOperationException($"Reading the desktop message bus timeout failed with {result}.");
            if (deadlineUsec == NoTimeout) return -1;

            ulong nowUsec = MonotonicMicroseconds();
            if (deadlineUsec <= nowUsec) return 0;
            ulong remainingUsec = deadlineUsec - nowUsec;
            ulong milliseconds = remainingUsec / 1000 + (remainingUsec % 1000 == 0 ? 0UL : 1UL);
            return (int)Math.Min(milliseconds, int.MaxValue);
        }
    }

    internal IDisposable StartFolderPicker(string parentHandle, string? currentFolder,
        Action<UiFilePickerResult> completed)
    {
        if (disposed) throw new ObjectDisposedException(nameof(WaylandSystemAppearance));
        uint version;
        try { version = ReadFileChooserVersion(); }
        catch (Exception error)
        {
            throw new NotSupportedException("The desktop file chooser portal version could not be read.", error);
        }
        if (version < 3)
            throw new NotSupportedException("The desktop file chooser portal does not support folder selection (version 3 is required).");

        var request = new PortalFolderRequest(this, parentHandle, currentFolder, completed);
        folderRequests.Add(request);
        try
        {
            request.Start();
            return request;
        }
        catch
        {
            folderRequests.Remove(request);
            request.Abort();
            throw;
        }
    }

    private uint ReadFileChooserVersion()
    {
        nint request = 0;
        nint reply = 0;
        try
        {
            Check(sd_bus_message_new_method_call(bus, out request, BusName, ObjectPath,
                "org.freedesktop.DBus.Properties", "Get"), "create the FileChooser version request");
            AppendString(request, FileChooserInterface);
            AppendString(request, "version");
            Check(sd_bus_call(bus, request, 2_000_000, 0, out reply), "read the FileChooser portal version");
            if (sd_bus_message_enter_container(reply, (byte)'v', "u") <= 0) return 0;
            int read = sd_bus_message_read_basic(reply, (byte)'u', out uint version);
            return read > 0 && sd_bus_message_exit_container(reply) >= 0 ? version : 0;
        }
        finally
        {
            if (reply != 0) sd_bus_message_unref(reply);
            if (request != 0) sd_bus_message_unref(request);
        }
    }

    /// <summary>Processes bus traffic until libsystemd reports that the connection is idle.</summary>
    internal void ProcessPending()
    {
        if (disposed) return;
        while (true)
        {
            int result = sd_bus_process(bus, 0);
            if (result < 0) throw new InvalidOperationException($"Processing the desktop appearance message bus failed with {result}.");
            if (result == 0) return;
        }
    }

    internal void FailFolderRequests(Exception failure)
    {
        foreach (PortalFolderRequest request in folderRequests.ToArray())
            request.Fail(failure);
    }

    private UiSystemAppearance ReadInitialValue()
    {
        nint request = 0;
        nint reply = 0;
        try
        {
            Check(sd_bus_message_new_method_call(bus, out request, BusName, ObjectPath, InterfaceName, "ReadAll"), "create the Settings.ReadAll request");
            Check(sd_bus_message_open_container(request, (byte)'a', "s"), "open the Settings.ReadAll namespace list");
            AppendString(request, Namespace);
            Check(sd_bus_message_close_container(request), "close the Settings.ReadAll namespace list");
            Check(sd_bus_call(bus, request, 2_000_000, 0, out reply), "read the desktop colour preference");
            return ReadColourScheme(reply);
        }
        catch
        {
            return UiSystemAppearance.Unavailable;
        }
        finally
        {
            if (reply != 0) sd_bus_message_unref(reply);
            if (request != 0) sd_bus_message_unref(request);
        }
    }

    private static UiSystemAppearance ReadColourScheme(nint message)
    {
        if (sd_bus_message_enter_container(message, (byte)'a', "{sa{sv}}") <= 0) return UiSystemAppearance.Unavailable;
        UiSystemAppearance appearance = UiSystemAppearance.Unavailable;
        while (true)
        {
            int enteredNamespace = sd_bus_message_enter_container(message, (byte)'e', "sa{sv}");
            if (enteredNamespace == 0) break;
            if (enteredNamespace < 0) return UiSystemAppearance.Unavailable;

            string? section = ReadString(message);
            if (section is null) return UiSystemAppearance.Unavailable;
            bool isAppearance = string.Equals(section, Namespace, StringComparison.Ordinal);
            if (sd_bus_message_enter_container(message, (byte)'a', "{sv}") <= 0) return UiSystemAppearance.Unavailable;
            while (true)
            {
                int enteredSetting = sd_bus_message_enter_container(message, (byte)'e', "sv");
                if (enteredSetting == 0) break;
                if (enteredSetting < 0) return UiSystemAppearance.Unavailable;

                string? key = ReadString(message);
                if (key is null) return UiSystemAppearance.Unavailable;
                if (isAppearance && string.Equals(key, Key, StringComparison.Ordinal))
                {
                    appearance = ReadVariantScheme(message);
                }
                else if (sd_bus_message_skip(message, "v") < 0)
                {
                    return UiSystemAppearance.Unavailable;
                }

                if (sd_bus_message_exit_container(message) < 0) return UiSystemAppearance.Unavailable;
            }

            if (sd_bus_message_exit_container(message) < 0) return UiSystemAppearance.Unavailable;
            if (sd_bus_message_exit_container(message) < 0) return UiSystemAppearance.Unavailable;
        }

        if (sd_bus_message_exit_container(message) < 0) return UiSystemAppearance.Unavailable;
        return appearance;
    }

    private static UiSystemAppearance ReadVariantScheme(nint message)
    {
        if (sd_bus_message_enter_container(message, (byte)'v', "u") <= 0) return UiSystemAppearance.Unavailable;
        uint value = 0;
        int read = sd_bus_message_read_basic(message, (byte)'u', out value);
        if (sd_bus_message_exit_container(message) < 0 || read <= 0) return UiSystemAppearance.Unavailable;
        return Map(value);
    }

    internal static UiSystemAppearance Map(uint value) => value switch
    {
        1 => UiSystemAppearance.Dark,
        2 => UiSystemAppearance.Light,
        _ => UiSystemAppearance.NoPreference
    };

    private int HandleSettingChanged(nint message, nint userdata, nint error)
    {
        try
        {
            if (!string.Equals(ReadString(message), Namespace, StringComparison.Ordinal)) return 0;
            if (!string.Equals(ReadString(message), Key, StringComparison.Ordinal)) return 0;
            UiSystemAppearance next = ReadVariantScheme(message);
            current = next;
            pending = next;
            return 0;
        }
        catch
        {
            return 0;
        }
    }

    private sealed class PortalFolderRequest : IDisposable
    {
        private readonly WaylandSystemAppearance _portal;
        private readonly string _parentHandle;
        private readonly string? _currentFolder;
        private readonly Action<UiFilePickerResult> _completed;
        private readonly MessageHandler _ownerChangedHandler;
        private readonly MessageHandler _responseHandler;
        private readonly MessageHandler _replyHandler;
        private nint _ownerChangedSlot;
        private nint _responseSlot;
        private nint _callSlot;
        private string? _requestPath;
        private bool _closeSent;
        private bool _cancelRequested;
        private bool _finished;

        internal PortalFolderRequest(WaylandSystemAppearance portal, string parentHandle,
            string? currentFolder, Action<UiFilePickerResult> completed)
        {
            _portal = portal;
            _parentHandle = parentHandle;
            _currentFolder = currentFolder;
            _completed = completed;
            _ownerChangedHandler = HandleOwnerChanged;
            _responseHandler = HandleResponse;
            _replyHandler = HandleOpenReply;
        }

        internal void Start()
        {
            string token = $"gubb_{Guid.NewGuid():N}";
            if (sd_bus_get_unique_name(_portal.bus, out nint uniqueName) < 0 || uniqueName == 0)
                throw new InvalidOperationException("The user message bus did not provide a connection name for the folder chooser.");
            string sender = Marshal.PtrToStringUTF8(uniqueName) ??
                throw new InvalidOperationException("The user message bus returned an invalid connection name.");
            string senderPath = sender.TrimStart(':').Replace('.', '_');
            _requestPath = $"{PortalPath}/request/{senderPath}/{token}";
            string ownerMatch = $"type='signal',sender='{BusInterface}'," +
                $"path='{BusPath}',interface='{BusInterface}',member='NameOwnerChanged',arg0='{BusName}'";
            Check(sd_bus_add_match(_portal.bus, out _ownerChangedSlot, ownerMatch, _ownerChangedHandler, 0),
                "subscribe to desktop folder chooser service changes");
            string match = $"type='signal',sender='{BusName}',interface='{RequestInterface}',member='Response'";
            Check(sd_bus_add_match(_portal.bus, out _responseSlot, match, _responseHandler, 0),
                "subscribe to the folder chooser response");

            nint message = 0;
            try
            {
                Check(sd_bus_message_new_method_call(_portal.bus, out message, BusName, ObjectPath,
                    FileChooserInterface, "OpenFile"), "create the folder chooser request");
                AppendString(message, _parentHandle);
                AppendString(message, "Select folder");
                AppendOptions(message, token, _currentFolder);
                Check(sd_bus_call_async(_portal.bus, out _callSlot, message, _replyHandler, 0, 0),
                    "send the folder chooser request");
            }
            finally
            {
                if (message != 0) sd_bus_message_unref(message);
            }
        }

        private int HandleOpenReply(nint message, nint userdata, nint error)
        {
            if (_finished) return 1;
            try
            {
                if (sd_bus_message_is_method_error(message, null) > 0)
                {
                    Finish(UiFilePickerResult.Create(UiFilePickerStatus.Failed,
                        "The desktop folder chooser could not be opened."));
                    return 1;
                }

                string? requestPath = ReadString(message, (byte)'o');
                if (string.IsNullOrEmpty(requestPath))
                {
                    Finish(UiFilePickerResult.Create(UiFilePickerStatus.Failed,
                        "The desktop folder chooser returned no request handle."));
                    return 1;
                }

                if (!string.Equals(_requestPath, requestPath, StringComparison.Ordinal))
                {
                    Finish(UiFilePickerResult.Create(UiFilePickerStatus.Failed,
                        "The desktop folder chooser returned an unexpected request handle."));
                    return 1;
                }
                if (_cancelRequested)
                {
                    ClosePortalRequest();
                    Finish(UiFilePickerResult.Create(UiFilePickerStatus.Cancelled));
                    return 1;
                }
                return 1;
            }
            catch (Exception failure)
            {
                Finish(UiFilePickerResult.Create(UiFilePickerStatus.Failed,
                    $"The desktop folder chooser reply could not be processed: {failure.Message}"));
                return 1;
            }
        }

        private int HandleOwnerChanged(nint message, nint userdata, nint error)
        {
            if (_finished) return 0;

            try
            {
                string? name = ReadString(message, (byte)'s');
                string? oldOwner = ReadString(message, (byte)'s');
                string? newOwner = ReadString(message, (byte)'s');
                if (name is null || oldOwner is null || newOwner is null)
                    throw new InvalidDataException("The desktop message bus returned an invalid NameOwnerChanged signal.");
                if (!string.Equals(name, BusName, StringComparison.Ordinal)) return 0;
                if (oldOwner.Length == 0) return 0;
                if (string.Equals(oldOwner, newOwner, StringComparison.Ordinal)) return 0;

                string detail = newOwner.Length == 0
                    ? "The desktop folder chooser service stopped while a folder was being selected."
                    : "The desktop folder chooser service changed owners while a folder was being selected.";
                Finish(UiFilePickerResult.Create(UiFilePickerStatus.Failed, detail));
            }
            catch (Exception failure)
            {
                Finish(UiFilePickerResult.Create(UiFilePickerStatus.Failed,
                    $"The desktop folder chooser service change could not be read: {failure.Message}"));
            }
            return 0;
        }

        private int HandleResponse(nint message, nint userdata, nint error)
        {
            if (_finished) return 0;
            try
            {
                string? responsePath = ReadPath(message);
                if (!string.Equals(responsePath, _requestPath, StringComparison.Ordinal))
                    return 0;

                int read = sd_bus_message_read_basic(message, (byte)'u', out uint responseCode);
                if (read <= 0) return 0;
                string[] uris = ReadUris(message);
                HandleResponseData(responseCode, uris);
            }
            catch (Exception failure)
            {
                Finish(UiFilePickerResult.Create(UiFilePickerStatus.Failed, failure.Message));
            }
            return 0;
        }

        private void HandleResponseData(uint code, string[] uris)
        {
            if (code == 1)
            {
                Finish(UiFilePickerResult.Create(UiFilePickerStatus.Cancelled));
                return;
            }
            if (code != 0)
            {
                Finish(UiFilePickerResult.Create(UiFilePickerStatus.Failed,
                    "The desktop folder chooser reported an error."));
                return;
            }
            if (uris.Length != 1 || !Uri.TryCreate(uris[0], UriKind.Absolute, out Uri? selected) || !selected.IsFile)
            {
                Finish(UiFilePickerResult.Create(UiFilePickerStatus.Failed,
                    "The desktop folder chooser did not return one absolute local folder."));
                return;
            }

            if (selected.Host.Length != 0 && !string.Equals(selected.Host, "localhost", StringComparison.OrdinalIgnoreCase))
            {
                Finish(UiFilePickerResult.Create(UiFilePickerStatus.Failed,
                    "The desktop folder chooser did not return one absolute local folder."));
                return;
            }

            string folderPath = selected.LocalPath;
            if (string.IsNullOrEmpty(folderPath) || !Path.IsPathFullyQualified(folderPath))
            {
                Finish(UiFilePickerResult.Create(UiFilePickerStatus.Failed,
                    "The desktop folder chooser did not return one absolute local folder."));
                return;
            }

            FilePickerCheckResult check = FilePickerSelection.CheckDirectory(folderPath);
            UiFilePickerResult result = check.Status == UiFilePickerStatus.Selected
                ? UiFilePickerResult.Selected(check.Path!, UiFilePickerMode.OpenFolder)
                : UiFilePickerResult.Create(check.Status, check.Error);
            Finish(result);
        }

        internal void Cancel()
        {
            if (_finished) return;
            _cancelRequested = true;
            if (_requestPath is null) return;
            try { ClosePortalRequest(); }
            catch (Exception failure)
            {
                Finish(UiFilePickerResult.Create(UiFilePickerStatus.Failed,
                    $"The desktop folder chooser could not close: {failure.Message}"));
                return;
            }
            Finish(UiFilePickerResult.Create(UiFilePickerStatus.Cancelled));
        }

        internal void Fail(Exception failure)
        {
            if (_finished) return;
            Finish(UiFilePickerResult.Create(UiFilePickerStatus.Failed,
                $"The desktop message bus failed while the folder chooser was open: {failure.Message}"));
        }

        internal void CloseForBusDisposal()
        {
            if (_finished) return;
            if (_requestPath is null)
            {
                Finish(UiFilePickerResult.Create(UiFilePickerStatus.Cancelled));
                return;
            }

            Cancel();
        }

        private void Finish(UiFilePickerResult result)
        {
            if (_finished) return;
            _finished = true;
            _portal.folderRequests.Remove(this);
            ReleaseSlots();
            _completed(result);
        }

        private void ClosePortalRequest()
        {
            if (_closeSent || _requestPath is null) return;
            _closeSent = true;
            nint close = 0;
            try
            {
                Check(sd_bus_message_new_method_call(_portal.bus, out close, BusName, _requestPath,
                    RequestInterface, "Close"), "create the folder chooser close request");
                Check(sd_bus_send(_portal.bus, close, out _), "send the folder chooser close request");
                Check(sd_bus_flush(_portal.bus), "flush the folder chooser close request");
            }
            finally
            {
                if (close != 0) sd_bus_message_unref(close);
            }
        }

        private void ReleaseSlots()
        {
            if (_ownerChangedSlot != 0)
            {
                sd_bus_slot_unref(_ownerChangedSlot);
                _ownerChangedSlot = 0;
            }
            if (_callSlot != 0)
            {
                sd_bus_slot_unref(_callSlot);
                _callSlot = 0;
            }
            if (_responseSlot != 0)
            {
                sd_bus_slot_unref(_responseSlot);
                _responseSlot = 0;
            }
        }

        internal void Abort()
        {
            if (_finished) return;
            _finished = true;
            ReleaseSlots();
        }

        public void Dispose()
        {
            if (_finished) return;
            Cancel();
        }

        private static string? ReadPath(nint message)
        {
            nint value = sd_bus_message_get_path(message);
            return value == 0 ? null : Marshal.PtrToStringUTF8(value);
        }

        private static string[] ReadUris(nint message)
        {
            List<string> uris = [];
            int enteredOptions = sd_bus_message_enter_container(message, (byte)'a', "{sv}");
            if (enteredOptions <= 0) return [];
            while (true)
            {
                int enteredEntry = sd_bus_message_enter_container(message, (byte)'e', "sv");
                if (enteredEntry == 0) break;
                if (enteredEntry < 0) return [];
                string? key = ReadString(message, (byte)'s');
                if (string.Equals(key, "uris", StringComparison.Ordinal))
                {
                    if (sd_bus_message_enter_container(message, (byte)'v', "as") <= 0 ||
                        sd_bus_message_enter_container(message, (byte)'a', "s") <= 0)
                        return [];
                    while (true)
                    {
                        string? uri = ReadString(message, (byte)'s');
                        if (uri is null) break;
                        uris.Add(uri);
                    }
                    if (sd_bus_message_exit_container(message) < 0 || sd_bus_message_exit_container(message) < 0)
                        return [];
                }
                else if (sd_bus_message_skip(message, "v") < 0)
                {
                    return [];
                }
                if (sd_bus_message_exit_container(message) < 0) return [];
            }
            if (sd_bus_message_exit_container(message) < 0) return [];
            return uris.ToArray();
        }

        private static void AppendOptions(nint message, string token, string? currentFolder)
        {
            Check(sd_bus_message_open_container(message, (byte)'a', "{sv}"), "open folder chooser options");
            AppendStringOption(message, "handle_token", token);
            AppendBooleanOption(message, "modal", true);
            AppendBooleanOption(message, "directory", true);
            if (currentFolder is not null)
            {
                byte[] path = Encoding.UTF8.GetBytes(currentFolder + "\0");
                AppendByteArrayOption(message, "current_folder", path);
            }
            Check(sd_bus_message_close_container(message), "close folder chooser options");
        }

        private static void AppendStringOption(nint message, string key, string value)
        {
            OpenVariant(message, key, "s");
            AppendString(message, value);
            CloseVariant(message);
        }

        private static void AppendBooleanOption(nint message, string key, bool value)
        {
            OpenVariant(message, key, "b");
            uint boolean = value ? 1u : 0u;
            nint booleanMemory = Marshal.AllocHGlobal(sizeof(uint));
            try
            {
                Marshal.WriteInt32(booleanMemory, checked((int)boolean));
                Check(sd_bus_message_append_basic(message, (byte)'b', booleanMemory), "append a folder chooser boolean option");
            }
            finally { Marshal.FreeHGlobal(booleanMemory); }
            CloseVariant(message);
        }

        private static void AppendByteArrayOption(nint message, string key, byte[] value)
        {
            OpenVariant(message, key, "ay");
            nint bytes = Marshal.AllocHGlobal(value.Length);
            try
            {
                Marshal.Copy(value, 0, bytes, value.Length);
                Check(sd_bus_message_append_array(message, (byte)'y', bytes, checked((nuint)value.Length)),
                    "append the folder chooser starting directory");
            }
            finally { Marshal.FreeHGlobal(bytes); }
            CloseVariant(message);
        }

        private static void OpenVariant(nint message, string key, string signature)
        {
            Check(sd_bus_message_open_container(message, (byte)'e', "sv"), "open a folder chooser option");
            AppendString(message, key);
            Check(sd_bus_message_open_container(message, (byte)'v', signature), "open a folder chooser option value");
        }

        private static void CloseVariant(nint message)
        {
            Check(sd_bus_message_close_container(message), "close a folder chooser option value");
            Check(sd_bus_message_close_container(message), "close a folder chooser option");
        }

        private static string? ReadString(nint message, byte type)
        {
            nint value = 0;
            int result = sd_bus_message_read_basic(message, type, out value);
            return result > 0 && value != 0 ? Marshal.PtrToStringUTF8(value) : null;
        }

        private static void AppendString(nint message, string value)
        {
            nint text = Marshal.StringToCoTaskMemUTF8(value);
            try { Check(sd_bus_message_append_basic(message, (byte)'s', text), "append a folder chooser string"); }
            finally { Marshal.FreeCoTaskMem(text); }
        }

    }

    private static string? ReadString(nint message)
    {
        nint value = 0;
        int result = sd_bus_message_read_basic(message, (byte)'s', out value);
        return result > 0 && value != 0 ? Marshal.PtrToStringUTF8(value) : null;
    }

    private static void AppendString(nint message, string value)
    {
        nint text = Marshal.StringToCoTaskMemUTF8(value);
        try { Check(sd_bus_message_append_basic(message, (byte)'s', text), "append a Settings.ReadAll namespace"); }
        finally { Marshal.FreeCoTaskMem(text); }
    }

    private static ulong MonotonicMicroseconds()
    {
        if (clock_gettime(1, out Timespec time) != 0)
            throw new InvalidOperationException("Reading the monotonic clock for the desktop message bus failed.");
        return checked((ulong)time.Seconds * 1_000_000 + (ulong)time.Nanoseconds / 1000);
    }

    private static long Check(int result, string operation)
    {
        if (result < 0) throw new InvalidOperationException($"Could not {operation}: {result}.");
        return result;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        foreach (PortalFolderRequest request in folderRequests.ToArray()) request.CloseForBusDisposal();
        if (appearanceSlot != 0) sd_bus_slot_unref(appearanceSlot);
        sd_bus_unref(bus);
        GC.KeepAlive(appearanceHandler);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Timespec
    {
        internal long Seconds;
        internal long Nanoseconds;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int MessageHandler(nint message, nint userdata, nint error);

    [DllImport("libsystemd.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int sd_bus_open_user(out nint bus);
    [DllImport("libsystemd.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int sd_bus_get_unique_name(nint bus, out nint name);
    [DllImport("libsystemd.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern nint sd_bus_unref(nint bus);
    [DllImport("libsystemd.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern nint sd_bus_slot_unref(nint slot);
    [DllImport("libsystemd.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int sd_bus_add_match(nint bus, out nint slot, [MarshalAs(UnmanagedType.LPUTF8Str)] string match, MessageHandler handler, nint userdata);
    [DllImport("libsystemd.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int sd_bus_call_async(nint bus, out nint slot, nint message, MessageHandler handler, nint userdata, ulong timeoutUsec);
    [DllImport("libsystemd.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int sd_bus_send(nint bus, nint message, out ulong cookie);
    [DllImport("libsystemd.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int sd_bus_flush(nint bus);
    [DllImport("libsystemd.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int sd_bus_process(nint bus, nint message);
    [DllImport("libsystemd.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int sd_bus_get_fd(nint bus);
    [DllImport("libsystemd.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int sd_bus_get_events(nint bus);
    [DllImport("libsystemd.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int sd_bus_get_timeout(nint bus, out ulong timeoutUsec);
    [DllImport("libsystemd.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int sd_bus_message_new_method_call(nint bus, out nint message, [MarshalAs(UnmanagedType.LPUTF8Str)] string destination, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, [MarshalAs(UnmanagedType.LPUTF8Str)] string interfaceName, [MarshalAs(UnmanagedType.LPUTF8Str)] string member);
    [DllImport("libsystemd.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int sd_bus_message_open_container(nint message, byte type, [MarshalAs(UnmanagedType.LPUTF8Str)] string contents);
    [DllImport("libsystemd.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int sd_bus_message_close_container(nint message);
    [DllImport("libsystemd.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int sd_bus_message_append_basic(nint message, byte type, nint value);
    [DllImport("libsystemd.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int sd_bus_message_append_array(nint message, byte type, nint value, nuint size);
    [DllImport("libsystemd.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int sd_bus_call(nint bus, nint message, ulong timeoutUsec, nint error, out nint reply);
    [DllImport("libsystemd.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern nint sd_bus_message_unref(nint message);
    [DllImport("libsystemd.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int sd_bus_message_enter_container(nint message, byte type, [MarshalAs(UnmanagedType.LPUTF8Str)] string? contents);
    [DllImport("libsystemd.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int sd_bus_message_exit_container(nint message);
    [DllImport("libsystemd.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int sd_bus_message_read_basic(nint message, byte type, out nint value);
    [DllImport("libsystemd.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int sd_bus_message_read_basic(nint message, byte type, out uint value);
    [DllImport("libsystemd.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int sd_bus_message_is_method_error(nint message, [MarshalAs(UnmanagedType.LPUTF8Str)] string? name);
    [DllImport("libsystemd.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern nint sd_bus_message_get_path(nint message);
    [DllImport("libsystemd.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int sd_bus_message_skip(nint message, [MarshalAs(UnmanagedType.LPUTF8Str)] string types);
    [DllImport("libc", CallingConvention = CallingConvention.Cdecl)] private static extern int clock_gettime(int clock, out Timespec time);
}
