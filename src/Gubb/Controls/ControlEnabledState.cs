using Gubb.Ui;

namespace Gubb.Controls;

internal static class ControlEnabledState
{
    internal static bool IsEnabled(UiElement element)
    {
        ArgumentNullException.ThrowIfNull(element);

        if (!element.IsEnabled) return false;

        if (element is CustomControl)
        {
            for (UiElement? ancestor = element.Parent; ancestor is not null; ancestor = ancestor.Parent)
                if (ancestor is Control ancestorControl && (ancestorControl.IsDisposed || !ancestorControl.IsEnabled)) return false;
        }

        if (element is Control gridCell && FindDataGridOwner(gridCell) is { } editorGrid &&
            editorGrid.IsGridCellControl(gridCell) && !editorGrid.IsEnabled) return false;
        if (element is ScrollBar gridBar && FindDataGridOwner(gridBar) is { } barGrid &&
            barGrid.OwnsScrollInputPart(gridBar) && !barGrid.IsEnabled) return false;

        if (element is Button button && button.Parent is ToolBar toolBar && !toolBar.IsEnabled)
            return false;
        if (element is Control colourFieldPart && colourFieldPart.Parent is ColourField colourField &&
            colourField.OwnsPart(colourFieldPart) &&
            (!colourField.IsEnabled || colourField.IsDisposed || !colourField.PartsAlive))
            return false;
        if (element is Control domainPart && domainPart.Parent is DomainUpDown domainUpDown &&
            domainUpDown.OwnsPart(domainPart) &&
            (!domainUpDown.IsEnabled || domainUpDown.IsDisposed))
            return false;
        if (element is Control control && control.Parent is NumericUpDown numericUpDown)
        {
            if (!numericUpDown.IsEnabled) return false;
        }
        if (element is Control comboPart && comboPart.Parent is ComboBox comboBox && comboBox.OwnsPart(comboPart))
        {
            if (!comboBox.IsEnabled) return false;
        }
        if (element is Button treeButton && TreeView.TryGetOwnedButton(treeButton, out TreeView tree, out _, out _) && !tree.IsEnabled)
            return false;
        if (TabView.TryGetOwnedHeaderIndex(element, out TabView headerOwner, out _) && !headerOwner.IsEnabled)
            return false;
        if (element is Button closeButton && TabView.TryGetCloseButtonOwner(closeButton, out TabView tabs, out _) && !tabs.IsEnabled)
            return false;
        if (element is Button listButton && ListBox.TryGetOwnedButton(listButton, out ListBox list, out _, out _) && !list.IsEnabled)
            return false;
        if (element is ListView listView && !IsListViewOwnerEnabled(listView))
            return false;
        if (element is Control listViewRow && ListView.TryGetOwnedRow(listViewRow, out ListView rowOwner, out _, out _) && !IsListViewOwnerEnabled(rowOwner))
            return false;
        return true;
    }

    private static DataGrid? FindDataGridOwner(UiElement element)
    {
        for (UiNode? current = element.Parent; current is not null; current = current.Parent)
            if (current is DataGrid grid) return grid;
        return null;
    }

    private static bool IsListViewOwnerEnabled(ListView listView)
    {
        if (!listView.IsEnabled) return false;

        for (UiElement? ancestor = listView.Parent; ancestor is not null; ancestor = ancestor.Parent)
        {
            if (ancestor is Control control && !control.IsEnabled)
                return false;
        }

        return true;
    }
}
