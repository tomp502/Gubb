using Gubb.Controls;
using Gubb.Layout;
using Gubb.UiPilot.Protocol;
using Gubb.Ui;
using System.Text.Json;

namespace Gubb.Hosting;

public sealed partial class UiWindow
{
    private const int MaximumDataGridSnapshotTextLength = 7_000;

    private TestingObservation ObserveTestingDataGrid(TestingWindow window, TestingElement element, DataGrid grid,
        TestingRequest request, ControlCoordinator coordinator, LogicalBounds viewport, bool inputBlocked,
        TestingWaylandObservation? wayland)
    {
        if (grid.TestingColumnCount > TestingProtocol.MaximumDataGridColumns)
            return new TestingObservation("overflow", window, element,
                Detail: $"The DataGrid has more than {TestingProtocol.MaximumDataGridColumns} columns.")
                { DataGridProtocol = TestingProtocol.DataGridProtocolName, Wayland = wayland };
        IReadOnlyList<string> headers = grid.TestingHeaders;

        int totalTextLength = 0;
        foreach (string header in headers)
        {
            if (!AddDataGridTextLength(header.Length, ref totalTextLength))
                return DataGridOverflow(window, element, wayland);
        }
        if (request.DataGridLookup is { } lookupRequest &&
            (!AddDataGridTextLength(lookupRequest.KeyHeader.Length, ref totalTextLength) ||
             !AddDataGridTextLength(lookupRequest.ExactValue.Length, ref totalTextLength) ||
             !AddDataGridTextLength(lookupRequest.DestinationHeader.Length, ref totalTextLength)))
            return DataGridOverflow(window, element, wayland);

        TestingDataGridLookupResult? lookup = null;
        List<TestingDataGridCellRequest> requestedCells = request.DataGridCells?.ToList() ?? [];
        if (request.DataGridLookup is { } find)
        {
            bool found = grid.TryFindUniqueTestingCell(find.KeyHeader, find.ExactValue, find.DestinationHeader,
                out string status, out int lookupRow, out long lookupRowIdentity, out int lookupColumn);
            if (status == "overflow") return new TestingObservation("overflow", window, element,
                Detail: $"The DataGrid exceeds the {DataGrid.MaximumTestingRows}-row exact lookup bound.")
                { DataGridProtocol = TestingProtocol.DataGridProtocolName, Wayland = wayland };
            lookup = found
                ? new TestingDataGridLookupResult("ok", lookupRow, lookupRowIdentity, lookupColumn, headers[lookupColumn])
                : new TestingDataGridLookupResult(status);
            if (found) requestedCells.Add(new TestingDataGridCellRequest(lookupRow, lookupColumn));
        }

        TestingDataGridActionAdmission? action = null;
        if (request.DataGridActionTarget is { } target)
        {
            if (!MatchesDataGridActionIdentity(grid, target) ||
                !grid.TryGetTestingCellByIdentity(target.RowIdentity, target.Column, out int row, out Control? editor) ||
                !string.Equals(headers[target.Column], target.Header, StringComparison.Ordinal))
            {
                return new TestingObservation("stale", window, element,
                    Detail: "The DataGrid, row, or column identity no longer resolves; no native input is admitted.")
                    { DataGridProtocol = TestingProtocol.DataGridProtocolName, Wayland = wayland };
            }
            requestedCells.Add(new TestingDataGridCellRequest(row, target.Column));
        }

        List<TestingDataGridCell> cells = [];
        var uniqueCells = new HashSet<(int Row, int Column)>();
        foreach (TestingDataGridCellRequest cellRequest in requestedCells)
        {
            if (cellRequest is null || cellRequest.Row < 0 || cellRequest.Column < 0 ||
                cellRequest.Row >= grid.RowCount || cellRequest.Column >= headers.Count)
                return new TestingObservation("invalid", window, element, Detail: "A requested DataGrid cell is outside its row or column range.")
                    { DataGridProtocol = TestingProtocol.DataGridProtocolName, Wayland = wayland };
            if (!uniqueCells.Add((cellRequest.Row, cellRequest.Column))) continue;
            if (!grid.TryGetTestingCell(cellRequest.Row, cellRequest.Column, out Control? editor, out long rowIdentity))
                return new TestingObservation("not-ready", window, element, Detail: "A requested DataGrid cell is not attached to the committed grid tree.")
                    { DataGridProtocol = TestingProtocol.DataGridProtocolName, Wayland = wayland };
            string committedText = grid.GetCellText(cellRequest.Row, cellRequest.Column);
            if (committedText.Length > TestingProtocol.MaximumDataGridTextLength ||
                !AddDataGridTextLength(committedText.Length, ref totalTextLength)) return DataGridOverflow(window, element, wayland);
            _ = grid.TryGetTestingRowElement(cellRequest.Row, out UiElement? rowElement, out _);
            bool rowEnabled = IsTestingDataGridEnabled(grid) && (rowElement is null || rowElement is { IsDisposed: false, IsEnabled: true });
            bool columnEnabled = grid.TryGetTestingHeader(cellRequest.Column, out Label? header) &&
                header is { IsDisposed: false, IsEnabled: true };
            bool visible = editor is not null && rowElement is not null && IsVisibleForTesting(rowElement) && IsVisibleForTesting(editor);
            bool enabled = rowEnabled && columnEnabled && editor?.IsEnabled == true;
            TestingDataGridGeometry? cellGeometry = editor is null ? null : DataGridGeometry(coordinator, editor, viewport, request,
                inputBlocked, _interactionGeometryRevision, grid);
            visible &= cellGeometry is not null;
            cells.Add(new TestingDataGridCell(cellRequest.Row, cellRequest.Column, rowIdentity, headers[cellRequest.Column],
                committedText, grid.IsTestingCellReadOnly(cellRequest.Row, cellRequest.Column), rowEnabled,
                columnEnabled, enabled, visible, editor?.IsFocused == true, cellGeometry));
        }

        if (request.DataGridActionTarget is { } actionTarget && action is null)
        {
            TestingDataGridCell? cell = cells.FirstOrDefault(candidate => candidate.RowIdentity == actionTarget.RowIdentity &&
                candidate.Column == actionTarget.Column);
            if (cell is null) return new TestingObservation("stale", window, element,
                Detail: "The DataGrid action cell was not present in its bounded snapshot.")
                { DataGridProtocol = TestingProtocol.DataGridProtocolName, Wayland = wayland };
            bool hasHit = cell.Geometry?.HitX is not null && cell.Geometry.HitY is not null;
            bool exactMiss = request.X.HasValue && !inputBlocked && !hasHit;
            bool admitted = !inputBlocked && cell.Enabled && cell.Visible && hasHit;
            action = new TestingDataGridActionAdmission(exactMiss ? "stale" : admitted ? "ok" : "not-ready", admitted,
                grid.TestingIdentity, grid.TestingGridAttachment, grid.TestingRowGeneration,
                cell.RowIdentity, cell.Row, cell.Column, cell.Header,
                cell.Geometry?.ContentRevision ?? coordinator.ContentRevision,
                cell.Geometry?.LayoutRevision ?? _interactionGeometryRevision,
                cell.Geometry?.ElementAttachment ?? 0, cell.Geometry,
                admitted ? null : exactMiss ? "The requested point no longer hits the resolved DataGrid cell." :
                    "The exact DataGrid cell has no current, enabled clipped hit point.");
        }

        if (grid.TestingDraftText is { } draftText && !AddDataGridTextLength(draftText.Length, ref totalTextLength))
            return DataGridOverflow(window, element, wayland);
        var gridState = CreateDataGridState(grid, headers, cells, lookup, action, coordinator, viewport);
        if (JsonSerializer.SerializeToUtf8Bytes(gridState).Length > TestingProtocol.MaximumDataGridPayload)
            return DataGridOverflow(window, element, wayland);
        TestingElement returnedElement = action is { Admitted: true, Geometry: { HitX: double hitX, HitY: double hitY } hitGeometry }
            ? element with { HitX = hitX, HitY = hitY, Left = hitGeometry.Left, Top = hitGeometry.Top,
                Width = hitGeometry.Width, Height = hitGeometry.Height }
            : element;
        return new TestingObservation(action?.Status == "stale" ? "stale" : "ok", window, returnedElement,
            action?.Status == "stale" ? action.Detail : null)
        {
            DataGrid = gridState,
            DataGridProtocol = TestingProtocol.DataGridProtocolName,
            Wayland = wayland
        };
    }

