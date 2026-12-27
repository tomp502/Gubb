using Gubb.Controls;
using Gubb.Layout;
using Gubb.UiPilot.Protocol;
using Gubb.Ui;

namespace Gubb.Hosting;

public static partial class GubbTestHost
{
    internal static TestingObservation ObserveTestingListBox(TestingWindow window, TestingElement element,
        UiElement found, TestingRequest request, ControlCoordinator coordinator, LogicalBounds viewport,
        UiNativeInputFacts facts, bool surfaceVisible, bool inputBlocked, TestingWaylandObservation? wayland)
    {
        if (request.ScopedLabelId is { } scopedId)
            return ObserveScopedLabel(window, element, found, scopedId, coordinator, viewport, wayland);
        if (found is not ListBox list)
            return ListBoxResult("unsupported", "The requested runtime ID is not a ListBox.");

        IReadOnlyList<ListItem> items = list.Items;
        int[] selectedIndexes = list.SelectedItems.Select(item => IndexOfReference(items, item)).ToArray();
        if (request.ListBoxTarget is not { } target)
            return new TestingObservation("ok", window, element)
            {
                ListBoxProtocol = TestingProtocol.ListBoxProtocolName,
                ListBox = new TestingListBoxState(TestingElementReader.TestingIdentity(list), list.AttachmentVersion,
                    items.Count, Array.AsReadOnly(selectedIndexes)),
                Wayland = wayland
            };
        if (target.Index < 0 || target.Index >= items.Count)
            return ListBoxResult("stale", "The requested ListBox occurrence is no longer present.");
        ListItem item = items[target.Index];
        if (!list.TryGetCurrentRow(item, out Button row))
            return ListBoxResult("stale", "The requested ListBox row is no longer attached.");
        long rowIdentity = TestingElementReader.TestingIdentity(row);
        if (target.RowIdentity != 0 && target.RowIdentity != rowIdentity)
            return ListBoxResult("stale", "The ListBox occurrence was replaced.");

        Label? label = null;
        if (!string.IsNullOrEmpty(target.LabelId))
        {
            string? scopeStatus = ResolveCardLabel(row, target.LabelId, out label);
            if (scopeStatus is not null)
                return ListBoxResult(scopeStatus, "The row's direct card scope does not contain one requested Label.");
        }

        bool visible = false;
        double? left = null, top = null, width = null, height = null, hitX = null, hitY = null;
        bool admitted = false;
        if (list.TryGetCurrentRow(item, out _) && IsVisibleForTesting(row) &&
            coordinator.TryGetDisplayPlacement(row, out LogicalBounds rowBounds,
                out LogicalBounds rowClip, completedLayoutOnly: true, requireEnabled: false))
        {
            LogicalBounds rowVisible = rowBounds.Intersect(rowClip).Intersect(viewport);
            visible = rowVisible.Width > 0 && rowVisible.Height > 0;
            if (visible && label is null)
            {
                left = rowVisible.X;
                top = rowVisible.Y;
                width = rowVisible.Width;
                height = rowVisible.Height;
            }
            if (label is not null && coordinator.TryGetDisplayPlacement(label, out LogicalBounds labelBounds,
                    out LogicalBounds labelClip, completedLayoutOnly: true, requireEnabled: false))
            {
                LogicalBounds labelVisible = labelBounds.Intersect(labelClip).Intersect(rowVisible);
                left = labelVisible.X;
                top = labelVisible.Y;
                width = labelVisible.Width;
                height = labelVisible.Height;
                if (labelVisible.Width > 0 && labelVisible.Height > 0 && ControlEnabledState.IsEnabled(list) &&
                    ControlEnabledState.IsEnabled(row) && !inputBlocked &&
                    FindTestHit(coordinator, row, labelVisible, new TestingRequest(X: target.X, Y: target.Y)) is { } hit)
                {
                    hitX = hit.X;
                    hitY = hit.Y;
                    admitted = surfaceVisible && facts.HostAlive && facts.Active && !facts.NativeGestureActive &&
                        !facts.NativeInputBlocked && !coordinator.HasInputOwner;
                }
            }
        }

        var observedRow = new TestingListBoxRow(target.Index, rowIdentity,
            list.IsSelected(item), item.IsChecked,
            coordinator.IsFocusedControlForOwner(row), visible,
            label is null ? item.Text : label.Text,
            left, top, width, height, hitX, hitY);
        var state = new TestingListBoxState(TestingElementReader.TestingIdentity(list), list.AttachmentVersion,
            items.Count, Array.AsReadOnly(selectedIndexes), observedRow, admitted,
            admitted ? null : "The exact card Label does not have an admitted visible native hit.");
        return new TestingObservation("ok", window, element with
        {
            HitX = hitX,
            HitY = hitY,
            Left = left,
            Top = top,
            Width = width,
            Height = height,
            Visible = visible
        })
        {
            ListBoxProtocol = TestingProtocol.ListBoxProtocolName,
            ListBox = state,
            Wayland = wayland
        };

        TestingObservation ListBoxResult(string status, string detail) => new(status, window, element, detail)
        {
            ListBoxProtocol = TestingProtocol.ListBoxProtocolName,
            Wayland = wayland
        };
    }

    private static TestingObservation ObserveScopedLabel(TestingWindow window, TestingElement element,
        UiElement found, string? labelId, ControlCoordinator coordinator, LogicalBounds viewport,
        TestingWaylandObservation? wayland)
    {
        if (string.IsNullOrEmpty(labelId))
            return new TestingObservation("invalid", window, element, "A scoped Label ID is required.");
        string? scopeStatus = ResolveCardLabel(found, labelId, out Label? label);
        if (scopeStatus is not null)
            return new TestingObservation(scopeStatus, window, element,
                "The scope host's direct card instance does not contain one requested Label.")
            { ListBoxProtocol = TestingProtocol.ListBoxProtocolName, Wayland = wayland };
        if (!coordinator.TryGetDisplayPlacement(label!, out LogicalBounds bounds, out LogicalBounds clip,
                completedLayoutOnly: true, requireEnabled: false))
            return new TestingObservation("not-ready", window, element, "The scoped Label has no completed placement.")
            { ListBoxProtocol = TestingProtocol.ListBoxProtocolName, Wayland = wayland };
        LogicalBounds visible = bounds.Intersect(clip).Intersect(viewport);
        return new TestingObservation("ok", window, element)
        {
            ListBoxProtocol = TestingProtocol.ListBoxProtocolName,
            ScopedLabel = new TestingScopedLabelState(TestingElementReader.TestingIdentity(label!), visible.Width > 0 && visible.Height > 0,
                TestingElementReader.IsTestingElementFocused(label!, coordinator), label!.Text,
                visible.X, visible.Y, visible.Width, visible.Height),
            Wayland = wayland
        };
    }

    private static string? ResolveCardLabel(UiElement scopeHost, string labelId, out Label? label)
    {
        UiInstance[] instances = scopeHost.Children.OfType<UiInstance>().ToArray();
        if (instances.Length == 0)
        {
            label = null;
            return "missing";
        }
        if (instances.Length > 1)
        {
            label = null;
            return "ambiguous";
        }
        label = instances[0].Find<Label>(labelId);
        return label is null ? "missing" : null;
    }

    private static int IndexOfReference(IReadOnlyList<ListItem> items, ListItem target)
    {
        for (int index = 0; index < items.Count; index++)
            if (ReferenceEquals(items[index], target)) return index;
        return -1;
    }
}
