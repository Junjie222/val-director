using System.Text.Json;
namespace ValorantMvm;

internal static class RecordedInspectionVerification
{
 internal static void Run(string output)
 {
  if(Directory.Exists(output)||File.Exists(output))throw new IOException("Inspection evidence output must be new.");Directory.CreateDirectory(output);
  var inspections=RecordedInspections.LoadBundled();var states=RecordedWeaponState.LoadBundled();var cosmetics=CosmeticData.LoadBundled();var checks=0;var failures=new List<string>();var rows=new List<object>();
  void Check(bool value,string label){checks++;if(!value)failures.Add(label);}
  Check(inspections.All.Count==398&&inspections.DistinctStartGroups==300&&inspections.NativeClassCount==25,"Pinned recorded effect, group and native class counts");
  foreach(var effect in inspections.All)
  {
   var label=$"effect {effect.EffectId} / actor {effect.WeaponActor} / {effect.StartMs}";
   Check(inspections.ActiveForWeapon(effect.WeaponActor,effect.StartMs).Contains(effect),"Inclusive start: "+label);
   Check(!inspections.ActiveForWeapon(effect.WeaponActor,effect.StartMs-1).Contains(effect),"No early inspection: "+label);
   Check(inspections.ActiveForWeapon(effect.WeaponActor,effect.EndMsExclusive-1).Contains(effect),"Final active millisecond: "+label);
   Check(!inspections.ActiveForWeapon(effect.WeaponActor,effect.EndMsExclusive).Contains(effect),"Exclusive recorded stop: "+label);
   var current=states.At(effect.Player,effect.StartMs);var appearance=cosmetics.At(effect.Player,effect.StartMs);
   Check(current?.WeaponGuid==effect.WeaponActor&&current.Inspections.Contains(effect),"Recorded equipped actor selects its inspection: "+label);
   Check(appearance?.ActorGuid==effect.WeaponActor&&cosmetics.CharacterGuids[effect.Player]==effect.CharacterGuid,"Exact carried cosmetic and own pawn: "+label);
   for(var other=0;other<10;other++)if(other!=effect.Player)Check(states.At(other,effect.StartMs)?.Inspections.Contains(effect)!=true,"Another player cannot borrow the inspection: "+label+" / "+other);
   rows.Add(new{effect.EffectId,effect.Player,effect.CharacterGuid,effect.WeaponActor,effect.StartMs,effect.EndMsExclusive,effect.EffectClass,effect.Package,MainState=current?.MainState?.Name,CosmeticKey=appearance?.AssetTuple?.Key,effect.StartMovementTime,effect.StopMovementTime,Scope="Recorded FXC interval and equipped identity; this does not assert an animation clip choice or native montage phase."});
  }
  string Signature(IReadOnlyList<RecordedInspections.Inspection> effects)=>string.Join("|",effects.Select(e=>$"{e.SourceId}:{e.NativeGroupObject}:{e.EffectId}:{e.StartMs}:{e.EndMsExclusive}"));
  var probes=inspections.All.SelectMany(e=>new[]{(Actor:e.WeaponActor,Time:e.StartMs),(Actor:e.WeaponActor,Time:e.EndMsExclusive)}).Distinct().ToArray();var expected=probes.ToDictionary(p=>p,p=>Signature(inspections.ActiveForWeapon(p.Actor,p.Time)));
  foreach(var probe in probes.Reverse())Check(Signature(inspections.ActiveForWeapon(probe.Actor,probe.Time))==expected[probe],"Reverse query reproduces exact active effects: "+probe);
  Check(inspections.All.Count(e=>e.StopMovementTime is <0)==114,"Native negative stop-clock sentinels are retained rather than used as replay time");
  var passed=failures.Count==0;File.WriteAllText(Path.Combine(output,"verification.json"),JsonSerializer.Serialize(new{Passed=passed,Checks=checks,Failures=failures,RecordedEffects=inspections.All.Count,DistinctStartGroups=inspections.DistinctStartGroups,NativeClasses=inspections.NativeClassCount,DataSha256=RecordedInspections.DataSha256,Rows=rows,Scope="CPU exact recorded inspect Play/Stop boundaries, carried-actor/selected-pawn isolation, source provenance and deterministic reverse queries. Multiple simultaneous FXCs are not counted as separate button presses. Clip/graph and pixel acceptance are separate."},new JsonSerializerOptions{WriteIndented=true}));
  if(!passed)throw new InvalidDataException("Recorded inspection verification failed: "+string.Join("; ",failures.Take(8)));
 }
}
