using System.IO.Pipes;
using System.Text.Json;
using Gubb.UiPilot.Protocol;

namespace Gubb.Hosting;

/// <summary>Connects an opted-in window to a local test runner for read-only observation.</summary>
public static class GubbTestHost
{
    /// <summary>Connects the given open window when the test runner supplied a pipe, session and secret.</summary>
    /// <returns>A disposable connection, or null when the test environment is absent.</returns>
    public static IDisposable? ConnectIfRequested(UiWindow window)
    {
        string? pipeName = Environment.GetEnvironmentVariable(TestingProtocol.PipeEnvironment);
        if (string.IsNullOrWhiteSpace(pipeName)) return null;
        string? session = Environment.GetEnvironmentVariable(TestingProtocol.SessionEnvironment);
        string? secret = Environment.GetEnvironmentVariable(TestingProtocol.SecretEnvironment);
        if (string.IsNullOrWhiteSpace(session) || string.IsNullOrWhiteSpace(secret)) return null;

        ArgumentNullException.ThrowIfNull(window);
        return window.ConnectTestingHost(pipeName, new TestingHello(TestingProtocol.Version, session, secret));
    }

    internal sealed class Connection(UiWindow window, UiPostHandle posts) : IDisposable
    {
        private const int MaximumRetiredDialogBindings = 16;
        internal sealed record DialogBinding(string Token, string WindowId, string Role, string Title,
            long OwnerRevision, long Handle);

        private readonly string _windowId = Guid.NewGuid().ToString("N");
        private readonly object _gate = new();
        private readonly CancellationTokenSource _lifetime = new();
        private Task? _cancellation;
        private DialogBinding? _dialogBinding;
        private readonly Dictionary<string, DialogBinding> _retiredDialogBindings = new(StringComparer.Ordinal);
        private readonly Queue<string> _retiredDialogOrder = new();

        internal void Start(string pipeName, TestingHello hello, IUiTestingWaylandWindow? native, string? marker)
        {
            CancellationToken token = _lifetime.Token;
            try
            {
                if (marker is not null) native!.StartTestingObservation(marker, token);
                _ = Task.Run(() => RunAsync(pipeName, hello, token));
            }
            catch
            {
                _lifetime.Cancel();
                _lifetime.Dispose();
                throw;
            }
        }

        public void Dispose() => _ = StopAsync();

        private Task StopAsync()
        {
            lock (_gate) return _cancellation ??= _lifetime.CancelAsync();
        }

        internal static TestingObservation? RejectControlStateDialogMix(TestingRequest request)
        {
            bool hasDialogMetadata = request.DialogToken is not null || request.DialogProtocol is not null ||
                request.DialogRole is not null || request.DialogTitle is not null || request.DialogPart is not null ||
                request.DialogLabel is not null || request.DialogPartIdentity is not null;
            return (request.ControlStateProtocol is not null || request.SliderActionTarget is not null) && hasDialogMetadata
                ? new TestingObservation("invalid",
                    Detail: "Control-state observation supports ordinary window controls, not scoped dialog controls.")
                {
                    ControlStateProtocol = request.ControlStateProtocol == TestingProtocol.ControlStateProtocolName ||
                        request.SliderActionTarget is not null
                        ? TestingProtocol.ControlStateProtocolName : null
                }
                : null;
        }

