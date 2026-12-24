using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace ValorantMvm;

// Voice lines, the announcer, the planted spike and kills with made-up times, names and tones.
public static class SceneSoundVerification
{
 const string Sha="0000000000000000000000000000000000000000000000000000000000000001",Hello="Play_VO_Made_Hello",Cast="Play_VO_Made_AbilityQ",Attack="Play_VO_Announcer_Made_Attack",Defend="Play_VO_Announcer_Made_Defend",Shiny="/Game/Equippables/Guns/Made/Shiny/Levels/ShinyLv4",Dull="/Game/Equippables/Guns/Made/Dull/Levels/DullLv1";
 public static IReadOnlyList<string> Run()
 {
  var passed=new List<string>();void Check(bool ok,string name){if(!ok)throw new InvalidDataException(name);passed.Add(name);}
  var root=Directory.CreateTempSubdirectory("valorant-director-scene-").FullName;
  try
  {
   var folder=Path.Combine(root,"bank");Directory.CreateDirectory(folder);foreach(var name in new[]{"a.wav","b.wav"})GunSoundVerification.Wave(Path.Combine(folder,name),[..Enumerable.Range(0,4800).Select(i=>(float)(.5*Math.Cos(i*.03)))]);
   object Both(string clip)=>new{first=new[]{clip},third=new[]{clip}};object Own(string clip,double gain)=>new{first=new[]{clip},third=Array.Empty<string>(),gain};
   File.WriteAllText(Path.Combine(folder,"catalog.json"),JsonSerializer.Serialize(new{schema="mvm-weapon-audio/1",
    weapons=new{Alpha=new{weapon_class="/Game/Equippables/Guns/Made/Alpha.Alpha_C",first=new[]{"a.wav"},skins=new Dictionary<string,object>{[Dull]=new{plain=new[]{"kill"}}}}},
    lines=new Dictionary<string,object>{[Hello]=Both("a.wav"),[Cast]=new{first=new[]{"a.wav"},third=new[]{"b.wav"}},[Attack]=Both("a.wav"),[Defend]=Both("b.wav")},lacking=new Dictionary<string,string>{["Play_VO_Made_Gone"]="No bank."},unfound=new Dictionary<string,string>{["spike charge"]="Not found."},
    kills=new Dictionary<string,object>{["plain"]=new Dictionary<string,object>{["0"]=Own("a.wav",.5)},[Shiny]=new Dictionary<string,object>{["1"]=Own("b.wav",.25),["2"]=Own("b.wav",1)}},
    spike=new{beep=Both("a.wav"),charge=new Dictionary<string,object>{["1"]=new{third=new[]{"b.wav"},after_ms=25_000},["2"]=new{third=new[]{"b.wav"},after_ms=35_000}}}}));
   NativeReplayAudioSession New()=>NativeReplayAudioSession.ForShots(Sha,"made-up",120_000);
   (string[] Ids,double Peak) Mix(NativeReplayAudioSession s,long ms,int? who,char team,double x=0,AudioMix? mix=null)
   {
    var block=s.EvaluateBlock(new(ms*48,(ms+100)*48,48_000,4800){Listener=new("check",_=>new NativeAudioListenerFrame(who,team,x,0,0),(a,_)=>new NativeAudioEmitterFrame(a,a==9?'B':'A',0,0,0)),Mix=mix},0,4800);return([..block.ContributingEventIds],block.PeakAmplitude);
   }
   string Layer(string name,string sha,object[] lines,params object[] beeps){var path=Path.Combine(root,name);File.WriteAllText(path,JsonSerializer.Serialize(new{schema=NativeReplayAudioSession.VoiceSchema,source_replay_sha256=sha,lines,beeps}));return path;}
   PackLayer Pin(string path)=>new(path,Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path))),default);
   object Line(long time_ms,string @event,int? player,string? announcer=null,bool self=true,bool allies=true,bool enemies=true,double? range_cm=null,long delay_ms=0)=>new{time_ms,@event,player,announcer,self,allies,enemies,range_cm,delay_ms};
   bool Refused(Action work){try{work();return false;}catch(InvalidDataException){return true;}}
   // Voice lines: players 0 and 1 are characters 7 and 8 of side A; 9 is on side B.
   var layer=Pin(Layer("voice.json",Sha,[Line(1000,Hello,0),Line(2000,Hello,0,enemies:false,delay_ms:500),Line(4000,Hello,0,self:false,allies:false,range_cm:1000),Line(5000,Cast,1,enemies:false),Line(6000,Attack,null,"attackers"),Line(6000,Defend,null,"defenders"),Line(62_000,Attack,null,"attackers"),Line(7000,"Play_VO_Made_Gone",0),Line(7100,"Play_VO_Made_New",0),Line(8000,Hello,null,"all")]));
   (long,char)[] rounds=[(0,'A'),(60_000,'B')];var said=New();var cover=said.AddVoiceLines(folder,layer,[7,8],rounds);
   Check(cover is [{Total:6,Sounded:4},{Total:4,Sounded:4}],"Voice lines and the announcer are counted apart, also those without a sound");
   Check(said.UnheardLines.Count==2&&said.UnheardLines.Any(u=>u.Line=="Play_VO_Made_Gone"&&u.Reason=="No bank.")&&said.UnheardLines.Any(u=>u.Line=="Play_VO_Made_New"&&u.Reason==NativeReplayAudioSession.OldSet),"A line without a sound has its reason");
   Check(Mix(said,1000,7,'A').Ids.Length==1&&Mix(said,1000,9,'B').Ids.Length==1&&Mix(said,1000,null,'?').Ids.Length==1,"A line for everybody is heard once by everybody");
   Check(Mix(said,2000,7,'A').Ids.Length==0&&Mix(said,2500,7,'A').Ids.Length==1&&Mix(said,2500,8,'A').Ids.Length==1&&Mix(said,2500,9,'B').Ids.Length==0&&Mix(said,2500,null,'?').Ids.Length==0,"A line for the own side begins after its recorded delay and no enemy hears it");
   Check(Mix(said,4000,9,'B',500).Peak>0&&Mix(said,4000,9,'B',1100).Ids.Length==0&&Mix(said,4000,8,'A',500).Ids.Length==0,"A line with a recorded reach is heard by near enemies only");
   Check(Mix(said,5000,8,'A').Ids is ["voice-000004-first"]&&Mix(said,5000,7,'A').Ids is ["voice-000004-third"]&&said.FamilyCount(AudioFamily.Abilities)==2,"A line that sounds different to its speaker has two sides, and a line about an ability belongs to those");
   Check(Mix(said,6000,7,'A').Ids is ["voice-000005"]&&Mix(said,6000,9,'B').Ids is ["voice-000006"]&&Mix(said,6000,null,'?').Ids is ["voice-000005"],"The announcer speaks for the side of the watched player, and as the attackers' without one");
   Check(Mix(said,62_000,7,'A').Ids.Length==0&&Mix(said,62_000,9,'B').Ids is ["voice-000007"]&&Mix(said,8000,9,'B').Ids.Length==1,"After the sides change so does the announcer");
   var mute=AudioMix.Default.With(AudioFamily.Announcer,new(false));Check(Mix(said,6000,7,'A',0,mute).Ids.Length==0&&Mix(said,1000,7,'A',0,mute).Ids.Length==1&&Mix(said,6000,7,'A',0,AudioMix.Default.With(AudioFamily.Agents,new(false))).Ids.Length==1&&AudioMix.Default.ForSpeed(.5).Gain(AudioFamily.Announcer)==AudioMix.DefaultAnnouncer,"The announcer has a switch of its own");
   var quiet=JsonSerializer.Deserialize<AudioMix>("""{"Weapons":{"Enabled":true,"Strength":1},"Agents":{"Enabled":false,"Strength":0.5},"Abilities":{"Enabled":true,"Strength":0.7}}""")!;Check(quiet.Gain(AudioFamily.Announcer)==0&&quiet.With(AudioFamily.Announcer,new()).Gain(AudioFamily.Announcer)==1,"In a project from before it the announcer is silent when the agents are");
   Check(Refused(()=>New().AddVoiceLines(folder,Pin(Layer("other.json",new string('2',64),[Line(1,Hello,0)])),[7],rounds))&&Refused(()=>New().AddVoiceLines(folder,Pin(Layer("who.json",Sha,[Line(1,Hello,3)])),[7],rounds))&&Refused(()=>New().AddVoiceLines(folder,new(layer.Path,new string('0',64),default),[7],rounds)),"Voice lines of another replay or player, or a changed file, are refused");
   // Kills.
   var kills=New();var shots=new[]{("/Game/Equippables/Guns/Made/Alpha.Alpha_C",(string?)Shiny)};var hit=kills.AddKillSounds(folder,[new(1000,7,1,"Alpha",shots),new(2000,7,3,"Alpha",shots),new(3000,7,1,"Alpha",[("/Game/Equippables/Guns/Made/Alpha.Alpha_C",Dull)]),new(4000,7,1,"Alpha",[("/Game/Equippables/Guns/Made/Alpha.Alpha_C","/Game/Other/Level")]),new(5000,7,2,"Ability",shots)]);
   Check(hit is [{Total:5,Sounded:5,Borrowed:1}]&&kills.FamilyCount(AudioFamily.Weapons)==5,"Every kill has a sound, and only a skin that was not prepared borrows the plain one");
   double one=Mix(kills,1000,7,'A').Peak,third=Mix(kills,2000,7,'A').Peak,usual=Mix(kills,3000,7,'A').Peak;Check(Math.Abs(third-one*4)<1e-3&&Math.Abs(usual-one*2)<1e-3&&Math.Abs(Mix(kills,5000,7,'A').Peak-usual)<1e-6,"The skin's sound follows the number of kills in the round, and a kill without the gun has the usual sound");
   Check(Mix(kills,1000,8,'A').Ids.Length==0&&Mix(kills,1000,null,'?').Ids.Length==0,"Only the killer hears it");
   Check(kills.NotFound.Single()==("spike charge","Not found."),"What was not found in the game is passed on");
   // The spike: its own clock, then a recorded beat.
   var usualBeat=NativeReplayAudioSession.Beeps(new(1000,46_000,default,[])).ToArray();
   Check(usualBeat.Length==25+20+20+27+10&&usualBeat[0]==1000&&usualBeat[1]==2000&&usualBeat[25]==26_000&&usualBeat[26]==26_500&&usualBeat[^1]<46_000,"Without a recorded beat the spike follows its own clock");
   Check(NativeReplayAudioSession.Beeps(new(1000,9000,default,[(3000,1),(4000,5)])).SequenceEqual(new long[]{1000,2000,3000,3500}),"Recorded changes set the beat, and a stopped spike is silent");
   var planted=New();var ticks=planted.AddSpikeSounds(folder,[new(1000,31_000,(4000,0,0),[])]);
   Check(ticks is [{Total:35,Sounded:35}]&&Mix(planted,1000,9,'B',4000).Peak is var close&&close>Mix(planted,1000,9,'B',0).Peak&&Mix(planted,1000,9,'B',0).Peak>0&&Mix(planted,1000,9,'B',-2200).Peak==0,"The beeps come from the place of the spike and end with it");
   Check(Mix(planted,26_000,null,'?',4000).Ids is ["spike-0001-beep-000026","spike-0001-charge-1"]&&planted.PlayableEventCount==36,"The charge sounds at its own time, and not after a defuse");
   var spike=SpikeData.Read(System.Text.Encoding.UTF8.GetBytes("""{"schema":"mvm-spike-1","plants":[{"player":0,"start_ms":1000,"end_ms":5000,"completed":true,"x":1,"y":2,"z":3}],"defuses":[{"player":1,"start_ms":10000,"end_ms":17000,"completed":true}]}"""),null,null,120_000,2,[0,60_000]);
   Check(NativeReplayAudioSession.SpikeBeats(spike,[(4900,0),(12_000,1),(17_500,5)]) is [{StartMs:5000,EndMs:17_000,At:(1,-2,3),Changes.Count:2}],"A planted spike beats until it is defused, with the changes recorded for it");
   Check(NativeReplayAudioSession.BeatChanges(Pin(Layer("beat.json",Sha,[],new{time_ms=9,state=1},new{time_ms=5,state=0},new{time_ms=6,state=8})),Sha).SequenceEqual(new (long,int)[]{(5,0),(9,1)})&&NativeReplayAudioSession.BeatChanges(null,Sha).Count==0,"The recorded beat is read in order");
   // The kinds stand beside each other, and a second call replaces only its own.
   said.AddKillSounds(folder,[new(1000,7,1,"Alpha",shots)]);said.AddSpikeSounds(folder,[new(1000,3000,default,[])]);var before=said.PlayableEventCount;said.AddKillSounds(folder,[new(1000,7,1,"Alpha",shots)]);said.AddVoiceLines(folder,layer,[7,8],rounds);
   Check(said.PlayableEventCount==before&&said.VoiceEventCount==5&&said.FamilyCount(AudioFamily.Announcer)==4,"Adding one kind again leaves the others");
   Check(MatchGaps.ForOtherSounds(true,true,said.UnheardLines,said.NotFound).ToArray() is [{Mark:GapMark.BestGuess},{Mark:GapMark.Missing,Text:"2 voice lines, spike charge"}]&&MatchGaps.ForOtherSounds(false,false,[],[]).Single() is{Mark:GapMark.Missing,Note:MatchGaps.NoVoices}&&!MatchGaps.ForOtherSounds(true,false,[],[]).Any(),"What has no sound is named");
  }
  finally{Directory.Delete(root,true);}
  return passed;
 }
}
