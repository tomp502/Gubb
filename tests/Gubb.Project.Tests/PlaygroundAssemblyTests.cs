extern alias PlaygroundWin32;
extern alias PlaygroundWayland;

using System.ComponentModel;
using System.Reflection;
using Gubb.Controls;
using Gubb.Compilation;
using NUnit.Framework;
using Win32Model = PlaygroundWin32::Gubb.Playground.QuoteModel;
using WaylandModel = PlaygroundWayland::Gubb.Playground.QuoteModel;
using Win32Resources = PlaygroundWin32::Gubb.Playground.Shared.VerifiedSampleResource;
using WaylandResources = PlaygroundWayland::Gubb.Playground.Shared.VerifiedSampleResource;
using Win32Catalogue = PlaygroundWin32::Gubb.Playground.Shared.PlaygroundSample;
using WaylandCatalogue = PlaygroundWayland::Gubb.Playground.Shared.PlaygroundSample;

namespace Gubb.Project.Tests;

[TestFixture]
[NonParallelizable]
public sealed class PlaygroundAssemblyTests
{
    [TestCase("Win32")]
    [TestCase("Wayland")]
    public void QuoteModelRoundsTaxAndNotifiesComputedValues(string backend)
    {
        if (backend == "Win32") VerifyQuote(new Win32Model());
        else VerifyQuote(new WaylandModel());
    }

    [TestCase("Win32")]
    [TestCase("Wayland")]
    public void EmbeddedQuoteUiCanBeReadWithoutStartingTheSample(string backend)
    {
        Assembly assembly = backend == "Win32" ? typeof(Win32Model).Assembly : typeof(WaylandModel).Assembly;
        using Stream stream = assembly.GetManifestResourceStream("Gubb.Playground.QuoteCalculator.quote-calculator.gubb")
            ?? throw new AssertionException($"{backend} quote UI resource is missing.");

        CompiledUiDescription description = CompiledUiCodec.Read(stream);

        Assert.That(description.Nodes, Is.Not.Empty);
        Assert.That(description.RootNodeIndex, Is.InRange(0, description.Nodes.Count - 1));
    }

    [TestCase("Win32")]
    [TestCase("Wayland")]
    public void CombinedThemeGalleryCanBeConstructedAndDisposedWithoutStartingAWindow(string backend)
    {
        Assembly assembly = backend == "Win32" ? typeof(Win32Model).Assembly : typeof(WaylandModel).Assembly;
        Type sampleType = assembly.GetType("Gubb.Playground.CombinedThemesFormSample", throwOnError: true)!;
        using IDisposable sample = (IDisposable?)Activator.CreateInstance(sampleType, nonPublic: true)
            ?? throw new AssertionException($"{backend} combined theme gallery could not be constructed.");
    }

