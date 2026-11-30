using System.ComponentModel;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Runtime.CompilerServices;
using Gubb.Controls;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class UiBindingTests
{
    [Test]
    public void Text_binding_copies_initial_value_and_ignores_unrelated_notifications()
    {
        var model = new TextModel("initial");
        var target = new TextBox();
        using IDisposable binding = BindText(target, model);

        Assert.That(target.Text, Is.EqualTo("initial"));
        model.Raise("Other");
        Assert.That(target.Text, Is.EqualTo("initial"));
        model.Value = "next";
        Assert.That(target.Text, Is.EqualTo("next"));
    }

    [Test]
    public void Text_target_edit_updates_model_and_model_canonicalisation_returns_to_target()
    {
        var model = new TextModel("start");
        var target = new TextBox();
        using IDisposable binding = UiBinding.BindText(target, model, nameof(model.Value),
            source => source.Value, (source, value) => source.SetCanonical(value));

        target.Text = "  edited  ";
        Assert.That(model.Value, Is.EqualTo("edited"));
        Assert.That(target.Text, Is.EqualTo("edited"));
        Assert.That(model.SetCount, Is.EqualTo(1));
    }

    [Test]
    public void Text_binding_accepts_empty_or_all_property_notifications()
    {
        var model = new TextModel("one"); var target = new TextBox();
        using IDisposable binding = BindText(target, model);
        model.SetWithoutNotification("two");
        model.Raise(null);
        Assert.That(target.Text, Is.EqualTo("two"));
        model.SetWithoutNotification("three");
        model.Raise(string.Empty);
        Assert.That(target.Text, Is.EqualTo("three"));
    }

    [Test]
    public void Check_binding_copies_both_directions_and_preserves_single_updates()
    {
        var model = new BoolModel(true); var target = new CheckBox();
        using IDisposable binding = UiBinding.BindChecked(target, model, nameof(model.Value),
            source => source.Value, (source, value) => source.Value = value);
        Assert.That(target.IsChecked, Is.True);
        model.Value = false;
        Assert.That(target.IsChecked, Is.False);
        target.IsChecked = true;
        Assert.That(model.Value, Is.True);
        Assert.That(model.SetCount, Is.EqualTo(2));
    }

    [Test]
    public void Binding_rejects_a_second_live_binding_on_the_same_target()
    {
        var first = new TextModel("first"); var second = new TextModel("second"); var target = new TextBox();
        using IDisposable binding = BindText(target, first);
        Assert.Throws<InvalidOperationException>(() => BindText(target, second));
        Assert.That(target.Text, Is.EqualTo("first"));
        Assert.That(first.ListenerCount, Is.EqualTo(1));
        Assert.That(second.ListenerCount, Is.Zero);
    }

    [Test]
    public void Disposing_text_binding_removes_model_and_target_subscriptions()
    {
        var model = new TextModel("start"); var target = new TextBox();
        IDisposable binding = BindText(target, model);
        Assert.That(model.ListenerCount, Is.EqualTo(1));
        binding.Dispose(); binding.Dispose();
        Assert.That(model.ListenerCount, Is.Zero);
        target.Text = "local";
        model.Value = "model";
        Assert.That(target.Text, Is.EqualTo("local"));
    }

    [Test]
    public void Target_disposal_disconnects_binding_and_releases_model()
    {
        var model = new TextModel("start"); var target = new TextBox();
        _ = BindText(target, model);
        target.Dispose();
        Assert.That(model.ListenerCount, Is.Zero);
        int readsAfterDispose = model.ReadCount;
        model.Value = "later";
        Assert.That(model.ReadCount, Is.EqualTo(readsAfterDispose));
    }

    [Test]
    public void Invalid_initial_model_value_fails_setup_and_removes_subscription()
    {
        var model = new TextModel("line\nbreak"); var target = new TextBox();
        Assert.Throws<ArgumentException>(() => BindText(target, model));
        Assert.That(model.ListenerCount, Is.Zero);
        Assert.That(target.Text, Is.Empty);
        target.Text = "after failure";
        Assert.That(target.Text, Is.EqualTo("after failure"));
        using IDisposable recovered = BindText(target, new TextModel("recovered"));
        Assert.That(target.Text, Is.EqualTo("recovered"));
    }

    [Test]
    public void Escaping_model_setter_exception_disconnects_binding()
    {
        var model = new TextModel("initial"); var target = new TextBox();
        using IDisposable binding = UiBinding.BindText(target, model, nameof(model.Value), source => source.Value,
            (_, _) => throw new InvalidOperationException("setter"));
        Assert.Throws<InvalidOperationException>(() => target.Text = "edit");
        Assert.That(model.ListenerCount, Is.Zero);
        model.Value = "later";
        Assert.That(target.Text, Is.EqualTo("edit"));
    }

    [Test]
    public void Check_binding_canonicalises_model_feedback_without_duplicate_setter_calls()
    {
        var model = new BoolModel(false); var target = new CheckBox();
        using IDisposable binding = UiBinding.BindChecked(target, model, nameof(model.Value), source => source.Value,
            (source, value) => source.SetCanonical(value));
        target.IsChecked = true;
        Assert.That(model.Value, Is.True);
        Assert.That(target.IsChecked, Is.True);
        Assert.That(model.SetCount, Is.EqualTo(1));
    }

    [Test]
    public void One_way_label_binding_refreshes_named_property_and_replaces_source()
    {
        var first = new TextModel("first"); var replacement = new TextModel("replacement"); var label = new Label();
        using var binding = new OneWayLabelBinding<TextModel>(label, first, nameof(first.Value), source => source.Value,
            (target, value) => target.Text = value);
        Assert.That(label.Text, Is.EqualTo("first"));
        first.Raise("Other");
        Assert.That(label.Text, Is.EqualTo("first"));
        binding.ReplaceSource(replacement);
        Assert.That(label.Text, Is.EqualTo("replacement"));
        Assert.That(first.ListenerCount, Is.Zero);
        Assert.That(replacement.ListenerCount, Is.EqualTo(1));
        first.Value = "stale";
        Assert.That(label.Text, Is.EqualTo("replacement"));
        replacement.Value = "new";
        Assert.That(label.Text, Is.EqualTo("new"));
    }

    [Test]
    public void One_way_target_disposal_unsubscribes_and_explicit_dispose_is_idempotent()
    {
        var model = new TextModel("initial"); var label = new Label();
        var binding = new OneWayLabelBinding<TextModel>(label, model, nameof(model.Value), source => source.Value,
            (target, value) => target.Text = value);
        label.Dispose();
        Assert.That(model.ListenerCount, Is.Zero);
        binding.Dispose();
        Assert.That(model.ListenerCount, Is.Zero);
    }

    [Test]
    public void One_way_getter_exception_is_reported_and_subscription_is_removed()
    {
        var model = new TextModel("start"); var label = new Label(); int reads = 0;
        using var binding = new OneWayLabelBinding<TextModel>(label, model, nameof(model.Value), _ =>
        {
            reads++;
            if (reads > 1) throw new InvalidOperationException("getter");
            return "initial";
        }, (target, value) => target.Text = value);
        Assert.Throws<InvalidOperationException>(() => model.Value = "boom");
        Assert.That(model.ListenerCount, Is.Zero);
        model.Value = "later";
        Assert.That(reads, Is.EqualTo(2));
        Assert.That(label.Text, Is.EqualTo("initial"));
    }

    [Test]
    public void One_way_setter_exception_is_reported_and_subscription_is_removed()
    {
        var model = new TextModel("start");
        var label = new Label();
        int writes = 0;
        using var binding = new OneWayLabelBinding<TextModel>(label, model, nameof(model.Value), source => source.Value,
            (target, value) =>
            {
                if (++writes > 1) throw new InvalidOperationException("setter");
                target.Text = value;
            });
        Assert.Throws<InvalidOperationException>(() => model.Value = "boom");
        Assert.That(model.ListenerCount, Is.Zero);
        model.Value = "later";
        Assert.That(model.ListenerCount, Is.Zero);
    }

    [Test]
    public void Binding_disposal_from_another_thread_is_rejected_without_retiring_binding()
    {
        var model = new TextModel("start");
        var target = new TextBox();
        IDisposable binding = BindText(target, model);
        Assert.That(RunOnWorker(binding.Dispose), Is.TypeOf<InvalidOperationException>());
        Assert.That(model.ListenerCount, Is.EqualTo(1));
        binding.Dispose();
        Assert.That(model.ListenerCount, Is.Zero);
    }

    [Test]
    public void Generic_two_way_slider_definition_uses_value_publication_and_copies_both_directions()
    {
        var model = new IntModel(20); var slider = new Slider();
        using IDisposable binding = UiBinding.BindTwoWay(slider, UiBindingProperties.SliderValue, model,
            nameof(model.Value), source => source.Value, (source, value) => source.Value = value);
        Assert.That(slider.Value, Is.EqualTo(20));
        slider.Value = 34;
        Assert.That(model.Value, Is.EqualTo(34));
        model.Value = 61;
        Assert.That(slider.Value, Is.EqualTo(61));
    }

    [Test]
    public void Slider_binding_keeps_out_of_range_model_values_until_an_effective_target_change()
    {
        var model = new IntModel(150);
        var slider = new Slider();
        using IDisposable binding = UiBinding.BindTwoWay(slider, UiBindingProperties.SliderValue, model,
            nameof(model.Value), source => source.Value, (source, value) => source.Value = value);

        Assert.That(slider.Value, Is.EqualTo(100));
        Assert.That(model.Value, Is.EqualTo(150));
        Assert.That(model.SetCount, Is.Zero);

        model.Value = 175;
        Assert.That(slider.Value, Is.EqualTo(100));
        Assert.That(model.SetCount, Is.EqualTo(1));

        slider.Value = 99;
        Assert.That(model.Value, Is.EqualTo(99));
        Assert.That(model.SetCount, Is.EqualTo(2));
    }

    [Test]
    public void Slider_binding_does_not_write_back_when_a_model_value_clamps_to_the_current_bound()
    {
        var model = new IntModel(40);
        var slider = new Slider();
        using IDisposable binding = UiBinding.BindTwoWay(slider, UiBindingProperties.SliderValue, model,
            nameof(model.Value), source => source.Value, (source, value) => source.Value = value);

        model.Value = 150;

        Assert.That(slider.Value, Is.EqualTo(100));
        Assert.That(model.Value, Is.EqualTo(150));
        Assert.That(model.SetCount, Is.EqualTo(1));
    }

    [Test]
    public void Slider_binding_applies_a_model_value_after_its_range_expands_and_round_trips_an_edit()
    {
        var model = new IntModel(150);
        var slider = new Slider();
        using IDisposable binding = UiBinding.BindTwoWay(slider, UiBindingProperties.SliderValue, model,
            nameof(model.Value), source => source.Value, (source, value) => source.Value = value);

        Assert.That(slider.Value, Is.EqualTo(100));
        Assert.That(model.Value, Is.EqualTo(150));
        Assert.That(model.SetCount, Is.Zero);

        slider.SetRange(0, 200);
        model.Value = 150;
        Assert.That(slider.Value, Is.EqualTo(150));
        Assert.That(model.Value, Is.EqualTo(150));
        Assert.That(model.SetCount, Is.EqualTo(1));

        slider.Value = 175;
        Assert.That(model.Value, Is.EqualTo(175));
        Assert.That(slider.Value, Is.EqualTo(175));
        Assert.That(model.SetCount, Is.EqualTo(2));
    }
    [Test]
    public void Generic_subscription_notification_during_setup_does_not_override_initial_model_value()
    {
        var model = new IntModel(20); var slider = new Slider();
        var property = new UiBindingProperty<Slider, int>(nameof(Slider.Value),
            target => target.Value, (target, value) => target.Value = value, target => target.ValuePublicationRevision,
            (target, changed) =>
            {
                EventHandler<SliderValueChangedEventArgs> handler = (_, _) => changed();
                target.ValueChanged += handler;
                target.Value = 9;
                changed();
                return new ActionRemoval(() => target.ValueChanged -= handler);
            });
        using IDisposable binding = UiBinding.BindTwoWay(slider, property, model,
            nameof(model.Value), source => source.Value, (source, value) => source.Value = value);
        Assert.That(slider.Value, Is.EqualTo(20));
        Assert.That(model.Value, Is.EqualTo(20));
        Assert.That(model.SetCount, Is.Zero);
    }
    [Test]
    public void Generic_and_convenience_routes_share_one_target_property_reservation()
    {
        var model = new TextModel("generic"); var target = new TextBox();
        var property = new UiBindingProperty<Gubb.Ui.UiElement, string>(nameof(TextBox.Text),
            element => ((TextBox)element).Text, (element, value) => ((TextBox)element).Text = value,
            element => ((TextBox)element).TextRevision,
            (element, changed) =>
            {
                var textBox = (TextBox)element;
                EventHandler handler = (_, _) => changed();
                textBox.TextChanged += handler;
                return new ActionRemoval(() => textBox.TextChanged -= handler);
            });
        using IDisposable binding = UiBinding.BindTwoWay<Gubb.Ui.UiElement, string, TextModel>(target, property, model,
            nameof(model.Value), source => source.Value, (source, value) => source.Value = value);
        Assert.Throws<InvalidOperationException>(() => BindText(target, new TextModel("other")));
        Assert.That(target.Text, Is.EqualTo("generic"));
        Assert.That(model.ListenerCount, Is.EqualTo(1));
    }

    [Test]
    public void Generic_subscription_token_returned_after_reentrant_target_disposal_is_disposed()
    {
        var model = new IntModel(1); var target = new Slider(); int removals = 0;
        var property = new UiBindingProperty<Slider, int>("Reentrant", slider => slider.Value,
            (slider, value) => slider.Value = value, slider => slider.ValuePublicationRevision,
            (slider, changed) => { slider.Dispose(); return new ActionRemoval(() => removals++); });
        Assert.Throws<ObjectDisposedException>(() => UiBinding.BindTwoWay(target, property, model,
            nameof(model.Value), source => source.Value, (source, value) => source.Value = value));
        Assert.That(removals, Is.EqualTo(1));
        Assert.That(model.ListenerCount, Is.Zero);
    }

    [Test]
    public void Generic_one_way_binding_updates_a_typed_element_and_retires_with_its_target()
    {
        var model = new TextModel("initial"); var label = new Label();
        using IDisposable binding = UiBinding.BindOneWay(label, model, nameof(model.Value),
            source => source.Value, (target, value) => target.Text = value);
        Assert.That(label.Text, Is.EqualTo("initial"));
        model.Value = "updated";
        Assert.That(label.Text, Is.EqualTo("updated"));
        label.Dispose();
        Assert.That(model.ListenerCount, Is.Zero);
    }

    [Test]
    public void Generic_target_revision_observes_a_nested_target_edit()
    {
        var model = new TextModel("start"); var target = new TextBox();
        var property = new UiBindingProperty<TextBox, string>(nameof(TextBox.Text),
            textBox => textBox.Text, (textBox, value) => textBox.Text = value, textBox => textBox.TextRevision,
            (textBox, changed) =>
            {
                EventHandler handler = (_, _) =>
                {
                    if (textBox.Text == "outer") textBox.Text = "nested";
                    changed();
                };
                textBox.TextChanged += handler;
                return new ActionRemoval(() => textBox.TextChanged -= handler);
            });
        using IDisposable binding = UiBinding.BindTwoWay(target, property, model,
            nameof(model.Value), source => source.Value, (source, value) => source.Value = value);
        target.Text = "outer";
        Assert.That(model.Value, Is.EqualTo("nested"));
    }

    [Test]
    public void Generic_setup_failure_releases_the_property_reservation()
    {
        var target = new TextBox();
        var broken = new UiBindingProperty<TextBox, string>(nameof(TextBox.Text),
            textBox => textBox.Text, (textBox, value) => textBox.Text = value, textBox => textBox.TextRevision,
            (_, _) => throw new InvalidOperationException("subscribe"));
        Assert.Throws<InvalidOperationException>(() => UiBinding.BindTwoWay(target, broken,
            new TextModel("first"), nameof(TextModel.Value), source => source.Value, (source, value) => source.Value = value));
        using IDisposable recovered = BindText(target, new TextModel("recovered"));
        Assert.That(target.Text, Is.EqualTo("recovered"));
    }

    [Test]
    public void Generic_revision_failure_disconnects_and_releases_the_property_reservation()
    {
        var model = new TextModel("initial");
        var target = new TextBox();
        bool throwRevision = false;
        var property = new UiBindingProperty<TextBox, string>(nameof(TextBox.Text),
            textBox => textBox.Text, (textBox, value) => textBox.Text = value,
            textBox => throwRevision ? throw new InvalidOperationException("revision") : textBox.TextRevision,
            (textBox, changed) =>
            {
                EventHandler handler = (_, _) => changed();
                textBox.TextChanged += handler;
                return new ActionRemoval(() => textBox.TextChanged -= handler);
            });
        using IDisposable binding = UiBinding.BindTwoWay(target, property, model,
            nameof(model.Value), source => source.Value, (source, value) => source.Value = value);
        throwRevision = true;

        Assert.That(() => target.Text = "edited", Throws.InvalidOperationException.With.Message.EqualTo("revision"));

        Assert.That(model.ListenerCount, Is.Zero);
        throwRevision = false;
        using IDisposable recovered = BindText(target, new TextModel("recovered"));
        model.Value = "stale";
        Assert.That(target.Text, Is.EqualTo("recovered"));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Generic_value_equality_reentry_cannot_write_through_a_retired_binding(bool replaceBinding)
    {
        var initial = new BindingValue("initial");
        var source = new BindingValueModel(new BindingValue("initial"));
        var replacementSource = new BindingValueModel(new BindingValue("replacement"));
        var target = new EqualityElement(initial);
        IDisposable? binding = null;
        IDisposable? replacementBinding = null;
        binding = UiBinding.BindTwoWay(target, EqualityElement.Property, source,
            nameof(source.Value), model => model.Value, (model, value) => model.Value = value);
        initial.OnCompared = () =>
        {
            initial.OnCompared = null;
            binding!.Dispose();
            if (replaceBinding)
                replacementBinding = UiBinding.BindTwoWay(target, EqualityElement.Property, replacementSource,
                    nameof(replacementSource.Value), model => model.Value, (model, value) => model.Value = value);
        };

        source.Value = new BindingValue("stale");

        Assert.That(source.ListenerCount, Is.Zero);
        if (replaceBinding)
        {
            Assert.That(target.Value, Is.SameAs(replacementSource.Value));
            Assert.That(target.Writes, Is.EqualTo(new[] { replacementSource.Value }));
            Assert.That(replacementSource.ListenerCount, Is.EqualTo(1));
            replacementBinding!.Dispose();
        }
        else
        {
            Assert.That(target.Value, Is.SameAs(initial));
            Assert.That(target.Writes, Is.Empty);
        }
    }

    private sealed class ActionRemoval(Action remove) : IDisposable
    {
        private Action? _remove = remove;
        public void Dispose() => Interlocked.Exchange(ref _remove, null)?.Invoke();
    }

    private sealed class BindingValue(string text) : IEquatable<BindingValue>
    {
        internal string Text { get; } = text;
        internal Action? OnCompared { get; set; }
        public bool Equals(BindingValue? other)
        {
            OnCompared?.Invoke();
            return other is not null && StringComparer.Ordinal.Equals(Text, other.Text);
        }
        public override bool Equals(object? obj) => obj is BindingValue other && Equals(other);
        public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Text);
    }

    private sealed class BindingValueModel(BindingValue value) : INotifyPropertyChanged
    {
        private BindingValue _value = value;
        private PropertyChangedEventHandler? _propertyChanged;
        internal int ListenerCount { get; private set; }
        public event PropertyChangedEventHandler? PropertyChanged
        {
            add { _propertyChanged += value; ListenerCount++; }
            remove { _propertyChanged -= value; ListenerCount--; }
        }
        internal BindingValue Value
        {
            get => _value;
            set { _value = value; _propertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Value))); }
        }
    }

    private sealed class EqualityElement(BindingValue initial) : Gubb.Ui.UiElement
    {
        private BindingValue _value = initial;
        private long _revision;
        internal List<BindingValue> Writes { get; } = [];
        internal BindingValue Value => _value;
        internal event EventHandler? ValueChanged;
        internal static UiBindingProperty<EqualityElement, BindingValue> Property { get; } = new("Value",
            target => target._value, (target, value) => target.SetValue(value), target => target._revision,
            (target, changed) =>
            {
                EventHandler handler = (_, _) => changed();
                target.ValueChanged += handler;
                return new ActionRemoval(() => target.ValueChanged -= handler);
            });
        private void SetValue(BindingValue value)
        {
            _value = value;
            Writes.Add(value);
            _revision++;
            ValueChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    [Test]
    public void Collection_binding_tracks_add_remove_replace_move_and_reset_preserving_rows_and_selection()
    {
        var first = new object(); var second = new object(); var source = new ObservableCollection<object> { first, second };
        var target = new ListBox();
        using IDisposable binding = UiBinding.BindItems(target, source, item => new ListItem(item.ToString() ?? "item"));
        ListItem firstRow = target.Items[0], secondRow = target.Items[1];
        target.SelectedItem = secondRow;

        source.Move(1, 0);
        Assert.That(target.Items, Is.EqualTo(new[] { secondRow, firstRow }));
        Assert.That(target.SelectedItem, Is.SameAs(secondRow));
        source.Add(new object());
        ListItem added = target.Items[2];
        source[0] = new object();
        Assert.That(target.Items[0], Is.Not.SameAs(secondRow));
        Assert.That(target.Items[1], Is.SameAs(firstRow));
        Assert.That(target.Items[2], Is.SameAs(added));
        source.RemoveAt(0);
        Assert.That(target.Items, Is.EqualTo(new[] { firstRow, added }));
        Assert.That(target.SelectedItem, Is.Null);
        source.Clear();
        Assert.That(target.Items, Is.Empty);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Collection_binding_disconnect_during_old_row_unlink_finishes_committed_snapshot(bool clearSource)
    {
        object first = "first", second = "second", replacement = "replacement";
        var source = new ObservableCollection<object> { first, second };
        var target = new ListBox { SelectionMode = ListBoxSelectionMode.Extended };
        IDisposable binding = UiBinding.BindItems(target, source, item => new ListItem(item.ToString() ?? "item"));
        ListItem firstItem = target.Items[0], secondItem = target.Items[1];
        Button firstRow = target.Row(firstItem)!, secondRow = target.Row(secondItem)!;
        target.SelectedItem = secondItem;
        bool disconnected = false;
        target.AttachTreeClassified((node, kind) =>
        {
            if (disconnected || kind != UiChangeKind.Structure || firstRow.Parent is not null) return;
            if (clearSource ? target.Items.Count != 0 : target.Items.Count != 2 || target.Items[0].RawText != replacement.ToString()) return;
            disconnected = true;
            binding.Dispose();
        });

        if (clearSource) source.Clear();
        else source[0] = replacement;

        Assert.That(disconnected, Is.True);
        Assert.That(firstRow.IsDisposed, Is.True);
        if (clearSource)
        {
            Assert.That(target.Items, Is.Empty);
            Assert.That(target.SelectedItems, Is.Empty);
            Assert.That(secondRow.IsDisposed, Is.True);
            Assert.That(target.TabCandidate.IsDisposed, Is.False);
            Assert.That(target.TabCandidate.IsTabStop, Is.True);
            Assert.That(target.TabCandidate.OwnerThreadId, Is.EqualTo(Environment.CurrentManagedThreadId));
            Assert.That(AttachedRows(target), Is.EqualTo(new[] { target.TabCandidate }));
            Assert.That(CountAttachedRow(target, firstRow), Is.Zero);
            Assert.That(CountAttachedRow(target, secondRow), Is.Zero);
            Assert.That(CountAttachedRow(target, target.TabCandidate), Is.EqualTo(1));
        }
        else
        {
            ListItem committed = target.Items[0];
            Button committedRow = target.Row(committed)!;
            Assert.That(target.Items, Is.EqualTo(new[] { committed, secondItem }));
            Assert.That(committed.RawText, Is.EqualTo(replacement.ToString()));
            Assert.That(target.Owns(committed), Is.True);
            Assert.That(committedRow.IsDisposed, Is.False);
            Assert.That(committedRow.Parent, Is.Not.Null);
            Assert.That(committedRow.OwnerThreadId, Is.EqualTo(Environment.CurrentManagedThreadId));
            Assert.That(target.Row(secondItem), Is.SameAs(secondRow));
            Assert.That(secondRow.Parent, Is.Not.Null);
            Assert.That(secondRow.OwnerThreadId, Is.EqualTo(Environment.CurrentManagedThreadId));
            Assert.That(target.SelectedItem, Is.SameAs(secondItem));
            Assert.That(secondRow.IsDisposed, Is.False);
            Assert.That(AttachedRows(target), Is.EqualTo(new[] { committedRow, secondRow }));
            Assert.That(CountAttachedRow(target, firstRow), Is.Zero);
            Assert.That(CountAttachedRow(target, committedRow), Is.EqualTo(1));
            Assert.That(CountAttachedRow(target, secondRow), Is.EqualTo(1));
        }

        int count = target.Items.Count;
        source.Add(new object());
        Assert.That(target.Items, Has.Count.EqualTo(count));
        target.DetachTree();
        binding.Dispose();
    }

    [TestCase("insert")]
    [TestCase("remove")]
    [TestCase("clear")]
    [TestCase("add")]
    [TestCase("clear-then-add-and-throw")]
    public void Reentrant_successor_mutations_keep_their_rows_and_retire_only_stale_candidates(string mutation)
    {
        object first = "first", second = "second", replacement = "replacement";
        var source = new ObservableCollection<object> { first, second };
        var target = new ListBox { SelectionMode = ListBoxSelectionMode.Extended };
        IDisposable binding = UiBinding.BindItems(target, source, item => new ListItem(item.ToString() ?? "item"));
        ListItem firstItem = target.Items[0], secondItem = target.Items[1];
        Button firstRow = target.Row(firstItem)!, secondRow = target.Row(secondItem)!;
        target.SelectedItem = secondItem;
        var inserted = new ListItem("inserted");
        var successor = new ListItem("successor");
        var originalFailure = new InvalidOperationException("successor callback failed");
        int staleCandidateDisposals = 0;
        bool entered = false;
        ListItem? candidateItem = null;
        Button? candidateRow = null;
        target.AttachTreeClassified((node, kind) =>
        {
            if (entered || kind != UiChangeKind.Structure || firstRow.Parent is not null ||
                target.Items.Count != 2 || target.Items[0].RawText != replacement.ToString()) return;
            entered = true;
            candidateItem = target.Items[0];
            candidateRow = target.Row(candidateItem)!;
            if (mutation == "clear-then-add-and-throw")
                _ = candidateRow.RegisterBeforeDispose(() => staleCandidateDisposals++);
            binding.Dispose();
            switch (mutation)
            {
                case "insert": target.InsertItem(0, inserted); break;
                case "remove": target.RemoveItem(secondItem); break;
                case "clear": target.ClearItems(); break;
                case "add": target.AddItem(inserted); break;
                case "clear-then-add-and-throw":
                    target.ClearItems();
                    target.AddItem(successor);
                    throw originalFailure;
                default: throw new AssertionException($"Unknown re-entry case '{mutation}'.");
            }
        });

        if (mutation == "clear-then-add-and-throw")
            Assert.That(Assert.Throws<InvalidOperationException>(() => source[0] = replacement), Is.SameAs(originalFailure));
        else
            source[0] = replacement;

        Assert.That(entered, Is.True);
        Assert.That(firstRow.IsDisposed, Is.True);
        switch (mutation)
        {
            case "insert":
                Assert.That(target.Items, Is.EqualTo(new[] { inserted, candidateItem, secondItem }));
                Assert.That(target.Row(candidateItem!), Is.SameAs(candidateRow));
                Assert.That(target.Row(secondItem), Is.SameAs(secondRow));
                Assert.That(secondRow.Parent, Is.Not.Null);
                Assert.That(secondRow.OwnerThreadId, Is.EqualTo(Environment.CurrentManagedThreadId));
                Assert.That(target.SelectedItem, Is.SameAs(secondItem));
                break;
            case "remove":
                Assert.That(target.Items, Has.Count.EqualTo(1));
                Assert.That(target.Items[0].RawText, Is.EqualTo(replacement.ToString()));
                Assert.That(target.Row(target.Items[0]), Is.SameAs(candidateRow));
                Assert.That(target.SelectedItems, Is.Empty);
                Assert.That(secondRow.IsDisposed, Is.True);
                break;
            case "clear":
                Assert.That(target.Items, Is.Empty);
                Assert.That(target.SelectedItems, Is.Empty);
                Assert.That(target.TabCandidate.IsTabStop, Is.True);
                Assert.That(candidateRow!.IsDisposed, Is.True);
                Assert.That(secondRow.IsDisposed, Is.True);
                break;
            case "add":
                Assert.That(target.Items, Has.Count.EqualTo(3));
                Assert.That(target.Items[0].RawText, Is.EqualTo(replacement.ToString()));
                Assert.That(target.Items[1], Is.SameAs(secondItem));
                Assert.That(target.Items[2], Is.SameAs(inserted));
                Assert.That(target.Row(target.Items[0]), Is.SameAs(candidateRow));
                Assert.That(secondRow.Parent, Is.Not.Null);
                Assert.That(secondRow.OwnerThreadId, Is.EqualTo(Environment.CurrentManagedThreadId));
                Assert.That(target.SelectedItem, Is.SameAs(secondItem));
                break;
            case "clear-then-add-and-throw":
                Assert.That(target.Items, Is.EqualTo(new[] { successor }));
                Assert.That(target.Row(successor)!.IsDisposed, Is.False);
                Assert.That(candidateRow!.IsDisposed, Is.True);
                Assert.That(staleCandidateDisposals, Is.EqualTo(1));
                Assert.That(target.SelectedItems, Is.Empty);
                Assert.That(secondRow.IsDisposed, Is.True);
                break;
        }
        if (mutation is "insert" or "remove" or "add")
        {
            Assert.That(target.Owns(candidateItem!), Is.True);
            Assert.That(candidateRow!.Parent, Is.Not.Null);
            Assert.That(candidateRow.OwnerThreadId, Is.EqualTo(Environment.CurrentManagedThreadId));
            Assert.That(candidateRow.IsDisposed, Is.False);
        }

        Button[] expectedAttachedRows = target.Items.Count == 0
            ? [target.TabCandidate]
            : target.Items.Select(item => target.Row(item)!).ToArray();
        Assert.That(AttachedRows(target), Is.EqualTo(expectedAttachedRows),
            "The live content children must retain the committed row order, not only the item snapshot.");
        Assert.That(CountAttachedRow(target, firstRow), Is.Zero);
        foreach (Button row in expectedAttachedRows)
            Assert.That(CountAttachedRow(target, row), Is.EqualTo(1));

        int finalCount = target.Items.Count;
        source.Add(new object());
        Assert.That(target.Items, Has.Count.EqualTo(finalCount));
        target.DetachTree();
        binding.Dispose();
    }

    [Test]
    public void Reentrant_clear_preserves_an_adopted_staged_row_and_newer_successor_after_throw()
    {
        object first = "first", second = "second", replacement = "replacement";
        var source = new ObservableCollection<object> { first, second };
        var target = new ListBox { SelectionMode = ListBoxSelectionMode.Extended };
        IDisposable binding = UiBinding.BindItems(target, source, item => new ListItem(item.ToString() ?? "item"));
        ListItem firstItem = target.Items[0], secondItem = target.Items[1];
        Button firstRow = target.Row(firstItem)!, secondRow = target.Row(secondItem)!;
        target.SelectedItem = secondItem;
        var adopter = new UiElement();
        var successor = new ListItem("successor");
        var originalFailure = new InvalidOperationException("adopted-row callback failed");
        int firstDisposals = 0, secondDisposals = 0;
        _ = firstRow.RegisterBeforeDispose(() => firstDisposals++);
        _ = secondRow.RegisterBeforeDispose(() => secondDisposals++);
        bool entered = false;
        ListItem? stagedItem = null;
        Button? stagedRow = null;
        target.AttachTreeClassified((node, kind) =>
        {
            if (entered || kind != UiChangeKind.Structure || firstRow.Parent is not null ||
                target.Items.Count != 2 || target.Items[0].RawText != replacement.ToString()) return;
            entered = true;
            stagedItem = target.Items[0];
            stagedRow = target.Row(stagedItem)!;
            Assert.That(stagedRow.Parent, Is.Null);
            binding.Dispose();
            adopter.Add(stagedRow);
            target.ClearItems();
            target.AddItem(successor);
            throw originalFailure;
        });

        Assert.That(Assert.Throws<InvalidOperationException>(() => source[0] = replacement), Is.SameAs(originalFailure));

        Assert.That(entered, Is.True);
        Assert.That(target.Items, Is.EqualTo(new[] { successor }));
        Assert.That(target.Row(successor), Is.Not.Null);
        Assert.That(target.Row(successor)!.Parent, Is.Not.Null);
        Assert.That(target.SelectedItems, Is.Empty);
        Assert.That(target.SelectedItem, Is.Null);
        Assert.That(target.Row(stagedItem!), Is.Null);
        Assert.That(stagedRow!.IsDisposed, Is.False);
        Assert.That(stagedRow.Parent, Is.SameAs(adopter));
        Assert.That(adopter.Children, Does.Contain(stagedRow));
        Assert.That(firstRow.IsDisposed, Is.True);
        Assert.That(secondRow.IsDisposed, Is.True);
        Assert.That(firstDisposals, Is.EqualTo(1));
        Assert.That(secondDisposals, Is.EqualTo(1));

        source.Add(new object());
        Assert.That(target.Items, Is.EqualTo(new[] { successor }));
        Assert.That(stagedRow.IsDisposed, Is.False);
        Assert.That(stagedRow.Parent, Is.SameAs(adopter));
        target.DetachTree();
        binding.Dispose();
        target.Dispose();
        adopter.Dispose();
    }

    [Test]
    public void Collection_binding_keeps_duplicate_and_null_occurrences_distinct()
    {
        object repeated = new();
        var source = new ObservableCollection<object?> { repeated, repeated, null };
        var target = new ListBox();
        using IDisposable binding = UiBinding.BindItems(target, source, item => new ListItem(item?.ToString() ?? "null"));
        ListItem first = target.Items[0], second = target.Items[1], third = target.Items[2];
        Assert.That(first, Is.Not.SameAs(second));
        source.Move(0, 1);
        Assert.That(target.Items, Is.EqualTo(new[] { second, first, third }));
        source[2] = null;
        Assert.That(target.Items[2], Is.Not.SameAs(third));
    }

    [Test]
    public void Collection_binding_releases_removed_row_owner_before_same_source_item_is_readded()
    {
        object sourceItem = new();
        var source = new ObservableCollection<object> { sourceItem };
        var target = new ListBox();
        using IDisposable binding = UiBinding.BindItems(target, source, _ => new ListItem("row"));
        ListItem removedRow = target.Items[0];

        source.RemoveAt(0);

        Assert.That(removedRow.ListBox, Is.Null);
        Assert.That(target.Items, Is.Empty);

        source.Add(sourceItem);

        Assert.That(target.Items, Has.Count.EqualTo(1));
        Assert.That(target.Items[0], Is.Not.SameAs(removedRow));
        Assert.That(removedRow.ListBox, Is.Null);
        Assert.That(target.Items[0].ListBox, Is.SameAs(target));
    }

    [Test]
    public void Collection_binding_orders_surviving_selection_by_rows_and_preserves_event_snapshots()
    {
        var sourceA = new object();
        var sourceB = new object();
        var source = new ObservableCollection<object> { sourceA, sourceB };
        var target = new ListBox { SelectionMode = ListBoxSelectionMode.Extended };
        using IDisposable binding = UiBinding.BindItems(target, source, item => new ListItem(item.ToString() ?? "item"));
        ListItem rowA = target.Items[0];
        ListItem rowB = target.Items[1];
        target.SetSelectedItems([rowA, rowB]);

        ListBoxSelectionChangedEventArgs? moveArgs = null;
        int selectionEvents = 0;
        target.SelectionChanged += (_, args) =>
        {
            selectionEvents++;
            moveArgs ??= args;
            if (selectionEvents == 1) source.Add(new object());
        };
        source.Move(1, 0);

        Assert.That(target.Items.Take(2), Is.EqualTo(new[] { rowB, rowA }));
        Assert.That(target.SelectedItems, Is.EqualTo(new[] { rowB, rowA }));
        Assert.That(moveArgs!.OldItems, Is.EqualTo(new[] { rowA, rowB }));
        Assert.That(moveArgs.NewItems, Is.EqualTo(new[] { rowB, rowA }));
        Assert.That(selectionEvents, Is.EqualTo(1));
        Assert.That(target.Items, Has.Count.EqualTo(3));

        target.SelectionMode = ListBoxSelectionMode.Single;
        Assert.That(target.SelectedItem, Is.SameAs(rowB));
        source.RemoveAt(0);
        Assert.That(target.SelectedItem, Is.Null);
        Assert.That(moveArgs.NewItems, Is.EqualTo(new[] { rowB, rowA }));
    }

    [Test]
    public void Collection_binding_rejects_nonempty_and_duplicate_targets_and_guards_structure_edits()
    {
        var source = new ObservableCollection<string> { "source" };
        var occupied = new ListBox(); occupied.AddItem(new ListItem("authored"));
        Assert.Throws<InvalidOperationException>(() => UiBinding.BindItems(occupied, source, text => new ListItem(text)));
        Assert.That(occupied.Items.Single().Text, Is.EqualTo("authored"));

        var target = new ListBox(); IDisposable first = UiBinding.BindItems(target, source, text => new ListItem(text));
        try
        {
            Assert.Throws<InvalidOperationException>(() => UiBinding.BindItems(target, source, text => new ListItem(text)));
            Assert.Throws<InvalidOperationException>(() => target.AddItem(new ListItem("manual")));
            Assert.Throws<InvalidOperationException>(() => target.ClearItems());
            source.Add("next");
            Assert.That(target.Items.Select(item => item.Text), Is.EqualTo(new[] { "source", "next" }));
        }
        finally { first.Dispose(); }
        target.AddItem(new ListItem("manual"));
        Assert.That(target.Items[^1].Text, Is.EqualTo("manual"));
    }

    [Test]
    public void Collection_binding_target_disposal_disconnects_updates()
    {
        var source = new ObservableCollection<int> { 1 };
        var target = new ListBox();
        _ = UiBinding.BindItems(target, source, item => new ListItem(item.ToString()));
        target.Dispose();
        Assert.DoesNotThrow(() => source.Add(2));
    }

    [Test]
    public void Collection_binding_factory_failure_is_reported_once_and_disconnects()
    {
        var source = new ObservableCollection<string> { "initial" };
        var target = new ListBox();
        int factoryCalls = 0;
        IDisposable binding = UiBinding.BindItems(target, source, text =>
        {
            factoryCalls++;
            if (text == "fail") throw new InvalidOperationException("projection failed");
            return new ListItem(text);
        });

        Assert.Throws<InvalidOperationException>(() => source.Add("fail"));
        Assert.That(factoryCalls, Is.EqualTo(2));
        Assert.That(target.Items.Select(item => item.Text), Is.EqualTo(new[] { "initial" }));
        source.Add("after disconnect");
        Assert.That(factoryCalls, Is.EqualTo(2));
        target.AddItem(new ListItem("imperative"));
        binding.Dispose();
    }

    [Test]
    public void Collection_binding_disconnects_if_target_is_disposed_during_subscription_add()
    {
        var target = new ListBox();
        var source = new AddCallbackCollection<int>([1], () => target.Dispose());
        int factoryCalls = 0;
        Assert.Throws<ObjectDisposedException>(() => UiBinding.BindItems(target, source, item =>
        {
            factoryCalls++;
            return new ListItem(item.ToString());
        }));
        Assert.That(source.ListenerCount, Is.Zero);
        Assert.That(factoryCalls, Is.Zero);
    }

    [Test]
    public void Collection_binding_does_not_restore_entries_after_target_disposal_during_publication()
    {
        var source = new ObservableCollection<int> { 1 };
        var target = new ListBox();
        int factoryCalls = 0;
        _ = UiBinding.BindItems(target, source, item =>
        {
            factoryCalls++;
            return new ListItem(item.ToString());
        });
        target.SelectedItem = target.Items[0];
        target.SelectionChanged += (_, _) => target.Dispose();

        source.Clear();
        Assert.That(target.IsDisposed, Is.True);
        int callsAfterDisposal = factoryCalls;
        source.Add(2);
        Assert.That(factoryCalls, Is.EqualTo(callsAfterDisposal));
    }

    [Test]
    public void Disposed_collection_binding_releases_its_source_reference()
    {
        WeakReference source = CreateDisposedCollectionBindingSource();
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        Assert.That(source.IsAlive, Is.False);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CreateDisposedCollectionBindingSource()
    {
        var source = new ObservableCollection<int> { 1, 2 };
        var target = new ListBox();
        IDisposable binding = UiBinding.BindItems(target, source, item => new ListItem(item.ToString()));
        binding.Dispose();
        return new WeakReference(source);
    }

    private static IDisposable BindText(TextBox target, TextModel model) =>
        UiBinding.BindText(target, model, nameof(model.Value), source => source.Value, (source, value) => source.Value = value);

    private static Exception? RunOnWorker(Action action)
    {
        Exception? error = null;
        var worker = new Thread(() =>
        {
            try { action(); }
            catch (Exception exception) { error = exception; }
        });
        worker.Start();
        worker.Join();
        return error;
    }

    private sealed class TextModel(string value) : INotifyPropertyChanged
    {
        private string _value = value;
        private PropertyChangedEventHandler? _propertyChanged;
        public int SetCount { get; private set; }
        public int ReadCount { get; private set; }
        public int ListenerCount { get; private set; }
        public event PropertyChangedEventHandler? PropertyChanged
        {
            add { _propertyChanged += value; ListenerCount++; }
            remove { _propertyChanged -= value; ListenerCount--; }
        }
        public string Value
        {
            get { ReadCount++; return _value; }
            set { SetCount++; _value = value; Raise(nameof(Value)); }
        }
        public void SetCanonical(string value)
        {
            SetCount++;
            _value = value.Trim();
            Raise(nameof(Value));
        }
        public void SetWithoutNotification(string value) => _value = value;
        public void Raise(string? propertyName) => _propertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    [Test]
    public void Generic_bindings_on_independent_properties_of_one_element_do_not_conflict()
    {
        var target = new DualPropertyElement();
        var first = new IntModel(1); var second = new IntModel(2);
        using IDisposable firstBinding = UiBinding.BindTwoWay(target, DualPropertyElement.FirstProperty, first,
            nameof(first.Value), model => model.Value, (model, value) => model.Value = value);
        using IDisposable secondBinding = UiBinding.BindTwoWay(target, DualPropertyElement.SecondProperty, second,
            nameof(second.Value), model => model.Value, (model, value) => model.Value = value);
        target.First = 3;
        target.Second = 4;
        Assert.That(first.Value, Is.EqualTo(3));
        Assert.That(second.Value, Is.EqualTo(4));
        first.Value = 5;
        second.Value = 6;
        Assert.That(target.First, Is.EqualTo(5));
        Assert.That(target.Second, Is.EqualTo(6));
    }
    private sealed class DualPropertyElement : Gubb.Ui.UiElement
    {
        private int _first, _second;
        private long _firstRevision, _secondRevision;
        public static UiBindingProperty<DualPropertyElement, int> FirstProperty { get; } = new("First",
            element => element.First, (element, value) => element.First = value, element => element._firstRevision,
            (element, changed) => { EventHandler handler = (_, _) => changed(); element.FirstChanged += handler; return new ActionRemoval(() => element.FirstChanged -= handler); });
        public static UiBindingProperty<DualPropertyElement, int> SecondProperty { get; } = new("Second",
            element => element.Second, (element, value) => element.Second = value, element => element._secondRevision,
            (element, changed) => { EventHandler handler = (_, _) => changed(); element.SecondChanged += handler; return new ActionRemoval(() => element.SecondChanged -= handler); });
        public event EventHandler? FirstChanged;
        public event EventHandler? SecondChanged;
        public int First { get => _first; set { if (_first == value) return; _first = value; _firstRevision++; FirstChanged?.Invoke(this, EventArgs.Empty); } }
        public int Second { get => _second; set { if (_second == value) return; _second = value; _secondRevision++; SecondChanged?.Invoke(this, EventArgs.Empty); } }
    }
    private sealed class IntModel(int value) : INotifyPropertyChanged
    {
        private int _value = value;
        private PropertyChangedEventHandler? _propertyChanged;
        public int ListenerCount { get; private set; }
        public int SetCount { get; private set; }
        public event PropertyChangedEventHandler? PropertyChanged { add { _propertyChanged += value; ListenerCount++; } remove { _propertyChanged -= value; ListenerCount--; } }
        public int Value { get => _value; set { SetCount++; _value = value; _propertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Value))); } }
    }

    private sealed class BoolModel(bool value) : INotifyPropertyChanged
    {
        private bool _value = value;
        private PropertyChangedEventHandler? _propertyChanged;
        public int SetCount { get; private set; }
        public int ListenerCount { get; private set; }
        public event PropertyChangedEventHandler? PropertyChanged
        {
            add { _propertyChanged += value; ListenerCount++; }
            remove { _propertyChanged -= value; ListenerCount--; }
        }
        public bool Value
        {
            get => _value;
            set { SetCount++; _value = value; _propertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Value))); }
        }
        public void SetCanonical(bool value)
        {
            SetCount++;
            _value = value;
            _propertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Value)));
        }
    }

    private sealed class AddCallbackCollection<T>(IReadOnlyList<T> items, Action onAdd)
        : IReadOnlyList<T>, INotifyCollectionChanged
    {
        private NotifyCollectionChangedEventHandler? _collectionChanged;
        public int ListenerCount { get; private set; }
        public event NotifyCollectionChangedEventHandler? CollectionChanged
        {
            add
            {
                _collectionChanged += value;
                ListenerCount++;
                onAdd();
            }
            remove
            {
                _collectionChanged -= value;
                ListenerCount--;
            }
        }
        public int Count => items.Count;
        public T this[int index] => items[index];
        public IEnumerator<T> GetEnumerator() => items.GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static Button[] AttachedRows(ListBox list)
    {
        UiElement content = (UiElement)list.InternalChildren.Single().InternalChildren.Single();
        return content.InternalChildren.OfType<Button>().ToArray();
    }

    private static int CountAttachedRow(ListBox list, Button row) =>
        AttachedRows(list).Count(candidate => ReferenceEquals(candidate, row));
}
