using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Gubb.Controls;
using Gubb.Drawing;

namespace Gubb.Hosting.Win32;

[ComVisible(true)]
[ClassInterface(ClassInterfaceType.None)]
internal sealed class Win32AccessibilityTextRange : StandardOleMarshalObject, ITextRangeProvider
{
    private readonly Win32AccessibilityElement _element;
    private readonly long _documentGeneration;
    private readonly long _textRevision;
    private readonly Win32AccessibleText _textSnapshot;
    private readonly string _value;
    private readonly TextBoundaryTable _boundaries;
    private int _start;
    private int _end;
    private int _visualLine = -1;
    private int _startVisualLine = -1;
    private int _endVisualLine = -1;

    internal Win32AccessibilityTextRange(Win32AccessibilityElement element, long documentGeneration,
        Win32AccessibleText text, int start, int end, int preferredVisualLine = -1)
    {
        _element = element;
        _documentGeneration = documentGeneration;
        _textSnapshot = text;
        _textRevision = text.Revision;
        _value = text.Value;
        _boundaries = TextBoundaryTable.For(text);
        _start = _boundaries.Snap(start, false);
        _end = Math.Max(_start, _boundaries.Snap(end, true));
        if (_start == _end)
        {
            _visualLine = preferredVisualLine >= 0 ? preferredVisualLine : FindVisualLine(_start, text);
            _startVisualLine = _endVisualLine = _visualLine;
        }
        else
        {
            _startVisualLine = FindVisualLine(_start, text);
            _endVisualLine = FindVisualLine(_end, text);
            _visualLine = -1;
        }
    }

    ITextRangeProvider ITextRangeProvider.Clone()
    {
        Win32AccessibleText current = CheckCurrent();
        var clone = new Win32AccessibilityTextRange(_element, _documentGeneration, current, _start, _end, _visualLine);
        clone._startVisualLine = _startVisualLine;
        clone._endVisualLine = _endVisualLine;
        return clone;
    }

    bool ITextRangeProvider.Compare(ITextRangeProvider range)
    {
        Win32AccessibilityTextRange target = GetComparable(range);
        return _start == target._start && _end == target._end;
    }

    int ITextRangeProvider.CompareEndpoints(Win32UiaTextEndpoint endpoint, ITextRangeProvider targetRange,
        Win32UiaTextEndpoint targetEndpoint)
    {
        Win32AccessibilityTextRange target = GetComparable(targetRange);
        return Endpoint(endpoint).CompareTo(target.Endpoint(targetEndpoint));
    }

    void ITextRangeProvider.ExpandToEnclosingUnit(Win32UiaTextUnit unit)
    {
        CheckCurrent();
        if (_start == _end)
        {
            (_start, _end) = Enclosing(_start, unit);
            return;
        }
        bool startAligned = IsUnitBoundary(_start, unit);
        bool endAligned = IsUnitBoundary(_end, unit);
        if (startAligned && endAligned) return;
        if (!startAligned) _start = Enclosing(_start, unit).Start;
        if (!endAligned) _end = Enclosing(_end, unit).End;
    }

    ITextRangeProvider? ITextRangeProvider.FindAttribute(int attributeId, object value, bool backward)
    {
        Win32AccessibleText text = CheckCurrent();
        _ = backward;
        if (!Win32UiaTextAttributeIds.IsValid(attributeId))
            throw Uia(Win32AccessibilityConstants.E_INVALIDARG, "The text attribute identifier is invalid.");
        if (attributeId == Win32UiaTextAttributeIds.IsReadOnly)
        {
            if (value is not bool expected)
                throw Uia(Win32AccessibilityConstants.E_INVALIDARG, "The read-only attribute requires a Boolean value.");
            if (expected == text.IsReadOnly)
                return new Win32AccessibilityTextRange(_element, _documentGeneration, text, _start, _end, _visualLine);
            return null;
        }
        return null;
    }

