using Gubb.Controls;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Themes;
using Gubb.Ui;

namespace Gubb.Playground;

internal sealed class StockTabsReferenceSample : IDisposable
{
    private readonly UiRoot _root = new();

    internal UiRoot Root => _root;

    internal static StockTabsReferenceSample? FromArguments(string[] args)
    {
        bool hasOneMode = args.Count(argument => argument == "--tabs-reference") == 1;
        bool hasAtMostOneTheme = args.Count(argument => argument is "--light" or "--dark") <= 1;
        bool hasAtMostOneProofFlag = args.Count(argument => argument == "--test-proof") <= 1;
        bool hasOnlySupportedArguments = args.All(argument =>
            argument is "--tabs-reference" or "--light" or "--dark" or "--test-proof");

        if (!hasOneMode || !hasAtMostOneTheme || !hasAtMostOneProofFlag || !hasOnlySupportedArguments)
        {
            Console.Error.WriteLine("Use --tabs-reference [--light | --dark] [--test-proof] by itself.");
            return null;
        }

        return new StockTabsReferenceSample(
            dark: args.Contains("--dark", StringComparer.Ordinal),
            testProof: args.Contains("--test-proof", StringComparer.Ordinal));
    }

    internal StockTabsReferenceSample(bool dark = false, bool testProof = false)
    {
        _root.SetThemeStyleSheets([dark ? SuppliedThemes.GubbDark : SuppliedThemes.GubbLight]);
        _root.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        _root.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        _root.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(500));
        _root.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(360));
        _root.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(500));
        _root.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(360));

        var tabs = new TabView(
        [
            ("General", CreatePage("General preferences")),
            ("Appearance", CreatePage("Application appearance"))
        ]);
        tabs.ShowNewTabButton = testProof;
        tabs.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
        tabs.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Percentage(100));
        tabs.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
        tabs.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        tabs.LocalStyle.Set(LayoutProperties.FlexGrow, 1d);
        tabs.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(0));
        _root.AddChild(tabs);
    }

    public void Dispose() => _root.Dispose();

    private static UiElement CreatePage(string text)
    {
        var page = new UiElement();
        page.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        page.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        page.LocalStyle.Set(LayoutProperties.Gap, 8d);
        page.LocalStyle.Set(LayoutProperties.PaddingTop, 12d);
        page.LocalStyle.Set(LayoutProperties.PaddingRight, 12d);
        page.LocalStyle.Set(LayoutProperties.PaddingBottom, 12d);
        page.LocalStyle.Set(LayoutProperties.PaddingLeft, 12d);
        page.AddChild(new Label { Text = text });
        return page;
    }
}
