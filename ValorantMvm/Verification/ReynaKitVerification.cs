using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;
// --verify-reyna <new-dir>: Reyna's recorded ability windows and their presentation, off-screen with the real GPU renderer.
// CPU: Dismiss intervals (recorded) split at the native unequip timer, Empress cast (recorded) and buff window (inferred), Devour to the
// recorded close of the consumed soul orb, the native timers in the bundle, variants, body states, bone attachment frames and the
// owner-effect containers each window runs. GPU: the body/orb/POV checks against everything off, then same-camera before/after
// screenshots (before = MVM_REYNA_KIT_VFX_OFF=1, i.e. without the owner-effect layer) for Dismiss start and end, the Empress-variant
// Dismiss, Empress cast and active, and Devour, in third person and her POV.
static class ReynaKitVerification
{
 // Pixels in a box whose RGB sum is at least 60 higher in `a` than in `b`.
 static int Brighter(byte[] a,byte[] b,int width,int x0,int y0,int w,int h){var n=0;var height=a.Length/4/width;for(var y=Math.Max(0,y0);y<Math.Min(height,y0+h);y++)for(var x=Math.Max(0,x0);x<Math.Min(width,x0+w);x++){var i=(y*width+x)*4;if(a[i]+a[i+1]+a[i+2]-b[i]-b[i+1]-b[i+2]>=60)n++;}return n;}
 // A native-space point to pixel coordinates for a camera (horizontal field of view, as the renderer uses it).
 static (int X,int Y) Project(CameraPose c,Point3D p,int width,int height){var basis=NativeStage.CameraBasis(c);var right=Vector3D.CrossProduct(basis.Forward,basis.Up);right.Normalize();var d=p-new Point3D(c.X,c.Y,c.Z);var z=Vector3D.DotProduct(d,basis.Forward);var t=Math.Tan(c.Fov*Math.PI/360);return((int)(width/2.0*(1+Vector3D.DotProduct(d,right)/(z*t))),(int)(height/2.0-width/2.0*Vector3D.DotProduct(d,basis.Up)/(z*t)));}
 static int Changed(byte[] a,byte[] b){var n=0;for(var i=0;i<Math.Min(a.Length,b.Length);i+=4)if(Math.Abs(a[i]-b[i])+Math.Abs(a[i+1]-b[i+1])+Math.Abs(a[i+2]-b[i+2])>6)n++;return n;}
 static void Save(byte[] bgra,int w,int h,string file){var b=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,bgra,w*4);b.Freeze();var e=new PngBitmapEncoder();e.Frames.Add(BitmapFrame.Create(b));using var s=new FileStream(file,FileMode.CreateNew);e.Save(s);}
 // A free camera at `from` looking at `target` (searches the app's own yaw/pitch convention instead of assuming one).
 internal static CameraPose LookAt(Point3D from,Point3D target,double fov=80)
 {
  var want=target-from;want.Normalize();var best=new CameraPose(from.X,from.Y,from.Z,0,0,0,fov);var bestDot=-2.0;
  for(var yaw=-180;yaw<180;yaw++)for(var pitch=-60;pitch<=60;pitch+=2){var p=new CameraPose(from.X,from.Y,from.Z,yaw,pitch,0,fov);var d=Vector3D.DotProduct(NativeStage.CameraBasis(p).Forward,want);if(d>bestDot){bestDot=d;best=p;}}
  return best;
 }
 static Point3D Native(Point3D ue)=>new(ue.X,-ue.Y,ue.Z);
 public static async Task RunAsync(string root)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Reyna verification output must be new.");if(!NativePlacement.Offscreen)throw new InvalidOperationException("Run with MVM_OFFSCREEN=1.");
  Directory.CreateDirectory(root);var checks=new List<string>();var stats=new Dictionary<string,object>();void Require(bool ok,string label){if(!ok)throw new InvalidOperationException("Failed: "+label);checks.Add(label);}
  var match=MatchData.LoadBundled();var data=AbilityData.LoadBundled();var windows=AgentKitStates.All();var reynas=match.Players.Where(p=>p.AgentCodename==AgentKitStates.Reyna).Select(p=>p.Index).ToArray();
  var dismiss=windows.Where(x=>x.Kind=="dismiss").ToArray();var ends=windows.Where(x=>x.Kind=="dismiss_end").ToArray();var empress=windows.Where(x=>x.Kind=="empress").ToArray();var casts=windows.Where(x=>x.Kind=="empress_cast").ToArray();var devour=windows.Where(x=>x.Kind=="devour").ToArray();
  Require(reynas.Length==2,"The replay has two Reyna players");
  // ---- native timers (exported ability state components / gameplay effect) behind the window rules
  if(NativeVfx.Available)
  {
   var vfx=NativeVfx.LoadBundled();double Timer(string ability,string state)=>vfx.ActorFor(ability)?.States.FirstOrDefault(s=>s.Name.StartsWith(state,StringComparison.Ordinal))?.Timer??double.NaN;
   var timers=new{InvisAndInvulnBuff=Timer(AgentKitStates.EscapeAbility,"InvisAndInvulnBuff"),InvulnOnlyBuff=Timer(AgentKitStates.EscapeAbility,"InvulnOnlyBuff"),UnequipDelay=Timer(AgentKitStates.EscapeAbility,"UnequipDelay_"),UnequipDelayUlt=Timer(AgentKitStates.EscapeAbility,"UnequipDelayUlt"),
    CastDelay=Timer(AgentKitStates.FrenzyAbility,"TimedState_CastDelay"),HealUnequip=Timer(AgentKitStates.HealAbility,"UnequipDelay"),FrenzyDuration=vfx.ActorFor(AgentKitStates.FrenzyBuff)?.Scalars.GetValueOrDefault("DurationMagnitude")??double.NaN};
   stats["NativeTimers"]=timers;
   bool Ms(double seconds,long ms)=>Math.Abs(seconds*1000-ms)<1;
   Require(Ms(timers.InvisAndInvulnBuff,AgentKitStates.DismissBuffMs)&&Ms(timers.InvulnOnlyBuff,AgentKitStates.DismissBuffMs)&&Ms(timers.UnequipDelay,AgentKitStates.DismissUnequipMs)&&Ms(timers.UnequipDelayUlt,AgentKitStates.DismissUnequipMs)&&Ms(timers.CastDelay,AgentKitStates.EmpressCastMs)&&Ms(timers.HealUnequip,AgentKitStates.DevourUnequipMs)&&Ms(timers.FrenzyDuration,AgentKitStates.EmpressBuffMs),
    "The window rules use the native timers: Dismiss buffs 1.5 s, unequip 0.6 s, Empress cast 1.0 s, Devour unequip 0.5 s, Frenzy buff 30 s");
   var invuln=vfx.ActorFor(AgentKitStates.EscapeAbility)!.States.First(s=>s.Name.StartsWith("InvulnOnlyBuff",StringComparison.Ordinal));var invis=vfx.ActorFor(AgentKitStates.EscapeAbility)!.States.First(s=>s.Name.StartsWith("InvisAndInvulnBuff",StringComparison.Ordinal));
   Require(invuln.Effects.Contains(NativeVfxScene.VampireE+"FXC_Vampire_E_Escape_Active_InvulnOnly")&&invis.Effects.Contains(NativeVfxScene.VampireE+"FXC_Vampire_E_Escape_Active")&&vfx.ActorFor(AgentKitStates.EscapeAbility)!.States.Any(s=>s.Name.StartsWith("UnequipDelayUlt",StringComparison.Ordinal)&&s.Effects.Contains(NativeVfxScene.VampireE+"FXC_Vampire_X_Escape_DeactivateUlt"))
    &&vfx.ActorFor(AgentKitStates.FrenzyAbility)!.States.Any(s=>s.Effects.Contains(NativeVfxScene.VampireX+"FXC_Vampire_X_Frenzy_Cast")),"Each window runs the container its native ability state names (InvulnOnly / Invis buffs, Deactivate(Ult), Frenzy cast)");
  }
  // ---- recorded windows
  Require(dismiss.Length==data.EquipmentIntervals.Count(e=>e.ClassName=="Ability_Vampire_E_Escape")&&dismiss.All(x=>x.Recorded&&reynas.Contains(x.Player)&&x.EndMs-x.StartMs is >500 and <2500),"Every recorded Dismiss equip interval becomes one Dismiss window of at most 2.5 s");
  var full=dismiss.Count(x=>x.EndMs-x.StartMs is >=2083 and <=2110);
  Require(full>=6&&dismiss.All(x=>x.EndMs-x.StartMs<=AgentKitStates.DismissBuffMs+AgentKitStates.DismissUnequipMs+20),"Uncancelled Dismiss intervals last the native 1.5 + 0.6 s (2083-2110 ms); none is longer");
  Require(ends.Length==dismiss.Length&&dismiss.All(d=>ends.Any(e=>e.Player==d.Player&&e.EndMs==d.EndMs&&e.StartMs==Math.Max(d.StartMs,d.EndMs-AgentKitStates.DismissUnequipMs)&&e.Variant==d.Variant)),"Each Dismiss ends with the native 0.6 s deactivate window at the end of its recorded interval");
  Require(dismiss.All(d=>d.Orb is { } o&&Math.Abs(o.EndMsExclusive-d.StartMs)<=5&&AgentKitStates.IsSoulOrb(o)),"Every Dismiss consumes the soul orb whose recorded close equals her E start");
  Require(casts.Length==data.EquipmentIntervals.Count(e=>e.ClassName=="Ability_Vampire_X_Frenzy")&&casts.All(c=>c.Recorded&&c.EndMs-c.StartMs is >=980 and <=1020),"Each recorded X interval is the native 1.0 s Empress cast");
  Require(empress.Length==casts.Length&&empress.All(x=>!x.Recorded&&casts.Any(c=>c.Player==x.Player&&c.EndMs==x.StartMs)&&x.EndMs>x.StartMs&&x.EndMs<=(match.RoundAt(x.StartMs)?.EndMs is { } roundEnd?roundEnd+1:long.MaxValue)),"Each Empress buff window starts at the end of its recorded cast and ends by the inclusive round end");
  foreach(var e in empress){var kills=match.Kills.Where(k=>k.Killer==e.Player&&k.TimeMs>e.StartMs&&k.TimeMs<e.EndMs).Select(k=>k.TimeMs).ToArray();var death=match.Kills.Any(k=>k.Victim==e.Player&&k.TimeMs>=e.StartMs&&k.TimeMs<e.EndMs);Require(!death&&e.EndMs-(kills.Length>0?kills.Max():e.StartMs)<=AgentKitStates.EmpressBuffMs,"Empress at "+e.StartMs+" ends 30 s after its last kill, or earlier on death or round end");}
  var invisCount=dismiss.Count(d=>d.Variant=="invis");
  Require(dismiss.All(d=>(d.Variant=="invis")==empress.Any(x=>x.Player==d.Player&&x.Active(d.StartMs))),"Dismiss uses the Empress (invisible) variant exactly when an Empress window covers its start");
  Require(devour.Length==data.EquipmentIntervals.Count(e=>e.ClassName=="Ability_Vampire_Q_Heal")&&devour.All(d=>d.Orb is { } o&&d.EndMs==o.EndMsExclusive&&o.EndMsExclusive>d.StartMs&&o.EndMsExclusive<=d.StartMs+AgentKitStates.OrbHealWindowMs)&&devour.Select(d=>d.Orb!.ActorGuid).Distinct().Count()==devour.Length,
   "Each Devour ends at the recorded close of its own consumed soul orb, within 3.1 s of the cast");
  var timedOut=AgentKitStates.TimedOutOrbs(data);Require(timedOut.Count>0&&timedOut.All(o=>o.EndMsExclusive-o.StartMs is >=2950 and <=3100),"Unconsumed soul orbs that close at the native 3.0 s lifetime run the pool time-out");
  var orbs=data.WorldObjects.Count(AgentKitStates.IsSoulOrb);var eyes=data.WorldObjects.Count(o=>o.ClassPath.Contains("Vampire_4_NearsightAOE_Source",StringComparison.Ordinal));Require(orbs>0&&eyes>0,"Soul orbs and Leer eyes exist as recorded world actors");
  stats["Windows"]=new{Dismiss=dismiss.Select(x=>new{x.Player,x.StartMs,x.EndMs,x.Variant,Orb=x.Orb?.ActorGuid}).ToArray(),Uncancelled=full,Invisible=invisCount,EmpressCasts=casts.Select(x=>new{x.Player,x.StartMs,x.EndMs}).ToArray(),Empress=empress.Select(x=>new{x.Player,x.StartMs,x.EndMs}).ToArray(),
   Devour=devour.Select(x=>new{x.Player,x.StartMs,x.EndMs,Orb=x.Orb?.ActorGuid,CloseAfterCastMs=x.EndMs-x.StartMs}).ToArray(),TimedOutOrbs=timedOut.Select(o=>new{o.ActorGuid,o.StartMs,o.EndMsExclusive}).ToArray(),SoulOrbs=orbs,LeerEyes=eyes};
  // ---- owner-effect containers per window
  var effects=NativeVfxScene.OwnerEffects();
  if(NativeVfx.Available)
  {
   Require(dismiss.All(d=>effects.Count(f=>f.Player==d.Player&&f.StartMs==d.StartMs&&f.Container.EndsWith(d.Variant=="invis"?"/FXC_Vampire_E_Escape_Active":"/FXC_Vampire_E_Escape_Active_InvulnOnly",StringComparison.Ordinal))==1)
    &&ends.All(d=>effects.Count(f=>f.Player==d.Player&&f.StartMs==d.StartMs&&f.StopMs==d.EndMs&&f.Container.EndsWith(d.Variant=="invis"?"/FXC_Vampire_X_Escape_DeactivateUlt":"/FXC_Vampire_X_Escape_Deactivate",StringComparison.Ordinal))==1)
    &&devour.All(d=>effects.Count(f=>f.Orb?.ActorGuid==d.Orb!.ActorGuid&&f.Container.EndsWith("/FXC_Vampire_Q_BloodPoolInUse",StringComparison.Ordinal))==1&&effects.Count(f=>f.Orb?.ActorGuid==d.Orb!.ActorGuid&&f.Container.EndsWith("/FXC_Vampire_Heal_OrbConsumed",StringComparison.Ordinal)&&f.StartMs==d.EndMs)==1)
    &&casts.All(c=>effects.Any(f=>f.Player==c.Player&&f.StartMs==c.StartMs&&f.Container.EndsWith("/FXC_Vampire_X_Frenzy_Cast",StringComparison.Ordinal)))&&empress.All(c=>effects.Any(f=>f.Player==c.Player&&f.StartMs==c.StartMs&&f.Container.EndsWith("/FXC_Vampire_X_Frenzy_WorldPostProcess",StringComparison.Ordinal))),
    "Every window runs its owner-effect container: Dismiss (variant), Deactivate(Ult), Frenzy cast, Empress post-process, Devour in-use and orb-consumed");
   var vfx=NativeVfx.LoadBundled();var healCast=vfx.ActorFor(NativeVfxScene.VampireQ+"FXC_Vampire_Q_Heal_Cast");
   Require(healCast is {HudParticles.Length:0,Templates.Count:0}&&healCast.Scalars.GetValueOrDefault("InitialLifeSpan")==2&&devour.All(d=>effects.Count(f=>f.Player==d.Player&&f.StartMs==d.StartMs&&f.StopMs==d.StartMs+2000&&f.Container.EndsWith("/FXC_Vampire_Q_Heal_Cast",StringComparison.Ordinal))==1),
    "Each Devour runs FXC_Vampire_Q_Heal_Cast for its native 2.0 s lifespan; the container holds no particle components (audio, VO, cast montages), so it draws nothing");
   // Team variants: the Deactivate outro and the Empress cast intro use their bundled _FOE siblings for an enemy viewer only.
   var endW=ends.First(d=>d.Variant=="invuln"&&d.EndMs-d.StartMs>=AgentKitStates.DismissUnequipMs&&match.Sample(d.Player,d.StartMs+100) is {Alive:true});var castW=casts.First(c=>match.Sample(c.Player,c.StartMs+150) is {Alive:true});
   string[] Sources(int owner,long time,bool enemy){var viewer=match.Players.First(p=>p.Index!=owner&&(p.Team!=match.Players[owner].Team)==enemy);var f=new ReplayFrame(time,new CameraPose(0,0,0,0,0,0,90),0,0,false,false,"check",Pov:PovKind.CameraOnly,Player:viewer.Index,PovCharacterGuid:viewer.CharacterGuid);return NativeVfxScene.World(f).Select(x=>x.Source).Distinct().ToArray();}
   bool Has(string[] sources,string system)=>sources.Any(x=>x.Contains(system+" / ",StringComparison.Ordinal));
   var outroAlly=Sources(endW.Player,endW.StartMs+100,false);var outroFoe=Sources(endW.Player,endW.StartMs+100,true);var introAlly=Sources(castW.Player,castW.StartMs+150,false);var introFoe=Sources(castW.Player,castW.StartMs+150,true);
   stats["TeamVariants"]=new{Outro=new{endW.Player,TimeMs=endW.StartMs+100,Ally=outroAlly.Where(x=>x.Contains("Outro",StringComparison.Ordinal)).ToArray(),Foe=outroFoe.Where(x=>x.Contains("Outro",StringComparison.Ordinal)).ToArray()},Intro=new{castW.Player,TimeMs=castW.StartMs+150,Ally=introAlly.Where(x=>x.Contains("X_Intro",StringComparison.Ordinal)).ToArray(),Foe=introFoe.Where(x=>x.Contains("X_Intro",StringComparison.Ordinal)).ToArray()}};
   Require(Has(outroAlly,"/Vampire_E_3P_Outro")&&!Has(outroAlly,"/Vampire_E_3P_Outro_FOE")&&Has(outroFoe,"/Vampire_E_3P_Outro_FOE")&&!Has(outroFoe,"/Vampire_E_3P_Outro")&&Has(introAlly,"/Vampire_X_Intro")&&Has(introFoe,"/Vampire_X_Intro_FOE")&&!Has(introFoe,"/Vampire_X_Intro"),
    "Enemy viewers get the bundled _FOE siblings (Vampire_E_3P_Outro_FOE, Vampire_X_Intro_FOE) of containers with an alliance setup function; allies get the base templates");
  }
  // ---- body states
  var players=RecordedPlayers.LoadBundled();var mid=dismiss.First(x=>x.Variant=="invuln"&&match.Sample(x.Player,(x.StartMs+x.EndMs)/2) is {Alive:true});var t=(mid.StartMs+mid.EndMs)/2;
  Require(players.Sample(t).Single(p=>p.Player==mid.Player).Effect=="reyna_dismiss"&&players.Sample(mid.StartMs-400).SingleOrDefault(p=>p.Player==mid.Player)?.Effect is null&&AgentKitStates.BodyEffect(mid.Player,mid.StartMs+100) is null&&AgentKitStates.BodyEffect(mid.Player,mid.EndMs) is null,
   "Her third-person body takes the native Dismiss material after MaterialSwapDelay and loses it after RemoveMaterialDelay, inside the recorded window");
  if(dismiss.FirstOrDefault(d=>d.Variant=="invis"&&match.Sample(d.Player,d.StartMs+300) is {Alive:true}) is { } hidden)
  {
   var instance=players.Sample(hidden.StartMs+300).Single(p=>p.Player==hidden.Player);var enemy=match.Players.First(p=>p.Team!=match.Players[hidden.Player].Team);var ally=match.Players.First(p=>p.Team==match.Players[hidden.Player].Team&&p.Index!=hidden.Player);
   ReplayFrame View(int viewer)=>new(hidden.StartMs+300,new CameraPose(0,0,0,0,0,0,90),0,0,false,false,"check",Pov:PovKind.CameraOnly,Player:viewer,PovCharacterGuid:match.Players[viewer].CharacterGuid);
   Require(instance.Effect=="reyna_dismiss_hidden"&&!AgentKitStates.VisibleTo(instance,View(enemy.Index))&&AgentKitStates.VisibleTo(instance,View(ally.Index))&&AgentKitStates.BodyEffect(hidden.Player,hidden.EndMs-100) is null,"The Empress-variant Dismiss hides her from enemy viewers (allies still see her) until its deactivate window");
   stats["HiddenDismiss"]=new{hidden.Player,hidden.StartMs,Enemy=enemy.Index,Ally=ally.Index};
  }
  // ---- bone attachment frames (inferred Core locomotion pose)
  var empressNow=empress.First(e=>match.Sample(e.Player,e.StartMs+4000) is {Alive:true});var bt=empressNow.StartMs+4000;var rootNow=match.Sample(empressNow.Player,bt)!.Value.NativeRootCm;
  var head=NativeVfxScene.BoneUe(empressNow.Player,bt,"Head");var spine=NativeVfxScene.BoneUe(empressNow.Player,bt,"Spine4");var floor=rootNow.Z-RecordedSecondActor.CapsuleHalfHeightCm;
  Require(head is { } h&&spine is { } s4&&h.Z-floor is >=140 and <=200&&Math.Sqrt(Math.Pow(h.X-rootNow.X,2)+Math.Pow(-h.Y-rootNow.Y,2))<40&&s4.Z<h.Z&&NativeVfxScene.BoneUe(empressNow.Player,bt,"Head")==head,"Socket bones (Head, Spine4) sit on her drawn body: head 1.4-2.0 m above the floor within 40 cm of her recorded root, chest below it, deterministic");
  stats["Bones"]=new{empressNow.Player,TimeMs=bt,Root=rootNow,HeadUe=head,Spine4Ue=spine,FloorZ=floor};
  // ---- GPU
  var sandbox=Path.Combine(root,"sandbox");var store=new CineProjectStore(Path.Combine(sandbox,"Projects"),Path.Combine(sandbox,"recent-projects.json"));Keybinds.StorageFolder=Path.Combine(sandbox,"keybinds");RenderSettings.OutputFolder=Path.Combine(root,"renders");RenderSettings.OpenFolderWhenDone=false;
  var session=StudioStartup.CreateProject(store,store.ProjectsFolder,"Reyna check",ReplayViewerLauncher.BundledReplay);var w=await StudioLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,store,session);
  w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left;w.Top=NativePlacement.Top;w.Width=1600;w.Height=930;w.Show();var passed=false;string? failure=null;
  var spp=int.TryParse(Environment.GetEnvironmentVariable("MVM_CAPTURE_SPP"),out var n)?n:32;
  async Task Settle(){var start=w.Gpu.RenderCallbacks;w.Gpu.Invalidate();for(var i=0;i<100&&w.Gpu.RenderCallbacks<start+2;i++)await Task.Delay(30);await Task.Delay(150);}
  // Player samples are cached per replay time: the off frame is 1 ms later so it is sampled afresh. Only for switches that change what is
  // sampled (body states, Reyna actors); the camera and players move in that 1 ms, so such pairs differ along every edge (12-38k pixels
  // in her POV) and their minimums sit far above that.
  async Task<(byte[] On,byte[] Off,int W,int H,int Parts,int PovParts,string[] Sources)> Toggle(string variable){var names=variable.Split(',');void Set(string? v){foreach(var name in names)Environment.SetEnvironmentVariable(name,v);}var t0=w.TimeMs;Set(null);w.SeekTo(t0);await Settle();var on=await w.Gpu.CaptureGpuPixelsAsync();var parts=w.Gpu.LastNativeVfxParts;var pov=w.Gpu.LastPovNativeVfxParts;var sources=w.Gpu.LastNativeVfxSources.ToArray();Set("1");w.SeekTo(t0+1);await Settle();var off=await w.Gpu.CaptureGpuPixelsAsync();Set(null);w.SeekTo(t0);return(on.Pixels,off.Pixels,on.Width,on.Height,parts,pov,sources);}
  // Same time and camera with `variable` unset (on) and set (off), for switches read when the frame is drawn (MVM_REYNA_KIT_VFX_OFF,
  // MVM_VFX_HDR_COVERAGE_OFF: NativeVfxScene evaluates the owner layer per draw), so nothing is re-sampled and nothing moves: every
  // changed pixel is the switch's.
  async Task<(byte[] On,byte[] Off,int W,int H,int Parts,int PovParts,string[] Sources)> Same(string variable)
  {
   Environment.SetEnvironmentVariable(variable,null);await Settle();var on=await w.Gpu.CaptureGpuPixelsAsync();var parts=w.Gpu.LastNativeVfxParts;var pov=w.Gpu.LastPovNativeVfxParts;var sources=w.Gpu.LastNativeVfxSources.ToArray();
   Environment.SetEnvironmentVariable(variable,"1");try{await Settle();var off=await w.Gpu.CaptureGpuPixelsAsync();return(on.Pixels,off.Pixels,on.Width,on.Height,parts,pov,sources);}finally{Environment.SetEnvironmentVariable(variable,null);}
  }
  // Her POV parts by template and emitter, with their peak opacity (stats).
  object PovSources()=>NativeVfxScene.Pov(w.Current!).GroupBy(x=>string.Join(" / ",x.Source.Split(" / ")[^2..].Select(y=>y.Split('/')[^1]))).Select(g=>new{Source=g.Key,Count=g.Count(),MaxAlpha=g.Max(x=>x.Alpha)}).ToArray();
  // Same-time, same-camera before/after (before = the owner-effect layer off); optional traced pair.
  async Task<int> Shot(string name,int minimum,string label,bool traced=false,string? expect=null)
  {
   var r=await Same("MVM_REYNA_KIT_VFX_OFF");Save(r.Off,r.W,r.H,Path.Combine(root,name+"-before.png"));Save(r.On,r.W,r.H,Path.Combine(root,name+"-after.png"));var changed=Changed(r.On,r.Off);
   int? tracedChanged=null;if(traced){var on=await w.Gpu.CapturePathTracedFrameAsync(w.Current!,960,540,spp);Environment.SetEnvironmentVariable("MVM_REYNA_KIT_VFX_OFF","1");byte[] off;try{off=await w.Gpu.CapturePathTracedFrameAsync(w.Current!,960,540,spp);}finally{Environment.SetEnvironmentVariable("MVM_REYNA_KIT_VFX_OFF",null);}Save(off,960,540,Path.Combine(root,name+"-before-traced.png"));Save(on,960,540,Path.Combine(root,name+"-after-traced.png"));tracedChanged=Changed(on,off);}
   stats[name]=new{w.TimeMs,Changed=changed,TracedChanged=tracedChanged,Minimum=minimum,r.Parts,r.PovParts,PovSources=PovSources(),Owner=r.Sources.Where(x=>x.Contains("/FXC_",StringComparison.Ordinal)).Select(x=>x.Split(" / ")[0].Split('/')[^1]+" / "+string.Join(" / ",x.Split(" / ").Skip(1).Take(2).Select(y=>y.Split('/')[^1]))).Distinct().ToArray()};
   var povSources=NativeVfxScene.Pov(w.Current!).Select(x=>x.Source).Distinct().ToArray();var all=r.Sources.Concat(povSources).ToArray();
   Require(changed>=minimum&&(tracedChanged??minimum)>=minimum/4&&(expect is null||expect.Split('|').All(x=>all.Any(y=>y.Contains(x,StringComparison.Ordinal)))),label);return changed;
  }
  // Third-person camera on a bone of hers: the candidate (around the target, `distance` away) where the owner layer changes most.
  Task Frame3P(int player,long time,string bone,double distance,double lift)=>FrameAt(time,Native(NativeVfxScene.BoneUe(player,time,bone)??throw new InvalidOperationException("No "+bone+" for player "+player)),distance,lift);
  Task FrameAt(long time,Point3D target,double distance,double lift)=>FrameBest(time,Enumerable.Range(0,8).Select(k=>k*Math.PI/4).Select(a=>LookAt(target+new Vector3D(Math.Cos(a)*distance,Math.Sin(a)*distance,lift),target,60)));
  // The candidate camera where the owner layer changes most.
  async Task FrameBest(long time,IEnumerable<CameraPose> poses)
  {
   w.SelectTab(0);w.SeekTo(time);CameraPose? best=null;var most=-1;
   foreach(var pose in poses){w.SetFreePoseForChecks(pose);var r=await Same("MVM_REYNA_KIT_VFX_OFF");var c=Changed(r.On,r.Off);if(c>most){best=pose;most=c;}}
   w.SetFreePoseForChecks(best!);w.SeekTo(time);
  }
  async Task FramePov(int player,long time){w.SelectPlayer(player);w.SelectTab(1);w.SeekTo(time);await Settle();}
  // Same shot camera and time, viewed by one of her allies and then by an enemy (NativeVfxScene.CheckViewer, read when the owner layer
  // is evaluated for each draw, so nothing is re-sampled and nothing moves): the team-variant templates differ.
  async Task ViewerPair(string name,int owner,string foeSystem,string label)
  {
   var ally=match.Players.First(p=>p.Index!=owner&&p.Team==match.Players[owner].Team).Index;var enemy=match.Players.First(p=>p.Team!=match.Players[owner].Team).Index;var t0=w.TimeMs;
   async Task<(byte[] Px,int W,int H,string[] Sources)> As(int viewer,long time){NativeVfxScene.CheckViewer=viewer;try{w.SeekTo(time);await Settle();var c=await w.Gpu.CaptureGpuPixelsAsync();return(c.Pixels,c.Width,c.Height,w.Gpu.LastNativeVfxSources.ToArray());}finally{NativeVfxScene.CheckViewer=null;}}
   var a=await As(ally,t0);var f=await As(enemy,t0);Save(a.Px,a.W,a.H,Path.Combine(root,name+"-ally.png"));Save(f.Px,f.W,f.H,Path.Combine(root,name+"-foe.png"));var changed=Changed(a.Px,f.Px);
   stats[name+"-team"]=new{TimeMs=t0,Ally=ally,Enemy=enemy,Changed=changed,FoeSources=f.Sources.Where(x=>x.Contains("_FOE",StringComparison.Ordinal)).Select(x=>x.Split(" / ")[^2].Split('/')[^1]+" / "+x.Split(" / ")[^1]).Distinct().ToArray()};
   Require(changed>=100&&f.Sources.Any(x=>x.Contains(foeSystem+" / ",StringComparison.Ordinal))&&!a.Sources.Any(x=>x.Contains(foeSystem+" / ",StringComparison.Ordinal)),label);
  }
  try
  {
   for(var i=0;i<400&&w.Gpu.RenderCallbacks<2;i++)await Task.Delay(50);w.SetViewportMode(ViewportDisplayMode.Lit);
   // Dismiss body from a shot camera 3.5 m away
   w.SelectTab(0);w.SeekTo(t);var root3=match.Sample(mid.Player,t)!.Value.NativeRootCm;var body=new Point3D(root3.X,root3.Y,root3.Z+20);var from=new Point3D(root3.X+250,root3.Y+250,root3.Z+120);w.SetFreePoseForChecks(LookAt(from,body));
   var ghost=await Toggle("MVM_AGENT_STATES_OFF");Save(ghost.On,ghost.W,ghost.H,Path.Combine(root,"dismiss-body-on.png"));Save(ghost.Off,ghost.W,ghost.H,Path.Combine(root,"dismiss-body-off.png"));
   Require(Changed(ghost.On,ghost.Off)>300,"The Dismiss body is drawn with the native material translation over the recorded window");stats["DismissBody"]=new{TimeMs=t,mid.Player,Changed=Changed(ghost.On,ghost.Off)};
   // soul orb at its recorded position
   var orb=data.WorldObjects.Where(o=>o.ClassPath.Contains("Vampire_Q_Heal_HealPool",StringComparison.Ordinal)&&o.EndMsExclusive-o.StartMs>1500).OrderBy(o=>o.StartMs).First();var orbTime=orb.StartMs+500;w.SeekTo(orbTime);
   w.SetFreePoseForChecks(LookAt(new Point3D(orb.LocationCm.X+200,orb.LocationCm.Y-150,orb.LocationCm.Z+80),orb.LocationCm));var orbShot=await Toggle("MVM_REYNA_ACTORS_OFF,MVM_NATIVE_VFX_OFF");
   Save(orbShot.On,orbShot.W,orbShot.H,Path.Combine(root,"soul-orb-on.png"));Require(Changed(orbShot.On,orbShot.Off)>100,"A soul orb (native HealPool effect when bundled) shows at its recorded position during its recorded lifetime");stats["SoulOrb"]=new{orb.ActorGuid,orbTime,Changed=Changed(orbShot.On,orbShot.Off)};
   // first-person screen effect in her own view, inside the buff state (this Dismiss may be cancelled early, so its midpoint can fall in
   // the deactivate state). The stand-in was a full-screen wash (a quarter of the frame must change); the native Vampire_E_Blind screen
   // mesh is a vignette, so with the bundle a sixth must.
   var povT=Math.Min(t,Math.Max(mid.StartMs+150,mid.EndMs-AgentKitStates.DismissUnequipMs-100));var share=NativeVfx.Available?6:4;
   w.SelectPlayer(mid.Player);w.SelectTab(1);w.SeekTo(povT);var pov=await Toggle("MVM_AGENT_STATES_OFF,MVM_NATIVE_VFX_OFF");Save(pov.On,pov.W,pov.H,Path.Combine(root,"dismiss-pov-on.png"));Save(pov.Off,pov.W,pov.H,Path.Combine(root,"dismiss-pov-off.png"));
   Require(Changed(pov.On,pov.Off)>pov.W*pov.H/share,"Her POV shows the Dismiss screen effect (native when bundled)");
   var traced=await w.Gpu.CapturePathTracedFrameAsync(w.Current!,480,270,16);Environment.SetEnvironmentVariable("MVM_AGENT_STATES_OFF","1");Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_OFF","1");var tracedOff=await w.Gpu.CapturePathTracedFrameAsync(w.Current!,480,270,16);Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_OFF",null);Environment.SetEnvironmentVariable("MVM_AGENT_STATES_OFF",null);
   Require(Changed(traced,tracedOff)>480*270/share,"Traced POV frames carry the Dismiss screen effect");Save(traced,480,270,Path.Combine(root,"dismiss-pov-traced.png"));
   var after=mid.EndMs+400;w.SeekTo(after);w.Refresh();await Settle();Require(AgentKitStates.Screen(w.Current!) is null||AgentKitStates.At(mid.Player,"empress",after) is not null||AgentKitStates.At(mid.Player,"devour",after) is not null,"The wash ends with the recorded Dismiss window");
   stats["Pov"]=new{TimeMs=povT,Raster=Changed(pov.On,pov.Off),Traced=Changed(traced,tracedOff),MinimumShare="1/"+share};
   if(NativeVfx.Available)
   {
    // ---- before/after: the owner-effect layer on each window, same camera, third person and her POV
    var full1=dismiss.Where(d=>d.Variant=="invuln"&&d.EndMs-d.StartMs>=2083).First(d=>match.Sample(d.Player,d.StartMs+300) is {Alive:true}&&match.Sample(d.Player,d.EndMs-300) is {Alive:true});
    await Frame3P(full1.Player,full1.StartMs+300,"Spine4",260,40);await Shot("dismiss-start-3p",300,"Dismiss start: the InvulnOnly container's 3P intro and chest flare draw on her Spine4",true,"/Vampire_E_3p_Intro|/Vampire_E_3p_ChestFlare");
    await FramePov(full1.Player,full1.StartMs+300);
    // the same-time comparison carries no jitter: two captures with nothing switched are identical (the earlier 1 ms re-seek moved her
    // recorded camera and changed 12-38k edge pixels, which could pass a minimum on its own)
    var still=await Same("MVM_CHECK_NOTHING_SWITCHED");Require(Changed(still.On,still.Off)==0,"Same-time captures with nothing switched are pixel-identical, so the before/after pairs below change only by the switched layer");stats["SameTimeJitter"]=new{w.TimeMs,Changed=Changed(still.On,still.Off)};
    await Shot("dismiss-start-pov",8000,"Dismiss start, her POV: the InvulnOnly screen particles (Vampire_E_Blind) and the consumed orb's Vampire_Q_Hud draw",false,"/Vampire_E_Blind /|/Vampire_Q_Hud /");
    // the Deactivate outro is a 0.15-0.3 s native burst at the start of the 0.6 s deactivate state: frame it 100 ms in
    var outroAt=full1.EndMs-AgentKitStates.DismissUnequipMs+100;
    await Frame3P(full1.Player,outroAt,"Spine4",260,40);await Shot("dismiss-end-3p",200,"Dismiss end: the Deactivate container's 3P outro (Vampire_E_3P_Outro smoke and flare burst) draws on her Spine4 as the 0.6 s deactivate state starts",true,"/Vampire_E_3P_Outro");
    await ViewerPair("dismiss-end-3p",full1.Player,"/Vampire_E_3P_Outro_FOE","Dismiss end, same camera: an enemy viewer sees the red Vampire_E_3P_Outro_FOE, an ally the violet base outro");
    // her POV 100 ms into the deactivate state: the Vampire_E_Blind screen mesh has ended with the buff state; only the InvulnOnly
    // container's Vampire_E_Hud sparks remain, eight tiny fading sprites (same time and camera: 6 pixels change by more than 6 levels in
    // rey-g4, 28 at all). The earlier 1 ms re-seek reported 38281 changed pixels here, all camera jitter.
    await FramePov(full1.Player,outroAt);var endPov=await Shot("dismiss-end-pov",1,"Dismiss end, her POV: the InvulnOnly container's Vampire_E_Hud sparks still draw (a few pixels; nothing is compared across a camera move)",false,"/Vampire_E_Hud /");
    var endPovSources=NativeVfxScene.Pov(w.Current!).Select(x=>x.Source).Distinct().ToArray();
    Require(endPovSources.Length>0&&endPovSources.All(x=>x.Contains("/Vampire_E_Hud / ",StringComparison.Ordinal))&&endPov<=2000,"Dismiss end, her POV: the Vampire_E_Blind screen effect has ended with the buff state; only the fading Vampire_E_Hud sparks remain (under 2000 changed pixels)");
    if(dismiss.FirstOrDefault(d=>d.Variant=="invis"&&match.Sample(d.Player,d.StartMs+250) is {Alive:true}) is { } inv)
    {await Frame3P(inv.Player,inv.StartMs+250,"Spine4",600,140);await Shot("dismiss-empress-3p",300,"Empress-variant Dismiss: the native smoke puff (FOE for an enemy viewer) and the Empress wisps draw",false,"/Vampire_E+X_3p_Intro|/Vampire_X_Wisp");}
    var cast=casts.First(c=>match.Sample(c.Player,c.StartMs+500) is {Alive:true});
    await Frame3P(cast.Player,cast.StartMs+500,"Spine4",260,40);await Shot("empress-cast-3p",300,"Empress cast: Vampire_X_Intro draws on her Spine4 during the recorded cast",true,"/Vampire_X_Intro");
    await ViewerPair("empress-cast-3p",cast.Player,"/Vampire_X_Intro_FOE","Empress cast, same camera: an enemy viewer sees Vampire_X_Intro_FOE (red goo), an ally the violet base intro");
    await FramePov(cast.Player,cast.StartMs+150);await Shot("empress-cast-pov",3000,"Empress cast, her POV: the native Vampire_X_Active_Sparks screen mesh (Vampire_X_ScreenBuff material) draws",false,"/Vampire_X_Active_Sparks /");
    w.SeekTo(cast.StartMs+600);await Settle();await Shot("empress-cast-pov-late",3000,"Empress cast, her POV 0.6 s in: the native screen mesh is still drawn as the cast continues",false,"/Vampire_X_Active_Sparks /");
    await Frame3P(empressNow.Player,bt,"Head",110,10);await Shot("empress-active-3p",80,"Empress active: the native eye trails and wisps draw on her head and chest",true,"/Vampire_X_EyeTrail /|/Vampire_X_Wisp_Head /");
    // Empress eye glow: the eye trails' colorB (40, 9, 80) is far above display white; with HDR coverage (FX mode 5) raster shows the glow
    // the traced frame does. Same camera, coverage on vs MVM_VFX_HDR_COVERAGE_OFF=1 (the old per-fragment blend: at most 0.2 of white).
    // Same time and camera (the switch only changes how the GPU blends, so no re-seek), pixels brightened by HDR coverage in a 160 px
    // box around her projected head bone.
    var eyesHdr=await Same("MVM_VFX_HDR_COVERAGE_OFF");Save(eyesHdr.On,eyesHdr.W,eyesHdr.H,Path.Combine(root,"empress-eyes-hdr-on.png"));Save(eyesHdr.Off,eyesHdr.W,eyesHdr.H,Path.Combine(root,"empress-eyes-hdr-off.png"));
    var (hx,hy)=Project(w.Current!.Camera,Native(NativeVfxScene.BoneUe(empressNow.Player,bt,"Head")!.Value),eyesHdr.W,eyesHdr.H);var brighter=Brighter(eyesHdr.On,eyesHdr.Off,eyesHdr.W,hx-80,hy-80,160,160);var elsewhere=Brighter(eyesHdr.On,eyesHdr.Off,eyesHdr.W,0,0,eyesHdr.W,eyesHdr.H)-brighter;
    var eyeParts=NativeVfxScene.World(w.Current!).Where(x=>x.Source.Contains("/Vampire_X_EyeTrail / ",StringComparison.Ordinal)).ToList();
    stats["empress-eyes-hdr"]=new{w.TimeMs,HeadPixel=new[]{hx,hy},BrighterAtHead=brighter,BrighterElsewhere=elsewhere,EyeTrailParts=eyeParts.Count,EyeTrailPeakEmission=eyeParts.Select(x=>Math.Max(x.Emission.X,Math.Max(x.Emission.Y,x.Emission.Z))).DefaultIfEmpty().Max()};
    Require(eyeParts.Count==2&&eyeParts.All(x=>Math.Max(x.Emission.X,Math.Max(x.Emission.Y,x.Emission.Z))>1)&&brighter>=40,"Empress active: her native eye trails (HDR colorB) glow in raster with HDR coverage, where the old per-fragment blend added at most a fifth of white");
    await FramePov(empressNow.Player,bt);var empressPov=await Same("MVM_REYNA_KIT_VFX_OFF");Save(empressPov.On,empressPov.W,empressPov.H,Path.Combine(root,"empress-active-pov-after.png"));Save(empressPov.Off,empressPov.W,empressPov.H,Path.Combine(root,"empress-active-pov-before.png"));
    // The owner layer adds nothing to her own view while Empress is active: the persistent tint is Blendable_PostProcessTint_VampireFrenzy,
    // whose UpdateSettings lerp constants live in unexported blueprint bytecode, and the container's other templates are 3P only. Same time
    // and camera, so the before and after frames must be identical.
    var empressNotes=new List<string>();var empressOwn=NativeVfxScene.Pov(w.Current!,empressNotes).Where(x=>x.Source.Contains("/FXC_Vampire_X_Frenzy",StringComparison.Ordinal)).ToList();
    Require(empressPov.PovParts==0&&empressOwn.Count==0&&AgentKitStates.Screen(w.Current!) is null&&Changed(empressPov.On,empressPov.Off)==0,"Empress active, her POV: no hand-made tint and no owner-layer screen part (the native persistent 1P tint is a blendable whose parameters are unexported bytecode)");
    stats["empress-active-pov"]=new{w.TimeMs,Changed=Changed(empressPov.On,empressPov.Off),empressPov.PovParts,OwnerParts=empressOwn.Count};
    // the beam fades in natively (colour scale 0 until 0.75 s of its life, full by 1.5 s): a full-length heal, 2 s after the cast
    var heal=devour.Where(d=>d.Orb is not null&&d.EndMs-d.StartMs>=2900).First(d=>match.Sample(d.Player,d.StartMs+2000) is {Alive:true});var ht=heal.StartMs+2000;
    var mouth=Native(NativeVfxScene.BoneUe(heal.Player,ht,"Spine4")!.Value);var orbAt=heal.Orb!.LocationCm;var middle=new Point3D((mouth.X+orbAt.X)/2,(mouth.Y+orbAt.Y)/2,(mouth.Z+orbAt.Z)/2);var span=orbAt-mouth;
    // over her shoulder toward the orb (she, the beam and the activated orb share the frame) at a few distances and sides, plus the ring
    // around the beam's midpoint; walls hide the beam from many cameras
    var back=-span;back.Normalize();var side=Vector3D.CrossProduct(back,new Vector3D(0,0,1));side.Normalize();
    var shoulder=from d in new[]{70.0,120,180} from l in new[]{-50.0,0,50} from z in new[]{40.0,90} select LookAt(mouth+back*d+side*l+new Vector3D(0,0,z),orbAt,70);
    var ring=Enumerable.Range(0,8).Select(k=>k*Math.PI/4).Select(a=>LookAt(middle+new Vector3D(Math.Cos(a)*Math.Max(350,span.Length*.8),Math.Sin(a)*Math.Max(350,span.Length*.8),90),middle,60));
    await FrameBest(ht,shoulder.Concat(ring));await Shot("devour-3p",300,"Devour: the 3P beam runs from the recorded soul orb to her, with the activated-orb effect",true,"/Vampire_Q_Beam_3P|/Vampire_Q_OrbActivate_3p");
    var beamParts=NativeVfxScene.World(w.Current! with{TimeMs=ht}).Where(p=>p.Kind=="beam").ToList();stats["DevourBeam"]=new{heal.Player,heal.StartMs,Orb=heal.Orb.ActorGuid,Segments=beamParts.Count};
    // the activated orb itself (Vampire_Q_OrbActivate_3p and the beam's orb end) from 2.2 m, the camera that changes most
    await FrameAt(ht,heal.Orb.LocationCm,220,60);await Shot("devour-orb-3p",300,"Devour: the native activated-orb effect draws at the recorded soul orb, with the beam leaving it",true,"/Vampire_Q_OrbActivate_3p");
    await FramePov(heal.Player,ht);await Shot("devour-pov",1500,"Devour, her POV: Vampire_Q_Hud screen particles and the 1P activated orb draw",false,"/Vampire_Q_Hud /|/Vampire_Q_OrbActivate /");
   }
   passed=true;
  }
  catch(Exception error){failure=error.ToString();throw;}
  finally
  {
   foreach(var name in new[]{"MVM_AGENT_STATES_OFF","MVM_REYNA_ACTORS_OFF","MVM_NATIVE_VFX_OFF","MVM_REYNA_KIT_VFX_OFF","MVM_VFX_HDR_COVERAGE_OFF"})Environment.SetEnvironmentVariable(name,null);NativeVfxScene.CheckViewer=null;
   File.WriteAllText(Path.Combine(root,"reyna-verification.json"),JsonSerializer.Serialize(new{Passed=passed,Complete=passed,Failure=failure,BuildSha256=ProjectSession.Hash(typeof(ReynaKitVerification).Assembly.Location),Checks=checks,Stats=stats,
    Scope="Dismiss, Empress-cast and Devour-cast edges and soul-orb closes are recorded; the Dismiss split, variant, Empress buff window and cast-to-orb linkage follow native timers plus inferred rules; bone attachments use the inferred locomotion pose; native effect looks are parameter-level translations of exported containers, systems and materials. before = MVM_REYNA_KIT_VFX_OFF=1 (no owner-effect layer)."},new JsonSerializerOptions{WriteIndented=true}));
   w.StopPlayback();w.AbortOpen();
  }
 }
}
