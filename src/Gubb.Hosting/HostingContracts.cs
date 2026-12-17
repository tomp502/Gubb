using System.ComponentModel;
using System.Diagnostics;
using Gubb.Assets;
using Gubb.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Runtime.CompilerServices;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Themes;
using Gubb.Ui;
using Gubb.Shortcuts;

namespace Gubb.Hosting;

internal enum UiPaintOutcome
{
    Submitted,
    Retry,
    Skipped,
    Terminal
}

internal enum DesignerInsertionAxis { Horizontal, Vertical }
internal enum DesignerInsertionPosition { Before, After, Append }

/// <summary>Creates renderer-backed previews for unattached UI trees.</summary>
/// <remarks>Windows are opened through the application-created <see cref="UiContext"/>; previews do not create native windows.</remarks>
public sealed class UiRendering
{
    internal UiRendering(IUiRenderFactory factory) => Factory = factory;
    internal IUiRenderFactory Factory { get; }

    /// <summary>Attaches a fresh UI root to a preview rendered inside another control.</summary>
    /// <param name="root">An undisposed, unattached root without window-bound controls.</param>
    /// <param name="viewport">A finite non-negative logical viewport at origin zero.</param>
    /// <returns>A preview control that owns the preview rendering session and detaches, but does not dispose, its root.</returns>
    public UiPreview CreatePreview(UiRoot root, LogicalBounds viewport)
    {
        ArgumentNullException.ThrowIfNull(root);
        UiPreview.ValidateViewport(viewport);
        if (root.IsDisposed) throw new ObjectDisposedException(nameof(root));
        if (root.OwnerThreadId.HasValue || root.Parent is not null)
            throw new InvalidOperationException("Preview content must be a fresh, unattached UI root.");
        RejectHostedControls(root);
        return new UiPreview(this, root, viewport);
    }

    internal static void RejectHostedControls(UiNode node)
    {
        if (node is Control control && control is IUiWindowBoundControl)
            throw new InvalidOperationException("Window-bound controls cannot be used in a preview.");
        foreach (UiNode child in node.InternalChildren) RejectHostedControls(child);
    }

    internal static IUiContentBinding RequireWindowBinding(Control control)
    {
        UiNode? current = control;
        while (current is not null && current is not UiRoot) current = current.Parent;
        UiRoot? root = current as UiRoot;
        if (root is null || !PreviewRootRegistry.TryGet(root, out var registration) || !registration.IsHost ||
            registration.Binding is not { } binding || !ReferenceEquals(registration.Window?.Content.Root, root))
            throw new InvalidOperationException("A window-bound control must be attached beneath its reserved window root.");
        binding.ValidateAttachment(control);
        return binding;
    }
}

/// <summary>Identifies the root detached from a <see cref="UiPreview"/>.</summary>
/// <param name="root">The root whose preview attachment ended.</param>
public sealed class UiPreviewContentDetachedEventArgs(UiRoot root) : EventArgs
{
    /// <summary>Gets the detached root. The preview does not dispose it.</summary>
    public UiRoot Root { get; } = root;
}

/// <summary>Describes a completed primary pointer gesture on preview content.</summary>
/// <param name="x">The horizontal release coordinate in preview-local logical units.</param>
/// <param name="y">The vertical release coordinate in preview-local logical units.</param>
/// <param name="element">The visible element under the release point, or null for empty preview space.</param>
public sealed class UiPreviewElementClickedEventArgs(double x, double y, UiElement? element) : EventArgs
{
    /// <summary>Gets the preview-local horizontal release coordinate.</summary>
    public double X { get; } = x;
    /// <summary>Gets the preview-local vertical release coordinate.</summary>
    public double Y { get; } = y;
    /// <summary>Gets the visible preview element under the gesture, or <see langword="null"/> for empty preview space.</summary>
    public UiElement? Element { get; } = element;
}

/// <summary>Describes a completed middle-click on an eligible element.</summary>
/// <param name="element">The original hit element or its owning public composite.</param>
/// <param name="x">The logical X coordinate in the window's content area.</param>
/// <param name="y">The logical Y coordinate in the window's content area.</param>
public sealed class UiMiddleClickEventArgs(UiElement element, double x, double y) : EventArgs
{
    /// <summary>Gets the original hit element or its owning public composite.</summary>
    public UiElement Element { get; } = element ?? throw new ArgumentNullException(nameof(element));
    /// <summary>Gets the logical X coordinate in the window's content area.</summary>
    public double X { get; } = x;
    /// <summary>Gets the logical Y coordinate in the window's content area.</summary>
    public double Y { get; } = y;
    /// <summary>Gets or sets whether an application handled this middle-click.</summary>
    public bool Handled { get; set; }
    internal long GestureGeneration { get; init; }
    internal long ElementAttachmentVersion { get; init; }
}

/// <summary>Describes a change to a window's effective theme appearance.</summary>
/// <param name="oldAppearance">The effective appearance before the root theme changed.</param>
/// <param name="newAppearance">The effective appearance after the root theme changed.</param>
public sealed class UiWindowThemeAppearanceChangedEventArgs(ThemeAppearance oldAppearance, ThemeAppearance newAppearance) : EventArgs
{
    /// <summary>Gets the appearance previously applied to the window.</summary>
    public ThemeAppearance OldAppearance { get; } = oldAppearance;
    /// <summary>Gets the appearance now applied to the window.</summary>
    public ThemeAppearance NewAppearance { get; } = newAppearance;
}

/// <summary>Draws an unattached UI root inside a control and reports optional preview gestures.</summary>
/// <remarks>The preview arranges its content in the supplied logical viewport. Replacing or disposing the preview detaches its content root; it does not dispose that root.</remarks>
public sealed class UiPreview : Control, IControlPointerGestureTarget
{

    private readonly UiRendering _rendering;
    private readonly int _creationThread = Environment.CurrentManagedThreadId;
    private readonly IUiPreviewRenderSession _renderSession;
    private UiRoot _contentRoot;
    private LogicalBounds _viewport;
    private CachedPreviewFrame? _cachedFrame;
    private UiElement? _highlightedElement;
    private UiElement? _insertionParent, _insertionAfter;
    private DesignerInsertionHint? _designerInsertionHint;
    private ControlCoordinator? _coordinator;
    private EventHandler<UiPreviewElementClickedEventArgs>? _elementClicked;
    private bool _disposing;
    private bool _disposePending, _mutationInProgress, _suppressContentNotifications, _contentDetachedRaised;
    private PreviewClickGesture? _clickGesture;
    private int _operationDepth;
    private bool _rootRegistered;
    private readonly record struct DesignerInsertionHint(UiElement Parent, int ChildIndex, UiElement? Reference,
        PreviewInsertionPosition Position, PreviewInsertionAxis Axis, bool Reverse);

    internal override bool AddFrameworkStyleContribution(UiElement element, StyleResolver.FrameworkStyleContribution contribution)
    {
        if (!ReferenceEquals(element, this)) return false;
        contribution.Discover(StyleProperties.PreviewSelectionColor);
        contribution.Discover(StyleProperties.PreviewSelectionThickness);
        contribution.Discover(StyleProperties.PreviewInsertionColor);
        contribution.Discover(StyleProperties.PreviewInsertionThickness);
        contribution.Discover(StyleProperties.PreviewInsertionArmLength);
        contribution.Discover(StyleProperties.PreviewInsertionBracketHeight);
        contribution.Discover(StyleProperties.PreviewDesignerContrastColor);
        contribution.Discover(StyleProperties.PreviewDesignerOutlineThickness);
        contribution.Discover(StyleProperties.PreviewDesignerInset);
        contribution.Discover(StyleProperties.PreviewDesignerLineInset);
        contribution.Add(FrameworkStyleDefaults.PreviewSelectionColor);
        contribution.Add(FrameworkStyleDefaults.PreviewSelectionThickness);
        contribution.Add(FrameworkStyleDefaults.PreviewInsertionColor);
        contribution.Add(FrameworkStyleDefaults.PreviewInsertionThickness);
        contribution.Add(FrameworkStyleDefaults.PreviewInsertionArmLength);
        contribution.Add(FrameworkStyleDefaults.PreviewInsertionBracketHeight);
        contribution.Add(FrameworkStyleDefaults.PreviewDesignerContrastColor);
        contribution.Add(FrameworkStyleDefaults.PreviewDesignerOutlineThickness);
        contribution.Add(FrameworkStyleDefaults.PreviewDesignerInset);
        contribution.Add(FrameworkStyleDefaults.PreviewDesignerLineInset);
        return false;
    }

    internal UiPreview(UiRendering rendering, UiRoot root, LogicalBounds viewport)
    {
        _rendering = rendering;
        _contentRoot = root;
        _viewport = viewport;
        _renderSession = rendering.Factory.CreatePreviewSession();
        try
        {
            PreviewRootRegistry.Register(root, rendering, isHost: false, nativeKind: null);
            _rootRegistered = true;
            _coordinator = CreateCoordinator(root);
            _coordinator.Update(viewport);
            using ControlFrame prepared = _coordinator.Capture();
        }
        catch (Exception creationError)
        {
            Exception? cleanupFailure = null;
            try { _coordinator?.Dispose(); } catch (Exception error) { cleanupFailure = error; }
            if (root.OwnerThreadId.HasValue)
                try { root.Detach(); } catch (Exception error) { cleanupFailure = Combine(cleanupFailure, error); }
            if (!root.OwnerThreadId.HasValue)
            {
                _coordinator = null;
                if (_rootRegistered) { PreviewRootRegistry.Unregister(root, rendering); _rootRegistered = false; }
                try { _renderSession.Dispose(); } catch (Exception error) { cleanupFailure = Combine(cleanupFailure, error); }
            }
            if (cleanupFailure is not null) throw new AggregateException("Preview creation and cleanup both failed.", creationError, cleanupFailure);
            throw;
        }
    }

    /// <summary>Gets the UI root currently arranged and drawn by this preview.</summary>
    public UiRoot ContentRoot { get { VerifyOwnerThread(); return _contentRoot; } }
    /// <summary>Gets the preview's current logical viewport.</summary>
    public LogicalBounds Viewport { get { VerifyOwnerThread(); return _viewport; } }
    /// <summary>Gets a current, visible element's preview-local border bounds and clip.</summary>
    public bool TryGetElementPlacement(UiElement element, out LogicalBounds bounds, out LogicalBounds clip)
    {
        VerifyOwnerThread();
        ThrowIfPreviewDisposed();
        ArgumentNullException.ThrowIfNull(element);
        if (element.IsDisposed || element.OwnerThreadId is int owner && owner != _creationThread ||
            !IsCurrentMember(element) || _coordinator is null)
        {
            bounds = clip = default;
            return false;
        }
        return _coordinator.TryGetPreviewBounds(element, out bounds, out clip);
    }

    internal IReadOnlyDictionary<UiElement, (LogicalBounds Bounds, LogicalBounds Clip)>? GetDesignerInsertionPlacements(UiRoot expectedRoot)
    {
        VerifyOwnerThread();
        ThrowIfPreviewDisposed();
        ArgumentNullException.ThrowIfNull(expectedRoot);
        UiRoot root = _contentRoot;
        ControlCoordinator? coordinator = _coordinator;
        if (!ReferenceEquals(root, expectedRoot) || root.IsDisposed || coordinator is null) return null;
        IReadOnlyDictionary<UiElement, (LogicalBounds Bounds, LogicalBounds Clip)>? placements = coordinator.GetPreviewPlacements();
        return !_disposing && !_disposePending && !IsDisposed &&
            ReferenceEquals(_contentRoot, root) && ReferenceEquals(_coordinator, coordinator) ? placements : null;
    }

    /// <summary>Gets or sets the current live preview element shown with the preview selection outline.</summary>
    /// <remarks>Set to null to clear the highlight. A non-null element must remain a member of the current preview content.</remarks>
    public UiElement? HighlightedElement
    {
        get { VerifyOwnerThread(); return _highlightedElement; }
        set
        {
            VerifyOwnerThread();
            ThrowIfPreviewDisposed();
            if (value is not null && (!IsCurrentMember(value) || value.IsDisposed))
                throw new ArgumentException("The highlighted element must be a live member of the current preview content.", nameof(value));
            if (ReferenceEquals(_highlightedElement, value)) return;
            _highlightedElement = value;
            NotifyChanged(UiChangeKind.Paint);
        }
    }

    /// <summary>Shows the current source-order insertion destination; pass a direct child in <paramref name="after"/> to mark insertion after it.</summary>
    public void SetInsertionHint(UiElement? parent, UiElement? after = null)
    {
        VerifyOwnerThread();
        ThrowIfPreviewDisposed();
        if (parent is null)
        {
            if (_insertionParent is null && _designerInsertionHint is null) return;
            _insertionParent = _insertionAfter = null;
            _designerInsertionHint = null;
        }
        else
        {
            if (!IsCurrentMember(parent) || parent.IsDisposed)
                throw new ArgumentException("The insertion parent must be a live member of the current preview content.", nameof(parent));
            if (after is not null && (!IsCurrentMember(after) || after.IsDisposed || !ReferenceEquals(after.Parent, parent)))
                throw new ArgumentException("The insertion sibling must be a live direct child of the insertion parent.", nameof(after));
            if (_designerInsertionHint is null && ReferenceEquals(_insertionParent, parent) && ReferenceEquals(_insertionAfter, after)) return;
            _insertionParent = parent;
            _insertionAfter = after;
            _designerInsertionHint = null;
        }
        NotifyChanged(UiChangeKind.Paint);
    }

    internal void SetDesignerInsertionHint(UiElement parent, int childIndex, UiElement? reference,
        DesignerInsertionPosition position, DesignerInsertionAxis axis, bool reverse)
    {
        VerifyOwnerThread();
        ThrowIfPreviewDisposed();
        ArgumentNullException.ThrowIfNull(parent);
        if (!IsCurrentMember(parent) || parent.IsDisposed || childIndex < 0 || !Enum.IsDefined(position) || !Enum.IsDefined(axis))
            throw new ArgumentException("The Designer insertion slot must belong to the current preview content.");
        IReadOnlyList<UiNode> children = parent.Children;
        bool valid = position == DesignerInsertionPosition.Append
            ? reference is null && childIndex == children.Count
            : reference is not null && childIndex < children.Count && !reference.IsDisposed &&
                ReferenceEquals(children[childIndex], reference) && ReferenceEquals(reference.Parent, parent);
        if (!valid) throw new ArgumentException("The Designer insertion reference is no longer at its validated child index.");
        var next = new DesignerInsertionHint(parent, childIndex, reference,
            position switch
            {
                DesignerInsertionPosition.Before => PreviewInsertionPosition.Before,
                DesignerInsertionPosition.After => PreviewInsertionPosition.After,
                _ => PreviewInsertionPosition.Append
            },
            axis == DesignerInsertionAxis.Horizontal ? PreviewInsertionAxis.Horizontal : PreviewInsertionAxis.Vertical, reverse);
        if (_designerInsertionHint == next && _insertionParent is null) return;
        _insertionParent = _insertionAfter = null;
        _designerInsertionHint = next;
        NotifyChanged(UiChangeKind.Paint);
    }

    internal void ClearDesignerInsertionHint()
    {
        VerifyOwnerThread();
        ThrowIfPreviewDisposed();
        if (_designerInsertionHint is null) return;
        _designerInsertionHint = null;
        NotifyChanged(UiChangeKind.Paint);
    }

    /// <summary>Raised after a content root has been detached from this preview.</summary>
    public event EventHandler<UiPreviewContentDetachedEventArgs>? ContentDetached;
    /// <summary>Raised when an opted-in preview receives a completed primary pointer gesture.</summary>
    public event EventHandler<UiPreviewElementClickedEventArgs>? ElementClicked
    {
        add
        {
            VerifyOwnerThread();
            ThrowIfPreviewDisposed();
            _elementClicked += value;
        }
        remove
        {
            VerifyOwnerThread();
            _elementClicked -= value;
            if (_elementClicked is null) _clickGesture = null;
        }
    }

    /// <summary>Changes the preview's logical viewport and arranges its current content again.</summary>
    /// <param name="viewport">A finite non-negative logical viewport at origin zero.</param>
    /// <remarks>If arranging the new size fails, the previous viewport is restored before the error is rethrown.</remarks>
    public void SetViewport(LogicalBounds viewport) => RunPreviewOperation(() =>
    {
        ValidateViewport(viewport);
        if (_viewport == viewport) return 0;
        SuppressClickGesture();
        InvalidateCachedFrame();
        LogicalBounds previous = _viewport;
        _viewport = viewport;
        try
        {
            _coordinator!.Update(viewport);
            using ControlFrame prepared = _coordinator.Capture();
            if (_disposePending) throw new ObjectDisposedException(nameof(UiPreview));
        }
        catch (Exception error)
        {
            _viewport = previous;
            try { _coordinator?.Update(previous); }
            catch (Exception rollback) { throw new AggregateException("Preview viewport update and restoration both failed.", error, rollback); }
            throw;
        }
        NotifyChanged(UiChangeKind.Paint);
        return 0;
    });

    /// <summary>Replaces preview content with a fresh, unattached root.</summary>
    /// <param name="candidate">The new root to attach and arrange before the previous root is detached.</param>
    /// <returns>The previous root, detached but not disposed.</returns>
    public UiRoot ReplaceContent(UiRoot candidate) => RunPreviewOperation(() => ReplaceContentCore(candidate, null));

    internal UiRoot ReplaceContentForDesigner(UiRoot candidate, Action beforePreviousRetirement) =>
        RunPreviewOperation(() => ReplaceContentCore(candidate, beforePreviousRetirement ?? throw new ArgumentNullException(nameof(beforePreviousRetirement))));

    private UiRoot ReplaceContentCore(UiRoot candidate, Action? beforePreviousRetirement)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        if (candidate.IsDisposed) throw new ObjectDisposedException(nameof(candidate));
        if (candidate.OwnerThreadId.HasValue || candidate.Parent is not null)
            throw new InvalidOperationException("Replacement content must be a fresh, unattached UI root.");
        UiRendering.RejectHostedControls(candidate);
        if (ReferenceEquals(candidate, _contentRoot)) throw new ArgumentException("Replacement content must be a different root.", nameof(candidate));
        PreviewRootRegistry.Register(candidate, _rendering, isHost: false, nativeKind: null);
        ControlCoordinator? replacement = null;
        UiRoot previousRoot = _contentRoot;
        UiElement? previousInsertionParent = _insertionParent;
        UiElement? previousInsertionAfter = _insertionAfter;
        DesignerInsertionHint? previousDesignerInsertionHint = _designerInsertionHint;
        bool insertionHintCleared = false;
        try
        {
            replacement = CreateCoordinator(candidate);
            replacement.Update(_viewport);
            using (replacement.Capture()) { }
            if (_disposePending) throw new ObjectDisposedException(nameof(UiPreview));
            if (beforePreviousRetirement is not null && (_insertionParent is not null || _designerInsertionHint is not null))
            {
                insertionHintCleared = true;
                SetInsertionHint(null);
                if (_disposePending) throw new ObjectDisposedException(nameof(UiPreview));
            }
            beforePreviousRetirement?.Invoke();
            if (_disposePending) throw new ObjectDisposedException(nameof(UiPreview));
        }
        catch (Exception preparationError)
        {
            Exception? cleanupError = CleanupUnpublishedCandidate();
            try { RestoreInsertionHintIfCurrent(); } catch (Exception error) { cleanupError = Combine(cleanupError, error); }
            if (cleanupError is not null) throw new AggregateException("Preview content preparation and detachment both failed.", preparationError, cleanupError);
            throw;
        }

        SuppressClickGesture();
        ControlCoordinator? previousCoordinator = _coordinator;
        Exception? retirementFailure = null;
        try { InvalidateCachedFrame(); }
        catch (Exception error) { retirementFailure = error; }
        try { previousCoordinator?.Dispose(); }
        catch (Exception error) { retirementFailure = Combine(retirementFailure, error); }
        if (previousRoot.OwnerThreadId.HasValue)
        {
            Exception? candidateCleanup = CleanupUnpublishedCandidate();
            try { RestoreInsertionHintIfCurrent(); } catch (Exception error) { candidateCleanup = Combine(candidateCleanup, error); }
            Exception failure = retirementFailure ?? new InvalidOperationException("The previous preview root remained attached during replacement.");
            if (candidateCleanup is not null) failure = Combine(failure, candidateCleanup);
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
        if (_disposePending)
        {
            Exception? candidateCleanup = null;
            try { replacement.Dispose(); } catch (Exception error) { candidateCleanup = error; }
            if (!candidate.OwnerThreadId.HasValue) PreviewRootRegistry.Unregister(candidate, _rendering);
            Exception failure = new ObjectDisposedException(nameof(UiPreview));
            if (retirementFailure is not null) failure = new AggregateException(failure, retirementFailure);
            if (candidateCleanup is not null) failure = new AggregateException(failure, candidateCleanup);
            throw failure;
        }
        _contentRoot = candidate;
        _coordinator = replacement;
        _insertionParent = _insertionAfter = null;
        _designerInsertionHint = null;
        PreviewRootRegistry.Unregister(previousRoot, _rendering);
        if (_highlightedElement is not null && !IsCurrentMember(_highlightedElement)) _highlightedElement = null;
        NotifyChanged(UiChangeKind.Paint);
        if (retirementFailure is not null) ExceptionDispatchInfo.Capture(retirementFailure).Throw();
        return previousRoot;

        void RestoreInsertionHintIfCurrent()
        {
            if (!insertionHintCleared || IsDisposed || _disposing || _disposePending ||
                !ReferenceEquals(_contentRoot, previousRoot) || previousRoot.IsDisposed) return;
            if (previousDesignerInsertionHint is { } designerHint)
            {
                if (!IsCurrentMember(designerHint.Parent) || designerHint.Parent.IsDisposed) return;
                SetDesignerInsertionHint(designerHint.Parent, designerHint.ChildIndex, designerHint.Reference,
                    designerHint.Position switch
                    {
                        PreviewInsertionPosition.Before => DesignerInsertionPosition.Before,
                        PreviewInsertionPosition.After => DesignerInsertionPosition.After,
                        _ => DesignerInsertionPosition.Append
                    },
                    designerHint.Axis == PreviewInsertionAxis.Horizontal
                        ? DesignerInsertionAxis.Horizontal : DesignerInsertionAxis.Vertical,
                    designerHint.Reverse);
                return;
            }
            if (previousInsertionParent is null || !IsCurrentMember(previousInsertionParent) || previousInsertionParent.IsDisposed ||
                previousInsertionAfter is not null &&
                    (!IsCurrentMember(previousInsertionAfter) || previousInsertionAfter.IsDisposed ||
                     !ReferenceEquals(previousInsertionAfter.Parent, previousInsertionParent))) return;
            SetInsertionHint(previousInsertionParent, previousInsertionAfter);
        }

        Exception? CleanupUnpublishedCandidate()
        {
            Exception? cleanup = null;
            try { replacement?.Dispose(); } catch (Exception error) { cleanup = error; }
            if (candidate.OwnerThreadId.HasValue)
                try { candidate.Detach(); } catch (Exception error) { cleanup = Combine(cleanup, error); }
            if (!candidate.OwnerThreadId.HasValue) PreviewRootRegistry.Unregister(candidate, _rendering);
            return cleanup;
        }
    }

    internal override void OnAttached()
    {
        base.OnAttached();
        VerifyCreationThread();
        PreviewRootRegistry.Registration? host = FindHostRegistration();
        if (host is null)
            throw new InvalidOperationException("A preview must be attached beneath a registered window host.");
        _rendering.Factory.ValidatePreviewCompatible(host.Rendering.Factory, host.NativeKind!.Value);
    }

    internal void ValidateForTarget(UiRendering rendering, UiNativeTargetKind kind)
    {
        _rendering.Factory.ValidatePreviewCompatible(rendering.Factory, kind);
    }

    internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default)
    {
        VerifyOwnerThread();
        ThrowIfPreviewDisposed();
        ControlCoordinator coordinator = _coordinator ?? throw new InvalidOperationException("The preview is not attached to a host.");
        UiRoot capturedRoot = _contentRoot;
        long capturedRootAttachment = capturedRoot.AttachmentVersion;
        LogicalBounds capturedViewport = _viewport;
        CachedPreviewFrame? cached = _cachedFrame;
        if (cached is not null && ReferenceEquals(_cachedFrame, cached) &&
            cached.Matches(coordinator, capturedRoot, capturedViewport, capturedRootAttachment))
        {
            bool cachedFrameCurrent = coordinator.IsPreviewFrameCurrent(cached.Frame);
            VerifyCaptureIdentity(coordinator, capturedRoot, capturedRootAttachment, capturedViewport);
            if (cachedFrameCurrent && ReferenceEquals(_cachedFrame, cached) &&
                cached.Matches(coordinator, capturedRoot, capturedViewport, capturedRootAttachment) &&
                CanReuseForPreview(cached.Frame))
            {
                CapturePreviewOverlays(coordinator, out PreviewSelectionOutline? cachedSelected,
                    out PreviewInsertionMarker? cachedInsertion, out PreviewDesignerInsertionMarker? cachedDesignerInsertion);
                PreviewOverlayAppearance cachedAppearance = CapturePreviewOverlayAppearance();
                VerifyCaptureIdentity(coordinator, capturedRoot, capturedRootAttachment, capturedViewport);
                cachedFrameCurrent = coordinator.IsPreviewFrameCurrent(cached.Frame);
                VerifyCaptureIdentity(coordinator, capturedRoot, capturedRootAttachment, capturedViewport);
                if (cachedFrameCurrent && ReferenceEquals(_cachedFrame, cached) &&
                    cached.Matches(coordinator, capturedRoot, capturedViewport, capturedRootAttachment) &&
                    CanReuseForPreview(cached.Frame))
                    return CreateCachedPreviewDrawing(cached, cachedSelected, cachedInsertion, cachedDesignerInsertion,
                        cachedAppearance);
            }
        }
        if (_cachedFrame is not null) InvalidateCachedFrame();

        ControlFrame? frame = coordinator.Capture();
        CachedPreviewFrame? publishedOwner = null;
        try
        {
            VerifyCaptureIdentity(coordinator, capturedRoot, capturedRootAttachment, capturedViewport);
            CapturePreviewOverlays(coordinator, out PreviewSelectionOutline? selected,
                out PreviewInsertionMarker? insertion, out PreviewDesignerInsertionMarker? designerInsertion);
            PreviewOverlayAppearance appearance = CapturePreviewOverlayAppearance();
            VerifyCaptureIdentity(coordinator, capturedRoot, capturedRootAttachment, capturedViewport);
            bool frameCurrent = coordinator.IsPreviewFrameCurrent(frame);
            VerifyCaptureIdentity(coordinator, capturedRoot, capturedRootAttachment, capturedViewport);
            if (frameCurrent && CanReuseForPreview(frame))
            {
                var owner = new CachedPreviewFrame(coordinator, capturedRoot, capturedRootAttachment,
                    capturedViewport, frame);
                _cachedFrame = owner;
                publishedOwner = owner;
                frame = null;
                return CreateCachedPreviewDrawing(owner, selected, insertion, designerInsertion, appearance);
            }

            var uncachedDrawing = new PreviewDrawing(frame, capturedViewport, selected, insertion, designerInsertion,
                appearance);
            frame = null;
            return uncachedDrawing;
        }
        catch (Exception captureError)
        {
            if (frame is not null)
                try { frame.Dispose(); }
                catch (Exception cleanupError) { throw new AggregateException("Preview capture and resource cleanup both failed.", captureError, cleanupError); }
            if (publishedOwner is not null && ReferenceEquals(_cachedFrame, publishedOwner))
                try { InvalidateCachedFrame(); }
                catch (Exception cleanupError) { throw new AggregateException("Preview capture and cached-frame cleanup both failed.", captureError, cleanupError); }
            throw;
        }
    }

    private void VerifyCaptureIdentity(ControlCoordinator coordinator, UiRoot root, long rootAttachment,
        LogicalBounds viewport)
    {
        ThrowIfPreviewDisposed();
        if (!ReferenceEquals(_coordinator, coordinator) || !ReferenceEquals(_contentRoot, root) ||
            root.AttachmentVersion != rootAttachment || _viewport != viewport)
            throw new InvalidOperationException("The preview changed during drawing capture; retry the paint.");
    }

    private PreviewDrawing CreateCachedPreviewDrawing(CachedPreviewFrame owner, PreviewSelectionOutline? selected,
        PreviewInsertionMarker? insertion, PreviewDesignerInsertionMarker? designerInsertion,
        PreviewOverlayAppearance appearance)
    {
        IDisposable? frameLease = null;
        try
        {
            frameLease = owner.Borrow();
            var drawing = new PreviewDrawing(owner.Frame, _viewport, selected, insertion, designerInsertion,
                appearance)
            { FrameLease = frameLease };
            frameLease = null;
            return drawing;
        }
        catch (Exception error)
        {
            try { frameLease?.Dispose(); }
            catch (Exception cleanupError) { throw new AggregateException("Preview drawing creation and frame-borrow cleanup both failed.", error, cleanupError); }
            throw;
        }
    }

    private void CapturePreviewOverlays(ControlCoordinator coordinator, out PreviewSelectionOutline? selected,
        out PreviewInsertionMarker? insertion, out PreviewDesignerInsertionMarker? designerInsertion)
    {
        selected = _highlightedElement is { } element && IsCurrentMember(element) &&
            !element.IsDisposed && coordinator.TryGetPreviewBounds(element, out LogicalBounds bounds, out LogicalBounds selectionClip)
            ? new PreviewSelectionOutline(bounds, selectionClip) : null;
        insertion = null;
        designerInsertion = null;
        if (_insertionParent is { } parent)
        {
            bool validParent = IsCurrentMember(parent) && !parent.IsDisposed;
            bool validAfter = _insertionAfter is null || IsCurrentMember(_insertionAfter) &&
                !_insertionAfter.IsDisposed && ReferenceEquals(_insertionAfter.Parent, parent);
            if (!validParent || !validAfter) _insertionParent = _insertionAfter = null;
            else
            {
                UiElement target = _insertionAfter ?? parent;
                if (coordinator.TryGetPreviewBounds(target, out LogicalBounds targetBounds, out LogicalBounds clip))
                    insertion = new PreviewInsertionMarker(targetBounds, clip);
            }
        }
        if (_designerInsertionHint is { } designerHint)
        {
            if (!IsDesignerInsertionCurrent(designerHint) ||
                !coordinator.TryGetPreviewBounds(designerHint.Parent, out LogicalBounds parentBounds, out LogicalBounds parentClip))
                _designerInsertionHint = null;
            else if (TryGetDesignerInsertionLine(designerHint, parentBounds, out LogicalBounds line))
                designerInsertion = new PreviewDesignerInsertionMarker(parentBounds, line, parentClip,
                    designerHint.Axis, designerHint.Position);
            else _designerInsertionHint = null;
        }
    }

    private PreviewOverlayAppearance CapturePreviewOverlayAppearance() => new(
        EffectivePreviewValue(StyleProperties.PreviewSelectionColor, FrameworkStyleDefaults.PreviewSelectionColor),
        EffectivePreviewValue(StyleProperties.PreviewSelectionThickness, FrameworkStyleDefaults.PreviewSelectionThickness),
        EffectivePreviewValue(StyleProperties.PreviewInsertionColor, FrameworkStyleDefaults.PreviewInsertionColor),
        EffectivePreviewValue(StyleProperties.PreviewInsertionThickness, FrameworkStyleDefaults.PreviewInsertionThickness),
        EffectivePreviewValue(StyleProperties.PreviewInsertionArmLength, FrameworkStyleDefaults.PreviewInsertionArmLength),
        EffectivePreviewValue(StyleProperties.PreviewInsertionBracketHeight, FrameworkStyleDefaults.PreviewInsertionBracketHeight),
        EffectivePreviewValue(StyleProperties.PreviewDesignerContrastColor, FrameworkStyleDefaults.PreviewDesignerContrastColor),
        EffectivePreviewValue(StyleProperties.PreviewDesignerOutlineThickness, FrameworkStyleDefaults.PreviewDesignerOutlineThickness),
        EffectivePreviewValue(StyleProperties.PreviewDesignerInset, FrameworkStyleDefaults.PreviewDesignerInset),
        EffectivePreviewValue(StyleProperties.PreviewDesignerLineInset, FrameworkStyleDefaults.PreviewDesignerLineInset));

    private T EffectivePreviewValue<T>(StyleProperty<T> property, StyleDeclaration<T> fallback) =>
        TryGetEffectiveStyle(property, out EffectiveStyle<T> effective) ? effective.Value : fallback.Value.Value;

    private static bool CanReuseForPreview(ControlFrame frame)
    {
        foreach (CapturedControl control in frame.Controls)
            if (control.Origin is { } origin && !IsStockPreviewOrigin(origin)) return false;
        foreach (CapturedControl control in frame.DrawOrder)
        {
            if (control.Origin is { } origin && !IsStockPreviewOrigin(origin)) return false;
            if (control.Drawing is { } drawing && !IsImmutablePreviewDrawing(drawing)) return false;
        }
        return true;
    }

    private static bool IsStockPreviewOrigin(UiNode origin)
    {
        Type type = origin.GetType();
        return type == typeof(Label) || type == typeof(Rectangle) || type == typeof(Button) ||
            type == typeof(ListBox.DecoratedRowButton) ||
            type == typeof(ToggleButton) || type == typeof(LinkLabel) || type == typeof(DropDownList) ||
            type == typeof(CheckBox) || type == typeof(RadioButton) || type == typeof(Slider) ||
            type == typeof(TextBox) || type == typeof(TextEditor) || type == typeof(ProgressBar) ||
            type == typeof(Image) || type == typeof(TreeView);
    }

    private static bool IsImmutablePreviewDrawing(ControlDrawing drawing) => drawing switch
    {
        LabelDrawing label => label.Icon is null || IsImmutableCapturedIcon(label.Icon.Value),
        PreparedLabelDrawing label => label.Layout is not null && (label.Icon is null || IsImmutableCapturedIcon(label.Icon.Value)),
        PreparedInlineDrawing inline => inline.Layout is not null &&
            inline.Palette is System.Collections.ObjectModel.ReadOnlyCollection<RgbColor> &&
            inline.Backgrounds is System.Collections.ObjectModel.ReadOnlyCollection<RgbaColor?> &&
            inline.VisibleOwners is System.Collections.ObjectModel.ReadOnlyCollection<bool>,
        RectangleDrawing => true,
        RoundedOutlineDrawing => true,
        TreeViewBranchGuidesDrawing guides => guides.Cores is LogicalBounds[] && guides.Halos is LogicalBounds[],
        ImageDrawing image => image.Source is null || IsImmutableCapturedIcon(image.Source.Value),
        ButtonDrawing button => (button.Icon is null || IsImmutableCapturedIcon(button.Icon.Value)) &&
            (button.LeadingArtwork is not { } leadingArtwork ||
                (leadingArtwork.Image is null || leadingArtwork.Image is DecodedRasterImage) &&
                (leadingArtwork.FallbackImage is null || IsImmutableCapturedIcon(leadingArtwork.FallbackImage.Value))) &&
            (button.ButtonArtworkImage is null || IsImmutableCapturedIcon(button.ButtonArtworkImage.Value)) &&
            (button.ChoiceArtwork?.MarkImage is null || IsImmutableCapturedIcon(button.ChoiceArtwork.Value.MarkImage.Value)),
        ToggleButtonDrawing => true,
        LinkLabelDrawing => true,
        DropDownListDrawing => true,
        CheckBoxDrawing => true,
        RadioButtonDrawing => true,
        SliderDrawing => true,
        ProgressBarDrawing => true,
        TextBoxDrawing textBox => textBox.Geometry is null || textBox.Geometry is TextEditorGeometry,
        TextEditorDrawing editor => editor.Geometry is not null &&
            (editor.PlaceholderGeometry is null || editor.PlaceholderGeometry is TextEditorGeometry) &&
            (editor.HighlightingSnapshot is null || editor.HighlightingSnapshot is TextEditorHighlightingSnapshot),
        _ => false
    };

    private static bool IsImmutableCapturedIcon(CapturedIcon icon) => icon.Source is RasterImage or SvgImage;

    private void InvalidateCachedFrame()
    {
        CachedPreviewFrame? cached = _cachedFrame;
        _cachedFrame = null;
        cached?.ReleaseCacheReference();
    }

    private sealed class CachedPreviewFrame
    {
        private readonly int _ownerThread = Environment.CurrentManagedThreadId;
        private readonly ControlCoordinator _coordinator;
        private readonly UiRoot _root;
        private readonly long _rootAttachment;
        private readonly LogicalBounds _viewport;
        private int _references = 1;
        private bool _cacheReference = true, _released;

        internal CachedPreviewFrame(ControlCoordinator coordinator, UiRoot root, long rootAttachment,
            LogicalBounds viewport, ControlFrame frame)
        {
            _coordinator = coordinator;
            _root = root;
            _rootAttachment = rootAttachment;
            _viewport = viewport;
            Frame = frame;
        }

        internal ControlFrame Frame { get; }

        internal bool Matches(ControlCoordinator coordinator, UiRoot root, LogicalBounds viewport, long rootAttachment) =>
            !_released && ReferenceEquals(_coordinator, coordinator) && ReferenceEquals(_root, root) &&
            _rootAttachment == rootAttachment && _rootAttachment == root.AttachmentVersion && _viewport == viewport;

        internal IDisposable Borrow()
        {
            VerifyOwnerThread();
            if (_released) throw new ObjectDisposedException(nameof(CachedPreviewFrame));
            var lease = new BorrowedFrameLease(this);
            checked { _references++; }
            return lease;
        }

        internal void ReleaseCacheReference()
        {
            VerifyOwnerThread();
            if (!_cacheReference) return;
            _cacheReference = false;
            ReleaseReference();
        }

        private void ReleaseBorrow()
        {
            VerifyOwnerThread();
            ReleaseReference();
        }

        private void ReleaseReference()
        {
            if (_references <= 0) throw new InvalidOperationException("The cached preview frame reference count is invalid.");
            if (--_references != 0) return;
            _released = true;
            Frame.Dispose();
        }

        private void VerifyOwnerThread()
        {
            if (_ownerThread != Environment.CurrentManagedThreadId)
                throw new InvalidOperationException("A cached preview frame must be released on its owning thread.");
        }

        private sealed class BorrowedFrameLease(CachedPreviewFrame owner) : IDisposable
        {
            private bool _disposed;
            public void Dispose()
            {
                owner.VerifyOwnerThread();
                if (_disposed) return;
                _disposed = true;
                owner.ReleaseBorrow();
            }
        }
    }

    internal override void VerifyOwnerThread()
    {
        base.VerifyOwnerThread();
        VerifyCreationThread();
    }

    internal override bool ShouldDeferDispose()
    {
        _clickGesture = null;
        if (_disposing) return true;
        if (_operationDepth != 0 || _contentRoot.HasDetachingNodeInSubtree())
        {
            _disposePending = true;
            return true;
        }
        _disposePending = false;
        _disposing = true;
        return false;
    }

    internal override void OnDisposeAbandoned() => _disposing = false;

    internal override void ReleaseOwnedResources()
    {
        _insertionParent = _insertionAfter = null;
        _designerInsertionHint = null;
        Exception? failure = null;
        try { InvalidateCachedFrame(); }
        catch (Exception error) { failure = error; }
        try { _coordinator?.Dispose(); }
        catch (Exception error) { failure = Combine(failure, error); }
        if (_contentRoot.OwnerThreadId.HasValue)
        {
            try { _contentRoot.Detach(); }
            catch (Exception error) { failure = Combine(failure, error); }
        }
        if (!_contentRoot.OwnerThreadId.HasValue)
        {
            _coordinator = null;
            if (_rootRegistered) { PreviewRootRegistry.Unregister(_contentRoot, _rendering); _rootRegistered = false; }
            EventHandler<UiPreviewContentDetachedEventArgs>? handlers = ContentDetached;
            if (!_contentDetachedRaised && handlers is not null)
            {
                _contentDetachedRaised = true;
                var args = new UiPreviewContentDetachedEventArgs(_contentRoot);
                foreach (EventHandler<UiPreviewContentDetachedEventArgs> handler in handlers.GetInvocationList())
                    try { handler(this, args); }
                    catch (Exception error) { failure = Combine(failure, error); }
            }
            else _contentDetachedRaised = true;
            try { _renderSession.Dispose(); }
            catch (Exception error) { failure = Combine(failure, error); }
        }
        else failure = Combine(failure, new InvalidOperationException("Preview content remained attached during final disposal; its registration and renderer were retained."));
        base.ReleaseOwnedResources();
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    /// <summary>Completes the base control's dispose hook; the preview's root and renderer are retired during disposal.</summary>
    protected override void DisposeCore() => base.DisposeCore();

    internal static void ValidateViewport(LogicalBounds viewport)
    {
        if (viewport.X != 0 || viewport.Y != 0 || !double.IsFinite(viewport.Width) || !double.IsFinite(viewport.Height) ||
            viewport.Width < 0 || viewport.Height < 0)
            throw new ArgumentOutOfRangeException(nameof(viewport), "A preview viewport must have origin zero and finite, non-negative dimensions.");
    }

    private ControlCoordinator CreateCoordinator(UiRoot root) => new(root,
        () => OnContentChanged(root),
        _renderSession.PrepareText, _renderSession.PrepareInline, _renderSession.PrepareEditor, _renderSession.MeasureText,
        _renderSession.MeasureInlineMaxContent, _renderSession.MeasureInlineIntrinsic, _renderSession.PrepareTextBox);

    private void OnContentChanged(UiRoot root)
    {
        if (!ReferenceEquals(_contentRoot, root)) return;
        Exception? failure = null;
        try { InvalidateCachedFrame(); }
        catch (Exception error) { failure = error; }
        if (_suppressContentNotifications || _disposing)
        {
            if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
            return;
        }
        SuppressClickGesture();
        try { NotifyChanged(UiChangeKind.Paint); }
        catch (Exception error) { failure = Combine(failure, error); }
        if (_disposePending && _operationDepth == 0 && !root.HasDetachingNodeInSubtree())
        {
            _disposePending = false;
            try { Dispose(); }
            catch (Exception error) { failure = Combine(failure, error); }
        }
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private bool IsCurrentMember(UiElement element)
    {
        if (element.IsDisposed || element.OwnerThreadId is int elementOwner && elementOwner != _creationThread ||
            _contentRoot.OwnerThreadId is int rootOwner && rootOwner != _creationThread) return false;
        for (UiNode? current = element; current is not null; current = current.Parent)
            if (ReferenceEquals(current, _contentRoot)) return true;
        return false;
    }

    private bool IsDesignerInsertionCurrent(DesignerInsertionHint hint)
    {
        if (!IsCurrentMember(hint.Parent) || hint.Parent.IsDisposed || hint.ChildIndex < 0) return false;
        IReadOnlyList<UiNode> children = hint.Parent.Children;
        if (hint.Position == PreviewInsertionPosition.Append)
            return hint.Reference is null && hint.ChildIndex == children.Count;
        return hint.Reference is not null && hint.ChildIndex < children.Count && !hint.Reference.IsDisposed &&
            ReferenceEquals(children[hint.ChildIndex], hint.Reference) && ReferenceEquals(hint.Reference.Parent, hint.Parent);
    }

    private bool TryGetDesignerInsertionLine(DesignerInsertionHint hint, LogicalBounds parentBounds,
        out LogicalBounds line)
    {
        const double thickness = 6;
        line = default;
        if (parentBounds.Width <= 0 || parentBounds.Height <= 0) return false;
        IReadOnlyList<UiNode> children = hint.Parent.Children;
        UiElement? target = hint.Reference;
        bool sourceAfter = hint.Position is PreviewInsertionPosition.After or PreviewInsertionPosition.Append;
        if (hint.Position == PreviewInsertionPosition.Append && children.Count > 0)
            target = children[^1] as UiElement;

        bool physicalAfter = sourceAfter != hint.Reverse;
        double edge;
        if (target is null)
            edge = hint.Axis == PreviewInsertionAxis.Horizontal
                ? physicalAfter ? parentBounds.Right : parentBounds.X
                : physicalAfter ? parentBounds.Bottom : parentBounds.Y;
        else
        {
            if (target.IsDisposed || !ReferenceEquals(target.Parent, hint.Parent) ||
                _coordinator is not { } coordinator ||
                !coordinator.TryGetPreviewBounds(target, out LogicalBounds targetBounds, out _)) return false;
            edge = hint.Axis == PreviewInsertionAxis.Horizontal
                ? physicalAfter ? targetBounds.Right : targetBounds.X
                : physicalAfter ? targetBounds.Bottom : targetBounds.Y;
        }

        line = hint.Axis == PreviewInsertionAxis.Horizontal
            ? new LogicalBounds(edge - thickness / 2, parentBounds.Y, thickness, parentBounds.Height)
            : new LogicalBounds(parentBounds.X, edge - thickness / 2, parentBounds.Width, thickness);
        return true;
    }

    bool IControlPointerGestureTarget.HasPointerPressedHandler => _elementClicked is not null;

    void IControlPointerGestureTarget.RaisePointerPressed(double x, double y)
    {
        VerifyOwnerThread();
        if (_elementClicked is null || _disposing || _disposePending || _coordinator is not { } coordinator) return;
        UiRoot root = _contentRoot;
        if (!coordinator.TryHitTestPreviewElement(x, y, _viewport, out UiElement? target)) return;
        _clickGesture = new(root, target, target?.AttachmentVersion ?? 0, x, y, _viewport, Suppressed: false);
    }

    void IControlPointerGestureTarget.RaisePointerMoved(double x, double y)
    {
        VerifyOwnerThread();
        if (_clickGesture is not { } gesture) return;
        _clickGesture = gesture with { Suppressed = gesture.Suppressed || MovedEnough(gesture, x, y) || !IsClickGestureCurrent(gesture) };
    }

    void IControlPointerGestureTarget.RaisePointerReleased(double x, double y)
    {
        VerifyOwnerThread();
        if (_clickGesture is not { } gesture) return;
        _clickGesture = null;
        if (_elementClicked is null || gesture.Suppressed || MovedEnough(gesture, x, y) || !IsClickGestureCurrent(gesture) ||
            _coordinator is not { } coordinator || !coordinator.TryHitTestPreviewElement(x, y, _viewport, out UiElement? releaseTarget) ||
            !ReferenceEquals(releaseTarget, gesture.Element)) return;
        var args = new UiPreviewElementClickedEventArgs(x, y, gesture.Element);
        EventHandler<UiPreviewElementClickedEventArgs>? handlers = _elementClicked;
        if (handlers is null) return;
        foreach (EventHandler<UiPreviewElementClickedEventArgs> handler in handlers.GetInvocationList())
            handler(this, args);
    }

    void IControlPointerGestureTarget.RaisePointerCancelled() => _clickGesture = null;

    private void SuppressClickGesture()
    {
        if (_clickGesture is { } gesture) _clickGesture = gesture with { Suppressed = true };
    }

    private bool IsClickGestureCurrent(PreviewClickGesture gesture) =>
        ReferenceEquals(_contentRoot, gesture.Root) && !gesture.Root.IsDisposed &&
        gesture.Root.OwnerThreadId == _creationThread && _viewport == gesture.Viewport &&
        (gesture.Element is null || !gesture.Element.IsDisposed && IsCurrentMember(gesture.Element) &&
            gesture.Element.AttachmentVersion == gesture.AttachmentVersion);

    private static bool MovedEnough(PreviewClickGesture gesture, double x, double y) =>
        !double.IsFinite(x) || !double.IsFinite(y) ||
        Math.Abs(x - gesture.StartX) >= UiDragDrop.PointerThreshold || Math.Abs(y - gesture.StartY) >= UiDragDrop.PointerThreshold;

    private readonly record struct PreviewClickGesture(UiRoot Root, UiElement? Element, long AttachmentVersion,
        double StartX, double StartY, LogicalBounds Viewport, bool Suppressed);

    private PreviewRootRegistry.Registration? FindHostRegistration()
    {
        UiElement? current = Parent;
        while (current is not null)
        {
            if (current is UiRoot root && PreviewRootRegistry.TryGet(root, out PreviewRootRegistry.Registration registration) && registration.IsHost)
                return registration;
            current = current.Parent;
        }
        return null;
    }

    private void VerifyCreationThread()
    {
        if (_creationThread != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("The preview is owner-thread-only from its creation thread.");
    }

    private void ThrowIfPreviewDisposed()
    {
        if (IsDisposed || _disposing || _disposePending) throw new ObjectDisposedException(nameof(UiPreview));
    }

    private T RunPreviewOperation<T>(Func<T> operation)
    {
        VerifyOwnerThread();
        ThrowIfPreviewDisposed();
        if (_mutationInProgress) throw new InvalidOperationException("Preview viewport and content mutations cannot be reentered.");
        if (_contentRoot.HasDetachingNodeInSubtree())
            throw new InvalidOperationException("Preview content cannot be mutated while part of its tree is detaching.");
        _operationDepth++;
        _mutationInProgress = true;
        bool previousSuppression = _suppressContentNotifications;
        _suppressContentNotifications = true;
        T result = default!;
        Exception? failure = null;
        try { result = operation(); }
        catch (Exception error) { failure = error; }
        finally
        {
            _suppressContentNotifications = previousSuppression;
            _mutationInProgress = false;
            _operationDepth--;
        }
        if (_operationDepth == 0 && _disposePending)
        {
            _disposePending = false;
            try { Dispose(); }
            catch (Exception cleanupError) { failure = Combine(failure, cleanupError); }
        }
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
        return result;
    }

    private static Exception Combine(Exception? first, Exception second) =>
        first is null ? second : new AggregateException(first, second);
}

internal static class PreviewRootRegistry
{
    internal sealed class Registration(UiRendering rendering, bool isHost, UiNativeTargetKind? nativeKind,
        IUiContentBinding? binding = null, UiWindow? window = null)
    {
        internal UiRendering Rendering { get; } = rendering;
        internal bool IsHost { get; } = isHost;
        internal UiNativeTargetKind? NativeKind { get; set; } = nativeKind;
        internal IUiContentBinding? Binding { get; } = binding;
        internal UiWindow? Window { get; set; } = window;
    }
    private static readonly ConditionalWeakTable<UiRoot, Registration> Roots = new();
    private static readonly object Gate = new();

    internal static Registration Register(UiRoot root, UiRendering rendering, bool isHost, UiNativeTargetKind? nativeKind,
        IUiContentBinding? binding = null, UiWindow? window = null)
    {
        lock (Gate)
        {
            if (Roots.TryGetValue(root, out _)) throw new InvalidOperationException("The UI root is already registered with a renderer.");
            var registration = new Registration(rendering, isHost, nativeKind, binding, window);
            Roots.Add(root, registration);
            return registration;
        }
    }

    internal static bool TryGet(UiRoot root, out Registration registration) => Roots.TryGetValue(root, out registration!);
    internal static void Unregister(UiRoot root, UiRendering rendering)
    {
        lock (Gate)
            if (Roots.TryGetValue(root, out Registration? existing) && ReferenceEquals(existing.Rendering, rendering)) Roots.Remove(root);
    }
}

/// <summary>Pairs a UI root with the layout policy used when a window opens it.</summary>
public sealed class UiContent
{
    private UiContent(UiRoot root, Func<LogicalBounds, IReadOnlyList<ControlPlacement>>? arrange = null,
        MessageDialogPreparation? messageDialogPreparation = null)
    { Root = root; Arrange = arrange; MessageDialogPreparation = messageDialogPreparation; }
    /// <summary>Gets the root attached to the window.</summary>
    public UiRoot Root { get; }
    internal Func<LogicalBounds, IReadOnlyList<ControlPlacement>>? Arrange { get; }
    internal MessageDialogPreparation? MessageDialogPreparation { get; }
    /// <summary>Uses the root's normal layout rules to fill the window content area.</summary>
    /// <param name="root">A fresh root that is not already attached to a window or preview.</param>
    /// <returns>Content configured for automatic layout.</returns>
    public static UiContent Automatic(UiRoot root)
    {
        ArgumentNullException.ThrowIfNull(root);
        return new UiContent(root);
    }
    internal static UiContent Automatic(UiRoot root, MessageDialogPreparation preparation)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(preparation);
        return new UiContent(root, messageDialogPreparation: preparation);
    }
    /// <summary>Arranges direct root controls with an application-supplied layout function.</summary>
    /// <param name="root">A fresh root that is not already attached to a window or preview.</param>
    /// <param name="arrange">Called with the logical content bounds; return placements for the root's controls.</param>
    /// <returns>Content configured for manual placement.</returns>
    public static UiContent Manual(UiRoot root, Func<LogicalBounds, IReadOnlyList<ControlPlacement>> arrange)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(arrange);
        return new UiContent(root, arrange);
    }
}

