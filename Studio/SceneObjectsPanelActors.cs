using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
namespace ValorantMvm;

// Actors in Properties > Objects: the Add button and the selected actor's collapsible sections (Identity, Pathing,
// Transform & Pose, Combat & Actions, Performance). SceneActors.cs holds the model and ActorPathing solver.
sealed partial class SceneObjectsPanel
{
 internal const double ActorCrouchSpeed=ActorPathing.CrouchSpeedCmS,ActorWalkSpeed=ActorPathing.WalkSpeedCmS,ActorRunSpeed=ActorPathing.RunSpeedCmS;
 internal static int ActorBurstCount {get;set;}=5;
 internal static ActorGait ActorPathGaitChoice {get;set;}=ActorGait.Walk;
 internal static double ActorPathSpeedChoice {get;set;}=ActorWalkSpeed;
 internal static double ActorPathCurveChoice {get;set;}=ActorPathing.DefaultCurve;
 static readonly Dictionary<string,bool> actorSections=new(StringComparer.Ordinal)
 {
  ["ActorIdentitySection"]=true,
  ["ActorPathingSection"]=true,
  ["ActorTransformSection"]=false,
  ["ActorActionsSection"]=true,
  ["ActorPerformanceSection"]=false
 };
 string? drawingActorId;
 internal bool DrawingActorPath=>drawingActorId is not null&&drawingActorId==selected&&Selected?.Kind=="actor";
 // Paused death preview: plays the death fall smoothly at ~60 Hz while paused, holding the fallen pose until the playhead moves or playback starts.
 DispatcherTimer? deathTimer;readonly Stopwatch deathClock=new();SceneActors.Previewed? deathPreview;string? deathPreviewActorId,deathPreviewClip;long deathPreviewTimeMs;double deathPreviewLength;bool deathHooksWired,deathPreviewAuthored;
 static Dictionary<string,double>? deathLengths;
 static RecordedPlayers? Bodies=>RecordedPlayers.Available?RecordedPlayers.LoadBundled():null;
 void AddActorButtons(Panel body)=>Props.Buttons(body,"Actor",Props.Command("Add actor","ObjectAddActor",()=>AddActor(),"Stand an agent holding a gun on the floor in front of the camera, facing you. Path it across the map or add shots and animations at the playhead."));
 // The floor under a point (render geometry), or the point itself where there is none within reach.
 static Point3D OnFloor(Point3D p)=>ActorPathing.OnFloor(WorldRays.Current,p);
 internal static Point3D? GroundPointFromRay(Point3D eye,Vector3D ray)=>ActorPathing.GroundPointFromRay(WorldRays.Current,eye,ray);
 // Where the camera looks: the first surface along its view, stepped off a wall and dropped to the floor.
 Point3D? ViewPoint()
 {
  var c=camera();return GroundPointFromRay(new(c.X,c.Y,c.Z),NativeStage.CameraBasis(c).Forward);
 }
 internal SceneObject? AddActor(string? agent=null,string? weapon=null)
 {
  if(Bodies is not { } bodies||bodies.ActorAgents.Count==0){Message?.Invoke("No agent bodies are loaded for this replay.");return null;}
  var c=camera();var p=OnFloor(new Point3D(c.X,c.Y,c.Z)+NativeStage.CameraBasis(c).Forward*350);
  var recorder=match.Players.Count>0?match.Players[Math.Clamp(match.RecordingPlayer,0,match.Players.Count-1)].AgentCodename:null;
  agent??=recorder is not null&&bodies.ActorAgents.Contains(recorder)?recorder:bodies.ActorAgents[0];weapon??=bodies.ActorWeapons.Contains("AK")?"AK":bodies.ActorWeapons.FirstOrDefault()??"AK";
  var o=new SceneObject{Kind="actor",Name=AgentDisplayNames.Name(agent)+" actor",Actor=new(){Agent=agent,Weapon=weapon},X=p.X,Y=p.Y,Z=p.Z,Yaw=CameraMath.Wrap(Math.Atan2(c.Y-p.Y,c.X-p.X)*180/Math.PI)};
  AddObject(o);return RenderSettings.Composition.Objects?.FirstOrDefault(x=>x.Id==o.Id);
 }
 void EditActor(Func<ActorSettings,ActorSettings> change,object? gesture=null)=>Edit(o=>o.Actor is { } a?o with{Actor=change(a)}:o,gesture);
 internal void ActorShoot(int count)
 {if(Selected?.Actor is not { } a)return;StopDeathPreview();var t=binding.Time;EditActor(v=>v with{Shots=SceneActors.WithShots(v.Shots,t,Math.Clamp(count,1,200),SceneActors.ShotIntervalMs(v.Weapon))});Message?.Invoke(count==1?$"{SceneActors.WeaponName(a.Weapon)} shot at {TimelineInk.Clock(t)}.":$"{count} shots from {TimelineInk.Clock(t)}.");}
 internal void ActorAct(string kind)
 {
  if(Selected?.Actor is not { } a)return;StopDeathPreview();var t=binding.Time;var seconds=Bodies?.ActorActionSeconds(a.Weapon,kind)??0;
  if(seconds<=0){Message?.Invoke($"The {SceneActors.WeaponName(a.Weapon)} has no {kind} animation in this build.");return;}
  EditActor(v=>v with{Actions=SceneActors.WithAction(v.Actions,t,kind)});Message?.Invoke($"{(kind==ActorSettings.Reload?"Reload":"Equip")} at {TimelineInk.Clock(t)} ({seconds:0.0} s).");
 }
 internal void ActorJump(){if(Selected?.Actor is null)return;StopDeathPreview();var t=binding.Time;EditActor(v=>v with{Actions=SceneActors.WithAction(v.Actions,t,ActorSettings.Jump)});Message?.Invoke($"Jump at {TimelineInk.Clock(t)}.");}
 // The death is the end of the performance: the actor falls where it stands and stays down. A new death replaces the earlier one,
 // and immediately previews the fall in the viewport even while paused.
 internal void ActorDie(string clip)
 {
  if(Selected is not {Kind:"actor",Actor:{ } a} o)return;var t=binding.Time;
  EditActor(v=>v with{Actions=SceneActors.WithAction(v.Actions,t,ActorSettings.Death,clip)});
  StartDeathPreview(o.Id,a.Agent,a.Weapon,clip,t,authored:true);
  Message?.Invoke($"Death at {TimelineInk.Clock(t)}: {SceneActors.DeathName(clip)}.");
 }
 internal void ActorPreviewDeath(string clip)
 {
  if(Selected is not {Kind:"actor",Actor:{ } a} o)return;
  StartDeathPreview(o.Id,a.Agent,a.Weapon,clip,binding.Time,authored:false);
  Message?.Invoke($"Previewing death: {SceneActors.DeathName(clip)}.");
 }
 double DeathClipSeconds(string agent,string weapon,string clip)
 {
  if(deathLengths is null&&Bodies is { } bodies)
  {
   deathLengths=new(StringComparer.Ordinal);
   foreach(var e in bodies.ActorLibrary(agent,weapon))if(e.Action==ActorSettings.Death&&e.Clip is not null)deathLengths[e.Clip]=e.Seconds;
  }
  return deathLengths is not null&&deathLengths.TryGetValue(clip,out var s)&&s>0?s:2.5;
 }
 void EnsureDeathHooks()
 {
  if(deathHooksWired)return;deathHooksWired=true;
  Unloaded+=(s,e)=>StopDeathPreview();
  IsEnabledChanged+=(s,e)=>{if(!IsEnabled)StopDeathPreview();};
 }
 void StartDeathPreview(string actorId,string agent,string weapon,string clip,long atMs,bool authored)
 {
  EnsureDeathHooks();
  if(!IsEnabled)return;
  deathPreviewActorId=actorId;deathPreviewClip=clip;deathPreviewTimeMs=atMs;deathPreviewAuthored=authored;
  deathPreviewLength=Math.Clamp(DeathClipSeconds(agent,weapon,clip),.8,6);
  deathClock.Restart();
  deathPreview=new(actorId,ActorSettings.Death,clip,0,deathPreviewLength,atMs);
  SceneActors.Preview=deathPreview;
  if(deathTimer is null)
  {
   deathTimer=new(DispatcherPriority.Render){Interval=TimeSpan.FromMilliseconds(16)};
   deathTimer.Tick+=(s,e)=>TickDeathPreview();
  }
  deathTimer.Interval=TimeSpan.FromMilliseconds(16);
  deathTimer.Start();
  PaintPreview?.Invoke();
 }
 bool DeathPreviewValid()
 {
  if(deathPreviewActorId is null||!IsEnabled||binding.Time!=deathPreviewTimeMs||Selected?.Id!=deathPreviewActorId)return false;
  if(!ReferenceEquals(SceneActors.Preview,deathPreview))return false;
  if(deathPreviewAuthored&&Selected?.Actor?.Actions?.Any(x=>x.Kind==ActorSettings.Death&&x.TimeMs==deathPreviewTimeMs&&x.Clip==deathPreviewClip)!=true)return false;
  return true;
 }
 void TickDeathPreview()
 {
  if(!DeathPreviewValid()){StopDeathPreview();return;}
  var elapsed=deathClock.Elapsed.TotalSeconds;
  var shown=Math.Min(elapsed,deathPreviewLength);
  if(deathPreview is not null&&Math.Abs(deathPreview.Seconds-shown)>1e-4)
  {
   deathPreview=new(deathPreviewActorId!,ActorSettings.Death,deathPreviewClip,shown,deathPreviewLength,deathPreviewTimeMs);
   SceneActors.Preview=deathPreview;
   PaintPreview?.Invoke();
  }
  if(elapsed>=deathPreviewLength&&deathTimer is not null)
  {
   // Hold the fallen pose while paused, polling lightly so any seek, play or edit clears it immediately.
   deathTimer.Interval=TimeSpan.FromMilliseconds(80);
  }
 }
 internal void StopDeathPreview()
 {
  deathTimer?.Stop();deathClock.Reset();
  var wasOurs=deathPreview is not null&&ReferenceEquals(SceneActors.Preview,deathPreview);
  deathPreview=null;deathPreviewActorId=null;deathPreviewClip=null;
  if(wasOurs){SceneActors.Preview=null;PaintPreview?.Invoke();}
 }
 internal static string ActorPresetChoice {get;set;}="flinch-body-front";
 // The animation library (AnimationLibrary.cs) opens beside the selected actor; it reads the action chosen in the list to replace it.
 internal event Action? AnimationsRequested,ActionChosen;internal long Now=>binding.Time;internal ActorAction? ActorChosenAction {get;private set;}
 // Adds an animation at the playhead, or in place of `replace` at that one's time. `seconds` is how long it is held or repeated.
 internal bool ActorPerform(AnimationCatalog.Entry entry,double seconds,ActorAction? replace=null)
 {
  if(Selected?.Actor is not { } a)return false;var t=replace?.TimeMs??binding.Time;if(replace is not null&&a.Actions?.Contains(replace)!=true){Message?.Invoke("That animation is no longer in the list.");return false;}
  long? end=entry.Stretches&&Math.Abs(seconds-entry.Seconds)>.01?t+Math.Max(1,(long)Math.Round(seconds*1000)):null;
  EditActor(v=>v with{Actions=SceneActors.WithAction(replace is null?v.Actions:v.Actions?.Where(x=>x!=replace).ToArray(),t,entry.Action,entry.Clip,end)});
  if(Selected?.Actor?.Actions?.FirstOrDefault(x=>x.TimeMs==t&&x.Kind==entry.Action&&x.Clip==entry.Clip) is not { } added)return false;ActorChosenAction=added;Refresh();Message?.Invoke($"{entry.Label} at {TimelineInk.Clock(t)} ({(end is null?entry.Seconds:seconds):0.0} s).");return true;
 }
 internal void ActorPlay(string key)
 {
  if(Selected?.Actor is not { } a)return;StopDeathPreview();var t=binding.Time;var seconds=Bodies?.ActorPresetSeconds(a.Weapon,key)??0;
  if(seconds<=0){Message?.Invoke($"The {SceneActors.WeaponName(a.Weapon)} cannot play that animation in this build.");return;}
  EditActor(v=>v with{Actions=SceneActors.WithAction(v.Actions,t,ActorSettings.Play,key)});Message?.Invoke($"{SceneActors.PresetName(key)} at {TimelineInk.Clock(t)} ({seconds:0.0} s).");
 }
 // Keys the crouch at the playhead: the value it has now, then down (or up) 0.18 s later.
 internal void ActorCrouch(double target)
 {
  if(Shown is not {Kind:"actor",Actor:{ } a} o)return;StopDeathPreview();var start=binding.Time;var token=new object();var id=ObjectKeyCatalog.Id(o.Id,"actor-crouch");
  try{binding.Editor.Put([(id,[a.Crouch])],start,null,token,null,SceneKeyEase.Linear);binding.Editor.Put([(id,[target])],start+180,target>0?"Actor crouches.":"Actor stands up.",token,null,SceneKeyEase.Linear);}
  catch(Exception e)when(e is InvalidDataException or ArgumentException){Message?.Invoke(e.Message);return;}
  Refresh();Changed?.Invoke();Message?.Invoke(binding.Editor.LastMessage);
 }
 internal void ActorRemove(SceneActors.Event e){StopDeathPreview();EditActor(v=>SceneActors.Without(v,e));Message?.Invoke($"{e.Label} at {TimelineInk.Clock(e.TimeMs)} removed.");}
 internal static string ActorDeathChoice {get;set;}=RecordedPlayers.ActorDefaultDeath;
 internal void ActorClear(bool fromPlayhead)
 {
  StopDeathPreview();
  var t=binding.Time;EditActor(v=>v with{Shots=fromPlayhead&&v.Shots?.Where(x=>x<t).ToArray() is {Length:>0} shots?shots:null,Actions=fromPlayhead&&v.Actions?.Where(x=>x.TimeMs<t).ToArray() is {Length:>0} actions?actions:null});
  Message?.Invoke(fromPlayhead?"Shots and actions from the playhead on removed.":"Every shot and action removed.");
 }

