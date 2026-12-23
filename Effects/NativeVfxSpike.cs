using System.Windows.Media.Media3D;
namespace ValorantMvm;

// The spike's own effects in the world, from the classes of the effect set at the places and times the replay recorded: the explosion and the
// burst of a finished defuse. A set without these classes draws nothing here. Not made: the charge around a ticking spike, which the class
// starts by script at 25, 35, 38 and 41 s, and the projected screen and sparks of the defuser.
static partial class NativeVfxScene
{
 internal const string SpikeDetonation="/Game/GameModes/Bomb/FXC_BombDetonation_TwoStage",SpikeDefused="/Game/GameModes/Bomb/FXC_Bomb_Defused";
 // The class, its place in Unreal's axes and when it started, for everything of the spike that began in the last `reachMs`.
 internal static IEnumerable<(string Class,Point3D At,long StartMs)> SpikeEffects(SpikeData spike,long timeMs,long reachMs)
 {
  bool Runs(long start)=>timeMs>=start&&timeMs-start<reachMs;
  foreach(var e in spike.Exploded)if(Runs(e.TimeMs))yield return(SpikeDetonation,new(e.At.X,e.At.Y,e.At.Z),e.TimeMs);
  foreach(var p in spike.World)if(p.DefusedMs is { } done&&Runs(done))yield return(SpikeDefused,new(p.At.X,p.At.Y,p.At.Z),done);
 }
 // A recorded creature with animations of its own, as the world pass places it: its mesh, its way and the mesh's place on it.
 internal sealed record Creature(string Mesh,Func<double,Matrix3D> At,Matrix3D Component,double Age,double Life,int Guid,string Class);
 internal static Creature? CreatureAt(int guid,long timeMs)
 {
  if(!Enabled||AbilityData.LoadBundled().PresentationWorldObjects.FirstOrDefault(o=>o.ActorGuid==guid&&o.Kind=="ability_pawn"&&timeMs>=o.StartMs&&timeMs<o.EndMsExclusive) is not { } o)return null;
  var vfx=NativeVfx.LoadBundled();if(vfx.ActorFor(o.ClassPath) is not { } actor||actor.Components.FirstOrDefault(c=>c.Visible&&c.Type=="SkeletalMeshComponent"&&c.Mesh is not null&&AbilityCreatures.Has(c.Mesh)) is not { } body)return null;
  var place=Matrix3D.Identity;var part=body;for(var depth=0;part is not null&&depth<9;depth++){place.Append(Trs(part.Location,part.RotationDeg,part.Scale));var parent=part.Parent;part=parent is null?null:actor.Components.FirstOrDefault(c=>c.Name==parent);}
  var spawned=Trs((Vector3D)Ue(o.LocationCm),new(o.PitchDeg,o.YawDeg,o.RollDeg),new(1,1,1));
  return new(body.Mesh!,RecordedPath(vfx,o)??(_=>spawned),place,(timeMs-o.StartMs)/1000d,(o.EndMsExclusive-o.StartMs)/1000d,guid,o.ClassPath);
 }
 // The blast's shells are three emitters of one size that take over from each other (grow, stand, shrink) while their first own parameter runs
 // from -2 up to 1, stays there and falls to -3. That parameter is their strength here: from nothing at -1 to full at 0. Their colour module
 // only holds Cascade's own fading alpha for a new module, which would dim and jump at each hand-over, so it is left out. Best guess: the
 // material's graph is not exported; the picture, the sizes, the times and the parameter are the game's.
 static bool IsShell(NativeVfx.Emitter e)=>e.Material?.EndsWith("/Radianite_Explosion_Dome",StringComparison.Ordinal)==true;
 internal static double ShellStrength(double parameter)=>Math.Clamp(1+parameter,0,1);
 static readonly System.Runtime.CompilerServices.ConditionalWeakTable<NativeVfx.ParticleSystemData,NativeVfx.ParticleSystemData[]> steadyShells=new();
 static void AddShells(List<Part> parts,NativeVfx vfx,NativeVfx.ParticleSystemData system,NativeVfx.Component component,Matrix3D place,double age,double life,int seed,string name,View view)
 {
  // The whole system without that alpha, and its shells alone.
  var steady=steadyShells.GetValue(system,s=>{var all=s.Emitters.Select(e=>IsShell(e)?e with{Modules=[..e.Modules.Where(m=>NativeVfx.Text(m,"type")!="ParticleModuleColorOverLife")]}:e).ToArray();return [s with{Emitters=all},s with{Emitters=[..all.Where(IsShell)]}];});
  var at=Trs(component.Location,component.RotationDeg,component.Scale);at.Append(place);var first=parts.Count;AddSystem(parts,vfx,steady[0],new(_=>at,age,life,seed,name+" / "+component.Name),view,false);
  var strength=new Dictionary<string,double>(StringComparer.Ordinal);foreach(var p in vfx.Evaluate(steady[1],age,seed,life))strength[p.Emitter.Name]=ShellStrength(p.Dynamic is {Length:>0} own?own[0]:1);
  for(var i=parts.Count-1;i>=first;i--)if(parts[i].Surface.Material.EndsWith("/Radianite_Explosion_Dome",StringComparison.Ordinal))
  {var alpha=parts[i].Alpha*(float)strength.GetValueOrDefault(parts[i].Source.Split(" / ")[^1],0);if(alpha<=.001f)parts.RemoveAt(i);else parts[i]=parts[i] with{Alpha=alpha};}
 }
 // Checks only: a made-up record and effect set in place of the open match's.
 internal static (SpikeData Spike,NativeVfx Effects)? SpikeForChecks;
 // Both the raster view (RasterWorld) and the traced one (World) add these.
 static void AddSpikeEffects(List<Part> parts,ReplayFrame frame,ICollection<string>? notes)
 {
  var made=SpikeForChecks;if(made is null&&(!Enabled||SpikeLibrary.Off||!SpikeData.Available))return;var running=SpikeEffects(made?.Spike??SpikeData.LoadBundled(),frame.TimeMs,13_000).ToArray();if(running.Length==0)return;
  var vfx=made?.Effects??NativeVfx.LoadBundled();activeBundle=vfx;var view=View.Of(frame.Camera);activeVfxView=view;using var auditOff=NativeVfx.CacheAuditOff();using var particleScope=BeginParticleSamples(frame,vfx);
  foreach(var (name,at,start) in running)
  {
   if(vfx.ActorFor(name) is not { } actor)continue;var age=(frame.TimeMs-start)/1000d;var life=actor.Scalars.GetValueOrDefault("InitialLifeSpan",10);if(age>=life+TailMs/1000d)continue;
   var place=Trs((Vector3D)at,default,new(1,1,1));notes?.Add($"{name}: recorded place and time");var seed=(int)(start%1000003);
   var shells=actor.Components.Where(c=>c.Visible&&c.Type=="ParticleSystemComponent"&&vfx.System(c.Particle) is { } s&&s.Emitters.Any(IsShell)).ToArray();
   AddActor(parts,vfx,shells.Length==0?actor:actor with{Components=[..actor.Components.Except(shells)]},new(_=>place,age,life,seed,name),age<life,view,false);foreach(var c in shells)AddShells(parts,vfx,vfx.System(c.Particle)!,c,place,age,life,seed,name,view);
  }
 }
}
