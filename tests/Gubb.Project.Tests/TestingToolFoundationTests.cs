using System.Reflection;
using System.Runtime.Loader;
using Gubb.Compilation;
using Gubb.Notifications.Generator;
using Gubb.Ui;
using Gubb.UiPilot;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class GubbTestOutputCaptureTests
{
    private const int MaximumOutput = 16_384;
    private const string Secret = "synthetic-secret-token";
    private const string PipeName = "synthetic-pipe-token";
    private const string SessionId = "synthetic-session-token";
    private static readonly Type CaptureType = typeof(GubbTest).GetNestedType("OutputCapture", BindingFlags.NonPublic)!;

    [TestCase(Secret)]
    [TestCase(PipeName)]
    [TestCase(SessionId)]
    public async Task SnapshotRedactsRegisteredTokensAndPreservesOrdinaryOutput(string token)
    {
        const string prefix = "child started; ";
        const string suffix = "; child ready";
        string output = await Capture(prefix + token + suffix);

        Assert.That(output, Is.EqualTo(prefix + "[redacted]" + suffix));
    }

    [TestCase(Secret)]
    [TestCase(PipeName)]
    [TestCase(SessionId)]
    public async Task DrainAndSnapshotDoNotExposeTokensSplitAtReadOrOutputLimit(string token)
    {
        string readBoundary = new string('x', 4094) + token + " tail";
        string readResult = await Capture(readBoundary);
        Assert.That(readResult, Is.EqualTo(new string('x', 4094) + "[redacted] tail"));

        int tokenStart = MaximumOutput - token.Length / 2;
        string truncated = new string('y', tokenStart) + token + " remaining child output";
        string truncatedResult = await Capture(truncated);
        Assert.That(truncatedResult, Is.EqualTo(new string('y', tokenStart) + "\n[output truncated]"));
        Assert.That(truncatedResult.Length, Is.LessThanOrEqualTo(MaximumOutput + "\n[output truncated]".Length));
        Assert.That(truncatedResult, Does.Not.Contain(token));
        Assert.That(truncatedResult, Does.Not.Contain(token[..(token.Length / 2)]));
    }

    [Test]
    public async Task SnapshotUsesCaseInsensitiveRedactionForAnUntruncatedDiagnostic()
    {
        string mixedCase = string.Concat(Secret.Select((character, index) => index % 2 == 0
            ? char.ToUpperInvariant(character) : char.ToLowerInvariant(character)));

        Assert.That(await Capture("normal: " + mixedCase + "."), Is.EqualTo("normal: [redacted]."));
    }

    private static async Task<string> Capture(string text)
    {
        object capture = Activator.CreateInstance(CaptureType, BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null, args: [Secret, PipeName, SessionId], culture: null)!;
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text));
        using var reader = new StreamReader(stream);
        var drain = (Task)CaptureType.GetMethod("DrainAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(capture, [reader, CancellationToken.None])!;
        await drain;
        return (string)CaptureType.GetMethod("Snapshot", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(capture, [new Func<string, string>(Clean)])!;
    }

    private static string Clean(string text) => text.Replace(Secret, "[redacted]", StringComparison.OrdinalIgnoreCase)
        .Replace(PipeName, "[redacted]", StringComparison.OrdinalIgnoreCase)
        .Replace(SessionId, "[redacted]", StringComparison.OrdinalIgnoreCase);
}
[TestFixture]
public sealed class NotificationGeneratorTests
{
    [Test]
    public void GeneratesTypedDefinitionsForSelectedNotifyChangesProperties()
    {
        const string source = """
            using Gubb.Controls;
            using Gubb.Notifications;
            namespace GeneratorFixture;
            [NotifyChanges]
            public partial class Customer
            {
                [Notify] public partial string Name { get; set; }
                [Notify] public partial int Score { get; set; }
                [Notify] public partial int RetryCount { get; set; }
                [DependsOn(nameof(Name), nameof(Score))] public string Description => $"{Name}:{Score}";
                public string InternalSet { get; internal set; } = "internal";
            }
            [GubbBindingsFor(typeof(Customer))]
            internal static partial class CustomerBindings { }
            public static class Exercise
            {
                public static string[] Run()
                {
                    var first = new Customer { Name = "first", Score = 4, RetryCount = 3 };
                    var second = new Customer { Name = "second", Score = 8, RetryCount = 1 };
                    var target = new TextBox();
                    using var attachment = UiBinding.BindTextAttachment(target, first, CustomerBindings.Name);
                    target.Text = "edited";
                    bool firstWasEdited = first.Name == "edited";
                    first.Score = 9;
                    bool unrelatedChangeIgnored = target.Text == "edited";
                    bool replaced = attachment.TryReplaceSource(second);
                    first.Name = "retired";
                    bool retiredSourceIgnored = target.Text == "second";
                    target.Text = "replacement edit";
                    return [firstWasEdited.ToString(), unrelatedChangeIgnored.ToString(), replaced.ToString(), retiredSourceIgnored.ToString(),
                        second.Name, CustomerBindings.Description.Name];
                }
            }
            """;
        CSharpCompilation output = RunGenerator(source, out GeneratorDriverRunResult result,
            "ModelBindingLocalFixture", includeBindingGenerator: true);

        Assert.That(result.Diagnostics, Is.Empty);
        string generated = result.Results.SelectMany(item => item.GeneratedSources)
            .Single(item => item.HintName.EndsWith("CustomerBindings.ModelBindings.g.cs", StringComparison.Ordinal))
            .SourceText.ToString();
        Assert.That(generated, Does.Contain("static model => model.Name"));
        Assert.That(generated, Does.Contain("static (model, value) => model.Score = value"));
        Assert.That(generated, Does.Contain("internal static global::Gubb.Controls.UiWritableSourceProperty"));
        Assert.That(generated, Does.Contain("model.Description"));
        Assert.That(generated, Does.Not.Contain("GetProperty("));
        using var image = new MemoryStream();
        var emit = output.Emit(image);
        Assert.That(emit.Success, Is.True, string.Join(Environment.NewLine, emit.Diagnostics));
        image.Position = 0;
        Assembly assembly = AssemblyLoadContext.Default.LoadFromStream(image);
        Type customerType = assembly.GetType("GeneratorFixture.Customer", throwOnError: true)!;
        Type bindingsType = assembly.GetType("GeneratorFixture.CustomerBindings", throwOnError: true)!;
        object first = Activator.CreateInstance(customerType)!;
        object second = Activator.CreateInstance(customerType)!;
        object name = bindingsType.GetProperty("Name", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
        object score = bindingsType.GetProperty("Score", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
        object retryCount = bindingsType.GetProperty("RetryCount", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
        object description = bindingsType.GetProperty("Description", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
        SetSourceValue(name, first, "Ada");
        SetSourceValue(score, first, 4);
        SetSourceValue(retryCount, first, 3);
        SetSourceValue(name, second, "Lin");
        SetSourceValue(score, second, 8);

        Assert.That(GetSourceValue(name, first), Is.EqualTo("Ada"));
        Assert.That(GetSourceValue(score, second), Is.EqualTo(8));
        Assert.That(GetSourceValue(retryCount, first), Is.EqualTo(3));
        Assert.That(GetSourceValue(description, first), Is.EqualTo("Ada:4"));
        Assert.That(description.GetType().GetProperty("Setter", BindingFlags.Instance | BindingFlags.NonPublic),
            Is.Null);
        var exercise = assembly.GetType("GeneratorFixture.Exercise", throwOnError: true)!;
        string[] resultValues = (string[])exercise.GetMethod("Run", BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, null)!;
        Assert.That(resultValues, Is.EqualTo(new[] { "True", "True", "True", "True", "replacement edit", "Description" }));
    }

    [Test]
    public void ReadOnlyGeneratedPropertyCannotBePassedToATwoWayBinding()
    {
        const string source = """
            using System.ComponentModel;
            using Gubb.Controls;
            using Gubb.Ui;
            namespace GeneratorFixture;
            public class Customer : INotifyPropertyChanged
            {
                public string Description => "computed";
                public event PropertyChangedEventHandler? PropertyChanged;
            }
            [GubbBindingsFor(typeof(Customer))]
            internal static partial class CustomerBindings { }
            public static class Exercise
            {
                public static IDisposable Bind(Customer source) =>
                    UiBinding.BindText(new TextBox(), source, CustomerBindings.Description);
            }
            """;
        CSharpCompilation output = RunGenerator(source, out _, "ReadOnlyBindingFixture",
            includeBindingGenerator: true);

        Assert.That(output.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .Select(diagnostic => diagnostic.Id), Does.Contain("CS1503"));
    }

    [Test]
    public void GenericSelectedModelReportsAnUnsupportedModelDiagnostic()
    {
        const string source = """
            using Gubb.Controls;
            namespace GeneratorFixture;
            public class Customer<T> { public T Value { get; set; } = default!; }
            [GubbBindingsFor(typeof(Customer<>))]
            internal static partial class CustomerBindings { }
            """;
        _ = RunGenerator(source, out GeneratorDriverRunResult result, includeBindingGenerator: true);

        Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Id), Does.Contain("GUBB2002"));
    }

    [Test]
    public void ClosedGenericModelAndValueTypesUseTheirConstructedTypes()
    {
        const string source = """
            using Gubb.Controls;
            namespace GeneratorFixture;
            public class Customer<T> { public T Value { get; set; } = default!; }
            [GubbBindingsFor(typeof(Customer<int>))]
            internal static partial class CustomerBindings { }
            """;
        CSharpCompilation output = RunGenerator(source, out GeneratorDriverRunResult result,
            "ClosedGenericBindingFixture", includeBindingGenerator: true);

        Assert.That(result.Diagnostics, Is.Empty);
        string generated = result.Results.SelectMany(item => item.GeneratedSources)
            .Single(item => item.HintName.EndsWith("CustomerBindings.ModelBindings.g.cs", StringComparison.Ordinal))
            .SourceText.ToString();
        Assert.That(generated, Does.Contain("UiWritableSourceProperty<global::GeneratorFixture.Customer<int>, int>"));
        using var image = new MemoryStream();
        var emit = output.Emit(image);
        Assert.That(emit.Success, Is.True, string.Join(Environment.NewLine, emit.Diagnostics));
    }

    [TestCase("[GubbBindingsFor(typeof(Customer))] public static class NotPartial { }", "GUBB2001")]
    [TestCase("[GubbBindingsFor(typeof(Customer))] public static partial class Conflict { public static int Name { get; } }", "GUBB2003")]
    [TestCase("[GubbBindingsFor(typeof(Customer))] internal static partial class CustomerBindings { }", "GUBB2003")]
    public void InvalidBindingCompanionsReportSpecificDiagnostics(string companion, string diagnosticId)
    {
        string source = """
            using Gubb.Controls;
            namespace GeneratorFixture;
            public class Customer { public string Name { get; set; } = ""; public int CustomerBindings { get; set; } }
            """ + companion;
        _ = RunGenerator(source, out GeneratorDriverRunResult result, includeBindingGenerator: true);
        Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Id), Does.Contain(diagnosticId));
    }

