namespace Gubb.Hosting;

/// <summary>Describes the outcome of a clipboard operation.</summary>
public enum ClipboardStatus
{
    /// <summary>The host could not complete the requested operation.</summary>
    Failed,
    /// <summary>The requested text was transferred.</summary>
    Success,
    /// <summary>The clipboard is available but contains no text.</summary>
    NoText,
    /// <summary>The clipboard contains data, but not a supported text format.</summary>
    UnsupportedFormat,
    /// <summary>The operation is unavailable on this host or for this window.</summary>
    Unavailable,
    /// <summary>The caller does not have authority to read or write clipboard data.</summary>
    NoInputAuthority,
    /// <summary>Another clipboard operation currently owns the transfer.</summary>
    Busy,
    /// <summary>The supplied text cannot be represented by the clipboard provider.</summary>
    InvalidText,
    /// <summary>A clipboard transfer exceeded its configured time limit.</summary>
    TimedOut,
    /// <summary>The operation was cancelled. A pending read can be cancelled by its token, a newer read, lost focus, a clipboard selection or seat change, or window closure; writes to a closed window also return this status.</summary>
    Cancelled
}

/// <summary>Result of reading text from a window's clipboard provider.</summary>
/// <param name="Status">The outcome, including the distinct empty and unsupported-format cases.</param>
/// <param name="Text">The text when <see cref="ClipboardStatus.Success"/>; otherwise <see langword="null"/>.</param>
/// <param name="Detail">Optional provider detail for a failed, unavailable or cancelled operation.</param>
public readonly record struct ClipboardReadResult(
    ClipboardStatus Status,
    string? Text = null,
    string? Detail = null);

/// <summary>Result of writing text to a window's clipboard provider.</summary>
/// <param name="Status">Whether the text was written or why it was not.</param>
/// <param name="Detail">Optional provider detail for an unsuccessful operation.</param>
public readonly record struct ClipboardWriteResult(
    ClipboardStatus Status,
    string? Detail = null);
