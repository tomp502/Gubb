using System.Runtime.ExceptionServices;
using Gubb.Controls;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Hosting;

public sealed partial class UiWindow
{
    private PromptRequest? _prompt;
    private UiElement? _promptPendingCleanup;
    private long _promptIdentity;
    private readonly HashSet<MenuKeyInput> _promptReleaseDebt = [];
    private readonly HashSet<MenuPointerButtonKind> _promptPointerReleaseDebt = [];
    private readonly HashSet<MenuPointerButtonKind> _promptActionPointerReleaseDebt = [];
    private bool _promptCharacterDebt;

    private sealed class PromptRequest(UiPromptOptions options, Action<string> onCompleted,
        UiElement overlay, UiElement scroller, UiElement content, UiElement card, Button[] buttons,
        Control? priorFocus, long priorAttachment, double scrollerHeight, long identity, string? testingKind)
    {
        internal UiPromptOptions Options { get; } = options;
        internal Action<string> OnCompleted { get; set; } = onCompleted;
        internal UiElement Overlay { get; } = overlay;
        internal UiElement Scroller { get; } = scroller;
        internal UiElement Content { get; } = content;
        internal UiElement Card { get; } = card;
        internal double ScrollerHeight { get; set; } = scrollerHeight;
        internal Button[] Buttons { get; } = buttons;
        internal Control? PriorFocus { get; } = priorFocus;
        internal long PriorAttachment { get; } = priorAttachment;
        internal bool Retiring { get; set; }
        internal long Identity { get; } = identity;
        internal string? TestingKind { get; } = testingKind;
        internal static UiElement CreateOverlay(UiPromptOptions options, double viewportHeight,
            Action<string> complete, out UiElement scroller, out UiElement content, out UiElement card,
            out Button[] buttons)
        {
            var overlay = new UiElement { Tag = "div" };
            if (!options.BlockOwnerInput) overlay.ExcludeFromPointerSelfHit = true;
            overlay.LocalStyle.Set(LayoutProperties.Position, PositionMode.Absolute);
            overlay.LocalStyle.Set(LayoutProperties.Top, LayoutInset.Pixels(0));
            overlay.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(0));
            overlay.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
            overlay.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Percentage(100));
            overlay.LocalStyle.Set(LayoutProperties.ZIndex, 100000);
            overlay.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            scroller = new UiElement { Tag = "div" };
            if (!options.BlockOwnerInput) scroller.ExcludeFromPointerSelfHit = true;
            scroller.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            scroller.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(viewportHeight));
            scroller.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
            content = new UiElement { Tag = "div" };
            if (!options.BlockOwnerInput) content.ExcludeFromPointerSelfHit = true;
            content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            card = new UiElement { Tag = "div" };
            card.AddClass("gubb-surface");
            card.AddClass("gubb-prompt");
            card.InstallFrameworkStyleDefaults(
            [FrameworkStyleDefaults.PromptCardMaxWidth, FrameworkStyleDefaults.PromptCardPaddingLeft,
                FrameworkStyleDefaults.PromptCardPaddingRight, FrameworkStyleDefaults.PromptCardPaddingTop,
                FrameworkStyleDefaults.PromptCardPaddingBottom], discoverLayoutProperties: true);
            card.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            card.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
            card.LocalStyle.Set(LayoutProperties.BoxSizing, LayoutBoxSizing.BorderBox);
            var message = new Label { Tag = "label", Text = options.Message };
            message.AddClass("gubb-prompt-message");
            message.InstallFrameworkStyleDefaults([FrameworkStyleDefaults.PromptMessageFontSize], discoverLayoutProperties: false);
            message.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            var actionRow = new UiElement { Tag = "div" };
            actionRow.AddClass("gubb-prompt-actions");
            actionRow.InstallFrameworkStyleDefaults(
                [FrameworkStyleDefaults.PromptActionsGap, FrameworkStyleDefaults.PromptActionsJustifyContent],
                discoverLayoutProperties: true);
            actionRow.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
            actionRow.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
            actionRow.LocalStyle.Set(LayoutProperties.Wrap, FlexWrap.Wrap);
            buttons = options.Actions.Select(action =>
            {
                var button = new Button(action.Label) { Tag = "button" };
                button.OwnerClick += (_, _) => complete(action.Id);
                return button;
            }).ToArray();
            foreach (Button button in buttons) actionRow.AddChild(button);
            card.AddChild(message);
            card.AddChild(actionRow);
            content.AddChild(card);
            scroller.AddChild(content);
            overlay.AddChild(scroller);
            return overlay;
        }
        internal string SafeActionId => Options.SafeActionId;
        internal int SafeActionIndex
        {
            get
            {
                for (int index = 0; index < Options.Actions.Count; index++)
                    if (Options.Actions[index].Id == Options.SafeActionId) return index;
                return -1;
            }
        }
        internal string? ActionIdFor(Control? focus)
        {
            int index = Array.FindIndex(Buttons, button => ReferenceEquals(button, focus));
            return (uint)index < (uint)Options.Actions.Count ? Options.Actions[index].Id : null;
        }
        internal IEnumerable<Button> TabCandidates(Control? focus, bool backwards)
        {
            int index = Array.FindIndex(Buttons, button => ReferenceEquals(button, focus));
            int direction = backwards ? -1 : 1;
            for (int attempt = 0; attempt < Buttons.Length; attempt++)
            {
                index = (index + direction + Buttons.Length) % Buttons.Length;
                yield return Buttons[index];
            }
        }
        internal void UpdateViewport(double height)
        {
            if (!double.IsFinite(height) || height < 0 || ScrollerHeight == height) return;
            ScrollerHeight = height;
            Scroller.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height));
        }
    }

    /// <summary>Shows a prompt in this window and reports the selected action ID once its UI has retired.</summary>
    public UiPromptStartResult TryShowPrompt(UiPromptOptions options, Action<string> onCompleted)
        => TryShowPromptCore(options, onCompleted, testingKind: null);

    internal UiPromptStartResult TryShowFilePickerOverwritePrompt(UiPromptOptions options, Action<string> onCompleted)
        => TryShowPromptCore(options, onCompleted, testingKind: "file-picker-overwrite");

    private UiPromptStartResult TryShowPromptCore(UiPromptOptions options, Action<string> onCompleted, string? testingKind)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(onCompleted);
        Verify();
        CancelMiddleClickGesture();
        if (_prompt is not null) return UiPromptStartResult.Busy;
        if (_ownerModalReservation is not null || _filePickerRequest is not null || _nativeClosing is not null)
            return UiPromptStartResult.Busy;
        if (_state != UiWindowState.Open || _context.IsRetained || _geometry is null || _coordinator is null ||
            _renderSession is null || _content.Arrange is not null || _interactionsStopped)
            return UiPromptStartResult.Unavailable;

        using var operation = EnterOperation();
        ControlCoordinator coordinator = _coordinator;
        var prior = coordinator.CaptureKeyboardFocus();
        var overlay = PromptRequest.CreateOverlay(options, _geometry.Public.ContentBounds.Height,
            id => CompletePromptAction(id), out UiElement scroller, out UiElement content, out UiElement card,
            out Button[] buttons);
        long identity = unchecked(++_promptIdentity);
        var request = new PromptRequest(options, onCompleted, overlay, scroller, content, card, buttons,
            prior.Control, prior.AttachmentVersion, _geometry.Public.ContentBounds.Height, identity, testingKind);
        _prompt = request;
        try
        {
            if (options.BlockOwnerInput) coordinator.InvalidatePendingEditorClipboardRead();
            RetireToolTipForInput();
            if (!IsCurrentPrompt(request, identity, coordinator)) return UiPromptStartResult.Unavailable;
            if (options.BlockOwnerInput)
            {
                CancelMenuInput(restoreFocus: false);
                if (!IsCurrentPrompt(request, identity, coordinator)) return UiPromptStartResult.Unavailable;
                coordinator.CancelInput();
                if (!IsCurrentPrompt(request, identity, coordinator)) return UiPromptStartResult.Unavailable;
                _dragDrop.Cancel(DragCompletionReason.CompetingInput);
                if (!IsCurrentPrompt(request, identity, coordinator))
                {
                    RetirePrompt(request, identity, completedAction: null, restoreFocus: false);
                    return UiPromptStartResult.Unavailable;
                }
            }
            Content.Root.AddChild(overlay);
            if (!IsCurrentPrompt(request, identity, coordinator) || _geometry is null ||
                buttons.Any(button => button.IsDisposed || !button.IsAttached))
            {
                RetirePrompt(request, identity, completedAction: null, restoreFocus: false);
                return UiPromptStartResult.Unavailable;
            }
            if (options.BlockOwnerInput)
            {
                coordinator.SetKeyboardFocus(true);
                int safeIndex = request.SafeActionIndex;
                if (!coordinator.SetKeyboardTarget(buttons[safeIndex]))
                {
                    RetirePrompt(request, identity, completedAction: null, restoreFocus: false);
                    return UiPromptStartResult.Unavailable;
                }
                if (!IsCurrentPrompt(request, identity, coordinator)) return UiPromptStartResult.Unavailable;
            }
            _native?.Invalidate();
            return UiPromptStartResult.Started;
        }
        catch
        {
            if (ReferenceEquals(_prompt, request)) RetirePrompt(request, identity, completedAction: null, restoreFocus: false);
            throw;
        }
    }

    internal bool TryResolveFilePickerOverwriteAction(string exactLabel, string? expectedIdentity,
        out Button? button, out string? identity)
    {
        VerifyOwnerThread();
        button = null;
        identity = null;
        PromptRequest? prompt = _prompt;
        if (_state != UiWindowState.Open || prompt is null || prompt.Retiring ||
            prompt.TestingKind != "file-picker-overwrite" || prompt.Identity != _promptIdentity ||
            !prompt.Options.BlockOwnerInput || prompt.Options.Actions.Count != 2 || prompt.Options.SafeActionId != "cancel" ||
            !prompt.Options.Actions.Any(action => action.Id == "cancel" && action.Label == "Cancel") ||
            !prompt.Options.Actions.Any(action => action.Id == "replace" && action.Label == "Replace") ||
            Owner?._filePickerRequest is not { Started: true, IsTerminal: false, Options.Mode: UiFilePickerMode.SaveAs,
                Child: { } pickerChild, Browser: { } browser } request ||
            !ReferenceEquals(pickerChild, this) || !browser.IsCurrentFor(this) ||
            !ReferenceEquals(request.ChildNativeWindow, _native) || _coordinator is null)
            return false;

        int actionIndex = -1;
        for (int index = 0; index < prompt.Options.Actions.Count; index++)
        {
            UiPromptAction action = prompt.Options.Actions[index];
            if (action.Id != (exactLabel == "Replace" ? "replace" : "cancel") ||
                action.Label is not ("Cancel" or "Replace") ||
                !string.Equals(action.Label, exactLabel, StringComparison.Ordinal) ||
                !string.Equals(prompt.Buttons[index].Caption, action.Label, StringComparison.Ordinal)) continue;
            actionIndex = index;
            break;
        }
        if (actionIndex < 0 || !IsTestingDialogPartFullyVisible(this, prompt.Buttons[actionIndex])) return false;
        string currentIdentity = string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"{prompt.Identity:X}:{actionIndex:X}:{prompt.Buttons[actionIndex].AttachmentVersion:X}");
        if (expectedIdentity is not null && !string.Equals(expectedIdentity, currentIdentity, StringComparison.Ordinal)) return false;
        button = prompt.Buttons[actionIndex];
        identity = currentIdentity;
        return true;
    }

    internal TestingDialogPartLookup ResolveTestingPromptAction(string exactActionId, string exactLabel,
        string? expectedIdentity, bool freshObservation = false)
    {
        VerifyOwnerThread();
        PromptRequest? prompt = _prompt;
        if (prompt is null && freshObservation && expectedIdentity is null &&
            _state == UiWindowState.Open && !_context.IsRetained && _geometry is not null &&
            _coordinator is not null && _renderSession is not null && _content.Arrange is null &&
            !_interactionsStopped && _ownerModalReservation is null && _filePickerRequest is null &&
            _nativeClosing is null)
            return new("not-ready");
        if (_state != UiWindowState.Open || prompt is null || prompt.Retiring ||
            prompt.TestingKind is not null || !prompt.Options.BlockOwnerInput ||
            prompt.Identity != _promptIdentity || _coordinator is null || _geometry is null)
            return new("stale", Detail: "There is no current blocking in-client prompt.");

        int actionIndex = -1;
        int matches = 0;
        for (int index = 0; index < prompt.Options.Actions.Count; index++)
        {
            UiPromptAction action = prompt.Options.Actions[index];
            Button button = prompt.Buttons[index];
            if (!string.Equals(action.Id, exactActionId, StringComparison.Ordinal) ||
                !string.Equals(action.Label, exactLabel, StringComparison.Ordinal) ||
                !string.Equals(button.Caption, action.Label, StringComparison.Ordinal) ||
                !IsTestingDialogPartFullyVisible(this, button)) continue;
            actionIndex = index;
            matches++;
        }
        if (matches == 0) return new("missing", Detail: "No visible current prompt action has the exact label.");
        if (matches > 1) return new("ambiguous", Detail: "More than one visible current prompt action has the exact label.");

        UiPromptAction expectedAction = prompt.Options.Actions[actionIndex];
        Button actionButton = prompt.Buttons[actionIndex];
        string identity = $"prompt:{prompt.Identity:X}:{actionIndex:X}:{actionButton.AttachmentVersion:X}";
        TestingDialogPartLookup result = CompleteTestingDialogPart(
            _interactionGeometryRevision, identity, actionButton, expectedIdentity);
        return result with { ActionId = expectedAction.Id };
    }

    internal bool IsCurrentTestingPromptAction(Control? control, string? expectedIdentity)
    {
        if (control is not Button button || expectedIdentity is null || _prompt is not { } prompt ||
            prompt.TestingKind is not null || !prompt.Options.BlockOwnerInput || prompt.Retiring ||
            prompt.Identity != _promptIdentity) return false;
        int index = Array.IndexOf(prompt.Buttons, button);
        if (index < 0 || index >= prompt.Options.Actions.Count) return false;
        UiPromptAction action = prompt.Options.Actions[index];
        TestingDialogPartLookup current = ResolveTestingPromptAction(action.Id, action.Label, expectedIdentity);
        return current.Status == "ok" && ReferenceEquals(current.Control, button);
    }

    private bool IsCurrentPrompt(PromptRequest request, long identity, ControlCoordinator coordinator) =>
        _state == UiWindowState.Open && !_context.IsRetained && identity == _promptIdentity &&
        ReferenceEquals(_prompt, request) && ReferenceEquals(coordinator, _coordinator);

    private void CompletePromptAction(string id, MenuKeyInput? completionKey = null, bool characterFollows = false)
    {
        PromptRequest? request = _prompt;
        if (request is null) return;
        RetirePrompt(request, _promptIdentity, id, restoreFocus: true, completionKey, characterFollows);
    }

    private void RetirePrompt(PromptRequest request, long identity, string? completedAction, bool restoreFocus,
        MenuKeyInput? completionKey = null, bool characterFollows = false)
    {
        if (!ReferenceEquals(_prompt, request) || identity != _promptIdentity || request.Retiring) return;
        request.Retiring = true;
        Action<string>? continuation = completedAction is null ? null : request.OnCompleted;
        request.OnCompleted = null!;
        if (completionKey is MenuKeyInput key) _promptReleaseDebt.Add(key);
        if (completionKey == MenuKeyInput.Enter && characterFollows) _promptCharacterDebt = true;

        Exception? failure = null;
        bool IsReservedPrompt() => ReferenceEquals(_prompt, request) && identity == _promptIdentity;
        if (IsReservedPrompt() && _coordinator is { HasMouseInteraction: true } activeCoordinator)
            CapturePromptRetirementFailure(ref failure, () => activeCoordinator.CancelInput());

        ControlCoordinator? focusCoordinator = null;
        Control? focusBeforeDetach = null;
        bool focusWasInPrompt = false;
        if (_coordinator is { } activeFocusCoordinator && IsCurrentPrompt(request, identity, activeFocusCoordinator))
        {
            focusCoordinator = activeFocusCoordinator;
            CapturePromptRetirementFailure(ref failure, () =>
            {
                focusBeforeDetach = activeFocusCoordinator.CaptureKeyboardFocus().Control;
                focusWasInPrompt = request.Buttons.Any(button => ReferenceEquals(button, focusBeforeDetach));
            });
        }

        UiElement overlay = request.Overlay;
        CapturePromptRetirementFailure(ref failure, () =>
        {
            if (!ReferenceEquals(_promptPendingCleanup, overlay) && !overlay.IsDisposed &&
                ReferenceEquals(overlay.Parent, Content.Root))
                Content.Root.RemoveChild(overlay);
        });
        CapturePromptRetirementFailure(ref failure, () =>
        {
            if (!ReferenceEquals(_promptPendingCleanup, overlay) && !overlay.IsDisposed &&
                (overlay.Parent is null || ReferenceEquals(overlay.Parent, Content.Root)))
                overlay.Dispose();
        });

        if (restoreFocus && focusCoordinator is not null)
        {
            CapturePromptRetirementFailure(ref failure, () =>
            {
                if (!IsCurrentPrompt(request, identity, focusCoordinator) || _context.IsRetained ||
                    request.PriorFocus is not { IsDisposed: false } prior || prior.AttachmentVersion != request.PriorAttachment ||
                    !(request.Options.BlockOwnerInput || focusWasInPrompt) || !IsFocusRequestHostEligible(focusCoordinator))
                    return;
                if (IsCurrentPrompt(request, identity, focusCoordinator) && !_context.IsRetained &&
                    !prior.IsDisposed && prior.AttachmentVersion == request.PriorAttachment)
                    focusCoordinator.TryRestoreKeyboardFocus(prior, request.PriorAttachment);
            });
        }

        if (IsReservedPrompt()) _prompt = null;
        if (_state == UiWindowState.Open && !_context.IsRetained)
            CapturePromptRetirementFailure(ref failure, () => _native?.Invalidate());
        if (continuation is not null && _state == UiWindowState.Open && !_context.IsRetained)
            InvokePromptContinuation(continuation, completedAction!);
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static void CapturePromptRetirementFailure(ref Exception? failure, Action operation)
    {
        try { operation(); }
        catch (Exception error)
        {
            failure = failure is null || ReferenceEquals(failure, error)
                ? error
                : new AggregateException(failure, error);
        }
    }

    private void InvokePromptContinuation(Action<string> continuation, string actionId)
    {
        try { continuation(actionId); }
        catch (Exception error) { if (_native is not null) _native.CaptureCallbackError(error); else _context.CaptureFailure(error); }
    }

    internal bool RoutePromptKey(MenuKeyInput key, bool repeat, UiKeyModifiers modifiers, bool characterFollows = false)
    {
        if (_promptReleaseDebt.Contains(key)) return true;
        PromptRequest? request = _prompt;
        if (request is null || _state != UiWindowState.Open || _coordinator is not { } coordinator) return false;
        if (!request.Options.BlockOwnerInput)
        {
            Control? focus = coordinator.CaptureKeyboardFocus().Control;
            string? focusedAction = request.ActionIdFor(focus);
            if (focusedAction is null || repeat || modifiers != UiKeyModifiers.None) return false;
            if (key == MenuKeyInput.Enter) { CompletePromptAction(focusedAction, key, characterFollows); return true; }
            if (key == MenuKeyInput.Escape) { CompletePromptAction(request.SafeActionId, key, characterFollows); return true; }
            return false;
        }
        if (key is MenuKeyInput.Enter or MenuKeyInput.Escape) _promptReleaseDebt.Add(key);
        if (key == MenuKeyInput.Escape)
        {
            if (!repeat && modifiers == UiKeyModifiers.None) CompletePromptAction(request.SafeActionId, key, characterFollows);
            return true;
        }
        if (key == MenuKeyInput.Tab)
        {
            if (repeat || modifiers is not (UiKeyModifiers.None or UiKeyModifiers.Shift)) return true;
            Control? focus = coordinator.CaptureKeyboardFocus().Control;
            foreach (Button candidate in request.TabCandidates(focus, modifiers == UiKeyModifiers.Shift))
            {
                if (!IsCurrentPrompt(request, request.Identity, coordinator)) return true;
                if (coordinator.SetKeyboardTarget(candidate)) break;
                if (!IsCurrentPrompt(request, request.Identity, coordinator)) return true;
            }
            return true;
        }
        if (key == MenuKeyInput.Enter)
        {
            if (repeat || modifiers != UiKeyModifiers.None) return true;
            Control? focus = coordinator.CaptureKeyboardFocus().Control;
            string? focusedAction = request.ActionIdFor(focus);
            if (focusedAction is not null) CompletePromptAction(focusedAction, key, characterFollows);
            return true;
        }
        return true;
    }

    internal bool IsPromptInputBlocked => _prompt?.Options.BlockOwnerInput == true;

    private bool IsCurrentBlockingPromptAction(Button button) =>
        _state == UiWindowState.Open && !_context.IsRetained &&
        _prompt is { Options.BlockOwnerInput: true, Retiring: false } request &&
        request.Identity == _promptIdentity && request.Buttons.Any(candidate => ReferenceEquals(candidate, button));

    internal bool IsCurrentPromptMousePress(ControlCoordinator coordinator,
        ControlCoordinator.MenuInputState input)
    {
        PromptRequest? request = _prompt;
        if (request is null || request.Retiring || !IsCurrentPrompt(request, request.Identity, coordinator) ||
            !coordinator.IsMenuInputStateCurrent(input) ||
            input.InputOwnerValue != (int)ControlCoordinator.InputOwner.Mouse ||
            input.ActiveControl is not Button button || input.ActiveAttachment != button.AttachmentVersion ||
            button.IsDisposed || !button.IsAttached)
            return false;
        return request.Buttons.Any(candidate => ReferenceEquals(candidate, button));
    }

    internal bool RoutePromptPointerDown(double x, double y, bool primary, MenuPointerButtonKind button = MenuPointerButtonKind.Left)
    {
        _promptPointerReleaseDebt.Remove(button);
        _promptActionPointerReleaseDebt.Remove(button);
        PromptRequest? request = _prompt;
        if (request is null || !request.Options.BlockOwnerInput || _coordinator is not { } coordinator) return false;
        coordinator.InvalidateTextWordClickCandidate();
        if (!primary)
        {
            _promptPointerReleaseDebt.Add(button);
            return true;
        }
        bool isAction = coordinator.TryGetActualHitPlacement(x, y, out Control? hit, out _, out _, out _) &&
            request.Buttons.Any(candidate => ReferenceEquals(candidate, hit));
        if (isAction)
        {
            _promptActionPointerReleaseDebt.Add(button);
            return false;
        }
        _promptPointerReleaseDebt.Add(button);
        if (coordinator.HasMouseInteraction) coordinator.CancelInput();
        return true;
    }

    internal bool RoutePromptPointerMove(double x, double y)
    {
        PromptRequest? request = _prompt;
        return request is not null && request.Options.BlockOwnerInput && _coordinator is { } coordinator &&
            SuppressPromptBackgroundPointer(request, coordinator, x, y);
    }

    internal bool RoutePromptPointerLeave()
    {
        PromptRequest? request = _prompt;
        if (request is null || !request.Options.BlockOwnerInput) return false;
        ControlCoordinator? coordinator = _coordinator;
        if (coordinator?.HasMouseInteraction == true) coordinator.CancelInput();
        // Consume the original leave even if cancellation retired this prompt.
        return true;
    }

    internal bool RoutePromptPointerUp(double x, double y, MenuPointerButtonKind button = MenuPointerButtonKind.Left)
    {
        if (_promptPointerReleaseDebt.Remove(button)) return true;
        bool actionPress = _promptActionPointerReleaseDebt.Remove(button);
        PromptRequest? request = _prompt;
        if (request is null || !request.Options.BlockOwnerInput || _coordinator is not { } coordinator) return actionPress;
        return SuppressPromptBackgroundPointer(request, coordinator, x, y);
    }

    internal bool ConsumePromptPointerRelease(MenuPointerButtonKind button) =>
        _promptPointerReleaseDebt.Remove(button) || IsPromptInputBlocked;

    internal bool RoutePromptWheel(double x, double y, double horizontal, double vertical, bool shift = false,
        bool distance = false)
    {
        PromptRequest? request = _prompt;
        if (request is null) return false;
        double dx = distance ? horizontal : -horizontal * ScrollBar.WheelStep;
        double dy = distance ? vertical : -vertical * ScrollBar.WheelStep;
        if (shift && dx == 0) { dx = dy; dy = 0; }
        if (!request.Options.BlockOwnerInput)
        {
            if (!Content.Root.TryGetLayoutBounds(request.Card, out LayoutBox cardBox) ||
                !Content.Root.TryGetLayoutBounds(request.Scroller, out LayoutBox scrollerBox) ||
                !Content.Root.TryGetLayoutBounds(request.Content, out LayoutBox contentBox) ||
                !cardBox.BorderBox.Contains(x, y) || !scrollerBox.ContentBox.Contains(x, y) ||
                contentBox.BorderBox.Height <= scrollerBox.ContentBox.Height || (dx == 0 && dy == 0)) return false;
        }
        request.Scroller.ScrollBy(dx, dy);
        _native?.Invalidate();
        return true;
    }

    internal void ClearPromptKeyReleaseDebtOnKeyboardFocusLoss()
    {
        _promptReleaseDebt.Remove(MenuKeyInput.Enter);
        _promptReleaseDebt.Remove(MenuKeyInput.Escape);
    }

    private bool SuppressPromptBackgroundPointer(PromptRequest request, ControlCoordinator coordinator, double x, double y)
    {
        bool isAction = coordinator.TryGetActualHitPlacement(x, y, out Control? hit, out _, out _, out _) &&
            request.Buttons.Any(button => ReferenceEquals(button, hit));
        if (isAction) return false;
        if (coordinator.HasMouseInteraction) coordinator.CancelInput();
        return true;
    }

    internal bool ConsumePromptKeyRelease(MenuKeyInput key)
    {
        bool debt = _promptReleaseDebt.Remove(key);
        return IsPromptInputBlocked || debt;
    }
    internal bool ConsumePromptCharacter(char value)
    {
        if (_promptCharacterDebt && value == '\r')
        {
            _promptCharacterDebt = false;
            return true;
        }
        return IsPromptInputBlocked;
    }

    internal void PromptOwnerRetiring()
    {
        PromptRequest? request = _prompt;
        if (request is null) return;
        request.OnCompleted = null!;
        _prompt = null;
        _promptPendingCleanup = request.Overlay;
        unchecked { _promptIdentity++; }
        _promptReleaseDebt.Clear();
        _promptPointerReleaseDebt.Clear();
        _promptActionPointerReleaseDebt.Clear();
        _promptCharacterDebt = false;
    }

    internal void DisposePromptContent()
    {
        UiElement? overlay = _promptPendingCleanup;
        _promptPendingCleanup = null;
        if (overlay is null) return;
        if (ReferenceEquals(overlay.Parent, Content.Root)) Content.Root.RemoveChild(overlay);
        if (!overlay.IsDisposed) overlay.Dispose();
    }

    private bool PromptFocusAdmission(Control target) => _prompt is not { Options.BlockOwnerInput: true, Retiring: false } request ||
        request.Buttons.Any(button => ReferenceEquals(button, target));
}
