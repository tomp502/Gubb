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
            if (node is UiElement owner && owner.TryGetOwnedPartSelectorEnabled(element, out bool enabled) && !enabled)
                return false;
        return true;
    }
}
