using Gubb.Controls;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Hosting;

public sealed partial class UiWindow
{
    /// <summary>Starts an owned, blocking message window with one OK action.</summary>
    /// <returns>Whether the message window started, an owner operation was already active, or the window is unavailable.</returns>
    /// <exception cref="ArgumentException">The title is blank or contains a null character.</exception>
    /// <exception cref="ArgumentNullException">The message is null.</exception>
    /// <exception cref="InvalidOperationException">The call is made off the owner thread.</exception>
    public UiPromptStartResult TryShowMessageDialog(string title, string message)
    {
        var options = UiMessageBoxOptions.ForButtons(title, message, UiMessageBoxKind.Information, UiMessageBoxButtonSet.Ok);
        return TryShowOwnedMessageChild(options, onCompleted: null, legacyEnterCloses: true);
    }

    /// <summary>Starts an owned, blocking message box and reports its chosen action after normal retirement.</summary>
    /// <returns>Whether the message box started, an owner operation was already active, or the window is unavailable.</returns>
    /// <exception cref="ArgumentNullException">The options or completion callback is null.</exception>
    /// <exception cref="InvalidOperationException">The call is made off the owner thread.</exception>
    public UiPromptStartResult TryShowMessageBox(UiMessageBoxOptions options, Action<string> onCompleted)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(onCompleted);
        return TryShowOwnedMessageChild(options, onCompleted, legacyEnterCloses: false);
    }

    private UiPromptStartResult TryShowOwnedMessageChild(UiMessageBoxOptions options, Action<string>? onCompleted,
        bool legacyEnterCloses)
    {
        VerifyOwnerThread();
        if (_state != UiWindowState.Open || _context.IsRetained || _context.FormOpeningCancelled ||
            _geometry is null || _coordinator is null || _renderSession is null || _native is null || _interactionsStopped)
            return UiPromptStartResult.Unavailable;
        if (IsOwnerModalAdmissionBlocked || _filePickerRequest is not null || _prompt is not null || _context.IsOpening)
            return UiPromptStartResult.Busy;
        try { ValidateOwnerModalFrame(UiFrameMode.GubbDrawn); }
        catch (NotSupportedException) { return UiPromptStartResult.Unavailable; }

        MessageDialog messageDialog = legacyEnterCloses
            ? MessageDialog.ForMessageDialog(this, options)
            : MessageDialog.ForMessageBox(this, options, onCompleted!);
        UiWindow? child;
        try
        {
            UiWindowOptions childOptions = messageDialog.PrepareInitialOptions();
            child = TryOpenOwnerModalChild(UiContent.Automatic(messageDialog), childOptions,
                messageDialog.TestingRole,
                onRetired: messageDialog.Retired,
                onInitialised: messageDialog.Initialise);
        }
        catch
        {
            messageDialog.DisposeDetachedRoot();
            throw;
        }

        if (child is null)
        {
            messageDialog.DisposeDetachedRoot();
            return _ownerModalReservation is not null ? UiPromptStartResult.Busy : UiPromptStartResult.Unavailable;
        }
        return UiPromptStartResult.Started;
    }

    internal sealed class MessageDialog
    {
        private readonly UiWindow _owner;
        private readonly UiMessageBoxOptions _options;
        private readonly Action<string>? _onCompleted;
        private readonly bool _legacyEnterCloses;
        private readonly Dictionary<string, Button> _buttonsByAction;
        private UiWindow? _child;
        private string? _requestedAction;
        private string? _acceptedAction;

        private MessageDialog(UiWindow owner, UiMessageBoxOptions options, Action<string>? onCompleted,
            bool showKindCue, bool legacyEnterCloses)
        {
            _owner = owner;
            _options = options;
            _onCompleted = onCompleted;
            _legacyEnterCloses = legacyEnterCloses;

            Root = new UiRoot();
            var shell = new UiElement { Tag = "div" };
            shell.AddClass("gubb-message-dialog-shell");
            shell.InstallFrameworkStyleDefaults(
            [
                FrameworkStyleDefaults.MessageDialogShellPaddingLeft,
                FrameworkStyleDefaults.MessageDialogShellPaddingRight,
                FrameworkStyleDefaults.MessageDialogShellPaddingTop,
                FrameworkStyleDefaults.MessageDialogShellPaddingBottom,
                FrameworkStyleDefaults.MessageDialogShellGap,
                FrameworkStyleDefaults.MessageDialogShellMinWidth
            ], discoverLayoutProperties: true);
            shell.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
            shell.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
            shell.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
            shell.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Percentage(100));
            shell.LocalStyle.Set(LayoutProperties.BoxSizing, LayoutBoxSizing.BorderBox);
            shell.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));

            var message = new ScrollPanel(FrameworkStyleDefaults.MessageDialogMessageMinHeight.Value.Value.Value);
            message.AddClass("gubb-message-dialog-message");
            message.InstallFrameworkStyleDefaults([FrameworkStyleDefaults.MessageDialogMessageMinHeight], discoverLayoutProperties: true);
            message.LocalStyle.Set(LayoutProperties.FlexGrow, 1);
            message.LocalStyle.Set(LayoutProperties.FlexShrink, 1);
            message.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(0));
            message.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
            if (showKindCue)
            {
                var cue = new Label { Tag = "label", Text = KindLabel(options.Kind) };
                cue.AddClass("gubb-message-dialog-cue");
                cue.InstallFrameworkStyleDefaults([FrameworkStyleDefaults.MessageDialogCueFontWeight], discoverLayoutProperties: false);
                cue.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
                message.Content.AddChild(cue);
            }
            var body = new UiElement { Tag = "label" };
            body.AddClass("gubb-message-dialog-body");
            body.InstallFrameworkStyleDefaults(
            [FrameworkStyleDefaults.MessageDialogBodyWhiteSpace, FrameworkStyleDefaults.MessageDialogBodyOverflowWrap],
                discoverLayoutProperties: false);
            body.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            body.AddChild(new UiText(options.Message));
            message.Content.AddChild(body);

            var actionRow = new UiElement { Tag = "div" };
            actionRow.AddClass("gubb-message-dialog-actions");
            actionRow.InstallFrameworkStyleDefaults(
                [FrameworkStyleDefaults.MessageDialogActionsGap, FrameworkStyleDefaults.MessageDialogActionsJustifyContent],
                discoverLayoutProperties: true);
            actionRow.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
            actionRow.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
            actionRow.LocalStyle.Set(LayoutProperties.Wrap, FlexWrap.Wrap);
            actionRow.LocalStyle.Set(LayoutProperties.FlexShrink, 0);
            _buttonsByAction = new Dictionary<string, Button>(options.Actions.Count, StringComparer.Ordinal);
            foreach (UiPromptAction action in options.Actions)
            {
                var button = new Button(action.Label) { Tag = "button" };
                button.AddClass("gubb-message-dialog-action");
                button.InstallFrameworkStyleDefaults(
                [
                    FrameworkStyleDefaults.MessageDialogActionWidth,
                    FrameworkStyleDefaults.MessageDialogActionHeight,
                    FrameworkStyleDefaults.MessageDialogActionFlexShrink,
                    FrameworkStyleDefaults.MessageDialogActionBoxSizing,
                    FrameworkStyleDefaults.MessageDialogActionMarginLeft,
                    FrameworkStyleDefaults.MessageDialogActionMarginRight,
                    FrameworkStyleDefaults.MessageDialogActionMarginTop,
                    FrameworkStyleDefaults.MessageDialogActionMarginBottom
                ], discoverLayoutProperties: true);
                button.OwnerClick += (_, _) => RequestActionClose(action.Id);
                _buttonsByAction.Add(action.Id, button);
                actionRow.AddChild(button);
            }
            shell.AddChild(message);
            shell.AddChild(actionRow);
            Root.AddChild(shell);
            Root.SetStyleSheets(options.AuthorStyleSheets);
            Root.SetOwnerInheritedThemeStyleSheets(owner.Content.Root.ThemeStyleSheets);
            Preparation = new MessageDialogPreparation(shell, message, actionRow,
                options.Actions.Select(action => _buttonsByAction[action.Id]).ToArray());
        }

        internal UiRoot Root { get; }
        internal MessageDialogPreparation Preparation { get; }
        internal IReadOnlyList<UiPromptAction> Actions => _options.Actions;
        internal OwnerModalTestingRole TestingRole => _legacyEnterCloses
            ? OwnerModalTestingRole.MessageDialog : OwnerModalTestingRole.MessageBox;

        internal static MessageDialog ForMessageDialog(UiWindow owner, UiMessageBoxOptions options) =>
            new(owner, options, onCompleted: null, showKindCue: false, legacyEnterCloses: true);

        internal static MessageDialog ForMessageBox(UiWindow owner, UiMessageBoxOptions options, Action<string> onCompleted) =>
            new(owner, options, onCompleted, showKindCue: true, legacyEnterCloses: false);

        internal (double Width, double Height) Prepare(double width, double height)
        {
            return Preparation.Prepare(Root, new LogicalBounds(0, 0, width, height));
        }

        internal (double Width, double Height) ResolveAndPrepare(double width, double height)
        {
            _ = new StyleResolver().Update(Root, width, height);
            return Prepare(width, height);
        }

        internal UiWindowOptions PrepareInitialOptions()
        {
            const double initialWidth = 400;
            const double initialHeight = 180;
            (double minimumWidth, double minimumHeight) = ResolveAndPrepare(initialWidth, initialHeight);
            double width = Math.Max(initialWidth, minimumWidth);
            double height = Math.Max(initialHeight, minimumHeight);
            if (width != initialWidth || height != initialHeight) _ = Prepare(width, height);
            return new UiWindowOptions(_options.Title, width, height, Owner: _owner, Frame: UiFrameMode.GubbDrawn)
            {
                MinimumContentWidth = minimumWidth,
                MinimumContentHeight = minimumHeight,
                CaptionPolicy = UiFrameCaptionPolicy.CloseOnly
            };
        }

        internal bool TryGetActionButton(string actionId, out Button? button) =>
            _buttonsByAction.TryGetValue(actionId, out button);

        internal void Initialise(UiWindow child)
        {
            _child = child;
            child.Closed += OnClosed;
            child.Closing += OnClosing;
            if (_legacyEnterCloses)
                _ = child.RegisterFunctionKey(13, UiKeyModifiers.None, child.RequestClose);
            else
                _ = child.RegisterFunctionKey(13, UiKeyModifiers.None, ActivateFocusedAction);
            child.ArmAuthoredAutofocus(_buttonsByAction[_options.DefaultActionId],
                _buttonsByAction[_options.DefaultActionId].AttachmentVersion);
        }

        private void ActivateFocusedAction()
        {
            UiWindow? child = _child;
            Control? focused = child?.Coordinator?.CaptureKeyboardFocus().Control;
            foreach ((string actionId, Button button) in _buttonsByAction)
                if (ReferenceEquals(button, focused) && !button.IsDisposed && button.IsAttached && button.IsEnabled)
                {
                    RequestActionClose(actionId);
                    break;
                }
        }

        private void RequestActionClose(string id)
        {
            UiWindow? child = _child;
            if (_requestedAction is not null || child is not { State: UiWindowState.Open }) return;
            _requestedAction = id;
            try { child.RequestClose(); }
            finally { if (child.State == UiWindowState.Open) _requestedAction = null; }
        }

        private void OnClosing(object? sender, EventArgs args)
        {
            _acceptedAction = _requestedAction ?? _options.SafeActionId;
            _requestedAction = null;
        }

        private void OnClosed(object? sender, EventArgs args) => DisposeDetachedRoot();

        internal void Retired(UiWindow child, OwnerModalChildRetirement retirement)
        {
            if (ReferenceEquals(_child, child) && retirement == OwnerModalChildRetirement.Normal &&
                child.State == UiWindowState.Closed && _acceptedAction is { } action && _onCompleted is { } callback)
                callback(action);
        }

        internal void DisposeDetachedRoot()
        {
            if (!_owner._context.IsRetained && Root.OwnerThreadId is null && !Root.IsDisposed) Root.Dispose();
        }
    }

    private static string KindLabel(UiMessageBoxKind kind) => kind switch
    {
        UiMessageBoxKind.Information => "Information",
        UiMessageBoxKind.Warning => "Warning",
        UiMessageBoxKind.Error => "Error",
        UiMessageBoxKind.Question => "Question",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

}

