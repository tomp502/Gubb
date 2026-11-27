using Gubb.Calculator;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class CalculatorStateEdgeSequenceTests
{
    [Test]
    public void EqualsWithoutEnteringRightOperandUsesLeftThenRepeatsThatOperand()
    {
        var state = new CalculatorState();
        Enter(state, "8");
        state.ApplyOperator(CalculatorOperator.Multiply);
        state.Evaluate();
        Assert.That(state.Display, Is.EqualTo("64"));
        state.Evaluate();
        Assert.That(state.Display, Is.EqualTo("512"));
    }

    [Test]
    public void DecimalEntryAfterResultStartsANewFractionalOperand()
    {
        var state = new CalculatorState();
        Enter(state, "42");
        state.Evaluate();
        state.EnterDecimalPoint();
        state.EnterDigit(5);
        Assert.That(state.Display, Is.EqualTo("0.5"));
    }

    [Test]
    public void ExcessPrecisionIsIgnoredAndBackspaceAllowsAReplacementDigit()
    {
        var state = new CalculatorState();
        Enter(state, "0");
        state.EnterDecimalPoint();
        const string exact = "1234567890123456789012345678";
        Enter(state, exact);
        string full = "0." + exact;
        Assert.That(state.Display, Is.EqualTo(full));

        state.EnterDigit(9);
        Assert.That(state.Display, Is.EqualTo(full));
        state.Backspace();
        state.EnterDigit(9);
        Assert.That(state.Display, Is.EqualTo("0.1234567890123456789012345679"));
    }

    [Test]
    public void DigitRangeAndUnknownOperatorsAreRejected()
    {
        var state = new CalculatorState();
        Assert.Throws<ArgumentOutOfRangeException>(() => state.EnterDigit(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => state.EnterDigit(10));
        Assert.Throws<ArgumentOutOfRangeException>(() => state.ApplyOperator((CalculatorOperator)99));
        Assert.That(state.Display, Is.EqualTo("0"));
    }

    private static void Enter(CalculatorState state, string digits)
    {
        foreach (char digit in digits) state.EnterDigit(digit - '0');
    }
}
