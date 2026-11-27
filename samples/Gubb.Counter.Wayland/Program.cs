using Gubb.Counter;
using Gubb.Hosting;

UiFrameMode? frame = null;
bool rendererSpecified = false;
string? optionError = null;
for (int i = 0; i < args.Length; i++)
{
    if (args[i] == "--renderer")
    {
        if (rendererSpecified) { optionError = "--renderer may be specified once."; break; }
        rendererSpecified = true;
        if (i + 1 >= args.Length || args[i + 1] != "vulkan")
        { optionError = "Wayland Counter supports only --renderer vulkan."; break; }
        i++;
        continue;
    }
    if (args[i] == "--gdi")
    { optionError = "The GDI renderer is available only on Win32."; break; }
    if (args[i] == "--frame")
    {
        if (frame.HasValue) { optionError = "--frame may be specified once."; break; }
        if (i + 1 >= args.Length || args[i + 1] is not ("native" or "gubb" or "frameless"))
        { optionError = "Choose --frame native, --frame gubb or --frame frameless."; break; }
        frame = args[++i] switch
        {
            "native" => UiFrameMode.Native,
            "gubb" => UiFrameMode.GubbDrawn,
            _ => UiFrameMode.Frameless
        };
        continue;
    }
    optionError = $"Unexpected option '{args[i]}'.";
    break;
}
if (optionError is not null)
{
    Console.Error.WriteLine($"{optionError} Usage: Gubb.Counter.Wayland [--renderer vulkan] [--frame native|gubb|frameless].");
    return 2;
}

try
{
    GubbApplication.Run(new CounterForm(frame));
    return 0;
}
catch (Exception error)
{
    Console.Error.WriteLine($"Counter failed: {error}");
    return 1;
}
