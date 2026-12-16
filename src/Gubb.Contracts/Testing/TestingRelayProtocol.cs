namespace Gubb.UiPilot.Protocol;

internal static class TestingRelayProtocol
{
    internal const int Version = 1;
    internal const string CommandLineSwitch = "--linux-relay";
    internal const string WindowMarkerEnvironment = "GUBB_TEST_WINDOW_MARKER";
    internal const string PipePrefix = "gubb-test-";
    internal const int IdleMilliseconds = 60_000;
}

// Each object uses the same bounded length-prefixed framing as the application observation pipe.
internal sealed record TestingRelayLaunch(int Version, string Executable, string WorkingDirectory, string[] Arguments,
    string PipeName, string Session, string Secret, string WindowMarker,
    int ReadyMilliseconds = 20_000, int ActionMilliseconds = 5_000, int CloseMilliseconds = 5_000);

internal enum TestingRelayCommandKind { Observe = 1, Finish = 2, Ping = 3 }
internal sealed record TestingRelayCommand(int Version, TestingRelayCommandKind Kind, TestingRequest? Request = null);

internal enum TestingRelayReplyKind { Ready = 1, Observation = 2, Pong = 3, Terminal = 4 }
internal sealed record TestingRelayReply(int Version, TestingRelayReplyKind Kind, int? LinuxProcessId,
    TestingObservation? Observation = null, TestingRelayTerminal? Terminal = null);

internal enum TestingRelayChildStatus { NotStarted = 1, Exited = 2, Forced = 3, Unknown = 4 }
internal sealed record TestingRelayTerminal(TestingRelayChildStatus ChildStatus, int? LinuxExitCode, string Phase,
    string? Error, IReadOnlyList<string> CleanupErrors, string StandardOutput, string StandardError);
