using System.Runtime.InteropServices;
using Gubb.Platform.Win32;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class Win32ClipboardReadTests
{
    private static readonly nint Owner = (nint)0x1234;

    [TestCase("first\r\nsecond\n\0", "first\r\nsecond\n")]
    [TestCase("\0", "")]
    public void ReadTextCopiesUtf16ExactlyAndReleasesLockedClipboard(string block, string expected)
    {
        using var native = new ScriptedClipboard(block);

        Win32ClipboardReadResult result = Win32Clipboard.ReadText(Owner, native.Operations);

        Assert.That(result.Status, Is.EqualTo(Win32ClipboardStatus.Success));
        Assert.That(result.Text, Is.EqualTo(expected));
        Assert.That(result.Detail, Is.Null);
        Assert.That(native.Calls, Is.EqualTo(new[] { "open", "get", "size", "lock", "unlock", "close" }));
    }

    [Test]
    public void ReadTextReportsBusyWithoutClosingAnUnopenedClipboard()
    {
        using var native = new ScriptedClipboard { OpenSucceeds = false, OpenError = 5 };

        Win32ClipboardReadResult result = Win32Clipboard.ReadText(Owner, native.Operations);

        AssertFailure(result, native, Win32ClipboardStatus.Busy, "OpenClipboard failed", opened: false, locked: false);
        Assert.That(native.Calls, Is.EqualTo(new[] { "open" }));
    }

    [TestCase(0u, false)]
    [TestCase(1u, true)]
    public void ReadTextDistinguishesAnEmptyClipboardFromOtherFormats(uint enumeratedFormat, bool otherFormats)
    {
        using var native = new ScriptedClipboard
        {
            Data = 0,
            UnicodeAvailable = false,
            EnumeratedFormat = enumeratedFormat
        };

        Win32ClipboardStatus expected = otherFormats
            ? Win32ClipboardStatus.UnsupportedFormat
            : Win32ClipboardStatus.NoText;
        Win32ClipboardReadResult result = Win32Clipboard.ReadText(Owner, native.Operations);

        Assert.That(result.Status, Is.EqualTo(expected));
        Assert.That(result.Text, Is.Null);
        Assert.That(result.Detail, Is.Null);
        Assert.That(native.Calls, Is.EqualTo(new[] { "open", "get", "available", "enumerate", "close" }));
        Assert.That(native.CloseCalls, Is.EqualTo(1));
        Assert.That(native.UnlockCalls, Is.Zero);
    }

    [Test]
    public void ReadTextReportsGetFailureWhenUnicodeFormatIsStillAvailable()
    {
        using var native = new ScriptedClipboard { Data = 0, GetError = 5 };

        Win32ClipboardReadResult result = Win32Clipboard.ReadText(Owner, native.Operations);

        AssertFailure(result, native, Win32ClipboardStatus.Failed,
            "GetClipboardData failed for Unicode text", opened: true, locked: false);
        Assert.That(native.Calls, Is.EqualTo(new[] { "open", "get", "available", "close" }));
    }

    [Test]
    public void ReadTextReportsGlobalSizeFailureWithoutLocking()
    {
        using var native = new ScriptedClipboard("text\0") { Size = 0, SizeError = 5 };

        Win32ClipboardReadResult result = Win32Clipboard.ReadText(Owner, native.Operations);

        AssertFailure(result, native, Win32ClipboardStatus.Failed,
            "GlobalSize failed for clipboard text", opened: true, locked: false);
        Assert.That(native.Calls, Is.EqualTo(new[] { "open", "get", "size", "close" }));
    }

    [Test]
    public void ReadTextReportsEnumerationFailureWhenNoUnicodeFormatExists()
    {
        using var native = new ScriptedClipboard
        {
            Data = 0,
            UnicodeAvailable = false,
            EnumerationError = 5
        };

        Win32ClipboardReadResult result = Win32Clipboard.ReadText(Owner, native.Operations);

        AssertFailure(result, native, Win32ClipboardStatus.Failed,
            "EnumClipboardFormats failed", opened: true, locked: false);
        Assert.That(native.Calls, Is.EqualTo(new[] { "open", "get", "available", "enumerate", "close" }));
    }

    [TestCase(0u)]
    [TestCase(3u)]
    public void ReadTextRejectsInvalidBlockSizesBeforeLocking(uint size)
    {
        using var native = new ScriptedClipboard { Size = size };

        Win32ClipboardReadResult result = Win32Clipboard.ReadText(Owner, native.Operations);

        AssertFailure(result, native, Win32ClipboardStatus.InvalidText,
            "invalid size", opened: true, locked: false);
        Assert.That(native.Calls, Is.EqualTo(new[] { "open", "get", "size", "close" }));
    }

    [Test]
    public void ReadTextReportsLockFailureWithoutUnlocking()
    {
        using var native = new ScriptedClipboard("text\0") { LockSucceeds = false, LockError = 5 };

        Win32ClipboardReadResult result = Win32Clipboard.ReadText(Owner, native.Operations);

        AssertFailure(result, native, Win32ClipboardStatus.Failed,
            "GlobalLock failed for clipboard text", opened: true, locked: false);
        Assert.That(native.Calls, Is.EqualTo(new[] { "open", "get", "size", "lock", "close" }));
    }

    [Test]
    public void ReadTextRejectsMissingTerminatorAndStillUnlocks()
    {
        using var native = new ScriptedClipboard("unterminated");

        Win32ClipboardReadResult result = Win32Clipboard.ReadText(Owner, native.Operations);

        AssertFailure(result, native, Win32ClipboardStatus.InvalidText,
            "no terminator", opened: true, locked: true);
        Assert.That(native.Calls, Is.EqualTo(new[] { "open", "get", "size", "lock", "unlock", "close" }));
    }

    [Test]
    public void ReadTextRejectsInvalidUtf16AndStillUnlocks()
    {
        using var native = new ScriptedClipboard(new string(new[] { '\ud800', '\0' }));

        Win32ClipboardReadResult result = Win32Clipboard.ReadText(Owner, native.Operations);

        AssertFailure(result, native, Win32ClipboardStatus.InvalidText,
            "invalid UTF-16 sequence", opened: true, locked: true);
        Assert.That(native.Calls, Is.EqualTo(new[] { "open", "get", "size", "lock", "unlock", "close" }));
    }

    private static void AssertFailure(Win32ClipboardReadResult result, ScriptedClipboard native,
        Win32ClipboardStatus status, string detail, bool opened, bool locked)
    {
        Assert.That(result.Status, Is.EqualTo(status));
        Assert.That(result.Text, Is.Null);
        Assert.That(result.Detail, Does.Contain(detail));
        Assert.That(native.CloseCalls, Is.EqualTo(opened ? 1 : 0));
        Assert.That(native.UnlockCalls, Is.EqualTo(locked ? 1 : 0));
    }

    private sealed class ScriptedClipboard : IDisposable
    {
        private const uint UnicodeText = 13;
        private static readonly nint ClipboardHandle = (nint)7;
        private nint _memory;

        internal List<string> Calls { get; } = [];
        internal int CloseCalls { get; private set; }
        internal int UnlockCalls { get; private set; }
        internal bool OpenSucceeds { get; init; } = true;
        internal int OpenError { get; init; }
        internal nint Data { get; init; } = ClipboardHandle;
        internal int GetError { get; init; }
        internal bool UnicodeAvailable { get; init; } = true;
        internal uint EnumeratedFormat { get; init; }
        internal int EnumerationError { get; init; }
        internal nuint Size { get; init; }
        internal int SizeError { get; init; }
        internal bool LockSucceeds { get; init; } = true;
        internal int LockError { get; init; }

        internal ScriptedClipboard() { }

        internal ScriptedClipboard(string block)
        {
            char[] characters = block.ToCharArray();
            _memory = Marshal.AllocHGlobal(checked(characters.Length * sizeof(char)));
            Marshal.Copy(characters, 0, _memory, characters.Length);
            Size = (nuint)(characters.Length * sizeof(char));
        }

        internal Win32ClipboardReadOperations Operations => new(
            OpenClipboard,
            GetClipboardData,
            IsClipboardFormatAvailable,
            GlobalSize,
            GlobalLock,
            GlobalUnlock,
            CloseClipboard,
            EnumClipboardFormats);

        private bool OpenClipboard(nint owner)
        {
            Assert.That(owner, Is.EqualTo(Owner));
            Calls.Add("open");
            Marshal.SetLastPInvokeError(OpenError);
            return OpenSucceeds;
        }

        private nint GetClipboardData(uint format)
        {
            Assert.That(format, Is.EqualTo(UnicodeText));
            Calls.Add("get");
            Marshal.SetLastPInvokeError(GetError);
            return Data;
        }

        private bool IsClipboardFormatAvailable(uint format)
        {
            Assert.That(format, Is.EqualTo(UnicodeText));
            Calls.Add("available");
            return UnicodeAvailable;
        }

        private nuint GlobalSize(nint data)
        {
            Assert.That(data, Is.EqualTo(Data));
            Calls.Add("size");
            Marshal.SetLastPInvokeError(SizeError);
            return Size;
        }

        private nint GlobalLock(nint data)
        {
            Assert.That(data, Is.EqualTo(Data));
            Calls.Add("lock");
            Marshal.SetLastPInvokeError(LockError);
            return LockSucceeds ? _memory : 0;
        }

        private bool GlobalUnlock(nint data)
        {
            Assert.That(data, Is.EqualTo(Data));
            Calls.Add("unlock");
            UnlockCalls++;
            return true;
        }

        private bool CloseClipboard()
        {
            Calls.Add("close");
            CloseCalls++;
            return true;
        }

        private uint EnumClipboardFormats(uint format)
        {
            Assert.That(format, Is.Zero);
            Calls.Add("enumerate");
            Marshal.SetLastPInvokeError(EnumerationError);
            return EnumeratedFormat;
        }

        public void Dispose()
        {
            if (_memory != 0)
            {
                Marshal.FreeHGlobal(_memory);
                _memory = 0;
            }
        }
    }
}
