using System.Globalization;

namespace Gubb.Calculator;

internal enum CalculatorOperator
{
    Add,
    Subtract,
    Multiply,
    Divide
}

internal sealed class CalculatorState
{
    private enum EntryMode
    {
        Active,
        WaitingForOperand,
        Result,
        Error
    }

    private static readonly CultureInfo InvariantCulture = CultureInfo.InvariantCulture;
    private const NumberStyles EntryNumberStyles = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;

    private EntryMode _mode = EntryMode.Active;
    private decimal _leftOperand;
    private CalculatorOperator? _pendingOperator;
    private CalculatorOperator? _repeatOperator;
    private decimal _repeatOperand;

    internal string Display { get; private set; } = "0";

    internal void EnterDigit(int digit)
    {
        if (digit is < 0 or > 9)
        {
            throw new ArgumentOutOfRangeException(nameof(digit));
        }

        if (_mode is EntryMode.Result or EntryMode.Error)
        {
            ResetCalculation();
            Display = digit.ToString(InvariantCulture);
        }
        else if (_mode == EntryMode.WaitingForOperand)
        {
            Display = digit.ToString(InvariantCulture);
            _mode = EntryMode.Active;
        }
        else if (Display == "0")
        {
            Display = digit.ToString(InvariantCulture);
        }
        else if (Display == "-0")
        {
            Display = digit == 0 ? "-0" : "-" + digit.ToString(InvariantCulture);
        }
        else
        {
            SetEntry(Display + digit.ToString(InvariantCulture));
        }
    }

    internal void EnterDecimalPoint()
    {
        if (_mode == EntryMode.Error)
        {
            ResetCalculation();
            Display = "0";
        }
        else if (_mode == EntryMode.Result)
        {
            ResetCalculation();
            Display = "0";
        }

        if (_mode == EntryMode.WaitingForOperand)
        {
            Display = "0.";
            _mode = EntryMode.Active;
        }
        else if (_mode == EntryMode.Active && !Display.Contains('.'))
        {
            Display += ".";
        }
    }

    internal void ToggleSign()
    {
        if (_mode == EntryMode.Error)
        {
            return;
        }

        if (_mode == EntryMode.WaitingForOperand)
        {
            Display = "-0";
            _mode = EntryMode.Active;
            return;
        }

        if (_mode == EntryMode.Active)
        {
            Display = Display.StartsWith("-", StringComparison.Ordinal)
                ? Display[1..]
                : "-" + Display;
            return;
        }

        if (TryParseEntry(Display, out decimal value))
        {
            Display = FormatCanonical(-value);
        }
    }

    internal void Backspace()
    {
        if (_mode != EntryMode.Active)
        {
            return;
        }

        string candidate = Display[..^1];
        if (candidate is "" or "-")
        {
            candidate = candidate == "-" ? "-0" : "0";
        }

        Display = candidate;
    }

    internal void Clear()
    {
        ResetCalculation();
        Display = "0";
    }

    internal void ApplyOperator(CalculatorOperator operation)
    {
        if (!IsDefined(operation))
        {
            throw new ArgumentOutOfRangeException(nameof(operation));
        }

        if (_mode == EntryMode.Error)
        {
            return;
        }

        if (_mode == EntryMode.WaitingForOperand)
        {
            _pendingOperator = operation;
            return;
        }

        if (!TryParseEntry(Display, out decimal current))
        {
            return;
        }

        if (_pendingOperator is CalculatorOperator pending)
        {
            if (!TryCalculate(_leftOperand, pending, current, out decimal chainedResult))
            {
                ShowError();
                return;
            }

            _leftOperand = chainedResult;
            Display = FormatCanonical(chainedResult);
        }
        else
        {
            _leftOperand = current;
        }

        _pendingOperator = operation;
        _repeatOperator = null;
        _mode = EntryMode.WaitingForOperand;
    }

