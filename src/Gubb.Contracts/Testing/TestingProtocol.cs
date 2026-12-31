using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;
using Gubb.Controls;

namespace Gubb.UiPilot.Protocol;

internal static class TestingProtocol
{
    internal const int Version = 1;
    internal const string DragCompanionTitle = "UiPilot drag interruption";
    internal const string TextStateProtocolName = "gubb-text-state-v1";
    internal const int MaximumTextStateLength = 4096;
    internal const string TextEditorScrollProtocolName = "gubb-text-editor-scroll-v1";
    internal const string TextEditorHighlightingProtocolName = "gubb-text-editor-highlighting-v1";
    internal const int MaximumTextEditorHighlightingPositions = 32;
    internal const string TextEditorScrollDriverProtocolName = "gubb-text-editor-scroll-driver-v1";
    internal const string CalendarDateProtocolName = "gubb-calendar-date-v1";
    internal const int MaximumPrivateEditorTextLength = 16_384;
    internal const string TabStateProtocolName = "gubb-tab-state-v1";
    internal const string ControlStateProtocolName = "gubb-control-state-v1";
    internal const string ToolTipProtocolName = "gubb-tooltip-proof-v1";
    internal const string Win32HeaderPointerRouteTraceProtocolName = "gubb-win32-header-pointer-route-v1";
    internal const int MaximumWin32HeaderPointerRouteTraceEvents = 8;
    internal const string Win32CaptionButtonProtocolName = "gubb-win32-caption-button-v1";
    internal const int MaximumControlValueTextLength = 2048;
    internal const int MaximumTabStatePageCount = 256;
    internal const int MaximumTabStateTextLength = 4096;
    internal const string TabViewActionProtocolName = "gubb-tab-actions-v1";
    internal const string TreeViewActionProtocolName = "gubb-tree-row-actions-v1";
    internal const string ListBoxProtocolName = "gubb-listbox-rows-v1";
    internal const string DataGridProtocolName = "gubb-data-grid-v1";
    internal const string WaylandKeyboardProtocolName = "gubb-wayland-keyboard-v1";
    internal const string X11KeyboardProtocolName = "gubb-x11-keyboard-v1";
    internal const int MaximumDataGridColumns = 128;
    internal const int MaximumDataGridCells = 16;
    internal const int MaximumDataGridTextLength = 4096;
    internal const int MaximumDataGridTotalTextLength = 7000;
    internal const int MaximumDataGridPayload = 48 * 1024;
    internal const string MenuV1 = "gubb-menu-v1";
    internal const string MenuV2 = "gubb-menu-v2";
    internal const string DialogRetirementProtocolName = "gubb-dialog-retirement-v1";
    internal const string SurfaceScreenshotProtocolName = "gubb-wayland-surface-screenshot-v1";
    internal const string PerformanceCaptureBeginOperation = "begin";
    internal const string PerformanceCaptureEndOperation = "end";
    internal const string LiveInspectionProtocolName = "gubb-live-inspection-v1";
    internal const string LiveInspectionWindowScopeName = "window";
    internal const string LiveInspectionSubtreeScopeName = "subtree";
    internal const string ExactTargetProtocolName = "gubb-exact-target-v1";
    internal const string ComboBoxEditorProtocolName = "gubb-combobox-editor-v1";
    internal const string ControlInspectionProtocolName = "gubb-control-inspection-v1";
    internal const string ExactTargetSameRowRelation = "same-row";
    internal const string ExactTargetFollowingTextBoxRelation = "following-textbox-before-next-label";
    internal const string ExactTargetLabelTargetRelation = "label-target";
    internal const int MaximumSurfaceScreenshotBytes = 64 * 1024 * 1024;
    internal const string ComboBoxPopupV1 = "gubb-combobox-popup-v1";
    internal const string PipeEnvironment = "GUBB_TEST_PIPE";
    internal const string SessionEnvironment = "GUBB_TEST_SESSION";
    internal const string SecretEnvironment = "GUBB_TEST_SECRET";
    internal const string WindowMarkerEnvironment = "GUBB_TEST_WINDOW_MARKER";

    internal static string? GeneratedDialogPartId(string? part) => part switch
    {
        "FileName" => "gubb-dialog-file-name",
        "FilePickerLocation" => "gubb-dialog-file-picker-location",
        "FileRow" => "gubb-dialog-file-row",
        "ButtonLabel" => "gubb-dialog-button-label",
        "PickerOverwriteAction" => "gubb-dialog-picker-overwrite-action",
        _ => null
    };

    internal const int MaximumPayload = 64 * 1024;

