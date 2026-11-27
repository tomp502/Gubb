using System.Runtime.InteropServices;
using System.Text;

namespace Gubb.Platform.Win32;

internal static partial class NativeMethods
{
    [DllImport("shell32.dll")]
    internal static extern void DragAcceptFiles(nint window, [MarshalAs(UnmanagedType.Bool)] bool accept);

    [DllImport("shell32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool DragQueryPoint(nint drop, out Point point);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "DragQueryFileW")]
    internal static extern uint DragQueryFileW(nint drop, uint file, StringBuilder? path, uint pathCapacity);

    [DllImport("shell32.dll")]
    internal static extern void DragFinish(nint drop);
}