    ITextRangeProvider? ITextRangeProvider.FindText(string text, bool backward, bool ignoreCase)
    {
        CheckCurrent();
        if (text is null) throw Uia(Win32AccessibilityConstants.E_INVALIDARG, "The search text cannot be null.");
        if (text.Length == 0) return null;
        StringComparison comparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        int found = -1;
        if (backward)
        {
            for (int i = _boundaries.LastAtOrBefore(_end - text.Length); i >= 0; i--)
            {
                int candidate = _boundaries[i];
                if (candidate < _start) break;
                if (candidate + text.Length <= _end && string.Compare(_value, candidate, text, 0, text.Length, comparison) == 0 &&
                    _boundaries.IsBoundary(candidate + text.Length)) { found = candidate; break; }
            }
        }
        else
        {
            for (int i = _boundaries.FirstAtOrAfter(_start); i < _boundaries.Count; i++)
            {
                int candidate = _boundaries[i];
                if (candidate + text.Length > _end) break;
                if (string.Compare(_value, candidate, text, 0, text.Length, comparison) == 0 &&
                    _boundaries.IsBoundary(candidate + text.Length)) { found = candidate; break; }
            }
        }
        if (found < 0) return null;
        return new Win32AccessibilityTextRange(_element, _documentGeneration, CheckCurrent(), found, found + text.Length);
    }

    object ITextRangeProvider.GetAttributeValue(int attributeId)
    {
        Win32AccessibleText text = CheckCurrent();
        if (!Win32UiaTextAttributeIds.IsValid(attributeId))
            throw Uia(Win32AccessibilityConstants.E_INVALIDARG, "The text attribute identifier is invalid.");
        if (attributeId == Win32UiaTextAttributeIds.IsReadOnly) return text.IsReadOnly;
        return Win32AccessibilityTextRange.GetNotSupportedValue();
    }

    double[] ITextRangeProvider.GetBoundingRectangles()
    {
        Win32AccessibleText text = CheckCurrent();
        TextEditorGeometry? geometry = text.Geometry;
        if (geometry is null || text.TextBounds is not { } textBounds) return [];
        List<double> rectangles = [];
        int caretVisualLine = -1;
        if (_start == _end)
        {
            caretVisualLine = FindVisualLine(_start, text, _visualLine >= 0 ? _visualLine : text.CaretVisualLine ?? -1);
            _visualLine = _startVisualLine = _endVisualLine = caretVisualLine;
        }
        else
        {
            _startVisualLine = FindVisualLine(_start, text, _startVisualLine);
            _endVisualLine = FindVisualLine(_end, text, _endVisualLine);
        }
        for (int i = 0; i < geometry.Lines.Count; i++)
        {
            if (_start == _end && i != caretVisualLine) continue;
            TextEditorLineGeometry line = geometry.Lines[i];
            int start = Math.Max(_start, line.Start);
            int end = Math.Min(_end, line.BreakEnd);
            if (end < start || start == end && _start != _end) continue;
            double left = (text.OriginX ?? 0) + line.XAt(start);
            double right = (text.OriginX ?? 0) + line.XAt(end);
            if (start == end && _start == _end)
            {
                LogicalBounds sourceTextBounds = (text.Transform ?? DisplayTransform.Identity).InverseMap(textBounds);
                left = Math.Clamp(left, sourceTextBounds.X, Math.Max(sourceTextBounds.X, sourceTextBounds.Right - 1));
                right = left + Math.Max(1, geometry.CellWidth);
            }
            double top = (text.OriginY ?? 0) + i * geometry.LineHeight;
            LogicalBounds lineBounds = new(left, top, Math.Max(0, right - left), geometry.LineHeight);
            LogicalBounds clipped = (text.Transform ?? DisplayTransform.Identity).Map(lineBounds).Intersect(textBounds);
            if (clipped.Width <= 0 || clipped.Height <= 0) continue;
            LogicalBounds screen = _element.Session.ToScreen(clipped);
            rectangles.Add(screen.X);
            rectangles.Add(screen.Y);
            rectangles.Add(screen.Width);
            rectangles.Add(screen.Height);
        }
        return rectangles.ToArray();
    }

    IRawElementProviderSimpleNative ITextRangeProvider.GetEnclosingElement()
    {
        CheckCurrent();
        return _element;
    }

    string ITextRangeProvider.GetText(int maxLength)
    {
        CheckCurrent();
        if (maxLength < -1) throw Uia(Win32AccessibilityConstants.E_INVALIDARG, "The maximum length is invalid.");
        int length = _end - _start;
        if (maxLength >= 0) length = Math.Min(length, maxLength);
        length = Math.Max(0, _boundaries.Snap(_start + length, false) - _start);
        return _value.Substring(_start, length);
    }

