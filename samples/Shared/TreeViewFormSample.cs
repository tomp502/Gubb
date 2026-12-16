using Gubb.Assets;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Layout;
using Gubb.Playground;
using Gubb.Ui;

namespace Gubb.Playground.Shared;

internal sealed class TreeViewFormSample : IDisposable
{
    private readonly PreparedUi _prepared;
    internal UiRoot Root { get; } = new();

    internal IDisposable AttachWindow(UiWindow window) => TreeListThemeCycler.Attach(window, Find<Label>("tree-view-theme"));

    internal TreeViewFormSample()
    {
        var registry = CompiledUiRegistry.CreateDefault();
        using var stream = typeof(TreeViewFormSample).Assembly.GetManifestResourceStream("Gubb.Playground.TreeView.tree-view.gubb")
            ?? throw new InvalidOperationException("The compiled TreeView sample shell is missing.");
        _prepared = CompiledUiLoader.Prepare(CompiledUiCodec.Read(stream, registry), registry: registry);
        try
        {
            Root.SetStyleSheets([_prepared.StyleSheet]);
            Root.AddChild(_prepared.Instance);

            var tree = Find<TreeView>("tree-view-control");
            tree.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(210));
            tree.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(210));
            tree.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(210));
            tree.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
            tree.ViewportStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(210));
            var checkMode = Find<CheckBox>("tree-view-check-mode");
            var checkModeCaption = Find<Label>("tree-view-check-mode-caption");
            var checkedSummary = Find<Label>("tree-view-checked-summary");
            var useChecked = Find<Button>("tree-view-use-checked");
            var sortRootsAscending = Find<Button>("tree-view-sort-roots-ascending");
            var sortRootsDescending = Find<Button>("tree-view-sort-roots-descending");
            var sortChildrenAscending = Find<Button>("tree-view-sort-children-ascending");
            var sortChildrenDescending = Find<Button>("tree-view-sort-children-descending");
            var used = Find<Label>("tree-view-used");
            var status = Find<Label>("tree-view-status");
            tree.SelectionChanged += (_, args) =>
                status.Text = args.NewNode is null ? "No item selected" : $"Selected: {args.NewNode.Text}";
            tree.NodeCheckedChanged += (_, _) => checkedSummary.Text = FormatNodes("Checked", tree.Nodes);
            checkMode.CheckedChanged += (_, args) => tree.CheckBoxes = args.IsChecked;
            useChecked.Click += (_, _) => used.Text = FormatNodes("Used", tree.Nodes);
            RasterImage folderIcon = Load("Gubb.Playground.RasterA.png");
            RasterImage documentIcon = Load("Gubb.Playground.RasterB.png");
            checkModeCaption.Icon = documentIcon;
            var expanded = new TreeNode("Expanded rows", "expanded") { IsExpanded = true, Icon = folderIcon };
            var alpha = new TreeNode("Alpha", "alpha") { IsChecked = true, Icon = documentIcon };
            expanded.AddNode(alpha);
            expanded.AddNode(new TreeNode("Alpine", "alpine") { Icon = documentIcon });
            expanded.AddNode(new TreeNode("Amber", "amber"));
            for (int index = 1; index <= 15; index++)
                expanded.AddNode(new TreeNode($"Bravo {index:00}", $"bravo-{index}"));
            expanded.AddNode(new TreeNode("Zulu", "zulu"));
            tree.AddNode(expanded);
            var collapsed = new TreeNode("Collapsed branch", "collapsed") { Icon = folderIcon };
            collapsed.AddNode(new TreeNode("Hidden target", "hidden-target") { Icon = documentIcon });
            tree.AddNode(collapsed);
            checkedSummary.Text = FormatNodes("Checked", tree.Nodes);
            sortRootsAscending.Click += (_, _) => tree.SortNodes(null, (left, right) => StringComparer.Ordinal.Compare(left.Text, right.Text));
            sortRootsDescending.Click += (_, _) => tree.SortNodes(null, (left, right) => StringComparer.Ordinal.Compare(right.Text, left.Text));
            sortChildrenAscending.Click += (_, _) => tree.SortNodes(expanded, CompareChildKey);
            sortChildrenDescending.Click += (_, _) => tree.SortNodes(expanded, (left, right) => CompareChildKey(right, left));
        }
        catch
        {
            _prepared.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        Root.Dispose();
        _prepared.Dispose();
    }

    private T Find<T>(string id) where T : UiElement =>
        _prepared.Instance.Find<T>(id) ?? throw new InvalidOperationException($"The compiled TreeView sample control '{id}' is missing.");

    private static RasterImage Load(string name)
    {
        using MemoryStream stream = VerifiedSampleResource.ReadRaster(typeof(TreeViewFormSample).Assembly, name);
        return RasterImage.LoadPng(stream);
    }

    private static string FormatNodes(string prefix, IEnumerable<TreeNode> roots)
    {
        string[] checkedNames = Visit(roots).Where(node => node.IsChecked).Select(node => node.Text).ToArray();
        return checkedNames.Length == 0 ? $"{prefix}: none" : $"{prefix}: {string.Join(", ", checkedNames)}";

        static IEnumerable<TreeNode> Visit(IEnumerable<TreeNode> nodes)
        {
            foreach (TreeNode node in nodes)
            {
                yield return node;
                foreach (TreeNode child in Visit(node.Nodes)) yield return child;
            }
        }
    }

    private static int CompareChildKey(TreeNode left, TreeNode right)
    {
        char leftKey = left.Key![0];
        char rightKey = right.Key![0];
        return leftKey.CompareTo(rightKey);
    }
}