internal sealed class MessageDialogPreparation(UiElement shell, ScrollPanel message, UiElement actions,
    IReadOnlyList<Button> actionButtons)
{
    internal readonly record struct ActionSize(double Width, double Height);
    internal readonly record struct Sizing(double ActionRowsContentHeight, double MinimumWidth, double MinimumHeight);
    internal readonly record struct Prepared(LogicalBounds Bounds, StyleSheet[] Themes, StyleSheet[] Authors, Sizing Sizing);
    private readonly record struct OwnedLocalValue(double Value, long Order);
    private OwnedLocalValue? _ownedHeight;
    private OwnedLocalValue? _ownedMinimumHeight;
    private LogicalBounds? _preparedBounds;
    private StyleSheet[]? _preparedThemes;
    private StyleSheet[]? _preparedAuthors;
    private double? _preparedActionRowsContentHeight;
    private double? _preparedMinimumWidth;
    private double? _preparedMinimumHeight;

    private bool NeedsPreparation(LogicalBounds bounds, IReadOnlyList<StyleSheet> themes,
        IReadOnlyList<StyleSheet> authors, Sizing sizing)
    {
        if (_preparedBounds is not { } previous || previous.Width != bounds.Width || previous.Height != bounds.Height)
            return true;
        if (!SameReferences(_preparedThemes, themes) || !SameReferences(_preparedAuthors, authors)) return true;
        return _preparedActionRowsContentHeight != sizing.ActionRowsContentHeight ||
            _preparedMinimumWidth != sizing.MinimumWidth || _preparedMinimumHeight != sizing.MinimumHeight;
    }

    private Sizing Measure(UiRoot root, LogicalBounds bounds, MessageDialogStyleMetrics metrics,
        bool ignoreOwnedActionHeight, bool ignoreOwnedActionMinimumHeight)
    {
        double minimumWidth = Math.Max(metrics.ShellMinimumWidth,
            metrics.ShellHorizontalEdges + metrics.ActionsHorizontalEdges + metrics.WidestActionOuterWidth);
        MessageDialogStyleMetrics minimumMetrics = minimumWidth == bounds.Width ? metrics :
            MessageDialogStyleMetrics.Capture(root, shell, message, actions, actionButtons,
                new LogicalBounds(bounds.X, bounds.Y, minimumWidth, bounds.Height),
                ignoreOwnedActionHeight, ignoreOwnedActionMinimumHeight);
        double widerMinimum = Math.Max(minimumWidth, minimumMetrics.ShellHorizontalEdges +
            minimumMetrics.ActionsHorizontalEdges + minimumMetrics.WidestActionOuterWidth);
        if (widerMinimum != minimumWidth)
        {
            minimumWidth = widerMinimum;
            minimumMetrics = MessageDialogStyleMetrics.Capture(root, shell, message, actions, actionButtons,
                new LogicalBounds(bounds.X, bounds.Y, minimumWidth, bounds.Height),
                ignoreOwnedActionHeight, ignoreOwnedActionMinimumHeight);
        }
        double actionRowsContentHeight = ActionRowsContentHeight(metrics);
        double minimumActionRowsContentHeight = minimumWidth == bounds.Width
            ? actionRowsContentHeight
            : ActionRowsContentHeight(minimumMetrics);
        double minimumHeight = metrics.ShellVerticalEdges + metrics.ShellRowGap +
            (minimumActionRowsContentHeight + minimumMetrics.ActionsVerticalEdges +
                minimumMetrics.ActionRowVerticalMargins) +
            metrics.MessageMinimumOuterHeight + metrics.MessageMarginsVertical;
        return new(actionRowsContentHeight, minimumWidth, minimumHeight);
    }

    private static bool SameReferences(IReadOnlyList<StyleSheet>? left, IReadOnlyList<StyleSheet> right)
    {
        if (left is null || left.Count != right.Count) return false;
        for (int i = 0; i < right.Count; i++)
            if (!ReferenceEquals(left[i], right[i])) return false;
        return true;
    }

    private void ReleaseDerivedAllocation()
    {
        Release(LayoutProperties.Height, _ownedHeight);
        Release(LayoutProperties.MinHeight, _ownedMinimumHeight);
        _ownedHeight = _ownedMinimumHeight = null;
    }

    private bool IsOwnedAllocation(StyleProperty<LayoutLength> property, OwnedLocalValue? owned) =>
        owned is { } value && actions.LocalStyle.TryGetEntry(property, out object? current, out long order) &&
        order == value.Order && Equals(current, LayoutLength.Pixels(value.Value));

    private bool OwnsActionHeight => IsOwnedAllocation(LayoutProperties.Height, _ownedHeight);
    private bool OwnsActionMinimumHeight => IsOwnedAllocation(LayoutProperties.MinHeight, _ownedMinimumHeight);

    private void Release(StyleProperty<LayoutLength> property, OwnedLocalValue? owned)
    {
        if (IsOwnedAllocation(property, owned)) actions.LocalStyle.Clear(property);
    }

    private OwnedLocalValue SetDerivedAllocation(StyleProperty<LayoutLength> property, double value)
    {
        LayoutLength allocation = LayoutLength.Pixels(value);
        actions.LocalStyle.Set(property, allocation);
        if (!actions.LocalStyle.TryGetEntry(property, out object? current, out long order) || !Equals(current, allocation))
            throw new InvalidOperationException("The generated message dialog row allocation was not retained.");
        return new OwnedLocalValue(value, order);
    }

    private double ActionRowsContentHeight(MessageDialogStyleMetrics metrics)
    {
        double minimumContentHeight = OwnsActionMinimumHeight ? 0 : metrics.ActionsMinimumContentHeight;
        double arrangedHeight = BlockLayout.ClampContentSize(
            MessageDialogStyleMetrics.ArrangeActionRows(metrics.ActionSizes, metrics.ActionsContentWidth,
                metrics.ActionColumnGap, metrics.ActionRowGap),
            minimumContentHeight, metrics.ActionsMaximumContentHeight);
        if (OwnsActionHeight || metrics.DeriveActionsHeight || metrics.DeriveActionsMinimumHeight)
            return arrangedHeight;
        return metrics.ActionsAllocatedContentHeight ?? arrangedHeight;
    }

    internal (double Width, double Height) Prepare(UiRoot root, LogicalBounds bounds) =>
        Prepare(root, bounds, out _);

    private (double Width, double Height) Prepare(UiRoot root, LogicalBounds bounds, out Sizing sizing)
    {
        MessageDialogStyleMetrics metrics = MessageDialogStyleMetrics.Capture(root, shell, message, actions,
            actionButtons, bounds);
        sizing = Measure(root, bounds, metrics, ignoreOwnedActionHeight: false,
            ignoreOwnedActionMinimumHeight: false);
        double allocation = sizing.ActionRowsContentHeight;
        double styleAllocation = allocation + (metrics.ActionsBoxSizing == LayoutBoxSizing.BorderBox ? metrics.ActionsVerticalEdges : 0);
        if (metrics.DeriveActionsHeight) _ownedHeight = SetDerivedAllocation(LayoutProperties.Height, styleAllocation);
        if (metrics.DeriveActionsMinimumHeight) _ownedMinimumHeight = SetDerivedAllocation(LayoutProperties.MinHeight, styleAllocation);
        message.ViewportHeight = Math.Max(metrics.MessageMinimumViewportHeight,
            bounds.Height - metrics.ShellVerticalEdges - metrics.ShellRowGap -
            (allocation + metrics.ActionsVerticalEdges + metrics.ActionRowVerticalMargins) -
            metrics.MessageMarginsVertical - metrics.MessageBoxEdgesVertical);
        return (sizing.MinimumWidth, sizing.MinimumHeight);
    }

    internal Prepared? PrepareForUpdate(UiRoot root, ControlCoordinator coordinator, LogicalBounds bounds)
    {
        IReadOnlyList<StyleSheet> themes = root.ThemeStyleSheets;
        IReadOnlyList<StyleSheet> authors = root.StyleSheets;
        coordinator.ResolveStylesForViewport(bounds);
        MessageDialogStyleMetrics current = MessageDialogStyleMetrics.Capture(root, shell, message, actions,
            actionButtons, bounds, OwnsActionHeight, OwnsActionMinimumHeight);
        Sizing currentSizing = Measure(root, bounds, current, OwnsActionHeight, OwnsActionMinimumHeight);
        if (!NeedsPreparation(bounds, themes, authors, currentSizing)) return null;
        StyleSheet[] themeSnapshot = themes.ToArray();
        StyleSheet[] authorSnapshot = authors.ToArray();
        ReleaseDerivedAllocation();
        coordinator.ResolveStylesForViewport(bounds);
        (double width, double height) = Prepare(root, bounds, out Sizing sizing);
        return new Prepared(bounds, themeSnapshot, authorSnapshot,
            sizing with { MinimumWidth = width, MinimumHeight = height });
    }

    internal (double Width, double Height)? Update(UiRoot root, ControlCoordinator coordinator,
        LogicalBounds bounds, Func<LogicalBounds, IReadOnlyList<ControlPlacement>>? arrange)
    {
        Prepared? prepared = PrepareForUpdate(root, coordinator, bounds);
        coordinator.Update(bounds, arrange);
        if (prepared is not { } completed) return null;
        Complete(completed);
        return (completed.Sizing.MinimumWidth, completed.Sizing.MinimumHeight);
    }

    internal void Complete(Prepared prepared)
    {
        _preparedBounds = prepared.Bounds;
        _preparedThemes = prepared.Themes;
        _preparedAuthors = prepared.Authors;
        _preparedActionRowsContentHeight = prepared.Sizing.ActionRowsContentHeight;
        _preparedMinimumWidth = prepared.Sizing.MinimumWidth;
        _preparedMinimumHeight = prepared.Sizing.MinimumHeight;
    }

    private readonly record struct MessageDialogStyleMetrics(double ShellPaddingLeft, double ShellPaddingRight,
        double ShellPaddingTop, double ShellPaddingBottom, double ShellBorderHorizontal, double ShellBorderVertical,
        double ShellRowGap, double ShellMinimumWidth, double MessageMinimumOuterHeight,
        double MessageMinimumViewportHeight, double MessageMarginsVertical, double MessageBoxEdgesVertical,
        double ActionRowGap, double ActionColumnGap, double ActionsHorizontalEdges, double ActionsVerticalEdges,
        LayoutBoxSizing ActionsBoxSizing, bool DeriveActionsHeight, bool DeriveActionsMinimumHeight,
        double ActionRowVerticalMargins, double? ActionsAllocatedContentHeight, double ActionsMinimumContentHeight,
        double ActionsMaximumContentHeight, double ActionsContentWidth, ActionSize[] ActionSizes)
    {
        internal double WidestActionOuterWidth => ActionSizes.Max(size => size.Width);
        internal double ShellHorizontalEdges => ShellPaddingLeft + ShellPaddingRight + ShellBorderHorizontal;
        internal double ShellVerticalEdges => ShellPaddingTop + ShellPaddingBottom + ShellBorderVertical;

        internal static double ArrangeActionRows(IReadOnlyList<ActionSize> sizes, double availableWidth,
            double columnGap, double rowGap)
        {
            double totalHeight = 0;
            double rowWidth = 0;
            double rowHeight = 0;
            int rowCount = 0;
            foreach (ActionSize size in sizes)
            {
                double nextWidth = rowCount == 0 ? size.Width : rowWidth + columnGap + size.Width;
                if (rowCount != 0 && nextWidth > availableWidth)
                {
                    totalHeight += rowHeight + rowGap;
                    rowWidth = size.Width;
                    rowHeight = size.Height;
                    rowCount++;
                    continue;
                }
                rowWidth = nextWidth;
                rowHeight = Math.Max(rowHeight, size.Height);
                rowCount++;
            }
            return rowCount == 0 ? 0 : totalHeight + rowHeight;
        }

        internal static MessageDialogStyleMetrics Capture(UiRoot root, UiElement shell, ScrollPanel message,
            UiElement actions, IReadOnlyList<Button> actionButtons, LogicalBounds viewport,
            bool ignoreOwnedActionHeight = false, bool ignoreOwnedActionMinimumHeight = false)
        {
            double shellPaddingLeft = Read(shell, LayoutProperties.PaddingLeft, "shell padding-left");
            double shellPaddingRight = Read(shell, LayoutProperties.PaddingRight, "shell padding-right");
            double shellPaddingTop = Read(shell, LayoutProperties.PaddingTop, "shell padding-top");
            double shellPaddingBottom = Read(shell, LayoutProperties.PaddingBottom, "shell padding-bottom");
            (double shellBorderHorizontal, double shellBorderVertical) = BlockLayout.BorderExtents(shell);
            (double actionRowBorderHorizontal, double actionRowBorderVertical) = BlockLayout.BorderExtents(actions);
            (double messageBorderHorizontal, double messageBorderVertical) = BlockLayout.BorderExtents(message);

            double actionsPaddingLeft = Read(actions, LayoutProperties.PaddingLeft, "action-row padding-left");
            double actionsPaddingRight = Read(actions, LayoutProperties.PaddingRight, "action-row padding-right");
            double actionsPaddingTop = Read(actions, LayoutProperties.PaddingTop, "action-row padding-top");
            double actionsPaddingBottom = Read(actions, LayoutProperties.PaddingBottom, "action-row padding-bottom");
            double messagePaddingTop = Read(message, LayoutProperties.PaddingTop, "message padding-top");
            double messagePaddingBottom = Read(message, LayoutProperties.PaddingBottom, "message padding-bottom");
            double actionRowMarginLeft = Read(actions, LayoutProperties.MarginLeft, "action-row margin-left");
            double actionRowMarginRight = Read(actions, LayoutProperties.MarginRight, "action-row margin-right");
            double actionRowMarginTop = Read(actions, LayoutProperties.MarginTop, "action-row margin-top");
            double actionRowMarginBottom = Read(actions, LayoutProperties.MarginBottom, "action-row margin-bottom");
            double messageMarginTop = Read(message, LayoutProperties.MarginTop, "message margin-top");
            double messageMarginBottom = Read(message, LayoutProperties.MarginBottom, "message margin-bottom");

            double shellEdgesHorizontal = shellPaddingLeft + shellPaddingRight + shellBorderHorizontal;
            double shellEdgesVertical = shellPaddingTop + shellPaddingBottom + shellBorderVertical;
            double actionsBoxEdgesHorizontal = actionsPaddingLeft + actionsPaddingRight + actionRowBorderHorizontal;
            double actionsBoxEdgesVertical = actionsPaddingTop + actionsPaddingBottom + actionRowBorderVertical;
            double actionsEdgesHorizontal = actionsBoxEdgesHorizontal + actionRowMarginLeft + actionRowMarginRight;
            double actionsEdgesVertical = actionsBoxEdgesVertical;
            LayoutBoxSizing actionsBoxSizing = Read(actions, LayoutProperties.BoxSizing, "action-row box-sizing");
            double shellContentWidth = Math.Max(0, viewport.Width - shellEdgesHorizontal);
            double actionsContentWidth = ResolveActionContentWidth(root, actions, shellContentWidth, actionsBoxEdgesHorizontal,
                actionRowMarginLeft + actionRowMarginRight);
            double actionRowContainingHeight = Math.Max(0, viewport.Height - shellEdgesVertical);
            double actionsMinimum = ignoreOwnedActionMinimumHeight ? 0 :
                BlockLayout.ResolveDefiniteContentLength(root, actions, LayoutProperties.MinHeight,
                    actionRowContainingHeight, actionsBoxEdgesVertical) ?? 0;
            bool deriveActionsHeight = actions.TryGetEffectiveStyle(LayoutProperties.Height,
                out EffectiveStyle<LayoutLength> actionHeightStyle) && actionHeightStyle.Value.IsAuto;
            bool deriveActionsMinimumHeight = actions.TryGetEffectiveStyle(LayoutProperties.MinHeight,
                out EffectiveStyle<LayoutLength> actionMinimumHeightStyle) && actionMinimumHeightStyle.Value.IsAuto;
            double actionsMaximum = BlockLayout.ResolveDefiniteContentLength(root, actions, LayoutProperties.MaxHeight,
                actionRowContainingHeight, actionsBoxEdgesVertical) ?? double.PositiveInfinity;
            actionsMaximum = Math.Max(actionsMinimum, actionsMaximum);
            double? requestedActionsHeight = ignoreOwnedActionHeight ? null :
                BlockLayout.ResolveDefiniteContentLength(root, actions, LayoutProperties.Height,
                    actionRowContainingHeight, actionsBoxEdgesVertical, floor: false);
            double? actionsAllocatedContentHeight = requestedActionsHeight.HasValue
                ? BlockLayout.ClampContentSize(Math.Max(0, requestedActionsHeight.Value), actionsMinimum, actionsMaximum)
                : null;
            ActionSize[] actionSizes = new ActionSize[actionButtons.Count];
            for (int i = 0; i < actionButtons.Count; i++)
            {
                Button action = actionButtons[i];
                (double borderHorizontal, double borderVertical) = BlockLayout.BorderExtents(action);
                double boxEdgesHorizontal = Read(action, LayoutProperties.PaddingLeft, "action padding-left") +
                    Read(action, LayoutProperties.PaddingRight, "action padding-right") + borderHorizontal;
                double boxEdgesVertical = Read(action, LayoutProperties.PaddingTop, "action padding-top") +
                    Read(action, LayoutProperties.PaddingBottom, "action padding-bottom") + borderVertical;
                double actionWidth = ReadFlexMainContentSize(root, action, LayoutProperties.Width, actionsContentWidth,
                    boxEdgesHorizontal, "action width");
                double actionHeight = ReadConstrainedContentSize(root, action, LayoutProperties.Height, actionsAllocatedContentHeight,
                    boxEdgesVertical, "action height");
                double outerWidth = actionWidth + boxEdgesHorizontal + Read(action, LayoutProperties.MarginLeft, "action margin-left") +
                    Read(action, LayoutProperties.MarginRight, "action margin-right");
                double outerHeight = actionHeight + boxEdgesVertical + Read(action, LayoutProperties.MarginTop, "action margin-top") +
                    Read(action, LayoutProperties.MarginBottom, "action margin-bottom");
                actionSizes[i] = new ActionSize(outerWidth, outerHeight);
            }

            double shellMinimumWidth = ReadLength(root, shell, LayoutProperties.MinWidth, viewport.Width,
                "shell minimum width", allowZero: true);
            double messageBasis = Math.Max(0, viewport.Height - shellEdgesVertical);
            double messageMinHeight = ReadLength(root, message, LayoutProperties.MinHeight, messageBasis,
                "message minimum height", allowZero: true);
            double messageOuterMinHeight = messageMinHeight +
                (Read(message, LayoutProperties.BoxSizing, "message box-sizing") == LayoutBoxSizing.BorderBox
                    ? 0 : messagePaddingTop + messagePaddingBottom + messageBorderVertical);
            double messageBoxEdgesVertical = messagePaddingTop + messagePaddingBottom + messageBorderVertical;
            double viewportMinimumHeight = Math.Max(1, messageOuterMinHeight - messageBoxEdgesVertical);
            double rowGap = Read(actions, LayoutProperties.RowGap, "action row gap");
            double columnGap = Read(actions, LayoutProperties.ColumnGap, "action column gap");

            return new MessageDialogStyleMetrics(shellPaddingLeft, shellPaddingRight, shellPaddingTop, shellPaddingBottom,
                shellBorderHorizontal, shellBorderVertical, Read(shell, LayoutProperties.RowGap, "shell row gap"),
                shellMinimumWidth, messageOuterMinHeight,
                viewportMinimumHeight, messageMarginTop + messageMarginBottom, messageBoxEdgesVertical,
                rowGap, columnGap, actionsEdgesHorizontal, actionsEdgesVertical, actionsBoxSizing,
                deriveActionsHeight, deriveActionsMinimumHeight,
                actionRowMarginTop + actionRowMarginBottom, actionsAllocatedContentHeight, actionsMinimum,
                actionsMaximum, actionsContentWidth, actionSizes);
        }

        private static double ResolveActionContentWidth(UiRoot root, UiElement actions, double shellContentWidth,
            double boxEdges, double margins)
        {
            double minimum = BlockLayout.ResolveDefiniteContentLength(root, actions, LayoutProperties.MinWidth,
                shellContentWidth, boxEdges) ?? 0;
            double maximum = BlockLayout.ResolveDefiniteContentLength(root, actions, LayoutProperties.MaxWidth,
                shellContentWidth, boxEdges) ?? double.PositiveInfinity;
            maximum = Math.Max(minimum, maximum);
            double? specified = BlockLayout.ResolveDefiniteContentLength(root, actions, LayoutProperties.Width,
                shellContentWidth, boxEdges, floor: false);
            double contentWidth = specified.HasValue
                ? Math.Max(0, specified.Value)
                : Math.Max(0, shellContentWidth - margins - boxEdges);
            return BlockLayout.ClampContentSize(contentWidth, minimum, maximum);
        }

        private static double Read(UiElement element, StyleProperty<double> property, string role)
        {
            if (!element.TryGetEffectiveStyle(property, out EffectiveStyle<double> effective) ||
                !double.IsFinite(effective.Value) || effective.Value < 0)
                throw new InvalidOperationException($"The generated message dialog {role} must resolve to a finite non-negative pixel value.");
            return effective.Value;
        }

        private static T Read<T>(UiElement element, StyleProperty<T> property, string role) where T : struct
        {
            if (!element.TryGetEffectiveStyle(property, out EffectiveStyle<T> effective))
                throw new InvalidOperationException($"The generated message dialog {role} must resolve to a value.");
            return effective.Value;
        }

        private static double ReadLength(UiRoot root, UiElement element, StyleProperty<LayoutLength> property,
            double? percentageBasis, string role, bool allowZero)
        {
            if (!element.TryGetEffectiveStyle(property, out EffectiveStyle<LayoutLength> effective))
                throw new InvalidOperationException($"The generated message dialog {role} must resolve to a definite length.");
            double? resolved = BlockLayout.ResolveDefiniteLength(root, element, effective.Value, property.Name, percentageBasis);
            if (resolved is not double value || !double.IsFinite(value) || (allowZero ? value < 0 : value <= 0))
                throw new InvalidOperationException($"The generated message dialog {role} must resolve to a finite {(allowZero ? "non-negative" : "positive")} definite length.");
            return value;
        }

        private static double ReadFlexMainContentSize(UiRoot root, UiElement element,
            StyleProperty<LayoutLength> property, double percentageBasis, double edges, string role)
        {
            if (!element.TryGetEffectiveStyle(LayoutProperties.FlexBasis, out EffectiveStyle<LayoutLength> basisStyle))
                throw new InvalidOperationException($"The generated message dialog {role} flex-basis must resolve to a value.");
            double? specified = BlockLayout.ResolveDefiniteContentLength(root, element, property, percentageBasis, edges, floor: false);
            double? basis = basisStyle.Value.IsAuto
                ? specified
                : BlockLayout.ResolveDefiniteContentLength(root, element, LayoutProperties.FlexBasis, percentageBasis, edges, floor: false);
            if (basis is not double basisValue || !double.IsFinite(basisValue))
                throw new InvalidOperationException($"The generated message dialog {role} must resolve to a finite definite length.");

            StyleProperty<LayoutLength> minimumProperty = ReferenceEquals(property, LayoutProperties.Width)
                ? LayoutProperties.MinWidth : LayoutProperties.MinHeight;
            StyleProperty<LayoutLength> maximumProperty = ReferenceEquals(property, LayoutProperties.Width)
                ? LayoutProperties.MaxWidth : LayoutProperties.MaxHeight;
            double minimum = BlockLayout.ResolveDefiniteContentLength(root, element, minimumProperty, percentageBasis, edges) ?? 0;
            double maximum = BlockLayout.ResolveDefiniteContentLength(root, element, maximumProperty, percentageBasis, edges) ?? double.PositiveInfinity;
            return BlockLayout.ClampContentSize(Math.Max(0, basisValue), minimum, Math.Max(minimum, maximum));
        }

        private static double ReadConstrainedContentSize(UiRoot root, UiElement element,
            StyleProperty<LayoutLength> property, double? percentageBasis, double edges, string role)
        {
            double? specified = BlockLayout.ResolveDefiniteContentLength(root, element, property, percentageBasis, edges);
            if (specified is not double value || !double.IsFinite(value))
                throw new InvalidOperationException($"The generated message dialog {role} must resolve to a finite definite length.");

            StyleProperty<LayoutLength> minimumProperty = ReferenceEquals(property, LayoutProperties.Width)
                ? LayoutProperties.MinWidth : LayoutProperties.MinHeight;
            StyleProperty<LayoutLength> maximumProperty = ReferenceEquals(property, LayoutProperties.Width)
                ? LayoutProperties.MaxWidth : LayoutProperties.MaxHeight;
            double minimum = BlockLayout.ResolveDefiniteContentLength(root, element, minimumProperty, percentageBasis, edges) ?? 0;
            double maximum = BlockLayout.ResolveDefiniteContentLength(root, element, maximumProperty, percentageBasis, edges) ?? double.PositiveInfinity;
            return BlockLayout.ClampContentSize(value, minimum, Math.Max(minimum, maximum));
        }
    }
}