    private TestingDataGridState CreateDataGridState(DataGrid grid, IReadOnlyList<string> headers,
        IReadOnlyList<TestingDataGridCell> cells, TestingDataGridLookupResult? lookup,
        TestingDataGridActionAdmission? action, ControlCoordinator coordinator, LogicalBounds viewport)
    {
        var headerStates = new TestingDataGridHeader[headers.Count];
        for (int column = 0; column < headers.Count; column++)
        {
            grid.TryGetTestingHeader(column, out Label? label);
            bool visible = label is not null && IsVisibleForTesting(label);
            bool enabled = IsTestingDataGridEnabled(grid) && label is { IsDisposed: false, IsEnabled: true };
            TestingDataGridGeometry? headerGeometry = label is null ? null : DataGridGeometry(coordinator, label,
                viewport, new TestingRequest(), true, _interactionGeometryRevision);
            visible &= headerGeometry is not null;
            headerStates[column] = new TestingDataGridHeader(column, headers[column], enabled, visible, headerGeometry);
        }

        bool hasViewport = coordinator.TryGetDisplayPlacement(grid.TestingRowsViewport,
            out LogicalBounds foundBounds, out LogicalBounds foundClip, completedLayoutOnly: true);
        LogicalBounds viewportClip = hasViewport ? foundClip.Intersect(viewport) : default;
        LogicalBounds viewportBounds = hasViewport ? foundBounds : default;
        (int Row, int Column)? selected = grid.SelectedCell;
        TestingDataGridCellRef? selectedCell = selected is { } current
            ? new TestingDataGridCellRef(current.Row, current.Column, grid.GetCellRowIdentity(current.Row), headers[current.Column])
            : null;
        (int Row, int Column, long RowIdentity)? draft = grid.TestingDraftCell;
        TestingDataGridCellRef? draftCell = draft is { } draftValue
            ? new TestingDataGridCellRef(draftValue.Row, draftValue.Column, draftValue.RowIdentity, headers[draftValue.Column])
            : null;
        bool draftEditorFocused = grid.TestingDraftEditorFocused;
        return new TestingDataGridState(grid.TestingIdentity, grid.TestingGridAttachment, grid.TestingRowGeneration,
            grid.RowCount, IsTestingDataGridEnabled(grid), IsVisibleForTesting(grid), grid.TestingGridFocused,
            grid.TestingSelectedEditorFocused, selectedCell, draftCell, grid.TestingDraftText,
            draftEditorFocused, draftCell is not null && !draftEditorFocused,
            viewportBounds.X, viewportBounds.Y, viewportBounds.Width, viewportBounds.Height,
            viewportClip.X, viewportClip.Y, viewportClip.Width, viewportClip.Height,
            grid.TestingHorizontalOffset, grid.TestingVerticalOffset, Array.AsReadOnly(headerStates),
            Array.AsReadOnly(cells.ToArray()), lookup, action);
    }

