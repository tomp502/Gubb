namespace Gubb.Drawing;

/// <summary>Resolved text line and cluster spacing in logical pixels.</summary>
internal readonly record struct TextSpacing(double? LineHeight = null, double LetterSpacing = 0);
