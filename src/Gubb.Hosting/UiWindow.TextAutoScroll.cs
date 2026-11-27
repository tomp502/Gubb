using System.Diagnostics;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;

namespace Gubb.Hosting;

public sealed partial class UiWindow
{
    private const double MiddleClickAutoScrollDeadZone = 12;
    private const double MiddleClickAutoScrollSpeedPerPixel = 8;
    private const double MiddleClickAutoScrollMaximumSpeed = 900;
    private const double MiddleClickAutoScrollMaximumStepSeconds = 0.05;
    private const double MiddleClickAutoScrollMarkerSize = 12;
    private MiddleClickTextAutoScrollSession? _middleClickTextAutoScroll;
    private bool _middleClickAutoScrollEscapeKeyHeld;
    internal bool ShouldSuppressMiddleClickAutoScrollEscapeTranslation =>
        _middleClickTextAutoScroll is not null || _middleClickAutoScrollEscapeKeyHeld;

    internal bool TryConsumeMiddleClickAutoScrollEscapeKeyDown()
    {
        VerifyOwnerThread();
        if (_middleClickAutoScrollEscapeKeyHeld) return true;
        if (_middleClickTextAutoScroll is null) return false;
        CancelMiddleClickTextAutoScroll();
        _middleClickAutoScrollEscapeKeyHeld = true;
        return true;
    }

    internal bool ConsumeMiddleClickAutoScrollEscapeKeyUp()
    {
        VerifyOwnerThread();
        if (!_middleClickAutoScrollEscapeKeyHeld) return false;
        _middleClickAutoScrollEscapeKeyHeld = false;
        return true;
    }

    internal bool ConsumeMiddleClickAutoScrollEscapeCharacter(char character)
    {
        VerifyOwnerThread();
        return character == '\u001b' && _middleClickAutoScrollEscapeKeyHeld;
    }

    internal void ClearMiddleClickAutoScrollEscapeKeyState()
    {
        VerifyOwnerThread();
        _middleClickAutoScrollEscapeKeyHeld = false;
    }

    internal bool TryBeginMiddleClickTextAutoScroll(Control target, double x, double y)
    {
        VerifyOpen();
        ArgumentNullException.ThrowIfNull(target);
        if (!double.IsFinite(x) || !double.IsFinite(y) || _coordinator is not { } coordinator) return false;
        if (IsMiddleClickInputBlocked || coordinator.HasInputInteraction || _dragDrop.SessionId != 0) return false;
        if (!coordinator.RefreshTextPointerAutoScrollGeometry(target) ||
            !TryReadMiddleClickAutoScrollState(target, out AutoScrollState state)) return false;
        var focus = coordinator.CaptureKeyboardFocus();
        if (!state.VisibleViewport.Contains(x, y) || state.MaximumX <= 0 && state.MaximumY <= 0) return false;

        _middleClickTextAutoScroll = new MiddleClickTextAutoScrollSession(target, target.AttachmentVersion,
            state.ContentBounds, state.VisibleViewport, _geometry!.Public.ContentBounds, _geometry.Public.Scale,
            state.Geometry, focus.Control, focus.AttachmentVersion, focus.FocusRevision,
            GetInputRevision(target), target is TextBox textBox ? textBox.Anchor : ((TextEditor)target).Anchor,
            target is TextBox caretBox ? caretBox.Caret : ((TextEditor)target).Caret,
            x, y, x, y, Stopwatch.GetTimestamp());
        UpdateContinuousRendering();
        _native?.Invalidate();
        return _middleClickTextAutoScroll is not null;
    }

    internal void UpdateMiddleClickTextAutoScroll(double x, double y)
    {
        if (_middleClickTextAutoScroll is not { } session || _state != UiWindowState.Open) return;
        if (!double.IsFinite(x) || !double.IsFinite(y) || !TryValidateMiddleClickTextAutoScroll(session, out AutoScrollState state) ||
            !IsInMiddleClickAutoScrollRootContent(x, y))
        {
            CancelMiddleClickTextAutoScroll();
            return;
        }

        bool wasMoving = HasUsableMiddleClickAutoScroll(session, state);
        session.PointerX = x;
        session.PointerY = y;
        bool isMoving = HasUsableMiddleClickAutoScroll(session, state);
        if (isMoving && !wasMoving)
        {
            session.LastTick = Stopwatch.GetTimestamp();
            _native?.Invalidate();
        }
        UpdateContinuousRendering();
    }

    internal void CancelMiddleClickTextAutoScroll() => StopMiddleClickTextAutoScroll(invalidate: true);

