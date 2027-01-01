using System.Windows.Media.Media3D;
namespace ValorantMvm;

// What stands at the foot of a long wall: the small emitters that were laid for it, and the effects on the ground below it, one every few metres with
// its X axis along the wall. The systems and the mesh are the ones the class or its script names; which one is for what follows from their names, and
// how close they stand from the length of their mark on the ground, or from the recorded points where the wall has its own: a best guess.
internal static partial class NativeVfxScene
{
 const double WallFootCm=200;const int MostWallFeet=80;
 internal enum WallMoment{Opens,Stands,Goes}
 internal static string? WallFootOf(IEnumerable<string> named,WallMoment moment,bool foe)
 {
  string[] words=moment switch{WallMoment.Opens=>["_Activate"],WallMoment.Stands=>["_Loop","GroundLoop"],_=>["_Outro","GroundExit"]};static string Name(string path)=>path[(path.LastIndexOf('/')+1)..];
  var fit=named.Where(p=>!Name(p).Contains("1P",StringComparison.OrdinalIgnoreCase)&&words.Any(w=>Name(p).Contains(w,StringComparison.OrdinalIgnoreCase))).Order(StringComparer.Ordinal).ToArray();return fit.FirstOrDefault(p=>IsFoe(p)==foe)??fit.FirstOrDefault();
 }
 // The places along the line: the recorded points of a wall that has them on the floor, else every `step` cm.
 internal static (Point3D At,double Along,double Yaw)[] WallFeet(RecordedWall wall,(Point3D At,double Along)[] line,double step)
 {
  var length=line[^1].Along;IEnumerable<double> stops;
  if(wall.OnFloor){var far=0d;var all=new List<double>{0};for(var i=1;i<wall.Points.Length;i++){var d=wall.Points[i].At-wall.Points[i-1].At;far+=Math.Sqrt(d.X*d.X+d.Y*d.Y);all.Add(far);}stops=all;}
  else{var n=Math.Clamp((int)(length/Math.Max(step,50)),1,MostWallFeet);stops=Enumerable.Range(0,n).Select(i=>(i+.5)*length/n);}
  var feet=new List<(Point3D,double,double)>();var k=0;
  foreach(var stop in stops.Take(MostWallFeet))
  {
   while(k<line.Length-2&&line[k+1].Along<stop-1e-6)k++;var a=line[k];var b=line[k+1];var way=b.At-a.At;var part=b.Along-a.Along;feet.Add((a.At+way*(part<1e-6?0:Math.Clamp((stop-a.Along)/part,0,1)),stop,Math.Atan2(way.Y,way.X)*180/Math.PI));
  }
  return[..feet];
 }
 static readonly System.Runtime.CompilerServices.ConditionalWeakTable<NativeVfx.ParticleSystemData,Tuple<double,NativeVfx.ParticleSystemData>> wallFeet=new();
 // How long a system's mark on the ground is along the wall, and the system without its marks: when the wall goes, those are over at once.
 static Tuple<double,NativeVfx.ParticleSystemData> WallFoot(NativeVfx vfx,NativeVfx.ParticleSystemData system)=>wallFeet.GetValue(system,s=>
  new(vfx.Evaluate(s,.02,1).Where(p=>p.Emitter.Decal&&p.Size.Z>25).Select(p=>p.Size.Z*MarkSides).DefaultIfEmpty(WallFootCm).Max(),s with{Emitters=[..s.Emitters.Where(e=>e.Kind!="mesh")]}));
 static void AddWallFoot(List<Part> parts,NativeVfx vfx,NativeVfx.Actor actor,AbilityData.Object o,RecordedWall wall,(Point3D At,double Along)[] line,double from,double to,double gone,double speed,double t,bool? ally,Point3D eye)
 {
  var named=actor.ScriptParticles.Concat(actor.Templates.Values).Distinct().ToArray();if(named.Length==0)return;var foe=ally==false;NativeVfx.ParticleSystemData? Of(WallMoment m)=>WallFootOf(named,m,foe) is { } path?vfx.System(path):null;
  var stands=Of(WallMoment.Stands);var opens=Of(WallMoment.Opens);var goes=Of(WallMoment.Goes);if(stands is null&&opens is null&&goes is null)return;
  var early=Math.Max(0,actor.Scalars.GetValueOrDefault("ActivateVFX_PreWallTime"))*1000;var feet=WallFeet(wall,line,stands is null?WallFootCm:WallFoot(vfx,stands).Item1);
  for(var i=0;i<feet.Length;i++)
  {
   var (place,along,yaw)=feet[i];var way=along/speed*1000;double begins=from+way-early,ends=Math.Max(begins,to+way);var at=Trs((Vector3D)place,new(0,yaw,0),new(1,1,1));var seed=unchecked(o.ActorGuid*7919+i);
   void Play(NativeVfx.ParticleSystemData? system,double start,double stop,string what)
   {if(system is not null&&t>=start)AddSystem(parts,vfx,system,new(_=>at,(t-start)/1000,Math.Max(0,stop-start)/1000,seed,o.ClassPath+" / "+what,fixedTransform:true),eye,false,ally);}
   if(t<begins||t>=ends+gone+4000)continue;
   if(t<ends)Play(stands,begins,ends,"wall ground");else if(stands is not null)Play(WallFoot(vfx,stands).Item2,begins,ends,"wall ground");
   Play(opens,begins,ends,"wall opens");Play(goes,ends,ends+gone,"wall goes");
  }
 }
 // The emitters themselves, from when each was laid until the ability is over, whether the wall is up or not.
 static void AddWallSources(List<Part> parts,NativeVfx vfx,NativeVfx.Actor actor,AbilityData.Object o,RecordedWall wall,double t,bool? ally,Point3D eye)
 {
  if(!wall.OnFloor||t<wall.StartMs||t>=wall.EndMs||actor.ScriptMeshes.FirstOrDefault(m=>!m.Contains("Projectile",StringComparison.OrdinalIgnoreCase)) is not { } path||vfx.Mesh(path) is not { } mesh)return;
  var name=path[(path.LastIndexOf('/')+1)..];var stem=name[..Math.Max(0,name.LastIndexOf('_'))];var own=stem.Length==0?[]:actor.Script.Where(m=>m[(m.LastIndexOf('/')+1)..].StartsWith(stem+"_MI",StringComparison.OrdinalIgnoreCase)).ToArray();
  var side=own.FirstOrDefault(m=>IsFoe(m)==(ally==false))??own.FirstOrDefault();var feet=WallFeet(wall,WallLine(wall),WallFootCm);
  for(var i=0;i<feet.Length&&i<wall.Points.Length;i++)
  {
   if(t<wall.Points[i].TimeMs)continue;var world=Trs((Vector3D)feet[i].At,new(0,feet[i].Yaw,0),new(1,1,1));
   foreach(var section in mesh.Sections)if(vfx.SurfaceFor(side??(section.Slot<mesh.Slots.Length?mesh.Slots[section.Slot]:null)) is { } surface)AddMesh(parts,section,world,surface,1,1,1,1,o.ClassPath+" / wall emitter",eye,false,"component");
  }
 }
}
