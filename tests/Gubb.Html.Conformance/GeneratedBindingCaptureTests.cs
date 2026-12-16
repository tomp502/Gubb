using Gubb.Controls;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Html.Conformance;

[TestFixture]
public sealed class GeneratedBindingCaptureTests
{
    [Test]
    public void Prepared_capture_requires_current_membership_and_accepts_the_same_object_when_restored()
    {
        var form = new UiInstance { Id = "form" };
        var target = new Label { Id = "caption" };
        form.AddChild(target);

        GeneratedBindingCapture capture = GeneratedBindingCapture.Capture(form, target, "caption");
        Assert.That(capture.IsCurrent(form, target), Is.True);

        Assert.That(form.RemoveChild(target), Is.True);
        Assert.That(capture.IsCurrent(form, target), Is.False);
        form.AddChild(target);

        Assert.That(capture.IsCurrent(form, target), Is.True);
    }

    [Test]
    public void Prepared_capture_rejects_replacement_with_same_authored_id()
    {
        var form = new UiInstance { Id = "form" };
        var captured = new Label { Id = "caption" };
        form.AddChild(captured);
        GeneratedBindingCapture capture = GeneratedBindingCapture.Capture(form, captured, "caption");

        form.RemoveChild(captured);
        var replacement = new Label { Id = "caption" };
        form.AddChild(replacement);

        Assert.That(capture.IsCurrent(form, captured), Is.False);
        Assert.That(capture.IsCurrent(form, replacement), Is.False);
    }

    [Test]
    public void Prepared_capture_ignores_unrelated_sibling_addition()
    {
        var form = new UiInstance { Id = "form" };
        var target = new Label { Id = "caption" };
        form.AddChild(target);
        GeneratedBindingCapture capture = GeneratedBindingCapture.Capture(form, target, "caption");

        form.AddChild(new Label { Id = "other" });

        Assert.That(capture.IsCurrent(form, target), Is.True);
    }
}
