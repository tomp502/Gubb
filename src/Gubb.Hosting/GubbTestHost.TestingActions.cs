using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.UiPilot.Protocol;
using Gubb.Ui;

namespace Gubb.Hosting;

public static partial class GubbTestHost
{
    internal static TestingSliderActionAdmission GetTestingSliderAction(UiWindow owner, TestingSliderActionTarget target,
        UiElement element, long identity, long attachment, bool enabled, bool visible, bool inputBlocked,
        LogicalBounds? bounds, LogicalBounds? clippedBounds, ControlCoordinator coordinator,
        UiNativeInputFacts facts, bool surfaceVisible)
    {
        if (element.IsDisposed || element.AttachmentVersion != attachment)
            return new TestingSliderActionAdmission("stale", false, identity, attachment,
                target.CurrentValue, target.TargetValue, Detail: "The selected Slider identity or attachment changed.");

        Control control;
        int minimum;
        int maximum;
        int currentValue;
        int? otherValue;
        double thumbSize;
        switch (element)
        {
            case Slider slider:
                control = slider;
                minimum = slider.Minimum;
                maximum = slider.Maximum;
                currentValue = slider.Value;
                otherValue = null;
                thumbSize = slider.EffectiveThumbSize;
                break;
            case RangeSlider range:
                control = range;
                minimum = range.Minimum;
                maximum = range.Maximum;
                currentValue = target.LowerThumb ? range.LowerValue : range.UpperValue;
                otherValue = target.LowerThumb ? range.UpperValue : range.LowerValue;
                thumbSize = range.EffectiveThumbSize;
                break;
            default:
                return new TestingSliderActionAdmission("unsupported", false, identity, attachment,
                    target.CurrentValue, target.TargetValue, Detail: "Selected thumb dragging supports Slider and RangeSlider only.");
        }

        bool invalidTargetKind = otherValue is null && target.LowerThumb;
        bool changedOtherEnd = target.OtherValue != otherValue;
        bool changedCurrentEnd = !target.ContinueCapture && target.CurrentValue != currentValue;
        if (target.Identity != identity || target.Attachment != attachment || invalidTargetKind ||
            changedOtherEnd || changedCurrentEnd)
            return new TestingSliderActionAdmission("stale", false, identity, attachment,
                target.CurrentValue, target.TargetValue, Detail: "The selected Slider identity, attachment or current value changed.");
        bool outsideRange = target.TargetValue < minimum || target.TargetValue > maximum;
        bool crossesOtherEnd = otherValue is int otherEndValue &&
            (target.LowerThumb ? target.TargetValue > otherEndValue : target.TargetValue < otherEndValue);
        if (outsideRange || crossesOtherEnd)
            return new TestingSliderActionAdmission("invalid", false, identity, attachment,
                target.CurrentValue, target.TargetValue, Detail: "The target value is outside the current Slider range.");
        if (!target.ContinueCapture && target.TargetValue == currentValue)
            return new TestingSliderActionAdmission("no-op", false, identity, attachment,
                target.CurrentValue, target.TargetValue, Detail: "The target is already the current Slider value.");
        if (!enabled || !visible ||
            !coordinator.TryGetDisplayPlacement(control, out _, out LogicalBounds contentClip, completedLayoutOnly: true) ||
            contentClip.Width <= 0 || contentClip.Height <= 0)
            return new TestingSliderActionAdmission("blocked", false, identity, attachment,
                target.CurrentValue, target.TargetValue, Detail: "The Slider is disabled, hidden, clipped or has no committed content bounds.");

        LogicalBounds content = coordinator.GetContentBounds(control);
        if (!double.IsFinite(content.X) || !double.IsFinite(content.Y) || !double.IsFinite(content.Width) ||
            !double.IsFinite(content.Height) || content.Width < 0 || content.Height < 0)
            return new TestingSliderActionAdmission("blocked", false, identity, attachment,
                target.CurrentValue, target.TargetValue, Detail: "The Slider content bounds are invalid.");

        if (!double.IsFinite(thumbSize) || thumbSize <= 0)
            return new TestingSliderActionAdmission("blocked", false, identity, attachment,
                target.CurrentValue, target.TargetValue, Detail: "The Slider thumb width is invalid.");

        if (target.ContinueCapture)
        {
            if (!facts.NativeInputBlocked)
                return new TestingSliderActionAdmission(target.ExpectedCaptureGeneration is null ? "not-ready" : "stale",
                    false, identity, attachment, target.CurrentValue, target.TargetValue,
                    Detail: target.ExpectedCaptureGeneration is null
                        ? "The native window capture has not reached the Slider owner yet."
                        : "The native window capture ended before the admitted Slider move completed.");
            if (!coordinator.TryGetCurrentSliderCapture(control, attachment, out double captureX, out double captureY,
                out long captureGeneration))
            {
                if (target.ExpectedCaptureGeneration is null && !coordinator.HasInputOwner)
                    return new TestingSliderActionAdmission("not-ready", false, identity, attachment,
                        target.CurrentValue, target.TargetValue, Detail: "The native down event has not reached the control coordinator yet.");
                return new TestingSliderActionAdmission("stale", false, identity, attachment,
                    target.CurrentValue, target.TargetValue, Detail: "The native capture is no longer owned by a Slider interaction.");
            }
            if (!owner.CanAdmitSliderCaptureContinuation(facts, surfaceVisible))
                return new TestingSliderActionAdmission("stale", false, identity, attachment,
                    target.CurrentValue, target.TargetValue, Detail: "The window no longer admits native input for this capture.");
            if (target.ExpectedCaptureX is not { } expectedCaptureX || target.ExpectedCaptureY is not { } expectedCaptureY ||
                target.ExpectedCaptureGeneration is { } expectedGeneration && captureGeneration != expectedGeneration)
                return new TestingSliderActionAdmission("stale", false, identity, attachment,
                    target.CurrentValue, target.TargetValue, Detail: "The exact Slider no longer owns the expected native capture point.");

            bool atExpected = Math.Abs(captureX - expectedCaptureX) <= 1e-6 && Math.Abs(captureY - expectedCaptureY) <= 1e-6;
            if (!atExpected)
            {
                bool stillAtPrevious = target.ExpectedCaptureGeneration is not null &&
                    target.PreviousCaptureX is { } previousX && target.PreviousCaptureY is { } previousY &&
                    Math.Abs(captureX - previousX) <= 1e-6 && Math.Abs(captureY - previousY) <= 1e-6;
                if (stillAtPrevious)
                    return new TestingSliderActionAdmission("not-ready", false, identity, attachment,
                        currentValue, target.TargetValue, Detail: "The captured pointer move is still pending.")
                    { CaptureActive = true, CaptureX = captureX, CaptureY = captureY, CaptureGeneration = captureGeneration };
                return new TestingSliderActionAdmission("stale", false, identity, attachment,
                    target.CurrentValue, target.TargetValue, Detail: "The captured pointer moved to an unexpected point.");
            }

            if (target.ExpectedEndX is not { } destinationX || !double.IsFinite(destinationX) ||
                target.ExpectedEndY is not { } destinationY || !double.IsFinite(destinationY) ||
                target.ExpectedGrabOffset is not { } expectedGrabOffset || expectedGrabOffset < 0 || expectedGrabOffset > thumbSize ||
                SliderTrackGeometry.ValueFromPoint(destinationX - expectedGrabOffset + thumbSize / 2,
                    content, thumbSize, minimum, maximum, currentValue) != target.TargetValue ||
                GubbTestHost.FindTestHit(coordinator, control, content.Intersect(contentClip),
                    new TestingRequest(null, destinationX, destinationY)) is null)
                return new TestingSliderActionAdmission("blocked", false, identity, attachment,
                    target.CurrentValue, target.TargetValue, Detail: "The realised Slider destination is no longer admitted by the live hit test.");
            return new TestingSliderActionAdmission("captured", true, identity, attachment,
                currentValue, target.TargetValue, EndX: destinationX, EndY: destinationY)
            {
                CaptureActive = true,
                CaptureX = captureX,
                CaptureY = captureY,
                CaptureGeneration = captureGeneration,
                GrabOffset = target.ExpectedGrabOffset,
                ThumbWidth = thumbSize
            };
        }

        if (inputBlocked || target.ExpectedCaptureX.HasValue || target.ExpectedCaptureY.HasValue)
            return new TestingSliderActionAdmission("blocked", false, identity, attachment,
                target.CurrentValue, target.TargetValue, Detail: "A fresh Slider drag cannot start while input is owned or capture coordinates were supplied.");

        double travel = content.Width - thumbSize;
        long valueRange = (long)maximum - minimum;
        if (!double.IsFinite(travel) || travel <= 0 || valueRange <= 0 || content.Height <= 0)
            return new TestingSliderActionAdmission("blocked", false, identity, attachment,
                target.CurrentValue, target.TargetValue, Detail: "The Slider has no usable thumb track.");
        LogicalBounds thumb = otherValue.HasValue
            ? ((RangeSlider)control).GetPointerThumbBounds(content, target.LowerThumb, thumbSize)
            : ((Slider)control).GetPointerThumbBounds(content, thumbSize);
        double centreX = thumb.X + thumb.Width / 2;
        double startX = target.ExpectedStartX ?? centreX;
        double hitY = target.ExpectedStartY ?? thumb.Y + thumb.Height / 2;
        double endX = target.ExpectedEndX ?? content.X + SliderTrackGeometry.ThumbCentre(
            target.TargetValue, minimum, maximum, content.Width, thumbSize);
        double endY = target.ExpectedEndY ?? content.Y + content.Height / 2;
        bool startOnThumb = SliderTrackGeometry.ContainsPoint(thumb, startX, hitY);
        if (otherValue is { } distinctOtherValue && currentValue != distinctOtherValue)
        {
            LogicalBounds otherThumb = ((RangeSlider)control).GetPointerThumbBounds(content, !target.LowerThumb, thumbSize);
            bool startAlsoHitsOtherThumb = SliderTrackGeometry.ContainsPoint(otherThumb, startX, hitY);
            if (startAlsoHitsOtherThumb)
                return new TestingSliderActionAdmission("blocked", false, identity, attachment,
                    target.CurrentValue, target.TargetValue,
                    Detail: "The RangeSlider start point also hits the other thumb.");
        }
        double grabOffset = startX - thumb.X;
        double valueX = endX - grabOffset + thumbSize / 2;
        bool reachableValue = SliderTrackGeometry.ValueFromPoint(valueX, content, thumbSize,
            minimum, maximum, currentValue) == target.TargetValue;
        bool startHit = startOnThumb && GubbTestHost.FindTestHit(coordinator, control, content.Intersect(contentClip),
            new TestingRequest(null, startX, hitY)) is not null;
        bool endHit = GubbTestHost.FindTestHit(coordinator, control, content.Intersect(contentClip),
            new TestingRequest(null, endX, endY)) is not null;
        return startHit && endHit && reachableValue
            ? new TestingSliderActionAdmission("ok", true, identity, attachment,
                target.CurrentValue, target.TargetValue, startX, hitY, endX, endY)
            { GrabOffset = grabOffset, ThumbWidth = thumbSize }
            : new TestingSliderActionAdmission("blocked", false, identity, attachment,
                target.CurrentValue, target.TargetValue,
                Detail: "The realised thumb or target point is not admitted, or it cannot produce the requested integer value.");
    }

