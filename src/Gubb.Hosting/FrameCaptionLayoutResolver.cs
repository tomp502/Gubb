using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Hosting;

internal sealed class FrameCaptionLayoutResolver : IDisposable
{
    private readonly UiRoot _root = new();
    private readonly StyleResolver _resolver = new();
    private StyleSheet[] _themes = [];
    private CaptionLayout _layout;
    private bool _hasLayout;
    private bool _disposed;

    internal FrameCaptionLayoutResolver() => _root.AddClass("gubb-frame");

    internal CaptionLayout Resolve(IReadOnlyList<StyleSheet> themes)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(themes);
        bool unchanged = _themes.Length == themes.Count;
        for (int i = 0; unchanged && i < _themes.Length; i++)
            unchanged = ReferenceEquals(_themes[i], themes[i]);
        if (unchanged && _hasLayout) return _layout;

        StyleSheet[] candidateThemes = themes.ToArray();
        _root.SetThemeStyleSheets(candidateThemes.Select(StableRules).ToArray());
        _resolver.Update(_root);
        CaptionLayout candidateLayout = _root.TryGetEffectiveStyle(StyleProperties.CaptionLayout,
            out EffectiveStyle<CaptionLayout> policy) ? policy.Value : CaptionLayout.Ordinary;
        _themes = candidateThemes;
        _layout = candidateLayout;
        _hasLayout = true;
        return _layout;
    }

    private static StyleSheet StableRules(StyleSheet sheet)
    {
        if (sheet.Rules.All(rule => !rule.MinWidth.HasValue && rule.ViewportRanges is null)) return sheet;
        return new StyleSheet(sheet.Rules.Where(rule => !rule.MinWidth.HasValue && rule.ViewportRanges is null),
            sheet.ThemeAppearance);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _root.Dispose();
        _disposed = true;
    }
}
