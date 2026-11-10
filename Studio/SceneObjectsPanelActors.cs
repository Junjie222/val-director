using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Actors in Properties > Scene > Scene objects: the Add button and the selected actor's rows (agent, weapon, place and facing, aim,
// crouch, movement helpers, and the shots, reloads and equips set at the playhead). SceneActors.cs holds the model.
sealed partial class SceneObjectsPanel
{
 internal const double ActorWalkSpeed=240,ActorRunSpeed=540;
 internal static int ActorBurstCount {get;set;}=5;
 static RecordedPlayers? Bodies=>RecordedPlayers.Available?RecordedPlayers.LoadBundled():null;
 void AddActorButtons(Panel body)=>Props.Buttons(body,Props.Command("Actor","ObjectAddActor",()=>AddActor(),"Stand an agent holding a gun on the floor in front of the camera, facing you. Key its position to make it walk or run; add shots and reloads at the playhead."));
 // The floor under a point (render geometry), or the point itself where there is none within reach.
 static Point3D OnFloor(Point3D p)=>WorldRays.Current?.Hit(p+new Vector3D(0,0,60),new(0,0,-1),2000) is { } floor?new(p.X,p.Y,p.Z+60-floor.Distance):p;
 // Where the camera looks: the first surface along its view, stepped off a wall and dropped to the floor.
 Point3D? ViewPoint()
 {
  var c=camera();var eye=new Point3D(c.X,c.Y,c.Z);var forward=NativeStage.CameraBasis(c).Forward;if(WorldRays.Current?.Hit(eye,forward,20000) is not { } hit)return null;
  var p=eye+forward*hit.Distance;if(hit.Normal.Z<.6)p+=new Vector3D(hit.Normal.X,hit.Normal.Y,0)*45;return OnFloor(p);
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
 {if(Selected?.Actor is not { } a)return;var t=binding.Time;EditActor(v=>v with{Shots=SceneActors.WithShots(v.Shots,t,Math.Clamp(count,1,200),SceneActors.ShotIntervalMs(v.Weapon))});Message?.Invoke(count==1?$"{SceneActors.WeaponName(a.Weapon)} shot at {TimelineInk.Clock(t)}.":$"{count} shots from {TimelineInk.Clock(t)}.");}
 internal void ActorAct(string kind)
 {
  if(Selected?.Actor is not { } a)return;var t=binding.Time;var seconds=Bodies?.ActorActionSeconds(a.Weapon,kind)??0;
  if(seconds<=0){Message?.Invoke($"The {SceneActors.WeaponName(a.Weapon)} has no {kind} animation in this build.");return;}
  EditActor(v=>v with{Actions=SceneActors.WithAction(v.Actions,t,kind)});Message?.Invoke($"{(kind==ActorSettings.Reload?"Reload":"Equip")} at {TimelineInk.Clock(t)} ({seconds:0.0} s).");
 }
 internal void ActorClear(bool fromPlayhead)
 {
  var t=binding.Time;EditActor(v=>v with{Shots=fromPlayhead&&v.Shots?.Where(x=>x<t).ToArray() is {Length:>0} shots?shots:null,Actions=fromPlayhead&&v.Actions?.Where(x=>x.TimeMs<t).ToArray() is {Length:>0} actions?actions:null});
  Message?.Invoke(fromPlayhead?"Shots and actions from the playhead on removed.":"Every shot and action removed.");
 }
 // Keys the walk as a straight line at a steady speed: here at the playhead, there when the distance is covered, facing the way it goes.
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
 void ActorMoveToView(double speed){if(ViewPoint() is { } p)ActorMoveTo(p,speed);else Message?.Invoke("Look at the floor where the actor should go.");}
 // Turns the actor and tilts its aim toward a point (keyed at the playhead where those values are animated).
 internal void ActorAimAt(Point3D target)
 {
  if(Shown is not {Kind:"actor",Actor:{ } a} o)return;var eye=new Point3D(o.X,o.Y,o.Z+RecordedSecondActor.CapsuleHalfHeightCm+match.EyeOffsetCm-20*a.Crouch);var d=target-eye;var flat=Math.Sqrt(d.X*d.X+d.Y*d.Y);if(d.Length<1)return;
  Edit(v=>v with{Yaw=flat<1?v.Yaw:CameraMath.Wrap(Math.Atan2(d.Y,d.X)*180/Math.PI),Actor=v.Actor! with{AimPitch=Math.Clamp(Math.Atan2(d.Z,flat)*180/Math.PI,-89,89)}});
 }
 void ActorAimAtView(){var c=camera();var eye=new Point3D(c.X,c.Y,c.Z);var forward=NativeStage.CameraBasis(c).Forward;ActorAimAt(WorldRays.Current?.Hit(eye,forward,20000) is { } hit?eye+forward*hit.Distance:eye+forward*2000);}
 void ActorRows(SceneObject o)
 {
  var a=o.Actor!;var bodies=Bodies;var agents=bodies?.ActorAgents??[a.Agent];var guns=bodies?.ActorWeapons??[a.Weapon];
  var agent=new ComboBox{Name="ActorAgent",ItemsSource=agents.Select(AgentDisplayNames.Name).ToArray(),SelectedIndex=agents.ToList().IndexOf(a.Agent),MaxDropDownHeight=300,Focusable=false};
  // A name still at its default ("Gekko actor") follows the agent; a name the user typed stays.
  agent.SelectionChanged+=(s,e)=>{if(updating||agent.SelectedIndex<0)return;var chosen=agents[agent.SelectedIndex];Edit(v=>v.Actor is { } was?v with{Name=v.Name==AgentDisplayNames.Name(was.Agent)+" actor"?AgentDisplayNames.Name(chosen)+" actor":v.Name,Actor=was with{Agent=chosen}}:v);};Props.Row(detail,"Agent",agent,"The agent bodies loaded for this replay.");
  var gun=new ComboBox{Name="ActorWeapon",ItemsSource=guns.Select(SceneActors.WeaponName).ToArray(),SelectedIndex=guns.ToList().IndexOf(a.Weapon),MaxDropDownHeight=300,Focusable=false};
  gun.SelectionChanged+=(s,e)=>{if(!updating&&gun.SelectedIndex>=0)EditActor(v=>v with{Weapon=guns[gun.SelectedIndex]});};Props.Row(detail,"Weapon",gun,"The held weapon with its default look. It sets the hold, the recoil and the reload.");
  refresh.Add(()=>{if(Shown?.Actor is { } v){agent.SelectedIndex=agents.ToList().IndexOf(v.Agent);gun.SelectedIndex=guns.ToList().IndexOf(v.Weapon);}});
  foreach(var id in new[]{"x","y","z","yaw","actor-pitch","actor-crouch"})Field(detail,id);
  var motion=new TextBlock{Name="ActorMotion",Foreground=Props.Text,FontSize=11.5,VerticalAlignment=VerticalAlignment.Center};Props.Row(detail,"Motion",motion,"Walking and running come from the keyed position: under about 250 cm/s the actor walks, a run is about 540 cm/s.");
  refresh.Add(()=>{if(Shown is { } v){var m=SceneActors.MotionAt(RenderSettings.SceneKeys,v,binding.Time);motion.Text=m.Speed<12?"Standing":$"{(m.Speed<255?"Walking":"Running")} {m.Speed:0} cm/s";}});
  Props.Buttons(detail,Props.Command("Walk to view","ActorWalkToView",()=>ActorMoveToView(ActorWalkSpeed),"Key a walk from where the actor stands now to the floor point the camera looks at, starting at the playhead."),
   Props.Command("Run to view","ActorRunToView",()=>ActorMoveToView(ActorRunSpeed),"Key a run from where the actor stands now to the floor point the camera looks at, starting at the playhead."),
   Props.Command("Aim at view","ActorAimAtView",ActorAimAtView,"Turn the actor and tilt its aim toward the point the camera looks at."));
  Props.Buttons(detail,Props.Command("Shoot","ActorShoot",()=>ActorShoot(1),"One shot at the playhead."),Props.Command("Burst","ActorBurst",()=>ActorShoot(ActorBurstCount),"Several shots from the playhead at the weapon's fire rate."),
   Props.Command("Reload","ActorReload",()=>ActorAct(ActorSettings.Reload),"Start a reload at the playhead."),Props.Command("Equip","ActorEquip",()=>ActorAct(ActorSettings.Equip),"Pull the weapon out at the playhead."));
  var burst=new ValueField("ActorBurstCount",2,200,1,0,"shots");burst.SetValue(ActorBurstCount);burst.ValueChanged+=v=>ActorBurstCount=(int)Math.Round(v);Props.Row(detail,"Burst length",burst);
  var events=new TextBlock{Name="ActorEvents",TextWrapping=TextWrapping.Wrap,Foreground=Props.Text,FontSize=11.5,VerticalAlignment=VerticalAlignment.Center};Props.Row(detail,"Performance",events);
  refresh.Add(()=>
  {
   if(Shown?.Actor is not { } v)return;var t=binding.Time;var shots=v.Shots?.Count??0;var reloads=v.Actions?.Count(x=>x.Kind==ActorSettings.Reload)??0;var equips=(v.Actions?.Count??0)-reloads;
   var next=(v.Shots??[]).Where(x=>x>t).Select(x=>(Time:x,Name:"shot")).Concat((v.Actions??[]).Where(x=>x.TimeMs>t).Select(x=>(Time:x.TimeMs,Name:x.Kind))).OrderBy(x=>x.Time).FirstOrDefault();
   events.Text=shots+reloads+equips==0?"Nothing yet":$"{shots} shots · {reloads} reloads · {equips} equips"+(next.Name is null?"":$" · next {next.Name} in {(next.Time-t)/1000d:0.00} s");
  });
  Props.Buttons(detail,Props.Command("Clear from playhead","ActorClearAfter",()=>ActorClear(true),"Remove the shots, reloads and equips at and after the playhead."),Props.Command("Clear all","ActorClearAll",()=>ActorClear(false),"Remove every shot, reload and equip."));
  var effects=Props.Toggle(detail,"Shot effects","ActorShotEffects",v=>{if(!updating)EditActor(x=>x with{ShotEffects=v});},"A muzzle flash and a tracer for each shot, along the actor's aim to the first surface.");refresh.Add(()=>effects.IsChecked=Shown?.Actor?.ShotEffects==true);
 }
}
