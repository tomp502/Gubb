using System.Runtime.InteropServices;

namespace Gubb.Platform.Wayland;

internal sealed unsafe class WaylandListenerTable : IDisposable
{
    private readonly Dictionary<nint, Delegate[]> listeners = [];

    internal nint Listen(nint proxy, params Delegate[] handlers)
    {
        if (proxy == 0) throw new InvalidOperationException("Wayland proxy creation failed.");
        nint* table = (nint*)NativeMemory.Alloc((nuint)(handlers.Length * sizeof(nint)));
        if (table == null) throw new OutOfMemoryException("Wayland listener allocation failed.");
        nint key = (nint)table;
        bool owned = false;
        try
        {
            for (int i = 0; i < handlers.Length; i++)
                table[i] = Marshal.GetFunctionPointerForDelegate(handlers[i]);

            listeners.Add(key, handlers);
            owned = true;
            if (WaylandProtocol.wl_proxy_add_listener(proxy, key, 0) != 0)
                throw new InvalidOperationException("wl_proxy_add_listener failed.");
            return key;
        }
        catch
        {
            if (owned) listeners.Remove(key);
            NativeMemory.Free(table);
            throw;
        }
    }

    internal void Release(nint table)
    {
        if (table == 0 || !listeners.Remove(table)) return;
        NativeMemory.Free((void*)table);
    }

    public void Dispose()
    {
        foreach (nint table in listeners.Keys) NativeMemory.Free((void*)table);
        listeners.Clear();
    }
}
