using System.Runtime.InteropServices;
using Gubb.Controls;
using Gubb.Drawing;

namespace Gubb.Hosting.Win32;

internal enum Win32UiaTextUnit
{
    Character = 0,
    Format = 1,
    Word = 2,
    Line = 3,
    Paragraph = 4,
    Page = 5,
    Document = 6
}

internal enum Win32UiaTextEndpoint
{
    Start = 0,
    End = 1
}

internal enum Win32UiaSupportedTextSelection
{
    None = 0,
    Single = 1,
    Multiple = 2
}

internal static class Win32AccessibilityTextHResults
{
    internal const int InvalidOperation = unchecked((int)0x80131509);
}

internal static class Win32UiaTextAttributeIds
{
    internal const int First = 40000;
    internal const int IsReadOnly = 40015;
    internal const int Last = 40043;
    internal static bool IsValid(int id) => id >= First && id <= Last;
}

[StructLayout(LayoutKind.Sequential)]
internal struct Win32UiaPoint(double x, double y)
{
    internal double X = x;
    internal double Y = y;
}

[ComImport]
[Guid("3589c92c-63f3-4367-99bb-ada653b77cf2")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ITextProvider
{
    [return: MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_UNKNOWN)]
    ITextRangeProvider[] GetSelection();
    [return: MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_UNKNOWN)]
    ITextRangeProvider[] GetVisibleRanges();
    ITextRangeProvider RangeFromChild([MarshalAs(UnmanagedType.Interface)] IRawElementProviderSimpleNative childElement);
    ITextRangeProvider RangeFromPoint(Win32UiaPoint point);
    ITextRangeProvider DocumentRange { get; }
    Win32UiaSupportedTextSelection SupportedTextSelection { get; }
}

[ComImport]
[Guid("5347ad7b-c355-46f8-aff5-909033582f63")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ITextRangeProvider
{
    ITextRangeProvider Clone();
    [return: MarshalAs(UnmanagedType.Bool)]
    bool Compare([MarshalAs(UnmanagedType.Interface)] ITextRangeProvider range);
    int CompareEndpoints(Win32UiaTextEndpoint endpoint, [MarshalAs(UnmanagedType.Interface)] ITextRangeProvider targetRange,
        Win32UiaTextEndpoint targetEndpoint);
    void ExpandToEnclosingUnit(Win32UiaTextUnit unit);
    ITextRangeProvider? FindAttribute(int attributeId, [MarshalAs(UnmanagedType.Struct)] object value,
        [MarshalAs(UnmanagedType.Bool)] bool backward);
    ITextRangeProvider? FindText([MarshalAs(UnmanagedType.BStr)] string text,
        [MarshalAs(UnmanagedType.Bool)] bool backward, [MarshalAs(UnmanagedType.Bool)] bool ignoreCase);
    [return: MarshalAs(UnmanagedType.Struct)]
    object GetAttributeValue(int attributeId);
    [return: MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_R8)]
    double[] GetBoundingRectangles();
    [return: MarshalAs(UnmanagedType.Interface)]
    IRawElementProviderSimpleNative GetEnclosingElement();
    [return: MarshalAs(UnmanagedType.BStr)]
    string GetText(int maxLength);
    int Move(Win32UiaTextUnit unit, int count);
    int MoveEndpointByUnit(Win32UiaTextEndpoint endpoint, Win32UiaTextUnit unit, int count);
    void MoveEndpointByRange(Win32UiaTextEndpoint endpoint, [MarshalAs(UnmanagedType.Interface)] ITextRangeProvider targetRange,
        Win32UiaTextEndpoint targetEndpoint);
    void Select();
    void AddToSelection();
    void RemoveFromSelection();
    void ScrollIntoView([MarshalAs(UnmanagedType.Bool)] bool alignToTop);
    [return: MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_UNKNOWN)]
    IRawElementProviderSimpleNative[] GetChildren();
}

