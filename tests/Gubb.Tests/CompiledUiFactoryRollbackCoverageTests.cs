using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

public sealed class CompiledUiFactoryRollbackCoverageTests
{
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
        registry.Kinds["treeview"] = new CompiledUiRegistry.KindDefinition(() => tree = TreeView.CreateForCompiledLoading(), element => element is TreeView);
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
        Assert.That(tree!.IsDisposed, Is.False);
        Assert.That(adoptedPart, Is.Not.Null);
        Assert.That(adoptedPart!.IsDisposed, Is.False);
        Assert.That(adoptedPart.Parent, Is.SameAs(adoptedOwner));
        Assert.That(adoptedOwner, Is.Not.Null);
        Assert.That(adoptedOwner!.IsDisposed, Is.False);
        Assert.That(independent!.IsDisposed, Is.True);

        mutateScaffold = false;
        PreparedUi prepared = CompiledUiLoader.Prepare(description, registry: registry);
        Assert.That(tree.IsDisposed, Is.False);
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
    public void Failed_load_detaches_field_without_disposing_foreign_child_added_during_factory_creation()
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
        Assert.That(external!.IsDisposed, Is.False);
        Assert.That(external.Parent, Is.Null);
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
            Assert.That(earlierPanel!.IsDisposed, Is.False,
                "The existing ScrollPanel ownership guard keeps its captured panel available after a failed load.");
            Assert.That(earlierPanel.DisposeCount, Is.Zero);
            Assert.That(earlierPanel.Content.Parent, Is.SameAs(earlierPanel.Viewport));
            Assert.That(earlierPanel.Viewport.Parent?.Parent, Is.SameAs(earlierPanel));
            Assert.That(earlierPanel.VerticalScrollBar.IsDisposed, Is.False);
            earlierPanel.Dispose();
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
            if (requestedMasked == returnedMasked)
            {
                Assert.That(earlierPanel!.IsDisposed, Is.True);
                Assert.That(earlierPanel.DisposeCount, Is.EqualTo(1));
            }
            else
            {
                Assert.That(earlierPanel!.IsDisposed, Is.False,
                    "A failed picker load keeps the earlier captured ScrollPanel available to its owner.");
                Assert.That(earlierPanel.DisposeCount, Is.Zero);
                earlierPanel.Dispose();
                Assert.That(earlierPanel.DisposeCount, Is.EqualTo(1));
            }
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
                Assert.That(construction.Kind, Is.EqualTo("timepicker"));
                Assert.That(construction.Id, Is.EqualTo("factory-picker"));
                TimeOnly factoryInitialTime = returnedMasked ? data.SelectedTime : TimeOnly.MinValue;
                return returnedPicker = new TrackingTimePicker(factoryInitialTime,
                    returnedMasked ? PickerInputMode.Masked : PickerInputMode.Standard);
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
            Assert.That(error.Message, Is.EqualTo("The reserved 'timepicker' kind must preserve its requested picker mode."));
            Assert.That(returnedPicker, Is.Not.Null);
            Assert.That(returnedPicker!.IsDisposed, Is.True);
            Assert.That(returnedPicker.DisposeCount, Is.EqualTo(1));
        }

        if (addScrollPanel)
        {
            Assert.That(earlierPanel, Is.Not.Null);
            if (requestedMasked == returnedMasked)
            {
                Assert.That(earlierPanel!.IsDisposed, Is.True);
                Assert.That(earlierPanel.DisposeCount, Is.EqualTo(1));
            }
            else
            {
                Assert.That(earlierPanel!.IsDisposed, Is.False,
                    "A failed picker load keeps the earlier captured ScrollPanel available to its owner.");
                Assert.That(earlierPanel.DisposeCount, Is.Zero);
                earlierPanel.Dispose();
                Assert.That(earlierPanel.DisposeCount, Is.EqualTo(1));
            }
        }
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

        Assert.That(error.Message, Is.EqualTo("The reserved 'timepicker' kind must return a fresh TimePicker with original parts."));
        Assert.That(picker.IsDisposed, Is.True);
        Assert.That(picker.DisposeCount, Is.EqualTo(1));
        Assert.That(factoryChild.IsDisposed, Is.True);
    }

    private static CompiledUiDescription PickerFactoryDescription(string kind, bool requestedMasked,
        bool addScrollPanel, DateOnly? authoredDate = null, TimeOnly? authoredTime = null)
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
}
