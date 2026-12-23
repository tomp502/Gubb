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
                    return changes.ToArray();
                }
            }
            """;
        CSharpCompilation output = RunGenerator(source, out GeneratorDriverRunResult result);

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

        Assert.That(changes, Is.EqualTo(new[] { "Value", "Double", "Quad", "ValuePlusOne", "Value", "Double", "Quad", "ValuePlusOne" }));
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
    [TestCase("using Gubb.Notifications; public partial class Bad { [Command] public void Run() { } }", "GUBBNTF011")]
    public void InvalidSourcesReportGeneratorDiagnosticsWithoutEmittingClass(string source, string diagnosticId)
    {
        CSharpCompilation output = RunGenerator(source, out GeneratorDriverRunResult result);

        Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Id), Does.Contain(diagnosticId));
        string[] hints = result.Results.Single().GeneratedSources.Select(item => item.HintName).ToArray();
        Assert.That(hints, Does.Contain("NotifyChangesAttributes.g.cs"));
        Assert.That(hints.Any(name => name.StartsWith("NotifyChanges_", StringComparison.Ordinal)), Is.False);
    }

    private static CSharpCompilation RunGenerator(string source, out GeneratorDriverRunResult result,
        string assemblyName = "GeneratorFixture", IEnumerable<MetadataReference>? additionalReferences = null,
        bool includeBindingGenerator = false)
    {
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Preview));
        IEnumerable<MetadataReference> references = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))!
            .Split(Path.PathSeparator)
            .Select(path => MetadataReference.CreateFromFile(path))
            .Append(MetadataReference.CreateFromFile(typeof(Gubb.Controls.UiBinding).Assembly.Location));
        if (additionalReferences is not null) references = references.Concat(additionalReferences);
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
