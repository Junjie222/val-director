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
   var place=Trs((Vector3D)at,default,new(1,1,1));notes?.Add($"{name}: recorded place and time");AddActor(parts,vfx,actor,new(_=>place,age,life,(int)(start%1000003),name),age<life,view,false);
  }
 }
}
