namespace Gubb.Styling;

internal readonly record struct FrameworkStateDefaults(
    IStyleDeclaration? First = null,
    IStyleDeclaration? Second = null,
    IStyleDeclaration? Third = null);