    [TestCase("Win32")]
    [TestCase("Wayland")]
    public void RasterResourceReaderVerifiesEmbeddedPng(string backend)
    {
        Assembly assembly;
        MemoryStream raster;
        if (backend == "Win32")
        {
            assembly = typeof(Win32Model).Assembly;
            raster = Win32Resources.ReadRaster(assembly, "Gubb.Playground.RasterA.png");
        }
        else
        {
            assembly = typeof(WaylandModel).Assembly;
            raster = WaylandResources.ReadRaster(assembly, "Gubb.Playground.RasterA.png");
        }

        using (raster)
        {
            byte[] bytes = raster.ToArray();
            Assert.That(bytes.Length, Is.GreaterThan(8));
            Assert.That(bytes[..8], Is.EqualTo(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }));
        }
    }

    [TestCase("Win32")]
    [TestCase("Wayland")]
    public void StrictResourcePreflightAndHtmlAdmissionFollowLooseFormPresence(string backend)
    {
        Assembly assembly = backend == "Win32" ? typeof(Win32Model).Assembly : typeof(WaylandModel).Assembly;
        Type resourceType = assembly.GetType("Gubb.Playground.Shared.VerifiedSampleResource", throwOnError: true)!;
        Type htmlResourceType = assembly.GetType("Gubb.Playground.Shared.HtmlFormResource", throwOnError: true)!;
        MethodInfo preflight = resourceType.GetMethod("Preflight", BindingFlags.Static | BindingFlags.NonPublic)!;
        MethodInfo readHtml = htmlResourceType.GetMethod("Read", BindingFlags.Static | BindingFlags.NonPublic)!;
        string stagedFormPath = Path.Combine(AppContext.BaseDirectory, "html-form.gubb");
        string sourceFormPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..",
            "..", "samples", "Shared", "HtmlForm", "html-form.gubb"));
        if (!File.Exists(sourceFormPath)) sourceFormPath = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(),
            "samples", "Shared", "HtmlForm", "html-form.gubb"));
        byte[] expectedBytes = File.ReadAllBytes(File.Exists(stagedFormPath) ? stagedFormPath : sourceFormPath);
        string temporaryRoot = Path.Combine(Path.GetTempPath(), $"gubb-270-resource-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temporaryRoot);

        const string baseDirectoryKey = "APP_CONTEXT_BASE_DIRECTORY";
        object? previousBaseDirectory = AppContext.GetData(baseDirectoryKey);
        try
        {
            AppContext.SetData(baseDirectoryKey, Path.TrimEndingDirectorySeparator(temporaryRoot) + Path.DirectorySeparatorChar);
            Assert.That(AppContext.BaseDirectory, Is.EqualTo(Path.TrimEndingDirectorySeparator(temporaryRoot) + Path.DirectorySeparatorChar),
                "The managed fixture must confirm that production readers are redirected before invoking them.");

            // The ordinary raster constructor reads only the embedded PNGs, even when the loose form is absent.
            object sample = Activator.CreateInstance(assembly.GetType("Gubb.Playground.RasterImageSample", throwOnError: true)!, nonPublic: true)!;
            IReadOnlyList<ControlPlacement> placements = (IReadOnlyList<ControlPlacement>)sample.GetType()
                .GetProperty("Placements", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(sample)!;
            var image = (Image)placements[1].Control;
            var button = (Button)sample.GetType().GetProperty("Button", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(sample)!;
            Assert.That(image.Source?.Width, Is.EqualTo(128));
            button.DispatchClick();
            Assert.That(image.Source?.Height, Is.EqualTo(128));
            button.DispatchClick();
            Assert.That(image.Source, Is.Null);
            button.DispatchClick();
            Assert.That(image.Source?.Width, Is.EqualTo(128));
            Assert.That(image.Source?.Height, Is.EqualTo(80));

            string expectedMissingPath = Path.Combine(temporaryRoot, "html-form.gubb");
            AssertMissingForm(preflight, expectedMissingPath);
            AssertMissingForm(() => readHtml.Invoke(null, [CompiledUiRegistry.CreateDefault()]), expectedMissingPath);

            File.WriteAllBytes(expectedMissingPath, expectedBytes);
            byte[] restoredBytes = File.ReadAllBytes(expectedMissingPath);
            Assert.That(restoredBytes, Is.EqualTo(expectedBytes));
            preflight.Invoke(null, null);
            object htmlResult = readHtml.Invoke(null, [CompiledUiRegistry.CreateDefault()])!;
            const BindingFlags resultProperties = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            Assert.That(htmlResult.GetType().GetProperty("AcceptedByteCount", resultProperties)!
                .GetValue(htmlResult), Is.EqualTo(expectedBytes.Length));
            Assert.That(((CompiledUiDescription)htmlResult.GetType()
                .GetProperty("Description", resultProperties)!.GetValue(htmlResult)!).Nodes, Is.Not.Empty);
        }
        finally
        {
            AppContext.SetData(baseDirectoryKey, previousBaseDirectory);
            Directory.Delete(temporaryRoot, recursive: true);
        }
    }

    private static void AssertMissingForm(MethodInfo method, string expectedPath) =>
        AssertMissingForm(() => method.Invoke(null, null), expectedPath);

    private static void AssertMissingForm(Action action, string expectedPath)
    {
        TargetInvocationException error = Assert.Throws<TargetInvocationException>(() => action())!;
        Assert.That(error.InnerException, Is.TypeOf<FileNotFoundException>());
        Assert.That(((FileNotFoundException)error.InnerException!).FileName, Is.EqualTo(expectedPath));
        Assert.That(error.InnerException!.Message, Does.Contain("Resource 'html-form.gubb' is missing."));
    }

    [TestCase("Win32")]
    [TestCase("Wayland")]
    public void GallerySelectionUsesBackendCatalogue(string backend)
    {
        using var input = new StringReader("1\n");
        using var output = new StringWriter();
        TextReader oldIn = Console.In;
        TextWriter oldOut = Console.Out;
        try
        {
            Console.SetIn(input);
            Console.SetOut(output);
            int? result;
            string[] selected;
            if (backend == "Win32") result = Win32Catalogue.SelectGallery(["--gallery", "controls"], backend, out selected);
            else result = WaylandCatalogue.SelectGallery(["--gallery", "controls"], backend, out selected);

            Assert.That(result, Is.Null);
            Assert.That(selected, Has.Length.EqualTo(1));
            Assert.That(selected[0], Is.EqualTo(backend == "Win32" ? "--font-label" : "--button-semantics"));
            Assert.That(output.ToString(), Does.Contain($"{backend} sample catalogue — controls"));
            Assert.That(output.ToString(), Does.Contain("Select a sample number"));
        }
        finally
        {
            Console.SetIn(oldIn);
            Console.SetOut(oldOut);
        }
    }

    private static void VerifyQuote<T>(T model) where T : INotifyPropertyChanged
    {
        var notifications = new List<string?>();
        model.PropertyChanged += (_, args) => notifications.Add(args.PropertyName);
        switch (model)
        {
            case Win32Model win32:
                win32.Quantity = 1;
                win32.UnitPrice = 2.025m;
                Assert.That(win32.Subtotal, Is.EqualTo(2.025m));
                Assert.That(win32.Tax, Is.EqualTo(0.41m));
                Assert.That(win32.Total, Is.EqualTo(2.435m));
                win32.UnitPrice = 2.025m;
                break;
            case WaylandModel wayland:
                wayland.Quantity = 1;
                wayland.UnitPrice = 2.025m;
                Assert.That(wayland.Subtotal, Is.EqualTo(2.025m));
                Assert.That(wayland.Tax, Is.EqualTo(0.41m));
                Assert.That(wayland.Total, Is.EqualTo(2.435m));
                wayland.UnitPrice = 2.025m;
                break;
            default:
                Assert.Fail($"Unexpected quote model type: {typeof(T)}");
                break;
        }

        Assert.That(notifications, Does.Contain("UnitPrice"));
        Assert.That(notifications, Does.Contain("Subtotal"));
        Assert.That(notifications, Does.Contain("Tax"));
        Assert.That(notifications, Does.Contain("Total"));
        Assert.That(notifications.Count(name => name == "UnitPrice"), Is.EqualTo(1));
    }
}
