using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Html;
using Gubb.Layout;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Project.Tests;

public sealed partial class ShippingBillingBindingAcceptanceTests
{
    [TestCase("FixedTechnicalTable", "fixed-technical-table.html")]
    [TestCase("AutomaticTechnicalTable", "automatic-technical-table.html")]
    public void Shared_technical_tables_wrap_and_restore_the_later_description(
        string sampleFolder, string htmlFile)
    {
        using PreparedUi prepared = PrepareTableSample(sampleFolder, htmlFile, static () => { });
        UiInstance instance = prepared.Instance;
        var form = new HostedTableSampleForm(prepared, 900, 760);

        RunActualForm(form, window =>
        {
            UiRoot root = window.Content.Root;
            UiElement description = instance.Find<UiElement>("cell-publish-description")!;
            UiElement footer = instance.Find<UiElement>("footer-state")!;
            UiElement ownerHeader = instance.Find<UiElement>("head-owner")!;
            UiElement descriptionHeader = instance.Find<UiElement>("head-description")!;
            UiElement following = instance.Find<UiElement>("following-note")!;

            int DescriptionLineCount() => window.Coordinator!.GetCompletedBlockLayout()!
                .PreparedInline[description].Text.Text.Lines.Count;

            void AssertFooterAndFollowingNote()
            {
                Assert.That(root.TryGetLayoutBounds(footer, out LayoutBox footerBox), Is.True);
                Assert.That(root.TryGetLayoutBounds(ownerHeader, out LayoutBox ownerBox), Is.True);
                Assert.That(root.TryGetLayoutBounds(descriptionHeader, out LayoutBox descriptionBox), Is.True);
                Assert.That(root.TryGetLayoutBounds(following, out LayoutBox followingBox), Is.True);
                Assert.That(footerBox.BorderBox.X, Is.EqualTo(ownerBox.BorderBox.X).Within(1));
                Assert.That(footerBox.BorderBox.Right, Is.EqualTo(descriptionBox.BorderBox.Right).Within(1));
                Assert.That(followingBox.BorderBox.Y, Is.GreaterThanOrEqualTo(footerBox.BorderBox.Bottom));
            }

            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(root.TryGetLayoutBounds(description, out LayoutBox wide), Is.True);
            int wideLineCount = DescriptionLineCount();
            AssertFooterAndFollowingNote();

            ResizeHostedTestWindow(window, 470, 760);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(root.TryGetLayoutBounds(description, out LayoutBox narrow), Is.True);
            int narrowLineCount = DescriptionLineCount();
            Assert.That(narrow.BorderBox.Width, Is.LessThan(wide.BorderBox.Width));
            Assert.That(narrowLineCount, Is.GreaterThan(wideLineCount));
            AssertFooterAndFollowingNote();

            ResizeHostedTestWindow(window, 900, 760);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(root.TryGetLayoutBounds(description, out LayoutBox restored), Is.True);
            int restoredLineCount = DescriptionLineCount();
            Assert.That(restored.BorderBox.Width, Is.EqualTo(wide.BorderBox.Width).Within(1));
            Assert.That(restoredLineCount, Is.EqualTo(wideLineCount));
            AssertFooterAndFollowingNote();

            window.RequestClose();
            Assert.That(window.State, Is.EqualTo(UiWindowState.Closed));
        }, prepareTextGeometry: true);
    }

