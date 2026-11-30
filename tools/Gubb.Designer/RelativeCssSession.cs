using System.Collections.ObjectModel;
using Gubb.Controls;
using Gubb.Html;

namespace Gubb.Designer;

[Flags]
internal enum RelativeCssRole
{
    None = 0,
    Linked = 1,
    AppTheme = 2,
    FrameTheme = 4
}

/// <summary>One linked stylesheet editor and the exact disk state from which it was opened.</summary>
internal sealed class RelativeCssFile
{
    private byte[]? _baselineSha256;

    internal RelativeCssFile(string path, RelativeCssInput input)
    {
        if (input.IsSuppliedDraft) throw new ArgumentException("A stylesheet file needs a disk-backed baseline.", nameof(input));
        Path = path;
        History = new UndoHistory();
        Editor = new TextEditor(History)
        {
            Highlighting = TextEditorHighlighting.FollowTheme(TextEditorLanguage.Css,
                TextEditorHighlightingPalette.Dark),
            ShowVerticalScrollBar = true,
            ShowHorizontalScrollBar = true
        };
        UpdateFromDisk(input);
    }

    internal string Path { get; }
    internal TextEditor Editor { get; }
    internal UndoHistory History { get; }
    internal string BaselineText { get; private set; } = string.Empty;
    internal byte[]? BaselineSha256 => _baselineSha256?.ToArray();
    internal bool BaselineIsValidUtf8 { get; private set; }
    internal bool HasUtf8Bom { get; private set; }
    internal RelativeCssRole Roles { get; set; }
    internal string RoleLabel
    {
        get
        {
            List<string> labels = [];
            if ((Roles & RelativeCssRole.Linked) != 0) labels.Add("linked");
            if ((Roles & RelativeCssRole.AppTheme) != 0) labels.Add("app theme");
            if ((Roles & RelativeCssRole.FrameTheme) != 0) labels.Add("frame theme");
            return labels.Count == 0 ? "CSS" : string.Join(" + ", labels);
        }
    }
    internal bool IsDirty => !string.Equals(Editor.Text, BaselineText, StringComparison.Ordinal);

    internal RelativeCssDraft CreateDraft() => new(Editor.Text, HasUtf8Bom);

    internal void UpdateFromDisk(RelativeCssInput input)
    {
        if (input.IsSuppliedDraft) throw new ArgumentException("A stylesheet baseline must come from disk.", nameof(input));
        BaselineText = input.Text;
        _baselineSha256 = input.BaselineSha256?.ToArray();
        BaselineIsValidUtf8 = input.IsValidUtf8;
        HasUtf8Bom = input.HasUtf8Bom;
        Editor.IsReadOnly = !BaselineIsValidUtf8;
        if (!string.Equals(Editor.Text, input.Text, StringComparison.Ordinal)) Editor.Text = input.Text;
    }

    internal void UpdateSavedBaseline(DesignerSourceFile.Snapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!snapshot.Exists || !snapshot.IsUtf8 || snapshot.Source is null)
            throw new ArgumentException("A saved stylesheet baseline must describe a UTF-8 file.", nameof(snapshot));
        BaselineText = snapshot.Source;
        _baselineSha256 = snapshot.Digest?.ToArray();
        BaselineIsValidUtf8 = true;
        HasUtf8Bom = snapshot.HasUtf8Bom;
        Editor.IsReadOnly = false;
    }
}

/// <summary>
/// Holds linked stylesheet editors and the CSS inputs consumed by the last successful apply.
/// The Designer view owns editor attachment and disposal; keep tracked editors attached while
/// hidden because detaching a TextEditor clears its undo history. The view must detach and
/// dispose files returned as removed, and dispose all remaining editors when the session closes.
/// </summary>
internal sealed class RelativeCssSession
{
    private readonly Dictionary<string, RelativeCssFile> _files = new(PathComparer);
    private RelativeCssInput[] _appliedInputs = [];
    private string? _activePath;

    private static StringComparer PathComparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    internal IReadOnlyList<RelativeCssFile> Files => Array.AsReadOnly(_files.Values.ToArray());

    internal IReadOnlyList<RelativeCssInput> AppliedInputs => Array.AsReadOnly(_appliedInputs.Select(CloneInput).ToArray());

    internal string? ActivePath => _activePath;

    internal RelativeCssFile? ActiveFile => _activePath is not null && _files.TryGetValue(_activePath, out RelativeCssFile? file)
        ? file
        : null;