    private TestingDataGridGeometry? DataGridGeometry(ControlCoordinator coordinator, Control element,
        LogicalBounds viewport, TestingRequest request, bool inputBlocked, long layoutRevision, DataGrid? grid = null)
    {
        if (!coordinator.TryGetDisplayPlacement(element, out LogicalBounds bounds, out LogicalBounds clip,
            completedLayoutOnly: true, requireEnabled: false)) return null;
        LogicalBounds clipped = bounds.Intersect(clip).Intersect(viewport);
        if (clipped.Width <= 0 || clipped.Height <= 0) return null;
        double? hitX = null, hitY = null;
        long contentRevision = coordinator.ContentRevision;
        bool TryHit(double x, double y)
        {
            if (!clipped.Contains(x, y) || !coordinator.TryGetActualHitPlacement(x, y,
                out Control? hit, out _, out _, out long revision, completedLayoutOnly: true) ||
                !ReferenceEquals(hit, element)) return false;
            hitX = x;
            hitY = y;
            contentRevision = revision;
            return true;
        }
        if (!inputBlocked)
        {
            if (request.X is double exactX && request.Y is double exactY) _ = TryHit(exactX, exactY);
            else
            {
                foreach (double fy in TestingHitFractions)
                foreach (double fx in TestingHitFractions)
                    if (TryHit(clipped.X + clipped.Width * fx, clipped.Y + clipped.Height * fy)) goto FoundHit;
            }
        }
        FoundHit:
        LogicalBounds reportedClip = clip.Intersect(viewport);
        return new TestingDataGridGeometry(bounds.X, bounds.Y, bounds.Width, bounds.Height,
            reportedClip.X, reportedClip.Y, reportedClip.Width, reportedClip.Height, hitX, hitY, contentRevision,
            layoutRevision, grid is null ? element.AttachmentVersion : grid.TestingControlAttachment(element));
    }

    private static bool MatchesDataGridActionIdentity(DataGrid grid, TestingDataGridActionTarget target) =>
        grid.TestingIdentity == target.GridIdentity && grid.TestingGridAttachment == target.GridAttachment &&
        grid.TestingRowGeneration == target.RowGeneration && (uint)target.Column < (uint)grid.TestingColumnCount;

    private static bool IsTestingDataGridEnabled(DataGrid grid)
    {
        if (!ControlEnabledState.IsEnabled(grid)) return false;
        for (UiElement? ancestor = grid.Parent as UiElement; ancestor is not null; ancestor = ancestor.Parent as UiElement)
            if (ancestor is Control control && !control.IsEnabled) return false;
        return true;
    }

    private static bool AddDataGridTextLength(int length, ref int total) =>
        length <= TestingProtocol.MaximumDataGridTextLength &&
        length <= MaximumDataGridSnapshotTextLength - total && (total += length) >= 0;

    private TestingObservation DataGridOverflow(TestingWindow window, TestingElement element, TestingWaylandObservation? wayland) =>
        new("overflow", window, element, Detail: $"The DataGrid observation exceeds the {MaximumDataGridSnapshotTextLength}-unit aggregate text limit.")
        { DataGridProtocol = TestingProtocol.DataGridProtocolName, Wayland = wayland };
}
