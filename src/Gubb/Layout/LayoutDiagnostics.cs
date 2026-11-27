using System.Diagnostics.CodeAnalysis;
using Gubb.Styling;

namespace Gubb.Layout;

public static class LayoutDiagnostics
{
    public static bool TryGetFailureDetails(Exception error, [NotNullWhen(true)] out LayoutFailureDetails? details)
    {
        if (error is FlexRowLayoutException failure)
        {
            details = new LayoutFailureDetails(failure.TreePath, failure.StyleSource);
            return true;
        }

        details = null;
        return false;
    }
}

public sealed class LayoutFailureDetails
{
    internal LayoutFailureDetails(IReadOnlyList<int> treePath, StyleSource? styleSource)
    {
        TreePath = Array.AsReadOnly(treePath.ToArray());
        StyleSource = styleSource;
    }

    public IReadOnlyList<int> TreePath { get; }
    public StyleSource? StyleSource { get; }
}
