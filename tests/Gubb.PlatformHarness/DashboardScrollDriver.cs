using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Collections.Concurrent;
using System.Threading.Channels;

internal static class DashboardScrollDriver
{
    private const uint MouseEventWheel = 0x0800;
    private const uint InputMouse = 0;
    private const int WheelDelta = 120;
    private const int PointerTolerancePixels = 2;
    private const int EventsPerDirection = 12;
    private const int ScheduledEventCount = 501;
    private const int ExcessiveSlipMilliseconds = 100;
    private static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan RunTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan TraceTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ExitTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan ForegroundTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan PointerSettleDelay = TimeSpan.FromSeconds(3);
    private static readonly Regex StartLine = new(
        "^Scripted benchmark start (?<runId>\\S+) (?<timestamp>[0-9]+)$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    internal static async Task<int> RunAsync(string executableArgument, string outputDirectoryArgument)
    {
        string executable = Path.GetFullPath(executableArgument);
        string outputDirectory = Path.GetFullPath(outputDirectoryArgument);
        if (Directory.Exists(outputDirectory) && Directory.EnumerateFileSystemEntries(outputDirectory).Any())
        {
            Console.Error.WriteLine($"Output directory must be empty; refusing to overwrite existing files: {outputDirectory}");
            return 2;
        }
        Directory.CreateDirectory(outputDirectory);
        string stdoutPath = Path.Combine(outputDirectory, "stdout.txt");
        string stderrPath = Path.Combine(outputDirectory, "stderr.txt");
        string errorsPath = Path.Combine(outputDirectory, "errors.txt");
        string eventsPath = Path.Combine(outputDirectory, "wheel-events.csv");
        string receiptPath = Path.Combine(outputDirectory, "receipt.txt");
        foreach (string path in new[] { stdoutPath, stderrPath, errorsPath, eventsPath, receiptPath })
            if (!File.Exists(path)) await File.WriteAllTextAsync(path, string.Empty, new UTF8Encoding(false));
        var receipt = new StringBuilder();
        var errors = new StringBuilder();
        int attempted = 0;
        int inserted = 0;
        double maximumSlipMs = 0;
        string stopReason = "not started";
        string runId = "unavailable";
        string childTitle = "unavailable";
        long startTimestamp = 0;
        int? childExitCode = null;
        int? childProcessId = null;
        string observedWheelCount = "unavailable";
        string observedCap = "unavailable";
        Point? wheelPoint = null;
        Process? process = null;
        Task? stdoutDrain = null;
        Task? stderrDrain = null;
        StreamWriter? stdoutWriter = null;
        StreamWriter? stderrWriter = null;
        StreamWriter? eventWriter = null;
        bool startReceived = false;

        try
        {
            if (!OperatingSystem.IsWindows())
                throw new PlatformNotSupportedException("Dashboard scroll driving requires Win32.");
            if (!File.Exists(executable))
                throw new FileNotFoundException("Dashboard executable not found.", executable);

            StreamWriter stdout = stdoutWriter = new StreamWriter(stdoutPath, append: false, new UTF8Encoding(false)) { AutoFlush = true };
            StreamWriter stderr = stderrWriter = new StreamWriter(stderrPath, append: false, new UTF8Encoding(false)) { AutoFlush = true };
            eventWriter = new StreamWriter(eventsPath, append: false, new UTF8Encoding(false)) { AutoFlush = true };
            await eventWriter.WriteLineAsync("index,direction,delta,due_timestamp,attempt_timestamp,slip_ms,inserted");

            process = new Process
            {
                StartInfo = new ProcessStartInfo(executable)
                {
                    UseShellExecute = false,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    WorkingDirectory = Path.GetDirectoryName(executable)!
                }
            };
            process.StartInfo.Environment["GUBB_BENCHMARK_SCRIPTED"] = "1";
            process.StartInfo.Environment["GUBB_BENCHMARK_TRACE"] = "1";

            var outputLines = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
            var completedRunIds = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
            if (!process.Start())
                throw new InvalidOperationException("Failed to start the dashboard executable.");
            childProcessId = process.Id;

            stdoutDrain = DrainAsync(process.StandardOutput, stdout, outputLines.Writer, publishLines: true, observeLine: line =>
            {
                if (TryParseTraceCompletionHeader(line, out string observedRunId))
                    completedRunIds.TryAdd(observedRunId, 0);
            });
            stderrDrain = DrainAsync(process.StandardError, stderr, null, publishLines: false);

            string ready = await ReadLineOrExitAsync(outputLines.Reader, process, ReadyTimeout, "Scripted benchmark ready");
            if (ready != "Scripted benchmark ready")
                throw new InvalidOperationException($"Unexpected readiness line: {ready}");

            nint window = await WaitForMainWindowAsync(process, TimeSpan.FromSeconds(10), title => childTitle = title);
            if (GetForegroundWindow() != window)
            {
                SetForegroundWindow(window);
                if (GetForegroundWindow() != window)
                {
                    Console.WriteLine($"Activate the dashboard child window '{childTitle}' to continue.");
                    await WaitForForegroundWindowAsync(window, (uint)process.Id, process, ForegroundTimeout, childTitle);
                }
            }

            await Task.Delay(PointerSettleDelay);
            string? foregroundFailure = GetForegroundFailure(window, (uint)process.Id);
            if (foregroundFailure is not null)
                throw new InvalidOperationException(foregroundFailure);

            if (!GetClientRect(window, out Rect client) || client.Right <= client.Left || client.Bottom <= client.Top)
                throw new InvalidOperationException("Could not read the dashboard client area.");
            var target = new Point
            {
                X = client.Left + (client.Right - client.Left) / 4,
                Y = client.Top + (client.Bottom - client.Top) / 2
            };
            if (!ClientToScreen(window, ref target))
                throw new InvalidOperationException("ClientToScreen failed for the table wheel point.");
            wheelPoint = target;
            if (!SetCursorPos(target.X, target.Y))
                throw new InvalidOperationException("SetCursorPos failed while placing the pointer over the dashboard table.");
            string? targetFailure = GetWheelTargetFailure(window, (uint)process.Id, target, requireForeground: true);
            if (targetFailure is not null)
                throw new InvalidOperationException(targetFailure);

            await process.StandardInput.WriteLineAsync("start");
            await process.StandardInput.FlushAsync();
            string startLine = await ReadLineOrExitAsync(outputLines.Reader, process, ReadyTimeout,
                "Scripted benchmark start <runId> <stopwatchTimestamp>");
            Match match = StartLine.Match(startLine);
            if (!match.Success)
                throw new InvalidOperationException($"Unexpected start line: {startLine}");
            runId = match.Groups["runId"].Value;
            if (!long.TryParse(match.Groups["timestamp"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out startTimestamp))
                throw new InvalidOperationException($"Invalid stopwatch timestamp in start line: {startLine}");
            startReceived = true;

            stopReason = await InjectWheelSequenceAsync(window, (uint)process.Id, target, startTimestamp,
                eventWriter!, () => process.HasExited, () => completedRunIds.ContainsKey(runId),
                n => attempted = n, n => inserted = n,
                value => maximumSlipMs = Math.Max(maximumSlipMs, value));

            if (stopReason is not ("all scheduled wheel events inserted" or "run ended before the next wheel event"))
                throw new InvalidOperationException($"Wheel capture invalidated: {stopReason}");

            string completionHeader = $"Work trace · run {runId}";
            await ReadLineOrExitAsync(outputLines.Reader, process, RunTimeout, completionHeader,
                line => IsTraceCompletionHeader(line, runId));
            if (stopReason is "all scheduled wheel events inserted" or "run ended before the next wheel event")
                stopReason = "run ended";
            (observedWheelCount, observedCap) = await ReadTraceSummaryAsync(outputLines.Reader);

            if (process.HasExited)
                childExitCode = process.ExitCode;
            else
            {
                PostMessageW(window, 0x0010, 0, 0);
                await WaitForOwnedChildExitAsync(process, ExitTimeout);
                if (process.HasExited) childExitCode = process.ExitCode;
            }

            if (!process.HasExited)
            {
                process.Kill();
                await process.WaitForExitAsync();
                childExitCode = process.ExitCode;
                if (stopReason == "run ended") stopReason = "run ended; child required termination after close request";
            }

            await Task.WhenAll(stdoutDrain, stderrDrain);
            receipt.AppendLine("Dashboard scripted wheel receipt");
            receipt.AppendLine($"Executable: {executable}");
            receipt.AppendLine($"Child PID: {process.Id}");
            receipt.AppendLine($"Window title: {childTitle}");
            receipt.AppendLine($"Wheel point (screen): {target.X},{target.Y}");
            receipt.AppendLine($"Run ID: {runId}");
            receipt.AppendLine($"Start stopwatch timestamp: {startTimestamp}");
            receipt.AppendLine($"Wheel events attempted: {attempted}");
            receipt.AppendLine($"Wheel events inserted: {inserted}");
            receipt.AppendLine($"Maximum timing slip (ms): {maximumSlipMs.ToString("F3", CultureInfo.InvariantCulture)}");
            receipt.AppendLine($"Observed wheel count from trace phases: {observedWheelCount}");
            receipt.AppendLine($"Application cap: {observedCap}");
            receipt.AppendLine($"Stop reason: {stopReason}");
            receipt.AppendLine($"Child exit code: {childExitCode?.ToString(CultureInfo.InvariantCulture) ?? "still running"}");
            receipt.AppendLine("Captured output: stdout.txt, stderr.txt");
            receipt.AppendLine("Event log: wheel-events.csv");
            receipt.AppendLine("Errors: errors.txt");
            await File.WriteAllTextAsync(receiptPath, receipt.ToString(), new UTF8Encoding(false));
            return childExitCode is 0 or null ? 0 : 1;
        }
        catch (Exception exception)
        {
            stopReason = $"harness failure ({exception.GetType().Name}): {exception.Message}";
            errors.AppendLine(exception.ToString());
            if (process is { HasExited: true }) childExitCode = process.ExitCode;
            if (process is { HasExited: false })
            {
                try
                {
                    process.Kill();
                    await process.WaitForExitAsync();
                    childExitCode = process.ExitCode;
                }
                catch (Exception cleanupException)
                {
                    errors.AppendLine("Child cleanup failed:");
                    errors.AppendLine(cleanupException.ToString());
                }
            }

            if (stdoutDrain is not null && stderrDrain is not null)
            {
                try { await Task.WhenAll(stdoutDrain, stderrDrain); }
                catch (Exception drainException) { errors.AppendLine(drainException.ToString()); }
            }
        }
        finally
        {
            stdoutWriter?.Dispose();
            stderrWriter?.Dispose();
            eventWriter?.Dispose();
            if (process is not null) process.Dispose();
            await File.WriteAllTextAsync(errorsPath, errors.ToString(), new UTF8Encoding(false));
        }

        receipt.AppendLine("Dashboard scripted wheel receipt");
        receipt.AppendLine($"Executable: {executable}");
        receipt.AppendLine($"Child PID: {childProcessId?.ToString(CultureInfo.InvariantCulture) ?? "not started"}");
        receipt.AppendLine($"Window title: {childTitle}");
        if (wheelPoint is { } point) receipt.AppendLine($"Wheel point (screen): {point.X},{point.Y}");
        receipt.AppendLine($"Run ID: {runId}");
        receipt.AppendLine($"Start received: {startReceived}");
        receipt.AppendLine($"Start stopwatch timestamp: {startTimestamp}");
        receipt.AppendLine($"Wheel events attempted: {attempted}");
        receipt.AppendLine($"Wheel events inserted: {inserted}");
        receipt.AppendLine($"Maximum timing slip (ms): {maximumSlipMs.ToString("F3", CultureInfo.InvariantCulture)}");
        receipt.AppendLine($"Observed wheel count from trace phases: {observedWheelCount}");
        receipt.AppendLine($"Application cap: {observedCap}");
        receipt.AppendLine($"Stop reason: {stopReason}");
        receipt.AppendLine($"Child exit code: {childExitCode?.ToString(CultureInfo.InvariantCulture) ?? "unavailable"}");
        receipt.AppendLine("Captured output: stdout.txt, stderr.txt");
        receipt.AppendLine("Event log: wheel-events.csv");
        receipt.AppendLine("Errors: errors.txt");
        await File.WriteAllTextAsync(receiptPath, receipt.ToString(), new UTF8Encoding(false));
        return 1;
    }

    private static async Task<string> InjectWheelSequenceAsync(nint window, uint processId, Point target, long startTimestamp,
        StreamWriter eventLog, Func<bool> childExited, Func<bool> runEnded,
        Action<int> attemptedChanged, Action<int> insertedChanged,
        Action<double> slipChanged)
    {
        int attempted = 0;
        int inserted = 0;
        int index = 0;
        long largestSlip = 0;
        for (int eventIndex = 0; eventIndex < ScheduledEventCount; eventIndex++)
        {
            bool down = (eventIndex / EventsPerDirection) % 2 == 0;
            int delta = down ? -WheelDelta : WheelDelta;
            long offsetTicks = MillisecondsToStopwatchTicks(3000 + eventIndex * 40);
            long due = checked(startTimestamp + offsetTicks);
            string? interrupted = await WaitUntilAsync(due, childExited, runEnded,
                () => GetWheelTargetFailure(window, processId, target, requireForeground: true));
            if (interrupted is not null) return interrupted;
            long now = Stopwatch.GetTimestamp();
            long slipTicks = Math.Max(0, now - due);
            double slipMs = slipTicks * 1000d / Stopwatch.Frequency;
            largestSlip = Math.Max(largestSlip, slipTicks);
            slipChanged(largestSlip * 1000d / Stopwatch.Frequency);
            attempted++;
            attemptedChanged(attempted);

            if (childExited())
            {
                await WriteEventAsync(eventLog, ++index, delta, due, now, slipMs, false);
                return "child exited during wheel schedule";
            }
            if (runEnded())
            {
                await WriteEventAsync(eventLog, ++index, delta, due, now, slipMs, false);
                return "run ended before the next wheel event";
            }
            if (slipMs > ExcessiveSlipMilliseconds)
            {
                await WriteEventAsync(eventLog, ++index, delta, due, now, slipMs, false);
                return $"timing slip exceeded {ExcessiveSlipMilliseconds} ms";
            }
            string? safetyFailure = GetWheelTargetFailure(window, processId, target, requireForeground: true);
            if (safetyFailure is not null)
            {
                await WriteEventAsync(eventLog, ++index, delta, due, now, slipMs, false);
                return safetyFailure;
            }

            var input = new Input
            {
                Type = InputMouse,
                Union = new InputUnion
                {
                    Mouse = new MouseInput { MouseData = unchecked((uint)delta), Flags = MouseEventWheel }
                }
            };
            uint count = SendInput(1, [input], Marshal.SizeOf<Input>());
            bool wasInserted = count == 1;
            await WriteEventAsync(eventLog, ++index, delta, due, now, slipMs, wasInserted);
            if (!wasInserted)
                return $"SendInput inserted 0 of 1 wheel events (Win32 error {Marshal.GetLastPInvokeError()})";
            inserted++;
            insertedChanged(inserted);
        }

        return "all scheduled wheel events inserted";
    }

    private static async Task WriteEventAsync(StreamWriter writer, int index, int delta, long due, long attempted,
        double slipMs, bool inserted)
    {
        string direction = delta < 0 ? "down" : "up";
        await writer.WriteLineAsync(string.Create(CultureInfo.InvariantCulture,
            $"{index},{direction},{delta},{due},{attempted},{slipMs:F3},{inserted}"));
    }

    private static async Task<string?> WaitUntilAsync(long dueTimestamp, Func<bool> childExited, Func<bool> runEnded,
        Func<string?> targetFailure)
    {
        while (true)
        {
            if (childExited()) return "child exited during wheel schedule";
            if (runEnded()) return "run ended before the next wheel event";
            string? failure = targetFailure();
            if (failure is not null) return failure;
            long remaining = dueTimestamp - Stopwatch.GetTimestamp();
            if (remaining <= 0) return null;
            double milliseconds = remaining * 1000d / Stopwatch.Frequency;
            if (milliseconds > 2)
                await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(10, Math.Max(1, milliseconds - 1))));
            else
                Thread.SpinWait(32);
        }
    }

