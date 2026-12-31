extern alias JobsDeskQt;

using System.Text;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Hosting;
using Gubb.Hosting.Vulkan;
using Gubb.Hosting.Win32;
using Gubb.JobsDesk;
using Gubb.Layout;
using Gubb.LiveDashboard;
using Gubb.Paint;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class StandaloneSampleLayoutAcceptanceTests
{
    [Test]
    public void Hosted_pointer_gestures_do_not_set_active_style_during_or_after_layout(
        [Values] bool manual, [Values] bool siblingLayoutChange, [Values] bool cancel)
    {
        using var root = new UiRoot();
        var parent = new UiElement();
        var control = new HostedVulkanControl(_ => { }, _ => { }, _ => { });
        control.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        control.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(40));
        control.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        UiElement activeAncestor;
        if (manual)
        {
            root.AddChild(control);
            activeAncestor = root;
        }
        else
        {
            parent.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            parent.AddChild(control);
            root.AddChild(parent);
            activeAncestor = parent;
        }

        UiContent content = manual
            ? UiContent.Manual(root, _ => [new ControlPlacement(control, new LogicalBounds(0, 0, 40, 40))])
            : UiContent.Automatic(root);
        using var host = new ManagedSampleWindow(content, 100, 100, UiFrameMode.Native);
        Assert.That(host.Window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
        ControlCoordinator coordinator = host.Window.Coordinator!;
        if (!manual) Assert.That(Layout(host.Window, control).BorderBox.Width, Is.EqualTo(40));

        int pressed = 0;
        int cancelled = 0;
        int released = 0;
        control.PointerPressed += (_, _) => pressed++;
        control.PointerCancelled += (_, _) => cancelled++;
        control.PointerReleased += (_, _) => released++;
        coordinator.PointerPressed(20, 20);

        Assert.Multiple(() =>
        {
            Assert.That((pressed, cancelled, released), Is.EqualTo((1, 0, 0)));
            Assert.That(control.IsActive, Is.False);
            Assert.That(activeAncestor.IsActive, Is.False);
            Assert.That(coordinator.HasHostedPointerGesture, Is.True);
        });

        if (siblingLayoutChange)
        {
            var sibling = new UiElement();
            sibling.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            sibling.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(12));
            sibling.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(12));
            activeAncestor.AddChild(sibling);
            Assert.That(host.Window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
        }

        Assert.Multiple(() =>
        {
            Assert.That(control.IsActive, Is.False);
            Assert.That(activeAncestor.IsActive, Is.False);
            Assert.That(coordinator.HasHostedPointerGesture, Is.True);
        });

        if (cancel) coordinator.CancelHostedPointerInput();
        else coordinator.PointerReleased(20, 20);
        Assert.Multiple(() =>
        {
            Assert.That((pressed, cancelled, released), Is.EqualTo(cancel ? (1, 1, 0) : (1, 0, 1)));
            Assert.That(control.IsActive, Is.False);
            Assert.That(activeAncestor.IsActive, Is.False);
            Assert.That(coordinator.HasHostedPointerGesture, Is.False);
        });

        coordinator.PointerPressed(20, 20);
        coordinator.PointerReleased(20, 20);
        Assert.Multiple(() =>
        {
            Assert.That((pressed, cancelled, released), Is.EqualTo(cancel ? (2, 1, 1) : (2, 0, 2)));
            Assert.That(coordinator.HasHostedPointerGesture, Is.False);
            Assert.That(control.IsActive, Is.False);
            Assert.That(activeAncestor.IsActive, Is.False);
        });
        host.CloseNormally();
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Dirty_hosted_release_cancels_after_first_refresh_failure_without_cancelling_callback_successor(
        bool cancellationCallbackThrows)
    {
        using var root = new UiRoot();
        var parent = new UiElement();
        var control = new HostedVulkanControl(_ => { }, _ => { }, _ => { });
        control.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        control.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(40));
        control.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        parent.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        parent.AddChild(control);
        root.AddChild(parent);
        using var host = new ManagedSampleWindow(root, 100, 100, UiFrameMode.Native);
        Assert.That(host.Window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
        ControlCoordinator coordinator = host.Window.Coordinator!;

        int pressed = 0;
        int cancelled = 0;
        int released = 0;
        HostedVulkanPointerEventArgs? release = null;
        control.PointerPressed += (_, _) => pressed++;
        control.PointerCancelled += (_, _) =>
        {
            cancelled++;
            if (cancelled != 1) return;
            parent.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            coordinator.PointerPressed(20, 20);
            if (cancellationCallbackThrows) throw new InvalidOperationException("cancelled callback failed");
        };
        control.PointerReleased += (_, args) =>
        {
            release = args;
            released++;
            throw new InvalidOperationException("released callback failed");
        };

        coordinator.PointerPressed(20, 20);
        parent.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Inline);
        Exception error = Assert.Catch<Exception>(() => coordinator.PointerReleased(-5, -7))!;

        if (cancellationCallbackThrows)
        {
            Assert.That(error, Is.TypeOf<AggregateException>());
            AggregateException aggregate = (AggregateException)error;
            Assert.That(aggregate.InnerExceptions, Has.Count.EqualTo(2));
            Assert.That(aggregate.InnerExceptions[0], Is.TypeOf<LayoutValidationException>());
            Assert.That(aggregate.InnerExceptions[0].Message, Does.Contain("inside an inline paragraph"));
            Assert.That(aggregate.InnerExceptions[1].Message, Is.EqualTo("cancelled callback failed"));
        }
        else
        {
            Assert.That(error, Is.TypeOf<LayoutValidationException>());
            Assert.That(error.Message, Does.Contain("inside an inline paragraph"));
        }

        Assert.Multiple(() =>
        {
            Assert.That((pressed, cancelled, released), Is.EqualTo((2, 1, 0)));
            Assert.That(coordinator.HasHostedPointerGesture, Is.True);
        });

        InvalidOperationException releaseError = Assert.Throws<InvalidOperationException>(() =>
            coordinator.PointerReleased(-5, -7))!;
        Assert.Multiple(() =>
        {
            Assert.That(releaseError.Message, Is.EqualTo("released callback failed"));
            Assert.That((pressed, cancelled, released), Is.EqualTo((2, 1, 1)));
            Assert.That(release, Is.Not.Null);
            Assert.That((release!.X, release.Y), Is.EqualTo((-5, -7)));
            Assert.That(coordinator.HasHostedPointerGesture, Is.False);
        });
        host.CloseNormally();
    }

    [Test]
    public void Dirty_hosted_release_does_not_release_successor_started_by_deferred_cancellation()
    {
        using var root = new UiRoot();
        var control = new HostedVulkanControl(_ => { }, _ => { }, _ => { });
        control.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        control.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(40));
        control.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        root.AddChild(control);
        using var host = new ManagedSampleWindow(root, 100, 100, UiFrameMode.Native);
        Assert.That(host.Window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
        ControlCoordinator coordinator = host.Window.Coordinator!;

        int pressed = 0;
        int cancelled = 0;
        int released = 0;
        HostedVulkanPointerEventArgs? release = null;
        control.PointerPressed += (_, _) => pressed++;
        control.PointerCancelled += (_, _) =>
        {
            cancelled++;
            if (cancelled == 1) coordinator.PointerPressed(20, 20);
        };
        control.PointerReleased += (_, args) => { release = args; released++; };

        coordinator.PointerPressed(20, 20);
        control.IsEnabled = false;
        control.IsEnabled = true;
        coordinator.PointerReleased(-5, -7);

        Assert.Multiple(() =>
        {
            Assert.That((pressed, cancelled, released), Is.EqualTo((2, 1, 0)));
            Assert.That(coordinator.HasHostedPointerGesture, Is.True,
                "The old release must leave the cancellation callback's newly accepted gesture live.");
        });

        coordinator.PointerReleased(-5, -7);
        Assert.Multiple(() =>
        {
            Assert.That((pressed, cancelled, released), Is.EqualTo((2, 1, 1)));
            Assert.That(release, Is.Not.Null);
            Assert.That((release!.X, release.Y), Is.EqualTo((-5, -7)));
            Assert.That(coordinator.HasHostedPointerGesture, Is.False);
        });
        host.CloseNormally();
    }

    [Test]
    public void Hosted_hover_reveals_clickable_overlay_without_falling_through_first_press()
    {
        using var root = new UiRoot();
        var card = new UiElement();
        card.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
        card.LocalStyle.Set(LayoutProperties.Position, PositionMode.Absolute);
        card.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(10));
        card.LocalStyle.Set(LayoutProperties.Top, LayoutInset.Pixels(10));
        card.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(30));
        card.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(30));

        var hosted = new HoverRevealingHostedControl(card);
        hosted.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        hosted.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        hosted.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(100));
        root.AddChild(hosted);
        root.AddChild(card);

        using var host = new ManagedSampleWindow(root, 100, 100, UiFrameMode.Native);
        Assert.That(host.Window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
        ControlCoordinator coordinator = host.Window.Coordinator!;
        Assert.That(root.TryGetLayoutBounds(card, out _), Is.False,
            "A display:none card has no committed layout bounds before the host reveals it.");

        int hostedPresses = 0;
        int cardClicks = 0;
        hosted.PointerPressed += (_, _) => hostedPresses++;
        card.Click += (_, _) => cardClicks++;

        coordinator.PointerPressed(20, 20);
        Assert.Multiple(() =>
        {
            Assert.That(hosted.HoverRevealCount, Is.EqualTo(1));
            Assert.That(hostedPresses, Is.Zero);
            Assert.That(cardClicks, Is.Zero);
            Assert.That(coordinator.HasHostedPointerGesture, Is.False);
        });
        coordinator.PointerReleased(20, 20);

        LayoutBox revealedBounds = Layout(host.Window, card);
        Assert.That(revealedBounds.BorderBox.Contains(20, 20), Is.True);
        coordinator.PointerPressed(20, 20);
        coordinator.PointerReleased(20, 20);
        Assert.Multiple(() =>
        {
            Assert.That(hostedPresses, Is.Zero);
            Assert.That(cardClicks, Is.EqualTo(1));
            Assert.That(coordinator.HasHostedPointerGesture, Is.False);
        });
        host.CloseNormally();
    }

    [Test]
    public void Hosted_vulkan_pointer_admission_tracks_enabled_state_and_cancels_a_self_disabling_press()
    {
        using var root = new UiRoot();
        var control = new HostedVulkanControl(_ => { }, _ => { }, _ => { });
        control.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        control.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(40));
        control.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        control.IsEnabled = false;
        root.AddChild(control);

        using var host = new ManagedSampleWindow(root, 100, 100, UiFrameMode.Native);
        Assert.That(host.Window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
        ControlCoordinator coordinator = host.Window.Coordinator!;
        LayoutBox bounds = Layout(host.Window, control);
        long attachment = control.AttachmentVersion;
        Assert.That((bounds.BorderBox.Width, bounds.BorderBox.Height), Is.EqualTo((40, 40)));
        Assert.That(control.IsAttached, Is.True);
        double x = bounds.BorderBox.X + bounds.BorderBox.Width / 2;
        double y = bounds.BorderBox.Y + bounds.BorderBox.Height / 2;

        int pressed = 0;
        int cancelled = 0;
        int released = 0;
        bool disableNextPress = true;
        control.PointerPressed += (_, _) =>
        {
            pressed++;
            if (!disableNextPress) return;
            disableNextPress = false;
            control.IsEnabled = false;
        };
        control.PointerCancelled += (_, _) => cancelled++;
        control.PointerReleased += (_, _) => released++;

        coordinator.PointerPressed(x, y);
        coordinator.PointerReleased(x, y);
        Assert.That((pressed, cancelled, released), Is.EqualTo((0, 0, 0)));
        Assert.That(coordinator.HasHostedPointerGesture, Is.False);
        Assert.That(control.AttachmentVersion, Is.EqualTo(attachment));

        control.IsEnabled = true;
        coordinator.PointerPressed(x, y);
        coordinator.PointerReleased(x, y);
        Assert.That((pressed, cancelled, released), Is.EqualTo((1, 1, 0)));
        Assert.That(coordinator.HasHostedPointerGesture, Is.False);
        Assert.That(control.IsAttached, Is.True);
        Assert.That(control.AttachmentVersion, Is.EqualTo(attachment));

        control.IsEnabled = true;
        coordinator.PointerPressed(x, y);
        coordinator.PointerReleased(x, y);
        Assert.That((pressed, cancelled, released), Is.EqualTo((2, 1, 1)));
        Assert.That(coordinator.HasHostedPointerGesture, Is.False);
        Assert.That(control.IsAttached, Is.True);
        Assert.That(control.AttachmentVersion, Is.EqualTo(attachment));

        host.CloseNormally();
    }

    [TestCase(false, 584, 660)]
    [TestCase(false, 584, 640)]
    [TestCase(true, 584, 660)]
    [TestCase(true, 584, 640)]
    public void Paint_compiled_composition_captures_the_full_authored_canvas(bool useGdi, int width, int height)
    {
        static double CaptionWidth(UiElement element, string text)
        {
            Assert.That(element.TryGetEffectiveStyle(StyleProperties.FontSize, out EffectiveStyle<double> fontSize), Is.True);
            return text.EnumerateRunes().Count() * fontSize.Value * .56;
        }

        using var app = new PaintApplication(useGdi);
        using var host = new ManagedSampleWindow(app.Root, width, height,
            UiFrameMode.GubbDrawn, minimumWidth: 584, minimumHeight: 640);

        Assert.That(host.Window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
        Label widthLabel = Find<Label>(app.Root, "brush-width-label");
        Slider widthSlider = Find<Slider>(app.Root, "brush-width");
        Button clear = Find<Button>(app.Root, "clear");
        Button save = Find<Button>(app.Root, "save-bmp");
        Button[] swatches = Find<UiElement>(app.Root, "palette").Children.OfType<Button>().ToArray();
        LayoutBox brushRow = Layout(host.Window, Find<UiElement>(app.Root, "brush-row"));
        LayoutBox palette = Layout(host.Window, Find<UiElement>(app.Root, "palette"));
        LayoutBox labelBox = Layout(host.Window, widthLabel);
        LayoutBox sliderBox = Layout(host.Window, widthSlider);
        LayoutBox clearBox = Layout(host.Window, clear);
        LayoutBox saveBox = Layout(host.Window, save);
        LayoutBox[] swatchBoxes = swatches.Select(swatch => Layout(host.Window, swatch)).ToArray();
        Control canvas = Descendants(app.Root).OfType<Control>()
            .Single(control => control is HostedVulkanControl or GdiPaintCanvasControl);
        LayoutBox canvasBox = Layout(host.Window, canvas);

        Assert.Multiple(() =>
        {
            Assert.That(labelBox.ContentBox.Width,
                Is.GreaterThanOrEqualTo(CaptionWidth(widthLabel, widthLabel.Text)));
            Assert.That(labelBox.BorderBox.Right, Is.LessThanOrEqualTo(sliderBox.BorderBox.X));
            Assert.That(sliderBox.BorderBox.Width, Is.GreaterThan(0));
            Assert.That(sliderBox.BorderBox.Right, Is.LessThanOrEqualTo(clearBox.BorderBox.X));
            Assert.That(clearBox.ContentBox.Width,
                Is.GreaterThanOrEqualTo(CaptionWidth(clear, clear.Caption)));
            Assert.That(clearBox.BorderBox.Right, Is.LessThanOrEqualTo(saveBox.BorderBox.X));
            Assert.That(saveBox.ContentBox.Width,
                Is.GreaterThanOrEqualTo(CaptionWidth(save, save.Caption)));
            Assert.That(saveBox.BorderBox.Right, Is.LessThanOrEqualTo(brushRow.ContentBox.Right));
            Assert.That(swatchBoxes, Has.Length.EqualTo(6));
            Assert.That(swatchBoxes.Select(box => box.BorderBox.Width).Max() -
                swatchBoxes.Select(box => box.BorderBox.Width).Min(), Is.LessThan(0.01));
            Assert.That(swatchBoxes.All(box => box.BorderBox.X >= palette.ContentBox.X &&
                box.BorderBox.Right <= palette.ContentBox.Right), Is.True);
            for (int index = 0; index < swatches.Length; index++)
            {
                Assert.That(swatchBoxes[index].ContentBox.Width,
                    Is.GreaterThanOrEqualTo(CaptionWidth(swatches[index], swatches[index].Caption)),
                    swatches[index].Caption);
            }
            Assert.That(canvasBox.BorderBox.Width, Is.EqualTo(512));
            Assert.That(canvasBox.BorderBox.Height, Is.EqualTo(384));
            Assert.That(canvasBox.BorderBox.X, Is.GreaterThanOrEqualTo(0));
            Assert.That(canvasBox.BorderBox.Right, Is.LessThanOrEqualTo(width));
            Assert.That(canvasBox.BorderBox.Bottom, Is.LessThanOrEqualTo(height));
        });

        widthSlider.Value = 9;
        Assert.That(host.Window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
        double singleDigitSliderX = Layout(host.Window, widthSlider).BorderBox.X;

        widthSlider.Value = 10;
        Assert.That(host.Window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
        LayoutBox twoDigitSliderBox = Layout(host.Window, widthSlider);
        LayoutBox twoDigitLabelBox = Layout(host.Window, widthLabel);
        Assert.That(twoDigitSliderBox.BorderBox.X, Is.EqualTo(singleDigitSliderX).Within(0.01));
        Assert.That(twoDigitLabelBox.ContentBox.Width,
            Is.GreaterThanOrEqualTo(CaptionWidth(widthLabel, widthLabel.Text)));

        widthSlider.Value = 24;
        Assert.That(host.Window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
        Assert.That(widthLabel.Text, Is.EqualTo("Brush width: 24 px"));
        Assert.That(Layout(host.Window, widthLabel).ContentBox.Width,
            Is.GreaterThanOrEqualTo(CaptionWidth(widthLabel, widthLabel.Text)));
        host.CloseNormally();
    }

    [TestCase(false)]
    [TestCase(true)]
    public void JobsDesk_compiled_grid_uses_the_authored_viewport_and_stays_inside_the_default_window(bool qt)
    {
        const int width = 800, height = 550;
        UiForm view = qt
            ? new JobsDeskQt::Gubb.JobsDesk.JobsDeskView(JobsDeskQt::Gubb.JobsDesk.QuoteDraft.CreateSamples())
            : new JobsDeskView(QuoteDraft.CreateSamples());
        ShippingBillingBindingAcceptanceTests.RunActualForm(view, window =>
        {
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            UiElement slot = Find<UiElement>(window.Content.Root, qt ? "line_slot" : "line-slot");
            UiElement customerRow = Find<UiElement>(window.Content.Root, qt ? "customer_row" : "customer-row");
            DataGrid grid = Find<DataGrid>(window.Content.Root, qt ? "line_grid" : "line-grid");
            UiElement footer = Find<UiElement>(window.Content.Root, "footer");
            Button[] actions = footer.Children.OfType<Button>().ToArray();
            Assert.That(actions, Has.Length.EqualTo(4));
            UiElement open = Find<UiElement>(window.Content.Root, qt ? "open_quote" : "open-quote");
            UiElement totalGroup = Find<UiElement>(window.Content.Root, qt ? "total_group" : "total-group");
            Label totalLabel = Find<Label>(window.Content.Root, qt ? "total_label" : "total-label");
            Label quoteTotal = Find<Label>(window.Content.Root, qt ? "quote_total" : "quote-total");
            LayoutBox slotBox = Layout(window, slot);
            LayoutBox customerRowBox = Layout(window, customerRow);
            LayoutBox gridBox = Layout(window, grid);
            ScrollBar verticalBar = UiNode.EnumerateAllElements(grid).OfType<ScrollBar>()
                .Single(bar => bar.Orientation == ScrollBarOrientation.Vertical);
            ScrollBar horizontalBar = UiNode.EnumerateAllElements(grid).OfType<ScrollBar>()
                .Single(bar => bar.Orientation == ScrollBarOrientation.Horizontal);
            LayoutBox verticalBarBox = Layout(window, verticalBar);
            LayoutBox horizontalBarBox = Layout(window, horizontalBar);

            void AssertFooterFits(bool totalBelowActions = false)
            {
                LayoutBox footerBox = Layout(window, footer);
                foreach (Button action in actions)
                {
                    var button = Layout(window, action).BorderBox;
                    Assert.That(button.Width, Is.GreaterThan(0), action.Id);
                    Assert.That(button.Height, Is.GreaterThan(0), action.Id);
                    Assert.That(button.X, Is.GreaterThanOrEqualTo(footerBox.ContentBox.X), action.Id);
                    Assert.That(button.Right, Is.LessThanOrEqualTo(footerBox.ContentBox.Right), action.Id);
                    Assert.That(button.Y, Is.GreaterThanOrEqualTo(footerBox.ContentBox.Y), action.Id);
                    Assert.That(button.Bottom, Is.LessThanOrEqualTo(footerBox.ContentBox.Bottom), action.Id);
                }

                LayoutBox openBox = Layout(window, open);
                LayoutBox totalGroupBox = Layout(window, totalGroup);
                LayoutBox totalLabelBox = Layout(window, totalLabel);
                LayoutBox quoteTotalBox = Layout(window, quoteTotal);

                Assert.Multiple(() =>
                {
                    Assert.That(footerBox.ContentBox.Width, Is.GreaterThan(0));
                    Assert.That(openBox.BorderBox.Intersects(totalGroupBox.BorderBox), Is.False);
                    Assert.That(totalGroupBox.BorderBox.X, Is.GreaterThanOrEqualTo(footerBox.ContentBox.X));
                    Assert.That(totalGroupBox.BorderBox.Right, Is.EqualTo(footerBox.ContentBox.Right));
                    Assert.That(totalGroupBox.BorderBox.Bottom, Is.LessThanOrEqualTo(footerBox.ContentBox.Bottom));
                    Assert.That(quoteTotalBox.BorderBox.X - totalLabelBox.BorderBox.Right, Is.InRange(6, 10));
                    Assert.That(totalLabelBox.BorderBox.Y + totalLabelBox.BorderBox.Height / 2,
                        Is.EqualTo(quoteTotalBox.BorderBox.Y + quoteTotalBox.BorderBox.Height / 2).Within(0.01));
                });

                if (totalBelowActions)
                {
                    Assert.That(totalGroupBox.BorderBox.Y,
                        Is.GreaterThanOrEqualTo(actions.Max(action => Layout(window, action).BorderBox.Bottom)));
                }
            }

            Assert.Multiple(() =>
            {
                Assert.That(grid.RowCount, Is.EqualTo(9));
                Assert.That(slotBox.ContentBox.Height, Is.GreaterThan(0));
                Assert.That(gridBox.ContentBox.Height, Is.EqualTo(slotBox.ContentBox.Height));
                Assert.That(gridBox.ContentBox.Width, Is.EqualTo(slotBox.ContentBox.Width));
                Assert.That(gridBox.BorderBox.X, Is.GreaterThanOrEqualTo(0));
                Assert.That(gridBox.BorderBox.Right, Is.LessThanOrEqualTo(width));
                Assert.That(gridBox.BorderBox.Bottom, Is.LessThanOrEqualTo(height));
                Assert.That(gridBox.BorderBox.X, Is.EqualTo(customerRowBox.BorderBox.X).Within(0.01));
                Assert.That(gridBox.BorderBox.Right, Is.EqualTo(customerRowBox.BorderBox.Right).Within(0.01));
                Assert.That(verticalBar.ViewportLength, Is.GreaterThan(0));
                Assert.That(verticalBar.ViewportLength, Is.LessThan(slotBox.ContentBox.Height));
                Assert.That(verticalBarBox.BorderBox.Height, Is.EqualTo(verticalBar.ViewportLength));
                Assert.That(horizontalBarBox.BorderBox.Width, Is.GreaterThan(0));
                Assert.That(verticalBarBox.BorderBox.Bottom, Is.LessThanOrEqualTo(gridBox.BorderBox.Bottom));
                Assert.That(horizontalBarBox.BorderBox.Bottom, Is.LessThanOrEqualTo(gridBox.BorderBox.Bottom));
            });

            UiElement rows = grid.RowsContainerForStyleResolution;
            UiElement firstRow = rows.Children.OfType<UiElement>().First();
            UiElement lastRow = rows.Children.OfType<UiElement>().Last();
            LayoutBox firstRowBox = Layout(window, firstRow);
            LayoutBox lastRowBox = Layout(window, lastRow);
            Control lastAmountCell = lastRow.Children.OfType<Control>().Last();
            LayoutBox lastAmountCellBox = Layout(window, lastAmountCell);
            Assert.Multiple(() =>
            {
                Assert.That(firstRowBox.BorderBox.Y, Is.GreaterThanOrEqualTo(gridBox.ContentBox.Y));
                Assert.That(lastRowBox.BorderBox.Bottom, Is.LessThanOrEqualTo(slotBox.ContentBox.Bottom));
                Assert.That(slotBox.ContentBox.Bottom - lastRowBox.BorderBox.Bottom,
                    Is.GreaterThanOrEqualTo(lastRowBox.BorderBox.Height));
                Assert.That(horizontalBar.Extent, Is.EqualTo(horizontalBar.ViewportLength).Within(0.01));
                Assert.That(customerRowBox.BorderBox.Right - lastAmountCellBox.BorderBox.Right,
                    Is.EqualTo(verticalBarBox.BorderBox.Width).Within(0.01));
            });

            AssertFooterFits();

            ShippingBillingBindingAcceptanceTests.ResizeHostedTestWindow(window, 720, 440);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            AssertFooterFits(totalBelowActions: true);

            ShippingBillingBindingAcceptanceTests.ResizeHostedTestWindow(window, 600, 440);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            LayoutBox narrowGridBox = Layout(window, grid);
            UiElement narrowFirstRow = grid.RowsContainerForStyleResolution.Children.OfType<UiElement>().First();
            Control narrowUnitPriceCell = narrowFirstRow.Children.OfType<Control>().ElementAt(2);
            LayoutBox narrowUnitPriceCellBox = Layout(window, narrowUnitPriceCell);
            Assert.Multiple(() =>
            {
                Assert.That(horizontalBar.Extent, Is.GreaterThan(horizontalBar.ViewportLength));
                Assert.That(narrowUnitPriceCellBox.BorderBox.Right,
                    Is.LessThanOrEqualTo(narrowGridBox.ContentBox.X + horizontalBar.ViewportLength));
            });
            AssertFooterFits(totalBelowActions: true);

            ShippingBillingBindingAcceptanceTests.ResizeHostedTestWindow(window, 480, 440);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            AssertFooterFits(totalBelowActions: true);
        });
    }

    [Test]
    public void JobsDesk_Qt_grid_grows_with_the_window()
    {
        var drafts = JobsDeskQt::Gubb.JobsDesk.QuoteDraft.CreateSamples();
        ShippingBillingBindingAcceptanceTests.RunActualForm(new JobsDeskQt::Gubb.JobsDesk.JobsDeskView(drafts), window =>
        {
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            var grid = Find<DataGrid>(window.Content.Root, "line_grid");
            LayoutBox gridBox = Layout(window, grid);
            ShippingBillingBindingAcceptanceTests.ResizeHostedTestWindow(window, 920, 640);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            LayoutBox larger = Layout(window, grid);
            Assert.That(larger.BorderBox.Height, Is.GreaterThan(gridBox.BorderBox.Height));
            Assert.That(larger.BorderBox.Width, Is.GreaterThan(gridBox.BorderBox.Width));
        });
    }

    [Test]
    public void Live_dashboard_presentation_keeps_scrolled_prices_out_of_replay_and_restores_updated_values()
    {
        const int width = 960;
        const int height = 600;
        var viewport = new LogicalBounds(0, 0, width, height);
        IReadOnlyList<IReadOnlyList<string>> rows = PriceSimulation.CreateRows(64);
        using var dashboard = new DashboardView();
        dashboard.SetRows(rows);
        dashboard.SetMotionEnabled(false);
        using var host = new ManagedSampleWindow(dashboard.Root, width, height, UiFrameMode.GubbDrawn);

        Assert.That(host.Window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
        Label firstPrice = Find<Label>(dashboard.Root, "dashboard-first-price");
        ScrollPanel scrollPanel = UiNode.EnumerateAllElements(dashboard.Root).OfType<ScrollPanel>().Single();
        ControlCoordinator coordinator = host.Window.Coordinator!;
        LayoutBox initialBounds = Layout(host.Window, firstPrice);
        string initialText = rows[0][1];

        static CapturedControl CapturedLabel(ControlFrame frame, Label label) =>
            frame.DrawOrder.Single(entry => ReferenceEquals(entry.Origin, label));

        static LabelDrawing DrawingFor(CapturedControl capture) =>
            (LabelDrawing)capture.Drawing!;

        static bool EmittedText(TestDrawingRecorder context, string text) =>
            context.Texts.Any(entry => entry.Text == text);

        using ControlFrame initialFrame = coordinator.CaptureForPresentation();
        CapturedControl initialCapture = CapturedLabel(initialFrame, firstPrice);
        Assert.That(DrawingFor(initialCapture).Text, Is.EqualTo(initialText));
        Assert.That(rows.Select(row => row[1]).Count(text => text == initialText), Is.EqualTo(1));
        var initialReplay = new TestDrawingRecorder();
        initialFrame.Draw(initialReplay, viewport);
        Assert.That(EmittedText(initialReplay, initialText), Is.True);

        Assert.That(host.Window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
        using (ControlFrame unchangedFrame = coordinator.CaptureForPresentation())
        {
            Assert.That(DrawingFor(CapturedLabel(unchangedFrame, firstPrice)).Text, Is.EqualTo(initialText));
            var unchangedReplay = new TestDrawingRecorder();
            unchangedFrame.Draw(unchangedReplay, viewport);
            Assert.That(EmittedText(unchangedReplay, initialText), Is.True);
        }

        string updatedText = PriceSimulation.FormatPrice(PriceSimulation.InitialCents(0, 0) + 1_234);
        Assert.That(rows.SelectMany(row => row.Skip(1)), Does.Not.Contain(updatedText));

        scrollPanel.Viewport.ScrollTo(double.MaxValue);
        Assert.That(host.Window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
        Assert.That(scrollPanel.Viewport.Offset, Is.GreaterThan(initialBounds.BorderBox.Height));
        using (ControlFrame clippedFrame = coordinator.CaptureForPresentation())
        {
            CapturedControl clippedCapture = CapturedLabel(clippedFrame, firstPrice);
            Assert.That(clippedCapture.Bounds.Intersect(clippedCapture.Clip)
                .Intersects(viewport), Is.False,
                "The offscreen label remains a capture record without prepared text, but its clipped drawing is not replayed.");
            var clippedReplay = new TestDrawingRecorder();
            clippedFrame.Draw(clippedReplay, viewport);
            Assert.That(EmittedText(clippedReplay, initialText), Is.False);
            Assert.That(EmittedText(clippedReplay, updatedText), Is.False);
        }

        dashboard.SetPrice(0, 0, updatedText);
        Assert.That(host.Window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
        using (ControlFrame stillClippedFrame = coordinator.CaptureForPresentation())
        {
            CapturedControl updatedClippedCapture = CapturedLabel(stillClippedFrame, firstPrice);
            Assert.That(updatedClippedCapture.Bounds.Intersect(updatedClippedCapture.Clip)
                .Intersects(viewport), Is.False);
            var updatedClippedReplay = new TestDrawingRecorder();
            stillClippedFrame.Draw(updatedClippedReplay, viewport);
            Assert.That(EmittedText(updatedClippedReplay, initialText), Is.False);
            Assert.That(EmittedText(updatedClippedReplay, updatedText), Is.False);
        }

        scrollPanel.Viewport.ScrollTo(0);
        Assert.That(host.Window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
        using (ControlFrame restoredFrame = coordinator.CaptureForPresentation())
        {
            CapturedControl restoredCapture = CapturedLabel(restoredFrame, firstPrice);
            var restoredReplay = new TestDrawingRecorder();
            restoredFrame.Draw(restoredReplay, viewport);
            Assert.Multiple(() =>
            {
                Assert.That(DrawingFor(restoredCapture).Text, Is.EqualTo(updatedText));
                Assert.That(EmittedText(restoredReplay, updatedText), Is.True);
                Assert.That(restoredCapture.Bounds, Is.EqualTo(initialCapture.Bounds));
                Assert.That(DrawingFor(initialCapture).Text, Is.EqualTo(initialText),
                    "A retained presentation frame keeps the drawing captured before the price changed.");
            });
        }

        var retainedReplay = new TestDrawingRecorder();
        initialFrame.Draw(retainedReplay, viewport);
        Assert.That(EmittedText(retainedReplay, initialText), Is.True);
        Assert.That(EmittedText(retainedReplay, updatedText), Is.False);

        host.CloseNormally();
    }

    [Test]
    public void Live_dashboard_compiled_main_and_benchmark_panel_capture_within_their_default_viewports()
    {
        const int width = 960, height = 600;
        using var dashboard = new DashboardView();
        dashboard.SetRows(PriceSimulation.CreateRows(24));
        dashboard.SetMotionEnabled(false);
        using var dashboardHost = new ManagedSampleWindow(dashboard.Root, width, height, UiFrameMode.GubbDrawn);

        Assert.That(dashboardHost.Window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
        UiElement table = Find<UiElement>(dashboard.Root, "price-table");
        ScrollPanel scrollPanel = UiNode.EnumerateAllElements(dashboard.Root).OfType<ScrollPanel>().Single();
        UiElement header = table.Children.OfType<UiElement>().First();
        UiElement marker = Find<UiElement>(dashboard.Root, "motion-marker");
        LayoutBox tableBox = Layout(dashboardHost.Window, table);
        LayoutBox headerBox = Layout(dashboardHost.Window, header);
        LayoutBox viewportBox = Layout(dashboardHost.Window, scrollPanel.Viewport);
        LayoutBox barBox = Layout(dashboardHost.Window, scrollPanel.VerticalScrollBar);
        AssertInside(dashboardHost.Window, table, width, height);
        AssertInside(dashboardHost.Window, marker, width, height);
        Assert.Multiple(() =>
        {
            Assert.That(viewportBox.BorderBox.Y, Is.EqualTo(headerBox.BorderBox.Bottom).Within(0.001));
            Assert.That(viewportBox.BorderBox.Bottom, Is.EqualTo(tableBox.ContentBox.Bottom).Within(0.001));
            Assert.That(barBox.BorderBox.Bottom, Is.EqualTo(tableBox.ContentBox.Bottom).Within(0.001));
        });
        dashboardHost.CloseNormally();

        using var panel = new BenchmarkPanelView(DashboardCase.Burst, motion: true, flashes: false,
            BenchmarkUpdateMode.PostPerUpdate);
        panel.SetRunning(running: false, "No benchmark run yet.");
        panel.SetSummary("No benchmark receipt yet.");
        DropDownList workload = Find<DropDownList>(panel.Root, "workload");
        DropDownList updateMode = Find<DropDownList>(panel.Root, "update-mode");
        Label workloadLabel = Find<Label>(panel.Root, "workload-label");
        Label updateModeLabel = Find<Label>(panel.Root, "update-mode-label");
        Assert.Multiple(() =>
        {
            Assert.That(workload.Options.Select(option => (option.Text, option.Value)), Is.EqualTo(new[]
            {
                ("24 rows · 8 arrivals/s", "FirstRun"),
                ("64 rows · 24 arrivals/s", "Rate24"),
                ("64 rows · 96 arrivals/s", "Rate96"),
                ("64 rows · 384 arrivals/s", "Rate384"),
                ("64 rows · 24/s + burst", "Burst")
            }));
            Assert.That(updateMode.Options.Select(option => (option.Text, option.Value)), Is.EqualTo(new[]
            {
                ("One post per update", "PostPerUpdate"),
                ("Bounded inbox (batch)", "BoundedInbox")
            }));
            Assert.That(workloadLabel.Target, Is.SameAs(workload));
            Assert.That(updateModeLabel.Target, Is.SameAs(updateMode));
            Assert.That(panel.Scenario, Is.EqualTo(DashboardCase.Burst));
            Assert.That(panel.UpdateMode, Is.EqualTo(BenchmarkUpdateMode.PostPerUpdate));
            Assert.That(workload.IsEnabled && updateMode.IsEnabled &&
                Find<CheckBox>(panel.Root, "motion").IsEnabled && Find<CheckBox>(panel.Root, "flashes").IsEnabled &&
                Find<Button>(panel.Root, "start").IsEnabled, Is.True);
        });
        using var panelHost = new ManagedSampleWindow(panel.Root, 540, 440, UiFrameMode.GubbDrawn);
        Assert.That(panelHost.Window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
        panelHost.Window.HandleInput(input => input.SetKeyboardFocus(true));
        AssertInside(panelHost.Window, Find<UiElement>(panel.Root, "panel-heading"), 540, 440);
        AssertInside(panelHost.Window, workload, 540, 440);
        AssertInside(panelHost.Window, updateMode, 540, 440);
        TextEditor receipt = Find<TextEditor>(panel.Root, "receipt");
        AssertInside(panelHost.Window, receipt, 540, 440);
        Button start = Find<Button>(panel.Root, "start");
        AssertInside(panelHost.Window, start, 540, 440);

        workload.SelectedIndex = 1;
        updateMode.SelectedIndex = 0;
        (DashboardCase Scenario, bool Motion, bool Flashes, BenchmarkUpdateMode Mode)? started = null;
        panel.StartRequested += (scenario, motion, flashes, mode) => started = (scenario, motion, flashes, mode);
        LayoutBox startBox = Layout(panelHost.Window, start);
        ControlCoordinator coordinator = panelHost.Window.Coordinator!;

        static void PressLabelAndAdvanceSelection(ManagedSampleWindow host, Label label, DropDownList target)
        {
            LayoutBox labelBox = Layout(host.Window, label);
            double labelX = labelBox.BorderBox.X + labelBox.BorderBox.Width / 2;
            double labelY = labelBox.BorderBox.Y + labelBox.BorderBox.Height / 2;
            ControlCoordinator coordinator = host.Window.Coordinator!;

            coordinator.PointerMoved(labelX, labelY);
            Assert.That(coordinator.PointerPressed(labelX, labelY), Is.True);
            coordinator.PointerReleased(labelX, labelY);
            Assert.That(coordinator.IsFocusedControlForOwner(target), Is.True, label.Text);

            int selectedIndex = target.SelectedIndex;
            Assert.That(host.Window.RoutePopupKey(PopupKey.Down, repeat: false, UiKeyModifiers.None),
                Is.True, label.Text);
            Assert.That(target.SelectedIndex, Is.EqualTo(selectedIndex + 1), label.Text);
            Assert.That(host.Window.ConsumePopupKeyRelease(PopupKey.Down), Is.False, label.Text);
        }

        PressLabelAndAdvanceSelection(panelHost, workloadLabel, workload);
        PressLabelAndAdvanceSelection(panelHost, updateModeLabel, updateMode);

        double startX = startBox.BorderBox.X + startBox.BorderBox.Width / 2;
        double startY = startBox.BorderBox.Y + startBox.BorderBox.Height / 2;
        coordinator.PointerMoved(startX, startY);
        Assert.That(coordinator.PointerPressed(startX, startY), Is.True);
        coordinator.PointerReleased(startX, startY);
        Assert.That(started, Is.EqualTo((DashboardCase.Rate96, true, false, BenchmarkUpdateMode.BoundedInbox)));

        panel.SetSummary("Finished run summary");
        panel.SetRunning(running: true, "Running");
        Assert.Multiple(() =>
        {
            Assert.That(receipt.Text, Is.EqualTo("Finished run summary"));
            Assert.That(workload.IsEnabled, Is.False);
            Assert.That(updateMode.IsEnabled, Is.False);
            Assert.That(Find<CheckBox>(panel.Root, "motion").IsEnabled, Is.False);
            Assert.That(Find<CheckBox>(panel.Root, "flashes").IsEnabled, Is.False);
            Assert.That(start.IsEnabled, Is.False);
        });
        panel.SetRunning(running: false, "Finished");
        Assert.That((panel.Scenario, panel.UpdateMode),
            Is.EqualTo((DashboardCase.Rate96, BenchmarkUpdateMode.BoundedInbox)));
        using var reopenedPanel = new BenchmarkPanelView(panel.Scenario, panel.MotionEnabled,
            panel.FlashesEnabled, panel.UpdateMode);
        Assert.That((reopenedPanel.Scenario, reopenedPanel.MotionEnabled, reopenedPanel.FlashesEnabled, reopenedPanel.UpdateMode),
            Is.EqualTo((DashboardCase.Rate96, true, false, BenchmarkUpdateMode.BoundedInbox)));

        using var reopenedHost = new ManagedSampleWindow(reopenedPanel.Root, 478, 412, UiFrameMode.GubbDrawn);
        Assert.That(reopenedHost.Window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
        AssertInside(reopenedHost.Window, Find<DropDownList>(reopenedPanel.Root, "workload"), 478, 412);
        AssertInside(reopenedHost.Window, Find<DropDownList>(reopenedPanel.Root, "update-mode"), 478, 412);
        AssertInside(reopenedHost.Window, Find<Button>(reopenedPanel.Root, "start"), 478, 412);
        AssertInside(reopenedHost.Window, Find<TextEditor>(reopenedPanel.Root, "receipt"), 478, 412);
        reopenedHost.CloseNormally();
        panelHost.CloseNormally();
    }

    [Test]
    public void Live_dashboard_keeps_its_header_aligned_when_stylesheet_targets_its_scrollbar()
    {
        using var dashboard = new DashboardView();
        dashboard.SetRows(PriceSimulation.CreateRows(24));
        dashboard.SetMotionEnabled(false);

        UiElement table = Find<UiElement>(dashboard.Root, "price-table");
        ScrollPanel scrollPanel = UiNode.EnumerateAllElements(dashboard.Root).OfType<ScrollPanel>().Single();
        scrollPanel.VerticalScrollBar.Id = "dashboard-test-scrollbar";
        Assert.That(scrollPanel.VerticalScrollBar.LocalStyle.TryGet(LayoutProperties.Width, out LayoutLength appGutter), Is.True);
        Assert.That(appGutter.Kind, Is.EqualTo(LayoutLengthKind.Pixels));
        var widerScrollbar = new StyleSheet(
        [
            new StyleRule("#dashboard-test-scrollbar",
                new StyleDeclaration<LayoutLength>(LayoutProperties.Width,
                    StyleValue<LayoutLength>.From(LayoutLength.Pixels(22))))
        ]);
        dashboard.Root.SetStyleSheets([.. dashboard.Root.StyleSheets, widerScrollbar]);

        using var host = new ManagedSampleWindow(dashboard.Root, 960, 600, UiFrameMode.GubbDrawn);
        Assert.That(host.Window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));

        UiElement header = table.Children.OfType<UiElement>().First();
        UiElement content = scrollPanel.Content.Children.OfType<UiElement>().Single();
        UiElement firstRow = content.Children.OfType<UiElement>().First();
        Label headerLastPrice = Descendants(header).OfType<Label>().Last();
        Label firstRowLastPrice = Descendants(firstRow).OfType<Label>().Last();
        LayoutBox barBox = Layout(host.Window, scrollPanel.VerticalScrollBar);
        LayoutBox headerPriceBox = Layout(host.Window, headerLastPrice);
        LayoutBox rowPriceBox = Layout(host.Window, firstRowLastPrice);

        Assert.Multiple(() =>
        {
            Assert.That(scrollPanel.VerticalScrollBar.Id, Is.EqualTo("dashboard-test-scrollbar"));
            Assert.That(barBox.BorderBox.Width, Is.EqualTo(appGutter.Value).Within(0.001),
                "The Dashboard owns a fixed gutter so an app stylesheet cannot move the last column away from its header.");
            Assert.That(headerPriceBox.BorderBox.Right, Is.EqualTo(rowPriceBox.BorderBox.Right).Within(0.001),
                "The header and data row must end at the same visible column edge when an app stylesheet targets the bar.");
        });
        host.CloseNormally();
    }

    private static void AssertInside(UiWindow window, UiElement element, int width, int height)
    {
        LayoutBox box = Layout(window, element);
        Assert.Multiple(() =>
        {
            Assert.That(box.BorderBox.Width, Is.GreaterThan(0), element.Id);
            Assert.That(box.BorderBox.Height, Is.GreaterThan(0), element.Id);
            Assert.That(box.BorderBox.X, Is.GreaterThanOrEqualTo(0), element.Id);
            Assert.That(box.BorderBox.Y, Is.GreaterThanOrEqualTo(0), element.Id);
            Assert.That(box.BorderBox.Right, Is.LessThanOrEqualTo(width), element.Id);
            Assert.That(box.BorderBox.Bottom, Is.LessThanOrEqualTo(height), element.Id);
        });
    }

    private static LayoutBox Layout(UiWindow window, UiElement element)
    {
        Assert.That(window.Content.Root.TryGetLayoutBounds(element, out LayoutBox box), Is.True,
            $"No committed host layout was published for '{element.Id ?? element.GetType().Name}'.");
        return box;
    }

    private static T Find<T>(UiNode node, string id) where T : UiElement =>
        Descendants(node).OfType<T>().Single(element => element.Id == id);

    private static IEnumerable<UiNode> Descendants(UiNode node)
    {
        yield return node;
        foreach (UiNode child in node.Children)
            foreach (UiNode descendant in Descendants(child)) yield return descendant;
    }

    private sealed class ManagedSampleWindow : IDisposable
    {
        private readonly ManagedNativeContext _native;
        private readonly UiContext _context;
        internal UiWindow Window { get; }

        internal ManagedSampleWindow(UiRoot root, int width, int height, UiFrameMode frame,
            int? minimumWidth = null, int? minimumHeight = null)
            : this(UiContent.Automatic(root), width, height, frame, minimumWidth, minimumHeight) { }

        internal ManagedSampleWindow(UiContent content, int width, int height, UiFrameMode frame,
            int? minimumWidth = null, int? minimumHeight = null)
        {
            _native = new ManagedNativeContext(width, height);
            var rendering = new UiRendering(new ManagedRenderFactory());
            _context = new UiContext(_native, rendering, new UiContextOptions(UiExitMode.Explicit));
            Window = _context.OpenWindow(content,
                new UiWindowOptions("sample layout", width, height, Frame: frame)
                {
                    MinimumContentWidth = minimumWidth,
                    MinimumContentHeight = minimumHeight
                });
        }

        public void Dispose()
        {
            Window.Dispose();
            _context.Dispose();
        }

        internal void CloseNormally()
        {
            int closed = 0;
            Window.Closed += (_, _) => closed++;
            Window.RequestClose();
            Assert.Multiple(() =>
            {
                Assert.That(Window.State, Is.EqualTo(UiWindowState.Closed));
                Assert.That(closed, Is.EqualTo(1));
            });
        }
    }

    private sealed class HoverRevealingHostedControl(UiElement overlay)
        : HostedVulkanControl(_ => { }, _ => { }, _ => { })
    {
        internal int HoverRevealCount { get; private set; }

        protected internal override void OnHoverChanged(bool hovered)
        {
            base.OnHoverChanged(hovered);
            if (!hovered || !overlay.LocalStyle.TryGet(LayoutProperties.Display, out LayoutDisplay display) ||
                display != LayoutDisplay.None) return;

            HoverRevealCount++;
            overlay.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        }
    }

    private sealed class ManagedNativeContext(int width, int height) : IUiNativeContext
    {
        public void Open(IUiNativeWindowClient window)
        {
            window.Initialise(new ManagedNativeWindow(width, height));
            window.Show();
        }
        public void Run(IUiNativeLoopClient context) => throw new InvalidOperationException("The fixture does not run a native loop.");
        public bool Wake() => true;
        public void RetainUntilProcessExit() => throw new NotSupportedException();
        public void Dispose() { }
    }

    private sealed class ManagedNativeWindow(int width, int height) : IUiNativeWindow
    {
        public WindowPostQueue Posts { get; } = new(() => true);
        public UiNativeTarget Target { get; } = new(UiNativeTargetKind.Win32, 1, 1);
        public UiGeometrySnapshot? ReadGeometry() => new(new WindowGeometry(new LogicalBounds(0, 0, width, height), 1),
            checked((uint)width), checked((uint)height), ContentPixelWidth: checked((uint)width), ContentPixelHeight: checked((uint)height));
        public void SetTitle(string title) { }
        public void Show() { }
        public void Invalidate() { }
        public void SetContinuousRendering(bool enabled) { }
        public void Destroy() { }
        public void CaptureCallbackError(Exception error) => throw error;
    }

    private sealed class ManagedBinding : IUiContentBinding
    {
        public void ValidateAttachment(Control control) { }
        public Control? ContinuousControl => null;
        public void ReleaseReservation() { }
    }

    private sealed class ManagedRenderFactory : IUiRenderFactory
    {
        public void Validate(UiNativeTargetKind kind, UiFrameMode frame) { }
        public void ValidatePreview(UiNativeTargetKind kind) { }
        public void ValidatePreviewCompatible(IUiRenderFactory parentFactory, UiNativeTargetKind kind) { }
        public IUiContentBinding PrepareContent(UiRoot root)
        {
            int matchCount = 0;
            Control? hosted = null;
            void Visit(UiNode node)
            {
                if (node is HostedVulkanControl or GdiPaintCanvasControl)
                {
                    matchCount++;
                    hosted ??= (Control)node;
                }
                foreach (UiNode child in node.Children) Visit(child);
            }

            Visit(root);
            if (matchCount > 1)
                throw new InvalidOperationException("The managed sample fixture supports one hosted canvas per window.");
            return hosted switch
            {
                HostedVulkanControl vulkan => vulkan.Reserve(),
                GdiPaintCanvasControl gdi => gdi.Reserve(),
                _ => new ManagedBinding()
            };
        }
        public IUiRenderSession Create(UiNativeTarget target, IUiContentBinding binding) => new ManagedRenderSession();
        public IUiDirectRenderSession CreateDirect(UiNativeTarget target) => throw new NotSupportedException();
        public IUiPreviewRenderSession CreatePreviewSession() => throw new NotSupportedException();
    }

    private sealed class ManagedRenderSession : IUiRenderSession
    {
        // This session lets the real host publish composition and layout; it does not claim renderer pixel parity.
        public PlainTextPreparer? PrepareText => null;
        public InlineTextPreparer? PrepareInline => null;
        public TextEditorGeometryPreparer? PrepareEditor => null;
        public TextBoxGeometryPreparer? PrepareTextBox => null;
        public TextContentMeasurer? MeasureText => static (text, _, size, _, _, _, _, _) =>
        {
            double advance = size * .56;
            double lineHeight = size * 1.2;
            double maximum = text.EnumerateRunes().Count() * advance;
            double minimum = text.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Select(word => word.EnumerateRunes().Count() * advance).DefaultIfEmpty(0).Max();
            return new TextContentMetrics(minimum, maximum, lineHeight);
        };
        public InlineTextMaxContentMeasurer? MeasureInlineMaxContent => null;
        public InlineTextIntrinsicMeasurer? MeasureInlineIntrinsic => null;
        public bool Draw(ICapturedDrawingFrame frame, ICapturedDrawingFrame? overlay, UiGeometrySnapshot geometry,
            UiNativePaintTarget? paintTarget) => true;
        public UiRetirementResult Retire() => new(UiRetirementState.Retired);
        public void Dispose() { }
    }
}
