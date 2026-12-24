using System.IO;
using System.Text.Json;

namespace ValorantMvm;

// Measures the gun and footstep sounds of real prepared replays; it needs data of this PC, so it is not one of the automatic checks.
// MVM_SOUND_MEASURE names a job: {"bank":folder,"packs":[replay-manifest.json,...],"steps":folder with <pack>/movement-sounds.json,"out":new folder}.
// It writes counts per replay, and ten busy seconds of each as heard by one player, with the times of the shots in them.
public static class SoundMeasurement
{
 const int WindowMs=10_000;
 public static IReadOnlyList<string> Run()
 {
  using var job=JsonDocument.Parse(File.ReadAllBytes(Environment.GetEnvironmentVariable("MVM_SOUND_MEASURE")??throw new InvalidOperationException("MVM_SOUND_MEASURE names no job.")));var j=job.RootElement;
  var bank=j.GetProperty("bank").GetString()!;var output=j.GetProperty("out").GetString()!;if(Directory.Exists(output))throw new IOException("The output folder must be new.");Directory.CreateDirectory(output);var said=new List<string>();var rows=new List<object>();
  foreach(var manifest in j.GetProperty("packs").EnumerateArray().Select(p=>p.GetString()!))
  {
   var pack=ReplayPacks.ReadReplay(manifest);var id=Path.GetFileName(Path.GetDirectoryName(manifest))!;var match=MatchData.Load(pack.MatchDirectory,pack);var guids=match.Players.Select(p=>p.CharacterGuid).ToArray();var fire=Path.Combine(pack.MatchDirectory,"gunfire.json");
   var steps=Path.Combine(j.GetProperty("steps").GetString()!,id,"movement-sounds.json");
   var sounds=GunSoundBank.Load(null,pack.ReplaySha256,pack.Build,match.DurationMs,fire,()=>bank,[(s,b)=>pack.WeaponState is { } w?s.AddGunActions(b,NativeReplayAudioSession.GunActions(match,RecordedWeaponState.Load(w,pack),pack.Cosmetics is { } skins?CosmeticData.Load(skins,pack):null)):[],
    (s,b)=>File.Exists(steps)?[s.AddSteps(b,new(steps,Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(steps))),default),[..match.Players.Select(p=>(p.CharacterGuid,p.AgentCodename))])]:[],(s,b)=>s.AddEffectSounds(b,NativeReplayAudioSession.EffectSounds(match,pack)),
    ..NativeReplayAudioSession.Scene(match,pack,()=>pack.WeaponState is { } held?RecordedWeaponState.Load(held,pack):null,()=>pack.Cosmetics is { } dress?CosmeticData.Load(dress,pack):null)]);
   var session=sounds.Session??throw new InvalidDataException(id+": "+sounds.GunText);
   using var shots=JsonDocument.Parse(File.ReadAllBytes(fire));var times=shots.RootElement.GetProperty("events").EnumerateArray().Select(e=>(Ms:e.GetProperty("t_ms").GetInt64(),Guid:e.GetProperty("shooter_guid").ValueKind==JsonValueKind.Number?e.GetProperty("shooter_guid").GetInt32():0,Gun:e.GetProperty("weapon").GetString()??"")).OrderBy(e=>e.Ms).ToArray();
   // The window with the most shots that starts half a second before a shot of a player with a view of their own.
   var best=times.Where(t=>Array.IndexOf(guids,t.Guid) is >=0 and var p&&t.Ms>500&&t.Ms+WindowMs<match.DurationMs&&match.PovCamera(p,t.Ms,103) is not null&&match.PovCamera(p,t.Ms+WindowMs-500,103) is not null).OrderByDescending(t=>times.Count(o=>o.Ms>=t.Ms&&o.Ms<t.Ms+WindowMs-500)).FirstOrDefault();
   object? mix=null;
   if(best.Guid>0)
   {
    var who=Array.IndexOf(guids,best.Guid);var start=best.Ms-500;
    NativeAudioListenerFrame? Listener(double ms)=>match.PovCamera(who,(long)ms,103) is { } c?new(best.Guid,'A',c.X,c.Y,c.Z,c.Yaw):null;
    NativeAudioEmitterFrame? Emitter(int guid,double ms)=>Array.IndexOf(guids,guid) is >=0 and var p&&match.Sample(p,(long)ms) is { } at?new(guid,'B',at.NativeRootCm.X,at.NativeRootCm.Y,at.NativeRootCm.Z):null;
    var made=NativeAudioWaveRenderer.RenderAsync(session,new(start*48,(start+WindowMs)*48,48_000,WindowMs*48L){Listener=new("measure",Listener,Emitter)},Path.Combine(output,id+".wav")).GetAwaiter().GetResult();
    mix=new{Wave=id+".wav",StartMs=start,Peak=made.PeakAmplitude,AudibleSeconds=Math.Round(made.AudibleFrames/48_000d,2),Sounds=made.ContributingEventIds.Count,Shots=times.Where(t=>t.Ms>=start&&t.Ms<start+WindowMs).Select(t=>new{Ms=t.Ms-start,Own=t.Guid==best.Guid,t.Gun}).ToArray()};
   }
   rows.Add(new{Replay=id,Text=sounds.GunText!.Split('\n'),Shots=sounds.Guns!.Shots,Sounded=sounds.Guns.Sounded,sounds.Guns.Unplaced,Missing=sounds.Guns.Missing.Select(m=>new{m.Gun,m.Shots}).ToArray(),Mix=mix});said.Add(id+": "+sounds.GunText.Replace("\n",". "));
  }
  File.WriteAllText(Path.Combine(output,"measure.json"),JsonSerializer.Serialize(rows,new JsonSerializerOptions{WriteIndented=true}));return said;
 }
}
