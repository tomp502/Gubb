using System.Globalization;
using System.Runtime.CompilerServices;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class PickerStateTests
{
    [Test]
    public void ComboReplacePublishesItemsAndSelectedTupleBeforeOneEvent()
    {
        var combo = new ComboBox(["old", "other"], "free text");
        var events = new List<ComboBoxValueChangedEventArgs>();
        combo.ValueChanged += (_, change) =>
        {
            Assert.That(combo.Items, Is.EqualTo(["new", "next"]));
            Assert.That(combo.Text, Is.EqualTo("next"));
            Assert.That(combo.SelectedIndex, Is.EqualTo(1));
            events.Add(change);
        };

        Assert.That(combo.ReplaceItems(["new", "next"], 1), Is.True);

        Assert.That(events, Has.Count.EqualTo(1));
        Assert.That(events[0].OldText, Is.EqualTo("free text"));
        Assert.That(events[0].NewText, Is.EqualTo("next"));
        Assert.That(events[0].OldSelectedIndex, Is.EqualTo(-1));
        Assert.That(events[0].NewSelectedIndex, Is.EqualTo(1));
    }

    [Test]
    public void ComboReplacementPreservesTextWhenSelectionIsCleared()
    {
        var combo = new ComboBox(["Alpha", "Beta"]);
        combo.SelectedIndex = 1;
        combo.SelectedIndex = -1;
        var events = new List<ComboBoxValueChangedEventArgs>();
        combo.ValueChanged += (_, change) => events.Add(change);

        Assert.That(combo.ReplaceItems(["Gamma"], -1), Is.True);

        Assert.That(combo.Items, Is.EqualTo(["Gamma"]));
        Assert.That(combo.Text, Is.EqualTo("Beta"));
        Assert.That(combo.SelectedIndex, Is.EqualTo(-1));
        Assert.That(events, Is.Empty);
    }

    [Test]
    public void ComboCollectionOnlyReplacementKeepsPriorSnapshotAndRaisesNoValueEvent()
    {
        var combo = new ComboBox(["A", "B"], "typed");
        IReadOnlyList<string> previous = combo.Items;
        int notifications = 0;
        combo.ValueChanged += (_, _) => notifications++;

        Assert.That(combo.ReplaceItems(["C", "D"], -1), Is.True);

        Assert.That(combo.Items, Is.EqualTo(["C", "D"]));
        Assert.That(previous, Is.EqualTo(["A", "B"]));
        Assert.That(combo.Text, Is.EqualTo("typed"));
        Assert.That(notifications, Is.Zero);
    }

    [Test]
    public void ComboRejectsInvalidReplacementBeforeChangingAnyState()
    {
        var combo = new ComboBox(["A", "B"], "free");
        IReadOnlyList<string> previous = combo.Items;

        Assert.That(() => combo.ReplaceItems(["new"], 1), Throws.TypeOf<ArgumentOutOfRangeException>());
        Assert.That(() => combo.ReplaceItems(["valid", null!], 0), Throws.TypeOf<ArgumentException>());

        Assert.That(combo.Items, Is.SameAs(previous));
        Assert.That(combo.Text, Is.EqualTo("free"));
        Assert.That(combo.SelectedIndex, Is.EqualTo(-1));
    }

    [Test]
    public void ComboPickerCancellationThatSupersedesReplacementKeepsNewerOperation()
    {
        var combo = new ComboBox(["old"], "typed");
        using IDisposable lease = combo.RegisterPickerCancellation(() => combo.Text = "from callback");

        Assert.That(combo.ReplaceItems(["replacement"], 0), Is.False);

        Assert.That(combo.Items, Is.EqualTo(["old"]));
        Assert.That(combo.Text, Is.EqualTo("from callback"));
        Assert.That(combo.SelectedIndex, Is.EqualTo(-1));
    }

    [Test]
    public void ComboCancellationExceptionLeavesReplacementUnpublished()
    {
        var combo = new ComboBox(["old"]);
        IReadOnlyList<string> previous = combo.Items;
        using IDisposable lease = combo.RegisterPickerCancellation(() => throw new InvalidOperationException("cancel failed"));

        Assert.That(() => combo.ReplaceItems(["new"], 0), Throws.InvalidOperationException.With.Message.EqualTo("cancel failed"));

        Assert.That(combo.Items, Is.SameAs(previous));
        Assert.That(combo.Text, Is.Empty);
        Assert.That(combo.SelectedIndex, Is.EqualTo(-1));
    }

    [Test]
    public void ComboNewerSelectionFromNotificationRemainsCommitted()
    {
        var combo = new ComboBox(["zero", "one", "two"]);
        var events = new List<ComboBoxValueChangedEventArgs>();
        combo.ValueChanged += (_, args) =>
        {
            events.Add(args);
            if (args.NewSelectedIndex == 1) combo.SelectedIndex = 2;
        };

        Assert.That(combo.ReplaceItems(["zero", "one", "two"], 1), Is.True);

        Assert.That(combo.Items, Is.EqualTo(["zero", "one", "two"]));
        Assert.That(combo.SelectedIndex, Is.EqualTo(2));
        Assert.That(combo.Text, Is.EqualTo("two"));
        Assert.That(events.Select(change => change.NewSelectedIndex), Is.EqualTo([1, 2]));
    }

    [TestCase("fr-FR", "12,75", 12.75)]
    [TestCase("en-US", "-0.125", -0.125)]
    [TestCase("de-DE", "+001,2500", 1.25)]
    public void NumericCommitParsesCultureDecimalAndNormalisesScale(string cultureName, string draft, decimal expected)
    {
        var numeric = new NumericUpDown(CultureInfo.GetCultureInfo(cultureName)) { Minimum = -100m };
        var changes = new List<NumericValueChangedEventArgs>();
        numeric.ValueChanged += (_, change) => changes.Add(change);
        numeric.Editor.Text = draft;

        Assert.That(numeric.TryCommit(), Is.True);

        Assert.That(numeric.Value, Is.EqualTo(expected));
        Assert.That(numeric.Editor.Text, Is.EqualTo(expected.ToString(CultureInfo.GetCultureInfo(cultureName))));
        Assert.That(changes, Has.Count.EqualTo(1));
        Assert.That(changes[0].NewValue, Is.EqualTo(expected));
    }

    [TestCase("1 000", NumericCommitRejectionReason.InvalidFormat)]
    [TestCase("1,000", NumericCommitRejectionReason.InvalidFormat)]
    [TestCase("1.2.3", NumericCommitRejectionReason.InvalidFormat)]
    [TestCase("", NumericCommitRejectionReason.EmptyText)]
    public void NumericInvalidDraftIsRejectedAndRestored(string draft, NumericCommitRejectionReason reason)
    {
        var numeric = new NumericUpDown(CultureInfo.GetCultureInfo("en-US")) { Value = 7.5m };
        var rejected = new List<NumericCommitRejectedEventArgs>();
        var changed = new List<NumericValueChangedEventArgs>();
        numeric.CommitRejected += (_, args) => rejected.Add(args);
        numeric.ValueChanged += (_, args) => changed.Add(args);
        numeric.Editor.Text = draft;

        Assert.That(numeric.TryCommit(), Is.False);

        Assert.That(numeric.Value, Is.EqualTo(7.5m));
        Assert.That(numeric.Editor.Text, Is.EqualTo("7.5"));
        Assert.That(rejected.Single().Reason, Is.EqualTo(reason));
        Assert.That(rejected.Single().AttemptedText, Is.EqualTo(draft));
        Assert.That(changed, Is.Empty);
    }

    [Test]
    public void NumericRangeClampsCommittedValueAndReplacesDraftBeforeEvent()
    {
        var numeric = new NumericUpDown(CultureInfo.InvariantCulture) { Value = 9m };
        NumericValueChangedEventArgs? change = null;
        numeric.ValueChanged += (_, args) =>
        {
            Assert.That(numeric.Minimum, Is.EqualTo(0m));
            Assert.That(numeric.Maximum, Is.EqualTo(5m));
            Assert.That(numeric.Value, Is.EqualTo(5m));
            Assert.That(numeric.Editor.Text, Is.EqualTo("5"));
            change = args;
        };

        numeric.SetRange(0m, 5m);

        Assert.That(change, Is.Not.Null);
        Assert.That(change!.OldValue, Is.EqualTo(9m));
        Assert.That(change.NewValue, Is.EqualTo(5m));
    }

    [Test]
    public void NumericTooManyDecimalPlacesIsRejectedWithoutRounding()
    {
        var numeric = new NumericUpDown(CultureInfo.InvariantCulture) { MaxDecimalPlaces = 2, Value = 1.25m };
        var rejected = new List<NumericCommitRejectedEventArgs>();
        var changed = new List<NumericValueChangedEventArgs>();
        numeric.CommitRejected += (_, args) => rejected.Add(args);
        numeric.ValueChanged += (_, args) => changed.Add(args);
        numeric.Editor.Text = "1.256";

        Assert.That(numeric.TryCommit(), Is.False);

        Assert.That(numeric.Value, Is.EqualTo(1.25m));
        Assert.That(numeric.Editor.Text, Is.EqualTo("1.25"));
        Assert.That(rejected, Has.Count.EqualTo(1));
        Assert.That(rejected[0].AttemptedText, Is.EqualTo("1.256"));
        Assert.That(rejected[0].Reason, Is.EqualTo(NumericCommitRejectionReason.TooManyDecimalPlaces));
        Assert.That(changed, Is.Empty);
    }

    [Test]
    public void NumericCommitChecksRangeBeforePrecisionAndAcceptsEquivalentInRangeScale()
    {
        var numeric = new NumericUpDown(CultureInfo.InvariantCulture)
        {
            Maximum = 10m,
            MaxDecimalPlaces = 1,
            Value = 4m
        };
        var rejected = new List<NumericCommitRejectedEventArgs>();
        var changed = new List<NumericValueChangedEventArgs>();
        numeric.CommitRejected += (_, args) => rejected.Add(args);
        numeric.ValueChanged += (_, args) => changed.Add(args);

        numeric.Editor.Text = "10.01";
        Assert.That(numeric.TryCommit(), Is.False);

        Assert.That(rejected, Has.Count.EqualTo(1));
        Assert.That(rejected[0].AttemptedText, Is.EqualTo("10.01"));
        Assert.That(rejected[0].Reason, Is.EqualTo(NumericCommitRejectionReason.OutOfRange));
        Assert.That(numeric.Value, Is.EqualTo(4m));
        Assert.That(numeric.Editor.Text, Is.EqualTo("4"));
        Assert.That(changed, Is.Empty);

        numeric.Editor.Text = "10.00";
        Assert.That(numeric.TryCommit(), Is.True);

        Assert.That(numeric.Value, Is.EqualTo(10m));
        Assert.That(numeric.Editor.Text, Is.EqualTo("10"));
        Assert.That(rejected, Has.Count.EqualTo(1));
        Assert.That(changed.Select(change => (change.OldValue, change.NewValue)), Is.EqualTo(new[] { (4m, 10m) }));
    }

    [TestCase("bad", NumericCommitRejectionReason.InvalidFormat)]
    [TestCase("10.01", NumericCommitRejectionReason.OutOfRange)]
    [TestCase("1.23", NumericCommitRejectionReason.TooManyDecimalPlaces)]
    public void NumericCommitPreservesRejectionPrecedenceAcrossInvalidDraftKinds(string draft, NumericCommitRejectionReason expectedReason)
    {
        var numeric = new NumericUpDown(CultureInfo.InvariantCulture)
        {
            Maximum = 10m,
            MaxDecimalPlaces = 1,
            Value = 4m
        };
        var rejected = new List<NumericCommitRejectedEventArgs>();
        var changed = new List<NumericValueChangedEventArgs>();
        numeric.CommitRejected += (_, args) => rejected.Add(args);
        numeric.ValueChanged += (_, args) => changed.Add(args);
        numeric.Editor.Text = draft;

        Assert.That(numeric.TryCommit(), Is.False);

        Assert.That(rejected, Has.Count.EqualTo(1));
        Assert.That(rejected[0].AttemptedText, Is.EqualTo(draft));
        Assert.That(rejected[0].Reason, Is.EqualTo(expectedReason));
        Assert.That(numeric.Value, Is.EqualTo(4m));
        Assert.That(numeric.Editor.Text, Is.EqualTo("4"));
        Assert.That(changed, Is.Empty);
    }

    [TestCase("numeric")]
    [TestCase("domain")]
    public void ReparentedSpinnerRemainsDispatchableAfterOriginalOwnerDisposal(string kind)
    {
        (Button spinner, WeakReference ownerReference) = CreateDisposedSpinner(kind);
        using var newParent = (UiRoot)spinner.Parent!;
        int clickCount = 0;
        spinner.Click += (_, _) => clickCount++;

        Assert.That(() => spinner.DispatchClick(), Throws.Nothing);

        Assert.That(spinner.IsDisposed, Is.False);
        Assert.That(clickCount, Is.EqualTo(1));
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.That(ownerReference.IsAlive, Is.False, "The surviving spinner must not retain its disposed owner through a Click handler.");
    }

    [TestCase("numeric")]
    [TestCase("domain")]
    public void SpinnerOwnerDisposesSafelyWhenGeneratedPartWasDisposedFirst(string kind)
    {
        UiElement owner;
        UiNode disposedPart;
        UiNode[] generatedParts;
        if (kind == "numeric")
        {
            var numeric = new NumericUpDown(CultureInfo.InvariantCulture);
            owner = numeric;
            disposedPart = numeric.TestingIncrementButton;
            generatedParts = numeric.InternalChildren.ToArray();
        }
        else
        {
            var domain = new DomainUpDown(["one", "two"]);
            owner = domain;
            disposedPart = domain.Children[2];
            generatedParts = domain.InternalChildren.ToArray();
        }

        disposedPart.Dispose();

        Assert.That(() => owner.Dispose(), Throws.Nothing);
        Assert.That(owner.IsDisposed, Is.True);
        Assert.That(generatedParts.All(part => part.IsDisposed), Is.True);
    }

    [Test]
    public void CompiledLoadFailureDisposesPendingNumericUpDownParts()
    {
        NumericUpDown? createdNumeric = null;
        UiNode[]? generatedParts = null;
        var registry = new CompiledUiRegistry();
        registry.RegisterKind("element", static () => new UiElement());
        registry.RegisterKind("numericupdown", () =>
        {
            var numeric = NumericUpDown.CreatePendingCompiled(CultureInfo.InvariantCulture);
            createdNumeric = numeric;
            generatedParts = numeric.InternalChildren.ToArray();
            return numeric;
        });
        foreach (string property in new[] { "minimum", "maximum", "increment", "value" })
            registry.RegisterProperty("numericupdown", property, CompiledValueKind.Decimal,
                (element, value) => ((NumericUpDown)element).StageCompiledValue(property, (decimal)value.Value!),
                static value => value.Kind == CompiledValueKind.Decimal && value.Value is decimal);
        registry.RegisterEvent("numericupdown", "ValueChanged", static (element, handler) =>
        {
            EventHandler<NumericValueChangedEventArgs> typedHandler = (sender, args) => handler(sender, args);
            ((NumericUpDown)element).ValueChanged += typedHandler;
        });
        var expectedFailure = new InvalidOperationException("later compiled factory failed");
        registry.RegisterKind<UiElement>("failure", () => throw expectedFailure);
        var description = new CompiledUiDescription([
            new("element", content: [CompiledContent.Child(1), CompiledContent.Child(2)]),
            new("numericupdown", id: "quantity", tag: "div", properties: [
                new("minimum", CompiledValue.FromDecimal(0m)),
                new("maximum", CompiledValue.FromDecimal(10m)),
                new("increment", CompiledValue.FromDecimal(1m)),
                new("value", CompiledValue.FromDecimal(2m))],
                events: [new("ValueChanged", "value-handler")]),
            new("failure")]);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => CompiledUiLoader.Prepare(
            description, new Dictionary<string, EventHandler> { ["value-handler"] = static (_, _) => { } }, registry))!;

        Assert.That(error, Is.SameAs(expectedFailure));
        Assert.That(createdNumeric, Is.Not.Null);
        Assert.That(createdNumeric!.IsDisposed, Is.True);
        Assert.That(generatedParts, Is.Not.Null);
        Assert.That(generatedParts, Has.Length.EqualTo(3));
        Assert.That(generatedParts!.All(part => part.IsDisposed), Is.True);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (Button Spinner, WeakReference OwnerReference) CreateDisposedSpinner(string kind)
    {
        UiElement owner;
        Button spinner;
        if (kind == "numeric")
        {
            var numeric = new NumericUpDown(CultureInfo.InvariantCulture);
            owner = numeric;
            spinner = numeric.TestingIncrementButton;
        }
        else
        {
            var domain = new DomainUpDown(["one", "two"]);
            owner = domain;
            spinner = (Button)domain.Children[2];
        }

        Assert.That(owner.Remove(spinner), Is.True);
        var newParent = new UiRoot();
        newParent.Add(spinner);
        owner.Dispose();
        return (spinner, new WeakReference(owner));
    }

    [Test]
    public void NumericEscapeCancelsDraftAndSpinUsesDraftThenClamps()
    {
        var numeric = new NumericUpDown(CultureInfo.InvariantCulture) { Minimum = 0m, Maximum = 2m, Increment = 0.5m, Value = 1m };
        numeric.Editor.Text = "1.5";
        Assert.That(numeric.HandleNumericKey(NumericKey.Escape), Is.True);
        Assert.That(numeric.Editor.Text, Is.EqualTo("1"));

        numeric.Editor.Text = "1.75";
        Assert.That(numeric.HandleNumericKey(NumericKey.Up), Is.True);
        Assert.That(numeric.Value, Is.EqualTo(2m));
        Assert.That(numeric.Editor.Text, Is.EqualTo("2"));
    }

    [Test]
    public void TimePickerAssignmentPublishesCoherentFieldsAndHonoursReentrantValue()
    {
        var picker = new TimePicker(new TimeOnly(9, 30, 0));
        var events = new List<TimePickerSelectionChangedEventArgs>();
        picker.SelectionChanged += (_, args) =>
        {
            events.Add(args);
            NumericUpDown[] fields = picker.InternalChildren.SelectMany(column => column.InternalChildren)
                .OfType<NumericUpDown>().ToArray();
            Assert.That(fields.Select(field => field.Value), Is.EqualTo([args.NewTime.Hour, args.NewTime.Minute, args.NewTime.Second]));
            if (args.NewTime == new TimeOnly(10, 15, 20)) picker.SelectedTime = new TimeOnly(11, 16, 21);
        };

        picker.SelectedTime = new TimeOnly(10, 15, 20);

        Assert.That(picker.SelectedTime, Is.EqualTo(new TimeOnly(11, 16, 21)));
        Assert.That(events.Select(change => change.NewTime), Is.EqualTo([new TimeOnly(10, 15, 20), new TimeOnly(11, 16, 21)]));
    }

    [Test]
    public void TimePickerRejectsFractionalSecondsBeforeChangingSelectedValue()
    {
        var picker = new TimePicker(new TimeOnly(12, 30, 5));

        Assert.That(() => picker.SelectedTime = new TimeOnly(13, 0, 0).Add(TimeSpan.FromTicks(1)), Throws.TypeOf<ArgumentOutOfRangeException>());

        Assert.That(picker.SelectedTime, Is.EqualTo(new TimeOnly(12, 30, 5)));
    }
}