    internal void AssignRoles(IEnumerable<(string Path, RelativeCssRole Role)> assignments)
    {
        ArgumentNullException.ThrowIfNull(assignments);
        foreach (RelativeCssFile file in _files.Values) file.Roles = RelativeCssRole.None;
        foreach ((string path, RelativeCssRole role) in assignments)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("CSS role paths cannot be empty.", nameof(assignments));
            string resolved = CssCatalogueFileReader.ResolveCssPath(path);
            if (_files.TryGetValue(resolved, out RelativeCssFile? file)) file.Roles |= role;
        }
    }

    internal void SetActivePath(string? path)
    {
        if (path is null)
        {
            _activePath = null;
            return;
        }

        string resolved = CssCatalogueFileReader.ResolveCssPath(path);
        if (!_files.ContainsKey(resolved)) throw new ArgumentException("The active stylesheet is not in this session.", nameof(path));
        _activePath = resolved;
    }

    internal IReadOnlyList<RelativeCssFile> Reset()
    {
        RelativeCssFile[] removed = _files.Values.ToArray();
        _files.Clear();
        _appliedInputs = [];
        _activePath = null;
        return Array.AsReadOnly(removed);
    }

    internal IReadOnlyDictionary<string, RelativeCssDraft> GetDirtyDrafts()
    {
        var drafts = new Dictionary<string, RelativeCssDraft>(PathComparer);
        foreach (RelativeCssFile file in _files.Values)
            if (file.IsDirty) drafts.Add(file.Path, file.CreateDraft());
        return new ReadOnlyDictionary<string, RelativeCssDraft>(drafts);
    }

    internal void AddRecoveredInputs(IEnumerable<RelativeCssInput> inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        foreach (RelativeCssInput input in inputs)
        {
            if (input is null) throw new ArgumentException("Recovered CSS inputs cannot contain null entries.", nameof(inputs));
            if (input.IsSuppliedDraft) continue;
            string path = CssCatalogueFileReader.ResolveCssPath(input.Path);
            if (_files.TryGetValue(path, out RelativeCssFile? existing))
            {
                if (!existing.IsDirty) existing.UpdateFromDisk(input with { Path = path });
            }
            else _files.Add(path, new RelativeCssFile(path, input with { Path = path }));
        }
    }

    /// <summary>
    /// Updates file editors only after compilation succeeds, preserving unsaved drafts. Returns
    /// clean unreferenced files for the view to detach and dispose.
    /// </summary>
    internal IReadOnlyList<RelativeCssFile> SyncAppliedInputs(IEnumerable<RelativeCssInput> inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        RelativeCssInput[] received = inputs.ToArray();
        var applied = new RelativeCssInput[received.Length];

        for (int i = 0; i < received.Length; i++)
        {
            RelativeCssInput input = received[i] ?? throw new ArgumentException("Applied CSS inputs cannot contain null entries.", nameof(inputs));
            string path = CssCatalogueFileReader.ResolveCssPath(input.Path);
            applied[i] = CloneInput(input with { Path = path });

            if (input.IsSuppliedDraft)
            {
                if (!_files.ContainsKey(path))
                    throw new InvalidOperationException($"Supplied CSS draft '{input.Identity}' has no stylesheet editor in this session.");
                continue;
            }

            if (_files.TryGetValue(path, out RelativeCssFile? existing))
            {
                if (!existing.IsDirty) existing.UpdateFromDisk(input);
            }
            else
            {
                _files.Add(path, new RelativeCssFile(path, input));
            }
        }

        _appliedInputs = applied;
        return PruneCleanUnreferencedFiles();
    }

    internal IReadOnlyList<RelativeCssFile> PruneCleanUnreferencedFiles()
    {
        var referenced = new HashSet<string>(_appliedInputs.Select(input => input.Path), PathComparer);
        var removed = new List<RelativeCssFile>();
        foreach (string path in _files.Where(pair => !referenced.Contains(pair.Key) && !pair.Value.IsDirty)
            .Select(pair => pair.Key).ToArray())
        {
            removed.Add(_files[path]);
            _files.Remove(path);
            if (PathComparer.Equals(_activePath, path)) _activePath = null;
        }
        return Array.AsReadOnly(removed.ToArray());
    }

    private static RelativeCssInput CloneInput(RelativeCssInput input) => input with { BaselineSha256 = input.BaselineSha256?.ToArray() };
}
