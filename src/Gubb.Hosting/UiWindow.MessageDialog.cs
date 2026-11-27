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
        return TryShowOwnedMessageChild(options, onCompleted: null, showKindCue: false, legacyEnterCloses: true);
    }

    /// <summary>Starts an owned, blocking message box and reports its chosen action after normal retirement.</summary>
    /// <returns>Whether the message box started, an owner operation was already active, or the window is unavailable.</returns>
    /// <exception cref="ArgumentNullException">The options or completion callback is null.</exception>
    /// <exception cref="InvalidOperationException">The call is made off the owner thread.</exception>
    public UiPromptStartResult TryShowMessageBox(UiMessageBoxOptions options, Action<string> onCompleted)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(onCompleted);
        return TryShowOwnedMessageChild(options, onCompleted, showKindCue: true, legacyEnterCloses: false);
    }

    private UiPromptStartResult TryShowOwnedMessageChild(UiMessageBoxOptions options, Action<string>? onCompleted,
        bool showKindCue, bool legacyEnterCloses)
    {
        VerifyOwnerThread();
        if (_state != UiWindowState.Open || _context.IsRetained || _context.FormOpeningCancelled ||
            _geometry is null || _coordinator is null || _renderSession is null || _native is null || _interactionsStopped)
            return UiPromptStartResult.Unavailable;
        if (_ownerModalReservation is not null || _filePickerRequest is not null || _prompt is not null ||
            _nativeClosing is not null || _context.IsOpening)
            return UiPromptStartResult.Busy;
        try { ValidateOwnerModalFrame(UiFrameMode.GubbDrawn); }
        catch (NotSupportedException) { return UiPromptStartResult.Unavailable; }

        const double padding = 16;
        const double gap = 12;
        const double actionHeight = 34;
        const double actionWidth = 88;
        const double actionGap = 8;
        const double minimumMessageHeight = 36;
        const double initialHeight = 180;
        const double minimumContentWidth = 240;
        int MinimumActionRows(double width) =>
            (options.Actions.Count + ActionsPerRow(width) - 1) / ActionsPerRow(width);
        int ActionsPerRow(double width) =>
            Math.Max(1, (int)Math.Floor((width - padding * 2 + actionGap) / (actionWidth + actionGap)));
        double ActionRowsHeight(int rows) => rows * actionHeight + (rows - 1) * actionGap;

        double minimumActionRowsHeight = ActionRowsHeight(MinimumActionRows(minimumContentWidth));
        double minimumContentHeight = padding * 2 + gap + minimumActionRowsHeight + minimumMessageHeight;

        var root = new UiRoot();
        var layout = new UiElement { Tag = "div" };
        layout.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        layout.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        layout.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
        layout.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Percentage(100));
        layout.LocalStyle.Set(LayoutProperties.BoxSizing, LayoutBoxSizing.BorderBox);
        layout.LocalStyle.Set(LayoutProperties.PaddingLeft, padding);
        layout.LocalStyle.Set(LayoutProperties.PaddingRight, padding);
        layout.LocalStyle.Set(LayoutProperties.PaddingTop, padding);
        layout.LocalStyle.Set(LayoutProperties.PaddingBottom, padding);
        layout.LocalStyle.Set(LayoutProperties.Gap, gap);
        layout.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
        layout.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));

        double initialRowsHeight = ActionRowsHeight(MinimumActionRows(400));
        var scroll = new ScrollPanel(Math.Max(minimumMessageHeight,
            Math.Max(initialHeight, minimumContentHeight) - padding * 2 - gap - initialRowsHeight));
        scroll.LocalStyle.Set(LayoutProperties.FlexGrow, 1);
        scroll.LocalStyle.Set(LayoutProperties.FlexShrink, 1);
        scroll.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(0));
        scroll.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
        scroll.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(minimumMessageHeight));
        if (showKindCue)
        {
            var cue = new Label { Tag = "label", Text = KindLabel(options.Kind) };
            cue.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            cue.LocalStyle.Set(StyleProperties.FontWeight, FontWeight.Bold);
            scroll.Content.Add(cue);
        }
        var body = new UiElement { Tag = "label" };
        body.LocalStyle.Set(StyleProperties.WhiteSpace, WhiteSpaceMode.PreWrap);
        body.LocalStyle.Set(StyleProperties.OverflowWrap, OverflowWrapMode.Anywhere);
        body.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        body.Add(new UiText(options.Message));
        scroll.Content.Add(body);

        var actionRow = new UiElement { Tag = "div" };
        actionRow.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        actionRow.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        actionRow.LocalStyle.Set(LayoutProperties.Wrap, FlexWrap.Wrap);
        actionRow.LocalStyle.Set(LayoutProperties.Gap, actionGap);
        actionRow.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(initialRowsHeight));
        actionRow.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(initialRowsHeight));
        actionRow.LocalStyle.Set(LayoutProperties.FlexShrink, 0);
        UiWindow? dialog = null;
        string? requestedAction = null;
        string? acceptedAction = null;
        void RequestActionClose(string id)
        {
            if (requestedAction is not null || dialog is not { State: UiWindowState.Open }) return;
            requestedAction = id;
            try { dialog.RequestClose(); }
            finally
            {
                if (dialog.State == UiWindowState.Open) requestedAction = null;
            }
        }
        Button[] buttons = options.Actions.Select(action =>
        {
            var button = new Button(action.Label) { Tag = "button" };
            button.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(actionWidth));
            button.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(actionHeight));
            button.LocalStyle.Set(LayoutProperties.BoxSizing, LayoutBoxSizing.BorderBox);
            button.LocalStyle.Set(LayoutProperties.FlexShrink, 0);
            button.LocalStyle.Set(LayoutProperties.MarginLeft, 0);
            button.LocalStyle.Set(LayoutProperties.MarginRight, 0);
            button.LocalStyle.Set(LayoutProperties.MarginTop, 0);
            button.LocalStyle.Set(LayoutProperties.MarginBottom, 0);
            button.Click += (_, _) => RequestActionClose(action.Id);
            return button;
        }).ToArray();
        foreach (Button button in buttons) actionRow.Add(button);
        layout.Add(scroll);
        layout.Add(actionRow);
        root.Add(layout);
        root.SetOwnerInheritedThemeStyleSheets(Content.Root.ThemeStyleSheets);

        void DisposeDetachedRoot()
        {
            if (!_context.IsRetained && root.OwnerThreadId is null && !root.IsDisposed) root.Dispose();
        }

        UiWindow? child;
        try
        {
            child = TryOpenOwnerModalChild(UiContent.Automatic(root),
                new UiWindowOptions(options.Title, 400, Math.Max(initialHeight, minimumContentHeight), Owner: this, Frame: UiFrameMode.GubbDrawn)
                {
                    MinimumContentWidth = minimumContentWidth,
                    MinimumContentHeight = minimumContentHeight,
                    CaptionPolicy = UiFrameCaptionPolicy.CloseOnly
                },
                legacyEnterCloses ? OwnerModalTestingRole.MessageDialog : OwnerModalTestingRole.MessageBox,
                onRetired: (opened, retirement) =>
                {
                    if (retirement == OwnerModalChildRetirement.Normal && opened.State == UiWindowState.Closed &&
                        acceptedAction is { } action && onCompleted is { } callback)
                        callback(action);
                },
                onInitialised: opened =>
                {
                    dialog = opened;
                    opened.SetTestingMessageActions(buttons, options.Actions);
                    opened.Closed += (_, _) => DisposeDetachedRoot();
                    opened.Closing += (_, _) =>
                    {
                        acceptedAction = requestedAction ?? options.SafeActionId;
                        requestedAction = null;
                    };
                    if (legacyEnterCloses)
                        _ = opened.RegisterFunctionKey(13, UiKeyModifiers.None, opened.RequestClose);
                    else
                        _ = opened.RegisterFunctionKey(13, UiKeyModifiers.None, () =>
                        {
                            Control? focused = opened.Coordinator?.CaptureKeyboardFocus().Control;
                            int index = Array.FindIndex(buttons, button => ReferenceEquals(button, focused) &&
                                !button.IsDisposed && button.IsAttached && button.IsEnabled);
                            if (index >= 0) RequestActionClose(options.Actions[index].Id);
                        });

                    void UpdateViewport()
                    {
                        if (opened.Geometry is { } geometry)
                        {
                            int rows = MinimumActionRows(geometry.ContentBounds.Width);
                            double actionRowsHeight = ActionRowsHeight(rows);
                            actionRow.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(actionRowsHeight));
                            actionRow.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(actionRowsHeight));
                            scroll.ViewportHeight = Math.Max(minimumMessageHeight,
                                geometry.ContentBounds.Height - padding * 2 - gap - actionRowsHeight);
                        }
                    }
                    opened.GeometryChanged += (_, _) => UpdateViewport();
                    UpdateViewport();
                    int defaultIndex = 0;
                    while (options.Actions[defaultIndex].Id != options.DefaultActionId) defaultIndex++;
                    opened.ArmAuthoredAutofocus(buttons[defaultIndex], buttons[defaultIndex].AttachmentVersion);
                });
        }
        catch
        {
            DisposeDetachedRoot();
            throw;
        }

        if (child is null)
        {
            DisposeDetachedRoot();
            return _ownerModalReservation is not null ? UiPromptStartResult.Busy : UiPromptStartResult.Unavailable;
        }
        return UiPromptStartResult.Started;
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
