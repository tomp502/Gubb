using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Collections.Generic;

namespace Gubb.UiPilot;

/// <summary>One process-owned absolute pointer and keyboard exposed through Linux uinput.</summary>
internal sealed class LinuxUInputDevice : IDisposable
{
    private const int EvSyn = 0, EvKey = 1, EvRel = 2, EvAbs = 3;
    private const int AbsX = 0, AbsY = 1, RelHWheel = 6, RelWheel = 8, BtnLeft = 0x110, BtnMiddle = 0x112;
    private const ulong UiSetEvBit = 0x40045564, UiSetKeyBit = 0x40045565, UiSetRelBit = 0x40045566, UiSetAbsBit = 0x40045567;
    private const ulong UiDevCreate = 0x5501, UiDevDestroy = 0x5502;
    private const int InputEventSize = 24;
    private const ulong UiDevSetup = 0x405c5503, UiAbsSetup = 0x401c5504;
    private readonly FileStream _stream;
    private bool _created;
    private bool _buttonDown;
    private bool _middleButtonDown;
    private readonly HashSet<uint> _heldKeys = [];

    private LinuxUInputDevice(FileStream stream) => _stream = stream;
    internal bool IsPointerButtonDown => _buttonDown;
    internal bool IsMiddleButtonDown => _middleButtonDown;
    internal bool IsKeyDown(uint code) => _heldKeys.Contains(code);

    internal static LinuxUInputDevice Create()
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("Linux uinput is available only on Linux.");
        var stream = new FileStream("/dev/uinput", FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        var device = new LinuxUInputDevice(stream);
        try
        {
            device.Configure();
            return device;
        }
        catch
        {
            device.Dispose();
            throw;
        }
    }

    private void Configure()
    {
        int fd = checked((int)_stream.SafeFileHandle.DangerousGetHandle());
        Ioctl(fd, UiSetEvBit, EvKey);
        Ioctl(fd, UiSetEvBit, EvRel);
        Ioctl(fd, UiSetEvBit, EvAbs);
        Ioctl(fd, UiSetKeyBit, BtnLeft);
        Ioctl(fd, UiSetKeyBit, BtnMiddle);
        Ioctl(fd, UiSetRelBit, RelWheel);
        Ioctl(fd, UiSetRelBit, RelHWheel);
        // Advertise the ordinary key range so libinput recognises a keyboard as well as a pointer.
        for (int key = 1; key < 256; key++) Ioctl(fd, UiSetKeyBit, key);
        Ioctl(fd, UiSetAbsBit, AbsX);
        Ioctl(fd, UiSetAbsBit, AbsY);

        byte[] definition = new byte[92];
        byte[] name = System.Text.Encoding.UTF8.GetBytes("Gubb UiPilot local input\0");
        BitConverter.GetBytes((ushort)0x03).CopyTo(definition, 0); // BUS_USB
        BitConverter.GetBytes((ushort)0x1d6b).CopyTo(definition, 2);
        BitConverter.GetBytes((ushort)0x0104).CopyTo(definition, 4);
        BitConverter.GetBytes((ushort)1).CopyTo(definition, 6);
        name.CopyTo(definition, 8);
        Ioctl(fd, UiDevSetup, definition);
        SetupAbsoluteAxis(fd, AbsX);
        SetupAbsoluteAxis(fd, AbsY);
        Ioctl(fd, UiDevCreate, 0);
        _created = true;
    }

    private static void SetupAbsoluteAxis(int fd, int axis)
    {
        byte[] setup = new byte[28];
        BitConverter.GetBytes((uint)axis).CopyTo(setup, 0);
        BitConverter.GetBytes(0).CopyTo(setup, 4);
        BitConverter.GetBytes(0).CopyTo(setup, 8);
        BitConverter.GetBytes(65535).CopyTo(setup, 12);
        Ioctl(fd, UiAbsSetup, setup);
    }

    internal void Move(int x, int y)
    {
        if ((uint)x > 65535 || (uint)y > 65535) throw new ArgumentOutOfRangeException(nameof(x));
        WriteEvents((EvAbs, AbsX, x), (EvAbs, AbsY, y));
    }

    internal void PointerDown(Action<int, int> recordInsertion)
    {
        if (_buttonDown) throw new InvalidOperationException("The Linux pointer button is already held.");
        _buttonDown = true;
        WriteInputEvent(EvKey, BtnLeft, 1, recordInsertion);
        WriteEvent(EvSyn, 0, 0);
    }

    internal void PointerUp(Action<int, int> recordInsertion)
    {
        if (!_buttonDown) throw new InvalidOperationException("The Linux pointer button is not held.");
        WriteInputEvent(EvKey, BtnLeft, 0, recordInsertion);
        _buttonDown = false;
        WriteEvent(EvSyn, 0, 0);
    }

    internal void MiddleButtonDown(Action<int, int> recordInsertion)
    {
        if (_middleButtonDown) throw new InvalidOperationException("The Linux middle pointer button is already held.");
        _middleButtonDown = true;
        WriteInputEvent(EvKey, BtnMiddle, 1, recordInsertion);
        WriteEvent(EvSyn, 0, 0);
    }

