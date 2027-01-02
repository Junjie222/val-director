using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Authored actors (SceneActors.cs) join the recorded players' instance list, so the raster, its shadows and prepass and the path
// tracer draw them through the same code. Their shots add a procedural muzzle flash, tracer and contact glint to the shot effects.
sealed partial class GpuWorldRenderer
{
 CompositionSettings? actorsComposition;long actorsCompositionTime=long.MinValue;
 double actorsTime=double.NaN;SceneKeyAnimation? actorsKeys;SceneObject[] actorsObjects=[];IReadOnlyList<RecordedPlayers.ActorPose> sampledActors=[];SceneActors.Previewed? actorsPreview;
 readonly Dictionary<(int Guid,long Shot,long X,long Y,long Z,long Ax,long Ay,long Az),(double Distance,Vector3D Normal)?> actorShotHits=[];
 internal int LastActorsSampled {get;private set;}
 // The composition a draw or a trace was given: its actors then follow that look instead of the Studio's current one.
 void ActorsFrom(CompositionSettings settings,long time){actorsComposition=settings;actorsCompositionTime=time;}
 internal IReadOnlyList<RecordedPlayers.ActorPose> ActorsAt(ReplayFrame frame)
 {
  LastActorsSampled=0;if(recordedPlayers is null||SceneActors.Off)return [];
  var sampleTime=frame.SampleTimeMs;
  var settings=actorsComposition is { } given&&actorsCompositionTime==frame.TimeMs?given:RenderSettings.SceneKeys.Sample(RenderSettings.Composition,sampleTime);
  if(settings.Objects is not {Count:>0} all)return [];var objects=all.Where(o=>o.Kind=="actor"&&!o.Hidden&&o.Opacity>0.001&&o.Id!=frame.ActorView?.Id).ToArray();if(objects.Length==0)return [];
  var keys=RenderSettings.SceneKeys;
  if(actorsTime!=sampleTime||!ReferenceEquals(actorsKeys,keys)||!ReferenceEquals(actorsPreview,SceneActors.Preview)||!actorsObjects.AsSpan().SequenceEqual(objects))
  {
   var list=new List<RecordedPlayers.ActorPose>();
   for(var slot=0;slot<all.Count;slot++){var o=all[slot];if(o.Kind!="actor"||o.Hidden||o.Opacity<=0.001||o.Id==frame.ActorView?.Id)continue;var (shown,motion,_)=SceneActors.Evaluate(keys,o,sampleTime);if(recordedPlayers.Actor(slot,shown,frame.TimeMs,motion) is { } pose)list.Add(o.Opacity<0.999?pose with{Instance=pose.Instance with{Opacity=pose.Instance.Opacity*(float)Math.Clamp(o.Opacity,0,1)}}:pose);}
   actorsTime=sampleTime;actorsKeys=keys;actorsPreview=SceneActors.Preview;actorsObjects=objects;sampledActors=list;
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
  var actors=ActorsAt(frame);var parts=new List<ShotEffectPart>();var eye=new Point3D(frame.Camera.X,frame.Camera.Y,frame.Camera.Z);
  if(frame.ActorView is { } av&&av.Weapon!="Melee")
  {
   if(av.RecentTracers is {Length:>0} recorded)
   {
    for(var i=recorded.Length-1;i>=0;i--)
    {
     var tr=recorded[i];
     var age=frame.TimeMs-tr.TimeMs;if(age<0)continue;if(age>=ActorTracerVaporDurationMs)break;
     var startPt=new Point3D(tr.StartX,tr.StartY,tr.StartZ);
     var endPt=new Point3D(tr.EndX,tr.EndY,tr.EndZ);
     var delta=endPt-startPt;var dist=delta.Length;if(dist<8)continue;
     var dir=delta/dist;
     Vector3D? normal=null;
     if(tr.Impact)
     {
      var surf=WorldRays.Current?.Hit(startPt,dir,dist+25);
      normal=surf?.Normal??(-dir);
     }
     var id=-900000-(int)(tr.TimeMs&0x7ffff);
     AddRealisticActorTracer(parts,startPt,startPt,endPt,eye,age,id,true,tr.Impact,normal);
    }
   }
   else if(av.RecentShots.Length>0)
   {
    var basis=NativeStage.CameraBasis(frame.Camera);var right=Vector3D.CrossProduct(basis.Forward,basis.Up);right.Normalize();
    var povOrigin=eye+basis.Forward*42+right*10-basis.Up*9;
    for(var i=av.RecentShots.Length-1;i>=0;i--)
    {
     var age=frame.TimeMs-av.RecentShots[i];if(age<0)continue;if(age>=ActorTracerVaporDurationMs)break;
     var hit=WorldRays.Current?.Hit(eye,basis.Forward,ShotEvents.InferredRangeCm);var distance=hit?.Distance??ShotEvents.InferredRangeCm;var end=eye+basis.Forward*distance;
     var id=-900000-i;
     AddRealisticActorTracer(parts,povOrigin,eye,end,eye,age,id,false,hit is not null,hit?.Normal);
    }
   }
  }
  if(actors.Count==0)return parts;
  foreach(var actor in actors)
  {
   if(actor.Object.Actor is not {ShotEffects:true,Shots:{Count:>0} shots}||actor.Muzzle is not { } muzzle||actor.Instance.Equipment=="Melee"||actor.Instance.IsDead)continue;var aim=actor.Aim;
   for(var i=shots.Count-1;i>=0;i--)
   {
    var age=frame.TimeMs-shots[i];if(age<0)continue;if(age>=ActorTracerVaporDurationMs)break;var id=actor.Instance.Guid*10000-i;
    if(age<ShotEvents.MuzzleDurationMs)
    {
     var strength=1-(double)age/ShotEvents.MuzzleDurationMs;var outer=new ShotMeshBuilder();outer.Flash(muzzle,aim,26*(.7+.3*strength),7*(.55+.45*strength),i,eye);parts.Add(outer.Part(ShotPalette(1,strength),"muzzle",id,false));
     var core=new ShotMeshBuilder();core.Flash(muzzle,aim,15,3.1,i,eye);parts.Add(core.Part(ShotPalette(0,strength),"muzzle-core",id,false));
    }
    var hit=ActorShotHit(actor,shots[i]);var distance=hit?.Distance??ShotEvents.InferredRangeCm;var end=actor.Eye+aim*distance;
    AddRealisticActorTracer(parts,muzzle,actor.Eye,end,eye,age,id,false,hit is not null,hit?.Normal);
   }
  }
  return parts;
 }
}
