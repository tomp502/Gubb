using Gubb.Styling;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class TransformStyleTests
{
    [Test]
    public void Translate_components_resolve_each_percentage_against_its_border_box_axis()
    {
        TransformList transform = TransformList.ParseCss("translate(25%, -4px) scale(-2, 0)");

        Assert.That(transform.Resolve(200, 100), Is.EqualTo((-2d, 0d, 50d, -4d)));
    }

    [Test]
    public void Transform_composition_keeps_css_function_order()
    {
        TransformList scaleThenTranslate = TransformList.ParseCss("scale(2) translateX(10px)");
        TransformList translateThenScale = TransformList.ParseCss("translateX(10px) scale(2)");

        Assert.That(scaleThenTranslate.Resolve(100, 40), Is.EqualTo((2d, 2d, 20d, 0d)));
        Assert.That(translateThenScale.Resolve(100, 40), Is.EqualTo((2d, 2d, 10d, 0d)));
    }

    [Test]
    public void Transform_none_is_initial_and_explicit_identity_remains_a_value()
    {
        Assert.That(StyleProperties.Transform.InitialValue.IsNone, Is.True);
        Assert.That(TransformList.ParseCss("scale(1, 1)").IsNone, Is.False);
        Assert.That(TransformList.ParseCss("scale(1, 1)"), Is.Not.EqualTo(TransformList.None));
        Assert.That(TransformOperation.Scale(2), Is.EqualTo(TransformOperation.Scale(2, 2)));
    }

    [Test]
    public void None_pads_matching_transform_functions_and_keeps_css_order()
    {
        TransformList to = TransformList.ParseCss("scale(2) translateX(10px)");
        TransformList halfway = TransformList.Interpolate(TransformList.None, to, 0.5);

        Assert.That(halfway.Resolve(100, 40), Is.EqualTo((1.5d, 1.5d, 7.5d, 0d)));
    }

    [Test]
    public void Translation_interpolation_preserves_pixel_and_percentage_components_when_retargeted()
    {
        TransformList pixels = TransformList.ParseCss("translateX(20px)");
        TransformList percentage = TransformList.ParseCss("translateX(50%)");
        TransformList halfway = TransformList.Interpolate(pixels, percentage, 0.5);
        TransformList reversed = TransformList.Interpolate(halfway, pixels, 0.5);

        Assert.That(halfway.Resolve(200, 100).TranslateX, Is.EqualTo(60d));
        Assert.That(reversed.Resolve(200, 100).TranslateX, Is.EqualTo(40d));
    }

    [Test]
    public void Scale_interpolation_crosses_zero_without_clamping_signed_values()
    {
        TransformList from = TransformList.ParseCss("scaleX(-1)");
        TransformList to = TransformList.ParseCss("scaleX(1)");

        Assert.That(TransformList.Interpolate(from, to, 0.5).Resolve(100, 40).ScaleX, Is.Zero);
    }

    [Test]
    public void Mismatched_transform_suffixes_interpolate_as_axis_aligned_mappings()
    {
        TransformList from = TransformList.ParseCss("scaleX(2) scaleY(3)");
        TransformList to = TransformList.ParseCss("scaleX(2) translateX(10px)");
        TransformList halfway = TransformList.Interpolate(from, to, 0.5);

        Assert.That(halfway.Resolve(100, 40), Is.EqualTo((2d, 2d, 10d, 0d)));
    }
}
