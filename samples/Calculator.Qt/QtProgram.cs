namespace Gubb.Calculator;

internal static class QtProgram
{
    // Gubb compiles calculator.ui into this assembly's calculator.gubb.
    // The 8 button's gubbClick property names the shared digit8 handler.
    [STAThread]
    private static int Main(string[] args) =>
        Program.Run(args, typeof(QtProgram).Assembly, "calculator.gubb", "qt");
}