    int ITextRangeProvider.Move(Win32UiaTextUnit unit, int count)
    {
        CheckCurrent();
        if (count == 0) return 0;
        if (unit == Win32UiaTextUnit.Line) return MoveVisualLine(count);
        bool degenerate = _start == _end;
        if (!degenerate) (_start, _end) = Enclosing(_start, unit);
        int direction = Math.Sign(count);
        int moved = 0;
        while (moved != count)
        {
            int next = StepUnit(_start, unit, direction);
            if (next == _start) break;
            _start = next;
            moved += direction;
        }
        _end = degenerate ? _start : StepUnit(_start, unit, 1);
        _visualLine = FindVisualLine(_start, CheckCurrent(), _startVisualLine);
        return moved;
    }

    int ITextRangeProvider.MoveEndpointByUnit(Win32UiaTextEndpoint endpoint, Win32UiaTextUnit unit, int count)
    {
        CheckCurrent();
        if (count == 0) return 0;
        if (unit == Win32UiaTextUnit.Line) return MoveVisualLineEndpoint(endpoint, count);
        int position = Endpoint(endpoint);
        int moved = 0;
        int direction = Math.Sign(count);
        while (moved != count)
        {
            (int start, int end) = Enclosing(position, unit);
            int next = direction > 0 ? end : start;
            if (next == position)
            {
                next = direction > 0 ? NextBoundary(position) : PreviousBoundary(position);
                if (next == position) break;
                (start, end) = Enclosing(next, unit);
                next = direction > 0 ? end : start;
            }
            if (direction > 0 && position == start) next = end;
            else if (direction < 0 && position == end) next = start;
            if (next == position) break;
            position = next;
            moved += direction;
        }
        SetEndpoint(endpoint, position);
        _visualLine = FindVisualLine(_start, CheckCurrent(), _startVisualLine);
        return moved;
    }

    void ITextRangeProvider.MoveEndpointByRange(Win32UiaTextEndpoint endpoint, ITextRangeProvider targetRange,
        Win32UiaTextEndpoint targetEndpoint)
    {
        Win32AccessibilityTextRange target = GetComparable(targetRange);
        SetEndpoint(endpoint, target.Endpoint(targetEndpoint), targetEndpoint == Win32UiaTextEndpoint.Start ? target._startVisualLine : target._endVisualLine);
    }

    void ITextRangeProvider.Select()
    {
        CheckCurrent();
        if (!_element.Session.Act(_element.Id, Win32AccessibleAction.SelectText, _documentGeneration, _textRevision,
                _start, _end - _start, visualLine: _endVisualLine))
            throw Uia(Win32AccessibilityConstants.UiaEElementNotAvailable, "The text range is no longer available.");
    }

    void ITextRangeProvider.AddToSelection()
    {
        Win32AccessibleText text = CheckCurrent();
        if ((text.SelectionLength ?? 0) > 0 && (text.SelectionStart != _start || text.SelectionLength != _end - _start))
            throw Uia(Win32AccessibilityTextHResults.InvalidOperation, "The provider supports only one selected range.");
        ((ITextRangeProvider)this).Select();
    }

    void ITextRangeProvider.RemoveFromSelection()
    {
        Win32AccessibleText text = CheckCurrent();
        if (text.SelectionStart != _start || text.SelectionLength != _end - _start)
            throw Uia(Win32AccessibilityTextHResults.InvalidOperation, "The range is not the current selection.");
        if (!_element.Session.Act(_element.Id, Win32AccessibleAction.SelectText, _documentGeneration, _textRevision,
                _start, 0, visualLine: _startVisualLine))
            throw Uia(Win32AccessibilityConstants.UiaEElementNotAvailable, "The text range is no longer available.");
    }

    void ITextRangeProvider.ScrollIntoView(bool alignToTop)
    {
        Win32AccessibleText text = CheckCurrent();
        int position = _start;
        int preferredLine;
        if (_start == _end)
        {
            preferredLine = _visualLine >= 0 ? _visualLine : alignToTop ? _startVisualLine : _endVisualLine;
            if (preferredLine < 0 && _start == text.SelectionStart && (text.SelectionLength ?? 0) == 0 &&
                text.CaretVisualLine is int caretLine) preferredLine = caretLine;
        }
        else if (alignToTop)
        {
            preferredLine = _startVisualLine;
        }
        else
        {
            position = PreviousBoundary(_end);
            preferredLine = _endVisualLine;
        }
        if (!_element.Session.Act(_element.Id, Win32AccessibleAction.ScrollText, _documentGeneration, _textRevision,
                position, visualLine: preferredLine, alignBottom: !alignToTop))
            throw Uia(Win32AccessibilityConstants.UiaEElementNotAvailable, "The text range is no longer available.");
    }