 // ---- Pathing (GTA 6 Director-style floor-hugging, obstacle-avoiding, multi-waypoint route builder)

 internal void SeekTo(long timeMs)=>binding.Seek(timeMs);
 internal ActorPathing.RouteSnapshot? SelectedActorRoute()=>Selected is {Kind:"actor"} o?ActorPathing.InspectRoute(binding.Editor,RenderSettings.SceneKeys,o):null;
 internal Point3D? ActorPathAnchor()
 {
  if(Shown is not {Kind:"actor"} o)return null;
  var times=ActorPositionKeyTimes(o.Id);
  if(times.Length>0){var p=SceneActors.Place(RenderSettings.SceneKeys,o,times[^1]);return new(p.X,p.Y,p.Z);}
  return new(o.X,o.Y,o.Z);
 }
 internal void StartActorPathTool()
 {
  if(Selected is not {Kind:"actor"} o){Message?.Invoke("Select an actor first.");return;}
  CancelPick();drawingActorId=o.Id;Refresh();SelectionChanged?.Invoke();
  Message?.Invoke($"Draw path for {o.Name}: click the floor for each waypoint. Esc or right-click finishes.");
 }
 internal void EndActorPathTool()
 {
  if(drawingActorId is null)return;drawingActorId=null;Refresh();SelectionChanged?.Invoke();
  Message?.Invoke("Path drawing finished.");
 }
 internal void ToggleActorPathTool(){if(DrawingActorPath)EndActorPathTool();else StartActorPathTool();}
 internal bool ActorDrawPathClick(Point3D groundPoint)=>ActorPathTo(groundPoint,ActorPathGaitChoice,ActorPathSpeedChoice,ActorPathCurveChoice,extend:true);