        private async Task RunAsync(string pipeName, TestingHello hello, CancellationToken token)
        {
            try
            {
                using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.ConnectAsync(5000, token).ConfigureAwait(false);
                await TestingProtocol.WriteAsync(pipe, hello, token).ConfigureAwait(false);

                while (!token.IsCancellationRequested)
                {
                    TestingRequest request = await TestingProtocol.ReadAsync<TestingRequest>(pipe, token).ConfigureAwait(false);
                    TestingObservation observation = await ObserveAsync(request, token).ConfigureAwait(false);
                    if (request.ControlStateProtocol == TestingProtocol.ControlStateProtocolName)
                        observation = observation with { ControlStateProtocol = TestingProtocol.ControlStateProtocolName };
                    if (request.TextStateProtocol == TestingProtocol.TextStateProtocolName)
                        observation = observation with { TextStateProtocol = TestingProtocol.TextStateProtocolName };
                    if (request.TextEditorScrollProtocol is TestingProtocol.TextEditorScrollProtocolName or TestingProtocol.TextEditorScrollDriverProtocolName)
                        observation = observation with { TextEditorScrollProtocol = request.TextEditorScrollProtocol };
                    if (request.TabStateProtocol == TestingProtocol.TabStateProtocolName)
                        observation = observation with { TabStateProtocol = TestingProtocol.TabStateProtocolName };
                    if (request.TabActionProtocol == TestingProtocol.TabViewActionProtocolName)
                        observation = observation with { TabActionProtocol = TestingProtocol.TabViewActionProtocolName };
                    if (request.DataGridProtocol == TestingProtocol.DataGridProtocolName)
                        observation = observation with { DataGridProtocol = TestingProtocol.DataGridProtocolName };
                    if (request.Win32HeaderPointerRouteTraceProtocol == TestingProtocol.Win32HeaderPointerRouteTraceProtocolName)
                        observation = observation with { Win32HeaderPointerRouteTraceProtocol = TestingProtocol.Win32HeaderPointerRouteTraceProtocolName };
                    if (request.ComboBoxPopupProtocol == TestingProtocol.ComboBoxPopupV1)
                        observation = observation with { ComboBoxPopupProtocol = TestingProtocol.ComboBoxPopupV1 };
                    if (request.ComboBoxDisclosureProtocol == TestingProtocol.ComboBoxPopupV1)
                        observation = observation with { ComboBoxDisclosureProtocol = TestingProtocol.ComboBoxPopupV1 };
                    try
                    {
                        await TestingProtocol.WriteAsync(pipe, observation, token).ConfigureAwait(false);
                    }
                    catch (InvalidDataException)
                    {
                        await TestingProtocol.WriteAsync(pipe, new TestingObservation("error",
                            Detail: "The observation exceeds the test protocol limit.")
                            {
                                MenuProtocol = request.MenuProtocol is TestingProtocol.MenuV1 or TestingProtocol.MenuV2
                                    ? request.MenuProtocol : null,
                                TextStateProtocol = request.TextStateProtocol == TestingProtocol.TextStateProtocolName
                                    ? TestingProtocol.TextStateProtocolName : null,
                                TextEditorScrollProtocol = request.TextEditorScrollProtocol is TestingProtocol.TextEditorScrollProtocolName or TestingProtocol.TextEditorScrollDriverProtocolName
                                    ? request.TextEditorScrollProtocol : null,
                                TabStateProtocol = request.TabStateProtocol == TestingProtocol.TabStateProtocolName
                                    ? TestingProtocol.TabStateProtocolName : null,
                                TabActionProtocol = request.TabActionProtocol == TestingProtocol.TabViewActionProtocolName
                                    ? TestingProtocol.TabViewActionProtocolName : null,
                                DataGridProtocol = request.DataGridProtocol == TestingProtocol.DataGridProtocolName
                                    ? TestingProtocol.DataGridProtocolName : null,
                                Win32HeaderPointerRouteTraceProtocol = request.Win32HeaderPointerRouteTraceProtocol == TestingProtocol.Win32HeaderPointerRouteTraceProtocolName
                                    ? TestingProtocol.Win32HeaderPointerRouteTraceProtocolName : null,
                                Win32CaptionButtonProtocol = request.Win32CaptionButtonProtocol == TestingProtocol.Win32CaptionButtonProtocolName
                                    ? TestingProtocol.Win32CaptionButtonProtocolName : null,
                                ControlStateProtocol = request.ControlStateProtocol == TestingProtocol.ControlStateProtocolName
                                    ? TestingProtocol.ControlStateProtocolName : null,
                                ComboBoxPopupProtocol = request.ComboBoxPopupProtocol == TestingProtocol.ComboBoxPopupV1
                                    ? TestingProtocol.ComboBoxPopupV1 : null,
                                ComboBoxDisclosureProtocol = request.ComboBoxDisclosureProtocol == TestingProtocol.ComboBoxPopupV1
                                    ? TestingProtocol.ComboBoxPopupV1 : null,
                                DialogProtocol = request.DialogProtocol == "gubb-dialog-v1" || request.DialogToken is not null
                                    ? "gubb-dialog-v1" : null,
                                DialogToken = observation.DialogToken,
                                DialogRole = observation.DialogRole
                            }, token).ConfigureAwait(false);
                    }
                }
            }
            catch (Exception error) when (error is OperationCanceledException or IOException or TimeoutException or
                UnauthorizedAccessException or ArgumentException or JsonException or NotSupportedException)
            {
                // A test connection failure is isolated from the application.
            }
            finally
            {
                try { await StopAsync().ConfigureAwait(false); }
                finally { _lifetime.Dispose(); }
            }
        }

