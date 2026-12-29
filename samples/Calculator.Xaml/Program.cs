using System.Reflection;
using Gubb.Calculator;

namespace Gubb.Calculator.Xaml;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args) =>
        Gubb.Calculator.Program.Run(args, Assembly.GetExecutingAssembly(), "calculator.gubb", "xaml");
}