    private void StopMiddleClickTextAutoScroll(bool invalidate)
    {
        if (_middleClickTextAutoScroll is null) return;
        _middleClickTextAutoScroll = null;
        if (_state == UiWindowState.Open)
        {
            UpdateContinuousRendering();
            if (invalidate) _native?.Invalidate();
        }
    }

    private void AdvanceMiddleClickTextAutoScroll(long now)
    {
        if (_middleClickTextAutoScroll is not { } session) return;
        if (!TryValidateMiddleClickTextAutoScroll(session, out AutoScrollState state) ||
            !IsInMiddleClickAutoScrollRootContent(session.PointerX, session.PointerY))
        {
            StopMiddleClickTextAutoScroll(invalidate: false);
            return;
        }

        double speedX = AutoScrollSpeed(session.PointerX - session.AnchorX);
        double speedY = session.Target is TextEditor ? AutoScrollSpeed(session.PointerY - session.AnchorY) : 0;
        if (!CanScroll(state.OffsetX, state.MaximumX, speedX) && !CanScroll(state.OffsetY, state.MaximumY, speedY))
        {
            session.LastTick = now;
            return;
        }

        long elapsedTicks = Math.Max(0, now - session.LastTick);
        session.LastTick = now;
        double elapsedSeconds = Math.Min(MiddleClickAutoScrollMaximumStepSeconds,
            elapsedTicks / (double)Stopwatch.Frequency);
        if (elapsedSeconds > 0)
        {
            if (session.Target is TextEditor editor)
                editor.WheelDistance(speedX * elapsedSeconds, speedY * elapsedSeconds, state.ContentBounds);
            else
                ((TextBox)session.Target).AutoScrollHorizontalBy(speedX * elapsedSeconds, state.ContentBounds);
        }
    }

    private bool HasMiddleClickTextAutoScrollDemand()
    {
        if (_middleClickTextAutoScroll is not { } session) return false;
        if (!TryValidateMiddleClickTextAutoScroll(session, out AutoScrollState state) ||
            !IsInMiddleClickAutoScrollRootContent(session.PointerX, session.PointerY))
        {
            _middleClickTextAutoScroll = null;
            return false;
        }
        return HasUsableMiddleClickAutoScroll(session, state);
    }

    private bool TryValidateMiddleClickTextAutoScroll(MiddleClickTextAutoScrollSession session, out AutoScrollState state)
    {
        state = default;
        Control target = session.Target;
        if (_state != UiWindowState.Open || _context.IsRetained || _native is null || _geometry is null ||
            target.IsDisposed || !target.IsAttached || target.OwnerThreadId != _ownerThread ||
            target.AttachmentVersion != session.AttachmentVersion || _coordinator is not { } coordinator ||
            IsMiddleClickInputBlocked || coordinator.HasInputInteraction || _dragDrop.SessionId != 0 ||
            !TryReadMiddleClickAutoScrollState(target, out state) ||
            state.ContentBounds != session.ContentBounds || state.VisibleViewport != session.VisibleViewport ||
            !ReferenceEquals(state.Geometry, session.Geometry) || _geometry.Public.ContentBounds != session.RootContentBounds ||
            _geometry.Public.Scale != session.Scale || GetInputRevision(target) != session.InputRevision ||
            GetAnchor(target) != session.Anchor || GetCaret(target) != session.Caret)
            return false;

        var focus = coordinator.CaptureKeyboardFocus();
        return ReferenceEquals(focus.Control, session.KeyboardTarget) &&
            focus.AttachmentVersion == session.KeyboardAttachmentVersion && focus.FocusRevision == session.KeyboardFocusRevision;
    }