        private async Task<TestingObservation> ObserveAsync(TestingRequest request, CancellationToken token)
        {
            var reply = new TaskCompletionSource<TestingObservation>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!posts.TryPost(() =>
            {
                if (token.IsCancellationRequested) return;
                try
                {
                    if (request.ToolTipProtocol is not null || request.ToolTipTarget is not null)
                    {
                        reply.SetResult(window.ObserveForTesting(_windowId, request, token));
                        return;
                    }
                    bool hasDialogPartFields = request.DialogPart is not null || request.DialogLabel is not null ||
                        request.DialogPartIdentity is not null || request.DialogActionId is not null;
                    bool hasCaptionHitFields = request.Win32CaptionButtonProtocol is not null ||
                        request.Win32CaptionButton.HasValue;
                    bool ownedMessageBoxCaption = request.DialogToken is not null && hasCaptionHitFields;
                    if (hasCaptionHitFields && !ownedMessageBoxCaption && (request.DialogToken is not null || request.DialogProtocol is not null ||
                        request.DialogRole is not null || request.DialogTitle is not null || hasDialogPartFields))
                    {
                        reply.SetResult(new TestingObservation("invalid",
                            Detail: "Win32 caption hit checks are scoped to the ordinary main window, not owned or generated dialog windows.")
                        { Win32CaptionButtonProtocol = TestingProtocol.Win32CaptionButtonProtocolName });
                        return;
                    }
                    if (RejectControlStateDialogMix(request) is { } controlStateError)
                    {
                        reply.SetResult(controlStateError);
                        return;
                    }
                    if ((request.TreeViewActionProtocol is not null || request.TreeViewActionTarget is not null) &&
                        (request.DialogToken is not null || request.DialogProtocol is not null || hasDialogPartFields))
                    {
                        reply.SetResult(new TestingObservation("invalid",
                            Detail: "TreeView row input is available on the ordinary window only.")
                        {
                            TreeViewActionProtocol = request.TreeViewActionProtocol == TestingProtocol.TreeViewActionProtocolName
                                ? TestingProtocol.TreeViewActionProtocolName : null
                        });
                        return;
                    }
                    if (request.TextEditorHighlightingProtocol is not null &&
                        (request.DialogToken is not null || request.DialogProtocol is not null || hasDialogPartFields))
                    {
                        reply.SetResult(new TestingObservation("invalid",
                            Detail: "TextEditor highlighting observation supports ordinary runtime-ID controls, not scoped dialog controls.")
                        { TextEditorHighlightingProtocol = TestingProtocol.TextEditorHighlightingProtocolName });
                        return;
                    }
                    if (request.DialogRetirementProtocol is not null)
                    {
                        reply.SetResult(ObserveDialogRetirement(request));
                        return;
                    }
                    if (request.DialogToken is null && request.DialogPart == "PromptAction")
                    {
                        reply.SetResult(ObserveInClientPromptAction(request, token));
                        return;
                    }
                    if ((request.DialogToken is not null && (request.DialogProtocol is not null ||
                            request.DialogRole is not null || request.DialogTitle is not null)) ||
                        (request.DialogProtocol is null && (request.DialogRole is not null || request.DialogTitle is not null)) ||
                        (request.DialogProtocol is not null && hasDialogPartFields) ||
                        (request.DialogToken is null && hasDialogPartFields))
                    {
                        reply.SetResult(DialogReply("invalid", "Dialog selector and generated-part fields cannot be combined or used outside their scoped protocol."));
                        return;
                    }
                    reply.SetResult(request.DialogProtocol is not null
                        ? ObserveDialog(request, token)
                        : request.DialogToken is not null
                            ? ObserveScopedDialog(request, token)
                            : window.ObserveForTesting(_windowId, request, token));
                }
                catch (Exception error)
                {
                    reply.SetResult(new TestingObservation("error",
                        Detail: $"The window could not be observed ({error.GetType().Name}).")
                    {
                        ToolTipProtocol = request.ToolTipProtocol is not null || request.ToolTipTarget is not null
                            ? TestingProtocol.ToolTipProtocolName : null,
                        ControlStateProtocol = request.ControlStateProtocol == TestingProtocol.ControlStateProtocolName
                            ? TestingProtocol.ControlStateProtocolName : null,
                        DialogProtocol = request.DialogProtocol == "gubb-dialog-v1" || request.DialogToken is not null
                            ? "gubb-dialog-v1" : null
                    });
                }
            }))
                return request.DialogProtocol is not null || request.DialogToken is not null
                    ? DialogReply("stale", "The owner observation route has retired.")
                    : new TestingObservation("closed")
                    {
                        ToolTipProtocol = request.ToolTipProtocol is not null || request.ToolTipTarget is not null
                            ? TestingProtocol.ToolTipProtocolName : null,
                        ControlStateProtocol = request.ControlStateProtocol == TestingProtocol.ControlStateProtocolName
                            ? TestingProtocol.ControlStateProtocolName : null,
                        CalendarDateProtocol = request.CalendarDateProtocol == TestingProtocol.CalendarDateProtocolName
                            ? TestingProtocol.CalendarDateProtocolName : null
                    };

