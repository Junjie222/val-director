using System.Numerics;
using System.Windows.Media.Media3D;
using NVector3=System.Numerics.Vector3;
namespace ValorantMvm;

// Authored actors (SceneActors.cs) posed through the recorded players' own animation path. An actor's state carries its shots and
// actions instead of a roster index, so every recorded lookup (weapon states, cosmetics, abilities, gunfire) is skipped for it.
sealed partial class RecordedPlayers
{
 internal sealed record AuthoredActor(long[] Shots,ActorAction[] Actions,string Signature);
 // Muzzle is the gun's barrel tip in native space; Eye and Aim give the line its shots travel along.
 internal sealed record ActorPose(Instance Instance,SceneObject Object,Point3D? Muzzle,Point3D Eye,Vector3D Aim);
 internal const int ActorGuidBase=-1000;
 internal static bool IsActor(Instance instance)=>instance.Guid<=ActorGuidBase;
 internal IReadOnlyList<string> ActorAgents=>[..rigs.Keys.Order(StringComparer.Ordinal)];
 internal IReadOnlyList<string> ActorWeapons=>[..weapons.Keys.Order(StringComparer.Ordinal)];
 static ShotEvents.Shot AuthoredShot(long time,string weapon)=>new(time,-1,-1,-1,weapon,0,"authored",0,null,null,default,0,0,default,[],[]);
 (ShotEvents.Shot Shot,float Seconds,float Weight)[] AuthoredFireLayers(AnimationState state,AuthoredActor actor,Clip fire)
 {
  var layers=new List<(ShotEvents.Shot Shot,float Seconds,float Weight)>();var window=(long)Math.Ceiling(fire.Length*1000);
  var first=Array.BinarySearch(actor.Shots,state.TimeMs-window);if(first<0)first=~first;
  for(var i=first;i<actor.Shots.Length&&actor.Shots[i]<=state.TimeMs;i++)
  {var age=state.TimeMs-actor.Shots[i];var weight=(float)BodyMotion.FireImpulseWeight(age,fire.Length);if(weight>0)layers.Add((AuthoredShot(actor.Shots[i],state.Weapon),age/1000f,weight));}
  var total=layers.Sum(x=>x.Weight);if(total>1)for(var i=0;i<layers.Count;i++){var layer=layers[i];layers[i]=(layer.Shot,layer.Seconds,layer.Weight/total);}return layers.ToArray();
 }
 // The latest reload or equip that has started; it lasts as long as its native clip.
 WeaponAction? AuthoredAction(AnimationState state,AuthoredActor actor)
 {
  for(var i=actor.Actions.Length-1;i>=0;i--)
  {
   var action=actor.Actions[i];if(action.TimeMs>state.TimeMs)continue;var name=action.Kind==ActorSettings.Reload?"Reload":"Equip";var family=state.Weapon=="Compact"?"Compact":Family(state.Weapon);
   if(clips.GetValueOrDefault($"TP_Core_{family}_S0_{name}_UB") is not { } clip)return null;var end=action.TimeMs+(long)(clip.Length*1000);return state.TimeMs<end?new(name,clip,action.TimeMs,end):null;
  }
  return null;
 }
 // Seconds a reload or equip of this weapon lasts, or 0 where the weapon has no such clip.
 internal double ActorActionSeconds(string weapon,string kind)
 {var family=weapon=="Compact"?"Compact":Family(weapon);return clips.GetValueOrDefault($"TP_Core_{family}_S0_{(kind==ActorSettings.Reload?"Reload":"Equip")}_UB")?.Length??0;}
 Part Held(Part p,Matrix4x4 socket)
 {
  var v=new float[p.Vertices.Length];
  for(var i=0;i<v.Length/12;i++){var k=i*12;var point=NVector3.Transform(new NVector3(p.Vertices[k],p.Vertices[k+2],-p.Vertices[k+1])*.01f,socket);var normal=NVector3.TransformNormal(new(p.Vertices[k+3],p.Vertices[k+5],-p.Vertices[k+4]),socket);normal=normal.LengthSquared()>1e-12f?NVector3.Normalize(normal):NVector3.UnitY;Write(v,i,Native(point,100),Native(normal,1),new(p.Vertices[k+6],p.Vertices[k+7],0));}
  return p with{Vertices=v};
 }
 // `o` is the actor object as evaluated at `time` (its keyed position, yaw, aim and crouch); `slot` is its index among the scene objects.
 // The object's point is where the feet stand and its yaw is the facing (local +X forward, as lights and props).
 internal ActorPose? Actor(int slot,SceneObject o,long time,SceneActors.Motion motion)
 {
  if(o.Actor is not { } a||!rigs.TryGetValue(a.Agent,out var rig))return null;var weapon=weapons.ContainsKey(a.Weapon)?a.Weapon:"";var yaw=-o.Yaw;var crouch=Math.Clamp(a.Crouch,0,1);
  var shots=a.Shots is { } s?s as long[]??[..s]:[];var actions=a.Actions is { } x?x as ActorAction[]??[..x]:[];
  var recent=string.Join(',',shots.Where(t=>t<=time&&time-t<4000));var action=actions.LastOrDefault(v=>v.TimeMs<=time);
  var signature=FormattableString.Invariant($"{o.Id}:{weapon}:{motion.Speed:R}:{motion.Direction:R}:{motion.Cycles:R}:{crouch:R}:{a.AimPitch:R}:{recent}:{action?.TimeMs}:{action?.Kind}");
  var sample=new PlayerSample(true,"Authored actor",new Point3D(o.X,o.Y,o.Z+RecordedSecondActor.CapsuleHalfHeightCm),yaw,a.AimPitch,crouch>.5);
  var state=new AnimationState(-1-slot,time,sample,weapon,new BodyMotion.State(motion.Speed,motion.Direction,motion.Cycles,crouch,0),false,0,0,"",1){Actor=new(shots,actions,signature)};
  var (body,socket)=Pose(rig,state);var parts=new List<Part>(body);var guns=0;var selected=WeaponFor(state);
  if(selected.Parts is { } gun)foreach(var p in gun){parts.Add(Held(p,socket));guns++;}
  var current=ActionAt(state);var label=$"{(crouch>.5?"crouch ":"")}{(motion.Speed<12?"idle":motion.Speed<255?"walk":"walk/run blend")} / {(current is null?"locomotion":current.State+" (authored)")} / authored actor, inferred Core graph, phase and additive blending";
  var root=PresentationRoot(state);var radians=-yaw*Math.PI/180;var c=Math.Cos(radians);var sin=Math.Sin(radians);Point3D? muzzle=null;
  if(guns>0&&weaponMuzzles.TryGetValue(weapon,out var tip)){var local=Native(NVector3.Transform(tip,socket),100);muzzle=new(root.X+c*local.X-sin*local.Y,root.Y+sin*local.X+c*local.Y,root.Z+local.Z);}
  var pitch=a.AimPitch*Math.PI/180;var aim=new Vector3D(c*Math.Cos(pitch),sin*Math.Cos(pitch),Math.Sin(pitch));var eye=new Point3D(root.X,root.Y,root.Z+RecordedSecondActor.CapsuleHalfHeightCm+match.EyeOffsetCm-20*crouch);
  return new(new(ActorGuidBase-slot,-1-slot,root,yaw,parts,body.Length,guns,weapon,label,1,false,0,selected.Key,selected.Status),o,muzzle,eye,aim);
 }
}