 long[] ActorPositionKeyTimes(string objectId)
 {
  var set=new SortedSet<long>();
  foreach(var f in new[]{"x","y","z"})if(binding.Editor.Track(ObjectKeyCatalog.Id(objectId,f)) is { } track)foreach(var k in track.Keys)set.Add(k.TimeMs);
  return [..set];
 }

 // Keys a straight-line move at a steady speed (kept exact for direct API callers and Studio verification).
 internal bool ActorMoveTo(Point3D target,double speed)
 {
  if(Shown is not {Kind:"actor"} o)return false;var dx=target.X-o.X;var dy=target.Y-o.Y;var distance=Math.Sqrt(dx*dx+dy*dy);if(distance<5){Message?.Invoke("That point is where the actor already stands.");return false;}
  var start=binding.Time;var end=start+(long)Math.Round(distance/speed*1000);var yaw=CameraMath.Wrap(Math.Atan2(dy,dx)*180/Math.PI);var token=new object();string Id(string f)=>ObjectKeyCatalog.Id(o.Id,f);
  try
  {
   binding.Editor.Put([(Id("x"),[o.X]),(Id("y"),[o.Y]),(Id("z"),[o.Z]),(Id("yaw"),[yaw])],start,null,token,null,SceneKeyEase.Linear);
   binding.Editor.Put([(Id("x"),[target.X]),(Id("y"),[target.Y]),(Id("z"),[target.Z]),(Id("yaw"),[yaw])],end,$"Actor moves {distance/100:0.0} m, arriving at {TimelineInk.Clock(end)}.",token,null,SceneKeyEase.Linear);
  }
  catch(Exception e)when(e is InvalidDataException or ArgumentException){Message?.Invoke(e.Message);return false;}
  Refresh();Changed?.Invoke();Message?.Invoke(binding.Editor.LastMessage);return true;
 }

