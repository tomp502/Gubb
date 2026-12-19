using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Gubb.Designer.CanvasProtocol;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Editor;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.TextManager.Interop;

namespace Gubb.VisualStudio;

internal sealed class CanvasCssDocumentCapture
{
    private readonly IVsRunningDocumentTable _runningDocuments;
    private readonly IVsRunningDocumentTable4 _runningDocuments4;
    private readonly IVsEditorAdaptersFactoryService _adapters;
    private readonly ITextDocumentFactoryService _documents;
    private readonly string _projectRoot;
    private List<KeyValuePair<string, ITextSnapshot>> _lastSnapshots = new();
    private long _snapshotGeneration;

    public CanvasCssDocumentCapture(
        IVsRunningDocumentTable runningDocuments,
        IVsRunningDocumentTable4 runningDocuments4,
        IVsEditorAdaptersFactoryService adapters,
        ITextDocumentFactoryService documents,
        string projectRoot)
    {
        _runningDocuments = runningDocuments;
        _runningDocuments4 = runningDocuments4;
        _adapters = adapters;
        _documents = documents;
        _projectRoot = Path.GetFullPath(projectRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
    }

    public List<CanvasCssDraft> Capture(out string stamp, IReadOnlyCollection<string>? includedPaths = null)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        return CaptureCore(out stamp, includedPaths, includeDraftText: true);
    }

    public string CaptureStamp(out string stamp, IReadOnlyCollection<string>? includedPaths = null)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        CaptureCore(out stamp, includedPaths, includeDraftText: false);
        return stamp;
    }

    private List<CanvasCssDraft> CaptureCore(out string stamp, IReadOnlyCollection<string>? includedPaths,
        bool includeDraftText)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var drafts = new List<CanvasCssDraft>();
        var observed = new List<KeyValuePair<string, ITextSnapshot>>();
        _runningDocuments.GetRunningDocumentsEnum(out IEnumRunningDocuments enumerator);
        var cookies = new uint[1];
        while (enumerator.Next(1, cookies, out uint fetched) == VSConstants.S_OK && fetched == 1)
        {
            uint cookie = cookies[0];
            string path;
            try { path = _runningDocuments4.GetDocumentMoniker(cookie); }
            catch (System.Runtime.InteropServices.COMException) { continue; }
            if (string.IsNullOrWhiteSpace(path) || !path.EndsWith(".css", StringComparison.OrdinalIgnoreCase) || !IsUnderProjectRoot(path))
                continue;
            string moniker;
            try { moniker = Path.GetFullPath(path); }
            catch (Exception) { continue; }
            if (includedPaths is not null && !includedPaths.Any(candidate => string.Equals(candidate, moniker, StringComparison.OrdinalIgnoreCase)))
                continue;

            object? documentData;
            try { documentData = _runningDocuments4.GetDocumentData(cookie); }
            catch (System.Runtime.InteropServices.COMException) { continue; }
            ITextBuffer? buffer = null;
            if (documentData is IVsTextBuffer textBuffer)
                buffer = _adapters.GetDocumentBuffer(textBuffer);
            else if (documentData is IVsTextBufferProvider provider && provider.GetTextBuffer(out IVsTextLines lines) >= 0 && lines is IVsTextBuffer linesBuffer)
                buffer = _adapters.GetDocumentBuffer(linesBuffer);

            if (buffer is null)
            {
                if (_runningDocuments4.IsDocumentDirty(cookie))
                    throw new InvalidOperationException($"The open CSS document '{path}' has unsaved edits, but Visual Studio did not expose its text buffer.");
                continue;
            }
            ITextSnapshot snapshot = buffer.CurrentSnapshot;
            string documentPath = path;
            ITextDocument? textDocument = null;
            if (_documents.TryGetTextDocument(buffer, out ITextDocument document))
            {
                textDocument = document;
                documentPath = document.FilePath;
            }
            else if (includeDraftText)
            {
                if (_runningDocuments4.IsDocumentDirty(cookie))
                    throw new InvalidOperationException($"The open CSS document '{path}' has unsaved edits, but Visual Studio did not expose its text document metadata.");
            }
            string fullPath = Path.GetFullPath(documentPath);
            if (includedPaths is not null && !includedPaths.Any(candidate => string.Equals(candidate, fullPath, StringComparison.OrdinalIgnoreCase))) continue;
            if (includeDraftText)
            {
                bool hasUtf8Bom;
                if (textDocument is not null)
                {
                    byte[] preamble = textDocument.Encoding.GetPreamble();
                    hasUtf8Bom = preamble.Length >= 3 && preamble[0] == 0xef && preamble[1] == 0xbb && preamble[2] == 0xbf;
                }
                else
                {
                    hasUtf8Bom = HasUtf8Bom(path);
                }

                drafts.Add(new CanvasCssDraft { Path = fullPath, Text = snapshot.GetText(), HasUtf8Bom = hasUtf8Bom });
            }
            observed.Add(new KeyValuePair<string, ITextSnapshot>(fullPath, snapshot));
        }
        observed.Sort((left, right) => StringComparer.OrdinalIgnoreCase.Compare(left.Key, right.Key));
        bool changed = observed.Count != _lastSnapshots.Count;
        for (int i = 0; !changed && i < observed.Count; i++)
            changed = !string.Equals(observed[i].Key, _lastSnapshots[i].Key, StringComparison.OrdinalIgnoreCase) || !ReferenceEquals(observed[i].Value, _lastSnapshots[i].Value);
        if (changed) _snapshotGeneration++;
        _lastSnapshots = observed;
        stamp = _snapshotGeneration.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return drafts;
    }

    private bool IsUnderProjectRoot(string path)
    {
        try { return Path.GetFullPath(path).StartsWith(_projectRoot, StringComparison.OrdinalIgnoreCase); }
        catch (Exception) { return false; }
    }

    private static bool HasUtf8Bom(string path)
    {
        if (!File.Exists(path)) return false;
        using var stream = File.OpenRead(path);
        return stream.ReadByte() == 0xef && stream.ReadByte() == 0xbb && stream.ReadByte() == 0xbf;
    }
}
