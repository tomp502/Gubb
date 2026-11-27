using Gubb.Controls;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Html.Conformance;

[TestFixture]
public sealed class GeneratedBindingCaptureTests
{
    [Test]
    public void Prepared_capture_rejects_same_object_remove_and_reinsert()
    {
        var form = new UiInstance { Id = "form" };
        var target = new Label { Id = "caption" };
        form.Add(target);

        GeneratedBindingCapture capture = GeneratedBindingCapture.Capture(form, target, "caption");
        Assert.That(capture.IsCurrent(form, target), Is.True);

        Assert.That(form.Remove(target), Is.True);
        form.Add(target);

        Assert.That(capture.IsCurrent(form, target), Is.False);
    }

    [Test]
    public void Prepared_capture_rejects_replacement_with_same_authored_id()
    {
        var form = new UiInstance { Id = "form" };
        var captured = new Label { Id = "caption" };
        form.Add(captured);
        GeneratedBindingCapture capture = GeneratedBindingCapture.Capture(form, captured, "caption");

        form.Remove(captured);
        var replacement = new Label { Id = "caption" };
        form.Add(replacement);

        Assert.That(capture.IsCurrent(form, captured), Is.False);
        Assert.That(capture.IsCurrent(form, replacement), Is.False);
    }

    [Test]
    public void Prepared_capture_ignores_unrelated_sibling_addition()
    {
        var form = new UiInstance { Id = "form" };
        var target = new Label { Id = "caption" };
        form.Add(target);
        GeneratedBindingCapture capture = GeneratedBindingCapture.Capture(form, target, "caption");

        form.Add(new Label { Id = "other" });

        Assert.That(capture.IsCurrent(form, target), Is.True);
    }
}
