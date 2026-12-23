using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// The spike in the match: on its carrier's back or in the hands, on the ground, being planted, planted with its light, being defused. Who has
// it, where it lies and every plant and defuse are recorded (SpikeData); the equipment in a player's hands is recorded (MatchData). Meshes,
// clips and sockets are the installed game's own (SpikeLibrary). Reconstructed: the phase inside a clip, which way a planted spike faces (its
// planter's recorded view) and the steps by which its light speeds up. MVM_SPIKE_OFF=1 = nothing of it.
static class SpikePresentation
{
 internal const string Carried="BombEquippable",DefuserClass="Bomb_Defuser",Evidence="recorded equipment, plant and defuse times; native clips of the equipment class; clip phase reconstructed";
 internal const int WorldGuid=-41001;
 const int GlowSteps=8;
 // ---- first person ----
 internal static PovRigAnimation.AbilityRequest? Hands(ReplayFrame frame)
 {
  if(frame.Pov==PovKind.None||frame.ActorView is not null||SpikeLibrary.Load() is not { } library)return null;var player=PresentationBindings.Player(frame);if(player<0)return null;
  var match=MatchData.LoadBundled();return match.EquipmentAt(player,frame.TimeMs) is { } name&&library.FirstPerson.TryGetValue(name,out var hands)?HandsAt(hands,match.EquipmentStartAt(player,frame.TimeMs),SpikeData.LoadBundled(),player,frame.TimeMs):null;
 }
 internal static PovRigAnimation.AbilityRequest HandsAt(SpikeLibrary.Hands hands,long equippedMs,SpikeData spike,int player,long timeMs)
 {
  var layers=new List<AbilityViewmodels.Layer>();var phase="idle";
  foreach(var (action,startMs,endMs) in Actions(spike,player,equippedMs,timeMs))
  {
   var played=ActionLayers(hands.Montages,action,startMs,endMs,timeMs);if(played.Count>0){layers.AddRange(played);phase=action;}
  }
  var idle=Math.Max(0,(timeMs-equippedMs)/1000d);string? Slot(string name)=>hands.Slots.GetValueOrDefault(name);
  return new(hands.Rig??"Hands:"+hands.EquipmentClass,phase,equippedMs,true,Evidence){Layered=new(hands.Slots["arms_reference"],Slot("arms_idle"),idle,Slot("arms_run"),Slot("arms_walk"),Slot("arms_crouch_walk"),Slot("gun_idle"),idle,true,Slot("gun_run"),layers,[],phase,Evidence){BaseSeconds=idle}};
 }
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
  return match.EquipmentAt(player,timeMs) is { } name&&library.Bodies.TryGetValue(name,out var body)?BodyPoseAt(body,match.EquipmentStartAt(player,timeMs),SpikeData.LoadBundled(),player,timeMs):[];
 }
 internal static IReadOnlyList<RecordedPlayers.HeldLayer> BodyPoseAt(SpikeLibrary.Hands body,long equippedMs,SpikeData spike,int player,long timeMs)
 {
  var layers=new List<RecordedPlayers.HeldLayer>();var held=Math.Max(0,(timeMs-equippedMs)/1000d);var weight=Math.Min(1,held/.15);
  if(body.Slots.GetValueOrDefault("upper_idle") is { } upper)layers.Add(new(upper,held,weight,true,true));if(body.Slots.GetValueOrDefault("upper_add") is { } added)layers.Add(new(added,held,weight,true,true));
  foreach(var (action,startMs,endMs) in Actions(spike,player,equippedMs,timeMs))foreach(var layer in ActionLayers(body.Montages,action,startMs,endMs,timeMs))layers.Add(new(layer.Clip,layer.Seconds,layer.Weight,layer.Target=="upper",false));
  return layers;
 }
 // The objects a body carries, in its own frame: what the hands hold, and the spike on the back while something else is out.
 internal static IReadOnlyList<RecordedPlayers.Part> BodyParts(RecordedPlayers.AbilityAttachmentContext context)
 {
  if(SpikeLibrary.Load() is not { } library)return [];
  try
  {
   var match=MatchData.LoadBundled();var spike=SpikeData.LoadBundled();var name=match.EquipmentAt(context.Player,context.TimeMs);
   if(name is not null&&library.Held.TryGetValue(name,out var held))return Mounted(library,held,context,Actions(spike,context.Player,match.EquipmentStartAt(context.Player,context.TimeMs),context.TimeMs));
   return library.Back is { } back&&name!=Carried&&spike.Carries(context.Player,context.TimeMs)?Mounted(library,back,context,[]):[];
  }
  catch(Exception error)when(SpikeLibrary.Recoverable(error)){return [];}
 }
 static IReadOnlyList<RecordedPlayers.Part> Mounted(SpikeLibrary library,SpikeLibrary.Mount mount,RecordedPlayers.AbilityAttachmentContext context,IEnumerable<(string Action,long StartMs,long? EndMs)> actions)
 {
  if(context.BodyBone(mount.Bone) is not { } bone||library.Rig(mount.Object) is not { } rig)return [];var local=rig.Bind.ToArray();
  void Lay(string clip,double seconds,double weight){if(library.Clips.TryGetValue(clip,out var c))ThirdPersonAbilityAttachments.ApplyClip(rig,local,c,seconds,weight);}
  if(mount.Clip is { } idle)Lay(idle,0,1);
  if(mount.Montages is { } montages)foreach(var (action,startMs,endMs) in actions)foreach(var layer in ActionLayers(montages,action,startMs,endMs,context.TimeMs))Lay(layer.Clip,layer.Seconds,layer.Weight);
  return ThirdPersonAbilityAttachments.Skin(rig,ThirdPersonAbilityAttachments.Globals(rig,local),mount.Relative*bone);
 }
 // ---- the spike in the world ----
 // Where the spike stands or lies: its place in native centimetres and its heading; null while a player or nobody has it.
 internal sealed record Standing(Point3D Root,double Yaw,string State,long SinceMs,double Light,double DefuseProgress);
 internal static Standing? StandingAt(SpikeData spike,long timeMs,Func<int,long,double?>? viewYaw=null)
 {
  Point3D Native(SpikeData.Place p)=>new(p.X,-p.Y,p.Z);
  if(spike.PlantedAt(timeMs) is { } planted)
  {
   var defuse=spike.DefusingAt(timeMs);var over=planted.DefusedMs is { } done&&timeMs>=done;var progress=over?1:defuse is null?0:Math.Clamp((timeMs-defuse.StartMs)/(double)SpikeData.DefuseMs,0,1);
   return new(Native(planted.At),viewYaw?.Invoke(planted.Plant.Player,planted.Plant.EndMs)??0,over?"defused":defuse is null?"planted":"defusing",planted.StartMs,over?0:SpikeLight.At((timeMs-planted.StartMs)/1000d),progress);
  }
  return spike.DroppedAt(timeMs) is { } drop?new(Native(drop.At),drop.Yaw,"dropped",drop.StartMs,0,0):null;
 }
 static readonly object gate=new();static (SpikeLibrary? Library,string Key,RecordedPlayers.Part[] Parts) worldPose;static readonly Dictionary<(Material,int),Material> glowing=[];
 // One more instance for the players' list, so the raster, its shadows and the path tracer draw the spike as they draw a held gun.
 internal static RecordedPlayers.Instance? World(ReplayFrame frame)
 {
  if(!SpikeData.Available||SpikeLibrary.Load() is not { } library)return null;
  try
  {
   var match=MatchData.LoadBundled();if(StandingAt(SpikeData.LoadBundled(),frame.TimeMs,(player,time)=>match.Sample(player,time)?.ViewYawDeg) is not { } standing)return null;
   var parts=WorldParts(library,standing);return parts.Length==0?null:new(WorldGuid,-1,standing.Root,standing.Yaw,parts,0,parts.Length,Carried,"spike "+standing.State+" / recorded place");
  }
  catch(Exception error)when(SpikeLibrary.Recoverable(error)){return null;}
 }
 internal static RecordedPlayers.Part[] WorldParts(SpikeLibrary library,Standing standing)
 {
  lock(gate)
  {
   if(library.Standing(standing.State,standing.DefuseProgress) is not { } pose||library.Rig(pose.Object) is not { } rig)return [];
   var key=pose.Object+"|"+pose.Clip+"|"+pose.AtEnd;
   if(!ReferenceEquals(worldPose.Library,library)||worldPose.Key!=key)
   {
    var local=rig.Bind.ToArray();if(pose.Clip is { } name&&library.Clips.TryGetValue(name,out var clip))ThirdPersonAbilityAttachments.ApplyClip(rig,local,clip,pose.AtEnd?clip.Length:0,1);
    worldPose=(library,key,ThirdPersonAbilityAttachments.Skin(rig,ThirdPersonAbilityAttachments.Globals(rig,local),pose.Relative));
   }
   var step=(int)Math.Round(Math.Clamp(standing.Light,0,1)*GlowSteps);
   return worldPose.Parts.Select(p=>library.Lamps.Contains(NativeCosmeticMaterials.TryGet(p.Material,out var binding)?binding!.Name:"")?p with{Material=Glow(library,p.Material,binding!,step)}:p).ToArray();
  }
 }
 // The lamp's own material with its glow scaled: the game's colour and mask, dark between two flashes.
 static Material Glow(SpikeLibrary library,Material source,NativeCosmeticMaterials.Binding binding,int step)
 {
  if(glowing.TryGetValue((source,step),out var found))return found;var scale=Math.Max(.02,step/(double)GlowSteps);var descriptor=JsonNode.Parse(binding.Descriptor.GetRawText())!.AsObject();
  var parameters=descriptor["native_parameters"]?.AsObject();var colours=parameters?["Colors"]?.AsObject();var changed=false;
  if(colours is not null)foreach(var name in new[]{"Emissive Color","Emissive_Color"})if(colours[name] is JsonObject colour)foreach(var channel in new[]{"R","G","B"})if(colour[channel] is JsonValue value&&value.TryGetValue<double>(out var level)){colour[channel]=level*scale;changed=true;}
  Material result=source;
  if(changed){using var json=JsonDocument.Parse(descriptor.ToJsonString());if(NativeCosmeticMaterials.Create(json.RootElement,library.Folder) is { } made){if(!made.IsFrozen)made.Freeze();NativeCosmeticMaterials.Observe(made,json.RootElement,library.Folder);result=made;}}
  glowing[(source,step)]=result;return result;
 }
 // ---- what is missing, in one line ----
 internal static string? Note()
 {
  if(SpikeLibrary.Off)return null;var recorded=SpikeData.LoadBundled();if(SpikeData.Problem is { } damaged)return damaged;
  if(SpikeLibrary.Available)return SpikeLibrary.Load() is null?SpikeLibrary.Problem:SpikeLibrary.Problem;
  return recorded.Any?"The spike is not shown: it is not prepared on this PC.":null;
 }
}
// The planted spike's light flashes with its beeps, faster as the fuse runs out. Best guess: the steps are the known beep rates of the game
// (one a second, then twice, four and eight times as fast with 20, 10 and 5 seconds left); no replay or game file names them.
static class SpikeLight
{
 internal static readonly (double FromSeconds,double PerSecond)[] Rates=[(0,1),(25,2),(35,4),(40,8)];
 internal static double FlashesUntil(double seconds)
 {var count=0d;for(var i=0;i<Rates.Length;i++){var end=i+1<Rates.Length?Rates[i+1].FromSeconds:double.MaxValue;count+=Math.Max(0,Math.Min(seconds,end)-Rates[i].FromSeconds)*Rates[i].PerSecond;}return count;}
 internal static double At(double secondsSincePlant)
 {
  if(secondsSincePlant<0)return 0;if(secondsSincePlant*1000>=SpikeData.FuseMs)return 1;var rate=Rates.Last(r=>secondsSincePlant>=r.FromSeconds).PerSecond;var flashes=FlashesUntil(secondsSincePlant);
  return Math.Max(0,1-(flashes-Math.Floor(flashes))/rate/Math.Min(.35,.75/rate));
 }
}
