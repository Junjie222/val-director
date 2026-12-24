using Replay.Models.Descriptors;
using Replay.Valorant.Descriptors.Agents.Sequoia;
using Replay.Valorant.GameState;

namespace Replay.Valorant.Descriptors;

internal sealed class ValorantPathAliasProvider : IReplayPathAliasProvider
{
    private static readonly string BombGameStatePath = new BombGameStateDescriptor().Path;
    private static readonly string BombPlayerStatePath = new BombPlayerStateDescriptor().Path;

    public static ValorantPathAliasProvider Instance { get; } = new();

    private ValorantPathAliasProvider()
    {
    }

    public string? GetAlternatePath(string path)
    {
        const string cacheSuffix = "_ClassNetCache";
        var isCache = path.EndsWith(cacheSuffix, StringComparison.Ordinal);
        var classPath = isCache ? path[..^cacheSuffix.Length] : path;
        // Iso's arena covers use child-actor templates as their replicated archetypes.
        if (classPath is
            "Cover1_GEN_VARIABLE.ChildActor_GEN_VARIABLE_GameObject_Sequoia_X_ArenaCover_C_CAT" or
            "Cover2_GEN_VARIABLE.Cover2_GEN_VARIABLE_GameObject_Sequoia_X_ArenaCover_C_CAT" or
            "Cover3_GEN_VARIABLE.Cover3_GEN_VARIABLE_GameObject_Sequoia_X_ArenaCover_C_CAT")
        {
            return isCache ? SequoiaDescriptors.ArenaCoverPath + cacheSuffix : SequoiaDescriptors.ArenaCoverPath;
        }

        // Every round mode has its own game and player state class over the same native fields. Fields bind by name.
        const string gameModesRoot = "/Game/GameModes/";
        if (classPath.StartsWith(gameModesRoot, StringComparison.Ordinal) && !classPath.Contains(':'))
        {
            var statePath = classPath.EndsWith("GameState_C", StringComparison.Ordinal) ? BombGameStatePath
                : classPath.EndsWith("PlayerState_C", StringComparison.Ordinal) ? BombPlayerStatePath
                : null;
            if (statePath is not null) return isCache ? statePath + cacheSuffix : statePath;
        }

        const string coreSegment = "/_Core/";
        const string charactersRoot = "/Game/Characters/";

        var coreSegmentIndex = path.IndexOf(coreSegment, StringComparison.Ordinal);
        if (coreSegmentIndex >= 0)
        {
            return string.Concat(
                path.AsSpan(0, coreSegmentIndex),
                "/",
                path.AsSpan(coreSegmentIndex + coreSegment.Length));
        }

        if (path.StartsWith(charactersRoot, StringComparison.Ordinal))
        {
            return string.Concat(
                charactersRoot,
                "_Core/",
                path.AsSpan(charactersRoot.Length));
        }

        return null;
    }
}
