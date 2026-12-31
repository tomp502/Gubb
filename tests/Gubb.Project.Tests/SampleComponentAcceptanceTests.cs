using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.CustomControls;
using Gubb.Drawing;
using Gubb.Hosting;
using Gubb.Layout;
using Gubb.Junction;
using Gubb.Rendering.Text;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
[NonParallelizable]
public sealed class SampleComponentAcceptanceTests
{
    private const BindingFlags InstanceMembers = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    [Test]
    public void Component_layout_html_form_keeps_populated_controls_inside_the_responsive_grid()
    {
        Assembly assembly = Assembly.Load("Gubb.SearchField.Consumer");
        Type formType = assembly.GetType("Gubb.SearchField.Consumer.ComponentLayoutForm", throwOnError: true)!;
        var form = (UiForm)Activator.CreateInstance(formType, InstanceMembers, binder: null, args: [], culture: null)!;
        AssertPopulatedComponentForm(form);
    }

    [Test]
    public void Component_layout_csharp_form_uses_the_same_styles_and_live_controls()
    {
        Assembly assembly = Assembly.Load("Gubb.SearchField.Consumer");
        Type formType = assembly.GetType("Gubb.SearchField.Consumer.ComponentLayoutCSharpForm", throwOnError: true)!;
        var form = (UiForm)Activator.CreateInstance(formType, InstanceMembers, binder: null, args: [], culture: null)!;
        AssertPopulatedComponentForm(form);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Junction_forms_keep_route_geometry_and_captured_input_on_the_displayed_view(bool useCSharp)
    {
        UiForm form = useCSharp ? new JunctionCSharpForm() : new JunctionForm();
        using var textPreparation = new PortableTextPreparation();
        ShippingBillingBindingAcceptanceTests.RunActualForm(form, window =>
        {
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            UiRoot root = window.Content.Root;
            UiInstance app = root.Children.OfType<UiInstance>().Single();
            JunctionControl junction = app.Find<JunctionControl>("junction")!;
            Button pause = app.Find<Button>("pause-resume")!;
            Label status = app.Find<Label>("selection-status")!;
            Assert.That(junction.IsPaused, Is.True);
            Assert.That(junction.SelectedService, Is.EqualTo(JunctionService.North));
            Assert.That(status.Text, Is.EqualTo("Selected: North service · Paused"));
            Assert.That(root.TryGetLayoutBounds(junction, out LayoutBox plotBounds), Is.True);

            CustomContentDrawingCapture initialCapture = CaptureJunctionContent(junction, plotBounds.ContentBox,
                textPreparation.PrepareTextBox);
            Assert.That(initialCapture.RequestsNextFrame, Is.False);
            CustomDrawTransformed initialPlot = initialCapture.Commands.ToArray().OfType<CustomDrawTransformed>().Single();
            CustomDrawPolyline[] initialRoutes = initialPlot.Commands.ToArray().OfType<CustomDrawPolyline>().ToArray();
            Assert.That(initialRoutes, Has.Length.EqualTo(2), "Separate strokes leave no connecting chord between branches.");
            LogicalPoint[] northPoints = initialRoutes[0].Line.Points.ToArray();
            LogicalPoint[] southPoints = initialRoutes[1].Line.Points.ToArray();
            Assert.That(northPoints, Has.Length.EqualTo(52));
            Assert.That(northPoints[25], Is.EqualTo(new LogicalPoint(50, 50)));
            Assert.That(northPoints[50], Is.EqualTo(new LogicalPoint(100, 0)));
            Assert.That(northPoints[51], Is.EqualTo(new LogicalPoint(125, -50)),
                "The adjoining straight segment leaves the quadratic along its tangent.");
            Assert.That(southPoints, Is.EqualTo(new[]
            {
                new LogicalPoint(100, 0), new LogicalPoint(160, 65)
            }));
            Assert.That(initialRoutes[0].Colour, Is.EqualTo(new RgbaColor(210, 95, 35, 255)));
            Assert.That(initialRoutes[1].Colour, Is.EqualTo(new RgbaColor(100, 115, 135, 230)));

            LogicalBounds south = CaptureRegion(junction, plotBounds.ContentBox, "train-south");
            double southX = plotBounds.ContentBox.X + south.X + south.Width / 2;
            double southY = plotBounds.ContentBox.Y + south.Y + south.Height / 2;
            window.HandleInput(coordinator => coordinator.PointerMoved(southX, southY));
            window.HandleInput(coordinator => coordinator.PointerPressed(southX, southY));
            window.HandleInput(coordinator => coordinator.CancelInput());
            window.HandleInput(coordinator => coordinator.PointerReleased(southX + 20, southY + 9));
            Assert.That(junction.SelectedService, Is.EqualTo(JunctionService.North),
                "Releasing a cancelled press on the unselected South train does not select it.");
            Assert.That(status.Text, Is.EqualTo("Selected: North service · Paused"));
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            LogicalBounds southAfterCancellation = CaptureRegion(junction, plotBounds.ContentBox, "train-south");
            Assert.That(southAfterCancellation.X + southAfterCancellation.Width / 2,
                Is.EqualTo(south.X + south.Width / 2).Within(0.01),
                "Releasing a cancelled press does not pan the South train horizontally.");
            Assert.That(southAfterCancellation.Y + southAfterCancellation.Height / 2,
                Is.EqualTo(south.Y + south.Height / 2).Within(0.01),
                "Releasing a cancelled press does not pan the South train vertically.");

            window.HandleInput(coordinator => coordinator.PointerMoved(southX, southY));
            window.HandleInput(coordinator => coordinator.PointerPressed(southX, southY));
            window.HandleInput(coordinator => coordinator.CancelInput());
            window.HandleInput(coordinator => coordinator.PointerReleased(southX, southY));
            Assert.That(junction.SelectedService, Is.EqualTo(JunctionService.North),
                "Releasing a cancelled click on the unselected South train does not select it.");
            Assert.That(status.Text, Is.EqualTo("Selected: North service · Paused"));

            window.HandleInput(coordinator => coordinator.PointerMoved(southX, southY));
            window.HandleInput(coordinator => coordinator.PointerPressed(southX, southY));
            window.HandleInput(coordinator => coordinator.PointerReleased(southX, southY));
            Assert.That(junction.SelectedService, Is.EqualTo(JunctionService.South));
            Assert.That(status.Text, Is.EqualTo("Selected: South service · Paused"));
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));

            CustomDrawTransformed selectedPlot = CaptureJunctionContent(junction, plotBounds.ContentBox,
                textPreparation.PrepareTextBox).Commands.ToArray().OfType<CustomDrawTransformed>().Single();
            CustomDrawPolyline[] selectedRoutes = selectedPlot.Commands.ToArray().OfType<CustomDrawPolyline>().ToArray();
            Assert.That(selectedRoutes[0].Colour, Is.EqualTo(new RgbaColor(100, 115, 135, 230)));
            Assert.That(selectedRoutes[1].Colour, Is.EqualTo(new RgbaColor(210, 95, 35, 255)));
            Assert.That(initialPlot.Transform, Is.Not.EqualTo(selectedPlot.Transform));
            Assert.That(initialRoutes[0].Colour, Is.EqualTo(new RgbaColor(210, 95, 35, 255)),
                "Changing selection does not mutate an earlier drawing capture.");
            DrawingTransform selectedTransform = selectedPlot.Transform;

            LogicalPoint anchor = new(plotBounds.ContentBox.Width * 0.7, plotBounds.ContentBox.Height * 0.35);
            Assert.That(selectedPlot.Transform.TryInverse(out DrawingTransform beforeZoomInverse), Is.True);
            LogicalPoint worldAnchor = beforeZoomInverse.Map(anchor);
            double anchorX = plotBounds.ContentBox.X + anchor.X;
            double anchorY = plotBounds.ContentBox.Y + anchor.Y;
            window.HandleInput(coordinator => coordinator.PointerWheel(anchorX, anchorY, 0, -1));
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            CustomDrawTransformed zoomedPlot = CaptureJunctionContent(junction, plotBounds.ContentBox,
                textPreparation.PrepareTextBox).Commands.ToArray().OfType<CustomDrawTransformed>().Single();
            Assert.That(zoomedPlot.Transform, Is.Not.EqualTo(selectedTransform));
            Assert.That(zoomedPlot.Transform.TryInverse(out DrawingTransform afterZoomInverse), Is.True);
            LogicalPoint worldAnchorAfterZoom = afterZoomInverse.Map(anchor);
            Assert.That(worldAnchorAfterZoom.X, Is.EqualTo(worldAnchor.X).Within(0.001));
            Assert.That(worldAnchorAfterZoom.Y, Is.EqualTo(worldAnchor.Y).Within(0.001));
            Assert.That(selectedPlot.Transform, Is.EqualTo(selectedTransform),
                "Zoom does not change the captured earlier transform.");

            LogicalBounds currentSouth = CaptureRegion(junction, plotBounds.ContentBox, "train-south");
            double pressX = plotBounds.ContentBox.X + currentSouth.X + currentSouth.Width / 2;
            double pressY = plotBounds.ContentBox.Y + currentSouth.Y + currentSouth.Height / 2;
            window.HandleInput(coordinator => coordinator.PointerMoved(pressX, pressY));
            window.HandleInput(coordinator => coordinator.PointerPressed(pressX, pressY));
            window.HandleInput(coordinator => coordinator.PointerMoved(pressX + 20, pressY + 9));
            window.HandleInput(coordinator => coordinator.PointerReleased(pressX + 20, pressY + 9));
            Assert.That(junction.SelectedService, Is.EqualTo(JunctionService.South),
                "A captured pan does not select the train on release.");
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            LogicalBounds pannedSouth = CaptureRegion(junction, plotBounds.ContentBox, "train-south");
            Assert.That(pannedSouth.X + pannedSouth.Width / 2 - (currentSouth.X + currentSouth.Width / 2),
                Is.EqualTo(20).Within(0.01));
            Assert.That(pannedSouth.Y + pannedSouth.Height / 2 - (currentSouth.Y + currentSouth.Height / 2),
                Is.EqualTo(9).Within(0.01));

            LogicalBounds currentNorth = CaptureRegion(junction, plotBounds.ContentBox, "train-north");
            double northX = plotBounds.ContentBox.X + currentNorth.X + currentNorth.Width / 2;
            double northY = plotBounds.ContentBox.Y + currentNorth.Y + currentNorth.Height / 2;
            window.HandleInput(coordinator => coordinator.PointerMoved(northX, northY));
            window.HandleInput(coordinator => coordinator.PointerPressed(northX, northY));
            window.HandleInput(coordinator => coordinator.PointerReleased(northX, northY));
            Assert.That(junction.SelectedService, Is.EqualTo(JunctionService.North));
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));

            LogicalBounds unselectedSouth = CaptureRegion(junction, plotBounds.ContentBox, "train-south");
            double releaseStartX = plotBounds.ContentBox.X + unselectedSouth.X + unselectedSouth.Width / 2;
            double releaseStartY = plotBounds.ContentBox.Y + unselectedSouth.Y + unselectedSouth.Height / 2;
            window.HandleInput(coordinator => coordinator.PointerMoved(releaseStartX, releaseStartY));
            window.HandleInput(coordinator => coordinator.PointerPressed(releaseStartX, releaseStartY));
            window.HandleInput(coordinator => coordinator.PointerReleased(releaseStartX + 20, releaseStartY + 9));
            Assert.That(junction.SelectedService, Is.EqualTo(JunctionService.North),
                "A release beyond the pan threshold does not select the unselected train without a move event.");
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            LogicalBounds releasePannedSouth = CaptureRegion(junction, plotBounds.ContentBox, "train-south");
            Assert.That(releasePannedSouth.X + releasePannedSouth.Width / 2 -
                (unselectedSouth.X + unselectedSouth.Width / 2), Is.EqualTo(20).Within(0.01));
            Assert.That(releasePannedSouth.Y + releasePannedSouth.Height / 2 -
                (unselectedSouth.Y + unselectedSouth.Height / 2), Is.EqualTo(9).Within(0.01));

            double followX = plotBounds.ContentBox.X + releasePannedSouth.X + releasePannedSouth.Width / 2;
            double followY = plotBounds.ContentBox.Y + releasePannedSouth.Y + releasePannedSouth.Height / 2;
            window.HandleInput(coordinator => coordinator.PointerMoved(followX, followY));
            window.HandleInput(coordinator => coordinator.PointerPressed(followX, followY));
            window.HandleInput(coordinator => coordinator.PointerReleased(followX, followY));
            Assert.That(junction.SelectedService, Is.EqualTo(JunctionService.South));
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            LogicalBounds followingSouth = CaptureRegion(junction, plotBounds.ContentBox, "train-south");
            Assert.That(followingSouth.X + followingSouth.Width / 2,
                Is.EqualTo(plotBounds.ContentBox.Width / 2).Within(0.01));
            Assert.That(followingSouth.Y + followingSouth.Height / 2,
                Is.EqualTo(plotBounds.ContentBox.Height / 2).Within(0.01));

            Assert.That(root.TryGetLayoutBounds(pause, out LayoutBox pauseBounds), Is.True);
            double pauseX = pauseBounds.BorderBox.X + pauseBounds.BorderBox.Width / 2;
            double pauseY = pauseBounds.BorderBox.Y + pauseBounds.BorderBox.Height / 2;
            window.HandleInput(coordinator => coordinator.PointerMoved(pauseX, pauseY));
            window.HandleInput(coordinator => coordinator.PointerPressed(pauseX, pauseY));
            window.HandleInput(coordinator => coordinator.PointerReleased(pauseX, pauseY));
            Assert.That(junction.IsPaused, Is.False);
            Assert.That(pause.Caption, Is.EqualTo("Pause"));

