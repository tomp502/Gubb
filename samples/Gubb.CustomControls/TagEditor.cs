using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.CustomControls;

/// <summary>A small tag entry field whose tags wrap as complete groups.</summary>
[GubbComponent("example.tag-editor")]
[GubbMarkupName("html", "example-tag-editor")]
public sealed class TagEditor : UiElement
{
    private const int MaximumTagLength = 4096;

    private sealed record TagEntry(string Value, UiInstance Group);

    private static readonly Lazy<IReadOnlyList<StyleSheet>> StyleSheets =
        new(() => ComponentLibraryStyleSheets.Load(nameof(TagEditor)));
    private readonly TextBox _entry = new() { Id = "tag-entry" };
    private readonly Button _add = new("Add") { Id = "add-tag" };
    private readonly UiInstance _tags = new() { Tag = "div", Id = "tag-list" };
    private readonly List<TagEntry> _items = [];
    private int _nextTagId;

    public TagEditor()
    {
        SetComponentStyleSheets(StyleSheets.Value);
        Tag = "section";
        AddClass("tag-editor");
        DisablesChildrenWhenDisabled = true;

        var entry = new UiInstance { Tag = "div", Id = "tag-entry-row" };
        entry.AddClass("tag-editor-entry");
        entry.AddChild(_entry);
        entry.AddChild(_add);
        _tags.AddClass("tag-editor-tags");
        AddChild(entry);
        AddChild(_tags);
        _add.Click += OnAddClicked;
        _entry.Submitted += OnEntrySubmitted;
    }

    protected override Control? GetFocusTarget() => _entry;

    /// <summary>Gets the current tag values in their displayed order.</summary>
    public IReadOnlyList<string> Tags
    {
        get
        {
            VerifyOwnerThreadAccess();
            return Array.AsReadOnly(_items.Select(item => item.Value).ToArray());
        }
    }

    /// <summary>Adds a non-empty tag of at most 4096 UTF-16 units after trimming.</summary>
    /// <returns>Whether the tag was added.</returns>
    public bool AddTag(string value)
    {
        VerifyOwnerThreadAccess();
        ArgumentNullException.ThrowIfNull(value);
        value = value.Trim();
        if (value.Length == 0 || value.Length > MaximumTagLength) return false;

        string suffix = (++_nextTagId).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var group = new UiInstance { Tag = "div", Id = $"tag-{suffix}" };
        group.AddClass("tag-editor-tag");
        var caption = new Label { Id = $"tag-caption-{suffix}", Text = value };
        var remove = new Button("Remove") { Id = $"remove-tag-{suffix}" };
        remove.Click += (_, _) => RemoveTag(group);
        group.AddChild(caption);
        group.AddChild(remove);
        _tags.AddChild(group);
        _items.Add(new(value, group));
        TagsChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>Raised after an item is added or removed.</summary>
    public event EventHandler? TagsChanged;

    /// <summary>Gets the stylesheet used by this component's private layout.</summary>
    public static IReadOnlyList<StyleSheet> DefaultStyleSheets => StyleSheets.Value;

    /// <summary>Registers the component for compiled HTML forms.</summary>
    public static CompiledComponentRegistration ComponentRegistration { get; } = new(
        "example.tag-editor", static () => new TagEditor());

    private void OnAddClicked(object? sender, EventArgs args)
    {
        AddCurrentEntry();
    }

    private void OnEntrySubmitted(object? sender, TextBoxSubmittedEventArgs args) => AddCurrentEntry();

    private void AddCurrentEntry()
    {
        if (!AddTag(_entry.Text) || IsDisposed || _entry.IsDisposed) return;
        _entry.Text = string.Empty;
    }

    protected override void DisposeCore()
    {
        TagsChanged = null;
        base.DisposeCore();
    }

    private void RemoveTag(UiInstance group)
    {
        int index = _items.FindIndex(item => ReferenceEquals(item.Group, group));
        if (index < 0 || !_tags.RemoveChild(group)) return;
        _items.RemoveAt(index);
        group.Dispose();
        TagsChanged?.Invoke(this, EventArgs.Empty);
    }

}
