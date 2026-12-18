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

    internal sealed class PromptRequest(UiWindow owner, UiPromptOptions options, Action<string> onCompleted,
        Control? priorFocus, long priorAttachment, double scrollerHeight, long identity, string? testingKind)
    {
        private readonly UiWindow _owner = owner;
        internal UiPromptOptions Options { get; } = options;
        internal Action<string> OnCompleted { get; set; } = onCompleted;
        internal UiElement Overlay { get; private set; } = null!;
        internal UiElement Scroller { get; private set; } = null!;
        internal UiElement Content { get; private set; } = null!;
        internal UiElement Card { get; private set; } = null!;
        internal double ScrollerHeight { get; set; } = scrollerHeight;
        internal Button[] Buttons { get; private set; } = [];
        internal Control? PriorFocus { get; } = priorFocus;
        internal long PriorAttachment { get; } = priorAttachment;
        internal bool Retiring { get; set; }
        internal long Identity { get; } = identity;
        internal string? TestingKind { get; } = testingKind;
        internal void CreateOverlay(double viewportHeight)
        {
            var overlay = new UiElement { Tag = "div" };
            if (!Options.BlockOwnerInput) overlay.ExcludeFromPointerSelfHit = true;
            overlay.LocalStyle.Set(LayoutProperties.Position, PositionMode.Absolute);
            overlay.LocalStyle.Set(LayoutProperties.Top, LayoutInset.Pixels(0));
            overlay.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(0));
            overlay.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
            overlay.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Percentage(100));
            overlay.LocalStyle.Set(LayoutProperties.ZIndex, 100000);
            overlay.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            Scroller = new UiElement { Tag = "div" };
            if (!Options.BlockOwnerInput) Scroller.ExcludeFromPointerSelfHit = true;
            Scroller.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            Scroller.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(viewportHeight));
            Scroller.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
            Content = new UiElement { Tag = "div" };
            if (!Options.BlockOwnerInput) Content.ExcludeFromPointerSelfHit = true;
            Content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            Card = new UiElement { Tag = "div" };
            Card.AddClass("gubb-surface");
            Card.AddClass("gubb-prompt");
            Card.InstallFrameworkStyleDefaults(
            [FrameworkStyleDefaults.PromptCardMaxWidth, FrameworkStyleDefaults.PromptCardPaddingLeft,
                FrameworkStyleDefaults.PromptCardPaddingRight, FrameworkStyleDefaults.PromptCardPaddingTop,
                FrameworkStyleDefaults.PromptCardPaddingBottom], discoverLayoutProperties: true);
            Card.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            Card.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
            Card.LocalStyle.Set(LayoutProperties.BoxSizing, LayoutBoxSizing.BorderBox);
            var message = new Label { Tag = "label", Text = Options.Message };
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
            Buttons = Options.Actions.Select(action =>
            {
                var button = new Button(action.Label) { Tag = "button" };
                button.OwnerClick += (_, _) => CompleteAction(action.Id);
                return button;
            }).ToArray();
            foreach (Button button in Buttons) actionRow.AddChild(button);
            Card.AddChild(message);
            Card.AddChild(actionRow);
            Content.AddChild(Card);
            Scroller.AddChild(Content);
            overlay.AddChild(Scroller);
            Overlay = overlay;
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

        internal void CompleteAction(string id, MenuKeyInput? completionKey = null, bool characterFollows = false) =>
            Retire(id, restoreFocus: true, completionKey, characterFollows);

        internal bool IsCurrent(ControlCoordinator coordinator) =>
            !Retiring && IsActive(coordinator);

        private bool IsActive(ControlCoordinator coordinator) =>
            _owner._state == UiWindowState.Open && !_owner._context.IsRetained &&
            ReferenceEquals(_owner._prompt, this) && ReferenceEquals(coordinator, _owner._coordinator);

        internal void Retire(string? completedAction, bool restoreFocus,
            MenuKeyInput? completionKey = null, bool characterFollows = false)
        {
            UiWindow owner = _owner;
            if (!ReferenceEquals(owner._prompt, this) || Retiring) return;
            Retiring = true;
            Action<string>? continuation = completedAction is null ? null : OnCompleted;
            OnCompleted = null!;
            if (completionKey is MenuKeyInput key) owner._promptReleaseDebt.Add(key);
            if (completionKey == MenuKeyInput.Enter && characterFollows) owner._promptCharacterDebt = true;

            Exception? failure = null;
            bool IsReservedPrompt() => ReferenceEquals(owner._prompt, this);
            if (IsReservedPrompt() && owner._coordinator is { HasMouseInteraction: true } activeCoordinator)
                CapturePromptRetirementFailure(ref failure, () => activeCoordinator.CancelInput());

            ControlCoordinator? focusCoordinator = null;
            Control? focusBeforeDetach = null;
            bool focusWasInPrompt = false;
            if (owner._coordinator is { } activeFocusCoordinator && IsActive(activeFocusCoordinator))
            {
                focusCoordinator = activeFocusCoordinator;
                CapturePromptRetirementFailure(ref failure, () =>
                {
                    focusBeforeDetach = activeFocusCoordinator.CaptureKeyboardFocus().Control;
                    focusWasInPrompt = Buttons.Any(button => ReferenceEquals(button, focusBeforeDetach));
                });
            }

            UiElement overlay = Overlay;
            CapturePromptRetirementFailure(ref failure, () =>
            {
                if (!ReferenceEquals(owner._promptPendingCleanup, overlay) && !overlay.IsDisposed &&
                    ReferenceEquals(overlay.Parent, owner.Content.Root))
                    owner.Content.Root.RemoveChild(overlay);
            });
            CapturePromptRetirementFailure(ref failure, () =>
            {
                if (!ReferenceEquals(owner._promptPendingCleanup, overlay) && !overlay.IsDisposed &&
                    (overlay.Parent is null || ReferenceEquals(overlay.Parent, owner.Content.Root)))
                    overlay.Dispose();
            });

            if (IsReservedPrompt()) owner._prompt = null;

            if (restoreFocus && focusCoordinator is not null)
            {
                CapturePromptRetirementFailure(ref failure, () =>
                {
                    if (owner._prompt is not null || owner._state != UiWindowState.Open || owner._context.IsRetained ||
                        PriorFocus is not { IsDisposed: false } prior || prior.AttachmentVersion != PriorAttachment ||
                        !(Options.BlockOwnerInput || focusWasInPrompt) || !owner.IsFocusRequestHostEligible(focusCoordinator))
                        return;
                    if (owner._prompt is null && ReferenceEquals(owner._coordinator, focusCoordinator) &&
                        owner._state == UiWindowState.Open && !_owner._context.IsRetained &&
                        !prior.IsDisposed && prior.AttachmentVersion == PriorAttachment)
                        focusCoordinator.TryRestoreKeyboardFocus(prior, PriorAttachment);
                });
            }

            if (owner._state == UiWindowState.Open && !owner._context.IsRetained)
                CapturePromptRetirementFailure(ref failure, () => owner._native?.Invalidate());
            if (continuation is not null && owner._state == UiWindowState.Open && !owner._context.IsRetained)
                owner.InvokePromptContinuation(continuation, completedAction!);
            if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
        }

        private void CapturePromptRetirementFailure(ref Exception? failure, Action operation)
        {
            try { operation(); }
            catch (Exception error)
            {
                failure = failure is null || ReferenceEquals(failure, error)
                    ? error : new AggregateException(failure, error);
            }
        }

        internal bool HandleKey(MenuKeyInput key, bool repeat, UiKeyModifiers modifiers, bool characterFollows)
        {
            UiWindow owner = _owner;
            if (owner._coordinator is not { } coordinator) return false;
            if (!Options.BlockOwnerInput)
            {
                Control? focus = coordinator.CaptureKeyboardFocus().Control;
                string? focusedAction = ActionIdFor(focus);
                if (focusedAction is null || repeat || modifiers != UiKeyModifiers.None) return false;
                if (key == MenuKeyInput.Enter) { CompleteAction(focusedAction, key, characterFollows); return true; }
                if (key == MenuKeyInput.Escape) { CompleteAction(SafeActionId, key, characterFollows); return true; }
                return false;
            }
            if (key is MenuKeyInput.Enter or MenuKeyInput.Escape) owner._promptReleaseDebt.Add(key);
            if (key == MenuKeyInput.Escape)
            {
                if (!repeat && modifiers == UiKeyModifiers.None) CompleteAction(SafeActionId, key, characterFollows);
                return true;
            }
            if (key == MenuKeyInput.Tab)
            {
                if (repeat || modifiers is not (UiKeyModifiers.None or UiKeyModifiers.Shift)) return true;
                Control? focus = coordinator.CaptureKeyboardFocus().Control;
                foreach (Button candidate in TabCandidates(focus, modifiers == UiKeyModifiers.Shift))
                {
                    if (!IsCurrent(coordinator)) return true;
                    if (coordinator.SetKeyboardTarget(candidate)) break;
                    if (!IsCurrent(coordinator)) return true;
                }
                return true;
            }
            if (key == MenuKeyInput.Enter)
            {
                if (repeat || modifiers != UiKeyModifiers.None) return true;
                Control? focus = coordinator.CaptureKeyboardFocus().Control;
                string? focusedAction = ActionIdFor(focus);
                if (focusedAction is not null) CompleteAction(focusedAction, key, characterFollows);
                return true;
            }
            return true;
        }

        internal bool TryGetActionButton(string exactActionId, out Button? button)
        {
            for (int index = 0; index < Options.Actions.Count; index++)
                if (Options.Actions[index].Id == exactActionId)
                {
                    button = Buttons[index];
                    return true;
                }
            button = null;
            return false;
        }

        internal bool SuppressBackgroundPointer(ControlCoordinator coordinator, double x, double y)
        {
            bool isAction = coordinator.TryGetActualHitPlacement(x, y, out Control? hit, out _, out _, out _) &&
                Buttons.Any(button => ReferenceEquals(button, hit));
            if (isAction) return false;
            if (coordinator.HasMouseInteraction) coordinator.CancelInput();
            return true;
        }

        internal bool RouteWheel(double x, double y, double horizontal, double vertical, bool shift, bool distance)
        {
            UiWindow owner = _owner;
            double dx = distance ? horizontal : -horizontal * ScrollBar.WheelStep;
            double dy = distance ? vertical : -vertical * ScrollBar.WheelStep;
            if (shift && dx == 0) { dx = dy; dy = 0; }
            if (!Options.BlockOwnerInput)
            {
                if (!owner.Content.Root.TryGetLayoutBounds(Card, out LayoutBox cardBox) ||
                    !owner.Content.Root.TryGetLayoutBounds(Scroller, out LayoutBox scrollerBox) ||
                    !owner.Content.Root.TryGetLayoutBounds(Content, out LayoutBox contentBox) ||
                    !cardBox.BorderBox.Contains(x, y) || !scrollerBox.ContentBox.Contains(x, y) ||
                    contentBox.BorderBox.Height <= scrollerBox.ContentBox.Height || (dx == 0 && dy == 0)) return false;
            }
            Scroller.ScrollBy(dx, dy);
            owner._native?.Invalidate();
            return true;
        }
    }

    internal PromptRequest? CurrentPromptForTesting => _prompt;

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
        long identity = unchecked(++_promptIdentity);
        var request = new PromptRequest(this, options, onCompleted,
            prior.Control, prior.AttachmentVersion, _geometry.Public.ContentBounds.Height, identity, testingKind);
        request.CreateOverlay(_geometry.Public.ContentBounds.Height);
        Button[] buttons = request.Buttons;
        UiElement overlay = request.Overlay;
        _prompt = request;
        try
        {
            if (options.BlockOwnerInput) coordinator.InvalidatePendingEditorClipboardRead();
            RetireToolTipForInput();
            if (!request.IsCurrent(coordinator)) return UiPromptStartResult.Unavailable;
            if (options.BlockOwnerInput)
            {
                CancelMenuInput(restoreFocus: false);
                if (!request.IsCurrent(coordinator)) return UiPromptStartResult.Unavailable;
                coordinator.CancelInput();
                if (!request.IsCurrent(coordinator)) return UiPromptStartResult.Unavailable;
                _dragDrop.Cancel(DragCompletionReason.CompetingInput);
                if (!request.IsCurrent(coordinator))
                {
                    request.Retire(completedAction: null, restoreFocus: false);
                    return UiPromptStartResult.Unavailable;
                }
            }
            Content.Root.AddChild(overlay);
            if (!request.IsCurrent(coordinator) || _geometry is null ||
                buttons.Any(button => button.IsDisposed || !button.IsAttached))
            {
                request.Retire(completedAction: null, restoreFocus: false);
                return UiPromptStartResult.Unavailable;
            }
            if (options.BlockOwnerInput)
            {
                coordinator.SetKeyboardFocus(true);
                int safeIndex = request.SafeActionIndex;
                if (!coordinator.SetKeyboardTarget(buttons[safeIndex]))
                {
                    request.Retire(completedAction: null, restoreFocus: false);
                    return UiPromptStartResult.Unavailable;
                }
                if (!request.IsCurrent(coordinator)) return UiPromptStartResult.Unavailable;
            }
            _native?.Invalidate();
            return UiPromptStartResult.Started;
        }
        catch
        {
            if (ReferenceEquals(_prompt, request)) request.Retire(completedAction: null, restoreFocus: false);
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
            prompt.TestingKind != "file-picker-overwrite" ||
            !prompt.Options.BlockOwnerInput || prompt.Options.Actions.Count != 2 || prompt.Options.SafeActionId != "cancel" ||
            !prompt.Options.Actions.Any(action => action.Id == "cancel" && action.Label == "Cancel") ||
            !prompt.Options.Actions.Any(action => action.Id == "replace" && action.Label == "Replace") ||
            Owner?._filePickerRequest is not { Started: true, IsTerminal: false, Options.Mode: UiFilePickerMode.SaveAs,
                Child: { } pickerChild, Browser: { } browser } request ||
            !ReferenceEquals(pickerChild, this) || !browser.IsCurrentFor(this) || _coordinator is null)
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
            _coordinator is null || _geometry is null)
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
            prompt.TestingKind is not null || !prompt.Options.BlockOwnerInput || prompt.Retiring) return false;
        int index = Array.IndexOf(prompt.Buttons, button);
        if (index < 0 || index >= prompt.Options.Actions.Count) return false;
        UiPromptAction action = prompt.Options.Actions[index];
        TestingDialogPartLookup current = ResolveTestingPromptAction(action.Id, action.Label, expectedIdentity);
        return current.Status == "ok" && ReferenceEquals(current.Control, button);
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
        return request is not null && _state == UiWindowState.Open && request.HandleKey(key, repeat, modifiers, characterFollows);
    }

    internal bool IsPromptInputBlocked => _prompt?.Options.BlockOwnerInput == true;

    private bool IsCurrentBlockingPromptAction(Button button) =>
        _state == UiWindowState.Open && !_context.IsRetained &&
        _prompt is { Options.BlockOwnerInput: true, Retiring: false } request &&
        request.Buttons.Any(candidate => ReferenceEquals(candidate, button));

    internal bool IsCurrentPromptMousePress(ControlCoordinator coordinator,
        ControlCoordinator.MenuInputState input)
    {
        PromptRequest? request = _prompt;
        if (request is null || request.Retiring || !request.IsCurrent(coordinator) ||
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
            request.SuppressBackgroundPointer(coordinator, x, y);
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
        return request.SuppressBackgroundPointer(coordinator, x, y);
    }

    internal bool ConsumePromptPointerRelease(MenuPointerButtonKind button) =>
        _promptPointerReleaseDebt.Remove(button) || IsPromptInputBlocked;

    internal bool RoutePromptWheel(double x, double y, double horizontal, double vertical, bool shift = false,
        bool distance = false)
    {
        PromptRequest? request = _prompt;
        return request is not null && request.RouteWheel(x, y, horizontal, vertical, shift, distance);
    }

    internal void ClearPromptKeyReleaseDebtOnKeyboardFocusLoss()
    {
        _promptReleaseDebt.Remove(MenuKeyInput.Enter);
        _promptReleaseDebt.Remove(MenuKeyInput.Escape);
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
