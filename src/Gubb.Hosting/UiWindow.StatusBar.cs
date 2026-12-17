using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Styling;
using Gubb.Ui;
using System.Runtime.ExceptionServices;

namespace Gubb.Hosting;

public sealed partial class UiWindow
{
    private UiRoot? _statusBarRoot;
    private ControlCoordinator? _statusBarCoordinator;
    private StatusBar? _statusBar;
    private IDisposable? _statusBarBeforeDispose;
    private UiStatusBarEdge _statusBarEdge;
    private double? _statusBarThickness;
    private long _statusBarGeneration;

    /// <summary>Attaches an application-owned status bar outside the window content and returns the previous bar.</summary>
    public StatusBar? SetStatusBar(StatusBar? statusBar, UiStatusBarEdge edge = UiStatusBarEdge.Bottom, double? thickness = null)
    {
        VerifyOpen();
        using var operation = EnterOperation();
        VerifyOpen();
        if (!Enum.IsDefined(edge)) throw new ArgumentOutOfRangeException(nameof(edge));
        if (thickness is double size && (!double.IsFinite(size) || size <= 0))
            throw new ArgumentOutOfRangeException(nameof(thickness), "Status bar thickness must be finite and positive.");
        bool sideEdge = edge is UiStatusBarEdge.Left or UiStatusBarEdge.Right;
        if (statusBar is not null && sideEdge && thickness is null)
            throw new ArgumentNullException(nameof(thickness), "A side status bar requires an explicit width.");
        if (statusBar?.IsDisposed == true) throw new ObjectDisposedException(nameof(statusBar));
        if (statusBar is not null && !ReferenceEquals(_statusBar, statusBar) &&
            (statusBar.Parent is not null || statusBar.OwnerThreadId.HasValue))
            throw new InvalidOperationException("A status bar must be unattached before it is placed in the window band.");
        if (statusBar is not null && _renderSession is null)
            throw new InvalidOperationException("The status bar band requires an initialised window renderer.");
        UiStatusBarEdge effectiveEdge = statusBar is null ? UiStatusBarEdge.Bottom : edge;
        StatusBarLayoutMetrics statusBarMetrics = StatusBar.LayoutMetrics;
        double? effectiveThickness = statusBar is null ? null : thickness ?? statusBarMetrics.BandExtent;
        if (ReferenceEquals(_statusBar, statusBar) && (statusBar is null || _statusBarEdge == edge && _statusBarThickness == effectiveThickness)) return _statusBar;
        if (statusBar is not null)
        {
            double? minimumWidth = AddReservation(_minimumContentWidth,
                effectiveEdge is UiStatusBarEdge.Left or UiStatusBarEdge.Right ? effectiveThickness : 0,
                nameof(UiWindowOptions.MinimumContentWidth));
            double? minimumHeight = AddReservation(_minimumContentHeight,
                effectiveEdge is UiStatusBarEdge.Top or UiStatusBarEdge.Bottom ? effectiveThickness : 0,
                nameof(UiWindowOptions.MinimumContentHeight));
            _native?.ValidateWindowMinimumContentSize(minimumWidth, minimumHeight);
        }
        if (statusBar is not null && ReferenceEquals(_statusBar, statusBar))
        {
            StatusBar? original = _statusBar;
            long moveGeneration = ++_statusBarGeneration;
            original.SetHostingLayout(edge is UiStatusBarEdge.Left or UiStatusBarEdge.Right,
                edge == UiStatusBarEdge.Bottom,
                edge == UiStatusBarEdge.Top, edge == UiStatusBarEdge.Right, edge == UiStatusBarEdge.Left);
            _statusBarEdge = edge;
            _statusBarThickness = effectiveThickness;
            _native?.PrepareWindowMinimumContentSizeChange();
            if (_state != UiWindowState.Open || moveGeneration != _statusBarGeneration ||
                !ReferenceEquals(_statusBar, original) || _statusBarEdge != edge || _statusBarThickness != effectiveThickness)
                return original;
            OnGeometryChanged();
            if (_state == UiWindowState.Open && moveGeneration == _statusBarGeneration &&
                ReferenceEquals(_statusBar, original) && _statusBarEdge == edge && _statusBarThickness == effectiveThickness)
            {
                _native?.NotifyHostedChildGeometryChanged();
                _native?.Invalidate();
            }
            return original;
        }
        UiRoot? nextRoot = null;
        ControlCoordinator? nextCoordinator = null;
        if (statusBar is not null)
        {
            var root = new UiRoot();
            try
            {
                statusBar.SetHostingLayout(edge is UiStatusBarEdge.Left or UiStatusBarEdge.Right,
                    edge == UiStatusBarEdge.Bottom,
                    edge == UiStatusBarEdge.Top, edge == UiStatusBarEdge.Right, edge == UiStatusBarEdge.Left);
                root.SetStyleSheets(Content.Root.StyleSheets);
                root.SetInheritedThemeStyleSheets(Content.Root.ThemeStyleSheets);
                root.AddChild(statusBar);
                nextRoot = root;
                nextCoordinator = new ControlCoordinator(root, () => StatusBarBandChanged(root),
                    _renderSession!.PrepareText, _renderSession.PrepareInline, _renderSession.PrepareEditor,
                    _renderSession.MeasureText, _renderSession.MeasureInlineMaxContent,
                    _renderSession.MeasureInlineIntrinsic, _renderSession.PrepareTextBox);
            }
            catch
            {
                try { nextCoordinator?.Dispose(); } catch { }
                if (root.OwnerThreadId is null && ReferenceEquals(statusBar.Parent, root)) root.RemoveChild(statusBar);
                statusBar.RestoreHostStyle();
                try { root.Dispose(); } catch { }
                throw;
            }
        }

        IDisposable? nextBeforeDispose = null;
        if (statusBar is not null)
        {
            StatusBar attached = statusBar;
            try
            {
                nextBeforeDispose = attached.RegisterBeforeDisposeCallback(() =>
                {
                    if (_state == UiWindowState.Open && ReferenceEquals(_statusBar, attached)) SetStatusBar(null);
                });
            }
            catch
            {
                try { nextCoordinator?.Dispose(); } catch { }
                if (nextRoot is { OwnerThreadId: null } root && ReferenceEquals(attached.Parent, root))
                    try { root.RemoveChild(attached); } catch { }
                attached.RestoreHostStyle();
                try { nextRoot?.Dispose(); } catch { }
                throw;
            }
        }

        StatusBar? previous = _statusBar;
        UiRoot? previousRoot = _statusBarRoot;
        ControlCoordinator? previousCoordinator = _statusBarCoordinator;
        IDisposable? previousBeforeDispose = _statusBarBeforeDispose;
        long generation = ++_statusBarGeneration;
        _statusBar = statusBar;
        _statusBarEdge = effectiveEdge;
        _statusBarThickness = effectiveThickness;
        _statusBarRoot = nextRoot;
        _statusBarCoordinator = nextCoordinator;
        _statusBarBeforeDispose = nextBeforeDispose;
        Exception? failure = null;
        try { previousBeforeDispose?.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
        RetireStatusBarBand(previous, previousRoot, previousCoordinator, ref failure);
        if (failure is not null)
        {
            _context.CaptureFailure(failure);
            throw failure;
        }
        if (_state == UiWindowState.Open && generation == _statusBarGeneration &&
            ReferenceEquals(_statusBar, statusBar) && _native is not null)
        {
            _native.PrepareWindowMinimumContentSizeChange();
            if (_state != UiWindowState.Open || generation != _statusBarGeneration ||
                !ReferenceEquals(_statusBar, statusBar) || _statusBarEdge != effectiveEdge || _statusBarThickness != effectiveThickness)
                return previous;
            OnGeometryChanged();
            if (_state == UiWindowState.Open && generation == _statusBarGeneration &&
                ReferenceEquals(_statusBar, statusBar) && _statusBarEdge == effectiveEdge && _statusBarThickness == effectiveThickness)
            {
                _native?.NotifyHostedChildGeometryChanged();
                _native?.Invalidate();
            }
        }
        return previous;
    }

    private static double? AddReservation(double? configured, double? band, string name)
    {
        if (configured is not double minimum) return null;
        double effective = minimum + (band ?? 0);
        if (!double.IsFinite(effective))
            throw new ArgumentOutOfRangeException(name, "The status bar reservation makes the configured minimum non-finite.");
        return effective;
    }

    internal void UpdateStatusBarTheme()
    {
        UiRoot? root = _statusBarRoot;
        if (root is null || root.IsDisposed) return;
        UpdateStatusBarStyleSheets();
        IReadOnlyList<StyleSheet> current = Content.Root.ThemeStyleSheets;
        IReadOnlyList<StyleSheet> existing = root.ThemeStyleSheets;
        if (current.Count == existing.Count && current.Zip(existing).All(pair => ReferenceEquals(pair.First, pair.Second))) return;
        root.SetInheritedThemeStyleSheets(current);
    }

    private void UpdateStatusBarStyleSheets()
    {
        UiRoot? root = _statusBarRoot;
        if (root is null || root.IsDisposed) return;
        IReadOnlyList<StyleSheet> current = Content.Root.StyleSheets;
        IReadOnlyList<StyleSheet> existing = root.StyleSheets;
        if (current.Count == existing.Count && current.Zip(existing).All(pair => ReferenceEquals(pair.First, pair.Second))) return;
        root.SetStyleSheets(current);
    }

    private void StatusBarBandChanged(UiRoot root)
    {
        if (!ReferenceEquals(root, _statusBarRoot) || _state != UiWindowState.Open) return;
        _native?.Invalidate();
    }

    private void RetireStatusBarBand(StatusBar? bar, UiRoot? root, ControlCoordinator? coordinator,
        ref Exception? failure)
    {
        if (root is null) return;
        try { bar?.RestoreHostStyle(); }
        catch (Exception error) { failure = Combine(failure, error); }
        try { coordinator?.Dispose(); }
        catch (Exception error) { failure = Combine(failure, error); }
        if (bar is not null && ReferenceEquals(bar.Parent, root))
            try { root.RemoveChild(bar); }
            catch (Exception error) { failure = Combine(failure, error); }
        if (!root.IsDisposed)
            try { root.Dispose(); }
            catch (Exception error) { failure = Combine(failure, error); }
    }

    private void RetireStatusBarBand(ref Exception? failure)
    {
        UiRoot? root = _statusBarRoot;
        ControlCoordinator? coordinator = _statusBarCoordinator;
        StatusBar? bar = _statusBar;
        IDisposable? beforeDispose = _statusBarBeforeDispose;
        _statusBarRoot = null;
        _statusBarCoordinator = null;
        _statusBar = null;
        _statusBarBeforeDispose = null;
        try { beforeDispose?.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
        RetireStatusBarBand(bar, root, coordinator, ref failure);
    }

    private ICapturedDrawingFrame CaptureWindowContentFrame(UiGeometrySnapshot geometry, long transitionTimestamp,
        out bool requestsNextFrame, out long visualSerial)
    {
        ControlFrame main = _coordinator!.CaptureForPresentation(transitionTimestamp);
        requestsNextFrame = main.RequestsNextFrame;
        visualSerial = main.VisualSerial;
        StatusBar? bar = _statusBar;
        ControlCoordinator? coordinator = _statusBarCoordinator;
        UiRoot? root = _statusBarRoot;
        long generation = _statusBarGeneration;
        if (bar is null || coordinator is null || root is null || geometry.StatusBarThickness <= 0) return main;
        ControlFrame? band = null;
        try
        {
            LogicalBounds bandBounds = geometry.StatusBarBounds;
            if (bandBounds.Width <= 0 || bandBounds.Height <= 0) return main;
            coordinator.Update(new LogicalBounds(0, 0, bandBounds.Width, bandBounds.Height));
            if (!IsCurrentStatusBarCapture(bar, root, coordinator, generation, geometry)) return main;
            coordinator.AdvanceTransitions(transitionTimestamp);
            if (!IsCurrentStatusBarCapture(bar, root, coordinator, generation, geometry)) return main;
            band = coordinator.Capture();
            if (!IsCurrentStatusBarCapture(bar, root, coordinator, generation, geometry))
            {
                ControlFrame staleBand = band;
                band = null;
                staleBand.Dispose();
                return main;
            }
            var combined = new StatusBarCompositeFrame(main, band, geometry);
            band = null;
            main = null!;
            return combined;
        }
        catch (Exception error)
        {
            Exception? cleanup = null;
            try { band?.Dispose(); } catch (Exception disposeError) { cleanup = Combine(cleanup, disposeError); }
            try { main.Dispose(); } catch (Exception disposeError) { cleanup = Combine(cleanup, disposeError); }
            if (cleanup is not null)
                throw new AggregateException("Status bar frame capture and cleanup both failed.", error, cleanup);
            ExceptionDispatchInfo.Capture(error).Throw();
            throw;
        }

    }

    private bool IsCurrentStatusBarCapture(StatusBar bar, UiRoot root, ControlCoordinator coordinator,
        long generation, UiGeometrySnapshot geometry)
    {
        if (_state != UiWindowState.Open || generation != _statusBarGeneration ||
            !ReferenceEquals(_statusBar, bar) || !ReferenceEquals(_statusBarRoot, root) ||
            !ReferenceEquals(_statusBarCoordinator, coordinator) || !ReferenceEquals(_geometry, geometry) ||
            geometry.StatusBarThickness <= 0 || bar.IsDisposed || !ReferenceEquals(bar.Parent, root) || root.IsDisposed)
            return false;
        bool drawable = coordinator.TryGetDisplayPlacement(bar, out LogicalBounds bounds, out LogicalBounds clip,
            completedLayoutOnly: true) && IntersectsWithArea(bounds, clip);
        return drawable && _state == UiWindowState.Open && generation == _statusBarGeneration &&
            ReferenceEquals(_statusBar, bar) && ReferenceEquals(_statusBarRoot, root) &&
            ReferenceEquals(_statusBarCoordinator, coordinator) && ReferenceEquals(_geometry, geometry);
    }

    private bool HasDrawableStatusBarTransitionDemand()
    {
        StatusBar? bar = _statusBar;
        ControlCoordinator? coordinator = _statusBarCoordinator;
        UiRoot? root = _statusBarRoot;
        UiGeometrySnapshot? geometry = _geometry;
        long generation = _statusBarGeneration;
        if (_state != UiWindowState.Open || bar is null || coordinator is null || root is null ||
            geometry is null || geometry.StatusBarThickness <= 0 || generation != _statusBarGeneration ||
            !ReferenceEquals(_statusBar, bar) || !ReferenceEquals(_statusBarRoot, root) ||
            !ReferenceEquals(_statusBarCoordinator, coordinator) || !ReferenceEquals(_geometry, geometry) ||
            bar.IsDisposed || root.IsDisposed || !ReferenceEquals(bar.Parent, root))
            return false;
        if (!coordinator.HasActiveTransitions) return false;
        bool drawable = coordinator.TryGetDisplayPlacement(bar, out LogicalBounds bounds, out LogicalBounds clip,
            completedLayoutOnly: true) && IntersectsWithArea(bounds, clip);
        return drawable && _state == UiWindowState.Open && generation == _statusBarGeneration &&
            ReferenceEquals(_statusBar, bar) && ReferenceEquals(_statusBarRoot, root) &&
            ReferenceEquals(_statusBarCoordinator, coordinator) && ReferenceEquals(_geometry, geometry) &&
            !bar.IsDisposed && !root.IsDisposed && ReferenceEquals(bar.Parent, root) && coordinator.HasActiveTransitions;
    }

    private static bool IntersectsWithArea(LogicalBounds first, LogicalBounds second)
    {
        LogicalBounds intersection = first.Intersect(second);
        return intersection.Width > 0 && intersection.Height > 0;
    }

    private sealed class StatusBarCompositeFrame(ControlFrame content, ControlFrame band, UiGeometrySnapshot geometry)
        : ICapturedDrawingFrame
    {
        private ControlFrame? _content = content;
        private ControlFrame? _band = band;
        public void Draw(IControlDrawingContext context, LogicalBounds viewport)
        {
            _content?.Draw(context, viewport, 0, 0, geometry.Public.ContentBounds);
            _band?.Draw(context, viewport, geometry.StatusBarBounds.X, geometry.StatusBarBounds.Y, geometry.StatusBarBounds);
        }
        public void Dispose()
        {
            ControlFrame? first = Interlocked.Exchange(ref _content, null);
            ControlFrame? second = Interlocked.Exchange(ref _band, null);
            Exception? failure = null;
            try { first?.Dispose(); } catch (Exception error) { failure = error; }
            try { second?.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
            if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    internal bool IsStatusBarBandPoint(double x, double y)
    {
        if (_geometry is not { StatusBarThickness: > 0 } geometry || !double.IsFinite(x) || !double.IsFinite(y)) return false;
        LogicalBounds band = geometry.StatusBarBounds;
        return band.Contains(x, y);
    }

    internal (double X, double Y) MapSurfacePointToContent(double x, double y) =>
        (x - StatusBarLeftInset, y - StatusBarTopInset);

    internal double StatusBarTopInset => _geometry?.StatusBarTopInset ?? 0;
    internal double StatusBarLeftInset => _geometry?.StatusBarLeftInset ?? 0;

    internal double? EffectiveMinimumContentWidth => _minimumContentWidth is double width
        ? width + (_statusBarEdge is UiStatusBarEdge.Left or UiStatusBarEdge.Right ? _statusBarThickness ?? 0 : 0)
        : null;
    internal double? EffectiveMinimumContentHeight => _minimumContentHeight is double height
        ? height + (_statusBarEdge is UiStatusBarEdge.Top or UiStatusBarEdge.Bottom ? _statusBarThickness ?? 0 : 0)
        : null;

    internal (double X, double Y) ContentSurfaceOrigin(UiGeometrySnapshot nativeGeometry) =>
        (nativeGeometry.ContentOffsetX + StatusBarLeftInset, ContentSurfaceOffsetY(nativeGeometry.ContentOffsetY));

    internal double ContentSurfaceOffsetY(double nativeContentOffsetY) => nativeContentOffsetY + StatusBarTopInset;
    internal double ContentSurfaceOffsetX(double nativeContentOffsetX) => nativeContentOffsetX + StatusBarLeftInset;
}
