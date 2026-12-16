using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace Gubb.Platform.Win32;

internal static class Win32Clipboard
{
    private const uint UnicodeText = 13;
    private const uint GlobalMoveable = 0x0002;
    private static readonly Win32ClipboardReadOperations NativeReadOperations = new(
        NativeMethods.OpenClipboard,
        NativeMethods.GetClipboardData,
        NativeMethods.IsClipboardFormatAvailable,
        NativeMethods.GlobalSize,
        NativeMethods.GlobalLock,
        NativeMethods.GlobalUnlock,
        NativeMethods.CloseClipboard,
        NativeMethods.EnumClipboardFormats);

    internal static Win32ClipboardReadResult ReadText(nint owner) => ReadText(owner, NativeReadOperations);

    internal static Win32ClipboardReadResult ReadText(nint owner, Win32ClipboardReadOperations native)
    {
        ArgumentNullException.ThrowIfNull(native);

        if (!native.OpenClipboard(owner))
            return new(Win32ClipboardStatus.Busy, Detail: Detail("OpenClipboard failed"));

        try
        {
            nint data = native.GetClipboardData(UnicodeText);
            if (data == 0)
            {
                int getError = Marshal.GetLastPInvokeError();
                if (!native.IsClipboardFormatAvailable(UnicodeText))
                    return ClipboardWithoutUnicodeText(native);
                return new(Win32ClipboardStatus.Failed, Detail: new Win32Exception(getError, "GetClipboardData failed for Unicode text").Message);
            }

            nuint size = native.GlobalSize(data);
            int sizeError = Marshal.GetLastPInvokeError();
            if (size == 0 && sizeError != 0)
                return new(Win32ClipboardStatus.Failed, Detail: new Win32Exception(sizeError, "GlobalSize failed for clipboard text").Message);
            if (size < sizeof(char) || (size & 1) != 0 || size > (nuint)nint.MaxValue)
                return new(Win32ClipboardStatus.InvalidText, Detail: "The Unicode clipboard block has an invalid size.");

            nint memory = native.GlobalLock(data);
            if (memory == 0)
                return new(Win32ClipboardStatus.Failed, Detail: Detail("GlobalLock failed for clipboard text"));

            try
            {
                // GlobalSize is the scan bound. Only characters before the first NUL are copied.
                nuint count = size / sizeof(char);
                unsafe
                {
                    char* characters = (char*)memory;
                    nuint length = 0;
                    while (length < count && characters[length] != '\0') length++;
                    if (length == count)
                        return new(Win32ClipboardStatus.InvalidText, Detail: "The Unicode clipboard block has no terminator.");
                    if (length > int.MaxValue)
                        return new(Win32ClipboardStatus.InvalidText, Detail: "The Unicode clipboard text is too large.");

                    ReadOnlySpan<char> text = new(characters, (int)length);
                    try
                    {
                        // Strictly reject unpaired surrogates while preserving the supplied line endings.
                        _ = StrictUnicode.GetByteCount(text);
                        try { return new(Win32ClipboardStatus.Success, new string(text)); }
                        catch (OutOfMemoryException)
                        {
                            return new(Win32ClipboardStatus.Failed, Detail: "There was not enough memory to copy the clipboard text.");
                        }
                    }
                    catch (EncoderFallbackException)
                    {
                        return new(Win32ClipboardStatus.InvalidText, Detail: "The Unicode clipboard text contains an invalid UTF-16 sequence.");
                    }
                }
            }
            finally
            {
                native.GlobalUnlock(data);
            }
        }
        finally
        {
            native.CloseClipboard();
        }
    }