    internal static async ValueTask<T> ReadAsync<T>(Stream stream, CancellationToken token)
    {
        var header = new byte[sizeof(int)];
        await stream.ReadExactlyAsync(header, token).ConfigureAwait(false);
        int length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length is <= 0 or > MaximumPayload)
            throw new InvalidDataException("Gubb testing message length is out of range.");

        var payload = new byte[length];
        await stream.ReadExactlyAsync(payload, token).ConfigureAwait(false);
        return JsonSerializer.Deserialize<T>(payload)
            ?? throw new InvalidDataException("Gubb testing message cannot be null.");
    }

    internal static async ValueTask WriteAsync<T>(Stream stream, T message, CancellationToken token)
    {
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(message);
        if (payload.Length > MaximumPayload)
            throw new InvalidDataException("Gubb testing message exceeds 64 KiB.");

        var header = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(header, payload.Length);
        await stream.WriteAsync(header, token).ConfigureAwait(false);
        await stream.WriteAsync(payload, token).ConfigureAwait(false);
    }

    internal static async ValueTask ReadSurfacePixelsAsync(Stream stream, Memory<byte> destination, CancellationToken token)
    {
        if (destination.Length <= 0 || destination.Length > MaximumSurfaceScreenshotBytes)
            throw new InvalidDataException("Gubb surface screenshot length is out of range.");
        await stream.ReadExactlyAsync(destination, token).ConfigureAwait(false);
    }

    internal static async ValueTask WriteSurfacePixelsAsync(Stream stream, ReadOnlyMemory<byte> pixels, CancellationToken token)
    {
        if (pixels.Length <= 0 || pixels.Length > MaximumSurfaceScreenshotBytes)
            throw new InvalidDataException("Gubb surface screenshot length is out of range.");
        await stream.WriteAsync(pixels, token).ConfigureAwait(false);
    }
}

internal sealed record TestingHello(int Version, string Session, string Secret);

