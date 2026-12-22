using System.ComponentModel;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.CustomControls;
using Gubb.Hosting;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.SearchField.Consumer;

internal abstract class ComponentLayoutFormBase : UiForm
{
    private static readonly IReadOnlyList<CompiledComponentRegistration> Components = Array.AsReadOnly(new[]
    {
        IndicatorButton.ComponentRegistration,
        TagEditor.ComponentRegistration
    });

    private readonly bool _usesCompiledForm;

    protected ComponentLayoutFormBase()
        : base("Gubb.SearchField.Consumer.ComponentLayoutForm.gubb",
            new UiWindowOptions("Responsive component form", 840, 560))
    {
        _usesCompiledForm = true;
    }

    protected ComponentLayoutFormBase(bool createInCSharp)
        : base(new UiWindowOptions("Responsive component form (C#)", 840, 560), CreateContent,
            [.. IndicatorButton.DefaultStyleSheets, .. TagEditor.DefaultStyleSheets, LoadApplicationStyleSheet()])
    {
        _usesCompiledForm = !createInCSharp;
    }

    internal ComponentLayoutFormModel? Model { get; private set; }

    protected override IReadOnlyList<CompiledComponentRegistration> GetCompiledComponents() => Components;

    protected override void OnLoad(UiWindow window)
    {
        var model = new ComponentLayoutFormModel { IsOn = true };
        Model = model;
        IndicatorButton indicator = GetControl<IndicatorButton>("indicator");
        if (_usesCompiledForm)
            Own(ComponentLayoutFormBindings.Attach(Instance, model));
        else
            Own(UiBinding.BindTwoWay(indicator, IndicatorButton.IsOnProperty, model, nameof(model.IsOn),
                static source => source.IsOn, static (source, value) => source.IsOn = value));

        TagEditor tags = GetControl<TagEditor>("tag-editor");
        tags.AddTag("Avery from the platform team");
        tags.AddTag("Morgan from design systems");
        tags.AddTag("Riley from customer research");

        IDisposable? testing = GubbTestHost.ConnectIfRequested(window);
        if (testing is not null) Own(testing);
    }

    private static UiInstance CreateContent()
    {
        var root = new UiInstance { Tag = "div", Id = "app" };
        root.AddClass("component-layout");
        var header = new UiElement { Tag = "div", Id = "header" };
        header.AddClass("component-header");
        header.AddChild(new Label
        {
            Id = "heading",
            Text = "Work item"
        });
        header.AddChild(new Label
        {
            Id = "header-note",
            Text = "This form keeps a long description and its controls readable while the window changes size, even when the available width is too small for the header and the rest of the form to remain on one line."
        });

        var grid = new UiElement { Tag = "div", Id = "sample-grid" };
        grid.AddClass("component-grid");
        var settings = MakeColumn("settings");
        settings.AddChild(new Label { Id = "indicator-label", Text = "Indicator preference" });
        settings.AddChild(new IndicatorButton { Id = "indicator" });

        var details = MakeColumn("details");
        details.AddChild(new Label { Id = "combo-label", Text = "Editable team" });
        details.AddChild(new ComboBox(["Design", "Delivery", "Research"], "Design", suggestionsEnabled: true)
        {
            Id = "team"
        });
        grid.AddChild(settings);
        grid.AddChild(details);
        root.AddChild(header);
        root.AddChild(grid);
        root.AddChild(new Label { Id = "tags-label", Text = "People on this work item" });
        root.AddChild(new TagEditor { Id = "tag-editor" });
        root.AddChild(new Label
        {
            Id = "status",
            Text = "The tag editor keeps each Remove button with its tag."
        });
        return root;
    }

    private static UiElement MakeColumn(string id)
    {
        var column = new UiElement { Tag = "section", Id = id };
        column.AddClass("component-column");
        return column;
    }

    private static StyleSheet LoadApplicationStyleSheet()
    {
        using Stream stream = typeof(ComponentLayoutFormBase).Assembly.GetManifestResourceStream(
            "Gubb.SearchField.Consumer.ComponentLayoutForm.gubb")
            ?? throw new InvalidOperationException("The compiled component layout form was not embedded.");
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault();
        foreach (CompiledComponentRegistration component in Components) registry.RegisterComponent(component);
        CompiledUiDescription description = CompiledUiCodec.Read(stream, registry);
        return CompiledUiLoader.LoadStyleSheet(description, registry);
    }
}

internal sealed class ComponentLayoutForm() : ComponentLayoutFormBase { }

internal sealed class ComponentLayoutCSharpForm() : ComponentLayoutFormBase(createInCSharp: true) { }

internal sealed class ComponentLayoutFormModel : INotifyPropertyChanged
{
    private bool _isOn;

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool IsOn
    {
        get => _isOn;
        set
        {
            if (_isOn == value) return;
            _isOn = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsOn)));
        }
    }
}
