using System.Reflection;
using System.Runtime.Loader;
using Gubb.Notifications.Generator;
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
        string assemblyName = "GeneratorFixture")
    {
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Preview));
        var references = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))!
            .Split(Path.PathSeparator)
            .Select(path => MetadataReference.CreateFromFile(path));
        CSharpCompilation input = CSharpCompilation.Create(assemblyName, [tree], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var parseOptions = new CSharpParseOptions(LanguageVersion.Preview);
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new NotifyChangesGenerator().AsSourceGenerator()], parseOptions: parseOptions);
        driver = driver.RunGeneratorsAndUpdateCompilation(input, out var updated, out _);
        result = driver.GetRunResult();
        return (CSharpCompilation)updated;
    }
}
