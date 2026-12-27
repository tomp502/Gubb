using System.Text.Json;
using Gubb.Compilation;
using Gubb.Contracts.Hosting;
using Gubb.Hosting;
using Gubb.Styling;
using Gubb.Themes;

#if PROJECTWORKBENCH
namespace Gubb.ProjectWorkbench;
#else
namespace Gubb.Designer;
#endif

internal sealed record PrivateRunSnapshot(
    int Version,
    byte[] CompiledUi,
    string Title,
    string ThemeName,
    UiFrameMode FrameMode,
    double Width,
    double Height,
    byte[]? AppThemeCss,
    byte[]? FrameCss)
{
    internal const int MaximumBytes = 50 * 1024 * 1024;

    internal static PrivateRunSnapshot Create(CompiledUiDescription description, string title, string themeName,
        UiFrameMode frameMode, double width, double height, CompiledUiDescription? appThemeCss,
        CompiledUiDescription? frameCss)
    {
        byte[]? appThemeBytes = appThemeCss is null ? null : EncodeCompiledDescription(appThemeCss);
        byte[]? frameBytes = null;
        if (frameCss is not null)
            frameBytes = ReferenceEquals(frameCss, appThemeCss) ? appThemeBytes : EncodeCompiledDescription(frameCss);

        return new(1, EncodeCompiledDescription(description), title, themeName, frameMode, width, height,
            appThemeBytes, frameBytes);
    }

    internal byte[] Encode()
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(this);
        if (bytes.Length > MaximumBytes)
            throw new InvalidDataException("The private Designer Run snapshot exceeds its 50 MiB limit.");
        return bytes;
    }

    internal static PrivateRunSnapshot Read(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (bytes.Length is <= 0 or > MaximumBytes)
            throw new InvalidDataException("The private Designer Run snapshot is outside its size limit.");

        PrivateRunSnapshot snapshot = JsonSerializer.Deserialize<PrivateRunSnapshot>(bytes)
            ?? throw new InvalidDataException("The private Designer Run snapshot is empty.");
        if (snapshot.Version != 1 || snapshot.CompiledUi is null || snapshot.Title is null || snapshot.ThemeName is null ||
            snapshot.FrameMode is not (UiFrameMode.Native or UiFrameMode.GubbDrawn or UiFrameMode.Frameless) ||
            !double.IsFinite(snapshot.Width) || snapshot.Width <= 0 ||
            !double.IsFinite(snapshot.Height) || snapshot.Height <= 0)
            throw new InvalidDataException("The private Designer Run snapshot contains invalid window settings or form data.");

        return snapshot;
    }

    internal static PrivateRunSnapshot Read(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var contents = new MemoryStream();
        byte[] buffer = new byte[8192];
        int read;
        while ((read = stream.Read(buffer)) != 0)
        {
            if (contents.Length + read > MaximumBytes)
                throw new InvalidDataException("The private Designer Run snapshot is outside its size limit.");
            contents.Write(buffer, 0, read);
        }
        return Read(contents.ToArray());
    }

    internal static byte[] EncodeCompiledDescription(CompiledUiDescription description)
    {
        using var output = new MemoryStream();
        CompiledUiCodec.Write(output, description);
        return output.ToArray();
    }

    internal static CompiledUiDescription ReadCompiledDescription(byte[] bytes)
    {
        using var input = new MemoryStream(bytes, writable: false);
        return CompiledUiCodec.Read(input);
    }

    internal StyleSheet[] BuildAppThemeSheets()
    {
        StyleSheet theme = ResolveSuppliedTheme(ThemeName);
        return AppThemeCss is null
            ? [theme]
            : [theme, CompiledUiLoader.LoadStyleSheet(ReadCompiledDescription(AppThemeCss))];
    }

    internal StyleSheet[]? BuildFrameThemeSheets() => FrameCss is null
        ? null
        : [ResolveSuppliedTheme(ThemeName), CompiledUiLoader.LoadStyleSheet(ReadCompiledDescription(FrameCss))];

    private static StyleSheet ResolveSuppliedTheme(string themeName) => themeName switch
    {
        "Gubb Light" => SuppliedThemes.GubbLight,
        "Gubb Dark" => SuppliedThemes.GubbDark,
        "Windows XP Blue" => SuppliedThemes.WindowsXpBlue,
        "Windows 7" => SuppliedThemes.Windows7,
        _ => throw new InvalidDataException($"Unknown supplied theme '{themeName}' in the private Run snapshot.")
    };
}