    [Test]
    public void ComponentMetadataRejectsTwoWayOptInWhenTheGeneratorDidNotEmitItsDescriptor()
    {
        const string source = """
            using Gubb.Compilation;
            using Gubb.Ui;
            [GubbComponent("tests.missing-descriptor")]
            public class MissingDescriptorControl : UiElement
            {
                [GubbBindable(TwoWay = true)]
                public int Value { get; set; }
            }
            """;
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Preview));
        var references = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))!
            .Split(Path.PathSeparator)
            .Select(path => MetadataReference.CreateFromFile(path))
            .Concat(new[] { typeof(UiElement).Assembly }
                .Concat(typeof(UiElement).Assembly.GetReferencedAssemblies().Select(Assembly.Load))
                .Select(assembly => MetadataReference.CreateFromFile(assembly.Location)));
        CSharpCompilation compilation = CSharpCompilation.Create("MissingDescriptorFixture", [tree], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var image = new MemoryStream();
        Microsoft.CodeAnalysis.Emit.EmitResult emit = compilation.Emit(image);
        Assert.That(emit.Success, Is.True, string.Join(Environment.NewLine, emit.Diagnostics));

        string assemblyPath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.dll");
        try
        {
            File.WriteAllBytes(assemblyPath, image.ToArray());
            InvalidDataException error = Assert.Throws<InvalidDataException>(() =>
                GubbComponentDeclarations.ReadAssemblies([assemblyPath]))!;
            Assert.That(error.Message, Does.Contain("ValueProperty"));
            Assert.That(error.Message, Does.Contain("Enable the control binding generator"));
        }
        finally { File.Delete(assemblyPath); }
    }

    [Test]
    public void BindingPropertyGeneratorEmitsTypedTwoWayDescriptorAndRemovesTheSameEventHandler()
    {
        const string source = """
            using System;
            namespace Gubb.Ui { public class UiElement { } }
            namespace Gubb.Compilation
            {
                [AttributeUsage(AttributeTargets.Property)]
                public sealed class GubbBindableAttribute : Attribute { public bool TwoWay { get; set; } }
            }
            namespace Gubb.Controls
            {
                public sealed class UiBindingProperty<TTarget, TValue>
                {
                    private readonly Func<TTarget, TValue> _read;
                    private readonly Action<TTarget, TValue> _write;
                    private readonly Func<TTarget, Action, Action> _subscribe;
                    public UiBindingProperty(string name, Func<TTarget, TValue> read, Action<TTarget, TValue> write,
                        Func<TTarget, Action, Action> subscribe) { _read = read; _write = write; _subscribe = subscribe; }
                    public TValue Read(TTarget target) => _read(target);
                    public void Write(TTarget target, TValue value) => _write(target, value);
                    public Action Subscribe(TTarget target, Action changed) => _subscribe(target, changed);
                }
            }
            namespace Fixture
            {
                public sealed class ChangedArgs : EventArgs { }
                public partial class SampleControl : Gubb.Ui.UiElement
                {
                    private int _value;
                    private int _maximum = 5;
                    private bool _enabled;
                    public int Maximum
                    {
                        get => _maximum;
                        set { if (_maximum == value) return; _maximum = value; if (_value > value) Value = value; }
                    }
                    [Gubb.Compilation.GubbBindable(TwoWay = true)]
                    public int Value
                    {
                        get => _value;
                        set { int clamped = Math.Clamp(value, 0, _maximum); if (_value == clamped) return; _value = clamped; ValueChanged?.Invoke(this, new ChangedArgs()); }
                    }
                    public event EventHandler<ChangedArgs>? ValueChanged;
                    [Gubb.Compilation.GubbBindable(TwoWay = true)]
                    public bool Enabled
                    {
                        get => _enabled;
                        set { if (_enabled == value) return; _enabled = value; EnabledChanged?.Invoke(); }
                    }
                    private event Action? EnabledChanged;
                }
                public static class Exercise
                {
                    public static string[] Run()
                    {
                        var control = new SampleControl();
                        control.Value = 4;
                        int changes = 0;
                        Action unsubscribe = SampleControl.ValueProperty.Subscribe(control, () => changes++);
                        SampleControl.ValueProperty.Write(control, 5);
                        control.Maximum = 3;
                        control.Value = 3;
                        unsubscribe();
                        control.Value = 2;
                        Action stopEnabled = SampleControl.EnabledProperty.Subscribe(control, () => changes++);
                        control.Enabled = true;
                        stopEnabled();
                        control.Enabled = false;
                        return new[] { SampleControl.ValueProperty.Read(control).ToString(), changes.ToString() };
                    }
                }
            }
            """;
        CSharpCompilation output = RunBindingGenerator(source, out GeneratorDriverRunResult result, "GeneratedBindingFixture");

        Assert.That(result.Diagnostics, Is.Empty);
        string generated = string.Join(Environment.NewLine,
            result.Results.Single().GeneratedSources.Select(item => item.SourceText.ToString()));
        Assert.That(generated, Does.Contain("ValueProperty"));
        Assert.That(generated, Does.Contain("EnabledProperty"));
        using var image = new MemoryStream();
        Microsoft.CodeAnalysis.Emit.EmitResult emit = output.Emit(image);
        Assert.That(emit.Success, Is.True, string.Join(Environment.NewLine, emit.Diagnostics));
        image.Position = 0;
        Assembly assembly = AssemblyLoadContext.Default.LoadFromStream(image);
        var exercise = assembly.GetType("Fixture.Exercise", throwOnError: true)!;
        string[] values = (string[])exercise.GetMethod("Run", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, null)!;
        Assert.That(values, Is.EqualTo(new[] { "2", "3" }));
    }

    [Test]
    public void BindingPropertyGeneratorRejectsPrivateProtectedEventFromReferencedBase()
    {
        const string baseSource = """
            using System;
            using Gubb.Ui;
            namespace ExternalControls;
            public class BaseControl : UiElement
            {
                private int _value;
                public int Value { get => _value; set { _value = value; ValueChanged?.Invoke(this, EventArgs.Empty); } }
                private protected event EventHandler? ValueChanged;
            }
            """;
        MetadataReference[] frameworkReferences = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))!
            .Split(Path.PathSeparator)
            .Select(path => MetadataReference.CreateFromFile(path))
            .Append(MetadataReference.CreateFromFile(typeof(UiElement).Assembly.Location))
            .ToArray();
        CSharpCompilation baseCompilation = CSharpCompilation.Create("ExternalControls",
            [CSharpSyntaxTree.ParseText(baseSource, new CSharpParseOptions(LanguageVersion.Preview))],
            frameworkReferences, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var baseImage = new MemoryStream();
        Microsoft.CodeAnalysis.Emit.EmitResult baseEmit = baseCompilation.Emit(baseImage);
        Assert.That(baseEmit.Success, Is.True, string.Join(Environment.NewLine, baseEmit.Diagnostics));

        const string consumingSource = """
            namespace Consumer;
            public partial class DerivedControl : ExternalControls.BaseControl
            {
                [Gubb.Compilation.GubbBindable(TwoWay = true)]
                public new int Value { get => base.Value; set => base.Value = value; }
            }
            """;
        var consumerTree = CSharpSyntaxTree.ParseText(consumingSource,
            new CSharpParseOptions(LanguageVersion.Preview));
        CSharpCompilation consumerInput = CSharpCompilation.Create("Consumer",
            [consumerTree], frameworkReferences.Append(MetadataReference.CreateFromImage(baseImage.ToArray())),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new BindingPropertyGenerator().AsSourceGenerator()], parseOptions: new CSharpParseOptions(LanguageVersion.Preview));
        driver = driver.RunGeneratorsAndUpdateCompilation(consumerInput, out _, out _);
        GeneratorDriverRunResult result = driver.GetRunResult();

        Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Id), Does.Contain("GUBB1003"));
        Assert.That(result.Results.Single().GeneratedSources, Is.Empty);
    }

    [TestCase("public partial", "[Gubb.Compilation.GubbBindable(TwoWay = true)] public int Value { get; set; } public event System.EventHandler? Other;", "GUBB1003")]
    [TestCase("public partial", "[Gubb.Compilation.GubbBindable(TwoWay = true)] public int Value { get; set; } public delegate void Changed(); public event Changed? ValueChanged;", "GUBB1003")]
    [TestCase("public partial", "[Gubb.Compilation.GubbBindable(TwoWay = true)] public int Value { get; set; } public event System.EventHandler? ValueChanged; public static int ValueProperty => 0;", "GUBB1004")]
    [TestCase("public partial", "[Gubb.Compilation.GubbBindable(\"ValueProperty\", TwoWay = true)] public int Value { get; set; } public event System.EventHandler? ValueChanged;", "GUBB1005")]
    [TestCase("public partial", "[Gubb.Compilation.GubbBindable(TwoWay = true)] public int Value { get; private set; } public event System.EventHandler? ValueChanged;", "GUBB1002")]
    [TestCase("public", "[Gubb.Compilation.GubbBindable(TwoWay = true)] public int Value { get; set; } public event System.EventHandler? ValueChanged;", "GUBB1001")]
    public void BindingPropertyGeneratorReportsInvalidEventsCollisionsAndOptionConflicts(string typeModifiers,
        string propertyAndMembers, string diagnosticId)
    {
        string source = $$"""
            using System;
            namespace Gubb.Ui { public class UiElement { } }
            namespace Gubb.Compilation
            {
                [AttributeUsage(AttributeTargets.Property)]
                public sealed class GubbBindableAttribute : Attribute
                {
                    public GubbBindableAttribute() { }
                    public GubbBindableAttribute(string descriptorName) { }
                    public bool TwoWay { get; set; }
                }
            }
            namespace Gubb.Controls { public sealed class UiBindingProperty<TTarget, TValue> { } }
            namespace Fixture
            {
                {{typeModifiers}} class SampleControl : Gubb.Ui.UiElement
                {
                    {{propertyAndMembers}}
                }
            }
            """;
        _ = RunBindingGenerator(source, out GeneratorDriverRunResult result, "InvalidGeneratedBindingFixture");
        Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Id), Does.Contain(diagnosticId));
    }

    [Test]
    public void EmitsCompilableChangedOnlyNotificationsInComputedDependencyOrder()
    {
        const string source = """
            using Gubb.Notifications;
            using System.Collections.Generic;
            namespace GeneratorFixture;
            [NotifyChanges]
            public partial class Model
            {
                [Notify] public partial int Value { get; set; }
                [DependsOn(nameof(Value))] public int Double => Value * 2;
                [DependsOn(nameof(Double))] public int Quad => Double * 2;
                [DependsOn(nameof(Value))] public int ValuePlusOne => Value + 1;
                public int Total => Value * 3;
                public void RefreshTotal() => __RaisePropertyChanged(nameof(Total));
            }
            public static class Exercise
            {
                public static string[] Run()
                {
                    var model = new Model();
                    var changes = new List<string>();
                    model.PropertyChanged += (_, args) => changes.Add(args.PropertyName!);
                    model.Value = 1;
                    model.Value = 1;
                    model.Value = 2;
                    model.RefreshTotal();
                    return changes.ToArray();
                }
            }
            """;
        CSharpCompilation output = RunGenerator(source, out GeneratorDriverRunResult result,
            "ComputedNotificationOrderFixture");

        Assert.That(result.Diagnostics, Is.Empty);
        string[] hints = result.Results.Single().GeneratedSources.Select(item => item.HintName).ToArray();
        Assert.That(hints, Does.Contain("NotifyChangesAttributes.g.cs"));
        Assert.That(hints.Any(name => name.StartsWith("NotifyChanges_", StringComparison.Ordinal)), Is.True);
        using var image = new MemoryStream();
        var emit = output.Emit(image);
        Assert.That(emit.Success, Is.True, string.Join(Environment.NewLine, emit.Diagnostics));
        image.Position = 0;
        Assembly assembly = AssemblyLoadContext.Default.LoadFromStream(image);
        var exercise = assembly.GetType("GeneratorFixture.Exercise", throwOnError: true)!;
        var changes = (string[])exercise.GetMethod("Run", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, null)!;

        Assert.That(changes, Is.EqualTo(new[] { "Value", "Double", "Quad", "ValuePlusOne", "Value", "Double", "Quad", "ValuePlusOne", "Total" }));
    }

    [Test]
    public void TracksCollectionItemsAndCurrentChildOnlyWhileAPropertyOrCommandIsObserved()
    {
        const string source = """
            #nullable enable
            using System;
            using Gubb.Notifications;
            using System.Collections.ObjectModel;
            using System.Collections.Generic;
            using System.ComponentModel;
            using System.Linq;
            namespace GeneratorFixture;
            public sealed class TrackingItem : INotifyPropertyChanged
            {
                private PropertyChangedEventHandler? _changed;
                private int _amount;
                private bool _ready;
                public TrackingItem(int amount) => _amount = amount;
                public int Adds { get; private set; }
                public int Removes { get; private set; }
                public event PropertyChangedEventHandler? PropertyChanged
                {
                    add { Adds++; _changed += value; }
                    remove { Removes++; _changed -= value; }
                }
                public int Amount { get => _amount; set { _amount = value; _changed?.Invoke(this, new(nameof(Amount))); } }
                public bool Ready { get => _ready; set { _ready = value; _changed?.Invoke(this, new(nameof(Ready))); } }
            }
            [NotifyChanges]
            public partial class Model
            {
                [Notify] public partial ObservableCollection<TrackingItem> Items { get; set; } = new();
                [Notify] public partial TrackingItem? Child { get; set; }
                [DependsOnItems(nameof(Items), nameof(TrackingItem.Amount))]
                public int Total => Items.Sum(item => item.Amount);
                [DependsOnItems(nameof(Items))]
                public bool HasItems => Items.Count != 0;
                [DependsOnChild(nameof(Child), nameof(TrackingItem.Amount))]
                public int ChildAmount => Child?.Amount ?? 0;
                [DependsOnChild(nameof(Child), nameof(TrackingItem.Ready))]
                public bool CanSave => Child?.Ready ?? false;
                [Command(CanExecute = nameof(CanSave))]
                public void Save() { }
            }
            public static class Exercise
            {
                public static string[] Run()
                {
                    var first = new TrackingItem(2);
                    var second = new TrackingItem(7);
                    var child = new TrackingItem(5);
                    var model = new Model { Items = new ObservableCollection<TrackingItem> { first, first, second }, Child = child };
                    _ = model.Total;
                    _ = model.ChildAmount;
                    bool lazy = first.Adds == 0 && child.Adds == 0;
                    var changes = new List<string>();
                    PropertyChangedEventHandler listener = (_, args) => changes.Add(args.PropertyName!);
                    EventHandler commandListener = (_, _) => changes.Add("CanExecuteChanged");
                    model.PropertyChanged += listener;
                    model.SaveCommand.CanExecuteChanged += commandListener;
                    bool attached = first.Adds == 1 && second.Adds == 1 && child.Adds == 1 && !model.SaveCommand.CanExecute(null);
                    first.Amount = 3;
                    bool duplicateContribution = model.Total == 13 && changes.Count(name => name == "Total") == 1;
                    int firstRemovesBeforeMove = first.Removes;
                    model.Items.Move(0, 2);
                    bool moveKeptSubscriptions = first.Removes == firstRemovesBeforeMove && changes.Count(name => name == "Total") == 2;
                    model.Items.Remove(first);
                    bool oneCopyStillTracked = first.Removes == firstRemovesBeforeMove;
                    first.Amount = 4;
                    bool oneCopyStillContributes = model.Total == 11 && changes.Count(name => name == "Total") == 4;
                    model.Items.Remove(first);
                    bool lastCopyStopped = first.Removes == firstRemovesBeforeMove + 1;
                    child.Ready = true;
                    bool commandNotified = changes.Count(name => name == "CanExecuteChanged") == 1;
                    var replacement = new TrackingItem(5);
                    model.Child = replacement;
                    int childEventsBeforeRetiredChange = changes.Count(name => name == nameof(Model.ChildAmount));
                    child.Amount = 9;
                    bool oldChildIgnored = changes.Count(name => name == nameof(Model.ChildAmount)) == childEventsBeforeRetiredChange;
                    replacement.Amount = 6;
                    bool newChildFollowed = model.ChildAmount == 6 && changes.Count(name => name == nameof(Model.ChildAmount)) == childEventsBeforeRetiredChange + 1;
                    model.PropertyChanged -= listener;
                    bool commandStillKeepsSubscriptions = replacement.Removes == 0;
                    model.SaveCommand.CanExecuteChanged -= commandListener;
                    bool lastListenerReleased = replacement.Removes == 1 && second.Removes == 1;
                    return new[] { "lazy=" + lazy, "attached=" + attached, "duplicate contribution=" + duplicateContribution,
                        "move keeps subscriptions=" + moveKeptSubscriptions, "one copy stays tracked=" + oneCopyStillTracked,
                        "one copy contributes=" + oneCopyStillContributes, "last copy stops=" + lastCopyStopped,
                        "command notified=" + commandNotified, "old child ignored=" + oldChildIgnored,
                        "new child followed=" + newChildFollowed, "command keeps subscriptions=" + commandStillKeepsSubscriptions,
                        "last listener released=" + lastListenerReleased };
                }
            }
            """;
        CSharpCompilation output = RunGenerator(source, out GeneratorDriverRunResult result,
            "CollectionAndChildDependencyFixture");

        Assert.That(result.Diagnostics, Is.Empty);
        using var image = new MemoryStream();
        var emit = output.Emit(image);
        Assert.That(emit.Success, Is.True, string.Join(Environment.NewLine, emit.Diagnostics));
        image.Position = 0;
        Assembly assembly = AssemblyLoadContext.Default.LoadFromStream(image);
        var exercise = assembly.GetType("GeneratorFixture.Exercise", throwOnError: true)!;
        var results = (string[])exercise.GetMethod("Run", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, null)!;

        Assert.That(results, Is.All.Matches<string>(result => result is not null && result.EndsWith("=True", StringComparison.Ordinal)),
            string.Join(Environment.NewLine, results));
    }

    [Test]
    public void TracksFixedCollectionMembershipItemsAndBothCommandKindsInDependencyOrder()
    {
        const string source = """
            #nullable enable
            using System;
            using System.Collections.Generic;
            using System.Collections.ObjectModel;
            using System.ComponentModel;
            using System.Linq;
            using System.Threading.Tasks;
            using Gubb.Notifications;
            namespace CollectionFixture;
            [NotifyChanges]
            public partial class Item : INotifyPropertyChanged
            {
                [Notify] public partial int Value { get; set; }
            }
            [NotifyChanges]
            public partial class Model
            {
                public ObservableCollection<Item> Items { get; } = new();
                [DependsOnItems(nameof(Items), nameof(Item.Value))]
                public int Total => Items.Sum(item => item.Value);
                [DependsOn(nameof(Total))]
                public int DoubleTotal => Total * 2;
                [DependsOnItems(nameof(Items))]
                public int Count => Items.Count;
                [DependsOn(nameof(Count))]
                public bool HasItems => Count > 0;
                [Command(CanExecute = nameof(HasItems))]
                public void Sync() { }
                [Command(CanExecute = nameof(HasItems))]
                public Task Async() => Task.CompletedTask;
            }
            public sealed class MembershipItem : INotifyPropertyChanged
            {
                public int Adds { get; private set; }
                public event PropertyChangedEventHandler? PropertyChanged
                {
                    add { Adds++; }
                    remove { }
                }
            }
            [NotifyChanges]
            public partial class MembershipModel
            {
                public ObservableCollection<MembershipItem> Items { get; } = new();
                [DependsOnItems(nameof(Items))]
                public int Count => Items.Count;
            }
            public static class Exercise
            {
                public static string[] Run()
                {
                    var model = new Model();
                    var first = new Item { Value = 1 };
                    var second = new Item { Value = 2 };
                    model.Items.Add(first);
                    model.Items.Add(second);
                    var changes = new List<string>();
                    var commandChanges = new List<string>();
                    PropertyChangedEventHandler propertyListener = (_, args) => changes.Add(args.PropertyName!);
                    EventHandler commandListener = (_, _) => commandChanges.Add("changed");
                    model.PropertyChanged += propertyListener;
                    model.SyncCommand.CanExecuteChanged += commandListener;
                    model.AsyncCommand.CanExecuteChanged += commandListener;
                    first.Value = 3;
                    bool itemHandlerActive = changes.SequenceEqual(new[] { "Total", "DoubleTotal" });
                    changes.Clear();
                    commandChanges.Clear();
                    var added = new Item { Value = 6 };
                    model.Items.Add(added);
                    bool addOrder = changes.SequenceEqual(new[] { "Count", "Total", "DoubleTotal", "HasItems" }) && commandChanges.Count == 2;

                    changes.Clear();
                    commandChanges.Clear();
                    var replacement = new Item { Value = 4 };
                    model.Items[0] = replacement;
                    bool replaceOrder = changes.SequenceEqual(new[] { "Count", "Total", "DoubleTotal", "HasItems" }) && commandChanges.Count == 2;
                    changes.Clear();
                    commandChanges.Clear();
                    first.Value = 10;
                    bool replacedItemIgnored = changes.Count == 0;
                    replacement.Value = 5;
                    bool replacementFollowed = changes.SequenceEqual(new[] { "Total", "DoubleTotal" });
                    changes.Clear();
                    commandChanges.Clear();
                    model.Items.Clear();
                    bool resetOrder = changes.SequenceEqual(new[] { "Count", "Total", "DoubleTotal", "HasItems" }) && commandChanges.Count == 2;
                    changes.Clear();
                    second.Value = 11;
                    replacement.Value = 12;
                    bool resetItemsIgnored = changes.Count == 0;
                    model.PropertyChanged -= propertyListener;
                    model.SyncCommand.CanExecuteChanged -= commandListener;
                    model.AsyncCommand.CanExecuteChanged -= commandListener;
                    var membershipModel = new MembershipModel();
                    PropertyChangedEventHandler membershipListener = (_, _) => { };
                    membershipModel.PropertyChanged += membershipListener;
                    var membershipOnlyItem = new MembershipItem();
                    membershipModel.Items.Add(membershipOnlyItem);
                    bool membershipDidNotSubscribeToItem = membershipOnlyItem.Adds == 0;
                    membershipModel.PropertyChanged -= membershipListener;
                    return new[]
                    {
                        "fixed collection emits item changes=" + itemHandlerActive,
                        "add order=" + addOrder,
                        "replacement order=" + replaceOrder,
                        "replaced item ignored=" + replacedItemIgnored,
                        "replacement followed=" + replacementFollowed,
                        "reset order=" + resetOrder,
                        "reset items ignored=" + resetItemsIgnored,
                        "membership skips item handlers=" + membershipDidNotSubscribeToItem
                    };
                }
            }
            """;
        CSharpCompilation output = RunGenerator(source, out GeneratorDriverRunResult result,
            "FixedCollectionDependencyFixture", includeContracts: true);

        Assert.That(result.Diagnostics, Is.Empty);
        using var image = new MemoryStream();
        var emit = output.Emit(image);
        Assert.That(emit.Success, Is.True, string.Join(Environment.NewLine, emit.Diagnostics));
        image.Position = 0;
        Assembly assembly = AssemblyLoadContext.Default.LoadFromStream(image);
        var exercise = assembly.GetType("CollectionFixture.Exercise", throwOnError: true)!;
        var results = (string[])exercise.GetMethod("Run", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, null)!;

        Assert.That(results, Is.All.Matches<string>(result => result is not null && result.EndsWith("=True", StringComparison.Ordinal)),
            string.Join(Environment.NewLine, results));
    }

    [Test]
    public void ResolvesReadableMembersInheritedThroughAnInterface()
    {
        const string source = """
            using System.ComponentModel;
            using Gubb.Notifications;
            namespace InterfaceDependencyFixture;
            public interface IBaseChild : INotifyPropertyChanged { int Value { get; } }
            public interface ICurrentChild : IBaseChild { }
            public sealed class Child : ICurrentChild
            {
                private PropertyChangedEventHandler? _changed;
                private int _value;
                public event PropertyChangedEventHandler? PropertyChanged
                {
                    add => _changed += value;
                    remove => _changed -= value;
                }
                public int Value { get => _value; set { _value = value; _changed?.Invoke(this, new(nameof(Value))); } }
            }
            [NotifyChanges]
            public partial class Model
            {
                public ICurrentChild Child { get; } = new Child();
                [DependsOnChild(nameof(Child), nameof(ICurrentChild.Value))]
                public int Value => Child.Value;
            }
            public static class Exercise
            {
                public static bool Run()
                {
                    var model = new Model();
                    int notifications = 0;
                    model.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(Model.Value)) notifications++; };
                    ((Child)model.Child).Value = 3;
                    return model.Value == 3 && notifications == 1;
                }
            }
            """;
        CSharpCompilation output = RunGenerator(source, out GeneratorDriverRunResult result,
            "InterfaceDependencyFixture");

        Assert.That(result.Diagnostics, Is.Empty);
        using var image = new MemoryStream();
        var emit = output.Emit(image);
        Assert.That(emit.Success, Is.True, string.Join(Environment.NewLine, emit.Diagnostics));
        image.Position = 0;
        Assembly assembly = AssemblyLoadContext.Default.LoadFromStream(image);
        var exercise = assembly.GetType("InterfaceDependencyFixture.Exercise", throwOnError: true)!;

        Assert.That(exercise.GetMethod("Run", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, null), Is.EqualTo(true));
    }

    [Test]
    public void CleansPartialDependencySetupAndAllowsAListenerToRetry()
    {
        const string source = """
            #nullable enable
            using System;
            using System.Collections.ObjectModel;
            using System.ComponentModel;
            using System.Linq;
            using Gubb.Notifications;
            namespace GeneratorFixture;
            public sealed class Item : INotifyPropertyChanged
            {
                private PropertyChangedEventHandler? _changed;
                private bool _failNextAdd;
                private int _amount;
                public int Adds { get; private set; }
                public int Removes { get; private set; }
                public event PropertyChangedEventHandler? PropertyChanged
                {
                    add
                    {
                        Adds++;
                        _changed += value;
                        if (!_failNextAdd) return;
                        _failNextAdd = false;
                        throw new InvalidOperationException("subscription failed after attaching");
                    }
                    remove { Removes++; _changed -= value; }
                }
                public int Amount { get => _amount; set { _amount = value; _changed?.Invoke(this, new(nameof(Amount))); } }
                public void FailNextSubscription() => _failNextAdd = true;

                // Equal children still have independent event subscriptions.
                public override bool Equals(object? other) => other is Item;
                public override int GetHashCode() => 0;
            }
            [NotifyChanges]
            public partial class Model
            {
                [Notify] public partial ObservableCollection<Item> Items { get; set; } = new();
                [Notify] public partial Item? Child { get; set; }
                [DependsOnItems(nameof(Items), nameof(Item.Amount))]
                public int Total => Items[0].Amount;
                [DependsOnChild(nameof(Child), nameof(Item.Amount))]
                public int ChildAmount => Child?.Amount ?? 0;
            }
            public static class Exercise
            {
                public static string[] Run()
                {
                    var item = new Item();
                    item.FailNextSubscription();
                    var oldChild = new Item();
                    var model = new Model { Items = new ObservableCollection<Item> { item }, Child = oldChild };
                    var changes = new System.Collections.Generic.List<string>();
                    PropertyChangedEventHandler listener = (_, args) => changes.Add(args.PropertyName!);
                    bool failed = false;
                    try { model.PropertyChanged += listener; }
                    catch (InvalidOperationException) { failed = true; }
                    bool partiallyAttachedWasRemoved = item.Adds == 1 && item.Removes == 1;
                    item.Amount = 2;
                    bool noCallbackAfterFailure = changes.Count == 0;
                    model.PropertyChanged += listener;
                    item.Amount = 3;
                    bool retryWorks = item.Adds == 2 && changes.Count == 1 && model.Total == 3;
                    var replacement = new Item();
                    replacement.FailNextSubscription();
                    bool replacementFailed = false;
                    try { model.Child = replacement; }
                    catch (InvalidOperationException) { replacementFailed = true; }
                    bool failedReplacementKeptOld = replacementFailed && ReferenceEquals(model.Child, oldChild) &&
                        replacement.Adds == 1 && replacement.Removes == 1;
                    int childNotifications = changes.Count(name => name == nameof(Model.ChildAmount));
                    oldChild.Amount = 4;
                    bool oldChildStillObserved = changes.Count(name => name == nameof(Model.ChildAmount)) == childNotifications + 1;
                    model.Child = replacement;
                    int beforeRetiredChange = changes.Count(name => name == nameof(Model.ChildAmount));
                    oldChild.Amount = 5;
                    bool oldChildReleased = changes.Count(name => name == nameof(Model.ChildAmount)) == beforeRetiredChange;
                    replacement.Amount = 6;
                    bool sameReplacementRetried = model.ChildAmount == 6 &&
                        changes.Count(name => name == nameof(Model.ChildAmount)) == beforeRetiredChange + 1;
                    model.PropertyChanged -= listener;
                    bool retryWasReleased = item.Removes == 2 && replacement.Removes == 2;
                    return new[] { "first subscription failed=" + failed, "partial subscription removed=" + partiallyAttachedWasRemoved,
                        "no callback after failure=" + noCallbackAfterFailure, "retry works=" + retryWorks,
                        "failed replacement kept old=" + failedReplacementKeptOld, "old child stayed observed=" + oldChildStillObserved,
                        "old child released=" + oldChildReleased, "same replacement retried=" + sameReplacementRetried,
                        "retry subscription released=" + retryWasReleased };
                }
            }
            """;
        CSharpCompilation output = RunGenerator(source, out GeneratorDriverRunResult result,
            "DependencyRetryFixture");

        Assert.That(result.Diagnostics, Is.Empty);
        using var image = new MemoryStream();
        var emit = output.Emit(image);
        Assert.That(emit.Success, Is.True, string.Join(Environment.NewLine, emit.Diagnostics));
        image.Position = 0;
        Assembly assembly = AssemblyLoadContext.Default.LoadFromStream(image);
        var exercise = assembly.GetType("GeneratorFixture.Exercise", throwOnError: true)!;
        var results = (string[])exercise.GetMethod("Run", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, null)!;

        Assert.That(results, Is.All.Matches<string>(result => result is not null && result.EndsWith("=True", StringComparison.Ordinal)),
            string.Join(Environment.NewLine, results));
    }

    [Test]
    public void RefreshesDynamicDependenciesThroughComputedAliases()
    {
        const string source = """
            using System.Collections.Generic;
            using System.ComponentModel;
            using System.Linq;
            using Gubb.Notifications;
            namespace ComputedAliasFixture;
            [NotifyChanges]
            public partial class Address
            {
                [Notify] public partial string City { get; set; } = "London";
            }
            public sealed class Order
            {
                public Address Address { get; } = new();
                public bool Ready { get; set; } = true;
            }
            [NotifyChanges]
            public partial class Model
            {
                [Notify] public partial Order SelectedOrder { get; set; } = new();
                [DependsOn(nameof(SelectedOrder))]
                public Address CurrentAddress => SelectedOrder.Ready
                    ? SelectedOrder.Address
                    : throw new System.InvalidOperationException("Order is unavailable.");
                [DependsOnChild(nameof(CurrentAddress), nameof(Address.City))]
                public string Summary => CurrentAddress.City;
            }
            public static class Exercise
            {
                public static bool Run()
                {
                    var model = new Model();
                    var changes = new List<string>();
                    model.PropertyChanged += (_, args) => changes.Add(args.PropertyName!);
                    var previous = model.CurrentAddress;
                    var replacement = new Order { Ready = false };
                    try
                    {
                        model.SelectedOrder = replacement;
                        return false;
                    }
                    catch (System.InvalidOperationException error) when (error.Message == "Order is unavailable.")
                    {
                        if (!ReferenceEquals(previous, model.CurrentAddress) || changes.Count != 0)
                            return false;
                    }

                    replacement.Ready = true;
                    model.SelectedOrder = replacement;
                    bool aliasOrder = changes.SequenceEqual(new[] { nameof(Model.SelectedOrder), nameof(Model.CurrentAddress), nameof(Model.Summary) });
                    changes.Clear();
                    previous.City = "Old";
                    bool oldAddressIgnored = changes.Count == 0;
                    replacement.Address.City = "New";
                    bool newAddressObserved = model.Summary == "New" && changes.SequenceEqual(new[] { nameof(Model.Summary) });
                    var next = new Order();
                    model.PropertyChanged += (_, args) =>
                    {
                        if (args.PropertyName == nameof(Model.SelectedOrder))
                            throw new System.InvalidOperationException("Listener failed.");
                    };
                    try
                    {
                        model.SelectedOrder = next;
                        return false;
                    }
                    catch (System.InvalidOperationException error) when (error.Message == "Listener failed.")
                    {
                        changes.Clear();
                    }
                    next.Address.City = "Still connected";
                    return aliasOrder && oldAddressIgnored && newAddressObserved &&
                        changes.SequenceEqual(new[] { nameof(Model.Summary) });
                }
            }
            """;
        CSharpCompilation output = RunGenerator(source, out GeneratorDriverRunResult result,
            "ComputedAliasFixture");

        Assert.That(result.Diagnostics, Is.Empty);
        using var image = new MemoryStream();
        var emit = output.Emit(image);
        Assert.That(emit.Success, Is.True, string.Join(Environment.NewLine, emit.Diagnostics));
        image.Position = 0;
        Assembly assembly = AssemblyLoadContext.Default.LoadFromStream(image);
        var exercise = assembly.GetType("ComputedAliasFixture.Exercise", throwOnError: true)!;

        Assert.That(exercise.GetMethod("Run", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, null), Is.EqualTo(true));
    }

    [TestCase(false, TestName = "InvoiceAndLinesUseLocalNotificationsWithoutContracts")]
    [TestCase(true, TestName = "InvoiceAndLinesShareNotificationsAcrossLibraries")]
    public void ObservesInvoiceDiscountWithoutKeepingLineSubscriptionsAlive(bool separateLibraries)
    {
        const string imports = """
            #nullable enable
            using System;
            using System.Collections.ObjectModel;
            using System.Collections.Specialized;
            using System.ComponentModel;
            using System.Linq;
            using Gubb.Notifications;

            """;
        const string sales = """
            public interface IDiscount : INotifyPropertyChanged
            {
                decimal DiscountRate { get; }
            }

            [NotifyChanges]
            public partial class Line(IDiscount parent)
            {
                [Notify] public partial IDiscount Parent { get; set; } = parent;
                [Notify] public partial decimal Price { get; set; }

                [DependsOn(nameof(Price))]
                [DependsOnChild(nameof(Parent), nameof(IDiscount.DiscountRate))]
                public decimal Amount => Price * (1 - Parent.DiscountRate);
            }

            """;
        const string app = """
            public sealed class Lines : ObservableCollection<Line>
            {
                public int Listeners { get; private set; }

                public override event NotifyCollectionChangedEventHandler? CollectionChanged
                {
                    add
                    {
                        base.CollectionChanged += value;
                        Listeners++;
                    }
                    remove
                    {
                        base.CollectionChanged -= value;
                        Listeners--;
                    }
                }
            }

            [NotifyChanges]
            public partial class Invoice : IDiscount
            {
                [Notify] public partial decimal DiscountRate { get; set; }
                public Lines Lines { get; } = new();

                [DependsOnItems(nameof(Lines), nameof(Line.Amount))]
                public decimal Total => Lines.Sum(line => line.Amount);

                [DependsOn(nameof(Total))]
                public bool CanSave => Total > 125;

                [Command(CanExecute = nameof(CanSave))]
                public void Save() { }

                public void Refresh() => __RaisePropertyChanged(string.Empty);
            }

            [NotifyChanges]
            public partial class Catalogue
            {
                public ObservableCollection<Invoice> Invoices { get; } = new();

                [DependsOnItems(nameof(Invoices), nameof(Invoice.DiscountRate))]
                public decimal Rate => Invoices[0].DiscountRate;
            }

            public static class Exercise
            {
                public static string? Run()
                {
                    var invoice = new Invoice { DiscountRate = 0.1m };
                    var line = new Line(invoice) { Price = 100m };
                    invoice.Lines.Add(line);
                    decimal total = 0;
                    PropertyChangedEventHandler observeTotal = (_, change) =>
                    {
                        if (change.PropertyName == nameof(Invoice.Total))
                            total = invoice.Total;
                    };
                    invoice.PropertyChanged += observeTotal;
                    invoice.PropertyChanged += observeTotal;
                    invoice.PropertyChanged -= observeTotal;
                    invoice.DiscountRate = 0.2m;
                    if (total != 80m || invoice.Lines.Listeners != 1)
                        return "The surviving view should receive the discounted total.";

                    int changes = 0;
                    PropertyChangedEventHandler observeAmount = (_, change) =>
                    {
                        if (change.PropertyName == nameof(Line.Amount))
                            changes++;
                    };
                    line.PropertyChanged += observeAmount;
                    invoice.Lines.Remove(line);
                    invoice.PropertyChanged -= observeTotal;
                    invoice.Refresh();
                    if (invoice.Lines.Listeners != 0 || total != 0m || changes != 1)
                        return "The removed line should still receive a refresh without observing the list.";

                    var replacement = new Invoice();
                    line.Parent = replacement;
                    changes = 0;
                    invoice.DiscountRate = 0.3m;
                    if (changes != 0)
                        return "The replaced parent still has a listener.";
                    replacement.DiscountRate = 0.5m;
                    if (changes != 1 || line.Amount != 50m || replacement.Lines.Listeners != 0)
                        return "Only the new parent should supply the discount.";

                    line.Parent = invoice;
                    changes = 0;
                    invoice.DiscountRate = 0.4m;
                    if (changes != 1)
                        return "Returning to the original parent should leave one subscription.";
                    line.PropertyChanged -= observeAmount;

                    var command = invoice.SaveCommand;
                    bool? enabled = null;
                    EventHandler checkSave = (_, _) => enabled = command.CanExecute(null);
                    command.CanExecuteChanged += checkSave;
                    invoice.DiscountRate = 0.1m;
                    invoice.Lines.Add(new Line(invoice) { Price = 100m });
                    invoice.Lines.Add(new Line(invoice) { Price = 50m });
                    if (enabled != true || invoice.Total != 135m)
                        return "The command should follow lines added after connection.";

                    invoice.DiscountRate = 0.2m;
                    if (enabled != false || invoice.Total != 120m)
                        return "The discount should invalidate command availability.";
                    command.CanExecuteChanged -= checkSave;
                    if (invoice.Lines.Listeners != 0)
                        return "The last command listener should release the collection.";

                    var catalogue = new Catalogue();
                    catalogue.Invoices.Add(invoice);
                    decimal observed = 0;
                    PropertyChangedEventHandler observeRate = (_, _) => observed = catalogue.Rate;
                    catalogue.PropertyChanged += observeRate;
                    invoice.DiscountRate = 0.4m;
                    bool idle = invoice.Lines.Listeners == 0;
                    catalogue.PropertyChanged -= observeRate;
                    return observed == 0.4m && idle
                        ? null : "Observing just an item discount must leave its lines disconnected.";
                }
            }
            """;

        Assembly Compile(string source, string name, out byte[] bytes, MetadataReference[]? references = null)
        {
            var compilation = RunGenerator(imports + source, out var result, name, references, includeContracts: separateLibraries);
            Assert.That(result.Diagnostics, Is.Empty);
            using var image = new MemoryStream();
            var emit = compilation.Emit(image);
            Assert.That(emit.Success, Is.True, string.Join(Environment.NewLine, emit.Diagnostics));
            bytes = image.ToArray();
            image.Position = 0;
            return AssemblyLoadContext.Default.LoadFromStream(image);
        }

        Assembly assembly;
        if (separateLibraries)
        {
            Compile(sales, "InvoiceLines", out var library);
            assembly = Compile(app, "InvoiceApp", out _, [MetadataReference.CreateFromImage(library)]);
        }
        else
        {
            assembly = Compile(sales + app, "StandaloneInvoice", out _);
        }

        var exercise = assembly.GetType("Exercise", throwOnError: true)!;
        Assert.That(exercise.GetMethod("Run")!.Invoke(null, null), Is.Null);
    }

    [Test]
    public void RejectsRecursiveDependencyAttachmentAndUnwindsEarlierSubscriptions()
    {
        const string source = """
            using System;
            using System.ComponentModel;
            using Gubb.Notifications;
            namespace CircularDependencyFixture;
            [NotifyChanges]
            public partial class Invoice
            {
                [Notify] public partial Line Current { get; set; } = null!;
                public int Discount => 5;
                [DependsOnChild(nameof(Current), nameof(Line.Amount))]
                public int Total => Current.Amount;
                public Invoice() => Current = new Line(this);
            }
            public sealed class Line(Invoice parent) : INotifyPropertyChanged
            {
                public Invoice Parent { get; } = parent;
                private PropertyChangedEventHandler? _changed;
                public int Adds { get; private set; }
                public int Removes { get; private set; }
                private int _parentSubscriptionAttempts;
                public event PropertyChangedEventHandler? PropertyChanged
                {
                    add
                    {
                        Adds++;
                        _changed += value;
                        if (++_parentSubscriptionAttempts > 3)
                            throw new InvalidOperationException("Circular test recursion bound reached.");
                        Parent.PropertyChanged += OnParentChanged;
                    }
                    remove
                    {
                        Removes++;
                        _changed -= value;
                        Parent.PropertyChanged -= OnParentChanged;
                    }
                }
                public int Amount => 10 - Parent.Discount;
                private void OnParentChanged(object? sender, PropertyChangedEventArgs args) => _changed?.Invoke(this, args);
            }
            public static class Exercise
            {
                public static bool Run()
                {
                    var invoice = new Invoice();
                    var line = invoice.Current;
                    PropertyChangedEventHandler listener = (_, _) => { };
                    bool failed = false;
                    try { invoice.PropertyChanged += listener; }
                    catch (InvalidOperationException error) { failed = error.Message.Contains("Circular notification dependency", StringComparison.Ordinal); }
                    invoice.PropertyChanged -= listener;
                    return failed && line.Adds == 1 && line.Removes == 1;
                }
            }
            """;
        CSharpCompilation output = RunGenerator(source, out GeneratorDriverRunResult result,
            "CircularDependencyFixture");

        Assert.That(result.Diagnostics, Is.Empty);
        using var image = new MemoryStream();
        var emit = output.Emit(image);
        Assert.That(emit.Success, Is.True, string.Join(Environment.NewLine, emit.Diagnostics));
        image.Position = 0;
        Assembly assembly = AssemblyLoadContext.Default.LoadFromStream(image);
        var exercise = assembly.GetType("CircularDependencyFixture.Exercise", throwOnError: true)!;

        Assert.That(exercise.GetMethod("Run", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, null), Is.EqualTo(true));
    }

    [Test]
    public void GeneratesLazyCommandsWithTypedParametersAndOrderedAvailabilityChanges()
    {
        const string source = """
            using Gubb.Notifications;
            using System.Collections.Generic;
            namespace GeneratorFixture;
            public sealed class Contact { }
            [NotifyChanges]
            public partial class Model
            {
                [Notify] public partial bool CanEdit { get; set; }
                [DependsOn(nameof(CanEdit))] public bool IsAvailable => CanEdit;
                public bool ExternalAccess => true;
                public int Edits { get; private set; }
                [Command] private void Add() { Edits++; }
                [Command(CanExecute = nameof(IsAvailable))]
                private void Edit(Contact contact) { Edits++; }
                [Command(CanExecute = nameof(ExternalAccess))]
                private void Inspect() { Edits++; }
            }
            public static class Exercise
            {
                public static string[] Run()
                {
                    var model = new Model();
                    var changes = new List<string>();
                    var edit = model.EditCommand;
                    bool sameCommand = global::System.Object.ReferenceEquals(edit, model.EditCommand);
                    edit.CanExecuteChanged += (_, _) => changes.Add("CanExecuteChanged");
                    model.PropertyChanged += (_, args) => changes.Add(args.PropertyName!);
                    bool initiallyUnavailable = !edit.CanExecute(new Contact());
                    edit.Execute(new Contact());
                    bool readsUntrackedPredicate = model.InspectCommand.CanExecute(null);
                    model.InspectCommand.Execute(null);
                    model.CanEdit = true;
                    bool rejectsNull = !edit.CanExecute(null);
                    bool rejectsWrongType = !edit.CanExecute(new object());
                    edit.Execute(null);
                    edit.Execute(new object());
                    model.CanEdit = true;
                    bool nowAvailable = edit.CanExecute(new Contact());
                    edit.Execute(new Contact());
                    model.AddCommand.Execute(new object());
                    return new[] { sameCommand.ToString(), initiallyUnavailable.ToString(), readsUntrackedPredicate.ToString(), rejectsNull.ToString(),
                        rejectsWrongType.ToString(), nowAvailable.ToString(), model.Edits.ToString(),
                        string.Join(",", changes) };
                }
            }
            """;
        CSharpCompilation output = RunGenerator(source, out GeneratorDriverRunResult result, "GeneratorCommandFixture");

        Assert.That(result.Diagnostics, Is.Empty);
        using var image = new MemoryStream();
        var emit = output.Emit(image);
        Assert.That(emit.Success, Is.True, string.Join(Environment.NewLine, emit.Diagnostics));
        image.Position = 0;
        Assembly assembly = AssemblyLoadContext.Default.LoadFromStream(image);
        var exercise = assembly.GetType("GeneratorFixture.Exercise", throwOnError: true)!;
        var values = (string[])exercise.GetMethod("Run", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, null)!;

        Assert.That(values, Is.EqualTo(new[]
        {
            "True", "True", "True", "True", "True", "True", "3",
            "CanEdit,IsAvailable,CanExecuteChanged"
        }));
    }

    [Test]
    public void AsyncCommandsUseTheContractsInterfaceInModelAndConsumerAssemblies()
    {
        const string modelSource = """
            using Gubb.Notifications;
            using System.Threading.Tasks;
            namespace AsyncCommandFixture;
            [NotifyChanges]
            public partial class Model
            {
                [Notify] public partial string Text { get; set; }
                [Notify] public partial string SavedText { get; set; }
                [DependsOn(nameof(IsSaveRunning), nameof(Text), nameof(SavedText))]
                public bool CanSave => !IsSaveRunning && Text != SavedText;
                [Command(CanExecute = nameof(CanSave))]
                public Task Save(string value) => Task.CompletedTask;
                [Command]
                public async Task Refresh() => await Task.Yield();
            }
            """;
        CSharpCompilation modelCompilation = RunGenerator(modelSource, out GeneratorDriverRunResult result,
            "AsyncCommandModel", includeContracts: true);

        Assert.That(result.Diagnostics, Is.Empty);
        using var modelImage = new MemoryStream();
        var modelEmit = modelCompilation.Emit(modelImage);
        Assert.That(modelEmit.Success, Is.True, string.Join(Environment.NewLine, modelEmit.Diagnostics));

        const string consumerSource = """
            using AsyncCommandFixture;
            using Gubb.Controls;
            using Gubb.Notifications;
            using System.Threading.Tasks;
            namespace AsyncCommandConsumer;
            public static class SaveHelper
            {
                public static Task<bool> SaveAsync(IAsyncCommand command, string text) => command.ExecuteAsync(text);
                public static Task<bool> AttachAndSaveAsync(Model model, Button button, string text)
                {
                    IAsyncCommand command = model.SaveCommand;
                    button.Command = command;
                    return SaveAsync(command, text);
                }
            }
            """;
        IEnumerable<MetadataReference> consumerReferences =
            ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))!
                .Split(Path.PathSeparator)
                .Where(path => !string.Equals(Path.GetFileNameWithoutExtension(path), "Gubb.Contracts",
                    StringComparison.OrdinalIgnoreCase))
                .Select(path => MetadataReference.CreateFromFile(path))
                .Append(MetadataReference.CreateFromFile(typeof(UiElement).Assembly.Location))
                .Append(ContractsReference())
                .Append(MetadataReference.CreateFromImage(modelImage.ToArray()));
        CSharpCompilation consumerCompilation = CSharpCompilation.Create("AsyncCommandConsumer",
            [CSharpSyntaxTree.ParseText(consumerSource, new CSharpParseOptions(LanguageVersion.Preview))],
            consumerReferences, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
                .WithGeneralDiagnosticOption(ReportDiagnostic.Error));

        using var consumerImage = new MemoryStream();
        var consumerEmit = consumerCompilation.Emit(consumerImage);
        Assert.That(consumerEmit.Success, Is.True, string.Join(Environment.NewLine, consumerEmit.Diagnostics));
    }

    [Test]
    public async Task AsyncCommandsRefuseUiExecuteWithoutAContextAndCleanUpEveryAwaitedOutcome()
    {
        const string source = """
            using Gubb.Notifications;
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using System.Linq;
            namespace AsyncCommandFixture;
            [NotifyChanges]
            public partial class Model
            {
                [Notify] public partial string Text { get; set; }
                [Notify] public partial string SavedText { get; set; }
                [DependsOn(nameof(IsSaveRunning), nameof(Text), nameof(SavedText))]
                public bool CanSave => !IsSaveRunning && Text != SavedText;
                public Task NextSave { get; set; } = Task.CompletedTask;
                public int SaveCalls { get; private set; }
                [Command(CanExecute = nameof(CanSave))]
                public async Task Save(string value)
                {
                    SaveCalls++;
                    await NextSave;
                    SavedText = value;
                }
            }
            public static class Exercise
            {
                public static async Task RunAsync()
                {
                    var model = new Model { Text = "draft", SavedText = "old" };
                    var independent = new Model { Text = "other", SavedText = "old" };
                    var changes = new List<string>();
                    var commandChanges = new List<string>();
                    var firstRunChanges = new List<string>();
                    bool recordingFirstRun = false;
                    Task<bool>? reentrantAttempt = null;
                    model.PropertyChanged += (_, args) =>
                    {
                        changes.Add(args.PropertyName!);
                        if (recordingFirstRun)
                            firstRunChanges.Add(args.PropertyName!);
                        if (args.PropertyName == nameof(model.IsSaveRunning) && model.IsSaveRunning)
                            reentrantAttempt = model.SaveCommand.ExecuteAsync("reentrant");
                    };
                    model.SaveCommand.CanExecuteChanged += (_, _) => commandChanges.Add("changed");

                    Ensure(!model.IsSaveRunning, "the running property should be false before the command is read");
                    Ensure(!independent.IsSaveRunning, "a second model should expose idle state before its command is read");
                    model.Text = model.SavedText;
                    int changesBeforeRefusals = changes.Count;
                    int commandChangesBeforeRefusals = commandChanges.Count;
                    Ensure(!await model.SaveCommand.ExecuteAsync("same"), "a false predicate should refuse an async call");
                    model.Text = "draft";
                    Ensure(!await model.SaveCommand.ExecuteAsync(null), "an invalid parameter should refuse an async call");
                    bool executeRefused = false;
                    try
                    {
                        model.SaveCommand.Execute("draft");
                    }
                    catch (System.InvalidOperationException)
                    {
                        executeRefused = true;
                    }
                    Ensure(executeRefused, "ICommand.Execute should refuse without a live UI context");
                    Ensure(model.SaveCalls == 0, "refused calls must not start the save");
                    Ensure(changes.Count == changesBeforeRefusals + 2,
                        "only the explicit Text edit should notify before a command starts");
                    Ensure(commandChanges.Count == commandChangesBeforeRefusals + 1,
                        "only the explicit Text edit should raise CanExecuteChanged before a command starts");
                    int changesAfterRefusals = changes.Count;
                    int commandChangesAfterRefusals = commandChanges.Count;

                    var firstGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    model.NextSave = firstGate.Task;
                    recordingFirstRun = true;
                    Task<bool> first = model.SaveCommand.ExecuteAsync("saved");
                    Ensure(model.IsSaveRunning, "the command should mark itself running before invoking the save");
                    Ensure(!await model.SaveCommand.ExecuteAsync("second"), "a running command should refuse a second call");
                    model.SaveCommand.Execute("different");
                    Ensure(model.SaveCalls == 1, "ICommand.Execute should refuse a busy command without requiring a UI context");
                    Ensure(reentrantAttempt is not null, "the start notification should be raised before the save runs");
                    Ensure(!await reentrantAttempt!, "a start notification must not re-enter the same command");
                    Ensure(changes.Count == changesAfterRefusals + 2,
                        "refused concurrent calls should not add another running notification");
                    var otherGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    independent.NextSave = otherGate.Task;
                    Task<bool> other = independent.SaveCommand.ExecuteAsync("other");
                    Ensure(independent.IsSaveRunning, "the second model should start its own command");
                    otherGate.SetResult();
                    Ensure(await other && !independent.IsSaveRunning, "the second model should finish independently");
                    Ensure(model.IsSaveRunning, "finishing another model should not finish the first command");
                    firstGate.SetResult();
                    Ensure(await first, "the awaited save should report success");
                    recordingFirstRun = false;
                    Ensure(!model.IsSaveRunning && model.SavedText == "saved", "completion should clear running and commit the saved text");
                    Ensure(firstRunChanges.SequenceEqual(new[]
                    {
                        nameof(model.IsSaveRunning), nameof(model.CanSave),
                        nameof(model.SavedText), nameof(model.CanSave),
                        nameof(model.IsSaveRunning), nameof(model.CanSave)
                    }), "the save should notify its start, end and committed value once in order");
                    Ensure(commandChanges.Count == commandChangesAfterRefusals + 3,
                        "the start, saved value and finish should each update CanExecuteChanged once");

                    var startFailureModel = new Model { Text = "start failure", SavedText = "old" };
                    var expectedStartFailure = new System.InvalidOperationException("start notification failed");
                    System.ComponentModel.PropertyChangedEventHandler failStart = (_, args) =>
                    {
                        if (args.PropertyName == nameof(startFailureModel.IsSaveRunning) && startFailureModel.IsSaveRunning)
                            throw expectedStartFailure;
                    };
                    startFailureModel.PropertyChanged += failStart;
                    bool startFailurePreserved = false;
                    try
                    {
                        await startFailureModel.SaveCommand.ExecuteAsync("must not write");
                    }
                    catch (System.InvalidOperationException exception)
                    {
                        startFailurePreserved = System.Object.ReferenceEquals(expectedStartFailure, exception);
                    }
                    startFailureModel.PropertyChanged -= failStart;
                    Ensure(startFailurePreserved, "the start notification failure should reach the caller");
                    Ensure(!startFailureModel.IsSaveRunning && startFailureModel.SaveCalls == 0,
                        "a failed start notification should clear running before the save method starts");

                    model.Text = "cancel";
                    var cancelGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    model.NextSave = cancelGate.Task;
                    Task<bool> cancelled = model.SaveCommand.ExecuteAsync("cancel");
                    cancelGate.SetCanceled();
                    try
                    {
                        await cancelled;
                        throw new System.InvalidOperationException("cancellation should reach the awaiting caller");
                    }
                    catch (TaskCanceledException)
                    {
                    }
                    Ensure(!model.IsSaveRunning, "cancellation should restore command availability");

                    model.Text = "failure";
                    var failureGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    model.NextSave = failureGate.Task;
                    var expectedFailure = new System.InvalidOperationException("save failed");
                    bool cleanupHandlerThrew = false;
                    System.ComponentModel.PropertyChangedEventHandler failCleanup = (_, args) =>
                    {
                        if (args.PropertyName == nameof(model.IsSaveRunning) && !model.IsSaveRunning)
                        {
                            cleanupHandlerThrew = true;
                            throw new System.InvalidOperationException("cleanup notification failed");
                        }
                    };
                    model.PropertyChanged += failCleanup;
                    Task<bool> failed = model.SaveCommand.ExecuteAsync("failure");
                    failureGate.SetException(expectedFailure);
                    try
                    {
                        await failed;
                        throw new System.InvalidOperationException("the save failure should reach the awaiting caller");
                    }
                    catch (System.InvalidOperationException exception) when (exception.Message == "save failed")
                    {
                        Ensure(System.Object.ReferenceEquals(expectedFailure, exception), "the original exception should reach the caller");
                    }
                    model.PropertyChanged -= failCleanup;
                    Ensure(cleanupHandlerThrew, "the cleanup notification should throw in the failure path");
                    Ensure(!model.IsSaveRunning, "a failure should restore command availability");

                    model.Text = "retry";
                    model.NextSave = Task.CompletedTask;
                    Ensure(await model.SaveCommand.ExecuteAsync("retry"), "the same command should accept a retry after failure");
                    Ensure(model.SavedText == "retry" && !model.IsSaveRunning, "the retry should commit and finish");
                }

                private static void Ensure(bool condition, string message)
                {
                    if (!condition)
                        throw new System.InvalidOperationException(message);
                }
            }
            """;
        CSharpCompilation output = RunGenerator(source, out GeneratorDriverRunResult result,
            "AsyncCommandLifecycleFixture", includeContracts: true);

        Assert.That(result.Diagnostics, Is.Empty);
        using var image = new MemoryStream();
        var emit = output.Emit(image);
        Assert.That(emit.Success, Is.True, string.Join(Environment.NewLine, emit.Diagnostics));
        image.Position = 0;
        Assembly assembly = AssemblyLoadContext.Default.LoadFromStream(image);
        var exercise = assembly.GetType("AsyncCommandFixture.Exercise", throwOnError: true)!;
        await Task.Run(() => (Task)exercise.GetMethod("RunAsync", BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, null)!);
    }

    [TestCase("using Gubb.Notifications; [NotifyChanges] public class NotPartial { [Notify] public partial int Value { get; set; } }", "GUBBNTF001")]
    [TestCase("using Gubb.Notifications; [NotifyChanges] public partial class MissingRoot { [DependsOn(\"Missing\")] public int Computed => 1; }", "GUBBNTF006")]
    [TestCase("using Gubb.Notifications; public partial class MissingMarker { [Notify] public partial int Value { get; set; } }", "GUBBNTF004")]
    [TestCase("using Gubb.Notifications; [NotifyChanges] public partial class Bad { [Command] public static void Run() { } }", "GUBBNTF008")]
    [TestCase("using Gubb.Notifications; [NotifyChanges] public partial class Bad { [Command] public void Run(int first, int second) { } }", "GUBBNTF008")]
    [TestCase("using Gubb.Notifications; [NotifyChanges] public partial class Bad { [Command] public void Run(int? value) { } public void Run(int value) { } }", "GUBBNTF008")]
    [TestCase("using Gubb.Notifications; [NotifyChanges] public partial class Bad { [Command] private partial void Run(); }", "GUBBNTF008")]
    [TestCase("using Gubb.Notifications; [NotifyChanges] public partial class Bad { [Command] public void Run(dynamic value) { } }", "GUBBNTF008")]
    [TestCase("using Gubb.Notifications; [NotifyChanges] public partial class Bad { [Command(CanExecute = null)] public void Run() { } }", "GUBBNTF009")]
    [TestCase("using Gubb.Notifications; [NotifyChanges] public partial class Bad { public int RunCommand => 0; [Command] public void Run() { } }", "GUBBNTF010")]
    [TestCase("using Gubb.Notifications; [NotifyChanges] public partial class Bad { [Command] public void Foo() { } [Command] public void _Foo() { } }", "GUBBNTF010")]
    [TestCase("using Gubb.Notifications; [NotifyChanges] public partial class Bad { [Command] public void _Foo() { } [Command] public void Foo() { } }", "GUBBNTF010")]
    [TestCase("using Gubb.Notifications; using System.Threading.Tasks; [NotifyChanges] public partial class Bad { [Command] public Task<int> Run() => Task.FromResult(1); }", "GUBBNTF008")]
    [TestCase("using Gubb.Notifications; using System.Threading.Tasks; [NotifyChanges] public partial class Bad { [Command] public ValueTask Run() => ValueTask.CompletedTask; }", "GUBBNTF008")]
    [TestCase("using Gubb.Notifications; using System.Threading.Tasks; [NotifyChanges] public partial class Bad { [Command] public async void Run() { await Task.Yield(); } }", "GUBBNTF008")]
    [TestCase("using Gubb.Notifications; using System.Threading.Tasks; [NotifyChanges] public partial class Bad { [Command] public Task Run() => Task.CompletedTask; [Command] public Task Run(string value) => Task.CompletedTask; }", "GUBBNTF008")]
    [TestCase("using Gubb.Notifications; using System.Threading.Tasks; [NotifyChanges] public partial class Bad { public bool IsSaveRunning => false; [Command] public Task Save() => Task.CompletedTask; }", "GUBBNTF010")]
    [TestCase("using Gubb.Notifications; using System.Threading.Tasks; [NotifyChanges] public partial class SaveCommand { [Command] public Task Save() => Task.CompletedTask; }", "GUBBNTF010")]
    [TestCase("using Gubb.Notifications; [NotifyChanges] public partial class Bad { [DependsOn(nameof(IsSavRunning))] public bool CanSave => false; }", "GUBBNTF006")]
    [TestCase("using Gubb.Notifications; using System.Collections.Generic; [NotifyChanges] public partial class Bad { public List<int> Values { get; } = new(); [DependsOnItems(nameof(Values))] public int Count => Values.Count; }", "GUBBNTF006")]
    [TestCase("using Gubb.Notifications; public sealed class Child { public int Value { get; } } [NotifyChanges] public partial class Bad { public Child Current { get; } = new(); [DependsOnChild(nameof(Current), nameof(Child.Value))] public int Value => Current.Value; }", "GUBBNTF006")]
    [TestCase("using Gubb.Notifications; using System.ComponentModel; public sealed class Item : INotifyPropertyChanged { public event PropertyChangedEventHandler? PropertyChanged; public int Value { get; set; } } [NotifyChanges] public partial class Bad { [Notify] public partial Item Current { get; set; } [DependsOnChild(nameof(Current), \"Vlaue\")] public int Value => Current.Value; }", "GUBBNTF006")]
    [TestCase("using Gubb.Notifications; using System.Collections.ObjectModel; [NotifyChanges] public partial class Bad { public ObservableCollection<int> Values { get; } = new(); [DependsOnItems(nameof(Values), null)] public int Count => Values.Count; }", "GUBBNTF006")]
    [TestCase("using Gubb.Notifications; [NotifyChanges] public partial class Bad { public int __RaisePropertyChanged => 0; [Notify] public partial int Value { get; set; } }", "GUBBNTF002")]
    [TestCase("using Gubb.Notifications; [NotifyChanges] public partial class Bad { [Command(CanExecute = nameof(IsSavRunning))] public void Save() { } }", "GUBBNTF009")]
    [TestCase("using Gubb.Notifications; public partial class Bad { [Command] public void Run() { } }", "GUBBNTF011")]
    public void InvalidSourcesReportGeneratorDiagnosticsWithoutEmittingClass(string source, string diagnosticId)
    {
        CSharpCompilation output = RunGenerator(source, out GeneratorDriverRunResult result);

        Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Id), Does.Contain(diagnosticId));
        string[] hints = result.Results.Single().GeneratedSources.Select(item => item.HintName).ToArray();
        Assert.That(hints, Does.Contain("NotifyChangesAttributes.g.cs"));
        Assert.That(hints.Any(name => name.StartsWith("NotifyChanges_", StringComparison.Ordinal)), Is.False);
    }

    [Test]
    public void AsyncCommandsReportMissingContractsWithoutEmittingAConsumerCopy()
    {
        const string source = "using Gubb.Notifications; using System.Threading.Tasks; [NotifyChanges] public partial class Model { [Command] public Task Save() => Task.CompletedTask; }";
        CSharpCompilation missingContracts = RunGenerator(source, out GeneratorDriverRunResult result,
            includeContracts: false);

        Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Id), Does.Contain("GUBBNTF012"));
        Assert.That(missingContracts.GetTypeByMetadataName("Gubb.Notifications.IAsyncCommand"), Is.Null);
        Assert.That(result.Results.Single().GeneratedSources.Any(item =>
            item.SourceText.ToString().Contains("interface IAsyncCommand", StringComparison.Ordinal)), Is.False);

        const string synchronousSource = "using Gubb.Notifications; [NotifyChanges] public partial class SyncModel { [Command] public void Save() { } }";
        CSharpCompilation synchronous = RunGenerator(synchronousSource, out GeneratorDriverRunResult syncResult,
            includeContracts: false);
        Assert.That(syncResult.Diagnostics, Is.Empty);
        using var image = new MemoryStream();
        var emit = synchronous.Emit(image);
        Assert.That(emit.Success, Is.True, string.Join(Environment.NewLine, emit.Diagnostics));
    }

    private static CSharpCompilation RunGenerator(string source, out GeneratorDriverRunResult result,
        string assemblyName = "GeneratorFixture", IEnumerable<MetadataReference>? additionalReferences = null,
        bool includeBindingGenerator = false, bool? includeContracts = null)
    {
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Preview));
        IEnumerable<MetadataReference> references = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))!
            .Split(Path.PathSeparator)
            .Select(path => MetadataReference.CreateFromFile(path))
            .Append(MetadataReference.CreateFromFile(typeof(Gubb.Controls.UiBinding).Assembly.Location));
        if (additionalReferences is not null) references = references.Concat(additionalReferences);
        if (includeContracts.HasValue)
        {
            references = references.Where(reference => !string.Equals(
                Path.GetFileNameWithoutExtension(reference.Display), "Gubb.Contracts", StringComparison.OrdinalIgnoreCase));
            if (includeContracts.Value)
                references = references.Append(ContractsReference());
        }
        CSharpCompilation input = CSharpCompilation.Create(assemblyName, [tree], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var parseOptions = new CSharpParseOptions(LanguageVersion.Preview);
        ISourceGenerator[] generators = includeBindingGenerator
            ? [new NotifyChangesGenerator().AsSourceGenerator(), new ModelBindingSourceGenerator().AsSourceGenerator()]
            : [new NotifyChangesGenerator().AsSourceGenerator()];
        GeneratorDriver driver = CSharpGeneratorDriver.Create(generators, parseOptions: parseOptions);
        driver = driver.RunGeneratorsAndUpdateCompilation(input, out var updated, out _);
        result = driver.GetRunResult();
        return (CSharpCompilation)updated;
    }

    private static MetadataReference ContractsReference() =>
        MetadataReference.CreateFromFile(typeof(Gubb.Notifications.IAsyncCommand).Assembly.Location);

    private static object? GetSourceValue(object definition, object source) =>
        ((Delegate)definition.GetType().GetProperty("Getter", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(definition)!).DynamicInvoke(source);

    private static void SetSourceValue(object definition, object source, object value) =>
        ((Delegate)definition.GetType().GetProperty("Setter", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(definition)!).DynamicInvoke(source, value);
    private static CSharpCompilation RunBindingGenerator(string source, out GeneratorDriverRunResult result,
        string assemblyName)
    {
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Preview));
        var references = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))!
            .Split(Path.PathSeparator)
            .Select(path => MetadataReference.CreateFromFile(path));
        CSharpCompilation input = CSharpCompilation.Create(assemblyName, [tree], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new BindingPropertyGenerator().AsSourceGenerator()], parseOptions: new CSharpParseOptions(LanguageVersion.Preview));
        driver = driver.RunGeneratorsAndUpdateCompilation(input, out var updated, out _);
        result = driver.GetRunResult();
        return (CSharpCompilation)updated;
    }
}