    private bool TryReadMiddleClickAutoScrollState(Control target, out AutoScrollState state)
    {
        state = default;
        if ((target is TextBox emptyBox && emptyBox.Text.Length == 0) ||
            (target is TextEditor emptyEditor && emptyEditor.Text.Length == 0)) return false;
        if (_coordinator is not { } coordinator || _geometry is null ||
            !coordinator.TryGetTextPointerAutoScrollPlacement(target, out LogicalBounds bounds, out LogicalBounds clip)) return false;

        LogicalBounds textViewport;
        double maximumX;
        double maximumY;
        double offsetX;
        double offsetY;
        TextEditorGeometry geometry;
        if (target is TextEditor editor)
        {
            geometry = editor.AccessibilityGeometry ?? TextEditorGeometry.Empty;
            textViewport = editor.GetTextBounds(bounds);
            maximumX = editor.WordWrap ? 0 : Math.Max(0, geometry.ContentWidth - editor.TextViewportWidth(bounds));
            maximumY = Math.Max(0, geometry.ContentHeight - editor.TextViewportHeight(bounds));
            offsetX = editor.AccessibilityHorizontalScroll;
            offsetY = editor.AccessibilityVerticalScroll;
        }
        else if (target is TextBox textBox)
        {
            geometry = textBox.Geometry;
            double inset = textBox.TextInsetFor(bounds.Width);
            double visibleWidth = Math.Max(0, bounds.Width - inset * 2);
            textViewport = new LogicalBounds(bounds.X + inset, bounds.Y, visibleWidth, bounds.Height);
            maximumX = textBox.AutoScrollMaximumHorizontalOffset(bounds);
            maximumY = 0;
            offsetX = textBox.HorizontalScroll;
            offsetY = 0;
        }
        else return false;

        LogicalBounds visibleViewport = IntersectTextAutoScrollBounds(clip, textViewport);
        if (!IsUsableTextAutoScrollBounds(textViewport) || !IsUsableTextAutoScrollBounds(visibleViewport)) return false;
        state = new AutoScrollState(bounds, visibleViewport, geometry, maximumX, maximumY, offsetX, offsetY);
        return true;
    }

    private bool HasUsableMiddleClickAutoScroll(MiddleClickTextAutoScrollSession session, AutoScrollState state)
    {
        double speedX = AutoScrollSpeed(session.PointerX - session.AnchorX);
        double speedY = session.Target is TextEditor ? AutoScrollSpeed(session.PointerY - session.AnchorY) : 0;
        return CanScroll(state.OffsetX, state.MaximumX, speedX) || CanScroll(state.OffsetY, state.MaximumY, speedY);
    }

    private ControlFrame? CaptureMiddleClickTextAutoScrollMarker()
    {
        if (_middleClickTextAutoScroll is not { } session ||
            !TryValidateMiddleClickTextAutoScroll(session, out AutoScrollState state))
        {
            _middleClickTextAutoScroll = null;
            return null;
        }
        var foreground = session.Target.TryGetEffective(StyleProperties.Color, out EffectiveStyle<RgbColor> colour)
            ? colour.Value : StyleProperties.Color.InitialValue;
        var accent = session.Target.TryGetEffective(StyleProperties.TextEditorSelectionBackgroundColor,
            out EffectiveStyle<RgbColor> selection) ? selection.Value : StyleProperties.TextEditorSelectionBackgroundColor.InitialValue;
        double size = MiddleClickAutoScrollMarkerSize;
        var markerBounds = new LogicalBounds(session.AnchorX - size / 2, session.AnchorY - size / 2, size, size);
        var drawing = new MiddleClickAutoScrollMarkerDrawing(foreground, accent);
        var captured = new CapturedControl(drawing, markerBounds, new LogicalBounds(0, 0, size, size),
            null, false, state.VisibleViewport);
        return new ControlFrame([captured]);
    }

    private static long GetInputRevision(Control target) => target switch
    {
        TextBox textBox => textBox.InputRevision,
        TextEditor editor => editor.InputRevision,
        _ => -1
    };

    private static int GetAnchor(Control target) => target is TextBox textBox ? textBox.Anchor : ((TextEditor)target).Anchor;
    private static int GetCaret(Control target) => target is TextBox textBox ? textBox.Caret : ((TextEditor)target).Caret;
    private static double AutoScrollSpeed(double displacement)
    {
        double distance = Math.Abs(displacement) - MiddleClickAutoScrollDeadZone;
        if (distance <= 0) return 0;
        return Math.CopySign(Math.Min(MiddleClickAutoScrollMaximumSpeed,
            distance * MiddleClickAutoScrollSpeedPerPixel), displacement);
    }

    private static bool CanScroll(double offset, double maximum, double speed) =>
        speed > 0 && offset < maximum || speed < 0 && offset > 0;

    private bool IsInMiddleClickAutoScrollRootContent(double x, double y) =>
        _geometry?.Public.ContentBounds.Contains(x, y) == true;

    private LogicalBounds IntersectTextAutoScrollBounds(LogicalBounds first, LogicalBounds second)
    {
        LogicalBounds root = _geometry?.Public.ContentBounds ?? default;
        double left = Math.Max(Math.Max(first.X, second.X), root.X);
        double top = Math.Max(Math.Max(first.Y, second.Y), root.Y);
        double right = Math.Min(Math.Min(first.Right, second.Right), root.Right);
        double bottom = Math.Min(Math.Min(first.Bottom, second.Bottom), root.Bottom);
        return right <= left || bottom <= top ? new(left, top, 0, 0) : new(left, top, right - left, bottom - top);
    }

