using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Layout;
using Gubb.Styling;

namespace Gubb.CustomControls;

/// <summary>A collapsible section whose fields belong to the calling form.</summary>
[GubbComponent(SettingsSection.ComponentKey)]
[GubbMarkupName("html", "settings-section")]
[GubbMarkupName("qt", "SettingsSection")]
public sealed class SettingsSection : Expander, ICompiledContentHost
{
    /// <summary>Identifies the section in a compiled form.</summary>
    public const string ComponentKey = "example.settings-section";

    private static readonly StyleSheet Defaults = new([
        new StyleRule(".settings-section-content", new StyleDeclaration<double>(
            LayoutProperties.PaddingLeft, StyleValue<double>.From(12)))
    ]);

    /// <summary>Creates an open section with a heading above the caller's fields.</summary>
    public SettingsSection(string caption) : base(caption)
    {
        AddClass("settings-section");
        Content.AddClass("settings-section-content");
        SetComponentStyleSheets([Defaults]);
    }

    /// <summary>Registers the optional caption and the factory that creates the section.</summary>
    public static CompiledComponentRegistration ComponentRegistration { get; } = new(
        ComponentKey,
        new Dictionary<string, string> { ["caption"] = "Settings" },
        static parameters => new SettingsSection(parameters["caption"]));
}
