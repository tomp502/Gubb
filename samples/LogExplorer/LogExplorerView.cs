using System.Globalization;
using System.Text;
using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Ui;

namespace Gubb.LogExplorer;

internal sealed class LogExplorerView : UiForm
{
    private const int MaximumRecords = 10_000;
    private const int MaximumLineCharacters = 16_384;
    private const int ReaderBatchSize = 32;
    private static readonly string[] Severities = ["All", "Trace", "Debug", "Info", "Warning", "Error", "Critical"];
    private readonly List<LogRecord> _records = [];
    private DataGrid _grid = null!;
    private DropDownList _severity = null!;
    private TextBox _search = null!;
    private Button _pause = null!;
    private Button _latest = null!;
    private TextEditor _details = null!;
    private Label _status = null!;
    private UiWindow? _window;
    private UiPostHandle? _posts;
    private ReaderSession? _reader;
    private string _source = "Fictional sample";
    private string _sourceIdentity = "fictional";
    private long _nextSequence;
    private int _droppedRecords;
    private int _overlongLines;
    private bool _paused;
    private readonly object _pendingReaderGate = new();
    private ReaderSession? _pendingReader;
    private long _openRequest;
    private bool _windowClosing;

    internal LogExplorerView()
        : base("Gubb.LogExplorer.LogExplorer.gubb", new UiWindowOptions("Log Explorer", 1100, 760))
    {
    }

    protected override void OnLoad(UiWindow window)
    {
        _window = window;
        _posts = window.Posts;
        _grid = GetControl<DataGrid>("grid");
        _severity = GetControl<DropDownList>("severity");
        _search = GetControl<TextBox>("search");
        _pause = GetControl<Button>("pause");
        _latest = GetControl<Button>("latest");
        _details = GetControl<TextEditor>("record-text");
        _status = GetControl<Label>("status");
        _details.IsReadOnly = true;
        _pause.IsEnabled = false;

        if (!_severity.ReplaceOptions(Severities.Select(value => new DropDownOption(value, value)).ToArray(), 0))
            throw new InvalidOperationException("The Log Explorer severity options changed while they were being initialised.");

        _grid.SelectionChanged += GridSelectionChanged;
        _severity.SelectionChanged += (_, _) => RefreshFilteredRows();
        _search.TextChanged += (_, _) => RefreshFilteredRows();
        window.Closing += (_, _) =>
        {
            RetirePendingReaderOnClose();
            RetireReader();
        };
        RefreshStatus();
        LoadFictionalSample();
        IDisposable? testing = GubbTestHost.ConnectIfRequested(window);
        if (testing is not null) Own(testing);
    }

    protected override IReadOnlyDictionary<string, EventHandler> GetEventHandlers() =>
        new Dictionary<string, EventHandler>(StringComparer.Ordinal)
        {
            ["open"] = (_, _) => StartOpen(),
            ["pause"] = (_, _) => TogglePause(),
            ["latest"] = (_, _) => GoToLatest()
        };

    private void LoadFictionalSample()
    {
        _records.Clear();
        _droppedRecords = 0;
        _overlongLines = 0;
        _sourceIdentity = "fictional";
        _nextSequence = 0;
        DateTimeOffset start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        for (int index = 0; index < 12_000; index++)
        {
            bool duplicate = index is 3_000 or 6_000 or 11_000;
            DateTimeOffset timestamp = duplicate ? start.AddSeconds(3_000) : start.AddSeconds(index);
            string severity = duplicate ? "Info" : GetFictionalSeverity(index);
            string source = duplicate ? "worker-00" : $"worker-{index % 8:D2}";
            string message = GetFictionalMessage(index, duplicate);
            string timestampText = timestamp.ToString("O", CultureInfo.InvariantCulture);
            _records.Add(new LogRecord(Key(++_nextSequence), timestampText,
                severity, source, message, $"{timestampText}\t{severity}\t{source}\t{message}"));
        }
        _droppedRecords = Math.Max(0, _records.Count - MaximumRecords);
        if (_droppedRecords != 0) _records.RemoveRange(0, _droppedRecords);
        RefreshFilteredRows();
    }

    private static string GetFictionalSeverity(int index)
    {
        if (index % 29 == 0) return "Error";
        if (index % 7 == 0) return "Warning";
        return "Info";
    }

    private static string GetFictionalMessage(int index, bool duplicate)
    {
        if (duplicate) return "Repeated fictional record.";
        if (index % 13 == 0) return "Connection pool returned a healthy connection.";
        return $"Worker {index % 8:D2} completed request {index:D5}.";
    }

