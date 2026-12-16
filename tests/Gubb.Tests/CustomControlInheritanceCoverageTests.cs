using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class CustomControlInheritanceCoverageTests
{
    [Test]
    public void Derived_button_hook_controls_public_notification_order_without_suppressing_press_retirement()
    {
        var order = new List<string>();
        var button = new OrderedButton(order);
        button.Click += (_, _) => order.Add("event");

        button.Press();
        button.Release(activate: true);

        Assert.That(order, Is.EqualTo(["before", "event", "after"]));
        Assert.That(button.IsPressed, Is.False);

        var omitted = new OmittingButton();
        int notifications = 0;
        omitted.Click += (_, _) => notifications++;
        omitted.Press();
        omitted.Release(activate: true);
        Assert.That(omitted.HookCalls, Is.EqualTo(1));
        Assert.That(notifications, Is.Zero);
        Assert.That(omitted.IsPressed, Is.False);

        var error = new InvalidOperationException("derived click failed");
        var throwing = new ThrowingButton(error);
        throwing.Press();
        Exception actual = Assert.Catch(() => throwing.Release(activate: true))!;
        Assert.That(actual, Is.SameAs(error));
        Assert.That(throwing.IsPressed, Is.False,
            "The committed press is retired before the replaceable notification throws.");
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Mandatory_button_resources_release_when_dispose_override_omits_or_throws(bool throwFromDispose)
    {
        var button = new NoBaseDisposeButton(throwFromDispose);
        int applicationCalls = 0, ownerCalls = 0;
        button.Click += (_, _) => applicationCalls++;
        button.OwnerClick += (_, _) => ownerCalls++;
        button.Press();
        button.Release(activate: false);

        if (throwFromDispose)
            Assert.That(() => button.Dispose(), Throws.TypeOf<InvalidOperationException>()
                .With.Message.EqualTo("application cleanup failed"));
        else
            Assert.DoesNotThrow(button.Dispose);

        Assert.That(button.IsDisposed, Is.True);
        Assert.That(button.DisposeHookCalls, Is.EqualTo(1));
        Assert.That(() => button.DispatchClick(), Throws.Nothing);
        Assert.That(applicationCalls, Is.Zero);
        Assert.That(ownerCalls, Is.Zero,
            "Button owner callbacks are cleared by mandatory resource release even when application cleanup omits base.");
    }

    [Test]
    public void Derived_button_capture_uses_its_pressed_state_and_keeps_stock_content_after_base_marker()
    {
        using var root = new UiRoot();
        var button = new DrawingButton("Apply");
        button.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        root.AddChild(button);
        using var coordinator = new ControlCoordinator(root, static () => { });
        coordinator.Update(new LogicalBounds(0, 0, 120, 40));

        button.Press();
        using ControlFrame frame = coordinator.Capture();

        Assert.That(button.LastInput, Is.Not.Null);
        Assert.That(button.LastInput!.IsPressed, Is.True);
        ControlDrawing[] parts = frame.DrawOrder.Where(control => ReferenceEquals(control.Origin, button))
            .Select(control => control.Drawing).Where(drawing => drawing is not null).Cast<ControlDrawing>().ToArray();
        Assert.That(parts.Select(drawing => drawing.GetType()),
            Is.EqualTo([typeof(CustomControlDrawing), typeof(ButtonDrawing), typeof(CustomControlDrawing)]),
            "The frozen frame keeps custom commands around the ordinary Button drawing.");
        CustomControlDrawing[] customDrawings = parts.OfType<CustomControlDrawing>().ToArray();
        Assert.That(customDrawings.SelectMany(drawing => drawing.Commands)
            .OfType<CustomFillRectangle>().Select(fill => fill.Colour),
            Is.EqualTo([new RgbaColor(9, 8, 7, 255), new RgbaColor(6, 5, 4, 255)]));

        button.Release(activate: false);
        button.Caption = "Released";
        using ControlFrame releasedFrame = coordinator.Capture();
        ButtonDrawing releasedDrawing = (ButtonDrawing)releasedFrame.DrawOrder
            .Single(control => ReferenceEquals(control.Origin, button) && control.Drawing is ButtonDrawing).Drawing!;
        Assert.That(releasedDrawing.Caption, Is.EqualTo("Released"),
            "A later frame captures the updated stock caption.");
        Assert.That(((ButtonDrawing)parts[1]).Caption, Is.EqualTo("Apply"),
            "The retained captured frame keeps its original stock caption after the live button changes.");
    }

    [Test]
    public void Composite_capture_uses_current_owner_state_while_css_and_child_layout_remain_active()
    {
        using var root = new UiRoot();
        var composite = new DrawingComposite();
        composite.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        composite.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        composite.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(60));
        composite.LocalStyle.Set(LayoutProperties.PaddingLeft, 8d);
        composite.LocalStyle.Set(StyleProperties.BackgroundColor, new RgbaColor(12, 34, 56, 255));
        var child = new Button("Child");
        child.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        child.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(20));
        composite.AddChild(child);
        root.AddChild(composite);
        using var coordinator = new ControlCoordinator(root, static () => { });
        coordinator.Update(new LogicalBounds(0, 0, 140, 80));

        composite.SetInteractionState(active: true, focused: true);
        composite.IsEnabled = false;
        using ControlFrame frame = coordinator.Capture();

        Assert.That(composite.LastInput, Is.Not.Null);
        Assert.That(composite.LastInput!.IsPressed, Is.True);
        Assert.That(composite.LastInput.IsFocused, Is.True);
        Assert.That(composite.LastInput.IsEnabled, Is.False);
        Assert.That(root.TryGetLayoutBounds(child, out LayoutBox childBox), Is.True);
        Assert.That(childBox.BorderBox.Height, Is.EqualTo(20));
        Assert.That(frame.DrawOrder.Any(item => item.Decoration?.Background ==
            new RgbaColor(12, 34, 56, 255)), Is.True,
            "The composite's CSS background is captured separately from its replaceable content drawing.");
    }

    [Test]
    public void Omitting_base_content_keeps_composite_css_and_child_capture()
    {
        using var root = new UiRoot();
        var composite = new DrawingCompositeWithoutBase();
        composite.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        composite.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        composite.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(60));
        composite.LocalStyle.Set(StyleProperties.BackgroundColor, new RgbaColor(32, 48, 64, 255));
        var child = new Button("Child");
        child.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        child.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(20));
        composite.AddChild(child);
        root.AddChild(composite);
        using var coordinator = new ControlCoordinator(root, static () => { });
        coordinator.Update(new LogicalBounds(0, 0, 140, 80));

        using ControlFrame frame = coordinator.Capture();

        Assert.That(frame.DrawOrder.Any(item => ReferenceEquals(item.Origin, composite) &&
            item.Drawing is CustomControlDrawing), Is.True,
            "The custom command is an actual paint entry in DrawOrder; Controls retains the logical origin record.");
        Assert.That(frame.Controls.Any(control => ReferenceEquals(control.Origin, child)), Is.True,
            "Replacing a composite's content drawing does not replace layout and drawing of its children.");
        Assert.That(frame.DrawOrder.Any(item => item.Decoration?.Background == new RgbaColor(32, 48, 64, 255)), Is.True,
            "CSS box decoration remains captured when the override omits base content.");
    }

    [Test]
    public void Exact_override_detection_ignores_hidden_method_and_accepts_overload()
    {
        Assert.That(new HiddenDrawingElement().HasCustomContentDrawing, Is.False);
        Assert.That(new OverloadedDrawingElement().HasCustomContentDrawing, Is.True);
    }

    [Test]
    public void Intrinsic_override_replaces_nested_flex_measurement_without_parent_pre_rejection()
    {
        using var root = new UiRoot();
        var host = new UiElement();
        host.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        host.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(220));
        var wrapper = new UiElement();
        var measured = new IntrinsicFlexElement();
        measured.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        var flexChild = new UiElement();
        flexChild.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        measured.AddChild(flexChild);
        wrapper.AddChild(measured);
        host.AddChild(wrapper);
        root.AddChild(host);
        using var coordinator = new ControlCoordinator(root, static () => { });

        Assert.DoesNotThrow(() => coordinator.Update(new LogicalBounds(0, 0, 240, 100)));
        Assert.That(measured.MeasureCount, Is.GreaterThan(0));
        Assert.That(root.TryGetLayoutBounds(measured, out LayoutBox measuredBox), Is.True);
        Assert.That(measuredBox.BorderBox.Width, Is.GreaterThan(0));
    }

    [Test]
    public void Intrinsic_override_calling_base_retains_stock_nested_flex_rejection()
    {
        using var root = new UiRoot();
        var host = new UiElement();
        host.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        host.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(220));
        var baseMeasured = new BaseIntrinsicFlexElement();
        baseMeasured.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var flexChild = new UiElement();
        flexChild.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        baseMeasured.AddChild(flexChild);
        host.AddChild(baseMeasured);
        root.AddChild(host);
        using var coordinator = new ControlCoordinator(root, static () => { });

        Assert.Throws<FlexRowLayoutException>(() => coordinator.Update(new LogicalBounds(0, 0, 240, 100)));
        Assert.That(baseMeasured.MeasureCount, Is.GreaterThan(0));
    }

    private sealed class DrawingButton(string caption) : Button(caption)
    {
        internal CustomControlPaintInput? LastInput { get; private set; }

        protected override void BuildContentDrawing(CustomControlPaintInput input, CustomDrawingBuilder drawing)
        {
            LastInput = input;
            drawing.FillRectangle(new LogicalBounds(1, 2, 3, 4), new RgbColor(9, 8, 7));
            base.BuildContentDrawing(input, drawing);
            drawing.FillRectangle(new LogicalBounds(5, 6, 7, 8), new RgbColor(6, 5, 4));
        }
    }

    private sealed class OrderedButton(List<string> order) : Button("Ordered")
    {
        protected override void OnClick(EventArgs args)
        {
            order.Add("before");
            base.OnClick(args);
            order.Add("after");
        }
    }

    private sealed class OmittingButton : Button
    {
        internal int HookCalls { get; private set; }

        protected override void OnClick(EventArgs args) => HookCalls++;
    }

    private sealed class ThrowingButton(Exception failure) : Button("Throw")
    {
        protected override void OnClick(EventArgs args) => throw failure;
    }

    private sealed class NoBaseDisposeButton(bool throwFromDispose) : Button("Dispose")
    {
        internal int DisposeHookCalls { get; private set; }

        protected override void DisposeCore()
        {
            DisposeHookCalls++;
            if (throwFromDispose) throw new InvalidOperationException("application cleanup failed");
        }
    }

    private sealed class DrawingCompositeWithoutBase : UiElement
    {
        protected override void BuildContentDrawing(CustomControlPaintInput input, CustomDrawingBuilder drawing) =>
            drawing.FillRectangle(new LogicalBounds(0, 0, 2, 2), new RgbColor(3, 4, 5));
    }

    private sealed class DrawingComposite : UiElement
    {
        internal CustomControlPaintInput? LastInput { get; private set; }

        protected override void BuildContentDrawing(CustomControlPaintInput input, CustomDrawingBuilder drawing)
        {
            LastInput = input;
            drawing.FillRectangle(new LogicalBounds(0, 0, 2, 2), new RgbColor(1, 2, 3));
            base.BuildContentDrawing(input, drawing);
        }
    }

    private class HiddenDrawingElement : UiElement
    {
        protected new void BuildContentDrawing(CustomControlPaintInput input, CustomDrawingBuilder drawing) { }
    }

    private class OverloadedDrawingElement : UiElement
    {
        protected override void BuildContentDrawing(CustomControlPaintInput input, CustomDrawingBuilder drawing) =>
            base.BuildContentDrawing(input, drawing);

        protected void BuildContentDrawing(CustomControlPaintInput input, CustomDrawingBuilder drawing, int overload) { }
    }

    private sealed class IntrinsicFlexElement : UiElement
    {
        internal int MeasureCount { get; private set; }

        protected override CustomContentMeasurement MeasureIntrinsicContent(CustomControlMeasureInput input)
        {
            MeasureCount++;
            return new CustomContentMeasurement(24, 80, 16);
        }
    }

    private sealed class BaseIntrinsicFlexElement : UiElement
    {
        internal int MeasureCount { get; private set; }

        protected override CustomContentMeasurement MeasureIntrinsicContent(CustomControlMeasureInput input)
        {
            MeasureCount++;
            return input.BaseMeasurement;
        }
    }
}
