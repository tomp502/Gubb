using System.ComponentModel;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using System.Runtime.CompilerServices;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Notifications;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class UiBindingTests
{
    private static readonly UiWritableSourceProperty<TextModel, string> TextValueSource = new(
        nameof(TextModel.Value), static model => model.Value, static (model, value) => model.Value = value);

    [Test]
    public void Typed_source_attachment_uses_the_existing_binding_and_replacement_lifetime()
    {
        var first = new TextModel("first");
        var second = new TextModel("second");
        var target = new TextBox();
        using UiBindingAttachment<TextModel> attachment =
            UiBinding.BindTextAttachment(target, first, TextValueSource);

        Assert.That(target.Text, Is.EqualTo("first"));
        target.Text = "edited";
        Assert.That(first.Value, Is.EqualTo("edited"));
        Assert.That(attachment.TryReplaceSource(second), Is.True);
        Assert.That(target.Text, Is.EqualTo("second"));
        Assert.That(first.ListenerCount, Is.Zero);

        first.Value = "retired";
        Assert.That(target.Text, Is.EqualTo("second"));
        target.Text = "replacement edit";
        Assert.That(second.Value, Is.EqualTo("replacement edit"));
        attachment.Dispose();
        Assert.That(second.ListenerCount, Is.Zero);

        var failing = new TextModel("unread") { ReadFailure = new InvalidOperationException("typed getter failed") };
        var faults = new List<UiBindingFault>();
        InvalidOperationException thrown = Assert.Throws<InvalidOperationException>(() =>
            UiBinding.BindTextAttachment(new TextBox(), failing, TextValueSource, faults.Add))!;
        Assert.That(thrown.Message, Is.EqualTo("typed getter failed"));
        Assert.That(failing.ListenerCount, Is.Zero);
        Assert.That(faults.Select(fault => fault.Error), Is.EqualTo(new Exception[] { thrown }));
    }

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
    public void Text_attachment_replaces_source_and_retires_only_the_old_subscription()
    {
        var first = new TextModel("first");
        var second = new TextModel("second");
        var target = new TextBox();
        using UiBindingAttachment<TextModel> attachment = UiBinding.BindTextAttachment(target, first,
            nameof(TextModel.Value), model => model.Value, (model, value) => model.Value = value);

        Assert.That(target.Text, Is.EqualTo("first"));
        int readsBeforeSameSource = first.ReadCount;
        Assert.That(attachment.TryReplaceSource(first), Is.True);
        Assert.That(first.ReadCount, Is.EqualTo(readsBeforeSameSource));
        Assert.That(first.ListenerCount, Is.EqualTo(1), "Replacing with the current source is a no-op.");
        Assert.That(attachment.TryReplaceSource(second), Is.True);
        Assert.That(target.Text, Is.EqualTo("second"));
        Assert.That(first.ListenerCount, Is.Zero);
        Assert.That(second.ListenerCount, Is.EqualTo(1));

        first.Value = "retired";
        Assert.That(target.Text, Is.EqualTo("second"));
        target.Text = "edited replacement";
        Assert.That(second.Value, Is.EqualTo("edited replacement"));
        Assert.That(first.Value, Is.EqualTo("retired"));
        attachment.Dispose();
        Assert.That(second.ListenerCount, Is.Zero);
        Assert.That(first.DisposeCount, Is.Zero);
        Assert.That(second.DisposeCount, Is.Zero);
    }

    [Test]
    public void Attachment_reports_setup_failure_after_cleanup_with_target_metadata()
    {
        var target = new TextBox { Id = "name-editor" };
        var model = new TextModel("initial");
        var faults = new List<UiBindingFault>();
        var expected = new InvalidOperationException("model getter failed");
        model.ReadFailure = expected;
        int listenersWhenReported = -1;

        InvalidOperationException thrown = Assert.Throws<InvalidOperationException>(() =>
            UiBinding.BindTextAttachment(target, model, nameof(model.Value),
                source => source.Value, (source, value) => source.Value = value,
                fault => { listenersWhenReported = model.ListenerCount; faults.Add(fault); }))!;

        Assert.That(thrown, Is.SameAs(expected));
        Assert.That(model.ListenerCount, Is.Zero, "Setup cleanup must unsubscribe before reporting.");
        Assert.That(listenersWhenReported, Is.Zero);
        Assert.That(faults, Has.Count.EqualTo(1));
        Assert.That(faults[0].Error, Is.SameAs(expected));
        Assert.That(faults[0].TargetId, Is.EqualTo("name-editor"));
        Assert.That(faults[0].TargetType, Is.EqualTo(typeof(TextBox)));
        Assert.That(faults[0].MemberName, Is.EqualTo(nameof(model.Value)));
        Assert.That(faults[0].Direction, Is.EqualTo(UiBindingFaultDirection.Setup));
    }

    [Test]
    public void One_way_attachment_reports_initial_read_failure_after_unsubscribing()
    {
        var target = new Label();
        var model = new TextModel("initial");
        var expected = new InvalidOperationException("initial getter failed");
        var faults = new List<UiBindingFault>();
        int listenersWhenReported = -1;
        model.ReadFailure = expected;

        InvalidOperationException thrown = Assert.Throws<InvalidOperationException>(() =>
            UiBinding.BindOneWayAttachment(target, model, nameof(model.Value), source => source.Value,
                (label, value) => label.Text = value,
                fault =>
                {
                    listenersWhenReported = model.ListenerCount;
                    faults.Add(fault);
                }))!;

        Assert.That(thrown, Is.SameAs(expected));
        Assert.That(model.ListenerCount, Is.Zero);
        Assert.That(listenersWhenReported, Is.Zero);
        Assert.That(faults, Has.Count.EqualTo(1));
        Assert.That(faults[0].Error, Is.SameAs(expected));
        Assert.That(faults[0].Direction, Is.EqualTo(UiBindingFaultDirection.Setup));
    }

    [Test]
    public void Attachment_reports_established_transfer_once_and_stays_connected()
    {
        var target = new TextBox { Id = "name-editor" };
        var model = new TextModel("initial");
        var faults = new List<UiBindingFault>();
        var expected = new InvalidOperationException("setter failed");
        using UiBindingAttachment<TextModel> attachment = UiBinding.BindTextAttachment(target, model,
            nameof(model.Value), source => source.Value, (source, value) => throw expected, faults.Add);

        Assert.That(Assert.Throws<InvalidOperationException>(() => target.Text = "edited"), Is.SameAs(expected));
        Assert.That(faults, Has.Count.EqualTo(1));
        Assert.That(faults[0].Error, Is.SameAs(expected));
        Assert.That(faults[0].Direction, Is.EqualTo(UiBindingFaultDirection.TargetToModel));
        Assert.That(model.ListenerCount, Is.EqualTo(1));

        model.Value = "replacement";
        Assert.That(target.Text, Is.EqualTo("replacement"));
        Assert.That(faults, Has.Count.EqualTo(1));
    }

    [Test]
    public void Attachment_reports_model_refresh_and_aggregates_reporter_failure_after_original()
    {
        var target = new TextBox();
        var model = new TextModel("initial");
        var expected = new InvalidOperationException("getter failed");
        var callbackError = new ApplicationException("reporter failed");
        using UiBindingAttachment<TextModel> attachment = UiBinding.BindTextAttachment(target, model,
            nameof(model.Value), source => source.Value, (source, value) => source.Value = value,
            _ => throw callbackError);

        model.ReadFailure = expected;
        AggregateException thrown = Assert.Throws<AggregateException>(() => model.Raise(nameof(model.Value)))!;
        Assert.That(thrown.InnerExceptions, Is.EqualTo(new Exception[] { expected, callbackError }));
        Assert.That(model.ListenerCount, Is.EqualTo(1));
        model.ReadFailure = null;
        model.Value = "recovered";
        Assert.That(target.Text, Is.EqualTo("recovered"));
    }

    [Test]
    public void One_way_attachment_reports_refresh_failure_without_detaching()
    {
        var target = new Label();
        var model = new TextModel("initial");
        var faults = new List<UiBindingFault>();
        var expected = new InvalidOperationException("target update failed");
        bool fail = false;
        using UiBindingAttachment<TextModel> attachment = UiBinding.BindOneWayAttachment(target, model,
            nameof(model.Value), source => source.Value, (label, value) =>
            {
                if (fail) throw expected;
                label.Text = value;
            }, faults.Add);

        model.Value = "first";
        fail = true;
        Assert.That(Assert.Throws<InvalidOperationException>(() => model.Value = "failed"), Is.SameAs(expected));
        Assert.That(faults, Has.Count.EqualTo(1));
        Assert.That(faults[0].Direction, Is.EqualTo(UiBindingFaultDirection.ModelToTarget));
        fail = false;
        model.Value = "recovered";
        Assert.That(target.Text, Is.EqualTo("recovered"));
        Assert.That(faults, Has.Count.EqualTo(1));
    }

    [Test]
    public void Generic_attachment_reports_target_revision_failure_once()
    {
        var target = new DualPropertyElement();
        var model = new IntModel(1);
        var faults = new List<UiBindingFault>();
        using UiBindingAttachment<IntModel> attachment = UiBinding.BindTwoWayAttachment(target,
            DualPropertyElement.FirstProperty, model, nameof(model.Value), source => source.Value,
            (source, value) => source.Value = value, faults.Add);
        var expected = new InvalidOperationException("revision failed");
        target.FirstRevisionFailure = expected;

        Assert.That(Assert.Throws<InvalidOperationException>(() => target.First = 2), Is.SameAs(expected));
        Assert.That(faults, Has.Count.EqualTo(1));
        Assert.That(faults[0].Error, Is.SameAs(expected));
        Assert.That(faults[0].Direction, Is.EqualTo(UiBindingFaultDirection.TargetToModel));

        target.FirstRevisionFailure = null;
        model.Value = 3;
        Assert.That(target.First, Is.EqualTo(3));
        Assert.That(faults, Has.Count.EqualTo(1));
    }

    [Test]
    public void Draft_attachment_reports_commit_errors_but_not_validation_rejection()
    {
        var target = new TextBox { Id = "draft-editor" };
        var model = new TextModel("initial");
        var faults = new List<UiBindingFault>();
        var policy = new UiTextDraftPolicy(parseAndValidate: value => UiTextDraftResult.Reject("not accepted"));
        using UiBindingAttachment<TextModel> attachment = UiBinding.BindDraftTextAttachment(target, model,
            nameof(model.Value), source => source.Value, (source, value) => source.Value = value, policy, faults.Add);
        target.Text = "draft";
        Assert.That(attachment.Draft!.Validate(), Is.False);
        Assert.That(attachment.Draft.TryCommit(), Is.False);
        Assert.That(faults, Is.Empty);

        var throwingPolicy = new UiTextDraftPolicy();
        attachment.Draft!.Cancel();
        attachment.Dispose();
        using UiBindingAttachment<TextModel> throwingAttachment = UiBinding.BindDraftTextAttachment(target, model,
            nameof(model.Value), source => source.Value, (source, value) => throw new InvalidOperationException("draft setter failed"), throwingPolicy, faults.Add);
        target.Text = "commit";
        InvalidOperationException expected = Assert.Throws<InvalidOperationException>(() => throwingAttachment.Draft!.TryCommit())!;
        Assert.That(faults, Has.Count.EqualTo(1));
        Assert.That(faults[0].Error, Is.SameAs(expected));
        Assert.That(faults[0].Direction, Is.EqualTo(UiBindingFaultDirection.TargetToModel));
    }

    [Test]
    public void Attachment_keeps_fault_callback_for_source_replacement_and_recovery()
    {
        var first = new TextModel("first");
        var failed = new TextModel("failed");
        var successor = new TextModel("successor");
        var target = new TextBox();
        var faults = new List<UiBindingFault>();
        using UiBindingAttachment<TextModel> attachment = UiBinding.BindTextAttachment(target, first,
            nameof(TextModel.Value), source => source.Value, (source, value) => source.Value = value, faults.Add);
        var setupError = new InvalidOperationException("replacement getter failed");
        failed.ReadFailure = setupError;

        Assert.That(Assert.Throws<InvalidOperationException>(() => attachment.TryReplaceSource(failed)), Is.SameAs(setupError));
        Assert.That(faults, Has.Count.EqualTo(1));
        Assert.That(faults[0].Direction, Is.EqualTo(UiBindingFaultDirection.Setup));
        Assert.That(first.ListenerCount, Is.Zero);
        Assert.That(failed.ListenerCount, Is.Zero);

        Assert.That(attachment.TryReplaceSource(successor), Is.True);
        Assert.That(target.Text, Is.EqualTo("successor"));
        successor.ReadFailure = new InvalidOperationException("successor refresh failed");
        Assert.Throws<InvalidOperationException>(() => successor.Raise(nameof(TextModel.Value)));
        Assert.That(faults, Has.Count.EqualTo(2));
        Assert.That(faults[1].Direction, Is.EqualTo(UiBindingFaultDirection.ModelToTarget));
    }

    [Test]
    public void Attachment_setup_reports_original_before_unsubscribe_and_reporter_errors()
    {
        var target = new TextBox();
        var setupError = new InvalidOperationException("subscription failed");
        var cleanupError = new ApplicationException("unsubscribe failed");
        var reporterError = new FormatException("reporter failed");
        var source = new ReentrantFailingNotification(target, setupError, cleanupError);

        AggregateException thrown = Assert.Throws<AggregateException>(() =>
            UiBinding.BindTextAttachment(target, source, "Value", model => model.Value,
                (model, value) => model.Value = value, _ => throw reporterError))!;

        Assert.That(thrown.InnerExceptions, Is.EqualTo(new Exception[] { setupError, cleanupError, reporterError }));
        Assert.That(target.IsDisposed, Is.True);
    }

    [Test]
    public void Draft_attachment_refuses_dirty_replacement_until_cancel_then_commits_to_current_source()
    {
        var first = new TextModel("first");
        var second = new TextModel("second");
        var target = new TextBox();
        using UiBindingAttachment<TextModel> attachment = UiBinding.BindDraftTextAttachment(target, first,
            nameof(TextModel.Value), model => model.Value, (model, value) => model.Value = value);

        target.Text = "uncommitted";
        Assert.That(attachment.TryReplaceSource(second), Is.False);
        Assert.That(target.Text, Is.EqualTo("uncommitted"));
        Assert.That(first.ListenerCount, Is.EqualTo(1));
        Assert.That(second.ListenerCount, Is.Zero);
        Assert.That(first.SetCount, Is.Zero);
        Assert.That(second.SetCount, Is.Zero);

        attachment.Draft!.Cancel();
        Assert.That(target.Text, Is.EqualTo("first"));
        Assert.That(attachment.TryReplaceSource(second), Is.True);
        Assert.That(target.Text, Is.EqualTo("second"));
        Assert.That(first.ListenerCount, Is.Zero);
        Assert.That(second.ListenerCount, Is.EqualTo(1));

        target.Text = "committed to second";
        Assert.That(attachment.Draft!.TryCommit(), Is.True);
        Assert.That(first.Value, Is.EqualTo("first"));
        Assert.That(first.SetCount, Is.Zero);
        Assert.That(second.Value, Is.EqualTo("committed to second"));
        Assert.That(second.SetCount, Is.EqualTo(1));
        attachment.Dispose();
        Assert.That(second.ListenerCount, Is.Zero);
        Assert.That(first.DisposeCount, Is.Zero);
        Assert.That(second.DisposeCount, Is.Zero);
    }

    [Test]
    public void Integer_binding_accepts_valid_typing_without_replacing_the_text_or_moving_the_caret()
    {
        var model = new IntModel(2);
        using var target = new TextBox();
        using var binding = UiBinding.BindInteger(target, model, nameof(model.Value),
            source => source.Value, (source, value) => source.Value = value, minimum: 1);

        target.Text = "";
        target.Text = "05";
        target.Select(0, 0);
        target.ReplaceSelection("0");
        Assert.That((target.Text, target.CaretIndex, model.Value, model.SetCount), Is.EqualTo(("005", 1, 5, 1)));
        Assert.That(binding.IsDirty, Is.False);
        Assert.That(binding.TryCommit(), Is.True);
        Assert.That(model.SetCount, Is.EqualTo(1));

        foreach (string invalid in new[] { "005x", "", "-", " 3", "3 ", "3.5", "1e2", "2147483648", "0" })
        {
            target.Text = invalid;
            Assert.That(binding.Validate(), Is.False, invalid);
            Assert.That(binding.TryCommit(), Is.False);
            Assert.That((target.Text, model.Value, model.SetCount, binding.IsDirty), Is.EqualTo((invalid, 5, 1, true)));
        }
        Assert.That(binding.ValidationError, Does.Contain("at least 1"));
        binding.Cancel();
        Assert.That((target.Text, binding.IsDirty, binding.HasConflict), Is.EqualTo(("5", false, false)));
    }

    [Test]
    public void Integer_binding_conflicts_on_external_raw_change_and_clears_when_original_returns()
    {
        var model = new IntModel(5);
        using var target = new TextBox();
        using var binding = UiBinding.BindInteger(target, model, nameof(model.Value),
            source => source.Value, (source, value) => source.Value = value);

        target.Text = "unfinished";
        model.Value = 6;
        target.Text = "7";
        Assert.That((model.Value, model.SetCount, binding.HasConflict), Is.EqualTo((6, 1, true)));
        Assert.That(binding.TryCommit(), Is.False);

        model.Value = 5;
        Assert.That(binding.HasConflict, Is.False);
        Assert.That(binding.TryCommit(), Is.True);
        Assert.That((model.Value, model.SetCount, binding.IsDirty), Is.EqualTo((7, 3, false)));
    }

    [Test]
    public void Live_integer_edits_read_back_setter_changes_and_stop_when_the_binding_is_retired()
    {
        var model = new IntModel(2);
        using var target = new TextBox();
        var failure = new InvalidOperationException("Order closed");
        var faults = new List<UiBindingFault>();
        using var binding = UiBinding.BindIntegerOwned(target, model, nameof(model.Value),
            source => source.Value,
            (source, value) => source.Value = value == 7 ? throw failure : Math.Min(value, 5),
            static () => true, faults.Add);

        target.Text = "+8";
        Assert.That((target.Text, model.Value), Is.EqualTo(("5", 5)));
        Assert.That(Assert.Throws<InvalidOperationException>(() => target.Text = "7"), Is.SameAs(failure));
        Assert.That(faults.Single().Error, Is.SameAs(failure));
        Assert.That(binding.ValidationError, Is.Null);

        model.PropertyChanged += (_, _) =>
        {
            binding.Dispose();
            target.Text = "new owner";
        };
        target.Text = "9";
        Assert.That(target.Text, Is.EqualTo("new owner"));
    }

    [Test]
    public void Draft_text_binding_formats_and_stages_edits_until_cancel_or_commit()
    {
        var model = new TextModel("007");
        var target = new TextBox();
        var policy = new UiTextDraftPolicy(format: value => int.Parse(value, CultureInfo.InvariantCulture)
            .ToString(CultureInfo.InvariantCulture));
        using UiTextDraftBinding binding = BindDraftText(target, model, policy);
        int stateChanges = 0;
        binding.StateChanged += (_, _) => stateChanges++;

        Assert.That(target.Text, Is.EqualTo("7"));
        Assert.That(binding.Draft, Is.EqualTo("7"));
        Assert.That(binding.IsDirty, Is.False);
        Assert.That(binding.TryCommit(), Is.True);
        Assert.That(model.SetCount, Is.Zero);
        Assert.That(stateChanges, Is.Zero);

        target.Text = "local edit";
        Assert.That(binding.Draft, Is.EqualTo("local edit"));
        Assert.That(binding.IsDirty, Is.True);
        Assert.That(model.Value, Is.EqualTo("007"));
        Assert.That(model.SetCount, Is.Zero);
        binding.Cancel();
        Assert.That(target.Text, Is.EqualTo("7"));
        Assert.That(binding.IsDirty, Is.False);
        Assert.That(binding.HasConflict, Is.False);
        Assert.That(binding.ValidationError, Is.Null);
        Assert.That(model.SetCount, Is.Zero);
    }

    [Test]
    public void Draft_binding_rechecks_malformed_formatted_notifications_and_preserves_draft_when_cancel_readback_is_invalid()
    {
        var model = new TextModel("valid");
        var target = new TextBox();
        using UiTextDraftBinding binding = BindDraftText(target, model);

        model.SetWithoutNotification("bad\nvalue");
        Assert.Throws<ArgumentException>(() => model.Raise(nameof(model.Value)));
        Assert.Throws<ArgumentException>(() => model.Raise(nameof(model.Value)),
            "A rejected raw value must not be recorded as the last accepted notification.");
        Assert.That((target.Text, binding.Draft, binding.IsDirty, binding.HasConflict),
            Is.EqualTo(("valid", "valid", false, false)));

        model.SetWithoutNotification("corrected");
        model.Raise(nameof(model.Value));
        Assert.That((target.Text, binding.Draft), Is.EqualTo(("corrected", "corrected")));

        target.Text = "unfinished draft";
        model.SetWithoutNotification("bad\nreplacement");
        model.Raise(nameof(model.Value));
        Assert.That(binding.HasConflict, Is.True);
        Assert.Throws<ArgumentException>(() => binding.Cancel());
        Assert.That((target.Text, binding.Draft, binding.IsDirty, binding.HasConflict),
            Is.EqualTo(("unfinished draft", "unfinished draft", true, true)));

        model.SetWithoutNotification("recovered");
        model.Raise(nameof(model.Value));
        binding.Cancel();
        Assert.That((target.Text, binding.Draft, binding.IsDirty, binding.HasConflict),
            Is.EqualTo(("recovered", "recovered", false, false)));

        target.Text = "submitted once";
        Assert.That(binding.TryCommit(), Is.True);
        Assert.That(binding.TryCommit(), Is.True);
        Assert.That((model.Value, model.SetCount), Is.EqualTo(("submitted once", 1)));
    }

    [Test]
    public void Draft_text_validation_rejects_then_commits_canonical_readback_once()
    {
        var model = new TextModel("5");
        var target = new TextBox();
        var policy = new UiTextDraftPolicy(parseAndValidate: draft =>
            int.TryParse(draft, NumberStyles.None, CultureInfo.InvariantCulture, out int value)
                ? UiTextDraftResult.Accept(value.ToString(CultureInfo.InvariantCulture))
                : UiTextDraftResult.Reject("Enter a whole number."));
        using UiTextDraftBinding binding = BindDraftText(target, model, policy,
            (source, value) => source.SetCanonical(value));

        target.Text = "not a number";
        Assert.That(binding.Validate(), Is.False);
        Assert.That(binding.ValidationError, Is.EqualTo("Enter a whole number."));
        Assert.That(binding.Draft, Is.EqualTo("not a number"));
        Assert.That(model.Value, Is.EqualTo("5"));
        Assert.That(model.SetCount, Is.Zero);
        Assert.That(binding.TryCommit(), Is.False);
        Assert.That(model.SetCount, Is.Zero);

        target.Text = "007";
        Assert.That(binding.ValidationError, Is.Null);
        Assert.That(binding.TryCommit(), Is.True);
        Assert.That(model.Value, Is.EqualTo("7"));
        Assert.That(target.Text, Is.EqualTo("7"));
        Assert.That(binding.IsDirty, Is.False);
        Assert.That(model.SetCount, Is.EqualTo(1));
        Assert.That(binding.TryCommit(), Is.True);
        Assert.That(model.SetCount, Is.EqualTo(1));
    }

    [Test]
    public void Draft_text_conflicts_compare_raw_model_values_and_cancel_reloads_latest_value()
    {
        var model = new TextModel("01");
        var target = new TextBox();
        var policy = new UiTextDraftPolicy(format: value => int.Parse(value, CultureInfo.InvariantCulture)
            .ToString(CultureInfo.InvariantCulture),
            parseAndValidate: draft => draft == "2"
                ? UiTextDraftResult.Reject("Enter a different value.")
                : UiTextDraftResult.Accept(draft));
        using UiTextDraftBinding binding = BindDraftText(target, model, policy);

        Assert.That(target.Text, Is.EqualTo("1"));
        target.Text = "2";
        int stateChanges = 0;
        binding.StateChanged += (_, _) => stateChanges++;
        Assert.That(binding.Validate(), Is.False);
        Assert.That(binding.ValidationError, Is.Not.Null);
        stateChanges = 0;
        model.SetWithoutNotification("1");
        model.Raise(nameof(model.Value));

        Assert.That(binding.HasConflict, Is.True,
            "A raw change from 01 to 1 conflicts even though both format as 1.");
        Assert.That(binding.Draft, Is.EqualTo("2"));
        Assert.That(target.Text, Is.EqualTo("2"));
        Assert.That(binding.TryCommit(), Is.False);
        Assert.That(model.SetCount, Is.Zero);
        Assert.That(stateChanges, Is.EqualTo(1));

        model.SetWithoutNotification("01");
        model.Raise(nameof(model.Value));
        Assert.That(binding.HasConflict, Is.False);
        Assert.That(binding.Draft, Is.EqualTo("2"));
        Assert.That(target.Text, Is.EqualTo("2"));
        Assert.That(binding.IsDirty, Is.True);
        Assert.That(binding.ValidationError, Is.Not.Null);
        Assert.That(stateChanges, Is.EqualTo(2));

        binding.Cancel();
        Assert.That(binding.Draft, Is.EqualTo("1"));
        Assert.That(target.Text, Is.EqualTo("1"));
        Assert.That(binding.IsDirty, Is.False);
        Assert.That(binding.HasConflict, Is.False);
        Assert.That(binding.ValidationError, Is.Null);

        model.SetWithoutNotification("3");
        model.Raise(nameof(model.Value));
        Assert.That(target.Text, Is.EqualTo("3"));
        Assert.That(binding.IsDirty, Is.False);
    }

    [Test]
    public void Draft_text_ignores_same_raw_notifications_during_dirty_edit_and_commit()
    {
        var model = new TextModel("1");
        var target = new TextBox();
        int stateChanges = 0;
        var policy = new UiTextDraftPolicy(parseAndValidate: draft =>
        {
            model.Raise(null);
            return UiTextDraftResult.Accept(draft);
        });
        UiTextDraftBinding binding = BindDraftText(target, model, policy);
        using (binding)
        {
            binding.StateChanged += (_, _) => stateChanges++;
            target.Text = "2";
            int afterEdit = stateChanges;
            model.Raise(nameof(model.Value));
            model.Raise(null);
            model.Raise(string.Empty);
            Assert.That(binding.HasConflict, Is.False);
            Assert.That(binding.Draft, Is.EqualTo("2"));
            Assert.That(stateChanges, Is.EqualTo(afterEdit));

            Assert.That(binding.TryCommit(), Is.True);
            Assert.That(model.Value, Is.EqualTo("2"));
            Assert.That(model.SetCount, Is.EqualTo(1));
            Assert.That(binding.HasConflict, Is.False);
        }
    }

    [TestCase("token")]
    [TestCase("target")]
    public void Draft_text_disposal_never_commits_and_releases_owned_subscriptions(string retirement)
    {
        var model = new TextModel("start");
        var target = new TextBox();
        UiTextDraftBinding binding = BindDraftText(target, model);
        target.Text = "uncommitted";
        Assert.That(model.ListenerCount, Is.EqualTo(1));
        Assert.Throws<InvalidOperationException>(() => BindText(target, model));
        Assert.That(model.ListenerCount, Is.EqualTo(1));

        if (retirement == "token") binding.Dispose();
        else target.Dispose();

        Assert.That(model.ListenerCount, Is.Zero);
        Assert.That(model.SetCount, Is.Zero);
        model.Value = "later";
        Assert.That(model.SetCount, Is.EqualTo(1));
        Assert.That(model.DisposeCount, Is.Zero, "The binding borrows its model.");

        if (retirement == "token")
        {
            using IDisposable immediate = BindText(target, model);
            Assert.That(target.Text, Is.EqualTo("later"));
        }
    }

    [TestCase("formatter")]
    [TestCase("parser")]
    [TestCase("getter")]
    [TestCase("setter")]
    public void Draft_text_delegate_exceptions_preserve_the_error_and_keep_established_bindings_attached(string fault)
    {
        var model = new TextModel("start");
        var target = new TextBox();
        var expected = new InvalidOperationException(fault);
        bool failOnce = true;
        var policy = new UiTextDraftPolicy(
            format: value => fault == "formatter" && failOnce ? ThrowOnce() : value,
            parseAndValidate: value => fault == "parser" && failOnce ? ThrowOnceResult() : UiTextDraftResult.Accept(value));

        string ThrowOnce()
        {
            failOnce = false;
            throw expected;
        }

        UiTextDraftResult ThrowOnceResult()
        {
            failOnce = false;
            throw expected;
        }

        if (fault == "formatter")
        {
            Assert.That(Assert.Throws<InvalidOperationException>(() => BindDraftText(target, model, policy)),
                Is.SameAs(expected));
        }
        else
        {
            UiTextDraftBinding binding = BindDraftText(target, model,
                fault == "parser" ? policy : UiTextDraftPolicy.Identity,
                fault == "setter" ? (source, value) =>
                {
                    if (failOnce) { failOnce = false; throw expected; }
                    source.Value = value;
                } : null);
            if (fault == "parser")
                Assert.That(Assert.Throws<InvalidOperationException>(() => binding.Validate()), Is.SameAs(expected));
            else if (fault == "getter")
            {
                model.ReadFailure = expected;
                Assert.That(Assert.Throws<InvalidOperationException>(() => model.Raise(nameof(model.Value))),
                    Is.SameAs(expected));
                model.ReadFailure = null;
                model.Value = "later";
                Assert.That(target.Text, Is.EqualTo("later"));
            }
            else
            {
                target.Text = "edited";
                Assert.That(Assert.Throws<InvalidOperationException>(() => binding.TryCommit()), Is.SameAs(expected));
                Assert.That(binding.TryCommit(), Is.True);
                Assert.That(model.Value, Is.EqualTo("edited"));
            }

            if (fault == "parser") Assert.That(binding.Validate(), Is.True);
            Assert.That(model.ListenerCount, Is.EqualTo(1));
            Assert.Throws<InvalidOperationException>(() => BindText(target, new TextModel("other")));
            binding.Dispose();
            Assert.That(model.ListenerCount, Is.Zero);
            using IDisposable recovered = BindText(target, new TextModel("recovered"));
            Assert.That(target.Text, Is.EqualTo("recovered"));
        }

        if (fault == "formatter")
        {
            Assert.That(model.ListenerCount, Is.Zero);
            using IDisposable recovered = BindText(target, new TextModel("recovered"));
            Assert.That(target.Text, Is.EqualTo("recovered"));
        }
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
    public void Boolean_binding_preserves_mixed_on_equal_refresh_and_tracks_three_state_clicks()
    {
        var model = new BoolModel(true);
        var target = new CheckBox { ThreeState = true, CheckState = CheckBoxCheckState.Indeterminate };
        using var coordinator = new ControlCoordinator(
            [new ControlPlacement(target, new LogicalBounds(0, 0, 40, 20))], target, static () => { });
        using IDisposable binding = UiBinding.BindChecked(target, model, nameof(model.Value),
            source => source.Value, (source, value) => source.Value = value);
        Assert.That(target.CheckState, Is.EqualTo(CheckBoxCheckState.Indeterminate));

        model.Value = true;
        Assert.That(target.CheckState, Is.EqualTo(CheckBoxCheckState.Indeterminate),
            "A matching Boolean refresh must preserve the exact mixed state.");
        Assert.That(model.SetCount, Is.EqualTo(1), "The model refresh must not echo a value back to the model.");

        int stateChanges = 0;
        List<bool> checkedChanges = [];
        List<bool> modelWrites = [];
        target.CheckStateChanged += (_, _) => stateChanges++;
        target.CheckedChanged += (_, change) => checkedChanges.Add(change.IsChecked);
        model.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(model.Value)) modelWrites.Add(model.Value);
        };

        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(target), Is.True);
        void PressSpace()
        {
            coordinator.SpacePressed(isRepeat: false);
            coordinator.SpaceReleased();
        }

        PressSpace();
        Assert.That(target.CheckState, Is.EqualTo(CheckBoxCheckState.Unchecked));
        Assert.That((model.Value, model.SetCount), Is.EqualTo((false, 2)));
        PressSpace();
        Assert.That(target.CheckState, Is.EqualTo(CheckBoxCheckState.Checked));
        Assert.That((model.Value, model.SetCount), Is.EqualTo((true, 3)));
        PressSpace();
        Assert.That(target.CheckState, Is.EqualTo(CheckBoxCheckState.Indeterminate));
        Assert.That((model.Value, model.SetCount), Is.EqualTo((true, 3)),
            "Checked to mixed changes exact state without changing the Boolean model value.");
        Assert.That(stateChanges, Is.EqualTo(3));
        Assert.That(checkedChanges, Is.EqualTo(new[] { false, true }));
        Assert.That(modelWrites, Is.EqualTo(new[] { false, true }));

        model.Value = false;
        Assert.That(target.CheckState, Is.EqualTo(CheckBoxCheckState.Unchecked));
        model.Value = true;
        Assert.That(target.CheckState, Is.EqualTo(CheckBoxCheckState.Checked));
        Assert.That(model.SetCount, Is.EqualTo(5));
        Assert.That(stateChanges, Is.EqualTo(5));
        Assert.That(checkedChanges, Is.EqualTo(new[] { false, true, false, true }));
        Assert.That(modelWrites, Is.EqualTo(new[] { false, true, false, true }));
    }

    [Test]
    public void One_way_boolean_refresh_preserves_mixed_and_space_never_writes_the_model()
    {
        var model = new BoolModel(true);
        var target = new CheckBox { ThreeState = true, CheckState = CheckBoxCheckState.Indeterminate };
        using var coordinator = new ControlCoordinator(
            [new ControlPlacement(target, new LogicalBounds(0, 0, 40, 20))], target, static () => { });
        using IDisposable binding = UiBinding.BindOneWay(target, model, nameof(model.Value), source => source.Value,
            (checkBox, value) => { if (checkBox.IsChecked != value) checkBox.IsChecked = value; });
        List<CheckBoxCheckState> stateChanges = [];
        List<bool> checkedChanges = [];
        target.CheckStateChanged += (_, change) => stateChanges.Add(change.CheckState);
        target.CheckedChanged += (_, change) => checkedChanges.Add(change.IsChecked);

        Assert.That(target.CheckState, Is.EqualTo(CheckBoxCheckState.Indeterminate));
        model.Value = true;
        Assert.That(target.CheckState, Is.EqualTo(CheckBoxCheckState.Indeterminate));
        Assert.That(stateChanges, Is.Empty);

        model.Value = false;
        Assert.That(target.CheckState, Is.EqualTo(CheckBoxCheckState.Unchecked));
        model.Value = true;
        Assert.That(target.CheckState, Is.EqualTo(CheckBoxCheckState.Checked));

        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(target), Is.True);
        void PressSpace()
        {
            coordinator.SpacePressed(isRepeat: false);
            coordinator.SpaceReleased();
        }

        PressSpace();
        Assert.That(target.CheckState, Is.EqualTo(CheckBoxCheckState.Indeterminate));
        PressSpace();
        Assert.That(target.CheckState, Is.EqualTo(CheckBoxCheckState.Unchecked));
        Assert.That(model.SetCount, Is.EqualTo(3), "A one-way control edit must not write the model.");
        Assert.That(stateChanges, Is.EqualTo(new[]
        {
            CheckBoxCheckState.Unchecked, CheckBoxCheckState.Checked,
            CheckBoxCheckState.Indeterminate, CheckBoxCheckState.Unchecked
        }));
        Assert.That(checkedChanges, Is.EqualTo(new[] { false, true, false }));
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
    public void Escaping_model_setter_exception_keeps_binding_attached_for_later_updates()
    {
        var model = new TextModel("initial"); var target = new TextBox();
        bool failOnce = true;
        var expected = new InvalidOperationException("setter");
        using IDisposable binding = UiBinding.BindText(target, model, nameof(model.Value), source => source.Value,
            (source, value) =>
            {
                if (failOnce) { failOnce = false; throw expected; }
                source.Value = value;
            });
        Assert.That(Assert.Throws<InvalidOperationException>(() => target.Text = "edit"), Is.SameAs(expected));
        Assert.That(model.ListenerCount, Is.EqualTo(1));
        target.Text = "later";
        Assert.That(model.Value, Is.EqualTo("later"));
        Assert.That(model.ListenerCount, Is.EqualTo(1));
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
    public void One_way_attachment_refreshes_named_property_and_replaces_source()
    {
        var first = new TextModel("first"); var replacement = new TextModel("replacement"); var label = new Label();
        using var binding = UiBinding.BindOneWayAttachment(label, first, nameof(first.Value), source => source.Value,
            (target, value) => target.Text = value);
        Assert.That(label.Text, Is.EqualTo("first"));
        first.Raise("Other");
        Assert.That(label.Text, Is.EqualTo("first"));
        Assert.That(binding.TryReplaceSource(replacement), Is.True);
        Assert.That(label.Text, Is.EqualTo("replacement"));
        Assert.That(first.ListenerCount, Is.Zero);
        Assert.That(replacement.ListenerCount, Is.EqualTo(1));
        first.Value = "stale";
        Assert.That(label.Text, Is.EqualTo("replacement"));
        replacement.Value = "new";
        Assert.That(label.Text, Is.EqualTo("new"));
    }

    [Test]
    public void Collection_total_works_without_a_view_and_custom_bindings_detach_and_reattach_once()
    {
        var basket = new ToteBasket();
        Assert.That(basket.Total, Is.Zero, "The getter works before any view listens for notifications.");

        var firstDisplay = new BasketTotalDisplay();
        var secondDisplay = new BasketTotalDisplay();
        IDisposable firstBinding = BindTotal(firstDisplay, basket);
        IDisposable secondBinding = BindTotal(secondDisplay, basket);
        var tote = new BasketLine(12.50m);
        var notebook = new BasketLine(5.95m);
        var totals = new List<decimal>();

        basket.Lines.Add(tote);
        totals.Add(basket.Total);

        basket.Lines.Add(notebook);
        totals.Add(basket.Total);

        tote.Quantity = 3;
        totals.Add(basket.Total);

        tote.Quantity = 5;
        totals.Add(basket.Total);

        basket.Lines.Remove(notebook);
        totals.Add(basket.Total);

        basket.Lines.Clear();
        totals.Add(basket.Total);

        string[] expectedPrices = ["£12.50", "£18.45", "£43.45", "£62.20", "£56.25", "£0.00"];
        Assert.That(totals.Select(FormatTotal), Is.EqualTo(expectedPrices));
        Assert.That(firstDisplay.Writes.Skip(1).Select(FormatTotal), Is.EqualTo(expectedPrices));
        Assert.That(secondDisplay.Writes.Skip(1).Select(FormatTotal), Is.EqualTo(expectedPrices));

        firstBinding.Dispose();
        var boundTote = new BasketLine(12.50m);
        basket.Lines.Add(boundTote);

        Assert.That(firstDisplay.Writes, Has.Count.EqualTo(expectedPrices.Length + 1));
        Assert.That(secondDisplay.Writes.Last(), Is.EqualTo(12.50m));
        Assert.That(secondDisplay.Writes, Has.Count.EqualTo(expectedPrices.Length + 2));

        secondBinding.Dispose();
        int firstUpdatesWhileDetached = firstDisplay.Writes.Count;
        int secondUpdatesWhileDetached = secondDisplay.Writes.Count;
        boundTote.Quantity = 2;
        Assert.That(basket.Total, Is.EqualTo(25.00m), "The getter reads the current value after the last view detaches.");
        Assert.That(firstDisplay.Writes, Has.Count.EqualTo(firstUpdatesWhileDetached));
        Assert.That(secondDisplay.Writes, Has.Count.EqualTo(secondUpdatesWhileDetached));

        firstBinding = BindTotal(firstDisplay, basket);
        Assert.That(firstDisplay.Writes.Last(), Is.EqualTo(25.00m));
        int updatesAfterReattach = firstDisplay.Writes.Count;

        boundTote.Quantity = 3;

        Assert.That(firstDisplay.Writes.Last(), Is.EqualTo(37.50m));
        Assert.That(firstDisplay.Writes.Count, Is.EqualTo(updatesAfterReattach + 1));
        firstBinding.Dispose();
    }

    [Test]
    public void One_way_target_disposal_unsubscribes_and_explicit_dispose_is_idempotent()
    {
        var model = new TextModel("initial"); var label = new Label();
        var binding = UiBinding.BindOneWay(label, model, nameof(model.Value), source => source.Value,
            (target, value) => target.Text = value);
        label.Dispose();
        Assert.That(model.ListenerCount, Is.Zero);
        binding.Dispose();
        Assert.That(model.ListenerCount, Is.Zero);
    }

    [Test]
    public void One_way_getter_exception_is_reported_and_later_updates_use_the_same_binding()
    {
        var model = new TextModel("start"); var label = new Label(); bool failNextRead = false;
        var expected = new InvalidOperationException("getter");
        using var binding = UiBinding.BindOneWay(label, model, nameof(model.Value), source =>
        {
            if (failNextRead) { failNextRead = false; throw expected; }
            return source.Value;
        }, (target, value) => target.Text = value);
        failNextRead = true;
        Assert.That(Assert.Throws<InvalidOperationException>(() => model.Value = "boom"), Is.SameAs(expected));
        Assert.That(model.ListenerCount, Is.EqualTo(1));
        model.Value = "later";
        Assert.That(model.ListenerCount, Is.EqualTo(1));
        Assert.That(label.Text, Is.EqualTo("later"));
    }

    [Test]
    public void One_way_setter_exception_is_reported_and_later_updates_use_the_same_binding()
    {
        var model = new TextModel("start");
        var label = new Label();
        bool failNextWrite = false;
        var expected = new InvalidOperationException("setter");
        using var binding = UiBinding.BindOneWay(label, model, nameof(model.Value), source => source.Value,
            (target, value) =>
            {
                if (failNextWrite) { failNextWrite = false; throw expected; }
                target.Text = value;
            });
        failNextWrite = true;
        Assert.That(Assert.Throws<InvalidOperationException>(() => model.Value = "boom"), Is.SameAs(expected));
        Assert.That(model.ListenerCount, Is.EqualTo(1));
        model.Value = "later";
        Assert.That(model.ListenerCount, Is.EqualTo(1));
        Assert.That(label.Text, Is.EqualTo("later"));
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
        int unrelatedObserverCalls = 0;
        slider.ValueChanged += (_, _) => unrelatedObserverCalls++;
        IDisposable binding = UiBinding.BindTwoWay(slider, UiBindingProperties.SliderValue, model,
            nameof(model.Value), source => source.Value, (source, value) => source.Value = value);
        Assert.That(slider.Value, Is.EqualTo(20));
        slider.Value = 34;
        Assert.That(model.Value, Is.EqualTo(34));
        model.Value = 61;
        Assert.That(slider.Value, Is.EqualTo(61));

        int observerCallsBeforeUnbind = unrelatedObserverCalls;
        binding.Dispose();
        model.Value = 72;
        slider.Value = 80;
        Assert.That(model.Value, Is.EqualTo(72), "The unbound slider no longer writes to the model.");
        Assert.That(slider.Value, Is.EqualTo(80), "The unbound model no longer writes to the slider.");
        Assert.That(unrelatedObserverCalls, Is.EqualTo(observerCallsBeforeUnbind + 1),
            "The unrelated observer still receives the later effective edit.");
        Assert.That(model.ListenerCount, Is.Zero);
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
    public void Event_only_binding_does_not_reflect_clamped_values_back_to_the_model()
    {
        var model = new IntModel(150);
        var target = new EventOnlyElement(100);
        using IDisposable binding = UiBinding.BindTwoWay(target, EventOnlyElement.ValueProperty, model,
            nameof(model.Value), source => source.Value, (source, value) => source.Value = value);

        Assert.That(target.Value, Is.EqualTo(100));
        Assert.That(model.Value, Is.EqualTo(150));
        Assert.That(model.SetCount, Is.Zero);

        model.Value = 175;
        int writesAfterSecondClamp = model.SetCount;
        Assert.That(target.Value, Is.EqualTo(100));
        Assert.That(model.Value, Is.EqualTo(175));
        Assert.That(writesAfterSecondClamp, Is.EqualTo(1));

        target.Value = 99;
        Assert.That(model.Value, Is.EqualTo(99));
        Assert.That(model.SetCount, Is.EqualTo(writesAfterSecondClamp + 1));
    }

    [Test]
    public void Event_only_binding_reads_a_nested_edit_when_the_nested_event_arrives_first()
    {
        var model = new IntModel(5);
        var target = new EventOnlyElement(100);
        target.ValueChanged += () =>
        {
            if (target.Value == 5)
                target.Value = 6;
        };

        using IDisposable binding = UiBinding.BindTwoWay(target, EventOnlyElement.ValueProperty, model,
            nameof(model.Value), source => source.Value, (source, value) => source.Value = value);

        Assert.That(target.Value, Is.EqualTo(6));
        Assert.That(model.Value, Is.EqualTo(6));
        Assert.That(model.SetCount, Is.EqualTo(1));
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
                return () => target.ValueChanged -= handler;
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
                return () => textBox.TextChanged -= handler;
            });
        using IDisposable binding = UiBinding.BindTwoWay<Gubb.Ui.UiElement, string, TextModel>(target, property, model,
            nameof(model.Value), source => source.Value, (source, value) => source.Value = value);
        Assert.Throws<InvalidOperationException>(() => BindText(target, new TextModel("other")));
        Assert.That(target.Text, Is.EqualTo("generic"));
        Assert.That(model.ListenerCount, Is.EqualTo(1));
    }

    [Test]
    public void Generic_removal_action_returned_after_reentrant_target_disposal_is_invoked()
    {
        var model = new IntModel(1); var target = new Slider(); int removals = 0;
        var property = new UiBindingProperty<Slider, int>("Reentrant", slider => slider.Value,
            (slider, value) => slider.Value = value, slider => slider.ValuePublicationRevision,
            (slider, changed) => { slider.Dispose(); return () => removals++; });
        Assert.Throws<ObjectDisposedException>(() => UiBinding.BindTwoWay(target, property, model,
            nameof(model.Value), source => source.Value, (source, value) => source.Value = value));
        Assert.That(removals, Is.EqualTo(1));
        Assert.That(model.ListenerCount, Is.Zero);
    }

    [Test]
    public void Generic_removal_failure_is_reported_after_releasing_the_binding_reservation()
    {
        var target = new TextBox();
        var model = new TextModel("initial");
        var cleanupError = new ApplicationException("target listener removal failed");
        var property = new UiBindingProperty<TextBox, string>(nameof(TextBox.Text),
            textBox => textBox.Text, (textBox, value) => textBox.Text = value, textBox => textBox.TextRevision,
            (textBox, changed) =>
            {
                EventHandler handler = (_, _) => changed();
                textBox.TextChanged += handler;
                return () =>
                {
                    textBox.TextChanged -= handler;
                    throw cleanupError;
                };
            });
        IDisposable binding = UiBinding.BindTwoWay(target, property, model,
            nameof(model.Value), source => source.Value, (source, value) => source.Value = value);

        Assert.That(Assert.Throws<ApplicationException>(binding.Dispose), Is.SameAs(cleanupError));
        Assert.That(model.ListenerCount, Is.Zero);
        using IDisposable recovered = BindText(target, new TextModel("recovered"));
        Assert.That(target.Text, Is.EqualTo("recovered"));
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
                return () => textBox.TextChanged -= handler;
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
    public void Generic_revision_constructor_still_rejects_an_explicit_null_revision_reader()
    {
        Assert.Throws<ArgumentNullException>(() => new UiBindingProperty<TextBox, string>(nameof(TextBox.Text),
            textBox => textBox.Text, (textBox, value) => textBox.Text = value, null!,
            (_, _) => static () => { }));
    }

    [Test]
    public void Generic_revision_baseline_failure_after_subscription_removes_listener_and_allows_rebind()
    {
        var target = new TextBox();
        var model = new TextModel("initial");
        var baselineError = new InvalidOperationException("revision baseline");
        bool failBaseline = true;
        int targetListeners = 0;
        int targetRemovals = 0;
        var property = new UiBindingProperty<TextBox, string>(nameof(TextBox.Text),
            textBox => textBox.Text, (textBox, value) => textBox.Text = value,
            textBox => failBaseline ? throw baselineError : textBox.TextRevision,
            (textBox, changed) =>
            {
                EventHandler handler = (_, _) => changed();
                textBox.TextChanged += handler;
                targetListeners++;
                return () =>
                {
                    textBox.TextChanged -= handler;
                    targetListeners--;
                    targetRemovals++;
                };
            });

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() =>
            UiBinding.BindTwoWay(target, property, model,
                nameof(model.Value), source => source.Value, (source, value) => source.Value = value))!;

        Assert.That(error, Is.SameAs(baselineError));
        Assert.That(targetListeners, Is.Zero);
        Assert.That(targetRemovals, Is.EqualTo(1));
        Assert.That(model.ListenerCount, Is.Zero);

        failBaseline = false;
        using IDisposable recovered = UiBinding.BindTwoWay(target, property, model,
            nameof(model.Value), source => source.Value, (source, value) => source.Value = value);
        Assert.That(target.Text, Is.EqualTo("initial"));
        Assert.That(targetListeners, Is.EqualTo(1));
    }

    [Test]
    public void Generic_initial_write_failure_removes_target_listener_and_allows_rebind()
    {
        var target = new TextBox();
        int targetListeners = 0;
        int targetRemovals = 0;
        var property = new UiBindingProperty<TextBox, string>(nameof(TextBox.Text),
            textBox => textBox.Text, (textBox, value) => textBox.Text = value,
            textBox => textBox.TextRevision,
            (textBox, changed) =>
            {
                EventHandler handler = (_, _) => changed();
                textBox.TextChanged += handler;
                targetListeners++;
                return () =>
                {
                    textBox.TextChanged -= handler;
                    targetListeners--;
                    targetRemovals++;
                };
            });
        var invalidModel = new TextModel("line\nbreak");

        Assert.Throws<ArgumentException>(() => UiBinding.BindTwoWay(target, property, invalidModel,
            nameof(invalidModel.Value), source => source.Value, (source, value) => source.Value = value));

        Assert.That(target.Text, Is.Empty);
        Assert.That(targetListeners, Is.Zero);
        Assert.That(targetRemovals, Is.EqualTo(1));
        Assert.That(invalidModel.ListenerCount, Is.Zero);

        var recoveredModel = new TextModel("recovered");
        using IDisposable recovered = UiBinding.BindTwoWay(target, property, recoveredModel,
            nameof(recoveredModel.Value), source => source.Value, (source, value) => source.Value = value);
        Assert.That(target.Text, Is.EqualTo("recovered"));
        target.Text = "edited";
        Assert.That(recoveredModel.Value, Is.EqualTo("edited"));
        Assert.That(targetListeners, Is.EqualTo(1));
        Assert.That(targetRemovals, Is.EqualTo(1));
        Assert.That(recoveredModel.ListenerCount, Is.EqualTo(1));
    }

    [Test]
    public void Generic_revision_failure_preserves_binding_and_property_reservation_for_later_updates()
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
                return () => textBox.TextChanged -= handler;
            });
        using IDisposable binding = UiBinding.BindTwoWay(target, property, model,
            nameof(model.Value), source => source.Value, (source, value) => source.Value = value);
        throwRevision = true;

        Assert.That(() => target.Text = "edited", Throws.InvalidOperationException.With.Message.EqualTo("revision"));

        Assert.That(model.ListenerCount, Is.EqualTo(1));
        Assert.Throws<InvalidOperationException>(() => BindText(target, new TextModel("other")));
        throwRevision = false;
        target.Text = "later";
        Assert.That(model.Value, Is.EqualTo("later"));
        Assert.That(model.ListenerCount, Is.EqualTo(1));
        binding.Dispose();
        Assert.That(model.ListenerCount, Is.Zero);
        using IDisposable recovered = BindText(target, new TextModel("recovered"));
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
            add
            {
                _propertyChanged += value;
                ListenerCount++;
            }
            remove
            {
                _propertyChanged -= value;
                ListenerCount--;
            }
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
                return () => target.ValueChanged -= handler;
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
        target.AttachTreeWithChangeDetails((node, kind) =>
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
        target.AttachTreeWithChangeDetails((node, kind) =>
        {
            if (entered || kind != UiChangeKind.Structure || firstRow.Parent is not null ||
                target.Items.Count != 2 || target.Items[0].RawText != replacement.ToString()) return;
            entered = true;
            candidateItem = target.Items[0];
            candidateRow = target.Row(candidateItem)!;
            if (mutation == "clear-then-add-and-throw")
                _ = candidateRow.RegisterBeforeDisposeCallback(() => staleCandidateDisposals++);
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
        _ = firstRow.RegisterBeforeDisposeCallback(() => firstDisposals++);
        _ = secondRow.RegisterBeforeDisposeCallback(() => secondDisposals++);
        bool entered = false;
        ListItem? stagedItem = null;
        Button? stagedRow = null;
        target.AttachTreeWithChangeDetails((node, kind) =>
        {
            if (entered || kind != UiChangeKind.Structure || firstRow.Parent is not null ||
                target.Items.Count != 2 || target.Items[0].RawText != replacement.ToString()) return;
            entered = true;
            stagedItem = target.Items[0];
            stagedRow = target.Row(stagedItem)!;
            Assert.That(stagedRow.Parent, Is.Null);
            binding.Dispose();
            adopter.AddChild(stagedRow);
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
    public void Item_text_binding_tracks_duplicate_occurrences_and_retires_subscriptions()
    {
        var repeated = new TextModel("repeat");
        var other = new TextModel("other");
        var source = new ObservableCollection<TextModel> { repeated, repeated, other };
        var target = new ListBox();
        using IDisposable binding = UiBinding.BindItemText(target, source, nameof(TextModel.Value), item => item.Value);
        ListItem firstRepeat = target.Items[0];
        ListItem secondRepeat = target.Items[1];
        ListItem otherRow = target.Items[2];

        Assert.That(firstRepeat, Is.Not.SameAs(secondRepeat));
        Assert.That(target.Items.Select(item => item.RawText), Is.EqualTo(new[] { "repeat", "repeat", "other" }));
        Assert.That(repeated.ListenerCount, Is.EqualTo(2));
        Assert.That(other.ListenerCount, Is.EqualTo(1));

        repeated.SetWithoutNotification("named");
        repeated.Raise(nameof(TextModel.Value));
        Assert.That(target.Items.Take(2).Select(item => item.RawText), Is.EqualTo(new[] { "named", "named" }));
        repeated.SetWithoutNotification("all properties");
        repeated.Raise(null);
        Assert.That(target.Items.Take(2).Select(item => item.RawText), Is.EqualTo(new[] { "all properties", "all properties" }));
        repeated.SetWithoutNotification("empty name");
        repeated.Raise(string.Empty);
        Assert.That(target.Items.Take(2).Select(item => item.RawText), Is.EqualTo(new[] { "empty name", "empty name" }));
        repeated.SetWithoutNotification("ignored property");
        repeated.Raise("Other");
        Assert.That(target.Items.Take(2).Select(item => item.RawText), Is.EqualTo(new[] { "empty name", "empty name" }));

        target.SelectedItem = secondRepeat;
        source.Move(2, 0);
        Assert.That(target.Items, Is.EqualTo(new[] { otherRow, firstRepeat, secondRepeat }));
        Assert.That(target.SelectedItem, Is.SameAs(secondRepeat));
        source.RemoveAt(2);
        Assert.That(target.Items, Is.EqualTo(new[] { otherRow, firstRepeat }));
        Assert.That(target.SelectedItem, Is.Null);
        Assert.That(repeated.ListenerCount, Is.EqualTo(1));
        repeated.Value = "surviving occurrence";
        Assert.That(target.Items[1], Is.SameAs(firstRepeat));
        Assert.That(firstRepeat.RawText, Is.EqualTo("surviving occurrence"));
        Assert.That(otherRow.RawText, Is.EqualTo("other"));

        binding.Dispose();
        Assert.That(repeated.ListenerCount, Is.Zero);
        Assert.That(other.ListenerCount, Is.Zero);
        string[] retiredRows = target.Items.Select(item => item.RawText).ToArray();
        Assert.That(repeated.DisposeCount, Is.Zero);
        Assert.That(other.DisposeCount, Is.Zero);
        repeated.Value = "after disposal";
        other.Value = "after disposal";
        Assert.That(target.Items.Select(item => item.RawText), Is.EqualTo(retiredRows));
        Assert.That(repeated.DisposeCount, Is.Zero);
        Assert.That(other.DisposeCount, Is.Zero);
    }

    [Test]
    public void Template_binding_tracks_duplicate_occurrences_and_updates_each_card_in_place()
    {
        var repeated = new TemplateContactModel("same", "first@example.test");
        var other = new TemplateContactModel("same", "other@example.test");
        var source = new ObservableCollection<TemplateContactModel> { repeated, repeated, other };
        var target = new ListBox { SelectionMode = ListBoxSelectionMode.Extended };
        CompiledUiTemplate template = CreateContactTemplate();
        using ListBoxBinding<TemplateContactModel> binding = UiBinding.BindTemplateItems(target, source,
            template, "Name", contact => new Dictionary<string, string>
            {
                ["Name"] = contact.Name,
                ["Email"] = contact.Email
            });

        ListItem firstOccurrence = target.Items[0];
        ListItem secondOccurrence = target.Items[1];
        ListItem otherOccurrence = target.Items[2];
        Button firstRow = target.Row(firstOccurrence)!;
        Button secondRow = target.Row(secondOccurrence)!;
        Button otherRow = target.Row(otherOccurrence)!;
        UiInstance firstCard = (UiInstance)firstRow.InternalChildren.Single();
        UiInstance secondCard = (UiInstance)secondRow.InternalChildren.Single();
        Assert.That(firstOccurrence, Is.Not.SameAs(secondOccurrence));
        Assert.That(firstCard, Is.Not.SameAs(secondCard));
        Assert.That(repeated.ListenerCount, Is.EqualTo(2));
        Assert.That(binding.TryGetValue(firstOccurrence, out TemplateContactModel? firstModel), Is.True);
        Assert.That(firstModel, Is.SameAs(repeated));
        Assert.That(binding.TryGetValue(secondOccurrence, out TemplateContactModel? secondModel), Is.True);
        Assert.That(secondModel, Is.SameAs(repeated));

        target.SelectedItem = otherOccurrence;
        source.Move(2, 0);
        Assert.That(binding.TryGetValue(target.SelectedItem!, out TemplateContactModel? otherModel), Is.True);
        Assert.That(otherModel, Is.SameAs(other));
        Assert.That(target.Row(otherOccurrence), Is.SameAs(otherRow));

        target.SelectedItem = secondOccurrence;
        source.Move(2, 1);
        Assert.That(target.SelectedItem, Is.SameAs(secondOccurrence));
        Assert.That(binding.TryGetValue(target.SelectedItem!, out TemplateContactModel? selectedModel), Is.True);
        Assert.That(selectedModel, Is.SameAs(repeated));
        Assert.That(target.Row(firstOccurrence), Is.SameAs(firstRow));
        Assert.That(target.Row(secondOccurrence), Is.SameAs(secondRow));

        repeated.Name = "renamed";
        Assert.That(firstOccurrence.Text, Is.EqualTo("renamed"));
        Assert.That(secondOccurrence.Text, Is.EqualTo("renamed"));
        foreach (UiInstance card in new[] { firstCard, secondCard })
        {
            Assert.That(card.Find<Label>("name-short")!.Text, Is.EqualTo("renamed"));
            Assert.That(card.Find<Label>("name-heading")!.Text, Is.EqualTo("renamed"));
        }

        repeated.Email = "updated@example.test";
        Assert.That(target.Row(firstOccurrence), Is.SameAs(firstRow));
        Assert.That(target.Row(secondOccurrence), Is.SameAs(secondRow));
        Assert.That(firstCard.Find<Label>("email")!.Text, Is.EqualTo("updated@example.test"));
        Assert.That(secondCard.Find<Label>("email")!.Text, Is.EqualTo("updated@example.test"));

        source.RemoveAt(1);
        Assert.That(binding.TryGetValue(secondOccurrence, out _), Is.False);
        Assert.That(repeated.ListenerCount, Is.EqualTo(1));
        binding.Dispose();
        Assert.That(repeated.ListenerCount, Is.Zero);
        Assert.That(binding.TryGetValue(firstOccurrence, out _), Is.False);

        firstOccurrence.Text = "manual caption";
        Assert.That(firstCard.Find<Label>("name-short")!.Text, Is.EqualTo("manual caption"));
        Assert.That(firstCard.Find<Label>("name-heading")!.Text, Is.EqualTo("manual caption"));
        repeated.Name = "after disconnect";
        Assert.That(firstOccurrence.Text, Is.EqualTo("manual caption"));
        target.Dispose();
    }

    [Test]
    public void Template_binding_checks_primary_field_and_factory_conflicts_before_connecting()
    {
        var source = new ObservableCollection<TemplateContactModel>();
        CompiledUiTemplate template = CreateContactTemplate();
        var listWithManualTemplate = new ListBox();
        listWithManualTemplate.SetItemTemplate(_ => new UiInstance());

        Assert.Throws<InvalidOperationException>(() => UiBinding.BindTemplateItems(listWithManualTemplate,
            source, template, "Name", contact => new Dictionary<string, string>
            {
                ["Name"] = contact.Name,
                ["Email"] = contact.Email
            }));
        Assert.That(listWithManualTemplate.Items, Is.Empty);
        listWithManualTemplate.Dispose();

        var listWithMissingField = new ListBox();
        Assert.Throws<ArgumentException>(() => UiBinding.BindTemplateItems(listWithMissingField,
            source, template, "Unknown", contact => new Dictionary<string, string>()));
        Assert.That(listWithMissingField.Items, Is.Empty);
        listWithMissingField.Dispose();
    }

    [Test]
    public void Template_binding_reprojects_survivors_after_a_projection_moves_the_source()
    {
        var first = new TemplateContactModel("first", "first@example.test");
        var second = new TemplateContactModel("second", "second@example.test");
        var source = new ObservableCollection<TemplateContactModel> { first, second };
        var target = new ListBox();
        bool moveDuringProjection = false;
        using ListBoxBinding<TemplateContactModel> binding = UiBinding.BindTemplateItems(target, source,
            CreateContactTemplate(), "Name", contact =>
            {
                if (moveDuringProjection && ReferenceEquals(contact, first))
                {
                    moveDuringProjection = false;
                    source.Move(0, 1);
                }
                return new Dictionary<string, string>
                {
                    ["Name"] = contact.Name,
                    ["Email"] = contact.Email
                };
            });
        ListItem firstItem = target.Items[0];
        ListItem secondItem = target.Items[1];
        Button firstRow = target.Row(firstItem)!;
        UiInstance firstCard = (UiInstance)firstRow.InternalChildren.Single();

        first.SetNameWithoutNotification("updated first");
        moveDuringProjection = true;
        first.Raise(nameof(first.Name));

        Assert.That(target.Items, Is.EqualTo(new[] { secondItem, firstItem }));
        Assert.That(firstItem.Text, Is.EqualTo("updated first"));
        Assert.That(target.Row(firstItem), Is.SameAs(firstRow));
        Assert.That(((UiInstance)target.Row(firstItem)!.InternalChildren.Single()), Is.SameAs(firstCard));
        Assert.That(firstCard.Find<Label>("name-short")!.Text, Is.EqualTo("updated first"));
        Assert.That(first.ListenerCount, Is.EqualTo(1));
        Assert.That(second.ListenerCount, Is.EqualTo(1));
        target.Dispose();
    }

    [Test]
    public void Template_selection_preserves_duplicate_occurrence_and_clears_removed_occurrence()
    {
        EqualContactModel first = new("same", "same@example.test");
        EqualContactModel repeated = new("same", "same@example.test");
        var source = new ObservableCollection<EqualContactModel> { first, repeated, repeated };
        var list = new ListBox();
        using ListBoxBinding<EqualContactModel> items = UiBinding.BindTemplateItems(list, source,
            CreateContactTemplate(), "Name", contact => new Dictionary<string, string>
            {
                ["Name"] = contact.Name,
                ["Email"] = contact.Email
            });
        Exception? disposeError = null;
        var wrongThread = new Thread(() =>
        {
            try { items.Dispose(); }
            catch (Exception error) { disposeError = error; }
        });
        wrongThread.Start();
        wrongThread.Join();
        Assert.That(disposeError, Is.TypeOf<InvalidOperationException>());
        Assert.That(items.TryGetValue(list.Items[0], out EqualContactModel? stillMapped), Is.True);
        Assert.That(stillMapped, Is.SameAs(first));

        var model = new SelectedContactModel<EqualContactModel>(repeated);
        using IDisposable selection = UiBinding.BindSelectedItem(items, model,
            nameof(model.Selected), viewModel => viewModel.Selected,
            (viewModel, value) => viewModel.Selected = value);

        ListItem firstOccurrence = list.Items[1];
        ListItem secondOccurrence = list.Items[2];
        Assert.That(list.SelectedItem, Is.SameAs(firstOccurrence),
            "An initial model match must use the first occurrence by reference.");

        list.SelectedItem = secondOccurrence;
        Assert.That(model.Selected, Is.SameAs(repeated));
        Assert.That(list.SelectedItem, Is.SameAs(secondOccurrence),
            "Selecting another occurrence of the same model must keep that row.");

        source.RemoveAt(2);

        Assert.That(model.Selected, Is.Null,
            "Removing the selected occurrence must clear the model even while another row still represents the same model.");
        Assert.That(list.SelectedItem, Is.Null);
        Assert.Throws<InvalidOperationException>(() => model.Selected =
            new EqualContactModel("missing", "missing@example.test"));
        Assert.That(list.SelectedItem, Is.Null);
        items.Dispose();
        Assert.Throws<ObjectDisposedException>(() => UiBinding.BindSelectedItem(items, model,
            nameof(model.Selected), viewModel => viewModel.Selected,
            (viewModel, value) => viewModel.Selected = value));
        model.Selected = first;
        Assert.That(list.SelectedItem, Is.Null, "Disposing the row mapping must disconnect selection synchronisation.");
    }

    [Test]
    public void Template_selection_disconnects_when_collection_projection_fails()
    {
        var first = new TemplateContactModel("first", "first@example.test");
        var source = new ObservableCollection<TemplateContactModel> { first };
        var list = new ListBox();
        using ListBoxBinding<TemplateContactModel> items = UiBinding.BindTemplateItems(list, source,
            CreateContactTemplate(), "Name", contact =>
            {
                if (contact.Name == "fail") throw new InvalidOperationException("projection failed");
                return new Dictionary<string, string> { ["Name"] = contact.Name, ["Email"] = contact.Email };
            });
        var model = new SelectedContactModel<TemplateContactModel>(first);
        using IDisposable selection = UiBinding.BindSelectedItem(items, model,
            nameof(model.Selected), viewModel => viewModel.Selected,
            (viewModel, value) => viewModel.Selected = value);
        ListItem selectedRow = list.SelectedItem!;

        Assert.Throws<InvalidOperationException>(() => source.Add(new TemplateContactModel("fail", "fail@example.test")));

        Assert.That(list.SelectedItem, Is.SameAs(selectedRow));
        Assert.That(model.Selected, Is.SameAs(first), "Retired rows must not clear the selected model after collection projection fails.");
        Assert.Throws<ObjectDisposedException>(() => UiBinding.BindSelectedItem(items, model,
            nameof(model.Selected), viewModel => viewModel.Selected,
            (viewModel, value) => viewModel.Selected = value));
    }

    [Test]
    public void Current_template_binding_updates_in_place_replaces_and_disconnects_models()
    {
        var first = new TemplateContactModel("first", "first@example.test");
        var second = new TemplateContactModel("second", "second@example.test");
        var model = new SelectedContactModel<TemplateContactModel>(first);
        var host = new UiInstance();
        CompiledUiTemplate template = CreateContactTemplate();
        using IDisposable binding = UiBinding.BindTemplate(host, template, model,
            nameof(model.Selected), viewModel => viewModel.Selected,
            contact => new Dictionary<string, string>
            {
                ["Name"] = contact.Name,
                ["Email"] = contact.Email
            });

        UiInstance firstInstance = (UiInstance)host.InternalChildren.Single();
        Assert.That(first.ListenerCount, Is.EqualTo(1));
        first.Name = "updated first";
        Assert.That(host.InternalChildren.Single(), Is.SameAs(firstInstance));
        Assert.That(firstInstance.Find<Label>("name-heading")!.Text, Is.EqualTo("updated first"));

        model.Selected = second;
        UiInstance secondInstance = (UiInstance)host.InternalChildren.Single();
        Assert.That(secondInstance, Is.Not.SameAs(firstInstance));
        Assert.That(first.ListenerCount, Is.Zero);
        Assert.That(second.ListenerCount, Is.EqualTo(1));

        model.Selected = null;
        Assert.That(host.InternalChildren, Is.Empty);
        Assert.That(second.ListenerCount, Is.Zero);
        model.Selected = second;
        Assert.That(second.ListenerCount, Is.EqualTo(1));
        host.Dispose();
        Assert.That(second.ListenerCount, Is.Zero, "Disposing the host must detach the current item's subscription.");
    }

    [Test]
    public void Current_template_binding_reconciles_selection_changed_during_initial_projection()
    {
        var first = new TemplateContactModel("first", "first@example.test");
        var second = new TemplateContactModel("second", "second@example.test");
        var model = new SelectedContactModel<TemplateContactModel>(first);
        var host = new UiInstance();
        bool changeSelectionDuringProjection = true;
        using IDisposable binding = UiBinding.BindTemplate(host, CreateContactTemplate(), model,
            nameof(model.Selected), viewModel => viewModel.Selected,
            contact =>
            {
                if (changeSelectionDuringProjection && ReferenceEquals(contact, first))
                {
                    changeSelectionDuringProjection = false;
                    model.Selected = second;
                }
                return new Dictionary<string, string>
                {
                    ["Name"] = contact.Name,
                    ["Email"] = contact.Email
                };
            });

        UiInstance current = (UiInstance)host.InternalChildren.Single();
        Assert.That(current.Find<Label>("name-heading")!.Text, Is.EqualTo("second"));
        Assert.That(first.ListenerCount, Is.Zero);
        Assert.That(second.ListenerCount, Is.EqualTo(1));
        model.Selected = null;
        Assert.That(host.InternalChildren, Is.Empty);
        Assert.That(second.ListenerCount, Is.Zero);
        host.Dispose();
    }

    [Test]
    public void Item_text_binding_retires_reset_rows_and_reconnects_readded_items()
    {
        var first = new TextModel("first");
        var second = new TextModel("second");
        var source = new ObservableCollection<TextModel> { first, second };
        var target = new ListBox();
        using IDisposable binding = UiBinding.BindItemText(target, source, nameof(TextModel.Value), item => item.Value);

        ListItem firstRow = target.Items[0];
        ListItem secondRow = target.Items[1];
        source.Clear();

        Assert.That(target.Items, Is.Empty);
        Assert.That(first.ListenerCount, Is.Zero);
        Assert.That(second.ListenerCount, Is.Zero);
        first.Value = "retired";
        Assert.That(target.Items, Is.Empty);

        source.Add(first);
        Assert.That(target.Items, Has.Count.EqualTo(1));
        Assert.That(target.Items[0], Is.Not.SameAs(firstRow));
        Assert.That(target.Items[0].RawText, Is.EqualTo("retired"));
        Assert.That(first.ListenerCount, Is.EqualTo(1));
        first.Value = "reattached";
        Assert.That(target.Items[0].RawText, Is.EqualTo("reattached"));
        Assert.That(firstRow.ListBox, Is.Null);
        Assert.That(secondRow.ListBox, Is.Null);

        target.Dispose();
        Assert.That(first.ListenerCount, Is.Zero);
        Assert.That(first.DisposeCount, Is.Zero);
        Assert.That(second.DisposeCount, Is.Zero);
    }

    [Test]
    public void Item_text_binding_disconnects_all_subscriptions_when_a_getter_throws()
    {
        var failing = new TextModel("failing");
        var other = new TextModel("other");
        var source = new ObservableCollection<TextModel> { failing, other };
        var target = new ListBox();
        using IDisposable binding = UiBinding.BindItemText(target, source, nameof(TextModel.Value), item => item.Value);
        string[] rowsBeforeFailure = target.Items.Select(item => item.RawText).ToArray();
        var expected = new InvalidOperationException("item getter failed");
        failing.ReadFailure = expected;

        InvalidOperationException actual = Assert.Throws<InvalidOperationException>(() => failing.Raise(nameof(TextModel.Value)))!;

        Assert.That(actual, Is.SameAs(expected));
        Assert.That(failing.ListenerCount, Is.Zero);
        Assert.That(other.ListenerCount, Is.Zero);
        failing.ReadFailure = null;
        failing.Value = "after failure";
        other.Value = "after failure";
        var added = new TextModel("added after disconnect");
        source.Add(added);
        Assert.That(target.Items.Select(item => item.RawText), Is.EqualTo(rowsBeforeFailure));
        Assert.That(added.ListenerCount, Is.Zero);
        Assert.That(failing.DisposeCount, Is.Zero);
        Assert.That(other.DisposeCount, Is.Zero);
        Assert.That(added.DisposeCount, Is.Zero);
    }

    [Test]
    public void Item_text_binding_target_disposal_during_getter_retires_borrowed_item_and_collection()
    {
        var item = new TextModel("before");
        var source = new ObservableCollection<TextModel> { item };
        var target = new ListBox();
        bool disposeTargetDuringRead = false;
        using IDisposable binding = UiBinding.BindItemText(target, source, nameof(TextModel.Value), model =>
        {
            if (disposeTargetDuringRead) target.Dispose();
            return model.Value;
        });
        Assert.That(item.ListenerCount, Is.EqualTo(1));

        disposeTargetDuringRead = true;
        item.Raise(nameof(TextModel.Value));

        Assert.That(target.IsDisposed, Is.True);
        Assert.That(item.ListenerCount, Is.Zero);
        var added = new TextModel("after target disposal");
        source.Add(added);
        Assert.That(added.ListenerCount, Is.Zero);
        Assert.That(item.DisposeCount, Is.Zero);
        Assert.That(added.DisposeCount, Is.Zero);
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
    public void DropDownList_binding_maps_selection_by_reference_or_unique_value_and_releases_old_sources()
    {
        var first = new DropDownCustomer("same", "Alder & Finch");
        var second = new DropDownCustomer("other", "Alder & Finch");
        var customers = new ObservableCollection<DropDownCustomer> { first, second };
        var model = new DropDownCustomerSelection(second);
        var target = new DropDownList(Array.Empty<DropDownOption>());
        using (DropDownListBinding<DropDownCustomer> items = UiBinding.BindItems(target, customers,
            customer => new DropDownOption(customer.Name, customer.Id)))
        using (UiBinding.BindSelectedItem(items, model, nameof(model.Selected),
            source => source.Selected, (source, value) => source.Selected = value))
        {
            Assert.That(target.SelectedIndex, Is.EqualTo(1));
            Assert.That(items.TryGetItem(1, out DropDownCustomer? mapped), Is.True);
            Assert.That(mapped, Is.SameAs(second));
            Assert.That(items.TryGetItem(2, out _), Is.False);
            customers.Move(1, 0);
            Assert.That(target.SelectedIndex, Is.EqualTo(0));
            Assert.That(model.Selected, Is.SameAs(second), "Reordering keeps the selected model reference.");
            target.SelectedIndex = 1;
            Assert.That(model.Selected, Is.SameAs(first));
            Assert.That(target.Options.Select(option => option.Text), Is.EqualTo(new[] { "Alder & Finch", "Alder & Finch" }));

            first.Name = "Alder & Finch Ltd";
            Assert.That(target.Options[1].Text, Is.EqualTo("Alder & Finch Ltd"));

            customers.Remove(first);
            Assert.That(model.Selected, Is.Null);
            Assert.That(model.SetCount, Is.EqualTo(2));
        }

        int displayedCount = target.Options.Count;
        customers.Add(new DropDownCustomer("later", "Later"));
        Assert.That(target.Options, Has.Count.EqualTo(displayedCount), "A disposed binding must stop observing its former list.");
    }

    [Test]
    public void DropDownList_binding_uses_current_occurrence_and_reconciles_a_refused_selection()
    {
        var repeated = new DropDownCustomer("same", "Same");
        var other = new DropDownCustomer("other", "Same");
        var customers = new ObservableCollection<DropDownCustomer> { repeated, other, repeated };
        var model = new DropDownCustomerSelection(repeated) { RefuseChanges = true };
        var target = new DropDownList([new DropDownOption("old", "old")], selectedIndex: 0);
        using DropDownListBinding<DropDownCustomer> items = UiBinding.BindItems(target, customers,
            customer => new DropDownOption(customer.Name, customer.Id));
        using IDisposable selected = UiBinding.BindSelectedItem(items, model, nameof(model.Selected),
            source => source.Selected, (source, value) => source.Selected = value);
        Assert.That(target.Options, Has.Count.EqualTo(3), "The initial collection replaces prior options even when its initial selection is empty.");
        Assert.That(target.SelectedIndex, Is.EqualTo(0), "The first matching reference is used when no occurrence was already selected.");

        target.SelectedIndex = 2;
        Assert.That(target.SelectedIndex, Is.EqualTo(2), "An existing matching occurrence is retained.");

        model.RefuseChanges = true;
        target.SelectedIndex = 1;
        Assert.That(target.SelectedIndex, Is.EqualTo(0), "A setter refusal reads the model back through the normal two-way binding.");
        Assert.That(model.Selected, Is.SameAs(repeated));
    }

    [Test]
    public void DropDownList_object_selection_clears_when_a_new_instance_reuses_its_id()
    {
        var original = new DropDownCustomer("same-id", "Same caption");
        var customers = new ObservableCollection<DropDownCustomer> { original };
        var model = new DropDownCustomerSelection(original);
        var target = new DropDownList(Array.Empty<DropDownOption>());
        using DropDownListBinding<DropDownCustomer> items = UiBinding.BindItems(target, customers,
            customer => new DropDownOption(customer.Name, customer.Id));
        using IDisposable selected = UiBinding.BindSelectedItem(items, model, nameof(model.Selected),
            source => source.Selected, (source, value) => source.Selected = value);

        customers[0] = new DropDownCustomer("same-id", "Same caption");
        Assert.That(target.SelectedIndex, Is.EqualTo(-1));
        Assert.That(model.Selected, Is.Null, "Object selection follows reference identity, even when an ID and caption are reused.");
    }

    [Test]
    public void DropDownList_value_binding_keeps_selection_when_reloaded_object_has_the_same_unique_value()
    {
        var original = new DropDownCustomer("customer-2", "Second");
        var customers = new ObservableCollection<DropDownCustomer> { new("customer-1", "First"), original };
        var model = new DropDownCustomerId("customer-2");
        var target = new DropDownList(Array.Empty<DropDownOption>());
        using DropDownListBinding<DropDownCustomer> items = UiBinding.BindItems(target, customers,
            customer => new DropDownOption(customer.Name, customer.Id));
        using IDisposable selected = UiBinding.BindSelectedValue(items, model, nameof(model.Selected),
            source => source.Selected, (source, value) => source.Selected = value);
        int selectionEvents = 0;
        target.SelectionChanged += (_, _) => selectionEvents++;

        var replacement = new DropDownCustomer("customer-2", "Second, reloaded");
        customers[1] = replacement;
        Assert.That(target.SelectedIndex, Is.EqualTo(1));
        Assert.That(target.SelectedValue, Is.EqualTo("customer-2"));
        Assert.That(target.Options[1].Text, Is.EqualTo("Second, reloaded"));
        Assert.That(selectionEvents, Is.Zero, "Replacing the model object at the same index and value does not manufacture a public selection event.");

        Assert.Throws<InvalidOperationException>(() => customers.Add(new DropDownCustomer("customer-2", "Duplicate value")));
        Assert.That(target.Options, Has.Count.EqualTo(2), "A duplicate value cannot replace the last usable options.");
        customers.RemoveAt(2);
        Assert.That(target.Options, Has.Count.EqualTo(2), "A later valid collection change is still applied after the rejected projection.");
    }

    [Test]
    public void DropDownList_owned_bindings_replace_the_list_and_ignore_the_old_source()
    {
        var first = new DropDownCustomer("first", "First");
        var model = new DropDownCustomersModel(new ObservableCollection<DropDownCustomer> { first }, "first");
        var target = new DropDownList(Array.Empty<DropDownOption>());
        using DropDownListBinding<DropDownCustomer> items = UiBinding.BindItemsOwned(target, model,
            nameof(model.Customers), source => source.Customers,
            customer => new DropDownOption(customer.Name, customer.Id), static () => true, null);
        using IDisposable selected = UiBinding.BindSelectedValueOwned(items, model, nameof(model.SelectedId),
            source => source.SelectedId, (source, value) => source.SelectedId = value, static () => true, null);

        var replacement = new DropDownCustomer("next", "Next");
        var next = new ObservableCollection<DropDownCustomer> { replacement };
        model.Customers = next;
        Assert.That(target.Options.Select(option => option.Value), Is.EqualTo(new[] { "next" }));
        Assert.That(target.SelectedValue, Is.Null);
        Assert.That(model.SelectedId, Is.Null);

        model.OldCollection!.Add(new DropDownCustomer("stale", "Stale"));
        Assert.That(target.Options, Has.Count.EqualTo(1));

        int selectionEvents = 0;
        target.SelectionChanged += (_, _) => selectionEvents++;
        var sameItems = new ObservableCollection<DropDownCustomer> { replacement };
        model.Customers = sameItems;

        replacement.Name = "Updated";
        Assert.That(target.Options.Single().Text, Is.EqualTo("Updated"),
            "Replacing the collection with the same objects and projected options keeps item notifications attached.");
        Assert.That(selectionEvents, Is.Zero, "An unchanged option list does not raise a selection event.");

        model.OldCollection!.Add(new DropDownCustomer("later", "Later"));
        Assert.That(target.Options, Has.Count.EqualTo(1), "The prior collection no longer updates the options.");
    }

    [Test]
    public void DropDownList_binding_rechecks_the_source_after_popup_cancellation()
    {
        var first = new DropDownCustomer("first", "First");
        var customers = new ObservableCollection<DropDownCustomer> { first };
        var target = new DropDownList(Array.Empty<DropDownOption>());
        using DropDownListBinding<DropDownCustomer> items = UiBinding.BindItems(target, customers,
            customer => new DropDownOption(customer.Name, customer.Id));
        using IDisposable cancellation = target.RegisterInteractionCancellation(() =>
            customers.Add(new DropDownCustomer("from-cancel", "Added during cancellation")));

        customers.Add(new DropDownCustomer("trigger", "Trigger"));

        Assert.That(target.Options.Select(option => option.Value),
            Is.EqualTo(new[] { "first", "trigger", "from-cancel" }));
    }

    [Test]
    public void DropDownList_binding_keeps_the_last_options_when_item_projection_fails()
    {
        var customer = new DropDownCustomer("customer", "Valid");
        var customers = new ObservableCollection<DropDownCustomer> { customer };
        var target = new DropDownList(Array.Empty<DropDownOption>());
        using DropDownListBinding<DropDownCustomer> items = UiBinding.BindItems(target, customers,
            value => new DropDownOption(value.Name, value.Id));

        Assert.Throws<ArgumentException>(() => customer.Name = "Invalid\ncaption");
        Assert.That(target.Options.Single().Text, Is.EqualTo("Valid"));

        customer.Name = "Corrected";
        Assert.That(target.Options.Single().Text, Is.EqualTo("Corrected"));
    }

    [Test]
    public void DropDownList_binding_accepts_a_fixed_non_notifying_list()
    {
        var first = new PlainDropDownCustomer("fixed", "Fixed list");
        var target = new DropDownList(Array.Empty<DropDownOption>());
        using DropDownListBinding<PlainDropDownCustomer> items = UiBinding.BindItems(target,
            new[] { first }, customer => new DropDownOption(customer.Name, customer.Id));

        Assert.That(target.Options.Single().Text, Is.EqualTo("Fixed list"));
        Assert.That(items.TryGetItem(0, out PlainDropDownCustomer? mapped), Is.True);
        Assert.That(mapped, Is.SameAs(first));
    }

    [Test]
    public void Collection_binding_target_disposal_disconnects_updates()
    {
        var source = new AddCallbackCollection<int>([1], static () => { });
        var target = new ListBox();
        int factoryCalls = 0;
        _ = UiBinding.BindItems(target, source, item =>
        {
            factoryCalls++;
            return new ListItem(item.ToString());
        });
        Assert.That(source.ListenerCount, Is.EqualTo(1));

        target.Dispose();

        Assert.That(source.ListenerCount, Is.Zero);
        source.Add(2);
        Assert.That(factoryCalls, Is.EqualTo(1));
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
        (WeakReference Source, IDisposable Binding) disposed = CreateDisposedCollectionBindingSource();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.That(disposed.Source.IsAlive, Is.False);
        GC.KeepAlive(disposed.Binding);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Source, IDisposable Binding) CreateDisposedCollectionBindingSource()
    {
        var source = new ObservableCollection<int> { 1, 2 };
        var target = new ListBox();
        IDisposable binding = UiBinding.BindItems(target, source, item => new ListItem(item.ToString()));
        binding.Dispose();
        return (new WeakReference(source), binding);
    }

    private static IDisposable BindTotal(BasketTotalDisplay target, ToteBasket basket) =>
        UiBinding.BindOneWay(target, basket, nameof(ToteBasket.Total), source => source.Total,
            (display, total) => display.Record(total));

    private static string FormatTotal(decimal total) =>
        total.ToString("C2", CultureInfo.GetCultureInfo("en-GB"));

    private static IDisposable BindText(TextBox target, TextModel model) =>
        UiBinding.BindText(target, model, nameof(model.Value), source => source.Value, (source, value) => source.Value = value);

    private static UiTextDraftBinding BindDraftText(TextBox target, TextModel model,
        UiTextDraftPolicy? policy = null, Action<TextModel, string>? setValue = null) =>
        UiBinding.BindDraftText(target, model, nameof(model.Value), source => source.Value,
            setValue ?? ((source, value) => source.Value = value), policy);

    private static CompiledUiDescription EditorCard() => new(
    [
        new("element", id: "line", tag: "div", content: [CompiledContent.Child(1)]),
        new("textbox", id: "name", tag: "input")
    ]);

    private static IDisposable BindEditor(UiInstance view, TextModel model) =>
        BindText(view.GetControl<TextBox>("name"), model);

    private sealed class EditableLines : ObservableCollection<TextModel>
    {
        internal void Reset(params TextModel[] items)
        {
            Items.Clear();
            foreach (TextModel item in items)
                Items.Add(item);
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }
    }

    [Test]
    public void A_repeated_view_with_the_same_root_id_does_not_replace_a_partial()
    {
        using var form = new UiInstance();
        var partial = new UiInstance { Id = "line" };
        var panel = new UiElement();
        form.AddChild(partial);
        form.AddChild(panel);
        var capture = GeneratedBindingCapture.CapturePartial(form, "line", "Expected one line partial.", out var target);

        var lines = new EditableLines { new TextModel("first") };
        using var repeat = UiBinding.BindRepeated(panel, lines, EditorCard(), BindEditor);
        Assert.That(form.FindAll<UiInstance>("line"), Has.Count.EqualTo(2));
        Assert.That(capture.IsCurrent(form, target), Is.True);

        form.RemoveChild(partial);
        Assert.That(capture.IsCurrent(form, target), Is.False);
        Assert.Throws<InvalidOperationException>(() =>
            GeneratedBindingCapture.CapturePartial(form, "line", "Missing line partial.", out _));
        partial.Dispose();
    }

    [Test]
    public void Repeated_editors_follow_occurrences_through_move_reset_and_replacement()
    {
        using var panel = new UiElement();
        var first = new TextModel("same");
        var second = new TextModel("same");
        var lines = new EditableLines { first, second, first };
        using var repeat = UiBinding.BindRepeated(panel, lines, EditorCard(), BindEditor);
        var left = (UiInstance)panel.Children[0];
        var middle = (UiInstance)panel.Children[1];
        var right = (UiInstance)panel.Children[2];
        middle.GetControl<TextBox>("name").Text = "changed";
        Assert.That(first.Value, Is.EqualTo("same"));
        Assert.That(second.Value, Is.EqualTo("changed"));

        lines.Move(2, 0);
        Assert.That(panel.Children, Is.EqualTo(new[] { right, left, middle }));
        lines.Reset(second, first, first);
        Assert.That(panel.Children, Is.EqualTo(new[] { middle, right, left }));

        lines.Insert(1, first);
        var added = (UiInstance)panel.Children[1];
        Assert.That(panel.Children, Is.EqualTo(new[] { middle, added, right, left }));
        lines.RemoveAt(2);
        Assert.That(right.IsDisposed, Is.True);
        Assert.That(left.IsDisposed, Is.False);
        lines[0] = new TextModel("changed");
        Assert.That(middle.IsDisposed, Is.True);
        Assert.That(second.ListenerCount, Is.Zero);
        Assert.That(RunOnWorker(repeat.Dispose), Is.TypeOf<InvalidOperationException>());

        repeat.Dispose();
        Assert.That(panel.Children, Is.Empty);
        Assert.That(first.ListenerCount, Is.Zero);
        Assert.That(first.DisposeCount, Is.Zero);
        lines.Add(first);
        Assert.That(panel.Children, Is.Empty);
    }

    [Test]
    public void Failed_repeated_additions_keep_working_editors_and_allow_recovery()
    {
        using var panel = new UiElement();
        var current = new TextModel("kept");
        var failing = new TextModel("retry") { ReadFailure = new InvalidOperationException("bad field") };
        var lines = new EditableLines { current };
        using var repeat = UiBinding.BindRepeated(panel, lines, EditorCard(), BindEditor);
        var original = (UiInstance)panel.Children.Single();
        var extra = new TextModel("extra");
        Assert.Throws<InvalidOperationException>(() => lines.Reset(extra, current, failing));
        Assert.That(extra.ListenerCount, Is.Zero);
        Assert.That(failing.ListenerCount, Is.Zero);
        Assert.That(panel.Children.Single(), Is.SameAs(original));

        Assert.That(repeat.TryCommitEdits(out var error), Is.False);
        Assert.That(error!.Control, Is.SameAs(panel));
        failing.ReadFailure = null;
        lines.Add(current);
        Assert.That(repeat.TryCommitEdits(out _), Is.True);
        Assert.That(panel.Children, Has.Count.EqualTo(4));
        Assert.That(panel.Children[1], Is.SameAs(original));
        failing.Value = "ok";
        Assert.That(((UiInstance)panel.Children[2]).GetControl<TextBox>("name").Text, Is.EqualTo("ok"));

        panel.Dispose();
        Assert.That(current.ListenerCount, Is.Zero);
        Assert.That(failing.ListenerCount, Is.Zero);
        lines.Clear();
    }

    [Test]
    public void Repeated_items_refresh_from_current_membership_after_a_removal_callback()
    {
        using var panel = new UiElement();
        var shared = new TextModel("same");
        var lines = new EditableLines { new("one"), shared, shared };
        using var repeat = UiBinding.BindRepeated(panel, lines, EditorCard(), BindEditor);
        var last = panel.Children[2];
        using var callback = panel.Children[0].RegisterBeforeDisposeCallback(() => lines.RemoveAt(0));
        lines.RemoveAt(0);
        Assert.That(panel.Children.Single(), Is.SameAs(last));

        using var other = new UiElement();
        panel.RemoveChild(last);
        other.AddChild(last);
        Assert.That(repeat.TryCommitEdits(out _), Is.False);
        lines.Add(new TextModel("next"));
        Assert.That(panel.Children, Has.Count.EqualTo(2));
        Assert.That(shared.ListenerCount, Is.EqualTo(1));
        repeat.Dispose();
        Assert.That(last.IsDisposed, Is.False);
        Assert.That(shared.ListenerCount, Is.Zero);
    }

    [Test]
    public void Repeating_requires_an_empty_unreserved_panel_and_a_notifying_list()
    {
        using var panel = new UiElement();
        var lines = new EditableLines();
        var card = EditorCard();
        Assert.Throws<ArgumentException>(() => UiBinding.BindRepeated(panel, new List<TextModel>(), card, BindEditor));
        using var first = UiBinding.BindRepeated(panel, lines, card, BindEditor);
        Assert.Throws<InvalidOperationException>(() => UiBinding.BindRepeated(panel, lines, card, BindEditor));
        first.Dispose();

        var heading = new Label { Text = "Existing" };
        panel.AddChild(heading);
        Assert.Throws<InvalidOperationException>(() => UiBinding.BindRepeated(panel, lines, card, BindEditor));
        Assert.That(panel.Children.Single(), Is.SameAs(heading));
    }

    private static CompiledUiTemplate CreateContactTemplate() => CompiledUiLoader.LoadTemplate(new CompiledUiDescription(
    [
        new("element", tag: "div", content: [CompiledContent.Child(1), CompiledContent.Child(2), CompiledContent.Child(3)]),
        new("label", id: "name-short", tag: "label", properties: [new("text-field", CompiledValue.From("Name"))]),
        new("label", id: "name-heading", tag: "label", properties: [new("text-field", CompiledValue.From("Name"))]),
        new("label", id: "email", tag: "label", properties: [new("text-field", CompiledValue.From("Email"))])
    ]));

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

    private sealed class TextModel(string value) : INotifyPropertyChanged, IDisposable
    {
        private string _value = value;
        private PropertyChangedEventHandler? _propertyChanged;
        public int SetCount { get; private set; }
        public int ReadCount { get; private set; }
        public int ListenerCount { get; private set; }
        public int DisposeCount { get; private set; }
        public Exception? ReadFailure { get; set; }
        public event PropertyChangedEventHandler? PropertyChanged
        {
            add
            {
                _propertyChanged += value;
                ListenerCount++;
            }
            remove
            {
                _propertyChanged -= value;
                ListenerCount--;
            }
        }
        public string Value
        {
            get { ReadCount++; if (ReadFailure is { } error) throw error; return _value; }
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
        public void Dispose() => DisposeCount++;
    }

    private sealed class TemplateContactModel(string name, string email) : INotifyPropertyChanged
    {
        private string _name = name;
        private string _email = email;
        private PropertyChangedEventHandler? _propertyChanged;

        public int ListenerCount { get; private set; }

        public event PropertyChangedEventHandler? PropertyChanged
        {
            add { _propertyChanged += value; ListenerCount++; }
            remove { _propertyChanged -= value; ListenerCount--; }
        }

        public string Name
        {
            get => _name;
            set
            {
                _name = value;
                _propertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
            }
        }

        public void SetNameWithoutNotification(string value) => _name = value;

        public void Raise(string? propertyName) => _propertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

        public string Email
        {
            get => _email;
            set
            {
                _email = value;
                _propertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Email)));
            }
        }
    }

    private sealed record EqualContactModel(string Name, string Email) : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
    }

    private sealed class SelectedContactModel<TItem>(TItem? selected) : INotifyPropertyChanged
        where TItem : class
    {
        private PropertyChangedEventHandler? _propertyChanged;
        private TItem? _selected = selected;

        public event PropertyChangedEventHandler? PropertyChanged
        {
            add => _propertyChanged += value;
            remove => _propertyChanged -= value;
        }

        public TItem? Selected
        {
            get => _selected;
            set
            {
                if (ReferenceEquals(_selected, value)) return;
                _selected = value;
                _propertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Selected)));
            }
        }
    }

    private sealed class DropDownCustomer(string id, string name) : INotifyPropertyChanged
    {
        private string _name = name;
        public string Id { get; } = id;
        public string Name
        {
            get => _name;
            set
            {
                if (string.Equals(_name, value, StringComparison.Ordinal)) return;
                _name = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
            }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private sealed record PlainDropDownCustomer(string Id, string Name);

    private sealed class DropDownCustomerSelection(DropDownCustomer? selected) : INotifyPropertyChanged
    {
        private DropDownCustomer? _selected = selected;
        public int SetCount { get; private set; }
        public bool RefuseChanges { get; set; }
        public DropDownCustomer? Selected
        {
            get => _selected;
            set
            {
                if (RefuseChanges) return;
                if (ReferenceEquals(_selected, value)) return;
                _selected = value;
                SetCount++;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Selected)));
            }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private sealed class DropDownCustomerId(string selected) : INotifyPropertyChanged
    {
        private string? _selected = selected;
        public string? Selected
        {
            get => _selected;
            set
            {
                if (string.Equals(_selected, value, StringComparison.Ordinal)) return;
                _selected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Selected)));
            }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private sealed class DropDownCustomersModel(ObservableCollection<DropDownCustomer> customers, string? selectedId)
        : INotifyPropertyChanged
    {
        private ObservableCollection<DropDownCustomer> _customers = customers;
        private string? _selectedId = selectedId;
        public ObservableCollection<DropDownCustomer>? OldCollection { get; private set; }
        public ObservableCollection<DropDownCustomer> Customers
        {
            get => _customers;
            set
            {
                OldCollection = _customers;
                _customers = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Customers)));
            }
        }
        public string? SelectedId
        {
            get => _selectedId;
            set
            {
                if (string.Equals(_selectedId, value, StringComparison.Ordinal)) return;
                _selectedId = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedId)));
            }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private sealed class ReentrantFailingNotification(TextBox target, Exception setupError, Exception cleanupError)
        : INotifyPropertyChanged
    {
        private PropertyChangedEventHandler? _changed;
        public string Value { get; set; } = "value";
        public event PropertyChangedEventHandler? PropertyChanged
        {
            add { _changed += value; target.Dispose(); throw setupError; }
            remove { _changed -= value; throw cleanupError; }
        }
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
            element => element.First, (element, value) => element.First = value, element => element.FirstRevisionFailure is { } error ? throw error : element._firstRevision,
            (element, changed) => { EventHandler handler = (_, _) => changed(); element.FirstChanged += handler; return () => element.FirstChanged -= handler; });
        public static UiBindingProperty<DualPropertyElement, int> SecondProperty { get; } = new("Second",
            element => element.Second, (element, value) => element.Second = value, element => element._secondRevision,
            (element, changed) => { EventHandler handler = (_, _) => changed(); element.SecondChanged += handler; return () => element.SecondChanged -= handler; });
        public event EventHandler? FirstChanged;
        public event EventHandler? SecondChanged;
        public Exception? FirstRevisionFailure { get; set; }
        public int First { get => _first; set { if (_first == value) return; _first = value; _firstRevision++; FirstChanged?.Invoke(this, EventArgs.Empty); } }
        public int Second { get => _second; set { if (_second == value) return; _second = value; _secondRevision++; SecondChanged?.Invoke(this, EventArgs.Empty); } }
    }

    private sealed class EventOnlyElement(int maximum) : Gubb.Ui.UiElement
    {
        private int _value;

        public static UiBindingProperty<EventOnlyElement, int> ValueProperty { get; } = new(nameof(Value),
            target => target.Value,
            (target, value) => target.Value = value,
            (target, changed) =>
            {
                target.ValueChanged += changed;
                return () => target.ValueChanged -= changed;
            });

        public event Action? ValueChanged;
        public int Value
        {
            get => _value;
            set
            {
                int clamped = Math.Min(value, maximum);
                if (_value == clamped) return;
                _value = clamped;
                ValueChanged?.Invoke();
            }
        }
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

    private sealed class AddCallbackCollection<T>(List<T> items, Action onAdd)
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

        public void Add(T item)
        {
            items.Add(item);
            _collectionChanged?.Invoke(this,
                new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, item, items.Count - 1));
        }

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

[NotifyChanges]
internal sealed partial class ToteBasket
{
    internal ObservableCollection<BasketLine> Lines { get; } = [];

    [DependsOnItems(nameof(Lines), nameof(BasketLine.Amount))]
    internal decimal Total => Lines.Sum(line => line.Amount);
}

[NotifyChanges]
internal sealed partial class BasketLine(decimal unitPrice)
{
    private decimal UnitPrice { get; } = unitPrice;

    [Notify]
    public partial int Quantity { get; set; } = 1;

    [DependsOn(nameof(Quantity))]
    internal decimal Amount => decimal.Round(Quantity * UnitPrice * (Quantity >= 5 ? 0.9m : 1m), 2);
}

internal sealed class BasketTotalDisplay : UiElement
{
    internal List<decimal> Writes { get; } = [];

    internal void Record(decimal total) => Writes.Add(total);
}
