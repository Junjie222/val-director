using Replay.Models.Diagnostics;

namespace Replay.Unreal.Readers;

internal sealed class ReplayDiagnosticCollector
{
    public const int MaxRetainedDiagnostics = 1_000;

    private readonly List<ReplayDiagnostic> _diagnostics = [];
    private readonly Dictionary<(string Path, string Field), DroppedReplayField> _dropped = [];
    private bool _optional;
    private string? _optionalFailure;

    public IReadOnlyList<ReplayDiagnostic> Diagnostics => _diagnostics;

    public long TotalDiagnosticCount { get; private set; }

    public long SuppressedDiagnosticCount => TotalDiagnosticCount - _diagnostics.Count;

    public ReplayReadStatus Status => TotalDiagnosticCount == 0
        ? ReplayReadStatus.Completed
        : ReplayReadStatus.CompletedWithWarnings;

    public IReadOnlyCollection<DroppedReplayField> DroppedFields => _dropped.Values;

    public bool IsDropped(string? path, string? field) =>
        _dropped.Count != 0 && _dropped.ContainsKey((path ?? string.Empty, field ?? string.Empty));

    public void Drop(string? path, string? field, string message, float timeSeconds) =>
        _dropped.TryAdd((path ?? string.Empty, field ?? string.Empty), new(path ?? string.Empty, field ?? string.Empty, message, timeSeconds));

    /// <summary>Until <see cref="EndOptional"/>, a warning marks the optional value as unreadable instead of the replay.</summary>
    public (bool Optional, string? Failure) BeginOptional()
    {
        var outer = (_optional, _optionalFailure);
        (_optional, _optionalFailure) = (true, null);
        return outer;
    }

    /// <summary>The optional value being read already raised a warning.</summary>
    public bool OptionalFailed => _optional && _optionalFailure is not null;

    public string? EndOptional((bool Optional, string? Failure) outer)
    {
        var failure = _optionalFailure;
        (_optional, _optionalFailure) = outer;
        return failure;
    }

    public void Add(ReplayDiagnostic diagnostic)
    {
        ArgumentNullException.ThrowIfNull(diagnostic);
        if (_optional)
        {
            _optionalFailure ??= diagnostic.Message;
            return;
        }

        TotalDiagnosticCount = checked(TotalDiagnosticCount + 1);
        if (_diagnostics.Count < MaxRetainedDiagnostics)
        {
            _diagnostics.Add(diagnostic);
        }
    }
}