 // Smart floor-hugging, obstacle-avoiding route with optional multi-waypoint extension, corner rounding and smooth yaw turn-in.
 internal bool ActorPathTo(Point3D target,ActorGait gait,double speed,double curve,bool extend)
 {
  if(Shown is not {Kind:"actor",Actor:{ } a} o)return false;
  StopDeathPreview();
  speed=Math.Clamp(double.IsFinite(speed)?speed:ActorPathing.DefaultSpeed(gait),40,1200);
  curve=double.IsFinite(curve)?Math.Clamp(curve,0,1):ActorPathing.DefaultCurve;
  string Id(string f)=>ObjectKeyCatalog.Id(o.Id,f);
  var keys=RenderSettings.SceneKeys;
  var posTimes=ActorPositionKeyTimes(o.Id);
  Point3D PlaceAt(long t){var p=SceneActors.Place(keys,o,t);return new(p.X,p.Y,p.Z);}

  long startTime;Point3D startPos;bool continuingAtEnd=false;long? prevTime=null;Point3D? prevPos=null;Vector3D? incomingDir=null;double incomingSpeed=speed;
  if(extend&&posTimes.Length>0)
  {
   var tailTime=posTimes[^1];
   var tailPos=PlaceAt(tailTime);
   if(binding.Time>tailTime)
   {
    startTime=binding.Time;startPos=tailPos;
   }
   else
   {
    startTime=tailTime;startPos=tailPos;continuingAtEnd=true;
    if(posTimes.Length>=2)
    {
     prevTime=posTimes[^2];prevPos=PlaceAt(prevTime.Value);
     var inc=new Vector3D(startPos.X-prevPos.Value.X,startPos.Y-prevPos.Value.Y,0);
     var dtSec=(tailTime-prevTime.Value)/1000d;
     if(inc.Length>=5&&dtSec>.02){incomingSpeed=Math.Clamp(inc.Length/dtSec,40,1200);inc.Normalize();incomingDir=inc;}
    }
   }
  }
  else
  {
   startTime=binding.Time;startPos=new(o.X,o.Y,o.Z);
  }

  if(ActorPathing.FlatDist(startPos,target)<5){Message?.Invoke("That point is where the actor already stands.");return false;}
  var plan=ActorPathing.Plan(WorldRays.Current,startPos,target,curve,continuingAtEnd?incomingDir:null);
  if(plan.Points.Count<2||plan.DistanceCm<5){Message?.Invoke("That point is where the actor already stands.");return false;}

  // Build timed keyframes, rounding the junction corner in place when extending immediately from an existing leg.
  var emitted=new List<(long TimeMs,Point3D Pos,double Yaw)>(plan.Points.Count+4);
  var roundedJunction=false;
  if(continuingAtEnd&&prevTime is { } pTime&&prevPos is { } prevP&&incomingDir is { } incDir&&curve>.01)
  {
   var firstNext=plan.Points[1].Position;
   var la=ActorPathing.FlatDist(prevP,startPos);var lb=ActorPathing.FlatDist(startPos,firstNext);
   var outFlat=new Vector3D(firstNext.X-startPos.X,firstNext.Y-startPos.Y,0);
   if(la>=40&&lb>=40&&outFlat.Length>=40&&startTime-pTime>=160)
   {
    outFlat.Normalize();
    var hIn=Math.Atan2(incDir.Y,incDir.X);var hOut=Math.Atan2(outFlat.Y,outFlat.X);
    var turnDeg=Math.Abs(CameraMath.Wrap((hOut-hIn)*180/Math.PI));
    if(turnDeg>=12)
    {
     var cutA=Math.Min(curve*.45*la,Math.Min(120,la*.45));
     var cutB=Math.Min(curve*.45*lb,Math.Min(120,lb*.45));
     static Point3D Lerp3(Point3D u,Point3D v,double t)=>new(u.X+(v.X-u.X)*t,u.Y+(v.Y-u.Y)*t,u.Z+(v.Z-u.Z)*t);
     var enter=Lerp3(startPos,prevP,cutA/la);
     var leave=Lerp3(startPos,firstNext,cutB/lb);
     var mid=new Point3D(.25*enter.X+.5*startPos.X+.25*leave.X,.25*enter.Y+.5*startPos.Y+.25*leave.Y,.25*enter.Z+.5*startPos.Z+.25*leave.Z);
     if(WorldRays.Current is { } rays)
     {
      enter=ActorPathing.OnFloor(rays,enter,60,240);
      mid=ActorPathing.OnFloor(rays,mid,60,240);
      leave=ActorPathing.OnFloor(rays,leave,60,240);
     }
     var seg1=mid-enter;var seg2=leave-mid;
     var dir1=seg1.Length>1?seg1/seg1.Length:incDir;
     var dir2=seg2.Length>1?seg2/seg2.Length:outFlat;
     var clear=WorldRays.Current is not { } r||
      (r.First(enter+new Vector3D(0,0,85),dir1,Math.Max(1,seg1.Length)) is null&&
       r.First(mid+new Vector3D(0,0,85),dir2,Math.Max(1,seg2.Length)) is null);
     var dtA=Math.Clamp((long)Math.Round(cutA/incomingSpeed*1000),30,Math.Max(30,startTime-pTime-20));
     var dtB=Math.Max(30,(long)Math.Round(cutB/speed*1000));
     if(clear&&startTime-dtA>pTime)
     {
      var yawIn=ActorPathing.YawDeg(incDir.X,incDir.Y);
      var yawMid=ActorPathing.YawDeg(leave.X-enter.X,leave.Y-enter.Y);
      var yawOut=ActorPathing.YawDeg(outFlat.X,outFlat.Y);
      emitted.Add((startTime-dtA,enter,yawIn));
      emitted.Add((startTime,mid,yawMid));
      emitted.Add((startTime+dtB,leave,yawOut));
      var cursorTime=startTime+dtB;
      for(var i=1;i<plan.Points.Count;i++)
      {
       var rem=Math.Max(0,plan.Points[i].DistanceCm-cutB);
       var t=startTime+dtB+(long)Math.Round(rem/speed*1000);
       if(t<=cursorTime)t=cursorTime+1;
       emitted.Add((t,plan.Points[i].Position,plan.Points[i].Yaw));
       cursorTime=t;
      }
      roundedJunction=true;
     }
    }
   }
  }
  if(!roundedJunction)
  {
   long prevEmitted=long.MinValue;
   for(var i=0;i<plan.Points.Count;i++)
   {
    var pt=plan.Points[i];
    var t=startTime+(long)Math.Round(pt.DistanceCm/speed*1000);
    if(i>0&&t<=prevEmitted)t=prevEmitted+1;
    emitted.Add((t,pt.Position,pt.Yaw));
    prevEmitted=t;
   }
  }

  var endTime=emitted[^1].TimeMs;
  if(endTime>binding.Editor.MaxTimeMs){Message?.Invoke("That path would run past the end of the match.");return false;}

  // Respect SceneKeyTracks.MaxKeys cleanly when chaining many legs.
  var existingMax=new[]{"x","y","z","yaw"}.Max(f=>binding.Editor.Track(Id(f))?.Keys.Count??0);
  if(existingMax+emitted.Count>SceneKeyTracks.MaxKeys)
  {
   var room=SceneKeyTracks.MaxKeys-existingMax;
   if(room<2){Message?.Invoke($"This actor's path has reached the {SceneKeyTracks.MaxKeys}-key limit. Clear the path to start fresh.");return false;}
   var decimated=new List<(long TimeMs,Point3D Pos,double Yaw)>(room){emitted[0]};
   var step=(double)(emitted.Count-1)/(room-1);
   for(var i=1;i<room-1;i++)decimated.Add(emitted[(int)Math.Round(i*step)]);
   decimated.Add(emitted[^1]);
   emitted=decimated;
  }

  var verb=gait switch{ActorGait.Crouch=>"crouches",ActorGait.Run=>"runs",_=>"walks"};
  var distM=plan.DistanceCm/100d;
  var note=plan.RoutedAroundObstacle?" around obstacle":plan.FallbackDirect?" (direct — no clear detour)":"";
  var summary=extend&&posTimes.Length>0
   ?$"Extended path +{distM:0.0} m ({ActorPathing.GaitLabel(gait).ToLowerInvariant()}{note}), arriving at {TimelineInk.Clock(endTime)}."
   :$"Actor {verb} {distM:0.0} m{note}, arriving at {TimelineInk.Clock(endTime)}.";

  try
  {
   // Fresh Path to view replaces any stale future movement keys after startTime; Extend preserves the whole route.
   if(!extend)
   {
    var stale=new List<(string Id,long Time)>();
    foreach(var f in new[]{"x","y","z","yaw"})
    {
     var tid=Id(f);
     if(binding.Editor.Track(tid) is { } track)foreach(var k in track.Keys)if(k.TimeMs>startTime)stale.Add((tid,k.TimeMs));
    }
    if(stale.Count>0)binding.Editor.DeleteMany(stale);
   }

   var token=new object();
   for(var i=0;i<emitted.Count;i++)
   {
    var (t,pos,yaw)=emitted[i];
    var isLast=i==emitted.Count-1;
    binding.Editor.Put([(Id("x"),[pos.X]),(Id("y"),[pos.Y]),(Id("z"),[pos.Z]),(Id("yaw"),[yaw])],t,isLast?summary:null,token,null,SceneKeyEase.Linear);
   }

   // Sync crouch stance smoothly when pathing crouched or transitioning back to walk/run.
   var crouchId=Id("actor-crouch");
   var startCrouch=keys.SampleProperty(crouchId,startTime) is { } cv?cv[0]:a.Crouch;
   if(gait==ActorGait.Crouch)
   {
    if(startCrouch<.99)
    {
     var settle=Math.Min(endTime,startTime+180);
     binding.Editor.Put([(crouchId,[startCrouch])],startTime,null,token,null,SceneKeyEase.Linear);
     binding.Editor.Put([(crouchId,[1d])],settle,null,token,null,SceneKeyEase.Linear);
     if(endTime>settle)binding.Editor.Put([(crouchId,[1d])],endTime,summary,token,null,SceneKeyEase.Linear);
    }
    else if(binding.Editor.IsAnimated(crouchId))
    {
     binding.Editor.Put([(crouchId,[1d])],endTime,summary,token,null,SceneKeyEase.Linear);
    }
   }
   else if(startCrouch>.05)
   {
    var settle=Math.Min(endTime,startTime+180);
    binding.Editor.Put([(crouchId,[startCrouch])],startTime,null,token,null,SceneKeyEase.Linear);
    binding.Editor.Put([(crouchId,[0d])],settle,summary,token,null,SceneKeyEase.Linear);
   }
  }
  catch(Exception e)when(e is InvalidDataException or ArgumentException){Message?.Invoke(e.Message);return false;}
  Refresh();Changed?.Invoke();Message?.Invoke(summary);return true;
 }

