using System.Text.Json;
namespace ValorantMvm;

// CPU only: loads a replay's sound session and the gun bank, then mixes two seconds around a recorded shot as the shooter, as a nearby and a
// distant listener, and with the gun family off. It proves the events route and scale; it does not judge how they sound.
static class WeaponAudioVerification
{
 internal static void Run(string report,string session,string sha,string build,string gunfirePath,string bank)
 {
  var loaded=NativeReplayAudioSession.Load(session,sha,build);var before=loaded.FamilyCount(AudioFamily.Weapons);var shots=loaded.AddWeaponShots(bank,gunfirePath).Sounded;
  using var fire=JsonDocument.Parse(File.ReadAllBytes(gunfirePath));var first=fire.RootElement.GetProperty("events")[0];var ms=first.GetProperty("t_ms").GetInt64();var guid=first.GetProperty("shooter_guid").GetInt32();
  (double Peak,int First,int Third) Mix(int? listenerGuid,double distance,AudioMix mix)
  {
   var plan=new NativeAudioRenderPlan(ms*48,(ms+2000)*48,48000,96000){Mix=mix,Listener=new("check",_=>new NativeAudioListenerFrame(listenerGuid,'A',distance,0,0),(a,_)=>new NativeAudioEmitterFrame(a,'B',0,0,0))};
   double peak=0;var ids=new HashSet<string>();for(long at=0;at<96000;at+=4096){var block=loaded.EvaluateBlock(plan,at,(int)Math.Min(4096,96000-at));foreach(var id in block.ContributingEventIds)ids.Add(id);peak=Math.Max(peak,block.PeakAmplitude);}
   return(peak,ids.Count(i=>i.StartsWith("weapon-first-",StringComparison.Ordinal)),ids.Count(i=>i.StartsWith("weapon-third-",StringComparison.Ordinal)));
  }
  var d=AudioMix.Default;var owner=Mix(guid,0,d);var slow=Mix(guid,0,d.ForSpeed(.25));var realtime=Mix(guid,0,d.ForSpeed(1));var near=Mix(guid+1,500,d);var far=Mix(guid+1,20000,d);var off=Mix(guid,0,d with{Weapons=new(false,1)});var half=Mix(guid+1,500,d with{Weapons=new(true,.5),Agents=new(false,1),Abilities=new(false,1)});var full=Mix(guid+1,500,d with{Agents=new(false,1),Abilities=new(false,1)});
  var checks=new Dictionary<string,bool>
  {
   ["shots_have_events"]=shots>1000&&loaded.FamilyCount(AudioFamily.Weapons)>=shots,
   ["voices_kept"]=loaded.FamilyCount(AudioFamily.Agents)+loaded.FamilyCount(AudioFamily.Abilities)>1000&&loaded.FamilyCount(AudioFamily.Abilities)>0,
   ["shooter_hears_first_person_only"]=owner.First>0&&owner.Third==0&&owner.Peak>0,
   ["others_hear_third_person_only"]=near.Third>0&&near.First==0&&near.Peak>0,
   ["far_listener_hears_no_guns"]=far.Third==0&&far.First==0,
   ["weapons_off_silences_guns"]=off.First==0&&off.Third==0,
   ["volume_scales"]=Math.Abs(half.Peak-full.Peak*.5)<=full.Peak*.01&&full.Peak>0,
   ["slow_motion_silences_guns"]=slow.First==0&&slow.Third==0&&d.ForSpeed(.5).Gain(AudioFamily.Agents)==d.Gain(AudioFamily.Agents)&&d.ForSpeed(.5).Gain(AudioFamily.Abilities)==d.Gain(AudioFamily.Abilities),
   ["real_time_keeps_guns"]=d.ForSpeed(1)==d&&d.ForSpeed(2)==d&&realtime.First==owner.First&&Math.Abs(realtime.Peak-owner.Peak)<=owner.Peak*1e-9
  };
  File.WriteAllText(report,JsonSerializer.Serialize(new{Passed=checks.Values.All(v=>v),Checks=checks,ComponentRowsBefore=before,Shots=shots,Weapons=loaded.FamilyCount(AudioFamily.Weapons),Agents=loaded.FamilyCount(AudioFamily.Agents),Abilities=loaded.FamilyCount(AudioFamily.Abilities),OwnerPeak=owner.Peak,NearPeak=near.Peak},new JsonSerializerOptions{WriteIndented=true}));
  if(!checks.Values.All(v=>v))throw new InvalidDataException("Weapon audio checks failed.");
 }
}