            return await reply.Task.WaitAsync(TimeSpan.FromSeconds(3), token).ConfigureAwait(false);
        }

        private TestingObservation ObserveInClientPromptAction(TestingRequest request, CancellationToken token)
        {
            if (window.TestingNativeTarget?.Kind != UiNativeTargetKind.Win32)
                return new TestingObservation("unsupported", Detail: "In-client prompt action input currently requires the Win32 host.");
            if (request.Id != "gubb-dialog-prompt-action" || request.DialogLabel is not { Length: > 0 and <= 512 } label ||
                label.IndexOf('\0') >= 0 || request.DialogActionId is not { Length: > 0 and <= 512 } actionId ||
                actionId.IndexOf('\0') >= 0 || request.DialogPartIdentity is { Length: 0 or > 256 } ||
                request.X.HasValue != request.Y.HasValue || request.X is double x &&
                    (!double.IsFinite(x) || !double.IsFinite(request.Y!.Value)))
                return new TestingObservation("invalid", Detail: "The in-client prompt action request is invalid.");
            TestingRequest remaining = request with
            {
                X = null,
                Y = null,
                DialogPart = null,
                DialogLabel = null,
                DialogPartIdentity = null,
                DialogActionId = null
            };
            if (remaining != new TestingRequest("gubb-dialog-prompt-action"))
                return new TestingObservation("invalid", Detail: "The in-client prompt action request includes unsupported fields.");

            bool freshObservation = request.DialogPartIdentity is null && request.X is null && request.Y is null;
            TestingDialogPartLookup lookup = window.ResolveTestingPromptAction(actionId, label,
                request.DialogPartIdentity, freshObservation);
            if (lookup.Status != "ok" || lookup.Control is null || lookup.Identity is null || lookup.ActionId is null)
                return new TestingObservation(lookup.Status, Detail: lookup.Detail);
            TestingObservation observation = window.ObserveForTesting(_windowId,
                request with { DialogPart = null, DialogLabel = null, DialogPartIdentity = null, DialogActionId = null }, token,
                lookup.Control, lookup.Identity, resolvedPromptActionId: lookup.ActionId, allowTestingPromptAction: true);
            return observation;
        }