    IRawElementProviderSimpleNative[] ITextRangeProvider.GetChildren()
    {
        CheckCurrent();
        return [];
    }

    private Win32AccessibleText CheckCurrent()
    {
        Win32AccessibleNode node = _element.RequireNode();
        Win32AccessibleText? text = node.Text;
        if (_element.Session.Snapshot.DocumentGeneration != _documentGeneration || text is null || text.Revision != _textRevision)
            throw Uia(Win32AccessibilityConstants.UiaEElementNotAvailable, "The text range is no longer available.");
        return text;
    }

    private Win32AccessibilityTextRange GetComparable(ITextRangeProvider range)
    {
        CheckCurrent();
        if (range is not Win32AccessibilityTextRange target || !ReferenceEquals(target._element, _element) ||
            target._documentGeneration != _documentGeneration || target._textRevision != _textRevision)
            throw Uia(Win32AccessibilityConstants.E_INVALIDARG, "The range belongs to a different text provider or document revision.");
        target.CheckCurrent();
        return target;
    }

    private int Endpoint(Win32UiaTextEndpoint endpoint) => endpoint switch
    {
        Win32UiaTextEndpoint.Start => _start,
        Win32UiaTextEndpoint.End => _end,
        _ => throw Uia(Win32AccessibilityConstants.E_INVALIDARG, "The range endpoint is invalid.")
    };

    private void SetEndpoint(Win32UiaTextEndpoint endpoint, int position, int preferredVisualLine = -1)
    {
        position = _boundaries.Snap(position, endpoint == Win32UiaTextEndpoint.End);
        Win32AccessibleText current = CheckCurrent();
        if (endpoint == Win32UiaTextEndpoint.Start)
        {
            if (position > _end) _start = _end = position;
            else _start = position;
            _startVisualLine = FindVisualLine(_start, current, preferredVisualLine >= 0 ? preferredVisualLine : _startVisualLine);
        }
        else if (endpoint == Win32UiaTextEndpoint.End)
        {
            if (position < _start) _start = _end = position;
            else _end = position;
            _endVisualLine = FindVisualLine(_end, current, preferredVisualLine >= 0 ? preferredVisualLine : _endVisualLine);
        }
        else throw Uia(Win32AccessibilityConstants.E_INVALIDARG, "The range endpoint is invalid.");
        if (_start == _end)
        {
            _visualLine = endpoint == Win32UiaTextEndpoint.Start ? _startVisualLine : _endVisualLine;
            _startVisualLine = _endVisualLine = _visualLine;
        }
    }

    private (int Start, int End) Enclosing(int position, Win32UiaTextUnit requested)
    {
        position = _boundaries.Snap(position, false);
        Win32UiaTextUnit unit = requested switch
        {
            Win32UiaTextUnit.Format => Win32UiaTextUnit.Character,
            Win32UiaTextUnit.Page => Win32UiaTextUnit.Paragraph,
            _ => requested
        };
        switch (unit)
        {
            case Win32UiaTextUnit.Character:
                return (position, NextBoundary(position));
            case Win32UiaTextUnit.Word:
                return WordAt(position);
            case Win32UiaTextUnit.Line:
                return LineAt(position);
            case Win32UiaTextUnit.Paragraph:
                return ParagraphAt(position);
            case Win32UiaTextUnit.Document:
                return (0, _value.Length);
            default:
                throw Uia(Win32AccessibilityConstants.E_INVALIDARG, "The text unit is invalid.");
        }
    }

    private bool IsUnitBoundary(int position, Win32UiaTextUnit unit) => position == _value.Length ||
        Enclosing(position, unit).Start == position;

    private int StepUnit(int position, Win32UiaTextUnit unit, int direction)
    {
        (int start, int end) = Enclosing(position, unit);
        if (direction > 0)
        {
            if (position < start) return start;
            if (position < end) return end;
            return end >= _value.Length ? _value.Length : Enclosing(NextBoundary(end), unit).End;
        }
        if (position > end) return end;
        if (position > start) return start;
        return start <= 0 ? 0 : Enclosing(PreviousBoundary(start), unit).Start;
    }

