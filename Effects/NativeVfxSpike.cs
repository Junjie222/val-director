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
 static void AddSpikeEffects(List<Part> parts,ReplayFrame frame,ICollection<string>? notes)
 {
  if(!Enabled||SpikeLibrary.Off||!SpikeData.Available)return;var running=SpikeEffects(SpikeData.LoadBundled(),frame.TimeMs,13_000).ToArray();if(running.Length==0)return;
  var vfx=NativeVfx.LoadBundled();activeBundle=vfx;var view=View.Of(frame.Camera);activeVfxView=view;using var auditOff=NativeVfx.CacheAuditOff();using var particleScope=BeginParticleSamples(frame,vfx);
  foreach(var (name,at,start) in running)
  {
   if(vfx.ActorFor(name) is not { } actor)continue;var age=(frame.TimeMs-start)/1000d;var life=actor.Scalars.GetValueOrDefault("InitialLifeSpan",10);if(age>=life+TailMs/1000d)continue;
   var place=Trs((Vector3D)at,default,new(1,1,1));notes?.Add($"{name}: recorded place and time");AddActor(parts,vfx,actor,new(_=>place,age,life,(int)(start%1000003),name),age<life,view,false);
  }
 }
}