    private void StartOpen()
    {
        if (_window is not { State: UiWindowState.Open } window || _posts is not { } posts) return;
        long request = BeginOpenRequest();
        if (request == 0) return;
        _ = PickAndOpenAsync(window, posts, request);
    }

    private async Task PickAndOpenAsync(UiWindow window, UiPostHandle posts, long request)
    {
        try
        {
            UiFilePickerResult result = await window.PickFileAsync(new UiFilePickerOptions(
                UiFilePickerMode.Open,
                filters: [new UiFilePickerFilter("Text logs", [".txt", ".log"]), new UiFilePickerFilter("All files", [])]),
                CancellationToken.None).ConfigureAwait(false);
            if (result.Status != UiFilePickerStatus.Selected || result.Path is null)
            {
                posts.TryPost(() =>
                {
                    if (!IsCurrentOpenRequest(request)) return;
                    SetPickerStatus(result);
                });
                return;
            }

            var session = await Task.Run(() => ReaderSession.Open(result.Path)).ConfigureAwait(false);
            if (!RegisterPendingReader(session, request))
            {
                session.Retire();
                return;
            }

            if (!posts.TryPost(() =>
                {
                    if (!RemovePendingReader(session)) return;
                    if (!IsCurrentOpenRequest(request))
                    {
                        session.Retire();
                        return;
                    }
                    if (_window is not { State: UiWindowState.Open })
                    {
                        session.Retire();
                        return;
                    }
                    AcceptReader(session);
                })) RetirePendingReader(session);
        }
        catch (Exception error)
        {
            string message = $"Open failed: {error.Message}";
            posts.TryPost(() =>
            {
                if (IsCurrentOpenRequest(request) && _window is { State: UiWindowState.Open }) _status.Text = message;
            });
        }
    }

    private long BeginOpenRequest()
    {
        ReaderSession? previousReader;
        long request;
        lock (_pendingReaderGate)
        {
            if (_windowClosing) return 0;
            request = ++_openRequest;
            previousReader = _pendingReader;
            _pendingReader = null;
        }

        previousReader?.Retire();
        return request;
    }

    private bool IsCurrentOpenRequest(long request)
    {
        lock (_pendingReaderGate) return !_windowClosing && request == _openRequest;
    }

    private bool RegisterPendingReader(ReaderSession reader, long request)
    {
        lock (_pendingReaderGate)
        {
            if (_windowClosing || request != _openRequest) return false;
            _pendingReader = reader;
            return true;
        }
    }

    private bool RemovePendingReader(ReaderSession reader)
    {
        lock (_pendingReaderGate)
        {
            if (!ReferenceEquals(_pendingReader, reader)) return false;
            _pendingReader = null;
            return true;
        }
    }

    private void RetirePendingReader(ReaderSession reader)
    {
        if (RemovePendingReader(reader)) reader.Retire();
    }

    private void RetirePendingReaderOnClose()
    {
        ReaderSession? pendingReader;
        lock (_pendingReaderGate)
        {
            _windowClosing = true;
            _openRequest++;
            pendingReader = _pendingReader;
            _pendingReader = null;
        }

        pendingReader?.Retire();
    }

    private void SetPickerStatus(UiFilePickerResult result)
    {
        if (result.Status == UiFilePickerStatus.Cancelled) _status.Text = "Open cancelled. The current source is unchanged.";
        else _status.Text = $"Open unavailable: {result.Detail ?? result.Status.ToString()}. The current source is unchanged.";
    }

    private void AcceptReader(ReaderSession session)
    {
        if (_window is not { State: UiWindowState.Open })
        {
            session.Retire();
            return;
        }

        if (!_grid.TrySetKeyedRows([]))
        {
            session.Retire();
            _status.Text = "The grid refused the source change. The current source is unchanged.";
            return;
        }

        RetireReader();
        _reader = session;
        _pause.IsEnabled = true;
        _pause.Caption = "Pause";
        _source = Path.GetFileName(session.Path);
        _sourceIdentity = Guid.NewGuid().ToString("N");
        _nextSequence = 0;
        _droppedRecords = 0;
        _overlongLines = 0;
        _records.Clear();
        _lastMatches.Clear();
        _details.Text = string.Empty;
        _latest.IsEnabled = false;
        _status.Text = $"Reading {_source} · UTF-8 tab-delimited · following at EOF.";
        UiPostHandle posts = _posts ?? throw new InvalidOperationException("The window post handle is not available.");
        session.Start(posts, ApplyBatch, (source, message) =>
        {
            posts.TryPost(() =>
                {
                    if (!ReferenceEquals(_reader, source)) return;
                    _pause.IsEnabled = false;
                    _status.Text = message;
                });
        });
    }