[ComImport]
[Guid("c7935180-6fb3-4201-b174-7df73adbf64a")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IValueProvider
{
    void SetValue([MarshalAs(UnmanagedType.LPWStr)] string value);
    string Value { [return: MarshalAs(UnmanagedType.BStr)] get; }
    bool IsReadOnly { [return: MarshalAs(UnmanagedType.Bool)] get; }
}

internal partial class Win32AccessibilityElement : ITextProvider, IValueProvider
{
    ITextRangeProvider ITextProvider.DocumentRange
    {
        get
        {
            Win32AccessibleNode node = RequireTextNode();
            Win32AccessibleText text = node.Text!;
            return Range(0, text.Value.Length, text);
        }
    }

    Win32UiaSupportedTextSelection ITextProvider.SupportedTextSelection =>
        RequireTextNode().Role == Win32AccessibleRole.Document || RequireTextNode().Role == Win32AccessibleRole.Edit
            ? Win32UiaSupportedTextSelection.Single : Win32UiaSupportedTextSelection.None;

    ITextRangeProvider[] ITextProvider.GetSelection()
    {
        Win32AccessibleText text = RequireTextNode().Text!;
        int start = text.SelectionStart ?? 0;
        int length = text.SelectionLength ?? 0;
        return [Range(start, start + length, text)];
    }

    ITextRangeProvider[] ITextProvider.GetVisibleRanges()
    {
        Win32AccessibleText text = RequireTextNode().Text!;
        List<ITextRangeProvider> ranges = [];
        LogicalBounds visible = text.TextBounds ?? default;
        DisplayTransform transform = text.Transform ?? DisplayTransform.Identity;
        if (!transform.IsInvertible) return [Range(0, 0, text)];
        LogicalBounds sourceVisible = transform.InverseMap(visible);
        TextEditorGeometry? geometry = text.Geometry;
        if (geometry is null) return [Range(0, 0, text)];
        for (int i = 0; i < geometry.Lines.Count; i++)
        {
            TextEditorLineGeometry line = geometry.Lines[i];
            LogicalBounds lineBounds = new((text.OriginX ?? 0) + line.XAt(line.Start), (text.OriginY ?? 0) + i * geometry.LineHeight,
                Math.Max(0, line.Width), geometry.LineHeight);
            if (!lineBounds.Intersects(sourceVisible)) continue;
            int start = Math.Max(line.Start, HitTest(text, sourceVisible.X, lineBounds.Y));
            int end = Math.Min(line.End, HitTest(text, sourceVisible.Right, lineBounds.Y));
            if (end < start) (start, end) = (end, start);
            ranges.Add(Range(start, end, text, i));
        }
        if (ranges.Count == 0) ranges.Add(Range(0, 0, text));
        return ranges.ToArray();
    }

    ITextRangeProvider ITextProvider.RangeFromChild(IRawElementProviderSimpleNative childElement)
    {
        _ = childElement;
        throw Uia(Win32AccessibilityConstants.E_INVALIDARG, "The element is not a child of this text provider.");
    }

    ITextRangeProvider ITextProvider.RangeFromPoint(Win32UiaPoint point)
    {
        Win32AccessibleText text = RequireTextNode().Text!;
        (double x, double y) = Session.ToContent(point.X, point.Y);
        DisplayTransform transform = text.Transform ?? DisplayTransform.Identity;
        if (!transform.IsInvertible) return Range(0, 0, text);
        (x, y) = transform.InverseMap(x, y);
        double originY = text.OriginY ?? 0;
        double documentY = y - originY;
        if (text.RestrictRangeFromPointToTextBounds && text.TextBounds is { } visible)
        {
            if (visible.Width <= 0 || visible.Height <= 0) return Range(0, 0, text);
            LogicalBounds sourceVisible = transform.InverseMap(visible);
            x = Math.Clamp(x, sourceVisible.X, sourceVisible.Right);
            documentY = Math.Clamp(documentY, sourceVisible.Y - originY,
                Math.BitDecrement(sourceVisible.Bottom - originY));
        }
        TextEditorGeometry? geometry = text.Geometry;
        if (geometry is null || geometry.Lines.Count == 0) return Range(0, 0, text);
        int lineIndex = Math.Clamp((int)Math.Floor(documentY / Math.Max(geometry.LineHeight, double.Epsilon)),
            0, Math.Max(0, geometry.Lines.Count - 1));
        int position = geometry.HitTest(lineIndex, x - (text.OriginX ?? 0));
        position = ClampBoundary(text.Value, position, towardEnd: false);
        return Range(position, position, text, lineIndex);
    }

    Win32AccessibleNode RequireTextNode()
    {
        Win32AccessibleNode node = RequireNode();
        if (node.Text is null) throw Uia(Win32AccessibilityConstants.UiaEElementNotAvailable, "The element does not expose text.");
        return node;
    }

    Win32AccessibilityTextRange Range(int start, int end, Win32AccessibleText text, int preferredVisualLine = -1) =>
        new(this, Session.Snapshot.DocumentGeneration, text, start, end, preferredVisualLine);

    static int HitTest(Win32AccessibleText text, double x, double y)
    {
        TextEditorGeometry? geometry = text.Geometry;
        if (geometry is null || geometry.Lines.Count == 0) return 0;
        int lineIndex = Math.Clamp((int)Math.Floor((y - (text.OriginY ?? 0)) / Math.Max(geometry.LineHeight, double.Epsilon)),
            0, Math.Max(0, geometry.Lines.Count - 1));
        return geometry.HitTest(lineIndex, x - (text.OriginX ?? 0));
    }

    static int ClampBoundary(string value, int index, bool towardEnd)
    {
        index = Math.Clamp(index, 0, value.Length);
        if (index > 0 && index < value.Length && char.IsLowSurrogate(value[index]) && char.IsHighSurrogate(value[index - 1]))
            return towardEnd ? index + 1 : index - 1;
        if (index > 0 && index < value.Length && value[index] == '\n' && value[index - 1] == '\r')
            return towardEnd ? index + 1 : index - 1;
        return index;
    }

    string IValueProvider.Value
    {
        get
        {
            Win32AccessibleNode node = RequireNode();
            if (node.Role is not (Win32AccessibleRole.Edit or Win32AccessibleRole.ComboBox) || node.Text is null)
                throw Uia(Win32AccessibilityConstants.UiaEElementNotAvailable, "The element does not expose the Value pattern.");
            return node.Text.Value;
        }
    }

    bool IValueProvider.IsReadOnly
    {
        get
        {
            Win32AccessibleNode node = RequireNode();
            if (node.Role is not (Win32AccessibleRole.Edit or Win32AccessibleRole.ComboBox) || node.Text is null)
                throw Uia(Win32AccessibilityConstants.UiaEElementNotAvailable, "The element does not expose the Value pattern.");
            return node.Text.IsReadOnly;
        }
    }

    void IValueProvider.SetValue(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        Win32AccessibleNode node = RequireNode();
        Win32AccessibleText? text = node.Text;
        if (node.Role is not (Win32AccessibleRole.Edit or Win32AccessibleRole.ComboBox) || text is null)
            throw Uia(Win32AccessibilityConstants.UiaEElementNotAvailable, "The element does not expose the Value pattern.");
        if (text.IsReadOnly) throw Uia(Win32AccessibilityTextHResults.InvalidOperation, "The value is read-only.");
        if (!node.Enabled) throw Uia(Win32AccessibilityConstants.UiaEElementNotEnabled, "The element is disabled.");
        if (!Session.Act(Id, Win32AccessibleAction.SetValue, Session.Snapshot.DocumentGeneration, text.Revision, value: value))
            throw Uia(Win32AccessibilityConstants.UiaEElementNotAvailable, "The element is no longer available.");
    }

    static COMException Uia(int hresult, string message) => new(message, hresult);
}
