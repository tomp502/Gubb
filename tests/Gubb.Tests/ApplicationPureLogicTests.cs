using Gubb.Calculator;
using Gubb.JobsDesk;
using Gubb.ProjectWorkbench;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class CalculatorStateTests
{
    [Test]
    public void Pending_operator_can_be_replaced_and_last_one_is_applied()
    {
        var state = new CalculatorState();
        Enter(state, "8");
        state.ApplyOperator(CalculatorOperator.Add);
        state.ApplyOperator(CalculatorOperator.Multiply);
        Enter(state, "3");
        state.Evaluate();
        Assert.That(state.Display, Is.EqualTo("24"));
    }

    [Test]
    public void Equals_repeats_the_last_operator_and_operand()
    {
        var state = new CalculatorState();
        Enter(state, "3");
        state.ApplyOperator(CalculatorOperator.Add);
        Enter(state, "2");
        state.Evaluate();
        Assert.That(state.Display, Is.EqualTo("5"));
        state.Evaluate();
        Assert.That(state.Display, Is.EqualTo("7"));
    }

    [Test]
    public void Decimal_entry_is_exact_and_overflow_enters_error_until_new_digit()
    {
        var exact = new CalculatorState();
        exact.EnterDigit(0);
        exact.EnterDecimalPoint();
        exact.EnterDigit(1);
        exact.EnterDigit(0);
        Assert.That(exact.Display, Is.EqualTo("0.10"));

        var overflow = new CalculatorState();
        Enter(overflow, "79228162514264337593543950335");
        overflow.ApplyOperator(CalculatorOperator.Add);
        overflow.EnterDigit(1);
        overflow.Evaluate();
        Assert.That(overflow.Display, Is.EqualTo("Error"));
        overflow.EnterDigit(2);
        Assert.That(overflow.Display, Is.EqualTo("2"));

        overflow.Clear();
        Assert.That(overflow.Display, Is.EqualTo("0"));
    }

    [Test]
    public void Sign_toggle_and_backspace_edit_the_active_entry()
    {
        var state = new CalculatorState();
        Enter(state, "12");
        state.EnterDecimalPoint();
        state.EnterDigit(3);
        state.ToggleSign();
        Assert.That(state.Display, Is.EqualTo("-12.3"));
        state.Backspace();
        Assert.That(state.Display, Is.EqualTo("-12."));
        state.ToggleSign();
        Assert.That(state.Display, Is.EqualTo("12."));
    }

    [Test]
    public void Divide_by_zero_shows_error_and_clear_resets_the_state()
    {
        var state = new CalculatorState();
        Enter(state, "8");
        state.ApplyOperator(CalculatorOperator.Divide);
        state.EnterDigit(0);
        state.Evaluate();
        Assert.That(state.Display, Is.EqualTo("Error"));
        state.Clear();
        Assert.That(state.Display, Is.EqualTo("0"));
        state.EnterDigit(4);
        Assert.That(state.Display, Is.EqualTo("4"));
    }

    private static void Enter(CalculatorState state, string digits)
    {
        foreach (char digit in digits) state.EnterDigit(digit - '0');
    }
}

[TestFixture]
public sealed class QuoteDraftTests
{
    [Test]
    public void Draft_edits_are_independent_and_totals_follow_line_changes()
    {
        IReadOnlyList<QuoteDraft> drafts = QuoteDraft.CreateSamples();
        QuoteDraft first = drafts[0], second = drafts[1];
        first.ReplaceLines(
        [
            new QuoteLine("Call-out", 2, 12.50m),
            new QuoteLine("Parts", 5, 7.99m)
        ]);
        decimal secondTotal = second.Total;
        second.Lines[0].Description = "Edited description only";
        Assert.That(second.IsDirty, Is.True,
            "A description-only edit to an inactive customer's draft still needs saving.");
        first.Lines[0].Description = "Edited visit";
        first.Lines[0].Quantity = 3;
        first.Lines[0].UnitPrice = 10.25m;
        Assert.That(first.Total, Is.EqualTo(3 * 10.25m + 5 * 7.99m));
        Assert.That(second.Total, Is.EqualTo(secondTotal));

        first.AddLine();
        QuoteLine added = first.Lines[^1];
        added.Description = "Fee";
        added.Quantity = 2;
        added.UnitPrice = 1.15m;
        Assert.That(first.Total, Is.EqualTo(3 * 10.25m + 5 * 7.99m + 2.30m));
        first.RemoveLine(added);
        Assert.That(first.Total, Is.EqualTo(3 * 10.25m + 5 * 7.99m));
    }
}

[TestFixture]
public sealed class ReadOnlyProjectFolderTests
{
    [Test]
    public void Snapshot_filters_to_text_paths_and_reads_strict_utf8()
    {
        string root = CreateTempDirectory();
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "src"));
            File.WriteAllText(Path.Combine(root, "src", "note.md"), "hello café", new System.Text.UTF8Encoding(false));
            File.WriteAllText(Path.Combine(root, "image.bin"), "ignored");
            ReadOnlyProjectFolderSnapshot snapshot = ReadOnlyProjectFolder.Open(root);
            Assert.That(snapshot.IsPartial, Is.False);
            Assert.That(snapshot.Entries.Select(entry => entry.RelativePath), Is.EqualTo(new[] { "src", "src/note.md" }));
            Assert.That(ReadOnlyProjectFolder.ReadTextFile(snapshot, "src/note.md"), Is.EqualTo("hello café"));
            Assert.Throws<ArgumentException>(() => ReadOnlyProjectFolder.ReadTextFile(snapshot, "image.bin"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Test]
    public void Invalid_utf8_is_rejected_when_text_is_read()
    {
        string root = CreateTempDirectory();
        try
        {
            File.WriteAllBytes(Path.Combine(root, "bad.txt"), [0xC3, 0x28]);
            ReadOnlyProjectFolderSnapshot snapshot = ReadOnlyProjectFolder.Open(root);
            Assert.Throws<System.Text.DecoderFallbackException>(() => ReadOnlyProjectFolder.ReadTextFile(snapshot, "bad.txt"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Test]
    public void Pre_cancelled_open_is_cancelled_before_enumeration()
    {
        string root = CreateTempDirectory();
        try
        {
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            Assert.Throws<OperationCanceledException>(() => ReadOnlyProjectFolder.Open(root, cancellation.Token));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static string CreateTempDirectory() => Directory.CreateTempSubdirectory("gubb-app-state-").FullName;
}
