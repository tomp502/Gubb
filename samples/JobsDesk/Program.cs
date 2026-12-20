using Gubb.Hosting;
using Gubb.Themes;

namespace Gubb.JobsDesk;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        try
        {
            var form = new JobsDeskView(QuoteDraft.CreateSamples());
            GubbApplication.RunWithOptions(form, new UiContextOptions
            {
                Theme = new UiThemeOptions { Mode = UiThemeMode.Fixed, FixedStyleSheets = [SuppliedThemes.GubbLight] }
            });
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }
}