/// <summary>Chooses when a UI context's native loop ends after its windows close.</summary>
public enum UiExitMode
{
    /// <summary>Exit automatically when the last open window closes.</summary>
    LastWindowClosed,
    /// <summary>Keep the context running until <see cref="UiContext.RequestExit"/> is called.</summary>
    Explicit
}
/// <summary>Selects how a context chooses its effective theme sheets.</summary>
public enum UiThemeMode
{
    /// <summary>Use the current system appearance and the configured light/dark sheets.</summary>
    FollowSystem,
    /// <summary>Use a fixed ordered sheet collection independent of later system changes.</summary>
    Fixed
}

/// <summary>Initial appearance settings for a UI context.</summary>
public sealed record UiThemeOptions
{
    private StyleSheet? _darkTheme;
    private bool _hasDarkThemeOverride;
    /// <summary>Gets or sets whether the context chooses its inherited theme from system appearance. Defaults to <see cref="UiThemeMode.FollowSystem"/>.</summary>
    public UiThemeMode Mode { get; init; } = UiThemeMode.FollowSystem;
    /// <summary>Gets or sets the sheet used for light system appearance. Defaults to <see cref="SuppliedThemes.GubbLight"/>.</summary>
    public StyleSheet LightTheme { get; init; } = SuppliedThemes.GubbLight;
    /// <summary>Gets or sets the sheet used for dark system appearance. Defaults to <see cref="SuppliedThemes.GubbDark"/>.</summary>
    public StyleSheet DarkTheme
    {
        get => _hasDarkThemeOverride ? _darkTheme! : SuppliedThemes.GubbDark;
        init
        {
            if (value is not null && SuppliedThemes.TryGetIdentity(value, out SuppliedThemeKind kind) &&
                kind == SuppliedThemeKind.GubbDark)
            {
                _darkTheme = null;
                _hasDarkThemeOverride = false;
                return;
            }
            _darkTheme = value;
            _hasDarkThemeOverride = true;
        }
    }
    internal bool HasDarkThemeOverride => _hasDarkThemeOverride;
    internal StyleSheet? DarkThemeOverride => _hasDarkThemeOverride ? _darkTheme : null;
    /// <summary>Fixed collection used only with <see cref="UiThemeMode.Fixed"/>. Null means Gubb Light at fixed startup; an empty list is valid.</summary>
    public IReadOnlyList<StyleSheet>? FixedStyleSheets { get; init; }
}

/// <summary>Options used when an application creates its UI context.</summary>
/// <param name="ExitMode">Whether closing the final window ends the native loop. Defaults to <see cref="UiExitMode.LastWindowClosed"/>.</param>
public sealed record UiContextOptions(UiExitMode ExitMode = UiExitMode.LastWindowClosed)
{
    /// <summary>Wayland application identifier; null selects <c>org.gubb</c>. Ignored by other hosts.</summary>
    public string? WaylandAppId { get; init; }
    /// <summary>Maximum UTF-8 bytes accepted for a Wayland clipboard transfer. Must be positive; default is 16 MiB. Ignored by other hosts.</summary>
    public long WaylandClipboardMaximumBytes { get; init; } = 16L * 1024 * 1024;
    /// <summary>Maximum elapsed time for one Wayland clipboard read. Must be positive; default is 30 seconds. Ignored by other hosts.</summary>
    public TimeSpan WaylandClipboardReadTimeout { get; init; } = TimeSpan.FromSeconds(30);
    /// <summary>Gets the system or fixed theme sheets used by this context.</summary>
    public UiThemeOptions Theme { get; init; } = new();
}
internal enum UiSystemAppearance { Light, Dark, NoPreference, Unavailable }
/// <summary>Initial title, logical client size, frame and optional owner for a window.</summary>
/// <param name="Title">The initial window title.</param>
/// <param name="Width">Initial client width in logical units.</param>
/// <param name="Height">Initial client height in logical units.</param>
/// <param name="Owner">Optional same-context owner window.</param>
/// <param name="Frame">Requested frame mode; defaults to Gubb-drawn and the host may resolve it to a supported mode.</param>
public sealed record UiWindowOptions(string Title, double Width, double Height, UiWindow? Owner = null,
    UiFrameMode Frame = UiFrameMode.GubbDrawn)
{
    internal UiFrameCaptionPolicy CaptionPolicy { get; init; } = UiFrameCaptionPolicy.Standard;
    /// <summary>Optional image shown before the title in an ordinary Gubb-drawn caption.</summary>
    public RasterImage? Icon { get; init; }
    internal DecodedRasterImage? DecodedIcon => Icon?.Decoded;
    /// <summary>Uses a moving resize outline instead of resizing the window live when eligible on Win32. Defaults to false.</summary>
    public bool UseOutlineResize { get; init; }
    /// <summary>Creates a compact owned utility window with tool-window shell treatment. Defaults to false.</summary>
    /// <remarks>A tool window requires a live same-context owner and a Gubb-drawn frame.</remarks>
    public bool ToolWindow { get; init; }
    /// <summary>Gets or sets whether the Gubb diagnostic overlay is shown in the window. Defaults to false.</summary>
    public bool ShowDiagnostics { get; init; }
    /// <summary>Gets or sets whether the timing footer and window timing snapshots are enabled. Defaults to false.</summary>
    /// <remarks>Renderer capture is started separately by <see cref="UiWindow.BeginFrameCapture"/>.</remarks>
    public bool ShowTimingDiagnostics { get; init; }
    /// <summary>Gets or sets the minimum client width in logical units. Null leaves the host minimum unchanged.</summary>
    public double? MinimumContentWidth { get; init; }
    /// <summary>Gets or sets the minimum client height in logical units. Null leaves the host minimum unchanged.</summary>
    public double? MinimumContentHeight { get; init; }

    internal static void ValidateMinimumContentSize(UiWindowOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ValidateMinimum(options.MinimumContentWidth, nameof(MinimumContentWidth));
        ValidateMinimum(options.MinimumContentHeight, nameof(MinimumContentHeight));

        static void ValidateMinimum(double? value, string name)
        {
            if (value is not double minimum) return;
            if (!double.IsFinite(minimum) || minimum <= 0 || Math.Ceiling(minimum) > int.MaxValue)
                throw new ArgumentOutOfRangeException(name, "Minimum content dimensions must be finite, positive, and have a ceiling no greater than Int32.MaxValue logical units.");
        }
    }
}
/// <summary>Current lifetime state of a <see cref="UiWindow"/>.</summary>
public enum UiWindowState
{
    /// <summary>The window accepts ordinary operations.</summary>
    Open,
    /// <summary>A close has been approved and resource retirement is in progress.</summary>
    Closing,
    /// <summary>The window has finished its close lifecycle.</summary>
    Closed
}

/// <summary>Queues work for a window's owner-thread event loop.</summary>
public sealed class UiPostHandle
{
    private readonly WindowPostQueue _queue;
    internal UiPostHandle(WindowPostQueue queue) => _queue = queue;
    /// <summary>Queues an action for the window owner thread.</summary>
    /// <param name="action">The action to run in a later event-loop turn.</param>
    /// <returns><see langword="true"/> when the queue accepts the action.</returns>
    public bool TryPost(Action action) => _queue.TryPost(action);
    internal void Stop() => _queue.Stop();
}

/// <summary>Owns the application event loop, open windows and context-wide theme policy.</summary>
/// <remarks>Applications obtain contexts from their selected host. Window operations and disposal are performed on the owner thread; <see cref="RequestExit"/> may be requested from another thread.</remarks>
public sealed class UiContext : IDisposable
{
    private readonly int _ownerThread = Environment.CurrentManagedThreadId;
    private readonly IUiNativeContext _native;
    private readonly UiRendering _rendering;
    private readonly List<UiWindow> _windows = [];
    private string? _lastFilePickerFolder;
    private long _lastFilePickerFolderRevision;
    private bool _disposed, _running, _exitRequested, _disposePending, _checkingExit, _exitCommitting;
    private bool _disposeCoreInProgress, _nativeCleanupRetryInProgress;
    private bool _opening;
    private bool _checkingCloseGroup;
    private int _exitRequestPending;
    private int _automaticExitPending;
    private readonly object _exitWakeGate = new();
    private bool _exitWakePending;
    private int _activeWindowOperations;
    private Exception? _failure;
    private bool _retained;
    private StyleSheet[]? _themeSet;
    private IReadOnlyList<StyleSheet>? _themeSetSnapshot;
    private UiThemeMode _themeMode;
    private StyleSheet _lightTheme = SuppliedThemes.GubbLight;
    private StyleSheet? _darkTheme;
    private StyleSheet[]? _fixedThemeSheets;
    private bool? _systemIsDark;
    private long _themePolicyVersion;
    private KeyChord? _themeSwapShortcut;
    private (int Number, UiKeyModifiers Modifiers)? _themeSwapKey;
    private bool _cyclingTheme;
    private static readonly object RetainedGate = new();
    private static readonly List<object> RetainedContexts = [];
    internal bool IsRetained => _retained;
    internal bool FormOpeningCancelled => _disposed || _disposePending || _exitCommitting;
    internal bool IsOpening => _opening;
    internal bool ContainsWindow(UiWindow window) => _windows.Contains(window);
    internal UiContext(IUiNativeContext native, UiRendering rendering, UiContextOptions options)
        : this(native, rendering, options, ValidateOptions(options))
    {
    }

    private UiContext(IUiNativeContext native, UiRendering rendering, UiContextOptions options,
        StyleSheet[]? fixedThemeSheets)
    {
        _native = native ?? throw new ArgumentNullException(nameof(native));
        _rendering = rendering ?? throw new ArgumentNullException(nameof(rendering));
        Options = options ?? throw new ArgumentNullException(nameof(options));
        UiThemeOptions theme = options.Theme;
        _themeMode = theme.Mode;
        _lightTheme = theme.LightTheme;
        _darkTheme = theme.DarkThemeOverride;
        RefreshSystemAppearance(advancePolicy: false);
        if (fixedThemeSheets is not null)
            _fixedThemeSheets = fixedThemeSheets;
        if (_themeMode == UiThemeMode.Fixed && _fixedThemeSheets is null)
            _fixedThemeSheets = [SuppliedThemes.GubbLight];
    }

    internal static UiContext CreateWithNative(Func<IUiNativeContext> createNative, UiRendering rendering,
        UiContextOptions options, StyleSheet[]? fixedThemeSheets)
    {
        IUiNativeContext native = createNative();
        try
        {
            return new UiContext(native, rendering, options, fixedThemeSheets);
        }
        catch (Exception primary)
        {
            try { native.Dispose(); }
            catch (Exception cleanup)
            {
                if (native.HasPendingCleanup)
                {
                    lock (RetainedGate) RetainedContexts.Add(native);
                    try { native.RetainUntilProcessExit(); }
                    catch (Exception retain) { cleanup = new AggregateException(cleanup, retain); }
                }
                throw new AggregateException("UI context setup and native cleanup both failed.", primary, cleanup);
            }
            throw;
        }
    }
    internal UiContextOptions Options { get; }
    internal (string? Folder, long Revision) CaptureLastFilePickerFolder()
    {
        Verify();
        return (_lastFilePickerFolder, _lastFilePickerFolderRevision);
    }

    internal void ClearLastFilePickerFolder(string expectedFolder, long expectedRevision)
    {
        Verify();
        if (_lastFilePickerFolderRevision != expectedRevision ||
            !string.Equals(_lastFilePickerFolder, expectedFolder, StringComparison.Ordinal)) return;
        _lastFilePickerFolder = null;
        unchecked { _lastFilePickerFolderRevision++; }
    }

    internal void RememberLastFilePickerFolder(string folder)
    {
        Verify();
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        _lastFilePickerFolder = folder;
        unchecked { _lastFilePickerFolderRevision++; }
    }
    /// <summary>Gets the current context appearance mode.</summary>
    public UiThemeMode ThemeMode { get { Verify(); return _themeMode; } }

    /// <summary>Uses the current system appearance and updates windows that inherit their theme.</summary>
    public void FollowSystemTheme()
    {
        Verify();
        RefreshSystemAppearance();
        if (_themeMode == UiThemeMode.FollowSystem)
        {
            AdvanceThemePolicy();
            ApplyThemeToOpenWindows(inheritedOnly: true);
            return;
        }
        _themeMode = UiThemeMode.FollowSystem;
        _fixedThemeSheets = null;
        AdvanceThemePolicy();
        ApplyThemeToOpenWindows(inheritedOnly: true);
    }

    /// <summary>Fixes every open window to the supplied collection, including when the collection is empty.</summary>
    public void SetFixedThemeStyleSheets(IEnumerable<StyleSheet> styleSheets)
    {
        Verify();
        _fixedThemeSheets = UiRoot.ValidateThemeStyleSheets(styleSheets);
        _themeMode = UiThemeMode.Fixed;
        AdvanceThemePolicy();
        ApplyThemeToOpenWindows(inheritedOnly: false);
    }

    /// <summary>Freezes the current system-selected theme as the context's fixed theme.</summary>
    public void FreezeSystemTheme()
    {
        Verify();
        if (_themeMode == UiThemeMode.Fixed) return;
        _fixedThemeSheets = CurrentSystemTheme().ToArray();
        _themeMode = UiThemeMode.Fixed;
        AdvanceThemePolicy();
        ApplyThemeToOpenWindows(inheritedOnly: true);
    }

    /// <summary>Replaces the light and dark sheets used while following system appearance.</summary>
    public void SetSystemThemePair(StyleSheet lightTheme, StyleSheet darkTheme)
    {
        Verify();
        ArgumentNullException.ThrowIfNull(lightTheme);
        ArgumentNullException.ThrowIfNull(darkTheme);
        StyleSheet[] pair = UiRoot.ValidateThemeStyleSheets([lightTheme, darkTheme]);
        bool pairChanged = !ReferenceEquals(_lightTheme, pair[0]) || !ReferenceEquals(_darkTheme, pair[1]);
        _lightTheme = pair[0];
        _darkTheme = pair[1];
        if (_themeMode == UiThemeMode.FollowSystem)
        {
            bool appearanceChanged = RefreshSystemAppearance();
            if (pairChanged || appearanceChanged)
            {
                AdvanceThemePolicy();
                ApplyThemeToOpenWindows(inheritedOnly: true);
            }
        }
    }

    /// <summary>Returns a window's root to the context's inherited theme.</summary>
    public void InheritContextTheme(UiWindow window)
    {
        Verify();
        ArgumentNullException.ThrowIfNull(window);
        if (!ReferenceEquals(window.Context, this)) throw new ArgumentException("The window must belong to this context.", nameof(window));
        if (window.State != UiWindowState.Open) throw new InvalidOperationException("The window must be open.");
        if (window.IsOwnerModalChild && window.Owner is { } owner)
        {
            window.Content.Root.SetOwnerInheritedThemeStyleSheets(owner.Content.Root.ThemeStyleSheets);
            window.UpdateThemeAppearance();
        }
        else
        {
            window.Content.Root.SetInheritedThemeStyleSheets(EffectiveThemeSheets());
            WindowThemeAssignmentChanged(window);
        }
    }

    internal void WindowThemeAssignmentChanged(UiWindow owner)
    {
        owner.UpdateStatusBarTheme();
        owner.UpdateOwnerModalThemeSheets();
        owner.UpdateThemeAppearance();
    }

    private IEnumerable<StyleSheet> CurrentSystemTheme() => _systemIsDark == true ? [_darkTheme ?? SuppliedThemes.GubbDark] : [_lightTheme];
    private StyleSheet[] EffectiveThemeSheets() => _themeMode == UiThemeMode.Fixed
        ? _fixedThemeSheets ?? [] : CurrentSystemTheme().ToArray();

    private bool ApplyThemeToOpenWindows(bool inheritedOnly)
    {
        long policyVersion = _themePolicyVersion;
        StyleSheet[] sheets = EffectiveThemeSheets();
        UiWindow[] snapshot = _windows.ToArray();
        bool processedWindow = false;
        Exception? failure = null;
        foreach (UiWindow window in snapshot)
        {
            if (_retained || _disposed || _disposePending || _exitCommitting || _exitRequested || policyVersion != _themePolicyVersion)
                break;
            if (window.State != UiWindowState.Open || !_windows.Contains(window)) continue;
            try
            {
                using var operation = window.EnterNativeOperation();
                if (_retained || _disposed || _disposePending || _exitCommitting || _exitRequested ||
                    policyVersion != _themePolicyVersion || window.State != UiWindowState.Open || !_windows.Contains(window))
                    continue;
                UiRoot root = window.Content.Root;
                if (inheritedOnly && root.ThemeStyleSheetsPinned) continue;
                UiWindow? themeOwner = window.IsOwnerModalChild ? window.Owner : null;
                bool inheritsOwnerTheme = themeOwner is not null && root.ThemeStyleSheetsInheritOwner;
                IReadOnlyList<StyleSheet> target = inheritsOwnerTheme ? themeOwner!.Content.Root.ThemeStyleSheets : sheets;
                bool themeChanged = !ReferenceSequenceEqual(root.ThemeStyleSheets, target);
                bool unpinMatchingTheme = !inheritedOnly && root.ThemeStyleSheetsPinned && !themeChanged;
                if (!themeChanged && !unpinMatchingTheme)
                {
                    processedWindow = true;
                    continue;
                }
                long rootWriteVersion = root.ThemeStyleSheetWriteVersion;
                try
                {
                    if (inheritsOwnerTheme) root.SetOwnerInheritedThemeStyleSheets(target);
                    else root.SetInheritedThemeStyleSheets(target);
                }
                catch (Exception error) { failure = Combine(failure, error); }
                bool assignmentPublished = root.ThemeStyleSheetWriteVersion == unchecked(rootWriteVersion + 1) &&
                    !root.ThemeStyleSheetsPinned && root.ThemeStyleSheetsInheritOwner == inheritsOwnerTheme &&
                    ReferenceSequenceEqual(root.ThemeStyleSheets, target);
                if (assignmentPublished) processedWindow = true;
                if (policyVersion != _themePolicyVersion) break;
                if (!assignmentPublished || unpinMatchingTheme) continue;

                bool windowAndTargetStillCurrent = !_retained && !_disposed && !_disposePending && !_exitCommitting && !_exitRequested &&
                    window.State == UiWindowState.Open && _windows.Contains(window) && ReferenceEquals(window.Context, this) &&
                    ReferenceEquals(window.Content.Root, root) && root.ThemeStyleSheetWriteVersion == unchecked(rootWriteVersion + 1) &&
                    !root.ThemeStyleSheetsPinned && root.ThemeStyleSheetsInheritOwner == inheritsOwnerTheme &&
                    (inheritsOwnerTheme
                        ? themeOwner is { State: UiWindowState.Open } && _windows.Contains(themeOwner) &&
                            window.IsOwnerModalChild && ReferenceEquals(window.Owner, themeOwner) &&
                            ReferenceSequenceEqual(root.ThemeStyleSheets, themeOwner.Content.Root.ThemeStyleSheets)
                        : ReferenceSequenceEqual(root.ThemeStyleSheets, sheets));
                if (windowAndTargetStillCurrent)
                {
                    try { window.UpdateThemeAppearance(); }
                    catch (Exception error) { failure = Combine(failure, error); }
                }
            }
            catch (Exception error) { failure = Combine(failure, error); }
            if (policyVersion != _themePolicyVersion) break;
        }
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        return processedWindow;
    }

    private static bool ReferenceSequenceEqual(IReadOnlyList<StyleSheet> left, IReadOnlyList<StyleSheet> right) =>
        left.Count == right.Count && left.Zip(right).All(pair => ReferenceEquals(pair.First, pair.Second));

    private static readonly (SuppliedThemeKind Kind, Func<StyleSheet> Get)[] DefaultThemeChoices =
    [
        (SuppliedThemeKind.GubbLight, static () => SuppliedThemes.GubbLight),
        (SuppliedThemeKind.GubbDark, static () => SuppliedThemes.GubbDark),
        (SuppliedThemeKind.WindowsXpBlue, static () => SuppliedThemes.WindowsXpBlue),
        (SuppliedThemeKind.Windows7, static () => SuppliedThemes.Windows7)
    ];

    private StyleSheet[] GetThemeSet() => _themeSet ??= DefaultThemeChoices.Select(choice => choice.Get()).ToArray();

