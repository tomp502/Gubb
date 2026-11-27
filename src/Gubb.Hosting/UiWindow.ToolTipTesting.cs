using Gubb.Controls;
using Gubb.Layout;
using Gubb.Testing.Protocol;
using Gubb.Ui;

namespace Gubb.Hosting;

public sealed partial class UiWindow
{
    private Control? _toolTipTestingTarget;
    private TestingToolTipAppearance? _toolTipTestingAppearance;

    internal void EnableToolTipTesting(Control target)
    {
        ArgumentNullException.ThrowIfNull(target);
        VerifyOwnerThread();
        if (_testingHost is null || _state != UiWindowState.Open || _context.IsRetained ||
            target.IsDisposed || !BelongsToContent(target) ||
            !_toolTipRegistrations.ContainsKey(target))
            throw new InvalidOperationException("Tool-tip testing requires one registered target in an open, testing-connected window.");
        if (_toolTipTestingTarget is not null && !ReferenceEquals(_toolTipTestingTarget, target))
            throw new InvalidOperationException("Only one tool-tip target can be enabled for testing in a window.");
        _toolTipTestingTarget = target;
        _toolTipTestingAppearance = null;
        _toolTipTestingDiagnostic = null;
    }

    private TestingObservation ObserveToolTipForTesting(string windowId, TestingRequest request, CancellationToken token,
        Control? resolvedDialogControl, string? resolvedDialogPartIdentity, bool? resolvedDialogPartSelected)
    {
        const string protocol = TestingProtocol.ToolTipProtocolName;
        TestingRequest ordinary = request with { ToolTipProtocol = null, ToolTipTarget = null };
        if (ordinary != new TestingRequest(request.Id, request.X, request.Y) ||
            resolvedDialogControl is not null || resolvedDialogPartIdentity is not null || resolvedDialogPartSelected is not null ||
            request.Id is null or "" || request.X.HasValue != request.Y.HasValue ||
            request.X is double x && (!double.IsFinite(x) || !double.IsFinite(request.Y!.Value)) ||
            request.ToolTipTarget is not null && !request.X.HasValue)
            return new TestingObservation("invalid", Detail: "Tool-tip observation requires one ordinary ID, optional paired hit coordinates for discovery, and no dialog or other request fields.")
                { ToolTipProtocol = protocol };
        if (request.ToolTipProtocol != protocol)
            return new TestingObservation("unsupported", Detail: "The requested tool-tip protocol is unsupported.")
                { ToolTipProtocol = protocol };

        TestingToolTipTarget? pin = request.ToolTipTarget;
        if (pin is { } malformed && (malformed.ElementIdentity <= 0 || malformed.Attachment <= 0 || malformed.GeometryRevision <= 0))
            return new TestingObservation("invalid", Detail: "The tool-tip continuation identity is malformed.")
                { ToolTipProtocol = protocol };
        if (_state != UiWindowState.Open || _context.IsRetained)
            return new TestingObservation("closed") { ToolTipProtocol = protocol };
        if (_toolTipTestingTarget is not { } optedTarget || _testingHost is null)
            return new TestingObservation("unsupported", Detail: "This window has no opted-in tool-tip target.")
                { ToolTipProtocol = protocol };
        TestingObservation baseline = ObserveForTesting(windowId, ordinary, token);
        if (baseline.Status != "ok" || baseline.Element is null)
        {
            if (pin is not null && baseline.Status == "missing")
                return new TestingObservation("stale", Detail: "The pinned tool-tip target is no longer attached.")
                    { ToolTipProtocol = protocol };
            return baseline with { ToolTipProtocol = protocol };
        }
        if (!string.Equals(optedTarget.Id, request.Id, StringComparison.Ordinal) || optedTarget.AttachmentVersion <= 0 ||
            !optedTarget.IsAttached || optedTarget.IsDisposed || !BelongsToContent(optedTarget) ||
            !_toolTipRegistrations.TryGetValue(optedTarget, out ToolTipRegistration? optedRegistration) ||
            !ReferenceEquals(optedRegistration.Target, optedTarget))
            return new TestingObservation(pin is null ? "denied" : "stale", baseline.Window, baseline.Element,
                Detail: "Only the currently attached, explicitly registered tool-tip fixture target can be observed.")
                { ToolTipProtocol = protocol };

        Control control = optedTarget;
        long identity = TestingIdentity(control);
        long attachment = control.AttachmentVersion;
        long geometryRevision = _interactionGeometryRevision;
        if (pin is { } expected && (expected.ElementIdentity != identity || expected.Attachment != attachment ||
            expected.GeometryRevision != geometryRevision))
            return new TestingObservation("stale", Detail: "The tool-tip target attachment or committed geometry changed.")
                { ToolTipProtocol = protocol };

        bool hit = baseline.Element.HitX is double hitX && baseline.Element.HitY is double hitY &&
            (request.X is null || hitX == request.X && hitY == request.Y);
        UiNativeInputFacts facts = _native?.ReadInputFacts() ?? default;
        bool inputBlocked = _coordinator is not { } coordinator || IsTestingInputBlocked(coordinator, facts);
        bool eligible = hit && baseline.Element.Enabled && baseline.Element.Visible &&
            baseline.Window is { InputBlocked: false } && _native is { } native && native.IsTestingSurfaceVisible &&
            facts.HostAlive && facts.Active && facts.KeyboardFocused && !inputBlocked;
        TestingToolTipAppearance? appearance = eligible ? ReadToolTipObservationForTesting(control) : null;
        var state = new TestingToolTipState(identity, attachment, geometryRevision, eligible, appearance,
            ReferenceEquals(_toolTipTestingTarget, control) ? _toolTipTestingDiagnostic : null);
        return baseline with { Status = eligible ? "ok" : "blocked",
            Detail = eligible ? null : "The exact target hit or window input state is not currently admissible.",
            ToolTipProtocol = protocol, ToolTip = state };
    }

    private bool IsCurrentTestingToolTipOverlay(ToolTipOverlaySession overlay) =>
        _state == UiWindowState.Open && !_context.IsRetained && _native?.IsTestingSurfaceVisible == true &&
        _geometry is not null && overlay.GeometryRevision == _interactionGeometryRevision &&
        IsToolTipEnvironmentEligible(overlay.MainCoordinator) &&
        _toolTipRegistrations.TryGetValue(overlay.Target, out ToolTipRegistration? registration) &&
        ReferenceEquals(registration, overlay.Registration) && !overlay.Target.IsDisposed && overlay.Target.IsEnabled &&
        overlay.Target.AttachmentVersion == overlay.AttachmentVersion && BelongsToContent(overlay.Target) &&
        ReferenceEquals(_toolTipOverlay, overlay) && _toolTipGeneration == overlay.Generation &&
        overlay.MainCoordinator.IsCurrentActualHit(overlay.Target, _toolTipPointerX, _toolTipPointerY, overlay.ContentRevision);
}
