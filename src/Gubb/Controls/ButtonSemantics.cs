namespace Gubb.Controls;

public enum ButtonSemanticRole { Button }

public readonly record struct ButtonDescription(ButtonSemanticRole Role, string Name, bool IsEnabled, bool CanInvoke);
