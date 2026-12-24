using Replay.Models.Descriptors;
using Replay.Models.Net;
using Replay.Unreal.Parsing;
using Replay.Valorant.Descriptors;

namespace Replay.Valorant.GameState;

/// <summary>One team of the match. <c>AShooterPlayerState.AssignedTeamState</c> names this actor for each player.</summary>
public sealed class BaseTeamStateDescriptor : ExportGroupDescriptor<BaseTeamStateDescriptor>
{
    public override string Path => "/Script/ShooterGame.BaseTeamState";
    public override ExportCategory Categories => ExportCategory.GameState;
    public override ExportGroupKind Kind => ExportGroupKind.Actor;
    public override bool Optional => true;

    /// <summary>Sparse player states of this team; an element that did not change is null.</summary>
    public ReplicatedObjectReference?[]? TeamPlayerStates { get; set; }

    /// <summary>Component that round and match results name as the winner. Its object name is the team name.</summary>
    public NetObjectReference TeamComponent { get; set; }
    public AresTeamRole InitialRole { get; set; }
    public AresTeamRole TeamRole { get; set; }
    public int Wins { get; set; }
    public int Points { get; set; }

    protected override void Configure()
    {
        AddProperty(x => x.TeamPlayerStates).Decode(new ObjectReferenceArrayDecoder());
        AddProperty(x => x.TeamComponent).ObjectNetGuid();
        AddProperty(x => x.InitialRole).EnumRemainingBits();
        AddProperty(x => x.TeamRole).EnumRemainingBits();
        AddProperty(x => x.Wins).Int32();
        AddProperty(x => x.Points).Int32();
    }
}