    internal void MiddleButtonUp(Action<int, int> recordInsertion)
    {
        if (!_middleButtonDown) throw new InvalidOperationException("The Linux middle pointer button is not held.");
        WriteInputEvent(EvKey, BtnMiddle, 0, recordInsertion);
        _middleButtonDown = false;
        WriteEvent(EvSyn, 0, 0);
    }

    internal void Click(Action<int, int> recordInsertion)
    {
        _buttonDown = true;
        WriteInputEvent(EvKey, BtnLeft, 1, recordInsertion);
        WriteInputEvent(EvSyn, 0, 0, null);
        WriteInputEvent(EvKey, BtnLeft, 0, recordInsertion);
        WriteInputEvent(EvSyn, 0, 0, null);
        _buttonDown = false;
    }

    internal void Wheel(bool horizontal, int detents, Action<int, int> recordInsertion)
    {
        if (detents is < -8 or > 8 || detents == 0)
            throw new ArgumentOutOfRangeException(nameof(detents));
        int code = horizontal ? RelHWheel : RelWheel;
        WriteInputEvent(EvRel, code, detents, recordInsertion);
        WriteEvent(EvSyn, 0, 0);
    }

    internal void Press(uint code, Action<int, int> recordInsertion)
    {
        Press([code], recordInsertion);
    }

    internal void Press(IReadOnlyList<uint> codes, Action<int, int> recordInsertion)
    {
        ValidateKeySequence(codes);
        Exception? failure = null;
        try
        {
            WriteKeyDownSequence(codes, recordInsertion);

            for (int index = codes.Count - 1; index >= 0; index--)
            {
                uint code = codes[index];
                WriteInputEvent(EvKey, checked((int)code), 0, recordInsertion);
                _heldKeys.Remove(code);
            }
            WriteEvent(EvSyn, 0, 0);
        }
        catch (Exception error)
        {
            failure = error;
            throw;
        }
        finally
        {
            try { ReleaseHeldKeySequence(codes, recordInsertion); }
            catch (Exception cleanupError)
            {
                if (failure is not null)
                    throw new AggregateException("Linux uinput failed during key input and key release.", failure, cleanupError);
                throw;
            }
        }
    }

    internal void KeyDownSequence(IReadOnlyList<uint> codes, Action<int, int> recordInsertion)
    {
        ValidateKeySequence(codes);
        WriteKeyDownSequence(codes, recordInsertion);
    }

    private void ValidateKeySequence(IReadOnlyList<uint> codes)
    {
        if (_heldKeys.Count != 0) throw new InvalidOperationException("A Linux virtual key is already held.");
        if (codes.Count == 0) throw new ArgumentException("At least one Linux virtual key is required.", nameof(codes));

        var distinctCodes = new HashSet<uint>();
        foreach (uint code in codes)
        {
            _ = checked((int)code);
            if (!distinctCodes.Add(code)) throw new InvalidOperationException("A Linux virtual key appears more than once in one input sequence.");
        }
    }

    private void WriteKeyDownSequence(IReadOnlyList<uint> codes, Action<int, int> recordInsertion)
    {
        foreach (uint code in codes)
        {
            _heldKeys.Add(code);
            WriteInputEvent(EvKey, checked((int)code), 1, recordInsertion);
        }
        WriteEvent(EvSyn, 0, 0);
    }

    internal void KeyDown(uint code, Action<int, int> recordInsertion)
    {
        if (_heldKeys.Count != 0) throw new InvalidOperationException("A Linux virtual key is already held.");
        _ = checked((int)code);
        _heldKeys.Add(code);
        WriteInputEvent(EvKey, checked((int)code), 1, recordInsertion);
        WriteEvent(EvSyn, 0, 0);
    }

    internal void KeyUp(uint code, Action<int, int> recordInsertion)
    {
        if (!_heldKeys.Contains(code)) throw new InvalidOperationException("The Linux virtual key is not held.");
        WriteInputEvent(EvKey, checked((int)code), 0, recordInsertion);
        WriteEvent(EvSyn, 0, 0);
        _heldKeys.Remove(code);
    }

    internal void ReleaseHeldKeySequence(IReadOnlyList<uint> codes, Action<int, int> recordInsertion)
    {
        var errors = new List<Exception>();
        bool releasedAny = false;
        for (int index = codes.Count - 1; index >= 0; index--)
        {
            uint code = codes[index];
            if (!_heldKeys.Contains(code)) continue;

            try
            {
                WriteInputEvent(EvKey, checked((int)code), 0, recordInsertion);
                _heldKeys.Remove(code);
                releasedAny = true;
            }
            catch (Exception error) { errors.Add(error); }
        }
        if (releasedAny)
        {
            try { WriteEvent(EvSyn, 0, 0); }
            catch (Exception error) { errors.Add(error); }
        }
        if (errors.Count != 0) throw new AggregateException("Linux uinput could not release every key in the input sequence.", errors);
    }

