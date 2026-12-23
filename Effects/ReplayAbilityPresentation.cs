using System.Text.Json;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Optional per-replay supplement. No global replay timeline and no inferred gameplay events.
// Actor location/lifecycle and owner links are recorded; neutral local orientation is labelled, not presented as a decoded rotation.
static class ReplayAbilityPresentation
{
 sealed record OmittedActor(string Class,string Archetype,long Start,long End,bool EndRecorded,double[] Position);
 internal static IReadOnlyList<AbilityData.Object> Load(ReplayPack? pack,IReadOnlyList<AbilityData.Object> original,long duration)
 {
  if(pack?.AbilityPresentation is not { } layer)return original;
  void Need(bool ok,string why){if(!ok)throw new InvalidDataException("Ability presentation evidence: "+why);}
  Need(new FileInfo(layer.Path).Length is >0 and <(4<<20)&&ProjectSession.Hash(layer.Path)==layer.Sha256,"supplement hash changed");
  using var doc=JsonDocument.Parse(File.ReadAllText(layer.Path));var root=doc.RootElement;
  Need(root.GetProperty("schema").GetString()=="mvm-ability-presentation-1"&&root.GetProperty("source_replay_sha256").GetString()==pack.ReplaySha256&&root.GetProperty("duration_ms").GetInt64()==duration,"replay identity changed");
  Need(pack.Abilities is { } abilities&&root.GetProperty("source_ability_data_sha256").GetString()==abilities.Sha256,"original ability evidence changed");
  var folder=Path.GetDirectoryName(layer.Path)!;var omitted=new Dictionary<int,OmittedActor>();var instigators=new Dictionary<int,int>();var rawOwners=new Dictionary<int,int>();var primary=new HashSet<int>();var possessions=new List<(int Owner,int Pawn,long Start,long End)>();string? auditReductionPin=null,reductionPin=null;var schemas=new HashSet<string>(StringComparer.Ordinal);
  var witnesses=root.GetProperty("sources").EnumerateArray().ToArray();Need(witnesses.Length is >0 and <=32,"source witness count changed");var sourceNames=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  foreach(var witness in witnesses)
  {
   var relative=witness.GetProperty("file").GetString()!;Need(sourceNames.Add(relative),"duplicate source witness");var file=ReplayPacks.Inside(folder,relative);
   Need(new FileInfo(file).Length<(16<<20)&&ProjectSession.Hash(file)==witness.GetProperty("sha256").GetString(),"source witness changed");
   using var evidence=JsonDocument.Parse(File.ReadAllText(file));var data=evidence.RootElement;
   if(!data.TryGetProperty("schema",out var schemaValue)||schemaValue.GetString() is not { } schema)continue;Need(schemas.Add(schema),"duplicate witness schema");
   if(schema is "mvm-ability-port-audit-2" or "mvm-ability-reduction-evidence-1" or "mvm-match-data-1" or "mvm-ability-data-1" or "mvm-haven-omen-smoke-owner-bindings-1")Need(data.GetProperty("source_replay_sha256").GetString()==pack.ReplaySha256,"witness belongs to another replay");
   switch(schema)
   {
    case "mvm-ability-port-audit-2":
     auditReductionPin=data.GetProperty("source_reduction_sha256").GetString();
     foreach(var item in data.GetProperty("skipped_objects").EnumerateArray())
     {
      var spawn=item.GetProperty("source_spawn");var location=spawn.GetProperty("location");if(spawn.GetProperty("rotation").ValueKind!=JsonValueKind.Null||location.ValueKind!=JsonValueKind.Object)continue;
      omitted.Add(item.GetProperty("actor_guid").GetInt32(),new(spawn.GetProperty("replication_class_path").GetString()!,spawn.GetProperty("archetype_path").GetString()!,item.GetProperty("start_ms").GetInt64(),item.GetProperty("end_ms_exclusive").GetInt64(),item.GetProperty("end_recorded").GetBoolean(),[location.GetProperty("x").GetDouble(),location.GetProperty("y").GetDouble(),location.GetProperty("z").GetDouble()]));
     }
     break;
    case "mvm-ability-reduction-evidence-1":
     reductionPin=witness.GetProperty("sha256").GetString();foreach(var item in data.GetProperty("instigators").EnumerateObject())instigators.Add(int.Parse(item.Name,System.Globalization.CultureInfo.InvariantCulture),item.Value.GetInt32());break;
    case "mvm-match-data-1":
     Need(witness.GetProperty("sha256").GetString()==pack.MatchDataSha256,"match witness identity changed");
     foreach(var player in data.GetProperty("players").EnumerateArray())
     {
      var owner=player.GetProperty("character_guid").GetInt32();Need(primary.Add(owner),"duplicate primary character witness");
      foreach(var interval in player.GetProperty("possessing_other_pawn").EnumerateArray())possessions.Add((owner,interval[2].GetInt32(),interval[0].GetInt64(),interval[1].GetInt64()));
     }
     break;
    case "mvm-ability-data-1":Need(witness.GetProperty("sha256").GetString()==pack.Abilities!.Sha256,"original ability witness identity changed");break;
    case "mvm-haven-omen-smoke-owner-bindings-1":foreach(var binding in data.GetProperty("bindings").EnumerateArray())rawOwners.Add(binding.GetProperty("actor_guid").GetInt32(),binding.GetProperty("owner_actor_guid").GetInt32());break;
   }
  }
  Need(instigators.Count>0&&primary.Count>0&&auditReductionPin==reductionPin,"required recorded witnesses unavailable or inconsistent");
  var byGuid=original.ToDictionary(x=>x.ActorGuid);var owners=root.GetProperty("owners").EnumerateArray().ToArray();
  Need(owners.Length==layer.Count("owners")&&owners.Length<=4096,"owner count changed");var seenOwners=new HashSet<int>();
  var ownerRows=new Dictionary<int,(int Instigator,int Owner,int Context,string Basis)>();
  foreach(var row in owners)
  {
   var guid=row.GetProperty("actor_guid").GetInt32();Need(guid>0&&seenOwners.Add(guid),"duplicate owner identity");
   var values=(row.GetProperty("instigator_pawn_guid").GetInt32(),row.GetProperty("owner_actor_guid").GetInt32(),row.GetProperty("context_character_guid").GetInt32(),row.GetProperty("basis").GetString()!);
   Need(values.Item1>=0&&values.Item2>=0&&values.Item3>=0&&!string.IsNullOrWhiteSpace(values.Item4),"invalid owner link");ownerRows.Add(guid,values);
  }
  var recovered=root.GetProperty("actors").EnumerateArray().ToArray();Need(recovered.Length==layer.Count("actors")&&recovered.Length<=1024,"recovered actor count changed");
  foreach(var row in recovered)
  {
   var id=row.GetProperty("actor_guid").GetInt32();var path=row.GetProperty("class_path").GetString()!;var start=row.GetProperty("start_ms").GetInt64();var end=row.GetProperty("end_ms_exclusive").GetInt64();
   var position=row.GetProperty("location_source_cm").EnumerateArray().Select(x=>x.GetDouble()).ToArray();var policy=row.GetProperty("orientation_evidence").GetString()!;var anchor=row.TryGetProperty("anchor_only",out var anchorValue)&&anchorValue.GetBoolean();
   Need(id>0&&!byGuid.ContainsKey(id)&&start>=0&&end>start&&end<=duration+1&&position.Length==3&&position.All(double.IsFinite),"invalid recovered actor bounds");
   Need(AllowedPolicy(path,policy,anchor),"unreviewed missing-rotation policy");
   var archetype=row.GetProperty("archetype_path").GetString()!;Need(!string.IsNullOrWhiteSpace(archetype),"missing source archetype");
   Need(omitted.TryGetValue(id,out var proof)&&proof.Class==path&&proof.Archetype==archetype&&proof.Start==start&&proof.End==end&&proof.EndRecorded==row.GetProperty("end_recorded").GetBoolean()&&proof.Position.SequenceEqual(position),"recovered actor differs from recorded omission witness");
   byGuid.Add(id,new(id,path,archetype,"world_object",start,end,row.GetProperty("end_recorded").GetBoolean(),new Point3D(position[0],-position[1],position[2]),0,0){OrientationEvidence=policy,PresentationAnchorOnly=anchor});
  }
  Need(ownerRows.Keys.All(byGuid.ContainsKey),"owner link names an unknown actor");
  foreach(var (id,link) in ownerRows)if(byGuid.TryGetValue(id,out var value))
  {
   Need(link.Instigator==instigators.GetValueOrDefault(id),"Instigator differs from recorded spawn witness");
   Need(link.Owner==0||rawOwners.TryGetValue(id,out var sourceOwner)&&sourceOwner==link.Owner,"Owner differs from recorded spawn witness");
   if(link.Context>0)Need(primary.Contains(link.Context)&&(link.Instigator==link.Context||possessions.Any(p=>p.Owner==link.Context&&p.Pawn==link.Instigator&&p.Start<=value.StartMs&&p.End>=value.StartMs)),"primary owner lacks recorded character or possession proof");
   byGuid[id]=value with{InstigatorPawnGuid=link.Instigator,OwnerActorGuid=link.Owner,ContextCharacterGuid=value.ContextCharacterGuid==0?link.Context:value.ContextCharacterGuid,OwnerEvidence=link.Basis};
  }
  return byGuid.Values.OrderBy(x=>x.StartMs).ThenBy(x=>x.ActorGuid).ToArray();
 }
 internal static bool Allowed(string path)=>path is
  "/Game/Characters/Smonk/S0/Ability_E/MapTargetSmoke/GameObject_Smonk_NewSmoke" or
  "/Game/Characters/Smonk/S0/Ability_E/MapTargetSmoke/GameObject_Smonk_NewSmoke_PDS" or
  "/Game/Characters/Smonk/S0/Ability_Q/DebuffKnife/DecayLauncher/GameObject_Smonk_Q_DecayExplosion" or
  "/Game/Characters/Wraith/S0/Ability_4/Zone_Wraith_4_Smoke" or
  "/Game/Characters/Vampire/S0/Ability_Q/GameObject_Vampire_Q_Heal_HealPool_High" or
  "/Game/Characters/Vampire/S0/Ability_Q/GameObject_Vampire_Q_Heal_HealPool_AutoActivate" or
  "/Game/Characters/Vampire/S0/Ability_4/GameObject_Vampire_4_NearsightAOE_Source" or
  "/Game/Characters/Wushu/S0/Ability_4/GameObject_Wushu_4_SmokeZone" or
  "/Game/Characters/Hunter/S0/Ability_Q/GameObject_Hunter_Q_SonarPing" or
  "/Game/Characters/Hunter/S0/Ability_Q/GameObject_Hunter_Q_SonarBolt" or
  "/Game/Characters/Hunter/S0/Ability_4/GameObject_Hunter_4_ExplosiveBolt_Explosion";
 // The network leaves a rotation out when it is zero. That holds for every class; the older strings below stay readable.
 internal static bool OmittedZero(string policy)=>policy is "rotation omitted by the network: zero" or "rotation omitted: zero";
 internal static bool AllowedPolicy(string path,string policy,bool anchorOnly)
 {
  if(!anchorOnly&&OmittedZero(policy))return true;
  if(!Allowed(path))return false;
  if(path=="/Game/Characters/Hunter/S0/Ability_Q/GameObject_Hunter_Q_SonarBolt")return anchorOnly&&policy=="unavailable; recorded endpoint anchor only";
  if(anchorOnly)return false;
  var billboard=path is "/Game/Characters/Vampire/S0/Ability_Q/GameObject_Vampire_Q_Heal_HealPool_High" or "/Game/Characters/Vampire/S0/Ability_Q/GameObject_Vampire_Q_Heal_HealPool_AutoActivate" or "/Game/Characters/Vampire/S0/Ability_4/GameObject_Vampire_4_NearsightAOE_Source";
  return policy==(billboard?"inferred neutral billboard local frame":"inferred neutral radial local frame");
 }
}