        private TestingObservation ObserveDialog(TestingRequest request, CancellationToken token)
        {
            if (request.DialogProtocol != "gubb-dialog-v1" || request.DialogRole is null ||
                request.DialogTitle is null || request.DialogTitle.Length is 0 or > 512 ||
                request.DialogTitle.IndexOf('\0') >= 0 || request.DialogToken is not null || request.Id is not null ||
                request.X.HasValue || request.Y.HasValue || request.MenuProtocol is not null ||
                request.MenuActionTarget is not null || request.TextStateProtocol is not null ||
                request.TextEditorScrollProtocol is not null ||
                request.TabStateProtocol is not null || request.AfterInputSequence.HasValue ||
                request.DialogPart is not null || request.DialogLabel is not null || request.DialogPartIdentity is not null)
                return DialogReply("invalid", "A dialog wait requires the supported protocol, role and exact title.");
            if (!Enum.TryParse(request.DialogRole, ignoreCase: false, out OwnerModalTestingRole expectedRole) ||
                !Enum.IsDefined(expectedRole))
                return DialogReply("invalid", "The dialog role is unsupported.");
            if (!window.TryGetOwnerModalTestingChild(out UiWindow child, out OwnerModalTestingRole role, out long revision))
                return DialogReply("not-ready");
            if (!string.Equals(child.TestingWindowTitle, request.DialogTitle, StringComparison.Ordinal))
                return DialogReply("wrong-target", "The active owner-modal child has a different exact title.");
            if (role != expectedRole)
                return DialogReply("wrong-target", "The active owner-modal child has a different dialog role.");
            string childWindowId = _dialogBinding is { } prior && prior.OwnerRevision == revision &&
                prior.Role == role.ToString() && prior.Title == request.DialogTitle ? prior.WindowId : Guid.NewGuid().ToString("N");
            TestingObservation observation = child.ObserveForTesting(childWindowId, new TestingRequest(), token);
            if (observation.Status == "closed") return DialogReply("not-ready");
            if (observation.Status != "ok")
                return observation with { DialogProtocol = "gubb-dialog-v1" };
            if (observation.Window is not { Host: "Win32", Handle: not 0 } childWindow)
                return DialogReply("unsupported", "Scoped owned-dialog input is currently available only for Win32 child windows.");

            DialogBinding? existing = _dialogBinding;
            bool sameBinding = existing is not null && existing.OwnerRevision == revision &&
                existing.Role == role.ToString() && existing.Title == request.DialogTitle &&
                existing.Handle == childWindow.Handle && existing.WindowId == childWindowId;
            DialogBinding binding = sameBinding ? existing! : new DialogBinding(Guid.NewGuid().ToString("N"),
                childWindowId, role.ToString(), request.DialogTitle, revision, childWindow.Handle);
            _dialogBinding = binding;
            return observation with { DialogToken = binding.Token, DialogRole = role.ToString(), DialogProtocol = "gubb-dialog-v1" };
        }

        internal void RecordDialogRetirement(UiWindow child, OwnerModalTestingRole role, long revision, nint handle)
        {
            if (window.State != UiWindowState.Open || !ReferenceEquals(child.Owner, window) || handle == 0 ||
                !window.TryGetOwnerModalTestingChild(out UiWindow reservedChild, out OwnerModalTestingRole currentRole,
                    out long currentRevision) || !ReferenceEquals(reservedChild, child) || currentRole != role ||
                currentRevision != revision || _dialogBinding is not { } binding || binding.OwnerRevision != revision ||
                binding.Role != role.ToString() || binding.Title != child.TestingWindowTitle || binding.Handle != handle)
                return;

            if (!_retiredDialogBindings.ContainsKey(binding.Token))
                _retiredDialogOrder.Enqueue(binding.Token);
            _retiredDialogBindings[binding.Token] = binding;
            while (_retiredDialogOrder.Count > MaximumRetiredDialogBindings)
                _retiredDialogBindings.Remove(_retiredDialogOrder.Dequeue());
        }

        private TestingObservation ObserveDialogRetirement(TestingRequest request)
        {
            DialogBinding? current = null;
            if (_dialogBinding is { } binding && window.TryGetOwnerModalTestingChild(out UiWindow child,
                    out OwnerModalTestingRole role, out long revision) && revision == binding.OwnerRevision &&
                role.ToString() == binding.Role && child.TestingWindowTitle == binding.Title &&
                child.TestingNativeTarget is { Kind: UiNativeTargetKind.Win32, Window: not 0 } target &&
                target.Window == binding.Handle)
            {
                current = binding;
            }
            return DialogRetirementReply(request, _retiredDialogBindings, current);
        }