    private (int Start, int End) LineAt(int position)
    {
        Win32AccessibleText text = CheckCurrent();
        if (text.Geometry is null || text.Geometry.Lines.Count == 0) return (0, _value.Length);
        int preferredLine = _start == _end ? _visualLine : position == _end ? _endVisualLine : _startVisualLine;
        int index = FindVisualLine(position, text, preferredLine);
        return index < 0 ? (0, _value.Length) : (text.Geometry.Lines[index].Start, text.Geometry.Lines[index].BreakEnd);
    }

    private int MoveVisualLine(int count)
    {
        Win32AccessibleText text = CheckCurrent();
        if (text.Geometry is not { Lines.Count: > 0 } geometry) return 0;
        int direction = Math.Sign(count), moved = 0;
        bool degenerate = _start == _end;
        int row = FindVisualLine(_start, text, _startVisualLine);
        if (row < 0) return 0;
        if (!degenerate) { _start = geometry.Lines[row].Start; _end = geometry.Lines[row].BreakEnd; }
        while (moved != count)
        {
            if (!TryStepVisualLine(_start, row, direction, geometry, out int nextPosition, out int nextRow)) break;
            _start = nextPosition;
            row = nextRow;
            moved += direction;
        }
        _startVisualLine = row;
        _visualLine = degenerate ? row : -1;
        if (degenerate) _end = _start;
        else if (TryStepVisualLine(_start, row, 1, geometry, out int rangeEnd, out int endRow))
        { _end = rangeEnd; _endVisualLine = endRow; }
        else _end = _start;
        if (degenerate) _endVisualLine = row;
        return moved;
    }

    private int MoveVisualLineEndpoint(Win32UiaTextEndpoint endpoint, int count)
    {
        Win32AccessibleText text = CheckCurrent();
        if (text.Geometry is not { Lines.Count: > 0 } geometry) return 0;
        bool isStart = endpoint == Win32UiaTextEndpoint.Start;
        int position = Endpoint(endpoint);
        int row = FindVisualLine(position, text, isStart ? _startVisualLine : _endVisualLine);
        if (row < 0) return 0;
        int direction = Math.Sign(count), moved = 0;
        while (moved != count)
        {
            if (!TryStepVisualLine(position, row, direction, geometry, out int nextPosition, out int nextRow)) break;
            position = nextPosition;
            row = nextRow;
            SetEndpoint(endpoint, position, row);
            moved += direction;
        }
        if (_start == _end) _visualLine = row;
        return moved;
    }

    private static int FindVisualLine(int position, Win32AccessibleText text, int preferredLine = -1)
    {
        if (text.Geometry is not { Lines.Count: > 0 } geometry) return -1;
        if (preferredLine >= 0 && preferredLine < geometry.Lines.Count &&
            geometry.TryLocate(position, out int preferred, out _, out _, out _, preferredLine) && preferred == preferredLine)
            return preferredLine;
        if (position == text.SelectionStart && (text.SelectionLength ?? 0) == 0 && text.CaretVisualLine is int active &&
            active >= 0 && active < geometry.Lines.Count) return active;
        int result = -1;
        for (int i = 0; i < geometry.Lines.Count; i++)
            if (position >= geometry.Lines[i].Start && position <= geometry.Lines[i].BreakEnd) result = i;
        return result;
    }

    private static bool TryStepVisualLine(int position, int row, int direction, TextEditorGeometry geometry,
        out int nextPosition, out int nextRow)
    {
        TextEditorLineGeometry current = geometry.Lines[row];
        if (direction > 0)
        {
            if (position < current.BreakEnd)
            { nextPosition = current.BreakEnd; nextRow = row; return true; }
            if (row + 1 < geometry.Lines.Count)
            { nextRow = row + 1; nextPosition = geometry.Lines[nextRow].BreakEnd; return true; }
        }
        else
        {
            if (position > current.Start)
            { nextPosition = current.Start; nextRow = row; return true; }
            if (row > 0)
            { nextRow = row - 1; nextPosition = geometry.Lines[nextRow].Start; return true; }
        }
        nextPosition = position; nextRow = row; return false;
    }

    private (int Start, int End) ParagraphAt(int position)
    {
        int start = position;
        while (start > 0)
        {
            int previous = PreviousBoundary(start);
            if (IsLineBreak(previous, start)) break;
            start = previous;
        }
        int end = position;
        while (end < _value.Length)
        {
            int next = NextBoundary(end);
            if (IsLineBreak(end, next)) { end = next; break; }
            end = next;
        }
        return (start, end);
    }

