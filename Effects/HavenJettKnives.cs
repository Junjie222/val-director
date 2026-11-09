using System.Numerics;
using System.Windows.Media.Media3D;
using NVector3=System.Numerics.Vector3;
using NQuaternion=System.Numerics.Quaternion;
namespace ValorantMvm;

// Blade Storm knives in flight. Recorded: each throw's FXC clock, owner, firing origin (FXC.FinalLocation) and view, and the victim of a
// dagger kill. The native class is a Projectile_Gun whose flight is its tracer (Tracer_Wushu_X_Dagger_Production: Wushu_X_TrailBeam beam,
// Wushu_X_TrailMesh after-images, PostImpactLife 0.2 s). INFERRED and labelled: the flight speed, a non-lethal throw's end (first map
// surface or range along the owner's view, since non-lethal dagger points are not linked here) and the right-click fan. MVM_JETT_KNIVES_OFF=1 removes it.
internal static class HavenJettKnives
{
 internal const string Agent="Wushu",ThrowPrefix="/Game/Characters/Wushu/S0/Ability_X/FXC_Wushu_X_DaggerThrow",ThrowAll=ThrowPrefix+"All";
 internal const string TrailBeam="/Game/Characters/Wushu/S0/VFX/Ability_X/Wushu_X_TrailBeam",TrailMesh="/Game/Characters/Wushu/S0/VFX/Ability_X/Wushu_X_TrailMesh";
 internal const double FlightCmPerSecond=6000,RangeCm=6000,PostImpactSeconds=.2,StartOffsetCm=45;
 static readonly double[] FanDegrees=[-6,-3,0,3,6];
 internal const int GuidBase=900_000_000;
 internal sealed record Knife(int Index,int Player,long StartMs,int Slot,Point3D Start,Point3D End,int? Victim,bool Fan,string EndBasis)
 {
  internal double FlightSeconds=>(End-Start).Length/FlightCmPerSecond;
  internal long EndMs=>StartMs+(long)Math.Ceiling((FlightSeconds+PostImpactSeconds)*1000);
  internal bool Active(long t)=>t>=StartMs&&t<EndMs;
  internal Point3D At(double seconds){var s=Math.Clamp(seconds/Math.Max(1e-3,FlightSeconds),0,1);return Start+(End-Start)*s;}
 }
 static readonly object gate=new();static ReplayPack? builtPack;static WorldRays? builtRays;static IReadOnlyList<Knife> built=[];static readonly Dictionary<int,RecordedPlayers.Part[]> baked=[];
 internal static bool Enabled=>RecordedAbilityEffects.Available&&Environment.GetEnvironmentVariable("MVM_JETT_KNIVES_OFF")!="1";
 // Rebuilt when the replay or the loaded map changes, because a miss ends on that map's first surface.
 internal static IReadOnlyList<Knife> All()
 {
  if(!Enabled)return [];
  lock(gate)
  {
   var pack=ReplayPacks.Active;var rays=WorldRays.Current;
   if(!ReferenceEquals(pack,builtPack)||!ReferenceEquals(rays,builtRays)){built=Build(RecordedAbilityEffects.LoadBundled().Effects,MatchData.LoadBundled(),rays);builtPack=pack;builtRays=rays;baked.Clear();}
   return built;
  }
 }
 internal static IReadOnlyList<Knife> Build(IReadOnlyList<RecordedAbilityEffects.Effect> effects,MatchData match,WorldRays? rays)
 {
  var result=new List<Knife>();
  foreach(var fx in effects.Where(e=>e.Path.StartsWith(ThrowPrefix,StringComparison.Ordinal)))
  {
   if(fx.Player<0||fx.Player>=match.Players.Count||!fx.OwnerActiveAt(fx.TimeMs)||match.Sample(fx.Player,fx.TimeMs) is not {Alive:true} owner)continue;
   var origin=fx.FinalLocationUe is{Length:3} p?new Point3D(p[0],-p[1],p[2]):owner.NativeRootCm+new Vector3D(0,0,76);var all=fx.Path==ThrowAll;
   var kill=all?null:match.Kills.FirstOrDefault(k=>k.Killer==fx.Player&&fx.OwnerActiveAt(k.TimeMs)&&Math.Abs(k.TimeMs-fx.TimeMs)<=40&&k.Weapon.Contains("Dagger",StringComparison.Ordinal));
   var slot=all?0:int.TryParse(fx.Path[ThrowPrefix.Length..],out var number)?number:1;
   Vector3D View(double yawOffset){var yaw=(owner.ViewYawDeg+yawOffset)*Math.PI/180;var pitch=owner.ViewPitchDeg*Math.PI/180;return new(Math.Cos(pitch)*Math.Cos(yaw),-Math.Cos(pitch)*Math.Sin(yaw),Math.Sin(pitch));}
   void Add(Vector3D direction,int knife,Point3D? end,int? victim,string basis)
   {
    direction.Normalize();var start=origin+direction*StartOffsetCm;Point3D stop;
    if(end is { } target)stop=target;
    else if(rays?.First(start,direction,RangeCm) is { } free){stop=start+direction*free;basis="first map surface along the owner's view (inferred)";}
    else stop=start+direction*RangeCm;
    if((stop-start).LengthSquared<1)return;result.Add(new(result.Count,fx.Player,fx.TimeMs,knife,start,stop,victim,all,basis));
   }
   if(kill is not null&&match.Sample(kill.Victim,Math.Max(0,kill.TimeMs-1)) is {Alive:true} victim)
   {var target=victim.NativeRootCm+new Vector3D(0,0,kill.Headshot?62:25);Add(target-origin,slot,target,kill.Victim,"recorded dagger kill: victim position; hit height inferred");}
   else if(all){for(var i=0;i<FanDegrees.Length;i++)Add(View(FanDegrees[i]),i+1,null,null,"range along the owner's view; right-click fan inferred");}
   else Add(View(0),slot,null,null,"range along the owner's view (inferred)");
  }
  return result.OrderBy(k=>k.StartMs).ThenBy(k=>k.Index).ToArray();
 }
 // Native knife mesh, centred, with its blade pointing along the flight. Which end is the tip is inferred from the mesh (the handle holds more vertices).
 static RecordedPlayers.Part[] Baked(Knife knife,RecordedPlayers.Part[] source)
 {
  lock(gate)
  {
   if(baked.TryGetValue(knife.Index,out var found))return found;
   var all=source.SelectMany(p=>Enumerable.Range(0,p.Vertices.Length/12).Select(i=>new NVector3(p.Vertices[i*12],p.Vertices[i*12+1],p.Vertices[i*12+2]))).ToArray();
   var min=all.Aggregate(new NVector3(float.MaxValue),NVector3.Min);var max=all.Aggregate(new NVector3(float.MinValue),NVector3.Max);var center=(min+max)/2;var size=max-min;
   var axis=size.X>=size.Y&&size.X>=size.Z?NVector3.UnitX:size.Y>=size.Z?NVector3.UnitY:NVector3.UnitZ;var mean=all.Aggregate(NVector3.Zero,(a,b)=>a+b)/all.Length;if(NVector3.Dot(mean-center,axis)>0)axis=-axis;
   var d=knife.End-knife.Start;d.Normalize();var forward=new NVector3((float)d.X,(float)d.Y,(float)d.Z);var turn=Rotation(axis,forward);
   found=source.Select(p=>
   {
    var v=(float[])p.Vertices.Clone();for(var k=0;k<v.Length;k+=12)
    {var q=NVector3.Transform(new NVector3(v[k],v[k+1],v[k+2])-center,turn);var n=NVector3.Transform(new NVector3(v[k+3],v[k+4],v[k+5]),turn);v[k]=q.X;v[k+1]=q.Y;v[k+2]=q.Z;v[k+3]=n.X;v[k+4]=n.Y;v[k+5]=n.Z;}
    return p with{Vertices=v};
   }).ToArray();baked[knife.Index]=found;return found;
  }
 }
 static NQuaternion Rotation(NVector3 from,NVector3 to)
 {
  var dot=Math.Clamp(NVector3.Dot(from,to),-1,1);if(dot>.9999f)return NQuaternion.Identity;
  if(dot<-.9999f){var other=MathF.Abs(from.X)<.9f?NVector3.UnitX:NVector3.UnitY;return NQuaternion.CreateFromAxisAngle(NVector3.Normalize(NVector3.Cross(from,other)),MathF.PI);}
  return NQuaternion.CreateFromAxisAngle(NVector3.Normalize(NVector3.Cross(from,to)),MathF.Acos(dot));
 }
 internal static IReadOnlyList<RecordedPlayers.Instance> Sample(long timeMs)
 {
  if(!Enabled)return [];var knives=All();if(knives.Count==0)return [];
  List<RecordedPlayers.Instance>? result=null;
  foreach(var knife in knives)
  {
   if(knife.StartMs>timeMs)break;if(!knife.Active(timeMs))continue;
   if(ThirdPersonAbilityAttachments.StaticKnifeParts() is not{Length:>0} source)return [];
   (result??=[]).Add(new(GuidBase+knife.Index,-1,knife.At((timeMs-knife.StartMs)/1000d),0,Baked(knife,source),source.Length,0,ThrowPrefix+knife.Slot,"jett_knife_native_mesh_inferred_flight"));
  }
  return result??[];
 }
}

