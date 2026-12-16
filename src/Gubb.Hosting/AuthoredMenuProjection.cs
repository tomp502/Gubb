using Gubb.Compilation;
using Gubb.Controls;

namespace Gubb.Hosting;

internal static class AuthoredMenuProjection
{
    internal static IReadOnlyList<UiMenuItem> CreateItems(IReadOnlyList<AuthoredMenuItem> items,
        Func<AuthoredMenuAction, UiMenuAction> createAction) =>
        Array.AsReadOnly(items.Select<AuthoredMenuItem, UiMenuItem>(item => item switch
        {
            AuthoredMenuAction action => createAction(action),
            AuthoredMenuSeparator => new UiMenuSeparator(),
            AuthoredMenuSubmenu submenu => new UiSubmenu(submenu.Label, true, CreateItems(submenu.Items, createAction)),
            _ => throw new InvalidDataException("Unknown authored menu item.")
        }).ToArray());

    internal static IReadOnlyList<UiMenuItem> CreateResolvedItems(IReadOnlyList<AuthoredMenuItem> items,
        Func<AuthoredMenuAction, UiMenuAction?> createAction)
    {
        var projected = new List<UiMenuItem>(items.Count);
        foreach (AuthoredMenuItem item in items)
        {
            switch (item)
            {
                case AuthoredMenuAction action:
                    if (createAction(action) is { } resolved) projected.Add(resolved);
                    break;
                case AuthoredMenuSeparator:
                    if (projected.Count != 0 && projected[^1] is not UiMenuSeparator)
                        projected.Add(new UiMenuSeparator());
                    break;
                case AuthoredMenuSubmenu submenu:
                    IReadOnlyList<UiMenuItem> children = CreateResolvedItems(submenu.Items, createAction);
                    if (children.Count != 0) projected.Add(new UiSubmenu(submenu.Label, true, children));
                    break;
                default:
                    throw new InvalidDataException("Unknown authored menu item.");
            }
        }

        if (projected.Count != 0 && projected[^1] is UiMenuSeparator) projected.RemoveAt(projected.Count - 1);
        return Array.AsReadOnly(projected.ToArray());
    }
}
