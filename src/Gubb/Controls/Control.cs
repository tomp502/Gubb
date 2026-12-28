using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

internal enum TextCommandRoute { FocusedFallback, Direct }

/// <summary>Identifies a key used to move or choose within a focused control.</summary>
public enum ControlNavigationKey
{
    /// <summary>The left arrow.</summary>
    Left,
    /// <summary>The right arrow.</summary>
    Right,
    /// <summary>The up arrow.</summary>
    Up,
    /// <summary>The down arrow.</summary>
    Down,
    /// <summary>The Page Up key.</summary>
    PageUp,
    /// <summary>The Page Down key.</summary>
    PageDown,
    /// <summary>The Home key.</summary>
    Home,
    /// <summary>The End key.</summary>
    End
}

/// <summary>Captures the logical navigation key and modifier state delivered to a focused control.</summary>
/// <param name="Key">The navigation key selected by the host.</param>
/// <param name="Shift">Whether Shift was held.</param>
/// <param name="Control">Whether Control was held.</param>
/// <param name="Alt">Whether Alt was held.</param>
/// <param name="Super">Whether the platform's Super key was held.</param>
/// <param name="IsRepeat">Whether the host marked this key press as a repeat.</param>
public readonly record struct ControlNavigationKeyInput(ControlNavigationKey Key, bool Shift, bool Control,
    bool Alt, bool Super, bool IsRepeat);

/// <summary>Base for focusable or drawn controls.</summary>
/// <remarks>Control input and drawing are handled by the owning UI tree; subclasses provide their content and behaviour.</remarks>
public abstract class Control : UiElement
{
    private bool _forceDrawWhenOffscreen;
    private bool _isTabStop = true;

    internal Control() { }

    internal virtual StyleDeclaration<double> FrameworkFontSizeDeclaration => FrameworkStyleDefaults.ControlFontSize;
    internal virtual bool SupportsFirstTextBaseline => false;
    internal virtual bool SupportsOpacityGroups => true;

    /// <summary>Exposes selected integer and Boolean values and named hit regions to UiPilot on request.</summary>
    /// <remarks><para>UiPilot requests these details with <c>ReadDetailsAsync</c> and asks for current geometry again when targeting a region with <c>ClickRegionAsync</c>. A binding alone exposes no value.</para>
    /// <para>Read current state without changing it. Use the full <see cref="ControlInspection.ContentBounds"/> before clipping to position each region. Call the base implementation to keep inherited declarations.</para></remarks>
    /// <param name="inspection">The collector for this request. Add values and regions only during this call.</param>
    protected virtual void DescribeInspection(ControlInspection inspection) { }

    internal ControlInspectionSnapshot CaptureInspection(LogicalBounds? contentBounds = null)
    {
        VerifyOwnerThread();
        var inspection = new ControlInspection(this, contentBounds);
        try
        {
            DescribeInspection(inspection);
            return inspection.Complete();
        }
        finally
        {
            inspection.Close();
        }
    }

    internal RgbaColor? GetUnresolvedFrameworkBackground()
    {
        IStyleDeclaration? declaration = GetFrameworkStateStyle(StyleProperties.BackgroundColor);
        return declaration?.Keyword == StyleKeyword.Value ? (RgbaColor?)declaration.ValueUntyped : null;
    }

    internal RgbaColor GetUnresolvedFrameworkForeground()
    {
        IStyleDeclaration? declaration = GetFrameworkStateStyle(StyleProperties.Color);
        return declaration?.Keyword == StyleKeyword.Value && declaration.ValueUntyped is RgbaColor colour
            ? colour : throw new InvalidOperationException("The control has no unresolved framework foreground fallback.");
    }

    private IStyleDeclaration? GetFrameworkStateStyle(IStyleProperty property)
    {
        FrameworkStateDefaults defaults = GetFrameworkStateDefaults();
        if (ReferenceEquals(defaults.First?.PropertyUntyped, property)) return defaults.First;
        if (ReferenceEquals(defaults.Second?.PropertyUntyped, property)) return defaults.Second;
        if (ReferenceEquals(defaults.Third?.PropertyUntyped, property)) return defaults.Third;
        return null;
    }

    internal virtual bool IsCompositeFocusTarget => false;
    internal virtual bool IsTabTraversalCandidate => ResolveInputFocusTarget() is not null;
    internal virtual bool IsKeyboardFocusEligible(ControlCoordinator root, BlockLayoutResult? layout) => true;
    internal virtual bool IsTabTraversalStop => IsTabStop;
    internal virtual Control ResolveTabFocusCandidate() => this;
    internal virtual UiElement? ResolveTabTraversalGroupOwner() => null;

    internal override UiChangeKind ChildContentChangeKind => UiChangeKind.ControlText;

    internal virtual bool ContinuePointerPressAfterFocus(bool focusRequestSucceeded) => true;