    internal void PressCloseShortcut(Action<int, int>? recordInsertion = null, uint altCode = 56, uint f4Code = 62)
    {
        _ = checked((int)altCode);
        _ = checked((int)f4Code);
        if (_heldKeys.Count != 0) throw new InvalidOperationException("A Linux virtual key is already held.");
        _heldKeys.Add(altCode);
        _heldKeys.Add(f4Code);
        WriteInputEvent(EvKey, checked((int)altCode), 1, recordInsertion);
        WriteInputEvent(EvKey, checked((int)f4Code), 1, recordInsertion);
        WriteInputEvent(EvSyn, 0, 0, null);
        WriteInputEvent(EvKey, checked((int)f4Code), 0, recordInsertion);
        WriteInputEvent(EvKey, checked((int)altCode), 0, recordInsertion);
        WriteInputEvent(EvSyn, 0, 0, null);
        _heldKeys.Clear();
    }

    internal void ReleaseHeldInputs()
    {
        var errors = new List<Exception>();
        if (_buttonDown)
        {
            try
            {
                WriteEvents((EvKey, BtnLeft, 0));
                _buttonDown = false;
            }
            catch (Exception error) { errors.Add(error); }
        }
        if (_middleButtonDown)
        {
            try
            {
                WriteEvents((EvKey, BtnMiddle, 0));
                _middleButtonDown = false;
            }
            catch (Exception error) { errors.Add(error); }
        }
        foreach (uint key in _heldKeys.ToArray())
        {
            try
            {
                WriteEvents((EvKey, checked((int)key), 0));
                _heldKeys.Remove(key);
            }
            catch (Exception error) { errors.Add(error); }
        }
        if (errors.Count != 0) throw new AggregateException("Linux uinput could not release every held input.", errors);
    }

    private void WriteEvents(params (int Type, int Code, int Value)[] events)
    {
        foreach ((int type, int code, int value) in events) WriteEvent(type, code, value);
        WriteEvent(EvSyn, 0, 0);
    }

    private void WriteEvent(int type, int code, int value)
    {
        byte[] bytes = new byte[InputEventSize];
        BitConverter.GetBytes((ushort)type).CopyTo(bytes, 16);
        BitConverter.GetBytes((ushort)code).CopyTo(bytes, 18);
        BitConverter.GetBytes(value).CopyTo(bytes, 20);
        WriteAll(_stream.SafeFileHandle, bytes);
    }

    private void WriteInputEvent(int type, int code, int value, Action<int, int>? recordInsertion)
    {
        recordInsertion?.Invoke(1, 0);
        WriteEvent(type, code, value);
        recordInsertion?.Invoke(0, 1);
    }

    private static void WriteAll(SafeFileHandle handle, byte[] bytes)
    {
        int fd = checked((int)handle.DangerousGetHandle());
        nint written = Write(fd, bytes, (nuint)bytes.Length);
        if (written != bytes.Length) throw new IOException($"Linux uinput wrote {written} of {bytes.Length} bytes (errno {Marshal.GetLastPInvokeError()}).");
    }

    private static void Ioctl(int fd, ulong request, int value)
    {
        if (IoctlNative(fd, request, value) != 0)
            throw new IOException($"Linux uinput ioctl 0x{request:x} failed (errno {Marshal.GetLastPInvokeError()}).");
    }

    private static void Ioctl(int fd, ulong request, byte[] value)
    {
        GCHandle pinned = GCHandle.Alloc(value, GCHandleType.Pinned);
        try
        {
            if (IoctlPointer(fd, request, pinned.AddrOfPinnedObject()) != 0)
                throw new IOException($"Linux uinput ioctl 0x{request:x} failed (errno {Marshal.GetLastPInvokeError()}).");
        }
        finally { pinned.Free(); }
    }

    public void Dispose()
    {
        Exception? failure = null;
        try
        {
            if (_created) ReleaseHeldInputs();
        }
        catch (Exception error) { failure = error; }
        finally
        {
            try
            {
                if (_created)
                {
                    int result = IoctlNative(checked((int)_stream.SafeFileHandle.DangerousGetHandle()), UiDevDestroy, 0);
                    if (result != 0 && failure is null)
                        failure = new IOException($"Linux uinput device destruction failed (errno {Marshal.GetLastPInvokeError()}).");
                }
            }
            catch (Exception error) { failure ??= error; }
            finally
            {
                _created = false;
                try { _stream.Dispose(); }
                catch (Exception error) { failure ??= error; }
            }
        }
        if (failure is not null) throw failure;
    }

    [DllImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    private static extern int IoctlNative(int fd, ulong request, int value);

    [DllImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    private static extern int IoctlPointer(int fd, ulong request, nint value);

    [DllImport("libc", EntryPoint = "write", SetLastError = true)]
    private static extern nint Write(int fd, byte[] buffer, nuint count);
}
