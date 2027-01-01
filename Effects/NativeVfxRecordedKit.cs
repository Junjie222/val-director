using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Third-person kit particles from this replay's actual owner EffectManager edges. Native component/bone transforms and Cascade
// resources are shared, but clocks and ownership never come from another replay. Actor-root attachment for unbound FXC particle
// components is reconstructed from the recorded owner capsule transform; native body/socket components use the displayed TP pose.
// FinalLocation is retained as evidence: it can be a firing origin,
// so it is never treated as a generic impact position or beam target. Unknown stops, script activation and beam endpoints stay absent.
internal static partial class NativeVfxScene
{
 const string KitCoreSkeleton="/Game/Characters/_Core/3P/Models/Core_Skeleton";
 internal sealed record RecordedKitOmission(int Player,string Container,long StartMs,string Reason);
 internal sealed record RecordedKitWindow(NativeVfx.RecordedEffect Effect,NativeVfx.Actor Actor,double StopAge,double TailAge,long HardEndMs,string Basis)
 {internal bool Active(long timeMs)=>timeMs>=Effect.TimeMs&&timeMs<HardEndMs&&(timeMs-Effect.TimeMs)/1000d<StopAge+TailAge;}
 sealed record RecordedKitCatalog(IReadOnlyList<RecordedKitWindow> Windows,IReadOnlyList<RecordedKitOmission> Omitted,Func<string,bool> ReservedForDedicatedRoute);
 static readonly ReplayCache<RecordedKitCatalog> recordedKit=new();
 static RecordedKitCatalog KitCatalog()=>KitCatalogFor(ReplayPacks.Active);
 static RecordedKitCatalog KitCatalogFor(ReplayPack pack)=>recordedKit.GetFor(pack,p=>BuildRecordedKit(p,NativeVfx.LoadBundled(),MatchData.LoadForPack(p)));
 internal static IReadOnlyList<RecordedKitOmission> RecordedKitOmissions=>KitCatalog().Omitted;
 internal static IReadOnlyList<RecordedKitWindow> RecordedKitWindows=>KitCatalog().Windows;