    private static long MillisecondsToStopwatchTicks(int milliseconds) =>
        checked((long)Math.Round(milliseconds * (double)Stopwatch.Frequency / 1000d, MidpointRounding.AwayFromZero));

    private static string? GetWheelTargetFailure(nint mainWindow, uint processId, Point target, bool requireForeground)
    {
        if (requireForeground)
        {
            string? foregroundFailure = GetForegroundFailure(mainWindow, processId);
            if (foregroundFailure is not null) return foregroundFailure;
        }
        if (!GetCursorPos(out Point cursor))
            return $"Cursor position read failed (Win32 error {Marshal.GetLastPInvokeError()}); expected {FormatPoint(target)}.";
        if (Math.Abs((long)cursor.X - target.X) > PointerTolerancePixels
            || Math.Abs((long)cursor.Y - target.Y) > PointerTolerancePixels)
            return $"Cursor position mismatch: expected {FormatPoint(target)} within {PointerTolerancePixels} screen pixels per axis, actual {FormatPoint(cursor)}.";
        nint hit = WindowFromPoint(cursor);
        if (hit == 0)
            return $"Window at cursor position {FormatPoint(cursor)} is missing (WindowFromPoint returned 0).";
        GetWindowThreadProcessId(hit, out uint hitProcessId);
        if (hitProcessId != processId)
            return $"Window at cursor position {FormatPoint(cursor)} has owning PID {hitProcessId}; expected {processId} (HWND {FormatWindow(hit)}).";
        return null;
    }

