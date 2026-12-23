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
        TagEditor.ComponentRegistration,
        RatingControl.ComponentRegistration,
        AddressEditor.ComponentRegistration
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
            [.. Components.SelectMany(component => component.DefaultStyleSheets), LoadApplicationStyleSheet()])
    {
        _usesCompiledForm = !createInCSharp;
    }

    internal ComponentLayoutFormModel? Model { get; private set; }

    protected override IReadOnlyList<CompiledComponentRegistration> GetCompiledComponents() => Components;

    protected override void OnLoad(UiWindow window)
    {
        var model = new ComponentLayoutFormModel { IsOn = true, Score = 3 };
        Model = model;
        IndicatorButton indicator = GetControl<IndicatorButton>("indicator");
        GetControl<RatingControl>("rating-disabled").IsEnabled = false;
        if (_usesCompiledForm)
            Own(ComponentLayoutFormBindings.Attach(Instance, model));
        else
        {
            Own(UiBinding.BindTwoWay(indicator, IndicatorButton.IsOnProperty, model,
                ComponentLayoutFormModelBindings.IsOn));
            Own(UiBinding.BindTwoWay(GetControl<RatingControl>("rating"), RatingControl.ScoreProperty, model,
                ComponentLayoutFormModelBindings.Score));
        }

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
        var scroll = new ScrollPanel { Id = "component-scroll" };
        scroll.AddClass("component-scroll");
        var content = new UiElement { Tag = "div", Id = "component-content" };
        content.AddClass("component-content");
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
        var indicator = new IndicatorButton { Id = "indicator" };
        settings.AddChild(new Label { Id = "indicator-label", Text = "Indicator preference", Target = indicator });
        settings.AddChild(indicator);
        var rating = new RatingControl { Id = "rating" };
        rating.AddClass("rating-emphasis");
        settings.AddChild(new Label { Id = "rating-label", Text = "Work item rating", Target = rating });
        settings.AddChild(rating);
        var unreviewedRating = new RatingControl { Id = "rating-disabled", Maximum = 7 };
        settings.AddChild(new Label { Text = "Unreviewed", Target = unreviewedRating });
        settings.AddChild(unreviewedRating);

        var details = MakeColumn("details");
        var combo = new ComboBox(["Design", "Delivery", "Research"], "Design", suggestionsEnabled: true) { Id = "team" };
        details.AddChild(new Label { Id = "combo-label", Text = "Editable team", Target = combo });
        details.AddChild(combo);
        var address = new AddressEditor { Id = "address-editor" };
        details.AddChild(new Label { Id = "address-label", Text = "Address", Target = address });
        details.AddChild(address);
        grid.AddChild(settings);
        grid.AddChild(details);
        content.AddChild(header);
        content.AddChild(grid);
        var tagEditor = new TagEditor { Id = "tag-editor" };
        content.AddChild(new Label { Id = "tags-label", Text = "People on this work item", Target = tagEditor });
        content.AddChild(tagEditor);
        content.AddChild(new Label
        {
            Id = "status",
            Text = "The tag editor keeps each Remove button with its tag."
        });
        scroll.Content.AddChild(content);
        root.AddChild(scroll);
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

[GubbBindingsFor(typeof(ComponentLayoutFormModel))]
internal static partial class ComponentLayoutFormModelBindings { }

internal sealed class ComponentLayoutFormModel : INotifyPropertyChanged
{
    private bool _isOn;
    private int _score;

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

    public int Score
    {
        get => _score;
        set
        {
            if (_score == value) return;
            _score = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Score)));
        }
    }
}
