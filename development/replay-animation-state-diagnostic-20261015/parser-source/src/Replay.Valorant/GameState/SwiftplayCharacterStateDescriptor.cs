using Replay.Models.Descriptors;
using Replay.Unreal.Parsing;
namespace Replay.Valorant.GameState;

/// <summary>Only the named character references declared by the owned 13.08 Swiftplay replay.</summary>
public sealed class SwiftplayCharacterStateDescriptor : ExportGroupDescriptor<SwiftplayCharacterStateDescriptor>
{
    public const string ExportPath = "/Game/GameModes/_Development/Swiftplay_EndOfRoundCredits/Swiftplay_EoRCredits_PlayerState.Swiftplay_EoRCredits_PlayerState_C";
    public override string Path => ExportPath;
    public override ExportCategory Categories => ExportCategory.Gunplay | ExportCategory.Inventory;
    public override ExportGroupKind Kind => ExportGroupKind.Actor;
    public uint SpawnedCharacter { get; set; }
    public uint PossessedCharacter { get; set; }
    protected override void Configure()
    {
        AddProperty(x => x.SpawnedCharacter).ObjectNetGuid();
        AddProperty(x => x.PossessedCharacter).ObjectNetGuid();
    }
}
