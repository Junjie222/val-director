using System.IO;
using System.Text.Json;
namespace ValorantMvm;

// Bounded CPU regressions against the actual Haven replay's recorded timestamps.
// The caller selects the Haven pack before running this check.
internal static class HavenIsoPresentationVerification
{
 internal const string HavenReplaySha256="bd16ef1952fa90771513dca590873197b05d03986731677dff6a3b31ca480946";
 internal static int Run(string output)
 {
  if(File.Exists(output)||Directory.Exists(output))throw new IOException("Refusing to overwrite Haven Iso verification output.");
  var checks=new List<object>();void Check(bool ok,string name){checks.Add(new{Name=name,Passed=ok});if(!ok)throw new InvalidDataException(name);}
  var passed=false;string? failure=null;
  try
  {
   Check(ReplayPacks.Active.ReplaySha256==HavenReplaySha256,"Actual Haven replay identity");
   var data=AbilityData.LoadBundled();var match=MatchData.LoadBundled();var entries=HavenIsoPresentation.BuildEntries(data,match);
   Check(match.Players[0].CharacterGuid==602&&match.Players[6].CharacterGuid==1214,"Both Iso pawns keep their recorded identities");
   Check(data.RealmIntervals.Count==0,"Regression exercises the pack without realm intervals");
   Check(entries.Count==12&&entries.Count(e=>e.Player is 0 or 6)==8,"Twelve entry teleports (eight Iso, four victims) recovered from recorded root cuts, without inventing exit overlays");
   Check(entries.Count(e=>e.Caster)==6,"Six successful duels retain six caster and six victim entries");
   var expected=new (int Player,long Equip,long Arrival,bool Caster)[]{(0,290050,290553,true),(7,290050,290553,false),(0,592300,592802,true),(6,592300,592802,false),(6,851927,852431,true),(5,852439,852431,false),(0,1395358,1395876,true),(6,1395358,1395876,false),(6,1769517,1770019,true),(8,1769517,1770019,false),(0,1922093,1922594,true),(7,1922093,1922594,false)};
   Check(entries.Select(e=>(e.Player,e.EquipStartMs,e.ArrivalMs,e.Caster)).SequenceEqual(expected),"Every recovered entry preserves its exact recorded timestamp and caster/victim ownership");
   PovRigAnimation.AbilityRequest? At(int p,long t){var e=data.EquippedAt(p,t);return e is null?null:HavenIsoPresentation.SelectAt(t,p,e,data,match,entries);}
   void Pose(int player,long time,string state,long start,string library="Iso_X"){var p=At(player,time);Check(p is not null&&p.LibraryWeapon==library&&p.State==state&&p.StartMs==start&&!p.Loop,$"Player {player} at {time}: {library}/{state} from {start}");}
   Pose(0,283734,"equip",283734);Pose(0,289219,"equip",283734);Pose(0,289220,"cast",289220);
   Pose(6,573264,"equip",572091);Pose(6,573265,"cast",573265);
   foreach(var e in entries)
   {
    var library=e.Caster?"Iso_X":"Realm_Victim";
    if(e.EquipStartMs<e.ArrivalMs)Pose(e.Player,e.EquipStartMs,e.Caster?"confirm_hit":"hit_react",e.EquipStartMs,library);
    Pose(e.Player,Math.Max(e.ArrivalMs,e.EquipStartMs),"ready",e.ArrivalMs,library);
    var equip=data.EquippedAt(e.Player,Math.Max(e.ArrivalMs,e.EquipStartMs))!;Check(At(e.Player,equip.EndMsExclusive) is null,"Entry overlay ends with recorded unequip "+e.Player+"/"+equip.EndMsExclusive);
   }
   var delayed=entries.Single(e=>e.Player==5);Check(delayed.EquipStartMs==852439&&delayed.ArrivalMs==852431,"Victim's eight-ms late equipment edge keeps the actual root-cut ready phase");
   Pose(6,592500,"hit_react",592300,"Realm_Victim");Pose(6,593000,"ready",592802,"Realm_Victim");
   Pose(6,1395500,"hit_react",1395358,"Realm_Victim");Pose(6,1396100,"ready",1395876,"Realm_Victim");
   Check(At(0,1403300) is null&&At(6,857800) is null&&At(0,1928900) is null,"Return windups retain native no-hands instead of replaying entry");
   var first=At(0,291000);_ = At(6,1771000);_ = At(0,285300);Check(At(0,291000)==first,"Backward and cross-owner seeks preserve phase and ownership");
   if(RecordedAbilityEffects.Available)
   {
    var effects=RecordedAbilityEffects.LoadBundled().Effects;
    PovRigAnimation.AbilityRequest? Recorded(int player,long time){var e=data.EquippedAt(player,time);return e is null?null:HavenIsoPresentation.SelectRecordedAt(time,player,e,effects);}
    void RecordedPose(int player,long time,string library,string state,long start){var p=Recorded(player,time);Check(p is not null&&p.LibraryWeapon==library&&p.State==state&&p.StartMs==start,$"Recorded FXC player {player} at {time}: {library}/{state} from {start}");}
    RecordedPose(0,591479,"Iso_X","cast",591479);RecordedPose(6,573273,"Iso_X","cast",573273);
    RecordedPose(0,592500,"Iso_X","confirm_hit",592300);RecordedPose(6,592500,"Realm_Victim","hit_react",592300);
    RecordedPose(0,592792,"Iso_X","ready",592792);RecordedPose(6,592792,"Realm_Victim","ready",592792);
    RecordedPose(6,1395859,"Realm_Victim","ready",1395859);RecordedPose(5,852439,"Realm_Victim","ready",852439);
    Check(Recorded(0,594294) is null&&Recorded(6,594294) is null,"Exact recorded post-teleport FXC stop removes both overlays before equipment changes");
    Check(Recorded(0,1403300) is null&&Recorded(6,857800) is null,"Recorded return windups retain no-hands");
    var recordedFirst=Recorded(6,593000);_ = Recorded(0,1923000);Check(Recorded(6,593000)==recordedFirst,"Exact recorded owner FXC phase survives backward seeks");
   }
   var shields=data.WorldObjects.Where(o=>o.Kind=="iso_shield").ToArray();Check(shields.Length==12&&shields.All(o=>o.ContextCharacterGuid is 602 or 1214),"Every shield retains source-proven owner context");
   passed=true;return 0;
  }
  catch(Exception error){failure=error.ToString();throw;}
  finally
  {
   Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
   File.WriteAllText(output,JsonSerializer.Serialize(new{Passed=passed,Checks=checks,Failure=failure,Scope="Recorded Haven owner/timestamp and native 1P phase selection only; native GPU appearance, TP ability clips, missing moving cover/Q trail resources and full Blueprint parity remain unverified."},new JsonSerializerOptions{WriteIndented=true}));
  }
 }
}
