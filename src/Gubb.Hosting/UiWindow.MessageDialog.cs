using Gubb.Controls;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Hosting;

public sealed partial class UiWindow
{
    /// <summary>Starts an owned, blocking message window with one OK action.</summary>
    /// <param name="title">The title shown by the message window.</param>
    /// <param name="message">The message shown above its OK action.</param>
    /// <returns>Started when the child opened, Busy when another owner operation is active, or Unavailable when the window cannot open it.</returns>
    /// <exception cref="ArgumentException">The title is blank or contains a null character.</exception>
    /// <exception cref="ArgumentNullException">The message is null.</exception>
    /// <exception cref="InvalidOperationException">The call is made off the owner thread.</exception>
    public UiPromptStartResult TryShowMessageDialog(string title, string message)
    {
        var options = UiMessageBoxOptions.ForButtons(title, message, UiMessageBoxKind.Information, UiMessageBoxButtonSet.Ok);
        return TryShowOwnedMessageChild(options, onCompleted: null, legacyEnterCloses: true);
    }

    /// <summary>Starts an owned, blocking message box and reports its chosen action after normal retirement.</summary>
    /// <param name="options">The title, message, button set, icon and safe action.</param>
    /// <param name="onCompleted">Receives the selected action ID after the child retires normally.</param>
    /// <returns>Started when the child opened, Busy when another owner operation is active, or Unavailable when the window cannot open it.</returns>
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

