using Gubb.Ui;

namespace Gubb.Controls;

internal static class ControlEnabledState
{
    internal static bool IsEnabled(UiElement element)
    {
        ArgumentNullException.ThrowIfNull(element);

        return element.IsEnabledForSelector;
    }

    internal static bool IsEnabledByDefault(UiElement element)
    {
        if (!element.IsEnabled) return false;

        for (UiNode? node = element.Parent; node is not null; node = node.Parent)
        {
            if (node is not UiElement owner) continue;
            if (owner.HasDisabledChildrenPolicy && (owner.IsDisposed || !owner.IsEnabled)) return false;
            if (owner.TryGetOwnedPartSelectorEnabled(element, out bool enabled) && !enabled) return false;
        }
        return true;
    }

    internal static bool AreParticipatingOwnersEnabled(UiElement element)
    {
        for (UiNode? node = element.Parent; node is not null; node = node.Parent)
            if (node is UiElement owner && owner.HasDisabledChildrenPolicy &&
                (owner.IsDisposed || !owner.IsEnabled)) return false;
        return true;
    }

    internal static void CollectDisabledOwnerDependencies(UiElement element, Action<UiElement> add)
    {
        for (UiNode? node = element.Parent; node is not null; node = node.Parent)
            if (node is UiElement owner && owner.HasDisabledChildrenPolicy) add(owner);
    }
}
