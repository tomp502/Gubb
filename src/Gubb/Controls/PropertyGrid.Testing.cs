using System.Threading;

namespace Gubb.Controls;

public partial class PropertyGrid
{
    private static long _nextTestingIdentity;
    private static long _nextTestingEditorIdentity;
    private bool _testingProofEnabled;
    private long _testingIdentity;

    internal long TestingIdentity
    {
        get
        {
            VerifyOwnerThread();
            if (_testingIdentity != 0) return _testingIdentity;
            long identity = Interlocked.Increment(ref _nextTestingIdentity);
            if (identity <= 0) throw new InvalidOperationException("PropertyGrid testing identity space is exhausted.");
            return _testingIdentity = identity;
        }
    }

    internal void EnableTestingProof()
    {
        VerifyPublicAccess();
        if (_testingProofEnabled) return;
        _testingProofEnabled = true;
        foreach (PropertyGridRow row in _rows) PrepareTestingEditor(row.Editor);
    }

    internal bool TryGetTestingEditor(string key, out TextBox? editor)
    {
        VerifyOwnerThread();
        editor = null;
        if (!_testingProofEnabled || string.IsNullOrEmpty(key) || _partsReleased || IsDisposed || _replacingItems)
            return false;

        PropertyGridItem? item = null;
        foreach (PropertyGridItem candidate in _items)
        {
            if (!string.Equals(candidate.KeyCore, key, StringComparison.Ordinal)) continue;
            if (item is not null) return false;
            item = candidate;
        }

        if (item is null || item.KindCore != PropertyGridItemKind.Text ||
            !ReferenceEquals(item.Owner, this) || !_rowsByItem.TryGetValue(item, out PropertyGridRow? row) ||
            !ReferenceEquals(row.Item, item) || row.Editor.IsDisposed || row.Editor.IsDetaching ||
            row.Editor is not TextBox textEditor ||
            !ReferenceEquals(row.Container.Parent, _panel.Content) || !ReferenceEquals(row.Editor.Parent, row.Container) ||
            row.Container.InternalChildren.Count != 2 || !ReferenceEquals(row.Container.InternalChildren[1], row.Editor) ||
            !OwnsPart(row.Editor) || !HasCurrentRows(_panel.Content))
            return false;

        editor = textEditor;
        return true;
    }

    private void PrepareTestingEditor(Control editor)
    {
        if (!_testingProofEnabled || editor.Id is not null) return;
        long identity = Interlocked.Increment(ref _nextTestingEditorIdentity);
        if (identity <= 0) throw new InvalidOperationException("PropertyGrid editor testing identity space is exhausted.");
        editor.Id = $"property-grid-{TestingIdentity}-editor-{identity}";
    }
}