    private (int Start, int End) WordAt(int position)
    {
        if (_value.Length == 0) return (0, 0);
        int start = Math.Min(position, _value.Length);
        if (start == _value.Length) start = PreviousBoundary(start);
        bool word = IsWord(start);
        int end = NextBoundary(start);
        while (start > 0)
        {
            int previous = PreviousBoundary(start);
            if (IsWord(previous) != word) break;
            start = previous;
        }
        while (end < _value.Length && IsWord(end) == word) end = NextBoundary(end);
        return (start, end);
    }

    private bool IsWord(int position)
    {
        if (position >= _value.Length) return false;
        Rune rune = Rune.GetRuneAt(_value, position);
        return Rune.IsLetterOrDigit(rune) || rune.Value == '_';
    }

    private bool IsLineBreak(int start, int end) => start < _value.Length && end > start &&
        (_value[start] == '\n' || _value[start] == '\r');

    private int PreviousBoundary(int position)
        => _boundaries.Previous(position);

    private int NextBoundary(int position)
        => _boundaries.Next(position);

    private static COMException Uia(int hresult, string message) => new(message, hresult);

    private static object GetNotSupportedValue()
    {
        int result = UiaGetReservedNotSupportedValue(out object? value);
        Marshal.ThrowExceptionForHR(result);
        return value ?? throw new COMException("UI Automation did not return its reserved NotSupported value.", result);
    }

    [DllImport("UIAutomationCore.dll", ExactSpelling = true)]
    private static extern int UiaGetReservedNotSupportedValue([MarshalAs(UnmanagedType.IUnknown)] out object? value);

    private sealed class TextBoundaryTable
    {
        private static readonly ConditionalWeakTable<Win32AccessibleText, TextBoundaryTable> Cache = new();
        private readonly int[] _values;

        private TextBoundaryTable(Win32AccessibleText text)
        {
            string value = text.Value;
            List<int> values = [0];
            void AddBoundary(int boundary)
            {
                if (boundary <= values[^1]) return;
                if (boundary < value.Length && value[boundary] == '\n' && value[boundary - 1] == '\r') return;
                values.Add(boundary);
            }

            if (text.Geometry is { Lines.Count: > 0 } geometry)
            {
                foreach (TextEditorLineGeometry line in geometry.Lines)
                {
                    AddBoundary(line.Start);
                    foreach (int boundary in line.Boundaries) AddBoundary(boundary);
                    AddBoundary(line.End);
                    AddBoundary(line.BreakEnd);
                }
            }
            else
            {
                foreach (int boundary in StringInfo.ParseCombiningCharacters(value)) AddBoundary(boundary);
            }
            AddBoundary(value.Length);
            _values = values.ToArray();
        }

        internal static TextBoundaryTable For(Win32AccessibleText text) => Cache.GetValue(text, static key => new TextBoundaryTable(key));
        internal int Count => _values.Length;
        internal int this[int index] => _values[index];
        internal int Snap(int position, bool towardEnd)
        {
            position = Math.Clamp(position, 0, _values[^1]);
            int index = Array.BinarySearch(_values, position);
            if (index >= 0) return position;
            int upper = ~index;
            return towardEnd ? _values[Math.Min(upper, _values.Length - 1)] : _values[Math.Max(0, upper - 1)];
        }
        internal bool IsBoundary(int position) => Array.BinarySearch(_values, position) >= 0;
        internal int Previous(int position)
        {
            int index = Array.BinarySearch(_values, position);
            if (index < 0) index = ~index;
            else if (index > 0) index--;
            return _values[Math.Max(0, index)];
        }
        internal int Next(int position)
        {
            int index = Array.BinarySearch(_values, position);
            if (index < 0) index = ~index;
            else if (index < _values.Length - 1) index++;
            return _values[Math.Min(index, _values.Length - 1)];
        }
        internal int FirstAtOrAfter(int position)
        {
            int index = Array.BinarySearch(_values, position);
            return index >= 0 ? index : ~index;
        }
        internal int LastAtOrBefore(int position)
        {
            int index = Array.BinarySearch(_values, position);
            return index >= 0 ? index : ~index - 1;
        }
    }
}
