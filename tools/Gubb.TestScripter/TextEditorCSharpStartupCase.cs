using Gubb.Testing;

internal static class TextEditorCSharpStartupCase
{
    private const string Source = "// startup proof\npublic static class StartupProof\n{\n    public const int Count = 42;\n    public const char Marker = 'x';\n    public const string Label = \"ready\";\n}";

    internal static async Task RunAsync(GubbTestApp app, string palette, CancellationToken token)
    {
        string expectedPalette = palette == "light" ? "Light" : "Dark";
        var editor = app.MainWindow.ById("text-editor-theme-editor");
        int[] positions =
        [
            0,
            Source.IndexOf("public", StringComparison.Ordinal),
            Source.IndexOf("StartupProof", StringComparison.Ordinal),
            Source.IndexOf("42", StringComparison.Ordinal),
            Source.IndexOf("'x'", StringComparison.Ordinal),
            Source.IndexOf("\"ready\"", StringComparison.Ordinal),
            Source.IndexOf("\n", StringComparison.Ordinal),
            Source.Length
        ];
        GubbTestTextEditorHighlightingState state = await editor.ReadTextEditorHighlightingAsync(positions, token);
        if (state.Appearance != expectedPalette || state.Profile != "built-in" || state.Palette != expectedPalette ||
            state.Utf16Length != Source.Length || state.Diagnostic is not null)
            throw new InvalidOperationException($"Expected {expectedPalette} built-in C# highlighting with no diagnostic; observed appearance={state.Appearance}, profile={state.Profile}, palette={state.Palette ?? "none"}, length={state.Utf16Length}, diagnostic={state.Diagnostic ?? "none"}.");

        string?[] expected = palette == "light"
            ? ["#087138", "#0051B8", null, "#6D389F", "#A52A16", "#A52A16", null, null]
            : ["#71CF86", "#69B9FF", null, "#F2C84B", "#FF9C64", "#FF9C64", null, null];
        for (int index = 0; index < expected.Length; index++)
        {
            if (state.Positions[index].Foreground != expected[index])
                throw new InvalidOperationException($"{expectedPalette} sample at UTF-16 index {positions[index]} expected {expected[index] ?? "no colour"}, observed {state.Positions[index].Foreground ?? "no colour"}.");
        }

        await app.MainWindow.ById("text-editor-csharp-startup-outcome")
            .ExpectTextAsync($"C# first assignment: {expectedPalette}; diagnostic: none", token);

        if (palette == "light")
        {
            GubbTestWindow window = app.MainWindow;
            await editor.ClickAsync(token);
            await window.PressChordAsync(GubbTestChord.ControlA, token);
            GubbTestTextState selected = await editor.ReadTextStateAsync(token);
            if (selected.Text != Source || selected.SelectionStart != 0 || selected.SelectionLength != Source.Length)
                throw new InvalidOperationException("Could not select the complete C# startup proof before switching its theme.");

            await window.ById("text-editor-theme-cycle").ClickAsync(token);
            GubbTestTextState afterSwitch = await editor.ReadTextStateAsync(token);
            if (afterSwitch.Text != selected.Text || afterSwitch.SelectionStart != selected.SelectionStart ||
                afterSwitch.SelectionLength != selected.SelectionLength)
                throw new InvalidOperationException("Switching the followed palette changed the C# editor text or selection.");

            GubbTestTextEditorHighlightingState darkState = await editor.ReadTextEditorHighlightingAsync(positions, token);
            if (darkState.Appearance != "Dark" || darkState.Profile != "built-in" || darkState.Palette != "Dark" ||
                darkState.Utf16Length != Source.Length || darkState.Diagnostic is not null ||
                darkState.Positions[0].Foreground != "#71CF86" || darkState.Positions[1].Foreground != "#69B9FF" ||
                darkState.Positions[3].Foreground != "#F2C84B" || darkState.Positions[4].Foreground != "#FF9C64")
                throw new InvalidOperationException("Switching the followed palette did not produce the expected exact Dark C# token colours.");

            await window.ById("text-editor-theme-status")
                .ExpectTextAsync("Theme: Gubb Dark. Editor text and selection are retained; local colours clear.", token);
        }

    }
}
