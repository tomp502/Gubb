using System.Reflection;
using Gubb.Calculator;

namespace Gubb.Calculator.Xaml;

internal static class Program
{
    // This assembly embeds calculator.xaml as calculator.gubb. Click="digit8"
    // selects the handler in the shared Calculator program.
    [STAThread]
    private static int Main(string[] args) =>
        Gubb.Calculator.Program.Run(args, Assembly.GetExecutingAssembly(), "calculator.gubb", "xaml");
}