 internal bool ActorClearPath()
 {
  if(Selected is not {Kind:"actor"} o)return false;
  var items=new List<(string Id,long Time)>();
  foreach(var f in new[]{"x","y","z","yaw"})
  {
   var id=ObjectKeyCatalog.Id(o.Id,f);
   if(binding.Editor.Track(id) is { } track)foreach(var k in track.Keys)items.Add((id,k.TimeMs));
  }
  if(items.Count==0){Message?.Invoke("This actor has no keyed path.");return false;}
  binding.Editor.DeleteMany(items);
  Refresh();Changed?.Invoke();Message?.Invoke("Actor path cleared.");return true;
 }

 void ActorPathToView(bool extend)
 {
  if(ViewPoint() is { } p)ActorPathTo(p,ActorPathGaitChoice,ActorPathSpeedChoice,ActorPathCurveChoice,extend);
  else Message?.Invoke("Look at the floor where the actor should go.");
 }
 void ActorMoveToView(ActorGait gait,double speed)
 {
  ActorPathGaitChoice=gait;ActorPathSpeedChoice=speed;
  if(ViewPoint() is { } p)ActorPathTo(p,gait,speed,ActorPathCurveChoice,extend:false);
  else Message?.Invoke("Look at the floor where the actor should go.");
 }

 // Turns the actor and tilts its aim toward a point (keyed at the playhead where those values are animated).
 internal void ActorAimAt(Point3D target)
 {
  if(Shown is not {Kind:"actor",Actor:{ } a} o)return;var eye=new Point3D(o.X,o.Y,o.Z+RecordedSecondActor.CapsuleHalfHeightCm+match.EyeOffsetCm-20*a.Crouch);var d=target-eye;var flat=Math.Sqrt(d.X*d.X+d.Y*d.Y);if(d.Length<1)return;
  Edit(v=>v with{Yaw=flat<1?v.Yaw:CameraMath.Wrap(Math.Atan2(d.Y,d.X)*180/Math.PI),Actor=v.Actor! with{AimPitch=Math.Clamp(Math.Atan2(d.Z,flat)*180/Math.PI,-89,89)}});
 }
 void ActorAimAtView(){var c=camera();var eye=new Point3D(c.X,c.Y,c.Z);var forward=NativeStage.CameraBasis(c).Forward;ActorAimAt(WorldRays.Current?.Hit(eye,forward,20000) is { } hit?eye+forward*hit.Distance:eye+forward*2000);}
 // Instant GTA 6 Director-style placement & facing helpers.
 internal void ActorPlaceAtView()
 {
  if(Shown is not {Kind:"actor"})return;
  if(ViewPoint() is not { } p){Message?.Invoke("Look at the floor where the actor should stand.");return;}
  var c=camera();var yaw=CameraMath.Wrap(Math.Atan2(c.Y-p.Y,c.X-p.X)*180/Math.PI);
  Edit(v=>v with{X=p.X,Y=p.Y,Z=p.Z,Yaw=yaw});
  Message?.Invoke("Actor moved to the floor point in view.");
 }
 internal void ActorFaceCamera()
 {
  if(Shown is not {Kind:"actor"} o)return;
  var c=camera();var dx=c.X-o.X;var dy=c.Y-o.Y;if(dx*dx+dy*dy<1)return;
  Edit(v=>v with{Yaw=CameraMath.Wrap(Math.Atan2(dy,dx)*180/Math.PI)});
  Message?.Invoke("Actor turned to face the camera.");
 }

 StackPanel ActorSection(string title,string name,Func<string> summary)
 {
  var open=actorSections.GetValueOrDefault(name,true);
  var body=Props.Section(detail,title,open,name,summary);
  if(body.Parent is Expander e)
  {
   e.Margin=new(-12,4,-6,0);
   e.Expanded+=(s,a)=>{if(a.OriginalSource==e)actorSections[name]=true;};
   e.Collapsed+=(s,a)=>{if(a.OriginalSource==e)actorSections[name]=false;};
  }
  return body;
 }

