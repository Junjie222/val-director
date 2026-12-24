namespace Replay.Models.Diagnostics;

/// <summary>An optional field or function left out of the results because a value of it could not be read.</summary>
/// <param name="ExportGroupPath">Export group or class the field belongs to.</param>
/// <param name="FieldName">Field or function name.</param>
/// <param name="Message">Why the first value could not be read.</param>
/// <param name="TimeSeconds">Replay time of that value.</param>
public sealed record DroppedReplayField(string ExportGroupPath, string FieldName, string Message, float TimeSeconds);