    internal static TestingSplitContainerState CreateTestingSplitContainerState(SplitContainer split,
        SplitContainer.TestingObservation observation)
    {
        static TestingBounds ToBounds(LogicalBounds value) => new(value.X, value.Y, value.Width, value.Height);
        return new TestingSplitContainerState(split.Orientation == SplitOrientation.LeftRight ? "left-right" : "top-bottom",
            TestingElementReader.TestingIdentity(split.Divider),
            split.Divider.AttachmentVersion,
            TestingElementReader.TestingIdentity(split.FirstPane),
            split.FirstPane.AttachmentVersion,
            TestingElementReader.TestingIdentity(split.SecondPane),
            split.SecondPane.AttachmentVersion,
            ToBounds(observation.ContainerBounds), ToBounds(observation.ContainerClip),
            ToBounds(observation.DividerBounds), ToBounds(observation.DividerClip),
            observation.FirstSize, observation.SecondSize, split.PreferredFirstSize, split.FirstPaneMinimum,
            split.SecondPaneMinimum, split.DividerThickness, observation.CaptureActive, observation.OperationIdentity,
            observation.PointerX, observation.PointerY);
    }

    internal static bool TryGetTestingSplitObservation(SplitContainer split, ControlCoordinator coordinator,
        out SplitContainer.TestingObservation observation)
    {
        observation = default;
        if (!coordinator.TryGetCompletedOwnerLayout(split, split.Divider, out BlockLayoutResult layout)) return false;
        (LogicalBounds viewport, bool hasHostViewport, _, double pointerX, double pointerY) = coordinator.TestingPointerRouteState;
        bool active = coordinator.TryGetActivePhysicalPointerOperation(split, split.Divider, out object? token);
        return split.TryGetTestingObservation(layout, hasHostViewport ? viewport : null, active ? split : null, token,
            (ControlCoordinator.InputOwner)coordinator.CurrentInputOwner, pointerX, pointerY,
            coordinator, out observation);
    }

