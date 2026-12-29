using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.CustomControls;

/// <summary>One address value edited through associated Street and Town fields.</summary>
public readonly record struct PostalAddress(string Street, string Town);

/// <summary>A small composite address editor that leaves validation and saving to its application.</summary>
[GubbComponent("example.address-editor")]
[GubbMarkupName("html", "example-address-editor")]
public sealed class AddressEditor : UiElement
{
    private static readonly Lazy<IReadOnlyList<StyleSheet>> StyleSheets =
        new(() => ComponentLibraryStyleSheets.Load(nameof(AddressEditor)));

    private readonly TextBox _street = new();
    private readonly TextBox _town = new();
    private bool _isApplyingAddress;

    public AddressEditor()
    {
        SetComponentStyleSheets(StyleSheets.Value);
        Tag = "section";
        AddClass("address-editor");
        DisablesChildrenWhenDisabled = true;

        var streetLabel = new Label { Text = "Street", Target = _street };
        var townLabel = new Label { Text = "Town", Target = _town };
        AddChild(streetLabel);
        AddChild(_street);
        AddChild(townLabel);
        AddChild(_town);
        _street.TextChanged += OnFieldTextChanged;
        _town.TextChanged += OnFieldTextChanged;
    }

    /// <summary>Gets or replaces the current address as one value.</summary>
    public PostalAddress Address
    {
        get
        {
            VerifyOwnerThreadAccess();
            return new(_street.Text, _town.Text);
        }
        set
        {
            VerifyOwnerThreadAccess();
            TextBox.ValidateSingleLineText(value.Street);
            TextBox.ValidateSingleLineText(value.Town);
            PostalAddress previous = new(_street.Text, _town.Text);
            if (previous == value) return;

            _isApplyingAddress = true;
            try
            {
                _street.Text = value.Street;
                _town.Text = value.Town;
            }
            finally
            {
                _isApplyingAddress = false;
            }
        }
    }

    /// <summary>Raised after a user edits either field.</summary>
    public event EventHandler? AddressChanged;

    /// <summary>Gets the compiled default stylesheet for this component.</summary>
    public static IReadOnlyList<StyleSheet> DefaultStyleSheets => StyleSheets.Value;

    /// <summary>Registers this composite for compiled HTML forms.</summary>
    public static CompiledComponentRegistration ComponentRegistration { get; } = new(
        "example.address-editor", static () => new AddressEditor());

    protected override Control? GetFocusTarget() => _street;

    protected override void DisposeCore()
    {
        AddressChanged = null;
        base.DisposeCore();
    }

    private void OnFieldTextChanged(object? sender, EventArgs args)
    {
        if (!_isApplyingAddress)
            AddressChanged?.Invoke(this, EventArgs.Empty);
    }

}
