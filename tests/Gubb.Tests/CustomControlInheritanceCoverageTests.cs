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
    public void Extension_style_capture_uses_opaque_black_when_no_effective_colour_is_set()
    {
        var element = new UiElement();

        Assert.That(element.CaptureExtensionStyles().Color, Is.EqualTo(new RgbaColor(0, 0, 0, 255)));
    }

    [Test]
    public void Extension_style_capture_reports_uniform_and_individual_corner_radii_from_effective_values()
    {
        var element = new UiElement();
        CustomControlStyleSnapshot missing = element.CaptureExtensionStyles();
        Assert.That(missing.HasUniformBorderRadius, Is.False);
        Assert.That(missing.BorderRadius, Is.Zero);

        element.LocalStyle.Set(StyleProperties.BorderRadius, 0d);
        CustomControlStyleSnapshot explicitZeroStyles = element.CaptureExtensionStyles();
        Assert.That(explicitZeroStyles.HasUniformBorderRadius, Is.True);
        Assert.That(explicitZeroStyles.BorderRadius, Is.Zero);

        element.LocalStyle.Set(StyleProperties.BorderTopLeftRadius, 3d);
        element.LocalStyle.Set(StyleProperties.BorderTopRightRadius, 4d);
        element.LocalStyle.Set(StyleProperties.BorderBottomRightRadius, 7d);
        CustomControlStyleSnapshot mixedStyles = element.CaptureExtensionStyles();
        Assert.That(mixedStyles.HasUniformBorderRadius, Is.False);
        Assert.That(mixedStyles.BorderRadius, Is.Zero);
        Assert.That((mixedStyles.BorderTopLeftRadius, mixedStyles.BorderTopRightRadius,
            mixedStyles.BorderBottomRightRadius, mixedStyles.BorderBottomLeftRadius),
            Is.EqualTo((3d, 4d, 7d, 0d)));

        Assert.That((explicitZeroStyles.BorderTopLeftRadius, explicitZeroStyles.BorderTopRightRadius,
            explicitZeroStyles.BorderBottomRightRadius, explicitZeroStyles.BorderBottomLeftRadius),
            Is.EqualTo((0d, 0d, 0d, 0d)), "A later capture must leave the earlier snapshot intact.");
    }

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
        Assert.That(customDrawings.SelectMany(drawing => drawing.Commands.ToArray())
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
    public void Manually_placed_custom_control_draws_and_activates_in_its_padded_content_box()
    {
        var custom = new PositionedCustomControl();
        custom.LocalStyle.Set(LayoutProperties.PaddingLeft, 10d);
        custom.LocalStyle.Set(LayoutProperties.PaddingTop, 6d);
        custom.LocalStyle.Set(LayoutProperties.PaddingRight, 4d);
        custom.LocalStyle.Set(LayoutProperties.PaddingBottom, 2d);
        var placement = new LogicalBounds(100, 50, 120, 60);
        using var coordinator = new ControlCoordinator(
            [new ControlPlacement(custom, placement, new LogicalBounds(108, 54, 24, 18))], null, static () => { });

        coordinator.PointerMoved(113, 60);
        using ControlFrame frame = coordinator.Capture();
        Assert.That(custom.LastInput, Is.Not.Null);
        Assert.That(custom.LastInput!.ContentBounds, Is.EqualTo(new LogicalBounds(0, 0, 106, 52)));
        Assert.That(custom.LastInput.IsHovered, Is.True);
        Assert.That(custom.LastInput.PaddingBounds, Is.EqualTo(new LogicalBounds(-10, -6, 120, 60)));
        Assert.That((custom.LastInput.Styles.PaddingLeft, custom.LastInput.Styles.PaddingRight,
            custom.LastInput.Styles.PaddingTop, custom.LastInput.Styles.PaddingBottom),
            Is.EqualTo((10d, 4d, 6d, 2d)));
        Assert.That(frame.DrawOrder.Single(item => ReferenceEquals(item.Origin, custom)).Bounds, Is.EqualTo(placement),
            "Drawing keeps the outer placement as its clip and box.");

        var context = new ControlDrawingReplayTests.RecordingContext();
        frame.Draw(context, new LogicalBounds(0, 0, 300, 200));
        Assert.That(context.ScopedFills.Single().Bounds, Is.EqualTo(new LogicalBounds(10, 6, 8, 8)));
        Assert.That(context.ScopedFills.Single().ScopeBounds, Is.EqualTo(placement));
        Assert.That(placement.X + context.ScopedFills.Single().Bounds.X, Is.EqualTo(110));
        Assert.That(placement.Y + context.ScopedFills.Single().Bounds.Y, Is.EqualTo(56));

        UiPointerWheelEventArgs? wheel = null;
        custom.PointerWheel += (_, args) => wheel = args;
        coordinator.PointerWheelDistance(113, 60, horizontalDistance: 5, verticalDistance: -7, shift: true);
        Assert.That(wheel, Is.Not.Null);
        Assert.That((wheel!.X, wheel.Y, wheel.HorizontalDelta, wheel.VerticalDelta, wheel.Unit, wheel.Shift),
            Is.EqualTo((3d, 4d, 5d, -7d, PointerWheelDeltaUnit.LogicalPixels, true)));

        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.PointerPressed(113, 60), Is.True);
        coordinator.PointerReleased(113, 60);
        Assert.That(custom.ActivatedPosition, Is.EqualTo(new CustomControlPointerPosition(3, 4, 106, 52)));

        custom.LocalStyle.Set(LayoutProperties.PaddingLeft, 12d);
        custom.LocalStyle.Set(LayoutProperties.PaddingTop, 8d);
        var movedPlacement = new LogicalBounds(200, 70, 100, 50);
        coordinator.Update(new LogicalBounds(0, 0, 400, 300),
            _ => [new ControlPlacement(custom, movedPlacement)]);
        Assert.That(coordinator.PointerPressed(215, 81), Is.True);
        coordinator.PointerReleased(215, 81);
        Assert.That(custom.ActivatedPosition, Is.EqualTo(new CustomControlPointerPosition(3, 3, 84, 40)),
            "A later placement and padding use their current content origin and size.");
    }

    [Test]
    public void Manual_custom_control_drag_keeps_its_content_origin_when_the_pointer_leaves_the_clip()
    {
        var custom = new PositionedCustomControl(handlesPointerDrag: true);
        custom.LocalStyle.Set(LayoutProperties.PaddingLeft, 10d);
        custom.LocalStyle.Set(LayoutProperties.PaddingTop, 6d);
        custom.LocalStyle.Set(LayoutProperties.PaddingRight, 4d);
        custom.LocalStyle.Set(LayoutProperties.PaddingBottom, 2d);
        using var coordinator = new ControlCoordinator(
            [new ControlPlacement(custom, new LogicalBounds(100, 50, 120, 60), new LogicalBounds(108, 54, 24, 18))],
            null, static () => { });

        Assert.That(coordinator.PointerPressed(113, 60), Is.True);
        Assert.That(custom.DragStart, Is.EqualTo(new CustomControlPointerPosition(3, 4, 106, 52)));
        coordinator.PointerMoved(240, 120);
        Assert.That(custom.DragMove, Is.EqualTo(new CustomControlPointerPosition(130, 64, 106, 52)));
        coordinator.PointerReleased(240, 120);
        Assert.That(custom.DragRelease, Is.EqualTo(new CustomControlPointerPosition(130, 64, 106, 52)));
    }

    [Test]
    public void Declined_manual_custom_drag_does_not_activate_or_release_and_the_next_drag_works()
    {
        var custom = new PositionedCustomControl(handlesPointerDrag: true) { AcceptPointerDrag = false };
        using var coordinator = new ControlCoordinator(
            [new ControlPlacement(custom, new LogicalBounds(100, 50, 120, 60))], null, static () => { });

        Assert.That(coordinator.PointerPressed(110, 60), Is.True);
        Assert.That(custom.DragStart, Is.EqualTo(new CustomControlPointerPosition(10, 10, 120, 60)));
        coordinator.PointerReleased(110, 60);
        Assert.Multiple(() =>
        {
            Assert.That(custom.ActivatedPosition, Is.Null);
            Assert.That(custom.DragRelease, Is.Null);
        });

        custom.AcceptPointerDrag = true;
        Assert.That(coordinator.PointerPressed(110, 60), Is.True);
        coordinator.PointerMoved(240, 120);
        coordinator.PointerReleased(240, 120);
        Assert.That(custom.DragRelease, Is.EqualTo(new CustomControlPointerPosition(140, 70, 120, 60)));
        Assert.That(custom.ActivatedPosition, Is.Null);
    }

    [Test]
    public void Custom_drawing_freezes_to_one_array_and_traverses_slices_in_order()
    {
        var builder = new CustomDrawingBuilder(Environment.CurrentManagedThreadId);
        builder.FillRectangle(new LogicalBounds(0, 0, 8, 8), new RgbaColor(9, 8, 7, 255));
        builder.FillRectangle(new LogicalBounds(2, 2, 4, 4), new RgbaColor(8, 7, 6, 255));
        builder.DrawBaseContent();
        builder.DrawBaseContent();
        builder.FillRectangle(new LogicalBounds(1, 1, 6, 6), new RgbaColor(6, 5, 4, 255));
        ReadOnlyMemory<CustomDrawingCommand> frozen = builder.Freeze();

        Assert.That(frozen.Length, Is.EqualTo(5));

        ReadOnlyMemory<CustomDrawingCommand> remaining = frozen;
        ReadOnlyMemory<CustomDrawingCommand>? firstRun = CustomContentDrawingCommands.TakeNext(ref remaining);
        Assert.That(firstRun!.Value.Equals(frozen[..2]), Is.True,
            "A run is a slice of the frozen command array.");
        Assert.That(((CustomFillRectangle)firstRun!.Value.Span[0]).Bounds, Is.EqualTo(new LogicalBounds(0, 0, 8, 8)));
        Assert.That(((CustomFillRectangle)firstRun.Value.Span[1]).Bounds, Is.EqualTo(new LogicalBounds(2, 2, 4, 4)));

        Assert.That(CustomContentDrawingCommands.TakeNext(ref remaining), Is.Null);
        Assert.That(CustomContentDrawingCommands.TakeNext(ref remaining), Is.Null);
        ReadOnlyMemory<CustomDrawingCommand>? secondRun = CustomContentDrawingCommands.TakeNext(ref remaining);
        Assert.That(secondRun!.Value.Equals(frozen[4..]), Is.True);
        Assert.That(((CustomFillRectangle)secondRun!.Value.Span[0]).Bounds, Is.EqualTo(new LogicalBounds(1, 1, 6, 6)));
        Assert.That(remaining.IsEmpty, Is.True);

        var emptyBuilder = new CustomDrawingBuilder(Environment.CurrentManagedThreadId);
        Assert.That(emptyBuilder.Freeze().IsEmpty, Is.True);

        var baseOnlyBuilder = new CustomDrawingBuilder(Environment.CurrentManagedThreadId);
        baseOnlyBuilder.DrawBaseContent();
        ReadOnlyMemory<CustomDrawingCommand> baseOnly = baseOnlyBuilder.Freeze();
        Assert.That(baseOnly.Length, Is.EqualTo(1));
        ReadOnlyMemory<CustomDrawingCommand> baseOnlyRemaining = baseOnly;
        Assert.That(CustomContentDrawingCommands.TakeNext(ref baseOnlyRemaining), Is.Null);
        Assert.That(baseOnlyRemaining.IsEmpty, Is.True);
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
        Assert.That(child.TryGetEffectiveStyle(LayoutProperties.Display, out EffectiveStyle<LayoutDisplay> display), Is.True);
        Assert.That(display.Value, Is.EqualTo(LayoutDisplay.Block));
        Assert.That(display.Source.Origin, Is.EqualTo(StyleOrigin.Framework));
        Assert.That(frame.DrawOrder.Any(item => item.Drawing is RectangleDrawing drawing &&
            drawing.Colour == new RgbaColor(12, 34, 56, 255)), Is.True,
            "The composite's CSS background is captured separately from its replaceable content drawing.");
    }

    [Test]
    public void Adjacent_base_markers_reuse_guides_and_stock_drawing_in_one_logical_control_record()
    {
        using var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var composite = new GuidedDrawingButton("Composite");
        composite.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        composite.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        composite.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(60));
        root.AddChild(composite);

        using var coordinator = new ControlCoordinator(root, static () => { });
        coordinator.Update(new LogicalBounds(0, 0, 140, 80));
        using ControlFrame frame = coordinator.Capture();

        CapturedControl[] logicalComposite = frame.Controls
            .Where(entry => ReferenceEquals(entry.Origin, composite)).ToArray();
        Assert.That(logicalComposite, Has.Length.EqualTo(1),
            "Repeated base markers keep one logical record for the composite.");
        Assert.That(logicalComposite[0].Drawing, Is.TypeOf<CustomControlDrawing>());
        Assert.That(composite.GuideCaptureCount, Is.EqualTo(1),
            "Adjacent base markers share the one completed-layout guide capture.");

        CapturedControl[] contentParts = frame.DrawOrder
            .Where(entry => ReferenceEquals(entry.Origin, composite) &&
                (entry.Drawing is CustomControlDrawing or ButtonDrawing ||
                 entry.Drawing is RectangleDrawing drawing && drawing.Colour == GuidedDrawingButton.GuideColour))
            .ToArray();
        Assert.That(contentParts.Select(entry => entry.Drawing?.GetType()), Is.EqualTo(new[]
        {
            typeof(CustomControlDrawing), typeof(RectangleDrawing), typeof(ButtonDrawing),
            typeof(RectangleDrawing), typeof(ButtonDrawing), typeof(CustomControlDrawing)
        }), "Custom ink surrounds two adjacent replays of the guide and stock button drawing.");
        Assert.That(((CustomControlDrawing)contentParts[0].Drawing!).Commands.ToArray()
            .OfType<CustomFillRectangle>().Single().Colour, Is.EqualTo(new RgbaColor(40, 50, 60, 255)));
        Assert.That(((CustomControlDrawing)contentParts[5].Drawing!).Commands.ToArray()
            .OfType<CustomFillRectangle>().Single().Colour, Is.EqualTo(new RgbaColor(70, 80, 90, 255)));
        Assert.That(contentParts[1].Clip, Is.EqualTo(composite.GuideClip));
        Assert.That(contentParts[3].Clip, Is.EqualTo(composite.GuideClip));
        Assert.That(contentParts[1].Clip, Is.Not.EqualTo(contentParts[0].Clip),
            "The completed-layout guide keeps its own clip instead of inheriting the custom command clip.");
        Assert.That(contentParts[1].Drawing, Is.SameAs(contentParts[3].Drawing),
            "Both markers replay the guide captured for the first marker.");
        Assert.That(contentParts[2].Drawing, Is.SameAs(contentParts[4].Drawing),
            "Both markers replay the stock drawing captured for the first marker.");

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
        Assert.That(frame.DrawOrder.Any(item => item.Drawing is RectangleDrawing drawing &&
            drawing.Colour == new RgbaColor(32, 48, 64, 255)), Is.True,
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

        Assert.Throws<LayoutValidationException>(() => coordinator.Update(new LogicalBounds(0, 0, 240, 100)));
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

    private sealed class PositionedCustomControl(bool handlesPointerDrag = false) : CustomControl(handlesPointerDrag)
    {
        internal CustomControlPaintInput? LastInput { get; private set; }
        internal CustomControlPointerPosition? ActivatedPosition { get; private set; }
        internal CustomControlPointerPosition? DragStart { get; private set; }
        internal CustomControlPointerPosition? DragMove { get; private set; }
        internal CustomControlPointerPosition? DragRelease { get; private set; }
        internal bool AcceptPointerDrag { get; set; } = true;

        protected override CustomContentMeasurement MeasureIntrinsicContent(CustomControlMeasureInput input) => new(0, 0, 20);

        protected override void BuildContentDrawing(CustomControlPaintInput input, CustomDrawingBuilder drawing)
        {
            LastInput = input;
            drawing.FillRectangle(new LogicalBounds(0, 0, 8, 8), new RgbColor(9, 8, 7));
        }

        protected override void OnPointerActivated(CustomControlPointerPosition position) => ActivatedPosition = position;

        protected override bool OnPointerDragStarted(CustomControlPointerPosition position)
        {
            DragStart = position;
            return AcceptPointerDrag;
        }

        protected override void OnPointerDragMoved(CustomControlPointerPosition position) => DragMove = position;
        protected override void OnPointerDragReleased(CustomControlPointerPosition position) => DragRelease = position;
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

    private sealed class GuidedDrawingButton(string caption) : Button(caption)
    {
        internal static RgbaColor GuideColour => new(10, 20, 30, 255);
        internal int GuideCaptureCount { get; private set; }
        internal LogicalBounds GuideClip { get; private set; }

        protected override void BuildContentDrawing(CustomControlPaintInput input, CustomDrawingBuilder drawing)
        {
            drawing.FillRectangle(new LogicalBounds(1, 1, 2, 2), new RgbColor(40, 50, 60));
            base.BuildContentDrawing(input, drawing);
            base.BuildContentDrawing(input, drawing);
            drawing.FillRectangle(new LogicalBounds(5, 5, 2, 2), new RgbColor(70, 80, 90));
        }

        internal override ControlDrawing? CaptureCompletedLayoutDrawing(BlockLayoutResult layout,
            LogicalBounds contentBounds, out LogicalBounds clip)
        {
            GuideCaptureCount++;
            clip = new LogicalBounds(contentBounds.X, contentBounds.Y,
                contentBounds.Width / 2, contentBounds.Height);
            GuideClip = clip;
            return new RectangleDrawing(GuideColour);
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