internal sealed record TestingRequest(string? Id = null, double? X = null, double? Y = null)
{
    [JsonPropertyName("WaylandCompanion")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingCompanionRequest? Companion { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingOwnedWindowRequest? OwnedWindow { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PerformanceCaptureOperation { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ExactTargetProtocol { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingExactTargetReference? ExactTarget { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ComboBoxEditorProtocol { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ComboBoxEditorOwnerId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ControlInspectionProtocol { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ControlInspectionRegionKey { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LiveInspectionProtocol { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingLiveInspectionRequest? LiveInspection { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? AnchoredPopupRootIdentity { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? WaylandKeyboardProtocol { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? X11KeyboardProtocol { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingTextEditorScrollContinuation? TextEditorScrollContinuation { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingTextEditorSelectionContinuation? TextEditorSelectionContinuation { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? AfterInputSequence { get; init; }

    public string? MenuProtocol { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ComboBoxPopupProtocol { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ComboBoxPopupLabel { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingComboBoxPopupActionTarget? ComboBoxPopupActionTarget { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingComboBoxPopupKeyTarget? ComboBoxPopupKeyTarget { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ComboBoxDisclosureProtocol { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingComboBoxDisclosureTarget? ComboBoxDisclosureTarget { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TextStateProtocol { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CalendarDateProtocol { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingCalendarDateTarget? CalendarDateTarget { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingCalendarDateKeyTarget? CalendarDateKeyTarget { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ToolTipProtocol { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingToolTipTarget? ToolTipTarget { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ControlStateProtocol { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingSliderActionTarget? SliderActionTarget { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingListViewResizeTarget? ListViewResizeTarget { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingSplitDividerTarget? SplitDividerTarget { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TextEditorScrollProtocol { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TextEditorHighlightingProtocol { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<int>? TextEditorHighlightingPositions { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TabStateProtocol { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingTabActionTarget? TabActionTarget { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TabActionProtocol { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DataGridProtocol { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<TestingDataGridCellRequest>? DataGridCells { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingDataGridLookup? DataGridLookup { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingDataGridActionTarget? DataGridActionTarget { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TreeViewActionProtocol { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ListBoxProtocol { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingListBoxTarget? ListBoxTarget { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ScopedLabelId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingTreeViewActionTarget? TreeViewActionTarget { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ReadKeyboardFacts { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingMenuActionTarget? MenuActionTarget { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DialogProtocol { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DialogRetirementProtocol { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DialogRole { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DialogTitle { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DialogToken { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DialogPart { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DialogLabel { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DialogActionId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DialogPartIdentity { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Win32HeaderPointerRouteTraceProtocol { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Win32HeaderPointerRouteTraceAction { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Win32CaptionButtonProtocol { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SurfaceScreenshotProtocol { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Win32CaptionButton { get; init; }
}

internal sealed record TestingCompanionRequest(string Title, string? WindowId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DragAction = null);

internal sealed record TestingOwnedWindowRequest(string Operation, string? RootId = null,
    long? RootIdentity = null, long? RootAttachment = null, string? WindowId = null,
    long? Handle = null, uint? SurfaceId = null, long? OwnerHandle = null, uint? OwnerSurfaceId = null);

internal sealed record TestingOwnedWindowScope(string RootId, long RootIdentity, long RootAttachment,
    string WindowId, long? Handle, uint? SurfaceId, long? OwnerHandle, uint? OwnerSurfaceId);

internal sealed record TestingObservation(string Status, TestingWindow? Window = null,
    TestingElement? Element = null, string? Detail = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingOwnedWindowScope? OwnedWindow { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? PerformanceCapture { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? LayoutWaitAllowed { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ExactTargetProtocol { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingExactTargetReference? ExactTarget { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ComboBoxEditorProtocol { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ComboBoxEditorOwnerId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ComboBoxEditorKeyboardAdmitted { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ControlInspectionProtocol { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ControlInspectionRegionKey { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingControlInspection? ControlInspection { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LiveInspectionProtocol { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingLiveInspectionPage? LiveInspection { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? AnchoredPopupRootIdentity { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingWaylandObservation? Wayland { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingX11Observation? X11 { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingSurfaceScreenshot? SurfaceScreenshot { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ToolTipProtocol { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingToolTipState? ToolTip { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingMenuSnapshot? Menu { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingComboBoxPopupState? ComboBoxPopup { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ComboBoxPopupProtocol { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingComboBoxDisclosureState? ComboBoxDisclosure { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ComboBoxDisclosureProtocol { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MenuProtocol { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingTextState? TextState { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingTextEditorScrollState? TextEditorScroll { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingTextEditorInputFocusState? TextEditorInputFocus { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TextEditorScrollProtocol { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingTextEditorHighlightingState? TextEditorHighlighting { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TextEditorHighlightingProtocol { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TextStateProtocol { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CalendarDateProtocol { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingCalendarDateState? CalendarDate { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingCalendarDateAdmission? CalendarDateAdmission { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingTabState? TabState { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingControlState? ControlState { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ControlStateProtocol { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TabStateProtocol { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingTabActionState? TabAction { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TabActionProtocol { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingTreeViewActionState? TreeViewAction { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ListBoxProtocol { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingListBoxState? ListBox { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingScopedLabelState? ScopedLabel { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TreeViewActionProtocol { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingDataGridState? DataGrid { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingKeyboardFacts? KeyboardFacts { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DataGridProtocol { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DialogToken { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DialogRole { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DialogProtocol { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingWin32HeaderPointerRouteTrace? Win32HeaderPointerRouteTrace { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingWin32CaptionButtonState? Win32CaptionButton { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Win32CaptionButtonProtocol { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Win32HeaderPointerRouteTraceProtocol { get; init; }
}

internal sealed record TestingPerformanceCapture(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("owner")] string Owner,
    [property: JsonPropertyName("summary")] JsonElement? Summary = null,
    [property: JsonPropertyName("reason")] string? Reason = null,
    [property: JsonPropertyName("processAllocatedBytes")] long? ProcessAllocatedBytes = null);

internal sealed record TestingLiveInspectionRequest(string Scope, long? RootIdentity = null,
    long? RootAttachment = null, string? TargetId = null, long? ContinuationIdentity = null,
    long? ContinuationAttachment = null);

internal sealed record TestingLiveInspectionPage(string Scope, long RootIdentity, long RootAttachment,
    IReadOnlyList<TestingLiveInspectionElement> Elements, bool HasMore,
    long? ContinuationIdentity = null, long? ContinuationAttachment = null);

internal sealed record TestingLiveInspectionElement(long Identity, long Attachment, long? ParentIdentity,
    long? NearestInstanceIdentity, string? Id, string Kind, bool Enabled, bool Visible, bool Focused,
    string CaptionStatus, string? Caption, TestingBounds? LogicalBounds, TestingBounds? ClippedBounds)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? AssociatedTargetIdentity { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? AssociatedTargetAttachment { get; init; }
}

internal sealed record TestingExactTargetReference(string WindowId, string Scope, long RootIdentity,
    long RootAttachment, long Identity, long Attachment, long? ParentIdentity, long? NearestInstanceIdentity,
    TestingExactTargetMarker? Marker = null, TestingComboBoxOwnerReference? ComboBoxOwner = null);

internal sealed record TestingExactTargetMarker(long Identity, long Attachment, string Caption, string Relation);

internal sealed record TestingComboBoxOwnerReference(long Identity, long Attachment);

internal sealed record TestingControlInspection(string Status,
    IReadOnlyList<TestingControlInspectionValue> Values, string? Detail = null)
{
    public IReadOnlyList<TestingControlInspectionRegion> Regions { get; init; } = Array.Empty<TestingControlInspectionRegion>();
}

internal sealed record TestingControlInspectionValue(string Name, string Kind, string Status,
    int? IntegerValue = null, bool? BooleanValue = null);

internal sealed record TestingControlInspectionRegion(string Name, TestingBounds LocalBounds,
    TestingBounds? ClippedBounds);

internal sealed record TestingSurfaceScreenshot(int Width, int Height, string Format, int ByteLength,
    bool RoundedFrameCorners);

internal sealed record TestingSurfacePixels(int Width, int Height, string Format, byte[] Bytes,
    bool RoundedFrameCorners);

internal sealed record TestingWin32HeaderPointerRouteTraceState(bool HasViewport,
    double? ViewportLeft, double? ViewportTop, double? ViewportWidth, double? ViewportHeight,
    bool PointerInside, bool PointerCoordinatesFinite, double? PointerX, double? PointerY);

internal sealed record TestingWin32HeaderPointerRouteEvent(long Sequence, long WindowHandle, long ContentPointerMoveMessageSerial,
    int CallbackDepth, int CompletionCallbackDepth, string Message, string Route,
    int? RawX, int? RawY, double? ContentX, double? ContentY, string Conversion,
    string? Error, TestingWin32HeaderPointerRouteTraceState Before,
    TestingWin32HeaderPointerRouteTraceState After);

internal sealed record TestingWin32HeaderPointerRouteTrace(IReadOnlyList<TestingWin32HeaderPointerRouteEvent> Events);

internal sealed record TestingWin32CaptionButtonState(int Button, int ExpectedHitCode, int ThemeTreatment,
    bool Maximised, double Scale, double SurfaceWidth, double SurfaceHeight, double Border, double TitleHeight,
    double Left, double Top, double Width, double Height, long LayoutRevision,
    Gubb.Hosting.CaptionLayout CaptionLayout = Gubb.Hosting.CaptionLayout.Ordinary)
{
    public bool CaptionThemeSwitchProofArmed { get; init; }
}
internal sealed record TestingWin32CaptionBoundaryHit(string Name, int ClientX, int ClientY,
    int ExpectedHitCode, int ActualHitCode);

internal sealed record TestingWindow(string Id, long Handle, string Host, string Renderer, string Frame,
    string Title, double Scale, double ContentX, double ContentY, double ContentWidth, double ContentHeight,
    int PixelWidth, int PixelHeight, long Revision, bool KeyboardFocused)
{
    public double? PointerX { get; init; }
    public double? PointerY { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? ContentPointerMoveMessageSerial { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ThemeAppearance { get; init; }
    public bool InputBlocked { get; init; }
}

internal sealed record TestingElement(string? Id, string Kind, string? Scope, bool Enabled, bool Visible,
    bool Focused, string? Text, bool TextSupported, double? HitX, double? HitY, double? Left, double? Top,
    double? Width, double? Height)
{
    public bool MenuBarHeader { get; init; }
    public long? MenuBarRegistrationId { get; init; }
    public long? MenuBarAttachment { get; init; }
    public bool MenuBarModeKeyAdmitted { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DialogPartIdentity { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Selected { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? PickerPromptActionCandidate { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? PickerPromptActionAdmitted { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PromptActionId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? PromptActionCandidate { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? PromptActionAdmitted { get; init; }
}

internal sealed record TestingControlState(long Identity, long Attachment, long WindowRevision,
    string WindowId, bool Enabled, bool Visible, bool Focused, bool PointerCandidateEligible,
    TestingBounds? Bounds, TestingBounds? ClipBounds)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CaptionStatus { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Caption { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? TextReadOnly { get; init; }

    public TestingControlValue? Value { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingSliderActionAdmission? SliderAction { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingListViewResizeAdmission? ListViewResizeAction { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingSplitContainerState? SplitContainer { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingSplitDividerAdmission? SplitDividerAction { get; init; }
}

internal sealed record TestingSplitContainerState(string Orientation, long DividerIdentity, long DividerAttachment,
    long FirstPaneIdentity, long FirstPaneAttachment, long SecondPaneIdentity, long SecondPaneAttachment,
    TestingBounds Bounds, TestingBounds ClipBounds, TestingBounds DividerBounds, TestingBounds DividerClipBounds,
    double FirstSize, double SecondSize, double PreferredFirstSize, double MinimumFirstSize, double MinimumSecondSize,
    double DividerThickness, bool CaptureActive, long? CaptureOperationIdentity, double? CapturePointerX,
    double? CapturePointerY);

internal sealed record TestingSplitDividerTarget(long Identity, long Attachment, string Orientation,
    double CurrentFirstSize, double TargetFirstSize)
{
    public long DividerIdentity { get; init; }
    public long DividerAttachment { get; init; }
    public long FirstPaneIdentity { get; init; }
    public long FirstPaneAttachment { get; init; }
    public long SecondPaneIdentity { get; init; }
    public long SecondPaneAttachment { get; init; }
    public bool ContinueCapture { get; init; }
    public bool ExpectRelease { get; init; }
    public double? ExpectedStartX { get; init; }
    public double? ExpectedStartY { get; init; }
    public double? ExpectedEndX { get; init; }
    public double? ExpectedEndY { get; init; }
    public long? ExpectedOperationIdentity { get; init; }
}

internal sealed record TestingSplitDividerAdmission(string Status, bool Admitted, long Identity,
    long Attachment, string Orientation, double CurrentFirstSize, double TargetFirstSize,
    TestingBounds? Bounds, TestingBounds? ClipBounds, double? StartX = null, double? StartY = null,
    double? EndX = null, double? EndY = null, long? OperationIdentity = null,
    double CurrentSecondSize = 0, string? Detail = null);

internal sealed record TestingControlValue(string Kind, bool? IsChecked = null, bool? EditorFocused = null,
    int? Value = null, int? Minimum = null, int? Maximum = null,
    int? LowerValue = null, int? UpperValue = null,
    decimal? DecimalValue = null, decimal? DecimalMinimum = null, decimal? DecimalMaximum = null,
    decimal? Increment = null)
{
    public bool? IsIndeterminate { get; init; }
    public int? SelectedIndex { get; init; }
    public int? ItemCount { get; init; }
    public string? SelectedItem { get; init; }
    public int? SelectedItemLength { get; init; }
    public bool? SelectedItemOmitted { get; init; }
    public long? ContentRevision { get; init; }
}

internal sealed record TestingCalendarDateState(long OwnerIdentity, long OwnerAttachment, long WindowRevision,
    string WindowId, long ValueRevision, string? SelectedDate, string MinimumDate, string MaximumDate,
    bool Enabled, bool Visible, long? PopupGeneration = null, long? MappingRevision = null,
    string? DisplayMonth = null, string? CalendarSelectedDate = null, string? CandidateDate = null);

internal sealed record TestingCalendarDateTarget(long OwnerIdentity, long OwnerAttachment, long? PopupGeneration,
    long MappingRevision, string WindowId, string DisplayMonth, string Date);
internal sealed record TestingCalendarDateKeyTarget(TestingCalendarDateTarget Locator, string Key);

internal sealed record TestingToolTipTarget(long ElementIdentity, long Attachment, long GeometryRevision);
internal sealed record TestingToolTipState(long ElementIdentity, long Attachment, long GeometryRevision,
    bool Admitted, TestingToolTipAppearance? Appearance, string? Diagnostic = null);
internal sealed record TestingToolTipAppearance(long Generation, string Foreground, string Background);

internal sealed record TestingCalendarDateAdmission(bool Admitted, string? Refusal = null)
{
    public TestingGeometry? Geometry { get; init; }
    public bool Hit { get; init; }
    public double? PointerX { get; init; }
    public double? PointerY { get; init; }
}

internal sealed record TestingSliderActionTarget(long Identity, long Attachment, int CurrentValue, int TargetValue)
{
    public int? OtherValue { get; init; }
    public bool LowerThumb { get; init; }
    public bool ContinueCapture { get; init; }
    public double? ExpectedStartX { get; init; }
    public double? ExpectedStartY { get; init; }
    public double? ExpectedEndX { get; init; }
    public double? ExpectedEndY { get; init; }
    public double? ExpectedGrabOffset { get; init; }
    public double? ExpectedCaptureX { get; init; }
    public double? ExpectedCaptureY { get; init; }
    public long? ExpectedCaptureGeneration { get; init; }
    public double? PreviousCaptureX { get; init; }
    public double? PreviousCaptureY { get; init; }
}

internal sealed record TestingSliderActionAdmission(string Status, bool Admitted, long Identity,
    long Attachment, int CurrentValue, int TargetValue, double? StartX = null, double? StartY = null,
    double? EndX = null, double? EndY = null, string? Detail = null)
{
    public bool CaptureActive { get; init; }
    public double? CaptureX { get; init; }
    public double? CaptureY { get; init; }
    public long? CaptureGeneration { get; init; }
    public double? GrabOffset { get; init; }
    public double? ThumbWidth { get; init; }
}

internal sealed record TestingListViewResizeTarget(long Identity, long Attachment, int ColumnIndex,
    string ColumnCaption, double StartWidth, double NeighbourWidth, double TargetWidth)
{
    public bool ContinueCapture { get; init; }
    public bool ExpectTargetWidth { get; init; }
    public bool ExpectRelease { get; init; }
    public double? ExpectedStartX { get; init; }
    public double? ExpectedStartY { get; init; }
    public double? ExpectedEndX { get; init; }
    public double? ExpectedEndY { get; init; }
    public long? ExpectedOperationIdentity { get; init; }
}

internal sealed record TestingListViewResizeAdmission(string Status, bool Admitted, long Identity,
    long Attachment, int ColumnIndex, string ColumnCaption, double StartWidth, double NeighbourWidth,
    double TargetWidth, TestingBounds? HeaderBounds, TestingBounds? HeaderClip,
    double? StartX = null, double? StartY = null, double? EndX = null, double? EndY = null,
    double CurrentWidth = 0, double CurrentNeighbourWidth = 0, long? OperationIdentity = null,
    string? Detail = null);

internal sealed record TestingBounds(double Left, double Top, double Width, double Height);

internal sealed record TestingTextState(string Kind, bool IsMasked, bool TextOmitted)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Text { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? TextLength { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? CaretIndex { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? SelectionStart { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? SelectionLength { get; init; }
}

internal sealed record TestingTextEditorScrollState(double ViewportLeft, double ViewportTop,
    double ViewportWidth, double ViewportHeight, double ViewportClipLeft, double ViewportClipTop,
    double ViewportClipWidth, double ViewportClipHeight, double VerticalOffset, double VerticalUpperBound,
    double? PointerX, double? PointerY, long ElementAttachment, long ContentRevision, long LayoutRevision,
    int TextLength, string TextFingerprint)
{
    public bool WordWrap { get; init; }
    public bool VerticalBarVisible { get; init; }
    public bool HorizontalBarVisible { get; init; }
    public double HorizontalOffset { get; init; }
    public double HorizontalUpperBound { get; init; }
    public TestingGeometry? VerticalTrack { get; init; }
    public TestingGeometry? VerticalThumb { get; init; }
    public TestingGeometry? HorizontalTrack { get; init; }
    public TestingGeometry? HorizontalThumb { get; init; }
    public long? ActiveScrollGestureId { get; init; }
    public string? ActiveScrollGestureOrientation { get; init; }
    public bool? ActiveScrollGestureDragging { get; init; }
    public bool ScrollContinuationAdmitted { get; init; }
    public bool SelectionContinuationAdmitted { get; init; }
    public long ElementIdentity { get; init; }
    public long? SelectionGestureGeneration { get; init; }
}

internal sealed record TestingTextEditorInputFocusState(long ElementIdentity, long ElementAttachment,
    long FocusRevision, bool Focused, bool IsReadOnly);

internal sealed record TestingTextEditorScrollContinuation(long GestureId, string Orientation,
    long ElementAttachment, long ContentRevision, long LayoutRevision);

// Private driver fact for one exact TextEditor selection drag; native admission remains limited to the same active editor capture.
internal sealed record TestingTextEditorSelectionContinuation(long ElementIdentity, long GestureGeneration,
    long ElementAttachment, long ContentRevision, long LayoutRevision);

internal sealed record TestingGeometry(double Left, double Top, double Width, double Height,
    double ClipLeft, double ClipTop, double ClipWidth, double ClipHeight);

internal sealed record TestingTextEditorHighlightingState(string Appearance, string Profile,
    string? Palette, int Utf16Length, string? Diagnostic,
    IReadOnlyList<TestingTextEditorHighlightingPosition> Positions);

internal sealed record TestingTextEditorHighlightingPosition(int Utf16Index, string? Foreground);

internal sealed record TestingComboBoxPopupState(long OwnerIdentity, long OwnerAttachment, long PopupGeneration,
    int TentativeIndex, IReadOnlyList<TestingComboBoxPopupRow> Rows, TestingComboBoxPopupAdmission? Action = null);

internal sealed record TestingComboBoxPopupRow(int Index, string Label, long RowAttachment,
    double Left, double Top, double Width, double Height, double ClipLeft, double ClipTop,
    double ClipWidth, double ClipHeight, double AncestorClipLeft, double AncestorClipTop,
    double AncestorClipWidth, double AncestorClipHeight, double HitX, double HitY);

internal sealed record TestingComboBoxPopupActionTarget(long OwnerIdentity, long OwnerAttachment, long PopupGeneration,
    int Index, string Label, long RowAttachment, double Left, double Top, double Width, double Height,
    double ClipLeft, double ClipTop, double ClipWidth, double ClipHeight, double AncestorClipLeft,
    double AncestorClipTop, double AncestorClipWidth, double AncestorClipHeight, double X, double Y);

internal sealed record TestingComboBoxPopupKeyTarget(long OwnerIdentity, long OwnerAttachment, long PopupGeneration, string Key);

internal sealed record TestingComboBoxDisclosureState(long OwnerIdentity, long OwnerAttachment, long ArrowAttachment,
    double Left, double Top, double Width, double Height, double ClipLeft, double ClipTop,
    double ClipWidth, double ClipHeight, double AncestorClipLeft, double AncestorClipTop,
    double AncestorClipWidth, double AncestorClipHeight, double HitX, double HitY,
    TestingComboBoxDisclosureAdmission? Action = null);

internal sealed record TestingComboBoxDisclosureTarget(long OwnerIdentity, long OwnerAttachment, long ArrowAttachment,
    double Left, double Top, double Width, double Height, double ClipLeft, double ClipTop,
    double ClipWidth, double ClipHeight, double AncestorClipLeft, double AncestorClipTop,
    double AncestorClipWidth, double AncestorClipHeight, double X, double Y);

internal sealed record TestingComboBoxDisclosureAdmission(bool Admitted, string? Detail = null);

internal sealed record TestingComboBoxPopupAdmission(bool CandidateReady, bool Admitted,
    TestingComboBoxPopupRow? Row, string? Detail = null);

internal sealed record TestingTabState(int? SelectedIndex, IReadOnlyList<TestingTabPage> Pages);

internal sealed record TestingTabPage(int Index, string Title, string? Id);

internal sealed record TestingTabActionTarget(long OwnerIdentity, long OwnerAttachment, long StructureRevision,
    int Index, long PageIdentity, long PageAttachment, long ButtonIdentity, long ButtonAttachment,
    string Action, double X, double Y, TestingTabActionGeometry ExpectedGeometry);

internal sealed record TestingTabActionGeometry(double Left, double Top, double Width, double Height,
    double ClipLeft, double ClipTop, double ClipWidth, double ClipHeight, double HitX, double HitY,
    long LayoutRevision);

internal sealed record TestingTabActionState(long OwnerIdentity, long OwnerAttachment, long StructureRevision,
    int? SelectedIndex, IReadOnlyList<TestingTabActionPage> Pages, TestingTabActionButton? NewTabButton,
    TestingTabActionAdmission? Action = null, long DockLinkIdentity = 0, long PeerOwnerIdentity = 0,
    long PeerOwnerAttachment = 0, long PeerStructureRevision = 0, bool CanTransferPages = false,
    long ActiveTransferPeerOwnerIdentity = 0);

internal sealed record TestingTabActionPage(int Index, string Title, string? Id, long PageIdentity,
    long PageAttachment, long HeaderIdentity, long HeaderAttachment, bool Enabled, bool Visible,
    TestingTabActionGeometry? HeaderGeometry, long CloseIdentity, long CloseAttachment,
    bool CloseEnabled, bool CloseVisible, TestingTabActionGeometry? CloseGeometry, bool Transferable = false);

internal sealed record TestingTabActionButton(long Identity, long Attachment, bool Enabled, bool Visible,
    TestingTabActionGeometry? Geometry);

internal sealed record TestingTabActionAdmission(bool Admitted, string? Detail,
    TestingTabActionGeometry? Geometry = null);

internal sealed record TestingTreeViewActionTarget(long TreeIdentity, long TreeAttachment, long Revision,
    IReadOnlyList<string> Path, long CaptionIdentity, long CaptionAttachment,
    TestingTreeViewActionGeometry? ExpectedGeometry, double? X, double? Y);

internal sealed record TestingTreeViewActionGeometry(double Left, double Top, double Width, double Height,
    double ClipLeft, double ClipTop, double ClipWidth, double ClipHeight, double HitX, double HitY,
    long LayoutRevision);

internal sealed record TestingTreeViewActionState(long TreeIdentity, long TreeAttachment, long Revision,
    IReadOnlyList<string> Path, long CaptionIdentity, long CaptionAttachment,
    TestingTreeViewActionGeometry? Geometry, bool Admitted, string? Detail = null);

internal sealed record TestingListBoxTarget(int Index, long RowIdentity, string? LabelId = null,
    double? X = null, double? Y = null);

internal sealed record TestingListBoxRow(int Index, long Identity, bool Selected, bool Checked,
    bool Focused, bool Visible, string? LabelText, double? Left, double? Top,
    double? Width, double? Height, double? HitX, double? HitY);

internal sealed record TestingListBoxState(long ListIdentity, long ListAttachment, int Count,
    IReadOnlyList<int> SelectedIndexes, TestingListBoxRow? Row = null, bool Admitted = false, string? Detail = null);

internal sealed record TestingScopedLabelState(long Identity, bool Visible, bool Focused, string? Text,
    double? Left, double? Top, double? Width, double? Height);

internal sealed record TestingDataGridCellRequest(int Row, int Column);

internal sealed record TestingDataGridLookup(string KeyHeader, string ExactValue, string DestinationHeader);

internal sealed record TestingDataGridActionTarget(long GridIdentity, long GridAttachment, long RowGeneration,
    long RowIdentity, int Column, string Header);

internal sealed record TestingDataGridGeometry(double Left, double Top, double Width, double Height,
    double ClipLeft, double ClipTop, double ClipWidth, double ClipHeight, double? HitX, double? HitY,
    long ContentRevision, long LayoutRevision, long ElementAttachment);

internal sealed record TestingDataGridHeader(int Index, string Header, bool Enabled, bool Visible,
    TestingDataGridGeometry? Geometry);

internal sealed record TestingDataGridCell(int Row, int Column, long RowIdentity, string Header,
    string EditorKind, string CommittedText, bool ReadOnly, bool RowEnabled, bool ColumnEnabled, bool Enabled, bool Visible, bool Focused,
    TestingDataGridGeometry? Geometry);

internal sealed record TestingDataGridCellRef(int Row, int Column, long RowIdentity, string Header);

internal sealed record TestingDataGridLookupResult(string Status, int? Row = null, long? RowIdentity = null,
    int? Column = null, string? Header = null);

internal sealed record TestingDataGridState(long GridIdentity, long GridAttachment, long RowGeneration, int RowCount,
    bool Enabled, bool Visible, bool GridFocused, bool SelectedEditorFocused,
    TestingDataGridCellRef? SelectedCell, TestingDataGridCellRef? DraftCell, string? DraftText,
    bool DraftEditorFocused, bool DraftParked, double ViewportLeft, double ViewportTop,
    double ViewportWidth, double ViewportHeight, double ViewportClipLeft, double ViewportClipTop,
    double ViewportClipWidth, double ViewportClipHeight, double HorizontalOffset, double VerticalOffset,
    IReadOnlyList<TestingDataGridHeader> Headers, IReadOnlyList<TestingDataGridCell> Cells,
    TestingDataGridLookupResult? Lookup = null, TestingDataGridActionAdmission? Action = null);

internal sealed record TestingDataGridActionAdmission(string Status, bool Admitted,
    long GridIdentity, long GridAttachment, long RowGeneration, long RowIdentity, int Row, int Column, string Header,
    long ContentRevision, long LayoutRevision, long EditorAttachment,
    TestingDataGridGeometry? Geometry, string? Detail = null);

internal sealed record TestingKeyboardFacts(long Layout, bool CapsLockOn, bool CapsLockDown);

internal sealed record TestingMenuSnapshot(string? HeaderId, long SessionVersion, long OperationSerial,
    bool HasOpenSubmenu, IReadOnlyList<TestingMenuRow> Rows)
{
    public bool EscapeAdmission { get; init; }
    public long? HeaderRegistrationId { get; init; }
    public long? HeaderAttachment { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public long ChildGeneration { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ChildOpenerIndex { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestingMenuActionAdmission? ActionAdmission { get; init; }
}

internal sealed record TestingMenuRow(int Index, int Level, string Label, string Kind, bool Enabled,
    bool Checked, bool Selected)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? PaneGeneration { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? PaneOpenerIndex { get; init; }
}

internal sealed record TestingMenuRowPlacement(bool HasGeometry, bool Visible, bool FullyVisible,
    double Left, double Top, double Width, double Height, double ClipLeft, double ClipTop, double ClipWidth,
    double ClipHeight, double? HitX, double? HitY);

internal sealed record TestingMenuActionTarget(string HeaderId, long SessionVersion, long OperationSerial,
    long RegistrationId, long Attachment, int Level, int Index, string Label, string Kind,
    long PaneGeneration, int PaneOpenerIndex,
    long ChildGeneration, int? ChildOpenerIndex, bool HasOpenSubmenu,
    TestingMenuRowPlacement? ExpectedPlacement, double? X, double? Y);

internal sealed record TestingMenuActionAdmission(bool CandidateReady, bool Admitted,
    TestingMenuRowPlacement? Placement, string? Detail = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AwaitingPointer { get; init; }
}
