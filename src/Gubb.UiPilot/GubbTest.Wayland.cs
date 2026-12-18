namespace Gubb.UiPilot;

/// <summary>One result from reading Wayland input events after a relay sequence number.</summary>
/// <param name="Status">The relay result status.</param>
/// <param name="AfterSequence">The sequence number supplied as the lower bound.</param>
/// <param name="Code">The requested key or button code.</param>
/// <param name="TargetMotion">The matching current-surface motion event, when one was found.</param>
/// <param name="Events">Events observed after the sequence lower bound.</param>
public sealed record GubbTestWaylandInput(string Status, long AfterSequence, uint Code, GubbTestWaylandEvent? TargetMotion,
    IReadOnlyList<GubbTestWaylandEvent> Events);

/// <summary>A copied Wayland pointer or keyboard event reported by the Linux test relay.</summary>
/// <param name="Sequence">Monotonic relay event sequence.</param>
/// <param name="Kind">Wayland event kind, such as motion, button, key or axis.</param>
/// <param name="SurfaceId">The surface associated with the event.</param>
/// <param name="Serial">Wayland serial for events that carry one.</param>
/// <param name="Time">Wayland event timestamp in milliseconds when supplied.</param>
/// <param name="Code">Button or key code when the event has one.</param>
/// <param name="Down">Whether a button or key event is a press.</param>
/// <param name="FixedX">Surface-local X in Wayland fixed-point units.</param>
/// <param name="FixedY">Surface-local Y in Wayland fixed-point units.</param>
/// <param name="ContentX">Surface-local X projected to logical content units when known.</param>
/// <param name="ContentY">Surface-local Y projected to logical content units when known.</param>
/// <param name="ConfigureGeneration">Surface configure generation current when the relay observed the event.</param>
public sealed record GubbTestWaylandEvent(long Sequence, string Kind, uint SurfaceId, uint? Serial, uint? Time, uint? Code,
    bool? Down, int? FixedX, int? FixedY, double? ContentX, double? ContentY, long ConfigureGeneration)
{
    // wl_pointer.axis carries a signed wl_fixed value; v4 seats provide no discrete detent count.
    /// <summary>Signed axis delta in Wayland fixed-point units, when the event is an axis event.</summary>
    public int? Value { get; init; }
}