    private static string? GetForegroundFailure(nint expectedWindow, uint expectedProcessId)
    {
        nint foreground = GetForegroundWindow();
        if (foreground != expectedWindow)
            return $"Foreground HWND mismatch: expected {FormatWindow(expectedWindow)}, actual {FormatWindow(foreground)}.";
        GetWindowThreadProcessId(foreground, out uint foregroundProcessId);
        if (foregroundProcessId != expectedProcessId)
            return $"Foreground HWND {FormatWindow(foreground)} has owning PID {foregroundProcessId}; expected {expectedProcessId}.";
        return null;
    }

    private static string FormatWindow(nint window) => $"0x{unchecked((nuint)window):X}";

    private static string FormatPoint(Point point) => $"({point.X},{point.Y})";

    private static async Task<nint> WaitForMainWindowAsync(Process process, TimeSpan timeout, Action<string> titleFound)
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < timeout)
        {
            nint found = 0;
            string titleFoundValue = string.Empty;
            bool ambiguous = false;
            EnumWindows((window, _) =>
            {
                if (!IsWindowVisible(window)) return true;
                GetWindowThreadProcessId(window, out uint ownerPid);
                if (ownerPid != (uint)process.Id) return true;
                var title = new StringBuilder(512);
                GetWindowTextW(window, title, title.Capacity);
                string value = title.ToString();
                const string prefix = "Live dashboard · ";
                if (!value.StartsWith(prefix, StringComparison.Ordinal) || value.Length == prefix.Length) return true;
                if (found != 0)
                {
                    ambiguous = true;
                    return false;
                }
                found = window;
                titleFoundValue = value;
                return true;
            }, 0);
            if (ambiguous)
                throw new InvalidOperationException("More than one visible child window matched the dashboard main-title prefix.");
            if (found != 0)
            {
                titleFound(titleFoundValue);
                return found;
            }
            if (process.HasExited)
                throw new InvalidOperationException($"Dashboard exited before its main window appeared (code {process.ExitCode}).");
            await Task.Delay(50);
        }

        throw new TimeoutException("No visible dashboard window with the expected title appeared within 10 seconds.");
    }

    private static async Task WaitForForegroundWindowAsync(nint window, uint processId, Process process,
        TimeSpan timeout, string title)
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < timeout)
        {
            if (process.HasExited)
                throw new InvalidOperationException($"Dashboard exited while waiting for foreground activation (code {process.ExitCode}).");
            if (GetForegroundWindow() == window)
            {
                GetWindowThreadProcessId(window, out uint foregroundProcessId);
                if (foregroundProcessId == processId) return;
            }
            await Task.Delay(50);
        }

        throw new TimeoutException($"The dashboard child window '{title}' did not become foreground within {timeout.TotalSeconds:F0} seconds.");
    }

    private static bool TryParseTraceCompletionHeader(string line, out string runId)
    {
        const string prefix = "Work trace ";
        const string runMarker = " run ";
        runId = string.Empty;
        if (!line.StartsWith(prefix, StringComparison.Ordinal))
            return false;

        int runMarkerIndex = line.IndexOf(runMarker, prefix.Length, StringComparison.Ordinal);
        int separatorLength = runMarkerIndex - prefix.Length;
        if (separatorLength is < 1 or > 4 || runMarkerIndex + runMarker.Length >= line.Length)
            return false;

        runId = line[(runMarkerIndex + runMarker.Length)..];
        return runId.Length > 0 && !runId.Any(char.IsWhiteSpace);
    }

    private static bool IsTraceCompletionHeader(string line, string expectedRunId) =>
        TryParseTraceCompletionHeader(line, out string runId)
        && string.Equals(runId, expectedRunId, StringComparison.Ordinal);

    private static async Task<string> ReadLineOrExitAsync(ChannelReader<string> reader, Process process, TimeSpan timeout,
        string expected, Func<string, bool>? matchesExpected = null)
    {
        using var cancellation = new CancellationTokenSource(timeout);
        while (true)
        {
            if (process.HasExited)
                throw new InvalidOperationException($"Dashboard exited before emitting {expected} (code {process.ExitCode}).");
            string? line;
            try { line = await reader.ReadAsync(cancellation.Token); }
            catch (OperationCanceledException) { throw new TimeoutException($"Timed out waiting for {expected}."); }
            if (line is null)
                throw new EndOfStreamException($"Dashboard stdout ended while waiting for {expected}.");
            if (line == expected || matchesExpected?.Invoke(line) == true || (expected.StartsWith("Scripted benchmark start", StringComparison.Ordinal)
                && StartLine.IsMatch(line)))
                return line;
        }
    }

    private static async Task<(string WheelCount, string Cap)> ReadTraceSummaryAsync(ChannelReader<string> reader)
    {
        using var cancellation = new CancellationTokenSource(TraceTimeout);
        bool inPhases = false;
        int count = 0;
        bool foundWheelPhase = false;
        string cap = "unavailable";
        while (true)
        {
            string line;
            try { line = await reader.ReadAsync(cancellation.Token); }
            catch (OperationCanceledException) { return (foundWheelPhase ? count.ToString(CultureInfo.InvariantCulture) : "unavailable", cap); }
            if (line.StartsWith("Cap:", StringComparison.Ordinal))
                cap = line == "Cap: not recorded" ? "not reached" : "reached";
            if (line.StartsWith("Phases (count, total, max):", StringComparison.Ordinal))
            {
                inPhases = true;
                continue;
            }
            if (line.StartsWith("Timeline (t, duration, depth, phase):", StringComparison.Ordinal))
                return (foundWheelPhase ? count.ToString(CultureInfo.InvariantCulture) : "0 (no wheel-named phase)", cap);
            if (!inPhases) continue;
            if (!line.StartsWith("  ", StringComparison.Ordinal))
            {
                inPhases = false;
                continue;
            }
            int colon = line.IndexOf(':');
            if (colon < 0 || !line.AsSpan(0, colon).Contains("wheel", StringComparison.OrdinalIgnoreCase)) continue;
            string[] values = line[(colon + 1)..].Split(',', StringSplitOptions.TrimEntries);
            if (values.Length > 0 && int.TryParse(values[0], NumberStyles.None, CultureInfo.InvariantCulture, out int phaseCount))
            {
                count += phaseCount;
                foundWheelPhase = true;
            }
        }
    }

    private static async Task DrainAsync(StreamReader reader, StreamWriter destination, ChannelWriter<string>? lines,
        bool publishLines, Action<string>? observeLine = null)
    {
        try
        {
            while (await reader.ReadLineAsync() is { } line)
            {
                await destination.WriteLineAsync(line);
                observeLine?.Invoke(line);
                if (publishLines && lines is not null) await lines.WriteAsync(line);
            }
        }
        finally
        {
            lines?.TryComplete();
        }
    }

    private static async Task WaitForOwnedChildExitAsync(Process process, TimeSpan timeout)
    {
        try { await process.WaitForExitAsync().WaitAsync(timeout); }
        catch (TimeoutException) { }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { internal int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { internal int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input { internal uint Type; internal InputUnion Union; }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion { [FieldOffset(0)] internal MouseInput Mouse; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        internal int X;
        internal int Y;
        internal uint MouseData;
        internal uint Flags;
        internal uint Time;
        internal nint ExtraInfo;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate bool EnumWindowsCallback(nint window, nint parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsCallback callback, nint parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(nint window, StringBuilder text, int maximumCount);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(nint window, out Rect rect);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(nint window, ref Point point);

    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(Point point);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint window);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out Point point);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(nint window, uint message, nuint wParam, nint lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint inputCount, [In] Input[] inputs, int inputSize);
}