    private static bool IsUsableTextAutoScrollBounds(LogicalBounds bounds) =>
        double.IsFinite(bounds.X) && double.IsFinite(bounds.Y) && double.IsFinite(bounds.Width) &&
        double.IsFinite(bounds.Height) && bounds.Width > 0 && bounds.Height > 0;

    private sealed class MiddleClickTextAutoScrollSession(
        Control target, long attachmentVersion, LogicalBounds contentBounds, LogicalBounds visibleViewport,
        LogicalBounds rootContentBounds, double scale, TextEditorGeometry geometry,
        Control? keyboardTarget, long keyboardAttachmentVersion, long keyboardFocusRevision,
        long inputRevision, int anchor, int caret, double anchorX, double anchorY,
        double pointerX, double pointerY, long lastTick)
    {
        internal Control Target { get; } = target;
        internal long AttachmentVersion { get; } = attachmentVersion;
        internal LogicalBounds ContentBounds { get; } = contentBounds;
        internal LogicalBounds VisibleViewport { get; } = visibleViewport;
        internal LogicalBounds RootContentBounds { get; } = rootContentBounds;
        internal double Scale { get; } = scale;
        internal TextEditorGeometry Geometry { get; } = geometry;
        internal Control? KeyboardTarget { get; } = keyboardTarget;
        internal long KeyboardAttachmentVersion { get; } = keyboardAttachmentVersion;
        internal long KeyboardFocusRevision { get; } = keyboardFocusRevision;
        internal long InputRevision { get; } = inputRevision;
        internal int Anchor { get; } = anchor;
        internal int Caret { get; } = caret;
        internal double AnchorX { get; } = anchorX;
        internal double AnchorY { get; } = anchorY;
        internal double PointerX { get; set; } = pointerX;
        internal double PointerY { get; set; } = pointerY;
        internal long LastTick { get; set; } = lastTick;
    }

    private readonly record struct AutoScrollState(LogicalBounds ContentBounds, LogicalBounds VisibleViewport,
        TextEditorGeometry Geometry, double MaximumX, double MaximumY, double OffsetX, double OffsetY);

    private sealed record MiddleClickAutoScrollMarkerDrawing(RgbColor Foreground, RgbColor Accent) : ControlDrawing
    {
        internal override void Draw(IControlDrawingContext context, double width, double height)
        {
            context.FillRectangle(new(0, 0, width, height), Foreground);
            context.FillRectangle(new(1, 1, Math.Max(0, width - 2), Math.Max(0, height - 2)), Accent);
            context.FillRectangle(new(width / 2 - 1, 1, 2, Math.Max(0, height - 2)), Foreground);
            context.FillRectangle(new(1, height / 2 - 1, Math.Max(0, width - 2), 2), Foreground);
        }
    }

    private sealed class MiddleClickAutoScrollOverlay(ICapturedDrawingFrame? content, ICapturedDrawingFrame marker)
        : ICapturedDrawingFrame
    {
        public void Draw(IControlDrawingContext context, LogicalBounds viewport)
        {
            content?.Draw(context, viewport);
            marker.Draw(context, viewport);
        }

        internal void DrawClipped(IControlDrawingContext context, LogicalBounds viewport, LogicalBounds clip)
        {
            DrawAppContentOverlay(content, context, viewport, clip);
            DrawAppContentOverlay(marker, context, viewport, clip);
        }

        public void Dispose() { }
    }

    private sealed class UiAppContentOverlayFrame(ICapturedDrawingFrame inner, LogicalBounds clip) : ICapturedDrawingFrame
    {
        public void Draw(IControlDrawingContext context, LogicalBounds viewport) =>
            DrawAppContentOverlay(inner, context, viewport, clip);
        public void Dispose() { }
    }

    private static void DrawAppContentOverlay(ICapturedDrawingFrame? frame, IControlDrawingContext context,
        LogicalBounds viewport, LogicalBounds clip)
    {
        switch (frame)
        {
            case null: return;
            case ControlFrame controls: controls.Draw(context, viewport, 0, 0, clip); return;
            case MiddleClickAutoScrollOverlay autoScroll: autoScroll.DrawClipped(context, viewport, clip); return;
            default: frame.Draw(context, viewport); return;
        }
    }
}
