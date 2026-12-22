namespace Gubb.Controls;

/// <summary>Shared limits for values a control may declare for a selected inspection.</summary>
internal static class ControlInspectionLimits
{
    /// <summary>The maximum length of one case-sensitive inspection name.</summary>
    internal const int MaximumNameLength = 128;

    /// <summary>The maximum number of scalar values declared by one control.</summary>
    internal const int MaximumValues = 256;

    /// <summary>The maximum number of named regions declared by one control.</summary>
    internal const int MaximumRegions = 256;
}