    internal static TestingSplitDividerAdmission GetTestingSplitDividerAction(UiWindow owner, TestingSplitDividerTarget target,
        UiElement element, long identity, long attachment, bool enabled, bool visible, bool inputBlocked,
        ControlCoordinator coordinator, UiNativeInputFacts facts, bool surfaceVisible,
        SplitContainer.TestingObservation? observedSplit, TestingSplitContainerState? splitState)
    {
        TestingSplitDividerAdmission Refused(string status, string detail) => new(status, false,
            identity, attachment, target.Orientation, target.CurrentFirstSize, target.TargetFirstSize,
            null, null, Detail: detail);
        if (element is not SplitContainer split)
            return Refused("unsupported", "Scoped divider input supports SplitContainer only.");
        if (target.Identity != identity || target.Attachment != attachment || split.AttachmentVersion != attachment ||
            target.Orientation != (split.Orientation == SplitOrientation.LeftRight ? "left-right" : "top-bottom"))
            return Refused("stale", "The selected SplitContainer identity, attachment or orientation changed.");
        if (!enabled || !visible || !split.CanResize)
            return Refused("blocked", "The SplitContainer is disabled or hidden.");
        if (observedSplit is not { } observation)
            return Refused("not-ready", "The SplitContainer has no current committed divider geometry.");
        LogicalBounds containerClip = observation.ContainerClip;
        LogicalBounds dividerBounds = observation.DividerBounds;
        LogicalBounds dividerClip = observation.DividerClip;
        double firstSize = observation.FirstSize, secondSize = observation.SecondSize;
        bool captureActive = observation.CaptureActive;
        long? captureOperation = observation.OperationIdentity;
        double? pointerX = observation.PointerX, pointerY = observation.PointerY;

        if (Math.Abs(firstSize - target.CurrentFirstSize) > 1e-6 &&
            !((target.ContinueCapture || target.ExpectRelease) && Math.Abs(firstSize - target.TargetFirstSize) <= 1e-6))
            return Refused("stale", "The committed first-pane size changed from the expected operation state.");
        if (splitState is not { } exactSplit)
            return Refused("stale", "The exact SplitContainer divider or pane identity changed.");

        if (exactSplit.DividerIdentity != target.DividerIdentity ||
            exactSplit.DividerAttachment != target.DividerAttachment ||
            exactSplit.FirstPaneIdentity != target.FirstPaneIdentity || exactSplit.FirstPaneAttachment != target.FirstPaneAttachment ||
            exactSplit.SecondPaneIdentity != target.SecondPaneIdentity || exactSplit.SecondPaneAttachment != target.SecondPaneAttachment)
            return Refused("stale", "The exact SplitContainer divider or pane identity changed.");
        if (target.ExpectRelease)
        {
            bool released = target.ExpectedOperationIdentity is { } releasedIdentity && releasedIdentity > 0 &&
                split.LastReleasedPointerOperationIdentity == releasedIdentity && !coordinator.HasInputOwner &&
                !captureActive && Math.Abs(firstSize - target.TargetFirstSize) <= 1e-6;
            return released
                ? new TestingSplitDividerAdmission("released", true, identity, attachment, target.Orientation,
                    firstSize, target.TargetFirstSize, null, null,
                    CurrentSecondSize: secondSize, OperationIdentity: target.ExpectedOperationIdentity)
                : Refused("not-ready", "The exact SplitContainer divider release is still pending.");
        }
        if (target.ContinueCapture)
        {
            if (!owner.CanAdmitListViewResizeCapture(coordinator, facts, surfaceVisible) || !captureActive ||
                target.ExpectedOperationIdentity is { } expectedOperation && captureOperation != expectedOperation)
                return Refused(target.ExpectedOperationIdentity is null ? "not-ready" : "stale",
                    "The exact SplitContainer divider capture ended or another input owner took over.");
            double requestedX = Math.Abs((pointerX ?? double.NaN) - target.ExpectedEndX!.Value) <= 1e-6
                ? target.ExpectedEndX.Value : target.ExpectedStartX!.Value;
            double requestedY = Math.Abs((pointerY ?? double.NaN) - target.ExpectedEndY!.Value) <= 1e-6
                ? target.ExpectedEndY.Value : target.ExpectedStartY!.Value;
            if (Math.Abs((pointerX ?? double.NaN) - requestedX) > 1e-6 ||
                Math.Abs((pointerY ?? double.NaN) - requestedY) > 1e-6)
                return Refused("stale", "The active SplitContainer divider capture moved to an unexpected point.");
            return new TestingSplitDividerAdmission("captured", true, identity, attachment,
                target.Orientation, firstSize, target.TargetFirstSize,
                new(dividerBounds.X, dividerBounds.Y, dividerBounds.Width, dividerBounds.Height),
                new(dividerClip.X, dividerClip.Y, dividerClip.Width, dividerClip.Height),
                target.ExpectedStartX, target.ExpectedStartY, target.ExpectedEndX, target.ExpectedEndY,
                captureOperation, secondSize);
        }
        if (inputBlocked || !owner.CanAdmitListViewResizeStart(coordinator, facts, surfaceVisible))
            return Refused("blocked", "Another native gesture, capture, modal or close blocker prevents a divider drag.");
        if (observation.PointerGeometry is not { } geometry)
            return Refused("blocked", "stage=preconditions");
        if (Math.Abs(geometry.UsedFirstSize - firstSize) > 1e-6 ||
            Math.Abs(geometry.UsedFirstSize - target.CurrentFirstSize) > 1e-6 ||
            target.TargetFirstSize < split.FirstPaneMinimum || target.TargetFirstSize > geometry.MaximumFirstSize ||
            Math.Abs(target.TargetFirstSize - geometry.UsedFirstSize) < 1e-6)
            return Refused("blocked", "stage=preconditions");

        bool horizontal = split.Orientation == SplitOrientation.LeftRight;
        if (!observation.SupportsUnitPointerDelta)
            return Refused("unsupported", "UiPilot split divider input requires an unscaled movement axis.");

        LogicalBounds b = geometry.DisplayedDivider;
        LogicalBounds visibleContainer = observation.ContainerBounds.Intersect(containerClip);
        LogicalBounds visibleDivider = b.Intersect(dividerClip);
        double left = visibleDivider.X, top = visibleDivider.Y;
        double right = visibleDivider.Right, bottom = visibleDivider.Bottom;
        double startX = target.ExpectedStartX ?? left + (right - left) / 2;
        double startY = target.ExpectedStartY ?? top + (bottom - top) / 2;
        double expectedDelta = target.TargetFirstSize - firstSize;
        double endX = target.ExpectedEndX ?? startX + (horizontal ? expectedDelta : 0);
        double endY = target.ExpectedEndY ?? startY + (horizontal ? 0 : expectedDelta);
        string stage = "coordinates";
        TestingSplitDividerAdmission RefusedPoint()
        {
            string detail = FormattableString.Invariant(
                $"stage={stage}; divider=({b.X:R},{b.Y:R},{b.Width:R},{b.Height:R}); clip=({visibleDivider.X:R},{visibleDivider.Y:R},{visibleDivider.Width:R},{visibleDivider.Height:R}); start=({startX:R},{startY:R}); end=({endX:R},{endY:R})");
            return Refused("blocked", detail);
        }
        if (!double.IsFinite(startX) || !double.IsFinite(startY) ||
            !double.IsFinite(endX) || !double.IsFinite(endY)) return RefusedPoint();
        stage = "delta";
        double actualDelta = horizontal ? endX - startX : endY - startY;
        if (!split.TryGetPreferredForPointerDelta(geometry, actualDelta, out double projectedFirstSize) ||
            !double.IsFinite(target.TargetFirstSize) || Math.Abs(projectedFirstSize - target.TargetFirstSize) > 1e-6)
            return RefusedPoint();
        stage = "visible-clip";
        if (visibleDivider.Width <= 0 || visibleDivider.Height <= 0) return RefusedPoint();
        stage = "start-hit";
        if (startX < left || startX >= right || startY < top || startY >= bottom ||
            !coordinator.TryGetActualHitPlacement(startX, startY,
                out Control? hit, out _, out _, out _, completedLayoutOnly: true) ||
            !ReferenceEquals(hit, split.Divider)) return RefusedPoint();
        stage = "destination-clip";
        if (endX < visibleContainer.X || endX >= visibleContainer.Right ||
            endY < visibleContainer.Y || endY >= visibleContainer.Bottom) return RefusedPoint();
        return new TestingSplitDividerAdmission("ok", true, identity, attachment, target.Orientation,
            firstSize, target.TargetFirstSize,
            new(b.X, b.Y, b.Width, b.Height),
            new(visibleDivider.X, visibleDivider.Y, visibleDivider.Width, visibleDivider.Height),
            startX, startY, endX, endY, CurrentSecondSize: secondSize);
    }

