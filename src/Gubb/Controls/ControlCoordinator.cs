using Gubb.Drawing;
using Gubb.Diagnostics;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using System.Diagnostics;

namespace Gubb.Controls;

internal readonly record struct PointerClickInfo(uint Timestamp, uint TimeLimitMilliseconds, double RadiusX, double RadiusY);

internal sealed class ControlCoordinator : IDisposable
{
    private sealed class LayoutPreparationDeferredException : Exception { }
    private sealed record PointerGestureCapture(Control Owner, long Identity);
    private sealed class PlainTextCacheOwner(PlainTextPreparer? prepareProvider, TextContentMeasurer? measureProvider)
    {
        private const int MaximumCachedPlainTextLength = 4_096;
        private const int MaximumCachedFontFamilyLength = 256;
        private const int MaximumPreparedTextCacheTextLength = 256;
        private const int MaximumPreparedTextCacheLines = 64;
        private const int MaximumPreparedTextCacheGlyphsPerEntry = 1_024;
        private const int MaximumPreparedTextCacheWeight = 16_384;
        private const int MaximumPreparedTextCacheEntries = 512;
        private const int MaximumMeasuredTextCacheEntries = 512;
        private readonly record struct PreparedTextKey(string Text, string? FontFamily, long FontSizeBits, long AvailableWidthBits,
            FontWeight Weight, TextSpacing Spacing);
        private readonly record struct MeasuredTextKey(string Text, string? FontFamily, long FontSizeBits, bool Wrap,
            FontWeight Weight, bool IncludeBaseline, TextSpacing Spacing);
        private readonly Dictionary<PreparedTextKey, LinkedListNode<(PreparedTextKey Key, PreparedTextLayout Layout, int Weight)>> _prepared = [];
        private readonly LinkedList<(PreparedTextKey Key, PreparedTextLayout Layout, int Weight)> _preparedLru = [];
        private readonly Dictionary<MeasuredTextKey, LinkedListNode<(MeasuredTextKey Key, TextContentMetrics Metrics)>> _measured = [];
        private readonly LinkedList<(MeasuredTextKey Key, TextContentMetrics Metrics)> _measuredLru = [];
        private int _preparedWeight;

        internal PreparedTextLayout Prepare(string text, string? fontFamily, double fontSize, double availableWidth,
            FontWeight fontWeight = default, TextSpacing spacing = default)
        {
            PlainTextPreparer provider = prepareProvider!;
            if (text is null || text.Length > MaximumPreparedTextCacheTextLength ||
                fontFamily is { Length: > MaximumCachedFontFamilyLength })
                return provider(text!, fontFamily, fontSize, availableWidth, fontWeight, spacing);

            var key = new PreparedTextKey(text, fontFamily, BitConverter.DoubleToInt64Bits(fontSize),
                BitConverter.DoubleToInt64Bits(availableWidth), fontWeight, spacing);
            if (_prepared.TryGetValue(key, out LinkedListNode<(PreparedTextKey Key, PreparedTextLayout Layout, int Weight)>? cached))
            {
                _preparedLru.Remove(cached);
                _preparedLru.AddFirst(cached);
                return cached.Value.Layout;
            }

            PreparedTextLayout? prepared = provider(text, fontFamily, fontSize, availableWidth, fontWeight, spacing);
            if (prepared is not null &&
                BitConverter.DoubleToInt64Bits(prepared.FontSize) == BitConverter.DoubleToInt64Bits(fontSize) &&
                BitConverter.DoubleToInt64Bits(prepared.Width) == BitConverter.DoubleToInt64Bits(availableWidth) &&
                TryGetPreparedTextCacheWeight(prepared, out int cacheWeight) && cacheWeight <= MaximumPreparedTextCacheWeight)
            {
                while (_prepared.Count >= MaximumPreparedTextCacheEntries || _preparedWeight > MaximumPreparedTextCacheWeight - cacheWeight)
                {
                    LinkedListNode<(PreparedTextKey Key, PreparedTextLayout Layout, int Weight)> oldest = _preparedLru.Last!;
                    _preparedLru.RemoveLast();
                    _prepared.Remove(oldest.Value.Key);
                    _preparedWeight -= oldest.Value.Weight;
                }
                var node = _preparedLru.AddFirst((key, prepared, cacheWeight));
                _prepared.Add(key, node);
                _preparedWeight += cacheWeight;
            }
            return prepared!;
        }

        internal TextContentMetrics Measure(string text, string? fontFamily, double fontSize, bool wrap,
            FontWeight weight, object? fontFamilyRequestIdentity, bool includeBaseline, TextSpacing spacing = default)
        {
            TextContentMeasurer provider = measureProvider!;
            // An explicit assignment must reach the provider even when matching style metrics are cached.
            if (fontFamilyRequestIdentity is not null)
                return provider(text, fontFamily, fontSize, wrap, weight, fontFamilyRequestIdentity, includeBaseline, spacing);

            if (text is null || text.Length > MaximumCachedPlainTextLength ||
                fontFamily is { Length: > MaximumCachedFontFamilyLength })
                return provider(text!, fontFamily, fontSize, wrap, weight, includeBaseline: includeBaseline, spacing: spacing);

            var key = new MeasuredTextKey(text, fontFamily, BitConverter.DoubleToInt64Bits(fontSize), wrap,
                weight, includeBaseline, spacing);
            if (_measured.TryGetValue(key, out LinkedListNode<(MeasuredTextKey Key, TextContentMetrics Metrics)>? cached))
            {
                _measuredLru.Remove(cached);
                _measuredLru.AddFirst(cached);
                return cached.Value.Metrics;
            }

            TextContentMetrics metrics = provider(text, fontFamily, fontSize, wrap, weight,
                includeBaseline: includeBaseline, spacing: spacing);
            var node = _measuredLru.AddFirst((key, metrics));
            _measured.Add(key, node);
            if (_measured.Count > MaximumMeasuredTextCacheEntries)
            {
                LinkedListNode<(MeasuredTextKey Key, TextContentMetrics Metrics)> oldest = _measuredLru.Last!;
                _measuredLru.RemoveLast();
                _measured.Remove(oldest.Value.Key);
            }
            return metrics;
        }

        private static bool TryGetPreparedTextCacheWeight(PreparedTextLayout layout, out int weight)
        {
            weight = 0;
            if (layout.Lines.Count > MaximumPreparedTextCacheLines) return false;
            int glyphCount = 0;
            foreach (PreparedTextLine line in layout.Lines)
            {
                if (line.Glyphs.Count > MaximumPreparedTextCacheGlyphsPerEntry - glyphCount) return false;
                glyphCount += line.Glyphs.Count;
            }
            weight = Math.Max(1, layout.Lines.Count + glyphCount);
            return true;
        }

        internal void Clear()
        {
            _prepared.Clear();
            _preparedLru.Clear();
            _preparedWeight = 0;
            _measured.Clear();
            _measuredLru.Clear();
        }
    }
    private sealed class RootMembershipIndex(UiElement[] elements, Control[] controls,
        (UiElement Owner, long Attachment)[] pendingInputOwners, UiElement[] layoutPreparationOwners,
        long rootAttachment)
    {
        internal UiElement[] Elements { get; } = elements;
        internal Control[] Controls { get; } = controls;
        internal (UiElement Owner, long Attachment)[] PendingInputOwners { get; } = pendingInputOwners;
        internal UiElement[] LayoutPreparationOwners { get; } = layoutPreparationOwners;
        internal long RootAttachment { get; } = rootAttachment;
        internal HashSet<UiElement> Members { get; } = new(elements, ReferenceEqualityComparer.Instance);
    }

    private readonly UiRoot _root;
    private readonly RootPresentationTransitions _presentationTransitions;
    private int? _traceIdentity;
    private readonly bool _ownsRoot;
    private readonly bool _usesBlockLayout;
    // Detached overlays resolve CSS against their owner viewport while layout uses their fitted bounds.
    private readonly LogicalBounds? _styleViewport;
    private readonly bool _deferredManualLayout;
    private readonly Action _changed;
    private readonly Action<UiNode, UiChangeKind>? _classifiedChanged;
    private long _visualSerial;
    private int _previousPresentationDrawOrderCapacity;
    private CaretDamageCandidate? _caretDamageCandidate;
    internal long VisualSerial => _visualSerial;
    private readonly Action? _releaseContentPointerCapture;
    private readonly Action _freshBlockUpdate;
    private readonly PlainTextPreparer? _prepareText;
    private readonly PlainTextCacheOwner? _plainTextCache;
    private readonly InlineTextPreparer? _prepareInline;
    private readonly TextEditorGeometryPreparer? _prepareEditor;
    private readonly TextBoxGeometryPreparer? _prepareTextBox;
    private readonly TextContentMeasurer? _measureText;
    internal TextContentMeasurer? MeasureTextForOwner => _measureText;
    private readonly InlineTextMaxContentMeasurer? _measureInlineMaxContent;
    private readonly InlineTextIntrinsicMeasurer? _measureInlineIntrinsic;
    private BlockLayoutResult? _completedBlockLayout;
    private readonly int _ownerThreadId;
    internal Func<Control, bool>? FocusAdmission { get; set; }
    private readonly StyleResolver _styleResolver = new();
    private UiElement? _activeLayoutPreparationOwner;
    private List<UiElement.LocalStyleMutationBatch>? _pendingLocalGeometryBatches;
    private UiElement.LocalGeometryStyleNotification? _pendingLocalGeometryPair;
    private bool _pendingLocalGeometryStyleValid;
    private UiChangeKind _pendingLocalGeometryStyleReasons;
    private int _pendingLocalGeometryNotificationCount;
    private long _pendingLocalGeometryChangeVersion;
    private long _pendingLocalGeometryModelRevision;
    private long _pendingLocalGeometryRootAttachment;
    private bool _processingClassifiedChange;
    private long _hoverRevision;
    private readonly List<ControlPlacement> _manualPlacements = [];
    private IReadOnlyList<ControlPlacement> _placements = Array.Empty<ControlPlacement>();
    private IReadOnlySet<Control>? _blockPlacementMembers;
    private UiElement[] _elements = [];
    private Control[] _controls = [];
    private (UiElement Owner, long Attachment)[] _pendingInputOwners = [];
    private RootMembershipIndex? _rootMembershipIndex;
    private HashSet<Control> _committedVisibleControls = new(ReferenceEqualityComparer.Instance);
    private HashSet<Control>? _candidateVisibleControls;
    private Func<LogicalBounds, IReadOnlyList<ControlPlacement>>? _layout;
    private LogicalBounds _viewport;
    private Control? _spaceTarget;
    private Control? _focusedControl;
    private UiElement? _activePhysicalPointerOwner;
    private object? _activePhysicalPointerToken;
    private long _primaryPointerPressSequence;
    private UiElement? _logicalFocusOwner;
    private long _focusedAttachmentVersion;
    private TabView? ActiveTabTransferTarget => _activeControl is Button button &&
        button.GetOwnedButtonPressOwner() is TabView owner ? owner.GetTransferTargetForDrawing(button) : null;
    private long _explicitFocusRequestSerial;
    private PendingFocusRepair? _pendingFocusRepair;
    private long _keyboardFocusRevision;
    private PopupOpenRequest? _popupKeyboardFocusSuspension;
    private long _inputRevision;
    private long _clipboardReadSerial;
    private UiElement? _activeControl;
    private long _activeAttachmentVersion;
    private DisableRevisionStamp? _activeDisableRevisionStamp;
    private Control? _wordClickCandidateOwner;
    private PointerGestureCapture? _activePointerGestureCapture;
    private Button? _activeButton;
    private long? _activeInputPressIdentity;
    private InputPressRootStamp _activeInputPressRootStamp;
    private Button.MenuBarPressReceipt? ActiveMenuBarPress => _activeButton?.CurrentMenuBarPressReceipt;
    private Action<NumericRepeatPress, bool>? _numericRepeatChanged;
    internal readonly record struct DisableRevisionStamp((UiElement Element, long Revision, long AttachmentVersion)[] Entries)
    {
        internal bool IsCurrent => Entries.All(entry => entry.Element.DisableRevision == entry.Revision &&
            entry.Element.AttachmentVersion == entry.AttachmentVersion);
    }
    internal readonly record struct TextCommandRootAdmission(Control Target, long FocusRevision, long InputRevision,
        long InteractionGeneration, long AttachmentVersion, DisableRevisionStamp? OwnedDisableStamp,
        DisableRevisionStamp TargetDisableStamp, bool Clipboard, EditorKey Key, Control? ExpectedEditor);
    internal readonly record struct PhysicalPointerCaptureState(long PressSequence, long InputRevision,
        long FocusRevision, long InteractionGeneration, long TargetAttachment,
        DisableRevisionStamp? DisableStamp, DisableRevisionStamp OwnerDisableStamp);
    internal readonly record struct OwnedPointerInputState(ControlCoordinator Coordinator, UiElement Owner,
        object Token, Control Target, long TargetAttachment, InputOwner InputOwner, Control? Focus,
        long FocusAttachment, bool KeyboardFocused, long FocusRevision, long InputRevision,
        long InteractionGeneration, long PressSequence);
    internal readonly record struct OwnedPointerInputRetirement(OwnedPointerInputState Before,
        long InputRevision, long InteractionGeneration);
    internal readonly record struct OwnedControlInputRetirement(Control Target, InputOwner Owner,
        long TargetAttachment, long InputRevision, long FocusRevision, long InteractionGeneration);
    internal readonly record struct InputPressReleaseState(InputOwner Owner, long Attachment,
        long FocusRevision, InputPressRootStamp RootStamp, DisableRevisionStamp? DisableStamp);
    internal readonly record struct PointerOwnerGeometry(LogicalBounds Bounds,
        LogicalBounds DrawingBounds, LogicalBounds Clip);
    internal readonly record struct FocusedKeyStamp(Control Focused, long FocusedAttachment, long InputRevision,
        long FocusRevision, long InteractionGeneration, DisableRevisionStamp? DisableStamp);
    internal readonly record struct CollectionPageNavigationStamp(UiElement Owner, long OwnerAttachment,
        Control Focused, long FocusedAttachment, long RootAttachment, long InputRevision, long FocusRevision,
        long InteractionGeneration, DisableRevisionStamp DisableStamp);
    private readonly record struct FocusPathStamp(UiElement Element, UiNode? Parent, long AttachmentVersion, long DisableRevision);
    private sealed record CompositeFocusPart(Control Target, Func<bool> IsCurrent, FocusPathStamp[] Path);
    internal readonly record struct OwnedInputAdmission(UiElement Owner, Control Source,
        DisableRevisionStamp OwnerDisableStamp, DisableRevisionStamp SourceDisableStamp,
        long FocusRevision, long InputRevision, long InteractionGeneration, long SourceAttachment);
    private sealed record PendingFocusRepair(UiElement Owner, long OwnerAttachment,
        object Operation, Control Source, long SourceAttachment, MenuInputState Authority);
    private InputOwner _inputOwner;
    private long _interactionGeneration;
    private long _menuOperationSerial;
    private Button? _menuBarHeader;
    private HashSet<Button> _menuBarHeaders = new(ReferenceEqualityComparer.Instance);
    private long _menuBarRegistrationId;
    private bool _keyboardFocused;
    private bool _modelDirty = true;
    private bool _updating;
    private bool _processingTreeContinuations;
    private bool _stateMutation;
    private bool _stateChanged;
    private bool _pointerInside;
    private double _pointerX, _pointerY;
    private bool _disposed;
    private bool _completingPointerClick;
    private bool _semanticInvocation;
    private bool _hasViewport;
    private bool _hasHostViewport;
    private UiChangeKind _blockInvalidation = UiChangeKind.Unknown;
    private long _blockChangeVersion;
    private HashSet<UiElement>? _pendingStyleStateElements;
    private readonly record struct PendingLocalLabelChange(Label Label, UiText Text,
        long LabelAttachment, long TextAttachment, long RootAttachment);
    private Dictionary<Label, PendingLocalLabelChange>? _pendingLocalLabelChanges;
    private long _pendingLocalLabelChangeVersion;
    private long _localLabelPrepareCount;
    private long _localLabelFallbackCount;
    private long _placementReplacementCount;
    private long _visibilityCandidateRefreshCount;
    private long _fullBlockCalculationCount;
    private long _localLabelPrepareTicks;
    private long _fullBlockCalculationTicks;
    private PopupOpenRequest? _queuedPopupOpenRequest;
    private UiDragDrop? _dragDrop;
    private IControlPointerGestureTarget? _hostedPointerTarget;
    private Control? _hostedPointerControl;
    private long _hostedPointerAttachment;
    private long _hostedPointerGeneration;
    private int _hostedPointerCallbackDepth;
    private IControlPointerGestureTarget? _pendingHostedPointerCancellation;

    private Action TrackVisualChange(Action changed) => () =>
    {
        _visualSerial = unchecked(_visualSerial + 1);
        changed();
    };

    internal ControlCoordinator(IReadOnlyList<ControlPlacement> placements, Control? spaceTarget, Action changed,
        UiRoot? root = null, TextEditorGeometryPreparer? prepareEditor = null)
    {
        ArgumentNullException.ThrowIfNull(placements);
        ArgumentNullException.ThrowIfNull(changed);
        if (spaceTarget is not null and not (Button or ToggleButton or LinkLabel or CustomControl or CheckBox or RadioButton)) throw new ArgumentException("The Space target must be an activatable control.", nameof(spaceTarget));

        _ownerThreadId = Environment.CurrentManagedThreadId;
        _changed = TrackVisualChange(changed);
        _prepareEditor = prepareEditor;
        _freshBlockUpdate = UpdateBlockLayoutFromRoot;
        _ownsRoot = root is null;
        _root = root ?? new UiRoot();
        _presentationTransitions = new RootPresentationTransitions(_root);
        var initialControls = new Control[placements.Count];
        ValidatePlacements(placements, initialControls);
        var foundTarget = spaceTarget is null || initialControls.Any(control => ReferenceEquals(control, spaceTarget));
        if (!foundTarget) throw new ArgumentException("The Space target must be in the placements.", nameof(spaceTarget));

        if (_ownsRoot)
        {
            foreach (var control in initialControls)
                if (control.IsAttached || control.Parent is not null)
                    throw new InvalidOperationException("Legacy placements require unattached controls with no existing parent.");
            foreach (var control in initialControls) _root.AddChild(control);
            _spaceTarget = spaceTarget;
        }
        else if (spaceTarget is not null)
        {
            throw new ArgumentException("A styled UI root does not use a fixed Space target.", nameof(spaceTarget));
        }
        if (!_ownsRoot && _root.OwnerThreadId.HasValue)
            throw new InvalidOperationException("The supplied UI root is already attached to another host.");

        try
        {
            _root.AttachWithChangeDetails(OnRootChangedFromOrigin);
            RefreshTree();
            _placements = _manualPlacements;
            _manualPlacements.AddRange(placements);
            EnsurePlacementsBelongToTree(_placements, CurrentTreeMembers());
            ResolveStyles();
            _committedVisibleControls = CaptureVisibleControls();
            _modelDirty = false;
        }
        catch
        {
            if (_root.OwnerThreadId.HasValue) _root.Detach();
            if (_ownsRoot)
                foreach (var child in _root.Children.ToArray()) _root.RemoveChild(child);
            throw;
        }
    }

    internal ControlCoordinator(UiRoot root, Action changed, PlainTextPreparer? prepareText = null,
        InlineTextPreparer? prepareInline = null, TextEditorGeometryPreparer? prepareEditor = null,
        TextContentMeasurer? measureText = null, InlineTextMaxContentMeasurer? measureInlineMaxContent = null,
        InlineTextIntrinsicMeasurer? measureInlineIntrinsic = null, TextBoxGeometryPreparer? prepareTextBox = null,
        Action? releaseContentPointerCapture = null, Action<UiNode, UiChangeKind>? classifiedChanged = null,
        LogicalBounds? styleViewport = null)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(changed);
        if (root.OwnerThreadId.HasValue)
            throw new InvalidOperationException("The supplied UI root is already attached to another host.");

        _ownerThreadId = Environment.CurrentManagedThreadId;
        _changed = TrackVisualChange(changed);
        _classifiedChanged = classifiedChanged;
        _releaseContentPointerCapture = releaseContentPointerCapture;
        _styleViewport = styleViewport;
        _freshBlockUpdate = UpdateBlockLayoutFromRoot;
        _plainTextCache = prepareText is null && measureText is null ? null : new PlainTextCacheOwner(prepareText, measureText);
        _prepareText = prepareText is null ? null : _plainTextCache!.Prepare;
        _prepareInline = prepareInline;
        _prepareEditor = prepareEditor;
        _prepareTextBox = prepareTextBox;
        _measureText = measureText is null ? null : _plainTextCache!.Measure;
        _measureInlineMaxContent = measureInlineMaxContent;
        _measureInlineIntrinsic = measureInlineIntrinsic;
        _usesBlockLayout = true;
        _root = root;
        _presentationTransitions = new RootPresentationTransitions(_root);
        try
        {
            _root.AttachWithChangeDetails(OnRootChangedFromOrigin);
            RefreshTree();
            _root.BindSharedLayout(_freshBlockUpdate, _styleResolver, _styleViewport);
            ResolveStyles();
            _committedVisibleControls = CaptureVisibleControls();
            _modelDirty = true;
        }
        catch
        {
            _root.UnbindSharedLayout(_freshBlockUpdate, _styleResolver);
            if (_root.OwnerThreadId.HasValue) _root.Detach();
            throw;
        }
    }

    internal ControlCoordinator(UiRoot root, Func<LogicalBounds, IReadOnlyList<ControlPlacement>> arrange,
        Action changed, TextEditorGeometryPreparer? prepareEditor = null, TextBoxGeometryPreparer? prepareTextBox = null,
        Action? releaseContentPointerCapture = null, TextContentMeasurer? measureText = null,
        Action<UiNode, UiChangeKind>? classifiedChanged = null)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(arrange);
        ArgumentNullException.ThrowIfNull(changed);
        if (root.OwnerThreadId.HasValue)
            throw new InvalidOperationException("The supplied UI root is already attached to another host.");

        _ownerThreadId = Environment.CurrentManagedThreadId;
        _changed = TrackVisualChange(changed);
        _classifiedChanged = classifiedChanged;
        _releaseContentPointerCapture = releaseContentPointerCapture;
        _freshBlockUpdate = UpdateBlockLayoutFromRoot;
        _prepareEditor = prepareEditor;
        _prepareTextBox = prepareTextBox;
        _plainTextCache = measureText is null ? null : new PlainTextCacheOwner(null, measureText);
        _measureText = measureText is null ? null : _plainTextCache!.Measure;
        _root = root;
        _presentationTransitions = new RootPresentationTransitions(_root);
        _layout = arrange;
        _placements = _manualPlacements;
        _deferredManualLayout = true;
        _modelDirty = true;
        try
        {
            _root.AttachWithChangeDetails(OnRootChangedFromOrigin);
            RefreshTree();
            ResolveStyles();
            _committedVisibleControls = CaptureVisibleControls();
        }
        catch
        {
            if (_root.OwnerThreadId.HasValue) _root.Detach();
            throw;
        }
    }

    internal bool HasMouseInteraction
    {
        get
        {
            VerifyOwnerThread(); ThrowIfDisposed();
            if (_dragDrop?.HasInteraction == true) return true;
            if (_inputOwner == InputOwner.Mouse && _activeDisableRevisionStamp is { IsCurrent: false }) return false;
            if (_activePhysicalPointerOwner is { } lifecycleOwner &&
                _activePhysicalPointerToken is { } lifecycleToken &&
                lifecycleOwner.OwnsPointerOperationLifecycleToken(lifecycleToken))
                return _inputOwner == InputOwner.Mouse && lifecycleOwner.ReconcileOwnedPointerOperation(lifecycleToken, candidate: null,
                    afterLayout: false, validatePointerOwnerGeometry: false, root: this);
            if (_inputOwner == InputOwner.Mouse && _activePhysicalPointerOwner is { } pointerOwner &&
                _activePhysicalPointerToken is { } pointerToken && pointerOwner.OwnsPointerOperationToken(pointerToken))
                return pointerOwner.IsOwnedPointerOperationCurrent(pointerToken, this, requireCurrentGeometry: false);
            return _inputOwner == InputOwner.Mouse && _activeControl is { } activeTarget &&
                IsCurrentOrdinaryPressTarget(activeTarget, _activeAttachmentVersion, _activeDisableRevisionStamp);
        }
    }

    internal bool HasInputInteraction
    {
        get { VerifyOwnerThread(); if (_disposed) return false; EnsureCurrent(); return !_disposed && (_inputOwner != InputOwner.None || _dragDrop?.HasInputOperation == true); }
    }

    internal bool HasInputOwner
    {
        get { VerifyOwnerThread(); return !_disposed && (_inputOwner != InputOwner.None || _dragDrop?.HasInputOperation == true); }
    }

    internal long ContentRevision => _modelRevision;
    internal bool UsesBlockLayout => _usesBlockLayout;
    internal int OwnerThreadId => _ownerThreadId;
    internal Control? CurrentFocusedControl => _focusedControl;
    internal int CurrentInputOwner => (int)_inputOwner;
    internal bool HasNoInputOwner => _inputOwner == InputOwner.None;
    internal bool IsTabViewInRoot(TabView tabs) => !_disposed && !tabs.IsDisposed && tabs.OwnerThreadId == _ownerThreadId &&
        IsInRoot(tabs) && _elements.Contains(tabs, ReferenceEqualityComparer.Instance);

    internal bool IsTabHeaderRevealProcessingReady => !_disposed && !_updating && !_modelDirty && !_stateChanged &&
        _usesBlockLayout && _completedBlockLayout is not null;

    internal bool TryGetCompletedTabHeaderRevealLayout(out BlockLayoutResult layout)
    {
        if (IsTabHeaderRevealProcessingReady && _completedBlockLayout is { } completed)
        {
            layout = completed;
            return true;
        }
        layout = null!;
        return false;
    }

    internal bool IsTabHeaderFocusTargetCurrent(Button header) => !_disposed && !header.IsDisposed &&
        HasPlacement(header) && IsEnabled(header);

    internal void FocusTabHeaderSelection(TabView owner, TabView.HeaderSelectionRequest request, Button header)
    {
        if (!_disposed && ReferenceEquals(request.Owner, owner) && ReferenceEquals(request.Coordinator, this))
            SetFocusedControl(header, targetAuthority: () => owner.IsCurrentHeaderSelectionRequestStructure(request));
    }

    internal bool IsCurrentTabHeaderSelectionRequestRoot(TabView.HeaderSelectionRequest request) =>
        !_disposed && ReferenceEquals(request.Coordinator, this) && ReferenceEquals(request.Root, _root) &&
        !request.Owner.IsDisposed && !request.Header.IsDisposed && !request.Root.IsDisposed &&
        request.Owner.OwnerThreadId == _ownerThreadId && request.Header.OwnerThreadId == _ownerThreadId &&
        request.Root.OwnerThreadId == _ownerThreadId && !request.Root.HasDetachingNodeInSubtree() &&
        request.Root.AttachmentVersion == request.RootAttachment && IsInRoot(request.Owner) &&
        _elements.Contains(request.Owner, ReferenceEqualityComparer.Instance) &&
        IsTypeAheadAncestryCurrent(request.Ancestry) &&
        TypeAheadAncestorsEligible(request.Owner) && TypeAheadAncestorsEligible(request.Header) &&
        (request.PriorFocus is null || !request.PriorFocus.IsDisposed && request.PriorFocus.IsAttached &&
         request.PriorFocus.AttachmentVersion == request.PriorFocusAttachment);

    internal bool IsCurrentTabHeaderSelectionFocusBaseline(TabView.HeaderSelectionRequest request) =>
        ReferenceEquals(_focusedControl, request.PriorFocus) && _keyboardFocusRevision == request.KeyboardFocusRevision &&
        _keyboardFocused == request.KeyboardFocused && _inputRevision == request.InputRevision &&
        (int)_inputOwner == request.InputOwner && _interactionGeneration == request.InteractionGeneration;

    internal bool IsCurrentFocusOwnerState(Control? focus, long focusAttachment, long focusRevision,
        bool keyboardFocused, long inputRevision, int inputOwner, long interactionGeneration) =>
        ReferenceEquals(_focusedControl, focus) && (focus is null || !focus.IsDisposed && focus.IsAttached &&
            focus.AttachmentVersion == focusAttachment) && _keyboardFocusRevision == focusRevision &&
        _keyboardFocused == keyboardFocused && _inputRevision == inputRevision &&
        (int)_inputOwner == inputOwner && _interactionGeneration == interactionGeneration;

    internal bool IsCurrentFocusOwnerBaseline(long focusRevision, bool keyboardFocused, long inputRevision,
        int inputOwner, long interactionGeneration) => _keyboardFocusRevision == focusRevision &&
        _keyboardFocused == keyboardFocused && _inputRevision == inputRevision && (int)_inputOwner == inputOwner &&
        _interactionGeneration == interactionGeneration;
    internal void BindDragDrop(UiDragDrop service)
    {
        VerifyOwnerThread(); ArgumentNullException.ThrowIfNull(service);
        if (_dragDrop is not null) throw new InvalidOperationException("Drag and drop is already bound to this coordinator.");
        _dragDrop = service; service.Bind(this, _measureText, _prepareTextBox);
    }
    internal void SetBenchmarkTraceIdentity(int identity) => _traceIdentity = identity;

    internal bool IsDragElementInRoot(UiElement element) => !_disposed && !element.IsDisposed &&
        !element.IsDetaching && element.OwnerThreadId == _ownerThreadId && IsInRoot(element);

    internal bool HasCompletedDragLayout => !_disposed && !_updating && !_modelDirty && !_stateChanged &&
        (!_usesBlockLayout || _completedBlockLayout is not null);

    internal bool IsDragRegistrationEligible(UiElement element, out LogicalBounds bounds)
    {
        VerifyOwnerThread(); bounds = default;
        if (!IsDragElementInRoot(element)) return false;
        EnsureCurrent();
        if (!IsCurrentDragElementEligible(element)) return false;
        if (_usesBlockLayout)
        {
            if (_completedBlockLayout is not { } layout ||
                !TryGetProjectedGeometry(layout, element, out LayoutBox box, out _)) return false;
            bounds = box.BorderBox;
            return true;
        }
        if (element is not Control control) return false;
        int placement = _manualPlacements.FindIndex(item => ReferenceEquals(item.Control, control));
        if (placement < 0) return false;
        bounds = _manualPlacements[placement].Bounds;
        return true;
    }

    private bool IsCurrentDragElementEligible(UiElement element)
    {
        if (!IsDragElementInRoot(element)) return false;
        for (UiElement? current = element; current is not null; current = current.Parent)
        {
            if (current.IsDisposed || current.IsDetaching || !current.IsEnabled || !IsVisible(current)) return false;
            if (ReferenceEquals(current, _root)) break;
        }
        return true;
    }

    internal bool TryGetDragElementGeometry(UiElement element, double x, double y, out LogicalBounds bounds)
    {
        VerifyOwnerThread(); bounds = default;
        if (_disposed || !IsDragElementInRoot(element)) return false;
        EnsureCurrent();
        if (_disposed || !IsDragElementInRoot(element)) return false;
        LogicalBounds clip;
        if (_usesBlockLayout)
        {
            if (_completedBlockLayout is not { } layout ||
                !TryGetProjectedGeometry(layout, element, out LayoutBox box, out clip)) return false;
            bounds = box.BorderBox;
        }
        else
        {
            if (element is not Control control) return false;
            int index = _manualPlacements.FindIndex(item => ReferenceEquals(item.Control, control));
            if (index < 0) return false;
            bounds = _manualPlacements[index].Bounds; clip = _manualPlacements[index].Clip;
        }
        double left = Math.Max(bounds.X, Math.Max(clip.X, _viewport.X));
        double top = Math.Max(bounds.Y, Math.Max(clip.Y, _viewport.Y));
        double right = Math.Min(bounds.Right, Math.Min(clip.Right, _viewport.Right));
        double bottom = Math.Min(bounds.Bottom, Math.Min(clip.Bottom, _viewport.Bottom));
        return right > left && bottom > top && (!double.IsFinite(x) ||
            x >= left && x < right && y >= top && y < bottom);
    }

    internal bool TryResolveDragElement(double x, double y, out UiElement? element, out LogicalBounds bounds, out LogicalBounds clip)
    {
        VerifyOwnerThread(); element = null; bounds = default; clip = default;
        if (_disposed || !double.IsFinite(x) || !double.IsFinite(y)) return false;
        EnsureCurrent();
        if (_disposed || !_viewport.Contains(x, y)) return false;
        if (_usesBlockLayout)
        {
            if (_completedBlockLayout is not { } layout) return false;
            IReadOnlyList<UiElement> drawOrder = GetCurrentDrawOrder(layout);
            for (int i = drawOrder.Count - 1; i >= 0; i--)
            {
                UiElement candidate = drawOrder[i];
                if (UiElement.IsPassiveInputDescendant(candidate) ||
                    !TryGetProjectedGeometry(layout, candidate, out LayoutBox box, out LogicalBounds candidateClip) ||
                    !box.BorderBox.Contains(x, y) || !candidateClip.Contains(x, y) ||
                    !IsCurrentDragElementEligible(candidate)) continue;
                element = candidate; bounds = box.BorderBox; clip = candidateClip; return true;
            }
        }
        else
        {
            for (int i = _placements.Count - 1; i >= 0; i--)
            {
                ControlPlacement placement = _placements[i];
                Control candidate = placement.Control;
                if (UiElement.IsPassiveInputDescendant(candidate) || !placement.Bounds.Contains(x, y) || !placement.Clip.Contains(x, y) ||
                    !IsCurrentDragElementEligible(candidate)) continue;
                element = candidate; bounds = placement.Bounds; clip = placement.Clip; return true;
            }
        }
        return false;
    }

    internal bool TryDescribe(Button button, out ButtonDescription description)
    {
        VerifyOwnerThread();
        description = default;
        if (_disposed || button is null || button.IsDisposed || button.OwnerThreadId != _ownerThreadId) return false;
        EnsureCurrent();
        if (_disposed || button.IsDisposed || button.OwnerThreadId != _ownerThreadId) return false;
        long attachmentVersion = button.AttachmentVersion;
        if (!button.IsAttached || !IsInRoot(button) || !_controls.Contains(button, ReferenceEqualityComparer.Instance) ||
            !HasPlacement(button) || button.AttachmentVersion != attachmentVersion) return false;
        bool enabled = IsEnabled(button);
        bool canInvoke = enabled && button.IsCollectionPartActivatable && !button.IsPressed && _inputOwner == InputOwner.None && !_semanticInvocation;
        description = new ButtonDescription(ButtonSemanticRole.Button, button.SemanticName, enabled, canInvoke);
        return true;
    }

    internal bool TryInvoke(Button button, long? expectedInteractionGeneration = null, Func<bool>? lastAdmission = null)
    {
        VerifyOwnerThread();
        if (_disposed || IsTabPageMutationInProgress() || button is null || button.IsDisposed || button.OwnerThreadId != _ownerThreadId) return false;
        object? ownerAdmission = button.CaptureInputPressAdmission(this, pointer: true, x: null, y: null,
            shift: false, control: false, alt: false, super: false);
        bool OwnerAdmissionCurrent() => button.IsInputPressAdmissionCurrent(ownerAdmission, this, afterFocus: false);
        EnsureCurrent();
        if (!OwnerAdmissionCurrent() || !button.IsCollectionPartActivatable || !IsCurrentButtonForSemantics(button, out long attachmentVersion) || _semanticInvocation ||
            _inputOwner != InputOwner.None || button.IsPressed ||
            expectedInteractionGeneration is long expected && _interactionGeneration != expected) return false;

        _semanticInvocation = true;
        try
        {
            if (!OwnerAdmissionCurrent() || !IsCurrentButtonForSemantics(button, out long currentVersion) || currentVersion != attachmentVersion ||
                _inputOwner != InputOwner.None || button.IsPressed ||
                expectedInteractionGeneration is long currentExpected && _interactionGeneration != currentExpected) return false;
            if (lastAdmission?.Invoke() == false) return false;
            button.DispatchClick();
            return true;
        }
        finally { _semanticInvocation = false; }
    }

    internal bool TryInvoke(CustomControl custom, long? expectedInteractionGeneration = null, Func<bool>? lastAdmission = null)
    {
        VerifyOwnerThread();
        if (_disposed || IsTabPageMutationInProgress() || custom is null || custom.IsDisposed || custom.OwnerThreadId != _ownerThreadId) return false;
        EnsureCurrent();
        if (_disposed || custom.IsDisposed || custom.OwnerThreadId != _ownerThreadId) return false;
        long attachmentVersion = custom.AttachmentVersion;
        DisableRevisionStamp disable = CaptureDisableRevisionStamp(custom);
        if (!custom.IsAttached || !IsInRoot(custom) || !_controls.Contains(custom, ReferenceEqualityComparer.Instance) ||
            !HasPlacement(custom) || !disable.IsCurrent || custom.AttachmentVersion != attachmentVersion || !IsEnabled(custom) || custom.IsPressed ||
            _semanticInvocation || _inputOwner != InputOwner.None ||
            expectedInteractionGeneration is long expected && _interactionGeneration != expected) return false;

        _semanticInvocation = true;
        try
        {
            EnsureCurrent();
            if (_disposed || !disable.IsCurrent || custom.IsDisposed || custom.OwnerThreadId != _ownerThreadId ||
                custom.AttachmentVersion != attachmentVersion ||
                !custom.IsAttached || !IsInRoot(custom) || !_controls.Contains(custom, ReferenceEqualityComparer.Instance) ||
                !HasPlacement(custom) || !IsEnabled(custom) || custom.IsPressed || _inputOwner != InputOwner.None ||
                expectedInteractionGeneration is long currentExpected && _interactionGeneration != currentExpected ||
                lastAdmission?.Invoke() == false) return false;
            custom.DispatchActivated();
            return true;
        }
        finally { _semanticInvocation = false; }
    }

    internal bool IsMenuBarHeaderEligible(Button button)
    {
        VerifyOwnerThread();
        if (!IsMenuBarHeaderControl(button) || !IsCurrentButtonForSemantics(button, out _)) return false;
        bool eligible = TryGetDisplayPlacement(button, out _, out LogicalBounds clip) && clip.Width > 0 && clip.Height > 0;
        if (eligible && !button.IsMenuBarHeaderRole)
            button.SetMenuBarHeaderStyleState(role: true, open: false);
        return eligible;
    }

    internal bool IsMenuBarHeaderControl(Button button)
    {
        VerifyOwnerThread();
        return !_disposed && _menuBarHeaders.Contains(button) && _menuBarRegistrationId != 0;
    }
    internal bool IsRegisteredMenuBarHeader(Button button, long registrationId)
    {
        VerifyOwnerThread();
        return !_disposed && registrationId > 0 && _menuBarRegistrationId == registrationId &&
            _menuBarHeaders.Contains(button);
    }
    internal bool IsMenuBarRegistrationCleared(long registrationId)
    {
        VerifyOwnerThread();
        return !_disposed && registrationId > 0 && _menuBarRegistrationId == 0;
    }

    internal bool IsCurrentMenuBarPressRetirement(Button button, Button.MenuBarPressReceipt press)
    {
        VerifyOwnerThread();
        return IsMenuBarHeaderControl(button) && _menuBarRegistrationId == press.RegistrationId &&
            _menuOperationSerial == press.OperationSerial && ReferenceEquals(_activeButton, button) &&
            ReferenceEquals(_activeControl, button) && _activeAttachmentVersion == button.AttachmentVersion &&
            IsMenuInputStateCurrent(press.Current);
    }

    internal bool IsCurrentMenuBarPressDispatch(Button button, Button.MenuBarPressReceipt press,
        long attachmentVersion)
    {
        VerifyOwnerThread();
        return !_disposed && _menuOperationSerial == press.OperationSerial &&
            _menuBarRegistrationId == press.RegistrationId && IsMenuBarHeaderControl(button) &&
            button.AttachmentVersion == attachmentVersion;
    }

    internal bool IsMenuBarPressReleaseEligible(Button button, Button.MenuBarPressReceipt press,
        InputOwner inputOwner, long attachmentVersion, double? x, double? y,
        DisableRevisionStamp? disableStamp)
    {
        VerifyOwnerThread();
        if (inputOwner is not (InputOwner.Mouse or InputOwner.Space) || disableStamp?.IsCurrent != true ||
            _menuBarRegistrationId != press.RegistrationId || !IsMenuBarHeaderControl(button) ||
            button.AttachmentVersion != attachmentVersion || !IsEnabled(button)) return false;
        return inputOwner == InputOwner.Mouse
            ? x is double pointerX && y is double pointerY && IsPlacementHit(button, pointerX, pointerY) && IsMenuBarHeaderEligible(button)
            : _keyboardFocused && ReferenceEquals(_focusedControl, button) && _menuOperationSerial == press.OperationSerial;
    }

    internal bool RetireMenuBarPhysicalCapture(Button button, Button.MenuBarPressReceipt press)
    {
        VerifyOwnerThread();
        if (!IsCurrentMenuBarPressRetirement(button, press)) return false;
        _activeButton = null;
        _activeControl = null;
        _activeAttachmentVersion = 0;
        SetInputOwner(InputOwner.None);
        return !_disposed && _inputOwner == InputOwner.None && _activeControl is null && _activeButton is null;
    }

    internal bool IsCompletingMenuBarSpaceActivation(Button button, long registrationId, long operationSerial)
    {
        VerifyOwnerThread();
        return button.IsMenuBarSpaceActivation(registrationId, operationSerial) &&
            _menuOperationSerial == operationSerial && _menuBarRegistrationId == registrationId &&
            IsMenuBarHeaderControl(button);
    }

    internal bool IsOwnedMenuBarSpaceCapture(Button button, long registrationId, long originOperationSerial,
        long originFocusRevision, long originInputRevision, long originInteractionGeneration)
    {
        VerifyOwnerThread();
        Button.MenuBarPressReceipt? ownedPress = button.CurrentMenuBarPressReceipt;
        if (ownedPress is not { } receipt || receipt.RegistrationId != registrationId) return false;
        return IsMenuBarHeaderControl(button) && _menuBarRegistrationId == registrationId &&
            ReferenceEquals(_activeButton, button) && ReferenceEquals(_activeControl, button) &&
            _inputOwner == InputOwner.Space &&
            button.IsOwnedMenuBarSpaceCapture(receipt, registrationId, originOperationSerial, originFocusRevision,
                originInputRevision, originInteractionGeneration) &&
            IsMenuInputStateCurrent(receipt.Current);
    }

    internal bool IsMenuBarHeaderCandidate(Button button)
    {
        VerifyOwnerThread();
        return !_disposed && !button.IsDisposed && button.OwnerThreadId == _ownerThreadId && IsInRoot(button) &&
            button.IsMenuBarHeaderCandidate;
    }

    internal bool SetMenuBarHeader(Button button, long registrationId)
        => SetMenuBarHeaders([button], registrationId);

    internal bool SetMenuBarHeaders(IReadOnlyList<Button> buttons, long registrationId)
    {
        VerifyOwnerThread();
        if (registrationId <= 0 || _menuBarHeader is not null || buttons.Count == 0 ||
            buttons.Any(button => !IsMenuBarHeaderCandidate(button)) ||
            buttons.Distinct(ReferenceEqualityComparer.Instance).Count() != buttons.Count) return false;
        _menuBarHeaders = new HashSet<Button>(buttons, ReferenceEqualityComparer.Instance);
        _menuBarHeader = buttons[0];
        _menuBarRegistrationId = registrationId;
        foreach (Button button in buttons) button.SetMenuBarHeaderStyleState(role: true, open: false);
        return true;
    }

    internal bool SetMenuBarHeaderPopupOpen(Button button, long registrationId, bool open)
    {
        VerifyOwnerThread();
        if (!IsMenuBarHeaderControl(button) || _menuBarRegistrationId != registrationId) return false;
        if (button.IsDisposed) return !open;
        if (open)
        {
            if (!IsMenuBarHeaderEligible(button)) return false;
            button.SetMenuBarHeaderStyleState(role: true, open: true);
        }
        else button.SetMenuBarHeaderStyleState(role: button.IsMenuBarHeaderRole, open: false);
        return true;
    }

    internal bool ClearMenuBarHeader(Button button, long registrationId)
    {
        VerifyOwnerThread();
        if (!IsMenuBarHeaderControl(button) || _menuBarRegistrationId != registrationId) return false;
        Button? activeHeader = _activeButton is Button active && _menuBarHeaders.Contains(active) ? active : null;
        long activeOperationSerial = _menuOperationSerial;
        bool retireCapture = activeHeader?.CaptureMenuBarCancellationContinuation(this, registrationId) == true;
        foreach (Button header in _menuBarHeaders)
            if (!header.IsDisposed) header.SetMenuBarHeaderStyleState(role: false, open: false);
        _menuBarHeaders.Clear();
        _menuBarHeader = null;
        _menuBarRegistrationId = 0;
        if (retireCapture && ReferenceEquals(_activeButton, activeHeader) &&
            _menuOperationSerial == activeOperationSerial) CancelInput();
        return true;
    }

    internal bool AssociateMenuSuspension(MenuSuspension receipt, Button header, long registrationId,
        Func<MenuSuspension, MenuHeaderReconcileRetirement> retire)
    {
        VerifyOwnerThread();
        if (_disposed || _menuSuspensionAssociation is not null ||
            !ReferenceEquals(receipt.Coordinator, this) || receipt.OperationSerial != _menuOperationSerial) return false;
        _menuSuspensionAssociation = new(receipt, header, registrationId, retire);
        return true;
    }

    internal void ClearMenuSuspension(MenuSuspension receipt)
    {
        VerifyOwnerThread();
        if (_menuSuspensionAssociation is { } association && ReferenceEquals(association.Receipt, receipt))
            _menuSuspensionAssociation = null;
    }

    internal bool TakeMenuSuspensionForRetirement(MenuSuspension receipt)
    {
        VerifyOwnerThread();
        if (_menuSuspensionAssociation is not { } association || !ReferenceEquals(association.Receipt, receipt)) return false;
        _menuSuspensionAssociation = null;
        return true;
    }

    internal long ReserveMenuOperation()
    {
        VerifyOwnerThread();
        return unchecked(++_menuOperationSerial);
    }

    internal readonly record struct MenuInputState(ControlCoordinator Coordinator, Control? Focus, long FocusAttachment,
        bool KeyboardFocused, long FocusRevision, long InputRevision, long InteractionGeneration,
        int InputOwnerValue, UiElement? ActiveControl, long ActiveAttachment, long OperationSerial);
    internal enum MenuInputCompletion { Completed, CompletedWithoutTarget, Unavailable, Superseded }
    internal readonly record struct MenuHeaderReconcileRetirement(MenuInputCompletion Completion, bool KeyboardFocused);
    private sealed record MenuSuspensionAssociation(MenuSuspension Receipt, Button Header, long RegistrationId,
        Func<MenuSuspension, MenuHeaderReconcileRetirement> Retire);
    private MenuSuspensionAssociation? _menuSuspensionAssociation;
    internal sealed class MenuSuspension(ControlCoordinator coordinator, MenuInputState original, long operationSerial)
    {
        internal ControlCoordinator Coordinator { get; } = coordinator;
        internal MenuInputState Original { get; } = original;
        internal long OperationSerial { get; } = operationSerial;
        internal MenuInputState LastOwnedState { get; set; } = original;
        internal bool WasSuspended { get; set; }
    }

    internal bool TryTakeMenuBarPointerReturnFocusReceipt(Button header, long registrationId,
        out (Control? Control, long AttachmentVersion) focus)
    {
        VerifyOwnerThread();
        if (_menuBarRegistrationId != registrationId || !IsMenuBarHeaderControl(header) ||
            !header.TryTakeMenuBarPointerReturnFocus(registrationId, _menuOperationSerial, out focus))
        {
            focus = default;
            return false;
        }
        return true;
    }

    internal MenuInputState CaptureMenuInputState()
    {
        VerifyOwnerThread();
        return new(this, _focusedControl, _focusedAttachmentVersion, _keyboardFocused, _keyboardFocusRevision,
            _inputRevision, _interactionGeneration, (int)_inputOwner, _activeControl, _activeAttachmentVersion, _menuOperationSerial);
    }

    internal bool CanBeginDataGridTabReveal(DataGrid grid, MenuInputState revealState) =>
        _keyboardFocused && revealState.KeyboardFocused && IsEnabled(grid);

    internal bool IsCurrentDataGridTabReveal(DataGrid grid, MenuInputState revealState, Control? previousFocus) =>
        !_disposed && _keyboardFocused && revealState.KeyboardFocused && IsMenuInputStateCurrent(revealState) &&
        ReferenceEquals(_focusedControl, previousFocus) && IsEnabled(grid);

    internal bool OwnsRoot => _ownsRoot;

    internal bool IsMenuInputStateCurrent(MenuInputState state)
    {
        VerifyOwnerThread();
        return ReferenceEquals(state.Coordinator, this) && !_disposed && ReferenceEquals(_focusedControl, state.Focus) &&
        _focusedAttachmentVersion == state.FocusAttachment && _keyboardFocused == state.KeyboardFocused &&
        _keyboardFocusRevision == state.FocusRevision && _inputRevision == state.InputRevision &&
        _interactionGeneration == state.InteractionGeneration && (int)_inputOwner == state.InputOwnerValue &&
        ReferenceEquals(_activeControl, state.ActiveControl) && _activeAttachmentVersion == state.ActiveAttachment &&
        _menuOperationSerial == state.OperationSerial;
    }

    private bool IsCurrentButtonForSemantics(Button button, out long attachmentVersion)
    {
        attachmentVersion = button.AttachmentVersion;
        return !_disposed && !button.IsDisposed && button.OwnerThreadId == _ownerThreadId && button.IsAttached &&
            IsInRoot(button) && _controls.Contains(button, ReferenceEqualityComparer.Instance) &&
            IsEnabled(button) && HasPlacement(button) && button.AttachmentVersion == attachmentVersion;
    }

    internal (Control? Control, long AttachmentVersion, long FocusRevision, long InputRevision, long TextBoxRevision,
        DisableRevisionStamp? DisableStamp) CaptureKeyboardFocus(bool includeTextEditorDisableStamp = false)
    {
        VerifyOwnerThread(); if (_disposed) return (null, 0, 0, 0, 0, null); EnsureCurrent();
        if (_disposed) return (null, 0, 0, 0, 0, null);
        Control? control = _focusedControl;
        long textBoxRevision = control is TextBox textBox ? textBox.InputRevision : 0;
        return (control, _focusedAttachmentVersion,
            _keyboardFocusRevision, _inputRevision, textBoxRevision,
            includeTextEditorDisableStamp && control is TextEditor editor
                ? CaptureDisableRevisionStamp(editor)
                : CaptureOwnedEditorDisableRevisionStamp(control));
    }

    internal bool AcceptsFocusedNativeTextModifiers(bool control, bool alt)
    {
        VerifyOwnerThread();
        return _focusedControl?.AcceptsNativeTextModifiers(control, alt) == true;
    }

    internal bool AcceptsFocusedKeymapText(bool shortcut, bool levelThree, bool alt, bool super,
        out bool usesLevelThree)
    {
        VerifyOwnerThread();
        if (_focusedControl is { } focused)
            return focused.AcceptsKeymapText(shortcut, levelThree, alt, super, out usesLevelThree);
        usesLevelThree = false;
        return false;
    }

    internal (Control? Control, long AttachmentVersion, long FocusRevision, long InteractionGeneration,
        DisableRevisionStamp? DisableStamp) CaptureTextRepeatTarget()
    {
        VerifyOwnerThread();
        if (_disposed) return (null, 0, 0, 0, null);
        EnsureCurrent();
        if (_disposed) return (null, 0, 0, 0, null);
        Control? control = _focusedControl;
        return (control, _focusedAttachmentVersion,
            _keyboardFocusRevision, _interactionGeneration,
            CaptureOwnedEditorDisableRevisionStamp(control));
    }

    internal bool TryRestoreKeyboardFocus(Control? control, long attachmentVersion)
    {
        VerifyOwnerThread(); if (_disposed) return false; EnsureCurrent();
        if (_disposed || control is null || control.IsDisposed || control.AttachmentVersion != attachmentVersion ||
            !IsInRoot(control) || !_controls.Contains(control, ReferenceEqualityComparer.Instance) ||
            !IsEnabled(control) || !HasPlacement(control) || TabView.TryGetHiddenPageOwner(this, control, out _) || FocusAdmission?.Invoke(control) == false) return false;
        bool focusRequestCompleted = SetFocusedControl(control);
        if (!focusRequestCompleted) return false;
        if (_disposed || control.IsDisposed || control.AttachmentVersion != attachmentVersion) return false;
        EnsureCurrent();
        return !_disposed && !control.IsDisposed && control.AttachmentVersion == attachmentVersion &&
            ReferenceEquals(_focusedControl, control) && _focusedAttachmentVersion == attachmentVersion;
    }

    internal bool TryRestoreKeyboardFocus(Control? control, long attachmentVersion, Func<bool> hostAuthority)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(hostAuthority);
        if (_disposed || _updating || control is null || control.IsDisposed || !control.IsAttached ||
            control.OwnerThreadId != _ownerThreadId || control.AttachmentVersion != attachmentVersion) return false;
        long requestSerial = _explicitFocusRequestSerial;
        bool RequestHostCurrent() => IsExplicitFocusRequestCurrent(requestSerial) && hostAuthority() &&
            IsExplicitFocusRequestCurrent(requestSerial);
        return TryRequestFocusCore(control, RequestHostCurrent, null, null, requestSerial);
    }

    internal bool TryRequestFocus(UiElement requested, Func<bool> hostAuthority)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(requested);
        ArgumentNullException.ThrowIfNull(hostAuthority);
        if (_disposed || _updating || requested.IsDisposed || requested.OwnerThreadId != _ownerThreadId || !IsInRoot(requested)) return false;
        long requestSerial = BeginExplicitFocusRequest();
        if (requested is Control control)
        {
            bool DirectHostCurrent() => IsExplicitFocusRequestCurrent(requestSerial) && hostAuthority() &&
                IsExplicitFocusRequestCurrent(requestSerial);
            return TryRequestFocusCore(control, DirectHostCurrent, null, null, requestSerial);
        }

        try { EnsureCurrent(); }
        catch (ObjectDisposedException) when (_disposed) { return false; }
        if (!IsExplicitFocusRequestCurrent(requestSerial) || _updating || requested.IsDisposed ||
            requested.OwnerThreadId != _ownerThreadId || !IsInRoot(requested) || !_keyboardFocused) return false;

        FocusPathStamp[] requestedPath = CaptureFocusPath(requested);
        bool RequestedPathCurrent() => IsFocusPathCurrent(requestedPath);
        bool RequestHostCurrent() => IsExplicitFocusRequestCurrent(requestSerial) && RequestedPathCurrent() &&
            !_disposed && !_updating && _keyboardFocused && IsInRoot(requested) &&
            ContainsCurrentElement(requested) && !TabView.TryGetHiddenPageOwner(this, requested, out _) &&
            IsCompositeOwnerEligible(requested) && hostAuthority() && IsExplicitFocusRequestCurrent(requestSerial) &&
            RequestedPathCurrent();
        if (requested.TryPrepareCompositeFocusRequest(this, RequestHostCurrent, out bool requestCompleted))
            return requestCompleted && IsExplicitFocusRequestCurrent(requestSerial) && RequestedPathCurrent();

        return TryRequestCompositeFocus(requested, RequestHostCurrent, requestSerial, requestedPath);
    }

    private bool TryRequestCompositeFocus(UiElement requested, Func<bool> RequestHostCurrent, long requestSerial,
        FocusPathStamp[] ownerPath)
    {
        long ownerAttachment = requested.AttachmentVersion;
        long ownerStructure = requested.ChildStructureRevision;
        long ownerDisable = requested.DisableRevision, ownerDragEligibility = requested.DragEligibilityRevision;
        long modelRevision = requested.FocusModelRevision;
        long lifecycleRevision = requested.FocusLifecycleRevision;
        if (!requested.IsFocusModelCurrent(modelRevision, lifecycleRevision)) return false;

        bool OwnerModelCurrent() => requested.IsFocusModelCurrent(modelRevision, lifecycleRevision);
        bool OwnerSnapshotCurrent() => IsExplicitFocusRequestCurrent(requestSerial) && !_updating && !requested.IsDisposed &&
            requested.OwnerThreadId == _ownerThreadId && requested.AttachmentVersion == ownerAttachment &&
            requested.ChildStructureRevision == ownerStructure && requested.DisableRevision == ownerDisable &&
            requested.DragEligibilityRevision == ownerDragEligibility && OwnerModelCurrent();
        bool OwnerPathCurrent() => IsFocusPathCurrent(ownerPath);
        bool CurrentHost() => OwnerSnapshotCurrent() && OwnerPathCurrent() && RequestHostCurrent();
        if (!OwnerSnapshotCurrent() || !OwnerPathCurrent() || !IsInRoot(requested) ||
            !ContainsCurrentElement(requested) || TabView.TryGetHiddenPageOwner(this, requested, out _) ||
            !IsCompositeOwnerEligible(requested) || !_keyboardFocused || !CurrentHost()) return false;

        bool CanAdmitCandidate(Control candidate)
        {
            if (!OwnerSnapshotCurrent() || !OwnerPathCurrent() || !_keyboardFocused || !CurrentHost() ||
                candidate.IsDisposed || candidate.OwnerThreadId != _ownerThreadId || !candidate.IsAttached ||
                !IsKeyboardFocusable(candidate) || !IsCurrentFocusTarget(candidate)) return false;
            bool admitted = FocusAdmission?.Invoke(candidate) != false;
            return admitted && OwnerSnapshotCurrent() && OwnerPathCurrent() && _keyboardFocused && CurrentHost();
        }
        Control? currentFocusControl = _keyboardFocused && _focusedControl is { } focused &&
            _focusedAttachmentVersion == focused.AttachmentVersion ? focused : null;
        CompositeFocusPart? part = TryResolveCompositeFocusPart(requested, currentFocusControl, CanAdmitCandidate);
        if (part is null || !OwnerSnapshotCurrent() || !OwnerPathCurrent() || !_keyboardFocused) return false;

        long partAttachment = part.Target.AttachmentVersion;
        UiNode? partParent = part.Target.Parent;
        bool ExactPartCurrent() => part.Target.OwnerThreadId == _ownerThreadId && part.Target.IsAttached &&
            part.Target.AttachmentVersion == partAttachment && ReferenceEquals(part.Target.Parent, partParent) && part.IsCurrent() &&
            IsFocusPathCurrent(part.Path);
        bool FullTargetCurrent() => OwnerSnapshotCurrent() && OwnerPathCurrent() && IsInRoot(requested) &&
            ContainsCurrentElement(requested) && !TabView.TryGetHiddenPageOwner(this, requested, out _) &&
            IsCompositeOwnerEligible(requested) && ExactPartCurrent() && IsCurrentFocusTarget(part.Target) &&
            IsKeyboardFocusable(part.Target);
        bool TransitionCurrent() => OwnerSnapshotCurrent() && OwnerPathCurrent() && ExactPartCurrent();
        if (!FullTargetCurrent()) return false;
        bool targetAdmitted = FocusAdmission?.Invoke(part.Target) != false;
        if (!targetAdmitted || !IsExplicitFocusRequestCurrent(requestSerial) || !RequestHostCurrent() || !FullTargetCurrent()) return false;

        return TryRequestFocusCore(part.Target, RequestHostCurrent, FullTargetCurrent, TransitionCurrent, requestSerial);
    }

    private FocusPathStamp[] CaptureFocusPath(UiNode node)
    {
        List<FocusPathStamp> path = [];
        for (UiNode? current = node; current is not null; current = current.Parent)
            if (current is UiElement element)
            {
                if (element.OwnerThreadId != _ownerThreadId) return [];
                path.Add(new(element, element.Parent, element.AttachmentVersion, element.DisableRevision));
            }
        return path.ToArray();
    }

    private bool IsFocusPathCurrent(FocusPathStamp[] path)
    {
        foreach (FocusPathStamp stamp in path)
            if (stamp.Element.OwnerThreadId != _ownerThreadId || stamp.Element.IsDisposed || stamp.Element.IsDetaching ||
                stamp.Element.AttachmentVersion != stamp.AttachmentVersion || stamp.Element.DisableRevision != stamp.DisableRevision ||
                !ReferenceEquals(stamp.Element.Parent, stamp.Parent)) return false;
        return path.Length != 0;
    }

    private (Func<bool> OwnerCurrent, Func<Control, Control> PrepareTarget) CaptureFocusTargetOperations(Control target)
    {
        for (UiNode? current = target.Parent; current is not null; current = current.Parent)
            if (current is UiElement owner && owner.TryCaptureFocusTarget(target,
                    out Func<bool> ownerCurrent, out Func<Control, Control> prepareTarget))
                return (ownerCurrent, prepareTarget);
        return (static () => true, static candidate => candidate);
    }

    private bool IsCompositeOwnerEligible(UiElement owner) => owner.OwnerThreadId == _ownerThreadId &&
        ContainsCurrentElement(owner) && IsInRoot(owner) &&
        IsDisplayParticipant(owner) &&
        GetEffective(owner, StyleProperties.Visibility) == VisibilityMode.Visible &&
        owner.IsCompositeFocusOwnerEnabled();

    private CompositeFocusPart? TryResolveCompositeFocusPart(UiElement owner, Control? current, Func<Control, bool> eligible)
    {
        CompositeFocusPart? result = null;
        bool Choose(Control? candidate, Func<bool> isCurrent)
        {
            if (candidate is null || candidate.IsDisposed || candidate.OwnerThreadId != owner.OwnerThreadId ||
                !candidate.IsAttached || !isCurrent() || !eligible(candidate)) return false;
            FocusPathStamp[] path = CaptureFocusPath(candidate);
            if (!IsFocusPathCurrent(path)) return false;
            result = new(candidate, isCurrent, path);
            return true;
        }
        owner.TryChooseFocusPart(current, (candidate, isCurrent) => Choose(candidate, isCurrent));
        return result;
    }

    internal bool TryRequestFocus(Control control, Func<bool> hostAuthority)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(control);
        ArgumentNullException.ThrowIfNull(hostAuthority);
        if (_disposed || _updating || control.IsDisposed || !control.IsAttached || control.OwnerThreadId != _ownerThreadId)
            return false;
        long requestSerial = BeginExplicitFocusRequest();
        bool RequestHostCurrent() => IsExplicitFocusRequestCurrent(requestSerial) && hostAuthority() &&
            IsExplicitFocusRequestCurrent(requestSerial);
        return TryRequestFocusCore(control, RequestHostCurrent, null, null, requestSerial);
    }

    private long BeginExplicitFocusRequest() => _explicitFocusRequestSerial = unchecked(_explicitFocusRequestSerial + 1);
    private bool IsExplicitFocusRequestCurrent(long requestSerial) => !_disposed &&
        _explicitFocusRequestSerial == requestSerial;

    private bool TryRequestFocusCore(Control control, Func<bool> hostAuthority, Func<bool>? fullTargetAuthority,
        Func<bool>? transitionAuthority, long requestSerial, Func<Control, Control>? prepareTarget = null,
        Func<bool>? focusOwnerCurrent = null)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(control);
        ArgumentNullException.ThrowIfNull(hostAuthority);
        if (!IsExplicitFocusRequestCurrent(requestSerial) || _updating) return false;
        long attachmentVersion = control.AttachmentVersion;
        if (!control.IsAttached || control.OwnerThreadId != _ownerThreadId) return false;
        try { EnsureCurrent(); }
        catch (ObjectDisposedException) when (_disposed) { return false; }
        if (!IsExplicitFocusRequestCurrent(requestSerial) || _updating || control.IsDisposed ||
            control.AttachmentVersion != attachmentVersion || !control.IsAttached || control.OwnerThreadId != _ownerThreadId ||
            !_keyboardFocused) return false;
        if (focusOwnerCurrent is null && prepareTarget is null)
        {
            (focusOwnerCurrent, prepareTarget) = CaptureFocusTargetOperations(control);
        }
        bool PredicateCurrent(Func<bool>? predicate)
        {
            if (!IsExplicitFocusRequestCurrent(requestSerial)) return false;
            bool current = predicate?.Invoke() ?? true;
            return current && IsExplicitFocusRequestCurrent(requestSerial);
        }
        bool AdmissionCurrent() => IsExplicitFocusRequestCurrent(requestSerial) && !_updating && !control.IsDisposed &&
            control.AttachmentVersion == attachmentVersion && control.IsAttached && control.OwnerThreadId == _ownerThreadId &&
            _keyboardFocused && IsKeyboardFocusable(control) && IsCurrentFocusTarget(control) &&
            PredicateCurrent(focusOwnerCurrent) && PredicateCurrent(fullTargetAuthority) &&
            PredicateCurrent(transitionAuthority) && PredicateCurrent(hostAuthority);
        if (!AdmissionCurrent()) return false;
        if (!PredicateCurrent(() => FocusAdmission?.Invoke(control) != false) || !AdmissionCurrent()) return false;
        bool IsCurrentRequest() => AdmissionCurrent() &&
            PredicateCurrent(() => FocusAdmission?.Invoke(control) != false) && AdmissionCurrent();
        if (!SetFocusedControl(control, targetAuthority: IsCurrentRequest, prepareTarget: prepareTarget,
                focusOwnerCurrent: focusOwnerCurrent, explicitFocusRequestSerial: requestSerial)) return false;
        if (!IsExplicitFocusRequestCurrent(requestSerial) || _updating) return false;
        try { EnsureCurrent(); }
        catch (ObjectDisposedException) when (_disposed) { return false; }
        return IsExplicitFocusRequestCurrent(requestSerial) && !_updating && _keyboardFocused && IsCurrentFocusTarget(control) &&
            control.AttachmentVersion == attachmentVersion && ReferenceEquals(_focusedControl, control) &&
            _focusedAttachmentVersion == attachmentVersion && AdmissionCurrent() &&
            PredicateCurrent(() => FocusAdmission?.Invoke(control) != false) && AdmissionCurrent();
    }

    internal bool TryCompleteOwnerFocus(UiElement owner, Control target, Func<bool> ownerCurrent,
        Func<Control, Control> prepareTarget, Func<bool> hostAuthority, out MenuInputState completed)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(ownerCurrent);
        ArgumentNullException.ThrowIfNull(prepareTarget);
        ArgumentNullException.ThrowIfNull(hostAuthority);
        completed = default;
        if (_disposed || _updating || owner.IsDisposed || target.IsDisposed || owner.OwnerThreadId != _ownerThreadId ||
            target.OwnerThreadId != _ownerThreadId || !IsInRoot(owner) || !target.IsAttached) return false;

        long ownerAttachment = owner.AttachmentVersion, ownerStructure = owner.ChildStructureRevision,
            ownerDisable = owner.DisableRevision, ownerDragEligibility = owner.DragEligibilityRevision;
        FocusPathStamp[] ownerPath = CaptureFocusPath(owner);
        long modelRevision = owner.FocusModelRevision, lifecycleRevision = owner.FocusLifecycleRevision;
        long targetAttachment = target.AttachmentVersion;
        UiNode? targetParent = target.Parent;
        FocusPathStamp[] targetPath = CaptureFocusPath(target);
        bool OwnerModelCurrent() => owner.IsFocusModelCurrent(modelRevision, lifecycleRevision) && ownerCurrent();
        bool OwnerSnapshotCurrent() => !_disposed && !_updating && !owner.IsDisposed && owner.OwnerThreadId == _ownerThreadId &&
            owner.AttachmentVersion == ownerAttachment && owner.ChildStructureRevision == ownerStructure &&
            owner.DisableRevision == ownerDisable && owner.DragEligibilityRevision == ownerDragEligibility && OwnerModelCurrent();
        bool OwnerPathCurrent() => IsFocusPathCurrent(ownerPath);
        long requestSerial = _explicitFocusRequestSerial;
        bool RootAdmissionCurrent() => IsExplicitFocusRequestCurrent(requestSerial) && _keyboardFocused;
        bool TargetCurrent() => !target.IsDisposed && target.OwnerThreadId == _ownerThreadId && target.IsAttached &&
            target.AttachmentVersion == targetAttachment && ReferenceEquals(target.Parent, targetParent) &&
            IsFocusPathCurrent(targetPath) && ownerCurrent();
        try { EnsureCurrent(); }
        catch (ObjectDisposedException) when (_disposed) { return false; }
        if (!OwnerSnapshotCurrent() || !OwnerPathCurrent() || !TargetCurrent() || !IsInRoot(owner) ||
            !ContainsCurrentElement(owner) || !IsCompositeOwnerEligible(owner) || TabView.TryGetHiddenPageOwner(this, owner, out _) ||
            !RootAdmissionCurrent() || !hostAuthority() || !RootAdmissionCurrent()) return false;

        bool FullTargetCurrent() => OwnerSnapshotCurrent() && OwnerPathCurrent() && IsInRoot(owner) &&
            ContainsCurrentElement(owner) && !TabView.TryGetHiddenPageOwner(this, owner, out _) && IsCompositeOwnerEligible(owner) &&
            TargetCurrent() && IsCurrentFocusTarget(target) && IsKeyboardFocusable(target);
        bool TransitionCurrent() => OwnerSnapshotCurrent() && OwnerPathCurrent() && TargetCurrent();
        if (!FullTargetCurrent() || !RootAdmissionCurrent() || !hostAuthority() || !RootAdmissionCurrent() ||
            !FullTargetCurrent() || FocusAdmission?.Invoke(target) == false || !RootAdmissionCurrent() ||
            !hostAuthority() || !RootAdmissionCurrent() || !FullTargetCurrent()) return false;
        bool ExplicitCurrent() => IsExplicitFocusRequestCurrent(requestSerial);
        bool Current() => ExplicitCurrent() && FullTargetCurrent() && hostAuthority() && ExplicitCurrent() && FullTargetCurrent();
        if (!TryRequestFocusCore(target, Current, FullTargetCurrent, TransitionCurrent, requestSerial,
                prepareTarget, ownerCurrent)) return false;
        completed = CaptureMenuInputState();
        return IsMenuInputStateCurrent(completed) && Current();
    }

    private bool IsKeyboardFocusable(Control control)
    {
        if (control is Button candidateButton && !candidateButton.IsKeyboardFocusCandidate) return false;
        if (control.ResolveInputFocusTarget() is Control focusTarget)
        {
            if (!ReferenceEquals(focusTarget, control)) return IsKeyboardFocusable(focusTarget);
            return true;
        }
        return control.IsCompositeFocusTarget;
    }

    private bool IsCurrentFocusTarget(Control control) => !_disposed && !_updating && !control.IsDisposed &&
        !control.IsDetaching && control.OwnerThreadId == _ownerThreadId && control.IsAttached &&
        _controls.Contains(control, ReferenceEqualityComparer.Instance) && IsInRoot(control) && IsEnabled(control) &&
        HasPlacement(control) &&
        control.IsKeyboardFocusEligible(this, _completedBlockLayout) &&
        !TabView.TryGetHiddenPageOwner(this, control, out _);

    private bool HasPendingFocusWork => _modelDirty || _stateChanged || _blockInvalidation != UiChangeKind.None;

    private bool EnsureExplicitFocusWork(long requestSerial)
    {
        if (!IsExplicitFocusRequestCurrent(requestSerial)) return false;
        if (!HasPendingFocusWork) return true;
        try { EnsureCurrent(); }
        catch (ObjectDisposedException) when (_disposed) { return false; }
        return IsExplicitFocusRequestCurrent(requestSerial) && !_updating;
    }

    internal bool SetKeyboardTarget(Control control)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(control);
        if (_disposed || _updating || control.IsDisposed || !control.IsAttached || control.OwnerThreadId != _ownerThreadId) return false;
        long requestSerial = BeginExplicitFocusRequest();
        EnsureCurrent();
        if (!IsExplicitFocusRequestCurrent(requestSerial) || _updating || control.IsDisposed || !IsInRoot(control) ||
            !_controls.Contains(control, ReferenceEqualityComparer.Instance) || FocusAdmission?.Invoke(control) == false ||
            !IsExplicitFocusRequestCurrent(requestSerial) ||
            !IsEnabled(control) || !HasPlacement(control) || TabView.TryGetHiddenPageOwner(this, control, out _)) return false;
        bool focusRequestCompleted = SetFocusedControl(control, explicitFocusRequestSerial: requestSerial);
        if (!focusRequestCompleted) return false;
        if (!IsExplicitFocusRequestCurrent(requestSerial) || control.IsDisposed) return false;
        EnsureCurrent();
        return IsExplicitFocusRequestCurrent(requestSerial) && !control.IsDisposed &&
            ReferenceEquals(_focusedControl, control) && _focusedAttachmentVersion == control.AttachmentVersion &&
            IsCurrentFocusTarget(control);
    }

    internal long KeyboardFocusRevision { get { VerifyOwnerThread(); return _keyboardFocusRevision; } }
    internal long InputRevision { get { VerifyOwnerThread(); return _inputRevision; } }
    internal long InputModelRevision => _modelRevision;
    internal long InputTreeChangeRevision => _inputTreeChangeRevision;
    internal bool HasKeyboardFocus => _keyboardFocused;
    internal bool TryCaptureCalendarFocus(Calendar calendar, out Button button, out long focusRevision, out long inputRevision)
    {
        VerifyOwnerThread();
        focusRevision = _keyboardFocusRevision;
        inputRevision = _inputRevision;
        if (!_disposed && _keyboardFocused && _focusedControl is Button focused && IsInRoot(calendar) &&
            ContainsCurrentElement(calendar) && IsInRoot(focused) && ContainsCurrentControl(focused))
        { button = focused; return true; }
        button = null!;
        return false;
    }

    internal bool IsCalendarPartInCurrentRoot(Calendar calendar, Control part) => !_disposed &&
        !calendar.IsDisposed && !part.IsDisposed && IsInRoot(calendar) && ContainsCurrentElement(calendar) &&
        IsInRoot(part) && ContainsCurrentControl(part);

    internal bool IsCurrentCalendarFocusSnapshot(Calendar calendar, Button part, long focusRevision, long inputRevision) =>
        IsCalendarPartInCurrentRoot(calendar, part) && _keyboardFocused &&
        _keyboardFocusRevision == focusRevision && _inputRevision == inputRevision && ReferenceEquals(_focusedControl, part);

    internal bool IsCalendarNavigationFocusRetained(Button source, long focusRevision, long inputRevision) =>
        !_disposed && ReferenceEquals(_focusedControl, source) && _keyboardFocusRevision == focusRevision && _inputRevision == inputRevision;

    internal bool IsCalendarNavigationFocusRetired(Button source, long attachment, long focusRevision, long inputRevision) =>
        !_disposed && source.OwnerThreadId == _ownerThreadId && source.AttachmentVersion == attachment &&
        _focusedControl is null && _keyboardFocusRevision == unchecked(focusRevision + 1) &&
        _inputRevision == unchecked(inputRevision + 1) && !IsEnabled(source);

    internal bool IsCurrentCalendarKeyboardTarget(Calendar calendar, Button target, long attachment) =>
        IsCalendarPartInCurrentRoot(calendar, target) && IsCurrentKeyboardTarget(target, attachment);

    internal bool IsCurrentCalendarKeyboardFocus(Calendar calendar, Button target, long attachment,
        long focusRevision, long inputRevision) =>
        _keyboardFocused && _inputOwner == InputOwner.None && ReferenceEquals(_focusedControl, target) &&
        _keyboardFocusRevision == focusRevision && _inputRevision == inputRevision &&
        _focusedAttachmentVersion == attachment && IsCurrentCalendarKeyboardTarget(calendar, target, attachment);

    internal bool IsCalendarPendingFocusTargetEligible(Button target) => !_disposed && !target.IsDisposed &&
        IsInRoot(target) && ContainsCurrentControl(target) && IsEnabled(target) && HasPlacement(target);

    internal void InvalidatePendingEditorClipboardRead()
    {
        VerifyOwnerThread();
        if (_disposed) return;
        _clipboardReadSerial++;
    }
    internal long InteractionGeneration { get { VerifyOwnerThread(); return _interactionGeneration; } }
    internal long MenuOperationSerial { get { VerifyOwnerThread(); return _menuOperationSerial; } }
    internal bool SemanticInvocationIsActive => _semanticInvocation;

    internal bool RouteClosedPopupKey(PopupKey key, bool repeat, bool shift, bool control, bool alt, bool super,
        out bool activationRequested, bool offerFocusedNavigation = false)
    {
        VerifyOwnerThread();
        activationRequested = false;
        if (_disposed || !_keyboardFocused || _focusedControl is not Control focused ||
            !IsCurrentKeyboardTarget(focused)) return false;
        if (offerFocusedNavigation && key == PopupKey.Down && alt)
        {
            var input = new ControlNavigationKeyInput(ControlNavigationKey.Down, shift, control, alt, super, repeat);
            if (focused.OfferNavigationKey(this, input)) return true;
            if (!_keyboardFocused || _inputOwner != InputOwner.None || _activeControl is not null ||
                !ReferenceEquals(_focusedControl, focused) || !IsCurrentKeyboardTarget(focused)) return false;
        }
        UiElement? owner = FindPopupKeyboardOwner(focused);
        return owner is not null && owner.HandleClosedPopupKey(focused, this, key, repeat,
            shift, control, alt, super, out activationRequested);
    }

    private UiElement? FindPopupKeyboardOwner(Control focused)
    {
        for (UiNode? node = focused; node is UiElement element; node = element.Parent)
            if (element.OwnsPopupKeyboardTarget(focused)) return element;
        return null;
    }

    internal bool RequestPopupOpen(UiElement owner)
    {
        VerifyOwnerThread();
        if (_disposed || !_keyboardFocused || _inputOwner != InputOwner.None || _semanticInvocation ||
            _focusedControl is not Control focused || !IsCurrentKeyboardTarget(focused)) return false;
        EnsureCurrent();
        if (_disposed || !_keyboardFocused || _inputOwner != InputOwner.None || _semanticInvocation ||
            _focusedControl is not Control current || !ReferenceEquals(current, focused) ||
            !IsCurrentKeyboardTarget(focused) || !ReferenceEquals(FindPopupKeyboardOwner(focused), owner)) return false;

        if (!owner.TryCreatePopupOpenRequest(focused, this, out PopupOpenRequest? request) || request is null)
            return false;
        QueueKeyboardPopupRequest(request);
        return ReferenceEquals(_queuedPopupOpenRequest, request);
    }

    internal bool IsCompletingPointerClick => _completingPointerClick;

    internal bool QueuePublicPopupOpenRequest(PopupOpenRequest request)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(request);
        if (!request.IsPublicPopup) throw new ArgumentException("The request is not for a public popup.", nameof(request));
        bool transferred = false;
        try
        {
            if (!IsPopupRequestCurrent(request)) return false;
            QueueValidatedPopupRequest(request, ref transferred);
            return ReferenceEquals(_queuedPopupOpenRequest, request);
        }
        finally
        {
            if (!transferred)
            {
                try { request.Cancel(); }
                finally { request.Dispose(); }
            }
        }
    }

    private void ResetFocusedOwnedTypeAhead()
    {
        if (_focusedControl is { IsDisposed: false } focused &&
            focused.ResolveLogicalFocusOwner() is { IsDisposed: false } owner)
            owner.ResetOwnedTypeAhead();
    }

    internal void QueueKeyboardPopupRequest(PopupOpenRequest request)
    {
        bool ownershipTransferred = false;
        try
        {
            if (IsPopupRequestCurrent(request)) QueueValidatedPopupRequest(request, ref ownershipTransferred);
        }
        finally
        {
            if (!ownershipTransferred)
            {
                try { request.Cancel(); }
                finally { request.Dispose(); }
            }
        }
    }

    internal PopupOpenRequest? TakePopupOpenRequest(bool includePointer = false)
    {
        VerifyOwnerThread();
        if (_disposed) return null;
        PopupOpenRequest? request = _queuedPopupOpenRequest;
        if (request?.Invocation == PopupInvocation.Pointer && !includePointer) return null;
        _queuedPopupOpenRequest = null;
        if (request is not null) request.Cancelled = null;
        return request;
    }

    internal bool CompletePendingPopupRequest(Control? focusedAtInputStart, long expectedFocusRevision)
    {
        VerifyOwnerThread();
        if (_disposed || focusedAtInputStart is null || focusedAtInputStart.IsDisposed) return false;
        UiElement? owner = FindPopupKeyboardOwner(focusedAtInputStart);
        if (owner is null || !owner.CompletePopupRequest(focusedAtInputStart, this, expectedFocusRevision,
                out PopupOpenRequest? request)) return false;
        if (request is not null) QueueKeyboardPopupRequest(request);
        return true;
    }

    internal bool IsPopupRequestCurrent(PopupOpenRequest request)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(request);
        if (_disposed) return false;
        EnsureCurrent();
        return IsPopupRequestCurrentCompleted(request, out _, out _);
    }

    internal bool IsPopupRequestCurrentCompleted(PopupOpenRequest request,
        out LogicalBounds bounds, out LogicalBounds clip, long? expectedFocusRevision = null)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(request);
        bounds = clip = default;
        if (!HasCompletedObservationLayout || !IsCurrentPopupRequestAdmission(request, expectedFocusRevision) ||
            !TryGetPopupOwnerPlacement(request.Owner, out bounds, out clip, completedLayoutOnly: true) ||
            bounds != request.AnchorBounds || clip != request.AnchorClip || !request.AncestorsMatchCurrentTree()) return false;
        return true;
    }

    internal bool IsPopupRequestAdmissionCurrent(PopupOpenRequest request, long? expectedFocusRevision = null)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(request);
        return IsCurrentPopupRequestAdmission(request, expectedFocusRevision);
    }

    private bool IsCurrentPopupRequestAdmission(PopupOpenRequest request, long? expectedFocusRevision = null)
    {
        if (_disposed || !request.IsLifetimeCurrent || !ReferenceEquals(request.Coordinator, this) ||
            !IsCurrentPopupOwnerAdmission(request) ||
            !ReferenceEquals(_focusedControl, request.FocusTarget) ||
            _focusedAttachmentVersion != request.FocusAttachmentVersion ||
            PopupOwnerRevision(request.Owner) != request.OwnerRevision ||
            _keyboardFocusRevision != (expectedFocusRevision ?? request.FocusRevision)) return false;
        return true;
    }

    private bool IsCurrentPopupOwnerAdmission(PopupOpenRequest request)
    {
        if (_disposed || request.Owner.IsDisposed || request.Owner.AttachmentVersion != request.AttachmentVersion ||
            !request.Owner.OwnerThreadId.HasValue || request.Owner.OwnerThreadId != _ownerThreadId ||
            !IsInRoot(request.Owner) || !request.Owner.IsEnabled ||
            request.FocusTarget.IsDisposed ||
            request.FocusTarget.AttachmentVersion != request.FocusAttachmentVersion ||
            request.FocusTarget.OwnerThreadId != _ownerThreadId ||
            !_controls.Contains(request.FocusTarget, ReferenceEqualityComparer.Instance) || !IsEnabled(request.FocusTarget) ||
            !HasPlacement(request.FocusTarget) || TabView.TryGetHiddenPageOwner(this, request.FocusTarget, out _)) return false;
        bool ownerRegistered = request.Owner is Control ownerControl
            ? _controls.Contains(ownerControl, ReferenceEqualityComparer.Instance)
            : _elements.Contains(request.Owner, ReferenceEqualityComparer.Instance);
        return ownerRegistered && request.Owner.IsCurrentPopupOpenRequest(request);
    }

    internal bool RevealAndSetKeyboardTarget(Control control)
    {
        VerifyOwnerThread();
        if (_disposed) return false;
        bool menuBarHeader = control is Button menuButton && IsMenuBarHeaderControl(menuButton);
        long focusRevision = _keyboardFocusRevision, inputRevision = _inputRevision, interactionGeneration = _interactionGeneration;
        EnsureCurrent();
        if (menuBarHeader && (_disposed || _keyboardFocusRevision != focusRevision || _inputRevision != inputRevision ||
            _interactionGeneration != interactionGeneration || control.IsDisposed || !IsCurrentKeyboardTarget(control))) return false;
        if (control.IsDisposed || !IsCurrentKeyboardTarget(control)) return false;
        long attachment = control.AttachmentVersion;
        RevealFocusedControl(control, attachment, requireFocused: false);
        if (_disposed || control.IsDisposed || control.AttachmentVersion != attachment || !IsCurrentKeyboardTarget(control)) return false;
        if (menuBarHeader && (_keyboardFocusRevision != focusRevision || _inputRevision != inputRevision ||
            _interactionGeneration != interactionGeneration)) return false;
        if (!menuBarHeader) return SetKeyboardTarget(control);
        var beforeFocusRequest = CaptureKeyboardFocus();
        long interactionBeforeFocusRequest = _interactionGeneration;
        bool focused = SetKeyboardTarget(control);
        if (!focused || _disposed || control.IsDisposed) return false;
        var afterFocusRequest = CaptureKeyboardFocus();
        long expectedFocusRevision = ReferenceEquals(beforeFocusRequest.Control, control)
            ? beforeFocusRequest.FocusRevision : unchecked(beforeFocusRequest.FocusRevision + 1);
        return ReferenceEquals(afterFocusRequest.Control, control) && afterFocusRequest.FocusRevision == expectedFocusRevision &&
            afterFocusRequest.InputRevision == beforeFocusRequest.InputRevision &&
            _interactionGeneration == interactionBeforeFocusRequest;
    }

    internal MenuInputCompletion TryFocusMenuBarHeader(Button header, long registrationId,
        MenuInputState expected, long operationSerial, out MenuInputState completed)
    {
        VerifyOwnerThread();
        completed = default;
        if (!IsMenuBarHeaderControl(header) || registrationId != _menuBarRegistrationId ||
            expected.OperationSerial != operationSerial || operationSerial != _menuOperationSerial ||
            expected.InputOwnerValue != (int)InputOwner.None || expected.ActiveControl is not null ||
            !IsMenuInputStateCurrent(expected)) return MenuInputCompletion.Unavailable;
        long requestSerialBeforeEligibility = _explicitFocusRequestSerial;
        bool initiallyEligible = IsMenuBarHeaderEligible(header);
        if (_explicitFocusRequestSerial != requestSerialBeforeEligibility || !IsMenuInputStateCurrent(expected))
            return MenuInputCompletion.Superseded;
        if (!initiallyEligible) return MenuInputCompletion.Unavailable;
        long requestSerial = BeginExplicitFocusRequest();
        EnsureCurrent();
        bool MenuRequestCurrent() => IsExplicitFocusRequestCurrent(requestSerial) &&
            operationSerial == _menuOperationSerial && registrationId == _menuBarRegistrationId &&
            IsMenuBarHeaderControl(header) && _keyboardFocused && _inputOwner == InputOwner.None && _activeControl is null;
        if (!MenuRequestCurrent()) return MenuInputCompletion.Superseded;
        long attachment = header.AttachmentVersion;
        RevealFocusedControl(header, attachment, requireFocused: false);
        if (!MenuRequestCurrent() || header.AttachmentVersion != attachment) return MenuInputCompletion.Superseded;
        bool eligibleAfterReveal = IsMenuBarHeaderEligible(header);
        if (!MenuRequestCurrent() || header.AttachmentVersion != attachment || !eligibleAfterReveal)
            return MenuInputCompletion.Superseded;
        if (!SetFocusedControl(header, NumericFocusDisposition.Commit, operationSerial, registrationId,
                explicitFocusRequestSerial: requestSerial))
            return MenuInputCompletion.Superseded;
        completed = CaptureMenuInputState();
        if (!ReferenceEquals(completed.Focus, header) || completed.FocusAttachment != attachment ||
            completed.OperationSerial != operationSerial) return MenuInputCompletion.Superseded;
        EnsureCurrent();
        bool eligibleAfterEnsure = IsMenuBarHeaderEligible(header);
        return MenuRequestCurrent() && eligibleAfterEnsure && ReferenceEquals(_focusedControl, header) &&
            _focusedAttachmentVersion == attachment
            ? MenuInputCompletion.Completed : MenuInputCompletion.Superseded;
    }

    internal MenuInputCompletion TryRestoreMenuFocus(MenuInputState expected, Control? target,
        long attachmentVersion, long operationSerial, out MenuInputState completed)
    {
        VerifyOwnerThread();
        completed = default;
        if (expected.OperationSerial != operationSerial || operationSerial != _menuOperationSerial ||
            !IsMenuInputStateCurrent(expected)) return MenuInputCompletion.Superseded;
        if (target is null || target.IsDisposed || target.AttachmentVersion != attachmentVersion ||
            !IsInRoot(target) || !_controls.Contains(target, ReferenceEqualityComparer.Instance) ||
            !IsEnabled(target) || !HasPlacement(target) || TabView.TryGetHiddenPageOwner(this, target, out _))
        {
            completed = expected;
            return IsMenuInputStateCurrent(expected) ? MenuInputCompletion.CompletedWithoutTarget : MenuInputCompletion.Superseded;
        }
        if (!SetFocusedControl(target, NumericFocusDisposition.Commit, operationSerial)) return MenuInputCompletion.Superseded;
        completed = CaptureMenuInputState();
        if (!ReferenceEquals(completed.Focus, target) || completed.FocusAttachment != attachmentVersion) return MenuInputCompletion.Superseded;
        EnsureCurrent();
        return IsMenuInputStateCurrent(completed) ? MenuInputCompletion.Completed : MenuInputCompletion.Superseded;
    }

    internal bool TrySuspendPopupKeyboardFocus(PopupOpenRequest request,
        long expectedFocusRevision, out long suspendedFocusRevision, out bool suspensionApplied)
    {
        VerifyOwnerThread();
        Control focusTarget = request.FocusTarget;
        suspendedFocusRevision = expectedFocusRevision;
        suspensionApplied = false;
        if (_disposed || _keyboardFocusRevision != expectedFocusRevision || !_keyboardFocused ||
            !ReferenceEquals(_focusedControl, focusTarget) || _focusedAttachmentVersion != request.FocusAttachmentVersion ||
            !IsCurrentPopupOwnerAdmission(request)) return false;
        if (_disposed || request.Owner.IsDisposed || !request.Owner.OwnerThreadId.HasValue || request.Owner.AttachmentVersion != request.AttachmentVersion ||
            focusTarget.IsDisposed || focusTarget.AttachmentVersion != request.FocusAttachmentVersion ||
            !_keyboardFocused || _keyboardFocusRevision != expectedFocusRevision ||
            focusTarget.OwnerThreadId != _ownerThreadId || !IsInRoot(request.Owner) ||
            !_controls.Contains(focusTarget, ReferenceEqualityComparer.Instance) || !IsEnabled(focusTarget) || !HasPlacement(focusTarget) ||
            TabView.TryGetHiddenPageOwner(this, focusTarget, out _) || !ReferenceEquals(_focusedControl, focusTarget) ||
            _focusedAttachmentVersion != request.FocusAttachmentVersion) return false;
        SetKeyboardFocus(false, NumericFocusDisposition.Preserve, request, expectedFocusRevision);
        bool transitionApplied = !_disposed && ReferenceEquals(_popupKeyboardFocusSuspension, request) && !_keyboardFocused;
        if (!transitionApplied)
        {
            if (ReferenceEquals(_popupKeyboardFocusSuspension, request)) _popupKeyboardFocusSuspension = null;
            return false;
        }
        suspendedFocusRevision = unchecked(expectedFocusRevision + 1);
        suspensionApplied = true;
        return IsCurrentPopupOwnerAdmission(request);
    }

    internal void RetirePopupKeyboardFocusSuspension(PopupOpenRequest request)
    {
        VerifyOwnerThread();
        if (ReferenceEquals(_popupKeyboardFocusSuspension, request)) _popupKeyboardFocusSuspension = null;
    }

    internal bool TryRestorePopupKeyboardFocus(PopupOpenRequest request, out long restoredFocusRevision)
    {
        VerifyOwnerThread();
        restoredFocusRevision = _keyboardFocusRevision;
        if (_disposed || _keyboardFocused || !ReferenceEquals(_popupKeyboardFocusSuspension, request)) return false;
        _popupKeyboardFocusSuspension = null;
        long expectedFocusRevision = unchecked(_keyboardFocusRevision + 1);
        SetKeyboardFocus(true);
        restoredFocusRevision = _keyboardFocusRevision;
        return !_disposed && _keyboardFocused && restoredFocusRevision == expectedFocusRevision;
    }

    internal bool IsCurrentPopupOwner(PopupOpenRequest request)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(request);
        return IsCurrentPopupOwnerAdmission(request);
    }

    internal long PopupOwnerRevision(UiElement owner) => owner.PopupOpenRevision;

    internal bool TryGetPopupOwnerPlacement(UiElement owner, out LogicalBounds bounds, out LogicalBounds clip,
        bool completedLayoutOnly = false)
    {
        VerifyOwnerThread();
        if (owner is Control control) return TryGetDisplayPlacement(control, out bounds, out clip, completedLayoutOnly);
        bounds = clip = default;
        if (_disposed || !_usesBlockLayout || owner.IsDisposed || !owner.IsEnabled ||
            !_elements.Contains(owner, ReferenceEqualityComparer.Instance) || !IsInRoot(owner) ||
            owner.OwnerThreadId != _ownerThreadId || _completedBlockLayout is not { } layout ||
            !TryGetProjectedGeometry(layout, owner, out LayoutBox box, out clip) || !IsVisible(owner)) return false;
        bounds = box.BorderBox;
        double left = Math.Max(bounds.X, Math.Max(clip.X, _viewport.X));
        double top = Math.Max(bounds.Y, Math.Max(clip.Y, _viewport.Y));
        double right = Math.Min(bounds.Right, Math.Min(clip.Right, _viewport.Right));
        double bottom = Math.Min(bounds.Bottom, Math.Min(clip.Bottom, _viewport.Bottom));
        return !_disposed && !owner.IsDisposed && right > left && bottom > top;
    }

    internal bool IsPopupAnchorCurrent(PopupOpenRequest request)
    {
        VerifyOwnerThread();
        if (_disposed || !TryGetPopupOwnerPlacement(request.Owner, out LogicalBounds bounds, out LogicalBounds clip) ||
            bounds != request.AnchorBounds || clip != request.AnchorClip || PopupOwnerRevision(request.Owner) != request.OwnerRevision) return false;
        return request.AncestorsMatchCurrentTree();
    }

    internal void QueueValidatedPopupRequest(PopupOpenRequest request, ref bool ownershipTransferred)
    {
        bool coordinatorOwnsRequest = false;
        try
        {
            PopupOpenRequest? previous = _queuedPopupOpenRequest;
            _queuedPopupOpenRequest = request;
            request.Cancelled = () => { if (ReferenceEquals(_queuedPopupOpenRequest, request)) _queuedPopupOpenRequest = null; };
            coordinatorOwnsRequest = true;
            ownershipTransferred = true;
            if (previous is not null)
            {
                try { previous.Cancel(); }
                finally { previous.Dispose(); }
            }
        }
        finally
        {
            if (!coordinatorOwnsRequest)
            {
                try { request.Cancel(); }
                finally { request.Dispose(); }
            }
        }
    }

    internal bool HasCompletedObservationLayout
    {
        get
        {
            VerifyOwnerThread();
            return !_disposed && !_updating && !_modelDirty && !_stateChanged && _hasHostViewport &&
                (!_usesBlockLayout || _completedBlockLayout is not null);
        }
    }

    internal DisplayTransform GetDisplayTransform(UiElement element)
    {
        VerifyOwnerThread();
        return _usesBlockLayout && _completedBlockLayout is { } layout
            ? layout.GetDisplayTransform(element)
            : DisplayTransform.Identity;
    }

    private static DisplayTransform GetDisplayTransform(BlockLayoutResult layout, UiElement element) =>
        layout.GetDisplayTransform(element);

    internal bool TryGetProjectedContentBounds(Control control, out LogicalBounds contentBounds)
    {
        VerifyOwnerThread();
        contentBounds = default;
        if (_disposed || control.IsDisposed || !IsInRoot(control) || !HasPlacement(control)) return false;
        LogicalBounds sourceContent = GetContentBounds(control);
        contentBounds = GetDisplayTransform(control).Map(sourceContent);
        return IsFiniteBounds(contentBounds);
    }

    private static bool TryGetProjectedGeometry(BlockLayoutResult layout, UiElement element,
        out LayoutBox bounds, out LogicalBounds clip)
    {
        bounds = default;
        clip = default;
        return layout.TryGetProjectedBounds(element, out bounds) && layout.TryGetProjectedClip(element, out clip);
    }

    private bool TryGetSourcePointer(UiElement owner, double hostX, double hostY,
        out double sourceX, out double sourceY, BlockLayoutResult? layout = null)
    {
        DisplayTransform transform = layout is null ? GetDisplayTransform(owner) : GetDisplayTransform(layout, owner);
        if (!transform.IsInvertible || !double.IsFinite(hostX) || !double.IsFinite(hostY))
        {
            sourceX = sourceY = 0;
            return false;
        }

        (sourceX, sourceY) = transform.InverseMap(hostX, hostY);
        return double.IsFinite(sourceX) && double.IsFinite(sourceY);
    }

    internal bool TryGetSourcePointerForOwner(UiElement owner, double hostX, double hostY,
        out double sourceX, out double sourceY) => TryGetSourcePointer(owner, hostX, hostY, out sourceX, out sourceY);

    internal bool TryGetSourceBoundsForOwner(UiElement owner, LogicalBounds hostBounds,
        out LogicalBounds sourceBounds, BlockLayoutResult? layout = null)
    {
        DisplayTransform transform = layout is null ? GetDisplayTransform(owner) : GetDisplayTransform(layout, owner);
        if (!transform.IsInvertible)
        {
            sourceBounds = default;
            return false;
        }

        sourceBounds = transform.InverseMap(hostBounds);
        return double.IsFinite(sourceBounds.X) && double.IsFinite(sourceBounds.Y) &&
            double.IsFinite(sourceBounds.Width) && double.IsFinite(sourceBounds.Height);
    }

    private bool TryGetLocalPointer(UiElement owner, double hostX, double hostY, LogicalBounds sourceContent,
        out double localX, out double localY, BlockLayoutResult? layout = null)
    {
        if (!TryGetSourcePointer(owner, hostX, hostY, out double sourceX, out double sourceY, layout))
        {
            localX = localY = 0;
            return false;
        }

        localX = sourceX - sourceContent.X;
        localY = sourceY - sourceContent.Y;
        return true;
    }

    internal (double X, double Y)? ObservedPointer
    {
        get
        {
            VerifyOwnerThread();
            return _pointerInside && _viewport.Contains(_pointerX, _pointerY) ? (_pointerX, _pointerY) : null;
        }
    }

    internal (LogicalBounds Viewport, bool HasHostViewport, bool PointerInside, double X, double Y) TestingPointerRouteState
    {
        get
        {
            VerifyOwnerThread();
            return (_viewport, _hasHostViewport, _pointerInside, _pointerX, _pointerY);
        }
    }

    internal bool TryGetActivePhysicalPointerOperation(UiElement owner, Control target, out object? token)
    {
        VerifyOwnerThread();
        token = null;
        if (_disposed || _inputOwner != InputOwner.Mouse || owner.IsDisposed || target.IsDisposed ||
            !ReferenceEquals(_activePhysicalPointerOwner, owner) ||
            !ReferenceEquals(_activeControl, target) || _activePhysicalPointerToken is not { } activeToken) return false;
        token = activeToken;
        return true;
    }

    internal bool TryGetDisplayPlacement(Control control, out LogicalBounds bounds, out LogicalBounds clip,
        bool completedLayoutOnly = false, bool requireEnabled = true)
    {
        VerifyOwnerThread();
        bounds = default; clip = default;
        if (_disposed || completedLayoutOnly && !HasCompletedObservationLayout) return false;
        if (!completedLayoutOnly) EnsureCurrent();
        if (_disposed || control.IsDisposed || !IsInRoot(control) || !_controls.Contains(control, ReferenceEqualityComparer.Instance) ||
            requireEnabled && !IsEnabled(control)) return false;
        LogicalBounds foundBounds, foundClip;
        if (_usesBlockLayout)
        {
            if (_completedBlockLayout is not { } layout ||
                !TryGetProjectedGeometry(layout, control, out LayoutBox box, out foundClip)) return false;
            foundBounds = box.BorderBox;
        }
        else
        {
            int index = _manualPlacements.FindIndex(item => ReferenceEquals(item.Control, control));
            if (index < 0) return false;
            foundBounds = _manualPlacements[index].Bounds;
            foundClip = _manualPlacements[index].Clip;
        }
        if (!HasPlacement(control)) return false;
        bounds = foundBounds;
        clip = foundClip;
        double left = Math.Max(bounds.X, Math.Max(clip.X, _viewport.X));
        double top = Math.Max(bounds.Y, Math.Max(clip.Y, _viewport.Y));
        double right = Math.Min(bounds.Right, Math.Min(clip.Right, _viewport.Right));
        double bottom = Math.Min(bounds.Bottom, Math.Min(clip.Bottom, _viewport.Bottom));
        return !_disposed && !control.IsDisposed && right > left && bottom > top;
    }

    internal bool TryGetObservationPlacement(UiElement element, out LogicalBounds bounds, out LogicalBounds clip)
    {
        VerifyOwnerThread();
        bounds = clip = default;
        if (_disposed || !HasCompletedObservationLayout || element.IsDisposed || !IsInRoot(element)) return false;
        if (_usesBlockLayout)
        {
            if (_completedBlockLayout is not { } layout ||
                !TryGetProjectedGeometry(layout, element, out LayoutBox box, out clip)) return false;
            bounds = box.BorderBox;
        }
        else
        {
            if (element is not Control control || !_controls.Contains(control, ReferenceEqualityComparer.Instance)) return false;
            int index = _manualPlacements.FindIndex(item => ReferenceEquals(item.Control, control));
            if (index < 0) return false;
            bounds = _manualPlacements[index].Bounds;
            clip = _manualPlacements[index].Clip;
        }
        clip = clip.Intersect(_viewport);
        return !_disposed && !element.IsDisposed;
    }

    internal bool TryGetTextPointerAutoScrollPlacement(Control control, out LogicalBounds contentBounds,
        out LogicalBounds visibleClip)
    {
        VerifyOwnerThread();
        contentBounds = visibleClip = default;
        if (control.ResolvePointerGestureTarget() is not { } owner || !owner.CanUseTextPointerAutoScroll()) return false;
        LogicalBounds clip;
        if (_usesBlockLayout)
        {
            if (_completedBlockLayout is not { } layout ||
                !layout.TryGetProjectedClip(control, out LogicalBounds projectedClip)) return false;
            DisplayTransform transform = GetDisplayTransform(layout, control);
            if (!transform.IsInvertible) return false;
            clip = transform.InverseMap(projectedClip.Intersect(_viewport));
        }
        else
        {
            ControlPlacement? placement = _manualPlacements.Where(value => ReferenceEquals(value.Control, control))
                .Select(value => (ControlPlacement?)value).FirstOrDefault();
            if (placement is not { } found) return false;
            DisplayTransform transform = GetDisplayTransform(control);
            if (!transform.IsInvertible) return false;
            clip = IntersectBounds(found.Clip, transform.InverseMap(_viewport));
        }
        if (TabView.TryGetHiddenPageOwner(this, control, out _)) return false;

        LogicalBounds content = GetContentBounds(control);
        LogicalBounds visible = IntersectBounds(clip, content);
        if (!double.IsFinite(content.X) || !double.IsFinite(content.Y) ||
            !double.IsFinite(content.Width) || !double.IsFinite(content.Height) ||
            !double.IsFinite(visible.X) || !double.IsFinite(visible.Y) ||
            !double.IsFinite(visible.Width) || !double.IsFinite(visible.Height) ||
            content.Width <= 0 || content.Height <= 0 || visible.Width <= 0 || visible.Height <= 0) return false;

        contentBounds = content;
        visibleClip = visible;
        return true;
    }

    internal bool RefreshTextPointerAutoScrollGeometry(Control control)
    {
        VerifyOwnerThread();
        if (!TryGetTextPointerAutoScrollPlacement(control, out LogicalBounds bounds, out _)) return false;
        if (control.ResolvePointerGestureTarget() is not { } owner) return false;
        owner.PreparePointerGeometry(bounds, _prepareTextBox, _prepareEditor, () => !_disposed);
        return true;
    }

    internal void InvalidateTextWordClickCandidate()
    {
        VerifyOwnerThread();
        Control? owner = _wordClickCandidateOwner;
        _wordClickCandidateOwner = null;
        if (owner is { IsDisposed: false }) owner.ClearWordClickHistory();
        Control? activeOwner = _activePointerGestureCapture?.Owner;
        if (activeOwner is { IsDisposed: false } && !ReferenceEquals(activeOwner, owner))
            activeOwner.ClearWordClickHistory();
    }

    internal bool TryGetActualHitPlacement(double x, double y, out Control? control, out LogicalBounds bounds,
        out LogicalBounds clip, out long contentRevision, bool completedLayoutOnly = false)
    {
        VerifyOwnerThread();
        control = null;
        bounds = default;
        clip = default;
        contentRevision = 0;
        if (_disposed || completedLayoutOnly && !HasCompletedObservationLayout) return false;
        if (!completedLayoutOnly) EnsureCurrent();
        if (_disposed) return false;
        Control? hitControl = HitTest(x, y);
        long revision = _modelRevision;
        if (hitControl is null || !TryFinishActualHitPlacement(hitControl, x, y, revision,
            hitControl.AttachmentVersion, out bounds, out clip, completedLayoutOnly)) return false;
        control = hitControl;
        contentRevision = revision;
        return true;
    }

    internal bool TryGetActualElementHitPlacement(double x, double y, out UiElement? element,
        out LogicalBounds bounds, out LogicalBounds clip, out long contentRevision,
        bool completedLayoutOnly = false)
    {
        VerifyOwnerThread();
        element = null;
        bounds = clip = default;
        contentRevision = 0;
        if (_disposed || !double.IsFinite(x) || !double.IsFinite(y) ||
            !double.IsFinite(_viewport.X) || !double.IsFinite(_viewport.Y) ||
            !double.IsFinite(_viewport.Width) || !double.IsFinite(_viewport.Height) ||
            !_hasHostViewport || !_viewport.Contains(x, y) ||
            completedLayoutOnly && !HasCompletedObservationLayout) return false;
        if (!completedLayoutOnly) EnsureCurrent();
        if (_disposed || _updating || _modelDirty || _stateChanged || !_usesBlockLayout ||
            !HasCompletedObservationLayout || _completedBlockLayout is not { } layout) return false;

        long revision = _modelRevision;
        UiElement? hit = FindHoverTarget(layout, x, y);
        if (hit is null || !IsCurrentHoverElement(hit)) return false;
        long attachment = hit.AttachmentVersion;
        bool placed = hit is Control control
            ? TryGetDisplayPlacement(control, out bounds, out clip, completedLayoutOnly: true)
            : TryGetDisplayPlacement(hit, out bounds, out clip, completedLayoutOnly: true);
        if (!placed || !bounds.Contains(x, y) || !clip.Contains(x, y) ||
            _disposed || _modelRevision != revision || !ReferenceEquals(_completedBlockLayout, layout) ||
            !IsCurrentHoverElement(hit) || hit.AttachmentVersion != attachment ||
            !ReferenceEquals(FindHoverTarget(layout, x, y), hit))
        {
            bounds = clip = default;
            return false;
        }

        element = hit;
        contentRevision = revision;
        return true;
    }

    internal bool TryGetTopmostControl(double x, double y, out Control? control, out long contentRevision,
        out long attachmentVersion)
    {
        VerifyOwnerThread();
        control = null;
        contentRevision = 0;
        attachmentVersion = 0;
        if (_disposed) return false;
        EnsureCurrent();
        if (_disposed) return false;
        long revision = _modelRevision;
        control = HitTest(x, y);
        contentRevision = revision;
        attachmentVersion = control?.AttachmentVersion ?? 0;
        return true;
    }

    internal bool TryFinishActualHitPlacement(Control target, double x, double y, long contentRevision,
        long attachmentVersion, out LogicalBounds bounds, out LogicalBounds clip, bool completedLayoutOnly = false)
    {
        VerifyOwnerThread();
        bounds = default;
        clip = default;
        if (_disposed || target.IsDisposed || target.AttachmentVersion != attachmentVersion ||
            !TryGetDisplayPlacement(target, out bounds, out clip, completedLayoutOnly)) return false;
        if (_disposed || target.IsDisposed || target.AttachmentVersion != attachmentVersion ||
            _modelRevision != contentRevision || !ReferenceEquals(HitTest(x, y), target))
        {
            bounds = default;
            clip = default;
            return false;
        }
        return true;
    }

    internal bool IsCurrentActualHit(Control target, double x, double y, long contentRevision)
    {
        VerifyOwnerThread();
        return !_disposed && _modelRevision == contentRevision && !target.IsDisposed &&
            IsVisibleForInput(target) && ReferenceEquals(HitTest(x, y), target);
    }

    internal bool IsDrawablePlacement(Control control) =>
        !control.IsDisposed && control.IsEnabled && TryGetDisplayPlacement(control, out _, out _);

    internal bool HasSliderMouseInteraction
    {
        get { VerifyOwnerThread(); ThrowIfDisposed(); return _inputOwner == InputOwner.Mouse && _activeControl is Slider slider && IsSliderCaptureCurrent(slider); }
    }

    internal bool HasTestingSliderMouseInteraction
    {
        get
        {
            VerifyOwnerThread();
            ThrowIfDisposed();
            Control? control = _activeControl as Control;
            return control is not null && (control is Slider || control is RangeSlider) && IsSliderCaptureCurrent(control);
        }
    }

    internal bool TryGetSliderTestingContentBounds(Control control, long attachmentVersion, out LogicalBounds contentBounds,
        out LogicalBounds clipBounds)
    {
        VerifyOwnerThread(); ThrowIfDisposed();
        if (!(control is Slider || control is RangeSlider) || !IsCurrent(control, attachmentVersion) ||
            !TryGetDisplayPlacement(control, out _, out clipBounds, completedLayoutOnly: true))
        {
            contentBounds = clipBounds = default;
            return false;
        }

        contentBounds = GetContentBounds(control);
        return double.IsFinite(contentBounds.X) && double.IsFinite(contentBounds.Y) &&
            double.IsFinite(contentBounds.Width) && double.IsFinite(contentBounds.Height) &&
            contentBounds.Width >= 0 && contentBounds.Height >= 0;
    }

    internal bool TryGetCurrentSliderCapture(Control control, long attachmentVersion,
        out double pointerX, out double pointerY, out long interactionGeneration)
    {
        VerifyOwnerThread(); ThrowIfDisposed();
        if ((control is Slider || control is RangeSlider) && control.AttachmentVersion == attachmentVersion &&
            IsSliderCaptureCurrent(control))
        {
            pointerX = _pointerX;
            pointerY = _pointerY;
            interactionGeneration = _interactionGeneration;
            return true;
        }
        pointerX = pointerY = 0;
        interactionGeneration = 0;
        return false;
    }

    internal bool HasSliderFocus => _keyboardFocused && _focusedControl is Slider slider && IsFocusedCurrent(slider);
    internal bool IsFocusedControlForOwner(Control control) => _keyboardFocused && ReferenceEquals(_focusedControl, control) && IsFocusedCurrent(control);
    internal bool RouteFocusedRangeKey(RangeControlKey key, bool isRepeat, bool shift, bool control, bool alt, bool super)
    {
        VerifyOwnerThread();
        return !_disposed && _focusedControl is { } target &&
            target.HandleFocusedRangeKey(this, key, isRepeat, shift, control, alt, super);
    }

    internal bool TryGetEditorScrollGesture(TextEditor editor, out long gestureId,
        out ScrollBarOrientation orientation, out bool dragging)
    {
        if (ReferenceEquals(_activePhysicalPointerOwner, editor) &&
            _activePhysicalPointerToken is { } token && editor.TryGetScrollBarGesture(this, token,
                out gestureId, out orientation, out dragging)) return true;
        gestureId = 0;
        orientation = default;
        dragging = false;
        return false;
    }

    internal bool HasEditorMouseInteraction
    {
        get
        {
            VerifyOwnerThread(); ThrowIfDisposed();
            return _inputOwner == InputOwner.Mouse && _activeControl is TextEditor editor &&
                IsInRoot(editor) && IsEnabled(editor) && HasPlacement(editor);
        }
    }

    internal bool IsCurrentTextEditorMouseInteraction(TextEditor editor)
    {
        VerifyOwnerThread(); ThrowIfDisposed(); ArgumentNullException.ThrowIfNull(editor);
        return HasEditorMouseInteraction && ReferenceEquals(_activeControl, editor) &&
            _activeAttachmentVersion == editor.AttachmentVersion &&
            !ReferenceEquals(_activePhysicalPointerOwner, editor);
    }

    internal bool TryGetTextEditorSelectionGesture(TextEditor editor, out long generation)
    {
        VerifyOwnerThread(); ThrowIfDisposed(); ArgumentNullException.ThrowIfNull(editor);
        if (!IsCurrentTextEditorMouseInteraction(editor))
        {
            generation = 0;
            return false;
        }
        return editor.TryGetPointerSelectionGestureGeneration(out generation);
    }

    internal bool TryGetTextEditorSelectionGesture(TextEditor editor, long expectedGeneration, out long generation) =>
        TryGetTextEditorSelectionGesture(editor, out generation) && generation == expectedGeneration;

    internal bool HasTextFocus
    {
        get
        {
            VerifyOwnerThread(); ThrowIfDisposed();
            return _keyboardFocused && (_focusedControl is TextBox or TextEditor) &&
                _focusedControl.AttachmentVersion == _focusedAttachmentVersion && IsInRoot(_focusedControl) &&
                _controls.Contains(_focusedControl, ReferenceEqualityComparer.Instance) && IsEnabled(_focusedControl) && HasPlacement(_focusedControl);
        }
    }

    internal bool HasEditorFocus => HasTextFocus && _focusedControl is TextEditor;
    internal bool HasTextBoxFocus => HasTextFocus && _focusedControl is TextBox;
    internal bool HasDataGridFocus => _keyboardFocused && _focusedControl is { } focused &&
        focused.AttachmentVersion == _focusedAttachmentVersion && focused.ResolveFocusedInputOwner() is DataGrid grid &&
        grid.IsSelectedEditor(focused) && IsInRoot(focused) && IsEnabled(focused) && HasPlacement(focused);
    internal Control? TestingFocusedControl { get { VerifyOwnerThread(); return _focusedControl; } }

    internal bool TryCaptureOwnedInputAdmission(UiElement owner, Control source, out OwnedInputAdmission admission)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(source);
        admission = default;
        DisableRevisionStamp ownerDisableStamp = CaptureUiElementDisableRevisionStamp(owner);
        DisableRevisionStamp sourceDisableStamp = CaptureDisableRevisionStamp(source);
        long focusRevision = _keyboardFocusRevision, inputRevision = _inputRevision,
            interactionGeneration = _interactionGeneration, sourceAttachment = source.AttachmentVersion;
        EnsureCurrent();
        if (_disposed || owner.IsDisposed || source.IsDisposed || !ReferenceEquals(_focusedControl, source) ||
            !ownerDisableStamp.IsCurrent || !sourceDisableStamp.IsCurrent || !IsOwnedInputOwnerEnabled(owner) ||
            source.AttachmentVersion != sourceAttachment || !IsInRoot(owner) || _inputOwner != InputOwner.None || !_keyboardFocused)
            return false;
        admission = new(owner, source, ownerDisableStamp, sourceDisableStamp, focusRevision, inputRevision,
            interactionGeneration, sourceAttachment);
        return true;
    }

    internal bool TryBeginOwnedInput(OwnedInputAdmission admission,
        out DisableRevisionStamp ownerDisableStamp, out DisableRevisionStamp sourceDisableStamp,
        out Func<bool> rootIsCurrent)
    {
        VerifyOwnerThread();
        UiElement owner = admission.Owner;
        Control source = admission.Source;
        ownerDisableStamp = admission.OwnerDisableStamp;
        sourceDisableStamp = admission.SourceDisableStamp;
        if (_disposed || owner.IsDisposed || source.IsDisposed || !ReferenceEquals(_focusedControl, source) ||
            !ownerDisableStamp.IsCurrent || !sourceDisableStamp.IsCurrent || !IsOwnedInputOwnerEnabled(owner) ||
            source.AttachmentVersion != admission.SourceAttachment || !IsInRoot(owner) ||
            _inputOwner != InputOwner.None || !_keyboardFocused || _keyboardFocusRevision != admission.FocusRevision ||
            _inputRevision != admission.InputRevision || _interactionGeneration != admission.InteractionGeneration)
        { rootIsCurrent = static () => false; return false; }
        _inputRevision++;
        long focusRevision = _keyboardFocusRevision, inputRevision = _inputRevision, interaction = _interactionGeneration;
        if (admission.FocusRevision != focusRevision || admission.InputRevision + 1 != inputRevision ||
            admission.InteractionGeneration != interaction)
        { rootIsCurrent = static () => false; return false; }

        rootIsCurrent = () => !_disposed && !owner.IsDisposed && IsOwnedInputOwnerEnabled(owner) && IsInRoot(owner) &&
            ReferenceEquals(_focusedControl, source) &&
            _keyboardFocusRevision == focusRevision &&
            _inputRevision == inputRevision && _interactionGeneration == interaction &&
            _inputOwner == InputOwner.None;
        return true;
    }

    internal void RevealFocusedControl(Control target, long attachmentVersion) =>
        RevealFocusedControl(target, attachmentVersion, requireFocused: true);

    internal bool TrySetDataGridPointerFocus(Control target) =>
        !_disposed && SetFocusedControl(target, NumericFocusDisposition.Preserve);
    internal bool RefreshDataGridPointerFocusStates() => !_disposed && RefreshFocusStates();

    internal bool TryCaptureOwnedClipboardRootCurrent(UiElement owner, Control source,
        out Func<bool> rootIsCurrent)
    {
        rootIsCurrent = static () => false;
        if (_disposed || !_keyboardFocused || _inputOwner != InputOwner.None || _semanticInvocation ||
            _dragDrop?.HasInputOperation == true || !ReferenceEquals(_focusedControl, source) ||
            !ReferenceEquals(source.ResolveFocusedInputOwner(), owner) || !IsCurrentKeyboardTarget(source) ||
            owner.IsDisposed || !IsInRoot(owner) ||
            !TryGetDisplayPlacement(source, out LogicalBounds bounds, out LogicalBounds clip,
                completedLayoutOnly: true) || bounds.Intersect(clip).Width <= 0 || bounds.Intersect(clip).Height <= 0)
            return false;

        long focusRevision = _keyboardFocusRevision, inputRevision = _inputRevision,
            interactionGeneration = _interactionGeneration, ownerAttachment = owner.AttachmentVersion,
            sourceAttachment = source.AttachmentVersion;
        rootIsCurrent = () => !_disposed && !_semanticInvocation && _dragDrop?.HasInputOperation != true &&
            _keyboardFocused && _inputOwner == InputOwner.None && ReferenceEquals(_focusedControl, source) &&
            _focusedAttachmentVersion == sourceAttachment && _keyboardFocusRevision == focusRevision &&
            _inputRevision == inputRevision && _interactionGeneration == interactionGeneration &&
            !source.IsDisposed && source.IsAttached && source.AttachmentVersion == sourceAttachment &&
            !owner.IsDisposed && owner.AttachmentVersion == ownerAttachment && IsInRoot(owner) &&
            ReferenceEquals(source.ResolveFocusedInputOwner(), owner) && IsCurrentKeyboardTarget(source) &&
            TryGetDisplayPlacement(source, out LogicalBounds currentBounds, out LogicalBounds currentClip,
                completedLayoutOnly: true) && currentBounds.Intersect(currentClip).Width > 0 &&
            currentBounds.Intersect(currentClip).Height > 0;
        return true;
    }

    internal bool InputOwnerIsNone => _inputOwner == InputOwner.None;
    private bool IsOwnedInputOwnerEnabled(UiElement owner) => owner is Control control
        ? IsEnabled(control)
        : !owner.IsDisposed && owner.IsEnabled;
    internal bool PriorityCommandKeyPressed(EditorKey key, bool repeat, bool shift = false, bool control = false,
        bool alt = false, bool super = false)
    {
        VerifyOwnerThread(); ThrowIfDisposed();
        if (key is not (EditorKey.Enter or EditorKey.Escape) || _focusedControl is not TextBox editor ||
            !_keyboardFocused || _inputOwner != InputOwner.None || editor.IsDisposed ||
            !IsCurrentKeyboardTarget(editor, _focusedAttachmentVersion))
            return false;
        InvalidateTextWordClickCandidate();
        return editor.HandlePriorityCommandKey(editor, key, repeat, shift, control, alt, super);
    }

    internal bool HasTypeAheadFocus
    {
        get
        {
            VerifyOwnerThread(); ThrowIfDisposed();
            if (_focusedControl is not Control initialFocus || initialFocus.ResolveLogicalFocusOwner() is not { } initialOwner)
                return false;
            bool InitialRootEligible() => !_updating && _keyboardFocused && _inputOwner == InputOwner.None && !_semanticInvocation &&
                !ReferenceEquals(_queuedPopupOpenRequest?.Owner, initialOwner) && IsTypeAheadOwnerEligible(initialOwner) &&
                IsTypeAheadControlEligible(initialFocus) && IsCurrentKeyboardTarget(initialFocus, _focusedAttachmentVersion);
            if (initialOwner.IsTypeAheadFocusCandidate(initialFocus, InitialRootEligible())) return true;
            if (initialOwner.RequiresPreRefreshClosedTypeAhead) return false;
            EnsureCurrent();
            if (_focusedControl is not Control focused || focused.ResolveLogicalFocusOwner() is not { } owner) return false;
            bool rootEligible = _keyboardFocused && _inputOwner == InputOwner.None && IsCurrentKeyboardTarget(focused) &&
                !_semanticInvocation && !ReferenceEquals(_queuedPopupOpenRequest?.Owner, owner) &&
                IsTypeAheadOwnerEligible(owner) && IsTypeAheadControlEligible(focused);
            return owner.IsTypeAheadFocusCandidate(focused, rootEligible);
        }
    }

    internal void TypeAheadText(string text)
    {
        VerifyOwnerThread(); ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length == 0) return;
        if (_focusedControl is Control initialFocus && initialFocus.ResolveLogicalFocusOwner() is { RequiresPreRefreshClosedTypeAhead: true } initialOwner)
        {
            if (!HasTypeAheadFocus)
            {
                if (!initialOwner.IsDisposed) initialOwner.ResetOwnedTypeAhead();
                return;
            }
            long closedListAttachment = initialFocus.AttachmentVersion;
            long closedListFocusRevision = _keyboardFocusRevision, closedListInteraction = _interactionGeneration;
            _inputRevision++;
            long closedListInputRevision = _inputRevision;
            TypeAheadAncestorStamp[] closedListAncestry = CaptureTypeAheadAncestry(initialFocus);
            DisableRevisionStamp closedListDisableStamp = CaptureDisableRevisionStamp(initialFocus);
            bool RefreshRoot()
            {
                try { EnsureCurrentForOwner(); }
                catch (ObjectDisposedException) when (_disposed) { return false; }
                return !_disposed;
            }
            bool ClosedListRootCurrent()
            {
                bool rootEligible = !_disposed && !_updating && _keyboardFocused && _inputOwner == InputOwner.None && !_semanticInvocation &&
                    !ReferenceEquals(_queuedPopupOpenRequest?.Owner, initialOwner) && IsTypeAheadOwnerEligible(initialOwner) &&
                    IsTypeAheadControlEligible(initialFocus) && IsCurrentKeyboardTarget(initialFocus, closedListAttachment);
                return rootEligible && ReferenceEquals(_focusedControl, initialFocus) && _focusedAttachmentVersion == closedListAttachment &&
                    initialFocus.AttachmentVersion == closedListAttachment && _keyboardFocusRevision == closedListFocusRevision &&
                    _inputRevision == closedListInputRevision && _interactionGeneration == closedListInteraction && closedListDisableStamp.IsCurrent &&
                    IsTypeAheadAncestryCurrent(closedListAncestry) &&
                    ReferenceEquals(initialFocus.ResolveLogicalFocusOwner(), initialOwner) &&
                    initialOwner.IsTypeAheadFocusCandidate(initialFocus, rootEligible);
            }
            initialOwner.RouteClosedTypeAheadText(initialFocus, text, RefreshRoot, ClosedListRootCurrent);
            return;
        }
        if (!HasTypeAheadFocus)
        {
            if (_focusedControl is Control inactive && inactive.ResolveLogicalFocusOwner() is { } inactiveOwner)
                inactiveOwner.ResetOwnedTypeAhead();
            return;
        }
        EnsureCurrent();
        if (_focusedControl is not Control focused || focused.ResolveLogicalFocusOwner() is not { } owner || !HasTypeAheadFocus) return;
        long attachment = focused.AttachmentVersion, focusRevision = _keyboardFocusRevision, interaction = _interactionGeneration;
        _inputRevision++;
        long inputRevision = _inputRevision;
        TypeAheadAncestorStamp[] ancestry = CaptureTypeAheadAncestry(focused);
        DisableRevisionStamp disableStamp = CaptureDisableRevisionStamp(focused);
        bool RootCurrent() => !_disposed && !_updating && _keyboardFocused && ReferenceEquals(_focusedControl, focused) &&
            _focusedAttachmentVersion == attachment && focused.AttachmentVersion == attachment &&
            _keyboardFocusRevision == focusRevision && _inputRevision == inputRevision && _interactionGeneration == interaction &&
            _inputOwner == InputOwner.None && !_semanticInvocation && !ReferenceEquals(_queuedPopupOpenRequest?.Owner, owner) &&
            IsCurrentKeyboardTarget(focused, attachment) && IsTypeAheadControlEligible(focused) &&
            IsTypeAheadOwnerEligible(owner) && IsTypeAheadAncestryCurrent(ancestry) && disableStamp.IsCurrent;
        owner.RouteClosedTypeAheadText(focused, text, static () => true, RootCurrent);
    }

    internal bool TryAdvanceInputRevision()
    {
        VerifyOwnerThread();
        if (_disposed) return false;
        _inputRevision++;
        return true;
    }

    internal BlockLayoutResult? GetCompletedBlockLayout()
    {
        VerifyOwnerThread();
        if (_disposed || !_usesBlockLayout || !_hasViewport || _updating || _stateMutation || _modelDirty ||
            _stateChanged || _blockInvalidation != UiChangeKind.None) return null;
        return _completedBlockLayout;
    }

    internal bool HasReadOnlyTextFocus => HasTextFocus && _focusedControl is { IsReadOnlyTextOwner: true };
    internal bool HasTabHeaderFocus => _keyboardFocused && _focusedControl is Button button &&
        TryGetTabHeaderOwner(button, out _, out _) && IsCurrentFocusTarget(button);

    internal static bool IsTabNavigationModifierAllowed(bool shortcutModifier, bool alt, bool super) =>
        !shortcutModifier && !alt && !super;

    internal bool KeyboardNavigationKeyPressed(EditorKey key, bool isRepeat, bool shift, bool control,
        bool alt, bool super, bool backTab = false)
    {
        VerifyOwnerThread();
        if (key == EditorKey.Tab)
        {
            if (!IsTabNavigationModifierAllowed(control, alt, super)) return false;
            FocusNext(shift || backTab);
            return true;
        }
        if (key is EditorKey.PageUp or EditorKey.PageDown)
        {
            Control? pageTarget = _focusedControl;
            if (pageTarget is not null)
            {
                var input = new ControlNavigationKeyInput(key == EditorKey.PageDown
                    ? ControlNavigationKey.PageDown : ControlNavigationKey.PageUp,
                    shift, control, alt, super, isRepeat);
                if (pageTarget.OfferNavigationKey(this, input)) return true;
                if (!_keyboardFocused || _inputOwner != InputOwner.None || _activeControl is not null ||
                    !ReferenceEquals(_focusedControl, pageTarget) || !IsCurrentKeyboardTarget(pageTarget)) return false;
            }
            if (alt || super) return false;
            if (pageTarget?.HandlesDocumentPageNavigation == true)
            {
                if (pageTarget.HandleDocumentPageNavigation(this, key, shift, control, alt, super)) return true;
                if (!_keyboardFocused || _inputOwner != InputOwner.None || _activeControl is not null ||
                    !ReferenceEquals(_focusedControl, pageTarget) || !IsCurrentKeyboardTarget(pageTarget)) return false;
            }
            return PageNavigationKey(key == EditorKey.PageDown, shift, control, alt, super);
        }
        return false;
    }

    internal bool EditorPageNavigationKeyPressed(Control expected, EditorKey key, bool shift)
    {
        VerifyOwnerThread();
        if (!_keyboardFocused || _inputOwner != InputOwner.None || !HasTextFocus || !ReferenceEquals(_focusedControl, expected) ||
            !IsCurrentKeyboardTarget(expected)) return false;
        EditorKeyPressed(key, shift, control: false, expectedTarget: expected);
        return true;
    }

    internal bool HandleFocusedKey(EditorKey key, bool repeat, bool shift, bool control, bool alt, bool super, bool shortcut,
        NativeTextBoxSubmitIntent? nativeSubmitIntent = null, bool ownerOnly = false,
        bool allowTextSelectAllFallback = false)
        => HandleFocusedKey(key, out _, out _, repeat, shift, control, alt, super, shortcut, nativeSubmitIntent,
            ownerOnly, allowTextSelectAllFallback);

    internal bool HandleFocusedKey(EditorKey key, out bool submitted, bool repeat, bool shift, bool control,
        bool alt, bool super, bool shortcut, NativeTextBoxSubmitIntent? nativeSubmitIntent = null,
        bool ownerOnly = false, bool allowTextSelectAllFallback = false)
        => HandleFocusedKey(key, out submitted, out _, repeat, shift, control, alt, super, shortcut,
            nativeSubmitIntent, ownerOnly, allowTextSelectAllFallback);

    internal bool HandleFocusedKey(EditorKey key, out bool submitted, out bool textCommandHandled,
        bool repeat, bool shift, bool control, bool alt, bool super, bool shortcut,
        NativeTextBoxSubmitIntent? nativeSubmitIntent = null, bool ownerOnly = false,
        bool allowTextSelectAllFallback = false)
        => HandleFocusedKey(key, out submitted, out textCommandHandled, out _, repeat, shift, control,
            alt, super, shortcut, nativeSubmitIntent, ownerOnly, allowTextSelectAllFallback);

    internal bool HandleFocusedKey(EditorKey key, out bool submitted, out bool textCommandHandled,
        out bool defaultActionEligible, bool repeat, bool shift, bool control, bool alt, bool super, bool shortcut,
        NativeTextBoxSubmitIntent? nativeSubmitIntent = null, bool ownerOnly = false,
        bool allowTextSelectAllFallback = false)
    {
        VerifyOwnerThread();
        ThrowIfDisposed();
        submitted = false;
        textCommandHandled = false;
        defaultActionEligible = false;
        if (_focusedControl is not Control focused) return false;
        if (focused.TryGetTextInputRevision(out _)) InvalidateTextWordClickCandidate();
        long focusAttachment = focused.AttachmentVersion;
        long focusRevision = _keyboardFocusRevision;
        bool OriginalFocusCurrent() => IsFocusedKeyOfferCurrent(focused, focusAttachment, focusRevision);
        bool NavigationOfferCurrent() => OriginalFocusCurrent() && _keyboardFocused &&
            _inputOwner == InputOwner.None && _activeControl is null && IsCurrentKeyboardTarget(focused);
        UiElement? inputOwner = focused.ResolveFocusedInputOwner();
        if (inputOwner is not null)
        {
            if (inputOwner.HandleFocusedKey(this, focused, key, repeat, shift, control, alt, super, shortcut)) return true;
            if (!OriginalFocusCurrent()) return false;
        }
        if (focused.HandleFocusedKey(this, focused, key, repeat, shift, control, alt, super, shortcut)) return true;
        if (!OriginalFocusCurrent()) return false;
        if (TryGetNavigationKey(key, out ControlNavigationKey navigationKey))
        {
            if (focused.OfferNavigationKey(this, new(navigationKey, shift, control, alt, super, repeat))) return true;
            if (!NavigationOfferCurrent()) return false;
        }
        if (ownerOnly || !HasTextFocus || key == EditorKey.SelectAll && !allowTextSelectAllFallback) return false;
        return HandleFocusedTextCommandFallback(focused, key, shift, control, nativeSubmitIntent,
            allowTextSelectAllFallback, OriginalFocusCurrent, out submitted, out textCommandHandled,
            out defaultActionEligible);
    }

    private static bool TryGetNavigationKey(EditorKey key, out ControlNavigationKey navigationKey)
    {
        navigationKey = key switch
        {
            EditorKey.Left => ControlNavigationKey.Left,
            EditorKey.Right => ControlNavigationKey.Right,
            EditorKey.Up => ControlNavigationKey.Up,
            EditorKey.Down => ControlNavigationKey.Down,
            EditorKey.Home => ControlNavigationKey.Home,
            EditorKey.End => ControlNavigationKey.End,
            _ => default
        };
        return key is EditorKey.Left or EditorKey.Right or EditorKey.Up or EditorKey.Down or
            EditorKey.Home or EditorKey.End;
    }

    internal bool IsFocusedKeyOfferCurrent(Control? expectedFocus, long expectedAttachment,
        long expectedFocusRevision)
    {
        VerifyOwnerThread();
        return expectedFocus is not null && !_disposed && !expectedFocus.IsDisposed &&
            expectedFocus.AttachmentVersion == expectedAttachment && IsInRoot(expectedFocus) &&
            ReferenceEquals(_focusedControl, expectedFocus) && _focusedAttachmentVersion == expectedAttachment &&
            _keyboardFocusRevision == expectedFocusRevision;
    }

    internal bool HandlePreviouslyOfferedTextCommandFallback(Control? expectedFocus, long expectedAttachment,
        long expectedFocusRevision, EditorKey key, bool shift, bool control,
        NativeTextBoxSubmitIntent? nativeSubmitIntent, out bool submitted, out bool textCommandHandled,
        out bool originalFocusCurrent)
        => HandlePreviouslyOfferedTextCommandFallback(expectedFocus, expectedAttachment, expectedFocusRevision,
            key, shift, control, nativeSubmitIntent, out submitted, out textCommandHandled,
            out _, out originalFocusCurrent);

    internal bool HandlePreviouslyOfferedTextCommandFallback(Control? expectedFocus, long expectedAttachment,
        long expectedFocusRevision, EditorKey key, bool shift, bool control,
        NativeTextBoxSubmitIntent? nativeSubmitIntent, out bool submitted, out bool textCommandHandled,
        out bool defaultActionEligible, out bool originalFocusCurrent)
    {
        VerifyOwnerThread();
        ThrowIfDisposed();
        submitted = false;
        textCommandHandled = false;
        defaultActionEligible = false;
        bool OriginalFocusCurrent() => IsFocusedKeyOfferCurrent(expectedFocus, expectedAttachment, expectedFocusRevision);
        originalFocusCurrent = OriginalFocusCurrent();
        if (!originalFocusCurrent || !HasTextFocus || expectedFocus is not Control focused ||
            key is not (EditorKey.Left or EditorKey.Right or EditorKey.Up or EditorKey.Down or EditorKey.Home or
                EditorKey.End or EditorKey.Enter)) return false;
        bool handled = HandleFocusedTextCommandFallback(focused, key, shift, control,
            nativeSubmitIntent, false, OriginalFocusCurrent,
            out submitted, out textCommandHandled, out defaultActionEligible);
        originalFocusCurrent = OriginalFocusCurrent();
        if (!originalFocusCurrent) defaultActionEligible = false;
        return handled;
    }

    private bool HandleFocusedTextCommandFallback(Control focused, EditorKey key, bool shift, bool control,
        NativeTextBoxSubmitIntent? nativeSubmitIntent, bool allowTextSelectAllFallback,
        Func<bool> originalFocusCurrent, out bool submitted, out bool textCommandHandled,
        out bool defaultActionEligible)
    {
        submitted = false;
        textCommandHandled = false;
        defaultActionEligible = false;
        if (!HasTextFocus || key == EditorKey.SelectAll && !allowTextSelectAllFallback) return false;
        if (focused is TextBox textBox)
        {
            bool handled = textBox.HandleTextKeyCommand(this, key, shift, control, null, null, nativeSubmitIntent,
                allowTextSelectAllFallback, TextCommandRoute.FocusedFallback, out submitted,
                out defaultActionEligible);
            textCommandHandled = handled && originalFocusCurrent();
            if (!textCommandHandled) defaultActionEligible = false;
            return handled;
        }
        return focused.HandleTextKeyCommand(this, key, shift, control, null, null, nativeSubmitIntent,
            allowTextSelectAllFallback, TextCommandRoute.FocusedFallback);
    }

    internal void VerifyOwnerThreadForOwner() => VerifyOwnerThread();
    internal void ThrowIfDisposedForOwner() => ThrowIfDisposed();
    internal void EnsureCurrentForOwner() => EnsureCurrent();
    internal bool IsDisposedForOwner => _disposed;
    internal bool IsKeyboardFocusedForOwner => _keyboardFocused;
    internal Control? FocusedControlForOwner => _focusedControl;
    internal Control? SpaceTargetForOwner => _spaceTarget;
    internal bool IsCollectionNavigationEntryAvailableForOwner(Control focused) =>
        _keyboardFocused && _inputOwner == InputOwner.None && ReferenceEquals(_focusedControl, focused);
    internal long KeyboardFocusRevisionForOwner => _keyboardFocusRevision;
    internal long InputRevisionForOwner => _inputRevision;
    internal long InteractionGenerationForOwner => _interactionGeneration;
    internal bool OwnsRootForOwner => _ownsRoot;
    internal FocusedKeyStamp CaptureFocusedKeyStampForOwner(Control focused, bool captureDisable) =>
        new(focused, focused.AttachmentVersion, _inputRevision, _keyboardFocusRevision, _interactionGeneration,
            captureDisable ? CaptureDisableRevisionStamp(focused) : null);
    internal bool IsFocusedKeyStampCurrentForOwner(FocusedKeyStamp stamp, bool requireFocusTarget = false) =>
        !_disposed && _keyboardFocused && _inputOwner == InputOwner.None && ReferenceEquals(_focusedControl, stamp.Focused) &&
        stamp.FocusedAttachment == stamp.Focused.AttachmentVersion && _inputRevision == stamp.InputRevision &&
        _keyboardFocusRevision == stamp.FocusRevision && _interactionGeneration == stamp.InteractionGeneration &&
        stamp.DisableStamp is not { IsCurrent: false } &&
        (requireFocusTarget ? IsCurrentFocusTarget(stamp.Focused) : IsCurrentKeyboardTarget(stamp.Focused));
    internal bool IsOwnedEditorKeyStampCurrentForOwner(FocusedKeyStamp stamp, UiElement owner,
        long ownerAttachment) => IsFocusedKeyStampCurrentForOwner(stamp) &&
        _focusedAttachmentVersion == stamp.FocusedAttachment && !stamp.Focused.IsDetaching &&
        !owner.IsDisposed && !owner.IsDetaching && owner.OwnerThreadId == _ownerThreadId &&
        owner.AttachmentVersion == ownerAttachment && ReferenceEquals(stamp.Focused.Parent, owner) &&
        IsInRoot(owner) && _elements.Contains(owner, ReferenceEqualityComparer.Instance);
    internal bool TryReserveOwnedEditorKeyInputForOwner(FocusedKeyStamp stamp, UiElement owner,
        long ownerAttachment, out FocusedKeyStamp reserved)
    {
        VerifyOwnerThread();
        if (!IsOwnedEditorKeyStampCurrentForOwner(stamp, owner, ownerAttachment))
        {
            reserved = default;
            return false;
        }
        reserved = stamp with { InputRevision = unchecked(++_inputRevision) };
        return true;
    }
    internal void MarkOwnedEditorKeyChanged() => _changed();
    internal bool IsCurrentFocusTargetForOwner(Control control) => IsCurrentFocusTarget(control);
    internal void MarkCollectionOwnerChanged() => _changed();
    internal int InputOwnerForOwner => (int)_inputOwner;
    internal Button? ActiveButtonForOwner => _activeButton;
    internal bool IsButtonReservedByCurrentInput(Button button)
    {
        if (_disposed) return false;
        VerifyOwnerThread();
        if (ReferenceEquals(_activeButton, button) || ReferenceEquals(_activeControl, button)) return true;
        return (_inputOwner is InputOwner.Mouse or InputOwner.Space) && _activeControl is Control owner &&
            !owner.IsDisposed && owner.IsAttached && owner.AttachmentVersion == _activeAttachmentVersion &&
            _controls.Contains(owner, ReferenceEqualityComparer.Instance) && IsInRoot(owner) &&
            IsEnabled(owner) && HasPlacement(owner) && owner.IsCurrentInputTargetReservation(button);
    }
    internal Control? ActiveControlForOwner => _activeControl as Control;
    internal long ActiveAttachmentVersionForOwner => _activeAttachmentVersion;
    internal bool IsCurrentUiElementForOwner(UiElement element, long? attachment = null) =>
        !_disposed && !element.IsDisposed && (attachment is null || element.AttachmentVersion == attachment) &&
        (element is Control control ? ContainsCurrentControl(control) : ContainsCurrentElement(element));
    internal bool IsEnabledForOwner(Control control) => IsEnabled(control);
    internal bool IsInRootForOwner(UiElement element) => IsInRoot(element);
    internal bool IsScrollOwnerEnabled(UiElement owner) => !_disposed && !owner.IsDisposed && owner.IsEnabled &&
        IsInRoot(owner) && _elements.Contains(owner, ReferenceEqualityComparer.Instance);
    internal bool IsListViewScrollOwnerEnabled(ListView owner) => !_disposed && IsListViewEnabled(owner);
    internal bool HasPlacementForOwner(Control control) => HasPlacement(control);
    internal bool IsCurrentKeyboardTargetForOwner(Control control, long attachment) => IsCurrentKeyboardTarget(control, attachment);
    internal bool IsVisibleForInputForOwner(Control control) => IsVisibleForInput(control);
    internal DisableRevisionStamp CaptureDisableRevisionStampForOwner(Control control) => CaptureDisableRevisionStamp(control);
    internal bool RegisterCompositeButtonPress(Button button, InputOwner owner)
    {
        if (_disposed || owner is not (InputOwner.Mouse or InputOwner.Space) || _inputOwner != owner ||
            _activeButton is not null || !ReferenceEquals(_activeControl, button) ||
            _activeAttachmentVersion != button.AttachmentVersion || button.IsDisposed ||
            !_controls.Contains(button, ReferenceEqualityComparer.Instance) || !IsInRoot(button) ||
            !IsEnabled(button) || !HasPlacement(button)) return false;
        _activeButton = button;
        return true;
    }

    internal bool IsCurrentCompositeButtonPress(Button button, InputOwner owner, long attachment,
        long inputRevision, long focusRevision, long interactionGeneration) => !_disposed &&
        _inputOwner == owner && _activeInputPressIdentity is null && ReferenceEquals(_activeControl, button) &&
        _activeAttachmentVersion == attachment && button.AttachmentVersion == attachment &&
        (_activeButton is null || ReferenceEquals(_activeButton, button)) && _inputRevision == inputRevision &&
        _keyboardFocusRevision == focusRevision && _interactionGeneration == interactionGeneration;

    internal bool TrySetFocusedControlFromOwner(Control? target, Func<bool> sourceAdmission,
        Func<bool> targetAdmission, NumericFocusDisposition disposition = NumericFocusDisposition.Commit,
        long menuOperationSerial = 0, long menuRegistrationId = 0, Func<bool>? targetAuthority = null)
    {
        ArgumentNullException.ThrowIfNull(sourceAdmission);
        ArgumentNullException.ThrowIfNull(targetAdmission);
        return SetFocusedControl(target, disposition, menuOperationSerial, menuRegistrationId,
            ownerSourceAdmission: sourceAdmission, ownerTargetAdmission: targetAdmission,
            targetAuthority: targetAuthority);
    }

    internal bool TrySetFocusedControlFromOwner(Control target, Func<bool> sourceAdmission,
        Func<bool> targetAdmission, NumericFocusDisposition disposition, out MenuInputState completed)
    {
        completed = default;
        if (!SetFocusedControl(target, disposition, ownerSourceAdmission: sourceAdmission,
                ownerTargetAdmission: targetAdmission)) return false;
        completed = CaptureMenuInputState();
        return IsMenuInputStateCurrent(completed);
    }

    internal ControlFrame Capture() => CaptureCore(presentationCapture: false, paintTimestamp: null);

    internal ControlFrame CaptureForPresentation(long? paintTimestamp = null) =>
        CaptureCore(presentationCapture: true, paintTimestamp: paintTimestamp ?? System.Diagnostics.Stopwatch.GetTimestamp());

    private ControlFrame CaptureCore(bool presentationCapture, long? paintTimestamp)
    {
        using var trace = UiBenchmarkTrace.Begin(_traceIdentity, "control.capture");
        VerifyOwnerThread();
        ThrowIfDisposed();
        EnsureCurrent();
        bool requestsNextFrame = false;
        Func<bool> captureIsCurrent = () => !_disposed;
        bool hasBlurSampling = false;

        bool HasVisibleContent(LogicalBounds bounds, LogicalBounds clip)
        {
            LogicalBounds visible = bounds.Intersect(clip);
            if (_hasHostViewport) visible = visible.Intersect(_viewport);
            return visible.Width > 0 && visible.Height > 0;
        }

        if (!_usesBlockLayout)
        {
            long legacyRevision = _modelRevision;
            var legacy = new CapturedControl[_placements.Count];
            IReadOnlyList<CapturedOpacityGroup> rootOpacityGroups = CaptureOpacityGroups(_root,
                fallbackBounds: _hasHostViewport ? _viewport : null,
                fallbackClip: _hasHostViewport ? _viewport : null);
            hasBlurSampling |= rootOpacityGroups.Any(group => group.HasBlurSampling);
            try
            {
                for (var i = 0; i < _placements.Count; i++)
                {
                    var placement = _placements[i];
                    bool visible = IsVisible(placement.Control) && placement.Control.IsCaptureEligible(completedLayout: null);
                    placement.Control.EnsureSupportedWhiteSpace();
                    placement.Control.PreparePointerGeometry(placement.Bounds, _prepareTextBox, _prepareEditor, captureIsCurrent);
                    bool compiledButtonFace = DrawingStyleCapture.UsesCompiledButtonFace(placement.Control);
                    if (visible && !compiledButtonFace)
                        DrawingStyleCapture.RejectUnsupportedGradient(placement.Control, "legacy control without shared box drawing");
                    var contentBounds = new LogicalBounds(0, 0, placement.Bounds.Width, placement.Bounds.Height);
                    ControlDrawing? drawing = null;
                    if (visible)
                    {
                        bool focused = placement.Control.IsFocused;
                        var captureContext = new ControlDrawingCaptureContext(null, focused,
                            SeparateBlockDecoration: compiledButtonFace,
                            MeasureText: _measureText, ContentBounds: contentBounds,
                            PrepareTextBox: _prepareTextBox,
                            PresentationTimestamp: presentationCapture ? paintTimestamp : null);
                        if (placement.Control.HasCustomContentDrawing)
                        {
                            CustomContentPadding? extensionPadding = placement.Control is CustomControl
                                ? placement.Control.CaptureExtensionPadding() : null;
                            LogicalBounds extensionBounds = contentBounds;
                            if (extensionPadding is { } padding)
                            {
                                LogicalBounds displayedContent = GetManualCustomContentBounds(placement.Bounds, padding);
                                extensionBounds = new LogicalBounds(0, 0, displayedContent.Width, displayedContent.Height);
                            }
                            CustomContentDrawingCapture extension = placement.Control.CaptureContentDrawing(extensionBounds,
                                _prepareTextBox, focused, placement.Control.IsPressedForContentDrawing,
                                ControlEnabledState.IsEnabled(placement.Control),
                                presentationCapture ? paintTimestamp : null, extensionPadding);
                            if (presentationCapture && extension.RequestsNextFrame &&
                                ControlEnabledState.IsEnabled(placement.Control))
                            {
                                LogicalBounds drawableBounds = placement.Bounds.Intersect(placement.Clip);
                                if (_hasHostViewport) drawableBounds = drawableBounds.Intersect(_viewport);
                                if (drawableBounds.Width > 0 && drawableBounds.Height > 0)
                                    requestsNextFrame = true;
                            }
                            drawing = CaptureExtensionDrawingSequence(extension,
                                placement.Control is CustomControl ? null : () => placement.Control.CaptureDrawing(captureContext));
                        }
                        else drawing = placement.Control.CaptureDrawing(captureContext);

                        if (presentationCapture && drawing?.RequestsNextFrame == true &&
                            HasVisibleContent(placement.Bounds, placement.Clip))
                            requestsNextFrame = true;
                    }
                    if (_modelRevision != legacyRevision)
                        throw new InvalidOperationException("The UI tree changed during drawing capture; retry the paint.");
                    IReadOnlyList<CapturedOpacityGroup> opacityGroups = CaptureOpacityGroups(placement.Control,
                        fallbackBounds: placement.Bounds, fallbackClip: placement.Clip);
                    hasBlurSampling |= opacityGroups.Any(group => group.HasBlurSampling);
                    if (opacityGroups.Any(group => group.RequiresIsolation) && !placement.Control.SupportsOpacityGroups)
                        throw new NotSupportedException("This control cannot be drawn inside a CSS opacity, filter, or backdrop-filter group.");
                    CapturedBoxDecoration? decoration = visible
                        ? compiledButtonFace ? DrawingStyleCapture.CaptureBoxDecoration(placement.Control, suppressThemeFace: true)
                            : null
                        : null;
                    legacy[i] = new CapturedControl(drawing,
                        placement.Bounds, contentBounds, decoration, placement.Control.CaptureForceDrawWhenOffscreen, placement.Clip,
                        placement.Control, OpacityGroups: opacityGroups);
                }
                LogicalBounds surfaceBounds = _hasHostViewport ? _viewport : default;
                var surface = new CapturedControl(null, surfaceBounds, surfaceBounds,
                    new CapturedBoxDecoration(GetEffective(_root, StyleProperties.BackgroundColor),
                        new CapturedBorderEdge(0, null), new CapturedBorderEdge(0, null),
                        new CapturedBorderEdge(0, null), new CapturedBorderEdge(0, null),
                        BackgroundImage: GetEffective(_root, StyleProperties.BackgroundImage)),
                    false, surfaceBounds, OpacityGroups: rootOpacityGroups);
                return new ControlFrame(legacy, [surface, .. legacy], _visualSerial,
                    requestsNextFrame || hasBlurSampling ? null : GetCaretDamageCandidate(),
                    _presentationTransitions.HasActiveTransitions, requestsNextFrame);
            }
            catch (Exception captureError)
            {
                try { ControlFrame.DisposeOwnedDrawings(legacy); }
                catch (Exception cleanupError) { throw new AggregateException("Control capture and resource cleanup both failed.", captureError, cleanupError); }
                throw;
            }
        }
        List<CapturedControl>? capturedControls = presentationCapture ? null : new(_placements.Count);
        var drawOrder = new List<CapturedControl>(presentationCapture ? _previousPresentationDrawOrderCapacity : 0);
        var placedControls = _blockPlacementMembers!;
        long revision = _modelRevision;
        BlockLayoutResult layoutSnapshot = _completedBlockLayout!;
        bool rootHasDrawingGroup = _root.TryGetEffectiveStyle(StyleProperties.Opacity,
                out EffectiveStyle<double> rootOpacity) && rootOpacity.Value < 1 ||
            _root.TryGetEffectiveStyle(StyleProperties.FilterBlur, out EffectiveStyle<double?> rootFilter) &&
                rootFilter.Value is not null ||
            _root.TryGetEffectiveStyle(StyleProperties.BackdropFilterBlur, out EffectiveStyle<double?> rootBackdrop) &&
                rootBackdrop.Value is not null;
        try
        {
            foreach (LayoutPaintEntry entry in GetCurrentPaintOrder(layoutSnapshot))
            {
                int firstDrawOrderIndex = drawOrder.Count;
                int firstCapturedControlIndex = capturedControls?.Count ?? 0;
                DisplayTransform displayTransform = layoutSnapshot.GetDisplayTransform(entry.Owner);
                IReadOnlyList<CapturedOpacityGroup> opacityGroups = layoutSnapshot.HasDrawingGroupContexts || rootHasDrawingGroup
                    ? CaptureOpacityGroups(entry.Owner, layoutSnapshot,
                        fallbackBounds: _hasHostViewport ? _viewport : null,
                        fallbackClip: _hasHostViewport ? _viewport : null)
                    : Array.Empty<CapturedOpacityGroup>();
                double filterSupportX = FilterSupport(opacityGroups, horizontal: true);
                double filterSupportY = FilterSupport(opacityGroups, horizontal: false);
                LayoutPaintEntry projectedEntry = filterSupportX > 0 || filterSupportY > 0
                    ? layoutSnapshot.ProjectFilterPaintEntry(entry,
                        _hasHostViewport ? _viewport : entry.Clip,
                        filterSupportX, filterSupportY)
                    : layoutSnapshot.ProjectEntry(entry);
                LayoutPaintEntry captureEntry = entry;
                if (!ReferenceEquals(projectedEntry, entry))
                {
                    LogicalBounds visibleHostClip = projectedEntry.Clip;
                    LogicalBounds visibleHostAncestorClip = projectedEntry.AncestorClip;
                    if (_hasHostViewport && filterSupportX <= 0 && filterSupportY <= 0)
                    {
                        visibleHostClip = visibleHostClip.Intersect(_viewport);
                        visibleHostAncestorClip = visibleHostAncestorClip.Intersect(_viewport);
                    }
                    LogicalBounds sourceClip = displayTransform.IsInvertible
                        ? displayTransform.InverseMap(visibleHostClip)
                        : default;
                    LogicalBounds sourceAncestorClip = displayTransform.IsInvertible
                        ? displayTransform.InverseMap(visibleHostAncestorClip)
                        : default;
                    captureEntry = entry with { Clip = sourceClip, AncestorClip = sourceAncestorClip };
                }
                if (entry.Marker is { } marker) CaptureMarker(marker, captureEntry.Clip);
                else if (entry.Element is { } element) CaptureNode(element, captureEntry);
                else if (entry.Inline is { } inline) CaptureInline(inline, entry.Bounds, captureEntry.Clip);

                if (!displayTransform.IsIdentity)
                {
                    for (int index = firstDrawOrderIndex; index < drawOrder.Count; index++)
                        drawOrder[index] = drawOrder[index] with { Transform = displayTransform };
                    if (capturedControls is not null)
                        for (int index = firstCapturedControlIndex; index < capturedControls.Count; index++)
                            capturedControls[index] = capturedControls[index] with { Transform = displayTransform };
                }

                hasBlurSampling |= opacityGroups.Any(group => group.HasBlurSampling);
                if (entry.Owner is Control opacityControl &&
                    opacityGroups.Any(group => group.RequiresIsolation) && !opacityControl.SupportsOpacityGroups)
                    throw new NotSupportedException("This control cannot be drawn inside a CSS opacity, filter, or backdrop-filter group.");
                for (int index = firstDrawOrderIndex; index < drawOrder.Count; index++)
                    drawOrder[index] = drawOrder[index] with { OpacityGroups = opacityGroups };
            }
            if (ActiveTabTransferTarget is { IsDisposed: false } transferTarget &&
                transferTarget.CaptureTransferCue(this, layoutSnapshot, _hasHostViewport, _viewport,
                    _pointerInside, _pointerX, _pointerY) is { } cue) drawOrder.Add(cue);
            if (_modelRevision != revision) throw new InvalidOperationException("The UI tree changed during drawing capture; retry the paint.");
            ControlFrame frame = ControlFrame.FromOwnedLists(capturedControls, drawOrder, _visualSerial,
                requestsNextFrame || hasBlurSampling ? null : GetCaretDamageCandidate(),
                _presentationTransitions.HasActiveTransitions, requestsNextFrame);
            if (presentationCapture)
                _previousPresentationDrawOrderCapacity = GetDrawOrderCapacity(drawOrder.Count);
            return frame;
        }
        catch (Exception captureError)
        {
            try { ControlFrame.DisposeOwnedDrawings(drawOrder); }
            catch (Exception cleanupError) { throw new AggregateException("Control capture and resource cleanup both failed.", captureError, cleanupError); }
            throw;
        }

        static int GetDrawOrderCapacity(int count)
        {
            if (count == 0) return 0;
            return Math.Max(4, checked((int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)count)));
        }

        static IReadOnlyList<CapturedOpacityGroup> CaptureOpacityGroups(UiElement owner,
            BlockLayoutResult? layout = null, LogicalBounds? fallbackBounds = null,
            LogicalBounds? fallbackClip = null)
        {
            static double ScaleBlur(double? blur, double scale)
            {
                if (blur is not { } sigma || sigma <= 0 || scale <= 0) return 0;
                double maximum = double.MaxValue / 3;
                if (!double.IsFinite(scale) || sigma > maximum / scale) return maximum;
                return sigma * scale;
            }

            List<CapturedOpacityGroup>? groups = null;
            for (UiElement? current = owner; current is not null; current = current.Parent as UiElement)
            {
                double opacity = current.TryGetEffectiveStyle(StyleProperties.Opacity,
                    out EffectiveStyle<double> opacityStyle) ? opacityStyle.Value : 1;
                double? filter = current.TryGetEffectiveStyle(StyleProperties.FilterBlur,
                    out EffectiveStyle<double?> filterStyle) ? filterStyle.Value : null;
                double? backdrop = current.TryGetEffectiveStyle(StyleProperties.BackdropFilterBlur,
                    out EffectiveStyle<double?> backdropStyle) ? backdropStyle.Value : null;
                if (opacity >= 1 && filter is null && backdrop is null) continue;

                DisplayTransform transform = layout?.GetDisplayTransform(current) ?? DisplayTransform.Identity;
                bool hasFallbackGeometry = current is UiRoot ||
                    layout is null && ReferenceEquals(current, owner);
                double filterX = ScaleBlur(filter, Math.Abs(transform.ScaleX));
                double filterY = ScaleBlur(filter, Math.Abs(transform.ScaleY));
                double backdropX = ScaleBlur(backdrop, Math.Abs(transform.ScaleX));
                double backdropY = ScaleBlur(backdrop, Math.Abs(transform.ScaleY));
                RoundedBoxContour panel = default;
                LogicalBounds? clip = null;
                if (layout is not null && layout.TryGetDisplayBounds(current, out LayoutBox displayBox))
                {
                    BorderRadii radii = DrawingStyleCapture.GetBorderRadii(current);
                    RoundedBoxContour sourcePanel = RoundedBoxContour.FromRadii(
                        displayBox.BorderBox, radii);
                    panel = sourcePanel.Map(transform);
                    if (filter is not null)
                    {
                        if (layout.TryGetProjectedFilterClip(current, out LogicalBounds filterClip)) clip = filterClip;
                    }
                    else if (layout.TryGetProjectedAncestorClip(current, out LogicalBounds projectedClip)) clip = projectedClip;
                }
                else if (fallbackBounds is { } bounds && hasFallbackGeometry)
                    panel = RoundedBoxContour.FromRadii(bounds, DrawingStyleCapture.GetBorderRadii(current));

                if (clip is null && filter is null && fallbackClip is { } defaultClip && hasFallbackGeometry) clip = defaultClip;

                groups ??= [];
                groups.Add(new CapturedOpacityGroup(current, opacity, filterX, filterY,
                    backdropX, backdropY, panel, clip));
            }
            if (groups is null) return Array.Empty<CapturedOpacityGroup>();

            groups.Reverse();
            return groups;
        }

        static double FilterSupport(IReadOnlyList<CapturedOpacityGroup> groups, bool horizontal)
        {
            double support = 0;
            foreach (CapturedOpacityGroup group in groups)
            {
                double amount = horizontal ? group.FilterX : group.FilterY;
                double next = support + amount * 3;
                support = double.IsFinite(next) ? next : double.MaxValue;
            }

            return support;
        }

        void CaptureNode(UiElement element, LayoutPaintEntry entry)
        {
            LogicalBounds clip = entry.Clip;
            if (entry.DecorationOnly)
            {
                bool visible = IsVisible(element) &&
                    (element is not Control decorationControl || decorationControl.IsCaptureEligible(layoutSnapshot));
                BoxShadow? shadow = GetEffective(element, StyleProperties.BoxShadow);
                bool faceIntersects = !presentationCapture || shadow is { }
                    ? !presentationCapture || BoxShadowPainter.InkBounds(entry.Bounds, shadow).Intersects(entry.AncestorClip)
                    : entry.Bounds.Intersects(clip);
                CapturedBoxDecoration? decoration = visible && faceIntersects
                    ? DrawingStyleCapture.CaptureBoxDecoration(element,
                        suppressThemeFace: DrawingStyleCapture.UsesCompiledButtonFace(element),
                        layoutSnapshot: layoutSnapshot, borderBounds: entry.Bounds) : null;
                if (decoration is not null)
                    drawOrder.Add(new CapturedControl(null, entry.Bounds, default, decoration, false, entry.AncestorClip));
                else if (visible &&
                    (element.TryGetEffectiveStyle(StyleProperties.BackdropFilterBlur,
                        out EffectiveStyle<double?> backdrop) && backdrop.Value is > 0 ||
                     element.TryGetEffectiveStyle(StyleProperties.FilterBlur,
                        out EffectiveStyle<double?> filter) && filter.Value is > 0))
                    drawOrder.Add(new CapturedControl(null, entry.Bounds, default, null, false, entry.AncestorClip));
                if (visible && element.CanDrawFocusOutline &&
                    element.TryGetEffectiveStyle(StyleProperties.Outline, out EffectiveStyle<OutlineStyle?> outlineStyle) &&
                    element.ResolveFocusOutline(outlineStyle.Value, outlineStyle.Source) is { Width: > 0 } outline)
                {
                    if (outline.Colour is null)
                        outline = outline with { Colour = GetEffective(element, StyleProperties.Color) };
                    double offset = GetEffective(element, StyleProperties.OutlineOffset);
                    if (offset >= 0)
                    {
                        BorderRadii radii = DrawingStyleCapture.GetBorderRadii(element);
                        if (radii.IsRounded) CaptureRoundedOutline(outline, offset, radii, entry.Bounds, entry.AncestorClip);
                        else CaptureOutline(outline, offset, entry.Bounds, entry.AncestorClip);
                    }
                }
                return;
            }
            if (!entry.ContentOnly || !layoutSnapshot.TryGetDisplayBounds(element, out LayoutBox box)) return;
            bool isVisible = IsVisible(element) && (element is not Control captureControl || captureControl.IsCaptureEligible(layoutSnapshot));
            var contentBounds = new LogicalBounds(box.ContentBox.X - box.BorderBox.X,
                box.ContentBox.Y - box.BorderBox.Y, box.ContentBox.Width, box.ContentBox.Height);
            bool focused = element is Control focusedElement && ReferenceEquals(focusedElement, _focusedControl) && _keyboardFocused;
            bool hasCustomDrawing = element.HasCustomContentDrawing;
            bool hasPaintIntersection = !presentationCapture || box.BorderBox.Intersects(clip);
            if (!hasCustomDrawing && isVisible && element.CaptureCompletedLayoutDrawing(layoutSnapshot, box.ContentBox, out LogicalBounds guideClip) is { } guides)
            {
                drawOrder.Add(new CapturedControl(guides, box.BorderBox, contentBounds, null, false, guideClip));
            }
            if (element is Control control && placedControls.Contains(control))
            {
                control.EnsureSupportedWhiteSpace();
                PreparedTextLayout? preparedText = null;
                if (layoutSnapshot.TryGetPreparedText(control, out var prepared)) preparedText = prepared;
                control.PreparePointerGeometry(box.ContentBox, _prepareTextBox, _prepareEditor, captureIsCurrent);
                if (!isVisible) return;
                bool omitOffscreenLabelDrawing = false;
                if (presentationCapture && !hasPaintIntersection && !hasCustomDrawing &&
                    !control.CaptureForceDrawWhenOffscreen && preparedText is not null &&
                    element is Label stockLabel && stockLabel.CanOmitOffscreenCapture())
                {
                    omitOffscreenLabelDrawing = true;
                }
                DrawingSurfaceCapture? surfaceCapture = omitOffscreenLabelDrawing
                    ? null : control.CaptureDrawingSurface(box);
                CapturedRoundedClip? roundedClipReference = surfaceCapture?.ContentClip is { } roundedClip
                    ? new CapturedRoundedClip(roundedClip)
                    : null;
                RoundedBoxContour? roundedEditorContour = surfaceCapture?.ContentContour;
                CustomContentDrawingCapture? extension = hasCustomDrawing
                    ? element.CaptureContentDrawing(new LogicalBounds(0, 0, contentBounds.Width, contentBounds.Height),
                        _prepareTextBox, focused, control.IsPressedForContentDrawing,
                        ControlEnabledState.IsEnabled(control), presentationCapture ? paintTimestamp : null)
                    : null;
                if (presentationCapture && extension is { RequestsNextFrame: true } &&
                    ControlEnabledState.IsEnabled(control) && hasPaintIntersection)
                    requestsNextFrame = true;
                ControlDrawing? capturedBase = null;
                if (extension is not null)
                {
                    var baseContext = new ControlDrawingCaptureContext(preparedText, focused,
                        SeparateBlockDecoration: true, MeasureText: _measureText,
                        ContentBounds: new LogicalBounds(0, 0, contentBounds.Width, contentBounds.Height),
                        RoundedEditorContour: roundedEditorContour,
                        RoundedEditorTextClip: surfaceCapture?.EditorTextClip,
                        PrepareTextBox: _prepareTextBox,
                        PresentationTimestamp: presentationCapture ? paintTimestamp : null);
                    AppendExtensionDrawing(extension, element, box, contentBounds, clip, roundedClipReference,
                        control,
                        baseContext, ref capturedBase);
                }
                else if (!omitOffscreenLabelDrawing)
                    capturedBase = control.CaptureDrawing(new ControlDrawingCaptureContext(preparedText,
                        focused, SeparateBlockDecoration: true, MeasureText: _measureText,
                        ContentBounds: new LogicalBounds(0, 0, contentBounds.Width, contentBounds.Height),
                        RoundedEditorContour: roundedEditorContour,
                        RoundedEditorTextClip: surfaceCapture?.EditorTextClip,
                        PrepareTextBox: _prepareTextBox,
                        PresentationTimestamp: presentationCapture ? paintTimestamp : null));
                if (presentationCapture && capturedBase?.RequestsNextFrame == true &&
                    HasVisibleContent(box.ContentBox, clip))
                    requestsNextFrame = true;
                if (_modelRevision != revision)
                    throw new InvalidOperationException("The UI tree changed during drawing capture; retry the paint.");
                bool addToDrawOrder = extension is null && !omitOffscreenLabelDrawing;
                if (capturedControls is not null || addToDrawOrder)
                {
                    ControlDrawing? logicalDrawing = extension is { } customCapture
                        ? new CustomControlDrawing(customCapture.Commands, customCapture.Padding.Left, customCapture.Padding.Top)
                        : capturedBase;
                    var item = new CapturedControl(logicalDrawing, box.BorderBox, contentBounds, null,
                        control.CaptureForceDrawWhenOffscreen, clip, control, roundedClipReference);
                    capturedControls?.Add(item);
                    if (addToDrawOrder) drawOrder.Add(item);
                }
            }
            else if (element.HasCustomContentDrawing && isVisible)
            {
                CustomContentDrawingCapture extension = element.CaptureContentDrawing(
                    new LogicalBounds(0, 0, contentBounds.Width, contentBounds.Height), _prepareTextBox,
                    hasFocus: element.IsFocused, isPressed: element.IsPressedForContentDrawing,
                    isEnabled: ControlEnabledState.IsEnabled(element),
                    paintTimestamp: presentationCapture ? paintTimestamp : null);
                if (presentationCapture && extension.RequestsNextFrame &&
                    ControlEnabledState.IsEnabled(element) && hasPaintIntersection)
                    requestsNextFrame = true;
                ControlDrawing? ignoredBase = null;
                AppendExtensionDrawing(extension, element, box, contentBounds, clip,
                    roundedClipReference: null, control: null, baseContext: default,
                    ref ignoredBase);
            }
            else if (layoutSnapshot.PreparedInline.TryGetValue(element, out var inline))
            {
                if (ShouldCaptureInline(inline, box.BorderBox, clip, box.ContentBox))
                    drawOrder.Add(new CapturedControl(CapturePreparedInlineContent(inline),
                        box.BorderBox, contentBounds, null, false, clip));
            }

            if (isVisible)
            {
                CapturedFocusOutline? additionalInsetOutline = null;
                CapturedFocusOutline? insetOutline = element.CaptureInsetFocusOutline(box.BorderBox);
                if (element.Parent is UiElement parent)
                    insetOutline = parent.AdjustChildFocusOutline(element, layoutSnapshot,
                        insetOutline, out additionalInsetOutline);

                CaptureFocusOutline(insetOutline, entry.AncestorClip);
                CaptureFocusOutline(additionalInsetOutline, entry.AncestorClip);
            }

        void AppendExtensionDrawing(CustomContentDrawingCapture extension, UiElement element, LayoutBox box,
            LogicalBounds contentBounds, LogicalBounds clip, CapturedRoundedClip? roundedClipReference, Control? control,
            ControlDrawingCaptureContext baseContext,
            ref ControlDrawing? capturedBase)
        {
            int firstDrawOrderIndex = drawOrder.Count;
            ControlDrawing? stockDrawing = null;
            (ControlDrawing Drawing, LogicalBounds Clip)? guide = null;
            bool guideCaptured = false;
            foreach (IReadOnlyList<CustomDrawingCommand>? part in CustomContentDrawingParts.Split(extension.Commands))
            {
                if (part is not null)
                {
                    LogicalBounds paddingContent = new(contentBounds.X - extension.Padding.Left,
                        contentBounds.Y - extension.Padding.Top,
                        contentBounds.Width + extension.Padding.Left + extension.Padding.Right,
                        contentBounds.Height + extension.Padding.Top + extension.Padding.Bottom);
                    var drawing = new CustomControlDrawing(part, extension.Padding.Left, extension.Padding.Top);
                    drawOrder.Add(new CapturedControl(drawing, box.BorderBox, paddingContent, null,
                        control?.CaptureForceDrawWhenOffscreen ?? false, clip, element, roundedClipReference));
                    continue;
                }
                if (!guideCaptured)
                {
                    if (element.CaptureCompletedLayoutDrawing(layoutSnapshot, box.ContentBox,
                            out LogicalBounds completedClip) is { } completedDrawing)
                        guide = (completedDrawing, completedClip);
                    guideCaptured = true;
                }
                if (guide is { } completedGuide)
                {
                    drawOrder.Add(new CapturedControl(completedGuide.Drawing, box.BorderBox, contentBounds,
                        null, false, completedGuide.Clip, element));
                }
                if (stockDrawing is null)
                {
                    if (control is not null && control is not CustomControl)
                        stockDrawing = control.CaptureDrawing(baseContext);
                    else if (control is null && layoutSnapshot.PreparedInline.TryGetValue(element,
                                 out PreparedInlineParagraph? inline))
                        stockDrawing = CapturePreparedInline(inline);
                    capturedBase ??= stockDrawing;
                }
                if (stockDrawing is not null)
                    drawOrder.Add(new CapturedControl(stockDrawing, box.BorderBox, contentBounds, null,
                        control?.CaptureForceDrawWhenOffscreen ?? false, clip, element, roundedClipReference));
            }
            if (drawOrder.Count == firstDrawOrderIndex)
                drawOrder.Add(new CapturedControl(null, box.BorderBox, contentBounds, null, false, clip, element));
            if (capturedControls is not null && control is null &&
                !capturedControls.Any(item => ReferenceEquals(item.Origin, element)))
                capturedControls.Add(new CapturedControl(null, box.BorderBox, contentBounds, null, false, clip, element));
        }
        }

        void CaptureRoundedOutline(OutlineStyle outline, double offset, BorderRadii radii,
            LogicalBounds bounds, LogicalBounds clip)
        {
            if (clip.Width <= 0 || clip.Height <= 0 || bounds.Width <= 0 || bounds.Height <= 0) return;
            if (!radii.IsUniform)
            {
                CaptureMixedRoundedOutline(outline, offset, radii, bounds, clip);
                return;
            }
            double radius = radii.TopLeft;
            double halfWidth = bounds.Width / 2, halfHeight = bounds.Height / 2;
            double centreX = bounds.X + halfWidth, centreY = bounds.Y + halfHeight;
            double baseRadius = Math.Clamp(radius, 0, Math.Min(halfWidth, halfHeight));
            double innerHalfWidth = Math.Max(0, SaturatingAdd(halfWidth, offset));
            double innerHalfHeight = Math.Max(0, SaturatingAdd(halfHeight, offset));
            double outerHalfWidth = SaturatingAdd(innerHalfWidth, outline.Width);
            double outerHalfHeight = SaturatingAdd(innerHalfHeight, outline.Width);
            double innerRadius = Math.Clamp(SaturatingAdd(baseRadius, offset), 0,
                Math.Min(innerHalfWidth, innerHalfHeight));
            double outerRadius = Math.Clamp(SaturatingAdd(SaturatingAdd(baseRadius, offset), outline.Width), 0,
                Math.Min(outerHalfWidth, outerHalfHeight));
            if (baseRadius <= 0 || outerRadius <= 0)
            {
                CaptureOutline(outline, offset, bounds, clip);
                return;
            }

            double left = Math.Max(clip.X, SaturatingSubtract(centreX, outerHalfWidth));
            double top = Math.Max(clip.Y, SaturatingSubtract(centreY, outerHalfHeight));
            double right = Math.Min(clip.Right, SaturatingAdd(centreX, outerHalfWidth));
            double bottom = Math.Min(clip.Bottom, SaturatingAdd(centreY, outerHalfHeight));
            if (right <= left || bottom <= top) return;
            var envelope = new LogicalBounds(left, top, right - left, bottom - top);
            if (!double.IsFinite(centreX - envelope.X) || !double.IsFinite(centreY - envelope.Y)) return;
            bool outerContains = RoundedContainsRectangle(envelope, centreX, centreY,
                outerHalfWidth, outerHalfHeight, outerRadius);
            if (innerHalfWidth > 0 && innerHalfHeight > 0 &&
                RoundedContainsRectangle(envelope, centreX, centreY, innerHalfWidth, innerHalfHeight, innerRadius)) return;

            var drawing = new RoundedOutlineDrawing(centreX - envelope.X, centreY - envelope.Y,
                outerHalfWidth, outerHalfHeight, outerRadius, innerHalfWidth, innerHalfHeight, innerRadius,
                outline.Width, outerContains, outline.Colour!.Value);
            drawOrder.Add(new CapturedControl(drawing, envelope,
                new LogicalBounds(0, 0, envelope.Width, envelope.Height), null, false, clip));
        }

        void CaptureMixedRoundedOutline(OutlineStyle outline, double offset, BorderRadii radii,
            LogicalBounds bounds, LogicalBounds clip)
        {
            double xOffset = Math.Max(offset, -bounds.Width / 2d);
            double yOffset = Math.Max(offset, -bounds.Height / 2d);
            double innerWidth = Math.Max(0, SaturatingAdd(bounds.Width, xOffset * 2));
            double innerHeight = Math.Max(0, SaturatingAdd(bounds.Height, yOffset * 2));
            double innerX = SaturatingSubtract(bounds.X, xOffset);
            double innerY = SaturatingSubtract(bounds.Y, yOffset);
            double outerWidth = SaturatingAdd(innerWidth, outline.Width * 2);
            double outerHeight = SaturatingAdd(innerHeight, outline.Width * 2);
            double outerX = SaturatingSubtract(innerX, outline.Width);
            double outerY = SaturatingSubtract(innerY, outline.Width);
            if (!double.IsFinite(innerX) || !double.IsFinite(innerY) ||
                !double.IsFinite(innerWidth) || !double.IsFinite(innerHeight) ||
                !double.IsFinite(outerX) || !double.IsFinite(outerY) ||
                !double.IsFinite(outerWidth) || !double.IsFinite(outerHeight)) return;

            var innerBounds = new LogicalBounds(innerX, innerY, innerWidth, innerHeight);
            var outerBounds = new LogicalBounds(outerX, outerY, outerWidth, outerHeight);
            RoundedBoxContour baseContour = RoundedBoxContour.FromRadii(bounds, radii);
            var innerRadii = OffsetRadii(baseContour, offset);
            var outerRadii = OffsetRadii(baseContour, SaturatingAdd(offset, outline.Width));
            RoundedBoxContour inner = RoundedBoxContour.FromRadii(innerBounds, innerRadii);
            RoundedBoxContour outer = RoundedBoxContour.FromRadii(outerBounds, outerRadii);
            LogicalBounds visibleBounds = outerBounds.Intersect(clip);
            if (visibleBounds.Width <= 0 || visibleBounds.Height <= 0) return;

            var envelope = visibleBounds;
            outer = outer.Translate(-envelope.X, -envelope.Y);
            inner = inner.Translate(-envelope.X, -envelope.Y);
            var drawing = new ContourOutlineDrawing(outer, inner, outline.Colour!.Value);
            drawOrder.Add(new CapturedControl(drawing, envelope,
                new LogicalBounds(0, 0, envelope.Width, envelope.Height), null, false, clip));
        }

        static BorderRadii OffsetRadii(RoundedBoxContour contour, double offset) => new(
            OffsetRadius(contour.TopLeft.Horizontal, offset),
            OffsetRadius(contour.TopRight.Horizontal, offset),
            OffsetRadius(contour.BottomRight.Horizontal, offset),
            OffsetRadius(contour.BottomLeft.Horizontal, offset));

        static double OffsetRadius(double radius, double offset) => radius == 0
            ? 0
            : Math.Max(0, SaturatingAdd(radius, offset));

        static double SaturatingAdd(double left, double right)
        {
            double value = left + right;
            return double.IsFinite(value) ? value : right >= 0 ? double.MaxValue : -double.MaxValue;
        }

        static double SaturatingSubtract(double left, double right)
        {
            double value = left - right;
            return double.IsFinite(value) ? value : right >= 0 ? -double.MaxValue : double.MaxValue;
        }

        static bool RoundedContainsRectangle(LogicalBounds rect, double centreX, double centreY,
            double halfWidth, double halfHeight, double radius)
        {
            const double clearance = 1;
            if (halfWidth <= 0 || halfHeight <= 0) return false;
            return Contains(rect.X, rect.Y) && Contains(rect.Right, rect.Y) &&
                Contains(rect.X, rect.Bottom) && Contains(rect.Right, rect.Bottom);

            bool Contains(double x, double y)
            {
                double dx = Math.Abs(x - centreX), dy = Math.Abs(y - centreY);
                if (!double.IsFinite(dx) || !double.IsFinite(dy)) return false;
                if (dx > halfWidth || dy > halfHeight) return false;
                double cornerX = dx - halfWidth + radius, cornerY = dy - halfHeight + radius;
                if (!double.IsFinite(cornerX) || !double.IsFinite(cornerY)) return false;
                double outsideX = Math.Max(0, cornerX), outsideY = Math.Max(0, cornerY);
                double scale = Math.Max(outsideX, outsideY);
                double distance = scale == 0 ? 0 : scale * Math.Sqrt(
                    (outsideX / scale) * (outsideX / scale) + (outsideY / scale) * (outsideY / scale));
                distance += Math.Min(Math.Max(cornerX, cornerY), 0) - radius;
                return double.IsFinite(distance) && distance <= -clearance;
            }
        }

        void CaptureFocusOutline(CapturedFocusOutline? outline, LogicalBounds clip)
        {
            if (outline is not { } captured) return;
            if (captured.Radii.IsRounded)
                CaptureRoundedOutline(captured.Outline, captured.Offset, captured.Radii, captured.Bounds, clip);
            else
                CaptureOutline(captured.Outline, captured.Offset, captured.Bounds, clip, captured.FarEdgeColour);
        }

        void CaptureOutline(OutlineStyle outline, double offset, LogicalBounds bounds, LogicalBounds clip,
            RgbaColor? bottomColour = null)
        {
            if (clip.Width == 0 || clip.Height == 0) return;
            double xOffset = Math.Max(offset, -bounds.Width / 2d);
            double yOffset = Math.Max(offset, -bounds.Height / 2d);
            double innerLeft = bounds.X - xOffset;
            double innerRight = bounds.Right + xOffset;
            double innerTop = bounds.Y - yOffset;
            double innerBottom = bounds.Bottom + yOffset;
            double outerLeft = innerLeft <= clip.X ? clip.X : Math.Max(clip.X, innerLeft - outline.Width);
            double outerRight = innerRight >= clip.Right ? clip.Right : Math.Min(clip.Right, innerRight + outline.Width);
            double outerTop = innerTop <= clip.Y ? clip.Y : Math.Max(clip.Y, innerTop - outline.Width);
            double outerBottom = innerBottom >= clip.Bottom ? clip.Bottom : Math.Min(clip.Bottom, innerBottom + outline.Width);
            if (outerRight <= outerLeft || outerBottom <= outerTop) return;

            innerLeft = Math.Clamp(innerLeft, outerLeft, outerRight);
            innerRight = Math.Clamp(innerRight, outerLeft, outerRight);
            innerTop = Math.Clamp(innerTop, outerTop, outerBottom);
            innerBottom = Math.Clamp(innerBottom, outerTop, outerBottom);

            var drawing = new RectangleDrawing(outline.Colour!.Value);
            CaptureStrip(outerLeft, outerTop, outerRight, innerTop);
            if (bottomColour is { } farEdgeColour)
                CaptureStripWithDrawing(new RectangleDrawing(farEdgeColour), outerLeft, innerBottom, outerRight, outerBottom);
            else CaptureStrip(outerLeft, innerBottom, outerRight, outerBottom);
            CaptureStrip(outerLeft, innerTop, innerLeft, innerBottom);
            CaptureStrip(innerRight, innerTop, outerRight, innerBottom);

            void CaptureStrip(double left, double top, double right, double bottom) =>
                CaptureStripWithDrawing(drawing, left, top, right, bottom);

            void CaptureStripWithDrawing(ControlDrawing stripDrawing, double left, double top, double right, double bottom)
            {
                if (right <= left || bottom <= top) return;
                var strip = new LogicalBounds(left, top, right - left, bottom - top);
                drawOrder.Add(new CapturedControl(stripDrawing, strip, new LogicalBounds(0, 0, strip.Width, strip.Height),
                    null, false, strip));
            }
        }

        PreparedInlineDrawing CapturePreparedInline(PreparedInlineParagraph inline)
        {
            BlockLayout.ValidateInlineOwnerPaintStyles(inline.Owners, skip: 1);
            return CapturePreparedInlineContent(inline);
        }

        PreparedInlineDrawing CapturePreparedInlineContent(PreparedInlineParagraph inline)
        {
            RgbaColor[] palette = inline.Owners.Select(owner => owner.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> effective)
                ? effective.Value : StyleProperties.Color.InitialValue).ToArray();
            RgbaColor?[] backgrounds = inline.Owners.Select(owner => owner.TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> effective)
                ? effective.Value : StyleProperties.BackgroundColor.InitialValue).ToArray();
            bool[] visibleOwners = inline.Owners.Select(IsVisible).ToArray();
            return new PreparedInlineDrawing(inline.Text, Array.AsReadOnly(palette), Array.AsReadOnly(backgrounds),
                Array.AsReadOnly(visibleOwners));
        }

        void CaptureInline(PreparedInlineParagraph inline, LogicalBounds bounds, LogicalBounds clip)
        {
            if (!ShouldCaptureInline(inline, bounds, clip, null)) return;
            drawOrder.Add(new CapturedControl(CapturePreparedInlineContent(inline),
                bounds, new LogicalBounds(0, 0, bounds.Width, bounds.Height), null, false, clip));
        }

        void CaptureMarker(PreparedListMarker marker, LogicalBounds clip)
        {
            if (!IsVisible(marker.Owner) || presentationCapture && !marker.Bounds.Intersects(clip)) return;
            RgbaColor colour = GetEffective(marker.Owner, StyleProperties.Color);
            var bounds = marker.Bounds;
            drawOrder.Add(new CapturedControl(new PreparedLabelDrawing(marker.Text, colour), bounds,
                new LogicalBounds(0, 0, bounds.Width, bounds.Height), null, false, clip));
        }

        bool ShouldCaptureInline(PreparedInlineParagraph inline, LogicalBounds bounds, LogicalBounds clip,
            LogicalBounds? contentBounds)
        {
            BlockLayout.ValidateInlineOwnerPaintStyles(inline.Owners, skip: 1);
            if (!presentationCapture) return true;
            if (!bounds.Intersects(clip)) return false;
            return contentBounds is not { } content || content.Intersects(clip);
        }
    }

    private static ControlDrawing CaptureExtensionDrawingSequence(CustomContentDrawingCapture extension,
        Func<ControlDrawing>? captureBase)
    {
        var drawings = new List<ControlDrawing>();
        ControlDrawing? stock = null;
        bool stockCaptured = false;
        try
        {
            foreach (IReadOnlyList<CustomDrawingCommand>? part in CustomContentDrawingParts.Split(extension.Commands))
            {
                if (part is not null)
                {
                    drawings.Add(new CustomControlDrawing(part, extension.Padding.Left, extension.Padding.Top));
                    continue;
                }
                if (!stockCaptured)
                {
                    stock = captureBase?.Invoke();
                    stockCaptured = true;
                }
                if (stock is not null) drawings.Add(stock);
            }
            return drawings.Count switch
            {
                0 => new CustomControlDrawing(Array.Empty<CustomDrawingCommand>(),
                    extension.Padding.Left, extension.Padding.Top),
                1 => drawings[0],
                _ => new SequentialControlDrawing(Array.AsReadOnly(drawings.ToArray()))
            };
        }
        catch (Exception captureError)
        {
            List<Exception>? cleanupErrors = null;
            foreach (ControlDrawing drawing in drawings)
            {
                if (drawing is not IDisposable disposable) continue;
                try { disposable.Dispose(); }
                catch (Exception error) { (cleanupErrors ??= []).Add(error); }
            }
            if (cleanupErrors is { Count: > 0 })
                throw new AggregateException("Custom drawing capture and resource cleanup both failed.",
                    [captureError, .. cleanupErrors]);
            throw;
        }
    }

    internal bool IsPreviewFrameCurrent(ControlFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        VerifyOwnerThread();
        if (_disposed) return false;
        EnsureCurrent();
        return !_disposed && !_updating && !_modelDirty && !_stateChanged &&
            _blockInvalidation == UiChangeKind.None && !_presentationTransitions.HasActiveTransitions &&
            frame.VisualSerial == _visualSerial && !frame.HasActiveTransitions;
    }

    internal bool HasActiveTransitions => _presentationTransitions.HasActiveTransitions;

    internal void AdvanceTransitions(long timestamp)
    {
        VerifyOwnerThread();
        if (_disposed) return;
        if (_presentationTransitions.Advance(timestamp)) _root.NotifyChanged(UiChangeKind.Layout);
    }

    internal void CancelTransitions()
    {
        if (_disposed) return;
        _presentationTransitions.Cancel();
    }

    internal bool TryGetDisplayBounds(UiElement element, out LogicalBounds bounds)
    {
        VerifyOwnerThread();
        ThrowIfDisposed();
        EnsureCurrent();
        if (element.IsDisposed || element.OwnerThreadId != _ownerThreadId || !IsInRoot(element) ||
            _completedBlockLayout is not { } layout || !layout.TryGetProjectedBounds(element, out LayoutBox box))
        {
            bounds = default;
            return false;
        }
        bounds = box.BorderBox;
        return true;
    }

    internal bool TryGetDisplayPlacement(UiElement element, out LogicalBounds bounds, out LogicalBounds clip,
        bool completedLayoutOnly = false)
    {
        VerifyOwnerThread();
        bounds = clip = default;
        if (_disposed || completedLayoutOnly && !HasCompletedObservationLayout) return false;
        if (!completedLayoutOnly) EnsureCurrent();
        if (_disposed || element.IsDisposed || element.OwnerThreadId != _ownerThreadId || !IsInRoot(element) ||
            _completedBlockLayout is not { } layout || !TryGetProjectedGeometry(layout, element, out LayoutBox box, out clip) ||
            !IsVisible(element))
        { bounds = clip = default; return false; }
        bounds = box.BorderBox;
        clip = clip.Intersect(_viewport);
        return bounds.Intersects(clip);
    }

    internal bool TryGetLayoutPlacementForOwner(UiElement element, BlockLayoutResult? candidate,
        out LayoutBox box, out LogicalBounds clip)
    {
        box = default;
        clip = default;
        if (_disposed || element.IsDisposed || element.OwnerThreadId != _ownerThreadId ||
            element.HasDetachingNodeInSubtree() || !IsInRoot(element) ||
            !_elements.Contains(element, ReferenceEqualityComparer.Instance)) return false;
        BlockLayoutResult? layout = candidate ?? _completedBlockLayout;
        if (layout is null || !TryGetProjectedGeometry(layout, element, out LayoutBox foundBox,
                out LogicalBounds foundClip) || !IsVisible(element) ||
            candidate is not null && element is Control control && !IsPointerOperationTargetVisibleInCandidate(control))
            return false;
        box = foundBox;
        clip = foundClip;
        return true;
    }

    internal bool IsPointerOperationOwnerEligible(UiElement owner, Control target, bool checkDetachingSubtree = true) => !_disposed &&
        !owner.IsDisposed && !target.IsDisposed && owner.OwnerThreadId == _ownerThreadId &&
        target.OwnerThreadId == _ownerThreadId && owner.IsEnabled && IsInRoot(owner) &&
        _elements.Contains(owner, ReferenceEqualityComparer.Instance) &&
        _controls.Contains(target, ReferenceEqualityComparer.Instance) &&
        (!checkDetachingSubtree || !owner.HasDetachingNodeInSubtree()) && IsEnabled(target) && IsVisible(target) &&
        !HasDisabledControlAncestor(owner);

    internal bool TryGetPointerHit(double x, double y, out Control? hit)
    {
        hit = null;
        if (_disposed || !double.IsFinite(x) || !double.IsFinite(y) ||
            _hasHostViewport && !_viewport.Contains(x, y)) return false;
        hit = HitTest(x, y);
        return true;
    }

    internal bool TryGetPreviewBounds(UiElement element, out LogicalBounds bounds, out LogicalBounds clip)
    {
        VerifyOwnerThread();
        ThrowIfDisposed();
        EnsureCurrent();
        return TryGetCurrentPreviewBounds(element, out bounds, out clip);
    }

    private bool TryGetCurrentPreviewBounds(UiElement element, out LogicalBounds bounds, out LogicalBounds clip)
    {
        if (element.IsDisposed || element.OwnerThreadId != _ownerThreadId || !IsInRoot(element) ||
            _completedBlockLayout is not { } layout ||
            !TryGetProjectedGeometry(layout, element, out LayoutBox box, out clip) || !IsVisible(element))
        {
            bounds = clip = default;
            return false;
        }
        bounds = box.BorderBox;
        return bounds.Intersects(clip);
    }

    internal IReadOnlyDictionary<UiElement, (LogicalBounds Bounds, LogicalBounds Clip)>? GetPreviewPlacements()
    {
        VerifyOwnerThread();
        if (_disposed || _updating || !_usesBlockLayout) return null;
        EnsureCurrent();
        if (_disposed || _updating || _modelDirty || _stateChanged || !_usesBlockLayout || _completedBlockLayout is null)
            return null;

        var placements = new Dictionary<UiElement, (LogicalBounds Bounds, LogicalBounds Clip)>(ReferenceEqualityComparer.Instance);
        foreach (UiElement element in _elements)
            if (TryGetCurrentPreviewBounds(element, out LogicalBounds bounds, out LogicalBounds clip))
                placements.Add(element, (bounds, clip));
        return placements;
    }

    private static T GetEffective<T>(UiElement element, StyleProperty<T> property) =>
        element.TryGetEffectiveStyle(property, out EffectiveStyle<T> effective) ? effective.Value : property.InitialValue;

    internal static bool IsVisible(UiElement element) =>
        GetEffective(element, StyleProperties.Visibility) == VisibilityMode.Visible;

    private HashSet<Control> CaptureVisibleControls()
    {
        if (_usesBlockLayout && _blockPlacementMembers is { } placed)
            return new(placed.Where(IsVisible), ReferenceEqualityComparer.Instance);
        return new(_controls.Where(control =>
            (!_usesBlockLayout || IsDisplayParticipant(control)) && IsVisible(control)), ReferenceEqualityComparer.Instance);
    }

    private static bool IsDisplayParticipant(UiElement element)
    {
        for (UiNode? current = element; current is not null; current = current.Parent)
            if (current is UiElement styled && styled.StoredDisplay == LayoutDisplay.None) return false;
        return true;
    }

    private void RefreshVisibilityCandidate()
    {
        _visibilityCandidateRefreshCount++;
        _candidateVisibleControls = CaptureVisibleControls();
    }

    private bool IsVisibleForInput(Control control) =>
        (_candidateVisibleControls ?? _committedVisibleControls).Contains(control);

    private bool ResolveStyles()
        => ResolveStyles("style.resolve");

    private bool ResolveStyles(string traceLabel, bool allowPendingStateChanges = false,
        bool allowPendingLayoutChanges = false)
    {
        using var trace = UiBenchmarkTrace.Begin(_traceIdentity, traceLabel);
        HashSet<UiElement>? recordedStateElements = _usesBlockLayout ? _pendingStyleStateElements : null;
        if (_usesBlockLayout) _pendingStyleStateElements = null;
        long blockChangeVersion = _blockChangeVersion;
        bool layoutChanged;
        bool stylesResolved = true;
        LogicalBounds? styleViewport = _styleViewport ?? (_hasHostViewport ? _viewport : null);
        double? layoutViewportWidth = _hasHostViewport ? _viewport.Width : styleViewport?.Width;
        if (!styleViewport.HasValue && StyleResolver.HasViewportConditions(_root.StyleSheets, _root.ThemeStyleSheets))
        {
            stylesResolved = false;
            layoutChanged = false;
        }
        else if (_usesBlockLayout)
        {
            UiChangeKind pendingStateReasons = allowPendingLayoutChanges
                ? UiChangeKind.Layout | UiChangeKind.State | UiChangeKind.Paint
                : UiChangeKind.State | UiChangeKind.Paint;
            bool pendingStateInvalidation = (_blockInvalidation & ~pendingStateReasons) == UiChangeKind.None &&
                (!allowPendingLayoutChanges || (_blockInvalidation & UiChangeKind.Layout) != 0);
            IReadOnlySet<UiElement>? pending = allowPendingStateChanges && recordedStateElements is { Count: > 0 } &&
                pendingStateInvalidation
                ? recordedStateElements
                : null;
            layoutChanged = _styleResolver.UpdateHosted(_root, styleViewport?.Width, styleViewport?.Height, pending,
                layoutViewportWidth);
        }
        else
        {
            layoutChanged = styleViewport is { } viewport
                ? _styleResolver.Update(_root, viewport.Width, viewport.Height)
                : _styleResolver.Update(_root);
        }
        if (_usesBlockLayout && stylesResolved && blockChangeVersion == _blockChangeVersion)
            _pendingStyleStateElements = new HashSet<UiElement>(ReferenceEqualityComparer.Instance);
        return layoutChanged;
    }

    private UiElement? GetSoleLayoutPreparationOwner()
    {
        UiElement[]? owners = GetRootMembershipIndex()?.LayoutPreparationOwners;
        if (owners is null) return null;
        return owners.Length == 1 ? owners[0] : null;
    }

    private bool HasLayoutPreparationOwners() =>
        (GetRootMembershipIndex()?.LayoutPreparationOwners.Length ?? 0) != 0;

    private bool CanEstablishPendingLayoutStyleReuse()
    {
        if (!_usesBlockLayout || _disposed || _updating || _processingClassifiedChange || _stateChanged ||
            !CanReuseLayoutStylesWithSettledFocus() || _inputOwner != InputOwner.None || _dragDrop?.HasInputOperation == true ||
            !_hasViewport || _completedBlockLayout is null ||
            _blockInvalidation is not (UiChangeKind.None or UiChangeKind.Layout)) return false;
        UiElement? owner = GetSoleLayoutPreparationOwner();
        return owner is not null && !owner.IsDisposed && !owner.IsDetaching && owner.OwnerThreadId == _ownerThreadId &&
            IsInRoot(owner) && ContainsCurrentElement(owner) && IsDisplayParticipant(owner) &&
            (_blockInvalidation == UiChangeKind.None || owner.HasPendingLayoutStyleReuse);
    }

    private bool CanReuseLayoutStylesWithSettledFocus()
    {
        Control? focused = _focusedControl;
        return focused is null || !focused.IsDisposed && !focused.IsDetaching && focused.IsAttached &&
            focused.OwnerThreadId == _ownerThreadId && focused.AttachmentVersion == _focusedAttachmentVersion &&
            IsInRoot(focused) && ContainsCurrentElement(focused);
    }

    private bool IsTrackedLayoutFocusStateCurrent(Control? focused, long attachmentVersion, long focusRevision,
        UiElement? logicalFocusOwner, bool keyboardFocused) =>
        ReferenceEquals(_focusedControl, focused) && _focusedAttachmentVersion == attachmentVersion &&
        _keyboardFocusRevision == focusRevision && ReferenceEquals(_logicalFocusOwner, logicalFocusOwner) &&
        _keyboardFocused == keyboardFocused;

    private void ObserveLayoutPreparationChanges(UiNode? origin, UiChangeKind kind,
        bool classifiedReentry, bool rootAllowsPendingReuse)
    {
        if (_activeLayoutPreparationOwner is { } active)
        {
            active.ObserveLayoutPreparationChange(origin, kind, classifiedReentry, rootAllowsPendingReuse);
            return;
        }
        UiElement[]? currentOwners = GetRootMembershipIndex()?.LayoutPreparationOwners;
        if (currentOwners is not null)
        {
            foreach (UiElement element in currentOwners)
                element.ObserveLayoutPreparationChange(origin, kind, classifiedReentry, rootAllowsPendingReuse);
            return;
        }
        foreach (UiElement element in _elements)
            if (element.ParticipatesInLayoutPreparation)
                element.ObserveLayoutPreparationChange(origin, kind, classifiedReentry, rootAllowsPendingReuse);
    }

    internal void Update(LogicalBounds viewport, Func<LogicalBounds, IReadOnlyList<ControlPlacement>>? layout = null)
    {
        using var trace = UiBenchmarkTrace.Begin(_traceIdentity, "style.layout.update");
        VerifyOwnerThread();
        ThrowIfDisposed();
        if (_usesBlockLayout)
        {
            if (layout is not null) throw new ArgumentException("Shared block layout does not accept a placement callback.", nameof(layout));
            UpdateBlockLayout(viewport);
            ProcessTreeContinuations();
            _dragDrop?.ObserveTreeChanged();
            _dragDrop?.DrainPending();
            return;
        }
        bool firstHostViewport = !_hasHostViewport;
        _hasHostViewport = true;
        UpdateLegacy(viewport, layout, firstHostViewport);
        ProcessTreeContinuations();
        _dragDrop?.ObserveTreeChanged();
        _dragDrop?.DrainPending();
    }

    internal bool ResolveStylesForViewport(LogicalBounds viewport)
    {
        VerifyOwnerThread();
        ThrowIfDisposed();
        if (!double.IsFinite(viewport.Width) || viewport.Width < 0 || !double.IsFinite(viewport.Height) || viewport.Height < 0)
            throw new ArgumentOutOfRangeException(nameof(viewport));
        _pendingStyleStateElements = null;
        return _styleResolver.Update(_root, viewport.Width, viewport.Height);
    }

    internal void InvalidateTextGeometry()
    {
        VerifyOwnerThread();
        ThrowIfDisposed();
        _plainTextCache?.Clear();
        foreach (TextEditor editor in _controls.OfType<TextEditor>()) editor.InvalidateTextGeometry();
        foreach (TextBox textBox in _controls.OfType<TextBox>()) textBox.InvalidateTextGeometry();
        _blockInvalidation |= UiChangeKind.Layout;
        _modelDirty = true;
    }

    internal void InvalidateScaleDependentTextGeometry() => InvalidateTextGeometry();

    private void UpdateLegacy(LogicalBounds viewport, Func<LogicalBounds, IReadOnlyList<ControlPlacement>>? layout, bool firstHostViewport = false)
    {
        if (IsTabPageMutationInProgress()) return;
        if (_updating) throw new InvalidOperationException("Control updates cannot be reentered.");
        _updating = true;
        _candidateVisibleControls = _committedVisibleControls;
        Exception? updateFailure = null;
        try
        {
            bool viewportChanged = firstHostViewport || _viewport != viewport;
            bool callbackChanged = !ReferenceEquals(_layout, layout);
            bool modelChanged = _modelDirty;
            if (!viewportChanged && !callbackChanged && !modelChanged && !_stateChanged &&
                _blockInvalidation == UiChangeKind.None && !_presentationTransitions.HasActiveTransitions &&
                _inputOwner == InputOwner.None && _activeControl is null && _dragDrop?.HasInputOperation != true) return;

            long radiusTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
            RootPresentationTransitions.BeforeSnapshot transitionBeforeValues =
                _presentationTransitions.CaptureBefore(radiusTimestamp);
            long revision = _modelRevision;
            long changeVersion = _blockChangeVersion;
            _viewport = viewport;
            _layout = layout;

            RefreshTree();
            if (!ReconcileDetachedState()) { _modelDirty = true; _blockInvalidation |= UiChangeKind.Unknown; return; }
            RefreshActivePath();

            bool resolveStyles = modelChanged || _stateChanged || viewportChanged;
            _stateChanged = false;
            bool styleLayoutChanged = resolveStyles && ResolveStyles();

            var membership = new RootControlMembership();
            if (layout is not null && (modelChanged || styleLayoutChanged || viewportChanged || callbackChanged))
            {
                if (!ApplyLayout(viewport, layout, ref membership)) { _modelDirty = true; _blockInvalidation |= UiChangeKind.Unknown; return; }
            }
            else if (modelChanged || viewportChanged)
            {
                var current = membership.GetMembers(_controls);
                _manualPlacements.RemoveAll(placement => !current.Contains(placement.Control));
                var placed = new HashSet<Control>(_manualPlacements.Select(x => x.Control), ReferenceEqualityComparer.Instance);
                if (_controls.Any(control => !placed.Contains(control)))
                    throw new InvalidOperationException("A Control was added to the UI root without a placement. Supply a layout callback.");
            }
            RefreshVisibilityCandidate();

            if (RecomputeHover(out _, out _))
            {
                _stateChanged = false;
                bool hoverLayoutChanged = ResolveStyles();
                if (hoverLayoutChanged && layout is not null)
                {
                    if (!ApplyLayout(viewport, layout, ref membership)) { _modelDirty = true; _blockInvalidation |= UiChangeKind.Unknown; return; }
                    RecomputeHover(out _, out _);
                }
                RefreshVisibilityCandidate();
            }

            if (!ReconcileMouseButtonPressed()) return;
            EnsurePlacementsBelongToTree(_placements, membership.GetMembers(_controls));
            if (!ReconcileDetachedState(afterLayout: true)) { _modelDirty = true; _blockInvalidation |= UiChangeKind.Unknown; return; }
            if (_modelRevision == revision) _modelDirty = _stateChanged;
            if (_modelRevision == revision && _blockChangeVersion == changeVersion && !_stateChanged)
            {
                _blockInvalidation = UiChangeKind.None;
                _modelDirty = false;
            }
            HashSet<Control> committedVisibleControls = _candidateVisibleControls ?? CaptureVisibleControls();
            _presentationTransitions.Commit(transitionBeforeValues, radiusTimestamp);
            _committedVisibleControls = committedVisibleControls;
        }
        catch (Exception error) { updateFailure = error; throw; }
        finally
        {
            _candidateVisibleControls = null;
            _updating = false;
            ClearPendingLocalGeometryBatch();
            try { DrainHostedPointerCancellation(); }
            catch (Exception error)
            {
                if (updateFailure is not null) throw new AggregateException(updateFailure, error);
                throw;
            }
        }
    }

    internal void SetBounds(Control control, LogicalBounds bounds)
    {
        VerifyOwnerThread();
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(control);
        if (_usesBlockLayout)
            throw new InvalidOperationException("Control bounds are computed by shared block layout.");
        control.VerifyOwnerThread();
        if (!control.IsAttached || !IsInRoot(control) || !_controls.Contains(control, ReferenceEqualityComparer.Instance))
            throw new InvalidOperationException("The control is no longer attached to this coordinator.");
        for (var i = 0; i < _manualPlacements.Count; i++)
        {
            if (!ReferenceEquals(_manualPlacements[i].Control, control)) continue;
            if (_manualPlacements[i].Bounds == bounds) return;
            _manualPlacements[i] = new ControlPlacement(control, bounds);
            _dragDrop?.ObserveTreeChanged();
            _changed();
            _dragDrop?.DrainPending();
            return;
        }
        throw new ArgumentException("The control has no placement in this coordinator.", nameof(control));
    }

    internal bool PointerPressed(double x, double y, bool shift = false, bool control = false, bool alt = false, bool super = false,
        PointerClickInfo? clickInfo = null)
    {
        var inputPressBeforeEnsure = (Identity: _activeInputPressIdentity, Target: _activeControl, RootStamp: _activeInputPressRootStamp);
        bool dragInteractionBeforeEnsure = _dragDrop?.HasInteraction == true;
        VerifyOwnerThread(); ThrowIfDisposed();
        long pressSequence = _primaryPointerPressSequence = unchecked(_primaryPointerPressSequence + 1);
        Control? previousWordClickOwner = _wordClickCandidateOwner;
        PointerWordClickCandidate? previousWordClick = previousWordClickOwner is { IsDisposed: false, IsAttached: true }
            ? previousWordClickOwner.TakePointerWordClickCandidate() : null;
        _wordClickCandidateOwner = null;
        long gridClickInputAtPress = _inputRevision;
        long gridClickFocusAtPress = _keyboardFocusRevision;
        long gridClickInteractionAtPress = _interactionGeneration;
        foreach (DataGrid grid in _elements.OfType<DataGrid>())
            grid.PrepareGridClickCandidateForPrimaryPress(this, pressSequence, gridClickInputAtPress,
                gridClickFocusAtPress, gridClickInteractionAtPress);
        if (IsTabPageMutationInProgress()) return true;
        ResetFocusedOwnedTypeAhead();
        EnsureCurrent();
        if (dragInteractionBeforeEnsure && _dragDrop?.HasInteraction != true) return false;
        if (!IsSameOwnedInputPress(inputPressBeforeEnsure.Identity, inputPressBeforeEnsure.Target, inputPressBeforeEnsure.RootStamp)) return false;
        if (inputPressBeforeEnsure.Identity is long pendingPressId && inputPressBeforeEnsure.Target is { } pendingPressTarget &&
            !CanContinueOwnedInputPress(pendingPressTarget, pendingPressId))
        {
            CancelInput(reconciliation: true);
            return false;
        }
        CancelOwnedPointerOperationForCompetingInput();
        if (_inputOwner == InputOwner.Mouse) return false;
        if (_dragDrop?.HasInputOperation == true)
        {
            _dragDrop.Cancel(DragCompletionReason.CompetingInput);
            return _dragDrop.HasInteraction;
        }
        _inputRevision++;
        if (_inputOwner == InputOwner.Space)
        {
            long inputBeforeCancel = _inputRevision, interactionBeforeCancel = _interactionGeneration;
            CancelInput();
            if (_disposed || _inputOwner != InputOwner.None || _activeControl is not null || _activeInputPressIdentity is not null ||
                _inputRevision != unchecked(inputBeforeCancel + 1) ||
                _interactionGeneration != unchecked(interactionBeforeCancel + 1)) return _dragDrop?.HasInteraction == true;
        }
        if (_dragDrop?.PointerPressed(x, y) == true) return _dragDrop.HasInteraction;
        var inputPressBeforeHover = (Identity: _activeInputPressIdentity, Target: _activeControl, RootStamp: _activeInputPressRootStamp);
        SetPointer(x, y);
        UiElement? hitBeforeHoverElement = HitTestPrimaryActionElement(x, y);
        Control? hitBeforeHover = hitBeforeHoverElement as Control;
        Button? ownedButtonBeforeHover = hitBeforeHover as Button;
        UiElement? ownedButtonOwnerBeforeHover = ownedButtonBeforeHover?.GetOwnedButtonPressOwner();
        OwnedButtonPressStart ownedButtonAdmissionStart = new(true, x, y, shift && !alt && !super,
            control && !alt && !super, !shift && !control && !alt && !super,
            null, _inputRevision, _keyboardFocusRevision, _interactionGeneration, _keyboardFocused, this,
            ownedButtonOwnerBeforeHover, shift, control, alt, super);
        OwnedButtonStartAdmission ownedButtonDecision = ownedButtonOwnerBeforeHover is null
            ? OwnedButtonStartAdmission.Accept()
            : ownedButtonOwnerBeforeHover.CaptureOwnedButtonStartAdmission(ownedButtonBeforeHover!, ownedButtonAdmissionStart);
        bool OwnedButtonAdmissionCurrent() => ownedButtonDecision.IsCurrent(ownedButtonOwnerBeforeHover, ownedButtonBeforeHover);
        UiElement? pointerOperationOwnerBeforeHover = hitBeforeHover is { } publicHit
            ? ResolvePublicHitOwner(publicHit, includeHit: true) : null;
        PointerOwnerGeometry? pointerOperationGeometryBeforeHover = null;
        object? pointerOperationAdmissionBeforeHover = null;
        if (pointerOperationOwnerBeforeHover is { } pointerOwner &&
            TryCapturePointerOwnerGeometry(hitBeforeHover!, null, out PointerOwnerGeometry pointerGeometry))
        {
            pointerOperationGeometryBeforeHover = pointerGeometry;
            pointerOperationAdmissionBeforeHover = pointerOwner.CaptureOwnedPointerOperationAdmission(hitBeforeHover!,
                x, y, pointerGeometry.Bounds, pointerGeometry.DrawingBounds, pointerGeometry.Clip,
                _hasHostViewport, _viewport, this);
        }
        UiElement? ownedInputPressTargetBeforeHover = hitBeforeHoverElement?.ResolvePressTarget();
        object? ownedInputPressAdmissionBeforeHover = null;
        if (ownedInputPressTargetBeforeHover is Button)
            ownedInputPressAdmissionBeforeHover = ownedButtonDecision.Receipt is OwnedButtonInputPressAdmission
                ? ownedButtonDecision.Receipt : null;
        else if (ownedInputPressTargetBeforeHover is { } inputTarget &&
            TryGetSourcePointer(inputTarget, x, y, out double inputSourceX, out double inputSourceY))
            ownedInputPressAdmissionBeforeHover = inputTarget.CaptureInputPressAdmission(
                this, pointer: true, inputSourceX, inputSourceY, shift, control, alt, super);
        ObserveInputPointerTarget(hitBeforeHover, !shift && !control && !alt && !super);
        bool OwnedInputPressAdmissionCurrent(bool afterFocus) => ownedInputPressTargetBeforeHover is null ||
            ownedInputPressTargetBeforeHover.IsInputPressAdmissionCurrent(ownedInputPressAdmissionBeforeHover, this, afterFocus);
        long hitAttachmentVersionBeforeHover = hitBeforeHoverElement?.AttachmentVersion ?? 0;
        Control? pointerGestureTargetBeforeHover = hitBeforeHover?.ResolvePointerGestureTarget();
        long pointerInteractionRevisionBeforeHover = pointerGestureTargetBeforeHover?.PointerInteractionRevision ?? 0;
        Control? operationDisableTarget = pointerOperationOwnerBeforeHover is not null &&
            pointerOperationAdmissionBeforeHover is not null
                ? pointerOperationOwnerBeforeHover.GetOwnedPointerOperationDisableTarget(hitBeforeHover!, pointerOperationAdmissionBeforeHover)
                : null;
        DisableRevisionStamp? pressDisableStamp = hitBeforeHoverElement is null ? null : hitBeforeHover is { } controlHit
            ? CaptureDisableRevisionStamp(controlHit, operationDisableTarget)
            : CaptureDisableRevisionStamp(hitBeforeHoverElement);
        object? menuHeaderOwnerAdmission = hitBeforeHover is Button hitButton && IsMenuBarHeaderControl(hitButton)
            ? ownedInputPressAdmissionBeforeHover
            : null;
        long inputRevisionBeforeHover = _inputRevision;
        long interactionBeforeHover = _interactionGeneration;
        long focusRevisionBeforeHover = _keyboardFocusRevision;
        bool PointerPressHoverCurrent() => !_disposed && _inputOwner == InputOwner.None && _activeControl is null &&
            IsSameOwnedInputPress(inputPressBeforeHover.Identity, inputPressBeforeHover.Target, inputPressBeforeHover.RootStamp) && _inputRevision == inputRevisionBeforeHover &&
            _interactionGeneration == interactionBeforeHover && _keyboardFocusRevision == focusRevisionBeforeHover &&
            (pointerOperationAdmissionBeforeHover is null || pointerOperationOwnerBeforeHover is { } operationOwner &&
                operationOwner.IsOwnedPointerOperationAdmissionCurrent(hitBeforeHover!, pointerOperationAdmissionBeforeHover, this)) &&
            OwnedButtonAdmissionCurrent() &&
            OwnedInputPressAdmissionCurrent(afterFocus: false) &&
            (pointerGestureTargetBeforeHover is null ||
                pointerGestureTargetBeforeHover.IsPointerGestureAdmissionCurrent(pointerInteractionRevisionBeforeHover));
        if (!SetHoverAtGuarded(x, y, PointerPressHoverCurrent)) return true;
        if (!IsSameOwnedInputPress(inputPressBeforeHover.Identity, inputPressBeforeHover.Target, inputPressBeforeHover.RootStamp)) return true;
        if (pressDisableStamp is { IsCurrent: false }) return true;
        if (!OwnedButtonAdmissionCurrent()) return true;
        UiElement? hitElement = HitTestPrimaryActionElement(x, y);
        Control? hit = hitElement as Control;
        if (!ReferenceEquals(hitElement, hitBeforeHoverElement) || (hitElement?.AttachmentVersion ?? 0) != hitAttachmentVersionBeforeHover) return true;
        _activeDisableRevisionStamp = pressDisableStamp;
        LogicalBounds? hostedContentBounds = hit is null ? null : GetContentBounds(hit);
        bool hostedPointerIsInsideContent = hostedContentBounds is { } sourceBounds &&
            TryGetLocalPointer(hit!, x, y, sourceBounds, out double hostedLocalX, out double hostedLocalY) &&
            hostedLocalX >= 0 && hostedLocalY >= 0 && hostedLocalX < sourceBounds.Width && hostedLocalY < sourceBounds.Height;
        if (_pendingHostedPointerCancellation is null && hit is IControlPointerGestureTarget hostedPointer && hostedPointer.HasPointerPressedHandler &&
            IsEnabled(hit) && IsVisibleForInput(hit) && IsPlacementHit(hit, x, y) &&
            hostedPointerIsInsideContent && ReferenceEquals(HitTest(x, y, pointerAction: true), hit))
        {
            Control originalHit = hit;
            long originalAttachment = hit.AttachmentVersion;
            DisableRevisionStamp? originalDisableStamp = pressDisableStamp;
            EnsureCurrentForHostedPointer();
            if (!PointerPressHoverCurrent() || !ReferenceEquals(HitTest(x, y, pointerAction: true), originalHit) ||
                originalHit.AttachmentVersion != originalAttachment ||
                !Nullable.Equals(_activeDisableRevisionStamp, originalDisableStamp) ||
                originalDisableStamp is { IsCurrent: false } ||
                !hostedPointer.HasPointerPressedHandler || !IsEnabled(originalHit) || !IsVisibleForInput(originalHit) ||
                !IsPlacementHit(originalHit, x, y) || !TryGetLocalPointer(originalHit, x, y,
                    GetContentBounds(originalHit), out double originalLocalX, out double originalLocalY) ||
                originalLocalX < 0 || originalLocalY < 0 || originalLocalX >= GetContentBounds(originalHit).Width ||
                originalLocalY >= GetContentBounds(originalHit).Height) return true;
            _hostedPointerTarget = hostedPointer;
            _hostedPointerControl = hit;
            _hostedPointerAttachment = hit.AttachmentVersion;
            _activeControl = hit;
            _activeAttachmentVersion = hit.AttachmentVersion;
            SetInputOwner(InputOwner.Mouse);
            long gesture = _hostedPointerGeneration = unchecked(_hostedPointerGeneration + 1);
            LogicalBounds contentBounds = GetContentBounds(hit);
            if (!TryGetLocalPointer(hit, x, y, contentBounds, out double localX, out double localY))
            {
                CancelInput(reconciliation: true);
                return true;
            }
            try
            {
                _hostedPointerCallbackDepth++;
                try { hostedPointer.RaisePointerPressed(localX, localY); }
                finally { _hostedPointerCallbackDepth--; }
                EnsureCurrentForHostedPointer();
                if (IsHostedPointerGesture(hostedPointer, gesture) && !IsCurrentHostedPointerTarget())
                    CancelInput(reconciliation: true);
            }
            catch (Exception error) { ThrowAfterHostedPointerCancellation(hostedPointer, gesture, error); }
            finally { DrainHostedPointerCancellation(); }
            return IsHostedPointerGesture(hostedPointer, gesture);
        }
        if (pointerOperationAdmissionBeforeHover is { } pointerOperationAdmission &&
            pointerOperationOwnerBeforeHover is { } pointerOperationOwner && hit is { } pointerOperationTarget &&
            pointerOperationGeometryBeforeHover is { } admittedGeometry)
        {
            if (!pointerOperationOwner.IsOwnedPointerOperationAdmissionCurrent(pointerOperationTarget,
                pointerOperationAdmission, this)) return true;
            EnsureCurrent();
            if (_disposed || _inputOwner != InputOwner.None || _activeControl is not null ||
                !ReferenceEquals(HitTest(x, y), pointerOperationTarget) ||
                !pointerOperationOwner.IsOwnedPointerOperationAdmissionCurrent(pointerOperationTarget,
                    pointerOperationAdmission, this) ||
                !TryCapturePointerOwnerGeometry(pointerOperationTarget, null, out PointerOwnerGeometry currentGeometry) ||
                currentGeometry != admittedGeometry) return true;
            long registrationInputRevision = inputRevisionBeforeHover;
            long registrationFocusRevision = focusRevisionBeforeHover;
            long registrationInteractionGeneration = interactionBeforeHover;
            if (pointerOperationOwner.TryGetOwnedPointerOperationFocusTarget(pointerOperationTarget,
                pointerOperationAdmission, this, out Control? operationFocusTarget))
            {
                if (operationFocusTarget is null || !PointerPressHoverCurrent() ||
                    !pointerOperationOwner.IsOwnedPointerOperationAdmissionCurrent(pointerOperationTarget,
                        pointerOperationAdmission, this) ||
                    !RequestOwnedOperationFocus(operationFocusTarget)) return true;
                // Keep the successful focus result itself as the registration authority across layout.
                long focusResultInputRevision = _inputRevision;
                long focusResultFocusRevision = _keyboardFocusRevision;
                long focusResultInteractionGeneration = _interactionGeneration;
                EnsureCurrent();
                if (_disposed || _inputOwner != InputOwner.None || _activeControl is not null ||
                    _inputRevision != focusResultInputRevision || _keyboardFocusRevision != focusResultFocusRevision ||
                    _interactionGeneration != focusResultInteractionGeneration ||
                    !ReferenceEquals(_focusedControl, operationFocusTarget) ||
                    !ReferenceEquals(HitTest(x, y), pointerOperationTarget) ||
                    pointerOperationTarget.IsDisposed || pointerOperationTarget.AttachmentVersion != hitAttachmentVersionBeforeHover ||
                    pressDisableStamp is not { IsCurrent: true } ||
                    !pointerOperationOwner.IsOwnedPointerOperationAdmissionCurrentAfterFocus(pointerOperationTarget,
                        pointerOperationAdmission, this) ||
                    !TryCapturePointerOwnerGeometry(pointerOperationTarget, null, out currentGeometry) ||
                    currentGeometry != admittedGeometry) return true;
                registrationInputRevision = focusResultInputRevision;
                registrationFocusRevision = focusResultFocusRevision;
                registrationInteractionGeneration = focusResultInteractionGeneration;
            }
            if (!pointerOperationOwner.TryBeginOwnedPointerOperation(pointerOperationTarget, pointerOperationAdmission,
                x, y, _hasHostViewport, _viewport, this, out object? token)) return true;
            if (token is null) return true;
            if (!TryRegisterPhysicalPointerCapture(pointerOperationOwner, token, pointerOperationTarget,
                registrationInputRevision, registrationFocusRevision, registrationInteractionGeneration,
                pressDisableStamp, out PhysicalPointerCaptureState physicalCapture))
            {
                pointerOperationOwner.AbandonOwnedPointerOperationBegin(pointerOperationAdmission, token, this);
                return true;
            }
            if (!pointerOperationOwner.CompleteOwnedPointerOperationBegin(pointerOperationAdmission, token,
                x, y, physicalCapture, this))
            {
                if (!pointerOperationOwner.CancelOwnedPointerOperation(token, this, reconciliation: true))
                    CancelPhysicalPointerCapture(pointerOperationOwner, token, pointerOperationTarget,
                        physicalCapture.TargetAttachment, physicalCapture.PressSequence);
                return true;
            }
            return true;
        }
        // Every primary press already retired the prior candidate.
        Control? focus = null;
        if (hit is Control hitControl && IsEnabled(hitControl) &&
            hitControl.ResolveInputFocusTarget() is Control)
            focus = hitControl is Button ownedButton && ownedButton.ResolveLogicalFocusOwner() is not null ? ownedButton :
                hitControl.ResolveInputFocusTarget() as Control ?? hitControl;
        bool registeredMenuHeaderHit = hit is Button candidateHeader && IsMenuBarHeaderControl(candidateHeader);
        Button.MenuBarPressAdmission? menuHeaderAdmission = null;
        if (registeredMenuHeaderHit && hit is Button menuHeaderAtAdmission)
        {
            if (!menuHeaderAtAdmission.BeginMenuBarPointerPress(this, _menuBarRegistrationId,
                out Button.MenuBarPressAdmission admittedMenuAdmission)) return true;
            menuHeaderAdmission = admittedMenuAdmission;
        }
        long menuOperationSerial = menuHeaderAdmission?.OperationSerial ?? 0;
        long menuRegistrationId = menuHeaderAdmission?.RegistrationId ?? 0;
        long hitAttachmentVersion = hitAttachmentVersionBeforeHover;
        Control? priorFocus = _focusedControl;
        long focusRevisionBefore = _keyboardFocusRevision, interactionBefore = _interactionGeneration;
        Control? expectedFocus = focus is Button requestedButton
            ? requestedButton.ResolveInputFocusTarget() as Control ?? requestedButton
            : focus;
        bool preserveOwnedButtonFocus = hit is Button pressedButton &&
            ownedInputPressAdmissionBeforeHover is OwnedButtonInputPressAdmission pressAdmission &&
            pressAdmission.Owner.ShouldPreserveOwnedButtonPointerFocus(pressedButton, priorFocus);
        if (preserveOwnedButtonFocus)
            expectedFocus = priorFocus;

        bool focusRequestCompleted = preserveOwnedButtonFocus || SetFocusedControl(focus,
            NumericFocusDisposition.Commit, menuOperationSerial, menuRegistrationId,
            ownerSourceAdmission: ownedInputPressTargetBeforeHover is null ? null :
                () => OwnedInputPressAdmissionCurrent(afterFocus: false),
            ownerTargetAdmission: ownedInputPressTargetBeforeHover is null ? null :
                () => OwnedInputPressAdmissionCurrent(afterFocus: true));
        if (menuHeaderOwnerAdmission is not null && !focusRequestCompleted)
        { return true; }
        // LinkLabel, CustomControl and RadioButton resolve focus to themselves, so the old resolved-focus and original-hit checks meet here.
        if (focus is not null && !focus.ContinuePointerPressAfterFocus(focusRequestCompleted))
        { return true; }
        if (registeredMenuHeaderHit && !focusRequestCompleted)
        { return true; }
        if (_disposed) return true;
        EnsureCurrent();
        long expectedFocusRevision = ReferenceEquals(priorFocus, expectedFocus) ? focusRevisionBefore : unchecked(focusRevisionBefore + 1);
        if (_inputOwner != InputOwner.None || _keyboardFocusRevision != expectedFocusRevision ||
            _interactionGeneration != interactionBefore || !ReferenceEquals(_focusedControl, expectedFocus) ||
            registeredMenuHeaderHit && (_menuOperationSerial != menuOperationSerial ||
                _menuBarRegistrationId != menuRegistrationId || hit is not Button currentMenuHeader ||
                !IsMenuBarHeaderControl(currentMenuHeader)) ||
            hit is not null &&
            (hit.IsDisposed || hit.AttachmentVersion != hitAttachmentVersion || !IsInRoot(hit) ||
             !_controls.Contains(hit, ReferenceEqualityComparer.Instance) || !IsEnabled(hit) || !HasPlacement(hit) ||
             !ReferenceEquals(HitTest(x, y, pointerAction: true), hit)) ||
            hitElement is { } currentPrimaryElement &&
                (!IsCurrentOrdinaryPressTarget(currentPrimaryElement, hitAttachmentVersion, pressDisableStamp) ||
                 !ReferenceEquals(HitTestPrimaryActionElement(x, y), currentPrimaryElement)) ||
            !OwnedButtonAdmissionCurrent() ||
            !OwnedInputPressAdmissionCurrent(afterFocus: true) ||
            pointerGestureTargetBeforeHover is not null &&
                !pointerGestureTargetBeforeHover.IsPointerGestureAdmissionCurrent(pointerInteractionRevisionBeforeHover))
        { return true; }
        if (pressDisableStamp is { IsCurrent: false }) return true;
        _activeDisableRevisionStamp = pressDisableStamp;
        long pressInputRevision = _inputRevision;
        bool PressSourceCurrent() => !_disposed && pressDisableStamp?.IsCurrent == true &&
            Nullable.Equals(_activeDisableRevisionStamp, pressDisableStamp) && _inputOwner == InputOwner.None &&
            _activeControl is null && _interactionGeneration == interactionBefore && _inputRevision == pressInputRevision &&
            _keyboardFocusRevision == expectedFocusRevision;
        if (hitElement is { } ownedCandidate && ownedCandidate is not Button &&
            ownedCandidate.ResolvePointerGestureTarget() is null &&
            ReferenceEquals(ownedInputPressTargetBeforeHover, ownedCandidate) &&
            ReferenceEquals(ownedCandidate.ResolvePressTarget(), ownedCandidate))
        {
            SetInputOwner(InputOwner.Mouse);
            if (!TryBeginOwnedInputPress(ownedCandidate, InputOwner.Mouse, expectedFocusRevision, pressInputRevision,
                pressDisableStamp, admission: ownedInputPressAdmissionBeforeHover))
                CancelInput(reconciliation: true);
            return true;
        }
        if (hit is Control gestureHit && gestureHit.ResolvePointerGestureTarget() is { } pointerTarget &&
            IsEnabled(pointerTarget))
        {
            LogicalBounds bounds = default;
            if (pointerTarget is TextBox or TextEditor)
            {
                bounds = GetContentBounds(pointerTarget);
                pointerTarget.PreparePointerGeometry(bounds, _prepareTextBox, _prepareEditor, () => !_disposed);
            }
            if (!TryGetSourcePointer(pointerTarget, x, y, out double sourceX, out double sourceY))
            {
                CancelInput(reconciliation: true);
                return true;
            }
            if (!PressSourceCurrent() || !ReferenceEquals(pointerTarget, pointerGestureTargetBeforeHover) ||
                !pointerTarget.IsPointerGestureAdmissionCurrent(pointerInteractionRevisionBeforeHover))
            { return true; }
            LogicalBounds clip = bounds;
            PointerClickInfo? ownerClickInfo = null;
            if (TryGetTextPointerAutoScrollPlacement(pointerTarget, out LogicalBounds textBounds, out LogicalBounds textClip) &&
                textBounds == bounds)
            {
                clip = textClip;
                ownerClickInfo = pointerTarget.PreparePointerClickInfo(clickInfo, sourceX, sourceY, bounds, clip,
                    !shift && !control && !alt && !super);
                if (!ReferenceEquals(HitTest(x, y), pointerTarget)) ownerClickInfo = null;
            }
            bool wordClickSecondClick = previousWordClick is { } previousClick && clickInfo is { } currentClick &&
                ownerClickInfo is not null && ReferenceEquals(previousWordClickOwner, pointerTarget) &&
                previousClick.Attachment == pointerTarget.AttachmentVersion &&
                unchecked(currentClick.Timestamp - previousClick.ClickInfo.Timestamp) <= previousClick.ClickInfo.TimeLimitMilliseconds &&
                Math.Abs(sourceX - previousClick.X) <= previousClick.ClickInfo.RadiusX &&
                Math.Abs(sourceY - previousClick.Y) <= previousClick.ClickInfo.RadiusY;
            SetInputOwner(InputOwner.Mouse);
            long identity = pointerTarget.GetPointerGestureIdentity(pressSequence, _interactionGeneration);
            _activeControl = pointerTarget;
            _activeAttachmentVersion = pointerTarget.AttachmentVersion;
            PointerGestureCapture capture = _activePointerGestureCapture = new(pointerTarget, identity);
            InputPressRootStamp rootStamp = new(_inputRevision, _keyboardFocusRevision);
            long ownerRevision = pointerInteractionRevisionBeforeHover;
            bool rootAdmission() => IsCurrentPointerGestureRoot(capture, _activeAttachmentVersion, rootStamp,
                unchecked(interactionBefore + 1), pressDisableStamp) &&
                pointerTarget.IsPointerGestureAdmissionCurrent(ownerRevision);
            bool gestureCurrent() => IsCurrentPointerGestureCapture(capture, _activeAttachmentVersion, rootStamp,
                unchecked(interactionBefore + 1), pressDisableStamp) && IsCurrent(pointerTarget, _activeAttachmentVersion) &&
                pointerTarget.IsPointerGestureBeginCurrent(ownerRevision);
            Action publishPointerPath = () => SetActivePath(pointerTarget);
            Func<LogicalBounds> resolvePointerBounds = () => GetContentBounds(pointerTarget);
            bool pointerInteractionStarted;
            try
            {
                pointerInteractionStarted = pointerTarget.BeginPointerInteraction(identity,
                    rootStamp, sourceX, sourceY, bounds, rootAdmission, gestureCurrent, publishPointerPath, resolvePointerBounds,
                    ownerClickInfo, shift, clip, wordClickSecondClick);
            }
            catch (Exception beginError)
            {
                CancelPointerGestureCaptureAfterFailure(pointerTarget, identity, beginError);
                throw;
            }
            if (!pointerInteractionStarted)
            {
                CancelPointerGestureCaptureIfOwned(pointerTarget, identity);
                return true;
            }
            _changed();
            return true;
        }
        if (hit is not Button button || !IsEnabled(button)) return false;
        _activeControl = button;
        _activeAttachmentVersion = button.AttachmentVersion;
        OwnedButtonPressStart buttonPressStart = new(true, x, y, shift && !alt && !super,
            control && !alt && !super, !shift && !control && !alt && !super, ownedButtonDecision.Receipt,
            pressInputRevision, expectedFocusRevision, unchecked(_interactionGeneration + 1), _keyboardFocused, this,
            ownedButtonOwnerBeforeHover);
        SetInputOwner(InputOwner.Mouse);
        long compositePressInputRevision = _inputRevision;
        long compositePressFocusRevision = _keyboardFocusRevision;
        long compositePressInteractionGeneration = _interactionGeneration;
        long compositePressAttachment = _activeAttachmentVersion;
        if (registeredMenuHeaderHit)
        {
            MenuInputState activeState = CaptureMenuInputState();
            if (menuHeaderAdmission is not { } admittedMenuAdmission ||
                !button.BeginMenuBarButtonPress(this, admittedMenuAdmission, menuHeaderOwnerAdmission, expectedFocus,
                    expectedFocusRevision, _interactionGeneration, InputOwner.Mouse, activeState))
            {
                if (IsMenuInputStateCurrent(activeState) && IsCurrentCompositeButtonPress(button, InputOwner.Mouse,
                    compositePressAttachment, compositePressInputRevision, compositePressFocusRevision,
                    compositePressInteractionGeneration)) CancelInput(reconciliation: true);
            }
            return true;
        }
        if (!TryBeginOwnedInputPress(button, InputOwner.Mouse, expectedFocusRevision, pressInputRevision, pressDisableStamp,
            admission: ownedInputPressAdmissionBeforeHover, buttonPressStart: buttonPressStart,
            preservedFocus: preserveOwnedButtonFocus ? priorFocus : null)) CancelInput(reconciliation: true);
        return true;
    }

    internal void PointerMoved(double x, double y)
    {
        VerifyOwnerThread(); ThrowIfDisposed();
        Button? ownedPressButton = _inputOwner == InputOwner.Mouse && _activeInputPressIdentity is not null
            ? _activeControl as Button : null;
        long? ownedPressIdentity = ownedPressButton is null ? null : _activeInputPressIdentity;
        ObserveInputPointerMove(x, y);
        if (ownedPressButton is not null && ownedPressIdentity is long pressIdentity &&
            _inputOwner == InputOwner.Mouse && _activeInputPressIdentity == pressIdentity &&
            ReferenceEquals(_activeControl, ownedPressButton))
            if (ownedPressButton.UpdateOwnedButtonPress(this, pressIdentity, x, y)) return;
        if (_elements.OfType<DataGrid>().Any(grid => grid.IsGridClickCandidateMoved(x, y)))
            ClearGridClickCandidate();
        if (_hostedPointerTarget is { } hostedPointer)
        {
            long gesture = _hostedPointerGeneration;
            try { EnsureCurrentForHostedPointer(); }
            catch (Exception error) { ThrowAfterHostedPointerCancellation(hostedPointer, gesture, error); }
            if (!IsHostedPointerGesture(hostedPointer, gesture)) return;
            if (!IsCurrentHostedPointerTarget()) { CancelInput(reconciliation: true); return; }
            if (double.IsFinite(x) && double.IsFinite(y))
            {
                Control hostedControl = _hostedPointerControl!;
                LogicalBounds bounds = GetContentBounds(hostedControl);
                if (!TryGetLocalPointer(hostedControl, x, y, bounds,
                    out double localX, out double localY))
                {
                    CancelInput(reconciliation: true);
                    return;
                }
                try
                {
                    _hostedPointerCallbackDepth++;
                    try { hostedPointer.RaisePointerMoved(localX, localY); }
                    finally { _hostedPointerCallbackDepth--; }
                    EnsureCurrentForHostedPointer();
                    if (IsHostedPointerGesture(hostedPointer, gesture) && !IsCurrentHostedPointerTarget())
                        CancelInput(reconciliation: true);
                }
                catch (Exception error) { ThrowAfterHostedPointerCancellation(hostedPointer, gesture, error); }
                finally { DrainHostedPointerCancellation(); }
            }
            return;
        }
        if (_dragDrop?.HasInputOperation == true)
        {
            long dragSession = _dragDrop.SessionId;
            try { EnsureCurrent(); }
            catch (Exception error) { _dragDrop.FailInputOperation(dragSession, error); throw; }
            _dragDrop.PointerMovedForSession(dragSession, x, y);
            return;
        }
        if (_activePhysicalPointerOwner is { } ownedPointerOwner && _activePhysicalPointerToken is { } ownedPointerToken &&
            ownedPointerOwner.OwnsPointerOperationToken(ownedPointerToken))
        {
            if (!ownedPointerOwner.MoveOwnedPointerOperation(ownedPointerToken, x, y, this) &&
                ReferenceEquals(_activePhysicalPointerOwner, ownedPointerOwner) &&
                ReferenceEquals(_activePhysicalPointerToken, ownedPointerToken))
                CancelInput(reconciliation: true);
            return;
        }
        PointerGestureCapture? pointerGestureCaptureBeforeMove = _activePointerGestureCapture;
        long pointerGestureAttachment = _activeAttachmentVersion;
        var inputPressBeforeEnsure = (Identity: _activeInputPressIdentity, Target: _activeControl, RootStamp: _activeInputPressRootStamp);
        long inputPressAttachmentBeforeEnsure = _activeAttachmentVersion;
        Button.MenuBarPressReceipt? menuPress = ActiveMenuBarPress;
        Button? menuHeader = _activeButton is { } activeButton && menuPress is { } capturedMenuPress &&
            capturedMenuPress.RegistrationId == _menuBarRegistrationId && IsMenuBarHeaderControl(activeButton)
                ? activeButton : null;
        MenuInputState menuState = menuPress?.Current ?? default;
        if (menuHeader is not null && !IsMenuInputStateCurrent(menuState)) return;
        InputOwner ownerBeforeEnsure = _inputOwner;
        DisableRevisionStamp? disableStampBeforeEnsure = _activeDisableRevisionStamp;
        UiElement? activeControlBeforeEnsure = _activeControl;
        long pointerGestureIdentity = pointerGestureCaptureBeforeMove?.Identity ?? 0;
        Control? pointerGestureOperation = ownerBeforeEnsure == InputOwner.Mouse ? pointerGestureCaptureBeforeMove?.Owner : null;
        long pointerInteractionRevisionBeforeEnsure = pointerGestureOperation?.PointerInteractionRevision ?? 0;
        long inputRevisionBeforeEnsure = _inputRevision;
        long focusRevisionBeforeEnsure = _keyboardFocusRevision;
        long interactionBeforeEnsure = _interactionGeneration;
        EnsureCurrent();
        if (!IsSameOwnedInputPress(inputPressBeforeEnsure.Identity, inputPressBeforeEnsure.Target, inputPressBeforeEnsure.RootStamp)) return;
        if (inputPressBeforeEnsure.Identity is long ensuredPressId && inputPressBeforeEnsure.Target is { } ensuredPressTarget &&
            !CanContinueOwnedInputPress(ensuredPressTarget, ensuredPressId))
        { CancelInput(reconciliation: true); return; }
        if (ownerBeforeEnsure != InputOwner.None && disableStampBeforeEnsure is { IsCurrent: false })
        {
            if (Nullable.Equals(_activeDisableRevisionStamp, disableStampBeforeEnsure)) CancelInput(reconciliation: true);
            return;
        }
        if (menuHeader is not null && (!ReferenceEquals(_activeButton, menuHeader) || menuPress is not { } originalMenuPress ||
            !menuHeader.IsCurrentMenuBarPress(originalMenuPress, menuState) ||
            !IsMenuBarHeaderControl(menuHeader) || _menuBarRegistrationId != originalMenuPress.RegistrationId ||
            !IsMenuInputStateCurrent(menuState))) return;
        bool pointerGestureCaptureAdvanced = false;
        if (_inputOwner == InputOwner.Mouse)
        {
            long previousInputRevision = _inputRevision;
            bool captureUnchanged = ownerBeforeEnsure == InputOwner.Mouse && previousInputRevision == inputRevisionBeforeEnsure &&
                _interactionGeneration == interactionBeforeEnsure;
            bool advanceOwnedInputPress = captureUnchanged && inputPressBeforeEnsure.Identity is long movingPressIdentity &&
                inputPressBeforeEnsure.Target is { } movingPressTarget && _activeInputPressIdentity == movingPressIdentity &&
                ReferenceEquals(_activeControl, movingPressTarget) && _activeInputPressRootStamp == inputPressBeforeEnsure.RootStamp &&
                inputPressBeforeEnsure.RootStamp.InputRevision == previousInputRevision &&
                inputPressBeforeEnsure.RootStamp.FocusRevision == _keyboardFocusRevision &&
                movingPressTarget.AttachmentVersion == inputPressAttachmentBeforeEnsure &&
                movingPressTarget.CanContinueInputPress(movingPressIdentity, inputPressBeforeEnsure.RootStamp,
                    new(_inputRevision, _keyboardFocusRevision));
            bool advancePointerGestureCapture = captureUnchanged && pointerGestureOperation is not null &&
                IsCurrentPointerGestureCapture(pointerGestureCaptureBeforeMove!, pointerGestureAttachment,
                    new(previousInputRevision, _keyboardFocusRevision), interactionBeforeEnsure, disableStampBeforeEnsure) &&
                IsCurrent(pointerGestureOperation, pointerGestureAttachment);
            _inputRevision++;
            if (advancePointerGestureCapture && pointerGestureOperation is not null)
            {
                pointerGestureCaptureAdvanced = AdvancePointerGestureCapture(pointerGestureCaptureBeforeMove!,
                    pointerGestureAttachment, new(previousInputRevision, _keyboardFocusRevision),
                    new(_inputRevision, _keyboardFocusRevision), interactionBeforeEnsure, disableStampBeforeEnsure);
                if (!pointerGestureCaptureAdvanced)
                    CancelPointerGestureCaptureIfOwned(pointerGestureOperation, pointerGestureIdentity);
                if (!pointerGestureCaptureAdvanced) return;
            }
            if (advanceOwnedInputPress && inputPressBeforeEnsure.Identity is long advancedPressIdentity &&
                _activeInputPressIdentity == advancedPressIdentity && ReferenceEquals(_activeControl, inputPressBeforeEnsure.Target) &&
                _activeInputPressRootStamp == inputPressBeforeEnsure.RootStamp)
            {
                InputPressRootStamp previousRootStamp = inputPressBeforeEnsure.RootStamp;
                _activeInputPressRootStamp = inputPressBeforeEnsure.RootStamp with { InputRevision = _inputRevision };
                if (!inputPressBeforeEnsure.Target!.TryAdvanceInputPressRootStamp(advancedPressIdentity,
                    previousRootStamp, _activeInputPressRootStamp))
                { if (_activeInputPressIdentity == advancedPressIdentity) CancelInput(reconciliation: true); return; }
            }
            if (advanceOwnedInputPress)
                inputPressBeforeEnsure = (Identity: _activeInputPressIdentity, Target: _activeControl, RootStamp: _activeInputPressRootStamp);
            if (menuHeader is not null)
            {
                MenuInputState previousMenuState = menuState;
                menuState = menuState with { InputRevision = unchecked(menuState.InputRevision + 1) };
                if (menuPress is not { } currentMenuPress || currentMenuPress.Current != previousMenuState ||
                    !menuHeader.AdvanceMenuBarPress(currentMenuPress, menuState, out Button.MenuBarPressReceipt advancedMenuPress)) return;
                menuPress = advancedMenuPress;
            }
        }
        long pointerMoveInputRevision = _inputRevision;
        bool MenuBarPressCurrent() => menuHeader is null || menuPress is { } currentMenuPress &&
            ReferenceEquals(_activeButton, menuHeader) && menuHeader.IsCurrentMenuBarPress(currentMenuPress, menuState) &&
            _menuBarRegistrationId == currentMenuPress.RegistrationId && IsMenuBarHeaderControl(menuHeader);
        bool PointerMoveCaptureCurrent() => !_disposed && MenuBarPressCurrent() && (disableStampBeforeEnsure is null
            ? _inputOwner == ownerBeforeEnsure && ReferenceEquals(_activeControl, activeControlBeforeEnsure) &&
                ReferenceEquals(_activePointerGestureCapture, pointerGestureCaptureBeforeMove) &&
                _inputRevision == pointerMoveInputRevision && _keyboardFocusRevision == focusRevisionBeforeEnsure &&
                _interactionGeneration == interactionBeforeEnsure &&
                (pointerGestureOperation is null || pointerGestureOperation.IsPointerGeometryPreparationCurrent(pointerInteractionRevisionBeforeEnsure))
            : disableStampBeforeEnsure is { IsCurrent: true } && Nullable.Equals(_activeDisableRevisionStamp, disableStampBeforeEnsure) &&
                _inputOwner == ownerBeforeEnsure && ReferenceEquals(_activeControl, activeControlBeforeEnsure) &&
                ReferenceEquals(_activePointerGestureCapture, pointerGestureCaptureBeforeMove) &&
                _inputRevision == pointerMoveInputRevision && _keyboardFocusRevision == focusRevisionBeforeEnsure &&
                _interactionGeneration == interactionBeforeEnsure &&
                (pointerGestureOperation is null || pointerGestureOperation.IsPointerGeometryPreparationCurrent(pointerInteractionRevisionBeforeEnsure)));
        SetPointer(x, y);
        if (menuHeader is not null)
        {
            if (!SetHoverAtGuarded(x, y, () => IsMenuInputStateCurrent(menuState))) return;
            if (!PointerMoveCaptureCurrent())
            {
                if (disableStampBeforeEnsure is { IsCurrent: false } && Nullable.Equals(_activeDisableRevisionStamp, disableStampBeforeEnsure))
                    CancelInput(reconciliation: true);
                return;
            }
            if (!IsMenuInputStateCurrent(menuState) || !MenuBarPressCurrent()) return;
            if (menuPress is not { } currentMenuPress ||
                !menuHeader.UpdateMenuBarPointerPress(this, currentMenuPress, menuState,
                    IsPlacementHit(menuHeader, x, y) && IsEnabled(menuHeader)))
            {
                if (IsMenuInputStateCurrent(menuState) && MenuBarPressCurrent()) CancelInput(reconciliation: true);
            }
            return;
        }
        {
            UiElement? hoverCapture = _activeControl;
            InputOwner hoverOwner = _inputOwner;
            long hoverInput = _inputRevision, hoverFocus = _keyboardFocusRevision, hoverInteraction = _interactionGeneration;
            long hoverAttachment = _activeAttachmentVersion;
            var inputPressBeforeHover = (Identity: _activeInputPressIdentity, Target: _activeControl, RootStamp: _activeInputPressRootStamp);
            bool HoverCurrent() => !_disposed &&
                _inputOwner == hoverOwner && _inputRevision == hoverInput && _keyboardFocusRevision == hoverFocus &&
                _interactionGeneration == hoverInteraction && ReferenceEquals(_activeControl, hoverCapture) &&
                IsSameOwnedInputPress(inputPressBeforeHover.Identity, inputPressBeforeHover.Target, inputPressBeforeHover.RootStamp) &&
                (_activeInputPressIdentity is not long hoverPressIdentity || _activeControl is not { } hoverPressTarget ||
                    CanContinueOwnedInputPress(hoverPressTarget, hoverPressIdentity));
            if (!SetHoverAtGuarded(x, y, HoverCurrent))
            {
                if (inputPressBeforeHover.Identity is long hoverPressId && inputPressBeforeHover.Target is { } hoverPressTarget &&
                    IsSameOwnedInputPress(hoverPressId, hoverPressTarget, inputPressBeforeHover.RootStamp) &&
                    _inputOwner == hoverOwner && _interactionGeneration == hoverInteraction &&
                    _activeAttachmentVersion == hoverAttachment)
                    CancelInput(reconciliation: true);
                return;
            }
        }
        if (!IsSameOwnedInputPress(inputPressBeforeEnsure.Identity, inputPressBeforeEnsure.Target, inputPressBeforeEnsure.RootStamp)) return;
        if (inputPressBeforeEnsure.Identity is long currentPressId && inputPressBeforeEnsure.Target is { } currentPressTarget &&
            !CanContinueOwnedInputPress(currentPressTarget, currentPressId))
        { CancelInput(reconciliation: true); return; }
        if (!PointerMoveCaptureCurrent())
        {
            if (disableStampBeforeEnsure is { IsCurrent: false } && Nullable.Equals(_activeDisableRevisionStamp, disableStampBeforeEnsure))
                CancelInput(reconciliation: true);
            return;
        }
        if (_inputOwner == InputOwner.Mouse && _activeInputPressIdentity is long activeInputPressIdentity && _activeControl is { } inputPressTarget)
        {
            bool current = _interactionGeneration == activeInputPressIdentity && inputPressTarget.AttachmentVersion == _activeAttachmentVersion &&
                IsCurrentOrdinaryPressTarget(inputPressTarget, _activeAttachmentVersion, _activeDisableRevisionStamp) &&
                CanContinueOwnedInputPress(inputPressTarget, activeInputPressIdentity);
            if (!current) { CancelInput(reconciliation: true); return; }
            bool pressed = _pointerInside && (!_hasHostViewport || _viewport.Contains(_pointerX, _pointerY)) &&
                IsCurrentOrdinaryPressHit(inputPressTarget, _activeAttachmentVersion, _activeDisableRevisionStamp, x, y);
            inputPressTarget.UpdateOwnedInputPress(this, activeInputPressIdentity, pressed);
            if (_activeInputPressIdentity != activeInputPressIdentity || !ReferenceEquals(_activeControl, inputPressTarget)) return;
            if (_interactionGeneration != activeInputPressIdentity || inputPressTarget.AttachmentVersion != _activeAttachmentVersion ||
                !CanContinueOwnedInputPress(inputPressTarget, activeInputPressIdentity))
                CancelInput(reconciliation: true);
        }
        else if (_inputOwner == InputOwner.Mouse && _activeButton is { } button)
        {
            bool pressed = IsPlacementHit(button, x, y) && IsEnabled(button);
            SetPressed(button, pressed);
        }
        else if (_inputOwner == InputOwner.Mouse && pointerGestureOperation is { } gestureControl &&
            ReferenceEquals(_activeControl, gestureControl) && gestureControl.ResolvePointerGestureTarget() is { } gestureOwner &&
            IsEnabled(gestureOwner))
        {
            LogicalBounds bounds = GetContentBounds(gestureOwner);
            BlockLayoutResult? completedLayoutBeforeRefresh = _completedBlockLayout;
            long blockChangeVersionBeforeRefresh = _blockChangeVersion;
            bool layoutWasClean = _usesBlockLayout && completedLayoutBeforeRefresh is not null && !_modelDirty &&
                _blockInvalidation == UiChangeKind.None && !_stateChanged;
            LogicalBounds viewportBefore = _viewport;
            bool hasViewportBefore = _hasHostViewport;
            bool GlobalLayoutStable() => layoutWasClean && bounds == GetContentBounds(gestureOwner) && !_modelDirty &&
                _blockInvalidation == UiChangeKind.None && !_stateChanged && _viewport == viewportBefore &&
                _hasHostViewport == hasViewportBefore && ReferenceEquals(completedLayoutBeforeRefresh, _completedBlockLayout) &&
                blockChangeVersionBeforeRefresh == _blockChangeVersion;
            bool PreparationCurrent() => gestureOwner.IsPointerGeometryPreparationCurrent(pointerInteractionRevisionBeforeEnsure) &&
                PointerMoveCaptureCurrent();
            bool GestureCurrent(InputPressRootStamp rootStamp) => IsCurrentPointerGestureCapture(pointerGestureCaptureBeforeMove!, pointerGestureAttachment,
                rootStamp, interactionBeforeEnsure, disableStampBeforeEnsure) &&
                IsCurrent(gestureOwner, pointerGestureAttachment);
            bool moved = false;
            if (!TryGetSourcePointer(gestureOwner, x, y, out double sourceX, out double sourceY))
            {
                CancelInput(reconciliation: true);
                return;
            }
            try
            {
                moved = pointerGestureCaptureAdvanced && !gestureOwner.IsDisposed &&
                    gestureOwner.MovePointerInteraction(pointerGestureIdentity,
                    () => new(_inputRevision, _keyboardFocusRevision), sourceX, sourceY, bounds,
                    () => gestureOwner.PreparePointerGeometry(bounds, _prepareTextBox, _prepareEditor, () => !_disposed),
                    PreparationCurrent, GestureCurrent, GlobalLayoutStable, _changed);
            }
            catch (Exception moveError)
            {
                CancelPointerGestureCaptureAfterFailure(gestureOwner, pointerGestureIdentity, moveError);
                throw;
            }
            if (!moved)
            {
                CancelPointerGestureCaptureIfOwned(gestureOwner, pointerGestureIdentity);
                return;
            }
        }
        if (_inputOwner == InputOwner.Mouse && disableStampBeforeEnsure is { IsCurrent: false } &&
            Nullable.Equals(_activeDisableRevisionStamp, disableStampBeforeEnsure)) CancelInput(reconciliation: true);
    }

    internal void InvalidatePendingInputActivations()
    {
        UiElement[] elements = _elements;
        foreach (UiElement element in elements)
            if (!element.IsDisposed) element.InvalidatePendingInputActivation();
    }

    private void ObserveInputPointerTarget(Control? target, bool unmodified)
    {
        UiElement[] elements = _elements;
        foreach (UiElement element in elements)
            if (!element.IsDisposed) element.ObserveInputPointerTarget(target, unmodified);
    }

    private void ObserveInputPointerMove(double x, double y)
    {
        UiElement[] elements = _elements;
        foreach (UiElement element in elements)
            if (!element.IsDisposed) element.ObserveInputPointerMove(x, y);
    }

    internal void PointerLeft()
    {
        VerifyOwnerThread(); ThrowIfDisposed();
        if (_hostedPointerTarget is not null)
        {
            _pointerInside = false;
            ClearHover();
            return;
        }
        if (_activeButton is { } menuHeader && IsMenuBarHeaderControl(menuHeader))
        {
            PointerMoved(double.NegativeInfinity, double.NegativeInfinity);
            return;
        }
        if (_dragDrop?.HasInputOperation == true)
        {
            _dragDrop.PointerLeft();
            return;
        }
        if (_activePhysicalPointerOwner is { } pointerOwner && _activePhysicalPointerToken is { } pointerToken &&
            pointerOwner.OwnsPointerOperationToken(pointerToken) &&
            pointerOwner.LeaveOwnedPointerOperation(pointerToken, this)) return;
        var inputPressBeforeEnsure = (Identity: _activeInputPressIdentity, Target: _activeControl, RootStamp: _activeInputPressRootStamp);
        EnsureCurrent();
        if (!IsSameOwnedInputPress(inputPressBeforeEnsure.Identity, inputPressBeforeEnsure.Target, inputPressBeforeEnsure.RootStamp)) return;
        if (inputPressBeforeEnsure.Identity is long leftPressId && inputPressBeforeEnsure.Target is { } leftPressTarget &&
            !CanContinueOwnedInputPress(leftPressTarget, leftPressId))
        { CancelInput(reconciliation: true); return; }
        _pointerInside = false;
        {
            UiElement? hoverCapture = _activeControl;
            InputOwner hoverOwner = _inputOwner;
            long hoverInput = _inputRevision, hoverFocus = _keyboardFocusRevision, hoverInteraction = _interactionGeneration;
            long hoverAttachment = _activeAttachmentVersion;
            var inputPressBeforeHover = (Identity: _activeInputPressIdentity, Target: _activeControl, RootStamp: _activeInputPressRootStamp);
            bool HoverCurrent() => !_disposed && IsSameOwnedInputPress(inputPressBeforeHover.Identity, inputPressBeforeHover.Target, inputPressBeforeHover.RootStamp) &&
                _inputOwner == hoverOwner && _inputRevision == hoverInput && _keyboardFocusRevision == hoverFocus &&
                _interactionGeneration == hoverInteraction && ReferenceEquals(_activeControl, hoverCapture) &&
                (_activeInputPressIdentity is not long hoverPressIdentity || _activeControl is not { } hoverPressTarget ||
                    CanContinueOwnedInputPress(hoverPressTarget, hoverPressIdentity)) &&
                (_activePhysicalPointerOwner is not { } pointerOwner || _activePhysicalPointerToken is not { } pointerToken ||
                    !pointerOwner.OwnsPointerOperationToken(pointerToken) ||
                    pointerOwner.IsOwnedPointerOperationCurrent(pointerToken, this, requireCurrentGeometry: false));
            if (!ClearHoverForToggle(HoverCurrent))
            {
                if (inputPressBeforeHover.Identity is long hoverPressId && inputPressBeforeHover.Target is { } hoverPressTarget &&
                    IsSameOwnedInputPress(hoverPressId, hoverPressTarget, inputPressBeforeHover.RootStamp) &&
                    _inputOwner == hoverOwner && _interactionGeneration == hoverInteraction &&
                    _activeAttachmentVersion == hoverAttachment)
                    CancelInput(reconciliation: true);
                return;
            }
        }
        if (!IsSameOwnedInputPress(inputPressBeforeEnsure.Identity, inputPressBeforeEnsure.Target, inputPressBeforeEnsure.RootStamp)) return;
        if (_inputOwner == InputOwner.Mouse && _activeControl is not null)
        {
            if (_activeInputPressIdentity is long inputPressIdentity && _activeControl is { } inputPressTarget &&
                _interactionGeneration == inputPressIdentity && inputPressTarget.AttachmentVersion == _activeAttachmentVersion &&
                IsCurrentOrdinaryPressTarget(inputPressTarget, _activeAttachmentVersion, _activeDisableRevisionStamp))
            {
                if (inputPressTarget is Button ownedButton)
                    ownedButton.UpdateOwnedButtonPress(this, inputPressIdentity, double.NegativeInfinity, double.NegativeInfinity);
                inputPressTarget.UpdateOwnedInputPress(this, inputPressIdentity, pressed: false);
                if (_activeInputPressIdentity != inputPressIdentity || !ReferenceEquals(_activeControl, inputPressTarget)) return;
                if (_interactionGeneration != inputPressIdentity || inputPressTarget.AttachmentVersion != _activeAttachmentVersion ||
                    !CanContinueOwnedInputPress(inputPressTarget, inputPressIdentity))
                { CancelInput(reconciliation: true); return; }
            }
            else if (_activeButton is { } button && _controls.Contains(button, ReferenceEqualityComparer.Instance))
            {
                if (button.CurrentMenuBarPressReceipt is { } menuPress && IsMenuInputStateCurrent(menuPress.Current))
                    button.UpdateMenuBarPointerPress(this, menuPress, menuPress.Current, pressed: false);
                else SetPressed(button, pressed: false);
            }
        }
    }

    internal void PointerReleased(double x, double y, bool shift = false, bool control = false, bool alt = false, bool super = false)
    {
        VerifyOwnerThread(); ThrowIfDisposed();
        if (_activeInputPressIdentity is long inputPressIdentity)
        {
            if (_inputOwner == InputOwner.Mouse && _activeControl is { } inputPressTarget)
            {
                try
                {
                    if (inputPressTarget.IsDisposed) return;
                    if (!inputPressTarget.TryCompleteOwnedInputPress(this, inputPressIdentity, x, y))
                        CompleteInputPressFallback(inputPressTarget, inputPressIdentity, x, y);
                }
                finally
                {
                    if (_activeInputPressIdentity == inputPressIdentity && ReferenceEquals(_activeControl, inputPressTarget))
                        CancelInput(reconciliation: true);
                }
            }
            return;
        }
        if (shift || control || alt || super) InvalidateTextWordClickCandidate();
        UiElement? ownedPointerReleaseOwner = _activePhysicalPointerOwner;
        object? ownedPointerReleaseToken = _activePhysicalPointerToken;
        object? ownedPointerReleaseReservation = null;
        bool ownsPointerRelease = ownedPointerReleaseOwner is not null && ownedPointerReleaseToken is not null &&
            ownedPointerReleaseOwner.OwnsPointerOperationToken(ownedPointerReleaseToken);
        if (ownsPointerRelease && !ownedPointerReleaseOwner!.TryReserveOwnedPointerRelease(ownedPointerReleaseToken!, x, y,
            this, out ownedPointerReleaseReservation))
        { CancelInput(reconciliation: true); return; }
        PointerGestureCapture? pointerGestureCaptureBeforeRelease = _activePointerGestureCapture;
        EnsureCurrent();
        ObserveInputPointerTarget(double.IsFinite(x) && double.IsFinite(y) ? HitTest(x, y) : null, true);
        pointerGestureCaptureBeforeRelease?.Owner.ClearPointerSelectionGesture(pointerGestureCaptureBeforeRelease.Identity);
        if (_hostedPointerTarget is { } hostedPointer)
        {
            long gesture = _hostedPointerGeneration;
            try { EnsureCurrentForHostedPointer(); }
            catch (Exception error) { ThrowAfterHostedPointerCancellation(hostedPointer, gesture, error); }
            if (!IsHostedPointerGesture(hostedPointer, gesture)) return;
            if (!IsCurrentHostedPointerTarget()) { CancelInput(reconciliation: true); return; }
            Control hostedControl = _hostedPointerControl!;
            LogicalBounds bounds = GetContentBounds(hostedControl);
            if (!TryGetLocalPointer(hostedControl, x, y, bounds,
                out double localX, out double localY))
            {
                CancelInput(reconciliation: true);
                return;
            }
            _hostedPointerTarget = null;
            _hostedPointerControl = null;
            _hostedPointerAttachment = 0;
            _hostedPointerGeneration = unchecked(_hostedPointerGeneration + 1);
            _activeControl = null;
            _activeAttachmentVersion = 0;
            SetInputOwner(InputOwner.None);
            Exception? failure = null;
            try { _releaseContentPointerCapture?.Invoke(); } catch (Exception error) { failure = error; }
            try { hostedPointer.RaisePointerReleased(localX, localY); }
            catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
            if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            return;
        }
        if (_dragDrop?.HasInputOperation == true)
        {
            long dragSession = _dragDrop.SessionId;
            try { EnsureCurrent(); }
            catch (Exception error) { _dragDrop.FailInputOperation(dragSession, error); throw; }
            _dragDrop.PointerReleasedForSession(dragSession, x, y);
            return;
        }
        DisableRevisionStamp? disableStampBeforeEnsure = _activeDisableRevisionStamp;
        long pointerGestureIdentityBeforeEnsure = pointerGestureCaptureBeforeRelease?.Identity ?? 0;
        Control? pointerGestureBeforeEnsure = _inputOwner == InputOwner.Mouse ? pointerGestureCaptureBeforeRelease?.Owner : null;
        long pointerGestureAttachmentBeforeEnsure = _activeAttachmentVersion;
        long releaseFocusRevision = _keyboardFocusRevision;
        long releaseInputRevision = _inputRevision;
        long releaseInteractionGeneration = _interactionGeneration;
        InputOwner releaseInputOwner = _inputOwner;
        var inputPressBeforeEnsure = (Identity: _activeInputPressIdentity, Target: _activeControl, RootStamp: _activeInputPressRootStamp);
        long interactionBeforeEnsure = _interactionGeneration;
        Button.MenuBarPressReceipt? menuPress = ActiveMenuBarPress;
        Button? registeredHeader = _activeButton is { } menuButton && menuPress is { } capturedMenuPress &&
            capturedMenuPress.RegistrationId == _menuBarRegistrationId && IsMenuBarHeaderControl(menuButton)
                ? menuButton : null;
        if (registeredHeader is not null && _inputOwner != InputOwner.Mouse) return;
        MenuInputState menuState = menuPress?.Current ?? default;
        if (registeredHeader is not null && !IsMenuInputStateCurrent(menuState)) return;
        EnsureCurrent();
        if (ownsPointerRelease)
        {
            if (ownedPointerReleaseReservation is { } reservation && ownedPointerReleaseOwner is { } owner &&
                ownedPointerReleaseToken is { } token)
                owner.CompleteOwnedPointerRelease(token, reservation, x, y, this);
            return;
        }
        if (!IsSameOwnedInputPress(inputPressBeforeEnsure.Identity, inputPressBeforeEnsure.Target, inputPressBeforeEnsure.RootStamp)) return;
        if (pointerGestureBeforeEnsure is not null &&
            (!IsCurrentPointerGestureCapture(pointerGestureCaptureBeforeRelease!,
                pointerGestureAttachmentBeforeEnsure, new(_inputRevision, _keyboardFocusRevision), releaseInteractionGeneration,
                disableStampBeforeEnsure) || !IsCurrent(pointerGestureBeforeEnsure, pointerGestureAttachmentBeforeEnsure)))
        { CancelPointerGestureCaptureIfOwned(pointerGestureBeforeEnsure, pointerGestureIdentityBeforeEnsure); return; }
        if (_inputOwner != InputOwner.None && disableStampBeforeEnsure is { IsCurrent: false })
        {
            if (Nullable.Equals(_activeDisableRevisionStamp, disableStampBeforeEnsure)) CancelInput(reconciliation: true);
            return;
        }
        if (registeredHeader is not null && (!ReferenceEquals(_activeButton, registeredHeader) ||
            menuPress is not { } originalMenuPress || !registeredHeader.IsCurrentMenuBarPress(originalMenuPress, menuState) ||
            !IsMenuBarHeaderControl(registeredHeader) || _menuBarRegistrationId != originalMenuPress.RegistrationId ||
            !IsMenuInputStateCurrent(menuState))) return;
        if (_inputOwner == InputOwner.Mouse)
        {
            long previousReleaseInputRevision = _inputRevision;
            _inputRevision = unchecked(previousReleaseInputRevision + 1);
            if (pointerGestureBeforeEnsure is not null)
            {
                if (!ReferenceEquals(_activeControl, pointerGestureBeforeEnsure) || _inputOwner != InputOwner.Mouse ||
                    !IsCurrent(pointerGestureBeforeEnsure, pointerGestureAttachmentBeforeEnsure) ||
                    !AdvancePointerGestureCapture(pointerGestureCaptureBeforeRelease!,
                        pointerGestureAttachmentBeforeEnsure, new(releaseInputRevision, releaseFocusRevision),
                        new(_inputRevision, _keyboardFocusRevision), releaseInteractionGeneration, disableStampBeforeEnsure))
                { CancelPointerGestureCaptureIfOwned(pointerGestureBeforeEnsure, pointerGestureIdentityBeforeEnsure); return; }
            }
        }
        if (registeredHeader is not null)
        {
            MenuInputState previousMenuState = menuState;
            menuState = menuState with { InputRevision = unchecked(menuState.InputRevision + 1) };
            if (menuPress is not { } currentMenuPress || currentMenuPress.Current != previousMenuState ||
                !registeredHeader.AdvanceMenuBarPress(currentMenuPress, menuState, out Button.MenuBarPressReceipt advancedMenuPress)) return;
            menuPress = advancedMenuPress;
        }
        SetPointer(x, y);
        if (registeredHeader is not null)
        {
            if (!SetHoverAtGuarded(x, y, () => IsMenuInputStateCurrent(menuState)) ||
                menuPress is not { } releasedMenuPress) return;
            registeredHeader.CompleteMenuBarPressRelease(this, releasedMenuPress, InputOwner.Mouse, x, y,
                disableStampBeforeEnsure, _activeAttachmentVersion);
            return;
        }
        {
            UiElement? hoverCapture = _activeControl;
            long hoverInput = _inputRevision, hoverFocus = _keyboardFocusRevision, hoverInteraction = _interactionGeneration;
            var inputPressBeforeHover = (Identity: _activeInputPressIdentity, Target: _activeControl, RootStamp: _activeInputPressRootStamp);
            bool HoverCurrent() => !_disposed && IsSameOwnedInputPress(inputPressBeforeHover.Identity, inputPressBeforeHover.Target, inputPressBeforeHover.RootStamp) &&
                _inputOwner == releaseInputOwner && _inputRevision == hoverInput && _keyboardFocusRevision == hoverFocus &&
                _interactionGeneration == hoverInteraction && ReferenceEquals(_activeControl, hoverCapture) &&
                (_activePhysicalPointerOwner is not { } pointerOwner || _activePhysicalPointerToken is not { } pointerToken ||
                    !pointerOwner.OwnsPointerOperationToken(pointerToken) ||
                    pointerOwner.IsOwnedPointerOperationCurrent(pointerToken, this, requireCurrentGeometry: false));
            if (!SetHoverAtGuarded(x, y, HoverCurrent)) return;
        }
        if (pointerGestureBeforeEnsure is not null &&
            (!IsCurrentPointerGestureCapture(pointerGestureCaptureBeforeRelease!,
                pointerGestureAttachmentBeforeEnsure, new(_inputRevision, _keyboardFocusRevision), releaseInteractionGeneration,
                disableStampBeforeEnsure) || !IsCurrent(pointerGestureBeforeEnsure, pointerGestureAttachmentBeforeEnsure)))
        { CancelPointerGestureCaptureIfOwned(pointerGestureBeforeEnsure, pointerGestureIdentityBeforeEnsure); return; }
        if (_inputOwner != InputOwner.Mouse || _activeControl is not Control) return;
        long interactionGenerationBeforeCleanup = _interactionGeneration;
        long expectedGenerationAfterReset = unchecked(interactionGenerationBeforeCleanup + (_inputOwner == InputOwner.None ? 0 : 1));
        long inputRevisionBeforeCleanup = _inputRevision;
        long focusRevisionBeforeCleanup = _keyboardFocusRevision;
        long releasedAttachmentVersion = _activeAttachmentVersion;
        Control? releasedPointerGestureOwner = pointerGestureBeforeEnsure;
        long releasedPointerGestureIdentity = pointerGestureIdentityBeforeEnsure;
        LogicalBounds releasedPointerGestureBounds = releasedPointerGestureOwner is null
            ? default : GetContentBounds(releasedPointerGestureOwner);
        double releasedSourceX = x;
        double releasedSourceY = y;
        bool releasedPointerHasSourcePoint = releasedPointerGestureOwner is null ||
            TryGetSourcePointer(releasedPointerGestureOwner, x, y, out releasedSourceX, out releasedSourceY);
        if (!releasedPointerHasSourcePoint && releasedPointerGestureOwner is not null)
        {
            CancelInput(reconciliation: true);
            return;
        }
        double pointerReleaseX = releasedPointerGestureOwner is null ? x : releasedSourceX;
        double pointerReleaseY = releasedPointerGestureOwner is null ? y : releasedSourceY;
        bool preparedPointerGestureRelease = false;
        if (releasedPointerGestureOwner is { IsDisposed: false } releaseOwner &&
            disableStampBeforeEnsure?.IsCurrent == true &&
            IsCurrentPointerGestureCapture(releaseOwner, releasedPointerGestureIdentity, releasedAttachmentVersion,
                new(inputRevisionBeforeCleanup, focusRevisionBeforeCleanup), interactionGenerationBeforeCleanup,
                disableStampBeforeEnsure) && IsCurrent(releaseOwner, releasedAttachmentVersion))
        {
            preparedPointerGestureRelease = releaseOwner.PreparePointerGestureRelease(releasedPointerGestureIdentity,
                new(inputRevisionBeforeCleanup, focusRevisionBeforeCleanup),
                pointerReleaseX, pointerReleaseY, releasedPointerGestureBounds);
        }
        _activeButton = null;
        if (pointerGestureCaptureBeforeRelease is { } releasedPointerGestureCapture &&
            IsActivePointerGestureCapture(releasedPointerGestureCapture))
        {
            _activePointerGestureCapture = null;
        }
        _activeControl = null;
        SetInputOwner(InputOwner.None);
        SetActivePath(null);
        if (releasedPointerGestureOwner is { IsDisposed: false } && !preparedPointerGestureRelease)
        {
            Exception? releaseFailure = null;
            try { _releaseContentPointerCapture?.Invoke(); }
            catch (Exception error) { releaseFailure = error; }
            try { releasedPointerGestureOwner.CancelPointerGesture(releasedPointerGestureIdentity); }
            catch (Exception error)
            {
                releaseFailure = releaseFailure is null ? error : new AggregateException(releaseFailure, error);
            }
            if (releaseFailure is not null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(releaseFailure).Throw();
        }
        bool PointerGestureReleaseCurrent(Control owner) => !_disposed && disableStampBeforeEnsure?.IsCurrent == true &&
            _inputOwner == InputOwner.None && _activeControl is null &&
            _interactionGeneration == expectedGenerationAfterReset && _inputRevision == inputRevisionBeforeCleanup &&
            _keyboardFocusRevision == focusRevisionBeforeCleanup && !owner.IsDisposed &&
            owner.AttachmentVersion == releasedAttachmentVersion && IsInRoot(owner);
        if (releasedPointerGestureOwner is { IsDisposed: false } completedPointerOwner &&
            preparedPointerGestureRelease)
        {
            LogicalBounds? currentWordBounds = null;
            bool wordClickPressCurrent = completedPointerOwner.HasPointerWordClickPress(releasedPointerGestureIdentity);
            if (!shift && !control && !alt && !super && wordClickPressCurrent &&
                PointerGestureReleaseCurrent(completedPointerOwner) &&
                _keyboardFocused && ReferenceEquals(_focusedControl, completedPointerOwner) &&
                _focusedAttachmentVersion == releasedAttachmentVersion &&
                TryGetTextPointerAutoScrollPlacement(completedPointerOwner, out LogicalBounds wordBounds, out LogicalBounds wordClip))
            {
                bool lookupCurrent = !completedPointerOwner.IsDisposed &&
                    completedPointerOwner.HasPointerWordClickPress(releasedPointerGestureIdentity) &&
                    PointerGestureReleaseCurrent(completedPointerOwner) && _keyboardFocused &&
                    ReferenceEquals(_focusedControl, completedPointerOwner) &&
                    _focusedAttachmentVersion == releasedAttachmentVersion;
                if (lookupCurrent)
                    completedPointerOwner.PreparePointerGeometry(wordBounds, _prepareTextBox, _prepareEditor,
                        () => PointerGestureReleaseCurrent(completedPointerOwner));
                if (lookupCurrent && !completedPointerOwner.IsDisposed &&
                    completedPointerOwner.HasPointerWordClickPress(releasedPointerGestureIdentity) &&
                    PointerGestureReleaseCurrent(completedPointerOwner) && _keyboardFocused &&
                    ReferenceEquals(_focusedControl, completedPointerOwner) &&
                    _focusedAttachmentVersion == releasedAttachmentVersion && wordClip.Contains(pointerReleaseX, pointerReleaseY) &&
                    completedPointerOwner.IsPointerWithinContent(pointerReleaseX, pointerReleaseY, wordBounds) &&
                    ReferenceEquals(HitTest(x, y), completedPointerOwner))
                    currentWordBounds = wordBounds;
            }
            if (!completedPointerOwner.IsDisposed)
                completedPointerOwner.CompletePointerInteractionRelease(releasedPointerGestureIdentity, pointerReleaseX, pointerReleaseY,
                    currentWordBounds, () => disableStampBeforeEnsure?.IsCurrent == true &&
                        PointerGestureReleaseCurrent(completedPointerOwner) && IsCurrent(completedPointerOwner, releasedAttachmentVersion));
            if (completedPointerOwner.HasPointerWordClickCandidate && PointerGestureReleaseCurrent(completedPointerOwner) &&
                _keyboardFocused && ReferenceEquals(_focusedControl, completedPointerOwner) &&
                _focusedAttachmentVersion == releasedAttachmentVersion && IsCurrentFocusTarget(completedPointerOwner) &&
                IsEnabled(completedPointerOwner))
                _wordClickCandidateOwner = completedPointerOwner;
            if (completedPointerOwner.RefreshAfterPointerInteractionRelease) _changed();
        }
    }

    internal void ClearGridClickCandidate()
    {
        foreach (DataGrid grid in _elements.OfType<DataGrid>()) grid.ClearGridClickCandidate();
    }

    internal bool IsCurrentPhysicalPointerCapture(UiElement owner, object token, Control target,
        long attachment, DisableRevisionStamp? disableStamp, DisableRevisionStamp ownerDisableStamp,
        long focusRevision, long inputRevision, long interactionGeneration) =>
        !_disposed && ReferenceEquals(_activePhysicalPointerOwner, owner) &&
        ReferenceEquals(_activePhysicalPointerToken, token) && disableStamp is { IsCurrent: true } &&
        _activeDisableRevisionStamp == disableStamp &&
        ownerDisableStamp.IsCurrent && _inputOwner == InputOwner.Mouse && ReferenceEquals(_activeControl, target) &&
        _activeAttachmentVersion == attachment && _keyboardFocusRevision == focusRevision &&
        _inputRevision == inputRevision && _interactionGeneration == interactionGeneration &&
        !owner.IsDisposed && !target.IsDisposed && owner.IsEnabled && IsEnabled(target) &&
        IsInRoot(owner) && ContainsCurrentElement(owner) && target.AttachmentVersion == attachment;

    internal bool TryRegisterPhysicalPointerCapture(UiElement owner, object token, Control target,
        long expectedInputRevision, long expectedFocusRevision, long expectedInteractionGeneration,
        DisableRevisionStamp? expectedDisableStamp, out PhysicalPointerCaptureState capture)
    {
        capture = default;
        if (_disposed || owner.IsDisposed || target.IsDisposed || _inputOwner != InputOwner.None ||
            _activeControl is not null || _activePhysicalPointerOwner is not null || _activePhysicalPointerToken is not null ||
            _inputRevision != expectedInputRevision || _keyboardFocusRevision != expectedFocusRevision ||
            _interactionGeneration != expectedInteractionGeneration || expectedDisableStamp is not { IsCurrent: true } ||
            !Nullable.Equals(_activeDisableRevisionStamp, expectedDisableStamp) || !IsInputFocusOwnerEligible(owner) ||
            !IsInputFocusTargetEligible(owner, target) || !IsEnabled(target) || !HasPlacement(target)) return false;

        DisableRevisionStamp ownerDisableStamp = CaptureUiElementDisableRevisionStamp(owner);
        long attachment = target.AttachmentVersion;
        long pressSequence = _primaryPointerPressSequence;
        _activeControl = target;
        _activeAttachmentVersion = attachment;
        _activePhysicalPointerOwner = owner;
        _activePhysicalPointerToken = token;
        SetInputOwner(InputOwner.Mouse);
        capture = new(pressSequence, _inputRevision, _keyboardFocusRevision, _interactionGeneration,
            attachment, expectedDisableStamp, ownerDisableStamp);
        return IsCurrentPhysicalPointerCapture(owner, token, target, capture);
    }

    internal bool IsCurrentPhysicalPointerCapture(UiElement owner, object token, Control target,
        PhysicalPointerCaptureState capture) => IsCurrentPhysicalPointerCapture(owner, token, target,
            capture.TargetAttachment, capture.DisableStamp, capture.OwnerDisableStamp, capture.FocusRevision,
            capture.InputRevision, capture.InteractionGeneration) &&
        _primaryPointerPressSequence == capture.PressSequence;

    internal bool IsCurrentPhysicalPointerCaptureGrant(UiElement owner, object token, Control target,
        PhysicalPointerCaptureState capture) =>
        !_disposed && ReferenceEquals(_activePhysicalPointerOwner, owner) &&
        ReferenceEquals(_activePhysicalPointerToken, token) && ReferenceEquals(_activeControl, target) &&
        _activeAttachmentVersion == capture.TargetAttachment && _primaryPointerPressSequence == capture.PressSequence &&
        _inputOwner == InputOwner.Mouse && _interactionGeneration == capture.InteractionGeneration &&
        capture.DisableStamp is { IsCurrent: true } && _activeDisableRevisionStamp == capture.DisableStamp &&
        capture.OwnerDisableStamp.IsCurrent && !owner.IsDisposed && owner.OwnerThreadId == _ownerThreadId &&
        owner.IsEnabled && IsInRoot(owner) && ContainsCurrentElement(owner) && !target.IsDisposed &&
        target.AttachmentVersion == capture.TargetAttachment && IsEnabled(target) && IsInRoot(target) &&
        HasPlacement(target) && !TabView.TryGetHiddenPageOwner(this, owner, out _) &&
        !TabView.TryGetHiddenPageOwner(this, target, out _);

    internal bool TryAdvancePhysicalPointerCaptureInputRevision(UiElement owner, object token, Control target,
        PhysicalPointerCaptureState current, out PhysicalPointerCaptureState next)
    {
        next = current;
        if (!IsCurrentPhysicalPointerCapture(owner, token, target, current)) return false;
        long previous = _inputRevision;
        _inputRevision = unchecked(previous + 1);
        next = current with { InputRevision = _inputRevision };
        return IsCurrentPhysicalPointerCapture(owner, token, target, next);
    }

    internal bool RefreshOwnedPhysicalPointerCapture(UiElement owner, object token, Control target,
        PhysicalPointerCaptureState current, out PhysicalPointerCaptureState refreshed)
    {
        refreshed = current;
        if (_disposed || !ReferenceEquals(_activePhysicalPointerOwner, owner) ||
            !ReferenceEquals(_activePhysicalPointerToken, token) || !ReferenceEquals(_activeControl, target) ||
            _inputOwner != InputOwner.Mouse || _activeAttachmentVersion != current.TargetAttachment ||
            target.AttachmentVersion != current.TargetAttachment || owner.IsDisposed || target.IsDisposed ||
            !IsInRoot(owner) || !ContainsCurrentElement(owner) || !IsInRoot(target) ||
            !_controls.Contains(target, ReferenceEqualityComparer.Instance) || !owner.IsEnabled || !IsEnabled(target) ||
            _interactionGeneration != current.InteractionGeneration ||
            !Nullable.Equals(_activeDisableRevisionStamp, current.DisableStamp) || current.DisableStamp is not { IsCurrent: true } ||
            !current.OwnerDisableStamp.IsCurrent) return false;
        refreshed = current with { InputRevision = _inputRevision, FocusRevision = _keyboardFocusRevision };
        return true;
    }

    internal bool IsRetiredPhysicalPointerCaptureCurrent(UiElement owner, object token, Control target,
        PhysicalPointerCaptureState capture, MenuInputState retiredState) =>
        IsMenuInputStateCurrent(retiredState) && _primaryPointerPressSequence == capture.PressSequence &&
        _activePhysicalPointerOwner is null && _activePhysicalPointerToken is null && _activeControl is null &&
        _inputOwner == InputOwner.None && !owner.IsDisposed && !target.IsDisposed;

    internal bool IsCurrentReleasedPhysicalPointer(UiElement owner, Control target, long attachment,
        long pressSequence, DisableRevisionStamp? disableStamp, DisableRevisionStamp ownerDisableStamp,
        MenuInputState releasedState) =>
        IsMenuInputStateCurrent(releasedState) && _primaryPointerPressSequence == pressSequence &&
        _activePhysicalPointerOwner is null && _activePhysicalPointerToken is null && _activeControl is null &&
        !owner.IsDisposed && !target.IsDisposed && owner.IsEnabled && IsEnabled(target) &&
        IsInRoot(owner) && ContainsCurrentElement(owner) && target.AttachmentVersion == attachment &&
        disableStamp is { IsCurrent: true } && ownerDisableStamp.IsCurrent;

    internal MenuInputState ReleasePhysicalPointerCapture(UiElement owner, object token, Control target,
        long pressSequence)
    {
        if (!ReferenceEquals(_activePhysicalPointerOwner, owner) ||
            !ReferenceEquals(_activePhysicalPointerToken, token) || !ReferenceEquals(_activeControl, target) ||
            _activeAttachmentVersion != target.AttachmentVersion)
            return CaptureMenuInputState();
        _activePhysicalPointerOwner = null;
        _activePhysicalPointerToken = null;
        _activeControl = null;
        _activeAttachmentVersion = 0;
        SetInputOwner(InputOwner.None);
        if (_disposed || _primaryPointerPressSequence != pressSequence ||
            _activePhysicalPointerOwner is not null || _activePhysicalPointerToken is not null) return CaptureMenuInputState();
        MenuInputState releasedState = CaptureMenuInputState();
        _releaseContentPointerCapture?.Invoke();
        return releasedState;
    }

    internal bool TryRetirePhysicalPointerCapture(UiElement owner, object token, Control target,
        PhysicalPointerCaptureState capture, out MenuInputState retiredState, bool advanceInputRevision = false)
    {
        retiredState = default;
        if (_disposed || !ReferenceEquals(_activePhysicalPointerOwner, owner) ||
            !ReferenceEquals(_activePhysicalPointerToken, token) || !ReferenceEquals(_activeControl, target) ||
            _activeAttachmentVersion != capture.TargetAttachment ||
            _primaryPointerPressSequence != capture.PressSequence || _inputOwner != InputOwner.Mouse) return false;
        _activePhysicalPointerOwner = null;
        _activePhysicalPointerToken = null;
        _activeControl = null;
        _activeAttachmentVersion = 0;
        if (advanceInputRevision) _inputRevision = unchecked(_inputRevision + 1);
        SetInputOwner(InputOwner.None);
        if (_disposed || _primaryPointerPressSequence != capture.PressSequence ||
            _activePhysicalPointerOwner is not null || _activePhysicalPointerToken is not null || _activeControl is not null)
            return false;
        retiredState = CaptureMenuInputState();
        return true;
    }

    internal bool IsRetiredPhysicalPointerGrantCurrent(PhysicalPointerCaptureState capture,
        MenuInputState retiredState) =>
        IsMenuInputStateCurrent(retiredState) && _primaryPointerPressSequence == capture.PressSequence &&
        _activePhysicalPointerOwner is null && _activePhysicalPointerToken is null && _activeControl is null &&
        _inputOwner == InputOwner.None;

    internal bool ReleaseRetiredContentPointerCapture(MenuInputState retiredState)
    {
        if (_disposed || !IsMenuInputStateCurrent(retiredState) || _activePhysicalPointerOwner is not null ||
            _activePhysicalPointerToken is not null || _activeControl is not null || _inputOwner != InputOwner.None) return false;
        _releaseContentPointerCapture?.Invoke();
        return IsMenuInputStateCurrent(retiredState);
    }

    internal MenuInputState CancelPhysicalPointerCapture(UiElement owner, object token, Control target,
        long attachment, long pressSequence)
    {
        if (!ReferenceEquals(_activePhysicalPointerOwner, owner) ||
            !ReferenceEquals(_activePhysicalPointerToken, token) || !ReferenceEquals(_activeControl, target) ||
            _activeAttachmentVersion != attachment) return CaptureMenuInputState();
        _activePhysicalPointerOwner = null;
        _activePhysicalPointerToken = null;
        _activeControl = null;
        _activeAttachmentVersion = 0;
        if (_inputOwner == InputOwner.Mouse) SetInputOwner(InputOwner.None);
        if (_disposed || _primaryPointerPressSequence != pressSequence ||
            _activePhysicalPointerOwner is not null || _activePhysicalPointerToken is not null) return CaptureMenuInputState();
        MenuInputState retiredState = CaptureMenuInputState();
        _releaseContentPointerCapture?.Invoke();
        return retiredState;
    }

    internal MenuInputState CancelPhysicalPointerCapture(UiElement owner, object token, Control target) =>
        CancelPhysicalPointerCapture(owner, token, target, _activeAttachmentVersion, _primaryPointerPressSequence);

    internal bool TryBindOwnedButtonInputPress(UiElement owner, object token, Button target, long identity)
    {
        if (_disposed || _activeInputPressIdentity != identity || _interactionGeneration != identity ||
            _inputOwner is not (InputOwner.Mouse or InputOwner.Space) || !ReferenceEquals(_activeControl, target) ||
            _activeAttachmentVersion != target.AttachmentVersion || target.IsDisposed || !IsEnabled(target) ||
            !_controls.Contains(target, ReferenceEqualityComparer.Instance) || !IsInRoot(target) || !HasPlacement(target) ||
            owner.IsDisposed || !IsInRoot(owner) || !_elements.Contains(owner, ReferenceEqualityComparer.Instance) ||
            !IsPointerOperationOwnerEligible(owner, target) || !IsVisibleForInput(target) ||
            _activeButton is not null || _activePhysicalPointerOwner is not null || _activePhysicalPointerToken is not null ||
            _activeInputPressRootStamp.InputRevision != _inputRevision ||
            _activeInputPressRootStamp.FocusRevision != _keyboardFocusRevision) return false;
        _activePhysicalPointerOwner = owner;
        _activePhysicalPointerToken = token;
        _activeButton = target;
        return IsCurrentOwnedControlInput(owner, token, target, target.AttachmentVersion);
    }

    internal bool TryRetireOwnedControlInput(UiElement owner, object token, Control target, long attachment,
        out OwnedPointerInputRetirement retirement)
    {
        retirement = default;
        if (_disposed || _inputOwner is not (InputOwner.Mouse or InputOwner.Space) ||
            !ReferenceEquals(_activePhysicalPointerOwner, owner) || !ReferenceEquals(_activePhysicalPointerToken, token) ||
            !ReferenceEquals(_activeControl, target) || !ReferenceEquals(_activeButton, target) ||
            _activeAttachmentVersion != attachment) return false;

        long? buttonPressIdentity = _activeInputPressIdentity;
        if (buttonPressIdentity is { } identity &&
            (target is not Button button || identity != _interactionGeneration ||
                !button.TryRetireOwnedInputPressForOwner(identity, token))) return false;

        var before = new OwnedPointerInputState(this, owner, token, target, attachment, _inputOwner,
            _focusedControl, _focusedAttachmentVersion, _keyboardFocused, _keyboardFocusRevision,
            _inputRevision, _interactionGeneration, _primaryPointerPressSequence);
        _activePhysicalPointerOwner = null;
        _activePhysicalPointerToken = null;
        _activeControl = null;
        _activeButton = null;
        _activeAttachmentVersion = 0;
        if (buttonPressIdentity is not null)
        {
            _activeInputPressIdentity = null;
            _activeInputPressRootStamp = default;
        }
        _inputRevision = unchecked(_inputRevision + 1);
        SetInputOwner(InputOwner.None);
        retirement = new OwnedPointerInputRetirement(before, _inputRevision, _interactionGeneration);
        if (!IsCurrentOwnedControlInputRetirement(retirement)) return false;
        if (before.InputOwner == InputOwner.Mouse) _releaseContentPointerCapture?.Invoke();
        return IsCurrentOwnedControlInputRetirement(retirement);
    }

    internal bool IsCurrentOwnedControlInput(UiElement owner, object token, Control target, long attachment) =>
        !_disposed && _inputOwner is InputOwner.Mouse or InputOwner.Space &&
        ReferenceEquals(_activePhysicalPointerOwner, owner) && ReferenceEquals(_activePhysicalPointerToken, token) &&
        ReferenceEquals(_activeControl, target) && ReferenceEquals(_activeButton, target) &&
        _activeAttachmentVersion == attachment &&
        (_activeInputPressIdentity is null ? _activeInputPressRootStamp == default :
            _activeInputPressIdentity == _interactionGeneration);

    internal bool IsCurrentOwnedControlInputRetirement(OwnedPointerInputRetirement retirement)
    {
        OwnedPointerInputState before = retirement.Before;
        return IsCurrentOwnedControlInputRetirementState(retirement) &&
            ReferenceEquals(_focusedControl, before.Focus) && _focusedAttachmentVersion == before.FocusAttachment &&
            _keyboardFocused == before.KeyboardFocused && _keyboardFocusRevision == before.FocusRevision;
    }

    private bool IsCurrentOwnedControlInputRetirementState(OwnedPointerInputRetirement retirement)
    {
        OwnedPointerInputState before = retirement.Before;
        return !_disposed && ReferenceEquals(before.Coordinator, this) &&
            before.InputOwner is InputOwner.Mouse or InputOwner.Space && _inputOwner == InputOwner.None &&
            _activePhysicalPointerOwner is null && _activePhysicalPointerToken is null &&
            _activeControl is null && _activeButton is null && _activeAttachmentVersion == 0 &&
            _activeInputPressIdentity is null && _activeInputPressRootStamp == default &&
            _inputRevision == retirement.InputRevision && _interactionGeneration == retirement.InteractionGeneration &&
            _primaryPointerPressSequence == before.PressSequence &&
            retirement.InputRevision == unchecked(before.InputRevision + 1) &&
            retirement.InteractionGeneration == unchecked(before.InteractionGeneration + 1);
    }

    internal bool IsCurrentOwnedControlInputRetirementTarget(OwnedPointerInputRetirement retirement) =>
        IsCurrentOwnedControlInputRetirementState(retirement) && !retirement.Before.Target.IsDisposed &&
        retirement.Before.Target.AttachmentVersion == retirement.Before.TargetAttachment &&
        _controls.Contains(retirement.Before.Target, ReferenceEqualityComparer.Instance) && IsInRoot(retirement.Before.Target);

    internal bool IsCurrentOwnedControlCancellationTarget(OwnedPointerInputRetirement retirement) =>
        IsCurrentOwnedControlInputRetirement(retirement) && !retirement.Before.Target.IsDisposed &&
        retirement.Before.Target.AttachmentVersion == retirement.Before.TargetAttachment &&
        _controls.Contains(retirement.Before.Target, ReferenceEqualityComparer.Instance) && IsInRoot(retirement.Before.Target);

    internal bool ReleaseOwnedButtonAfterCancellation(OwnedPointerInputRetirement retirement, Button button)
    {
        if (!ReferenceEquals(retirement.Before.Target, button) || !IsCurrentOwnedControlCancellationTarget(retirement)) return false;
        button.Release(activate: false);
        return IsCurrentOwnedControlInputRetirement(retirement);
    }

    internal bool CancelOwnedButtonAfterCancellation(OwnedPointerInputRetirement retirement, Button button,
        bool reconciliation)
    {
        if (!ReferenceEquals(retirement.Before.Target, button) || !IsCurrentOwnedControlCancellationTarget(retirement)) return false;
        bool previousStateMutation = _stateMutation;
        if (reconciliation) _stateMutation = true;
        try { button.Cancel(); }
        finally { _stateMutation = previousStateMutation; }
        return IsCurrentOwnedControlInputRetirement(retirement);
    }

    internal bool IsPointerTargetHit(Control target, double x, double y) =>
        IsPlacementHit(target, x, y) && ReferenceEquals(HitTest(x, y), target);

    internal void SpacePressed(bool isRepeat, bool control = false, bool alt = false, bool super = false)
    {
        VerifyOwnerThread(); ThrowIfDisposed();
        if (IsTabPageMutationInProgress()) return;
        if (isRepeat || _inputOwner != InputOwner.None || _dragDrop?.HasInputOperation == true) return;
        Control? pressTargetBeforeEnsure = _ownsRoot ? _spaceTarget : _focusedControl;
        if (pressTargetBeforeEnsure is { IsDisposed: true })
        {
            EnsureCurrent();
            return;
        }
        Button? ownedButtonBeforeEnsure = pressTargetBeforeEnsure as Button;
        UiElement? ownedButtonOwnerBeforeEnsure = ownedButtonBeforeEnsure?.GetOwnedButtonPressOwner();
        OwnedButtonPressStart ownedButtonAdmissionStart = new(false, null, null, false,
            control && !alt && !super, false, null, _inputRevision, _keyboardFocusRevision,
            _interactionGeneration, _keyboardFocused, this, ownedButtonOwnerBeforeEnsure, false,
            control && !alt && !super, alt, super);
        OwnedButtonStartAdmission ownedButtonDecision = ownedButtonOwnerBeforeEnsure is null
            ? OwnedButtonStartAdmission.Accept()
            : ownedButtonOwnerBeforeEnsure.CaptureOwnedButtonStartAdmission(ownedButtonBeforeEnsure!, ownedButtonAdmissionStart);
        bool OwnedButtonAdmissionCurrent() => ownedButtonDecision.IsCurrent(ownedButtonOwnerBeforeEnsure, ownedButtonBeforeEnsure);
        UiElement? ownedInputPressTargetBeforeEnsure = pressTargetBeforeEnsure?.ResolvePressTarget();
        object? ownedInputPressAdmissionBeforeEnsure = ownedInputPressTargetBeforeEnsure is Button
            ? ownedButtonDecision.Receipt is OwnedButtonInputPressAdmission ? ownedButtonDecision.Receipt : null
            : ownedInputPressTargetBeforeEnsure?.CaptureInputPressAdmission(
                this, pointer: false, x: null, y: null, shift: false, control, alt, super);
        bool OwnedInputPressAdmissionCurrent() => ownedInputPressTargetBeforeEnsure is null ||
            ownedInputPressTargetBeforeEnsure.IsInputPressAdmissionCurrent(ownedInputPressAdmissionBeforeEnsure, this, afterFocus: true);
        DisableRevisionStamp? pressDisableStamp = pressTargetBeforeEnsure is null ? null : CaptureDisableRevisionStamp(pressTargetBeforeEnsure);
        long inputBeforeEnsure = _inputRevision, focusBeforeEnsure = _keyboardFocusRevision, interactionBeforeEnsure = _interactionGeneration;
        var inputPressBeforeEnsure = (Identity: _activeInputPressIdentity, Target: _activeControl, RootStamp: _activeInputPressRootStamp);
        object? menuHeaderOwnerSpaceAdmission = !_ownsRoot && _focusedControl is Button originalFocusedButton
            && IsMenuBarHeaderControl(originalFocusedButton)
                ? ownedInputPressAdmissionBeforeEnsure
                : null;
        if (HasTextFocus || HasSliderFocus) return;
        EnsureCurrent();
        if (_inputOwner != InputOwner.None || _dragDrop?.HasInputOperation == true || _inputRevision != inputBeforeEnsure ||
            _keyboardFocusRevision != focusBeforeEnsure || _interactionGeneration != interactionBeforeEnsure ||
            !IsSameOwnedInputPress(inputPressBeforeEnsure.Identity, inputPressBeforeEnsure.Target, inputPressBeforeEnsure.RootStamp) ||
            !ReferenceEquals(_ownsRoot ? _spaceTarget : _focusedControl, pressTargetBeforeEnsure) ||
            pressDisableStamp is { IsCurrent: false } || !OwnedButtonAdmissionCurrent() || !OwnedInputPressAdmissionCurrent()) return;
        Control? target = pressTargetBeforeEnsure;
        if (ownedInputPressTargetBeforeEnsure is { } noCaptureOwner &&
            noCaptureOwner.TryHandleInputPressWithoutCapture(ownedInputPressAdmissionBeforeEnsure, this)) return;
        _activeDisableRevisionStamp = pressDisableStamp;
        if (target is Control ownedCandidate && ownedCandidate is not Button &&
            ReferenceEquals(ownedInputPressTargetBeforeEnsure, ownedCandidate.ResolvePressTarget()) &&
            ownedCandidate.ResolvePressTarget() is Control)
        {
            SetInputOwner(InputOwner.Space);
            if (!TryBeginOwnedInputPress(ownedCandidate, InputOwner.Space, focusBeforeEnsure, _inputRevision,
                pressDisableStamp, admission: ownedInputPressAdmissionBeforeEnsure))
                CancelInput(reconciliation: true);
            return;
        }
        Button? button = target as Button;
        if (button is null || !IsInRoot(button) || !_controls.Contains(button, ReferenceEqualityComparer.Instance) || !IsEnabled(button)) return;
        if (!ownedButtonDecision.Accepted) return;
        if (!button.IsCollectionPartActivatable) return;
        if (IsMenuBarHeaderControl(button))
        {
            if (!button.BeginMenuBarSpacePress(this, _menuBarRegistrationId, out Button.MenuBarPressAdmission menuAdmission)) return;
            SetInputOwner(InputOwner.Space);
            _activeControl = button;
            _activeAttachmentVersion = button.AttachmentVersion;
            long compositePressInputRevision = _inputRevision;
            long compositePressFocusRevision = _keyboardFocusRevision;
            long compositePressInteractionGeneration = _interactionGeneration;
            long compositePressAttachment = _activeAttachmentVersion;
            MenuInputState activeState = CaptureMenuInputState();
            if (!button.BeginMenuBarButtonPress(this, menuAdmission, menuHeaderOwnerSpaceAdmission, _focusedControl,
                _keyboardFocusRevision, _interactionGeneration, InputOwner.Space, activeState))
            {
                if (IsMenuInputStateCurrent(activeState) && IsCurrentCompositeButtonPress(button, InputOwner.Space,
                    compositePressAttachment, compositePressInputRevision, compositePressFocusRevision,
                    compositePressInteractionGeneration)) CancelInput(reconciliation: true);
            }
            return;
        }
        SetInputOwner(InputOwner.Space);
        _activeControl = button;
        _activeAttachmentVersion = button.AttachmentVersion;
        OwnedButtonPressStart buttonPressStart = new(false, null, null, false, false, false, ownedButtonDecision.Receipt,
            ownedButtonAdmissionStart.InputRevision, ownedButtonAdmissionStart.FocusRevision,
            ownedButtonAdmissionStart.InteractionGeneration, ownedButtonAdmissionStart.KeyboardFocused, this,
            ownedButtonOwnerBeforeEnsure);
        if (!TryBeginOwnedInputPress(button, InputOwner.Space, focusBeforeEnsure, _inputRevision, pressDisableStamp,
            admission: ownedInputPressAdmissionBeforeEnsure, buttonPressStart: buttonPressStart)) CancelInput(reconciliation: true);
    }

    internal void SpaceReleased()
    {
        VerifyOwnerThread(); ThrowIfDisposed();
        if (_activeInputPressIdentity is long inputPressIdentity)
        {
            if (_inputOwner == InputOwner.Space && _activeControl is { } inputPressTarget)
            {
                try
                {
                    if (inputPressTarget.IsDisposed) return;
                    if (!inputPressTarget.TryCompleteOwnedInputPress(this, inputPressIdentity, null, null))
                        CompleteInputPressFallback(inputPressTarget, inputPressIdentity, null, null);
                }
                finally
                {
                    if (_activeInputPressIdentity == inputPressIdentity && ReferenceEquals(_activeControl, inputPressTarget))
                        CancelInput(reconciliation: true);
                }
            }
            return;
        }
        DisableRevisionStamp? releaseDisableStamp = _activeDisableRevisionStamp;
        if (_inputOwner == InputOwner.Space && releaseDisableStamp is { IsCurrent: false })
        { CancelInput(reconciliation: true); return; }
        InputOwner toggleOwnerBeforeEnsure = _inputOwner;
        var inputPressBeforeEnsure = (Identity: _activeInputPressIdentity, Target: _activeControl, RootStamp: _activeInputPressRootStamp);
        Button.MenuBarPressReceipt? menuPress = ActiveMenuBarPress;
        Button? menuHeader = _activeButton is { } header && menuPress is { } capturedMenuPress &&
            capturedMenuPress.RegistrationId == _menuBarRegistrationId && IsMenuBarHeaderControl(header)
                ? header : null;
        if (menuHeader is not null && _inputOwner != InputOwner.Space) return;
        MenuInputState menuState = menuPress?.Current ?? default;
        if (menuHeader is not null && !IsMenuInputStateCurrent(menuState)) return;
        EnsureCurrent();
        if (toggleOwnerBeforeEnsure == InputOwner.Space && releaseDisableStamp is { IsCurrent: false })
        {
            if (Nullable.Equals(_activeDisableRevisionStamp, releaseDisableStamp)) CancelInput(reconciliation: true);
            return;
        }
        if (!IsSameOwnedInputPress(inputPressBeforeEnsure.Identity, inputPressBeforeEnsure.Target, inputPressBeforeEnsure.RootStamp)) return;
        if (menuHeader is not null)
        {
            if (menuPress is not { } currentMenuPress) return;
            menuHeader.CompleteMenuBarPressRelease(this, currentMenuPress, InputOwner.Space, null, null,
                releaseDisableStamp, _activeAttachmentVersion);
        }
    }

    private bool IsCurrentPointerGestureCapture(PointerGestureCapture capture, long attachmentVersion,
        InputPressRootStamp rootStamp, long interactionGeneration, DisableRevisionStamp? disableStamp) =>
        IsCurrentPointerGestureRoot(capture, attachmentVersion, rootStamp, interactionGeneration, disableStamp) &&
        capture.Owner.IsPointerGestureCurrent(capture.Identity, rootStamp);

    private bool IsCurrentPointerGestureCapture(Control owner, long identity, long attachmentVersion,
        InputPressRootStamp rootStamp, long interactionGeneration, DisableRevisionStamp? disableStamp) =>
        IsCurrentPointerGestureRoot(owner, identity, attachmentVersion, rootStamp, interactionGeneration, disableStamp) &&
        owner.IsPointerGestureCurrent(identity, rootStamp);

    private bool IsCurrentPointerGestureRoot(PointerGestureCapture capture, long attachmentVersion,
        InputPressRootStamp rootStamp, long interactionGeneration, DisableRevisionStamp? disableStamp) =>
        IsActivePointerGestureCapture(capture) && IsCurrentPointerGestureRoot(capture.Owner, capture.Identity, attachmentVersion, rootStamp,
            interactionGeneration, disableStamp);

    private bool IsCurrentPointerGestureRoot(Control owner, long identity, long attachmentVersion, InputPressRootStamp rootStamp,
        long interactionGeneration, DisableRevisionStamp? disableStamp) =>
        !_disposed && _inputOwner == InputOwner.Mouse && ReferenceEquals(_activeControl, owner) &&
        IsActivePointerGestureCapture(owner, identity) &&
        _activeAttachmentVersion == attachmentVersion && _interactionGeneration == interactionGeneration &&
        _inputRevision == rootStamp.InputRevision && _keyboardFocusRevision == rootStamp.FocusRevision &&
        (disableStamp is null || disableStamp is { IsCurrent: true } && Nullable.Equals(_activeDisableRevisionStamp, disableStamp)) &&
        !owner.IsDisposed && owner.IsAttached && owner.AttachmentVersion == attachmentVersion;

    private bool AdvancePointerGestureCapture(PointerGestureCapture capture, long attachmentVersion,
        InputPressRootStamp previousRootStamp, InputPressRootStamp currentRootStamp,
        long interactionGeneration, DisableRevisionStamp? disableStamp) =>
        IsCurrentPointerGestureRoot(capture, attachmentVersion, currentRootStamp, interactionGeneration, disableStamp) &&
        capture.Owner.IsPointerGestureCurrent(capture.Identity, previousRootStamp) &&
        capture.Owner.TryAdvancePointerGestureRevisions(capture.Identity, previousRootStamp, currentRootStamp);

    private bool IsSliderCaptureCurrent(Control slider) => _activePointerGestureCapture is { } capture &&
        ReferenceEquals(capture.Owner, slider) && capture.Identity == _interactionGeneration &&
        IsCurrentPointerGestureCapture(slider, capture.Identity, _activeAttachmentVersion,
        new(_inputRevision, _keyboardFocusRevision),
        _interactionGeneration, _activeDisableRevisionStamp) && _activeDisableRevisionStamp is { IsCurrent: true } &&
        IsCurrent(slider, _activeAttachmentVersion);

    private bool IsActivePointerGestureCapture(PointerGestureCapture capture) =>
        ReferenceEquals(_activePointerGestureCapture, capture);

    private bool IsActivePointerGestureCapture(Control owner, long identity) =>
        _activePointerGestureCapture is { } capture && ReferenceEquals(capture.Owner, owner) && capture.Identity == identity;

    private void CancelPointerGestureCaptureIfOwned(Control owner, long identity)
    {
        if (!_disposed && _inputOwner == InputOwner.Mouse && ReferenceEquals(_activeControl, owner) &&
            IsActivePointerGestureCapture(owner, identity))
            CancelInput(reconciliation: true);
    }

    private void CancelPointerGestureCaptureAfterFailure(Control owner, long identity, Exception primaryError)
    {
        try
        {
            CancelPointerGestureCaptureIfOwned(owner, identity);
        }
        catch (Exception cancellationError)
        {
            throw new AggregateException("The pointer operation and its cancellation both failed.",
                primaryError, cancellationError);
        }
    }

    internal bool IsRadioArrowCurrent(RadioButton button) => !_disposed && _inputOwner == InputOwner.None &&
        _keyboardFocused && ReferenceEquals(_focusedControl, button) && IsCurrentKeyboardTarget(button);

    internal bool IsRadioArrowCandidate(RadioButton button) => !_disposed && !button.IsDisposed &&
        IsVisibleForInput(button) && HasPlacement(button);

    internal bool IsCurrentRadioButtonAttachmentInRoot(RadioButton button, long attachment) =>
        !_disposed && !button.IsDisposed && button.AttachmentVersion == attachment && IsInRoot(button);

    internal void SetKeyboardFocus(bool focused, NumericFocusDisposition disposition = NumericFocusDisposition.Commit) =>
        SetKeyboardFocus(focused, disposition, suspensionOwner: null, expectedSuspensionFocusRevision: null);

    private void SetKeyboardFocus(bool focused, NumericFocusDisposition disposition, PopupOpenRequest? suspensionOwner,
        long? expectedSuspensionFocusRevision)
    {
        VerifyOwnerThread(); ThrowIfDisposed();
        if (focused) _popupKeyboardFocusSuspension = null;
        bool requestSuspension = !focused && suspensionOwner is not null;
        long expectedSuspensionRevision = expectedSuspensionFocusRevision.GetValueOrDefault();
        if (requestSuspension && (!expectedSuspensionFocusRevision.HasValue ||
            !IsCurrentPopupFocusSuspension(suspensionOwner!, expectedSuspensionRevision))) return;
        if (!focused)
        {
            long pressSequence = _primaryPointerPressSequence;
            UiElement? physicalOwnerBeforePreparation = _activePhysicalPointerOwner;
            object? physicalTokenBeforePreparation = _activePhysicalPointerToken;
            if (!PrepareInputCancellation(reconciliation: true) || _disposed ||
                _primaryPointerPressSequence != pressSequence) return;
            if (_activePhysicalPointerToken is not null &&
                (!ReferenceEquals(_activePhysicalPointerOwner, physicalOwnerBeforePreparation) ||
                 !ReferenceEquals(_activePhysicalPointerToken, physicalTokenBeforePreparation))) return;
            UiElement? physicalOwnerBeforePickerInvalidation = _activePhysicalPointerOwner;
            object? physicalTokenBeforePickerInvalidation = _activePhysicalPointerToken;
            InvalidatePendingInputActivations();
            if (_disposed || _primaryPointerPressSequence != pressSequence) return;
            if (_activePhysicalPointerToken is not null &&
                (!ReferenceEquals(_activePhysicalPointerOwner, physicalOwnerBeforePickerInvalidation) ||
                 !ReferenceEquals(_activePhysicalPointerToken, physicalTokenBeforePickerInvalidation))) return;
        }
        if (requestSuspension && !IsCurrentPopupFocusSuspension(suspensionOwner!, expectedSuspensionRevision)) return;
        if (_keyboardFocused == focused)
        {
            if (!focused && disposition == NumericFocusDisposition.Commit)
            {
                ResetFocusedOwnedTypeAhead();
                try { HandlePrivateEditorFocusDeparture(NumericFocusDisposition.Commit); }
                finally { ReassertKeyboardFocusLost(); }
            }
            return;
        }
        if (!requestSuspension)
        {
            _keyboardFocusRevision++;
            _inputRevision++;
        }
        if (!focused) ResetFocusedOwnedTypeAhead();
        if (!focused && _queuedPopupOpenRequest is { } queued)
        {
            _queuedPopupOpenRequest = null;
            queued.Cancel();
            queued.Dispose();
        }
        if (requestSuspension)
        {
            if (!IsCurrentPopupFocusSuspension(suspensionOwner!, expectedSuspensionRevision)) return;
            _logicalFocusOwner?.ResetLogicalFocusTypeAhead();
            if (!IsCurrentPopupFocusSuspension(suspensionOwner!, expectedSuspensionRevision)) return;
            _keyboardFocusRevision++;
            _inputRevision++;
            _keyboardFocused = false;
            _popupKeyboardFocusSuspension = suspensionOwner;
        }
        if (!focused)
        {
            if (!requestSuspension)
            {
                _logicalFocusOwner?.ResetLogicalFocusTypeAhead();
                _keyboardFocused = false;
            }
            _dragDrop?.Cancel(DragCompletionReason.Deactivated);
            if (requestSuspension && !ReferenceEquals(_popupKeyboardFocusSuspension, suspensionOwner)) return;
            CancelInput(cancelDrag: false);
            if (_disposed || requestSuspension && !ReferenceEquals(_popupKeyboardFocusSuspension, suspensionOwner)) return;
            _focusedControl?.NotifyFocusChanged();
            RefreshFocusStates();
            if (requestSuspension)
            {
                ReassertKeyboardFocusLost(suspensionOwner);
                return;
            }
            try
            {
                if (disposition is NumericFocusDisposition.Commit or NumericFocusDisposition.Cancel)
                    HandlePrivateEditorFocusDeparture(disposition);
            }
            finally { ReassertKeyboardFocusLost(); }
            return;
        }
        _focusedControl?.NotifyFocusChanged();
        _keyboardFocused = focused;
        RefreshFocusStates();
        _changed();
    }

    private bool IsCurrentPopupFocusSuspension(PopupOpenRequest request, long focusRevision) =>
        !_disposed && _keyboardFocused && _keyboardFocusRevision == focusRevision &&
        !request.Owner.IsDisposed && request.Owner.AttachmentVersion == request.AttachmentVersion &&
        !request.FocusTarget.IsDisposed && request.FocusTarget.AttachmentVersion == request.FocusAttachmentVersion &&
        ReferenceEquals(_focusedControl, request.FocusTarget) && _focusedAttachmentVersion == request.FocusAttachmentVersion &&
        _controls.Contains(request.FocusTarget, ReferenceEqualityComparer.Instance) && request.IsAnchorCurrent();

    private void ReassertKeyboardFocusLost(PopupOpenRequest? suspensionOwner = null)
    {
        if (_disposed) return;
        if (suspensionOwner is not null && !ReferenceEquals(_popupKeyboardFocusSuspension, suspensionOwner)) return;
        _logicalFocusOwner?.ResetLogicalFocusTypeAhead();
        ResetFocusedOwnedTypeAhead();
        if (suspensionOwner is not null && !ReferenceEquals(_popupKeyboardFocusSuspension, suspensionOwner)) return;
        if (!_keyboardFocused && _inputOwner == InputOwner.None) return;
        if (_keyboardFocused) { _keyboardFocusRevision++; _inputRevision++; }
        _keyboardFocused = false;
        CancelInput();
        if (_disposed) return;
        RefreshFocusStates();
        _changed();
    }

    internal void InputText(string text, TextEditor? expectedEditor = null, long expectedEditorAttachment = 0,
        long expectedFocusRevision = 0, long expectedInputRevision = 0, long expectedEditorInputRevision = 0,
        DisableRevisionStamp? expectedEditorDisableStamp = null)
    {
        using var trace = UiBenchmarkTrace.Begin(_traceIdentity, "input.typing");
        VerifyOwnerThread();
        Control? target = expectedEditor ?? (_focusedControl is { } focused && focused.TryGetTextInputRevision(out _) ? focused : null);
        long targetInputRevision = target is not null && target.TryGetTextInputRevision(out long capturedRevision) ? capturedRevision : 0;
        long targetAttachment = target?.AttachmentVersion ?? 0;
        DisableRevisionStamp? disableStamp = target is TextBox textBox ? CaptureOwnedEditorDisableRevisionStamp(textBox) : null;
        ThrowIfDisposed(); EnsureCurrent();
        if (target is null || !ReferenceEquals(_focusedControl, target) || target.IsDisposed ||
            target.AttachmentVersion != targetAttachment || !target.IsCurrentCommittedTextInputRevision(targetInputRevision) ||
            disableStamp is { IsCurrent: false }) return;
        if (expectedEditor is not null && (!ReferenceEquals(_focusedControl, expectedEditor) ||
            expectedEditor.AttachmentVersion != expectedEditorAttachment || expectedEditor.InputRevision != expectedEditorInputRevision ||
            expectedEditor.InputRevision != targetInputRevision || _keyboardFocusRevision != expectedFocusRevision ||
            _inputRevision != expectedInputRevision || !_keyboardFocused || _inputOwner != InputOwner.None ||
            !IsCurrentKeyboardTarget(expectedEditor, expectedEditorAttachment) || expectedEditorDisableStamp is { IsCurrent: false })) return;
        ArgumentNullException.ThrowIfNull(text);
        if (!HasTextFocus || text.Length == 0 || _inputOwner != InputOwner.None || !IsEnabled(target)) return;
        _inputRevision++;
        target.PreparePointerGeometry(GetContentBounds(target), _prepareTextBox, _prepareEditor, () => !_disposed);

        bool OrdinaryInputIsCurrent() => !_disposed && !target.IsDisposed && target.AttachmentVersion == targetAttachment &&
            target.TryGetTextInputRevision(out long revision) && revision == targetInputRevision &&
            ReferenceEquals(_focusedControl, target) && IsCurrentKeyboardTarget(target, targetAttachment) &&
            disableStamp is not { IsCurrent: false };
        bool FixedInputTargetIsCurrent() => !_disposed && !target.IsDisposed && target.AttachmentVersion == targetAttachment &&
            ReferenceEquals(_focusedControl, target) && IsCurrentKeyboardTarget(target, targetAttachment);
        bool NativeEditorInputIsCurrent() => expectedEditor is not null && !_disposed &&
            ReferenceEquals(_focusedControl, expectedEditor) && expectedEditor.AttachmentVersion == expectedEditorAttachment &&
            expectedEditor.InputRevision == expectedEditorInputRevision && _keyboardFocusRevision == expectedFocusRevision &&
            _inputRevision == expectedInputRevision + 1 && _keyboardFocused && _inputOwner == InputOwner.None &&
            IsCurrentKeyboardTarget(expectedEditor, expectedEditorAttachment) && expectedEditorDisableStamp is not { IsCurrent: false };
        void Changed() { if (disableStamp is not { IsCurrent: false }) _changed(); }
        target.ApplyCommittedTextInput(text, OrdinaryInputIsCurrent, FixedInputTargetIsCurrent,
            expectedEditor is null ? null : NativeEditorInputIsCurrent, Changed);
    }

    // Repeat is a native-host continuation of a key press. Keep its target fixed
    // across reconciliation and geometry preparation so focus cannot retarget it.
    internal bool RepeatTextInput(Control expected, long attachment, long focusRevision, long interactionGeneration,
        string? text, EditorKey? key, bool shift, Func<bool> nativeEligibility, DisableRevisionStamp? disableStamp)
    {
        VerifyOwnerThread();
        ThrowIfDisposed();
        EnsureCurrent();
        if (HasInputInteraction || disableStamp is { IsCurrent: false } ||
            !IsRepeatTargetCurrent(expected, attachment, focusRevision, interactionGeneration)) return false;
        if (!expected.AcceptsTextRepeat(text, key) || !IsOrdinaryTextRepeatTarget(expected, key) ||
            !expected.TryGetTextInputRevision(out long editorRevision)) return false;
        _inputRevision++;
        expected.PreparePointerGeometry(GetContentBounds(expected), _prepareTextBox, _prepareEditor, () => !_disposed);

        if (HasInputInteraction || disableStamp is { IsCurrent: false } ||
            !IsRepeatTargetCurrent(expected, attachment, focusRevision, interactionGeneration) ||
            !expected.TryGetTextInputRevision(out long currentEditorRevision) || currentEditorRevision != editorRevision || HasInputInteraction ||
            !IsRepeatTargetCurrent(expected, attachment, focusRevision, interactionGeneration) || !nativeEligibility() ||
            disableStamp is { IsCurrent: false }) return false;

        bool changed = expected.ApplyTextRepeat(text, key, shift, out TextSelectionChangedEventArgs? selectionChange);
        if (changed) _changed();
        expected.PublishTextSelectionChange(selectionChange);
        return disableStamp is not { IsCurrent: false } && IsRepeatTargetCurrent(expected, attachment, focusRevision, interactionGeneration);
    }

    internal bool IsOrdinaryTextRepeatTarget(Control target, EditorKey? action)
    {
        VerifyOwnerThread();
        if (!target.TryGetTextInputRevision(out _)) return false;
        for (UiNode? node = target.Parent; node is not null; node = node.Parent)
            if (node is UiElement owner && owner.BlocksPrivateTextRepeat(target, action)) return false;
        return true;
    }

    private bool IsRepeatTargetCurrent(Control expected, long attachment, long focusRevision, long interactionGeneration) =>
        !_disposed && !expected.IsDisposed && expected.IsAttached && expected.AttachmentVersion == attachment &&
        ReferenceEquals(_focusedControl, expected) && _focusedAttachmentVersion == attachment &&
        _keyboardFocused && _keyboardFocusRevision == focusRevision && _interactionGeneration == interactionGeneration && HasTextFocus &&
        _inputOwner == InputOwner.None && IsEnabled(expected) && IsCurrentKeyboardTarget(expected, attachment);

    internal bool EditorKeyPressed(EditorKey key, bool shift, bool control,
        Func<string?>? readClipboard = null, Action<string>? writeClipboard = null, Control? expectedTarget = null,
        NativeTextBoxSubmitIntent? nativeSubmitIntent = null)
    {
        VerifyOwnerThread();
        Control? destination = expectedTarget ?? (_focusedControl is { } focused && focused.TryGetTextInputRevision(out _) ? focused : null);
        if (destination is not null) InvalidateTextWordClickCandidate();
        return destination is not null && destination.HandleTextKeyCommand(this, key, shift, control,
            readClipboard, writeClipboard, nativeSubmitIntent, true, TextCommandRoute.Direct);
    }

    internal bool TryCaptureTextCommandAdmission(Control target, EditorKey key, bool clipboard, Control? expectedEditor,
        Func<bool>? stillAdmissible, out TextCommandRootAdmission admission)
    {
        VerifyOwnerThread();
        long focusRevision = _keyboardFocusRevision, inputRevision = _inputRevision, interaction = _interactionGeneration;
        long attachment = target.AttachmentVersion;
        DisableRevisionStamp? ownedDisable = target is TextBox textBox ? CaptureOwnedEditorDisableRevisionStamp(textBox) : null;
        DisableRevisionStamp targetDisable = CaptureDisableRevisionStamp(target);
        admission = new(target, focusRevision, inputRevision, interaction, attachment, ownedDisable,
            targetDisable, clipboard, key, expectedEditor);
        if (clipboard && expectedEditor is not null &&
            (!CanExecuteTextClipboardCommandCore(expectedEditor, key, expectedEditor,
                expectedEditor.AttachmentVersion, requireCurrentFocus: true) || stillAdmissible?.Invoke() == false)) return false;
        ThrowIfDisposed(); EnsureCurrent();
        return IsTextCommandAdmissionCurrent(admission, inputRevision, stillAdmissible);
    }

    internal bool TryReserveTextCommand(TextCommandRootAdmission admission, out long reservedInputRevision)
    {
        VerifyOwnerThread();
        reservedInputRevision = 0;
        if (!IsTextCommandAdmissionCurrent(admission, admission.InputRevision, stillAdmissible: null)) return false;
        _inputRevision++;
        reservedInputRevision = _inputRevision;
        return true;
    }

    internal bool IsTextCommandAdmissionCurrent(TextCommandRootAdmission admission, long inputRevision,
        Func<bool>? stillAdmissible)
    {
        Control target = admission.Target;
        bool Current() => !_disposed && !target.IsDisposed && target.IsAttached && target.AttachmentVersion == admission.AttachmentVersion &&
            ReferenceEquals(_focusedControl, target) && _focusedAttachmentVersion == admission.AttachmentVersion &&
            _keyboardFocused && _keyboardFocusRevision == admission.FocusRevision && _inputRevision == inputRevision &&
            _interactionGeneration == admission.InteractionGeneration && HasTextFocus && _inputOwner == InputOwner.None &&
            IsEnabled(target) && IsCurrentKeyboardTarget(target, admission.AttachmentVersion) &&
            admission.TargetDisableStamp.IsCurrent && admission.OwnedDisableStamp is not { IsCurrent: false };
        if (!Current()) return false;
        if (admission.Clipboard && admission.ExpectedEditor is { } expected &&
            (!CanExecuteTextClipboardCommandCore(expected, admission.Key, expected, admission.AttachmentVersion,
                requireCurrentFocus: true) || stillAdmissible?.Invoke() == false)) return false;
        return Current();
    }

    internal bool IsTextCommandFocusCurrent(TextCommandRootAdmission admission, long reservedInputRevision) =>
        !_disposed && !admission.Target.IsDisposed && ReferenceEquals(_focusedControl, admission.Target) && _keyboardFocused &&
        _keyboardFocusRevision == admission.FocusRevision && _inputRevision == reservedInputRevision &&
        _interactionGeneration == admission.InteractionGeneration && admission.Target.AttachmentVersion == admission.AttachmentVersion &&
        HasTextFocus && _inputOwner == InputOwner.None && IsEnabled(admission.Target) &&
        IsCurrentKeyboardTarget(admission.Target, admission.AttachmentVersion) &&
        admission.TargetDisableStamp.IsCurrent && admission.OwnedDisableStamp is not { IsCurrent: false };

    internal void PublishTextCommandChanged(TextCommandRootAdmission admission, long reservedInputRevision)
    {
        if (IsTextCommandFocusCurrent(admission, reservedInputRevision)) _changed();
    }

    internal void PrepareTextCommandGeometry(Control target, Func<bool> rootIsCurrent) =>
        target.PreparePointerGeometry(GetContentBounds(target), _prepareTextBox, _prepareEditor, rootIsCurrent);

    internal bool CanExecuteTextClipboardCommand(Control editor, EditorKey key, Control? returnFocus,
        long returnFocusAttachment, bool opening)
    {
        VerifyOwnerThread();
        return CanExecuteTextClipboardCommandCore(editor, key, opening ? returnFocus : editor,
            opening ? returnFocusAttachment : editor.AttachmentVersion,
            requireCurrentFocus: !opening);
    }

    private bool CanExecuteTextClipboardCommandCore(Control editor, EditorKey key, Control? expectedFocus,
        long expectedAttachment, bool requireCurrentFocus)
    {
        if (_disposed || _updating || key is not (EditorKey.Copy or EditorKey.Cut or EditorKey.Paste) ||
            !_keyboardFocused || _inputOwner != InputOwner.None || _dragDrop?.HasInputOperation == true ||
            _semanticInvocation || expectedAttachment != editor.AttachmentVersion || !ReferenceEquals(expectedFocus, editor) ||
            requireCurrentFocus && (!ReferenceEquals(_focusedControl, editor) || _focusedAttachmentVersion != expectedAttachment) ||
            !IsClipboardEditorEligible(editor, expectedAttachment)) return false;
        return editor.CanExecuteClipboardCommand(key);
    }

    private bool IsClipboardEditorEligible(Control editor, long attachmentVersion) =>
        !_disposed && !editor.IsDisposed && !editor.IsDetaching && editor.OwnerThreadId == _ownerThreadId &&
        editor.IsAttached && editor.AttachmentVersion == attachmentVersion && IsInRoot(editor) &&
        _controls.Contains(editor, ReferenceEqualityComparer.Instance) && IsEnabled(editor) && HasPlacement(editor) &&
        !TabView.TryGetHiddenPageOwner(this, editor, out _);

    internal bool ClipboardKeyPressed(EditorKey key, Action<Action<string?, string?>>? readClipboard,
        Func<string, string?>? writeClipboard, Control? expectedEditor = null, Func<bool>? stillAdmissible = null,
        Action? afterAcceptedEdit = null)
    {
        VerifyOwnerThread();
        if (expectedEditor is null && _focusedControl is Control originalFocus &&
            originalFocus.ResolveFocusedInputOwner() is { } inputOwner)
        {
            long attachment = originalFocus.AttachmentVersion, focusRevision = _keyboardFocusRevision;
            if (inputOwner.HandleFocusedClipboardCommand(this, originalFocus, key, readClipboard,
                writeClipboard, stillAdmissible)) return true;
            if (_disposed || originalFocus.IsDisposed || originalFocus.AttachmentVersion != attachment ||
                !IsInRoot(originalFocus) || !ReferenceEquals(_focusedControl, originalFocus) ||
                _focusedAttachmentVersion != attachment || _keyboardFocusRevision != focusRevision) return false;
        }
        Control? destination = expectedEditor ?? (_focusedControl is { } focused && focused.TryGetTextInputRevision(out _) ? focused : null);
        return destination is not null && destination.HandleTextClipboardCommand(this, key, readClipboard,
            writeClipboard, expectedEditor, stillAdmissible, afterAcceptedEdit);
    }

    internal Action<Action<string?, string?, Action<bool>>>? CreateTextClipboardRead(
        TextCommandRootAdmission admission, long reservedInputRevision,
        Action<Action<string?, string?>>? readClipboard, Func<bool>? stillAdmissible)
    {
        if (readClipboard is null) return null;
        return complete =>
        {
            long serial = ++_clipboardReadSerial;
            readClipboard((value, failure) =>
            {
                VerifyOwnerThread();
                if (serial != _clipboardReadSerial ||
                    !IsTextCommandAdmissionCurrent(admission, reservedInputRevision, stillAdmissible)) return;
                complete(value, failure, admitted =>
                {
                    if (admitted && serial == _clipboardReadSerial && !_disposed) _changed();
                });
            });
        };
    }

    internal bool FocusNext(bool backwards)
        => FocusNextCore(backwards, null, 0, out _);

    internal MenuInputCompletion FocusNextFromMenu(MenuInputState expected, bool backwards, long operationSerial,
        out MenuInputState completed)
    {
        completed = default;
        bool traversed = FocusNextCore(backwards, expected, operationSerial, out completed);
        if (!traversed && completed.Coordinator is null)
        {
            if (!IsMenuInputStateCurrent(expected)) return MenuInputCompletion.Superseded;
            completed = CaptureMenuInputState();
            return MenuInputCompletion.CompletedWithoutTarget;
        }
        if (!IsMenuInputStateCurrent(completed)) return MenuInputCompletion.Superseded;
        return traversed ? MenuInputCompletion.Completed : MenuInputCompletion.CompletedWithoutTarget;
    }

    private bool FocusNextCore(bool backwards, MenuInputState? expected, long operationSerial,
        out MenuInputState completed)
    {
        VerifyOwnerThread(); ThrowIfDisposed();
        completed = default;
        if (expected is { } beforeEnsure && !IsMenuInputStateCurrent(beforeEnsure)) return false;
        long requestSerial = BeginExplicitFocusRequest();
        bool RequestCurrent() => IsExplicitFocusRequestCurrent(requestSerial) && !_updating &&
            (expected is null || operationSerial == _menuOperationSerial &&
                expected.Value.OperationSerial == operationSerial && _keyboardFocused &&
                _inputOwner == InputOwner.None && _activeControl is null);
        EnsureCurrent();
        if (!RequestCurrent()) return false;
        if (HasSliderMouseInteraction || SuppressFocusTraversalAndPointerWheel) return false;
        BlockLayoutResult? completedLayout = GetCompletedBlockLayout();
        HashSet<Control> placed = completedLayout is not null && _blockPlacementMembers is not null &&
            ReferenceEquals(completedLayout.Placements, _placements)
            ? _committedVisibleControls
            : new HashSet<Control>(_placements.Where(placement => IsVisibleForInput(placement.Control))
                .Select(placement => placement.Control), ReferenceEqualityComparer.Instance);
        IEnumerable<Control> controls = GetRootMembershipIndex()?.Controls ??
            UiNode.EnumerateAllElements(_root).OfType<Control>();
        var ownerTraversalSnapshots = new Dictionary<object, object>(ReferenceEqualityComparer.Instance);
        List<TabTraversalEntry> groupedTargets = [];
        foreach (Control candidate in controls)
        {
            if (!placed.Contains(candidate) || !candidate.IsTabTraversalCandidate || !IsEnabled(candidate) ||
                !candidate.IsKeyboardFocusEligible(this, completedLayout)) continue;
            if (candidate.ResolveTabTraversalGroupOwner() is { } owner)
            {
                object identity = owner.ResolveTabTraversalSnapshotIdentity();
                if (!ownerTraversalSnapshots.TryGetValue(identity, out object? snapshot))
                {
                    snapshot = owner.CaptureTabTraversalSnapshot(this, placed);
                    if (snapshot is not null) ownerTraversalSnapshots.Add(identity, snapshot);
                }
                if (snapshot is not null && owner.TryGetTabTraversalEntry(candidate, snapshot, out TabTraversalEntry? entry))
                {
                    if (entry is { } contribution) groupedTargets.Add(contribution);
                    continue;
                }
            }
            groupedTargets.Add(new(candidate, candidate));
        }
        if (groupedTargets.Count == 0) return false;
        Control? canonicalFocus = _focusedControl;
        if (canonicalFocus?.ResolveTabTraversalGroupOwner() is { } focusedOwner)
        {
            object identity = focusedOwner.ResolveTabTraversalSnapshotIdentity();
            if (!ownerTraversalSnapshots.TryGetValue(identity, out object? snapshot))
            {
                snapshot = focusedOwner.CaptureTabTraversalSnapshot(this, placed);
                if (snapshot is not null) ownerTraversalSnapshots.Add(identity, snapshot);
            }
            if (snapshot is not null) canonicalFocus = focusedOwner.CanonicalizeTabTraversalFocus(canonicalFocus!, snapshot);
        }
        else if (canonicalFocus is not null)
            canonicalFocus = canonicalFocus.ResolveTabFocusCandidate();
        int current = groupedTargets.FindIndex(entry => ReferenceEquals(entry.Position, canonicalFocus) ||
            ReferenceEquals(entry.Destination, canonicalFocus));
        int index = current < 0 ? (backwards ? groupedTargets.Count : -1) : current;
        Control? target = null;
        for (int step = 0; step < groupedTargets.Count; step++)
        {
            index = backwards
                ? (index == 0 ? groupedTargets.Count - 1 : index - 1)
                : (index == groupedTargets.Count - 1 ? 0 : index + 1);
            Control? destination = groupedTargets[index].Destination;
            if (destination is null || !destination.IsTabTraversalStop) continue;
            target = destination;
            break;
        }
        if (target is null) return false;
        UiElement? traversalOwner = target.ResolveTabTraversalGroupOwner();
        if (traversalOwner is not null &&
            traversalOwner.TryPrepareTabTraversalTarget(this, target, _focusedControl, out Control? preparedTarget))
        {
            if (preparedTarget is null || !preparedTarget.IsTabTraversalStop || !IsVisibleForInput(preparedTarget)) return false;
            target = preparedTarget;
        }
        UiElement? targetOwner = target.ResolveTabTraversalGroupOwner();
        object? targetSnapshot = null;
        if (targetOwner is not null)
            ownerTraversalSnapshots.TryGetValue(targetOwner.ResolveTabTraversalSnapshotIdentity(), out targetSnapshot);
        long attachmentVersion = target.AttachmentVersion;
        bool TabAuthorityCurrent() => !target.IsDisposed && target.AttachmentVersion == attachmentVersion &&
            IsExplicitFocusRequestCurrent(requestSerial) && target.IsTabTraversalStop && (targetOwner is null ||
                targetOwner.IsCurrentTabTraversalTarget(this, target, attachmentVersion, targetSnapshot));
        if (!TabAuthorityCurrent()) return false;
        bool focusRequestCompleted = false;
        object? ownerAdmission = null;
        bool ownerHandled = targetOwner is not null && targetOwner.TrySetFocusedTabTraversalTarget(this, target,
            attachmentVersion, TabAuthorityCurrent, operationSerial, out ownerAdmission, out focusRequestCompleted);
        if (!ownerHandled)
        {
            focusRequestCompleted = SetFocusedControl(target, NumericFocusDisposition.Commit, operationSerial,
                targetAuthority: TabAuthorityCurrent, explicitFocusRequestSerial: requestSerial);
        }
        if (operationSerial != 0 && !focusRequestCompleted) return false;
        if (ownerHandled && !focusRequestCompleted) return true;
        if (!RequestCurrent() || target.IsDisposed || target.AttachmentVersion != attachmentVersion ||
            !IsInRoot(target) || !ReferenceEquals(_focusedControl, target)) return true;
        if (!TabAuthorityCurrent()) return operationSerial == 0;
        if (ownerHandled)
            targetOwner!.RevealFocusedTabTraversalTarget(this, target, attachmentVersion, ownerAdmission!);
        else
        {
            EnsureCurrent();
            if (!RequestCurrent()) return false;
            if (!TabAuthorityCurrent() || !ReferenceEquals(_focusedControl, target)) return operationSerial == 0;
            RevealFocusedControl(target, attachmentVersion, targetAuthority: TabAuthorityCurrent);
        }
        if (!RequestCurrent() || !TabAuthorityCurrent() || !ReferenceEquals(_focusedControl, target))
            return operationSerial == 0;
        completed = CaptureMenuInputState();
        return true;
    }

    internal bool OwnedPointerOperationEscapePressed()
    {
        VerifyOwnerThread(); ThrowIfDisposed();
        if (_inputOwner == InputOwner.Mouse && _activeInputPressIdentity is long pressIdentity &&
            _activeControl is Button button && ReferenceEquals(_activeButton, button) &&
            _activePhysicalPointerOwner is { } buttonOwner && _activePhysicalPointerToken is { } buttonToken &&
            CanContinueOwnedInputPress(button, pressIdentity) &&
            IsCurrentOwnedControlInput(buttonOwner, buttonToken, button, _activeAttachmentVersion) &&
            buttonOwner.CancelPointerOperationForEscape(buttonToken))
        {
            CancelInput();
            return true;
        }
        if (_dragDrop?.HasInputOperation == true)
        {
            _dragDrop.Cancel(DragCompletionReason.Escape);
            return true;
        }
        EnsureCurrent();
        if (_inputOwner != InputOwner.Mouse || _activeInputPressIdentity is not null || _activeButton is not null ||
            _activePhysicalPointerOwner is not { } owner ||
            _activePhysicalPointerToken is not { } token || !owner.CancelPointerOperationForEscape(token)) return false;
        CancelInput();
        return true;
    }

    internal bool PageNavigationKey(bool forward, bool shift, bool control, bool alt, bool super)
    {
        VerifyOwnerThread(); ThrowIfDisposed();
        if (!_keyboardFocused || alt || super || _inputOwner != InputOwner.None ||
            _focusedControl is not Control source || source.ResolveLogicalFocusOwner() is not { } owner) return false;
        if (!IsCurrentKeyboardTarget(source) ||
            !IsTypeAheadOwnerEligible(owner) || !IsTypeAheadControlEligible(source)) return false;
        return owner.HandleCollectionPageNavigation(this, source, forward, shift, control);
    }

    internal CollectionPageNavigationStamp CaptureCollectionPageNavigationStampForOwner(UiElement owner, Control focused) =>
        new(owner, owner.AttachmentVersion, focused, focused.AttachmentVersion, _root.AttachmentVersion,
            _inputRevision, _keyboardFocusRevision, _interactionGeneration, CaptureDisableRevisionStamp(focused));

    internal bool TryReserveCollectionPageNavigationForOwner(CollectionPageNavigationStamp stamp, UiElement owner,
        Control focused, out BlockLayoutResult? layout)
    {
        layout = null;
        if (!ReferenceEquals(stamp.Owner, owner) || !ReferenceEquals(stamp.Focused, focused) || _disposed ||
            !_keyboardFocused || _inputOwner != InputOwner.None || !ReferenceEquals(_focusedControl, focused) ||
            owner.IsDisposed || owner.AttachmentVersion != stamp.OwnerAttachment || !IsInRoot(owner) ||
            !_elements.Contains(owner, ReferenceEqualityComparer.Instance) ||
            focused.IsDisposed || focused.AttachmentVersion != stamp.FocusedAttachment ||
            !ReferenceEquals(focused.ResolveLogicalFocusOwner(), owner) ||
            _root.AttachmentVersion != stamp.RootAttachment || _inputRevision != stamp.InputRevision ||
            _keyboardFocusRevision != stamp.FocusRevision || _interactionGeneration != stamp.InteractionGeneration ||
            !stamp.DisableStamp.IsCurrent || !IsInputFocusOwnerEligible(owner) ||
            !IsCurrentKeyboardTarget(focused) || !IsTypeAheadOwnerEligible(owner) || !IsTypeAheadControlEligible(focused))
            return false;

        _inputRevision = unchecked(_inputRevision + 1);
        layout = _usesBlockLayout && !_modelDirty && !_stateChanged ? _completedBlockLayout : null;
        return true;
    }

    internal Control? FocusedControl => _focusedControl;
    internal long FocusedAttachmentVersion => _focusedAttachmentVersion;
    private bool IsCurrentFocusPlacementCandidate(Control target, long rootAttachment,
        long placementRevision, long modelRevision, long inputTreeRevision) =>
        !_disposed && _updating && _root.AttachmentVersion == rootAttachment &&
        _placementReplacementCount == placementRevision && _modelRevision == modelRevision &&
        _inputTreeChangeRevision == inputTreeRevision && _controls.Contains(target, ReferenceEqualityComparer.Instance) &&
        IsInRoot(target) && HasPlacement(target) &&
        (_candidateVisibleControls is null || _candidateVisibleControls.Contains(target));
    internal bool IsKeyboardFocused => _keyboardFocused;
    internal UiRoot Root => _root;
    internal bool IsLogicalFocusOwner(UiElement owner) => ReferenceEquals(_logicalFocusOwner, owner);
    internal bool IsCurrentInputFocusOwner(UiElement owner, long keyboardRevision) => !_disposed &&
        _keyboardFocusRevision == keyboardRevision && ReferenceEquals(_logicalFocusOwner, owner);
    internal bool CanApplyPendingInputFocus => !_disposed && !_updating && _hasViewport;
    internal bool IsInputFocusLayoutSettling => _updating || _modelDirty || _stateChanged;
    internal bool IsInputFocusModelDirty => _modelDirty;

    internal Func<bool> CaptureFocusRequestRootAuthority(UiElement owner, Control target)
    {
        Control? originalFocus = _focusedControl;
        bool originalKeyboardFocus = _keyboardFocused;
        InputOwner originalInputOwner = _inputOwner;
        long focusRevision = _keyboardFocusRevision, inputRevision = _inputRevision, interaction = _interactionGeneration;
        long ownerAttachment = owner.AttachmentVersion, targetAttachment = target.AttachmentVersion;
        DisableRevisionStamp targetDisable = CaptureDisableRevisionStamp(target);
        return () => !_disposed && _keyboardFocused == originalKeyboardFocus && _inputOwner == originalInputOwner &&
            ReferenceEquals(_logicalFocusOwner, owner) && ReferenceEquals(_focusedControl, originalFocus) &&
            _keyboardFocusRevision == focusRevision && _inputRevision == inputRevision && _interactionGeneration == interaction &&
            !owner.IsDisposed && owner.AttachmentVersion == ownerAttachment && IsInRoot(owner) &&
            !target.IsDisposed && target.AttachmentVersion == targetAttachment && IsInRoot(target) && targetDisable.IsCurrent;
    }

    internal bool IsInputFocusOwnerEligible(UiElement owner) => !_disposed && !owner.IsDisposed && IsInRoot(owner) &&
        ContainsCurrentElement(owner) && owner.IsEnabled && (owner is not Control control || IsEnabled(control)) &&
        !TabView.TryGetHiddenPageOwner(this, owner, out _);

    internal bool IsInputListViewOwnerEligible(ListView view) =>
        IsInputFocusOwnerEligible(view) && IsListViewEnabled(view);

    internal bool IsCurrentReleasedInputAction(long inputRevision, long focusRevision, long interactionGeneration,
        DisableRevisionStamp? disableStamp) => !_disposed && _inputOwner == InputOwner.None && _activeControl is null &&
        _inputRevision == inputRevision && _keyboardFocusRevision == focusRevision &&
        _interactionGeneration == interactionGeneration && disableStamp?.IsCurrent == true;

    internal bool IsCurrentInputControlRoute(UiElement owner, Control target, bool hasHostViewport,
        LogicalBounds hostViewport, bool usesBlockLayout, LogicalBounds layoutViewport) =>
        IsInputFocusOwnerEligible(owner) && IsInputFocusTargetEligible(target) &&
        _hasHostViewport == hasHostViewport && (!_hasHostViewport || _viewport == hostViewport) &&
        _usesBlockLayout == usesBlockLayout && (!_usesBlockLayout || _viewport == layoutViewport);
    internal bool UsesBlockLayoutForOwner => _usesBlockLayout;
    internal DisableRevisionStamp? ActiveInputDisableStampForOwner => _activeDisableRevisionStamp;

    internal bool IsCurrentInputState(long inputRevision, long focusRevision, long interactionGeneration) =>
        _inputOwner == InputOwner.None && _inputRevision == inputRevision &&
        _keyboardFocusRevision == focusRevision && _interactionGeneration == interactionGeneration;

    internal bool IsCurrentInputIdentity(long inputRevision, long focusRevision, long interactionGeneration,
        bool keyboardFocused, Control? focusedControl, long focusedAttachment, TypeAheadAncestorStamp[] ancestry) =>
        !_disposed && _inputRevision == inputRevision && _keyboardFocusRevision == focusRevision &&
        _interactionGeneration == interactionGeneration && _keyboardFocused == keyboardFocused &&
        ReferenceEquals(_focusedControl, focusedControl) &&
        (focusedControl is null || !focusedControl.IsDisposed && focusedControl.AttachmentVersion == focusedAttachment) &&
        IsInputFocusAncestryCurrent(ancestry);

    internal bool IsInputViewportCurrent(bool hasHostViewport, LogicalBounds hostViewport) =>
        _hasHostViewport == hasHostViewport && (!_hasHostViewport || _viewport == hostViewport);

    internal bool HasInputHostViewport => _hasHostViewport;
    internal LogicalBounds InputHostViewport => _viewport;
    internal long PrimaryPointerPressSequenceForOwner => _primaryPointerPressSequence;
    internal double PointerXForOwner => _pointerX;
    internal double PointerYForOwner => _pointerY;

    internal void SetPointerWithinHostViewport(double x, double y)
    {
        _pointerX = x;
        _pointerY = y;
        _pointerInside = double.IsFinite(x) && double.IsFinite(y) &&
            (!_hasHostViewport || _viewport.Contains(x, y));
    }

    internal bool EnsureCurrentForInput()
    {
        if (_disposed) return false;
        try { EnsureCurrent(); }
        catch (ObjectDisposedException) when (_disposed) { return false; }
        return !_disposed;
    }

    internal bool IsInputFocusTargetEligible(Control target) => !_disposed && !target.IsDisposed && IsInRoot(target) &&
        _controls.Contains(target, ReferenceEqualityComparer.Instance) && IsEnabled(target) && HasPlacement(target) &&
        !TabView.TryGetHiddenPageOwner(this, target, out _);

    internal bool IsCurrentCollectionInput(UiElement owner, Control target) => _keyboardFocused &&
        IsInputFocusOwnerEligible(owner) && IsInputFocusTargetEligible(target);

    internal bool TrySetFocusedControlFromOwner(Control target)
    {
        if (!IsInputFocusTargetEligible(target)) return false;
        SetFocusedControl(target);
        return !_disposed && !target.IsDisposed && ReferenceEquals(_focusedControl, target);
    }

    internal bool IsCurrentDataGridPendingFocus(DataGrid grid, Control target, long focusRevision,
        long inputRevision, long interactionGeneration) => !_disposed && _keyboardFocused &&
        _inputOwner == InputOwner.None && ReferenceEquals(_focusedControl, target) &&
        _focusedAttachmentVersion == target.AttachmentVersion && _keyboardFocusRevision == focusRevision &&
        _inputRevision == inputRevision && _interactionGeneration == interactionGeneration &&
        IsEnabled(grid) &&
        !target.IsDisposed && IsInRoot(target) && _controls.Contains(target, ReferenceEqualityComparer.Instance) &&
        IsEnabled(target);

    internal bool IsDataGridHandoffTargetEligible(DataGrid grid, Control target) => !_disposed &&
        IsEnabled(grid) && !target.IsDisposed && IsInRoot(target) &&
        IsEnabled(target);

    internal bool PublishDataGridFocusStates(Control target, Func<bool> current) =>
        !_disposed && target is not null && current() && RefreshFocusStates(current);

    internal bool TrySetFocusForPendingFocusRepair(UiElement owner, object operation, Control target,
        out MenuInputState completed)
    {
        completed = default;
        if (_pendingFocusRepair is not { } obligation || !ReferenceEquals(obligation.Owner, owner) ||
            !ReferenceEquals(obligation.Operation, operation) || !IsCurrentPendingFocusRepair(obligation)) return false;
        MenuInputState before = CaptureMenuInputState();
        long modelRevision = _modelRevision, inputTreeRevision = _inputTreeChangeRevision;
        long rootAttachment = _root.AttachmentVersion, placementRevision = _placementReplacementCount;
        if (before != obligation.Authority || !IsCurrentFocusPlacementCandidate(target, rootAttachment,
                placementRevision, modelRevision, inputTreeRevision)) return false;

        bool SourceCurrent() => ReferenceEquals(_pendingFocusRepair, obligation) &&
            IsCurrentPendingFocusRepair(obligation);
        bool TargetCurrent() => IsInputFocusTargetEligible(owner, target) &&
            IsCurrentFocusPlacementCandidate(target, rootAttachment, placementRevision, modelRevision,
                inputTreeRevision);
        if (!TrySetFocusedControlFromOwner(target, SourceCurrent, TargetCurrent,
                NumericFocusDisposition.Preserve, out completed)) return false;
        return ReferenceEquals(_pendingFocusRepair, obligation) &&
            !owner.IsDisposed && owner.AttachmentVersion == obligation.OwnerAttachment &&
            owner.OwnerThreadId == _ownerThreadId && IsInRoot(owner) &&
            _elements.Contains(owner, ReferenceEqualityComparer.Instance) &&
            owner.IsFocusReconciliationOperationCurrent(operation) &&
            ReferenceEquals(_focusedControl, target) && _focusedAttachmentVersion == target.AttachmentVersion &&
            IsMenuInputStateCurrent(completed) && IsInputFocusTargetEligible(owner, target) &&
            IsCurrentFocusPlacementCandidate(target, rootAttachment, placementRevision, modelRevision,
                inputTreeRevision) && _modelRevision == modelRevision &&
            _inputTreeChangeRevision == inputTreeRevision;
    }

    internal bool IsInputRevealOwnerEligible(UiElement owner) => IsInputFocusOwnerEligible(owner);
    internal bool IsInputRevealTargetEligible(Control target) => !_disposed && !target.IsDisposed && IsInRoot(target) &&
        _controls.Contains(target, ReferenceEqualityComparer.Instance) && HasPlacement(target);
    internal bool TryGetCompletedInputBounds(Control target, out LayoutBox bounds)
    {
        if (_completedBlockLayout is { } layout && layout.TryGetDisplayBounds(target, out bounds)) return true;
        bounds = default;
        return false;
    }

    internal bool IsTypeAheadOwnerEligible(UiElement owner) => !owner.IsDisposed && IsInRoot(owner) &&
        !TabView.TryGetHiddenPageOwner(this, owner, out _) && TypeAheadAncestorsEligible(owner);

    private TypeAheadAncestorStamp[] CaptureTypeAheadAncestry(UiNode node)
    {
        var stamps = new List<TypeAheadAncestorStamp>();
        for (UiNode? current = node; current is not null; current = current.Parent)
            if (current is UiElement element)
                stamps.Add(new(element, element.Parent, element.AttachmentVersion, element.DisableRevision, element.DragEligibilityRevision));
        return stamps.ToArray();
    }

    private bool IsTypeAheadAncestryCurrent(TypeAheadAncestorStamp[] stamps) => stamps.All(stamp =>
        !stamp.Element.IsDisposed && ReferenceEquals(stamp.Element.Parent, stamp.Parent) &&
        stamp.Element.AttachmentVersion == stamp.AttachmentVersion && stamp.Element.DisableRevision == stamp.DisableRevision &&
        stamp.Element.DragEligibilityRevision == stamp.DragEligibilityRevision && stamp.Element.IsEnabled &&
        stamp.Element.StoredDisplay != LayoutDisplay.None && stamp.Element.StoredVisibility == VisibilityMode.Visible);

    internal TypeAheadAncestorStamp[] CaptureInputFocusAncestry(UiNode node) => CaptureTypeAheadAncestry(node);
    internal bool IsInputFocusAncestryCurrent(TypeAheadAncestorStamp[] stamps) => IsTypeAheadAncestryCurrent(stamps);
    internal bool IsCurrentTabViewHeaderAncestry(TypeAheadAncestorStamp[] stamps) =>
        stamps.Length != 0 && ReferenceEquals(stamps[^1].Element, _root) &&
        IsInputFocusAncestryCurrent(stamps) && !stamps[^1].Element.HasDetachingNodeInSubtree();

    internal bool IsTypeAheadControlEligible(Control control) => !control.IsDisposed && IsInRoot(control) &&
        _controls.Contains(control, ReferenceEqualityComparer.Instance) && HasPlacement(control) &&
        !TabView.TryGetHiddenPageOwner(this, control, out _) && TypeAheadAncestorsEligible(control);

    private bool TypeAheadAncestorsEligible(UiNode node)
    {
        for (UiNode? current = node; current is not null; current = current.Parent)
            if (current is UiElement element && (element.IsDisposed || !element.IsEnabled ||
                element.StoredDisplay == LayoutDisplay.None || element.StoredVisibility != VisibilityMode.Visible)) return false;
        return true;
    }

    internal bool IsListViewInputCurrent(ListView view, ListViewRow row) => !_disposed && _keyboardFocused && !view.IsDisposed && !row.IsDisposed &&
        IsInRoot(view) && IsListViewEnabled(view) && IsEnabled(row) && ContainsCurrentControl(row) &&
        HasPlacement(row) && !TabView.TryGetHiddenPageOwner(this, view, out _);
    internal bool TryGetCompletedInputPlacement(UiElement element, out LogicalBounds borderBounds,
        out LogicalBounds contentBounds, out LogicalBounds clip)
    {
        borderBounds = contentBounds = clip = default;
        if (_disposed || _updating || _modelDirty || _stateChanged || element.IsDisposed ||
            element is Control inputControl && (!inputControl.IsAttached || !HasPlacement(inputControl)) ||
            element.HasDetachingNodeInSubtree() || !IsInRoot(element)) return false;
        if (_usesBlockLayout)
        {
            if (_completedBlockLayout is not { } layout || !layout.TryGetDisplayBounds(element, out LayoutBox box) ||
                !layout.TryGetProjectedClip(element, out LogicalBounds projectedClip)) return false;
            DisplayTransform transform = GetDisplayTransform(layout, element);
            if (!transform.IsInvertible) return false;
            clip = transform.InverseMap(projectedClip);
            borderBounds = box.BorderBox;
            contentBounds = box.ContentBox;
            return true;
        }
        if (element is not Control control || !HasPlacement(control)) return false;
        ControlPlacement? placement = _placements.Where(value => ReferenceEquals(value.Control, control))
            .Select(value => (ControlPlacement?)value).FirstOrDefault();
        if (placement is not { } current) return false;
        borderBounds = contentBounds = current.Bounds;
        clip = current.Clip;
        return true;
    }

    internal bool TryGetCompletedInputScrollState(UiElement element, out bool isScrollViewport, out LayoutBox box, out LogicalBounds clip,
        out (OverflowMode ModeX, double ExtentX, double Width, double OffsetX,
            OverflowMode ModeY, double ExtentY, double Height, double OffsetY) state)
    {
        isScrollViewport = false;
        box = default;
        clip = default;
        state = default;
        if (!CanProcessInputReveal || !IsInRoot(element) || _completedBlockLayout is not { } layout) return false;
        if (!layout.TryGetScrollState(element, out state) ||
            state.ModeX != OverflowMode.Auto && state.ModeY != OverflowMode.Auto) return true;
        isScrollViewport = true;
        return layout.TryGetDisplayBounds(element, out box) && layout.TryGetClip(element, out clip);
    }

    internal bool HasHostViewportForOwner => _hasHostViewport;
    internal LogicalBounds HostViewportForOwner => _viewport;
    internal LogicalBounds InputLayoutViewportForOwner => _usesBlockLayout ? _viewport : default;

    internal bool IsOwnedInputPressRetirementCurrent(Control target, long identity, long attachment, InputOwner owner) => !_disposed &&
        _activeInputPressIdentity == identity && ReferenceEquals(_activeControl, target) &&
        _activeAttachmentVersion == attachment && _inputOwner == owner && _interactionGeneration == identity;

    internal bool TryRetireOwnedInputPress(Control target, long identity, long attachment, InputOwner expectedOwner,
        long interactionGeneration,
        bool advanceInputRevision, out OwnedControlInputRetirement retirement)
    {
        retirement = default;
        if (_disposed || _activeInputPressIdentity != identity || !ReferenceEquals(_activeControl, target) ||
            _activeAttachmentVersion != attachment ||
            _interactionGeneration != interactionGeneration || identity != interactionGeneration ||
            _inputOwner != expectedOwner || expectedOwner is not (InputOwner.Mouse or InputOwner.Space)) return false;
        InputOwner owner = _inputOwner;
        _activeInputPressIdentity = null;
        _activeInputPressRootStamp = default;
        _activeControl = null;
        _activeAttachmentVersion = 0;
        if (advanceInputRevision) _inputRevision = unchecked(_inputRevision + 1);
        SetInputOwner(InputOwner.None);
        retirement = new(target, owner, attachment, _inputRevision, _keyboardFocusRevision, _interactionGeneration);
        return true;
    }

    internal bool TryCaptureInputPressReleaseState(Control target, long identity, out InputPressReleaseState state)
    {
        state = default;
        if (_disposed || _activeInputPressIdentity != identity || !ReferenceEquals(_activeControl, target) ||
            _inputOwner is not (InputOwner.Mouse or InputOwner.Space) || _interactionGeneration != identity ||
            _activeAttachmentVersion != target.AttachmentVersion || !_controls.Contains(target, ReferenceEqualityComparer.Instance) ||
            !IsInRoot(target)) return false;
        state = new(_inputOwner, _activeAttachmentVersion, _keyboardFocusRevision, _activeInputPressRootStamp,
            _activeDisableRevisionStamp);
        return true;
    }

    internal bool TryRefreshInputPressRelease(Control target, long identity, InputPressReleaseState state,
        out long inputRevision)
    {
        inputRevision = _inputRevision;
        try { EnsureCurrent(); }
        catch (ObjectDisposedException) when (_disposed) { return false; }
        if (_disposed || _activeInputPressIdentity != identity || !ReferenceEquals(_activeControl, target) ||
            _inputOwner != state.Owner || _interactionGeneration != identity || _activeAttachmentVersion != state.Attachment ||
            _activeInputPressRootStamp != state.RootStamp || _keyboardFocusRevision != state.FocusRevision ||
            target.AttachmentVersion != state.Attachment || state.DisableStamp is not { IsCurrent: true })
        {
            if (_activeInputPressIdentity == identity && ReferenceEquals(_activeControl, target)) CancelInput(reconciliation: true);
            return false;
        }
        inputRevision = _inputRevision;
        return true;
    }

    internal bool TryUpdateInputPressReleaseHover(Control target, long identity, InputPressReleaseState state,
        double x, double y, out InputPressRootStamp completionRootStamp, out long inputRevision)
    {
        completionRootStamp = state.RootStamp;
        inputRevision = _inputRevision;
        if (_disposed || state.Owner != InputOwner.Mouse || _activeInputPressIdentity != identity ||
            !ReferenceEquals(_activeControl, target) || _activeInputPressRootStamp != state.RootStamp ||
            _keyboardFocusRevision != state.FocusRevision || _interactionGeneration != identity ||
            _activeAttachmentVersion != state.Attachment || state.DisableStamp is not { IsCurrent: true }) return false;
        _inputRevision = unchecked(_inputRevision + 1);
        inputRevision = _inputRevision;
        completionRootStamp = state.RootStamp with { InputRevision = _inputRevision };
        _activeInputPressRootStamp = completionRootStamp;
        long releaseHoverInputRevision = _inputRevision;
        long releaseHoverFocusRevision = _keyboardFocusRevision;
        SetPointer(x, y);
        InputPressRootStamp releaseHoverRootStamp = completionRootStamp;
        bool Current() => !_disposed && _activeInputPressIdentity == identity && ReferenceEquals(_activeControl, target) &&
            _inputOwner == InputOwner.Mouse && _activeAttachmentVersion == state.Attachment && _interactionGeneration == identity &&
            _inputRevision == releaseHoverInputRevision && _keyboardFocusRevision == releaseHoverFocusRevision &&
            _activeInputPressRootStamp == releaseHoverRootStamp;
        if (!SetHoverAtGuarded(x, y, Current) || !Current())
        {
            if (_activeInputPressIdentity == identity && ReferenceEquals(_activeControl, target) &&
                _interactionGeneration == identity && _activeAttachmentVersion == state.Attachment)
                CancelInput(reconciliation: true);
            return false;
        }
        return true;
    }

    internal bool IsInputPressReleaseHit(Control target, long identity, InputPressReleaseState state,
        InputPressRootStamp completionRootStamp, double? x, double? y) =>
        x is double releaseX && y is double releaseY && state.Owner == InputOwner.Mouse &&
        _activeInputPressIdentity == identity && ReferenceEquals(_activeControl, target) && _inputOwner == state.Owner &&
        _activeAttachmentVersion == state.Attachment && _interactionGeneration == identity &&
        _activeInputPressRootStamp == completionRootStamp && _inputRevision == completionRootStamp.InputRevision &&
        _keyboardFocusRevision == state.FocusRevision && state.DisableStamp is { IsCurrent: true } &&
        target.AttachmentVersion == state.Attachment && _controls.Contains(target, ReferenceEqualityComparer.Instance) &&
        IsInRoot(target) && IsEnabled(target) && HasPlacement(target) && IsPlacementHit(target, releaseX, releaseY);

    internal bool IsInputPressReleaseStateCurrent(Control target, long identity, InputPressReleaseState state,
        InputPressRootStamp completionRootStamp) => !_disposed && _activeInputPressIdentity == identity &&
        ReferenceEquals(_activeControl, target) && _inputOwner == state.Owner && _interactionGeneration == identity &&
        _activeAttachmentVersion == state.Attachment && target.AttachmentVersion == state.Attachment &&
        _activeInputPressRootStamp == completionRootStamp && _inputRevision == completionRootStamp.InputRevision &&
        _keyboardFocusRevision == state.FocusRevision && state.DisableStamp is { IsCurrent: true };

    internal bool IsInputPressSpaceReleaseEligible(Control target, long identity, InputPressReleaseState state) =>
        state.Owner == InputOwner.Space && state.DisableStamp is { IsCurrent: true } &&
        IsCurrentKeyboardTarget(target, state.Attachment) &&
        (_ownsRoot ? ReferenceEquals(_spaceTarget, target) : _keyboardFocused && ReferenceEquals(_focusedControl, target)) &&
        _activeInputPressIdentity == identity && ReferenceEquals(_activeControl, target) && _inputOwner == InputOwner.Space &&
        _activeAttachmentVersion == state.Attachment && _interactionGeneration == identity;

    internal bool IsPlacementHitForOwner(Control control, double x, double y) => IsPlacementHit(control, x, y);

    internal bool PrepareOwnedInputPressRelease(Control target, long identity, double x, double y)
    {
        if (_inputOwner != InputOwner.Mouse || _activeInputPressIdentity != identity ||
            !ReferenceEquals(_activeControl, target) || !CanContinueOwnedInputPress(target, identity)) return false;
        InputPressRootStamp original = _activeInputPressRootStamp;
        try { EnsureCurrent(); }
        catch (ObjectDisposedException) when (_disposed) { return false; }
        if (_disposed || _inputOwner != InputOwner.Mouse || _activeInputPressIdentity != identity ||
            !ReferenceEquals(_activeControl, target) || _activeInputPressRootStamp != original ||
            !CanContinueOwnedInputPress(target, identity)) return false;
        long previousInput = _inputRevision;
        _inputRevision = unchecked(previousInput + 1);
        InputPressRootStamp current = original with { InputRevision = _inputRevision };
        _activeInputPressRootStamp = current;
        if (!target.TryAdvanceInputPressRootStamp(identity, original, current))
        {
            if (_activeInputPressIdentity == identity && ReferenceEquals(_activeControl, target)) CancelInput(reconciliation: true);
            return false;
        }
        SetPointer(x, y);
        bool Current() => !_disposed && _inputOwner == InputOwner.Mouse && _activeInputPressIdentity == identity &&
            ReferenceEquals(_activeControl, target) && _activeInputPressRootStamp == current &&
            _inputRevision == current.InputRevision && _keyboardFocusRevision == current.FocusRevision &&
            CanContinueOwnedInputPress(target, identity);
        if (!SetHoverAtGuarded(x, y, Current) || !Current())
        {
            if (_activeInputPressIdentity == identity && ReferenceEquals(_activeControl, target)) CancelInput(reconciliation: true);
            return false;
        }
        return true;
    }

    internal bool IsOwnedControlInputCurrent(Control target, InputOwner owner, long attachment,
        long inputRevision, long focusRevision, long interactionGeneration) => !_disposed &&
        !target.IsDisposed && ReferenceEquals(_activeControl, target) && _activeAttachmentVersion == attachment &&
        _inputOwner == owner && _inputRevision == inputRevision && _keyboardFocusRevision == focusRevision &&
        _interactionGeneration == interactionGeneration && target.AttachmentVersion == attachment;

    internal bool IsRetiredOwnedControlInputCurrent(OwnedControlInputRetirement retirement) => !_disposed &&
        _activeControl is null && _inputOwner == InputOwner.None && _inputRevision == retirement.InputRevision &&
        _keyboardFocusRevision == retirement.FocusRevision && _interactionGeneration == retirement.InteractionGeneration;

    internal void CancelInputForOwner(bool reconciliation) => CancelInput(reconciliation);
    internal void RunInputStateMutation(Action mutation)
    {
        ArgumentNullException.ThrowIfNull(mutation);
        bool previous = _stateMutation;
        _stateMutation = true;
        try { mutation(); }
        finally { _stateMutation = previous; }
    }
    internal bool IsInputLayoutDirtyForOwner => _modelDirty;

    internal bool TryGetCompletedOwnerLayout(UiElement owner, Control target, out BlockLayoutResult layout)
    {
        layout = null!;
        if (_disposed || !_usesBlockLayout || _updating || _modelDirty || _stateChanged ||
            owner.IsDisposed || target.IsDisposed ||
            owner.OwnerThreadId != _ownerThreadId || target.OwnerThreadId != _ownerThreadId ||
            !target.IsAttached || owner.HasDetachingNodeInSubtree() || target.HasDetachingNodeInSubtree() ||
            !IsInRoot(owner) || !IsInRoot(target) || !_elements.Contains(owner, ReferenceEqualityComparer.Instance) ||
            !_controls.Contains(target, ReferenceEqualityComparer.Instance) ||
            _completedBlockLayout is not { } completed) return false;
        layout = completed;
        return true;
    }

    internal bool TryGetPointerOperationLayout(UiElement owner, Control target, BlockLayoutResult? candidate,
        out BlockLayoutResult layout)
    {
        layout = null!;
        if (candidate is null)
        {
            if (!TryGetCompletedOwnerLayout(owner, target, out BlockLayoutResult completed) ||
                !HasPlacement(target) || !IsVisible(owner) || !IsVisible(target) ||
                TabView.TryGetHiddenPageOwner(this, owner, out _) || TabView.TryGetHiddenPageOwner(this, target, out _))
                return false;
            layout = completed;
            return true;
        }
        if (_disposed || !_usesBlockLayout || !_updating || _candidateVisibleControls is null ||
            owner.IsDisposed || target.IsDisposed || owner.OwnerThreadId != _ownerThreadId ||
            target.OwnerThreadId != _ownerThreadId || !target.IsAttached ||
            owner.HasDetachingNodeInSubtree() || target.HasDetachingNodeInSubtree() || !IsInRoot(owner) ||
            !IsInRoot(target) || !_elements.Contains(owner, ReferenceEqualityComparer.Instance) ||
            !_controls.Contains(target, ReferenceEqualityComparer.Instance) || !HasPlacement(target) ||
            !IsVisible(owner) || !IsPointerOperationTargetVisibleInCandidate(target) ||
            TabView.TryGetHiddenPageOwner(this, owner, out _) || TabView.TryGetHiddenPageOwner(this, target, out _)) return false;
        layout = candidate;
        return true;
    }

    internal bool TryCapturePointerOwnerGeometry(Control target, BlockLayoutResult? candidate,
        out PointerOwnerGeometry geometry)
    {
        geometry = default;
        if (target.IsDisposed || !target.IsAttached || target.HasDetachingNodeInSubtree() ||
            target.OwnerThreadId != _ownerThreadId || !IsInRoot(target) || !HasPlacement(target)) return false;
        if (_usesBlockLayout)
        {
            BlockLayoutResult? layout = candidate ?? _completedBlockLayout;
            if (layout is null || !TryGetProjectedGeometry(layout, target, out LayoutBox box,
                    out LogicalBounds clip)) return false;
            if (!layout.TryGetDisplayBounds(target, out LayoutBox sourceBox)) return false;
            geometry = new(box.BorderBox, sourceBox.ContentBox, clip);
        }
        else
        {
            ControlPlacement? placement = _placements.Where(value => ReferenceEquals(value.Control, target))
                .Select(value => (ControlPlacement?)value).FirstOrDefault();
            if (placement is null) return false;
            geometry = new(placement.Value.Bounds, placement.Value.Bounds, placement.Value.Clip);
        }
        return true;
    }

    internal bool TryPreparePointerOwnerGeometry(Control target, BlockLayoutResult? candidate,
        out PointerOwnerGeometry geometry)
    {
        VerifyOwnerThread();
        geometry = default;
        if (_disposed || target.IsDisposed) return false;
        if (candidate is null) EnsureCurrent();
        if (!TryGetPointerOwnerContentGeometry(target, candidate, out geometry)) return false;
        target.PreparePointerGeometry(geometry.DrawingBounds, _prepareTextBox, _prepareEditor, () => !_disposed);
        return !_disposed && TryGetPointerOwnerContentGeometry(target, candidate, out geometry);
    }

    internal bool TryGetPointerOwnerContentGeometry(Control target, BlockLayoutResult? candidate,
        out PointerOwnerGeometry geometry)
    {
        geometry = default;
        if (_disposed || target.IsDisposed || !target.IsAttached || target.HasDetachingNodeInSubtree() ||
            target.OwnerThreadId != _ownerThreadId || !IsInRoot(target) || !HasPlacement(target)) return false;
        LogicalBounds bounds, drawingBounds, clip;
        if (_usesBlockLayout)
        {
            BlockLayoutResult? layout = candidate ?? _completedBlockLayout;
            if (layout is null || !TryGetProjectedGeometry(layout, target, out LayoutBox projectedBox,
                    out clip) || !layout.TryGetDisplayBounds(target, out LayoutBox sourceBox)) return false;
            bounds = projectedBox.BorderBox;
            drawingBounds = sourceBox.ContentBox;
        }
        else
        {
            int index = _manualPlacements.FindIndex(value => ReferenceEquals(value.Control, target));
            if (index < 0) return false;
            drawingBounds = GetContentBounds(target);
            bounds = _manualPlacements[index].Bounds;
            clip = _hasHostViewport ? _viewport : bounds;
        }
        if (_hasHostViewport) clip = IntersectBounds(clip, _viewport);
        geometry = new(bounds, drawingBounds, clip);
        return !_disposed && !target.IsDisposed;
    }

    internal bool IsTestingObservationOwnerEligible(UiElement owner)
    {
        VerifyOwnerThread();
        return !_disposed && !_updating && !_modelDirty && !_stateChanged && _inputOwner == InputOwner.None &&
            _activeControl is null && _activePhysicalPointerOwner is null && _activePhysicalPointerToken is null &&
            !owner.IsDisposed && owner.OwnerThreadId == _ownerThreadId &&
            !owner.HasDetachingNodeInSubtree() && owner.AttachmentVersion > 0 && IsInRoot(owner) &&
            _elements.Contains(owner, ReferenceEqualityComparer.Instance) && owner.IsEnabled &&
            !HasDisabledControlAncestor(owner) && !TabView.TryGetHiddenPageOwner(this, owner, out _);
    }

    internal bool IsTestingObservationOwnerReleased(UiElement owner)
    {
        VerifyOwnerThread();
        return !_disposed && _inputOwner == InputOwner.None && !ReferenceEquals(_activePhysicalPointerOwner, owner);
    }

    internal bool IsTestingCompletedTargetHit(Control target, LogicalBounds expectedBounds,
        LogicalBounds expectedClip, double x, double y)
    {
        VerifyOwnerThread();
        long revision = _modelRevision;
        return ReferenceEquals(HitTest(x, y), target) &&
            TryGetDisplayPlacement(target, out LogicalBounds hitBounds, out LogicalBounds hitClip,
                completedLayoutOnly: true, requireEnabled: false) && hitBounds == expectedBounds &&
            hitClip == expectedClip && !_disposed && _modelRevision == revision &&
            ReferenceEquals(HitTest(x, y), target);
    }

    internal bool IsPointerOperationTargetVisibleInCandidate(Control target) =>
        _candidateVisibleControls is null || _candidateVisibleControls.Contains(target);
    internal bool TryApplyInputScrollStep(UiElement owner, Control target, UiElement viewport, double deltaY,
        double expectedOffsetY,
        bool hasHostViewport, LogicalBounds hostViewport, bool usesBlockLayout, LogicalBounds layoutViewport,
        long inputRevision, long focusRevision, long interactionGeneration, DisableRevisionStamp? disableStamp,
        out double actualY)
    {
        actualY = 0;
        if (!CanProcessInputReveal || !IsCurrentReleasedInputAction(inputRevision, focusRevision, interactionGeneration, disableStamp) ||
            !IsCurrentInputControlRoute(owner, target, hasHostViewport, hostViewport, usesBlockLayout, layoutViewport) ||
            !IsInRoot(viewport) || _completedBlockLayout is not { } layout || !layout.TryGetScrollState(viewport, out _)) return false;

        long viewportAttachment = viewport.AttachmentVersion;
        double beforeX = viewport.ScrollOffsetXForLayout, beforeY = viewport.ScrollOffsetForLayout;
        actualY = expectedOffsetY - beforeY;
        if (actualY == 0) return true;

        long revisionBefore = _modelRevision, changeBefore = _blockChangeVersion;
        viewport.ScrollBy(0, deltaY);
        bool Current() => !_disposed && _inputOwner == InputOwner.None && _inputRevision == inputRevision &&
            _keyboardFocusRevision == focusRevision && _interactionGeneration == interactionGeneration &&
            disableStamp?.IsCurrent == true && viewport.AttachmentVersion == viewportAttachment && IsInRoot(viewport) &&
            IsCurrentReleasedInputAction(inputRevision, focusRevision, interactionGeneration, disableStamp) &&
            IsCurrentInputControlRoute(owner, target, hasHostViewport, hostViewport, usesBlockLayout, layoutViewport);
        if (!Current() || _modelRevision != unchecked(revisionBefore + 1) || _blockChangeVersion != unchecked(changeBefore + 1) ||
            viewport.ScrollOffsetXForLayout != beforeX || viewport.ScrollOffsetForLayout != expectedOffsetY) return false;
        for (int refresh = 0; refresh < 3 && (_modelDirty || _stateChanged); refresh++)
        {
            if (!Current()) return false;
            try { EnsureCurrent(); }
            catch (ObjectDisposedException) when (_disposed) { return false; }
        }
        return Current() && !_updating && !_modelDirty && !_stateChanged &&
            _modelRevision == unchecked(revisionBefore + 1) && _blockChangeVersion >= unchecked(changeBefore + 1) &&
            viewport.ScrollOffsetXForLayout == beforeX && viewport.ScrollOffsetForLayout == expectedOffsetY &&
            _completedBlockLayout is not null;
    }

    internal void BindNumericRepeat(Action<NumericRepeatPress, bool>? changed) => _numericRepeatChanged = changed;

    internal void NotifyNumericRepeatChanged(NumericRepeatPress press, bool schedule) =>
        _numericRepeatChanged?.Invoke(press, schedule);


    // The owner keeps the operation receipt; the root grants only its current
    // physical-input, focus and committed-placement facts.
    internal bool IsCurrentOwnedPointerPress(Button target, long identity, long attachment, long inputRevision,
        long focusRevision, bool keyboardFocused, Control focusTarget) =>
        !_disposed && _inputOwner == InputOwner.Mouse && ReferenceEquals(_activeControl, target) &&
        _activeInputPressIdentity == identity && _activeAttachmentVersion == attachment &&
        target.AttachmentVersion == attachment && _interactionGeneration == identity &&
        _activeInputPressRootStamp == new InputPressRootStamp(inputRevision, focusRevision) &&
        _inputRevision == inputRevision && _keyboardFocusRevision == focusRevision &&
        _keyboardFocused == keyboardFocused && keyboardFocused && ReferenceEquals(_focusedControl, focusTarget) &&
        IsCurrentKeyboardTarget(focusTarget, focusTarget.AttachmentVersion) &&
        _controls.Contains(target, ReferenceEqualityComparer.Instance) && IsInRoot(target) && IsEnabled(target) &&
        HasPlacement(target) && _pointerInside && IsPlacementHit(target, _pointerX, _pointerY);

    internal bool EnsureCurrentOwnedPointerPress(Button target, long identity, long attachment, long inputRevision,
        long focusRevision, bool keyboardFocused, Control focusTarget)
    {
        if (!IsOriginalOwnedPointerPress(target, identity, attachment)) return false;
        EnsureCurrent();
        return IsCurrentOwnedPointerPress(target, identity, attachment, inputRevision, focusRevision, keyboardFocused, focusTarget);
    }

    internal bool IsOwnedPointerPressHit(Button target, long identity, long attachment, double x, double y)
    {
        if (!IsOriginalOwnedPointerPress(target, identity, attachment)) return false;
        EnsureCurrent();
        return IsOriginalOwnedPointerPress(target, identity, attachment) && !target.IsDisposed &&
            _controls.Contains(target, ReferenceEqualityComparer.Instance) && IsInRoot(target) && IsEnabled(target) &&
            HasPlacement(target) && IsPlacementHit(target, x, y);
    }

    private bool IsOriginalOwnedPointerPress(Button target, long identity, long attachment) =>
        !_disposed && _inputOwner == InputOwner.Mouse && ReferenceEquals(_activeControl, target) &&
        _activeInputPressIdentity == identity && _activeAttachmentVersion == attachment &&
        target.AttachmentVersion == attachment && _interactionGeneration == identity;

    internal bool IsTreeInputCurrent(TreeView tree, Button focused) => !_disposed && _keyboardFocused && !tree.IsDisposed && !focused.IsDisposed &&
        IsInRoot(tree) && tree.IsEnabled && IsEnabled(focused) && _controls.Contains(focused, ReferenceEqualityComparer.Instance) &&
        HasPlacement(focused) && !TabView.TryGetHiddenPageOwner(this, tree, out _);

    internal void PointerWheel(double x, double y, double horizontal, double vertical, bool shift = false,
        bool control = false, bool alt = false, bool super = false, bool offerPublic = true,
        Func<bool>? nativeEligibility = null)
    {
        DispatchPointerWheel(x, y, horizontal, vertical, PointerWheelDeltaUnit.Detents,
            shift, control, alt, super, offerPublic, nativeEligibility);
    }

    internal void PointerWheelDistance(double x, double y, double horizontalDistance, double verticalDistance,
        bool shift = false, bool control = false, bool alt = false, bool super = false, bool offerPublic = true,
        Func<bool>? nativeEligibility = null)
    {
        DispatchPointerWheel(x, y, horizontalDistance, verticalDistance, PointerWheelDeltaUnit.LogicalPixels,
            shift, control, alt, super, offerPublic, nativeEligibility);
    }

    private void DispatchPointerWheel(double x, double y, double horizontal, double vertical,
        PointerWheelDeltaUnit unit, bool shift, bool control, bool alt, bool super, bool offerPublic,
        Func<bool>? nativeEligibility)
    {
        InvalidateTextWordClickCandidate();
        using var trace = UiBenchmarkTrace.Begin(_traceIdentity, "input.wheel");
        VerifyOwnerThread(); ThrowIfDisposed();
        if (!PreparePointerWheelCurrent(offerPublic)) return;
        CancelOwnedPointerOperationForCompetingInput();
        if (_disposed || SuppressFocusTraversalAndPointerWheel) return;
        if (!PreparePointerWheelCurrent(offerPublic) || _disposed || SuppressFocusTraversalAndPointerWheel) return;
        if (offerPublic && nativeEligibility?.Invoke() == false) return;

        UiElement? hit = GetPointerWheelHit(x, y, out Control? stockTarget);
        if (offerPublic && hit is { } originalHit && IsPointerWheelElementEnabled(originalHit) &&
            TryGetPointerWheelOwner(originalHit, out UiElement? publicOwner, out LogicalBounds ownerContentBounds))
        {
            long hitAttachment = originalHit.AttachmentVersion;
            long ownerAttachment = publicOwner.AttachmentVersion;
            if (!TryGetLocalPointer(publicOwner, x, y, ownerContentBounds,
                    out double localX, out double localY)) return;
            var args = new UiPointerWheelEventArgs(localX, localY,
                unit == PointerWheelDeltaUnit.Detents ? -horizontal : horizontal,
                unit == PointerWheelDeltaUnit.Detents ? -vertical : vertical,
                unit, shift, control, alt, super);
            if (publicOwner.RaisePointerWheel(args)) return;

            if (_disposed || nativeEligibility?.Invoke() == false) return;
            if (!PreparePointerWheelCurrent(offerPublic) || _disposed || nativeEligibility?.Invoke() == false ||
                !IsCurrentPointerWheelTarget(originalHit, hitAttachment, publicOwner, ownerAttachment,
                stockTarget, x, y)) return;
        }
        if (stockTarget is not null)
        {
            if (!TryGetSourcePointer(stockTarget, x, y, out double sourceX, out double sourceY)) return;
            if (unit == PointerWheelDeltaUnit.Detents
                    ? stockTarget.HandlePointerWheel(this, sourceX, sourceY, horizontal, vertical, shift)
                    : stockTarget.HandlePointerWheelDistance(this, sourceX, sourceY, horizontal, vertical, shift)) return;
        }
        double dx = unit == PointerWheelDeltaUnit.Detents ? -horizontal * ScrollBar.WheelStep : horizontal;
        double dy = unit == PointerWheelDeltaUnit.Detents ? -vertical * ScrollBar.WheelStep : vertical;
        if (shift && horizontal == 0) { dx = dy; dy = 0; }
        ScrollViewportWheel(hit, x, y, dx, dy);
    }

    private bool PreparePointerWheelCurrent(bool offerPublic)
    {
        if (!CanDeferPendingUpdateForWheel(offerPublic))
        {
            EnsureCurrent();
            return !_disposed && (!_usesBlockLayout || !NeedsHostedPointerRefresh());
        }

        BlockLayoutResult completed = _completedBlockLayout!;
        RootMembershipIndex membership = GetRootMembershipIndex()!;
        LogicalBounds viewport = _viewport;
        long rootAttachment = _root.AttachmentVersion;
        ProcessEnsureCurrentTail();
        if (!_disposed && (_stateChanged || NeedsHostedPointerRefresh())) EnsureCurrent();
        return !_disposed && !_updating && !_stateChanged && !NeedsHostedPointerRefresh() &&
            _hasViewport && _hasHostViewport && _viewport == viewport &&
            _root.AttachmentVersion == rootAttachment && ReferenceEquals(_completedBlockLayout, completed) &&
            ReferenceEquals(GetRootMembershipIndex(), membership);
    }

    private bool CanDeferPendingUpdateForWheel(bool offerPublic)
    {
        if (!offerPublic || _disposed || _updating || _stateChanged || _processingTreeContinuations ||
            _processingClassifiedChange || _semanticInvocation || _activeLayoutPreparationOwner is not null) return false;

        if (!_usesBlockLayout || !_hasViewport || !_hasHostViewport || NeedsHostedPointerRefresh()) return false;

        // A clean model uses EnsureCurrent directly; only pending paint or caret work can wait behind this layout.
        if (!_modelDirty || _completedBlockLayout is null || GetRootMembershipIndex() is null) return false;
        if ((_blockInvalidation & ~(UiChangeKind.Paint | UiChangeKind.Caret)) != UiChangeKind.None) return false;

        if (_pendingInputOwners.Length != 0 || _pendingStyleStateElements is { Count: > 0 }) return false;

        return _inputOwner == InputOwner.None && _activeControl is null &&
            _activePhysicalPointerOwner is null && _activePhysicalPointerToken is null &&
            _dragDrop?.HasInputOperation != true && _dragDrop?.IsDispatchingTerminal != true;
    }

    private UiElement? GetPointerWheelHit(double x, double y, out Control? stockTarget)
    {
        if (!_usesBlockLayout)
        {
            stockTarget = HitTest(x, y);
            return stockTarget;
        }

        stockTarget = null;
        if (_completedBlockLayout is not { } layout) return null;
        if (_hasHostViewport && !_viewport.Contains(x, y)) return null;
        UiElement? hit = FindHoverTarget(layout, x, y);
        for (UiElement? current = hit; current is not null; current = current.Parent as UiElement)
        {
            if (current is Control control && ContainsCurrentControl(control) && HasPlacement(control) &&
                TryGetProjectedGeometry(layout, control, out LayoutBox box, out LogicalBounds clip) &&
                box.BorderBox.Contains(x, y) && clip.Contains(x, y))
            {
                stockTarget = control;
                break;
            }
        }
        return hit;
    }

    private bool TryGetPointerWheelOwner(UiElement hit, out UiElement owner, out LogicalBounds contentBounds)
    {
        owner = hit is Control control
            ? ResolvePublicHitOwner(control, includeHit: true) ?? control
            : hit;
        contentBounds = default;
        if (owner.IsDisposed || owner.IsDetaching || !IsPointerWheelElementEnabled(owner) || !IsVisible(owner) ||
            owner.OwnerThreadId != _ownerThreadId || !IsInRoot(owner) || !ContainsCurrentElement(owner)) return false;
        if (owner is Control ownerControl)
        {
            if (!ContainsCurrentControl(ownerControl) || !HasPlacement(ownerControl)) return false;
            contentBounds = GetContentBounds(ownerControl);
            return true;
        }
        if (!_usesBlockLayout || _completedBlockLayout is not { } layout ||
            !layout.TryGetDisplayBounds(owner, out LayoutBox box)) return false;
        contentBounds = box.ContentBox;
        return true;
    }

    private bool IsCurrentPointerWheelTarget(UiElement hit, long hitAttachment, UiElement owner,
        long ownerAttachment, Control? stockTarget, double x, double y)
    {
        if (!IsPointerWheelGeometryCurrent() ||
            _hasHostViewport && !_viewport.Contains(x, y) || SuppressFocusTraversalAndPointerWheel ||
            hit.IsDisposed || hit.IsDetaching || owner.IsDisposed || owner.IsDetaching ||
            hit.AttachmentVersion != hitAttachment || owner.AttachmentVersion != ownerAttachment ||
            hit.OwnerThreadId != _ownerThreadId || owner.OwnerThreadId != _ownerThreadId ||
            !IsInRoot(hit) || !IsInRoot(owner) || !ContainsCurrentElement(hit) || !ContainsCurrentElement(owner) ||
            !IsPointerWheelElementEnabled(hit) || !IsPointerWheelElementEnabled(owner) ||
            !IsVisible(hit) || !IsVisible(owner)) return false;

        UiElement? currentHit = GetPointerWheelHit(x, y, out Control? currentStockTarget);
        if (currentHit is null || !ReferenceEquals(currentHit, hit) ||
            !ReferenceEquals(currentStockTarget, stockTarget)) return false;
        UiElement currentOwner = currentHit is Control control
            ? ResolvePublicHitOwner(control, includeHit: true) ?? control
            : currentHit;
        return ReferenceEquals(currentOwner, owner);
    }

    private bool IsPointerWheelGeometryCurrent() =>
        !_disposed && !_updating && !_stateChanged &&
        (_usesBlockLayout
            ? _hasViewport && _hasHostViewport && _completedBlockLayout is not null &&
                GetRootMembershipIndex() is not null && (_modelDirty || _blockInvalidation == UiChangeKind.None) &&
                !NeedsHostedPointerRefresh()
            : !_modelDirty);

    private bool IsPointerWheelElementEnabled(UiElement element) => element is Control control
        ? IsEnabled(control)
        : ControlEnabledState.IsEnabled(element);

    private void ScrollViewportWheel(UiElement? hit, double x, double y, double dx, double dy)
    {
        if (!double.IsFinite(dx) || !double.IsFinite(dy) || dx == 0 && dy == 0 || hit is null ||
            !_usesBlockLayout || _completedBlockLayout is not { } layout || GetRootMembershipIndex() is null) return;
        for (UiElement? current = hit; current is not null; current = current.Parent as UiElement)
        {
            if (current.IsDisposed || current.IsDetaching || current.OwnerThreadId != _ownerThreadId) continue;
            if (!ContainsCurrentElement(current) || !IsInRoot(current)) continue;
            if (!layout.TryGetScrollState(current, out var state)) continue;
            if (state.ModeX != OverflowMode.Auto && state.ModeY != OverflowMode.Auto) continue;
            if (!TryGetProjectedGeometry(layout, current, out LayoutBox box, out LogicalBounds clip)) continue;
            if (!clip.Contains(x, y) || !box.ContentBox.Contains(x, y)) continue;
            if (!current.IsScrollInputEnabled(this) || !current.CanScroll(dx, dy)) continue;

            current.ScrollBy(dx, dy);
            return;
        }
    }

    internal bool IsInputEnabled(Control control) => IsEnabled(control);
    internal void PrepareInputPointerGeometry(Control control, LogicalBounds bounds) =>
        control.PreparePointerGeometry(bounds, _prepareTextBox, _prepareEditor, () => !_disposed);
    internal void NotifyInputOwnerChanged() => _changed();

    internal void CancelInput(bool reconciliation = false, bool cancelDrag = true)
    {
        VerifyOwnerThread(); ThrowIfDisposed();
        if (!PrepareInputCancellation(reconciliation)) return;
        if (reconciliation)
        {
            FocusInputCancellationResult result = CancelInputForFocusReconciliation(
                () => CancelInputCore(reconciliation, cancelDrag));
            if (result != FocusInputCancellationResult.NotApplicable) return;
        }
        CancelInputCore(reconciliation, cancelDrag);
    }

    private bool PrepareInputCancellation(bool reconciliation = false)
    {
        ClearGridClickCandidate();
        InvalidateTextWordClickCandidate();
        UiElement? pointerOwner = _activePhysicalPointerOwner;
        object? pointerToken = _activePhysicalPointerToken;
        if (pointerOwner is not null && pointerToken is not null &&
            pointerOwner.OwnsPointerOperationLifecycleToken(pointerToken) &&
            pointerOwner.CancelPointerOperationDuringPreparation(pointerToken))
        {
            long pressSequence = _primaryPointerPressSequence;
            if (!pointerOwner.CancelOwnedPointerOperation(pointerToken, this, reconciliation) ||
                _disposed || _primaryPointerPressSequence != pressSequence ||
                _activePhysicalPointerOwner is not null || _activePhysicalPointerToken is not null)
                return false;
        }
        return !_disposed;
    }

    private void CancelOwnedPointerOperationForCompetingInput()
    {
        UiElement? owner = _activePhysicalPointerOwner;
        object? token = _activePhysicalPointerToken;
        if (owner is not null && token is not null && owner.OwnsPointerOperationLifecycleToken(token) &&
            owner.CancelPointerOperationForCompetingInput(token)) CancelInput();
    }

    private bool SuppressFocusTraversalAndPointerWheel =>
        _activePhysicalPointerOwner is { } owner && _activePhysicalPointerToken is { } token &&
        owner.SuppressFocusTraversalAndPointerWheel(token);

    internal void CancelHostedPointerInput() => CancelHostedPointerGesture();
    internal bool HasHostedPointerGesture => _hostedPointerTarget is not null;

    private void CancelInputCore(bool reconciliation, bool cancelDrag = true)
    {
        VerifyOwnerThread(); ThrowIfDisposed();
        UiElement? lifecycleOwnerAtCancelEntry = _activePhysicalPointerOwner;
        object? lifecycleTokenAtCancelEntry = _activePhysicalPointerToken;
        Button? buttonAtCancelEntry = _activeButton;
        long menuOperationSerialAtCancelEntry = _menuOperationSerial;
        bool menuCancellationCapturedAtEntry =
            buttonAtCancelEntry?.CaptureMenuBarCancellationContinuation(this, _menuBarRegistrationId) == true;
        if (_activePointerGestureCapture is { } pointerGestureAtCancelEntry)
        {
            pointerGestureAtCancelEntry.Owner.ClearPointerSelectionGesture(pointerGestureAtCancelEntry.Identity);
        }
        if (_hostedPointerTarget is not null)
        {
            CancelHostedPointerGesture();
            return;
        }
        if (_activeInputPressIdentity is long inputPressIdentity && _activeControl is { } inputPressTarget)
        {
            if (!CancelOwnedInputPress(inputPressTarget, inputPressIdentity, reconciliation)) return;
            if (_disposed) return;
            if (cancelDrag) _dragDrop?.Cancel(DragCompletionReason.CaptureLost);
            return;
        }
        if (_activePointerGestureCapture is { } pointerGestureCapture)
        {
            _activePointerGestureCapture = null;
            _inputRevision++;
            _activeControl = null;
            _activeAttachmentVersion = 0;
            SetInputOwner(InputOwner.None);
            SetActivePath(null);
            Exception? cancellationFailure = null;
            try { _releaseContentPointerCapture?.Invoke(); }
            catch (Exception error) { cancellationFailure = error; }
            if (!pointerGestureCapture.Owner.IsDisposed)
            {
                try { pointerGestureCapture.Owner.CancelPointerGesture(pointerGestureCapture.Identity); }
                catch (Exception error)
                {
                    cancellationFailure = cancellationFailure is null
                        ? error : new AggregateException(cancellationFailure, error);
                }
            }
            if (cancellationFailure is not null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(cancellationFailure).Throw();
            if (cancelDrag) _dragDrop?.Cancel(DragCompletionReason.CaptureLost);
            return;
        }
        if (_activePhysicalPointerOwner is { } ownedPointerOwner &&
            _activePhysicalPointerToken is { } ownedPointerToken &&
            ownedPointerOwner.OwnsPointerOperationToken(ownedPointerToken))
        {
            long originalDragSession = _dragDrop?.SessionId ?? 0;
            bool hadOriginalDragSession = _dragDrop?.HasInputOperation == true && originalDragSession != 0;
            ownedPointerOwner.CancelOwnedPointerOperation(ownedPointerToken, this, reconciliation);
            if (cancelDrag && hadOriginalDragSession && _dragDrop?.HasInputOperation == true &&
                _dragDrop.SessionId == originalDragSession)
                _dragDrop.Cancel(DragCompletionReason.CaptureLost);
            return;
        }
        if (cancelDrag) _dragDrop?.Cancel(DragCompletionReason.CaptureLost);
        if (lifecycleOwnerAtCancelEntry is { } lifecycleOwner &&
            lifecycleTokenAtCancelEntry is { } lifecycleToken &&
            lifecycleOwner.OwnsPointerOperationLifecycleToken(lifecycleToken))
        {
            if (!ReferenceEquals(_activePhysicalPointerOwner, lifecycleOwner) ||
                !ReferenceEquals(_activePhysicalPointerToken, lifecycleToken)) return;
            lifecycleOwner.CancelOwnedPointerOperation(lifecycleToken, this, reconciliation);
            return;
        }
        Button? button = buttonAtCancelEntry;
        Button.MenuBarCancellationResult menuCancellation = button?.RetireMenuBarCancellationContinuation(this,
            menuOperationSerialAtCancelEntry) ?? Button.MenuBarCancellationResult.NotRegisteredMenuPress;
        if (menuCancellationCapturedAtEntry && menuCancellation == Button.MenuBarCancellationResult.NotRegisteredMenuPress) return;
        if (menuCancellation == Button.MenuBarCancellationResult.Superseded) return;
        bool cancelRegisteredMenuHeader = menuCancellation == Button.MenuBarCancellationResult.Retired;
        _inputRevision++;
        _activeButton = null;
        _activeControl = null;
        SetInputOwner(InputOwner.None);
        if (cancelRegisteredMenuHeader)
        {
            MenuInputState cancelledState = CaptureMenuInputState();
            if (!SetActivePathGuarded(null, () => IsMenuInputStateCurrent(cancelledState))) return;
            if (button is not null && IsInRoot(button)) button.Cancel();
            return;
        }
        bool wasActiveStateMutation = _stateMutation;
        try
        {
            SetActivePath(null);
        }
        finally
        {
            _stateMutation = wasActiveStateMutation;
        }
        if (button is not null && IsInRoot(button))
        {
            if (reconciliation)
            {
                bool wasStateMutation = _stateMutation;
                _stateMutation = true;
                try { button.Cancel(); }
                finally { _stateMutation = wasStateMutation; }
            }
            else button.Cancel();
        }
    }

    private bool IsSameOwnedInputPress(long? identity, UiElement? target, InputPressRootStamp rootStamp) =>
        _activeInputPressIdentity == identity && ReferenceEquals(_activeControl, target) && _activeInputPressRootStamp == rootStamp;

    private bool CanContinueOwnedInputPress(UiElement target, long identity)
    {
        long attachment = _activeAttachmentVersion;
        return _activeInputPressIdentity == identity && ReferenceEquals(_activeControl, target) &&
            _inputOwner is InputOwner.Mouse or InputOwner.Space && _interactionGeneration == identity &&
            target.AttachmentVersion == attachment && _activeDisableRevisionStamp is { IsCurrent: true } &&
            (_inputOwner == InputOwner.Mouse
                ? IsCurrentOrdinaryPressTarget(target, attachment, _activeDisableRevisionStamp)
                : target is Control keyboardTarget && IsCurrentKeyboardTarget(keyboardTarget, attachment)) &&
            target.CanContinueInputPress(identity, _activeInputPressRootStamp, new(_inputRevision, _keyboardFocusRevision));
    }

    private bool TryBeginOwnedInputPress(UiElement candidate, InputOwner owner, long focusRevision,
        long inputRevision, DisableRevisionStamp? disableStamp, object? admission = null,
        OwnedButtonPressStart? buttonPressStart = null, Control? preservedFocus = null)
    {
        bool fixedSpaceTarget = owner == InputOwner.Space && _ownsRoot;
        if (candidate.ResolvePressTarget() is not { } target || !ReferenceEquals(target, candidate) ||
            _inputOwner != owner || owner is not (InputOwner.Mouse or InputOwner.Space) ||
            owner == InputOwner.Space && target is not Control ||
            !target.IsInputPressAdmissionCurrent(admission, this, afterFocus: true)) return false;
        Control? focusTarget = target.ResolveInputFocusTarget() as Control;
        if (target is Control)
        {
            if (focusTarget is null) return false;

            Control? actualFocus = fixedSpaceTarget ? _spaceTarget : _focusedControl;
            Control? expectedFocus = preservedFocus ?? focusTarget;
            if (!ReferenceEquals(actualFocus, expectedFocus)) return false;
        }
        long identity = _interactionGeneration;
        InputPressRootStamp rootStamp = new(inputRevision, focusRevision);
        _activeControl = target;
        _activeAttachmentVersion = target.AttachmentVersion;
        _activeInputPressIdentity = identity;
        _activeInputPressRootStamp = rootStamp;
        target.BeginOwnedInputPress(this, identity, owner, rootStamp, admission, buttonPressStart);
        bool PressCurrent() => !_disposed && _activeInputPressIdentity == identity &&
            ReferenceEquals(_activeControl, target) && _inputOwner == owner && _interactionGeneration == identity &&
            _activeAttachmentVersion == target.AttachmentVersion && _keyboardFocusRevision == focusRevision &&
            _inputRevision == inputRevision && disableStamp is { IsCurrent: true } &&
            target.CanContinueInputPress(identity, rootStamp, new(_inputRevision, _keyboardFocusRevision)) &&
            target.IsInputPressAdmissionCurrent(admission, this, afterFocus: true) &&
            (owner == InputOwner.Mouse
                ? IsCurrentOrdinaryPressTarget(target, target.AttachmentVersion, disableStamp)
                : target is Control currentKeyboardTarget && IsCurrentKeyboardTarget(currentKeyboardTarget, target.AttachmentVersion) &&
                    (_ownsRoot ? ReferenceEquals(_spaceTarget, focusTarget) : ReferenceEquals(_focusedControl, focusTarget)));
        if (!SetActivePathGuarded(target, PressCurrent) || !PressCurrent())
        {
            if (_activeInputPressIdentity == identity) CancelInput(reconciliation: true);
            return true;
        }
        target.UpdateOwnedInputPress(this, identity, true);
        if (!PressCurrent() && _activeInputPressIdentity == identity) CancelInput(reconciliation: true);
        return true;
    }

    private bool CancelOwnedInputPress(UiElement target, long identity, bool reconciliation)
    {
        if (_activeInputPressIdentity != identity || !ReferenceEquals(_activeControl, target)) return false;
        if (target.TryCancelOwnedInputPress(this, identity, reconciliation)) return true;
        // An owner callback may have retired this press and installed a successor.
        if (_activeInputPressIdentity != identity || !ReferenceEquals(_activeControl, target)) return false;
        long attachment = _activeAttachmentVersion;
        long inputRevision = _inputRevision;
        long focusRevision = _keyboardFocusRevision;
        long interaction = _interactionGeneration;
        InputOwner owner = _inputOwner;
        bool ownedPhysicalButton = ReferenceEquals(_activeButton, target) &&
            _activePhysicalPointerOwner is not null && _activePhysicalPointerToken is not null;
        // A disposed control has already retired its own press state during DisposeCore.
        // Only live controls may receive the coordinator's ordinary cancellation callbacks.
        if (!target.IsDisposed)
        {
            target.EndInputPressForCancellation(identity);
        }
        if (_activeInputPressIdentity != identity || !ReferenceEquals(_activeControl, target)) return false;
        _activeInputPressIdentity = null;
        _activeInputPressRootStamp = default;
        _inputRevision = unchecked(inputRevision + 1);
        _activeControl = null;
        _activeAttachmentVersion = 0;
        if (ownedPhysicalButton)
        {
            _activeButton = null;
            _activePhysicalPointerOwner = null;
            _activePhysicalPointerToken = null;
        }
        else if (ReferenceEquals(_activeButton, target)) _activeButton = null;
        SetInputOwner(InputOwner.None);
        bool pressConsumed = target.TryConsumeInputPress(identity);
        long retiredInteraction = _interactionGeneration;
        long retiredInput = _inputRevision;
        bool RetiredPathCurrent() => !_disposed && _activeInputPressIdentity is null && _inputOwner == InputOwner.None &&
            _activeControl is null && _interactionGeneration == retiredInteraction && _inputRevision == retiredInput &&
            _keyboardFocusRevision == focusRevision && !target.IsDisposed && target.AttachmentVersion == attachment &&
            retiredInteraction == unchecked(interaction + 1);
        bool pathCurrent = SetActivePathGuarded(null, RetiredPathCurrent);
        if (!target.IsDisposed && target.AttachmentVersion == attachment && IsInRoot(target) &&
            pressConsumed && target.IsCurrentInputPressCompletion(identity))
        {
            if (reconciliation)
            {
                bool previousStateMutation = _stateMutation;
                _stateMutation = true;
                try { target.ClearInputPressAppearance(this); }
                finally { _stateMutation = previousStateMutation; }
            }
            else target.ClearInputPressAppearance(this);
        }
        return pathCurrent && !_disposed && _activeInputPressIdentity is null && _inputOwner == InputOwner.None &&
            _activeControl is null && _activeButton is null && _interactionGeneration == retiredInteraction &&
            _inputRevision == retiredInput && _keyboardFocusRevision == focusRevision && !target.IsDisposed &&
            target.AttachmentVersion == attachment;
    }

    private void CompleteInputPressFallback(UiElement target, long identity, double? x, double? y)
    {
        if (_activeInputPressIdentity != identity || !ReferenceEquals(_activeControl, target)) return;

        InputOwner owner = _inputOwner;
        long attachment = _activeAttachmentVersion;
        long focusRevision = _keyboardFocusRevision;
        InputPressRootStamp expectedRootStamp = _activeInputPressRootStamp;
        DisableRevisionStamp? disableStamp = _activeDisableRevisionStamp;
        try { EnsureCurrent(); }
        catch (ObjectDisposedException) when (_disposed) { return; }
        if (_disposed || _activeInputPressIdentity != identity || !ReferenceEquals(_activeControl, target)) return;
        long inputRevision = _inputRevision;
        bool rootStampCurrent = expectedRootStamp == _activeInputPressRootStamp && CanContinueOwnedInputPress(target, identity);
        if (!rootStampCurrent || _keyboardFocusRevision != focusRevision || target.AttachmentVersion != attachment ||
            disableStamp is not { IsCurrent: true })
        {
            CancelInput(reconciliation: true);
            return;
        }
        InputPressRootStamp completionRootStamp = expectedRootStamp;
        if (owner == InputOwner.Mouse && x is double hoverX && y is double hoverY)
        {
            _inputRevision = unchecked(inputRevision + 1);
            completionRootStamp = expectedRootStamp with { InputRevision = _inputRevision };
            _activeInputPressRootStamp = completionRootStamp;
            long releaseHoverInputRevision = _inputRevision;
            long releaseHoverFocusRevision = _keyboardFocusRevision;
            SetPointer(hoverX, hoverY);
            bool ReleaseHoverCurrent() => !_disposed && _activeInputPressIdentity == identity &&
                ReferenceEquals(_activeControl, target) && _inputOwner == InputOwner.Mouse &&
                _activeAttachmentVersion == attachment && _interactionGeneration == identity &&
                _inputRevision == releaseHoverInputRevision && _keyboardFocusRevision == releaseHoverFocusRevision &&
                _activeInputPressRootStamp == completionRootStamp && CanContinueOwnedInputPress(target, identity);
            if (!SetHoverAtGuarded(hoverX, hoverY, ReleaseHoverCurrent) || !ReleaseHoverCurrent())
            {
                if (IsSameOwnedInputPress(identity, target, completionRootStamp) && _inputOwner == InputOwner.Mouse &&
                    _interactionGeneration == identity && _activeAttachmentVersion == attachment)
                    CancelInput(reconciliation: true);
                return;
            }
        }
        if (_activeInputPressIdentity != identity || !ReferenceEquals(_activeControl, target)) return;
        if (_activeInputPressRootStamp != completionRootStamp || !CanContinueOwnedInputPress(target, identity))
        {
            CancelInput(reconciliation: true);
            return;
        }
        inputRevision = _inputRevision;
        focusRevision = _keyboardFocusRevision;
        bool releaseHit = owner == InputOwner.Mouse && x is double releaseX && y is double releaseY &&
            IsCurrentOrdinaryPressHit(target, attachment, disableStamp, releaseX, releaseY);
        bool spaceEligible = owner == InputOwner.Space && target is Control spaceTargetAtEligibility &&
            disableStamp?.IsCurrent == true && IsCurrentKeyboardTarget(spaceTargetAtEligibility, attachment) &&
            (_ownsRoot ? ReferenceEquals(_spaceTarget, spaceTargetAtEligibility) : _keyboardFocused && ReferenceEquals(_focusedControl, spaceTargetAtEligibility));
        bool OriginalInputStillCurrent() => !_disposed && _activeInputPressIdentity == identity &&
            ReferenceEquals(_activeControl, target) && _inputOwner == owner && _interactionGeneration == identity &&
            _activeAttachmentVersion == attachment && _activeInputPressRootStamp == completionRootStamp &&
            _inputRevision == completionRootStamp.InputRevision && _keyboardFocusRevision == focusRevision &&
            disableStamp is { IsCurrent: true } && CanContinueOwnedInputPress(target, identity);
        if (!OriginalInputStillCurrent()) return;

        target.EndInputPress(identity);
        if (!IsSameOwnedInputPress(identity, target, completionRootStamp) || !target.TryConsumeInputPress(identity)) return;
        _activeInputPressIdentity = null;
        _activeInputPressRootStamp = default;
        _activeControl = null;
        _activeAttachmentVersion = 0;
        if (owner != InputOwner.Mouse) _inputRevision = unchecked(inputRevision + 1);
        SetInputOwner(InputOwner.None);
        InputPressRootStamp retiredRootStamp = completionRootStamp with { InputRevision = _inputRevision };
        long retiredInput = _inputRevision;
        long retiredInteraction = _interactionGeneration;
        bool RetiredPathCurrent() => !_disposed && _activeInputPressIdentity is null && _inputOwner == InputOwner.None &&
            _activeControl is null && _inputRevision == retiredInput && _interactionGeneration == retiredInteraction &&
            _keyboardFocusRevision == focusRevision && !target.IsDisposed && target.AttachmentVersion == attachment;
        if (!_disposed)
        {
            try { EnsureCurrent(); }
            catch (ObjectDisposedException) when (_disposed) { }
        }
        bool pathCurrent = SetActivePathGuarded(null, RetiredPathCurrent);
        if (target.IsDisposed ||
            target.AttachmentVersion != attachment || !IsInRoot(target) || !target.IsCurrentInputPressCompletion(identity)) return;
        target.ClearInputPressAppearance(this);
        if (target.IsDisposed || target.AttachmentVersion != attachment || !RetiredPathCurrent() ||
            !target.IsCurrentInputPressCompletion(identity)) return;
        if (owner == InputOwner.Mouse && target is Button)
        {
            // A button Click can move focus while Win32 still holds capture for this release.
            if (!ReleaseRetiredContentPointerCapture(CaptureMenuInputState())) return;
        }
        bool ActivationCurrent() => pathCurrent && RetiredPathCurrent() && disableStamp is { IsCurrent: true } &&
            (owner == InputOwner.Mouse ? IsCurrentOrdinaryPressTarget(target, attachment, disableStamp) :
                target is Control activationTargetCurrent && IsCurrentKeyboardTarget(activationTargetCurrent, attachment)) &&
            target.CanContinueInputPress(identity, retiredRootStamp, new(_inputRevision, _keyboardFocusRevision)) &&
            (owner == InputOwner.Mouse
                ? releaseHit && x is double currentX && y is double currentY &&
                    IsCurrentOrdinaryPressHit(target, attachment, disableStamp, currentX, currentY) &&
                    target.CanActivateInputPress(identity, target is Control activationTargetAtHit &&
                        _keyboardFocused && ReferenceEquals(_focusedControl, activationTargetAtHit))
                : spaceEligible && owner == InputOwner.Space && target is Control spaceTargetAtCheck &&
                    IsCurrentKeyboardTarget(spaceTargetAtCheck, attachment) &&
                    (_ownsRoot ? ReferenceEquals(_spaceTarget, spaceTargetAtCheck) : _keyboardFocused && ReferenceEquals(_focusedControl, spaceTargetAtCheck))) &&
            target.IsCollectionActivationAllowed;
        CustomControlPointerPosition? pointerPosition = owner == InputOwner.Mouse &&
            target is Control pointerTarget && x is double pointerX && y is double pointerY
                ? TryGetCustomPointerPosition(pointerTarget, pointerX, pointerY, out CustomControlPointerPosition position)
                    ? position : null
                : null;
        bool activateForDispatch = pathCurrent && ActivationCurrent() &&
            (owner != InputOwner.Mouse || target is not Control || pointerPosition is not null);
        bool previousPointerClick = _completingPointerClick;
        _completingPointerClick = owner == InputOwner.Mouse && activateForDispatch;
        try
        {
            if (activateForDispatch) target.ActivateInputPress(identity, pointerPosition);
        }
        finally { _completingPointerClick = previousPointerClick; }
    }

    private bool TryGetCustomPointerPosition(Control target, double x, double y,
        out CustomControlPointerPosition position)
    {
        LogicalBounds bounds = GetContentBounds(target);
        if (!TryGetLocalPointer(target, x, y, bounds, out double localX, out double localY))
        {
            position = default;
            return false;
        }

        position = new CustomControlPointerPosition(localX, localY, bounds.Width, bounds.Height);
        return true;
    }
    internal void CancelInputAndClearHover()
    {
        VerifyOwnerThread(); ThrowIfDisposed();
        _pointerInside = false;
        CancelInput();
        if (!_disposed) ClearHover();
    }

    internal MenuInputCompletion TrySuspendMenuInput(MenuInputState expected, MenuSuspension receipt, bool preserveNumericDraft,
        Button? registeredHeader = null, long registrationId = 0)
    {
        VerifyOwnerThread(); ThrowIfDisposed();
        bool RegistrationCurrent() => registeredHeader is null ||
            registrationId == _menuBarRegistrationId && IsMenuBarHeaderControl(registeredHeader);
        if (!ReferenceEquals(receipt.Coordinator, this) || receipt.OperationSerial != expected.OperationSerial ||
            !RegistrationCurrent() || !IsMenuInputStateCurrent(expected)) return MenuInputCompletion.Superseded;
        if (_inputOwner != InputOwner.None || _activeControl is not null || _activeButton is not null ||
            _queuedPopupOpenRequest is not null) return MenuInputCompletion.Unavailable;

        _pointerInside = false;
        _inputRevision++;
        MenuInputState owned = expected with { InputRevision = unchecked(expected.InputRevision + 1) };
        receipt.LastOwnedState = owned;
        bool Current() => IsMenuInputStateCurrent(owned) && RegistrationCurrent();
        if (!Current()) return MenuInputCompletion.Superseded;
        foreach (UiElement element in _elements.ToArray())
        {
            if (!SetElementStateGuarded(element, Current, hovered: false)) return MenuInputCompletion.Superseded;
        }
        if (!Current()) return MenuInputCompletion.Superseded;
        if (!_keyboardFocused) return MenuInputCompletion.Completed;

        _keyboardFocusRevision++;
        _inputRevision++;
        _keyboardFocused = false;
        owned = owned with
        {
            KeyboardFocused = false,
            FocusRevision = unchecked(owned.FocusRevision + 1),
            InputRevision = unchecked(owned.InputRevision + 1)
        };
        receipt.LastOwnedState = owned;
        receipt.WasSuspended = true;
        if (_focusedControl is not null)
        {
            _focusedControl.NotifyFocusChanged();
            if (!IsMenuInputStateCurrent(owned) || !RegistrationCurrent()) return MenuInputCompletion.Superseded;
        }
        if (_focusedControl is { HasPrivateInputFocusDeparture: true } focusedEditor)
        {
            focusedEditor.NotifyOwnedInputFocusLeaving(preserveNumericDraft
                ? NumericFocusDisposition.Preserve
                : NumericFocusDisposition.Commit, nextFocusTarget: null);
            if (!IsMenuInputStateCurrent(owned) || !RegistrationCurrent()) return MenuInputCompletion.Superseded;
        }
        if (!Current()) return MenuInputCompletion.Superseded;
        foreach (UiElement element in _elements.ToArray())
        {
            if (!SetElementStateGuarded(element, Current,
                focused: ReferenceEquals(element, _focusedControl) ? false : null)) return MenuInputCompletion.Superseded;
        }
        if (!Current()) return MenuInputCompletion.Superseded;
        _changed();
        return Current() ? MenuInputCompletion.Completed : MenuInputCompletion.Superseded;
    }

    internal MenuInputCompletion TryResumeMenuInput(MenuSuspension receipt, bool nativeKeyboardFocused,
        Control? returnTarget, long returnAttachment, out MenuInputState completed)
    {
        VerifyOwnerThread();
        completed = default;
        if (!ReferenceEquals(receipt.Coordinator, this) || receipt.OperationSerial != _menuOperationSerial ||
            !IsMenuInputStateCurrent(receipt.LastOwnedState)) return MenuInputCompletion.Superseded;
        MenuInputState owned = receipt.LastOwnedState;
        if (receipt.WasSuspended && !nativeKeyboardFocused)
        {
            completed = owned;
            return MenuInputCompletion.CompletedWithoutTarget;
        }
        if (receipt.WasSuspended)
        {
            if (!_keyboardFocused)
            {
                _keyboardFocusRevision++;
                _inputRevision++;
                _keyboardFocused = true;
                owned = owned with
                {
                    KeyboardFocused = true,
                    FocusRevision = unchecked(owned.FocusRevision + 1),
                    InputRevision = unchecked(owned.InputRevision + 1)
                };
                receipt.LastOwnedState = owned;
            }
            if (_focusedControl is not null)
            {
                _focusedControl.NotifyFocusChanged();
                if (!IsMenuInputStateCurrent(owned)) return MenuInputCompletion.Superseded;
            }
            bool Current() => IsMenuInputStateCurrent(owned);
            if (!Current()) return MenuInputCompletion.Superseded;
            foreach (UiElement element in _elements.ToArray())
            {
                if (!SetElementStateGuarded(element, Current,
                    focused: ReferenceEquals(element, _focusedControl))) return MenuInputCompletion.Superseded;
            }
            if (!Current()) return MenuInputCompletion.Superseded;
            _changed();
            if (!IsMenuInputStateCurrent(owned)) return MenuInputCompletion.Superseded;
        }

        if (returnTarget is null || returnTarget.IsDisposed || returnTarget.AttachmentVersion != returnAttachment ||
            !IsInRoot(returnTarget) || !_controls.Contains(returnTarget, ReferenceEqualityComparer.Instance) ||
            !IsEnabled(returnTarget) || !HasPlacement(returnTarget) || TabView.TryGetHiddenPageOwner(this, returnTarget, out _))
        {
            completed = owned;
            return IsMenuInputStateCurrent(owned) ? MenuInputCompletion.CompletedWithoutTarget : MenuInputCompletion.Superseded;
        }
        if (!SetFocusedControl(returnTarget, NumericFocusDisposition.Commit, receipt.OperationSerial))
            return MenuInputCompletion.Superseded;
        completed = CaptureMenuInputState();
        return IsMenuInputStateCurrent(completed) ? MenuInputCompletion.Completed : MenuInputCompletion.Superseded;
    }

    internal MenuInputCompletion ResumeMenuSuspensionForOwnedRetirement(MenuSuspension receipt, bool nativeKeyboardFocused,
        out MenuInputState completed)
    {
        VerifyOwnerThread();
        completed = default;
        if (_disposed || !receipt.WasSuspended || !ReferenceEquals(receipt.Coordinator, this) ||
            receipt.OperationSerial != _menuOperationSerial || !IsMenuInputStateCurrent(receipt.LastOwnedState))
            return MenuInputCompletion.Superseded;
        MenuInputState owned = receipt.LastOwnedState;
        if (!nativeKeyboardFocused)
        {
            completed = owned;
            return MenuInputCompletion.CompletedWithoutTarget;
        }
        if (!_keyboardFocused)
        {
            _keyboardFocusRevision++;
            _inputRevision++;
            _keyboardFocused = true;
            owned = owned with
            {
                KeyboardFocused = true,
                FocusRevision = _keyboardFocusRevision,
                InputRevision = _inputRevision
            };
            receipt.LastOwnedState = owned;
        }
        _changed();
        completed = owned;
        return IsMenuInputStateCurrent(owned) ? MenuInputCompletion.Completed : MenuInputCompletion.Superseded;
    }

    public void Dispose()
    {
        VerifyOwnerThread();
        if (_disposed) return;
        List<Exception>? errors = null;
        try { CancelQueuedPopupRequest(); } catch (Exception error) { (errors ??= []).Add(error); }
        try { CancelTransitions(); } catch (Exception error) { (errors ??= []).Add(error); }
        try { CancelInput(); } catch (Exception error) { (errors ??= []).Add(error); }
        try { ClearHover(); } catch (Exception error) { (errors ??= []).Add(error); }
        try { HandlePrivateEditorFocusDeparture(NumericFocusDisposition.Cancel); } catch (Exception error) { (errors ??= []).Add(error); }
        try { SetFocusedControl(null, NumericFocusDisposition.Cancel); } catch (Exception error) { (errors ??= []).Add(error); }
        _keyboardFocused = false;
        _disposed = true;
        ClearPendingLocalGeometryBatch();
        _plainTextCache?.Clear();
        foreach (UiElement element in _elements)
            try
            {
                ClearPendingFocusRepairForOwner(element);
                element.UnbindInputCoordinator(this, element.AttachmentVersion);
            }
            catch (Exception error) { (errors ??= []).Add(error); }
        if (_usesBlockLayout)
            try { _root.UnbindSharedLayout(_freshBlockUpdate, _styleResolver); } catch (Exception error) { (errors ??= []).Add(error); }
        try { _root.Detach(); } catch (Exception error) { (errors ??= []).Add(error); }
        if (!_root.OwnerThreadId.HasValue)
            try { _changed(); } catch (Exception error) { (errors ??= []).Add(error); }
        if (_ownsRoot)
        {
            foreach (UiNode child in _root.Children.ToArray())
                try { if (ReferenceEquals(child.Parent, _root)) _root.RemoveChild(child); }
                catch (Exception error) { (errors ??= []).Add(error); }
        }
        if (errors is { Count: 1 }) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errors[0]).Throw();
        if (errors is { Count: > 1 }) throw new AggregateException("One or more errors occurred while disposing the control coordinator.", errors);
    }

    private long _modelRevision;
    private long _inputTreeChangeRevision;
    private void OnRootChangedFromOrigin(UiNode origin, UiChangeKind kind)
    {
        LocalStyleMutation? backgroundAssignment = origin is UiElement backgroundElement
            ? backgroundElement.TakeNotifyingBackgroundColorAssignment() : null;
        _root.ProtectDeferredPresentationSampleBeforeChange();
        if (kind == UiChangeKind.Style && backgroundAssignment is { } mutation &&
            origin is UiElement changedElement && TryApplyLocalBackgroundColorAssignment(changedElement, mutation))
            kind = UiChangeKind.Paint;

        if (kind == UiChangeKind.LabelContent && IsSettledHiddenPlainLabelTextReplacement(origin))
            kind = UiChangeKind.Paint;

        bool interactionClassChange = kind == (UiChangeKind.State | UiChangeKind.Style);
        if (_pendingStyleStateElements is { } pendingStateElements && _stateMutation &&
            kind == UiChangeKind.State && origin is UiElement stateElement)
            pendingStateElements.Add(stateElement);
        else if (kind != UiChangeKind.Paint)
            _pendingStyleStateElements = null;
        if (interactionClassChange) kind = UiChangeKind.State;
        if ((kind & (UiChangeKind.Structure | UiChangeKind.Unknown)) != 0) _rootMembershipIndex = null;
        bool rootAllowsPendingReuse = _activeLayoutPreparationOwner is null &&
            origin is ScrollViewport && kind == UiChangeKind.Layout &&
            CanEstablishPendingLayoutStyleReuse();
        ObserveLayoutPreparationChanges(origin, kind, _processingClassifiedChange, rootAllowsPendingReuse);
        UiElement.LocalGeometryStyleNotification? localGeometry = origin is UiElement localElement
            ? localElement.TakeLocalGeometryStyleNotification() : null;
        bool localGeometryShape = TryGetLocalGeometryNotificationShape(origin, kind, localGeometry, out bool isPair);
        if (_pendingLocalGeometryBatches is not null)
        {
            _pendingLocalGeometryStyleReasons |= kind;
            if (!_processingClassifiedChange && !_updating &&
                localGeometryShape && TryAddLocalGeometryNotification(origin, localGeometry, isPair))
            {
                _pendingLocalGeometryNotificationCount++;
            }
            else _pendingLocalGeometryStyleValid = false;
        }
        else if (!_processingClassifiedChange && !_updating && !_modelDirty && !_stateChanged &&
            _blockInvalidation == UiChangeKind.None &&
            localGeometryShape)
        {
            _pendingLocalGeometryBatches = [];
            _pendingLocalGeometryStyleValid = true;
            _pendingLocalGeometryStyleReasons = kind;
            _pendingLocalGeometryNotificationCount = 1;
            _pendingLocalGeometryChangeVersion = _blockChangeVersion;
            _pendingLocalGeometryModelRevision = _modelRevision;
            _pendingLocalGeometryRootAttachment = _root.AttachmentVersion;
            if (!TryAddLocalGeometryNotification(origin, localGeometry, isPair)) _pendingLocalGeometryStyleValid = false;
        }

        if (kind == UiChangeKind.Caret)
        {
            if (origin is TextBox textBox && ReferenceEquals(_focusedControl, textBox) && _keyboardFocused &&
                _inputOwner == InputOwner.None && !_presentationTransitions.HasActiveTransitions && !_stateChanged && !textBox.IsDisposed && textBox.IsAttached &&
                textBox.Anchor == textBox.Caret && textBox.CaretDamageOldCaret is int oldCaret && oldCaret != textBox.Caret)
                _caretDamageCandidate = new(this, textBox, textBox.AttachmentVersion, oldCaret, textBox.Caret,
                    unchecked(_visualSerial + 1));
            else _caretDamageCandidate = null;
            _pendingLocalLabelChanges = null;
        }
        else
        {
            _caretDamageCandidate = null;
            if (kind == UiChangeKind.LabelContent)
            {
                bool cleanStart = _blockInvalidation == UiChangeKind.None && !_modelDirty && !_stateChanged;
                bool pendingPaintStart = _blockInvalidation == UiChangeKind.Paint && _modelDirty && !_stateChanged;
                bool pendingLocalContent = HasCurrentPendingLocalLabelChanges() &&
                    IsLocalLabelContentInvalidation(_blockInvalidation);
                if (origin is UiText text && text.Parent is Label label &&
                    (cleanStart || pendingPaintStart || pendingLocalContent) &&
                    IsLocalLabelChangeTrackable(label, text))
                {
                    _pendingLocalLabelChanges ??= new(ReferenceEqualityComparer.Instance);
                    var change = new PendingLocalLabelChange(label, text, label.AttachmentVersion,
                        text.AttachmentVersion, _root.AttachmentVersion);
                    _pendingLocalLabelChanges[label] = change;
                    _pendingLocalLabelChangeVersion = unchecked(_blockChangeVersion + 1);
                }
                else
                {
                    _pendingLocalLabelChanges = null;
                }
            }
            else if (kind == UiChangeKind.Paint && !_updating &&
                HasCurrentPendingLocalLabelChanges())
            {
                _pendingLocalLabelChangeVersion = unchecked(_blockChangeVersion + 1);
            }
            else
            {
                _pendingLocalLabelChanges = null;
            }
        }

        bool previous = _processingClassifiedChange;
        _processingClassifiedChange = true;
        try
        {
            _dragDrop?.ObserveTreeChanged();
            CancelQueuedPopupRequest();
            _modelDirty = true;
            _blockInvalidation |= kind;
            _blockChangeVersion++;
            if ((kind & (UiChangeKind.Style | UiChangeKind.Layout | UiChangeKind.Viewport | UiChangeKind.Unknown)) != 0 ||
                (kind & UiChangeKind.State) != 0 && !_stateMutation)
                _inputTreeChangeRevision++;
            if (_stateMutation && kind == UiChangeKind.State) _stateChanged = true;
            else _modelRevision++;
            bool wasStateMutation = _stateMutation;
            _stateMutation = false;
            try
            {
                if (_classifiedChanged is { } classified)
                {
                    _visualSerial = unchecked(_visualSerial + 1);
                    classified(origin, kind);
                }
                else _changed();
            }
            finally { _stateMutation = wasStateMutation; }
        }
        finally { _processingClassifiedChange = previous; }
    }

    private bool IsSettledHiddenPlainLabelTextReplacement(UiNode origin)
    {
        if (_processingClassifiedChange || _pendingStyleStateElements is { Count: > 0 } ||
            GetCompletedBlockLayout() is null)
            return false;

        if (GetRootMembershipIndex() is not { } membership ||
            origin is not UiText text || text.IsDisposed || text.IsDetaching ||
            text.OwnerThreadId != _ownerThreadId || text.Text.Length == 0 || text.Parent is not Label label)
            return false;

        if (label.GetType() != typeof(Label) || label.HasIcon || label.IsDisposed || label.IsDetaching ||
            !label.IsAttached || label.OwnerThreadId != _ownerThreadId ||
            label.InternalChildren.Count != 1 || !ReferenceEquals(label.InternalChildren[0], text) ||
            !membership.Members.Contains(label) || IsDisplayParticipant(label))
            return false;

        return true;
    }

    private bool TryApplyLocalBackgroundColorAssignment(UiElement element, LocalStyleMutation mutation)
    {
        bool trackedLabelPending = HasCurrentPendingLocalLabelChanges();
        bool pendingPaintOnly = _blockInvalidation == UiChangeKind.Paint && _pendingLocalLabelChanges is null;
        bool trackedLabelAndPaint = _blockInvalidation == (UiChangeKind.LabelContent | UiChangeKind.Paint) && trackedLabelPending;
        bool trackedLabelOnly = _blockInvalidation == UiChangeKind.LabelContent && trackedLabelPending;
        if (_disposed || !_usesBlockLayout || _updating || _processingClassifiedChange || _stateChanged || _stateMutation ||
            _modelDirty != (_blockInvalidation != UiChangeKind.None) ||
            _blockInvalidation != UiChangeKind.None && !pendingPaintOnly && !trackedLabelOnly && !trackedLabelAndPaint ||
            _pendingStyleStateElements is { Count: > 0 } ||
            _pendingLocalGeometryBatches is not null || _pendingLocalGeometryPair is not null ||
            _pendingLocalLabelChanges is not null && !trackedLabelPending ||
            _activeLayoutPreparationOwner is not null ||
            _completedBlockLayout is not { } completed || GetRootMembershipIndex() is not { } membership ||
            !membership.Members.Contains(element) || element.IsDisposed || element.IsDetaching ||
            element.OwnerThreadId != _ownerThreadId ||
            BlockLayout.IsTableStructureWithoutDecoration(element.StoredDisplay) ||
            element.InternalChildren.Any(child => child is UiElement) ||
            !element.HasCommittedBackgroundColor || !completed.TryGetDisplayBounds(element, out _))
            return false;

        double? viewportWidth = _styleViewport?.Width ?? (_hasHostViewport ? _viewport.Width : null);
        double? viewportHeight = _styleViewport?.Height ?? (_hasHostViewport ? _viewport.Height : null);
        return _styleResolver.TryUpdateLocalBackgroundColorAssignment(_root, element, mutation,
            viewportWidth, viewportHeight);
    }

    private bool HasCurrentPendingLocalLabelChanges() =>
        _pendingLocalLabelChanges is { Count: > 0 } &&
            _pendingLocalLabelChangeVersion == _blockChangeVersion;

    private static bool TryGetLocalGeometryNotificationShape(UiNode origin, UiChangeKind kind,
        UiElement.LocalGeometryStyleNotification? notification, out bool isPair)
    {
        isPair = false;
        if (notification is null || !ReferenceEquals(notification.Origin, origin)) return false;
        if (kind == (UiChangeKind.Layout | UiChangeKind.Style) && !notification.IsComplete &&
            notification.Batches.Count == 2 && !ReferenceEquals(notification.Batches[0].Element, notification.Batches[1].Element) &&
            notification.Batches.Any(batch => batch.Mutations.Count != 0))
        {
            isPair = true;
            return true;
        }
        if (kind != UiChangeKind.Style || !notification.IsComplete || notification.Batches.Count != 1) return false;
        UiElement.LocalStyleMutationBatch batch = notification.Batches[0];
        return ReferenceEquals(batch.Element, origin) && batch.Mutations.Count == 1;
    }

    private bool TryAddLocalGeometryNotification(UiNode origin,
        UiElement.LocalGeometryStyleNotification? notification, bool isPair)
    {
        List<UiElement.LocalStyleMutationBatch>? pendingBatches = _pendingLocalGeometryBatches;
        if (pendingBatches is null || notification is null || !ReferenceEquals(notification.Origin, origin)) return false;
        if (isPair && _pendingLocalGeometryPair is not null) return false;
        foreach (UiElement.LocalStyleMutationBatch incoming in notification!.Batches)
        {
            if (incoming.MutationCount != incoming.Mutations.Count || incoming.MutationCount < 0 ||
                incoming.EndRevision != unchecked(incoming.StartRevision + incoming.MutationCount) ||
                incoming.StartOwnerThreadId != incoming.EndOwnerThreadId ||
                incoming.StartAttachmentVersion != incoming.EndAttachmentVersion ||
                !ReferenceEquals(incoming.StartParent, incoming.EndParent) ||
                incoming.StartParentLinkRevision != incoming.EndParentLinkRevision) return false;
            if (incoming.Mutations.Count == 0)
            {
                if (!isPair || pendingBatches.Any(batch => ReferenceEquals(batch.Element, incoming.Element))) return false;
                pendingBatches.Add(incoming);
                continue;
            }
            long expected = incoming.StartRevision;
            int existingIndex = pendingBatches.FindIndex(batch => ReferenceEquals(batch.Element, incoming.Element));
            UiElement.LocalStyleMutationBatch? existing = existingIndex >= 0 ? pendingBatches[existingIndex] : null;
            if (existing is not null && (existing.EndRevision != incoming.StartRevision ||
                existing.EndOwnerThreadId != incoming.StartOwnerThreadId ||
                existing.EndAttachmentVersion != incoming.StartAttachmentVersion ||
                !ReferenceEquals(existing.EndParent, incoming.StartParent) ||
                existing.EndParentLinkRevision != incoming.StartParentLinkRevision)) return false;
            var combinedMutations = existing is null
                ? new List<LocalStyleMutation>(incoming.Mutations.Count)
                : existing.Mutations.ToList();
            foreach (LocalStyleMutation mutation in incoming.Mutations)
            {
                if (!StyleResolver.IsRawLocalGeometryWrite(mutation) || mutation.BeforeRevision != expected ||
                    !TryAppendLocalGeometryMutation(combinedMutations, mutation)) return false;
                expected = mutation.AfterRevision;
            }
            if (expected != incoming.EndRevision) return false;
            UiElement.LocalStyleMutationBatch combined = existing is null
                ? incoming with { Mutations = Array.AsReadOnly(combinedMutations.ToArray()) }
                : existing with
                {
                    EndOwnerThreadId = incoming.EndOwnerThreadId,
                    EndAttachmentVersion = incoming.EndAttachmentVersion,
                    EndParent = incoming.EndParent,
                    EndParentLinkRevision = incoming.EndParentLinkRevision,
                    EndRevision = incoming.EndRevision,
                    MutationCount = existing.MutationCount + incoming.MutationCount,
                    Mutations = Array.AsReadOnly(combinedMutations.ToArray())
                };
            if (existingIndex < 0) pendingBatches.Add(combined);
            else pendingBatches[existingIndex] = combined;
        }
        if (isPair) _pendingLocalGeometryPair = notification;
        return true;
    }

    private static bool TryAppendLocalGeometryMutation(List<LocalStyleMutation> mutations, LocalStyleMutation incoming)
    {
        int propertyIndex = mutations.FindIndex(previous => ReferenceEquals(previous.Property, incoming.Property));
        if (propertyIndex < 0)
        {
            mutations.Add(incoming);
            return true;
        }
        LocalStyleMutation previous = mutations[propertyIndex];
        if (!Equals(previous.NewValue, incoming.OldValue)) return false;
        mutations[propertyIndex] = previous with
        { HasNewValue = incoming.HasNewValue, NewValue = incoming.NewValue, AfterRevision = incoming.AfterRevision };
        return true;
    }

    private bool TryConsumeLocalGeometryBatch(UiChangeKind invalidation,
        out IReadOnlyList<UiElement.LocalStyleMutationBatch>? batches)
    {
        List<UiElement.LocalStyleMutationBatch>? pending = _pendingLocalGeometryBatches;
        UiElement.LocalGeometryStyleNotification? pair = _pendingLocalGeometryPair;
        bool valid = pending is { Count: > 0 } && _pendingLocalGeometryStyleValid &&
            _pendingLocalGeometryStyleReasons == (pair is not null
                ? UiChangeKind.Layout | UiChangeKind.Style : UiChangeKind.Style) &&
            invalidation == _pendingLocalGeometryStyleReasons && _blockInvalidation == invalidation &&
            _blockChangeVersion == unchecked(_pendingLocalGeometryChangeVersion + _pendingLocalGeometryNotificationCount) &&
            _modelRevision == unchecked(_pendingLocalGeometryModelRevision + _pendingLocalGeometryNotificationCount) &&
            _root.AttachmentVersion == _pendingLocalGeometryRootAttachment &&
            (pair is null || pair.IsComplete);
        batches = valid ? pending!.AsReadOnly() : null;
        ClearPendingLocalGeometryBatch();
        return valid;
    }

    private void ClearPendingLocalGeometryBatch()
    {
        _pendingLocalGeometryBatches = null;
        _pendingLocalGeometryPair = null;
        _pendingLocalGeometryStyleValid = false;
        _pendingLocalGeometryStyleReasons = UiChangeKind.None;
        _pendingLocalGeometryNotificationCount = 0;
        _pendingLocalGeometryChangeVersion = 0;
        _pendingLocalGeometryModelRevision = 0;
        _pendingLocalGeometryRootAttachment = 0;
    }


    private CaretDamageCandidate? GetCaretDamageCandidate()
    {
        if (_caretDamageCandidate is not { } candidate || !IsCurrentCaretDamageCandidate(candidate)) return null;
        if (_usesBlockLayout && _completedBlockLayout is { } layout &&
            !layout.GetDisplayTransform(candidate.Control).IsIdentity)
            return null;
        return candidate;
    }

    internal bool IsCurrentCaretDamageCandidate(CaretDamageCandidate candidate)
    {
        TextBox control = candidate.Control;
        return ReferenceEquals(candidate.Owner, this) && !_disposed &&
            candidate.VisualSerial == _visualSerial && _caretDamageCandidate == candidate &&
            !control.IsDisposed && control.IsAttached && control.AttachmentVersion == candidate.AttachmentVersion &&
            ReferenceEquals(_focusedControl, control) && _keyboardFocused && _inputOwner == InputOwner.None &&
            control.Anchor == candidate.NewCaret && control.Caret == candidate.NewCaret && control.Anchor == control.Caret;
    }

    internal long LocalLabelPrepareCount => _localLabelPrepareCount;
    internal long LocalLabelFallbackCount => _localLabelFallbackCount;
    internal long PlacementReplacementCount => _placementReplacementCount;
    internal long VisibilityCandidateRefreshCount => _visibilityCandidateRefreshCount;
    internal long FullBlockCalculationCount => _fullBlockCalculationCount;
    internal long LocalLabelPrepareTicks => _localLabelPrepareTicks;
    internal long FullBlockCalculationTicks => _fullBlockCalculationTicks;

    private void EnsureCurrent()
    {
        if (_updating) throw new InvalidOperationException("The current completed layout cannot be captured during a shared-layout update.");
        if (_usesBlockLayout && !_hasViewport)
            throw new InvalidOperationException("The host has not supplied a viewport for shared layout yet.");
        if (_deferredManualLayout && !_hasHostViewport)
            throw new InvalidOperationException("The host has not supplied a viewport for manual layout yet.");
        if (_modelDirty)
        {
            if (_usesBlockLayout) Update(_viewport, _layout);
            else UpdateLegacy(_viewport, _layout);
        }
        ThrowIfDisposed();
        if (!_updating) ProcessEnsureCurrentTail();
    }

    private void ProcessEnsureCurrentTail()
    {
        ProcessTreeContinuations();
        if (_activePhysicalPointerOwner is { } owner && _activePhysicalPointerToken is { } token &&
            owner.OwnsPointerOperationLifecycleToken(token) &&
            !owner.ReconcileOwnedPointerOperation(token, candidate: null, afterLayout: false,
                validatePointerOwnerGeometry: true, root: this)) CancelInput(reconciliation: true);
        _dragDrop?.DrainPending();
    }

    private void ProcessTreeContinuations()
    {
        if (_disposed || _updating || _processingTreeContinuations) return;
        _processingTreeContinuations = true;
        try
        {
            (UiElement Owner, long Attachment)[] focusOwners = _pendingInputOwners;
            foreach (var entry in focusOwners)
            {
                if (_disposed) return;
                if (IsCurrentContinuationOwner(entry.Owner, entry.Attachment)) entry.Owner.ApplyPendingInputFocus(this);
            }
            (UiElement Owner, long Attachment)[] partStateOwners = _pendingInputOwners;
            foreach (var entry in partStateOwners)
            {
                if (_disposed) return;
                if (IsCurrentContinuationOwner(entry.Owner, entry.Attachment)) entry.Owner.ReconcilePendingPartState(this);
            }
            (UiElement Owner, long Attachment)[] revealOwners = _pendingInputOwners;
            foreach (var entry in revealOwners)
            {
                if (_disposed) return;
                if (IsCurrentContinuationOwner(entry.Owner, entry.Attachment)) entry.Owner.RevealPendingInputTarget(this);
            }
        }
        finally
        {
            _processingTreeContinuations = false;
        }
    }

    private bool IsCurrentContinuationOwner(UiElement owner, long attachment) => !_disposed && !owner.IsDisposed &&
        owner.AttachmentVersion == attachment && owner.OwnerThreadId == _ownerThreadId && IsInRoot(owner) &&
        ContainsCurrentElement(owner);

    internal bool IsHeaderStripStateProcessingReady => !_disposed && !_updating && !_modelDirty && !_stateChanged &&
        _usesBlockLayout && _completedBlockLayout is not null;
    internal long HeaderStripInputRevision => _inputRevision;
    internal long HeaderStripFocusRevision => _keyboardFocusRevision;
    internal long HeaderStripInteractionGeneration => _interactionGeneration;
    internal bool IsHeaderStripOwnerEligible(TabView owner) => !_disposed && !owner.IsDisposed && IsInRoot(owner) &&
        ContainsCurrentElement(owner) && TypeAheadAncestorsEligible(owner);
    internal bool IsHeaderStripButtonInRoot(Button button) => !_disposed && !button.IsDisposed && button.IsAttached &&
        IsInRoot(button) && ContainsCurrentControl(button);
    internal bool IsCurrentHeaderStripState(TabView owner, TypeAheadAncestorStamp[] ancestry, long attachment,
        long inputRevision, long focusRevision, long interaction) =>
        !_disposed && !owner.IsDisposed && owner.OwnerThreadId == _ownerThreadId && IsInRoot(owner) &&
        ContainsCurrentElement(owner) && owner.AttachmentVersion == attachment &&
        IsTypeAheadAncestryCurrent(ancestry) && !_root.HasDetachingNodeInSubtree() &&
        _inputRevision == inputRevision &&
        _keyboardFocusRevision == focusRevision && _interactionGeneration == interaction;

    private void UpdateBlockLayoutFromRoot()
    {
        VerifyOwnerThread();
        ThrowIfDisposed();
        if (IsTabPageMutationInProgress()) return;
        if (!_hasViewport) throw new InvalidOperationException("The host has not supplied a viewport for shared layout yet.");
        UpdateBlockLayout(_viewport, forceLayout: true);
        ProcessTreeContinuations();
        _dragDrop?.ObserveTreeChanged();
        _dragDrop?.DrainPending();
    }

    private bool IsTabPageMutationInProgress() => _elements.OfType<TabView>().Any(owner => owner.IsPageMutationInProgress);

    private void UpdateBlockLayout(LogicalBounds viewport)
        => UpdateBlockLayout(viewport, forceLayout: false);

    private void UpdateBlockLayout(LogicalBounds viewport, bool forceLayout)
    {
        using var trace = UiBenchmarkTrace.Begin(_traceIdentity, "layout.block.update");
        bool needsInitialHostedStylePass = _usesBlockLayout && !_root.ResolveAllStyles && !_root.HasParticipatingStyles;
        // The forced root route already checked before its viewport error; ordinary host updates still need this guard.
        if (!forceLayout && IsTabPageMutationInProgress()) return;
        if (_updating) throw new InvalidOperationException("Control updates cannot be reentered.");
        if (!forceLayout && !needsInitialHostedStylePass && _hasViewport && _viewport == viewport && _blockInvalidation == UiChangeKind.None && !_stateChanged)
            return;
        UiChangeKind deferredStartInvalidation = _blockInvalidation;
        RootMembershipIndex? deferredStartMembership = GetRootMembershipIndex();
        bool localLabelContentInvalidation = IsLocalLabelContentInvalidation(deferredStartInvalidation) &&
            HasCurrentPendingLocalLabelChanges();
        bool mayDeferTransitionCaptureForInvalidation =
            (deferredStartInvalidation & ~(UiChangeKind.Paint | UiChangeKind.Caret)) == UiChangeKind.None ||
            deferredStartInvalidation == UiChangeKind.Layout || localLabelContentInvalidation;
        bool deferTransitionCapture = _usesBlockLayout && !forceLayout && !needsInitialHostedStylePass &&
            _hasViewport && _hasHostViewport && _viewport == viewport && _completedBlockLayout is not null &&
            deferredStartInvalidation != UiChangeKind.None &&
            mayDeferTransitionCaptureForInvalidation &&
            _modelDirty && !_stateChanged && !_root.ResolveAllStyles && _root.HasParticipatingStyles &&
            !_root.PresentationInputsUnsettled && !_presentationTransitions.HasActiveTransitions &&
            !_presentationTransitions.HasDeferredCapture && _inputOwner == InputOwner.None && _activeControl is null &&
            _activePhysicalPointerOwner is null && _activePhysicalPointerToken is null &&
            _dragDrop?.HasInputOperation != true && _dragDrop?.IsDispatchingTerminal != true &&
            !_processingTreeContinuations && !_processingClassifiedChange && !_semanticInvocation &&
            _activeLayoutPreparationOwner is null && _pendingStyleStateElements is not { Count: > 0 } &&
            _pendingLocalGeometryBatches is null && _pendingLocalGeometryPair is null &&
            (_pendingLocalLabelChanges is null || localLabelContentInvalidation) &&
            deferredStartMembership is { LayoutPreparationOwners.Length: 0,
                PendingInputOwners.Length: 0 };
        long deferredStartChangeVersion = _blockChangeVersion;
        long deferredStartModelRevision = _modelRevision;
        _updating = true;
        _candidateVisibleControls = _committedVisibleControls;
        long initiatingRootAttachment = _root.AttachmentVersion;
        long radiusTimestamp = 0;
        RootPresentationTransitions.BeforeSnapshot? transitionBeforeValues = null;
        IReadOnlyList<ControlPlacement>? previousPlacements = null;
        var previousLayout = _completedBlockLayout;
        List<(UiElement Owner, object Token)>? stagedLayoutCandidateAdjustments = null;
        var previousPlacementMembers = _blockPlacementMembers;
        UiElement[] previousElements = _elements;
        HashSet<Control> previousVisibleControls = _committedVisibleControls;
        BlockLayoutResult? candidateBeingPublished = null;
        bool completedFieldsPublished = false, rollbackApplied = false;
        Exception? updateFailure = null;
        List<(ScrollViewport Viewport, ScrollViewportChangedEventArgs Args)>? scrollChanges = null;
        var preparedLayoutOwners = new Dictionary<UiElement, long>(ReferenceEqualityComparer.Instance);
        var changedLayoutOwners = new HashSet<UiElement>(ReferenceEqualityComparer.Instance);
        var deferredLayoutStyleResolutionOwners = new HashSet<UiElement>(ReferenceEqualityComparer.Instance);
        UiElement? preparedReuseOwner = null;
        LayoutPreparationStyles preparedReuseStyles = default;
        long preparedReuseOwnerAttachment = 0, preparedReuseRegionAttachment = 0;
        long preparedReuseRootAttachment = 0, preparedReuseModelRevision = 0, preparedReuseChangeVersion = 0;
        long preparedReuseHoverRevision = 0;
        Control? preparedReuseFocus = null;
        long preparedReuseFocusAttachment = 0, preparedReuseFocusRevision = 0;
        UiElement? preparedReuseLogicalFocusOwner = null;
        bool preparedReuseKeyboardFocused = false;
        LogicalBounds preparedReuseViewport = default;
        BlockLayoutResult? preparedReuseCompletedLayout = null;
        bool detachedStateReconciled = false;
        UiElement? resolvedPointerTarget = null;
        BlockLayoutResult? resolvedPointerLayout = null;
        long resolvedPointerTargetAttachment = 0;
        double resolvedPointerX = double.NaN;
        double resolvedPointerY = double.NaN;

        bool RecomputeCandidateHover(BlockLayoutResult layout)
        {
            double pointerX = _pointerX;
            double pointerY = _pointerY;
            bool changed = RecomputeHover(out UiElement? target, out long targetAttachment, layout);
            resolvedPointerTarget = target;
            resolvedPointerLayout = layout;
            resolvedPointerTargetAttachment = targetAttachment;
            resolvedPointerX = pointerX;
            resolvedPointerY = pointerY;
            return changed;
        }

        void RefreshMembershipIfNeeded()
        {
            if (GetRootMembershipIndex() is not null) return;
            RefreshTree();
            detachedStateReconciled = false;
        }

        bool IsLayoutPreparationOwnerCurrent(UiElement owner, long attachment) =>
            !owner.IsDisposed && !owner.IsDetaching && owner.OwnerThreadId == _ownerThreadId &&
            owner.AttachmentVersion == attachment && owner.ParticipatesInLayoutPreparation && IsInRoot(owner) &&
            ContainsCurrentElement(owner);

        bool HasLayoutPreparationReuseRootState() =>
            !_disposed && CanReuseLayoutStylesWithSettledFocus() && _inputOwner == InputOwner.None &&
            _dragDrop?.HasInputOperation != true && !_stateChanged && _hasViewport &&
            _completedBlockLayout is not null;

        void CapturePreparedLayoutReuseProof()
        {
            preparedReuseOwner = null;
            preparedReuseStyles = default;
            if (!HasLayoutPreparationReuseRootState()) return;
            UiElement? owner = GetSoleLayoutPreparationOwner();
            if (owner is null || !IsLayoutPreparationOwnerCurrent(owner, owner.AttachmentVersion) ||
                !IsDisplayParticipant(owner)) return;
            LayoutPreparationStyles styles = owner.GetPreparedLayoutStyles();
            if (!styles.OwnerReuseEligible || styles.Region.IsDisposed || styles.Region.IsDetaching ||
                styles.Region.OwnerThreadId != _ownerThreadId || !IsInRoot(styles.Region) ||
                !IsDisplayParticipant(styles.Region)) return;
            preparedReuseOwner = owner;
            preparedReuseStyles = styles;
            preparedReuseOwnerAttachment = owner.AttachmentVersion;
            preparedReuseRegionAttachment = styles.Region.AttachmentVersion;
            preparedReuseRootAttachment = _root.AttachmentVersion;
            preparedReuseModelRevision = _modelRevision;
            preparedReuseChangeVersion = _blockChangeVersion;
            preparedReuseHoverRevision = _hoverRevision;
            preparedReuseFocus = _focusedControl;
            preparedReuseFocusAttachment = _focusedAttachmentVersion;
            preparedReuseFocusRevision = _keyboardFocusRevision;
            preparedReuseLogicalFocusOwner = _logicalFocusOwner;
            preparedReuseKeyboardFocused = _keyboardFocused;
            preparedReuseViewport = _viewport;
            preparedReuseCompletedLayout = _completedBlockLayout;
        }

        bool IsPreparedLayoutReuseProofCurrent(UiElement owner)
        {
            if (!ReferenceEquals(preparedReuseOwner, owner) ||
                !HasLayoutPreparationReuseRootState() ||
                !IsLayoutPreparationOwnerCurrent(owner, preparedReuseOwnerAttachment) ||
                _root.AttachmentVersion != preparedReuseRootAttachment || _modelRevision != preparedReuseModelRevision ||
                _blockChangeVersion != preparedReuseChangeVersion || _hoverRevision != preparedReuseHoverRevision ||
                !IsTrackedLayoutFocusStateCurrent(preparedReuseFocus, preparedReuseFocusAttachment,
                    preparedReuseFocusRevision, preparedReuseLogicalFocusOwner, preparedReuseKeyboardFocused) ||
                _viewport != preparedReuseViewport || !ReferenceEquals(_completedBlockLayout, preparedReuseCompletedLayout) ||
                preparedReuseStyles.Region.IsDisposed || preparedReuseStyles.Region.IsDetaching ||
                preparedReuseStyles.Region.OwnerThreadId != _ownerThreadId || !IsInRoot(preparedReuseStyles.Region) ||
                !IsDisplayParticipant(owner) || !IsDisplayParticipant(preparedReuseStyles.Region) ||
                preparedReuseStyles.Region.AttachmentVersion != preparedReuseRegionAttachment) return false;
            LayoutPreparationStyles current = owner.GetPreparedLayoutStyles();
            return current.OwnerReuseEligible && ReferenceEquals(current.Region, preparedReuseStyles.Region) &&
                current.StructuralReuseCandidates.SequenceEqual(preparedReuseStyles.StructuralReuseCandidates);
        }

        void EnsureLayoutPreparationOwnerIsCurrent(UiElement owner, long attachment)
        {
            if (!IsLayoutPreparationOwnerCurrent(owner, attachment))
                throw new InvalidOperationException("A layout preparation owner changed attachment during layout preparation; the completed layout was retained and must be retried.");
        }

        bool PrepareLayoutOwners()
        {
            RefreshMembershipIfNeeded();
            changedLayoutOwners.Clear();
            bool changed = false;
            UiElement[] owners = GetRootMembershipIndex()?.LayoutPreparationOwners ?? [];
            foreach (UiElement owner in owners)
            {
                if (!preparedLayoutOwners.TryGetValue(owner, out long attachment))
                {
                    attachment = owner.AttachmentVersion;
                    EnsureLayoutPreparationOwnerIsCurrent(owner, attachment);
                    preparedLayoutOwners.Add(owner, attachment);
                }
                else EnsureLayoutPreparationOwnerIsCurrent(owner, attachment);

                if (!IsDisplayParticipant(owner)) continue;

                bool allowStyleReuse = !needsInitialHostedStylePass && owner.HasPendingLayoutStyleReuse && _blockInvalidation == UiChangeKind.Layout &&
                    HasLayoutPreparationReuseRootState() && ReferenceEquals(GetSoleLayoutPreparationOwner(), owner);
                bool ownerChanged;
                UiElement? priorActiveOwner = _activeLayoutPreparationOwner;
                _activeLayoutPreparationOwner = owner;
                try { ownerChanged = owner.PrepareLayout(_focusedControl, _focusedAttachmentVersion, allowStyleReuse); }
                finally
                {
                    if (ReferenceEquals(_activeLayoutPreparationOwner, owner)) _activeLayoutPreparationOwner = priorActiveOwner;
                }
                EnsureLayoutPreparationOwnerIsCurrent(owner, attachment);
                changed |= ownerChanged;
                if (ownerChanged) changedLayoutOwners.Add(owner);
            }
            return changed;
        }

        bool ResolveLayoutPreparationStyles(UiElement owner)
        {
            using var trace = UiBenchmarkTrace.Begin(_traceIdentity, "layout.style.preparation");
            LogicalBounds styleViewport = _styleViewport ?? _viewport;
            LayoutPreparationStyles styles = owner.GetPreparedLayoutStyles();
            bool reuseProofCurrent = IsPreparedLayoutReuseProofCurrent(owner);
            IReadOnlyList<StyleResolver.StructuralReuseCandidate> candidates =
                reuseProofCurrent ? styles.StructuralReuseCandidates :
                    Array.Empty<StyleResolver.StructuralReuseCandidate>();
            return _styleResolver.UpdateLayoutPreparationRegion(_root, styleViewport.Width, styleViewport.Height,
                styles.Region, candidates, _hasHostViewport ? _viewport.Width : styleViewport.Width);
        }

        bool ReconcileChangedLayoutPreparationOwners(ref bool layoutChanged, ref long revision,
            ref long changeVersion, ref UiChangeKind invalidation)
        {
            if (changedLayoutOwners.Count == 0) return true;
            layoutChanged = true;
            RefreshMembershipIfNeeded();
            if (!ReconcileDetachedState()) { _modelDirty = true; _blockInvalidation |= UiChangeKind.Unknown; return false; }
            RefreshActivePath();
            CapturePreparedLayoutReuseProof();
            foreach (UiElement owner in changedLayoutOwners.ToArray())
            {
                long attachment = preparedLayoutOwners[owner];
                EnsureLayoutPreparationOwnerIsCurrent(owner, attachment);
                layoutChanged |= ResolveLayoutPreparationStyles(owner);
                EnsureLayoutPreparationOwnerIsCurrent(owner, attachment);
            }
            RefreshMembershipIfNeeded();
            if (!ReconcileDetachedState()) { _modelDirty = true; _blockInvalidation |= UiChangeKind.Unknown; return false; }
            RefreshActivePath();
            revision = _modelRevision;
            changeVersion = _blockChangeVersion;
            invalidation |= _blockInvalidation;
            changedLayoutOwners.Clear();
            return true;
        }

        void CapturePlacementRollback(BlockLayoutResult candidate)
        {
            previousPlacements ??= _placements;
            candidateBeingPublished = candidate;
        }
        void RestoreAbandonedLayoutAttempt(bool force)
        {
            if (rollbackApplied || completedFieldsPublished || !force && previousPlacements is null ||
                _disposed || _root.AttachmentVersion != initiatingRootAttachment) return;
            bool stillOwnsAttempt = ReferenceEquals(_completedBlockLayout, previousLayout) ||
                candidateBeingPublished is not null && ReferenceEquals(_completedBlockLayout, candidateBeingPublished);
            if (!stillOwnsAttempt) return;
            rollbackApplied = true;
            var rollbackElements = new HashSet<UiElement>(previousElements, ReferenceEqualityComparer.Instance);
            rollbackElements.UnionWith(_elements);
            foreach (var element in rollbackElements) element.DiscardPendingScrollOffsets();
            if (previousPlacements is not null)
            {
                _placements = previousPlacements;
                _blockPlacementMembers = previousPlacementMembers;
            }
            _completedBlockLayout = previousLayout;
            _committedVisibleControls = previousVisibleControls;
            _pendingLocalLabelChanges = null;
            _blockInvalidation |= UiChangeKind.Layout | UiChangeKind.Viewport;
            _modelDirty = true;
            _stateChanged = true;
        }
        void ClearStagedLayoutCandidateAdjustments()
        {
            if (stagedLayoutCandidateAdjustments is not { } staged) return;
            stagedLayoutCandidateAdjustments = null;
            List<Exception>? failures = null;
            foreach (var (owner, token) in staged)
            {
                try { owner.ClearLayoutCandidateAdjustment(token); }
                catch (Exception error) { (failures ??= []).Add(error); }
            }
            if (failures is { Count: 1 }) throw failures[0];
            if (failures is { Count: > 1 }) throw new AggregateException(failures);
        }
        try
        {
            radiusTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
            if (deferTransitionCapture) _presentationTransitions.BeginDeferredCapture(radiusTimestamp);
            else transitionBeforeValues = _presentationTransitions.CaptureBefore(radiusTimestamp);
            bool viewportChanged = !_hasViewport || _viewport != viewport;
            _viewport = viewport;
            _hasViewport = true;
            _hasHostViewport = true;
            if (viewportChanged) _blockInvalidation |= UiChangeKind.Viewport;
            UiChangeKind invalidation = _blockInvalidation;
            bool viewportStylesReusable = !needsInitialHostedStylePass && previousLayout is not null && viewportChanged &&
                invalidation == UiChangeKind.Viewport && !_stateChanged &&
                !StyleResolver.HasViewportConditions(_root.StyleSheets, _root.ThemeStyleSheets);
            bool resolveStyles = needsInitialHostedStylePass || !viewportStylesReusable &&
                (invalidation & (UiChangeKind.Structure | UiChangeKind.Style | UiChangeKind.State | UiChangeKind.Viewport | UiChangeKind.Unknown)) != 0;
            bool styleLayoutChanged = false;
            bool stylesResolvedBeforeRows = false;
            bool TryApplyLocalGeometryBatch(UiChangeKind styleInvalidation)
            {
                if (_pendingLocalGeometryBatches is null || !TryConsumeLocalGeometryBatch(styleInvalidation,
                    out IReadOnlyList<UiElement.LocalStyleMutationBatch>? localGeometryBatch)) return false;
                bool applied;
                bool localGeometryChanged;
                using (UiBenchmarkTrace.Begin(_traceIdentity, "layout.style.local-geometry"))
                    applied = _styleResolver.TryUpdateLocalGeometry(_root,
                        _styleViewport?.Width ?? (_hasHostViewport ? _viewport.Width : null),
                        _styleViewport?.Height ?? (_hasHostViewport ? _viewport.Height : null),
                        localGeometryBatch!, out localGeometryChanged);
                styleLayoutChanged |= localGeometryChanged;
                return applied;
            }

            long reconciliationRevision = _modelRevision;
            RefreshMembershipIfNeeded();
            if ((invalidation & UiChangeKind.Structure) != 0 && !HasLayoutPreparationOwners())
            {
                if (!ReconcileDetachedState()) { _modelDirty = true; _blockInvalidation |= UiChangeKind.Unknown; return; }
                RefreshActivePath();
                detachedStateReconciled = true;
                RefreshMembershipIfNeeded();
            }
            bool resolveLayoutPreparationStylesBeforeRows = resolveStyles && HasLayoutPreparationOwners();
            if (resolveLayoutPreparationStylesBeforeRows)
            {
                RefreshMembershipIfNeeded();
                if (!ReconcileDetachedState()) { _modelDirty = true; _blockInvalidation |= UiChangeKind.Unknown; return; }
                RefreshActivePath();
                if (needsInitialHostedStylePass)
                {
                    styleLayoutChanged |= ResolveStyles("layout.style.initial", allowPendingStateChanges: true);
                    if (_root.HasParticipatingStyles) ClearPendingLocalGeometryBatch();
                }
                else if (!TryApplyLocalGeometryBatch(invalidation))
                    styleLayoutChanged |= ResolveStyles("layout.style.initial", allowPendingStateChanges: true);
                stylesResolvedBeforeRows = true;
            }
            RootMembershipIndex? membershipBeforeFirstPreparation = stylesResolvedBeforeRows ? GetRootMembershipIndex() : null;
            long rootAttachmentBeforeFirstPreparation = _root.AttachmentVersion;
            long modelRevisionBeforeFirstPreparation = _modelRevision;
            long blockChangeVersionBeforeFirstPreparation = _blockChangeVersion;
            UiChangeKind blockInvalidationBeforeFirstPreparation = _blockInvalidation;
            Control? focusedControlBeforeFirstPreparation = _focusedControl;
            long focusedAttachmentBeforeFirstPreparation = _focusedAttachmentVersion;
            long keyboardFocusRevisionBeforeFirstPreparation = _keyboardFocusRevision;
            UiElement? logicalFocusOwnerBeforeFirstPreparation = _logicalFocusOwner;
            bool keyboardFocusedBeforeFirstPreparation = _keyboardFocused;
            bool stateChangedBeforeFirstPreparation = _stateChanged;
            bool preparationsChanged = PrepareLayoutOwners();
            reconciliationRevision = _modelRevision;
            if (preparationsChanged)
            {
                if (stylesResolvedBeforeRows)
                    foreach (UiElement owner in changedLayoutOwners) deferredLayoutStyleResolutionOwners.Add(owner);
                RefreshMembershipIfNeeded();
                if (!ReconcileDetachedState()) { _modelDirty = true; _blockInvalidation |= UiChangeKind.Unknown; return; }
                RefreshActivePath();
                detachedStateReconciled = true;
            }
            invalidation |= _blockInvalidation;
            RefreshMembershipIfNeeded();
            if (!detachedStateReconciled && !ReconcileDetachedState()) { _modelDirty = true; _blockInvalidation |= UiChangeKind.Unknown; return; }
            RefreshActivePath();
            if (_modelRevision != reconciliationRevision)
            {
                reconciliationRevision = _modelRevision;
                RefreshMembershipIfNeeded();
                if (!ReconcileDetachedState()) { _modelDirty = true; _blockInvalidation |= UiChangeKind.Unknown; return; }
                RefreshActivePath();
                if (_modelRevision != reconciliationRevision)
                    throw new InvalidOperationException("The UI tree kept changing during coordinator reconciliation; the completed layout was retained and must be retried.");
            }
            invalidation |= _blockInvalidation;
            bool forceFullStyleResolve = viewportStylesReusable &&
                (preparationsChanged || invalidation != UiChangeKind.Viewport || _stateChanged);
            if (forceFullStyleResolve) viewportStylesReusable = false;
            if (!needsInitialHostedStylePass) CapturePreparedLayoutReuseProof();
            long revision = _modelRevision;
            long changeVersion = _blockChangeVersion;
            UiBenchmarkTrace.InitialInvalidationMarker(_traceIdentity, (int)invalidation);

            bool CompleteAllocatedDataGridLayout(DataGrid grid, double height,
                long candidateRevision, long candidateChangeVersion)
            {
                if (_modelRevision != candidateRevision || _blockChangeVersion != candidateChangeVersion)
                    throw new LayoutPreparationDeferredException();

                long rootAttachment = _root.AttachmentVersion;
                long revisionBefore = _modelRevision;
                long changeVersionBefore = _blockChangeVersion;
                if (!preparedLayoutOwners.TryGetValue(grid, out long attachment))
                {
                    attachment = grid.AttachmentVersion;
                    EnsureLayoutPreparationOwnerIsCurrent(grid, attachment);
                    preparedLayoutOwners.Add(grid, attachment);
                }
                else
                {
                    EnsureLayoutPreparationOwnerIsCurrent(grid, attachment);
                }

                bool allowStyleReuse = !needsInitialHostedStylePass && grid.HasPendingLayoutStyleReuse &&
                    _blockInvalidation == UiChangeKind.Layout && HasLayoutPreparationReuseRootState() &&
                    ReferenceEquals(GetSoleLayoutPreparationOwner(), grid);
                UiElement? previousOwner = _activeLayoutPreparationOwner;
                _activeLayoutPreparationOwner = grid;
                bool layoutChanged;
                bool expectedChangesOnly;
                try
                {
                    layoutChanged = grid.PrepareAllocatedLayout(height, _focusedControl,
                        _focusedAttachmentVersion, allowStyleReuse, out expectedChangesOnly);
                }
                finally
                {
                    if (ReferenceEquals(_activeLayoutPreparationOwner, grid))
                        _activeLayoutPreparationOwner = previousOwner;
                }

                EnsureLayoutPreparationOwnerIsCurrent(grid, attachment);
                if (!expectedChangesOnly || rootAttachment != _root.AttachmentVersion)
                    throw new LayoutPreparationDeferredException();

                if (!layoutChanged)
                {
                    if (_modelRevision != revisionBefore || _blockChangeVersion != changeVersionBefore)
                        throw new LayoutPreparationDeferredException();
                    return false;
                }

                changedLayoutOwners.Add(grid);
                bool reconciledLayoutChanged = false;
                if (!ReconcileChangedLayoutPreparationOwners(ref reconciledLayoutChanged, ref revision,
                        ref changeVersion, ref invalidation))
                    throw new LayoutPreparationDeferredException();
                return true;
            }

            BlockLayoutResult CalculateCandidateWithLayoutAdjustments()
            {
                RefreshMembershipIfNeeded();
                ClearStagedLayoutCandidateAdjustments();
                BlockLayoutResult CalculateCurrentCandidate()
                {
                    if (_modelRevision != revision)
                        throw new LayoutPreparationDeferredException();

                    long candidateRevision = _modelRevision;
                    long candidateChangeVersion = _blockChangeVersion;

                    bool CompleteCurrentGrid(DataGrid grid, double height)
                    {
                        bool changed = CompleteAllocatedDataGridLayout(grid, height,
                            candidateRevision, candidateChangeVersion);
                        candidateRevision = _modelRevision;
                        candidateChangeVersion = _blockChangeVersion;
                        return changed;
                    }

                    return CalculateBlockLayout(viewport, CompleteCurrentGrid);
                }

                BlockLayoutResult fresh = CalculateCurrentCandidate();
                if (_inputOwner == InputOwner.None)
                {
                    foreach (UiElement owner in _elements)
                    {
                        object? token = owner.PrepareLayoutCandidateAdjustment(previousLayout, fresh, _focusedControl,
                            _activePhysicalPointerOwner, _activePhysicalPointerToken);
                        if (token is null) continue;
                        (stagedLayoutCandidateAdjustments ??= []).Add((owner, token));
                    }
                    if (stagedLayoutCandidateAdjustments is { Count: > 0 })
                        fresh = CalculateCurrentCandidate();
                }
                return fresh;
            }

            resolveStyles |= forceFullStyleResolve ||
                !viewportStylesReusable &&
                (invalidation & (UiChangeKind.Structure | UiChangeKind.Style | UiChangeKind.State | UiChangeKind.Viewport | UiChangeKind.Unknown)) != 0;
            bool preparationStateUnchanged = _stateChanged == stateChangedBeforeFirstPreparation;
            _stateChanged = false;
            bool styleAppliedAfterFirstPreparation = false;
            if (resolveStyles)
            {
                if (forceFullStyleResolve)
                    styleLayoutChanged |= ResolveStyles("layout.style.initial");
                else if (stylesResolvedBeforeRows)
                {
                    foreach (UiElement owner in deferredLayoutStyleResolutionOwners.ToArray())
                    {
                        styleAppliedAfterFirstPreparation = true;
                        long attachment = preparedLayoutOwners[owner];
                        EnsureLayoutPreparationOwnerIsCurrent(owner, attachment);
                        styleLayoutChanged |= ResolveLayoutPreparationStyles(owner);
                        EnsureLayoutPreparationOwnerIsCurrent(owner, attachment);
                    }
                    if (preparedReuseOwner is { } reuseOwner && !deferredLayoutStyleResolutionOwners.Contains(reuseOwner) &&
                        IsPreparedLayoutReuseProofCurrent(reuseOwner))
                    {
                        styleAppliedAfterFirstPreparation = true;
                        styleLayoutChanged |= ResolveLayoutPreparationStyles(reuseOwner);
                    }
                    deferredLayoutStyleResolutionOwners.Clear();
                }
                else
                {
                    bool hadLocalGeometryCandidate = _pendingLocalGeometryBatches is not null;
                    if (needsInitialHostedStylePass)
                    {
                        styleLayoutChanged |= ResolveStyles("layout.style.initial", allowPendingStateChanges: true);
                        if (_root.HasParticipatingStyles) ClearPendingLocalGeometryBatch();
                    }
                    else if (preparedReuseOwner is { } reuseOwner && IsPreparedLayoutReuseProofCurrent(reuseOwner) && hadLocalGeometryCandidate)
                        styleLayoutChanged |= ResolveStyles("layout.style.initial", allowPendingStateChanges: true);
                    else if (preparedReuseOwner is { } eligibleReuseOwner && IsPreparedLayoutReuseProofCurrent(eligibleReuseOwner))
                        styleLayoutChanged |= ResolveLayoutPreparationStyles(eligibleReuseOwner);
                    else if (!TryApplyLocalGeometryBatch(invalidation))
                        styleLayoutChanged |= ResolveStyles("layout.style.initial", allowPendingStateChanges: true);
                }
            }

            bool layoutPreparationsChanged = false;
            bool skipRepeatedPreparation = stylesResolvedBeforeRows && !preparationsChanged &&
                !forceFullStyleResolve && !styleAppliedAfterFirstPreparation && preparationStateUnchanged && !_stateChanged &&
                membershipBeforeFirstPreparation is { } originalMembership &&
                ReferenceEquals(GetRootMembershipIndex(), originalMembership) &&
                _root.AttachmentVersion == rootAttachmentBeforeFirstPreparation &&
                _modelRevision == modelRevisionBeforeFirstPreparation &&
                _blockChangeVersion == blockChangeVersionBeforeFirstPreparation &&
                _blockInvalidation == blockInvalidationBeforeFirstPreparation &&
                IsTrackedLayoutFocusStateCurrent(focusedControlBeforeFirstPreparation,
                    focusedAttachmentBeforeFirstPreparation, keyboardFocusRevisionBeforeFirstPreparation,
                    logicalFocusOwnerBeforeFirstPreparation, keyboardFocusedBeforeFirstPreparation) &&
                preparedLayoutOwners.All(pair => pair.Key.AttachmentVersion == pair.Value &&
                    !pair.Key.IsDisposed && !pair.Key.IsDetaching);
            if (resolveStyles && !skipRepeatedPreparation)
                layoutPreparationsChanged = PrepareLayoutOwners();
            if (layoutPreparationsChanged)
            {
                if (!ReconcileChangedLayoutPreparationOwners(ref styleLayoutChanged, ref revision, ref changeVersion, ref invalidation)) return;
                reconciliationRevision = revision;
            }
            long placementProofChangeVersion = _blockChangeVersion;
            long placementProofRootAttachment = _root.AttachmentVersion;
            if (resolveStyles)
            {
                BlockLayout.ValidateTableHeaderStyles(_root);
            }
            if (styleLayoutChanged)
            {
                invalidation |= UiChangeKind.Layout;
                _blockInvalidation |= UiChangeKind.Layout;
            }

            bool needsLayout = forceLayout || previousLayout is null || viewportChanged || styleLayoutChanged ||
                (invalidation & (UiChangeKind.Structure | UiChangeKind.InlineContent | UiChangeKind.LabelContent | UiChangeKind.Viewport | UiChangeKind.Layout | UiChangeKind.Unknown)) != 0;
            BlockLayoutResult candidate = previousLayout!;
            bool localLabelLayout = false;
            if (needsLayout)
            {
                BlockLayoutResult localLayout = previousLayout!;
                localLabelLayout = !forceLayout && !viewportChanged && !styleLayoutChanged &&
                    IsLocalLabelContentInvalidation(invalidation) && IsLocalLabelContentInvalidation(_blockInvalidation) &&
                    TryCalculateLocalLabelLayout(previousLayout!, revision, out localLayout);
                candidate = localLabelLayout ? localLayout : CalculateCandidateWithLayoutAdjustments();
                if (_modelRevision != revision)
                    throw new InvalidOperationException("The UI tree changed during layout preparation; the completed layout was retained and must be retried.");
                bool placementSnapshotStillCurrent = localLabelLayout &&
                    ReferenceEquals(candidate.Placements, previousLayout!.Placements) &&
                    _modelRevision == revision && _blockChangeVersion == placementProofChangeVersion &&
                    _root.AttachmentVersion == placementProofRootAttachment;
                if (placementSnapshotStillCurrent)
                    _candidateVisibleControls = previousVisibleControls;
                else
                {
                    CapturePlacementRollback(candidate);
                    ReplacePlacements(candidate);
                    RefreshVisibilityCandidate();
                }
            }
            RootMembershipIndex? membershipBeforeHover = GetRootMembershipIndex();
            bool offsetOnlyLayoutBeforeHover = !forceLayout && !needsInitialHostedStylePass &&
                previousLayout is not null && !viewportChanged && invalidation == UiChangeKind.Layout &&
                _blockInvalidation == UiChangeKind.Layout && !resolveStyles && !styleLayoutChanged &&
                !preparationsChanged && !_stateChanged && !_root.ResolveAllStyles && _root.HasParticipatingStyles &&
                _root.AttachmentVersion == initiatingRootAttachment &&
                membershipBeforeHover is not null &&
                _pendingStyleStateElements is not { Count: > 0 } &&
                _styleResolver.HasCurrentParticipatingSnapshot(_root,
                    _styleViewport?.Width ?? _viewport.Width, _styleViewport?.Height ?? _viewport.Height) &&
                previousLayout.HasOnlyScrollOffsetChangesFrom(candidate);
            if (offsetOnlyLayoutBeforeHover && _pendingStyleStateElements is null)
                _pendingStyleStateElements = new HashSet<UiElement>(ReferenceEqualityComparer.Instance);
            UiChangeKind invalidationBeforeHover = _blockInvalidation;
            long changeVersionBeforeHover = _blockChangeVersion;
            bool canAcknowledgeFirstHover = changeVersionBeforeHover == changeVersion &&
                (_blockInvalidation & ~invalidation) == UiChangeKind.None;
            if (RecomputeCandidateHover(candidate))
            {
                bool hoverStateChanged = _stateChanged;
                UiChangeKind invalidationAfterHover = _blockInvalidation;
                long changeVersionAfterHover = _blockChangeVersion;
                bool canResolveOffsetHoverState = offsetOnlyLayoutBeforeHover && canAcknowledgeFirstHover &&
                    invalidationBeforeHover == UiChangeKind.Layout && hoverStateChanged &&
                    _modelRevision == revision && _root.AttachmentVersion == initiatingRootAttachment &&
                    ReferenceEquals(GetRootMembershipIndex(), membershipBeforeHover) &&
                    changeVersionAfterHover != changeVersionBeforeHover &&
                    invalidationAfterHover == (invalidationBeforeHover | UiChangeKind.State) &&
                    _pendingStyleStateElements is { Count: > 0 };
                _stateChanged = false;
                bool hoverLayoutChanged = ResolveStyles("layout.style.first-hover", allowPendingStateChanges: true,
                    allowPendingLayoutChanges: canResolveOffsetHoverState);
                if (PrepareLayoutOwners() &&
                    !ReconcileChangedLayoutPreparationOwners(ref hoverLayoutChanged, ref revision, ref changeVersion, ref invalidation)) return;
                BlockLayout.ValidateTableHeaderStyles(_root);
                if (hoverLayoutChanged)
                {
                    candidate = CalculateCandidateWithLayoutAdjustments();
                    if (_modelRevision != revision)
                        throw new InvalidOperationException("The UI tree changed during layout preparation; the completed layout was retained and must be retried.");
                    CapturePlacementRollback(candidate);
                    ReplacePlacements(candidate);
                    RefreshVisibilityCandidate();
                    RecomputeCandidateHover(candidate);
                }
                else if (canAcknowledgeFirstHover && hoverStateChanged &&
                    (invalidationBeforeHover & UiChangeKind.State) == 0 &&
                    _blockChangeVersion != changeVersionBeforeHover &&
                    _blockInvalidation == (invalidationBeforeHover | UiChangeKind.State) &&
                    _modelRevision == revision && _blockChangeVersion == changeVersionAfterHover &&
                    _blockInvalidation == invalidationAfterHover && !_stateChanged)
                {
                    // The first-hover state notification is fully handled by this paint-only style resolve.
                    invalidation |= UiChangeKind.State;
                    changeVersion = changeVersionAfterHover;
                }
            }

            if (!ReconcileMouseButtonPressed()) return;
            EnsurePlacementsBelongToTree(_placements, CurrentTreeMembers());
            if (!ReconcileDetachedState(afterLayout: true, candidate: candidate)) { _modelDirty = true; _blockInvalidation |= UiChangeKind.Unknown; return; }
            if (_modelRevision != revision)
                throw new InvalidOperationException("The UI tree changed during layout; the completed layout was retained and must be retried.");
            if (_stateChanged)
            {
                _stateChanged = false;
                bool settledLayoutChanged = ResolveStyles("layout.style.state-settled", allowPendingStateChanges: true);
                if (PrepareLayoutOwners() &&
                    !ReconcileChangedLayoutPreparationOwners(ref settledLayoutChanged, ref revision, ref changeVersion, ref invalidation)) return;
                BlockLayout.ValidateTableHeaderStyles(_root);
                if (settledLayoutChanged)
                {
                    candidate = CalculateCandidateWithLayoutAdjustments();
                    if (_modelRevision != revision)
                        throw new InvalidOperationException("The UI tree changed during state-settled layout; the completed layout was retained and must be retried.");
                    CapturePlacementRollback(candidate);
                    ReplacePlacements(candidate);
                    RefreshVisibilityCandidate();
                }

                UiElement[] hoverElements = _elements;
                bool[] candidateHover = hoverElements.Select(element => element.IsHovered).ToArray();
                if (RecomputeCandidateHover(candidate))
                {
                    _stateChanged = false;
                    bool hoverLayoutChanged = ResolveStyles("layout.style.post-settle-hover", allowPendingStateChanges: true);
                    if (PrepareLayoutOwners() &&
                        !ReconcileChangedLayoutPreparationOwners(ref hoverLayoutChanged, ref revision, ref changeVersion, ref invalidation)) return;
                    BlockLayout.ValidateTableHeaderStyles(_root);
                    if (hoverLayoutChanged)
                    {
                        // Keep the retained candidate paired with the hover state it was laid out for.
                        for (int i = 0; i < hoverElements.Length; i++)
                            SetElementState(hoverElements[i], hovered: candidateHover[i]);
                        _stateChanged = false;
                        bool revertLayoutChanged = ResolveStyles("layout.style.revert", allowPendingStateChanges: true);
                        if (PrepareLayoutOwners() &&
                            !ReconcileChangedLayoutPreparationOwners(ref revertLayoutChanged, ref revision, ref changeVersion, ref invalidation)) return;
                        BlockLayout.ValidateTableHeaderStyles(_root);
                        RefreshVisibilityCandidate();
                        if (revertLayoutChanged)
                        {
                            candidate = CalculateCandidateWithLayoutAdjustments();
                            if (_modelRevision != revision)
                                throw new InvalidOperationException("The UI tree changed during state-revert layout; the completed layout was retained and must be retried.");
                            CapturePlacementRollback(candidate);
                            ReplacePlacements(candidate);
                            RefreshVisibilityCandidate();
                        }
                    }
                    _stateChanged = false;
                }

                if (!ReconcileMouseButtonPressed()) return;

                EnsurePlacementsBelongToTree(_placements, CurrentTreeMembers());
                if (!ReconcileDetachedState(afterLayout: true, candidate: candidate)) { _modelDirty = true; _blockInvalidation |= UiChangeKind.Unknown; return; }
                if (_stateChanged)
                    throw new InvalidOperationException("Control state did not settle after one shared-layout reconciliation pass; the completed layout was retained and must be retried.");
                if (_modelRevision != revision)
                    throw new InvalidOperationException("The UI tree changed during state reconciliation; the completed layout was retained and must be retried.");
                invalidation |= _blockInvalidation;
                changeVersion = _blockChangeVersion;
            }
            if (_activePhysicalPointerOwner is { } candidateOwner &&
                _activePhysicalPointerToken is { } candidateToken &&
                candidateOwner.OwnsPointerOperationToken(candidateToken) &&
                !candidateOwner.IsOwnedPointerOperationCandidateCurrent(candidateToken, candidate, this))
                CancelInput(reconciliation: true);
            if (_disposed) return;
            foreach (KeyValuePair<UiElement, long> participant in preparedLayoutOwners)
                EnsureLayoutPreparationOwnerIsCurrent(participant.Key, participant.Value);
            if (_prepareInline is not null) BlockLayout.ValidateInlineStyles(_root);
            candidateBeingPublished = candidate;
            HashSet<Control> committedVisibleControls = _candidateVisibleControls ?? CaptureVisibleControls();
            bool layoutAllowsTransitionReuse =
                (!needsLayout && ReferenceEquals(candidate, previousLayout)) || localLabelLayout || offsetOnlyLayoutBeforeHover;
            bool canSkipTransitionPublication = deferTransitionCapture &&
                _presentationTransitions.HasDeferredCapture && !_presentationTransitions.HasMaterializedDeferredCapture &&
                !_root.PresentationInputsUnsettled && !_presentationTransitions.HasActiveTransitions &&
                _blockChangeVersion == deferredStartChangeVersion && _modelRevision == deferredStartModelRevision &&
                _root.AttachmentVersion == initiatingRootAttachment && _viewport == viewport &&
                ReferenceEquals(_completedBlockLayout, previousLayout) &&
                ReferenceEquals(GetRootMembershipIndex(), deferredStartMembership) &&
                _blockInvalidation == deferredStartInvalidation && invalidation == deferredStartInvalidation &&
                !resolveStyles && !styleLayoutChanged && layoutAllowsTransitionReuse && !preparationsChanged &&
                !layoutPreparationsChanged && preparedLayoutOwners.Count == 0 &&
                stagedLayoutCandidateAdjustments is null && !_stateChanged &&
                _pendingStyleStateElements is not { Count: > 0 } && _inputOwner == InputOwner.None &&
                _activeControl is null && _activePhysicalPointerOwner is null && _activePhysicalPointerToken is null &&
                _dragDrop?.HasInputOperation != true && _dragDrop?.IsDispatchingTerminal != true;
            if (canSkipTransitionPublication)
                _ = _presentationTransitions.EndDeferredCapture();
            else
            {
                if (deferTransitionCapture)
                {
                    transitionBeforeValues = _presentationTransitions.GetOrMaterializeDeferredCapture()
                        ?? throw new InvalidOperationException("The deferred transition snapshot was not available for publication.");
                    transitionBeforeValues = _presentationTransitions.EndDeferredCapture() ?? transitionBeforeValues;
                }
                if (transitionBeforeValues is null)
                    throw new InvalidOperationException("The transition snapshot was not captured before style preparation.");
                _presentationTransitions.Commit(transitionBeforeValues, radiusTimestamp);
            }
            scrollChanges = candidate.CommitScrollState();
            _completedBlockLayout = candidate;
            _committedVisibleControls = committedVisibleControls;
            _root.PublishSharedLayout(candidate, _styleViewport ?? viewport);
            foreach (UiElement owner in preparedLayoutOwners.Keys) owner.AcceptPreparedLayout();
            _pendingLocalLabelChanges = null;
            completedFieldsPublished = true;
            if (!ReconcileMouseButtonPressed(afterLayoutPublication: true)) return;
            bool versionGuardPreventedClearing = _blockChangeVersion != changeVersion;
            if (!versionGuardPreventedClearing) _blockInvalidation &= ~invalidation;
            _modelDirty = _blockInvalidation != UiChangeKind.None || _stateChanged;
            UiBenchmarkTrace.LayoutCommitMarker(_traceIdentity,
                (int)_blockInvalidation, versionGuardPreventedClearing);
        }
        catch (LayoutPreparationDeferredException)
        {
            _ = _presentationTransitions.EndDeferredCapture();
            RestoreAbandonedLayoutAttempt(force: true);
            return;
        }
        catch (Exception error)
        {
            updateFailure = error;
            _ = _presentationTransitions.EndDeferredCapture();
            RestoreAbandonedLayoutAttempt(force: true);
            throw;
        }
        finally
        {
            _ = _presentationTransitions.EndDeferredCapture();
            Exception? cleanupFailure = null;
            if (!completedFieldsPublished)
            {
                foreach (UiElement owner in preparedLayoutOwners.Keys)
                {
                    try { owner.DiscardPreparedLayout(); }
                    catch (Exception error) { cleanupFailure = cleanupFailure is null ? error : new AggregateException(cleanupFailure, error); }
                }
            }
            try { RestoreAbandonedLayoutAttempt(force: false); }
            catch (Exception error) { cleanupFailure = cleanupFailure is null ? error : new AggregateException(cleanupFailure, error); }
            try { ClearStagedLayoutCandidateAdjustments(); }
            catch (Exception error) { cleanupFailure = cleanupFailure is null ? error : new AggregateException(cleanupFailure, error); }
            _candidateVisibleControls = null;
            _updating = false;
            ClearPendingLocalGeometryBatch();
            try { DrainHostedPointerCancellation(); }
            catch (Exception error) { cleanupFailure = cleanupFailure is null ? error : new AggregateException(cleanupFailure, error); }
            if (cleanupFailure is not null)
            {
                if (updateFailure is not null) throw new AggregateException(updateFailure, cleanupFailure);
                throw cleanupFailure;
            }

            if (updateFailure is null && completedFieldsPublished && scrollChanges is { Count: > 0 })
            {
                foreach ((ScrollViewport viewportElement, ScrollViewportChangedEventArgs args) in scrollChanges)
                {
                    if (_disposed || viewportElement.IsDisposed || viewportElement.OwnerThreadId != _ownerThreadId ||
                        !IsInRoot(viewportElement)) continue;
                    viewportElement.RaiseScrollChanged(args);
                }
            }
        }

        if (previousLayout is null) return;
        if (_completedBlockLayout is not { } publishedLayout) return;
        if (ReferenceEquals(previousLayout, publishedLayout)) return;
        if (!ReferenceEquals(publishedLayout, candidateBeingPublished)) return;
        if (_disposed || _root.AttachmentVersion != initiatingRootAttachment) return;
        if (!_pointerInside || _stateChanged) return;
        if ((_blockInvalidation & ~(UiChangeKind.Paint | UiChangeKind.Caret)) != UiChangeKind.None) return;
        if (resolvedPointerTarget is not { } resolvedTarget || resolvedPointerLayout is null) return;
        if (resolvedPointerX != _pointerX || resolvedPointerY != _pointerY) return;

        bool targetCameFromResolvedLayout = ReferenceEquals(resolvedPointerLayout, publishedLayout);
        UiElement? target = targetCameFromResolvedLayout
            ? resolvedTarget
            : FindHoverTarget(publishedLayout, _pointerX, _pointerY);

        if (target is null) return;
        if (targetCameFromResolvedLayout && target.AttachmentVersion != resolvedPointerTargetAttachment) return;
        if (!target.IsHovered || !IsCurrentHoverElement(target)) return;
        if (!previousLayout.TryGetDisplayBounds(target, out LayoutBox previousTargetBounds)) return;
        if (!publishedLayout.TryGetDisplayBounds(target, out LayoutBox publishedTargetBounds)) return;

        bool contentOriginChanged = previousTargetBounds.ContentBox.X != publishedTargetBounds.ContentBox.X ||
            previousTargetBounds.ContentBox.Y != publishedTargetBounds.ContentBox.Y;
        if (contentOriginChanged)
            ObserveResolvedPointerPosition(target, _pointerX, _pointerY, publishedTargetBounds.ContentBox, publishedLayout);
    }

    private BlockLayoutResult CalculateBlockLayout(LogicalBounds viewport,
        Func<DataGrid, double, bool>? completeDataGridLayout = null)
    {
        using var trace = UiBenchmarkTrace.Begin(_traceIdentity, "layout.block.calculate");
        long started = Stopwatch.GetTimestamp();
        try { return BlockLayout.Calculate(_root, viewport, _prepareText, _prepareInline, _measureText,
            _measureInlineMaxContent, _measureInlineIntrinsic, _prepareEditor, _prepareTextBox,
            completeDataGridLayout);
        }
        finally
        {
            _fullBlockCalculationCount++;
            _fullBlockCalculationTicks += Stopwatch.GetTimestamp() - started;
        }
    }

    private bool TryCalculateLocalLabelLayout(BlockLayoutResult previous, long revision, out BlockLayoutResult result)
    {
        result = previous;
        if (!IsLocalLabelContentInvalidation(_blockInvalidation) ||
            _pendingLocalLabelChanges is not { Count: > 0 } changes || _prepareText is null)
            return false;

        long started = Stopwatch.GetTimestamp();
        bool success = false;
        bool countAsFallback = true;
        try
        {
            long changeVersion = _pendingLocalLabelChangeVersion;
            int changeCount = changes.Count;
            var replacements = new Dictionary<Control, PreparedTextLayout>(changeCount, ReferenceEqualityComparer.Instance);
            foreach (PendingLocalLabelChange change in changes.Values)
            {
                Label label = change.Label;
                if (!IsLocalLabelPreparationCurrent(change, revision, changeVersion) || label.HasIcon)
                    return false;

                if (!previous.TryGetBounds(label, out LayoutBox oldBox) ||
                    oldBox.BorderBox.Width <= 0 || oldBox.BorderBox.Height <= 0 ||
                    oldBox.ContentBox.Width <= 0 || oldBox.ContentBox.Height <= 0 ||
                    !previous.TryGetPreparedText(label, out PreparedTextLayout oldText) || oldText.Lines.Count == 0)
                    return false;

                bool staticBlockPath = HasLocalLabelStaticBlockPath(label);
                bool autoWidthFlexLabelPath = !staticBlockPath && HasLocalLabelAutoWidthFlexPath(label);
                if (!staticBlockPath && !autoWidthFlexLabelPath) return false;
                if (autoWidthFlexLabelPath && oldText.Lines.Count != 1) return false;

                countAsFallback = false;
                if (autoWidthFlexLabelPath)
                {
                    if (_measureText is null) return false;
                    ContentMeasurementContext measurementContext = new(_prepareText, _measureText,
                        _measureInlineMaxContent, _measureInlineIntrinsic, _prepareTextBox, _prepareInline,
                        _prepareEditor, IsIntrinsicWidthRequest: true);
                    ContentMeasurement widths = label.MeasureContent(measurementContext, 0);
                    if (!IsLocalLabelPreparationCurrent(change, revision, changeVersion))
                        throw new InvalidOperationException("The UI tree changed during layout preparation; the completed layout was retained and must be retried.");
                    countAsFallback = true;
                    if (widths.MinContentWidth != oldBox.ContentBox.Width ||
                        widths.MaxContentWidth != oldBox.ContentBox.Width)
                        return false;
                }

                countAsFallback = false;
                PreparedTextLayout? prepared = label.PrepareLayoutContent(
                    new ContentMeasurementContext(_prepareText, _measureText, _measureInlineMaxContent, _measureInlineIntrinsic,
                        _prepareTextBox, _prepareInline, _prepareEditor),
                    oldBox.ContentBox.Width);
                if (!IsLocalLabelPreparationCurrent(change, revision, changeVersion))
                    throw new InvalidOperationException("The UI tree changed during layout preparation; the completed layout was retained and must be retried.");
                countAsFallback = true;
                if (prepared is null || !IsContainedLabelText(prepared, oldBox.ContentBox) ||
                    prepared.Lines.Count == 0 || prepared.Lines[0].Baseline != oldText.Lines[0].Baseline ||
                    autoWidthFlexLabelPath && (prepared.Lines.Count != 1 || prepared.Height != oldText.Height))
                    return false;

                replacements.Add(label, prepared);
            }

            result = previous.WithPreparedText(replacements);
            success = true;
            countAsFallback = false;
            _localLabelPrepareCount += changeCount;
            return true;
        }
        finally
        {
            _localLabelPrepareTicks += Stopwatch.GetTimestamp() - started;
            if (!success && countAsFallback) _localLabelFallbackCount++;
        }

    }

    private bool HasLocalLabelStaticBlockPath(Label label)
    {
        if (!HasPositivePixelDimension(label, LayoutProperties.Width) || !HasPositivePixelDimension(label, LayoutProperties.Height) ||
            !HasAutoConstraint(label, LayoutProperties.MinWidth) ||
            !HasAutoConstraint(label, LayoutProperties.MinHeight) ||
            !HasNoMaximum(label, LayoutProperties.MaxWidth) || !HasNoMaximum(label, LayoutProperties.MaxHeight))
            return false;

        for (UiElement? current = label; current is not null; current = current.Parent)
        {
            bool hostRoot = current is UiRoot;
            if (!hostRoot &&
                ((!ReferenceEquals(current, label) && current.GetType() != typeof(UiElement)) ||
                 !EffectiveEquals(current, LayoutProperties.Display, LayoutDisplay.Block) ||
                 !HasUnconstrainedDimension(current, LayoutProperties.Width) ||
                 !HasUnconstrainedDimension(current, LayoutProperties.Height) ||
                 !HasAutoConstraint(current, LayoutProperties.MinWidth) ||
                 !HasAutoConstraint(current, LayoutProperties.MinHeight) ||
                 !HasNoMaximum(current, LayoutProperties.MaxWidth) ||
                 !HasNoMaximum(current, LayoutProperties.MaxHeight)) ||
                !EffectiveEquals(current, LayoutProperties.Position, PositionMode.Static) ||
                !EffectiveEquals(current, LayoutProperties.OverflowX, OverflowMode.Visible) ||
                !EffectiveEquals(current, LayoutProperties.OverflowY, OverflowMode.Visible))
                return false;
            if (hostRoot) return true;
        }
        return false;
    }

    private bool HasLocalLabelAutoWidthFlexPath(Label label)
    {
        if (_measureText is null || label.HasCustomContentMeasurement || label.HasIcon ||
            label.InternalChildren.Count != 1 || label.InternalChildren[0] is not UiText ||
            !EffectiveEquals(label, LayoutProperties.Display, LayoutDisplay.Block) ||
            !HasPositivePixelDimension(label, LayoutProperties.Height) ||
            !HasAutoConstraint(label, LayoutProperties.Width) ||
            !HasAutoConstraint(label, LayoutProperties.FlexBasis) ||
            !EffectiveEquals(label, LayoutProperties.FlexGrow, 0d) ||
            !HasAutoConstraint(label, LayoutProperties.MinWidth) || !HasNoMaximum(label, LayoutProperties.MaxWidth) ||
            !HasAutoConstraint(label, LayoutProperties.MinHeight) || !HasNoMaximum(label, LayoutProperties.MaxHeight) ||
            !EffectiveEquals(label, StyleProperties.WhiteSpace, WhiteSpaceMode.Normal) ||
            !EffectiveEquals(label, StyleProperties.OverflowWrap, OverflowWrapMode.Normal) ||
            !EffectiveEquals(label, LayoutProperties.Position, PositionMode.Static))
            return false;

        if (label.Parent is not UiElement cell ||
            cell.InternalChildren.Count != 1 || !ReferenceEquals(cell.InternalChildren[0], label) ||
            cell.HasCustomContentMeasurement ||
            !EffectiveEquals(cell, LayoutProperties.Display, LayoutDisplay.Flex) ||
            !EffectiveEquals(cell, LayoutProperties.Direction, FlexDirection.Row) ||
            !EffectiveEquals(cell, LayoutProperties.Wrap, FlexWrap.NoWrap) ||
            !EffectiveEquals(cell, LayoutProperties.JustifyContent, FlexJustifyContent.FlexEnd) ||
            !HasPositivePixelDimension(cell, LayoutProperties.Width) ||
            !HasPositivePixelDimension(cell, LayoutProperties.Height) ||
            !cell.TryGetEffectiveStyle(LayoutProperties.MinWidth, out EffectiveStyle<LayoutLength> minimumWidth) ||
            minimumWidth.Value.Kind != LayoutLengthKind.Pixels || minimumWidth.Value.Value != 0 ||
            minimumWidth.Source.Origin == StyleOrigin.Initial ||
            !EffectiveEquals(cell, LayoutProperties.Position, PositionMode.Static))
            return false;

        for (UiElement? current = label; current is not null; current = current.Parent)
        {
            if (current.HasCustomContentMeasurement ||
                !EffectiveEquals(current, LayoutProperties.Position, PositionMode.Static)) return false;
            bool hostRoot = ReferenceEquals(current, _root);
            if (!hostRoot)
            {
                LayoutDisplay display = GetEffectiveOrInitial(current, LayoutProperties.Display);
                if (display is LayoutDisplay.Inline or LayoutDisplay.ListItem) return false;
            }
            if (current is ScrollViewport)
            {
                if (!EffectiveEquals(current, LayoutProperties.OverflowX, OverflowMode.Visible) ||
                    !EffectiveEquals(current, LayoutProperties.OverflowY, OverflowMode.Auto)) return false;
            }
            else if (!EffectiveEquals(current, LayoutProperties.OverflowX, OverflowMode.Visible) ||
                !EffectiveEquals(current, LayoutProperties.OverflowY, OverflowMode.Visible)) return false;
            if (hostRoot) return true;
        }
        return false;
    }

    private bool IsLocalLabelPreparationCurrent(PendingLocalLabelChange change, long revision, long changeVersion)
    {
        Label label = change.Label;
        UiText text = change.Text;
        if (_modelRevision != revision || _blockChangeVersion != changeVersion ||
            _pendingLocalLabelChangeVersion != changeVersion ||
            _pendingLocalLabelChanges is not { Count: > 0 })
            return false;

        if (label.IsDisposed || text.IsDisposed || label.IsDetaching || text.IsDetaching ||
            !label.IsAttached || label.OwnerThreadId != _ownerThreadId || text.OwnerThreadId != _ownerThreadId ||
            label.AttachmentVersion != change.LabelAttachment || text.AttachmentVersion != change.TextAttachment ||
            _root.AttachmentVersion != change.RootAttachment || !ReferenceEquals(text.Parent, label) ||
            label.InternalChildren.Count != 1 || !ReferenceEquals(label.InternalChildren[0], text))
            return false;

        return IsLocalLabelAncestorPathCurrent(label);
    }

    private static bool IsLocalLabelContentInvalidation(UiChangeKind invalidation) =>
        (invalidation & UiChangeKind.LabelContent) != 0 &&
        (invalidation & ~(UiChangeKind.LabelContent | UiChangeKind.Paint)) == UiChangeKind.None;

    private bool IsLocalLabelChangeTrackable(Label label, UiText text)
    {
        if (label.IsDisposed || text.IsDisposed || label.IsDetaching || text.IsDetaching ||
            !label.IsAttached || !text.OwnerThreadId.HasValue || !ReferenceEquals(text.Parent, label) ||
            label.InternalChildren.Count != 1 || !ReferenceEquals(label.InternalChildren[0], text) || label.HasIcon ||
            _completedBlockLayout is not { } layout || !layout.TryGetBounds(label, out LayoutBox box) ||
            box.BorderBox.Width <= 0 || box.BorderBox.Height <= 0 || box.ContentBox.Width <= 0 || box.ContentBox.Height <= 0 ||
            !layout.TryGetPreparedText(label, out PreparedTextLayout preparedText) || preparedText.Lines.Count == 0)
            return false;
        return (HasLocalLabelStaticBlockPath(label) || HasLocalLabelAutoWidthFlexPath(label)) &&
            IsLocalLabelAncestorPathCurrent(label);
    }

    private bool IsLocalLabelAncestorPathCurrent(Label label)
    {
        UiElement? current = label;
        while (current is not null)
        {
            if (current.IsDetaching || current.OwnerThreadId != _ownerThreadId)
                return false;
            if (ReferenceEquals(current, _root)) return true;
            current = current.Parent;
        }
        return false;
    }

    private static bool HasPositivePixelDimension(UiElement element, StyleProperty<LayoutLength> property)
    {
        LayoutLength value = GetEffectiveOrInitial(element, property);
        return value.Kind == LayoutLengthKind.Pixels && value.Value > 0;
    }

    private static bool HasAutoConstraint(UiElement element, StyleProperty<LayoutLength> property) =>
        GetEffectiveOrInitial(element, property).IsAuto;

    private static bool HasNoMaximum(UiElement element, StyleProperty<LayoutLength> property) =>
        GetEffectiveOrInitial(element, property).Kind == LayoutLengthKind.None;

    private static bool HasUnconstrainedDimension(UiElement element, StyleProperty<LayoutLength> property) =>
        GetEffectiveOrInitial(element, property).Kind is LayoutLengthKind.Auto or LayoutLengthKind.Pixels or LayoutLengthKind.Percentage or
            LayoutLengthKind.Em or LayoutLengthKind.Rem;

    private static bool EffectiveEquals<T>(UiElement element, StyleProperty<T> property, T expected) =>
        EqualityComparer<T>.Default.Equals(GetEffectiveOrInitial(element, property), expected);

    private static T GetEffectiveOrInitial<T>(UiElement element, StyleProperty<T> property) =>
        element.TryGetEffectiveStyle(property, out EffectiveStyle<T> value) ? value.Value : property.InitialValue;

    private static bool IsContainedLabelText(PreparedTextLayout text, LogicalBounds content)
    {
        if (!double.IsFinite(text.Height) || text.Height > content.Height || text.Width > content.Width) return false;
        foreach (PreparedTextLine line in text.Lines)
        {
            if (!double.IsFinite(line.Baseline) || line.Baseline < 0 || line.Baseline > content.Height)
                return false;
            double x = 0;
            foreach (PreparedGlyph glyph in line.Glyphs)
            {
                double right = x + glyph.XOffset + glyph.XAdvance;
                if (!double.IsFinite(right) || right > content.Width) return false;
                x += glyph.XAdvance;
            }
        }
        return true;
    }

    private void ReplacePlacements(BlockLayoutResult candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        var placements = candidate.Placements;
        var placedControls = ValidatePlacements(placements);
        EnsurePlacementsBelongToTree(placements, CurrentTreeMembers());
        _placementReplacementCount++;
        _placements = placements;
        _blockPlacementMembers = placedControls;
    }

    private void RefreshTree()
    {
        _rootMembershipIndex = null;
        long rootAttachment = _root.AttachmentVersion;
        UiElement[] previousElements = _elements;
        var elements = new List<UiElement>();
        var controls = new List<Control>();
        var pendingInputOwners = new List<(UiElement Owner, long Attachment)>();
        var layoutPreparationOwners = new List<UiElement>();
        Walk(_root, elements, controls, pendingInputOwners, layoutPreparationOwners);
        var nextElements = elements.ToArray();
        var nextControls = controls.ToArray();
        var nextPendingInputOwners = pendingInputOwners.ToArray();
        var nextLayoutPreparationOwners = layoutPreparationOwners.ToArray();
        var nextMembership = new RootMembershipIndex(nextElements, nextControls, nextPendingInputOwners,
            nextLayoutPreparationOwners, rootAttachment);
        _elements = nextElements;
        _controls = nextControls;
        foreach (UiElement removed in previousElements)
            if (!nextMembership.Members.Contains(removed))
            {
                ClearPendingFocusRepairForOwner(removed);
                removed.UnbindInputCoordinator(this, removed.AttachmentVersion);
            }
        foreach (UiElement element in _elements) element.BindInputCoordinator(this);
        if (_root.AttachmentVersion == rootAttachment)
        {
            _pendingInputOwners = nextMembership.PendingInputOwners;
            _rootMembershipIndex = nextMembership;
        }
    }

    private RootMembershipIndex? GetRootMembershipIndex()
    {
        if (_rootMembershipIndex is { } current && current.RootAttachment == _root.AttachmentVersion &&
            ReferenceEquals(current.Elements, _elements) && ReferenceEquals(current.Controls, _controls)) return current;
        return null;
    }

    private IReadOnlySet<UiElement> CurrentTreeMembers() =>
        GetRootMembershipIndex()?.Members ?? new HashSet<UiElement>(_controls, ReferenceEqualityComparer.Instance);

    internal bool ContainsCurrentElement(UiElement element) =>
        GetRootMembershipIndex()?.Members.Contains(element) ?? _elements.Contains(element, ReferenceEqualityComparer.Instance);

    private bool ContainsCurrentControl(Control control) =>
        GetRootMembershipIndex()?.Members.Contains(control) ?? _controls.Contains(control, ReferenceEqualityComparer.Instance);

    private bool ApplyLayout(LogicalBounds viewport, Func<LogicalBounds, IReadOnlyList<ControlPlacement>> layout, ref RootControlMembership membership)
    {
        using var trace = UiBenchmarkTrace.Begin(_traceIdentity, "layout.apply");
        IReadOnlyList<ControlPlacement> computed = layout(viewport)
            ?? throw new InvalidOperationException("Control layout returned null.");
        ControlPlacement[] candidate = computed.ToArray();
        ThrowIfDisposed();
        RefreshTree();
        if (!ReconcileDetachedState()) return false;
        ThrowIfDisposed();
        if (_modelDirty || _stateChanged)
        {
            _stateChanged = false;
            ResolveStyles();
            ThrowIfDisposed();
            RefreshTree();
        }
        ValidatePlacements(candidate);
        EnsurePlacementsBelongToTree(candidate, membership.GetMembers(_controls));
        if (candidate.Length != _controls.Length)
            throw new ArgumentException("Layout must return one placement for every Control in the UI root.", nameof(layout));
        _manualPlacements.Clear();
        _manualPlacements.AddRange(candidate);
        RefreshVisibilityCandidate();
        return true;
    }

    private bool RetireInvalidMenuTargetBeforeReconcile(bool afterLayout)
    {
        MenuSuspensionAssociation? association = _menuSuspensionAssociation;
        if (association is null) return true;
        MenuSuspension receipt = association.Receipt;
        Button header = association.Header;
        if (!receipt.WasSuspended) return true;
        if (!ReferenceEquals(receipt.Original.Focus, header)) return true;
        bool receiptCurrent = ReferenceEquals(receipt.Coordinator, this) && receipt.OperationSerial == _menuOperationSerial &&
            ReferenceEquals(_focusedControl, header) && ReferenceEquals(receipt.LastOwnedState.Focus, header) &&
            IsMenuInputStateCurrent(receipt.LastOwnedState);
        if (!receiptCurrent)
        {
            ClearMenuSuspension(receipt);
            return false;
        }

        bool invalid = header.IsDisposed || header.AttachmentVersion != receipt.Original.FocusAttachment ||
            !_controls.Contains(header, ReferenceEqualityComparer.Instance) || !IsInRoot(header) || !IsEnabled(header) ||
            HasDisabledControlAncestor(header) || TabView.TryGetHiddenPageOwner(this, header, out _);
        if (!invalid && afterLayout)
            invalid = !HasPlacement(header) || _candidateVisibleControls is { } visible && !visible.Contains(header);
        if (!invalid) return true;

        _menuSuspensionAssociation = null;
        MenuHeaderReconcileRetirement retirement = association.Retire(receipt);
        if (retirement.Completion != MenuInputCompletion.Completed || !IsMenuInputStateCurrent(receipt.LastOwnedState)) return false;
        MenuInputCompletion resumed = ResumeMenuSuspensionForOwnedRetirement(receipt, retirement.KeyboardFocused,
            out MenuInputState completed);
        return (resumed is MenuInputCompletion.Completed or MenuInputCompletion.CompletedWithoutTarget) &&
            IsMenuInputStateCurrent(completed);
    }

    internal static bool HasDisabledControlAncestor(UiNode node)
    {
        for (UiNode? current = node.Parent; current is not null; current = current.Parent)
            if (current is Control control && (control.IsDisposed || !control.IsEnabled)) return true;
        return false;
    }

    private static void Walk(UiNode node, List<UiElement> elements, List<Control> controls,
        List<(UiElement Owner, long Attachment)> pendingInputOwners, List<UiElement> layoutPreparationOwners)
    {
        if (node is UiElement element)
        {
            elements.Add(element);
            if (element is Control control) controls.Add(control);
            if (element.ParticipatesInPendingInputProcessing)
                pendingInputOwners.Add((element, element.AttachmentVersion));
            if (element.ParticipatesInLayoutPreparation) layoutPreparationOwners.Add(element);
        }
        foreach (var child in node.InternalChildren)
            Walk(child, elements, controls, pendingInputOwners, layoutPreparationOwners);
    }

    internal bool CapturePendingFocusRepair(UiElement owner, object operation, Control source,
        long sourceAttachment, bool supersedeCurrent = false)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(source);
        MenuInputState authority = CaptureMenuInputState();
        if (_disposed || owner.IsDisposed || owner.OwnerThreadId != _ownerThreadId ||
            owner.AttachmentVersion == 0 || !IsInRoot(owner) || !_elements.Contains(owner, ReferenceEqualityComparer.Instance) ||
            !ReferenceEquals(_focusedControl, source) || _focusedAttachmentVersion != sourceAttachment ||
            !ReferenceEquals(authority.Focus, source) || authority.FocusAttachment != sourceAttachment) return false;

        if (_pendingFocusRepair is { } existing)
        {
            if (ReferenceEquals(existing.Owner, owner) && ReferenceEquals(existing.Operation, operation)) return true;
            if (IsCurrentPendingFocusRepair(existing) && !supersedeCurrent) return false;
            existing.Owner.ClearFocusReconciliationOperation(existing.Operation);
            if (ReferenceEquals(_pendingFocusRepair, existing)) _pendingFocusRepair = null;
        }
        _pendingFocusRepair = new(owner, owner.AttachmentVersion, operation, source, sourceAttachment, authority);
        return true;
    }

    internal void EndPendingFocusRepair(UiElement owner, object operation)
    {
        if (_pendingFocusRepair is { } current && ReferenceEquals(current.Owner, owner) &&
            ReferenceEquals(current.Operation, operation)) _pendingFocusRepair = null;
    }

    private void ClearPendingFocusRepairForOwner(UiElement owner)
    {
        if (_pendingFocusRepair is not { } current || !ReferenceEquals(current.Owner, owner)) return;
        if (ReferenceEquals(_pendingFocusRepair, current)) _pendingFocusRepair = null;
        owner.ClearFocusReconciliationOperation(current.Operation);
    }

    private bool HasPendingFocusRepairFor(UiElement owner) =>
        _pendingFocusRepair is { } current && ReferenceEquals(current.Owner, owner) &&
        IsCurrentPendingFocusRepair(current);

    private bool IsCurrentPendingFocusRepair(PendingFocusRepair obligation) =>
        !_disposed && !obligation.Owner.IsDisposed && obligation.Owner.AttachmentVersion == obligation.OwnerAttachment &&
        obligation.Owner.OwnerThreadId == _ownerThreadId && IsInRoot(obligation.Owner) &&
        _elements.Contains(obligation.Owner, ReferenceEqualityComparer.Instance) &&
        ReferenceEquals(_focusedControl, obligation.Source) && _focusedAttachmentVersion == obligation.SourceAttachment &&
        ReferenceEquals(obligation.Authority.Focus, obligation.Source) &&
        obligation.Authority.FocusAttachment == obligation.SourceAttachment && IsMenuInputStateCurrent(obligation.Authority) &&
        obligation.Owner.IsFocusReconciliationOperationCurrent(obligation.Operation);

    private bool ReconcileFocusStage(FocusReconciliationStage stage, out bool preserveExactFocus,
        bool afterLayout = false)
    {
        preserveExactFocus = false;
        if (_disposed || _pendingFocusRepair is not { } obligation) return !_disposed;
        if (!IsCurrentPendingFocusRepair(obligation))
        {
            EndPendingFocusRepair(obligation.Owner, obligation.Operation);
            return false;
        }
        FocusReconciliationResult result = obligation.Owner.ReconcileFocus(stage, this,
            obligation.Operation, afterLayout);
        if (result == FocusReconciliationResult.Superseded) return false;
        if (result == FocusReconciliationResult.PreserveExactFocus)
        {
            if (!ReferenceEquals(_pendingFocusRepair, obligation) ||
                !IsCurrentPendingFocusRepair(obligation) ||
                !ReferenceEquals(_focusedControl, obligation.Source) ||
                _focusedAttachmentVersion != obligation.SourceAttachment)
                return false;
            preserveExactFocus = true;
        }
        if (ReferenceEquals(_pendingFocusRepair, obligation) &&
            !obligation.Owner.IsFocusReconciliationOperationCurrent(obligation.Operation))
            _pendingFocusRepair = null;
        return !_disposed;
    }

    private UiElement? ResolveFocusReconciliationOwner(Control? source, long sourceAttachment,
        MenuInputState authority)
    {
        if (source is null || !ReferenceEquals(_focusedControl, source) ||
            _focusedAttachmentVersion != sourceAttachment || authority.Focus != source ||
            authority.FocusAttachment != sourceAttachment || !IsMenuInputStateCurrent(authority)) return null;
        UiElement? logicalOwner = _logicalFocusOwner is { IsDisposed: false } focusOwner &&
            focusOwner.OwnerThreadId == _ownerThreadId && IsInRoot(focusOwner) &&
            _elements.Contains(focusOwner, ReferenceEqualityComparer.Instance) ? focusOwner : null;
        if (source.IsDisposed) return logicalOwner;

        UiElement? fallbackOwner = logicalOwner;
        for (UiNode? node = source; node is not null; node = node.Parent)
        {
            if (node is not UiElement candidate || candidate.IsDisposed ||
                !candidate.OwnsFocusReconciliationSource(source)) continue;
            fallbackOwner = candidate;
        }
        return fallbackOwner;
    }

    private bool ReconcileOrdinaryFocusIntent(UiElement? owner, Control? source, long sourceAttachment,
        bool afterLayout, bool inputCancellationCompleted, out bool preserveExactFocus)
    {
        preserveExactFocus = false;
        if (owner is null || source is null) return true;
        if (_disposed || owner.IsDisposed || !ReferenceEquals(_focusedControl, source) ||
            _focusedAttachmentVersion != sourceAttachment || !IsInRoot(owner) ||
            !_elements.Contains(owner, ReferenceEqualityComparer.Instance)) return false;
        MenuInputState authority = CaptureMenuInputState();
        FocusReconciliationResult result = owner.ReconcileOrdinaryFocusIntent(this, source,
            sourceAttachment, authority, afterLayout, inputCancellationCompleted);
        if (result == FocusReconciliationResult.Superseded) return false;
        if (result == FocusReconciliationResult.PreserveExactFocus)
        {
            if (!ReferenceEquals(_focusedControl, source) || _focusedAttachmentVersion != sourceAttachment ||
                !IsMenuInputStateCurrent(authority)) return false;
            preserveExactFocus = true;
        }
        return !_disposed;
    }

    private bool ReconcileDetachedState(bool afterLayout = false, BlockLayoutResult? candidate = null)
    {
        if (_pendingFocusRepair is { } pendingFocusRepair && !IsCurrentPendingFocusRepair(pendingFocusRepair))
        {
            EndPendingFocusRepair(pendingFocusRepair.Owner, pendingFocusRepair.Operation);
            if (_disposed) return false;
        }
        Control? sourceAtStart = _focusedControl;
        long sourceAttachmentAtStart = _focusedAttachmentVersion;
        MenuInputState sourceAuthority = CaptureMenuInputState();
        UiElement? ordinaryOwner = ResolveFocusReconciliationOwner(sourceAtStart, sourceAttachmentAtStart, sourceAuthority);
        UiElement? pendingOwnerAtStart = _pendingFocusRepair?.Owner;
        if (ordinaryOwner is not null && sourceAtStart is not null &&
            !HasPendingFocusRepairFor(ordinaryOwner) &&
            ordinaryOwner.PrepareOrdinaryFocusIntent(this, sourceAtStart, sourceAttachmentAtStart, sourceAuthority) ==
                FocusReconciliationResult.Superseded) return false;
        bool ordinaryCancellationCompleted = false;
        if (!RetireInvalidMenuTargetBeforeReconcile(afterLayout)) return false;
        UiElement? lifecycleOwner = _activePhysicalPointerOwner;
        object? lifecycleToken = _activePhysicalPointerToken;
        if (lifecycleOwner is not null && lifecycleToken is not null)
        {
            bool lifecycleOwnership = lifecycleOwner.OwnsPointerOperationLifecycleToken(lifecycleToken);
            bool ordinaryOwnership = lifecycleOwnership || lifecycleOwner.OwnsPointerOperationToken(lifecycleToken);
            if (ordinaryOwnership && !lifecycleOwner.ReconcileOwnedPointerOperation(lifecycleToken, candidate,
                afterLayout, validatePointerOwnerGeometry: candidate is not null || !_updating, root: this))
            {
                long modelRevisionBeforeCancellation = _modelRevision;
                if (!CancelAndContinueFocusReconciliation(ordinaryOwner, sourceAtStart,
                    sourceAttachmentAtStart, ref ordinaryCancellationCompleted)) return false;
                if (_disposed || lifecycleOwnership && (_activePhysicalPointerOwner is not null ||
                    _activePhysicalPointerToken is not null || _inputOwner != InputOwner.None) ||
                    !lifecycleOwnership && ReferenceEquals(_activePhysicalPointerOwner, lifecycleOwner) &&
                    ReferenceEquals(_activePhysicalPointerToken, lifecycleToken)) return false;
                if (candidate is not null && _modelRevision != modelRevisionBeforeCancellation) return false;
            }
        }
        if (_activeControl is not null &&
            !(_activePhysicalPointerOwner is { } currentPointerOwner &&
              _activePhysicalPointerToken is { } currentPointerToken &&
              currentPointerOwner.OwnsPointerOperationToken(currentPointerToken)) &&
            (_activeDisableRevisionStamp is { IsCurrent: false } ||
            !IsCurrentOrdinaryPressTarget(_activeControl, _activeAttachmentVersion, _activeDisableRevisionStamp) ||
            _activeInputPressIdentity is long activePressIdentity && !CanContinueOwnedInputPress(_activeControl, activePressIdentity)))
        {
            if (!CancelAndContinueFocusReconciliation(ordinaryOwner, sourceAtStart,
                sourceAttachmentAtStart, ref ordinaryCancellationCompleted)) return false;
            if (_disposed) return true;
        }
        bool preserveExactFocus = false;
        if (!_disposed && _focusedControl is { IsDisposed: false } focusedHeader &&
            focusedHeader.AttachmentVersion == _focusedAttachmentVersion &&
            ResolvePublicHitOwner(focusedHeader) is { } focusedHeaderOwner)
        {
            bool FocusedHeaderCurrent() => !_disposed && ReferenceEquals(_focusedControl, focusedHeader) &&
                !focusedHeader.IsDisposed && focusedHeader.AttachmentVersion == _focusedAttachmentVersion;
            if (!NotifyFocusTargetChanged(null, focusedHeaderOwner, focusedHeader, replace: true,
                current: FocusedHeaderCurrent)) return false;
        }
        if (!ReconcileFocusStage(FocusReconciliationStage.ReconcileBeforeRetirement, out bool preservePendingFocus, afterLayout)) return false;
        preserveExactFocus |= preservePendingFocus;
        bool preserveOrdinaryFocus = false;
        if (!ReferenceEquals(pendingOwnerAtStart, ordinaryOwner) && !HasPendingFocusRepairFor(ordinaryOwner!) &&
            !ReconcileOrdinaryFocusIntent(ordinaryOwner, sourceAtStart, sourceAttachmentAtStart,
                afterLayout, ordinaryCancellationCompleted, out preserveOrdinaryFocus)) return false;
        preserveExactFocus |= preserveOrdinaryFocus;
        if (!preserveExactFocus && _focusedControl is { } focused &&
            (focused.AttachmentVersion != _focusedAttachmentVersion ||
             !_controls.Contains(focused, ReferenceEqualityComparer.Instance) || !IsEnabled(focused) || !HasPlacement(focused) ||
             afterLayout && !focused.IsKeyboardFocusEligible(this, candidate)))
        {
            bool preserveHiddenEditorDraft = !focused.IsDisposed && !focused.IsDetaching && focused.AttachmentVersion == _focusedAttachmentVersion &&
                focused.IsAttached && ContainsCurrentControl(focused) && IsInRoot(focused) && IsEnabled(focused) &&
                !HasPlacement(focused) && !IsDisplayParticipant(focused);
            SetFocusedControl(null, preserveHiddenEditorDraft
                ? NumericFocusDisposition.Preserve : NumericFocusDisposition.Cancel);
        }
        if (afterLayout && !ReconcileFocusStage(FocusReconciliationStage.PublishAfterPlacement, out _, afterLayout)) return false;
        return true;
    }

    internal bool HasActiveTabPageTransferGesture(TabView first, TabView second)
    {
        VerifyOwnerThread();
        if (_disposed || first.IsDisposed || second.IsDisposed || first.OwnerThreadId != _ownerThreadId ||
            second.OwnerThreadId != _ownerThreadId || !IsInRoot(first) || !IsInRoot(second)) return true;
        bool Affected(UiNode? node) => node is not null && (IsWithin(first, node) || IsWithin(second, node));
        if (Affected(_activePhysicalPointerOwner))
            return true;
        if (_dragDrop?.HasInputOperation == true) return true;
        if (_inputOwner == InputOwner.None) return false;
        return _activeControl is { } activeControl &&
            (activeControl.IsDisposed || IsWithin(first, activeControl) || IsWithin(second, activeControl)) ||
            _activeButton is { } activeButton &&
            (activeButton.IsDisposed || IsWithin(first, activeButton) || IsWithin(second, activeButton));
    }

    internal bool AreTabViewDockEndpointsEligible(TabView first, TabView second)
    {
        VerifyOwnerThread();
        bool Eligible(TabView tabs) => !_disposed && !tabs.IsDisposed && !tabs.IsDetaching && !tabs.IsInDisposeDrain &&
            !tabs.HasDetachingNodeInSubtree() && tabs.IsEnabled && tabs.OwnerThreadId == _ownerThreadId &&
            IsInRoot(tabs) && _elements.Contains(tabs, ReferenceEqualityComparer.Instance) &&
            !HasDisabledControlAncestor(tabs);
        return Eligible(first) && Eligible(second) && UiNode.ShareAttachedInstanceScope(first, second);
    }

    internal void CancelOwnedPhysicalInputIfAffected(UiNode first, UiNode? second)
    {
        if (_disposed) return;
        VerifyOwnerThread();
        bool Affected(UiNode? node) => node is not null &&
            (IsWithin(first, node) || second is not null && IsWithin(second, node));
        if (Affected(_activePhysicalPointerOwner))
            CancelInput();
    }

    private static bool IsWithin(UiNode ancestor, UiNode node)
    {
        for (UiNode? current = node; current is not null; current = current.Parent)
            if (ReferenceEquals(current, ancestor)) return true;
        return false;
    }

    private bool CancelAndContinueFocusReconciliation(UiElement? ordinaryOwner, Control? source,
        long sourceAttachment, ref bool ordinaryCancellationCompleted)
    {
        if (!PrepareInputCancellation()) return false;
        FocusInputCancellationResult result = CancelInputForFocusReconciliation(
            () => CancelInputCore(reconciliation: true));
        if (result == FocusInputCancellationResult.Superseded) return false;
        if (result == FocusInputCancellationResult.Completed)
        {
            ordinaryCancellationCompleted = ordinaryOwner is not null;
            return !_disposed;
        }
        if (ordinaryOwner is not null && source is not null &&
            ReferenceEquals(_focusedControl, source) && _focusedAttachmentVersion == sourceAttachment)
        {
            result = CancelInputForOrdinaryFocusIntent(ordinaryOwner, source, sourceAttachment,
                () => CancelInputCore(reconciliation: true));
            if (result == FocusInputCancellationResult.Superseded) return false;
            if (result == FocusInputCancellationResult.Completed)
            {
                ordinaryCancellationCompleted = true;
                return !_disposed;
            }
        }
        if (result == FocusInputCancellationResult.NotApplicable)
        {
            CancelInputCore(reconciliation: true);
            ordinaryCancellationCompleted = ordinaryOwner is not null;
        }
        return !_disposed;
    }

    private FocusInputCancellationResult CancelInputForOrdinaryFocusIntent(UiElement owner, Control source,
        long sourceAttachment, Action cancelInput)
    {
        MenuInputState before = CaptureMenuInputState();
        if (!ReferenceEquals(_focusedControl, source) || _focusedAttachmentVersion != sourceAttachment ||
            !ReferenceEquals(before.Focus, source) || before.FocusAttachment != sourceAttachment)
            return FocusInputCancellationResult.Superseded;
        bool invoked = false;
        FocusInputCancellationResult result = owner.CancelInputForOrdinaryFocusIntent(this, source,
            sourceAttachment, () => { invoked = true; cancelInput(); });
        if (result != FocusInputCancellationResult.Completed) return result;
        if (!invoked || _disposed) return FocusInputCancellationResult.Superseded;
        MenuInputState after = CaptureMenuInputState();
        long expectedInteraction = unchecked(before.InteractionGeneration +
            (before.InputOwnerValue == (int)InputOwner.None ? 0 : 1));
        MenuInputState expected = before with
        {
            InputRevision = unchecked(before.InputRevision + 1),
            InteractionGeneration = expectedInteraction,
            InputOwnerValue = (int)InputOwner.None,
            ActiveControl = null,
            ActiveAttachment = 0
        };
        return after == expected && ReferenceEquals(_focusedControl, source) &&
            _focusedAttachmentVersion == sourceAttachment
            ? FocusInputCancellationResult.Completed : FocusInputCancellationResult.Superseded;
    }

    private FocusInputCancellationResult CancelInputForFocusReconciliation(Action cancelInput)
    {
        if (_pendingFocusRepair is not { } obligation || !IsCurrentPendingFocusRepair(obligation))
            return FocusInputCancellationResult.NotApplicable;
        MenuInputState before = CaptureMenuInputState();
        if (before != obligation.Authority) return FocusInputCancellationResult.Superseded;
        bool invoked = false;
        FocusInputCancellationResult result = obligation.Owner.CancelInputForFocusReconciliation(this,
            obligation.Operation, () => { invoked = true; cancelInput(); });
        if (result != FocusInputCancellationResult.Completed) return result;
        if (!invoked || _disposed) return FocusInputCancellationResult.Superseded;

        MenuInputState after = CaptureMenuInputState();
        long expectedInteraction = unchecked(before.InteractionGeneration +
            (before.InputOwnerValue == (int)InputOwner.None ? 0 : 1));
        MenuInputState expected = before with
        {
            InputRevision = unchecked(before.InputRevision + 1),
            InteractionGeneration = expectedInteraction,
            InputOwnerValue = (int)InputOwner.None,
            ActiveControl = null,
            ActiveAttachment = 0
        };
        if (after != expected || !ReferenceEquals(_focusedControl, obligation.Source) ||
            _focusedAttachmentVersion != obligation.SourceAttachment) return FocusInputCancellationResult.Superseded;
        if (obligation.Owner.IsFocusReconciliationOperationCurrent(obligation.Operation))
            _pendingFocusRepair = obligation with { Authority = after };
        else EndPendingFocusRepair(obligation.Owner, obligation.Operation);
        return FocusInputCancellationResult.Completed;
    }

    private bool TryGetTabHeaderOwner(Control control, out TabView? owner, out int index)
    {
        if (TabView.TryGetOwnedHeaderIndex(control, out TabView tab, out index) &&
            _elements.Contains(tab, ReferenceEqualityComparer.Instance))
        { owner = tab; return true; }
        owner = null;
        index = -1;
        return false;
    }

    internal bool IsTabViewTransferEndpointEligible(UiNode node) => !_disposed && !node.IsDisposed &&
        node.OwnerThreadId == _ownerThreadId && IsInRoot(node) && TypeAheadAncestorsEligible(node);

    private static bool NotifyFocusTargetChanged(UiElement? previousOwner, UiElement? nextOwner,
        Control? target, bool replace, Func<bool> current)
    {
        if (!current()) return false;
        if (ReferenceEquals(previousOwner, nextOwner))
        {
            if (nextOwner is { IsDisposed: false }) nextOwner.NotifyFocusTargetChanged(target, replace);
            return current();
        }
        if (previousOwner is { IsDisposed: false })
        {
            previousOwner.NotifyFocusTargetChanged(null, replace: true);
            if (!current()) return false;
        }
        if (nextOwner is { IsDisposed: false })
        {
            nextOwner.NotifyFocusTargetChanged(target, replace);
            if (!current()) return false;
        }
        return current();
    }

    internal bool HasPlacement(Control control)
    {
        if (!IsVisibleForInput(control)) return false;
        if (_blockPlacementMembers is not null) return _blockPlacementMembers.Contains(control);
        foreach (var placement in _placements)
            if (ReferenceEquals(placement.Control, control)) return true;
        return false;
    }

    internal long InputFocusRevision => _keyboardFocusRevision;
    internal bool CanApplyImmediateInputFocus => !_disposed && !_updating && !_modelDirty && _hasViewport;
    internal bool CanProcessInputReveal => !_disposed && !_updating && !_modelDirty && !_stateChanged &&
        _usesBlockLayout && _completedBlockLayout is not null;

    internal bool IsInputFocusTargetEligible(UiElement owner, Control target) =>
        IsInputFocusOwnerEligible(owner) &&
        !target.IsDisposed && _controls.Contains(target, ReferenceEqualityComparer.Instance) && IsInRoot(target) &&
        IsEnabled(target) && !TabView.TryGetHiddenPageOwner(this, target, out _);

    internal bool HasInputFocusPlacement(Control target) => !_disposed && HasPlacement(target);
    internal bool IsInputFocusTarget(Control target) => !_disposed && ReferenceEquals(_focusedControl, target);

    internal bool TryApplyInputOwnerFocus(Control target, Func<bool> ownerIntentCurrent)
    {
        if (_disposed || !ownerIntentCurrent() || !target.IsAttached || !IsInRoot(target) ||
            !_controls.Contains(target, ReferenceEqualityComparer.Instance) || !IsEnabled(target) || !HasPlacement(target)) return false;
        long attachment = target.AttachmentVersion;
        bool Current() => !_disposed && !target.IsDisposed && target.AttachmentVersion == attachment &&
            _controls.Contains(target, ReferenceEqualityComparer.Instance) && IsInRoot(target) && IsEnabled(target) &&
            HasPlacement(target) && ownerIntentCurrent();
        return SetFocusedControl(target, targetAuthority: Current);
    }

    internal bool HasCompletedInputPlacement(Control target) =>
        !_disposed && _completedBlockLayout is { } layout && layout.TryGetDisplayBounds(target, out _);

    internal bool TryGetScrollBarGeometry(ScrollBar bar, out ScrollBar.PointerGeometry geometry)
    {
        geometry = default;
        return _completedBlockLayout is { } layout && TryGetScrollBarGeometry(bar, layout, out geometry);
    }

    internal bool TryGetScrollBarGeometry(ScrollBar bar, BlockLayoutResult? layout, out ScrollBar.PointerGeometry geometry)
    {
        geometry = default;
        layout ??= _completedBlockLayout;
        if (!_usesBlockLayout || bar.IsDisposed || layout is null ||
            !IsInRoot(bar) || !ContainsCurrentControl(bar) || !HasPlacement(bar)) return false;

        ScrollViewport viewport = bar.Viewport;
        if (!viewport.IsScrollInputEnabled(this) || !IsInRoot(viewport) ||
            !ContainsCurrentElement(viewport) ||
            !layout.TryGetDisplayBounds(bar, out LayoutBox barBox) ||
            !layout.TryGetProjectedClip(bar, out LogicalBounds projectedBarClip) ||
            !TryGetSourceBoundsForOwner(bar, projectedBarClip, out LogicalBounds barClip, layout) ||
            !layout.TryGetDisplayBounds(viewport, out LayoutBox viewportBox) ||
            !layout.TryGetProjectedClip(viewport, out LogicalBounds projectedViewportClip) ||
            !TryGetSourceBoundsForOwner(viewport, projectedViewportClip, out LogicalBounds viewportClip, layout) ||
            !layout.TryGetScrollState(viewport, out var scrollState)) return false;

        return bar.TryCreatePointerGeometry(viewport, barBox.ContentBox, barClip, viewportBox.ContentBox, viewportClip,
            scrollState.ExtentX, scrollState.ExtentY, scrollState.Width, scrollState.Height,
            scrollState.ModeX, scrollState.ModeY, out geometry);
    }

    private HashSet<UiElement> GetHoveredElementsAt(double x, double y, out UiElement? target,
        out BlockLayoutResult? targetLayout, BlockLayoutResult? candidateLayout = null)
    {
        bool inside = double.IsFinite(x) && double.IsFinite(y) && (!_hasHostViewport || _viewport.Contains(x, y));
        target = null;
        targetLayout = null;
        if (inside && candidateLayout is not null)
        {
            target = FindHoverTarget(candidateLayout, x, y);
            targetLayout = candidateLayout;
        }
        else if (inside && !_updating && !_modelDirty && !_stateChanged && _usesBlockLayout && _completedBlockLayout is { } layout)
        {
            target = FindHoverTarget(layout, x, y);
            targetLayout = layout;
        }
        else if (inside && HitTest(x, y) is { } hit)
            target = hit;
        var hovered = new HashSet<UiElement>(ReferenceEqualityComparer.Instance);
        if (target is not null)
            for (UiElement? current = target; current is not null; current = current.Parent)
                if (IsCurrentHoverElement(current)) hovered.Add(current);
        else if (inside) hovered.Add(_root);
        return hovered;
    }

    private IReadOnlyList<LayoutPaintEntry> GetCurrentPaintOrder(BlockLayoutResult layout) =>
        layout.GetCurrentPaintOrder(_root);

    private IReadOnlyList<UiElement> GetCurrentDrawOrder(BlockLayoutResult layout) =>
        layout.GetCurrentDrawOrder(_root);

    private UiElement? FindHoverTarget(BlockLayoutResult layout, double x, double y)
    {
        IReadOnlyList<LayoutPaintEntry> paintOrder = GetCurrentPaintOrder(layout);
        for (int index = paintOrder.Count - 1; index >= 0; index--)
        {
            LayoutPaintEntry sourceEntry = paintOrder[index];
            LayoutPaintEntry entry = layout.ProjectEntry(sourceEntry);
            if (!entry.Bounds.Contains(x, y) || !entry.Clip.Contains(x, y)) continue;

            if (entry.Marker is { } marker && IsCurrentHoverElement(marker.Owner) && IsVisible(marker.Owner))
                return marker.Owner;

            if (entry.Inline is { } inline)
            {
                if (FindInlineHoverOwner(layout, inline, sourceEntry.Bounds.X, sourceEntry.Bounds.Y, x, y) is { } inlineTarget)
                    return inlineTarget;
            }

            UiElement? candidate = entry.Element ?? entry.Marker?.Owner ?? entry.Owner;
            if (entry.Element is { } element && layout.PreparedInline.TryGetValue(element, out PreparedInlineParagraph? preparedInline) &&
                layout.TryGetDisplayBounds(element, out LayoutBox inlineBox) &&
                FindInlineHoverOwner(layout, preparedInline, inlineBox.ContentBox.X, inlineBox.ContentBox.Y, x, y) is { } preparedTarget)
                return preparedTarget;
            if (candidate is { ExcludeFromPointerSelfHit: false } && !UiElement.IsPassiveInputDescendant(candidate) &&
                IsCurrentHoverElement(candidate) && IsVisible(candidate) &&
                layout.TryGetProjectedBounds(candidate, out LayoutBox display) && display.BorderBox.Contains(x, y) &&
                layout.TryGetProjectedClip(candidate, out LogicalBounds candidateClip) && candidateClip.Contains(x, y)) return candidate;
        }
        return null;
    }

    private UiElement? FindInlineHoverOwner(BlockLayoutResult layout, PreparedInlineParagraph inline,
        double originX, double originY, double x, double y)
    {
        for (int ownerIndex = inline.Owners.Count - 1; ownerIndex > 0; ownerIndex--)
        {
            UiElement owner = inline.Owners[ownerIndex];
            if (UiElement.IsPassiveInputDescendant(owner) || !IsCurrentHoverElement(owner) || !IsVisible(owner) ||
                !layout.TryGetProjectedClip(owner, out LogicalBounds clip) || !clip.Contains(x, y) ||
                !inline.Text.Fragments.TryGetValue(ownerIndex, out IReadOnlyList<LogicalBounds>? fragments)) continue;
            DisplayTransform transform = GetDisplayTransform(layout, owner);
            if (fragments.Any(fragment => transform.Map(LayoutBox.Shift(fragment, originX, originY)).Contains(x, y))) return owner;
        }
        return null;
    }

    private bool IsCurrentHoverElement(UiElement element) => !element.IsDisposed && !element.IsDetaching &&
        element.OwnerThreadId == _ownerThreadId && IsInRoot(element) &&
        ContainsCurrentElement(element);

    private bool SetHoverAt(double x, double y, out UiElement? target, out long targetAttachment,
        BlockLayoutResult? candidateLayout = null)
    {
        HashSet<UiElement> hovered = GetHoveredElementsAt(x, y, out target,
            out _, candidateLayout);
        targetAttachment = target?.AttachmentVersion ?? 0;
        UiElement[] elements = _elements;
        bool changed = false;
        foreach (UiElement element in elements)
        {
            bool desiredHovered = hovered.Contains(element);
            if (!HasInteractionStateChange(element, hovered: desiredHovered)) continue;

            changed = true;
            SetElementState(element, hovered: desiredHovered);
        }

        return changed;
    }

    internal bool SetHoverAtGuarded(double x, double y, Func<bool> continuationCurrent)
    {
        if (!continuationCurrent()) return false;
        HashSet<UiElement> hovered = GetHoveredElementsAt(x, y, out UiElement? target,
            out BlockLayoutResult? targetLayout);
        if (target is not null)
        {
            LogicalBounds? contentBounds = targetLayout is not null && targetLayout.TryGetDisplayBounds(target,
                out LayoutBox targetBox) ? targetBox.ContentBox :
                target is Control targetControl ? GetContentBounds(targetControl) : null;
            if (contentBounds is { } bounds)
                ObserveResolvedPointerPosition(target, x, y, bounds, targetLayout);
        }
        if (!continuationCurrent()) return false;
        UiElement[] elements = _elements;
        foreach (UiElement element in elements)
        {
            bool desiredHovered = hovered.Contains(element);
            if (!SetElementStateGuarded(element, continuationCurrent, hovered: desiredHovered)) return false;
        }
        return continuationCurrent();
    }

    private bool ClearHoverForToggle(Func<bool> continuationCurrent)
    {
        if (!continuationCurrent()) return false;
        UiElement[] elements = _elements;
        foreach (UiElement element in elements)
        {
            if (!SetElementStateGuarded(element, continuationCurrent, hovered: false)) return false;
        }
        return continuationCurrent();
    }

    private void ClearHover()
    {
        foreach (UiElement element in _elements) SetElementState(element, hovered: false);
    }

    private bool SetFocusedControl(Control? control, NumericFocusDisposition disposition = NumericFocusDisposition.Commit,
        long menuOperationSerial = 0, long menuRegistrationId = 0, Func<bool>? ownerSourceAdmission = null,
        Func<bool>? ownerTargetAdmission = null,
        Func<bool>? targetAuthority = null, Func<Control, Control>? prepareTarget = null,
        Func<bool>? focusOwnerCurrent = null, long? explicitFocusRequestSerial = null)
    {
        Control? focusAtEntry = _focusedControl;
        UiElement? previousFocusTargetOwner = focusAtEntry is { IsDisposed: false }
            ? ResolvePublicHitOwner(focusAtEntry) : null;
        bool ExplicitRequestCurrent() => explicitFocusRequestSerial is not { } serial || IsExplicitFocusRequestCurrent(serial);
        if (control is { IsDisposed: true }) return false;
        if (control is not null && (focusOwnerCurrent is null || prepareTarget is null))
        {
            (Func<bool> ownerCurrent, Func<Control, Control> targetPreparation) = CaptureFocusTargetOperations(control);
            focusOwnerCurrent ??= ownerCurrent;
            prepareTarget ??= targetPreparation;
        }
        bool CheckExplicitPredicate(Func<bool>? predicate)
        {
            if (!ExplicitRequestCurrent()) return false;
            bool current = predicate?.Invoke() ?? true;
            return current && ExplicitRequestCurrent();
        }
        bool TargetAuthorityCurrent() => CheckExplicitPredicate(targetAuthority) &&
            CheckExplicitPredicate(focusOwnerCurrent) && CheckExplicitPredicate(ownerTargetAdmission);
        bool OwnerSourceAdmissionCurrent() => CheckExplicitPredicate(ownerSourceAdmission);
        if (!TargetAuthorityCurrent() || control is not null && FocusAdmission?.Invoke(control) == false) return false;
        if (control is { IsDisposed: true }) return false;
        if (!OwnerSourceAdmissionCurrent()) return false;
        if (control is { IsDisposed: true }) return false;
        bool MenuOperationCurrent() => menuOperationSerial == 0 || _menuOperationSerial == menuOperationSerial &&
            (menuRegistrationId == 0 || _menuBarRegistrationId == menuRegistrationId && control is Button { IsDisposed: false } menuHeader &&
                IsMenuBarHeaderControl(menuHeader));
        if (!MenuOperationCurrent() || !TargetAuthorityCurrent()) return false;
        if (control is { IsDisposed: true }) return false;
        if (control is not null && control.ResolveInputFocusTarget() is null && !control.IsCompositeFocusTarget) control = null;
        UiElement? focusLogicalOwner = null;
        if (control?.ResolveLogicalFocusOwner() is UiElement owner)
        {
            focusLogicalOwner = owner;
            if (!IsLogicalFocusOwnerEnabled(owner))
            {
                if (explicitFocusRequestSerial is not null) return false;
                control = null;
            }
        }
        if (control?.ResolveInputFocusTarget() is Control resolvedFocusTarget)
            control = resolvedFocusTarget;
        if (control is not null && control.ResolveLogicalFocusOwner() is UiElement resolvedOwner && !ReferenceEquals(focusLogicalOwner, resolvedOwner))
        {
            focusLogicalOwner = resolvedOwner;
            if (!IsLogicalFocusOwnerEnabled(resolvedOwner))
            { control = null; focusLogicalOwner = null; }
        }
        Control? previousEditor = _focusedControl;
        UiElement? previousEditorOwner = previousEditor is { IsDisposed: false }
            ? previousEditor.ResolveFocusedInputOwner() ?? previousEditor.Parent as UiElement
            : null;
        if (previousEditor is { IsDisposed: false } && previousEditor.HasPrivateInputFocusDeparture &&
            previousEditorOwner is { IsDisposed: false } departingOwner &&
            departingOwner.OwnsInputPart(previousEditor))
        {
            Control? previousDepartureFocus = _focusedControl;
            long focusRevision = _keyboardFocusRevision, inputRevision = _inputRevision, interaction = _interactionGeneration;
            long ownerAttachment = departingOwner.AttachmentVersion;
            if (departingOwner.OwnerThreadId == _ownerThreadId && !departingOwner.IsDisposed &&
                (disposition != NumericFocusDisposition.Commit || departingOwner.IsEnabled && IsInRoot(departingOwner)))
                previousEditor.NotifyOwnedInputFocusLeaving(disposition, control);
            bool DepartureStateCurrent() => !_disposed && ExplicitRequestCurrent() &&
                (explicitFocusRequestSerial is not null || _keyboardFocusRevision == focusRevision &&
                    _interactionGeneration == interaction && _inputRevision == inputRevision &&
                    ReferenceEquals(_focusedControl, previousDepartureFocus)) &&
                control is not { IsDisposed: true } && MenuOperationCurrent();
            if (!DepartureStateCurrent() || !TargetAuthorityCurrent() || !DepartureStateCurrent() ||
                control is { } requested && (!requested.IsAttached || !IsInRoot(requested))) return false;
            // A departure callback may dispose the old editor. Its own disposal owns the
            // private-part cleanup; do not inspect its guarded parent or call its owner again.
            if (!previousEditor.IsDisposed && (departingOwner.IsDisposed ||
                departingOwner.AttachmentVersion != ownerAttachment ||
                !ReferenceEquals(previousEditor.ResolveFocusedInputOwner() ?? previousEditor.Parent, departingOwner) ||
                !departingOwner.OwnsInputPart(previousEditor))) return false;
        }
        if (explicitFocusRequestSerial is { } requestSerial)
        {
            if (!EnsureExplicitFocusWork(requestSerial) || !TargetAuthorityCurrent() ||
                control is null || !IsCurrentFocusTarget(control) || !IsKeyboardFocusable(control)) return false;
        }
        if (control is not null && !IsInRoot(control)) control = null;
        if (control is null) focusLogicalOwner = null;
        if (control is not null) control = prepareTarget!(control);
        if (control is { IsDisposed: true }) return false;
        if (explicitFocusRequestSerial is { } preparedRequestSerial)
        {
            if (!EnsureExplicitFocusWork(preparedRequestSerial) || !TargetAuthorityCurrent() ||
                control is null || !IsCurrentFocusTarget(control) || !IsKeyboardFocusable(control)) return false;
            previousFocusTargetOwner = _focusedControl is { IsDisposed: false } settledFocus
                ? ResolvePublicHitOwner(settledFocus) : null;
        }
        focusLogicalOwner = control?.ResolveLogicalFocusOwner();
        if (focusLogicalOwner is not null && !IsLogicalFocusOwnerEnabled(focusLogicalOwner))
        {
            if (explicitFocusRequestSerial is not null) return false;
            control = null;
            focusLogicalOwner = null;
        }
        if (!TargetAuthorityCurrent() || control is { IsDisposed: true }) return false;
        if (ReferenceEquals(_focusedControl, control))
        {
            UiElement? unchangedFocusTargetOwner = control is { IsDisposed: false }
                ? ResolvePublicHitOwner(control) : null;
            UiElement? previousLogicalOwner = _logicalFocusOwner;
            if (!ReferenceEquals(previousLogicalOwner, focusLogicalOwner) && previousLogicalOwner is { IsDisposed: false })
                previousLogicalOwner.ClearLogicalFocus();
            if (focusLogicalOwner is not null && control is not null)
                focusLogicalOwner.RecordLogicalFocus(control);
            _logicalFocusOwner = focusLogicalOwner;
            long focusRevision = _keyboardFocusRevision, inputRevision = _inputRevision, interaction = _interactionGeneration;
            long attachment = control?.AttachmentVersion ?? 0;
            bool SameTargetCurrent() => control is null || !control.IsDisposed && control.IsAttached &&
                control.AttachmentVersion == attachment;
            bool SameFocusCurrent() => !_disposed && _keyboardFocusRevision == focusRevision && _inputRevision == inputRevision &&
                _interactionGeneration == interaction && ReferenceEquals(_focusedControl, control) && SameTargetCurrent() &&
                TargetAuthorityCurrent() && SameTargetCurrent();
            if (!NotifyFocusTargetChanged(previousFocusTargetOwner, unchangedFocusTargetOwner, control,
                replace: false, current: SameFocusCurrent)) return false;
            if (control is { IsDisposed: false } && control.Parent is { IsDisposed: false } unchangedOwner)
                unchangedOwner.NotifyFocusTargetCommitted(control);
            return SameFocusCurrent();
        }
        ClearGridClickCandidate();
        ResetFocusedOwnedTypeAhead();
        long reservedFocusRevision = unchecked(_keyboardFocusRevision + 1);
        _keyboardFocusRevision = reservedFocusRevision;
        _inputRevision++;
        long reservedInputRevision = _inputRevision;
        long interactionBeforeQueueCancel = _interactionGeneration;
        CancelQueuedPopupRequest();
        if (_disposed || _keyboardFocusRevision != reservedFocusRevision || _inputRevision != reservedInputRevision ||
            _interactionGeneration != interactionBeforeQueueCancel || !MenuOperationCurrent()) return false;
        bool cancelInput = _inputOwner == InputOwner.Space ||
            _activeInputPressIdentity is not null && _activeControl is { } ownedPress && !ownedPress.CanContinueInputPress(control) ||
            _activePhysicalPointerOwner is { } activePointerOwner && _activePhysicalPointerToken is { } activePointerToken &&
            activePointerOwner.CancelPointerOperationOnFocusDeparture(activePointerToken, control);
        long expectedInputAfterCancel = unchecked(reservedInputRevision + (cancelInput ? 1 : 0));
        long expectedInteractionAfterCancel = unchecked(_interactionGeneration + (cancelInput && _inputOwner != InputOwner.None ? 1 : 0));
        if (cancelInput) CancelInput(cancelDrag: false);
        long reservedInteraction = expectedInteractionAfterCancel;
        long targetAttachment = control?.AttachmentVersion ?? 0;
        bool ContinuationTargetCurrent() => control is null || !control.IsDisposed && control.IsAttached &&
            control.AttachmentVersion == targetAttachment;
        bool ContinuationStateCurrent() => !_disposed && _keyboardFocusRevision == reservedFocusRevision &&
            _inputRevision == expectedInputAfterCancel && _interactionGeneration == reservedInteraction &&
            MenuOperationCurrent() && ExplicitRequestCurrent() && ContinuationTargetCurrent();
        bool ContinuationCurrent() => ContinuationStateCurrent() && TargetAuthorityCurrent() && ContinuationStateCurrent();
        if (!ContinuationCurrent()) return false;
        if (control is not null && (!IsInRoot(control) || !IsEnabled(control))) control = null;
        Control? previousFocus = _focusedControl;
        UiElement? nextFocusTargetOwner = control is { IsDisposed: false }
            ? ResolvePublicHitOwner(control) : null;
        if (previousFocus is { IsDisposed: false })
        {
            previousFocus.NotifyFocusChanged();
            if (!ContinuationCurrent()) return false;
        }
        if (previousFocus is { IsDisposed: false } previousOwnedPart)
        {
            previousOwnedPart.NotifyOwnedPartFocusChanged(focused: false);
            if (!ContinuationCurrent()) return false;
        }
        UiElement? previousFocusOwner = _logicalFocusOwner;
        if (!ReferenceEquals(previousFocusOwner, focusLogicalOwner) && previousFocusOwner is { IsDisposed: false })
        {
            previousFocusOwner.ResetLogicalFocusTypeAhead();
            if (!ContinuationCurrent()) return false;
        }
        if (!ReferenceEquals(previousFocusOwner, focusLogicalOwner) && previousFocusOwner is { IsDisposed: false })
        {
            previousFocusOwner.ClearLogicalFocus();
            if (!ContinuationCurrent()) return false;
        }
        if (!ReferenceEquals(previousFocus, control)) InvalidateTextWordClickCandidate();
        _focusedControl = control;
        _logicalFocusOwner = control is null ? null : focusLogicalOwner;
        if (_logicalFocusOwner is { } nextLogicalOwner && control is not null)
            nextLogicalOwner.RecordLogicalFocus(control);
        if (control is { IsDisposed: false } nextOwnedPart)
        {
            nextOwnedPart.NotifyOwnedPartFocusChanged(focused: true);
            if (!ContinuationCurrent()) return false;
        }
        if (!ContinuationCurrent()) return false;
        if (_focusedControl is { IsDisposed: false } currentFocus) currentFocus.NotifyFocusChanged();
        if (!ContinuationCurrent()) return false;
        _focusedAttachmentVersion = control?.AttachmentVersion ?? 0;
        if (!NotifyFocusTargetChanged(previousFocusTargetOwner, nextFocusTargetOwner, control,
            replace: true, current: ContinuationCurrent) || !RefreshFocusStates(ContinuationCurrent)) return false;
        _changed();
        bool completed = ContinuationCurrent();
        if (completed && control is { IsDisposed: false } && control.Parent is { IsDisposed: false } committedOwner)
        {
            committedOwner.NotifyFocusTargetCommitted(control);
            completed = ContinuationCurrent();
        }
        return completed && ExplicitRequestCurrent();
    }

    private bool RefreshFocusStates(Func<bool>? continuationCurrent = null)
    {
        if (continuationCurrent is not null && !continuationCurrent()) return false;
        foreach (UiElement element in _elements)
        {
            bool focused = _keyboardFocused && ReferenceEquals(element, _focusedControl);
            if (continuationCurrent is null) SetElementState(element, focused: focused);
            else if (!SetElementStateGuarded(element, continuationCurrent, focused: focused)) return false;
        }
        return continuationCurrent?.Invoke() ?? true;
    }

    private void SetActivePath(UiElement? control)
    {
        var active = new HashSet<UiElement>(ReferenceEqualityComparer.Instance);
        if (control is not null)
            for (UiElement? current = control; current is not null; current = current.Parent)
                active.Add(current);
        foreach (var element in _elements) SetElementState(element, active: active.Contains(element));
    }

    internal bool SetActivePathGuarded(UiElement? control, Func<bool> continuationCurrent)
    {
        if (!continuationCurrent()) return false;
        var active = new HashSet<UiElement>(ReferenceEqualityComparer.Instance);
        if (control is not null)
            for (UiElement? current = control; current is not null; current = current.Parent) active.Add(current);
        UiElement[] elements = _elements;
        foreach (UiElement element in elements)
        {
            if (!SetElementStateGuarded(element, continuationCurrent, active: active.Contains(element))) return false;
        }
        return continuationCurrent();
    }

    private void SetElementState(UiElement element, bool? hovered = null, bool? active = null, bool? focused = null)
    {
        if (element.IsDisposed || element.OwnerThreadId != _ownerThreadId || !IsInRoot(element)) return;

        bool hoverChanged = hovered is bool desiredHover && element.IsHovered != desiredHover;
        bool activeChanged = active is bool desiredActive && element.IsActive != desiredActive;
        bool focusedChanged = focused is bool desiredFocus && element.IsFocused != desiredFocus;
        if (!hoverChanged && !activeChanged && !focusedChanged) return;

        if (hoverChanged) _hoverRevision++;
        bool previousStateMutation = _stateMutation;
        _stateMutation = true;
        try { element.SetInteractionState(hovered, active, focused); }
        finally { _stateMutation = previousStateMutation; }
    }

    private bool SetElementStateGuarded(UiElement element, Func<bool> continuationCurrent,
        bool? hovered = null, bool? active = null, bool? focused = null)
    {
        if (!HasInteractionStateChange(element, hovered, active, focused)) return true;
        if (!continuationCurrent()) return false;
        SetElementState(element, hovered, active, focused);
        return continuationCurrent();
    }

    private bool HasInteractionStateChange(UiElement element, bool? hovered = null, bool? active = null, bool? focused = null)
    {
        if (element.IsDisposed || element.OwnerThreadId != _ownerThreadId) return false;
        return (hovered is bool hover && element.IsHovered != hover) ||
            (active is bool isActive && element.IsActive != isActive) ||
            (focused is bool isFocused && element.IsFocused != isFocused);
    }

    internal void SetPointer(double x, double y)
    {
        _pointerX = x;
        _pointerY = y;
        _pointerInside = double.IsFinite(x) && double.IsFinite(y);
    }

    private bool RecomputeHover(out UiElement? target, out long targetAttachment,
        BlockLayoutResult? candidateLayout = null)
    {
        if (_pointerInside)
            return SetHoverAt(_pointerX, _pointerY, out target, out targetAttachment, candidateLayout);

        target = null;
        targetAttachment = 0;
        return ClearHoverChanged();
    }

    private void ObserveResolvedPointerPosition(UiElement target, double x, double y,
        LogicalBounds contentBounds, BlockLayoutResult? layout = null)
    {
        if (!TryGetSourcePointer(target, x, y, out double sourceX, out double sourceY, layout)) return;
        target.ObserveResolvedPointerPosition(new(sourceX - contentBounds.X, sourceY - contentBounds.Y,
            contentBounds.Width, contentBounds.Height));
    }

    private bool ClearHoverChanged()
    {
        bool changed = _elements.Any(element => HasInteractionStateChange(element, hovered: false));
        if (changed) ClearHover();
        return changed;
    }

    private bool IsInRoot(UiNode node)
    {
        if (node.OwnerThreadId != _ownerThreadId) return false;
        for (UiNode? current = node; current is not null; current = current.Parent)
            if (ReferenceEquals(current, _root)) return true;
        return false;
    }
    private Control? HitTest(double x, double y, bool pointerAction = false)
    {
        if (_hasHostViewport && !_viewport.Contains(x, y)) return null;
        if (_usesBlockLayout && _completedBlockLayout is { } layout)
        {
            IReadOnlyList<LayoutPaintEntry> paintOrder = GetCurrentPaintOrder(layout);
            for (int index = paintOrder.Count - 1; index >= 0; index--)
            {
                LayoutPaintEntry entry = layout.ProjectEntry(paintOrder[index]);
                if (!entry.ContentOnly || entry.Element is not Control control ||
                    !entry.Bounds.Contains(x, y) || !entry.Clip.Contains(x, y) ||
                    !layout.TryGetProjectedClip(control, out LogicalBounds clip) || !clip.Contains(x, y) ||
                    UiElement.IsPassiveInputDescendant(control) ||
                    control.IsDisposed || control.IsDetaching || !control.IsAttached ||
                    !IsVisibleForInput(control) || pointerAction && !control.IsPrimaryActionHitTarget ||
                    !HasPlacement(control)) continue;
                return control;
            }
            return null;
        }

        for (var i = _placements.Count - 1; i >= 0; i--)
        {
            var placement = _placements[i];
            if (!placement.Bounds.Contains(x, y) || !placement.Clip.Contains(x, y)) continue;

            Control control = placement.Control;
            if (control.IsDisposed || control.IsDetaching || !control.IsAttached) continue;
            if (UiElement.IsPassiveInputDescendant(control) || !IsVisibleForInput(control)) continue;
            if (pointerAction && !control.IsPrimaryActionHitTarget) continue;
            return control;
        }
        return null;
    }

    private UiElement? HitTestPrimaryActionElement(double x, double y)
    {
        if (_hasHostViewport && !_viewport.Contains(x, y)) return null;
        if (_usesBlockLayout && _completedBlockLayout is { } layout)
        {
            bool completedPlacementsAreCurrent = ReferenceEquals(GetCompletedBlockLayout(), layout) &&
                ReferenceEquals(_placements, layout.Placements) && _blockPlacementMembers is not null;
            IReadOnlyList<LayoutPaintEntry> paintOrder = GetCurrentPaintOrder(layout);
            for (int index = paintOrder.Count - 1; index >= 0; index--)
            {
                LayoutPaintEntry entry = layout.ProjectEntry(paintOrder[index]);
                if (entry.Element is not { } candidate || ReferenceEquals(candidate, _root) ||
                    UiElement.IsPassiveInputDescendant(candidate) ||
                    entry.ContentOnly && candidate is not Control ||
                    !entry.Bounds.Contains(x, y) || !entry.Clip.Contains(x, y) || !IsVisible(candidate) ||
                    !layout.TryGetProjectedClip(candidate, out LogicalBounds clip) || !clip.Contains(x, y)) continue;
                if (candidate is Control control)
                {
                    if (!control.IsPrimaryActionHitTarget) continue;
                    bool hasPlacement = completedPlacementsAreCurrent
                        ? HasPlacement(control)
                        : IsPlacementHit(control, x, y);
                    if (!hasPlacement) continue;
                    return control;
                }
                if (!ReferenceEquals(candidate.ResolvePressTarget(), candidate)) continue;
                return candidate;
            }
            return null;
        }
        return HitTest(x, y, pointerAction: true);
    }

    private bool IsCurrentOrdinaryPressTarget(UiElement target, long attachment,
        DisableRevisionStamp? disableStamp = null)
    {
        if (_disposed || target.IsDisposed || target.IsDetaching ||
            target.OwnerThreadId != _ownerThreadId || target.AttachmentVersion != attachment ||
            !IsInRoot(target) || !IsDisplayParticipant(target) ||
            !IsVisible(target) || disableStamp is { IsCurrent: false } ||
            TabView.TryGetHiddenPageOwner(this, target, out _)) return false;

        if (target is Control control)
            return control.IsAttached && ContainsCurrentControl(control) && IsEnabled(control) && HasPlacement(control);

        return ContainsCurrentElement(target) && target.IsEnabled && target.IsInputEligible &&
            ReferenceEquals(target.ResolvePressTarget(), target) &&
            _usesBlockLayout && _completedBlockLayout is { } layout &&
                TryGetProjectedGeometry(layout, target, out LayoutBox bounds, out LogicalBounds clip) &&
            IsFiniteBounds(bounds.BorderBox) && IsFiniteBounds(clip);
    }

    private bool IsCurrentOrdinaryPressHit(UiElement target, long attachment, DisableRevisionStamp? disableStamp,
        double x, double y)
    {
        if (!IsCurrentOrdinaryPressTarget(target, attachment, disableStamp) ||
            (_hasHostViewport && !_viewport.Contains(x, y))) return false;
        if (target is Control control) return IsPlacementHit(control, x, y);
        if (_completedBlockLayout is not { } layout ||
            !TryGetProjectedGeometry(layout, target, out LayoutBox bounds, out LogicalBounds clip) ||
            !bounds.BorderBox.Contains(x, y) || !clip.Contains(x, y))
            return false;
        return ReferenceEquals(HitTestPrimaryActionElement(x, y), target);
    }

    private static bool IsFiniteBounds(LogicalBounds bounds) => double.IsFinite(bounds.X) &&
        double.IsFinite(bounds.Y) && double.IsFinite(bounds.Width) && double.IsFinite(bounds.Height) &&
        bounds.Width > 0 && bounds.Height > 0 && double.IsFinite(bounds.Right) && double.IsFinite(bounds.Bottom);

    internal bool TryGetMiddleClickTarget(double x, double y, out UiElement? element, out Control? hitControl,
        out long elementAttachment, out long hitAttachment, out DisableRevisionStamp disableStamp)
    {
        VerifyOwnerThread();
        ThrowIfDisposed();
        element = null;
        hitControl = null;
        elementAttachment = hitAttachment = 0;
        disableStamp = default;
        if (!double.IsFinite(x) || !double.IsFinite(y) || _updating) return false;
        EnsureCurrent();
        if (_disposed || _modelDirty || _stateChanged) return false;
        Control? hit = HitTest(x, y);
        if (hit is null || !IsEnabled(hit) || !IsVisibleForInput(hit) || !IsPlacementHit(hit, x, y)) return false;
        UiElement? target = ResolveMiddleClickElement(hit);
        if (target is null || target.IsDisposed || !IsInRoot(target) ||
            !_elements.Contains(target, ReferenceEqualityComparer.Instance) || !target.IsEnabled ||
            !IsVisible(target) || HasDisabledControlAncestor(target) || TabView.TryGetHiddenPageOwner(this, target, out _)) return false;
        bool targetEligible = target is not Control ||
            _controls.Contains((Control)target, ReferenceEqualityComparer.Instance) &&
            IsEnabled((Control)target) && IsVisibleForInput((Control)target) && HasPlacement((Control)target);
        if (!targetEligible) return false;
        element = target;
        hitControl = hit;
        elementAttachment = target.AttachmentVersion;
        hitAttachment = hit.AttachmentVersion;
        disableStamp = CaptureDisableRevisionStamp(target as Control ?? hit, hit);
        return true;
    }

    internal bool IsMiddleClickTargetCurrent(UiElement element, long elementAttachment, Control hitControl,
        long hitAttachment, DisableRevisionStamp disableStamp, double x, double y)
    {
        if (_disposed || element.IsDisposed || !IsInRoot(element) || element.AttachmentVersion != elementAttachment ||
            hitControl.IsDisposed || !hitControl.IsAttached || hitControl.AttachmentVersion != hitAttachment ||
            !disableStamp.IsCurrent) return false;
        return TryGetMiddleClickTarget(x, y, out UiElement? currentElement, out Control? currentHit,
                out long currentElementAttachment, out long currentHitAttachment, out DisableRevisionStamp currentDisableStamp) &&
            ReferenceEquals(currentElement, element) && ReferenceEquals(currentHit, hitControl) &&
            currentElementAttachment == elementAttachment && currentHitAttachment == hitAttachment && currentDisableStamp.IsCurrent;
    }

    private UiElement? ResolveMiddleClickElement(Control hit)
    {
        if (ResolvePublicHitOwner(hit) is { } publicHitOwner) return publicHitOwner;
        for (UiNode? current = hit.Parent; current is not null; current = current.Parent)
            if (current is UiElement owner && owner.OwnsInputPart(hit)) return owner;
        if (hit.ResolveMiddleClickSelfFallback() is { } selfFallback) return selfFallback;
        return hit;
    }

    private UiElement? ResolvePublicHitOwner(Control hit, bool includeHit = false)
    {
        for (UiNode? current = includeHit ? hit : hit.Parent; current is not null; current = current.Parent)
            if (current is UiElement owner && owner.ResolvePublicHitOwner(hit) is { } publicHitOwner)
                return publicHitOwner;
        return null;
    }

    internal bool TryHitTestPreviewElement(double x, double y, LogicalBounds viewport, out UiElement? target)
    {
        VerifyOwnerThread();
        ThrowIfDisposed();
        if (!double.IsFinite(x) || !double.IsFinite(y) || !viewport.Contains(x, y) || _updating || _modelDirty || _stateChanged ||
            !_usesBlockLayout || _completedBlockLayout is not { } layout)
        { target = null; return false; }
        IReadOnlyList<LayoutPaintEntry> paintOrder = GetCurrentPaintOrder(layout);
        for (int i = paintOrder.Count - 1; i >= 0; i--)
        {
            LayoutPaintEntry entry = layout.ProjectEntry(paintOrder[i]);
            UiElement? element = entry.Element;
            if (element is null || (entry.ContentOnly && element is not Control) || ReferenceEquals(element, _root) || !IsVisible(element) ||
                !entry.Bounds.Contains(x, y) || !entry.Clip.Contains(x, y) || !viewport.Contains(x, y)) continue;
            target = element;
            return true;
        }
        target = null;
        return true;
    }

    private void SetPressed(Button button, bool pressed)
    {
        if (pressed) button.Press(); else button.Release(activate: false);
    }

    private bool ReconcileMouseButtonPressed(bool afterLayoutPublication = false)
    {
        if (_disposed) return false;
        if (!afterLayoutPublication && _activePhysicalPointerOwner is { } lifecycleOwner &&
            _activePhysicalPointerToken is { } lifecycleToken &&
            lifecycleOwner.OwnsPointerOperationLifecycleToken(lifecycleToken))
        {
            if (!_updating && !lifecycleOwner.ReconcileOwnedPointerOperation(lifecycleToken,
                candidate: null, afterLayout: false, validatePointerOwnerGeometry: true, root: this))
            {
                CancelInput(reconciliation: true);
                if (_disposed || ReferenceEquals(_activePhysicalPointerOwner, lifecycleOwner) &&
                    ReferenceEquals(_activePhysicalPointerToken, lifecycleToken) ||
                    _activePhysicalPointerOwner is not null || _activePhysicalPointerToken is not null ||
                    _inputOwner != InputOwner.None) return false;
            }
            if (ReferenceEquals(_activePhysicalPointerOwner, lifecycleOwner) &&
                ReferenceEquals(_activePhysicalPointerToken, lifecycleToken) &&
                lifecycleOwner.OwnsPointerOperationButtonState(lifecycleToken)) return !_disposed;
        }
        if (!afterLayoutPublication && _activePhysicalPointerOwner is { } ownerWithPointerOperation &&
            _activePhysicalPointerToken is { } tokenWithPointerOperation &&
            ownerWithPointerOperation.OwnsPointerOperationToken(tokenWithPointerOperation))
        {
            if (!_updating && !ownerWithPointerOperation.IsOwnedPointerOperationCurrent(
                tokenWithPointerOperation, this)) CancelInput(reconciliation: true);
            return !_disposed;
        }
        if (_inputOwner == InputOwner.Mouse && _activeInputPressIdentity is long inputPressIdentity && _activeControl is { } inputPressTarget)
        {
            if (afterLayoutPublication ? inputPressTarget is Control : inputPressTarget is not Control) return true;
            long inputPressAttachment = _activeAttachmentVersion;
            if (_interactionGeneration != inputPressIdentity || inputPressTarget.AttachmentVersion != inputPressAttachment ||
                !IsCurrentOrdinaryPressTarget(inputPressTarget, inputPressAttachment, _activeDisableRevisionStamp) ||
                !CanContinueOwnedInputPress(inputPressTarget, inputPressIdentity))
            {
                CancelInput(reconciliation: true);
                return !_disposed;
            }
            bool inputPressPressed = _pointerInside && (!_hasHostViewport || _viewport.Contains(_pointerX, _pointerY)) &&
                IsCurrentOrdinaryPressHit(inputPressTarget, inputPressAttachment, _activeDisableRevisionStamp,
                    _pointerX, _pointerY);
            bool previousStateMutation = _stateMutation;
            _stateMutation = true;
            try { inputPressTarget.UpdateOwnedInputPress(this, inputPressIdentity, inputPressPressed); }
            finally { _stateMutation = previousStateMutation; }
            if (_activeInputPressIdentity == inputPressIdentity && ReferenceEquals(_activeControl, inputPressTarget) &&
                _inputOwner == InputOwner.Mouse && _interactionGeneration == inputPressIdentity &&
                (_activeAttachmentVersion != inputPressAttachment || inputPressTarget.AttachmentVersion != inputPressAttachment ||
                    !CanContinueOwnedInputPress(inputPressTarget, inputPressIdentity)))
                CancelInput(reconciliation: true);
            return !_disposed;
        }
        if (afterLayoutPublication) return true;
        if (_inputOwner != InputOwner.Mouse || _activeButton is not { } button) return true;
        if (!ReferenceEquals(_activeControl, button) || button.AttachmentVersion != _activeAttachmentVersion ||
            !_controls.Contains(button, ReferenceEqualityComparer.Instance) || !IsInRoot(button) ||
            !IsEnabled(button) || !HasPlacement(button))
        {
            CancelInput(reconciliation: true);
            return !_disposed;
        }

        ControlPlacement placement = _placements.First(item => ReferenceEquals(item.Control, button));
        bool pressed = _pointerInside && (!_hasHostViewport || _viewport.Contains(_pointerX, _pointerY)) &&
            placement.Bounds.Contains(_pointerX, _pointerY) && placement.Clip.Contains(_pointerX, _pointerY);
        long candidateModelRevision = _modelRevision;
        long candidateInputTreeRevision = _inputTreeChangeRevision;
        long candidateAttachment = button.AttachmentVersion;
        bool wasStateMutation = _stateMutation;
        _stateMutation = true;
        try
        {
            if (ActiveMenuBarPress is { } menuPress)
            {
                bool CandidateMenuHeaderEligible()
                {
                    if (_disposed || _modelRevision != candidateModelRevision ||
                        _inputTreeChangeRevision != candidateInputTreeRevision ||
                        !IsMenuBarHeaderControl(button) || _menuBarRegistrationId != menuPress.RegistrationId ||
                        !IsCurrentButtonForSemantics(button, out long currentAttachment) ||
                        currentAttachment != candidateAttachment || _activeAttachmentVersion != candidateAttachment ||
                        !_placements.Any(current => ReferenceEquals(current.Control, button) && current == placement))
                        return false;
                    LogicalBounds visible = placement.Bounds.Intersect(placement.Clip).Intersect(_viewport);
                    return visible.Width > 0 && visible.Height > 0 &&
                        _modelRevision == candidateModelRevision &&
                        _inputTreeChangeRevision == candidateInputTreeRevision;
                }

                bool updated = button.UpdateMenuBarPointerPress(this, menuPress, menuPress.Current, pressed,
                    CandidateMenuHeaderEligible);
                if (!updated && !_disposed && IsMenuInputStateCurrent(menuPress.Current) &&
                    button.IsCurrentMenuBarPress(menuPress, menuPress.Current) &&
                    _inputOwner == InputOwner.Mouse && ReferenceEquals(_activeControl, button) &&
                    _activeAttachmentVersion == candidateAttachment)
                    CancelInput(reconciliation: true);
            }
            else SetPressed(button, pressed);
        }
        finally { _stateMutation = wasStateMutation; }
        return !_disposed;
    }

    internal bool IsOwnedPointerOperationTargetCurrent(UiElement owner, Control target,
        long ownerAttachment, long targetAttachment)
    {
        if (_disposed) return false;
        VerifyOwnerThread();
        return !owner.IsDisposed && owner.OwnerThreadId == _ownerThreadId && owner.AttachmentVersion == ownerAttachment &&
            _elements.Contains(owner, ReferenceEqualityComparer.Instance) && IsInRoot(owner) && owner.IsEnabled &&
            !target.IsDisposed && target.OwnerThreadId == _ownerThreadId && target.AttachmentVersion == targetAttachment &&
            _controls.Contains(target, ReferenceEqualityComparer.Instance) && IsInRoot(target) && IsEnabled(target) &&
            HasPlacement(target) && !TabView.TryGetHiddenPageOwner(this, owner, out _) &&
            !TabView.TryGetHiddenPageOwner(this, target, out _);
    }

    internal bool IsOwnedPointerOperationElementCurrent(UiElement element, long attachment) =>
        !_disposed && !element.IsDisposed && element.OwnerThreadId == _ownerThreadId &&
        element.AttachmentVersion == attachment && _elements.Contains(element, ReferenceEqualityComparer.Instance) &&
        IsInRoot(element) && element.IsEnabled && !TabView.TryGetHiddenPageOwner(this, element, out _);

    internal bool IsOwnedPointerOperationReleaseCurrent(UiElement owner, object token, Control target,
        PhysicalPointerCaptureState capture, double x, double y) =>
        IsCurrentPhysicalPointerCapture(owner, token, target, capture) && capture.DisableStamp is { IsCurrent: true } &&
        IsPlacementHit(target, x, y);

    internal bool PublishOwnedPointerOperationActiveState(UiElement owner, object token, Control target,
        PhysicalPointerCaptureState capture, bool active)
    {
        if (!IsCurrentPhysicalPointerCaptureGrant(owner, token, target, capture)) return false;
        SetElementState(owner, active: active);
        return IsCurrentPhysicalPointerCaptureGrant(owner, token, target, capture);
    }

    internal bool PublishOwnedPointerOperationRetiredState(UiElement owner, object token, Control target,
        PhysicalPointerCaptureState capture, MenuInputState retiredState)
    {
        if (!IsRetiredPhysicalPointerCaptureCurrent(owner, token, target, capture, retiredState)) return false;
        SetElementState(owner, active: false);
        return IsRetiredPhysicalPointerCaptureCurrent(owner, token, target, capture, retiredState);
    }

    internal bool RequestOwnedOperationFocus(Control target) => SetFocusedControl(target);

    internal bool RequestOwnedOperationFocus(Control target, long attachment, out FocusedKeyStamp result)
    {
        result = default;
        if (target.IsDisposed || target.AttachmentVersion != attachment || !SetFocusedControl(target) || _disposed ||
            target.IsDisposed || target.AttachmentVersion != attachment || !ReferenceEquals(_focusedControl, target) ||
            !IsCurrentKeyboardTarget(target, attachment)) return false;
        result = CaptureFocusedKeyStampForOwner(target, captureDisable: false);
        return true;
    }

    internal void RevealOwnedOperationTarget(Control target, long attachmentVersion, Func<bool>? targetAuthority = null) =>
        RevealFocusedControl(target, attachmentVersion, targetAuthority: targetAuthority);

    internal bool IsCurrentReleasedOwnedPointerOperation(UiElement owner, Control target,
        long targetAttachment, long pressSequence, DisableRevisionStamp? disableStamp,
        DisableRevisionStamp ownerDisableStamp, long interactionGeneration, long ownerAttachment) =>
        !_disposed && _inputOwner == InputOwner.None && _activeControl is null &&
        _activePhysicalPointerOwner is null && _activePhysicalPointerToken is null &&
        _interactionGeneration == interactionGeneration && _primaryPointerPressSequence == pressSequence &&
        disableStamp is { IsCurrent: true } && ownerDisableStamp.IsCurrent &&
        IsOwnedPointerOperationTargetCurrent(owner, target, ownerAttachment, targetAttachment);

    internal bool TryToggleFromLabel(CheckBox checkBox, long interactionGeneration, Func<bool> lastAdmission)
    {
        if (_semanticInvocation || _disposed || _inputOwner != InputOwner.None || _interactionGeneration != interactionGeneration ||
            !ReferenceEquals(_focusedControl, checkBox) || !lastAdmission()) return false;
        _semanticInvocation = true;
        try
        {
            if (_disposed || _inputOwner != InputOwner.None || _interactionGeneration != interactionGeneration ||
                !ReferenceEquals(_focusedControl, checkBox) || !lastAdmission()) return false;
            checkBox.ToggleFromInput();
            return true;
        }
        finally { _semanticInvocation = false; }
    }

    private void SetInputOwner(InputOwner owner)
    {
        if (_inputOwner == owner) return;
        if (owner == InputOwner.None) _activeDisableRevisionStamp = null;
        _inputOwner = owner;
        unchecked { _interactionGeneration++; }
    }

    private void RefreshActivePath()
    {
        if (_activePhysicalPointerOwner is { } ownerWithPointerOperation &&
            _activePhysicalPointerToken is { } tokenWithPointerOperation &&
            ownerWithPointerOperation.OwnsPointerOperationToken(tokenWithPointerOperation))
        { ownerWithPointerOperation.RefreshOwnedPointerOperation(tokenWithPointerOperation, this); return; }
        if (_activeInputPressIdentity is long identity && _activeControl is { } ownedPress)
            SetActivePathGuarded(ownedPress, () => CanContinueOwnedInputPress(ownedPress, identity));
        else if (_activeControl is not null) SetActivePath(_activeControl);
    }

    private LogicalBounds GetBounds(Control control)
    {
        foreach (var placement in _placements)
            if (ReferenceEquals(placement.Control, control)) return placement.Bounds;
        throw new InvalidOperationException("The active control is no longer hosted.");
    }

    private bool IsCurrentHostedPointerTarget() => _hostedPointerControl is { } control &&
        control.AttachmentVersion == _hostedPointerAttachment && IsCurrent(control, _hostedPointerAttachment) &&
        IsVisibleForInput(control) && _hostedPointerTarget is { } target &&
        (!target.RequiresEnabledControl || IsEnabled(control) && _activeDisableRevisionStamp is { IsCurrent: true });

    private bool IsHostedPointerGesture(IControlPointerGestureTarget target, long generation) =>
        generation == _hostedPointerGeneration && ReferenceEquals(_hostedPointerTarget, target);

    private void EnsureCurrentForHostedPointer()
    {
        if (_updating) throw new InvalidOperationException("Hosted pointer input cannot use coordinates during a shared-layout update.");
        if (NeedsHostedPointerRefresh()) EnsureCurrent();
        if (NeedsHostedPointerRefresh())
            throw new InvalidOperationException("Hosted pointer input requires settled layout and state.");
    }

    private bool NeedsHostedPointerRefresh()
    {
        if (!_modelDirty) return false;
        const UiChangeKind paint = UiChangeKind.Paint | UiChangeKind.Caret;
        return _stateChanged || _blockInvalidation == UiChangeKind.None ||
            (_blockInvalidation & ~paint) != UiChangeKind.None;
    }

    private void CancelHostedPointerGesture()
    {
        IControlPointerGestureTarget? target = _hostedPointerTarget;
        if (target is null) return;
        _hostedPointerTarget = null;
        _hostedPointerControl = null;
        _hostedPointerAttachment = 0;
        _hostedPointerGeneration = unchecked(_hostedPointerGeneration + 1);
        _activeControl = null;
        _activeAttachmentVersion = 0;
        if (_inputOwner == InputOwner.Mouse) SetInputOwner(InputOwner.None);
        _inputRevision = unchecked(_inputRevision + 1);
        Exception? failure = null;
        try { _releaseContentPointerCapture?.Invoke(); } catch (Exception error) { failure = error; }
        if (_updating || _hostedPointerCallbackDepth != 0)
        {
            if (_pendingHostedPointerCancellation is null) _pendingHostedPointerCancellation = target;
            if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            return;
        }
        try { target.RaisePointerCancelled(); }
        catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private void DrainHostedPointerCancellation()
    {
        if (_updating || _hostedPointerCallbackDepth != 0 || _pendingHostedPointerCancellation is not { } target) return;
        _pendingHostedPointerCancellation = null;
        target.RaisePointerCancelled();
    }

    private void ThrowAfterHostedPointerCancellation(IControlPointerGestureTarget target, long gesture, Exception original)
    {
        Exception? failure = original;
        if (IsHostedPointerGesture(target, gesture))
        {
            try { CancelInput(); }
            catch (Exception cleanup) { failure = new AggregateException(original, cleanup); }
        }
        try { DrainHostedPointerCancellation(); }
        catch (Exception notification) { failure = new AggregateException(failure, notification); }
        System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    internal bool IsPlacementHit(Control control, double x, double y)
    {
        if (!IsVisibleForInput(control) || (_hasHostViewport && !_viewport.Contains(x, y))) return false;
        if (_usesBlockLayout && _completedBlockLayout is { } layout)
            return HasPlacement(control) && TryGetProjectedGeometry(layout, control,
                out LayoutBox bounds, out LogicalBounds clip) &&
                bounds.BorderBox.Contains(x, y) && clip.Contains(x, y);

        foreach (var placement in _placements)
            if (ReferenceEquals(placement.Control, control) && placement.Bounds.Contains(x, y) && placement.Clip.Contains(x, y))
                return true;
        return false;
    }

    private void RevealFocusedControl(Control control, long attachmentVersion, bool requireFocused = true,
        Func<bool>? targetAuthority = null)
    {
        BringControlIntoView(control, () => !_disposed && !control.IsDisposed &&
            control.AttachmentVersion == attachmentVersion && IsInRoot(control) &&
            (!requireFocused || ReferenceEquals(_focusedControl, control)) && (targetAuthority?.Invoke() ?? true));
    }

    private static (double X, double Y) GetRevealDelta(LogicalBounds target, LogicalBounds viewport) =>
        (target.Width > viewport.Width ? target.X - viewport.X :
            target.X < viewport.X ? target.X - viewport.X :
            target.Right > viewport.Right ? target.Right - viewport.Right : 0,
         target.Height > viewport.Height ? target.Y - viewport.Y :
            target.Y < viewport.Y ? target.Y - viewport.Y :
            target.Bottom > viewport.Bottom ? target.Bottom - viewport.Bottom : 0);

    internal bool BringControlIntoView(Control control, Func<bool> isCurrent)
    {
        static bool IsUsable(LogicalBounds bounds) => double.IsFinite(bounds.X) && double.IsFinite(bounds.Y) &&
            double.IsFinite(bounds.Width) && bounds.Width > 0 && double.IsFinite(bounds.Height) && bounds.Height > 0 &&
            double.IsFinite(bounds.Right) && double.IsFinite(bounds.Bottom);
        static LogicalBounds IntersectAxes(LogicalBounds target, LogicalBounds viewport, bool horizontal, bool vertical)
        {
            double left = horizontal ? Math.Max(target.X, viewport.X) : target.X;
            double top = vertical ? Math.Max(target.Y, viewport.Y) : target.Y;
            double right = horizontal ? Math.Min(target.Right, viewport.Right) : target.Right;
            double bottom = vertical ? Math.Min(target.Bottom, viewport.Bottom) : target.Bottom;
            return new(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
        }
        bool Ready() => !_disposed && !_updating && !_modelDirty && !_stateChanged &&
            _usesBlockLayout && _completedBlockLayout is not null;
        bool HorizontalAllowed(UiElement viewport) => viewport.Parent is not UiElement owner ||
            owner.AllowsHorizontalScrollForBringIntoView(viewport);
        if (!Ready() || !isCurrent() || _completedBlockLayout is not { } layout ||
            !layout.TryGetProjectedBounds(control, out LayoutBox initialTarget) || !IsUsable(initialTarget.BorderBox)) return false;
        var viewports = new List<UiElement>();
        for (UiElement? current = control.Parent as UiElement; current is not null; current = current.Parent as UiElement)
            if (layout.TryGetScrollState(current, out var state) && (state.ModeX == OverflowMode.Auto || state.ModeY == OverflowMode.Auto)) viewports.Add(current);
        bool SameViewportChain(BlockLayoutResult currentLayout)
        {
            int index = 0;
            for (UiElement? current = control.Parent as UiElement; current is not null; current = current.Parent as UiElement)
            {
                if (!currentLayout.TryGetScrollState(current, out var state) ||
                    (state.ModeX != OverflowMode.Auto && state.ModeY != OverflowMode.Auto)) continue;
                if (index == viewports.Count || !ReferenceEquals(current, viewports[index])) return false;
                index++;
            }
            return index == viewports.Count;
        }
        bool TryGetUsableViewport(BlockLayoutResult currentLayout, UiElement viewport,
            out LogicalBounds usable,
            out (OverflowMode ModeX, double ExtentX, double Width, double OffsetX,
                OverflowMode ModeY, double ExtentY, double Height, double OffsetY) scrollState)
        {
            usable = default;
            scrollState = default;
            DisplayTransform transform = GetDisplayTransform(currentLayout, viewport);
            if (!transform.IsInvertible || !currentLayout.TryGetProjectedBounds(viewport, out LayoutBox view) ||
                !IsUsable(view.ContentBox) || !currentLayout.TryGetProjectedClip(viewport, out LogicalBounds clip) ||
                !double.IsFinite(clip.X) || !double.IsFinite(clip.Y) || !double.IsFinite(clip.Width) ||
                !double.IsFinite(clip.Height) || !double.IsFinite(clip.Right) || !double.IsFinite(clip.Bottom) ||
                !currentLayout.TryGetScrollState(viewport, out scrollState) ||
                !double.IsFinite(scrollState.Width) || scrollState.Width <= 0 ||
                !double.IsFinite(scrollState.Height) || scrollState.Height <= 0) return false;
            usable = view.ContentBox;
            return true;
        }
        bool TryCheckCompletedThrough(BlockLayoutResult currentLayout, int lastViewport)
        {
            if (!currentLayout.TryGetProjectedBounds(control, out LayoutBox target) || !IsUsable(target.BorderBox)) return false;
            LogicalBounds reveal = target.BorderBox;
            for (int inner = 0; inner <= lastViewport; inner++)
            {
                UiElement viewport = viewports[inner];
                if (!TryGetUsableViewport(currentLayout, viewport, out LogicalBounds usable, out var state)) return false;
                bool horizontal = state.ModeX == OverflowMode.Auto && HorizontalAllowed(viewport);
                bool vertical = state.ModeY == OverflowMode.Auto;
                (double dx, double dy) = GetRevealDelta(reveal, usable);
                if (!double.IsFinite(dx) || !double.IsFinite(dy) || horizontal && dx != 0 || vertical && dy != 0) return false;
                reveal = IntersectAxes(reveal, usable, horizontal, vertical);
                if (reveal.Width <= 0 && horizontal || reveal.Height <= 0 && vertical) return false;
            }
            return true;
        }

        for (int index = 0; index < viewports.Count; index++)
        {
            if (!Ready() || !isCurrent() || _completedBlockLayout is not { } currentLayout ||
                !SameViewportChain(currentLayout) || !currentLayout.TryGetProjectedBounds(control, out LayoutBox target) ||
                !IsUsable(target.BorderBox) || !TryGetUsableViewport(currentLayout, viewports[index], out LogicalBounds usable, out var state)) return false;
            LogicalBounds reveal = target.BorderBox;
            for (int inner = 0; inner < index; inner++)
            {
                if (!TryGetUsableViewport(currentLayout, viewports[inner], out LogicalBounds innerUsable, out var innerState)) return false;
                bool innerX = innerState.ModeX == OverflowMode.Auto && HorizontalAllowed(viewports[inner]);
                bool innerY = innerState.ModeY == OverflowMode.Auto;
                (double innerDx, double innerDy) = GetRevealDelta(reveal, innerUsable);
                if (!double.IsFinite(innerDx) || !double.IsFinite(innerDy) || innerX && innerDx != 0 || innerY && innerDy != 0) return false;
                reveal = IntersectAxes(reveal, innerUsable, innerX, innerY);
                if (reveal.Width <= 0 && innerX || reveal.Height <= 0 && innerY) return false;
            }
            bool horizontal = state.ModeX == OverflowMode.Auto && HorizontalAllowed(viewports[index]);
            bool vertical = state.ModeY == OverflowMode.Auto;
            (double dx, double dy) = GetRevealDelta(reveal, usable);
            if (!double.IsFinite(dx) || !double.IsFinite(dy)) return false;
            if (!horizontal) dx = 0;
            if (!vertical) dy = 0;
            if (dx != 0 || dy != 0)
            {
                if (!isCurrent()) return false;
                DisplayTransform viewportTransform = GetDisplayTransform(currentLayout, viewports[index]);
                if (!viewportTransform.IsInvertible) return false;
                viewports[index].ScrollBy(dx / viewportTransform.ScaleX, dy / viewportTransform.ScaleY);
                if (!isCurrent()) return false;
                for (int refresh = 0; refresh < 3 && (_modelDirty || _stateChanged); refresh++)
                {
                    if (!isCurrent()) return false;
                    try { EnsureCurrent(); }
                    catch (ObjectDisposedException) when (_disposed) { return false; }
                    if (!isCurrent()) return false;
                }
            }
            if (!Ready() || !isCurrent() || _completedBlockLayout is not { } refreshed ||
                !SameViewportChain(refreshed) || !TryCheckCompletedThrough(refreshed, index)) return false;
        }
        return Ready() && isCurrent() && _completedBlockLayout is { } finalLayout &&
            finalLayout.TryGetProjectedClip(control, out LogicalBounds finalClip) && IsUsable(finalClip);
    }

    private static LogicalBounds IntersectBounds(LogicalBounds first, LogicalBounds second)
    {
        double left = Math.Max(first.X, second.X), top = Math.Max(first.Y, second.Y);
        double right = Math.Min(first.Right, second.Right), bottom = Math.Min(first.Bottom, second.Bottom);
        return right <= left || bottom <= top ? new(left, top, 0, 0) : new(left, top, right - left, bottom - top);
    }

    internal LogicalBounds GetContentBounds(Control control)
    {
        if (_usesBlockLayout && _completedBlockLayout is { } layout && layout.TryGetDisplayBounds(control, out LayoutBox box))
            return box.ContentBox;
        if (!_usesBlockLayout && control is CustomControl)
        {
            LogicalBounds placementBounds = GetBounds(control);
            return GetManualCustomContentBounds(placementBounds, control.CaptureExtensionPadding());
        }
        return GetBounds(control);
    }

    private static LogicalBounds GetManualCustomContentBounds(LogicalBounds placement, CustomContentPadding padding) =>
        new(placement.X + padding.Left, placement.Y + padding.Top,
            Math.Max(0, placement.Width - padding.Left - padding.Right),
            Math.Max(0, placement.Height - padding.Top - padding.Bottom));

    internal bool RefreshOwnedButtonCheckboxCompletion(DisableRevisionStamp? disableStamp)
    {
        if (_disposed || disableStamp is not { IsCurrent: true }) return false;
        try { EnsureCurrent(); }
        catch (ObjectDisposedException) when (_disposed) { return false; }
        return !_disposed;
    }

    internal bool IsOwnedButtonRetiredInputCurrent(InputOwner owner, Button button, long attachment,
        long retiredInteraction, long retiredInput, long focusRevision, DisableRevisionStamp? disableStamp) =>
        !_disposed && _inputOwner == InputOwner.None && _activeControl is null && _activeButton is null &&
        _interactionGeneration == retiredInteraction && _inputRevision == retiredInput &&
        _keyboardFocusRevision == focusRevision && disableStamp is { IsCurrent: true } &&
        (owner != InputOwner.Space || _keyboardFocused && ReferenceEquals(_focusedControl, button) &&
            IsCurrentKeyboardTarget(button, attachment));

    internal bool IsOwnedButtonControlEnabled(Button button) => IsEnabled(button);

    internal bool IsOwnedButtonSettledRowCurrent(Button button) => !_disposed && !_modelDirty &&
        IsVisibleForInput(button) && HasPlacement(button);

    internal bool IsOwnedButtonReleaseHitCurrent(Button button, double x, double y, InputOwner owner,
        long attachment, long retiredInteraction, long retiredInput, long focusRevision,
        DisableRevisionStamp? disableStamp)
    {
        if (_disposed) return false;
        try { EnsureCurrent(); }
        catch (ObjectDisposedException) when (_disposed) { return false; }
        return !_disposed && _activeInputPressIdentity is null && _inputOwner == InputOwner.None &&
            _activeControl is null && _inputRevision == retiredInput && _interactionGeneration == retiredInteraction &&
            _keyboardFocusRevision == focusRevision && button.AttachmentVersion == attachment &&
            owner == InputOwner.Mouse && disableStamp is { IsCurrent: true } && !button.IsDisposed &&
            IsInRoot(button) && _controls.Contains(button, ReferenceEqualityComparer.Instance) && IsEnabled(button) &&
            IsVisibleForInput(button) && HasPlacement(button) && IsPlacementHit(button, x, y) &&
            ReferenceEquals(HitTest(x, y), button);
    }

    internal bool IsOwnedButtonCompletedClickCurrent(Button button, long attachment, long retiredInteraction,
        DisableRevisionStamp? disableStamp, double x, double y) =>
        !_disposed && disableStamp is { IsCurrent: true } && _inputOwner == InputOwner.None &&
        _activeControl is null && _activeButton is null && _interactionGeneration == retiredInteraction &&
        !button.IsDisposed && button.AttachmentVersion == attachment && IsEnabled(button) &&
        IsVisibleForInput(button) && HasPlacement(button) && IsPlacementHit(button, x, y) &&
        ReferenceEquals(HitTest(x, y), button) && ReferenceEquals(_focusedControl, button) && IsFocusedCurrent(button);

    private bool IsCurrentKeyboardTarget(Control control) => IsCurrentKeyboardTarget(control, control.AttachmentVersion);

    private bool IsCurrentKeyboardTarget(Control control, long attachmentVersion) => !_disposed && !control.IsDisposed &&
        control.AttachmentVersion == attachmentVersion && IsInRoot(control) &&
        ContainsCurrentControl(control) && IsEnabled(control) && HasPlacement(control) &&
        !TabView.TryGetHiddenPageOwner(this, control, out _);

    private static bool IsListViewEnabled(ListView view) => !view.IsDisposed && view.IsEnabled && !HasDisabledControlAncestor(view);
    private bool IsEnabled(Control control)
    {
        if (control.IsDisposed || !ControlEnabledState.AreParticipatingOwnersEnabled(control)) return false;
        if (control is IControlPointerGestureTarget { RequiresEnabledControl: true } && !control.IsEnabled) return false;
        UiNode? directParent = control.Parent;
        if (directParent is UiElement directOwner && directOwner.TryGetOwnedPartInputEnabled(control, this,
            out bool directPartEnabled) && !directPartEnabled) return false;
        for (UiNode? node = directParent?.Parent; node is not null; node = node.Parent)
            if (node is UiElement owner && owner.OwnsInputPart(control) &&
                owner.TryGetOwnedPartInputEnabled(control, this, out bool ownerPartEnabled) && !ownerPartEnabled) return false;
        if (control.TryGetOwnedPartInputEnabled(control, this, out bool selfPartEnabled))
            return selfPartEnabled;
        if (control.ResolvePressTarget() is not null)
            return control.IsInputEligible;
        return (control.ResolveInputFocusTarget() is null && !control.IsCompositeFocusTarget) || control.IsInputEligible;
    }

    private DisableRevisionStamp CaptureDisableRevisionStamp(Control control, Control? labelTarget = null)
    {
        var dependencies = new HashSet<UiElement>(ReferenceEqualityComparer.Instance);
        void Add(UiElement? element) { if (element is not null) dependencies.Add(element); }
        control.CollectDisableDependencies(control, DisableRevisionDependencyContext.Direct, Add);
        ControlEnabledState.CollectDisabledOwnerDependencies(control, Add);
        if (labelTarget is not null)
        {
            labelTarget.CollectDisableDependencies(labelTarget, DisableRevisionDependencyContext.LabelTarget, Add);
            ControlEnabledState.CollectDisabledOwnerDependencies(labelTarget, Add);
        }
        return new DisableRevisionStamp(dependencies.Select(element => (element, element.DisableRevision, element.AttachmentVersion)).ToArray());
    }

    private DisableRevisionStamp CaptureDisableRevisionStamp(UiElement element)
    {
        var dependencies = new HashSet<UiElement>(ReferenceEqualityComparer.Instance);
        void Add(UiElement? dependency) { if (dependency is not null) dependencies.Add(dependency); }
        Add(element);
        element.CollectDisableDependencies(element, DisableRevisionDependencyContext.Direct, Add);
        ControlEnabledState.CollectDisabledOwnerDependencies(element, Add);
        return new DisableRevisionStamp(dependencies.Select(dependency =>
            (dependency, dependency.DisableRevision, dependency.AttachmentVersion)).ToArray());
    }

    private static DisableRevisionStamp? CaptureOwnedEditorDisableRevisionStamp(Control? control)
    {
        if (control is null) return null;
        var dependencies = new HashSet<UiElement>(ReferenceEqualityComparer.Instance);
        bool contributed = false;
        for (UiNode? node = control.Parent; node is not null; node = node.Parent)
            if (node is UiElement owner && owner.TryCollectPrivateTextDisableDependencies(control, element => dependencies.Add(element)))
            {
                contributed = true;
                break;
            }
        int ownerCount = dependencies.Count;
        ControlEnabledState.CollectDisabledOwnerDependencies(control, owner => dependencies.Add(owner));
        contributed |= dependencies.Count != ownerCount;
        return contributed
            ? new DisableRevisionStamp(dependencies.Select(element => (element, element.DisableRevision, element.AttachmentVersion)).ToArray())
            : null;
    }

    internal static DisableRevisionStamp CaptureUiElementDisableRevisionStamp(UiElement element)
    {
        List<(UiElement Element, long Revision, long AttachmentVersion)> entries = [];
        for (UiNode? node = element; node is not null; node = node.Parent)
            if (node is UiElement ancestor) entries.Add((ancestor, ancestor.DisableRevision, ancestor.AttachmentVersion));
        return new DisableRevisionStamp(entries.ToArray());
    }

    private bool HandlePrivateEditorFocusDeparture(NumericFocusDisposition disposition)
    {
        if (_focusedControl is not { IsDisposed: false } editor || !editor.HasPrivateInputFocusDeparture ||
            editor.Parent is not UiElement { IsDisposed: false } owner || !owner.OwnsInputPart(editor) ||
            disposition == NumericFocusDisposition.Commit && (!owner.IsEnabled || !IsInRoot(owner))) return true;
        long focusRevision = _keyboardFocusRevision, interaction = _interactionGeneration, attachment = owner.AttachmentVersion;
        editor.NotifyOwnedInputFocusLeaving(disposition, nextFocusTarget: null);
        if (_disposed || editor.IsDisposed) return false;
        if (owner.IsDisposed || owner.AttachmentVersion != attachment ||
            _keyboardFocusRevision != focusRevision || _interactionGeneration != interaction ||
            !ReferenceEquals(editor.Parent, owner) || !owner.OwnsInputPart(editor) || !ReferenceEquals(_focusedControl, editor)) return false;
        return true;
    }

    private bool IsLogicalFocusOwnerEnabled(UiElement owner) =>
        owner.IsLogicalFocusOwnerEnabled(IsInRoot(owner));

    internal bool IsEnabled(DataGrid grid) => !grid.IsDisposed && grid.IsEnabled && IsInRoot(grid) &&
        ContainsCurrentElement(grid);

    private bool IsCurrent(Control control) => IsCurrent(control, _activeAttachmentVersion);

    private bool IsCurrent(Control control, long attachmentVersion) => !_disposed && control.AttachmentVersion == attachmentVersion &&
        IsInRoot(control) && _controls.Contains(control, ReferenceEqualityComparer.Instance) && IsEnabled(control) && HasPlacement(control);

    private bool IsFocusedCurrent(Control control) => !_disposed && control.AttachmentVersion == _focusedAttachmentVersion &&
        IsInRoot(control) && _controls.Contains(control, ReferenceEqualityComparer.Instance) && IsEnabled(control) && HasPlacement(control);

    private static HashSet<Control> ValidatePlacements(IReadOnlyList<ControlPlacement> placements, Control[]? orderedControls = null)
    {
        var seen = new HashSet<Control>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < placements.Count; i++)
        {
            Control? control = placements[i].Control;
            if (control is null) throw new ArgumentException("Placements cannot contain a null control.", nameof(placements));
            if (!seen.Add(control)) throw new ArgumentException("A control can appear only once.", nameof(placements));
            if (orderedControls is not null) orderedControls[i] = control;
        }
        return seen;
    }

    private struct RootControlMembership
    {
        private Control[]? _snapshot;
        private HashSet<UiElement>? _members;

        public HashSet<UiElement> GetMembers(Control[] controls)
        {
            if (_members is null || !ReferenceEquals(_snapshot, controls))
            {
                _members = new HashSet<UiElement>(controls, ReferenceEqualityComparer.Instance);
                _snapshot = controls;
            }
            return _members;
        }
    }

    private static void EnsurePlacementsBelongToTree(IEnumerable<ControlPlacement> placements, IReadOnlySet<UiElement> members)
    {
        foreach (var placement in placements)
        {
            if (placement.Control is null) throw new ArgumentException("Placements cannot contain a null control.", nameof(placements));
            if (!members.Contains(placement.Control)) throw new ArgumentException("A placement refers to a Control outside the UI root.", nameof(placements));
        }
    }


    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(ControlCoordinator));
    }

    private void CancelQueuedPopupRequest()
    {
        PopupOpenRequest? queued = _queuedPopupOpenRequest;
        if (queued is null) return;
        _queuedPopupOpenRequest = null;
        queued.Cancel();
        queued.Dispose();
    }

    private void VerifyOwnerThread()
    {
        if (_ownerThreadId != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("The control coordinator can only be accessed from its owning thread.");
    }

    internal enum NumericFocusDisposition { Commit, Cancel, Preserve }
    internal enum InputOwner { None, Mouse, Space }
}

internal enum RangeControlKey { Left, Right, Up, Down, PageUp, PageDown, Home, End }