        internal static TestingObservation DialogRetirementReply(TestingRequest request,
            IReadOnlyDictionary<string, DialogBinding> retiredBindings, DialogBinding? currentBinding)
        {
            if (request.DialogRetirementProtocol != TestingProtocol.DialogRetirementProtocolName ||
                request.DialogToken is not { Length: 32 } tokenId || tokenId.Any(character =>
                    character is not (>= '0' and <= '9' or >= 'a' and <= 'f')) ||
                (request with { DialogToken = null, DialogRetirementProtocol = null }) != new TestingRequest())
                return DialogReply("invalid", "Dialog retirement requires only the private protocol marker and an exact token.");

            if (retiredBindings.TryGetValue(tokenId, out DialogBinding? retired))
                return ScopedReply(retired, "retired");
            if (currentBinding is { } current && current.Token == tokenId)
                return ScopedReply(current, "not-ready");

            return DialogReply("stale", "No verified retirement exists for this exact dialog token.");
        }

        internal static bool IsExactOwnedMessageBoxCloseCaptionRequest(TestingRequest request,
            DialogBinding binding) => binding.Role == "MessageBox" && request == new TestingRequest
            {
                DialogToken = binding.Token,
                Win32CaptionButtonProtocol = TestingProtocol.Win32CaptionButtonProtocolName,
                Win32CaptionButton = 3
            };

        internal static bool IsVerifiedWin32Retirement(UiNativeTarget before, UiNativeTarget after,
            bool cleanupSucceeded, bool exactStartedOwnerReservation) => cleanupSucceeded &&
            exactStartedOwnerReservation && before.Kind == UiNativeTargetKind.Win32 &&
            before.Window != 0 && after.Kind == UiNativeTargetKind.Win32 && after.Window == 0;

