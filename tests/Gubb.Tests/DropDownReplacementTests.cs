using Gubb.Controls;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class DropDownReplacementTests
{
    private static DropDownOption[] Options(params (string Text, string Value)[] items) =>
        items.Select(item => new DropDownOption(item.Text, item.Value)).ToArray();

    [Test]
    public void ReplacementPublishesSnapshotAndSelectionTupleBeforeEvent()
    {
        DropDownOption[] initial = Options(("Old", "old"), ("Keep", "keep"));
        var list = new DropDownList(initial, 0);
        IReadOnlyList<DropDownOption> previousSnapshot = list.Options;
        DropDownOption[] replacement = Options(("New", "new"), ("Also new", "also-new"));
        var events = new List<(int OldIndex, string? OldValue, int NewIndex, string? NewValue)>();
        list.SelectionChanged += (_, args) =>
        {
            Assert.That(list.Options[0], Is.SameAs(replacement[0]));
            Assert.That(list.SelectedIndex, Is.EqualTo(1));
            Assert.That(list.SelectedValue, Is.EqualTo("also-new"));
            events.Add((args.OldIndex, args.OldValue, args.NewIndex, args.NewValue));
        };

        Assert.That(list.ReplaceOptions(replacement, 1), Is.True);

        Assert.That(list.Options[0], Is.SameAs(replacement[0]));
        Assert.That(previousSnapshot[0], Is.SameAs(initial[0]));
        Assert.That(() => ((IList<DropDownOption>)previousSnapshot)[0] = replacement[0], Throws.TypeOf<NotSupportedException>());
        Assert.That(events, Is.EqualTo(new[] { (0, (string?)"old", 1, (string?)"also-new") }));
    }

    [Test]
    public void CaptionOnlyAndCollectionOnlyReplacementDoNotRaiseSelectionChanged()
    {
        var list = new DropDownList(Options(("Before", "same")), 0);
        int changes = 0;
        list.SelectionChanged += (_, _) => changes++;

        Assert.That(list.ReplaceOptions(Options(("After", "same")), 0), Is.True);
        Assert.That(list.Options[0].Text, Is.EqualTo("After"));
        Assert.That(list.ReplaceOptions(Options(("After", "same"), ("Extra", "extra")), 0), Is.True);

        Assert.That(list.SelectedIndex, Is.EqualTo(0));
        Assert.That(list.SelectedValue, Is.EqualTo("same"));
        Assert.That(changes, Is.Zero);
    }

    [Test]
    public void ExplicitMinusOneReplacementClearsIndexAndValueOnce()
    {
        var list = new DropDownList(Options(("Chosen", "chosen")), 0);
        var events = new List<(int OldIndex, string? OldValue, int NewIndex, string? NewValue)>();
        list.SelectionChanged += (_, args) => events.Add((args.OldIndex, args.OldValue, args.NewIndex, args.NewValue));

        Assert.That(list.ReplaceOptions(Options(("Retained option", "chosen")), -1), Is.True);

        Assert.That(list.SelectedIndex, Is.EqualTo(-1));
        Assert.That(list.SelectedValue, Is.Null);
        Assert.That(events, Is.EqualTo(new[] { (0, (string?)"chosen", -1, (string?)null) }));
    }

    [Test]
    public void InvalidReplacementIsValidatedBeforeCancellingInteraction()
    {
        var list = new DropDownList(Options(("Existing", "existing")), 0);
        int cancellations = 0;
        using IDisposable interaction = list.RegisterInteractionCancellation(() => cancellations++);
        IReadOnlyList<DropDownOption> snapshot = list.Options;

        Assert.That(() => list.ReplaceOptions(Options(("Only", "only")), 1), Throws.TypeOf<ArgumentOutOfRangeException>());

        Assert.That(cancellations, Is.Zero);
        Assert.That(list.Options, Is.SameAs(snapshot));
        Assert.That(list.SelectedIndex, Is.EqualTo(0));
        Assert.That(list.SelectedValue, Is.EqualTo("existing"));
    }

    [Test]
    public void ThrowingOptionsEnumeratorFailsBeforeCancellationOrPublication()
    {
        static IEnumerable<DropDownOption> ThrowAfterOne()
        {
            yield return new DropDownOption("Partial", "partial");
            throw new InvalidOperationException("enumeration failed");
        }

        var list = new DropDownList(Options(("Existing", "existing")), 0);
        IReadOnlyList<DropDownOption> snapshot = list.Options;
        int cancellations = 0;
        using IDisposable interaction = list.RegisterInteractionCancellation(() => cancellations++);

        Assert.That(() => list.ReplaceOptions(ThrowAfterOne(), -1),
            Throws.TypeOf<InvalidOperationException>().With.Message.EqualTo("enumeration failed"));

        Assert.That(cancellations, Is.Zero);
        Assert.That(list.Options, Is.SameAs(snapshot));
        Assert.That(list.SelectedIndex, Is.Zero);
        Assert.That(list.SelectedValue, Is.EqualTo("existing"));
    }

    [Test]
    public void CancellationReentryReplacementWinsAndSupersedesOuterOperation()
    {
        var list = new DropDownList(Options(("Old", "old")), 0);
        DropDownOption[] winner = Options(("Winner", "winner"));
        var events = new List<(string? OldValue, string? NewValue)>();
        list.SelectionChanged += (_, args) => events.Add((args.OldValue, args.NewValue));
        using IDisposable interaction = list.RegisterInteractionCancellation(() =>
            Assert.That(list.ReplaceOptions(winner, 0), Is.True));

        bool outerPublished = list.ReplaceOptions(Options(("Outer", "outer")), -1);

        Assert.That(outerPublished, Is.False);
        Assert.That(list.Options[0], Is.SameAs(winner[0]));
        Assert.That(list.SelectedIndex, Is.Zero);
        Assert.That(list.SelectedValue, Is.EqualTo("winner"));
        Assert.That(events, Is.EqualTo(new[] { ((string?)"old", (string?)"winner") }));
    }

    [Test]
    public void ThrowingCancellationLeavesOldSnapshotAndSelectionPublished()
    {
        DropDownOption[] initial = Options(("Existing", "existing"));
        var list = new DropDownList(initial, 0);
        IReadOnlyList<DropDownOption> snapshot = list.Options;
        using IDisposable interaction = list.RegisterInteractionCancellation(() => throw new InvalidOperationException("cancel failed"));

        Assert.That(() => list.ReplaceOptions(Options(("Replacement", "replacement")), -1),
            Throws.TypeOf<InvalidOperationException>().With.Message.EqualTo("cancel failed"));

        Assert.That(list.Options, Is.SameAs(snapshot));
        Assert.That(list.SelectedIndex, Is.Zero);
        Assert.That(list.SelectedValue, Is.EqualTo("existing"));
    }

    [Test]
    public void ThrowingSelectionHandlerDoesNotRollBackPublishedReplacement()
    {
        var list = new DropDownList(Options(("Old", "old")), 0);
        DropDownOption[] replacement = Options(("New", "new"));
        list.SelectionChanged += (_, _) => throw new InvalidOperationException("observer failed");

        Assert.That(() => list.ReplaceOptions(replacement, -1),
            Throws.TypeOf<InvalidOperationException>().With.Message.EqualTo("observer failed"));

        Assert.That(list.Options[0], Is.SameAs(replacement[0]));
        Assert.That(list.SelectedIndex, Is.EqualTo(-1));
        Assert.That(list.SelectedValue, Is.Null);
    }
}