 void ActorRows(SceneObject o)
 {
  var a=o.Actor!;var bodies=Bodies;var agents=bodies?.ActorAgents??[a.Agent];var guns=bodies?.ActorWeapons??[a.Weapon];
  if(drawingActorId is not null&&drawingActorId!=o.Id)drawingActorId=null;
  if(deathPreviewActorId is not null&&deathPreviewActorId!=o.Id)StopDeathPreview();

  // ---- 1. Identity
  var identity=ActorSection("Identity","ActorIdentitySection",()=>Shown?.Actor is { } v?$"{AgentDisplayNames.Name(v.Agent)} · {SceneActors.WeaponName(v.Weapon)}":"Actor");
  var agent=new ComboBox{Name="ActorAgent",ItemsSource=agents.Select(AgentDisplayNames.Name).ToArray(),SelectedIndex=agents.ToList().IndexOf(a.Agent),MaxDropDownHeight=300,Focusable=false};
  // A name still at its default ("Gekko actor") follows the agent; a name the user typed stays.
  agent.SelectionChanged+=(s,e)=>{if(updating||agent.SelectedIndex<0)return;var chosen=agents[agent.SelectedIndex];Edit(v=>v.Actor is { } was?v with{Name=v.Name==AgentDisplayNames.Name(was.Agent)+" actor"?AgentDisplayNames.Name(chosen)+" actor":v.Name,Actor=was with{Agent=chosen}}:v);};
  Props.Row(identity,"Agent",agent,"The agent bodies loaded for this replay.");
  var gun=new ComboBox{Name="ActorWeapon",ItemsSource=guns.Select(SceneActors.WeaponName).ToArray(),SelectedIndex=guns.ToList().IndexOf(a.Weapon),MaxDropDownHeight=300,Focusable=false};
  // A new weapon starts with its default look: a skin belongs to one weapon.
  gun.SelectionChanged+=(s,e)=>{if(!updating&&gun.SelectedIndex>=0)EditActor(v=>v.Weapon==guns[gun.SelectedIndex]?v:v with{Weapon=guns[gun.SelectedIndex],Skin=null});};
  Props.Row(identity,"Weapon",gun,"The held weapon. It sets the hold, the recoil and the reload.");
  // Skins with a third-person model, from the skin catalog; the row is hidden while the weapon has none.
  var skin=new ComboBox{Name="ActorSkin",MaxDropDownHeight=300,Focusable=false};var skinRow=Props.Row(identity,"Skin",skin,"The weapon's look, from the skins this build can draw in third person.");CinematicSkin[] skins=[];string skinsOf="";
  skin.SelectionChanged+=(s,e)=>{if(!updating&&skin.SelectedIndex>=0){var key=skin.SelectedIndex==0?null:skins[skin.SelectedIndex-1].Key;EditActor(v=>v with{Skin=key});}};
  refresh.Add(()=>
  {
   if(Shown?.Actor is not { } v)return;agent.SelectedIndex=agents.ToList().IndexOf(v.Agent);gun.SelectedIndex=guns.ToList().IndexOf(v.Weapon);
   if(skinsOf!=v.Weapon){skinsOf=v.Weapon;skins=[..CinematicSkinCatalog.All.Where(c=>c.Weapon==v.Weapon&&c.ThirdPerson).OrderBy(c=>c.Name,StringComparer.OrdinalIgnoreCase).ThenBy(c=>c.Variant,StringComparer.OrdinalIgnoreCase)];skin.ItemsSource=new[]{"Default"}.Concat(skins.Select(c=>c.Name+" · "+c.Variant)).ToArray();skinRow.Visibility=skins.Length>0?Visibility.Visible:Visibility.Collapsed;}
   var selectedSkin=v.Weapon=="Melee"?CinematicSkinCatalog.CanonicalKey(v.Skin):v.Skin;skin.SelectedIndex=selectedSkin is null?0:Array.FindIndex(skins,c=>c.Key==selectedSkin)+1;
  });

  // ---- 2. Pathing & Movement
  var motion=new TextBlock{Name="ActorMotion",Foreground=Props.Text,FontSize=11.5,VerticalAlignment=VerticalAlignment.Center};
  var routeInfo=new TextBlock{Name="ActorRouteSummary",Foreground=Props.Muted,FontSize=11,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center};
  var pathing=ActorSection("Pathing","ActorPathingSection",()=>routeInfo.Text is {Length:>0} r&&r!="No path"?r:string.IsNullOrEmpty(motion.Text)?"Standing":motion.Text);
  Props.Row(pathing,"Motion",motion,"Walking and running come from the keyed position: under about 250 cm/s the actor walks, a run is about 540 cm/s.");
  Props.Row(pathing,"Route",routeInfo,"Total distance, duration and waypoint span of this actor's keyed route. Click any waypoint dot in the viewport to jump to it.");

  var gaitBar=new Segmented("ActorPathGait");
  gaitBar.Add("Crouch",$"Crouched walk ({ActorCrouchSpeed:0} cm/s): keys crouch down and moves quietly.");
  gaitBar.Add("Walk",$"Shift walk ({ActorWalkSpeed:0} cm/s): steady VALORANT walk pace.");
  gaitBar.Add("Run",$"Run ({ActorRunSpeed:0} cm/s): full VALORANT movement speed.");
  gaitBar.Selected=(int)ActorPathGaitChoice;
  Props.Row(pathing,"Gait",gaitBar,"Movement stance and base speed for Path to view, Extend path and Draw path.");

  var speedField=new ValueField("ActorPathSpeed",70,750,5,0,"cm/s");
  speedField.SetValue(ActorPathSpeedChoice);
  speedField.ValueChanged+=v=>ActorPathSpeedChoice=v;
  gaitBar.SelectionChanged+=i=>{ActorPathGaitChoice=(ActorGait)i;ActorPathSpeedChoice=ActorPathing.DefaultSpeed(ActorPathGaitChoice);speedField.SetValue(ActorPathSpeedChoice);};
  Props.Row(pathing,"Speed",speedField,"Travel speed for newly pathed legs. Picking Crouch, Walk or Run resets it to that gait's VALORANT speed.");

  var curveField=new ValueField("ActorPathCurve",0,100,5,0,"%");
  curveField.SetValue(Math.Round(ActorPathCurveChoice*100));
  curveField.ValueChanged+=v=>ActorPathCurveChoice=Math.Clamp(v/100d,0,1);
  Props.Row(pathing,"Corner curve",curveField,"How smoothly corners round into arcs (0% sharp corners, 100% wide flowing turns).");

  var drawButton=Props.Command("Draw path","ActorDrawPath",ToggleActorPathTool,"Click floor points directly in the viewport to sketch a multi-turn route. Esc or right-click ends drawing.");
  var pathToViewButton=Props.Command("Path to view","ActorPathToView",()=>ActorPathToView(extend:false),"Route from the actor's position at the playhead to the floor point the camera looks at — climbs stairs/ramps and routes around walls using the chosen Gait, Speed and Curve.");
  if(Application.Current?.TryFindResource("Primary") is Style primaryStyle)pathToViewButton.Style=primaryStyle;
  Props.Buttons(pathing,pathToViewButton,
   Props.Command("Extend path","ActorExtendPath",()=>ActorPathToView(extend:true),"Chain another leg from the end of this actor's existing path to where the camera looks, rounding the corner smoothly."),
   drawButton);
  var clearPathButton=Props.Command("Clear path","ActorClearPath",()=>ActorClearPath(),"Remove all movement keyframes (position and yaw) for this actor in one undo step.");
  Props.Buttons(pathing,
   Props.Command("Walk to view","ActorWalkToView",()=>ActorMoveToView(ActorGait.Walk,ActorWalkSpeed),"Smart-path a walk (240 cm/s) from the playhead to the floor point the camera looks at."),
   Props.Command("Run to view","ActorRunToView",()=>ActorMoveToView(ActorGait.Run,ActorRunSpeed),"Smart-path a run (540 cm/s) from the playhead to the floor point the camera looks at."),
   clearPathButton);

  refresh.Add(()=>
  {
   if(Shown is not { } v)return;
   var m=SceneActors.MotionAt(RenderSettings.SceneKeys,v,binding.Time);
   var crouched=v.Actor?.Crouch>=.5;
   motion.Text=m.Speed<12?"Standing":crouched?$"Crouching {m.Speed:0} cm/s":$"{(m.Speed<255?"Walking":"Running")} {m.Speed:0} cm/s";
   var route=SelectedActorRoute();
   if(route is null)
   {
    routeInfo.Text=DrawingActorPath?"Drawing — click floor in viewport":"No path";
    clearPathButton.IsEnabled=false;
   }
   else
   {
    var sec=(route.EndMs-route.StartMs)/1000d;
    routeInfo.Text=$"{route.DistanceCm/100:0.0} m · {sec:0.0} s · {route.Waypoints.Count} pts · {TimelineInk.Clock(route.StartMs,false)}–{TimelineInk.Clock(route.EndMs,false)}";
    clearPathButton.IsEnabled=true;
   }
   drawButton.Content=DrawingActorPath?"Done drawing":"Draw path";
   gaitBar.Selected=(int)ActorPathGaitChoice;
   if(!speedField.IsEditing)speedField.SetValue(ActorPathSpeedChoice);
   if(!curveField.IsEditing)curveField.SetValue(Math.Round(ActorPathCurveChoice*100));
  });

  // ---- 3. Transform & Pose
  var transform=ActorSection("Transform & pose","ActorTransformSection",()=>
  {
   if(Shown is not {Actor:{ } v} s)return "Pose";
   var pose=$"{s.X/100:0.0}, {s.Y/100:0.0}, {s.Z/100:0.0} m · {s.Yaw:0}°";
   if(v.Crouch>=.5)pose+=" · crouched";
   if(v.Ads>=.5)pose+=" · ADS";
   return pose;
  });
  foreach(var id in new[]{"x","y","z","yaw","actor-pitch","actor-crouch","actor-ads"})Field(transform,id);
  // Aim down sights acts only on weapons with a raised hold.
  if(fields.LastOrDefault() is { } sights)refresh.Add(()=>{var can=Shown?.Actor is { } v&&bodies?.ActorHasAds(v.Weapon)==true;sights.IsEnabled=can;sights.Opacity=can?1:.45;});
  Props.Buttons(transform,
   Props.Command("Place at view","ActorPlaceAtView",ActorPlaceAtView,"Stand the actor immediately on the floor point the camera looks at, facing you."),
   Props.Command("Face camera","ActorFaceCamera",ActorFaceCamera,"Turn the actor to face the camera while keeping its position and aim pitch."),
   Props.Command("Aim at view","ActorAimAtView",ActorAimAtView,"Turn the actor and tilt its aim toward the point the camera looks at."));
  Props.Buttons(transform,
   Props.Command("Crouch","ActorCrouchDown",()=>ActorCrouch(1),"Key the actor down into a crouch at the playhead. Add a reload after it for a crouched reload."),
   Props.Command("Stand","ActorStandUp",()=>ActorCrouch(0),"Key the actor back up at the playhead."));

  // ---- 4. Combat & Actions
  var actions=ActorSection("Combat & actions","ActorActionsSection",()=>Shown?.Actor is { } v?$"{SceneActors.WeaponName(v.Weapon)} · burst {ActorBurstCount}{(v.ShotEffects?"":" · fx off")}":"Actions");
  Props.Buttons(actions,
   Props.Command("Shoot","ActorShoot",()=>ActorShoot(1),"One shot at the playhead."),
   Props.Command("Burst","ActorBurst",()=>ActorShoot(ActorBurstCount),"Several shots from the playhead at the weapon's fire rate."),
   Props.Command("Reload","ActorReload",()=>ActorAct(ActorSettings.Reload),"Start a reload at the playhead."),
   Props.Command("Equip","ActorEquip",()=>ActorAct(ActorSettings.Equip),"Pull the weapon out at the playhead."));
  var burst=new ValueField("ActorBurstCount",2,200,1,0,"shots");burst.SetValue(ActorBurstCount);burst.ValueChanged+=v=>ActorBurstCount=(int)Math.Round(v);Props.Row(actions,"Burst length",burst);
  // Preset animations the held weapon can play; the list follows the weapon.
  IReadOnlyList<SceneActors.Preset> presets=[];var playing=new ComboBox{Name="ActorPresetKind",MaxDropDownHeight=300,Focusable=false};var presetsOf="\0";
  refresh.Add(()=>{if(Shown?.Actor is not { } v||presetsOf==v.Weapon)return;presetsOf=v.Weapon;presets=bodies?.ActorPresets(v.Weapon)??[];playing.ItemsSource=presets.Select(p=>p.Label).ToArray();playing.SelectedIndex=presets.Count==0?-1:Math.Max(0,presets.ToList().FindIndex(p=>p.Key==ActorPresetChoice));});
  playing.SelectionChanged+=(s,e)=>{if(!updating&&playing.SelectedIndex>=0&&playing.SelectedIndex<presets.Count)ActorPresetChoice=presets[playing.SelectedIndex].Key;};
  Props.Row(actions,"Animation",playing,"Preset animations from the game's own clips: flinches, being flashed, knife attacks, a fast equip, collecting an orb, throws and the spike defuse.");
  Props.Buttons(actions,
   Props.Command("Play","ActorPlay",()=>{if(playing.SelectedIndex>=0&&playing.SelectedIndex<presets.Count)ActorPlay(presets[playing.SelectedIndex].Key);else Message?.Invoke("This weapon has no preset animations in this build.");},"Play the chosen animation at the playhead."),
   Props.Command("Animation library…","ActorAnimations",()=>AnimationsRequested?.Invoke(),"Search every animation this actor can play, see it on the actor, and set how long it lasts."));
  var deaths=bodies?.ActorDeaths??[];var dying=new ComboBox{Name="ActorDeathKind",ItemsSource=deaths.Select(SceneActors.DeathName).ToArray(),SelectedIndex=Math.Max(0,deaths.ToList().IndexOf(ActorDeathChoice)),MaxDropDownHeight=300,Focusable=false};
  dying.SelectionChanged+=(s,e)=>{if(dying.SelectedIndex>=0)ActorDeathChoice=deaths[dying.SelectedIndex];};
  Props.Row(actions,"Death",dying,"Where the fatal hit lands, where it comes from and how hard it throws the body.");
  Props.Buttons(actions,
   Props.Command("Jump","ActorJump",ActorJump,"Jump at the playhead: 0.7 s in the air, then the landing. A keyed run carries through it."),
   Props.Command("Die","ActorDie",()=>{if(dying.SelectedIndex>=0)ActorDie(deaths[dying.SelectedIndex]);else Message?.Invoke("This build has no death animations.");},"Die at the playhead with the chosen death and immediately play the fall in the viewport even while paused. A new death replaces the earlier one."),
   Props.Command("Preview fall","ActorPreviewDeath",()=>{if(dying.SelectedIndex>=0)ActorPreviewDeath(deaths[dying.SelectedIndex]);else Message?.Invoke("This build has no death animations.");},"Watch the chosen death animation right here while paused without adding or moving a death event."));
  var effects=Props.Toggle(actions,"Shot effects","ActorShotEffects",v=>{if(!updating)EditActor(x=>x with{ShotEffects=v});},"A muzzle flash and a tracer for each shot, along the actor's aim to the first surface.");refresh.Add(()=>effects.IsChecked=Shown?.Actor?.ShotEffects==true);

  // ---- 5. Performance timeline
  var events=new TextBlock{Name="ActorEvents",TextWrapping=TextWrapping.Wrap,Foreground=Props.Text,FontSize=11.5,VerticalAlignment=VerticalAlignment.Center};
  var performance=ActorSection("Performance","ActorPerformanceSection",()=>string.IsNullOrEmpty(events.Text)?"Nothing yet":events.Text);
  Props.Row(performance,"Summary",events);
  refresh.Add(()=>
  {
   if(Shown?.Actor is not { } v)return;var t=binding.Time;var shots=v.Shots?.Count??0;int Count(string kind)=>v.Actions?.Count(x=>x.Kind==kind)??0;var reloads=Count(ActorSettings.Reload);var equips=Count(ActorSettings.Equip);var jumps=Count(ActorSettings.Jump);var death=v.Actions?.FirstOrDefault(x=>x.Kind==ActorSettings.Death);
   var next=(v.Shots??[]).Where(x=>x>t).Select(x=>(Time:x,Name:"shot")).Concat((v.Actions??[]).Where(x=>x.TimeMs>t).Select(x=>(Time:x.TimeMs,Name:x.Kind))).OrderBy(x=>x.Time).FirstOrDefault();
   events.Text=shots+(v.Actions?.Count??0)==0?"Nothing yet":$"{shots} shots · {reloads} reloads · {equips} equips"+(jumps>0?$" · {jumps} jumps":"")+(death is null?"":death.TimeMs<=t?" · dead":" · dies at "+TimelineInk.Clock(death.TimeMs))+(next.Name is null?"":$" · next {next.Name} in {(next.Time-t)/1000d:0.00} s");
  });
  // Every shot, burst and action in time order: choosing one moves the playhead to it, and Remove takes that one out.
  var list=new ListBox{Name="ActorEventList",MaxHeight=132,FontSize=11,Margin=new(Props.LabelWidth,0,Props.KeyColumn,4)};var listed="";performance.Children.Add(list);
  ActorChosenAction=null;list.SelectionChanged+=(s,e)=>{if(updating||list.SelectedItem is not SceneActors.Event chosen)return;ActorChosenAction=chosen.Action;binding.Seek(chosen.TimeMs);if(chosen.Action is {Kind:ActorSettings.Death,Clip:{ } clip}&&Selected is {Kind:"actor",Actor:{ } av} ao)StartDeathPreview(ao.Id,av.Agent,av.Weapon,clip,chosen.TimeMs,authored:true);ActionChosen?.Invoke();};
  refresh.Add(()=>{if(deathPreviewActorId is not null&&!DeathPreviewValid())StopDeathPreview();});
  refresh.Add(()=>{if(Shown?.Actor is not { } v)return;var items=SceneActors.Events(v);var sig=string.Join("|",items.Select(i=>i.ToString()));if(sig==listed)return;listed=sig;var keep=ActorChosenAction?.TimeMs??(list.SelectedItem as SceneActors.Event)?.TimeMs;list.ItemsSource=items;list.SelectedItem=items.FirstOrDefault(i=>i.TimeMs==keep);list.Visibility=items.Count>0?Visibility.Visible:Visibility.Collapsed;});
  Props.Buttons(performance,Props.Command("Remove selected","ActorRemoveEvent",()=>{if(list.SelectedItem is SceneActors.Event chosen)ActorRemove(chosen);else Message?.Invoke("Choose a shot or an action in the list first.");},"Remove the shot, burst or action chosen in the list."));
  Props.Buttons(performance,Props.Command("Clear from playhead","ActorClearAfter",()=>ActorClear(true),"Remove the shots, reloads and equips at and after the playhead."),Props.Command("Clear all","ActorClearAll",()=>ActorClear(false),"Remove every shot, reload and equip."));

  refresh.Add(()=>Props.RefreshHeaders(detail));
 }
}