    [Test]
    public void Technical_reference_inspect_uses_its_scrolled_displayed_position()
    {
        int inspectCalls = 0;
        using PreparedUi prepared = PrepareTableSample("TechnicalReference", "technical-reference.html",
            () => inspectCalls++);
        UiInstance instance = prepared.Instance;
        var form = new HostedTableSampleForm(prepared, 900, 1100);

        RunActualForm(form, window =>
        {
            UiRoot root = window.Content.Root;
            UiElement pane = instance.Find<UiElement>("pane")!;
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(root.TryGetLayoutBounds(pane, out LayoutBox widePane), Is.True);

            ResizeHostedTestWindow(window, 470, 1100);
            UiElement inspect = instance.Find<UiElement>("inspect-action")!;
            UiElement footer = instance.Find<UiElement>("footer-summary")!;
            UiElement firstHeader = instance.Find<UiElement>("head-record")!;
            UiElement lastHeader = instance.Find<UiElement>("head-description")!;
            UiElement following = instance.Find<UiElement>("following-note")!;

            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(root.TryGetLayoutBounds(footer, out LayoutBox footerBox), Is.True);
            Assert.That(root.TryGetLayoutBounds(firstHeader, out LayoutBox firstHeaderBox), Is.True);
            Assert.That(root.TryGetLayoutBounds(lastHeader, out LayoutBox lastHeaderBox), Is.True);
            Assert.That(root.TryGetLayoutBounds(following, out LayoutBox followingBox), Is.True);
            Assert.That(footerBox.BorderBox.X, Is.EqualTo(firstHeaderBox.BorderBox.X).Within(1));
            Assert.That(footerBox.BorderBox.Right, Is.EqualTo(lastHeaderBox.BorderBox.Right).Within(1));
            Assert.That(followingBox.BorderBox.Y, Is.GreaterThanOrEqualTo(footerBox.BorderBox.Bottom));

            Assert.That(root.TryGetLayoutBounds(pane, out LayoutBox paneLayout), Is.True);
            Assert.That(paneLayout.BorderBox.Width, Is.LessThan(widePane.BorderBox.Width));
            Assert.That(root.TryGetLayoutBounds(inspect, out LayoutBox inspectLayout), Is.True);
            double verticalOffset = Math.Max(0,
                inspectLayout.BorderBox.Y + inspectLayout.BorderBox.Height / 2
                - paneLayout.BorderBox.Y - paneLayout.BorderBox.Height / 2);
            pane.ScrollTo(0, verticalOffset);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(pane.ScrollOffsetY, Is.GreaterThan(0));
            ControlCoordinator coordinator = window.Coordinator!;
            Assert.That(coordinator.TryGetDisplayPlacement(inspect, out LogicalBounds initialBounds,
                out LogicalBounds initialClip, completedLayoutOnly: true), Is.True);
            LogicalBounds initialVisible = initialBounds.Intersect(initialClip);
            Assert.That(initialVisible.Width, Is.GreaterThan(0));
            Assert.That(initialVisible.Height, Is.GreaterThan(0));
            double oldX = initialVisible.X + initialVisible.Width / 2;
            double oldY = initialVisible.Y + initialVisible.Height / 2;

            pane.ScrollTo(initialBounds.Width, pane.ScrollOffsetY);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(pane.ScrollOffsetX, Is.GreaterThan(0));
            Assert.That(coordinator.TryGetDisplayPlacement(inspect, out LogicalBounds movedBounds,
                out LogicalBounds movedClip, completedLayoutOnly: true), Is.True);
            LogicalBounds movedVisible = movedBounds.Intersect(movedClip);
            Assert.That(movedVisible.Width, Is.GreaterThan(0));
            Assert.That(movedVisible.Height, Is.GreaterThan(0));
            Assert.That(movedVisible.Contains(oldX, oldY), Is.False);

            window.HandleInput(current =>
            {
                current.PointerMoved(oldX, oldY);
                current.PointerPressed(oldX, oldY);
                current.PointerReleased(oldX, oldY);
            });
            Assert.That(inspectCalls, Is.Zero,
                "The former displayed button position must not activate the scrolled button.");

            double currentX = movedVisible.X + movedVisible.Width / 2;
            double currentY = movedVisible.Y + movedVisible.Height / 2;
            bool pressAdmitted = false;
            window.HandleInput(current =>
            {
                current.PointerMoved(currentX, currentY);
                pressAdmitted = current.PointerPressed(currentX, currentY);
                current.PointerReleased(currentX, currentY);
            });
            Assert.That(pressAdmitted, Is.True);
            Assert.That(inspectCalls, Is.EqualTo(1));

            window.RequestClose();
            Assert.That(window.State, Is.EqualTo(UiWindowState.Closed));
        }, prepareTextGeometry: true);
    }

    private static PreparedUi PrepareTableSample(string sampleFolder, string htmlFile, Action inspectAction)
    {
        string repository = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory,
            "..", "..", "..", "..", ".."));
        string path = Path.Combine(repository, "samples", "Shared", sampleFolder, htmlFile);
        CompiledUiDescription compiled = HtmlUiCompiler.Compile(File.ReadAllText(path), path, includeSourceMap: true);

        using var encoded = new MemoryStream();
        CompiledUiCodec.Write(encoded, compiled);
        encoded.Position = 0;
        return CompiledUiLoader.Prepare(CompiledUiCodec.Read(encoded), new Dictionary<string, EventHandler>
        {
            ["designer-noop"] = (_, _) => inspectAction()
        });
    }

    private sealed class HostedTableSampleForm(PreparedUi prepared, int width, int height)
        : UiForm(new UiWindowOptions("Hosted table sample", width, height),
            () => prepared.Instance, prepared.StyleSheet);
}
