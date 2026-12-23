using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace ValorantMvm;

// Reloads, drawn guns and footsteps with made-up times and tones, and what an older project's sound levels mean for them.
public static class ActionSoundVerification
{
 const string Sha="0000000000000000000000000000000000000000000000000000000000000001",Gun="/Game/Equippables/Guns/Made/Alpha.Alpha_C";
 public static IReadOnlyList<string> Run()
 {
  var passed=new List<string>();void Check(bool ok,string name){if(!ok)throw new InvalidDataException(name);passed.Add(name);}
  var root=Directory.CreateTempSubdirectory("valorant-director-actions-").FullName;
  try
  {
   var folder=Path.Combine(root,"bank");Directory.CreateDirectory(folder);foreach(var name in new[]{"fire.wav","r1.wav","r3.wav","e1.wav","s1.wav","s3.wav","m3.wav","j3.wav"})GunSoundVerification.Wave(Path.Combine(folder,name),[..Enumerable.Range(0,48_000).Select(i=>(float)(.5*Math.Cos(i*.03)))]);
   File.WriteAllText(Path.Combine(folder,"catalog.json"),"""
   {"schema":"mvm-weapon-audio/1","weapons":{"Alpha":{"weapon_class":"/Game/Equippables/Guns/Made/Alpha.Alpha_C","first":["fire.wav"],"reload":{"first":["r1.wav"],"third":["r3.wav"]},"equip":{"first":["e1.wav"]}}},
    "movement":{"footstep":{"first":["s1.wav"],"third":["s3.wav"],"surfaces":{"6":{"third":["m3.wav"],"gain":0.5}},"agents":{"Other":{"third":["s3.wav"],"gain":0.25}}},"jump_land":{"third":["j3.wav"]}}}
   """);
   NativeReplayAudioSession New()=>NativeReplayAudioSession.ForShots(Sha,"made-up",20_000);
   (string[] Ids,double Peak,int Last) Mix(NativeReplayAudioSession s,long ms,int who,double x,AudioMix? mix=null)
   {
    var block=s.EvaluateBlock(new(ms*48,(ms+1300)*48,48_000,62_400){Listener=new("check",_=>new NativeAudioListenerFrame(who,'A',x,0,0),(a,_)=>new NativeAudioEmitterFrame(a,'B',0,0,0)),Mix=mix},0,62_400);
    var last=-1;for(var i=0;i<62_400;i++)if(block.InterleavedStereo[i*2]!=0)last=i;return([..block.ContributingEventIds],block.PeakAmplitude,last);
   }
   // Reloads and drawn guns.
   var session=New();var done=session.AddGunActions(folder,[new(1000,3000,7,Gun,true),new(6000,6100,7,Gun.ToLowerInvariant(),true),new(8000,12_000,7,Gun,false),new(9000,9500,7,"/Game/Equippables/Guns/Made/Other.Other_C",true)]);
   Check(done is [{Total:3,Sounded:2},{Total:1,Sounded:1}]&&done[0].ToString()=="Reloads: 2 of 3","Reloads and drawn guns are counted, also those without a sound");
   var own=Mix(session,1000,7,0);var near=Mix(session,1000,9,300);
   Check(own.Ids is ["handling-000001-first"]&&own.Peak>.4&&near.Ids is ["handling-000001-third"]&&near.Peak>0&&near.Peak<own.Peak,"The player hears the first-person reload, another player the quieter third-person one");
   Check(Mix(session,1000,9,2600).Ids.Length==0,"A reload does not carry across the map");
   Check(Mix(session,6000,7,0).Last is >16_000 and <17_000,"The sound of a broken-off reload stops with it");
   Check(Mix(session,8000,7,0).Ids is ["handling-000003-first"]&&Mix(session,8000,9,100).Ids.Length==0,"A side without a clip stays silent");
   // Footsteps.
   string Layer(string name,string sha,params int[][] rows){var path=Path.Combine(root,name);File.WriteAllText(path,JsonSerializer.Serialize(new{schema=NativeReplayAudioSession.StepsSchema,source_replay_sha256=sha,kinds=new[]{"footstep","jump_launch","jump_land"},rows}));return path;}
   PackLayer Pin(string path)=>new(path,Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path))),default);
   var layer=Pin(Layer("steps.json",Sha,[1000,0,0,1,0,0,0],[4000,1,0,6,0,0,0],[7000,1,1,6,0,0,0],[9000,1,2,-1,0,0,0]));var steps=session.AddSteps(folder,layer,[(7,"Made"),(8,"Other")]);
   Check(steps is {Total:4,Sounded:3}&&steps.ToString()=="Footsteps: 3 of 4"&&session.StepsSha256==layer.Sha256,"Footsteps are counted, and a kind without a clip is not called played");
   Check(session.FamilyCount(AudioFamily.Handling)==5&&Mix(session,1000,7,0).Ids.Length==2,"Footsteps are added beside the reloads");
   var plain=Mix(session,1000,9,100).Peak;Check(Mix(session,4000,9,100).Ids is ["step-000002-third"]&&Mix(session,9000,9,100).Ids is ["step-000004-third"]&&plain>0,"The surface picks its own clip, and an unknown one the usual clip");
   Check(Mix(session,4000,9,4000).Peak>0&&Mix(session,4000,9,5100).Ids.Length==0,"Footsteps carry further than a reload, but not across the map");
   var agents=New();agents.AddSteps(folder,Pin(Layer("agents.json",Sha,[1000,0,0,1,0,0,0],[4000,1,0,1,0,0,0])),[(7,"Made"),(8,"Other")]);
   Check(Mix(agents,1000,9,100).Peak is var usual&&Math.Abs(Mix(agents,4000,9,100).Peak-usual/4)<1e-6,"An agent with steps of their own is heard with them, another one with the usual steps");
   bool Refused(Action work){try{work();return false;}catch(InvalidDataException){return true;}}
   Check(Refused(()=>New().AddSteps(folder,Pin(Layer("other.json",new string('2',64),[1,0,0,1,0,0,0])),[(7,"Made")])),"Footsteps of another replay are refused");
   Check(Refused(()=>New().AddSteps(folder,new(layer.Path,new string('0',64),default),[(7,"Made")]))&&Refused(()=>New().AddSteps(folder,Pin(Layer("who.json",Sha,[1,5,0,1,0,0,0])),[(7,"Made")]))&&Refused(()=>New().AddSteps(folder,Pin(Layer("short.json",Sha,[1,0])),[(7,"Made")])),"A changed or damaged list of footsteps is refused in plain words");
   // Each kind stands alone.
   var fire=Path.Combine(root,"fire.json");File.WriteAllText(fire,"""{"events":[{"t_ms":1000,"shooter_guid":7,"weapon":"Alpha","fire_mode":"primary"}]}""");
   var all=GunSoundBank.Load(null,Sha,"made-up",20_000,fire,()=>folder,(s,b)=>s.AddGunActions(b,[new(1000,2000,7,Gun,true)]),(_,_)=>throw new InvalidDataException("The recorded footsteps changed since they were prepared."),(s,b)=>[s.AddSteps(b,layer,[(7,"Made"),(8,"Other")])]);
   Check(all.GunText=="Gun sounds: 1 of 1 shots\nReloads: 1 of 1\nThe recorded footsteps changed since they were prepared.\nFootsteps: 3 of 4"&&all.Session!.PlayableEventCount==1+2+4,"One kind that fails leaves the others and says so");
   // Levels.
   var d=AudioMix.Default;AudioMix Read(string json)=>JsonSerializer.Deserialize<AudioMix>(json)!;
   Check(d.Gain(AudioFamily.Handling)==AudioMix.DefaultHandling&&d.Gain(AudioFamily.Steps)==AudioMix.DefaultSteps&&d.Gain(AudioFamily.Weapons)==1&&d.IsDefault,"New kinds start below the guns");
   var muted=Read("""{"Weapons":{"Enabled":false,"Strength":1},"Agents":{"Enabled":false,"Strength":0.5},"Abilities":{"Enabled":false,"Strength":0.7}}""");
   Check(Enum.GetValues<AudioFamily>().All(f=>muted.Gain(f)==0),"An older project that was muted stays silent");
   var older=Read("""{"Weapons":{"Enabled":true,"Strength":1.2},"Agents":{"Enabled":true,"Strength":0.5},"Abilities":{"Enabled":true,"Strength":0.7}}""");Check(older.Gain(AudioFamily.Weapons)==1.2&&older.Gain(AudioFamily.Steps)==AudioMix.DefaultSteps,"An older project with its own levels gets the usual footsteps");
   var off=d.With(AudioFamily.Weapons,new(false));Check(off.Gain(AudioFamily.Steps)==AudioMix.DefaultSteps&&off.Gain(AudioFamily.Weapons)==0&&off.With(AudioFamily.Weapons,new()).IsDefault,"Muting the guns leaves the footsteps, and undoing it is the default again");
   Check(Read(JsonSerializer.Serialize(d.With(AudioFamily.Steps,new(true,.25)))) is var saved&&saved.Gain(AudioFamily.Steps)==.25&&saved.Gain(AudioFamily.Handling)==AudioMix.DefaultHandling&&!saved.IsDefault&&saved.Key!=d.Key,"The levels are saved with the project");
   var slow=d.ForSpeed(.5);Check(slow.Gain(AudioFamily.Weapons)==0&&slow.Gain(AudioFamily.Handling)==0&&slow.Gain(AudioFamily.Steps)==0&&slow.Gain(AudioFamily.Agents)==d.Gain(AudioFamily.Agents),"Slow motion silences guns and steps, not voices");
   Check(Mix(session,1000,7,0,d.With(AudioFamily.Handling,new(false))).Ids is ["step-000001-first"],"Each slider moves its own sounds");
  }
  finally{Directory.Delete(root,true);}
  return passed;
 }
}
