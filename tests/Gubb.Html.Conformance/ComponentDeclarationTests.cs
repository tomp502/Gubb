using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Html.Conformance;

public sealed class ComponentDeclarationTests
{
    [Test]
    public void ReaderReadsDeclarationsWithoutRunningComponentCode()
    {
        GubbComponentDeclarations declarations = GubbComponentDeclarations.ReadAssemblies(
            [typeof(LibraryControl).Assembly.Location]);

        GubbComponentDeclaration component = declarations.Resolve("library-control", "html");
        Assert.That(component.Key, Is.EqualTo("tests.library-control"));
        Assert.That(component.TypeName, Is.EqualTo("Gubb.Html.Conformance.ComponentDeclarationTests.LibraryControl"));
        Assert.That(component.MarkupNames, Has.Member(new ComponentMarkupName("html", "data-gubb-library-control")));
        Assert.That(component.Properties, Has.Member(new GubbBindableProperty("Caption", null)));
        Assert.That(component.Properties, Has.Member(new GubbBindableProperty("Value", "ValueProperty")));

        using var stream = new MemoryStream();
        declarations.Write(stream);
        stream.Position = 0;
        GubbComponentDeclarations roundTrip = GubbComponentDeclarations.Read(stream);
        Assert.That(roundTrip.Resolve("tests.library-control", "html").TypeName,
            Is.EqualTo("Gubb.Html.Conformance.ComponentDeclarationTests.LibraryControl"));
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

    [GubbComponent("tests.library-control")]
    [GubbMarkupName("html", "data-gubb-library-control")]
    public sealed class LibraryControl : UiElement
    {
        static LibraryControl() => throw new InvalidOperationException("The metadata reader must not run component code.");

        [GubbBindable]
        public string Caption { get; set; } = "";

        [GubbBindable(nameof(ValueProperty))]
        public int Value { get; set; }

        public static UiBindingProperty<LibraryControl, int> ValueProperty { get; } = new(
            nameof(Value), target => target.Value, (target, value) => target.Value = value,
            _ => 0, (_, _) => new EmptySubscription());
    }

    private sealed class EmptySubscription : IDisposable
    {
        public void Dispose() { }
    }
}
