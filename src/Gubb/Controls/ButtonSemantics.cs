namespace Gubb.Controls;

/// <summary>Identifies the action role reported by a button.</summary>
public enum ButtonSemanticRole
{
    /// <summary>The control invokes a button action.</summary>
    Button
}

/// <summary>Describes a button's action name and current invocation state.</summary>
/// <param name="Role">The button's semantic action role.</param>
/// <param name="Name">The semantic action name, which need not match the visible caption.</param>
/// <param name="IsEnabled">Whether the button is enabled.</param>
/// <param name="CanInvoke">Whether the button can invoke its action in its current state.</param>
/// <remarks>This description does not report checked state or guarantee that the button is visible. <see cref="CanInvoke"/> can be false while <see cref="IsEnabled"/> is true, such as while another input operation is active.</remarks>
public readonly record struct ButtonDescription(ButtonSemanticRole Role, string Name, bool IsEnabled, bool CanInvoke);
