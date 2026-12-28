using System.Diagnostics.CodeAnalysis;
using Gubb.Styling;

namespace Gubb.Layout;

/// <summary>Reads structured details from supported layout failures.</summary>
public static class LayoutDiagnostics
{
    /// <summary>Gets the source and tree location for a supported layout validation failure.</summary>
    /// <param name="error">The exception raised by layout.</param>
    /// <param name="details">Receives the failure details when the exception has them.</param>
    /// <returns><see langword="true"/> when the exception contains a supported layout failure.</returns>
    public static bool TryGetFailureDetails(Exception error, [NotNullWhen(true)] out LayoutFailureDetails? details)
    {
        if (error is LayoutValidationException failure)
        {
            details = new LayoutFailureDetails(failure.TreePath, failure.StyleSource);
            return true;
        }

        details = null;
        return false;
    }
}

/// <summary>Identifies the element path and authored style source for a layout failure.</summary>
public sealed class LayoutFailureDetails
{
    internal LayoutFailureDetails(IReadOnlyList<int> treePath, StyleSource? styleSource)
    {
        TreePath = Array.AsReadOnly(treePath.ToArray());
        StyleSource = styleSource;
    }

    /// <summary>Gets child indices from the root to the element that failed.</summary>
    public IReadOnlyList<int> TreePath { get; }
    /// <summary>Gets the winning style source for the property, when available.</summary>
    public StyleSource? StyleSource { get; }
}
