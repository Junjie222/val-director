namespace ValorantMvm;

sealed partial class StudioWindow
{
 SandboxMatchFeed? sandboxFeed;
 string? sandboxSignature;
 internal SandboxMatchFeed? SandboxFeedForChecks=>sandboxFeed;
 IReadOnlyList<MatchMoment> ActiveMoments=>sandboxFeed?.Moments??moments;

 int SelectedSandboxIndex
 {
  get
  {
   if(sandboxFeed is not { } sb||sb.Actors.Count==0)return -1;
   var idx=sb.IndexOfActor(project.SelectedActorId);
   return idx>=0?idx:0;
  }
 }

 SceneObject[] PovActors() => RenderSettings.Composition.Objects?.Where(o =>
  o.Kind=="actor" && o.Actor is {IsBot:not true} && !o.Hidden && o.Attachment=="world").ToArray() ?? [];

 void SyncMatchFeed(bool force=false)
 {
  var next=SandboxMatchFeed.TryBuild(match,project.HiddenPlayers,RenderSettings.Composition.Objects,project.WorkArea??seq.WorkArea);
  var sig=next?.Signature;
  if(!force&&sig==sandboxSignature){SyncPlayerStrip();SyncBoneCameraTargets();return;}
  sandboxFeed=next;sandboxSignature=sig;
  if(sandboxFeed is { } sb)
  {
   if(sb.IndexOfActor(project.SelectedActorId)<0&&sb.Actors.Count>0)project.SelectedActorId=sb.Actors[0].Id;
   var sel=SelectedSandboxIndex;
   seq.SetMatch(sb.Rounds,sb.Players,sb.Markers,sel);
   strip.SetHidden(null);
   strip.SetPlayers(sb.Players,sel);
   momentsPanel.SetSelectedPlayer(sel);
   momentsPanel.SetMoments(match,sb.Moments,sb);
   SyncBoneCameraTargets();
   UpdateCoverage();
   return;
  }
  seq.SetMatch(TimelineFeed.Rounds(match),TimelineFeed.Players(match),TimelineFeed.Markers(match),player);
  strip.SetHidden(project.HiddenPlayers);
  SyncPlayerStrip();
  SyncBoneCameraTargets();
  momentsPanel.SetSelectedPlayer(player);
  momentsPanel.SetMoments(match,moments,null);
  UpdateCoverage();
 }

 BoneCameraPanel.Target[] BoneCameraTargets()
 {
  static string ActorLabel(string name,string agentCode)
  {
   var agent=SandboxMatchFeed.AgentDisplayName(agentCode);
   return name.Equals(agent,StringComparison.OrdinalIgnoreCase)?name:$"{name} — {agent}";
  }
  var list=new List<BoneCameraPanel.Target>();
  var seenActors=new HashSet<string>(StringComparer.Ordinal);
  if(sandboxFeed is { } sb)
  {
   for(var i=0;i<sb.Actors.Count;i++)
   {
    var actor=sb.Actors[i];
    seenActors.Add(actor.Id);
    list.Add(new(i,ActorLabel(sb.Players[i].Label,actor.Actor!.Agent),actor.Id));
   }
  }
  else
  {
   var hidden=project.HiddenPlayers;
   var visible=match.Players.Where(p=>hidden is null||!hidden.Contains(p.Index)).ToArray();
   foreach(var p in visible)list.Add(new(p.Index,p.Label+" — "+p.AgentName));
  }
  if(RenderSettings.Composition.Objects is { } objects)
  {
   foreach(var o in objects)
   {
    if(o.Kind!="actor"||o.Hidden||o.Actor is null||!seenActors.Add(o.Id))continue;
    if(sandboxFeed is not null&&o.Actor.IsBot==true)continue;
    list.Add(new(Math.Min(list.Count,255),ActorLabel(o.Name,o.Actor.Agent),o.Id));
   }
  }
  if(list.Count==0)foreach(var p in match.Players)list.Add(new(p.Index,p.Label+" — "+p.AgentName));
  return [..list];
 }

