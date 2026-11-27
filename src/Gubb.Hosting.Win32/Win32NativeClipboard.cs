using Gubb.Hosting;
using Gubb.Platform.Win32;

namespace Gubb.Hosting.Win32;

internal sealed class Win32NativeClipboard(Func<nint> getOwner) : IUiNativeClipboard
{
    public ClipboardWriteResult WriteClipboardText(string text)
    {
        Win32ClipboardWriteResult result = Win32Clipboard.WriteText(getOwner(), text);
        return new(Map(result.Status), result.Detail);
    }

    public void ReadClipboardText(Action<ClipboardReadResult> completed)
    {
        ArgumentNullException.ThrowIfNull(completed);

        ClipboardReadResult result;
        try
        {
            Win32ClipboardReadResult native = Win32Clipboard.ReadText(getOwner());
            result = new(Map(native.Status), native.Text, native.Detail);
        }
        catch (Exception error)
        {
            result = new(ClipboardStatus.Failed, Detail: error.Message);
        }

        // Win32 clipboard access is synchronous and this adapter is called from the window owner thread.
        completed(result);
    }

    private static ClipboardStatus Map(Win32ClipboardStatus status) => status switch
    {
        Win32ClipboardStatus.Success => ClipboardStatus.Success,
        Win32ClipboardStatus.NoText => ClipboardStatus.NoText,
        Win32ClipboardStatus.UnsupportedFormat => ClipboardStatus.UnsupportedFormat,
        Win32ClipboardStatus.Busy => ClipboardStatus.Busy,
        Win32ClipboardStatus.InvalidText => ClipboardStatus.InvalidText,
        Win32ClipboardStatus.Failed => ClipboardStatus.Failed,
        _ => ClipboardStatus.Failed
    };
}
