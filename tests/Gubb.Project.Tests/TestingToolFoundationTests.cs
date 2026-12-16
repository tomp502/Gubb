using System.Reflection;
using System.Runtime.Loader;
using System.Threading.Channels;
using Gubb.Notifications.Generator;
using Gubb.UiPilot;
using Gubb.UiPilot.Protocol;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NUnit.Framework;
using static Gubb.UiPilot.Win32TestDesktop;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class WslgTestRelayTests
{
    [Test]
    public async Task StartObserveAndFinishUseTheLengthPrefixedTestingProtocol()
    {
        using var input = new MemoryStream();
        using var output = new QueuedReadStream();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var relay = new WslgTestRelay(input, output);
        Task pump = relay.PumpAsync(cancellation.Token);
        var launch = new TestingRelayLaunch(TestingRelayProtocol.Version, "/tmp/app", "/tmp", [],
            "gubb-test-pipe", "session", "secret", "0123456789abcdef0123456789abcdef");

        await output.WriteFrameAsync(new TestingRelayReply(TestingRelayProtocol.Version,
            TestingRelayReplyKind.Ready, 73), cancellation.Token);
        await relay.StartAsync(launch, cancellation.Token);

        var observation = new TestingObservation("ok", Detail: "receipt from protocol frame");
        await output.WriteFrameAsync(new TestingRelayReply(TestingRelayProtocol.Version,
            TestingRelayReplyKind.Observation, 73, observation), cancellation.Token);
        TestingObservation received = await relay.ObserveAsync(new TestingRequest("status"), cancellation.Token);
        Assert.That(received.Detail, Is.EqualTo("receipt from protocol frame"));

        await relay.FinishAsync(cancellation.Token);
        var terminal = new TestingRelayTerminal(TestingRelayChildStatus.Exited, 0, "child exit", null, [], "", "");
        await output.WriteFrameAsync(new TestingRelayReply(TestingRelayProtocol.Version,
            TestingRelayReplyKind.Terminal, 73, Terminal: terminal), cancellation.Token);
        await pump;

        Assert.That(relay.LinuxProcessId, Is.EqualTo(73));
        Assert.That(relay.TransportFailure, Is.Null);
        Assert.That(relay.Completed.Result?.Terminal, Is.Not.Null);
        var actualTerminal = relay.Completed.Result!.Terminal!;
        Assert.That(actualTerminal.ChildStatus, Is.EqualTo(terminal.ChildStatus));
        Assert.That(actualTerminal.LinuxExitCode, Is.EqualTo(terminal.LinuxExitCode));
        Assert.That(actualTerminal.Phase, Is.EqualTo(terminal.Phase));
        Assert.That(actualTerminal.CleanupErrors, Is.Empty);

        input.Position = 0;
        var receivedLaunch = await TestingProtocol.ReadAsync<TestingRelayLaunch>(input, cancellation.Token);
        Assert.That(receivedLaunch.Version, Is.EqualTo(launch.Version));
        Assert.That(receivedLaunch.Executable, Is.EqualTo(launch.Executable));
        Assert.That(receivedLaunch.WorkingDirectory, Is.EqualTo(launch.WorkingDirectory));
        Assert.That(receivedLaunch.Arguments, Is.EqualTo(launch.Arguments));
        Assert.That(receivedLaunch.PipeName, Is.EqualTo(launch.PipeName));
        Assert.That(receivedLaunch.Session, Is.EqualTo(launch.Session));
        Assert.That(receivedLaunch.Secret, Is.EqualTo(launch.Secret));
        Assert.That(receivedLaunch.WindowMarker, Is.EqualTo(launch.WindowMarker));
        Assert.That(await TestingProtocol.ReadAsync<TestingRelayCommand>(input, cancellation.Token),
            Is.EqualTo(new TestingRelayCommand(TestingRelayProtocol.Version, TestingRelayCommandKind.Observe, new TestingRequest("status"))));
        Assert.That(await TestingProtocol.ReadAsync<TestingRelayCommand>(input, cancellation.Token),
            Is.EqualTo(new TestingRelayCommand(TestingRelayProtocol.Version, TestingRelayCommandKind.Finish)));
        Assert.That(input.Position, Is.EqualTo(input.Length));
    }

    [Test]
    public async Task QueuedHeartbeatTimeoutStartsAfterItsExchangeIsAdmitted()
    {
        using var input = new MemoryStream();
        using var output = new QueuedReadStream();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var relay = new WslgTestRelay(input, output);
        Task pump = relay.PumpAsync(cancellation.Token);
        var launch = new TestingRelayLaunch(TestingRelayProtocol.Version, "/tmp/app", "/tmp", [],
            "gubb-test-pipe", "session", "secret", "0123456789abcdef0123456789abcdef");

        await output.WriteFrameAsync(new TestingRelayReply(TestingRelayProtocol.Version,
            TestingRelayReplyKind.Ready, 73), cancellation.Token);
        await relay.StartAsync(launch, cancellation.Token);

        long beforeFirstExchange = input.Length;
        Task<TestingObservation> first = relay.ObserveAsync(new TestingRequest("first"), cancellation.Token);
        Assert.That(input.Length, Is.GreaterThan(beforeFirstExchange), "The first exchange should own the gate and send its frame.");
        long firstFrameLength = input.Length;
        Assert.That(first.IsCompleted, Is.False, "The first exchange remains in flight until its observation arrives.");

        TimeSpan heartbeatTimeout = TimeSpan.FromMilliseconds(500);
        MethodInfo exchange = typeof(WslgTestRelay).GetMethod("ExchangeAsync", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("The existing exchange method is unavailable.");
        var second = (Task<TestingRelayReply>)exchange.Invoke(relay,
            [TestingRelayCommandKind.Ping, TestingRelayReplyKind.Pong, null, cancellation.Token, heartbeatTimeout])!;

        await Task.Delay(heartbeatTimeout + heartbeatTimeout, cancellation.Token);
        Assert.That(second.IsCompleted, Is.False, "A queued heartbeat must not consume its timeout before admission.");
        Assert.That(input.Length, Is.EqualTo(firstFrameLength), "The second frame must wait behind the in-flight exchange.");

        await output.WriteFrameAsync(new TestingRelayReply(TestingRelayProtocol.Version,
            TestingRelayReplyKind.Observation, 73, new TestingObservation("ok")), cancellation.Token);
        Assert.That((await first.WaitAsync(TimeSpan.FromSeconds(2))).Status, Is.EqualTo("ok"));

        Assert.That(SpinWait.SpinUntil(() => input.Length > firstFrameLength, TimeSpan.FromSeconds(2)), Is.True,
            "The queued heartbeat should send after the first exchange releases the gate.");
        Assert.That(second.IsCompleted, Is.False, "The admitted heartbeat should wait for its Pong within its own timeout.");
        await output.WriteFrameAsync(new TestingRelayReply(TestingRelayProtocol.Version,
            TestingRelayReplyKind.Pong, 73), cancellation.Token);
        Assert.That((await second.WaitAsync(TimeSpan.FromSeconds(2))).Kind, Is.EqualTo(TestingRelayReplyKind.Pong));

        await relay.FinishAsync(cancellation.Token);
        var terminal = new TestingRelayTerminal(TestingRelayChildStatus.Exited, 0, "child exit", null, [], "", "");
        await output.WriteFrameAsync(new TestingRelayReply(TestingRelayProtocol.Version,
            TestingRelayReplyKind.Terminal, 73, Terminal: terminal), cancellation.Token);
        await pump;

        Assert.That(relay.TransportFailure, Is.Null);
        input.Position = 0;
        _ = await TestingProtocol.ReadAsync<TestingRelayLaunch>(input, cancellation.Token);
        Assert.That(await TestingProtocol.ReadAsync<TestingRelayCommand>(input, cancellation.Token),
            Is.EqualTo(new TestingRelayCommand(TestingRelayProtocol.Version, TestingRelayCommandKind.Observe,
                new TestingRequest("first"))));
        Assert.That(await TestingProtocol.ReadAsync<TestingRelayCommand>(input, cancellation.Token),
            Is.EqualTo(new TestingRelayCommand(TestingRelayProtocol.Version, TestingRelayCommandKind.Ping)));
        Assert.That(await TestingProtocol.ReadAsync<TestingRelayCommand>(input, cancellation.Token),
            Is.EqualTo(new TestingRelayCommand(TestingRelayProtocol.Version, TestingRelayCommandKind.Finish)));
        Assert.That(input.Position, Is.EqualTo(input.Length));
    }

    [Test]
    public async Task AdmittedHeartbeatTimesOutWithoutPongAndClosesFurtherExchanges()
    {
        using var input = new MemoryStream();
        using var output = new QueuedReadStream();
        using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var relay = new WslgTestRelay(input, output);
        Task pump = relay.PumpAsync(lifetime.Token);
        var launch = new TestingRelayLaunch(TestingRelayProtocol.Version, "/tmp/app", "/tmp", [],
            "gubb-test-pipe", "session", "secret", "0123456789abcdef0123456789abcdef");

        await output.WriteFrameAsync(new TestingRelayReply(TestingRelayProtocol.Version,
            TestingRelayReplyKind.Ready, 73), lifetime.Token);
        await relay.StartAsync(launch, lifetime.Token);

        MethodInfo exchange = typeof(WslgTestRelay).GetMethod("ExchangeAsync", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("The existing exchange method is unavailable.");
        TimeSpan heartbeatTimeout = TimeSpan.FromMilliseconds(250);
        long beforeHeartbeat = input.Length;
        var heartbeat = (Task<TestingRelayReply>)exchange.Invoke(relay,
            [TestingRelayCommandKind.Ping, TestingRelayReplyKind.Pong, null, lifetime.Token, heartbeatTimeout])!;
        Assert.That(SpinWait.SpinUntil(() => input.Length > beforeHeartbeat, TimeSpan.FromSeconds(2)), Is.True,
            "The heartbeat timeout must begin only after its Ping frame is admitted.");
        long heartbeatFrameLength = input.Length;

        OperationCanceledException? timeout = await Assert.CatchAsync<OperationCanceledException>(async () => await heartbeat);
        Assert.That(timeout, Is.Not.Null);
        Assert.That(lifetime.IsCancellationRequested, Is.False,
            "The exchange timeout must be distinct from the caller's still-live lifetime token.");
        Assert.That(input.Length, Is.EqualTo(heartbeatFrameLength), "A timed-out exchange must not write another frame.");

        var refused = (Task<TestingRelayReply>)exchange.Invoke(relay,
            [TestingRelayCommandKind.Observe, TestingRelayReplyKind.Observation, new TestingRequest("after-timeout"),
                lifetime.Token, null])!;
        InvalidOperationException? closed = await Assert.ThrowsAsync<InvalidOperationException>(async () => await refused);
        Assert.That(closed, Is.Not.Null);
        Assert.That(closed!.Message, Is.EqualTo("The previous WSL relay exchange did not complete."));
        Assert.That(input.Length, Is.EqualTo(heartbeatFrameLength), "The closed-exchange latch must refuse before writing.");

        await relay.FinishAsync(lifetime.Token);
        var terminal = new TestingRelayTerminal(TestingRelayChildStatus.Exited, 0, "child exit", null, [], "", "");
        await output.WriteFrameAsync(new TestingRelayReply(TestingRelayProtocol.Version,
            TestingRelayReplyKind.Terminal, 73, Terminal: terminal), lifetime.Token);
        await pump;

        Assert.That(relay.TransportFailure, Is.Null);
        input.Position = 0;
        _ = await TestingProtocol.ReadAsync<TestingRelayLaunch>(input, lifetime.Token);
        Assert.That(await TestingProtocol.ReadAsync<TestingRelayCommand>(input, lifetime.Token),
            Is.EqualTo(new TestingRelayCommand(TestingRelayProtocol.Version, TestingRelayCommandKind.Ping)));
        Assert.That(await TestingProtocol.ReadAsync<TestingRelayCommand>(input, lifetime.Token),
            Is.EqualTo(new TestingRelayCommand(TestingRelayProtocol.Version, TestingRelayCommandKind.Finish)));
        Assert.That(input.Position, Is.EqualTo(input.Length));
    }

    [Test]
    public async Task PumpRejectsAReplyWithAnUnexpectedProtocolVersion()
    {
        using var input = new MemoryStream();
        using var output = new QueuedReadStream();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var relay = new WslgTestRelay(input, output);
        Task pump = relay.PumpAsync(cancellation.Token);

        await output.WriteFrameAsync(new TestingRelayReply(TestingRelayProtocol.Version + 1,
            TestingRelayReplyKind.Ready, 73), cancellation.Token);
        await pump;

        Assert.That(relay.Completed.Result, Is.Null);
        Assert.That(relay.TransportFailure, Is.TypeOf<InvalidDataException>());
    }

    private sealed class QueuedReadStream : Stream
    {
        private readonly Channel<byte[]> _frames = Channel.CreateUnbounded<byte[]>();
        private byte[]? _current;
        private int _offset;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public async Task WriteFrameAsync<T>(T frame, CancellationToken token)
        {
            using var bytes = new MemoryStream();
            await TestingProtocol.WriteAsync(bytes, frame, token);
            _frames.Writer.TryWrite(bytes.ToArray());
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            while (_current is null || _offset == _current.Length)
            {
                if (!await _frames.Reader.WaitToReadAsync(cancellationToken)) return 0;
                if (!_frames.Reader.TryRead(out _current)) continue;
                _offset = 0;
            }

            int count = Math.Min(buffer.Length, _current.Length - _offset);
            _current.AsMemory(_offset, count).CopyTo(buffer);
            _offset += count;
            if (_offset == _current.Length) _current = null;
            return count;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _frames.Writer.TryComplete();
            base.Dispose(disposing);
        }
    }
}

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
public sealed class WslgProjectionTests
{
    private const string Marker = "0123456789abcdef0123456789abcdef";

    [TestCase("")]
    [TestCase("0123456789abcdef0123456789ABCDEf")]
    [TestCase("0123456789abcdef0123456789abcde!")]
    public void RejectsInvalidMarkersBeforeAnyWindowsProbe(string marker)
    {
        Assert.Throws<ArgumentException>(() => WslgProjection.FindVisible(marker, "Ubuntu-24.04"));
    }

    [Test]
    public void ProjectionTitleSelectionAcceptsOnlyOneExactBareOrDistributionCaption()
    {
        string bare = Marker;
        string projected = Marker + " (Ubuntu-24.04)";
        string[] accepted = [bare, projected];

        Assert.That(Win32TestDesktop.SelectUniqueExactWindowTitle([projected], accepted), Is.EqualTo(projected));
        Assert.That(Win32TestDesktop.SelectUniqueExactWindowTitle([bare], accepted), Is.EqualTo(bare));
        Assert.That(Win32TestDesktop.SelectUniqueExactWindowTitle([Marker + "x", Marker + " (Ubuntu-24.04)x"], accepted), Is.Null);
        Assert.Throws<InvalidOperationException>(() => Win32TestDesktop.SelectUniqueExactWindowTitle([bare, projected], accepted));
        Assert.Throws<InvalidOperationException>(() => Win32TestDesktop.SelectUniqueExactWindowTitle([projected, projected], accepted));
    }

    [Test]
    public void CalibrationRejectsAMismatchedWaylandIdentityBeforeCallingPlatformOrObservationSeams()
    {
        var geometry = new TestingWaylandGeometry(1, 400, 300, 2, 10, 20, 200, 100, 180, 80, 5, 10);
        var wayland = new TestingWaylandObservation(Marker, Marker + "x", 0, 42, geometry, false, false, 0, null);
        var window = new TestingWindow("window", 0, "WSLg", "Vulkan", "Gubb", Marker, 2,
            15, 30, 180, 80, 800, 600, 4, false);
        var ready = new TestingObservation("ok", window) { Wayland = wayland };
        var native = new WindowClient((nint)12, 34, 56, 96, new PixelPoint(100, 200), 800, 600);
        bool called = false;

        Assert.ThrowsAsync<InvalidOperationException>(async () => await WslgProjection.CalibrateAsync(Marker, "Ubuntu-24.04", native, ready,
            (_, _) => { called = true; return Task.FromResult(ready); }, (_, _, _) => called = true, CancellationToken.None));
        Assert.That(called, Is.False);
    }

    [Test]
    public void CalibrationRejectsNotReadyObservationBeforeCallingNativeProbeOrCallbacks()
    {
        var native = new WindowClient((nint)12, 34, 56, 96, new PixelPoint(100, 200), 800, 600);
        var notReady = new TestingObservation("not-ready");
        bool called = false;

        Assert.ThrowsAsync<InvalidOperationException>(async () => await WslgProjection.CalibrateAsync(Marker, "Ubuntu-24.04", native, notReady,
            (_, _) => { called = true; return Task.FromResult(notReady); }, (_, _, _) => called = true, CancellationToken.None));
        Assert.That(called, Is.False);
    }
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

    [TestCase("using Gubb.Notifications; [NotifyChanges] public class NotPartial { [Notify] public partial int Value { get; set; } }", "GUBBNTF001")]
    [TestCase("using Gubb.Notifications; [NotifyChanges] public partial class MissingRoot { [DependsOn(\"Missing\")] public int Computed => 1; }", "GUBBNTF006")]
    [TestCase("using Gubb.Notifications; public partial class MissingMarker { [Notify] public partial int Value { get; set; } }", "GUBBNTF004")]
    public void InvalidSourcesReportGeneratorDiagnosticsWithoutEmittingClass(string source, string diagnosticId)
    {
        CSharpCompilation output = RunGenerator(source, out GeneratorDriverRunResult result);

        Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Id), Does.Contain(diagnosticId));
        string[] hints = result.Results.Single().GeneratedSources.Select(item => item.HintName).ToArray();
        Assert.That(hints, Does.Contain("NotifyChangesAttributes.g.cs"));
        Assert.That(hints.Any(name => name.StartsWith("NotifyChanges_", StringComparison.Ordinal)), Is.False);
    }

    private static CSharpCompilation RunGenerator(string source, out GeneratorDriverRunResult result)
    {
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Preview));
        var references = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))!
            .Split(Path.PathSeparator)
            .Select(path => MetadataReference.CreateFromFile(path));
        CSharpCompilation input = CSharpCompilation.Create("GeneratorFixture", [tree], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var parseOptions = new CSharpParseOptions(LanguageVersion.Preview);
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new NotifyChangesGenerator().AsSourceGenerator()], parseOptions: parseOptions);
        driver = driver.RunGeneratorsAndUpdateCompilation(input, out var updated, out _);
        result = driver.GetRunResult();
        return (CSharpCompilation)updated;
    }
}
