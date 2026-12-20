using System.Text.Json;
using Gubb.Controls;

namespace Gubb.Compilation;

/// <summary>Creates compiled property values for common form control models.</summary>
public static class FormControlModels
{
    /// <summary>Creates the compiled model property for a ListBox.</summary>
    public static CompiledPropertyValue ListBox(IReadOnlyList<string> items, int? selectedIndex = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count > ListBoxCompiledModel.MaximumItems)
            throw new InvalidDataException("The ListBox model contains too many items or a non-string item.");

        string[] snapshot = new string[items.Count];
        long totalTextLength = 0;
        for (int i = 0; i < snapshot.Length; i++)
        {
            string? item = items[i];
            if (item is null)
                throw new InvalidDataException("The ListBox model contains invalid item text.");

            totalTextLength += item.Length;
            if (totalTextLength > ListBoxCompiledModel.MaximumModelBytes)
                throw new InvalidDataException("ListBox model exceeds the compiled String byte limit.");
            if (!ListBoxCompiledModel.IsValidText(item))
                throw new InvalidDataException("The ListBox model contains invalid item text.");

            snapshot[i] = item;
        }

        string model = WriteListBoxModel(snapshot, selectedIndex);
        _ = ListBoxCompiledModel.Parse(model);
        return new CompiledPropertyValue("model", CompiledValue.From(model));
    }

    internal static string WriteListBoxModel(string[] items, int? selectedIndex) =>
        JsonSerializer.Serialize(new { items, selectedIndex });
}
