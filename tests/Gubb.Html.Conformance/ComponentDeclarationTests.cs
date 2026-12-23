using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Ui;
using System.ComponentModel;
using NUnit.Framework;

namespace Gubb.Html.Conformance;

public sealed class ComponentDeclarationTests
{
    [Test]
    public void GeneratedDescriptorUsesTheTypedBindingAndDetachesItsEvent()
    {
        var control = new GeneratedBindingControl();
        var model = new BindingModel(2);
        int modelChanges = 0;
        model.PropertyChanged += (_, _) => modelChanges++;

        using IDisposable binding = UiBinding.BindTwoWay(control, GeneratedBindingControl.ValueProperty,
            model, nameof(BindingModel.Value), source => source.Value, (source, value) => source.Value = value);

        Assert.That(control.Value, Is.EqualTo(2));
        control.Value = 5;
        Assert.That(control.Value, Is.EqualTo(3));
        Assert.That(model.Value, Is.EqualTo(3));
        Assert.That(modelChanges, Is.EqualTo(1));

        control.Value = 3;
        Assert.That(modelChanges, Is.EqualTo(1));
        model.Value = 2;
        Assert.That(control.Value, Is.EqualTo(2));

        binding.Dispose();
        control.Value = 1;
        Assert.That(model.Value, Is.EqualTo(2));
        model.Value = 3;
        Assert.That(control.Value, Is.EqualTo(1));
        Assert.That(modelChanges, Is.EqualTo(3));
    }

    [Test]
    public void ReaderReadsDeclarationsWithoutRunningComponentCode()
    {
        GubbComponentDeclarations declarations = GubbComponentDeclarations.ReadAssemblies(
            [typeof(LibraryControl).Assembly.Location]);

        GubbComponentDeclaration component = declarations.Resolve("library-control", "html");
        Assert.That(component.Key, Is.EqualTo("tests.library-control"));
        Assert.That(component.TypeName, Is.EqualTo("Gubb.Html.Conformance.LibraryControl"));
        Assert.That(component.MarkupNames, Has.Member(new ComponentMarkupName("html", "data-gubb-library-control")));
        Assert.That(component.Properties, Has.Member(new GubbBindableProperty("Description", null)));
        Assert.That(component.Properties, Has.Member(new GubbBindableProperty("Caption", "CaptionProperty")));
        Assert.That(component.Properties, Has.Member(new GubbBindableProperty("Value", "ValueProperty")));

        using var stream = new MemoryStream();
        declarations.Write(stream);
        stream.Position = 0;
        GubbComponentDeclarations roundTrip = GubbComponentDeclarations.Read(stream);
        Assert.That(roundTrip.Resolve("tests.library-control", "html").TypeName,
            Is.EqualTo("Gubb.Html.Conformance.LibraryControl"));
    }

    [Test]
    public void ReaderReportsQualifiedCandidatesForAmbiguousShortName()
    {
        var declarations = new GubbComponentDeclarations(
        [
            new("first.library-control", "First", "First.LibraryControl", [], []),
            new("second.library-control", "Second", "Second.LibraryControl", [], [])
        ]);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() =>
            declarations.Resolve("library-control", "html"))!;

        Assert.That(error.Message, Does.Contain("first.library-control"));
        Assert.That(error.Message, Does.Contain("second.library-control"));
    }

    [Test]
    public void AppAliasRenamesOneShortNameWithoutHidingQualifiedKeys()
    {
        var declarations = new GubbComponentDeclarations(
        [
            new("acme.rating", "Acme", "Acme.Rating", [], []),
            new("contoso.rating", "Contoso", "Contoso.Rating", [], [])
        ]).ApplyAliases([new ComponentMarkupAlias("acme.rating", "html", "AcmeRating")]);

        Assert.That(declarations.Resolve("AcmeRating", "html").Key, Is.EqualTo("acme.rating"));
        Assert.That(declarations.Resolve("contoso.rating", "html").Key, Is.EqualTo("contoso.rating"));
        Assert.That(declarations.Resolve("rating", "html").Key, Is.EqualTo("contoso.rating"));
        Assert.Throws<KeyNotFoundException>(() => declarations.Resolve("acme.rating-short", "html"));
    }

}

public abstract class BindingControlBase : UiElement
{
    protected event EventHandler? ValueChanged;
    protected void PublishValueChanged() => ValueChanged?.Invoke(this, EventArgs.Empty);
}

public partial class GeneratedBindingControl : BindingControlBase
{
    private int _value;

    [GubbBindable(TwoWay = true)]
    public int Value
    {
        get => _value;
        set
        {
            int next = Math.Clamp(value, 0, 3);
            if (_value == next) return;
            _value = next;
            PublishValueChanged();
        }
    }
}

internal sealed class BindingModel(int value) : INotifyPropertyChanged
{
    private int _value = value;

    public event PropertyChangedEventHandler? PropertyChanged;

    public int Value
    {
        get => _value;
        set
        {
            if (_value == value) return;
            _value = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Value)));
        }
    }
}

[GubbComponent("tests.library-control")]
[GubbMarkupName("html", "data-gubb-library-control")]
public partial class LibraryControl : UiElement
{
    private string _caption = "";
    static LibraryControl() => throw new InvalidOperationException("The metadata reader must not run component code.");

    [GubbBindable(TwoWay = true)]
    public string Caption
    {
        get => _caption;
        set { if (_caption == value) return; _caption = value; CaptionChanged?.Invoke(this, EventArgs.Empty); }
    }
    private event EventHandler? CaptionChanged;

    [GubbBindable]
    public string Description { get; set; } = "";

    [GubbBindable(nameof(ValueProperty))]
    public int Value { get; set; }

    public static UiBindingProperty<LibraryControl, int> ValueProperty { get; } = new(
        nameof(Value), target => target.Value, (target, value) => target.Value = value,
        _ => 0, (_, _) => static () => { });
}
