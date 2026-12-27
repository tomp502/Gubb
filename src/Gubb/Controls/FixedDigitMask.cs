namespace Gubb.Controls;

/// <summary>Selects the input presentation of a supplied date or time picker.</summary>
public enum PickerInputMode
{
    /// <summary>Uses the existing calendar button or separate numeric fields.</summary>
    Standard,
    /// <summary>Uses one fixed-format text field.</summary>
    Masked
}

/// <summary>Selects whether a TimePicker displays whole seconds or only hours and minutes.</summary>
public enum TimePickerPrecision
{
    /// <summary>Displays and accepts hours, minutes and whole seconds.</summary>
    Seconds,
    /// <summary>Displays and accepts hours and minutes, with seconds fixed to zero.</summary>
    Minutes
}

internal sealed class FixedDigitMask
{
    private readonly string _format;
    private readonly char _placeholder;
    private readonly int[] _slots;

    internal FixedDigitMask(string format, char placeholder = '_')
    {
        _format = format;
        _placeholder = placeholder;
        _slots = Enumerable.Range(0, format.Length).Where(index => format[index] == '0').ToArray();
    }

    internal string Empty => new(_format.Select(character => character == '0' ? _placeholder : character).ToArray());
    internal bool IsValidValue(string value) => value.Length == _format.Length &&
        Enumerable.Range(0, value.Length).All(index => _format[index] == '0'
            ? char.IsAsciiDigit(value[index]) || value[index] == _placeholder
            : value[index] == _format[index]);

    internal bool TryReplace(string current, int start, int end, string inserted, int caret,
        TextBox.EditKind kind, bool hasSelection, out string result, out int resultCaret)
    {
        result = current;
        resultCaret = caret;
        if (!IsValidValue(current) || start < 0 || end < start || end > current.Length) return false;
        char[] value = current.ToCharArray();
        int first = Array.FindIndex(_slots, position => position >= start);
        if (start == end && inserted.Length == 0 && kind is TextBox.EditKind.Backspace or TextBox.EditKind.Delete)
        {
            if (kind == TextBox.EditKind.Backspace)
                first = Array.FindLastIndex(_slots, position => position < caret);
            else first = Array.FindIndex(_slots, position => position >= caret);
            if (first < 0) return false;
            value[_slots[first]] = _placeholder;
            resultCaret = _slots[first];
        }
        else
        {
            if (inserted.Length == 1 && !char.IsAsciiDigit(inserted[0]))
            {
                int literal = caret >= 0 && caret < _format.Length && _format[caret] == inserted[0] ? caret : -1;
                if (literal < 0 || caret != literal) return false;
                int afterLiteral = Array.FindIndex(_slots, position => position > literal);
                if (afterLiteral < 0) return false;
                resultCaret = _slots[afterLiteral];
                return true;
            }
            int firstAffected = -1;
            for (int slot = 0; slot < _slots.Length; slot++)
                if (_slots[slot] >= start && _slots[slot] < end)
                {
                    firstAffected = firstAffected < 0 ? slot : firstAffected;
                    value[_slots[slot]] = _placeholder;
                }

            int slotIndex = first;
            string digits;
            if (inserted.Any(character => !char.IsAsciiDigit(character)))
            {
                if (inserted.Length != _format.Length || !IsFormattedInput(inserted)) return false;
                digits = new string(inserted.Where(char.IsAsciiDigit).ToArray());
                slotIndex = 0;
            }
            else digits = inserted;
            if (digits.Length > 0 && (slotIndex < 0 || digits.Length > _slots.Length - slotIndex)) return false;
            for (int index = 0; index < digits.Length; index++)
                value[_slots[slotIndex + index]] = digits[index];

            if (digits.Length == 0 && end > start && firstAffected < 0 && !hasSelection &&
                kind is TextBox.EditKind.Backspace or TextBox.EditKind.Delete)
            {
                int neighbour = kind == TextBox.EditKind.Backspace
                    ? Array.FindLastIndex(_slots, position => position < start)
                    : Array.FindIndex(_slots, position => position >= end);
                if (neighbour >= 0)
                {
                    value[_slots[neighbour]] = _placeholder;
                    firstAffected = neighbour;
                }
            }
            if (digits.Length > 0)
            {
                int next = slotIndex + digits.Length;
                resultCaret = next < _slots.Length ? _slots[next] : _format.Length;
            }
            else resultCaret = firstAffected >= 0 ? _slots[firstAffected] : start;
        }
        result = new string(value);
        return true;
    }

    private bool IsFormattedInput(string value)
    {
        for (int index = 0; index < value.Length; index++)
            if (_format[index] == '0' ? !char.IsAsciiDigit(value[index]) : value[index] != _format[index]) return false;
        return true;
    }

    internal bool IsComplete(string value) => value.Length == _format.Length &&
        _slots.All(position => char.IsAsciiDigit(value[position]));
    internal string Digits(string value) => new(_slots.Select(position => value[position]).ToArray());
}
