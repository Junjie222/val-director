using System.Numerics;
using System.Windows.Media.Media3D;
using NVector3=System.Numerics.Vector3;
using NQuaternion=System.Numerics.Quaternion;
namespace ValorantMvm;

// Authored actors (SceneActors.cs) posed through the recorded players' own animation path. An actor's state carries its shots and
// actions instead of a roster index, so every recorded lookup (weapon states, cosmetics, abilities, gunfire) is skipped for it.
sealed partial class RecordedPlayers
{
 // Ads: 0 hip, 1 aiming down sights. Skin: a cosmetic key, or null for the default gun.
 internal sealed record AuthoredActor(long[] Shots,ActorAction[] Actions,string Signature,double Ads=0,string? Skin=null);
 // Muzzle is the gun's barrel tip in native space; Eye and Aim give the line its shots travel along.
 internal sealed record ActorPose(Instance Instance,SceneObject Object,Point3D? Muzzle,Point3D Eye,Vector3D Aim);
 internal const int ActorGuidBase=-1000;
 internal static bool IsActor(Instance instance)=>instance.Guid<=ActorGuidBase;
 internal static bool ActorGunDropOff=>Environment.GetEnvironmentVariable("MVM_ACTOR_GUN_DROP_OFF")=="1";
 internal IReadOnlyList<string> ActorAgents=>[..rigs.Keys.Order(StringComparer.Ordinal)];
 internal IReadOnlyList<string> ActorWeapons=>[..weapons.Keys.Order(StringComparer.Ordinal)];
 // The standing death animations (falls in mid-air and landings are left out: an actor dies where it stands).
 internal IReadOnlyList<string> ActorDeaths=>[..clips.Keys.Where(n=>n.StartsWith("TP_Core_Death_",StringComparison.Ordinal)&&!n.Contains("InAir",StringComparison.Ordinal)&&!n.Contains("_Land_",StringComparison.Ordinal)&&!n.EndsWith("_Splat",StringComparison.Ordinal)).Order(StringComparer.Ordinal)];
 internal const string ActorDefaultDeath="TP_Core_Death_Body_Front_SM";
 // Whether the weapon has a raised, aiming-down-sights hold.
 internal bool ActorHasAds(string weapon)=>clips.ContainsKey($"TP_Core_{Family(weapon)}_S0_AltIdlePose_UB");
 // A recorded player scoped in. The replay records each weapon's zoom state edges; the third-person raise is the weapon's own
 // aim-down-sights hold, eased in over 150 ms and out over 120 ms (the blend times are a presentation estimate, not recorded).
 // MVM_TP_ADS_OFF=1 keeps recorded players at the hip as before.
 internal static bool ThirdPersonAdsOff=>Environment.GetEnvironmentVariable("MVM_TP_ADS_OFF")=="1";
 static bool Scoped(RecordedWeaponState.State? zoom)=>zoom?.Name?.StartsWith("ZoomStateLevel",StringComparison.Ordinal)==true;
 float RecordedAds(AnimationState state)
 {
  if(ThirdPersonAdsOff||state.IsDead||state.Player<0||weaponStates?.At(state.Player,state.TimeMs) is not {ZoomState:{ } zoom} now||!ActorHasAds(state.Weapon))return 0;
  var before=zoom.StartMs>0?weaponStates.At(state.Player,zoom.StartMs-1):null;var was=before?.WeaponGuid==now.WeaponGuid&&Scoped(before.ZoomState);
  return Scoped(zoom)?was?1:(float)BodyMotion.Smooth(0,150,state.TimeMs-zoom.StartMs):was?1-(float)BodyMotion.Smooth(0,120,state.TimeMs-zoom.StartMs):0;
 }
 internal double ThirdPersonAdsForChecks(int player,long time)=>AnimationAt(player,time) is {IsDead:false} state?RecordedAds(state):0;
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
  if(state.IsDead)return null;
  for(var i=actor.Actions.Length-1;i>=0;i--)
  {
   var action=actor.Actions[i];if(action.TimeMs>state.TimeMs||action.Kind is not (ActorSettings.Reload or ActorSettings.Equip))continue;var name=action.Kind==ActorSettings.Reload?"Reload":"Equip";var family=state.Weapon=="Compact"?"Compact":Family(state.Weapon);
   if(clips.GetValueOrDefault($"TP_Core_{family}_S0_{name}_UB") is not { } clip)return null;var end=action.TimeMs+(long)(clip.Length*1000);return state.TimeMs<end?new(name,clip,action.TimeMs,end):null;
  }
  return null;
 }
 // The preset animation (SceneActors.Presets) an actor is playing at the state's time, and the seconds into it.
 sealed record Playing(SceneActors.Preset Preset,Clip[] Clips,double Seconds,double Length);
 Clip[]? PresetClips(SceneActors.Preset preset,string weapon)
 {
  if(preset.Weapon is { } only&&only!=weapon)return null;var family=weapon=="Compact"?"Compact":Family(weapon);var list=new Clip[preset.Clips.Length];
  for(var i=0;i<list.Length;i++){if(!clips.TryGetValue(string.Format(preset.Clips[i],family),out var clip)||preset.Additive&&!clip.Additive||clip.Additive&&preset.Key==clip.Name)return null;list[i]=clip;}
  return list;
 }
 static double PresetLength(SceneActors.Preset preset,Clip[] list)=>Math.Max(preset.HoldSeconds,list.Sum(c=>(double)c.Length));
 // The presets this build can play with the weapon, and how long one lasts (0 where it cannot).
 internal IReadOnlyList<SceneActors.Preset> ActorPresets(string weapon)=>[..SceneActors.Presets.Where(p=>PresetClips(p,weapon) is not null)];
 internal double ActorPresetSeconds(string weapon,string key)=>SceneActors.FindPreset(key) is { } preset&&PresetClips(preset,weapon) is { } list?PresetLength(preset,list):0;
 // Everything this actor can play with the weapon, for the animation library.
 internal AnimationCatalog.Entry[] ActorLibrary(string agent,string weapon)
 {
  var presets=ActorPresets(weapon);return AnimationCatalog.Build(agent,weapon,clips.Values.Where(c=>!c.Additive).Select(c=>(c.Name,(double)c.Length)),presets,k=>ActorPresetSeconds(weapon,k),presets.SelectMany(p=>PresetClips(p,weapon)??[]).Select(c=>c.Name),
   ActorDeaths.Select(d=>(d,(double)clips[d].Length)),kind=>ActorActionSeconds(weapon,kind));
 }
 Playing? AuthoredPlay(AnimationState state,AuthoredActor actor)
 {
  if(state.IsDead)return null;
  for(var i=actor.Actions.Length-1;i>=0;i--)
  {
   var action=actor.Actions[i];if(action.TimeMs>state.TimeMs||action.Kind!=ActorSettings.Play)continue;
   if(SceneActors.FindPreset(action.Clip) is not { } preset||PresetClips(preset,state.Weapon) is not { } list)return null;
   var length=action.EndMs is { } until?(until-action.TimeMs)/1000d:PresetLength(preset,list);var seconds=(state.TimeMs-action.TimeMs)/1000d;return seconds<length?new(preset,list,seconds,length):null;
  }
  return null;
 }
 void ApplyPreset(Trs[] pose,Playing play,float still)
 {
  var weight=(float)(BodyMotion.Smooth(0,.12,play.Seconds)*(1-BodyMotion.Smooth(Math.Max(0,play.Length-.18),play.Length,play.Seconds)));
  var (index,at)=SceneActors.ClipAt([..play.Clips.Select(c=>(double)c.Length)],play.Seconds,play.Length,play.Preset.Loop);var clip=play.Clips[index];var seconds=(float)at;
  if(play.Preset.Additive){Add(pose,clip,seconds,weight,false);return;}
  Replace(pose,clip,seconds,weight,true,false);
  if(play.Preset.Full)Replace(pose,clip,seconds,weight,false,false);
  else if(clip.Name.EndsWith("_UB",StringComparison.Ordinal)&&clips.GetValueOrDefault(clip.Name[..^3]+"_LB") is { } legs)Replace(pose,legs,seconds,weight*still,false,false);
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
 // The gun leaves the hand at the death: from where it was held it falls under gravity, turns onto its side and comes to rest on the
 // floor the actor stands on. A presentation fall, not physics: it does not bounce, slide or meet the map.
 internal static Matrix4x4 DroppedGun(Matrix4x4 held,double seconds)
 {
  const float rest=.035f,gravity=9.8f;var t=(float)Math.Max(0,seconds);var start=held.Translation;var landing=MathF.Sqrt(Math.Max(0,start.Y-rest)*2/gravity);var fall=Math.Min(t,landing);
  var barrel=NVector3.TransformNormal(NVector3.UnitX,held);var heading=new NVector3(barrel.X,0,barrel.Z);heading=heading.LengthSquared()>1e-8f?NVector3.Normalize(heading):NVector3.UnitX;var side=NVector3.Cross(NVector3.UnitY,heading);
  var scale=new NVector3(NVector3.TransformNormal(NVector3.UnitX,held).Length(),NVector3.TransformNormal(NVector3.UnitY,held).Length(),NVector3.TransformNormal(NVector3.UnitZ,held).Length());
  var unit=held;unit.Translation=NVector3.Zero;if(scale.X>1e-6f&&scale.Y>1e-6f&&scale.Z>1e-6f)unit=Matrix4x4.CreateScale(1/scale.X,1/scale.Y,1/scale.Z)*unit;
  var flat=new Matrix4x4(heading.X,heading.Y,heading.Z,0,side.X,side.Y,side.Z,0,0,1,0,0,0,0,0,1);
  var turn=NQuaternion.Slerp(NQuaternion.Normalize(NQuaternion.CreateFromRotationMatrix(unit)),NQuaternion.Normalize(NQuaternion.CreateFromRotationMatrix(flat)),landing<=0?1:(float)BodyMotion.Smooth(0,1,fall/landing));
  var place=new NVector3(start.X+heading.X*.25f*fall,Math.Max(rest,start.Y-gravity*fall*fall/2),start.Z+heading.Z*.25f*fall);
  return Matrix4x4.CreateScale(scale)*Matrix4x4.CreateFromQuaternion(turn)*Matrix4x4.CreateTranslation(place);
 }
 // Where the fallen body settles on the floor (CorpseContact), solved once per death from its final pose.
 readonly Dictionary<string,Vector3D> actorCorpses=new(StringComparer.Ordinal);
 Vector3D CorpseTarget(WorldRays rays,Rig rig,AnimationState state)
 {
  var global=GlobalsAt(rig,state);var radians=-state.Sample.ViewYawDeg*Math.PI/180;var c=Math.Cos(radians);var s=Math.Sin(radians);var bones=new List<CorpseContact.Bone>();
  for(var i=0;i<rig.Names.Length;i++)
  {
   var name=rig.Names[i];var torso=name is "Head" or "Neck" or "Pelvis"||name.StartsWith("Spine",StringComparison.Ordinal);
   if(!torso&&!(name is "L_Hand" or "R_Hand" or "L_Foot" or "R_Foot" or "L_Elbow" or "R_Elbow" or "L_Knee" or "R_Knee"))continue;
   var o=Native(NVector3.Transform(NVector3.Zero,global[i]),100);bones.Add(new(new(c*o.X-s*o.Y,s*o.X+c*o.Y,o.Z),torso));
  }
  return bones.Count==0?default:CorpseContact.Solve(rays,PresentationRoot(state),bones);
 }
 // `o` is the actor object as SceneActors.Evaluate gives it for `time` (its keyed position, yaw, aim and crouch; after a death, as it
 // was when it died); `slot` is its index among the scene objects. The object's point is where the feet stand and its yaw is the
 // facing (local +X forward, as lights and props).
 internal IReadOnlyList<string> BoneNamesForAgent(string agent)=>rigs.TryGetValue(agent,out var rig)?Array.AsReadOnly(rig.Names):Array.Empty<string>();
 internal (Point3D Origin,Vector3D X,Vector3D Y,Vector3D Z)? ActorBoneFrameAt(int slot,SceneObject o,long time,SceneActors.Motion motion,string bone)
 {
  if(!TryBuildActorState(slot,o,time,motion,out var rig,out var state,out _,out _,out _,out _))return null;
  var index=Array.IndexOf(rig.Names,bone);if(index<0)return null;
  var global=GlobalsAt(rig,state);var root=PresentationRoot(state);return BoneWorldFrame(global[index],root,root.Z,state.Sample.ViewYawDeg);
 }
 bool TryBuildActorState(int slot,SceneObject o,long time,SceneActors.Motion motion,out Rig rig,out AnimationState state,out AnimationState alive,out string weapon,out ActorSettings actor,out SceneActors.Air? air)
 {
  rig=null!;state=null!;alive=null!;weapon="";actor=null!;air=null;
  if(o.Actor?.EquippedAt(time) is not { } a||!rigs.TryGetValue(a.Agent,out var foundRig))return false;
  rig=foundRig;actor=a;weapon=weapons.ContainsKey(a.Weapon)?a.Weapon:"";var yaw=-o.Yaw;var crouch=Math.Clamp(a.Crouch,0,1);var ads=ActorHasAds(weapon)?Math.Clamp(a.Ads,0,1):0;
  var shots=a.Shots is { } s?s as long[]??[..s]:[];var actions=SceneActors.WithPreview(a.Actions is { } x?x as ActorAction[]??[..x]:[],o.Id,time);var death=SceneActors.DeathAt(actions,time);var at=death?.TimeMs??time;
  air=death is not null?null:SceneActors.Preview?.Id==o.Id?SceneActors.AirAt(actions,time):SceneActors.AirAt(a,time);var recent=string.Join(',',shots.Where(t=>t<=at&&at-t<4000));var action=actions.LastOrDefault(v=>v.TimeMs<=at&&v.Kind is ActorSettings.Reload or ActorSettings.Equip);
  if(air is {Kind:"Jump" or "Falling"})motion=motion with{Speed=0};
  var played=actions.LastOrDefault(v=>v.TimeMs<=at&&v.Kind==ActorSettings.Play);var signature=FormattableString.Invariant($"{played?.TimeMs}:{played?.Clip}:{played?.EndMs}:{o.Id}:{weapon}:{a.Skin}:{motion.Speed:R}:{motion.Direction:R}:{motion.Cycles:R}:{crouch:R}:{ads:R}:{a.AimPitch:R}:{recent}:{action?.TimeMs}:{action?.Kind}:{air?.Kind}:{air?.StartMs}:{air?.LandStartMs}:{Math.Round((air?.VerticalCmPerSecond??0)/25)}");
  var feet=new Point3D(o.X,o.Y,o.Z+(air?.HeightCm??0));var sample=new PlayerSample(true,"Authored actor",new Point3D(feet.X,feet.Y,feet.Z+RecordedSecondActor.CapsuleHalfHeightCm),yaw,a.AimPitch,crouch>.5);
  var moving=new BodyMotion.State(motion.Speed,motion.Direction,motion.Cycles,crouch,0,0,0,air?.Kind??"",air?.StartMs??0,air?.LandStartMs??0,air?.VerticalCmPerSecond??0);
  var authored=new AuthoredActor(shots,actions,signature,ads,a.Skin);state=new AnimationState(-1-slot,at,sample,weapon,moving,false,0,0,"",1){Actor=authored};if(death is null&&AuthoredPlay(state,authored) is {Preset.HideWeapon:true})state=state with{HideWeapon=true};alive=state;
  if(death is not null)
  {
   var clip=death.Clip is { } named&&clips.ContainsKey(named)?named:clips.ContainsKey(ActorDefaultDeath)?ActorDefaultDeath:"TP_Core_Death_BodyN_Small";var age=time-death.TimeMs;
   state=new AnimationState(-1-slot,at,sample,weapon,moving,true,death.TimeMs,age,clip,1){Actor=authored,DeathEvidence="authored death"};
   if(CorpseContact.Enabled&&WorldRays.Current is { } rays)
   {
    Vector3D settle;var key=FormattableString.Invariant($"{rays.Identity}:{signature}:{clip}:{o.X:R}:{o.Y:R}:{o.Z:R}:{yaw:R}");
    lock(actorCorpses){if(!actorCorpses.TryGetValue(key,out settle)){settle=CorpseTarget(rays,rig,state with{DeathAgeMs=3000});if(actorCorpses.Count>256)actorCorpses.Clear();actorCorpses[key]=settle;}}
    state=state with{CorpseOffset=settle*BodyMotion.Smooth(0,Math.Clamp(clips[clip].Length*1000,300,1400),age)};
   }
  }
  return true;
 }
 internal ActorPose? Actor(int slot,SceneObject o,long time,SceneActors.Motion motion)
 {
  if(!TryBuildActorState(slot,o,time,motion,out var rig,out var state,out var alive,out var weapon,out var a,out var air))return null;
  var yaw=-o.Yaw;var crouch=Math.Clamp(a.Crouch,0,1);
  return FinishActor(slot,o,rig,state,alive,weapon,a,air,yaw,crouch,motion);
 }
 ActorPose FinishActor(int slot,SceneObject o,Rig rig,AnimationState state,AnimationState alive,string weapon,ActorSettings a,SceneActors.Air? air,double yaw,double crouch,SceneActors.Motion motion)
 {
  var (body,socket)=Pose(rig,state);var parts=new List<Part>(body);var guns=0;var selected=WeaponFor(state);
  if(state.IsDead&&!ActorGunDropOff)socket=DroppedGun(Pose(rig,alive).Socket,state.DeathAgeMs/1000d);
  if(selected.Parts is { } gun&&!state.HideWeapon)guns+=AddHeldMeshes(parts,rig,state,socket,ActionGun(state,selected.Status)??gun,!state.IsDead||ActorGunDropOff);
  var current=ActionAt(state);var label=state.IsDead?$"{state.DeathClip} / authored death / {state.DeathAgeMs} ms":$"{(crouch>.5?"crouch ":"")}{(air is { } inAir?inAir.Kind.ToLowerInvariant():motion.Speed<12?"idle":motion.Speed<255?"walk":"walk/run blend")} / {(current is null?"locomotion":current.State+" (authored)")} / authored actor, inferred Core graph, phase and additive blending";
  var root=PresentationRoot(state);var radians=-yaw*Math.PI/180;var c=Math.Cos(radians);var sin=Math.Sin(radians);Point3D? muzzle=null;
  if(guns>0&&!state.IsDead&&weaponMuzzles.TryGetValue(weapon,out var tip)){var local=Native(NVector3.Transform(tip,socket),100);muzzle=new(root.X+c*local.X-sin*local.Y,root.Y+sin*local.X+c*local.Y,root.Z+local.Z);}
  var pitch=a.AimPitch*Math.PI/180;var aim=new Vector3D(c*Math.Cos(pitch),sin*Math.Cos(pitch),Math.Sin(pitch));var eye=new Point3D(root.X,root.Y,root.Z+RecordedSecondActor.CapsuleHalfHeightCm+match.EyeOffsetCm-20*crouch);
  return new(new(ActorGuidBase-slot,-1-slot,root,yaw,parts,body.Length,guns,weapon,label,1,state.IsDead,state.DeathAgeMs,selected.Key,selected.Status),o,muzzle,eye,aim);
 }
}
