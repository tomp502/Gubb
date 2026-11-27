using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Gubb.Platform.Win32;

internal static class Win32MessageLoop
{
    internal static int Run()
    {
        while (true)
        {
            int result = NativeMethods.GetMessageW(out NativeMethods.Message message, 0, 0, 0);
            if (result == -1)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "GetMessageW failed.");
            }

            if (result == 0)
            {
                return unchecked((int)message.WParam);
            }

            NativeMethods.TranslateMessage(ref message);
            NativeMethods.DispatchMessageW(ref message);
        }
    }

    internal static int Run(Func<bool> runPostedWork)
    {
        const uint input = 0x04070000; // PM_QS_INPUT
        const uint paint = 0x00200000; // PM_QS_PAINT
        while (true)
        {
            // Posted messages normally outrank input and paint. Give each a bounded
            // turn before callbacks, without generating continuation wake messages.
            if (!Pump(input, 16, out int exitCode) || !Pump(paint, 8, out exitCode) || !Pump(0, 32, out exitCode))
                return exitCode;
            if (runPostedWork()) continue;

            int result = NativeMethods.GetMessageW(out NativeMethods.Message message, 0, 0, 0);
            if (result == -1) throw new Win32Exception(Marshal.GetLastPInvokeError(), "GetMessageW failed.");
            if (result == 0) return unchecked((int)message.WParam);
            NativeMethods.TranslateMessage(ref message);
            NativeMethods.DispatchMessageW(ref message);
        }
    }

    private static bool Pump(uint category, int limit, out int exitCode)
    {
        exitCode = 0;
        for (int i = 0; i < limit; i++)
        {
            if (!NativeMethods.PeekMessageW(out NativeMethods.Message message, 0, 0, 0, NativeMethods.PmRemove | category)) break;
            // WM_QUIT is returned even by a filtered PeekMessage.
            if (message.Id == NativeMethods.WmQuit)
            {
                exitCode = unchecked((int)message.WParam);
                return false;
            }
            NativeMethods.TranslateMessage(ref message);
            NativeMethods.DispatchMessageW(ref message);
        }
        return true;
    }
}
