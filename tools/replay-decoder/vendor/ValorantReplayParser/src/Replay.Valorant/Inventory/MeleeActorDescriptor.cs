using Replay.Models.Descriptors;
using Replay.Models.Net;
using Replay.Unreal.Parsing;

namespace Replay.Valorant.Inventory;

/// <summary>Cosmetic and ownership fields of the knife. Every knife skin uses this one actor class; it has no buddy.</summary>
public sealed class MeleeActorDescriptor : ExportGroupDescriptor<MeleeActorDescriptor>
{
    public override string Path => "/Game/Equippables/Melee/Ability_Melee_Base.Ability_Melee_Base_C";
    public override ExportCategory Categories => ExportCategory.Inventory;
    public override ExportGroupKind Kind => ExportGroupKind.Actor;
    public override bool Optional => true;

    public NetObjectReference? Owner { get; set; }
    public NetObjectReference? OwningPrimaryDataAsset { get; set; }
    public NetObjectReference? SkinDataAsset { get; set; }
    public NetObjectReference? SkinLevelDataAsset { get; set; }
    public NetObjectReference? ChromaDataAsset { get; set; }

    protected override void Configure()
    {
        AddProperty(x => x.Owner).ObjectNetGuid();
        AddProperty(x => x.OwningPrimaryDataAsset).ObjectNetGuid();
        AddProperty(x => x.SkinDataAsset).ObjectNetGuid();
        AddProperty(x => x.SkinLevelDataAsset).ObjectNetGuid();
        AddProperty(x => x.ChromaDataAsset).ObjectNetGuid();
    }
}