        private TestingObservation ObserveScopedDialog(TestingRequest request, CancellationToken token)
        {
            if (request.DialogToken is not { Length: 32 } tokenId || tokenId.Any(character =>
                    character is not (>= '0' and <= '9' or >= 'a' and <= 'f')) ||
                request.DialogProtocol is not null || request.DialogRole is not null || request.DialogTitle is not null ||
                request.MenuProtocol is not null || request.MenuActionTarget is not null)
                return DialogReply("invalid", "A scoped dialog request requires only a valid token.");
            bool hasDialogPartFields = request.DialogPart is not null || request.DialogLabel is not null ||
                request.DialogPartIdentity is not null;
            if (request.DialogPart is null && hasDialogPartFields)
                return DialogReply("invalid", "Generated dialog labels and identities require a dialog part.");
            DialogBinding? binding = _dialogBinding;
            if (binding is null || !string.Equals(tokenId, binding.Token, StringComparison.Ordinal))
                return DialogReply("stale", "The scoped dialog token is stale or belongs to another child.");

            if (!window.TryGetOwnerModalTestingChild(out UiWindow child, out OwnerModalTestingRole role, out long revision))
            {
                if (window.HasOwnerModalTestingReservation) return ScopedReply(binding, "not-ready");
                return DialogReply("stale", "The scoped child was replaced or its owner is no longer available.");
            }
            if (revision != binding.OwnerRevision || role.ToString() != binding.Role || child.TestingWindowTitle != binding.Title)
            {
                return DialogReply("stale", "The scoped child was replaced or changed identity.");
            }

            bool hasCaptionFields = request.Win32CaptionButtonProtocol is not null || request.Win32CaptionButton.HasValue;
            if (hasCaptionFields)
            {
                if (!IsExactOwnedMessageBoxCloseCaptionRequest(request, binding))
                    return ScopedCaptionReply(binding, "invalid", "Owned message-box caption observation accepts only its exact Close button request.");
                if (binding.Role != "MessageBox" || child.CreationOptions.CaptionPolicy != UiFrameCaptionPolicy.CloseOnly ||
                    child.CreationOptions.Frame != UiFrameMode.GubbDrawn ||
                    child.TestingNativeTarget is not { Kind: UiNativeTargetKind.Win32 })
                    return ScopedCaptionReply(binding, "unsupported", "Exact caption Close is available only on an owned MessageBox with the effective Win32 Gubb-drawn CloseOnly frame.");

                TestingObservation caption = child.ObserveForTesting(binding.WindowId, request with { DialogToken = null }, token);
                if (caption.Status == "closed") return ScopedCaptionReply(binding, "not-ready");
                if (caption.Status == "ok" && (caption.Window is not { Host: "Win32", Frame: "Gubb-drawn" } observed ||
                    observed.Handle != binding.Handle || caption.Win32CaptionButton is not { Button: 3, ExpectedHitCode: 20 }))
                    return ScopedCaptionReply(binding, "stale", "The owned MessageBox no longer has its bound Gubb-drawn Close caption.");
                return caption with { DialogToken = binding.Token, DialogRole = binding.Role, DialogProtocol = "gubb-dialog-v1" };
            }

            TestingDialogPartLookup? partLookup = null;
            if (request.DialogPart is not null)
            {
                string? expectedId = request.DialogPart switch
                {
                    "FileName" => "gubb-dialog-file-name",
                    "FilePickerLocation" => "gubb-dialog-file-picker-location",
                    "FileRow" => "gubb-dialog-file-row",
                    "PickerOverwriteAction" => "gubb-dialog-picker-overwrite-action",
                    "ButtonLabel" => "gubb-dialog-button-label",
                    _ => null
                };
                bool labelRequired = request.DialogPart is "FileRow" or "PickerOverwriteAction" or "ButtonLabel";
                if (expectedId is null || request.Id != expectedId ||
                    labelRequired != (request.DialogLabel is not null) ||
                    request.DialogLabel is { Length: 0 or > 512 } || request.DialogLabel?.IndexOf('\0') >= 0 ||
                    request.DialogPartIdentity is { Length: 0 or > 256 } ||
                    request.TextStateProtocol is not null && request.TextStateProtocol != TestingProtocol.TextStateProtocolName ||
                    request.TextEditorScrollProtocol is not null ||
                    request.TabStateProtocol is not null || request.AfterInputSequence.HasValue)
                    return ScopedReply(binding, "invalid", "The generated dialog-part request envelope is invalid.");
                if (request.X.HasValue != request.Y.HasValue ||
                    request.X is double x && (!double.IsFinite(x) || !double.IsFinite(request.Y!.Value)))
                    return ScopedReply(binding, "invalid", "An exact dialog-part hit requires two finite coordinates.");

                partLookup = window.ResolveTestingDialogPart(child, binding.OwnerRevision,
                    request.DialogPart, request.DialogLabel, request.DialogPartIdentity);
                if (partLookup.Status != "ok")
                    return ScopedReply(binding, partLookup.Status, partLookup.Detail);
                if (partLookup.Control is null || partLookup.Identity is not { Length: > 0 and <= 256 })
                    return ScopedReply(binding, "error", "The generated dialog part did not resolve to a complete control identity.");
            }

            TestingObservation observation = child.ObserveForTesting(binding.WindowId, request with
            {
                DialogToken = null,
                DialogProtocol = null,
                DialogRole = null,
                DialogTitle = null,
                DialogPart = null,
                DialogLabel = null,
                DialogPartIdentity = null
            }, token, partLookup?.Control, partLookup?.Identity, partLookup?.Selected,
                allowPickerOverwritePromptAction: request.DialogPart == "PickerOverwriteAction");
            if (observation.Status == "closed") return ScopedReply(binding, "not-ready");
            if (observation.Status == "ok" && observation.Window is { } current &&
                current.Handle != binding.Handle)
            {
                return DialogReply("stale", "The scoped child native window handle changed.");
            }
            return observation with
            {
                DialogToken = binding.Token,
                DialogRole = binding.Role,
                DialogProtocol = "gubb-dialog-v1"
            };
        }

        private static TestingObservation DialogReply(string status, string? detail = null) =>
            new(status, Detail: detail) { DialogProtocol = "gubb-dialog-v1" };

        private static TestingObservation ScopedReply(DialogBinding binding, string status, string? detail = null) =>
            new(status, Detail: detail)
            {
                DialogToken = binding.Token,
                DialogRole = binding.Role,
                DialogProtocol = "gubb-dialog-v1"
            };

        private static TestingObservation ScopedCaptionReply(DialogBinding binding, string status, string? detail = null) =>
            ScopedReply(binding, status, detail) with
            {
                Win32CaptionButtonProtocol = TestingProtocol.Win32CaptionButtonProtocolName
            };
    }
}
