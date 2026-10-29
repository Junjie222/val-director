using System.Text.Json;
namespace ValorantMvm;

public static class CosmeticDataVerification
{
 public static object Run(string sourceDirectory,string expectedBindingsPath)
 {
  var data=CosmeticData.Load(sourceDirectory);var checks=new List<object>();var passed=0;var failed=0;
  void Check(string name,bool ok){checks.Add(new{name,passed=ok});if(ok)passed++;else failed++;}
  Check("257 carried weapon actors and 62 exact source tuples",data.WeaponCount==257&&data.AssetTupleCount==62);
  var oni=data.At(8,54709);var rogue=data.At(8,57272);
  Check("Gekko equips actor 1522 with recorded Oni2 Lv2 v3",oni is {ActorGuid:1522,HasResolvedAppearance:true}&&oni.AssetTuple!.Skin=="/Game/Equippables/Melee/Oni2/Melee_Oni2_PrimaryAsset"&&oni.AssetTuple.Level.EndsWith("/Melee_Oni2_Lv2_PrimaryAsset",StringComparison.Ordinal)&&oni.AssetTuple.Chroma.EndsWith("/Melee_Oni2_v3_PrimaryAsset",StringComparison.Ordinal)&&oni.SkinReference!.NetGuid==101&&oni.LevelReference!.NetGuid==105&&oni.ChromaReference!.NetGuid==109);
  Check("Gekko equips actor 3446 with recorded Rogue Lv3 Standard",rogue is {ActorGuid:3446,HasResolvedAppearance:true}&&rogue.AssetTuple!.Skin=="/Game/Equippables/Guns/Sidearms/Compact/Rogue/Compact_Rogue_PrimaryAsset"&&rogue.LevelReference!.NetGuid==121&&rogue.ChromaReference!.NetGuid==125);
  Check("equip millisecond boundary changes cosmetic identity",data.At(8,57271)?.ActorGuid==1522&&rogue?.IdentityKey!=oni?.IdentityKey);
  var clove=data.At(7,944402);var gekko=data.At(8,956341);
  Check("picked-up actor 22398 keeps its Demonstone2 appearance across players",clove is {ActorGuid:22398,HasResolvedAppearance:true}&&gekko is {ActorGuid:22398,HasResolvedAppearance:true}&&clove.AssetTuple==gekko.AssetTuple&&gekko.AssetTuple!.Skin=="/Game/Equippables/Guns/Rifles/Carbine/Demonstone2/Carbine_Demonstone2_PrimaryAsset");
  Check("picked-up actor has recorded owner change",clove?.OwnerGuid==968&&gekko?.OwnerGuid==1510);
  var shared=new[]{data.At(0,550656),data.At(9,632100),data.At(3,644982)};
  Check("one Fusionwave actor follows all three recorded inventory owners",shared.All(b=>b is {ActorGuid:12878,HasResolvedAppearance:true})&&shared.Select(b=>b!.AssetTuple!.Key).Distinct().Count()==1);
  Check("no result outside the replay",data.At(0,-1)==null&&data.At(0,data.DurationMs+1)==null);
  using var expected=JsonDocument.Parse(File.ReadAllBytes(expectedBindingsPath));var rows=expected.RootElement.EnumerateArray().ToArray();
  foreach(var row in rows)
  {
   var p=row.GetProperty("player").GetInt32();var start=row.GetProperty("start_ms").GetInt64();var end=row.GetProperty("end_ms").GetInt64();var actor=row.GetProperty("actor_guid").GetInt32();var key=row.GetProperty("asset_tuple_key").GetString();
   bool Matches(long t)=>data.At(p,t)is {HasResolvedAppearance:true}b&&b.ActorGuid==actor&&b.AssetTuple!.Key==key;
   Check($"source equip {p}:{start}-{end} actor {actor}",Matches(start)&&Matches(end)&&Matches(start+(end-start)/2));
  }
  foreach(var row in rows.Reverse())
  {
   var b=data.At(row.GetProperty("player").GetInt32(),row.GetProperty("start_ms").GetInt64());
   Check("reverse seek "+row.GetProperty("player").GetInt32()+":"+row.GetProperty("start_ms").GetInt64(),b?.ActorGuid==row.GetProperty("actor_guid").GetInt32()&&b.AssetTuple?.Key==row.GetProperty("asset_tuple_key").GetString());
  }
  return new{schema="mvm-cosmetic-query-verification-1",passed,failed,checks};
 }
}
