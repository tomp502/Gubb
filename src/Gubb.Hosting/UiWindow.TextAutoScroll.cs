using System.Diagnostics;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Ui;

namespace Gubb.Hosting;

public sealed partial class UiWindow
{
    private const double MiddleClickAutoScrollMaximumStepSeconds = 0.05;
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
            !TryCaptureMiddleClickAutoScrollState(target, out AutoScrollState state,
                out TextAutoScrollReceipt receipt, out bool hasScrollRange) || !hasScrollRange) return false;
        var focus = coordinator.CaptureKeyboardFocus();
        if (!state.VisibleViewport.Contains(x, y)) return false;
        _middleClickTextAutoScroll = new MiddleClickTextAutoScrollSession(target, target.AttachmentVersion,
            state.ContentBounds, state.VisibleViewport, _geometry!.Public.ContentBounds, _geometry.Public.Scale,
            receipt, focus.Control, focus.AttachmentVersion, focus.FocusRevision,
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

        bool wasMoving = state.Motion.CanMove;
        if (!TryGetMiddleClickTextAutoScrollSourceDelta(session, x, y, out double displacementX, out double displacementY) ||
            !session.TryMove(x, y, displacementX, displacementY, state.ContentBounds, out TextAutoScrollMotion motion))
        {
            CancelMiddleClickTextAutoScroll();
            return;
        }
        if (motion.CanMove && !wasMoving)
        {
            session.MarkAt(Stopwatch.GetTimestamp());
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

        if (!state.Motion.CanMove)
        {
            session.MarkAt(now);
            return;
        }

        double elapsedSeconds = session.ElapsedSeconds(now);
        if (elapsedSeconds > 0)
            session.Target.ApplyTextAutoScroll(session.Receipt, state.ContentBounds, state.Motion, elapsedSeconds);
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
        return state.Motion.CanMove;
    }

    private bool TryValidateMiddleClickTextAutoScroll(MiddleClickTextAutoScrollSession session, out AutoScrollState state)
    {
        state = default;
        Control target = session.Target;
        if (_state != UiWindowState.Open || _context.IsRetained || _native is null || _geometry is null ||
            target.IsDisposed || !target.IsAttached || target.OwnerThreadId != _ownerThread ||
            target.AttachmentVersion != session.AttachmentVersion || _coordinator is not { } coordinator ||
            IsMiddleClickInputBlocked || coordinator.HasInputInteraction || _dragDrop.SessionId != 0 ||
            !TryGetMiddleClickTextAutoScrollSourceDelta(session, session.PointerX, session.PointerY,
                out double displacementX, out double displacementY) ||
            !TryReadMiddleClickAutoScrollState(target, session.Receipt,
                displacementX, displacementY, out state) ||
            state.ContentBounds != session.ContentBounds || state.VisibleViewport != session.VisibleViewport ||
            _geometry.Public.ContentBounds != session.RootContentBounds || _geometry.Public.Scale != session.Scale)
            return false;

        var focus = coordinator.CaptureKeyboardFocus();
        return ReferenceEquals(focus.Control, session.KeyboardTarget) &&
            focus.AttachmentVersion == session.KeyboardAttachmentVersion && focus.FocusRevision == session.KeyboardFocusRevision;
    }

    private bool TryCaptureMiddleClickAutoScrollState(Control target, out AutoScrollState state,
        out TextAutoScrollReceipt receipt, out bool hasScrollRange)
    {
        state = default;
        receipt = default;
        hasScrollRange = false;
        if (_coordinator is not { } coordinator || _geometry is null ||
            !coordinator.TryGetTextPointerAutoScrollPlacement(target, out LogicalBounds bounds, out LogicalBounds clip) ||
            !target.TryCaptureTextAutoScroll(bounds, out receipt, out LogicalBounds textViewport, out hasScrollRange)) return false;
        LogicalBounds visibleViewport = GetHostTextAutoScrollViewport(target, clip.Intersect(textViewport));
        if (!IsUsableTextAutoScrollBounds(textViewport) || !IsUsableTextAutoScrollBounds(visibleViewport)) return false;
        state = new AutoScrollState(bounds, visibleViewport, default);
        return true;
    }

    private bool TryReadMiddleClickAutoScrollState(Control target, TextAutoScrollReceipt receipt,
        double displacementX, double displacementY, out AutoScrollState state)
    {
        state = default;
        if (_coordinator is not { } coordinator || _geometry is null ||
            !coordinator.TryGetTextPointerAutoScrollPlacement(target, out LogicalBounds bounds, out LogicalBounds clip) ||
            !target.TryCalculateTextAutoScrollMotion(receipt, bounds, displacementX, displacementY, out TextAutoScrollMotion motion)) return false;
        LogicalBounds visibleViewport = GetHostTextAutoScrollViewport(target, clip.Intersect(motion.TextViewport));
        if (!IsUsableTextAutoScrollBounds(motion.TextViewport) || !IsUsableTextAutoScrollBounds(visibleViewport)) return false;
        state = new AutoScrollState(bounds, visibleViewport, motion);
        return true;
    }

    private ControlFrame? CaptureMiddleClickTextAutoScrollMarker()
    {
        if (_middleClickTextAutoScroll is not { } session ||
            !TryValidateMiddleClickTextAutoScroll(session, out AutoScrollState state))
        {
            _middleClickTextAutoScroll = null;
            return null;
        }
        return session.CaptureMarker(state.VisibleViewport);
    }

    private bool IsInMiddleClickAutoScrollRootContent(double x, double y) =>
        _geometry?.Public.ContentBounds.Contains(x, y) == true;

    private LogicalBounds GetHostTextAutoScrollViewport(Control target, LogicalBounds sourceViewport)
    {
        if (_coordinator is not { } coordinator || _geometry is null) return default;
        LogicalBounds hostViewport = coordinator.GetDisplayTransform(target).Map(sourceViewport);
        return hostViewport.Intersect(_geometry.Public.ContentBounds);
    }

    private bool TryGetMiddleClickTextAutoScrollSourceDelta(MiddleClickTextAutoScrollSession session,
        double hostX, double hostY, out double displacementX, out double displacementY)
    {
        displacementX = displacementY = 0;
        if (_coordinator is not { } coordinator ||
            !coordinator.TryGetSourcePointerForOwner(session.Target, session.AnchorX, session.AnchorY,
                out double sourceAnchorX, out double sourceAnchorY) ||
            !coordinator.TryGetSourcePointerForOwner(session.Target, hostX, hostY,
                out double sourceX, out double sourceY)) return false;
        displacementX = sourceX - sourceAnchorX;
        displacementY = sourceY - sourceAnchorY;
        return true;
    }

    private static bool IsUsableTextAutoScrollBounds(LogicalBounds bounds) =>
        double.IsFinite(bounds.X) && double.IsFinite(bounds.Y) && double.IsFinite(bounds.Width) &&
        double.IsFinite(bounds.Height) && bounds.Width > 0 && bounds.Height > 0;

    private sealed class MiddleClickTextAutoScrollSession(
        Control target, long attachmentVersion, LogicalBounds contentBounds, LogicalBounds visibleViewport,
        LogicalBounds rootContentBounds, double scale, TextAutoScrollReceipt receipt,
        UiElement? keyboardTarget, long keyboardAttachmentVersion, long keyboardFocusRevision,
        double anchorX, double anchorY,
        double pointerX, double pointerY, long lastTick)
    {
        internal Control Target { get; } = target;
        internal long AttachmentVersion { get; } = attachmentVersion;
        internal LogicalBounds ContentBounds { get; } = contentBounds;
        internal LogicalBounds VisibleViewport { get; } = visibleViewport;
        internal LogicalBounds RootContentBounds { get; } = rootContentBounds;
        internal double Scale { get; } = scale;
        internal TextAutoScrollReceipt Receipt { get; } = receipt;
        internal UiElement? KeyboardTarget { get; } = keyboardTarget;
        internal long KeyboardAttachmentVersion { get; } = keyboardAttachmentVersion;
        internal long KeyboardFocusRevision { get; } = keyboardFocusRevision;
        internal double AnchorX { get; } = anchorX;
        internal double AnchorY { get; } = anchorY;
        internal double PointerX { get; private set; } = pointerX;
        internal double PointerY { get; private set; } = pointerY;
        private long LastTick { get; set; } = lastTick;

        internal bool TryMove(double x, double y, double displacementX, double displacementY,
            LogicalBounds contentBounds, out TextAutoScrollMotion motion)
        {
            PointerX = x;
            PointerY = y;
            return Target.TryCalculateTextAutoScrollMotion(Receipt, contentBounds,
                displacementX, displacementY, out motion);
        }

        internal double ElapsedSeconds(long now)
        {
            long elapsedTicks = Math.Max(0, now - LastTick);
            LastTick = now;
            return Math.Min(MiddleClickAutoScrollMaximumStepSeconds,
                elapsedTicks / (double)Stopwatch.Frequency);
        }

        internal void MarkAt(long now) => LastTick = now;

        internal ControlFrame? CaptureMarker(LogicalBounds clip)
        {
            if (Target.CaptureTextAutoScrollMarker(AnchorX, AnchorY) is not { } marker) return null;
            return new ControlFrame([marker with { Clip = clip }]);
        }
    }

    private readonly record struct AutoScrollState(LogicalBounds ContentBounds, LogicalBounds VisibleViewport,
        TextAutoScrollMotion Motion);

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