 static bool KitName(string name)=>!name.Contains("1P",StringComparison.OrdinalIgnoreCase)&&!name.Contains("HUD",StringComparison.OrdinalIgnoreCase)
  &&!name.Contains("Camera",StringComparison.OrdinalIgnoreCase)&&!name.Contains("Debug",StringComparison.OrdinalIgnoreCase)
  &&!name.Contains("Editor",StringComparison.OrdinalIgnoreCase)&&!name.Contains("Preview",StringComparison.OrdinalIgnoreCase);
 static bool KitHud(NativeVfx.Hud h)=>h.StartActive&&!h.Camera&&(h.Perspective=="3P"||h.Key=="EmitterTemplate3P");
 static bool KitComponent(NativeVfx.Component c)=>c.Visible&&c.AutoActivate&&c.Particle is not null&&KitName(c.Name);
 static NativeVfx.ParticleSystemData? KitSystem(NativeVfx vfx,string? path,bool stopped=false)
 {
  if(path is null||Placeholder(path)||path.StartsWith("/Game/TEMPASSETS/",StringComparison.Ordinal)||vfx.System(path) is not { } system)return null;
  // Beam2 needs its native user-set endpoint semantics. A decoded vector alone is not proof of those semantics.
  var emitters=system.Emitters.Where(e=>e.Kind is not("beam" or "unsupported")&&(!stopped||!e.KillOnDeactivate)).ToArray();
  return emitters.Length==0?null:emitters.Length==system.Emitters.Length?system:system with{Emitters=emitters};
 }
 // Systems only the effect's script names (NativeVfxNamedFx.cs). Reyna and Iso have their own layers.
 static IEnumerable<NativeVfx.FxcSpawner> KitNamed(NativeVfx vfx,NativeVfx.Actor actor)=>OwnPresentation.Take(2).Any(a=>actor.Path.Contains(a,StringComparison.Ordinal))?[]:vfx.Fxc(actor.Path)?.Spawners.Where(s=>s.Type==NativeVfx.NamedStart)??[];
 static IEnumerable<NativeVfx.ParticleSystemData> KitSystems(NativeVfx vfx,NativeVfx.Actor actor)
 {
  var paths=actor.HudParticles.Where(KitHud).Select(h=>h.Particle).Concat(actor.Components.Where(KitComponent).Select(c=>c.Particle!))
   .Concat((actor.Spawners??[]).Where(s=>KitName(s.Component)).SelectMany(s=>new[]{s.Ally,s.Enemy}).OfType<string>()).Concat(KitNamed(vfx,actor).SelectMany(s=>new[]{s.Ally,s.Enemy}).OfType<string>()).Distinct(StringComparer.Ordinal);
  foreach(var path in paths)if(KitSystem(vfx,path) is { } system)yield return system;
 }
 static RecordedKitCatalog BuildRecordedKit(ReplayPack pack,NativeVfx vfx,MatchData match)
 {
  var windows=new List<RecordedKitWindow>();var omitted=new List<RecordedKitOmission>();var handled=OwnerEffectsFor(pack).Select(x=>x.Container).ToHashSet(StringComparer.Ordinal);
  // Pearl's dedicated layer is established. On a new replay it owns X particles only when its recorded realm association exists;
  // without that association IsoUltWorld returns early, so ordinary source-clocked 3P components must remain eligible here.
  var effects=vfx.RecordedEffectsFor(pack);
  var dedicatedIso=pack.BuiltIn||IsoUltsForEffects(effects,AbilityData.LoadForPack(pack),match).Count>0;
  bool Reserved(string path)=>handled.Contains(path)||dedicatedIso&&path.StartsWith(IsoX,StringComparison.Ordinal);
  foreach(var fx in effects)
  {
   if(fx.Basis!="recorded"||fx.Kind is not("play" or "oneshot")||fx.Path is not { } path||!path.StartsWith("/Game/Characters/",StringComparison.Ordinal)||!path.Contains("/FXC_",StringComparison.Ordinal))continue;
   if(Reserved(path))continue;
   void Omit(string reason)=>omitted.Add(new(fx.Player,path,fx.TimeMs,reason));
   if(fx.Player<0||fx.Player>=match.Players.Count||match.Players[fx.Player].CharacterGuid!=fx.CharacterGuid){Omit("recorded character GUID does not match the owner roster");continue;}
   if(vfx.ActorFor(path) is not { } actor){Omit("native FXC components are not staged");continue;}
   var systems=KitSystems(vfx,actor).ToArray();
   if(fx.Kind=="play"&&fx.StopMs is null){Omit("recorded continuous stop absent; duration not invented");continue;}
   if(systems.Length==0){Omit("no natively active, supported third-person particle components; camera/1P, disabled or unbound Beam2 systems omitted");continue;}
   double stop;var boundedByContainer=false;string basis;
   if(fx.Kind=="play")
   {stop=Math.Max(0,(fx.StopMs!.Value-fx.TimeMs)/1000d);basis="recorded owner FXC play/stop edges";}
   else if(actor.Scalars.TryGetValue("InitialLifeSpan",out var life)&&double.IsFinite(life)&&life>0)
   {stop=life;boundedByContainer=true;basis="recorded one-shot edge; native FXC InitialLifeSpan";}
   else
   {
    var emitters=systems.SelectMany(s=>s.Emitters).ToArray();
    if(emitters.Any(e=>e.Loops<=0||!double.IsFinite(e.Duration)||e.Duration<=0||!double.IsFinite(e.Delay)||e.Delay<0))
    {Omit("one-shot has no native lifespan or finite Cascade loop duration; duration not invented");continue;}
    stop=emitters.Max(e=>e.Delay+e.Duration*e.Loops+(e.DelayFirstLoopOnly?0:e.Delay*Math.Max(0,e.Loops-1)));
    basis="recorded one-shot edge; native finite Cascade loop count/duration/delay";
   }
   var hasNativeTail=actor.Scalars.TryGetValue("EffectTailTime",out var nativeTail)&&double.IsFinite(nativeTail)&&nativeTail>=0;
   // A receiver can spawn a child when a parent dies: max(single emitter lifetime) is not a bound for that event chain.
   // Keep such a system only when its container lifespan or explicit native tail supplies the destruction boundary.
   if(!boundedByContainer&&!hasNativeTail&&systems.SelectMany(s=>s.Emitters).Any(e=>e.Receives is not null))
   {Omit("event-receiver particle chain has no native container lifespan/tail bound; end not invented");continue;}
   var tail=hasNativeTail?nativeTail:boundedByContainer?0:
    systems.SelectMany(s=>s.Emitters).Where(e=>!e.KillOnDeactivate&&double.IsFinite(e.MaxLife)&&e.MaxLife>=0).Select(e=>e.MaxLife).DefaultIfEmpty(0).Max();
   var hard=fx.LimitOwnerEnd(AgentKitStates.OwnerEndMs(match,fx.Player,fx.TimeMs,long.MaxValue));stop=Math.Min(stop,Math.Max(0,(hard-fx.TimeMs)/1000d));
   windows.Add(new(fx,actor,stop,tail,hard,basis));
  }
  return new(windows.OrderBy(w=>w.Effect.TimeMs).ToArray(),omitted,Reserved);
 }
 static Func<double,Matrix3D>? KitBoneOwner(NativeVfx vfx,NativeVfx.RecordedEffect fx,long now,string name,Matrix3D local)
 {
  if(vfx.Socket(KitCoreSkeleton,name) is { } socket)
  {local.Append(Trs(socket.Location,socket.RotationDeg,socket.Scale));name=socket.Bone;}
  return BoneOwner(fx.Player,fx.TimeMs,now,name,local,fx.OwnerPawn);
 }
 static Matrix3D KitComponentLocal(NativeVfx.Component component,IReadOnlyDictionary<string,NativeVfx.Component> components,int depth=0)
 {
  var local=Trs(component.Location,component.RotationDeg,component.Scale);
  if(depth<8&&component.Parent is { } parent&&components.TryGetValue(parent,out var p))local.Append(KitComponentLocal(p,components,depth+1));
  return local;
 }
 static Func<double,Matrix3D>? KitActorOwner(MatchData match,NativeVfx.RecordedEffect fx,long now,Matrix3D local)
 {
  if(match.Sample(fx.Player,now) is not {Alive:true} current)return null;var cache=new Dictionary<long,Matrix3D>();
  Matrix3D Place(PlayerSample sample)
  {var p=sample.NativeRootCm;var m=local;m.Append(Trs(new(p.X,-p.Y,p.Z),new(0,sample.ViewYawDeg,0),new(1,1,1)));return m;}
  return seconds=>
  {
   var ms=fx.TimeMs+(long)Math.Round(seconds*1000);var quantized=ms/20*20;
   if(fx.OwnerActiveAt(quantized))ms=quantized;
   if(!cache.TryGetValue(ms,out var frame))cache[ms]=frame=Place(fx.OwnerActiveAt(ms)&&match.Sample(fx.Player,ms) is {Alive:true} sample?sample:current);
   return frame;
  };
 }
 // Called by World after the dedicated Reyna and Iso layers. No GPU state, scenes, project writes or event mutation occurs here.
 static void AddRecordedKitEffects(List<Part> parts,NativeVfx vfx,ReplayFrame frame,Point3D eye,ICollection<string>? notes)
  =>AddUnclaimedRecordedKitEffects(parts,vfx,frame,eye,notes,null);
 static void AddUnclaimedRecordedKitEffects(List<Part> parts,NativeVfx vfx,ReplayFrame frame,Point3D eye,ICollection<string>? notes,HashSet<RecordedComponent>? claimed)
 {
  if(Environment.GetEnvironmentVariable("MVM_RECORDED_KIT_VFX_OFF")=="1")return;var pack=ReplayPacks.Active;var catalog=KitCatalogFor(pack);var t=frame.TimeMs;var match=MatchData.LoadForPack(pack);
  Func<string?,NativeVfx.MeshData?>? resolveMesh=pack.BuiltIn?null:vfx.RecordedKitMesh;
  var viewer=ViewerSide.Viewer(match,frame);var physicalPov=frame.Pov!=PovKind.None&&frame.PovBodyGuid>0;
  if(notes is not null)foreach(var skip in catalog.Omitted.Where(o=>t>=o.StartMs&&t<o.StartMs+2000))notes.Add($"{skip.Container} / player {skip.Player}: omitted ({skip.Reason})");
  foreach(var window in catalog.Windows)
  {
   if(!window.Active(t))continue;var fx=window.Effect;var actor=window.Actor;var path=fx.Path!;
   if(physicalPov&&viewer==fx.Player||frame.HidesPlayer(fx.Player))continue;
   var age=(t-fx.TimeMs)/1000d;var stopped=age>=window.StopAge;var ally=ViewerSide.Ally(match,viewer,fx.Player);var emitted=new HashSet<string>(StringComparer.Ordinal);
   using var audit=NativeVfx.EnterAudit(AuditClass(path));
   string Side(string particle)=>ally==false&&actor.Alliance.Length>0&&vfx.System(particle+"_FOE") is not null?particle+"_FOE":particle;
   void Spawn(string particle,Func<double,Matrix3D> at,string component,string basis)
   {
    if(claimed?.Contains(new(fx.SourceRowIndex,component))==true)return;
    if(KitSystem(vfx,particle,stopped) is not { } system)return;
    var source=$"{path} / {component} / player {fx.Player}";
    if(notes is not null&&!UntranslatedParticlesOn)foreach(var e in system.Emitters)if(UntranslatedParticle(e) is { } why)notes.Add($"{source} / {e.Name}: omitted ({why})");
    AddSystem(parts,vfx,system,new(at,age,window.StopAge,unchecked((fx.EffectId??0)*7919+fx.Player*31+Stable(component)),source),eye,false,ally,resolveMesh:resolveMesh);
    notes?.Add($"{source}: {window.Basis}; {basis}; {(ally?"ally":"enemy")}");
   }
   foreach(var h in actor.HudParticles.Where(KitHud))
   {
    if((h.Socket??h.AttachPoint) is not {Length:>0} bone){notes?.Add($"{path} / {h.Component}: omitted (native 3P attach bone absent)");continue;}
    if(!emitted.Add(h.Component))continue;
    if(KitBoneOwner(vfx,fx,t,bone,EmitterLocal(h)) is not { } at){notes?.Add($"{path} / {h.Component}: omitted (displayed body bone/socket {bone} unavailable)");continue;}
    Spawn(Side(h.Particle),at,h.Component,"native 3P component on displayed body bone/socket "+bone);
   }
   var components=actor.Components.ToDictionary(c=>c.Name,StringComparer.Ordinal);
   foreach(var c in actor.Components.Where(KitComponent))
   {
    if(!emitted.Add(c.Name))continue;var local=KitComponentLocal(c,components);
    var at=c.Socket is {Length:>0} socket?KitBoneOwner(vfx,fx,t,socket,local):KitActorOwner(match,fx,t,local);
    if(at is null){notes?.Add($"{path} / {c.Name}: omitted (recorded owner transform or native body socket unavailable)");continue;}
    Spawn(Side(c.Particle!),at,c.Name,"native component relative transform; FXC actor attachment reconstructed on recorded owner capsule (native body socket when specified)");
   }
   foreach(var sp in actor.Spawners??[])
   {
    if(!KitName(sp.Component)||!emitted.Add(sp.Component))continue;var particle=ally==true?sp.Ally??sp.Enemy:sp.Enemy??sp.Ally;if(particle is null)continue;
    if(KitActorOwner(match,fx,t,Trs(sp.Offset,sp.RotationDeg,sp.Scale)) is not { } at){notes?.Add($"{path} / {sp.Component}: omitted (recorded owner transform unavailable)");continue;}
    Spawn(particle,at,sp.Component,"native team spawner offset/rotation/scale applied once; FXC actor attachment reconstructed on recorded owner capsule");
   }
   foreach(var sp in KitNamed(vfx,actor))
   {
    if(!emitted.Add("named:"+sp.Component)||NativeVfx.Side(sp,ally) is not { } particle)continue;
    if(KitActorOwner(match,fx,t,Trs(sp.Location,sp.RotationDeg,sp.Scale)) is not { } at){notes?.Add($"{path} / {sp.Component}: omitted (recorded owner transform unavailable)");continue;}
    Spawn(particle,at,sp.Component,"named only by the effect's script; at the middle of the recorded owner (best guess)");
   }
   if(fx.LocationUe is { } location)notes?.Add($"{path}: recorded unclassified location {location}; retained as evidence, not used as a beam target or impact position");
  }
 }
}