    internal static TestingListViewResizeAdmission GetTestingListViewResizeAction(UiWindow owner, TestingListViewResizeTarget target,
        UiElement element, long identity, long attachment, bool enabled, bool visible, bool inputBlocked,
        ControlCoordinator coordinator, UiNativeInputFacts facts, bool surfaceVisible)
    {
        if (element is not ListView view)
            return new("unsupported", false, identity, attachment, target.ColumnIndex, target.ColumnCaption,
                target.StartWidth, target.NeighbourWidth, target.TargetWidth, null, null,
                Detail: "Scoped divider input supports ListView only.");
        if (target.Identity != identity || target.Attachment != attachment || view.AttachmentVersion != attachment)
            return new("stale", false, identity, attachment, target.ColumnIndex, target.ColumnCaption,
                target.StartWidth, target.NeighbourWidth, target.TargetWidth, null, null,
                Detail: "The selected ListView identity or attachment changed.");
        if (view.Columns.Count != 2 || target.ColumnIndex != 0)
            return new("unsupported", false, identity, attachment, target.ColumnIndex, target.ColumnCaption,
                target.StartWidth, target.NeighbourWidth, target.TargetWidth, null, null,
                Detail: "Scoped divider input supports the first divider of a two-column ListView only.");
        if ((uint)target.ColumnIndex >= (uint)view.Columns.Count ||
            view.Columns[target.ColumnIndex].Caption != target.ColumnCaption ||
            view.ColumnWidths.Widths.Count != view.Columns.Count)
            return new("stale", false, identity, attachment, target.ColumnIndex, target.ColumnCaption,
                target.StartWidth, target.NeighbourWidth, target.TargetWidth, null, null,
                Detail: "The expected ListView column or width snapshot changed.");
        double NeighbourWidth(ListViewColumnWidths widths) => widths.Widths[1];
        if (
            !target.ContinueCapture && !target.ExpectRelease &&
                (view.ColumnWidths.Widths[target.ColumnIndex] != target.StartWidth ||
                 NeighbourWidth(view.ColumnWidths) != target.NeighbourWidth))
            return new("stale", false, identity, attachment, target.ColumnIndex, target.ColumnCaption,
                target.StartWidth, target.NeighbourWidth, target.TargetWidth, null, null,
                Detail: "The expected ListView column or initial widths changed.");
        if (!enabled || !visible)
            return new("blocked", false, identity, attachment, target.ColumnIndex, target.ColumnCaption,
                target.StartWidth, target.NeighbourWidth, target.TargetWidth, null, null,
                Detail: "The ListView is disabled or hidden.");

        if (target.ExpectRelease)
        {
            bool releaseObserved = view.TryGetTestingResizeRelease(coordinator, attachment, out long releasedOperation);
            bool released = releaseObserved &&
                releasedOperation == target.ExpectedOperationIdentity &&
                view.Columns.Count == view.ColumnWidths.Widths.Count &&
                view.Columns[target.ColumnIndex].Caption == target.ColumnCaption &&
                view.ColumnWidths.Widths[target.ColumnIndex] == target.TargetWidth &&
                NeighbourWidth(view.ColumnWidths) == target.NeighbourWidth;
            if (!released)
            {
                if (facts.NativeInputBlocked)
                    return new("not-ready", false, identity, attachment, target.ColumnIndex, target.ColumnCaption,
                        target.StartWidth, target.NeighbourWidth, target.TargetWidth, null, null,
                        CurrentWidth: view.ColumnWidths.Widths[target.ColumnIndex], CurrentNeighbourWidth: NeighbourWidth(view.ColumnWidths),
                        Detail: "The ListView divider release is still pending.");
                return new("stale", false, identity, attachment, target.ColumnIndex, target.ColumnCaption,
                    target.StartWidth, target.NeighbourWidth, target.TargetWidth, null, null,
                    CurrentWidth: view.ColumnWidths.Widths[target.ColumnIndex], CurrentNeighbourWidth: NeighbourWidth(view.ColumnWidths),
                    Detail: "The exact ListView resize operation did not finish at the requested width.");
            }
            return new("released", true, identity, attachment, target.ColumnIndex, target.ColumnCaption,
                target.StartWidth, target.NeighbourWidth, target.TargetWidth, null, null,
                CurrentWidth: view.ColumnWidths.Widths[target.ColumnIndex], CurrentNeighbourWidth: NeighbourWidth(view.ColumnWidths),
                OperationIdentity: releasedOperation);
        }

        if (target.ContinueCapture)
        {
            if (!facts.NativeInputBlocked || !owner.CanAdmitListViewResizeCapture(coordinator, facts, surfaceVisible))
                return new(target.ExpectedOperationIdentity is null ? "not-ready" : "stale", false,
                    identity, attachment, target.ColumnIndex, target.ColumnCaption, target.StartWidth,
                    target.NeighbourWidth, target.TargetWidth, null, null,
                    Detail: target.ExpectedOperationIdentity is null
                        ? "The native divider down has not reached the ListView coordinator yet."
                        : "The native ListView resize capture ended or another input owner took over.");
            if (!view.TryGetTestingResizeCapture(coordinator, target.ExpectedOperationIdentity,
                out long operationIdentity, out double pointerX, out double capturedStartX,
                out int capturedColumn, out ListViewColumnWidths startWidths, out ListViewColumnWidths currentWidths) ||
                view.Columns.Count != currentWidths.Widths.Count || view.Columns[target.ColumnIndex].Caption != target.ColumnCaption ||
                capturedColumn != target.ColumnIndex ||
                startWidths.Widths.Count != view.Columns.Count || startWidths.Widths[target.ColumnIndex] != target.StartWidth ||
                NeighbourWidth(startWidths) != target.NeighbourWidth || capturedStartX != target.ExpectedStartX!.Value ||
                currentWidths.Widths.Count != view.Columns.Count)
                return new(target.ExpectedOperationIdentity is null ? "not-ready" : "stale", false,
                    identity, attachment, target.ColumnIndex, target.ColumnCaption, target.StartWidth,
                    target.NeighbourWidth, target.TargetWidth, null, null,
                    Detail: target.ExpectedOperationIdentity is null
                        ? "The ListView has not started the expected column resize operation yet."
                        : "The active ListView resize operation, divider or capture point changed.");
            double expectedPointerX = target.ExpectedEndX is { } requestedEndX &&
                Math.Abs(pointerX - requestedEndX) <= 1e-6 ? requestedEndX : target.ExpectedStartX.Value;
            double expectedWidth = expectedPointerX == target.ExpectedStartX.Value
                ? target.StartWidth : target.TargetWidth;
            if (target.ExpectTargetWidth && expectedPointerX == target.ExpectedStartX.Value &&
                currentWidths.Widths[target.ColumnIndex] == target.StartWidth && NeighbourWidth(currentWidths) == target.NeighbourWidth)
                return new("not-ready", false, identity, attachment, target.ColumnIndex, target.ColumnCaption,
                    target.StartWidth, target.NeighbourWidth, target.TargetWidth, null, null,
                    CurrentWidth: currentWidths.Widths[target.ColumnIndex], CurrentNeighbourWidth: NeighbourWidth(currentWidths),
                    OperationIdentity: operationIdentity,
                    Detail: "The admitted ListView resize operation has not reached its requested divider yet.");
            if (Math.Abs(pointerX - expectedPointerX) > 1e-6 || currentWidths.Widths[target.ColumnIndex] != expectedWidth ||
                NeighbourWidth(currentWidths) != target.NeighbourWidth)
                return new("stale", false, identity, attachment, target.ColumnIndex, target.ColumnCaption,
                    target.StartWidth, target.NeighbourWidth, target.TargetWidth, null, null,
                    CurrentWidth: currentWidths.Widths[target.ColumnIndex], CurrentNeighbourWidth: NeighbourWidth(currentWidths),
                    OperationIdentity: operationIdentity,
                    Detail: "The active ListView resize operation moved to an unexpected divider or changed another column.");
            return new("captured", true, identity, attachment, target.ColumnIndex, target.ColumnCaption,
                target.StartWidth, target.NeighbourWidth, target.TargetWidth, null, null,
                CurrentWidth: currentWidths.Widths[target.ColumnIndex], CurrentNeighbourWidth: NeighbourWidth(currentWidths),
                OperationIdentity: operationIdentity);
        }

        if (inputBlocked || !owner.CanAdmitListViewResizeStart(coordinator, facts, surfaceVisible))
            return new("blocked", false, identity, attachment, target.ColumnIndex, target.ColumnCaption,
                target.StartWidth, target.NeighbourWidth, target.TargetWidth, null, null,
                Detail: "Another native gesture, capture, modal or close blocker prevents a divider drag.");
        if (!view.TryGetTestingResizeSnapshot(coordinator,
            out ListView.TestingResizeGeometrySnapshot snapshot, out bool hasCompletedPlacement))
            return new("blocked", false, identity, attachment, target.ColumnIndex, target.ColumnCaption,
                target.StartWidth, target.NeighbourWidth, target.TargetWidth, null, null,
                Detail: "stage=preconditions");
        if (!hasCompletedPlacement)
            return new("blocked", false, identity, attachment, target.ColumnIndex, target.ColumnCaption,
                target.StartWidth, target.NeighbourWidth, target.TargetWidth, null, null,
                Detail: "stage=header-geometry");

        DisplayTransform transform = snapshot.Transform;
        if (transform.ScaleX != 1)
            return new("unsupported", false, identity, attachment, target.ColumnIndex, target.ColumnCaption,
                target.StartWidth, target.NeighbourWidth, target.TargetWidth, null, null,
                Detail: "UiPilot column resizing requires an unscaled horizontal divider.");

        LogicalBounds headerBounds = snapshot.HeaderBounds;
        LogicalBounds drawingBounds = snapshot.DrawingBounds;
        LogicalBounds completedClip = snapshot.Clip;
        LogicalBounds clip = completedClip;
        LogicalBounds hostViewport = snapshot.HostViewport;
        bool hasHostViewport = snapshot.HasHostViewport;
        ListViewColumnWidths widths = snapshot.Widths;
        long revision = snapshot.Revision;
        long currentAttachment = snapshot.AttachmentVersion;
        double left = Math.Max(headerBounds.X, clip.X), top = Math.Max(headerBounds.Y, clip.Y);
        double right = Math.Min(headerBounds.Right, clip.Right), bottom = Math.Min(headerBounds.Bottom, clip.Bottom);
        if (hasHostViewport)
        {
            left = Math.Max(left, hostViewport.X); top = Math.Max(top, hostViewport.Y);
            right = Math.Min(right, hostViewport.Right); bottom = Math.Min(bottom, hostViewport.Bottom);
        }
        double divider = transform.Map(drawingBounds.X + target.StartWidth, drawingBounds.Y).X;
        double startX = target.ExpectedStartX ?? divider;
        double startY = target.ExpectedStartY ?? top + (bottom - top) / 2;
        double endX = target.ExpectedEndX ?? startX + target.TargetWidth - target.StartWidth;
        double endY = target.ExpectedEndY ?? startY;
        LogicalBounds visibleClip = new(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
        string stage = "coordinates";
        if (!double.IsFinite(divider) || !double.IsFinite(startX) || !double.IsFinite(startY) ||
            !double.IsFinite(endX) || !double.IsFinite(endY)) goto Refused;
        stage = "visible-clip";
        if (right <= left || bottom <= top) goto Refused;
        stage = "start-clip";
        if (startX < left || startX > right) goto Refused;
        stage = "end-clip";
        if (endX < left || endX >= right) goto Refused;
        stage = "start-clip";
        if (startY < top || startY >= bottom) goto Refused;
        stage = "end-clip";
        if (endY < top || endY >= bottom) goto Refused;
        stage = "start-divider";
        if (Math.Abs((target.StartWidth + (endX - startX)) - target.TargetWidth) > 1e-6) goto Refused;
        if (widths.Widths.Count != view.Columns.Count || widths.Widths[target.ColumnIndex] != target.StartWidth ||
            NeighbourWidth(widths) != target.NeighbourWidth || currentAttachment != attachment || view.Revision != revision)
        {
            stage = "preconditions";
            goto Refused;
        }
        stage = "start-divider";
        if (!view.IsTestingResizeDivider(coordinator, target.ColumnIndex, startX, startY,
                snapshot)) goto Refused;
        stage = "start-hit";
        if (!view.IsTestingResizeHeaderHit(coordinator, snapshot, startX, startY)) goto Refused;
        stage = "end-hit";
        if (!view.IsTestingResizeHeaderHit(coordinator, snapshot, endX, endY)) goto Refused;
        return new("ok", true, identity, attachment, target.ColumnIndex, target.ColumnCaption,
            target.StartWidth, target.NeighbourWidth, target.TargetWidth,
            new(headerBounds.X, headerBounds.Y, headerBounds.Width, headerBounds.Height),
            new(visibleClip.X, visibleClip.Y, visibleClip.Width, visibleClip.Height), startX, startY, endX, endY,
            CurrentWidth: view.ColumnWidths.Widths[target.ColumnIndex], CurrentNeighbourWidth: NeighbourWidth(view.ColumnWidths));

    Refused:
        string rejectionDetail = FormattableString.Invariant(
            $"stage={stage}; header=({headerBounds.X:R},{headerBounds.Y:R},{headerBounds.Width:R},{headerBounds.Height:R}); clip=({visibleClip.X:R},{visibleClip.Y:R},{visibleClip.Width:R},{visibleClip.Height:R}); start=({startX:R},{startY:R}); end=({endX:R},{endY:R})");
        return new("blocked", false, identity, attachment, target.ColumnIndex, target.ColumnCaption,
            target.StartWidth, target.NeighbourWidth, target.TargetWidth, null, null, Detail: rejectionDetail);
    }
}