 IReadOnlyList<string> BoneNamesForTarget(BoneCameraPanel.Target target)
 {
  if(!RecordedPlayers.Available)return Array.Empty<string>();
  var rp=RecordedPlayers.LoadBundled();
  if(target.ActorId is { } actorId)
  {
   var actor=RenderSettings.Composition.Objects?.FirstOrDefault(o=>o.Id==actorId&&o.Actor is not null);
   return actor?.Actor is { } a?rp.BoneNamesForAgent(a.Agent):Array.Empty<string>();
  }
  return rp.BoneNames(target.Index);
 }

 void SyncBoneCameraTargets(){var targets=BoneCameraTargets();boneCamera?.SetTargets(targets);SyncFocusTargets(targets);lookAt?.SetTargets(focusTargets);}

 void SyncPlayerStrip()
 {
  if(sandboxFeed is { } sb)
  {
   strip.SetHidden(null);
   strip.SetPlayers(sb.Players,SelectedSandboxIndex);
   return;
  }
  var players=TimelineFeed.Players(match);
  var actors=PovActors();
  var selected=Array.FindIndex(actors,o=>o.Id==project.SelectedActorId);
  var choices=actors.Select(o=>new TimelinePlayer(o.Name,0xFF64A995,'?',0,0,[],Codename:o.Actor!.Agent){IsSceneActor=true});
  strip.SetPlayers([..players,..choices],selected>=0?players.Length+selected:player);
 }

 void SelectSandboxActor(int index,bool switchToPlayerTab=false)
 {
  if(rendering||sandboxFeed is not { } sb||index<0||index>=sb.Actors.Count)return;
  project.SelectedActorId=sb.Actors[index].Id;
  dirty=true;
  seq.SelectedPlayer=index;
  strip.SetPlayers(sb.Players,index);
  momentsPanel.SetSelectedPlayer(index);
  UpdateCoverage();
  if(switchToPlayerTab&&tab!=1)SetTabCore(1);
  else Refresh();
 }

 void SelectStripPlayer(int index)
 {
  if(rendering)return;
  if(sandboxFeed is not null){SelectSandboxActor(index,switchToPlayerTab:true);return;}
  if(index<match.Players.Count){SelectPlayer(index);return;}
  var actor=PovActors().ElementAtOrDefault(index-match.Players.Count);
  if(actor is null)return;
  project.SelectedActorId=actor.Id;dirty=true;seq.SelectedPlayer=-1;SyncPlayerStrip();SetTabCore(1);
 }

 SceneObject? SelectedActor=>RenderSettings.Composition.Objects?.FirstOrDefault(o=>o.Id==project.SelectedActorId&&!o.Hidden&&o.Kind=="actor");
 ReplayFrame ShotFrame(long t,CameraPose camera,CameraShot? shot)=>ShotFrame(t,camera,shot,out _);
 // Frames leave these functions in the output's shape (OutputFraming); cameras come in with their 16:9 field of view.
 ReplayFrame ShotFrame(long t,CameraPose camera,CameraShot? shot,out PovFeel.Components? feelResult)=>OutputFraming.ToOutput(ShotFrameWide(t,camera,shot,out feelResult));
 ReplayFrame ShotFrameWide(long t,CameraPose camera,CameraShot? shot,out PovFeel.Components? feelResult)
 {
  feelResult=null;
  var world=WithWorldSkins(clip.SeekWorld(match,t)) with{Camera=camera};
  if(shot?.PovActorId is not { } id)return world;
  var actor=RenderSettings.CompositionAt(t).Objects?.FirstOrDefault(o=>o.Id==id&&!o.Hidden&&o.Actor is not null);
  return actor is null?world:PresentActor(SceneActors.View(world,actor,sceneKeys.Animation,camera),out feelResult);
 }

 ReplayFrame? ActorPovAt(long t)
 {
  if(project.SelectedActorId is not { } id)return null;
  var actor=RenderSettings.CompositionAt(t).Objects?.FirstOrDefault(o=>o.Id==id&&o.Kind=="actor"&&!o.Hidden);
  if(actor?.Actor is null)return null;
  var camera=SceneActors.CameraFor(actor,editor.Shots,t,project.PlayerCameraFov);
  return SceneActors.View(WithWorldSkins(clip.SeekWorld(match,t)),actor,sceneKeys.Animation,camera);
 }

