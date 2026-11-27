namespace Gubb.Hosting;

public enum ClipboardStatus
{
    Failed,
    Success,
    NoText,
    UnsupportedFormat,
    Unavailable,
    NoInputAuthority,
    Busy,
    InvalidText,
    TimedOut,
    Cancelled
}

public readonly record struct ClipboardReadResult(
    ClipboardStatus Status,
    string? Text = null,
    string? Detail = null);

public readonly record struct ClipboardWriteResult(
    ClipboardStatus Status,
    string? Detail = null);
