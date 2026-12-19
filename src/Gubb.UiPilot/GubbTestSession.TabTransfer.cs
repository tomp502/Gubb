using Gubb.UiPilot.Protocol;

namespace Gubb.UiPilot;

internal abstract partial class GubbTestSession
{
    protected async Task<TestingObservation> ObserveTabActionStateAsync(string id, ActionAttempt attempt,
        CancellationToken token)
    {
        TestingObservation observation = await ObserveAsync(new TestingRequest(id)
        {
            TabActionProtocol = TestingProtocol.TabViewActionProtocolName
        }, attempt, token, allowUnsupported: true, allowAmbiguous: true, recordText: false).ConfigureAwait(false);
        if (observation.TabActionProtocol != TestingProtocol.TabViewActionProtocolName || observation.TabAction is null)
            throw new NotSupportedException("The application host does not support linked TabView transfer observation.");
        if (observation.Status != "ok")
            throw new InvalidOperationException($"Linked TabView endpoint observation returned '{CleanNullable(observation.Status)}'. {CleanNullable(observation.Detail)}");
        return observation;
    }

    protected static void ValidateTransferPair(TestingObservation sourceObservation,
        TestingObservation destinationObservation, TestingTabActionTarget sourceTarget,
        TestingTabActionTarget destinationTarget, string expectedHost)
    {
        if (sourceObservation.TabAction is not { } source || destinationObservation.TabAction is not { } destination ||
            sourceObservation.Window is not { } sourceWindow || sourceWindow.Host != expectedHost ||
            destinationObservation.Window is not { } destinationWindow || destinationWindow.Host != expectedHost ||
            sourceWindow.Id != destinationWindow.Id || sourceWindow.Host != destinationWindow.Host ||
            source.DockLinkIdentity <= 0 || source.DockLinkIdentity != destination.DockLinkIdentity ||
            source.PeerOwnerIdentity != destination.OwnerIdentity || destination.PeerOwnerIdentity != source.OwnerIdentity ||
            source.PeerOwnerAttachment != destination.OwnerAttachment || destination.PeerOwnerAttachment != source.OwnerAttachment ||
            source.PeerStructureRevision != destination.StructureRevision || destination.PeerStructureRevision != source.StructureRevision ||
            !source.CanTransferPages ||
            !MatchesTransferPage(source, sourceTarget, requireTransferable: true) ||
            !MatchesTransferPage(destination, destinationTarget, requireTransferable: false))
            throw new InvalidOperationException("The exact TabView pages are not current endpoints of one live linked transfer pair.");
    }

    protected static bool MatchesTransferPage(TestingTabActionState state, TestingTabActionTarget target,
        bool requireTransferable)
    {
        if (state.OwnerIdentity != target.OwnerIdentity || state.OwnerAttachment != target.OwnerAttachment ||
            state.StructureRevision != target.StructureRevision || (uint)target.Index >= (uint)state.Pages.Count) return false;

        TestingTabActionPage page = state.Pages[target.Index];
        return page.PageIdentity == target.PageIdentity && page.PageAttachment == target.PageAttachment &&
            page.HeaderIdentity == target.ButtonIdentity && page.HeaderAttachment == target.ButtonAttachment &&
            (!requireTransferable || page.Transferable) && page.HeaderGeometry is { } geometry &&
            SameTransferGeometry(target.ExpectedGeometry, geometry) && geometry.HitX == target.X && geometry.HitY == target.Y;
    }

    private static bool SameTransferGeometry(TestingTabActionGeometry expected, TestingTabActionGeometry actual) =>
        expected.Left == actual.Left && expected.Top == actual.Top && expected.Width == actual.Width &&
        expected.Height == actual.Height && expected.ClipLeft == actual.ClipLeft &&
        expected.ClipTop == actual.ClipTop && expected.ClipWidth == actual.ClipWidth &&
        expected.ClipHeight == actual.ClipHeight && expected.HitX == actual.HitX &&
        expected.HitY == actual.HitY && expected.LayoutRevision == actual.LayoutRevision;
}