            var actionRow = new MessageDialogPreparation.ActionRow { Tag = "div" };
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
            Root.SetInheritedThemeStyleSheets(owner.Content.Root.ThemeStyleSheets, inheritOwner: true);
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
            child?.Coordinator?.SetShowFocusCues(show: true);
            Control? focused = child?.Coordinator?.CaptureKeyboardFocus().Control as Control;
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

internal sealed class MessageDialogPreparation(UiElement shell, ScrollPanel message,
    MessageDialogPreparation.ActionRow actions,
    IReadOnlyList<Button> actionButtons)
{
    internal sealed class ActionRow : UiElement
    {
        private double? _allocatedHeight;
        private double? _allocatedMinimumHeight;

        internal bool SetAllocations(double? height, double? minimumHeight)
        {
            if (_allocatedHeight == height && _allocatedMinimumHeight == minimumHeight) return false;

            _allocatedHeight = height;
            _allocatedMinimumHeight = minimumHeight;
            InvalidateMeasure();
            return true;
        }

        internal override bool TryGetAllocatedLength(StyleProperty<LayoutLength> property, out LayoutLength value)
        {
            value = default;
            if (!ReferenceEquals(property, LayoutProperties.Height) &&
                !ReferenceEquals(property, LayoutProperties.MinHeight)) return false;
            if (!TryGetEffectiveStyle(property, out EffectiveStyle<LayoutLength> effective) || !effective.Value.IsAuto)
                return false;

            double? allocation = ReferenceEquals(property, LayoutProperties.Height)
                ? _allocatedHeight
                : _allocatedMinimumHeight;
            if (allocation is not double pixels) return false;

            value = LayoutLength.Pixels(pixels);
            return true;
        }
    }

    internal readonly record struct ActionSize(double Width, double Height);
    internal readonly record struct Sizing(double ActionRowsContentHeight, double MinimumWidth, double MinimumHeight,
        double? ActionsHeightAllocation, double? ActionsMinimumHeightAllocation);
    internal readonly record struct Prepared(LogicalBounds Bounds, StyleSheet[] Themes, StyleSheet[] Authors, Sizing Sizing);
    private LogicalBounds? _preparedBounds;
    private StyleSheet[]? _preparedThemes;
    private StyleSheet[]? _preparedAuthors;
    private Sizing? _preparedSizing;

    private bool NeedsPreparation(LogicalBounds bounds, IReadOnlyList<StyleSheet> themes,
        IReadOnlyList<StyleSheet> authors, Sizing sizing)
    {
        if (_preparedBounds is not { } previous || previous.Width != bounds.Width || previous.Height != bounds.Height)
            return true;
        if (!SameReferences(_preparedThemes, themes) || !SameReferences(_preparedAuthors, authors)) return true;
        return _preparedSizing != sizing;
    }

    private Sizing Measure(UiRoot root, LogicalBounds bounds, MessageDialogStyleMetrics metrics)
    {
        double minimumWidth = Math.Max(metrics.ShellMinimumWidth,
            metrics.ShellHorizontalEdges + metrics.ActionsHorizontalEdges + metrics.WidestActionOuterWidth);
        MessageDialogStyleMetrics minimumMetrics = minimumWidth == bounds.Width ? metrics :
            MessageDialogStyleMetrics.Capture(root, shell, message, actions, actionButtons,
                new LogicalBounds(bounds.X, bounds.Y, minimumWidth, bounds.Height));
        double widerMinimum = Math.Max(minimumWidth, minimumMetrics.ShellHorizontalEdges +
            minimumMetrics.ActionsHorizontalEdges + minimumMetrics.WidestActionOuterWidth);
        if (widerMinimum != minimumWidth)
        {
            minimumWidth = widerMinimum;
            minimumMetrics = MessageDialogStyleMetrics.Capture(root, shell, message, actions, actionButtons,
                new LogicalBounds(bounds.X, bounds.Y, minimumWidth, bounds.Height));
        }
        double actionRowsContentHeight = ActionRowsContentHeight(metrics);
        double minimumActionRowsContentHeight = minimumWidth == bounds.Width
            ? actionRowsContentHeight
            : ActionRowsContentHeight(minimumMetrics);
        double minimumHeight = metrics.ShellVerticalEdges + metrics.ShellRowGap +
            (minimumActionRowsContentHeight + minimumMetrics.ActionsVerticalEdges +
                minimumMetrics.ActionRowVerticalMargins) +
            metrics.MessageMinimumOuterHeight + metrics.MessageMarginsVertical;
        double styleAllocation = actionRowsContentHeight +
            (metrics.ActionsBoxSizing == LayoutBoxSizing.BorderBox ? metrics.ActionsVerticalEdges : 0);
        return new(actionRowsContentHeight, minimumWidth, minimumHeight,
            metrics.DeriveActionsHeight ? styleAllocation : null,
            metrics.DeriveActionsMinimumHeight ? styleAllocation : null);
    }

    private static bool SameReferences(IReadOnlyList<StyleSheet>? left, IReadOnlyList<StyleSheet> right)
    {
        if (left is null || left.Count != right.Count) return false;
        for (int i = 0; i < right.Count; i++)
            if (!ReferenceEquals(left[i], right[i])) return false;
        return true;
    }

    private double ActionRowsContentHeight(MessageDialogStyleMetrics metrics)
    {
        double arrangedHeight = BlockLayout.ClampContentSize(
            MessageDialogStyleMetrics.ArrangeActionRows(metrics.ActionSizes, metrics.ActionsContentWidth,
                metrics.ActionColumnGap, metrics.ActionRowGap),
            metrics.ActionsMinimumContentHeight, metrics.ActionsMaximumContentHeight);
        return metrics.ActionsAllocatedContentHeight ?? arrangedHeight;
    }

    internal (double Width, double Height) Prepare(UiRoot root, LogicalBounds bounds)
    {
        Sizing sizing = PrepareSizing(root, bounds);
        return (sizing.MinimumWidth, sizing.MinimumHeight);
    }

    private Sizing PrepareSizing(UiRoot root, LogicalBounds bounds)
    {
        MessageDialogStyleMetrics metrics = MessageDialogStyleMetrics.Capture(root, shell, message, actions,
            actionButtons, bounds);
        Sizing sizing = Measure(root, bounds, metrics);
        ApplySizing(bounds, metrics, sizing);
        return sizing;
    }

    private bool ApplySizing(LogicalBounds bounds, MessageDialogStyleMetrics metrics, Sizing sizing)
    {
        bool allocationChanged = actions.SetAllocations(sizing.ActionsHeightAllocation,
            sizing.ActionsMinimumHeightAllocation);
        double allocation = sizing.ActionRowsContentHeight;
        message.ViewportHeight = Math.Max(metrics.MessageMinimumViewportHeight,
            bounds.Height - metrics.ShellVerticalEdges - metrics.ShellRowGap -
            (allocation + metrics.ActionsVerticalEdges + metrics.ActionRowVerticalMargins) -
            metrics.MessageMarginsVertical - metrics.MessageBoxEdgesVertical);
        return allocationChanged;
    }

    internal Prepared? PrepareForUpdate(UiRoot root, ControlCoordinator coordinator, LogicalBounds bounds)
    {
        IReadOnlyList<StyleSheet> themes = root.ThemeStyleSheets;
        IReadOnlyList<StyleSheet> authors = root.StyleSheets;
        coordinator.ResolveStylesForViewport(bounds);
        MessageDialogStyleMetrics current = MessageDialogStyleMetrics.Capture(root, shell, message, actions,
            actionButtons, bounds);
        Sizing currentSizing = Measure(root, bounds, current);
        bool allocationChanged = ApplySizing(bounds, current, currentSizing);
        if (!allocationChanged && !NeedsPreparation(bounds, themes, authors, currentSizing)) return null;

        return new Prepared(bounds, themes.ToArray(), authors.ToArray(), currentSizing);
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
        _preparedSizing = prepared.Sizing;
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
            UiElement actions, IReadOnlyList<Button> actionButtons, LogicalBounds viewport)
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
            double actionsMinimum = BlockLayout.ResolveDefiniteContentLength(root, actions, LayoutProperties.MinHeight,
                actionRowContainingHeight, actionsBoxEdgesVertical) ?? 0;
            bool deriveActionsHeight = actions.TryGetEffectiveStyle(LayoutProperties.Height,
                out EffectiveStyle<LayoutLength> actionHeightStyle) && actionHeightStyle.Value.IsAuto;
            bool deriveActionsMinimumHeight = actions.TryGetEffectiveStyle(LayoutProperties.MinHeight,
                out EffectiveStyle<LayoutLength> actionMinimumHeightStyle) && actionMinimumHeightStyle.Value.IsAuto;
            double actionsMaximum = BlockLayout.ResolveDefiniteContentLength(root, actions, LayoutProperties.MaxHeight,
                actionRowContainingHeight, actionsBoxEdgesVertical) ?? double.PositiveInfinity;
            actionsMaximum = Math.Max(actionsMinimum, actionsMaximum);
            double? requestedActionsHeight = BlockLayout.ResolveDefiniteContentLength(root, actions, LayoutProperties.Height,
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
