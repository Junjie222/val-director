using Replay.Models.Descriptors;
using Replay.Unreal.Parsing;

namespace Replay.Valorant.GameState;

/// <summary>Combat score of one player. <c>AShooterPlayerState.PlayerScoreComponent</c> names this component.</summary>
public sealed class PlayerScoreComponentDescriptor : ExportGroupDescriptor<PlayerScoreComponentDescriptor>
{
    public override string Path => "/Script/ShooterGame.PlayerScoreComponent";
    public override ExportCategory Categories => ExportCategory.GameState;
    public override ExportGroupKind Kind => ExportGroupKind.Component;
    public override bool Optional => true;

    public int Score { get; set; }

    protected override void Configure() => AddProperty(x => x.Score).Int32();
}
