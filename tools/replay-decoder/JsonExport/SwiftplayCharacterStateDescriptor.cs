using Replay.Models.Descriptors;
using Replay.Models.Net;
using Replay.Unreal.Parsing;
using Replay.Valorant.Descriptors;

namespace CliReader.JsonExport;

internal sealed class SwiftplayCharacterStateDescriptor : ExportGroupDescriptor<SwiftplayCharacterStateDescriptor>
{
    public override string Path => "/Game/GameModes/_Development/Swiftplay_EndOfRoundCredits/Swiftplay_EoRCredits_PlayerState.Swiftplay_EoRCredits_PlayerState_C";
    public override ExportCategory Categories => ExportCategory.Gunplay | ExportCategory.Inventory;
    public override ExportGroupKind Kind => ExportGroupKind.Actor;
    public NetObjectReference SpawnedCharacter { get; set; }
    public NetObjectReference PossessedCharacter { get; set; }

    protected override void Configure()
    {
        AddProperty(x => x.SpawnedCharacter).ObjectNetGuid();
        AddProperty(x => x.PossessedCharacter).ObjectNetGuid();
    }

    internal static DescriptorCatalog CreateCatalog()
    {
        var catalog = ValorantDescriptors.CreateCatalog();
        catalog.Add(new SwiftplayCharacterStateDescriptor());
        return catalog;
    }
}
