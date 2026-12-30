using System.Collections.ObjectModel;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class CompiledLeafControlCoverageTests
{
    [Test]
    public void Compiled_listbox_round_trip_seeds_ordered_items_and_initial_selection()
    {
        CompiledUiDescription description = RoundTrip(new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", tag: "form", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("listbox", id: "targets", tag: "ul", properties:
                [new CompiledPropertyValue("model", CompiledValue.From(
                    "{\"items\":[\"Build\",\"Test\",\"Ship\"],\"selectedIndex\":1}"))])
        ]));

        using PreparedUi prepared = CompiledUiLoader.Prepare(description);
        ListBox list = UiNode.EnumerateAllElements(prepared.Instance).OfType<ListBox>().Single();
        Assert.That(list.Items.Select(item => item.Text), Is.EqualTo(new[] { "Build", "Test", "Ship" }));
        Assert.That(list.SelectedItem, Is.SameAs(list.Items[1]));
        Assert.That(list.SelectedItem!.Text, Is.EqualTo("Test"));
    }

    [Test]
    public void Compiled_listbox_rejects_selected_index_outside_item_range()
    {
        var description = new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", tag: "form", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("listbox", id: "targets", tag: "ul", properties:
                [new CompiledPropertyValue("model", CompiledValue.From(
                    "{\"items\":[\"Build\"],\"selectedIndex\":1}"))])
        ]);

        InvalidDataException error = Assert.Throws<InvalidDataException>(() => CompiledUiCodec.Write(Stream.Null, description))!;
        Assert.That(error.Message, Does.Contain("one valid String model"));
    }

    [Test]
    public void Compiled_listbox_template_resolves_before_rows_exist_and_registry_keys_are_ordinal()
    {
        CompiledUiTemplate template = CompiledUiLoader.LoadTemplate(new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", tag: "div", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("label", id: "name", tag: "label", properties:
                [new("text-field", CompiledValue.From("Name"))])
        ]));
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault()
            .RegisterTemplate("contacts.card", template);
        Assert.Throws<ArgumentException>(() => registry.RegisterTemplate("contacts.card", template));

        using PreparedUi prepared = CompiledUiLoader.Prepare(TemplateListDescription("Name"), registry: registry);
        ListBox list = UiNode.EnumerateAllElements(prepared.Instance).OfType<ListBox>().Single();
        Assert.That(list.Items, Is.Empty);
        var contacts = new ObservableCollection<string>();
        using ListBoxBinding<string> binding = UiBinding.BindTemplateItems(list, contacts,
            name => new Dictionary<string, string> { ["Name"] = name });
        contacts.Add("Ada");
        Assert.That(list.Items.Select(item => item.Text), Is.EqualTo(new[] { "Ada" }));

        InvalidDataException missingField = Assert.Throws<InvalidDataException>(() =>
            CompiledUiLoader.Prepare(TemplateListDescription("Missing"), registry: registry))!;
        Assert.That(missingField.Message, Does.Contain("contacts.card"));
    }

    [Test]
    public void Compiled_listbox_template_reports_missing_registration_and_rejects_interactive_template_when_empty()
    {
        InvalidDataException missing = Assert.Throws<InvalidDataException>(() =>
            CompiledUiLoader.Prepare(TemplateListDescription("Name")))!;
        Assert.That(missing.Message, Does.Contain("contacts"));
        Assert.That(missing.Message, Does.Contain("contacts.card"));

        CompiledUiTemplate interactive = CompiledUiLoader.LoadTemplate(new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", tag: "div", content: [CompiledContent.Child(1), CompiledContent.Child(2)]),
            new CompiledNodeDefinition("label", id: "name", tag: "label", properties:
                [new("text-field", CompiledValue.From("Name"))]),
            new CompiledNodeDefinition("button", id: "edit", tag: "button")
        ]));
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault()
            .RegisterTemplate("contacts.card", interactive);
        InvalidDataException error = Assert.Throws<InvalidDataException>(() =>
            CompiledUiLoader.Prepare(TemplateListDescription("Name"), registry: registry))!;
        Assert.That(error.Message, Does.Contain("contacts"));
        Assert.That(error.Message, Does.Contain("contacts.card"));
    }

    [Test]
    public void Compiled_template_resource_is_shared_by_list_and_host_and_applies_list_check_boxes()
    {
        const string resourceName = "Gubb.Tests.ContactCard.gubb";
        CompiledUiTemplate template = CompiledUiLoader.LoadTemplate(new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", tag: "div", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("label", id: "name", tag: "label", properties:
                [new("text-field", CompiledValue.From("Name"))])
        ]));
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault();
        registry.RegisterTemplateResource(resourceName, template);
        CompiledUiDescription description = ResourceTemplateHostDescription(resourceName);

        using PreparedUi prepared = CompiledUiLoader.Prepare(description, registry: registry);
        ListBox list = prepared.Instance.Find<ListBox>("contacts")!;
        UiElement details = prepared.Instance.Find<UiElement>("details")!;
        Assert.That(list.CheckBoxes, Is.True);
        Assert.That(list.AuthoredTemplateBinding!.Value.Template, Is.SameAs(template));
        Assert.That(CompiledUiLoader.GetAuthoredTemplate(details), Is.SameAs(template));

        var contacts = new ObservableCollection<string> { "Ada" };
        using ListBoxBinding<string> items = UiBinding.BindTemplateItems(list, contacts,
            name => new Dictionary<string, string> { ["Name"] = name });
        var selected = new SelectedTemplateText("Grace");
        using IDisposable detailBinding = UiBinding.BindTemplate(details, selected,
            nameof(selected.Value), model => model.Value,
            name => new Dictionary<string, string> { ["Name"] = name });
        UiInstance firstCard = (UiInstance)details.InternalChildren.Single();
        Assert.That(firstCard.Find<Label>("name")!.Text, Is.EqualTo("Grace"));

        selected.Value = "Lin";
        UiInstance replacementCard = (UiInstance)details.InternalChildren.Single();
        Assert.That(replacementCard, Is.Not.SameAs(firstCard));
        Assert.That(replacementCard.Find<Label>("name")!.Text, Is.EqualTo("Lin"));
        selected.Value = null;
        Assert.That(details.InternalChildren, Is.Empty);
    }

    [Test]
    public void Compiled_template_resource_rejects_missing_resource_before_creating_controls()
    {
        int factoryCalls = 0;
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault()
            .UseControlFactory<ListBox>("listbox", _ => { factoryCalls++; return new ListBox(); });
        CompiledUiDescription description = ResourceTemplateHostDescription("Gubb.Tests.Missing.gubb");

        InvalidDataException error = Assert.Throws<InvalidDataException>(() =>
            CompiledUiLoader.Prepare(description, registry: registry))!;

        Assert.That(error.Message, Does.Contain("Missing.gubb"));
        Assert.That(error.Message, Does.Contain("details"));
        Assert.That(factoryCalls, Is.Zero);
    }

    [Test]
    public void Compiled_data_only_component_resources_create_independent_owned_instances()
    {
        const string componentResource = "Gubb.Tests.SearchBox.gubb";
        const string staticResource = "Gubb.Tests.StaticNotice.gubb";
        CompiledUiTemplate component = CompiledUiLoader.LoadTemplate(new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", tag: "div", content: [CompiledContent.Child(1), CompiledContent.Child(2)]),
            new CompiledNodeDefinition("textbox", id: "query", tag: "input", properties:
            [
                new("component-property-value", CompiledValue.From("Text")),
                new("component-property-placeholder", CompiledValue.From("Placeholder"))
            ]),
            new CompiledNodeDefinition("button", id: "submit", tag: "button",
                properties: [new("component-action-click", CompiledValue.From("Search"))])
        ]));
        CompiledUiTemplate staticNotice = CompiledUiLoader.LoadTemplate(new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", tag: "div", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("label", id: "notice", tag: "label", content: [CompiledContent.TextRun("Ready")])
        ]));
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault();
        registry.RegisterTemplateResource(componentResource, component);
        registry.RegisterTemplateResource(staticResource, staticNotice);
        CompiledUiDescription hostDescription = RoundTrip(new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", tag: "form", content:
                [CompiledContent.Child(1), CompiledContent.Child(2), CompiledContent.Child(3)]),
            new CompiledNodeDefinition("element", id: "shipping", tag: "div",
                properties: [new("component-resource", CompiledValue.From(componentResource))]),
            new CompiledNodeDefinition("element", id: "billing", tag: "div",
                properties: [new("component-resource", CompiledValue.From(componentResource))]),
            new CompiledNodeDefinition("element", id: "notice", tag: "div",
                properties: [new("component-resource", CompiledValue.From(staticResource))])
        ]));

        PreparedUi prepared = CompiledUiLoader.Prepare(hostDescription, registry: registry);
        UiElement shipping = prepared.Instance.Find<UiElement>("shipping")!;
        UiElement billing = prepared.Instance.Find<UiElement>("billing")!;
        UiElement notice = prepared.Instance.Find<UiElement>("notice")!;
        UiInstance shippingScope = shipping.Children.OfType<UiInstance>().Single();
        UiInstance billingScope = billing.Children.OfType<UiInstance>().Single();
        UiInstance noticeScope = notice.Children.OfType<UiInstance>().Single();

        Assert.That(shippingScope, Is.Not.SameAs(billingScope));
        Assert.That(shippingScope.Find<TextBox>("query"), Is.Not.Null);
        Assert.That(billingScope.Find<TextBox>("query"), Is.Not.Null);
        Assert.That(noticeScope.Find<Label>("notice")!.Text, Is.EqualTo("Ready"));

        prepared.Dispose();

        Assert.That(shippingScope.IsDisposed, Is.True);
        Assert.That(billingScope.IsDisposed, Is.True);
        Assert.That(noticeScope.IsDisposed, Is.True);
    }

    [Test]
    public void Compiled_template_resource_rejects_blank_logical_name_before_creating_controls()
    {
        int factoryCalls = 0;
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault()
            .UseControlFactory<ListBox>("listbox", _ => { factoryCalls++; return new ListBox(); });

        InvalidDataException error = Assert.Throws<InvalidDataException>(() =>
            CompiledUiLoader.Prepare(ResourceTemplateHostDescription(" "), registry: registry))!;

        Assert.That(error.Message, Does.Contain("item-template-resource"));
        Assert.That(factoryCalls, Is.Zero);
    }

    private static CompiledUiDescription ResourceTemplateHostDescription(string resourceName) => new(
    [
        new CompiledNodeDefinition("element", tag: "form", content: [CompiledContent.Child(1), CompiledContent.Child(2)]),
        new CompiledNodeDefinition("element", id: "details", tag: "div", properties:
            [new("item-template-resource", CompiledValue.From(resourceName))]),
        new CompiledNodeDefinition("listbox", id: "contacts", tag: "ul", properties:
        [
            new("model", CompiledValue.From("{\"items\":[],\"selectedIndex\":null}")),
            new("item-template-resource", CompiledValue.From(resourceName)),
            new("item-text", CompiledValue.From("Name")),
            new("check-boxes", CompiledValue.From(true))
        ])
    ]);

    private sealed class SelectedTemplateText(string? value) : System.ComponentModel.INotifyPropertyChanged
    {
        private string? _value = value;
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
        public string? Value
        {
            get => _value;
            set
            {
                if (StringComparer.Ordinal.Equals(_value, value)) return;
                _value = value;
                PropertyChanged?.Invoke(this, new(nameof(Value)));
            }
        }
    }

    [Test]
    public void Compiled_listbox_template_rejects_a_factory_that_binds_it_during_preparation()
    {
        CompiledUiTemplate template = CompiledUiLoader.LoadTemplate(new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", tag: "div", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("label", id: "name", tag: "label", properties:
                [new("text-field", CompiledValue.From("Name"))])
        ]));
        ListBox? createdList = null;
        ListBoxBinding<string>? lateBinding = null;
        var emptyContacts = new ObservableCollection<string>();
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault()
            .RegisterTemplate("contacts.card", template)
            .UseControlFactory<ListBox>("listbox", _ => createdList = new ListBox())
            .UseControlFactory<Rating>("rating", _ =>
            {
                lateBinding = UiBinding.BindTemplateItems(createdList!, emptyContacts,
                    name => new Dictionary<string, string> { ["Name"] = name });
                return new Rating();
            });
        var description = new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", tag: "form", content: [CompiledContent.Child(1), CompiledContent.Child(2)]),
            new CompiledNodeDefinition("listbox", id: "contacts", tag: "ul", properties:
            [
                new("model", CompiledValue.From("{\"items\":[],\"selectedIndex\":null}")),
                new("item-template", CompiledValue.From("contacts.card")),
                new("item-text", CompiledValue.From("Name"))
            ]),
            new CompiledNodeDefinition("rating", id: "trigger", tag: "div")
        ]);

        try
        {
            InvalidDataException error = Assert.Throws<InvalidDataException>(() =>
                CompiledUiLoader.Prepare(description, registry: registry))!;
            Assert.That(error.Message, Does.Contain("contacts"));
            Assert.That(error.Message, Does.Contain("contacts.card"));
        }
        finally
        {
            lateBinding?.Dispose();
        }
    }

    private static CompiledUiDescription TemplateListDescription(string primaryField) => new(
    [
        new CompiledNodeDefinition("element", tag: "form", content: [CompiledContent.Child(1)]),
        new CompiledNodeDefinition("listbox", id: "contacts", tag: "ul", properties:
        [
            new("model", CompiledValue.From("{\"items\":[],\"selectedIndex\":null}")),
            new("item-template", CompiledValue.From("contacts.card")),
            new("item-text", CompiledValue.From(primaryField))
        ])
    ]);

    [TestCase(true)]
    [TestCase(false)]
    public void Compiled_rating_applies_maximum_before_value_for_stock_and_derived_factories(bool valueFirst)
    {
        CompiledUiDescription description = valueFirst
            ? RatingDescription(new("value", CompiledValue.From(7d)), new("maximum", CompiledValue.From(10d)))
            : RatingDescription(new("maximum", CompiledValue.From(10d)), new("value", CompiledValue.From(7d)));

        using (PreparedUi prepared = CompiledUiLoader.Prepare(description))
        {
            Rating rating = prepared.Instance.Find<Rating>("score")!;
            Assert.That((rating.Value, rating.Maximum), Is.EqualTo((7, 10)));
        }

        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault()
            .UseControlFactory<DerivedRating>("rating", _ => new DerivedRating());
        using PreparedUi derived = CompiledUiLoader.Prepare(description, registry: registry);
        DerivedRating derivedRating = derived.Instance.Find<DerivedRating>("score")!;
        Assert.That((derivedRating.Value, derivedRating.Maximum), Is.EqualTo((7, 10)));
    }

    [Test]
    public void Compiled_rating_preserves_factory_defaults_and_clamps_authored_values()
    {
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault()
            .UseControlFactory<DerivedRating>("rating", _ => new DerivedRating(10, 7));

        using PreparedUi omitted = CompiledUiLoader.Prepare(RatingDescription(), registry: registry);
        DerivedRating omittedRating = omitted.Instance.Find<DerivedRating>("score")!;
        Assert.That((omittedRating.Value, omittedRating.Maximum), Is.EqualTo((7, 10)),
            "Omitted metadata must leave the derived factory's own values alone.");

        using PreparedUi maximumOnly = CompiledUiLoader.Prepare(RatingDescription(
            new CompiledPropertyValue("maximum", CompiledValue.From(12d))), registry: registry);
        DerivedRating maximumOnlyRating = maximumOnly.Instance.Find<DerivedRating>("score")!;
        Assert.That((maximumOnlyRating.Value, maximumOnlyRating.Maximum), Is.EqualTo((7, 12)),
            "An omitted score must retain the factory's score while applying the authored maximum.");

        using PreparedUi explicitZero = CompiledUiLoader.Prepare(RatingDescription(
            new CompiledPropertyValue("value", CompiledValue.From(0d))), registry: registry);
        DerivedRating explicitZeroRating = explicitZero.Instance.Find<DerivedRating>("score")!;
        Assert.That((explicitZeroRating.Value, explicitZeroRating.Maximum), Is.EqualTo((0, 10)),
            "An explicit zero score must be applied without replacing the factory's maximum.");

        using PreparedUi smallerMaximum = CompiledUiLoader.Prepare(RatingDescription(
            new CompiledPropertyValue("maximum", CompiledValue.From(3d))), registry: registry);
        DerivedRating smallerMaximumRating = smallerMaximum.Instance.Find<DerivedRating>("score")!;
        Assert.That((smallerMaximumRating.Value, smallerMaximumRating.Maximum), Is.EqualTo((3, 3)),
            "A maximum below the authored score must clamp through Rating's ordinary setters.");
    }

    [Test]
    public void Compiled_rating_stops_after_a_clamp_notification_reparents_the_factory_control()
    {
        var newParent = new UiElement();
        DerivedRating? rating = null;
        var notifications = new List<int>();
        try
        {
            CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault()
                .UseControlFactory<DerivedRating>("rating", _ =>
                {
                    var created = new DerivedRating(10, 7);
                    rating = created;
                    created.ValueChanged += (_, args) =>
                    {
                        notifications.Add(args.Value);
                        if (notifications.Count == 1)
                            newParent.AddChild(created);
                    };
                    return created;
                });

            CompiledUiDescription description = RatingDescription(
                new("value", CompiledValue.From(1d)),
                new("maximum", CompiledValue.From(3d)));

            Assert.Throws<InvalidOperationException>(() =>
                CompiledUiLoader.Prepare(description, registry: registry));

            Assert.That(rating, Is.Not.Null);
            Assert.That(rating!.Parent, Is.SameAs(newParent));
            Assert.That(newParent.Children, Does.Contain(rating));
            Assert.That(rating.IsDisposed, Is.False);
            Assert.That((rating.Value, rating.Maximum), Is.EqualTo((3, 3)));
            Assert.That(notifications, Is.EqualTo(new[] { 3 }));
        }
        finally
        {
            newParent.Dispose();
        }
    }

    private static CompiledUiDescription RatingDescription(params CompiledPropertyValue[] properties) => RoundTrip(
        new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", tag: "form", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("rating", id: "score", tag: "div", properties: properties)
        ]));

    [Test]
    public void Compiled_label_for_can_target_a_rating()
    {
        CompiledUiDescription description = RoundTrip(new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", tag: "form", content:
                [CompiledContent.Child(1), CompiledContent.Child(2)]),
            new CompiledNodeDefinition("label", id: "score-label", tag: "label",
                properties: [new("label-for", CompiledValue.From("score"))], content: [CompiledContent.TextRun("Score")]),
            new CompiledNodeDefinition("rating", id: "score", tag: "div")
        ]));

        using PreparedUi prepared = CompiledUiLoader.Prepare(description);

        Label label = prepared.Instance.Find<Label>("score-label")!;
        Rating rating = prepared.Instance.Find<Rating>("score")!;
        Assert.That(label.Target, Is.SameAs(rating));
    }

    [Test]
    public void Compiled_rating_leaf_is_rejected_before_its_factory_runs()
    {
        int factoryCalls = 0;
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault()
            .UseControlFactory<DerivedRating>("rating", _ =>
            {
                factoryCalls++;
                return new DerivedRating();
            });
        var description = new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", tag: "form", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("rating", id: "score", tag: "div", content: [new CompiledContent.Text("not a leaf")])
        ]);

        InvalidDataException error = Assert.Throws<InvalidDataException>(() =>
            CompiledUiLoader.Prepare(description, registry: registry))!;

        Assert.That(error.Message, Is.EqualTo("A rating cannot contain content."));
        Assert.That(factoryCalls, Is.Zero);
    }

    [Test]
    public void Compiled_autofocus_uses_range_slider_and_split_button_primary_targets()
    {
        CompiledUiDescription rangeDescription = RoundTrip(new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", tag: "form", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("rangeslider", id: "range", tag: "div", properties:
                [new("autofocus", CompiledValue.From("autofocus"))])
        ]));
        using PreparedUi rangePrepared = CompiledUiLoader.Prepare(rangeDescription);
        RangeSlider range = rangePrepared.Instance.Find<RangeSlider>("range")!;
        Assert.That(rangePrepared.InitialFocusTarget, Is.SameAs(range));

        CompiledUiDescription splitDescription = RoundTrip(new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", tag: "form", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("splitbutton", id: "save", tag: "button", properties:
                [new("autofocus", CompiledValue.From("autofocus"))])
        ]));
        using PreparedUi splitPrepared = CompiledUiLoader.Prepare(splitDescription);
        SplitButton split = splitPrepared.Instance.Find<SplitButton>("save")!;
        Assert.That(splitPrepared.InitialFocusTarget, Is.SameAs(split.PrimaryButton));

        CompiledUiDescription disabledSplitDescription = RoundTrip(new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", tag: "form", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("splitbutton", id: "save", tag: "button", properties:
            [
                new("is-enabled", CompiledValue.From(false)),
                new("autofocus", CompiledValue.From("autofocus"))
            ])
        ]));
        using PreparedUi disabledPrepared = CompiledUiLoader.Prepare(disabledSplitDescription);
        SplitButton disabled = disabledPrepared.Instance.Find<SplitButton>("save")!;
        Assert.That(disabled.IsEnabled, Is.False);
        Assert.That(disabledPrepared.InitialFocusTarget, Is.Null);
    }

    [Test]
    public void Generated_binding_capture_tracks_same_object_membership_in_attached_form()
    {
        using var root = new UiRoot();
        var form = new UiInstance { Id = "form" };
        var target = new Label { Id = "caption" };
        form.AddChild(target);
        root.AddChild(form);
        using var coordinator = new ControlCoordinator(root, static () => { });

        GeneratedBindingCapture capture = GeneratedBindingCapture.Capture(form, target, "caption");
        Assert.That(capture.IsCurrent(form, target), Is.True);

        Assert.That(form.RemoveChild(target), Is.True);
        Assert.That(capture.IsCurrent(form, target), Is.False);

        form.AddChild(target);

        Assert.That(capture.IsCurrent(form, target), Is.True);
    }

    [Test]
    public void Compiled_colourfield_round_trip_keeps_raw_text_preview_and_editable_part()
    {
        CompiledUiDescription description = RoundTrip(new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", tag: "form", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("colourfield", id: "accent", tag: "div", classes: ["input"], properties:
                [new CompiledPropertyValue("text", CompiledValue.From("  #12aBef  "))])
        ]));

        using PreparedUi prepared = CompiledUiLoader.Prepare(description);
        ColourField field = UiNode.EnumerateAllElements(prepared.Instance).OfType<ColourField>().Single();
        Assert.That(field.Editor.Text, Is.EqualTo("  #12aBef  "));
        Assert.That(field.Editor.Parent, Is.SameAs(field));
        Assert.That(field.Swatch.Parent, Is.SameAs(field));
        Assert.That(field.Children, Is.EqualTo(new UiNode[] { field.Editor, field.Swatch }));
        Assert.That(field.Swatch.LocalStyle.TryGet(StyleProperties.BackgroundColor, out RgbaColor? preview), Is.True);
        Assert.That(preview, Is.EqualTo(new RgbaColor(18, 171, 239, 255)));
    }

    [Test]
    public void Compiled_colourfield_rejects_authored_child_content()
    {
        var description = new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", tag: "form", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("colourfield", id: "accent", tag: "div", content: [CompiledContent.Child(2)]),
            new CompiledNodeDefinition("element", tag: "div")
        ]);

        InvalidDataException error = Assert.Throws<InvalidDataException>(() => CompiledUiCodec.Write(Stream.Null, description))!;
        Assert.That(error.Message, Does.Contain("no content or events"));
    }

    [Test]
    public void Compiled_scrollpanel_loads_height_structure_and_clamped_vertical_range()
    {
        CompiledUiDescription description = RoundTrip(new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", tag: "form", inlineStyle:
                [new CompiledStyleValue("display", StyleKeyword.Value, CompiledValue.From("block"))],
                content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("scrollpanel", id: "results", tag: "div",
                properties: [new CompiledPropertyValue("viewport-height", CompiledValue.From(80d))],
                content: [CompiledContent.Child(2)]),
            new CompiledNodeDefinition("element", id: "long-content", tag: "div", inlineStyle:
                [new CompiledStyleValue("height", StyleKeyword.Value, CompiledValue.From(LayoutLength.Pixels(200)))])
        ]));
        using PreparedUi prepared = CompiledUiLoader.Prepare(description);
        var hostRoot = new UiRoot();
        hostRoot.AddChild(prepared.Instance);
        using var coordinator = new ControlCoordinator(hostRoot, static () => { });
        var viewport = new LogicalBounds(0, 0, 320, 160);
        coordinator.Update(viewport);

        ScrollPanel panel = UiNode.EnumerateAllElements(hostRoot).OfType<ScrollPanel>().Single();
        UiElement content = UiNode.EnumerateAllElements(hostRoot).Single(element => element.Id == "long-content");
        Assert.That(panel.ViewportHeight, Is.EqualTo(80));
        Assert.That(panel.Content.Children, Is.EqualTo(new[] { content }));
        Assert.That(content.Parent, Is.SameAs(panel.Content));
        Assert.That(panel.Viewport.Parent?.Parent, Is.SameAs(panel));
        Assert.That(panel.VerticalScrollBar.Viewport, Is.SameAs(panel.Viewport));
        Assert.That(panel.Viewport.ScrollOffsetX, Is.Zero);
        panel.Viewport.ScrollTo(0, 500);
        coordinator.Update(viewport);
        Assert.That(panel.Viewport.ScrollOffsetY, Is.EqualTo(120));
        Assert.That(hostRoot.TryGetLayoutBounds(panel.Viewport, out LayoutBox viewportBox), Is.True);
        Assert.That(viewportBox.BorderBox.Height, Is.EqualTo(80));
    }

    [Test]
    public void Compiled_scrollpanel_horizontal_option_uses_the_same_viewport_for_both_bars()
    {
        CompiledUiDescription description = RoundTrip(new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", tag: "form", inlineStyle:
                [new CompiledStyleValue("display", StyleKeyword.Value, CompiledValue.From("block"))],
                content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("scrollpanel", id: "results", tag: "div",
                properties:
                [
                    new CompiledPropertyValue("horizontal-scroll-bar", CompiledValue.From(true)),
                    new CompiledPropertyValue("viewport-height", CompiledValue.From(80d))
                ],
                content: [CompiledContent.Child(2)]),
            new CompiledNodeDefinition("element", id: "long-content", tag: "div", inlineStyle:
            [
                new CompiledStyleValue("width", StyleKeyword.Value, CompiledValue.From(LayoutLength.Pixels(600))),
                new CompiledStyleValue("height", StyleKeyword.Value, CompiledValue.From(LayoutLength.Pixels(240)))
            ])
        ]));

        using PreparedUi prepared = CompiledUiLoader.Prepare(description);
        ScrollPanel panel = prepared.Instance.Find<ScrollPanel>("results")!;
        Assert.That(panel.HorizontalScrollBar, Is.Not.Null);
        Assert.That(panel.HorizontalScrollBar!.HasCompiledTarget(panel.Viewport, ScrollBarOrientation.Horizontal), Is.True);
        Assert.That(panel.VerticalScrollBar.HasCompiledTarget(panel.Viewport, ScrollBarOrientation.Vertical), Is.True);

        var hostRoot = new UiRoot();
        hostRoot.AddChild(prepared.Instance);
        using var coordinator = new ControlCoordinator(hostRoot, static () => { });
        LogicalBounds hostBounds = new(0, 0, 320, 160);
        coordinator.Update(hostBounds);
        panel.Viewport.ScrollTo(600, 240);
        coordinator.Update(hostBounds);

        Assert.That(panel.Viewport.ScrollOffsetX, Is.GreaterThan(0));
        Assert.That(panel.Viewport.ScrollOffsetY, Is.GreaterThan(0));
        Assert.That(panel.Viewport.ScrollOffsetX, Is.LessThan(600));
        Assert.That(panel.Viewport.ScrollOffsetY, Is.LessThan(240));

        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault()
            .UseControlFactory<DerivedScrollPanel>("scrollpanel", construction => new DerivedScrollPanel(construction));
        using PreparedUi derived = CompiledUiLoader.Prepare(description, registry: registry);
        DerivedScrollPanel derivedPanel = derived.Instance.Find<DerivedScrollPanel>("results")!;
        Assert.That(derivedPanel.HorizontalScrollBar, Is.Not.Null);
        Assert.That(derivedPanel.HorizontalScrollBar!.HasCompiledTarget(derivedPanel.Viewport, ScrollBarOrientation.Horizontal), Is.True);
    }

    [Test]
    public void Compiled_scrollbar_retires_a_factory_result_with_a_disposed_viewport_and_allows_retry()
    {
        ScrollViewport? compiledViewport = null;
        using var wrongLiveViewport = new ScrollViewport();
        var disposedViewport = new ScrollViewport();
        disposedViewport.Dispose();
        FactoryScrollBar? returnedBar = null;
        int factoryAttempt = 0;
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault()
            .UseControlFactory<ScrollViewport>("scrollviewport", _ => compiledViewport = new ScrollViewport())
            .UseControlFactory<FactoryScrollBar>("scrollbar", construction =>
                returnedBar = factoryAttempt switch
                {
                    0 => new FactoryScrollBar(wrongLiveViewport),
                    1 => new FactoryScrollBar(disposedViewport),
                    _ => new FactoryScrollBar(construction)
                });
        CompiledUiDescription description = RoundTrip(new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", tag: "form", content:
                [CompiledContent.Child(1), CompiledContent.Child(3)]),
            new CompiledNodeDefinition("scrollviewport", id: "expected", tag: "div", content:
                [CompiledContent.Child(2)]),
            new CompiledNodeDefinition("element", tag: "div"),
            new CompiledNodeDefinition("element", tag: "div", content: [CompiledContent.Child(4)]),
            new CompiledNodeDefinition("scrollbar", id: "bar", tag: "div", properties:
                [new("viewport-id", CompiledValue.From("expected")), new("orientation", CompiledValue.From("vertical"))])
        ]));

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() =>
            CompiledUiLoader.Prepare(description, registry: registry))!;
        Assert.That(error.Message, Does.Contain("bound to the expected fresh viewport and orientation"));
        Assert.That(returnedBar, Is.Not.Null);
        Assert.That(returnedBar!.IsDisposed, Is.True);
        Assert.That(wrongLiveViewport.IsDisposed, Is.False);

        factoryAttempt = 1;
        error = Assert.Throws<InvalidOperationException>(() =>
            CompiledUiLoader.Prepare(description, registry: registry))!;
        Assert.That(error.Message, Does.Contain("bound to the expected fresh viewport and orientation"));
        Assert.That(returnedBar, Is.Not.Null);
        Assert.That(returnedBar!.IsDisposed, Is.True);
        Assert.That(wrongLiveViewport.IsDisposed, Is.False);

        factoryAttempt = 2;
        using PreparedUi prepared = CompiledUiLoader.Prepare(description, registry: registry);
        ScrollBar loadedBar = UiNode.EnumerateAllElements(prepared.Instance).OfType<ScrollBar>().Single();
        Assert.That(loadedBar.Viewport, Is.SameAs(compiledViewport));
        Assert.That(loadedBar.Orientation, Is.EqualTo(ScrollBarOrientation.Vertical));
        Assert.That(wrongLiveViewport.IsDisposed, Is.False);
    }

    [Test]
    public void Guide_csharp_scrollviewport_example_scrolls_to_both_document_edges_and_back()
    {
        using var root = new UiRoot();
        root.SetThemeStyleSheets([]);

        var row = new UiElement();
        row.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        row.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        row.LocalStyle.Set(LayoutProperties.Gap, 4d);
        row.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(160));

        var wrapper = GuideBlock(width: 280, height: 160);
        wrapper.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(280));
        var viewport = new ScrollViewport();
        viewport.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        viewport.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(160));
        viewport.LocalStyle.Set(LayoutProperties.OverflowX, OverflowMode.Auto);
        viewport.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);

        var content = GuideBlock();
        var document = GuideBlock(width: 360, height: 360);
        var line = new Label { Id = "log-line", Text = "Build log" };
        line.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        document.AddChild(line);
        content.AddChild(document);
        viewport.AddChild(content);

        var bar = new ScrollBar(viewport) { Id = "bar" };
        bar.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(14));
        bar.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(14));
        bar.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(160));
        row.AddChild(bar);
        wrapper.AddChild(viewport);
        row.AddChild(wrapper);
        root.AddChild(row);

        using var coordinator = new ControlCoordinator(root, static () => { },
            measureText: static (text, family, size, wrap, weight, identity, _, _) =>
                new TextContentMetrics(text.Length * size * 0.5, text.Length * size * 0.5, size * 1.2));
        var bounds = new LogicalBounds(0, 0, 564, 160);
        coordinator.Update(bounds);

        viewport.ScrollTo(double.MaxValue, double.MaxValue);
        coordinator.Update(bounds);
        Assert.That((viewport.ScrollOffsetX, viewport.ScrollOffsetY), Is.EqualTo((80d, 200d)));

        viewport.ScrollTo(0, 0);
        coordinator.Update(bounds);
        Assert.That((viewport.ScrollOffsetX, viewport.ScrollOffsetY), Is.EqualTo((0d, 0d)));
        Assert.That(root.TryGetLayoutBounds(line, out _), Is.True);
    }

    [Test]
    public void ScrollViewport_reports_only_changed_completed_state_and_supports_application_following()
    {
        var root = new UiRoot();
        var viewport = new ScrollViewport();
        viewport.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        viewport.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(80));
        var content = GuideBlock();
        var document = GuideBlock(height: 200);
        content.AddChild(document);
        viewport.AddChild(content);
        root.AddChild(viewport);
        using var coordinator = new ControlCoordinator(root, static () => { });
        var bounds = new LogicalBounds(0, 0, 320, 160);
        var changes = new List<ScrollViewportChangedEventArgs>();
        int followRequests = 0;
        viewport.ScrollChanged += (_, args) =>
        {
            changes.Add(args);
            if (args.Previous.ViewportHeight > 0 &&
                args.Previous.OffsetY == args.Previous.MaximumScrollOffsetY &&
                args.Current.MaximumScrollOffsetY > args.Previous.MaximumScrollOffsetY)
            {
                followRequests++;
                viewport.ScrollTo(args.Current.MaximumScrollOffsetY);
            }
        };

        coordinator.Update(bounds);
        Assert.That((viewport.ViewportWidth, viewport.ViewportHeight), Is.EqualTo((320d, 80d)));
        Assert.That((viewport.MaximumScrollOffsetX, viewport.MaximumScrollOffsetY), Is.EqualTo((0d, 120d)));
        Assert.That(changes, Has.Count.EqualTo(1));
        Assert.That(changes[0].Previous, Is.EqualTo(default(ScrollViewportState)));
        Assert.That(changes[0].Current, Is.EqualTo(new ScrollViewportState(0, 0, 320, 80, 0, 120)));

        coordinator.Update(bounds);
        Assert.That(changes, Has.Count.EqualTo(1), "An unchanged completed layout does not notify subscribers.");

        content.LocalStyle.Set(LayoutProperties.MarginLeft, 0d);
        coordinator.Update(bounds);
        Assert.That(changes, Has.Count.EqualTo(1), "A layout recalculation with the same viewport state does not notify subscribers.");

        viewport.ScrollTo(viewport.MaximumScrollOffsetY);
        coordinator.Update(bounds);
        Assert.That(viewport.ScrollOffsetY, Is.EqualTo(120));

        document.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(260));
        coordinator.Update(bounds);
        Assert.That(followRequests, Is.EqualTo(1), "The handler can follow new output only when it was already at the old end.");
        Assert.That(changes[^1].Previous.OffsetY, Is.EqualTo(120));
        Assert.That(changes[^1].Previous.MaximumScrollOffsetY, Is.EqualTo(120));
        Assert.That(changes[^1].Current.MaximumScrollOffsetY, Is.EqualTo(180));
        Assert.That(viewport.ScrollOffsetY, Is.EqualTo(120), "A handler's new request is not reported as completed in the same event.");

        coordinator.Update(bounds);
        Assert.That(viewport.ScrollOffsetY, Is.EqualTo(180));

        viewport.ScrollTo(40);
        coordinator.Update(bounds);
        document.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(300));
        coordinator.Update(bounds);
        Assert.That(followRequests, Is.EqualTo(1), "A reader above the old end stays at the same offset when content grows.");
        Assert.That(viewport.ScrollOffsetY, Is.EqualTo(40));
        Assert.That(viewport.MaximumScrollOffsetY, Is.EqualTo(220));

        viewport.ScrollTo(220);
        coordinator.Update(bounds);
        viewport.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(160));
        coordinator.Update(bounds);
        Assert.That(viewport.ScrollOffsetY, Is.EqualTo(140));
        Assert.That(changes[^1].Previous.MaximumScrollOffsetY, Is.EqualTo(220));
        Assert.That(changes[^1].Current.MaximumScrollOffsetY, Is.EqualTo(140));

        int beforeFailedLayout = changes.Count;
        viewport.AddChild(GuideBlock());
        Assert.Throws<LayoutValidationException>(() => coordinator.Update(bounds));
        Assert.That(changes, Has.Count.EqualTo(beforeFailedLayout));
        Assert.That(viewport.ScrollOffsetY, Is.EqualTo(140));

        viewport.RemoveChild(viewport.Children[^1]);
        coordinator.Update(bounds);
        Assert.That(changes, Has.Count.EqualTo(beforeFailedLayout), "A recovered layout with the same scroll facts does not notify.");
    }

    [Test]
    public void ScrollViewport_nested_layout_from_changed_callback_keeps_its_commit_after_callback_failure()
    {
        var root = new UiRoot();
        var viewport = new ScrollViewport();
        viewport.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        viewport.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(80));
        var content = GuideBlock();
        var document = GuideBlock(height: 200);
        content.AddChild(document);
        viewport.AddChild(content);
        root.AddChild(viewport);
        using var coordinator = new ControlCoordinator(root, static () => { });
        var bounds = new LogicalBounds(0, 0, 320, 160);
        coordinator.Update(bounds);
        viewport.ScrollTo(viewport.MaximumScrollOffsetY);
        coordinator.Update(bounds);

        var changes = new List<ScrollViewportChangedEventArgs>();
        var sentinel = new InvalidOperationException("Application listener failed after its nested layout.");
        viewport.ScrollChanged += (_, args) =>
        {
            changes.Add(args);
            if (changes.Count != 1) return;

            viewport.ScrollTo(150);
            root.UpdateLayout();
            throw sentinel;
        };

        document.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(260));
        InvalidOperationException thrown = Assert.Throws<InvalidOperationException>(() => coordinator.Update(bounds))!;

        Assert.That(thrown, Is.SameAs(sentinel));
        Assert.That(changes, Has.Count.EqualTo(2));
        Assert.That(changes[0].Previous,
            Is.EqualTo(new ScrollViewportState(0, 120, 320, 80, 0, 120)));
        Assert.That(changes[0].Current,
            Is.EqualTo(new ScrollViewportState(0, 120, 320, 80, 0, 180)));
        Assert.That(changes[1].Previous, Is.EqualTo(changes[0].Current));
        Assert.That(changes[1].Current,
            Is.EqualTo(new ScrollViewportState(0, 150, 320, 80, 0, 180)));
        Assert.That(viewport.ScrollOffsetY, Is.EqualTo(150));
        Assert.That(viewport.MaximumScrollOffsetY, Is.EqualTo(180));

        viewport.ScrollTo(160);
        coordinator.Update(bounds);

        Assert.That(changes, Has.Count.EqualTo(3));
        Assert.That(changes[2].Previous, Is.EqualTo(changes[1].Current));
        Assert.That(changes[2].Current,
            Is.EqualTo(new ScrollViewportState(0, 160, 320, 80, 0, 180)));
        Assert.That(viewport.ScrollOffsetY, Is.EqualTo(160));
    }

    private static UiElement GuideBlock(double? width = null, double? height = null)
    {
        var element = new UiElement();
        element.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        if (width.HasValue) element.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width.Value));
        if (height.HasValue) element.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height.Value));
        return element;
    }

    [Test]
    public void Compiled_scrollpanel_rejects_non_positive_viewport_height()
    {
        var description = new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", tag: "form", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("scrollpanel", id: "results", tag: "div",
                properties: [new CompiledPropertyValue("viewport-height", CompiledValue.From(0d))])
        ]);

        InvalidDataException error = Assert.Throws<InvalidDataException>(() => CompiledUiCodec.Write(Stream.Null, description))!;
        Assert.That(error.Message, Does.Contain("viewport-height"));
        Assert.That(error.Message, Does.Contain("finite positive Number"));
    }

    [Test]
    public void Compiled_scrollpanel_rejects_invalid_property_records()
    {
        static CompiledUiDescription ScrollPanelWith(params CompiledPropertyValue[] properties) => new(
        [
            new CompiledNodeDefinition("element", tag: "form", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("scrollpanel", id: "results", tag: "div", properties: properties)
        ]);

        CompiledUiDescription[] invalidDescriptions =
        [
            ScrollPanelWith(new CompiledPropertyValue("other", CompiledValue.From(true))),
            ScrollPanelWith(new CompiledPropertyValue[] { null! }),
            ScrollPanelWith(new CompiledPropertyValue("viewport-height", CompiledValue.From("120"))),
            ScrollPanelWith(new CompiledPropertyValue("viewport-height", new CompiledValue(CompiledValueKind.Number, "120"))),
            ScrollPanelWith(new CompiledPropertyValue("viewport-height", CompiledValue.From(double.PositiveInfinity))),
            ScrollPanelWith(new CompiledPropertyValue("horizontal-scroll-bar", CompiledValue.From(1d))),
            ScrollPanelWith(new CompiledPropertyValue("horizontal-scroll-bar", new CompiledValue(CompiledValueKind.Boolean, "true"))),
            ScrollPanelWith(new CompiledPropertyValue("horizontal-scroll-bar", new CompiledValue(CompiledValueKind.Boolean, null))),
            ScrollPanelWith(
                new CompiledPropertyValue("horizontal-scroll-bar", CompiledValue.From(false)),
                new CompiledPropertyValue("horizontal-scroll-bar", CompiledValue.From(false)))
        ];

        foreach (CompiledUiDescription description in invalidDescriptions)
            Assert.Throws<InvalidDataException>(() => CompiledUiCodec.Write(Stream.Null, description));
    }

    private static CompiledUiDescription RoundTrip(CompiledUiDescription description)
    {
        using var stream = new MemoryStream();
        CompiledUiCodec.Write(stream, description);
        stream.Position = 0;
        return CompiledUiCodec.Read(stream);
    }

    private sealed class DerivedRating : Rating
    {
        internal DerivedRating(int maximum = 5, int value = 0)
        {
            Maximum = maximum;
            Value = value;
        }
    }

    private sealed class DerivedScrollPanel(CompiledControlConstruction construction) : ScrollPanel(construction)
    {
    }

    private sealed class FactoryScrollBar : ScrollBar
    {
        internal FactoryScrollBar(CompiledControlConstruction construction) : base(construction) { }
        internal FactoryScrollBar(ScrollViewport viewport) : base(viewport) { }
    }
}
