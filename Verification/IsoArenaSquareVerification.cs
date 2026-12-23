using System.Text.Json;
namespace ValorantMvm;

// --verify-iso-arena-square <new-dir> <replay-manifest>: the grey checker square at a suppressed player's feet inside Iso's Kill Contract
// arena (Haven bd16ef19, shots agent-Wraith/Sequoia-Ability_X). Cause: without realm intervals the recorded-kit dispatcher draws
// FXC_Sequoia_Player_Suppressed's ps_suppressed_3P, whose two enabled emitters have graph-only materials (UntranslatedParticleMaterials);
// the name-ranked translation drew tex_pixelsE_01 as a checker column and the procedural triangle as a white-centred square. Also classifies
// the near-white Omen at 852789 ms as the recorded TeleportToArena dissolve. CPU only, no GPU context or window.
static class IsoArenaSquareVerification
{
 const string Suppression="/Game/Characters/Grenadier/S0/VFX/Ability_X/ps_suppressed_3P";
 internal static int Run(string output)
 {
  output=Path.GetFullPath(output);if(File.Exists(output)||Directory.Exists(output))throw new IOException("Use a new Iso arena square verification output.");
  var checks=new List<object>();void Check(bool ok,string name){checks.Add(new{Name=name,Passed=ok});if(!ok)throw new InvalidDataException(name);}
  var passed=false;string? failure=null;var evidence=new Dictionary<string,object?>();var previous=Environment.GetEnvironmentVariable("MVM_VFX_UNTRANSLATED_ON");
  try
  {
   Environment.SetEnvironmentVariable("MVM_VFX_UNTRANSLATED_ON",null);
   Check(ReplayPacks.Active.ReplaySha256==HavenIsoPresentationVerification.HavenReplaySha256,"Actual Haven replay identity");
   var vfx=NativeVfx.LoadBundled();var data=AbilityData.LoadBundled();var match=MatchData.LoadBundled();
   Check(data.RealmIntervals.Count==0&&NativeVfxScene.IsoUlt(vfx,data,match) is null,"No recorded realm intervals: the dedicated Iso layer stands down and the generic recorded kit owns the X containers");
   var windows=NativeVfxScene.RecordedKitWindows.Where(w=>w.Effect.Path==NativeVfxScene.IsoSuppressed).Select(w=>(w.Effect.Player,w.Effect.TimeMs,w.Effect.StopMs)).ToArray();evidence["SuppressionWindows"]=windows.Select(w=>new{w.Player,w.TimeMs,w.StopMs}).ToArray();
   Check(windows.Contains((5,852419L,(long?)855666))&&windows.Contains((6,852419L,(long?)858166)),"Recorded suppression plays/stops on Omen (5) and Iso (6) for the 852419 ms duel");
   var system=vfx.System(Suppression);Check(system is not null,"ps_suppressed_3P is staged");
   var emitters=system!.Emitters.Select(e=>new{e.Name,e.Kind,e.Material,Untranslated=NativeVfxScene.UntranslatedParticle(e)}).ToArray();evidence["SuppressionEmitters"]=emitters;
   Check(emitters.Length==2&&emitters.Any(e=>e.Name=="Rectangles_V2"&&e.Material!.EndsWith("/3P_SuppressionParticles_MAT",StringComparison.Ordinal))&&emitters.Any(e=>e.Name=="TriangleCore_V2"&&e.Material!.EndsWith("/Suppression_V2_MAT",StringComparison.Ordinal)),"Its enabled emitters are exactly Rectangles_V2 and TriangleCore_V2 with their native materials");
   foreach(var m in NativeVfxScene.UntranslatedParticleMaterials.Keys)
   {
    var md=vfx.MaterialData(m);Check(md is not null,$"{m} is staged");var tex=NativeVfx.Field(md!.Value,"textures");
    Check(tex.ValueKind!=JsonValueKind.Object||tex.EnumerateObject().All(t=>t.Name.StartsWith("__referenced__",StringComparison.Ordinal)),$"{m.Split('/')[^1]}: no instance texture parameter names a role (graph defaults only)");
   }
   Check(emitters.All(e=>e.Untranslated is not null)&&NativeVfxScene.Translatable(system) is null,"Both emitters are omitted with a recorded reason; nothing of ps_suppressed_3P is drawn");
   var affected=vfx.SystemPaths.Where(p=>vfx.System(p) is { } s&&!ReferenceEquals(NativeVfxScene.Translatable(s),s)).OrderBy(p=>p,StringComparer.Ordinal).ToArray();evidence["AffectedSystems"]=affected;
   Check(affected.All(p=>vfx.System(p)!.Emitters.Any(e=>NativeVfxScene.UntranslatedParticle(e) is not null)),"Only systems using a listed material change");
   var shots=new[]{("agent-Wraith-Ability_X",852789L,new CameraPose(-49671.7,1100.0,-49751.8,270,-24.23,0,55)),("agent-Sequoia-Ability_X",858024L,new CameraPose(-49760.5,-982.3,-49751.8,270,-24.23,0,55))};
   var report=new List<object>();
   foreach(var (name,ms,camera) in shots)
   {
    var frame=new ReplayFrame(ms,camera,0,0,false,false,"verify-iso-arena-square",Pov:PovKind.None);
    var notes=new List<string>();var fixedParts=NativeVfxScene.World(frame,notes);var again=NativeVfxScene.World(frame);
    Environment.SetEnvironmentVariable("MVM_VFX_UNTRANSLATED_ON","1");IReadOnlyList<NativeVfxScene.Part> raw;try{raw=NativeVfxScene.World(frame);}finally{Environment.SetEnvironmentVariable("MVM_VFX_UNTRANSLATED_ON",null);}
    static bool Square(NativeVfxScene.Part p)=>p.Source.Contains(Suppression,StringComparison.Ordinal);
    var rawSquare=raw.Where(Square).ToArray();var omitted=notes.Where(n=>n.Contains(NativeVfxScene.IsoSuppressed,StringComparison.Ordinal)&&n.Contains(": omitted (",StringComparison.Ordinal)).ToArray();
    Check(rawSquare.Any(p=>p.Source.EndsWith("/ Rectangles_V2",StringComparison.Ordinal))&&rawSquare.Any(p=>p.Source.EndsWith("/ TriangleCore_V2",StringComparison.Ordinal)),$"{name}: the previous drawing reproduces the reported square (both emitters at the suppressed player)");
    Check(!fixedParts.Any(Square),$"{name}: no ps_suppressed_3P part is drawn");
    Check(omitted.Any(n=>n.Contains("/ Rectangles_V2: omitted",StringComparison.Ordinal))&&omitted.Any(n=>n.Contains("/ TriangleCore_V2: omitted",StringComparison.Ordinal)),$"{name}: frame notes record each omission with its reason");
    var rest=raw.Where(p=>!Square(p)).ToArray();
    Check(rest.Length==fixedParts.Count&&rest.Zip(fixedParts).All(x=>x.First.Source==x.Second.Source&&x.First.Vertices.SequenceEqual(x.Second.Vertices)&&x.First.Alpha==x.Second.Alpha),$"{name}: every other part is unchanged (source, vertices, alpha)");
    Check(again.Count==fixedParts.Count&&again.Zip(fixedParts).All(x=>x.First.Source==x.Second.Source&&x.First.Vertices.SequenceEqual(x.Second.Vertices)),$"{name}: repeat evaluation is identical (pure function of time)");
    report.Add(new{Shot=name,TimeMs=ms,Parts=fixedParts.Count,RawParts=raw.Count,RawSquareParts=rawSquare.Length,Omissions=omitted});
   }
   evidence["Shots"]=report;
   // The white Omen: FXC_Sequoia_X_TeleportToArena one-shot recorded on him at 851927; its DissolveTimeline HexaFade (native keys) wipes the
   // body out by 0.5 s (his recorded arena arrival is 852419, 0.492 s later), holds 0 to 0.85 s and rebuilds it by 1.25 s.
   var tele=vfx.RecordedEffects.FirstOrDefault(r=>r.Player==5&&r.Path==NativeVfxScene.IsoToArena&&r.Kind=="oneshot"&&r.TimeMs>=851000&&r.TimeMs<=852789);
   var arrive=vfx.RecordedEffects.FirstOrDefault(r=>r.Player==5&&r.Path==NativeVfxScene.IsoWhileInArena&&r.TimeMs>=851927);
   Check(tele is {TimeMs:851927,Basis:"recorded"}&&arrive is {TimeMs:852419},"Omen: recorded TeleportToArena one-shot 851927, recorded arena arrival 852419");
   var hexa=NativeVfx.TimelineTrack(vfx.ActorFor(NativeVfxScene.IsoToArena)!,"HexaFade");var at=NativeVfxScene.IsoBodyDissolve(5,852789);var value=NativeVfx.EvalCurve(hexa,.862,double.NaN);
   Check(hexa.Length==6&&Math.Abs(hexa[2].T-.5)<1e-6&&hexa[2].V==0&&Math.Abs(hexa[3].T-.85)<1e-6&&Math.Abs(hexa[^1].T-1.25)<1e-6,"Native HexaFade keys: 0 at 0.5 s and 0.85 s, rebuilt by 1.25 s");
   Check(at is {Container:NativeVfxScene.IsoToArena} d&&Math.Abs(d.Age-.862)<1e-6&&value>0&&value<3,"Omen at 852789 ms: the recorded dissolve is 0.862 s in, re-forming (HexaFade "+value.ToString("0.###",System.Globalization.CultureInfo.InvariantCulture)+")");
   Check(NativeVfxScene.IsoBodyDissolve(5,853200) is null,"Omen's body is restored after the 1.25 s timeline");
   evidence["OmenDissolve"]=new{OneShotMs=tele!.TimeMs,ArrivalMs=arrive!.TimeMs,ShotMs=852789,Age=.862,HexaFade=value,Classification="recorded TeleportToArena dissolve (start inferred at the recorded one-shot; SEQ_X_TP_MI is a parameter translation), not a defect"};
   passed=true;return 0;
  }
  catch(Exception error){failure=error.ToString();throw;}
  finally
  {
   Environment.SetEnvironmentVariable("MVM_VFX_UNTRANSLATED_ON",previous);Directory.CreateDirectory(Path.GetDirectoryName(output)!);
   File.WriteAllText(output,JsonSerializer.Serialize(new{Passed=passed,Checks=checks,Evidence=evidence,Failure=failure,NoGpu=true,Scope="Recorded Haven suppression windows, native material/emitter data and CPU world parts at the two reported shot cameras. Appearance is proven by separate traced stills; the native suppression look itself is not reproduced (omitted)."},new JsonSerializerOptions{WriteIndented=true}));
  }
 }
}