internal static partial class NativeVfxScene
{
 // Native tracer systems on the knife's own path: the beam runs from the throw to the knife, the after-images ride the knife.
 static void AddJettKnifeTrails(List<Part> parts,NativeVfx vfx,ReplayFrame frame,Point3D eye,ICollection<string>? notes)
 {
  if(!HavenJettKnives.Enabled)return;var t=frame.TimeMs;var match=MatchData.LoadBundled();var viewer=frame.PovCharacterGuid>0?match.IndexOfGuid(frame.PovCharacterGuid):match.RecordingPlayer;
  foreach(var knife in HavenJettKnives.All())
  {
   if(knife.StartMs>t)break;if(!knife.Active(t)||frame.HidesPlayer(knife.Player))continue;var age=(t-knife.StartMs)/1000d;var ally=ViewerAllyOverride??match.SameTeam(viewer,knife.Player);var source=$"Jett knife {knife.Index} / player {knife.Player}";
   var rotation=Rotator(Ue(knife.End-knife.Start));var seed=unchecked(knife.Index*7919+knife.Player*31);
   Matrix3D Along(double s)=>Trs((Vector3D)Ue(knife.At(s)),rotation,new(1,1,1));var startFrame=Trs((Vector3D)Ue(knife.Start),rotation,new(1,1,1));
   if(vfx.System(HavenJettKnives.TrailBeam) is { } beam)AddSystem(parts,vfx,beam,new(_=>startFrame,age,knife.FlightSeconds,seed,source+" / beam",s=>Ue(knife.At(s))),eye,false,ally);
   if(vfx.System(HavenJettKnives.TrailMesh) is { } images)AddSystem(parts,vfx,images,new(Along,age,knife.FlightSeconds,seed+1,source+" / after-images"),eye,false,ally);
   notes?.Add($"{source}: recorded throw clock; {knife.EndBasis}; flight speed inferred");
  }
 }
}
