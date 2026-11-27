using Gubb.Counter;
using Gubb.Hosting;
using Gubb.Hosting.Win32;

string renderer = "vulkan";
bool rendererSpecified = false;
UiFrameMode? frame = null;
string? optionError = null;
for (int i = 0; i < args.Length; i++)
{
    if (args[i] == "--gdi")
    {
        if (rendererSpecified) optionError = "Choose --gdi or --renderer once.";
        else { renderer = "gdi"; rendererSpecified = true; }
        continue;
    }
    if (args[i] == "--renderer")
    {
        if (rendererSpecified) { optionError = "--renderer may be specified once."; break; }
        rendererSpecified = true;
        if (i + 1 >= args.Length || args[i + 1] is not ("vulkan" or "gdi"))
        { optionError = "Choose --renderer vulkan or --renderer gdi."; break; }
        renderer = args[++i];
        continue;
    }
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
    Console.Error.WriteLine($"{optionError} Usage: Gubb.Counter.Win32 [--gdi | --renderer vulkan|gdi] [--frame native|gubb|frameless].");
    return 2;
}

try
{
    UiRendering? rendering = renderer == "gdi" ? Win32Hosting.CreateGdiRendering() : null;
    GubbApplication.Run(new CounterForm(frame), rendering);
    return 0;
}
catch (Exception error)
{
    Console.Error.WriteLine($"Counter failed: {error}");
    return 1;
}