    internal virtual bool TryContinueLabelAssociationCapture(ControlCoordinator root, Label label, object token,
        ControlCoordinator.PhysicalPointerCaptureState capture,
        out ControlCoordinator.PhysicalPointerCaptureState continued) =>
        root.RefreshOwnedPhysicalPointerCapture(label, token, label, capture, out continued);

    internal virtual bool HandleTextKeyCommand(ControlCoordinator coordinator, EditorKey key, bool shift, bool control,
        Func<string?>? readClipboard, Action<string>? writeClipboard, NativeTextBoxSubmitIntent? submitIntent,
        bool allowSelectAllFallback, TextCommandRoute route) => false;
    internal virtual bool HandleTextClipboardCommand(ControlCoordinator coordinator, EditorKey key,
        Action<Action<string?, string?>>? readClipboard, Func<string, string?>? writeClipboard,
        Control? expectedEditor, Func<bool>? stillAdmissible, Action? afterAcceptedEdit) => false;

    internal virtual bool ApplyCommittedTextInput(string text, Func<bool> ordinaryInputIsCurrent,
        Func<bool> fixedInputTargetIsCurrent, Func<bool>? nativeEditorInputIsCurrent, Action changed) => false;
    internal virtual bool IsCurrentCommittedTextInputRevision(long revision) => true;
    internal virtual bool CanExecuteClipboardCommand(EditorKey key) => false;
    internal virtual void ClipboardKeyPressed(EditorKey key,
        Action<Action<string?, string?, Action<bool>>>? readClipboard,
        Func<string, string?>? writeClipboard, Func<bool> stillCurrent, Action? afterAcceptedEdit) { }
    internal virtual bool HandlesDocumentPageNavigation => false;
    internal virtual bool HandleDocumentPageNavigation(ControlCoordinator coordinator, EditorKey key,
        bool shift, bool control, bool alt, bool super) => false;

    internal bool OfferNavigationKey(ControlCoordinator coordinator, ControlNavigationKeyInput input)
    {
        VerifyOwnerThread();
        coordinator.VerifyOwnerThreadForOwner();
        if (!coordinator.IsCollectionNavigationEntryAvailableForOwner(this) ||
            !coordinator.IsCurrentKeyboardTargetForOwner(this, AttachmentVersion)) return false;
        long attachmentVersion = AttachmentVersion;
        long focusRevision = coordinator.KeyboardFocusRevisionForOwner;
        coordinator.EnsureCurrentForOwner();
        if (IsDisposed || !IsAttached || AttachmentVersion != attachmentVersion ||
            !coordinator.IsCurrentKeyboardTargetForOwner(this, attachmentVersion) ||
            coordinator.KeyboardFocusRevisionForOwner != focusRevision) return false;
        return OnNavigationKey(input);
    }

    /// <summary>Handles a navigation key while this control owns keyboard focus.</summary>
    /// <param name="input">The key, its actual modifiers and whether the host marked it as a repeat.</param>
    /// <returns><see langword="true"/> to consume the key, or <see langword="false"/> to leave the usual Gubb operation available.</returns>
    protected virtual bool OnNavigationKey(ControlNavigationKeyInput input) => false;

    internal override void CollectDisableDependencies(UiElement dependent,
        DisableRevisionDependencyContext context, Action<UiElement> add)
    {
        if (!ReferenceEquals(this, dependent)) return;
        add(this);
        for (UiNode? node = Parent; node is not null; node = node.Parent)
            if (node is UiElement owner) owner.CollectDisableDependencies(this, context, add);
    }

    /// <summary>Gets or sets whether this control is included as a stop in sequential Tab navigation.</summary>
    /// <remarks>The default is <see langword="true"/>. This property does not make an otherwise ineligible control focusable.</remarks>
    public bool IsTabStop
    {
        get
        {
            VerifyOwnerThread();
            return _isTabStop;
        }
        set
        {
            VerifyOwnerThread();
            if (_isTabStop == value) return;
            _isTabStop = value;
            NotifyChanged(UiChangeKind.State);
        }
    }

    /// <summary>Gets or sets whether scheduled drawing is attempted while this control is offscreen.</summary>
    /// <remarks>The default is <see langword="false"/>. This does not bypass clipping or make an unavailable drawable available.</remarks>
    public bool ForceDrawWhenOffscreen
    {
        get
        {
            VerifyOwnerThread();
            return _forceDrawWhenOffscreen;
        }
        set
        {
            VerifyOwnerThread();
            if (_forceDrawWhenOffscreen == value) return;
            _forceDrawWhenOffscreen = value;
            NotifyChanged(UiChangeKind.Paint);
        }
    }

    internal void Detach()
    {
        VerifyOwnerThread();
        DetachTree();
    }

    internal bool IsAttached => OwnerThreadId.HasValue;

