namespace Gubb.Html;

internal static class SourceLineMap
{
    internal static int[] BuildLineStarts(string source)
    {
        var starts = new List<int> { 0 };
        for (int i = 0; i < source.Length; i++)
        {
            if (source[i] == '\r')
            {
                if (i + 1 < source.Length && source[i + 1] == '\n') i++;
                starts.Add(i + 1);
            }
            else if (source[i] == '\n')
            {
                starts.Add(i + 1);
            }
        }
        return starts.ToArray();
    }

    internal static (int Line, int Column) Position(string source, int offset, int[] lineStarts)
    {
        int safe = Math.Clamp(offset, 0, source.Length);
        int found = Array.BinarySearch(lineStarts, safe);
        int lineIndex = found >= 0 ? found : ~found - 1;
        return (lineIndex + 1, safe - lineStarts[lineIndex] + 1);
    }
}