    private void ApplyBatch(ReaderSession session, IReadOnlyList<string> lines, int overlongLines)
    {
        if (!ReferenceEquals(_reader, session)) return;
        int removeCount = Math.Max(0, _records.Count + lines.Count - MaximumRecords);
        LogRecord[] evictedRecords = removeCount == 0 ? [] : _records.Take(removeCount).ToArray();
        var addedRecords = new List<LogRecord>(lines.Count);
        foreach (string line in lines)
        {
            addedRecords.Add(ParseLine(line, Key(++_nextSequence)));
        }

        string? severity = _severity.SelectedValue;
        string query = _search.Text.Trim();
        List<LogRecord> addedMatches = addedRecords
            .Where(record => Matches(record, severity, query)).ToList();
        int removedMatches = CountEvictedMatches(evictedRecords);

        if (removedMatches > 1)
        {
            var matches = _lastMatches.Skip(removedMatches).Concat(addedMatches).ToList();
            var snapshot = matches.Select(record => new DataGridKeyedRow(record.Key, Cells(record))).ToArray();
            if (!_grid.TrySetKeyedRows(snapshot))
            {
                StopReaderAfterGridRefusal("The grid refused an update.");
                return;
            }

            _lastMatches = matches;
            _records.RemoveRange(0, removeCount);
            _records.AddRange(addedRecords);
            _droppedRecords += removeCount;
            SetRowsReadOnly(matches.Count, matches.Count - addedMatches.Count);
        }
        else
        {
            if (removedMatches == 1)
            {
                _grid.RemoveRow(0);
                _lastMatches.RemoveAt(0);
            }

            if (removeCount != 0)
            {
                _records.RemoveRange(0, removeCount);
                _droppedRecords += removeCount;
            }

            _records.AddRange(addedRecords);
            AppendRecords(addedMatches);
        }

        _overlongLines += overlongLines;
        RefreshStatus();
    }

    private int CountEvictedMatches(IReadOnlyList<LogRecord> evictedRecords)
    {
        int removedMatches = 0;
        while (removedMatches < _lastMatches.Count)
        {
            string key = _lastMatches[removedMatches].Key;
            if (!evictedRecords.Any(record => record.Key == key)) break;
            removedMatches++;
        }

        return removedMatches;
    }

    private void StopReaderAfterGridRefusal(string reason)
    {
        RetireReader();
        _status.Text = $"{reason} Reading stopped and the previous records remain visible.";
    }

    private LogRecord ParseLine(string line, string key)
    {
        string[] fields = line.Split('\t', 4);
        if (fields.Length == 4 && DateTimeOffset.TryParse(fields[0], CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out DateTimeOffset timestamp) &&
            Severities.Skip(1).Any(value => string.Equals(value, fields[1], StringComparison.OrdinalIgnoreCase)))
            return new LogRecord(key, timestamp.ToString("O", CultureInfo.InvariantCulture), NormaliseSeverity(fields[1]),
                Display(fields[2]), Display(fields[3]), line);
        return new LogRecord(key, "Unparsed", "Info", "Raw line", Display(line), line);
    }

    private bool RefreshFilteredRows()
    {
        if (_grid is null) return false;
        string? severity = _severity.SelectedValue;
        string query = _search.Text.Trim();
        List<LogRecord> matches = _records.Where(record => Matches(record, severity, query)).ToList();
        string? selectedKey = _grid.SelectedRowKey;

        var snapshot = matches.Select(record => new DataGridKeyedRow(record.Key, Cells(record))).ToArray();
        if (!_grid.TrySetKeyedRows(snapshot))
        {
            StopReaderAfterGridRefusal("The grid refused the filter update.");
            return false;
        }
        _lastMatches = matches;
        if (selectedKey is not null && !matches.Any(record => record.Key == selectedKey)) _details.Text = string.Empty;
        SetRowsReadOnly(matches.Count);
        RefreshStatus();
        return true;
    }

    private void AppendRecords(IReadOnlyList<LogRecord> records)
    {
        foreach (LogRecord record in records)
        {
            _grid.AddRow(record.Key, Cells(record));
            SetRowReadOnly(_grid.RowCount - 1);
            _lastMatches.Add(record);
        }
    }

