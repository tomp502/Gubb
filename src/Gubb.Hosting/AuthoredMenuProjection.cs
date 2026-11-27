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
}