 ReplayFrame? ActorPovAtExact(double exactMs)
 {
  if(project.SelectedActorId is not { } id)return null;
  var t=(long)Math.Clamp(Math.Round(exactMs),0,match.DurationMs);
  var actor=sceneKeys.Animation.Sample(RenderSettings.Composition,exactMs).Objects?.FirstOrDefault(o=>o.Id==id&&o.Kind=="actor"&&!o.Hidden);
  if(actor?.Actor is null)return null;
  var camera=SceneActors.CameraFor(actor,editor.Shots,exactMs,project.PlayerCameraFov);
  var world=WithWorldSkins(clip.SeekWorld(match,t)) with{ExactTimeMs=exactMs};
  return SceneActors.View(world,actor,sceneKeys.Animation,camera);
 }

 static CameraPose LerpCamera(CameraPose a,CameraPose b,double u)=>new(
  a.X+(b.X-a.X)*u,a.Y+(b.Y-a.Y)*u,a.Z+(b.Z-a.Z)*u,
  CameraMath.Wrap(a.Yaw+CameraMath.Wrap(b.Yaw-a.Yaw)*u),
  a.Pitch+(b.Pitch-a.Pitch)*u,
  CameraMath.Wrap(a.Roll+CameraMath.Wrap(b.Roll-a.Roll)*u),
  a.Fov+(b.Fov-a.Fov)*u);

 CameraPose ShotPoseExact(CinematicShotEditor shotEditor,CameraShot shot,double exactMs,CameraPose fallback)
 {
  if(shot.BoneAttachment is null&&shot.Keys.Count>=2)return LookAtCamera.Apply(shot.LookAt,CameraMath.SampleUnattached(shot,exactMs),exactMs);
  var f0=(long)Math.Clamp(Math.Floor(exactMs),0,match.DurationMs);
  var f1=(long)Math.Clamp(Math.Ceiling(exactMs),0,match.DurationMs);
  var a=shotEditor.PathPose(f0,fallback)??fallback;
  if(f0==f1)return a;
  var b=shotEditor.PathPose(f1,fallback)??fallback;
  return LerpCamera(a,b,Math.Clamp(exactMs-f0,0,1));
 }

 ReplayFrame ShotFrameExact(CinematicShotEditor shotEditor,CameraShot shot,double exactMs,CameraPose fallback)
 {
  var t=(long)Math.Clamp(Math.Round(exactMs),0,match.DurationMs);
  var camera=ShotPoseExact(shotEditor,shot,exactMs,fallback);
  var world=WithWorldSkins(clip.SeekWorld(match,t)) with{Camera=camera,ExactTimeMs=exactMs};
  if(shot.PovActorId is not { } id)return OutputFraming.ToOutput(world);
  var actor=sceneKeys.Animation.Sample(RenderSettings.Composition,exactMs).Objects?.FirstOrDefault(o=>o.Id==id&&!o.Hidden&&o.Actor is not null);
  return OutputFraming.ToOutput(actor is null?world:PresentActor(SceneActors.View(world,actor,sceneKeys.Animation,camera),out _));
 }

 ReplayFrame PovFrameExact(int who,double exactMs)
 {
  if(OutsideFrame(who,exactMs) is { } outside)return OutputFraming.ToOutput(outside with{ExactTimeMs=exactMs});
  if(ActorPovAtExact(exactMs) is { } actor)return OutputFraming.ToOutput(PresentActor(actor,out _));
  var t=(long)Math.Clamp(Math.Round(exactMs),0,match.DurationMs);
  var frame=PovFrame(who,t);
  var f0=(long)Math.Clamp(Math.Floor(exactMs),0,match.DurationMs);
  var f1=(long)Math.Clamp(Math.Ceiling(exactMs),0,match.DurationMs);
  if(f0==f1||Math.Abs(exactMs-t)<1e-6)return frame with{ExactTimeMs=exactMs};
  var a=PovFrame(who,f0).Camera;
  var b=PovFrame(who,f1).Camera;
  return frame with{Camera=LerpCamera(a,b,Math.Clamp(exactMs-f0,0,1)),ExactTimeMs=exactMs};
 }
}