    private void SetRowsReadOnly(int rowCount, int firstRow = 0)
    {
        for (int row = firstRow; row < rowCount; row++) SetRowReadOnly(row);
    }

    private void SetRowReadOnly(int row)
    {
        for (int column = 0; column < 4; column++) _grid.SetCellReadOnly(row, column, true);
    }

    private static bool Matches(LogRecord record, string? severity, string query) =>
        (severity is null || severity == "All" || record.Severity == severity) &&
        (query.Length == 0 || record.RawLine.Contains(query, StringComparison.OrdinalIgnoreCase));

    private List<LogRecord> _lastMatches = [];

    private static IReadOnlyList<string> Cells(LogRecord record) => [record.Timestamp, record.Severity, record.Source, record.Message];

    private void GridSelectionChanged(object? sender, DataGridSelectionChangedEventArgs args)
    {
        string? selectedKey = _grid.SelectedRowKey;
        LogRecord? selected = selectedKey is null ? null : _records.FirstOrDefault(record => record.Key == selectedKey);
        _details.Text = selected?.RawLine ?? string.Empty;
    }

    private void TogglePause()
    {
        if (_reader is null) return;
        if (_reader.IsFinished) return;
        _paused = !_paused;
        _reader?.SetPaused(_paused);
        _pause.Caption = _paused ? "Resume" : "Pause";
        RefreshStatus();
    }

    private void GoToLatest()
    {
        if (_lastMatches.Count == 0) return;
        LogRecord record = _lastMatches[^1];
        if (!_grid.TrySelectCell(record.Key, 0))
        {
            _status.Text = "The latest match could not be selected.";
            return;
        }
        if (_window is not { State: UiWindowState.Open } window || !window.TryFocus(_grid))
            _status.Text = "Latest match selected; the grid could not take focus.";
    }

    private void RefreshStatus()
    {
        int matches = _lastMatches.Count;
        string state = _reader is null ? "sample" : _reader.IsFinished ? "stopped" : _paused ? "paused" : "following";
        string dropped = _droppedRecords == 0 ? string.Empty : $" · {_droppedRecords:N0} older records dropped";
        string overlong = _overlongLines == 0 ? string.Empty : $" · {_overlongLines:N0} overlong lines skipped";
        _status.Text = $"{_source} · {matches:N0} matching of {_records.Count:N0} retained · {state}{dropped}{overlong}. Reopen when the file is replaced; truncation before the read position is detected.";
        _latest.IsEnabled = matches != 0;
    }

    private string Key(long sequence) => $"{_sourceIdentity}:{sequence.ToString(CultureInfo.InvariantCulture)}";

    private static string NormaliseSeverity(string value) => Severities.First(item =>
        string.Equals(item, value, StringComparison.OrdinalIgnoreCase));

    private static string Display(string value)
    {
        var result = new StringBuilder(value.Length);
        foreach (char character in value)
            result.Append(char.IsControl(character) || character is '\u2028' or '\u2029' ? ' ' : character);
        return result.ToString();
    }

    private void RetireReader()
    {
        ReaderSession? reader = _reader;
        _reader = null;
        _paused = false;
        _pause.IsEnabled = false;
        _pause.Caption = "Pause";
        reader?.Retire();
    }

    private sealed record LogRecord(string Key, string Timestamp, string Severity, string Source, string Message, string RawLine);

    private sealed class ReaderSession
    {
        private readonly CancellationTokenSource _cancellation = new();
        private readonly object _gate = new();
        private bool _paused;
        private bool _finished;
        private bool _started;
        private TaskCompletionSource _resume = NewSignal();

        private ReaderSession(string path, FileStream stream)
        {
            Path = path;
            Stream = stream;
        }

        internal string Path { get; }
        internal bool IsFinished => Volatile.Read(ref _finished);
        private FileStream Stream { get; }
        private CancellationToken Token => _cancellation.Token;

        internal static ReaderSession Open(string path)
        {
            var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
            return new ReaderSession(path, stream);
        }

        internal void Start(UiPostHandle posts, Action<ReaderSession, IReadOnlyList<string>, int> apply,
            Action<ReaderSession, string> reportFailure)
        {
            lock (_gate)
            {
                if (_finished) return;
                _started = true;
            }
            _ = ReadAsync(posts, apply, reportFailure);
        }

        internal void SetPaused(bool paused)
        {
            lock (_gate)
            {
                _paused = paused;
                if (!paused) _resume.TrySetResult();
                else _resume = NewSignal();
            }
        }

