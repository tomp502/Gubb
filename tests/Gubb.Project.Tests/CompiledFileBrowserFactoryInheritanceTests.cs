using Gubb.Compilation;
using Gubb.Hosting;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class CompiledFileBrowserFactoryInheritanceTests
{
    [Test]
    public void Derived_filebrowser_factory_is_only_invoked_through_the_hosted_path()
    {
        int factoryCalls = 0;
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault()
            .UseControlFactory<DerivedFileBrowser>("filebrowser", _ =>
            {
                factoryCalls++;
                return new DerivedFileBrowser();
            });
        CompiledUiDescription description = FileBrowserDescription();

        Assert.Throws<InvalidOperationException>(() => CompiledUiLoader.Prepare(description, registry: registry));
        Assert.That(factoryCalls, Is.Zero,
            "A replacement factory must not bypass the host requirement and construct an unhosted FileBrowser.");

        using var root = new UiRoot();
        using PreparedUi prepared = CompiledUiLoader.PrepareHostedForDesignerForRoot(
            root, description, UiForm.CreateHostedFileBrowser, registry);

        Assert.That(factoryCalls, Is.EqualTo(1));
        Assert.That(UiNode.EnumerateAllElements(prepared.Instance).OfType<UiFileBrowser>().Single(),
            Is.TypeOf<DerivedFileBrowser>());
    }

    [Test]
    public void Hosted_filebrowser_creation_checks_the_actual_factory_result()
    {
        var invalid = new UiElement();

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => UiForm.CreateHostedFileBrowser(() => invalid))!;

        Assert.That(error.Message, Does.Contain("UiFileBrowser or subclass"));
        Assert.That(invalid.IsDisposed, Is.True);
    }

    private static CompiledUiDescription FileBrowserDescription() => new(
    [
        new CompiledNodeDefinition("element", tag: "form", content: [CompiledContent.Child(1)]),
        new CompiledNodeDefinition("filebrowser", id: "factory-browser", tag: "div")
    ]);

    private sealed class DerivedFileBrowser : UiFileBrowser { }
}
