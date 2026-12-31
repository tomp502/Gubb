using Gubb.Hosting;

namespace Gubb.Calculator;

internal static partial class Program
{
    private static string RendererName(string renderer) => renderer switch
    {
        "gdi" => "Win32 GDI",
        "software" => "Gubb software",
        "d3d11" => "Direct3D11",
        "d3d12" => "Direct3D12",
        "opengl" => "OpenGL",
        _ => "Vulkan"
    };

    private static string FrameName(UiFrameMode frameMode) => frameMode switch
    {
        UiFrameMode.Native => "native",
        UiFrameMode.GubbDrawn => "gubb",
        UiFrameMode.Frameless => "frameless",
        _ => frameMode.ToString()
    };

    private static bool TrySelectOptions(string[] args, string authoredUiName, out string? renderer,
        out UiFrameMode? frame, out bool useCSharpUi, out string? error)
    {
        renderer = null;
        frame = null;
        string? uiSelection = null;
        useCSharpUi = false;
        error = null;

        for (int i = 0; i < args.Length; i++)
        {
            if (i + 1 >= args.Length || args[i] is not ("--renderer" or "--frame" or "--ui"))
            {
                string executableName = authoredUiName switch
                {
                    "xaml" => "Gubb.Calculator.Xaml",
                    "qt" => "Gubb.Calculator.Qt",
                    _ => "Gubb.Calculator"
                };
                error = $"Usage: {executableName} [--ui {authoredUiName}|csharp] [--renderer {(OperatingSystem.IsWindows() ? "gdi|software|d3d11|d3d12|opengl|vulkan" : "software|opengl|vulkan")}] [--frame native|gubb|frameless].";
                return false;
            }

            string option = args[i];
            string value = args[++i];
            if (option == "--ui")
            {
                if (uiSelection is not null)
                {
                    error = "--ui may be specified once.";
                    return false;
                }

                if (value != authoredUiName && value != "csharp")
                {
                    error = $"Unsupported UI '{value}'. Choose '{authoredUiName}' or 'csharp'.";
                    return false;
                }

                uiSelection = value;
                continue;
            }

            if (option == "--frame")
            {
                if (frame.HasValue)
                {
                    error = "--frame may be specified once.";
                    return false;
                }

                frame = value switch
                {
                    "native" => UiFrameMode.Native,
                    "gubb" => UiFrameMode.GubbDrawn,
                    "frameless" => UiFrameMode.Frameless,
                    _ => null
                };
                if (frame is null)
                {
                    error = $"Unsupported frame '{value}'. Choose 'native', 'gubb' or 'frameless'.";
                    return false;
                }

                continue;
            }

            if (renderer is not null)
            {
                error = "--renderer may be specified once.";
                return false;
            }

            bool isCrossPlatformRenderer = value is "software" or "opengl" or "vulkan";
            bool isWindowsRenderer = OperatingSystem.IsWindows() && value is "gdi" or "d3d11" or "d3d12";
            if (!isCrossPlatformRenderer && !isWindowsRenderer)
            {
                error = OperatingSystem.IsWindows()
                    ? $"Unsupported renderer '{value}'. Choose 'gdi', 'software', 'd3d11', 'd3d12', 'opengl' or 'vulkan'."
                    : $"Unsupported renderer '{value}'. Choose 'software', 'opengl' or 'vulkan'.";
                return false;
            }

            renderer = value;
        }

        useCSharpUi = uiSelection == "csharp";
        return true;
    }
}