    internal static Win32ClipboardWriteResult WriteText(nint owner, string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        byte[] bytes;
        try
        {
            if (text.Contains('\0'))
                return new(Win32ClipboardStatus.InvalidText, "Windows Unicode clipboard text cannot contain an embedded NUL character.");

            string normalised = NormaliseLineEndings(text);
            bytes = StrictUnicode.GetBytes(normalised + '\0');
        }
        catch (EncoderFallbackException)
        {
            return new(Win32ClipboardStatus.InvalidText, "The text contains an invalid UTF-16 sequence.");
        }
        catch (OverflowException)
        {
            return new(Win32ClipboardStatus.InvalidText, "The text is too large for a Windows clipboard block.");
        }
        catch (ArgumentOutOfRangeException)
        {
            return new(Win32ClipboardStatus.InvalidText, "The text is too large for a Windows clipboard block.");
        }
        catch (OutOfMemoryException)
        {
            return new(Win32ClipboardStatus.Failed, "There was not enough memory to prepare clipboard text.");
        }

        nint memory = NativeMethods.GlobalAlloc(GlobalMoveable, (nuint)bytes.Length);
        if (memory == 0)
            return new(Win32ClipboardStatus.Failed, Detail("GlobalAlloc failed for clipboard text"));

        bool opened = false;
        try
        {
            nint pointer = NativeMethods.GlobalLock(memory);
            if (pointer == 0)
                return new(Win32ClipboardStatus.Failed, Detail("GlobalLock failed for clipboard text"));
            try
            {
                Marshal.Copy(bytes, 0, pointer, bytes.Length);
            }
            finally
            {
                NativeMethods.GlobalUnlock(memory);
            }

            if (!NativeMethods.OpenClipboard(owner))
                return new(Win32ClipboardStatus.Busy, Detail("OpenClipboard failed"));
            opened = true;

            if (!NativeMethods.EmptyClipboard())
                return new(Win32ClipboardStatus.Failed, Detail("EmptyClipboard failed"));
            if (NativeMethods.SetClipboardData(UnicodeText, memory) == 0)
                return new(Win32ClipboardStatus.Failed, Detail("SetClipboardData failed"));

            memory = 0; // The system owns the HGLOBAL after a successful SetClipboardData.
            return new(Win32ClipboardStatus.Success);
        }
        finally
        {
            if (opened) NativeMethods.CloseClipboard();
            if (memory != 0) NativeMethods.GlobalFree(memory);
        }
    }

    private static string NormaliseLineEndings(string text)
    {
        StringBuilder? result = null;
        for (int i = 0; i < text.Length; i++)
        {
            char value = text[i];
            if (value == '\r')
            {
                result ??= new StringBuilder(text.Length).Append(text, 0, i);
                result.Append("\r\n");
                if (i + 1 < text.Length && text[i + 1] == '\n') i++;
            }
            else if (value == '\n')
            {
                result ??= new StringBuilder(text.Length).Append(text, 0, i);
                result.Append("\r\n");
            }
            else
            {
                result?.Append(value);
            }
        }
        return result?.ToString() ?? text;
    }

    private static string Detail(string operation) =>
        new Win32Exception(Marshal.GetLastPInvokeError(), operation).Message;

    private static Win32ClipboardReadResult ClipboardWithoutUnicodeText(Win32ClipboardReadOperations native)
    {
        if (native.EnumClipboardFormats(0) != 0)
            return new(Win32ClipboardStatus.UnsupportedFormat);

        int error = Marshal.GetLastPInvokeError();
        return error == 0
            ? new(Win32ClipboardStatus.NoText)
            : new(Win32ClipboardStatus.Failed, Detail: new Win32Exception(error, "EnumClipboardFormats failed").Message);
    }

    private static readonly UnicodeEncoding StrictUnicode = new(false, false, true);
}

internal sealed class Win32ClipboardReadOperations(
    Func<nint, bool> openClipboard,
    Func<uint, nint> getClipboardData,
    Func<uint, bool> isClipboardFormatAvailable,
    Func<nint, nuint> globalSize,
    Func<nint, nint> globalLock,
    Func<nint, bool> globalUnlock,
    Func<bool> closeClipboard,
    Func<uint, uint> enumClipboardFormats)
{
    internal Func<nint, bool> OpenClipboard { get; } = openClipboard;
    internal Func<uint, nint> GetClipboardData { get; } = getClipboardData;
    internal Func<uint, bool> IsClipboardFormatAvailable { get; } = isClipboardFormatAvailable;
    internal Func<nint, nuint> GlobalSize { get; } = globalSize;
    internal Func<nint, nint> GlobalLock { get; } = globalLock;
    internal Func<nint, bool> GlobalUnlock { get; } = globalUnlock;
    internal Func<bool> CloseClipboard { get; } = closeClipboard;
    internal Func<uint, uint> EnumClipboardFormats { get; } = enumClipboardFormats;
}

internal enum Win32ClipboardStatus
{
    Success,
    NoText,
    UnsupportedFormat,
    Busy,
    InvalidText,
    Failed
}

internal readonly record struct Win32ClipboardReadResult(Win32ClipboardStatus Status, string? Text = null, string? Detail = null);
internal readonly record struct Win32ClipboardWriteResult(Win32ClipboardStatus Status, string? Detail = null);
