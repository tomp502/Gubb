using Gubb.Counter;
using Gubb.Hosting;

static int RunCounter(UiFrameMode? frame, CounterAuthoring authoring)
{
    try
    {
        GubbApplication.Run(new CounterForm(frame, authoring));
        return 0;
    }
    catch (Exception error)
    {
        Console.Error.WriteLine($"Counter failed: {error}");
        return 1;
    }
}

UiFrameMode? frame = null;
CounterAuthoring authoring = CounterAuthoring.Html;
bool authoringSpecified = false;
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
    if (args[i] == "--ui")
    {
        if (authoringSpecified) { optionError = "--ui may be specified once."; break; }
        authoringSpecified = true;
        if (i + 1 >= args.Length || args[i + 1] is not ("html" or "xaml" or "mixed"))
        { optionError = "Choose --ui html, --ui xaml or --ui mixed."; break; }
        authoring = args[++i] switch
        {
            "xaml" => CounterAuthoring.Xaml,
            "mixed" => CounterAuthoring.Mixed,
            _ => CounterAuthoring.Html
        };
        continue;
    }
    optionError = $"Unexpected option '{args[i]}'.";
    break;
}
if (optionError is not null)
{
    Console.Error.WriteLine($"{optionError} Usage: Gubb.Counter.Wayland [--renderer vulkan] [--frame native|gubb|frameless] [--ui html|xaml|mixed].");
    return 2;
}

return RunCounter(frame, authoring);
