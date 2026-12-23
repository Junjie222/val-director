using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// The spike in the match: on its carrier's back or in the hands, thrown, on the ground, being planted, planted with its light, being defused;
// and hands that hold a defuser, a totem or nothing. Who has the spike, its flight, its place and heading and every plant and defuse are
// recorded (SpikeData), so are the equipment in a player's hands (MatchData) and the effects that start and stop its moves
// (RecordedAbilityEffects). Meshes, clips, sockets and lights are the installed game's own (SpikeLibrary). Reconstructed: the idle clips'
// phase and the flashes between two beeps. MVM_SPIKE_OFF=1 = nothing of it.
static class SpikePresentation
{
 internal const string Carried="BombEquippable",DefuserClass="Bomb_Defuser",Evidence="recorded equipment, plant, defuse and effect times; native clips of the equipment class; idle phase reconstructed";
 internal const int WorldGuid=-41001;
 const double GlowStep=.25;
 // ---- first person ----
 internal static PovRigAnimation.AbilityRequest? Hands(ReplayFrame frame)
 {
  if(frame.Pov==PovKind.None||frame.ActorView is not null||SpikeLibrary.Load() is not { } library)return null;var player=PresentationBindings.Player(frame);if(player<0)return null;
  var match=MatchData.LoadBundled();return match.EquipmentAt(player,frame.TimeMs) is { } name&&library.FirstPerson.TryGetValue(name,out var hands)?HandsAt(hands,match.EquipmentStartAt(player,frame.TimeMs),SpikeData.LoadBundled(),player,frame.TimeMs,library.HandEffects,Moves(player,match.EquipmentStartAt(player,frame.TimeMs),frame.TimeMs)):null;
 }
 internal static PovRigAnimation.AbilityRequest HandsAt(SpikeLibrary.Hands hands,long equippedMs,SpikeData spike,int player,long timeMs,AbilityViewmodels.Ability? effects=null,IReadOnlyList<Move>? moves=null)
 {
  var layers=new List<AbilityViewmodels.Layer>();var phase="idle";var lit=false;
  foreach(var (action,startMs,endMs) in Actions(spike,player,equippedMs,timeMs))
  {
   var played=ActionLayers(hands.Montages,action,startMs,endMs,timeMs);if(played.Count>0){layers.AddRange(played);phase=action;}
   if(action=="plant"&&endMs is null&&(timeMs-startMs)/1000d>=hands.LitFrom)lit=hands.RigLit is not null;
  }
  if(effects is not null&&moves is not null)foreach(var move in moves){var played=ActionLayers(effects,move.Action,move.StartMs,move.EndMs<=timeMs?move.EndMs:null,timeMs);if(played.Count>0){layers.AddRange(hands.Rig is null?played.Where(l=>l.Target!="gun"):played);phase=move.Action;}}
  var idle=Math.Max(0,(timeMs-equippedMs)/1000d);string? Slot(string name)=>hands.Slots.GetValueOrDefault(name);
  return new((lit?hands.RigLit:hands.Rig)??"Hands:"+hands.EquipmentClass,phase,equippedMs,true,Evidence){Layered=new(hands.Slots["arms_reference"],Slot("arms_idle"),idle,Slot("arms_run"),Slot("arms_walk"),Slot("arms_crouch_walk"),Slot("gun_idle"),idle,true,Slot("gun_run"),layers,[],phase,Evidence){BaseSeconds=idle}};
 }
 // A recorded effect of a player that moves its hands, by the effect's name; EndMs is null for one that plays to its own end.
 internal sealed record Move(string Action,long StartMs,long? EndMs);
 sealed class MovesOfPlayers(Dictionary<int,Move[]> all){internal IReadOnlyList<Move> Of(int player)=>all.GetValueOrDefault(player)??[];}
 // The moves that began while the player held what it holds now; an effect can be recorded a moment before the equipment.
 static IReadOnlyList<Move> Moves(int player,long equippedMs,long timeMs)=>Moves(RecordedAbilityEffects.LoadBundled().Project(data=>new MovesOfPlayers(data.Effects.GroupBy(e=>e.Player).ToDictionary(g=>g.Key,g=>g.Select(e=>new Move(Leaf(e.Path),e.TimeMs,e.StopMs)).ToArray()))).Of(player),equippedMs,timeMs);
 internal static IReadOnlyList<Move> Moves(IReadOnlyList<Move> recorded,long equippedMs,long timeMs)
 {var found=new List<Move>();for(var i=recorded.Count-1;i>=0&&recorded[i].StartMs>=equippedMs-150;i--)if(recorded[i].StartMs<=timeMs)found.Add(recorded[i]);found.Reverse();return found;}
 internal static string Leaf(string path){var name=path[(path.LastIndexOf('/')+1)..];var dot=name.IndexOf('.');return dot<0?name:name[..dot];}
 // What a player does with the object in its hands at a time: draws it, plants, defuses. An action's end is null while it runs on.
 internal static IEnumerable<(string Action,long StartMs,long? EndMs)> Actions(SpikeData spike,int player,long equippedMs,long timeMs)
 {
  yield return("equip",equippedMs,null);
  // A broken-off plant or defuse blends out; a finished one ends with the object leaving the hands.
  if(spike.Plants.LastOrDefault(p=>p.Player==player&&p.CreatureGuid is null&&p.StartMs<=timeMs&&p.StartMs>=equippedMs-100) is { } plant)yield return("plant",plant.StartMs,plant.EndMs<=timeMs?plant.EndMs:null);
  if(spike.Defuses.LastOrDefault(d=>d.Player==player&&d.CreatureGuid is null&&d.StartMs<=timeMs&&d.EndMs>=equippedMs-100) is { } defuse)yield return("defuse",defuse.StartMs,defuse.EndMs<=timeMs?defuse.EndMs:null);
 }
 internal static IReadOnlyList<AbilityViewmodels.Layer> ActionLayers(AbilityViewmodels.Ability montages,string action,long startMs,long? endMs,long timeMs)
 {
  var elapsed=(timeMs-startMs)/1000d;if(elapsed<0)return [];var layers=AbilityViewmodels.SampleMontageLayers(montages,action,elapsed);if(endMs is not { } end||layers.Count==0)return layers;
  var blend=montages.Montages.Where(m=>m.Fxc==action).Max(m=>m.BlendOut);var left=blend>0?1-(timeMs-end)/1000d/blend:0;return left<=1e-6?[]:layers.Select(l=>l with{Weight=l.Weight*Math.Min(1,left)}).ToArray();
 }
 // ---- the body in third person ----
 internal static IReadOnlyList<RecordedPlayers.HeldLayer> BodyPose(int player,long timeMs)
 {
  if(SpikeLibrary.Load() is not { } library)return [];var match=MatchData.LoadBundled();
  if(match.EquipmentAt(player,timeMs) is not { } name||!library.FirstPerson.ContainsKey(name))return [];var since=match.EquipmentStartAt(player,timeMs);
  return BodyPoseAt(library.Bodies.GetValueOrDefault(name)??new(name,null,new Dictionary<string,string>(),SpikeLibrary.Nothing),since,SpikeData.LoadBundled(),player,timeMs,library.BodyEffects,Moves(player,since,timeMs));
 }
 internal static IReadOnlyList<RecordedPlayers.HeldLayer> BodyPoseAt(SpikeLibrary.Hands body,long equippedMs,SpikeData spike,int player,long timeMs,AbilityViewmodels.Ability? effects=null,IReadOnlyList<Move>? moves=null)
 {
  var layers=new List<RecordedPlayers.HeldLayer>();var held=Math.Max(0,(timeMs-equippedMs)/1000d);var weight=Math.Min(1,held/.15);
  if(body.Slots.GetValueOrDefault("upper_idle") is { } upper)layers.Add(new(upper,held,weight,true,true));if(body.Slots.GetValueOrDefault("upper_add") is { } added)layers.Add(new(added,held,weight,true,true));
  foreach(var (action,startMs,endMs) in Actions(spike,player,equippedMs,timeMs))foreach(var layer in ActionLayers(body.Montages,action,startMs,endMs,timeMs))layers.Add(new(layer.Clip,layer.Seconds,layer.Weight,layer.Target=="upper",false));
  if(effects is not null&&moves is not null)foreach(var move in moves)foreach(var layer in ActionLayers(effects,move.Action,move.StartMs,move.EndMs<=timeMs?move.EndMs:null,timeMs))layers.Add(new(layer.Clip,layer.Seconds,layer.Weight,layer.Target=="upper",false));
  return layers;
 }
 // The objects a body carries, in its own frame: what the hands hold, and the spike on the back while something else is out.
 internal static IReadOnlyList<RecordedPlayers.Part> BodyParts(RecordedPlayers.AbilityAttachmentContext context)
 {
  if(SpikeLibrary.Load() is not { } library)return [];
  try
  {
   var match=MatchData.LoadBundled();var spike=SpikeData.LoadBundled();var name=match.EquipmentAt(context.Player,context.TimeMs);
   var parts=new List<RecordedPlayers.Part>();
   if(name is not null&&library.Held.TryGetValue(name,out var held)){var since=match.EquipmentStartAt(context.Player,context.TimeMs);parts.AddRange(Mounted(library,held,context.BodyBone,context.TimeMs,Actions(spike,context.Player,since,context.TimeMs),Moves(context.Player,since,context.TimeMs)));}
   if(library.Back is { } back&&name!=Carried&&spike.Carries(context.Player,context.TimeMs))parts.AddRange(Mounted(library,back,context.BodyBone,context.TimeMs,[],[]));
   return parts;
  }
  catch(Exception error)when(SpikeLibrary.Recoverable(error)){return [];}
 }
 internal static IReadOnlyList<RecordedPlayers.Part> Mounted(SpikeLibrary library,SpikeLibrary.Mount mount,Func<string,Matrix4x4?> bodyBone,long timeMs,IEnumerable<(string Action,long StartMs,long? EndMs)> actions,IReadOnlyList<Move> moves)
 {
  if(bodyBone(mount.Bone) is not { } bone||library.Rig(mount.Object) is not { } rig)return [];var local=rig.Bind.ToArray();var power=0d;
  void Lay(string clip,double seconds,double weight){if(library.Clips.TryGetValue(clip,out var c))ThirdPersonAbilityAttachments.ApplyClip(rig,local,c,seconds,weight);}
  if(mount.Clip is { } idle)Lay(idle,0,1);
  foreach(var (action,startMs,endMs) in actions)
  {
   if(mount.Montages is { } montages)foreach(var layer in ActionLayers(montages,action,startMs,endMs,timeMs))Lay(layer.Clip,layer.Seconds,layer.Weight);
   if(action=="plant"&&endMs is null)power=library.Light.Planting((timeMs-startMs)/1000d);
  }
  foreach(var move in moves)foreach(var layer in ActionLayers(library.ObjectEffects,move.Action,move.StartMs,move.EndMs<=timeMs?move.EndMs:null,timeMs))Lay(layer.Clip,layer.Seconds,layer.Weight);
  return Lit(library,ThirdPersonAbilityAttachments.Skin(rig,ThirdPersonAbilityAttachments.Globals(rig,local),mount.Relative*bone),power);
 }
 // ---- the spike in the world ----
 // Where the spike stands, lies or flies: its place in native centimetres, its heading and tilt, the power of its lamps and whether the first
 // half of a defuse is done; null while a player or nobody has it.
 internal sealed record Standing(Point3D Root,double Yaw,string State,double Power,bool HalfDone,double Pitch=0);
 internal static Standing? StandingAt(SpikeData spike,long timeMs,SpikeLight light)
 {
  Point3D Native(SpikeData.Place p)=>new(p.X,-p.Y,p.Z);
  if(spike.PlantedAt(timeMs) is { } planted)
  {
   var over=timeMs>=planted.DefusedMs;return new(Native(planted.At),planted.Plant.Yaw,over?"defused":spike.DefusingAt(timeMs) is null?"planted":"defusing",over?0:light.Planted((timeMs-planted.StartMs)/1000d),over||timeMs>=planted.HalfMs);
  }
  return spike.DroppedAt(timeMs) is { } drop&&drop.PoseAt(timeMs) is var pose?new(Native(pose.At),pose.Yaw,"dropped",0,false,pose.Pitch):null;
 }
 static readonly object gate=new();static (SpikeLibrary? Library,string Key,RecordedPlayers.Part[] Parts) worldPose;static readonly Dictionary<(Material,int),Material> glowing=[];
 // One more instance for the players' list, so the raster, its shadows and the path tracer draw the spike as they draw a held gun.
 internal static RecordedPlayers.Instance? World(ReplayFrame frame)
 {
  if(!SpikeData.Available||SpikeLibrary.Load() is not { } library)return null;
  try
  {
   if(StandingAt(SpikeData.LoadBundled(),frame.TimeMs,library.Light) is not { } standing)return WithCreature(library,SpikeData.LoadBundled(),frame);
   var parts=WorldParts(library,standing);return parts.Length==0?null:new(WorldGuid,-1,standing.Root,standing.Yaw,parts,0,parts.Length,Carried,"spike "+standing.State+" / recorded place");
  }
  catch(Exception error)when(SpikeLibrary.Recoverable(error)){return null;}
 }
 // The spike in the hands of a creature that carries or plants it (SpikeCreature).
 static RecordedPlayers.Instance? WithCreature(SpikeLibrary library,SpikeData spike,ReplayFrame frame)
 {
  if(spike.CarrierAt(frame.TimeMs) is not{CreatureGuid:{ } guid} carry||frame.HidesPlayer(carry.Player)||NativeVfxScene.CreatureAt(guid,frame.TimeMs) is not { } creature||!library.Creatures.TryGetValue(creature.Mesh,out var mount)||library.Carrier(creature.Mesh) is not { } carrier)return null;
  if(AbilityCreatures.JointsAt(creature.Mesh,creature.At,creature.Age,creature.Life,creature.Guid,creature.Class) is not { } joints||joints.Length!=carrier.Joints*12)return null;
  var placed=creature.Component;placed.Append(creature.At(creature.Age));var root=new Point3D(placed.OffsetX,-placed.OffsetY,placed.OffsetZ);
  var hand=carrier.Hold*SpikeCreature.Gltf(joints.AsSpan(carrier.Joint*12,12))*SpikeCreature.Gltf([(float)placed.M11,(float)placed.M12,(float)placed.M13,(float)placed.M21,(float)placed.M22,(float)placed.M23,(float)placed.M31,(float)placed.M32,(float)placed.M33,0,0,0]);
  var planting=spike.Plants.Where(p=>p.CreatureGuid==guid&&p.StartMs<=frame.TimeMs&&p.EndMs>frame.TimeMs).Select(p=>("plant",p.StartMs,(long?)null)).ToArray();
  var held=library.Held.GetValueOrDefault(Carried);var parts=Mounted(library,mount with{Montages=held?.Montages},_=>hand,frame.TimeMs,planting,[]);
  return parts.Count==0?null:new(WorldGuid,-1,root,0,[..parts],0,parts.Count,Carried,"spike held by a creature / recorded carrier and way");
 }
 internal static RecordedPlayers.Part[] WorldParts(SpikeLibrary library,Standing standing)
 {
  lock(gate)
  {
   if(library.Standing(standing.State,standing.HalfDone) is not { } pose||library.Rig(pose.Object) is not { } rig)return [];
   var key=pose.Object+"|"+pose.Clip+"|"+pose.AtEnd;
   if(!ReferenceEquals(worldPose.Library,library)||worldPose.Key!=key)
   {
    var local=rig.Bind.ToArray();if(pose.Clip is { } name&&library.Clips.TryGetValue(name,out var clip))ThirdPersonAbilityAttachments.ApplyClip(rig,local,clip,pose.AtEnd?clip.Length:0,1);
    worldPose=(library,key,ThirdPersonAbilityAttachments.Skin(rig,ThirdPersonAbilityAttachments.Globals(rig,local),pose.Relative));
   }
   var parts=Lit(library,worldPose.Parts,standing.Power);return Math.Abs(standing.Pitch)<.01?parts:parts.Select(p=>p with{Vertices=Tilted(p.Vertices,standing.Pitch)}).ToArray();
  }
 }
 // The tilt of a thrown spike, nose up for a positive pitch, about its own left-right axis.
 static float[] Tilted(float[] vertices,double pitch)
 {
  var (sin,cos)=((float)Math.Sin(pitch*Math.PI/180),(float)Math.Cos(pitch*Math.PI/180));var turned=(float[])vertices.Clone();
  for(var i=0;i<turned.Length;i+=12)for(var at=i;at<i+6;at+=3){var (x,z)=(vertices[at],vertices[at+2]);turned[at]=x*cos-z*sin;turned[at+2]=x*sin+z*cos;}
  return turned;
 }
 // The same parts with the lamps at a power: 0 is the unlit lamp, 1 the game's own colour.
 static RecordedPlayers.Part[] Lit(SpikeLibrary library,RecordedPlayers.Part[] parts,double power)
 {
  var step=(int)Math.Round(Math.Clamp(power,0,8)/GlowStep);if(step==0||library.Lamps.Count==0)return parts;
  return parts.Select(p=>NativeCosmeticMaterials.TryGet(p.Material,out var binding)&&library.Lamps.TryGetValue(binding!.Name,out var colour)?p with{Material=Glow(library,p.Material,binding.Name,colour*(float)(step*GlowStep),step)}:p).ToArray();
 }
 static Material Glow(SpikeLibrary library,Material source,string name,Vector3 colour,int step)
 {
  lock(glowing)
  {
   if(glowing.TryGetValue((source,step),out var found))return found;
   using var json=JsonDocument.Parse(new JsonObject{["name"]=name,["textures"]=new JsonObject(),["native_parameters"]=new JsonObject{["BlendMode"]=0,["Scalars"]=new JsonObject(),["Colors"]=new JsonObject{["Emissive Color"]=new JsonObject{["R"]=colour.X,["G"]=colour.Y,["B"]=colour.Z,["A"]=1}},
    ["Properties"]=new JsonObject{["BasePropertyOverrides"]=new JsonObject{["ShadingModel"]="EMaterialShadingModel::MSM_Unlit"}}}}.ToJsonString());
   return glowing[(source,step)]=NativeCosmeticMaterials.Create(json.RootElement,library.Folder)??source;
  }
 }
 // ---- what is missing, in one line ----
 internal static string? Note()
 {
  if(SpikeLibrary.Off)return null;var recorded=SpikeData.LoadBundled();if(SpikeData.Problem is { } damaged)return damaged;
  if(SpikeLibrary.Available)return SpikeLibrary.Load() is null?SpikeLibrary.Problem:SpikeLibrary.Problem;
  return recorded.Any?"The spike is not shown: it is not prepared on this PC.":null;
 }
}
