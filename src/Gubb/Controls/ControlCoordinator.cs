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
    private sealed record PendingGridDraftFocus(DataGrid Grid, Control Source, TextBox Target, long RowIdentity,
        int Column, long GridAttachment, long GridDisableRevision, long RowGeneration, long LockGeneration,
        long DetachedSourceAttachment, long SourceEditGeneration, long TargetEditGeneration,
        long TargetAttachment, long FocusRevision, long InputRevision, long InteractionGeneration);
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
        private readonly record struct PreparedTextKey(string Text, string? FontFamily, long FontSizeBits, long AvailableWidthBits, FontWeight Weight);
        private readonly record struct MeasuredTextKey(string Text, string? FontFamily, long FontSizeBits, bool Wrap, FontWeight Weight);
        private readonly Dictionary<PreparedTextKey, LinkedListNode<(PreparedTextKey Key, PreparedTextLayout Layout, int Weight)>> _prepared = [];
        private readonly LinkedList<(PreparedTextKey Key, PreparedTextLayout Layout, int Weight)> _preparedLru = [];
        private readonly Dictionary<MeasuredTextKey, LinkedListNode<(MeasuredTextKey Key, TextContentMetrics Metrics)>> _measured = [];
        private readonly LinkedList<(MeasuredTextKey Key, TextContentMetrics Metrics)> _measuredLru = [];
        private int _preparedWeight;

        internal PreparedTextLayout Prepare(string text, string? fontFamily, double fontSize, double availableWidth,
            FontWeight fontWeight = FontWeight.Normal)
        {
            PlainTextPreparer provider = prepareProvider!;
            if (text is null || text.Length > MaximumPreparedTextCacheTextLength ||
                fontFamily is { Length: > MaximumCachedFontFamilyLength })
                return provider(text!, fontFamily, fontSize, availableWidth, fontWeight);

            var key = new PreparedTextKey(text, fontFamily, BitConverter.DoubleToInt64Bits(fontSize),
                BitConverter.DoubleToInt64Bits(availableWidth), fontWeight);
            if (_prepared.TryGetValue(key, out LinkedListNode<(PreparedTextKey Key, PreparedTextLayout Layout, int Weight)>? cached))
            {
                _preparedLru.Remove(cached);
                _preparedLru.AddFirst(cached);
                return cached.Value.Layout;
            }

            PreparedTextLayout? prepared = provider(text, fontFamily, fontSize, availableWidth, fontWeight);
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
            FontWeight weight, object? fontFamilyRequestIdentity)
        {
            TextContentMeasurer provider = measureProvider!;
            // An explicit assignment must reach the provider even when matching style metrics are cached.
            if (fontFamilyRequestIdentity is not null)
                return provider(text, fontFamily, fontSize, wrap, weight, fontFamilyRequestIdentity);

            if (text is null || text.Length > MaximumCachedPlainTextLength ||
                fontFamily is { Length: > MaximumCachedFontFamilyLength })
                return provider(text!, fontFamily, fontSize, wrap, weight);

            var key = new MeasuredTextKey(text, fontFamily, BitConverter.DoubleToInt64Bits(fontSize), wrap, weight);
            if (_measured.TryGetValue(key, out LinkedListNode<(MeasuredTextKey Key, TextContentMetrics Metrics)>? cached))
            {
                _measuredLru.Remove(cached);
                _measuredLru.AddFirst(cached);
                return cached.Value.Metrics;
            }

            TextContentMetrics metrics = provider(text, fontFamily, fontSize, wrap, weight);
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
    private sealed class RootMembershipIndex(UiElement[] elements, Control[] controls, long revision)
    {
        internal UiElement[] Elements { get; } = elements;
        internal Control[] Controls { get; } = controls;
        internal long Revision { get; } = revision;
        internal HashSet<UiElement> Members { get; } = new(elements, ReferenceEqualityComparer.Instance);
    }

    private readonly UiRoot _root;
    private readonly RootPresentationTransitions _presentationTransitions;
    private int? _traceIdentity;
    private readonly bool _ownsRoot;
    private readonly bool _usesBlockLayout;
    private readonly bool _deferredManualLayout;
    private readonly Action _changed;
    private readonly Action<UiNode, UiChangeKind>? _classifiedChanged;
    private long _visualSerial;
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
    private readonly InlineTextMaxContentMeasurer? _measureInlineMaxContent;
    private readonly InlineTextIntrinsicMeasurer? _measureInlineIntrinsic;
    private BlockLayoutResult? _completedBlockLayout;
    private readonly int _ownerThreadId;
    internal Func<Control, bool>? FocusAdmission { get; set; }
    internal Action<Control?, bool>? PickerPointerTargetObserved { get; set; }
    internal Action<double, double>? PickerPointerMoved { get; set; }
    internal Action? PickerActivationInvalidated { get; set; }
    private readonly StyleResolver _styleResolver = new();
    private DataGrid? _pendingGridRowsStyleUpdate;
    private DataGrid? _activeGridRowsStyleUpdate;
    private bool _activeGridRowsStyleUpdateValid;
    private List<UiElement.LocalStyleMutationBatch>? _pendingLocalGeometryBatches;
    private UiElement.LocalGeometryStyleNotification? _pendingSplitLocalGeometry;
    private bool _pendingLocalGeometryStyleValid;
    private UiChangeKind _pendingLocalGeometryStyleReasons;
    private int _pendingLocalGeometryNotificationCount;
    private long _pendingLocalGeometryChangeVersion;
    private long _pendingLocalGeometryModelRevision;
    private long _pendingLocalGeometryRootAttachment;
    private HashSet<UiElement>? _activeGridRowsTouched;
    private bool _processingClassifiedChange;
    private long _hoverRevision;
    private readonly List<ControlPlacement> _placements = [];
    private IReadOnlySet<Control>? _blockPlacementMembers;
    private UiElement[] _elements = [];
    private Control[] _controls = [];
    private RootMembershipIndex? _rootMembershipIndex;
    private long _rootMembershipRevision = long.MinValue;
    private HashSet<Control> _committedVisibleControls = new(ReferenceEqualityComparer.Instance);
    private HashSet<Control>? _candidateVisibleControls;
    private Func<LogicalBounds, IReadOnlyList<ControlPlacement>>? _layout;
    private LogicalBounds _viewport;
    private Control? _spaceTarget;
    private Control? _focusedControl;
    private PendingGridDraftFocus? _pendingGridDraftFocus;
    private GridClickCandidate? _gridClickCandidate;
    private GridPointerPress? _activeGridPointerPress;
    private long _gridPrimaryPressGeneration;
    private TreeView? _focusedTree;
    private TreeNode? _focusedTreeNode;
    private ListBox? _focusedList;
    private ListItem? _focusedListItem;
    private ListView? _focusedListView;
    private ListViewItem? _focusedListViewItem;
    private ListView? _applyingListViewFocusIntentOwner;
    private long _applyingListViewFocusIntentGeneration;
    private long _focusedAttachmentVersion;
    private TabView? _focusedTabHeaderOwner;
    private Button? _focusedTabHeader;
    private int _focusedTabHeaderIndex = -1;
    private long _focusedTabHeaderOwnerAttachmentVersion;
    private long _focusedTabHeaderAttachmentVersion;
    private long _focusedTabHeaderSelectionRevision;
    private TabHeaderStripCapture? _activeTabHeaderStripCapture;
    private TabHeaderSelectionRepairReceipt? _tabHeaderSelectionRepairReceipt;
    private FocusRequestReconciliation? _focusRequestReconciliation;
    private long _keyboardFocusRevision;
    private DropDownOpenRequest? _dropDownKeyboardFocusSuspension;
    private long _inputRevision;
    private long _clipboardReadSerial;
    private long _editorSelectionGestureSequence;
    private long _activeEditorSelectionGestureGeneration;
    private Control? _activeControl;
    private long _activeAttachmentVersion;
    private DisableRevisionStamp? _activeDisableRevisionStamp;
    private TextWordClickCandidate? _textWordClickCandidate;
    private TextWordClickPress? _textWordClickPress;
    private Button? _activeButton;
    private CalendarButtonSnapshot? _activeCalendarSnapshot;
    private long _nextCalendarCaptureId;
    private ToolBarStamp? _activeToolBarStamp;
    private long _nextToolBarStampId;
    private Control? _activeActivatableControl;
    private long _activeLinkInputRevision;
    private long _activeLinkFocusRevision;
    private long _activeLinkInteractionGeneration;
    private long _activeLinkEligibilityRevision;
    private long _activeMenuBarFocusRevision;
    private long _activeMenuBarInputRevision;
    private long _activeMenuBarInteractionGeneration;
    private long _activeMenuBarRegistrationId;
    private long _activeMenuBarOperationSerial;
    private MenuInputState _activeMenuBarCaptureState;
    private MenuInputState _activeMenuBarCaptureOriginState;
    private MenuBarPointerReturnFocusReceipt? _menuBarPointerReturnFocusReceipt;
    private Button? _dispatchingMenuBarSpaceHeader;
    private long _dispatchingMenuBarSpaceRegistrationId;
    private long _dispatchingMenuBarSpaceOperationSerial;
    private long _menuBarSpaceDispatchSequence;
    private TreeView? _activeTreeCapture;
    private long _activeTreeCaptureRevision;
    private long _activeTreeCaptureAttachment;
    private TreeNode? _activeTreeCaptureNode;
    private Button? _activeTreeCaptureRow;
    private long _activeTreeCaptureRowAttachment;
    private TreeNode? _activeTreeCaptureSelection;
    private bool _activeTreeCaptureCheckBoxes;
    private bool _activeTreeCaptureChecked;
    private bool _activeTreeToggleIntent;
    private ListBox? _activeListCapture;
    private long _activeListCaptureRevision;
    private long _activeListCaptureAttachment;
    private ListItem? _activeListCaptureItem;
    private Button? _activeListCaptureRow;
    private long _activeListCaptureRowAttachment;
    private ListItem[] _activeListCaptureSelection = [];
    private ListItem? _activeListCaptureAnchor;
    private double _activeListCapturePressX, _activeListCapturePressY;
    private bool _activeListCaptureCheckBoxes;
    private bool _activeListCaptureChecked;
    private bool _activeListCaptureShift, _activeListCaptureControl;
    private bool _activeListCaptureUnmodified;
    private bool _activeListCaptureDragged;
    private bool _activeListToggleIntent;
    private ListView? _activeListViewCapture;
    private ListViewItem? _activeListViewCaptureItem;
    private ListViewRow? _activeListViewCaptureRow;
    private long _activeListViewCaptureRevision;
    private long _activeListViewCaptureAttachment;
    private long _activeListViewCaptureLifecycleGeneration;
    private long _activeListViewCaptureRowAttachment;
    private long _activeListViewCaptureFocusRevision;
    private long _activeListViewCaptureInteractionGeneration;
    private long _activeListViewCaptureInputRevision;
    private long _activeListViewCaptureViewEligibilityGeneration;
    private long _activeListViewCaptureRowEligibilityGeneration;
    private ListViewCheckAdmission? _activeListViewCheckAdmission;
    private ListViewRowGestureAdmission? _activeListViewRowGestureAdmission;
    private bool _activeListViewGestureShift, _activeListViewGestureControl;
    private long _nextListViewCaptureGeneration;
    private long _activeListViewCaptureGeneration;
    private ListViewResizeCapture? _activeListViewResizeCapture;
    private ListViewHeaderClickCapture? _activeListViewHeaderClickCapture;
    private NumericUpDown? _activeNumericCapture;
    private Control? _activeNumericPart;
    private long _activeNumericCaptureAttachment;
    private long _activeNumericPartAttachment;
    private long _activeNumericInputGeneration;
    private DomainUpDownSpinnerPress? _activeDomainUpDownSpinnerPress;
    private NumericRepeatPress? _numericRepeatPress;
    private NumericRepeatPress? _retiredNumericRepeatPress;
    private Action<NumericRepeatPress, bool>? _numericRepeatChanged;
    private ComboBox? _activeComboCapture;
    private Control? _activeComboPart;
    private long _activeComboCaptureAttachment, _activeComboPartAttachment, _activeComboValueRevision;
    private CheckBox? _activeCheckBox;
    private ToggleButton? _activeToggleButton;
    private long _activeToggleFocusRevision, _activeToggleInputRevision, _activeToggleInteractionGeneration;
    private long _activeToggleCaptureId, _nextToggleCaptureId;
    private readonly record struct ToggleCapture(ToggleButton Button, InputOwner Owner, long AttachmentVersion,
        long FocusRevision, long InputRevision, long InteractionGeneration, long CaptureId);
    internal readonly record struct DisableRevisionStamp((UiElement Element, long Revision, long AttachmentVersion)[] Entries)
    {
        internal bool IsCurrent => Entries.All(entry => entry.Element.DisableRevision == entry.Revision &&
            entry.Element.AttachmentVersion == entry.AttachmentVersion);
    }
    internal readonly record struct TypeAheadAncestorStamp(UiElement Element, UiNode? Parent, long AttachmentVersion,
        long DisableRevision, long DragEligibilityRevision);
    private readonly record struct FocusPathStamp(UiElement Element, UiNode? Parent, long AttachmentVersion, long DisableRevision);
    private sealed record ListViewResizeAdmission(ListView View, ListViewRow Header, ListViewColumnWidths Widths,
        TypeAheadAncestorStamp[] Ancestry, ListViewResizeGeometry Geometry, long ViewRevision, long ViewAttachment, long ViewLifecycle,
        long ViewEligibility, long HeaderAttachment, long HeaderEligibility, long InputRevision, long InteractionGeneration,
        long FocusRevision, bool KeyboardFocused, Control? FocusedControl, long FocusedAttachment);
    private sealed record ListViewHeaderClickCapture(ListViewResizeAdmission Admission, int Column, long ViewRevision,
        long InputRevision, long InteractionGeneration, long FocusRevision, bool HasHostViewport, LogicalBounds HostViewport);
    private readonly record struct ListViewResizeGeometry(LogicalBounds HeaderBounds, LogicalBounds DrawingBounds, LogicalBounds Clip);
    internal readonly record struct TestingListViewResizeGeometrySnapshot(LogicalBounds HeaderBounds,
        LogicalBounds DrawingBounds, LogicalBounds Clip, LogicalBounds HostViewport, bool HasHostViewport,
        ListViewColumnWidths Widths, long Revision, long AttachmentVersion);
    private readonly record struct ListViewCheckGeometry(LogicalBounds RowBorderBounds, LogicalBounds RowContentBounds, LogicalBounds Clip,
        LogicalBounds FirstCellSlot, LogicalBounds MarkerBounds);
    private readonly record struct ListViewCheckViewport(UiElement Element, long Attachment, LogicalBounds BorderBounds,
        LogicalBounds ContentBounds, LogicalBounds Clip, OverflowMode ModeX, OverflowMode ModeY, double OffsetX, double OffsetY,
        double ExtentX, double ExtentY, double Width, double Height);
    private sealed record ListViewCheckAdmission(ListView View, ListViewItem Item, ListViewRow Row, long ModelRevision,
        ListViewColumnWidths Widths, bool CheckBoxes, bool IsChecked, ListViewCheckGeometry Geometry, bool ToggleIntent,
        long ViewAttachment, long ViewLifecycle, long ViewEligibility, long RowAttachment, long RowEligibility,
        long InputRevision, long FocusRevision, long InteractionGeneration, bool HasHostViewport, LogicalBounds HostViewport,
        bool UsesBlockLayout, LogicalBounds LayoutViewport,
        IReadOnlyList<ListViewCheckViewport> Viewports);
    private sealed record ListViewRowGestureAdmission(ListView View, ListViewItem Item, ListViewRow Row, long Revision,
        long Attachment, long Lifecycle, ListViewSelectionMode Mode, ListViewItem[] Selection, ListViewItem? Anchor);
    private sealed record DataGridFocusAdmission(DataGrid Grid, Control Editor, int Row, int Column,
        long EditorAttachment, long RowGeneration, long RowsChildStructureRevision, long EditGeneration,
        bool PendingEditAtAdmission, bool EstablishFirstCell)
    {
        internal bool IsCurrent() => Editor.OwnerThreadId == Grid.OwnerThreadId && Editor.AttachmentVersion == EditorAttachment &&
            Grid.EditGeneration == EditGeneration && Grid.HasPendingEdit == PendingEditAtAdmission &&
            Grid.IsCurrentFocusCellControl(Editor, Row, Column, RowGeneration, RowsChildStructureRevision) &&
            (ReferenceEquals(Grid.SelectedEditor, Editor) || EstablishFirstCell && Grid.SelectedEditor is null);
        internal bool EstablishSelection() => !EstablishFirstCell ||
            Grid.EstablishFirstFocusCell(Editor, EditorAttachment, RowGeneration, RowsChildStructureRevision, EditGeneration);
    }
    private sealed record TextWordClickCandidate(Control Owner, LogicalBounds Bounds, LogicalBounds Clip,
        long Attachment, long FocusRevision, long InputRevision, long ControlInputRevision, long TextRevision,
        double HorizontalScroll, double VerticalScroll, object? GeometryIdentity, object LayoutIdentity,
        DisableRevisionStamp DisableStamp,
        PointerClickInfo ClickInfo, double X, double Y);
    private sealed record TextWordClickPress(Control Owner, LogicalBounds Bounds, LogicalBounds Clip,
        long Attachment, long FocusRevision, long InputRevision, long ControlInputRevision, long TextRevision,
        long InteractionGeneration, double HorizontalScroll, double VerticalScroll,
        object? GeometryIdentity, object LayoutIdentity, DisableRevisionStamp DisableStamp,
        PointerClickInfo ClickInfo, double X, double Y, bool IsSecondClick, int WordStart, int WordLength);
    private sealed record GridClickCandidate(DataGrid Grid, Control Target, long RowIdentity, int Column,
        long RowGeneration, long LockGeneration, long Attachment, DisableRevisionStamp DisableStamp,
        DisableRevisionStamp OwnerDisableStamp, long InputRevision, long FocusRevision,
        long InteractionGeneration, long Ticks, double X, double Y);
    private sealed class GridPointerPress(DataGrid grid, Control target, int row, int column, long rowIdentity,
        long rowGeneration, long lockGeneration, long attachment, DisableRevisionStamp? disableStamp,
        DisableRevisionStamp ownerDisableStamp, long focusRevision, long inputRevision,
        long interactionGeneration, long pressSequence, bool hadGridFocus, double x, double y,
        GridClickCandidate? previousClick)
    {
        internal DataGrid Grid { get; } = grid;
        internal Control Target { get; } = target;
        internal int Row { get; } = row;
        internal int Column { get; } = column;
        internal long RowIdentity { get; } = rowIdentity;
        internal long RowGeneration { get; } = rowGeneration;
        internal long LockGeneration { get; } = lockGeneration;
        internal long Attachment { get; } = attachment;
        internal DisableRevisionStamp? DisableStamp { get; } = disableStamp;
        internal DisableRevisionStamp OwnerDisableStamp { get; } = ownerDisableStamp;
        internal long FocusRevision { get; } = focusRevision;
        internal long InputRevision { get; } = inputRevision;
        internal long InteractionGeneration { get; } = interactionGeneration;
        internal long PressSequence { get; } = pressSequence;
        internal bool HadGridFocus { get; } = hadGridFocus;
        internal double X { get; } = x;
        internal double Y { get; } = y;
        internal GridClickCandidate? PreviousClick { get; } = previousClick;
        internal bool Dragged { get; set; }
    }
    private sealed record CompositeFocusPart(Control Target, Func<bool> IsCurrent,
        FocusPathStamp[] Path, DataGridFocusAdmission? GridAdmission);
    private readonly record struct CalendarFocusIntent(Calendar Owner, Calendar.FocusSnapshot Snapshot, long MappingRevision);
    private sealed record TabHeaderStripCapture(TabView Owner, Button Button, UiElement Viewport,
        TypeAheadAncestorStamp[] Ancestry, long OwnerAttachment, long ButtonAttachment, long ViewportAttachment,
        int SelectedIndex, long SelectionRevision, Control? PriorFocus, long PriorFocusAttachment,
        long FocusRevision, long InputRevision, long InteractionGeneration, bool Forward, double ViewportWidth);
    private sealed record TabHeaderStripAdmission(TabView Owner, Button Button, UiElement Viewport,
        TypeAheadAncestorStamp[] Ancestry, long OwnerAttachment, long ButtonAttachment, long ViewportAttachment,
        int SelectedIndex, long SelectionRevision, Control? PriorFocus, long PriorFocusAttachment,
        long FocusRevision, bool KeyboardFocused, long InputRevision, long InteractionGeneration);
    private sealed record TabHeaderSelectionRepairReceipt(TabView.HeaderSelectionRequest Request,
        long InputRevision, int InputOwner, long InteractionGeneration, long FocusRevision,
        Control? FocusedControl, long FocusedAttachment, bool KeyboardFocused,
        bool TransitionInProgress, bool Complete);
    private sealed class FocusRequestReconciliation(MenuInputState before)
    {
        internal MenuInputState Before { get; } = before;
        internal FocusRetirementReceipt? Retirement { get; set; }
        internal FocusHeaderRepairReceipt? HeaderRepair { get; set; }
    }
    private sealed record FocusRetirementReceipt(MenuInputState Before, MenuInputState After,
        Control PriorFocus, long PriorAttachment);
    private sealed record FocusHeaderRepairReceipt(MenuInputState Before, MenuInputState After,
        TabView Owner, long OwnerAttachment, int SelectedIndex, long SelectionRevision, long SelectionRequestIdentity,
        Button Header, long HeaderAttachment);
    private sealed record TabPageRemovalFocusReceipt(long Identity, bool TransitionInProgress, TabView Owner, UiRoot Root, long OwnerAttachment,
        long RootAttachment, long SelectionRevision, long StructureRevision, UiElement Page, long PageAttachment, Button Header,
        long HeaderAttachment, Button CloseButton, long CloseButtonAttachment, Control PriorFocus, long PriorFocusAttachment, long FocusRevision,
        long InputRevision, int InputOwner, long InteractionGeneration);
    private sealed record TabHeaderGesture(TabView Owner, Button Header, long OwnerAttachment,
        long HeaderAttachment, long StructureRevision, long CloseVisibilityGeneration, bool IsCloseButton);
    private sealed record TabReorderPress(TabView Owner, Button Header, int SourceIndex, double PressX, double PressY,
        long OwnerAttachment, long HeaderAttachment, long StructureRevision, long CloseVisibilityGeneration,
        long AllowReorderingGeneration, double ScrollOffset, long InteractionGeneration,
        DisableRevisionStamp OwnerDisableStamp, DisableRevisionStamp HeaderDisableStamp,
        bool LocalReorderAllowed, TabViewDockLink? Link, TabView? TransferPeer)
    {
        internal bool Dragged;
    }
    private readonly record struct TabTransferDrop(TabView Target, long TargetAttachment, long TargetStructureRevision,
        long TargetSelectionRevision, long TargetAllowReorderingGeneration, TabViewDockLink Link);
    private TabReorderPress? _tabReorderPress;
    private TabView? _tabTransferTarget;
    private TabViewDockLink? _tabTransferTargetLink;
    private TabHeaderGesture? _activeTabHeaderGesture;
    private TabPageRemovalFocusReceipt? _tabPageRemovalFocusReceipt;
    private long _nextTabPageRemovalFocusReceiptId;
    private readonly record struct CalendarButtonSnapshot(Calendar Owner, Button Part, DateOnly Date, long OwnerAttachment,
        long OwnerDisableRevision, long PartAttachment, long MappingRevision, long FocusRevision, long InputRevision, long CaptureId = 0);
    private readonly record struct DatePickerPointerCapture(DatePicker Owner, Button Part, long OwnerAttachment,
        long OwnerDisableRevision, long PartAttachment, long ValueRevision, long FocusRevision, long InteractionGeneration);
    private sealed record DomainUpDownSpinnerPress(DomainUpDown Owner, Button Spinner, long OwnerAttachment,
        long SpinnerAttachment, long Revision, long FocusRevision, long InteractionGeneration)
    {
        internal bool Retired;
    }
    private RadioButton? _activeRadioButton;
    private long _activeRadioGroupRevision;
    private long _activeRadioFocusRevision;
    private long _activeRadioInputRevision;
    private long _activeRadioInteractionGeneration;
    private DropDownList? _activeDropDownList;
    private DatePickerPointerCapture? _activeDatePickerCapture;
    private Label? _activeLabel;
    private Control? _activeLabelTarget;
    private long _activeLabelAttachmentVersion;
    private long _activeLabelTargetAttachmentVersion;
    private long _activeLabelAssociationGeneration;
    private long _activeLabelTargetGroupRevision;
    private long _activeLabelFocusRevision;
    private long _activeLabelInteractionGeneration;
    private long _activeLabelInputRevision;
    private Slider? _activeSlider;
    private long _activeSliderInputRevision;
    private long _activeSliderInputReceipt;
    private long _activeSliderFocusRevision;
    private long _activeSliderInteractionGeneration;
    private ScrollBar? _activeScrollBar;
    private EditorScrollCapture? _editorScrollCapture;
    private long _editorScrollGestureSequence;
    private SplitterControl? _activeSplitter;
    private long _nextSplitOperationIdentity;
    private long _activeSplitOperationIdentity;
    private long _lastSplitReleasedOperationIdentity;
    private SplitCaptureGeometry _splitCaptureGeometry;
    private double _splitterGrabOffset;
    private double _sliderGrabOffset;
    private double _scrollBarGrabOffset;
    private bool _scrollBarDragging;
    private ScrollBarCaptureGeometry _scrollBarCaptureGeometry;
    private long _nextListViewScrollCaptureGeneration;
    private long _activeListViewScrollCaptureGeneration;
    private long _activeListViewScrollCaptureInputRevision;
    private long _activeListViewScrollCaptureFocusRevision;
    private long _activeListViewScrollCaptureInteractionGeneration;
    private InputOwner _inputOwner;
    private long _interactionGeneration;
    private long _menuOperationSerial;
    private Button? _menuBarHeader;
    private HashSet<Button> _menuBarHeaders = new(ReferenceEqualityComparer.Instance);
    private long _menuBarRegistrationId;
    private bool _keyboardFocused;
    private bool _modelDirty = true;
    private bool _updating;
    private bool _stateMutation;
    private bool _stateChanged;
    private bool _pointerInside;
    private double _pointerX, _pointerY;
    private bool _disposed;
    private bool _semanticInvocation;
    private bool _hasViewport;
    private bool _hasHostViewport;
    private UiChangeKind _blockInvalidation = UiChangeKind.Unknown;
    private long _blockChangeVersion;
    private (Label Label, UiText Text, long LabelAttachment, long TextAttachment, long RootAttachment,
        long BlockChangeVersion)? _pendingLocalLabelChange;
    private bool _localLabelChangeEligible;
    private long _localLabelPrepareCount;
    private long _localLabelFallbackCount;
    private long _placementReplacementCount;
    private long _visibilityCandidateRefreshCount;
    private long _fullBlockCalculationCount;
    private long _localLabelPrepareTicks;
    private long _fullBlockCalculationTicks;
    private DropDownOpenRequest? _queuedDropDownRequest;
    private readonly object _calendarFocusBindingToken = new();
    private readonly object _tabSelectionBindingToken = new();
    private CalendarFocusIntent? _pendingCalendarFocus;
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
            foreach (var control in initialControls) _root.Add(control);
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
            _root.AttachClassified(OnRootChangedWithOrigin);
            RefreshTree();
            _placements.AddRange(placements);
            EnsurePlacementsBelongToTree(_placements, _controls);
            ResolveStyles();
            _committedVisibleControls = CaptureVisibleControls();
            _modelDirty = false;
        }
        catch
        {
            if (_root.OwnerThreadId.HasValue) _root.Detach();
            if (_ownsRoot)
                foreach (var child in _root.Children.ToArray()) _root.Remove(child);
            throw;
        }
    }

    internal ControlCoordinator(UiRoot root, Action changed, PlainTextPreparer? prepareText = null,
        InlineTextPreparer? prepareInline = null, TextEditorGeometryPreparer? prepareEditor = null,
        TextContentMeasurer? measureText = null, InlineTextMaxContentMeasurer? measureInlineMaxContent = null,
        InlineTextIntrinsicMeasurer? measureInlineIntrinsic = null, TextBoxGeometryPreparer? prepareTextBox = null,
        Action? releaseContentPointerCapture = null, Action<UiNode, UiChangeKind>? classifiedChanged = null)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(changed);
        if (root.OwnerThreadId.HasValue)
            throw new InvalidOperationException("The supplied UI root is already attached to another host.");

        _ownerThreadId = Environment.CurrentManagedThreadId;
        _changed = TrackVisualChange(changed);
        _classifiedChanged = classifiedChanged;
        _releaseContentPointerCapture = releaseContentPointerCapture;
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
            _root.AttachClassified(OnRootChangedWithOrigin);
            RefreshTree();
            ResolveStyles();
            _committedVisibleControls = CaptureVisibleControls();
            _modelDirty = true;
            _root.BindSharedLayout(_freshBlockUpdate);
        }
        catch
        {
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
        _deferredManualLayout = true;
        _modelDirty = true;
        try
        {
            _root.AttachClassified(OnRootChangedWithOrigin);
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
            if (_activeTabHeaderStripCapture is { } tabStripCapture)
                return IsCurrentTabHeaderStripCapture(tabStripCapture);
            if (_inputOwner == InputOwner.Mouse && _activeDisableRevisionStamp is { IsCurrent: false }) return false;
            if (_inputOwner == InputOwner.Mouse && _activeListViewResizeCapture is { } resize)
                return IsCurrentListViewResizeCapture(resize, requireCurrentGeometry: false);
            if (_inputOwner == InputOwner.Mouse && _activeListViewHeaderClickCapture is { } headerClick)
                return IsCurrentListViewHeaderClick(headerClick, requireCurrentGeometry: false);
            if (_inputOwner == InputOwner.Mouse && _activeLabel is { } label && _activeLabelTarget is { } target)
                return IsCurrentLabelCapture(label, target, _activeLabelAttachmentVersion,
                    _activeLabelTargetAttachmentVersion, _activeLabelAssociationGeneration);
            return _inputOwner == InputOwner.Mouse && _activeControl is not null &&
                IsInRoot(_activeControl) && IsEnabled(_activeControl) && HasPlacement(_activeControl);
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
    internal void BindDragDrop(UiDragDrop service)
    {
        VerifyOwnerThread(); ArgumentNullException.ThrowIfNull(service);
        if (_dragDrop is not null) throw new InvalidOperationException("Drag and drop is already bound to this coordinator.");
        _dragDrop = service; service.Bind(this, _measureText);
    }
    internal void SetBenchmarkTraceIdentity(int identity) => _traceIdentity = identity;

    internal bool IsDragElementInRoot(UiElement element) => !_disposed && !element.IsDisposed &&
        !element.IsDetaching && element.OwnerThreadId == _ownerThreadId && IsInRoot(element);

    internal bool IsDragRegistrationEligible(UiElement element, out LogicalBounds bounds)
    {
        VerifyOwnerThread(); bounds = default;
        if (!IsDragElementInRoot(element)) return false;
        EnsureCurrent();
        if (!IsDragElementInRoot(element)) return false;
        for (UiElement? current = element; current is not null; current = current.Parent)
        {
            if (current.IsDisposed || current.IsDetaching || !current.IsEnabled || !IsVisible(current)) return false;
            if (ReferenceEquals(current, _root)) break;
        }
        if (_usesBlockLayout)
        {
            if (_completedBlockLayout is not { } layout || !layout.TryGetDisplayBounds(element, out LayoutBox box) ||
                !layout.TryGetClip(element, out _)) return false;
            bounds = box.BorderBox;
            return true;
        }
        if (element is not Control control) return false;
        int placement = _placements.FindIndex(item => ReferenceEquals(item.Control, control));
        if (placement < 0) return false;
        bounds = _placements[placement].Bounds;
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
            if (_completedBlockLayout is not { } layout || !layout.TryGetDisplayBounds(element, out LayoutBox box) ||
                !layout.TryGetClip(element, out clip)) return false;
            bounds = box.BorderBox;
        }
        else
        {
            if (element is not Control control) return false;
            int index = _placements.FindIndex(item => ReferenceEquals(item.Control, control));
            if (index < 0) return false;
            bounds = _placements[index].Bounds; clip = _placements[index].Clip;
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
        if (_usesBlockLayout && _completedBlockLayout is { } layout)
        {
            IReadOnlyList<UiElement> drawOrder = layout.DrawOrder;
            for (int i = drawOrder.Count - 1; i >= 0; i--)
            {
                UiElement candidate = drawOrder[i];
                if (!IsDragRegistrationEligible(candidate, out _) ||
                    !layout.TryGetDisplayBounds(candidate, out LayoutBox box) || !layout.TryGetClip(candidate, out LogicalBounds candidateClip) ||
                    !candidateClip.Contains(x, y) || !box.BorderBox.Contains(x, y)) continue;
                element = candidate; bounds = box.BorderBox; clip = candidateClip; return true;
            }
        }
        else
        {
            for (int i = _placements.Count - 1; i >= 0; i--)
            {
                Control candidate = _placements[i].Control;
                if (!IsDragRegistrationEligible(candidate, out LogicalBounds placed) || !placed.Contains(x, y) ||
                    !_placements[i].Clip.Contains(x, y)) continue;
                element = candidate; bounds = _placements[i].Bounds; clip = _placements[i].Clip; return true;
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
        bool canInvoke = enabled && !IsNonItemListButton(button) && !IsTreeEmptyButton(button) && !button.IsPressed && _inputOwner == InputOwner.None && !_semanticInvocation;
        description = new ButtonDescription(ButtonSemanticRole.Button, button.SemanticName, enabled, canInvoke);
        return true;
    }

    internal bool TryInvoke(Button button, long? expectedInteractionGeneration = null, Func<bool>? lastAdmission = null)
    {
        VerifyOwnerThread();
        if (_disposed || IsTabPageMutationInProgress() || button is null || button.IsDisposed || button.OwnerThreadId != _ownerThreadId) return false;
        ToolBarStamp? toolbarRequest = CaptureToolBarStamp(button);
        bool ToolBarRequestCurrent() => toolbarRequest is not { } stamp || IsToolBarStampSourceCurrent(stamp);
        EnsureCurrent();
        if (!ToolBarRequestCurrent() || IsNonItemListButton(button) || IsTreeEmptyButton(button) || !IsCurrentButtonForSemantics(button, out long attachmentVersion) || _semanticInvocation ||
            _inputOwner != InputOwner.None || button.IsPressed ||
            expectedInteractionGeneration is long expected && _interactionGeneration != expected) return false;

        _semanticInvocation = true;
        try
        {
            if (!ToolBarRequestCurrent() || !IsCurrentButtonForSemantics(button, out long currentVersion) || currentVersion != attachmentVersion ||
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
        long eligibilityRevision = ((IActivationControl)custom).InputEligibilityRevision;
        if (!custom.IsAttached || !IsInRoot(custom) || !_controls.Contains(custom, ReferenceEqualityComparer.Instance) ||
            !HasPlacement(custom) || custom.AttachmentVersion != attachmentVersion || !IsEnabled(custom) || custom.IsPressed ||
            _semanticInvocation || _inputOwner != InputOwner.None ||
            expectedInteractionGeneration is long expected && _interactionGeneration != expected) return false;
        DisableRevisionStamp? disable = CaptureDisableRevisionStamp(custom);

        _semanticInvocation = true;
        try
        {
            EnsureCurrent();
            if (_disposed || disable is { IsCurrent: false } || custom.IsDisposed || custom.OwnerThreadId != _ownerThreadId ||
                custom.AttachmentVersion != attachmentVersion || ((IActivationControl)custom).InputEligibilityRevision != eligibilityRevision ||
                !custom.IsAttached || !IsInRoot(custom) || !_controls.Contains(custom, ReferenceEqualityComparer.Instance) ||
                !HasPlacement(custom) || !IsEnabled(custom) || custom.IsPressed || _inputOwner != InputOwner.None ||
                expectedInteractionGeneration is long currentExpected && _interactionGeneration != currentExpected ||
                lastAdmission?.Invoke() == false) return false;
            ((IActivationControl)custom).DispatchActivation();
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

    internal bool IsCompletingMenuBarSpaceActivation(Button button, long registrationId, long operationSerial)
    {
        VerifyOwnerThread();
        return ReferenceEquals(_dispatchingMenuBarSpaceHeader, button) &&
            _dispatchingMenuBarSpaceRegistrationId == registrationId &&
            _dispatchingMenuBarSpaceOperationSerial == operationSerial &&
            _menuOperationSerial == operationSerial && _menuBarRegistrationId == registrationId &&
            IsMenuBarHeaderControl(button);
    }

    internal bool IsOwnedMenuBarSpaceCapture(Button button, long registrationId, long originOperationSerial,
        long originFocusRevision, long originInputRevision, long originInteractionGeneration)
    {
        VerifyOwnerThread();
        MenuInputState origin = _activeMenuBarCaptureOriginState;
        MenuInputState capture = _activeMenuBarCaptureState;
        return IsMenuBarHeaderControl(button) && _menuBarRegistrationId == registrationId &&
            ReferenceEquals(_activeButton, button) && ReferenceEquals(_activeControl, button) &&
            _activeMenuBarRegistrationId == registrationId && _activeMenuBarOperationSerial == capture.OperationSerial &&
            _inputOwner == InputOwner.Space && origin.OperationSerial == originOperationSerial &&
            origin.FocusRevision == originFocusRevision && origin.InputRevision == originInputRevision &&
            origin.InteractionGeneration == originInteractionGeneration && origin.KeyboardFocused &&
            ReferenceEquals(origin.Focus, button) && origin.FocusAttachment == button.AttachmentVersion &&
            origin.InputOwnerValue == (int)InputOwner.None && origin.ActiveControl is null &&
            capture.InputOwnerValue == (int)InputOwner.Space && ReferenceEquals(capture.ActiveControl, button) &&
            capture.ActiveAttachment == button.AttachmentVersion && capture.OperationSerial == _menuOperationSerial &&
            IsMenuInputStateCurrent(capture);
    }

    internal bool IsMenuBarHeaderCandidate(Button button)
    {
        VerifyOwnerThread();
        return !_disposed && !button.IsDisposed && button.OwnerThreadId == _ownerThreadId && IsInRoot(button) &&
            NumericOwnerOf(button) is null && !TreeView.TryGetOwnedButton(button, out _, out _, out _) &&
            !ListBox.TryGetOwnedButton(button, out _, out _, out _) &&
            !IsOwnedTabHeader(button);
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
        bool retireCapture = activeHeader is not null &&
            _activeMenuBarRegistrationId == registrationId;
        foreach (Button header in _menuBarHeaders)
            if (!header.IsDisposed) header.SetMenuBarHeaderStyleState(role: false, open: false);
        _menuBarHeaders.Clear();
        _menuBarHeader = null;
        _menuBarRegistrationId = 0;
        if (retireCapture) CancelInput(retiredMenuHeader: activeHeader, retiredMenuRegistrationId: registrationId);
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
        int InputOwnerValue, Control? ActiveControl, long ActiveAttachment, long OperationSerial);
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

    internal readonly record struct MenuBarPointerReturnFocusReceipt(Button Header, long RegistrationId,
        long HeaderAttachment, long OperationSerial, Control? Focus, long FocusAttachment);

    internal bool TryTakeMenuBarPointerReturnFocusReceipt(Button header, long registrationId,
        out (Control? Control, long AttachmentVersion) focus)
    {
        VerifyOwnerThread();
        MenuBarPointerReturnFocusReceipt? receipt = _menuBarPointerReturnFocusReceipt;
        _menuBarPointerReturnFocusReceipt = null;
        if (receipt is not { } value || !ReferenceEquals(value.Header, header) || value.RegistrationId != registrationId ||
            value.HeaderAttachment != header.AttachmentVersion || value.OperationSerial != _menuOperationSerial)
        {
            focus = default;
            return false;
        }
        focus = (value.Focus, value.FocusAttachment);
        return true;
    }

    internal MenuInputState CaptureMenuInputState()
    {
        VerifyOwnerThread();
        return new(this, _focusedControl, _focusedAttachmentVersion, _keyboardFocused, _keyboardFocusRevision,
            _inputRevision, _interactionGeneration, (int)_inputOwner, _activeControl, _activeAttachmentVersion, _menuOperationSerial);
    }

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

    private bool IsOwnedTabHeader(Button button)
    {
        for (UiNode? node = button.Parent; node is not null; node = node.Parent)
            if (node is TabView tabs && tabs.OwnsHeader(button)) return true;
        return false;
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
        return (control, _focusedAttachmentVersion,
            _keyboardFocusRevision, _inputRevision, control is TextBox textBox ? textBox.InputRevision : 0,
            includeTextEditorDisableStamp && control is TextEditor editor
                ? CaptureDisableRevisionStamp(editor)
                : CaptureOwnedEditorDisableRevisionStamp(control));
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

    internal bool IsOrdinaryTextRepeatTarget(Control target)
    {
        VerifyOwnerThread();
        if (FindDataGrid(target) is not null) return false;
        return target switch
        {
            TextEditor => true,
            TextBox textBox => NumericOwnerOf(textBox) is null && DomainOwnerOf(textBox) is null &&
                !(textBox.Parent is ComboBox combo && combo.IsEditor(textBox)),
            _ => false
        };
    }

    internal bool TryRestoreKeyboardFocus(Control? control, long attachmentVersion)
    {
        VerifyOwnerThread(); if (_disposed) return false; EnsureCurrent();
        if (_disposed || control is null || control.IsDisposed || control.AttachmentVersion != attachmentVersion ||
            !IsInRoot(control) || !_controls.Contains(control, ReferenceEqualityComparer.Instance) ||
            !IsEnabled(control) || !HasPlacement(control) || TryGetHiddenPageOwner(control, out _) || FocusAdmission?.Invoke(control) == false) return false;
        bool focusRequestCompleted = SetFocusedControl(control);
        if (!focusRequestCompleted) return false;
        if (_disposed || control.IsDisposed || control.AttachmentVersion != attachmentVersion) return false;
        EnsureCurrent();
        return !_disposed && !control.IsDisposed && control.AttachmentVersion == attachmentVersion &&
            ReferenceEquals(_focusedControl, control) && _focusedAttachmentVersion == attachmentVersion;
    }

    internal bool TryRequestFocus(UiElement requested, Func<bool> hostAuthority) =>
        TryRequestFocus(requested, hostAuthority, allowGridReveal: true);

    private bool TryRequestFocus(UiElement requested, Func<bool> hostAuthority, bool allowGridReveal)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(requested);
        ArgumentNullException.ThrowIfNull(hostAuthority);
        if (requested is Control control) return TryRequestFocus(control, hostAuthority);
        if (_disposed || _updating || requested is not (ListBox or ListView or TreeView or ComboBox or DataGrid) ||
            requested.IsDisposed || requested.OwnerThreadId != _ownerThreadId || !IsInRoot(requested)) return false;
        if (allowGridReveal && requested is DataGrid selectedGridForFocus && selectedGridForFocus.IsLogicalFocusTargetOffscreen())
        {
            MenuInputState revealMenu = CaptureMenuInputState();
            FocusPathStamp[] revealPath = CaptureFocusPath(selectedGridForFocus);
            long revealAttachment = selectedGridForFocus.AttachmentVersion;
            long revealRows = selectedGridForFocus.RowGeneration;
            long revealEdit = selectedGridForFocus.EditGeneration;
            long revealFocusRevision = _keyboardFocusRevision, revealInputRevision = _inputRevision,
                revealInteraction = _interactionGeneration;
            (int Row, int Column)? selectedCell = selectedGridForFocus.SelectedCell;
            int revealRow = selectedCell?.Row ?? 0, revealColumn = selectedCell?.Column ?? 0;
            long revealRowIdentity = selectedGridForFocus.GetCellRowIdentity(revealRow);
            bool RevealAuthorityCurrent() => !_disposed && !_updating && _keyboardFocused && revealMenu.KeyboardFocused &&
                IsMenuInputStateCurrent(revealMenu) && _keyboardFocusRevision == revealFocusRevision &&
                _inputRevision == revealInputRevision && _interactionGeneration == revealInteraction &&
                !selectedGridForFocus.IsDisposed && selectedGridForFocus.AttachmentVersion == revealAttachment &&
                selectedGridForFocus.RowGeneration == revealRows && selectedGridForFocus.EditGeneration == revealEdit &&
                selectedGridForFocus.SelectedCell == selectedCell && selectedGridForFocus.GetCellRowIdentity(revealRow) == revealRowIdentity &&
                IsFocusPathCurrent(revealPath) && IsCompositeOwnerEligible(selectedGridForFocus);
            if (!RevealAuthorityCurrent() || !hostAuthority() || !RevealAuthorityCurrent()) return false;
            if (!selectedGridForFocus.PrepareSelectedCellForFocus()) return false;
            try { EnsureCurrent(); }
            catch (ObjectDisposedException) when (_disposed) { return false; }
            if (!RevealAuthorityCurrent() || !hostAuthority() || !RevealAuthorityCurrent() ||
                selectedGridForFocus.GetFocusCellTarget(revealRow, revealColumn) is null) return false;
            return TryRequestFocus(requested, hostAuthority, allowGridReveal: false);
        }

        long ownerAttachment = requested.AttachmentVersion;
        long ownerStructure = requested.ChildStructureRevision;
        long ownerDisable = requested.DisableRevision, ownerDragEligibility = requested.DragEligibilityRevision;
        FocusPathStamp[] ownerPath = CaptureFocusPath(requested);
        long modelRevision = requested switch
        {
            ListBox list => list.Revision,
            ListView view => view.Revision,
            TreeView tree => tree.Revision,
            ComboBox combo => combo.ValueRevision,
            DataGrid grid => grid.RowGeneration,
            _ => 0
        };
        long listViewLifecycle = requested is ListView listView ? listView.LifecycleGeneration : 0;
        long rowsStructure = requested is DataGrid dataGrid ? dataGrid.RowsChildStructureRevision : 0;
        long gridEditGeneration = requested is DataGrid editGrid ? editGrid.EditGeneration : 0;
        Control? initiallySelectedGridEditor = requested is DataGrid selectedGrid ? selectedGrid.SelectedEditor : null;
        bool gridPendingEdit = requested is DataGrid pendingGrid && pendingGrid.HasPendingEdit;
        Control? initialGridFocusEditor = requested is DataGrid focusGrid
            ? initiallySelectedGridEditor ?? focusGrid.GetFocusCellTarget(0, 0) : null;
        int initialGridFocusRow = -1, initialGridFocusColumn = -1;
        DataGridFocusAdmission? initialGridAdmission = null;
        if (requested is DataGrid initialGrid)
        {
            if (initialGridFocusEditor is { } focusEditor)
            {
                if (focusEditor.IsDisposed || focusEditor.OwnerThreadId != _ownerThreadId ||
                    !initialGrid.OwnsEditor(focusEditor, out initialGridFocusRow, out initialGridFocusColumn)) return false;
                initialGridAdmission = new(initialGrid, focusEditor, initialGridFocusRow, initialGridFocusColumn,
                    focusEditor.AttachmentVersion, modelRevision, rowsStructure, gridEditGeneration, gridPendingEdit,
                    initiallySelectedGridEditor is null);
            }
        }
        MenuInputState initialInput = CaptureMenuInputState();

        bool OwnerModelCurrent() => requested switch
        {
            ListBox list => list.Revision == modelRevision,
            ListView view => view.Revision == modelRevision && view.LifecycleGeneration == listViewLifecycle,
            TreeView tree => tree.Revision == modelRevision,
            ComboBox combo => combo.ValueRevision == modelRevision,
            DataGrid grid => grid.RowGeneration == modelRevision && grid.RowsChildStructureRevision == rowsStructure &&
                grid.EditGeneration == gridEditGeneration && ReferenceEquals(grid.SelectedEditor, initiallySelectedGridEditor) &&
                grid.HasPendingEdit == gridPendingEdit && (initialGridAdmission?.IsCurrent() ?? initialGridFocusEditor is null),
            _ => false
        };
        bool OwnerSnapshotCurrent() => !_disposed && !_updating && !requested.IsDisposed &&
            requested.OwnerThreadId == _ownerThreadId && requested.AttachmentVersion == ownerAttachment &&
            requested.ChildStructureRevision == ownerStructure && requested.DisableRevision == ownerDisable &&
            requested.DragEligibilityRevision == ownerDragEligibility && OwnerModelCurrent();
        bool OwnerPathCurrent() => IsFocusPathCurrent(ownerPath);

        try { EnsureCurrent(); }
        catch (ObjectDisposedException) when (_disposed) { return false; }
        if (!OwnerSnapshotCurrent() || !OwnerPathCurrent() || !IsInRoot(requested) ||
            !_elements.Contains(requested, ReferenceEqualityComparer.Instance) || TryGetHiddenPageOwner(requested, out _) ||
            !IsCompositeOwnerEligible(requested) || !IsMenuInputStateCurrent(initialInput) || !initialInput.KeyboardFocused || !hostAuthority()) return false;

        bool CanAdmitCandidate(Control candidate)
        {
            if (!OwnerSnapshotCurrent() || !OwnerPathCurrent() || !IsMenuInputStateCurrent(initialInput) ||
                !initialInput.KeyboardFocused || !hostAuthority() || candidate.IsDisposed || candidate.OwnerThreadId != _ownerThreadId ||
                !candidate.IsAttached || !IsKeyboardFocusable(candidate) || !IsCurrentFocusTarget(candidate) ||
                FocusAdmission?.Invoke(candidate) == false) return false;
            return OwnerSnapshotCurrent() && OwnerPathCurrent() && IsMenuInputStateCurrent(initialInput) && hostAuthority();
        }
        Control? currentFocusControl = _keyboardFocused && _focusedControl is { } focused &&
            _focusedAttachmentVersion == focused.AttachmentVersion ? focused : null;
        CompositeFocusPart? part = TryResolveCompositeFocusPart(requested, currentFocusControl, CanAdmitCandidate, initialGridAdmission);
        if (part is null) return false;

        long partAttachment = part.Target.AttachmentVersion;
        UiNode? partParent = part.Target.Parent;
        bool ExactPartCurrent() => part.Target.OwnerThreadId == _ownerThreadId && part.Target.IsAttached &&
            part.Target.AttachmentVersion == partAttachment && ReferenceEquals(part.Target.Parent, partParent) && part.IsCurrent() &&
            IsFocusPathCurrent(part.Path);
        bool FullTargetCurrent() => OwnerSnapshotCurrent() && OwnerPathCurrent() && IsInRoot(requested) &&
            _elements.Contains(requested, ReferenceEqualityComparer.Instance) && !TryGetHiddenPageOwner(requested, out _) &&
            IsCompositeOwnerEligible(requested) && ExactPartCurrent() && IsCurrentFocusTarget(part.Target) && IsKeyboardFocusable(part.Target);
        bool TransitionCurrent() => OwnerSnapshotCurrent() && OwnerPathCurrent() && ExactPartCurrent() &&
            !HasPendingFocusEligibilityInvalidation;
        if (!FullTargetCurrent() || FocusAdmission?.Invoke(part.Target) == false || !hostAuthority() || !FullTargetCurrent()) return false;

        bool focusSucceeded = TryRequestFocusCore(part.Target, hostAuthority, FullTargetCurrent, TransitionCurrent, part.GridAdmission);
        if (!focusSucceeded || part.GridAdmission is { } gridAdmission && !gridAdmission.EstablishSelection()) return false;
        return true;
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

    private bool IsCompositeOwnerEligible(UiElement owner) =>
        owner.OwnerThreadId == _ownerThreadId &&
        (owner is ListBox or ListView ? ContainsCurrentElement(owner) : _elements.Contains(owner, ReferenceEqualityComparer.Instance)) && IsInRoot(owner) &&
        GetEffective(owner, StyleProperties.Visibility) == VisibilityMode.Visible &&
        GetEffective(owner, LayoutProperties.Display) != LayoutDisplay.None && (owner switch
    {
        ListBox list => IsEnabled(list),
        ListView view => IsListViewEnabled(view),
        TreeView tree => IsEnabled(tree),
        ComboBox combo => !combo.IsDisposed && combo.OwnerThreadId == _ownerThreadId && combo.IsEnabled &&
            combo.Editor.OwnerThreadId == _ownerThreadId && combo.Arrow.OwnerThreadId == _ownerThreadId && combo.PartsAlive &&
            IsInRoot(combo) && _elements.Contains(combo, ReferenceEqualityComparer.Instance),
        DataGrid grid => IsEnabled(grid),
        _ => false
    });

    private CompositeFocusPart? TryResolveCompositeFocusPart(UiElement owner, Control? current, Func<Control, bool> eligible,
        DataGridFocusAdmission? gridAdmission)
    {
        CompositeFocusPart? result = null;
        bool Choose(Control? candidate, Func<bool> isCurrent, DataGridFocusAdmission? gridAdmission = null)
        {
            if (candidate is null || candidate.IsDisposed || candidate.OwnerThreadId != owner.OwnerThreadId ||
                !candidate.IsAttached || !isCurrent() || !eligible(candidate)) return false;
            FocusPathStamp[] path = CaptureFocusPath(candidate);
            if (!IsFocusPathCurrent(path)) return false;
            result = new(candidate, isCurrent, path, gridAdmission);
            return true;
        }

        if (owner is ListBox list)
        {
            bool IsOwnedButton(Control control, ListItem? item, bool empty)
            {
                if (control is not Button button) return false;
                if (empty) return ReferenceEquals(button, list.EmptyRow) && list.IsCurrentPrivateRow(button, null);
                return item is not null && ReferenceEquals(item.RawListBox, list) && ReferenceEquals(list.Row(item), button) &&
                    list.IsCurrentPrivateRow(button, item);
            }
            if (current is Button currentButton && !currentButton.IsDisposed && currentButton.OwnerThreadId == _ownerThreadId && currentButton.IsAttached &&
                ListBox.TryGetOwnedButton(currentButton, out ListBox currentOwner, out ListItem? currentItem, out bool currentEmpty) &&
                ReferenceEquals(currentOwner, list) && IsOwnedButton(current, currentItem, currentEmpty) &&
                Choose(current, () => IsOwnedButton(current, currentItem, currentEmpty))) return result;
            if (list.SelectedItem is { } selected)
            {
                Button? row = list.Row(selected);
                if (Choose(row, () => ReferenceEquals(selected.RawListBox, list) &&
                    ReferenceEquals(list.Row(selected), row) && list.IsCurrentPrivateRow(row!, selected))) return result;
            }
            foreach (ListItem item in list.Items)
            {
                Button? row = list.Row(item);
                if (Choose(row, () => ReferenceEquals(item.RawListBox, list) &&
                    ReferenceEquals(list.Row(item), row) && list.IsCurrentPrivateRow(row!, item))) return result;
            }
            if (list.Items.Count == 0)
            {
                Button empty = list.EmptyRow;
                if (Choose(empty, () => list.IsCurrentPrivateRow(empty, null) && ReferenceEquals(list.EmptyRow, empty))) return result;
            }
            return null;
        }

        if (owner is ListView view)
        {
            bool IsOwnedRow(Control control, ListViewItem? item, bool header)
            {
                if (header || control is not ListViewRow row) return false;
                return item is null ? view.Items.Count == 0 && ReferenceEquals(row, view.EmptyRow) && view.IsCurrentPrivateRow(row)
                    : ReferenceEquals(item.RawListView, view) && ReferenceEquals(row.Item, item) &&
                        view.IsCurrentPrivateRow(row) && ReferenceEquals(view.Row(item), row);
            }
            if (current is not null && !current.IsDisposed && current.OwnerThreadId == _ownerThreadId && current.IsAttached &&
                ListView.TryGetOwnedRow(current, out ListView currentOwner, out ListViewItem? currentItem, out bool currentHeader) &&
                ReferenceEquals(currentOwner, view) && IsOwnedRow(current, currentItem, currentHeader) &&
                Choose(current, () => current is ListViewRow currentRow && view.IsCurrentFocusRow(currentRow, currentItem))) return result;
            if (view.SelectedItem is { } selected)
            {
                ListViewRow? row = view.Row(selected);
                if (row is not null && Choose(row, () =>
                    ReferenceEquals(selected.RawListView, view) && view.IsCurrentFocusRow(row, selected) && ReferenceEquals(view.Row(selected), row))) return result;
            }
            foreach (ListViewItem item in view.Items)
            {
                ListViewRow? row = view.Row(item);
                if (row is not null && Choose(row, () =>
                    ReferenceEquals(item.RawListView, view) && view.IsCurrentFocusRow(row, item) && ReferenceEquals(view.Row(item), row))) return result;
            }
            if (view.Items.Count == 0)
            {
                ListViewRow empty = view.EmptyRow;
                if (Choose(empty, () => view.IsCurrentFocusRow(empty, null) && ReferenceEquals(view.EmptyRow, empty))) return result;
            }
            return null;
        }

        if (owner is TreeView tree)
        {
            bool IsOwnedCaption(Control control, TreeNode? node, bool empty)
            {
                if (control is not Button button || empty != (node is null)) return false;
                return empty ? tree.IsCurrentFocusCaption(button, null) : node is not null &&
                    ReferenceEquals(node.RawTreeView, tree) && tree.IsCurrentFocusCaption(button, node);
            }
            if (current is Button currentButton && !currentButton.IsDisposed && currentButton.OwnerThreadId == _ownerThreadId && currentButton.IsAttached &&
                TreeView.TryGetOwnedButton(currentButton, out TreeView currentOwner, out TreeNode? currentNode, out bool currentDisclosure) &&
                ReferenceEquals(currentOwner, tree) && !currentDisclosure && IsOwnedCaption(current, currentNode, currentNode is null) &&
                Choose(current, () => IsOwnedCaption(current, currentNode, currentNode is null))) return result;
            TreeNode? selected = tree.SelectedNode;
            if (selected is not null && tree.IsFocusIntentTargetValid(selected))
            {
                Button? caption = tree.Caption(selected);
                if (caption is not null && !caption.IsDisposed && caption.OwnerThreadId == _ownerThreadId && caption.IsAttached &&
                    Choose(caption, () => IsOwnedCaption(caption, selected, false))) return result;
            }
            foreach (TreeNode node in tree.VisibleNodes())
            {
                Button? caption = tree.Caption(node);
                if (caption is not null && !caption.IsDisposed && caption.OwnerThreadId == _ownerThreadId && caption.IsAttached &&
                    Choose(caption, () => IsOwnedCaption(caption, node, false))) return result;
            }
            if (tree.Nodes.Count == 0)
            {
                Button empty = tree.EmptyCaption;
                if (Choose(empty, () => tree.IsCurrentFocusCaption(empty, null) && ReferenceEquals(tree.EmptyCaption, empty))) return result;
            }
            return null;
        }

        if (owner is ComboBox combo)
        {
            TextBox editor = combo.Editor;
            bool PartsCurrent() => combo.OwnerThreadId == _ownerThreadId && editor.OwnerThreadId == _ownerThreadId &&
                combo.Arrow.OwnerThreadId == _ownerThreadId && combo.PartsAlive;
            if (editor.OwnerThreadId != _ownerThreadId || combo.Arrow.OwnerThreadId != _ownerThreadId) return null;
            return PartsCurrent() && Choose(editor, () => PartsCurrent() && combo.OwnsPart(editor) && ReferenceEquals(editor.Parent, combo))
                ? result : null;
        }

        if (owner is DataGrid grid)
        {
            if (gridAdmission is null || !ReferenceEquals(gridAdmission.Grid, grid) || !gridAdmission.IsCurrent()) return null;
            if (gridAdmission.EstablishFirstCell && (grid.RowCount == 0 || gridAdmission.Row != 0 || gridAdmission.Column != 0 ||
                !ReferenceEquals(grid.GetFocusCellTarget(0, 0), gridAdmission.Editor))) return null;
            return Choose(gridAdmission.Editor, gridAdmission.IsCurrent, gridAdmission) ? result : null;
        }
        return null;
    }

    internal bool TryRequestFocus(Control control, Func<bool> hostAuthority)
        => TryRequestFocusCore(control, hostAuthority, null, null, null);

    private bool TryRequestFocusCore(Control control, Func<bool> hostAuthority, Func<bool>? fullTargetAuthority,
        Func<bool>? transitionAuthority, DataGridFocusAdmission? gridAdmission)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(control);
        ArgumentNullException.ThrowIfNull(hostAuthority);
        if (_disposed || _updating) return false;
        long attachmentVersion = control.AttachmentVersion;
        if (!control.IsAttached || control.OwnerThreadId != _ownerThreadId) return false;
        MenuInputState expected = CaptureMenuInputState();
        bool directOrdinaryRequest = fullTargetAuthority is null && transitionAuthority is null && gridAdmission is null;
        FocusRequestReconciliation? previousReconciliation = _focusRequestReconciliation;
        FocusRequestReconciliation? reconciliation = directOrdinaryRequest ? new(expected) : null;
        _focusRequestReconciliation = reconciliation;
        bool reconciliationCurrent;
        try
        {
            EnsureCurrent();
            reconciliationCurrent = IsMenuInputStateCurrent(expected) || directOrdinaryRequest &&
                (IsCurrentFocusRetirementForRequest(expected, reconciliation) || IsCurrentSelectedHeaderRepairForRequest(expected, reconciliation));
        }
        catch (ObjectDisposedException) when (_disposed) { return false; }
        finally { _focusRequestReconciliation = previousReconciliation; }
        if (_disposed || _updating || !reconciliationCurrent || !expected.KeyboardFocused ||
            control.AttachmentVersion != attachmentVersion || !IsKeyboardFocusable(control) ||
            HasPendingFocusEligibilityInvalidation || !IsCurrentFocusTarget(control) ||
            fullTargetAuthority?.Invoke() == false) return false;
        MenuInputState beforeAdmissionCallbacks = CaptureMenuInputState();
        if (FocusAdmission?.Invoke(control) == false || !hostAuthority()) return false;
        if (directOrdinaryRequest && !IsMenuInputStateCurrent(beforeAdmissionCallbacks)) return false;
        bool IsCurrentRequest() => !_disposed && !_updating && !HasPendingFocusEligibilityInvalidation &&
            control.AttachmentVersion == attachmentVersion &&
            _keyboardFocused && IsKeyboardFocusable(control) &&
            (transitionAuthority is null ? IsCurrentFocusTarget(control) : transitionAuthority()) &&
            FocusAdmission?.Invoke(control) != false && hostAuthority();
        if (!SetFocusedControl(control, targetAuthority: IsCurrentRequest, gridFocusAdmission: gridAdmission)) return false;
        if (_disposed || _updating) return false;
        if (fullTargetAuthority is null)
        {
            try { EnsureCurrent(); }
            catch (ObjectDisposedException) when (_disposed) { return false; }
            return !_disposed && !_updating && !HasPendingFocusEligibilityInvalidation && _keyboardFocused && IsCurrentFocusTarget(control) &&
                control.AttachmentVersion == attachmentVersion && ReferenceEquals(_focusedControl, control) &&
                _focusedAttachmentVersion == attachmentVersion && FocusAdmission?.Invoke(control) != false && hostAuthority();
        }
        MenuInputState completed = CaptureMenuInputState();
        try { EnsureCurrent(); }
        catch (ObjectDisposedException) when (_disposed) { return false; }
        return !_disposed && !_updating && !HasPendingFocusEligibilityInvalidation && _keyboardFocused && IsCurrentFocusTarget(control) &&
            control.AttachmentVersion == attachmentVersion && ReferenceEquals(_focusedControl, control) &&
            _focusedAttachmentVersion == attachmentVersion && IsMenuInputStateCurrent(completed) &&
            fullTargetAuthority?.Invoke() != false && FocusAdmission?.Invoke(control) != false && hostAuthority();
    }

    private bool IsCurrentFocusRetirementForRequest(MenuInputState before, FocusRequestReconciliation? request)
    {
        FocusRetirementReceipt? receipt = request?.Retirement;
        return receipt is { } value && before.Focus is { } prior &&
            request!.Before == before && ReferenceEquals(value.PriorFocus, prior) && value.PriorAttachment == before.FocusAttachment &&
            value.Before == before && IsMenuInputStateCurrent(value.After) && value.After.Focus is null &&
            !prior.IsDisposed && prior.AttachmentVersion == value.PriorAttachment;
    }

    private bool IsCurrentSelectedHeaderRepairForRequest(MenuInputState before, FocusRequestReconciliation? request)
    {
        if (request?.HeaderRepair is { } headerRepair && request.Before == before &&
            IsCurrentFocusHeaderRepair(headerRepair) && headerRepair.Before == before) return true;

        TabHeaderSelectionRepairReceipt? receipt = _tabHeaderSelectionRepairReceipt;
        return receipt is { Complete: true } repair && IsCurrentTabHeaderSelectionRepairReceipt(repair) &&
            before.ActiveControl is null && before.InputOwnerValue == (int)InputOwner.None &&
            _activeControl is null && _menuOperationSerial == before.OperationSerial &&
            before.Focus is { } prior && ReferenceEquals(repair.Request.PriorFocus, prior) &&
            repair.Request.PriorFocusAttachment == before.FocusAttachment &&
            repair.Request.KeyboardFocusRevision == before.FocusRevision &&
            repair.Request.KeyboardFocused == before.KeyboardFocused &&
            repair.Request.InputRevision == before.InputRevision && repair.Request.InputOwner == before.InputOwnerValue &&
            repair.Request.InteractionGeneration == before.InteractionGeneration &&
            ReferenceEquals(_focusedControl, repair.Request.Header) &&
            _focusedAttachmentVersion == repair.Request.HeaderAttachment;
    }

    private bool IsCurrentFocusHeaderRepair(FocusHeaderRepairReceipt receipt) =>
        !receipt.Owner.IsDisposed && receipt.Owner.AttachmentVersion == receipt.OwnerAttachment && IsInRoot(receipt.Owner) &&
        receipt.Owner.SelectedIndex == receipt.SelectedIndex && receipt.Owner.SelectionRevision == receipt.SelectionRevision &&
        receipt.Owner.SelectionRequestIdentity == receipt.SelectionRequestIdentity &&
        (uint)receipt.SelectedIndex < (uint)receipt.Owner.PageCount &&
        !receipt.Header.IsDisposed && receipt.Header.AttachmentVersion == receipt.HeaderAttachment && IsInRoot(receipt.Header) &&
        IsEnabled(receipt.Header) && HasPlacement(receipt.Header) && !TryGetHiddenPageOwner(receipt.Header, out _) &&
        TryGetTabHeaderOwner(receipt.Header, out TabView? owner, out int index) &&
        ReferenceEquals(owner, receipt.Owner) && index == receipt.SelectedIndex && ReferenceEquals(_focusedControl, receipt.Header) &&
        _focusedAttachmentVersion == receipt.HeaderAttachment && IsMenuInputStateCurrent(receipt.After);

    private bool IsKeyboardFocusable(Control control)
    {
        if (control is not (Button or ToggleButton or LinkLabel or CustomControl or CheckBox or RadioButton or TextBox or TextEditor or
            Slider or ScrollBar or DropDownList or SplitterControl or ListViewRow) &&
            !(FindDataGrid(control) is { } grid && grid.IsGridCellControl(control))) return false;
        return control is not Button button || !TreeView.TryGetOwnedButton(button, out _, out _, out bool disclosure) || !disclosure;
    }

    private bool IsCurrentFocusTarget(Control control) => !_disposed && !_updating && !control.IsDisposed &&
        !control.IsDetaching && control.OwnerThreadId == _ownerThreadId && control.IsAttached &&
        _controls.Contains(control, ReferenceEqualityComparer.Instance) && IsInRoot(control) && IsEnabled(control) &&
        IsVisibleForInput(control) && HasPlacement(control) && !TryGetHiddenPageOwner(control, out _);

    private bool HasPendingFocusEligibilityInvalidation =>
        (_blockInvalidation & (UiChangeKind.Structure | UiChangeKind.Style | UiChangeKind.Layout |
            UiChangeKind.Viewport | UiChangeKind.Unknown)) != UiChangeKind.None;

    internal bool SetKeyboardTarget(Control control)
    {
        VerifyOwnerThread(); if (_disposed) return false; EnsureCurrent();
        if (_disposed || control.IsDisposed || !IsInRoot(control) || !_controls.Contains(control, ReferenceEqualityComparer.Instance) || FocusAdmission?.Invoke(control) == false ||
            !IsEnabled(control) || !HasPlacement(control) || TryGetHiddenPageOwner(control, out _)) return false;
        bool focusRequestCompleted = SetFocusedControl(control);
        if (!focusRequestCompleted) return false;
        if (_disposed || control.IsDisposed) return false;
        EnsureCurrent();
        return !_disposed && !control.IsDisposed && ReferenceEquals(_focusedControl, control);
    }

    internal long KeyboardFocusRevision { get { VerifyOwnerThread(); return _keyboardFocusRevision; } }
    internal void InvalidatePendingEditorClipboardRead()
    {
        VerifyOwnerThread();
        if (_disposed) return;
        _clipboardReadSerial++;
    }
    internal long InteractionGeneration { get { VerifyOwnerThread(); return _interactionGeneration; } }
    internal long MenuOperationSerial { get { VerifyOwnerThread(); return _menuOperationSerial; } }

    internal bool RequestDropDownFromKeyboard(bool isRepeat)
    {
        VerifyOwnerThread();
        if (_disposed) return false;
        EnsureCurrent();
        if (_keyboardFocused && _focusedControl is Button datePart && datePart.Parent is DatePicker datePicker &&
            ReferenceEquals(datePicker.Part, datePart) && IsCurrentKeyboardTarget(datePart))
            return RequestDatePickerFromKeyboard(datePicker, isRepeat);
        if (!isRepeat && _keyboardFocused && _focusedControl is DropDownList openingList) openingList.ResetTypeAhead();
        EnsureCurrent();
        if (!_keyboardFocused || _focusedControl is not DropDownList list || !IsCurrentKeyboardTarget(list)) return false;
        if (isRepeat) return true;
        if (_inputOwner != InputOwner.None || _semanticInvocation) return true;
        long attachmentVersion = list.AttachmentVersion;
        long selectionRevision = list.SelectionRevision;
        long focusRevision = _keyboardFocusRevision;
        long interactionGeneration = _interactionGeneration;
        if (!TryGetDisplayPlacement(list, out LogicalBounds bounds, out LogicalBounds clip)) return true;
        DropDownOpenRequest? request = null;
        bool ownershipTransferred = false;
        try
        {
            request = new DropDownOpenRequest(list, this, DropDownInvocation.Keyboard, bounds, clip, focusRevision);
            if (request.AttachmentVersion != attachmentVersion || request.SelectionRevision != selectionRevision ||
                _keyboardFocusRevision != focusRevision || _interactionGeneration != interactionGeneration ||
                !IsDropDownRequestCurrent(request)) return true;
            QueueDropDownRequest(request, ref ownershipTransferred);
            return true;
        }
        finally
        {
            if (request is not null && !ownershipTransferred)
            {
                try { request.Cancel(); }
                finally { request.Dispose(); }
            }
        }
    }

    internal bool ClearFocusedDatePickerFromKeyboard()
    {
        VerifyOwnerThread();
        if (_disposed) return false;
        EnsureCurrent();
        if (!_keyboardFocused || _focusedControl is not Button part || part.Parent is not DatePicker picker ||
            !ReferenceEquals(picker.Part, part) || !picker.IsEnabled || !picker.PartsAlive || !IsCurrentKeyboardTarget(part) || _inputOwner != InputOwner.None ||
            _semanticInvocation) return false;
        picker.SelectedDate = null;
        return true;
    }

    private bool RequestDatePickerFromKeyboard(DatePicker picker, bool isRepeat)
    {
        if (isRepeat) return true;
        if (_inputOwner != InputOwner.None || _semanticInvocation) return true;
        long attachmentVersion = picker.AttachmentVersion;
        long valueRevision = picker.ValueRevision;
        long focusRevision = _keyboardFocusRevision;
        long interactionGeneration = _interactionGeneration;
        if (!picker.PartsAlive || !TryGetDropDownOwnerPlacement(picker, out LogicalBounds bounds, out LogicalBounds clip)) return true;
        DropDownOpenRequest? request = null;
        bool ownershipTransferred = false;
        try
        {
            request = new DropDownOpenRequest(picker, this, DropDownInvocation.Keyboard, bounds, clip, focusRevision);
            if (request.AttachmentVersion != attachmentVersion || request.SelectionRevision != valueRevision ||
                _keyboardFocusRevision != focusRevision || _interactionGeneration != interactionGeneration ||
                !IsDropDownRequestCurrent(request)) return true;
            QueueDropDownRequest(request, ref ownershipTransferred);
            return true;
        }
        finally
        {
            if (request is not null && !ownershipTransferred)
            {
                try { request.Cancel(); }
                finally { request.Dispose(); }
            }
        }
    }

    internal bool RequestComboBoxFromKeyboard(bool isRepeat)
    {
        VerifyOwnerThread();
        if (_disposed) return false;
        EnsureCurrent();
        if (!_keyboardFocused || _focusedControl is not TextBox editor || editor.Parent is not ComboBox combo ||
            !combo.IsEditor(editor) || !IsCurrentKeyboardTarget(editor)) return false;
        if (isRepeat) return true;
        if (_inputOwner != InputOwner.None || _semanticInvocation) return true;
        long attachmentVersion = combo.AttachmentVersion;
        long valueRevision = combo.ValueRevision;
        long focusRevision = _keyboardFocusRevision;
        long interactionGeneration = _interactionGeneration;
        if (!TryGetDropDownOwnerPlacement(combo, out LogicalBounds bounds, out LogicalBounds clip)) return true;
        DropDownOpenRequest? request = null;
        bool ownershipTransferred = false;
        try
        {
            request = new DropDownOpenRequest(combo, this, DropDownInvocation.Keyboard, bounds, clip, focusRevision);
            if (request.AttachmentVersion != attachmentVersion || request.SelectionRevision != valueRevision ||
                _keyboardFocusRevision != focusRevision || _interactionGeneration != interactionGeneration || !IsDropDownRequestCurrent(request)) return true;
            QueueDropDownRequest(request, ref ownershipTransferred);
            return true;
        }
        finally
        {
            if (request is not null && !ownershipTransferred)
            {
                try { request.Cancel(); }
                finally { request.Dispose(); }
            }
        }
    }

    internal DropDownOpenRequest? TakeDropDownOpenRequest()
    {
        VerifyOwnerThread();
        if (_disposed) return null;
        DropDownOpenRequest? request = _queuedDropDownRequest;
        _queuedDropDownRequest = null;
        return request;
    }

    internal bool IsDropDownRequestCurrent(DropDownOpenRequest request)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(request);
        if (_disposed) return false;
        EnsureCurrent();
        if (!ReferenceEquals(request.Coordinator, this) || request.IsCancelled || !IsCurrentDropDownOwner(request) ||
            !ReferenceEquals(_focusedControl, request.FocusTarget) || _focusedAttachmentVersion != request.FocusAttachmentVersion ||
            DropDownOwnerRevision(request.Owner) != request.SelectionRevision || _keyboardFocusRevision != request.FocusRevision) return false;
        if (!request.IsAnchorCurrent()) return false;
        return !_disposed && !request.IsCancelled && IsCurrentDropDownOwner(request) &&
            ReferenceEquals(_focusedControl, request.FocusTarget) && _focusedAttachmentVersion == request.FocusAttachmentVersion &&
            DropDownOwnerRevision(request.Owner) == request.SelectionRevision && _keyboardFocusRevision == request.FocusRevision;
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
        bool initiallyEligible = IsMenuBarHeaderEligible(header);
        if (!IsMenuInputStateCurrent(expected)) return MenuInputCompletion.Superseded;
        if (!initiallyEligible) return MenuInputCompletion.Unavailable;
        EnsureCurrent();
        if (!IsMenuInputStateCurrent(expected)) return MenuInputCompletion.Superseded;
        long attachment = header.AttachmentVersion;
        RevealFocusedControl(header, attachment, requireFocused: false);
        if (!IsMenuInputStateCurrent(expected) || header.AttachmentVersion != attachment) return MenuInputCompletion.Superseded;
        bool eligibleAfterReveal = IsMenuBarHeaderEligible(header);
        if (!IsMenuInputStateCurrent(expected) || header.AttachmentVersion != attachment || !eligibleAfterReveal)
            return MenuInputCompletion.Superseded;
        if (!SetFocusedControl(header, NumericFocusDisposition.Commit, operationSerial, registrationId))
            return MenuInputCompletion.Superseded;
        completed = CaptureMenuInputState();
        if (!ReferenceEquals(completed.Focus, header) || completed.FocusAttachment != attachment ||
            completed.OperationSerial != operationSerial) return MenuInputCompletion.Superseded;
        EnsureCurrent();
        bool eligibleAfterEnsure = IsMenuBarHeaderEligible(header);
        return eligibleAfterEnsure && IsMenuInputStateCurrent(completed)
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
            !IsEnabled(target) || !HasPlacement(target) || TryGetHiddenPageOwner(target, out _))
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

    internal bool TrySuspendDropDownKeyboardFocus(DropDownOpenRequest request,
        long expectedFocusRevision, out long suspendedFocusRevision, out bool suspensionApplied)
    {
        VerifyOwnerThread();
        Control focusTarget = request.FocusTarget;
        suspendedFocusRevision = expectedFocusRevision;
        suspensionApplied = false;
        if (_disposed || _keyboardFocusRevision != expectedFocusRevision || !_keyboardFocused ||
            !ReferenceEquals(_focusedControl, focusTarget) || _focusedAttachmentVersion != request.FocusAttachmentVersion ||
            !IsCurrentDropDownOwner(request)) return false;
        if (_disposed || request.Owner.IsDisposed || !request.Owner.OwnerThreadId.HasValue || request.Owner.AttachmentVersion != request.AttachmentVersion ||
            focusTarget.IsDisposed || focusTarget.AttachmentVersion != request.FocusAttachmentVersion ||
            !_keyboardFocused || _keyboardFocusRevision != expectedFocusRevision ||
            focusTarget.OwnerThreadId != _ownerThreadId || !IsInRoot(request.Owner) ||
            !_controls.Contains(focusTarget, ReferenceEqualityComparer.Instance) || !IsEnabled(focusTarget) || !HasPlacement(focusTarget) ||
            TryGetHiddenPageOwner(focusTarget, out _) || !ReferenceEquals(_focusedControl, focusTarget) ||
            _focusedAttachmentVersion != request.FocusAttachmentVersion) return false;
        SetKeyboardFocus(false, NumericFocusDisposition.Preserve, request, expectedFocusRevision);
        bool transitionApplied = !_disposed && ReferenceEquals(_dropDownKeyboardFocusSuspension, request) && !_keyboardFocused;
        if (!transitionApplied)
        {
            if (ReferenceEquals(_dropDownKeyboardFocusSuspension, request)) _dropDownKeyboardFocusSuspension = null;
            return false;
        }
        suspendedFocusRevision = unchecked(expectedFocusRevision + 1);
        suspensionApplied = true;
        return IsCurrentDropDownOwner(request);
    }

    internal void RetireDropDownKeyboardFocusSuspension(DropDownOpenRequest request)
    {
        VerifyOwnerThread();
        if (ReferenceEquals(_dropDownKeyboardFocusSuspension, request)) _dropDownKeyboardFocusSuspension = null;
    }

    internal bool TryRestoreDropDownKeyboardFocus(DropDownOpenRequest request, out long restoredFocusRevision)
    {
        VerifyOwnerThread();
        restoredFocusRevision = _keyboardFocusRevision;
        if (_disposed || _keyboardFocused || !ReferenceEquals(_dropDownKeyboardFocusSuspension, request)) return false;
        _dropDownKeyboardFocusSuspension = null;
        long expectedFocusRevision = unchecked(_keyboardFocusRevision + 1);
        SetKeyboardFocus(true);
        restoredFocusRevision = _keyboardFocusRevision;
        return !_disposed && _keyboardFocused && restoredFocusRevision == expectedFocusRevision;
    }

    internal bool IsCurrentDropDownOwner(DropDownOpenRequest request)
    {
        VerifyOwnerThread();
        if (_disposed || request.Owner.IsDisposed || request.Owner.AttachmentVersion != request.AttachmentVersion || !request.Owner.OwnerThreadId.HasValue ||
            request.Owner.OwnerThreadId != _ownerThreadId || !IsInRoot(request.Owner) || !request.Owner.IsEnabled ||
            request.FocusTarget.IsDisposed || request.FocusTarget.AttachmentVersion != request.FocusAttachmentVersion ||
            request.FocusTarget.OwnerThreadId != _ownerThreadId || !_controls.Contains(request.FocusTarget, ReferenceEqualityComparer.Instance) ||
            !IsEnabled(request.FocusTarget) || !HasPlacement(request.FocusTarget) || TryGetHiddenPageOwner(request.FocusTarget, out _)) return false;
        if (request.Owner is DropDownList list)
            return ReferenceEquals(request.FocusTarget, list) && _controls.Contains(list, ReferenceEqualityComparer.Instance) &&
                IsCurrentDropDownOwner(list, request.AttachmentVersion);
        if (request.Owner is ComboBox combo)
            return _elements.Contains(combo, ReferenceEqualityComparer.Instance) && combo.PartsAlive && combo.IsEditor((TextBox)request.FocusTarget) &&
                ReferenceEquals(request.FocusTarget.Parent, combo) && TryGetDropDownOwnerPlacement(combo, out _, out _);
        if (request.Owner is DatePicker picker)
            return _elements.Contains(picker, ReferenceEqualityComparer.Instance) && picker.PartsAlive &&
                ReferenceEquals(request.FocusTarget, picker.Part) && ReferenceEquals(request.FocusTarget.Parent, picker) &&
                TryGetDropDownOwnerPlacement(picker, out _, out _);
        return false;
    }

    internal bool IsCurrentDropDownOwner(DropDownList owner, long attachmentVersion)
    {
        VerifyOwnerThread();
        if (_disposed || owner.IsDisposed || owner.AttachmentVersion != attachmentVersion || !owner.IsAttached ||
            owner.OwnerThreadId != _ownerThreadId || !IsInRoot(owner) ||
            !_controls.Contains(owner, ReferenceEqualityComparer.Instance) || !owner.IsEnabled || !HasPlacement(owner) ||
            TryGetHiddenPageOwner(owner, out _)) return false;
        return TryGetDisplayPlacement(owner, out _, out _);
    }

    internal long DropDownOwnerRevision(UiElement owner) => owner switch
    {
        DropDownList list => list.SelectionRevision,
        ComboBox combo => combo.ValueRevision,
        DatePicker picker => picker.ValueRevision,
        _ => -1
    };

    internal bool TryGetDropDownOwnerPlacement(UiElement owner, out LogicalBounds bounds, out LogicalBounds clip)
    {
        VerifyOwnerThread();
        if (owner is Control control) return TryGetDisplayPlacement(control, out bounds, out clip);
        bounds = clip = default;
        if (owner is ComboBox expectedCombo && !expectedCombo.PartsAlive ||
            owner is DatePicker expectedDatePicker && !expectedDatePicker.PartsAlive)
        { bounds = clip = default; return false; }
        UiElement? block = owner is ComboBox comboOwner ? comboOwner : owner is DatePicker dateOwner ? dateOwner : null;
        if (_disposed || !_usesBlockLayout || block is null || block.IsDisposed || !block.IsEnabled ||
            !_elements.Contains(block, ReferenceEqualityComparer.Instance) || !IsInRoot(block) ||
            block.OwnerThreadId != _ownerThreadId || _completedBlockLayout is not { } layout ||
            !layout.TryGetDisplayBounds(block, out LayoutBox box) || !layout.TryGetClip(block, out clip) || !IsVisible(block)) return false;
        bounds = box.BorderBox;
        double left = Math.Max(bounds.X, Math.Max(clip.X, _viewport.X));
        double top = Math.Max(bounds.Y, Math.Max(clip.Y, _viewport.Y));
        double right = Math.Min(bounds.Right, Math.Min(clip.Right, _viewport.Right));
        double bottom = Math.Min(bounds.Bottom, Math.Min(clip.Bottom, _viewport.Bottom));
        return !_disposed && !block.IsDisposed && right > left && bottom > top;
    }

    internal bool IsDropDownAnchorCurrent(DropDownOpenRequest request,
        IReadOnlyList<(UiElement Element, long AttachmentVersion, double ScrollX, double ScrollY)> ancestors)
    {
        VerifyOwnerThread();
        if (_disposed || !IsCurrentDropDownOwner(request) ||
            !TryGetDropDownOwnerPlacement(request.Owner, out LogicalBounds bounds, out LogicalBounds clip) ||
            bounds != request.AnchorBounds || clip != request.AnchorClip || DropDownOwnerRevision(request.Owner) != request.SelectionRevision) return false;
        if (ancestors.Count != 0)
        {
            UiNode? current = request.Owner.Parent;
            for (int i = 0; i < ancestors.Count; i++)
            {
                if (current is not UiElement element || !ReferenceEquals(element, ancestors[i].Element) ||
                    element.AttachmentVersion != ancestors[i].AttachmentVersion ||
                    element.ScrollOffsetX != ancestors[i].ScrollX || element.ScrollOffsetY != ancestors[i].ScrollY) return false;
                current = element.Parent;
            }
            if (current is UiElement) return false;
        }
        return true;
    }

    private void QueueDropDownRequest(DropDownOpenRequest request, ref bool ownershipTransferred)
    {
        bool coordinatorOwnsRequest = false;
        try
        {
            if (!IsDropDownRequestCurrent(request)) return;
            DropDownOpenRequest? previous = _queuedDropDownRequest;
            _queuedDropDownRequest = request;
            request.Cancelled = () => { if (ReferenceEquals(_queuedDropDownRequest, request)) _queuedDropDownRequest = null; };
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

    internal bool TryGetDisplayPlacement(Control control, out LogicalBounds bounds, out LogicalBounds clip,
        bool completedLayoutOnly = false, bool requireEnabled = true)
    {
        VerifyOwnerThread();
        bounds = default; clip = default;
        if (_disposed || completedLayoutOnly && !HasCompletedObservationLayout) return false;
        if (!completedLayoutOnly) EnsureCurrent();
        if (_disposed || control.IsDisposed || !IsInRoot(control) || !_controls.Contains(control, ReferenceEqualityComparer.Instance) ||
            requireEnabled && !IsEnabled(control) || !HasPlacement(control)) return false;
        if (_usesBlockLayout)
        {
            if (_completedBlockLayout is not { } layout || !layout.TryGetDisplayBounds(control, out LayoutBox box) ||
                !layout.TryGetClip(control, out clip)) return false;
            bounds = box.BorderBox;
        }
        else
        {
            int index = _placements.FindIndex(item => ReferenceEquals(item.Control, control));
            if (index < 0) return false;
            bounds = _placements[index].Bounds; clip = _placements[index].Clip;
        }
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
            if (_completedBlockLayout is not { } layout || !layout.TryGetDisplayBounds(element, out LayoutBox box) ||
                !layout.TryGetClip(element, out clip)) return false;
            bounds = box.BorderBox;
        }
        else
        {
            if (element is not Control control || !_controls.Contains(control, ReferenceEqualityComparer.Instance)) return false;
            int index = _placements.FindIndex(item => ReferenceEquals(item.Control, control));
            if (index < 0) return false;
            bounds = _placements[index].Bounds;
            clip = _placements[index].Clip;
        }
        clip = clip.Intersect(_viewport);
        return !_disposed && !element.IsDisposed;
    }

    internal bool TryGetTextPointerAutoScrollPlacement(Control control, out LogicalBounds contentBounds,
        out LogicalBounds visibleClip)
    {
        VerifyOwnerThread();
        contentBounds = visibleClip = default;
        if (control is not (TextBox or TextEditor) || !IsOrdinaryTextRepeatTarget(control)) return false;
        if (control is TextBox textBox)
        {
            if (textBox.Parent is ColourField colourField && colourField.OwnsPart(textBox)) return false;
            for (UiNode? ancestor = textBox.Parent; ancestor is not null; ancestor = ancestor.Parent)
                if (ancestor is PropertyGrid) return false;
        }
        if (!TryGetDisplayPlacement(control, out _, out LogicalBounds clip) || TryGetHiddenPageOwner(control, out _)) return false;

        LogicalBounds content = GetContentBounds(control);
        LogicalBounds visible = IntersectBounds(IntersectBounds(clip, _viewport), content);
        if (!double.IsFinite(content.X) || !double.IsFinite(content.Y) ||
            !double.IsFinite(content.Width) || !double.IsFinite(content.Height) ||
            !double.IsFinite(visible.X) || !double.IsFinite(visible.Y) ||
            !double.IsFinite(visible.Width) || !double.IsFinite(visible.Height) ||
            content.Width <= 0 || content.Height <= 0 || visible.Width <= 0 || visible.Height <= 0) return false;

        contentBounds = content;
        visibleClip = visible;
        return true;
    }

    private bool IsCurrentTextWordClickCandidate(TextWordClickCandidate candidate, PointerClickInfo clickInfo, double x, double y)
    {
        uint elapsed = unchecked(clickInfo.Timestamp - candidate.ClickInfo.Timestamp);
        return elapsed <= candidate.ClickInfo.TimeLimitMilliseconds &&
            Math.Abs(x - candidate.X) <= candidate.ClickInfo.RadiusX && Math.Abs(y - candidate.Y) <= candidate.ClickInfo.RadiusY &&
            candidate.InputRevision == _inputRevision && candidate.FocusRevision == _keyboardFocusRevision &&
            candidate.DisableStamp.IsCurrent && candidate.Owner.AttachmentVersion == candidate.Attachment &&
            !candidate.Owner.IsDisposed && candidate.Owner.IsAttached && IsInRoot(candidate.Owner) && IsEnabled(candidate.Owner) &&
            TryGetTextPointerAutoScrollPlacement(candidate.Owner, out LogicalBounds bounds, out LogicalBounds clip) &&
            bounds == candidate.Bounds && clip == candidate.Clip && clip.Contains(x, y) &&
            IsTextPointerWithinDrawnBounds(candidate.Owner, x, y, bounds) && ReferenceEquals(HitTest(x, y), candidate.Owner) &&
            GetTextControlInputRevision(candidate.Owner) == candidate.ControlInputRevision &&
            GetTextControlRevision(candidate.Owner) == candidate.TextRevision &&
            GetTextControlScroll(candidate.Owner) == (candidate.HorizontalScroll, candidate.VerticalScroll) &&
            ReferenceEquals(GetTextGeometryIdentity(candidate.Owner), candidate.GeometryIdentity) &&
            Equals(GetTextLayoutIdentity(candidate.Owner), candidate.LayoutIdentity);
    }

    private bool TryAdmitTextWordClick(Control owner, double x, double y, PointerClickInfo clickInfo,
        DisableRevisionStamp? disableStamp, TextWordClickCandidate? previous, out TextWordClickPress? press)
    {
        press = null;
        if (disableStamp is not { IsCurrent: true } admittedDisable || owner is TextBox { IsPassword: true } ||
            !TryGetTextPointerAutoScrollPlacement(owner, out LogicalBounds bounds, out LogicalBounds clip) ||
            !IsEnabled(owner) || !clip.Contains(x, y) || !IsTextPointerWithinDrawnBounds(owner, x, y, bounds) ||
            !ReferenceEquals(HitTest(x, y), owner)) return false;
        bool second = previous is not null && ReferenceEquals(previous.Owner, owner) &&
            unchecked(previous.InputRevision + 1) == _inputRevision &&
            previous.Bounds == bounds && previous.Clip == clip && previous.Attachment == owner.AttachmentVersion &&
            previous.FocusRevision == _keyboardFocusRevision && previous.DisableStamp.IsCurrent &&
            previous.ControlInputRevision == GetTextControlInputRevision(owner) &&
            previous.TextRevision == GetTextControlRevision(owner) &&
            (previous.HorizontalScroll, previous.VerticalScroll) == GetTextControlScroll(owner) &&
            ReferenceEquals(previous.GeometryIdentity, GetTextGeometryIdentity(owner)) &&
            Equals(previous.LayoutIdentity, GetTextLayoutIdentity(owner));
        int wordStart = 0, wordLength = 0;
        if (second)
        {
            bool found = owner is TextEditor editor
                ? editor.TryGetWordRangeAtPointer(x, y, bounds, out wordStart, out wordLength)
                : ((TextBox)owner).TryGetWordRangeAtPointer(x, y, bounds, out wordStart, out wordLength);
            if (!found) second = false;
        }
        press = new(owner, bounds, clip, owner.AttachmentVersion, _keyboardFocusRevision, _inputRevision,
            GetTextControlInputRevision(owner), GetTextControlRevision(owner), _interactionGeneration,
            GetTextControlScroll(owner).Horizontal, GetTextControlScroll(owner).Vertical,
            GetTextGeometryIdentity(owner), GetTextLayoutIdentity(owner), admittedDisable, clickInfo, x, y, second, wordStart, wordLength);
        return true;
    }

    private TextWordClickPress RefreshTextWordClickPress(TextWordClickPress press, long expectedInteraction) =>
        press with { InputRevision = _inputRevision, ControlInputRevision = GetTextControlInputRevision(press.Owner),
            InteractionGeneration = expectedInteraction };

    private void ObserveTextWordClickPointerMove(Control owner, double x, double y, bool selectionChanged)
    {
        if (_textWordClickPress is not { } press || !ReferenceEquals(press.Owner, owner)) return;
        bool outside = Math.Abs(x - press.X) > press.ClickInfo.RadiusX || Math.Abs(y - press.Y) > press.ClickInfo.RadiusY;
        if (outside || selectionChanged || GetTextControlRevision(owner) != press.TextRevision ||
            GetTextControlScroll(owner) != (press.HorizontalScroll, press.VerticalScroll) ||
            !ReferenceEquals(GetTextGeometryIdentity(owner), press.GeometryIdentity) ||
            !Equals(GetTextLayoutIdentity(owner), press.LayoutIdentity))
        {
            _textWordClickPress = null;
            return;
        }
        _textWordClickPress = press with
        { InputRevision = _inputRevision, ControlInputRevision = GetTextControlInputRevision(owner) };
    }

    private void CompleteTextWordClick(Control owner, double x, double y, TextWordClickPress? press,
        long releaseInputRevision, long releaseInteractionGeneration, bool sourceCurrent)
    {
        if (_textWordClickPress is not null || _textWordClickCandidate is not null) return;
        if (press is null || !sourceCurrent || !ReferenceEquals(press.Owner, owner) || press.DisableStamp.IsCurrent != true ||
            owner.IsDisposed || !owner.IsAttached || owner.AttachmentVersion != press.Attachment || !IsInRoot(owner) ||
            !IsEnabled(owner) || press.FocusRevision != _keyboardFocusRevision ||
            releaseInputRevision != unchecked(press.InputRevision + 1) ||
            releaseInteractionGeneration != unchecked(press.InteractionGeneration + 1) ||
            Math.Abs(x - press.X) > press.ClickInfo.RadiusX || Math.Abs(y - press.Y) > press.ClickInfo.RadiusY ||
            GetTextControlInputRevision(owner) != press.ControlInputRevision ||
            GetTextControlRevision(owner) != press.TextRevision ||
            GetTextControlScroll(owner) != (press.HorizontalScroll, press.VerticalScroll) ||
            !ReferenceEquals(GetTextGeometryIdentity(owner), press.GeometryIdentity) ||
            !Equals(GetTextLayoutIdentity(owner), press.LayoutIdentity) ||
            !TryGetTextPointerAutoScrollPlacement(owner, out LogicalBounds bounds, out LogicalBounds clip) ||
            bounds != press.Bounds || clip != press.Clip || !clip.Contains(x, y) ||
            !IsTextPointerWithinDrawnBounds(owner, x, y, bounds) || !ReferenceEquals(HitTest(x, y), owner))
            return;

        if (press.IsSecondClick)
        {
            if (press.WordLength > 0)
            {
                if (owner is TextEditor editor) editor.Select(press.WordStart, press.WordLength);
                else ((TextBox)owner).Select(press.WordStart, press.WordLength);
            }
            return;
        }

        if (_textWordClickPress is not null || _textWordClickCandidate is not null) return;
        _textWordClickCandidate = new(owner, bounds, clip, owner.AttachmentVersion, _keyboardFocusRevision,
            _inputRevision, GetTextControlInputRevision(owner), GetTextControlRevision(owner),
            GetTextControlScroll(owner).Horizontal, GetTextControlScroll(owner).Vertical,
            GetTextGeometryIdentity(owner), GetTextLayoutIdentity(owner), press.DisableStamp, press.ClickInfo, press.X, press.Y);
    }

    private static long GetTextControlInputRevision(Control owner) => owner switch
    { TextBox textBox => textBox.InputRevision, TextEditor editor => editor.InputRevision, _ => -1 };
    private static long GetTextControlRevision(Control owner) => owner switch
    { TextBox textBox => textBox.TextRevision, TextEditor editor => editor.TextRevision, _ => -1 };
    private static (double Horizontal, double Vertical) GetTextControlScroll(Control owner) => owner switch
    { TextBox textBox => (textBox.HorizontalScroll, 0), TextEditor editor => (editor.HorizontalScroll, editor.VerticalScroll), _ => (-1, -1) };
    private static object? GetTextGeometryIdentity(Control owner) => owner switch
    { TextBox textBox => textBox.TextGeometryIdentity, TextEditor editor => editor.TextGeometryIdentity, _ => null };
    private static object GetTextLayoutIdentity(Control owner) => owner switch
    { TextBox textBox => textBox.TextLayoutIdentity, TextEditor editor => editor.TextLayoutIdentity, _ => owner.GetType() };
    private static bool IsTextPointerWithinDrawnBounds(Control owner, double x, double y, LogicalBounds bounds)
    {
        if (owner is TextBox textBox)
            return textBox.GetVisibleTextRowBounds(bounds).Contains(x, y);
        if (owner is TextEditor editor)
        {
            LogicalBounds text = editor.GetTextBounds(bounds);
            LogicalBounds viewport = new(text.X, text.Y, editor.TextViewportWidth(bounds), editor.TextViewportHeight(bounds));
            return viewport.Contains(x, y);
        }
        return false;
    }

    internal bool RefreshTextPointerAutoScrollGeometry(Control control)
    {
        VerifyOwnerThread();
        if (!TryGetTextPointerAutoScrollPlacement(control, out LogicalBounds bounds, out _)) return false;
        if (control is TextEditor editor) RefreshEditorGeometry(editor, bounds);
        else if (control is TextBox textBox) RefreshTextBoxGeometry(textBox, bounds);
        else return false;
        return true;
    }

    internal void InvalidateTextWordClickCandidate()
    {
        VerifyOwnerThread();
        _textWordClickCandidate = null;
        _textWordClickPress = null;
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
        get { VerifyOwnerThread(); ThrowIfDisposed(); return _inputOwner == InputOwner.Mouse && _activeSlider is not null && IsCurrent(_activeSlider); }
    }

    internal bool TryGetCurrentSliderCapture(Slider slider, long attachmentVersion, out double pointerX,
        out double pointerY, out long interactionGeneration)
    {
        VerifyOwnerThread(); ThrowIfDisposed();
        if (slider.AttachmentVersion == attachmentVersion && _inputOwner == InputOwner.Mouse &&
            ReferenceEquals(_activeSlider, slider) && IsSliderCaptureCurrent(slider))
        {
            pointerX = _pointerX;
            pointerY = _pointerY;
            interactionGeneration = _activeSliderInteractionGeneration;
            return true;
        }
        pointerX = pointerY = 0;
        interactionGeneration = 0;
        return false;
    }

    internal bool TryGetSliderTestingContentBounds(Slider slider, out LogicalBounds contentBounds,
        out LogicalBounds clipBounds)
    {
        VerifyOwnerThread(); ThrowIfDisposed();
        if (!IsCurrent(slider) || !TryGetDisplayPlacement(slider, out _, out clipBounds, completedLayoutOnly: true))
        {
            contentBounds = default;
            clipBounds = default;
            return false;
        }
        contentBounds = GetContentBounds(slider);
        return double.IsFinite(contentBounds.X) && double.IsFinite(contentBounds.Y) &&
            double.IsFinite(contentBounds.Width) && double.IsFinite(contentBounds.Height) &&
            contentBounds.Width >= 0 && contentBounds.Height >= 0;
    }

    internal bool HasSliderFocus => _keyboardFocused && _focusedControl is Slider slider && IsFocusedCurrent(slider);
    internal bool HasScrollBarFocus => _keyboardFocused && _focusedControl is ScrollBar bar && IsFocusedCurrent(bar) && bar.HasScrollableRange &&
        !IsCompositeScrollBar(bar);

    internal bool RouteFocusedRangeKey(RangeControlKey key, bool isRepeat, bool shift, bool control, bool alt, bool super)
    {
        VerifyOwnerThread();
        if (_disposed) return false;
        Control? target = _focusedControl;
        if (target is Slider ? !HasSliderFocus : target is ScrollBar ? !HasScrollBarFocus : true) return false;
        if (target is Slider)
            SliderKeyPressed(key, isRepeat, shift, control || super, alt, target);
        else
            ScrollBarKeyPressed(key, shift, control, alt, super, target);
        return true;
    }

    internal bool TryGetEditorScrollGesture(TextEditor editor, out long gestureId,
        out ScrollBarOrientation orientation, out bool dragging)
    {
        if (_editorScrollCapture is { } capture && ReferenceEquals(capture.Editor, editor) &&
            IsCurrentEditorScrollCapture(capture))
        {
            gestureId = capture.GestureId;
            orientation = capture.Geometry.Orientation;
            dragging = capture.Dragging;
            return true;
        }
        gestureId = 0;
        orientation = default;
        dragging = false;
        return false;
    }

    private static bool IsCompositeScrollBar(ScrollBar bar)
    {
        for (UiElement? current = bar.Parent; current is not null; current = current.Parent)
            if (current is ListBox or ListView or TreeView) return true;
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
            _activeAttachmentVersion == editor.AttachmentVersion && _editorScrollCapture is null;
    }

    internal bool TryGetTextEditorSelectionGesture(TextEditor editor, out long generation)
    {
        VerifyOwnerThread(); ThrowIfDisposed(); ArgumentNullException.ThrowIfNull(editor);
        generation = _activeEditorSelectionGestureGeneration;
        return generation > 0 && IsCurrentTextEditorMouseInteraction(editor);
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
        focused.AttachmentVersion == _focusedAttachmentVersion && FindDataGrid(focused) is { } grid &&
        grid.IsSelectedEditor(focused) && IsInRoot(focused) && IsEnabled(focused) && HasPlacement(focused);
    internal Control? TestingFocusedControl { get { VerifyOwnerThread(); return _focusedControl; } }

    internal bool DataGridKeyPressed(EditorKey key, bool shift, bool repeat)
    {
        VerifyOwnerThread(); ThrowIfDisposed();
        Control? source = _focusedControl; DataGrid? grid = FindDataGrid(source);
        if (source is null || grid is null || !grid.OwnsEditor(source, out _, out _)) return false;
        long admissionFocus = _keyboardFocusRevision, admissionInput = _inputRevision,
            admissionInteraction = _interactionGeneration, sourceAttachment = source.AttachmentVersion;
        DisableRevisionStamp gridDisableStamp = CaptureDataGridDisableRevisionStamp(grid);
        DisableRevisionStamp sourceDisableStamp = CaptureDisableRevisionStamp(source);
        EnsureCurrent();
        if (_disposed || grid.IsDisposed || !ReferenceEquals(_focusedControl, source) || source.IsDisposed ||
            !gridDisableStamp.IsCurrent || !sourceDisableStamp.IsCurrent || !IsEnabled(grid) || source.AttachmentVersion != sourceAttachment ||
            !IsInRoot(grid) || !grid.OwnsEditor(source, out _, out _)) return true;
        if (_inputOwner != InputOwner.None || !_keyboardFocused || !grid.IsSelectedEditor(source)) return true;
        _inputRevision++;
        long focusRevision = _keyboardFocusRevision, inputRevision = _inputRevision, interaction = _interactionGeneration;
        if (!grid.OwnsEditor(source, out int sourceRow, out int sourceColumn)) return true;
        long rowIdentity = grid.GetCellRowIdentity(sourceRow), rowGeneration = grid.RowGeneration,
            editGeneration = grid.EditGeneration, lockGeneration = grid.GetCellLockGeneration(sourceRow, sourceColumn);
        bool startsCellDraft = (key is EditorKey.Enter or EditorKey.F2) && !grid.HasPendingEdit;
        string? expectedDraftText = grid.PendingDraftText;
        bool ContinuationCurrent() => !_disposed && !grid.IsDisposed && IsEnabled(grid) && IsInRoot(grid) &&
            ReferenceEquals(_focusedControl, source) && _keyboardFocusRevision == focusRevision &&
            _inputRevision == inputRevision && _interactionGeneration == interaction &&
            _inputOwner == InputOwner.None &&
            ((gridDisableStamp.IsCurrent && grid.IsGridCellControl(source) && source.AttachmentVersion == sourceAttachment && sourceDisableStamp.IsCurrent) ||
             !grid.HasPendingEdit && grid.IsGridContinuationCurrent(source, rowIdentity, sourceColumn, rowGeneration,
                editGeneration, lockGeneration, expectedDraftText));
        if (admissionFocus != focusRevision || admissionInput + 1 != inputRevision || admissionInteraction != interaction) return true;
        if (repeat && key is (EditorKey.Enter or EditorKey.F2)) return true;
        bool handled = grid.HandleGridKey(key, shift, ContinuationCurrent);
        if (!handled || _disposed || grid.IsDisposed) return handled;
        if (!gridDisableStamp.IsCurrent || !IsEnabled(grid) || _keyboardFocusRevision != focusRevision ||
            _inputRevision != inputRevision || _interactionGeneration != interaction) return true;
        Control? target = grid.SelectedEditor;
        if (target is not null && !ReferenceEquals(target, source))
        {
            bool deferredGridHandoff = grid.TryGetDraftFocusHandoff(source, out Control? handoffTarget,
                out long handoffFocusAttachment) && ReferenceEquals(target, handoffTarget) &&
                handoffFocusAttachment == sourceAttachment;
            if (deferredGridHandoff)
            {
                // Let layout reconciliation consume the grid's generation-checked replacement handoff.
                _changed();
                return true;
            }
            if (!SetFocusedControl(target, NumericFocusDisposition.Preserve)) return true;
            if (startsCellDraft && target is TextBox draftEditor && grid.HasPendingEdit &&
                grid.IsExpectedDraftHandoff(source, rowIdentity, sourceColumn, editGeneration) &&
                ReferenceEquals(grid.SelectedEditor, draftEditor))
                _pendingGridDraftFocus = new PendingGridDraftFocus(grid, source, draftEditor, rowIdentity,
                    sourceColumn, grid.AttachmentVersion, grid.DisableRevision, rowGeneration, lockGeneration,
                    source.AttachmentVersion, editGeneration, grid.EditGeneration, draftEditor.AttachmentVersion,
                    _keyboardFocusRevision, _inputRevision, _interactionGeneration);
            RevealFocusedControl(target, target.AttachmentVersion, requireFocused: true);
        }
        _changed();
        return true;
    }

    internal bool DataGridCopyKeyPressed(Func<string, string?>? writeClipboard, Func<bool>? stillAdmissible = null)
    {
        VerifyOwnerThread();
        if (_disposed || writeClipboard is null || !_keyboardFocused || _inputOwner != InputOwner.None ||
            _semanticInvocation || _dragDrop?.HasInputOperation == true || _focusedControl is not Control source ||
            FindDataGrid(source) is not { } grid || grid.HasPendingEdit || !grid.IsSelectedEditor(source) ||
            !grid.OwnsEditor(source, out int row, out int column) || grid.SelectedCell != (row, column) ||
            !IsCurrentKeyboardTarget(source) || !TryGetDisplayPlacement(source, out LogicalBounds bounds,
                out LogicalBounds clip, completedLayoutOnly: true) || bounds.Intersect(clip).Width <= 0 ||
            bounds.Intersect(clip).Height <= 0)
            return false;

        long focusRevision = _keyboardFocusRevision, inputRevision = _inputRevision,
            interactionGeneration = _interactionGeneration, gridAttachment = grid.AttachmentVersion,
            sourceAttachment = source.AttachmentVersion, rowGeneration = grid.RowGeneration,
            rowsStructure = grid.RowsChildStructureRevision, editGeneration = grid.EditGeneration,
            rowIdentity = grid.GetCellRowIdentity(row);
        var gridAdmission = new DataGridFocusAdmission(grid, source, row, column, sourceAttachment,
            rowGeneration, rowsStructure, editGeneration, PendingEditAtAdmission: false, EstablishFirstCell: false);
        string committedText = grid.GetCellText(row, column);
        bool Current() => !_disposed && !_semanticInvocation && _dragDrop?.HasInputOperation != true &&
            _keyboardFocused && _inputOwner == InputOwner.None && ReferenceEquals(_focusedControl, source) &&
            _focusedAttachmentVersion == sourceAttachment && _keyboardFocusRevision == focusRevision &&
            _inputRevision == inputRevision && _interactionGeneration == interactionGeneration &&
            !source.IsDisposed && source.IsAttached && source.AttachmentVersion == sourceAttachment &&
            !grid.IsDisposed && grid.AttachmentVersion == gridAttachment && gridAdmission.IsCurrent() &&
            grid.IsSelectedEditor(source) &&
            grid.OwnsEditor(source, out int currentRow, out int currentColumn) && currentColumn == column &&
            grid.GetCellRowIdentity(currentRow) == rowIdentity && grid.SelectedCell == (currentRow, currentColumn) &&
            string.Equals(grid.GetCellText(currentRow, currentColumn), committedText, StringComparison.Ordinal) &&
            IsCurrentKeyboardTarget(source) && TryGetDisplayPlacement(source, out LogicalBounds currentBounds,
                out LogicalBounds currentClip, completedLayoutOnly: true) &&
            currentBounds.Intersect(currentClip).Width > 0 && currentBounds.Intersect(currentClip).Height > 0;

        if (stillAdmissible?.Invoke() == false || !Current()) return false;
        _ = writeClipboard(committedText);
        return true;
    }

    internal bool DataGridTabPressed(bool backwards)
    {
        VerifyOwnerThread(); ThrowIfDisposed();
        Control? source = _focusedControl; DataGrid? grid = FindDataGrid(source);
        if (source is null || grid is null || !grid.OwnsEditor(source, out _, out _)) return false;
        long admissionFocus = _keyboardFocusRevision, admissionInput = _inputRevision,
            admissionInteraction = _interactionGeneration, sourceAttachment = source.AttachmentVersion;
        DisableRevisionStamp gridDisableStamp = CaptureDataGridDisableRevisionStamp(grid);
        DisableRevisionStamp sourceDisableStamp = CaptureDisableRevisionStamp(source);
        EnsureCurrent();
        if (_disposed || grid.IsDisposed || !ReferenceEquals(_focusedControl, source) || source.IsDisposed ||
            !gridDisableStamp.IsCurrent || !sourceDisableStamp.IsCurrent || !IsEnabled(grid) || source.AttachmentVersion != sourceAttachment ||
            !IsInRoot(grid) || !grid.OwnsEditor(source, out _, out _)) return true;
        if (_inputOwner != InputOwner.None || !_keyboardFocused || !grid.IsSelectedEditor(source)) return true;
        if (!grid.HasPendingEdit) return false;
        _inputRevision++;
        long focusRevision = _keyboardFocusRevision, inputRevision = _inputRevision, interaction = _interactionGeneration;
        if (!grid.OwnsEditor(source, out int sourceRow, out int sourceColumn)) return true;
        long rowIdentity = grid.GetCellRowIdentity(sourceRow), rowGeneration = grid.RowGeneration,
            editGeneration = grid.EditGeneration, lockGeneration = grid.GetCellLockGeneration(sourceRow, sourceColumn);
        string? expectedDraftText = grid.PendingDraftText;
        bool ContinuationCurrent() => !_disposed && !grid.IsDisposed && IsEnabled(grid) && IsInRoot(grid) &&
            ReferenceEquals(_focusedControl, source) && _keyboardFocusRevision == focusRevision &&
            _inputRevision == inputRevision && _interactionGeneration == interaction &&
            _inputOwner == InputOwner.None &&
            ((gridDisableStamp.IsCurrent && grid.IsGridCellControl(source) && source.AttachmentVersion == sourceAttachment && sourceDisableStamp.IsCurrent) ||
             !grid.HasPendingEdit && grid.IsGridContinuationCurrent(source, rowIdentity, sourceColumn, rowGeneration,
                editGeneration, lockGeneration, expectedDraftText));
        if (admissionFocus != focusRevision || admissionInput + 1 != inputRevision || admissionInteraction != interaction) return true;
        bool traverse = grid.HandleGridTab(backwards, ContinuationCurrent);
        if (_disposed || grid.IsDisposed) return true;
        if (!gridDisableStamp.IsCurrent || !IsEnabled(grid) || _keyboardFocusRevision != focusRevision ||
            _inputRevision != inputRevision || _interactionGeneration != interaction) return true;
        if (traverse)
        {
            if (grid.SelectedEditor is { } target && !ReferenceEquals(target, _focusedControl))
            { SetFocusedControl(target, NumericFocusDisposition.Preserve); RevealFocusedControl(target, target.AttachmentVersion, requireFocused: true); }
            _changed(); return true;
        }
        if (!grid.HasPendingEdit && _keyboardFocused && _inputOwner == InputOwner.None)
        {
            EnsureCurrent();
            if (!_disposed && !grid.IsDisposed && IsInRoot(grid) && IsEnabled(grid) && !grid.HasPendingEdit &&
                (_focusedControl is null || ReferenceEquals(_focusedControl, source) && _keyboardFocusRevision == focusRevision) &&
                grid.SelectedEditor is { } finalTarget && !ReferenceEquals(finalTarget, _focusedControl))
            {
                if (!SetFocusedControl(finalTarget, NumericFocusDisposition.Preserve)) return true;
                RevealFocusedControl(finalTarget, finalTarget.AttachmentVersion, requireFocused: true);
            }
        }
        return false;
    }

    private static DataGrid? FindDataGrid(Control? control)
    {
        for (UiElement? current = control?.Parent; current is not null; current = current.Parent)
            if (current is DataGrid grid) return grid;
        return null;
    }
    internal bool HasTypeAheadFocus
    {
        get
        {
            VerifyOwnerThread(); ThrowIfDisposed();
            if (_focusedControl is DropDownList rawList)
                return !rawList.IsDisposed && rawList.AttachmentVersion == _focusedAttachmentVersion &&
                    !_updating && _keyboardFocused && _inputOwner == InputOwner.None && !_semanticInvocation &&
                    !rawList.IsPressed && !rawList.HasOpenInteraction && !ReferenceEquals(_queuedDropDownRequest?.Owner, rawList) &&
                    rawList.IsAttached && !rawList.HasDetachingSubtree() &&
                    IsCurrentKeyboardTarget(rawList, _focusedAttachmentVersion) &&
                    IsTypeAheadControlEligible(rawList);
            EnsureCurrent();
            if (_focusedControl is ListViewRow listViewRow && ListView.TryGetOwnedRow(listViewRow, out ListView view, out ListViewItem? viewFocusedItem, out bool header))
            {
                bool eligible = viewFocusedItem is not null && !header && _keyboardFocused && _inputOwner == InputOwner.None && IsCurrentKeyboardTarget(listViewRow) &&
                    IsListViewInputCurrent(view, listViewRow) && IsTypeAheadOwnerEligible(view) && IsTypeAheadControlEligible(listViewRow);
                if (!eligible) view.ResetTypeAhead();
                return eligible;
            }
            if (_focusedControl is not Button button) return false;
            if (ListBox.TryGetOwnedButton(button, out ListBox list, out ListItem? focusedItem, out _))
            {
                bool eligible = focusedItem is not null && _keyboardFocused && _inputOwner == InputOwner.None && IsCurrentKeyboardTarget(button) &&
                    IsListInputCurrent(list, button) && IsTypeAheadOwnerEligible(list) && IsTypeAheadControlEligible(button);
                if (!eligible) list.ResetTypeAhead();
                return eligible;
            }
            if (TreeView.TryGetOwnedButton(button, out TreeView tree, out _, out _))
            {
                bool eligible = _keyboardFocused && _inputOwner == InputOwner.None && IsCurrentKeyboardTarget(button) &&
                    IsTreeInputCurrent(tree, button) && IsTypeAheadOwnerEligible(tree) && IsTypeAheadControlEligible(button);
                if (!eligible) tree.ResetTypeAhead();
                return eligible;
            }
            return false;
        }
    }

    internal void TypeAheadText(string text)
    {
        VerifyOwnerThread(); ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(text);
        if (_focusedControl is DropDownList closedList)
        {
            if (text.Length == 0) return;
            if (!HasTypeAheadFocus) { if (!closedList.IsDisposed) closedList.ResetTypeAhead(); return; }
            Control? originalFocus = _focusedControl;
            long attachment = _focusedAttachmentVersion, selectionRevision = closedList.SelectionRevision;
            IReadOnlyList<DropDownOption> options = closedList.Options;
            long focusRevision = _keyboardFocusRevision, interaction = _interactionGeneration;
            _inputRevision++;
            long reservedInput = _inputRevision;
            var attempt = closedList.PrepareTypeAhead(text);
            long prefixSerial = attempt.Serial;
            var ancestors = CaptureTypeAheadAncestry(closedList);
            DisableRevisionStamp disableStamp = CaptureDisableRevisionStamp(closedList);
            bool Current() => !_disposed && !closedList.IsDisposed && !_updating && _keyboardFocused &&
                !closedList.IsPressed && !closedList.HasOpenInteraction && !ReferenceEquals(_queuedDropDownRequest?.Owner, closedList) &&
                closedList.IsAttached && !closedList.HasDetachingSubtree() && ReferenceEquals(_focusedControl, originalFocus) &&
                ReferenceEquals(originalFocus, closedList) && _focusedAttachmentVersion == attachment && closedList.AttachmentVersion == attachment &&
                closedList.SelectionRevision == selectionRevision && ReferenceEquals(closedList.Options, options) &&
                _keyboardFocusRevision == focusRevision && _inputRevision == reservedInput && _interactionGeneration == interaction &&
                _inputOwner == InputOwner.None && !_semanticInvocation && closedList.TypeAheadSerial == prefixSerial &&
                IsCurrentKeyboardTarget(closedList, attachment) && IsTypeAheadControlEligible(closedList) && IsTypeAheadAncestryCurrent(ancestors);
            EnsureCurrent();
            if (!Current() || attempt.Match < 0 || attempt.Match == closedList.SelectedIndex) return;
            _ = closedList.TryCommitTypeAheadSelection(attempt.Match, selectionRevision, attachment,
                () => Current() && disableStamp.IsCurrent);
            return;
        }
        EnsureCurrent();
        if (text.Length == 0 || !HasTypeAheadFocus) return;
        _inputRevision++;
        if (_focusedControl is Button button)
        {
            if (ListBox.TryGetOwnedButton(button, out ListBox list, out _, out _))
            {
                list.TypeAhead(text);
                return;
            }
            if (TreeView.TryGetOwnedButton(button, out TreeView owner, out _, out _)) owner.TypeAhead(text);
            return;
        }
        if (_focusedControl is ListViewRow row && ListView.TryGetOwnedRow(row, out ListView view, out ListViewItem? item, out bool header) && item is not null && !header)
            view.TypeAhead(text);
    }

    internal bool TryAdvancePopupInputRevision()
    {
        VerifyOwnerThread();
        if (_disposed) return false;
        _inputRevision++;
        return true;
    }

    internal BlockLayoutResult? GetCurrentPopupLayout()
    {
        VerifyOwnerThread();
        if (_disposed || !_usesBlockLayout || !_hasViewport || _updating || _stateMutation || _modelDirty ||
            _stateChanged || _blockInvalidation != UiChangeKind.None) return null;
        return _completedBlockLayout;
    }

    internal bool HasReadOnlyTextFocus => HasTextFocus && (_focusedControl switch
    {
        TextBox textBox => textBox.IsReadOnly,
        TextEditor editor => editor.IsReadOnly,
        _ => false
    });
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
        if (key is EditorKey.Left or EditorKey.Right)
        {
            if (shift || control || alt || super) return false;
            return TabHeaderArrowPressed(key == EditorKey.Right, isRepeat, false, false, false);
        }
        if (key is EditorKey.PageUp or EditorKey.PageDown)
        {
            if (alt || super) return false;
            if (_focusedControl is TextEditor editor)
            {
                if (control || !_keyboardFocused || _inputOwner != InputOwner.None || !HasEditorFocus ||
                    !ReferenceEquals(_focusedControl, editor) || !IsCurrentKeyboardTarget(editor)) return false;
                EditorKeyPressed(key, shift, control: false, expectedTarget: editor);
                return true;
            }
            if (_focusedControl is Slider slider)
            {
                if (shift || control || !_keyboardFocused || _inputOwner != InputOwner.None || !HasSliderFocus ||
                    !ReferenceEquals(_focusedControl, slider) || !IsCurrentKeyboardTarget(slider)) return false;
                SliderKeyPressed(key == EditorKey.PageDown ? RangeControlKey.PageDown : RangeControlKey.PageUp,
                    isRepeat, shift: false, control: false, alt: false, expectedTarget: slider);
                return true;
            }
            if (_focusedControl is ScrollBar scrollBar)
            {
                if (shift || control || !_keyboardFocused || _inputOwner != InputOwner.None || !HasScrollBarFocus ||
                    !ReferenceEquals(_focusedControl, scrollBar) || !IsCurrentKeyboardTarget(scrollBar)) return false;
                ScrollBarKeyPressed(key == EditorKey.PageDown ? RangeControlKey.PageDown : RangeControlKey.PageUp,
                    shift: false, control: false, alt: false, super: false, expectedTarget: scrollBar);
                return true;
            }
            return PageNavigationKey(key == EditorKey.PageDown, shift, control, alt, super);
        }
        return false;
    }

    internal bool ToolBarNavigationKeyPressed(EditorKey key, bool isRepeat, bool shift, bool control, bool alt, bool super)
    {
        VerifyOwnerThread(); ThrowIfDisposed(); EnsureCurrent();
        if (shift || control || alt || super || _inputOwner != InputOwner.None || !_keyboardFocused ||
            _focusedControl is not Button current || current.IsDisposed || current.Parent is not ToolBar toolbar || !IsDirectToolBarButton(current, toolbar)) return false;
        Button[] eligible = GetEligibleToolBarButtons(toolbar);
        if (eligible.Length == 0) return false;
        int index = Array.FindIndex(eligible, button => ReferenceEquals(button, current));
        if (index < 0) return false;
        int next = key switch
        {
            EditorKey.Left => Math.Max(0, index - 1),
            EditorKey.Right => Math.Min(eligible.Length - 1, index + 1),
            EditorKey.Home => 0,
            EditorKey.End => eligible.Length - 1,
            _ => -1
        };
        if (next < 0) return false;
        Button target = eligible[next];
        ToolBarStamp? revealStamp = CaptureToolBarStamp(target);
        long buttonDisableRevision = target.DisableRevision;
        bool focused = revealStamp is { } stamp && SetFocusedControl(target, toolbarRequest: stamp);
        if (focused) RevealToolBarButton(target, revealStamp!.Value, buttonDisableRevision);
        return true;
    }

    private void RevealToolBarButton(Button button, ToolBarStamp stamp, long buttonDisableRevision)
    {
        long focusRevision = _keyboardFocusRevision;
        long inputRevision = _inputRevision;
        long interactionGeneration = _interactionGeneration;
        InputOwner inputOwner = _inputOwner;
        bool IsCurrent() => !_disposed && !button.IsDisposed && button.DisableRevision == buttonDisableRevision &&
            IsToolBarStampTargetCurrent(stamp) && IsDirectToolBarButton(button, stamp.Owner) && button.IsTabStop &&
            IsEnabled(button) && IsVisibleForInput(button) && HasPlacement(button) && _keyboardFocused &&
            ReferenceEquals(_focusedControl, button) && _keyboardFocusRevision == focusRevision &&
            _inputRevision == inputRevision && _interactionGeneration == interactionGeneration && _inputOwner == inputOwner;

        if (!IsCurrent()) return;
        try { EnsureCurrent(); }
        catch (ObjectDisposedException) when (_disposed) { return; }
        if (!IsCurrent()) return;
        bool moved = RevealControl(button, IsCurrent);
        if (!IsCurrent()) return;
        if (!moved) return;
        if (!IsCurrent()) return;
        try { EnsureCurrent(); }
        catch (ObjectDisposedException) when (_disposed) { return; }
        if (!IsCurrent()) return;
    }

    private bool IsDirectToolBarButton(Button button, ToolBar toolbar) => !_disposed && !button.IsDisposed && !toolbar.IsDisposed &&
        ReferenceEquals(button.Parent, toolbar) && IsInRoot(toolbar) && ContainsCurrentElement(toolbar) &&
        ContainsCurrentControl(button);

    private ToolBarStamp? CaptureToolBarStamp(Button button)
    {
        if (button.IsDisposed || button.Parent is not ToolBar owner || owner.IsDisposed) return null;
        return new ToolBarStamp(button, owner, button.AttachmentVersion, owner.AttachmentVersion, owner.EnabledGeneration,
            _focusedControl, _focusedControl?.AttachmentVersion ?? 0, _keyboardFocusRevision, _inputRevision,
            _interactionGeneration, _inputOwner, unchecked(++_nextToolBarStampId));
    }

    private bool IsToolBarStampTargetCurrent(ToolBarStamp stamp) => !stamp.Button.IsDisposed && !stamp.Owner.IsDisposed &&
        stamp.Button.AttachmentVersion == stamp.ButtonAttachment && stamp.Owner.AttachmentVersion == stamp.OwnerAttachment &&
        stamp.Owner.EnabledGeneration == stamp.OwnerEnabledGeneration && stamp.Owner.IsEnabled &&
        ReferenceEquals(stamp.Button.Parent, stamp.Owner) && IsInRoot(stamp.Owner) &&
        ContainsCurrentElement(stamp.Owner) && ContainsCurrentControl(stamp.Button);

    private bool IsToolBarStampSourceCurrent(ToolBarStamp stamp) => IsToolBarStampTargetCurrent(stamp) &&
        ReferenceEquals(_focusedControl, stamp.SourceFocus) &&
        (stamp.SourceFocus is null || !stamp.SourceFocus.IsDisposed && stamp.SourceFocus.AttachmentVersion == stamp.SourceFocusAttachment) &&
        _keyboardFocusRevision == stamp.SourceFocusRevision && _inputRevision == stamp.SourceInputRevision &&
        _interactionGeneration == stamp.SourceInteractionGeneration && _inputOwner == stamp.SourceInputOwner;

    private bool IsSameActiveToolBarStamp(ToolBarStamp stamp) => _activeToolBarStamp is { } active &&
        active.Identity == stamp.Identity && ReferenceEquals(active.Button, stamp.Button) &&
        active.ButtonAttachment == stamp.ButtonAttachment && ReferenceEquals(_activeButton, stamp.Button) &&
        _activeAttachmentVersion == stamp.ButtonAttachment;

    private bool IsCurrentToolBarCapture(ToolBarStamp stamp) => IsSameActiveToolBarStamp(stamp) &&
        IsToolBarStampTargetCurrent(stamp) && _activeToolBarStamp is { } active &&
        ReferenceEquals(_focusedControl, active.ActiveFocus) &&
        (active.ActiveFocus is null || !active.ActiveFocus.IsDisposed && active.ActiveFocus.AttachmentVersion == active.ActiveFocusAttachment) &&
        _keyboardFocusRevision == active.ActiveFocusRevision && _interactionGeneration == active.ActiveInteractionGeneration &&
        _inputRevision == active.ActiveInputRevision && _inputOwner == active.ActiveInputOwner;

    private void InstallToolBarCapture(ToolBarStamp stamp, Control? focus, long focusRevision,
        long inputRevision, long interactionGeneration, InputOwner owner)
    {
        _activeToolBarStamp = stamp with
        {
            ActiveFocus = focus,
            ActiveFocusAttachment = focus?.AttachmentVersion ?? 0,
            ActiveFocusRevision = focusRevision,
            ActiveInputRevision = inputRevision,
            ActiveInteractionGeneration = interactionGeneration,
            ActiveInputOwner = owner
        };
    }

    private bool SetToolBarActivePath(ToolBarStamp stamp, Control? control)
    {
        if (!IsCurrentToolBarCapture(stamp)) return false;
        var active = new HashSet<UiElement>(ReferenceEqualityComparer.Instance);
        if (control is not null)
            for (UiElement? current = control; current is not null; current = current.Parent) active.Add(current);
        foreach (UiElement element in _elements.ToArray())
        {
            if (!IsCurrentToolBarCapture(stamp)) return false;
            if (!element.IsDisposed && IsInRoot(element)) SetElementState(element, active: active.Contains(element));
            if (!IsCurrentToolBarCapture(stamp)) return false;
        }
        return IsCurrentToolBarCapture(stamp);
    }

    private bool ClearToolBarActivePath(ToolBarStamp stamp, long focusRevision, long inputRevision, long interactionGeneration)
    {
        bool CleanupCurrent() => !_disposed && _activeToolBarStamp is null && _activeButton is null &&
            _activeControl is null && _keyboardFocusRevision == focusRevision && _inputRevision == inputRevision &&
            _interactionGeneration == interactionGeneration && _inputOwner == InputOwner.None;
        foreach (UiElement element in _elements.ToArray())
        {
            if (!CleanupCurrent()) return false;
            if (!element.IsDisposed && IsInRoot(element)) SetElementState(element, active: false);
            if (!CleanupCurrent()) return false;
        }
        return CleanupCurrent();
    }

    private void RetireToolBarPressVisual(ToolBarStamp stamp)
    {
        Button button = stamp.Button;
        bool sameButtonHasNewCapture = ReferenceEquals(_activeButton, button) || ReferenceEquals(_activeControl, button) ||
            _activeToolBarStamp is { } active && ReferenceEquals(active.Button, button) ||
            _activeLabelTarget is Button labelTarget && ReferenceEquals(labelTarget, button);
        if (!sameButtonHasNewCapture && !button.IsDisposed &&
            button.AttachmentVersion == stamp.ButtonAttachment && ReferenceEquals(button.Parent, stamp.Owner) &&
            IsInRoot(button) && ContainsCurrentControl(button)) button.Release(activate: false);
    }

    private bool CancelToolBarCapture(ToolBarStamp stamp, bool reconciliation)
    {
        if (!IsSameActiveToolBarStamp(stamp)) return false;
        Button button = stamp.Button;
        Control? focus = _focusedControl;
        long focusAttachment = focus?.AttachmentVersion ?? 0;
        long focusRevision = _keyboardFocusRevision;
        long inputRevision = _inputRevision;
        long interaction = _interactionGeneration;
        InputOwner owner = _inputOwner;
        _inputRevision++;
        _activeButton = null; _activeTabHeaderGesture = null;
        _activeDatePickerCapture = null;
        _activeCalendarSnapshot = null;
        _activeAttachmentVersion = 0;
        _activeControl = null;
        ClearActiveButtonToolBar();
        SetInputOwner(InputOwner.None);
        long cleanupInputRevision = unchecked(inputRevision + 1);
        long cleanupInteraction = unchecked(interaction + (owner == InputOwner.None ? 0 : 1));
        bool CleanupCurrent() => !_disposed && _activeToolBarStamp is null && _activeButton is null && _activeControl is null &&
            ReferenceEquals(_focusedControl, focus) && (focus is null || !focus.IsDisposed && focus.AttachmentVersion == focusAttachment) &&
            _keyboardFocusRevision == focusRevision && _inputRevision == cleanupInputRevision &&
            _interactionGeneration == cleanupInteraction && _inputOwner == InputOwner.None;
        if (!ClearToolBarActivePath(stamp, focusRevision, cleanupInputRevision, cleanupInteraction) || !CleanupCurrent())
        { RetireToolBarPressVisual(stamp); return true; }
        if (!button.IsDisposed && button.AttachmentVersion == stamp.ButtonAttachment &&
            ReferenceEquals(button.Parent, stamp.Owner) && ContainsCurrentControl(button))
        {
            if (reconciliation)
            {
                bool previous = _stateMutation;
                _stateMutation = true;
                try { button.Cancel(); }
                finally { _stateMutation = previous; }
            }
            else button.Cancel();
        }
        return true;
    }

    private void CompleteToolBarRelease(ToolBarStamp stamp, bool activate, double? pointerX = null, double? pointerY = null,
        Func<bool>? activationCurrent = null)
    {
        if (!IsCurrentToolBarCapture(stamp))
        {
            if (IsSameActiveToolBarStamp(stamp)) CancelToolBarCapture(stamp, reconciliation: true);
            return;
        }
        Button button = stamp.Button;
        long expectedInput = _inputRevision;
        long expectedFocusRevision = stamp.ActiveFocusRevision;
        long expectedInteraction = unchecked(_interactionGeneration + 1);
        Control? expectedFocus = stamp.ActiveFocus;
        long expectedFocusAttachment = stamp.ActiveFocusAttachment;

        _activeButton = null; _activeTabHeaderGesture = null;
        _activeDatePickerCapture = null;
        _activeCalendarSnapshot = null;
        _activeAttachmentVersion = 0;
        _activeControl = null;
        ClearActiveButtonToolBar();
        SetInputOwner(InputOwner.None);
        bool CleanupCurrent() => !_disposed && _activeToolBarStamp is null && _activeButton is null && _activeControl is null &&
            _keyboardFocusRevision == expectedFocusRevision && _inputRevision == expectedInput &&
            _interactionGeneration == expectedInteraction && _inputOwner == InputOwner.None &&
            ReferenceEquals(_focusedControl, expectedFocus) &&
            (expectedFocus is null || !expectedFocus.IsDisposed && expectedFocus.AttachmentVersion == expectedFocusAttachment);

        if (_interactionGeneration != expectedInteraction || !ClearToolBarActivePath(stamp,
            expectedFocusRevision, expectedInput, expectedInteraction) || !CleanupCurrent())
        { RetireToolBarPressVisual(stamp); return; }
        if (button.IsDisposed || button.AttachmentVersion != stamp.ButtonAttachment ||
            !ReferenceEquals(button.Parent, stamp.Owner) || !ContainsCurrentControl(button)) return;

        button.Release(activate: false);
        if (!activate || activationCurrent?.Invoke() == false || !CleanupCurrent() || button.IsDisposed || button.AttachmentVersion != stamp.ButtonAttachment ||
            !ReferenceEquals(button.Parent, stamp.Owner) || !IsToolBarStampTargetCurrent(stamp)) return;
        if (!CleanupCurrent()) return;
        EnsureCurrent();
        if (!CleanupCurrent() || activationCurrent?.Invoke() == false || !IsToolBarStampTargetCurrent(stamp) ||
            !IsCurrentKeyboardTarget(button, stamp.ButtonAttachment) || !IsVisibleForInput(button) || !HasPlacement(button) ||
            pointerX is double x && pointerY is double y && !IsPlacementHit(button, x, y)) return;
        button.DispatchClick();
    }

    private bool IsCurrentActiveButtonToolBar(Button button) => _activeToolBarStamp is not { } stamp ||
        ReferenceEquals(stamp.Button, button) && IsCurrentToolBarCapture(stamp);

    private void ClearActiveButtonToolBar()
    {
        _activeToolBarStamp = null;
    }

    private void ClearMenuBarHeaderToolBarStamp(Button header)
    {
        if (_activeToolBarStamp is { } stamp && ReferenceEquals(stamp.Button, header) &&
            stamp.ButtonAttachment == header.AttachmentVersion && IsSameActiveToolBarStamp(stamp))
            _activeToolBarStamp = null;
    }

    private Button[] GetEligibleToolBarButtons(ToolBar toolbar, HashSet<Control>? placed = null)
    {
        if (toolbar.IsDisposed || !toolbar.IsEnabled || !IsInRoot(toolbar) || !ContainsCurrentElement(toolbar)) return [];
        return toolbar.InternalChildren.OfType<Button>().Where(button => IsDirectToolBarButton(button, toolbar) && button.IsTabStop &&
            IsEnabled(button) && (placed?.Contains(button) ?? HasPlacement(button))).ToArray();
    }

    internal bool TabHeaderArrowPressed(bool right, bool isRepeat, bool shift, bool control, bool alt)
    {
        VerifyOwnerThread(); ThrowIfDisposed();
        if (shift || control || alt || _inputOwner != InputOwner.None || !_keyboardFocused ||
            _focusedControl is not Button button) return false;
        if (!TryGetTabHeaderOwner(button, out TabView? owner, out int current) || !IsCurrentFocusTarget(button)) return false;
        TabView currentOwner = owner!;
        long focusRevision = _keyboardFocusRevision, inputRevision = _inputRevision, interaction = _interactionGeneration;
        long ownerAttachmentVersion = currentOwner.AttachmentVersion;
        long headerAttachmentVersion = button.AttachmentVersion;
        long structureRevision = currentOwner.StructureRevision, selectionRevision = currentOwner.SelectionRevision;
        EnsureCurrent();
        if (_disposed || !_keyboardFocused || _inputOwner != InputOwner.None || !ReferenceEquals(_focusedControl, button) ||
            _keyboardFocusRevision != focusRevision || _inputRevision != inputRevision || _interactionGeneration != interaction ||
            currentOwner.IsDisposed || currentOwner.AttachmentVersion != ownerAttachmentVersion ||
            currentOwner.StructureRevision != structureRevision || currentOwner.SelectionRevision != selectionRevision ||
            button.IsDisposed || button.AttachmentVersion != headerAttachmentVersion ||
            !TryGetTabHeaderOwner(button, out TabView? currentOwnerAfterEnsure, out int currentAfterEnsure) ||
            !ReferenceEquals(currentOwnerAfterEnsure, currentOwner) || currentAfterEnsure != current || !IsCurrentFocusTarget(button)) return true;
        if (isRepeat) return true;
        int next = Math.Clamp(current + (right ? 1 : -1), 0, currentOwner.PageCount - 1);
        if (next == current) return true;
        Button target = currentOwner.Headers[next];
        if (!TryGetTabHeaderOwner(target, out TabView? targetOwner, out int targetIndex) ||
            !ReferenceEquals(targetOwner, currentOwner) || targetIndex != next || !IsCurrentFocusTarget(target)) return true;
        long selectionRequestIdentity = currentOwner.SelectFromKeyboard(next);
        if (_disposed || currentOwner.IsDisposed || currentOwner.AttachmentVersion != ownerAttachmentVersion ||
            button.AttachmentVersion != headerAttachmentVersion || !IsInRoot(currentOwner) ||
            !currentOwner.IsHeaderSelectionRequestCurrent(selectionRequestIdentity) || currentOwner.SelectedIndex != next) return true;
        EnsureCurrent();
        return true;
    }

    internal ControlFrame Capture()
    {
        using var trace = UiBenchmarkTrace.Begin(_traceIdentity, "control.capture");
        VerifyOwnerThread();
        ThrowIfDisposed();
        EnsureCurrent();
        if (!_usesBlockLayout)
        {
            long legacyRevision = _modelRevision;
            var legacy = new CapturedControl[_placements.Count];
            try
            {
                for (var i = 0; i < _placements.Count; i++)
                {
                    var placement = _placements[i];
                    bool visible = IsVisible(placement.Control) &&
                        (placement.Control is not ScrollBar legacyBar || legacyBar.HasScrollableRange);
                    placement.Control.EnsureSupportedWhiteSpace();
                    if (placement.Control is TextEditor editor) RefreshEditorGeometry(editor, placement.Bounds);
                    if (placement.Control is TextBox textBox) RefreshTextBoxGeometry(textBox, placement.Bounds);
                    bool compiledButtonFace = DrawingStyleCapture.UsesCompiledButtonFace(placement.Control);
                    bool compiledRangeFace = DrawingStyleCapture.IsCompiledRangeFace(placement.Control);
                    if (visible && !compiledButtonFace)
                        DrawingStyleCapture.RejectUnsupportedGradient(placement.Control, "legacy control without shared box drawing");
                    var contentBounds = new LogicalBounds(0, 0, placement.Bounds.Width, placement.Bounds.Height);
                    ChoiceArtworkState? choiceArtwork = DrawingStyleCapture.CaptureChoiceArtwork(placement.Control);
                    CapturedBoxDecoration? compiledFace = visible && compiledRangeFace
                        ? DrawingStyleCapture.CaptureCompiledRangeFace(placement.Control) : null;
                    CapturedBoxDecoration? editorScrollBarFace = visible &&
                        placement.Control is TextEditor editorWithScrollBars &&
                        (editorWithScrollBars.ShowVerticalScrollBar || editorWithScrollBars.HorizontalScrollBarGutterEnabled)
                            ? DrawingStyleCapture.CaptureTextEditorScrollBarFace(placement.Control) : null;
                    (RgbColor? trackTop, RgbColor? trackBottom) = DrawingStyleCapture.CaptureCompiledSliderTrackEdges(placement.Control, compiledFace);
                    ControlDrawing? drawing = visible
                        ? placement.Control.CaptureDrawing(new ControlDrawingCaptureContext(
                            null, ReferenceEquals(placement.Control, _focusedControl) && _keyboardFocused,
                            SeparateBlockDecoration: compiledButtonFace,
                            MeasureText: _measureText, CompiledFace: compiledFace,
                            CompiledScrollBarFace: editorScrollBarFace,
                            SliderTrackTopEdgeColor: trackTop, SliderTrackBottomEdgeColor: trackBottom,
                            ChoiceArtwork: choiceArtwork, ContentBounds: new LogicalBounds(0, 0, contentBounds.Width, contentBounds.Height)))
                        : null;
                    if (_modelRevision != legacyRevision)
                        throw new InvalidOperationException("The UI tree changed during drawing capture; retry the paint.");
                    CapturedBoxDecoration? decoration = visible
                        ? compiledButtonFace ? DrawingStyleCapture.CaptureBoxDecoration(placement.Control, suppressThemeFace: true)
                            : null
                        : null;
                    legacy[i] = new CapturedControl(drawing,
                        placement.Bounds, contentBounds, decoration, placement.Control.CaptureForceDrawWhenOffscreen, placement.Clip,
                        placement.Control);
                }
                LogicalBounds surfaceBounds = _hasHostViewport ? _viewport : default;
                var surface = new CapturedControl(null, surfaceBounds, surfaceBounds,
                    new CapturedBoxDecoration(GetEffective(_root, StyleProperties.BackgroundColor),
                        new CapturedBorderEdge(0, null), new CapturedBorderEdge(0, null),
                        new CapturedBorderEdge(0, null), new CapturedBorderEdge(0, null),
                        BackgroundImage: GetEffective(_root, StyleProperties.BackgroundImage)),
                    false, surfaceBounds);
                return new ControlFrame(legacy, [surface, .. legacy], _visualSerial, GetCaretDamageCandidate(), _presentationTransitions.HasActiveTransitions);
            }
            catch (Exception captureError)
            {
                try { new ControlFrame(legacy).Dispose(); }
                catch (Exception cleanupError) { throw new AggregateException("Control capture and resource cleanup both failed.", captureError, cleanupError); }
                throw;
            }
        }
        var capturedControls = new List<CapturedControl>(_placements.Count);
        var drawOrder = new List<CapturedControl>();
        var placedControls = _blockPlacementMembers!;
        long revision = _modelRevision;
        BlockLayoutResult layoutSnapshot = _completedBlockLayout!;
        try
        {
            foreach (LayoutPaintEntry entry in layoutSnapshot.PaintOrder)
            {
                if (entry.Marker is { } marker) CaptureMarker(marker, entry.Clip);
                else if (entry.Element is { } element) CaptureNode(element, entry);
                else if (entry.Inline is { } inline) CaptureInline(inline, entry.Bounds, entry.Clip);
            }
            if (_tabTransferTarget is { IsDisposed: false } transferTarget && IsCurrentTabTransferTarget(transferTarget) &&
                transferTarget.HeaderViewport is { IsDisposed: false } transferViewport &&
                transferTarget.HeaderStrip is { IsDisposed: false } transferStrip &&
                layoutSnapshot.TryGetDisplayBounds(transferStrip, out LayoutBox transferStripBox) &&
                layoutSnapshot.TryGetDisplayBounds(transferViewport, out LayoutBox transferBox) &&
                layoutSnapshot.TryGetClip(transferViewport, out LogicalBounds transferClip))
            {
                LogicalBounds transferVisible = IntersectBounds(IntersectBounds(transferStripBox.BorderBox,
                    transferBox.BorderBox), transferClip);
                if (_hasHostViewport) transferVisible = IntersectBounds(transferVisible, _viewport);
                LogicalBounds cue = new(transferBox.BorderBox.X, Math.Max(transferBox.BorderBox.Y,
                    transferBox.BorderBox.Bottom - 2), transferBox.BorderBox.Width,
                    Math.Min(2, transferBox.BorderBox.Height));
                if (_hasHostViewport) transferClip = IntersectBounds(transferClip, _viewport);
                if (_pointerInside && transferVisible.Contains(_pointerX, _pointerY) && HasPositiveFiniteBounds(cue) &&
                    HasPositiveFiniteBounds(IntersectBounds(cue, transferClip)))
                    drawOrder.Add(new CapturedControl(null, cue, default,
                        new CapturedBoxDecoration(new RgbaColor(230, 168, 23, 255),
                            new CapturedBorderEdge(0, null), new CapturedBorderEdge(0, null),
                            new CapturedBorderEdge(0, null), new CapturedBorderEdge(0, null)), false, transferClip));
            }
            if (_modelRevision != revision) throw new InvalidOperationException("The UI tree changed during drawing capture; retry the paint.");
            return new ControlFrame(capturedControls.ToArray(), drawOrder.ToArray(), _visualSerial,
                GetCaretDamageCandidate(), _presentationTransitions.HasActiveTransitions);
        }
        catch (Exception captureError)
        {
            try { new ControlFrame(capturedControls.ToArray(), drawOrder.ToArray()).Dispose(); }
            catch (Exception cleanupError) { throw new AggregateException("Control capture and resource cleanup both failed.", captureError, cleanupError); }
            throw;
        }

        void CaptureNode(UiElement element, LayoutPaintEntry entry)
        {
            bool decorationOnly = entry.DecorationOnly, contentOnly = entry.ContentOnly;
            if (!layoutSnapshot.TryGetDisplayBounds(element, out LayoutBox box)) return;
            LogicalBounds clip = entry.Clip;
            var contentBounds = new LogicalBounds(box.ContentBox.X - box.BorderBox.X,
                box.ContentBox.Y - box.BorderBox.Y, box.ContentBox.Width, box.ContentBox.Height);
            bool visible = IsVisible(element) &&
                (element is not ScrollBar blockBar || HasScrollBarPaintRange(blockBar, layoutSnapshot));
            bool focused = element is Control focusedElement && ReferenceEquals(focusedElement, _focusedControl) && _keyboardFocused;
            bool compiledRangeFace = DrawingStyleCapture.IsCompiledRangeFace(element);
            ChoiceArtworkState? choiceArtwork = DrawingStyleCapture.CaptureChoiceArtwork(element);
            CapturedBoxDecoration? compiledFace = visible && compiledRangeFace ? DrawingStyleCapture.CaptureCompiledRangeFace(element) : null;
            CapturedBoxDecoration? editorScrollBarFace = visible && element is TextEditor editorWithScrollBars &&
                (editorWithScrollBars.ShowVerticalScrollBar || editorWithScrollBars.HorizontalScrollBarGutterEnabled)
                    ? DrawingStyleCapture.CaptureTextEditorScrollBarFace(element) : null;
            (RgbColor? trackTop, RgbColor? trackBottom) = DrawingStyleCapture.CaptureCompiledSliderTrackEdges(element, compiledFace);
            CapturedBoxDecoration? decoration = decorationOnly && visible
                ? DrawingStyleCapture.CaptureBoxDecoration(element,
                    suppressThemeFace: DrawingStyleCapture.UsesCompiledButtonFace(element)) : null;
            if (decorationOnly)
            {
                if (decoration is not null)
                    drawOrder.Add(new CapturedControl(null, box.BorderBox, contentBounds, decoration, false, clip));
                if (visible && element is (Button or CustomControl or TextBox) &&
                    GetEffective(element, StyleProperties.Outline) is { Width: > 0 } outline)
                {
                    double offset = GetEffective(element, StyleProperties.OutlineOffset);
                    if (offset >= 0)
                    {
                        double radius = GetEffective(element, StyleProperties.BorderRadius);
                        if (radius > 0) CaptureRoundedOutline(outline, offset, radius, box.BorderBox, entry.AncestorClip);
                        else CaptureOutline(outline, offset, box.BorderBox, entry.AncestorClip);
                    }
                }
                return;
            }
            if (!contentOnly) return;
            if (visible && element is TreeView treeView)
            {
                ControlDrawing? guides = treeView.CaptureBranchGuides(layoutSnapshot, box.ContentBox, out LogicalBounds guideClip);
                if (guides is not null)
                    drawOrder.Add(new CapturedControl(guides, box.BorderBox, contentBounds, null, false, guideClip));
            }
            if (element is Control control && placedControls.Contains(control))
            {
                control.EnsureSupportedWhiteSpace();
                PreparedTextLayout? preparedText = null;
                if (layoutSnapshot.TryGetPreparedText(control, out var prepared)) preparedText = prepared;
                if (control is TextEditor editor) RefreshEditorGeometry(editor, box.ContentBox);
                if (control is TextBox textBox) RefreshTextBoxGeometry(textBox, box.ContentBox);
                if (!visible) return;
                ControlDrawing drawing = control.CaptureDrawing(new ControlDrawingCaptureContext(preparedText,
                    ReferenceEquals(control, _focusedControl) && _keyboardFocused,
                    SeparateBlockDecoration: true, MeasureText: _measureText, CompiledFace: compiledFace,
                    CompiledScrollBarFace: editorScrollBarFace,
                    SliderTrackTopEdgeColor: trackTop, SliderTrackBottomEdgeColor: trackBottom,
                    ChoiceArtwork: choiceArtwork, ContentBounds: new LogicalBounds(0, 0, contentBounds.Width, contentBounds.Height)));
                if (_modelRevision != revision)
                    throw new InvalidOperationException("The UI tree changed during drawing capture; retry the paint.");
                // Shared layout already paints the background across the whole CSS box.
                drawing = drawing switch
                {
                    LinkLabelDrawing linkLabel => linkLabel with { BackgroundColor = null },
                    ToggleButtonDrawing toggle => toggle with { BackgroundColor = null },
                    CheckBoxDrawing checkBox => checkBox with { BackgroundColor = null },
                    RadioButtonDrawing radio => radio with { BackgroundColor = null },
                    TextBoxDrawing textBoxDrawing => textBoxDrawing with { BackgroundColor = null },
                    TextEditorDrawing editorDrawing => editorDrawing with { BackgroundColor = null },
                    ProgressBarDrawing progress => progress with { TrackColour = null },
                    ScrollBarDrawing scrollBar => scrollBar with { TrackColour = null },
                    _ => drawing
                };
                // The separate decoration entry handles general box validation.
                if (drawing is (TextEditorDrawing or TextBoxDrawing { DrawFrame: true }) && DrawingStyleCapture.CaptureBoxDecoration(element)?.Radius > 0)
                    throw new NotSupportedException("Rounded TextBox controls require appearance: none; TextEditor rounding is unsupported.");
                var item = new CapturedControl(drawing, box.BorderBox, contentBounds, null,
                    control.CaptureForceDrawWhenOffscreen, clip, control);
                capturedControls.Add(item); drawOrder.Add(item);
            }
            else if (!decorationOnly && layoutSnapshot.PreparedInline.TryGetValue(element, out var inline))
            {
                drawOrder.Add(new CapturedControl(CapturePreparedInline(inline),
                    box.BorderBox, contentBounds, decoration, false, clip));
            }
            else if (decoration is not null)
            {
                drawOrder.Add(new CapturedControl(null, box.BorderBox, contentBounds, decoration, false, clip));
            }
            if (visible && element is (Button or CustomControl or TextBox) &&
                GetEffective(element, StyleProperties.Outline) is { Width: > 0 } insetOutline &&
                GetEffective(element, StyleProperties.OutlineOffset) < 0)
            {
                double offset = GetEffective(element, StyleProperties.OutlineOffset);
                double radius = GetEffective(element, StyleProperties.BorderRadius);
                if (radius > 0) CaptureRoundedOutline(insetOutline, offset, radius, box.BorderBox, entry.AncestorClip);
                else CaptureOutline(insetOutline, offset, box.BorderBox, entry.AncestorClip,
                    GetListRowFocusFarEdge(element));
            }
        }

        RgbColor? GetListRowFocusFarEdge(UiElement element) =>
            element is Button { ListRowDecoration: not null } &&
            GetEffective(element, StyleProperties.Appearance) == ControlAppearance.None &&
            GetEffective(element, StyleProperties.Outline) is { Width: > 0 } &&
            GetEffective(element, StyleProperties.OutlineOffset) < 0 &&
            element.TryGetEffective(StyleProperties.FileChooserRowFarEdgeColor, out EffectiveStyle<RgbColor?> farEdge) &&
            farEdge.Value is { } colour &&
            (!DrawingStyleCapture.IsAuthored(element, StyleProperties.Outline) || DrawingStyleCapture.IsAuthored(element, StyleProperties.FileChooserRowFarEdgeColor))
                ? colour : null;

        void CaptureRoundedOutline(OutlineStyle outline, double offset, double radius,
            LogicalBounds bounds, LogicalBounds clip)
        {
            if (clip.Width <= 0 || clip.Height <= 0 || bounds.Width <= 0 || bounds.Height <= 0) return;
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
                outline.Width, outerContains, outline.Colour);
            drawOrder.Add(new CapturedControl(drawing, envelope,
                new LogicalBounds(0, 0, envelope.Width, envelope.Height), null, false, clip));
        }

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

        void CaptureOutline(OutlineStyle outline, double offset, LogicalBounds bounds, LogicalBounds clip,
            RgbColor? bottomColour = null)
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

            var drawing = new RectangleDrawing(outline.Colour);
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
            RgbColor[] palette = inline.Owners.Select(owner => owner.TryGetEffective(StyleProperties.Color, out EffectiveStyle<RgbColor> effective)
                ? effective.Value : StyleProperties.Color.InitialValue).ToArray();
            RgbaColor?[] backgrounds = inline.Owners.Select(owner => owner.TryGetEffective(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> effective)
                ? effective.Value : StyleProperties.BackgroundColor.InitialValue).ToArray();
            bool[] visibleOwners = inline.Owners.Select(IsVisible).ToArray();
            return new PreparedInlineDrawing(inline.Text, Array.AsReadOnly(palette), Array.AsReadOnly(backgrounds),
                Array.AsReadOnly(visibleOwners));
        }

        void CaptureInline(PreparedInlineParagraph inline, LogicalBounds bounds, LogicalBounds clip)
        {
            drawOrder.Add(new CapturedControl(CapturePreparedInline(inline),
                bounds, new LogicalBounds(0, 0, bounds.Width, bounds.Height), null, false, clip));
        }

        void CaptureMarker(PreparedListMarker marker, LogicalBounds clip)
        {
            if (!IsVisible(marker.Owner)) return;
            RgbColor colour = GetEffective(marker.Owner, StyleProperties.Color);
            var bounds = marker.Bounds;
            drawOrder.Add(new CapturedControl(new PreparedLabelDrawing(marker.Text, colour), bounds,
                new LogicalBounds(0, 0, bounds.Width, bounds.Height), null, false, clip));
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
        _presentationTransitions.Advance(timestamp);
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
            _completedBlockLayout is not { } layout || !layout.TryGetDisplayBounds(element, out LayoutBox box))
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
            !IsVisible(element) || _completedBlockLayout is not { } layout ||
            !layout.TryGetDisplayBounds(element, out LayoutBox box) || !layout.TryGetClip(element, out clip))
        { bounds = clip = default; return false; }
        bounds = box.BorderBox;
        clip = clip.Intersect(_viewport);
        return bounds.Intersects(clip);
    }

    internal bool TryGetPreviewBounds(UiElement element, out LogicalBounds bounds, out LogicalBounds clip)
    {
        VerifyOwnerThread();
        ThrowIfDisposed();
        EnsureCurrent();
        if (element.IsDisposed || element.OwnerThreadId != _ownerThreadId || !IsInRoot(element) || !IsVisible(element) ||
            _completedBlockLayout is not { } layout || !layout.TryGetDisplayBounds(element, out LayoutBox box) ||
            !layout.TryGetClip(element, out clip))
        {
            bounds = clip = default;
            return false;
        }
        bounds = box.BorderBox;
        return bounds.Intersects(clip);
    }

    private static T GetEffective<T>(UiElement element, StyleProperty<T> property) =>
        element.TryGetEffective(property, out EffectiveStyle<T> effective) ? effective.Value : property.InitialValue;

    internal static bool IsVisible(UiElement element) =>
        GetEffective(element, StyleProperties.Visibility) == VisibilityMode.Visible;

    private static bool HasScrollBarPaintRange(ScrollBar bar, BlockLayoutResult layout)
    {
        if (!layout.TryGetScrollState(bar.Viewport, out var state)) return false;
        return bar.Orientation == ScrollBarOrientation.Vertical
            ? state.ModeY == OverflowMode.Auto && ScrollBar.HasPositiveScrollRange(state.ExtentY, state.Height)
            : state.ModeX == OverflowMode.Auto && ScrollBar.HasPositiveScrollRange(state.ExtentX, state.Width);
    }

    private HashSet<Control> CaptureVisibleControls() =>
        new(_controls.Where(IsVisible), ReferenceEqualityComparer.Instance);

    private void RefreshVisibilityCandidate()
    {
        _visibilityCandidateRefreshCount++;
        _candidateVisibleControls = CaptureVisibleControls();
    }

    private bool IsVisibleForInput(Control control) =>
        (_candidateVisibleControls ?? _committedVisibleControls).Contains(control);

    private bool ResolveStyles()
        => ResolveStyles("style.resolve");

    private bool ResolveStyles(string traceLabel)
    {
        using var trace = UiBenchmarkTrace.Begin(_traceIdentity, traceLabel);
        if (_hasHostViewport) return _styleResolver.Update(_root, _viewport.Width, _viewport.Height);
        bool hasConditionalRules = _root.StyleSheets.Concat(_root.ThemeStyleSheets)
            .SelectMany(sheet => sheet.Rules).Any(rule => rule.MinWidth.HasValue || rule.ViewportRanges is not null);
        return hasConditionalRules ? false : _styleResolver.Update(_root);
    }

    private bool ResolveGridRowsStyles(DataGrid grid, IReadOnlyList<DataGrid.RowStyleReuseCandidate> candidates)
    {
        using var trace = UiBenchmarkTrace.Begin(_traceIdentity, "layout.style.initial");
        return _styleResolver.UpdateGridRowsRegion(_root, _viewport.Width, _viewport.Height,
            grid.RowsContainerForStyleResolution, candidates);
    }

    private bool TryGetGridRowsStyleCandidate(ScrollViewport viewport, out DataGrid? grid, bool requirePendingLayout = true)
    {
        grid = null;
        var grids = _elements.OfType<DataGrid>().GetEnumerator();
        if (!grids.MoveNext()) return false;
        DataGrid candidate = grids.Current;
        if (grids.MoveNext() || _disposed || _focusedControl is not null || _inputOwner != InputOwner.None ||
            _dragDrop?.HasInputOperation == true || _stateChanged ||
            requirePendingLayout && !(_blockInvalidation == UiChangeKind.None ||
                _blockInvalidation == UiChangeKind.Layout && ReferenceEquals(_pendingGridRowsStyleUpdate, candidate)) ||
            candidate.IsDisposed || candidate.HasDetachingSubtree() || !IsInRoot(candidate) || candidate.HasPendingEdit ||
            !ReferenceEquals(candidate.RowsViewportForStyleResolution, viewport) ||
            !ReferenceEquals(candidate.RowsContainerForStyleResolution.Parent, viewport) ||
            candidate.RowsContainerForStyleResolution.IsDisposed || candidate.RowsContainerForStyleResolution.HasDetachingSubtree() ||
            !IsInRoot(candidate.RowsContainerForStyleResolution))
            return false;
        grid = candidate;
        return true;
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

    internal void InvalidateScaleDependentTextGeometry()
    {
        VerifyOwnerThread();
        ThrowIfDisposed();
        _plainTextCache?.Clear();
        foreach (TextEditor editor in _controls.OfType<TextEditor>()) editor.InvalidateTextGeometryForScaleChange();
        foreach (TextBox textBox in _controls.OfType<TextBox>()) textBox.InvalidateTextGeometryForScaleChange();
        _blockInvalidation |= UiChangeKind.Layout;
        _modelDirty = true;
    }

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
                _placements.RemoveAll(placement => !current.Contains(placement.Control));
                var placed = new HashSet<Control>(_placements.Select(x => x.Control), ReferenceEqualityComparer.Instance);
                if (_controls.Any(control => !placed.Contains(control)))
                    throw new InvalidOperationException("A Control was added to the UI root without a placement. Supply a layout callback.");
            }
            RefreshVisibilityCandidate();

            if (RecomputeHover())
            {
                _stateChanged = false;
                bool hoverLayoutChanged = ResolveStyles();
                if (hoverLayoutChanged && layout is not null)
                {
                    if (!ApplyLayout(viewport, layout, ref membership)) { _modelDirty = true; _blockInvalidation |= UiChangeKind.Unknown; return; }
                    RecomputeHover();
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
            _presentationTransitions.Commit(transitionBeforeValues, radiusTimestamp);
            _committedVisibleControls = _candidateVisibleControls ?? CaptureVisibleControls();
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
        for (var i = 0; i < _placements.Count; i++)
        {
            if (!ReferenceEquals(_placements[i].Control, control)) continue;
            if (_placements[i].Bounds == bounds) return;
            _placements[i] = new ControlPlacement(control, bounds);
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
        long toggleCaptureIdBeforeEnsure = _activeToggleCaptureId;
        bool dragInteractionBeforeEnsure = _dragDrop?.HasInteraction == true;
        VerifyOwnerThread(); ThrowIfDisposed();
        long pressSequence = _gridPrimaryPressGeneration = unchecked(_gridPrimaryPressGeneration + 1);
        GridClickCandidate? previousGridClickAtPress = _gridClickCandidate;
        _gridClickCandidate = null;
        long gridClickInputAtPress = _inputRevision;
        long gridClickFocusAtPress = _keyboardFocusRevision;
        long gridClickInteractionAtPress = _interactionGeneration;
        if (previousGridClickAtPress is { } previousGridClick &&
            (previousGridClick.InputRevision != _inputRevision || previousGridClick.FocusRevision != _keyboardFocusRevision ||
             previousGridClick.InteractionGeneration != _interactionGeneration)) previousGridClickAtPress = null;
        TextWordClickCandidate? previousClickAtPress = _textWordClickCandidate;
        _textWordClickCandidate = null;
        _textWordClickPress = null;
        if (IsTabPageMutationInProgress()) return true;
        (_focusedControl as DropDownList)?.ResetTypeAhead();
        EnsureCurrent();
        TextWordClickCandidate? wordClickCandidate = null;
        if (!shift && !control && !alt && !super && clickInfo is { } incomingClick &&
            previousClickAtPress is { } previousClick && IsCurrentTextWordClickCandidate(previousClick, incomingClick, x, y))
            wordClickCandidate = previousClick;
        if (dragInteractionBeforeEnsure && _dragDrop?.HasInteraction != true) return false;
        if (_activeToggleCaptureId != toggleCaptureIdBeforeEnsure) return false;
        if (_tabReorderPress is not null) CancelInput();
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
            if (_disposed || _inputOwner != InputOwner.None || _activeControl is not null || _activeToggleCaptureId != 0 ||
                _inputRevision != unchecked(inputBeforeCancel + 1) ||
                _interactionGeneration != unchecked(interactionBeforeCancel + 1)) return _dragDrop?.HasInteraction == true;
        }
        if (_dragDrop?.PointerPressed(x, y) == true) return _dragDrop.HasInteraction;
        long toggleCaptureIdBeforeHover = _activeToggleCaptureId;
        SetPointer(x, y);
        Control? hitBeforeHover = HitTest(x, y, pointerAction: true);
        PickerPointerTargetObserved?.Invoke(hitBeforeHover, !shift && !control && !alt && !super);
        DomainUpDown? domainOwnerBeforeHover = hitBeforeHover is Button domainSpinnerBeforeHover &&
            domainSpinnerBeforeHover.Parent is DomainUpDown domainOwnerAtHit && domainOwnerAtHit.IsSpinner(domainSpinnerBeforeHover)
                ? domainOwnerAtHit : null;
        long domainRevisionBeforeHover = domainOwnerBeforeHover?.Revision ?? 0;
        TabHeaderGesture? tabHeaderGestureAtAdmission = hitBeforeHover is Button headerAtAdmission
            ? CaptureTabHeaderGesture(headerAtAdmission) : null;
        bool tabHeaderStripHit = hitBeforeHover is Button candidateStripButton &&
            TryGetTabHeaderStripOwner(candidateStripButton, out _);
        TabHeaderStripAdmission? tabHeaderStripAdmission = null;
        if (tabHeaderStripHit && hitBeforeHover is Button stripCandidate && TryGetTabHeaderStripOwner(stripCandidate, out TabView stripCandidateOwner) &&
            !stripCandidateOwner.IsDisposed && stripCandidateOwner.HeaderViewport is { } stripViewport &&
            stripCandidateOwner.TryGetHeaderViewport(stripViewport, out _))
        {
            Control? stripPriorFocus = _focusedControl;
            tabHeaderStripAdmission = new(stripCandidateOwner, stripCandidate, stripViewport,
                CaptureTypeAheadAncestry(stripCandidate), stripCandidateOwner.AttachmentVersion, stripCandidate.AttachmentVersion,
                stripViewport.AttachmentVersion, stripCandidateOwner.SelectedIndex, stripCandidateOwner.SelectionRevision,
                stripPriorFocus, stripPriorFocus?.AttachmentVersion ?? 0, _keyboardFocusRevision, _keyboardFocused,
                _inputRevision, _interactionGeneration);
        }
        ListViewResizeAdmission? resizeAdmissionBeforeHover = null;
        if (hitBeforeHover is ListViewRow resizeHeaderBeforeHover && ReferenceEquals(resizeHeaderBeforeHover, resizeHeaderBeforeHover.Owner.Header) &&
            TryCaptureListViewResizeGeometry(resizeHeaderBeforeHover, out ListViewResizeGeometry resizeGeometryBeforeHover))
        {
            ListView resizeViewBeforeHover = resizeHeaderBeforeHover.Owner;
            resizeAdmissionBeforeHover = new(resizeViewBeforeHover, resizeHeaderBeforeHover, resizeViewBeforeHover.ColumnWidths,
                CaptureTypeAheadAncestry(resizeHeaderBeforeHover), resizeGeometryBeforeHover, resizeViewBeforeHover.Revision, resizeViewBeforeHover.AttachmentVersion,
                resizeViewBeforeHover.LifecycleGeneration, resizeViewBeforeHover.EligibilityGeneration,
                resizeHeaderBeforeHover.AttachmentVersion, resizeHeaderBeforeHover.EligibilityGeneration, _inputRevision,
                _interactionGeneration, _keyboardFocusRevision, _keyboardFocused, _focusedControl, _focusedControl?.AttachmentVersion ?? 0);
        }
        ListViewCheckAdmission? listViewCheckAdmissionBeforeHover = hitBeforeHover is ListViewRow checkRowBeforeHover &&
            checkRowBeforeHover.Item is { } checkItemBeforeHover && checkRowBeforeHover.Owner.CheckBoxes &&
            TryCaptureListViewCheckAdmission(checkRowBeforeHover, checkItemBeforeHover, x, y, pointer: true, out ListViewCheckAdmission pointerCheckAdmission)
                ? pointerCheckAdmission : null;
        ListViewRowGestureAdmission? listViewGestureBeforeHover = hitBeforeHover is ListViewRow gestureRow && gestureRow.Item is { } gestureItem
            ? CaptureListViewRowGesture(gestureRow, gestureItem) : null;
        CalendarButtonSnapshot? calendarHitSnapshot = hitBeforeHover is Button calendarHit
            ? CaptureCalendarButtonSnapshot(calendarHit, requireKeyboardFocus: false) : null;
        DatePicker? datePickerHit = hitBeforeHover is Button dateButton && dateButton.Parent is DatePicker dateOwner &&
            ReferenceEquals(dateOwner.Part, dateButton) && dateOwner.PartsAlive ? dateOwner : null;
        long datePickerAttachmentBeforeHover = datePickerHit?.AttachmentVersion ?? 0;
        long datePickerDisableRevisionBeforeHover = datePickerHit?.DisableRevision ?? 0;
        long datePickerValueBeforeHover = datePickerHit?.ValueRevision ?? 0;
        long hitAttachmentVersionBeforeHover = hitBeforeHover?.AttachmentVersion ?? 0;
        long sliderInputRevisionBeforeHover = hitBeforeHover is Slider sliderBeforeHover ? sliderBeforeHover.InputRevision : 0;
        long textBoxInputRevisionBeforeHover = hitBeforeHover is TextBox textBoxBeforeHover ? textBoxBeforeHover.InputRevision : 0;
        Label? pressLabel = hitBeforeHover as Label;
        long labelAssociationGenerationBeforeHover = pressLabel?.AssociationGeneration ?? 0;
        Control? labelTargetBeforeHover = null;
        long labelVersionBeforeHover = 0, labelTargetVersionBeforeHover = 0;
        bool labelTargetResolvedBeforeHover = pressLabel is not null && TryGetLabelTarget(pressLabel,
            out labelTargetBeforeHover, out labelVersionBeforeHover, out labelTargetVersionBeforeHover, out _);
        DisableRevisionStamp? pressDisableStamp = hitBeforeHover is null ? null : CaptureDisableRevisionStamp(hitBeforeHover, labelTargetBeforeHover);
        ToolBarStamp? toolbarPressStamp = hitBeforeHover is Button hitButton ? CaptureToolBarStamp(hitButton) : null;
        long inputRevisionBeforeHover = _inputRevision;
        long interactionBeforeHover = _interactionGeneration;
        long focusRevisionBeforeHover = _keyboardFocusRevision;
        bool PointerPressHoverCurrent() => !_disposed && _inputOwner == InputOwner.None && _activeControl is null &&
            _activeToggleCaptureId == toggleCaptureIdBeforeHover && _inputRevision == inputRevisionBeforeHover &&
            _interactionGeneration == interactionBeforeHover && _keyboardFocusRevision == focusRevisionBeforeHover &&
            (domainOwnerBeforeHover is null || domainOwnerBeforeHover.Revision == domainRevisionBeforeHover) &&
            (hitBeforeHover is not Slider pressSliderBeforeHover || pressSliderBeforeHover.InputRevision == sliderInputRevisionBeforeHover) &&
            (hitBeforeHover is not TextBox pressTextBoxBeforeHover || pressTextBoxBeforeHover.InputRevision == textBoxInputRevisionBeforeHover);
        if (!SetHoverAtForToggle(x, y, PointerPressHoverCurrent)) return true;
        if (_activeToggleCaptureId != toggleCaptureIdBeforeHover) return true;
        if (pressDisableStamp is { IsCurrent: false }) return true;
        if (datePickerHit is not null && (datePickerHit.IsDisposed || !datePickerHit.PartsAlive ||
            datePickerHit.AttachmentVersion != datePickerAttachmentBeforeHover || datePickerHit.DisableRevision != datePickerDisableRevisionBeforeHover ||
            datePickerHit.ValueRevision != datePickerValueBeforeHover)) return true;
        if (calendarHitSnapshot is { } intendedCalendarHit && !IsCurrentCalendarButtonMapping(intendedCalendarHit)) return true;
        Control? hit = HitTest(x, y, pointerAction: true);
        if (!ReferenceEquals(hit, hitBeforeHover) || (hit?.AttachmentVersion ?? 0) != hitAttachmentVersionBeforeHover) return true;
        if (listViewCheckAdmissionBeforeHover is { } checkAdmissionAfterHover &&
            !IsCurrentListViewCheckModelAdmission(checkAdmissionAfterHover, requireInputState: true))
            listViewCheckAdmissionBeforeHover = null;
        if (tabHeaderStripHit && tabHeaderStripAdmission is null) return true;
        if (tabHeaderStripAdmission is { } stripAdmission && !IsCurrentTabHeaderStripAdmission(stripAdmission, hit)) return true;
        if (tabHeaderStripAdmission is { } originalStripAdmissionAfterHover)
        {
            EnsureCurrent();
            if (_disposed || !PointerPressHoverCurrent() ||
                !ReferenceEquals(HitTest(x, y, pointerAction: true), originalStripAdmissionAfterHover.Button) ||
                !IsCurrentTabHeaderStripAdmission(originalStripAdmissionAfterHover, originalStripAdmissionAfterHover.Button)) return true;
        }
        if (pressLabel is not null)
        {
            bool labelTargetResolvedAfterHover = TryGetLabelTarget(pressLabel, out Control? labelTargetAfterHover,
                out long labelVersionAfterHover, out long labelTargetVersionAfterHover, out _);
            if (pressLabel.AssociationGeneration != labelAssociationGenerationBeforeHover ||
                labelTargetResolvedAfterHover != labelTargetResolvedBeforeHover ||
                labelTargetResolvedBeforeHover && (!ReferenceEquals(labelTargetAfterHover, labelTargetBeforeHover) ||
                    labelVersionAfterHover != labelVersionBeforeHover || labelTargetVersionAfterHover != labelTargetVersionBeforeHover)) return true;
        }
        if (toolbarPressStamp is { } originalToolBarPress &&
            (!IsToolBarStampSourceCurrent(originalToolBarPress) || !ReferenceEquals(hit, originalToolBarPress.Button))) return true;
        if (((hitBeforeHover is LinkLabel or CustomControl) || (hit is LinkLabel or CustomControl)) &&
            (_inputRevision != inputRevisionBeforeHover || _interactionGeneration != interactionBeforeHover)) return true;
        _activeDisableRevisionStamp = pressDisableStamp;
        if (_pendingHostedPointerCancellation is null && hit is IControlPointerGestureTarget hostedPointer && hostedPointer.HasPointerPressedHandler &&
            IsEnabled(hit) && IsVisibleForInput(hit) && IsPlacementHit(hit, x, y) &&
            GetContentBounds(hit).Contains(x, y) && ReferenceEquals(HitTest(x, y, pointerAction: true), hit))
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
                !IsPlacementHit(originalHit, x, y) || !GetContentBounds(originalHit).Contains(x, y)) return true;
            _hostedPointerTarget = hostedPointer;
            _hostedPointerControl = hit;
            _hostedPointerAttachment = hit.AttachmentVersion;
            _activeControl = hit;
            _activeAttachmentVersion = hit.AttachmentVersion;
            SetInputOwner(InputOwner.Mouse);
            long gesture = _hostedPointerGeneration = unchecked(_hostedPointerGeneration + 1);
            LogicalBounds contentBounds = GetContentBounds(hit);
            try
            {
                _hostedPointerCallbackDepth++;
                try { hostedPointer.RaisePointerPressed(x - contentBounds.X, y - contentBounds.Y); }
                finally { _hostedPointerCallbackDepth--; }
                EnsureCurrentForHostedPointer();
                if (IsHostedPointerGesture(hostedPointer, gesture) && !IsCurrentHostedPointerTarget())
                    CancelInput(reconciliation: true);
            }
            catch (Exception error) { ThrowAfterHostedPointerCancellation(hostedPointer, gesture, error); }
            finally { DrainHostedPointerCancellation(); }
            return IsHostedPointerGesture(hostedPointer, gesture);
        }
        if (hit is ScrollBar scrollBar) return PointerPressedScrollBar(scrollBar, x, y);
        if (hit is TextEditor editorScrollTarget && (editorScrollTarget.ShowVerticalScrollBar || editorScrollTarget.ShowHorizontalScrollBar) &&
            PointerPressedEditorScrollBar(editorScrollTarget, x, y, pressDisableStamp)) return true;
        if (resizeAdmissionBeforeHover is { } resizeAdmission)
        {
            if (!IsCurrentListViewResizeAdmission(resizeAdmission)) return true;
            EnsureCurrent();
            bool resizeBoundary = TryGetListViewResizeBoundary(resizeAdmission.Header, x, y, resizeAdmission.Widths, resizeAdmission.Geometry, out int resizeColumn);
            if (_disposed || _inputOwner != InputOwner.None || _activeControl is not null || _activeListViewResizeCapture is not null ||
                _activeListViewHeaderClickCapture is not null || !ReferenceEquals(HitTest(x, y), resizeAdmission.Header) ||
                !IsCurrentListViewResizeAdmission(resizeAdmission) ||
                !TryCaptureListViewResizeGeometry(resizeAdmission.Header, out ListViewResizeGeometry currentGeometry) || currentGeometry != resizeAdmission.Geometry) return true;
            if (resizeBoundary)
            {
                ListViewColumnResizeOperation? operation = resizeAdmission.View.BeginColumnResize(resizeAdmission.Widths);
                if (operation is null) return true;
                SetInputOwner(InputOwner.Mouse);
                _activeListViewResizeCapture = new(resizeAdmission.View, resizeAdmission.Header, resizeColumn, x, resizeAdmission.ViewRevision,
                    resizeAdmission.Widths, resizeAdmission.Widths.Widths[resizeColumn], resizeAdmission.Widths, operation,
                    resizeAdmission.Ancestry, resizeAdmission.ViewAttachment, resizeAdmission.ViewLifecycle,
                    resizeAdmission.ViewEligibility, resizeAdmission.HeaderAttachment, resizeAdmission.HeaderEligibility,
                    resizeAdmission.Geometry, resizeAdmission.FocusRevision, resizeAdmission.KeyboardFocused, resizeAdmission.FocusedControl,
                    resizeAdmission.FocusedAttachment, _interactionGeneration, _inputRevision);
                return true;
            }
            if (!TryGetListViewColumnAt(resizeAdmission.Header, x, y, resizeAdmission.Widths, resizeAdmission.Geometry, out int clickedColumn)) return true;
            SetInputOwner(InputOwner.Mouse);
            _activeListViewHeaderClickCapture = new(resizeAdmission, clickedColumn, resizeAdmission.ViewRevision,
                _inputRevision, _interactionGeneration, _keyboardFocusRevision, _hasHostViewport, _viewport);
            return true;
        }
        if (hit is Label label && labelTargetResolvedBeforeHover)
        {
            Control labelTarget = labelTargetBeforeHover!;
            long labelVersion = labelVersionBeforeHover, targetVersion = labelTargetVersionBeforeHover;
            long generation = labelAssociationGenerationBeforeHover;
            RadioButton? labelRadio = labelTarget as RadioButton;
            long labelRadioRevision = 0;
            if (labelRadio is not null && !TryGetRadioGroupRevision(labelRadio, targetVersion, out labelRadioRevision)) return true;
            long labelFocusRevision = _keyboardFocusRevision;
            long labelInputRevision = _inputRevision;
            long labelInteractionBefore = _interactionGeneration;
            _activeLabel = label;
            _activeLabelTarget = labelTarget;
            _activeLabelAttachmentVersion = labelVersion;
            _activeLabelTargetAttachmentVersion = targetVersion;
            _activeLabelAssociationGeneration = generation;
            _activeLabelTargetGroupRevision = labelRadioRevision;
            _activeLabelFocusRevision = labelFocusRevision;
            _activeLabelInteractionGeneration = unchecked(labelInteractionBefore + 1);
            _activeLabelInputRevision = labelInputRevision;
            _activeControl = label;
            _activeAttachmentVersion = labelVersion;
            SetInputOwner(InputOwner.Mouse);
            SetElementState(label, active: true);
            if (labelRadio is not null && !IsCurrentRadioLabelCapture(label, labelRadio, labelVersion, targetVersion, generation,
                labelRadioRevision, labelFocusRevision, unchecked(labelInteractionBefore + 1), labelInputRevision))
            {
                if (ReferenceEquals(_activeLabel, label) && ReferenceEquals(_activeLabelTarget, labelRadio) && _inputOwner == InputOwner.Mouse &&
                    _interactionGeneration == unchecked(labelInteractionBefore + 1) &&
                    _activeLabelInteractionGeneration == unchecked(labelInteractionBefore + 1))
                    CancelInput(reconciliation: true);
            }
            else if (labelRadio is null)
            {
                _activeLabelFocusRevision = _keyboardFocusRevision;
                _activeLabelInteractionGeneration = _interactionGeneration;
                _activeLabelInputRevision = _inputRevision;
            }
            return true;
        }
        if (tabHeaderStripHit && tabHeaderStripAdmission is { } originalStripAdmission)
        {
            if (!TryGetHeaderStripScrollWidth(originalStripAdmission.Owner, originalStripAdmission.Button,
                out bool stripForward, out double stripWidth)) return true;
            return BeginTabHeaderStripCapture(originalStripAdmission, stripForward, stripWidth, pressDisableStamp);
        }
        DataGrid? hitGrid = hit is Control hitCell ? FindDataGrid(hitCell) : null;
        if (hitGrid is not null && hit is Control gridEditor && hitGrid.OwnsEditor(gridEditor, out int gridRow, out int gridColumn))
        {
            if (!IsEnabled(hitGrid) || pressDisableStamp is { IsCurrent: false }) return true;
            if (!(hitGrid.HasPendingEdit && hitGrid.IsSelectedEditor(gridEditor)))
            {
                if (!IsEnabled(gridEditor) || !IsPlacementHit(gridEditor, x, y)) return true;
                long rowGeneration = hitGrid.RowGeneration;
                long rowIdentity = hitGrid.GetCellRowIdentity(gridRow);
                long lockGeneration = hitGrid.GetCellLockGeneration(gridRow, gridColumn);
                long attachment = gridEditor.AttachmentVersion;
                DisableRevisionStamp ownerDisableStamp = CaptureDataGridDisableRevisionStamp(hitGrid);
                GridClickCandidate? priorGridClick = !hitGrid.HasPendingEdit && previousGridClickAtPress is { } candidate &&
                    candidate.InputRevision == gridClickInputAtPress && candidate.FocusRevision == gridClickFocusAtPress &&
                    candidate.InteractionGeneration == gridClickInteractionAtPress &&
                    _inputRevision == unchecked(gridClickInputAtPress + 1) && _keyboardFocusRevision == gridClickFocusAtPress &&
                    _interactionGeneration == gridClickInteractionAtPress &&
                    IsCurrentGridClickCandidate(candidate, hitGrid, gridEditor, gridRow, gridColumn, rowIdentity, rowGeneration,
                        lockGeneration, attachment, x, y)
                    ? candidate : null;
                _activeDisableRevisionStamp = pressDisableStamp;
                _activeControl = gridEditor;
                _activeAttachmentVersion = attachment;
                SetInputOwner(InputOwner.Mouse);
                _activeGridPointerPress = new(hitGrid, gridEditor, gridRow, gridColumn, rowIdentity, rowGeneration,
                    lockGeneration, attachment, pressDisableStamp, ownerDisableStamp, _keyboardFocusRevision,
                    _inputRevision, _interactionGeneration, pressSequence,
                    _keyboardFocused && ReferenceEquals(FindDataGrid(_focusedControl), hitGrid) &&
                    hitGrid.IsSelectedEditor(_focusedControl!), x, y, priorGridClick);
                return true;
            }
        }
        // Every primary press already retired the prior candidate.
        Control? focus = null;
        if ((hit is Button or ToggleButton or LinkLabel or CustomControl or CheckBox or RadioButton or TextBox or TextEditor or Slider or ScrollBar or DropDownList or SplitterControl or ListViewRow ||
            hit is Control gridCell && FindDataGrid(gridCell) is { } focusGrid && focusGrid.IsGridCellControl(gridCell)) && hit is not null && IsEnabled(hit))
            focus = hit.Parent is NumericUpDown owner && hit is Button spinner && owner.IsSpinner(spinner) ? owner.Editor :
                hit.Parent is DomainUpDown domainOwner && hit is Button domainSpinner && domainOwner.IsSpinner(domainSpinner) ? domainOwner.Editor :
                hit.Parent is ComboBox combo && hit is Button arrow && ReferenceEquals(arrow, combo.Arrow) ? combo.Editor : hit;
        if (hit is SplitterControl clickedSplitter && IsEnabled(clickedSplitter))
            return TryBeginSplitCapture(clickedSplitter, x, y);
        bool registeredMenuHeaderHit = hit is Button candidateHeader && IsMenuBarHeaderControl(candidateHeader);
        long menuOperationSerial = registeredMenuHeaderHit ? ReserveMenuOperation() : 0;
        long menuRegistrationId = registeredMenuHeaderHit ? _menuBarRegistrationId : 0;
        MenuInputState menuHeaderPointerOrigin = registeredMenuHeaderHit ? CaptureMenuInputState() : default;
        long hitAttachmentVersion = hitAttachmentVersionBeforeHover;
        Control? priorFocus = _focusedControl;
        long focusRevisionBefore = _keyboardFocusRevision, interactionBefore = _interactionGeneration;
        Control? expectedFocus = focus;
        if (focus is Button disclosureButton && TreeView.TryGetOwnedButton(disclosureButton, out TreeView disclosureTree, out _, out bool disclosure) &&
            disclosure && disclosureTree.TryGetNode(disclosureButton, out TreeNode? disclosureNode, out _) && disclosureNode is not null)
            expectedFocus = disclosureTree.Caption(disclosureNode);
        ListViewEligibilitySnapshot? listViewFocusEligibility = expectedFocus is ListViewRow focusRow &&
            ListView.TryGetOwnedRow(focusRow, out ListView focusView, out _, out bool focusHeader) && !focusHeader
                ? new ListViewEligibilitySnapshot(focusView, focusRow, focusView.AttachmentVersion, focusView.LifecycleGeneration,
                    focusView.EligibilityGeneration, focusRow.AttachmentVersion, focusRow.EligibilityGeneration)
                : null;
        bool focusRequestCompleted = SetFocusedControl(focus, NumericFocusDisposition.Commit, menuOperationSerial, menuRegistrationId, toolbarPressStamp);
        if (toolbarPressStamp is not null && !focusRequestCompleted) return true;
        if ((focus is LinkLabel or CustomControl) && !focusRequestCompleted) return true;
        if ((hit is RadioButton || registeredMenuHeaderHit) && !focusRequestCompleted) return true;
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
            (domainOwnerBeforeHover is not null && domainOwnerBeforeHover.Revision != domainRevisionBeforeHover) ||
            hit is Slider focusedSlider && focusedSlider.InputRevision != sliderInputRevisionBeforeHover ||
            listViewFocusEligibility is { } focusEligibility && !IsListViewEligibilityCurrent(focusEligibility)) return true;
        if (pressDisableStamp is { IsCurrent: false }) return true;
        if (calendarHitSnapshot is { } intendedCalendarHitAfterFocus &&
            (!ReferenceEquals(hit, intendedCalendarHitAfterFocus.Part) || !IsCurrentCalendarButtonMapping(intendedCalendarHitAfterFocus))) return true;
        if (datePickerHit is not null && (!datePickerHit.PartsAlive || datePickerHit.AttachmentVersion != datePickerAttachmentBeforeHover ||
            datePickerHit.DisableRevision != datePickerDisableRevisionBeforeHover || datePickerHit.ValueRevision != datePickerValueBeforeHover ||
            !ReferenceEquals(_focusedControl, datePickerHit.Part))) return true;
        _activeDisableRevisionStamp = pressDisableStamp;
        long pressInputRevision = _inputRevision;
        bool PressSourceCurrent(long? expectedTextBoxRevision = null) => !_disposed && pressDisableStamp?.IsCurrent == true &&
            Nullable.Equals(_activeDisableRevisionStamp, pressDisableStamp) && _inputOwner == InputOwner.None &&
            _activeControl is null && _interactionGeneration == interactionBefore && _inputRevision == pressInputRevision &&
            _keyboardFocusRevision == expectedFocusRevision &&
            (hit is not TextBox pressTextBox || pressTextBox.InputRevision == (expectedTextBoxRevision ?? textBoxInputRevisionBeforeHover));
        if (hit is Control linkHit && linkHit is IActivationControl linkAction && IsEnabled(linkHit) && IsCurrentKeyboardTarget(linkHit))
        {
            _activeControl = linkHit;
            _activeAttachmentVersion = linkHit.AttachmentVersion;
            _activeActivatableControl = linkHit;
            SetInputOwner(InputOwner.Mouse);
            _activeLinkInputRevision = _inputRevision;
            _activeLinkFocusRevision = _keyboardFocusRevision;
            _activeLinkInteractionGeneration = _interactionGeneration;
            _activeLinkEligibilityRevision = linkAction.InputEligibilityRevision;
            LinkCaptureSnapshot linkPress = new(linkHit, linkAction, InputOwner.Mouse, _activeAttachmentVersion, _activeLinkInputRevision,
                _activeLinkFocusRevision, _activeLinkInteractionGeneration, _activeLinkEligibilityRevision);
            bool LinkPressCurrent() => IsCurrentLinkCapture(linkPress);
            if (!SetActivePathForLink(linkHit, LinkPressCurrent)) { CancelLinkCaptureIfOwned(linkPress); return true; }
            if (LinkPressCurrent()) linkAction.SetPressed(true);
            if (!LinkPressCurrent()) CancelLinkCaptureIfOwned(linkPress);
            return true;
        }
        if (hit is DropDownList dropDownTarget && IsCurrentKeyboardTarget(dropDownTarget))
        {
            _activeControl = dropDownTarget;
            _activeDropDownList = dropDownTarget;
            _activeAttachmentVersion = dropDownTarget.AttachmentVersion;
            SetInputOwner(InputOwner.Mouse);
            SetActivePath(dropDownTarget);
            dropDownTarget.SetPressed(true);
            return true;
        }
        if (hit is TextBox textTarget && IsEnabled(textTarget))
        {
            LogicalBounds textBounds = GetContentBounds(textTarget);
            RefreshTextBoxGeometry(textTarget, textBounds);
            if (!PressSourceCurrent()) return true;
            TextWordClickPress? textClickPress = null;
            if (clickInfo is { } admittedClick && !shift && !control && !alt && !super)
            {
                if (_textWordClickCandidate is not null || _textWordClickPress is not null) return true;
                TryAdmitTextWordClick(textTarget, x, y, admittedClick, pressDisableStamp, wordClickCandidate, out textClickPress);
            }
            CaptureActiveNumeric(textTarget);
            textTarget.PointerDown(x, textBounds, extend: shift);
            if (textClickPress is not null) textClickPress = RefreshTextWordClickPress(textClickPress, unchecked(interactionBefore + 1));
            long textCaptureInputRevision = unchecked(textBoxInputRevisionBeforeHover + 1);
            if (!PressSourceCurrent(textCaptureInputRevision)) return true;
            _activeControl = textTarget;
            _activeAttachmentVersion = textTarget.AttachmentVersion;
            SetInputOwner(InputOwner.Mouse);
            SetActivePath(textTarget);
            bool TextCaptureCurrent() => !_disposed && pressDisableStamp?.IsCurrent == true &&
                Nullable.Equals(_activeDisableRevisionStamp, pressDisableStamp) && _inputOwner == InputOwner.Mouse &&
                ReferenceEquals(_activeControl, textTarget) && _activeAttachmentVersion == textTarget.AttachmentVersion &&
                _interactionGeneration == unchecked(interactionBefore + 1) && _inputRevision == pressInputRevision &&
                _keyboardFocusRevision == expectedFocusRevision && textTarget.InputRevision == textCaptureInputRevision &&
                (textClickPress is null || textClickPress.TextRevision == textTarget.TextRevision &&
                    ReferenceEquals(textClickPress.GeometryIdentity, textTarget.TextGeometryIdentity) &&
                    Equals(textClickPress.LayoutIdentity, textTarget.TextLayoutIdentity));
            if (!TextCaptureCurrent())
            {
                if (Nullable.Equals(_activeDisableRevisionStamp, pressDisableStamp) && ReferenceEquals(_activeControl, textTarget))
                    CancelInput(reconciliation: true);
                return true;
            }
            _textWordClickPress = textClickPress;
            _changed();
            return true;
        }
        if (hit is TextEditor editorTarget && IsEnabled(editorTarget))
        {
            LogicalBounds contentBounds = GetContentBounds(editorTarget);
            RefreshEditorGeometry(editorTarget, contentBounds);
            if (!PressSourceCurrent()) return true;
            TextWordClickPress? textClickPress = null;
            if (clickInfo is { } admittedClick && !shift && !control && !alt && !super)
            {
                if (_textWordClickCandidate is not null || _textWordClickPress is not null) return true;
                TryAdmitTextWordClick(editorTarget, x, y, admittedClick, pressDisableStamp, wordClickCandidate, out textClickPress);
            }
            editorTarget.PointerDown(x, y, contentBounds, extend: shift);
            if (textClickPress is not null) textClickPress = RefreshTextWordClickPress(textClickPress, unchecked(interactionBefore + 1));
            if (!PressSourceCurrent()) return true;
            _activeControl = editorTarget; _activeAttachmentVersion = editorTarget.AttachmentVersion;
            _editorSelectionGestureSequence = _editorSelectionGestureSequence == long.MaxValue
                ? 1 : _editorSelectionGestureSequence + 1;
            _activeEditorSelectionGestureGeneration = _editorSelectionGestureSequence;
            SetInputOwner(InputOwner.Mouse); SetActivePath(editorTarget);
            bool EditorCaptureCurrent() => !_disposed && pressDisableStamp?.IsCurrent == true &&
                Nullable.Equals(_activeDisableRevisionStamp, pressDisableStamp) && _inputOwner == InputOwner.Mouse &&
                ReferenceEquals(_activeControl, editorTarget) && _activeAttachmentVersion == editorTarget.AttachmentVersion &&
                _interactionGeneration == unchecked(interactionBefore + 1) && _inputRevision == pressInputRevision &&
                _keyboardFocusRevision == expectedFocusRevision &&
                (textClickPress is null || textClickPress.ControlInputRevision == editorTarget.InputRevision &&
                    textClickPress.TextRevision == editorTarget.TextRevision &&
                    ReferenceEquals(textClickPress.GeometryIdentity, editorTarget.TextGeometryIdentity) &&
                    Equals(textClickPress.LayoutIdentity, editorTarget.TextLayoutIdentity));
            if (!EditorCaptureCurrent())
            {
                if (Nullable.Equals(_activeDisableRevisionStamp, pressDisableStamp) && ReferenceEquals(_activeControl, editorTarget))
                    CancelInput(reconciliation: true);
                return true;
            }
            _textWordClickPress = textClickPress;
            _changed();
            return true;
        }
        if (hit is Slider sliderTarget && IsEnabled(sliderTarget))
        {
            _activeControl = sliderTarget;
            _activeSlider = sliderTarget;
            _activeAttachmentVersion = sliderTarget.AttachmentVersion;
            SetInputOwner(InputOwner.Mouse);
            SetActivePath(sliderTarget);
            bool SliderCaptureCurrent() => !_disposed && pressDisableStamp?.IsCurrent == true &&
                Nullable.Equals(_activeDisableRevisionStamp, pressDisableStamp) && _inputOwner == InputOwner.Mouse &&
                ReferenceEquals(_activeControl, sliderTarget) && ReferenceEquals(_activeSlider, sliderTarget) &&
                _activeAttachmentVersion == sliderTarget.AttachmentVersion && _interactionGeneration == unchecked(interactionBefore + 1) &&
                _inputRevision == pressInputRevision && _keyboardFocusRevision == expectedFocusRevision &&
                sliderTarget.InputRevision == sliderInputRevisionBeforeHover && IsCurrent(sliderTarget, sliderTarget.AttachmentVersion);
            if (!SliderCaptureCurrent())
            {
                if (Nullable.Equals(_activeDisableRevisionStamp, pressDisableStamp) && ReferenceEquals(_activeSlider, sliderTarget) &&
                    ReferenceEquals(_activeControl, sliderTarget) && _inputOwner == InputOwner.Mouse &&
                    _interactionGeneration == unchecked(interactionBefore + 1) && _inputRevision == pressInputRevision &&
                    _keyboardFocusRevision == expectedFocusRevision)
                    CancelInput(reconciliation: true);
                return true;
            }
            _activeSliderInputRevision = sliderInputRevisionBeforeHover;
            _activeSliderInputReceipt = pressInputRevision;
            _activeSliderFocusRevision = expectedFocusRevision;
            _activeSliderInteractionGeneration = unchecked(interactionBefore + 1);
            LogicalBounds bounds = GetContentBounds(sliderTarget);
            double travel = Math.Max(0, bounds.Width - Slider.ThumbSize);
            double normalized = sliderTarget.Maximum == sliderTarget.Minimum ? 0 :
                ((long)sliderTarget.Value - sliderTarget.Minimum) / (double)((long)sliderTarget.Maximum - sliderTarget.Minimum);
            double thumbLeft = bounds.X + travel * normalized;
            double thumbTop = bounds.Y + Math.Max(0, (bounds.Height - Slider.ThumbSize) / 2);
            double thumbHeight = Math.Min(Slider.ThumbSize, bounds.Height);
            if (x >= thumbLeft && x <= thumbLeft + Slider.ThumbSize && y >= thumbTop && y <= thumbTop + thumbHeight)
                _sliderGrabOffset = x - thumbLeft;
            else
            {
                _sliderGrabOffset = Slider.ThumbSize / 2;
                if (!SliderCaptureCurrent()) return true;
                if (!SetSliderValueForCapture(sliderTarget, sliderTarget.ValueFromPoint(x, bounds)))
                {
                    return true;
                }
            }
            if (_disposed) return true;
            if (!IsCurrent(sliderTarget)) { CancelInput(reconciliation: true); return true; }
            return true;
        }
        if (hit is CheckBox checkBoxTarget && IsCurrentKeyboardTarget(checkBoxTarget))
        {
            _activeControl = checkBoxTarget;
            _activeCheckBox = checkBoxTarget;
            _activeAttachmentVersion = checkBoxTarget.AttachmentVersion;
            SetInputOwner(InputOwner.Mouse);
            SetActivePath(checkBoxTarget);
            checkBoxTarget.SetPressed(true);
            return true;
        }
        if (hit is ToggleButton toggleTarget && IsCurrentKeyboardTarget(toggleTarget))
        {
            BeginToggleCapture(toggleTarget, InputOwner.Mouse, expectedFocusRevision);
            return true;
        }
        if (hit is RadioButton radioTarget && IsCurrentKeyboardTarget(radioTarget))
        {
            long radioAttachment = radioTarget.AttachmentVersion;
            if (!TryGetRadioGroupRevision(radioTarget, radioAttachment, out long radioGroupRevision)) return true;
            long radioFocusRevision = expectedFocusRevision;
            long radioInputRevision = _inputRevision;
            _activeControl = radioTarget;
            _activeRadioButton = radioTarget;
            _activeRadioGroupRevision = radioGroupRevision;
            _activeAttachmentVersion = radioAttachment;
            _activeRadioFocusRevision = radioFocusRevision;
            _activeRadioInputRevision = radioInputRevision;
            _activeRadioInteractionGeneration = unchecked(interactionBefore + 1);
            SetInputOwner(InputOwner.Mouse);
            if (!IsCurrentRadioPressCapture(radioTarget, InputOwner.Mouse, radioAttachment, radioGroupRevision,
                radioFocusRevision, radioInputRevision, unchecked(interactionBefore + 1)))
            {
                CancelRadioPressIfStillOwned(radioTarget, InputOwner.Mouse, unchecked(interactionBefore + 1));
                return true;
            }
            SetActivePath(radioTarget);
            if (!IsCurrentRadioPressCapture(radioTarget, InputOwner.Mouse, radioAttachment, radioGroupRevision,
                radioFocusRevision, radioInputRevision, unchecked(interactionBefore + 1)))
            {
                CancelRadioPressIfStillOwned(radioTarget, InputOwner.Mouse, unchecked(interactionBefore + 1));
                return true;
            }
            radioTarget.SetPressed(true);
            if (!IsCurrentRadioPressCapture(radioTarget, InputOwner.Mouse, radioAttachment, radioGroupRevision,
                radioFocusRevision, radioInputRevision, unchecked(interactionBefore + 1)))
                CancelRadioPressIfStillOwned(radioTarget, InputOwner.Mouse, unchecked(interactionBefore + 1));
            return true;
        }
        if (hit is ListViewRow listViewRow && !ReferenceEquals(listViewRow, listViewRow.Owner.Header) && IsCurrentKeyboardTarget(listViewRow))
        {
            if (listViewRow.Item is null) return true;
            _activeControl = listViewRow; _activeAttachmentVersion = listViewRow.AttachmentVersion;
            SetInputOwner(InputOwner.Mouse);
            ListViewCheckAdmission? checkAdmission = listViewCheckAdmissionBeforeHover is { } admittedCheck &&
                ReferenceEquals(admittedCheck.Row, listViewRow) && IsCurrentListViewCheckAdmission(admittedCheck, requireInputState: false)
                    ? admittedCheck : null;
            if (listViewGestureBeforeHover is not { } admittedGesture || !ReferenceEquals(admittedGesture.Row, listViewRow) ||
                !IsCurrentListViewRowGesture(admittedGesture)) { CancelInput(reconciliation: true); return true; }
            ListViewRowGestureAdmission? gesture = admittedGesture;
            ListViewCaptureToken? capture = CaptureActiveListView(listViewRow, checkAdmission, gesture,
                shift && !alt && !super, control && !alt && !super);
            if (capture is not { } token) return true;
            bool PressCurrent() => IsStillOwned(token);
            if (!SetActivePathForListView(listViewRow, PressCurrent)) { CancelListViewCaptureIfOwned(token); return true; }
            if (!PressCurrent()) { CancelListViewCaptureIfOwned(token); return true; }
            if (!listViewRow.IsDisposed) listViewRow.SetPressed(true);
            if (!PressCurrent()) CancelListViewCaptureIfOwned(token);
            return true;
        }
        if (hit is not Button button || !IsEnabled(button)) return false;
        if (tabHeaderGestureAtAdmission is not null && !IsCurrentTabHeaderGesture(tabHeaderGestureAtAdmission)) return true;
        _activeControl = button;
        _activeAttachmentVersion = button.AttachmentVersion;
        _activeButton = button;
        DomainUpDownSpinnerPress? domainPress = button.Parent is DomainUpDown domainSpinnerOwner &&
            domainSpinnerOwner.IsSpinner(button) && ReferenceEquals(domainSpinnerOwner, domainOwnerBeforeHover)
                ? new DomainUpDownSpinnerPress(domainSpinnerOwner, button, domainSpinnerOwner.AttachmentVersion,
                    button.AttachmentVersion, domainRevisionBeforeHover, _keyboardFocusRevision, unchecked(_interactionGeneration + 1))
                : null;
        _activeDomainUpDownSpinnerPress = domainPress;
        _activeTabHeaderGesture = tabHeaderGestureAtAdmission;
        TabHeaderGesture? pressHeaderGesture = _activeTabHeaderGesture;
        bool PressHeaderGestureCurrent() => pressHeaderGesture is null
            ? _activeTabHeaderGesture is null
            : ReferenceEquals(_activeTabHeaderGesture, pressHeaderGesture) && IsCurrentTabHeaderGesture(pressHeaderGesture);
        void RetireOriginalHeaderPress()
        {
            if (pressHeaderGesture is not null && ReferenceEquals(_activeTabHeaderGesture, pressHeaderGesture))
                CancelInput(reconciliation: true);
        }
        _activeDatePickerCapture = button.Parent is DatePicker datePickerOwner && ReferenceEquals(datePickerOwner.Part, button) &&
            ReferenceEquals(datePickerOwner, datePickerHit) && datePickerOwner.PartsAlive
                ? new DatePickerPointerCapture(datePickerOwner, button, datePickerOwner.AttachmentVersion,
                    datePickerOwner.DisableRevision, button.AttachmentVersion, datePickerOwner.ValueRevision,
                    _keyboardFocusRevision, unchecked(_interactionGeneration + 1))
                : null;
        _activeCalendarSnapshot = calendarHitSnapshot is { } intendedCalendarCapture && ReferenceEquals(intendedCalendarCapture.Part, button)
            ? intendedCalendarCapture with { FocusRevision = _keyboardFocusRevision, InputRevision = _inputRevision }
            : null;
        _activeToolBarStamp = null;
        CaptureActiveNumeric(button);
        CaptureActiveCombo(button);
        CaptureActiveTree(button, x, y, pointer: true);
        CaptureActiveList(button, x, y, pointer: true, shift: shift && !alt && !super, control: control && !alt && !super,
            unmodified: !shift && !control && !alt && !super);
        SetInputOwner(InputOwner.Mouse);
        NumericRepeatPress? admittedNumericRepeat = null;
        if (_activeNumericCapture is { } numericOwner && ReferenceEquals(_activeNumericPart, button) && numericOwner.IsSpinner(button))
        {
            RetireNumericRepeatPress(_numericRepeatPress);
            _retiredNumericRepeatPress = null;
            admittedNumericRepeat = new NumericRepeatPress(this, numericOwner, button,
                button.SemanticName == "Increment" ? 1 : -1, numericOwner.AttachmentVersion, button.AttachmentVersion,
                numericOwner.InputGeneration, _inputRevision, _interactionGeneration, _keyboardFocusRevision, _keyboardFocused);
            _numericRepeatPress = admittedNumericRepeat;
            numericOwner.AttachNumericRepeatPress(admittedNumericRepeat);
        }
        if (toolbarPressStamp is { } toolbarStamp)
        {
            long expectedInput = toolbarStamp.SourceInputRevision + (ReferenceEquals(priorFocus, expectedFocus) ? 0 : 1);
            InstallToolBarCapture(toolbarStamp, expectedFocus, expectedFocusRevision, expectedInput,
                unchecked(toolbarStamp.SourceInteractionGeneration + 1), InputOwner.Mouse);
            if (_inputRevision != expectedInput || !IsCurrentToolBarCapture(toolbarStamp))
            { if (IsSameActiveToolBarStamp(toolbarStamp)) CancelToolBarCapture(toolbarStamp, reconciliation: true); return true; }
        }
        if (registeredMenuHeaderHit)
        {
            _menuBarPointerReturnFocusReceipt = null;
            _activeMenuBarRegistrationId = menuRegistrationId;
            _activeMenuBarOperationSerial = menuOperationSerial;
            MenuInputState activeState = CaptureMenuInputState();
            _activeMenuBarCaptureState = activeState;
            _activeMenuBarCaptureOriginState = menuHeaderPointerOrigin;
            bool activePathCurrent = toolbarPressStamp is { } toolbarMenuStamp
                ? SetToolBarActivePath(toolbarMenuStamp, button) && IsMenuInputStateCurrent(activeState)
                : SetActivePathForMenu(button, activeState);
            if (!activePathCurrent)
            { if (toolbarPressStamp is { } oldStamp && IsSameActiveToolBarStamp(oldStamp)) CancelToolBarCapture(oldStamp, reconciliation: true); return true; }
            button.Press();
            if (toolbarPressStamp is { } pressedToolBarStamp && !IsCurrentToolBarCapture(pressedToolBarStamp))
            { if (IsSameActiveToolBarStamp(pressedToolBarStamp)) CancelToolBarCapture(pressedToolBarStamp, reconciliation: true); return true; }
            if (IsMenuInputStateCurrent(activeState) && IsMenuBarHeaderEligible(button)) return true;
            return true;
        }
        if (_activeComboCapture is { } comboOwner && ReferenceEquals(_activeComboPart, button))
        {
            long ownerAttachment = _activeComboCaptureAttachment, partAttachment = _activeComboPartAttachment;
            long valueRevision = _activeComboValueRevision, interaction = _interactionGeneration;
            bool SameCapture() => !_disposed && _inputOwner == InputOwner.Mouse && _interactionGeneration == interaction &&
                ReferenceEquals(_activeControl, button) && ReferenceEquals(_activeButton, button) &&
                ReferenceEquals(_activeComboCapture, comboOwner) && ReferenceEquals(_activeComboPart, button) &&
                comboOwner.AttachmentVersion == ownerAttachment && button.AttachmentVersion == partAttachment;
            bool CurrentCapture() => SameCapture() && !comboOwner.IsDisposed && !button.IsDisposed && comboOwner.PartsAlive &&
                comboOwner.ValueRevision == valueRevision && comboOwner.OwnsPart(button) && ReferenceEquals(button.Parent, comboOwner) &&
                ReferenceEquals(_focusedControl, comboOwner.Editor) && IsCurrentKeyboardTarget(comboOwner.Editor);
            if (!SetActivePathForCombo(button, CurrentCapture))
            { ReleaseOriginalComboArrowPress(comboOwner, button, ownerAttachment, partAttachment, interaction); return true; }
            button.Press();
            if (!CurrentCapture()) ReleaseOriginalComboArrowPress(comboOwner, button, ownerAttachment, partAttachment, interaction);
            return true;
        }
        if (toolbarPressStamp is { } activeToolBarStamp)
        {
            if (!SetToolBarActivePath(activeToolBarStamp, button))
            { if (IsSameActiveToolBarStamp(activeToolBarStamp)) CancelToolBarCapture(activeToolBarStamp, reconciliation: true); return true; }
        }
        else if (admittedNumericRepeat is { } admitted && !SetActivePathForNumericRepeat(button, admitted))
        {
            RetireNumericRepeatPress(admitted);
            return true;
        }
        else if (admittedNumericRepeat is null) SetActivePath(button);
        if (!PressHeaderGestureCurrent()) { RetireOriginalHeaderPress(); return true; }
        if (domainPress is not null && !IsCurrentDomainUpDownSpinnerPress(domainPress))
        { RetireDomainUpDownSpinnerPress(domainPress); return true; }
        button.Press();
        if (!PressHeaderGestureCurrent()) { RetireOriginalHeaderPress(); return true; }
        if (domainPress is not null && !IsCurrentDomainUpDownSpinnerPress(domainPress))
        { RetireDomainUpDownSpinnerPress(domainPress); return true; }
        if (_activeDatePickerCapture is { } pressedDatePicker && !IsCurrentDatePickerCapture(pressedDatePicker))
        { CancelInput(reconciliation: true); return true; }
        if (admittedNumericRepeat is { } numericPress)
        {
            if (IsCurrentNumericRepeatPress(numericPress) && numericPress.TryArmInitialWake())
                _numericRepeatChanged?.Invoke(numericPress, true);
            else RetireNumericRepeatPress(numericPress);
        }
        if (_activeCalendarSnapshot is { } pressedCalendar && !IsCurrentCalendarButtonMapping(pressedCalendar))
        { CancelInput(reconciliation: true); return true; }
        if (toolbarPressStamp is { } pressAfterCallback && !IsCurrentToolBarCapture(pressAfterCallback))
        { if (IsSameActiveToolBarStamp(pressAfterCallback)) CancelToolBarCapture(pressAfterCallback, reconciliation: true); return true; }
        if (IsMenuBarHeaderControl(button))
        {
            _activeMenuBarFocusRevision = _keyboardFocusRevision;
            _activeMenuBarInputRevision = _inputRevision;
            _activeMenuBarInteractionGeneration = _interactionGeneration;
        }
        if (pressHeaderGesture is { IsCloseButton: false } &&
            TryCreateTabReorderPress(button, x, y, out TabReorderPress? reorderPress))
            _tabReorderPress = reorderPress;
        return true;
    }

    internal void PointerMoved(double x, double y)
    {
        VerifyOwnerThread(); ThrowIfDisposed();
        PickerPointerMoved?.Invoke(x, y);
        if (_activeListCapture is not null &&
            (Math.Abs(x - _activeListCapturePressX) > 8 || Math.Abs(y - _activeListCapturePressY) > 8))
            _activeListCaptureDragged = true;
        if (_tabReorderPress is { } reorderPress)
        {
            EnsureCurrent();
            if (!IsOriginalTabReorderCapture(reorderPress)) { RetireStaleTabReorderPress(reorderPress); return; }
            if (!IsCurrentTabReorderPress(reorderPress)) { CancelInput(reconciliation: true); return; }
            if (Math.Max(Math.Abs(x - reorderPress.PressX), Math.Abs(y - reorderPress.PressY)) > 4 && !reorderPress.Dragged)
            {
                reorderPress.Dragged = true;
                reorderPress.Header.Release(activate: false);
                if (!IsOriginalTabReorderCapture(reorderPress)) { RetireStaleTabReorderPress(reorderPress); return; }
            }
            if (reorderPress.Dragged && reorderPress.Owner.LinkedTransferPeer is not null)
            {
                if (TryGetTabTransferDropTarget(reorderPress, x, y, out TabTransferDrop transferDrop))
                    SetTabTransferTarget(transferDrop.Target);
                else SetTabTransferTarget(null);
            }
        }
        if (_activeGridPointerPress is { } gridPress && (Math.Abs(x - gridPress.X) > 8 || Math.Abs(y - gridPress.Y) > 8))
        { gridPress.Dragged = true; ClearGridClickCandidate(); }
        if (_activeGridPointerPress is not null) return;
        if (_gridClickCandidate is { } clickCandidate && (Math.Abs(x - clickCandidate.X) > 8 || Math.Abs(y - clickCandidate.Y) > 8))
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
                try
                {
                    _hostedPointerCallbackDepth++;
                    try { hostedPointer.RaisePointerMoved(x - bounds.X, y - bounds.Y); }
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
        NumericRepeatPress? repeatPress = _numericRepeatPress ?? _retiredNumericRepeatPress;
        bool originalNumericCaptureAtMoveEntry = repeatPress is not null && IsOriginalNumericCapture(repeatPress);
        if (_dragDrop?.HasInputOperation == true)
        {
            long dragSession = _dragDrop.SessionId;
            try { EnsureCurrent(); }
            catch (Exception error) { _dragDrop.FailInputOperation(dragSession, error); throw; }
            _dragDrop.PointerMovedForSession(dragSession, x, y);
            return;
        }
        if (_activeTabHeaderStripCapture is { } tabStripMove)
        {
            MoveTabHeaderStripCapture(tabStripMove, x, y);
            return;
        }
        if (_activeListViewHeaderClickCapture is { } headerClickBeforeEnsure)
        {
            if (!IsCurrentListViewHeaderClick(headerClickBeforeEnsure, requireCurrentGeometry: false)) { RetireListViewHeaderClick(headerClickBeforeEnsure); return; }
            _inputRevision = unchecked(_inputRevision + 1);
            ListViewHeaderClickCapture reserved = headerClickBeforeEnsure with { InputRevision = _inputRevision };
            _activeListViewHeaderClickCapture = reserved;
            EnsureCurrent();
            if (!ReferenceEquals(_activeListViewHeaderClickCapture, reserved)) return;
            if (!IsCurrentListViewHeaderClick(reserved, requireCurrentGeometry: false)) RetireListViewHeaderClick(reserved);
            else
            {
                SetPointer(x, y);
                if (!SetHoverAtForToggle(x, y, () => IsCurrentListViewHeaderClick(reserved, requireCurrentGeometry: false)) ||
                    !ReferenceEquals(_activeListViewHeaderClickCapture, reserved))
                { RetireListViewHeaderClick(reserved); return; }
                EnsureCurrent();
                if (!ReferenceEquals(_activeListViewHeaderClickCapture, reserved)) return;
                if (IsCurrentListViewHeaderClick(reserved))
                { _pointerX = x; _pointerY = y; _pointerInside = !_hasHostViewport || _viewport.Contains(x, y); }
                else RetireListViewHeaderClick(reserved);
            }
            return;
        }
        if (_activeListViewResizeCapture is { } resizeBeforeEnsure)
        {
            if (!IsCurrentListViewResizeCapture(resizeBeforeEnsure, requireCurrentGeometry: false))
            { RetireListViewResizeCapture(resizeBeforeEnsure); return; }
            _inputRevision = unchecked(_inputRevision + 1);
            ListViewResizeCapture reservedOperation = resizeBeforeEnsure with { InputRevision = _inputRevision };
            _activeListViewResizeCapture = reservedOperation;
            EnsureCurrent();
            if (!ReferenceEquals(_activeListViewResizeCapture, reservedOperation)) return;
            if (!IsCurrentListViewResizeCapture(reservedOperation))
            { RetireListViewResizeCapture(reservedOperation); return; }
            if (double.IsFinite(x))
            {
                if (TryPublishListViewResizeWidth(reservedOperation, x, out ListViewColumnWidths published))
                {
                    ListViewResizeCapture resizedOperation = reservedOperation with { ExpectedWidths = published };
                    _activeListViewResizeCapture = resizedOperation;
                    _pointerX = x; _pointerY = y; _pointerInside = !_hasHostViewport || _viewport.Contains(x, y);
                    resizedOperation.View.NotifyColumnWidthChanged();
                }
                else { _pointerX = x; _pointerY = y; _pointerInside = !_hasHostViewport || _viewport.Contains(x, y); }
            }
            return;
        }
        ListViewCaptureToken? listViewOperation = CurrentListViewCaptureToken();
        ListViewScrollCaptureToken? listViewScrollOperation = CurrentListViewScrollCaptureToken();
        Slider? sliderOperation = _activeSlider;
        long sliderOperationRevision = _activeSliderInputRevision;
        long sliderOperationInputReceipt = _activeSliderInputReceipt;
        long sliderOperationFocusRevision = _activeSliderFocusRevision;
        long sliderOperationInteraction = _activeSliderInteractionGeneration;
        long sliderOperationAttachment = _activeAttachmentVersion;
        ToolBarStamp? toolbarMoveCapture = _activeToolBarStamp;
        LinkCaptureSnapshot? linkOperation = CaptureLinkOperation(InputOwner.Mouse);
        long toggleCaptureIdBeforeEnsure = _activeToggleCaptureId;
        Button? menuHeader = _activeButton is { } activeButton && IsMenuBarHeaderControl(activeButton) ? activeButton : null;
        MenuInputState menuState = _activeMenuBarCaptureState;
        if (menuHeader is not null && !IsMenuInputStateCurrent(menuState)) return;
        InputOwner ownerBeforeEnsure = _inputOwner;
        DisableRevisionStamp? disableStampBeforeEnsure = _activeDisableRevisionStamp;
        Control? activeControlBeforeEnsure = _activeControl;
        long activeTextBoxInputRevisionBeforeEnsure = activeControlBeforeEnsure is TextBox activeTextBoxBeforeEnsure
            ? activeTextBoxBeforeEnsure.InputRevision : 0;
        long inputRevisionBeforeEnsure = _inputRevision;
        long focusRevisionBeforeEnsure = _keyboardFocusRevision;
        long interactionBeforeEnsure = _interactionGeneration;
        bool originalRadioMouseCapture = ownerBeforeEnsure == InputOwner.Mouse &&
            (_activeRadioButton is { } capturedRadio && ReferenceEquals(_activeControl, capturedRadio) ||
             _activeLabel is { } capturedLabel && _activeLabelTarget is RadioButton && ReferenceEquals(_activeControl, capturedLabel));
        EnsureCurrent();
        if (originalNumericCaptureAtMoveEntry && repeatPress is not null)
        {
            if (!IsOriginalNumericCapture(repeatPress)) return;
            if (!IsPlacementHit(repeatPress.Spinner, x, y))
            {
                repeatPress.CancelForPress();
                RetireNumericRepeatPress(repeatPress);
                CancelInput(cancelDrag: false);
                return;
            }
        }
        if (_activeToggleCaptureId != toggleCaptureIdBeforeEnsure) return;
        if (sliderOperation is not null && (!ReferenceEquals(_activeSlider, sliderOperation) ||
            !ReferenceEquals(_activeControl, sliderOperation) || _inputOwner != InputOwner.Mouse ||
            _activeSliderInputRevision != sliderOperationRevision || _activeSliderInputReceipt != inputRevisionBeforeEnsure ||
            sliderOperationInputReceipt != inputRevisionBeforeEnsure || _activeSliderFocusRevision != focusRevisionBeforeEnsure ||
            sliderOperationFocusRevision != focusRevisionBeforeEnsure || _activeSliderInteractionGeneration != interactionBeforeEnsure ||
            sliderOperationInteraction != interactionBeforeEnsure || sliderOperation.AttachmentVersion != sliderOperationAttachment ||
            sliderOperation.InputRevision != sliderOperationRevision || !IsCurrent(sliderOperation, sliderOperationAttachment)))
        {
            CancelSliderCaptureIfOwned(sliderOperation, sliderOperationInteraction, sliderOperationInputReceipt, sliderOperationFocusRevision);
            return;
        }
        if (ownerBeforeEnsure != InputOwner.None && disableStampBeforeEnsure is { IsCurrent: false })
        {
            if (Nullable.Equals(_activeDisableRevisionStamp, disableStampBeforeEnsure)) CancelInput(reconciliation: true);
            return;
        }
        if (listViewOperation is { } listViewBeforeMove &&
            (!IsSameActiveListViewCapture(listViewBeforeMove) || !IsStillOwned(listViewBeforeMove)))
        { CancelListViewCaptureIfOwned(listViewBeforeMove); return; }
        if (listViewScrollOperation is { } scrollBeforeMove &&
            (!IsSameActiveListViewScrollCapture(scrollBeforeMove) || !IsStillOwned(scrollBeforeMove)))
        { CancelListViewScrollCaptureIfOwned(scrollBeforeMove); return; }
        if (toolbarMoveCapture is { } originalToolbarMove)
        {
            if (!IsSameActiveToolBarStamp(originalToolbarMove)) return;
            if (!IsCurrentToolBarCapture(originalToolbarMove))
            { if (IsSameActiveToolBarStamp(originalToolbarMove)) CancelToolBarCapture(originalToolbarMove, reconciliation: true); return; }
        }
        if (linkOperation is null && _activeActivatableControl is not null && _interactionGeneration != interactionBeforeEnsure) return;
        if (linkOperation is { } linkBeforeEnsure && !IsCurrentLinkCapture(linkBeforeEnsure))
        {
            CancelLinkCaptureIfOwned(linkBeforeEnsure);
            return;
        }
        if (menuHeader is not null && (!ReferenceEquals(_activeButton, menuHeader) ||
            _activeMenuBarRegistrationId != _menuBarRegistrationId || _activeMenuBarOperationSerial != menuState.OperationSerial ||
            !IsMenuInputStateCurrent(menuState))) return;
        if (originalRadioMouseCapture && (_inputOwner != ownerBeforeEnsure || _inputRevision != inputRevisionBeforeEnsure ||
            _interactionGeneration != interactionBeforeEnsure)) return;
        if (_inputOwner == InputOwner.Mouse)
        {
            long previousInputRevision = _inputRevision;
            bool captureUnchanged = ownerBeforeEnsure == InputOwner.Mouse && previousInputRevision == inputRevisionBeforeEnsure &&
                _interactionGeneration == interactionBeforeEnsure;
            bool advanceLinkCapture = linkOperation is { } linkSnapshot && IsCurrentLinkCapture(linkSnapshot);
            bool advanceToggleCapture = captureUnchanged && toggleCaptureIdBeforeEnsure != 0 &&
                _activeToggleButton is { } movingToggle && ReferenceEquals(_activeControl, movingToggle) &&
                _activeToggleCaptureId == toggleCaptureIdBeforeEnsure && movingToggle.AttachmentVersion == _activeAttachmentVersion &&
                _activeToggleInputRevision == previousInputRevision && _activeToggleFocusRevision == _keyboardFocusRevision &&
                _activeToggleInteractionGeneration == _interactionGeneration;
            bool advanceListViewCapture = captureUnchanged && listViewOperation is { } capturedListView &&
                IsSameActiveListViewCapture(capturedListView) && _activeListViewCaptureInputRevision == previousInputRevision;
            bool advanceListViewScrollCapture = captureUnchanged && listViewScrollOperation is { } capturedScroll &&
                IsSameActiveListViewScrollCapture(capturedScroll) && _activeListViewScrollCaptureInputRevision == previousInputRevision;
            bool advanceSliderCapture = captureUnchanged && sliderOperation is not null &&
                ReferenceEquals(_activeSlider, sliderOperation) && ReferenceEquals(_activeControl, sliderOperation) &&
                _activeSliderInputRevision == sliderOperationRevision && _activeSliderInputReceipt == previousInputRevision &&
                _activeSliderFocusRevision == _keyboardFocusRevision && _activeSliderInteractionGeneration == _interactionGeneration &&
                sliderOperation.AttachmentVersion == sliderOperationAttachment && sliderOperation.InputRevision == sliderOperationRevision &&
                IsCurrent(sliderOperation, sliderOperationAttachment);
            bool advanceRadioCapture = captureUnchanged && _activeRadioButton is { } radio && ReferenceEquals(_activeControl, radio) &&
                _activeAttachmentVersion == radio.AttachmentVersion && _activeRadioInputRevision == previousInputRevision &&
                _activeRadioFocusRevision == _keyboardFocusRevision && _activeRadioInteractionGeneration == _interactionGeneration;
            bool advanceRadioLabelCapture = captureUnchanged && _activeLabel is { } label && _activeLabelTarget is RadioButton labelTarget &&
                ReferenceEquals(_activeControl, label) && _activeLabelAttachmentVersion == label.AttachmentVersion &&
                _activeLabelTargetAttachmentVersion == labelTarget.AttachmentVersion && _activeLabelInputRevision == previousInputRevision &&
                _activeLabelFocusRevision == _keyboardFocusRevision && _activeLabelInteractionGeneration == _interactionGeneration;
            _inputRevision++;
            if (originalNumericCaptureAtMoveEntry && repeatPress is not null)
                AdvanceOriginalNumericCaptureInputRevision(repeatPress, previousInputRevision);
            if (advanceToggleCapture && _activeToggleCaptureId == toggleCaptureIdBeforeEnsure && _activeToggleInputRevision == previousInputRevision)
                _activeToggleInputRevision = _inputRevision;
            if (advanceListViewCapture && listViewOperation is { } originalListViewToken &&
                _activeListViewCaptureInputRevision == previousInputRevision && _interactionGeneration == originalListViewToken.InteractionGeneration)
            {
                _activeListViewCaptureInputRevision = _inputRevision;
                listViewOperation = originalListViewToken with { InputRevision = _inputRevision };
            }
            if (advanceListViewScrollCapture && listViewScrollOperation is { } originalScrollToken &&
                _activeListViewScrollCaptureInputRevision == previousInputRevision && _interactionGeneration == originalScrollToken.InteractionGeneration)
            {
                _activeListViewScrollCaptureInputRevision = _inputRevision;
                listViewScrollOperation = originalScrollToken with { InputRevision = _inputRevision };
            }
            if (advanceSliderCapture && ReferenceEquals(_activeSlider, sliderOperation) &&
                _activeSliderInputRevision == sliderOperationRevision && _activeSliderInputReceipt == previousInputRevision &&
                _interactionGeneration == sliderOperationInteraction && _keyboardFocusRevision == sliderOperationFocusRevision)
                _activeSliderInputReceipt = _inputRevision;
            if (toolbarMoveCapture is { } movingToolbar && IsSameActiveToolBarStamp(movingToolbar) &&
                _activeToolBarStamp is { } activeToolbar && activeToolbar.ActiveInputRevision == previousInputRevision)
            {
                _activeToolBarStamp = activeToolbar with { ActiveInputRevision = _inputRevision };
                toolbarMoveCapture = _activeToolBarStamp;
            }
            if (menuHeader is not null)
            {
                menuState = menuState with { InputRevision = unchecked(menuState.InputRevision + 1) };
                _activeMenuBarCaptureState = menuState;
            }
            if (advanceRadioCapture && _inputOwner == InputOwner.Mouse && _activeRadioInputRevision == previousInputRevision)
                _activeRadioInputRevision = _inputRevision;
            if (advanceRadioLabelCapture && _inputOwner == InputOwner.Mouse && _activeLabelInputRevision == previousInputRevision)
                _activeLabelInputRevision = _inputRevision;
            if (advanceLinkCapture && linkOperation is { } originalLinkSnapshot && captureUnchanged &&
                _activeLinkInputRevision == previousInputRevision)
            {
                _activeLinkInputRevision = _inputRevision;
                linkOperation = originalLinkSnapshot with { InputRevision = _inputRevision };
            }
        }
        long pointerMoveInputRevision = _inputRevision;
        bool PointerMoveCaptureCurrent() => !_disposed && (disableStampBeforeEnsure is null
            ? _inputOwner == ownerBeforeEnsure && ReferenceEquals(_activeControl, activeControlBeforeEnsure) &&
                _inputRevision == pointerMoveInputRevision && _keyboardFocusRevision == focusRevisionBeforeEnsure &&
                _interactionGeneration == interactionBeforeEnsure &&
                (activeControlBeforeEnsure is not TextBox capturedTextBox || capturedTextBox.InputRevision == activeTextBoxInputRevisionBeforeEnsure)
            : disableStampBeforeEnsure is { IsCurrent: true } && Nullable.Equals(_activeDisableRevisionStamp, disableStampBeforeEnsure) &&
                _inputOwner == ownerBeforeEnsure && ReferenceEquals(_activeControl, activeControlBeforeEnsure) &&
                _inputRevision == pointerMoveInputRevision && _keyboardFocusRevision == focusRevisionBeforeEnsure &&
                _interactionGeneration == interactionBeforeEnsure &&
                (activeControlBeforeEnsure is not TextBox capturedDisabledTextBox || capturedDisabledTextBox.InputRevision == activeTextBoxInputRevisionBeforeEnsure));
        SplitterControl? coalescedSplitter = null;
        long coalescedSplitterAttachment = 0;
        long coalescedSplitOperationIdentity = 0;
        bool OriginalSplitMoveCurrent(SplitterControl divider, long attachment, long operationIdentity) =>
            PointerMoveCaptureCurrent() && _inputOwner == InputOwner.Mouse &&
            ReferenceEquals(_activeSplitter, divider) && ReferenceEquals(_activeControl, divider) &&
            _activeAttachmentVersion == attachment && _activeSplitOperationIdentity == operationIdentity &&
            IsCurrentSplitCapture(divider, attachment, _splitCaptureGeometry);
        void CancelOriginalSplitMoveIfStillOwned(SplitterControl divider, long operationIdentity)
        {
            if (!_disposed && ReferenceEquals(_activeSplitter, divider) &&
                _activeSplitOperationIdentity == operationIdentity &&
                Nullable.Equals(_activeDisableRevisionStamp, disableStampBeforeEnsure))
                CancelInput(reconciliation: true);
        }
        SetPointer(x, y);
        if (_inputOwner == InputOwner.Mouse && _activeSplitter is { } movingSplitter &&
            ReferenceEquals(_activeControl, movingSplitter) && PointerMoveCaptureCurrent() &&
            IsCurrentSplitCapture(movingSplitter, _activeAttachmentVersion, _splitCaptureGeometry))
        {
            coalescedSplitter = movingSplitter;
            coalescedSplitterAttachment = _activeAttachmentVersion;
            coalescedSplitOperationIdentity = _activeSplitOperationIdentity;
        }
        if (menuHeader is not null)
        {
            if (!SetHoverAtForMenu(x, y, menuState)) return;
            if (!PointerMoveCaptureCurrent())
            {
                if (disableStampBeforeEnsure is { IsCurrent: false } && Nullable.Equals(_activeDisableRevisionStamp, disableStampBeforeEnsure))
                    CancelInput(reconciliation: true);
                return;
            }
            if (!IsMenuInputStateCurrent(menuState)) return;
            SetPressed(menuHeader, IsPlacementHit(menuHeader, x, y) && IsEnabled(menuHeader));
            return;
        }
        if (linkOperation is { } linkHoverOperation)
        {
            if (!SetHoverAtForLink(linkHoverOperation, x, y))
            {
                CancelLinkCaptureIfOwned(linkHoverOperation);
                return;
            }
        }
        // Wait for the splitter's new layout before reporting hover at the moved pointer.
        else if (coalescedSplitter is null)
        {
            Control? hoverCapture = _activeControl;
            InputOwner hoverOwner = _inputOwner;
            long hoverInput = _inputRevision, hoverFocus = _keyboardFocusRevision, hoverInteraction = _interactionGeneration;
            ToggleCapture? hoverToggleCapture = _activeToggleButton is { } hoverToggle ? CurrentToggleCapture(hoverToggle) : null;
            bool HoverCurrent() => !_disposed && _activeToggleCaptureId == toggleCaptureIdBeforeEnsure &&
                _inputOwner == hoverOwner && _inputRevision == hoverInput && _keyboardFocusRevision == hoverFocus &&
                _interactionGeneration == hoverInteraction && ReferenceEquals(_activeControl, hoverCapture) &&
                (hoverToggleCapture is not { } toggleCapture || IsCurrentToggleCapture(toggleCapture));
            if (!SetHoverAtForToggle(x, y, HoverCurrent)) { RetireFailedToggleGesture(hoverToggleCapture); return; }
        }
        if (_activeToggleCaptureId != toggleCaptureIdBeforeEnsure) return;
        if (!PointerMoveCaptureCurrent())
        {
            if (disableStampBeforeEnsure is { IsCurrent: false } && Nullable.Equals(_activeDisableRevisionStamp, disableStampBeforeEnsure))
                CancelInput(reconciliation: true);
            return;
        }
        if (linkOperation is { } hoveredLink && !IsCurrentLinkCapture(hoveredLink))
        {
            CancelLinkCaptureIfOwned(hoveredLink);
            return;
        }
        if (listViewOperation is { } currentListViewOperation &&
            (!IsSameActiveListViewCapture(currentListViewOperation) || !IsStillOwned(currentListViewOperation)))
        { CancelListViewCaptureIfOwned(currentListViewOperation); return; }
        if (listViewScrollOperation is { } currentScrollOperation &&
            (!IsSameActiveListViewScrollCapture(currentScrollOperation) || !IsStillOwned(currentScrollOperation)))
        { CancelListViewScrollCaptureIfOwned(currentScrollOperation); return; }
        if (_inputOwner == InputOwner.Mouse && (!IsCurrentActiveNumericCapture() || !IsCurrentActiveComboCapture()))
        {
            CancelInput(reconciliation: true);
            return;
        }
        if (_inputOwner == InputOwner.Mouse && _editorScrollCapture is { } editorScrollCapture)
        {
            TextEditor editorScrollBar = editorScrollCapture.Editor;
            if (!IsCurrentEditorScrollCapture(editorScrollCapture))
            {
                if (ReferenceEquals(_editorScrollCapture, editorScrollCapture)) CancelInput(reconciliation: true);
                return;
            }
            double pointer = editorScrollCapture.Geometry.Orientation == ScrollBarOrientation.Vertical ? y : x;
            if (editorScrollCapture.Dragging && TryGetScrollOffsetFromPointer(editorScrollCapture.Geometry.Track,
                editorScrollCapture.Geometry.Extent, editorScrollCapture.Geometry.ViewportLength, pointer,
                editorScrollCapture.GrabOffset, editorScrollCapture.Geometry.Orientation, out double offset) &&
                offset != EditorScrollOffset(editorScrollBar, editorScrollCapture.Geometry.Orientation))
            {
                SetEditorScrollOffset(editorScrollBar, editorScrollCapture.Geometry.Orientation, offset);
                if (IsCurrentEditorScrollCapture(editorScrollCapture)) _changed();
                else if (ReferenceEquals(_editorScrollCapture, editorScrollCapture)) CancelInput(reconciliation: true);
            }
        }
        else if (_inputOwner == InputOwner.Mouse && _activeScrollBar is { } scrollBar)
        {
            if (listViewScrollOperation is { } scrollToken)
            {
                if (!IsStillOwned(scrollToken)) { CancelListViewScrollCaptureIfOwned(scrollToken); return; }
                if (_scrollBarDragging && TryGetScrollBarGeometry(scrollBar, out ScrollBarCaptureGeometry guardedGeometry) &&
                    guardedGeometry == scrollToken.Geometry && TryGetScrollOffsetFromPointer(guardedGeometry, scrollBar.Orientation == ScrollBarOrientation.Vertical ? y : x, _scrollBarGrabOffset, out double guardedOffset) &&
                    guardedOffset != scrollBar.Offset)
                {
                    scrollBar.SetScrollOffset(guardedOffset);
                    if (!IsStillOwned(scrollToken)) { CancelListViewScrollCaptureIfOwned(scrollToken); return; }
                    _changed();
                }
            }
            else if (_scrollBarDragging && TryGetScrollBarGeometry(scrollBar, out ScrollBarCaptureGeometry geometry) &&
                geometry == _scrollBarCaptureGeometry)
            {
                if (TryGetScrollOffsetFromPointer(geometry, scrollBar.Orientation == ScrollBarOrientation.Vertical ? y : x, _scrollBarGrabOffset, out double offset) &&
                    offset != scrollBar.Offset)
                {
                    scrollBar.SetScrollOffset(offset);
                    _changed();
                }
            }
        }
        else if (_inputOwner == InputOwner.Mouse && _activeSplitter is { } splitter)
        {
            long attachment = _activeAttachmentVersion;
            long operationIdentity = _activeSplitOperationIdentity;
            SplitCaptureGeometry capture = _splitCaptureGeometry;
            EnsureCurrent();
            if (PointerMoveCaptureCurrent() && !_disposed && ReferenceEquals(_activeSplitter, splitter) && _activeAttachmentVersion == attachment &&
                IsCurrentSplitCapture(splitter, attachment, capture) &&
                TryGetSplitGeometry(splitter, _completedBlockLayout, out SplitGeometry geometry))
            {
                SetSplitPreferredFromPointer(splitter, geometry, x, y);
                if (ReferenceEquals(coalescedSplitter, splitter) && coalescedSplitterAttachment == attachment &&
                    coalescedSplitOperationIdentity == operationIdentity)
                {
                    if (!OriginalSplitMoveCurrent(splitter, attachment, operationIdentity))
                    {
                        CancelOriginalSplitMoveIfStillOwned(splitter, operationIdentity);
                        return;
                    }
                    EnsureCurrent();
                    if (!OriginalSplitMoveCurrent(splitter, attachment, operationIdentity))
                    {
                        CancelOriginalSplitMoveIfStillOwned(splitter, operationIdentity);
                        return;
                    }
                    if (!SetHoverAtForToggle(x, y,
                        () => OriginalSplitMoveCurrent(splitter, attachment, operationIdentity)))
                    {
                        CancelOriginalSplitMoveIfStillOwned(splitter, operationIdentity);
                        return;
                    }
                }
            }
            else if (!_disposed && ReferenceEquals(_activeSplitter, splitter) &&
                Nullable.Equals(_activeDisableRevisionStamp, disableStampBeforeEnsure)) CancelInput(reconciliation: true);
        }
        else if (_inputOwner == InputOwner.Mouse && _activeButton is { } toolbarMoveButton && toolbarMoveCapture is { } toolbarCapture)
        {
            if (!IsCurrentToolBarCapture(toolbarCapture))
            { if (IsSameActiveToolBarStamp(toolbarCapture)) CancelToolBarCapture(toolbarCapture, reconciliation: true); return; }
            SetPressed(toolbarMoveButton, IsPlacementHit(toolbarMoveButton, x, y) && IsEnabled(toolbarMoveButton));
            if (!IsCurrentToolBarCapture(toolbarCapture) && IsSameActiveToolBarStamp(toolbarCapture))
                CancelToolBarCapture(toolbarCapture, reconciliation: true);
        }
        else if (_inputOwner == InputOwner.Mouse && _activeButton is { } button)
            SetPressed(button, IsPlacementHit(button, x, y) && IsEnabled(button));
        else if (_inputOwner == InputOwner.Mouse && linkOperation is { } linkSnapshot)
        {
            if (IsCurrentLinkCapture(linkSnapshot))
                linkSnapshot.Action.SetPressed(IsPlacementHit(linkSnapshot.Control, x, y) && IsEnabled(linkSnapshot.Control));
        }
        else if (_inputOwner == InputOwner.Mouse && listViewOperation is { } currentListViewPress)
        {
            bool pressed = _pointerInside && _viewport.Contains(_pointerX, _pointerY) && IsPlacementHit(currentListViewPress.Row, x, y);
            bool previousMutation = _stateMutation; _stateMutation = true;
            try { if (IsStillOwned(currentListViewPress)) currentListViewPress.Row.SetPressed(pressed); }
            finally { _stateMutation = previousMutation; }
            if (!IsStillOwned(currentListViewPress)) CancelListViewCaptureIfOwned(currentListViewPress);
        }
        else if (_inputOwner == InputOwner.Mouse && _activeCheckBox is { } checkBox)
            checkBox.SetPressed(IsPlacementHit(checkBox, x, y) && IsEnabled(checkBox));
        else if (_inputOwner == InputOwner.Mouse && _activeToggleButton is { } toggle)
        {
            ToggleCapture capture = CurrentToggleCapture(toggle);
            if (IsCurrentToggleCapture(capture)) toggle.SetPressed(IsPlacementHit(toggle, x, y) && IsEnabled(toggle));
            if (!IsCurrentToggleCapture(capture)) CancelToggleCaptureIfOwned(capture);
        }
        else if (_inputOwner == InputOwner.Mouse && _activeRadioButton is { } radio)
            radio.SetPressed(IsPlacementHit(radio, x, y) && IsEnabled(radio));
        else if (_inputOwner == InputOwner.Mouse && _activeDropDownList is { } dropDown)
            dropDown.SetPressed(IsPlacementHit(dropDown, x, y) && IsEnabled(dropDown));
        else if (_inputOwner == InputOwner.Mouse && _activeSlider is { } slider && IsCurrent(slider))
        {
            SetSliderValueForCapture(slider, slider.ValueFromPoint(x - _sliderGrabOffset + Slider.ThumbSize / 2, GetContentBounds(slider)));
        }
        else if (_inputOwner == InputOwner.Mouse && _activeControl is TextEditor editor && IsEnabled(editor))
        {
            LogicalBounds bounds = GetContentBounds(editor);
            object? geometryBeforeRefresh = editor.TextGeometryIdentity;
            double horizontalScrollBeforeRefresh = editor.HorizontalScroll;
            double verticalScrollBeforeRefresh = editor.VerticalScroll;
            BlockLayoutResult? completedLayoutBeforeRefresh = _completedBlockLayout;
            long blockChangeVersionBeforeRefresh = _blockChangeVersion;
            bool layoutWasClean = _usesBlockLayout && completedLayoutBeforeRefresh is not null && !_modelDirty &&
                _blockInvalidation == UiChangeKind.None && !_stateChanged;
            LogicalBounds viewportBefore = _viewport;
            bool hasViewportBefore = _hasHostViewport;
            RefreshEditorGeometry(editor, bounds);
            if (!PointerMoveCaptureCurrent())
            {
                if (disableStampBeforeEnsure is { IsCurrent: false } && Nullable.Equals(_activeDisableRevisionStamp, disableStampBeforeEnsure))
                    CancelInput(reconciliation: true);
                return;
            }
            bool stableVisiblePlacement = layoutWasClean && bounds == GetContentBounds(editor) &&
                ReferenceEquals(geometryBeforeRefresh, editor.TextGeometryIdentity) && !_modelDirty &&
                _blockInvalidation == UiChangeKind.None && !_stateChanged && _viewport == viewportBefore &&
                _hasHostViewport == hasViewportBefore && horizontalScrollBeforeRefresh == editor.HorizontalScroll &&
                verticalScrollBeforeRefresh == editor.VerticalScroll &&
                ReferenceEquals(completedLayoutBeforeRefresh, _completedBlockLayout) &&
                blockChangeVersionBeforeRefresh == _blockChangeVersion;
            int previousAnchor = editor.Anchor, previousCaret = editor.Caret;
            bool visibleStateChanged = editor.PointerMove(x, y, bounds);
            ObserveTextWordClickPointerMove(editor, x, y, previousAnchor != editor.Anchor || previousCaret != editor.Caret);
            if (visibleStateChanged || !stableVisiblePlacement) _changed();
        }
        else if (_inputOwner == InputOwner.Mouse && _activeControl is TextBox textBox && IsEnabled(textBox))
        {
            LogicalBounds bounds = GetContentBounds(textBox);
            object? geometryBeforeRefresh = textBox.TextGeometryIdentity;
            double horizontalScrollBeforeRefresh = textBox.HorizontalScroll;
            BlockLayoutResult? completedLayoutBeforeRefresh = _completedBlockLayout;
            long blockChangeVersionBeforeRefresh = _blockChangeVersion;
            bool layoutWasClean = _usesBlockLayout && completedLayoutBeforeRefresh is not null && !_modelDirty &&
                _blockInvalidation == UiChangeKind.None && !_stateChanged;
            LogicalBounds viewportBefore = _viewport;
            bool hasViewportBefore = _hasHostViewport;
            RefreshTextBoxGeometry(textBox, bounds);
            if (textBox.InputRevision != activeTextBoxInputRevisionBeforeEnsure || !PointerMoveCaptureCurrent())
            {
                if (disableStampBeforeEnsure is { IsCurrent: false } && Nullable.Equals(_activeDisableRevisionStamp, disableStampBeforeEnsure))
                    CancelInput(reconciliation: true);
                return;
            }
            bool stableVisiblePlacement = layoutWasClean && bounds == GetContentBounds(textBox) &&
                ReferenceEquals(geometryBeforeRefresh, textBox.TextGeometryIdentity) && !_modelDirty &&
                _blockInvalidation == UiChangeKind.None && !_stateChanged && _viewport == viewportBefore &&
                _hasHostViewport == hasViewportBefore && horizontalScrollBeforeRefresh == textBox.HorizontalScroll &&
                ReferenceEquals(completedLayoutBeforeRefresh, _completedBlockLayout) &&
                blockChangeVersionBeforeRefresh == _blockChangeVersion;
            int previousAnchor = textBox.Anchor, previousCaret = textBox.Caret;
            bool visibleStateChanged = textBox.PointerMove(x, bounds);
            ObserveTextWordClickPointerMove(textBox, x, y, previousAnchor != textBox.Anchor || previousCaret != textBox.Caret);
            if (visibleStateChanged || !stableVisiblePlacement) _changed();
        }
        if (_inputOwner == InputOwner.Mouse && disableStampBeforeEnsure is { IsCurrent: false } &&
            Nullable.Equals(_activeDisableRevisionStamp, disableStampBeforeEnsure)) CancelInput(reconciliation: true);
    }

    private void MoveTabHeaderStripCapture(TabHeaderStripCapture original, double x, double y)
    {
        if (!IsCurrentTabHeaderStripCapture(original))
        { if (ReferenceEquals(_activeTabHeaderStripCapture, original)) CancelInput(reconciliation: true); return; }
        _inputRevision = unchecked(_inputRevision + 1);
        TabHeaderStripCapture reserved = original with { InputRevision = _inputRevision };
        if (!ReferenceEquals(_activeTabHeaderStripCapture, original)) return;
        _activeTabHeaderStripCapture = reserved;
        try { EnsureCurrent(); }
        catch (ObjectDisposedException) when (_disposed) { return; }
        if (!ReferenceEquals(_activeTabHeaderStripCapture, reserved)) return;
        if (!IsCurrentTabHeaderStripCapture(reserved))
        { if (ReferenceEquals(_activeTabHeaderStripCapture, reserved)) CancelInput(reconciliation: true); return; }
        SetPointer(x, y);
        bool Current() => ReferenceEquals(_activeTabHeaderStripCapture, reserved) && IsCurrentTabHeaderStripCapture(reserved);
        if (!SetHoverAtForToggle(x, y, Current) && ReferenceEquals(_activeTabHeaderStripCapture, reserved))
        { CancelInput(reconciliation: true); return; }
        if (!Current()) return;
        bool pressed = IsPlacementHit(reserved.Button, x, y);
        if (pressed == reserved.Button.IsPressed) return;
        if (pressed) reserved.Button.Press(); else reserved.Button.Release(activate: false);
        if (ReferenceEquals(_activeTabHeaderStripCapture, reserved) && !IsCurrentTabHeaderStripCapture(reserved))
            CancelInput(reconciliation: true);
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
        NumericRepeatPress? repeatPress = _numericRepeatPress ?? _retiredNumericRepeatPress;
        if (repeatPress is not null && IsOriginalNumericCapture(repeatPress))
        {
            repeatPress.CancelForPress();
            RetireNumericRepeatPress(repeatPress);
            CancelInput(cancelDrag: false);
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
        ListViewCaptureToken? listViewBeforeEnsure = CurrentListViewCaptureToken();
        ListViewScrollCaptureToken? listViewScrollBeforeEnsure = CurrentListViewScrollCaptureToken();
        LinkCaptureSnapshot? linkBeforeHover = CaptureLinkOperation(InputOwner.Mouse);
        long toggleCaptureIdBeforeEnsure = _activeToggleCaptureId;
        long interactionBeforeEnsure = _interactionGeneration;
        EnsureCurrent();
        if (_activeToggleCaptureId != toggleCaptureIdBeforeEnsure) return;
        if (listViewBeforeEnsure is { } listViewTokenBeforeHover &&
            (!IsSameActiveListViewCapture(listViewTokenBeforeHover) || !IsStillOwned(listViewTokenBeforeHover)))
        { CancelListViewCaptureIfOwned(listViewTokenBeforeHover); return; }
        if (linkBeforeHover is null && _activeActivatableControl is not null && _interactionGeneration != interactionBeforeEnsure) return;
        if (linkBeforeHover is { } linkBeforeEnsure && !IsCurrentLinkCapture(linkBeforeEnsure))
        {
            CancelLinkCaptureIfOwned(linkBeforeEnsure);
            return;
        }
        _pointerInside = false;
        if (linkBeforeHover is { } clearHoverOperation)
        {
            if (!ClearHoverForLink(clearHoverOperation))
            {
                CancelLinkCaptureIfOwned(clearHoverOperation);
                return;
            }
        }
        else
        {
            Control? hoverCapture = _activeControl;
            InputOwner hoverOwner = _inputOwner;
            long hoverInput = _inputRevision, hoverFocus = _keyboardFocusRevision, hoverInteraction = _interactionGeneration;
            ToggleCapture? hoverToggleCapture = _activeToggleButton is { } hoverToggle ? CurrentToggleCapture(hoverToggle) : null;
            bool HoverCurrent() => !_disposed && _activeToggleCaptureId == toggleCaptureIdBeforeEnsure &&
                _inputOwner == hoverOwner && _inputRevision == hoverInput && _keyboardFocusRevision == hoverFocus &&
                _interactionGeneration == hoverInteraction && ReferenceEquals(_activeControl, hoverCapture) &&
                (hoverToggleCapture is not { } toggleCapture || IsCurrentToggleCapture(toggleCapture));
            if (!ClearHoverForToggle(HoverCurrent)) { RetireFailedToggleGesture(hoverToggleCapture); return; }
        }
        if (_activeToggleCaptureId != toggleCaptureIdBeforeEnsure) return;
        if (linkBeforeHover is { } linkAfterHover && !IsCurrentLinkCapture(linkAfterHover))
        {
            CancelLinkCaptureIfOwned(linkAfterHover);
            return;
        }
        if (listViewBeforeEnsure is { } currentListViewToken &&
            (!IsSameActiveListViewCapture(currentListViewToken) || !IsStillOwned(currentListViewToken)))
        { CancelListViewCaptureIfOwned(currentListViewToken); return; }
        if (_inputOwner == InputOwner.Mouse && _activeControl is not null)
        {
            if (_activeButton is { } button && _controls.Contains(button, ReferenceEqualityComparer.Instance))
                SetPressed(button, pressed: false);
            if (linkBeforeHover is { } linkSnapshot && IsCurrentLinkCapture(linkSnapshot))
                linkSnapshot.Action.SetPressed(pressed: false);
            if (_activeCheckBox is { } checkBox && _controls.Contains(checkBox, ReferenceEqualityComparer.Instance))
                checkBox.SetPressed(pressed: false);
            if (_activeToggleButton is { } toggle && _controls.Contains(toggle, ReferenceEqualityComparer.Instance))
            {
                ToggleCapture toggleCapture = CurrentToggleCapture(toggle);
                toggle.SetPressed(pressed: false);
                if (!IsCurrentToggleCapture(toggleCapture)) { CancelToggleCaptureIfOwned(toggleCapture); return; }
            }
            if (_activeRadioButton is { } radio && _controls.Contains(radio, ReferenceEqualityComparer.Instance))
                radio.SetPressed(pressed: false);
            if (listViewBeforeEnsure is { } rowToken && IsStillOwned(rowToken))
            {
                bool previousMutation = _stateMutation; _stateMutation = true;
                try { rowToken.Row.SetPressed(false); }
                finally { _stateMutation = previousMutation; }
                if (!IsStillOwned(rowToken)) CancelListViewCaptureIfOwned(rowToken);
            }
        }
    }

    internal void PointerReleased(double x, double y, bool shift = false, bool control = false, bool alt = false, bool super = false)
    {
        VerifyOwnerThread(); ThrowIfDisposed();
        if (shift || control || alt || super) InvalidateTextWordClickCandidate();
        TextWordClickPress? textWordPressAtRelease = _textWordClickPress;
        _textWordClickPress = null;
        bool textWordPressSourceCurrent = textWordPressAtRelease is { } textPress &&
            ReferenceEquals(_activeControl, textPress.Owner) && _inputOwner == InputOwner.Mouse &&
            _activeAttachmentVersion == textPress.Attachment && _inputRevision == textPress.InputRevision &&
            _interactionGeneration == textPress.InteractionGeneration && _keyboardFocusRevision == textPress.FocusRevision &&
            GetTextControlInputRevision(textPress.Owner) == textPress.ControlInputRevision &&
            GetTextControlRevision(textPress.Owner) == textPress.TextRevision;
        if (PickerPointerTargetObserved is { } pickerPointerTargetObserved)
        {
            EnsureCurrent();
            pickerPointerTargetObserved(double.IsFinite(x) && double.IsFinite(y) ? HitTest(x, y) : null, true);
        }
        if (_editorScrollCapture is { } editorScrollCapture)
        {
            ReleaseEditorScrollCapture(editorScrollCapture.Editor, x, y);
            return;
        }
        if (_activeControl is TextEditor && _inputOwner == InputOwner.Mouse)
            _activeEditorSelectionGestureGeneration = 0;
        if (_tabReorderPress is { } reorderPress)
        {
            EnsureCurrent();
            if (!IsOriginalTabReorderCapture(reorderPress)) { RetireStaleTabReorderPress(reorderPress); return; }
            if (!IsCurrentTabReorderPress(reorderPress)) { CancelInput(reconciliation: true); return; }
            if (Math.Max(Math.Abs(x - reorderPress.PressX), Math.Abs(y - reorderPress.PressY)) > 4 && !reorderPress.Dragged)
            {
                reorderPress.Dragged = true;
                reorderPress.Header.Release(activate: false);
                if (!IsOriginalTabReorderCapture(reorderPress)) { RetireStaleTabReorderPress(reorderPress); return; }
            }
            if (reorderPress.Dragged)
            {
                CompleteTabReorderPress(reorderPress, x, y);
                return;
            }
            _tabReorderPress = null;
        }
        DomainUpDownSpinnerPress? domainPressBeforeEnsure = _activeDomainUpDownSpinnerPress;
        if (_activeGridPointerPress is { } gridPress)
        {
            DataGrid gridCapture = gridPress.Grid;
            Control gridEditor = gridPress.Target;
            EnsureCurrent();
            if (!ReferenceEquals(_activeGridPointerPress, gridPress)) return;
            if (!IsCurrentGridPointerPress(gridPress) ||
                !IsPlacementHit(gridEditor, x, y) ||
                !ReferenceEquals(HitTest(x, y), gridEditor) || Math.Abs(x - gridPress.X) > 8 ||
                Math.Abs(y - gridPress.Y) > 8 || gridPress.Dragged)
            { CancelGridPointerCapture(gridPress); return; }
            _activeGridPointerPress = null;
            _activeControl = null; _activeAttachmentVersion = 0;
            SetInputOwner(InputOwner.None);
            _releaseContentPointerCapture?.Invoke();
            if (_disposed || !IsCurrentReleasedGridPointerPress(gridPress) ||
                Math.Abs(x - gridPress.X) > 8 || Math.Abs(y - gridPress.Y) > 8 ||
                !ReferenceEquals(HitTest(x, y), gridEditor))
            { return; }
            int gridRow = gridPress.Row, gridColumn = gridPress.Column;
            bool capturedHadGridFocus = gridPress.HadGridFocus;
            DisableRevisionStamp? capturedDisableStamp = gridPress.DisableStamp;
            DisableRevisionStamp capturedOwnerDisableStamp = gridPress.OwnerDisableStamp;
            long capturedFocus = gridPress.FocusRevision, capturedInput = gridPress.InputRevision;
            long capturedInteraction = gridPress.InteractionGeneration, capturedAttachment = gridPress.Attachment;
            long capturedRowGeneration = gridPress.RowGeneration, capturedLockGeneration = gridPress.LockGeneration;
            double pressX = gridPress.X, pressY = gridPress.Y;
            bool sameClick = gridPress.PreviousClick is { } priorClick &&
                IsCurrentGridClickCandidate(priorClick, gridCapture, gridEditor, gridRow, gridColumn,
                    gridPress.RowIdentity, capturedRowGeneration, capturedLockGeneration, capturedAttachment, x, y);
            bool wasPending = gridCapture.HasPendingEdit, sameSelectedCell = gridCapture.IsSelectedEditor(gridEditor);
            long actionEditGeneration = gridCapture.EditGeneration;
            long actionRowIdentity = gridCapture.GetCellRowIdentity(gridRow);
            string? actionDraftText = gridCapture.PendingDraftText;
            Control? pendingSource = wasPending ? gridCapture.SelectedEditor : null;
            long pendingSourceAttachment = pendingSource?.AttachmentVersion ?? 0;
            long pendingSourceRowIdentity = 0;
            int pendingSourceColumn = -1;
            if (pendingSource is not null && gridCapture.OwnsEditor(pendingSource, out int pendingRow, out int pendingColumn))
            {
                pendingSourceRowIdentity = gridCapture.GetCellRowIdentity(pendingRow);
                pendingSourceColumn = pendingColumn;
            }
            else pendingSource = null;
            long destinationAttachment = gridEditor.AttachmentVersion;
            long focusRevision = _keyboardFocusRevision, inputRevision = _inputRevision, interaction = _interactionGeneration;
            bool CurrentPointerTarget()
            {
                if (gridCapture.IsExpectedCellClickTarget(gridEditor, actionRowIdentity, gridColumn,
                    capturedRowGeneration, destinationAttachment) && ReferenceEquals(HitTest(x, y), gridEditor)) return true;
                Control? current = gridCapture.GetFocusCellTarget(gridRow, gridColumn);
                if (current is null || !ReferenceEquals(HitTest(x, y), current)) return false;
                if (!wasPending && sameClick)
                    return gridCapture.IsExpectedDraftHandoff(gridEditor, actionRowIdentity, gridColumn, actionEditGeneration);
                return wasPending && gridCapture.CommitOnCellClick && pendingSource is not null &&
                    gridCapture.IsExpectedCommittedDraftHandoff(pendingSource, pendingSourceRowIdentity, pendingSourceColumn,
                        actionEditGeneration, actionDraftText, pendingSourceAttachment) &&
                    (sameSelectedCell || gridCapture.IsExpectedCellClickTarget(gridEditor, actionRowIdentity, gridColumn,
                        capturedRowGeneration, destinationAttachment));
            }
            bool consumedCompletedGridFocusHandoff = false;
            bool ExpectedPointerFocusHandoff() => capturedHadGridFocus && _keyboardFocused && _focusedControl is null &&
                (sameClick && !wasPending && sameSelectedCell &&
                    gridCapture.IsExpectedDraftHandoff(gridEditor, actionRowIdentity, gridColumn, actionEditGeneration) ||
                 wasPending && gridCapture.CommitOnCellClick && pendingSource is not null &&
                    _keyboardFocusRevision == focusRevision && _inputRevision == inputRevision && _interactionGeneration == interaction &&
                    gridCapture.IsExpectedCommittedDraftHandoff(pendingSource, pendingSourceRowIdentity, pendingSourceColumn,
                        actionEditGeneration, actionDraftText, pendingSourceAttachment));
            bool ExpectedCommittedClickFocusRepair() => capturedHadGridFocus && wasPending && gridCapture.CommitOnCellClick &&
                _keyboardFocused && _interactionGeneration == interaction &&
                ReferenceEquals(_focusedControl, gridEditor) && _focusedAttachmentVersion == destinationAttachment &&
                gridCapture.IsSelectedEditor(gridEditor) &&
                gridCapture.IsExpectedCellClickTarget(gridEditor, actionRowIdentity, gridColumn,
                    capturedRowGeneration, destinationAttachment) &&
                (_keyboardFocusRevision == unchecked(focusRevision + 1) && _inputRevision == unchecked(inputRevision + 1) &&
                    (consumedCompletedGridFocusHandoff || (consumedCompletedGridFocusHandoff =
                        pendingSource is not null && gridCapture.ConsumeCompletedDraftFocusHandoff(pendingSource, gridEditor,
                            pendingSourceAttachment, destinationAttachment, actionRowIdentity, gridColumn,
                            capturedRowGeneration, actionEditGeneration + 1))));
            bool ContinuationCurrent() => !_disposed && !gridCapture.IsDisposed && IsEnabled(gridCapture) &&
                capturedOwnerDisableStamp.IsCurrent && IsInRoot(gridCapture) &&
                ((_keyboardFocusRevision == focusRevision && _inputRevision == inputRevision && _interactionGeneration == interaction &&
                  (gridCapture.OwnsEditor(gridEditor, out _, out _) ? gridEditor.AttachmentVersion == capturedAttachment : true)) ||
                 ExpectedPointerFocusHandoff() || ExpectedCommittedClickFocusRepair()) && CurrentPointerTarget();
            if (wasPending && !sameSelectedCell &&
                (!capturedHadGridFocus || !gridCapture.CommitOnCellClick))
            {
                if (gridCapture.SelectedEditor is { } restore && SetFocusedControl(restore, NumericFocusDisposition.Preserve))
                    RevealFocusedControl(restore, restore.AttachmentVersion, requireFocused: true);
                return;
            }
            try
            {
                gridCapture.PointerSelect(gridEditor, sameClick, ContinuationCurrent);
                EnsureCurrent();
                if (!ContinuationCurrent() || wasPending && gridCapture.HasPendingEdit && !sameSelectedCell)
                { return; }
                if (gridCapture.SelectedEditor is { } target)
                {
                    if (!SetFocusedControl(target, NumericFocusDisposition.Preserve)) return;
                    RevealFocusedControl(target, target.AttachmentVersion, requireFocused: true);
                    if (!_disposed && ReferenceEquals(_focusedControl, target))
                    {
                        EnsureCurrent();
                        if (!_disposed) RefreshFocusStates();
                    }
                }
                Control? currentCellTarget = gridCapture.GetFocusCellTarget(gridRow, gridColumn);
                if (_disposed || gridCapture.IsDisposed || !capturedOwnerDisableStamp.IsCurrent ||
                    !IsEnabled(gridCapture) || !IsInRoot(gridCapture) || currentCellTarget is null ||
                    !ReferenceEquals(_focusedControl, currentCellTarget) || !IsFocusedCurrent(currentCellTarget) ||
                    !CurrentPointerTarget())
                { return; }
                if (gridCapture.OwnsEditor(gridEditor, out int selectedRow, out int selectedColumn) &&
                    !gridCapture.IsCellReadOnly(selectedRow, selectedColumn) &&
                    capturedDisableStamp is { IsCurrent: true } candidateDisableStamp &&
                    gridCapture.RowGeneration == capturedRowGeneration &&
                    gridCapture.GetCellRowIdentity(selectedRow) == gridPress.RowIdentity && selectedColumn == gridColumn &&
                    _gridPrimaryPressGeneration == gridPress.PressSequence && _activeGridPointerPress is null &&
                    _gridClickCandidate is null)
                {
                    _gridClickCandidate = new(gridCapture, gridEditor, gridPress.RowIdentity, gridColumn,
                        capturedRowGeneration, capturedLockGeneration, capturedAttachment, candidateDisableStamp,
                        capturedOwnerDisableStamp, _inputRevision, _keyboardFocusRevision, _interactionGeneration,
                        Stopwatch.GetTimestamp(), x, y);
                }
                _changed();
                return;
            }
            finally
            {
                gridCapture.ClearCompletedDraftFocusHandoff();
            }
        }
        if (_hostedPointerTarget is { } hostedPointer)
        {
            long gesture = _hostedPointerGeneration;
            try { EnsureCurrentForHostedPointer(); }
            catch (Exception error) { ThrowAfterHostedPointerCancellation(hostedPointer, gesture, error); }
            if (!IsHostedPointerGesture(hostedPointer, gesture)) return;
            if (!IsCurrentHostedPointerTarget()) { CancelInput(reconciliation: true); return; }
            Control hostedControl = _hostedPointerControl!;
            LogicalBounds bounds = GetContentBounds(hostedControl);
            _hostedPointerTarget = null;
            _hostedPointerControl = null;
            _hostedPointerAttachment = 0;
            _hostedPointerGeneration = unchecked(_hostedPointerGeneration + 1);
            _activeControl = null;
            _activeAttachmentVersion = 0;
            SetInputOwner(InputOwner.None);
            Exception? failure = null;
            try { _releaseContentPointerCapture?.Invoke(); } catch (Exception error) { failure = error; }
            try { hostedPointer.RaisePointerReleased(x - bounds.X, y - bounds.Y); }
            catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
            if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            return;
        }
        TabHeaderGesture? tabHeaderGestureAtRelease = _activeTabHeaderGesture;
        NumericRepeatPress? numericPressAtRelease = _numericRepeatPress ?? _retiredNumericRepeatPress;
        bool originalNumericCaptureAtRelease = numericPressAtRelease is not null && IsOriginalNumericCapture(numericPressAtRelease);
        bool cancelledOriginalPressWithoutCapture = numericPressAtRelease is { CancelledForPress: true } &&
            _inputOwner == InputOwner.None && _activeControl is null && _activeButton is null && _activeNumericCapture is null;
        bool suppressNumericReleaseActivation = numericPressAtRelease is not null &&
            (numericPressAtRelease.AttemptStarted || numericPressAtRelease.CancelledForPress) &&
            (originalNumericCaptureAtRelease || cancelledOriginalPressWithoutCapture);
        bool listCheckClickAdmitted = false;
        bool treeCheckClickAdmitted = false;
        long armedPointerSelectionToken = 0;
        ListBox? armedPointerSelectionOwner = null;
        RetireNumericRepeatPress(numericPressAtRelease);
        _retiredNumericRepeatPress = null;
        if (_dragDrop?.HasInputOperation == true)
        {
            long dragSession = _dragDrop.SessionId;
            try { EnsureCurrent(); }
            catch (Exception error) { _dragDrop.FailInputOperation(dragSession, error); throw; }
            _dragDrop.PointerReleasedForSession(dragSession, x, y);
            return;
        }
        if (_activeTabHeaderStripCapture is { } tabStripRelease)
        {
            if (!IsCurrentTabHeaderStripCapture(tabStripRelease))
            { if (ReferenceEquals(_activeTabHeaderStripCapture, tabStripRelease)) CancelInput(reconciliation: true); return; }
            _inputRevision = unchecked(_inputRevision + 1);
            TabHeaderStripCapture reserved = tabStripRelease with { InputRevision = _inputRevision };
            if (!ReferenceEquals(_activeTabHeaderStripCapture, tabStripRelease)) return;
            _activeTabHeaderStripCapture = reserved;
            try { EnsureCurrent(); }
            catch (ObjectDisposedException) when (_disposed) { return; }
            if (!ReferenceEquals(_activeTabHeaderStripCapture, reserved)) return;
            if (!IsCurrentTabHeaderStripCapture(reserved))
            { if (ReferenceEquals(_activeTabHeaderStripCapture, reserved)) CancelInput(reconciliation: true); return; }
            ReleaseTabHeaderStripCapture(reserved, x, y);
            return;
        }
        CalendarButtonSnapshot? calendarSnapshotBeforeEnsure = _activeCalendarSnapshot;
        ListViewCaptureToken? listViewBeforeEnsure = CurrentListViewCaptureToken();
        ListViewScrollCaptureToken? listViewScrollBeforeEnsure = CurrentListViewScrollCaptureToken();
        ListBox? listCheckOwnerBeforeEnsure = _activeListCapture;
        ListItem? listCheckItemBeforeEnsure = _activeListCaptureItem;
        Button? listCheckRowBeforeEnsure = _activeListCaptureRow;
        bool listCheckUnmodifiedBeforeEnsure = _activeListCaptureUnmodified;
        bool listCheckDraggedBeforeEnsure = _activeListCaptureDragged;
        long listCheckRevisionBeforeEnsure = _activeListCaptureRevision;
        long listCheckOwnerAttachmentBeforeEnsure = _activeListCaptureAttachment;
        long listCheckRowAttachmentBeforeEnsure = _activeListCaptureRowAttachment;
        ListItem[] listCheckSelectionBeforeEnsure = _activeListCaptureSelection;
        ListItem? listCheckAnchorBeforeEnsure = _activeListCaptureAnchor;
        TypeAheadEligibilitySnapshot? listCheckEligibilityBeforeSelection = null;
        bool listCheckShiftBeforeEnsure = _activeListCaptureShift, listCheckControlBeforeEnsure = _activeListCaptureControl;
        bool listCheckModeBeforeEnsure = _activeListCaptureCheckBoxes;
        bool listCheckValueBeforeEnsure = _activeListCaptureChecked;
        bool listCheckToggleIntentBeforeEnsure = _activeListToggleIntent;
        TreeView? treeCheckOwnerBeforeEnsure = _activeTreeCapture;
        TreeNode? treeCheckNodeBeforeEnsure = _activeTreeCaptureNode;
        Button? treeCheckRowBeforeEnsure = _activeTreeCaptureRow;
        long treeCheckRevisionBeforeEnsure = _activeTreeCaptureRevision;
        long treeCheckOwnerAttachmentBeforeEnsure = _activeTreeCaptureAttachment;
        long treeCheckRowAttachmentBeforeEnsure = _activeTreeCaptureRowAttachment;
        TreeNode? treeCheckSelectionBeforeEnsure = _activeTreeCaptureSelection;
        bool treeCheckModeBeforeEnsure = _activeTreeCaptureCheckBoxes;
        bool treeCheckValueBeforeEnsure = _activeTreeCaptureChecked;
        bool treeCheckToggleIntentBeforeEnsure = _activeTreeToggleIntent;
        ToolBarStamp? toolbarReleaseStamp = _activeToolBarStamp;
        DisableRevisionStamp? disableStampBeforeEnsure = _activeDisableRevisionStamp;
        Slider? sliderBeforeEnsure = _activeSlider;
        long sliderRevisionBeforeEnsure = _activeSliderInputRevision;
        long sliderInputReceiptBeforeEnsure = _activeSliderInputReceipt;
        long sliderFocusRevisionBeforeEnsure = _activeSliderFocusRevision;
        long sliderInteractionBeforeEnsure = _activeSliderInteractionGeneration;
        long sliderAttachmentBeforeEnsure = _activeAttachmentVersion;
        Control? toolbarReleaseFocus = _focusedControl;
        long toolbarReleaseFocusAttachment = toolbarReleaseFocus?.AttachmentVersion ?? 0;
        long toolbarReleaseFocusRevision = _keyboardFocusRevision;
        long toolbarReleaseInputRevision = _inputRevision;
        long toolbarReleaseInteraction = _interactionGeneration;
        InputOwner toolbarReleaseInputOwner = _inputOwner;
        ListViewHeaderClickCapture? headerClickBeforeEnsure = _activeListViewHeaderClickCapture;
        ListViewHeaderClickCapture? reservedHeaderClick = null;
        if (headerClickBeforeEnsure is { } originalHeaderClick)
        {
            if (!IsCurrentListViewHeaderClick(originalHeaderClick, requireCurrentGeometry: false)) { RetireListViewHeaderClick(originalHeaderClick); return; }
            _inputRevision = unchecked(_inputRevision + 1);
            reservedHeaderClick = originalHeaderClick with { InputRevision = _inputRevision };
            _activeListViewHeaderClickCapture = reservedHeaderClick;
        }
        ListViewResizeCapture? resizeOperationBeforeEnsure = _activeListViewResizeCapture;
        ListViewResizeCapture? reservedResizeOperation = null;
        if (resizeOperationBeforeEnsure is { } originalResizeOperation)
        {
            if (!IsCurrentListViewResizeCapture(originalResizeOperation, requireCurrentGeometry: false))
            { RetireListViewResizeCapture(originalResizeOperation); return; }
            _inputRevision = unchecked(_inputRevision + 1);
            reservedResizeOperation = originalResizeOperation with { InputRevision = _inputRevision };
            _activeListViewResizeCapture = reservedResizeOperation;
        }
        LinkCaptureSnapshot? linkBeforeEnsure = CaptureLinkOperation(InputOwner.Mouse);
        long toggleCaptureIdBeforeEnsure = _activeToggleCaptureId;
        long interactionBeforeEnsure = _interactionGeneration;
        Button? registeredHeader = _activeButton is { } menuButton && IsMenuBarHeaderControl(menuButton) ? menuButton : null;
        if (registeredHeader is not null && _inputOwner != InputOwner.Mouse) return;
        MenuInputState menuState = _activeMenuBarCaptureState;
        if (registeredHeader is not null && !IsMenuInputStateCurrent(menuState)) return;
        EnsureCurrent();
        if (!ReferenceEquals(_activeDomainUpDownSpinnerPress, domainPressBeforeEnsure)) return;
        if (listCheckOwnerBeforeEnsure is { } initialListOwner && !initialListOwner.IsDisposed &&
            initialListOwner.GetTypeAheadEligibility?.Invoke(initialListOwner) is { } capturedListEligibility)
            listCheckEligibilityBeforeSelection = capturedListEligibility.Snapshot;
        if (reservedHeaderClick is { } headerClick)
        {
            if (!ReferenceEquals(_activeListViewHeaderClickCapture, headerClick)) return;
            SetPointer(x, y);
            if (!SetHoverAtForToggle(x, y, () => IsCurrentListViewHeaderClick(headerClick, requireCurrentGeometry: false)) ||
                !ReferenceEquals(_activeListViewHeaderClickCapture, headerClick))
            { RetireListViewHeaderClick(headerClick); return; }
            EnsureCurrent();
            if (!ReferenceEquals(_activeListViewHeaderClickCapture, headerClick)) return;
            if (!IsCurrentListViewHeaderClick(headerClick) || !ReferenceEquals(HitTest(x, y), headerClick.Admission.Header) ||
                !TryCaptureListViewResizeGeometry(headerClick.Admission.Header, out ListViewResizeGeometry releaseGeometry) ||
                releaseGeometry != headerClick.Admission.Geometry ||
                !TryGetListViewColumnAt(headerClick.Admission.Header, x, y, headerClick.Admission.Widths, releaseGeometry, out int releaseColumn) ||
                releaseColumn != headerClick.Column)
            { RetireListViewHeaderClick(headerClick); return; }
            _activeListViewHeaderClickCapture = null;
            SetInputOwner(InputOwner.None);
            headerClick.Admission.View.RaiseColumnClicked(headerClick.Column);
            return;
        }
        if (reservedResizeOperation is { } resizeBeforeRelease)
        {
            if (!ReferenceEquals(_activeListViewResizeCapture, resizeBeforeRelease)) return;
            if (!IsCurrentListViewResizeCapture(resizeBeforeRelease))
            { RetireListViewResizeCapture(resizeBeforeRelease); return; }
            bool widthChanged = TryPublishListViewResizeWidth(resizeBeforeRelease, x, out _);
            resizeBeforeRelease.View.EndColumnResize(resizeBeforeRelease.Operation);
            _activeListViewResizeCapture = null;
            if (_inputOwner == InputOwner.Mouse) SetInputOwner(InputOwner.None);
            if (widthChanged && !resizeBeforeRelease.View.IsDisposed) resizeBeforeRelease.View.NotifyColumnWidthChanged();
            return;
        }
        if (_activeToggleCaptureId != toggleCaptureIdBeforeEnsure) return;
        if (sliderBeforeEnsure is not null && (!ReferenceEquals(_activeSlider, sliderBeforeEnsure) ||
            !ReferenceEquals(_activeControl, sliderBeforeEnsure) || _inputOwner != InputOwner.Mouse ||
            _activeSliderInputRevision != sliderRevisionBeforeEnsure || _activeSliderInputReceipt != toolbarReleaseInputRevision ||
            sliderInputReceiptBeforeEnsure != toolbarReleaseInputRevision || _activeSliderFocusRevision != toolbarReleaseFocusRevision ||
            sliderFocusRevisionBeforeEnsure != toolbarReleaseFocusRevision || _activeSliderInteractionGeneration != toolbarReleaseInteraction ||
            sliderInteractionBeforeEnsure != toolbarReleaseInteraction || sliderBeforeEnsure.InputRevision != sliderRevisionBeforeEnsure ||
            !IsCurrent(sliderBeforeEnsure, sliderAttachmentBeforeEnsure)))
        {
            CancelSliderCaptureIfOwned(sliderBeforeEnsure, sliderInteractionBeforeEnsure, sliderInputReceiptBeforeEnsure, sliderFocusRevisionBeforeEnsure);
            return;
        }
        if (calendarSnapshotBeforeEnsure is { } calendarPress &&
            (!Nullable.Equals(_activeCalendarSnapshot, calendarSnapshotBeforeEnsure) || !IsCurrentCalendarButtonMapping(calendarPress)))
        { if (Nullable.Equals(_activeCalendarSnapshot, calendarSnapshotBeforeEnsure)) CancelInput(reconciliation: true); return; }
        if (_inputOwner != InputOwner.None && disableStampBeforeEnsure is { IsCurrent: false })
        {
            if (Nullable.Equals(_activeDisableRevisionStamp, disableStampBeforeEnsure)) CancelInput(reconciliation: true);
            return;
        }
        if (listViewBeforeEnsure is { } listViewTokenBeforeEnsure &&
            (!IsSameActiveListViewCapture(listViewTokenBeforeEnsure) || !IsStillOwned(listViewTokenBeforeEnsure)))
        { CancelListViewCaptureIfOwned(listViewTokenBeforeEnsure); return; }
        if (listViewScrollBeforeEnsure is { } scrollTokenBeforeEnsure &&
            (!IsSameActiveListViewScrollCapture(scrollTokenBeforeEnsure) || !IsStillOwned(scrollTokenBeforeEnsure)))
        { CancelListViewScrollCaptureIfOwned(scrollTokenBeforeEnsure); return; }
        if (toolbarReleaseStamp is { } originalToolbarRelease)
        {
            if (!IsSameActiveToolBarStamp(originalToolbarRelease)) return;
            if (toolbarReleaseInputOwner != InputOwner.Mouse) return;
            bool sourceReleaseCurrent = ReferenceEquals(_focusedControl, toolbarReleaseFocus) &&
                (toolbarReleaseFocus is null || !toolbarReleaseFocus.IsDisposed && toolbarReleaseFocus.AttachmentVersion == toolbarReleaseFocusAttachment) &&
                _keyboardFocusRevision == toolbarReleaseFocusRevision && _inputRevision == toolbarReleaseInputRevision &&
                _interactionGeneration == toolbarReleaseInteraction && _inputOwner == toolbarReleaseInputOwner;
            if (!sourceReleaseCurrent || !IsCurrentToolBarCapture(originalToolbarRelease))
            { if (IsSameActiveToolBarStamp(originalToolbarRelease)) CancelToolBarCapture(originalToolbarRelease, reconciliation: true); return; }
        }
        else if (_activeToolBarStamp is not null) return;
        if (linkBeforeEnsure is null && _activeActivatableControl is not null && _interactionGeneration != interactionBeforeEnsure) return;
        if (linkBeforeEnsure is { } linkSnapshotBeforeRelease && !IsCurrentLinkCapture(linkSnapshotBeforeRelease))
        {
            CancelLinkCaptureIfOwned(linkSnapshotBeforeRelease);
            return;
        }
        if (registeredHeader is not null && (!ReferenceEquals(_activeButton, registeredHeader) ||
            _activeMenuBarRegistrationId != _menuBarRegistrationId || _activeMenuBarOperationSerial != menuState.OperationSerial ||
            !IsMenuInputStateCurrent(menuState))) return;
        if (_inputOwner == InputOwner.Mouse)
        {
            bool advanceLinkInput = linkBeforeEnsure is { } currentLink && IsCurrentLinkCapture(currentLink);
            _inputRevision++;
            if (sliderBeforeEnsure is not null)
            {
                if (!ReferenceEquals(_activeSlider, sliderBeforeEnsure) || !ReferenceEquals(_activeControl, sliderBeforeEnsure) ||
                    _activeSliderInputRevision != sliderRevisionBeforeEnsure || _activeSliderInputReceipt != toolbarReleaseInputRevision ||
                    _activeSliderFocusRevision != toolbarReleaseFocusRevision || _activeSliderInteractionGeneration != toolbarReleaseInteraction ||
                    _interactionGeneration != sliderInteractionBeforeEnsure || _keyboardFocusRevision != sliderFocusRevisionBeforeEnsure ||
                    sliderBeforeEnsure.InputRevision != sliderRevisionBeforeEnsure || !IsCurrent(sliderBeforeEnsure, sliderAttachmentBeforeEnsure))
                {
                    CancelSliderCaptureIfOwned(sliderBeforeEnsure, sliderInteractionBeforeEnsure, sliderInputReceiptBeforeEnsure, sliderFocusRevisionBeforeEnsure);
                    return;
                }
                _activeSliderInputReceipt = _inputRevision;
            }
            if (toggleCaptureIdBeforeEnsure != 0)
            {
                if (_activeToggleButton is not { } releasedToggle || _activeToggleCaptureId != toggleCaptureIdBeforeEnsure ||
                    !ReferenceEquals(_activeControl, releasedToggle) || _activeToggleInputRevision != toolbarReleaseInputRevision ||
                    _activeToggleFocusRevision != _keyboardFocusRevision || _activeToggleInteractionGeneration != _interactionGeneration)
                    return;
                _activeToggleInputRevision = _inputRevision;
            }
            if (listViewBeforeEnsure is { } listViewToken &&
                IsSameActiveListViewCapture(listViewToken) && _interactionGeneration == listViewToken.InteractionGeneration &&
                _inputRevision == unchecked(listViewToken.InputRevision + 1))
            {
                _activeListViewCaptureInputRevision = _inputRevision;
                listViewBeforeEnsure = listViewToken with { InputRevision = _inputRevision };
            }
            else if (listViewBeforeEnsure is not null) return;
            if (listViewScrollBeforeEnsure is { } scrollToken &&
                IsSameActiveListViewScrollCapture(scrollToken) && _interactionGeneration == scrollToken.InteractionGeneration &&
                _inputRevision == unchecked(scrollToken.InputRevision + 1))
            {
                _activeListViewScrollCaptureInputRevision = _inputRevision;
                listViewScrollBeforeEnsure = scrollToken with { InputRevision = _inputRevision };
            }
            else if (listViewScrollBeforeEnsure is not null) return;
            if (toolbarReleaseStamp is { } releasedToolbar && IsSameActiveToolBarStamp(releasedToolbar) &&
                _activeToolBarStamp is { } activeToolbar && activeToolbar.ActiveInputRevision == toolbarReleaseInputRevision)
                _activeToolBarStamp = activeToolbar with { ActiveInputRevision = _inputRevision };
            if (advanceLinkInput && linkBeforeEnsure is { } originalLinkSnapshot &&
                _activeLinkInputRevision == originalLinkSnapshot.InputRevision)
            {
                _activeLinkInputRevision = _inputRevision;
                linkBeforeEnsure = originalLinkSnapshot with { InputRevision = _inputRevision };
            }
        }
        if (registeredHeader is not null)
        {
            menuState = menuState with { InputRevision = unchecked(menuState.InputRevision + 1) };
            _activeMenuBarCaptureState = menuState;
        }
        SetPointer(x, y);
        if (registeredHeader is not null)
        {
            if (!SetHoverAtForMenu(x, y, menuState) || !IsMenuInputStateCurrent(menuState)) return;
            ReleaseMenuBarHeaderCapture(registeredHeader, x, y, menuState);
            return;
        }
        if (linkBeforeEnsure is { } releaseHoverOperation)
        {
            if (!SetHoverAtForLink(releaseHoverOperation, x, y))
            {
                CancelLinkCaptureIfOwned(releaseHoverOperation);
                return;
            }
        }
        else
        {
            Control? hoverCapture = _activeControl;
            long hoverInput = _inputRevision, hoverFocus = _keyboardFocusRevision, hoverInteraction = _interactionGeneration;
            ToggleCapture? hoverToggleCapture = _activeToggleButton is { } hoverToggle ? CurrentToggleCapture(hoverToggle) : null;
            bool HoverCurrent() => !_disposed && _activeToggleCaptureId == toggleCaptureIdBeforeEnsure &&
                _inputOwner == toolbarReleaseInputOwner && _inputRevision == hoverInput && _keyboardFocusRevision == hoverFocus &&
                _interactionGeneration == hoverInteraction && ReferenceEquals(_activeControl, hoverCapture) &&
                (hoverToggleCapture is not { } toggleCapture || IsCurrentToggleCapture(toggleCapture));
            if (!SetHoverAtForToggle(x, y, HoverCurrent)) { RetireFailedToggleGesture(hoverToggleCapture); return; }
        }
        if (linkBeforeEnsure is { } linkAfterHover && !IsCurrentLinkCapture(linkAfterHover))
        {
            CancelLinkCaptureIfOwned(linkAfterHover);
            return;
        }
        if (listViewScrollBeforeEnsure is { } currentScrollToken &&
            (!IsSameActiveListViewScrollCapture(currentScrollToken) || !IsStillOwned(currentScrollToken)))
        { CancelListViewScrollCaptureIfOwned(currentScrollToken); return; }
        if (toolbarReleaseStamp is null && _activeToolBarStamp is not null) return;
        if (toolbarReleaseStamp is { } afterHoverStamp &&
            (!IsCurrentToolBarCapture(afterHoverStamp) || _inputRevision != unchecked(toolbarReleaseInputRevision + 1)))
        { if (IsSameActiveToolBarStamp(afterHoverStamp)) CancelToolBarCapture(afterHoverStamp, reconciliation: true); return; }
        if (_inputOwner == InputOwner.Mouse && (!IsCurrentActiveNumericCapture() || !IsCurrentActiveComboCapture()))
        {
            CancelInput(reconciliation: true);
            return;
        }
        if (_inputOwner != InputOwner.Mouse || _activeControl is not { } active) return;
        if (active is ListViewRow releasedListViewRow)
        {
            ListViewCaptureToken? captured = CurrentListViewCaptureToken();
            if (captured is not { } token || listViewBeforeEnsure is not { } originalToken ||
                token != originalToken || !IsSameActiveListViewCapture(token) || !ReferenceEquals(token.Row, releasedListViewRow)) return;
            bool activateRow = disableStampBeforeEnsure?.IsCurrent == true && IsStillOwned(token) && IsPlacementHit(releasedListViewRow, x, y) &&
                ReferenceEquals(HitTest(x, y), releasedListViewRow);
            long interaction = _interactionGeneration, focusRevision = _keyboardFocusRevision, inputRevision = _inputRevision;
            ClearActiveListViewCapture(); _activeControl = null; _activeAttachmentVersion = 0; SetInputOwner(InputOwner.None);
            long releaseInteraction = unchecked(interaction + 1);
            if (!releasedListViewRow.IsDisposed && releasedListViewRow.AttachmentVersion == token.RowAttachment) releasedListViewRow.SetPressed(false);
            bool ReleaseCleanupCurrent() => IsRetiredListViewPathCleanupCurrent(token, inputRevision, focusRevision, releaseInteraction);
            if (ReleaseCleanupCurrent()) SetActivePathForListView(null, ReleaseCleanupCurrent);
            bool ActivationCurrent() => disableStampBeforeEnsure?.IsCurrent == true && activateRow && IsRetiredListViewPathCurrent(token, inputRevision, focusRevision, releaseInteraction) &&
                token.View.Owns(token.Item);
            if (!ActivationCurrent()) return;
            try { EnsureCurrent(); }
            catch (ObjectDisposedException) when (_disposed) { return; }
            if (_disposed || !ActivationCurrent() || _modelDirty ||
                !IsPlacementHit(releasedListViewRow, x, y) || !ReferenceEquals(HitTest(x, y), releasedListViewRow)) return;
            ListViewCheckAdmission? checkAdmission = token.CheckAdmission is { ToggleIntent: true } admittedCheck &&
                IsListViewCheckMarkerHit(admittedCheck.Geometry, x, y) ? admittedCheck : null;
            if (checkAdmission is not null)
            {
                if (!TryRevealListViewCheckTarget(token, checkAdmission, inputRevision, focusRevision, releaseInteraction,
                    disableStampBeforeEnsure, out ListViewCheckAdmission settledAdmission)) return;
                checkAdmission = settledAdmission;
            }
            bool alreadySingleton = token.View.SelectedItems.Count == 1 && ReferenceEquals(token.View.SelectedItems[0], token.Item) &&
                ReferenceEquals(token.View.SelectionAnchor, token.Item);
            long expectedViewRevision = token.View.Revision + (alreadySingleton ? 0 : 1);
            long expectedCheckSelectionRevision = _listViewCheckSelectionRevision;
            bool selectionReceiptValid = true;
            void SelectionCheckpoint(int ownNotifications)
            {
                expectedCheckSelectionRevision = unchecked(expectedCheckSelectionRevision + ownNotifications);
                if (selectionReceiptValid && (_listViewCheckSelectionRevision != expectedCheckSelectionRevision ||
                    !IsCurrentListViewCheckSelectionReceipt(token, checkAdmission!, expectedViewRevision, inputRevision, focusRevision,
                        releaseInteraction, disableStampBeforeEnsure))) selectionReceiptValid = false;
            }
            token.View.SelectFromInput(token.Item, checkAdmission is null && token.Shift, checkAdmission is null && token.Control,
                checkAdmission is null ? null : SelectionCheckpoint);
            if (checkAdmission is not null)
            {
                SelectionCheckpoint(0);
                try { EnsureCurrent(); }
                catch (ObjectDisposedException) when (_disposed) { return; }
                if (selectionReceiptValid && IsCurrentRetiredListViewCheckPath(token, checkAdmission, expectedViewRevision,
                    expectedCheckSelectionRevision, inputRevision, focusRevision, releaseInteraction,
                    disableStampBeforeEnsure) && token.Item.RawIsChecked == checkAdmission.IsChecked)
                    token.Item.IsChecked = !checkAdmission.IsChecked;
            }
            return;
        }
        if (linkBeforeEnsure is { } releasedLinkSnapshot)
        {
            Control releasedLink = releasedLinkSnapshot.Control;
            bool activateLink = disableStampBeforeEnsure?.IsCurrent == true && IsCurrentLinkCapture(releasedLinkSnapshot) && _keyboardFocused &&
                ReferenceEquals(_focusedControl, releasedLink) && IsPlacementHit(releasedLink, x, y);
            _activeActivatableControl = null;
            _activeControl = null;
            _activeAttachmentVersion = 0;
            SetInputOwner(InputOwner.None);
            long releasedInteraction = _interactionGeneration;
            _activeLinkInputRevision = _activeLinkFocusRevision = _activeLinkInteractionGeneration = _activeLinkEligibilityRevision = 0;
            bool PathCleanupCurrent() => !_disposed && _inputOwner == InputOwner.None &&
                _interactionGeneration == releasedInteraction && _activeControl is null && _activeActivatableControl is null;
            releasedLinkSnapshot.Action.SetPressed(false);
            if (PathCleanupCurrent()) SetActivePathForLink(null, PathCleanupCurrent);
            if (!activateLink || !IsLinkReleaseEligible(releasedLinkSnapshot, releasedInteraction, requireFocus: true)) return;
            if (activateLink && disableStampBeforeEnsure?.IsCurrent == true && IsPlacementHit(releasedLink, x, y)) releasedLinkSnapshot.Action.DispatchActivation();
            return;
        }
        bool registeredMenuBarHeader = active is Button menuHeader && IsMenuBarHeaderControl(menuHeader);
        long menuBarFocusRevision = _activeMenuBarFocusRevision;
        long menuBarInputRevision = _activeMenuBarInputRevision;
        long menuBarInteractionGeneration = _activeMenuBarInteractionGeneration;
        if (_activeSplitter is { } releasedSplitter)
        {
            EnsureCurrent();
            if (_disposed || disableStampBeforeEnsure?.IsCurrent != true || _inputOwner != InputOwner.Mouse || !ReferenceEquals(_activeSplitter, releasedSplitter) ||
                !ReferenceEquals(_activeControl, releasedSplitter)) return;
            long attachment = _activeAttachmentVersion;
            long ownerAttachment = releasedSplitter.Owner.AttachmentVersion;
            SplitCaptureGeometry capture = _splitCaptureGeometry;
            double grabOffset = _splitterGrabOffset;
            long focusRevision = _keyboardFocusRevision;
            long inputRevision = _inputRevision;
            long interactionBeforeCleanup = _interactionGeneration;
            SplitGeometry? geometry = disableStampBeforeEnsure?.IsCurrent == true && IsCurrentSplitCapture(releasedSplitter, attachment, capture) &&
                TryGetSplitGeometry(releasedSplitter, _completedBlockLayout, out SplitGeometry finalGeometry) ? finalGeometry : null;
            double proposed = geometry is { } beforeCleanup && TryGetPreferredAtPointer(releasedSplitter, beforeCleanup, x, y, grabOffset, out double desired)
                ? desired : double.NaN;
            ClearSplitCapture(completedPointerUp: true);
            _activeControl = null;
            SetInputOwner(InputOwner.None);
            long expectedInteraction = _interactionGeneration;
            if (disableStampBeforeEnsure?.IsCurrent != true || expectedInteraction != unchecked(interactionBeforeCleanup + 1) ||
                !ClearActivePathForSplitRelease(expectedInteraction)) return;
            if (disableStampBeforeEnsure?.IsCurrent != true || !IsSplitReleaseContinuationCurrent(releasedSplitter, attachment, ownerAttachment, capture,
                expectedInteraction, focusRevision, inputRevision)) return;
            EnsureCurrent();
            if (disableStampBeforeEnsure?.IsCurrent != true || !IsSplitReleaseContinuationCurrent(releasedSplitter, attachment, ownerAttachment, capture,
                expectedInteraction, focusRevision, inputRevision) ||
                !TryGetSplitGeometry(releasedSplitter, _completedBlockLayout, out SplitGeometry currentGeometry) ||
                currentGeometry.Capture != capture || !double.IsFinite(proposed) ||
                Math.Abs(proposed - currentGeometry.UsedFirstSize) <= 1e-9) return;
            SetSplitPreferredFromSize(releasedSplitter, proposed, currentGeometry);
            return;
        }
        if (_activeLabel is { } label && _activeLabelTarget is { } labelTarget)
        {
            bool LabelDisableCurrent() => disableStampBeforeEnsure?.IsCurrent == true;
            bool completed = LabelDisableCurrent() && IsPlacementHit(label, x, y) && IsCurrentLabelCapture(label, labelTarget,
                _activeLabelAttachmentVersion, _activeLabelTargetAttachmentVersion, _activeLabelAssociationGeneration);
            long labelVersion = _activeLabelAttachmentVersion;
            long targetVersion = _activeLabelTargetAttachmentVersion;
            long generation = _activeLabelAssociationGeneration;
            bool checkBox = labelTarget is CheckBox;
            bool radioButton = labelTarget is RadioButton;
            long targetGroupRevision = _activeLabelTargetGroupRevision;
            long targetFocusRevision = _activeLabelFocusRevision;
            long targetInteraction = _activeLabelInteractionGeneration;
            long targetInputRevision = _activeLabelInputRevision;
            long expectedInputAfterPointerRelease = unchecked(targetInputRevision + 1);
            long radioContinuationFocusRevision = targetFocusRevision;
            long radioContinuationInputRevision = expectedInputAfterPointerRelease;
            bool button = labelTarget is Button;
            long generationBeforeCleanup = _interactionGeneration;
            ClearLabelCapture();
            long continuationGeneration = unchecked(generationBeforeCleanup + 1);
            bool RadioLabelContinuationCurrent() => LabelDisableCurrent() && (!radioButton || labelTarget is RadioButton radioTarget &&
                _inputOwner == InputOwner.None && _interactionGeneration == continuationGeneration &&
                _keyboardFocusRevision == radioContinuationFocusRevision && _inputRevision == radioContinuationInputRevision &&
                IsCurrentLabelTarget(label, radioTarget, labelVersion, targetVersion, generation) &&
                TryGetRadioGroupRevision(radioTarget, targetVersion, out long currentGroupRevision) &&
                currentGroupRevision == targetGroupRevision);
            if (!completed || !LabelDisableCurrent() || !IsCurrentLabelContinuation(label, labelTarget, labelVersion, targetVersion, generation,
                continuationGeneration) || radioButton && (generationBeforeCleanup != targetInteraction || _keyboardFocusRevision != targetFocusRevision ||
                    _inputRevision != expectedInputAfterPointerRelease) || !RadioLabelContinuationCurrent()) return;
            EnsureCurrent();
            if (_modelDirty || !LabelDisableCurrent() || !IsCurrentLabelContinuation(label, labelTarget, labelVersion, targetVersion, generation,
                continuationGeneration) || !RadioLabelContinuationCurrent()) return;

            long focusBeforeTargetRequest = _keyboardFocusRevision;
            long interactionBeforeTargetRequest = _interactionGeneration;
            long inputBeforeTargetRequest = _inputRevision;
            long expectedFocusAfterTargetRequest = ReferenceEquals(_focusedControl, labelTarget)
                ? focusBeforeTargetRequest : unchecked(focusBeforeTargetRequest + 1);
            long expectedInputAfterTargetRequest = unchecked(inputBeforeTargetRequest +
                (expectedFocusAfterTargetRequest == focusBeforeTargetRequest ? 0 : 1));
            radioContinuationFocusRevision = expectedFocusAfterTargetRequest;
            radioContinuationInputRevision = expectedInputAfterTargetRequest;
            bool focusRequestCompleted = SetFocusedControl(labelTarget);
            if (radioButton && !focusRequestCompleted) return;
            if (!LabelDisableCurrent() || !IsCurrentLabelContinuation(label, labelTarget, labelVersion, targetVersion, generation, continuationGeneration) ||
                !ReferenceEquals(_focusedControl, labelTarget) || radioButton &&
                (_keyboardFocusRevision != expectedFocusAfterTargetRequest || _interactionGeneration != interactionBeforeTargetRequest ||
                    _inputRevision != expectedInputAfterTargetRequest || !RadioLabelContinuationCurrent())) return;
            EnsureCurrent();
            if (!LabelDisableCurrent() || !IsCurrentLabelContinuation(label, labelTarget, labelVersion, targetVersion, generation, continuationGeneration) ||
                !ReferenceEquals(_focusedControl, labelTarget) || radioButton &&
                (_keyboardFocusRevision != expectedFocusAfterTargetRequest || _interactionGeneration != interactionBeforeTargetRequest ||
                    _inputRevision != expectedInputAfterTargetRequest || !RadioLabelContinuationCurrent())) return;
            long focusRevisionAfterTargetFocus = _keyboardFocusRevision;
            long interactionAfterTargetFocus = _interactionGeneration;
            RevealFocusedControl(labelTarget, targetVersion);
            EnsureCurrent();
            if (_modelDirty || !LabelDisableCurrent() || !IsCurrentLabelContinuation(label, labelTarget, labelVersion, targetVersion, generation, continuationGeneration) ||
                !ReferenceEquals(_focusedControl, labelTarget) || _keyboardFocusRevision != focusRevisionAfterTargetFocus ||
                _interactionGeneration != interactionAfterTargetFocus || radioButton &&
                (_inputRevision != expectedInputAfterTargetRequest || !RadioLabelContinuationCurrent())) return;
            if (LabelDisableCurrent() && checkBox) TryToggleFromLabel((CheckBox)labelTarget, label, labelVersion, targetVersion, generation, continuationGeneration);
            else if (radioButton && RadioLabelContinuationCurrent())
                ((RadioButton)labelTarget).SelectFromInput();
            else if (LabelDisableCurrent() && button) TryInvoke((Button)labelTarget, continuationGeneration);
            return;
        }
        bool activate = (disableStampBeforeEnsure?.IsCurrent ?? false) && IsCurrentTabHeaderGesture(tabHeaderGestureAtRelease) && active is Button activeButton && IsEnabled(active) && !IsTreeEmptyButton(activeButton) && !IsNonItemListButton(activeButton) &&
            IsPlacementHit(active, x, y) && IsCurrentActiveTreeCapture();
        if (suppressNumericReleaseActivation) activate = false;
        CalendarButtonSnapshot? releasedCalendarSnapshot = _activeCalendarSnapshot;
        if (releasedCalendarSnapshot is { } calendarCapture) activate &= IsCurrentCalendarButtonMapping(calendarCapture);
        bool activateToggle = _activeToggleButton is { } currentToggle && IsEnabled(currentToggle) &&
            IsPlacementHit(currentToggle, x, y) && IsCurrentKeyboardTarget(currentToggle, _activeAttachmentVersion);
        if (toolbarReleaseStamp is { } toolbarStamp)
        {
            CompleteToolBarRelease(toolbarStamp, activate && IsCurrentActiveListCapture(), x, y,
                () => disableStampBeforeEnsure?.IsCurrent == true);
            return;
        }
        activate &= IsCurrentActiveListCapture();
        bool listCheckMarkerReleased = listCheckToggleIntentBeforeEnsure && listCheckModeBeforeEnsure &&
            listCheckRowBeforeEnsure is { } markerRow && IsPlacementHit(markerRow, x, y) &&
            CheckMarkerGeometry.Bounds(GetContentBounds(markerRow)).Contains(x, y);
        bool treeCheckMarkerReleased = treeCheckToggleIntentBeforeEnsure && treeCheckModeBeforeEnsure &&
            treeCheckRowBeforeEnsure is { } treeMarkerRow && ReferenceEquals(active, treeMarkerRow) &&
            IsPlacementHit(treeMarkerRow, x, y) && CheckMarkerGeometry.Bounds(GetContentBounds(treeMarkerRow)).Contains(x, y);
        activate &= IsCurrentActiveNumericCapture();
        activate &= IsCurrentActiveComboCapture();
        NumericUpDown? releasedNumericCapture = _activeNumericCapture;
        Control? releasedNumericPart = _activeNumericPart;
        long releasedNumericOwnerAttachment = _activeNumericCaptureAttachment;
        long releasedNumericPartAttachment = _activeNumericPartAttachment;
        long releasedNumericGeneration = _activeNumericInputGeneration;
        DomainUpDownSpinnerPress? releasedDomainPress = _activeDomainUpDownSpinnerPress;
        if (releasedDomainPress is not null && !IsCurrentDomainUpDownSpinnerPress(releasedDomainPress))
            RetireDomainUpDownSpinnerPress(releasedDomainPress);
        activate &= releasedDomainPress is null || !releasedDomainPress.Retired;
        ComboBox? releasedComboCapture = _activeComboCapture;
        Control? releasedComboPart = _activeComboPart;
        long releasedComboOwnerAttachment = _activeComboCaptureAttachment;
        long releasedComboPartAttachment = _activeComboPartAttachment;
        long releasedComboValueRevision = _activeComboValueRevision;
        bool comboArrowActivation = releasedComboCapture is not null && active is Button comboArrow &&
            ReferenceEquals(releasedComboPart, comboArrow) && releasedComboCapture.Arrow == comboArrow &&
            IsCurrentActiveComboCapture();
        bool numericSpinnerActivation = releasedNumericCapture is not null &&
            active is Button numericSpinner && ReferenceEquals(releasedNumericPart, numericSpinner) &&
            releasedNumericCapture.IsSpinner(numericSpinner) && !suppressNumericReleaseActivation;
        DropDownList? releasedDropDown = _activeDropDownList;
        DatePickerPointerCapture? releasedDatePickerCapture = _activeDatePickerCapture;
        long releasedDropDownAttachmentVersion = _activeAttachmentVersion;
        bool activateDropDown = releasedDropDown is not null && IsPlacementHit(releasedDropDown, x, y) &&
            IsCurrentKeyboardTarget(releasedDropDown, releasedDropDownAttachmentVersion);
        long interactionGenerationBeforeCleanup = _interactionGeneration;
        long expectedGenerationAfterReset = unchecked(interactionGenerationBeforeCleanup + (_inputOwner == InputOwner.None ? 0 : 1));
        long inputRevisionBeforeCleanup = _inputRevision;
        long selectionRevisionBeforeCleanup = releasedDropDown?.SelectionRevision ?? 0;
        long focusRevisionBeforeCleanup = _keyboardFocusRevision;
        DropDownOpenRequest? pendingDropDownRequest = null;
        bool requestOwnershipTransferred = false;
        try
        {
            if (activateDropDown && releasedDropDown is not null &&
                TryGetDisplayPlacement(releasedDropDown, out LogicalBounds requestAnchor, out LogicalBounds requestClip))
            {
                pendingDropDownRequest = new DropDownOpenRequest(releasedDropDown, this, DropDownInvocation.Pointer,
                    requestAnchor, requestClip, focusRevisionBeforeCleanup);
                if (pendingDropDownRequest.SelectionRevision != selectionRevisionBeforeCleanup ||
                    _interactionGeneration != interactionGenerationBeforeCleanup ||
                    _keyboardFocusRevision != focusRevisionBeforeCleanup || !IsDropDownRequestCurrent(pendingDropDownRequest))
                {
                    pendingDropDownRequest.Cancel();
                    pendingDropDownRequest.Dispose();
                    pendingDropDownRequest = null;
                }
            }
            if (pendingDropDownRequest is null && comboArrowActivation && releasedComboCapture is { } comboOwner &&
                TryGetDropDownOwnerPlacement(comboOwner, out LogicalBounds comboAnchor, out LogicalBounds comboClip))
            {
                pendingDropDownRequest = new DropDownOpenRequest(comboOwner, this, DropDownInvocation.Pointer,
                    comboAnchor, comboClip, focusRevisionBeforeCleanup);
                if (pendingDropDownRequest.SelectionRevision != releasedComboValueRevision ||
                    _interactionGeneration != interactionGenerationBeforeCleanup ||
                    _keyboardFocusRevision != focusRevisionBeforeCleanup || !IsDropDownRequestCurrent(pendingDropDownRequest))
                {
                    pendingDropDownRequest.Cancel(); pendingDropDownRequest.Dispose(); pendingDropDownRequest = null;
                }
            }
            bool activateDatePicker = releasedDatePickerCapture is { } dateCapture && active is Button dateButton &&
                ReferenceEquals(dateCapture.Part, dateButton) && IsCurrentDatePickerCapture(dateCapture) &&
                disableStampBeforeEnsure?.IsCurrent == true && Nullable.Equals(_activeDisableRevisionStamp, disableStampBeforeEnsure) &&
                IsPlacementHit(dateButton, x, y) && TryGetDropDownOwnerPlacement(dateCapture.Owner, out _, out _);
            if (pendingDropDownRequest is null && activateDatePicker && releasedDatePickerCapture is { } dateRequestCapture &&
                TryGetDropDownOwnerPlacement(dateRequestCapture.Owner, out LogicalBounds dateAnchor, out LogicalBounds dateClip))
            {
                pendingDropDownRequest = new DropDownOpenRequest(dateRequestCapture.Owner, this, DropDownInvocation.Pointer,
                    dateAnchor, dateClip, focusRevisionBeforeCleanup);
                if (pendingDropDownRequest.SelectionRevision != dateRequestCapture.ValueRevision ||
                    pendingDropDownRequest.AttachmentVersion != dateRequestCapture.OwnerAttachment ||
                    _interactionGeneration != interactionGenerationBeforeCleanup || _keyboardFocusRevision != focusRevisionBeforeCleanup ||
                    !IsDropDownRequestCurrent(pendingDropDownRequest))
                {
                    pendingDropDownRequest.Cancel();
                    pendingDropDownRequest.Dispose();
                    pendingDropDownRequest = null;
                }
            }
            CheckBox? releasedCheckBox = _activeCheckBox;
            ToggleButton? releasedToggleButton = _activeToggleButton;
            ToggleCapture releasedToggleCapture = releasedToggleButton is null ? default : CurrentToggleCapture(releasedToggleButton);
            RadioButton? releasedRadioButton = _activeRadioButton;
            long releasedRadioGroupRevision = _activeRadioGroupRevision;
            long releasedRadioFocusRevision = _activeRadioFocusRevision;
            long releasedRadioInputRevision = _activeRadioInputRevision;
            long releasedRadioInteraction = _activeRadioInteractionGeneration;
            long releasedCheckBoxAttachmentVersion = _activeAttachmentVersion;
            Slider? releasedSlider = _activeSlider;
            long releasedSliderInputRevision = _activeSliderInputRevision;
            long releasedSliderInputReceipt = _activeSliderInputReceipt;
            long releasedSliderFocusRevision = _activeSliderFocusRevision;
            long releasedSliderInteractionGeneration = _activeSliderInteractionGeneration;
            ScrollBar? releasedScrollBar = _activeScrollBar;
            ListViewScrollCaptureToken? releasedListViewScrollCapture = CurrentListViewScrollCaptureToken();
            long releasedAttachmentVersion = _activeAttachmentVersion;
            CalendarButtonSnapshot? releasedCalendarSnapshotForActivation = releasedCalendarSnapshot;
            ScrollBarCaptureGeometry releasedCaptureGeometry = _scrollBarCaptureGeometry;
            long releasedScrollInputRevision = releasedListViewScrollCapture?.InputRevision ?? _inputRevision;
            long releasedScrollFocusRevision = releasedListViewScrollCapture?.FocusRevision ?? _keyboardFocusRevision;
            bool publishSliderValue = releasedSlider is not null && double.IsFinite(x) && double.IsFinite(y) &&
                IsCurrent(releasedSlider, releasedAttachmentVersion) && IsSliderCaptureCurrent(releasedSlider) &&
                releasedSliderInputRevision == releasedSlider.InputRevision && releasedSliderInputReceipt == inputRevisionBeforeCleanup &&
                releasedSliderFocusRevision == focusRevisionBeforeCleanup &&
                releasedSliderInteractionGeneration == interactionGenerationBeforeCleanup;
            int releasedValue = publishSliderValue
                ? releasedSlider!.ValueFromPoint(x - _sliderGrabOffset + Slider.ThumbSize / 2, GetContentBounds(releasedSlider)) : 0;
            double releasedScrollOffset = 0;
            bool publishScrollOffset = releasedScrollBar is not null && _scrollBarDragging && double.IsFinite(releasedScrollBar.Orientation == ScrollBarOrientation.Vertical ? y : x) &&
                TryGetScrollBarGeometry(releasedScrollBar, out ScrollBarCaptureGeometry scrollGeometry) &&
                scrollGeometry == _scrollBarCaptureGeometry && releasedScrollBar.IsEnabled &&
                TryGetScrollOffsetFromPointer(scrollGeometry, releasedScrollBar!.Orientation == ScrollBarOrientation.Vertical ? y : x, _scrollBarGrabOffset, out releasedScrollOffset);
            _activeButton = null; _activeTabHeaderGesture = null;
            _activeDatePickerCapture = null;
            _activeCalendarSnapshot = null;
            ClearActiveButtonToolBar();
            ClearActiveTreeCapture();
            ClearActiveListCapture();
            ClearActiveNumericCapture();
            ClearActiveComboCapture();
            _activeCheckBox = null;
            _activeToggleButton = null;
            _activeToggleFocusRevision = _activeToggleInputRevision = _activeToggleInteractionGeneration = 0;
            _activeToggleCaptureId = 0;
            _activeRadioButton = null;
            _activeRadioGroupRevision = 0;
            _activeRadioInputRevision = 0;
            _activeRadioFocusRevision = _activeRadioInteractionGeneration = 0;
            _activeDropDownList = null;
            _activeSlider = null;
            _activeSliderInputRevision = _activeSliderInputReceipt = _activeSliderFocusRevision = _activeSliderInteractionGeneration = 0;
            _activeScrollBar = null;
            ClearActiveListViewScrollCapture();
            _sliderGrabOffset = 0;
            _scrollBarGrabOffset = 0;
            _scrollBarDragging = false;
            _scrollBarCaptureGeometry = default;
            _activeControl = null;
            SetInputOwner(InputOwner.None);
            bool radioContinuationAfterPressedCleanup = true;
            if (releasedRadioButton is not null && !releasedRadioButton.IsDisposed && releasedRadioButton.IsAttached &&
                _controls.Contains(releasedRadioButton, ReferenceEqualityComparer.Instance))
            {
                releasedRadioButton.SetPressed(false);
                radioContinuationAfterPressedCleanup = IsCurrentRadioReleaseContinuation(releasedRadioButton,
                    releasedCheckBoxAttachmentVersion, releasedRadioGroupRevision, releasedRadioFocusRevision,
                    unchecked(releasedRadioInputRevision + 1), expectedGenerationAfterReset, x, y);
            }
            if (!radioContinuationAfterPressedCleanup && (_inputOwner != InputOwner.None || _activeControl is not null)) return;
            if (releasedToggleButton is not null && !releasedToggleButton.IsDisposed && releasedToggleButton.IsAttached &&
                _controls.Contains(releasedToggleButton, ReferenceEqualityComparer.Instance)) releasedToggleButton.SetPressed(false);
            if (comboArrowActivation && releasedComboCapture is { } comboPathOwner && releasedComboPart is Button comboPathArrow)
            {
                if (_inputOwner == InputOwner.None && _activeControl is null && _activeButton is null &&
                    _activeComboCapture is null && _activeComboPart is null && !comboPathOwner.IsDisposed && !comboPathArrow.IsDisposed &&
                    comboPathOwner.AttachmentVersion == releasedComboOwnerAttachment && comboPathArrow.AttachmentVersion == releasedComboPartAttachment &&
                    ReferenceEquals(comboPathArrow.Parent, comboPathOwner)) comboPathArrow.Release(activate: false);
                if (!_disposed) EnsureCurrent();
                bool ComboReleaseContinuation() => !_disposed && _inputOwner == InputOwner.None &&
                    _interactionGeneration == expectedGenerationAfterReset && _activeControl is null && _activeButton is null &&
                    _activeComboCapture is null && _activeComboPart is null && !comboPathOwner.IsDisposed && !comboPathArrow.IsDisposed &&
                    comboPathOwner.AttachmentVersion == releasedComboOwnerAttachment && comboPathArrow.AttachmentVersion == releasedComboPartAttachment &&
                    ReferenceEquals(comboPathArrow.Parent, comboPathOwner);
                if (!SetActivePathForCombo(null, ComboReleaseContinuation)) return;
            }
            else if (releasedListViewScrollCapture is { } releasedScrollToken)
            {
                bool RetiredScrollPathCurrent() => IsRetiredListViewScrollPathCleanupCurrent(releasedScrollToken,
                    releasedScrollInputRevision, releasedScrollFocusRevision, expectedGenerationAfterReset);
                if (RetiredScrollPathCurrent()) SetActivePathForListView(null, RetiredScrollPathCurrent);
            }
            else if (releasedToggleButton is not null)
            {
                bool ToggleRetiredPathCurrent() => !_disposed && _inputOwner == InputOwner.None &&
                    _activeToggleButton is null && _activeControl is null && _interactionGeneration == expectedGenerationAfterReset &&
                    _keyboardFocusRevision == releasedToggleCapture.FocusRevision && _inputRevision == releasedToggleCapture.InputRevision;
                if (!SetActivePathForCombo(null, ToggleRetiredPathCurrent)) return;
            }
            else SetActivePath(null);
            if (releasedRadioButton is not null && (!radioContinuationAfterPressedCleanup ||
                !IsCurrentRadioReleaseContinuation(releasedRadioButton, releasedCheckBoxAttachmentVersion,
                    releasedRadioGroupRevision, releasedRadioFocusRevision, unchecked(releasedRadioInputRevision + 1),
                    expectedGenerationAfterReset, x, y))) return;
            bool toggleReleaseCurrent = releasedToggleButton is not null && activateToggle && !_disposed &&
                _inputOwner == InputOwner.None && _activeToggleButton is null && _activeControl is null &&
                _interactionGeneration == expectedGenerationAfterReset && _keyboardFocusRevision == releasedToggleCapture.FocusRevision &&
                _inputRevision == releasedToggleCapture.InputRevision &&
                ReferenceEquals(_focusedControl, releasedToggleButton) && IsCurrentKeyboardTarget(releasedToggleButton, releasedToggleCapture.AttachmentVersion) &&
                IsPlacementHit(releasedToggleButton, x, y);
            bool menuBarReleaseCurrent = !registeredMenuBarHeader ||
                _keyboardFocusRevision == menuBarFocusRevision && _inputRevision == unchecked(menuBarInputRevision + 1) &&
                menuBarInteractionGeneration == interactionGenerationBeforeCleanup &&
                _interactionGeneration == expectedGenerationAfterReset && _inputOwner == InputOwner.None;
            _activeMenuBarFocusRevision = _activeMenuBarInputRevision = _activeMenuBarInteractionGeneration = 0;
            if (active is Button pressedButton && _controls.Contains(active, ReferenceEqualityComparer.Instance))
            {
                if (comboArrowActivation && releasedComboCapture is { } releasedComboOwner && releasedComboPart is Button capturedArrow &&
                    ReferenceEquals(pressedButton, capturedArrow))
                {
                    bool NoNewCapture() => _inputOwner == InputOwner.None && _activeControl is null && _activeButton is null &&
                        _activeComboCapture is null && _activeComboPart is null;
                    bool ownerStillCurrent = !releasedComboOwner.IsDisposed && releasedComboOwner.PartsAlive &&
                        releasedComboOwner.AttachmentVersion == releasedComboOwnerAttachment && capturedArrow.AttachmentVersion == releasedComboPartAttachment &&
                        releasedComboOwner.ValueRevision == releasedComboValueRevision && releasedComboOwner.OwnsPart(capturedArrow) &&
                        ReferenceEquals(capturedArrow.Parent, releasedComboOwner) && ReferenceEquals(_focusedControl, releasedComboOwner.Editor) &&
                        IsCurrentKeyboardTarget(releasedComboOwner.Editor);
                    if (activate && disableStampBeforeEnsure?.IsCurrent == true && NoNewCapture() && ownerStillCurrent && pendingDropDownRequest is not null &&
                        _interactionGeneration == expectedGenerationAfterReset && _keyboardFocusRevision == focusRevisionBeforeCleanup &&
                        IsDropDownRequestCurrent(pendingDropDownRequest))
                        QueueDropDownRequest(pendingDropDownRequest, ref requestOwnershipTransferred);
                }
                else if (numericSpinnerActivation && releasedNumericCapture is { } numericOwner && releasedNumericPart is Button capturedSpinner)
                {
                    if (ReferenceEquals(pressedButton, capturedSpinner) && !numericOwner.IsDisposed && !capturedSpinner.IsDisposed &&
                        numericOwner.PartsAlive && numericOwner.AttachmentVersion == releasedNumericOwnerAttachment &&
                        capturedSpinner.AttachmentVersion == releasedNumericPartAttachment && numericOwner.OwnsPart(capturedSpinner) &&
                        ReferenceEquals(capturedSpinner.Parent, numericOwner))
                    {
                        capturedSpinner.Release(activate: false);
                        if (!_disposed) EnsureCurrent();
                        long releaseInteractionGeneration = _interactionGeneration;
                        long releaseFocusRevision = _keyboardFocusRevision;
                        if (activate && disableStampBeforeEnsure?.IsCurrent == true && releaseInteractionGeneration == expectedGenerationAfterReset &&
                            IsCurrentNumericSpinnerRelease(numericOwner, capturedSpinner, releasedNumericOwnerAttachment,
                                releasedNumericPartAttachment, releasedNumericGeneration, expectedGenerationAfterReset,
                                focusRevisionBeforeCleanup, releaseInteractionGeneration, releaseFocusRevision, x, y))
                            capturedSpinner.DispatchClick();
                    }
                }
                else if (releasedDatePickerCapture is { } releasedDatePicker && ReferenceEquals(pressedButton, releasedDatePicker.Part))
                {
                    if (!releasedDatePicker.Part.IsDisposed && releasedDatePicker.Part.AttachmentVersion == releasedDatePicker.PartAttachment &&
                        ReferenceEquals(releasedDatePicker.Part.Parent, releasedDatePicker.Owner) && _controls.Contains(releasedDatePicker.Part, ReferenceEqualityComparer.Instance) &&
                        RetiredButtonReleaseCurrent(pressedButton))
                        pressedButton.Release(activate: false);
                    if (activateDatePicker && pendingDropDownRequest is not null && disableStampBeforeEnsure?.IsCurrent == true &&
                        expectedGenerationAfterReset == _interactionGeneration && IsDropDownRequestCurrent(pendingDropDownRequest))
                        QueueDropDownRequest(pendingDropDownRequest, ref requestOwnershipTransferred);
                }
                else if (RetiredButtonReleaseCurrent(pressedButton))
                {
                    try { pressedButton.Release(activate && menuBarReleaseCurrent,
                        () =>
                        {
                            if (releasedDomainPress is not null)
                            {
                                if (_disposed || _updating) return false;
                                EnsureCurrent();
                                if (_updating || _modelDirty) return false;
                            }
                            bool current = RetiredButtonReleaseCurrent(pressedButton) && IsCurrentTabHeaderGesture(tabHeaderGestureAtRelease) &&
                                CalendarActivationCurrent(pressedButton) &&
                                (releasedDomainPress is null || !releasedDomainPress.Retired &&
                                    IsDomainUpDownSpinnerPressModelCurrent(releasedDomainPress, pressedButton) &&
                                    IsPlacementHit(pressedButton, x, y) && ReferenceEquals(HitTest(x, y), pressedButton)) &&
                                _inputRevision == inputRevisionBeforeCleanup && _keyboardFocusRevision == focusRevisionBeforeCleanup &&
                                disableStampBeforeEnsure?.IsCurrent == true;
                            bool listToggleCurrent = listCheckMarkerReleased && ReferenceEquals(pressedButton, listCheckRowBeforeEnsure) &&
                                listCheckOwnerBeforeEnsure is { } checkOwner && listCheckItemBeforeEnsure is { } checkItem &&
                                !checkOwner.IsDisposed &&
                                IsEnabled(checkOwner) && IsEnabled(pressedButton) &&
                                checkOwner.AttachmentVersion == listCheckOwnerAttachmentBeforeEnsure &&
                                checkOwner.Revision == listCheckRevisionBeforeEnsure && checkOwner.CheckBoxes == listCheckModeBeforeEnsure &&
                                checkOwner.SelectedItems.SequenceEqual(listCheckSelectionBeforeEnsure, ReferenceEqualityComparer.Instance) && checkOwner.Owns(checkItem) &&
                                ReferenceEquals(checkOwner.SelectionAnchor, listCheckAnchorBeforeEnsure) &&
                                checkItem.IsChecked == listCheckValueBeforeEnsure &&
                                !pressedButton.IsDisposed && pressedButton.AttachmentVersion == listCheckRowAttachmentBeforeEnsure &&
                                ListBox.TryGetOwnedButton(pressedButton, out ListBox mappedOwner, out ListItem? mappedItem, out bool empty) &&
                                ReferenceEquals(mappedOwner, checkOwner) && ReferenceEquals(mappedItem, checkItem) && !empty;
                            listCheckClickAdmitted = current && listToggleCurrent;
                            bool treeToggleCurrent = treeCheckMarkerReleased && ReferenceEquals(pressedButton, treeCheckRowBeforeEnsure) &&
                                treeCheckOwnerBeforeEnsure is { } checkTree && treeCheckNodeBeforeEnsure is { } checkNode &&
                                !checkTree.IsDisposed && IsEnabled(checkTree) && IsEnabled(pressedButton) &&
                                checkTree.AttachmentVersion == treeCheckOwnerAttachmentBeforeEnsure &&
                                checkTree.Revision == treeCheckRevisionBeforeEnsure && checkTree.CheckBoxes == treeCheckModeBeforeEnsure &&
                                ReferenceEquals(checkTree.SelectedNode, treeCheckSelectionBeforeEnsure) && checkTree.Owns(checkNode) &&
                                checkNode.IsChecked == treeCheckValueBeforeEnsure && !pressedButton.IsDisposed &&
                                pressedButton.AttachmentVersion == treeCheckRowAttachmentBeforeEnsure &&
                                TreeView.TryGetOwnedButton(pressedButton, out TreeView mappedTree, out TreeNode? mappedNode, out bool disclosure) &&
                                ReferenceEquals(mappedTree, checkTree) && ReferenceEquals(mappedNode, checkNode) && !disclosure;
                            treeCheckClickAdmitted = current && treeToggleCurrent;
                            if (current && listCheckOwnerBeforeEnsure is { } selectionOwner && listCheckItemBeforeEnsure is { } selectionItem &&
                                !listCheckMarkerReleased && selectionOwner.SelectionMode == ListBoxSelectionMode.Extended &&
                                (listCheckShiftBeforeEnsure || listCheckControlBeforeEnsure) && !selectionOwner.IsDisposed &&
                                selectionOwner.AttachmentVersion == listCheckOwnerAttachmentBeforeEnsure && selectionOwner.Revision == listCheckRevisionBeforeEnsure &&
                                selectionOwner.Owns(selectionItem) && selectionOwner.SelectedItems.SequenceEqual(listCheckSelectionBeforeEnsure, ReferenceEqualityComparer.Instance) &&
                                ReferenceEquals(selectionOwner.SelectionAnchor, listCheckAnchorBeforeEnsure) &&
                                IsTypeAheadOwnerEligible(selectionOwner) && IsTypeAheadControlEligible(pressedButton))
                            {
                                armedPointerSelectionOwner = selectionOwner;
                                armedPointerSelectionToken = selectionOwner.ArmPointerSelection(selectionItem, pressedButton,
                                    listCheckShiftBeforeEnsure, listCheckControlBeforeEnsure);
                            }
                            return current;
                        }); }
                    finally { armedPointerSelectionOwner?.ClearPendingPointerSelection(armedPointerSelectionToken); }
                }
            }
            else if (releasedCheckBox is not null)
            {
                bool checkboxReleaseStillOwnsCleanup = !_disposed && !releasedCheckBox.IsDisposed &&
                    releasedCheckBox.AttachmentVersion == releasedCheckBoxAttachmentVersion &&
                    _inputOwner == InputOwner.None && _activeCheckBox is null && _activeControl is null &&
                    _interactionGeneration == expectedGenerationAfterReset;
                if (checkboxReleaseStillOwnsCleanup && _controls.Contains(releasedCheckBox, ReferenceEqualityComparer.Instance))
                    releasedCheckBox.SetPressed(false);
                if (disableStampBeforeEnsure?.IsCurrent == true && !_disposed && _inputOwner == InputOwner.None &&
                    _activeCheckBox is null && _activeControl is null &&
                    _interactionGeneration == expectedGenerationAfterReset && _inputRevision == inputRevisionBeforeCleanup &&
                    _keyboardFocusRevision == focusRevisionBeforeCleanup &&
                    releasedCheckBox.AttachmentVersion == releasedCheckBoxAttachmentVersion &&
                    IsCurrentKeyboardTarget(releasedCheckBox, releasedCheckBoxAttachmentVersion) &&
                    IsPlacementHit(releasedCheckBox, x, y))
                    releasedCheckBox.ToggleFromInput();
            }
            else if (releasedToggleButton is not null && disableStampBeforeEnsure?.IsCurrent == true && toggleReleaseCurrent)
                releasedToggleButton.ToggleFromInput();
            else if (releasedRadioButton is not null)
            {
                if (disableStampBeforeEnsure?.IsCurrent == true && releasedRadioInteraction == interactionGenerationBeforeCleanup &&
                    IsCurrentRadioReleaseContinuation(releasedRadioButton, releasedCheckBoxAttachmentVersion,
                        releasedRadioGroupRevision, releasedRadioFocusRevision, unchecked(releasedRadioInputRevision + 1),
                        expectedGenerationAfterReset, x, y))
                    releasedRadioButton.SelectFromInput();
            }
            else if (releasedDropDown is not null)
            {
                if (!releasedDropDown.IsDisposed && releasedDropDown.IsAttached &&
                    _controls.Contains(releasedDropDown, ReferenceEqualityComparer.Instance)) releasedDropDown.SetPressed(false);
                if (pendingDropDownRequest is not null)
                {
                    if (disableStampBeforeEnsure?.IsCurrent == true && expectedGenerationAfterReset == _interactionGeneration && IsDropDownRequestCurrent(pendingDropDownRequest))
                    {
                        QueueDropDownRequest(pendingDropDownRequest, ref requestOwnershipTransferred);
                    }
                }
            }
            else if (active is TextBox releasedTextBox && disableStampBeforeEnsure?.IsCurrent == true)
                CompleteTextWordClick(releasedTextBox, x, y, textWordPressAtRelease, _inputRevision,
                    _interactionGeneration, textWordPressSourceCurrent && !(shift || control || alt || super));
            else if (active is TextEditor releasedEditor && disableStampBeforeEnsure?.IsCurrent == true)
            { CompleteTextWordClick(releasedEditor, x, y, textWordPressAtRelease, _inputRevision,
                _interactionGeneration, textWordPressSourceCurrent && !(shift || control || alt || super)); _changed(); }
            else if (releasedSlider is not null && disableStampBeforeEnsure?.IsCurrent == true && publishSliderValue &&
                IsSliderRetiredCaptureCurrent(releasedSlider, releasedAttachmentVersion, releasedSliderInputRevision,
                    releasedSliderInputReceipt, releasedSliderFocusRevision, releasedSliderInteractionGeneration,
                    inputRevisionBeforeCleanup, expectedGenerationAfterReset) &&
                _inputRevision == inputRevisionBeforeCleanup && _keyboardFocusRevision == focusRevisionBeforeCleanup)
                releasedSlider.SetValueFromInput(releasedValue, releasedSliderInputRevision, out _);
            else if (releasedScrollBar is not null && disableStampBeforeEnsure?.IsCurrent == true && publishScrollOffset &&
                (releasedListViewScrollCapture is not { } retiredScrollForPublish || IsRetiredListViewScrollPathCurrent(retiredScrollForPublish,
                    releasedScrollInputRevision, releasedScrollFocusRevision, expectedGenerationAfterReset)) &&
                IsCurrentScrollBarCapture(releasedScrollBar, releasedAttachmentVersion, releasedCaptureGeometry) &&
                (releasedListViewScrollCapture is not { } retiredScrollAfterEnsure || IsRetiredListViewScrollPathCurrent(retiredScrollAfterEnsure,
                    releasedScrollInputRevision, releasedScrollFocusRevision, expectedGenerationAfterReset)) &&
                releasedScrollOffset != releasedScrollBar.Offset)
            {
                if (disableStampBeforeEnsure?.IsCurrent != true || _disposed || _inputOwner != InputOwner.None ||
                    _activeControl is not null || _activeButton is not null || _interactionGeneration != expectedGenerationAfterReset ||
                    _inputRevision != inputRevisionBeforeCleanup || _keyboardFocusRevision != focusRevisionBeforeCleanup ||
                    releasedScrollBar.IsDisposed || releasedScrollBar.AttachmentVersion != releasedAttachmentVersion) return;
                releasedScrollBar.SetScrollOffset(releasedScrollOffset);
                if (releasedListViewScrollCapture is not { } retiredScrollAfterScroll || IsRetiredListViewScrollPathCurrent(retiredScrollAfterScroll,
                    releasedScrollInputRevision, releasedScrollFocusRevision, expectedGenerationAfterReset)) _changed();
            }
            bool RetiredButtonReleaseCurrent(Button originalButton) => !_disposed && _inputOwner == InputOwner.None &&
                _activeControl is null && _activeButton is null && _interactionGeneration == expectedGenerationAfterReset &&
                !originalButton.IsDisposed && originalButton.AttachmentVersion == releasedAttachmentVersion &&
                _controls.Contains(originalButton, ReferenceEqualityComparer.Instance);
            bool CalendarActivationCurrent(Button originalButton) => releasedCalendarSnapshotForActivation is not { } captured ||
                ReferenceEquals(captured.Part, originalButton) && IsCurrentCalendarButtonMapping(captured);
        }
        finally
        {
            if (pendingDropDownRequest is not null && !requestOwnershipTransferred)
            {
                try { pendingDropDownRequest.Cancel(); }
                finally { pendingDropDownRequest.Dispose(); }
            }
        }
        bool listCheckEligibleAfterSelection = false;
        if (listCheckClickAdmitted && listCheckOwnerBeforeEnsure is { } eligibilityOwner && listCheckItemBeforeEnsure is { } eligibilityItem &&
            listCheckEligibilityBeforeSelection is { } originalEligibility)
        {
            EnsureCurrent();
            if (!eligibilityOwner.IsDisposed && eligibilityOwner.GetTypeAheadEligibility?.Invoke(eligibilityOwner) is { } currentEligibility)
                listCheckEligibleAfterSelection = originalEligibility.Matches(currentEligibility.Snapshot) && currentEligibility.EligibleItems.Contains(eligibilityItem, ReferenceEqualityComparer.Instance);
        }
        if (listCheckEligibleAfterSelection && listCheckOwnerBeforeEnsure is { } owner && listCheckItemBeforeEnsure is { } item &&
            listCheckRowBeforeEnsure is { } row && !_disposed && _inputOwner == InputOwner.None &&
            _activeControl is null && _activeButton is null && _interactionGeneration == expectedGenerationAfterReset &&
            _inputRevision == inputRevisionBeforeCleanup && _keyboardFocusRevision == focusRevisionBeforeCleanup &&
            disableStampBeforeEnsure?.IsCurrent == true && !owner.IsDisposed && owner.AttachmentVersion == listCheckOwnerAttachmentBeforeEnsure &&
            IsEnabled(owner) && IsEnabled(row) &&
            owner.Revision == unchecked(listCheckRevisionBeforeEnsure + (listCheckSelectionBeforeEnsure.Length == 1 && ReferenceEquals(listCheckSelectionBeforeEnsure[0], item) ? 0 : 1)) &&
            owner.CheckBoxes == listCheckModeBeforeEnsure && owner.SelectedItems.Count == 1 && ReferenceEquals(owner.SelectedItem, item) && owner.Owns(item) &&
            ReferenceEquals(owner.SelectionAnchor, item) &&
            item.IsChecked == listCheckValueBeforeEnsure && !row.IsDisposed && row.AttachmentVersion == listCheckRowAttachmentBeforeEnsure &&
            ListBox.TryGetOwnedButton(row, out ListBox finalOwner, out ListItem? finalItem, out bool finalEmpty) &&
            ReferenceEquals(finalOwner, owner) && ReferenceEquals(finalItem, item) && !finalEmpty)
            item.IsChecked = !listCheckValueBeforeEnsure;
        if (treeCheckClickAdmitted)
        {
            try { EnsureCurrent(); }
            catch (ObjectDisposedException) when (_disposed) { return; }
        }
        if (treeCheckClickAdmitted && treeCheckOwnerBeforeEnsure is { } treeOwner && treeCheckNodeBeforeEnsure is { } treeNode &&
            treeCheckRowBeforeEnsure is { } treeRow && !_disposed && _inputOwner == InputOwner.None && _activeControl is null &&
            _activeButton is null && _interactionGeneration == expectedGenerationAfterReset &&
            _inputRevision == inputRevisionBeforeCleanup && _keyboardFocusRevision == focusRevisionBeforeCleanup &&
            disableStampBeforeEnsure?.IsCurrent == true && !treeOwner.IsDisposed && IsEnabled(treeOwner) && IsEnabled(treeRow) &&
            treeOwner.AttachmentVersion == treeCheckOwnerAttachmentBeforeEnsure &&
            treeOwner.Revision == unchecked(treeCheckRevisionBeforeEnsure +
                (ReferenceEquals(treeCheckSelectionBeforeEnsure, treeNode) ? 0 : 1)) &&
            treeOwner.CheckBoxes == treeCheckModeBeforeEnsure && ReferenceEquals(treeOwner.SelectedNode, treeNode) &&
            treeOwner.Owns(treeNode) && treeNode.IsChecked == treeCheckValueBeforeEnsure &&
            !treeRow.IsDisposed && treeRow.AttachmentVersion == treeCheckRowAttachmentBeforeEnsure &&
            !_modelDirty && IsVisibleForInput(treeRow) && HasPlacement(treeRow) &&
            TreeView.TryGetOwnedButton(treeRow, out TreeView finalTree, out TreeNode? finalNode, out bool finalDisclosure) &&
            ReferenceEquals(finalTree, treeOwner) && ReferenceEquals(finalNode, treeNode) && !finalDisclosure)
            treeNode.IsChecked = !treeCheckValueBeforeEnsure;
        if (activate && listCheckUnmodifiedBeforeEnsure && !listCheckDraggedBeforeEnsure && !listCheckModeBeforeEnsure &&
            listCheckOwnerBeforeEnsure is { } clickOwner && listCheckItemBeforeEnsure is { } clickItem &&
            clickOwner.CompletedPointerClick is { } completedPointerClick &&
            listCheckRowBeforeEnsure is { } clickRow && ReferenceEquals(active, clickRow) && !_disposed &&
            _inputOwner == InputOwner.None && _activeControl is null && _activeButton is null &&
            disableStampBeforeEnsure?.IsCurrent == true &&
            !clickOwner.IsDisposed && clickOwner.AttachmentVersion == listCheckOwnerAttachmentBeforeEnsure &&
            IsEnabled(clickOwner) && IsEnabled(clickRow) && clickOwner.Owns(clickItem) &&
            ReferenceEquals(clickOwner.SelectedItem, clickItem) && clickRow.AttachmentVersion == listCheckRowAttachmentBeforeEnsure &&
            ListBox.TryGetOwnedButton(clickRow, out ListBox finalListOwner, out ListItem? finalListItem, out bool finalListEmpty) &&
            ReferenceEquals(finalListOwner, clickOwner) && ReferenceEquals(finalListItem, clickItem) && !finalListEmpty &&
            IsVisibleForInput(clickRow) && HasPlacement(clickRow) && IsPlacementHit(clickRow, x, y) &&
            ReferenceEquals(HitTest(x, y), clickRow) && ReferenceEquals(_focusedControl, clickRow) && IsFocusedCurrent(clickRow))
        {
            completedPointerClick(clickOwner, clickItem, x, y);
        }
    }

    private void ClearGridClickCandidate()
    {
        _gridClickCandidate = null;
    }

    private bool IsCurrentGridPointerPress(GridPointerPress press)
    {
        DataGrid grid = press.Grid;
        Control target = press.Target;
        return !_disposed && press.DisableStamp is { IsCurrent: true } &&
            press.OwnerDisableStamp.IsCurrent && _inputOwner == InputOwner.Mouse && ReferenceEquals(_activeControl, target) &&
            _activeAttachmentVersion == press.Attachment && _keyboardFocusRevision == press.FocusRevision &&
            _inputRevision == press.InputRevision && _interactionGeneration == press.InteractionGeneration &&
            !grid.IsDisposed && !target.IsDisposed && IsEnabled(grid) && IsEnabled(target) && IsInRoot(grid) &&
            IsCurrentGridPointerAssignment(press);
    }

    private bool IsCurrentReleasedGridPointerPress(GridPointerPress press) =>
        !_disposed && !press.Dragged && press.DisableStamp is { IsCurrent: true } && press.OwnerDisableStamp.IsCurrent &&
        _inputOwner == InputOwner.None && _activeControl is null && _keyboardFocusRevision == press.FocusRevision &&
        _inputRevision == press.InputRevision && _interactionGeneration == unchecked(press.InteractionGeneration + 1) &&
        !press.Grid.IsDisposed && !press.Target.IsDisposed && IsEnabled(press.Grid) && IsEnabled(press.Target) &&
        IsInRoot(press.Grid) && IsCurrentGridPointerAssignment(press);

    private static bool IsCurrentGridPointerAssignment(GridPointerPress press)
    {
        DataGrid grid = press.Grid;
        Control target = press.Target;
        return grid.RowGeneration == press.RowGeneration && target.AttachmentVersion == press.Attachment &&
            grid.OwnsEditor(target, out int row, out int column) && row == press.Row && column == press.Column &&
            grid.GetCellRowIdentity(row) == press.RowIdentity && grid.GetCellLockGeneration(row, column) == press.LockGeneration &&
            grid.IsExpectedCellClickTarget(target, press.RowIdentity, press.Column, press.RowGeneration, press.Attachment);
    }

    private bool IsCurrentGridClickCandidate(GridClickCandidate candidate, DataGrid grid, Control target,
        int row, int column, long rowIdentity, long rowGeneration, long lockGeneration, long attachment,
        double x, double y) =>
        ReferenceEquals(candidate.Grid, grid) && ReferenceEquals(candidate.Target, target) &&
        candidate.RowIdentity == rowIdentity && candidate.Column == column && candidate.RowGeneration == rowGeneration &&
        candidate.LockGeneration == lockGeneration && candidate.Attachment == attachment &&
        candidate.DisableStamp.IsCurrent && candidate.OwnerDisableStamp.IsCurrent &&
        Stopwatch.GetElapsedTime(candidate.Ticks) <= TimeSpan.FromMilliseconds(500) &&
        Math.Abs(x - candidate.X) <= 8 && Math.Abs(y - candidate.Y) <= 8 &&
        !grid.IsDisposed && !target.IsDisposed && IsEnabled(grid) && IsEnabled(target) && IsInRoot(grid) &&
        grid.RowGeneration == rowGeneration && target.AttachmentVersion == attachment &&
        grid.OwnsEditor(target, out int currentRow, out int currentColumn) && currentRow == row && currentColumn == column &&
        grid.GetCellRowIdentity(currentRow) == rowIdentity && grid.GetCellLockGeneration(currentRow, currentColumn) == lockGeneration &&
        grid.IsExpectedCellClickTarget(target, rowIdentity, column, rowGeneration, attachment);

    private void CancelGridPointerCapture(GridPointerPress expected)
    {
        GridPointerPress? press = _activeGridPointerPress;
        if (press is null || !ReferenceEquals(press, expected)) return;
        _activeGridPointerPress = null;
        _activeControl = null; _activeAttachmentVersion = 0;
        if (_inputOwner == InputOwner.Mouse) SetInputOwner(InputOwner.None);
        _releaseContentPointerCapture?.Invoke();
    }

    private void ReleaseMenuBarHeaderCapture(Button header, double x, double y, MenuInputState pressedState)
    {
        if (!IsMenuInputStateCurrent(pressedState)) return;
        ClearMenuBarHeaderToolBarStamp(header);
        DisableRevisionStamp? disableStamp = _activeDisableRevisionStamp;
        long registrationId = _activeMenuBarRegistrationId;
        long attachmentVersion = _activeAttachmentVersion;
        MenuInputState origin = _activeMenuBarCaptureOriginState;
        bool activate = disableStamp?.IsCurrent == true && _activeMenuBarOperationSerial == pressedState.OperationSerial &&
            _menuBarRegistrationId == registrationId && IsMenuBarHeaderControl(header) &&
            header.AttachmentVersion == attachmentVersion && IsEnabled(header) &&
            IsPlacementHit(header, x, y) && IsMenuBarHeaderEligible(header);
        if (!IsMenuInputStateCurrent(pressedState)) return;
        header.Release(activate: false);
        if (!IsMenuInputStateCurrent(pressedState)) return;

        _activeButton = null; _activeTabHeaderGesture = null;
        _activeDatePickerCapture = null;
        _activeCalendarSnapshot = null;
        _activeControl = null;
        _activeAttachmentVersion = 0;
        _activeMenuBarRegistrationId = 0;
        _activeMenuBarOperationSerial = 0;
        _activeMenuBarCaptureState = default;
        _activeMenuBarCaptureOriginState = default;
        SetInputOwner(InputOwner.None);
        MenuInputState releasedState = pressedState with
        {
            InputOwnerValue = (int)InputOwner.None,
            ActiveControl = null,
            ActiveAttachment = 0,
            InteractionGeneration = unchecked(pressedState.InteractionGeneration + 1)
        };
        if (!SetActivePathForMenu(null, releasedState) || !IsMenuInputStateCurrent(releasedState)) return;
        bool dispatch = activate && disableStamp?.IsCurrent == true && _menuOperationSerial == pressedState.OperationSerial &&
            _menuBarRegistrationId == registrationId && header.AttachmentVersion == attachmentVersion &&
            IsMenuBarHeaderControl(header);
        if (dispatch && origin.OperationSerial == pressedState.OperationSerial)
            _menuBarPointerReturnFocusReceipt = new(header, registrationId, attachmentVersion,
                pressedState.OperationSerial, origin.Focus, origin.FocusAttachment);
        if (dispatch)
        {
            try { header.DispatchClick(); }
            finally { _menuBarPointerReturnFocusReceipt = null; }
        }
    }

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
        TabHeaderGesture? tabHeaderGestureAtAdmission = pressTargetBeforeEnsure is Button headerAtAdmission
            ? CaptureTabHeaderGesture(headerAtAdmission) : null;
        ListBox? controlSpaceList = null;
        long controlSpaceRevision = 0, controlSpaceAttachment = 0;
        ListBoxSelectionMode controlSpaceMode = ListBoxSelectionMode.Single;
        if (control && !alt && !super && pressTargetBeforeEnsure is Button controlSpaceButton &&
            ListBox.TryGetOwnedButton(controlSpaceButton, out ListBox capturedList, out _, out bool emptyControlSpace) && !emptyControlSpace)
        {
            controlSpaceList = capturedList;
            controlSpaceRevision = capturedList.Revision;
            controlSpaceAttachment = capturedList.AttachmentVersion;
            controlSpaceMode = capturedList.SelectionMode;
        }
        bool extendedListViewControlSpace = control && !alt && !super && pressTargetBeforeEnsure is ListViewRow controlSpaceViewRow &&
            controlSpaceViewRow.Item is not null && controlSpaceViewRow.Owner.SelectionMode == ListViewSelectionMode.Extended;
        ListViewCheckAdmission? spaceListViewCheckAdmissionBeforeEnsure = !extendedListViewControlSpace && pressTargetBeforeEnsure is ListViewRow spaceCheckRow &&
            spaceCheckRow.Item is { } spaceCheckItem && spaceCheckRow.Owner.CheckBoxes &&
            TryCaptureListViewCheckAdmission(spaceCheckRow, spaceCheckItem, 0, 0, pointer: false, out ListViewCheckAdmission spaceCheckAdmission)
                ? spaceCheckAdmission : null;
        ListViewRowGestureAdmission? spaceListViewGestureBeforeEnsure = pressTargetBeforeEnsure is ListViewRow spaceGestureRow &&
            spaceGestureRow.Item is { } spaceGestureItem ? CaptureListViewRowGesture(spaceGestureRow, spaceGestureItem) : null;
        CalendarButtonSnapshot? calendarPressSnapshot = pressTargetBeforeEnsure is Button calendarButton
            ? CaptureCalendarButtonSnapshot(calendarButton, requireKeyboardFocus: !_ownsRoot) : null;
        DisableRevisionStamp? pressDisableStamp = pressTargetBeforeEnsure is null ? null : CaptureDisableRevisionStamp(pressTargetBeforeEnsure);
        long inputBeforeEnsure = _inputRevision, focusBeforeEnsure = _keyboardFocusRevision, interactionBeforeEnsure = _interactionGeneration;
        long toggleCaptureBeforeEnsure = _activeToggleCaptureId;
        ToolBarStamp? toolbarSpaceStamp = !_ownsRoot && _focusedControl is Button originalFocusedButton
            ? CaptureToolBarStamp(originalFocusedButton) : null;
        if (HasTextFocus || HasSliderFocus) return;
        EnsureCurrent();
        if (_inputOwner != InputOwner.None || _dragDrop?.HasInputOperation == true || _inputRevision != inputBeforeEnsure ||
            _keyboardFocusRevision != focusBeforeEnsure || _interactionGeneration != interactionBeforeEnsure ||
            _activeToggleCaptureId != toggleCaptureBeforeEnsure ||
            !ReferenceEquals(_ownsRoot ? _spaceTarget : _focusedControl, pressTargetBeforeEnsure) ||
            controlSpaceList is { } modeGuardList && (modeGuardList.IsDisposed || modeGuardList.Revision != controlSpaceRevision ||
                modeGuardList.AttachmentVersion != controlSpaceAttachment || modeGuardList.SelectionMode != controlSpaceMode) ||
            pressDisableStamp is { IsCurrent: false } || calendarPressSnapshot is { } calendarStamp &&
            (!IsCurrentCalendarButtonMapping(calendarStamp) || !_ownsRoot && !IsCurrentCalendarKeyboardSnapshot(calendarStamp))) return;
        if (toolbarSpaceStamp is { } originalSpaceStamp && !IsToolBarStampSourceCurrent(originalSpaceStamp)) return;
        if (spaceListViewCheckAdmissionBeforeEnsure is { } currentSpaceCheckAdmission &&
            !IsCurrentListViewCheckAdmission(currentSpaceCheckAdmission, requireInputState: true))
            spaceListViewCheckAdmissionBeforeEnsure = null;
        Control? target = pressTargetBeforeEnsure;
        if (toolbarSpaceStamp is { } expectedSpaceTarget && !ReferenceEquals(target, expectedSpaceTarget.Button)) return;
        if (control && !alt && !super && target is Button listSpaceButton && ListBox.TryGetOwnedButton(listSpaceButton, out ListBox spaceList, out ListItem? spaceItem, out bool emptySpace) &&
            !emptySpace && spaceItem is not null && spaceList.SelectionMode == ListBoxSelectionMode.Extended && IsCurrentKeyboardTarget(listSpaceButton))
        {
            spaceList.ToggleFocusedSelection();
            return;
        }
        if (control && !alt && !super && target is ListViewRow viewSpaceRow && ListView.TryGetOwnedRow(viewSpaceRow, out ListView viewSpace, out _, out bool viewEmpty) &&
            !viewEmpty && viewSpace.SelectionMode == ListViewSelectionMode.Extended && IsCurrentKeyboardTarget(viewSpaceRow))
        {
            if (spaceListViewGestureBeforeEnsure is { } gesture && IsCurrentListViewRowGesture(gesture)) viewSpace.ToggleFocusedSelection();
            return;
        }
        _activeDisableRevisionStamp = pressDisableStamp;
        if (target is Control link && link is IActivationControl linkAction && IsCurrentKeyboardTarget(link))
        {
            _activeControl = link;
            _activeAttachmentVersion = link.AttachmentVersion;
            _activeActivatableControl = link;
            SetInputOwner(InputOwner.Space);
            _activeLinkInputRevision = _inputRevision;
            _activeLinkFocusRevision = _keyboardFocusRevision;
            _activeLinkInteractionGeneration = _interactionGeneration;
            _activeLinkEligibilityRevision = linkAction.InputEligibilityRevision;
            LinkCaptureSnapshot linkPress = new(link, linkAction, InputOwner.Space, _activeAttachmentVersion, _activeLinkInputRevision,
                _activeLinkFocusRevision, _activeLinkInteractionGeneration, _activeLinkEligibilityRevision);
            bool LinkPressCurrent() => IsCurrentLinkCapture(linkPress);
            if (!SetActivePathForLink(link, LinkPressCurrent)) { CancelLinkCaptureIfOwned(linkPress); return; }
            if (LinkPressCurrent()) linkAction.SetPressed(true);
            if (!LinkPressCurrent()) CancelLinkCaptureIfOwned(linkPress);
            return;
        }
        if (target is ToggleButton toggle && IsCurrentKeyboardTarget(toggle))
        {
            BeginToggleCapture(toggle, InputOwner.Space, _keyboardFocusRevision);
            return;
        }
        if (target is CheckBox checkBox && IsCurrentKeyboardTarget(checkBox))
        {
            SetInputOwner(InputOwner.Space);
            _activeControl = checkBox;
            _activeAttachmentVersion = checkBox.AttachmentVersion;
            _activeCheckBox = checkBox;
            SetActivePath(checkBox);
            checkBox.SetPressed(true);
            return;
        }
        if (target is RadioButton radio && IsCurrentKeyboardTarget(radio))
        {
            long attachment = radio.AttachmentVersion;
            if (!TryGetRadioGroupRevision(radio, attachment, out long groupRevision)) return;
            long focusRevision = _keyboardFocusRevision;
            long inputRevision = _inputRevision;
            long interactionBefore = _interactionGeneration;
            SetInputOwner(InputOwner.Space);
            _activeControl = radio;
            _activeAttachmentVersion = attachment;
            _activeRadioButton = radio;
            _activeRadioGroupRevision = groupRevision;
            _activeRadioFocusRevision = focusRevision;
            _activeRadioInputRevision = inputRevision;
            _activeRadioInteractionGeneration = unchecked(interactionBefore + 1);
            if (!IsCurrentRadioPressCapture(radio, InputOwner.Space, attachment, groupRevision,
                focusRevision, inputRevision, unchecked(interactionBefore + 1)))
            {
                CancelRadioPressIfStillOwned(radio, InputOwner.Space, unchecked(interactionBefore + 1));
                return;
            }
            SetActivePath(radio);
            if (!IsCurrentRadioPressCapture(radio, InputOwner.Space, attachment, groupRevision,
                focusRevision, inputRevision, unchecked(interactionBefore + 1)))
            {
                CancelRadioPressIfStillOwned(radio, InputOwner.Space, unchecked(interactionBefore + 1));
                return;
            }
            radio.SetPressed(true);
            if (!IsCurrentRadioPressCapture(radio, InputOwner.Space, attachment, groupRevision,
                focusRevision, inputRevision, unchecked(interactionBefore + 1)))
                CancelRadioPressIfStillOwned(radio, InputOwner.Space, unchecked(interactionBefore + 1));
            return;
        }
        if (target is ListViewRow listViewRow && listViewRow.Item is not null && IsCurrentKeyboardTarget(listViewRow))
        {
            if (spaceListViewGestureBeforeEnsure is not { } admittedGesture || !ReferenceEquals(admittedGesture.Row, listViewRow) ||
                !IsCurrentListViewRowGesture(admittedGesture)) return;
            _activeControl = listViewRow; _activeAttachmentVersion = listViewRow.AttachmentVersion;
            SetInputOwner(InputOwner.Space);
            ListViewCheckAdmission? checkAdmission = spaceListViewCheckAdmissionBeforeEnsure is { } admittedCheck &&
                ReferenceEquals(admittedCheck.Row, listViewRow) && IsCurrentListViewCheckAdmission(admittedCheck, requireInputState: false)
                    ? admittedCheck : null;
            ListViewRowGestureAdmission? gesture = admittedGesture;
            ListViewCaptureToken? capture = CaptureActiveListView(listViewRow, checkAdmission, gesture, false, control);
            if (capture is not { } token) return;
            bool PressCurrent() => IsStillOwned(token);
            if (!SetActivePathForListView(listViewRow, PressCurrent)) { CancelListViewCaptureIfOwned(token); return; }
            if (!PressCurrent()) { CancelListViewCaptureIfOwned(token); return; }
            if (!listViewRow.IsDisposed) listViewRow.SetPressed(true);
            if (!PressCurrent()) CancelListViewCaptureIfOwned(token);
            return;
        }
        Button? button = target as Button;
        if (button is null || !IsInRoot(button) || !_controls.Contains(button, ReferenceEqualityComparer.Instance) || !IsEnabled(button)) return;
        if (FindCalendar(button) is not null && CalendarNavigationTarget(button) && calendarPressSnapshot is null) return;
        if (IsTreeEmptyButton(button) || IsNonItemListButton(button)) return;
        if (IsMenuBarHeaderControl(button))
        {
            MenuInputState originState = CaptureMenuInputState();
            long operationSerial = ReserveMenuOperation();
            _activeMenuBarRegistrationId = _menuBarRegistrationId;
            _activeMenuBarOperationSerial = operationSerial;
            SetInputOwner(InputOwner.Space);
            _activeControl = button;
            _activeAttachmentVersion = button.AttachmentVersion;
            _activeButton = button;
            if (toolbarSpaceStamp is { } menuStamp)
                InstallToolBarCapture(menuStamp, _focusedControl, menuStamp.SourceFocusRevision, menuStamp.SourceInputRevision,
                    unchecked(menuStamp.SourceInteractionGeneration + 1), InputOwner.Space);
            MenuInputState activeState = CaptureMenuInputState();
            _activeMenuBarCaptureState = activeState;
            _activeMenuBarCaptureOriginState = originState;
            bool menuPathCurrent = toolbarSpaceStamp is { } toolbarMenuStamp
                ? IsCurrentToolBarCapture(toolbarMenuStamp) && SetToolBarActivePath(toolbarMenuStamp, button) && IsMenuInputStateCurrent(activeState)
                : SetActivePathForMenu(button, activeState);
            if (!menuPathCurrent)
            { if (toolbarSpaceStamp is { } oldStamp && IsSameActiveToolBarStamp(oldStamp)) CancelToolBarCapture(oldStamp, reconciliation: true); return; }
            button.Press();
            if (toolbarSpaceStamp is { } menuPressedStamp && !IsCurrentToolBarCapture(menuPressedStamp))
            { if (IsSameActiveToolBarStamp(menuPressedStamp)) CancelToolBarCapture(menuPressedStamp, reconciliation: true); return; }
            _ = IsMenuInputStateCurrent(activeState) && IsMenuBarHeaderEligible(button);
            return;
        }
        if (tabHeaderGestureAtAdmission is not null && !IsCurrentTabHeaderGesture(tabHeaderGestureAtAdmission)) return;
        SetInputOwner(InputOwner.Space);
        _activeControl = button;
        _activeAttachmentVersion = button.AttachmentVersion;
        _activeButton = button;
        _activeTabHeaderGesture = tabHeaderGestureAtAdmission;
        TabHeaderGesture? pressHeaderGesture = _activeTabHeaderGesture;
        bool PressHeaderGestureCurrent() => pressHeaderGesture is null
            ? _activeTabHeaderGesture is null
            : ReferenceEquals(_activeTabHeaderGesture, pressHeaderGesture) && IsCurrentTabHeaderGesture(pressHeaderGesture);
        void RetireOriginalHeaderPress()
        {
            if (pressHeaderGesture is not null && ReferenceEquals(_activeTabHeaderGesture, pressHeaderGesture))
                CancelInput(reconciliation: true);
        }
        _activeCalendarSnapshot = calendarPressSnapshot;
        if (toolbarSpaceStamp is { } spaceStamp)
            InstallToolBarCapture(spaceStamp, _focusedControl, spaceStamp.SourceFocusRevision, spaceStamp.SourceInputRevision,
                unchecked(spaceStamp.SourceInteractionGeneration + 1), InputOwner.Space);
        CaptureActiveTree(button, 0, 0, pointer: false);
        CaptureActiveList(button, 0, 0, pointer: false);
        if (toolbarSpaceStamp is { } activeSpaceStamp)
        {
            if (!IsCurrentToolBarCapture(activeSpaceStamp) || !SetToolBarActivePath(activeSpaceStamp, button))
            { if (IsSameActiveToolBarStamp(activeSpaceStamp)) CancelToolBarCapture(activeSpaceStamp, reconciliation: true); return; }
        }
        else SetActivePath(button);
        if (!PressHeaderGestureCurrent()) { RetireOriginalHeaderPress(); return; }
        button.Press();
        if (!PressHeaderGestureCurrent()) { RetireOriginalHeaderPress(); return; }
        if (calendarPressSnapshot is { } pressedCalendarSnapshot &&
            (!Nullable.Equals(_activeCalendarSnapshot, calendarPressSnapshot) || !IsCurrentCalendarKeyboardSnapshot(pressedCalendarSnapshot)))
        { if (_inputOwner == InputOwner.Space && Nullable.Equals(_activeCalendarSnapshot, calendarPressSnapshot)) CancelInput(reconciliation: true); return; }
        if (toolbarSpaceStamp is { } pressedSpaceStamp && !IsCurrentToolBarCapture(pressedSpaceStamp))
        { if (IsSameActiveToolBarStamp(pressedSpaceStamp)) CancelToolBarCapture(pressedSpaceStamp, reconciliation: true); return; }
    }

    internal bool ListBoxSelectAllKey(bool control, bool alt, bool super)
    {
        VerifyOwnerThread();
        if (control && !alt && !super && _keyboardFocused && _inputOwner == InputOwner.None && _focusedControl is ListViewRow viewRow &&
            ListView.TryGetOwnedRow(viewRow, out ListView view, out _, out bool header) && !header && view.SelectionMode == ListViewSelectionMode.Extended)
        {
            long viewFocusRevision = _keyboardFocusRevision, viewInputRevision = _inputRevision, viewInteraction = _interactionGeneration;
            long viewRevision = view.Revision, viewAttachment = view.AttachmentVersion, viewRowAttachment = viewRow.AttachmentVersion;
            DisableRevisionStamp? viewDisable = CaptureDisableRevisionStamp(viewRow);
            EnsureCurrent();
            if (_disposed || !_keyboardFocused || !ReferenceEquals(_focusedControl, viewRow) || _inputOwner != InputOwner.None ||
                _keyboardFocusRevision != viewFocusRevision || _inputRevision != viewInputRevision || _interactionGeneration != viewInteraction ||
                viewDisable is { IsCurrent: false } || view.IsDisposed || view.Revision != viewRevision || view.AttachmentVersion != viewAttachment ||
                viewRow.IsDisposed || viewRow.AttachmentVersion != viewRowAttachment || !IsCurrentKeyboardTarget(viewRow)) return true;
            view.SelectAllEligible(); return true;
        }
        if (!control || alt || super || !_keyboardFocused || _inputOwner != InputOwner.None || _focusedControl is not Button button ||
            !ListBox.TryGetOwnedButton(button, out ListBox list, out _, out _)) return false;
        long focusRevision = _keyboardFocusRevision, inputRevision = _inputRevision, interaction = _interactionGeneration;
        long ownerRevision = list.Revision, ownerAttachment = list.AttachmentVersion, buttonAttachment = button.AttachmentVersion;
        ListBoxSelectionMode mode = list.SelectionMode;
        DisableRevisionStamp? disable = CaptureDisableRevisionStamp(button);
        EnsureCurrent();
        if (_disposed || !_keyboardFocused || !ReferenceEquals(_focusedControl, button) || _inputOwner != InputOwner.None ||
            _keyboardFocusRevision != focusRevision || _inputRevision != inputRevision || _interactionGeneration != interaction ||
            disable is { IsCurrent: false } || list.IsDisposed || list.AttachmentVersion != ownerAttachment || list.Revision != ownerRevision ||
            button.IsDisposed || button.AttachmentVersion != buttonAttachment || mode != ListBoxSelectionMode.Extended || list.SelectionMode != mode ||
            !IsCurrentKeyboardTarget(button)) return false;
        if (
            !IsTypeAheadOwnerEligible(list) || !IsTypeAheadControlEligible(button)) return true;
        list.SelectAllEligible();
        return true;
    }

    internal bool MoveFocusedDropDownSelection(bool forward)
    {
        VerifyOwnerThread(); ThrowIfDisposed();
        (_focusedControl as DropDownList)?.ResetTypeAhead();
        EnsureCurrent();
        if (!_keyboardFocused || _focusedControl is not DropDownList list || _inputOwner != InputOwner.None ||
            !IsCurrentKeyboardTarget(list)) return false;
        if (list.Options.Count == 0) return true;
        int next = list.SelectedIndex < 0 ? 0 : Math.Clamp(list.SelectedIndex + (forward ? 1 : -1), 0, list.Options.Count - 1);
        if (next >= 0) list.SelectedIndex = next;
        return true;
    }

    internal void SpaceReleased()
    {
        VerifyOwnerThread(); ThrowIfDisposed();
        TabHeaderGesture? tabHeaderGestureAtRelease = _activeTabHeaderGesture;
        bool listCheckClickAdmitted = false;
        bool treeCheckClickAdmitted = false;
        CalendarButtonSnapshot? calendarSnapshotBeforeEnsure = _activeCalendarSnapshot;
        DisableRevisionStamp? releaseDisableStamp = _activeDisableRevisionStamp;
        if (_inputOwner == InputOwner.Space && releaseDisableStamp is { IsCurrent: false })
        { CancelInput(reconciliation: true); return; }
        InputOwner toggleOwnerBeforeEnsure = _inputOwner;
        ToggleButton? toggleBeforeEnsure = _activeToggleButton;
        ToggleCapture toggleCaptureBeforeEnsure = toggleBeforeEnsure is null ? default : CurrentToggleCapture(toggleBeforeEnsure);
        long toggleCaptureIdBeforeEnsure = _activeToggleCaptureId;
        long inputBeforeToggleEnsure = _inputRevision, focusBeforeToggleEnsure = _keyboardFocusRevision;
        long interactionBeforeToggleEnsure = _interactionGeneration;
        ListViewCaptureToken? listViewBeforeEnsure = CurrentListViewCaptureToken();
        ListBox? listCheckOwnerBeforeEnsure = _activeListCapture;
        ListItem? listCheckItemBeforeEnsure = _activeListCaptureItem;
        Button? listCheckRowBeforeEnsure = _activeListCaptureRow;
        long listCheckRevisionBeforeEnsure = _activeListCaptureRevision;
        long listCheckOwnerAttachmentBeforeEnsure = _activeListCaptureAttachment;
        long listCheckRowAttachmentBeforeEnsure = _activeListCaptureRowAttachment;
        ListItem[] listCheckSelectionBeforeEnsure = _activeListCaptureSelection;
        ListItem? listCheckAnchorBeforeEnsure = _activeListCaptureAnchor;
        TypeAheadEligibilitySnapshot? listCheckEligibilityBeforeSelection = null;
        bool listCheckShiftBeforeEnsure = _activeListCaptureShift, listCheckControlBeforeEnsure = _activeListCaptureControl;
        bool listCheckModeBeforeEnsure = _activeListCaptureCheckBoxes;
        bool listCheckValueBeforeEnsure = _activeListCaptureChecked;
        bool listCheckToggleIntentBeforeEnsure = _activeListToggleIntent;
        TreeView? treeCheckOwnerBeforeEnsure = _activeTreeCapture;
        TreeNode? treeCheckNodeBeforeEnsure = _activeTreeCaptureNode;
        Button? treeCheckRowBeforeEnsure = _activeTreeCaptureRow;
        long treeCheckRevisionBeforeEnsure = _activeTreeCaptureRevision;
        long treeCheckOwnerAttachmentBeforeEnsure = _activeTreeCaptureAttachment;
        long treeCheckRowAttachmentBeforeEnsure = _activeTreeCaptureRowAttachment;
        TreeNode? treeCheckSelectionBeforeEnsure = _activeTreeCaptureSelection;
        bool treeCheckModeBeforeEnsure = _activeTreeCaptureCheckBoxes;
        bool treeCheckValueBeforeEnsure = _activeTreeCaptureChecked;
        bool treeCheckToggleIntentBeforeEnsure = _activeTreeToggleIntent;
        ToolBarStamp? toolbarReleaseStamp = _activeToolBarStamp;
        Control? toolbarReleaseFocus = _focusedControl;
        long toolbarReleaseFocusAttachment = toolbarReleaseFocus?.AttachmentVersion ?? 0;
        long toolbarReleaseFocusRevision = _keyboardFocusRevision;
        long toolbarReleaseInputRevision = _inputRevision;
        long toolbarReleaseInteraction = _interactionGeneration;
        InputOwner toolbarReleaseInputOwner = _inputOwner;
        LinkCaptureSnapshot? linkBeforeEnsure = CaptureLinkOperation(InputOwner.Space);
        Button? menuHeader = _activeButton is { } header && IsMenuBarHeaderControl(header) ? header : null;
        if (menuHeader is not null && _inputOwner != InputOwner.Space) return;
        MenuInputState menuState = _activeMenuBarCaptureState;
        if (menuHeader is not null && !IsMenuInputStateCurrent(menuState)) return;
        EnsureCurrent();
        if (listCheckOwnerBeforeEnsure is { } initialListOwner && !initialListOwner.IsDisposed &&
            initialListOwner.GetTypeAheadEligibility?.Invoke(initialListOwner) is { } capturedListEligibility)
            listCheckEligibilityBeforeSelection = capturedListEligibility.Snapshot;
        if (toggleOwnerBeforeEnsure == InputOwner.Space && releaseDisableStamp is { IsCurrent: false })
        {
            if (Nullable.Equals(_activeDisableRevisionStamp, releaseDisableStamp)) CancelInput(reconciliation: true);
            return;
        }
        if (calendarSnapshotBeforeEnsure is { } calendarPress &&
            (!Nullable.Equals(_activeCalendarSnapshot, calendarSnapshotBeforeEnsure) || !IsCurrentCalendarKeyboardSnapshot(calendarPress)))
        { if (_inputOwner == InputOwner.Space && Nullable.Equals(_activeCalendarSnapshot, calendarSnapshotBeforeEnsure)) CancelInput(reconciliation: true); return; }
        if (_activeToggleCaptureId != toggleCaptureIdBeforeEnsure || !ReferenceEquals(_activeToggleButton, toggleBeforeEnsure) ||
            toggleBeforeEnsure is not null && (_inputOwner != toggleOwnerBeforeEnsure || _inputRevision != inputBeforeToggleEnsure ||
                _keyboardFocusRevision != focusBeforeToggleEnsure || _interactionGeneration != interactionBeforeToggleEnsure ||
                !IsCurrentToggleCapture(toggleCaptureBeforeEnsure))) return;
        if (listViewBeforeEnsure is { } listViewTokenBeforeEnsure &&
            (!IsSameActiveListViewCapture(listViewTokenBeforeEnsure) || !IsStillOwned(listViewTokenBeforeEnsure)))
        { CancelListViewCaptureIfOwned(listViewTokenBeforeEnsure); return; }
        if (toolbarReleaseStamp is { } originalToolbarRelease)
        {
            if (!IsSameActiveToolBarStamp(originalToolbarRelease)) return;
            bool sourceReleaseCurrent = ReferenceEquals(_focusedControl, toolbarReleaseFocus) &&
                (toolbarReleaseFocus is null || !toolbarReleaseFocus.IsDisposed && toolbarReleaseFocus.AttachmentVersion == toolbarReleaseFocusAttachment) &&
                _keyboardFocusRevision == toolbarReleaseFocusRevision && _inputRevision == toolbarReleaseInputRevision &&
                _interactionGeneration == toolbarReleaseInteraction && _inputOwner == toolbarReleaseInputOwner;
            if (!sourceReleaseCurrent || !IsCurrentToolBarCapture(originalToolbarRelease))
            { if (IsSameActiveToolBarStamp(originalToolbarRelease)) CancelToolBarCapture(originalToolbarRelease, reconciliation: true); return; }
        }
        else if (_activeToolBarStamp is not null) return;
        if (linkBeforeEnsure is { } linkSnapshotBeforeRelease && !IsCurrentLinkCapture(linkSnapshotBeforeRelease))
        {
            CancelLinkCaptureIfOwned(linkSnapshotBeforeRelease);
            return;
        }
        if (menuHeader is not null)
        {
            if (!ReferenceEquals(_activeButton, menuHeader) || _activeMenuBarRegistrationId != _menuBarRegistrationId ||
                _activeMenuBarOperationSerial != menuState.OperationSerial || !IsMenuInputStateCurrent(menuState)) return;
            ReleaseMenuBarHeaderSpace(menuHeader, menuState);
            return;
        }
        if (_inputOwner != InputOwner.Space) return;
        if (_activeToggleButton is { } toggle)
        {
            ToggleCapture capture = toggleCaptureBeforeEnsure;
            if (!ReferenceEquals(toggle, capture.Button) || !IsCurrentToggleCapture(capture)) return;
            _activeToggleButton = null;
            _activeToggleFocusRevision = _activeToggleInputRevision = _activeToggleInteractionGeneration = 0;
            _activeToggleCaptureId = 0;
            _activeControl = null;
            SetInputOwner(InputOwner.None);
            long releasedInteraction = _interactionGeneration;
            if (!toggle.IsDisposed && toggle.IsAttached && _controls.Contains(toggle, ReferenceEqualityComparer.Instance)) toggle.SetPressed(false);
            bool RetiredSpacePathCurrent() => !_disposed && _inputOwner == InputOwner.None && _activeToggleButton is null &&
                _activeControl is null && _interactionGeneration == releasedInteraction &&
                _keyboardFocusRevision == capture.FocusRevision && _inputRevision == capture.InputRevision;
            if (!SetActivePathForCombo(null, RetiredSpacePathCurrent)) return;
            if (releaseDisableStamp?.IsCurrent != true || !IsCurrentToggleRelease(toggle, capture, releasedInteraction) || !_keyboardFocused ||
                !ReferenceEquals(_focusedControl, toggle) || !IsCurrentKeyboardTarget(toggle, capture.AttachmentVersion)) return;
            toggle.ToggleFromInput();
            return;
        }
        if (_activeCheckBox is { } checkBox)
        {
            long attachmentVersion = _activeAttachmentVersion;
            _activeCheckBox = null;
            _activeControl = null;
            SetInputOwner(InputOwner.None);
            SetActivePath(null);
            if (!checkBox.IsDisposed && checkBox.IsAttached && _controls.Contains(checkBox, ReferenceEqualityComparer.Instance)) checkBox.SetPressed(false);
            bool stillKeyboardTarget = _ownsRoot
                ? ReferenceEquals(_spaceTarget, checkBox)
                : _keyboardFocused && ReferenceEquals(_focusedControl, checkBox) && IsFocusedCurrent(checkBox);
            if (releaseDisableStamp?.IsCurrent == true && _inputOwner == InputOwner.None && _activeCheckBox is null && stillKeyboardTarget &&
                IsCurrentKeyboardTarget(checkBox, attachmentVersion)) checkBox.ToggleFromInput();
            return;
        }
        if (_activeRadioButton is { } radio)
        {
            long attachment = _activeAttachmentVersion;
            long groupRevision = _activeRadioGroupRevision;
            long focusRevision = _activeRadioFocusRevision;
            long inputRevision = _activeRadioInputRevision;
            long interaction = _activeRadioInteractionGeneration;
            long interactionBeforeCleanup = _interactionGeneration;
            bool stillKeyboardTarget = _keyboardFocused && ReferenceEquals(_focusedControl, radio) && IsFocusedCurrent(radio);
            _activeRadioButton = null;
            _activeRadioGroupRevision = 0;
            _activeRadioInputRevision = 0;
            _activeControl = null;
            SetInputOwner(InputOwner.None);
            long expectedInteraction = unchecked(interactionBeforeCleanup + 1);
            bool radioContinuationAfterPressedCleanup = true;
            if (!radio.IsDisposed && radio.IsAttached && _controls.Contains(radio, ReferenceEqualityComparer.Instance))
            {
                radio.SetPressed(false);
                radioContinuationAfterPressedCleanup = interactionBeforeCleanup == interaction && stillKeyboardTarget &&
                    IsCurrentRadioReleaseContinuation(radio, attachment, groupRevision, focusRevision, inputRevision,
                        expectedInteraction, requireKeyboardFocus: true);
            }
            if (!radioContinuationAfterPressedCleanup && (_inputOwner != InputOwner.None || _activeControl is not null)) return;
            SetActivePath(null);
            if (releaseDisableStamp?.IsCurrent == true && radioContinuationAfterPressedCleanup && interactionBeforeCleanup == interaction && stillKeyboardTarget &&
                IsCurrentRadioReleaseContinuation(radio, attachment, groupRevision, focusRevision, inputRevision,
                    expectedInteraction, requireKeyboardFocus: true))
                radio.SelectFromInput();
            return;
        }
        if (linkBeforeEnsure is { } releasedLinkSnapshot)
        {
            Control link = releasedLinkSnapshot.Control;
            bool activateLink = releaseDisableStamp?.IsCurrent == true && IsEnabled(link) && IsInRoot(link) && _controls.Contains(link, ReferenceEqualityComparer.Instance) &&
                IsCurrentLinkCapture(releasedLinkSnapshot) &&
                (_ownsRoot ? ReferenceEquals(_spaceTarget, link) :
                    _keyboardFocused && ReferenceEquals(_focusedControl, link) && IsFocusedCurrent(link));
            _activeActivatableControl = null;
            _activeControl = null;
            _activeAttachmentVersion = 0;
            SetInputOwner(InputOwner.None);
            long releasedInteraction = _interactionGeneration;
            _activeLinkInputRevision = _activeLinkFocusRevision = _activeLinkInteractionGeneration = _activeLinkEligibilityRevision = 0;
            bool PathCleanupCurrent() => !_disposed && _inputOwner == InputOwner.None &&
                _interactionGeneration == releasedInteraction && _activeControl is null && _activeActivatableControl is null;
            releasedLinkSnapshot.Action.SetPressed(false);
            if (PathCleanupCurrent()) SetActivePathForLink(null, PathCleanupCurrent);
            if (!activateLink || !IsLinkReleaseEligible(releasedLinkSnapshot, releasedInteraction, requireFocus: !_ownsRoot)) return;
            if (activateLink) releasedLinkSnapshot.Action.DispatchActivation();
            return;
        }
        if (_activeControl is ListViewRow listViewRow)
        {
            ListViewCaptureToken? captured = CurrentListViewCaptureToken();
            if (captured is not { } token || listViewBeforeEnsure is not { } originalToken || token != originalToken ||
                !IsSameActiveListViewCapture(token) || !ReferenceEquals(token.Row, listViewRow)) return;
            bool current = IsStillOwned(token) && _keyboardFocused && ReferenceEquals(_focusedControl, listViewRow) && IsCurrentKeyboardTarget(listViewRow);
            long focusRevision = _keyboardFocusRevision, inputRevision = _inputRevision, interaction = _interactionGeneration;
            ClearActiveListViewCapture(); _activeControl = null; _activeAttachmentVersion = 0; SetInputOwner(InputOwner.None);
            long expectedInteraction = unchecked(interaction + 1);
            if (!listViewRow.IsDisposed && listViewRow.AttachmentVersion == token.RowAttachment) listViewRow.SetPressed(false);
            bool ReleaseCleanupCurrent() => IsRetiredListViewPathCleanupCurrent(token, inputRevision, focusRevision, expectedInteraction);
            if (ReleaseCleanupCurrent()) SetActivePathForListView(null, ReleaseCleanupCurrent);
            bool ActivationCurrent() => releaseDisableStamp?.IsCurrent == true && current && IsRetiredListViewPathCurrent(token, inputRevision, focusRevision, expectedInteraction) &&
                ReferenceEquals(_focusedControl, listViewRow) && token.View.Owns(token.Item);
            if (!ActivationCurrent()) return;
            try { EnsureCurrent(); }
            catch (ObjectDisposedException) when (_disposed) { return; }
            if (_disposed || !ActivationCurrent() || _modelDirty || !IsCurrentKeyboardTarget(listViewRow)) return;
            ListViewCheckAdmission? checkAdmission = token.CheckAdmission is { ToggleIntent: true } admittedCheck ? admittedCheck : null;
            if (checkAdmission is not null)
            {
                if (!TryRevealListViewCheckTarget(token, checkAdmission, inputRevision, focusRevision, expectedInteraction,
                    releaseDisableStamp, out ListViewCheckAdmission settledAdmission)) return;
                checkAdmission = settledAdmission;
            }
            bool alreadySingleton = token.View.SelectedItems.Count == 1 && ReferenceEquals(token.View.SelectedItems[0], token.Item) &&
                ReferenceEquals(token.View.SelectionAnchor, token.Item);
            long expectedViewRevision = token.View.Revision + (alreadySingleton ? 0 : 1);
            long expectedCheckSelectionRevision = _listViewCheckSelectionRevision;
            bool selectionReceiptValid = true;
            void SelectionCheckpoint(int ownNotifications)
            {
                expectedCheckSelectionRevision = unchecked(expectedCheckSelectionRevision + ownNotifications);
                if (selectionReceiptValid && (_listViewCheckSelectionRevision != expectedCheckSelectionRevision ||
                    !IsCurrentListViewCheckSelectionReceipt(token, checkAdmission!, expectedViewRevision, inputRevision, focusRevision,
                        expectedInteraction, releaseDisableStamp))) selectionReceiptValid = false;
            }
            token.View.SelectFromInput(token.Item, checkAdmission is null && token.Shift, checkAdmission is null && token.Control,
                checkAdmission is null ? null : SelectionCheckpoint);
            if (checkAdmission is not null)
            {
                SelectionCheckpoint(0);
                try { EnsureCurrent(); }
                catch (ObjectDisposedException) when (_disposed) { return; }
                if (selectionReceiptValid && IsCurrentRetiredListViewCheckPath(token, checkAdmission, expectedViewRevision,
                    expectedCheckSelectionRevision, inputRevision, focusRevision,
                    expectedInteraction, releaseDisableStamp) && token.Item.RawIsChecked == checkAdmission.IsChecked)
                    token.Item.IsChecked = !checkAdmission.IsChecked;
            }
            return;
        }
        if (_activeButton is not { } button) return;
        long buttonAttachment = _activeAttachmentVersion;
        CalendarButtonSnapshot? releasedCalendarSnapshot = _activeCalendarSnapshot;
        bool activate = releaseDisableStamp?.IsCurrent == true && IsCurrentTabHeaderGesture(tabHeaderGestureAtRelease) && IsEnabled(button) && IsCurrentActiveButtonToolBar(button) && IsCurrentActiveTreeCapture() && IsCurrentActiveListCapture() &&
            (releasedCalendarSnapshot is not { } calendarStamp || IsCurrentCalendarKeyboardSnapshot(calendarStamp));
        if (toolbarReleaseStamp is { } toolbarStamp)
        {
            CompleteToolBarRelease(toolbarStamp, activate, activationCurrent: () => releaseDisableStamp?.IsCurrent == true);
            return;
        }
        _activeButton = null; _activeTabHeaderGesture = null;
        _activeDatePickerCapture = null;
        _activeCalendarSnapshot = null;
        ClearActiveButtonToolBar();
        _activeMenuBarFocusRevision = _activeMenuBarInputRevision = _activeMenuBarInteractionGeneration = 0;
        _activeMenuBarRegistrationId = _activeMenuBarOperationSerial = 0;
        _activeMenuBarCaptureState = default;
        _activeMenuBarCaptureOriginState = default;
        long inputRevisionBeforeCleanup = _inputRevision;
        long focusRevisionBeforeCleanup = _keyboardFocusRevision;
        long expectedInteractionAfterCleanup = unchecked(_interactionGeneration + 1);
        ClearActiveTreeCapture();
        ClearActiveListCapture();
        _activeControl = null;
        SetInputOwner(InputOwner.None);
        SetActivePath(null);
        bool RetiredButtonReleaseCurrent() => !_disposed && _inputOwner == InputOwner.None &&
            _activeControl is null && _activeButton is null && _interactionGeneration == expectedInteractionAfterCleanup &&
            !button.IsDisposed && button.AttachmentVersion == buttonAttachment &&
            _controls.Contains(button, ReferenceEqualityComparer.Instance);
        if (RetiredButtonReleaseCurrent())
            button.Release(activate, () =>
            {
                bool current = RetiredButtonReleaseCurrent() && IsCurrentTabHeaderGesture(tabHeaderGestureAtRelease) && _inputRevision == inputRevisionBeforeCleanup &&
                    _keyboardFocusRevision == focusRevisionBeforeCleanup && releaseDisableStamp?.IsCurrent == true &&
                    (releasedCalendarSnapshot is not { } releasedCalendarStamp || IsCurrentCalendarKeyboardSnapshot(releasedCalendarStamp));
                bool listToggleCurrent = listCheckToggleIntentBeforeEnsure && listCheckModeBeforeEnsure &&
                    ReferenceEquals(button, listCheckRowBeforeEnsure) && listCheckOwnerBeforeEnsure is { } checkOwner &&
                    listCheckItemBeforeEnsure is { } checkItem && !checkOwner.IsDisposed &&
                    IsEnabled(checkOwner) && IsEnabled(button) &&
                    checkOwner.AttachmentVersion == listCheckOwnerAttachmentBeforeEnsure && checkOwner.Revision == listCheckRevisionBeforeEnsure &&
                    checkOwner.CheckBoxes == listCheckModeBeforeEnsure && checkOwner.SelectedItems.SequenceEqual(listCheckSelectionBeforeEnsure, ReferenceEqualityComparer.Instance) &&
                    ReferenceEquals(checkOwner.SelectionAnchor, listCheckAnchorBeforeEnsure) &&
                    checkOwner.Owns(checkItem) && checkItem.IsChecked == listCheckValueBeforeEnsure &&
                    !button.IsDisposed && button.AttachmentVersion == listCheckRowAttachmentBeforeEnsure &&
                    ListBox.TryGetOwnedButton(button, out ListBox mappedOwner, out ListItem? mappedItem, out bool empty) &&
                    ReferenceEquals(mappedOwner, checkOwner) && ReferenceEquals(mappedItem, checkItem) && !empty &&
                    _keyboardFocused && ReferenceEquals(_focusedControl, button) && IsCurrentKeyboardTarget(button, buttonAttachment);
                listCheckClickAdmitted = current && listToggleCurrent;
                bool treeToggleCurrent = treeCheckToggleIntentBeforeEnsure && treeCheckModeBeforeEnsure &&
                    ReferenceEquals(button, treeCheckRowBeforeEnsure) && treeCheckOwnerBeforeEnsure is { } checkTree &&
                    treeCheckNodeBeforeEnsure is { } checkNode && !checkTree.IsDisposed && IsEnabled(checkTree) && IsEnabled(button) &&
                    checkTree.AttachmentVersion == treeCheckOwnerAttachmentBeforeEnsure && checkTree.Revision == treeCheckRevisionBeforeEnsure &&
                    checkTree.CheckBoxes == treeCheckModeBeforeEnsure && checkTree.SelectedNode == treeCheckSelectionBeforeEnsure &&
                    checkTree.Owns(checkNode) && checkNode.IsChecked == treeCheckValueBeforeEnsure &&
                    !button.IsDisposed && button.AttachmentVersion == treeCheckRowAttachmentBeforeEnsure &&
                    TreeView.TryGetOwnedButton(button, out TreeView mappedTree, out TreeNode? mappedNode, out bool disclosure) &&
                    ReferenceEquals(mappedTree, checkTree) && ReferenceEquals(mappedNode, checkNode) && !disclosure &&
                    _keyboardFocused && ReferenceEquals(_focusedControl, button) && IsCurrentKeyboardTarget(button, buttonAttachment);
                treeCheckClickAdmitted = current && treeToggleCurrent;
                return current;
            });
        bool listCheckEligibleAfterSelection = false;
        if (listCheckClickAdmitted && listCheckOwnerBeforeEnsure is { } eligibilityOwner && listCheckItemBeforeEnsure is { } eligibilityItem &&
            listCheckEligibilityBeforeSelection is { } originalEligibility)
        {
            EnsureCurrent();
            if (!eligibilityOwner.IsDisposed && eligibilityOwner.GetTypeAheadEligibility?.Invoke(eligibilityOwner) is { } currentEligibility)
                listCheckEligibleAfterSelection = originalEligibility.Matches(currentEligibility.Snapshot) && currentEligibility.EligibleItems.Contains(eligibilityItem, ReferenceEqualityComparer.Instance);
        }
        if (listCheckEligibleAfterSelection && listCheckOwnerBeforeEnsure is { } owner && listCheckItemBeforeEnsure is { } item &&
            listCheckRowBeforeEnsure is { } row && !_disposed && _inputOwner == InputOwner.None &&
            _activeControl is null && _activeButton is null && _interactionGeneration == expectedInteractionAfterCleanup &&
            _inputRevision == inputRevisionBeforeCleanup && _keyboardFocusRevision == focusRevisionBeforeCleanup &&
            releaseDisableStamp?.IsCurrent == true && _keyboardFocused && ReferenceEquals(_focusedControl, row) &&
            IsCurrentKeyboardTarget(row, listCheckRowAttachmentBeforeEnsure) && IsEnabled(owner) && IsEnabled(row) && !owner.IsDisposed &&
            owner.AttachmentVersion == listCheckOwnerAttachmentBeforeEnsure &&
            owner.Revision == unchecked(listCheckRevisionBeforeEnsure + (listCheckSelectionBeforeEnsure.Length == 1 && ReferenceEquals(listCheckSelectionBeforeEnsure[0], item) ? 0 : 1)) &&
            owner.CheckBoxes == listCheckModeBeforeEnsure && owner.SelectedItems.Count == 1 && ReferenceEquals(owner.SelectedItem, item) && owner.Owns(item) &&
            ReferenceEquals(owner.SelectionAnchor, item) &&
            item.IsChecked == listCheckValueBeforeEnsure && !row.IsDisposed && row.AttachmentVersion == listCheckRowAttachmentBeforeEnsure &&
            ListBox.TryGetOwnedButton(row, out ListBox finalOwner, out ListItem? finalItem, out bool finalEmpty) &&
            ReferenceEquals(finalOwner, owner) && ReferenceEquals(finalItem, item) && !finalEmpty)
            item.IsChecked = !listCheckValueBeforeEnsure;
        if (treeCheckClickAdmitted)
        {
            try { EnsureCurrent(); }
            catch (ObjectDisposedException) when (_disposed) { return; }
        }
        if (treeCheckClickAdmitted && treeCheckOwnerBeforeEnsure is { } treeOwner && treeCheckNodeBeforeEnsure is { } treeNode &&
            treeCheckRowBeforeEnsure is { } treeRow && !_disposed && _inputOwner == InputOwner.None && _activeControl is null &&
            _activeButton is null && _interactionGeneration == expectedInteractionAfterCleanup &&
            _inputRevision == inputRevisionBeforeCleanup && _keyboardFocusRevision == focusRevisionBeforeCleanup &&
            releaseDisableStamp?.IsCurrent == true && _keyboardFocused && ReferenceEquals(_focusedControl, treeRow) &&
            IsCurrentKeyboardTarget(treeRow, treeCheckRowAttachmentBeforeEnsure) && IsEnabled(treeOwner) && IsEnabled(treeRow) &&
            !treeOwner.IsDisposed && treeOwner.AttachmentVersion == treeCheckOwnerAttachmentBeforeEnsure &&
            treeOwner.Revision == unchecked(treeCheckRevisionBeforeEnsure + (ReferenceEquals(treeCheckSelectionBeforeEnsure, treeNode) ? 0 : 1)) &&
            treeOwner.CheckBoxes == treeCheckModeBeforeEnsure && ReferenceEquals(treeOwner.SelectedNode, treeNode) &&
            treeOwner.Owns(treeNode) && treeNode.IsChecked == treeCheckValueBeforeEnsure && !treeRow.IsDisposed &&
            treeRow.AttachmentVersion == treeCheckRowAttachmentBeforeEnsure &&
            !_modelDirty && IsVisibleForInput(treeRow) && HasPlacement(treeRow) &&
            TreeView.TryGetOwnedButton(treeRow, out TreeView finalTree, out TreeNode? finalNode, out bool finalDisclosure) &&
            ReferenceEquals(finalTree, treeOwner) && ReferenceEquals(finalNode, treeNode) && !finalDisclosure)
            treeNode.IsChecked = !treeCheckValueBeforeEnsure;
    }

    private void ReleaseMenuBarHeaderSpace(Button header, MenuInputState pressedState)
    {
        if (!IsMenuInputStateCurrent(pressedState)) return;
        ClearMenuBarHeaderToolBarStamp(header);
        DisableRevisionStamp? disableStamp = _activeDisableRevisionStamp;
        long registrationId = _activeMenuBarRegistrationId;
        long attachment = _activeAttachmentVersion;
        bool activate = disableStamp?.IsCurrent == true && _keyboardFocused && ReferenceEquals(_focusedControl, header) &&
            _menuOperationSerial == pressedState.OperationSerial && _menuBarRegistrationId == registrationId &&
            header.AttachmentVersion == attachment && IsEnabled(header);
        header.Release(activate: false);
        if (!IsMenuInputStateCurrent(pressedState)) return;
        _activeButton = null; _activeTabHeaderGesture = null;
        _activeDatePickerCapture = null;
        _activeCalendarSnapshot = null;
        _activeControl = null;
        _activeAttachmentVersion = 0;
        _activeMenuBarRegistrationId = 0;
        _activeMenuBarOperationSerial = 0;
        _activeMenuBarCaptureState = default;
        _activeMenuBarCaptureOriginState = default;
        SetInputOwner(InputOwner.None);
        MenuInputState releasedState = pressedState with
        {
            InputOwnerValue = (int)InputOwner.None,
            ActiveControl = null,
            ActiveAttachment = 0,
            InteractionGeneration = unchecked(pressedState.InteractionGeneration + 1)
        };
        if (!SetActivePathForMenu(null, releasedState) || !IsMenuInputStateCurrent(releasedState)) return;
        if (activate && disableStamp?.IsCurrent == true && _menuOperationSerial == pressedState.OperationSerial &&
            _menuBarRegistrationId == registrationId && header.AttachmentVersion == attachment && IsMenuBarHeaderControl(header))
        {
            long dispatch = unchecked(++_menuBarSpaceDispatchSequence);
            _dispatchingMenuBarSpaceHeader = header;
            _dispatchingMenuBarSpaceRegistrationId = registrationId;
            _dispatchingMenuBarSpaceOperationSerial = pressedState.OperationSerial;
            try { header.DispatchClick(); }
            finally
            {
                if (_menuBarSpaceDispatchSequence == dispatch)
                {
                    _dispatchingMenuBarSpaceHeader = null;
                    _dispatchingMenuBarSpaceRegistrationId = 0;
                    _dispatchingMenuBarSpaceOperationSerial = 0;
                }
            }
        }
    }

    internal bool SliderKeyPressed(RangeControlKey key, bool isRepeat, bool shift, bool control, bool alt, Control? expectedTarget = null)
    {
        VerifyOwnerThread(); ThrowIfDisposed();
        long expectedFocusRevision = _keyboardFocusRevision, expectedInputRevision = _inputRevision,
            expectedInteraction = _interactionGeneration, expectedAttachment = expectedTarget?.AttachmentVersion ?? 0;
        long expectedSliderRevision = expectedTarget is Slider expectedSliderForRevision ? expectedSliderForRevision.InputRevision : 0;
        DisableRevisionStamp? expectedDisableStamp = expectedTarget is null ? null : CaptureDisableRevisionStamp(expectedTarget);
        EnsureCurrent();
        if (expectedTarget is not null && (!ReferenceEquals(_focusedControl, expectedTarget) || !_keyboardFocused ||
            _keyboardFocusRevision != expectedFocusRevision || _inputRevision != expectedInputRevision ||
            _interactionGeneration != expectedInteraction || expectedTarget.IsDisposed || expectedTarget.AttachmentVersion != expectedAttachment ||
            expectedDisableStamp is { IsCurrent: false } || !IsCurrentKeyboardTarget(expectedTarget, expectedAttachment) ||
            expectedTarget is Slider expectedSliderAfterEnsure && expectedSliderAfterEnsure.InputRevision != expectedSliderRevision)) return true;
        if (key is not (RangeControlKey.Left or RangeControlKey.Right or RangeControlKey.Up or RangeControlKey.Down or RangeControlKey.PageUp or RangeControlKey.PageDown or RangeControlKey.Home or RangeControlKey.End) ||
            shift || control || alt || _inputOwner != InputOwner.None || !HasSliderFocus || _focusedControl is not Slider slider) return false;
        if (expectedTarget is not null && !ReferenceEquals(slider, expectedTarget)) return true;
        long sliderRevision = slider.InputRevision;
        long focusRevision = _keyboardFocusRevision;
        long inputRevision = _inputRevision;
        long attachmentVersion = slider.AttachmentVersion;
        long amount = key switch
        {
            RangeControlKey.Left or RangeControlKey.Down => -(long)slider.SmallChange,
            RangeControlKey.Right or RangeControlKey.Up => slider.SmallChange,
            RangeControlKey.PageDown => -(long)slider.LargeChange,
            RangeControlKey.PageUp => slider.LargeChange,
            _ => 0
        };
        int next = key switch
        {
            RangeControlKey.Home => slider.Minimum,
            RangeControlKey.End => slider.Maximum,
            _ => (int)Math.Clamp((long)slider.Value + amount, slider.Minimum, slider.Maximum)
        };
        if (_disposed || _inputOwner != InputOwner.None || _inputRevision != inputRevision ||
            _keyboardFocusRevision != focusRevision || !ReferenceEquals(_focusedControl, slider) ||
            slider.AttachmentVersion != attachmentVersion || !IsCurrentKeyboardTarget(slider, attachmentVersion)) return true;
        slider.SetValueFromInput(next, sliderRevision, out _);
        return true;
    }

    private bool IsSliderCaptureCurrent(Slider slider) => !_disposed && _inputOwner == InputOwner.Mouse &&
        ReferenceEquals(_activeSlider, slider) && ReferenceEquals(_activeControl, slider) &&
        slider.AttachmentVersion == _activeAttachmentVersion && slider.InputRevision == _activeSliderInputRevision &&
        _inputRevision == _activeSliderInputReceipt && _keyboardFocusRevision == _activeSliderFocusRevision &&
        _interactionGeneration == _activeSliderInteractionGeneration && _activeDisableRevisionStamp is { IsCurrent: true } &&
        IsCurrent(slider, _activeAttachmentVersion);

    private bool IsSliderRetiredCaptureCurrent(Slider slider, long attachmentVersion, long sliderInputRevision,
        long inputReceipt, long focusRevision, long interactionGeneration, long expectedInputRevision,
        long expectedGenerationAfterReset) =>
        !_disposed && _inputOwner == InputOwner.None && _activeSlider is null && _activeControl is null &&
        _interactionGeneration == expectedGenerationAfterReset && interactionGeneration == unchecked(expectedGenerationAfterReset - 1) &&
        _inputRevision == expectedInputRevision && inputReceipt == expectedInputRevision && _keyboardFocusRevision == focusRevision &&
        slider.InputRevision == sliderInputRevision && IsCurrent(slider, attachmentVersion);

    private bool SetSliderValueForCapture(Slider slider, int value)
    {
        long expectedRevision = _activeSliderInputRevision;
        long inputReceipt = _activeSliderInputReceipt;
        long focusRevision = _activeSliderFocusRevision;
        long interactionGeneration = _activeSliderInteractionGeneration;
        long attachmentVersion = _activeAttachmentVersion;
        DisableRevisionStamp? disableStamp = _activeDisableRevisionStamp;
        if (!IsSliderCaptureCurrent(slider))
        {
            CancelSliderCaptureIfOwned(slider, interactionGeneration, inputReceipt, focusRevision);
            return false;
        }
        bool accepted = slider.SetValueFromInput(value, expectedRevision, out long resultingRevision);
        if (!accepted || !ReferenceEquals(_activeSlider, slider) || !ReferenceEquals(_activeControl, slider) ||
            _inputOwner != InputOwner.Mouse || _activeAttachmentVersion != attachmentVersion ||
            slider.AttachmentVersion != attachmentVersion || _inputRevision != inputReceipt ||
            _keyboardFocusRevision != focusRevision || _interactionGeneration != interactionGeneration ||
            !Nullable.Equals(_activeDisableRevisionStamp, disableStamp) || disableStamp?.IsCurrent != true ||
            slider.InputRevision != resultingRevision || !IsCurrent(slider, attachmentVersion))
        {
            CancelSliderCaptureIfOwned(slider, interactionGeneration, inputReceipt, focusRevision);
            return false;
        }
        _activeSliderInputRevision = resultingRevision;
        return true;
    }

    private void CancelSliderCaptureIfOwned(Slider slider, long interactionGeneration, long inputReceipt, long focusRevision)
    {
        if (!_disposed && _inputOwner == InputOwner.Mouse && ReferenceEquals(_activeSlider, slider) &&
            ReferenceEquals(_activeControl, slider) && _interactionGeneration == interactionGeneration &&
            _activeSliderInteractionGeneration == interactionGeneration && _inputRevision == inputReceipt &&
            _activeSliderInputReceipt == inputReceipt && _keyboardFocusRevision == focusRevision &&
            _activeSliderFocusRevision == focusRevision)
            CancelInput(reconciliation: true);
    }

    internal bool ScrollBarKeyPressed(RangeControlKey key, bool shift, bool control, bool alt, bool super = false,
        Control? expectedTarget = null)
    {
        VerifyOwnerThread(); ThrowIfDisposed();
        long expectedFocusRevision = _keyboardFocusRevision, expectedInputRevision = _inputRevision,
            expectedInteraction = _interactionGeneration, expectedAttachment = expectedTarget?.AttachmentVersion ?? 0;
        DisableRevisionStamp? expectedDisableStamp = expectedTarget is null ? null : CaptureDisableRevisionStamp(expectedTarget);
        EnsureCurrent();
        if (expectedTarget is not null && (!ReferenceEquals(_focusedControl, expectedTarget) || !_keyboardFocused ||
            _keyboardFocusRevision != expectedFocusRevision || _inputRevision != expectedInputRevision ||
            _interactionGeneration != expectedInteraction || expectedTarget.IsDisposed || expectedTarget.AttachmentVersion != expectedAttachment ||
            expectedDisableStamp is { IsCurrent: false } || !IsCurrentKeyboardTarget(expectedTarget, expectedAttachment))) return true;
        if (key is not (RangeControlKey.Left or RangeControlKey.Right or RangeControlKey.Up or RangeControlKey.Down or RangeControlKey.PageUp or RangeControlKey.PageDown or RangeControlKey.Home or RangeControlKey.End) ||
            shift || control || alt || super || _inputOwner != InputOwner.None || !HasScrollBarFocus || _focusedControl is not ScrollBar bar ||
            bar.IsDisposed || !IsScrollInputEnabled(bar.Viewport)) return false;
        if (expectedTarget is not null && !ReferenceEquals(bar, expectedTarget)) return true;
        switch (key)
        {
            case RangeControlKey.Up when bar.Orientation == ScrollBarOrientation.Vertical: bar.MoveScrollOffset(-ScrollBar.WheelStep); break;
            case RangeControlKey.Down when bar.Orientation == ScrollBarOrientation.Vertical: bar.MoveScrollOffset(ScrollBar.WheelStep); break;
            case RangeControlKey.Left when bar.Orientation == ScrollBarOrientation.Horizontal: bar.MoveScrollOffset(-ScrollBar.WheelStep); break;
            case RangeControlKey.Right when bar.Orientation == ScrollBarOrientation.Horizontal: bar.MoveScrollOffset(ScrollBar.WheelStep); break;
            case RangeControlKey.PageUp: bar.MoveScrollOffset(-bar.ViewportLength); break;
            case RangeControlKey.PageDown: bar.MoveScrollOffset(bar.ViewportLength); break;
            case RangeControlKey.Home: bar.SetScrollOffset(0); break;
            case RangeControlKey.End: bar.SetScrollOffset(double.MaxValue); break;
            default: return false;
        }
        _changed();
        return true;
    }

    internal bool RadioArrowPressed(bool left, bool isRepeat, bool shift, bool control, bool alt)
    {
        VerifyOwnerThread(); ThrowIfDisposed(); EnsureCurrent();
        if (isRepeat || shift || control || alt || _inputOwner != InputOwner.None || !_keyboardFocused ||
            _focusedControl is not RadioButton current || !IsCurrentKeyboardTarget(current)) return false;
        RadioButton[] members = current.Group.EnumerateButtons().Where(button =>
            current.Group.IsEligible(button) && IsVisibleForInput(button) && HasPlacement(button)).ToArray();
        if (members.Length == 0) return true;
        int currentIndex = Array.FindIndex(members, button => ReferenceEquals(button, current));
        if (currentIndex < 0) currentIndex = 0;
        int nextIndex = (currentIndex + (left ? members.Length - 1 : 1)) % members.Length;
        RadioButton next = members[nextIndex];
        long currentAttachment = current.AttachmentVersion;
        long attachment = next.AttachmentVersion;
        if (!TryGetRadioGroupRevision(current, currentAttachment, out long groupRevision) ||
            !TryGetRadioGroupRevision(next, attachment, out long nextGroupRevision) || nextGroupRevision != groupRevision) return true;
        long focusBefore = _keyboardFocusRevision;
        long expectedFocus = ReferenceEquals(_focusedControl, next) ? focusBefore : unchecked(focusBefore + 1);
        long inputBefore = _inputRevision;
        long expectedInput = unchecked(inputBefore + (ReferenceEquals(_focusedControl, next) ? 0 : 1));
        long interaction = _interactionGeneration;
        bool focusRequestCompleted = SetFocusedControl(next);
        if (!focusRequestCompleted) return true;
        if (!IsCurrentRadioArrowContinuation(current, currentAttachment, next, attachment, groupRevision, expectedFocus, expectedInput, interaction)) return true;
        RevealFocusedControl(next, attachment);
        EnsureCurrent();
        if (!IsCurrentRadioArrowContinuation(current, currentAttachment, next, attachment, groupRevision, expectedFocus, expectedInput, interaction)) return true;
        next.SelectFromInput();
        return true;
    }

    private bool TryGetRadioGroupRevision(RadioButton button, long attachmentVersion, out long revision)
    {
        revision = 0;
        return !_disposed && !button.IsDisposed && button.AttachmentVersion == attachmentVersion && IsInRoot(button) &&
            button.Group.IsLiveMember(button) && button.TryGetGroupRevision(out revision);
    }

    private bool IsCurrentRadioPressCapture(RadioButton button, InputOwner owner, long attachmentVersion,
        long groupRevision, long focusRevision, long inputRevision, long interactionGeneration) =>
        !_disposed && _inputOwner == owner && ReferenceEquals(_activeControl, button) && ReferenceEquals(_activeRadioButton, button) &&
        _activeAttachmentVersion == attachmentVersion && _activeRadioGroupRevision == groupRevision &&
        _activeRadioFocusRevision == focusRevision && _activeRadioInteractionGeneration == interactionGeneration &&
        _activeRadioInputRevision == inputRevision &&
        _keyboardFocusRevision == focusRevision && _inputRevision == inputRevision && _interactionGeneration == interactionGeneration &&
        TryGetRadioGroupRevision(button, attachmentVersion, out long currentRevision) && currentRevision == groupRevision &&
        IsCurrentKeyboardTarget(button, attachmentVersion);

    private void CancelRadioPressIfStillOwned(RadioButton button, InputOwner owner, long interactionGeneration)
    {
        if (!_disposed && _inputOwner == owner && ReferenceEquals(_activeRadioButton, button) &&
            _activeRadioInteractionGeneration == interactionGeneration && _interactionGeneration == interactionGeneration)
            CancelInput(reconciliation: true);
    }

    private bool IsCurrentRadioReleaseContinuation(RadioButton button, long attachmentVersion, long groupRevision,
        long focusRevision, long inputRevision, long interactionGeneration, double? x = null, double? y = null, bool requireKeyboardFocus = false)
    {
        if (_disposed || _inputOwner != InputOwner.None || _activeRadioButton is not null || _activeControl is not null ||
            requireKeyboardFocus && !_keyboardFocused || !ReferenceEquals(_focusedControl, button) || _keyboardFocusRevision != focusRevision ||
            _inputRevision != inputRevision || _interactionGeneration != interactionGeneration ||
            !TryGetRadioGroupRevision(button, attachmentVersion, out long currentRevision) ||
            currentRevision != groupRevision || !IsCurrentKeyboardTarget(button, attachmentVersion)) return false;
        return x is null || y is null || IsPlacementHit(button, x.Value, y.Value);
    }

    private bool IsCurrentRadioArrowContinuation(RadioButton current, long currentAttachmentVersion, RadioButton next, long attachmentVersion,
        long groupRevision, long focusRevision, long inputRevision, long interactionGeneration) =>
        !_disposed && _inputOwner == InputOwner.None && _interactionGeneration == interactionGeneration &&
        _keyboardFocusRevision == focusRevision && _inputRevision == inputRevision && _keyboardFocused &&
        ReferenceEquals(_focusedControl, next) && next.AttachmentVersion == attachmentVersion &&
        TryGetRadioGroupRevision(current, currentAttachmentVersion, out long currentRevision) && currentRevision == groupRevision &&
        TryGetRadioGroupRevision(next, attachmentVersion, out long nextRevision) && nextRevision == groupRevision &&
        IsCurrentKeyboardTarget(next, attachmentVersion);

    internal void SetKeyboardFocus(bool focused, NumericFocusDisposition disposition = NumericFocusDisposition.Commit) =>
        SetKeyboardFocus(focused, disposition, suspensionOwner: null, expectedSuspensionFocusRevision: null);

    private void SetKeyboardFocus(bool focused, NumericFocusDisposition disposition, DropDownOpenRequest? suspensionOwner,
        long? expectedSuspensionFocusRevision)
    {
        VerifyOwnerThread(); ThrowIfDisposed();
        if (focused) _dropDownKeyboardFocusSuspension = null;
        bool requestSuspension = !focused && suspensionOwner is not null;
        long expectedSuspensionRevision = expectedSuspensionFocusRevision.GetValueOrDefault();
        if (requestSuspension && (!expectedSuspensionFocusRevision.HasValue ||
            !IsCurrentDropDownFocusSuspension(suspensionOwner!, expectedSuspensionRevision))) return;
        if (!focused)
        {
            long pressSequence = _gridPrimaryPressGeneration;
            ClearGridClickCandidate();
            if (_activeGridPointerPress is { } gridPress)
            {
                CancelGridPointerCapture(gridPress);
                if (_disposed || _gridPrimaryPressGeneration != pressSequence || _activeGridPointerPress is not null)
                    return;
            }
            InvalidateTextWordClickCandidate();
            PickerActivationInvalidated?.Invoke();
            if (_disposed || _gridPrimaryPressGeneration != pressSequence || _activeGridPointerPress is not null) return;
        }
        if (requestSuspension && !IsCurrentDropDownFocusSuspension(suspensionOwner!, expectedSuspensionRevision)) return;
        if (!focused) RetireNumericRepeatPress(_numericRepeatPress);
        if (requestSuspension && !IsCurrentDropDownFocusSuspension(suspensionOwner!, expectedSuspensionRevision)) return;
        if (_keyboardFocused == focused)
        {
            if (!focused && disposition == NumericFocusDisposition.Commit)
            {
                (_focusedControl as DropDownList)?.ResetTypeAhead();
                try { CommitNumericFocusDeparture(); }
                finally { ReassertKeyboardFocusLost(); }
            }
            return;
        }
        if (!requestSuspension)
        {
            _keyboardFocusRevision++;
            _inputRevision++;
        }
        if (!focused) (_focusedControl as DropDownList)?.ResetTypeAhead();
        if (!focused && _queuedDropDownRequest is { } queued)
        {
            _queuedDropDownRequest = null;
            queued.Cancel();
            queued.Dispose();
        }
        if (requestSuspension)
        {
            if (!IsCurrentDropDownFocusSuspension(suspensionOwner!, expectedSuspensionRevision)) return;
            _focusedList?.ResetTypeAhead();
            _focusedListView?.ResetTypeAhead();
            _focusedTree?.ResetTypeAhead();
            if (!IsCurrentDropDownFocusSuspension(suspensionOwner!, expectedSuspensionRevision)) return;
            _keyboardFocusRevision++;
            _inputRevision++;
            _keyboardFocused = false;
            _dropDownKeyboardFocusSuspension = suspensionOwner;
        }
        if (!focused)
        {
            if (!requestSuspension)
            {
                _focusedList?.ResetTypeAhead();
                _focusedListView?.ResetTypeAhead();
                _focusedTree?.ResetTypeAhead();
                _keyboardFocused = false;
            }
            _dragDrop?.Cancel(DragCompletionReason.Deactivated);
            if (requestSuspension && !ReferenceEquals(_dropDownKeyboardFocusSuspension, suspensionOwner)) return;
            CancelInput(cancelDrag: false);
            if (_disposed || requestSuspension && !ReferenceEquals(_dropDownKeyboardFocusSuspension, suspensionOwner)) return;
            if (_focusedControl is TextEditor departingEditor) departingEditor.FocusChanged();
            if (_focusedControl is TextBox departingTextBox) departingTextBox.FocusChanged();
            RefreshFocusStates();
            if (requestSuspension)
            {
                ReassertKeyboardFocusLost(suspensionOwner);
                return;
            }
            try
            {
                if (disposition == NumericFocusDisposition.Commit) CommitNumericFocusDeparture();
                else if (disposition == NumericFocusDisposition.Cancel) CancelNumericFocusDeparture();
            }
            finally { ReassertKeyboardFocusLost(); }
            return;
        }
        if (_focusedControl is TextEditor editor) editor.FocusChanged();
        if (_focusedControl is TextBox textBox) textBox.FocusChanged();
        _keyboardFocused = focused;
        RefreshFocusStates();
        _changed();
    }

    private bool IsCurrentDropDownFocusSuspension(DropDownOpenRequest request, long focusRevision) =>
        !_disposed && _keyboardFocused && _keyboardFocusRevision == focusRevision &&
        !request.Owner.IsDisposed && request.Owner.AttachmentVersion == request.AttachmentVersion &&
        !request.FocusTarget.IsDisposed && request.FocusTarget.AttachmentVersion == request.FocusAttachmentVersion &&
        ReferenceEquals(_focusedControl, request.FocusTarget) && _focusedAttachmentVersion == request.FocusAttachmentVersion &&
        _controls.Contains(request.FocusTarget, ReferenceEqualityComparer.Instance) && IsCurrentDropDownOwner(request);

    private void ReassertKeyboardFocusLost(DropDownOpenRequest? suspensionOwner = null)
    {
        if (_disposed) return;
        if (suspensionOwner is not null && !ReferenceEquals(_dropDownKeyboardFocusSuspension, suspensionOwner)) return;
        _focusedList?.ResetTypeAhead();
        _focusedListView?.ResetTypeAhead();
        _focusedTree?.ResetTypeAhead();
        (_focusedControl as DropDownList)?.ResetTypeAhead();
        if (suspensionOwner is not null && !ReferenceEquals(_dropDownKeyboardFocusSuspension, suspensionOwner)) return;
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
        long editorInputRevision = expectedEditor?.InputRevision ?? 0;
        TextBox? expectedTextBox = _focusedControl as TextBox;
        long expectedTextBoxRevision = expectedTextBox?.InputRevision ?? 0;
        long expectedTextBoxAttachment = expectedTextBox?.AttachmentVersion ?? 0;
        DisableRevisionStamp? expectedDisableStamp = CaptureOwnedEditorDisableRevisionStamp(expectedTextBox);
        ThrowIfDisposed(); EnsureCurrent();
        if (expectedEditor is not null && (!ReferenceEquals(_focusedControl, expectedEditor) ||
            expectedEditor.AttachmentVersion != expectedEditorAttachment || expectedEditor.InputRevision != expectedEditorInputRevision ||
            expectedEditor.InputRevision != editorInputRevision || _keyboardFocusRevision != expectedFocusRevision ||
            _inputRevision != expectedInputRevision || !_keyboardFocused || _inputOwner != InputOwner.None ||
            !IsCurrentKeyboardTarget(expectedEditor, expectedEditorAttachment) || expectedEditorDisableStamp is { IsCurrent: false })) return;
        if (expectedTextBox is not null && (!ReferenceEquals(_focusedControl, expectedTextBox) ||
            expectedTextBox.InputRevision != expectedTextBoxRevision || expectedTextBox.AttachmentVersion != expectedTextBoxAttachment ||
            expectedDisableStamp is { IsCurrent: false })) return;
        ArgumentNullException.ThrowIfNull(text);
        if (!HasTextFocus || text.Length == 0 || _inputOwner != InputOwner.None) return;
        _inputRevision++;
        if (_focusedControl is TextBox textBox && IsEnabled(textBox))
        {
            long textBoxRevision = expectedTextBox is null ? textBox.InputRevision : expectedTextBoxRevision;
            long textBoxAttachment = expectedTextBox is null ? textBox.AttachmentVersion : expectedTextBoxAttachment;
            RefreshTextBoxGeometry(textBox, GetContentBounds(textBox));
            if (_disposed || textBox.IsDisposed || textBox.AttachmentVersion != textBoxAttachment ||
                textBox.InputRevision != textBoxRevision || !ReferenceEquals(_focusedControl, textBox) ||
                !IsCurrentKeyboardTarget(textBox, textBoxAttachment) || expectedDisableStamp is { IsCurrent: false }) return;
            if (textBox.InputCommittedText(text))
            {
                if (expectedDisableStamp is { IsCurrent: false }) return;
                _changed();
            }
        }
        else if (_focusedControl is TextEditor editor && IsEnabled(editor))
        {
            RefreshEditorGeometry(editor, GetContentBounds(editor));
            if (expectedEditor is not null && (_disposed || !ReferenceEquals(_focusedControl, expectedEditor) ||
                expectedEditor.AttachmentVersion != expectedEditorAttachment || expectedEditor.InputRevision != expectedEditorInputRevision ||
                _keyboardFocusRevision != expectedFocusRevision || _inputRevision != expectedInputRevision + 1 ||
                !_keyboardFocused || _inputOwner != InputOwner.None || !IsCurrentKeyboardTarget(expectedEditor, expectedEditorAttachment) ||
                expectedEditorDisableStamp is { IsCurrent: false })) return;
            if (editor.InputCommittedText(text)) _changed();
        }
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
        if (expected is not (TextBox or TextEditor) || (text is null) == (key is null)) return false;
        if (!IsOrdinaryTextRepeatTarget(expected)) return false;
        if (expected is TextBox { IsReadOnly: true } or TextEditor { IsReadOnly: true } &&
            (text is not null || key is EditorKey.Backspace or EditorKey.Delete)) return false;

        long editorRevision = expected switch { TextBox box => box.InputRevision, TextEditor editor => editor.InputRevision, _ => 0 };
        _inputRevision++;
        if (expected is TextBox textBox)
            RefreshTextBoxGeometry(textBox, GetContentBounds(textBox));
        else
            RefreshEditorGeometry((TextEditor)expected, GetContentBounds(expected));

        if (HasInputInteraction || disableStamp is { IsCurrent: false } ||
            !IsRepeatTargetCurrent(expected, attachment, focusRevision, interactionGeneration) ||
            expected switch
            {
                TextBox box => box.InputRevision != editorRevision,
                TextEditor editor => editor.InputRevision != editorRevision,
                _ => true
            } || HasInputInteraction ||
            !IsRepeatTargetCurrent(expected, attachment, focusRevision, interactionGeneration) || !nativeEligibility() ||
            disableStamp is { IsCurrent: false }) return false;

        bool changed = expected switch
        {
            TextBox box when text is not null => box.InputCommittedText(text),
            TextBox box when key is EditorKey action => box.HandleKey(action, shift, false),
            TextEditor editor when text is not null => editor.InputCommittedText(text),
            TextEditor editor when key is EditorKey action => editor.HandleKey(action, shift, false),
            _ => false
        };
        if (changed) _changed();
        return disableStamp is not { IsCurrent: false } && IsRepeatTargetCurrent(expected, attachment, focusRevision, interactionGeneration);
    }

    private bool IsRepeatTargetCurrent(Control expected, long attachment, long focusRevision, long interactionGeneration) =>
        !_disposed && !expected.IsDisposed && expected.IsAttached && expected.AttachmentVersion == attachment &&
        ReferenceEquals(_focusedControl, expected) && _focusedAttachmentVersion == attachment &&
        _keyboardFocused && _keyboardFocusRevision == focusRevision && _interactionGeneration == interactionGeneration && HasTextFocus &&
        _inputOwner == InputOwner.None && IsEnabled(expected) && IsCurrentKeyboardTarget(expected, attachment);

    internal void Backspace()
    {
        VerifyOwnerThread();
        TextBox? expectedTextBox = _focusedControl as TextBox;
        long expectedTextBoxRevision = expectedTextBox?.InputRevision ?? 0;
        long expectedTextBoxAttachment = expectedTextBox?.AttachmentVersion ?? 0;
        DisableRevisionStamp? expectedDisableStamp = CaptureOwnedEditorDisableRevisionStamp(expectedTextBox);
        ThrowIfDisposed(); EnsureCurrent();
        if (expectedTextBox is not null && (!ReferenceEquals(_focusedControl, expectedTextBox) ||
            expectedTextBox.InputRevision != expectedTextBoxRevision || expectedTextBox.AttachmentVersion != expectedTextBoxAttachment ||
            expectedDisableStamp is { IsCurrent: false })) return;
        if (!HasTextFocus || _inputOwner != InputOwner.None || !IsEnabled(_focusedControl!)) return;
        _inputRevision++;
        if (_focusedControl is TextBox textBox)
        {
            long textBoxRevision = expectedTextBox is null ? textBox.InputRevision : expectedTextBoxRevision;
            long textBoxAttachment = expectedTextBox is null ? textBox.AttachmentVersion : expectedTextBoxAttachment;
            RefreshTextBoxGeometry(textBox, GetContentBounds(textBox));
            if (_disposed || textBox.IsDisposed || textBox.AttachmentVersion != textBoxAttachment ||
                textBox.InputRevision != textBoxRevision || !ReferenceEquals(_focusedControl, textBox) ||
                !IsCurrentKeyboardTarget(textBox, textBoxAttachment) || expectedDisableStamp is { IsCurrent: false }) return;
            textBox.Backspace();
            if (expectedDisableStamp is { IsCurrent: false }) return;
            _changed();
        }
        else if (_focusedControl is TextEditor editor) EditorKeyPressed(EditorKey.Backspace, false, false);
    }

    internal bool EditorKeyPressed(EditorKey key, bool shift, bool control,
        Func<string?>? readClipboard = null, Action<string>? writeClipboard = null, Control? expectedTarget = null,
        NativeTextBoxSubmitIntent? nativeSubmitIntent = null)
    {
        VerifyOwnerThread();
        Control? destinationAtEntry = expectedTarget ?? (_focusedControl is TextBox or TextEditor ? _focusedControl : null);
        long targetFocusRevision = _keyboardFocusRevision, targetInputRevision = _inputRevision, targetInteraction = _interactionGeneration;
        long targetAttachment = destinationAtEntry?.AttachmentVersion ?? 0;
        long targetEditorInputRevision = destinationAtEntry switch
        {
            TextBox expectedBox => expectedBox.InputRevision,
            TextEditor expectedEditor => expectedEditor.InputRevision,
            _ => 0
        };
        TextBox? expectedTextBox = destinationAtEntry as TextBox;
        DisableRevisionStamp? expectedDisableStamp = CaptureOwnedEditorDisableRevisionStamp(expectedTextBox);
        DisableRevisionStamp? targetDisableStamp = destinationAtEntry is null || expectedTarget is null && expectedDisableStamp is not null
            ? null : CaptureDisableRevisionStamp(destinationAtEntry);
        ThrowIfDisposed(); EnsureCurrent();
        if (destinationAtEntry is null) return false;
        if (!ReferenceEquals(_focusedControl, destinationAtEntry) || !_keyboardFocused ||
            _keyboardFocusRevision != targetFocusRevision || _inputRevision != targetInputRevision ||
            _interactionGeneration != targetInteraction || destinationAtEntry.IsDisposed || destinationAtEntry.AttachmentVersion != targetAttachment ||
            targetDisableStamp is { IsCurrent: false } || !IsCurrentKeyboardTarget(destinationAtEntry, targetAttachment) ||
            destinationAtEntry switch
            {
                TextBox expectedBox => expectedBox.InputRevision != targetEditorInputRevision,
                TextEditor expectedEditor => expectedEditor.InputRevision != targetEditorInputRevision,
                _ => true
            }) return false;
        if (expectedDisableStamp is { IsCurrent: false }) return false;
        if (!HasTextFocus || _inputOwner != InputOwner.None || _focusedControl is not Control editor || !IsEnabled(editor)) return false;
        bool submitTextBox = key == EditorKey.Enter && nativeSubmitIntent is { } submitIntent && !submitIntent.IsRepeat &&
            submitIntent.Shift == shift && submitIntent.Control == control && !submitIntent.Control &&
            !submitIntent.Alt && !submitIntent.Super && !submitIntent.LevelThree;
        _inputRevision++;
        long expectedInputAfterAdmission = _inputRevision;
        if (editor is TextBox textBox)
        {
            long textBoxRevision = targetEditorInputRevision;
            long textBoxAttachment = targetAttachment;
            DisableRevisionStamp? textBoxDisableStamp = expectedDisableStamp ?? CaptureOwnedEditorDisableRevisionStamp(textBox);
            RefreshTextBoxGeometry(textBox, GetContentBounds(textBox));
            if (_disposed || textBox.IsDisposed || textBox.AttachmentVersion != textBoxAttachment ||
                textBox.InputRevision != textBoxRevision || !ReferenceEquals(_focusedControl, textBox) ||
                _keyboardFocusRevision != targetFocusRevision || _inputRevision != expectedInputAfterAdmission ||
                _interactionGeneration != targetInteraction ||
                targetDisableStamp is { IsCurrent: false } || textBoxDisableStamp is { IsCurrent: false } ||
                !IsCurrentKeyboardTarget(textBox, textBoxAttachment)) return false;
            long attachment = textBoxAttachment, interaction = _interactionGeneration;
            NumericUpDown? numericOwner = NumericOwnerOf(textBox);
            long numericAttachment = numericOwner?.AttachmentVersion ?? 0;
            long numericGeneration = numericOwner?.InputGeneration ?? 0;
            bool StillCurrent() => !_disposed && !textBox.IsDisposed && textBox.AttachmentVersion == attachment &&
                interaction == _interactionGeneration && ReferenceEquals(_focusedControl, textBox) && HasTextFocus &&
                textBox.InputRevision == textBoxRevision &&
                _inputOwner == InputOwner.None && IsCurrentKeyboardTarget(textBox, attachment) &&
                textBoxDisableStamp is not { IsCurrent: false } &&
                (numericOwner is null || !numericOwner.IsDisposed && numericOwner.PartsAlive &&
                    numericOwner.AttachmentVersion == numericAttachment && numericOwner.InputGeneration == numericGeneration &&
                    ReferenceEquals(NumericOwnerOf(textBox), numericOwner));
            bool SubmitTargetIsCurrent() => ReferenceEquals(expectedTextBox, textBox) &&
                _keyboardFocusRevision == targetFocusRevision && _interactionGeneration == targetInteraction &&
                _inputRevision == expectedInputAfterAdmission && StillCurrent();
            if (submitTextBox && SubmitTargetIsCurrent() && textBox.RaiseSubmitted(shift)) return true;
            int previousAnchor = textBox.Anchor, previousCaret = textBox.Caret;
            double previousScroll = textBox.HorizontalScroll;
            string previousText = textBox.Text;
            bool textboxHandled = textBox.HandleKey(key, shift, control, readClipboard, writeClipboard, StillCurrent);
            if (textboxHandled && textBoxDisableStamp is not { IsCurrent: false })
            {
                bool caretOnly = (key is EditorKey.Left or EditorKey.Right) && !shift && !control &&
                    previousAnchor == previousCaret && textBox.Anchor == textBox.Caret && textBox.Caret != previousCaret &&
                    textBox.Text == previousText && textBox.HorizontalScroll == previousScroll && !_disposed &&
                    ReferenceEquals(_focusedControl, textBox) && _keyboardFocused && _inputOwner == InputOwner.None &&
                    textBox.AttachmentVersion == attachment && interaction == _interactionGeneration &&
                    textBoxDisableStamp is not { IsCurrent: false } && IsCurrentKeyboardTarget(textBox, attachment);
                if (caretOnly) textBox.NotifyCaretMoved(previousCaret);
                else _changed();
            }
            return textboxHandled;
        }
        if (editor is not TextEditor textEditor) return false;
        RefreshEditorGeometry(textEditor, GetContentBounds(textEditor));
        if (_disposed || !ReferenceEquals(_focusedControl, destinationAtEntry) ||
            _keyboardFocusRevision != targetFocusRevision || _inputRevision != expectedInputAfterAdmission ||
            _interactionGeneration != targetInteraction || destinationAtEntry.IsDisposed || destinationAtEntry.AttachmentVersion != targetAttachment ||
            targetDisableStamp is { IsCurrent: false } || !IsCurrentKeyboardTarget(destinationAtEntry, targetAttachment) ||
            textEditor.InputRevision != targetEditorInputRevision) return false;
        bool handled = textEditor.HandleKey(key, shift, control, readClipboard, writeClipboard);
        if (handled) _changed();
        return handled;
    }

    internal bool CanExecuteTextClipboardCommand(TextEditor editor, EditorKey key, Control? returnFocus,
        long returnFocusAttachment, bool opening)
    {
        VerifyOwnerThread();
        return CanExecuteTextClipboardCommandCore(editor, key, opening ? returnFocus : editor,
            opening ? returnFocusAttachment : editor.AttachmentVersion,
            requireCurrentFocus: !opening);
    }

    private bool CanExecuteTextClipboardCommandCore(TextEditor editor, EditorKey key, Control? expectedFocus,
        long expectedAttachment, bool requireCurrentFocus)
    {
        if (_disposed || _updating || key is not (EditorKey.Copy or EditorKey.Cut or EditorKey.Paste) ||
            !_keyboardFocused || _inputOwner != InputOwner.None || _dragDrop?.HasInputOperation == true ||
            _semanticInvocation || expectedAttachment != editor.AttachmentVersion || !ReferenceEquals(expectedFocus, editor) ||
            requireCurrentFocus && (!ReferenceEquals(_focusedControl, editor) || _focusedAttachmentVersion != expectedAttachment) ||
            !IsClipboardEditorEligible(editor, expectedAttachment)) return false;
        return key switch
        {
            EditorKey.Copy => editor.SelectionLength > 0,
            EditorKey.Cut => !editor.IsReadOnly && editor.SelectionLength > 0,
            EditorKey.Paste => !editor.IsReadOnly,
            _ => false
        };
    }

    private bool IsClipboardEditorEligible(TextEditor editor, long attachmentVersion) =>
        !_disposed && !editor.IsDisposed && !editor.IsDetaching && editor.OwnerThreadId == _ownerThreadId &&
        editor.IsAttached && editor.AttachmentVersion == attachmentVersion && IsInRoot(editor) &&
        _controls.Contains(editor, ReferenceEqualityComparer.Instance) && IsEnabled(editor) && HasPlacement(editor) &&
        !TryGetHiddenPageOwner(editor, out _);

    internal bool ClipboardKeyPressed(EditorKey key, Action<Action<string?, string?>>? readClipboard,
        Func<string, string?>? writeClipboard, TextEditor? expectedEditor = null, Func<bool>? stillAdmissible = null)
    {
        VerifyOwnerThread();
        if (key is not (EditorKey.Copy or EditorKey.Cut or EditorKey.Paste)) return false;
        Control? destinationAtEntry = expectedEditor ?? (_focusedControl is TextBox or TextEditor ? _focusedControl : null);
        long expectedFocusRevision = _keyboardFocusRevision;
        long expectedInputRevision = _inputRevision;
        long expectedInteractionGeneration = _interactionGeneration;
        long expectedEditorAttachment = destinationAtEntry?.AttachmentVersion ?? 0;
        long expectedEditorRevision = destinationAtEntry switch
        {
            TextBox box => box.InputRevision,
            TextEditor text => text.InputRevision,
            _ => 0
        };
        TextBox? expectedTextBox = destinationAtEntry as TextBox;
        DisableRevisionStamp? expectedDisableStamp = CaptureOwnedEditorDisableRevisionStamp(expectedTextBox);
        DisableRevisionStamp? destinationDisableStamp = destinationAtEntry is null || expectedEditor is null && expectedDisableStamp is not null
            ? null : CaptureDisableRevisionStamp(destinationAtEntry);
        if (expectedEditor is not null && (!CanExecuteTextClipboardCommandCore(expectedEditor, key, expectedEditor,
                expectedEditorAttachment, requireCurrentFocus: true) ||
            stillAdmissible?.Invoke() == false)) return false;
        ThrowIfDisposed(); EnsureCurrent();
        if (destinationAtEntry is null) return false;
        if (expectedEditor is not null && (!CanExecuteTextClipboardCommandCore(expectedEditor, key, expectedEditor,
                expectedEditorAttachment, requireCurrentFocus: true) ||
            _keyboardFocusRevision != expectedFocusRevision || _inputRevision != expectedInputRevision ||
            _interactionGeneration != expectedInteractionGeneration || expectedEditor.IsDisposed ||
            expectedEditor.AttachmentVersion != expectedEditorAttachment || expectedEditor.InputRevision != expectedEditorRevision ||
            stillAdmissible?.Invoke() == false)) return false;
        if (!ReferenceEquals(_focusedControl, destinationAtEntry) ||
            !_keyboardFocused || _keyboardFocusRevision != expectedFocusRevision || _inputRevision != expectedInputRevision ||
            _interactionGeneration != expectedInteractionGeneration || destinationAtEntry.IsDisposed ||
            destinationAtEntry.AttachmentVersion != expectedEditorAttachment || destinationDisableStamp is { IsCurrent: false } ||
            !IsCurrentKeyboardTarget(destinationAtEntry, expectedEditorAttachment) || destinationAtEntry switch
            {
                TextBox box => box.InputRevision != expectedEditorRevision,
                TextEditor text => text.InputRevision != expectedEditorRevision,
                _ => true
            }) return false;
        if (expectedDisableStamp is { IsCurrent: false }) return false;
        if (!HasTextFocus || _inputOwner != InputOwner.None || _focusedControl is not Control editor || !IsEnabled(editor)) return false;
        _inputRevision++;
        long focusRevision = _keyboardFocusRevision, inputRevision = _inputRevision, interaction = _interactionGeneration;
        long attachment = editor.AttachmentVersion;
        DisableRevisionStamp disableStamp = expectedDisableStamp ?? destinationDisableStamp ?? CaptureDisableRevisionStamp(editor);
        NumericUpDown? numericOwner = editor is TextBox ? NumericOwnerOf(editor) : null;
        long numericAttachment = numericOwner?.AttachmentVersion ?? 0;
        long numericGeneration = numericOwner?.InputGeneration ?? 0;
        ComboBox? comboOwner = editor is TextBox comboEditor && comboEditor.Parent is ComboBox combo && combo.IsEditor(comboEditor) ? combo : null;
        long comboAttachment = comboOwner?.AttachmentVersion ?? 0;
        long comboValueRevision = comboOwner?.ValueRevision ?? 0;
        long editorRevision = editor switch { TextBox box => box.InputRevision, TextEditor text => text.InputRevision, _ => 0 };
        bool StillCurrent() => !_disposed && !editor.IsDisposed && editor.IsAttached && editor.AttachmentVersion == attachment &&
            ReferenceEquals(_focusedControl, editor) && _keyboardFocused && _keyboardFocusRevision == focusRevision && HasTextFocus &&
            _inputRevision == inputRevision && _interactionGeneration == interaction && _inputOwner == InputOwner.None &&
            IsCurrentKeyboardTarget(editor, attachment) && IsEnabled(editor) && disableStamp.IsCurrent &&
            destinationDisableStamp is not { IsCurrent: false } &&
            (editor is not TextBox currentBox || currentBox.InputRevision == editorRevision) &&
            (editor is not TextEditor currentText || currentText.InputRevision == editorRevision) &&
            (numericOwner is null || !numericOwner.IsDisposed && numericOwner.PartsAlive &&
                numericOwner.AttachmentVersion == numericAttachment && numericOwner.InputGeneration == numericGeneration &&
                ReferenceEquals(NumericOwnerOf(editor), numericOwner)) &&
            (comboOwner is null || !comboOwner.IsDisposed && comboOwner.PartsAlive &&
                comboOwner.AttachmentVersion == comboAttachment && comboOwner.ValueRevision == comboValueRevision &&
                editor is TextBox comboBox && comboOwner.IsEditor(comboBox)) &&
            (expectedEditor is null || ReferenceEquals(expectedEditor, editor) && stillAdmissible?.Invoke() != false);
        void Read(Action<string?, string?> complete)
        {
            long serial = ++_clipboardReadSerial;
            readClipboard!((value, failure) =>
            {
                VerifyOwnerThread();
                if (serial != _clipboardReadSerial || !StillCurrent()) return;
                complete(value, failure);
                if (serial == _clipboardReadSerial && !_disposed) _changed();
            });
        }
        if (editor is TextBox textBox)
        {
            RefreshTextBoxGeometry(textBox, GetContentBounds(textBox));
            if (!StillCurrent()) return false;
            textBox.ClipboardKeyPressed(key, key == EditorKey.Paste && readClipboard is not null ? Read : null,
                writeClipboard, StillCurrent);
            if (key != EditorKey.Paste) _changed();
            return true;
        }
        if (editor is not TextEditor textEditor) return false;
        RefreshEditorGeometry(textEditor, GetContentBounds(textEditor));
        if (!StillCurrent()) return false;
        textEditor.ClipboardKeyPressed(key, key == EditorKey.Paste && readClipboard is not null ? Read : null,
            writeClipboard, StillCurrent);
        if (key != EditorKey.Paste) _changed();
        return true;
    }

    internal bool NumericKeyPressed(NumericKey key, bool shift, bool control, bool alt, bool super)
    {
        VerifyOwnerThread(); ThrowIfDisposed(); EnsureCurrent();
        if (shift || control || alt || super || !_keyboardFocused || _inputOwner != InputOwner.None ||
            _focusedControl is not TextBox editor) return false;
        UiElement? owner = editor.Parent switch
        {
            DomainUpDown domain when domain.IsEditor(editor) => domain,
            NumericUpDown numeric when numeric.IsEditor(editor) => numeric,
            _ => null
        };
        if (owner is null || !IsEnabled(editor)) return false;
        _inputRevision++;
        long focusRevision = _keyboardFocusRevision, interaction = _interactionGeneration, attachment = owner.AttachmentVersion;
        bool handled = owner switch
        {
            DomainUpDown domain => domain.HandleDomainKey(key),
            NumericUpDown numeric => numeric.HandleNumericKey(key),
            _ => false
        };
        if (handled && !_disposed && !owner.IsDisposed && owner.AttachmentVersion == attachment &&
            _keyboardFocusRevision == focusRevision && _interactionGeneration == interaction &&
            (owner is DomainUpDown currentDomain && ReferenceEquals(DomainOwnerOf(_focusedControl), currentDomain) ||
             owner is NumericUpDown currentNumeric && ReferenceEquals(NumericOwnerOf(_focusedControl), currentNumeric)) && IsInRoot(owner)) _changed();
        return handled;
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
        EnsureCurrent();
        if (expected is { } afterEnsure && !IsMenuInputStateCurrent(afterEnsure)) return false;
        if (HasSliderMouseInteraction || _activeScrollBar is not null) return false;
        var placed = new HashSet<Control>(_placements.Where(placement => IsVisibleForInput(placement.Control))
            .Select(placement => placement.Control), ReferenceEqualityComparer.Instance);
        Dictionary<RadioButtonGroup, RadioButton?>? radioCandidates = null;
        RadioButton? GetTraversalRadioCandidate(RadioButtonGroup group)
        {
            radioCandidates ??= new(ReferenceEqualityComparer.Instance);
            if (!radioCandidates.TryGetValue(group, out RadioButton? candidate))
            {
                candidate = FindRadioTabCandidate(group, placed);
                radioCandidates.Add(group, candidate);
            }
            return candidate;
        }
        RadioButton? focusedRadioAnchor = _focusedControl is RadioButton focusedRadioAnchorCandidate && placed.Contains(focusedRadioAnchorCandidate) &&
            IsEnabled(focusedRadioAnchorCandidate) && !IsInactiveTabHeader(focusedRadioAnchorCandidate) &&
            GetTraversalRadioCandidate(focusedRadioAnchorCandidate.Group) is null ? focusedRadioAnchorCandidate : null;
        Control[] allTargets = UiNode.EnumerateAllElements(_root).OfType<Control>()
            .Where(control => placed.Contains(control) && (control is Button or ToggleButton or LinkLabel or CustomControl or CheckBox or RadioButton or TextBox or TextEditor or Slider or ScrollBar or DropDownList or SplitterControl or ListViewRow ||
                    FindDataGrid(control) is { } grid && grid.IsGridCellControl(control)) &&
                (control is not ScrollBar bar || bar.HasScrollableRange && !IsCompositeScrollBar(bar)) && IsEnabled(control) &&
                !IsInactiveTabHeader(control)).ToArray();
        List<Control> groupedTargets = [];
        Dictionary<ToolBar, Button[]>? toolBarMembers = null;
        // Reuse eligibility until SetFocusedControl can run application callbacks.
        Button[] GetTraversalToolBarButtons(ToolBar toolbar)
        {
            toolBarMembers ??= new(ReferenceEqualityComparer.Instance);
            if (!toolBarMembers.TryGetValue(toolbar, out Button[]? eligible))
            {
                eligible = GetEligibleToolBarButtons(toolbar, placed);
                toolBarMembers.Add(toolbar, eligible);
            }
            return eligible;
        }
        foreach (Control candidate in allTargets)
        {
            if (candidate is Button button && button.Parent is ToolBar toolbar)
            {
                Button[] eligibleToolBarMembers = GetTraversalToolBarButtons(toolbar);
                if (eligibleToolBarMembers.Length == 0) groupedTargets.Add(button);
                else if (ReferenceEquals(button, eligibleToolBarMembers[0])) groupedTargets.Add(toolbar.GetRememberedButton(eligibleToolBarMembers) ?? eligibleToolBarMembers[0]);
            }
            else groupedTargets.Add(candidate);
        }
        Control[] targets = groupedTargets.Where(control => control is not RadioButton radio || ReferenceEquals(radio, focusedRadioAnchor) ||
            ReferenceEquals(radio, GetTraversalRadioCandidate(radio.Group))).ToArray();
        if (targets.Length == 0) return false;
        Control? canonicalFocus = _focusedControl;
        if (canonicalFocus is Button toolBarButton && toolBarButton.Parent is ToolBar focusedToolBar)
        {
            Button[] eligible = GetTraversalToolBarButtons(focusedToolBar);
            canonicalFocus = eligible.Length == 0
                ? toolBarButton
                : focusedToolBar.GetRememberedButton(eligible) ?? eligible[0];
        }
        else if (canonicalFocus is Button focusedButton && TreeView.TryGetOwnedButton(focusedButton, out TreeView tree, out _, out _))
            canonicalFocus = tree.TabCandidate;
        else if (canonicalFocus is Button listButton && ListBox.TryGetOwnedButton(listButton, out ListBox list, out _, out _))
            canonicalFocus = list.TabCandidate;
        else if (canonicalFocus is ListViewRow viewRow && ListView.TryGetOwnedRow(viewRow, out ListView view, out _, out bool header) && !header)
            canonicalFocus = view.TabCandidate;
        else if (canonicalFocus is RadioButton focusedRadio)
            canonicalFocus = ReferenceEquals(focusedRadio, focusedRadioAnchor)
                ? focusedRadio : GetTraversalRadioCandidate(focusedRadio.Group);
        int current = Array.FindIndex(targets, control => ReferenceEquals(control, canonicalFocus));
        int index = current < 0 ? (backwards ? targets.Length : -1) : current;
        Control? target = null;
        for (int step = 0; step < targets.Length; step++)
        {
            index = backwards
                ? (index == 0 ? targets.Length - 1 : index - 1)
                : (index == targets.Length - 1 ? 0 : index + 1);
            if (ReferenceEquals(targets[index], focusedRadioAnchor)) continue;
            if (targets[index] is Button toolbarMember && toolbarMember.Parent is ToolBar owner &&
                !GetTraversalToolBarButtons(owner).Contains(toolbarMember, ReferenceEqualityComparer.Instance)) continue;
            if (targets[index] is SplitterControl splitter ? !splitter.Owner.IsTabStopForDivider : !targets[index].IsTabStop) continue;
            target = targets[index];
            break;
        }
        if (target is null) return false;
        if (FindDataGrid(target) is { } targetGrid && targetGrid.IsOffscreenSelectionFocusAnchor(target))
        {
            MenuInputState revealState = CaptureMenuInputState();
            Control? previousFocus = _focusedControl;
            long focusRevision = _keyboardFocusRevision, inputRevision = _inputRevision, interaction = _interactionGeneration;
            long rowGeneration = targetGrid.RowGeneration, editGeneration = targetGrid.EditGeneration;
            (int Row, int Column)? selectedCell = targetGrid.SelectedCell;
            int focusRow = selectedCell?.Row ?? 0, focusColumn = selectedCell?.Column ?? 0;
            long rowIdentity = targetGrid.GetCellRowIdentity(focusRow);
            if (!_keyboardFocused || !revealState.KeyboardFocused || !IsEnabled(targetGrid) || !IsInRoot(targetGrid) ||
                !targetGrid.PrepareSelectedCellForFocus()) return false;
            EnsureCurrent();
            if (_disposed || !_keyboardFocused || !IsMenuInputStateCurrent(revealState) ||
                _keyboardFocusRevision != focusRevision || _inputRevision != inputRevision || _interactionGeneration != interaction ||
                !ReferenceEquals(_focusedControl, previousFocus) || targetGrid.IsDisposed || targetGrid.RowGeneration != rowGeneration ||
                targetGrid.EditGeneration != editGeneration || targetGrid.SelectedCell != selectedCell ||
                targetGrid.GetCellRowIdentity(focusRow) != rowIdentity ||
                !IsEnabled(targetGrid) || !IsInRoot(targetGrid)) return false;
            Control? preparedTarget = targetGrid.GetFocusCellTarget(focusRow, focusColumn);
            if (preparedTarget is null || !preparedTarget.IsTabStop || !IsVisibleForInput(preparedTarget)) return false;
            target = preparedTarget;
            placed.Add(target);
        }
        long attachmentVersion = target.AttachmentVersion;
        RadioButtonGroup? radioGroup = target is RadioButton radioTarget ? radioTarget.Group : null;
        long radioRevision = 0;
        if (radioGroup is not null && !radioGroup.TryGetRevision(out radioRevision)) return false;
        bool TabAuthorityCurrent() => !target.IsDisposed && target.AttachmentVersion == attachmentVersion &&
            (target is SplitterControl splitter ? splitter.Owner.IsTabStopForDivider : target.IsTabStop) &&
            (radioGroup is null || radioGroup.TryGetRevision(out long currentRadioRevision) && currentRadioRevision == radioRevision);
        ToolBarStamp? toolbarRevealStamp = target is Button toolbarTarget && toolbarTarget.Parent is ToolBar
            ? CaptureToolBarStamp(toolbarTarget) : null;
        long toolbarButtonDisableRevision = toolbarRevealStamp?.Button.DisableRevision ?? 0;
        bool focusRequestCompleted = toolbarRevealStamp is { } targetStamp
            ? SetFocusedControl(target, NumericFocusDisposition.Commit, operationSerial, toolbarRequest: targetStamp,
                targetAuthority: TabAuthorityCurrent)
            : SetFocusedControl(target, NumericFocusDisposition.Commit, operationSerial, targetAuthority: TabAuthorityCurrent);
        if (operationSerial != 0 && !focusRequestCompleted) return false;
        if (target is RadioButton && !focusRequestCompleted) return true;
        if (toolbarRevealStamp is not null && !focusRequestCompleted) return true;
        if (_disposed || target.IsDisposed || target.AttachmentVersion != attachmentVersion ||
            !IsInRoot(target) || !ReferenceEquals(_focusedControl, target)) return true;
        if (!TabAuthorityCurrent()) return operationSerial == 0;
        completed = CaptureMenuInputState();
        if (toolbarRevealStamp is { } revealStamp && target is Button toolbarButton)
            RevealToolBarButton(toolbarButton, revealStamp, toolbarButtonDisableRevision);
        else
        {
            EnsureCurrent();
            if (operationSerial != 0 && !IsMenuInputStateCurrent(completed)) return false;
            if (!TabAuthorityCurrent() || !ReferenceEquals(_focusedControl, target)) return operationSerial == 0;
            RevealFocusedControl(target, attachmentVersion, targetAuthority: TabAuthorityCurrent);
        }
        if (!TabAuthorityCurrent() || !ReferenceEquals(_focusedControl, target)) return operationSerial == 0;
        if (operationSerial != 0 && !IsMenuInputStateCurrent(completed)) return false;
        return true;
    }

    private RadioButton? FindRadioTabCandidate(RadioButtonGroup group, HashSet<Control> placed)
    {
        if (group.IsRetired) return null;
        RadioButton[] eligible = group.EnumerateButtons().Where(button => placed.Contains(button) &&
            group.IsEligible(button) && IsVisibleForInput(button)).ToArray();
        RadioButton? selected = group.SelectedButton;
        if (selected is not null && eligible.Contains(selected, ReferenceEqualityComparer.Instance) && selected.IsTabStop)
            return selected;
        return eligible.FirstOrDefault(button => button.IsTabStop);
    }

    internal bool SplitterKeyPressed(EditorKey key, bool shift, bool control, bool alt)
    {
        VerifyOwnerThread(); ThrowIfDisposed(); EnsureCurrent();
        if (!_keyboardFocused || _inputOwner != InputOwner.None || shift || control || alt || _focusedControl is not SplitterControl splitter || !IsEnabled(splitter)) return false;
        if (key is not (EditorKey.Left or EditorKey.Right or EditorKey.Up or EditorKey.Down or EditorKey.Home or EditorKey.End)) return false;
        if (!TryGetSplitGeometry(splitter, _completedBlockLayout, out SplitGeometry geometry)) return true;
        bool horizontal = splitter.Owner.Orientation == SplitOrientation.LeftRight;
        if (key is EditorKey.Home or EditorKey.End)
        {
            double first = key == EditorKey.Home ? splitter.Owner.FirstPaneMinimum : geometry.MaximumFirstSize;
            SetSplitPreferredFromSize(splitter, first, geometry);
            return true;
        }
        if (horizontal && key is not (EditorKey.Left or EditorKey.Right) || !horizontal && key is not (EditorKey.Up or EditorKey.Down)) return false;
        double delta = key is EditorKey.Left or EditorKey.Up ? -1 : 1;
        SetSplitPreferredFromSize(splitter, Math.Clamp(geometry.UsedFirstSize + delta,
            splitter.Owner.FirstPaneMinimum, geometry.MaximumFirstSize), geometry);
        return true;
    }

    internal bool SplitterEscapePressed()
    {
        if (_dragDrop?.HasInputOperation == true)
        {
            _dragDrop.Cancel(DragCompletionReason.Escape);
            return true;
        }
        VerifyOwnerThread(); ThrowIfDisposed(); EnsureCurrent();
        if (_activeSplitter is null || _inputOwner != InputOwner.Mouse) return false;
        _inputRevision++;
        long previousInteraction = _interactionGeneration;
        ClearSplitCapture();
        _activeControl = null;
        SetInputOwner(InputOwner.None);
        long expectedInteraction = _interactionGeneration;
        if (expectedInteraction == unchecked(previousInteraction + 1))
            ClearActivePathForSplitRelease(expectedInteraction);
        return true;
    }

    internal bool TreeNavigationKey(EditorKey key, bool shift, bool control, bool alt, bool super = false)
    {
        VerifyOwnerThread();
        if (!alt && !super && !_ownsRoot && _keyboardFocused && _focusedControl is Button listFocused &&
            ListBox.TryGetOwnedButton(listFocused, out ListBox extendedList, out _, out _) &&
            key is EditorKey.Up or EditorKey.Down or EditorKey.Home or EditorKey.End)
        {
            if (extendedList.SelectionMode != ListBoxSelectionMode.Extended && (shift || control)) return false;
            if (_inputOwner != InputOwner.None) return false;
            long focusRevision = _keyboardFocusRevision, inputRevision = _inputRevision, interaction = _interactionGeneration;
            long ownerRevision = extendedList.Revision, ownerAttachment = extendedList.AttachmentVersion, rowAttachment = listFocused.AttachmentVersion;
            ListBoxSelectionMode mode = extendedList.SelectionMode;
            DisableRevisionStamp? disable = CaptureDisableRevisionStamp(listFocused);
            EnsureCurrent();
            if (_disposed || !_keyboardFocused || !ReferenceEquals(_focusedControl, listFocused) || _inputOwner != InputOwner.None ||
                _keyboardFocusRevision != focusRevision || _inputRevision != inputRevision || _interactionGeneration != interaction ||
                disable is { IsCurrent: false } || extendedList.IsDisposed || extendedList.AttachmentVersion != ownerAttachment ||
                extendedList.Revision != ownerRevision || extendedList.SelectionMode != mode || listFocused.IsDisposed ||
                listFocused.AttachmentVersion != rowAttachment || !IsListInputCurrent(extendedList, listFocused) || !IsCurrentKeyboardTarget(listFocused)) return true;
            extendedList.Navigate(key, shift, control);
            return true;
        }
        if (_focusedControl is ListViewRow viewRow && ListView.TryGetOwnedRow(viewRow, out ListView view, out _, out bool header) && !header)
        {
            if (!_keyboardFocused || alt || super || _inputOwner != InputOwner.None) return false;
            if (key is EditorKey.Left or EditorKey.Right)
            {
                if (shift || control || super) return false;
                EnsureCurrent(); if (_disposed || !IsListViewInputCurrent(view, viewRow)) return true;
                view.HorizontalScrollBar.MoveScrollOffset(key == EditorKey.Left ? -ScrollBar.WheelStep : ScrollBar.WheelStep);
                _changed(); return true;
            }
            if (key is not (EditorKey.Up or EditorKey.Down or EditorKey.Home or EditorKey.End)) return false;
            if (view.SelectionMode != ListViewSelectionMode.Extended && (shift || control)) return false;
            if (viewRow.Item is not { } rowItem) return true;
            long focusRevision = _keyboardFocusRevision, inputRevision = _inputRevision, interaction = _interactionGeneration;
            ListViewRowGestureAdmission admission = CaptureListViewRowGesture(viewRow, rowItem);
            DisableRevisionStamp? disable = CaptureDisableRevisionStamp(viewRow);
            EnsureCurrent();
            if (_disposed || !_keyboardFocused || !ReferenceEquals(_focusedControl, viewRow) || _inputOwner != InputOwner.None ||
                _keyboardFocusRevision != focusRevision || _inputRevision != inputRevision || _interactionGeneration != interaction ||
                disable is { IsCurrent: false } || !IsCurrentListViewRowGesture(admission) || !IsListViewInputCurrent(view, viewRow) ||
                !IsCurrentKeyboardTarget(viewRow)) return true;
            view.Navigate(key, shift, control); return true;
        }
        if (!_keyboardFocused || shift || control || alt || _inputOwner != InputOwner.None) return false;
        if (_focusedControl is Button calendarDay && FindCalendar(calendarDay) is { } calendar && calendar.TryGetPartDate(calendarDay, out _) && calendar.IsPartAvailable(calendarDay))
            return CalendarNavigationKey(key, shift, control, alt);
        if (!_keyboardFocused || shift || control || alt || _inputOwner != InputOwner.None || _focusedControl is not Button focused) return false;
        if (ListBox.TryGetOwnedButton(focused, out ListBox list, out _, out _))
        {
            EnsureCurrent();
            if (_disposed || !IsListInputCurrent(list, focused)) return true;
            if (key is not (EditorKey.Up or EditorKey.Down or EditorKey.Home or EditorKey.End)) return false;
            list.Navigate(key);
            return true;
        }
        if (!TreeView.TryGetOwnedButton(focused, out TreeView tree, out _, out _)) return false;
        EnsureCurrent();
        if (_disposed || !IsTreeInputCurrent(tree, focused)) return true;
        if (key is not (EditorKey.Up or EditorKey.Down or EditorKey.Home or EditorKey.End or EditorKey.Left or EditorKey.Right)) return false;
        tree.Navigate(key);
        return true;
    }

    internal bool TreeActivationKeyPressed(bool repeat, bool noModifiers)
    {
        VerifyOwnerThread();
        if (!noModifiers || !_keyboardFocused || _inputOwner != InputOwner.None ||
            _focusedControl is not Button focused || !TreeView.TryGetOwnedButton(focused, out TreeView tree, out TreeNode? node, out _) ||
            !tree.HasActivationHandler) return false;
        long focusRevision = _keyboardFocusRevision, inputRevision = _inputRevision, interaction = _interactionGeneration;
        long treeRevision = tree.Revision, treeAttachment = tree.AttachmentVersion, rowAttachment = focused.AttachmentVersion;
        EnsureCurrent();
        if (_disposed || !_keyboardFocused || _inputOwner != InputOwner.None || !ReferenceEquals(_focusedControl, focused) ||
            _keyboardFocusRevision != focusRevision || _inputRevision != inputRevision || _interactionGeneration != interaction ||
            tree.IsDisposed || tree.AttachmentVersion != treeAttachment || tree.Revision != treeRevision || focused.IsDisposed ||
            focused.AttachmentVersion != rowAttachment || !IsTreeInputCurrent(tree, focused) || !IsCurrentKeyboardTarget(focused)) return true;
        if (repeat) return true;
        _inputRevision++;
        tree.RequestActivation(node);
        return true;
    }

    internal bool PageNavigationKey(bool forward, bool shift, bool control, bool alt, bool super)
    {
        VerifyOwnerThread(); ThrowIfDisposed();
        if (!_keyboardFocused || alt || super || _inputOwner != InputOwner.None) return false;
        Control? source = _focusedControl;
        Button? listButton = source as Button;
        ListViewRow? viewRow = source as ListViewRow;
        ListBox? list = listButton is not null && ListBox.TryGetOwnedButton(listButton, out ListBox capturedList, out _, out _)
            ? capturedList : null;
        ListViewItem? sourceItem = null;
        ListView? view = viewRow is not null && ListView.TryGetOwnedRow(viewRow, out ListView capturedView, out sourceItem, out bool isHeader) &&
            !isHeader && sourceItem is not null ? capturedView : null;
        TreeView? tree = listButton is not null && TreeView.TryGetOwnedButton(listButton, out TreeView capturedTree, out _, out _)
            ? capturedTree : null;
        TreeNode? selectedTreeSource = tree?.SelectedNode;

        if (view is not null)
        {
            if (view.SelectionMode != ListViewSelectionMode.Extended && (shift || control) ||
                !IsListViewInputCurrent(view, viewRow!) || !IsCurrentKeyboardTarget(viewRow!) ||
                !IsTypeAheadOwnerEligible(view) || !IsTypeAheadControlEligible(viewRow!)) return false;
        }
        else if (list is not null)
        {
            if (list.SelectionMode != ListBoxSelectionMode.Extended && (shift || control) ||
                !IsListInputCurrent(list, listButton!) || !IsCurrentKeyboardTarget(listButton!) ||
                !IsTypeAheadOwnerEligible(list) || !IsTypeAheadControlEligible(listButton!)) return false;
        }
        else if (tree is not null)
        {
            if (shift || control || !IsTreeInputCurrent(tree, listButton!) || !IsCurrentKeyboardTarget(listButton!) ||
                !IsTypeAheadOwnerEligible(tree) || !IsTypeAheadControlEligible(listButton!)) return false;
        }
        else return false;

        long focusRevision = _keyboardFocusRevision, inputRevision = _inputRevision, interaction = _interactionGeneration;
        long sourceAttachment = source!.AttachmentVersion;
        DisableRevisionStamp? disableStamp = CaptureDisableRevisionStamp(source);
        long ownerRevision = view?.Revision ?? list?.Revision ?? tree?.Revision ?? 0;
        long ownerAttachment = view?.AttachmentVersion ?? list?.AttachmentVersion ?? tree?.AttachmentVersion ?? 0;
        ListViewSelectionMode viewMode = view?.SelectionMode ?? ListViewSelectionMode.Single;
        ListBoxSelectionMode listMode = list?.SelectionMode ?? ListBoxSelectionMode.Single;
        EnsureCurrent();
        if (_disposed || !_keyboardFocused || _inputOwner != InputOwner.None || !ReferenceEquals(_focusedControl, source) ||
            _keyboardFocusRevision != focusRevision || _inputRevision != inputRevision || _interactionGeneration != interaction ||
            disableStamp is { IsCurrent: false } || source.IsDisposed || source.AttachmentVersion != sourceAttachment) return true;
        if (view is not null && (view.IsDisposed || view.Revision != ownerRevision || view.AttachmentVersion != ownerAttachment ||
            view.SelectionMode != viewMode || !ReferenceEquals(viewRow!.Item, sourceItem) ||
            !ListView.TryGetOwnedRow(viewRow, out ListView currentView, out ListViewItem? currentItem, out bool currentHeader) ||
            !ReferenceEquals(currentView, view) || !ReferenceEquals(currentItem, sourceItem) || currentHeader ||
            !IsListViewInputCurrent(view, viewRow) || !IsCurrentKeyboardTarget(viewRow) ||
            !IsTypeAheadOwnerEligible(view) || !IsTypeAheadControlEligible(viewRow))) return true;
        if (list is not null && (list.IsDisposed || list.Revision != ownerRevision || list.AttachmentVersion != ownerAttachment ||
            list.SelectionMode != listMode || !ListBox.TryGetOwnedButton(listButton!, out ListBox currentList, out _, out _) ||
            !ReferenceEquals(currentList, list) || !IsListInputCurrent(list, listButton!) || !IsCurrentKeyboardTarget(listButton!) ||
            !IsTypeAheadOwnerEligible(list) || !IsTypeAheadControlEligible(listButton!))) return true;
        if (tree is not null && (tree.IsDisposed || tree.Revision != ownerRevision || tree.AttachmentVersion != ownerAttachment ||
            !ReferenceEquals(tree.SelectedNode, selectedTreeSource) || !TreeView.TryGetOwnedButton(listButton!, out TreeView currentTree, out _, out _) ||
            !ReferenceEquals(currentTree, tree) || !IsTreeInputCurrent(tree, listButton!) || !IsCurrentKeyboardTarget(listButton!) ||
            !IsTypeAheadOwnerEligible(tree) || !IsTypeAheadControlEligible(listButton!))) return true;

        BlockLayoutResult? layout = _usesBlockLayout && !_modelDirty && !_stateChanged ? _completedBlockLayout : null;
        _inputRevision++;
        if (view is not null) view.PageNavigate(forward, layout, shift, control);
        else if (list is not null) list.PageNavigate(forward, layout, shift, control);
        else tree!.PageNavigate(forward, layout, selectedTreeSource);
        return true;
    }

    internal bool CalendarNavigationKey(EditorKey key, bool shift, bool control, bool alt)
    {
        VerifyOwnerThread();
        if (!_keyboardFocused || shift || control || alt || _inputOwner != InputOwner.None) return false;
        EnsureCurrent();
        if (!_keyboardFocused || _inputOwner != InputOwner.None || _focusedControl is not Button focused ||
            FindCalendar(focused) is not { } calendar || !calendar.TryGetPartDate(focused, out _) || !calendar.IsPartAvailable(focused)) return false;
        long ownerAttachment = calendar.AttachmentVersion, ownerDisableRevision = calendar.DisableRevision;
        long focusedAttachment = focused.AttachmentVersion, focusRevision = _keyboardFocusRevision, inputRevision = _inputRevision;
        long expectedMappingRevision = unchecked(calendar.MappingRevision + 1);
        if (!calendar.Navigate(key, out Button? target) || target is null) return false;
        if (calendar.MappingRevision != expectedMappingRevision) return true;
        if (!calendar.TryGetPartDate(target, out DateOnly targetDate) || !IsCurrentCalendarButtonMapping(
            new CalendarButtonSnapshot(calendar, target, targetDate, ownerAttachment, ownerDisableRevision,
                target.AttachmentVersion, expectedMappingRevision, focusRevision, inputRevision))) return true;
        long targetAttachment = target.AttachmentVersion;
        EnsureCurrent();
        bool focusRetained = ReferenceEquals(_focusedControl, focused) && _keyboardFocusRevision == focusRevision && _inputRevision == inputRevision;
        bool retiredByMapping = _focusedControl is null && _keyboardFocusRevision == unchecked(focusRevision + 1) &&
            _inputRevision == unchecked(inputRevision + 1) && !IsEnabled(focused);
        if (_disposed || !_keyboardFocused || _inputOwner != InputOwner.None || !calendar.IsOwnerEligible || calendar.AttachmentVersion != ownerAttachment || calendar.DisableRevision != ownerDisableRevision ||
            calendar.MappingRevision != expectedMappingRevision || focused.IsDisposed || focused.AttachmentVersion != focusedAttachment ||
            !ReferenceEquals(FindCalendar(focused), calendar) || target.IsDisposed || target.AttachmentVersion != targetAttachment ||
            !calendar.TryGetPartDate(target, out DateOnly currentTargetDate) || currentTargetDate != targetDate ||
            !IsCurrentCalendarButtonMapping(new CalendarButtonSnapshot(calendar, target, targetDate, ownerAttachment, ownerDisableRevision,
                targetAttachment, expectedMappingRevision, focusRevision, inputRevision)) || (!focusRetained && !retiredByMapping) ||
            !IsCurrentKeyboardTarget(target) || !HasPlacement(target)) return true;
        SetFocusedControl(target);
        return true;
    }

    private static Calendar? FindCalendar(UiNode node)
    {
        if (node is null || node.IsDisposed) return null;
        if (node is Button { CalendarOwner: { IsDisposed: false } owner }) return owner;
        for (UiNode? current = node; current is not null; current = current.Parent)
        {
            if (current.IsDisposed) return null;
            if (current is Calendar calendar) return calendar;
        }
        return null;
    }

    private CalendarButtonSnapshot? CaptureCalendarButtonSnapshot(Button button, bool requireKeyboardFocus)
    {
        Calendar? owner = FindCalendar(button);
        if (owner is null || !owner.IsOwnerEligible || !owner.OwnsPart(button) ||
            !owner.TryGetPartDate(button, out DateOnly date) || !owner.IsPartAvailable(button) ||
            requireKeyboardFocus && (!_keyboardFocused || !ReferenceEquals(_focusedControl, button))) return null;
        return new CalendarButtonSnapshot(owner, button, date, owner.AttachmentVersion, owner.DisableRevision,
            button.AttachmentVersion, owner.MappingRevision, _keyboardFocusRevision, _inputRevision, unchecked(++_nextCalendarCaptureId));
    }

    private bool IsCurrentCalendarButtonMapping(CalendarButtonSnapshot snapshot) =>
        !snapshot.Owner.IsDisposed && snapshot.Owner.IsOwnerEligible && IsInRoot(snapshot.Owner) &&
        snapshot.Owner.AttachmentVersion == snapshot.OwnerAttachment && snapshot.Owner.DisableRevision == snapshot.OwnerDisableRevision &&
        snapshot.Part.CalendarOwner == snapshot.Owner && snapshot.Owner.OwnsPart(snapshot.Part) && !snapshot.Part.IsDisposed &&
        snapshot.Part.AttachmentVersion == snapshot.PartAttachment && snapshot.Owner.MappingRevision == snapshot.MappingRevision &&
        snapshot.Owner.TryGetPartDate(snapshot.Part, out DateOnly date) && date == snapshot.Date && snapshot.Owner.IsPartAvailable(snapshot.Part);

    private bool IsCurrentDatePickerCapture(DatePickerPointerCapture capture) =>
        !_disposed && _inputOwner == InputOwner.Mouse && Nullable.Equals(_activeDatePickerCapture, capture) &&
        ReferenceEquals(_activeButton, capture.Part) && ReferenceEquals(_activeControl, capture.Part) &&
        !capture.Owner.IsDisposed && capture.Owner.IsEnabled && capture.Owner.PartsAlive && IsInRoot(capture.Owner) &&
        _elements.Contains(capture.Owner, ReferenceEqualityComparer.Instance) && capture.Owner.AttachmentVersion == capture.OwnerAttachment &&
        capture.Owner.DisableRevision == capture.OwnerDisableRevision && capture.Owner.ValueRevision == capture.ValueRevision &&
        !capture.Part.IsDisposed && capture.Part.AttachmentVersion == capture.PartAttachment &&
        ReferenceEquals(capture.Part.Parent, capture.Owner) && _keyboardFocused && ReferenceEquals(_focusedControl, capture.Part) &&
        _controls.Contains(capture.Part, ReferenceEqualityComparer.Instance) && HasPlacement(capture.Part) &&
        IsCurrentKeyboardTarget(capture.Part, capture.PartAttachment) &&
        _keyboardFocusRevision == capture.FocusRevision && _interactionGeneration == capture.InteractionGeneration;

    private bool IsCurrentCalendarKeyboardSnapshot(CalendarButtonSnapshot snapshot) =>
        IsCurrentCalendarButtonMapping(snapshot) && _keyboardFocused && ReferenceEquals(_focusedControl, snapshot.Part) &&
        _keyboardFocusRevision == snapshot.FocusRevision && _inputRevision == snapshot.InputRevision;

    internal bool CalendarEnterPressed(bool isRepeat, bool shift, bool control, bool alt)
    {
        VerifyOwnerThread();
        if (!_keyboardFocused || shift || control || alt || _inputOwner != InputOwner.None || _focusedControl is not Button button ||
            FindCalendar(button) is null || !CalendarNavigationTarget(button)) return false;
        CalendarButtonSnapshot? snapshot = CaptureCalendarButtonSnapshot(button, requireKeyboardFocus: true);
        if (snapshot is null) return true;
        if (isRepeat) return true;
        EnsureCurrent();
        if (_inputOwner != InputOwner.None || !IsCurrentCalendarKeyboardSnapshot(snapshot.Value) || !_controls.Contains(button, ReferenceEqualityComparer.Instance) ||
            !HasPlacement(button)) return true;
        button.DispatchClick();
        return true;
    }

    internal bool CustomControlEnterPressed(bool isRepeat, bool shift, bool control, bool alt)
    {
        VerifyOwnerThread();
        if (!_keyboardFocused || shift || control || alt || _inputOwner != InputOwner.None ||
            _focusedControl is not CustomControl custom || !IsCurrentKeyboardTarget(custom)) return false;
        if (isRepeat) return true;
        long attachment = custom.AttachmentVersion, focusRevision = _keyboardFocusRevision;
        long inputRevision = _inputRevision, interaction = _interactionGeneration;
        DisableRevisionStamp? disable = CaptureDisableRevisionStamp(custom);
        EnsureCurrent();
        if (_disposed || disable is { IsCurrent: false } || !_keyboardFocused || _inputOwner != InputOwner.None ||
            _keyboardFocusRevision != focusRevision || _inputRevision != inputRevision || _interactionGeneration != interaction ||
            custom.IsDisposed || custom.AttachmentVersion != attachment || !ReferenceEquals(_focusedControl, custom) ||
            !IsCurrentKeyboardTarget(custom, attachment)) return true;
        ((IActivationControl)custom).DispatchActivation();
        return true;
    }

    private bool CalendarNavigationTarget(Button button) => FindCalendar(button) is { } calendar &&
        calendar.TryGetPartDate(button, out _) && calendar.IsPartAvailable(button);

    private void RequestListFocus(ListBox list, ListItem? item)
    {
        if (_disposed || list.IsDisposed) return;
        list.SetFocusIntentGuard(_keyboardFocusRevision, ReferenceEquals(_focusedList, list));
        if (!_disposed && !_updating && _hasViewport && !list.IsDisposed) ApplyListFocusIntent(list);
    }

    private Func<bool> CaptureListFocusRequestGuard(ListBox list, ListItem? item)
    {
        Control? originalFocus = _focusedControl;
        bool originalKeyboardFocus = _keyboardFocused;
        InputOwner originalInputOwner = _inputOwner;
        long focusRevision = _keyboardFocusRevision, inputRevision = _inputRevision, interaction = _interactionGeneration;
        long ownerAttachment = list.AttachmentVersion;
        long ownerRevision = list.Revision;
        ListBoxSelectionMode mode = list.SelectionMode;
        ListItem? selectionAnchor = list.SelectionAnchor;
        long ownerDisableRevision = list.DisableRevision;
        Button? target = item is null ? list.EmptyRow : list.Row(item);
        long targetAttachment = target?.AttachmentVersion ?? 0;
        DisableRevisionStamp? targetDisable = target is null ? null : CaptureDisableRevisionStamp(target);
        return () => !_disposed && _keyboardFocused == originalKeyboardFocus && _inputOwner == originalInputOwner &&
            ReferenceEquals(_focusedList, list) && ReferenceEquals(_focusedControl, originalFocus) &&
            _keyboardFocusRevision == focusRevision && _inputRevision == inputRevision && _interactionGeneration == interaction &&
            !list.IsDisposed && list.AttachmentVersion == ownerAttachment && list.Revision == ownerRevision && list.SelectionMode == mode &&
            ReferenceEquals(list.SelectionAnchor, selectionAnchor) &&
            list.DisableRevision == ownerDisableRevision && IsInRoot(list) && target is not null && !target.IsDisposed &&
            target.AttachmentVersion == targetAttachment && targetDisable is not { IsCurrent: false } &&
            list.IsFocusIntentTargetValid(item) && ReferenceEquals(target, item is null ? list.EmptyRow : list.Row(item));
    }

    private void ProcessPendingListFocus()
    {
        if (_disposed || _updating || !_hasViewport) return;
        foreach (ListBox list in _elements.OfType<ListBox>())
        {
            if (_disposed) return;
            ApplyListFocusIntent(list);
        }
    }

    private void ApplyListFocusIntent(ListBox list)
    {
        if (!list.TryGetFocusIntent(out ListItem? item, out long generation, out long attachment,
            out long keyboardRevision, out bool requiresListFocus, out _, out Func<bool>? authority)) return;
        if (authority is not null && !authority()) { list.ClearFocusIntent(generation, attachment); return; }
        if (list.IsDisposed || list.AttachmentVersion != attachment || !list.IsFocusIntentTargetValid(item))
        { list.ClearFocusIntent(generation, attachment); return; }
        if (!requiresListFocus || _keyboardFocusRevision != keyboardRevision || !ReferenceEquals(_focusedList, list))
        { list.ClearFocusIntent(generation, attachment); return; }
        if (!IsInRoot(list) || !IsEnabled(list) || TryGetHiddenPageOwner(list, out _))
        { list.ClearFocusIntent(generation, attachment); return; }
        if (_updating || _modelDirty || _stateChanged) return;
        Button? target = item is null ? list.EmptyRow : list.Row(item);
        if (target is null || target.IsDisposed || !IsInRoot(target) || !_controls.Contains(target, ReferenceEqualityComparer.Instance) ||
            !IsEnabled(target) || !HasPlacement(target) || TryGetHiddenPageOwner(target, out _))
        { list.ClearFocusIntent(generation, attachment); return; }
        if (authority is not null && (!IsTypeAheadOwnerEligible(list) || !IsTypeAheadControlEligible(target)))
        { list.ClearFocusIntent(generation, attachment); return; }
        long targetAttachment = target.AttachmentVersion;
        if (!list.HasCurrentFocusIntent(out _, out long currentGeneration, out long currentAttachment, out long currentKeyboardRevision,
            out _, out Func<bool>? currentAuthority) || currentAuthority is not null && !currentAuthority() ||
            currentGeneration != generation || currentAttachment != attachment || currentKeyboardRevision != keyboardRevision ||
            list.AttachmentVersion != attachment || target.IsDisposed || target.AttachmentVersion != targetAttachment) return;
        SetFocusedControl(target);
        if (!_disposed && !list.IsDisposed && list.AttachmentVersion == attachment &&
            !target.IsDisposed && target.AttachmentVersion == targetAttachment)
            list.ClearFocusIntent(generation, attachment);
    }

    private bool IsListInputCurrent(ListBox list, Button focused) => !_disposed && _keyboardFocused && !list.IsDisposed && !focused.IsDisposed &&
        IsInRoot(list) && list.IsEnabled && IsEnabled(focused) && ContainsCurrentControl(focused) &&
        HasPlacement(focused) && !TryGetHiddenPageOwner(list, out _);

    private bool IsListLogicallyFocused(ListBox list) => ReferenceEquals(_focusedList, list);
    private ListItem? GetListFocusedItem(ListBox list) => ReferenceEquals(_focusedList, list) ? _focusedListItem : null;
    private Button? GetListFocusedControl(ListBox list) => ReferenceEquals(_focusedList, list) &&
        _focusedControl is Button button && !button.IsDisposed ? button : null;

    private (IReadOnlyList<ListItem> EligibleItems, TypeAheadEligibilitySnapshot Snapshot) CaptureTypeAheadEligibility(ListBox list)
    {
        List<ListItem> items = list.Items.ToList();
        List<ListItem> eligible = [];
        List<(UiElement Element, long Attachment, long Disable, long DragEligibility)> elements = [];
        void CaptureAncestry(UiNode? node)
        {
            for (; node is not null; node = node.Parent)
                if (node is UiElement element)
                    elements.Add((element, element.AttachmentVersion, element.DisableRevision, element.DragEligibilityRevision));
        }
        CaptureAncestry(list);
        foreach (ListItem item in items)
        {
            Button? row = list.Row(item);
            if (row is null) continue;
            CaptureAncestry(row);
            if (IsTypeAheadControlEligible(row) && IsTypeAheadOwnerEligible(list)) eligible.Add(item);
        }
        return (eligible, new TypeAheadEligibilitySnapshot(elements.ToArray(), eligible.ToArray()));
    }

    private (IReadOnlyList<ListViewItem> EligibleItems, ListViewTypeAheadSnapshot Snapshot) CaptureListViewTypeAheadEligibility(ListView view)
    {
        List<ListViewItem> items = view.Items.ToList();
        List<ListViewItem> eligible = [];
        List<(UiElement Element, long Attachment, long Disable, long DragEligibility)> elements = [];
        void CaptureAncestry(UiNode? node)
        {
            while (node is not null)
            {
                if (node is UiElement element)
                    elements.Add((element, element.AttachmentVersion, element.DisableRevision, element.DragEligibilityRevision));
                if (node.IsDisposed || node.IsDetaching) break;
                node = node.Parent;
            }
        }
        CaptureAncestry(view);
        bool ownerEligible = IsTypeAheadOwnerEligible(view);
        foreach (ListViewItem item in items)
        {
            ListViewRow? row = view.Row(item);
            if (row is null) continue;
            CaptureAncestry(row);
            bool rowEligible = view.IsCurrentPrivateRow(row) && IsTypeAheadControlEligible(row);
            if (ownerEligible && rowEligible) eligible.Add(item);
        }
        return (eligible, new ListViewTypeAheadSnapshot(elements.ToArray(), items.ToArray(), items.Select(item => item.Cell(0)).ToArray()));
    }

    private bool IsTypeAheadOwnerEligible(UiElement owner) => !owner.IsDisposed && IsInRoot(owner) &&
        !TryGetHiddenPageOwner(owner, out _) && TypeAheadAncestorsEligible(owner);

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
        GetEffective(stamp.Element, StyleProperties.Visibility) == VisibilityMode.Visible &&
        GetEffective(stamp.Element, LayoutProperties.Display) != LayoutDisplay.None);

    private bool IsTypeAheadControlEligible(Control control) => !control.IsDisposed && IsInRoot(control) &&
        _controls.Contains(control, ReferenceEqualityComparer.Instance) && HasPlacement(control) &&
        !TryGetHiddenPageOwner(control, out _) && TypeAheadAncestorsEligible(control);

    private bool TypeAheadAncestorsEligible(UiNode node)
    {
        for (UiNode? current = node; current is not null; current = current.Parent)
            if (current is UiElement element && (element.IsDisposed || !element.IsEnabled ||
                GetEffective(element, StyleProperties.Visibility) != VisibilityMode.Visible ||
                GetEffective(element, LayoutProperties.Display) == LayoutDisplay.None)) return false;
        return true;
    }

    private ListViewFocusGuard CaptureListViewFocusGuard(ListView view)
    {
        ListViewRow? origin = _keyboardFocused && ReferenceEquals(_focusedListView, view) && _focusedControl is ListViewRow row &&
            view.TryGetRow(row, out _, out _, out bool header) && !header ? row : null;
        return new(_keyboardFocusRevision, _inputRevision, _interactionGeneration, origin is not null,
            view.AttachmentVersion, view.LifecycleGeneration, view.EligibilityGeneration, origin,
            origin?.AttachmentVersion ?? 0, origin?.EligibilityGeneration ?? 0, null, 0, view.FocusIntentGeneration);
    }

    private void RequestListViewFocus(ListView view, ListViewItem? item, long generation, ListViewFocusGuard guard)
    {
        if (_disposed || view.IsDisposed || !view.HasCurrentFocusIntent(out _, out long currentGeneration, out long attachment, out ListViewFocusGuard currentGuard, out _) ||
            currentGeneration != generation || attachment != guard.AttachmentVersion || currentGuard != guard) return;
        if (!_updating && _hasViewport) ApplyListViewFocusIntent(view);
    }
    private void ProcessPendingListViewFocus()
    {
        if (_disposed || _updating || !_hasViewport) return;
        foreach (ListView view in _elements.OfType<ListView>()) { if (_disposed) return; ApplyListViewFocusIntent(view); }
    }
    private void ApplyListViewFocusIntent(ListView view)
    {
        if (!view.HasCurrentFocusIntent(out ListViewItem? item, out long generation, out long attachment, out ListViewFocusGuard guard, out bool structural)) return;
        if (IsApplyingListViewFocusIntent(view, generation)) return;
        if (view.IsDisposed || view.AttachmentVersion != attachment || !view.IsCurrentFocusSelectionAuthority(generation, attachment) || !view.IsFocusIntentTargetValid(item))
        { view.ClearFocusIntent(generation, attachment); return; }
        ListViewRow? target = item is null ? view.EmptyRow : view.Row(item);
        if (target is null || target.IsDisposed || !IsCurrentListViewFocusGuard(view, guard, target, structural))
        { view.ClearFocusIntent(generation, attachment); return; }
        bool selectionStamped = view.HasFocusSelectionAuthority(generation, attachment);
        if (!IsInRoot(view) || !IsListViewEnabled(view) || TryGetHiddenPageOwner(view, out _) || _modelDirty ||
            selectionStamped && (_updating || _stateChanged)) return;
        if (!IsInRoot(target) || !_controls.Contains(target, ReferenceEqualityComparer.Instance) ||
            !IsEnabled(target) || !HasPlacement(target) || TryGetHiddenPageOwner(target, out _)) return;
        long targetAttachment = target.AttachmentVersion;
        if (!view.HasCurrentFocusIntent(out _, out long currentGeneration, out long currentAttachment, out ListViewFocusGuard currentGuard, out _) ||
            currentGeneration != generation || currentAttachment != attachment || currentGuard != guard || !IsCurrentListViewFocusGuard(view, guard, target, structural) ||
            !view.IsCurrentFocusSelectionAuthority(generation, attachment) || view.AttachmentVersion != attachment || target.IsDisposed || target.AttachmentVersion != targetAttachment) return;
        long modelRevision = selectionStamped ? _modelRevision : 0;
        UiNode sourceNode = guard.OriginRow is { IsDisposed: false, IsAttached: true } source ? source : view;
        TypeAheadAncestorStamp[] sourceAncestry = selectionStamped ? CaptureTypeAheadAncestry(sourceNode) : [];
        TypeAheadAncestorStamp[] targetAncestry = selectionStamped ? CaptureTypeAheadAncestry(target) : [];
        bool TargetAuthorityCurrent() => view.HasCurrentFocusIntent(out _, out long activeGeneration, out long activeAttachment, out _, out _) &&
            activeGeneration == generation && activeAttachment == attachment && view.IsCurrentFocusSelectionAuthority(generation, attachment) &&
            !view.IsDisposed && view.AttachmentVersion == attachment && view.IsStagedFocusIntentTargetValid(item, target) &&
            !target.IsDisposed && target.AttachmentVersion == targetAttachment && target.EligibilityGeneration == guard.TargetRowEligibilityGeneration &&
            (!selectionStamped || _modelRevision == modelRevision && IsTypeAheadAncestryCurrent(sourceAncestry) && IsTypeAheadAncestryCurrent(targetAncestry)) &&
            IsInRoot(view) && IsListViewEnabled(view) && IsInRoot(target) && _controls.Contains(target, ReferenceEqualityComparer.Instance) &&
            IsEnabled(target) && HasPlacement(target) && !TryGetHiddenPageOwner(view, out _);
        ListView? previousApplyingOwner = _applyingListViewFocusIntentOwner;
        long previousApplyingGeneration = _applyingListViewFocusIntentGeneration;
        _applyingListViewFocusIntentOwner = view;
        _applyingListViewFocusIntentGeneration = generation;
        try
        {
            bool focused = SetFocusedControl(target, targetAuthority: TargetAuthorityCurrent);
            if (focused && !_disposed && !view.IsDisposed && view.AttachmentVersion == attachment && !target.IsDisposed &&
                target.AttachmentVersion == targetAttachment && ReferenceEquals(_focusedControl, target) && TargetAuthorityCurrent())
                view.ClearFocusIntent(generation, attachment);
            else if (!TargetAuthorityCurrent() && view.HasCurrentFocusIntent(out _, out long finalGeneration, out long finalAttachment, out _, out _) &&
                finalGeneration == generation && finalAttachment == attachment) view.ClearFocusIntent(generation, attachment);
        }
        finally
        {
            if (IsApplyingListViewFocusIntent(view, generation))
            { _applyingListViewFocusIntentOwner = previousApplyingOwner; _applyingListViewFocusIntentGeneration = previousApplyingGeneration; }
        }
    }
    private bool IsApplyingListViewFocusIntent(ListView view, long generation) =>
        ReferenceEquals(_applyingListViewFocusIntentOwner, view) && _applyingListViewFocusIntentGeneration == generation;
    private bool IsCurrentListViewFocusGuard(ListView view, ListViewFocusGuard guard, ListViewRow target, bool structural) =>
        !_disposed && !view.IsDisposed && view.AttachmentVersion == guard.AttachmentVersion && view.LifecycleGeneration == guard.LifecycleGeneration &&
        _keyboardFocusRevision == guard.KeyboardRevision && _inputRevision == guard.InputRevision &&
        _interactionGeneration == guard.InteractionGeneration && guard.RequiresViewFocus &&
        _keyboardFocused && ReferenceEquals(_focusedListView, view) && view.EligibilityGeneration == guard.ViewEligibilityGeneration &&
        guard.OriginRow is { } origin && origin.EligibilityGeneration == guard.OriginRowEligibilityGeneration &&
        (structural || view.IsCurrentPrivateRow(origin) && ReferenceEquals(_focusedControl, origin)) &&
        ReferenceEquals(guard.TargetRow, target) && target.EligibilityGeneration == guard.TargetRowEligibilityGeneration;
    private bool IsCurrentStagedListViewFocus(ListView view, ListViewItem? item, ListViewFocusGuard guard, bool structural) =>
        !_disposed && structural && !view.IsDisposed && view.AttachmentVersion == guard.AttachmentVersion &&
        view.LifecycleGeneration == guard.LifecycleGeneration && view.EligibilityGeneration == guard.ViewEligibilityGeneration &&
        _keyboardFocusRevision == guard.KeyboardRevision && _inputRevision == guard.InputRevision &&
        _interactionGeneration == guard.InteractionGeneration && guard.RequiresViewFocus && _keyboardFocused &&
        ReferenceEquals(_focusedListView, view) && IsListViewEnabled(view) && guard.OriginRow is { } origin &&
        origin.EligibilityGeneration == guard.OriginRowEligibilityGeneration && guard.TargetRow is { } target &&
        !target.IsDisposed && target.IsEnabled && target.EligibilityGeneration == guard.TargetRowEligibilityGeneration &&
        view.IsStagedFocusIntentTargetValid(item, target);
    private bool IsListViewInputCurrent(ListView view, ListViewRow row) => !_disposed && _keyboardFocused && !view.IsDisposed && !row.IsDisposed &&
        IsInRoot(view) && IsListViewEnabled(view) && IsEnabled(row) && ContainsCurrentControl(row) &&
        HasPlacement(row) && !TryGetHiddenPageOwner(view, out _);
    private bool IsListViewLogicallyFocused(ListView view) => ReferenceEquals(_focusedListView, view);
    private ListViewItem? GetListViewFocusedItem(ListView view) => ReferenceEquals(_focusedListView, view) ? _focusedListViewItem : null;
    private Control? GetListViewFocusedControl(ListView view) => ReferenceEquals(_focusedListView, view) ? _focusedControl : null;
    private bool TryCaptureListViewCheckAdmission(ListViewRow row, ListViewItem item, double x, double y, bool pointer,
        out ListViewCheckAdmission admission)
    {
        admission = null!;
        if (!TryCaptureListViewCheckGeometry(row, out ListViewCheckGeometry geometry) ||
            !TryCaptureListViewCheckViewports(row, out IReadOnlyList<ListViewCheckViewport> viewports)) return false;
        ListView view = row.Owner;
        if (!view.CheckBoxes || !view.Owns(item) || !ReferenceEquals(row.Item, item)) return false;
        bool toggleIntent = !pointer || IsListViewCheckMarkerHit(geometry, x, y);
        admission = new(view, item, row, view.Revision, view.ColumnWidths, view.CheckBoxes, item.RawIsChecked, geometry,
            toggleIntent, view.AttachmentVersion, view.LifecycleGeneration, view.EligibilityGeneration,
            row.AttachmentVersion, row.EligibilityGeneration, _inputRevision, _keyboardFocusRevision, _interactionGeneration,
            _hasHostViewport, _viewport, _usesBlockLayout, _usesBlockLayout ? _viewport : default, viewports);
        return true;
    }

    private static ListViewRowGestureAdmission CaptureListViewRowGesture(ListViewRow row, ListViewItem item)
    {
        ListView view = row.Owner;
        return new(view, item, row, view.Revision, view.AttachmentVersion, view.LifecycleGeneration, view.SelectionMode,
            view.SelectedItems.ToArray(), view.SelectionAnchor);
    }

    private static bool IsCurrentListViewRowGesture(ListViewRowGestureAdmission admission) =>
        !admission.View.IsDisposed && !admission.Row.IsDisposed && admission.View.AttachmentVersion == admission.Attachment &&
        admission.View.LifecycleGeneration == admission.Lifecycle && admission.View.Revision == admission.Revision &&
        admission.View.SelectionMode == admission.Mode && ReferenceEquals(admission.View.SelectionAnchor, admission.Anchor) &&
        admission.View.SelectedItems.SequenceEqual(admission.Selection, ReferenceEqualityComparer.Instance) &&
        admission.View.Owns(admission.Item) && ReferenceEquals(admission.Row.Item, admission.Item);

    private bool TryCaptureListViewCheckGeometry(ListViewRow row, out ListViewCheckGeometry geometry)
    {
        geometry = default;
        if (_disposed || _updating || _modelDirty || _stateChanged || row.IsDisposed || !row.IsAttached || row.HasDetachingSubtree() ||
            !row.Owner.CheckBoxes || !row.Owner.IsCurrentPrivateRow(row) || !HasPlacement(row) || row.Owner.ColumnWidths.Widths.Count == 0)
            return false;
        LogicalBounds borderBounds, contentBounds, clip;
        if (_usesBlockLayout)
        {
            if (_completedBlockLayout is not { } layout || !layout.TryGetDisplayBounds(row, out LayoutBox box) ||
                !layout.TryGetClip(row, out clip)) return false;
            borderBounds = box.BorderBox;
            contentBounds = box.ContentBox;
        }
        else
        {
            ControlPlacement? placement = _placements.Where(value => ReferenceEquals(value.Control, row))
                .Select(value => (ControlPlacement?)value).FirstOrDefault();
            if (placement is null) return false;
            borderBounds = placement.Value.Bounds;
            contentBounds = placement.Value.Bounds;
            clip = placement.Value.Clip;
        }
        LogicalBounds slot = CheckMarkerGeometry.FirstCellContentSlot(contentBounds, row.Owner.ColumnWidths.Widths[0]);
        LogicalBounds marker = CheckMarkerGeometry.Bounds(slot);
        geometry = new(borderBounds, contentBounds, clip, slot, marker);
        return double.IsFinite(marker.X) && double.IsFinite(marker.Y) && double.IsFinite(marker.Width) &&
            double.IsFinite(marker.Height) && marker.Width >= 0 && marker.Height >= 0;
    }

    private bool IsListViewCheckMarkerHit(ListViewCheckGeometry geometry, double x, double y) =>
        geometry.MarkerBounds.Width > 0 && geometry.MarkerBounds.Height > 0 && geometry.MarkerBounds.Contains(x, y) &&
        geometry.FirstCellSlot.Contains(x, y) && geometry.Clip.Contains(x, y) &&
        (!_hasHostViewport || _viewport.Contains(x, y));

    private bool TryCaptureListViewCheckViewports(ListViewRow row, out IReadOnlyList<ListViewCheckViewport> viewports)
    {
        viewports = Array.Empty<ListViewCheckViewport>();
        if (!_usesBlockLayout) return true;
        if (_completedBlockLayout is not { } layout) return false;
        var result = new List<ListViewCheckViewport>();
        for (UiElement? current = row.Parent as UiElement; current is not null; current = current.Parent as UiElement)
        {
            if (!layout.TryGetScrollState(current, out var state) || state.ModeX != OverflowMode.Auto && state.ModeY != OverflowMode.Auto) continue;
            if (!layout.TryGetDisplayBounds(current, out LayoutBox box) || !layout.TryGetClip(current, out LogicalBounds clip)) return false;
            result.Add(new(current, current.AttachmentVersion, box.BorderBox, box.ContentBox, clip, state.ModeX, state.ModeY,
                state.OffsetX, state.OffsetY, state.ExtentX, state.ExtentY, state.Width, state.Height));
        }
        viewports = Array.AsReadOnly(result.ToArray());
        return true;
    }

    private bool IsCurrentListViewCheckViewports(ListViewCheckAdmission admission)
    {
        if (!TryCaptureListViewCheckViewports(admission.Row, out IReadOnlyList<ListViewCheckViewport> current) ||
            current.Count != admission.Viewports.Count) return false;
        for (int i = 0; i < current.Count; i++)
            if (current[i] != admission.Viewports[i]) return false;
        return true;
    }

    private bool IsCurrentListViewCheckAdmission(ListViewCheckAdmission admission, bool requireInputState)
    {
        return IsCurrentListViewCheckModelAdmission(admission, requireInputState) &&
            TryCaptureListViewCheckGeometry(admission.Row, out ListViewCheckGeometry currentGeometry) && currentGeometry == admission.Geometry &&
            IsCurrentListViewCheckViewports(admission);
    }

    private bool IsCurrentListViewCheckModelAdmission(ListViewCheckAdmission admission, bool requireInputState)
    {
        ListView view = admission.View;
        ListViewRow row = admission.Row;
        return !_disposed && !view.IsDisposed && !row.IsDisposed && view.AttachmentVersion == admission.ViewAttachment &&
            view.LifecycleGeneration == admission.ViewLifecycle && view.EligibilityGeneration == admission.ViewEligibility &&
            row.AttachmentVersion == admission.RowAttachment && row.EligibilityGeneration == admission.RowEligibility &&
            ReferenceEquals(row.Owner, view) && ReferenceEquals(row.Item, admission.Item) && view.Owns(admission.Item) &&
            view.Revision == admission.ModelRevision && ReferenceEquals(view.ColumnWidths, admission.Widths) &&
            view.CheckBoxes == admission.CheckBoxes && admission.CheckBoxes && admission.Item.RawIsChecked == admission.IsChecked &&
            IsListViewEnabled(view) && IsEnabled(row) && IsInRoot(view) && _controls.Contains(row, ReferenceEqualityComparer.Instance) &&
            _hasHostViewport == admission.HasHostViewport && (!_hasHostViewport || _viewport == admission.HostViewport) &&
            _usesBlockLayout == admission.UsesBlockLayout && (!_usesBlockLayout || _viewport == admission.LayoutViewport) &&
            HasPlacement(row) && !TryGetHiddenPageOwner(view, out _) &&
            (!requireInputState || _inputOwner == InputOwner.None && _inputRevision == admission.InputRevision &&
                _keyboardFocusRevision == admission.FocusRevision && _interactionGeneration == admission.InteractionGeneration);
    }

    private ListViewCaptureToken? CaptureActiveListView(ListViewRow row, ListViewCheckAdmission? checkAdmission = null,
        ListViewRowGestureAdmission? gesture = null, bool shift = false, bool control = false)
    {
        ClearActiveListViewCapture();
        if (!ListView.TryGetOwnedRow(row, out ListView view, out ListViewItem? item, out bool header) || item is null || header) return null;
        _activeListViewCapture = view; _activeListViewCaptureItem = item; _activeListViewCaptureRow = row;
        _activeListViewCaptureRevision = view.Revision; _activeListViewCaptureAttachment = view.AttachmentVersion;
        _activeListViewCaptureLifecycleGeneration = view.LifecycleGeneration;
        _activeListViewCaptureRowAttachment = row.AttachmentVersion;
        _activeListViewCaptureFocusRevision = _keyboardFocusRevision;
        _activeListViewCaptureInteractionGeneration = _interactionGeneration;
        _activeListViewCaptureInputRevision = _inputRevision;
        _activeListViewCaptureViewEligibilityGeneration = view.EligibilityGeneration;
        _activeListViewCaptureRowEligibilityGeneration = row.EligibilityGeneration;
        _activeListViewCheckAdmission = checkAdmission;
        _activeListViewRowGestureAdmission = gesture;
        _activeListViewGestureShift = shift;
        _activeListViewGestureControl = control;
        _activeListViewCaptureGeneration = ++_nextListViewCaptureGeneration;
        return CurrentListViewCaptureToken();
    }
    private bool TryCaptureListViewResizeGeometry(ListViewRow header, out ListViewResizeGeometry geometry)
    {
        geometry = default;
        if (header.IsDisposed || !header.IsAttached || header.HasDetachingSubtree()) return false;
        ListView view = header.Owner;
        if (view.IsDisposed || view.OwnerThreadId != _ownerThreadId || view.HasDetachingSubtree()) return false;
        if (_updating || _modelDirty || _stateChanged || !ReferenceEquals(header, header.Owner.Header) ||
            !header.Owner.IsCurrentPrivateRow(header) || !HasPlacement(header)) return false;
        if (_usesBlockLayout)
        {
            if (_completedBlockLayout is not { } layout || !layout.TryGetDisplayBounds(header, out LayoutBox box) ||
                !layout.TryGetClip(header, out LogicalBounds clip)) return false;
            geometry = new(box.BorderBox, box.ContentBox, clip);
        }
        else
        {
            ControlPlacement? placement = _placements.Where(value => ReferenceEquals(value.Control, header))
                .Select(value => (ControlPlacement?)value).FirstOrDefault();
            if (placement is null) return false;
            geometry = new(placement.Value.Bounds, placement.Value.Bounds, placement.Value.Clip);
        }
        return true;
    }

    internal bool TryGetTestingListViewResizeSnapshot(ListView view,
        out TestingListViewResizeGeometrySnapshot snapshot, out bool hasCompletedPlacement)
    {
        VerifyOwnerThread();
        snapshot = default;
        hasCompletedPlacement = false;
        if (_disposed || _updating || _modelDirty || _stateChanged || _inputOwner != InputOwner.None ||
            _activeControl is not null || _activeListViewResizeCapture is not null || _activeListViewHeaderClickCapture is not null ||
            view.IsDisposed || view.OwnerThreadId != _ownerThreadId || view.HasDetachingSubtree() ||
            view.AttachmentVersion <= 0 || !IsInRoot(view) || !_elements.Contains(view, ReferenceEqualityComparer.Instance) ||
            !IsListViewEnabled(view) || TryGetHiddenPageOwner(view, out _)) return false;
        if (!TryCaptureListViewResizeGeometry(view.Header, out ListViewResizeGeometry geometry)) return true;
        snapshot = new(geometry.HeaderBounds, geometry.DrawingBounds, geometry.Clip,
            _hasHostViewport ? _viewport : default, _hasHostViewport, view.ColumnWidths, view.Revision,
            view.AttachmentVersion);
        hasCompletedPlacement = true;
        return true;
    }

    private bool IsCurrentTestingListViewResizeSnapshot(ListView view,
        TestingListViewResizeGeometrySnapshot snapshot, out ListViewResizeGeometry geometry)
    {
        geometry = default;
        if (_disposed || _updating || _modelDirty || _stateChanged || _inputOwner != InputOwner.None ||
            _activeControl is not null || _activeListViewResizeCapture is not null || _activeListViewHeaderClickCapture is not null ||
            view.IsDisposed ||
            view.OwnerThreadId != _ownerThreadId || view.HasDetachingSubtree() || !IsInRoot(view) ||
            !_elements.Contains(view, ReferenceEqualityComparer.Instance) || !IsListViewEnabled(view) ||
            view.Revision != snapshot.Revision || view.AttachmentVersion != snapshot.AttachmentVersion ||
            !ReferenceEquals(view.ColumnWidths, snapshot.Widths) || _hasHostViewport != snapshot.HasHostViewport ||
            _hasHostViewport && _viewport != snapshot.HostViewport || TryGetHiddenPageOwner(view, out _) ||
            !TryCaptureListViewResizeGeometry(view.Header, out geometry) ||
            geometry.HeaderBounds != snapshot.HeaderBounds || geometry.DrawingBounds != snapshot.DrawingBounds ||
            geometry.Clip != snapshot.Clip) return false;
        return true;
    }

    internal bool IsTestingListViewResizeHeaderHit(ListView view,
        TestingListViewResizeGeometrySnapshot snapshot, double x, double y)
    {
        VerifyOwnerThread();
        if (!IsCurrentTestingListViewResizeSnapshot(view, snapshot, out _)) return false;
        long revision = _modelRevision;
        return ReferenceEquals(HitTest(x, y), view.Header) &&
            TryGetDisplayPlacement(view.Header, out LogicalBounds hitBounds, out LogicalBounds hitClip,
                completedLayoutOnly: true, requireEnabled: false) && hitBounds == snapshot.HeaderBounds && hitClip == snapshot.Clip &&
            !_disposed && _modelRevision == revision && ReferenceEquals(HitTest(x, y), view.Header);
    }

    internal bool IsTestingListViewResizeDivider(ListView view, int column, double x, double y,
        TestingListViewResizeGeometrySnapshot snapshot)
    {
        VerifyOwnerThread();
        if (!IsCurrentTestingListViewResizeSnapshot(view, snapshot, out ListViewResizeGeometry geometry)) return false;
        return TryGetListViewResizeBoundary(view.Header, x, y, snapshot.Widths, geometry, out int admittedColumn) &&
            admittedColumn == column;
    }

    internal bool TryGetTestingListViewResizeCapture(ListView view, long? expectedOperationIdentity,
        out long operationIdentity, out double pointerX, out double startX,
        out int capturedColumn, out ListViewColumnWidths startWidths, out ListViewColumnWidths currentWidths)
    {
        VerifyOwnerThread();
        operationIdentity = 0;
        pointerX = startX = 0;
        capturedColumn = -1;
        startWidths = currentWidths = null!;
        if (_activeListViewResizeCapture is not { } capture || !ReferenceEquals(capture.View, view) ||
            capture.Operation.Identity <= 0 ||
            expectedOperationIdentity is { } expectedOperation && capture.Operation.Identity != expectedOperation ||
            !capture.Operation.IsActive || !IsCurrentListViewResizeCapture(capture)) return false;
        operationIdentity = capture.Operation.Identity;
        pointerX = _pointerX;
        startX = capture.StartX;
        capturedColumn = capture.Column;
        startWidths = capture.StartWidths;
        currentWidths = view.ColumnWidths;
        return double.IsFinite(pointerX);
    }

    internal bool IsTestingListViewResizeReleased(ListView view, long attachment, long operationIdentity)
    {
        VerifyOwnerThread();
        return !_disposed && _inputOwner == InputOwner.None && _activeListViewResizeCapture is null &&
            !view.IsDisposed && view.AttachmentVersion == attachment &&
            operationIdentity > 0 && !view.HasActiveColumnResizeOperation;
    }
    private bool TryGetListViewResizeBoundary(ListViewRow header, double x, double y, ListViewColumnWidths widths,
        ListViewResizeGeometry geometry, out int column)
    {
        column = -1;
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(widths.Total) ||
            !ReferenceEquals(header, header.Owner.Header) || !header.Owner.IsCurrentPrivateRow(header)) return false;
        LogicalBounds bounds = geometry.HeaderBounds, clip = geometry.Clip;
        double left = Math.Max(bounds.X, clip.X), top = Math.Max(bounds.Y, clip.Y);
        double right = Math.Min(bounds.Right, clip.Right), bottom = Math.Min(bounds.Bottom, clip.Bottom);
        if (_hasHostViewport)
        {
            left = Math.Max(left, _viewport.X); top = Math.Max(top, _viewport.Y);
            right = Math.Min(right, _viewport.Right); bottom = Math.Min(bottom, _viewport.Bottom);
        }
        if (!double.IsFinite(left) || !double.IsFinite(top) || !double.IsFinite(right) || !double.IsFinite(bottom) ||
            right <= left || bottom <= top || x < left || x > right || y < top || y > bottom) return false;
        double edge = geometry.DrawingBounds.X;
        double nearestDistance = double.PositiveInfinity;
        for (int i = 0; i < widths.Widths.Count; i++)
        {
            edge += widths.Widths[i];
            if (!double.IsFinite(edge)) return false;
            if (edge < left || edge > right) continue;
            double distance = Math.Abs(x - edge);
            if (distance <= 4 && distance < nearestDistance) { column = i; nearestDistance = distance; }
        }
        return column >= 0;
    }
    private bool TryGetListViewColumnAt(ListViewRow header, double x, double y, ListViewColumnWidths widths,
        ListViewResizeGeometry geometry, out int column)
    {
        column = -1;
        if (!IsHeaderPointVisible(header, x, y, geometry)) return false;
        double edge = geometry.DrawingBounds.X;
        for (int i = 0; i < widths.Widths.Count; i++)
        {
            double next = edge + widths.Widths[i];
            if (!double.IsFinite(next)) return false;
            if (x >= edge && x < next) { column = i; return true; }
            edge = next;
        }
        return false;
    }
    private bool IsHeaderPointVisible(ListViewRow header, double x, double y, ListViewResizeGeometry geometry)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) || !ReferenceEquals(header, header.Owner.Header) || !header.Owner.IsCurrentPrivateRow(header)) return false;
        LogicalBounds bounds = geometry.HeaderBounds, clip = geometry.Clip;
        double left = Math.Max(bounds.X, clip.X), top = Math.Max(bounds.Y, clip.Y);
        double right = Math.Min(bounds.Right, clip.Right), bottom = Math.Min(bounds.Bottom, clip.Bottom);
        if (_hasHostViewport)
        {
            left = Math.Max(left, _viewport.X); top = Math.Max(top, _viewport.Y);
            right = Math.Min(right, _viewport.Right); bottom = Math.Min(bottom, _viewport.Bottom);
        }
        return double.IsFinite(left) && double.IsFinite(top) && double.IsFinite(right) && double.IsFinite(bottom) &&
            right > left && bottom > top && x >= left && x < right && y >= top && y < bottom;
    }
    private bool IsCurrentListViewHeaderClick(ListViewHeaderClickCapture capture, bool requireCurrentGeometry = true)
    {
        ListViewResizeAdmission admission = capture.Admission;
        return ReferenceEquals(_activeListViewHeaderClickCapture, capture) && _inputOwner == InputOwner.Mouse && _activeControl is null &&
            _inputRevision == capture.InputRevision && _interactionGeneration == capture.InteractionGeneration &&
            _keyboardFocusRevision == capture.FocusRevision && capture.ViewRevision == admission.View.Revision &&
            _hasHostViewport == capture.HasHostViewport && (!_hasHostViewport || _viewport == capture.HostViewport) &&
            !admission.View.IsDisposed && !admission.Header.IsDisposed && admission.View.OwnerThreadId == _ownerThreadId &&
            admission.Header.IsAttached && !admission.View.HasDetachingSubtree() && !admission.Header.HasDetachingSubtree() &&
            admission.View.AttachmentVersion == admission.ViewAttachment && admission.View.Revision == admission.ViewRevision && admission.View.LifecycleGeneration == admission.ViewLifecycle &&
            admission.View.EligibilityGeneration == admission.ViewEligibility && admission.Header.AttachmentVersion == admission.HeaderAttachment &&
            admission.Header.EligibilityGeneration == admission.HeaderEligibility && ReferenceEquals(admission.View.ColumnWidths, admission.Widths) &&
            admission.View.IsCurrentPrivateRow(admission.Header) && IsListViewEnabled(admission.View) && admission.Header.IsEnabled && IsInRoot(admission.View) &&
            _elements.Contains(admission.View, ReferenceEqualityComparer.Instance) && _controls.Contains(admission.Header, ReferenceEqualityComparer.Instance) &&
            IsTypeAheadAncestryCurrent(admission.Ancestry) && _keyboardFocused == admission.KeyboardFocused &&
            ReferenceEquals(_focusedControl, admission.FocusedControl) &&
            (admission.FocusedControl is null || !admission.FocusedControl.IsDisposed && admission.FocusedControl.AttachmentVersion == admission.FocusedAttachment) &&
            _activeDisableRevisionStamp is { IsCurrent: true } && !TryGetHiddenPageOwner(admission.View, out _) &&
            (!requireCurrentGeometry || TryCaptureListViewResizeGeometry(admission.Header, out ListViewResizeGeometry current) && current == admission.Geometry);
    }
    private bool IsCurrentListViewResizeAdmission(ListViewResizeAdmission admission) =>
        !admission.View.IsDisposed && !admission.Header.IsDisposed && admission.View.Revision == admission.ViewRevision &&
        admission.View.OwnerThreadId == _ownerThreadId && admission.Header.IsAttached &&
        !admission.View.HasDetachingSubtree() && !admission.Header.HasDetachingSubtree() &&
        admission.View.AttachmentVersion == admission.ViewAttachment && admission.View.LifecycleGeneration == admission.ViewLifecycle &&
        admission.View.EligibilityGeneration == admission.ViewEligibility && admission.Header.AttachmentVersion == admission.HeaderAttachment &&
        admission.Header.EligibilityGeneration == admission.HeaderEligibility &&
        ReferenceEquals(admission.View.ColumnWidths, admission.Widths) && admission.View.IsCurrentPrivateRow(admission.Header) &&
        _inputRevision == admission.InputRevision && _interactionGeneration == admission.InteractionGeneration &&
        _keyboardFocusRevision == admission.FocusRevision && _keyboardFocused == admission.KeyboardFocused &&
        ReferenceEquals(_focusedControl, admission.FocusedControl) &&
        (admission.FocusedControl is null || !admission.FocusedControl.IsDisposed &&
            admission.FocusedControl.AttachmentVersion == admission.FocusedAttachment) &&
        IsListViewEnabled(admission.View) && IsInRoot(admission.View) && _elements.Contains(admission.View, ReferenceEqualityComparer.Instance) &&
        _controls.Contains(admission.Header, ReferenceEqualityComparer.Instance) && IsTypeAheadAncestryCurrent(admission.Ancestry) &&
        !TryGetHiddenPageOwner(admission.View, out _);
    private static bool IsCompatibleListViewResizeGeometry(ListViewResizeGeometry initial, ListViewResizeGeometry current) =>
        initial.HeaderBounds.X == current.HeaderBounds.X && initial.HeaderBounds.Y == current.HeaderBounds.Y &&
        initial.DrawingBounds.X == current.DrawingBounds.X && initial.DrawingBounds.Y == current.DrawingBounds.Y &&
        initial.Clip == current.Clip;
    private void RetireListViewResizeCapture(ListViewResizeCapture capture)
    {
        if (!ReferenceEquals(_activeListViewResizeCapture, capture)) return;
        bool changed = !ReferenceEquals(capture.View.ColumnWidths, capture.StartWidths);
        bool restored = capture.View.RestoreColumnResize(capture.Operation);
        _activeListViewResizeCapture = null;
        _inputRevision = unchecked(_inputRevision + 1);
        if (_inputOwner == InputOwner.Mouse) SetInputOwner(InputOwner.None);
        if (changed && restored && !capture.View.IsDisposed) capture.View.NotifyColumnWidthChanged();
    }
    private void RetireListViewHeaderClick(ListViewHeaderClickCapture capture)
    {
        if (!ReferenceEquals(_activeListViewHeaderClickCapture, capture)) return;
        _activeListViewHeaderClickCapture = null;
        _inputRevision = unchecked(_inputRevision + 1);
        if (_inputOwner == InputOwner.Mouse) SetInputOwner(InputOwner.None);
    }
    private void ClearRetiredListViewResizeCapture(ListViewResizeCapture capture)
    {
        if (!ReferenceEquals(_activeListViewResizeCapture, capture) || capture.Operation.IsActive) return;
        _activeListViewResizeCapture = null;
        _inputRevision = unchecked(_inputRevision + 1);
        if (_inputOwner == InputOwner.Mouse) SetInputOwner(InputOwner.None);
    }
    private bool TryPublishListViewResizeWidth(ListViewResizeCapture capture, double pointerX,
        out ListViewColumnWidths published)
    {
        published = capture.ExpectedWidths;
        if (!ReferenceEquals(_activeListViewResizeCapture, capture) || !double.IsFinite(pointerX)) return false;
        double delta = pointerX - capture.StartX;
        double proposal = capture.StartColumnWidth + delta;
        if (!double.IsFinite(delta) || !double.IsFinite(proposal) ||
            !capture.View.TryPublishColumnWidth(capture.Column, proposal, capture.ExpectedWidths, out published)) return false;
        return true;
    }
    private bool IsCurrentListViewResizeCapture(ListViewResizeCapture capture, bool allowCandidateLayout = false, bool requireCurrentGeometry = true) =>
        ReferenceEquals(_activeListViewResizeCapture, capture) && _inputOwner == InputOwner.Mouse && _activeControl is null &&
        capture.Operation.Identity != 0 && !capture.View.IsDisposed && !capture.Header.IsDisposed && capture.View.Revision == capture.ViewRevision &&
        capture.View.OwnerThreadId == _ownerThreadId && capture.Header.IsAttached &&
        !capture.View.HasDetachingSubtree() && !capture.Header.HasDetachingSubtree() &&
        capture.View.IsColumnResizeCurrent(capture.Operation, capture.ExpectedWidths) &&
        capture.View.AttachmentVersion == capture.ViewAttachment && capture.View.LifecycleGeneration == capture.ViewLifecycle &&
        capture.View.EligibilityGeneration == capture.ViewEligibility && capture.Header.AttachmentVersion == capture.HeaderAttachment &&
        capture.Header.EligibilityGeneration == capture.HeaderEligibility && capture.View.IsCurrentPrivateRow(capture.Header) &&
        IsListViewEnabled(capture.View) && IsInRoot(capture.View) && _elements.Contains(capture.View, ReferenceEqualityComparer.Instance) &&
        _controls.Contains(capture.Header, ReferenceEqualityComparer.Instance) && HasPlacement(capture.Header) &&
        IsTypeAheadAncestryCurrent(capture.Ancestry) &&
        _keyboardFocused == capture.KeyboardFocused &&
        _keyboardFocusRevision == capture.FocusRevision && ReferenceEquals(_focusedControl, capture.FocusedControl) &&
        (capture.FocusedControl is null || !capture.FocusedControl.IsDisposed && capture.FocusedControl.AttachmentVersion == capture.FocusedAttachment) &&
        _interactionGeneration == capture.InteractionGeneration && _inputRevision == capture.InputRevision &&
        _activeDisableRevisionStamp is { IsCurrent: true } &&
        !TryGetHiddenPageOwner(capture.View, out _) &&
        (!requireCurrentGeometry || allowCandidateLayout && _updating ||
            TryCaptureListViewResizeGeometry(capture.Header, out ListViewResizeGeometry geometry) &&
            IsCompatibleListViewResizeGeometry(capture.Geometry, geometry));
    private ListViewCaptureToken? CurrentListViewCaptureToken() => _activeListViewCapture is { } view &&
        _activeListViewCaptureItem is { } item && _activeListViewCaptureRow is { } row
            ? new(view, item, row, _activeListViewCaptureGeneration, _activeListViewCaptureRevision,
                _activeListViewCaptureAttachment, _activeListViewCaptureRowAttachment, _activeListViewCaptureFocusRevision,
                _activeListViewCaptureInteractionGeneration, _activeListViewCaptureInputRevision, _activeListViewCaptureViewEligibilityGeneration,
                _activeListViewCaptureRowEligibilityGeneration, _activeListViewCaptureLifecycleGeneration, _inputOwner, _activeListViewCheckAdmission,
                _activeListViewRowGestureAdmission, _activeListViewGestureShift, _activeListViewGestureControl)
            : null;
    private bool IsSameActiveListViewCapture(ListViewCaptureToken token) =>
        _activeListViewCaptureGeneration == token.Generation && ReferenceEquals(_activeListViewCapture, token.View) &&
        ReferenceEquals(_activeListViewCaptureItem, token.Item) && ReferenceEquals(_activeListViewCaptureRow, token.Row) &&
        _activeListViewCaptureRevision == token.ViewRevision && _activeListViewCaptureAttachment == token.ViewAttachment &&
        _activeListViewCaptureRowAttachment == token.RowAttachment && _activeListViewCaptureFocusRevision == token.FocusRevision &&
        _activeListViewCaptureInteractionGeneration == token.InteractionGeneration &&
        _activeListViewCaptureInputRevision == token.InputRevision &&
        _activeListViewCaptureViewEligibilityGeneration == token.ViewEligibilityGeneration &&
        _activeListViewCaptureRowEligibilityGeneration == token.RowEligibilityGeneration &&
        _activeListViewCaptureLifecycleGeneration == token.ViewLifecycleGeneration && _inputOwner == token.Owner;
    private bool IsStillOwned(ListViewCaptureToken token) => IsSameActiveListViewCapture(token) &&
        token.Owner is InputOwner.Mouse or InputOwner.Space && !_disposed && !token.View.IsDisposed && !token.Row.IsDisposed &&
        ReferenceEquals(_activeControl, token.Row) && _activeAttachmentVersion == token.Row.AttachmentVersion &&
        token.View.AttachmentVersion == token.ViewAttachment && token.View.Revision == token.ViewRevision &&
        token.View.LifecycleGeneration == token.ViewLifecycleGeneration &&
        token.View.EligibilityGeneration == token.ViewEligibilityGeneration && token.Row.EligibilityGeneration == token.RowEligibilityGeneration &&
        _keyboardFocusRevision == token.FocusRevision && _interactionGeneration == token.InteractionGeneration && _inputRevision == token.InputRevision &&
        token.Row.AttachmentVersion == token.RowAttachment && token.View.Owns(token.Item) && IsInRoot(token.View) &&
        IsListViewEnabled(token.View) && IsEnabled(token.Row) && _controls.Contains(token.Row, ReferenceEqualityComparer.Instance) &&
        HasPlacement(token.Row) && !TryGetHiddenPageOwner(token.View, out _) &&
        (token.CheckAdmission is not { ToggleIntent: true } checkAdmission || IsCurrentListViewCheckModelAdmission(checkAdmission, requireInputState: false)) &&
        (token.GestureAdmission is null || IsCurrentListViewRowGesture(token.GestureAdmission));
    private void CancelListViewCaptureIfOwned(ListViewCaptureToken token)
    { if (IsSameActiveListViewCapture(token)) CancelInput(reconciliation: true); }
    private bool SetActivePathForListView(Control? control, Func<bool> continuationCurrent)
    {
        if (!continuationCurrent()) return false;
        var active = new HashSet<UiElement>(ReferenceEqualityComparer.Instance);
        if (control is not null)
            for (UiElement? current = control; current is not null; current = current.Parent) active.Add(current);
        UiElement[] snapshot = _elements.ToArray();
        foreach (UiElement element in snapshot)
        {
            if (!continuationCurrent()) return false;
            if (!element.IsDisposed && IsInRoot(element)) SetElementState(element, active: active.Contains(element));
            if (!continuationCurrent()) return false;
        }
        return continuationCurrent();
    }
    private void ClearActiveListViewCapture()
    {
        _activeListViewCapture = null; _activeListViewCaptureItem = null; _activeListViewCaptureRow = null;
        _activeListViewCaptureRevision = _activeListViewCaptureAttachment = _activeListViewCaptureRowAttachment = 0;
        _activeListViewCaptureLifecycleGeneration = 0;
        _activeListViewCaptureFocusRevision = _activeListViewCaptureInteractionGeneration = 0;
        _activeListViewCaptureInputRevision = 0;
        _activeListViewCaptureViewEligibilityGeneration = _activeListViewCaptureRowEligibilityGeneration = 0;
        _activeListViewCaptureGeneration = 0;
        _activeListViewCheckAdmission = null;
        _activeListViewRowGestureAdmission = null;
        _activeListViewGestureShift = _activeListViewGestureControl = false;
    }
    private bool IsCurrentActiveListViewCapture()
    {
        return CurrentListViewCaptureToken() is { } token && IsStillOwned(token);
    }
    private bool IsRetiredListViewPathCurrent(ListViewCaptureToken token, long inputRevision, long focusRevision, long interactionGeneration) =>
        !_disposed && _inputOwner == InputOwner.None && _inputRevision == inputRevision && _keyboardFocusRevision == focusRevision &&
        _interactionGeneration == interactionGeneration && _activeControl is null && _activeListViewCaptureGeneration == 0 &&
        !token.View.IsDisposed && token.View.AttachmentVersion == token.ViewAttachment && token.View.LifecycleGeneration == token.ViewLifecycleGeneration &&
        token.View.Revision == token.ViewRevision && token.View.EligibilityGeneration == token.ViewEligibilityGeneration &&
        !token.Row.IsDisposed && token.Row.AttachmentVersion == token.RowAttachment &&
        token.Row.EligibilityGeneration == token.RowEligibilityGeneration;
    private bool IsRetiredListViewPathCleanupCurrent(ListViewCaptureToken token, long inputRevision,
        long focusRevision, long interactionGeneration) => !_disposed && _inputOwner == InputOwner.None &&
        _inputRevision == inputRevision && _keyboardFocusRevision == focusRevision && _interactionGeneration == interactionGeneration &&
        _activeControl is null && _activeListViewCaptureGeneration == 0 && !token.View.IsDisposed && !token.Row.IsDisposed &&
        token.View.AttachmentVersion == token.ViewAttachment && token.View.LifecycleGeneration == token.ViewLifecycleGeneration &&
        token.Row.AttachmentVersion == token.RowAttachment;

    private bool IsCurrentListViewCheckSelectionReceipt(ListViewCaptureToken token, ListViewCheckAdmission admission,
        long expectedViewRevision, long inputRevision, long focusRevision, long interactionGeneration,
        DisableRevisionStamp? disableStamp) => !_disposed && _inputOwner == InputOwner.None &&
        _inputRevision == inputRevision && _keyboardFocusRevision == focusRevision && _interactionGeneration == interactionGeneration &&
        _activeControl is null && _activeListViewCaptureGeneration == 0 && disableStamp?.IsCurrent == true &&
        !token.View.IsDisposed && !token.Row.IsDisposed && token.View.Revision == expectedViewRevision &&
        token.View.AttachmentVersion == admission.ViewAttachment && token.View.LifecycleGeneration == admission.ViewLifecycle &&
        token.View.EligibilityGeneration == admission.ViewEligibility && token.Row.AttachmentVersion == admission.RowAttachment &&
        token.Row.EligibilityGeneration == admission.RowEligibility && token.View.Owns(token.Item) &&
        token.View.SelectedItems.Count == 1 && ReferenceEquals(token.View.SelectedItems[0], token.Item) &&
        ReferenceEquals(token.View.SelectionAnchor, token.Item) &&
        (token.GestureAdmission is null || token.View.SelectionMode == token.GestureAdmission.Mode) &&
        token.View.CheckBoxes == admission.CheckBoxes && token.View.CheckBoxes && token.Item.RawIsChecked == admission.IsChecked &&
        ReferenceEquals(token.View.ColumnWidths, admission.Widths) && IsInRoot(token.View) && IsListViewEnabled(token.View) &&
        IsEnabled(token.Row) && _controls.Contains(token.Row, ReferenceEqualityComparer.Instance) && HasPlacement(token.Row) &&
        _hasHostViewport == admission.HasHostViewport && (!_hasHostViewport || _viewport == admission.HostViewport) &&
        !TryGetHiddenPageOwner(token.View, out _);

    private bool IsCurrentRetiredListViewCheckPath(ListViewCaptureToken token, ListViewCheckAdmission admission,
        long expectedViewRevision, long expectedCheckSelectionRevision, long inputRevision, long focusRevision, long interactionGeneration,
        DisableRevisionStamp? disableStamp = null) => !_disposed && _inputOwner == InputOwner.None &&
        _inputRevision == inputRevision && _keyboardFocusRevision == focusRevision && _interactionGeneration == interactionGeneration &&
        _activeControl is null && _activeListViewCaptureGeneration == 0 && disableStamp?.IsCurrent == true &&
        _listViewCheckSelectionRevision == expectedCheckSelectionRevision &&
        !token.View.IsDisposed && !token.Row.IsDisposed && token.View.Revision == expectedViewRevision &&
        token.View.AttachmentVersion == admission.ViewAttachment && token.View.LifecycleGeneration == admission.ViewLifecycle &&
        token.View.EligibilityGeneration == admission.ViewEligibility && token.Row.AttachmentVersion == admission.RowAttachment &&
        token.Row.EligibilityGeneration == admission.RowEligibility && token.View.Owns(token.Item) &&
        token.View.SelectedItems.Count == 1 && ReferenceEquals(token.View.SelectedItems[0], token.Item) &&
        ReferenceEquals(token.View.SelectionAnchor, token.Item) &&
        (token.GestureAdmission is null || token.View.SelectionMode == token.GestureAdmission.Mode) &&
        token.View.CheckBoxes == admission.CheckBoxes && token.View.CheckBoxes && token.Item.RawIsChecked == admission.IsChecked &&
        ReferenceEquals(token.View.ColumnWidths, admission.Widths) && IsInRoot(token.View) && IsListViewEnabled(token.View) &&
        IsEnabled(token.Row) && _controls.Contains(token.Row, ReferenceEqualityComparer.Instance) && HasPlacement(token.Row) &&
        _hasHostViewport == admission.HasHostViewport && (!_hasHostViewport || _viewport == admission.HostViewport) &&
        _usesBlockLayout == admission.UsesBlockLayout && (!_usesBlockLayout || _viewport == admission.LayoutViewport) &&
        !TryGetHiddenPageOwner(token.View, out _) && !_modelDirty && !_stateChanged &&
        TryCaptureListViewCheckGeometry(token.Row, out ListViewCheckGeometry geometry) && geometry == admission.Geometry &&
        IsCurrentListViewCheckViewports(admission);

    private bool TryRevealListViewCheckTarget(ListViewCaptureToken token, ListViewCheckAdmission admission,
        long inputRevision, long focusRevision, long interactionGeneration, DisableRevisionStamp? disableStamp,
        out ListViewCheckAdmission settledAdmission)
    {
        settledAdmission = admission;
        bool IsCurrent() => !_disposed && _inputOwner == InputOwner.None && _inputRevision == inputRevision &&
            _keyboardFocusRevision == focusRevision && _interactionGeneration == interactionGeneration && _activeControl is null &&
            _activeListViewCaptureGeneration == 0 && disableStamp?.IsCurrent == true && !token.View.IsDisposed && !token.Row.IsDisposed &&
            token.View.Revision == admission.ModelRevision && token.View.AttachmentVersion == admission.ViewAttachment &&
            token.View.LifecycleGeneration == admission.ViewLifecycle && token.View.EligibilityGeneration == admission.ViewEligibility &&
            token.Row.AttachmentVersion == admission.RowAttachment && token.Row.EligibilityGeneration == admission.RowEligibility &&
            token.View.Owns(token.Item) && token.View.CheckBoxes && token.Item.RawIsChecked == admission.IsChecked &&
            ReferenceEquals(token.View.ColumnWidths, admission.Widths) && IsListViewEnabled(token.View) && IsEnabled(token.Row) &&
            IsInRoot(token.View) && _controls.Contains(token.Row, ReferenceEqualityComparer.Instance) && HasPlacement(token.Row) &&
            _hasHostViewport == admission.HasHostViewport && (!_hasHostViewport || _viewport == admission.HostViewport) &&
            _usesBlockLayout == admission.UsesBlockLayout && (!_usesBlockLayout || _viewport == admission.LayoutViewport) &&
            !TryGetHiddenPageOwner(token.View, out _) && !_modelDirty && !_stateChanged &&
            TryCaptureListViewCheckGeometry(token.Row, out ListViewCheckGeometry currentGeometry) && currentGeometry == admission.Geometry &&
            IsCurrentListViewCheckViewports(admission);

        if (!IsCurrent()) return false;
        if (!_usesBlockLayout)
            return TryGetVisibleIntersection(token.Row, out LogicalBounds manualVisible) && manualVisible.Width > 0 && manualVisible.Height > 0;
        if (_completedBlockLayout is not { } initialLayout || !initialLayout.TryGetDisplayBounds(token.Row, out _)) return false;
        static double VerticalDelta(LogicalBounds reveal, LogicalBounds viewport) =>
            reveal.Height > viewport.Height ? reveal.Y - viewport.Y : reveal.Y < viewport.Y ? reveal.Y - viewport.Y : reveal.Bottom > viewport.Bottom ? reveal.Bottom - viewport.Bottom : 0;

        for (int index = 0; index < admission.Viewports.Count; index++)
        {
            if (!IsCurrent() || _completedBlockLayout is not { } layout || !layout.TryGetDisplayBounds(token.Row, out LayoutBox rowBox)) return false;
            LogicalBounds reveal = rowBox.BorderBox;
            for (int inner = 0; inner < index; inner++)
            {
                ListViewCheckViewport innerState = admission.Viewports[inner];
                if (!layout.TryGetDisplayBounds(innerState.Element, out LayoutBox innerBox)) return false;
                double innerDelta = VerticalDelta(reveal, innerBox.ContentBox);
                if (innerState.ModeY == OverflowMode.Auto && innerDelta != 0) return false;
                reveal = IntersectBounds(reveal, innerBox.ContentBox);
            }
            ListViewCheckViewport viewportState = admission.Viewports[index];
            if (!layout.TryGetDisplayBounds(viewportState.Element, out LayoutBox viewportBox)) return false;
            if (viewportState.ModeY != OverflowMode.Auto)
            {
                reveal = IntersectBounds(reveal, viewportBox.ContentBox);
                continue;
            }
            double dy = VerticalDelta(reveal, viewportBox.ContentBox);
            if (!double.IsFinite(dy)) return false;
            if (dy == 0) continue;

            UiElement viewport = viewportState.Element;
            double beforeX = viewport.ScrollOffsetXForLayout, beforeY = viewport.ScrollOffsetForLayout;
            double expectedY = Math.Clamp(beforeY + dy, 0, Math.Max(0, viewportState.ExtentY - viewportState.Height));
            double actualY = expectedY - beforeY;
            if (actualY == 0) continue;
            long revisionBefore = _modelRevision, changeBefore = _blockChangeVersion;
            viewport.ScrollBy(0, dy);
            if (_disposed || _inputOwner != InputOwner.None || _inputRevision != inputRevision ||
                _keyboardFocusRevision != focusRevision || _interactionGeneration != interactionGeneration || disableStamp?.IsCurrent != true ||
                _modelRevision != unchecked(revisionBefore + 1) || _blockChangeVersion != unchecked(changeBefore + 1) ||
                viewport.ScrollOffsetXForLayout != beforeX || viewport.ScrollOffsetForLayout != expectedY ||
                token.View.IsDisposed || token.Row.IsDisposed || token.View.Revision != admission.ModelRevision ||
                !ReferenceEquals(token.View.ColumnWidths, admission.Widths) || !token.View.CheckBoxes || token.Item.RawIsChecked != admission.IsChecked ||
                !token.View.Owns(token.Item) || token.View.AttachmentVersion != admission.ViewAttachment ||
                _hasHostViewport != admission.HasHostViewport || _hasHostViewport && _viewport != admission.HostViewport ||
                token.View.LifecycleGeneration != admission.ViewLifecycle || token.View.EligibilityGeneration != admission.ViewEligibility ||
                token.Row.AttachmentVersion != admission.RowAttachment || token.Row.EligibilityGeneration != admission.RowEligibility) return false;
            for (int refresh = 0; refresh < 3 && (_modelDirty || _stateChanged); refresh++)
            {
                if (_disposed || _inputOwner != InputOwner.None || _inputRevision != inputRevision ||
                    _keyboardFocusRevision != focusRevision || _interactionGeneration != interactionGeneration || disableStamp?.IsCurrent != true) return false;
                try { EnsureCurrent(); }
                catch (ObjectDisposedException) when (_disposed) { return false; }
            }
            if (_updating || _modelDirty || _stateChanged || _modelRevision != unchecked(revisionBefore + 1) ||
                _blockChangeVersion < unchecked(changeBefore + 1) || viewport.ScrollOffsetXForLayout != beforeX ||
                viewport.ScrollOffsetForLayout != expectedY || !IsInRoot(token.View) || !token.View.Owns(token.Item) ||
                _hasHostViewport != admission.HasHostViewport || _hasHostViewport && _viewport != admission.HostViewport ||
                !ReferenceEquals(token.View.ColumnWidths, admission.Widths) || !token.View.CheckBoxes || token.Item.RawIsChecked != admission.IsChecked ||
                !IsListViewEnabled(token.View) || !IsEnabled(token.Row) || !IsCurrentListViewCheckGeometry(token.Row, out _) ||
                !_completedBlockLayout.TryGetDisplayBounds(token.Row, out LayoutBox afterRow) ||
                afterRow.BorderBox != new LogicalBounds(rowBox.BorderBox.X, rowBox.BorderBox.Y - actualY, rowBox.BorderBox.Width, rowBox.BorderBox.Height)) return false;

            if (!TryRefreshListViewCheckAdmission(admission, out ListViewCheckAdmission refreshedAdmission) ||
                !ListViewCheckViewportsMatchAfterReveal(admission, refreshedAdmission, index, actualY) ||
                refreshedAdmission.Geometry != ExpectedListViewCheckGeometry(admission, index, actualY)) return false;
            admission = refreshedAdmission;
            settledAdmission = refreshedAdmission;
        }
        if (!IsCurrent() || !TryRefreshListViewCheckAdmission(admission, out settledAdmission) ||
            !TryGetVisibleIntersection(token.Row, out LogicalBounds visible) || visible.Width <= 0 || visible.Height <= 0) return false;
        return true;
    }

    private static bool ListViewCheckViewportsMatchAfterReveal(ListViewCheckAdmission beforeAdmission,
        ListViewCheckAdmission afterAdmission, int scrolledIndex, double deltaY)
    {
        IReadOnlyList<ListViewCheckViewport> before = beforeAdmission.Viewports;
        IReadOnlyList<ListViewCheckViewport> after = afterAdmission.Viewports;
        if (before.Count != after.Count) return false;
        for (int i = 0; i < before.Count; i++)
        {
            ListViewCheckViewport old = before[i], current = after[i];
            double expectedOffsetY = i == scrolledIndex ? old.OffsetY + deltaY : old.OffsetY;
            LogicalBounds expectedBorder = PredictedDescendantBounds(beforeAdmission, old.BorderBounds, i, scrolledIndex, deltaY);
            LogicalBounds expectedContent = PredictedDescendantBounds(beforeAdmission, old.ContentBounds, i, scrolledIndex, deltaY);
            LogicalBounds expectedClip = ExpectedViewportClip(beforeAdmission, i, scrolledIndex, deltaY);
            if (!ReferenceEquals(old.Element, current.Element) || old.Attachment != current.Attachment ||
                old.ModeX != current.ModeX || old.ModeY != current.ModeY || old.OffsetX != current.OffsetX ||
                current.OffsetY != expectedOffsetY || old.ExtentX != current.ExtentX || old.ExtentY != current.ExtentY ||
                old.Width != current.Width || old.Height != current.Height || current.BorderBounds != expectedBorder ||
                current.ContentBounds != expectedContent || current.Clip != expectedClip) return false;
        }
        return true;
    }

    private static ListViewCheckGeometry ExpectedListViewCheckGeometry(ListViewCheckAdmission admission, int scrolledIndex, double deltaY)
    {
        LogicalBounds rowBorder = TranslateBounds(admission.Geometry.RowBorderBounds, -deltaY);
        LogicalBounds rowContent = TranslateBounds(admission.Geometry.RowContentBounds, -deltaY);
        LogicalBounds clip = admission.LayoutViewport;
        if (admission.HasHostViewport) clip = IntersectBounds(clip, admission.HostViewport);
        for (int i = 0; i < admission.Viewports.Count; i++)
            clip = IntersectBounds(clip, PredictedDescendantBounds(admission, admission.Viewports[i].ContentBounds, i, scrolledIndex, deltaY));
        clip = IntersectBounds(clip, rowBorder);
        return new(rowBorder, rowContent, clip, TranslateBounds(admission.Geometry.FirstCellSlot, -deltaY),
            TranslateBounds(admission.Geometry.MarkerBounds, -deltaY));
    }

    private static LogicalBounds ExpectedViewportClip(ListViewCheckAdmission admission, int viewportIndex,
        int scrolledIndex, double deltaY)
    {
        LogicalBounds clip = admission.LayoutViewport;
        if (admission.HasHostViewport) clip = IntersectBounds(clip, admission.HostViewport);
        for (int i = viewportIndex + 1; i < admission.Viewports.Count; i++)
            clip = IntersectBounds(clip, PredictedDescendantBounds(admission, admission.Viewports[i].ContentBounds, i, scrolledIndex, deltaY));
        return IntersectBounds(clip, PredictedDescendantBounds(admission,
            admission.Viewports[viewportIndex].BorderBounds, viewportIndex, scrolledIndex, deltaY));
    }

    private static LogicalBounds PredictedDescendantBounds(ListViewCheckAdmission admission, LogicalBounds bounds,
        int elementIndex, int scrolledIndex, double deltaY) =>
        TranslateBounds(bounds, elementIndex < scrolledIndex ? -deltaY : 0);

    private static LogicalBounds TranslateBounds(LogicalBounds bounds, double deltaY) =>
        new(bounds.X, bounds.Y + deltaY, bounds.Width, bounds.Height);

    private bool IsCurrentListViewCheckGeometry(ListViewRow row, out ListViewCheckGeometry geometry) =>
        TryCaptureListViewCheckGeometry(row, out geometry);

    private bool TryRefreshListViewCheckAdmission(ListViewCheckAdmission admission, out ListViewCheckAdmission refreshed)
    {
        refreshed = admission;
        if (!TryCaptureListViewCheckGeometry(admission.Row, out ListViewCheckGeometry geometry) ||
            !TryCaptureListViewCheckViewports(admission.Row, out IReadOnlyList<ListViewCheckViewport> viewports)) return false;
        refreshed = admission with { Geometry = geometry, Viewports = viewports };
        return true;
    }

    private bool TryGetVisibleIntersection(ListViewRow row, out LogicalBounds visible)
    {
        visible = default;
        if (_usesBlockLayout)
        {
            if (_completedBlockLayout is not { } layout || !layout.TryGetDisplayBounds(row, out LayoutBox rowBox) ||
                !layout.TryGetClip(row, out LogicalBounds clip)) return false;
            visible = IntersectBounds(rowBox.BorderBox, clip);
        }
        else
        {
            ControlPlacement? placement = _placements.Where(value => ReferenceEquals(value.Control, row))
                .Select(value => (ControlPlacement?)value).FirstOrDefault();
            if (placement is null) return false;
            visible = IntersectBounds(placement.Value.Bounds, placement.Value.Clip);
        }
        if (_hasHostViewport) visible = IntersectBounds(visible, _viewport);
        return true;
    }

    private void CaptureActiveList(Button button, double x, double y, bool pointer, bool shift = false, bool control = false, bool unmodified = false)
    {
        ClearActiveListCapture();
        if (!ListBox.TryGetOwnedButton(button, out ListBox list, out ListItem? item, out bool empty) || empty || item is null) return;
        _activeListCapture = list;
        _activeListCaptureRevision = list.Revision;
        _activeListCaptureAttachment = list.AttachmentVersion;
        _activeListCaptureItem = item;
        _activeListCaptureRow = button;
        _activeListCaptureRowAttachment = button.AttachmentVersion;
        _activeListCapturePressX = x;
        _activeListCapturePressY = y;
        _activeListCaptureSelection = list.SelectedItems.ToArray();
        _activeListCaptureAnchor = list.SelectionAnchor;
        _activeListCaptureCheckBoxes = list.CheckBoxes;
        _activeListCaptureChecked = item.IsChecked;
        _activeListCaptureShift = pointer && shift;
        _activeListCaptureControl = pointer && control;
        _activeListCaptureUnmodified = pointer && unmodified;
        _activeListCaptureDragged = false;
        _activeListToggleIntent = list.CheckBoxes && (pointer
            ? CheckMarkerGeometry.Bounds(GetContentBounds(button)).Contains(x, y)
            : true);
    }

    private void ClearActiveListCapture()
    {
        _activeListCapture = null;
        _activeListCaptureRevision = 0;
        _activeListCaptureAttachment = 0;
        _activeListCaptureItem = null;
        _activeListCaptureRow = null;
        _activeListCaptureRowAttachment = 0;
        _activeListCapturePressX = _activeListCapturePressY = 0;
        _activeListCaptureSelection = [];
        _activeListCaptureAnchor = null;
        _activeListCaptureCheckBoxes = false;
        _activeListCaptureChecked = false;
        _activeListCaptureShift = _activeListCaptureControl = false;
        _activeListCaptureUnmodified = false;
        _activeListCaptureDragged = false;
        _activeListToggleIntent = false;
    }

    private bool IsCurrentActiveListCapture()
    {
        if (_activeListCapture is not { } list) return true;
        Button? button = _activeButton;
        return !_disposed && !list.IsDisposed && button is not null && !button.IsDisposed &&
            ReferenceEquals(button, _activeListCaptureRow) && button.AttachmentVersion == _activeListCaptureRowAttachment &&
            list.AttachmentVersion == _activeListCaptureAttachment && list.Revision == _activeListCaptureRevision &&
            IsInRoot(list) && IsEnabled(list) && list.CheckBoxes == _activeListCaptureCheckBoxes &&
            ReferenceEquals(list.SelectionAnchor, _activeListCaptureAnchor) &&
            ListBox.TryGetOwnedButton(button, out ListBox owner, out ListItem? item, out bool empty) &&
            ReferenceEquals(owner, list) && ReferenceEquals(item, _activeListCaptureItem) && item is not null && !empty &&
            item.IsChecked == _activeListCaptureChecked;
    }

    private void ReleaseOriginalComboArrowPress(ComboBox owner, Button button, long ownerAttachment,
        long buttonAttachment, long interaction)
    {
        if (_disposed || _inputOwner != InputOwner.Mouse || _interactionGeneration != interaction ||
            !ReferenceEquals(_activeControl, button) || !ReferenceEquals(_activeButton, button) ||
            !ReferenceEquals(_activeComboCapture, owner) || !ReferenceEquals(_activeComboPart, button) ||
            owner.AttachmentVersion != ownerAttachment || button.AttachmentVersion != buttonAttachment) return;
        _inputRevision++;
        _activeButton = null; _activeTabHeaderGesture = null;
        _activeDatePickerCapture = null;
        _activeCalendarSnapshot = null;
        ClearActiveComboCapture();
        _activeControl = null;
        SetInputOwner(InputOwner.None);
        long retiredInteraction = _interactionGeneration;
        bool RetiredCaptureCurrent() => !_disposed && _inputOwner == InputOwner.None && _interactionGeneration == retiredInteraction &&
            _activeControl is null && _activeButton is null && _activeComboCapture is null && _activeComboPart is null &&
            !owner.IsDisposed && !button.IsDisposed && owner.AttachmentVersion == ownerAttachment &&
            button.AttachmentVersion == buttonAttachment && ReferenceEquals(button.Parent, owner);
        if (RetiredCaptureCurrent() && IsInRoot(button)) button.Cancel();
        SetActivePathForCombo(null, RetiredCaptureCurrent);
    }

    private void CaptureActiveCombo(Control part)
    {
        ClearActiveComboCapture();
        if (part is not Button button || button.Parent is not ComboBox owner || !ReferenceEquals(button, owner.Arrow) ||
            !owner.PartsAlive || owner.IsDisposed) return;
        _activeComboCapture = owner; _activeComboPart = button;
        _activeComboCaptureAttachment = owner.AttachmentVersion; _activeComboPartAttachment = button.AttachmentVersion;
        _activeComboValueRevision = owner.ValueRevision;
    }

    private void ClearActiveComboCapture()
    {
        _activeComboCapture = null; _activeComboPart = null;
        _activeComboCaptureAttachment = _activeComboPartAttachment = _activeComboValueRevision = 0;
    }

    private bool IsCurrentActiveComboCapture()
    {
        if (_activeComboCapture is not { } owner) return true;
        Control? part = _activeComboPart;
        return _inputOwner == InputOwner.Mouse && part is Button button && ReferenceEquals(_activeControl, part) &&
            !owner.IsDisposed && !button.IsDisposed && owner.PartsAlive && owner.AttachmentVersion == _activeComboCaptureAttachment &&
            button.AttachmentVersion == _activeComboPartAttachment && owner.ValueRevision == _activeComboValueRevision &&
            owner.OwnsPart(button) && ReferenceEquals(button.Parent, owner) && _controls.Contains(button, ReferenceEqualityComparer.Instance) &&
            IsInRoot(owner) && IsEnabled(button) && HasPlacement(button) && ReferenceEquals(_focusedControl, owner.Editor) &&
            IsCurrentKeyboardTarget(owner.Editor);
    }

    private void CaptureActiveNumeric(Control part)
    {
        ClearActiveNumericCapture();
        if (part.IsDisposed || part.Parent is not NumericUpDown owner || !owner.OwnsPart(part) ||
            !owner.PartsAlive || owner.IsDisposed) return;
        _activeNumericCapture = owner;
        _activeNumericPart = part;
        _activeNumericCaptureAttachment = owner.AttachmentVersion;
        _activeNumericPartAttachment = part.AttachmentVersion;
        _activeNumericInputGeneration = owner.InputGeneration;
    }

    internal void BindNumericRepeat(Action<NumericRepeatPress, bool>? changed) => _numericRepeatChanged = changed;

    internal void RetireActiveNumericRepeat() => RetireNumericRepeatPress(_numericRepeatPress);

    internal void RetireNumericRepeatPress(NumericRepeatPress? press)
    {
        if (press is null) return;
        if (ReferenceEquals(_numericRepeatPress, press))
        {
            _numericRepeatPress = null;
            _retiredNumericRepeatPress = press;
        }
        press.Owner.RetireNumericRepeatPress(press);
        _numericRepeatChanged?.Invoke(press, false);
    }

    internal bool RunNumericRepeatTick(NumericRepeatPress press)
    {
        if (ReferenceEquals(_numericRepeatPress, press) && !press.AttemptStarted) press.StartAttempt();
        if (!IsNumericRepeatRawIdentity(press))
        {
            RetireNumericRepeatPress(press);
            return false;
        }
        EnsureCurrent();
        if (!IsNumericRepeatRawIdentity(press) || !IsCurrentNumericRepeatPress(press))
        {
            RetireNumericRepeatPress(press);
            return false;
        }
        long expected = press.InputGeneration;
        bool advanced = press.Owner.TryRepeatSpin(press, expected);
        if (!advanced)
        {
            RetireNumericRepeatPress(press);
            return false;
        }
        if (!IsCurrentNumericRepeatPress(press))
        {
            RetireNumericRepeatPress(press);
            return false;
        }
        _numericRepeatChanged?.Invoke(press, true);
        return true;
    }

    internal bool PrepareNumericRepeatDraft(NumericRepeatPress press, long expectedGeneration)
    {
        if (!IsCurrentNumericRepeatPress(press) || expectedGeneration != unchecked(press.InputGeneration + 1)) return false;
        press.InputGeneration = expectedGeneration;
        _activeNumericInputGeneration = expectedGeneration;
        return true;
    }

    internal bool IsCurrentNumericRepeatPress(NumericRepeatPress press) =>
        IsNumericRepeatRawIdentity(press) &&
        !press.Owner.IsDisposed && !press.Spinner.IsDisposed && press.Owner.IsEnabled && press.Owner.PartsAlive &&
        press.Owner.OwnsPart(press.Spinner) && ReferenceEquals(press.Spinner.Parent, press.Owner) && IsInRoot(press.Owner) &&
        _controls.Contains(press.Spinner, ReferenceEqualityComparer.Instance) && IsEnabled(press.Spinner) && HasPlacement(press.Spinner) &&
        _pointerInside && IsPlacementHit(press.Spinner, _pointerX, _pointerY) &&
        ReferenceEquals(_focusedControl, press.Owner.Editor) && IsCurrentKeyboardTarget(press.Owner.Editor);

    private bool IsNumericRepeatRawIdentity(NumericRepeatPress press) =>
        !_disposed && ReferenceEquals(_numericRepeatPress, press) && !press.Retired && _inputOwner == InputOwner.Mouse &&
        ReferenceEquals(_activeControl, press.Spinner) && ReferenceEquals(_activeButton, press.Spinner) &&
        ReferenceEquals(_activeNumericCapture, press.Owner) && ReferenceEquals(_activeNumericPart, press.Spinner) &&
        press.OwnerAttachment == press.Owner.AttachmentVersion && press.SpinnerAttachment == press.Spinner.AttachmentVersion &&
        press.Owner.InputGeneration == press.InputGeneration && _activeNumericInputGeneration == press.InputGeneration &&
        _inputRevision == press.InputRevision && _interactionGeneration == press.InteractionGeneration &&
        _keyboardFocusRevision == press.FocusRevision && _keyboardFocused == press.KeyboardFocused && press.KeyboardFocused;

    private bool IsOriginalNumericCapture(NumericRepeatPress press) =>
        ReferenceEquals(press.Coordinator, this) && !_disposed && _inputOwner == InputOwner.Mouse &&
        ReferenceEquals(_activeControl, press.Spinner) && ReferenceEquals(_activeButton, press.Spinner) &&
        ReferenceEquals(_activeNumericCapture, press.Owner) && ReferenceEquals(_activeNumericPart, press.Spinner) &&
        press.OwnerAttachment == press.Owner.AttachmentVersion && press.SpinnerAttachment == press.Spinner.AttachmentVersion &&
        _interactionGeneration == press.InteractionGeneration;

    private bool IsOriginalNumericCaptureExceptInputRevision(NumericRepeatPress press) =>
        !_disposed && _inputOwner == InputOwner.Mouse && ReferenceEquals(_activeControl, press.Spinner) &&
        ReferenceEquals(_activeButton, press.Spinner) && ReferenceEquals(_activeNumericCapture, press.Owner) &&
        ReferenceEquals(_activeNumericPart, press.Spinner) && press.OwnerAttachment == press.Owner.AttachmentVersion &&
        press.SpinnerAttachment == press.Spinner.AttachmentVersion && press.Owner.InputGeneration == press.InputGeneration &&
        _activeNumericInputGeneration == press.InputGeneration &&
        _interactionGeneration == press.InteractionGeneration && _keyboardFocusRevision == press.FocusRevision &&
        _keyboardFocused == press.KeyboardFocused && press.KeyboardFocused;

    private void AdvanceOriginalNumericCaptureInputRevision(NumericRepeatPress press, long previousRevision)
    {
        if (press.InputRevision == previousRevision && _inputRevision == unchecked(previousRevision + 1) &&
            ReferenceEquals(press.Coordinator, this) && IsOriginalNumericCaptureExceptInputRevision(press))
            press.InputRevision = _inputRevision;
    }

    private void ClearActiveNumericCapture()
    {
        _activeNumericCapture = null;
        _activeNumericPart = null;
        _activeNumericCaptureAttachment = 0;
        _activeNumericPartAttachment = 0;
        _activeNumericInputGeneration = 0;
    }

    private bool IsCurrentActiveNumericCapture()
    {
        if (_activeNumericCapture is not { } owner) return true;
        Control? part = _activeNumericPart;
        return _inputOwner == InputOwner.Mouse && part is not null && ReferenceEquals(_activeControl, part) &&
            !owner.IsDisposed && !part.IsDisposed && owner.PartsAlive &&
            owner.AttachmentVersion == _activeNumericCaptureAttachment && part.AttachmentVersion == _activeNumericPartAttachment &&
            owner.InputGeneration == _activeNumericInputGeneration && ReferenceEquals(part.Parent, owner) && owner.OwnsPart(part) &&
            _controls.Contains(part, ReferenceEqualityComparer.Instance) && IsInRoot(owner) && IsEnabled(part) && HasPlacement(part);
    }

    private bool IsCurrentDomainUpDownSpinnerPress(DomainUpDownSpinnerPress press) =>
        !press.Retired && ReferenceEquals(_activeDomainUpDownSpinnerPress, press) && _inputOwner == InputOwner.Mouse &&
        ReferenceEquals(_activeControl, press.Spinner) && ReferenceEquals(_activeButton, press.Spinner) &&
        _interactionGeneration == press.InteractionGeneration && IsDomainUpDownSpinnerPressModelCurrent(press, press.Spinner);

    private void RetireDomainUpDownSpinnerPress(DomainUpDownSpinnerPress press)
    {
        if (ReferenceEquals(_activeDomainUpDownSpinnerPress, press)) press.Retired = true;
    }

    private bool IsDomainUpDownSpinnerPressModelCurrent(DomainUpDownSpinnerPress press, Button button) =>
        ReferenceEquals(press.Spinner, button) && !press.Owner.IsDisposed && !button.IsDisposed && press.Owner.PartsAlive &&
        press.Owner.AttachmentVersion == press.OwnerAttachment && button.AttachmentVersion == press.SpinnerAttachment &&
        press.Owner.Revision == press.Revision && press.Owner.IsSpinner(button) && ReferenceEquals(button.Parent, press.Owner) &&
        IsInRoot(press.Owner) && _controls.Contains(button, ReferenceEqualityComparer.Instance) && IsEnabled(button) && HasPlacement(button) &&
        _keyboardFocusRevision == press.FocusRevision && ReferenceEquals(_focusedControl, press.Owner.Editor) &&
        IsCurrentKeyboardTarget(press.Owner.Editor);

    private bool IsCurrentNumericSpinnerRelease(NumericUpDown owner, Button button, long ownerAttachment,
        long buttonAttachment, long inputGeneration, long expectedInteractionGeneration, long expectedFocusRevision,
        long releaseInteractionGeneration, long releaseFocusRevision, double x, double y) =>
        !_disposed && _interactionGeneration == expectedInteractionGeneration && _keyboardFocusRevision == expectedFocusRevision &&
        releaseInteractionGeneration == expectedInteractionGeneration && releaseFocusRevision == expectedFocusRevision &&
        !owner.IsDisposed && !button.IsDisposed && owner.PartsAlive && owner.AttachmentVersion == ownerAttachment &&
        button.AttachmentVersion == buttonAttachment && owner.InputGeneration == inputGeneration &&
        owner.OwnsPart(button) && ReferenceEquals(button.Parent, owner) && IsInRoot(owner) &&
        _controls.Contains(button, ReferenceEqualityComparer.Instance) && IsEnabled(button) && HasPlacement(button) &&
        ReferenceEquals(_focusedControl, owner.Editor) && IsCurrentKeyboardTarget(owner.Editor) &&
        IsPlacementHit(button, x, y) && ReferenceEquals(HitTest(x, y), button);

    private void RequestTreeFocus(TreeView tree, TreeNode? node)
    {
        if (_disposed || tree.IsDisposed) return;
        tree.SetFocusIntentGuard(_keyboardFocusRevision, ReferenceEquals(_focusedTree, tree));
        if (!_disposed && !_updating && _hasViewport && !tree.IsDisposed) ApplyTreeFocusIntent(tree);
    }

    private void ProcessPendingTreeFocus()
    {
        if (_disposed || _updating || !_hasViewport) return;
        foreach (TreeView tree in _elements.OfType<TreeView>())
        {
            if (_disposed) return;
            ApplyTreeFocusIntent(tree);
        }
    }

    private void ApplyTreeFocusIntent(TreeView tree)
    {
        if (!tree.TryGetFocusIntent(out TreeNode? node, out long generation, out long attachment,
            out long keyboardRevision, out bool requiresTreeFocus)) return;
        if (tree.IsDisposed || tree.AttachmentVersion != attachment || !tree.IsFocusIntentTargetValid(node))
        { tree.ClearFocusIntent(generation, attachment); return; }
        if (!requiresTreeFocus || _keyboardFocusRevision != keyboardRevision || !ReferenceEquals(_focusedTree, tree))
        { tree.ClearFocusIntent(generation, attachment); return; }
        if (!IsInRoot(tree) || !IsEnabled(tree) || TryGetHiddenPageOwner(tree, out _))
        { tree.ClearFocusIntent(generation, attachment); return; }
        if (_modelDirty) return;
        Button? target = node is null ? tree.EmptyCaption : tree.Caption(node);
        if (target is null || target.IsDisposed || !IsInRoot(target) || !_controls.Contains(target, ReferenceEqualityComparer.Instance) ||
            !IsEnabled(target) || !HasPlacement(target) || TryGetHiddenPageOwner(target, out _)) return;
        long targetAttachment = target.AttachmentVersion;
        if (!tree.HasCurrentFocusIntent(out _, out long currentGeneration, out long currentAttachment, out long currentKeyboardRevision) ||
            currentGeneration != generation || currentAttachment != attachment || currentKeyboardRevision != keyboardRevision ||
            tree.AttachmentVersion != attachment || target.IsDisposed || target.AttachmentVersion != targetAttachment) return;
        SetFocusedControl(target);
        if (!_disposed && !tree.IsDisposed && tree.AttachmentVersion == attachment &&
            !target.IsDisposed && target.AttachmentVersion == targetAttachment)
            tree.ClearFocusIntent(generation, attachment);
    }

    private bool IsTreeInputCurrent(TreeView tree, Button focused) => !_disposed && _keyboardFocused && !tree.IsDisposed && !focused.IsDisposed &&
        IsInRoot(tree) && tree.IsEnabled && IsEnabled(focused) && _controls.Contains(focused, ReferenceEqualityComparer.Instance) &&
        HasPlacement(focused) && !TryGetHiddenPageOwner(tree, out _);

    private bool IsTreeLogicallyFocused(TreeView tree) => ReferenceEquals(_focusedTree, tree);

    private void CaptureActiveTree(Button button, double x, double y, bool pointer)
    {
        ClearActiveTreeCapture();
        if (!TreeView.TryGetOwnedButton(button, out TreeView tree, out TreeNode? node, out bool disclosure)) return;
        _activeTreeCapture = tree;
        _activeTreeCaptureRevision = tree.Revision;
        _activeTreeCaptureAttachment = tree.AttachmentVersion;
        if (disclosure || node is null) return;
        _activeTreeCaptureNode = node;
        _activeTreeCaptureRow = button;
        _activeTreeCaptureRowAttachment = button.AttachmentVersion;
        _activeTreeCaptureSelection = tree.SelectedNode;
        _activeTreeCaptureCheckBoxes = tree.CheckBoxes;
        _activeTreeCaptureChecked = node.IsChecked;
        _activeTreeToggleIntent = tree.CheckBoxes && (pointer
            ? CheckMarkerGeometry.Bounds(GetContentBounds(button)).Contains(x, y)
            : true);
    }

    private void ClearActiveTreeCapture()
    {
        _activeTreeCapture = null;
        _activeTreeCaptureRevision = 0;
        _activeTreeCaptureAttachment = 0;
        _activeTreeCaptureNode = null;
        _activeTreeCaptureRow = null;
        _activeTreeCaptureRowAttachment = 0;
        _activeTreeCaptureSelection = null;
        _activeTreeCaptureCheckBoxes = false;
        _activeTreeCaptureChecked = false;
        _activeTreeToggleIntent = false;
    }

    private bool IsCurrentActiveTreeCapture()
    {
        if (_activeTreeCapture is not { } tree) return true;
        Button? button = _activeButton;
        return !_disposed && !tree.IsDisposed && button is not null && !button.IsDisposed &&
            tree.AttachmentVersion == _activeTreeCaptureAttachment && tree.Revision == _activeTreeCaptureRevision &&
            IsInRoot(tree) && IsEnabled(tree) && TreeView.TryGetOwnedButton(button, out TreeView owner, out _, out _) &&
            ReferenceEquals(owner, tree) &&
            (_activeTreeCaptureRow is not { } row || ReferenceEquals(button, row) &&
                button.AttachmentVersion == _activeTreeCaptureRowAttachment &&
                tree.CheckBoxes == _activeTreeCaptureCheckBoxes && _activeTreeCaptureNode is { } node &&
                tree.Owns(node) && node.IsChecked == _activeTreeCaptureChecked &&
                TreeView.TryGetOwnedButton(button, out TreeView mappedTree, out TreeNode? mappedNode, out bool disclosure) &&
                ReferenceEquals(mappedTree, tree) && ReferenceEquals(mappedNode, node) && !disclosure);
    }

    private TreeNode? GetTreeFocusedNode(TreeView tree) => ReferenceEquals(_focusedTree, tree) ? _focusedTreeNode : null;

    private Button? GetTreeFocusedControl(TreeView tree) => ReferenceEquals(_focusedTree, tree) &&
        _focusedControl is Button button && !button.IsDisposed ? button : null;

    internal void PointerWheel(double x, double y, double horizontal, double vertical, bool shift = false)
    {
        InvalidateTextWordClickCandidate();
        using var trace = UiBenchmarkTrace.Begin(_traceIdentity, "input.wheel");
        VerifyOwnerThread(); ThrowIfDisposed(); EnsureCurrent();
        if (_tabReorderPress is not null) CancelInput();
        if (_activeScrollBar is not null) return;
        Control? target = HitTest(x, y);
        if (target is ScrollBar scrollBar)
        {
            ScrollViewportWheel(scrollBar, -(scrollBar.Orientation == ScrollBarOrientation.Vertical ? vertical : horizontal) * ScrollBar.WheelStep);
            return;
        }
        if (target is TextEditor editor)
        {
            if (!IsEnabled(editor)) return;
            LogicalBounds bounds = GetContentBounds(editor);
            if (editor.GetSharedScrollBarCornerBounds(bounds).Contains(x, y)) return;
            RefreshEditorGeometry(editor, bounds);
            double editorHorizontal = horizontal, editorVertical = vertical;
            if (shift && horizontal == 0) { editorHorizontal = vertical; editorVertical = 0; }
            editor.Wheel(editorHorizontal, editorVertical, bounds); _changed(); return;
        }
        double dx = -horizontal * ScrollBar.WheelStep, dy = -vertical * ScrollBar.WheelStep;
        if (shift && horizontal == 0) { dx = dy; dy = 0; }
        ScrollViewportWheel(x, y, dx, dy);
    }

    internal void PointerWheelDistance(double x, double y, double horizontalDistance, double verticalDistance, bool shift = false)
    {
        InvalidateTextWordClickCandidate();
        using var trace = UiBenchmarkTrace.Begin(_traceIdentity, "input.wheel");
        VerifyOwnerThread(); ThrowIfDisposed(); EnsureCurrent();
        if (_tabReorderPress is not null) CancelInput();
        if (_activeScrollBar is not null) return;
        Control? target = HitTest(x, y);
        if (target is ScrollBar scrollBar)
        {
            ScrollViewportWheel(scrollBar, scrollBar.Orientation == ScrollBarOrientation.Vertical ? verticalDistance : horizontalDistance);
            return;
        }
        double dx = horizontalDistance, dy = verticalDistance;
        if (shift && horizontalDistance == 0) { dx = verticalDistance; dy = 0; }
        if (target is TextEditor editor)
        {
            if (!IsEnabled(editor)) return;
            if (!double.IsFinite(dx) || !double.IsFinite(dy) || dx == 0 && dy == 0) return;
            LogicalBounds bounds = GetContentBounds(editor);
            if (editor.GetSharedScrollBarCornerBounds(bounds).Contains(x, y)) return;
            RefreshEditorGeometry(editor, bounds);
            editor.WheelDistance(dx, dy, bounds);
            _changed();
            return;
        }
        ScrollViewportWheel(x, y, dx, dy);
    }

    private void ScrollViewportWheel(double x, double y, double dx, double dy)
    {
        if (!double.IsFinite(dx) || !double.IsFinite(dy) || dx == 0 && dy == 0 || !_usesBlockLayout || _completedBlockLayout is not { } layout) return;
        HashSet<UiElement>? visibleAtPointer = null;
        IReadOnlyList<UiElement> drawOrder = layout.DrawOrder;
        UiElement? deepest = null;
        for (int index = drawOrder.Count - 1; index >= 0; index--)
        {
            UiElement element = drawOrder[index];
            if (!layout.TryGetScrollState(element, out var state) || state.ModeX != OverflowMode.Auto && state.ModeY != OverflowMode.Auto ||
                !layout.TryGetDisplayBounds(element, out var box) || !layout.TryGetClip(element, out var clip) ||
                !clip.Contains(x, y) || !box.ContentBox.Contains(x, y)) continue;
            if (!IsVisible(element))
            {
                visibleAtPointer ??= CollectVisibleWheelAncestors(layout, x, y);
                if (!visibleAtPointer.Contains(element)) continue;
            }
            if (!IsScrollInputEnabled(element)) continue;
            deepest = element;
            break;
        }
        if (deepest is null) return;
        for (UiElement? current = deepest; current is not null; current = current.Parent as UiElement)
        {
            if (!layout.TryGetScrollState(current, out var state) || state.ModeX != OverflowMode.Auto && state.ModeY != OverflowMode.Auto ||
                !IsScrollInputEnabled(current) || !current.CanScroll(dx, dy)) continue;
            current.ScrollBy(dx, dy);
            return;
        }
    }

    private HashSet<UiElement> CollectVisibleWheelAncestors(BlockLayoutResult layout, double x, double y)
    {
        var visibleAtPointer = new HashSet<UiElement>(ReferenceEqualityComparer.Instance);
        foreach (UiElement element in _elements)
        {
            if (!IsVisible(element) || !layout.TryGetDisplayBounds(element, out LayoutBox visibleBox) ||
                !layout.TryGetClip(element, out LogicalBounds visibleClip) || !visibleClip.Contains(x, y) ||
                !visibleBox.BorderBox.Contains(x, y)) continue;
            for (UiElement? current = element; current is not null; current = current.Parent as UiElement)
                visibleAtPointer.Add(current);
        }
        return visibleAtPointer;
    }

    private void ScrollViewportWheel(ScrollBar bar, double distance)
    {
        if (bar.IsDisposed || !double.IsFinite(distance) || distance == 0) return;
        ScrollViewport viewport = bar.Viewport;
        if (!IsScrollInputEnabled(viewport) || !TryGetInteractiveScrollBarGeometry(bar, out _, out _)) return;
        bar.MoveScrollOffset(distance);
        _changed();
    }

    internal void CancelInput(bool reconciliation = false, Button? retiredMenuHeader = null,
        long retiredMenuRegistrationId = 0, bool cancelDrag = true)
    {
        VerifyOwnerThread(); ThrowIfDisposed();
        ClearGridClickCandidate();
        InvalidateTextWordClickCandidate();
        if (_activeGridPointerPress is { } gridPress)
        {
            long pressSequence = gridPress.PressSequence;
            CancelGridPointerCapture(gridPress);
            if (_disposed || _gridPrimaryPressGeneration != pressSequence || _activeGridPointerPress is not null)
                return;
        }
        TabPageRemovalFocusReceipt? receipt = reconciliation ? _tabPageRemovalFocusReceipt : null;
        if (receipt is null || receipt.TransitionInProgress || !IsTabPageRemovalFocusBaseline(receipt))
        {
            if (receipt is not null && _tabPageRemovalFocusReceipt?.Identity == receipt.Identity)
                _tabPageRemovalFocusReceipt = null;
            CancelInputCore(reconciliation, retiredMenuHeader, retiredMenuRegistrationId, cancelDrag);
            return;
        }
        long expectedInput = unchecked(receipt.InputRevision + 1);
        long expectedInteraction = unchecked(receipt.InteractionGeneration + (receipt.InputOwner == (int)InputOwner.None ? 0 : 1));
        _tabPageRemovalFocusReceipt = receipt with { TransitionInProgress = true };
        try { CancelInputCore(reconciliation, retiredMenuHeader, retiredMenuRegistrationId, cancelDrag); }
        finally
        {
            bool sameReceipt = _tabPageRemovalFocusReceipt?.Identity == receipt.Identity;
            bool phaseAuthority = sameReceipt && (receipt.Owner.IsPageMutationInProgress
                ? IsTabPageRemovalFocusBaseline(receipt, checkInput: false)
                : IsCurrentTabPageRemovalReceipt(receipt with { TransitionInProgress = false }, checkInput: false));
            if (phaseAuthority && _inputRevision == expectedInput && _inputOwner == InputOwner.None &&
                _interactionGeneration == expectedInteraction)
                _tabPageRemovalFocusReceipt = receipt with
                { TransitionInProgress = false, InputRevision = expectedInput, InputOwner = (int)InputOwner.None,
                    InteractionGeneration = expectedInteraction };
            else if (sameReceipt) _tabPageRemovalFocusReceipt = null;
        }
    }

    internal void CancelHostedPointerInput() => CancelHostedPointerGesture();
    internal bool HasHostedPointerGesture => _hostedPointerTarget is not null;

    private void CancelInputCore(bool reconciliation, Button? retiredMenuHeader,
        long retiredMenuRegistrationId = 0, bool cancelDrag = true)
    {
        VerifyOwnerThread(); ThrowIfDisposed();
        _activeEditorSelectionGestureGeneration = 0;
        if (_hostedPointerTarget is not null)
        {
            CancelHostedPointerGesture();
            return;
        }
        RetireNumericRepeatPress(_numericRepeatPress);
        TabHeaderStripCapture? stripCaptureAtEntry = _activeTabHeaderStripCapture;
        if (_activeListViewHeaderClickCapture is not null)
        {
            _activeListViewHeaderClickCapture = null;
            _inputRevision = unchecked(_inputRevision + 1);
            if (_inputOwner == InputOwner.Mouse) SetInputOwner(InputOwner.None);
            if (cancelDrag) _dragDrop?.Cancel(DragCompletionReason.CaptureLost);
            return;
        }
        if (_activeListViewResizeCapture is { } resize)
        {
            bool changed = !ReferenceEquals(resize.View.ColumnWidths, resize.StartWidths);
            bool restored = resize.View.RestoreColumnResize(resize.Operation);
            _activeListViewResizeCapture = null;
            _inputRevision = unchecked(_inputRevision + 1);
            if (_inputOwner == InputOwner.Mouse) SetInputOwner(InputOwner.None);
            if (cancelDrag) _dragDrop?.Cancel(DragCompletionReason.CaptureLost);
            if (_activeListViewResizeCapture is not null) return;
            if (changed && restored && !resize.View.IsDisposed) resize.View.NotifyColumnWidthChanged();
            return;
        }
        if (cancelDrag) _dragDrop?.Cancel(DragCompletionReason.CaptureLost);
        if (!ReferenceEquals(_activeTabHeaderStripCapture, stripCaptureAtEntry)) return;
        if (_activeToolBarStamp is { } toolbarStamp && ReferenceEquals(_activeButton, toolbarStamp.Button) &&
            !IsMenuBarHeaderControl(toolbarStamp.Button))
        {
            CancelToolBarCapture(toolbarStamp, reconciliation);
            return;
        }
        bool cancelRegisteredMenuHeader = _activeButton is { } registeredHeader &&
            (IsMenuBarHeaderControl(registeredHeader) || ReferenceEquals(registeredHeader, retiredMenuHeader) &&
                _activeMenuBarRegistrationId == retiredMenuRegistrationId);
        InputOwner ownerBeforeCancel = _inputOwner;
        long inputBeforeCancel = _inputRevision, focusBeforeCancel = _keyboardFocusRevision, interactionBeforeCancel = _interactionGeneration;
        ListView? retiredFocusView = _activeListViewCapture;
        ListViewItem? retiredFocusItem = _activeListViewCaptureItem;
        ListViewRow? retiredFocusRow = _activeListViewCaptureRow;
        long retiredFocusGeneration = retiredFocusView?.FocusIntentGeneration ?? 0;
        bool retiredFocusEligible = ownerBeforeCancel is InputOwner.Mouse or InputOwner.Space && retiredFocusView is not null &&
            retiredFocusItem is not null && retiredFocusRow is not null && ReferenceEquals(_activeControl, retiredFocusRow) &&
             ReferenceEquals(retiredFocusRow.Item, retiredFocusItem) && !retiredFocusView.IsDisposed &&
            _activeListViewCaptureGeneration != 0 && _activeListViewCaptureInputRevision == inputBeforeCancel &&
            _activeAttachmentVersion == _activeListViewCaptureRowAttachment && _activeListViewCaptureFocusRevision == focusBeforeCancel &&
            _activeListViewCaptureInteractionGeneration == interactionBeforeCancel && _activeListViewCaptureAttachment == retiredFocusView.AttachmentVersion &&
            _activeListViewCaptureLifecycleGeneration == retiredFocusView.LifecycleGeneration &&
            _activeListViewCaptureViewEligibilityGeneration == retiredFocusView.EligibilityGeneration &&
            _activeListViewCaptureRowEligibilityGeneration == retiredFocusRow.EligibilityGeneration &&
            retiredFocusView.IsEnabled && IsListViewEnabled(retiredFocusView) && _keyboardFocused && ReferenceEquals(_focusedListView, retiredFocusView) &&
            retiredFocusView.Revision != _activeListViewCaptureRevision && !ReferenceEquals(retiredFocusView.Row(retiredFocusItem), retiredFocusRow) &&
            retiredFocusView.TryGetPendingFocusIntent(out _, out long pendingFocusGeneration,
                out long pendingFocusAttachment, out ListViewFocusGuard pendingFocusGuard, out bool pendingFocusStructural) &&
            pendingFocusStructural && pendingFocusGeneration == retiredFocusGeneration && pendingFocusAttachment == retiredFocusView.AttachmentVersion &&
            pendingFocusGuard.AttachmentVersion == retiredFocusView.AttachmentVersion && pendingFocusGuard.LifecycleGeneration == retiredFocusView.LifecycleGeneration &&
            pendingFocusGuard.ViewEligibilityGeneration == retiredFocusView.EligibilityGeneration &&
            pendingFocusGuard.KeyboardRevision == focusBeforeCancel && pendingFocusGuard.InputRevision == inputBeforeCancel &&
            pendingFocusGuard.InteractionGeneration == interactionBeforeCancel && ReferenceEquals(pendingFocusGuard.OriginRow, retiredFocusRow) &&
            pendingFocusGuard.OriginRowAttachmentVersion == _activeListViewCaptureRowAttachment &&
             pendingFocusGuard.OriginRowEligibilityGeneration == retiredFocusRow.EligibilityGeneration &&
            pendingFocusGuard.RequiresViewFocus;
        _inputRevision++;
        var button = _activeButton;
        TabReorderPress? retiredTabReorderPress = _tabReorderPress;
        _tabReorderPress = null;
        SetTabTransferTarget(null);
        if (retiredTabReorderPress is { } retiredReorder && !retiredReorder.Header.IsDisposed)
            retiredReorder.Header.Release(activate: false);
        TabHeaderStripCapture? retiredTabHeaderStripCapture = stripCaptureAtEntry;
        ListViewRow? listViewRow = _activeControl as ListViewRow;
        ListViewScrollCaptureToken? listViewScrollToken = CurrentListViewScrollCaptureToken();
        EditorScrollCapture? retiredEditorScrollCapture = _editorScrollCapture;
        Control? link = _activeActivatableControl;
        var checkBox = _activeCheckBox;
        var toggleButton = _activeToggleButton;
        var radioButton = _activeRadioButton;
        var dropDown = _activeDropDownList;
        var label = _activeLabel;
        bool splitterWasActive = _activeSplitter is not null;
        ClearSplitCapture();
        _activeSlider = null;
        _activeSliderInputRevision = _activeSliderInputReceipt = _activeSliderFocusRevision = _activeSliderInteractionGeneration = 0;
        _activeScrollBar = null;
        _editorScrollCapture = null;
        ClearActiveListViewScrollCapture();
        _sliderGrabOffset = 0;
        _scrollBarGrabOffset = 0;
        _scrollBarDragging = false;
        _scrollBarCaptureGeometry = default;
        _activeButton = null; _activeTabHeaderGesture = null;
        _activeDatePickerCapture = null;
        _activeTabHeaderStripCapture = null;
        _activeCalendarSnapshot = null;
        ClearActiveButtonToolBar();
        _activeActivatableControl = null;
        _activeLinkInputRevision = _activeLinkFocusRevision = _activeLinkInteractionGeneration = _activeLinkEligibilityRevision = 0;
        ClearActiveTreeCapture();
        ClearActiveListCapture();
        ClearActiveListViewCapture();
        ClearActiveNumericCapture();
        ClearActiveComboCapture();
        _activeMenuBarFocusRevision = _activeMenuBarInputRevision = _activeMenuBarInteractionGeneration = 0;
        _activeMenuBarRegistrationId = _activeMenuBarOperationSerial = 0;
        _activeMenuBarCaptureState = default;
        _activeMenuBarCaptureOriginState = default;
        _activeCheckBox = null;
        _activeToggleButton = null;
        _activeToggleFocusRevision = _activeToggleInputRevision = _activeToggleInteractionGeneration = 0;
        _activeToggleCaptureId = 0;
        _activeRadioButton = null;
        _activeRadioGroupRevision = 0;
        _activeRadioInputRevision = 0;
        _activeRadioFocusRevision = _activeRadioInteractionGeneration = 0;
        _activeDropDownList = null;
        _activeLabel = null;
        _activeLabelTarget = null;
        _activeLabelAttachmentVersion = _activeLabelTargetAttachmentVersion = _activeLabelAssociationGeneration = 0;
        _activeLabelTargetGroupRevision = _activeLabelFocusRevision = _activeLabelInteractionGeneration = _activeLabelInputRevision = 0;
        _activeControl = null;
        SetInputOwner(InputOwner.None);
        long cancelledInteraction = _interactionGeneration;
        long cancelledInputRevision = _inputRevision;
        long cancelledFocusRevision = _keyboardFocusRevision;
        if (toggleButton is not null && !toggleButton.IsDisposed && toggleButton.IsAttached &&
            _controls.Contains(toggleButton, ReferenceEqualityComparer.Instance))
        {
            bool wasToggleMutation = _stateMutation;
            if (reconciliation) _stateMutation = true;
            try { toggleButton.SetPressed(false); }
            finally { _stateMutation = wasToggleMutation; }
        }
        if (retiredFocusEligible && retiredFocusView is not null && retiredFocusRow is not null &&
            _inputOwner == InputOwner.None && _activeControl is null && _activeListViewCaptureGeneration == 0 &&
            _inputRevision == unchecked(inputBeforeCancel + 1) && _keyboardFocusRevision == focusBeforeCancel &&
            _interactionGeneration == unchecked(interactionBeforeCancel + 1))
            retiredFocusView.TryAdvanceRetiredFocusGuard(retiredFocusRow, retiredFocusGeneration, focusBeforeCancel,
                inputBeforeCancel, interactionBeforeCancel, _inputRevision, _interactionGeneration);
        if (listViewRow is not null && !listViewRow.IsDisposed && listViewRow.IsAttached && _controls.Contains(listViewRow, ReferenceEqualityComparer.Instance))
        {
            bool wasStateMutation = _stateMutation;
            if (reconciliation) _stateMutation = true;
            try { listViewRow.SetPressed(false); }
            finally { _stateMutation = wasStateMutation; }
            if (_disposed || _inputOwner != InputOwner.None || _interactionGeneration != cancelledInteraction ||
                _inputRevision != cancelledInputRevision || _keyboardFocusRevision != cancelledFocusRevision || !ReferenceEquals(_activeControl, null)) return;
        }
        if (cancelRegisteredMenuHeader)
        {
            MenuInputState cancelledState = CaptureMenuInputState();
            if (!SetActivePathForMenu(null, cancelledState)) return;
            if (button is not null && IsInRoot(button)) button.Cancel();
            return;
        }
        if (retiredTabHeaderStripCapture is { } retiredStripCapture)
        {
            long requestIdentity = retiredStripCapture.Owner.SelectionRequestIdentity;
            bool CancelledTabHeaderStripCurrent() => !_disposed && _inputOwner == InputOwner.None &&
                _activeControl is null && _activeButton is null && _activeTabHeaderStripCapture is null &&
                _interactionGeneration == cancelledInteraction && _inputRevision == cancelledInputRevision &&
                _keyboardFocusRevision == cancelledFocusRevision && ReferenceEquals(_focusedControl, retiredStripCapture.PriorFocus) &&
                !retiredStripCapture.Owner.IsDisposed && retiredStripCapture.Owner.AttachmentVersion == retiredStripCapture.OwnerAttachment &&
                retiredStripCapture.Owner.SelectionRequestIdentity == requestIdentity;
            if (!SetActivePathForCombo(null, CancelledTabHeaderStripCurrent) || !CancelledTabHeaderStripCurrent()) return;
            if (button is not null && ReferenceEquals(button, retiredStripCapture.Button) &&
                !button.IsDisposed && button.IsAttached && _controls.Contains(button, ReferenceEqualityComparer.Instance) &&
                CancelledTabHeaderStripCurrent()) button.Cancel();
            return;
        }
        bool wasActiveStateMutation = _stateMutation;
        if (reconciliation && label is not null) _stateMutation = true;
        try
        {
            if (label is not null && IsInRoot(label)) SetElementState(label, active: false);
            else if (label is null && splitterWasActive)
                ClearActivePathForSplitRelease(_interactionGeneration);
            else if (label is null && link is not null)
            {
                bool CancelledLinkPathCurrent() => !_disposed && _inputOwner == InputOwner.None &&
                    _interactionGeneration == cancelledInteraction && _activeControl is null && _activeActivatableControl is null;
                if (SetActivePathForLink(null, CancelledLinkPathCurrent) && CancelledLinkPathCurrent() && IsInRoot(link) &&
                    link is IActivationControl activation) activation.SetPressed(false);
            }
            else if (label is null && listViewRow is not null)
            {
                bool CancelledListViewPathCurrent() => !_disposed && _inputOwner == InputOwner.None &&
                    _interactionGeneration == cancelledInteraction && _inputRevision == cancelledInputRevision &&
                    _keyboardFocusRevision == cancelledFocusRevision && _activeControl is null && _activeListViewCaptureGeneration == 0;
                SetActivePathForListView(null, CancelledListViewPathCurrent);
            }
            else if (label is null && listViewScrollToken is { } retiredScrollToken)
            {
                bool CancelledListViewScrollPathCurrent() => IsRetiredListViewScrollPathCleanupCurrent(retiredScrollToken,
                    cancelledInputRevision, cancelledFocusRevision, cancelledInteraction);
                SetActivePathForListView(null, CancelledListViewScrollPathCurrent);
            }
            else if (label is null && toggleButton is not null)
            {
                bool CancelledTogglePathCurrent() => !_disposed && _inputOwner == InputOwner.None &&
                    _activeControl is null && _activeToggleButton is null && _interactionGeneration == cancelledInteraction &&
                    _inputRevision == cancelledInputRevision && _keyboardFocusRevision == cancelledFocusRevision;
                if (!SetActivePathForCombo(null, CancelledTogglePathCurrent)) return;
            }
            else if (label is null) SetActivePath(null);
        }
        finally { _stateMutation = wasActiveStateMutation; }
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
        if (checkBox is not null && IsInRoot(checkBox))
        {
            if (reconciliation)
            {
                bool wasStateMutation = _stateMutation;
                _stateMutation = true;
                try { checkBox.SetPressed(false); }
                finally { _stateMutation = wasStateMutation; }
            }
            else checkBox.SetPressed(false);
        }
        if (radioButton is not null && !radioButton.IsDisposed && IsInRoot(radioButton))
        {
            if (reconciliation)
            {
                bool wasStateMutation = _stateMutation;
                _stateMutation = true;
                try { radioButton.SetPressed(false); }
                finally { _stateMutation = wasStateMutation; }
            }
            else radioButton.SetPressed(false);
        }
        if (dropDown is not null && !dropDown.IsDisposed && IsInRoot(dropDown))
        {
            if (reconciliation)
            {
                bool wasStateMutation = _stateMutation;
                _stateMutation = true;
                try { dropDown.SetPressed(false); }
                finally { _stateMutation = wasStateMutation; }
            }
            else dropDown.SetPressed(false);
        }
        if (retiredEditorScrollCapture is { } retiredEditorCapture && ownerBeforeCancel == InputOwner.Mouse &&
            _inputOwner == InputOwner.None && _activeControl is null && _editorScrollCapture is null &&
            _interactionGeneration == cancelledInteraction && _inputRevision == cancelledInputRevision &&
            _keyboardFocusRevision == cancelledFocusRevision && ReferenceEquals(_focusedControl, retiredEditorCapture.FocusedControl))
            _releaseContentPointerCapture?.Invoke();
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
            _queuedDropDownRequest is not null) return MenuInputCompletion.Unavailable;

        _pointerInside = false;
        _inputRevision++;
        MenuInputState owned = expected with { InputRevision = unchecked(expected.InputRevision + 1) };
        receipt.LastOwnedState = owned;
        foreach (UiElement element in _elements.ToArray())
        {
            if (!IsMenuInputStateCurrent(owned) || !RegistrationCurrent()) return MenuInputCompletion.Superseded;
            if (!element.IsDisposed && IsInRoot(element)) SetElementState(element, hovered: false);
            if (!IsMenuInputStateCurrent(owned) || !RegistrationCurrent()) return MenuInputCompletion.Superseded;
        }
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
        if (_focusedControl is TextEditor editor)
        {
            editor.FocusChanged();
            if (!IsMenuInputStateCurrent(owned) || !RegistrationCurrent()) return MenuInputCompletion.Superseded;
        }
        if (_focusedControl is TextBox textBox)
        {
            textBox.FocusChanged();
            if (!IsMenuInputStateCurrent(owned) || !RegistrationCurrent()) return MenuInputCompletion.Superseded;
        }
        if (!preserveNumericDraft && NumericOwnerOf(_focusedControl) is { } numeric && numeric.IsEnabled && !numeric.IsDisposed)
        {
            numeric.TryCommit();
            if (!IsMenuInputStateCurrent(owned) || !RegistrationCurrent()) return MenuInputCompletion.Superseded;
        }
        foreach (UiElement element in _elements.ToArray())
        {
            if (!IsMenuInputStateCurrent(owned) || !RegistrationCurrent()) return MenuInputCompletion.Superseded;
            if (!element.IsDisposed && IsInRoot(element))
                SetElementState(element, focused: ReferenceEquals(element, _focusedControl) ? false : null);
            if (!IsMenuInputStateCurrent(owned) || !RegistrationCurrent()) return MenuInputCompletion.Superseded;
        }
        _changed();
        return IsMenuInputStateCurrent(owned) && RegistrationCurrent() ? MenuInputCompletion.Completed : MenuInputCompletion.Superseded;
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
            if (_focusedControl is TextEditor editor)
            {
                editor.FocusChanged();
                if (!IsMenuInputStateCurrent(owned)) return MenuInputCompletion.Superseded;
            }
            if (_focusedControl is TextBox textBox)
            {
                textBox.FocusChanged();
                if (!IsMenuInputStateCurrent(owned)) return MenuInputCompletion.Superseded;
            }
            foreach (UiElement element in _elements.ToArray())
            {
                if (!IsMenuInputStateCurrent(owned)) return MenuInputCompletion.Superseded;
                if (!element.IsDisposed && IsInRoot(element))
                    SetElementState(element, focused: ReferenceEquals(element, _focusedControl));
                if (!IsMenuInputStateCurrent(owned)) return MenuInputCompletion.Superseded;
            }
            _changed();
            if (!IsMenuInputStateCurrent(owned)) return MenuInputCompletion.Superseded;
        }

        if (returnTarget is null || returnTarget.IsDisposed || returnTarget.AttachmentVersion != returnAttachment ||
            !IsInRoot(returnTarget) || !_controls.Contains(returnTarget, ReferenceEqualityComparer.Instance) ||
            !IsEnabled(returnTarget) || !HasPlacement(returnTarget) || TryGetHiddenPageOwner(returnTarget, out _))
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
        try { CancelQueuedDropDownRequest(); } catch (Exception error) { (errors ??= []).Add(error); }
        try { CancelTransitions(); } catch (Exception error) { (errors ??= []).Add(error); }
        try { CancelInput(); } catch (Exception error) { (errors ??= []).Add(error); }
        try { ClearHover(); } catch (Exception error) { (errors ??= []).Add(error); }
        try { if (NumericOwnerOf(_focusedControl) is { } numeric) numeric.CancelDraft(); } catch (Exception error) { (errors ??= []).Add(error); }
        try { SetFocusedControl(null, NumericFocusDisposition.Cancel); } catch (Exception error) { (errors ??= []).Add(error); }
        _keyboardFocused = false;
        _disposed = true;
        ClearPendingLocalGeometryBatch();
        _plainTextCache?.Clear();
        foreach (TabView tabs in _elements.OfType<TabView>())
            tabs.UnbindSelectionCoordinator(_tabSelectionBindingToken);
        foreach (Calendar calendar in _elements.OfType<Calendar>())
            calendar.UnbindFocusCoordinator(_calendarFocusBindingToken);
        _pendingCalendarFocus = null;
        if (_usesBlockLayout)
            try { _root.UnbindSharedLayout(_freshBlockUpdate); } catch (Exception error) { (errors ??= []).Add(error); }
        try { _root.Detach(); } catch (Exception error) { (errors ??= []).Add(error); }
        if (!_root.OwnerThreadId.HasValue)
            try { _changed(); } catch (Exception error) { (errors ??= []).Add(error); }
        if (_ownsRoot)
        {
            foreach (UiNode child in _root.Children.ToArray())
                try { if (ReferenceEquals(child.Parent, _root)) _root.Remove(child); }
                catch (Exception error) { (errors ??= []).Add(error); }
        }
        if (errors is { Count: 1 }) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errors[0]).Throw();
        if (errors is { Count: > 1 }) throw new AggregateException("One or more errors occurred while disposing the control coordinator.", errors);
    }

    private long _modelRevision;
    private long _dragEligibilityLayoutGeneration;
    private long _listViewCheckSelectionRevision;
    private bool _observingDragStyles;
    private void ObserveDragEligibilityStyles()
    {
        if (_observingDragStyles || _dragDrop?.HasOperationForEligibility != true) return;
        _observingDragStyles = true;
        try
        {
            if (ResolveStyles("layout.style.drag-eligibility"))
            {
                _modelDirty = true;
                if (_usesBlockLayout)
                {
                    _blockInvalidation |= UiChangeKind.Layout;
                    _dragEligibilityLayoutGeneration++;
                }
            }
        }
        finally { _observingDragStyles = false; }
    }

    private void OnRootChanged()
    {
        _dragDrop?.ObserveTreeChanged();
        CancelQueuedDropDownRequest();
        _modelDirty = true;
        if (_stateMutation) _stateChanged = true;
        else _modelRevision++;
        ObserveDragEligibilityStyles();
        bool wasStateMutation = _stateMutation;
        _stateMutation = false;
        try { _changed(); }
        finally { _stateMutation = wasStateMutation; }
    }

    private void OnRootChanged(UiChangeKind kind)
        => OnRootChangedCore(kind, null);

    private void OnRootChanged(UiNode origin, UiChangeKind kind)
        => OnRootChangedCore(kind, origin);

    private void OnRootChangedCore(UiChangeKind kind, UiNode? origin)
    {
        if (!_processingClassifiedChange)
        {
            if (_activeGridRowsStyleUpdate is not null) _activeGridRowsStyleUpdateValid = false;
            else _pendingGridRowsStyleUpdate = null;
        }
        _dragDrop?.ObserveTreeChanged();
        CancelQueuedDropDownRequest();
        _modelDirty = true;
        _blockInvalidation |= kind;
        _blockChangeVersion++;
        if ((kind & (UiChangeKind.Style | UiChangeKind.Layout | UiChangeKind.Viewport | UiChangeKind.Unknown)) != 0 ||
            (kind & UiChangeKind.State) != 0 && !_stateMutation)
            _listViewCheckSelectionRevision++;
        if (_stateMutation && kind == UiChangeKind.State) _stateChanged = true;
        else _modelRevision++;
        ObserveDragEligibilityStyles();
        bool wasStateMutation = _stateMutation;
        _stateMutation = false;
        try
        {
            if (origin is not null && _classifiedChanged is { } classified)
            {
                _visualSerial = unchecked(_visualSerial + 1);
                classified(origin, kind);
            }
            else _changed();
        }
        finally { _stateMutation = wasStateMutation; }
    }

    private void OnRootChangedWithOrigin(UiNode origin, UiChangeKind kind)
    {
        UiElement.LocalGeometryStyleNotification? localGeometry = origin is UiElement localElement
            ? localElement.TakeLocalGeometryStyleNotification() : null;
        if (_pendingLocalGeometryBatches is not null)
        {
            _pendingLocalGeometryStyleReasons |= kind;
            if (!_processingClassifiedChange && !_updating &&
                TryAddLocalGeometryNotification(origin, kind, localGeometry))
            {
                _pendingLocalGeometryNotificationCount++;
            }
            else _pendingLocalGeometryStyleValid = false;
        }
        else if (!_processingClassifiedChange && !_updating && !_modelDirty && !_stateChanged &&
            _blockInvalidation == UiChangeKind.None &&
            TryGetLocalGeometryNotificationShape(origin, kind, localGeometry, out _))
        {
            _pendingLocalGeometryBatches = [];
            _pendingLocalGeometryStyleValid = true;
            _pendingLocalGeometryStyleReasons = kind;
            _pendingLocalGeometryNotificationCount = 1;
            _pendingLocalGeometryChangeVersion = _blockChangeVersion;
            _pendingLocalGeometryModelRevision = _modelRevision;
            _pendingLocalGeometryRootAttachment = _root.AttachmentVersion;
            if (!TryAddLocalGeometryNotification(origin, kind, localGeometry)) _pendingLocalGeometryStyleValid = false;
        }

        if (_processingClassifiedChange)
        {
            if (_activeGridRowsStyleUpdate is not null) _activeGridRowsStyleUpdateValid = false;
            _pendingGridRowsStyleUpdate = null;
        }
        else if (_activeGridRowsStyleUpdate is { } activeGrid)
        {
            if (!activeGrid.IsRowsRealisationNotification(origin, kind, out UiElement? touchedRow))
                _activeGridRowsStyleUpdateValid = false;
            else if (touchedRow is not null) (_activeGridRowsTouched ??= new(ReferenceEqualityComparer.Instance)).Add(touchedRow);
        }
        else if (origin is ScrollViewport viewport && kind == UiChangeKind.Layout &&
            TryGetGridRowsStyleCandidate(viewport, out DataGrid? scrollGrid))
            _pendingGridRowsStyleUpdate = scrollGrid;
        else
            _pendingGridRowsStyleUpdate = null;

        if (kind == UiChangeKind.Caret)
        {
            if (origin is TextBox textBox && ReferenceEquals(_focusedControl, textBox) && _keyboardFocused &&
                _inputOwner == InputOwner.None && !_presentationTransitions.HasActiveTransitions && !_stateChanged && !textBox.IsDisposed && textBox.IsAttached &&
                textBox.Anchor == textBox.Caret && textBox.CaretDamageOldCaret is int oldCaret && oldCaret != textBox.Caret)
                _caretDamageCandidate = new(textBox, textBox.AttachmentVersion, oldCaret, textBox.Caret,
                    unchecked(_visualSerial + 1));
            else _caretDamageCandidate = null;
            _pendingLocalLabelChange = null;
            _localLabelChangeEligible = false;
            OnRootChangedFromOrigin(origin, kind);
            return;
        }
        _caretDamageCandidate = null;
        bool cleanStart = _blockInvalidation == UiChangeKind.None && !_modelDirty && !_stateChanged;
        if (kind != UiChangeKind.LabelContent)
        {
            _pendingLocalLabelChange = null;
            _localLabelChangeEligible = false;
            OnRootChangedFromOrigin(origin, kind);
            return;
        }

        if (origin is UiText text && text.Parent is Label label &&
            (cleanStart || _localLabelChangeEligible) &&
            (_pendingLocalLabelChange is null || ReferenceEquals(_pendingLocalLabelChange.Value.Label, label)) &&
            IsLocalLabelChangeTrackable(label, text))
        {
            _pendingLocalLabelChange = (label, text, label.AttachmentVersion, text.AttachmentVersion,
                _root.AttachmentVersion, unchecked(_blockChangeVersion + 1));
            _localLabelChangeEligible = true;
        }
        else
        {
            _pendingLocalLabelChange = null;
            _localLabelChangeEligible = false;
        }
        OnRootChangedFromOrigin(origin, kind);
    }

    private static bool TryGetLocalGeometryNotificationShape(UiNode origin, UiChangeKind kind,
        UiElement.LocalGeometryStyleNotification? notification, out bool isSplit)
    {
        isSplit = false;
        if (notification is null || !ReferenceEquals(notification.Origin, origin)) return false;
        if (notification.Split is { } split)
        {
            isSplit = true;
            return ReferenceEquals(split, origin) && kind == (UiChangeKind.Layout | UiChangeKind.Style) &&
                notification.Batches.Count == 2 &&
                notification.Batches.Any(batch => ReferenceEquals(batch.Element, split.FirstHostForCoordinator)) &&
                notification.Batches.Any(batch => ReferenceEquals(batch.Element, split.SecondHostForCoordinator));
        }
        if (kind != UiChangeKind.Style || notification.Batches.Count != 1) return false;
        UiElement.LocalStyleMutationBatch batch = notification.Batches[0];
        return ReferenceEquals(batch.Element, origin) && batch.Mutations.Count == 1 &&
            IsLocalGeometryReplacement(batch.Mutations[0]);
    }

    private static bool IsLocalGeometryReplacement(LocalStyleMutation mutation) => mutation.HadOldValue && mutation.HasNewValue &&
        mutation.AfterRevision == unchecked(mutation.BeforeRevision + 1) &&
        (ReferenceEquals(mutation.Property, LayoutProperties.Left) || ReferenceEquals(mutation.Property, LayoutProperties.Top) ||
         ReferenceEquals(mutation.Property, LayoutProperties.Width) || ReferenceEquals(mutation.Property, LayoutProperties.Height) ||
         ReferenceEquals(mutation.Property, LayoutProperties.MinHeight) || ReferenceEquals(mutation.Property, LayoutProperties.FlexBasis) ||
         ReferenceEquals(mutation.Property, LayoutProperties.MinWidth));

    private bool TryAddLocalGeometryNotification(UiNode origin, UiChangeKind kind,
        UiElement.LocalGeometryStyleNotification? notification)
    {
        List<UiElement.LocalStyleMutationBatch>? pendingBatches = _pendingLocalGeometryBatches;
        if (pendingBatches is null) return false;
        if (!TryGetLocalGeometryNotificationShape(origin, kind, notification, out bool isSplit)) return false;
        if (isSplit)
        {
            if (_pendingSplitLocalGeometry is not null) return false;
            _pendingSplitLocalGeometry = notification;
        }
        foreach (UiElement.LocalStyleMutationBatch incoming in notification!.Batches)
        {
            if (incoming.Mutations.Count == 0)
            {
                if (!isSplit || incoming.MutationCount != 0 || incoming.StartRevision != incoming.EndRevision ||
                    incoming.StartOwnerThreadId != incoming.EndOwnerThreadId || incoming.StartAttachmentVersion != incoming.EndAttachmentVersion ||
                    !ReferenceEquals(incoming.StartParent, incoming.EndParent) ||
                    incoming.StartParentLinkRevision != incoming.EndParentLinkRevision ||
                    pendingBatches.Any(batch => ReferenceEquals(batch.Element, incoming.Element))) return false;
                pendingBatches.Add(incoming);
                continue;
            }
            if (incoming.MutationCount != incoming.Mutations.Count ||
                incoming.EndRevision - incoming.StartRevision != incoming.MutationCount ||
                incoming.StartOwnerThreadId != incoming.EndOwnerThreadId ||
                incoming.StartAttachmentVersion != incoming.EndAttachmentVersion ||
                !ReferenceEquals(incoming.StartParent, incoming.EndParent) ||
                incoming.StartParentLinkRevision != incoming.EndParentLinkRevision) return false;
            long expected = incoming.StartRevision;
            foreach (LocalStyleMutation mutation in incoming.Mutations)
            {
                if (!IsLocalGeometryReplacement(mutation) || mutation.BeforeRevision != expected) return false;
                expected = mutation.AfterRevision;
            }
            if (expected != incoming.EndRevision) return false;
            int existingIndex = pendingBatches.FindIndex(batch => ReferenceEquals(batch.Element, incoming.Element));
            if (existingIndex < 0)
            {
                pendingBatches.Add(incoming);
                continue;
            }
            UiElement.LocalStyleMutationBatch existing = pendingBatches[existingIndex];
            if (existing.EndRevision != incoming.StartRevision || existing.EndOwnerThreadId != incoming.StartOwnerThreadId ||
                existing.EndAttachmentVersion != incoming.StartAttachmentVersion ||
                !ReferenceEquals(existing.EndParent, incoming.StartParent) ||
                existing.EndParentLinkRevision != incoming.StartParentLinkRevision) return false;
            var merged = existing.Mutations.ToList();
            foreach (LocalStyleMutation mutation in incoming.Mutations)
            {
                int propertyIndex = merged.FindIndex(previous => ReferenceEquals(previous.Property, mutation.Property));
                if (propertyIndex < 0) merged.Add(mutation);
                else
                {
                    LocalStyleMutation previous = merged[propertyIndex];
                    if (!Equals(previous.NewValue, mutation.OldValue)) return false;
                    merged[propertyIndex] = previous with
                    { HasNewValue = mutation.HasNewValue, NewValue = mutation.NewValue, AfterRevision = mutation.AfterRevision };
                }
            }
            pendingBatches[existingIndex] = existing with
            { EndOwnerThreadId = incoming.EndOwnerThreadId, EndAttachmentVersion = incoming.EndAttachmentVersion,
              EndParent = incoming.EndParent, EndParentLinkRevision = incoming.EndParentLinkRevision,
              EndRevision = incoming.EndRevision, MutationCount = existing.MutationCount + incoming.MutationCount,
              Mutations = Array.AsReadOnly(merged.ToArray()) };
        }
        return true;
    }

    private bool TryConsumeLocalGeometryBatch(UiChangeKind invalidation,
        out IReadOnlyList<UiElement.LocalGeometryStyleNotification>? notifications)
    {
        List<UiElement.LocalStyleMutationBatch>? pending = _pendingLocalGeometryBatches;
        UiElement.LocalGeometryStyleNotification? split = _pendingSplitLocalGeometry;
        bool valid = pending is { Count: > 0 } && _pendingLocalGeometryStyleValid &&
            _pendingLocalGeometryStyleReasons == (split is not null
                ? UiChangeKind.Layout | UiChangeKind.Style : UiChangeKind.Style) &&
            invalidation == _pendingLocalGeometryStyleReasons && _blockInvalidation == invalidation &&
            _blockChangeVersion == unchecked(_pendingLocalGeometryChangeVersion + _pendingLocalGeometryNotificationCount) &&
            _modelRevision == unchecked(_pendingLocalGeometryModelRevision + _pendingLocalGeometryNotificationCount) &&
            _root.AttachmentVersion == _pendingLocalGeometryRootAttachment &&
            (split is null || split.IsComplete);
        if (valid)
        {
            UiElement.LocalGeometryStyleNotification aggregate = split is null
                ? new(pending![0].Element, pending.AsReadOnly())
                : new(split.Origin, pending!.AsReadOnly(), split.Split, split.OwnerThreadId, split.AttachmentVersion,
                    split.Parent, split.ParentLinkRevision, split.ConfigurationBefore, split.ConfigurationAfter,
                    split.Orientation, complete: split.IsComplete, splitBatches: split.Batches);
            notifications = Array.AsReadOnly(new[] { aggregate });
        }
        else notifications = null;
        _pendingLocalGeometryBatches = null;
        _pendingSplitLocalGeometry = null;
        _pendingLocalGeometryStyleValid = false;
        _pendingLocalGeometryStyleReasons = UiChangeKind.None;
        _pendingLocalGeometryNotificationCount = 0;
        _pendingLocalGeometryChangeVersion = 0;
        _pendingLocalGeometryModelRevision = 0;
        _pendingLocalGeometryRootAttachment = 0;
        return valid;
    }

    private void ClearPendingLocalGeometryBatch()
    {
        _pendingLocalGeometryBatches = null;
        _pendingSplitLocalGeometry = null;
        _pendingLocalGeometryStyleValid = false;
        _pendingLocalGeometryStyleReasons = UiChangeKind.None;
        _pendingLocalGeometryNotificationCount = 0;
        _pendingLocalGeometryChangeVersion = 0;
        _pendingLocalGeometryModelRevision = 0;
        _pendingLocalGeometryRootAttachment = 0;
    }

    private void OnRootChangedFromOrigin(UiNode origin, UiChangeKind kind)
    {
        bool previous = _processingClassifiedChange;
        _processingClassifiedChange = true;
        try { OnRootChanged(origin, kind); }
        finally { _processingClassifiedChange = previous; }
    }


    private CaretDamageCandidate? GetCaretDamageCandidate()
    {
        if (_caretDamageCandidate is not { } candidate || candidate.VisualSerial != _visualSerial || _disposed ||
            candidate.Control.IsDisposed || !candidate.Control.IsAttached || candidate.Control.AttachmentVersion != candidate.AttachmentVersion ||
            !ReferenceEquals(_focusedControl, candidate.Control) || !_keyboardFocused || candidate.Control.Anchor != candidate.NewCaret ||
            candidate.Control.Caret != candidate.NewCaret || candidate.Control.Anchor != candidate.Control.Caret || _inputOwner != InputOwner.None)
            return null;
        return candidate;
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
        if (!_updating)
        {
            ProcessTreeContinuations();
            if (_activeTabHeaderStripCapture is { } stripCapture &&
                (!IsCurrentTabHeaderStripCapture(stripCapture) ||
                 !TryGetHeaderStripScrollWidth(stripCapture.Owner, stripCapture.Button, out bool forward, out double width) ||
                 forward != stripCapture.Forward || width != stripCapture.ViewportWidth))
                CancelInput(reconciliation: true);
            _dragDrop?.DrainPending();
        }
    }

    private void ProcessTreeContinuations()
    {
        if (_disposed || _updating) return;
        ProcessPendingTreeFocus();
        ProcessPendingTreeReveals();
        ProcessPendingListFocus();
        ProcessPendingListViewFocus();
        ProcessTabHeaderStripStates();
        ProcessPendingTabHeaderReveals();
        ProcessPendingListReveals();
        ProcessPendingListViewReveals();
    }

    private void ProcessTabHeaderStripStates()
    {
        if (_disposed || _updating || _modelDirty || _stateChanged || !_usesBlockLayout || _completedBlockLayout is null) return;
        foreach (TabView owner in _elements.OfType<TabView>().ToArray())
        {
            if (_disposed || owner.IsDisposed) continue;
            Button? left = owner.PreviousHeaderButton, right = owner.NextHeaderButton;
            bool eligibleOwner = TypeAheadAncestorsEligible(owner) && IsInRoot(owner) &&
                owner.HeaderViewport is { } viewport && owner.TryGetHeaderViewport(viewport, out _);
            bool previous = eligibleOwner && left is not null &&
                TryGetHeaderStripScrollWidth(owner, left, out bool leftForward, out _) && !leftForward;
            bool next = eligibleOwner && right is not null &&
                TryGetHeaderStripScrollWidth(owner, right, out bool rightForward, out _) && rightForward;
            long attachment = owner.AttachmentVersion, selectionRevision = owner.SelectionRevision;
            long requestIdentity = owner.SelectionRequestIdentity, inputRevision = _inputRevision;
            long focusRevision = _keyboardFocusRevision, interaction = _interactionGeneration;
            TypeAheadAncestorStamp[] ancestry = CaptureTypeAheadAncestry(owner);
            bool Current() => !_disposed && !owner.IsDisposed && owner.OwnerThreadId == _ownerThreadId && IsInRoot(owner) &&
                _elements.Contains(owner, ReferenceEqualityComparer.Instance) && owner.AttachmentVersion == attachment &&
                owner.SelectedIndex >= -1 && owner.SelectionRevision == selectionRevision &&
                owner.SelectionRequestIdentity == requestIdentity && IsTypeAheadAncestryCurrent(ancestry) &&
                ancestry.All(stamp => !stamp.Element.HasDetachingSubtree()) &&
                _inputRevision == inputRevision && _keyboardFocusRevision == focusRevision && _interactionGeneration == interaction;
            if (left is not null && left.IsEnabled != previous)
            {
                owner.SetHeaderStripButtonEnabled(left, previous);
                if (!Current()) return;
                if (_modelDirty || _stateChanged) return;
            }
            if (right is not null && right.IsEnabled != next && Current())
            {
                owner.SetHeaderStripButtonEnabled(right, next);
                if (!Current()) return;
                if (_modelDirty || _stateChanged) return;
            }
        }
    }

    private void ProcessPendingTabHeaderReveals()
    {
        if (_disposed || _updating || _modelDirty || _stateChanged || !_usesBlockLayout || _completedBlockLayout is null) return;
        foreach (TabView owner in _elements.OfType<TabView>().ToArray())
        {
            if (_disposed || owner.IsDisposed || owner.PendingHeaderReveal is not { } request) continue;
            if (!request.Ready) continue;
            if (!owner.IsHeaderSelectionRequestCurrent(request.Identity)) continue;
            if (!IsCurrentTabHeaderSelectionRequest(request))
            {
                if (owner.TakeHeaderSelectionRequest(request.Identity))
                {
                    owner.RetireHeaderSelectionRequest();
                    ClearTabHeaderSelectionRepair(owner, request.Identity);
                }
                continue;
            }
            UiElement? headerViewport = owner.HeaderViewport;
            if (headerViewport is null || !owner.TryGetHeaderViewport(headerViewport, out _) ||
                !_completedBlockLayout.TryGetDisplayBounds(request.Header, out LayoutBox targetBox) ||
                !_completedBlockLayout.TryGetDisplayBounds(headerViewport, out LayoutBox viewportBox) ||
                !_completedBlockLayout.TryGetScrollState(headerViewport, out var scrollState) || scrollState.ModeX != OverflowMode.Auto ||
                !double.IsFinite(targetBox.BorderBox.X) || !double.IsFinite(targetBox.BorderBox.Y) ||
                !double.IsFinite(targetBox.BorderBox.Width) || targetBox.BorderBox.Width <= 0 ||
                !double.IsFinite(targetBox.BorderBox.Height) || targetBox.BorderBox.Height <= 0 ||
                !double.IsFinite(viewportBox.ContentBox.Width) || viewportBox.ContentBox.Width <= 0 ||
                !double.IsFinite(scrollState.Width) || scrollState.Width <= 0 ||
                !_completedBlockLayout.TryGetClip(headerViewport, out LogicalBounds viewportClip) ||
                !double.IsFinite(viewportClip.Width) || viewportClip.Width <= 0 ||
                !double.IsFinite(viewportClip.Height) || viewportClip.Height <= 0) continue;
            if (!owner.TakeHeaderSelectionRequest(request.Identity)) continue;
            try
            {
                bool IsCurrentRequest() => IsCurrentTabHeaderSelectionRequest(request);
                if (!TryCompleteTabHeaderReveal(request, IsCurrentRequest)) continue;
                if (!IsCurrentRequest() || _modelDirty || _stateChanged || _completedBlockLayout is not { } layout ||
                    !layout.TryGetDisplayBounds(request.Header, out targetBox) ||
                    !double.IsFinite(targetBox.BorderBox.X) || !double.IsFinite(targetBox.BorderBox.Y) ||
                    !double.IsFinite(targetBox.BorderBox.Width) || targetBox.BorderBox.Width <= 0 ||
                    !double.IsFinite(targetBox.BorderBox.Height) || targetBox.BorderBox.Height <= 0 ||
                    request.Intent == TabView.HeaderRevealIntent.RevealThenFocus &&
                        (!layout.TryGetClip(request.Header, out LogicalBounds headerClip) ||
                         !double.IsFinite(headerClip.Width) || headerClip.Width <= 0 ||
                         !double.IsFinite(headerClip.Height) || headerClip.Height <= 0))
                {
                    continue;
                }
                if (request.Intent != TabView.HeaderRevealIntent.RevealThenFocus || !request.KeyboardFocused) continue;
                if (!IsCurrentRequest() || !HasPlacement(request.Header) || !IsEnabled(request.Header)) continue;
                SetFocusedControl(request.Header, targetAuthority: () => IsCurrentTabHeaderSelectionRequestStructure(request));
            }
            finally { ClearTabHeaderSelectionRepair(owner, request.Identity); }
        }
    }

    private bool RevealSelectedTabsAfterHeaderViewportShrink(BlockLayoutResult? previous, BlockLayoutResult candidate,
        ref Dictionary<UiElement, double>? stagedOffsets)
    {
        if (previous is null || _inputOwner != InputOwner.None || _tabReorderPress is not null ||
            _activeTabHeaderStripCapture is not null || _activeTabHeaderGesture is not null) return false;

        bool changed = false;
        foreach (TabView owner in _elements.OfType<TabView>())
        {
            if (owner.IsDisposed || owner.PendingHeaderReveal is not null || owner.HeaderViewport is not { } viewport ||
                viewport.HasScrollOffsetXCandidate && (stagedOffsets is null || !stagedOffsets.ContainsKey(viewport)) ||
                !owner.TryGetHeaderViewport(viewport, out _) || !owner.TryGetSelectedHeaderParts(out UiElement? selectedPage,
                    out Button? header, out Button? closeButton) || selectedPage is null || header is null ||
                !ReferenceEquals(owner.CommittedSelectedPage, selectedPage) ||
                _focusedControl is Button focusedHeader && (owner.OwnsHeader(focusedHeader) || owner.TryGetClosePageIndex(focusedHeader, out _)) ||
                !previous.TryGetScrollState(viewport, out var before) || before.ModeX != OverflowMode.Auto ||
                before.Width <= 0 || before.ExtentX > before.Width + 0.001 || before.OffsetX != 0 ||
                !candidate.TryGetScrollState(viewport, out var after) || after.ModeX != OverflowMode.Auto ||
                after.Width <= 0 || after.Width >= before.Width || after.ExtentX <= after.Width + 0.001 ||
                !candidate.TryGetDisplayBounds(viewport, out LayoutBox viewportBox) ||
                !candidate.TryGetClip(viewport, out LogicalBounds viewportClip) ||
                !candidate.TryGetDisplayBounds(header, out LayoutBox titleBox)) continue;

            LogicalBounds view = IntersectBounds(viewportBox.ContentBox, viewportClip);
            if (!HasPositiveFiniteBounds(view) || !HasPositiveFiniteBounds(titleBox.BorderBox)) continue;

            LogicalBounds title = titleBox.BorderBox;
            LogicalBounds reveal = title;
            bool revealTitleLeadingEdge = title.Width > view.Width;
            if (closeButton is not null && candidate.TryGetDisplayBounds(closeButton, out LayoutBox closeBox) &&
                HasPositiveFiniteBounds(closeBox.BorderBox))
            {
                LogicalBounds close = closeBox.BorderBox;
                LogicalBounds pair = new(Math.Min(title.X, close.X), Math.Min(title.Y, close.Y),
                    Math.Max(title.Right, close.Right) - Math.Min(title.X, close.X),
                    Math.Max(title.Bottom, close.Bottom) - Math.Min(title.Y, close.Y));
                if (pair.Width <= view.Width)
                {
                    reveal = pair;
                    revealTitleLeadingEdge = false;
                }
            }
            double delta = revealTitleLeadingEdge ? title.X - view.X :
                reveal.X < view.X ? reveal.X - view.X : reveal.Right > view.Right ? reveal.Right - view.Right : 0;
            if (!double.IsFinite(delta) || delta == 0) continue;
            double offset = Math.Clamp(after.OffsetX + delta, 0, after.ExtentX - after.Width);
            if (offset == after.OffsetX) continue;
            stagedOffsets ??= new(ReferenceEqualityComparer.Instance);
            viewport.SetScrollOffsetXCandidateForLayout(offset);
            stagedOffsets[viewport] = offset;
            changed = true;
        }
        return changed;
    }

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
        if (IsTabPageMutationInProgress()) return;
        if (_updating) throw new InvalidOperationException("Control updates cannot be reentered.");
        if (!forceLayout && _hasViewport && _viewport == viewport && _blockInvalidation == UiChangeKind.None && !_stateChanged)
            return;
        _updating = true;
        _candidateVisibleControls = _committedVisibleControls;
        long initiatingRootAttachment = _root.AttachmentVersion;
        long radiusTimestamp = 0;
        RootPresentationTransitions.BeforeSnapshot transitionBeforeValues = null!;
        List<ControlPlacement>? previousPlacements = null;
        var previousLayout = _completedBlockLayout;
        Dictionary<UiElement, double>? stagedTabHeaderRevealOffsets = null;
        var previousPlacementMembers = _blockPlacementMembers;
        UiElement[] previousElements = _elements;
        HashSet<Control> previousVisibleControls = _committedVisibleControls;
        BlockLayoutResult? candidateBeingPublished = null;
        bool completedFieldsPublished = false, rollbackApplied = false;
        Exception? updateFailure = null;
        void CapturePlacementRollback(BlockLayoutResult candidate)
        {
            previousPlacements ??= [.. _placements];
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
            foreach (var element in rollbackElements) element.RollbackScrollCandidate();
            if (previousPlacements is not null)
            {
                _placements.Clear();
                _placements.AddRange(previousPlacements);
                _blockPlacementMembers = previousPlacementMembers;
            }
            _completedBlockLayout = previousLayout;
            _committedVisibleControls = previousVisibleControls;
            _pendingLocalLabelChange = null;
            _localLabelChangeEligible = false;
            _blockInvalidation |= UiChangeKind.Layout | UiChangeKind.Viewport;
            _modelDirty = true;
            _stateChanged = true;
        }
        void ClearStagedTabHeaderRevealOffsets()
        {
            if (stagedTabHeaderRevealOffsets is not { } staged) return;
            foreach (var pair in staged) pair.Key.ClearScrollOffsetXCandidateForLayout(pair.Value);
            stagedTabHeaderRevealOffsets = null;
        }
        BlockLayoutResult CalculateCandidateWithTabHeaderReveal()
        {
            ClearStagedTabHeaderRevealOffsets();
            BlockLayoutResult fresh = CalculateBlockLayout(viewport);
            if (RevealSelectedTabsAfterHeaderViewportShrink(previousLayout, fresh, ref stagedTabHeaderRevealOffsets))
                fresh = CalculateBlockLayout(viewport);
            return fresh;
        }
        try
        {
            radiusTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
            transitionBeforeValues = _presentationTransitions.CaptureBefore(radiusTimestamp);
            bool viewportChanged = !_hasViewport || _viewport != viewport;
            _viewport = viewport;
            _hasViewport = true;
            _hasHostViewport = true;
            if (viewportChanged) _blockInvalidation |= UiChangeKind.Viewport;
            UiChangeKind invalidation = _blockInvalidation;
            long reconciliationRevision = _modelRevision;
            DataGrid? pendingGridHandoff = null;
            Control? pendingGridHandoffTarget = null;
            long pendingGridRowGeneration = 0, pendingGridEditGeneration = 0,
                pendingGridRowIdentity = 0;
            int pendingGridRow = -1, pendingGridColumn = -1;
            DataGrid? preparedGridRowsStyleUpdate = null;
            IReadOnlyList<DataGrid.RowStyleReuseCandidate> preparedGridRowsStyleCandidates = Array.Empty<DataGrid.RowStyleReuseCandidate>();
            long preparedGridRowsChangeVersion = -1;
            long rowsPrepareModelRevision = _modelRevision, rowsPrepareBlockVersion = _blockChangeVersion;
            bool gridRowsPreparedAsExactNoOp = false;
            bool allGridPreparationsUnchanged = true;

            foreach (DataGrid grid in _elements.OfType<DataGrid>())
            {
                Control? source = _focusedControl;
                long sourceAttachment = _focusedAttachmentVersion;
                bool trackRowsStyleUpdate = ReferenceEquals(_pendingGridRowsStyleUpdate, grid) &&
                    TryGetGridRowsStyleCandidate(grid.RowsViewportForStyleResolution, out DataGrid? scrollGridCandidate) &&
                    ReferenceEquals(scrollGridCandidate, grid);
                if (trackRowsStyleUpdate)
                {
                    _activeGridRowsStyleUpdate = grid;
                    _activeGridRowsStyleUpdateValid = true;
                    _activeGridRowsTouched = null;
                }
                long hoverRevisionBeforeRows = _hoverRevision;
                bool exactRowsNoOp;
                try
                {
                    exactRowsNoOp = grid.PrepareRealisedRowsForLayout(source, sourceAttachment,
                        captureStyleReuseCandidates: trackRowsStyleUpdate, out IReadOnlyList<DataGrid.RowStyleReuseCandidate> rowCandidates);
                    if (trackRowsStyleUpdate)
                    {
                        HashSet<UiElement>? touched = _activeGridRowsTouched;
                        if (touched is null) preparedGridRowsStyleCandidates = rowCandidates;
                        else preparedGridRowsStyleCandidates = rowCandidates.Where(candidate => !touched.Contains(candidate.Element)).ToArray();
                    }
                }
                finally { _activeGridRowsStyleUpdate = null; _activeGridRowsTouched = null; }
                allGridPreparationsUnchanged &= exactRowsNoOp;
                if (trackRowsStyleUpdate && exactRowsNoOp) gridRowsPreparedAsExactNoOp = true;
                if (trackRowsStyleUpdate && _activeGridRowsStyleUpdateValid && _hoverRevision == hoverRevisionBeforeRows &&
                    TryGetGridRowsStyleCandidate(grid.RowsViewportForStyleResolution, out DataGrid? preparedGrid, requirePendingLayout: false) &&
                    ReferenceEquals(preparedGrid, grid))
                {
                    preparedGridRowsStyleUpdate = grid;
                    preparedGridRowsChangeVersion = _blockChangeVersion;
                }
                _pendingGridRowsStyleUpdate = null;
                if (pendingGridHandoff is null && source is not null && grid.TryGetDraftFocusHandoff(source,
                    out Control? target, out long focusAttachment) && target is not null && focusAttachment == sourceAttachment &&
                    grid.SelectedCell is { } selected)
                {
                    pendingGridHandoff = grid;
                    pendingGridHandoffTarget = target;
                    pendingGridRowGeneration = grid.RowGeneration;
                    pendingGridEditGeneration = grid.EditGeneration;
                    pendingGridRow = selected.Row;
                    pendingGridColumn = selected.Column;
                    pendingGridRowIdentity = grid.GetCellRowIdentity(selected.Row);
                }
            }
            bool reuseRootMembership = gridRowsPreparedAsExactNoOp && preparedGridRowsStyleUpdate is not null &&
                invalidation == UiChangeKind.Layout && !viewportChanged && previousLayout is not null &&
                ReferenceEquals(previousLayout, _completedBlockLayout) && _modelRevision == rowsPrepareModelRevision &&
                _blockChangeVersion == rowsPrepareBlockVersion && _blockInvalidation == UiChangeKind.Layout &&
                (_rootMembershipRevision == _modelRevision || unchecked(_rootMembershipRevision + 1) == _modelRevision) &&
                TryGetGridRowsStyleCandidate(preparedGridRowsStyleUpdate.RowsViewportForStyleResolution,
                    out DataGrid? membershipGrid, requirePendingLayout: false) &&
                ReferenceEquals(preparedGridRowsStyleUpdate, membershipGrid);
            bool reuseRootMembershipForStateOnly = allGridPreparationsUnchanged &&
                invalidation == UiChangeKind.State && !viewportChanged && previousLayout is not null &&
                ReferenceEquals(previousLayout, _completedBlockLayout) &&
                _root.AttachmentVersion == initiatingRootAttachment && _rootMembershipRevision == _modelRevision &&
                _modelRevision == rowsPrepareModelRevision && _blockChangeVersion == rowsPrepareBlockVersion &&
                _blockInvalidation == UiChangeKind.State;
            if (reuseRootMembership)
            {
                _rootMembershipRevision = _modelRevision;
                _rootMembershipIndex = null;
            }
            else if (!reuseRootMembershipForStateOnly) RefreshTree();
            if (!ReconcileDetachedState()) { _modelDirty = true; _blockInvalidation |= UiChangeKind.Unknown; return; }
            RefreshActivePath();
            if (_modelRevision != reconciliationRevision)
            {
                reconciliationRevision = _modelRevision;
                RefreshTree();
                if (!ReconcileDetachedState()) { _modelDirty = true; _blockInvalidation |= UiChangeKind.Unknown; return; }
                RefreshActivePath();
                if (_modelRevision != reconciliationRevision)
                    throw new InvalidOperationException("The UI tree kept changing during coordinator reconciliation; the completed layout was retained and must be retried.");
            }
            invalidation |= _blockInvalidation;
            long revision = _modelRevision;
            long changeVersion = _blockChangeVersion;
            UiBenchmarkTrace.InitialInvalidationMarker(_traceIdentity, (int)invalidation);

            bool resolveStyles = (invalidation & (UiChangeKind.Structure | UiChangeKind.Style | UiChangeKind.State | UiChangeKind.Viewport | UiChangeKind.Unknown)) != 0;
            _stateChanged = false;
            DataGrid? rowsGrid = preparedGridRowsStyleUpdate;
            bool useGridRowsStyleUpdate = rowsGrid is not null &&
                _blockChangeVersion == preparedGridRowsChangeVersion &&
                TryGetGridRowsStyleCandidate(rowsGrid.RowsViewportForStyleResolution, out DataGrid? currentGrid, requirePendingLayout: false) &&
                ReferenceEquals(rowsGrid, currentGrid);
            _activeGridRowsStyleUpdateValid = false;
            bool styleLayoutChanged = false;
            if (resolveStyles)
            {
                bool hadLocalGeometryCandidate = _pendingLocalGeometryBatches is not null;
                bool hasLocalGeometryBatch = TryConsumeLocalGeometryBatch(invalidation,
                    out IReadOnlyList<UiElement.LocalGeometryStyleNotification>? localGeometryBatch);
                if (useGridRowsStyleUpdate && hadLocalGeometryCandidate)
                    styleLayoutChanged = ResolveStyles("layout.style.initial");
                else if (useGridRowsStyleUpdate)
                    styleLayoutChanged = ResolveGridRowsStyles(rowsGrid!, preparedGridRowsStyleCandidates);
                else if (hasLocalGeometryBatch)
                {
                    bool appliedLocalGeometry;
                    using (UiBenchmarkTrace.Begin(_traceIdentity, "layout.style.local-geometry"))
                        appliedLocalGeometry = _styleResolver.TryUpdateLocalGeometry(_root,
                            _hasHostViewport ? _viewport.Width : null, _hasHostViewport ? _viewport.Height : null,
                            localGeometryBatch!, out styleLayoutChanged);
                    if (!appliedLocalGeometry) styleLayoutChanged = ResolveStyles("layout.style.initial");
                }
                else styleLayoutChanged = ResolveStyles("layout.style.initial");
            }
            long placementProofChangeVersion = _blockChangeVersion;
            long placementProofRootAttachment = _root.AttachmentVersion;
            if (resolveStyles)
            {
                BlockLayout.ValidateTableHeaderStyles(_root);
            }
            if (_prepareInline is not null) BlockLayout.ValidateInlineStyles(_root);
            if (styleLayoutChanged)
            {
                invalidation |= UiChangeKind.Layout;
                _blockInvalidation |= UiChangeKind.Layout;
            }

            bool needsLayout = forceLayout || previousLayout is null || viewportChanged || styleLayoutChanged ||
                (invalidation & (UiChangeKind.Structure | UiChangeKind.InlineContent | UiChangeKind.LabelContent | UiChangeKind.Viewport | UiChangeKind.Layout | UiChangeKind.Unknown)) != 0;
            BlockLayoutResult candidate = previousLayout!;
            if (needsLayout)
            {
                BlockLayoutResult localLayout = previousLayout!;
                bool localLabelLayout = !forceLayout && !viewportChanged && !styleLayoutChanged && invalidation == UiChangeKind.LabelContent &&
                    _blockInvalidation == UiChangeKind.LabelContent && TryCalculateLocalLabelLayout(previousLayout!, revision, out localLayout);
                candidate = localLabelLayout ? localLayout : CalculateCandidateWithTabHeaderReveal();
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
            UiChangeKind invalidationBeforeHover = _blockInvalidation;
            long changeVersionBeforeHover = _blockChangeVersion;
            long dragEligibilityLayoutGenerationBeforeHover = _dragEligibilityLayoutGeneration;
            bool hasDragEligibilityBeforeHover = _dragDrop?.HasOperationForEligibility == true;
            bool canAcknowledgeFirstHover = changeVersionBeforeHover == changeVersion &&
                (_blockInvalidation & ~invalidation) == UiChangeKind.None;
            if (RecomputeHover())
            {
                bool hoverStateChanged = _stateChanged;
                UiChangeKind invalidationAfterHover = _blockInvalidation;
                long changeVersionAfterHover = _blockChangeVersion;
                _stateChanged = false;
                bool hoverLayoutChanged = ResolveStyles("layout.style.first-hover");
                BlockLayout.ValidateTableHeaderStyles(_root);
                if (_prepareInline is not null) BlockLayout.ValidateInlineStyles(_root);
                if (hoverLayoutChanged)
                {
                    candidate = CalculateCandidateWithTabHeaderReveal();
                    if (_modelRevision != revision)
                        throw new InvalidOperationException("The UI tree changed during layout preparation; the completed layout was retained and must be retried.");
                    CapturePlacementRollback(candidate);
                    ReplacePlacements(candidate);
                    RefreshVisibilityCandidate();
                    RecomputeHover();
                }
                else if (canAcknowledgeFirstHover && hoverStateChanged && !hasDragEligibilityBeforeHover &&
                    _dragDrop?.HasOperationForEligibility != true &&
                    (invalidationBeforeHover & UiChangeKind.State) == 0 &&
                    _blockChangeVersion != changeVersionBeforeHover &&
                    _blockInvalidation == (invalidationBeforeHover | UiChangeKind.State) &&
                    _modelRevision == revision && _blockChangeVersion == changeVersionAfterHover &&
                    _dragEligibilityLayoutGeneration == dragEligibilityLayoutGenerationBeforeHover &&
                    _blockInvalidation == invalidationAfterHover && !_stateChanged)
                {
                    // The first-hover state notification is fully handled by this paint-only style resolve.
                    invalidation |= UiChangeKind.State;
                    changeVersion = changeVersionAfterHover;
                }
            }

            if (!ReconcileMouseButtonPressed()) return;
            EnsurePlacementsBelongToTree(_placements, _controls);
            if (!ReconcileDetachedState(afterLayout: true)) { _modelDirty = true; _blockInvalidation |= UiChangeKind.Unknown; return; }
            if (_modelRevision != revision)
            {
                bool completedGridFocusHandoff = pendingGridHandoff is { } handoffGrid && pendingGridHandoffTarget is { } handoffTarget &&
                    ReferenceEquals(_focusedControl, handoffTarget) && _focusedAttachmentVersion == handoffTarget.AttachmentVersion &&
                    _keyboardFocused && handoffGrid.RowGeneration == pendingGridRowGeneration && handoffGrid.EditGeneration == pendingGridEditGeneration &&
                    handoffGrid.SelectedCell == (pendingGridRow, pendingGridColumn) &&
                    handoffGrid.GetCellRowIdentity(pendingGridRow) == pendingGridRowIdentity &&
                    handoffGrid.IsCurrentFocusCellControl(handoffTarget, pendingGridRow, pendingGridColumn,
                        pendingGridRowGeneration, handoffGrid.RowsChildStructureRevision);
                if (!completedGridFocusHandoff)
                    throw new InvalidOperationException("The UI tree changed during layout; the completed layout was retained and must be retried.");
                // The candidate already contains the exact replacement cell. Keep its focus-state invalidation pending for the next normal update.
                revision = _modelRevision;
            }
            if (_stateChanged)
            {
                bool settledLayoutChanged = ResolveStyles("layout.style.state-settled");
                BlockLayout.ValidateTableHeaderStyles(_root);
                if (_prepareInline is not null) BlockLayout.ValidateInlineStyles(_root);
                _stateChanged = false;
                if (settledLayoutChanged)
                {
                    candidate = CalculateCandidateWithTabHeaderReveal();
                    if (_modelRevision != revision)
                        throw new InvalidOperationException("The UI tree changed during state-settled layout; the completed layout was retained and must be retried.");
                    CapturePlacementRollback(candidate);
                    ReplacePlacements(candidate);
                    RefreshVisibilityCandidate();
                }

                UiElement[] hoverElements = _elements;
                bool[] candidateHover = hoverElements.Select(element => element.IsHovered).ToArray();
                if (RecomputeHover())
                {
                    _stateChanged = false;
                    bool hoverLayoutChanged = ResolveStyles("layout.style.post-settle-hover");
                    BlockLayout.ValidateTableHeaderStyles(_root);
                    if (_prepareInline is not null) BlockLayout.ValidateInlineStyles(_root);
                    if (hoverLayoutChanged)
                    {
                        // Keep the retained candidate paired with the hover state it was laid out for.
                        for (int i = 0; i < hoverElements.Length; i++)
                            SetElementState(hoverElements[i], hovered: candidateHover[i]);
                        _stateChanged = false;
                        ResolveStyles("layout.style.revert");
                        BlockLayout.ValidateTableHeaderStyles(_root);
                        RefreshVisibilityCandidate();
                        if (_prepareInline is not null) BlockLayout.ValidateInlineStyles(_root);
                    }
                    _stateChanged = false;
                }

                if (!ReconcileMouseButtonPressed()) return;

                EnsurePlacementsBelongToTree(_placements, _controls);
                if (!ReconcileDetachedState(afterLayout: true)) { _modelDirty = true; _blockInvalidation |= UiChangeKind.Unknown; return; }
                if (_stateChanged)
                    throw new InvalidOperationException("Control state did not settle after one shared-layout reconciliation pass; the completed layout was retained and must be retried.");
                if (_modelRevision != revision)
                    throw new InvalidOperationException("The UI tree changed during state reconciliation; the completed layout was retained and must be retried.");
                invalidation |= _blockInvalidation;
                changeVersion = _blockChangeVersion;
            }
            ReconcileScrollBarCapture(candidate);
            ReconcileEditorScrollCapture(candidate);
            ReconcileSplitCapture(candidate);
            if (_disposed) return;
            candidateBeingPublished = candidate;
            candidate.CommitScrollState();
            _presentationTransitions.Commit(transitionBeforeValues, radiusTimestamp);
            HashSet<Control> committedVisibleControls = _candidateVisibleControls ?? CaptureVisibleControls();
            _completedBlockLayout = candidate;
            _committedVisibleControls = committedVisibleControls;
            _root.PublishSharedLayout(candidate);
            _pendingLocalLabelChange = null;
            _localLabelChangeEligible = false;
            completedFieldsPublished = true;
            bool versionGuardPreventedClearing = _blockChangeVersion != changeVersion;
            if (!versionGuardPreventedClearing) _blockInvalidation &= ~invalidation;
            _modelDirty = _blockInvalidation != UiChangeKind.None || _stateChanged;
            UiBenchmarkTrace.LayoutCommitMarker(_traceIdentity,
                (int)_blockInvalidation, versionGuardPreventedClearing);
        }
        catch (Exception error)
        {
            updateFailure = error;
            RestoreAbandonedLayoutAttempt(force: true);
            throw;
        }
        finally
        {
            try { RestoreAbandonedLayoutAttempt(force: false); }
            finally
            {
                try { ClearStagedTabHeaderRevealOffsets(); }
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
        }
    }

    private BlockLayoutResult CalculateBlockLayout(LogicalBounds viewport)
    {
        using var trace = UiBenchmarkTrace.Begin(_traceIdentity, "layout.block.calculate");
        long started = Stopwatch.GetTimestamp();
        try { return BlockLayout.Calculate(_root, viewport, _prepareText, _prepareInline, _measureText,
            _measureInlineMaxContent, _measureInlineIntrinsic, _prepareEditor, _prepareTextBox);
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
        if (_pendingLocalLabelChange is not { } change || !_localLabelChangeEligible || _prepareText is null)
            return false;

        long started = Stopwatch.GetTimestamp();
        bool success = false;
        bool countAsFallback = true;
        try
        {
            Label label = change.Label;
            UiText text = change.Text;
            if (label.IsDisposed || text.IsDisposed || label.IsDetaching || text.IsDetaching ||
                !label.IsAttached || !text.OwnerThreadId.HasValue ||
                label.AttachmentVersion != change.LabelAttachment || text.AttachmentVersion != change.TextAttachment ||
                _root.AttachmentVersion != change.RootAttachment || _blockChangeVersion != change.BlockChangeVersion ||
                !IsLocalLabelAncestorPathCurrent(label) ||
                !ReferenceEquals(text.Parent, label) ||
                label.InternalChildren.Count != 1 || !ReferenceEquals(label.InternalChildren[0], text) ||
                label.HasIcon ||
                !HasLocalLabelStaticBlockPath(label) || !previous.CanReplacePreparedText(label))
                return false;

            if (!previous.TryGetBounds(label, out LayoutBox oldBox) ||
                oldBox.BorderBox.Width <= 0 || oldBox.BorderBox.Height <= 0 ||
                oldBox.ContentBox.Width <= 0 || oldBox.ContentBox.Height <= 0)
                return false;
            if (!previous.TryGetPreparedText(label, out PreparedTextLayout oldText) || oldText.Lines.Count == 0)
                return false;

            countAsFallback = false;
            PreparedTextLayout? prepared = label.PrepareLayoutContent(
                new ContentMeasurementContext(_prepareText, _measureText, _measureInlineMaxContent, _measureInlineIntrinsic,
                    _prepareTextBox, _prepareInline),
                oldBox.ContentBox.Width);
            if (_modelRevision != revision || _blockChangeVersion != change.BlockChangeVersion ||
                label.AttachmentVersion != change.LabelAttachment || text.AttachmentVersion != change.TextAttachment ||
                label.IsDetaching || text.IsDetaching || _root.AttachmentVersion != change.RootAttachment ||
                !IsLocalLabelAncestorPathCurrent(label))
                throw new InvalidOperationException("The UI tree changed during layout preparation; the completed layout was retained and must be retried.");
            countAsFallback = true;
            if (prepared is null || !IsContainedLabelText(prepared, oldBox.ContentBox) ||
                prepared.Lines.Count == 0 || prepared.Lines[0].Baseline != oldText.Lines[0].Baseline ||
                !previous.TryGetBounds(label, out LayoutBox currentBox) || currentBox != oldBox ||
                label.AttachmentVersion != change.LabelAttachment || text.AttachmentVersion != change.TextAttachment ||
                text.IsDetaching || label.IsDetaching || _root.AttachmentVersion != change.RootAttachment ||
                !IsLocalLabelAncestorPathCurrent(label) ||
                _blockChangeVersion != change.BlockChangeVersion || !ReferenceEquals(text.Parent, label) ||
                label.InternalChildren.Count != 1 || !ReferenceEquals(label.InternalChildren[0], text))
                return false;

            if (!previous.TryWithPreparedText(label, prepared, out result)) return false;
            success = true;
            countAsFallback = false;
            _localLabelPrepareCount++;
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

    private bool IsLocalLabelChangeTrackable(Label label, UiText text) =>
        !label.IsDisposed && !text.IsDisposed && !label.IsDetaching && !text.IsDetaching &&
        label.IsAttached && text.OwnerThreadId.HasValue && ReferenceEquals(text.Parent, label) &&
        label.InternalChildren.Count == 1 && ReferenceEquals(label.InternalChildren[0], text) && !label.HasIcon &&
        HasLocalLabelStaticBlockPath(label) && IsLocalLabelAncestorPathCurrent(label);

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

    private static bool HasPositivePixelDimension(UiElement element, StyleProperty<LayoutLength> property) =>
        GetEffectiveOrInitial(element, property).Kind == LayoutLengthKind.Pixels &&
        GetEffectiveOrInitial(element, property).Value > 0;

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
        element.TryGetEffective(property, out EffectiveStyle<T> value) ? value.Value : property.InitialValue;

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
        EnsurePlacementsBelongToTree(placements, _controls);
        _placementReplacementCount++;
        _placements.Clear();
        _placements.AddRange(placements);
        _blockPlacementMembers = placedControls;
    }

    private void RefreshTree()
    {
        Calendar[] previousCalendars = _elements.OfType<Calendar>().ToArray();
        TabView[] previousTabViews = _elements.OfType<TabView>().ToArray();
        var elements = new List<UiElement>();
        var controls = new List<Control>();
        Walk(_root, elements, controls);
        var nextElements = elements.ToArray();
        var nextControls = controls.ToArray();
        _rootMembershipIndex = null;
        _rootMembershipRevision = long.MinValue;
        _elements = nextElements;
        _controls = nextControls;
        _rootMembershipRevision = _modelRevision;
        TabView[] currentTabViews = _elements.OfType<TabView>().ToArray();
        foreach (TabView removed in previousTabViews)
            if (!currentTabViews.Contains(removed, ReferenceEqualityComparer.Instance))
                removed.UnbindSelectionCoordinator(_tabSelectionBindingToken);
        foreach (TabView tabs in currentTabViews)
            tabs.BindSelectionCoordinator(_tabSelectionBindingToken, this, _root);
        Calendar[] currentCalendars = _elements.OfType<Calendar>().ToArray();
        foreach (Calendar removed in previousCalendars)
            if (!currentCalendars.Contains(removed, ReferenceEqualityComparer.Instance))
            {
                removed.UnbindFocusCoordinator(_calendarFocusBindingToken);
                if (_pendingCalendarFocus is { } pending && ReferenceEquals(pending.Owner, removed)) _pendingCalendarFocus = null;
            }
        foreach (Calendar calendar in currentCalendars)
            calendar.BindFocusCoordinator(_calendarFocusBindingToken, () => CaptureCalendarFocusedDate(calendar),
                (snapshot, revision) => ReconcileCalendarFocus(calendar, snapshot, revision));
        foreach (TreeView tree in _elements.OfType<TreeView>())
        {
            tree.FocusRequested = RequestTreeFocus;
            tree.HasLogicalFocus = IsTreeLogicallyFocused;
            tree.GetLogicalFocusedNode = GetTreeFocusedNode;
            tree.GetLogicalFocusedControl = GetTreeFocusedControl;
        }
        foreach (ListBox list in _elements.OfType<ListBox>())
        {
            list.FocusRequested = RequestListFocus;
            list.CaptureFocusRequestGuard = CaptureListFocusRequestGuard;
            list.HasLogicalFocus = IsListLogicallyFocused;
            list.GetLogicalFocusedItem = GetListFocusedItem;
            list.GetLogicalFocusedControl = GetListFocusedControl;
            list.GetTypeAheadEligibility = CaptureTypeAheadEligibility;
        }
        foreach (ListView view in _elements.OfType<ListView>())
        {
            view.FocusRequested = RequestListViewFocus;
            view.CaptureFocusGuardProvider = CaptureListViewFocusGuard;
            view.HasLogicalFocus = IsListViewLogicallyFocused;
            view.GetLogicalFocusedItem = GetListViewFocusedItem;
            view.GetLogicalFocusedControl = GetListViewFocusedControl;
            view.GetTypeAheadEligibility = CaptureListViewTypeAheadEligibility;
        }
    }

    private RootMembershipIndex? GetRootMembershipIndex()
    {
        if (_rootMembershipRevision != _modelRevision) return null;
        if (_rootMembershipIndex is { } current && current.Revision == _modelRevision &&
            ReferenceEquals(current.Elements, _elements) && ReferenceEquals(current.Controls, _controls)) return current;
        var index = new RootMembershipIndex(_elements, _controls, _modelRevision);
        _rootMembershipIndex = index;
        return index;
    }

    private bool ContainsCurrentElement(UiElement element) =>
        GetRootMembershipIndex()?.Members.Contains(element) ?? _elements.Contains(element, ReferenceEqualityComparer.Instance);

    private bool ContainsCurrentControl(Control control) =>
        GetRootMembershipIndex()?.Members.Contains(control) ?? _controls.Contains(control, ReferenceEqualityComparer.Instance);

    private Calendar.FocusSnapshot? CaptureCalendarFocusedDate(Calendar calendar)
    {
        if (!_keyboardFocused || _focusedControl is not Button button || !ReferenceEquals(FindCalendar(button), calendar) ||
            !calendar.IsOwnerEligible || !calendar.OwnsPart(button)) return null;
        bool samePendingOwner = _pendingCalendarFocus is { } pending && ReferenceEquals(pending.Owner, calendar) &&
            ReferenceEquals(pending.Snapshot.FocusedButton, button);
        if (samePendingOwner && (_pendingCalendarFocus!.Value.Snapshot.OwnerAttachment != calendar.AttachmentVersion ||
            _pendingCalendarFocus.Value.Snapshot.OwnerDisableRevision != calendar.DisableRevision ||
            _pendingCalendarFocus.Value.Snapshot.Binding != _calendarFocusBindingToken ||
            _pendingCalendarFocus.Value.Snapshot.FocusedButton.IsDisposed ||
            _pendingCalendarFocus.Value.Snapshot.ButtonAttachment != button.AttachmentVersion ||
            _pendingCalendarFocus.Value.Snapshot.Date != calendar.LogicalFocusedDate ||
            _pendingCalendarFocus.Value.Snapshot.KeyboardFocusRevision != _keyboardFocusRevision ||
            _pendingCalendarFocus.Value.Snapshot.InputRevision != _inputRevision)) return null;
        bool continuingIntent = samePendingOwner;
        DateOnly mappedDate;
        if (continuingIntent) mappedDate = _pendingCalendarFocus!.Value.Snapshot.Date;
        else if (!calendar.TryGetPartDate(button, out mappedDate) || !IsEnabled(button) || !HasPlacement(button) || !calendar.IsPartAvailable(button)) return null;
        DateOnly date = calendar.LogicalFocusedDate ?? mappedDate;
        if (!continuingIntent) calendar.SetLogicalFocusedDate(date);
        return new Calendar.FocusSnapshot(_calendarFocusBindingToken, calendar.AttachmentVersion, calendar.DisableRevision,
            button, button.AttachmentVersion, calendar.LogicalFocusedDate ?? date, _keyboardFocusRevision, _inputRevision, calendar.MappingRevision);
    }

    private void ReconcileCalendarFocus(Calendar calendar, Calendar.FocusSnapshot? snapshot, long mappingRevision)
    {
        if (calendar.MappingRevision != mappingRevision) return;
        if (snapshot is not { } captured)
        {
            if (_pendingCalendarFocus is { } existing && ReferenceEquals(existing.Owner, calendar)) _pendingCalendarFocus = null;
            return;
        }
        if (!CalendarSnapshotCurrent(calendar, captured, checkMapping: false) || calendar.MappingRevision != mappingRevision ||
            !calendar.IsOwnerEligible || !calendar.TryGetCandidateDay(out _))
        {
            if (_pendingCalendarFocus is { } existing && ReferenceEquals(existing.Owner, calendar)) _pendingCalendarFocus = null;
            return;
        }
        _pendingCalendarFocus = new CalendarFocusIntent(calendar, captured, mappingRevision);
    }

    private bool CalendarSnapshotCurrent(Calendar calendar, Calendar.FocusSnapshot snapshot, bool checkMapping = true) =>
        !_disposed && ReferenceEquals(snapshot.Binding, _calendarFocusBindingToken) && !calendar.IsDisposed && IsInRoot(calendar) &&
        calendar.AttachmentVersion == snapshot.OwnerAttachment && calendar.DisableRevision == snapshot.OwnerDisableRevision &&
        calendar.IsOwnerEligible && calendar.OwnsPart(snapshot.FocusedButton) && !snapshot.FocusedButton.IsDisposed &&
        snapshot.FocusedButton.AttachmentVersion == snapshot.ButtonAttachment && ReferenceEquals(FindCalendar(snapshot.FocusedButton), calendar) &&
        _keyboardFocused && _keyboardFocusRevision == snapshot.KeyboardFocusRevision && _inputRevision == snapshot.InputRevision &&
        ReferenceEquals(_focusedControl, snapshot.FocusedButton) && calendar.LogicalFocusedDate == snapshot.Date &&
        (!checkMapping || calendar.MappingRevision == snapshot.MappingRevision);

    private bool IsPendingCalendarFocusCurrent(CalendarFocusIntent pending) =>
        CalendarSnapshotCurrent(pending.Owner, pending.Snapshot, checkMapping: false) &&
        pending.Owner.MappingRevision == pending.MappingRevision;

    private bool PreservePendingCalendarFocusBeforeLayout()
    {
        if (_pendingCalendarFocus is not { } pending) return false;
        if (!IsPendingCalendarFocusCurrent(pending) || !pending.Owner.TryGetCandidateDay(out _))
        { _pendingCalendarFocus = null; return false; }
        return true;
    }

    private void ApplyPendingCalendarFocusAfterLayout()
    {
        if (_pendingCalendarFocus is not { } pending) return;
        if (!IsPendingCalendarFocusCurrent(pending)) { _pendingCalendarFocus = null; return; }
        Calendar calendar = pending.Owner;
        Button? target = calendar.TryGetVisibleDay(pending.Snapshot.Date, out var preserved) ? preserved : null;
        target ??= calendar.TryGetCandidateDay(out var candidate) ? candidate : null;
        if (target is null || target.IsDisposed || !IsInRoot(target) || !_controls.Contains(target, ReferenceEqualityComparer.Instance) ||
            !IsEnabled(target) || !HasPlacement(target)) { _pendingCalendarFocus = null; return; }
        _pendingCalendarFocus = null;
        if (ReferenceEquals(_focusedControl, target))
        {
            if (calendar.TryGetPartDate(target, out DateOnly date)) calendar.OnDayFocused(date);
            return;
        }
        SetFocusedControl(target);
    }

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
        _placements.Clear();
        _placements.AddRange(candidate);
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
            HasDisabledControlAncestor(header) || TryGetHiddenPageOwner(header, out _);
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

    private static bool HasDisabledControlAncestor(UiNode node)
    {
        for (UiNode? current = node.Parent; current is not null; current = current.Parent)
            if (current is Control control && (control.IsDisposed || !control.IsEnabled)) return true;
        return false;
    }

    private static void Walk(UiNode node, List<UiElement> elements, List<Control> controls)
    {
        if (node is UiElement element)
        {
            elements.Add(element);
            if (element is Control control) controls.Add(control);
        }
        foreach (var child in node.InternalChildren) Walk(child, elements, controls);
    }

    private bool ReconcileDetachedState(bool afterLayout = false)
    {
        PrepareTabHeaderSelectionRepair();
        if (!RetireInvalidMenuTargetBeforeReconcile(afterLayout)) return false;
        if (_activeGridPointerPress is { } gridPointerPress &&
            (!IsCurrentGridPointerPress(gridPointerPress) || !HasPlacement(gridPointerPress.Target) ||
             afterLayout && _candidateVisibleControls is { } visibleGridControls && !visibleGridControls.Contains(gridPointerPress.Target)))
        {
            long pressSequence = gridPointerPress.PressSequence;
            CancelGridPointerCapture(gridPointerPress);
            if (_disposed || _gridPrimaryPressGeneration != pressSequence || _activeGridPointerPress is not null ||
                _inputOwner == InputOwner.Mouse) return false;
        }
        if (_activeListViewHeaderClickCapture is { } headerClickCapture &&
            (!IsCurrentListViewHeaderClick(headerClickCapture, requireCurrentGeometry: !_updating) || afterLayout && _candidateVisibleControls is { } headerVisible && !headerVisible.Contains(headerClickCapture.Admission.Header)))
        {
            if (!CancelInputForTabHeaderSelectionRepair()) return true;
            if (_disposed || _activeListViewHeaderClickCapture is not null) return false;
        }
        if (_activeListViewResizeCapture is { } resizeCapture)
        {
            if (!resizeCapture.Operation.IsActive)
                ClearRetiredListViewResizeCapture(resizeCapture);
            else if (!IsCurrentListViewResizeCapture(resizeCapture, allowCandidateLayout: _updating) ||
                afterLayout && _candidateVisibleControls is { } visibleControls && !visibleControls.Contains(resizeCapture.Header))
            {
                if (!CancelInputForTabHeaderSelectionRepair()) return true;
                if (_disposed || _activeListViewResizeCapture is not null) return false;
            }
        }
        if (_activeControl is not null && (_activeDisableRevisionStamp is { IsCurrent: false } ||
            !IsCurrentTabHeaderGesture(_activeTabHeaderGesture) ||
            _activeControl.AttachmentVersion != _activeAttachmentVersion ||
            !_controls.Contains(_activeControl, ReferenceEqualityComparer.Instance) || !IsEnabled(_activeControl) || !HasPlacement(_activeControl) ||
            _activeCheckBox is not null && TryGetHiddenPageOwner(_activeControl, out _) ||
            _activeToggleButton is not null && TryGetHiddenPageOwner(_activeControl, out _) ||
            _activeRadioButton is not null && TryGetHiddenPageOwner(_activeControl, out _) ||
            _activeActivatableControl is not null && TryGetHiddenPageOwner(_activeControl, out _) ||
            _activeControl is ListViewRow && TryGetHiddenPageOwner(_activeControl, out _) ||
            !IsCurrentActiveTreeCapture() || !IsCurrentActiveListCapture() || _activeControl is ListViewRow && !IsCurrentActiveListViewCapture() ||
            !IsCurrentActiveNumericCapture() || !IsCurrentActiveComboCapture()))
        {
            if (!CancelInputForTabHeaderSelectionRepair()) return true;
            if (_disposed) return true;
        }
        if (_tabPageRemovalFocusReceipt is null && _focusedControl is not null && TryGetHiddenPageOwner(_focusedControl, out TabView? hiddenOwner))
        {
            long ownerAttachmentVersion = hiddenOwner!.AttachmentVersion;
            Control focusedBeforeCancellation = _focusedControl!;
            long focusedAttachmentVersion = focusedBeforeCancellation.AttachmentVersion;
            MenuInputState headerRepairBefore = CaptureMenuInputState();
            bool canRecordHeaderRepair = _inputOwner == InputOwner.None && _activeControl is null;
            if (!CancelInputForTabHeaderSelectionRepair()) return true;
            if (_disposed) return true;
            if (hiddenOwner.IsDisposed || hiddenOwner.AttachmentVersion != ownerAttachmentVersion || !IsInRoot(hiddenOwner) ||
                focusedBeforeCancellation.IsDisposed || focusedBeforeCancellation.AttachmentVersion != focusedAttachmentVersion) return true;
            if (!ReferenceEquals(_focusedControl, focusedBeforeCancellation) || _focusedControl is null ||
                !TryGetHiddenPageOwner(_focusedControl, out TabView? stillHiddenOwner) || !ReferenceEquals(stillHiddenOwner, hiddenOwner)) return true;
            TabHeaderSelectionRepairReceipt? selectionRepair = _tabHeaderSelectionRepairReceipt is { } pendingRepair &&
                ReferenceEquals(pendingRepair.Request.Owner, hiddenOwner) &&
                ReferenceEquals(pendingRepair.Request.PriorFocus, focusedBeforeCancellation) ? pendingRepair : null;
            if (selectionRepair is not null && !IsCurrentTabHeaderSelectionRepairBaseline(selectionRepair)) return true;
            bool exactIdleCancellation = canRecordHeaderRepair &&
                IsMenuInputStateCurrent(headerRepairBefore with
                { InputRevision = unchecked(headerRepairBefore.InputRevision + 1) });
            int selectedIndex = hiddenOwner.SelectedIndex;
            if ((uint)selectedIndex >= (uint)hiddenOwner.PageCount) return true;
            Button selectedHeader = selectionRepair?.Request.Header ?? hiddenOwner.Headers[selectedIndex];
            long headerAttachmentVersion = selectedHeader.AttachmentVersion;
            if (!selectedHeader.IsDisposed && selectedHeader.AttachmentVersion == headerAttachmentVersion && IsInRoot(selectedHeader) &&
                IsEnabled(selectedHeader) && HasPlacement(selectedHeader))
            {
                bool focusRepaired;
                if (selectionRepair is not null)
                {
                    if (!CompleteTabHeaderSelectionFocusRepair(selectionRepair)) return true;
                    focusRepaired = true;
                }
                else focusRepaired = SetFocusedControl(selectedHeader, NumericFocusDisposition.Cancel);
                if (_disposed) return true;
                if (ReferenceEquals(_focusedControl, selectedHeader) &&
                    (selectedHeader.IsDisposed || selectedHeader.AttachmentVersion != headerAttachmentVersion || !IsInRoot(selectedHeader)))
                    SetFocusedControl(null, NumericFocusDisposition.Cancel);
                if (_disposed) return true;
                if (exactIdleCancellation && focusRepaired &&
                    ReferenceEquals(_focusedControl, selectedHeader) && _focusedAttachmentVersion == headerAttachmentVersion &&
                    _focusRequestReconciliation is { } activeRequest && activeRequest.Before == headerRepairBefore &&
                    IsMenuInputStateCurrent(headerRepairBefore with
                    {
                        Focus = selectedHeader,
                        FocusAttachment = headerAttachmentVersion,
                        FocusRevision = unchecked(headerRepairBefore.FocusRevision + 1),
                        InputRevision = unchecked(headerRepairBefore.InputRevision + 2)
                    }))
                    activeRequest.HeaderRepair = new(headerRepairBefore, CaptureMenuInputState(), hiddenOwner,
                        ownerAttachmentVersion, selectedIndex, hiddenOwner.SelectionRevision,
                        hiddenOwner.SelectionRequestIdentity, selectedHeader, headerAttachmentVersion);
            }
            if (_disposed || hiddenOwner.IsDisposed || hiddenOwner.AttachmentVersion != ownerAttachmentVersion || !IsInRoot(hiddenOwner)) return true;
        }
        bool preservePendingTreeFocus = false;
        if (_focusedTree is { } focusedTree &&
            focusedTree.HasCurrentFocusIntent(out TreeNode? focusNode, out long focusGeneration, out long focusAttachment,
                out long focusKeyboardRevision))
        {
            bool validIntent = !focusedTree.IsDisposed && _keyboardFocusRevision == focusKeyboardRevision &&
                ReferenceEquals(_focusedTree, focusedTree) && focusedTree.AttachmentVersion == focusAttachment &&
                focusedTree.IsFocusIntentTargetValid(focusNode) &&
                IsInRoot(focusedTree) && IsEnabled(focusedTree) && !TryGetHiddenPageOwner(focusedTree, out _);
            if (validIntent)
            {
                Button? target = focusNode is null ? focusedTree.EmptyCaption : focusedTree.Caption(focusNode);
                if (target is not null && !target.IsDisposed && IsInRoot(target) &&
                    _controls.Contains(target, ReferenceEqualityComparer.Instance) && IsEnabled(target) && HasPlacement(target) &&
                    !TryGetHiddenPageOwner(target, out _))
                {
                    SetFocusedControl(target);
                    if (!_disposed && focusedTree.HasCurrentFocusIntent(out _, out long currentGeneration, out long currentAttachment, out long currentKeyboardRevision) &&
                        currentGeneration == focusGeneration && currentAttachment == focusAttachment && currentKeyboardRevision == focusKeyboardRevision &&
                        focusedTree.AttachmentVersion == focusAttachment && ReferenceEquals(_focusedControl, target))
                        focusedTree.ClearFocusIntent(focusGeneration, focusAttachment);
                }
                else if (!afterLayout)
                    preservePendingTreeFocus = true;
                else
                    focusedTree.ClearFocusIntent(focusGeneration, focusAttachment);
            }
            else focusedTree.ClearFocusIntent(focusGeneration, focusAttachment);
        }
        bool preservePendingListFocus = false;
        if (_focusedList is { } focusedList &&
            focusedList.HasCurrentFocusIntent(out ListItem? listFocusItem, out long listFocusGeneration, out long listFocusAttachment,
                out long listFocusKeyboardRevision, out _, out Func<bool>? listFocusAuthority))
        {
            bool validIntent = !focusedList.IsDisposed && _keyboardFocusRevision == listFocusKeyboardRevision &&
                ReferenceEquals(_focusedList, focusedList) && focusedList.AttachmentVersion == listFocusAttachment &&
                focusedList.IsFocusIntentTargetValid(listFocusItem) && IsInRoot(focusedList) && IsEnabled(focusedList) &&
                !TryGetHiddenPageOwner(focusedList, out _) && (listFocusAuthority is null || listFocusAuthority());
            if (validIntent)
            {
                Button? target = listFocusItem is null ? focusedList.EmptyRow : focusedList.Row(listFocusItem);
                bool waitForSettledLayout = listFocusAuthority is not null && (_updating || _modelDirty || _stateChanged);
                if (waitForSettledLayout) preservePendingListFocus = true;
                else if (target is not null && !target.IsDisposed && IsInRoot(target) &&
                    _controls.Contains(target, ReferenceEqualityComparer.Instance) && IsEnabled(target) && HasPlacement(target) &&
                    !TryGetHiddenPageOwner(target, out _) &&
                    (listFocusAuthority is null || IsTypeAheadOwnerEligible(focusedList) && IsTypeAheadControlEligible(target)))
                {
                    SetFocusedControl(target);
                    if (!_disposed && focusedList.HasCurrentFocusIntent(out _, out long currentGeneration, out long currentAttachment,
                        out long currentKeyboardRevision, out _, out _) &&
                        currentGeneration == listFocusGeneration && currentAttachment == listFocusAttachment && currentKeyboardRevision == listFocusKeyboardRevision &&
                        focusedList.AttachmentVersion == listFocusAttachment && ReferenceEquals(_focusedControl, target))
                        focusedList.ClearFocusIntent(listFocusGeneration, listFocusAttachment);
                }
                else if (!afterLayout) preservePendingListFocus = true;
                else focusedList.ClearFocusIntent(listFocusGeneration, listFocusAttachment);
            }
            else focusedList.ClearFocusIntent(listFocusGeneration, listFocusAttachment);
        }
        bool preservePendingListViewFocus = false;
        if (_focusedListView is { } stagedListView && stagedListView.TryGetStagedFocusIntent(out ListViewItem? stagedItem, out long stagedGeneration,
            out long stagedAttachment, out ListViewFocusGuard stagedGuard, out bool stagedStructural))
        {
            if (IsCurrentStagedListViewFocus(stagedListView, stagedItem, stagedGuard, stagedStructural)) preservePendingListViewFocus = true;
            else stagedListView.ClearFocusIntent(stagedGeneration, stagedAttachment);
        }
        if (_focusedListView is { } focusedListView && focusedListView.HasCurrentFocusIntent(out ListViewItem? viewFocusItem,
            out long viewFocusGeneration, out long viewFocusAttachment, out ListViewFocusGuard viewFocusGuard, out bool viewFocusStructural))
        {
            ListViewRow? target = viewFocusItem is null ? focusedListView.EmptyRow : focusedListView.Row(viewFocusItem);
            bool applying = IsApplyingListViewFocusIntent(focusedListView, viewFocusGeneration);
            bool selectionStamped = focusedListView.HasFocusSelectionAuthority(viewFocusGeneration, viewFocusAttachment);
            bool validIntent = applying || target is not null && !target.IsDisposed && !focusedListView.IsDisposed &&
                focusedListView.IsCurrentFocusSelectionAuthority(viewFocusGeneration, viewFocusAttachment) &&
                IsCurrentListViewFocusGuard(focusedListView, viewFocusGuard, target, viewFocusStructural) &&
                focusedListView.AttachmentVersion == viewFocusAttachment &&
                focusedListView.IsFocusIntentTargetValid(viewFocusItem) && IsInRoot(focusedListView) && IsListViewEnabled(focusedListView) &&
                !TryGetHiddenPageOwner(focusedListView, out _);
            if (applying) preservePendingListViewFocus = true;
            else if (validIntent && selectionStamped && !afterLayout) preservePendingListViewFocus = true;
            else if (validIntent)
            {
                if (target is not null && !target.IsDisposed && IsInRoot(target) && _controls.Contains(target, ReferenceEqualityComparer.Instance) &&
                    IsEnabled(target) && HasPlacement(target) && !TryGetHiddenPageOwner(target, out _))
                {
                    long targetAttachment = target.AttachmentVersion;
                    long modelRevision = selectionStamped ? _modelRevision : 0;
                    UiNode sourceNode = viewFocusGuard.OriginRow is { IsDisposed: false, IsAttached: true } source ? source : focusedListView;
                    TypeAheadAncestorStamp[] sourceAncestry = selectionStamped ? CaptureTypeAheadAncestry(sourceNode) : [];
                    TypeAheadAncestorStamp[] targetAncestry = selectionStamped ? CaptureTypeAheadAncestry(target) : [];
                    bool TargetAuthorityCurrent() => focusedListView.HasCurrentFocusIntent(out _, out long activeGeneration,
                        out long activeAttachment, out _, out _) && activeGeneration == viewFocusGeneration &&
                        activeAttachment == viewFocusAttachment && focusedListView.IsCurrentFocusSelectionAuthority(viewFocusGeneration, viewFocusAttachment) &&
                        !focusedListView.IsDisposed && focusedListView.AttachmentVersion == viewFocusAttachment &&
                        focusedListView.IsStagedFocusIntentTargetValid(viewFocusItem, target) && !target.IsDisposed &&
                        target.AttachmentVersion == targetAttachment && target.EligibilityGeneration == viewFocusGuard.TargetRowEligibilityGeneration &&
                        (!selectionStamped || _modelRevision == modelRevision && IsTypeAheadAncestryCurrent(sourceAncestry) && IsTypeAheadAncestryCurrent(targetAncestry)) &&
                        IsInRoot(focusedListView) && IsListViewEnabled(focusedListView) && IsInRoot(target) &&
                        _controls.Contains(target, ReferenceEqualityComparer.Instance) && IsEnabled(target) && HasPlacement(target) &&
                        !TryGetHiddenPageOwner(focusedListView, out _);
                    ListView? previousApplyingOwner = _applyingListViewFocusIntentOwner;
                    long previousApplyingGeneration = _applyingListViewFocusIntentGeneration;
                    _applyingListViewFocusIntentOwner = focusedListView;
                    _applyingListViewFocusIntentGeneration = viewFocusGeneration;
                    bool focused;
                    try { focused = SetFocusedControl(target, targetAuthority: TargetAuthorityCurrent); }
                    finally
                    {
                        if (IsApplyingListViewFocusIntent(focusedListView, viewFocusGeneration))
                        { _applyingListViewFocusIntentOwner = previousApplyingOwner; _applyingListViewFocusIntentGeneration = previousApplyingGeneration; }
                    }
                    if (!_disposed && focusedListView.HasCurrentFocusIntent(out _, out long currentGeneration, out long currentAttachment,
                        out _, out _) && currentGeneration == viewFocusGeneration && currentAttachment == viewFocusAttachment &&
                        focused && TargetAuthorityCurrent() && focusedListView.AttachmentVersion == viewFocusAttachment && !target.IsDisposed &&
                        target.AttachmentVersion == targetAttachment && ReferenceEquals(_focusedControl, target))
                        focusedListView.ClearFocusIntent(viewFocusGeneration, viewFocusAttachment);
                    else if (!TargetAuthorityCurrent() && focusedListView.HasCurrentFocusIntent(out _, out currentGeneration, out currentAttachment,
                        out _, out _) && currentGeneration == viewFocusGeneration && currentAttachment == viewFocusAttachment)
                        focusedListView.ClearFocusIntent(viewFocusGeneration, viewFocusAttachment);
                }
                else if (!afterLayout) preservePendingListViewFocus = true;
                else focusedListView.ClearFocusIntent(viewFocusGeneration, viewFocusAttachment);
            }
            else focusedListView.ClearFocusIntent(viewFocusGeneration, viewFocusAttachment);
        }
        if (!_disposed && _focusedControl is not null && TryGetTabHeaderOwner(_focusedControl, out _, out _))
            RememberFocusedTabHeader(_focusedControl, replace: true);
        bool preserveRemovedPageFocus = TryRepairRemovedTabPageFocus(afterLayout);
        if (afterLayout) ApplyPendingCalendarFocusAfterLayout();
        bool preservePendingCalendarFocus = !afterLayout && PreservePendingCalendarFocusBeforeLayout();
        bool preservePendingGridFocus = false;
        bool completePendingGridDraftFocus = false;
        if (_pendingGridDraftFocus is { } pendingGridDraft)
        {
            if (!IsCurrentPendingGridDraftFocus(pendingGridDraft))
                _pendingGridDraftFocus = null;
            else if (HasPlacement(pendingGridDraft.Target))
            {
                if (afterLayout) completePendingGridDraftFocus = true;
                else _pendingGridDraftFocus = null;
            }
            else if (!afterLayout)
                preservePendingGridFocus = true;
            else
                _pendingGridDraftFocus = null;
        }
        if (_keyboardFocused && _focusedControl is { } detachedGridEditor)
        {
            long focusRevision = _keyboardFocusRevision;
            foreach (DataGrid grid in _elements.OfType<DataGrid>())
            {
                if (_disposed || !_keyboardFocused || !ReferenceEquals(_focusedControl, detachedGridEditor) ||
                    _keyboardFocusRevision != focusRevision) break;
                if (!grid.TryGetDraftFocusHandoff(detachedGridEditor, out Control? target, out long gridFocusAttachment) || target is null ||
                    gridFocusAttachment != _focusedAttachmentVersion || !IsInRoot(grid) || !IsEnabled(grid) || !IsInRoot(target) ||
                    !_controls.Contains(target, ReferenceEqualityComparer.Instance) || !IsEnabled(target)) continue;
                if (!afterLayout)
                {
                    preservePendingGridFocus = true;
                    continue;
                }
                if (!HasPlacement(target) || !SetFocusedControl(target, NumericFocusDisposition.Preserve)) continue;
                if (!_disposed && ReferenceEquals(_focusedControl, target) && !target.IsDisposed && IsInRoot(target))
                {
                    grid.CompleteDraftFocusHandoff(detachedGridEditor, target);
                }
                break;
            }
        }
        if (!preservePendingTreeFocus && !preservePendingListFocus && !preservePendingListViewFocus && !preservePendingCalendarFocus && !preservePendingGridFocus &&
            !preserveRemovedPageFocus && _focusedControl is not null && (_focusedControl.AttachmentVersion != _focusedAttachmentVersion ||
            !_controls.Contains(_focusedControl, ReferenceEqualityComparer.Instance) || !IsEnabled(_focusedControl) || !HasPlacement(_focusedControl)))
        {
            Control priorFocus = _focusedControl;
            long priorAttachment = priorFocus.AttachmentVersion, priorFocusRevision = _keyboardFocusRevision;
            MenuInputState retirementBefore = CaptureMenuInputState();
            bool canRecordRetirement = _inputOwner == InputOwner.None && _activeControl is null;
            if (SetFocusedControl(null, NumericFocusDisposition.Cancel) && !_disposed && _focusedControl is null &&
                canRecordRetirement && IsMenuInputStateCurrent(retirementBefore with
                {
                    Focus = null,
                    FocusAttachment = 0,
                    FocusRevision = unchecked(priorFocusRevision + 1),
                    InputRevision = unchecked(retirementBefore.InputRevision + 1)
                }) && _focusRequestReconciliation is { } activeRequest && activeRequest.Before == retirementBefore)
                activeRequest.Retirement = new(retirementBefore, CaptureMenuInputState(), priorFocus, priorAttachment);
        }
        if (completePendingGridDraftFocus && _pendingGridDraftFocus is { } completedDraftFocus)
        {
            if (!IsCurrentPendingGridDraftFocus(completedDraftFocus) || !HasPlacement(completedDraftFocus.Target))
            {
                _pendingGridDraftFocus = null;
                return true;
            }
            if (!RefreshFocusStates(() => IsCurrentPendingGridDraftFocus(completedDraftFocus) && HasPlacement(completedDraftFocus.Target)))
            {
                _pendingGridDraftFocus = null;
                return false;
            }
            _pendingGridDraftFocus = null;
        }
        return true;
    }

    private bool IsCurrentPendingGridDraftFocus(PendingGridDraftFocus pending) =>
        !_disposed && !pending.Grid.IsDisposed && !pending.Target.IsDisposed && IsEnabled(pending.Grid) &&
        _keyboardFocused && _inputOwner == InputOwner.None && ReferenceEquals(_focusedControl, pending.Target) &&
        _focusedAttachmentVersion == pending.TargetAttachment && pending.Target.AttachmentVersion == pending.TargetAttachment &&
        _keyboardFocusRevision == pending.FocusRevision && _inputRevision == pending.InputRevision &&
        _interactionGeneration == pending.InteractionGeneration && pending.Grid.AttachmentVersion == pending.GridAttachment &&
        pending.Grid.DisableRevision == pending.GridDisableRevision && pending.Grid.RowGeneration == pending.RowGeneration &&
        pending.Grid.EditGeneration == pending.TargetEditGeneration && pending.Grid.HasPendingEdit &&
        pending.Source.AttachmentVersion == pending.DetachedSourceAttachment &&
        pending.Grid.IsExpectedDraftHandoff(pending.Source, pending.RowIdentity, pending.Column,
            pending.RowGeneration, pending.SourceEditGeneration, pending.LockGeneration,
            pending.GridAttachment, pending.GridDisableRevision, pending.DetachedSourceAttachment) &&
        ReferenceEquals(pending.Grid.SelectedEditor, pending.Target) && IsInRoot(pending.Grid) && IsInRoot(pending.Target) &&
        _controls.Contains(pending.Target, ReferenceEqualityComparer.Instance) && IsEnabled(pending.Target);

    private bool IsInactiveTabHeader(Control control) => TryGetTabHeaderOwner(control, out TabView? owner, out int index) &&
        index != owner!.SelectedIndex;

    private bool TryGetHiddenPageOwner(UiNode node, out TabView? owner)
    {
        if (node.IsDisposed || node.OwnerThreadId != _ownerThreadId) { owner = null; return false; }
        foreach (TabView tab in _elements.OfType<TabView>())
        {
            if (tab.IsDisposed || tab.OwnerThreadId != _ownerThreadId || !IsInRoot(tab)) continue;
            for (int i = 0; i < tab.PageCount; i++)
                if (i != tab.SelectedIndex && tab.OwnsPage(node, i)) { owner = tab; return true; }
        }
        owner = null;
        return false;
    }

    private bool TryGetTabHeaderStripOwner(Button button, out TabView owner)
    {
        if (!button.IsDisposed && button.Parent is UiElement { IsDisposed: false } strip &&
            strip.Parent is TabView { IsDisposed: false } directOwner &&
            directOwner.IsHeaderStripButton(button)) { owner = directOwner; return true; }
        foreach (TabView tab in _elements.OfType<TabView>())
            if (tab.IsHeaderStripButton(button)) { owner = tab; return true; }
        owner = null!;
        return false;
    }

    internal TabView.HeaderSelectionRequest? CaptureTabHeaderSelectionRequest(TabView owner, Button header,
        int index, long revision, long identity, TabView.HeaderRevealIntent intent, UiRoot root)
    {
        if (_tabHeaderSelectionRepairReceipt is { } repair &&
            (!ReferenceEquals(repair.Request.Owner, owner) || repair.Request.Identity != identity))
            _tabHeaderSelectionRepairReceipt = null;
        if (_disposed || !ReferenceEquals(root, _root) || owner.IsDisposed || !owner.OwnerThreadId.HasValue || owner.HasDetachingSubtree() ||
            owner.OwnerThreadId != _ownerThreadId || !IsInRoot(owner) || !_elements.Contains(owner, ReferenceEqualityComparer.Instance) ||
            header.IsDisposed || !header.IsAttached || header.HasDetachingSubtree() ||
            !TryGetTabHeaderOwner(header, out TabView? currentOwner, out int currentIndex) ||
            !ReferenceEquals(currentOwner, owner) || currentIndex != index || owner.SelectedIndex != index ||
            owner.SelectionRevision != revision || root.IsDisposed || root.OwnerThreadId != _ownerThreadId || root.HasDetachingSubtree()) return null;
        Control? priorFocus = _focusedControl;
        TypeAheadAncestorStamp[] ancestry = CaptureTypeAheadAncestry(header);
        // Arrow navigation depends on the source sibling as well as the destination and their shared strip.
        if (intent == TabView.HeaderRevealIntent.RevealThenFocus && priorFocus is Button source)
            ancestry = [new(source, source.Parent, source.AttachmentVersion, source.DisableRevision, source.DragEligibilityRevision), .. ancestry];
        return new(identity, owner, header, index, revision, owner.AttachmentVersion, header.AttachmentVersion,
            this, root, root.AttachmentVersion, ancestry, priorFocus, priorFocus?.AttachmentVersion ?? 0,
            _keyboardFocusRevision, _keyboardFocused, _inputRevision, (int)_inputOwner, _interactionGeneration,
            intent, Ready: false);
    }

    internal void CaptureTabPageRemovalFocus(TabView owner, UiElement page, Button header, Button closeButton)
    {
        _tabPageRemovalFocusReceipt = null;
        if (_disposed || owner.IsDisposed || page.IsDisposed || header.IsDisposed ||
            owner.OwnerThreadId != _ownerThreadId || !IsInRoot(owner) || _focusedControl is not { } focus ||
            focus.IsDisposed || !ReferenceEquals(_focusedControl, focus)) return;
        bool withinPage = IsWithin(page, focus);
        if (!withinPage && !ReferenceEquals(focus, header) && !ReferenceEquals(focus, closeButton)) return;
        long identity = checked(++_nextTabPageRemovalFocusReceiptId);
        _tabPageRemovalFocusReceipt = new(identity, false, owner, _root, owner.AttachmentVersion, _root.AttachmentVersion,
            checked(owner.SelectionRevision + 1), checked(owner.StructureRevision + 1), page, page.AttachmentVersion, header, header.AttachmentVersion,
            closeButton, closeButton.AttachmentVersion, focus, focus.AttachmentVersion, _keyboardFocusRevision, _inputRevision, (int)_inputOwner, _interactionGeneration);
    }

    internal bool HasActiveTabPageTransferGesture(TabView first, TabView second)
    {
        VerifyOwnerThread();
        if (_disposed || first.IsDisposed || second.IsDisposed || first.OwnerThreadId != _ownerThreadId ||
            second.OwnerThreadId != _ownerThreadId || !IsInRoot(first) || !IsInRoot(second)) return true;
        bool Affected(TabView? owner) => owner is not null && (ReferenceEquals(owner, first) || ReferenceEquals(owner, second));
        if (Affected(_activeTabHeaderGesture?.Owner) || Affected(_activeTabHeaderStripCapture?.Owner) || Affected(_tabReorderPress?.Owner))
            return true;
        if (_activeListViewHeaderClickCapture is { } headerClick &&
            (headerClick.Admission.View.IsDisposed || IsWithin(first, headerClick.Admission.View) || IsWithin(second, headerClick.Admission.View)) ||
            _activeListViewResizeCapture is { } resize &&
            (resize.View.IsDisposed || IsWithin(first, resize.View) || IsWithin(second, resize.View)) ||
            _dragDrop?.HasInputOperation == true) return true;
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
            !tabs.HasDetachingSubtree() && tabs.IsEnabled && tabs.OwnerThreadId == _ownerThreadId &&
            IsInRoot(tabs) && _elements.Contains(tabs, ReferenceEqualityComparer.Instance) &&
            !HasDisabledControlAncestor(tabs);
        return Eligible(first) && Eligible(second) && UiNode.ShareAttachedInstanceScope(first, second);
    }

    internal void RetireTabViewDockLink(TabViewDockLink link, TabView first, TabView? second)
    {
        if (_disposed) return;
        VerifyOwnerThread();
        TabView? targetAtEntry = _tabTransferTarget;
        bool targetUsesRetiredLink = ReferenceEquals(_tabTransferTargetLink, link);
        bool Affected(TabView? owner) => owner is not null &&
            (ReferenceEquals(owner, first) || second is not null && ReferenceEquals(owner, second));
        if (Affected(_activeTabHeaderGesture?.Owner) || Affected(_activeTabHeaderStripCapture?.Owner) ||
            Affected(_tabReorderPress?.Owner))
            CancelInput();
        if (targetUsesRetiredLink && ReferenceEquals(_tabTransferTarget, targetAtEntry) &&
            ReferenceEquals(_tabTransferTargetLink, link)) SetTabTransferTarget(null);
    }

    private static bool IsWithin(UiNode ancestor, UiNode node)
    {
        for (UiNode? current = node; current is not null; current = current.Parent)
            if (ReferenceEquals(current, ancestor)) return true;
        return false;
    }

    private bool TryRepairRemovedTabPageFocus(bool afterLayout)
    {
        TabPageRemovalFocusReceipt? receipt = _tabPageRemovalFocusReceipt;
        if (receipt is null) return false;
        if (receipt.TransitionInProgress)
            return !_disposed && !receipt.Owner.IsDisposed && !receipt.Root.IsDisposed && ReferenceEquals(receipt.Root, _root);
        bool BaseAuthority() => !_disposed && ReferenceEquals(_tabPageRemovalFocusReceipt, receipt) &&
            !receipt.Owner.IsDisposed && !receipt.Root.IsDisposed && ReferenceEquals(receipt.Root, _root) &&
            receipt.Owner.OwnerThreadId == _ownerThreadId && receipt.Owner.AttachmentVersion == receipt.OwnerAttachment &&
            receipt.Root.AttachmentVersion == receipt.RootAttachment && IsInRoot(receipt.Owner) &&
            _keyboardFocusRevision == receipt.FocusRevision && _inputRevision == receipt.InputRevision &&
            (int)_inputOwner == receipt.InputOwner && _interactionGeneration == receipt.InteractionGeneration &&
            ReferenceEquals(_focusedControl, receipt.PriorFocus) &&
            (ReferenceEquals(receipt.PriorFocus, receipt.Header) || ReferenceEquals(receipt.PriorFocus, receipt.CloseButton) || !receipt.PriorFocus.IsDisposed);
        if (receipt.Owner.IsPageMutationInProgress)
        {
            if (!BaseAuthority()) { _tabPageRemovalFocusReceipt = null; return false; }
            return true;
        }
        bool Current() => !_disposed && _tabPageRemovalFocusReceipt?.Identity == receipt.Identity &&
            !receipt.Owner.IsDisposed && !receipt.Root.IsDisposed && ReferenceEquals(receipt.Root, _root) &&
            receipt.Owner.OwnerThreadId == _ownerThreadId && receipt.Owner.AttachmentVersion == receipt.OwnerAttachment &&
            receipt.Root.AttachmentVersion == receipt.RootAttachment && IsInRoot(receipt.Owner) &&
            receipt.Owner.SelectionRevision == receipt.SelectionRevision && receipt.Owner.StructureRevision == receipt.StructureRevision &&
            receipt.Page.AttachmentVersion == unchecked(receipt.PageAttachment + 1) && !receipt.Page.IsDisposed && receipt.Page.Parent is null &&
            receipt.Header.AttachmentVersion == unchecked(receipt.HeaderAttachment + 1) &&
            (receipt.Header.IsDisposed || receipt.Header.Parent is null) &&
            receipt.CloseButton.AttachmentVersion == unchecked(receipt.CloseButtonAttachment + 1) &&
            (receipt.CloseButton.IsDisposed || receipt.CloseButton.Parent is null) &&
            _keyboardFocusRevision == receipt.FocusRevision && _inputRevision == receipt.InputRevision &&
            (int)_inputOwner == receipt.InputOwner && _interactionGeneration == receipt.InteractionGeneration &&
            ReferenceEquals(_focusedControl, receipt.PriorFocus) &&
            (ReferenceEquals(receipt.PriorFocus, receipt.Header) || ReferenceEquals(receipt.PriorFocus, receipt.CloseButton) ? receipt.PriorFocus.IsDisposed :
                !receipt.PriorFocus.IsDisposed && receipt.PriorFocus.OwnerThreadId is null &&
                receipt.PriorFocus.AttachmentVersion == unchecked(receipt.PriorFocusAttachment + 1));
        if (!Current()) { _tabPageRemovalFocusReceipt = null; return false; }
        if (!afterLayout) return true;
        int targetIndex = receipt.Owner.SelectedIndex;
        Button? selectedHeader = targetIndex >= 0 ? receipt.Owner.Headers[targetIndex] : null;
        Button? target = selectedHeader is not null && IsInRoot(selectedHeader) && HasPlacement(selectedHeader) && IsEnabled(selectedHeader)
            ? selectedHeader : null;
        long selectedHeaderAttachment = selectedHeader?.AttachmentVersion ?? 0;
        _tabPageRemovalFocusReceipt = receipt with { TransitionInProgress = true };
        bool FocusAuthority() => !_disposed && _tabPageRemovalFocusReceipt?.Identity == receipt.Identity &&
            !receipt.Owner.IsDisposed && !receipt.Root.IsDisposed && ReferenceEquals(receipt.Root, _root) &&
            receipt.Owner.OwnerThreadId == _ownerThreadId && receipt.Owner.AttachmentVersion == receipt.OwnerAttachment &&
            receipt.Root.AttachmentVersion == receipt.RootAttachment && IsInRoot(receipt.Owner) &&
            receipt.Owner.SelectionRevision == receipt.SelectionRevision && receipt.Owner.StructureRevision == receipt.StructureRevision &&
            receipt.Owner.SelectedIndex == targetIndex && !receipt.Page.IsDisposed &&
            receipt.Page.AttachmentVersion == unchecked(receipt.PageAttachment + 1) && receipt.Page.Parent is null &&
            receipt.Header.AttachmentVersion == unchecked(receipt.HeaderAttachment + 1) &&
            (receipt.Header.IsDisposed || receipt.Header.Parent is null) &&
            receipt.CloseButton.AttachmentVersion == unchecked(receipt.CloseButtonAttachment + 1) &&
            (receipt.CloseButton.IsDisposed || receipt.CloseButton.Parent is null) &&
            (selectedHeader is null ? targetIndex == -1 && receipt.Owner.PageCount == 0 :
                receipt.Owner.PageCount > targetIndex && ReferenceEquals(receipt.Owner.Headers[targetIndex], selectedHeader) &&
                !selectedHeader.IsDisposed && selectedHeader.AttachmentVersion == selectedHeaderAttachment &&
                (target is null || ReferenceEquals(target, selectedHeader) && IsInRoot(target) && HasPlacement(target) && IsEnabled(target)));
        try { SetFocusedControl(target, NumericFocusDisposition.Cancel, targetAuthority: FocusAuthority); }
        finally
        {
            if (_tabPageRemovalFocusReceipt?.Identity == receipt.Identity) _tabPageRemovalFocusReceipt = null;
        }
        return true;
    }

    private bool IsCurrentTabHeaderSelectionRequest(TabView.HeaderSelectionRequest request)
    {
        if (!IsCurrentTabHeaderSelectionRequestStructure(request)) return false;
        if (_tabHeaderSelectionRepairReceipt is { TransitionInProgress: true } repairing &&
            IsSameTabHeaderSelectionRequest(repairing.Request, request)) return false;
        if (ReferenceEquals(_focusedControl, request.PriorFocus) &&
            _keyboardFocusRevision == request.KeyboardFocusRevision && _keyboardFocused == request.KeyboardFocused &&
            _inputRevision == request.InputRevision && (int)_inputOwner == request.InputOwner &&
            _interactionGeneration == request.InteractionGeneration) return true;
        return _tabHeaderSelectionRepairReceipt is { Complete: true } receipt &&
            IsSameTabHeaderSelectionRequest(receipt.Request, request) && IsCurrentTabHeaderSelectionRepairReceipt(receipt);
    }

    internal bool IsCurrentTabHeaderRevealRequest(TabView.HeaderSelectionRequest request) =>
        request.Intent == TabView.HeaderRevealIntent.RevealOnly && IsCurrentTabHeaderSelectionRequest(request);

    private static bool IsSameTabHeaderSelectionRequest(TabView.HeaderSelectionRequest original,
        TabView.HeaderSelectionRequest current) =>
        ReferenceEquals(original.Owner, current.Owner) && original.Identity == current.Identity &&
        ReferenceEquals(original.Header, current.Header) && original.Index == current.Index &&
        original.SelectionRevision == current.SelectionRevision && original.OwnerAttachment == current.OwnerAttachment &&
        original.HeaderAttachment == current.HeaderAttachment && ReferenceEquals(original.Coordinator, current.Coordinator) &&
        ReferenceEquals(original.Root, current.Root) && original.RootAttachment == current.RootAttachment &&
        ReferenceEquals(original.Ancestry, current.Ancestry) && ReferenceEquals(original.PriorFocus, current.PriorFocus) &&
        original.PriorFocusAttachment == current.PriorFocusAttachment && original.KeyboardFocusRevision == current.KeyboardFocusRevision &&
        original.KeyboardFocused == current.KeyboardFocused && original.InputRevision == current.InputRevision &&
        original.InputOwner == current.InputOwner && original.InteractionGeneration == current.InteractionGeneration &&
        original.Intent == current.Intent;

    private bool IsCurrentTabHeaderSelectionRequestStructure(TabView.HeaderSelectionRequest request) =>
        !_disposed && ReferenceEquals(request.Coordinator, this) && ReferenceEquals(request.Root, _root) &&
        request.Owner.IsDisposed == false && request.Header.IsDisposed == false && request.Root.IsDisposed == false &&
        request.Owner.OwnerThreadId.HasValue && request.Header.IsAttached && request.Root.OwnerThreadId == _ownerThreadId &&
        request.Owner.OwnerThreadId == _ownerThreadId && request.Header.OwnerThreadId == _ownerThreadId &&
        !request.Owner.HasDetachingSubtree() && !request.Header.HasDetachingSubtree() && !request.Root.HasDetachingSubtree() &&
        request.Root.AttachmentVersion == request.RootAttachment && request.Owner.AttachmentVersion == request.OwnerAttachment &&
        request.Header.AttachmentVersion == request.HeaderAttachment && IsInRoot(request.Owner) &&
        _elements.Contains(request.Owner, ReferenceEqualityComparer.Instance) &&
        request.Owner.IsHeaderSelectionRequestCurrent(request.Identity) && request.Owner.SelectedIndex == request.Index &&
        request.Owner.SelectionRevision == request.SelectionRevision &&
        TryGetTabHeaderOwner(request.Header, out TabView? currentOwner, out int currentIndex) &&
        ReferenceEquals(currentOwner, request.Owner) && currentIndex == request.Index &&
        IsTypeAheadAncestryCurrent(request.Ancestry) && request.Ancestry.All(stamp => !stamp.Element.HasDetachingSubtree()) &&
        TypeAheadAncestorsEligible(request.Owner) && TypeAheadAncestorsEligible(request.Header) &&
        (request.PriorFocus is null || !request.PriorFocus.IsDisposed && request.PriorFocus.IsAttached &&
         request.PriorFocus.AttachmentVersion == request.PriorFocusAttachment);

    private bool IsCurrentTabHeaderSelectionRepairReceipt(TabHeaderSelectionRepairReceipt receipt) =>
        receipt.Complete && IsCurrentTabHeaderSelectionRequestStructure(receipt.Request) &&
        !receipt.TransitionInProgress &&
        ReferenceEquals(_tabHeaderSelectionRepairReceipt, receipt) &&
        ReferenceEquals(_focusedControl, receipt.FocusedControl) &&
        (receipt.FocusedControl is null || !receipt.FocusedControl.IsDisposed && receipt.FocusedControl.IsAttached &&
         receipt.FocusedControl.AttachmentVersion == receipt.FocusedAttachment) &&
        _keyboardFocusRevision == receipt.FocusRevision && _keyboardFocused == receipt.KeyboardFocused &&
        _inputRevision == receipt.InputRevision && (int)_inputOwner == receipt.InputOwner &&
        _interactionGeneration == receipt.InteractionGeneration;

    private void PrepareTabHeaderSelectionRepair()
    {
        if (_tabHeaderSelectionRepairReceipt is { } existing)
        {
            if (existing.TransitionInProgress) return;
            if (IsCurrentTabHeaderSelectionRepairBaseline(existing) || IsCurrentTabHeaderSelectionRepairReceipt(existing)) return;
            _tabHeaderSelectionRepairReceipt = null;
        }
        if (_focusedControl is not { } focused || !TryGetHiddenPageOwner(focused, out TabView? hiddenOwner) || hiddenOwner is null)
            return;
        TabView.HeaderSelectionRequest? request = hiddenOwner.PendingHeaderReveal;
        if (request is null || !ReferenceEquals(request.Owner, hiddenOwner) || !ReferenceEquals(request.PriorFocus, focused) ||
            !IsCurrentTabHeaderSelectionRequest(request)) return;
        _tabHeaderSelectionRepairReceipt = new(request, request.InputRevision, request.InputOwner,
            request.InteractionGeneration, request.KeyboardFocusRevision, request.PriorFocus,
            request.PriorFocusAttachment, request.KeyboardFocused, TransitionInProgress: false, Complete: false);
    }

    private bool IsCurrentTabHeaderSelectionRepairBaseline(TabHeaderSelectionRepairReceipt receipt) =>
        !receipt.Complete && !receipt.TransitionInProgress && IsCurrentTabHeaderSelectionRequestStructure(receipt.Request) &&
        ReferenceEquals(_tabHeaderSelectionRepairReceipt, receipt) &&
        receipt.Request.Owner.IsHeaderSelectionRequestCurrent(receipt.Request.Identity) &&
        ReferenceEquals(receipt.Request.PriorFocus, receipt.FocusedControl) &&
        _focusedControl == receipt.FocusedControl && _keyboardFocusRevision == receipt.FocusRevision &&
        _keyboardFocused == receipt.KeyboardFocused && _inputRevision == receipt.InputRevision &&
        (int)_inputOwner == receipt.InputOwner && _interactionGeneration == receipt.InteractionGeneration &&
        receipt.FocusedAttachment == receipt.Request.PriorFocusAttachment;

    private bool CancelInputForTabHeaderSelectionRepair()
    {
        TabHeaderSelectionRepairReceipt? receipt = _tabHeaderSelectionRepairReceipt;
        if (receipt is { TransitionInProgress: true }) return false;
        if (receipt is null || !IsCurrentTabHeaderSelectionRepairBaseline(receipt))
        {
            if (receipt is not null && ReferenceEquals(_tabHeaderSelectionRepairReceipt, receipt))
                _tabHeaderSelectionRepairReceipt = null;
            CancelInput(reconciliation: true);
            return !_disposed;
        }
        var expected = receipt with
        {
            InputRevision = unchecked(receipt.InputRevision + 1),
            InputOwner = (int)InputOwner.None,
            InteractionGeneration = unchecked(receipt.InteractionGeneration + (receipt.InputOwner == (int)InputOwner.None ? 0 : 1)),
            TransitionInProgress = true
        };
        _tabHeaderSelectionRepairReceipt = expected;
        try
        {
            CancelInput(reconciliation: true);
            if (ReferenceEquals(_tabHeaderSelectionRepairReceipt, expected) && IsCurrentTabHeaderSelectionRepairState(expected))
            {
                var settled = expected with { TransitionInProgress = false };
                _tabHeaderSelectionRepairReceipt = settled;
                return IsCurrentTabHeaderSelectionRepairBaseline(settled);
            }
            return false;
        }
        finally
        {
            if (ReferenceEquals(_tabHeaderSelectionRepairReceipt, expected)) _tabHeaderSelectionRepairReceipt = null;
        }
    }

    private bool CompleteTabHeaderSelectionFocusRepair(TabHeaderSelectionRepairReceipt receipt)
    {
        if (receipt.TransitionInProgress) return false;
        if (!IsCurrentTabHeaderSelectionRepairBaseline(receipt)) return false;
        TabView.HeaderSelectionRequest request = receipt.Request;
        Button header = request.Header;
        if (header.IsDisposed || !header.IsAttached || header.AttachmentVersion != request.HeaderAttachment ||
            !IsInRoot(header) || !_controls.Contains(header, ReferenceEqualityComparer.Instance) ||
            !IsEnabled(header) || !HasPlacement(header) || TryGetHiddenPageOwner(header, out _)) return false;
        var expected = receipt with
        {
            InputRevision = unchecked(receipt.InputRevision + 1),
            FocusRevision = unchecked(receipt.FocusRevision + 1),
            FocusedControl = header,
            FocusedAttachment = request.HeaderAttachment,
            InputOwner = (int)InputOwner.None,
            TransitionInProgress = true,
            Complete = false
        };
        _tabHeaderSelectionRepairReceipt = expected;
        bool TargetAuthorityCurrent() => ReferenceEquals(_tabHeaderSelectionRepairReceipt, expected) &&
            expected.TransitionInProgress && IsCurrentTabHeaderSelectionRequestStructure(request) &&
            request.Owner.IsHeaderSelectionRequestCurrent(request.Identity);
        try
        {
            bool focused = SetFocusedControl(header, NumericFocusDisposition.Cancel, targetAuthority: TargetAuthorityCurrent);
            if (!focused || !ReferenceEquals(_tabHeaderSelectionRepairReceipt, expected) ||
                !IsCurrentTabHeaderSelectionRepairState(expected) || !IsCurrentTabHeaderSelectionRequestStructure(request)) return false;
            var completed = expected with { TransitionInProgress = false, Complete = true };
            if (!ReferenceEquals(_tabHeaderSelectionRepairReceipt, expected) ||
                !ReferenceEquals(_focusedControl, header) || _inputRevision != completed.InputRevision ||
                _keyboardFocusRevision != completed.FocusRevision || _interactionGeneration != completed.InteractionGeneration) return false;
            _tabHeaderSelectionRepairReceipt = completed;
            return IsCurrentTabHeaderSelectionRepairReceipt(completed);
        }
        finally
        {
            if (ReferenceEquals(_tabHeaderSelectionRepairReceipt, expected)) _tabHeaderSelectionRepairReceipt = null;
        }
    }

    private bool IsCurrentTabHeaderSelectionRepairState(TabHeaderSelectionRepairReceipt receipt) =>
        IsCurrentTabHeaderSelectionRequestStructure(receipt.Request) && ReferenceEquals(_tabHeaderSelectionRepairReceipt, receipt) &&
        ReferenceEquals(_focusedControl, receipt.FocusedControl) &&
        (receipt.FocusedControl is null || !receipt.FocusedControl.IsDisposed && receipt.FocusedControl.IsAttached &&
         receipt.FocusedControl.AttachmentVersion == receipt.FocusedAttachment) &&
        _keyboardFocusRevision == receipt.FocusRevision && _keyboardFocused == receipt.KeyboardFocused &&
        _inputRevision == receipt.InputRevision && (int)_inputOwner == receipt.InputOwner &&
        _interactionGeneration == receipt.InteractionGeneration;

    private void ClearTabHeaderSelectionRepair(TabView owner, long identity)
    {
        if (_tabHeaderSelectionRepairReceipt is { } receipt && ReferenceEquals(receipt.Request.Owner, owner) &&
            receipt.Request.Identity == identity) _tabHeaderSelectionRepairReceipt = null;
    }

    private bool TryGetHeaderStripScrollWidth(TabView owner, Button button, out bool forward, out double width)
    {
        forward = ReferenceEquals(button, owner.NextHeaderButton);
        width = 0;
        if (!forward && !ReferenceEquals(button, owner.PreviousHeaderButton) ||
            !owner.OwnsHeaderStripButton(button) || !HasPlacement(button) ||
            !_usesBlockLayout || _updating || _modelDirty || _stateChanged || _completedBlockLayout is not { } layout ||
            owner.HeaderViewport is not { } viewport || !owner.TryGetHeaderViewport(viewport, out _) ||
            !layout.TryGetScrollState(viewport, out var scroll) || scroll.ModeX != OverflowMode.Auto ||
            !layout.TryGetDisplayBounds(viewport, out LayoutBox box) || !layout.TryGetClip(viewport, out LogicalBounds viewportClip) ||
            !layout.TryGetDisplayBounds(button, out LayoutBox buttonBox) || !layout.TryGetClip(button, out LogicalBounds buttonClip) ||
            !double.IsFinite(box.ContentBox.X) || !double.IsFinite(box.ContentBox.Y) ||
            !double.IsFinite(box.ContentBox.Width) || box.ContentBox.Width <= 0 ||
            !double.IsFinite(box.ContentBox.Height) || box.ContentBox.Height <= 0 ||
            !double.IsFinite(box.ContentBox.Right) || !double.IsFinite(box.ContentBox.Bottom) ||
            !double.IsFinite(viewportClip.X) || !double.IsFinite(viewportClip.Y) ||
            !double.IsFinite(viewportClip.Width) || viewportClip.Width <= 0 ||
            !double.IsFinite(viewportClip.Height) || viewportClip.Height <= 0 ||
            !double.IsFinite(viewportClip.Right) || !double.IsFinite(viewportClip.Bottom) ||
            !double.IsFinite(buttonBox.BorderBox.X) || !double.IsFinite(buttonBox.BorderBox.Y) ||
            !double.IsFinite(buttonBox.BorderBox.Width) || buttonBox.BorderBox.Width <= 0 ||
            !double.IsFinite(buttonBox.BorderBox.Height) || buttonBox.BorderBox.Height <= 0 ||
            !double.IsFinite(buttonBox.BorderBox.Right) || !double.IsFinite(buttonBox.BorderBox.Bottom) ||
            !double.IsFinite(buttonClip.X) || !double.IsFinite(buttonClip.Y) ||
            !double.IsFinite(buttonClip.Width) || buttonClip.Width <= 0 ||
            !double.IsFinite(buttonClip.Height) || buttonClip.Height <= 0 ||
            !double.IsFinite(buttonClip.Right) || !double.IsFinite(buttonClip.Bottom) ||
            !double.IsFinite(scroll.Width) || scroll.Width <= 0 || !double.IsFinite(scroll.ExtentX) || scroll.ExtentX < 0 ||
            !double.IsFinite(scroll.OffsetX) || !double.IsFinite(scroll.ExtentY) || !double.IsFinite(scroll.Height) ||
            !double.IsFinite(scroll.OffsetY)) return false;
        double maximum = Math.Max(0, scroll.ExtentX - scroll.Width);
        if (scroll.OffsetX < 0 || scroll.OffsetX > maximum ||
            IntersectBounds(box.ContentBox, viewportClip).Width <= 0 || IntersectBounds(box.ContentBox, viewportClip).Height <= 0 ||
            IntersectBounds(buttonBox.BorderBox, buttonClip).Width <= 0 || IntersectBounds(buttonBox.BorderBox, buttonClip).Height <= 0) return false;
        if (forward ? scroll.OffsetX >= maximum : scroll.OffsetX <= 0) return false;
        width = box.ContentBox.Width;
        return true;
    }

    private bool IsCurrentTabHeaderStripAdmission(TabHeaderStripAdmission admission, Control? hit) =>
        !_disposed && ReferenceEquals(hit, admission.Button) && !admission.Owner.IsDisposed && !admission.Button.IsDisposed &&
        !admission.Viewport.IsDisposed && admission.Owner.OwnerThreadId == _ownerThreadId && admission.Button.IsAttached &&
        admission.Viewport.OwnerThreadId == _ownerThreadId && !admission.Owner.HasDetachingSubtree() &&
        !admission.Button.HasDetachingSubtree() && !admission.Viewport.HasDetachingSubtree() &&
        admission.Owner.AttachmentVersion == admission.OwnerAttachment && admission.Button.AttachmentVersion == admission.ButtonAttachment &&
        admission.Viewport.AttachmentVersion == admission.ViewportAttachment && IsInRoot(admission.Owner) &&
        _elements.Contains(admission.Owner, ReferenceEqualityComparer.Instance) &&
        _controls.Contains(admission.Button, ReferenceEqualityComparer.Instance) &&
        admission.Owner.SelectedIndex == admission.SelectedIndex && admission.Owner.SelectionRevision == admission.SelectionRevision &&
        admission.Owner.OwnsHeaderStripButton(admission.Button) && admission.Owner.TryGetHeaderViewport(admission.Viewport, out _) &&
        IsTypeAheadAncestryCurrent(admission.Ancestry) && admission.Ancestry.All(stamp => !stamp.Element.HasDetachingSubtree()) &&
        ReferenceEquals(_focusedControl, admission.PriorFocus) &&
        (admission.PriorFocus is null || !admission.PriorFocus.IsDisposed && admission.PriorFocus.IsAttached &&
            admission.PriorFocus.AttachmentVersion == admission.PriorFocusAttachment) &&
        _keyboardFocusRevision == admission.FocusRevision && _keyboardFocused == admission.KeyboardFocused &&
        _inputRevision == admission.InputRevision && _interactionGeneration == admission.InteractionGeneration &&
        _inputOwner == InputOwner.None;

    private bool IsTabHeaderStripButtonInputEligible(Button button, TabView owner)
    {
        if (button.IsDisposed || !button.IsAttached || button.HasDetachingSubtree() || !button.IsEnabled ||
            owner.IsDisposed || owner.OwnerThreadId != _ownerThreadId || owner.HasDetachingSubtree() ||
            !IsInRoot(owner) || !_elements.Contains(owner, ReferenceEqualityComparer.Instance) ||
            !_controls.Contains(button, ReferenceEqualityComparer.Instance) || !owner.IsEnabled ||
            !owner.OwnsHeaderStripButton(button) || TryGetHiddenPageOwner(owner, out _)) return false;
        TypeAheadAncestorStamp[] ancestry = CaptureTypeAheadAncestry(button);
        return IsTypeAheadAncestryCurrent(ancestry) && ancestry.All(stamp => !stamp.Element.HasDetachingSubtree());
    }

    private bool BeginTabHeaderStripCapture(TabHeaderStripAdmission admission, bool forward, double width,
        DisableRevisionStamp? disableStamp)
    {
        TabView owner = admission.Owner;
        Button button = admission.Button;
        if (_disposed || _inputOwner != InputOwner.None || _activeControl is not null || _activeButton is not null ||
            disableStamp?.IsCurrent != true || !IsCurrentTabHeaderStripAdmission(admission, button) ||
            !IsTabHeaderStripButtonInputEligible(button, owner)) return true;
        var capture = new TabHeaderStripCapture(owner, button, admission.Viewport, admission.Ancestry,
            admission.OwnerAttachment, admission.ButtonAttachment, admission.ViewportAttachment,
            admission.SelectedIndex, admission.SelectionRevision, admission.PriorFocus,
            admission.PriorFocusAttachment, admission.FocusRevision, admission.InputRevision,
            unchecked(admission.InteractionGeneration + 1), forward, width);
        if (!TryGetHeaderStripScrollWidth(owner, button, out bool currentDirection, out double currentWidth) ||
            currentDirection != forward || currentWidth != width) return true;
        _activeDisableRevisionStamp = disableStamp;
        _activeControl = button; _activeButton = button; _activeAttachmentVersion = admission.ButtonAttachment;
        _activeTabHeaderStripCapture = capture;
        SetInputOwner(InputOwner.Mouse);
        if (!IsCurrentTabHeaderStripCapture(capture)) { CancelInput(reconciliation: true); return true; }
        if (!SetActivePathForCombo(button, () => IsCurrentTabHeaderStripCapture(capture)))
        { if (ReferenceEquals(_activeTabHeaderStripCapture, capture)) CancelInput(reconciliation: true); return true; }
        if (!IsCurrentTabHeaderStripCapture(capture)) { if (ReferenceEquals(_activeTabHeaderStripCapture, capture)) CancelInput(reconciliation: true); return true; }
        button.Press();
        if (!IsCurrentTabHeaderStripCapture(capture) && ReferenceEquals(_activeTabHeaderStripCapture, capture)) CancelInput(reconciliation: true);
        return true;
    }

    private bool IsCurrentTabHeaderStripCapture(TabHeaderStripCapture capture) => !_disposed &&
        ReferenceEquals(_activeTabHeaderStripCapture, capture) && _inputOwner == InputOwner.Mouse &&
        ReferenceEquals(_activeControl, capture.Button) && ReferenceEquals(_activeButton, capture.Button) &&
        !capture.Owner.IsDisposed && !capture.Button.IsDisposed && !capture.Viewport.IsDisposed &&
        capture.Owner.OwnerThreadId == _ownerThreadId && capture.Button.IsAttached && capture.Viewport.OwnerThreadId == _ownerThreadId &&
        !capture.Owner.HasDetachingSubtree() && !capture.Button.HasDetachingSubtree() && !capture.Viewport.HasDetachingSubtree() &&
        capture.Owner.AttachmentVersion == capture.OwnerAttachment && capture.Button.AttachmentVersion == capture.ButtonAttachment &&
        capture.Viewport.AttachmentVersion == capture.ViewportAttachment && IsInRoot(capture.Owner) &&
        _elements.Contains(capture.Owner, ReferenceEqualityComparer.Instance) &&
        _controls.Contains(capture.Button, ReferenceEqualityComparer.Instance) &&
        capture.Owner.OwnsHeaderStripButton(capture.Button) && capture.Owner.TryGetHeaderViewport(capture.Viewport, out _) &&
        capture.Owner.SelectedIndex == capture.SelectedIndex && capture.Owner.SelectionRevision == capture.SelectionRevision &&
        TypeAheadAncestorsEligible(capture.Owner) && IsTypeAheadAncestryCurrent(capture.Ancestry) &&
        capture.Ancestry.All(stamp => !stamp.Element.HasDetachingSubtree()) &&
        ReferenceEquals(_focusedControl, capture.PriorFocus) &&
        (capture.PriorFocus is null || !capture.PriorFocus.IsDisposed && capture.PriorFocus.IsAttached &&
            capture.PriorFocus.AttachmentVersion == capture.PriorFocusAttachment) &&
        _keyboardFocusRevision == capture.FocusRevision && _inputRevision == capture.InputRevision &&
        _interactionGeneration == capture.InteractionGeneration && _activeDisableRevisionStamp?.IsCurrent == true;

    private void ReleaseTabHeaderStripCapture(TabHeaderStripCapture capture, double x, double y)
    {
        if (!IsCurrentTabHeaderStripCapture(capture)) { if (ReferenceEquals(_activeTabHeaderStripCapture, capture)) CancelInput(reconciliation: true); return; }
        bool activate = IsPlacementHit(capture.Button, x, y);
        if (activate) capture.Owner.RetireHeaderSelectionRequest();
        long expectedRequestIdentity = capture.Owner.SelectionRequestIdentity;
        capture.Button.Release(activate: false);
        if (!IsCurrentTabHeaderStripCapture(capture) || capture.Owner.SelectionRequestIdentity != expectedRequestIdentity)
        { if (ReferenceEquals(_activeTabHeaderStripCapture, capture)) CancelInput(reconciliation: true); return; }
        EnsureCurrent();
        if (!IsCurrentTabHeaderStripCapture(capture) || capture.Owner.SelectionRequestIdentity != expectedRequestIdentity ||
            !TryGetHeaderStripScrollWidth(capture.Owner, capture.Button, out bool forward, out double width) ||
            forward != capture.Forward || width != capture.ViewportWidth || !IsPlacementHit(capture.Button, x, y))
        { if (ReferenceEquals(_activeTabHeaderStripCapture, capture)) CancelInput(reconciliation: true); return; }
        _activeTabHeaderStripCapture = null;
        _activeButton = null; _activeTabHeaderGesture = null;
        _activeDatePickerCapture = null;
        _activeControl = null; _activeAttachmentVersion = 0;
        SetInputOwner(InputOwner.None);
        long expectedInteraction = unchecked(capture.InteractionGeneration + 1);
        bool ReleaseContinuationCurrent() => !_disposed && _inputOwner == InputOwner.None && _activeControl is null &&
            _activeButton is null && _activeTabHeaderStripCapture is null && _interactionGeneration == expectedInteraction &&
            _inputRevision == capture.InputRevision && _keyboardFocusRevision == capture.FocusRevision &&
            ReferenceEquals(_focusedControl, capture.PriorFocus) && capture.Owner.SelectionRequestIdentity == expectedRequestIdentity &&
            !capture.Owner.IsDisposed && capture.Owner.AttachmentVersion == capture.OwnerAttachment &&
            !capture.Button.IsDisposed && capture.Button.AttachmentVersion == capture.ButtonAttachment &&
            !capture.Viewport.IsDisposed && capture.Viewport.AttachmentVersion == capture.ViewportAttachment &&
            capture.Owner.SelectedIndex == capture.SelectedIndex && capture.Owner.SelectionRevision == capture.SelectionRevision;
        if (!SetActivePathForCombo(null, ReleaseContinuationCurrent) || !ReleaseContinuationCurrent()) return;
        try { EnsureCurrent(); }
        catch (ObjectDisposedException) when (_disposed) { return; }
        if (!activate || !ReleaseContinuationCurrent() ||
            _keyboardFocusRevision != capture.FocusRevision || _inputRevision != capture.InputRevision ||
            !ReferenceEquals(_focusedControl, capture.PriorFocus) || _activeControl is not null || _activeButton is not null ||
            capture.Owner.IsDisposed || capture.Owner.AttachmentVersion != capture.OwnerAttachment ||
            capture.Button.IsDisposed || capture.Button.AttachmentVersion != capture.ButtonAttachment ||
            capture.Viewport.IsDisposed || capture.Viewport.AttachmentVersion != capture.ViewportAttachment ||
            capture.Owner.SelectedIndex != capture.SelectedIndex || capture.Owner.SelectionRevision != capture.SelectionRevision ||
            capture.Owner.SelectionRequestIdentity != expectedRequestIdentity ||
            !capture.Owner.OwnsHeaderStripButton(capture.Button) || !IsTypeAheadAncestryCurrent(capture.Ancestry) ||
            !IsInRoot(capture.Owner) || !_elements.Contains(capture.Owner, ReferenceEqualityComparer.Instance) ||
            !_controls.Contains(capture.Button, ReferenceEqualityComparer.Instance) ||
            !TryGetHeaderStripScrollWidth(capture.Owner, capture.Button, out bool currentDirection, out double currentWidth) ||
            currentDirection != capture.Forward || currentWidth != capture.ViewportWidth ||
            !IsTabHeaderStripButtonInputEligible(capture.Button, capture.Owner) ||
            !capture.Owner.ScrollHeaderStrip(capture.Button, capture.Forward, capture.ViewportWidth)) return;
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

    private TabHeaderGesture? CaptureTabHeaderGesture(Button header)
    {
        if (TryGetTabHeaderOwner(header, out TabView? owner, out _ ) && owner is not null)
            return new TabHeaderGesture(owner, header, owner.AttachmentVersion, header.AttachmentVersion, owner.StructureRevision,
                owner.CloseVisibilityGeneration, IsCloseButton: false);
        if (TabView.TryGetCloseButtonOwner(header, out owner, out _))
            return new TabHeaderGesture(owner, header, owner.AttachmentVersion, header.AttachmentVersion, owner.StructureRevision,
                owner.CloseVisibilityGeneration, IsCloseButton: true);
        return null;
    }

    private bool TryCreateTabReorderPress(Button header, double x, double y, out TabReorderPress? press)
    {
        press = null;
        if (!TabView.TryGetOwnedHeaderIndex(header, out TabView owner, out int index)) return false;
        bool localReorderAllowed = owner.AllowReordering;
        TabViewDockLink? transferLink = null;
        TabView? transferPeer = null;
        if (owner.DockLink is { } candidateLink && owner.LinkedTransferPeer is { } candidatePeer &&
            ReferenceEquals(candidatePeer.DockLink, candidateLink) && owner.IsLinkedTransferPairAttached(candidatePeer) &&
            AreTabViewDockEndpointsEligible(owner, candidatePeer) && TypeAheadAncestorsEligible(owner) &&
            TypeAheadAncestorsEligible(candidatePeer))
        {
            transferLink = candidateLink;
            transferPeer = candidatePeer;
        }
        if ((!localReorderAllowed && transferLink is null) ||
            !owner.IsEnabled || HasDisabledControlAncestor(owner) || !IsVisible(header) || _completedBlockLayout is not { } layout ||
            !layout.TryGetDisplayBounds(header, out LayoutBox titleBox) || !layout.TryGetClip(header, out LogicalBounds titleClip) ||
            owner.HeaderViewport is not { } viewport || !layout.TryGetDisplayBounds(viewport, out LayoutBox viewportBox)) return false;
        LogicalBounds visible = IntersectBounds(titleBox.BorderBox, titleClip);
        visible = IntersectBounds(visible, viewportBox.BorderBox);
        if (_hasHostViewport) visible = IntersectBounds(visible, _viewport);
        if (!HasPositiveFiniteBounds(visible) || !visible.Contains(x, y) || !ReferenceEquals(HitTest(x, y), header)) return false;
        press = new(owner, header, index, x, y, owner.AttachmentVersion, header.AttachmentVersion,
            owner.StructureRevision, owner.CloseVisibilityGeneration, owner.AllowReorderingGeneration,
            viewport.ScrollOffsetXForLayout, _interactionGeneration,
            CaptureUiElementDisableRevisionStamp(owner), CaptureDisableRevisionStamp(header),
            localReorderAllowed, transferLink, transferPeer);
        return true;
    }

    private bool IsCurrentTabReorderPress(TabReorderPress press)
    {
        bool localReorderStillEligible = press.LocalReorderAllowed && press.Owner.AllowReordering;
        bool transferStillEligible = press.Link is { } link && press.TransferPeer is { } peer &&
            ReferenceEquals(press.Owner.DockLink, link) && ReferenceEquals(press.Owner.LinkedTransferPeer, peer) &&
            ReferenceEquals(peer.DockLink, link) && press.Owner.IsLinkedTransferPairAttached(peer) &&
            AreTabViewDockEndpointsEligible(press.Owner, peer) && TypeAheadAncestorsEligible(press.Owner) &&
            TypeAheadAncestorsEligible(peer);
        bool operationStillEligible = localReorderStillEligible || transferStillEligible;
        if (_disposed || !ReferenceEquals(_tabReorderPress, press) || press.Owner.IsDisposed || press.Header.IsDisposed ||
            !operationStillEligible || press.Owner.AttachmentVersion != press.OwnerAttachment ||
            press.Header.AttachmentVersion != press.HeaderAttachment || press.Owner.StructureRevision != press.StructureRevision ||
            press.Owner.CloseVisibilityGeneration != press.CloseVisibilityGeneration ||
            press.Owner.AllowReorderingGeneration != press.AllowReorderingGeneration ||
            !press.Owner.IsEnabled || HasDisabledControlAncestor(press.Owner) || !IsEnabled(press.Header) || !IsVisible(press.Header) || !IsInRoot(press.Owner) ||
            !press.OwnerDisableStamp.IsCurrent || !press.HeaderDisableStamp.IsCurrent ||
            !TabView.TryGetOwnedHeaderIndex(press.Header, out TabView owner, out int index) ||
            !ReferenceEquals(owner, press.Owner) || index != press.SourceIndex ||
            press.Owner.HeaderViewport is not { } viewport || viewport.ScrollOffsetXForLayout != press.ScrollOffset ||
            _completedBlockLayout is not { } layout || !layout.TryGetDisplayBounds(press.Header, out LayoutBox box) ||
            !layout.TryGetClip(press.Header, out LogicalBounds clip) || !layout.TryGetDisplayBounds(viewport, out LayoutBox viewportBox)) return false;
        LogicalBounds visible = IntersectBounds(IntersectBounds(box.BorderBox, clip), viewportBox.BorderBox);
        if (_hasHostViewport) visible = IntersectBounds(visible, _viewport);
        return HasPositiveFiniteBounds(visible);
    }

    private bool IsOriginalTabReorderCapture(TabReorderPress press) => !_disposed &&
        ReferenceEquals(_tabReorderPress, press) && _inputOwner == InputOwner.Mouse &&
        ReferenceEquals(_activeButton, press.Header) && ReferenceEquals(_activeControl, press.Header) &&
        _activeAttachmentVersion == press.HeaderAttachment && _interactionGeneration == press.InteractionGeneration &&
        IsCurrentTabHeaderGesture(_activeTabHeaderGesture) &&
        _activeTabHeaderGesture is { IsCloseButton: false } gesture && ReferenceEquals(gesture.Owner, press.Owner) &&
        ReferenceEquals(gesture.Header, press.Header);

    private void RetireStaleTabReorderPress(TabReorderPress press)
    {
        if (ReferenceEquals(_tabReorderPress, press)) _tabReorderPress = null;
        SetTabTransferTarget(null);
    }

    private bool TryGetVisibleTabTitle(Button header, out TabView owner, out int index, out LogicalBounds visible)
    {
        owner = null!; index = -1; visible = default;
        if (!TabView.TryGetOwnedHeaderIndex(header, out owner, out index) || !owner.AllowReordering ||
            !IsVisible(header) || _completedBlockLayout is not { } layout ||
            !layout.TryGetDisplayBounds(header, out LayoutBox titleBox) || !layout.TryGetClip(header, out LogicalBounds titleClip) ||
            owner.HeaderViewport is not { } viewport || !layout.TryGetDisplayBounds(viewport, out LayoutBox viewportBox)) return false;
        visible = IntersectBounds(IntersectBounds(titleBox.BorderBox, titleClip), viewportBox.BorderBox);
        if (_hasHostViewport) visible = IntersectBounds(visible, _viewport);
        return HasPositiveFiniteBounds(visible);
    }

    private static bool HasPositiveFiniteBounds(LogicalBounds bounds) => double.IsFinite(bounds.X) && double.IsFinite(bounds.Y) &&
        double.IsFinite(bounds.Width) && double.IsFinite(bounds.Height) && bounds.Width > 0 && bounds.Height > 0;

    private bool TryGetTabTransferDropTarget(TabReorderPress press, double x, double y, out TabTransferDrop drop)
    {
        drop = default;
        if (!double.IsFinite(x) || !double.IsFinite(y) || _completedBlockLayout is not { } layout ||
            _hasHostViewport && !_viewport.Contains(x, y) ||
            press.Owner is not { IsDisposed: false } source || press.TransferPeer is not { } target ||
            !ReferenceEquals(source.LinkedTransferPeer, target) ||
            target.HeaderViewport is not { } viewport || target.HeaderStrip is not { } strip ||
            !layout.TryGetDisplayBounds(viewport, out LayoutBox viewportBox) ||
            !layout.TryGetClip(viewport, out LogicalBounds viewportClip) ||
            !layout.TryGetDisplayBounds(strip, out LayoutBox stripBox)) return false;
        LogicalBounds visibleStrip = IntersectBounds(IntersectBounds(stripBox.BorderBox, viewportBox.BorderBox), viewportClip);
        if (_hasHostViewport) visibleStrip = IntersectBounds(visibleStrip, _viewport);
        if (!HasPositiveFiniteBounds(visibleStrip) || !visibleStrip.Contains(x, y)) return false;

        if (press.Link is not { } link || !ReferenceEquals(source.DockLink, link) || !ReferenceEquals(target.DockLink, link) ||
            !source.IsLinkedTransferPairAttached(target) ||
            !TypeAheadAncestorsEligible(source) || !TypeAheadAncestorsEligible(target) ||
            !target.TryGetOwnedHeaderLayoutParts(viewport, out strip, out _, out _, out _, out _, out _) ||
            !source.CanTransferPageTo(target, source.GetPage(press.SourceIndex), out _)) return false;
        Control? hit = HitTest(x, y);
        if (hit is not null && (!IsDescendantOf(hit, strip) || !TypeAheadAncestorsEligible(hit))) return false;
        drop = new(target, target.AttachmentVersion, target.StructureRevision,
            target.SelectionRevision, target.AllowReorderingGeneration, link);
        return true;
    }

    private static bool IsDescendantOf(UiNode node, UiNode ancestor)
    {
        for (UiNode? current = node; current is not null; current = current.Parent)
            if (ReferenceEquals(current, ancestor)) return true;
        return false;
    }

    private void SetTabTransferTarget(TabView? target)
    {
        if (ReferenceEquals(_tabTransferTarget, target)) return;
        _tabTransferTarget = target;
        _tabTransferTargetLink = target?.DockLink;
        _root.NotifyChanged(UiChangeKind.Paint);
    }

    private bool IsCurrentTabTransferTarget(TabView target) => _tabReorderPress is { Dragged: true, Link: { } link, TransferPeer: { } peer } press &&
        ReferenceEquals(target, peer) && ReferenceEquals(target, press.Owner.LinkedTransferPeer) && ReferenceEquals(press.Owner.DockLink, link) &&
        ReferenceEquals(target.DockLink, link) && IsCurrentTabReorderPress(press) &&
        press.Owner.IsLinkedTransferPairAttached(target) && TypeAheadAncestorsEligible(press.Owner) &&
        TypeAheadAncestorsEligible(target) && AreTabViewDockEndpointsEligible(press.Owner, target);

    private void CompleteTabReorderPress(TabReorderPress press, double x, double y)
    {
        bool transferPressCurrentAtEntry = IsOriginalTabReorderCapture(press) && IsCurrentTabReorderPress(press);
        TabView? transferTargetAtEntry = _tabTransferTarget;
        TabViewDockLink? transferTargetLinkAtEntry = _tabTransferTargetLink;
        TabTransferDrop? transferEndpointAtEntry = null;
        if (transferPressCurrentAtEntry && press.Link is { } entryLink && press.TransferPeer is { } entryPeer &&
            !press.Owner.IsDisposed && !entryPeer.IsDisposed &&
            ReferenceEquals(press.Owner.DockLink, entryLink) && ReferenceEquals(entryPeer.DockLink, entryLink) &&
            press.Owner.IsLinkedTransferPairAttached(entryPeer) && AreTabViewDockEndpointsEligible(press.Owner, entryPeer))
            transferEndpointAtEntry = new(entryPeer, entryPeer.AttachmentVersion, entryPeer.StructureRevision,
                entryPeer.SelectionRevision, entryPeer.AllowReorderingGeneration, entryLink);
        Button? dropHeader = null;
        int dropIndex = -1;
        DisableRevisionStamp? dropHeaderDisableStamp = null;
        if (IsOriginalTabReorderCapture(press) && IsCurrentTabReorderPress(press) &&
            double.IsFinite(x) && double.IsFinite(y) &&
            (!_hasHostViewport || _viewport.Contains(x, y)) &&
            HitTest(x, y) is Button target && ReferenceEquals(HitTest(x, y), target) &&
            TryGetVisibleTabTitle(target, out TabView targetOwner, out int targetIndex, out LogicalBounds targetVisible) &&
            ReferenceEquals(targetOwner, press.Owner) && IsEnabled(target) && !HasDisabledControlAncestor(target) &&
            targetVisible.Contains(x, y))
        {
            dropHeader = target;
            dropIndex = targetIndex;
            dropHeaderDisableStamp = CaptureDisableRevisionStamp(target);
        }

        _tabReorderPress = null;
        Button header = press.Header;
        _activeButton = null; _activeTabHeaderGesture = null;
        _activeControl = null; _activeAttachmentVersion = 0;
        _activeDatePickerCapture = null;
        _activeCalendarSnapshot = null;
        ClearActiveButtonToolBar();
        ClearActiveTreeCapture(); ClearActiveListCapture();
        _inputRevision = unchecked(_inputRevision + 1);
        SetInputOwner(InputOwner.None);
        long inputBeforePathRetirement = _inputRevision;
        long interactionBeforePathRetirement = _interactionGeneration;
        SetActivePath(null);
        bool pathRetirementCurrent = !_disposed && _inputRevision == inputBeforePathRetirement &&
            _interactionGeneration == interactionBeforePathRetirement && _inputOwner == InputOwner.None &&
            _activeControl is null && _activeButton is null && _tabReorderPress is null;
        long retiredInputRevision = _inputRevision, retiredInteraction = _interactionGeneration;
        bool RetiredInputStillCurrent() => pathRetirementCurrent && !_disposed && _tabReorderPress is null && _inputOwner == InputOwner.None &&
            _activeControl is null && _activeButton is null && _inputRevision == retiredInputRevision &&
            _interactionGeneration == retiredInteraction;
        if (RetiredInputStillCurrent()) _releaseContentPointerCapture?.Invoke();
        if (RetiredInputStillCurrent() &&
            ReferenceEquals(_tabTransferTarget, transferTargetAtEntry) &&
            ReferenceEquals(_tabTransferTargetLink, transferTargetLinkAtEntry))
            SetTabTransferTarget(null);

        TabTransferDrop? transferDrop = null;
        if (transferPressCurrentAtEntry && RetiredInputStillCurrent() &&
            _tabTransferTarget is null && _tabTransferTargetLink is null &&
            press.Link is { } link && press.TransferPeer is { } peer &&
            !press.Owner.IsDisposed && !peer.IsDisposed &&
            ReferenceEquals(press.Owner.LinkedTransferPeer, peer) && ReferenceEquals(press.Owner.DockLink, link) &&
            ReferenceEquals(peer.DockLink, link) && press.Owner.IsLinkedTransferPairAttached(peer) &&
            AreTabViewDockEndpointsEligible(press.Owner, peer) &&
            TypeAheadAncestorsEligible(press.Owner) && TypeAheadAncestorsEligible(peer) &&
            press.OwnerDisableStamp.IsCurrent && press.Owner.AttachmentVersion == press.OwnerAttachment &&
            press.Owner.StructureRevision == press.StructureRevision &&
            press.Owner.CloseVisibilityGeneration == press.CloseVisibilityGeneration &&
            press.Owner.AllowReorderingGeneration == press.AllowReorderingGeneration &&
            press.Owner.HeaderViewport is { } sourceViewport && sourceViewport.ScrollOffsetXForLayout == press.ScrollOffset &&
            !press.Header.IsDisposed && press.Header.AttachmentVersion == press.HeaderAttachment &&
            IsEnabled(press.Header) && !HasDisabledControlAncestor(press.Header) && press.HeaderDisableStamp.IsCurrent &&
            TabView.TryGetOwnedHeaderIndex(header, out TabView currentSourceOwner, out int currentSourceIndex) &&
            ReferenceEquals(currentSourceOwner, press.Owner) && currentSourceIndex == press.SourceIndex &&
            TryGetTabTransferDropTarget(press, x, y, out TabTransferDrop validatedTransferDrop) &&
            transferEndpointAtEntry is { } expectedTransferEndpoint && validatedTransferDrop == expectedTransferEndpoint &&
            ReferenceEquals(validatedTransferDrop.Target, peer) && ReferenceEquals(validatedTransferDrop.Link, link))
            transferDrop = validatedTransferDrop;

        if (RetiredInputStillCurrent() && transferDrop is { } transfer)
        {
            press.Owner.TransferPageTo(transfer.Target, press.SourceIndex);
            return;
        }
        if (RetiredInputStillCurrent() && press.LocalReorderAllowed && dropHeader is not null &&
            !press.Owner.IsDisposed && press.Owner.AllowReordering &&
            press.Owner.IsEnabled && !HasDisabledControlAncestor(press.Owner) && press.OwnerDisableStamp.IsCurrent &&
            !press.Header.IsDisposed && IsEnabled(press.Header) && !HasDisabledControlAncestor(press.Header) &&
            press.HeaderDisableStamp.IsCurrent && !dropHeader.IsDisposed && IsEnabled(dropHeader) &&
            !HasDisabledControlAncestor(dropHeader) && dropHeaderDisableStamp is { IsCurrent: true } &&
            press.Owner.AttachmentVersion == press.OwnerAttachment && press.Owner.StructureRevision == press.StructureRevision &&
            press.Owner.CloseVisibilityGeneration == press.CloseVisibilityGeneration &&
            press.Owner.AllowReorderingGeneration == press.AllowReorderingGeneration &&
            press.Owner.HeaderViewport is { } viewport && viewport.ScrollOffsetXForLayout == press.ScrollOffset &&
            TabView.TryGetOwnedHeaderIndex(header, out TabView currentOwner, out int currentSource) &&
            ReferenceEquals(currentOwner, press.Owner) && currentSource == press.SourceIndex &&
            TryGetVisibleTabTitle(dropHeader, out TabView currentDropOwner, out int currentDropIndex, out LogicalBounds currentVisible) &&
            ReferenceEquals(currentDropOwner, press.Owner) && currentDropIndex == dropIndex && currentVisible.Contains(x, y) &&
            ReferenceEquals(HitTest(x, y), dropHeader))
        {
            int gap = x < currentVisible.X + currentVisible.Width / 2 ? currentDropIndex : currentDropIndex + 1;
            int final = gap > currentSource ? gap - 1 : gap;
            if ((uint)final < (uint)press.Owner.PageCount && final != currentSource)
                press.Owner.ReorderPage(currentSource, final);
        }
    }

    internal bool TabReorderEscapePressed()
    {
        VerifyOwnerThread(); ThrowIfDisposed();
        if (_tabReorderPress is null) return false;
        CancelInput();
        return true;
    }

    private bool IsCurrentTabHeaderGesture(TabHeaderGesture? gesture) => gesture is null ||
        !gesture.Owner.IsDisposed && !gesture.Header.IsDisposed &&
        gesture.Owner.AttachmentVersion == gesture.OwnerAttachment && gesture.Header.AttachmentVersion == gesture.HeaderAttachment &&
        gesture.Owner.StructureRevision == gesture.StructureRevision && IsInRoot(gesture.Owner) &&
        (gesture.IsCloseButton
            ? gesture.Owner.CloseVisibilityGeneration == gesture.CloseVisibilityGeneration &&
                TabView.TryGetCloseButtonOwner(gesture.Header, out TabView? closeOwner, out _) && ReferenceEquals(closeOwner, gesture.Owner)
            : TryGetTabHeaderOwner(gesture.Header, out TabView? currentOwner, out _) && ReferenceEquals(currentOwner, gesture.Owner));

    private bool IsCurrentFocusedTabHeader(Button header, TabView owner, int index) =>
        ReferenceEquals(_focusedControl, header) && ReferenceEquals(_focusedTabHeader, header) &&
        ReferenceEquals(_focusedTabHeaderOwner, owner) && _focusedTabHeaderIndex == index &&
        _focusedTabHeaderOwnerAttachmentVersion == owner.AttachmentVersion &&
        _focusedTabHeaderAttachmentVersion == header.AttachmentVersion &&
        _focusedAttachmentVersion == header.AttachmentVersion;

    private void RememberFocusedTabHeader(Control? control, bool replace)
    {
        if (control is Button header && TryGetTabHeaderOwner(header, out TabView? owner, out int index))
        {
            if (!replace && ReferenceEquals(_focusedTabHeader, header) && ReferenceEquals(_focusedTabHeaderOwner, owner) &&
                _focusedTabHeaderIndex == index && _focusedTabHeaderOwnerAttachmentVersion == owner!.AttachmentVersion &&
                _focusedTabHeaderAttachmentVersion == header.AttachmentVersion)
                return;

            _focusedTabHeader = header;
            _focusedTabHeaderOwner = owner;
            _focusedTabHeaderIndex = index;
            _focusedTabHeaderOwnerAttachmentVersion = owner!.AttachmentVersion;
            _focusedTabHeaderAttachmentVersion = header.AttachmentVersion;
            _focusedTabHeaderSelectionRevision = owner.SelectionRevision;
            return;
        }

        _focusedTabHeader = null;
        _focusedTabHeaderOwner = null;
        _focusedTabHeaderIndex = -1;
        _focusedTabHeaderOwnerAttachmentVersion = 0;
        _focusedTabHeaderAttachmentVersion = 0;
        _focusedTabHeaderSelectionRevision = 0;
    }

    private bool HasPlacement(Control control)
    {
        if (!IsVisibleForInput(control)) return false;
        if (_blockPlacementMembers is not null) return _blockPlacementMembers.Contains(control);
        foreach (var placement in _placements)
            if (ReferenceEquals(placement.Control, control)) return true;
        return false;
    }

    private bool PointerPressedScrollBar(ScrollBar bar, double x, double y)
    {
        // Scrollbar hits never participate in generic focus clearing, even when disabled or at zero range.
        DisableRevisionStamp? pressStamp = _activeDisableRevisionStamp;
        long sourceInputRevision = _inputRevision, sourceFocusRevision = _keyboardFocusRevision, sourceInteraction = _interactionGeneration;
        bool ScrollPressSourceCurrent() => !_disposed && pressStamp?.IsCurrent == true &&
            Nullable.Equals(_activeDisableRevisionStamp, pressStamp) && _inputOwner == InputOwner.None && _activeControl is null &&
            _inputRevision == sourceInputRevision && _keyboardFocusRevision == sourceFocusRevision && _interactionGeneration == sourceInteraction;
        if (!TryGetInteractiveScrollBarGeometry(bar, out ScrollBarCaptureGeometry geometry, out LogicalBounds thumb)) return true;
        if (!ScrollPressSourceCurrent()) return true;
        bool ScrollCaptureCurrent() => !_disposed && pressStamp?.IsCurrent == true &&
            Nullable.Equals(_activeDisableRevisionStamp, pressStamp) && _inputOwner == InputOwner.Mouse &&
            ReferenceEquals(_activeControl, bar) && ReferenceEquals(_activeScrollBar, bar) &&
            _activeAttachmentVersion == bar.AttachmentVersion && _inputRevision == sourceInputRevision &&
            _keyboardFocusRevision == sourceFocusRevision && _interactionGeneration == unchecked(sourceInteraction + 1);

        if (geometry.ListViewOwner is not null)
        {
            _activeControl = bar; _activeAttachmentVersion = bar.AttachmentVersion; _activeScrollBar = bar;
            _scrollBarCaptureGeometry = geometry; SetInputOwner(InputOwner.Mouse);
            ListViewScrollCaptureToken? captured = CaptureListViewScrollBar(bar, geometry);
            if (captured is not { } token) return true;
            bool PressCurrent() => ScrollCaptureCurrent() && IsStillOwned(token);
            if (!SetActivePathForListView(bar, PressCurrent)) { CancelListViewScrollCaptureIfOwned(token); return true; }
            if (!PressCurrent()) { CancelListViewScrollCaptureIfOwned(token); return true; }
            double pointer = bar.Orientation == ScrollBarOrientation.Vertical ? y : x;
            double thumbStart = bar.Orientation == ScrollBarOrientation.Vertical ? thumb.Y : thumb.X;
            double thumbEnd = bar.Orientation == ScrollBarOrientation.Vertical ? thumb.Bottom : thumb.Right;
            if (pointer >= thumbStart && pointer <= thumbEnd)
            {
                _scrollBarDragging = true; _scrollBarGrabOffset = pointer - thumbStart;
            }
            else
            {
                _scrollBarDragging = false; _scrollBarGrabOffset = 0;
                if (!PressCurrent()) { CancelListViewScrollCaptureIfOwned(token); return true; }
                bar.MoveScrollOffset(pointer < thumbStart ? -geometry.ViewportLength : geometry.ViewportLength);
                if (!PressCurrent()) { CancelListViewScrollCaptureIfOwned(token); return true; }
                _changed();
            }
            return true;
        }

        _activeControl = bar;
        _activeAttachmentVersion = bar.AttachmentVersion;
        _activeScrollBar = bar;
        _scrollBarCaptureGeometry = geometry;
        SetInputOwner(InputOwner.Mouse);
        SetActivePath(bar);
        if (!ScrollCaptureCurrent())
        {
            if (Nullable.Equals(_activeDisableRevisionStamp, pressStamp) && ReferenceEquals(_activeScrollBar, bar))
                CancelInput(reconciliation: true);
            return true;
        }
        double pointerPosition = bar.Orientation == ScrollBarOrientation.Vertical ? y : x;
        double thumbPosition = bar.Orientation == ScrollBarOrientation.Vertical ? thumb.Y : thumb.X;
        double thumbEndPosition = bar.Orientation == ScrollBarOrientation.Vertical ? thumb.Bottom : thumb.Right;
        if (pointerPosition >= thumbPosition && pointerPosition <= thumbEndPosition)
        {
            _scrollBarDragging = true;
            _scrollBarGrabOffset = pointerPosition - thumbPosition;
        }
        else
        {
            _scrollBarDragging = false;
            _scrollBarGrabOffset = 0;
            if (!ScrollCaptureCurrent()) return true;
            bar.MoveScrollOffset(pointerPosition < thumbPosition ? -geometry.ViewportLength : geometry.ViewportLength);
            _changed();
        }
        return true;
    }

    private bool PointerPressedEditorScrollBar(TextEditor editor, double x, double y, DisableRevisionStamp? pressStamp)
    {
        if ((!editor.ShowVerticalScrollBar && !editor.ShowHorizontalScrollBar) || !HasPlacement(editor) || !IsInRoot(editor)) return false;
        LogicalBounds editorBounds = GetContentBounds(editor);
        RefreshEditorGeometry(editor, editorBounds);
        if (editor.GetSharedScrollBarCornerBounds(editorBounds).Contains(x, y)) return true;
        ScrollBarOrientation orientation;
        if (editor.GetHorizontalScrollBarTrackBounds(editorBounds).Contains(x, y)) orientation = ScrollBarOrientation.Horizontal;
        else if (editor.GetVerticalScrollBarTrackBounds(editorBounds).Contains(x, y)) orientation = ScrollBarOrientation.Vertical;
        else return false;
        if (!TryGetEditorScrollGeometry(editor, orientation, out EditorScrollGeometry geometry) || !geometry.HitTrack.Contains(x, y)) return true;
        if (!editor.IsEnabled) return true;
        if (editor.NeedsGeometry || editor.AccessibilityGeometry is null) return true;
        double pointer = orientation == ScrollBarOrientation.Vertical ? y : x;
        double offset = EditorScrollOffset(editor, orientation);
        LogicalBounds thumb = ScrollBar.ThumbBounds(geometry.Track, geometry.Extent, geometry.ViewportLength,
            offset, orientation);
        double range = geometry.Range;
        double travel = geometry.TrackLength - (orientation == ScrollBarOrientation.Vertical ? thumb.Height : thumb.Width);
        if (range <= 0 || travel <= 0) return true;

        long inputRevision = _inputRevision;
        long focusRevision = _keyboardFocusRevision, interactionGeneration = _interactionGeneration;
        Control? focusedControl = _focusedControl;
        long focusedAttachment = focusedControl?.AttachmentVersion ?? 0;
        bool keyboardFocused = _keyboardFocused;
        bool SourceCurrent() => !_disposed && _inputOwner == InputOwner.None && _activeControl is null &&
            _inputRevision == inputRevision && _keyboardFocusRevision == focusRevision &&
            _interactionGeneration == interactionGeneration && ReferenceEquals(_focusedControl, focusedControl) &&
            (focusedControl is null || !focusedControl.IsDisposed && focusedControl.AttachmentVersion == focusedAttachment) &&
            _keyboardFocused == keyboardFocused && pressStamp?.IsCurrent == true;
        if (!SourceCurrent()) return true;

        _activeControl = editor;
        _activeAttachmentVersion = editor.AttachmentVersion;
        _activeDisableRevisionStamp = pressStamp;
        SetInputOwner(InputOwner.Mouse);
        double thumbStart = orientation == ScrollBarOrientation.Vertical ? thumb.Y : thumb.X;
        double thumbEnd = orientation == ScrollBarOrientation.Vertical ? thumb.Bottom : thumb.Right;
        bool dragging = pointer >= thumbStart && pointer <= thumbEnd;
        double grabOffset = dragging ? pointer - thumbStart : 0;
        var capture = new EditorScrollCapture(editor, geometry, pressStamp, focusedControl, focusedAttachment,
            focusRevision, keyboardFocused, _interactionGeneration, unchecked(++_editorScrollGestureSequence), dragging, grabOffset);
        _editorScrollCapture = capture;
        SetActivePath(editor);
        if (!IsCurrentEditorScrollCapture(capture))
        {
            if (ReferenceEquals(_editorScrollCapture, capture)) CancelInput(reconciliation: true);
            return true;
        }
        if (!capture.Dragging)
        {
            SetEditorScrollOffset(editor, orientation, offset + (pointer < thumbStart ? -geometry.ViewportLength : geometry.ViewportLength));
            if (IsCurrentEditorScrollCapture(capture)) _changed();
            else if (ReferenceEquals(_editorScrollCapture, capture)) CancelInput(reconciliation: true);
        }
        return true;
    }

    private bool TryGetEditorScrollGeometry(TextEditor editor, ScrollBarOrientation orientation, out EditorScrollGeometry geometry)
        => TryGetEditorScrollGeometry(editor, orientation, _completedBlockLayout, out geometry);

    private bool TryGetEditorScrollGeometry(TextEditor editor, ScrollBarOrientation orientation, BlockLayoutResult? layout, out EditorScrollGeometry geometry)
    {
        geometry = default;
        if (editor.IsDisposed || !IsInRoot(editor) || !HasPlacement(editor)) return false;
        if (orientation == ScrollBarOrientation.Vertical && !editor.ShowVerticalScrollBar ||
            orientation == ScrollBarOrientation.Horizontal && !editor.HorizontalScrollBarGutterEnabled) return false;
        LogicalBounds bounds, clip;
        if (_usesBlockLayout)
        {
            if (layout is null || !layout.TryGetDisplayBounds(editor, out LayoutBox box) ||
                !layout.TryGetClip(editor, out clip)) return false;
            bounds = box.ContentBox;
        }
        else
        {
            bounds = GetContentBounds(editor);
            clip = _hasHostViewport ? _viewport : bounds;
        }
        if (_hasHostViewport) clip = IntersectBounds(clip, _viewport);
        bool hasDocument = editor.Text.Length != 0;
        TextEditorScrollBarLayout barLayout = orientation == ScrollBarOrientation.Vertical
            ? TextEditorDrawing.GetVerticalScrollBarLayout(bounds, enabled: true,
                horizontalEnabled: editor.HorizontalScrollBarGutterEnabled, hasDocument: hasDocument,
                extent: editor.AccessibilityGeometry?.ContentHeight ?? 0)
            : TextEditorDrawing.GetHorizontalScrollBarLayout(bounds, enabled: true,
                verticalEnabled: editor.ShowVerticalScrollBar, hasDocument: hasDocument,
                extent: editor.AccessibilityGeometry?.ContentWidth ?? 0);
        if (!barLayout.IsVisible) return false;
        LogicalBounds track = barLayout.Track;
        LogicalBounds hitTrack = IntersectBounds(track, clip);
        if (!HasPositiveFiniteBounds(track) || !HasPositiveFiniteBounds(hitTrack)) return false;
        double extent = barLayout.Extent;
        double viewport = barLayout.ViewportLength;
        if (!double.IsFinite(extent) || !double.IsFinite(viewport) || viewport <= 0) return false;
        geometry = new(orientation, bounds, clip, track, hitTrack, extent, viewport, barLayout.Range,
            editor.ScrollBarLayoutRevision, editor.AttachmentVersion,
            _hasHostViewport, _hasHostViewport ? _viewport : default);
        return true;
    }

    private static double EditorScrollOffset(TextEditor editor, ScrollBarOrientation orientation) => orientation == ScrollBarOrientation.Vertical
        ? editor.AccessibilityVerticalScroll : editor.AccessibilityHorizontalScroll;

    private static void SetEditorScrollOffset(TextEditor editor, ScrollBarOrientation orientation, double value)
    {
        if (orientation == ScrollBarOrientation.Vertical) editor.SetVerticalScrollOffset(value);
        else editor.SetHorizontalScrollOffset(value);
    }

    private void ReconcileEditorScrollCapture(BlockLayoutResult candidate)
    {
        if (_editorScrollCapture is not { } capture) return;
        TextEditor editor = capture.Editor;
        if (capture.DisableStamp is not { IsCurrent: true } || !editor.IsEnabled || editor.NeedsGeometry ||
            editor.AttachmentVersion != capture.Geometry.AttachmentVersion || !IsInRoot(editor) || !HasPlacement(editor) ||
            !IsVisibleForInput(editor) || _keyboardFocusRevision != capture.FocusRevision ||
            !ReferenceEquals(_focusedControl, capture.FocusedControl) || _keyboardFocused != capture.KeyboardFocused ||
            !TryGetEditorScrollGeometry(editor, capture.Geometry.Orientation, candidate, out EditorScrollGeometry geometry) || geometry != capture.Geometry)
            CancelInput(reconciliation: true);
    }

    private bool IsCurrentEditorScrollCapture(EditorScrollCapture capture)
    {
        TextEditor editor = capture.Editor;
        if (_disposed || !ReferenceEquals(_editorScrollCapture, capture) ||
            !ReferenceEquals(_activeControl, editor) || _activeAttachmentVersion != capture.Geometry.AttachmentVersion ||
            _inputOwner != InputOwner.Mouse || _interactionGeneration != capture.InteractionGeneration ||
            _keyboardFocusRevision != capture.FocusRevision || !ReferenceEquals(_focusedControl, capture.FocusedControl) ||
            _keyboardFocused != capture.KeyboardFocused || capture.FocusedControl is { } focused &&
                (focused.IsDisposed || focused.AttachmentVersion != capture.FocusedAttachment) ||
            editor.IsDisposed || editor.AttachmentVersion != capture.Geometry.AttachmentVersion || !editor.IsEnabled ||
            editor.NeedsGeometry || !IsInRoot(editor) || !HasPlacement(editor) || !IsVisibleForInput(editor) ||
            !Nullable.Equals(_activeDisableRevisionStamp, capture.DisableStamp) || capture.DisableStamp is not { IsCurrent: true } ||
            !TryGetEditorScrollGeometry(editor, capture.Geometry.Orientation, out EditorScrollGeometry current) || current != capture.Geometry) return false;
        LogicalBounds thumb = ScrollBar.ThumbBounds(current.Track, current.Extent, current.ViewportLength,
            EditorScrollOffset(editor, current.Orientation), current.Orientation);
        return current.Range > 0 && current.TrackLength >
            (current.Orientation == ScrollBarOrientation.Vertical ? thumb.Height : thumb.Width);
    }

    private void ReleaseEditorScrollCapture(TextEditor editor, double x, double y)
    {
        EditorScrollCapture? capture = _editorScrollCapture;
        if (capture is null || !ReferenceEquals(capture.Editor, editor)) return;
        EnsureCurrent();
        if (!IsCurrentEditorScrollCapture(capture))
        {
            if (ReferenceEquals(_editorScrollCapture, capture)) CancelInput(reconciliation: true);
            return;
        }
        double offset = 0;
        double pointer = capture.Geometry.Orientation == ScrollBarOrientation.Vertical ? y : x;
        bool publish = capture.Dragging && double.IsFinite(pointer) &&
            TryGetScrollOffsetFromPointer(capture.Geometry.Track, capture.Geometry.Extent, capture.Geometry.ViewportLength,
                pointer, capture.GrabOffset, capture.Geometry.Orientation, out offset);
        double finalOffset = publish ? offset : 0;
        _editorScrollCapture = null;
        _activeControl = null;
        _activeAttachmentVersion = 0;
        SetInputOwner(InputOwner.None);
        long releaseInteraction = _interactionGeneration, releaseFocus = _keyboardFocusRevision;
        Control? releaseFocusControl = _focusedControl;
        long releaseInput = _inputRevision;
        bool RetiredEditorCaptureCurrent() => !_disposed && _inputOwner == InputOwner.None && _activeControl is null &&
            _editorScrollCapture is null && _interactionGeneration == releaseInteraction &&
            _keyboardFocusRevision == releaseFocus && _inputRevision == releaseInput &&
            ReferenceEquals(_focusedControl, releaseFocusControl) && ReferenceEquals(_focusedControl, capture.FocusedControl) &&
            _keyboardFocused == capture.KeyboardFocused &&
            (capture.FocusedControl is not { } focus || !focus.IsDisposed && focus.AttachmentVersion == capture.FocusedAttachment) &&
            !editor.IsDisposed && editor.IsAttached && editor.AttachmentVersion == capture.Geometry.AttachmentVersion &&
            capture.DisableStamp?.IsCurrent == true;
        SetActivePath(null);
        if (!RetiredEditorCaptureCurrent()) return;
        _releaseContentPointerCapture?.Invoke();
        if (_disposed) return;
        EnsureCurrent();
        if (!RetiredEditorCaptureCurrent() ||
            !TryGetEditorScrollGeometry(editor, capture.Geometry.Orientation, out EditorScrollGeometry releasedGeometry) ||
            releasedGeometry != capture.Geometry) return;
        if (publish && finalOffset != EditorScrollOffset(editor, capture.Geometry.Orientation))
        {
            SetEditorScrollOffset(editor, capture.Geometry.Orientation, finalOffset);
            if (!_disposed && _inputOwner == InputOwner.None && _interactionGeneration == releaseInteraction &&
                _keyboardFocusRevision == releaseFocus && ReferenceEquals(_focusedControl, releaseFocusControl)) _changed();
        }
    }

    private bool TryGetScrollBarGeometry(ScrollBar bar, out ScrollBarCaptureGeometry geometry)
    {
        geometry = default;
        return _completedBlockLayout is { } layout && TryGetScrollBarGeometry(bar, layout, out geometry);
    }

    private bool TryGetScrollBarGeometry(ScrollBar bar, BlockLayoutResult layout, out ScrollBarCaptureGeometry geometry)
    {
        geometry = default;
        if (!_usesBlockLayout || bar.IsDisposed ||
            !IsInRoot(bar) || !_controls.Contains(bar, ReferenceEqualityComparer.Instance) || !HasPlacement(bar)) return false;

        ScrollViewport viewport = bar.Viewport;
        if (!IsValidScrollBarPair(viewport) || !IsScrollInputEnabled(viewport) || !layout.TryGetDisplayBounds(bar, out LayoutBox barBox) ||
            !layout.TryGetClip(bar, out LogicalBounds barClip) ||
            !layout.TryGetDisplayBounds(viewport, out LayoutBox viewportBox) ||
            !layout.TryGetClip(viewport, out LogicalBounds viewportClip) ||
            !layout.TryGetScrollState(viewport, out var scrollState) ||
            (bar.Orientation == ScrollBarOrientation.Vertical ? scrollState.ModeY != OverflowMode.Auto : scrollState.ModeX != OverflowMode.Auto)) return false;

        LogicalBounds track = barBox.ContentBox;
        if (!double.IsFinite(track.X) || !double.IsFinite(track.Y) || !double.IsFinite(track.Width) ||
            !double.IsFinite(track.Height) || track.Width <= 0 || track.Height <= 0 ||
            Math.Min(track.Right, barClip.Right) <= Math.Max(track.X, barClip.X) ||
            Math.Min(track.Bottom, barClip.Bottom) <= Math.Max(track.Y, barClip.Y) ||
            Math.Min(viewportBox.ContentBox.Right, viewportClip.Right) <= Math.Max(viewportBox.ContentBox.X, viewportClip.X) ||
            Math.Min(viewportBox.ContentBox.Bottom, viewportClip.Bottom) <= Math.Max(viewportBox.ContentBox.Y, viewportClip.Y)) return false;
        ListView? listViewOwner = ListViewOwnerOfViewport(viewport);
        if (listViewOwner is not null && !listViewOwner.OwnsViewport(viewport)) return false;
        double extent = bar.Orientation == ScrollBarOrientation.Vertical ? scrollState.ExtentY : scrollState.ExtentX;
        double viewportLength = bar.Orientation == ScrollBarOrientation.Vertical ? scrollState.Height : scrollState.Width;
        geometry = new ScrollBarCaptureGeometry(track, extent, viewportLength, bar.Orientation,
            barClip, viewportBox.ContentBox, viewportClip, bar.AttachmentVersion, viewport.AttachmentVersion,
            listViewOwner, listViewOwner?.AttachmentVersion ?? 0, listViewOwner?.LifecycleGeneration ?? 0,
            listViewOwner?.EligibilityGeneration ?? 0);
        return true;
    }

    private static ListView? ListViewOwnerOfViewport(ScrollViewport viewport)
    {
        for (UiNode? current = viewport; current is not null; current = current.Parent)
            if (current is ListView view) return view.OwnsViewport(viewport) ? view : null;
        return null;
    }

    private bool TryGetInteractiveScrollBarGeometry(ScrollBar bar, out ScrollBarCaptureGeometry geometry,
        out LogicalBounds thumb)
    {
        geometry = default;
        thumb = default;
        if (!bar.IsEnabled || !TryGetScrollBarGeometry(bar, out geometry)) return false;
        thumb = ScrollBar.ThumbBounds(geometry.Track, geometry.Extent, geometry.ViewportLength, bar.Offset, geometry.Orientation);
        double thumbLength = geometry.Orientation == ScrollBarOrientation.Vertical ? thumb.Height : thumb.Width;
        return Math.Max(0, geometry.Extent - geometry.ViewportLength) > 0 && geometry.TrackLength - thumbLength > 0;
    }

    private ListViewScrollCaptureToken? CaptureListViewScrollBar(ScrollBar bar, ScrollBarCaptureGeometry geometry)
    {
        if (geometry.ListViewOwner is null || !ReferenceEquals(_activeScrollBar, bar) || !ReferenceEquals(_activeControl, bar)) return null;
        _activeListViewScrollCaptureGeneration = ++_nextListViewScrollCaptureGeneration;
        _activeListViewScrollCaptureInputRevision = _inputRevision;
        _activeListViewScrollCaptureFocusRevision = _keyboardFocusRevision;
        _activeListViewScrollCaptureInteractionGeneration = _interactionGeneration;
        return CurrentListViewScrollCaptureToken();
    }
    private ListViewScrollCaptureToken? CurrentListViewScrollCaptureToken() =>
        _activeListViewScrollCaptureGeneration != 0 && _activeScrollBar is { } bar && _scrollBarCaptureGeometry.ListViewOwner is { } owner
            ? new(bar, owner, _activeListViewScrollCaptureGeneration, _activeAttachmentVersion, bar.Viewport.AttachmentVersion,
                _scrollBarCaptureGeometry, _activeListViewScrollCaptureInputRevision,
                _activeListViewScrollCaptureFocusRevision, _activeListViewScrollCaptureInteractionGeneration)
            : null;
    private bool IsSameActiveListViewScrollCapture(ListViewScrollCaptureToken token) =>
        _activeListViewScrollCaptureGeneration == token.Generation && ReferenceEquals(_activeScrollBar, token.Bar) &&
        ReferenceEquals(_activeControl, token.Bar) && _activeAttachmentVersion == token.BarAttachment &&
        _scrollBarCaptureGeometry == token.Geometry && _activeListViewScrollCaptureInputRevision == token.InputRevision &&
        _activeListViewScrollCaptureFocusRevision == token.FocusRevision &&
        _activeListViewScrollCaptureInteractionGeneration == token.InteractionGeneration && _inputOwner == InputOwner.Mouse;
    private bool IsStillOwned(ListViewScrollCaptureToken token) => IsSameActiveListViewScrollCapture(token) && !_disposed &&
        !token.Bar.IsDisposed && !token.Owner.IsDisposed && token.Bar.AttachmentVersion == token.BarAttachment &&
        token.Bar.Viewport.AttachmentVersion == token.ViewportAttachment && token.Geometry.ListViewOwner == token.Owner &&
        token.Owner.OwnsViewport(token.Bar.Viewport) && token.Owner.AttachmentVersion == token.Geometry.ListViewAttachmentVersion &&
        token.Owner.LifecycleGeneration == token.Geometry.ListViewLifecycleGeneration &&
        token.Owner.EligibilityGeneration == token.Geometry.ListViewEligibilityGeneration && IsListViewEnabled(token.Owner) &&
        _inputRevision == token.InputRevision && _keyboardFocusRevision == token.FocusRevision &&
        _interactionGeneration == token.InteractionGeneration && IsInRoot(token.Bar) && token.Bar.IsEnabled && HasPlacement(token.Bar) &&
        TryGetScrollBarGeometry(token.Bar, out ScrollBarCaptureGeometry current) && current == token.Geometry;
    private void CancelListViewScrollCaptureIfOwned(ListViewScrollCaptureToken token)
    { if (IsSameActiveListViewScrollCapture(token)) CancelInput(reconciliation: true); }
    private bool IsRetiredListViewScrollPathCurrent(ListViewScrollCaptureToken token, long inputRevision,
        long focusRevision, long interactionGeneration) => !_disposed && _inputOwner == InputOwner.None &&
        _inputRevision == inputRevision && _keyboardFocusRevision == focusRevision && _interactionGeneration == interactionGeneration &&
        _activeControl is null && _activeScrollBar is null && _activeListViewScrollCaptureGeneration == 0 &&
        !token.Bar.IsDisposed && !token.Owner.IsDisposed && token.Bar.AttachmentVersion == token.BarAttachment &&
        token.Bar.Viewport.AttachmentVersion == token.ViewportAttachment && token.Owner.OwnsViewport(token.Bar.Viewport) &&
        token.Owner.AttachmentVersion == token.Geometry.ListViewAttachmentVersion &&
        token.Owner.LifecycleGeneration == token.Geometry.ListViewLifecycleGeneration &&
        token.Owner.EligibilityGeneration == token.Geometry.ListViewEligibilityGeneration && IsListViewEnabled(token.Owner) &&
        TryGetScrollBarGeometry(token.Bar, out ScrollBarCaptureGeometry current) && current == token.Geometry;
    private bool IsRetiredListViewScrollPathCleanupCurrent(ListViewScrollCaptureToken token, long inputRevision,
        long focusRevision, long interactionGeneration) => !_disposed && _inputOwner == InputOwner.None &&
        _inputRevision == inputRevision && _keyboardFocusRevision == focusRevision && _interactionGeneration == interactionGeneration &&
        _activeControl is null && _activeScrollBar is null && _activeListViewScrollCaptureGeneration == 0 &&
        !token.Bar.IsDisposed && !token.Owner.IsDisposed && token.Bar.AttachmentVersion == token.BarAttachment &&
        token.Bar.Viewport.AttachmentVersion == token.ViewportAttachment && token.Owner.AttachmentVersion == token.Geometry.ListViewAttachmentVersion &&
        token.Owner.LifecycleGeneration == token.Geometry.ListViewLifecycleGeneration;
    private void ClearActiveListViewScrollCapture()
    {
        _activeListViewScrollCaptureGeneration = 0;
        _activeListViewScrollCaptureInputRevision = _activeListViewScrollCaptureFocusRevision = _activeListViewScrollCaptureInteractionGeneration = 0;
    }

    private bool IsCurrentScrollBarCapture(ScrollBar bar, long attachmentVersion, ScrollBarCaptureGeometry signature)
    {
        if (_disposed || bar.IsDisposed || bar.AttachmentVersion != attachmentVersion || !bar.IsEnabled ||
            bar.Viewport.IsDisposed || !IsValidScrollBarPair(bar.Viewport)) return false;

        try { EnsureCurrent(); }
        catch (ObjectDisposedException) when (_disposed) { return false; }

        return !_disposed && !bar.IsDisposed && bar.AttachmentVersion == attachmentVersion && bar.IsEnabled &&
            !bar.Viewport.IsDisposed && IsValidScrollBarPair(bar.Viewport) &&
            TryGetInteractiveScrollBarGeometry(bar, out ScrollBarCaptureGeometry current, out _) && current == signature;
    }

    private static bool TryGetScrollOffsetFromPointer(ScrollBarCaptureGeometry geometry, double pointer,
        double grabOffset, out double offset) => TryGetScrollOffsetFromPointer(geometry.Track, geometry.Extent,
            geometry.ViewportLength, pointer, grabOffset, geometry.Orientation, out offset);

    private static bool TryGetScrollOffsetFromPointer(LogicalBounds track, double extent, double viewportLength,
        double pointer, double grabOffset, ScrollBarOrientation orientation, out double offset)
    {
        offset = 0;
        double range = Math.Max(0, extent - viewportLength);
        LogicalBounds thumb = ScrollBar.ThumbBounds(track, extent, viewportLength, 0, orientation);
        double trackStart = orientation == ScrollBarOrientation.Vertical ? track.Y : track.X;
        double trackLength = orientation == ScrollBarOrientation.Vertical ? track.Height : track.Width;
        double thumbLength = orientation == ScrollBarOrientation.Vertical ? thumb.Height : thumb.Width;
        double travel = trackLength - thumbLength;
        if (!double.IsFinite(pointer) || !double.IsFinite(grabOffset) || range <= 0 || travel <= 0) return false;
        double start = Math.Clamp(pointer - grabOffset, trackStart, trackStart + trackLength - thumbLength);
        offset = Math.Clamp((start - trackStart) / travel * range, 0, range);
        return true;
    }

    private bool IsValidScrollBarPair(ScrollViewport viewport) => _usesBlockLayout && !viewport.IsDisposed &&
        IsInRoot(viewport) && _elements.Contains(viewport, ReferenceEqualityComparer.Instance);

    private bool IsScrollInputEnabled(UiElement scrollOwner)
    {
        if (scrollOwner is ScrollViewport viewport && (viewport.IsDisposed || !viewport.IsEnabled)) return false;
        for (UiNode? current = scrollOwner; current is not null; current = current.Parent)
            if (current is TreeView tree) return IsEnabled(tree);
            else if (current is ListBox list) return IsEnabled(list);
            else if (current is ListView view) return IsListViewEnabled(view);
            else if (current is DataGrid grid && grid.OwnsScrollInputPart(scrollOwner)) return IsEnabled(grid);
        return true;
    }

    private void ReconcileScrollBarCapture(BlockLayoutResult candidate)
    {
        if (_activeScrollBar is not { } bar) return;
        if (_activeDisableRevisionStamp is { IsCurrent: false } || !bar.IsEnabled || _activeAttachmentVersion != bar.AttachmentVersion ||
            !TryGetScrollBarGeometry(bar, candidate, out ScrollBarCaptureGeometry geometry) || geometry != _scrollBarCaptureGeometry)
            CancelInput(reconciliation: true);
    }

    private void ReconcileSplitCapture(BlockLayoutResult candidate)
    {
        if (_activeSplitter is not { } splitter) return;
        if (!IsEnabled(splitter) || !IsCurrentSplitCapture(splitter, _activeAttachmentVersion, _splitCaptureGeometry) ||
            !TryGetSplitGeometry(splitter, candidate, out SplitGeometry geometry) || geometry.Capture != _splitCaptureGeometry)
            CancelInput(reconciliation: true);
    }

    private bool TryGetSplitGeometry(SplitterControl divider, BlockLayoutResult? layout, out SplitGeometry geometry)
    {
        geometry = default;
        if (layout is null || !divider.Owner.CanResize || !IsInRoot(divider) ||
            !layout.TryGetDisplayBounds(divider.Owner, out LayoutBox containerBox) ||
            !layout.TryGetDisplayBounds(divider.Owner.FirstHostForCoordinator, out LayoutBox firstBox) ||
            !layout.TryGetDisplayBounds(divider, out LayoutBox dividerBox) ||
            !layout.TryGetClip(divider, out LogicalBounds clip)) return false;
        double available = divider.Owner.Orientation == SplitOrientation.LeftRight ? containerBox.ContentBox.Width : containerBox.ContentBox.Height;
        double used = divider.Owner.Orientation == SplitOrientation.LeftRight
            ? firstBox.ContentBox.Width : firstBox.ContentBox.Height;
        double maximum = available - divider.Owner.DividerThickness - divider.Owner.SecondPaneMinimum;
        double minimum = divider.Owner.FirstPaneMinimum;
        if (!double.IsFinite(available) || !double.IsFinite(used) || !double.IsFinite(maximum) || maximum < minimum) return false;
        LogicalBounds bounds = dividerBox.BorderBox;
        if (Math.Min(bounds.Right, clip.Right) <= Math.Max(bounds.X, clip.X) ||
            Math.Min(bounds.Bottom, clip.Bottom) <= Math.Max(bounds.Y, clip.Y)) return false;
        geometry = new SplitGeometry(containerBox.ContentBox, bounds, clip, used, maximum,
            new SplitCaptureGeometry(divider.Owner.AttachmentVersion, divider.AttachmentVersion,
                divider.Owner.ConfigurationRevision, containerBox.ContentBox));
        return bounds.Width > 0 && bounds.Height > 0;
    }

    internal bool TryGetTestingSplitContainerGeometry(SplitContainer owner,
        out LogicalBounds containerBounds, out LogicalBounds containerClip,
        out LogicalBounds dividerBounds, out LogicalBounds dividerClip,
        out double firstSize, out double secondSize, out bool captureActive,
        out long? operationIdentity, out double? pointerX, out double? pointerY)
    {
        VerifyOwnerThread();
        containerBounds = containerClip = dividerBounds = dividerClip = default;
        firstSize = secondSize = 0;
        captureActive = false;
        operationIdentity = null;
        pointerX = pointerY = null;
        BlockLayoutResult? layout = _completedBlockLayout;
        if (_disposed || _updating || _modelDirty || _stateChanged || owner.IsDisposed ||
            owner.OwnerThreadId != _ownerThreadId || owner.HasDetachingSubtree() ||
            !ReferenceEquals(owner.Divider.Owner, owner) || !IsInRoot(owner) ||
            !_elements.Contains(owner, ReferenceEqualityComparer.Instance) ||
            layout is null || !layout.TryGetDisplayBounds(owner, out LayoutBox ownerBox) ||
            !layout.TryGetDisplayBounds(owner.FirstHostForCoordinator, out LayoutBox firstBox) ||
            !layout.TryGetDisplayBounds(owner.SecondHostForCoordinator, out LayoutBox secondBox) ||
            !layout.TryGetDisplayBounds(owner.Divider, out LayoutBox dividerBox) ||
            !layout.TryGetClip(owner, out LogicalBounds ownerClip) ||
            !layout.TryGetClip(owner.Divider, out LogicalBounds splitClip)) return false;

        containerBounds = ownerBox.ContentBox;
        containerClip = ownerBox.ContentBox.Intersect(ownerClip).Intersect(_viewport);
        dividerBounds = dividerBox.BorderBox;
        dividerClip = dividerBox.BorderBox.Intersect(splitClip).Intersect(_viewport);
        bool horizontal = owner.Orientation == SplitOrientation.LeftRight;
        firstSize = horizontal ? firstBox.ContentBox.Width : firstBox.ContentBox.Height;
        secondSize = horizontal ? secondBox.ContentBox.Width : secondBox.ContentBox.Height;
        captureActive = ReferenceEquals(_activeSplitter, owner.Divider) && _inputOwner == InputOwner.Mouse &&
            _activeSplitOperationIdentity > 0 && IsCurrentSplitCapture(owner.Divider,
                owner.Divider.AttachmentVersion, _splitCaptureGeometry);
        if (captureActive)
        {
            operationIdentity = _activeSplitOperationIdentity;
            pointerX = _pointerX;
            pointerY = _pointerY;
        }
        return double.IsFinite(firstSize) && double.IsFinite(secondSize) && firstSize >= 0 && secondSize >= 0 &&
            dividerClip.Width > 0 && dividerClip.Height > 0;
    }

    internal bool IsTestingSplitDividerReleased(SplitContainer owner, long operationIdentity, double targetFirstSize)
    {
        VerifyOwnerThread();
        if (operationIdentity <= 0 || _lastSplitReleasedOperationIdentity != operationIdentity ||
            _activeSplitter is not null || _inputOwner != InputOwner.None ||
            !TryGetTestingSplitContainerGeometry(owner, out _, out _, out _, out _,
                out double firstSize, out _, out bool captured, out _, out _, out _)) return false;
        return !captured && Math.Abs(firstSize - targetFirstSize) <= 1e-6;
    }

    internal bool TryGetTestingSplitDividerPoint(SplitContainer owner, double expectedFirstSize,
        double targetFirstSize, double? expectedStartX, double? expectedStartY,
        double? expectedEndX, double? expectedEndY, out LogicalBounds bounds,
        out LogicalBounds clip, out double startX, out double startY, out double endX,
        out double endY, out string rejectionDetail)
    {
        VerifyOwnerThread();
        bounds = clip = default;
        startX = startY = endX = endY = 0;
        rejectionDetail = string.Empty;
        if (_disposed || _updating || _modelDirty || _stateChanged || _inputOwner != InputOwner.None ||
            _activeControl is not null || _activeSplitter is not null || owner.IsDisposed ||
            owner.OwnerThreadId != _ownerThreadId || owner.HasDetachingSubtree() || !owner.CanResize ||
            owner.AttachmentVersion <= 0 || !IsInRoot(owner) ||
            !_elements.Contains(owner, ReferenceEqualityComparer.Instance) || TryGetHiddenPageOwner(owner, out _) ||
            !TryGetSplitGeometry(owner.Divider, _completedBlockLayout, out SplitGeometry geometry) ||
            Math.Abs(geometry.UsedFirstSize - expectedFirstSize) > 1e-6 ||
            targetFirstSize < owner.FirstPaneMinimum || targetFirstSize > geometry.MaximumFirstSize ||
            Math.Abs(targetFirstSize - expectedFirstSize) < 1e-6)
        {
            rejectionDetail = "stage=preconditions";
            return false;
        }

        if (_completedBlockLayout is not { } layout || !layout.TryGetClip(owner, out LogicalBounds ownerClip))
        {
            rejectionDetail = "stage=container-clip";
            return false;
        }
        LogicalBounds b = geometry.Divider, c = geometry.Clip;
        LogicalBounds visibleContainer = geometry.Container.Intersect(ownerClip).Intersect(_viewport);
        double left = Math.Max(b.X, c.X), top = Math.Max(b.Y, c.Y);
        double right = Math.Min(b.Right, c.Right), bottom = Math.Min(b.Bottom, c.Bottom);
        if (_hasHostViewport)
        {
            left = Math.Max(left, _viewport.X); top = Math.Max(top, _viewport.Y);
            right = Math.Min(right, _viewport.Right); bottom = Math.Min(bottom, _viewport.Bottom);
        }
        double candidateStartX = expectedStartX ?? left + (right - left) / 2;
        double candidateStartY = expectedStartY ?? top + (bottom - top) / 2;
        bool horizontal = owner.Orientation == SplitOrientation.LeftRight;
        double grabOffset = horizontal ? candidateStartX - b.X : candidateStartY - b.Y;
        double candidateEndX = expectedEndX ?? (horizontal ? geometry.Container.X + targetFirstSize + grabOffset : candidateStartX);
        double candidateEndY = expectedEndY ?? (horizontal ? candidateStartY : geometry.Container.Y + targetFirstSize + grabOffset);
        LogicalBounds visible = new(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
        string stage = "coordinates";
        if (!double.IsFinite(candidateStartX) || !double.IsFinite(candidateStartY) ||
            !double.IsFinite(candidateEndX) || !double.IsFinite(candidateEndY)) goto Refused;
        stage = "visible-clip";
        if (visible.Width <= 0 || visible.Height <= 0) goto Refused;
        stage = "start-hit";
        if (candidateStartX < left || candidateStartX >= right || candidateStartY < top || candidateStartY >= bottom ||
            !TryGetActualHitPlacement(candidateStartX, candidateStartY,
                out Control? hit, out _, out _, out _, completedLayoutOnly: true) || !ReferenceEquals(hit, owner.Divider)) goto Refused;
        stage = "destination-clip";
        if (candidateEndX < visibleContainer.X || candidateEndX >= visibleContainer.Right ||
            candidateEndY < visibleContainer.Y || candidateEndY >= visibleContainer.Bottom) goto Refused;
        stage = "target";
        double actualTarget = horizontal
            ? candidateEndX - grabOffset - geometry.Container.X
            : candidateEndY - grabOffset - geometry.Container.Y;
        actualTarget = Math.Clamp(actualTarget, owner.FirstPaneMinimum, geometry.MaximumFirstSize);
        if (Math.Abs(actualTarget - targetFirstSize) > 1e-6) goto Refused;
        bounds = b;
        clip = visible;
        startX = candidateStartX; startY = candidateStartY;
        endX = candidateEndX; endY = candidateEndY;
        return true;

    Refused:
        rejectionDetail = FormattableString.Invariant(
            $"stage={stage}; divider=({b.X:R},{b.Y:R},{b.Width:R},{b.Height:R}); clip=({visible.X:R},{visible.Y:R},{visible.Width:R},{visible.Height:R}); start=({candidateStartX:R},{candidateStartY:R}); end=({candidateEndX:R},{candidateEndY:R})");
        return false;
    }

    private bool TryBeginSplitCapture(SplitterControl divider, double x, double y)
    {
        long ownerAttachment = divider.Owner.AttachmentVersion;
        long dividerAttachment = divider.AttachmentVersion;
        long focusBefore = _keyboardFocusRevision;
        long inputBefore = _inputRevision;
        long interactionBefore = _interactionGeneration;
        bool changesFocus = !ReferenceEquals(_focusedControl, divider);
        bool cancelsInput = _inputOwner == InputOwner.Space || _activeCheckBox is not null && !ReferenceEquals(_activeCheckBox, divider) ||
            _activeToggleButton is not null && !ReferenceEquals(_activeToggleButton, divider) ||
            _activeRadioButton is not null && !ReferenceEquals(_activeRadioButton, divider) ||
            _activeSplitter is not null && !ReferenceEquals(_activeSplitter, divider);
        long expectedFocus = unchecked(focusBefore + (changesFocus ? 1 : 0));
        long expectedInput = unchecked(inputBefore + (changesFocus ? 1 : 0) + (changesFocus && cancelsInput ? 1 : 0));
        long expectedInteraction = unchecked(interactionBefore + (changesFocus && cancelsInput && _inputOwner != InputOwner.None ? 1 : 0));

        SetFocusedControl(divider);
        if (!IsCurrentSplitPressTarget(divider, ownerAttachment, dividerAttachment, expectedFocus, expectedInput, expectedInteraction)) return true;
        EnsureCurrent();
        if (!IsCurrentSplitPressTarget(divider, ownerAttachment, dividerAttachment, expectedFocus, expectedInput, expectedInteraction) ||
            !ReferenceEquals(HitTest(x, y), divider) || !TryGetSplitGeometry(divider, _completedBlockLayout, out SplitGeometry geometry)) return true;

        _activeControl = divider;
        _activeSplitter = divider;
        _activeAttachmentVersion = dividerAttachment;
        _splitCaptureGeometry = geometry.Capture;
        _splitterGrabOffset = divider.Owner.Orientation == SplitOrientation.LeftRight ? x - geometry.Divider.X : y - geometry.Divider.Y;
        SetInputOwner(InputOwner.Mouse);
        _nextSplitOperationIdentity = unchecked(_nextSplitOperationIdentity + 1);
        if (_nextSplitOperationIdentity <= 0) _nextSplitOperationIdentity = 1;
        _activeSplitOperationIdentity = _nextSplitOperationIdentity;
        long captureInteraction = _interactionGeneration;
        bool IsOriginalSplitCapture() => !_disposed && _inputOwner == InputOwner.Mouse &&
            ReferenceEquals(_activeSplitter, divider) && ReferenceEquals(_activeControl, divider) &&
            _activeAttachmentVersion == dividerAttachment && _interactionGeneration == captureInteraction;
        void RetireOriginalSplitCapture()
        {
            if (!IsOriginalSplitCapture()) return;
            ClearSplitCapture();
            _activeControl = null;
            _activeAttachmentVersion = 0;
            _inputRevision = unchecked(_inputRevision + 1);
            SetInputOwner(InputOwner.None);
            long retiredInteraction = _interactionGeneration;
            if (!ClearActivePathForSplitRelease(retiredInteraction) || _disposed ||
                _inputOwner != InputOwner.None || _interactionGeneration != retiredInteraction ||
                _activeControl is not null || _activeSplitter is not null) return;
            _releaseContentPointerCapture?.Invoke();
        }
        SetActivePath(divider);
        if (_disposed || _interactionGeneration != captureInteraction || _keyboardFocusRevision != expectedFocus ||
            _inputRevision != expectedInput || !ReferenceEquals(_focusedControl, divider) || !ReferenceEquals(_activeSplitter, divider) ||
            !IsCurrentSplitCapture(divider, dividerAttachment, _splitCaptureGeometry))
        { RetireOriginalSplitCapture(); return true; }
        EnsureCurrent();
        if (!_disposed && _interactionGeneration == captureInteraction && _keyboardFocusRevision == expectedFocus &&
            _inputRevision == expectedInput && ReferenceEquals(_activeSplitter, divider) &&
            TryGetSplitGeometry(divider, _completedBlockLayout, out SplitGeometry current) && current.Capture == _splitCaptureGeometry &&
            ReferenceEquals(HitTest(x, y), divider)) return true;
        RetireOriginalSplitCapture();
        return true;
    }

    private bool IsCurrentSplitPressTarget(SplitterControl divider, long ownerAttachment, long dividerAttachment,
        long focusRevision, long inputRevision, long interactionGeneration) =>
        !_disposed && !divider.IsDisposed && !divider.Owner.IsDisposed && divider.AttachmentVersion == dividerAttachment &&
        divider.Owner.AttachmentVersion == ownerAttachment && divider.Owner.CanResize && IsInRoot(divider) &&
        _keyboardFocusRevision == focusRevision && _inputRevision == inputRevision && _interactionGeneration == interactionGeneration &&
        ReferenceEquals(_focusedControl, divider);

    private bool IsCurrentSplitCapture(SplitterControl divider, long attachmentVersion, SplitCaptureGeometry capture) =>
        !divider.IsDisposed && divider.AttachmentVersion == attachmentVersion && divider.Owner.CanResize &&
        divider.Owner.AttachmentVersion == capture.ContainerAttachment && divider.AttachmentVersion == capture.DividerAttachment &&
        divider.Owner.ConfigurationRevision == capture.ConfigurationRevision && IsInRoot(divider);

    private void SetSplitPreferredFromPointer(SplitterControl divider, SplitGeometry geometry, double x, double y)
    {
        if (TryGetPreferredAtPointer(divider, geometry, x, y, _splitterGrabOffset, out double desired))
            SetSplitPreferredFromSize(divider, desired, geometry);
    }

    private void SetSplitPreferredFromSize(SplitterControl divider, double value, SplitGeometry geometry)
    {
        if (!double.IsFinite(value) || geometry.MaximumFirstSize < divider.Owner.FirstPaneMinimum) return;
        value = Math.Clamp(value, divider.Owner.FirstPaneMinimum, geometry.MaximumFirstSize);
        if (Math.Abs(value - geometry.UsedFirstSize) <= 1e-9) return;
        if (value == divider.Owner.PreferredFirstSize) return;
        long attachment = divider.AttachmentVersion;
        long containerAttachment = divider.Owner.AttachmentVersion;
        SplitCaptureGeometry capture = _splitCaptureGeometry;
        long currentRevision = divider.Owner.ConfigurationRevision;
        if (_disposed || divider.IsDisposed || divider.AttachmentVersion != attachment ||
            !divider.Owner.IsCurrent(containerAttachment, currentRevision)) return;
        long expectedRevision = unchecked(currentRevision + 1);
        if (ReferenceEquals(_activeSplitter, divider) && _splitCaptureGeometry == capture)
            _splitCaptureGeometry = capture with { ConfigurationRevision = expectedRevision };
        if (!_disposed && !divider.IsDisposed && divider.AttachmentVersion == attachment &&
            divider.Owner.IsCurrent(containerAttachment, currentRevision))
            _ = divider.Owner.SetPreferredFromInput(value, expectedRevision);
    }

    private static bool TryGetPreferredAtPointer(SplitterControl divider, SplitGeometry geometry, double x, double y,
        double grabOffset, out double preferred)
    {
        bool horizontal = divider.Owner.Orientation == SplitOrientation.LeftRight;
        double coordinate = horizontal ? x : y;
        double origin = horizontal ? geometry.Container.X : geometry.Container.Y;
        double desired = coordinate - grabOffset - origin;
        if (!double.IsFinite(desired) || geometry.MaximumFirstSize < divider.Owner.FirstPaneMinimum)
        { preferred = 0; return false; }
        preferred = Math.Clamp(desired, divider.Owner.FirstPaneMinimum, geometry.MaximumFirstSize);
        return true;
    }

    private bool ClearActivePathForSplitRelease(long interactionGeneration)
    {
        foreach (UiElement element in _elements)
        {
            if (_disposed || _interactionGeneration != interactionGeneration || _inputOwner != InputOwner.None ||
                _activeControl is not null || _activeSplitter is not null) return false;
            if (element.IsDisposed || !IsInRoot(element)) continue;
            if (!element.IsActive) continue;
            SetElementState(element, active: false);
            if (_disposed || _interactionGeneration != interactionGeneration || _inputOwner != InputOwner.None ||
                _activeControl is not null || _activeSplitter is not null) return false;
        }
        return true;
    }

    private bool IsSplitReleaseContinuationCurrent(SplitterControl divider, long dividerAttachment, long ownerAttachment,
        SplitCaptureGeometry capture, long interactionGeneration, long focusRevision, long inputRevision) =>
        !_disposed && !divider.IsDisposed && !divider.Owner.IsDisposed && divider.AttachmentVersion == dividerAttachment &&
        divider.Owner.AttachmentVersion == ownerAttachment && divider.Owner.CanResize && IsInRoot(divider) &&
        _controls.Contains(divider, ReferenceEqualityComparer.Instance) && HasPlacement(divider) &&
        ReferenceEquals(_focusedControl, divider) && _keyboardFocusRevision == focusRevision &&
        _inputRevision == inputRevision && _interactionGeneration == interactionGeneration && _inputOwner == InputOwner.None &&
        _activeControl is null && _activeSplitter is null && divider.Owner.ConfigurationRevision == capture.ConfigurationRevision;

    private void ClearSplitCapture(bool completedPointerUp = false)
    {
        if (completedPointerUp && _activeSplitOperationIdentity > 0)
            _lastSplitReleasedOperationIdentity = _activeSplitOperationIdentity;
        _activeSplitter = null; _splitCaptureGeometry = default; _splitterGrabOffset = 0;
        _activeSplitOperationIdentity = 0;
    }

    private readonly record struct SplitCaptureGeometry(long ContainerAttachment, long DividerAttachment,
        long ConfigurationRevision, LogicalBounds ContainerContent);
    private readonly record struct SplitGeometry(LogicalBounds Container, LogicalBounds Divider, LogicalBounds Clip,
        double UsedFirstSize, double MaximumFirstSize, SplitCaptureGeometry Capture);

    private HashSet<UiElement> GetHoveredElementsAt(double x, double y)
    {
        bool inside = double.IsFinite(x) && double.IsFinite(y) && _viewport.Contains(x, y);
        UiElement? target = inside ? HitTest(x, y) : null;
        var hovered = new HashSet<UiElement>(ReferenceEqualityComparer.Instance);
        if (target is not null)
            for (UiElement? current = target; current is not null; current = current.Parent)
                hovered.Add(current);
        else if (inside) hovered.Add(_root);
        return hovered;
    }

    private bool SetHoverAt(double x, double y)
    {
        HashSet<UiElement> hovered = GetHoveredElementsAt(x, y);
        bool changed = false;
        // Compare the whole path before state changes can notify the host.
        foreach (var element in _elements)
            if (element.IsHovered != hovered.Contains(element)) changed = true;
        foreach (var element in _elements) SetElementState(element, hovered: hovered.Contains(element));
        return changed;
    }

    private bool SetHoverAtForToggle(double x, double y, Func<bool> continuationCurrent)
    {
        HashSet<UiElement> hovered = GetHoveredElementsAt(x, y);
        UiElement[] elements = _elements;
        foreach (UiElement element in elements)
        {
            if (!continuationCurrent()) return false;
            if (!element.IsDisposed && IsInRoot(element)) SetElementState(element, hovered: hovered.Contains(element));
            if (!continuationCurrent()) return false;
        }
        return continuationCurrent();
    }

    private bool ClearHoverForToggle(Func<bool> continuationCurrent)
    {
        foreach (UiElement element in _elements.ToArray())
        {
            if (!continuationCurrent()) return false;
            if (!element.IsDisposed && IsInRoot(element)) SetElementState(element, hovered: false);
            if (!continuationCurrent()) return false;
        }
        return continuationCurrent();
    }

    private void ClearHover()
    {
        foreach (var element in _elements) SetElementState(element, hovered: false);
    }

    private bool SetFocusedControl(Control? control, NumericFocusDisposition disposition = NumericFocusDisposition.Commit,
        long menuOperationSerial = 0, long menuRegistrationId = 0, ToolBarStamp? toolbarRequest = null,
        Func<bool>? targetAuthority = null, DataGridFocusAdmission? gridFocusAdmission = null)
    {
        DataGrid? requestedGrid = gridFocusAdmission?.Grid ?? (control is null ? null : FindDataGrid(control));
        bool requestedGridEditor = gridFocusAdmission is null && control is not null && requestedGrid?.OwnsEditor(control, out _, out _) == true;
        long requestedGridDisableRevision = requestedGrid?.DisableRevision ?? 0;
        long requestedGridAttachment = requestedGrid?.AttachmentVersion ?? 0;
        bool RequestedGridCurrent() => gridFocusAdmission is { } exactGrid
            ? exactGrid.IsCurrent() && requestedGrid is { IsDisposed: false } && requestedGrid.DisableRevision == requestedGridDisableRevision &&
                requestedGrid.AttachmentVersion == requestedGridAttachment
            : !requestedGridEditor || requestedGrid is { IsDisposed: false } &&
                requestedGrid.DisableRevision == requestedGridDisableRevision && requestedGrid.AttachmentVersion == requestedGridAttachment &&
                IsEnabled(requestedGrid) && control is not null && requestedGrid.OwnsEditor(control, out _, out _);
        bool TargetAuthorityCurrent() => (targetAuthority?.Invoke() ?? true) && RequestedGridCurrent();
        if (!TargetAuthorityCurrent() || control is not null && FocusAdmission?.Invoke(control) == false) return false;
        ToolBarStamp? requestedToolBarStamp = toolbarRequest ??
            (control is Button requestedButton ? CaptureToolBarStamp(requestedButton) : null);
        ToolBar? requestedToolBar = requestedToolBarStamp?.Owner;
        bool ToolBarTargetCurrent() => requestedToolBarStamp is not { } stamp || IsToolBarStampTargetCurrent(stamp);
        if (requestedToolBarStamp is { } sourceStamp && !IsToolBarStampSourceCurrent(sourceStamp)) return false;
        bool MenuOperationCurrent() => menuOperationSerial == 0 || _menuOperationSerial == menuOperationSerial &&
            (menuRegistrationId == 0 || _menuBarRegistrationId == menuRegistrationId && control is Button menuHeader &&
                IsMenuBarHeaderControl(menuHeader));
        if (!MenuOperationCurrent() || !TargetAuthorityCurrent()) return false;
        if (control is not (Button or ToggleButton or LinkLabel or CustomControl or CheckBox or RadioButton or TextBox or TextEditor or Slider or ScrollBar or DropDownList or SplitterControl or ListViewRow) &&
            !(control is not null && FindDataGrid(control) is { } focusGrid && focusGrid.IsGridCellControl(control))) control = null;
        if (control is SplitterControl splitterTarget && !IsEnabled(splitterTarget)) control = null;
        TreeView? focusTree = null;
        TreeNode? focusTreeNode = null;
        ListBox? focusList = null;
        ListItem? focusListItem = null;
        ListView? focusListView = null;
        ListViewItem? focusListViewItem = null;
        if (control is Button treePart && TreeView.TryGetOwnedButton(treePart, out TreeView tree, out _, out bool disclosure))
        {
            focusTree = tree;
            tree.TryGetNode(treePart, out focusTreeNode, out _);
            if (!IsEnabled(tree)) control = null;
            else if (disclosure && tree.TryGetNode(treePart, out TreeNode? node, out _) && node is not null)
                control = tree.Caption(node);
        }
        else if (control is Button listPart && ListBox.TryGetOwnedButton(listPart, out ListBox list, out ListItem? item, out _))
        {
            focusList = list;
            focusListItem = item;
            if (!IsEnabled(list)) control = null;
        }
        else if (control is ListViewRow listViewPart && ListView.TryGetOwnedRow(listViewPart, out ListView view, out ListViewItem? viewItem, out bool header))
        {
            if (header) control = null;
            else { focusListView = view; focusListViewItem = viewItem; if (!IsListViewEnabled(view)) control = null; }
        }
        NumericUpDown? previousNumeric = NumericOwnerOf(_focusedControl);
        NumericUpDown? nextNumeric = NumericOwnerOf(control);
        if (previousNumeric is not null && !ReferenceEquals(previousNumeric, nextNumeric))
        {
            Control? previousFocus = _focusedControl;
            long focusRevision = _keyboardFocusRevision, inputRevision = _inputRevision, interaction = _interactionGeneration;
            long ownerAttachment = previousNumeric.AttachmentVersion;
            if (disposition == NumericFocusDisposition.Commit && previousNumeric.IsEnabled && !previousNumeric.IsDisposed &&
                previousNumeric.OwnerThreadId == _ownerThreadId && IsInRoot(previousNumeric)) previousNumeric.TryCommit();
            else if (disposition == NumericFocusDisposition.Cancel && !previousNumeric.IsDisposed &&
                previousNumeric.OwnerThreadId == _ownerThreadId) previousNumeric.CancelDraft();
            if (_disposed || previousNumeric.IsDisposed || previousNumeric.AttachmentVersion != ownerAttachment ||
                _keyboardFocusRevision != focusRevision || _interactionGeneration != interaction ||
                _inputRevision != inputRevision || !ReferenceEquals(_focusedControl, previousFocus) ||
                !MenuOperationCurrent() || !TargetAuthorityCurrent() || control is { } requested &&
                (requested.IsDisposed || !requested.IsAttached || !IsInRoot(requested))) return false;
        }
        if (control is not null && !IsInRoot(control)) control = null;
        if (gridFocusAdmission is null && control is not null && FindDataGrid(control) is { } targetGrid && targetGrid.OwnsEditor(control, out int gridRow, out int gridColumn))
        {
            if (targetGrid.HasPendingEdit && targetGrid.SelectedEditor is { } draftEditor) control = draftEditor;
            else targetGrid.SelectCell(gridRow, gridColumn);
        }
        if (!ToolBarTargetCurrent()) return false;
        if (ReferenceEquals(_focusedControl, control))
        {
            _focusedTree = focusTree;
            _focusedTreeNode = focusTreeNode;
            _focusedList = focusList;
            _focusedListItem = focusListItem;
            _focusedListView = focusListView;
            _focusedListViewItem = focusListViewItem;
            RememberFocusedTabHeader(control, replace: false);
            if (requestedToolBar is not null && control is Button sameButton) requestedToolBar.RememberFocus(sameButton);
            return true;
        }
        ClearGridClickCandidate();
        (_focusedControl as DropDownList)?.ResetTypeAhead();
        long reservedFocusRevision = unchecked(_keyboardFocusRevision + 1);
        _keyboardFocusRevision = reservedFocusRevision;
        _inputRevision++;
        long reservedInputRevision = _inputRevision;
        long interactionBeforeQueueCancel = _interactionGeneration;
        CancelQueuedDropDownRequest();
        if (_disposed || _keyboardFocusRevision != reservedFocusRevision || _inputRevision != reservedInputRevision ||
            _interactionGeneration != interactionBeforeQueueCancel || !MenuOperationCurrent()) return false;
        bool cancelInput = _inputOwner == InputOwner.Space || _activeActivatableControl is not null && !ReferenceEquals(_activeActivatableControl, control) ||
            _activeCheckBox is not null && !ReferenceEquals(_activeCheckBox, control) ||
            _activeToggleButton is not null && !ReferenceEquals(_activeToggleButton, control) ||
            _activeRadioButton is not null && !ReferenceEquals(_activeRadioButton, control) ||
            _activeListViewCaptureRow is not null && !ReferenceEquals(_activeListViewCaptureRow, control) ||
            _activeSplitter is not null && !ReferenceEquals(_activeSplitter, control);
        long expectedInputAfterCancel = unchecked(reservedInputRevision + (cancelInput ? 1 : 0));
        long expectedInteractionAfterCancel = unchecked(_interactionGeneration + (cancelInput && _inputOwner != InputOwner.None ? 1 : 0));
        if (cancelInput) CancelInput(cancelDrag: false);
        long reservedInteraction = expectedInteractionAfterCancel;
        bool ContinuationCurrent() => !_disposed && _keyboardFocusRevision == reservedFocusRevision &&
            _inputRevision == expectedInputAfterCancel && _interactionGeneration == reservedInteraction && MenuOperationCurrent() &&
            ToolBarTargetCurrent() && TargetAuthorityCurrent();
        if (!ContinuationCurrent()) return false;
        if (control is not null && (!IsInRoot(control) || !IsEnabled(control))) control = null;
        if (_focusedControl is TextEditor previousEditor)
        {
            previousEditor.FocusChanged();
            if (!ContinuationCurrent()) return false;
        }
        if (_focusedControl is TextBox previousTextBox)
        {
            previousTextBox.FocusChanged();
            if (!ContinuationCurrent()) return false;
        }
        if (_focusedControl is Button previousCalendarPart && FindCalendar(previousCalendarPart) is { } previousCalendar)
            previousCalendar.SetLogicalFocusedDate(null);
        ListBox? previousFocusList = _focusedList;
        ListView? previousFocusListView = _focusedListView;
        TreeView? previousFocusTree = _focusedTree;
        if (!ReferenceEquals(previousFocusList, focusList)) previousFocusList?.ResetTypeAhead();
        if (!ReferenceEquals(previousFocusListView, focusListView)) previousFocusListView?.ResetTypeAhead();
        if (!ReferenceEquals(previousFocusTree, focusTree)) previousFocusTree?.ResetTypeAhead();
        _focusedControl = control;
        _focusedTree = control is null ? null : focusTree;
        _focusedTreeNode = control is null ? null : focusTreeNode;
        _focusedList = control is null ? null : focusList;
        _focusedListItem = control is null ? null : focusListItem;
        _focusedListView = control is null ? null : focusListView;
        _focusedListViewItem = control is null ? null : focusListViewItem;
        if (control is Button nextCalendarPart && FindCalendar(nextCalendarPart) is { } nextCalendar &&
            nextCalendar.TryGetPartDate(nextCalendarPart, out DateOnly focusedDate) && nextCalendar.IsPartAvailable(nextCalendarPart))
            nextCalendar.OnDayFocused(focusedDate);
        if (!ContinuationCurrent()) return false;
        if (_focusedControl is TextEditor nextEditor) nextEditor.FocusChanged();
        if (!ContinuationCurrent()) return false;
        if (_focusedControl is TextBox nextTextBox) nextTextBox.FocusChanged();
        if (!ContinuationCurrent()) return false;
        _focusedAttachmentVersion = control?.AttachmentVersion ?? 0;
        RememberFocusedTabHeader(control, replace: true);
        if (!RefreshFocusStates(ContinuationCurrent)) return false;
        _changed();
        bool completed = ContinuationCurrent();
        if (completed && requestedToolBar is not null && _focusedControl is Button focusedButton)
            requestedToolBar.RememberFocus(focusedButton);
        return completed;
    }

    private bool RefreshFocusStates(Func<bool>? continuationCurrent = null)
    {
        foreach (var element in _elements)
        {
            SetElementState(element, focused: _keyboardFocused && ReferenceEquals(element, _focusedControl));
            if (continuationCurrent is not null && !continuationCurrent()) return false;
        }
        return continuationCurrent?.Invoke() ?? true;
    }

    private void SetActivePath(Control? control)
    {
        var active = new HashSet<UiElement>(ReferenceEqualityComparer.Instance);
        if (control is not null)
            for (UiElement? current = control; current is not null; current = current.Parent)
                active.Add(current);
        foreach (var element in _elements) SetElementState(element, active: active.Contains(element));
    }

    private bool SetActivePathForNumericRepeat(Control control, NumericRepeatPress press)
    {
        if (!IsNumericRepeatRawIdentity(press)) return false;
        var active = new HashSet<UiElement>(ReferenceEqualityComparer.Instance);
        for (UiElement? current = control; current is not null; current = current.Parent) active.Add(current);
        foreach (UiElement element in _elements.ToArray())
        {
            if (!IsNumericRepeatRawIdentity(press)) return false;
            if (!element.IsDisposed && IsInRoot(element)) SetElementState(element, active: active.Contains(element));
            if (!IsNumericRepeatRawIdentity(press)) return false;
        }
        return IsNumericRepeatRawIdentity(press) && IsCurrentNumericRepeatPress(press);
    }

    private bool SetActivePathForCombo(Control? control, Func<bool> continuationCurrent)
    {
        if (!continuationCurrent()) return false;
        return SetActivePathGuarded(control, continuationCurrent);
    }

    private bool SetActivePathForLink(Control? control, Func<bool> continuationCurrent)
    {
        return SetActivePathGuarded(control, continuationCurrent);
    }

    private bool SetActivePathGuarded(Control? control, Func<bool> continuationCurrent)
    {
        var active = new HashSet<UiElement>(ReferenceEqualityComparer.Instance);
        if (control is not null)
            for (UiElement? current = control; current is not null; current = current.Parent) active.Add(current);
        foreach (UiElement element in _elements.ToArray())
        {
            if (!continuationCurrent()) return false;
            if (!element.IsDisposed && IsInRoot(element)) SetElementState(element, active: active.Contains(element));
            if (!continuationCurrent()) return false;
        }
        return continuationCurrent();
    }

    private bool SetHoverAtForLink(LinkCaptureSnapshot snapshot, double x, double y)
    {
        HashSet<UiElement> hovered = GetHoveredElementsAt(x, y);
        foreach (UiElement element in _elements.ToArray())
        {
            if (!IsCurrentLinkCapture(snapshot)) return false;
            if (!element.IsDisposed && IsInRoot(element)) SetElementState(element, hovered: hovered.Contains(element));
            if (!IsCurrentLinkCapture(snapshot)) return false;
        }
        return IsCurrentLinkCapture(snapshot);
    }

    private bool ClearHoverForLink(LinkCaptureSnapshot snapshot)
    {
        foreach (UiElement element in _elements.ToArray())
        {
            if (!IsCurrentLinkCapture(snapshot)) return false;
            if (!element.IsDisposed && IsInRoot(element)) SetElementState(element, hovered: false);
            if (!IsCurrentLinkCapture(snapshot)) return false;
        }
        return IsCurrentLinkCapture(snapshot);
    }

    private LinkCaptureSnapshot? CaptureLinkOperation(InputOwner owner)
    {
        if (_activeActivatableControl is not { } link || link is not IActivationControl action ||
            !ReferenceEquals(_activeControl, link) || _inputOwner != owner) return null;
        return new LinkCaptureSnapshot(link, action, owner, _activeAttachmentVersion, _activeLinkInputRevision,
            _activeLinkFocusRevision, _activeLinkInteractionGeneration, _activeLinkEligibilityRevision);
    }

    private bool IsCurrentLinkCapture(LinkCaptureSnapshot snapshot)
    {
        Control link = snapshot.Control;
        return !_disposed && !link.IsDisposed && link.AttachmentVersion == snapshot.Attachment && link.IsAttached &&
            ReferenceEquals(_activeActivatableControl, link) && ReferenceEquals(_activeControl, link) &&
            _activeAttachmentVersion == snapshot.Attachment && _inputOwner == snapshot.Owner &&
            _activeLinkInputRevision == snapshot.InputRevision && _inputRevision == snapshot.InputRevision &&
            _activeLinkFocusRevision == snapshot.FocusRevision && _keyboardFocusRevision == snapshot.FocusRevision &&
            _activeLinkInteractionGeneration == snapshot.InteractionGeneration && _interactionGeneration == snapshot.InteractionGeneration &&
            _activeLinkEligibilityRevision == snapshot.EligibilityRevision && snapshot.Action.InputEligibilityRevision == snapshot.EligibilityRevision &&
            _controls.Contains(link, ReferenceEqualityComparer.Instance) && IsInRoot(link) && IsEnabled(link) && HasPlacement(link) &&
            !TryGetHiddenPageOwner(link, out _);
    }

    private bool IsSameLinkCapture(LinkCaptureSnapshot snapshot)
    {
        Control link = snapshot.Control;
        return !_disposed && !link.IsDisposed && link.AttachmentVersion == snapshot.Attachment &&
            ReferenceEquals(_activeActivatableControl, link) && ReferenceEquals(_activeControl, link) &&
            _activeAttachmentVersion == snapshot.Attachment && _inputOwner == snapshot.Owner &&
            _activeLinkInputRevision == snapshot.InputRevision && _inputRevision == snapshot.InputRevision &&
            _activeLinkFocusRevision == snapshot.FocusRevision && _keyboardFocusRevision == snapshot.FocusRevision &&
            _activeLinkInteractionGeneration == snapshot.InteractionGeneration && _interactionGeneration == snapshot.InteractionGeneration &&
            _activeLinkEligibilityRevision == snapshot.EligibilityRevision;
    }

    private void CancelLinkCaptureIfOwned(LinkCaptureSnapshot snapshot)
    {
        if (IsSameLinkCapture(snapshot)) CancelInput(reconciliation: true);
    }

    private bool IsLinkReleaseEligible(LinkCaptureSnapshot snapshot, long releasedInteraction, bool requireFocus)
    {
        Control link = snapshot.Control;
        return !_disposed && !link.IsDisposed && link.AttachmentVersion == snapshot.Attachment && link.IsAttached &&
            snapshot.Action.InputEligibilityRevision == snapshot.EligibilityRevision && _inputOwner == InputOwner.None &&
            _interactionGeneration == releasedInteraction && releasedInteraction == unchecked(snapshot.InteractionGeneration + 1) &&
            _keyboardFocusRevision == snapshot.FocusRevision && _inputRevision == snapshot.InputRevision &&
            _controls.Contains(link, ReferenceEqualityComparer.Instance) && IsInRoot(link) && IsEnabled(link) && HasPlacement(link) &&
            !TryGetHiddenPageOwner(link, out _) && (!requireFocus || _keyboardFocused && ReferenceEquals(_focusedControl, link));
    }

    private bool SetActivePathForMenu(Control? control, MenuInputState expected)
    {
        var active = new HashSet<UiElement>(ReferenceEqualityComparer.Instance);
        if (control is not null)
            for (UiElement? current = control; current is not null; current = current.Parent) active.Add(current);
        foreach (UiElement element in _elements.ToArray())
        {
            if (!IsMenuInputStateCurrent(expected)) return false;
            if (!element.IsDisposed && IsInRoot(element)) SetElementState(element, active: active.Contains(element));
            if (!IsMenuInputStateCurrent(expected)) return false;
        }
        return true;
    }

    private bool SetHoverAtForMenu(double x, double y, MenuInputState expected)
    {
        HashSet<UiElement> hovered = GetHoveredElementsAt(x, y);
        foreach (UiElement element in _elements.ToArray())
        {
            if (!IsMenuInputStateCurrent(expected)) return false;
            if (!element.IsDisposed && IsInRoot(element)) SetElementState(element, hovered: hovered.Contains(element));
            if (!IsMenuInputStateCurrent(expected)) return false;
        }
        return true;
    }

    private void SetElementState(UiElement element, bool? hovered = null, bool? active = null, bool? focused = null)
    {
        if (!IsInRoot(element)) return;
        if (hovered.HasValue && element.IsHovered != hovered.Value) _hoverRevision++;
        _stateMutation = true;
        try { element.SetState(hovered, active, focused); }
        finally { _stateMutation = false; }
    }

    private void SetPointer(double x, double y)
    {
        _pointerX = x;
        _pointerY = y;
        _pointerInside = double.IsFinite(x) && double.IsFinite(y);
    }

    private bool RecomputeHover() => _pointerInside ? SetHoverAt(_pointerX, _pointerY) : ClearHoverChanged();

    private bool ClearHoverChanged()
    {
        bool changed = _elements.Any(element => element.IsHovered);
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
        for (var i = _placements.Count - 1; i >= 0; i--)
        {
            Control control = _placements[i].Control;
            if (!IsVisibleForInput(control) || !_placements[i].Bounds.Contains(x, y) || !_placements[i].Clip.Contains(x, y)) continue;
            if (pointerAction && control is Label { Target: null }) continue;
            return control;
        }
        return null;
    }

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
        bool hitEnabled = hit is not null && IsEnabled(hit);
        if (!hitEnabled && hit is ListViewRow headerRow &&
            ListView.TryGetOwnedRow(headerRow, out ListView headerOwner, out _, out bool isHeader) && isHeader)
            hitEnabled = headerRow.IsEnabled && IsListViewEnabled(headerOwner);
        if (hit is null || !hitEnabled || !IsVisibleForInput(hit) || !IsPlacementHit(hit, x, y)) return false;
        UiElement? target = ResolveMiddleClickElement(hit);
        if (target is null || target.IsDisposed || !IsInRoot(target) ||
            !_elements.Contains(target, ReferenceEqualityComparer.Instance) || !target.IsEnabled ||
            !IsVisible(target) || HasDisabledControlAncestor(target) || TryGetHiddenPageOwner(target, out _)) return false;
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
        if (hit is ListViewRow && ListView.TryGetOwnedRow(hit, out ListView view, out _, out _))
            return view;
        if (hit is SplitterControl splitter) return splitter.Owner;
        if (FindDataGrid(hit) is { } grid && grid.OwnsEditor(hit, out _, out _)) return grid;
        if (FindPropertyGrid(hit) is { } propertyGrid && propertyGrid.OwnsPart(hit))
            return propertyGrid;
        if (hit is ScrollBar gridBar && FindDataGridScrollOwner(gridBar) is { } scrollGrid && scrollGrid.OwnsScrollInputPart(gridBar))
            return scrollGrid;
        if (hit is Control fieldPart && FindColourField(fieldPart) is { } colourOwner && colourOwner.OwnsPart(fieldPart))
            return colourOwner;
        if (hit is not Button button) return hit.GetType().IsPublic ? hit : null;
        if (TreeView.TryGetOwnedButton(button, out TreeView tree, out _, out _)) return tree;
        if (ListBox.TryGetOwnedButton(button, out ListBox list, out _, out _)) return list;
        if (TabView.TryGetOwnedHeaderIndex(button, out TabView tab, out _) || TabView.TryGetCloseButtonOwner(button, out tab, out _))
            return tab;
        if (TryGetTabHeaderStripOwner(button, out tab)) return tab;
        if (button.Parent is UiElement owner &&
            (owner is Calendar calendar && calendar.OwnsPart(button) || owner is DatePicker datePicker && ReferenceEquals(datePicker.Part, button) ||
             owner is ComboBox combo && combo.OwnsPart(button) || owner is NumericUpDown numeric && numeric.OwnsPart(button) ||
             owner is DomainUpDown domain && domain.OwnsPart(button))) return owner;
        return button.GetType().IsPublic ? button : null;
    }

    private static PropertyGrid? FindPropertyGrid(UiElement element)
    {
        for (UiNode? current = element; current is not null; current = current.Parent)
            if (current is PropertyGrid grid) return grid;
        return null;
    }

    private static ColourField? FindColourField(Control control)
    {
        for (UiNode? current = control; current is not null; current = current.Parent)
            if (current is ColourField field) return field;
        return null;
    }

    internal bool TryHitTestPreviewElement(double x, double y, LogicalBounds viewport, out UiElement? target)
    {
        VerifyOwnerThread();
        ThrowIfDisposed();
        if (!double.IsFinite(x) || !double.IsFinite(y) || !viewport.Contains(x, y) || _updating || _modelDirty || _stateChanged ||
            !_usesBlockLayout || _completedBlockLayout is not { } layout)
        { target = null; return false; }
        for (int i = layout.PaintOrder.Count - 1; i >= 0; i--)
        {
            LayoutPaintEntry entry = layout.PaintOrder[i];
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
        if (pressed && _tabReorderPress is { Dragged: true } reorderPress && ReferenceEquals(button, reorderPress.Header)) return;
        if (pressed) button.Press(); else button.Release(activate: false);
    }

    private bool ReconcileMouseButtonPressed()
    {
        if (_disposed) return false;
        if (_tabReorderPress is { } reorderPress)
        {
            if (!_updating && !IsCurrentTabReorderPress(reorderPress))
            {
                CancelInput(reconciliation: true);
                if (_disposed || _tabReorderPress is not null) return false;
            }
            if (reorderPress.Dragged) return !_disposed;
        }
        if (_activeListViewHeaderClickCapture is { } headerClickCapture)
        {
            if (!_updating && !IsCurrentListViewHeaderClick(headerClickCapture))
            {
                CancelInput(reconciliation: true);
                if (_disposed || _activeListViewHeaderClickCapture is not null) return false;
            }
            return !_disposed;
        }
        if (_activeListViewResizeCapture is { } resizeCapture)
        {
            if (!resizeCapture.Operation.IsActive) ClearRetiredListViewResizeCapture(resizeCapture);
            else if (!_updating && !IsCurrentListViewResizeCapture(resizeCapture))
            {
                CancelInput(reconciliation: true);
                if (_disposed || _activeListViewResizeCapture is not null) return false;
            }
            return !_disposed;
        }
        if (_inputOwner == InputOwner.Mouse && ((_activeNumericCapture is not null && !IsCurrentActiveNumericCapture()) || !IsCurrentActiveComboCapture()))
        {
            CancelInput(reconciliation: true);
            return !_disposed;
        }
        if (_inputOwner == InputOwner.Mouse && _activeLabel is { } label && _activeLabelTarget is { } labelTarget &&
            !IsCurrentLabelCapture(label, labelTarget, _activeLabelAttachmentVersion,
                _activeLabelTargetAttachmentVersion, _activeLabelAssociationGeneration))
        {
            CancelInput(reconciliation: true);
            return !_disposed;
        }
        if (_inputOwner == InputOwner.Mouse && _activeCheckBox is { } checkBox)
        {
            if (!ReferenceEquals(_activeControl, checkBox) || checkBox.AttachmentVersion != _activeAttachmentVersion ||
                !_controls.Contains(checkBox, ReferenceEqualityComparer.Instance) || !IsInRoot(checkBox) ||
                !IsEnabled(checkBox) || !HasPlacement(checkBox) || TryGetHiddenPageOwner(checkBox, out _))
            {
                CancelInput(reconciliation: true);
                return !_disposed;
            }
            bool pressedCheckBox = _pointerInside && _viewport.Contains(_pointerX, _pointerY) && IsPlacementHit(checkBox, _pointerX, _pointerY);
            bool previousStateMutation = _stateMutation;
            _stateMutation = true;
            try { checkBox.SetPressed(pressedCheckBox); }
            finally { _stateMutation = previousStateMutation; }
            return !_disposed;
        }
        if (_inputOwner == InputOwner.Mouse && _activeToggleButton is { } toggle)
        {
            ToggleCapture capture = CurrentToggleCapture(toggle);
            if (!IsCurrentToggleCapture(capture)) { CancelToggleCaptureIfOwned(capture); return !_disposed; }
            bool togglePressed = _pointerInside && _viewport.Contains(_pointerX, _pointerY) && IsPlacementHit(toggle, _pointerX, _pointerY);
            toggle.SetPressed(togglePressed);
            if (!IsCurrentToggleCapture(capture)) CancelToggleCaptureIfOwned(capture);
            return !_disposed;
        }
        if (_inputOwner == InputOwner.Mouse && _activeRadioButton is { } radio)
        {
            if (!ReferenceEquals(_activeControl, radio) || radio.AttachmentVersion != _activeAttachmentVersion ||
                !_controls.Contains(radio, ReferenceEqualityComparer.Instance) || !IsInRoot(radio) ||
                !IsEnabled(radio) || !HasPlacement(radio) || TryGetHiddenPageOwner(radio, out _))
            {
                CancelInput(reconciliation: true);
                return !_disposed;
            }
            bool radioPressed = _pointerInside && _viewport.Contains(_pointerX, _pointerY) && IsPlacementHit(radio, _pointerX, _pointerY);
            bool previousMutation = _stateMutation;
            _stateMutation = true;
            try { radio.SetPressed(radioPressed); }
            finally { _stateMutation = previousMutation; }
            return !_disposed;
        }
        if (_inputOwner == InputOwner.Mouse && _activeActivatableControl is not null)
        {
            LinkCaptureSnapshot? linkSnapshot = CaptureLinkOperation(InputOwner.Mouse);
            if (linkSnapshot is not { } linkOperation || !IsCurrentLinkCapture(linkOperation))
            {
                if (linkSnapshot is { } staleLink) CancelLinkCaptureIfOwned(staleLink);
                else CancelInput(reconciliation: true);
                return !_disposed;
            }
            Control link = linkOperation.Control;
            bool linkPressed = _pointerInside && _viewport.Contains(_pointerX, _pointerY) && IsPlacementHit(link, _pointerX, _pointerY);
            bool previousMutation = _stateMutation;
            _stateMutation = true;
            try { if (IsCurrentLinkCapture(linkOperation)) linkOperation.Action.SetPressed(linkPressed); }
            finally { _stateMutation = previousMutation; }
            return !_disposed;
        }
        if (_inputOwner == InputOwner.Mouse && _activeControl is ListViewRow listViewRow)
        {
            ListViewCaptureToken? captured = CurrentListViewCaptureToken();
            if (captured is not { } token || !ReferenceEquals(token.Row, listViewRow) || !IsStillOwned(token))
            { if (captured is { } stale) CancelListViewCaptureIfOwned(stale); return !_disposed; }
            bool rowPressed = _pointerInside && _viewport.Contains(_pointerX, _pointerY) && IsPlacementHit(listViewRow, _pointerX, _pointerY);
            bool mutation = _stateMutation; _stateMutation = true;
            try { listViewRow.SetPressed(rowPressed); }
            finally { _stateMutation = mutation; }
            if (!IsStillOwned(token)) CancelListViewCaptureIfOwned(token);
            return !_disposed;
        }
        if (_inputOwner != InputOwner.Mouse || _activeButton is not { } button) return true;
        if (!ReferenceEquals(_activeControl, button) || button.AttachmentVersion != _activeAttachmentVersion ||
            !IsCurrentTabHeaderGesture(_activeTabHeaderGesture) || !IsCurrentActiveButtonToolBar(button) ||
            !_controls.Contains(button, ReferenceEqualityComparer.Instance) || !IsInRoot(button) ||
            !IsEnabled(button) || !HasPlacement(button) || !IsCurrentActiveTreeCapture() || !IsCurrentActiveListCapture())
        {
            CancelInput(reconciliation: true);
            return !_disposed;
        }

        ControlPlacement placement = _placements.First(item => ReferenceEquals(item.Control, button));
        bool pressed = _pointerInside && (!_hasHostViewport || _viewport.Contains(_pointerX, _pointerY)) &&
            placement.Bounds.Contains(_pointerX, _pointerY) && placement.Clip.Contains(_pointerX, _pointerY);
        bool wasStateMutation = _stateMutation;
        _stateMutation = true;
        try { SetPressed(button, pressed); }
        finally { _stateMutation = wasStateMutation; }
        return !_disposed;
    }

    private bool IsCurrentTabPageRemovalReceipt(TabPageRemovalFocusReceipt receipt, bool checkInput)
    {
        bool headerCurrent = receipt.Header.AttachmentVersion == unchecked(receipt.HeaderAttachment + 1) &&
            (receipt.Header.IsDisposed || receipt.Header.Parent is null);
        bool closeButtonCurrent = receipt.CloseButton.AttachmentVersion == unchecked(receipt.CloseButtonAttachment + 1) &&
            (receipt.CloseButton.IsDisposed || receipt.CloseButton.Parent is null);
        bool priorFocusCurrent = ReferenceEquals(_focusedControl, receipt.PriorFocus) &&
            (ReferenceEquals(receipt.PriorFocus, receipt.Header) || ReferenceEquals(receipt.PriorFocus, receipt.CloseButton) ? receipt.PriorFocus.IsDisposed :
                !receipt.PriorFocus.IsDisposed && receipt.PriorFocus.OwnerThreadId is null &&
                receipt.PriorFocus.AttachmentVersion == unchecked(receipt.PriorFocusAttachment + 1));
        return !_disposed && _tabPageRemovalFocusReceipt?.Identity == receipt.Identity && !receipt.Owner.IsDisposed &&
            !receipt.Root.IsDisposed && ReferenceEquals(receipt.Root, _root) && receipt.Owner.OwnerThreadId == _ownerThreadId &&
            receipt.Owner.AttachmentVersion == receipt.OwnerAttachment && receipt.Root.AttachmentVersion == receipt.RootAttachment &&
            IsInRoot(receipt.Owner) && !receipt.Owner.IsPageMutationInProgress && receipt.Owner.SelectionRevision == receipt.SelectionRevision &&
            receipt.Owner.StructureRevision == receipt.StructureRevision &&
            !receipt.Page.IsDisposed && receipt.Page.AttachmentVersion == unchecked(receipt.PageAttachment + 1) && receipt.Page.Parent is null &&
            headerCurrent && closeButtonCurrent && _keyboardFocusRevision == receipt.FocusRevision && priorFocusCurrent &&
            (!checkInput || _inputRevision == receipt.InputRevision && (int)_inputOwner == receipt.InputOwner &&
                _interactionGeneration == receipt.InteractionGeneration);
    }

    private bool IsTabPageRemovalFocusBaseline(TabPageRemovalFocusReceipt receipt, bool checkInput = true)
    {
        bool baseline = !_disposed && _tabPageRemovalFocusReceipt?.Identity == receipt.Identity && !receipt.Owner.IsDisposed &&
            !receipt.Root.IsDisposed && ReferenceEquals(receipt.Root, _root) && receipt.Owner.OwnerThreadId == _ownerThreadId &&
            receipt.Owner.AttachmentVersion == receipt.OwnerAttachment && receipt.Root.AttachmentVersion == receipt.RootAttachment &&
            IsInRoot(receipt.Owner) && _keyboardFocusRevision == receipt.FocusRevision &&
            ReferenceEquals(_focusedControl, receipt.PriorFocus) &&
            (ReferenceEquals(receipt.PriorFocus, receipt.Header) || ReferenceEquals(receipt.PriorFocus, receipt.CloseButton) || !receipt.PriorFocus.IsDisposed) &&
            (!checkInput || _inputRevision == receipt.InputRevision && (int)_inputOwner == receipt.InputOwner &&
                _interactionGeneration == receipt.InteractionGeneration);
        return baseline && (receipt.Owner.IsPageMutationInProgress || IsCurrentTabPageRemovalReceipt(receipt, checkInput));
    }

    private ToggleCapture CurrentToggleCapture(ToggleButton button) => new(button, _inputOwner,
        _activeAttachmentVersion, _activeToggleFocusRevision, _activeToggleInputRevision, _activeToggleInteractionGeneration, _activeToggleCaptureId);

    private bool IsCurrentToggleCapture(ToggleCapture capture) => !_disposed && capture.Owner == _inputOwner &&
        ReferenceEquals(_activeToggleButton, capture.Button) && ReferenceEquals(_activeControl, capture.Button) &&
        _activeAttachmentVersion == capture.AttachmentVersion && _activeToggleFocusRevision == capture.FocusRevision &&
        _activeToggleInputRevision == capture.InputRevision && _activeToggleInteractionGeneration == capture.InteractionGeneration &&
        _activeToggleCaptureId == capture.CaptureId &&
        _keyboardFocusRevision == capture.FocusRevision && _inputRevision == capture.InputRevision &&
        _interactionGeneration == capture.InteractionGeneration && IsCurrentKeyboardTarget(capture.Button, capture.AttachmentVersion);

    private void RetireFailedToggleGesture(ToggleCapture? capture)
    {
        if (capture is not { } retired || retired.CaptureId == 0 || retired.Button.IsDisposed) return;
        if (ReferenceEquals(_activeToggleButton, retired.Button) && _activeToggleCaptureId == retired.CaptureId)
            CancelToggleCaptureIfOwned(retired);
        else if (!ReferenceEquals(_activeToggleButton, retired.Button) && retired.Button.IsAttached && IsInRoot(retired.Button))
            retired.Button.SetPressed(false);
    }

    private void CancelToggleCaptureIfOwned(ToggleCapture capture)
    {
        if (!_disposed && ReferenceEquals(_activeToggleButton, capture.Button) &&
            _activeToggleCaptureId == capture.CaptureId) CancelInput(reconciliation: true);
    }

    private void BeginToggleCapture(ToggleButton button, InputOwner owner, long focusRevision)
    {
        long attachment = button.AttachmentVersion;
        SetInputOwner(owner);
        _activeControl = button;
        _activeAttachmentVersion = attachment;
        _activeToggleButton = button;
        _activeToggleFocusRevision = focusRevision;
        _activeToggleInputRevision = _inputRevision;
        _activeToggleInteractionGeneration = _interactionGeneration;
        unchecked { _activeToggleCaptureId = ++_nextToggleCaptureId; }
        ToggleCapture capture = CurrentToggleCapture(button);
        if (!SetActivePathForCombo(button, () => IsCurrentToggleCapture(capture)))
        { CancelToggleCaptureIfOwned(capture); return; }
        button.SetPressed(true);
        if (!IsCurrentToggleCapture(capture)) CancelToggleCaptureIfOwned(capture);
    }

    private bool IsCurrentToggleRelease(ToggleButton button, ToggleCapture capture, long releasedInteraction) =>
        !_disposed && !button.IsDisposed && button.IsAttached && _controls.Contains(button, ReferenceEqualityComparer.Instance) &&
        button.AttachmentVersion == capture.AttachmentVersion && _inputOwner == InputOwner.None &&
        _activeToggleButton is null && _activeControl is null && _interactionGeneration == releasedInteraction &&
        _keyboardFocusRevision == capture.FocusRevision && _inputRevision == capture.InputRevision;

    private bool TryGetLabelTarget(Label label, out Control? target, out long labelVersion,
        out long targetVersion, out long generation)
    {
        target = null; labelVersion = targetVersion = generation = 0;
        if (label.IsDisposed || !_controls.Contains(label, ReferenceEqualityComparer.Instance) || !IsInRoot(label) ||
            !label.IsEnabled || !HasPlacement(label) || TryGetHiddenPageOwner(label, out _)) return false;
        UiElement? association = label.Target;
        Control? candidate = association switch
        {
            NumericUpDown numeric => numeric.Editor,
            ComboBox combo => combo.Editor,
            Control control => control,
            _ => null
        };
        bool supported = association is CheckBox or RadioButton or TextBox or TextEditor or Slider or Button or DropDownList or NumericUpDown or ComboBox;
        if (!supported || candidate is null || candidate is not (CheckBox or RadioButton or TextBox or TextEditor or Slider or Button or DropDownList) ||
            !_controls.Contains(candidate, ReferenceEqualityComparer.Instance) || !IsInRoot(candidate) ||
            candidate.OwnerThreadId != _ownerThreadId || candidate.IsDisposed || !IsEnabled(candidate) ||
            !HasPlacement(candidate) || TryGetHiddenPageOwner(candidate, out _)) return false;
        if (association is NumericUpDown owner && (owner.IsDisposed || !owner.OwnerThreadId.HasValue || owner.OwnerThreadId != _ownerThreadId ||
            !_elements.Contains(owner, ReferenceEqualityComparer.Instance) || !IsInRoot(owner) || !owner.IsEnabled ||
            !owner.IsEditor((TextBox)candidate))) return false;
        if (association is ComboBox comboOwner && (comboOwner.IsDisposed || !comboOwner.OwnerThreadId.HasValue || comboOwner.OwnerThreadId != _ownerThreadId ||
            !_elements.Contains(comboOwner, ReferenceEqualityComparer.Instance) || !IsInRoot(comboOwner) || !comboOwner.IsEnabled ||
            !comboOwner.PartsAlive || !comboOwner.IsEditor((TextBox)candidate))) return false;
        labelVersion = label.AttachmentVersion;
        targetVersion = candidate.AttachmentVersion;
        generation = label.AssociationGeneration;
        if (!label.IsAttached || !candidate.IsAttached || label.AttachmentVersion != labelVersion ||
            candidate.AttachmentVersion != targetVersion || !ReferenceEquals(label.Target, association) ||
            label.AssociationGeneration != generation) return false;
        target = candidate;
        return true;
    }

    private bool IsCurrentLabelTarget(Label label, Control target, long labelVersion, long targetVersion, long generation)
    {
        UiElement? association = label.Target;
        bool associationMatches = association switch
        {
            NumericUpDown owner => target is TextBox editor && owner.IsEditor(editor),
            ComboBox owner => target is TextBox editor && owner.IsEditor(editor),
            _ => ReferenceEquals(association, target)
        };
        if (_disposed || label.IsDisposed || !_controls.Contains(label, ReferenceEqualityComparer.Instance) || !IsInRoot(label) ||
            label.OwnerThreadId != _ownerThreadId || label.AttachmentVersion != labelVersion || !label.IsAttached ||
            !label.IsEnabled || !HasPlacement(label) || TryGetHiddenPageOwner(label, out _) ||
            !associationMatches || label.AssociationGeneration != generation ||
            target is not (CheckBox or RadioButton or TextBox or TextEditor or Slider or Button or DropDownList) ||
            !_controls.Contains(target, ReferenceEqualityComparer.Instance) || !IsInRoot(target) ||
            target.OwnerThreadId != _ownerThreadId || target.IsDisposed || target.AttachmentVersion != targetVersion ||
            !target.IsAttached || !IsEnabled(target) || !HasPlacement(target) || TryGetHiddenPageOwner(target, out _)) return false;
        if (label.Target is NumericUpDown numeric && (target is not TextBox numericEditor || !numeric.IsEditor(numericEditor) || numeric.IsDisposed ||
            !_elements.Contains(numeric, ReferenceEqualityComparer.Instance) || !numeric.OwnerThreadId.HasValue || !IsInRoot(numeric) || !numeric.IsEnabled)) return false;
        if (label.Target is ComboBox combo && (target is not TextBox comboEditor || !combo.IsEditor(comboEditor) || combo.IsDisposed || !combo.PartsAlive ||
            !_elements.Contains(combo, ReferenceEqualityComparer.Instance) || !combo.OwnerThreadId.HasValue || !IsInRoot(combo) || !combo.IsEnabled)) return false;
        return true;
    }

    private bool IsCurrentLabelContinuation(Label label, Control target, long labelVersion, long targetVersion,
        long generation, long interactionGeneration) =>
        _inputOwner == InputOwner.None && _interactionGeneration == interactionGeneration &&
        IsCurrentLabelTarget(label, target, labelVersion, targetVersion, generation);

    private bool TryToggleFromLabel(CheckBox checkBox, Label label, long labelVersion, long targetVersion,
        long generation, long interactionGeneration)
    {
        if (_semanticInvocation || !IsCurrentLabelContinuation(label, checkBox, labelVersion, targetVersion,
            generation, interactionGeneration) || !ReferenceEquals(_focusedControl, checkBox)) return false;
        _semanticInvocation = true;
        try
        {
            if (!IsCurrentLabelContinuation(label, checkBox, labelVersion, targetVersion, generation,
                interactionGeneration) || !ReferenceEquals(_focusedControl, checkBox)) return false;
            checkBox.ToggleFromInput();
            return true;
        }
        finally { _semanticInvocation = false; }
    }

    private bool IsCurrentLabelCapture(Label label, Control target, long labelVersion, long targetVersion, long generation) =>
        _inputOwner == InputOwner.Mouse && ReferenceEquals(_activeLabel, label) && ReferenceEquals(_activeLabelTarget, target) &&
        ReferenceEquals(_activeControl, label) && _activeAttachmentVersion == labelVersion &&
        IsCurrentLabelTarget(label, target, labelVersion, targetVersion, generation);

    private bool IsCurrentRadioLabelCapture(Label label, RadioButton target, long labelVersion, long targetVersion,
        long generation, long groupRevision, long focusRevision, long interactionGeneration, long inputRevision) =>
        _inputOwner == InputOwner.Mouse && _keyboardFocusRevision == focusRevision &&
        _interactionGeneration == interactionGeneration && _inputRevision == inputRevision &&
        TryGetRadioGroupRevision(target, targetVersion, out long currentGroupRevision) && currentGroupRevision == groupRevision &&
        IsCurrentLabelCapture(label, target, labelVersion, targetVersion, generation);

    private void ClearLabelCapture()
    {
        Label? label = _activeLabel;
        _activeLabel = null;
        _activeLabelTarget = null;
        _activeLabelAttachmentVersion = _activeLabelTargetAttachmentVersion = _activeLabelAssociationGeneration = 0;
        _activeLabelTargetGroupRevision = _activeLabelFocusRevision = _activeLabelInteractionGeneration = _activeLabelInputRevision = 0;
        _activeControl = null;
        SetInputOwner(InputOwner.None);
        if (label is not null && IsInRoot(label)) SetElementState(label, active: false);
    }

    private void SetInputOwner(InputOwner owner)
    {
        if (owner == InputOwner.None) _activeDomainUpDownSpinnerPress = null;
        if (_inputOwner == owner) return;
        if (owner == InputOwner.None) _activeDisableRevisionStamp = null;
        _inputOwner = owner;
        unchecked { _interactionGeneration++; }
    }

    private void RefreshActivePath()
    {
        if (_activeListViewHeaderClickCapture is not null) return;
        if (_activeListViewResizeCapture is { } resizeCapture)
        {
            if (!resizeCapture.Operation.IsActive) ClearRetiredListViewResizeCapture(resizeCapture);
            return;
        }
        if (_activeLabel is { } label) SetElementState(label, active: true);
        else if (_activeControl is ListViewRow)
        {
            if (CurrentListViewCaptureToken() is { } rowToken)
                SetActivePathForListView(rowToken.Row, () => IsStillOwned(rowToken));
        }
        else if (_activeScrollBar is { } scrollBar && _scrollBarCaptureGeometry.ListViewOwner is not null)
        {
            if (CurrentListViewScrollCaptureToken() is { } scrollToken)
                SetActivePathForListView(scrollBar, () => IsStillOwned(scrollToken));
        }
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

    private bool IsPlacementHit(Control control, double x, double y)
    {
        if (!IsVisibleForInput(control) || (_hasHostViewport && !_viewport.Contains(x, y))) return false;
        foreach (var placement in _placements)
            if (ReferenceEquals(placement.Control, control) && placement.Bounds.Contains(x, y) && placement.Clip.Contains(x, y))
                return true;
        return false;
    }

    private void RevealFocusedControl(Control control, long attachmentVersion, bool requireFocused = true,
        Func<bool>? targetAuthority = null)
    {
        bool moved = RevealControl(control, () => !_disposed && !control.IsDisposed &&
            control.AttachmentVersion == attachmentVersion && IsInRoot(control) &&
            (!requireFocused || ReferenceEquals(_focusedControl, control)) && (targetAuthority?.Invoke() ?? true));
        if (moved) EnsureCurrent();
    }

    private static (double X, double Y) GetRevealDelta(LogicalBounds target, LogicalBounds viewport) =>
        (target.Width > viewport.Width ? target.X - viewport.X :
            target.X < viewport.X ? target.X - viewport.X :
            target.Right > viewport.Right ? target.Right - viewport.Right : 0,
         target.Height > viewport.Height ? target.Y - viewport.Y :
            target.Y < viewport.Y ? target.Y - viewport.Y :
            target.Bottom > viewport.Bottom ? target.Bottom - viewport.Bottom : 0);

    private bool TryCompleteTabHeaderReveal(TabView.HeaderSelectionRequest request, Func<bool> isCurrent)
    {
        if (!_usesBlockLayout || _updating || _modelDirty || _stateChanged || _completedBlockLayout is not { } layout || !isCurrent()) return false;
        static bool IsUsableBounds(LogicalBounds bounds) => double.IsFinite(bounds.X) && double.IsFinite(bounds.Y) &&
            double.IsFinite(bounds.Width) && bounds.Width > 0 && double.IsFinite(bounds.Height) && bounds.Height > 0 &&
            double.IsFinite(bounds.Right) && double.IsFinite(bounds.Bottom);

        var viewports = new List<UiElement>();
        for (UiElement? current = request.Header.Parent as UiElement; current is not null; current = current.Parent as UiElement)
            if (layout.TryGetScrollState(current, out var state) && (state.ModeX == OverflowMode.Auto || state.ModeY == OverflowMode.Auto))
                viewports.Add(current);
        bool SameViewportChain(BlockLayoutResult currentLayout)
        {
            int index = 0;
            for (UiElement? current = request.Header.Parent as UiElement; current is not null; current = current.Parent as UiElement)
            {
                if (!currentLayout.TryGetScrollState(current, out var state) || (state.ModeX != OverflowMode.Auto && state.ModeY != OverflowMode.Auto)) continue;
                if (index == viewports.Count || !ReferenceEquals(current, viewports[index])) return false;
                index++;
            }
            return index == viewports.Count;
        }
        for (int index = 0; index < viewports.Count; index++)
        {
            if (!isCurrent() || _updating || _modelDirty || _stateChanged || _completedBlockLayout is not { } currentLayout ||
                !SameViewportChain(currentLayout) || !currentLayout.TryGetDisplayBounds(request.Header, out var target) ||
                !IsUsableBounds(target.BorderBox) || !currentLayout.TryGetDisplayBounds(viewports[index], out var view) ||
                !IsUsableBounds(view.ContentBox)) return false;
            LogicalBounds reveal = target.BorderBox;
            for (int inner = 0; inner < index; inner++)
            {
                if (!currentLayout.TryGetDisplayBounds(viewports[inner], out var innerView) || !IsUsableBounds(innerView.ContentBox)) return false;
                (double innerX, double innerY) = GetRevealDelta(reveal, innerView.ContentBox);
                if (!double.IsFinite(innerX) || !double.IsFinite(innerY) || innerX != 0 || innerY != 0) return false;
                reveal = IntersectBounds(reveal, innerView.ContentBox);
            }
            if (reveal.Width <= 0 || reveal.Height <= 0) return false;
            (double dx, double dy) = GetRevealDelta(reveal, view.ContentBox);
            if (!double.IsFinite(dx) || !double.IsFinite(dy)) return false;
            if (dx == 0 && dy == 0) continue;
            if (!isCurrent()) return false;
            viewports[index].ScrollBy(dx, dy);
            if (!isCurrent()) return false;
            for (int refresh = 0; refresh < 3 && (_modelDirty || _stateChanged); refresh++)
            {
                if (!isCurrent()) return false;
                try { EnsureCurrent(); }
                catch (ObjectDisposedException) when (_disposed) { return false; }
                if (!isCurrent()) return false;
            }
            if (_updating || _modelDirty || _stateChanged || !isCurrent() || _completedBlockLayout is not { } refreshed ||
                !SameViewportChain(refreshed) || !refreshed.TryGetDisplayBounds(request.Header, out var freshTarget) ||
                !IsUsableBounds(freshTarget.BorderBox)) return false;
            LogicalBounds freshReveal = freshTarget.BorderBox;
            for (int inner = 0; inner <= index; inner++)
            {
                if (!refreshed.TryGetDisplayBounds(viewports[inner], out var freshView) || !IsUsableBounds(freshView.ContentBox)) return false;
                (double freshX, double freshY) = GetRevealDelta(freshReveal, freshView.ContentBox);
                if (!double.IsFinite(freshX) || !double.IsFinite(freshY) || freshX != 0 || freshY != 0) return false;
                freshReveal = IntersectBounds(freshReveal, freshView.ContentBox);
            }
        }
        return isCurrent() && !_updating && !_modelDirty && !_stateChanged;
    }

    private bool RevealControl(Control control, Func<bool> isCurrent)
    {
        if (!_usesBlockLayout || _completedBlockLayout is not { } layout || !isCurrent()) return false;
        var viewports = new List<UiElement>();
        for (UiElement? current = control.Parent as UiElement; current is not null; current = current.Parent as UiElement)
            if (layout.TryGetScrollState(current, out var state) && (state.ModeX == OverflowMode.Auto || state.ModeY == OverflowMode.Auto)) viewports.Add(current);
        if (!layout.TryGetDisplayBounds(control, out var target)) return false;
        LogicalBounds reveal = target.BorderBox;
        bool movedAny = false;
        for (int index = 0; index < viewports.Count; index++)
        {
            if (!isCurrent() || _completedBlockLayout is not { } currentLayout || !currentLayout.TryGetDisplayBounds(viewports[index], out var view)) return false;
            (double dx, double dy) = GetRevealDelta(reveal, view.ContentBox);
            UiElement viewport = viewports[index];
            if (viewport is ScrollViewport listViewViewport && ListViewOwnerOfViewport(listViewViewport) is not null) dx = 0;
            double beforeX = viewport.ScrollOffsetXForLayout, beforeY = viewport.ScrollOffsetForLayout;
            if (dx != 0 || dy != 0) viewport.ScrollBy(dx, dy);
            if (!isCurrent()) return false;
            double movedX = viewport.ScrollOffsetXForLayout - beforeX, movedY = viewport.ScrollOffsetForLayout - beforeY;
            movedAny |= movedX != 0 || movedY != 0;
            if (movedX != 0 || movedY != 0) reveal = new(reveal.X - movedX, reveal.Y - movedY, reveal.Width, reveal.Height);
            reveal = IntersectBounds(reveal, view.ContentBox);
        }
        return movedAny;
    }

    private void ProcessPendingTreeReveals()
    {
        if (_disposed || _updating || _modelDirty || _stateChanged || !_usesBlockLayout || _completedBlockLayout is null) return;
        foreach (TreeView tree in _elements.OfType<TreeView>())
        {
            if (_disposed || !tree.RevealPending || tree.IsDisposed || !IsInRoot(tree) || !IsEnabled(tree) ||
                TryGetHiddenPageOwner(tree, out _)) continue;
            TreeNode? node = tree.SelectedNode;
            if (node is null || !tree.Owns(node)) { tree.ClearRevealRequest(); continue; }
            Button? target = tree.Caption(node);
            if (target is null || target.IsDisposed || !IsInRoot(target) || !HasPlacement(target)) continue;
            long revision = tree.Revision, treeAttachment = tree.AttachmentVersion, targetAttachment = target.AttachmentVersion;
            bool IsCurrentTreeReveal() => !_disposed && !tree.IsDisposed && tree.IsEnabled &&
                tree.AttachmentVersion == treeAttachment && tree.Revision == revision && tree.RevealPending &&
                ReferenceEquals(tree.SelectedNode, node) && tree.Owns(node) && target.AttachmentVersion == targetAttachment &&
                !target.IsDisposed && IsInRoot(tree) && IsInRoot(target) && _controls.Contains(target, ReferenceEqualityComparer.Instance) &&
                !TryGetHiddenPageOwner(tree, out _);
            bool usableTarget = _completedBlockLayout.TryGetDisplayBounds(target, out _);
            RevealControl(target, IsCurrentTreeReveal);
            if (usableTarget && IsCurrentTreeReveal()) tree.ClearRevealRequest();
        }
    }

    private void ProcessPendingListReveals()
    {
        if (_disposed || _updating || _modelDirty || _stateChanged || !_usesBlockLayout || _completedBlockLayout is null) return;
        foreach (ListBox list in _elements.OfType<ListBox>())
        {
            if (_disposed || !list.RevealPending || list.IsDisposed || !IsInRoot(list) || !IsEnabled(list) ||
                TryGetHiddenPageOwner(list, out _)) continue;
            ListItem? item = list.RevealTarget;
            if (item is null || !list.Owns(item)) { list.ClearRevealRequest(); continue; }
            Button? target = list.Row(item);
            if (target is null || target.IsDisposed || !IsInRoot(target) || !HasPlacement(target)) continue;
            long revision = list.Revision, listAttachment = list.AttachmentVersion, targetAttachment = target.AttachmentVersion;
            bool IsCurrentListReveal() => !_disposed && !list.IsDisposed && list.IsEnabled && list.AttachmentVersion == listAttachment &&
                list.Revision == revision && list.RevealPending && ReferenceEquals(list.RevealTarget, item) && list.Owns(item) &&
                target.AttachmentVersion == targetAttachment && !target.IsDisposed && IsInRoot(list) && IsInRoot(target) &&
                _controls.Contains(target, ReferenceEqualityComparer.Instance) && !TryGetHiddenPageOwner(list, out _);
            bool usableTarget = _completedBlockLayout.TryGetDisplayBounds(target, out _);
            RevealControl(target, IsCurrentListReveal);
            if (usableTarget && IsCurrentListReveal()) list.ClearRevealRequest();
        }
    }

    private void ProcessPendingListViewReveals()
    {
        if (_disposed || _updating || _modelDirty || _stateChanged || !_usesBlockLayout || _completedBlockLayout is null) return;
        foreach (ListView view in _elements.OfType<ListView>())
        {
            if (_disposed || !view.RevealPending || view.IsDisposed || !IsInRoot(view) || !IsListViewEnabled(view) || TryGetHiddenPageOwner(view, out _)) continue;
            ListViewItem? item = view.RevealTarget;
            long revision = view.Revision;
            if (item is null || !view.Owns(item)) { view.ClearRevealRequest(revision); continue; }
            ListViewRow? target = view.Row(item);
            if (target is null || target.IsDisposed || !IsInRoot(target) || !HasPlacement(target)) continue;
            long viewAttachment = view.AttachmentVersion, rowAttachment = target.AttachmentVersion;
            bool IsCurrentReveal() => !_disposed && !view.IsDisposed && view.IsEnabled && view.AttachmentVersion == viewAttachment &&
                view.Revision == revision && view.RevealPending && ReferenceEquals(view.RevealTarget, item) && view.Owns(item) &&
                !target.IsDisposed && target.AttachmentVersion == rowAttachment && IsInRoot(view) && IsInRoot(target) &&
                _controls.Contains(target, ReferenceEqualityComparer.Instance) && !TryGetHiddenPageOwner(view, out _);
            bool usable = _completedBlockLayout.TryGetDisplayBounds(target, out _);
            RevealControl(target, IsCurrentReveal);
            if (usable && IsCurrentReveal()) view.ClearRevealRequest(revision);
        }
    }

    private static LogicalBounds IntersectBounds(LogicalBounds first, LogicalBounds second)
    {
        double left = Math.Max(first.X, second.X), top = Math.Max(first.Y, second.Y);
        double right = Math.Min(first.Right, second.Right), bottom = Math.Min(first.Bottom, second.Bottom);
        return right <= left || bottom <= top ? new(left, top, 0, 0) : new(left, top, right - left, bottom - top);
    }

    private LogicalBounds GetContentBounds(Control control)
    {
        if (_usesBlockLayout && _completedBlockLayout is { } layout && layout.TryGetDisplayBounds(control, out LayoutBox box))
            return box.ContentBox;
        return GetBounds(control);
    }

    private void RefreshEditorGeometry(TextEditor editor, LogicalBounds bounds)
    {
        if (_prepareEditor is null) return;
        double fontSize = editor.FontSize;
        double availableWidth = editor.TextViewportWidth(bounds);
        FontWeight weight = editor.FontWeight;
        if (editor.WordWrap && availableWidth <= 0)
        {
            editor.MarkGeometryDirty();
            return;
        }
        if (editor.NeedsGeometryFor(fontSize, availableWidth, weight))
            editor.SetGeometry(_prepareEditor(editor.Text, fontSize, availableWidth, editor.WordWrap, weight,
                editor.StyledBoldRunsForLayout), bounds, availableWidth, weight);
        else editor.UpdateGeometryBounds(bounds);
        if (editor.NeedsPlaceholderGeometryFor(fontSize, availableWidth, editor.WordWrap, weight))
            editor.SetPlaceholderGeometry(_prepareEditor(editor.Placeholder, fontSize, availableWidth, editor.WordWrap, weight),
                fontSize, availableWidth, editor.WordWrap, weight);
    }

    private void RefreshTextBoxGeometry(TextBox textBox, LogicalBounds bounds)
    {
        if (_prepareTextBox is null) return;
        long attachment = textBox.AttachmentVersion, inputRevision = textBox.InputRevision;
        string text = textBox.Text;
        double fontSize = textBox.FontSize;
        string? family = textBox.FontFamily;
        FontWeight weight = textBox.FontWeight;
        bool password = textBox.IsPassword;
        if (textBox.NeedsGeometryFor(fontSize, family, password, weight))
        {
            TextEditorGeometry geometry = _prepareTextBox(text, family, fontSize, password, weight);
            if (_disposed || textBox.IsDisposed || textBox.AttachmentVersion != attachment || textBox.InputRevision != inputRevision ||
                textBox.Text != text || textBox.FontSize != fontSize || textBox.FontFamily != family || textBox.FontWeight != weight || textBox.IsPassword != password) return;
            textBox.SetGeometry(geometry, bounds, family, password, weight);
        }
        else textBox.SetGeometry(textBox.Geometry, bounds, textBox.FontFamily, textBox.IsPassword, textBox.FontWeight);
    }

    private bool IsCurrentKeyboardTarget(Control control) => IsCurrentKeyboardTarget(control, control.AttachmentVersion);

    private bool IsCurrentKeyboardTarget(Control control, long attachmentVersion) => !_disposed && !control.IsDisposed &&
        control.AttachmentVersion == attachmentVersion && IsInRoot(control) &&
        _controls.Contains(control, ReferenceEqualityComparer.Instance) && IsEnabled(control) && HasPlacement(control) &&
        !TryGetHiddenPageOwner(control, out _);

    private static bool IsListViewEnabled(ListView view) => !view.IsDisposed && view.IsEnabled && !HasDisabledControlAncestor(view);
    private bool IsListViewEligibilityCurrent(ListViewEligibilitySnapshot snapshot) =>
        !_disposed && !snapshot.View.IsDisposed && !snapshot.Row.IsDisposed &&
        snapshot.View.AttachmentVersion == snapshot.ViewAttachment && snapshot.View.LifecycleGeneration == snapshot.LifecycleGeneration &&
        snapshot.View.EligibilityGeneration == snapshot.ViewEligibilityGeneration && snapshot.Row.AttachmentVersion == snapshot.RowAttachment &&
        snapshot.Row.EligibilityGeneration == snapshot.RowEligibilityGeneration && snapshot.View.TryGetRow(snapshot.Row, out ListView current, out _, out bool header) &&
        ReferenceEquals(current, snapshot.View) && !header && IsListViewEnabled(snapshot.View) && IsEnabled(snapshot.Row);

    private bool IsEnabled(Control control)
    {
        if (control.IsDisposed) return false;
        if (control is CustomControl && HasDisabledControlAncestor(control)) return false;
        if (control is IControlPointerGestureTarget { RequiresEnabledControl: true } && !control.IsEnabled) return false;
        if (FindDataGrid(control) is { } grid && grid.IsGridCellControl(control) && !IsEnabled(grid)) return false;
        if (control is Button stripButton && TryGetTabHeaderStripOwner(stripButton, out TabView stripOwner))
            return IsTabHeaderStripButtonInputEligible(stripButton, stripOwner);
        if (control is Button tabButton && (TabView.TryGetOwnedHeaderIndex(tabButton, out TabView tabOwner, out _) ||
            TabView.TryGetCloseButtonOwner(tabButton, out tabOwner, out _)) &&
            (!tabOwner.IsEnabled || tabOwner.OwnerThreadId != _ownerThreadId || !IsInRoot(tabOwner) ||
             !_elements.Contains(tabOwner, ReferenceEqualityComparer.Instance) || TryGetHiddenPageOwner(tabOwner, out _))) return false;
        if (control is Button toolBarButton && toolBarButton.Parent is ToolBar toolbar &&
            (!toolbar.IsEnabled || toolbar.IsDisposed || !IsInRoot(toolbar))) return false;
        if (control.Parent is NumericUpDown numeric && (!numeric.IsEnabled || numeric.IsDisposed || !IsInRoot(numeric))) return false;
        if (control.Parent is ColourField colourField && colourField.OwnsPart(control) &&
            (!colourField.IsEnabled || colourField.IsDisposed || !colourField.PartsAlive || !IsInRoot(colourField) ||
             !_elements.Contains(colourField, ReferenceEqualityComparer.Instance))) return false;
        if (control.Parent is DomainUpDown domain && (!domain.IsEnabled || domain.IsDisposed || !domain.PartsAlive || !domain.OwnsPart(control) || !IsInRoot(domain))) return false;
        if (control.Parent is ComboBox combo && (!combo.IsEnabled || combo.IsDisposed || !combo.PartsAlive || !combo.OwnsPart(control) || !IsInRoot(combo))) return false;
        if (control is SplitterControl splitter) return splitter.Owner.CanResize;
        if (control is ScrollBar gridBar && FindDataGridScrollOwner(gridBar) is { } gridOwner && gridOwner.OwnsScrollInputPart(gridBar))
            return gridBar.IsEnabled && IsEnabled(gridOwner);
        if (control is Button button && TreeView.TryGetOwnedButton(button, out TreeView tree, out _, out _) && !tree.IsEnabled) return false;
        if (control is Button listButton && ListBox.TryGetOwnedButton(listButton, out ListBox list, out _, out _) && !list.IsEnabled) return false;
        if (control is Button calendarButton && FindCalendar(calendarButton) is { } calendar &&
            (!calendar.IsOwnerEligible || !calendar.IsPartAvailable(calendarButton))) return false;
        if (control is ListViewRow listViewRow)
            return ListView.TryGetOwnedRow(listViewRow, out ListView view, out _, out bool header) &&
                !header && listViewRow.IsEnabled && IsListViewEnabled(view);
        if (control is RadioButton radio) return radio.IsInputEligible;
        return control is not (Button or ToggleButton or LinkLabel or CustomControl or CheckBox or TextBox or TextEditor or Slider or ScrollBar or DropDownList) &&
            !(FindDataGrid(control) is { } owner && owner.IsGridCellControl(control)) || control.IsEnabled;
    }

    private DisableRevisionStamp CaptureDisableRevisionStamp(Control control, Control? labelTarget = null)
    {
        var dependencies = new HashSet<UiElement>(ReferenceEqualityComparer.Instance);
        void Add(UiElement? element) { if (element is not null) dependencies.Add(element); }
        void AddControlAncestors(UiNode? node)
        {
            for (; node is not null; node = node.Parent)
                if (node is Control ancestor) Add(ancestor);
        }

        if (control is SplitterControl splitter)
            Add(splitter.Owner);
        else if (control is ScrollBar bar)
        {
            Add(bar);
            Add(bar.Viewport);
            for (UiNode? node = bar.Viewport.Parent; node is not null; node = node.Parent)
            {
                if (node is TreeView or ListBox) { Add((UiElement)node); break; }
                if (node is ListView view) { Add(view); AddControlAncestors(view.Parent); break; }
                if (node is DataGrid grid && grid.OwnsScrollInputPart(bar) && grid.OwnsScrollInputPart(bar.Viewport))
                { Add(grid); break; }
            }
        }
        else if (control is ListViewRow row)
        {
            Add(row);
            Add(row.Owner);
            AddControlAncestors(row.Owner.Parent);
        }
        else
        {
            Add(control);
            if (control is CustomControl) AddControlAncestors(control.Parent);
            if (FindDataGrid(control) is { } grid && grid.IsGridCellControl(control))
                Add(grid);
            if (control.Parent is ToolBar toolbar && control is Button) Add(toolbar);
            if (control.Parent is ColourField colourField && colourField.OwnsPart(control)) Add(colourField);
            if (control.Parent is NumericUpDown numeric && control is Control) { Add(numeric); Add(numeric.Editor); }
            if (control.Parent is DomainUpDown domain && domain.OwnsPart(control)) { Add(domain); Add(domain.Editor); }
            if (control.Parent is ComboBox combo && (ReferenceEquals(control, combo.Editor) || ReferenceEquals(control, combo.Arrow)))
            { Add(combo); Add(combo.Editor); }
            if (control is Button dateButton && dateButton.Parent is DatePicker datePicker && ReferenceEquals(datePicker.Part, dateButton)) Add(datePicker);
            if (control is Button button && TreeView.TryGetOwnedButton(button, out TreeView tree, out _, out _)) Add(tree);
            if (control is Button listButton && ListBox.TryGetOwnedButton(listButton, out ListBox list, out _, out _)) Add(list);
            if (control is Button calendarButton && FindCalendar(calendarButton) is { } calendar) Add(calendar);
            if (FindPropertyGrid(control) is { } propertyGrid && propertyGrid.OwnsPart(control)) Add(propertyGrid);
            if (TabView.TryGetOwnedHeaderIndex(control, out TabView headerOwner, out _)) Add(headerOwner);
            if (control is Button closeButton && TabView.TryGetCloseButtonOwner(closeButton, out TabView closeOwner, out _)) Add(closeOwner);
        }

        if (labelTarget is not null)
        {
            Add(labelTarget);
            if (labelTarget.Parent is ToolBar labelToolbar && labelTarget is Button) Add(labelToolbar);
            if (labelTarget.Parent is ColourField labelColourField && labelColourField.OwnsPart(labelTarget)) Add(labelColourField);
            if (labelTarget.Parent is NumericUpDown labelNumeric) { Add(labelNumeric); Add(labelNumeric.Editor); }
            if (labelTarget.Parent is DomainUpDown labelDomain && labelDomain.OwnsPart(labelTarget)) { Add(labelDomain); Add(labelDomain.Editor); }
            if (labelTarget.Parent is ComboBox labelCombo && (ReferenceEquals(labelTarget, labelCombo.Editor) || ReferenceEquals(labelTarget, labelCombo.Arrow)))
            { Add(labelCombo); Add(labelCombo.Editor); }
            if (labelTarget is Button targetButton && TreeView.TryGetOwnedButton(targetButton, out TreeView targetTree, out _, out _)) Add(targetTree);
            if (labelTarget is Button targetListButton && ListBox.TryGetOwnedButton(targetListButton, out ListBox targetList, out _, out _)) Add(targetList);
            if (FindDataGrid(labelTarget) is { } labelGrid && labelGrid.IsGridCellControl(labelTarget)) Add(labelGrid);
            if (TabView.TryGetOwnedHeaderIndex(labelTarget, out TabView headerOwner, out _)) Add(headerOwner);
        }
        return new DisableRevisionStamp(dependencies.Select(element => (element, element.DisableRevision, element.AttachmentVersion)).ToArray());
    }

    private static DisableRevisionStamp CaptureDataGridDisableRevisionStamp(DataGrid grid, Control? cell = null)
    {
        List<(UiElement Element, long Revision, long AttachmentVersion)> entries = [(grid, grid.DisableRevision, grid.AttachmentVersion)];
        if (cell is not null && grid.IsGridCellControl(cell))
            for (UiNode? node = cell; node is not null; node = node.Parent)
                if (node is UiElement element && !ReferenceEquals(element, grid))
                    entries.Add((element, element.DisableRevision, element.AttachmentVersion));
        return new DisableRevisionStamp(entries.ToArray());
    }

    private static DisableRevisionStamp CaptureUiElementDisableRevisionStamp(UiElement element)
    {
        List<(UiElement Element, long Revision, long AttachmentVersion)> entries = [];
        for (UiNode? node = element; node is not null; node = node.Parent)
            if (node is UiElement ancestor) entries.Add((ancestor, ancestor.DisableRevision, ancestor.AttachmentVersion));
        return new DisableRevisionStamp(entries.ToArray());
    }

    private static NumericUpDown? NumericOwnerOf(Control? control)
    {
        if (control is null || control.IsDisposed) return null;
        return control.Parent is NumericUpDown owner && owner.OwnsPart(control) ? owner : null;
    }

    private static ColourField? ColourFieldOwnerOf(Control? control)
    {
        if (control is null || control.IsDisposed) return null;
        return control.Parent is ColourField owner && owner.OwnsPart(control) ? owner : null;
    }

    private DisableRevisionStamp? CaptureOwnedEditorDisableRevisionStamp(Control? control)
    {
        if (ColourFieldOwnerOf(control) is not null) return CaptureDisableRevisionStamp(control!);
        if (control is not null && FindDataGrid(control) is { } grid && grid.IsGridCellControl(control))
            return CaptureDataGridDisableRevisionStamp(grid, control);
        return null;
    }

    private static DomainUpDown? DomainOwnerOf(Control? control)
    {
        if (control is null || control.IsDisposed) return null;
        return control.Parent is DomainUpDown owner && owner.OwnsPart(control) ? owner : null;
    }

    private bool CommitNumericFocusDeparture()
    {
        NumericUpDown? owner = NumericOwnerOf(_focusedControl);
        if (owner is null || !owner.IsEnabled || owner.IsDisposed || !IsInRoot(owner)) return true;
        long focusRevision = _keyboardFocusRevision, interaction = _interactionGeneration, attachment = owner.AttachmentVersion;
        owner.TryCommit();
        if (_disposed || owner.IsDisposed || owner.AttachmentVersion != attachment ||
            _keyboardFocusRevision != focusRevision || _interactionGeneration != interaction ||
            !ReferenceEquals(NumericOwnerOf(_focusedControl), owner)) return false;
        return true;
    }

    private void CancelNumericFocusDeparture()
    {
        if (NumericOwnerOf(_focusedControl) is { } owner && !owner.IsDisposed) owner.CancelDraft();
    }

    private static bool IsNonItemListButton(Button button) =>
        ListBox.TryGetOwnedButton(button, out _, out ListItem? item, out bool empty) && (empty || item is null);

    private bool IsEnabled(ListBox list) => !list.IsDisposed && list.IsEnabled && IsInRoot(list) &&
        ContainsCurrentElement(list);

    private bool IsEnabled(ListView view) => !view.IsDisposed && view.IsEnabled && IsInRoot(view) &&
        ContainsCurrentElement(view);

    private bool IsEnabled(DataGrid grid) => !grid.IsDisposed && grid.IsEnabled && IsInRoot(grid) &&
        _elements.Contains(grid, ReferenceEqualityComparer.Instance);

    private static DataGrid? FindDataGridScrollOwner(UiElement element)
    {
        for (UiNode? current = element.Parent; current is not null; current = current.Parent)
            if (current is DataGrid grid) return grid;
        return null;
    }

    private static bool IsTreeEmptyButton(Button button) =>
        TreeView.TryGetOwnedButton(button, out _, out TreeNode? node, out bool disclosure) && node is null && !disclosure;

    private bool IsEnabled(TreeView tree) => !tree.IsDisposed && tree.IsEnabled && IsInRoot(tree) &&
        _elements.Contains(tree, ReferenceEqualityComparer.Instance);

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
        private HashSet<Control>? _members;

        public HashSet<Control> GetMembers(Control[] controls)
        {
            if (_members is null || !ReferenceEquals(_snapshot, controls))
            {
                _members = new HashSet<Control>(controls, ReferenceEqualityComparer.Instance);
                _snapshot = controls;
            }
            return _members;
        }
    }

    private static void EnsurePlacementsBelongToTree(IEnumerable<ControlPlacement> placements, Control[] controls) =>
        EnsurePlacementsBelongToTree(placements, new HashSet<Control>(controls, ReferenceEqualityComparer.Instance));

    private static void EnsurePlacementsBelongToTree(IEnumerable<ControlPlacement> placements, HashSet<Control> members)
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

    private void CancelQueuedDropDownRequest()
    {
        DropDownOpenRequest? queued = _queuedDropDownRequest;
        if (queued is null) return;
        _queuedDropDownRequest = null;
        queued.Cancel();
        queued.Dispose();
    }

    private void VerifyOwnerThread()
    {
        if (_ownerThreadId != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("The control coordinator can only be accessed from its owning thread.");
    }

    internal enum NumericFocusDisposition { Commit, Cancel, Preserve }
    private enum InputOwner { None, Mouse, Space }
    private readonly record struct ListViewCaptureToken(ListView View, ListViewItem Item, ListViewRow Row, long Generation,
        long ViewRevision, long ViewAttachment, long RowAttachment, long FocusRevision, long InteractionGeneration, long InputRevision,
        long ViewEligibilityGeneration, long RowEligibilityGeneration, long ViewLifecycleGeneration, InputOwner Owner,
        ListViewCheckAdmission? CheckAdmission, ListViewRowGestureAdmission? GestureAdmission, bool Shift, bool Control);
    private sealed record ListViewResizeCapture(ListView View, ListViewRow Header, int Column, double StartX, long ViewRevision,
        ListViewColumnWidths StartWidths, double StartColumnWidth, ListViewColumnWidths ExpectedWidths, ListViewColumnResizeOperation Operation,
        TypeAheadAncestorStamp[] Ancestry, long ViewAttachment, long ViewLifecycle, long ViewEligibility,
        long HeaderAttachment, long HeaderEligibility, ListViewResizeGeometry Geometry, long FocusRevision, bool KeyboardFocused,
        Control? FocusedControl, long FocusedAttachment, long InteractionGeneration, long InputRevision);
    private readonly record struct ListViewEligibilitySnapshot(ListView View, ListViewRow Row, long ViewAttachment,
        long LifecycleGeneration, long ViewEligibilityGeneration, long RowAttachment, long RowEligibilityGeneration);
    private readonly record struct ListViewScrollCaptureToken(ScrollBar Bar, ListView Owner, long Generation,
        long BarAttachment, long ViewportAttachment, ScrollBarCaptureGeometry Geometry, long InputRevision,
        long FocusRevision, long InteractionGeneration);
    private sealed class EditorScrollCapture(TextEditor editor, EditorScrollGeometry geometry,
        DisableRevisionStamp? disableStamp, Control? focusedControl, long focusedAttachment,
        long focusRevision, bool keyboardFocused, long interactionGeneration, long gestureId, bool dragging, double grabOffset)
    {
        internal TextEditor Editor { get; } = editor;
        internal EditorScrollGeometry Geometry { get; } = geometry;
        internal DisableRevisionStamp? DisableStamp { get; } = disableStamp;
        internal Control? FocusedControl { get; } = focusedControl;
        internal long FocusedAttachment { get; } = focusedAttachment;
        internal long FocusRevision { get; } = focusRevision;
        internal bool KeyboardFocused { get; } = keyboardFocused;
        internal long InteractionGeneration { get; } = interactionGeneration;
        internal long GestureId { get; } = gestureId;
        internal bool Dragging { get; } = dragging;
        internal double GrabOffset { get; } = grabOffset;
    }
    private readonly record struct EditorScrollGeometry(ScrollBarOrientation Orientation,
        LogicalBounds Bounds, LogicalBounds Clip, LogicalBounds Track, LogicalBounds HitTrack,
        double Extent, double ViewportLength, double Range, long ScrollBarRevision, long AttachmentVersion,
        bool HasHostViewport, LogicalBounds HostViewport)
    {
        internal double TrackLength => Orientation == ScrollBarOrientation.Vertical ? Track.Height : Track.Width;
    }
    private readonly record struct LinkCaptureSnapshot(Control Control, IActivationControl Action, InputOwner Owner, long Attachment,
        long InputRevision, long FocusRevision, long InteractionGeneration, long EligibilityRevision);
    private readonly record struct ToolBarStamp(Button Button, ToolBar Owner, long ButtonAttachment,
        long OwnerAttachment, long OwnerEnabledGeneration, Control? SourceFocus, long SourceFocusAttachment,
        long SourceFocusRevision, long SourceInputRevision, long SourceInteractionGeneration,
        InputOwner SourceInputOwner, long Identity, Control? ActiveFocus = null, long ActiveFocusAttachment = 0,
        long ActiveFocusRevision = 0, long ActiveInputRevision = 0, long ActiveInteractionGeneration = 0,
        InputOwner ActiveInputOwner = InputOwner.None);
    private readonly record struct ScrollBarCaptureGeometry(LogicalBounds Track, double Extent, double ViewportLength, ScrollBarOrientation Orientation,
        LogicalBounds TrackClip, LogicalBounds ViewportBounds, LogicalBounds ViewportClip,
        long BarAttachmentVersion, long ViewportAttachmentVersion, ListView? ListViewOwner,
        long ListViewAttachmentVersion, long ListViewLifecycleGeneration, long ListViewEligibilityGeneration)
    {
        internal double TrackLength => Orientation == ScrollBarOrientation.Vertical ? Track.Height : Track.Width;
    }
}

internal enum RangeControlKey { Left, Right, Up, Down, PageUp, PageDown, Home, End }