            long runningTimestamp = Stopwatch.GetTimestamp();
            CustomContentDrawingCapture runningNow = CaptureJunctionContent(junction, plotBounds.ContentBox,
                textPreparation.PrepareTextBox, runningTimestamp);
            LogicalBounds widerPlot = new(0, 0, plotBounds.ContentBox.Width + 40, plotBounds.ContentBox.Height);
            CustomContentDrawingCapture runningLater = CaptureJunctionContent(junction, widerPlot,
                textPreparation.PrepareTextBox, runningTimestamp + Stopwatch.Frequency);
            Assert.That(runningNow.RequestsNextFrame, Is.True);
            Assert.That(runningLater.RequestsNextFrame, Is.True);
            CustomDrawTransformed movingNow = runningNow.Commands.ToArray().OfType<CustomDrawTransformed>().Single();
            CustomDrawTransformed movingLater = runningLater.Commands.ToArray().OfType<CustomDrawTransformed>().Single();
            LogicalPoint trainNow = TrainCentre(movingNow, JunctionService.South);
            LogicalPoint trainLater = TrainCentre(movingLater, JunctionService.South);
            Assert.That(trainLater, Is.Not.EqualTo(trainNow), "The selected service advances over one second.");
            AssertCentred(movingNow.Transform.Map(trainNow), plotBounds.ContentBox);
            AssertCentred(movingLater.Transform.Map(trainLater), widerPlot);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));

            window.HandleInput(coordinator => coordinator.PointerMoved(pauseX, pauseY));
            window.HandleInput(coordinator => coordinator.PointerPressed(pauseX, pauseY));
            window.HandleInput(coordinator => coordinator.PointerReleased(pauseX, pauseY));
            Assert.That(junction.IsPaused, Is.True);
            Assert.That(pause.Caption, Is.EqualTo("Resume"));
            long pausedTimestamp = Stopwatch.GetTimestamp();
            CustomContentDrawingCapture pausedNow = CaptureJunctionContent(junction, plotBounds.ContentBox,
                textPreparation.PrepareTextBox, pausedTimestamp);
            CustomContentDrawingCapture pausedLater = CaptureJunctionContent(junction, plotBounds.ContentBox,
                textPreparation.PrepareTextBox, pausedTimestamp + Stopwatch.Frequency);
            Assert.That(pausedNow.RequestsNextFrame, Is.False);
            Assert.That(pausedLater.RequestsNextFrame, Is.False);
            CustomDrawTransformed pausedPlot = pausedNow.Commands.ToArray().OfType<CustomDrawTransformed>().Single();
            CustomDrawTransformed laterPausedPlot = pausedLater.Commands.ToArray().OfType<CustomDrawTransformed>().Single();
            Assert.That(TrainCentre(laterPausedPlot, JunctionService.South), Is.EqualTo(TrainCentre(pausedPlot,
                JunctionService.South)), "Pause freezes the position even at a later presentation timestamp.");
            AssertCentred(pausedPlot.Transform.Map(TrainCentre(pausedPlot, JunctionService.South)), plotBounds.ContentBox);

            window.HandleInput(coordinator => coordinator.PointerWheel(
                plotBounds.ContentBox.X + plotBounds.ContentBox.Width / 2,
                plotBounds.ContentBox.Y + plotBounds.ContentBox.Height / 2, 0, -4));
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            CustomDrawTransformed halfScalePlot = CaptureJunctionContent(junction, plotBounds.ContentBox,
                textPreparation.PrepareTextBox).Commands.ToArray().OfType<CustomDrawTransformed>().Single();
            Assert.That(TransformScale(halfScalePlot.Transform), Is.EqualTo(0.5).Within(0.001));
            AssertCaptionsOutsideMarkers(junction, plotBounds.ContentBox, textPreparation.PrepareTextBox);

            for (int step = 0; step < 4; step++)
                window.HandleInput(coordinator => coordinator.PointerWheel(
                    plotBounds.ContentBox.X + plotBounds.ContentBox.Width / 2,
                    plotBounds.ContentBox.Y + plotBounds.ContentBox.Height / 2, 0, 4));
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            CustomDrawTransformed maxScalePlot = CaptureJunctionContent(junction, plotBounds.ContentBox,
                textPreparation.PrepareTextBox).Commands.ToArray().OfType<CustomDrawTransformed>().Single();
            Assert.That(TransformScale(maxScalePlot.Transform), Is.EqualTo(8).Within(0.001));
            AssertCaptionsOutsideMarkers(junction, plotBounds.ContentBox, textPreparation.PrepareTextBox);
            AssertNorthCurveChordDeviation(maxScalePlot, initialRoutes[0].Line);
        }, prepareTextGeometry: true);
    }

    [Test]
    public void TagEditor_rejects_oversized_pasted_tags_without_losing_the_draft()
    {
        using var root = new UiRoot();
        var tagEditor = new TagEditor();
        root.AddChild(tagEditor);
        using var coordinator = new ControlCoordinator(root, static () => { });
        TextBox entry = UiNode.EnumerateAllElements(tagEditor).OfType<TextBox>().Single();
        Button add = UiNode.EnumerateAllElements(tagEditor).OfType<Button>()
            .Single(button => button.Id == "add-tag");
        string accepted = new string('a', 4094) + "\U0001F642";
        string oversized = new string('b', 4095) + "\U0001F642";

        Assert.That(entry.HandleKey(EditorKey.Paste, false, false, () => accepted), Is.True);
        add.DispatchClick();
        Assert.That(entry.Text, Is.Empty);
        Assert.That(tagEditor.Tags, Is.EqualTo([accepted]));

        Assert.That(entry.HandleKey(EditorKey.Paste, false, false, () => oversized), Is.True);
        Assert.That(entry.Text, Is.EqualTo(oversized));
        add.DispatchClick();
        Assert.That(entry.Text, Is.EqualTo(oversized));
        Assert.That(tagEditor.Tags, Is.EqualTo([accepted]));
        Assert.That(tagEditor.AddTag(oversized), Is.False);
        Assert.That(tagEditor.Tags, Is.EqualTo([accepted]));

        string corrected = new string('c', 4095);
        entry.Text = corrected;
        add.DispatchClick();
        Assert.That(entry.Text, Is.Empty);
        Assert.That(tagEditor.Tags, Is.EqualTo([accepted, corrected]));
    }

    [Test]
    public void Rating_component_parameters_apply_the_maximum_before_score_and_reject_invalid_values()
    {
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault().RegisterComponent(RatingControl.ComponentRegistration);

        using (PreparedUi defaults = CompiledUiLoader.Prepare(Gubb.Html.HtmlUiCompiler.Compile(
                   "<div><div id=\"rating\" gubb-component=\"example.rating\"></div></div>"), registry: registry))
        {
            RatingControl rating = defaults.Instance.Find<RatingControl>("rating")!;
            Assert.That((rating.Maximum, rating.Score), Is.EqualTo((5, 0)));
        }

        using (PreparedUi authored = CompiledUiLoader.Prepare(Gubb.Html.HtmlUiCompiler.Compile(
                   "<div><div id=\"rating\" gubb-component=\"example.rating\" maximum=\"7\" score=\"6\"></div></div>"),
                   registry: registry))
        {
            RatingControl rating = authored.Instance.Find<RatingControl>("rating")!;
            Assert.That((rating.Maximum, rating.Score), Is.EqualTo((7, 6)));
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => CompiledUiLoader.Prepare(Gubb.Html.HtmlUiCompiler.Compile(
            "<div><div id=\"rating\" gubb-component=\"example.rating\" maximum=\"0\"></div></div>"),
            registry: registry));
        Assert.Throws<ArgumentOutOfRangeException>(() => CompiledUiLoader.Prepare(Gubb.Html.HtmlUiCompiler.Compile(
            "<div><div id=\"rating\" gubb-component=\"example.rating\" maximum=\"7\" score=\"8\"></div></div>"),
            registry: registry));
        Assert.Throws<InvalidDataException>(() => CompiledUiLoader.Prepare(Gubb.Html.HtmlUiCompiler.Compile(
            "<div><div id=\"rating\" gubb-component=\"example.rating\" score=\"\"></div></div>"),
            registry: registry));
    }

    [Test]
    public void Rating_hover_and_click_follow_horizontal_scroll_under_stationary_pointer()
    {
        using var root = new UiRoot();
        var viewport = new UiElement { Tag = "div" };
        viewport.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        viewport.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        viewport.LocalStyle.Set(LayoutProperties.OverflowX, OverflowMode.Auto);
        viewport.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        var content = new UiElement { Tag = "div" };
        content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        content.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(136));
        var rating = new RatingControl { Maximum = 5, Score = 1 };
        rating.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        rating.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(136));
        rating.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        content.AddChild(rating);
        viewport.AddChild(content);
        root.AddChild(viewport);
        root.SetStyleSheets([new StyleSheet([
            new StyleRule("div", new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
                StyleValue<RgbaColor?>.From(new RgbaColor(20, 30, 40, 255))))])]);
        using var coordinator = new ControlCoordinator(root, static () => { });
        var hostViewport = new LogicalBounds(0, 0, 64, 40);
        coordinator.SetKeyboardFocus(true);
        coordinator.Update(hostViewport);
        Assert.That(coordinator.SetKeyboardTarget(rating), Is.True);

        const double pointerX = 40;
        const double pointerY = 12;
        int FilledStars()
        {
            var context = new ControlDrawingCaptureContext(ContentBounds: new LogicalBounds(0, 0, 136, 24));
            var drawing = (CustomControlDrawing)rating.CaptureDrawing(context);
            return drawing.Commands.ToArray().OfType<CustomDrawImage>()
                .Count(star => star.Image.Foreground == new RgbaColor(183, 121, 31, 255));
        }

        coordinator.PointerMoved(pointerX, pointerY);
        coordinator.Update(hostViewport);
        Assert.That(rating.IsHovered, Is.True);
        Assert.That(FilledStars(), Is.EqualTo(2),
            "The initial stationary point previews the second star.");

        long fullCalculations = coordinator.FullBlockCalculationCount;
        viewport.ScrollTo(24, 0);
        coordinator.Update(hostViewport);

        Assert.That(viewport.ScrollOffsetX, Is.EqualTo(24));
        Assert.That(coordinator.FullBlockCalculationCount, Is.EqualTo(fullCalculations),
            "A settled horizontal scroll should reuse the prior layout.");
        Assert.That(rating.IsHovered, Is.True, "The pointer stays over the same Rating control while its content moves beneath it.");
        Assert.That(FilledStars(), Is.EqualTo(3),
            "The unchanged pointer previews the third star after horizontal scrolling.");
        int scoreChanges = 0;
        rating.ScoreChanged += (_, _) => scoreChanges++;
        Assert.That(coordinator.PointerPressed(pointerX, pointerY), Is.True);
        coordinator.PointerReleased(pointerX, pointerY);

        Assert.That(rating.Score, Is.EqualTo(3), "The click uses the star under the stationary pointer after scrolling.");
        Assert.That(scoreChanges, Is.EqualTo(1));
    }

    [Test]
    public void SettingsSection_components_apply_each_default_and_override_in_source_order()
    {
        const string source = """
            <div>
              <div id="default-before" gubb-component="example.settings-section"></div>
              <div id="account" gubb-component="example.settings-section" caption="Account"></div>
              <div id="empty" gubb-component="example.settings-section" caption=""></div>
              <div id="default-after" gubb-component="example.settings-section"></div>
            </div>
            """;
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault()
            .RegisterComponent(SettingsSection.ComponentRegistration);
        using PreparedUi prepared = CompiledUiLoader.Prepare(Gubb.Html.HtmlUiCompiler.Compile(source), registry: registry);

        SettingsSection[] sections = [
            prepared.Instance.Find<SettingsSection>("default-before")!,
            prepared.Instance.Find<SettingsSection>("account")!,
            prepared.Instance.Find<SettingsSection>("empty")!,
            prepared.Instance.Find<SettingsSection>("default-after")!
        ];

        Assert.That(sections.Select(section => section.Caption), Is.EqualTo(["Settings", "Account", "", "Settings"]));
        Assert.That(sections.Distinct(ReferenceEqualityComparer.Instance).Count(), Is.EqualTo(4));
        Assert.That(sections.Select(section => section.Content).Distinct(ReferenceEqualityComparer.Instance).Count(), Is.EqualTo(4));
    }

    [Test]
    public void Registered_component_sheets_are_attached_only_when_the_factory_creates_a_component()
    {
        var sheet = new StyleSheet([new StyleRule(".registered-child",
            new StyleDeclaration<LayoutLength>(LayoutProperties.Width,
                StyleValue<LayoutLength>.From(LayoutLength.Pixels(44))))]);
        var registry = CompiledUiRegistry.CreateDefault().RegisterComponent(
            new CompiledComponentRegistration("test.registered-style", static () => CreateRegisteredStyleComponent(), [sheet, sheet]));
        var resolver = new StyleResolver();

        using (PreparedUi unused = CompiledUiLoader.Prepare(Gubb.Html.HtmlUiCompiler.Compile(
                   "<div><label id='plain' class='registered-child'></label></div>"), registry: registry))
        using (var root = new UiRoot())
        {
            root.AddChild(unused.Instance);
            Assert.That(resolver.Update(root, 320), Is.True);
            Assert.That(unused.Instance.Find<UiElement>("plain")!.TryGetEffectiveStyle(
                LayoutProperties.Width, out EffectiveStyle<LayoutLength> width), Is.True);
            Assert.That(width.Value.Kind, Is.EqualTo(LayoutLengthKind.Auto));
        }

        using (PreparedUi used = CompiledUiLoader.Prepare(Gubb.Html.HtmlUiCompiler.Compile(
                   "<div><label id='outside' class='registered-child'></label><div id='registered' gubb-component='test.registered-style'></div></div>"), registry: registry))
        using (var root = new UiRoot())
        {
            root.AddChild(used.Instance);
            Assert.That(resolver.Update(root, 320), Is.True);
            UiElement registeredChild = UiNode.EnumerateAllElements(used.Instance)
                .Single(element => element.HasClass("registered-child") && element.Id is null);
            Assert.That(registeredChild.TryGetEffectiveStyle(
                LayoutProperties.Width, out EffectiveStyle<LayoutLength> width), Is.True);
            Assert.That(width.Value.Kind, Is.EqualTo(LayoutLengthKind.Pixels));
            Assert.That(width.Value.Value, Is.EqualTo(44));
            Assert.That(width.Source.RuleOrder, Is.Zero,
                "A repeated registration sheet must not add a second copy of its only rule.");
            Assert.That(used.Instance.Find<UiElement>("outside")!.TryGetEffectiveStyle(
                LayoutProperties.Width, out EffectiveStyle<LayoutLength> outsideWidth), Is.True);
            Assert.That(outsideWidth.Value.Kind, Is.EqualTo(LayoutLengthKind.Auto));
        }
    }

    [Test]
    public void Rating_descriptor_binding_stops_updating_both_sides_after_disposal()
    {
        var rating = new RatingControl { Maximum = 7 };
        var model = new RatingBindingModel { Score = 3 };
        IDisposable binding = UiBinding.BindTwoWay(rating, RatingControl.ScoreProperty, model, nameof(model.Score),
            static source => source.Score, static (source, value) => source.Score = value);

        Assert.That(rating.Score, Is.EqualTo(3));
        rating.Score = 4;
        Assert.That(model.Score, Is.EqualTo(4));

        binding.Dispose();
        rating.Score = 5;
        Assert.That(model.Score, Is.EqualTo(4));
        model.Score = 6;
        Assert.That(rating.Score, Is.EqualTo(5));
    }

    [Test]
    public void SearchField_consumer_hosts_two_independent_components_and_indicator_through_close()
    {
        Assembly assembly = Assembly.Load("Gubb.SearchField.Consumer");
        Type formType = assembly.GetType("Gubb.SearchField.Consumer.SearchFieldForm", throwOnError: true)!;
        var form = (UiForm)Activator.CreateInstance(formType, InstanceMembers, binder: null, args: [], culture: null)!;

        ShippingBillingBindingAcceptanceTests.RunActualForm(form, window =>
        {
            UiRoot content = window.Content.Root;
            UiInstance root = content.Children.OfType<UiInstance>().Single();
            UiElement shipping = root.FindAll<UiElement>("shipping-search").Single();
            UiElement orders = root.FindAll<UiElement>("orders-search").Single();
            UiElement indicator = root.FindAll<UiElement>("indicator").Single();
            Label result = root.Find<Label>("result")!;
            Label indicatorState = root.Find<Label>("indicator-state")!;

            AssertPlaced(content, shipping);
            AssertPlaced(content, orders);
            AssertPlaced(content, indicator);

            Assert.That(ReadQuery(shipping), Is.EqualTo("Contoso delivery"));
            Assert.That(ReadQuery(orders), Is.EqualTo("Open orders"));
            Assert.That(indicatorState.Text, Is.EqualTo("Indicator is off"));

            WriteQuery(shipping, "ORD-42");
            WriteQuery(orders, "INV-7");
            Assert.That(ReadQuery(shipping), Is.EqualTo("ORD-42"));
            Assert.That(ReadQuery(orders), Is.EqualTo("INV-7"));

            DispatchComponentButton(shipping, "submit");
            Assert.That(result.Text, Is.EqualTo("Shipping search submitted."));
            DispatchComponentButton(orders, "submit");
            Assert.That(result.Text, Is.EqualTo("Order search submitted."));
            DispatchComponentButton(shipping, "previous");
            Assert.That(result.Text, Is.EqualTo("Previous shipping result"));
            DispatchComponentButton(orders, "previous");
            Assert.That(result.Text, Is.EqualTo("Previous order result"));
            DispatchComponentButton(shipping, "next");
            Assert.That(result.Text, Is.EqualTo("Next shipping result"));
            DispatchComponentButton(orders, "next");
            Assert.That(result.Text, Is.EqualTo("Next order result"));

            DispatchCustomActivation(indicator);
            Assert.That(indicatorState.Text, Is.EqualTo("Indicator is on"));
            DispatchCustomActivation(indicator);
            Assert.That(indicatorState.Text, Is.EqualTo("Indicator is off"));

            window.RequestClose();
            Assert.That(shipping.IsDisposed, Is.True);
            Assert.That(orders.IsDisposed, Is.True);
            Assert.That(indicator.IsDisposed, Is.True);
            Assert.That(result.IsDisposed, Is.True);
        });
    }

    [Test]
    public void SearchField_viewport_editor_opens_inside_its_panel_with_the_save_button_visible()
    {
        Assembly assembly = Assembly.Load("Gubb.SearchField.Consumer");
        Type formType = assembly.GetType("Gubb.SearchField.Consumer.SearchFieldForm", throwOnError: true)!;
        var form = (UiForm)Activator.CreateInstance(formType, InstanceMembers, binder: null, args: [true], culture: null)!;

        ShippingBillingBindingAcceptanceTests.RunActualForm(form, window =>
        {
            window.PaintWithOutcome();
            UiRoot content = window.Content.Root;
            UiInstance root = content.Children.OfType<UiInstance>().Single();
            UiElement panel = root.Children.OfType<UiElement>().Single(element => element.Tag == "section");
            TextEditor editor = UiNode.EnumerateAllElements(panel).OfType<TextEditor>().Single();
            Button save = UiNode.EnumerateAllElements(panel).OfType<Button>().Single();

            AssertPlaced(content, editor);
            AssertPlaced(content, save);
            Assert.That(editor.IsDisposed, Is.False);
            Assert.That(save.IsDisposed, Is.False);
            Assert.That(window.Coordinator!.TryGetDisplayBounds(editor, out LogicalBounds editorBounds), Is.True);
            Assert.That(window.Coordinator.TryGetDisplayBounds(panel, out LogicalBounds panelBounds), Is.True);
            Assert.That(editorBounds.Width, Is.GreaterThan(0));
            Assert.That(editorBounds.Height, Is.GreaterThan(0));
            Assert.That(window.Coordinator.TryGetDisplayBounds(save, out LogicalBounds saveBounds), Is.True);
            Assert.That(saveBounds.Height, Is.GreaterThan(0));
            Assert.That(editorBounds.X, Is.GreaterThanOrEqualTo(panelBounds.X));
            Assert.That(editorBounds.Right, Is.LessThanOrEqualTo(panelBounds.Right));
            Assert.That(editorBounds.Y, Is.GreaterThanOrEqualTo(panelBounds.Y));
            Assert.That(saveBounds.Right, Is.LessThanOrEqualTo(panelBounds.Right));
            Assert.That(saveBounds.Bottom, Is.LessThanOrEqualTo(panelBounds.Bottom));
            Assert.That(editorBounds.Bottom, Is.LessThanOrEqualTo(saveBounds.Y + 0.01));

            window.RequestClose();
            Assert.That(editor.IsDisposed, Is.True);
            Assert.That(save.IsDisposed, Is.True);
        }, prepareTextGeometry: true);
    }

    [Test]
    public void IndicatorButtonUsesNormalEnterActivationAndDoesNotRestoreSupersededFocus()
    {
        var indicator = new IndicatorButton();
        var peer = new Button("peer") { IsTabStop = true };
        Place(indicator, 0, 0, 40, 32);
        Place(peer, 50, 0, 60, 32);
        var root = new UiRoot();
        root.AddChild(indicator);
        root.AddChild(peer);
        var coordinator = new ControlCoordinator(root, static () => { });
        using (coordinator)
        {
            coordinator.SetKeyboardFocus(true);
            coordinator.Update(new LogicalBounds(0, 0, 140, 48));
            Assert.That(coordinator.SetKeyboardTarget(indicator), Is.True);
            int activations = 0;
            indicator.Activated += (_, _) => activations++;
            Assert.That(coordinator.HandleFocusedKey(EditorKey.Enter, repeat: false, shift: false,
                control: false, alt: false, super: false, shortcut: false), Is.True);
            Assert.That(indicator.IsOn, Is.True);
            Assert.That(activations, Is.EqualTo(1));

            Assert.That(coordinator.HandleFocusedKey(EditorKey.Enter, repeat: true, shift: false,
                control: false, alt: false, super: false, shortcut: false), Is.True);
            Assert.That(indicator.IsOn, Is.True);
            Assert.That(activations, Is.EqualTo(1));

            foreach (var modifiers in new[]
            {
                (Shift: true, Control: false, Alt: false, Super: false),
                (Shift: false, Control: true, Alt: false, Super: false),
                (Shift: false, Control: false, Alt: true, Super: false),
                (Shift: false, Control: false, Alt: false, Super: true)
            })
            {
                Assert.That(coordinator.HandleFocusedKey(EditorKey.Enter, repeat: false,
                    shift: modifiers.Shift, control: modifiers.Control, alt: modifiers.Alt,
                    super: modifiers.Super, shortcut: false), Is.False);
                Assert.That(indicator.IsOn, Is.True);
                Assert.That(activations, Is.EqualTo(1));
            }

            int focusChangingActivations = 0;
            indicator.Activated += (_, _) =>
            {
                focusChangingActivations++;
                Assert.That(coordinator.SetKeyboardTarget(peer), Is.True);
            };
            Assert.That(coordinator.HandleFocusedKey(EditorKey.Enter, repeat: false, shift: false,
                control: false, alt: false, super: false, shortcut: false), Is.True);
            Assert.That(indicator.IsOn, Is.False);
            Assert.That(activations, Is.EqualTo(2));
            Assert.That(focusChangingActivations, Is.EqualTo(1));
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(peer));

            indicator.IsEnabled = false;
            Assert.That(coordinator.SetKeyboardTarget(indicator), Is.False);
            Assert.That(coordinator.HandleFocusedKey(EditorKey.Enter, repeat: false, shift: false,
                control: false, alt: false, super: false, shortcut: false), Is.False);
            Assert.That(indicator.IsOn, Is.False);
            Assert.That(activations, Is.EqualTo(2));

            indicator.IsEnabled = true;
            Assert.That(root.RemoveChild(indicator), Is.True);
            Assert.That(coordinator.SetKeyboardTarget(indicator), Is.False);
            Assert.That(coordinator.HandleFocusedKey(EditorKey.Enter, repeat: false, shift: false,
                control: false, alt: false, super: false, shortcut: false), Is.False);
            Assert.That(indicator.IsOn, Is.False);
            Assert.That(activations, Is.EqualTo(2));
        }
    }

    [Test]
    public void External_derived_button_and_editor_factories_keep_authored_kind_metadata_and_events()
    {
        Assembly assembly = Assembly.Load("Gubb.CustomControls");
        Type factoriesType = assembly.GetType("Gubb.CustomControls.ControlExtensionFactories", throwOnError: true)!;
        MethodInfo register = factoriesType.GetMethod("Register", BindingFlags.Public | BindingFlags.Static)!;
        var registry = CompiledUiRegistry.CreateDefault();
        Assert.That(register.Invoke(null, [registry]), Is.SameAs(registry));
        int supersededFactoryCalls = 0;
        registry.UseControlFactory<SupersededButton>("button", _ =>
        {
            supersededFactoryCalls++;
            return new SupersededButton();
        });
        Assert.That(register.Invoke(null, [registry]), Is.SameAs(registry),
            "Register assigns its button factory after the temporary replacement.");

        var description = new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", tag: "form",
                content: [CompiledContent.Child(1), CompiledContent.Child(2), CompiledContent.Child(3)]),
            new CompiledNodeDefinition("button", id: "save", tag: "button", classes: ["primary"],
                content: [CompiledContent.TextRun("Save")], events: [new("Click", "save-click")]),
            new CompiledNodeDefinition("button", id: "cancel", tag: "button",
                content: [CompiledContent.TextRun("Cancel")]),
            new CompiledNodeDefinition("textarea", id: "notes", tag: "textarea",
                properties: [new("text", CompiledValue.From("draft")), new("word-wrap", CompiledValue.From(true))])
        ]);
        var eventOrder = new List<string>();
        using PreparedUi prepared = CompiledUiLoader.Prepare(description,
            new Dictionary<string, EventHandler>
            {
                ["save-click"] = (_, _) => eventOrder.Add("authored-click")
            }, registry);
        Assert.That(supersededFactoryCalls, Is.Zero,
            "The later button registration replaces the earlier factory for every matching node.");

        Button save = prepared.Instance.Find<Button>("save")!;
        Button cancel = prepared.Instance.Find<Button>("cancel")!;
        TextEditor editor = prepared.Instance.Find<TextEditor>("notes")!;
        Assert.That(save.GetType().FullName, Is.EqualTo("Gubb.CustomControls.NotifyingButton"));
        Assert.That(cancel.GetType(), Is.EqualTo(save.GetType()));
        Assert.That(cancel, Is.Not.SameAs(save), "Each authored node receives a fresh derived control.");
        Assert.That(save.TestingControlKind, Is.EqualTo("Button"),
            "Typed automation retains the registered stock kind for a derived Button.");
        Assert.That(editor.GetType().FullName, Is.EqualTo("Gubb.CustomControls.ViewportLabelEditor"));
        Assert.That(editor.TestingControlKind, Is.EqualTo("TextEditor"));
        Assert.That((save.Id, save.Tag, save.Classes.Single(), save.Caption, save.IsEnabled, save.IsTabStop),
            Is.EqualTo(("save", "button", "primary", "Save", true, true)));
        Assert.That((editor.Id, editor.Tag, editor.Text, editor.WordWrap),
            Is.EqualTo(("notes", "textarea", "draft", true)));

        EventInfo afterClick = save.GetType().GetEvent("AfterClick", BindingFlags.Instance | BindingFlags.Public)!;
        EventHandler derivedNotification = (_, _) => eventOrder.Add("derived-after");
        afterClick.AddEventHandler(save, derivedNotification);
        save.DispatchClick();
        Assert.That(eventOrder, Is.EqualTo(["authored-click", "derived-after"]));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void External_wheel_composite_owns_private_parts_and_leaves_its_editor_independent(bool registered)
    {
        using PreparedUi? prepared = registered
            ? CompiledUiLoader.Prepare(Gubb.Html.HtmlUiCompiler.Compile(
                    "<div><div id='wheel' gubb-component='example.wheel-composite'></div></div>"),
                registry: ControlExtensionFactories.Register(CompiledUiRegistry.CreateDefault())
                    .RegisterComponent(WheelCompositeView.ComponentRegistration))
            : null;
        WheelCompositeView view = prepared is null
            ? new WheelCompositeView()
            : prepared.Instance.Find<WheelCompositeView>("wheel") ??
                throw new AssertionException("The registered wheel component must create its external view.");
        WheelCompositeView otherView = new();
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        SetWheelViewPlacement(view, 24, 16, translateX: 28);
        SetWheelViewPlacement(otherView, 250, 16);
        UiElement contentRoot = prepared is null ? view : prepared.Instance;
        root.AddChild(contentRoot);
        root.AddChild(otherView);
        using var coordinator = new ControlCoordinator(root, static () => { });
        coordinator.Update(new LogicalBounds(0, 0, 460, 180));

        (ScrollViewport viewport, UiElement content, Button first, Button second) = GetWheelParts(view);
        (ScrollViewport otherViewport, UiElement otherContent, _, _) = GetWheelParts(otherView);
        int viewOffers = 0;
        int otherViewOffers = 0;
        int firstPartOffers = 0;
        int secondPartOffers = 0;
        int editorOffers = 0;
        UiPointerWheelEventArgs? lastViewOffer = null;
        bool handleNextViewOffer = true;
        bool movePartOnNextOffer = false;
        view.PointerWheel += (_, args) =>
        {
            viewOffers++;
            lastViewOffer = args;
            if (movePartOnNextOffer)
            {
                movePartOnNextOffer = false;
                Assert.That(content.RemoveChild(second), Is.True);
                otherContent.AddChild(second);
            }
            args.Handled = handleNextViewOffer;
        };
        otherView.PointerWheel += (_, _) => otherViewOffers++;
        first.PointerWheel += (_, _) => firstPartOffers++;
        second.PointerWheel += (_, _) => secondPartOffers++;
        view.Editor.PointerWheel += (_, _) => editorOffers++;

        viewport.ScrollTo(12);
        coordinator.Update(new LogicalBounds(0, 0, 460, 180));
        Assert.That(viewport.Offset, Is.EqualTo(12).Within(0.001));
        Assert.That(root.TryGetLayoutBounds(view, out LayoutBox viewLayout), Is.True);
        Assert.That(root.TryGetLayoutBounds(first, out LayoutBox firstLayout), Is.True);
        Assert.That(root.TryGetLayoutBounds(second, out LayoutBox partLayout), Is.True);
        (double firstX, double firstY) = WheelPoint(coordinator, first, firstLayout,
            translatedX: 28, out _);
        (double partX, double partY) = WheelPoint(coordinator, second, partLayout,
            translatedX: 28, out LogicalBounds partBounds);
        Assert.That(partBounds.Y, Is.GreaterThanOrEqualTo(0));

        coordinator.PointerWheelDistance(firstX, firstY, horizontalDistance: 0, verticalDistance: 4);
        coordinator.Update(new LogicalBounds(0, 0, 460, 180));

        Assert.Multiple(() =>
        {
            Assert.That(viewOffers, Is.EqualTo(1),
                "The composite receives wheel input over its first private button.");
            Assert.That(firstPartOffers, Is.Zero,
                "The first private button cannot take input owned by the composite.");
            Assert.That(viewport.Offset, Is.EqualTo(12).Within(0.001),
                "The composite handles the first button's wheel input.");
        });

        coordinator.PointerWheelDistance(partX, partY, horizontalDistance: 0, verticalDistance: 6);
        coordinator.Update(new LogicalBounds(0, 0, 460, 180));

        Assert.Multiple(() =>
        {
            Assert.That(viewOffers, Is.EqualTo(2),
                "The composite receives wheel input over its second private button.");
            Assert.That(secondPartOffers, Is.Zero,
                "The second private button cannot take input owned by the composite.");
            Assert.That(lastViewOffer, Is.Not.Null);
            Assert.That(lastViewOffer!.X, Is.EqualTo(partLayout.BorderBox.X + partLayout.BorderBox.Width / 2 -
                viewLayout.ContentBox.X).Within(0.01));
            Assert.That(lastViewOffer.Y, Is.EqualTo(partLayout.BorderBox.Y + partLayout.BorderBox.Height / 2 -
                viewLayout.ContentBox.Y - viewport.Offset).Within(0.01));
            Assert.That(lastViewOffer.Unit, Is.EqualTo(PointerWheelDeltaUnit.LogicalPixels));
            Assert.That(viewport.Offset, Is.EqualTo(12).Within(0.001), "Handled wheel input does not scroll the viewport.");
        });

        handleNextViewOffer = false;
        coordinator.PointerWheelDistance(partX, partY, horizontalDistance: 0, verticalDistance: 6);
        coordinator.Update(new LogicalBounds(0, 0, 460, 180));
        Assert.That(viewOffers, Is.EqualTo(3));
        Assert.That(secondPartOffers, Is.Zero,
            "The private button does not receive the unhandled wheel while the composite owns it.");
        Assert.That(viewport.Offset, Is.EqualTo(18), "An unhandled wheel input scrolls the original viewport by six pixels.");

        partX = coordinator.TryGetDisplayPlacement(second, out partBounds, out _) ?
            partBounds.X + partBounds.Width / 2 : throw new AssertionException("The private button must remain displayed.");
        partY = partBounds.Y + partBounds.Height / 2;
        double beforeReplacement = viewport.Offset;
        movePartOnNextOffer = true;
        coordinator.PointerWheelDistance(partX, partY, horizontalDistance: 0, verticalDistance: 6);
        coordinator.Update(new LogicalBounds(0, 0, 460, 180));

        Assert.That(viewOffers, Is.EqualTo(4));
        Assert.That(secondPartOffers, Is.Zero,
            "Reparenting during the owner callback does not offer the same wheel to the private button.");
        Assert.That(viewport.Offset, Is.EqualTo(beforeReplacement).Within(0.001),
            "Moving the original hit during the event cancels the old viewport's default scroll.");

        otherViewport.ScrollTo(76);
        coordinator.Update(new LogicalBounds(0, 0, 460, 180));
        Assert.That(coordinator.TryGetDisplayPlacement(second, out partBounds, out LogicalBounds reusedClip), Is.True);
        double reusedX = partBounds.X + partBounds.Width / 2;
        double reusedY = partBounds.Y + partBounds.Height / 2;
        Assert.That(reusedClip.Contains(reusedX, reusedY), Is.True);
        coordinator.PointerWheelDistance(reusedX, reusedY, horizontalDistance: 0, verticalDistance: 10);
        coordinator.Update(new LogicalBounds(0, 0, 460, 180));

        Assert.That(viewOffers, Is.EqualTo(4), "The former owner no longer receives input after its part is reused elsewhere.");
        Assert.That(otherViewOffers, Is.Zero, "The new composite does not claim a part it did not create.");
        Assert.That(secondPartOffers, Is.EqualTo(1), "The reused button receives a fresh wheel after leaving its former owner.");
        Assert.That(editorOffers, Is.Zero);
        Assert.That(otherViewport.Offset, Is.EqualTo(86), "The reused part scrolls its new viewport by ten pixels.");

        viewport.ScrollTo(22);
        coordinator.Update(new LogicalBounds(0, 0, 460, 180));
        Assert.That(coordinator.TryGetDisplayPlacement(view.Editor, out LogicalBounds editorBounds, out _), Is.True);
        double editorX = editorBounds.X + editorBounds.Width / 2;
        double editorY = editorBounds.Y + editorBounds.Height / 2;
        coordinator.PointerWheelDistance(editorX, editorY, horizontalDistance: 0, verticalDistance: 5);
        Assert.That(editorOffers, Is.EqualTo(1), "The application editor remains its own wheel recipient.");
        Assert.That(viewOffers, Is.EqualTo(4));
    }

    private static void SetWheelViewPlacement(WheelCompositeView view, double x, double y, double translateX = 0)
    {
        view.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        view.LocalStyle.Set(LayoutProperties.Position, PositionMode.Absolute);
        view.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(x));
        view.LocalStyle.Set(LayoutProperties.Top, LayoutInset.Pixels(y));
        view.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(180));
        view.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(90));
        if (translateX != 0)
            view.LocalStyle.Set(StyleProperties.Transform, new TransformList(
                TransformOperation.TranslateX(TransformLength.Pixels(translateX))));
    }

    private static (ScrollViewport Viewport, UiElement Content, Button First, Button Second) GetWheelParts(
        WheelCompositeView view)
    {
        ScrollViewport viewport = UiNode.EnumerateAllElements(view).OfType<ScrollViewport>().Single();
        UiElement content = viewport.Children.OfType<UiElement>().Single();
        Button[] buttons = UiNode.EnumerateAllElements(view).OfType<Button>().ToArray();
        Assert.That(buttons, Has.Length.EqualTo(2));
        return (viewport, content, buttons[0], buttons[1]);
    }

    private static (double X, double Y) WheelPoint(ControlCoordinator coordinator, Button part,
        LayoutBox partLayout, double translatedX, out LogicalBounds displayedBounds)
    {
        Assert.That(coordinator.TryGetDisplayPlacement(part, out displayedBounds, out LogicalBounds clip), Is.True);
        double x = displayedBounds.X + displayedBounds.Width / 2;
        double y = displayedBounds.Y + displayedBounds.Height / 2;
        Assert.That(clip.Contains(x, y), Is.True);
        Assert.That(x - translatedX, Is.EqualTo(partLayout.BorderBox.X + partLayout.BorderBox.Width / 2).Within(0.01));
        return (x, y);
    }

    private static void Place(Control control, double x, double y, double width, double height)
    {
        control.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        control.LocalStyle.Set(LayoutProperties.Position, PositionMode.Absolute);
        control.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(x));
        control.LocalStyle.Set(LayoutProperties.Top, LayoutInset.Pixels(y));
        control.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width));
        control.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height));
    }

    private static void AssertPlaced(UiRoot root, UiElement element)
    {
        Assert.That(root.TryGetLayoutBounds(element, out LayoutBox box), Is.True, $"{element.Id} must receive initial layout.");
        Assert.That(box.BorderBox.Width, Is.GreaterThan(0));
        Assert.That(box.BorderBox.Height, Is.GreaterThan(0));
    }

    private static string ReadQuery(UiElement component) =>
        (string)component.GetType().GetProperty("Query", BindingFlags.Instance | BindingFlags.Public)!.GetValue(component)!;

    private static void WriteQuery(UiElement component, string value) =>
        component.GetType().GetProperty("Query", BindingFlags.Instance | BindingFlags.Public)!.SetValue(component, value);

    private static void DispatchComponentButton(UiElement component, string id)
    {
        UiInstance contents = component.Children.OfType<UiInstance>().Single();
        Button button = contents.Find<Button>(id) ?? throw new AssertionException($"SearchField is missing button '{id}'.");
        button.DispatchClick();
    }

    private static void DispatchCustomActivation(UiElement component)
    {
        ((CustomControl)component).DispatchActivated();
    }

    private static CustomContentDrawingCapture CaptureJunctionContent(JunctionControl junction,
        LogicalBounds contentBounds, TextBoxGeometryPreparer prepareTextBox, long? presentationTimestamp = null) =>
        junction.CaptureContentDrawing(new LogicalBounds(0, 0, contentBounds.Width, contentBounds.Height),
            prepareTextBox, hasFocus: false, isPressed: false, isEnabled: true,
            paintTimestamp: presentationTimestamp);

    private static void AssertCaptionsOutsideMarkers(JunctionControl junction, LogicalBounds contentBounds,
        TextBoxGeometryPreparer prepareTextBox)
    {
        CustomDrawText[] captions = CaptureJunctionContent(junction, contentBounds, prepareTextBox)
            .Commands.ToArray().OfType<CustomDrawText>().ToArray();
        LogicalBounds north = CaptureRegion(junction, contentBounds, "train-north");
        LogicalBounds south = CaptureRegion(junction, contentBounds, "train-south");
        Assert.That(captions, Has.Length.EqualTo(2));
        Assert.That(Overlaps(captions[0].Bounds, north), Is.False, "The North caption stays outside its scaled marker.");
        Assert.That(Overlaps(captions[1].Bounds, south), Is.False, "The South caption stays outside its scaled marker.");
    }

    private static double TransformScale(DrawingTransform transform) =>
        transform.Map(new LogicalPoint(1, 0)).X - transform.Map(new LogicalPoint(0, 0)).X;

    private static void AssertNorthCurveChordDeviation(CustomDrawTransformed plot, Polyline northRoute)
    {
        const int sampledChordCount = 50;
        const double displayScale = 1.5;
        const double maximumPhysicalDeviation = 0.24;

        ReadOnlySpan<LogicalPoint> points = northRoute.Points;
        Assert.That(points.Length, Is.EqualTo(sampledChordCount + 2),
            "The sampled quadratic and its adjoining tangent keep their captured points.");

        double worstPhysicalDeviation = 0;
        for (int chordIndex = 0; chordIndex < sampledChordCount; chordIndex++)
        {
            LogicalPoint start = points[chordIndex];
            LogicalPoint end = points[chordIndex + 1];
            double midpointParameter = (chordIndex + 0.5) / sampledChordCount;
            var chordMidpoint = new LogicalPoint((start.X + end.X) / 2, (start.Y + end.Y) / 2);
            var curveMidpoint = new LogicalPoint(100 * midpointParameter,
                200 * midpointParameter * (1 - midpointParameter));
            LogicalPoint paintedMidpoint = plot.Transform.Map(chordMidpoint);
            LogicalPoint exactMidpoint = plot.Transform.Map(curveMidpoint);
            double physicalDeviation = double.Hypot(paintedMidpoint.X - exactMidpoint.X,
                paintedMidpoint.Y - exactMidpoint.Y) * displayScale;
            worstPhysicalDeviation = Math.Max(worstPhysicalDeviation, physicalDeviation);
        }

        Assert.That(worstPhysicalDeviation, Is.LessThanOrEqualTo(maximumPhysicalDeviation + 1e-9),
            "Each captured quadratic chord stays within 0.24 physical pixels of the curve at 8x zoom and 150% display scale.");
    }

    private static LogicalPoint TrainCentre(CustomDrawTransformed plot, JunctionService service)
    {
        RgbaColor colour = service == JunctionService.North
            ? new RgbaColor(30, 125, 190, 255)
            : new RgbaColor(45, 155, 95, 255);
        CustomFillRectangle marker = plot.Commands.ToArray().OfType<CustomFillRectangle>()
            .Single(command => command.Colour == colour);
        return new LogicalPoint(marker.Bounds.X + marker.Bounds.Width / 2,
            marker.Bounds.Y + marker.Bounds.Height / 2);
    }

    private static void AssertCentred(LogicalPoint screenPoint, LogicalBounds contentBounds)
    {
        Assert.That(screenPoint.X, Is.EqualTo(contentBounds.Width / 2).Within(0.001));
        Assert.That(screenPoint.Y, Is.EqualTo(contentBounds.Height / 2).Within(0.001));
    }

    private static bool Overlaps(LogicalBounds left, LogicalBounds right) =>
        left.X < right.Right && right.X < left.Right && left.Y < right.Bottom && right.Y < left.Bottom;

    private static LogicalBounds CaptureRegion(JunctionControl junction, LogicalBounds contentBounds, string name) =>
        junction.CaptureInspection(new LogicalBounds(0, 0, contentBounds.Width, contentBounds.Height))
            .Regions.Single(region => region.Name == name).Bounds;

    private static void AssertPopulatedComponentForm(UiForm form)
    {
        ShippingBillingBindingAcceptanceTests.RunActualForm(form, window =>
        {
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            UiRoot root = window.Content.Root;
            UiElement header = Find("header");
            ScrollPanel scrollPanel = Find("component-scroll") as ScrollPanel
                ?? throw new AssertionException("The component form is missing its ScrollPanel.");
            UiElement heading = Find("heading");
            UiElement headerNote = Find("header-note");
            UiElement grid = Find("sample-grid");
            UiElement left = Find("settings");
            UiElement right = Find("details");
            IndicatorButton indicator = Find("indicator") as IndicatorButton
                ?? throw new AssertionException("The IndicatorButton is missing.");
            RatingControl rating = Find("rating") as RatingControl
                ?? throw new AssertionException("The rating component is missing.");
            RatingControl disabledRating = Find("rating-disabled") as RatingControl
                ?? throw new AssertionException("The disabled rating component is missing.");
            AddressEditor addressEditor = Find("address-editor") as AddressEditor
                ?? throw new AssertionException("The AddressEditor is missing.");
            TagEditor tagEditor = Find("tag-editor") as TagEditor
                ?? throw new AssertionException("The TagEditor is missing.");
            TextBox entry = UiNode.EnumerateAllElements(tagEditor).OfType<TextBox>().Single();
            UiElement status = Find("status");
            ComboBox combo = Find("team") as ComboBox ?? throw new AssertionException("The team control is not an editable ComboBox.");

            AssertBounds(header);
            Assert.That(scrollPanel.ViewportHeight, Is.GreaterThan(0));
            double wideViewportHeight = scrollPanel.Viewport.ViewportHeight;
            Assert.That(root.TryGetLayoutBounds(scrollPanel.VerticalScrollBar, out LayoutBox wideBarBounds), Is.True);
            Assert.That(wideBarBounds.BorderBox.Height, Is.EqualTo(wideViewportHeight).Within(1));
            AssertBounds(heading);
            AssertBounds(headerNote);
            AssertBounds(grid);
            AssertBounds(left);
            AssertBounds(right);
            AssertBounds(indicator);
            AssertBounds(rating);
            AssertBounds(disabledRating);
            AssertBounds(addressEditor);
            AssertBounds(tagEditor);
            Assert.That(root.TryGetLayoutBounds(header, out LayoutBox wideHeader), Is.True);
            Assert.That(root.TryGetLayoutBounds(grid, out LayoutBox gridBox), Is.True);
            Assert.That(root.TryGetLayoutBounds(heading, out LayoutBox headingBox), Is.True);
            Assert.That(gridBox.BorderBox.Y, Is.GreaterThanOrEqualTo(headingBox.BorderBox.Bottom));
            Assert.That(root.TryGetLayoutBounds(left, out LayoutBox wideLeft), Is.True);
            Assert.That(root.TryGetLayoutBounds(right, out LayoutBox wideRight), Is.True);
            Assert.That(wideLeft.BorderBox.Width, Is.EqualTo(190).Within(1));
            Assert.That(wideRight.BorderBox.X, Is.GreaterThan(wideLeft.BorderBox.X));
            Assert.That(wideRight.BorderBox.Y, Is.EqualTo(wideLeft.BorderBox.Y).Within(1));
            Assert.That(root.TryGetLayoutBounds(heading, out LayoutBox wideHeading), Is.True);
            Assert.That(root.TryGetLayoutBounds(headerNote, out LayoutBox wideHeaderNote), Is.True);
            Assert.That(wideHeaderNote.BorderBox.X, Is.GreaterThan(wideHeading.BorderBox.X));
            Assert.That(wideHeaderNote.BorderBox.Y, Is.LessThan(wideHeading.BorderBox.Bottom));
            Assert.That(wideHeaderNote.BorderBox.Bottom, Is.GreaterThan(wideHeading.BorderBox.Y));
            Assert.That(combo.Text, Is.EqualTo("Design"));
            Assert.That(combo.SelectedIndex, Is.EqualTo(-1), "The editable draft does not imply a selected suggestion.");
            Assert.That(UiNode.EnumerateAllElements(combo).OfType<TextBox>(), Is.Not.Empty);
            Assert.That(UiNode.EnumerateAllElements(combo).OfType<Button>(), Is.Not.Empty);
            Assert.That(((Label)Find("indicator-label")).Target, Is.SameAs(indicator));
            Assert.That(((Label)Find("combo-label")).Target, Is.SameAs(combo));
            Assert.That(((Label)Find("rating-label")).Target, Is.SameAs(rating));
            Assert.That(((Label)Find("address-label")).Target, Is.SameAs(addressEditor));
            Assert.That(((Label)Find("tags-label")).Target, Is.SameAs(tagEditor));

            Assert.That((rating.Score, rating.Maximum), Is.EqualTo((3, 5)));
            Assert.That((disabledRating.Maximum, disabledRating.Score, disabledRating.IsEnabled), Is.EqualTo((7, 0, false)));
            CustomDrawImage[] StarImages(RatingControl control)
            {
                Assert.That(root.TryGetLayoutBounds(control, out LayoutBox bounds), Is.True);
                var context = new ControlDrawingCaptureContext(ContentBounds:
                    new LogicalBounds(0, 0, bounds.ContentBox.Width, bounds.ContentBox.Height));
                return ((CustomControlDrawing)control.CaptureDrawing(context)).Commands.ToArray()
                    .OfType<CustomDrawImage>().ToArray();
            }

            CustomDrawImage[] emphasizedStars = StarImages(rating);
            Assert.That(emphasizedStars, Has.Length.EqualTo(5));
            Assert.That(emphasizedStars.Take(3).Select(star => star.Image.Foreground),
                Is.All.EqualTo(new RgbaColor(180, 35, 24, 255)));
            Assert.That(emphasizedStars.Skip(3).Select(star => star.Image.Foreground),
                Is.All.EqualTo(new RgbaColor(240, 163, 155, 255)));
            Assert.That(emphasizedStars[0].Bounds.Width, Is.EqualTo(28).Within(0.01));
            Assert.That(emphasizedStars[1].Bounds.X - emphasizedStars[0].Bounds.Right, Is.EqualTo(8).Within(0.01));
            CustomDrawImage[] disabledStars = StarImages(disabledRating);
            Assert.That(disabledStars, Has.Length.EqualTo(7));
            Assert.That(disabledStars.Select(star => star.Image.Foreground),
                Is.All.EqualTo(new RgbaColor(208, 213, 221, 255)));

            Assert.That(root.TryGetLayoutBounds(disabledRating, out LayoutBox disabledRatingBounds), Is.True);
            double disabledStarX = disabledRatingBounds.ContentBox.X + disabledStars[6].Bounds.X +
                disabledStars[6].Bounds.Width / 2;
            double disabledStarY = disabledRatingBounds.ContentBox.Y + disabledStars[6].Bounds.Y +
                disabledStars[6].Bounds.Height / 2;
            RgbaColor[] enabledStarsBeforeDisabledHover = StarImages(rating)
                .Select(star => star.Image.Foreground).ToArray();
            window.HandleInput(coordinator => coordinator.PointerMoved(disabledStarX, disabledStarY));
            Assert.That(StarImages(disabledRating).Select(star => star.Image.Foreground),
                Is.EqualTo(disabledStars.Select(star => star.Image.Foreground)));
            Assert.That(disabledRating.Score, Is.Zero);
            Assert.That(StarImages(rating).Select(star => star.Image.Foreground),
                Is.EqualTo(enabledStarsBeforeDisabledHover));
            Assert.That(rating.Score, Is.EqualTo(3));

            Assert.That(root.TryGetLayoutBounds(rating, out LayoutBox emphasizedRatingBounds), Is.True);
            double previewX = emphasizedRatingBounds.ContentBox.X + 46;
            double previewY = emphasizedRatingBounds.ContentBox.Y + emphasizedRatingBounds.ContentBox.Height / 2;
            window.HandleInput(coordinator => coordinator.SetKeyboardFocus(true));
            window.HandleInput(coordinator => coordinator.PointerMoved(previewX, previewY));
            Assert.That(StarImages(rating).Take(2).Select(star => star.Image.Foreground),
                Is.All.EqualTo(new RgbaColor(180, 35, 24, 255)), "The same point previews the second star in the larger row.");
            Assert.That(StarImages(rating)[2].Image.Foreground, Is.EqualTo(new RgbaColor(240, 163, 155, 255)),
                "The hovered score is two while the committed score is three.");
            rating.RemoveClass("rating-emphasis");
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            CustomDrawImage[] defaultStars = StarImages(rating);
            Assert.That(defaultStars[2].Image.Foreground, Is.EqualTo(new RgbaColor(183, 121, 31, 255)),
                "The drawing is inspected before another pointer input can refresh the preview.");
            Assert.That(defaultStars.Take(3).Select(star => star.Image.Foreground),
                Is.All.EqualTo(new RgbaColor(183, 121, 31, 255)));
            Assert.That(defaultStars[0].Bounds.Width, Is.EqualTo(24).Within(0.01));
            Assert.That(defaultStars[1].Bounds.X - defaultStars[0].Bounds.Right, Is.EqualTo(4).Within(0.01));

            int geometryClickChanges = 0;
            EventHandler geometryClickChanged = (_, _) => geometryClickChanges++;
            rating.ScoreChanged += geometryClickChanged;
            window.HandleInput(coordinator => coordinator.PointerMoved(previewX, previewY));
            Assert.That(StarImages(rating)[0].Image.Foreground, Is.EqualTo(new RgbaColor(183, 121, 31, 255)),
                "A new observation uses the current row without changing the committed score.");
            Assert.That(StarImages(rating)[1].Image.Foreground, Is.EqualTo(new RgbaColor(152, 162, 179, 255)),
                "The stationary point now previews the first cell in the smaller row.");
            bool geometryPressAdmitted = false;
            window.HandleInput(coordinator => geometryPressAdmitted = coordinator.PointerPressed(previewX, previewY));
            window.HandleInput(coordinator => coordinator.PointerReleased(previewX, previewY));
            Assert.That(geometryPressAdmitted, Is.True, "The unchanged pointer point remains an admitted hosted press.");
            Assert.That(rating.Score, Is.EqualTo(1));
            Assert.That(geometryClickChanges, Is.EqualTo(1), "The same point uses the current smaller row and commits once.");
            rating.ScoreChanged -= geometryClickChanged;
            rating.Score = 3;

            window.HandleInput(coordinator => coordinator.PointerMoved(previewX, previewY));
            RgbColor previewFill = new(7, 82, 116);
            rating.LocalStyle.Set(RatingControl.FilledColour, previewFill);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            CustomDrawImage[] colourUpdatedPreview = StarImages(rating);
            Assert.That(colourUpdatedPreview[0].Image.Foreground,
                Is.EqualTo(new RgbaColor(previewFill.R, previewFill.G, previewFill.B, 255)),
                "A colour-only change keeps the existing hovered preview.");
            Assert.That(colourUpdatedPreview[1].Image.Foreground, Is.EqualTo(new RgbaColor(152, 162, 179, 255)));
            rating.LocalStyle.Clear(RatingControl.FilledColour);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            CustomDrawImage[] clearedPreviewColour = StarImages(rating);
            Assert.That(clearedPreviewColour[0].Image.Foreground, Is.EqualTo(new RgbaColor(183, 121, 31, 255)));
            Assert.That(clearedPreviewColour[1].Image.Foreground, Is.EqualTo(new RgbaColor(152, 162, 179, 255)));
            window.HandleInput(coordinator => coordinator.PointerLeft());

            var ratingMeasurementContext = new ContentMeasurementContext(null, null, IsIntrinsicWidthRequest: true);
            Assert.That(rating.MeasureContent(ratingMeasurementContext, 0).MaxContentWidth, Is.EqualTo(136).Within(0.01));
            rating.LocalStyle.Set(LayoutProperties.ColumnGap, 8);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(rating.MeasureContent(ratingMeasurementContext, 0).MaxContentWidth, Is.EqualTo(152).Within(0.01));
            rating.LocalStyle.Clear(LayoutProperties.ColumnGap);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(rating.MeasureContent(ratingMeasurementContext, 0).MaxContentWidth, Is.EqualTo(136).Within(0.01));

            RgbColor localFilled = new(12, 34, 56);
            RgbColor localEmpty = new(65, 43, 21);
            rating.AddClass("rating-emphasis");
            rating.LocalStyle.Set(RatingControl.FilledColour, localFilled);
            rating.LocalStyle.Set(RatingControl.EmptyColour, localEmpty);
            rating.LocalStyle.Set(RatingControl.StarSize, 22);
            rating.LocalStyle.Set(LayoutProperties.ColumnGap, 3);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            CustomDrawImage[] locallyStyledStars = StarImages(rating);
            Assert.That(locallyStyledStars.Take(3).Select(star => star.Image.Foreground),
                Is.All.EqualTo(new RgbaColor(localFilled.R, localFilled.G, localFilled.B, 255)));
            Assert.That(locallyStyledStars.Skip(3).Select(star => star.Image.Foreground),
                Is.All.EqualTo(new RgbaColor(localEmpty.R, localEmpty.G, localEmpty.B, 255)));
            Assert.That(locallyStyledStars[0].Bounds.Width, Is.EqualTo(22).Within(0.01));
            Assert.That(locallyStyledStars[1].Bounds.X - locallyStyledStars[0].Bounds.Right, Is.EqualTo(3).Within(0.01));
            Assert.That(StarImages(disabledRating).Select(star => star.Image.Foreground),
                Is.EqualTo(disabledStars.Select(star => star.Image.Foreground)), "A local override on one instance does not change its neighbour.");

            rating.RemoveClass("rating-emphasis");
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            CustomDrawImage[] localAfterCssChange = StarImages(rating);
            Assert.That(localAfterCssChange.Take(3).Select(star => star.Image.Foreground),
                Is.All.EqualTo(new RgbaColor(localFilled.R, localFilled.G, localFilled.B, 255)));
            Assert.That(localAfterCssChange[0].Bounds.Width, Is.EqualTo(22).Within(0.01));
            rating.AddClass("rating-emphasis");
            rating.LocalStyle.Clear(RatingControl.FilledColour);
            rating.LocalStyle.Clear(RatingControl.EmptyColour);
            rating.LocalStyle.Clear(RatingControl.StarSize);
            rating.LocalStyle.Clear(LayoutProperties.ColumnGap);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            CustomDrawImage[] clearedStars = StarImages(rating);
            Assert.That(clearedStars.Take(3).Select(star => star.Image.Foreground),
                Is.All.EqualTo(new RgbaColor(180, 35, 24, 255)), "Clearing local values reveals the current CSS rule.");
            Assert.That(clearedStars[0].Bounds.Width, Is.EqualTo(28).Within(0.01));
            Assert.That(clearedStars[1].Bounds.X - clearedStars[0].Bounds.Right, Is.EqualTo(8).Within(0.01));
            rating.RemoveClass("rating-emphasis");
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));

            rating.AddClass("rating-font-relative");
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(StarImages(rating)[0].Bounds.Width, Is.EqualTo(24).Within(0.01));
            rating.LocalStyle.Set(StyleProperties.FontSize, 20);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(StarImages(rating)[0].Bounds.Width, Is.EqualTo(30).Within(0.01),
                "The Rating remeasures a font-relative custom size after its font changes.");
            rating.RemoveClass("rating-font-relative");
            rating.LocalStyle.Clear(StyleProperties.FontSize);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));

            rating.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
            rating.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(16));
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(root.TryGetLayoutBounds(rating, out LayoutBox narrowRatingBounds), Is.True);
            Assert.That(narrowRatingBounds.ContentBox.Width, Is.EqualTo(100).Within(0.01));
            Assert.That(narrowRatingBounds.ContentBox.Height, Is.EqualTo(16).Within(0.01));
            CustomDrawImage[] narrowStars = StarImages(rating);
            Assert.That(narrowStars, Has.Length.EqualTo(5));
            Assert.That(narrowStars[0].Bounds.Width, Is.EqualTo(16).Within(0.01));
            ControlInspectionSnapshot narrowInspection = rating.CaptureInspection(new LogicalBounds(0, 0, 100, 16));
            ControlInspectionRegion firstStar = narrowInspection.Regions.Single(region => region.Name == "star-1");
            ControlInspectionRegion lastStar = narrowInspection.Regions.Single(region => region.Name == "star-5");
            Assert.That(firstStar.Bounds.X, Is.GreaterThan(0), "The fitted row leaves a blank margin before its first cell.");
            Assert.That(lastStar.Bounds.Right, Is.LessThan(100), "The fitted row leaves a blank margin after its last cell.");

            int narrowClickChanges = 0;
            EventHandler narrowClickChanged = (_, _) => narrowClickChanges++;
            rating.ScoreChanged += narrowClickChanged;
            double narrowY = narrowRatingBounds.ContentBox.Y + narrowRatingBounds.ContentBox.Height / 2;
            double blankMarginX = narrowRatingBounds.ContentBox.X + 1;
            window.HandleInput(coordinator => coordinator.PointerMoved(blankMarginX, narrowY));
            Assert.That(StarImages(rating).Count(star => star.Image.Foreground == new RgbaColor(183, 121, 31, 255)), Is.EqualTo(3));
            window.HandleInput(coordinator => coordinator.PointerPressed(blankMarginX, narrowY));
            window.HandleInput(coordinator => coordinator.PointerReleased(blankMarginX, narrowY));
            Assert.That(rating.Score, Is.EqualTo(3), "A blank margin does not select a star.");
            Assert.That(narrowClickChanges, Is.Zero);

            double firstStarX = narrowRatingBounds.ContentBox.X + firstStar.Bounds.X + firstStar.Bounds.Width / 2;
            window.HandleInput(coordinator => coordinator.PointerMoved(firstStarX, narrowY));
            window.HandleInput(coordinator => coordinator.PointerPressed(firstStarX, narrowY));
            window.HandleInput(coordinator => coordinator.PointerReleased(firstStarX, narrowY));
            Assert.That(rating.Score, Is.EqualTo(1));
            double lastStarX = narrowRatingBounds.ContentBox.X + lastStar.Bounds.X + lastStar.Bounds.Width / 2;
            window.HandleInput(coordinator => coordinator.PointerMoved(lastStarX, narrowY));
            window.HandleInput(coordinator => coordinator.PointerPressed(lastStarX, narrowY));
            window.HandleInput(coordinator => coordinator.PointerReleased(lastStarX, narrowY));
            Assert.That(rating.Score, Is.EqualTo(5));
            Assert.That(narrowClickChanges, Is.EqualTo(2), "The first and last cells are reachable and each score change is published once.");
            rating.ScoreChanged -= narrowClickChanged;
            rating.Score = 3;
            rating.LocalStyle.Clear(LayoutProperties.Width);
            rating.LocalStyle.Clear(LayoutProperties.Height);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));

            UiElement appRoot = Find("app");
            appRoot.AddClass("rating-empty-inherited");
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(StarImages(rating).Skip(3).Select(star => star.Image.Foreground),
                Is.All.EqualTo(new RgbaColor(52, 64, 84, 255)));
            appRoot.RemoveClass("rating-empty-inherited");
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));

            object model = form.GetType().BaseType!.GetProperty("Model", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(form)!;
            PropertyInfo modelIsOn = model.GetType().GetProperty("IsOn", BindingFlags.Instance | BindingFlags.Public)!;
            PropertyInfo modelScore = model.GetType().GetProperty("Score", BindingFlags.Instance | BindingFlags.Public)!;
            Assert.That(indicator.IsOn, Is.True);
            Assert.That((int)modelScore.GetValue(model)!, Is.EqualTo(3));

            rating.Score = 1;
            Assert.That((int)modelScore.GetValue(model)!, Is.EqualTo(1));
            Assert.That(root.TryGetLayoutBounds(rating, out LayoutBox stationaryBeforeBounds), Is.True);
            CustomDrawImage[] stationaryBeforeStars = StarImages(rating);
            double stationaryMoveX = stationaryBeforeBounds.ContentBox.X + stationaryBeforeStars[2].Bounds.X +
                stationaryBeforeStars[2].Bounds.Width / 2;
            double stationaryMoveY = stationaryBeforeBounds.ContentBox.Y + stationaryBeforeStars[2].Bounds.Y +
                stationaryBeforeStars[2].Bounds.Height / 2;
            window.HandleInput(coordinator => coordinator.PointerMoved(stationaryMoveX, stationaryMoveY));
            Assert.That(StarImages(rating).Count(star => star.Image.Foreground == new RgbaColor(183, 121, 31, 255)),
                Is.EqualTo(3), "The pointer initially previews the third star.");
            int stationaryMoveChanges = 0;
            EventHandler stationaryMoveChanged = (_, _) => stationaryMoveChanges++;
            rating.ScoreChanged += stationaryMoveChanged;
            rating.LocalStyle.Set(LayoutProperties.Position, PositionMode.Relative);
            rating.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(28));
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(root.TryGetLayoutBounds(rating, out LayoutBox stationaryAfterBounds), Is.True);
            Assert.That(stationaryAfterBounds.ContentBox.X - stationaryBeforeBounds.ContentBox.X,
                Is.EqualTo(28).Within(0.01));
            Assert.That((stationaryAfterBounds.ContentBox.Width, stationaryAfterBounds.ContentBox.Height),
                Is.EqualTo((stationaryBeforeBounds.ContentBox.Width, stationaryBeforeBounds.ContentBox.Height)));
            CustomDrawImage[] stationaryAfterStars = StarImages(rating);
            Assert.That(stationaryAfterStars.Select(star => star.Bounds), Is.EqualTo(stationaryBeforeStars.Select(star => star.Bounds)),
                "Only the Rating's position changes; its fitted local row stays the same.");
            Assert.That(stationaryAfterStars.Count(star => star.Image.Foreground == new RgbaColor(183, 121, 31, 255)),
                Is.InRange(1, 2), "The settled drawing clears or updates the old third-star preview.");
            Assert.That(rating.Score, Is.EqualTo(1));
            Assert.That((int)modelScore.GetValue(model)!, Is.EqualTo(1));
            Assert.That(stationaryMoveChanges, Is.Zero, "Moving the Rating does not change the score or notify the binding.");
            window.HandleInput(coordinator => coordinator.PointerPressed(stationaryMoveX, stationaryMoveY));
            window.HandleInput(coordinator => coordinator.PointerReleased(stationaryMoveX, stationaryMoveY));
            Assert.That(rating.Score, Is.EqualTo(2));
            Assert.That((int)modelScore.GetValue(model)!, Is.EqualTo(2));
            Assert.That(stationaryMoveChanges, Is.EqualTo(1), "The stationary click commits the current second star once.");
            rating.ScoreChanged -= stationaryMoveChanged;
            rating.LocalStyle.Clear(LayoutProperties.Position);
            rating.LocalStyle.Clear(LayoutProperties.Left);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            rating.Score = 3;

            int transformMoveChanges = 0;
            EventHandler transformMoveChanged = (_, _) => transformMoveChanges++;
            rating.ScoreChanged += transformMoveChanged;
            double starStep = stationaryBeforeStars[2].Bounds.X - stationaryBeforeStars[1].Bounds.X;
            var targetTransform = new TransformList(
                TransformOperation.TranslateX(TransformLength.Pixels(starStep * 2)));
            var transitionSheet = new StyleSheet([
                new StyleRule(".rating-transition-base",
                    new StyleDeclaration<TransitionList>(StyleProperties.Transition,
                        StyleValue<TransitionList>.From(new TransitionList(
                            new TransitionEntry(TransitionProperty.Transform, 1, TransitionEasing.Linear)))),
                    new StyleDeclaration<TransformList>(StyleProperties.Transform,
                        StyleValue<TransformList>.From(TransformList.None))),
                new StyleRule(".rating-transition-target",
                    new StyleDeclaration<TransformList>(StyleProperties.Transform,
                        StyleValue<TransformList>.From(targetTransform))),
                new StyleRule(".rating-transition-instant",
                    new StyleDeclaration<TransitionList>(StyleProperties.Transition,
                        StyleValue<TransitionList>.From(TransitionList.None)),
                    new StyleDeclaration<TransformList>(StyleProperties.Transform,
                        StyleValue<TransformList>.From(new TransformList(
                            TransformOperation.TranslateX(TransformLength.Pixels(starStep))))))
            ]);
            root.SetThemeStyleSheets([.. root.ThemeStyleSheets, transitionSheet]);
            rating.AddClass("rating-transition-base");
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            rating.AddClass("rating-transition-target");
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));

            long transformStart = TransformStartTimestamp(rating);
            window.Coordinator!.AdvanceTransitions(transformStart + System.Diagnostics.Stopwatch.Frequency / 2);
            Assert.That(rating.HasActiveTransformTransition, Is.True);
            Assert.That(rating.TryGetEffectiveStyle(StyleProperties.Transform,
                out EffectiveStyle<TransformList> intermediateTransform), Is.True);
            Assert.That(intermediateTransform.Value.Single().X, Is.EqualTo(starStep).Within(0.001));
            Assert.That(intermediateTransform.Value.Single().Y, Is.Zero);
            int intermediatePreview = StarImages(rating).Count(star =>
                star.Image.Foreground == new RgbaColor(183, 121, 31, 255));
            Assert.That(intermediatePreview, Is.EqualTo(2),
                "An intermediate transform frame updates the preview under the stationary pointer.");
            Assert.That(rating.Score, Is.EqualTo(3));
            Assert.That(transformMoveChanges, Is.Zero);

            window.Coordinator.AdvanceTransitions(transformStart + System.Diagnostics.Stopwatch.Frequency * 2);
            Assert.That(rating.HasActiveTransformTransition, Is.False);
            Assert.That(rating.TryGetEffectiveStyle(StyleProperties.Transform,
                out EffectiveStyle<TransformList> settledTransform), Is.True);
            Assert.That(settledTransform.Value.Single().X, Is.EqualTo(starStep * 2).Within(0.001));
            Assert.That(settledTransform.Value.Single().Y, Is.Zero);
            int finalPreview = StarImages(rating).Count(star =>
                star.Image.Foreground == new RgbaColor(183, 121, 31, 255));
            Assert.That(finalPreview, Is.EqualTo(1),
                "The settled transform frame updates the preview again without committing the score.");
            Assert.That(rating.Score, Is.EqualTo(3));
            Assert.That(transformMoveChanges, Is.Zero);

            window.HandleInput(coordinator => coordinator.PointerPressed(stationaryMoveX, stationaryMoveY));
            window.HandleInput(coordinator => coordinator.PointerReleased(stationaryMoveX, stationaryMoveY));
            Assert.That(rating.Score, Is.EqualTo(finalPreview));
            Assert.That(transformMoveChanges, Is.EqualTo(1), "The unchanged host point commits the settled preview once.");

            rating.RemoveClass("rating-transition-target");
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            long removalStart = TransformStartTimestamp(rating);
            window.Coordinator.AdvanceTransitions(removalStart + System.Diagnostics.Stopwatch.Frequency * 2);
            Assert.That(rating.HasActiveTransformTransition, Is.False);
            Assert.That(rating.TryGetEffectiveStyle(StyleProperties.Transform, out EffectiveStyle<TransformList> resetTransform), Is.True);
            Assert.That(resetTransform.Value, Is.EqualTo(TransformList.None));
            Assert.That(StarImages(rating).Count(star => star.Image.Foreground == new RgbaColor(183, 121, 31, 255)),
                Is.EqualTo(3), "Clearing the transform restores the preview under the unchanged pointer.");
            Assert.That(rating.Score, Is.EqualTo(finalPreview), "Clearing the transform does not change the committed score.");
            rating.ScoreChanged -= transformMoveChanged;

            window.HandleInput(coordinator => coordinator.PointerLeft());
            rating.Score = 3;
            window.HandleInput(coordinator => coordinator.PointerMoved(stationaryMoveX, stationaryMoveY));
            Assert.That(StarImages(rating).Count(star => star.Image.Foreground == new RgbaColor(183, 121, 31, 255)),
                Is.EqualTo(3), "A first hover starts on the third star.");
            rating.AddClass("rating-transition-instant");
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(rating.HasActiveTransformTransition, Is.False);
            Assert.That(StarImages(rating).Count(star => star.Image.Foreground == new RgbaColor(183, 121, 31, 255)),
                Is.EqualTo(2), "The immediate CSS move refreshes the first hover without changing the score.");
            Assert.That(rating.Score, Is.EqualTo(3));
            rating.RemoveClass("rating-transition-instant");
            rating.RemoveClass("rating-transition-base");
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));

            window.HandleInput(coordinator => coordinator.PointerLeft());
            rating.Score = 3;
            Assert.That(root.TryGetLayoutBounds(rating, out LayoutBox firstHoverLayout), Is.True);
            CustomDrawImage[] firstHoverStars = StarImages(rating);
            CustomDrawImage targetStar = firstHoverStars[3];
            double targetStarCentreX = targetStar.Bounds.X + targetStar.Bounds.Width / 2;
            double targetStarCentreY = targetStar.Bounds.Y + targetStar.Bounds.Height / 2;
            Label firstHoverLabel = (Label)Find("rating-label");
            Assert.That(root.TryGetLayoutBounds(firstHoverLabel, out LayoutBox firstHoverLabelLayout), Is.True);
            double labelCentreY = firstHoverLabelLayout.BorderBox.Y + firstHoverLabelLayout.BorderBox.Height / 2;
            double sourceStarCentreY = firstHoverLayout.ContentBox.Y + targetStarCentreY;
            double firstHoverTranslation = labelCentreY - sourceStarCentreY;
            Assert.That(firstHoverTranslation, Is.LessThan(0), "The linked label is above the Rating.");
            double firstHoverX = firstHoverLayout.ContentBox.X + targetStarCentreX;
            double firstHoverY = labelCentreY;
            Assert.That(window.Coordinator.TryGetPointerHit(firstHoverX, firstHoverY, out Control? initialHoverHit), Is.True);
            Assert.That(initialHoverHit, Is.Not.SameAs(rating), "The stationary point starts outside the Rating.");
            Assert.That(rating.IsHovered, Is.False);

            var firstHoverSheet = new StyleSheet([
                new StyleRule(".rating-first-hover",
                    new StyleDeclaration<TransitionList>(StyleProperties.Transition,
                        StyleValue<TransitionList>.From(TransitionList.None)),
                    new StyleDeclaration<TransformList>(StyleProperties.Transform,
                        StyleValue<TransformList>.From(new TransformList(
                            TransformOperation.TranslateY(TransformLength.Pixels(firstHoverTranslation)))))
                )
            ]);
            root.SetThemeStyleSheets([.. root.ThemeStyleSheets, firstHoverSheet]);
            int firstHoverChanges = 0;
            EventHandler firstHoverChanged = (_, _) => firstHoverChanges++;
            rating.ScoreChanged += firstHoverChanged;
            window.HandleInput(coordinator => coordinator.PointerMoved(firstHoverX, firstHoverY));
            Assert.That(StarImages(rating).Count(star => star.Image.Foreground == new RgbaColor(183, 121, 31, 255)),
                Is.EqualTo(3), "The pointer outside the Rating does not create a preview.");
            rating.AddClass("rating-first-hover");
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(window.Coordinator.TryGetDisplayPlacement(rating,
                out LogicalBounds firstHoverDisplay, out _), Is.True);
            Assert.That(firstHoverDisplay.Y - firstHoverLayout.BorderBox.Y,
                Is.EqualTo(firstHoverTranslation).Within(0.01));
            Assert.That((firstHoverDisplay.Width, firstHoverDisplay.Height),
                Is.EqualTo((firstHoverLayout.BorderBox.Width, firstHoverLayout.BorderBox.Height)));
            Assert.That(window.Coordinator.TryGetPointerHit(firstHoverX, firstHoverY, out Control? firstHoverHit), Is.True);
            Assert.That(firstHoverHit, Is.SameAs(rating), "The CSS move brings the Rating under the unchanged point.");
            Assert.That(rating.IsHovered, Is.True, "The moved Rating receives hover without another pointer input.");
            Assert.That(firstHoverY, Is.EqualTo(firstHoverDisplay.Y +
                firstHoverLayout.ContentBox.Y - firstHoverLayout.BorderBox.Y + targetStarCentreY).Within(0.01),
                "The stationary point lands at the centre of the fourth displayed star.");
            Assert.That(StarImages(rating).Count(star => star.Image.Foreground == new RgbaColor(183, 121, 31, 255)),
                Is.EqualTo(4), "The fourth star previews before another pointer input.");
            Assert.That((rating.Score, (int)modelScore.GetValue(model)!, firstHoverChanges), Is.EqualTo((3, 3, 0)));

            rating.RemoveClass("rating-first-hover");
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(rating.IsHovered, Is.False, "Moving the Rating away retires its hover state.");
            Assert.That(StarImages(rating).Count(star => star.Image.Foreground == new RgbaColor(183, 121, 31, 255)),
                Is.EqualTo(3), "Moving the Rating away clears the preview under the unchanged point.");
            Assert.That((rating.Score, (int)modelScore.GetValue(model)!, firstHoverChanges), Is.EqualTo((3, 3, 0)));
            rating.LocalStyle.Set(LayoutProperties.Position, PositionMode.Relative);
            rating.LocalStyle.Set(LayoutProperties.Top, LayoutInset.Pixels(firstHoverTranslation));
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(window.Coordinator.TryGetPointerHit(firstHoverX, firstHoverY, out Control? layoutHoverHit), Is.True);
            Assert.That(layoutHoverHit, Is.SameAs(rating), "A regular layout move brings the Rating back under the point.");
            Assert.That(rating.IsHovered, Is.True, "The Rating re-enters hover without another pointer input.");
            Assert.That(StarImages(rating).Count(star => star.Image.Foreground == new RgbaColor(183, 121, 31, 255)),
                Is.EqualTo(4), "Moving the Rating back restores the preview.");
            Assert.That((rating.Score, (int)modelScore.GetValue(model)!, firstHoverChanges), Is.EqualTo((3, 3, 0)));

            bool firstHoverPressAdmitted = false;
            window.HandleInput(coordinator => firstHoverPressAdmitted = coordinator.PointerPressed(firstHoverX, firstHoverY));
            window.HandleInput(coordinator => coordinator.PointerReleased(firstHoverX, firstHoverY));
            Assert.That(firstHoverPressAdmitted, Is.True);
            Assert.That((rating.Score, (int)modelScore.GetValue(model)!, firstHoverChanges), Is.EqualTo((4, 4, 1)),
                "The unchanged point commits the previewed star and notifies the binding once.");
            rating.ScoreChanged -= firstHoverChanged;
            rating.LocalStyle.Clear(LayoutProperties.Position);
            rating.LocalStyle.Clear(LayoutProperties.Top);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            rating.Score = 3;

            Assert.That(root.TryGetLayoutBounds(rating, out LayoutBox ratingBeforeHide), Is.True);
            CustomDrawImage firstRevealStar = StarImages(rating)[3];
            double firstRevealX = ratingBeforeHide.ContentBox.X + firstRevealStar.Bounds.X +
                firstRevealStar.Bounds.Width / 2;
            double firstRevealY = ratingBeforeHide.ContentBox.Y + firstRevealStar.Bounds.Y +
                firstRevealStar.Bounds.Height / 2;

            int firstRevealedChanges = 0;
            EventHandler firstRevealedChanged = (_, _) => firstRevealedChanges++;
            rating.ScoreChanged += firstRevealedChanged;
            var revealRating = new IndicatorButton { IsTabStop = true };
            root.AddChild(revealRating);
            rating.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
            EventHandler revealRatingOnEnter = (_, _) => rating.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            revealRating.Activated += revealRatingOnEnter;
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(root.TryGetLayoutBounds(rating, out _), Is.False,
                "Display:none removes the Rating from the completed layout before the keyboard reveal.");
            window.HandleInput(coordinator => coordinator.PointerMoved(firstRevealX, firstRevealY));
            Assert.That(window.Coordinator.TryGetPointerHit(firstRevealX, firstRevealY,
                out Control? hiddenPointHit), Is.True);
            Assert.That(hiddenPointHit, Is.Not.SameAs(rating));

            window.HandleInput(coordinator => coordinator.SetKeyboardFocus(true));
            bool revealFocused = false;
            window.HandleInput(coordinator => revealFocused = coordinator.SetKeyboardTarget(revealRating));
            Assert.That(revealFocused, Is.True);
            bool revealHandled = false;
            window.HandleInput(coordinator => revealHandled = coordinator.HandleFocusedKey(EditorKey.Enter,
                repeat: false, shift: false, control: false, alt: false, super: false, shortcut: false));
            Assert.That(revealHandled, Is.True);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));

            Assert.That(root.TryGetLayoutBounds(rating, out _), Is.True);
            Assert.That(window.Coordinator.TryGetPointerHit(firstRevealX, firstRevealY,
                out Control? firstRevealedHit), Is.True);
            Assert.That(firstRevealedHit, Is.SameAs(rating));
            Assert.That(rating.IsHovered, Is.True);
            CustomDrawImage[] firstRevealedStars = StarImages(rating);
            Assert.That(firstRevealedStars[3].Image.Foreground,
                Is.EqualTo(firstRevealedStars[0].Image.Foreground),
                "The first settled frame previews the fourth star under the stationary pointer.");
            Assert.That((rating.Score, (int)modelScore.GetValue(model)!, firstRevealedChanges),
                Is.EqualTo((3, 3, 0)),
                "Hovering does not commit the score or update its binding.");

            bool firstRevealedPressAdmitted = false;
            window.HandleInput(coordinator => firstRevealedPressAdmitted =
                coordinator.PointerPressed(firstRevealX, firstRevealY));
            window.HandleInput(coordinator => coordinator.PointerReleased(firstRevealX, firstRevealY));
            Assert.That(firstRevealedPressAdmitted, Is.True);
            Assert.That((rating.Score, (int)modelScore.GetValue(model)!, firstRevealedChanges),
                Is.EqualTo((4, 4, 1)),
                "Clicking the unchanged point commits the preview once.");
            rating.ScoreChanged -= firstRevealedChanged;
            revealRating.Activated -= revealRatingOnEnter;
            Assert.That(root.RemoveChild(revealRating), Is.True);
            rating.LocalStyle.Clear(LayoutProperties.Display);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            rating.Score = 3;
            window.HandleInput(coordinator => coordinator.PointerLeft());

            int scoreNotifications = 0;
            int activations = 0;
            EventHandler scoreChanged = (_, _) => scoreNotifications++;
            EventHandler activated = (_, _) => activations++;
            rating.ScoreChanged += scoreChanged;
            rating.Activated += activated;

            modelScore.SetValue(model, 4);
            Assert.That(rating.Score, Is.EqualTo(4));
            rating.Score = 5;
            Assert.That((int)modelScore.GetValue(model)!, Is.EqualTo(5));
            Assert.That(scoreNotifications, Is.EqualTo(2), "Each changed score notifies once in either binding direction.");
            modelIsOn.SetValue(model, false);
            Assert.That(indicator.IsOn, Is.False);

            Assert.That(root.TryGetLayoutBounds(indicator, out LayoutBox indicatorBounds), Is.True);
            double indicatorX = indicatorBounds.BorderBox.X + indicatorBounds.BorderBox.Width / 2;
            double indicatorY = indicatorBounds.BorderBox.Y + indicatorBounds.BorderBox.Height / 2;
            window.HandleInput(coordinator => coordinator.PointerMoved(indicatorX, indicatorY));
            bool pointerPressAdmitted = false;
            window.HandleInput(coordinator => pointerPressAdmitted = coordinator.PointerPressed(indicatorX, indicatorY));
            window.HandleInput(coordinator => coordinator.PointerReleased(indicatorX, indicatorY));
            Assert.That(pointerPressAdmitted, Is.True, "The hosted IndicatorButton did not admit the real pointer press.");
            Assert.That(indicator.IsOn, Is.True,
                "The hosted IndicatorButton did not toggle on after its pointer release.");
            Assert.That((bool)modelIsOn.GetValue(model)!, Is.True);

            Assert.That(root.TryGetLayoutBounds(rating, out LayoutBox ratingBounds), Is.True);
            double ratingX = ratingBounds.BorderBox.X + ratingBounds.BorderBox.Width * 0.3;
            double ratingY = ratingBounds.BorderBox.Y + ratingBounds.BorderBox.Height / 2;
            window.HandleInput(coordinator => coordinator.PointerMoved(ratingX, ratingY));
            window.HandleInput(coordinator => coordinator.PointerPressed(ratingX, ratingY));
            window.HandleInput(coordinator => coordinator.PointerReleased(ratingX, ratingY));
            Assert.That(rating.Score, Is.EqualTo(2),
                "A real hosted click in the second fitted star commits that score.");
            Assert.That((int)modelScore.GetValue(model)!, Is.EqualTo(2));
            Assert.That(scoreNotifications, Is.EqualTo(3));
            window.HandleInput(coordinator => coordinator.PointerMoved(ratingX, ratingY));
            window.HandleInput(coordinator => coordinator.PointerPressed(ratingX, ratingY));
            window.HandleInput(coordinator => coordinator.PointerReleased(ratingX, ratingY));
            Assert.That(scoreNotifications, Is.EqualTo(3), "Selecting the current score does not publish another value change.");
            Assert.That(activations, Is.EqualTo(2), "Both accepted pointer releases use the inherited activation route.");
            Label ratingLabel = (Label)Find("rating-label");
            Assert.That(root.TryGetLayoutBounds(ratingLabel, out LayoutBox ratingLabelBounds), Is.True);
            double labelX = ratingLabelBounds.BorderBox.X + ratingLabelBounds.BorderBox.Width / 2;
            double labelY = ratingLabelBounds.BorderBox.Y + ratingLabelBounds.BorderBox.Height / 2;
            Assert.That(window.TryFocus(combo), Is.True);
            window.HandleInput(coordinator => coordinator.PointerMoved(labelX, labelY));
            window.HandleInput(coordinator => coordinator.PointerPressed(labelX, labelY));
            window.HandleInput(coordinator => coordinator.PointerReleased(labelX, labelY));
            Assert.That(window.Coordinator!.TestingFocusedControl, Is.SameAs(rating),
                "Clicking the associated Rating label focuses that Rating from another field.");
            bool keyHandled = false;
            window.HandleInput(coordinator => keyHandled = coordinator.HandleFocusedKey(EditorKey.Right,
                repeat: false, shift: false, control: false, alt: false, super: false, shortcut: false));
            Assert.That(keyHandled, Is.True);
            Assert.That(rating.Score, Is.EqualTo(3));
            Assert.That((int)modelScore.GetValue(model)!, Is.EqualTo(3));

            Assert.That(root.TryGetLayoutBounds(rating, out LayoutBox hoveredRatingBounds), Is.True);
            CustomDrawImage fifthStar = StarImages(rating)[4];
            double stationaryPointerX = hoveredRatingBounds.ContentBox.X + fifthStar.Bounds.X +
                fifthStar.Bounds.Width / 2;
            double stationaryPointerY = hoveredRatingBounds.ContentBox.Y + fifthStar.Bounds.Y +
                fifthStar.Bounds.Height / 2;
            window.HandleInput(coordinator => coordinator.PointerMoved(stationaryPointerX, stationaryPointerY));
            Assert.That(StarImages(rating).Count(star => star.Image.Foreground == new RgbaColor(183, 121, 31, 255)),
                Is.EqualTo(5), "Hover previews the explicitly hovered fifth cell without changing the committed score.");
            Assert.That(rating.Score, Is.EqualTo(3));
            Assert.That((int)modelScore.GetValue(model)!, Is.EqualTo(3));

            Assert.That(window.TryFocus(rating), Is.True);
            keyHandled = false;
            window.HandleInput(coordinator => keyHandled = coordinator.HandleFocusedKey(EditorKey.Right,
                repeat: false, shift: false, control: false, alt: false, super: false, shortcut: false));
            Assert.That(keyHandled, Is.True);
            Assert.That(rating.Score, Is.EqualTo(4));
            Assert.That((int)modelScore.GetValue(model)!, Is.EqualTo(4));
            Assert.That(StarImages(rating).Count(star => star.Image.Foreground == new RgbaColor(183, 121, 31, 255)),
                Is.EqualTo(4), "The stationary pointer no longer overrides the score committed by keyboard input.");
            Assert.That(scoreNotifications, Is.EqualTo(5));

            rating.Maximum = 2;
            Assert.That(rating.Score, Is.EqualTo(2));
            Assert.That((int)modelScore.GetValue(model)!, Is.EqualTo(2));
            Assert.That(scoreNotifications, Is.EqualTo(6), "Clamping the bound score publishes one current value.");
            Assert.Throws<ArgumentOutOfRangeException>(() => rating.Score = 3);
            Assert.That(rating.Score, Is.EqualTo(2));
            Assert.That((int)modelScore.GetValue(model)!, Is.EqualTo(2));
            Assert.That(scoreNotifications, Is.EqualTo(6), "A rejected score does not change the model or raise a notification.");
            rating.Maximum = 5;

            int addressNotifications = 0;
            EventHandler addressChanged = (_, _) => addressNotifications++;
            addressEditor.AddressChanged += addressChanged;
            addressEditor.Address = new PostalAddress("12 Oak Road", "Leeds");
            Assert.That(addressNotifications, Is.Zero, "Loading the composite value does not publish an edit.");
            Label[] addressLabels = UiNode.EnumerateAllElements(addressEditor).OfType<Label>().ToArray();
            Label streetLabel = addressLabels.Single(label => label.Text == "Street");
            Label townLabel = addressLabels.Single(label => label.Text == "Town");
            TextBox street = streetLabel.Target as TextBox
                ?? throw new AssertionException("The address Street label does not target its TextBox.");
            TextBox town = townLabel.Target as TextBox
                ?? throw new AssertionException("The address Town label does not target its TextBox.");
            Label addressLabel = (Label)Find("address-label");
            Assert.That(window.TryFocus(combo), Is.True);
            ClickLabel(addressLabel);
            Assert.That(window.Coordinator!.TestingFocusedControl, Is.SameAs(street),
                "The Address label focuses the first field from another control.");
            Assert.That(window.TryFocus(combo), Is.True);
            ClickLabel(townLabel);
            Assert.That(window.Coordinator!.TestingFocusedControl, Is.SameAs(town),
                "The Town label focuses its field from another control.");
            Assert.That(window.TryFocus(combo), Is.True);
            ClickLabel((Label)Find("tags-label"));
            Assert.That(window.Coordinator.TestingFocusedControl, Is.SameAs(entry),
                "The TagEditor label focuses its entry field from another control.");
            street.Select(0, 2);
            Assert.Throws<ArgumentException>(() =>
                addressEditor.Address = new PostalAddress("88 Pine Road", "Bad\nTown"));
            Assert.That(street.Text, Is.EqualTo("12 Oak Road"));
            Assert.That(town.Text, Is.EqualTo("Leeds"));
            Assert.That((street.SelectionStart, street.SelectionLength), Is.EqualTo((0, 2)),
                "Rejecting the second address field preserves the existing Street selection.");
            Assert.That(addressNotifications, Is.Zero);
            town.Text = "York";
            Assert.That(addressEditor.Address.Town, Is.EqualTo("York"));
            Assert.That(addressNotifications, Is.EqualTo(1), "An ordinary field edit publishes one complete address value.");

            Button add = UiNode.EnumerateAllElements(tagEditor).OfType<Button>()
                .Single(button => button.Id == "add-tag");
            Assert.That(tagEditor.Tags,
                Is.EqualTo(["Avery from the platform team", "Morgan from design systems", "Riley from customer research"]));

            combo.SelectedIndex = 1;
            ShippingBillingBindingAcceptanceTests.ResizeHostedTestWindow(window, 470, 500);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(scrollPanel.Viewport.ViewportHeight, Is.LessThan(wideViewportHeight));
            Assert.That(root.TryGetLayoutBounds(scrollPanel.VerticalScrollBar, out LayoutBox narrowBarBounds), Is.True);
            Assert.That(narrowBarBounds.BorderBox.Height,
                Is.EqualTo(scrollPanel.Viewport.ViewportHeight).Within(1));

            ShippingBillingBindingAcceptanceTests.ResizeHostedTestWindow(window, 470, 344);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(scrollPanel.Viewport.MaximumScrollOffsetY, Is.GreaterThan(0));

            double maximumScrollOffset = scrollPanel.Viewport.MaximumScrollOffsetY;
            scrollPanel.Viewport.ScrollTo(maximumScrollOffset);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(scrollPanel.Viewport.Offset, Is.EqualTo(maximumScrollOffset).Within(0.01),
                "The allocated viewport can reach the end of its content.");
            Assert.That(root.TryGetLayoutBounds(scrollPanel.Viewport, out LayoutBox viewportAtEnd), Is.True);
            Assert.That(window.Coordinator!.TryGetDisplayPlacement(status, out LogicalBounds statusDisplayBounds,
                out LogicalBounds statusDisplayClip, completedLayoutOnly: true), Is.True);
            Assert.That(statusDisplayBounds.Intersects(viewportAtEnd.BorderBox), Is.True);
            Assert.That(statusDisplayClip.Intersects(statusDisplayBounds), Is.True,
                "The status line is reachable within the viewport at the committed end offset.");
            scrollPanel.Viewport.ScrollTo(0);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            ShippingBillingBindingAcceptanceTests.ResizeHostedTestWindow(window, 470, 500);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));

            Assert.That(root.TryGetLayoutBounds(header, out LayoutBox narrowHeader), Is.True);
            Assert.That(root.TryGetLayoutBounds(heading, out LayoutBox narrowHeading), Is.True);
            Assert.That(root.TryGetLayoutBounds(headerNote, out LayoutBox narrowHeaderNote), Is.True);
            Assert.That(root.TryGetLayoutBounds(grid, out LayoutBox narrowGrid), Is.True);
            Assert.That(root.TryGetLayoutBounds(left, out LayoutBox narrowLeft), Is.True);
            Assert.That(root.TryGetLayoutBounds(right, out LayoutBox narrowRight), Is.True);
            Assert.That(narrowHeader.BorderBox.Height, Is.GreaterThan(wideHeader.BorderBox.Height));
            Assert.That(narrowHeaderNote.BorderBox.Y, Is.GreaterThan(narrowHeading.BorderBox.Y));
            Assert.That(narrowGrid.BorderBox.Y, Is.GreaterThanOrEqualTo(narrowHeading.BorderBox.Bottom));
            Assert.That(narrowRight.BorderBox.X, Is.EqualTo(narrowLeft.BorderBox.X).Within(1));
            Assert.That(narrowRight.BorderBox.Y, Is.GreaterThan(narrowLeft.BorderBox.Y));
            Assert.That(combo.Text, Is.EqualTo("Delivery"));
            Assert.That(combo.SelectedIndex, Is.EqualTo(1));

            Assert.That(root.TryGetLayoutBounds(rating, out LayoutBox resizedRatingBounds), Is.True);
            LogicalBounds resizedContentBounds = resizedRatingBounds.ContentBox;
            ControlInspectionSnapshot ratingInspection = rating.CaptureInspection(new LogicalBounds(
                0, 0, resizedContentBounds.Width, resizedContentBounds.Height));
            ControlInspectionRegion fifthCell = ratingInspection.Regions.Single(region => region.Name == "star-5");
            Assert.That(fifthCell.Bounds.X + fifthCell.Bounds.Width / 2,
                Is.GreaterThan(resizedContentBounds.Width / 2), "The chosen region is visibly away from the whole-control centre.");
            double fifthCellX = resizedContentBounds.X + fifthCell.Bounds.X + fifthCell.Bounds.Width / 2;
            double fifthCellY = resizedContentBounds.Y + fifthCell.Bounds.Y + fifthCell.Bounds.Height / 2;
            bool fifthCellPressAdmitted = false;
            window.HandleInput(coordinator =>
            {
                coordinator.PointerMoved(fifthCellX, fifthCellY);
                fifthCellPressAdmitted = coordinator.PointerPressed(fifthCellX, fifthCellY);
                coordinator.PointerReleased(fifthCellX, fifthCellY);
            });
            Assert.That(fifthCellPressAdmitted, Is.True);
            Assert.That(rating.Score, Is.EqualTo(5));
            Assert.That((int)modelScore.GetValue(model)!, Is.EqualTo(5));
            Assert.That(scoreNotifications, Is.EqualTo(7));
            Assert.That((disabledRating.Maximum, disabledRating.Score, disabledRating.IsEnabled), Is.EqualTo((7, 0, false)),
                "Rating input and binding changes leave the disabled peer alone.");

            entry.Text = "Casey";
            add.DispatchClick();
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(tagEditor.Tags,
                Is.EqualTo(["Avery from the platform team", "Morgan from design systems", "Riley from customer research", "Casey"]));
            UiElement[] groups = UiNode.EnumerateAllElements(tagEditor)
                .Where(element => element.Classes.Contains("tag-editor-tag", StringComparer.Ordinal)).ToArray();
            Assert.That(groups, Has.Length.EqualTo(4));
            foreach (UiElement group in groups)
            {
                AssertBounds(group);
                Label caption = UiNode.EnumerateAllElements(group).OfType<Label>().Single();
                Button remove = UiNode.EnumerateAllElements(group).OfType<Button>().Single();
                AssertBounds(caption);
                AssertBounds(remove);
                Assert.That(root.TryGetLayoutBounds(group, out LayoutBox groupBox), Is.True);
                Assert.That(root.TryGetLayoutBounds(caption, out LayoutBox captionBox), Is.True);
                Assert.That(root.TryGetLayoutBounds(remove, out LayoutBox removeBox), Is.True);
                Assert.That(removeBox.BorderBox.Y, Is.EqualTo(groupBox.BorderBox.Y).Within(1));
                Assert.That(captionBox.BorderBox.X, Is.GreaterThanOrEqualTo(groupBox.BorderBox.X));
                Assert.That(captionBox.BorderBox.Y, Is.GreaterThanOrEqualTo(groupBox.BorderBox.Y));
                Assert.That(captionBox.BorderBox.Bottom, Is.LessThanOrEqualTo(groupBox.BorderBox.Bottom));
                Assert.That(captionBox.BorderBox.Right, Is.LessThanOrEqualTo(removeBox.BorderBox.X));
                Assert.That(removeBox.BorderBox.Right, Is.LessThanOrEqualTo(groupBox.BorderBox.Right + 0.01));
                Assert.That(groupBox.BorderBox.Width,
                    Is.EqualTo(captionBox.BorderBox.Width + 4 + removeBox.BorderBox.Width).Within(0.01));
            }
            Assert.That(root.TryGetLayoutBounds(groups[0], out LayoutBox firstGroupBounds), Is.True);
            Assert.That(root.TryGetLayoutBounds(groups[^1], out LayoutBox lastGroup), Is.True);
            Assert.That(root.TryGetLayoutBounds(groups[1], out LayoutBox secondGroupBounds), Is.True);
            Assert.That(root.TryGetLayoutBounds(groups[2], out LayoutBox thirdGroupBounds), Is.True);
            Assert.That(firstGroupBounds.BorderBox.Width, Is.Not.EqualTo(secondGroupBounds.BorderBox.Width));
            Assert.That(secondGroupBounds.BorderBox.Width, Is.Not.EqualTo(thirdGroupBounds.BorderBox.Width));
            Assert.That(secondGroupBounds.BorderBox.Y, Is.EqualTo(firstGroupBounds.BorderBox.Y).Within(1));
            Assert.That(thirdGroupBounds.BorderBox.Y, Is.EqualTo(firstGroupBounds.BorderBox.Y).Within(1));
            Assert.That(firstGroupBounds.BorderBox.Right, Is.LessThanOrEqualTo(secondGroupBounds.BorderBox.X));
            Assert.That(secondGroupBounds.BorderBox.Right, Is.LessThanOrEqualTo(thirdGroupBounds.BorderBox.X));
            Assert.That(lastGroup.BorderBox.Y, Is.GreaterThan(firstGroupBounds.BorderBox.Y),
                "The first three naturally sized groups fit on one line; Casey starts the next.");

            Assert.That(root.TryGetLayoutBounds(status, out LayoutBox statusWithTags), Is.True);
            UiElement fourthCaption = UiNode.EnumerateAllElements(groups[^1]).OfType<Label>().Single();
            Assert.That(root.TryGetLayoutBounds(fourthCaption, out LayoutBox fourthCaptionBounds), Is.True);
            double captionX = fourthCaptionBounds.BorderBox.X + fourthCaptionBounds.BorderBox.Width / 2;
            double captionY = fourthCaptionBounds.BorderBox.Y + fourthCaptionBounds.BorderBox.Height / 2;
            window.HandleInput(coordinator => coordinator.PointerMoved(captionX, captionY));
            window.HandleInput(coordinator => coordinator.PointerPressed(captionX, captionY));
            window.HandleInput(coordinator => coordinator.PointerReleased(captionX, captionY));
            Assert.That(tagEditor.Tags,
                Is.EqualTo(["Avery from the platform team", "Morgan from design systems", "Riley from customer research", "Casey"]));
            UiNode.EnumerateAllElements(groups[^1]).OfType<Button>().Single().DispatchClick();
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(tagEditor.Tags,
                Is.EqualTo(["Avery from the platform team", "Morgan from design systems", "Riley from customer research"]));
            Assert.That(root.TryGetLayoutBounds(status, out LayoutBox statusAfterCasey), Is.True);
            Assert.That(statusAfterCasey.BorderBox.Y, Is.LessThan(statusWithTags.BorderBox.Y));

            while (tagEditor.Tags.Count != 0)
            {
                UiElement firstGroup = UiNode.EnumerateAllElements(tagEditor)
                    .First(element => element.Classes.Contains("tag-editor-tag", StringComparer.Ordinal));
                UiNode.EnumerateAllElements(firstGroup).OfType<Button>().Single().DispatchClick();
                Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            }
            Assert.That(tagEditor.Tags, Is.Empty);
            AssertBounds(entry);
            Assert.That(root.TryGetLayoutBounds(status, out LayoutBox statusWithoutTags), Is.True);
            Assert.That(statusWithoutTags.BorderBox.Y, Is.LessThan(statusWithTags.BorderBox.Y));

            entry.Text = "Taylor";
            add.DispatchClick();
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(tagEditor.Tags, Is.EqualTo(["Taylor"]));
            Assert.That(root.TryGetLayoutBounds(status, out LayoutBox statusWithOneTag), Is.True);
            Assert.That(statusWithOneTag.BorderBox.Y, Is.GreaterThan(statusWithoutTags.BorderBox.Y));

            combo.Text = "Design draft";
            ShippingBillingBindingAcceptanceTests.ResizeHostedTestWindow(window, 840, 560);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(root.TryGetLayoutBounds(left, out LayoutBox restoredLeft), Is.True);
            Assert.That(root.TryGetLayoutBounds(right, out LayoutBox restoredRight), Is.True);
            Assert.That(restoredRight.BorderBox.X, Is.GreaterThan(restoredLeft.BorderBox.X));
            Assert.That(restoredRight.BorderBox.Y, Is.EqualTo(restoredLeft.BorderBox.Y).Within(1));
            Assert.That(combo.Text, Is.EqualTo("Design draft"));
            Assert.That(combo.SelectedIndex, Is.EqualTo(-1));

            Assert.That(tagEditor.AddTag("Repeated"), Is.True);
            Assert.That(tagEditor.AddTag("Middle"), Is.True);
            Assert.That(tagEditor.AddTag("Repeated"), Is.True);
            UiElement[] duplicateGroups = UiNode.EnumerateAllElements(tagEditor)
                .Where(element => element.Classes.Contains("tag-editor-tag", StringComparer.Ordinal)).ToArray();
            Button lastDuplicateRemove = UiNode.EnumerateAllElements(duplicateGroups[^1]).OfType<Button>().Single();
            lastDuplicateRemove.DispatchClick();
            Assert.That(tagEditor.Tags, Is.EqualTo(["Taylor", "Repeated", "Middle"]),
                "Removing the last duplicate leaves the earlier duplicate and the intervening tag.");

            var neighbourAddress = new AddressEditor { Id = "address-neighbour" };
            right.AddChild(neighbourAddress);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            double AddressRowGap(AddressEditor editor)
            {
                Label streetLabel = UiNode.EnumerateAllElements(editor).OfType<Label>()
                    .Single(label => label.Text == "Street");
                Label townLabel = UiNode.EnumerateAllElements(editor).OfType<Label>()
                    .Single(label => label.Text == "Town");
                TextBox streetField = streetLabel.Target as TextBox
                    ?? throw new AssertionException("The Street label has no TextBox target.");
                Assert.That(root.TryGetLayoutBounds(streetField, out LayoutBox streetBounds), Is.True);
                Assert.That(root.TryGetLayoutBounds(townLabel, out LayoutBox townBounds), Is.True);
                return townBounds.BorderBox.Y - streetBounds.BorderBox.Bottom;
            }

            double defaultAddressGap = AddressRowGap(addressEditor);
            double neighbourAddressGap = AddressRowGap(neighbourAddress);
            Assert.That(defaultAddressGap, Is.EqualTo(4).Within(0.01));
            Assert.That(neighbourAddressGap, Is.EqualTo(4).Within(0.01));
            addressEditor.AddClass("wide-address");
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(AddressRowGap(addressEditor), Is.EqualTo(20).Within(0.01));
            Assert.That(AddressRowGap(neighbourAddress), Is.EqualTo(neighbourAddressGap).Within(0.01));
            addressEditor.RemoveClass("wide-address");
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(AddressRowGap(addressEditor), Is.EqualTo(defaultAddressGap).Within(0.01));
            Assert.That(AddressRowGap(neighbourAddress), Is.EqualTo(neighbourAddressGap).Within(0.01));

            Assert.That(root.TryGetLayoutBounds(status, out LayoutBox statusWithAddress), Is.True);
            addressEditor.AddClass("address-editor-hidden");
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(root.TryGetLayoutBounds(status, out LayoutBox statusWithoutAddress), Is.True);
            Assert.That(statusWithoutAddress.BorderBox.Y, Is.LessThan(statusWithAddress.BorderBox.Y));
            addressEditor.RemoveClass("address-editor-hidden");
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(root.TryGetLayoutBounds(status, out LayoutBox restoredStatus), Is.True);
            Assert.That(restoredStatus.BorderBox.Y, Is.EqualTo(statusWithAddress.BorderBox.Y).Within(1));
            Assert.That(addressEditor.Address, Is.EqualTo(new PostalAddress("12 Oak Road", "York")));

            town.IsEnabled = false;
            addressEditor.IsEnabled = false;
            Assert.That(ControlEnabledState.IsEnabled(street), Is.False);
            Assert.That(ControlEnabledState.IsEnabled(town), Is.False);
            addressEditor.IsEnabled = true;
            Assert.That(ControlEnabledState.IsEnabled(street), Is.True);
            Assert.That(ControlEnabledState.IsEnabled(town), Is.False,
                "Re-enabling AddressEditor preserves the Town field's local disabled choice.");
            town.IsEnabled = true;

            window.RequestClose();
            Assert.That(tagEditor.IsDisposed, Is.True);
            Assert.That(indicator.IsDisposed, Is.True);
            Assert.That(rating.IsDisposed, Is.True);
            Assert.That(addressEditor.IsDisposed, Is.True);
            Assert.That(neighbourAddress.IsDisposed, Is.True);
            Assert.That(combo.IsDisposed, Is.True);

            UiElement Find(string id) => UiNode.EnumerateAllElements(root).Single(element => element.Id == id);
            void AssertBounds(UiElement element)
            {
                Assert.That(root.TryGetLayoutBounds(element, out LayoutBox bounds), Is.True, $"{element.Id} must have first layout.");
                Assert.That(bounds.BorderBox.Width, Is.GreaterThan(0));
                Assert.That(bounds.BorderBox.Height, Is.GreaterThan(0));
            }
            void ClickLabel(Label label)
            {
                Assert.That(root.TryGetLayoutBounds(label, out LayoutBox bounds), Is.True);
                double x = bounds.BorderBox.X + bounds.BorderBox.Width / 2;
                double y = bounds.BorderBox.Y + bounds.BorderBox.Height / 2;
                window.HandleInput(coordinator => coordinator.PointerMoved(x, y));
                window.HandleInput(coordinator => coordinator.PointerPressed(x, y));
                window.HandleInput(coordinator => coordinator.PointerReleased(x, y));
            }
        });
    }

    private sealed class SupersededButton : Button
    {
        public SupersededButton() { }
    }

    private static long TransformStartTimestamp(UiElement element)
    {
        Assert.That(element.HasActiveTransformTransition, Is.True);
        object state = typeof(UiElement).GetField("_additionalTransitionState", InstanceMembers)?.GetValue(element)
            ?? throw new InvalidOperationException("The transform transition state is unavailable.");
        object transition = state.GetType().GetProperty("TransformTransition", InstanceMembers)?.GetValue(state)
            ?? throw new InvalidOperationException("The transform transition is unavailable.");
        return (long)(transition.GetType().GetProperty("StartTimestamp", InstanceMembers)?.GetValue(transition)
            ?? throw new InvalidOperationException("The transform transition start timestamp is unavailable."));
    }

    private sealed class RatingBindingModel : INotifyPropertyChanged
    {
        private int _score;

        public event PropertyChangedEventHandler? PropertyChanged;

        public int Score
        {
            get => _score;
            set
            {
                if (_score == value) return;
                _score = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Score)));
            }
        }
    }

    private static UiElement CreateRegisteredStyleComponent()
    {
        var component = new UiElement { Tag = "section" };
        var child = new UiElement { Tag = "label" };
        child.AddClass("registered-child");
        component.AddChild(child);
        return component;
    }
}
