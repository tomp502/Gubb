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
    private readonly TreeViewControls _controls;
    internal UiRoot Root { get; } = new();

    internal IDisposable AttachWindow(UiWindow window) => TreeListThemeCycler.Attach(window, _controls.TreeViewTheme);

    internal TreeViewFormSample()
    {
        var registry = CompiledUiRegistry.CreateDefault();
        using var stream = typeof(TreeViewFormSample).Assembly.GetManifestResourceStream("Gubb.Playground.TreeView.tree-view.gubb")
            ?? throw new InvalidOperationException("The compiled TreeView sample shell is missing.");
        _prepared = CompiledUiLoader.Prepare(CompiledUiCodec.Read(stream, registry), registry: registry);
        try
        {
            _controls = new TreeViewControls(_prepared.Instance);
            Root.SetStyleSheets([_prepared.StyleSheet]);
            Root.AddChild(_prepared.Instance);

            TreeView tree = _controls.TreeViewControl;
            tree.ViewportStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(210));
            CheckBox checkMode = _controls.TreeViewCheckMode;
            Label checkModeCaption = _controls.TreeViewCheckModeCaption;
            Label checkedSummary = _controls.TreeViewCheckedSummary;
            Button useChecked = _controls.TreeViewUseChecked;
            Button sortRootsAscending = _controls.TreeViewSortRootsAscending;
            Button sortRootsDescending = _controls.TreeViewSortRootsDescending;
            Button sortChildrenAscending = _controls.TreeViewSortChildrenAscending;
            Button sortChildrenDescending = _controls.TreeViewSortChildrenDescending;
            Label used = _controls.TreeViewUsed;
            Label status = _controls.TreeViewStatus;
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
