using Gubb.Assets;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

public sealed class CompiledUiFactoryRollbackCoverageTests
{
    [Test]
    public void Factory_controls_accept_constructor_subscribers_and_preserve_editor_tab_preference()
    {
        FactorySubscribedLinkLabel? link = null;
        FactorySubscribedComboBox? combo = null;
        FactorySubscribedCalendar? calendar = null;
        int authoredLinkClicks = 0;
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault()
            .UseControlFactory<FactorySubscribedLinkLabel>("linklabel", _ => link = new FactorySubscribedLinkLabel())
            .UseControlFactory<FactorySubscribedComboBox>("combobox", construction => combo = new FactorySubscribedComboBox(construction))
            .UseControlFactory<FactorySubscribedCalendar>("calendar", construction => calendar = new FactorySubscribedCalendar(construction));
        DateOnly selectedDate = new(2026, 11, 23);
        var description = new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", content:
            [
                CompiledContent.Child(1), CompiledContent.Child(2), CompiledContent.Child(3)
            ]),
            new CompiledNodeDefinition("linklabel", id: "factory-link", tag: "span",
                properties: [new CompiledPropertyValue("text", CompiledValue.From("Link"))],
                events: [new CompiledEventBinding("Click", "link-click")]),
            new CompiledNodeDefinition("combobox", id: "factory-combo", tag: "div", properties:
                [new CompiledPropertyValue("model", CompiledValue.From(
                    "{\"items\":[\"Alpha\",\"Beta\"],\"text\":\"\",\"suggestionsEnabled\":false}"))]),
            new CompiledNodeDefinition("calendar", id: "factory-calendar", tag: "div", properties:
                [new CompiledPropertyValue("model", CompiledValue.From(
                    "{\"displayMonth\":\"2026-11-01\",\"selectedDate\":\"2026-11-23\"}"))]),
        ]);

        using PreparedUi prepared = CompiledUiLoader.Prepare(description,
            new Dictionary<string, EventHandler> { ["link-click"] = (_, _) => authoredLinkClicks++ }, registry);

        Assert.That(prepared.Instance.Find<FactorySubscribedLinkLabel>("factory-link"), Is.SameAs(link));
        link!.DispatchClick();
        Assert.That(link.ClickCount, Is.EqualTo(1));
        Assert.That(authoredLinkClicks, Is.EqualTo(1));

        Assert.That(prepared.Instance.Find<FactorySubscribedComboBox>("factory-combo"), Is.SameAs(combo));
        Assert.That(combo!.IsTabStop, Is.False);
        Assert.That(((UiElement)combo).IsTabStop, Is.False,
            "The base and concrete reads expose the editor's one Tab preference.");
        Assert.That(combo.Editor.IsTabStop, Is.False);
        Assert.That(combo.Arrow.IsTabStop, Is.False, "The arrow remains outside Tab traversal.");
        combo.Text = "typed after load";
        Assert.That(combo.Changes.Select(change => (change.OldText, change.NewText,
            change.OldSelectedIndex, change.NewSelectedIndex)), Is.EqualTo(new[] { ("", "typed after load", -1, -1) }));

        Assert.That(prepared.Instance.Find<FactorySubscribedCalendar>("factory-calendar"), Is.SameAs(calendar));
        Assert.That(calendar!.DisplayMonth, Is.EqualTo(new DateOnly(2026, 11, 1)));
        Assert.That(calendar.SelectedDate, Is.EqualTo(selectedDate));
        Assert.That(calendar.Changes.Select(change => (change.OldDate, change.NewDate)),
            Is.EqualTo(new[] { ((DateOnly?)null, (DateOnly?)selectedDate) }),
            "The constructor subscriber sees the authored initial date when the loader assigns it.");
    }

    [Test]
    public void Derived_listview_selection_callback_cannot_reparent_the_factory_candidate_during_model_load()
    {
        var externalParent = new UiElement();
        ReparentingListView.ExternalParent = externalParent;
        try
        {
            CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault()
                .UseControlFactory<ReparentingListView>("listview",
                    construction => new ReparentingListView(construction));
            var description = new CompiledUiDescription(
            [
                new CompiledNodeDefinition("element", tag: "form", content: [CompiledContent.Child(1)]),
                new CompiledNodeDefinition("listview", id: "factory-list", tag: "div", properties:
                    [new CompiledPropertyValue("model", CompiledValue.From(
                        "{\"columns\":[{\"caption\":\"Name\",\"width\":100}],\"rows\":[[\"Alpha\"]],\"selectedIndex\":0}"))])
            ]);

            Exception error = Assert.Catch<Exception>(() => CompiledUiLoader.Prepare(description, registry: registry))!;

            Assert.That(error, Is.TypeOf<InvalidOperationException>().Or.TypeOf<AggregateException>());
            Assert.That(ReparentingListView.LastCreated, Is.Not.Null);
            Assert.That(ReparentingListView.LastCreated!.IsDisposed, Is.False);
            Assert.That(ReparentingListView.LastCreated.Parent, Is.SameAs(externalParent));
            Assert.That(externalParent.Children, Does.Contain(ReparentingListView.LastCreated));
        }
        finally
        {
            ReparentingListView.ExternalParent = null;
            externalParent.Dispose();
        }
    }

    [TestCase("cells")]
    [TestCase("order")]
    public void Derived_listview_selection_callback_cannot_change_the_compiled_model(string change)
    {
        ModelChangingListView.Change = change;
        try
        {
            CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault()
                .UseControlFactory<ModelChangingListView>("listview", construction => new ModelChangingListView(construction));
            var description = new CompiledUiDescription(
            [
                new CompiledNodeDefinition("element", tag: "form", content: [CompiledContent.Child(1)]),
                new CompiledNodeDefinition("listview", id: "reports", tag: "div", properties:
                    [new CompiledPropertyValue("model", CompiledValue.From(
                        "{\"columns\":[{\"caption\":\"Name\",\"width\":100}],\"rows\":[[\"Draft\"],[\"Second Report\"]],\"selectedIndex\":1}"))])
            ]);

            Assert.Throws<InvalidDataException>(() => CompiledUiLoader.Prepare(description, registry: registry));
        }
        finally
        {
            ModelChangingListView.Change = null;
        }
    }

    [Test]
    public void Derived_rangeslider_that_is_adopted_during_range_notification_is_not_given_the_authored_selection()
    {
        var foreignOwner = new UiElement();
        AdoptedRangeSlider? slider = null;
        try
        {
            CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault()
                .UseControlFactory<AdoptedRangeSlider>("rangeslider", _ =>
                {
                    slider = new AdoptedRangeSlider(foreignOwner);
                    return slider;
                });
            var description = new CompiledUiDescription(
            [
                new CompiledNodeDefinition("element", tag: "form", content: [CompiledContent.Child(1)]),
                new CompiledNodeDefinition("rangeslider", id: "range", tag: "div", properties:
                [
                    new CompiledPropertyValue("minimum", CompiledValue.From(0d)),
                    new CompiledPropertyValue("maximum", CompiledValue.From(50d)),
                    new CompiledPropertyValue("lower-value", CompiledValue.From(10d)),
                    new CompiledPropertyValue("upper-value", CompiledValue.From(40d))
                ])
            ]);

            Assert.Throws<InvalidOperationException>(() => CompiledUiLoader.Prepare(description, registry: registry));

            Assert.That(slider, Is.Not.Null);
            Assert.That(slider!.Parent, Is.SameAs(foreignOwner));
            Assert.That(slider.IsDisposed, Is.False);
            Assert.That((slider.Minimum, slider.Maximum), Is.EqualTo((0, 50)));
            Assert.That((slider.LowerValue, slider.UpperValue), Is.EqualTo((0, 50)),
                "The loader must refuse the factory result after SetRange notifies its owner, before applying the authored 10–40 selection.");
            Assert.That(slider.Selections, Is.EqualTo(new[] { (0, 50) }));
        }
        finally
        {
            foreignOwner.Dispose();
        }
    }

    [Test]
    public void Derived_slider_that_is_adopted_during_range_notification_keeps_the_clamped_value()
    {
        var foreignOwner = new UiElement();
        AdoptedSlider? adoptedSlider = null;
        try
        {
            CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault()
                .UseControlFactory<AdoptedSlider>("slider", _ =>
                {
                    adoptedSlider = new AdoptedSlider(foreignOwner);
                    return adoptedSlider;
                });

            Assert.Throws<InvalidOperationException>(() => CompiledUiLoader.Prepare(SliderDescription(), registry: registry));

            Assert.That(adoptedSlider, Is.Not.Null);
            Assert.That(adoptedSlider!.Parent, Is.SameAs(foreignOwner));
            Assert.That(adoptedSlider.IsDisposed, Is.False);
            Assert.That(adoptedSlider.Value, Is.EqualTo(20));
            Assert.That(adoptedSlider.Values, Is.EqualTo(new[] { 20 }),
                "The loader must stop after the range clamp notifies the new owner, before assigning 7.");

            var detachedRegistry = CompiledUiRegistry.CreateDefault()
                .UseControlFactory<AdoptedSlider>("slider", _ => new AdoptedSlider());
            using PreparedUi prepared = CompiledUiLoader.Prepare(SliderDescription(), registry: detachedRegistry);

            AdoptedSlider detachedSlider = prepared.Instance.Find<AdoptedSlider>("score")!;
            Assert.That(detachedSlider.Value, Is.EqualTo(7));
            Assert.That(detachedSlider.Values, Is.EqualTo(new[] { 20, 7 }),
                "A factory result that remains detached must receive its authored value after the range is applied.");
        }
        finally
        {
            foreignOwner.Dispose();
        }
    }

    private static CompiledUiDescription SliderDescription() => new(
    [
        new CompiledNodeDefinition("element", tag: "form", content: [CompiledContent.Child(1)]),
        new CompiledNodeDefinition("slider", id: "score", tag: "input", properties:
        [
            new CompiledPropertyValue("minimum", CompiledValue.From(0d)),
            new CompiledPropertyValue("maximum", CompiledValue.From(20d)),
            new CompiledPropertyValue("value", CompiledValue.From(7d))
        ])
    ]);

    [Test]
    public void Incompatible_registered_toggle_factory_is_rejected_and_retires_its_fresh_result()
    {
        UiElement? invalidCandidate = null;
        CompiledUiRegistry registry = new CompiledUiRegistry()
            .RegisterKind("element", static () => new UiElement())
            .RegisterKind("togglebutton", () => invalidCandidate = new UiElement());
        var description = new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", tag: "form", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("togglebutton", id: "factory-toggle", tag: "button",
                content: [new CompiledContent.Text("Pin")])
        ]);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => CompiledUiLoader.Prepare(description, registry: registry))!;

        Assert.That(error.Message, Does.Contain("ToggleButton or subclass"));
        Assert.That(invalidCandidate, Is.Not.Null);
        Assert.That(invalidCandidate!.IsDisposed, Is.True,
            "The loader owns a fresh result returned by the selected factory, including when its type is invalid.");
    }

    [Test]
    public void Component_factory_exception_with_diagnostic_words_is_preserved()
    {
        var primary = new InvalidDataException("Application component key was rejected by its own policy.");
        CompiledUiRegistry registry = ComponentRegistry().RegisterComponent(
            new CompiledComponentRegistration("sample.failure", () => throw primary));
        var description = new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("component", id: "failed-reference", properties:
                [new CompiledPropertyValue("component-key", CompiledValue.From("sample.failure"))])
        ]);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => CompiledUiLoader.Prepare(description, registry: registry))!;

        Assert.That(error, Is.SameAs(primary));
        Assert.That(error.Message, Is.EqualTo("Application component key was rejected by its own policy."));
    }

    [Test]
    public void Composed_hosts_read_the_destination_once_and_keep_their_private_sibling_names()
    {
        CompiledUiRegistry registry = ComponentRegistry().RegisterComponent(
            new CompiledComponentRegistration("test.panel", static () => new PanelHost()));
        var description = new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", content: [CompiledContent.Child(1), CompiledContent.Child(3)]),
            new CompiledNodeDefinition("component", id: "one", content: [CompiledContent.Child(2)],
                properties: [new CompiledPropertyValue("component-key", CompiledValue.From("test.panel"))]),
            new CompiledNodeDefinition("label", id: "first"),
            new CompiledNodeDefinition("component", id: "two", content: [CompiledContent.Child(4)],
                properties: [new CompiledPropertyValue("component-key", CompiledValue.From("test.panel"))]),
            new CompiledNodeDefinition("label", id: "second")
        ]);

        using PreparedUi prepared = CompiledUiLoader.Prepare(description, registry: registry);
        PanelHost first = prepared.Instance.GetControl<PanelHost>("one");
        PanelHost second = prepared.Instance.GetControl<PanelHost>("two");
        Assert.That(prepared.Instance.GetControl<Label>("first").Parent, Is.SameAs(first.Body));
        Assert.That(prepared.Instance.GetControl<Label>("second").Parent, Is.SameAs(second.Body));
        Assert.That(prepared.Instance.Find<Label>("heading"), Is.Null);
        Assert.That((first.ReadCount, second.ReadCount), Is.EqualTo((1, 1)));
    }

    [Test]
    public void Component_content_getter_failure_retires_the_captured_component()
    {
        var primary = new InvalidOperationException("content destination failed");
        ThrowingContentHost? component = null;
        CompiledUiRegistry registry = ComponentRegistry().RegisterComponent(
            new CompiledComponentRegistration("test.throwing-host", () => component = new ThrowingContentHost(primary)));
        CompiledUiDescription description = ComponentWithCallerChild("test.throwing-host");

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => CompiledUiLoader.Prepare(description, registry: registry))!;

        Assert.That(error, Is.SameAs(primary));
        Assert.That(component, Is.Not.Null);
        Assert.That(component!.IsDisposed, Is.True);
    }

    [Test]
    public void Component_caller_nodes_reject_text_at_codec_boundary()
    {
        CompiledUiRegistry registry = ComponentRegistry().RegisterComponent(
            new CompiledComponentRegistration("test.host", static () => new SettingsSection()));
        var description = new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("component", content: [CompiledContent.TextRun("invalid")],
                properties: [new CompiledPropertyValue("component-key", CompiledValue.From("test.host"))])
        ]);

        Assert.Throws<InvalidDataException>(() => CompiledUiLoader.Prepare(description, registry: registry));
    }

    [Test]
    public void Expander_must_opt_in_to_hosting_component_caller_nodes()
    {
        CompiledUiRegistry registry = ComponentRegistry().RegisterComponent(
            new CompiledComponentRegistration("test.expander", static () => new Expander("Section")));

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => CompiledUiLoader.Prepare(ComponentWithCallerChild("test.expander"), registry: registry))!;

        Assert.That(error.Message, Does.Contain("test.expander").And.Contain("ICompiledContentHost"));
    }

    [Test]
    public void Component_caller_destination_cannot_cross_a_nested_instance()
    {
        CompiledUiRegistry registry = ComponentRegistry().RegisterComponent(
            new CompiledComponentRegistration("test.nested-host", static () => new NestedContentHost()));

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => CompiledUiLoader.Prepare(ComponentWithCallerChild("test.nested-host"), registry: registry))!;

        Assert.That(error.Message, Does.Contain("test.nested-host").And.Contain("UiInstance"));
    }

    [TestCase("detached")]
    [TestCase("nonempty")]
    public void Component_caller_nodes_reject_detached_or_nonempty_destinations(string invalidDestination)
    {
        using UiElement? foreign = invalidDestination == "detached" ? new UiElement() : null;
        InvalidDestinationHost? component = null;
        CompiledUiRegistry registry = ComponentRegistry().RegisterComponent(
            new CompiledComponentRegistration("test.invalid-host", () =>
                component = new InvalidDestinationHost(foreign, invalidDestination == "nonempty")));

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => CompiledUiLoader.Prepare(ComponentWithCallerChild("test.invalid-host"), registry: registry))!;

        Assert.That(error.Message, Does.Contain("test.invalid-host").And.Contain("content destination"));
        Assert.That(component!.IsDisposed, Is.True);
        if (foreign is not null)
            Assert.That(foreign.IsDisposed, Is.False);
    }

    [Test]
    public void Component_without_caller_nodes_does_not_read_content()
    {
        PanelHost? component = null;
        CompiledUiRegistry registry = ComponentRegistry().RegisterComponent(
            new CompiledComponentRegistration("test.no-read", () => component = new PanelHost()));
        var description = new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("component", properties:
                [new CompiledPropertyValue("component-key", CompiledValue.From("test.no-read"))])
        ]);

        using PreparedUi prepared = CompiledUiLoader.Prepare(description, registry: registry);

        Assert.That(component!.ReadCount, Is.Zero);
        Assert.That(prepared.Instance.Children, Has.Count.EqualTo(1));
    }

    [Test]
    public void Component_content_destination_moved_by_later_factory_is_left_with_foreign_owner()
    {
        SettingsSection? component = null;
        UiElement? movedTarget = null;
        UiElement? foreignOwner = null;
        CompiledUiRegistry registry = ComponentRegistry()
            .RegisterComponent(new CompiledComponentRegistration("test.host", () => component = new SettingsSection()))
            .RegisterKind("adopter", () =>
            {
                foreignOwner = new UiElement();
                movedTarget = component!.Content;
                movedTarget.Parent!.RemoveChild(movedTarget);
                foreignOwner.AddChild(movedTarget);
                return new UiElement();
            });
        var description = new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", content: [CompiledContent.Child(1), CompiledContent.Child(2)]),
            new CompiledNodeDefinition("component", content: [CompiledContent.Child(3)],
                properties: [new CompiledPropertyValue("component-key", CompiledValue.From("test.host"))]),
            new CompiledNodeDefinition("adopter"),
            new CompiledNodeDefinition("label", content: [CompiledContent.TextRun("Caller text")])
        ]);

        Assert.Throws<InvalidOperationException>(() => CompiledUiLoader.Prepare(description, registry: registry));

        Assert.That(component, Is.Not.Null);
        Assert.That(component!.IsDisposed, Is.True);
        Assert.That(movedTarget, Is.Not.Null);
        Assert.That(movedTarget!.IsDisposed, Is.False);
        Assert.That(movedTarget.Parent, Is.SameAs(foreignOwner));
        Assert.That(foreignOwner!.IsDisposed, Is.False);
        foreignOwner.Dispose();
    }

    private sealed class ThrowingContentHost(Exception error) : UiElement, ICompiledContentHost
    {
        public UiElement Content => throw error;
    }

    private sealed class SettingsSection : Expander, ICompiledContentHost
    {
        public SettingsSection() : base("Section") { }
    }

    private sealed class PanelHost : UiElement, ICompiledContentHost
    {
        public UiElement Body { get; } = new();

        public PanelHost()
        {
            var header = new UiInstance();
            header.AddChild(new Label { Id = "heading" });
            AddChild(header);
            AddChild(Body);
        }

        public int ReadCount { get; private set; }

        public UiElement Content
        {
            get
            {
                ReadCount++;
                return Body;
            }
        }
    }

    private sealed class InvalidDestinationHost : UiElement, ICompiledContentHost
    {
        public InvalidDestinationHost(UiElement? foreign, bool nonempty)
        {
            Content = foreign ?? new UiElement();
            if (foreign is null)
            {
                AddChild(Content);
                if (nonempty) Content.AddChild(new UiElement());
            }
        }

        public UiElement Content { get; }
    }

    private sealed class NestedContentHost : UiElement, ICompiledContentHost
    {
        public NestedContentHost()
        {
            var scope = new UiInstance();
            Content = new UiElement();
            scope.AddChild(Content);
            AddChild(scope);
        }

        public UiElement Content { get; }
    }

    private static CompiledUiDescription ComponentWithCallerChild(string key) => new(
    [
        new CompiledNodeDefinition("element", content: [CompiledContent.Child(1)]),
        new CompiledNodeDefinition("component", id: "host", content: [CompiledContent.Child(2)],
            properties: [new CompiledPropertyValue("component-key", CompiledValue.From(key))]),
        new CompiledNodeDefinition("label", id: "caller", content: [CompiledContent.TextRun("Caller text")])
    ]);

    [Test]
    public void Failed_component_load_preserves_adopted_component_and_private_subtree()
    {
        UiElement? component = null;
        UiElement? privateChild = null;
        UiElement? successorOwner = null;
        UiElement? independent = null;
        int independentCleanupCount = 0;
        var primary = new InvalidOperationException("component factory failure");
        CompiledUiRegistry registry = ComponentRegistry()
            .RegisterComponent(new CompiledComponentRegistration("test.first", () =>
            {
                component = new UiElement();
                privateChild = new UiInstance();
                component.AddChild(privateChild);
                return component;
            }))
            .RegisterComponent(new CompiledComponentRegistration("test.second", () =>
            {
                successorOwner = new UiElement();
                successorOwner.AddChild(component!);
                throw primary;
            }));
        registry.RegisterKind("tracked", () =>
        {
            independent = new UiElement();
            _ = independent.RegisterBeforeDisposeCallback(() => independentCleanupCount++);
            return independent;
        });

        Exception error = Assert.Catch<Exception>(() => CompiledUiLoader.Prepare(
            ComponentFailureDescription("tracked", "test.first", "test.second"), registry: registry))!;

        Assert.That(ContainsExceptionIdentity(error, primary), Is.True);
        Assert.That(component, Is.Not.Null);
        Assert.That(privateChild, Is.Not.Null);
        Assert.That(successorOwner, Is.Not.Null);
        Assert.That(successorOwner!.IsDisposed, Is.False);
        Assert.That(component!.IsDisposed, Is.False);
        Assert.That(component.Parent, Is.SameAs(successorOwner));
        Assert.That(component.InternalChildren, Does.Contain(privateChild));
        Assert.That(privateChild!.IsDisposed, Is.False);
        Assert.That(privateChild.Parent, Is.SameAs(component));
        Assert.That(independent!.IsDisposed, Is.True);
        Assert.That(independentCleanupCount, Is.EqualTo(1));
    }

    [Test]
    public void Failed_component_load_retires_component_with_unchanged_captured_ownership()
    {
        UiElement? component = null;
        UiElement? privateChild = null;
        var primary = new InvalidOperationException("component factory failure");
        CompiledUiRegistry registry = ComponentRegistry()
            .RegisterComponent(new CompiledComponentRegistration("test.first", () =>
            {
                component = new UiElement();
                privateChild = new UiInstance();
                component.AddChild(privateChild);
                return component;
            }))
            .RegisterComponent(new CompiledComponentRegistration("test.second", () => throw primary));

        Exception error = Assert.Catch<Exception>(() => CompiledUiLoader.Prepare(
            ComponentFailureDescription("element", "test.first", "test.second"), registry: registry))!;

        Assert.That(ContainsExceptionIdentity(error, primary), Is.True);
        Assert.That(component!.IsDisposed, Is.True);
        Assert.That(privateChild!.IsDisposed, Is.True);
    }

    [Test]
    public void Failed_component_load_disposes_child_grafted_into_captured_component()
    {
        UiElement? component = null;
        UiElement? foreignChild = null;
        UiElement? independent = null;
        var primary = new InvalidOperationException("component factory failure");
        CompiledUiRegistry registry = ComponentRegistry()
            .RegisterComponent(new CompiledComponentRegistration("test.first", () => component = new UiElement()))
            .RegisterComponent(new CompiledComponentRegistration("test.second", () =>
            {
                foreignChild = new UiElement();
                component!.AddChild(foreignChild);
                throw primary;
            }));
        registry.RegisterKind("tracked", () => independent = new UiElement());

        Exception error = Assert.Catch<Exception>(() => CompiledUiLoader.Prepare(
            ComponentFailureDescription("tracked", "test.first", "test.second"), registry: registry))!;

        Assert.That(ContainsExceptionIdentity(error, primary), Is.True);
        Assert.That(component, Is.Not.Null);
        Assert.That(component!.IsDisposed, Is.True);
        Assert.That(foreignChild, Is.Not.Null);
        Assert.That(foreignChild!.IsDisposed, Is.True);
        Assert.That(independent!.IsDisposed, Is.True);
    }

    [Test]
    public void Failed_component_load_disposes_same_parent_reinserted_component_descendants()
    {
        UiElement? component = null;
        UiElement? privateScope = null;
        UiElement? originalParent = null;
        UiElement? privateChild = null;
        UiElement? independent = null;
        var primary = new InvalidOperationException("component factory failure");
        CompiledUiRegistry registry = ComponentRegistry()
            .RegisterComponent(new CompiledComponentRegistration("test.first", () =>
            {
                component = new UiElement();
                privateScope = new UiInstance();
                originalParent = new UiElement();
                privateChild = new UiElement();
                privateScope.AddChild(originalParent);
                originalParent.AddChild(privateChild);
                component.AddChild(privateScope);
                return component;
            }))
            .RegisterComponent(new CompiledComponentRegistration("test.second", () =>
            {
                originalParent!.RemoveChild(privateChild!);
                originalParent.AddChild(privateChild!);
                throw primary;
            }));
        registry.RegisterKind("tracked", () => independent = new UiElement());

        Exception error = Assert.Catch<Exception>(() => CompiledUiLoader.Prepare(
            ComponentFailureDescription("tracked", "test.first", "test.second"), registry: registry))!;

        Assert.That(ContainsExceptionIdentity(error, primary), Is.True);
        Assert.That(component, Is.Not.Null);
        Assert.That(component!.IsDisposed, Is.True);
        Assert.That(originalParent, Is.Not.Null);
        Assert.That(originalParent!.IsDisposed, Is.True);
        Assert.That(privateScope, Is.Not.Null);
        Assert.That(privateScope!.IsDisposed, Is.True);
        Assert.That(privateChild, Is.Not.Null);
        Assert.That(privateChild!.IsDisposed, Is.True);
        Assert.That(independent!.IsDisposed, Is.True);
    }

    [Test]
    public void Component_cleanup_requalifies_later_adoption_and_retains_both_errors()
    {
        UiElement? laterComponent = null;
        UiElement? successorOwner = null;
        UiElement? callbackNode = null;
        UiElement? independent = null;
        int independentCleanupCount = 0;
        var primary = new InvalidOperationException("primary load failure");
        var cleanup = new InvalidOperationException("independent cleanup failure");
        CompiledUiRegistry registry = ComponentRegistry()
            .RegisterComponent(new CompiledComponentRegistration("test.first", static () => new UiElement()))
            .RegisterComponent(new CompiledComponentRegistration("test.second", () => laterComponent = new UiElement()));
        registry.RegisterKind("callback", () =>
        {
            callbackNode = new UiElement();
            _ = callbackNode.RegisterBeforeDisposeCallback(() =>
            {
                successorOwner = new UiElement();
                successorOwner.AddChild(laterComponent!);
                throw cleanup;
            });
            return callbackNode;
        });
        registry.RegisterKind("tracked", () =>
        {
            independent = new UiElement();
            _ = independent.RegisterBeforeDisposeCallback(() => independentCleanupCount++);
            return independent;
        });
        registry.RegisterKind<UiElement>("failure", () => throw primary);
        CompiledUiDescription description = ComponentFailureDescription("callback", "test.first", "test.second", "tracked", "failure");

        Exception error = Assert.Catch<Exception>(() => CompiledUiLoader.Prepare(description, registry: registry))!;

        Assert.That(ContainsExceptionIdentity(error, primary), Is.True);
        Assert.That(ContainsExceptionIdentity(error, cleanup), Is.True);
        Assert.That(laterComponent, Is.Not.Null);
        Assert.That(laterComponent!.IsDisposed, Is.False);
        Assert.That(laterComponent.Parent, Is.SameAs(successorOwner));
        Assert.That(successorOwner, Is.Not.Null);
        Assert.That(successorOwner!.IsDisposed, Is.False);
        Assert.That(independent!.IsDisposed, Is.True);
        Assert.That(independentCleanupCount, Is.EqualTo(1));
    }

    [Test]
    public void Failed_treeview_load_preserves_adopted_compiled_scaffold_and_reloads_cleanly()
    {
        TreeView? tree = null;
        UiElement? adoptedPart = null;
        UiElement? adoptedOwner = null;
        UiElement? independent = null;
        bool mutateScaffold = true;
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault();
        registry.RegisterComponent(new CompiledComponentRegistration("test.scaffold-mutator", () =>
        {
            if (mutateScaffold)
            {
                UiElement viewport = tree!.InternalChildren[0] as UiElement
                    ?? throw new AssertionException("The compiled TreeView must expose its constructor viewport.");
                adoptedPart = viewport.InternalChildren[0] as UiElement
                    ?? throw new AssertionException("The viewport must contain its constructor content root.");
                ((UiElement)tree.InternalChildren[0]).RemoveChild(adoptedPart);
                adoptedOwner = new UiElement();
                adoptedOwner.AddChild(adoptedPart);
            }
            return new UiElement();
        }));
        registry.RegisterKind("tracked", () => independent = new UiElement());
        registry.UseControlFactory<TreeView>("treeview", _ => tree = TreeView.CreateForCompiledLoading());
        CompiledUiDescription description = new(
        [
            new CompiledNodeDefinition("element", content: [CompiledContent.Child(1), CompiledContent.Child(2), CompiledContent.Child(3)]),
            new CompiledNodeDefinition("treeview", id: "tree", tag: "div", properties: [new CompiledPropertyValue("model", CompiledValue.From("{\"nodes\":[{\"key\":\"root\",\"text\":\"Root\",\"expanded\":true,\"children\":[{\"key\":\"child\",\"text\":\"Child\",\"expanded\":false,\"children\":[]}]}],\"selected\":\"child\"}"))]),
            new CompiledNodeDefinition("component", properties: [new CompiledPropertyValue("component-key", CompiledValue.From("test.scaffold-mutator"))]),
            new CompiledNodeDefinition("tracked")
        ]);

        InvalidDataException error = Assert.Throws<InvalidDataException>(() => CompiledUiLoader.Prepare(description, registry: registry))!;

        Assert.That(error.Message, Does.Contain("TreeView").And.Contain("scaffold"));
        Assert.That(tree, Is.Not.Null);
        TreeView originalTree = tree!;
        Assert.That(originalTree.IsDisposed, Is.True);
        Assert.That(adoptedPart, Is.Not.Null);
        Assert.That(adoptedPart!.IsDisposed, Is.False);
        Assert.That(adoptedPart.Parent, Is.SameAs(adoptedOwner));
        Assert.That(adoptedOwner, Is.Not.Null);
        Assert.That(adoptedOwner!.IsDisposed, Is.False);
        Assert.That(independent!.IsDisposed, Is.True);

        mutateScaffold = false;
        PreparedUi prepared = CompiledUiLoader.Prepare(description, registry: registry);
        Assert.That(tree!.IsDisposed, Is.False);
        Assert.That(tree.Nodes, Has.Count.EqualTo(1));
        prepared.Instance.Dispose();
    }

    private static CompiledUiRegistry ComponentRegistry() => CompiledUiRegistry.CreateDefault();

    private static bool ContainsExceptionIdentity(Exception actual, Exception expected)
    {
        if (ReferenceEquals(actual, expected)) return true;
        if (actual is AggregateException aggregate && aggregate.InnerExceptions.Any(inner => ContainsExceptionIdentity(inner, expected)))
            return true;
        return actual.InnerException is { } innerException && ContainsExceptionIdentity(innerException, expected);
    }

    private static CompiledUiDescription ComponentFailureDescription(string firstKind, string firstComponentKey,
        string secondComponentKey, string? nextKind = null, string? finalKind = null)
    {
        var nodes = new List<CompiledNodeDefinition> { new("element") };
        var children = new List<CompiledContent>();
        AddKind(firstKind);
        AddComponent(firstComponentKey);
        AddComponent(secondComponentKey);
        if (nextKind is not null) AddKind(nextKind);
        if (finalKind is not null) AddKind(finalKind);
        nodes[0] = new CompiledNodeDefinition("element", content: children);
        return new CompiledUiDescription(nodes);

        void AddKind(string kind)
        {
            int index = nodes.Count;
            children.Add(CompiledContent.Child(index));
            nodes.Add(new CompiledNodeDefinition(kind));
        }

        void AddComponent(string key)
        {
            int index = nodes.Count;
            children.Add(CompiledContent.Child(index));
            nodes.Add(new CompiledNodeDefinition("component",
                properties: [new CompiledPropertyValue("component-key", CompiledValue.From(key))]));
        }
    }

    [Test]
    public void Failed_load_preserves_colour_editor_moved_to_foreign_parent_and_disposes_owned_branch()
    {
        UiElement? parent = null;
        ColourField? field = null;
        TextBox? editor = null;
        Label? swatch = null;
        UiElement? foreign = null;
        var registry = new CompiledUiRegistry()
            .RegisterKind("element", static () => new UiElement())
            .RegisterKind("captured-parent", () => parent = new UiElement())
            .RegisterKind("colourfield", () => field = new ColourField())
            .RegisterKind("mutator", () =>
            {
                ColourField activeField = field ?? throw new AssertionException("The colour field factory must run before the mutator.");
                swatch = activeField.Swatch;
                editor = activeField.Editor;
                foreign = new UiElement();
                activeField.RemoveChild(editor);
                foreign.AddChild(editor);
                return new UiElement();
            });
        var description = new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("captured-parent", content: [CompiledContent.Child(2), CompiledContent.Child(3)]),
            new CompiledNodeDefinition("colourfield", id: "field", tag: "div"),
            new CompiledNodeDefinition("mutator")
        ]);

        var error = Assert.Throws<InvalidDataException>(() => CompiledUiLoader.Prepare(description, registry: registry));

        Assert.That(error!.Message, Does.Contain("loaded ColourField"));
        Assert.That(parent, Is.Not.Null);
        Assert.That(field, Is.Not.Null);
        Assert.That(swatch, Is.Not.Null);
        Assert.That(parent!.IsDisposed, Is.True);
        Assert.That(field!.IsDisposed, Is.True);
        Assert.That(swatch!.IsDisposed, Is.True);
        Assert.That(foreign, Is.Not.Null);
        Assert.That(foreign!.IsDisposed, Is.False);
        Assert.That(editor, Is.Not.Null);
        Assert.That(editor!.IsDisposed, Is.False);
        Assert.That(editor.Parent, Is.SameAs(foreign));
        Assert.That(foreign.InternalChildren, Does.Contain(editor));
    }

    [Test]
    public void Failed_load_disposes_a_child_added_to_the_returned_colour_field()
    {
        UiElement? parent = null;
        ColourField? field = null;
        UiElement? external = null;
        var registry = new CompiledUiRegistry()
            .RegisterKind("element", static () => new UiElement())
            .RegisterKind("captured-parent", () => parent = new UiElement())
            .RegisterKind("colourfield", () => field = new ColourField())
            .RegisterKind("mutator", () =>
            {
                ColourField activeField = field ?? throw new AssertionException("The colour field factory must run before the mutator.");
                external = new UiElement();
                activeField.AddChild(external);
                return new UiElement();
            });
        var description = new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("captured-parent", content: [CompiledContent.Child(2), CompiledContent.Child(3)]),
            new CompiledNodeDefinition("colourfield", id: "field", tag: "div"),
            new CompiledNodeDefinition("mutator")
        ]);

        var error = Assert.Throws<InvalidDataException>(() => CompiledUiLoader.Prepare(description, registry: registry));

        Assert.That(error!.Message, Does.Contain("loaded ColourField"));
        Assert.That(parent, Is.Not.Null);
        Assert.That(field, Is.Not.Null);
        Assert.That(parent!.IsDisposed, Is.True);
        Assert.That(field!.IsDisposed, Is.True);
        Assert.That(external, Is.Not.Null);
        Assert.That(external!.IsDisposed, Is.True);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Rejected_propertygrid_releases_its_items_with_or_without_an_earlier_scrollpanel(bool addScrollPanel)
    {
        var item = new PropertyGridItem("value", "Value", "wrong");
        TrackingPropertyGrid? rejectedGrid = null;
        TrackingScrollPanel? earlierPanel = null;
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault()
            .UseControlFactory<TrackingPropertyGrid>("propertygrid", _ =>
            {
                rejectedGrid = new TrackingPropertyGrid([item]);
                return rejectedGrid;
            });
        if (addScrollPanel)
        {
            registry.UseControlFactory<TrackingScrollPanel>("scrollpanel", _ =>
            {
                earlierPanel = new TrackingScrollPanel(80);
                return earlierPanel;
            });
        }

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => CompiledUiLoader.Prepare(PropertyGridFactoryDescription(addScrollPanel, "expected"), registry: registry))!;

        Assert.That(error.Message, Is.EqualTo("The PropertyGrid factory must supply the complete compiled tuple."));
        Assert.That(rejectedGrid, Is.Not.Null);
        TrackingPropertyGrid originalRejectedGrid = rejectedGrid!;
        Assert.That(originalRejectedGrid.IsDisposed, Is.True);
        Assert.That(originalRejectedGrid.DisposeCount, Is.EqualTo(1));
        Assert.That(item.Value, Is.EqualTo("wrong"));
        if (addScrollPanel)
        {
            Assert.That(earlierPanel, Is.Not.Null);
            Assert.That(earlierPanel!.IsDisposed, Is.True,
                "A failed load releases the still-owned ScrollPanel with the rest of its prepared tree.");
            Assert.That(earlierPanel.DisposeCount, Is.EqualTo(1));
        }

        item.Value = "expected";
        using PreparedUi retry = CompiledUiLoader.Prepare(
            PropertyGridFactoryDescription(addScrollPanel, "expected"), registry: registry);

        var correctedGrid = UiNode.EnumerateAllElements(retry.Instance).OfType<TrackingPropertyGrid>().Single();
        Assert.That(correctedGrid.Items, Has.Count.EqualTo(1));
        Assert.That(correctedGrid.Items[0], Is.SameAs(item));
        Assert.That(correctedGrid.IsDisposed, Is.False);
        Assert.That(originalRejectedGrid.DisposeCount, Is.EqualTo(1));
    }

    [Test]
    public void Rejected_propertygrid_disposes_its_factory_tree_and_releases_items_for_retry()
    {
        var item = new PropertyGridItem("value", "Value", "wrong");
        var factoryChild = new UiElement();
        TrackingPropertyGrid? rejectedGrid = null;
        TrackingPropertyGrid? correctedGrid = null;
        int factoryCalls = 0;
        var registry = CompiledUiRegistry.CreateDefault()
            .UseControlFactory<TrackingPropertyGrid>("propertygrid", _ =>
            {
                var grid = new TrackingPropertyGrid([item]);
                if (factoryCalls++ == 0)
                {
                    rejectedGrid = grid;
                    grid.AddChild(factoryChild);
                }
                else correctedGrid = grid;
                return grid;
            });

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => CompiledUiLoader.Prepare(PropertyGridFactoryDescription(addScrollPanel: false, expectedValue: "expected"), registry: registry))!;

        Assert.That(error.Message, Is.EqualTo("The PropertyGrid factory must supply the complete compiled tuple."));
        Assert.That(rejectedGrid, Is.Not.Null);
        Assert.That(rejectedGrid!.IsDisposed, Is.True);
        Assert.That(rejectedGrid.DisposeCount, Is.EqualTo(1));
        Assert.That(factoryChild.IsDisposed, Is.True);
        Assert.That(item.Owner, Is.Null);

        item.Value = "expected";
        using PreparedUi retry = CompiledUiLoader.Prepare(
            PropertyGridFactoryDescription(addScrollPanel: false, expectedValue: "expected"), registry: registry);

        Assert.That(correctedGrid, Is.Not.Null);
        Assert.That(correctedGrid!.Items, Has.Count.EqualTo(1));
        Assert.That(correctedGrid.Items[0], Is.SameAs(item));
        Assert.That(correctedGrid.IsDisposed, Is.False);
        Assert.That(item.Owner, Is.SameAs(correctedGrid));
        Assert.That(rejectedGrid.DisposeCount, Is.EqualTo(1));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Rejected_prefilled_linklabel_releases_its_text_and_allows_an_authored_retry(bool addScrollPanel)
    {
        TrackingLinkLabel? rejected = null;
        TrackingLinkLabel? corrected = null;
        TrackingScrollPanel? earlierPanel = null;
        UiText? rejectedText = null;
        int factoryCalls = 0;
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault()
            .UseControlFactory<TrackingLinkLabel>("linklabel", _ =>
            {
                var label = new TrackingLinkLabel(factoryCalls++ == 0 ? "factory text" : string.Empty);
                if (factoryCalls == 1)
                {
                    rejected = label;
                    rejectedText = label.Children.OfType<UiText>().Single();
                    rejectedText.RegisterBeforeDisposeCallback(() => label.TextDisposeCount++);
                }
                else corrected = label;
                return label;
            });
        if (addScrollPanel)
            registry.UseControlFactory<TrackingScrollPanel>("scrollpanel", _ => earlierPanel = new TrackingScrollPanel(80));

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => PrepareLinkLabel(addScrollPanel, registry))!;

        Assert.That(error.Message, Is.EqualTo("The reserved 'linklabel' kind must create a fresh LinkLabel with its original empty text child and default interaction state."));
        Assert.That(rejected, Is.Not.Null);
        Assert.That(rejected!.IsDisposed, Is.True);
        Assert.That(rejected.DisposeCount, Is.EqualTo(1));
        Assert.That(rejectedText, Is.Not.Null);
        Assert.That(rejectedText!.IsDisposed, Is.True);
        Assert.That(rejected.TextDisposeCount, Is.EqualTo(1));
        if (addScrollPanel)
        {
            Assert.That(earlierPanel, Is.Not.Null);
            Assert.That(earlierPanel!.IsDisposed, Is.True);
            Assert.That(earlierPanel.DisposeCount, Is.EqualTo(1));
        }

        using PreparedUi retry = PrepareLinkLabel(addScrollPanel, registry);
        TrackingLinkLabel loaded = retry.Instance.Find<TrackingLinkLabel>("factory-link")!;
        Assert.That(corrected, Is.SameAs(loaded));
        Assert.That(loaded.Text, Is.EqualTo("Authored link"));
        Assert.That(loaded.IsDisposed, Is.False);
        Assert.That(rejected.DisposeCount, Is.EqualTo(1));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Rejected_prefilled_image_releases_its_child_and_allows_an_authored_png_retry(bool addScrollPanel)
    {
        TrackingImage? rejected = null;
        TrackingImage? corrected = null;
        TrackingScrollPanel? earlierPanel = null;
        UiElement? rejectedChild = null;
        int factoryCalls = 0;
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault()
            .UseControlFactory<TrackingImage>("image", _ =>
            {
                var image = new TrackingImage();
                if (factoryCalls++ == 0)
                {
                    rejected = image;
                    using var stream = new MemoryStream(OnePixelPng, writable: false);
                    image.Source = RasterImage.LoadPng(stream);
                    rejectedChild = new UiElement();
                    rejectedChild.RegisterBeforeDisposeCallback(() => image.ChildDisposeCount++);
                    image.AddChild(rejectedChild);
                }
                else corrected = image;
                return image;
            });
        if (addScrollPanel)
            registry.UseControlFactory<TrackingScrollPanel>("scrollpanel", _ => earlierPanel = new TrackingScrollPanel(80));

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => CompiledUiLoader.Prepare(ImageFactoryDescription(addScrollPanel), registry: registry))!;

        Assert.That(error.Message, Is.EqualTo("The reserved 'image' kind must create a fresh empty Image with no source or authored children."));
        Assert.That(rejected, Is.Not.Null);
        Assert.That(rejected!.IsDisposed, Is.True);
        Assert.That(rejected.DisposeCount, Is.EqualTo(1));
        Assert.That(rejectedChild, Is.Not.Null);
        Assert.That(rejectedChild!.IsDisposed, Is.True);
        Assert.That(rejected.ChildDisposeCount, Is.EqualTo(1));
        if (addScrollPanel)
        {
            Assert.That(earlierPanel, Is.Not.Null);
            Assert.That(earlierPanel!.IsDisposed, Is.True);
            Assert.That(earlierPanel.DisposeCount, Is.EqualTo(1));
        }

        using PreparedUi retry = CompiledUiLoader.Prepare(ImageFactoryDescription(addScrollPanel), registry: registry);
        TrackingImage loaded = retry.Instance.Find<TrackingImage>("factory-image")!;
        Assert.That(corrected, Is.SameAs(loaded));
        RasterImage loadedSource = loaded.Source ?? throw new AssertionException("The authored PNG must be applied to the accepted Image.");
        Assert.That(loadedSource.Width, Is.EqualTo(1));
        Assert.That(loadedSource.Height, Is.EqualTo(1));
        Assert.That(loaded.IsDisposed, Is.False);
        Assert.That(rejected.DisposeCount, Is.EqualTo(1));
    }

    [Test]
    public void Rejected_linklabel_does_not_dispose_its_detached_original_text_after_another_owner_adopts_it()
    {
        using var foreignOwner = new UiElement();
        TrackingLinkLabel? rejected = null;
        UiText? adoptedText = null;
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault()
            .UseControlFactory<TrackingLinkLabel>("linklabel", _ =>
            {
                rejected = new TrackingLinkLabel(string.Empty);
                adoptedText = rejected.Children.OfType<UiText>().Single();
                rejected.RemoveChild(adoptedText);
                foreignOwner.AddChild(adoptedText);
                return rejected;
            });

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => PrepareLinkLabel(addScrollPanel: false, registry))!;

        Assert.That(error.Message, Is.EqualTo("The reserved 'linklabel' kind must create a fresh LinkLabel with its original empty text child and default interaction state."));
        Assert.That(rejected, Is.Not.Null);
        Assert.That(rejected!.IsDisposed, Is.True);
        Assert.That(rejected.DisposeCount, Is.EqualTo(1));
        Assert.That(adoptedText, Is.Not.Null);
        Assert.That(adoptedText!.IsDisposed, Is.False);
        Assert.That(adoptedText.Parent, Is.SameAs(foreignOwner));
        Assert.That(foreignOwner.Children, Does.Contain(adoptedText));
        foreignOwner.Dispose();
        Assert.That(adoptedText.IsDisposed, Is.True);
    }

    [Test]
    public void Rejected_linklabel_disposes_its_detached_disposed_original_text_safely()
    {
        TrackingLinkLabel? rejected = null;
        UiText? originalText = null;
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault()
            .UseControlFactory<TrackingLinkLabel>("linklabel", _ =>
            {
                rejected = new TrackingLinkLabel(string.Empty);
                originalText = rejected.Children.OfType<UiText>().Single();
                rejected.RemoveChild(originalText);
                originalText.Dispose();
                return rejected;
            });

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => PrepareLinkLabel(addScrollPanel: false, registry))!;

        Assert.That(error.Message, Is.EqualTo("The reserved 'linklabel' kind must create a fresh LinkLabel with its original empty text child and default interaction state."));
        Assert.That(rejected, Is.Not.Null);
        Assert.That(rejected!.IsDisposed, Is.True);
        Assert.That(rejected.DisposeCount, Is.EqualTo(1));
        Assert.That(originalText, Is.Not.Null);
        Assert.That(originalText!.IsDisposed, Is.True);
    }

    private static readonly byte[] OnePixelPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+/nWQAAAAASUVORK5CYII=");

    private static CompiledUiDescription LinkLabelFactoryDescription(bool addScrollPanel)
    {
        var children = new List<CompiledContent>();
        var nodes = new List<CompiledNodeDefinition> { new("element") };
        if (addScrollPanel)
        {
            children.Add(CompiledContent.Child(nodes.Count));
            nodes.Add(new CompiledNodeDefinition("scrollpanel", id: "earlier-panel", tag: "div",
                properties: [new CompiledPropertyValue("viewport-height", CompiledValue.From(80d))]));
        }
        children.Add(CompiledContent.Child(nodes.Count));
        nodes.Add(new CompiledNodeDefinition("linklabel", id: "factory-link", tag: "span",
            properties: [new CompiledPropertyValue("text", CompiledValue.From("Authored link"))],
            events: [new CompiledEventBinding("Click", "link-click")]));
        nodes[0] = new CompiledNodeDefinition("element", content: children);
        return new CompiledUiDescription(nodes);
    }

    private static PreparedUi PrepareLinkLabel(bool addScrollPanel, CompiledUiRegistry registry) =>
        CompiledUiLoader.Prepare(LinkLabelFactoryDescription(addScrollPanel),
            new Dictionary<string, EventHandler> { ["link-click"] = static (_, _) => { } }, registry);

    private static CompiledUiDescription ImageFactoryDescription(bool addScrollPanel)
    {
        var children = new List<CompiledContent>();
        var nodes = new List<CompiledNodeDefinition> { new("element") };
        if (addScrollPanel)
        {
            children.Add(CompiledContent.Child(nodes.Count));
            nodes.Add(new CompiledNodeDefinition("scrollpanel", id: "earlier-panel", tag: "div",
                properties: [new CompiledPropertyValue("viewport-height", CompiledValue.From(80d))]));
        }
        children.Add(CompiledContent.Child(nodes.Count));
        nodes.Add(new CompiledNodeDefinition("image", id: "factory-image", tag: "img",
            properties: [new CompiledPropertyValue("png-base64", CompiledValue.From(Convert.ToBase64String(OnePixelPng)))]));
        nodes[0] = new CompiledNodeDefinition("element", content: children);
        return new CompiledUiDescription(nodes);
    }

    [Test]
    public void Rejected_datagrid_with_its_original_rows_is_disposed()
    {
        TrackingDataGrid? rejectedGrid = null;
        var registry = CompiledUiRegistry.CreateDefault()
            .UseControlFactory<TrackingDataGrid>("datagrid", _ =>
            {
                rejectedGrid = new TrackingDataGrid(
                    [new DataGridColumn("Name", 120)],
                    [new[] { "Wrong" }]);
                return rejectedGrid;
            });
        var description = new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("datagrid", id: "grid", tag: "div", properties:
                [new CompiledPropertyValue("model", CompiledValue.From(
                    "{\"columns\":[{\"header\":\"Name\",\"width\":120}],\"rows\":[[\"Expected\"]]}"))])
        ]);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => CompiledUiLoader.Prepare(description, registry: registry))!;

        Assert.That(error.Message, Is.EqualTo("The DataGrid factory must supply the complete compiled tuple."));
        Assert.That(rejectedGrid, Is.Not.Null);
        Assert.That(rejectedGrid!.IsDisposed, Is.True);
        Assert.That(rejectedGrid.DisposeCount, Is.EqualTo(1));
    }

    [TestCase(false, false, false)]
    [TestCase(false, false, true)]
    [TestCase(false, true, false)]
    [TestCase(false, true, true)]
    [TestCase(true, false, false)]
    [TestCase(true, false, true)]
    [TestCase(true, true, false)]
    [TestCase(true, true, true)]
    public void DatePicker_factory_must_return_the_requested_mode_and_authored_date(
        bool requestedMasked, bool returnedMasked, bool addScrollPanel)
    {
        DateOnly authoredDate = new(2026, 11, 23);
        TrackingDatePicker? returnedPicker = null;
        TrackingScrollPanel? earlierPanel = null;
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault()
            .UseControlFactory<TrackingDatePicker>("datepicker", construction =>
            {
                CompiledControlConstructionData.DatePicker data =
                    construction.GetData<CompiledControlConstructionData.DatePicker>();
                Assert.That(data.SelectedDate, Is.EqualTo(authoredDate));
                Assert.That(data.Masked, Is.EqualTo(requestedMasked));
                Assert.That(construction.Kind, Is.EqualTo("datepicker"));
                Assert.That(construction.Id, Is.EqualTo("factory-picker"));
                return returnedPicker = new TrackingDatePicker(data.SelectedDate,
                    returnedMasked ? PickerInputMode.Masked : PickerInputMode.Standard);
            });
        if (addScrollPanel)
            registry.UseControlFactory<TrackingScrollPanel>("scrollpanel", construction =>
            {
                Assert.That(construction.Id, Is.EqualTo("earlier-panel"));
                return earlierPanel = new TrackingScrollPanel(80);
            });

        CompiledUiDescription description = PickerFactoryDescription("datepicker", requestedMasked, addScrollPanel,
            authoredDate: authoredDate);

        if (requestedMasked == returnedMasked)
        {
            using PreparedUi prepared = CompiledUiLoader.Prepare(description, registry: registry);
            Assert.That(returnedPicker, Is.Not.Null);
            Assert.That(returnedPicker!.IsMasked, Is.EqualTo(requestedMasked));
            Assert.That(returnedPicker.SelectedDate, Is.EqualTo(authoredDate));
            Assert.That(returnedPicker.Id, Is.EqualTo("factory-picker"));
            Assert.That(returnedPicker.DisposeCount, Is.Zero);
            Assert.That(prepared.Instance.Find<TrackingDatePicker>("factory-picker"), Is.SameAs(returnedPicker));
            prepared.Dispose();
            Assert.That(returnedPicker.DisposeCount, Is.EqualTo(1));
        }
        else
        {
            InvalidOperationException error = Assert.Throws<InvalidOperationException>(
                () => CompiledUiLoader.Prepare(description, registry: registry))!;
            Assert.That(error.Message, Is.EqualTo("The reserved 'datepicker' kind must preserve its compiled picker mode."));
            Assert.That(returnedPicker, Is.Not.Null);
            Assert.That(returnedPicker!.IsDisposed, Is.True);
            Assert.That(returnedPicker.DisposeCount, Is.EqualTo(1));
        }

        if (addScrollPanel)
        {
            Assert.That(earlierPanel, Is.Not.Null);
            Assert.That(earlierPanel!.IsDisposed, Is.True);
            Assert.That(earlierPanel.DisposeCount, Is.EqualTo(1));
        }
    }

    [TestCase(false, false, false)]
    [TestCase(false, false, true)]
    [TestCase(false, true, false)]
    [TestCase(false, true, true)]
    [TestCase(true, false, false)]
    [TestCase(true, false, true)]
    [TestCase(true, true, false)]
    [TestCase(true, true, true)]
    public void TimePicker_factory_must_return_the_requested_mode_and_authored_time(
        bool requestedMasked, bool returnedMasked, bool addScrollPanel)
    {
        TimeOnly authoredTime = new(13, 14, 15);
        TrackingTimePicker? returnedPicker = null;
        TrackingScrollPanel? earlierPanel = null;
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault()
            .UseControlFactory<TrackingTimePicker>("timepicker", construction =>
            {
                CompiledControlConstructionData.TimePicker data =
                    construction.GetData<CompiledControlConstructionData.TimePicker>();
                Assert.That(data.SelectedTime, Is.EqualTo(authoredTime));
                Assert.That(data.Masked, Is.EqualTo(requestedMasked));
                Assert.That(data.Precision, Is.EqualTo(TimePickerPrecision.Seconds));
                Assert.That(construction.Kind, Is.EqualTo("timepicker"));
                Assert.That(construction.Id, Is.EqualTo("factory-picker"));
                if (returnedMasked != requestedMasked)
                    return returnedPicker = new TrackingTimePicker(data.SelectedTime,
                        returnedMasked ? PickerInputMode.Masked : PickerInputMode.Standard);
                return returnedPicker = new TrackingTimePicker(construction);
            });
        if (addScrollPanel)
            registry.UseControlFactory<TrackingScrollPanel>("scrollpanel", construction =>
            {
                Assert.That(construction.Id, Is.EqualTo("earlier-panel"));
                return earlierPanel = new TrackingScrollPanel(80);
            });

        CompiledUiDescription description = PickerFactoryDescription("timepicker", requestedMasked, addScrollPanel,
            authoredTime: authoredTime);

        if (requestedMasked == returnedMasked)
        {
            using PreparedUi prepared = CompiledUiLoader.Prepare(description, registry: registry);
            Assert.That(returnedPicker, Is.Not.Null);
            Assert.That(returnedPicker!.IsMasked, Is.EqualTo(requestedMasked));
            Assert.That(returnedPicker.SelectedTime, Is.EqualTo(authoredTime));
            Assert.That(returnedPicker.Id, Is.EqualTo("factory-picker"));
            Assert.That(returnedPicker.DisposeCount, Is.Zero);
            Assert.That(prepared.Instance.Find<TrackingTimePicker>("factory-picker"), Is.SameAs(returnedPicker));
            prepared.Dispose();
            Assert.That(returnedPicker.DisposeCount, Is.EqualTo(1));
        }
        else
        {
            InvalidOperationException error = Assert.Throws<InvalidOperationException>(
                () => CompiledUiLoader.Prepare(description, registry: registry))!;
            Assert.That(error.Message, Is.EqualTo("The reserved 'timepicker' kind must preserve its authored constructor time, mode, precision and working parts."));
            Assert.That(returnedPicker, Is.Not.Null);
            Assert.That(returnedPicker!.IsDisposed, Is.True);
            Assert.That(returnedPicker.DisposeCount, Is.EqualTo(1));
        }

        if (addScrollPanel)
        {
            Assert.That(earlierPanel, Is.Not.Null);
            Assert.That(earlierPanel!.IsDisposed, Is.True);
            Assert.That(earlierPanel.DisposeCount, Is.EqualTo(1));
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void TimePicker_factory_receives_authored_minute_precision(bool masked)
    {
        TimeOnly authoredTime = new(9, 30, 0);
        TrackingTimePicker? returnedPicker = null;
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault()
            .UseControlFactory<TrackingTimePicker>("timepicker", construction =>
            {
                CompiledControlConstructionData.TimePicker data =
                    construction.GetData<CompiledControlConstructionData.TimePicker>();
                Assert.That(data.SelectedTime, Is.EqualTo(authoredTime));
                Assert.That(data.Masked, Is.EqualTo(masked));
                Assert.That(data.Precision, Is.EqualTo(TimePickerPrecision.Minutes));
                return returnedPicker = new TrackingTimePicker(construction);
            });

        CompiledUiDescription description = PickerFactoryDescription("timepicker", masked, addScrollPanel: false,
            authoredTime: authoredTime, precision: TimePickerPrecision.Minutes);
        using PreparedUi prepared = CompiledUiLoader.Prepare(description, registry: registry);

        Assert.That(returnedPicker, Is.Not.Null);
        Assert.That(returnedPicker!.SelectedTime, Is.EqualTo(authoredTime));
        Assert.That(returnedPicker.Precision, Is.EqualTo(TimePickerPrecision.Minutes));
        Assert.That(returnedPicker.IsMasked, Is.EqualTo(masked));
        Assert.That(prepared.Instance.Find<TrackingTimePicker>("factory-picker"), Is.SameAs(returnedPicker));
    }

    [Test]
    public void DatePicker_factory_rejection_disposes_the_returned_tree()
    {
        var picker = new TrackingDatePicker(new DateOnly(2026, 11, 23), PickerInputMode.Masked);
        var factoryChild = new UiElement();
        picker.AddChild(factoryChild);
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault()
            .UseControlFactory<TrackingDatePicker>("datepicker", _ => picker);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() =>
            CompiledUiLoader.Prepare(PickerFactoryDescription("datepicker", requestedMasked: false,
                addScrollPanel: false, authoredDate: new DateOnly(2026, 11, 23)), registry: registry))!;

        Assert.That(error.Message, Is.EqualTo("The reserved 'datepicker' kind must preserve its compiled picker mode."));
        Assert.That(picker.IsDisposed, Is.True);
        Assert.That(picker.DisposeCount, Is.EqualTo(1));
        Assert.That(factoryChild.IsDisposed, Is.True);
    }

    [Test]
    public void TimePicker_factory_rejection_disposes_the_returned_tree()
    {
        var picker = new TrackingTimePicker(new TimeOnly(13, 14, 15), PickerInputMode.Masked);
        var factoryChild = new UiElement();
        picker.AddChild(factoryChild);
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault()
            .UseControlFactory<TrackingTimePicker>("timepicker", _ => picker);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() =>
            CompiledUiLoader.Prepare(PickerFactoryDescription("timepicker", requestedMasked: false,
                addScrollPanel: false, authoredTime: new TimeOnly(13, 14, 15)), registry: registry))!;

        Assert.That(error.Message, Is.EqualTo("The reserved 'timepicker' kind must preserve its authored constructor time, mode, precision and working parts."));
        Assert.That(picker.IsDisposed, Is.True);
        Assert.That(picker.DisposeCount, Is.EqualTo(1));
        Assert.That(factoryChild.IsDisposed, Is.True);
    }

    private static CompiledUiDescription PickerFactoryDescription(string kind, bool requestedMasked,
        bool addScrollPanel, DateOnly? authoredDate = null, TimeOnly? authoredTime = null,
        TimePickerPrecision precision = TimePickerPrecision.Seconds)
    {
        var rootChildren = new List<CompiledContent>();
        var nodes = new List<CompiledNodeDefinition> { new("element") };
        if (addScrollPanel)
        {
            rootChildren.Add(CompiledContent.Child(nodes.Count));
            nodes.Add(new CompiledNodeDefinition("scrollpanel", id: "earlier-panel", tag: "div",
                properties: [new CompiledPropertyValue("viewport-height", CompiledValue.From(80d))]));
        }
        rootChildren.Add(CompiledContent.Child(nodes.Count));
        var properties = new List<CompiledPropertyValue>
        {
            kind == "datepicker"
                ? new CompiledPropertyValue("selected-date", CompiledValue.From(authoredDate!.Value.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)))
                : new CompiledPropertyValue("selected-time", CompiledValue.From(authoredTime!.Value.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)))
        };
        if (requestedMasked)
            properties.Add(new CompiledPropertyValue("picker-mode", CompiledValue.From("masked")));
        if (kind == "timepicker" && precision == TimePickerPrecision.Minutes)
            properties.Add(new CompiledPropertyValue("time-precision", CompiledValue.From("minutes")));
        nodes.Add(new CompiledNodeDefinition(kind, id: "factory-picker", tag: "div", properties: properties));
        nodes[0] = new CompiledNodeDefinition("element", content: rootChildren);
        return new CompiledUiDescription(nodes);
    }

    private static CompiledUiDescription PropertyGridFactoryDescription(bool addScrollPanel, string expectedValue)
    {
        var children = addScrollPanel
            ? new[] { CompiledContent.Child(1), CompiledContent.Child(2) }
            : new[] { CompiledContent.Child(1) };
        var nodes = new List<CompiledNodeDefinition> { new("element", content: children) };
        if (addScrollPanel)
            nodes.Add(new CompiledNodeDefinition("scrollpanel", id: "panel", tag: "div", properties:
                [new CompiledPropertyValue("viewport-height", CompiledValue.From(80d))]));
        nodes.Add(new CompiledNodeDefinition("propertygrid", id: "grid", tag: "div", properties:
            [new CompiledPropertyValue("model", CompiledValue.From(
                $"{{\"items\":[{{\"key\":\"value\",\"name\":\"Value\",\"value\":\"{expectedValue}\",\"isReadOnly\":false}}]}}"))]));
        return new CompiledUiDescription(nodes);
    }

    private sealed class TrackingPropertyGrid : PropertyGrid
    {
        private readonly IDisposable _disposeRegistration;
        internal int DisposeCount { get; private set; }

        internal TrackingPropertyGrid(IEnumerable<PropertyGridItem> items) : base(items)
        {
            _disposeRegistration = RegisterBeforeDisposeCallback(() => DisposeCount++);
        }
    }

    private sealed class TrackingLinkLabel : LinkLabel
    {
        private readonly IDisposable _disposeRegistration;
        internal int DisposeCount { get; private set; }
        internal int TextDisposeCount { get; set; }

        internal TrackingLinkLabel(string text) : base(text) =>
            _disposeRegistration = RegisterBeforeDisposeCallback(() => DisposeCount++);
    }

    private sealed class FactorySubscribedLinkLabel : LinkLabel
    {
        internal int ClickCount { get; private set; }

        internal FactorySubscribedLinkLabel() : base()
        {
            Click += (_, _) => ClickCount++;
            IsEnabled = false;
            IsEnabled = true;
        }
    }

    private sealed class FactorySubscribedComboBox : ComboBox
    {
        internal List<ComboBoxValueChangedEventArgs> Changes { get; } = [];

        internal FactorySubscribedComboBox(CompiledControlConstruction construction) : base(construction)
        {
            ValueChanged += (_, args) => Changes.Add(args);
            IsTabStop = false;
        }
    }

    private sealed class FactorySubscribedCalendar : Calendar
    {
        internal List<CalendarSelectionChangedEventArgs> Changes { get; } = [];

        internal FactorySubscribedCalendar(CompiledControlConstruction construction) : base(construction)
        {
            SelectionChanged += (_, args) => Changes.Add(args);
            DateOnly initialMonth = DisplayMonth;
            DisplayMonth = initialMonth.AddMonths(1);
            DisplayMonth = initialMonth;
        }
    }

    private sealed class AdoptedRangeSlider : RangeSlider
    {
        private readonly UiElement _foreignOwner;

        internal List<(int Lower, int Upper)> Selections { get; } = [];

        internal AdoptedRangeSlider(UiElement foreignOwner)
        {
            _foreignOwner = foreignOwner;
            SelectionChanged += (_, args) =>
            {
                Selections.Add((args.LowerValue, args.UpperValue));
                _foreignOwner.AddChild(this);
            };
        }
    }

    private sealed class AdoptedSlider : Slider
    {
        private readonly UiElement? _foreignOwner;

        internal List<int> Values { get; } = [];

        internal AdoptedSlider(UiElement? foreignOwner = null)
        {
            _foreignOwner = foreignOwner;
            ValueChanged += (_, args) =>
            {
                Values.Add(args.Value);
                if (Values.Count == 1 && _foreignOwner is not null) _foreignOwner.AddChild(this);
            };
        }
    }

    private sealed class TrackingImage : Image
    {
        private readonly IDisposable _disposeRegistration;
        internal int DisposeCount { get; private set; }
        internal int ChildDisposeCount { get; set; }

        internal TrackingImage() =>
            _disposeRegistration = RegisterBeforeDisposeCallback(() => DisposeCount++);
    }

    private sealed class TrackingScrollPanel : ScrollPanel
    {
        private readonly IDisposable _disposeRegistration;
        internal int DisposeCount { get; private set; }

        internal TrackingScrollPanel(double height) : base(height)
        {
            _disposeRegistration = RegisterBeforeDisposeCallback(() => DisposeCount++);
        }
    }

    private sealed class TrackingDataGrid : DataGrid
    {
        private readonly IDisposable _disposeRegistration;
        internal int DisposeCount { get; private set; }

        internal TrackingDataGrid(IEnumerable<DataGridColumn> columns, IEnumerable<IReadOnlyList<string>> rows) : base(columns, rows)
        {
            _disposeRegistration = RegisterBeforeDisposeCallback(() => DisposeCount++);
        }
    }

    private sealed class TrackingDatePicker : DatePicker
    {
        private readonly IDisposable _disposeRegistration;
        internal int DisposeCount { get; private set; }

        internal TrackingDatePicker(DateOnly date, PickerInputMode mode) : base(date, mode)
        {
            _disposeRegistration = RegisterBeforeDisposeCallback(() => DisposeCount++);
        }
    }

    private sealed class TrackingTimePicker : TimePicker
    {
        private readonly IDisposable _disposeRegistration;
        internal int DisposeCount { get; private set; }

        internal TrackingTimePicker(TimeOnly time, PickerInputMode mode) : base(time, mode)
        {
            _disposeRegistration = RegisterBeforeDisposeCallback(() => DisposeCount++);
        }

        internal TrackingTimePicker(CompiledControlConstruction construction) : base(construction)
        {
            _disposeRegistration = RegisterBeforeDisposeCallback(() => DisposeCount++);
        }
    }

    private sealed class ReparentingListView : ListView
    {
        internal static UiElement? ExternalParent { get; set; }
        internal static ReparentingListView? LastCreated { get; private set; }

        internal ReparentingListView(CompiledControlConstruction construction) : base(construction)
        {
            LastCreated = this;
        }

        protected override void OnSelectionChanged(ListViewSelectionChangedEventArgs args)
        {
            base.OnSelectionChanged(args);
            if (args.NewItem is not null) ExternalParent!.AddChild(this);
        }
    }

    private sealed class ModelChangingListView : ListView
    {
        internal static string? Change { get; set; }

        internal ModelChangingListView(CompiledControlConstruction construction) : base(construction) { }

        protected override void OnSelectionChanged(ListViewSelectionChangedEventArgs args)
        {
            base.OnSelectionChanged(args);
            if (args.NewItem is null) return;

            if (Change == "cells")
                args.NewItem.SetCellText(0, "Changed");
            else if (Change == "order")
                SortItems((left, right) => string.Compare(right.Cells[0], left.Cells[0], StringComparison.Ordinal));
        }
    }
}