    internal void Evaluate()
    {
        if (_mode == EntryMode.Error)
        {
            return;
        }

        if (_pendingOperator is CalculatorOperator pending)
        {
            decimal rightOperand;
            if (_mode == EntryMode.WaitingForOperand)
            {
                rightOperand = _leftOperand;
            }
            else if (!TryParseEntry(Display, out rightOperand))
            {
                return;
            }

            if (!TryCalculate(_leftOperand, pending, rightOperand, out decimal result))
            {
                ShowError();
                return;
            }

            Display = FormatCanonical(result);
            _mode = EntryMode.Result;
            _pendingOperator = null;
            _repeatOperator = pending;
            _repeatOperand = rightOperand;
            return;
        }

        if (_mode == EntryMode.Result && _repeatOperator is CalculatorOperator repeat)
        {
            if (!TryParseEntry(Display, out decimal current) ||
                !TryCalculate(current, repeat, _repeatOperand, out decimal repeatedResult))
            {
                ShowError();
                return;
            }

            Display = FormatCanonical(repeatedResult);
            return;
        }

        if (TryParseEntry(Display, out decimal value))
        {
            Display = FormatCanonical(value);
            _mode = EntryMode.Result;
        }
    }

    private void SetEntry(string candidate)
    {
        if (IsExactDecimalEntry(candidate))
        {
            Display = candidate;
        }
    }

    private static bool IsExactDecimalEntry(string candidate)
    {
        return TryParseEntry(candidate, out decimal value) &&
               NormaliseDecimalText(candidate) == NormaliseDecimalText(value.ToString(InvariantCulture));
    }

    private static bool TryParseEntry(string value, out decimal parsed)
    {
        return decimal.TryParse(value, EntryNumberStyles, InvariantCulture, out parsed);
    }

    private static string NormaliseDecimalText(string value)
    {
        bool negative = value.StartsWith("-", StringComparison.Ordinal);
        ReadOnlySpan<char> unsigned = negative ? value.AsSpan(1) : value.AsSpan();
        int point = unsigned.IndexOf('.');
        ReadOnlySpan<char> integer = point < 0 ? unsigned : unsigned[..point];
        ReadOnlySpan<char> fraction = point < 0 ? [] : unsigned[(point + 1)..];

        int firstNonZero = 0;
        while (firstNonZero < integer.Length - 1 && integer[firstNonZero] == '0')
        {
            firstNonZero++;
        }

        integer = integer[firstNonZero..];
        int fractionLength = fraction.Length;
        while (fractionLength > 0 && fraction[fractionLength - 1] == '0')
        {
            fractionLength--;
        }

        fraction = fraction[..fractionLength];
        bool isZero = integer.IndexOfAnyExcept('0') < 0 && fraction.IndexOfAnyExcept('0') < 0;
        if (isZero)
        {
            return "0";
        }

        string normalised = fraction.IsEmpty
            ? integer.ToString()
            : string.Concat(integer, ".", fraction);
        return negative ? "-" + normalised : normalised;
    }

    private static string FormatCanonical(decimal value)
    {
        string text = value.ToString(InvariantCulture);
        int point = text.IndexOf('.');
        if (point >= 0)
        {
            text = text.TrimEnd('0').TrimEnd('.');
        }

        return text is "-0" or "" ? "0" : text;
    }

    private static bool IsDefined(CalculatorOperator operation)
    {
        return operation is CalculatorOperator.Add or CalculatorOperator.Subtract or
            CalculatorOperator.Multiply or CalculatorOperator.Divide;
    }

    private static bool TryCalculate(decimal left, CalculatorOperator operation, decimal right, out decimal result)
    {
        try
        {
            result = operation switch
            {
                CalculatorOperator.Add => left + right,
                CalculatorOperator.Subtract => left - right,
                CalculatorOperator.Multiply => left * right,
                CalculatorOperator.Divide => left / right,
                _ => throw new ArgumentOutOfRangeException(nameof(operation))
            };
            return true;
        }
        catch (OverflowException)
        {
            result = 0;
            return false;
        }
        catch (DivideByZeroException)
        {
            result = 0;
            return false;
        }
    }

    private void ShowError()
    {
        Display = "Error";
        _mode = EntryMode.Error;
        _pendingOperator = null;
        _repeatOperator = null;
    }

    private void ResetCalculation()
    {
        _leftOperand = 0;
        _pendingOperator = null;
        _repeatOperator = null;
        _repeatOperand = 0;
        _mode = EntryMode.Active;
    }
}
