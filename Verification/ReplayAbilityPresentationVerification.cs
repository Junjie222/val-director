using System.Text.Json;
using System.Text.Json.Nodes;
namespace ValorantMvm;

// Real presentation-loader checks. No native bundle, scene importer, animation binary or GPU.
static class ReplayAbilityPresentationVerification
{
 internal static int Run(string output)
 {
  Directory.CreateDirectory(output);var checks=new Dictionary<string,bool>();var pack=ReplayPacks.Active;
  void Check(string name,bool value)=>checks[name]=value;
  Check("pinned_recovery_layer_present",pack.AbilityPresentation is not null);
  if(pack.AbilityPresentation is not { } layer)return Write();
  var data=AbilityData.LoadBundled();var original=data.WorldObjects;var unchanged=original.ToArray();
  var loaded=ReplayAbilityPresentation.Load(pack,original,data.DurationMs);var rawIds=original.Select(x=>x.ActorGuid).ToHashSet();var restored=loaded.Where(x=>!rawIds.Contains(x.ActorGuid)).ToArray();
  Check("original_678_records_unchanged",original.Count==678&&original.SequenceEqual(unchanged));
  Check("240_origins_added_without_duplicates",loaded.Count==918&&restored.Length==240&&loaded.Select(x=>x.ActorGuid).Distinct().Count()==918);
  Check("nine_directional_sonar_bolts_are_endpoint_only",restored.Count(x=>x.PresentationAnchorOnly)==9&&restored.Where(x=>x.PresentationAnchorOnly).All(x=>x.ClassPath.EndsWith("/GameObject_Hunter_Q_SonarBolt",StringComparison.Ordinal)&&x.OrientationEvidence=="unavailable; recorded endpoint anchor only"));
  Check("reviewed_radial_and_sprite_frames_labelled",restored.Where(x=>!x.PresentationAnchorOnly).All(x=>x.OrientationEvidence.StartsWith("inferred neutral ",StringComparison.Ordinal)));
  Check("no_missing_rotation_iso_arena_or_shield_added",restored.All(x=>!x.ClassPath.Contains("/Characters/Sequoia/",StringComparison.Ordinal)));
  Check("omen_zones_are_world_objects_with_raw_owner",restored.Count(x=>x.ClassPath.EndsWith("/Zone_Wraith_4_Smoke",StringComparison.Ordinal)&&x.Kind=="world_object"&&x.OwnerActorGuid>0&&x.InstigatorPawnGuid==1114)==34);
  Check("existing_nonzero_contexts_are_preserved",original.Where(x=>x.ContextCharacterGuid>0).All(x=>loaded.Single(y=>y.ActorGuid==x.ActorGuid).ContextCharacterGuid==x.ContextCharacterGuid));
  var noLayer=Clone(null);Check("no_supplement_returns_source_reference",ReferenceEquals(ReplayAbilityPresentation.Load(noLayer,original,data.DurationMs),original));
  var tamper=Path.Combine(output,"tamper");Directory.CreateDirectory(tamper);var folder=Path.GetDirectoryName(layer.Path)!;
  using(var source=JsonDocument.Parse(File.ReadAllText(layer.Path)))foreach(var witness in source.RootElement.GetProperty("sources").EnumerateArray())
  {
   var relative=witness.GetProperty("file").GetString()!;var target=ReplayPacks.Inside(tamper,relative);Directory.CreateDirectory(Path.GetDirectoryName(target)!);File.Copy(ReplayPacks.Inside(folder,relative),target,true);
  }
  void Refuses(string name,Action<JsonObject> mutate,bool wrongHash=false)
  {
   var root=JsonNode.Parse(File.ReadAllText(layer.Path))!.AsObject();mutate(root);var path=Path.Combine(tamper,name+".json");File.WriteAllText(path,root.ToJsonString());
   var changed=new PackLayer(path,wrongHash?new string('0',64):ProjectSession.Hash(path),JsonSerializer.SerializeToElement(new{actors=root["actors"]!.AsArray().Count,owners=root["owners"]!.AsArray().Count}));
   try{ReplayAbilityPresentation.Load(Clone(changed),original,data.DurationMs);Check(name,false);}catch(InvalidDataException){Check(name,true);}
  }
  Refuses("refuses_changed_supplement_hash",_=>{},true);
  Refuses("refuses_wrong_replay",x=>x["source_replay_sha256"]=new string('0',64));
  Refuses("refuses_wrong_ability_source",x=>x["source_ability_data_sha256"]=new string('0',64));
  Refuses("refuses_changed_witness_pin",x=>x["sources"]![0]!["sha256"]=new string('0',64));
  Refuses("refuses_escaping_witness",x=>x["sources"]![0]!["file"]="../outside.json");
  Refuses("refuses_duplicate_witness",x=>x["sources"]!.AsArray().Add(x["sources"]![0]!.DeepClone()));
  Refuses("refuses_duplicate_actor",x=>x["actors"]!.AsArray().Add(x["actors"]![0]!.DeepClone()));
  Refuses("refuses_invented_origin_even_when_repinned",x=>x["actors"]![0]!["location_source_cm"]![0]=x["actors"]![0]!["location_source_cm"]![0]!.GetValue<double>()+1);
  Refuses("refuses_directional_bolt_visual",x=>x["actors"]!.AsArray().First(a=>a!["anchor_only"]!.GetValue<bool>())!["anchor_only"]=false);
  Refuses("refuses_unknown_iso_arena",x=>x["actors"]![0]!["class_path"]="/Game/Characters/Sequoia/S0/Ability_X/Actor_Sequoia_X_StandardArena");
  Refuses("refuses_dangling_owner",x=>x["owners"]![0]!["actor_guid"]=int.MaxValue);
  Refuses("refuses_duplicate_owner",x=>x["owners"]!.AsArray().Add(x["owners"]![0]!.DeepClone()));
  Refuses("refuses_unrecorded_instigator",x=>x["owners"]![0]!["instigator_pawn_guid"]=int.MaxValue);
  Refuses("refuses_unrecorded_primary_owner",x=>x["owners"]![0]!["context_character_guid"]=int.MaxValue);
  return Write();
  ReplayPack Clone(PackLayer? presentation)=>new()
  {
   Id=pack.Id,Title=pack.Title,ReplaySha256=pack.ReplaySha256,ReplayBytes=pack.ReplayBytes,Build=pack.Build,DurationMs=pack.DurationMs,MapCodename=pack.MapCodename,MapName=pack.MapName,ReplayPath=pack.ReplayPath,BuiltIn=pack.BuiltIn,Root=pack.Root,
   MatchDirectory=pack.MatchDirectory,MatchDataSha256=pack.MatchDataSha256,TracksSha256=pack.TracksSha256,GunfireSha256=pack.GunfireSha256,ManifestSha256=pack.ManifestSha256,Counts=pack.Counts,Abilities=pack.Abilities,AbilityPresentation=presentation
  };
  int Write()
  {
   var passed=checks.Values.All(x=>x);File.WriteAllText(Path.Combine(output,"ability-presentation-verification.json"),JsonSerializer.Serialize(new{Passed=passed,Checks=checks,NoGpu=true,NoSceneImport=true},new JsonSerializerOptions{WriteIndented=true}));
   foreach(var check in checks)Console.WriteLine((check.Value?"PASS ":"FAIL ")+check.Key);return passed?0:1;
  }
 }
}
