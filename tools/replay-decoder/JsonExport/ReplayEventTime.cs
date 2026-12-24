using Replay.Models.Events;

namespace CliReader.JsonExport;

internal static class ReplayEventTime
{
    /// <summary>
    /// The header cuts the replay length to whole milliseconds and event times are rounded, so an event of the last frame
    /// could end one millisecond past the length. It belongs to the last millisecond; anything later stays as it is.
    /// </summary>
    public static T Within<T>(T value, uint durationMs) where T : ReplayEvent
    {
        var ms = value.TimeSeconds * 1000d;
        return durationMs != 0 && ms > durationMs && ms < durationMs + 1d
            ? (T)((ReplayEvent)value with { TimeSeconds = durationMs / 1000f })
            : value;
    }
}