    private IReadOnlyList<StyleSheet> GetThemeSetSnapshot() =>
        _themeSetSnapshot ??= Array.AsReadOnly(GetThemeSet());

    internal void ProcessSystemAppearanceChange()
    {
        if (_retained || _disposed || _disposePending || _exitCommitting || _exitRequested) return;
        if (!_native.TryGetSystemAppearanceChange(out UiSystemAppearance appearance)) return;
        if (!StoreSystemAppearance(appearance)) return;
        if (_themeMode == UiThemeMode.FollowSystem) ApplyThemeToOpenWindows(inheritedOnly: true);
    }
    internal void ProcessSystemTextSettingsChange()
    {
        if (_retained || _disposed || _disposePending || _exitCommitting || _exitRequested ||
            !_native.TryGetSystemTextSettingsChange()) return;
        foreach (UiWindow window in _windows.ToArray())
            if (window.State == UiWindowState.Open && _windows.Contains(window) && ReferenceEquals(window.Context, this))
                window.ProcessSystemTextSettingsChange();
    }
    private bool RefreshSystemAppearance(bool advancePolicy = true)
    {
        UiSystemAppearance appearance = _native.ReadSystemAppearance();
        return StoreSystemAppearance(appearance, advancePolicy);
    }
    private bool StoreSystemAppearance(UiSystemAppearance appearance, bool advancePolicy = true)
    {
        if (appearance == UiSystemAppearance.Unavailable) return false;
        bool isDark = appearance == UiSystemAppearance.Dark;
        if (_systemIsDark == isDark) return false;
        _systemIsDark = isDark;
        if (advancePolicy) AdvanceThemePolicy();
        return true;
    }
    private void AdvanceThemePolicy() => _themePolicyVersion = unchecked(_themePolicyVersion + 1);
    /// <summary>Gets or replaces the ordered theme choices used by <see cref="CycleTheme(UiWindow)"/>.</summary>
    /// <remarks>The returned list is a snapshot. Replacing the list does not change the current appearance.</remarks>
    public IReadOnlyList<StyleSheet> ThemeSet
    {
        get { Verify(); return GetThemeSetSnapshot(); }
        set
        {
            Verify();
            StyleSheet[] snapshot = UiRoot.ValidateThemeStyleSheets(value);
            var seen = new HashSet<StyleSheet>(ReferenceEqualityComparer.Instance);
            if (snapshot.Any(sheet => !seen.Add(sheet)))
                throw new ArgumentException("A theme set cannot contain the same style sheet more than once.", nameof(value));
            _themeSet = snapshot;
            _themeSetSnapshot = Array.AsReadOnly(snapshot);
        }
    }
    /// <summary>Gets or sets the optional context-wide shortcut that advances the theme set.</summary>
    /// <remarks>The chord is reserved across this context's windows and cannot also be registered locally.</remarks>
    public KeyChord? ThemeSwapShortcut
    {
        get { Verify(); return _themeSwapShortcut; }
        set
        {
            Verify();
            if (_themeSwapShortcut == value) return;
            (int Number, UiKeyModifiers Modifiers)? key = value is { } chord
                ? KeyChordValidation.Validate(chord) : null;
            if (key is { } reserved && _windows.Any(window => window.HasFunctionKey(reserved.Number, reserved.Modifiers)))
                throw new InvalidOperationException("The context theme shortcut conflicts with a window shortcut in this context.");
            _themeSwapShortcut = value;
            _themeSwapKey = key;
        }
    }
    internal bool IsThemeSwapShortcut(int number, UiKeyModifiers modifiers) =>
        _themeSwapKey is { } key && key.Number == number && key.Modifiers == modifiers;
    /// <summary>Advances the context theme set using the invoking window's current theme as the starting point.</summary>
    /// <returns><see langword="true"/> when the selected theme was applied; otherwise <see langword="false"/>.</returns>
    public bool CycleTheme(UiWindow invokingWindow)
    {
        Verify();
        ArgumentNullException.ThrowIfNull(invokingWindow);
        if (_cyclingTheme) return false;
        if (_disposePending || _exitCommitting) return false;
        if (!ReferenceEquals(invokingWindow.Context, this))
            throw new ArgumentException("The invoking window must belong to this context.", nameof(invokingWindow));
        if (invokingWindow.State != UiWindowState.Open || _themeSet is { Length: 0 }) return false;

        IReadOnlyList<StyleSheet> current = invokingWindow.Content.Root.ThemeStyleSheets;
        StyleSheet selected;
        if (_themeSet is null)
        {
            SuppliedThemeKind currentKind = current.Count == 1 ? SuppliedThemes.ResolveIdentity(current) : SuppliedThemeKind.None;
            int currentIndex = Array.FindIndex(DefaultThemeChoices, choice => choice.Kind == currentKind);
            selected = DefaultThemeChoices[currentIndex < 0 ? 0 : (currentIndex + 1) % DefaultThemeChoices.Length].Get();
        }
        else
        {
            StyleSheet[] themeSet = _themeSet;
            if (themeSet.Length == 1)
            {
                selected = themeSet[0];
                if (current.Count == 1 && ReferenceEquals(current[0], selected)) return false;
            }
            else
            {
                int currentIndex = current.Count == 1
                    ? Array.FindIndex(themeSet, sheet => ReferenceEquals(sheet, current[0]))
                    : -1;
                selected = themeSet[currentIndex < 0 ? 0 : (currentIndex + 1) % themeSet.Length];
            }
        }

        if (_disposePending || _exitCommitting) return false;
        UiThemeMode previousMode = _themeMode;
        StyleSheet[] candidateThemeSheets = UiRoot.ValidateThemeStyleSheets([selected]);
        StyleSheet[]? previousFixedSheets = _fixedThemeSheets;
        _themeMode = UiThemeMode.Fixed;
        _fixedThemeSheets = candidateThemeSheets;
        AdvanceThemePolicy();
        long policyVersion = _themePolicyVersion;
        _cyclingTheme = true;
        bool applied = false;
        bool propagationCompleted = false;
        try
        {
            applied = ApplyThemeToOpenWindows(inheritedOnly: false);
            propagationCompleted = true;
        }
        finally
        {
            _cyclingTheme = false;
            if (propagationCompleted && !applied && policyVersion == _themePolicyVersion)
            {
                _themeMode = previousMode;
                _fixedThemeSheets = previousFixedSheets;
                AdvanceThemePolicy();
            }
        }
        return applied;
    }
    internal static StyleSheet[]? ValidateOptions(UiContextOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!Enum.IsDefined(options.ExitMode)) throw new ArgumentOutOfRangeException(nameof(options), "Unknown context exit mode.");
        ArgumentNullException.ThrowIfNull(options.Theme);
        if (!Enum.IsDefined(options.Theme.Mode)) throw new ArgumentOutOfRangeException(nameof(options), "Unknown theme mode.");
        ArgumentNullException.ThrowIfNull(options.Theme.LightTheme);
        if (options.Theme.HasDarkThemeOverride)
            ArgumentNullException.ThrowIfNull(options.Theme.DarkThemeOverride, "options.Theme.DarkTheme");
        StyleSheet[] systemThemes = options.Theme.HasDarkThemeOverride
            ? [options.Theme.LightTheme, options.Theme.DarkThemeOverride!]
            : [options.Theme.LightTheme];
        _ = UiRoot.ValidateThemeStyleSheets(systemThemes);
        StyleSheet[]? fixedThemeSheets = null;
        if (options.Theme.FixedStyleSheets is { } sheets)
        {
            fixedThemeSheets = UiRoot.ValidateThemeStyleSheets(sheets);
            if (options.Theme.Mode != UiThemeMode.Fixed)
                throw new ArgumentException("Fixed style sheets can only be set when the initial theme mode is Fixed.", nameof(options));
        }
        return fixedThemeSheets;
    }
    /// <summary>Opens a window for a UI root and its layout policy.</summary>
    /// <param name="content">The root and automatic or manual layout policy.</param>
    /// <param name="options">The title, initial client size, frame and optional owner.</param>
    /// <returns>The opened window.</returns>
    /// <remarks>The root must be fresh and unattached. The window attaches and later detaches the root but does not dispose it.</remarks>
    public UiWindow OpenWindow(UiContent content, UiWindowOptions options)
        => OpenWindowCore(content, options, null, null, null, false, out _)!;
    internal UiWindow OpenWindowObserved(UiContent content, UiWindowOptions options, Action<UiNativeGeometryObservation> observer)
    {
        ArgumentNullException.ThrowIfNull(observer);
        return OpenWindowCore(content, options, observer, null, null, false, out _)!;
    }
    internal void ValidateFormOpen(UiWindow initiator, UiWindowOptions options)
    {
        Verify();
        ArgumentNullException.ThrowIfNull(initiator);
        ArgumentNullException.ThrowIfNull(options);
        if (_opening) throw new InvalidOperationException("Opening a window cannot be reentered.");
        if (_disposed || _disposePending || _exitCommitting) throw new ObjectDisposedException(nameof(UiContext));
        initiator.ValidateForFormOpen(this);
        ValidateWindowOptions(options);
    }
    internal (UiWindow? Window, Exception? Failure) OpenWindowForFormRaw(
        UiContent content, UiWindowOptions options, UiForm form, Action<UiWindow> onInitialised)
    {
        ArgumentNullException.ThrowIfNull(form);
        ArgumentNullException.ThrowIfNull(onInitialised);
        UiWindow? window = OpenWindowCore(content, options, null, onInitialised, form, true, out Exception? failure);
        return (window, failure);
    }
    internal UiWindow OpenWindowForForm(UiContent content, UiWindowOptions options, UiForm form, Action<UiWindow> onInitialised)
    {
        ArgumentNullException.ThrowIfNull(form);
        ArgumentNullException.ThrowIfNull(onInitialised);
        return OpenWindowCore(content, options, null, onInitialised, form, false, out _)!;
    }
    internal UiWindow OpenWindowForOwnerModal(UiContent content, UiWindowOptions options, Action<UiWindow> onInitialised)
    {
        ArgumentNullException.ThrowIfNull(onInitialised);
        return OpenWindowCore(content, options, null, onInitialised, null, false, out _)!;
    }
    internal UiWindow OpenWindowForOwnerModalForm(UiContent content, UiWindowOptions options, UiForm form,
        OwnerModalFormSession session, Action<UiWindow> onInitialised)
    {
        ArgumentNullException.ThrowIfNull(form);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(onInitialised);
        return OpenWindowCore(content, options, null, onInitialised, form, false, out _, session)!;
    }
    private UiWindow? OpenWindowCore(UiContent content, UiWindowOptions options,
        Action<UiNativeGeometryObservation>? observer, Action<UiWindow>? onInitialised, UiForm? form, bool rawFormFailure,
        out Exception? formFailure, OwnerModalFormSession? ownerModalFormSession = null)
    {
        formFailure = null;
        bool openReturned = false;
        Verify(); ArgumentNullException.ThrowIfNull(content); ArgumentNullException.ThrowIfNull(options);
        if (_opening) throw new InvalidOperationException("Opening a window cannot be reentered.");
        if (_disposed || _disposePending || _exitCommitting) throw new ObjectDisposedException(nameof(UiContext));
        ValidateWindowOptions(options);
        if (options.ToolWindow)
            options = options with { CaptionPolicy = UiFrameCaptionPolicy.CloseOnly };
        options = ApplyInitialMinimum(options);
        if (content.Root.IsDisposed) throw new ObjectDisposedException(nameof(content));
        if (content.Root.OwnerThreadId.HasValue) throw new InvalidOperationException("The UI root is already attached to another host.");
        if (PreviewRootRegistry.TryGet(content.Root, out _)) throw new InvalidOperationException("The UI root is already registered with another host or preview.");
        bool noLiveWindowBeforeOpen = _windows.Count == 0;
        StyleSheet[] originalThemeSheets = content.Root.ThemeStyleSheets.ToArray();
        bool originalThemePinned = content.Root.ThemeStyleSheetsPinned;
        bool originalInheritOwner = content.Root.ThemeStyleSheetsInheritOwner;
        long originalThemeWriteVersion = content.Root.ThemeStyleSheetWriteVersion;
        bool assignedContextTheme = false;
        long assignedContextThemeVersion = originalThemeWriteVersion;
        IUiContentBinding binding = _rendering.Factory.PrepareContent(content.Root);
        var window = new UiWindow(this, _rendering, content, options, binding);
        try { PreviewRootRegistry.Register(content.Root, _rendering, isHost: true, nativeKind: null, binding, window); }
        catch { binding.ReleaseReservation(); throw; }
        window.MarkRootRegistered();
        content.Root.ThemeStyleSheetsAssigned = () => WindowThemeAssignmentChanged(window);
        try
        {
            if (form is not null) window.RegisterFormRetirement(form);
            if (ownerModalFormSession is not null) window.SetOwnerModalFormSession(ownerModalFormSession);
            _windows.Add(window);
            options.Owner?.AddOwnedWindow(window);
            _opening = true;
            if (_themeMode == UiThemeMode.FollowSystem && noLiveWindowBeforeOpen) RefreshSystemAppearance();
            if (!content.Root.ThemeStyleSheetsPinned)
            {
                if (options.Owner is { } owner && content.Root.ThemeStyleSheetsInheritOwner)
                    assignedContextThemeVersion = content.Root.SetOwnerInheritedThemeStyleSheets(owner.Content.Root.ThemeStyleSheets);
                else
                    assignedContextThemeVersion = content.Root.SetInheritedThemeStyleSheets(EffectiveThemeSheets());
                assignedContextTheme = true;
            }
            window.UpdateThemeAppearance();
            _native.Open(new UiWindowNativeClient(window, observer, onInitialised));
            if (ownerModalFormSession?.WasRetired == true)
            {
                if (ownerModalFormSession.RetiredSuccessfully && window.State == UiWindowState.Closed)
                {
                    openReturned = true;
                    return window;
                }
                ThrowIfCallbackFailed();
            }
            if (window.ClosedCleanlyDuringOpening)
            {
                openReturned = true;
                return window;
            }
            if (window.IsOpeningNonModalForm)
                ThrowIfCallbackFailed();
            if (_disposePending || window.State != UiWindowState.Open || !_windows.Contains(window))
                throw new InvalidOperationException("The context changed while the window was opening.");
            openReturned = true;
            return window;
        }
        catch (Exception primary)
        {
            bool primaryAlreadyCaptured = ReferenceEquals(primary, _failure);
            if (primary is IUiRetainedFailure retainedFailure)
                RetainUntilProcessExit(window, retainedFailure.Failure);
            Exception? cleanupFailure = null;
            try { window.AbortOpen(); }
            catch (Exception cleanup) { cleanupFailure = cleanup; }
            if (!IsRetained && window.AbortOpenCleanupComplete && assignedContextTheme &&
                !content.Root.IsDisposed && content.Root.OwnerThreadId is null)
            {
                try
                {
                    if (content.Root.ThemeStyleSheetWriteVersion == assignedContextThemeVersion &&
                        assignedContextThemeVersion != originalThemeWriteVersion)
                        content.Root.RestoreThemeStyleSheetsFromHost(originalThemeSheets, originalThemePinned, originalInheritOwner);
                }
                catch (Exception cleanup) { cleanupFailure = cleanupFailure is null ? cleanup : Combine(cleanupFailure, cleanup); }
            }
            if (!IsRetained && window.AbortOpenCleanupComplete)
            {
                _windows.Remove(window);
                content.Root.ThemeStyleSheetsAssigned = null;
                options.Owner?.RemoveOwnedWindow(window);
            }
            if (rawFormFailure)
            {
                Exception? openFailure = primaryAlreadyCaptured ? null : primary;
                if (ReferenceEquals(cleanupFailure, _failure)) cleanupFailure = null;
                formFailure = Combine(openFailure, cleanupFailure);
                return null;
            }
            if (cleanupFailure is not null)
                throw new AggregateException("Window opening and cleanup both failed.", primary, cleanupFailure);
            throw;
        }
        finally
        {
            _opening = false;
            window.EndFormOpening();
            ownerModalFormSession?.OpeningCompleted(openReturned);
            CompleteDeferredDispose();
        }
    }
    private void ValidateWindowOptions(UiWindowOptions options)
    {
        UiWindowOptions.ValidateMinimumContentSize(options);
        ArgumentNullException.ThrowIfNull(options.Title);
        if (!double.IsFinite(options.Width) || options.Width <= 0 || !double.IsFinite(options.Height) || options.Height <= 0)
            throw new ArgumentOutOfRangeException(nameof(options), "Initial dimensions must be finite and positive.");
        if (!Enum.IsDefined(options.Frame)) throw new ArgumentOutOfRangeException(nameof(options), "Unknown window frame mode.");
        options.Owner?.ValidateOwner(this);
        if (options.ToolWindow)
        {
            if (options.Owner is null)
                throw new ArgumentException("A tool window requires a live owner in the same UI context.", nameof(options));
            if (options.Frame != UiFrameMode.GubbDrawn)
                throw new ArgumentException("A tool window requires the Gubb-drawn frame.", nameof(options));
            _rendering.Factory.ValidateOrdinaryFrame(options.Owner.NativeTargetKind, options.Frame);
        }
    }

    private static UiWindowOptions ApplyInitialMinimum(UiWindowOptions options)
    {
        double width = options.MinimumContentWidth is double minimumWidth
            ? Math.Max(options.Width, minimumWidth) : options.Width;
        double height = options.MinimumContentHeight is double minimumHeight
            ? Math.Max(options.Height, minimumHeight) : options.Height;
        return width == options.Width && height == options.Height
            ? options
            : options with { Width = width, Height = height };
    }
    /// <summary>Runs the native event loop until its configured exit condition is reached.</summary>
    /// <remarks>This call blocks the owner thread. It cannot be re-entered or called during window opening or a window operation.</remarks>
    public void Run()
    {
        Verify();
        ThrowIfCallbackFailed();
        Exception? failure = RunForForm();
        failure = Combine(failure, _failure);
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    internal Exception? RunForForm()
    {
        Verify();
        if (_failure is not null) return null;
        if (_running || _opening || _activeWindowOperations != 0 || _checkingExit)
            throw new InvalidOperationException("The context loop cannot run reentrantly or from a window operation.");
        if (_disposePending) throw new ObjectDisposedException(nameof(UiContext));
        if (_exitCommitting || _exitRequested) throw new InvalidOperationException("A context whose exit has committed cannot run again.");
        _running = true;
        Exception? primary = null;
        bool nativeLoopFailed = false;
        try { _native.Run(new UiContextNativeLoopClient(this)); }
        catch (Exception error)
        {
            nativeLoopFailed = true;
            // A callback failure rethrown by the native loop is already owned by _failure.
            if (!ReferenceEquals(error, _failure)) primary = error;
        }
        finally
        {
            _running = false;
            if (_disposePending)
            {
                primary = Combine(primary, DisposeCoreRaw());
            }
            else if (!nativeLoopFailed && (_exitRequested || Options.ExitMode == UiExitMode.LastWindowClosed && _windows.Count == 0))
            {
                lock (_exitWakeGate) { _exitRequested = true; _exitCommitting = true; }
            }
        }
        return primary;
    }
    /// <summary>Queues a request for the context event loop to exit.</summary>
    /// <remarks>The request can be made from another thread. A context whose exit has committed cannot be run again.</remarks>
    public void RequestExit()
    {
        QueueExitRequest(explicitRequest: true);
    }
    private void QueueExitRequest(bool explicitRequest)
    {
        lock (_exitWakeGate)
        {
            if (_retained) throw new InvalidOperationException("The UI context was retained after Vulkan completion became unknown and cannot accept work.");
            if (_disposed) throw new ObjectDisposedException(nameof(UiContext));
            if (_exitCommitting) return;
            ref int pending = ref (explicitRequest ? ref _exitRequestPending : ref _automaticExitPending);
            if (pending != 0) return;
            pending = 1;
            if (_exitWakePending) return;
            if (_native.Wake()) { _exitWakePending = true; return; }
            pending = 0;
            throw new InvalidOperationException("The native context could not queue the exit request.");
        }
    }
    internal void WindowClosed(UiWindow window)
    {
        window.Content.Root.ThemeStyleSheetsAssigned = null;
        _windows.Remove(window);
        if (Options.ExitMode == UiExitMode.LastWindowClosed && _windows.Count == 0 && !_exitCommitting && !_disposed)
            try { QueueExitRequest(explicitRequest: false); } catch (Exception error) { CaptureFailure(error); }
    }
    internal void WindowRetired(UiWindow window, bool retirementSucceeded)
    {
        UiWindow? owner = window.Owner;
        if (owner is null) return;
        owner.RemoveOwnedWindow(window);
        owner.RecordTestingDialogRetirement(window);
        owner.OnOwnedWindowRetired(window, retirementSucceeded);
        owner.TryCleanupAfterChildrenRetire();
    }
    internal bool RequestCloseGroup(UiWindow root, OwnerModalFormSession? modalForm = null,
        object? closeAttempt = null, UiFormDialogOutcome closeOutcome = UiFormDialogOutcome.Cancelled)
    {
        if (_checkingCloseGroup || root.State != UiWindowState.Open) return false;
        if (modalForm is not null &&
            (closeAttempt is null || !modalForm.IsCurrentCloseAttempt(closeAttempt))) return false;
        List<UiWindow> group = SnapshotOpenOwnedGroup(root);
        _checkingCloseGroup = true;
        bool allApproved = true;
        try
        {
            foreach (UiWindow window in group)
            {
                bool approved = window.CheckCloseRequest();
                if (!MatchesOpenOwnedGroup(root, group)) return false;
                allApproved &= approved;
            }
        }
        finally { _checkingCloseGroup = false; }
        if (!allApproved) return false;
        if (modalForm is not null && !root.ApproveOwnerModalFormClose(modalForm, closeAttempt!, closeOutcome)) return false;
        CommitCloseGroup(group);
        return true;
    }
    internal void ForceCloseGroup(UiWindow root) => CommitCloseGroup(SnapshotOpenOwnedGroup(root));
    private static List<UiWindow> SnapshotOpenOwnedGroup(UiWindow root)
    {
        var result = new List<UiWindow>();
        void Visit(UiWindow current)
        {
            if (current.State == UiWindowState.Open) result.Add(current);
            foreach (UiWindow child in current.OwnedWindows) Visit(child);
        }
        Visit(root);
        return result;
    }
    private static bool MatchesOpenOwnedGroup(UiWindow root, IReadOnlyList<UiWindow> snapshot)
    {
        int index = 0;
        return Match(root) && index == snapshot.Count;

        bool Match(UiWindow current)
        {
            if (current.State == UiWindowState.Open)
            {
                if (index == snapshot.Count || !ReferenceEquals(current, snapshot[index])) return false;
                index++;
            }
            IReadOnlyList<UiWindow> children = current.OwnedWindows;
            for (int childIndex = 0; childIndex < children.Count; childIndex++)
                if (!Match(children[childIndex])) return false;
            return true;
        }
    }
    private static UiWindow[] ChildrenFirst(IEnumerable<UiWindow> windows)
    {
        UiWindow[] snapshot = windows.ToArray();
        var selected = new HashSet<UiWindow>(snapshot, ReferenceEqualityComparer.Instance);
        var result = new List<UiWindow>(snapshot.Length);
        var visited = new HashSet<UiWindow>(ReferenceEqualityComparer.Instance);
        void Visit(UiWindow current)
        {
            if (!visited.Add(current)) return;
            foreach (UiWindow child in current.OwnedWindows)
                if (selected.Contains(child)) Visit(child);
            result.Add(current);
        }
        foreach (UiWindow window in snapshot) Visit(window);
        return result.ToArray();
    }
    private static void CommitCloseGroup(IEnumerable<UiWindow> windows)
    {
        UiWindow[] snapshot = windows.ToArray();
        UiWindow[] childrenFirst = ChildrenFirst(snapshot);
        UiWindow[] newlyClosing = snapshot.Where(window => window.State == UiWindowState.Open).ToArray();
        foreach (UiWindow window in newlyClosing) window.PublishApprovedClose();
        foreach (UiWindow window in newlyClosing) window.CancelApprovedClose();
        foreach (UiWindow window in newlyClosing) window.NotifyNativeClosing();
        foreach (UiWindow window in childrenFirst) window.RaiseClosing();
        foreach (UiWindow window in childrenFirst) window.FinishApprovedClose();
    }
    internal bool ExitRequested => _exitRequested;
    internal bool ExitRequestPending => Volatile.Read(ref _exitRequestPending) != 0 || Volatile.Read(ref _automaticExitPending) != 0;
    internal bool ShouldExitNow => _exitRequested || (Options.ExitMode == UiExitMode.LastWindowClosed && _windows.Count == 0);
    internal IReadOnlyList<UiWindow> Windows => _windows;
    internal bool ProcessExitRequest()
    {
        Verify();
        _exitRequested = false;
        bool explicitRequest, automaticRequest;
        lock (_exitWakeGate)
        {
            _exitWakePending = false;
            explicitRequest = _exitRequestPending != 0;
            automaticRequest = _automaticExitPending != 0;
            _exitRequestPending = 0;
            _automaticExitPending = 0;
        }
        if (!explicitRequest && !automaticRequest) return false;
        if (_checkingExit) return false;
        _checkingExit = true;
        try
        {
            if (_disposePending)
            {
                lock (_exitWakeGate) _exitCommitting = true;
                CommitCloseGroup(_windows.ToArray());
                _exitRequested = _windows.Count == 0;
                return _exitRequested;
            }
            if (!explicitRequest)
            {
                if (automaticRequest && Options.ExitMode == UiExitMode.LastWindowClosed && _windows.Count == 0)
                    _exitRequested = true;
                return _exitRequested;
            }
            UiWindow[] snapshot = _windows.ToArray();
            bool allApproved = true;
            foreach (UiWindow window in snapshot)
            {
                bool windowApproved = window.CheckCloseRequest();
                if (_windows.Count != snapshot.Length ||
                    !snapshot.SequenceEqual(_windows)) return false;
                allApproved &= windowApproved;
            }
            if (!allApproved) return false;
            lock (_exitWakeGate) _exitCommitting = true;
            CommitCloseGroup(snapshot);
            if (_windows.Count == 0) { _exitRequested = true; return true; }
            return false;
        }
        finally { _checkingExit = false; if (_windows.Count != 0) lock (_exitWakeGate) _exitCommitting = false; }
    }
    internal void CaptureFailure(Exception error) => _failure = Combine(_failure, error);
    internal void RetainUntilProcessExit(object source, Exception? error)
    {
        if (_retained) return;
        _retained = true;
        _failure = Combine(_failure, error ?? new InvalidOperationException("Native completion is unknown; the UI context is retained until process exit."));
        lock (RetainedGate) { RetainedContexts.Add(this); RetainedContexts.Add(source); }
        _native.RetainUntilProcessExit();
        foreach (UiWindow window in _windows.ToArray())
        {
            window.FilePickerContextRetained();
            window.OwnerModalContextRetained();
            window.RetainForContext();
        }
    }
    internal void ThrowIfCallbackFailed() { if (_failure is not null) ExceptionDispatchInfo.Capture(_failure).Throw(); }
    internal Exception? CapturedFailure => _failure;
    internal void WindowOperationStarted() => _activeWindowOperations++;
    internal void WindowOperationCompleted()
    {
        if (--_activeWindowOperations == 0) CompleteDeferredDispose();
        if (_retained) ThrowIfCallbackFailed();
    }
    private void CompleteDeferredDispose()
    {
        if (_disposePending && !_running && !_opening && _activeWindowOperations == 0)
        {
            Exception? failure = DisposeCoreRaw();
            if (failure is not null) CaptureFailure(failure);
        }
    }
    private static Exception? Combine(Exception? first, Exception? second) => first is null ? second : second is null || ReferenceEquals(first, second) ? first : new AggregateException(first, second);
    private void Verify() { if (_retained) throw new InvalidOperationException("The UI context was retained after Vulkan completion became unknown and cannot be reused."); if (_disposed) throw new ObjectDisposedException(nameof(UiContext)); if (_ownerThread != Environment.CurrentManagedThreadId) throw new InvalidOperationException("The context is owner-thread-only."); }
    /// <summary>Closes the context's windows without consulting their <see cref="UiWindow.CloseRequested"/> handlers, then releases native context resources.</summary>
    /// <remarks>Call on the context owner thread. If the event loop is running, a window is opening, or a window operation is active, disposal is deferred until all three are idle; a running loop is asked to exit.</remarks>
    public void Dispose()
    {
        if (_ownerThread != Environment.CurrentManagedThreadId) throw new InvalidOperationException("The context is owner-thread-only.");
        if (_retained) { ThrowIfCallbackFailed(); return; }
        if (_disposed)
        {
            Exception? retryFailure = null;
            if (!_disposeCoreInProgress && !_nativeCleanupRetryInProgress && _native.HasPendingCleanup)
                retryFailure = RetryNativeCleanupRaw();
            if (retryFailure is not null)
                ExceptionDispatchInfo.Capture(Combine(retryFailure, _failure)!).Throw();
            ThrowIfCallbackFailed();
            return;
        }
        if (_disposePending)
        {
            if (_running) QueueExitRequest(explicitRequest: true);
            return;
        }
        if (_running || _opening || _activeWindowOperations != 0)
        {
            _disposePending = true;
            if (_running) QueueExitRequest(explicitRequest: true);
            return;
        }
        Exception? failure = DisposeCoreRaw();
        failure = Combine(failure, _failure);
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    internal Exception? DisposeForForm()
    {
        if (_ownerThread != Environment.CurrentManagedThreadId) throw new InvalidOperationException("The context is owner-thread-only.");
        if (_retained || _disposed)
        {
            if (_disposed && !_disposeCoreInProgress && !_nativeCleanupRetryInProgress && _native.HasPendingCleanup)
                return RetryNativeCleanupRaw();
            return null;
        }
        if (_disposePending)
        {
            if (_running) QueueExitRequest(explicitRequest: true);
            return null;
        }
        if (_running || _opening || _activeWindowOperations != 0)
        {
            _disposePending = true;
            if (_running) QueueExitRequest(explicitRequest: true);
            return null;
        }
        return DisposeCoreRaw();
    }

    private Exception? DisposeCoreRaw()
    {
        if (_disposeCoreInProgress) return null;
        _disposeCoreInProgress = true;
        try { return DisposeCoreOnceRaw(); }
        finally { _disposeCoreInProgress = false; }
    }
    private Exception? DisposeCoreOnceRaw()
    {
        if (_retained) return null;
        lock (_exitWakeGate)
        {
            if (_disposed) return null;
            _disposed = true;
        }
        _disposePending = false;
        Exception? failure = null;
        UiWindow[] disposing = _windows.ToArray();
        try { CommitCloseGroup(disposing); } catch (Exception e) { failure = Combine(failure, e); }
        try { _native.Dispose(); } catch (Exception e) { failure = Combine(failure, e); }
        return failure;
    }
    private Exception? RetryNativeCleanupRaw()
    {
        _nativeCleanupRetryInProgress = true;
        try
        {
            try { _native.Dispose(); return null; }
            catch (Exception error) { return error; }
        }
        finally { _nativeCleanupRetryInProgress = false; }
    }
}

/// <summary>A native window, its attached content root and window-scoped input services.</summary>
/// <remarks>The window borrows the content root: closing or disposing the window detaches the root but does not dispose the app-owned tree.</remarks>
public sealed partial class UiWindow : IDisposable
{
    private readonly UiContext _context;
    private readonly UiRendering _rendering;
    private readonly int _ownerThread = Environment.CurrentManagedThreadId;
    private ControlCoordinator? _coordinator;
    private Control? _pendingAuthoredAutofocus;
    private long _pendingAuthoredAutofocusAttachment;
    private bool _authoredAutofocusSuppressed;
    private IUiNativeWindow? _native;
    private bool _customDrawingNextFrameDemand;
    private Action? _nativeClosing;
    private EventHandler<CancelEventArgs>? _closeRequested;
    private EventHandler? _closing, _closed, _geometryChanged, _undoRequested, _redoRequested;
    private EventHandler<UiWindowThemeAppearanceChangedEventArgs>? _themeAppearanceChanged;
    private EventHandler<UiMiddleClickEventArgs>? _middleClick;
    private IUiRenderSession? _renderSession;
    private UiFrameCapture? _activeFrameCapture;
    private FrameCaptionLayoutResolver? _captionLayoutResolver;
    private long _captionLayoutGeneration;
    private CaptionLayout _captionLayout;
    private int? _benchmarkTraceIdentity;
    private readonly long[]? _timingDraws;
    private int _timingDrawCount, _timingDrawNext;
    private long _timingStartedAt, _timingPreviousDraw, _timingLastGap, _timingLastPrep, _timingLastDraw;
    private bool _timingHasPrepDraw;
    private long _timingLastPostWait, _timingLastPostAt, _timingLastFormat;
    private long _timingLastPublish;
    private UiTimingReadHandle? _timingReadHandle;
    private string? _timingDiagnosticsText;
    private string _title;
    private long _titleRevision;
    private UiWindowState _state;
    private UiGeometrySnapshot? _geometry;
    private int _operationDepth;
    private bool _cleanupPending, _finishApprovedClose, _checkingClose, _closeIntent, _closingNotificationRaised, _raisingClosing, _retiring;
    private UiForm? _formOwner;
    private bool _formRetirementInvoked;
    private bool _openingForm;
    private bool _closedCleanlyDuringOpening;
    private bool _abortOpenCleanupComplete;
    private readonly UiContent _content;
    private readonly UiDragDrop _dragDrop;
    private UiWindowOptions _creationOptions;
    private double? _minimumContentWidth;
    private double? _minimumContentHeight;
    private bool _windowMinimumChangePending;
    private bool _applyingWindowMinimumChange;
    private readonly UiFrameMode _requestedFrame;
    private readonly List<UiWindow> _ownedWindows = [];
    private UiPostHandle? _posts;
    private bool _rootRegistered;
    private readonly IUiContentBinding _binding;
    private ThemeAppearance _lastNotifiedThemeAppearance;
    private long _themeAppearanceChangeVersion;
    private bool _collectingStatePaintDeferral;
    private DeferredStatePaint? _collectedStatePaint;
    private readonly record struct DeferredStatePaint(ControlCoordinator Coordinator, UiGeometrySnapshot Geometry,
        IUiNativeWindow Native, UiNativeTarget Target, long VisualSerial);
    internal UiWindow(UiContext context, UiRendering rendering, UiContent content, UiWindowOptions options, IUiContentBinding binding)
    { _context = context; _rendering = rendering; _content = content; _creationOptions = options;
      _minimumContentWidth = options.MinimumContentWidth; _minimumContentHeight = options.MinimumContentHeight;
      _requestedFrame = options.Frame; _title = options.Title; _binding = binding;
      _lastNotifiedThemeAppearance = EffectiveThemeAppearance(content.Root.ThemeStyleSheets);
      _timingDraws = options.ShowTimingDiagnostics ? new long[512] : null;
      _dragDrop = new UiDragDrop(content.Root, _ownerThread, () => _native?.ReleaseContentPointerCapture(), error =>
      { if (_native is not null) _native.CaptureCallbackError(error); else _context.CaptureFailure(error); },
      () => { if (_state == UiWindowState.Open) _native?.Invalidate(); }); }
    internal void UpdateOwnerModalThemeSheets()
    {
        UiWindow[] children = _ownedWindows.ToArray();
        foreach (UiWindow child in children)
        {
            if (_state != UiWindowState.Open || _context.IsRetained || _context.FormOpeningCancelled) break;
            if (!_ownedWindows.Contains(child) || child.State != UiWindowState.Open || !ReferenceEquals(child.Owner, this) ||
                !child.IsOwnerModalChild || !child.Content.Root.ThemeStyleSheetsInheritOwner) continue;
            using var operation = child.EnterNativeOperation();
            if (_state != UiWindowState.Open || _context.IsRetained || _context.FormOpeningCancelled ||
                !_ownedWindows.Contains(child) || child.State != UiWindowState.Open || !child.IsOwnerModalChild ||
                !child.Content.Root.ThemeStyleSheetsInheritOwner) continue;
            child.Content.Root.SetOwnerInheritedThemeStyleSheets(Content.Root.ThemeStyleSheets);
            child.UpdateThemeAppearance();
        }
    }
    internal void UpdateThemeAppearance()
    {
        VerifyOwnerThread();
        if (_state == UiWindowState.Open && RefreshCaptionLayoutPolicy())
            _native?.CaptionLayoutChanged(_captionLayoutGeneration);
        ThemeAppearance next = EffectiveThemeAppearance(_content.Root.ThemeStyleSheets);
        if (next == _lastNotifiedThemeAppearance) return;
        ThemeAppearance previous = _lastNotifiedThemeAppearance;
        _lastNotifiedThemeAppearance = next;
        long changeVersion = ++_themeAppearanceChangeVersion;
        if (_state != UiWindowState.Open || _themeAppearanceChanged is not { } handlers) return;
        var args = new UiWindowThemeAppearanceChangedEventArgs(previous, next);
        foreach (EventHandler<UiWindowThemeAppearanceChangedEventArgs> handler in handlers.GetInvocationList())
        {
            if (_state != UiWindowState.Open || changeVersion != _themeAppearanceChangeVersion) break;
            handler(this, args);
        }
    }
    private static ThemeAppearance EffectiveThemeAppearance(IReadOnlyList<StyleSheet> sheets) =>
        sheets.Count == 0 ? ThemeAppearance.Unspecified : sheets[^1].ThemeAppearance;
    internal void MarkRootRegistered() => _rootRegistered = true;
    /// <summary>Gets the content and layout policy attached to this window.</summary>
    public UiContent Content { get { Verify(); return _content; } }
    /// <summary>Gets the context that owns this window.</summary>
    public UiContext Context { get { Verify(); return _context; } }
    /// <summary>Gets the plain-text clipboard service owned by this window.</summary>
    public UiClipboard Clipboard { get { VerifyOpen(); return _clipboard ??= new UiClipboard(this); } }
    /// <summary>Gets the stable same-window drag and drop service for the outer content root.</summary>
    public UiDragDrop DragDrop { get { Verify(); return _dragDrop; } }
    /// <summary>Links two attached TabViews so their page headers can be dragged between groups.</summary>
    /// <remarks>The returned link is app-owned and retires automatically when either TabView detaches.</remarks>
    public TabViewDockLink LinkTabViews(TabView first, TabView second)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        VerifyOpen();
        if (Environment.CurrentManagedThreadId != _ownerThread)
            throw new InvalidOperationException("TabViews can only be linked on the window owner thread.");
        ControlCoordinator coordinator = _coordinator ?? throw new InvalidOperationException("The window has no live UI coordinator.");
        return TabView.CreateDockLink(first, second, coordinator, _content.Root);
    }
    internal UiWindow? Owner => _creationOptions.Owner;
    internal IReadOnlyList<UiWindow> OwnedWindows => _ownedWindows;
    internal UiWindowOptions CreationOptions => _creationOptions;
    internal UiFrameMode RequestedFrame => _requestedFrame;
    internal UiNativeTargetKind NativeTargetKind => _native?.Target.Kind ??
        throw new InvalidOperationException("The window has no live native target.");
    private string? TimingDiagnosticsText => _timingDiagnosticsText;
    private IReadOnlyList<StyleSheet> EffectiveFrameStyleSheets =>
        _frameThemeSheets is { } sheets ? sheets : _content.Root.ThemeStyleSheets;
    internal CaptionLayout EffectiveCaptionLayout => _captionLayout;
    internal long CaptionLayoutGeneration => _captionLayoutGeneration;
    private bool RefreshCaptionLayoutPolicy()
    {
        _captionLayoutResolver ??= new FrameCaptionLayoutResolver();
        CaptionLayout resolved = _captionLayoutResolver.Resolve(EffectiveFrameStyleSheets);
        if (resolved == _captionLayout) return false;
        _captionLayout = resolved;
        _captionLayoutGeneration++;
        return true;
    }
    internal string NativeTitle => _title;
    internal bool NativeIsOpen => _state == UiWindowState.Open;
    internal void ValidateNativeTarget(UiNativeTargetKind kind)
    {
        UiFrameMode effectiveFrame = _rendering.Factory.ResolveFrame(kind, _requestedFrame);
        _creationOptions = _creationOptions with { Frame = effectiveFrame };
        _rendering.Factory.ValidateOrdinaryFrame(kind, effectiveFrame);
        if (!PreviewRootRegistry.TryGet(_content.Root, out var registration) || !ReferenceEquals(registration.Window, this) ||
            !ReferenceEquals(registration.Binding, _binding))
            throw new InvalidOperationException("The UI root is not reserved for this window.");
        Control? reserved = _binding.ContinuousControl;
        int boundControls = 0;
        void VerifyBinding(UiNode node)
        {
            if (node is Control control && control is IUiWindowBoundControl)
            {
                boundControls++;
                if (!ReferenceEquals(control, reserved))
                    throw new InvalidOperationException("The window content changed after hosted-control reservation.");
                _binding.ValidateAttachment(control);
            }
            foreach (UiNode child in node.InternalChildren) VerifyBinding(child);
        }
        VerifyBinding(Content.Root);
        if ((reserved is null && boundControls != 0) || (reserved is not null && boundControls != 1))
            throw new InvalidOperationException("The hosted-control binding no longer matches the window content.");
        registration.NativeKind = kind;
        ValidatePreviewTargets(_content.Root, kind);
    }
    private void ValidatePreviewTargets(UiElement element, UiNativeTargetKind kind)
    {
        if (element is UiPreview preview) preview.ValidateForTarget(_rendering, kind);
        foreach (UiNode child in element.InternalChildren)
            if (child is UiElement childElement) ValidatePreviewTargets(childElement, kind);
    }
    internal void ValidateOwner(UiContext context)
    {
        VerifyOpen();
        if (!ReferenceEquals(_context, context)) throw new ArgumentException("The owner window must belong to the same UI context.", nameof(context));
    }
    internal void AddOwnedWindow(UiWindow child) => _ownedWindows.Add(child);
    internal void RemoveOwnedWindow(UiWindow child) => _ownedWindows.Remove(child);
    /// <summary>Gets or sets the native window title.</summary>
    public string Title
    {
        get { Verify(); return _title; }
        set
        {
            VerifyOpen();
            string title = value ?? throw new ArgumentNullException(nameof(value));
            if (string.Equals(_title, title, StringComparison.Ordinal)) return;
            IUiNativeWindow? native = _native;
            long revision = _titleRevision;
            native?.SetTitle(title);
            if (native is not null &&
                (!ReferenceEquals(_native, native) || _state != UiWindowState.Open || _titleRevision != revision)) return;
            _title = title;
            unchecked { _titleRevision++; }
            long committedRevision = _titleRevision;
            if (native is not null)
            {
                native.Invalidate();
                if (!ReferenceEquals(_native, native) || _state != UiWindowState.Open || _titleRevision != committedRevision) return;
                native.NotifyAccessibilityChanged();
                if (!ReferenceEquals(_native, native) || _state != UiWindowState.Open || _titleRevision != committedRevision) return;
            }
        }
    }
    /// <summary>Gets the latest observed client and frame geometry, or null before the host reports geometry.</summary>
    public WindowGeometry? Geometry { get { Verify(); return _geometry?.Public; } }
    /// <summary>Opens a single-use compiled form as a modeless window in this window's context.</summary>
    /// <remarks>The form's <see cref="UiWindowOptions.Owner"/> controls ownership; a null owner creates an independent window.</remarks>
    public UiWindow OpenForm(UiForm form)
    {
        ArgumentNullException.ThrowIfNull(form);
        VerifyOpen();
        using var operation = EnterOperation();
        VerifyOpen();
        return form.OpenSecondary(this);
    }
    internal void ValidateForFormOpen(UiContext context)
    {
        VerifyOpen();
        if (!ReferenceEquals(_context, context))
            throw new ArgumentException("The initiating window must belong to the target UI context.", nameof(context));
    }
    internal void RegisterFormRetirement(UiForm form)
    {
        ArgumentNullException.ThrowIfNull(form);
        if (_formOwner is not null || _formRetirementInvoked)
            throw new InvalidOperationException("A window can retain one form instance.");
        _formOwner = form;
        _openingForm = true;
    }
    internal bool IsOpeningNonModalForm => _openingForm && _ownerModalFormSession is null;
    internal bool ClosedCleanlyDuringOpening =>
        IsOpeningNonModalForm && _formRetirementInvoked && _closedCleanlyDuringOpening &&
        _state == UiWindowState.Closed && !_context.IsRetained && !_context.FormOpeningCancelled &&
        _context.CapturedFailure is null && !_context.ContainsWindow(this);
    internal void EndFormOpening() => _openingForm = false;
    internal bool AbortOpenCleanupComplete => _abortOpenCleanupComplete;
    private void RetireForm(ref Exception? failure)
    {
        if (_formRetirementInvoked || _formOwner is not { } form) return;
        _formRetirementInvoked = true;
        try { form.RetireAfterWindow(); }
        catch (Exception error) { failure = Combine(failure, error); }
        finally { _formOwner = null; }
    }
    internal void NoteUserInput(bool preserveMiddleClick = false)
    {
        if (!preserveMiddleClick) CancelMiddleClickGesture();
        _pendingAuthoredAutofocus = null;
        _authoredAutofocusSuppressed = true;
    }

    internal void ArmAuthoredAutofocus(Control? target, long attachmentVersion)
    {
        Verify();
        if (_authoredAutofocusSuppressed || target is null || target.IsDisposed || !target.IsAttached ||
            target.AttachmentVersion != attachmentVersion) return;
        _pendingAuthoredAutofocus = target;
        _pendingAuthoredAutofocusAttachment = attachmentVersion;
        TryAuthoredAutofocus();
    }

    private bool IsAuthoredAutofocusTerminallyBlocked()
    {
        if (_state != UiWindowState.Open || _context.IsRetained || IsOwnerModalInputBlocked || _interactionsStopped ||
            _dropDownActivationInProgress || IsMenuBarModeActive || _pendingMenuBarOpen is not null || _menuKeyDebt is not null ||
            _menuSession?.IsOpen == true || _menuSession?.HasConsumedReleases == true ||
            _menuBarSession?.IsOpen == true || _menuBarSession?.HasConsumedReleases == true ||
            _dropDownSession?.IsOpen == true || _dropDownSession?.HasConsumedReleases == true ||
            _datePickerSession?.IsOpen == true || IsDatePickerInputBlocked)
            return true;
        UiNativeInputFacts facts = _native?.ReadInputFacts() ?? default;
        return facts.NativeGestureActive || facts.NativeInputBlocked;
    }

    private void TryAuthoredAutofocus()
    {
        Control? target = _pendingAuthoredAutofocus;
        if (target is null) return;
        if (IsAuthoredAutofocusTerminallyBlocked())
        {
            _pendingAuthoredAutofocus = null;
            return;
        }
        if (_geometry is null || _coordinator is not { } coordinator ||
            target.OwnerThreadId != _ownerThread || !target.IsAttached ||
            target.AttachmentVersion != _pendingAuthoredAutofocusAttachment)
        {
            if (_state != UiWindowState.Open || _context.IsRetained || target.IsDisposed || !target.IsAttached ||
                target.AttachmentVersion != _pendingAuthoredAutofocusAttachment)
                _pendingAuthoredAutofocus = null;
            return;
        }
        UiNativeInputFacts nativeFacts = _native?.ReadInputFacts() ?? default;
        if (nativeFacts.HostAlive && nativeFacts.Active && nativeFacts.KeyboardFocused &&
            !coordinator.CaptureMenuInputState().KeyboardFocused)
            coordinator.SetKeyboardFocus(true);
        if (!IsFocusRequestHostEligible(coordinator)) return;
        var existingFocus = coordinator.CaptureKeyboardFocus();
        if (existingFocus.Control is not null || coordinator.HasInputInteraction)
        {
            _pendingAuthoredAutofocus = null;
            return;
        }
        _pendingAuthoredAutofocus = null;
        coordinator.TryRequestFocus(target, () => IsFocusRequestHostEligible(coordinator));
    }

    /// <summary>Requests keyboard focus for an eligible control in this window's current content.</summary>
    /// <returns><see langword="true"/> when the control receives focus; otherwise <see langword="false"/>.</returns>
    public bool TryFocus(Control target)
    {
        ArgumentNullException.ThrowIfNull(target);
        Verify();
        if (_state != UiWindowState.Open) return false;
        using var operation = EnterOperation();
        ControlCoordinator? coordinator = _coordinator;
        bool focused = coordinator is not null && IsFocusRequestHostEligible(coordinator) &&
            coordinator.TryRequestFocus(target, () => IsFocusRequestHostEligible(coordinator));
        if (focused)
        {
            _pendingAuthoredAutofocus = null;
            _authoredAutofocusSuppressed = true;
            ClearPendingOwnerModalFocus();
        }
        return focused;
    }
    /// <summary>Requests keyboard focus for an eligible element or its existing composite focus part.</summary>
    /// <returns><see langword="true"/> when an eligible control receives focus; otherwise <see langword="false"/>.</returns>
    public bool TryFocus(UiElement target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (target is Control control) return TryFocus(control);
        Verify();
        if (_state != UiWindowState.Open) return false;
        using var operation = EnterOperation();
        ControlCoordinator? coordinator = _coordinator;
        bool focused = coordinator is not null && IsFocusRequestHostEligible(coordinator) &&
            coordinator.TryRequestFocus(target, () => IsFocusRequestHostEligible(coordinator));
        if (focused)
        {
            _pendingAuthoredAutofocus = null;
            _authoredAutofocusSuppressed = true;
            ClearPendingOwnerModalFocus();
        }
        return focused;
    }
    private bool IsFocusRequestHostEligible(ControlCoordinator coordinator)
    {
        if (_state != UiWindowState.Open || _context.IsRetained || _geometry is null || IsOwnerModalInputBlocked ||
            !ReferenceEquals(coordinator, _coordinator) || _interactionsStopped || _dropDownActivationInProgress ||
            IsMenuBarModeActive || _pendingMenuBarOpen is not null || _menuKeyDebt is not null ||
            _menuSession?.IsOpen == true || _menuSession?.HasConsumedReleases == true ||
            _menuBarSession?.IsOpen == true || _menuBarSession?.HasConsumedReleases == true ||
            _dropDownSession?.IsOpen == true || _dropDownSession?.HasConsumedReleases == true ||
            _datePickerSession?.IsOpen == true || IsDatePickerInputBlocked)
            return false;
        UiNativeInputFacts facts = _native?.ReadInputFacts() ?? default;
        return facts.HostAlive && facts.Active && facts.KeyboardFocused && !facts.NativeGestureActive && !facts.NativeInputBlocked;
    }
    internal bool IsDiagnosticsFooterPoint(double x, double y)
    {
        UiGeometrySnapshot? geometry = _geometry;
        if (geometry?.DiagnosticsFooter is not { Height: > 0 } footer ||
            !double.IsFinite(x) || !double.IsFinite(y)) return false;
        LogicalBounds footerBounds = geometry.DiagnosticsContentBounds;
        double top = footerBounds.Bottom;
        return x >= footerBounds.X && x < footerBounds.Right && y >= top && y < top + footer.Height;
    }
    /// <summary>Gets the current lifetime state of this window.</summary>
    public UiWindowState State { get { Verify(); return _state; } }
    /// <summary>Gets the appearance declared by the last applied root theme sheet, or <see cref="ThemeAppearance.Unspecified"/>.</summary>
    public ThemeAppearance ThemeAppearance { get { Verify(); return EffectiveThemeAppearance(_content.Root.ThemeStyleSheets); } }
    /// <summary>Allocates a read handle for timing snapshots on a timing-enabled open window.</summary>
    public UiTimingReadHandle GetTimingReadHandle()
    {
        VerifyOpen();
        if (!_creationOptions.ShowTimingDiagnostics)
            throw new InvalidOperationException("Timing diagnostics must be enabled when the window is created.");
        return _timingReadHandle ??= new UiTimingReadHandle();
    }
    /// <summary>Gets the queue for work that must run on this window's owner thread.</summary>
    public UiPostHandle Posts { get { Verify(); return _posts ?? throw new InvalidOperationException("The window is not open."); } }
    /// <summary>Starts bounded timing capture for actual renderer Draw calls on this window.</summary>
    public UiFrameCapture BeginFrameCapture()
    {
        VerifyOpen();
        if (_activeFrameCapture is { IsStopped: false })
            throw new InvalidOperationException("This window already has an active frame capture.");
        var capture = new UiFrameCapture(_ownerThread, StopFrameCapture);
        if (_renderSession is not IUiFrameMetricsSource) capture.MarkRendererMetricsUnavailable();
        return _activeFrameCapture = capture;
    }
    /// <summary>Raised on the owner thread before close approval; set <see cref="CancelEventArgs.Cancel"/> to veto the request.</summary>
    public event EventHandler<CancelEventArgs>? CloseRequested
    {
        add { VerifyOwnerThread(); _closeRequested += value; }
        remove { VerifyOwnerThread(); _closeRequested -= value; }
    }
    /// <summary>Raised on the owner thread after close approval and before native resources are retired.</summary>
    public event EventHandler? Closing
    {
        add { VerifyOwnerThread(); _closing += value; }
        remove { VerifyOwnerThread(); _closing -= value; }
    }
    /// <summary>Raised on the owner thread after the window's close lifecycle finishes.</summary>
    public event EventHandler? Closed
    {
        add { VerifyOwnerThread(); _closed += value; }
        remove { VerifyOwnerThread(); _closed -= value; }
    }
    /// <summary>Raised on the owner thread when a native geometry observation is committed.</summary>
    public event EventHandler? GeometryChanged
    {
        add { VerifyOwnerThread(); _geometryChanged += value; }
        remove { VerifyOwnerThread(); _geometryChanged -= value; }
    }
    /// <summary>Raised on the owner thread when the effective root theme appearance changes.</summary>
    public event EventHandler<UiWindowThemeAppearanceChangedEventArgs>? ThemeAppearanceChanged
    {
        add { VerifyOwnerThread(); _themeAppearanceChanged += value; }
        remove { VerifyOwnerThread(); _themeAppearanceChanged -= value; }
    }
    /// <summary>Raised when this window receives an unhandled Undo command.</summary>
    public event EventHandler? UndoRequested
    {
        add { VerifyOwnerThread(); _undoRequested += value; }
        remove { VerifyOwnerThread(); _undoRequested -= value; }
    }
    /// <summary>Raised when this window receives an unhandled Redo command.</summary>
    public event EventHandler? RedoRequested
    {
        add { VerifyOwnerThread(); _redoRequested += value; }
        remove { VerifyOwnerThread(); _redoRequested -= value; }
    }
    /// <summary>Raised after a valid middle-button press and release over the same eligible element.</summary>
    public event EventHandler<UiMiddleClickEventArgs>? MiddleClick
    {
        add { VerifyOwnerThread(); _middleClick += value; }
        remove { VerifyOwnerThread(); _middleClick -= value; }
    }
    internal void Initialise(IUiNativeWindow native)
    {
        using var operation = EnterOperation();
        _native = native;
        if (_creationOptions.ShowTimingDiagnostics)
        {
            _timingStartedAt = Stopwatch.GetTimestamp();
            native.Posts.SetTimingObserver(RecordPostWait);
        }
        _posts = new UiPostHandle(native.Posts);
        if (_binding is IUiCanvasContentBinding canvasBinding)
            canvasBinding.Connect(_posts, () => _native?.Invalidate());
        _renderSession = _rendering.Factory.Create(native.Target, _binding);
        if (_binding is IUiCanvasContentBinding sessionCanvasBinding && _renderSession is IVulkanCanvasSession canvasSession)
            sessionCanvasBinding.SetSuspend(canvasSession.SuspendCanvas);
        _coordinator = Content.Arrange is { } arrange
            ? new ControlCoordinator(Content.Root, arrange, Changed, _renderSession.PrepareEditor, _renderSession.PrepareTextBox,
                () => _native?.ReleaseHostedPointerCapture(), measureText: _renderSession.MeasureText, classifiedChanged: Changed)
            : new ControlCoordinator(Content.Root, Changed,
                _renderSession.PrepareText, _renderSession.PrepareInline, _renderSession.PrepareEditor, _renderSession.MeasureText,
                _renderSession.MeasureInlineMaxContent, _renderSession.MeasureInlineIntrinsic, _renderSession.PrepareTextBox,
                () => _native?.ReleaseHostedPointerCapture(), classifiedChanged: Changed);
        _coordinator.BindDragDrop(_dragDrop);
        _coordinator.BindNumericRepeat(NumericRepeatChanged);
        _coordinator.FocusAdmission = PromptFocusAdmission;
        _benchmarkTraceIdentity = RuntimeHelpers.GetHashCode(this);
        _coordinator.SetBenchmarkTraceIdentity(_benchmarkTraceIdentity.Value);
        if (_fileBrowserMount is { } reservedFileBrowser) StartReservedFileBrowserMount(reservedFileBrowser);
        ApplyGeometry(native.ReadGeometry(), out _);
        if (_geometry is not null) UpdateCoordinator(_geometry.Public.ContentBounds);
        if (_content.MessageDialogPreparation is not null && _context.IsOpening && _geometry is not null &&
            ApplyGeometry(native.ReadGeometry(), out _) && _geometry is { } refreshedGeometry)
            UpdateCoordinator(refreshedGeometry.Public.ContentBounds);
        if (_state != UiWindowState.Open)
            throw new InvalidOperationException("The window closed while it was being initialised.");
    }
    internal void Show()
    {
        using var operation = EnterOperation();
        if (_ownerModalFormSession?.RetiredSuccessfully == true && _context.CapturedFailure is null) return;
        if (ClosedCleanlyDuringOpening) return;
        if (IsOpeningNonModalForm) _context.ThrowIfCallbackFailed();
        if (_formOwner is not null && _context.FormOpeningCancelled) return;
        if (_state != UiWindowState.Open) throw new InvalidOperationException("The window closed before it could be shown.");
        _native!.Show();
        TryAuthoredAutofocus();
    }
    internal bool Paint(UiNativePaintTarget? paintTarget = null) => PaintWithOutcome(paintTarget) != UiPaintOutcome.Retry;

    internal UiPaintOutcome PaintWithOutcome(UiNativePaintTarget? paintTarget = null)
    {
        DeferredStatePaint? deferred = null;
        UiPaintOutcome outcome = UiPaintOutcome.Terminal;
        bool coveredDeferredPaint = false;
        Exception? failure = null;
        try
        {
            outcome = PaintWithOutcomeCore(paintTarget, ref deferred, out coveredDeferredPaint);
            if (outcome == UiPaintOutcome.Submitted && coveredDeferredPaint &&
                IsCurrentDeferredStatePaint(deferred, paintTarget))
                deferred = null;
        }
        catch (Exception error)
        {
            failure = error;
        }
        try { RestoreDeferredStatePaint(deferred); }
        catch (Exception error) { failure = Combine(failure, error); }
        if (_customDrawingNextFrameDemand &&
            (failure is not null || outcome is UiPaintOutcome.Skipped or UiPaintOutcome.Terminal))
        {
            _customDrawingNextFrameDemand = false;
            try { UpdateContinuousRendering(); }
            catch (Exception error) { failure = Combine(failure, error); }
        }
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
        return outcome;
    }

    private UiPaintOutcome PaintWithOutcomeCore(UiNativePaintTarget? paintTarget,
        ref DeferredStatePaint? deferred, out bool coveredDeferredPaint)
    {
        coveredDeferredPaint = false;
        using var paintTrace = UiBenchmarkTrace.Begin(_benchmarkTraceIdentity, "paint.dispatch");
        UiFrameCapture? frameCapture = _activeFrameCapture;
        long timingPaintStart = _creationOptions.ShowTimingDiagnostics ? Stopwatch.GetTimestamp() : 0;
        if (timingPaintStart != 0) RefreshTimingDiagnostics(timingPaintStart);
        long paintStart = frameCapture is { IsStopped: false }
            ? timingPaintStart != 0 ? timingPaintStart : Stopwatch.GetTimestamp()
            : 0;
        using var operation = EnterOperation();
        UiPaintOutcome AbortedPaintOutcome() =>
            _state != UiWindowState.Open || _context.IsRetained ? UiPaintOutcome.Terminal : UiPaintOutcome.Skipped;
        if (_state != UiWindowState.Open || _coordinator is null || _renderSession is null) return UiPaintOutcome.Terminal;
        UiGeometrySnapshot? previousGeometry = _geometry;
        UiGeometrySnapshot? freshGeometry = _native?.ReadGeometry();
        bool appliedGeometryChanged = ApplyGeometry(freshGeometry, out _);
        freshGeometry = _geometry;
        if (freshGeometry is null) { RetireToolTipAttempt(dismissCurrentTarget: true); CancelMenuInput(restoreFocus: false); return UiPaintOutcome.Skipped; }
        bool geometryChanged = appliedGeometryChanged || previousGeometry?.Public != freshGeometry.Public;
        bool coordinatorUpdated = false;
        if (geometryChanged)
        {
            UpdateCoordinator(freshGeometry.Public.ContentBounds);
            coordinatorUpdated = true;
            if (_state != UiWindowState.Open) return UiPaintOutcome.Terminal;
            Invoke(_geometryChanged);
            if (_state != UiWindowState.Open) return UiPaintOutcome.Terminal;
        }
        if (!coordinatorUpdated)
            UpdateCoordinatorForPaint(freshGeometry.Public.ContentBounds,
                freshGeometry, paintTarget, ref deferred);
        if (_state != UiWindowState.Open) return UiPaintOutcome.Terminal;
        TryAuthoredAutofocus();
        ObserveMenuBarState();
        long transitionTimestamp = Stopwatch.GetTimestamp();
        _coordinator.AdvanceTransitions(transitionTimestamp);
        ContextMenuSession? menu = ActiveMenuSession;
        if (menu?.IsModal == true)
        {
            menu.Observe(CreateMenuOperationContext(MenuInvocation.Pointer, 0, 0, menu));
            if (_state != UiWindowState.Open || _context.IsRetained || !ReferenceEquals(menu, ActiveMenuSession))
                return AbortedPaintOutcome();
        }
        DropDownListSession? dropDown = _dropDownSession;
        DatePickerSession? datePicker = _datePickerSession;
        if (menu?.IsModal != true && dropDown?.IsModal != true && datePicker?.IsModal == true)
        {
            datePicker.Observe(CreateDatePickerOperationContext(datePicker));
            RetireInactiveDatePickerSession(datePicker);
            if (_state != UiWindowState.Open || _context.IsRetained || !ReferenceEquals(datePicker, _datePickerSession))
                return AbortedPaintOutcome();
        }
        if (menu?.IsModal != true && dropDown?.IsModal == true)
        {
            long captureGeneration = _nativePointerCaptureGeneration;
            dropDown.Observe(CreateDropDownOperationContext());
            RetireInactiveDropDownSession(dropDown, captureGeneration);
            if (_state != UiWindowState.Open || _context.IsRetained || !ReferenceEquals(dropDown, _dropDownSession))
                return AbortedPaintOutcome();
        }
        AdvanceMiddleClickTextAutoScroll(Stopwatch.GetTimestamp());
        UiGeometrySnapshot renderGeometry = _geometry ?? freshGeometry;
        ControlCoordinator presentationCoordinator = _coordinator!;
        long dragSession = _dragDrop.SessionId;
        using ICapturedDrawingFrame frame = CaptureWindowContentFrame(renderGeometry, transitionTimestamp,
            out bool requestsNextFrame, out long capturedVisualSerial);
        if (_state != UiWindowState.Open || _context.IsRetained || !ReferenceEquals(renderGeometry, _geometry))
            return AbortedPaintOutcome();
        ToolTipOverlayCapture? toolTipCapture = null;
        using ControlFrame? selectedOverlay = ReferenceEquals(menu, ActiveMenuSession) && menu?.IsOpen == true ? menu.Capture()
            : menu?.IsModal != true && ReferenceEquals(dropDown, _dropDownSession) && dropDown?.IsOpen == true ? CaptureDropDownOverlay(dropDown)
            : menu?.IsModal != true && dropDown?.IsModal != true && datePicker?.IsModal == true && ReferenceEquals(datePicker, _datePickerSession) && datePicker.IsOpen ? CaptureDatePickerOverlay(datePicker)
            : menu?.IsModal != true && dropDown?.IsModal != true && datePicker?.IsModal != true ? (toolTipCapture = CaptureToolTipOverlay(transitionTimestamp))?.Frame : null;
        using ControlFrame? autoScrollMarker = CaptureMiddleClickTextAutoScrollMarker();
        ControlFrame? dragOverlay = null;
        if (dragSession != 0 && dragSession == _dragDrop.SessionId &&
            _dragDrop.CaptureVisual(renderGeometry.Public.ContentBounds) is { } dragVisual)
            dragOverlay = new ControlFrame([dragVisual]);
        using (dragOverlay)
        {
            ICapturedDrawingFrame? overlay = selectedOverlay;
            if (_state == UiWindowState.Open && dragSession != 0 && dragSession == _dragDrop.SessionId &&
                (selectedOverlay is null || toolTipCapture is not null)) overlay = dragOverlay ?? selectedOverlay;
            if (autoScrollMarker is not null) overlay = new MiddleClickAutoScrollOverlay(overlay, autoScrollMarker);
            if (dragSession != _dragDrop.SessionId || _state != UiWindowState.Open || _context.IsRetained || !ReferenceEquals(renderGeometry, _geometry) ||
                (overlay is not null && menu?.IsOpen == true && !ReferenceEquals(menu, ActiveMenuSession)) ||
                (overlay is not null && dropDown?.IsOpen == true && !ReferenceEquals(dropDown, _dropDownSession)) ||
                (overlay is not null && datePicker?.IsOpen == true && !ReferenceEquals(datePicker, _datePickerSession)) ||
                (toolTipCapture is not null && !IsCurrentToolTipCapture(toolTipCapture)))
                return AbortedPaintOutcome();
            ICapturedDrawingFrame? clippedOverlay = overlay is null || renderGeometry.StatusBarThickness <= 0
                ? overlay : new UiAppContentOverlayFrame(overlay, renderGeometry.Public.ContentBounds);
            ICapturedDrawingFrame? drawingOverlay = renderGeometry.DiagnosticsFooter is { } diagnosticsFooter
                ? new UiDiagnosticsOverlayFrame(clippedOverlay, diagnosticsFooter, renderGeometry)
                : clippedOverlay;
            bool drawn;
            UiRendererFrameMetrics? rendererMetrics = null;
            bool collectingRendererMetrics = false;
            bool restoreRendererMetrics = false;
            bool previousMetricsCollection = false;
            bool captureThisDraw = frameCapture is { IsStopped: false };
            long drawStart = 0;
            long drawEnd = 0;
            IUiFrameMetricsSource? metricsSource = _renderSession as IUiFrameMetricsSource;
            if (captureThisDraw)
            {
                frameCapture!.BeginDraw();
                if (metricsSource is null) frameCapture.MarkRendererMetricsUnavailable();
            }
            try
            {
                if (captureThisDraw && metricsSource is not null)
                {
                    try
                    {
                        previousMetricsCollection = metricsSource.CollectFrameMetrics;
                        restoreRendererMetrics = true;
                        metricsSource.CollectFrameMetrics = true;
                        collectingRendererMetrics = true;
                    }
                    catch { frameCapture!.MarkRendererMetricsUnavailable(); }
                }
                try
                {
                    if (captureThisDraw) drawStart = Stopwatch.GetTimestamp();
                    else if (timingPaintStart != 0) drawStart = Stopwatch.GetTimestamp();
                    using var renderTrace = UiBenchmarkTrace.Begin(_benchmarkTraceIdentity, "renderer.attempt");
                    drawn = _renderSession.Draw(frame, drawingOverlay, renderGeometry, paintTarget);
                    drawEnd = captureThisDraw ? Stopwatch.GetTimestamp() : 0;
                    if (timingPaintStart != 0)
                    {
                        long finished = captureThisDraw ? drawEnd : Stopwatch.GetTimestamp();
                        _timingLastPrep = Math.Max(0, drawStart - timingPaintStart);
                        _timingLastDraw = Math.Max(0, finished - drawStart);
                        _timingHasPrepDraw = true;
                        if (drawn) RecordTimingDraw(finished);
                        PublishTimingSnapshot(finished);
                    }
                }
                catch (Exception error)
                {
                    if (captureThisDraw) frameCapture!.ThrowDraw();
                    _customDrawingNextFrameDemand = false;
                    try { _native?.SetContinuousRendering(false); }
                    catch (Exception stopError) { throw new AggregateException(error, stopError); }
                    throw;
                }
            }
            finally
            {
                if (restoreRendererMetrics)
                {
                    try { metricsSource!.CollectFrameMetrics = previousMetricsCollection; }
                    catch { frameCapture?.MarkRendererMetricsUnavailable(); }
                }
            }
            _customDrawingNextFrameDemand = drawn && requestsNextFrame && _state == UiWindowState.Open &&
                !_context.IsRetained && ReferenceEquals(renderGeometry, _geometry) &&
                ReferenceEquals(_coordinator, presentationCoordinator) &&
                presentationCoordinator.VisualSerial == capturedVisualSerial;
            if (captureThisDraw && !frameCapture!.IsStopped)
            {
                if (drawn && collectingRendererMetrics)
                {
                    try { rendererMetrics = ((IUiFrameMetricsSource)_renderSession!).LastFrameMetrics; }
                    catch { frameCapture.MarkRendererMetricsUnavailable(); }
                }
                frameCapture.CompleteDraw(paintStart, drawStart, drawEnd, drawn, rendererMetrics);
            }
            if (_toolTipTestingTarget is { } testingToolTipTarget)
            {
                _toolTipTestingAppearance = drawn && toolTipCapture is { } acceptedToolTip &&
                    ReferenceEquals(acceptedToolTip.Session.Target, testingToolTipTarget) &&
                    IsCurrentToolTipCapture(acceptedToolTip)
                    ? acceptedToolTip.Session.ReadAppearance()
                    : null;
                if (_toolTipTestingAppearance is not null)
                    RecordToolTipTestingDiagnostic(testingToolTipTarget, "appearance-published");
            }
            UpdateContinuousRendering();
            coveredDeferredPaint = drawn && CanConsumeDeferredStatePaint(deferred, frame, drawingOverlay, renderGeometry);
            return drawn ? UiPaintOutcome.Submitted : UiPaintOutcome.Retry;
        }
    }

    private bool CanDeferStatePaint(UiGeometrySnapshot geometry, UiNativePaintTarget? paintTarget)
    {
        return !_collectingStatePaintDeferral && paintTarget is { DeviceContext: not 0 } &&
            CanDeferStatePaintSurface(geometry);
    }

    private void UpdateCoordinatorForPaint(LogicalBounds bounds, UiGeometrySnapshot geometry,
        UiNativePaintTarget? paintTarget, ref DeferredStatePaint? deferred)
    {
        bool collectStatePaintDeferral = CanDeferStatePaint(geometry, paintTarget);
        if (!collectStatePaintDeferral)
        {
            UpdateCoordinator(bounds);
            return;
        }
        _collectingStatePaintDeferral = true;
        _collectedStatePaint = null;
        try { UpdateCoordinator(bounds); }
        finally
        {
            _collectingStatePaintDeferral = false;
            deferred = _collectedStatePaint;
            _collectedStatePaint = null;
        }
    }

    private bool CanDeferStatePaintSurface(UiGeometrySnapshot geometry)
    {
        if (_state != UiWindowState.Open || _coordinator?.UsesBlockLayout != true || _native is null ||
            _renderSession?.ReplacesWholeSurfaceIndependentlyOfPaintClip != true || _binding is IUiCanvasContentBinding ||
            _statusBar is not null || geometry.StatusBarThickness != 0 || geometry.DiagnosticsFooter is not null)
            return false;
        UiNativeTarget target = _native.Target;
        return target.Kind == UiNativeTargetKind.Win32 && target.Connection != 0 && target.Window != 0;
    }

    private bool CanConsumeDeferredStatePaint(DeferredStatePaint? deferred, ICapturedDrawingFrame frame, ICapturedDrawingFrame? overlay,
        UiGeometrySnapshot geometry)
    {
        if (deferred is not { } request || !ReferenceEquals(request.Geometry, geometry) ||
            frame is not ControlFrame mainFrame || overlay is not null || mainFrame.VisualSerial != request.VisualSerial)
            return false;
        return true;
    }

    private bool IsCurrentDeferredStatePaint(DeferredStatePaint? deferred, UiNativePaintTarget? paintTarget)
    {
        if (deferred is not { } request || _state != UiWindowState.Open || _context.IsRetained ||
            _native is not { } native || !ReferenceEquals(native, request.Native) ||
            !ReferenceEquals(_coordinator, request.Coordinator) || !ReferenceEquals(_geometry, request.Geometry) ||
            !CanDeferStatePaint(request.Geometry, paintTarget))
            return false;
        return request.Native.Target == request.Target && request.Coordinator.VisualSerial == request.VisualSerial &&
            request.Coordinator.GetCompletedBlockLayout() is not null;
    }

    private void RestoreDeferredStatePaint(DeferredStatePaint? deferred)
    {
        if (deferred is { } request && _state == UiWindowState.Open && !_context.IsRetained &&
            _native is { } native && ReferenceEquals(native, request.Native) && request.Native.Target == request.Target)
            request.Native.Invalidate();
    }

    private void RecordTimingDraw(long at)
    {
        if (_timingPreviousDraw != 0) _timingLastGap = at - _timingPreviousDraw;
        _timingPreviousDraw = at;
        long[] draws = _timingDraws!;
        draws[_timingDrawNext] = at;
        _timingDrawNext = (_timingDrawNext + 1) % draws.Length;
        if (_timingDrawCount < draws.Length) _timingDrawCount++;
    }

    private void RecordPostWait(long wait, long observedAt)
    {
        _timingLastPostWait = wait;
        _timingLastPostAt = observedAt;
        PublishTimingSnapshot(observedAt);
    }

    private void PublishTimingSnapshot(long observedAt)
    {
        UiTimingReadHandle? handle = _timingReadHandle;
        if (handle is null || observedAt - _timingLastPublish < Stopwatch.Frequency / 4) return;
        _timingLastPublish = observedAt;
        (double? rate, bool lowerBound) = GetTimingDrawRate(observedAt);
        handle.Publish(new UiTimingSnapshot(
            observedAt,
            _timingPreviousDraw == 0 ? null : _timingPreviousDraw,
            _timingLastPostAt == 0 ? null : _timingLastPostAt,
            rate,
            lowerBound,
            _timingDrawCount < 2 ? null : UiTimingReadHandle.ToDuration(_timingLastGap),
            !_timingHasPrepDraw ? null : UiTimingReadHandle.ToDuration(_timingLastPrep),
            !_timingHasPrepDraw ? null : UiTimingReadHandle.ToDuration(_timingLastDraw),
            _timingLastPostAt == 0 ? null : UiTimingReadHandle.ToDuration(_timingLastPostWait)));
    }

    private void RefreshTimingDiagnostics(long now)
    {
        if (now - _timingLastFormat < Stopwatch.Frequency / 4) return;
        _timingLastFormat = now;
        long window = Stopwatch.Frequency * 2;
        (double? drawRate, bool capped) = GetTimingDrawRate(now);
        string rate = drawRate is null ? "warm-up" : $"{(capped ? ">=" : "")}{drawRate.Value:0.0}/s";
        string gap = _timingDrawCount < 2 ? "unavailable" : FormatTiming(_timingLastGap);
        string prep = !_timingHasPrepDraw ? "unavailable" : FormatTiming(_timingLastPrep);
        string draw = !_timingHasPrepDraw ? "unavailable" : FormatTiming(_timingLastDraw);
        string post = _timingLastPostAt == 0 ? "unavailable" : now - _timingLastPostAt > window ? "stale" : FormatTiming(_timingLastPostWait);
        _timingDiagnosticsText = $"Host draws {rate} · gap {gap} · prep {prep} · draw {draw} · post wait {post} · as of {DateTimeOffset.Now:HH:mm:ss}";
    }

    private (double? Rate, bool IsLowerBound) GetTimingDrawRate(long now)
    {
        long window = Stopwatch.Frequency * 2;
        int count = 0;
        long[] draws = _timingDraws!;
        for (int i = 0; i < _timingDrawCount; i++)
        {
            long at = draws[i];
            if (at != 0 && now - at <= window) count++;
        }
        bool capped = _timingDrawCount == draws.Length && now - draws[_timingDrawNext] <= window;
        double? rate = _timingStartedAt == 0 || now - _timingStartedAt < window ? null : count / 2d;
        return (rate, rate.HasValue && capped);
    }

    private static string FormatTiming(long ticks) => $"{ticks * 1000d / Stopwatch.Frequency:0.0} ms";
    internal void OnGeometryChanged()
    {
        using var operation = EnterOperation();
        if (_state != UiWindowState.Open || _native is null) return;
        UiFrameSnapshot? previousFrame = _geometry?.Frame;
        long previousInputGeometryRevision = _interactionGeometryRevision;
        bool geometryChanged = ApplyGeometry(_native.ReadGeometry(), out bool diagnosticsChanged);
        bool frameChanged = previousFrame != _geometry?.Frame;
        if (_geometry is not null) UpdateCoordinator(_geometry.Public.ContentBounds);
        ObserveMenuBarState();
        if (_state == UiWindowState.Open && _interactionGeometryRevision != previousInputGeometryRevision &&
            _coordinator is not null && _geometry is not null)
        {
            if (ActiveMenuSession is { IsModal: true } activeMenu)
                activeMenu.Observe(CreateMenuOperationContext(MenuInvocation.Pointer, 0, 0, activeMenu));
            else if (_dropDownSession is { IsModal: true } dropDown)
            {
                long captureGeneration = _nativePointerCaptureGeneration;
                dropDown.Observe(CreateDropDownOperationContext());
                RetireInactiveDropDownSession(dropDown, captureGeneration);
            }
            else if (_datePickerSession is { IsModal: true } datePicker)
                datePicker.Observe(CreateDatePickerOperationContext(datePicker));
        }
        else if (_state == UiWindowState.Open && _geometry is null) CancelMenuInput(restoreFocus: false);
        UpdateContinuousRendering();
        TryAuthoredAutofocus();
        if (_state == UiWindowState.Open && (geometryChanged || frameChanged || diagnosticsChanged)) _native?.Invalidate();
        if (_state == UiWindowState.Open && geometryChanged) Invoke(_geometryChanged);
    }
    internal void OnNativeDrawableChanged(bool drawable)
    {
        if (!drawable) CancelMiddleClickGesture();
        if (_binding is not IUiCanvasContentBinding canvasBinding) return;
        bool wasDrawable = canvasBinding.IsDrawable;
        canvasBinding.SetDrawable(drawable && _state == UiWindowState.Open);
        if (drawable && !wasDrawable && _state == UiWindowState.Open) _native?.Invalidate();
    }
    internal void ProcessSystemTextSettingsChange()
    {
        using var operation = EnterOperation();
        if (_state != UiWindowState.Open || _renderSession is not { } renderSession) return;

        if (!renderSession.ProcessSystemTextSettingsChange()) return;
        _coordinator?.InvalidateTextGeometry();
        _statusBarCoordinator?.InvalidateTextGeometry();
        _menuSession?.Controls?.InvalidateTextGeometry();
        _menuSession?.ChildControls?.InvalidateTextGeometry();
        _menuBarSession?.Controls?.InvalidateTextGeometry();
        _menuBarSession?.ChildControls?.InvalidateTextGeometry();
        _dropDownSession?.Controls?.InvalidateTextGeometry();
        _datePickerSession?.Controls?.InvalidateTextGeometry();
        RetireToolTipAttempt();

        if (_geometry is { } geometry)
        {
            UpdateCoordinator(geometry.Public.ContentBounds);
            if (_statusBarCoordinator is { } statusBar && geometry.StatusBarThickness > 0)
            {
                LogicalBounds band = geometry.StatusBarBounds;
                statusBar.Update(new LogicalBounds(0, 0, band.Width, band.Height));
            }
            ObserveMenuBarState();
            if (ActiveMenuSession is { IsModal: true } activeMenu)
                activeMenu.Observe(CreateMenuOperationContext(MenuInvocation.Pointer, 0, 0, activeMenu));
            else if (_dropDownSession is { IsModal: true } dropDown)
                dropDown.Observe(CreateDropDownOperationContext());
            else if (_datePickerSession is { IsModal: true } datePicker)
                datePicker.Observe(CreateDatePickerOperationContext(datePicker));
        }
        _native?.Invalidate();
    }

    private bool ApplyGeometry(UiGeometrySnapshot? geometry, out bool diagnosticsChanged)
    {
        UiGeometrySnapshot? previousGeometry = _geometry;
        if (geometry is not null && (geometry.Public.ContentBounds.X != 0 || geometry.Public.ContentBounds.Y != 0 ||
            !double.IsFinite(geometry.Public.Scale) || geometry.Public.Scale <= 0))
            throw new InvalidOperationException("Native geometry must use an origin of zero and a positive finite scale.");
        if (RefreshCaptionLayoutPolicy()) _native?.CaptionLayoutChanged(_captionLayoutGeneration);
        if (geometry?.Frame is { } frame)
        {
            IReadOnlyList<StyleSheet> sheets = EffectiveFrameStyleSheets;
            _frameThemeSampler ??= new FrameThemeSampler();
            geometry = geometry with { Frame = frame with
            {
                Palette = _frameThemeSampler.Sample(sheets, frame.Kind, frame.Active, frame.HoveredButton,
                    frame.PressedButton, geometry.Public.ContentBounds.Width, geometry.Public.ContentBounds.Height, _captionLayout,
                    frame.Maximised),
                Icon = _creationOptions.DecodedIcon
            } };
            if (_native is { } native && geometry.Frame is { } sampledFrame &&
                sampledFrame.Palette is { } palette && palette.SurfacePart is { } surfacePart)
            {
                double radius = native.ResolveFrameCornerRadius(surfacePart.Radius);
                if (radius != surfacePart.Radius)
                {
                    geometry = geometry with { Frame = sampledFrame with
                    {
                        Palette = palette with { SurfacePart = surfacePart with { Radius = radius } }
                    } };
                }
            }
        }
        if (geometry is not null && (_creationOptions.ShowDiagnostics || _creationOptions.ShowTimingDiagnostics ||
            _statusBar is not null || geometry.DiagnosticsFooter is not null || geometry.StatusBarHeight != 0))
        {
            bool showFooter = _creationOptions.ShowDiagnostics || _creationOptions.ShowTimingDiagnostics;
            bool showTiming = _creationOptions.ShowTimingDiagnostics;
            double footerHeight = showFooter
                ? Math.Min(showTiming ? UiDiagnosticsOverlayFrame.TimingReservedHeight : UiDiagnosticsOverlayFrame.ReservedHeight,
                    geometry.Public.ContentBounds.Height)
                : 0;
            double statusBarHeight = _statusBar is null || _statusBarEdge is UiStatusBarEdge.Left or UiStatusBarEdge.Right ? 0 :
                Math.Min(_statusBarThickness ?? StatusBar.LayoutMetrics.BandExtent, Math.Max(0, geometry.Public.ContentBounds.Height - footerHeight));
            double statusBarWidth = _statusBar is null || _statusBarEdge is UiStatusBarEdge.Top or UiStatusBarEdge.Bottom ? 0 :
                Math.Min(_statusBarThickness ?? StatusBar.LayoutMetrics.BandExtent, Math.Max(0, geometry.Public.ContentBounds.Width));
            bool statusBarAtTop = statusBarHeight > 0 && _statusBarEdge == UiStatusBarEdge.Top;
            bool statusBarAtLeft = statusBarWidth > 0 && _statusBarEdge == UiStatusBarEdge.Left;
            bool statusBarAtRight = statusBarWidth > 0 && _statusBarEdge == UiStatusBarEdge.Right;
            UiDiagnosticsFooter? footer = showFooter ? CreateDiagnosticsFooter(showTiming, footerHeight) : null;
            geometry = geometry with
            {
                Public = geometry.Public with
                {
                    ContentBounds = new LogicalBounds(geometry.Public.ContentBounds.X, geometry.Public.ContentBounds.Y,
                        Math.Max(0, geometry.Public.ContentBounds.Width - statusBarWidth),
                        Math.Max(0, geometry.Public.ContentBounds.Height - footerHeight - statusBarHeight))
                },
                DiagnosticsFooter = footer,
                StatusBarHeight = statusBarHeight,
                StatusBarAtTop = statusBarAtTop,
                StatusBarWidth = statusBarWidth,
                StatusBarAtLeft = statusBarAtLeft,
                StatusBarAtRight = statusBarAtRight,
                ContentOffsetX = geometry.ContentOffsetX + (statusBarAtLeft ? statusBarWidth : 0),
                ContentOffsetY = geometry.ContentOffsetY + (statusBarAtTop ? statusBarHeight : 0)
            };
        }
        diagnosticsChanged = DiagnosticsFooterChanged(previousGeometry?.DiagnosticsFooter, geometry?.DiagnosticsFooter);
        if (InteractionGeometryChanged(previousGeometry, geometry))
        {
            RetireToolTipAttempt(dismissCurrentTarget: true, diagnosticReason: "retired:geometry-change");
            _interactionGeometryRevision++;
        }
        bool scaleChanged = geometry is { } nextGeometry && previousGeometry?.Public.Scale != nextGeometry.Public.Scale;
        double previousTopInset = previousGeometry?.StatusBarTopInset ?? 0;
        double nextTopInset = geometry?.StatusBarTopInset ?? 0;
        bool topInsetChanged = previousGeometry is not null && previousTopInset != nextTopInset;
        double previousLeftInset = previousGeometry?.StatusBarLeftInset ?? 0;
        double nextLeftInset = geometry?.StatusBarLeftInset ?? 0;
        bool leftInsetChanged = previousGeometry is not null && previousLeftInset != nextLeftInset;
        bool statusBarChanged = previousGeometry is not null &&
            (previousGeometry.StatusBarHeight != (geometry?.StatusBarHeight ?? 0) ||
             previousGeometry.StatusBarWidth != (geometry?.StatusBarWidth ?? 0) ||
             previousGeometry.StatusBarAtTop != (geometry?.StatusBarAtTop ?? false) ||
             previousGeometry.StatusBarAtLeft != (geometry?.StatusBarAtLeft ?? false) ||
             previousGeometry.StatusBarAtRight != (geometry?.StatusBarAtRight ?? false));
        bool geometryChanged = previousGeometry?.Public != geometry?.Public ||
            previousGeometry?.StatusBarHeight != geometry?.StatusBarHeight ||
            previousGeometry?.StatusBarWidth != geometry?.StatusBarWidth ||
            previousGeometry?.StatusBarAtTop != geometry?.StatusBarAtTop ||
            previousGeometry?.StatusBarAtLeft != geometry?.StatusBarAtLeft ||
            previousGeometry?.StatusBarAtRight != geometry?.StatusBarAtRight ||
            previousGeometry?.ContentOffsetX != geometry?.ContentOffsetX ||
            previousGeometry?.ContentOffsetY != geometry?.ContentOffsetY;
        _geometry = geometry;
        if (topInsetChanged || leftInsetChanged || statusBarChanged)
        {
            try { _coordinator?.CancelHostedPointerInput(); }
            catch (Exception error) { _context.CaptureFailure(error); }
            CancelMiddleClickGesture();
        }
        if (scaleChanged && _renderSession?.TextGeometryDependsOnScale == true)
        {
            _coordinator?.InvalidateScaleDependentTextGeometry();
            _statusBarCoordinator?.InvalidateScaleDependentTextGeometry();
        }
        if (geometryChanged) _native?.NotifyAccessibilityChanged();
        _native?.ApplyFrameWindowRegion(geometry);
        return geometryChanged;
    }

    private UiDiagnosticsFooter CreateDiagnosticsFooter(bool showTiming, double height) => new(
        _native?.DiagnosticPlatform ?? "unknown",
        string.IsNullOrWhiteSpace(_rendering.Factory.DiagnosticsName) ? "unknown" : _rendering.Factory.DiagnosticsName,
        ResolveDiagnosticsTheme(Content.Root.ThemeStyleSheets),
        _native?.DiagnosticFrameStatus ?? "pending",
        height,
        _native?.DiagnosticResizeStatus ?? "pending",
        Timing: showTiming ? TimingDiagnosticsText ?? "Timing: unavailable" : null);

    private static bool DiagnosticsFooterChanged(UiDiagnosticsFooter? previous, UiDiagnosticsFooter? next) =>
        previous?.Platform != next?.Platform || previous?.Renderer != next?.Renderer ||
        previous?.Theme != next?.Theme || previous?.Frame != next?.Frame || previous?.Resize != next?.Resize ||
        previous?.Height != next?.Height;

    private static string ResolveDiagnosticsTheme(IReadOnlyList<StyleSheet> sheets)
    {
        if (sheets.Count == 0) return "default";
        var knownIdentities = new HashSet<string>(StringComparer.Ordinal);
        bool hasCustom = false;
        foreach (StyleSheet sheet in sheets)
        {
            string? identity = SuppliedThemes.GetIdentityName(sheet);
            if (identity is null) hasCustom = true;
            else knownIdentities.Add(identity);
        }
        if (hasCustom) return "custom/unknown";
        return knownIdentities.Count switch { 0 => "unknown", 1 => knownIdentities.Single(), _ => "mixed/custom" };
    }
    private static bool InteractionGeometryChanged(UiGeometrySnapshot? previous, UiGeometrySnapshot? next) =>
        previous?.Public.ContentBounds != next?.Public.ContentBounds || previous?.Public.Scale != next?.Public.Scale ||
        previous?.StatusBarHeight != next?.StatusBarHeight ||
        previous?.StatusBarWidth != next?.StatusBarWidth ||
        previous?.PixelWidth != next?.PixelWidth || previous?.PixelHeight != next?.PixelHeight ||
        previous?.ContentOffsetX != next?.ContentOffsetX || previous?.ContentOffsetY != next?.ContentOffsetY ||
        previous?.Frame?.CaptionLayout != next?.Frame?.CaptionLayout;
    private void UpdateCoordinator(LogicalBounds bounds)
    {
        UpdatePromptViewport(bounds.Height);
        ControlCoordinator? coordinator = _coordinator;
        MessageDialogPreparation? preparation = _content.MessageDialogPreparation;
        (double Width, double Height)? nextMinimum = null;
        bool prepared = false;
        StyleSheet[]? preparedThemes = null;
        StyleSheet[]? preparedAuthors = null;
        if (coordinator is not null && preparation is not null)
        {
            preparedThemes = Content.Root.ThemeStyleSheets.ToArray();
            preparedAuthors = Content.Root.StyleSheets.ToArray();
            if (preparation.NeedsPreparation(bounds, preparedThemes, preparedAuthors))
            {
                preparation.ReleaseDerivedAllocation();
                coordinator.ResolveStylesForViewport(bounds);
                nextMinimum = preparation.Prepare(Content.Root, bounds);
                prepared = true;
            }
        }
        coordinator?.Update(bounds, Content.Arrange);
        if (prepared) preparation!.MarkPrepared(bounds, preparedThemes!, preparedAuthors!);
        if (nextMinimum is { } minimum) UpdateWindowMinimumContentSize(minimum.Width, minimum.Height);
        ApplyPendingWindowMinimumContentSize();
        RefreshFormDefaultCue();
    }

    private void UpdateWindowMinimumContentSize(double width, double height)
    {
        if (_minimumContentWidth == width && _minimumContentHeight == height) return;
        UiWindowOptions.ValidateMinimumContentSize(_creationOptions with
        { MinimumContentWidth = width, MinimumContentHeight = height });
        double? effectiveWidth = AddReservation(width,
            _statusBarEdge is UiStatusBarEdge.Left or UiStatusBarEdge.Right ? _statusBarThickness : null,
            nameof(UiWindowOptions.MinimumContentWidth));
        double? effectiveHeight = AddReservation(height,
            _statusBarEdge is UiStatusBarEdge.Top or UiStatusBarEdge.Bottom ? _statusBarThickness : null,
            nameof(UiWindowOptions.MinimumContentHeight));
        _native?.ValidateWindowMinimumContentSize(effectiveWidth, effectiveHeight);
        if (_minimumContentWidth == width && _minimumContentHeight == height) return;
        _minimumContentWidth = width;
        _minimumContentHeight = height;
        _windowMinimumChangePending = true;
    }

    private void ApplyPendingWindowMinimumContentSize()
    {
        if (_applyingWindowMinimumChange)
        {
            _windowMinimumChangePending = true;
            return;
        }
        if (!_windowMinimumChangePending || _native is null) return;
        _windowMinimumChangePending = false;
        _applyingWindowMinimumChange = true;
        try { _native.PrepareWindowMinimumContentSizeChange(); }
        catch
        {
            _windowMinimumChangePending = true;
            throw;
        }
        finally { _applyingWindowMinimumChange = false; }
    }
    internal void OnCloseRequest()
    {
        CancelMiddleClickGesture();
        using var operation = EnterOperation();
        if (_state != UiWindowState.Open) return;
        if (_checkingClose) { _closeIntent = true; return; }
        _context.RequestCloseGroup(this);
    }
    internal bool CheckCloseRequest()
    {
        using var operation = EnterOperation();
        if (_state != UiWindowState.Open) return true;
        _checkingClose = true; _closeIntent = false;
        var args = new CancelEventArgs();
        bool completed = Invoke(_closeRequested, args);
        _checkingClose = false;
        return completed && !args.Cancel && !_closeIntent && _state == UiWindowState.Open;
    }
    /// <summary>Requests the normal close sequence, including <see cref="CloseRequested"/> veto handling.</summary>
    public void RequestClose() { VerifyOpen(); OnCloseRequest(); }
    internal void PublishApprovedClose()
    {
        if (_state != UiWindowState.Open) return;
        _state = UiWindowState.Closing;
        RetireFileDropRegistration();
        if (_fileBrowserMount is { } fileBrowserMount) RetireFileBrowserMount(fileBrowserMount);
        _ownerModalRestoreFocus = null;
        _ownerModalRestoreAttachment = 0;
        _ownerModalRestorePending = false;
        _ownerModalRestorePreserveCurrentFocus = false;
        StopTestingHost();
        PromptOwnerRetiring();
        CancelPendingClipboardRead();
        StopActiveFrameCapture();
        if (_binding is IUiCanvasContentBinding canvasBinding) canvasBinding.SealWake();
        _posts?.Stop();
    }
    internal void CancelApprovedClose()
    {
        if (_state != UiWindowState.Closing) return;
        StopInteractions();
        _coordinator?.CancelTransitions();
        _native?.SetContinuousRendering(false);
        _cleanupPending = true;
    }
    internal void RaiseClosing()
    {
        using var operation = EnterOperation();
        if (_state != UiWindowState.Closing || _closingNotificationRaised || _raisingClosing) return;
        _raisingClosing = true;
        try { Invoke(_closing); }
        finally { _raisingClosing = false; _closingNotificationRaised = true; }
    }
    internal void FinishApprovedClose()
    {
        if (_state != UiWindowState.Closing) return;
        _finishApprovedClose = true;
        _cleanupPending = true;
        TryCleanupAfterChildrenRetire();
    }
    internal void TryCleanupAfterChildrenRetire()
    {
        if (_operationDepth == 0 && _cleanupPending && _finishApprovedClose && _closingNotificationRaised && _ownedWindows.Count == 0)
            Cleanup();
    }
    private void Cleanup()
    {
        if (_retiring || _context.IsRetained) return;
        PromptOwnerRetiring();
        StopActiveFrameCapture();
        _retiring = true;
        _cleanupPending = false;
        Exception? failure = null;
        IUiNativeWindow? native = _native;
        UiRetirementResult retirement;
        if (_renderSession is { } renderSession)
        {
            native?.HideForRetirement();
            if (_context.IsRetained) return;
            retirement = renderSession.Retire();
        }
        else retirement = new(UiRetirementState.Retired);
        if (retirement.State == UiRetirementState.Retained)
        {
            _context.RetainUntilProcessExit(this, retirement.Error);
            return;
        }
        if (_context.IsRetained) return;
        failure = retirement.Error;
        RetireStatusBarBand(ref failure);
        DisposeInteractions(ref failure);
        try { DisposePromptContent(); } catch (Exception error) { failure = Combine(failure, error); }
        _coordinator?.CancelTransitions();
        try { _coordinator?.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
        if (_context.IsRetained) return;
        if (Content.Root.OwnerThreadId.HasValue)
            try { Content.Root.Detach(); } catch (Exception error) { failure = Combine(failure, error); }
        if (_context.IsRetained) return;
        if (Content.Root.OwnerThreadId.HasValue)
        {
            _context.RetainUntilProcessExit(this, failure ?? new InvalidOperationException("Window content remained attached during retirement."));
            return;
        }
        if (!Content.Root.OwnerThreadId.HasValue)
        {
            _coordinator = null;
            if (_rootRegistered) { PreviewRootRegistry.Unregister(Content.Root, _rendering); _rootRegistered = false; }
            try { _renderSession?.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
            finally { _renderSession = null; }
        }
        _binding.ReleaseReservation();
        RetireForm(ref failure);
        if (_context.IsRetained) return;
        bool captureTestingRetirement = false;
        OwnerModalTestingRole retirementRole = default;
        long retirementRevision = 0;
        UiNativeTarget retirementTarget = default;
        if (native is not null && Owner is { } owner && owner._testingHost is not null &&
            owner.TryGetOwnerModalTestingChild(out UiWindow reservedChild, out retirementRole, out retirementRevision) &&
            ReferenceEquals(reservedChild, this))
        {
            retirementTarget = native.Target;
            captureTestingRetirement = retirementTarget.Kind == UiNativeTargetKind.Win32 && retirementTarget.Window != 0;
        }
        try { native?.Destroy(); } catch (Exception error) { failure = Combine(failure, error); } finally { _native = null; }
        if (native is not null &&
            GubbTestHost.Connection.IsVerifiedWin32Retirement(retirementTarget, native.Target,
                failure is null, exactStartedOwnerReservation: captureTestingRetirement))
            _verifiedOwnerModalTestingRetirement = (retirementRole, retirementRevision, retirementTarget.Window);
        _state = UiWindowState.Closed;
        _context.WindowClosed(this);
        try { _fileBrowserIcons?.WindowClosed(); } catch (Exception error) { failure = Combine(failure, error); }
        Invoke(_closed);
        _context.WindowRetired(this, failure is null && _context.CapturedFailure is null);
        if (failure is not null)
        {
            if (native is not null) native.CaptureCallbackError(failure);
            else _context.CaptureFailure(failure);
        }
        if (failure is null && _context.CapturedFailure is null && !_context.IsRetained &&
            !_context.FormOpeningCancelled && IsOpeningNonModalForm && _state == UiWindowState.Closed &&
            !_context.ContainsWindow(this))
            _closedCleanlyDuringOpening = true;
    }
    internal void AbortOpen()
    {
        if (_state == UiWindowState.Open) _state = UiWindowState.Closing;
        RetireFileDropRegistration();
        StopTestingHost();
        PromptOwnerRetiring();
        StopActiveFrameCapture();
        StopInteractions();
        if (_context.IsRetained || _retiring) return;
        _coordinator?.CancelTransitions();
        if (_state == UiWindowState.Closed && _coordinator is null && _renderSession is null && _native is null)
        {
            Exception? retirementFailure = null;
            RetireStatusBarBand(ref retirementFailure);
            if (_rootRegistered) { PreviewRootRegistry.Unregister(Content.Root, _rendering); _rootRegistered = false; }
            _binding.ReleaseReservation();
            try { _fileBrowserIcons?.WindowClosed(); }
            catch (Exception error) { retirementFailure = Combine(retirementFailure, error); }
            RetireForm(ref retirementFailure);
            _abortOpenCleanupComplete = true;
            if (retirementFailure is not null) ExceptionDispatchInfo.Capture(retirementFailure).Throw();
            return;
        }
        _retiring = true;
        using var operation = EnterOperation();
        if (_state == UiWindowState.Open) _state = UiWindowState.Closing;
        CancelPendingClipboardRead();
        _posts?.Stop();
        if (_binding is IUiCanvasContentBinding canvasBinding) canvasBinding.SealWake();
        Exception? failure = null;
        UiRetirementResult retirement = _renderSession?.Retire() ?? new(UiRetirementState.Retired);
        if (retirement.State == UiRetirementState.Retained)
        {
            _context.RetainUntilProcessExit(this, retirement.Error);
            return;
        }
        if (_context.IsRetained) return;
        failure = retirement.Error;
        RetireStatusBarBand(ref failure);
        DisposeInteractions(ref failure);
        try { DisposePromptContent(); } catch (Exception error) { failure = Combine(failure, error); }
        _coordinator?.CancelTransitions();
        try { _coordinator?.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
        if (_context.IsRetained) return;
        if (Content.Root.OwnerThreadId.HasValue)
            try { Content.Root.Detach(); } catch (Exception error) { failure = Combine(failure, error); }
        if (_context.IsRetained) return;
        if (!Content.Root.OwnerThreadId.HasValue)
        {
            _coordinator = null;
            if (_rootRegistered) { PreviewRootRegistry.Unregister(Content.Root, _rendering); _rootRegistered = false; }
            try { _renderSession?.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
            _renderSession = null;
        }
        if (Content.Root.OwnerThreadId.HasValue)
        {
            _context.RetainUntilProcessExit(this, failure ?? new InvalidOperationException("Window content remained attached during failed-open cleanup."));
            return;
        }
        if (_rootRegistered) { PreviewRootRegistry.Unregister(Content.Root, _rendering); _rootRegistered = false; }
        _binding.ReleaseReservation();
        RetireForm(ref failure);
        if (_context.IsRetained) return;
        bool nativeDestroyFailed = false;
        try { _native?.Destroy(); }
        catch (Exception error) { failure = Combine(failure, error); nativeDestroyFailed = true; }
        try { _fileBrowserIcons?.WindowClosed(); }
        catch (Exception error) { failure = Combine(failure, error); }
        _native = null;
        if (!nativeDestroyFailed) _abortOpenCleanupComplete = true;
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }
    private void Changed()
    {
        RefreshAfterContentChange();
    }
    private void Changed(UiNode origin, UiChangeKind kind)
    {
        ControlCoordinator? coordinator = _coordinator;
        UiGeometrySnapshot? geometry = _geometry;
        bool deferPaint = kind == UiChangeKind.State && _collectingStatePaintDeferral &&
            coordinator is not null && geometry is not null && CanDeferStatePaintSurface(geometry);
        if (deferPaint)
            _collectedStatePaint = new(coordinator!, geometry!, _native!, _native!.Target, coordinator!.VisualSerial);
        RefreshAfterContentChange(deferPaint);
    }
    private void RefreshAfterContentChange(bool deferPaint = false)
    {
        UpdateStatusBarStyleSheets();
        bool captionLayoutChanged = _state == UiWindowState.Open && RefreshCaptionLayoutPolicy();
        if (_state == UiWindowState.Open)
        {
            if (captionLayoutChanged) _native?.CaptionLayoutChanged(_captionLayoutGeneration);
            _native?.NotifyAccessibilityChanged();
            if (!deferPaint) _native?.Invalidate();
        }
    }
    private void StopFrameCapture(UiFrameCapture capture)
    {
        if (ReferenceEquals(_activeFrameCapture, capture)) _activeFrameCapture = null;
    }
    private void StopActiveFrameCapture()
    {
        UiFrameCapture? capture = _activeFrameCapture;
        if (capture is not null) capture.Stop();
    }
    internal void RetainForContext()
    {
        if (_ownerModalReservation is { } modal) ClearOwnerModalReservation(modal, restoreFocus: false);
        if (_state == UiWindowState.Open) _state = UiWindowState.Closing;
        RetireFileDropRegistration();
        StopTestingHost();
        StopActiveFrameCapture();
        if (_binding is IUiCanvasContentBinding canvasBinding) canvasBinding.SealWake();
        PromptOwnerRetiring();
        StopInteractions();
        _coordinator?.CancelTransitions();
        CancelPendingClipboardRead();
        _posts?.Stop();
        NotifyNativeClosing();
        _native?.SetContinuousRendering(false);
    }
    private void StopInteractions()
    {
        _interactionsStopped = true;
        try { _coordinator?.CancelHostedPointerInput(); } catch (Exception error) { _context.CaptureFailure(error); }
        StopNumericRepeat();
        try { _dragDrop.Close(); } catch (Exception error) { _context.CaptureFailure(error); }
        StopToolTipInteractions();
        InvalidateMenuRegistration();
        _menuSession?.CancelActions();
        _menuBarSession?.CancelActions();
        StopFunctionKeys();
        if (!_context.IsRetained)
        {
            try { CancelDropDownInput(restoreFocus: false); }
            catch (Exception error) { _context.CaptureFailure(error); }
        }
        if (!_context.IsRetained && ActiveMenuSession is { IsModal: true } activeMenu)
            try { ReleaseOwnedPopupPointerCapture(activeMenu); }
            catch (Exception error) { _context.CaptureFailure(error); }
    }
    private void DisposeInteractions(ref Exception? failure)
    {
        StopInteractions();
        DisposeToolTipOverlay(ref failure);
        try { _menuSession?.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
        _menuSession = null;
        try { _menuBarSession?.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
        _menuBarSession = null;
        DropDownListSession? dropDown = _dropDownSession;
        DropDownOpenRequest? request = dropDown?.Request;
        if (_context.IsRetained && request is not null) request.Cancelled = null;
        else try { request?.Cancel(); } catch (Exception error) { failure = Combine(failure, error); }
        try { dropDown?.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
        try { request?.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
        _dropDownSession = null;
        _dropDownKeyReleaseDebt.Clear();
        DisposeDatePickerInteractions(ref failure);
        try { _frameThemeSampler?.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
        _frameThemeSampler = null;
        try { _captionLayoutResolver?.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
        _captionLayoutResolver = null;
        InvalidateMenuRegistration();
    }
    private void UpdateContinuousRendering()
    {
        Control? control = _binding.ContinuousControl;
        bool hostedControlDemand = control is not null && !control.IsDisposed && control.IsEnabled &&
            control is IUiContinuousRenderControl demand && demand.ContinuousRendering &&
            _coordinator?.IsDrawablePlacement(control) == true;
        bool enabled = _state == UiWindowState.Open && (_coordinator?.HasActiveTransitions == true || hostedControlDemand ||
            _customDrawingNextFrameDemand ||
            HasDrawableStatusBarTransitionDemand() || HasMiddleClickTextAutoScrollDemand() || HasDrawableToolTipTransitionDemand());
        _native?.SetContinuousRendering(enabled);
    }
    internal ControlCoordinator? Coordinator => _coordinator;
    internal void StopPosts() => Posts.Stop();
    internal void HandleInput(Action<ControlCoordinator> action)
    {
        using var trace = UiBenchmarkTrace.Begin(_benchmarkTraceIdentity, "input.dispatch");
        using var operation = EnterOperation();
        if (_state != UiWindowState.Open || _coordinator is null || _geometry is null) return;
        if (_state != UiWindowState.Open) return;
        try
        {
            ControlCoordinator coordinator = _coordinator;
            long focusRevision = coordinator.KeyboardFocusRevision;
            Control? focusedAtInputStart = coordinator.FocusedControlForOwner as Control;
            action(coordinator);
            CancelMiddleClickGestureIfBlocked();
            TryAuthoredAutofocus();
            RefreshFormDefaultCue();
            CompletePendingDropDownRequest(coordinator, focusedAtInputStart, focusRevision);
        }
        catch (Exception error) { if (_native is not null) _native.CaptureCallbackError(error); else _context.CaptureFailure(error); }
    }
    internal bool DispatchUndoRedo(bool redo)
    {
        Verify();
        using var operation = EnterOperation();
        if (_state != UiWindowState.Open || IsOwnerModalInputBlocked) return false;
        if (_coordinator?.HasReadOnlyTextFocus == true) return true;
        EventHandler? handlers = redo ? _redoRequested : _undoRequested;
        if (handlers is null) return false;
        Invoke(handlers);
        return true;
    }
    internal void RunPosted(Action callback)
    {
        using var trace = UiBenchmarkTrace.Begin(_benchmarkTraceIdentity, "post.apply");
        using var operation = EnterOperation();
        callback();
        _context.ThrowIfCallbackFailed();
    }
    internal void CaptureNativeFailure(Exception error) => _context.CaptureFailure(error);
    internal void ThrowIfCallbackFailed() => _context.ThrowIfCallbackFailed();
    private bool Invoke(EventHandler? handlers)
    {
        if (handlers is null) return true;
        UiWindowState expected = _state;
        foreach (EventHandler handler in handlers.GetInvocationList())
            if (!Invoke(() => handler(this, EventArgs.Empty)) || _state != expected) return false;
        return true;
    }
    private bool Invoke(EventHandler<CancelEventArgs>? handlers, CancelEventArgs args)
    {
        if (handlers is null) return true;
        UiWindowState expected = _state;
        foreach (EventHandler<CancelEventArgs> handler in handlers.GetInvocationList())
            if (!Invoke(() => handler(this, args)) || _state != expected) return false;
        return true;
    }
    private bool Invoke(EventHandler<UiMiddleClickEventArgs>? handlers, UiMiddleClickEventArgs args)
    {
        if (handlers is null) return true;
        UiWindowState expected = _state;
        foreach (EventHandler<UiMiddleClickEventArgs> handler in handlers.GetInvocationList())
            if (!Invoke(() => handler(this, args)) || _state != expected) return false;
        return true;
    }
    private bool Invoke(Action callback)
    {
        using var operation = EnterOperation();
        try { callback(); return true; }
        catch (Exception error) { if (_native is not null) _native.CaptureCallbackError(error); else _context.CaptureFailure(error); return false; }
    }
    private Operation EnterOperation() { BeginNativeOperation(); return new Operation(this); }
    private void LeaveOperation()
    {
        EndNativeOperation();
    }
    internal void BeginNativeOperation() { _operationDepth++; _context.WindowOperationStarted(); }
    internal T GetOpenNativeWindow<T>() where T : class, IUiNativeWindow
    {
        VerifyOpen();
        return _native as T ?? throw new InvalidOperationException("The window is not hosted by the requested native backend.");
    }
    internal void RegisterNativeClosing(Action callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        if (_nativeClosing is not null) throw new InvalidOperationException("A native modal operation is already active for this window.");
        _nativeClosing = callback;
    }
    internal void UnregisterNativeClosing(Action callback)
    {
        if (ReferenceEquals(_nativeClosing, callback)) _nativeClosing = null;
    }
    internal void NotifyNativeClosing()
    {
        Action? callback = _nativeClosing;
        if (callback is null) return;
        try { callback(); }
        catch (Exception error) { _context.CaptureFailure(error); }
    }
    internal void EndNativeOperation()
    {
        _operationDepth--;
        TryCleanupAfterChildrenRetire();
        _context.WindowOperationCompleted();
    }
    internal Operation EnterNativeOperation() => EnterOperation();
    internal readonly struct Operation(UiWindow owner) : IDisposable { public void Dispose() => owner.LeaveOperation(); }
    private static Exception Combine(Exception? first, Exception second) => first is null ? second : ReferenceEquals(first, second) ? first : new AggregateException(first, second);
    private void Verify() { if (_context.IsRetained) throw new InvalidOperationException("The owning UI context was retained after Vulkan completion became unknown."); VerifyOwnerThread(); }
    private void VerifyOwnerThread() { if (_ownerThread != Environment.CurrentManagedThreadId) throw new InvalidOperationException("Window operations are owner-thread-only."); }
    private void VerifyOpen() { Verify(); if (_state != UiWindowState.Open) throw new ObjectDisposedException(nameof(UiWindow)); }
    /// <summary>Force-closes this window and its owned child windows.</summary>
    /// <remarks>This path bypasses <see cref="CloseRequested"/> veto handlers. Call <see cref="RequestClose"/> when the application must be able to approve or cancel the close.</remarks>
    public void Dispose()
    {
        Verify();
        if (_state != UiWindowState.Open) return;
        using var operation = EnterOperation();
        _context.ForceCloseGroup(this);
    }
}

internal interface IUiNativeContext : IDisposable
{
    bool HasPendingCleanup => false;
    void Open(IUiNativeWindowClient window);
    void Run(IUiNativeLoopClient context);
    bool Wake();
    UiSystemAppearance ReadSystemAppearance() => UiSystemAppearance.Unavailable;
    bool TryGetSystemAppearanceChange(out UiSystemAppearance appearance)
    {
        appearance = UiSystemAppearance.Unavailable;
        return false;
    }
    bool TryGetSystemTextSettingsChange() => false;
    void RetainUntilProcessExit();
}
internal interface IUiNativeWindow
{
    WindowPostQueue Posts { get; }
    UiNativeTarget Target { get; }
    bool IsTestingSurfaceVisible => true;
    UiGeometrySnapshot? ReadGeometry();
    string DiagnosticPlatform => Target.Kind == UiNativeTargetKind.Win32 ? "Win32" : "Wayland";
    string DiagnosticFrameStatus => "unreported";
    string DiagnosticResizeStatus => "live";
    void SetTitle(string title);
    void Show();
    void HideForRetirement() { }
    void Invalidate();
    void CaptionLayoutChanged(long generation) { }
    double ResolveFrameCornerRadius(double radius) => radius;
    void ApplyFrameWindowRegion(UiGeometrySnapshot? geometry) { }
    void NotifyAccessibilityChanged() { }
    void NotifyHostedChildGeometryChanged() { }
    void PrepareWindowMinimumContentSizeChange() { }
    void ValidateWindowMinimumContentSize(double? minimumWidth, double? minimumHeight) { }
    void SetContinuousRendering(bool enabled);
    void Destroy();
    void CaptureCallbackError(Exception error);
    UiNativeInputFacts ReadInputFacts() => new(true, true, true, false, false);
    long? ContentPointerMoveMessageSerial => null;
    void EndMenuNativeOwnership() { }
    void SetMenuPointerCapture(bool required) { }
    void ReleaseContentPointerCapture() { }
    void ReleaseHostedPointerCapture() => ReleaseContentPointerCapture();
}
internal interface IUiRenderFactory
{
    string DiagnosticsName => "unknown";
    bool SupportsRasterImages => false;
    UiFrameMode ResolveFrame(UiNativeTargetKind kind, UiFrameMode requested) => requested;
    void Validate(UiNativeTargetKind kind, UiFrameMode frame);
    void ValidateOrdinaryFrame(UiNativeTargetKind kind, UiFrameMode frame) => Validate(kind, frame);
    void ValidatePreview(UiNativeTargetKind kind);
    void ValidatePreviewCompatible(IUiRenderFactory parentFactory, UiNativeTargetKind kind);
    IUiContentBinding PrepareContent(UiRoot root);
    IUiRenderSession Create(UiNativeTarget target, IUiContentBinding binding);
    IUiDirectRenderSession CreateDirect(UiNativeTarget target);
    IUiPreviewRenderSession CreatePreviewSession();
}

internal interface IUiWindowBoundControl { }
internal interface IUiContinuousRenderControl { bool ContinuousRendering { get; } }
internal interface IUiContentBinding
{
    void ValidateAttachment(Control control);
    Control? ContinuousControl { get; }
    void ReleaseReservation();
}
internal interface IUiCanvasContentBinding
{
    void Connect(UiPostHandle posts, Action invalidate);
    void SetSuspend(Action suspend);
    void SetDrawable(bool drawable);
    bool IsDrawable { get; }
    void SealWake();
    void Suspend();
}
internal interface IVulkanCanvasSession { void SuspendCanvas(); }
internal interface IUiRetainedFailure { Exception Failure { get; } }
internal sealed class UiRetainedFailureException(Exception failure) : Exception(
    "Vulkan initialisation retained dependent resources because completion could not be established.", failure), IUiRetainedFailure
{
    public Exception Failure => this;
}

internal enum UiRetirementState { Retired, Retained }
internal readonly record struct UiRetirementResult(UiRetirementState State, Exception? Error = null);

internal interface IUiPreviewRenderSession : IDisposable
{
    PlainTextPreparer? PrepareText { get; }
    InlineTextPreparer? PrepareInline { get; }
    TextEditorGeometryPreparer? PrepareEditor { get; }
    TextBoxGeometryPreparer? PrepareTextBox { get; }
    TextContentMeasurer? MeasureText { get; }
    InlineTextMaxContentMeasurer? MeasureInlineMaxContent { get; }
    InlineTextIntrinsicMeasurer? MeasureInlineIntrinsic { get; }
}
internal interface IUiRenderSession : IDisposable
{
    bool ReplacesWholeSurfaceIndependentlyOfPaintClip => false;
    bool TextGeometryDependsOnScale => false;
    bool ProcessSystemTextSettingsChange() => false;
    PlainTextPreparer? PrepareText { get; }
    InlineTextPreparer? PrepareInline { get; }
    TextEditorGeometryPreparer? PrepareEditor { get; }
    IReadOnlyList<string> GetSupportedTextEditorFontFamilies() => Array.AsReadOnly(Array.Empty<string>());
    bool TryPrepareTextEditorFontFamily(string singleFamilyRequest, double fontSize, FontWeight weight,
        bool needsBold, out string? error)
    {
        error = "The current renderer does not provide a TextEditor font-family picker.";
        return false;
    }
    TextBoxGeometryPreparer? PrepareTextBox { get; }
    TextContentMeasurer? MeasureText { get; }
    InlineTextMaxContentMeasurer? MeasureInlineMaxContent { get; }
    InlineTextIntrinsicMeasurer? MeasureInlineIntrinsic { get; }
    bool Draw(ICapturedDrawingFrame frame, ICapturedDrawingFrame? overlay, UiGeometrySnapshot geometry, UiNativePaintTarget? paintTarget);
    UiRetirementResult Retire();
}
internal interface IUiDirectDrawing
{
    void Draw(Gubb.Drawing.IControlDrawingContext drawing, LogicalBounds viewport);
}
internal interface IUiDirectRenderSession : IDisposable
{
    bool Draw(IUiDirectDrawing content, UiGeometrySnapshot geometry, UiNativePaintTarget? paintTarget);
    UiRetirementResult Retire();
}
internal sealed class WindowPostQueue
{
    private readonly object _gate = new(); private readonly Queue<Action> _callbacks = new();
    private Func<bool>? _wake;
    private readonly int? _traceIdentity;
    private bool _stopped, _wakePending;
    private Action<long, long>? _timingObserver;
    private long _lastTimingSample;
    private bool _timingSampleOutstanding;
    private readonly int _ownerThread = Environment.CurrentManagedThreadId;
    internal WindowPostQueue(Func<bool> wake, int? traceIdentity = null) { _wake = wake; _traceIdentity = traceIdentity; }
    internal bool HasPending { get { lock (_gate) return _callbacks.Count != 0; } }
    internal void SetTimingObserver(Action<long, long> observer) { lock (_gate) _timingObserver = observer; }
    internal bool TryPost(Action action)
    {
        using var trace = UiBenchmarkTrace.Begin(_traceIdentity, "post.enqueue");
        ArgumentNullException.ThrowIfNull(action);
        lock (_gate)
        {
            if (_stopped) return false;
            if (_callbacks.Count == 0 && !_wakePending)
            {
                if (_wake is null || !_wake()) return false;
                _wakePending = true;
            }
            if (_timingObserver is { } observer && !_timingSampleOutstanding &&
                (_lastTimingSample == 0 || Stopwatch.GetTimestamp() - _lastTimingSample >= Stopwatch.Frequency / 10))
            {
                long enqueued = Stopwatch.GetTimestamp();
                _lastTimingSample = enqueued;
                _timingSampleOutstanding = true;
                _callbacks.Enqueue(() =>
                {
                    long started = Stopwatch.GetTimestamp();
                    lock (_gate) _timingSampleOutstanding = false;
                    observer(started - enqueued, started);
                    action();
                });
            }
            else _callbacks.Enqueue(action);
            return true;
        }
    }
    internal void RunBatch(Action<Action> execute)
    {
        using var trace = UiBenchmarkTrace.Begin(_traceIdentity, "post.drain");
        if (Environment.CurrentManagedThreadId != _ownerThread)
            throw new InvalidOperationException("Posted work must be run on the owner thread.");
        int batchCount;
        lock (_gate)
        {
            if (_stopped) return;
            batchCount = Math.Min(16, _callbacks.Count);
        }
        for (int i = 0; i < batchCount; i++)
        {
            Action? action;
            lock (_gate)
            {
                if (_stopped || _callbacks.Count == 0) return;
                action = _callbacks.Dequeue();
            }
            try { execute(action); }
            catch { Stop(); throw; }
        }
    }
    internal void AcknowledgeWake(Action drain)
    {
        lock (_gate)
        {
            if (_stopped) return;
            _wakePending = false;
        }
        drain();
        lock (_gate)
        {
            if (_stopped || _callbacks.Count == 0 || _wakePending) return;
            if (_wake is not null && _wake()) { _wakePending = true; return; }
            _stopped = true;
            _callbacks.Clear();
            _wake = null;
            _timingSampleOutstanding = false;
            _timingObserver = null;
            throw new InvalidOperationException("The native window could not queue remaining posted work.");
        }
    }
    internal void Stop() { lock (_gate) { _stopped = true; _callbacks.Clear(); _wake = null; _wakePending = false; _timingSampleOutstanding = false; _timingObserver = null; } }
}
