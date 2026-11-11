using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Authored actors (SceneActors.cs) join the recorded players' instance list, so the raster, its shadows and prepass and the path
// tracer draw them through the same code. Their shots add a procedural muzzle flash, tracer and contact glint to the shot effects.
sealed partial class GpuWorldRenderer
{
 CompositionSettings? actorsComposition;long actorsCompositionTime=long.MinValue;
 long actorsTime=long.MinValue;SceneKeyAnimation? actorsKeys;SceneObject[] actorsObjects=[];IReadOnlyList<RecordedPlayers.ActorPose> sampledActors=[];
 readonly Dictionary<(int Guid,long Shot,long X,long Y,long Z,long Ax,long Ay,long Az),(double Distance,Vector3D Normal)?> actorShotHits=[];
 internal int LastActorsSampled {get;private set;}
 // The composition a draw or a trace was given: its actors then follow that look instead of the Studio's current one.
 void ActorsFrom(CompositionSettings settings,long time){actorsComposition=settings;actorsCompositionTime=time;}
 internal IReadOnlyList<RecordedPlayers.ActorPose> ActorsAt(ReplayFrame frame)
 {
  LastActorsSampled=0;if(recordedPlayers is null||SceneActors.Off)return [];
  var settings=actorsComposition is { } given&&actorsCompositionTime==frame.TimeMs?given:RenderSettings.CompositionAt(frame.TimeMs);
  if(settings.Objects is not {Count:>0} all)return [];var objects=all.Where(o=>o.Kind=="actor"&&!o.Hidden).ToArray();if(objects.Length==0)return [];
  var keys=RenderSettings.SceneKeys;
  if(actorsTime!=frame.TimeMs||!ReferenceEquals(actorsKeys,keys)||!actorsObjects.AsSpan().SequenceEqual(objects))
  {
   var list=new List<RecordedPlayers.ActorPose>();
   for(var slot=0;slot<all.Count;slot++){var o=all[slot];if(o.Kind!="actor"||o.Hidden)continue;var (shown,motion,_)=SceneActors.Evaluate(keys,o,frame.TimeMs);if(recordedPlayers.Actor(slot,shown,frame.TimeMs,motion) is { } pose)list.Add(pose);}
   actorsTime=frame.TimeMs;actorsKeys=keys;actorsObjects=objects;sampledActors=list;
  }
  LastActorsSampled=sampledActors.Count;return sampledActors;
 }
 // The first map surface along the aim line (render triangles, not collision), cached per shot and rounded pose.
 (double Distance,Vector3D Normal)? ActorShotHit(RecordedPlayers.ActorPose actor,long shot)
 {
  var key=(actor.Instance.Guid,shot,(long)Math.Round(actor.Eye.X/25),(long)Math.Round(actor.Eye.Y/25),(long)Math.Round(actor.Eye.Z/25),(long)Math.Round(actor.Aim.X*500),(long)Math.Round(actor.Aim.Y*500),(long)Math.Round(actor.Aim.Z*500));
  if(actorShotHits.TryGetValue(key,out var cached))return cached;if(actorShotHits.Count>512)actorShotHits.Clear();
  var hit=WorldRays.Current?.Hit(actor.Eye,actor.Aim,ShotEvents.InferredRangeCm);actorShotHits[key]=hit;return hit;
 }
 internal IReadOnlyList<ShotEffectPart> ActorShotGeometry(ReplayFrame frame)
 {
  var actors=ActorsAt(frame);if(actors.Count==0)return [];var parts=new List<ShotEffectPart>();var eye=new Point3D(frame.Camera.X,frame.Camera.Y,frame.Camera.Z);
  foreach(var actor in actors)
  {
   if(actor.Object.Actor is not {ShotEffects:true,Shots:{Count:>0} shots}||actor.Muzzle is not { } muzzle||actor.Instance.Equipment=="Melee"||actor.Instance.IsDead)continue;var aim=actor.Aim;
   for(var i=shots.Count-1;i>=0;i--)
   {
    var age=frame.TimeMs-shots[i];if(age<0)continue;if(age>=ShotEvents.TracerDurationMs)break;var id=actor.Instance.Guid*10000-i;
    if(age<ShotEvents.MuzzleDurationMs)
    {
     var strength=1-(double)age/ShotEvents.MuzzleDurationMs;var outer=new ShotMeshBuilder();outer.Flash(muzzle,aim,26*(.7+.3*strength),7*(.55+.45*strength),i,eye);parts.Add(outer.Part(ShotPalette(1,strength),"muzzle",id,false));
     var core=new ShotMeshBuilder();core.Flash(muzzle,aim,15,3.1,i,eye);parts.Add(core.Part(ShotPalette(0,strength),"muzzle-core",id,false));
    }
    var hit=ActorShotHit(actor,shots[i]);var distance=hit?.Distance??ShotEvents.InferredRangeCm;var end=actor.Eye+aim*distance;var tracer=(double)age/ShotEvents.TracerDurationMs;
    var path=new ShotEvents.BulletPath(0,actor.Eye,end,aim,false,[]);var head=Math.Min(distance,Math.Max(170,distance*(.18+tracer*1.8)));var tail=Math.Max(65,head-Math.Min(650,distance*.65));
    if(head>tail){var beam=new ShotMeshBuilder();beam.Tube(ShotTracerPoint(path,muzzle,tail),ShotTracerPoint(path,muzzle,head),.9);parts.Add(beam.Part(ShotPalette(2,1-tracer*.8),"tracer",id,false));}
    if(age<ShotEvents.ObjectImpactDurationMs&&hit is { } surface)
    {
     var phase=(double)age/ShotEvents.ObjectImpactDurationMs;var normal=surface.Normal;var tangent=Vector3D.CrossProduct(normal,Math.Abs(normal.Z)>.9?new(0,1,0):new(0,0,1));tangent.Normalize();var bitangent=Vector3D.CrossProduct(tangent,normal);var centre=end+normal*.3;var spark=new ShotMeshBuilder();
     for(var k=0;k<3;k++){var angle=k*Math.PI*2/3+i*.23;var radial=tangent*Math.Cos(angle)+bitangent*Math.Sin(angle);spark.SoftParticle(centre+radial*(phase*1.4),eye,radial,.45,1.7-phase*.6);}
     parts.Add(spark.Part(ShotPalette(3,1-phase),"impact",id,false));
    }
   }
  }
  return parts;
 }
}
