namespace Gubb.Calculator;

internal static class QtProgram
{
    [STAThread]
    private static int Main(string[] args) =>
        Program.Run(args, typeof(QtProgram).Assembly, "Gubb.Calculator.Qt.calculator.gubb", "qt");
}