        internal void Retire()
        {
            lock (_gate)
            {
                if (_finished) return;
                _cancellation.Cancel();
                _resume.TrySetCanceled();
                if (!_started)
                {
                    _finished = true;
                    Stream.Dispose();
                    _cancellation.Dispose();
                }
            }
        }

        private async Task ReadAsync(UiPostHandle posts, Action<ReaderSession, IReadOnlyList<string>, int> apply,
            Action<ReaderSession, string> reportFailure)
        {
            try
            {
                using (Stream)
                {
                    var encoding = new UTF8Encoding(false, false);
                    Decoder decoder = encoding.GetDecoder();
                    byte[] byteBuffer = new byte[4096];
                    char[] buffer = new char[encoding.GetMaxCharCount(byteBuffer.Length)];
                    var line = new StringBuilder();
                    var batch = new List<string>(ReaderBatchSize);
                    bool skippingLongLine = false;
                    bool atStart = true;
                    int overlongLines = 0;
                    try
                    {
                        while (!Token.IsCancellationRequested)
                        {
                            await WaitUntilResumedAsync().ConfigureAwait(false);
                            int byteCount = await Stream.ReadAsync(byteBuffer.AsMemory(), Token).ConfigureAwait(false);
                            if (byteCount == 0)
                            {
                                if (!File.Exists(Path) || Stream.Position > Stream.Length)
                                {
                                    reportFailure(this, "The file was removed or truncated before the read position. Reopen it to continue.");
                                    return;
                                }
                                await Task.Delay(250, Token).ConfigureAwait(false);
                                continue;
                            }

                            int charCount = decoder.GetChars(byteBuffer, 0, byteCount, buffer, 0, flush: false);
                            for (int index = 0; index < charCount; index++)
                            {
                                char character = buffer[index];
                                if (atStart)
                                {
                                    atStart = false;
                                    if (character == '\uFEFF') continue;
                                }
                                if (character == '\n')
                                {
                                    if (line.Length != 0 && line[^1] == '\r') line.Length--;
                                    if (skippingLongLine || line.Length > MaximumLineCharacters) overlongLines++;
                                    else batch.Add(line.ToString());
                                    line.Clear();
                                    skippingLongLine = false;
                                    if (batch.Count >= ReaderBatchSize || overlongLines >= ReaderBatchSize)
                                    {
                                        if (!await PublishAsync(posts, apply, reportFailure, batch, overlongLines).ConfigureAwait(false)) return;
                                        batch.Clear();
                                        overlongLines = 0;
                                        await WaitUntilResumedAsync().ConfigureAwait(false);
                                    }
                                    continue;
                                }
                                if (skippingLongLine) continue;
                                if (line.Length > MaximumLineCharacters)
                                {
                                    line.Clear();
                                    skippingLongLine = true;
                                    continue;
                                }
                                line.Append(character);
                            }
                            if (batch.Count != 0 || overlongLines != 0)
                            {
                                if (!await PublishAsync(posts, apply, reportFailure, batch, overlongLines).ConfigureAwait(false)) return;
                                batch.Clear();
                                overlongLines = 0;
                            }
                        }
                    }
                    catch (OperationCanceledException) when (Token.IsCancellationRequested) { }
                    catch (Exception error)
                    {
                        reportFailure(this, $"Reader stopped: {error.Message}");
                    }
                }
            }
            finally
            {
                lock (_gate)
                {
                    _finished = true;
                    _cancellation.Dispose();
                }
            }
        }

        private async Task<bool> PublishAsync(UiPostHandle posts, Action<ReaderSession, IReadOnlyList<string>, int> apply,
            Action<ReaderSession, string> reportFailure,
            IReadOnlyList<string> lines, int overlongLines)
        {
            if (lines.Count == 0 && overlongLines == 0) return true;
            var accepted = NewSignal();
            if (!posts.TryPost(() =>
                {
                    try { apply(this, lines.ToArray(), overlongLines); }
                    finally { accepted.TrySetResult(); }
                }))
            {
                reportFailure(this, "The UI stopped accepting reader updates.");
                return false;
            }
            await accepted.Task.WaitAsync(Token).ConfigureAwait(false);
            return !Token.IsCancellationRequested;
        }

        private Task WaitUntilResumedAsync()
        {
            lock (_gate) return _paused ? _resume.Task.WaitAsync(Token) : Task.CompletedTask;
        }

        private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
