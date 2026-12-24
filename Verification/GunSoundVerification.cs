using System.Buffers.Binary;
using System.IO;
using System.Text.Json;

namespace ValorantMvm;

// Gun sounds on a replay without voice lines, with made-up shots and tones: who hears which clip, the counts, the bank lookup, sides, and speed.
public static class GunSoundVerification
{
 const string Sha="0000000000000000000000000000000000000000000000000000000000000001";
 public static IReadOnlyList<string> Run()
 {
  var passed=new List<string>();void Check(bool ok,string name){if(!ok)throw new InvalidDataException(name);passed.Add(name);}
  var root=Directory.CreateTempSubdirectory("valorant-director-guns-").FullName;
  try
  {
   var bank=Bank(Path.Combine(root,"bank"),new{Alpha=new{first=new[]{"a1.wav"},third=new[]{"a3.wav"}},Beta=new{first=new[]{"b1.wav"},third=new[]{"b3.wav"},gain=.5},Unused=new{first=new[]{"gone.wav"}}},"a1.wav","a3.wav","b1.wav","b3.wav");
   var fire=Fire(root,"three",(1000,7,"Alpha",""),(2000,9,"Beta",""),(3000,7,"Gamma",""));
   var session=NativeReplayAudioSession.ForShots(Sha,"made-up",10_000);var none=session.PlayableEventCount;var guns=session.AddWeaponShots(bank,fire);
   Check(none==0&&session.DurationFrames==480_000&&!session.CaptureComplete&&session.CapturedEventCount==0,"A replay without voice lines still has a sound session of the match length");
   Check(guns is {Shots:3,Sounded:2,Missing:[("Gamma",1)]}&&guns.ToString()=="Gun sounds: 2 of 3 shots. No sound for Gamma (1)","The count is honest and names the gun without a sound");
   Check(new GunSoundCoverage(1284,1284,0,[]).ToString()=="Gun sounds: 1,284 of 1,284 shots","Every shot with a sound reads as one short line");
   // A skin's own shot is found by the class path of its fire effect. Without it the plain gun is heard, and that is said.
   const string skin="/Game/Equippables/Guns/Made/Alpha/Shiny/";var skins=Path.Combine(root,"skins");Directory.CreateDirectory(skins);foreach(var name in new[]{"a1.wav","s1.wav"})File.Copy(Path.Combine(bank,"a1.wav"),Path.Combine(skins,name));
   File.WriteAllText(Path.Combine(skins,"catalog.json"),JsonSerializer.Serialize(new{schema="mvm-weapon-audio/1",weapons=new{Alpha=new{first=new[]{"a1.wav"},modes=new Dictionary<string,object>{[skin+"FXC_Shiny_Fire"]=new{first=new[]{"s1.wav"},gain=.25}}}}}));
   var worn=Path.Combine(root,"worn.json");File.WriteAllText(worn,JsonSerializer.Serialize(new{events=new[]{"FXC_Shiny_Fire.FXC_Shiny_Fire_C","FXC_Other_Fire.FXC_Other_Fire_C"}.Select((f,i)=>new{t_ms=1000+i*3000,shooter_guid=7,weapon="Alpha",fire_mode="",effect_class=skin+f}).ToArray()}));
   var dressed=NativeReplayAudioSession.ForShots(Sha,"made-up",10_000);var heard=dressed.AddWeaponShots(skins,worn);
   Check(heard is {Shots:2,Sounded:2,Borrowed:1}&&heard.ToString()=="Gun sounds: 2 of 2 shots. 1 of skins with the plain gun's sound","A skin shot without its own sound is counted as the plain gun's");
   Check(Math.Abs(Mix(dressed,1000,7,0,0).Peak*4-Mix(dressed,4000,7,0,0).Peak)<.01,"A skin shot is heard with the skin's own clip");
   Check(!NativeReplayAudioSession.IsSkinShot("/Game/Equippables/Guns/Made/Alpha/FXC_Alpha_Fire.FXC_Alpha_Fire_C")&&!NativeReplayAudioSession.IsSkinShot("/Game/Equippables/Guns/Made/Alpha/S0/FXC_Alpha_Fire")&&!NativeReplayAudioSession.IsSkinShot(""),"The plain gun's own effects are not a skin");
   // Hits: the shooter hears one sound a shot, the one of the head when any pellet hit it, and nobody else does.
   File.WriteAllText(Path.Combine(skins,"catalog.json"),"{\"schema\":\"mvm-weapon-audio/1\",\"weapons\":{\"Other\":{\"first\":[\"a1.wav\"]}},\"hits\":{\"body\":{\"first\":[\"a1.wav\"]},\"headshot\":{\"first\":[\"s1.wav\"],\"gain\":0.25}}}");
   File.WriteAllText(worn,"{\"events\":[{\"t_ms\":1000,\"shooter_guid\":7,\"weapon\":\"Alpha\",\"impacts\":[{\"regional\":\"normal\"},{\"regional\":\"legshot\"}]},{\"t_ms\":4000,\"shooter_guid\":7,\"weapon\":\"Alpha\",\"impacts\":[{\"regional\":\"normal\"},{\"regional\":\"headshot\"}]},{\"t_ms\":7000,\"shooter_guid\":7,\"weapon\":\"Alpha\",\"impacts\":[]}]}");
   var struck=NativeReplayAudioSession.ForShots(Sha,"made-up",10_000);var hits=struck.AddWeaponShots(skins,worn);
   Check(hits is {Shots:3,Hits:2,HitsSounded:2}&&struck.PlayableEventCount==2&&hits.ToString()=="Gun sounds: 0 of 3 shots. No sound for Alpha (3). Hits: 2 of 2","Each shot that hit somebody is counted once");
   Check(Math.Abs(Mix(struck,4000,7,0,0).Peak*4-Mix(struck,1000,7,0,0).Peak)<.01&&Mix(struck,1000,9,0,0).Ids.Length==0,"The shooter hears a hit or a headshot, and the player who was hit hears neither");
   var own=Mix(session,1000,7,0,0);var other=Mix(session,1000,9,500,0);var far=Mix(session,1000,9,9000,0);
   Check(own.Ids is ["weapon-first-1"]&&own.Peak>.1,"The shooter hears the first-person clip only");
   Check(other.Ids is ["weapon-third-1"]&&other.Peak>0&&other.Peak<own.Peak,"Another player hears the third-person clip only, and quieter");
   Check(far.Ids.Length==0&&far.Peak==0,"A listener far away hears nothing");
   Check(own.Onset==0&&Mix(session,900,7,0,0).Onset==4800,"The sound starts at the time of the shot");
   Check(Math.Abs(Mix(session,2000,9,0,0).Peak-own.Peak*.5)<.01,"The gun's own level is used");
   // The camera looks along +Y at yaw 0; its right is +X. The shooter stands at the origin.
   var right=Mix(session,1000,9,-800,0,0);var left=Mix(session,1000,9,800,0,0);var ahead=Mix(session,1000,9,0,-800,0);var turned=Mix(session,1000,9,-800,0,180);
   Check(right.Right>right.Left*1.5&&left.Left>left.Right*1.5,"A shot on the right is louder on the right, and the other way round");
   Check(Math.Abs(ahead.Left-ahead.Right)<1e-6&&turned.Left>turned.Right*1.5,"A shot straight ahead is even, and turning around swaps the sides");
   Check(Math.Abs(ahead.Left-Mix(session,1000,9,0,-800).Left)<1e-6,"Sides do not change the loudness of a shot straight ahead");
   // Modes and bursts.
   var modes=Bank(Path.Combine(root,"modes"),new{Alpha=new{first=new[]{"m.wav"},modes=new{alternate=new{first=new[]{"n.wav"},burst=true},Skin_C=new{first=new[]{"s.wav"}}}}},"m.wav","n.wav","s.wav");
   var m=NativeReplayAudioSession.ForShots(Sha,"made-up",10_000);var burst=m.AddWeaponShots(modes,Fire(root,"modes",(1000,7,"Alpha","alternate"),(1060,7,"Alpha","alternate"),(1130,7,"Alpha","alternate"),(3000,7,"Alpha","primary"),(5000,7,"Alpha","alternate")));
   Check(burst is {Shots:5,Sounded:5}&&m.PlayableEventCount==3,"A clip that holds a whole burst plays once per burst, and an unknown mode uses the normal clip");
   // Broken banks: a message, never an error.
   GunSoundBank.Sounds Load(string? folder,Func<NativeReplayAudioSession>? voices=null,string? shots=null)=>GunSoundBank.Load(voices,Sha,"made-up",10_000,shots??fire,()=>folder);
   Check(Load(null) is {Session:null,GunText:GunSoundBank.NotPrepared},"Nothing prepared gives one plain sentence");
   var broken=0;foreach(var text in new[]{"","{","[]","{}","{\"schema\":\"mvm-weapon-audio/1\"}","{\"schema\":\"other\",\"weapons\":{}}","{\"schema\":\"mvm-weapon-audio/1\",\"weapons\":[]}"})
   {var folder=Directory.CreateDirectory(Path.Combine(root,"broken-"+broken++)).FullName;File.WriteAllText(Path.Combine(folder,"catalog.json"),text);var s=Load(folder);Check(s.Session is null&&s.GunText!.StartsWith("Gun sounds could not be used: ",StringComparison.Ordinal)&&!GunSoundBank.Usable(folder),"A broken list gives a message: "+(text.Length==0?"empty":text));}
   var damaged=Bank(Path.Combine(root,"damaged"),new{Alpha=new{first=new[]{"cut.wav"}},Beta=new{first=new[]{"../bank/b1.wav"}}},"cut.wav");File.WriteAllBytes(Path.Combine(damaged,"cut.wav"),new byte[60]);
   Check(Load(damaged) is {Session:null,Guns:{Sounded:0,Missing.Count:3}},"A damaged clip and one outside the folder leave their guns silent and named");
   Check(Load(bank,()=>throw new InvalidDataException("voices")) is {Session.PlayableEventCount:4,VoiceProblem:"voices",Guns.Sounded:2},"Guns stay when the voice lines fail");
   var kept=NativeReplayAudioSession.ForShots(Sha,"made-up",10_000);kept.AddWeaponShots(bank,fire);Check(Load(damaged,()=>kept) is {Session.PlayableEventCount:4},"What was loaded before stays when the guns fail");
   Check(Load(bank,null,Path.Combine(root,"no-such.json")) is {Session:null,GunText:null},"A replay without recorded shots says nothing about guns");
   // Lookup.
   var packs=Path.Combine(root,"packs");var app=Path.Combine(root,"app");Check(GunSoundBank.Find([packs],app) is null,"No bank anywhere");
   var beside=Bank(Path.Combine(app,GunSoundBank.AppFolder),new{Alpha=new{first=new[]{"a.wav"}}},"a.wav");Check(GunSoundBank.Find([packs],app)==beside,"The folder beside the app is the last place");
   string Set(string at,int hour,bool ok=true){var folder=Bank(Path.GetFullPath(Path.Combine(packs,at)),new{Alpha=new{first=new[]{"a.wav"}}},"a.wav");if(!ok)File.WriteAllText(Path.Combine(folder,"catalog.json"),"{");File.SetLastWriteTimeUtc(Path.Combine(folder,"catalog.json"),new DateTime(2026,1,1,hour,0,0,DateTimeKind.Utc));return folder;}
   var first=Set("audio/generated-1",1);var inside=Set("characters/generated-9/sounds",2);Check(GunSoundBank.Find([packs],app)==inside,"The newest prepared set is used, wherever it was made");
   Set("audio/generated-3",3,false);Set("audio/unfinished",4);Check(GunSoundBank.Find([packs],app)==inside,"A set with a broken list or another name is passed over");
   Directory.Delete(Path.GetDirectoryName(inside)!,true);Check(GunSoundBank.Find([packs],app)==first,"The next older one takes its place");
   var second=NativeReplayAudioSession.ForShots(Sha,"made-up",10_000);second.AddWeaponShots(modes,fire);Check(second.WeaponBankSha256!=session.WeaponBankSha256&&second.ManifestSha256==session.ManifestSha256,"Another bank is another sound identity");
   // Many shots: the same samples as a plain loop over all of them, and no failure when too many sound at once.
   var clock=System.Diagnostics.Stopwatch.StartNew();var many=NativeReplayAudioSession.ForShots(Sha,"made-up",2_000_000);many.AddWeaponShots(bank,Fire(root,"many",[..Enumerable.Range(0,20_000).Select(i=>(i*97L%1_900_000,7,"Alpha",""))]));
   var tone=Tone("a1.wav");for(var at=0;at<3;at++)
   {
    var from=400_000L+at*333;var block=many.EvaluateBlock(new((from)*48,(from+100)*48,48_000,4800){Listener=Listen(7,0,0,double.NaN)},0,4096).InterleavedStereo;var plain=new double[4096];
    foreach(var i in Enumerable.Range(0,20_000).OrderBy(i=>"weapon-first-"+(i+1),StringComparer.Ordinal)){var start=i*97L%1_900_000*48;for(var n=0;n<4096;n++){var f=from*48+n-start;if(f>=0&&f<tone.Length)plain[n]+=tone[f];}}
    for(var n=0;n<4096;n++)if(Math.Abs(plain[n]-block[n*2])>1e-9)throw new InvalidDataException("Fast lookup differs from the plain loop.");
   }
   passed.Add("20,000 shots give the same samples as a plain loop");
   var crowd=NativeReplayAudioSession.ForShots(Sha,"made-up",10_000);crowd.AddWeaponShots(bank,Fire(root,"crowd",[..Enumerable.Range(0,200).Select(i=>(1000L,7,"Alpha",""))]));
   var full=crowd.EvaluateBlock(new(48_000,48_000*3,48_000,96_000){Listener=Listen(7,0,0,double.NaN)},0,NativeReplayAudioSession.MaxBlockFrames);
   Check(full.ContributingEventIds.Count==64&&full.Diagnostics.Count(d=>d.Code=="quietest_sound_skipped_at_mix_limit")==136,"Too many sounds at once keep the loudest and never stop the mix");
   Check(clock.Elapsed.TotalSeconds<20,"Many shots stay quick");
  }
  finally{Directory.Delete(root,true);}
  return passed;
 }
 static NativeAudioListenerContext Listen(int who,double x,double y,double yaw)=>new("check",_=>new NativeAudioListenerFrame(who,'A',x,y,0,yaw),(a,_)=>new NativeAudioEmitterFrame(a,'B',0,0,0));
 static (string[] Ids,double Peak,double Left,double Right,int Onset) Mix(NativeReplayAudioSession session,long ms,int who,double x,double y,double yaw=double.NaN)
 {
  var block=session.EvaluateBlock(new(ms*48,(ms+500)*48,48_000,24_000){Listener=Listen(who,x,y,yaw)},0,24_000);double l=0,r=0;var onset=-1;
  for(var i=0;i<24_000;i++){l=Math.Max(l,Math.Abs(block.InterleavedStereo[i*2]));r=Math.Max(r,Math.Abs(block.InterleavedStereo[i*2+1]));if(onset<0&&l+r>0)onset=i;}return([..block.ContributingEventIds],block.PeakAmplitude,l,r,onset);
 }
 internal static float[] Tone(string name){var hz=200+name.Sum(c=>c)%400;return [..Enumerable.Range(0,4800).Select(i=>(float)(.5*Math.Cos(i*2*Math.PI*hz/48_000)*(1-i/4800d)))];}
 internal static string Bank(string folder,object weapons,params string[] clips)
 {
  Directory.CreateDirectory(folder);File.WriteAllText(Path.Combine(folder,"catalog.json"),JsonSerializer.Serialize(new{schema="mvm-weapon-audio/1",sample_rate=48_000,weapons}));foreach(var clip in clips)Wave(Path.Combine(folder,clip),Tone(clip));return folder;
 }
 internal static void Wave(string path,float[] samples)
 {
  var bytes=new byte[44+samples.Length*4];"RIFF"u8.CopyTo(bytes);BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4),bytes.Length-8);"WAVEfmt "u8.CopyTo(bytes.AsSpan(8));BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(16),16);BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(20),3);BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(22),1);
  BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(24),48_000);BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(28),192_000);BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(32),4);BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(34),32);"data"u8.CopyTo(bytes.AsSpan(36));BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(40),samples.Length*4);
  for(var i=0;i<samples.Length;i++)BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(44+i*4),samples[i]);File.WriteAllBytes(path,bytes);
 }
 static string Fire(string root,string name,params (long Ms,int Who,string Gun,string Mode)[] shots)
 {
  var path=Path.Combine(root,name+".json");File.WriteAllText(path,JsonSerializer.Serialize(new{schema="mvm-gunfire-1",events=shots.Select(s=>new{t_ms=s.Ms,shooter_guid=s.Who,weapon=s.Gun,fire_mode=s.Mode})}));return path;
 }
}