    internal bool CaptureForceDrawWhenOffscreen
    {
        get { VerifyOwnerThread(); return _forceDrawWhenOffscreen; }
    }

    internal abstract ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default);
    internal virtual DrawingSurfaceCapture? CaptureDrawingSurface(in LayoutBox layoutBox) => null;

    internal virtual bool IsCaptureEligible(BlockLayoutResult? completedLayout) => true;

    internal virtual (ControlDrawing Drawing, CapturedBoxDecoration? Decoration, RoundedBoxContour? RoundedClip)
        CaptureDragRepresentation(LogicalBounds bounds, TextContentMeasurer? measureText)
    {
        CapturedBoxDecoration? decoration = DrawingStyleCapture.CaptureBoxDecoration(this);
        ControlDrawing drawing = CaptureDrawing(new ControlDrawingCaptureContext(MeasureText: measureText));
        return (drawing, decoration, null);
    }

    internal virtual (ControlDrawing Drawing, CapturedBoxDecoration? Decoration, RoundedBoxContour? RoundedClip)
        CaptureDragRepresentation(LogicalBounds bounds, TextContentMeasurer? measureText,
            TextBoxGeometryPreparer? prepareTextBox)
    {
        if (!HasCustomContentDrawing) return CaptureDragRepresentation(bounds, measureText);

        CustomContentDrawingCapture capture = CaptureContentDrawing(
            new LogicalBounds(0, 0, bounds.Width, bounds.Height), prepareTextBox,
            hasFocus: false, isPressed: false, isEnabled: ControlEnabledState.IsEnabled(this));
        var drawings = new List<ControlDrawing>();
        ControlDrawing? stockDrawing = null;
        CapturedBoxDecoration? stockDecoration = null;
        RoundedBoxContour? stockRoundedClip = null;
        bool stockCaptured = false;
        try
        {
            foreach (IReadOnlyList<CustomDrawingCommand>? part in CustomContentDrawingParts.Split(capture.Commands))
            {
                if (part is not null)
                {
                    drawings.Add(new CustomControlDrawing(part, capture.Padding.Left, capture.Padding.Top));
                    continue;
                }
                if (!stockCaptured)
                {
                    (stockDrawing, stockDecoration, stockRoundedClip) =
                        CaptureDragRepresentation(bounds, measureText);
                    stockCaptured = true;
                }
                // Reuse the one stock capture at each base marker to preserve base/custom/base ordering.
                drawings.Add(stockDrawing!);
            }
            ControlDrawing drawing = drawings.Count switch
            {
                0 => new CustomControlDrawing(Array.Empty<CustomDrawingCommand>(),
                    capture.Padding.Left, capture.Padding.Top),
                1 => drawings[0],
                _ => new SequentialControlDrawing(Array.AsReadOnly(drawings.ToArray()))
            };
            return (drawing, stockCaptured ? stockDecoration : DrawingStyleCapture.CaptureBoxDecoration(this),
                stockCaptured ? stockRoundedClip : null);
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
                throw new AggregateException("Drag drawing capture and resource cleanup both failed.",
                    [captureError, .. cleanupErrors]);
            throw;
        }
    }

    internal virtual ContentMeasurement MeasureContent(ContentMeasurementContext context, double availableWidth)
    {
        VerifyOwnerThread();
        throw new NotSupportedException($"Control '{GetType().Name}' does not provide intrinsic content measurements.");
    }

    internal virtual PreparedTextLayout? PrepareLayoutContent(ContentMeasurementContext context, double availableWidth,
        double? fixedContentHeight)
    {
        VerifyOwnerThread();
        return null;
    }

    internal virtual bool HasCollapsibleEmptyContent
    {
        get { VerifyOwnerThread(); return false; }
    }

    internal virtual void ValidateLayoutContent()
    {
        VerifyOwnerThread();
        if (InternalChildren.Count != 0)
            throw new NotSupportedException($"Control '{GetType().Name}' cannot contain child content.");
    }

    internal void EnsureSupportedWhiteSpace()
    {
        VerifyOwnerThread();
        if (TryGetEffectiveStyle(StyleProperties.WhiteSpace, out EffectiveStyle<WhiteSpaceMode> value) && !SupportsWhiteSpace(value.Value))
            throw new LayoutValidationException($"Control '{GetType().Name}' does not support white-space: {value.Value switch
            {
                WhiteSpaceMode.NoWrap => "nowrap",
                WhiteSpaceMode.Pre => "pre",
                WhiteSpaceMode.PreWrap => "pre-wrap",
                _ => throw new ArgumentOutOfRangeException(nameof(value))
            }}.", this, "white-space");
    }

    internal virtual bool SupportsWhiteSpace(WhiteSpaceMode mode)
    {
        VerifyOwnerThread();
        return true;
    }
}
