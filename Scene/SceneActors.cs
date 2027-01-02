using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Actors (Scene objects > Actor): a scene object of kind "actor" stands one of the loaded agent bodies on the map with a held gun. Its
// place and facing are the object's own keyable position and yaw (or a compact captured ActorTrack); walking, running and the stride
// come from that path. Shots, reloads, equips, jumps and a death are times the user sets or captures.
// Clip is the death animation's clip name, or a played animation's key: a preset (SceneActors.Presets) or a library clip by its name; the
// other kinds carry none. EndMs is set where a played animation is held or repeated for another length than its own.
sealed record ActorAction(long TimeMs,string Kind,[property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? Clip=null,[property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] long? EndMs=null);
sealed record ActorEquipment(long TimeMs,string Weapon,string? Skin=null);
sealed record ActorAirborne(long StartMs,long ApexMs,long EndMs);
sealed record ActorPovEvent(long TimeMs,string Kind,[property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] long? EndMs=null);
sealed record ActorShotTracer(long TimeMs,double StartX,double StartY,double StartZ,double EndX,double EndY,double EndZ,bool Impact);
sealed record ActorMotionTrack(long StartMs,int Count,int Stride,string Data)
{
 public const int MaxSamples=48_000;
 internal sealed class Decoded
 {
  internal readonly long StartMs;internal readonly int Count,Stride;internal readonly float[] Values;internal readonly double[] Cycles;internal readonly long EndMs;
  internal readonly long[] TimesMs;internal readonly double[] CameraYaw;internal readonly double[] CameraPitch;
  internal Decoded(long startMs,int count,int stride,float[] values)
  {
   StartMs=startMs;Count=count;Stride=stride;Values=values;
   EndMs=startMs+(long)Math.Round(values[(count-1)*stride]);
   Cycles=new double[count];TimesMs=new long[count];CameraYaw=new double[count];CameraPitch=new double[count];
   var hasEye=stride==8;
   for(var i=0;i<count;i++)
   {
    var c=i*stride;
    TimesMs[i]=startMs+(long)Math.Round(values[c]);
    var camYaw=CameraMath.Wrap(90-values[c+4]);
    CameraYaw[i]=i==0?camYaw:CameraYaw[i-1]+CameraMath.Wrap(camYaw-CameraYaw[i-1]);
    CameraPitch[i]=Math.Clamp(values[c+5],-89,89);
    if(i==0)continue;
    var p=(i-1)*stride;
    var dtSec=Math.Max(1e-4,(values[c]-values[p])/1000d);
    var dx=values[c+1]-values[p+1];var dy=values[c+2]-values[p+2];
    var dist=Math.Sqrt(dx*dx+dy*dy);
    var crouch=hasEye?Math.Clamp(values[c+7],0,1):0;
    Cycles[i]=Cycles[i-1]+(dist>1e-5?dist/BodyMotion.Stride(dist/dtSec,crouch):0);
   }
  }
  internal readonly record struct SampleResult(double X,double Y,double Z,double Yaw,double Pitch,double EyeZ,double Crouch,bool HasEye,SceneActors.Motion Motion);
  internal SampleResult Sample(double timeMs)
  {
   var dt=timeMs-StartMs;var hasEye=Stride==8;
   int i0,i1;double alpha;
   var lastDt=Values[(Count-1)*Stride];
   if(dt<=0){i0=i1=0;alpha=0;}
   else if(dt>=lastDt){i0=i1=Count-1;alpha=0;}
   else
   {
    int lo=0,hi=Count-1;
    while(hi-lo>1){var mid=lo+(hi-lo)/2;if(Values[mid*Stride]<=dt)lo=mid;else hi=mid;}
    i0=lo;i1=hi;
    var span=Values[i1*Stride]-Values[i0*Stride];
    alpha=span>1e-6?Math.Clamp((dt-Values[i0*Stride])/span,0,1):0;
   }
   var b0=i0*Stride;var b1=i1*Stride;
   var x=Values[b0+1]+(Values[b1+1]-Values[b0+1])*alpha;
   var y=Values[b0+2]+(Values[b1+2]-Values[b0+2])*alpha;
   var z=Values[b0+3]+(Values[b1+3]-Values[b0+3])*alpha;
   var yaw0=Values[b0+4];var yaw=CameraMath.Wrap(yaw0+CameraMath.Wrap(Values[b1+4]-yaw0)*alpha);
   var pitch=Math.Clamp(Values[b0+5]+(Values[b1+5]-Values[b0+5])*alpha,-89,89);
   var eyeZ=hasEye?Values[b0+6]+(Values[b1+6]-Values[b0+6])*alpha:z+162;
   var crouch=hasEye?Math.Clamp(Values[b0+7]+(Values[b1+7]-Values[b0+7])*alpha,0,1):0;
   var cycles=Cycles[i0]+(Cycles[i1]-Cycles[i0])*alpha;
   double speed=0,dir=0;
   if(dt>0&&dt<lastDt)
   {
    // Sample a smooth +/-50 ms velocity window directly from the packed track in O(log N).
    var (fx,fy)=PositionAt(dt-50);var (tx,ty)=PositionAt(dt+50);
    var t0=Math.Max(0,dt-50);var t1=Math.Min(lastDt,dt+50);var spanSec=(t1-t0)/1000d;
    if(spanSec>1e-4){var vx=tx-fx;var vy=ty-fy;speed=Math.Sqrt(vx*vx+vy*vy)/spanSec;if(speed>=1)dir=BodyMotion.Direction(vx,vy,-yaw);}
   }
   return new(x,y,z,yaw,pitch,eyeZ,crouch,hasEye,new(speed,dir,cycles));
  }
  (double X,double Y) PositionAt(double dt)
  {
   var lastDt=Values[(Count-1)*Stride];
   if(dt<=0)return(Values[1],Values[2]);
   if(dt>=lastDt){var b=(Count-1)*Stride;return(Values[b+1],Values[b+2]);}
   int lo=0,hi=Count-1;
   while(hi-lo>1){var mid=lo+(hi-lo)/2;if(Values[mid*Stride]<=dt)lo=mid;else hi=mid;}
   var b0=lo*Stride;var b1=hi*Stride;var span=Values[b1]-Values[b0];
   var a=span>1e-6?Math.Clamp((dt-Values[b0])/span,0,1):0;
   return(Values[b0+1]+(Values[b1+1]-Values[b0+1])*a,Values[b0+2]+(Values[b1+2]-Values[b0+2])*a);
  }
 }
 static readonly ConditionalWeakTable<ActorMotionTrack,Decoded> decodedCache=new();
 internal Decoded Decode()=>decodedCache.GetValue(this,static t=>t.DecodeCore());
 Decoded DecodeCore()
 {
  if(StartMs<0||StartMs>CineProjectStore.MaxTimeMs)throw new InvalidDataException("Captured actor track start time is out of range.");
  if(Count is <2 or >MaxSamples||Stride is not (6 or 8)||string.IsNullOrWhiteSpace(Data))throw new InvalidDataException("Captured actor track header is invalid.");
  byte[] raw;try{raw=Convert.FromBase64String(Data);}catch(FormatException error){throw new InvalidDataException("Captured actor track encoding is invalid.",error);}
  if(raw.Length!=Count*Stride*4)throw new InvalidDataException("Captured actor track size does not match its sample count.");
  var values=new float[Count*Stride];
  MemoryMarshal.Cast<byte,float>(raw).CopyTo(values);
  var prevDt=-1f;
  for(var i=0;i<Count;i++)
  {
   var b=i*Stride;
   for(var k=0;k<Stride;k++)if(!float.IsFinite(values[b+k]))throw new InvalidDataException("Captured actor track contains non-finite numbers.");
   var dt=values[b];
   if(i==0?Math.Abs(dt)>0.5f:dt<=prevDt)throw new InvalidDataException("Captured actor track sample times must start at 0 and increase.");
   if(StartMs+dt>CineProjectStore.MaxTimeMs+1)throw new InvalidDataException("Captured actor track extends past the timeline limit.");
   if(Math.Abs(values[b+1])>1_000_000||Math.Abs(values[b+2])>1_000_000||Math.Abs(values[b+3])>1_000_000)throw new InvalidDataException("Captured actor track position exceeds scene bounds.");
   if(values[b+5] is < -89.5f or >89.5f)throw new InvalidDataException("Captured actor track pitch is out of range.");
   if(Stride==8&&(Math.Abs(values[b+6])>1_000_000||values[b+7] is < -0.01f or >1.01f))throw new InvalidDataException("Captured actor track eye height or crouch is out of range.");
   prevDt=dt;
  }
  return new(StartMs,Count,Stride,values);
 }
 internal void Validate()=>_=Decode();
}
sealed record ActorView(string Id,string Agent,string Weapon,double Speed,double Cycle,double Crouch,double Ads,long EquipMs,long ReloadStartMs,long ReloadEndMs,long InspectMs,long[] RecentShots,long MeleeAttackMs,string? MeleeAction,ActorShotTracer[]? RecentTracers=null,ActorMotionTrack.Decoded? Track=null)
{
 internal double GroundContact {get;init;}=1;
 internal double MoveWeight=>GroundContact*Math.Clamp((Speed-8)/72,0,1);
}
sealed record ActorSettings
{
 public const int MaxShots=4000,MaxActions=400,MaxPovEvents=8000;
 public const string Reload="reload",Equip="equip",Jump="jump",Death="death",Respawn="respawn",Play="play",Inspect="inspect",Attack="attack",AttackAlt="attack_alt";
 public string Agent {get;init;}="";public string Weapon {get;init;}="AK";
 // The weapon's look: a cosmetic key from the skin catalog, or null for the default gun.
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public string? Skin {get;init;}
 // Keyable: the view pitch the upper body aims along (up is positive), the crouch weight (0 standing, 1 crouched) and how far the gun
 // is raised to the eye (0 hip, 1 aiming down sights; only weapons with that pose respond).
 public double AimPitch {get;init;}public double Crouch {get;init;}public double Ads {get;init;}
 // Marks exported sandbox bots so they appear in the world and Scene Objects without cluttering the Player POV strip.
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public bool? IsBot {get;init;}
 // A muzzle flash and a tracer for each shot.
 public bool ShotEffects {get;init;}=true;
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<long>? Shots {get;init;}
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<ActorShotTracer>? ShotTracers {get;init;}
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<ActorAction>? Actions {get;init;}
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<ActorAirborne>? Airborne {get;init;}
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<ActorPovEvent>? PovEvents {get;init;}
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public ActorMotionTrack? Track {get;init;}
 static bool Code(string? s,int max=64)=>s is {Length:>0}&&s.Length<=max&&s.All(c=>char.IsAsciiLetterOrDigit(c)||c=='_');
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<ActorEquipment>? EquipmentChanges {get;init;}
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public List<CineSkinOverride>? SkinOverrides {get;init;}
 internal ActorSettings EquippedAt(long time)
 {
  var equipped=EquipmentChanges?.LastOrDefault(e=>e.TimeMs<=time) is { } e?this with{Weapon=e.Weapon,Skin=e.Skin}:this;
  var key=CinematicSkins.Resolve(SkinOverrides,0,equipped.Weapon);
  return key is null?equipped:equipped with{Skin=key};
 }
 static bool OneDeathPerLife(IReadOnlyList<ActorAction> actions){var dead=false;foreach(var a in actions){if(a.Kind==Death){if(dead)return false;dead=true;}else if(a.Kind==Respawn)dead=false;}return true;}
 public void Validate()
 {
  CinematicSkins.Validate(SkinOverrides);
  if(EquipmentChanges is { } gear&&(gear.Count>48000||gear.Any(e=>e is null||e.TimeMs<0||e.TimeMs>CineProjectStore.MaxTimeMs||!Code(e.Weapon)||e.Skin is { } k&&(k.Length is 0 or >300||k.Any(char.IsControl)))||gear.Zip(gear.Skip(1)).Any(p=>p.Second.TimeMs<=p.First.TimeMs)))
   throw new InvalidDataException("Captured equipment changes must have valid weapons and increasing times.");
  if(!Code(Agent))throw new InvalidDataException("Choose an agent for the actor.");
  if(Airborne is { } spans&&(spans.Count>24000||spans.Any(s=>s is null||s.StartMs<0||s.StartMs>s.ApexMs||s.ApexMs>=s.EndMs||s.EndMs>CineProjectStore.MaxTimeMs+1)||spans.Zip(spans.Skip(1)).Any(p=>p.Second.StartMs<p.First.EndMs)))
   throw new InvalidDataException("Captured airborne intervals must be ordered and disjoint.");
  if(PovEvents is { } events&&(events.Count>MaxPovEvents||events.Any(e=>e is null||e.TimeMs<0||e.TimeMs>CineProjectStore.MaxTimeMs||e.Kind is not (Equip or Reload or Inspect or Attack or AttackAlt)||e.EndMs is { } end&&(end<e.TimeMs||end>CineProjectStore.MaxTimeMs))||events.Zip(events.Skip(1)).Any(p=>p.Second.TimeMs<p.First.TimeMs)))
   throw new InvalidDataException("Captured POV weapon events must have valid kinds and non-decreasing times.");
  Track?.Validate();
  if(!Code(Weapon))throw new InvalidDataException("Choose a weapon for the actor.");
  if(Skin is not null&&(Skin.Length is 0 or >300||Skin.Any(char.IsControl)))throw new InvalidDataException("The actor's weapon skin is not a catalog key.");
  if(!double.IsFinite(AimPitch)||AimPitch is < -89 or >89)throw new InvalidDataException("Actor aim pitch must be within ±89°.");
  if(!double.IsFinite(Crouch)||Crouch is <0 or >1||!double.IsFinite(Ads)||Ads is <0 or >1)throw new InvalidDataException("Actor crouch and aim down sights must be 0–1.");
  if(Shots is { } s&&(s.Count>MaxShots||s.Any(t=>t<0||t>CineProjectStore.MaxTimeMs)||s.Zip(s.Skip(1)).Any(p=>p.Second<=p.First)))throw new InvalidDataException($"An actor holds up to {MaxShots} shots at increasing times.");
  static bool PointOk(double v)=>double.IsFinite(v)&&Math.Abs(v)<=1_000_000;
  if(ShotTracers is { } tr&&(tr.Count>MaxShots||tr.Any(x=>x is null||x.TimeMs<0||x.TimeMs>CineProjectStore.MaxTimeMs||!PointOk(x.StartX)||!PointOk(x.StartY)||!PointOk(x.StartZ)||!PointOk(x.EndX)||!PointOk(x.EndY)||!PointOk(x.EndZ))||tr.Zip(tr.Skip(1)).Any(p=>p.Second.TimeMs<p.First.TimeMs)))
   throw new InvalidDataException("Captured shot tracers must have finite coordinates and non-decreasing times.");
  if(Actions is { } a&&(a.Count>MaxActions||a.Any(x=>x is null||x.TimeMs<0||x.TimeMs>CineProjectStore.MaxTimeMs||x.Kind is not (Reload or Equip or Jump or Death or Respawn or Play)||(x.Kind is Death or Play?!Code(x.Clip?.Replace('-','_'),96):x.Clip is not null)||x.EndMs is { } end&&(x.Kind!=Play||end<=x.TimeMs||end>CineProjectStore.MaxTimeMs))||a.Zip(a.Skip(1)).Any(p=>p.Second.TimeMs<=p.First.TimeMs)||!OneDeathPerLife(a)))
   throw new InvalidDataException($"An actor holds up to {MaxActions} reloads, equips, jumps and animations and one death per life, at increasing times.");
 }
}
static class SceneActors
{
 internal static bool Off=>Environment.GetEnvironmentVariable("MVM_ACTORS_OFF")=="1";
 // Display names for the weapon classes; a class without one shows its own name.
 static readonly Dictionary<string,string> weaponNames=new(StringComparer.Ordinal)
 {
  ["AK"]="Vandal",["Carbine"]="Phantom",["Burst"]="Bulldog",["DMR"]="Guardian",["LMG"]="Ares",["HMG"]="Odin",["MP5"]="Spectre",["Vector"]="Stinger",
  ["BasePistol"]="Classic",["Luger"]="Ghost",["Revolver"]="Sheriff",["Slim"]="Shorty",["AutoPistol"]="Frenzy",["Compact"]="Bandit",["BattleRifle"]="Warden",
  ["Boltsniper"]="Operator",["Leversniper"]="Marshal",["DoubleSniper"]="Outlaw",["PumpShotgun"]="Bucky",["AutoShotgun"]="Judge",["Melee"]="Knife"
 };
 internal static string WeaponName(string code)=>weaponNames.GetValueOrDefault(code,code);
 // A preset animation (the Animation row): the game's own third-person clips played in order on the upper body, with their leg
 // clips while the actor stands still, over the weapon's hold. {0} in a clip name is the held weapon's clip family. Additive
 // presets are laid over the hold instead of replacing it; Full ones take the whole body; HideWeapon puts the gun away for their
 // length; Weapon limits one to that weapon; HoldSeconds keeps a single-frame pose that long. How the game blends them in and
 // out is not known here: each eases in over 0.12 s and out over 0.18 s.
 internal sealed record Preset(string Key,string Label,string[] Clips,bool Additive=false,bool Full=false,bool HideWeapon=false,string? Weapon=null,double HoldSeconds=0,bool Loop=false);
 internal static readonly Preset[] Presets=
 [
  ..new[]{"Body","Head"}.SelectMany(part=>new[]{"Front","Back","Left","Right"}.Select(from=>new Preset($"flinch-{part.ToLowerInvariant()}-{from.ToLowerInvariant()}",$"Flinch · {part.ToLowerInvariant()}, from {(from=="Back"?"behind":from.ToLowerInvariant())}",[$"TP_Core_HitReact_{part}_{from}_UB"],Additive:true))),
  ..new[]{"Front","Back","Left","Right"}.Select(from=>new Preset($"flinch-leg-{from.ToLowerInvariant()}",$"Flinch · leg, from {(from=="Back"?"behind":from.ToLowerInvariant())}",[$"TP_Core_HitReact_Leg_{from}"],Additive:true)),
  new("equip-fast","Fast equip",["TP_Core_{0}_S0_EquipFast_UB"]),
  ..Enumerable.Range(1,4).Select(n=>new Preset($"knife-{n}",$"Knife attack {n}",[$"TP_Core_Melee_S0_Attack0{n}_UB"],Weapon:"Melee")),
  new("orb","Collect orb",["TP_Core_OrbCollect_Intro_UB","TP_Core_OrbCollect_Loop_UB","TP_Core_OrbCollect_Outro_UB"]),
  new("dart","Pull out dart",["TP_Core_DartRemoval_intro_UB","TP_Core_DartRemoval_Loop_UB","TP_Core_DartRemoval_Outro_UB"]),
  new("throw-1","Throw 1",["TP_Core_Grenade_ThrowPrimary_UB"],HideWeapon:true),
  new("throw-2","Throw 2",["TP_Core_Grenade_ThrowSecondary_UB"],HideWeapon:true),
  new("defuse","Defuse spike",["Core_Bomb_Spike_Defuse"],Full:true,HideWeapon:true)
 ];
 internal static Preset? FindPreset(string? key)=>key is null?null:Presets.FirstOrDefault(p=>p.Key==key)??(AnimationCatalog.IsClip(key)?AnimationCatalog.Preset(key):null);
 internal static string PresetName(string key)=>FindPreset(key)?.Label??key;
 // Which clip of a played animation shows `at` seconds into it, and where in that clip, when the whole lasts `total` seconds: a set of
 // three repeats its middle and always ends with its last clip, a loop starts over, and anything else holds its last frame.
 internal static (int Index,double Seconds) ClipAt(IReadOnlyList<double> lengths,double at,double total,bool loop)
 {
  at=Math.Clamp(at,0,Math.Max(0,total));if(lengths.Count==3&&total>=lengths[0]+lengths[2]&&lengths[1]>0){var outro=total-lengths[2];return at<lengths[0]?(0,at):at>=outro?(2,Math.Min(at-outro,lengths[2])):(1,(at-lengths[0])%lengths[1]);}
  var whole=lengths.Sum();if(loop&&whole>0&&at>=whole)at%=whole;for(var i=0;i<lengths.Count;i++){if(at<lengths[i]||i==lengths.Count-1)return(i,Math.Min(at,lengths[i]));at-=lengths[i];}return(0,0);
 }
 // The animation library's preview (or a paused death preview): this actor shows the animation `Seconds` into it, whatever it does at the playhead.
 // When PausedAtMs is set, the preview only applies while the timeline stays at that exact millisecond so scrubbing, playback and exports never see it.
 internal sealed record Previewed(string Id,string Action,string? Clip,double Seconds,double Length,long? PausedAtMs=null);
 internal static Previewed? Preview {get;set;}
 internal static ActorAction[] WithPreview(ActorAction[] actions,string id,long time)
 {if(Preview is not { } p||p.Id!=id||p.PausedAtMs is { } at&&at!=time)return actions;var start=time-(long)Math.Round(p.Seconds*1000);return[new(start,p.Action,p.Clip,p.Action==ActorSettings.Play?start+Math.Max(1,(long)Math.Round(p.Length*1000)):null)];}
 // "TP_Core_Death_Head_Front_SM" reads "Head, from front, light": the hit place, where the shot came from and how hard it throws the body.
 internal static string DeathName(string clip)
 {
  var parts=(clip.StartsWith("TP_Core_Death_",StringComparison.Ordinal)?clip["TP_Core_Death_".Length..]:clip).Split('_',StringSplitOptions.RemoveEmptyEntries);
  return string.Join(", ",parts.Select(p=>p switch{"SM"=>"light","LG"=>"heavy","Front"=>"from front","Back"=>"from behind","Left"=>"from left","Right"=>"from right","BigN"=>"Thrown back","BodyN"=>"Body","Small"=>"small","Headshot01"=>"Headshot","Lumbar"=>"Lower back","Leg"=>"Leg",_=>p}));
 }
 // Time between the shots of a burst, from each weapon's published fire rate. Used only to space authored shots.
 internal static long ShotIntervalMs(string weapon)=>weapon switch
 {
  "AK"=>103,"Carbine"=>91,"Burst"=>100,"DMR"=>190,"LMG"=>77,"HMG"=>83,"MP5"=>75,"Vector"=>63,"BasePistol" or "Luger"=>148,"Revolver"=>250,"Slim"=>300,"AutoPistol"=>100,
  "Boltsniper"=>1667,"Leversniper"=>667,"DoubleSniper"=>364,"PumpShotgun"=>909,"AutoShotgun"=>286,"Melee"=>600,_=>150
 };
 // The actor's travel at one moment: horizontal speed (cm/s), the travel direction against its facing (BodyMotion.Direction) and the
 // strides taken so far along the path.
 internal readonly record struct Motion(double Speed,double Direction,double Cycles);
 sealed record Gait(SceneKeyAnimation Keys,double Crouch,long Start,double StepMs,double[] Cycles);
 static readonly Dictionary<string,Gait> gaits=new(StringComparer.Ordinal);
 const double WindowMs=60;
 static double Value(SceneKeyAnimation keys,SceneObject o,string field,double fallback,double t)=>keys.SampleProperty(ObjectKeyCatalog.Id(o.Id,field),t) is { } v?v[0]:fallback;
 // The keyed position at any time; `o` supplies the values of fields that are not animated.
 internal static (double X,double Y,double Z) Place(SceneKeyAnimation keys,SceneObject o,double t)=>(Value(keys,o,"x",o.X,t),Value(keys,o,"y",o.Y,t),Value(keys,o,"z",o.Z,t));
 static (long Start,long End)? Span(SceneKeyAnimation keys,SceneObject o)
 {
  var x=keys.Span(ObjectKeyCatalog.Id(o.Id,"x"));var y=keys.Span(ObjectKeyCatalog.Id(o.Id,"y"));if(x is null&&y is null)return null;
  var start=Math.Min(x?.First??long.MaxValue,y?.First??long.MaxValue);var end=Math.Max(x?.Last??long.MinValue,y?.Last??long.MinValue);return end>start?(start,end):null;
 }
 // `o` is the actor as evaluated at `time`. A still actor (no position keys or track, or outside them) has no motion.
 internal static Motion MotionAt(SceneKeyAnimation keys,SceneObject o,double time)
 {
  if(o.Actor is not { } a)return default;
  if(a.Track is { } track&&Span(keys,o) is null)return track.Decode().Sample(time).Motion;
  if(Span(keys,o) is not { } span)return default;
  var from=Place(keys,o,time-WindowMs);var to=Place(keys,o,time+WindowMs);var dx=to.X-from.X;var dy=to.Y-from.Y;var speed=Math.Sqrt(dx*dx+dy*dy)/(2*WindowMs/1000);
  var crouchId=ObjectKeyCatalog.Id(o.Id,"actor-crouch");var crouch=keys.Has(crouchId)?-1:a.Crouch;Gait? gait;
  lock(gaits)
  {
   if(!gaits.TryGetValue(o.Id,out gait)||!ReferenceEquals(gait.Keys,keys)||gait.Crouch!=crouch)
   {
    var length=span.End-span.Start;var steps=(int)Math.Clamp(Math.Ceiling(length/20d),1,30000);var step=(double)length/steps;var cycles=new double[steps+1];var last=Place(keys,o,span.Start);
    for(var i=1;i<=steps;i++)
    {
     var t=span.Start+i*step;var p=Place(keys,o,t);var d=Math.Sqrt((p.X-last.X)*(p.X-last.X)+(p.Y-last.Y)*(p.Y-last.Y));
     cycles[i]=cycles[i-1]+d/BodyMotion.Stride(d/(step/1000),Value(keys,o,"actor-crouch",a.Crouch,t));last=p;
    }
    if(gaits.Count>128)gaits.Clear();gaits[o.Id]=gait=new(keys,crouch,span.Start,step,cycles);
   }
  }
  var u=(time-gait.Start)/gait.StepMs;var at=u<=0?0:u>=gait.Cycles.Length-1?gait.Cycles[^1]:gait.Cycles[(int)u]+(gait.Cycles[(int)u+1]-gait.Cycles[(int)u])*(u-(int)u);
  return new(speed,speed<1?0:BodyMotion.Direction(dx,dy,-o.Yaw),at);
 }
 // The death the actor is lying in at `time`, if any. Everything after it is ignored until a captured respawn puts the actor back up.
 internal static ActorAction? DeathAt(IReadOnlyList<ActorAction>? actions,long time)
 {
  if(actions is null)return null;ActorAction? down=null;
  foreach(var a in actions){if(a.TimeMs>time)break;if(a.Kind==ActorSettings.Death)down??=a;else if(a.Kind==ActorSettings.Respawn)down=null;}
  return down;
 }
 // The actor as it is posed at `time`: `o` evaluated at `time` (sampling any compact ActorTrack first, with SceneKeys overriding if present),
 // or, after its death, as it stood at the moment it died so a path past the death does not drag the body along.
 internal static (SceneObject Shown,Motion Motion,long At) Evaluate(SceneKeyAnimation keys,SceneObject o,long time)=>Evaluate(keys,o,(double)time);
 internal static (SceneObject Shown,Motion Motion,long At) Evaluate(SceneKeyAnimation keys,SceneObject o,double time)
 {
  var timeMs=(long)Math.Floor(time);
  if(o.Actor is not { } a)return(o,default,(long)Math.Round(time));
  var death=DeathAt(a.Actions,timeMs);var at=death is not null?(double)death.TimeMs:time;var atLong=death?.TimeMs??(long)Math.Round(time);
  if(a.Track is { } track)
  {
   var s=track.Decode().Sample(at);
   double K(string field,double tracked)=>keys.IsEmpty?tracked:Value(keys,o,field,tracked,at);
   var shown=o with
   {
    X=K("x",s.X),Y=K("y",s.Y),Z=K("z",s.Z),Yaw=K("yaw",s.Yaw),
    Actor=a with{AimPitch=K("actor-pitch",s.Pitch),Crouch=K("actor-crouch",s.HasEye?s.Crouch:a.Crouch),Ads=K("actor-ads",a.Ads)}
   };
   return(shown,Span(keys,o) is null?s.Motion:MotionAt(keys,shown,at),atLong);
  }
  if(death is null)return(o,MotionAt(keys,o,time),atLong);
  double V(string field,double fallback)=>Value(keys,o,field,fallback,at);
  var frozen=o with{X=V("x",o.X),Y=V("y",o.Y),Z=V("z",o.Z),Yaw=V("yaw",o.Yaw),Actor=a with{AimPitch=V("actor-pitch",a.AimPitch),Crouch=V("actor-crouch",a.Crouch),Ads=V("actor-ads",a.Ads)}};
  return(frozen,MotionAt(keys,frozen,at),atLong);
 }
 // A jump: 0.72 s in the air to a 64 cm apex, then the landing settles for 0.67 s (the landing clip's length). Presentation values.
 internal const double JumpMs=720,JumpApexCm=64,LandMs=667;internal const double JumpSeconds=(JumpMs+LandMs)/1000;
 // Fade the first-person gait across the time spent on the ground. A brief bunnyhop contact
 // never reaches a full running pose. This is sampled from replay time for scrubs and render subframes.
 internal static double PovGroundContact(ActorSettings actor,double time)
 {
  const double settleMs=150,liftMs=80;
  double since=settleMs,until=liftMs;
  if(actor.Airborne is {Count:>0} spans)
  {
   int lo=0,hi=spans.Count;
   while(lo<hi){var mid=lo+(hi-lo)/2;if(spans[mid].EndMs<=time)lo=mid+1;else hi=mid;}
   if(lo<spans.Count)
   {
    if(spans[lo].StartMs<=time)return 0;
    until=spans[lo].StartMs-time;
   }
   if(lo>0)since=time-spans[lo-1].EndMs;
  }
  if(actor.Actions is {Count:>0} actions)
  {
   int lo=0,hi=actions.Count;
   while(lo<hi){var mid=lo+(hi-lo)/2;if(actions[mid].TimeMs<time-JumpMs-settleMs)lo=mid+1;else hi=mid;}
   for(int i=lo;i<actions.Count&&actions[i].TimeMs<time+liftMs;i++)
   {
    var action=actions[i];
    if(action.Kind!=ActorSettings.Jump)continue;
    var age=time-action.TimeMs;
    if(age<0)until=Math.Min(until,-age);
    else if(age<JumpMs)return 0;
    else since=Math.Min(since,age-JumpMs);
   }
  }
  static double Ease(double x){x=Math.Clamp(x,0,1);return x*x*(3-2*x);}
  return Ease(since/settleMs)*Ease(until/liftMs);
 }
 internal readonly record struct Air(string Kind,long StartMs,long LandStartMs,double HeightCm,double VerticalCmPerSecond);
 internal static Air? AirAt(ActorSettings actor,long time)
 {
  if(actor.Airborne is {Count:>0} spans)
  {
   var lo=0;var hi=spans.Count;
   while(lo<hi){var mid=lo+(hi-lo)/2;if(spans[mid].StartMs<=time)lo=mid+1;else hi=mid;}
   if(lo>0)
   {
    var s=spans[lo-1];
    // The recorded position already contains the jump height; supply signed vertical speed so Jump/Falling clips blend naturally.
    if(time<s.EndMs)
    {
     var rising=time<s.ApexMs;
     var vertical=rising
      ?320d*(1-(double)(time-s.StartMs)/Math.Max(1,s.ApexMs-s.StartMs))
      :-320d*((double)(time-s.ApexMs)/Math.Max(1,s.EndMs-s.ApexMs));
     return new(rising?"Jump":"Falling",s.StartMs,0,0,vertical);
    }
    if(time<s.EndMs+LandMs)return new("Landing",s.StartMs,s.EndMs,0,0);
   }
  }
  return AirAt(actor.Actions,time);
 }
 internal static (long StartMs,long EndMs)? TrackSpan(SceneObject actor)=>actor.Actor?.Track is { } t?(t.StartMs,t.Decode().EndMs):null;
 internal static CameraPose CameraFor(SceneObject actor,IEnumerable<CameraShot> shots,double time,double fov)
 {
  if(actor.Actor?.Track is { } track)
  {
   var s=track.Decode().Sample(time);
   var eyeZ=s.HasEye?s.EyeZ:s.Z+162-60*s.Crouch;
   return new(s.X,s.Y,eyeZ,CameraMath.Wrap(90-s.Yaw),s.Pitch,0,fov);
  }
  var shot=shots.FirstOrDefault(s=>s.PovActorId==actor.Id&&s.Keys.Count>=2&&s.Keys[0].TimeMs<=time&&s.Keys[^1].TimeMs>=time);
  if(shot is not null)return CameraMath.SampleUnattached(shot,time) with{Fov=fov};
  return new(actor.X,actor.Y,actor.Z+162-60*actor.Actor!.Crouch,CameraMath.Wrap(90-actor.Yaw),actor.Actor.AimPitch,0,fov);
 }
 static long[] RecentShotsAt(IReadOnlyList<long>? shots,long time,long minTime,long windowMs)
 {
  if(shots is not {Count:>0})return [];
  var lo=0;var hi=shots.Count;
  while(lo<hi){var mid=lo+(hi-lo)/2;if(shots[mid]<=time)lo=mid+1;else hi=mid;}
  if(lo==0)return [];
  var cutoff=Math.Max(minTime,time-windowMs);
  var first=lo;
  while(first>0&&shots[first-1]>=cutoff)first--;
  if(first==lo)return [];
  var result=new long[lo-first];
  for(var i=0;i<result.Length;i++)result[i]=shots[first+i];
  return result;
 }
 static ActorShotTracer[] RecentTracersAt(IReadOnlyList<ActorShotTracer>? tracers,long time,long windowMs)
 {
  if(tracers is not {Count:>0})return [];
  var lo=0;var hi=tracers.Count;
  while(lo<hi){var mid=lo+(hi-lo)/2;if(tracers[mid].TimeMs<=time)lo=mid+1;else hi=mid;}
  if(lo==0)return [];
  var cutoff=time-windowMs;
  var first=lo;
  while(first>0&&tracers[first-1].TimeMs>=cutoff)first--;
  if(first==lo)return [];
  var result=new ActorShotTracer[lo-first];
  for(var i=0;i<result.Length;i++)result[i]=tracers[first+i];
  return result;
 }
 internal static ReplayFrame View(ReplayFrame world,SceneObject o,SceneKeyAnimation keys,CameraPose camera)
 {
  var time=world.TimeMs;
  var (shown,motion,_)=Evaluate(keys,o,world.SampleTimeMs);
  var a=shown.Actor!.EquippedAt(time);
  var contact=PovGroundContact(a,world.SampleTimeMs);
  var speed=contact>0?motion.Speed:0;

  // Latest equip/weapon-switch start (an initial weapon at index 0 does not force a draw unless an explicit equip event occurred).
  long equipMs=-60000;
  if(a.EquipmentChanges is {Count:>1} gear)
  {
   for(var i=gear.Count-1;i>=1;i--)if(gear[i].TimeMs<=time){equipMs=gear[i].TimeMs;break;}
  }
  long reloadStart=-1,reloadEnd=-1,inspectMs=-1,meleeAttackMs=-1;string? meleeAction=null;
  if(a.PovEvents is {Count:>0} events)
  {
   // Binary search upper bound of events with TimeMs <= time.
   var lo=0;var hi=events.Count;
   while(lo<hi){var mid=lo+(hi-lo)/2;if(events[mid].TimeMs<=time)lo=mid+1;else hi=mid;}
   for(var i=lo-1;i>=0;i--)
   {
    var e=events[i];
    if(e.Kind==ActorSettings.Equip&&e.TimeMs>equipMs){equipMs=e.TimeMs;break;}
   }
   for(var i=lo-1;i>=0;i--)
   {
    var e=events[i];if(e.TimeMs<equipMs)break;
    if(reloadStart<0&&e.Kind==ActorSettings.Reload){reloadStart=e.TimeMs;reloadEnd=e.EndMs??e.TimeMs+3000;}
    if(a.Weapon=="Melee"&&meleeAttackMs<0&&e.Kind is ActorSettings.Attack or ActorSettings.AttackAlt&&time-e.TimeMs<2500)
    {
     meleeAttackMs=e.TimeMs;
     if(e.Kind==ActorSettings.AttackAlt)meleeAction="attack_alt";
     else
     {
      var combo=1;var anchor=e.TimeMs;
      for(var k=i-1;k>=0&&combo<3;k--)
      {
       var prev=events[k];if(prev.TimeMs<equipMs||anchor-prev.TimeMs>1400)break;
       if(prev.Kind==ActorSettings.Attack){combo++;anchor=prev.TimeMs;}
       else if(prev.Kind is ActorSettings.Equip or ActorSettings.AttackAlt)break;
      }
      meleeAction="attack"+combo;
     }
    }
    if(inspectMs<0&&e.Kind==ActorSettings.Inspect)inspectMs=e.TimeMs;
   }
  }
  var recentShots=a.Weapon=="Melee"?[]:RecentShotsAt(a.Shots,time,equipMs,2000);
  var recentTracers=RecentTracersAt(a.ShotTracers,time,260);
  var lastShot=recentShots.Length>0?recentShots[^1]:-1;
  if(reloadStart>=0&&(lastShot>reloadStart||meleeAttackMs>reloadStart)){reloadStart=-1;reloadEnd=-1;}
  if(inspectMs>=0&&(equipMs>inspectMs||reloadStart>inspectMs||lastShot>inspectMs||meleeAttackMs>inspectMs))inspectMs=-1;

  return world with{Camera=camera,RecordedPovCamera=camera,Pov=PovKind.CameraAndWeapon,FirstPersonWeapon=true,
   Equipment=a.Weapon,AnimationRule=GeneralPovWeapon.Rule,MotionEvidence="Captured actor POV",AuthoredCosmeticKey=a.Skin,
   ActorView=new(o.Id,a.Agent,a.Weapon,speed,motion.Cycles,a.Crouch,a.Ads,equipMs,reloadStart,reloadEnd,inspectMs,recentShots,meleeAttackMs,meleeAction,recentTracers,a.Track?.Decode()){GroundContact=contact}};
 }
 internal static Air? AirAt(IReadOnlyList<ActorAction>? actions,long time)
 {
  if(actions is null)return null;ActorAction? jump=null;foreach(var a in actions){if(a.TimeMs>time)break;if(a.Kind==ActorSettings.Jump)jump=a;}
  if(jump is null)return null;var t=(time-jump.TimeMs)/1000d;var whole=JumpMs/1000;var gravity=8*JumpApexCm/(whole*whole);var launch=gravity*whole/2;
  if(t<whole)return new(launch-gravity*t>0?"Jump":"Falling",jump.TimeMs,0,launch*t-gravity*t*t/2,launch-gravity*t);
  return time<jump.TimeMs+JumpMs+LandMs?new("Landing",jump.TimeMs,jump.TimeMs+(long)JumpMs,0,0):null;
 }
 // The shots of a burst starting at `start`, merged into the existing list in time order (an existing shot at the same time is kept once).
 internal static long[] WithShots(IReadOnlyList<long>? shots,long start,int count,long intervalMs)
 {var set=new SortedSet<long>(shots??[]);for(var i=0;i<count;i++)set.Add(start+i*intervalMs);return [..set.Take(ActorSettings.MaxShots)];}
 // Adds an action; one at the same moment is replaced, and a new death replaces the old one of the same life.
 internal static ActorAction[] WithAction(IReadOnlyList<ActorAction>? actions,long time,string kind,string? clip=null,long? end=null)
 {
  var from=actions?.LastOrDefault(a=>a.Kind==ActorSettings.Respawn&&a.TimeMs<=time)?.TimeMs??long.MinValue;var to=actions?.FirstOrDefault(a=>a.Kind==ActorSettings.Respawn&&a.TimeMs>time)?.TimeMs??long.MaxValue;
  return[..(actions??[]).Where(a=>a.TimeMs!=time&&!(kind==ActorSettings.Death&&a.Kind==ActorSettings.Death&&a.TimeMs>=from&&a.TimeMs<to)).Append(new(time,kind,clip,end)).OrderBy(a=>a.TimeMs).Take(ActorSettings.MaxActions)];
 }
 // The performance as a list: shots fired close together are one burst.
 internal sealed record Event(long TimeMs,string Label,IReadOnlyList<long> Shots,ActorAction? Action){public override string ToString()=>TimelineInk.Clock(TimeMs)+"   "+Label;}
 internal static List<Event> Events(ActorSettings a)
 {
  var list=new List<Event>();var gap=ShotIntervalMs(a.Weapon)*1.6;var run=new List<long>();
  void Flush(){if(run.Count>0){list.Add(new(run[0],run.Count==1?"Shot":$"Burst × {run.Count}",run.ToArray(),null));run.Clear();}}
  foreach(var s in a.Shots??[]){if(run.Count>0&&s-run[^1]>gap)Flush();run.Add(s);}Flush();
  foreach(var x in a.Actions??[])list.Add(new(x.TimeMs,x.Kind switch{ActorSettings.Reload=>"Reload",ActorSettings.Equip=>"Equip",ActorSettings.Jump=>"Jump",ActorSettings.Play=>PresetName(x.Clip??"")+(x.EndMs is { } end?$" · {(end-x.TimeMs)/1000d:0.0} s":""),ActorSettings.Respawn=>"Respawn",_=>"Death · "+DeathName(x.Clip??"")},[],x));
  list.Sort((p,q)=>p.TimeMs.CompareTo(q.TimeMs));return list;
 }
 internal static ActorSettings Without(ActorSettings a,Event e)
 {
  var shots=e.Shots.Count>0?a.Shots?.Where(s=>!e.Shots.Contains(s)).ToArray():a.Shots;var actions=e.Action is { } x?a.Actions?.Where(v=>v!=x).ToArray():a.Actions;
  return a with{Shots=shots is {Count:0}?null:shots,Actions=actions is {Count:0}?null:actions};
 }
}

// Actor pathing (modeled on GTA 6 Director's walk_plan / walk_tool): obstacle-aware 2.5D routing on WorldRays,
// floor-hugging stair/ramp sampling, quadratic Bezier corner rounding, chord-window yaw turn-in, and route inspection.
enum ActorGait{Crouch,Walk,Run}

static class ActorPathing
{
 internal const double CrouchSpeedCmS=140,WalkSpeedCmS=240,RunSpeedCmS=540;
 internal const double DefaultCurve=.35,ChordHalfCm=55;
 internal static double DefaultSpeed(ActorGait gait)=>gait switch{ActorGait.Crouch=>CrouchSpeedCmS,ActorGait.Run=>RunSpeedCmS,_=>WalkSpeedCmS};
 internal static string GaitLabel(ActorGait gait)=>gait switch{ActorGait.Crouch=>"Crouch",ActorGait.Run=>"Run",_=>"Walk"};

 internal sealed record PlannedPoint(Point3D Position,double DistanceCm,double Yaw);
 internal sealed record PlanResult(IReadOnlyList<PlannedPoint> Points,double DistanceCm,bool RoutedAroundObstacle,bool FallbackDirect);
 internal sealed record RouteSample(long TimeMs,Point3D Position,double SpeedCmS,double Crouch);
 internal sealed record Waypoint(long TimeMs,Point3D Position,bool IsStart,bool IsEnd,bool IsPause);
 internal sealed record RouteSnapshot(IReadOnlyList<RouteSample> Samples,IReadOnlyList<Waypoint> Waypoints,long StartMs,long EndMs,double DistanceCm);

 internal static double FlatDist(Point3D a,Point3D b)=>Math.Sqrt((b.X-a.X)*(b.X-a.X)+(b.Y-a.Y)*(b.Y-a.Y));
 internal static double YawDeg(double dx,double dy)=>CameraMath.Wrap(Math.Atan2(dy,dx)*180/Math.PI);

 // The floor under a point (render geometry), or the point itself where there is none within reach.
 internal static Point3D OnFloor(WorldRays? rays,Point3D p,double maxStepUp=60,double maxDrop=2000)
  =>rays?.Hit(p+new Vector3D(0,0,maxStepUp),new(0,0,-1),maxStepUp+maxDrop) is { } floor?new(p.X,p.Y,p.Z+maxStepUp-floor.Distance):p;

 // Floor point under a world ray: steps 42 cm off vertical walls before dropping to the floor.
 internal static Point3D? GroundPointFromRay(WorldRays? rays,Point3D eye,Vector3D ray)
 {
  if(rays is null||ray.LengthSquared<1e-12)return null;
  ray.Normalize();
  if(rays.Hit(eye,ray,20000) is not { } hit)return null;
  var p=eye+ray*hit.Distance;
  if(hit.Normal.Z<.55)
  {
   var push=new Vector3D(hit.Normal.X,hit.Normal.Y,0);
   if(push.LengthSquared>1e-6){push.Normalize();p+=push*42;}
  }
  return OnFloor(rays,p);
 }

 static double? WalkableFloorZ(WorldRays rays,double x,double y,double refZ,double maxStepUp=60,double maxDrop=260)
 {
  var hit=rays.Hit(new(x,y,refZ+maxStepUp),new(0,0,-1),maxStepUp+maxDrop);
  if(hit is not { } h)return null;
  var z=refZ+maxStepUp-h.Distance;
  if(h.Normal.Z<.45&&Math.Abs(z-refZ)>18)return null;
  return z;
 }

 static bool SegmentWalkable(WorldRays rays,Point3D a,Point3D b,double shoulderCm,out List<Point3D> floored)
 {
  floored=[a];
  var flat=FlatDist(a,b);
  if(flat<2){floored.Add(b);return Math.Abs(b.Z-a.Z)<=65;}
  var steps=Math.Clamp((int)Math.Ceiling(flat/42d),1,96);
  var prev=a;
  var side=new Vector3D(-(b.Y-a.Y)/flat,(b.X-a.X)/flat,0);
  for(var i=1;i<=steps;i++)
  {
   var u=(double)i/steps;
   var x=a.X+(b.X-a.X)*u;var y=a.Y+(b.Y-a.Y)*u;
   var fz=WalkableFloorZ(rays,x,y,prev.Z,60,260);
   if(fz is null)return false;
   var dz=fz.Value-prev.Z;
   if(dz>58||dz<-260)return false;
   var next=new Point3D(x,y,fz.Value);
   var seg=next-prev;var segLen=seg.Length;
   if(segLen>1)
   {
    var dir=seg/segLen;
    if(rays.First(prev+new Vector3D(0,0,72),dir,segLen) is not null)return false;
    if(rays.First(prev+new Vector3D(0,0,132),dir,segLen) is not null)return false;
    if(shoulderCm>0)
    {
     if(rays.First(prev+side*shoulderCm+new Vector3D(0,0,95),dir,segLen) is not null)return false;
     if(rays.First(prev-side*shoulderCm+new Vector3D(0,0,95),dir,segLen) is not null)return false;
    }
   }
   floored.Add(next);prev=next;
  }
  if(Math.Abs(prev.Z-b.Z)>65)return false;
  floored[^1]=b;
  return true;
 }

 // Ground a straight segment along stairs and ramps without rejecting walls (used for fallback & final grounding).
 internal static List<Point3D> GroundAlongDirect(WorldRays? rays,Point3D start,Point3D goal,double stepCm=45)
 {
  var flat=FlatDist(start,goal);
  if(rays is null||flat<stepCm)return [start,goal];
  var steps=Math.Clamp((int)Math.Ceiling(flat/stepCm),1,80);
  var list=new List<Point3D>(steps+1){start};
  var curZ=start.Z;
  for(var i=1;i<steps;i++)
  {
   var u=(double)i/steps;
   var x=start.X+(goal.X-start.X)*u;var y=start.Y+(goal.Y-start.Y)*u;
   var interpZ=start.Z+(goal.Z-start.Z)*u;
   var probeZ=Math.Abs(curZ-interpZ)>140?interpZ:curZ;
   var fz=WalkableFloorZ(rays,x,y,probeZ,75,300);
   curZ=fz??interpZ;
   list.Add(new(x,y,curZ));
  }
  list.Add(goal);
  return list;
 }

 // 3D Ramer-Douglas-Peucker simplification: keeps horizontal corners and stair/ramp elevation bends, drops collinear points.
 internal static List<Point3D> Thin3D(IReadOnlyList<Point3D> points,double xyTol=3,double zTol=3)
 {
  if(points.Count<=2)return [..points];
  var keep=new bool[points.Count];
  keep[0]=keep[^1]=true;
  var stack=new Stack<(int A,int B)>();
  stack.Push((0,points.Count-1));
  while(stack.Count>0)
  {
   var (a,b)=stack.Pop();
   if(b<=a+1)continue;
   var pa=points[a];var pb=points[b];
   var dx=pb.X-pa.X;var dy=pb.Y-pa.Y;var dz=pb.Z-pa.Z;
   var flatSq=dx*dx+dy*dy;
   var worst=0d;var at=-1;
   for(var i=a+1;i<b;i++)
   {
    var p=points[i];
    double t=flatSq>1e-6?Math.Clamp(((p.X-pa.X)*dx+(p.Y-pa.Y)*dy)/flatSq,0,1):0;
    var ex=p.X-(pa.X+dx*t);var ey=p.Y-(pa.Y+dy*t);var ez=Math.Abs(p.Z-(pa.Z+dz*t));
    var flatErr=Math.Sqrt(ex*ex+ey*ey);
    var score=Math.Max(flatErr/xyTol,ez/zTol);
    if(score>worst){worst=score;at=i;}
   }
   if(worst>1&&at>a&&at<b)
   {
    keep[at]=true;
    stack.Push((a,at));
    stack.Push((at,b));
   }
  }
  var result=new List<Point3D>();
  for(var i=0;i<points.Count;i++)if(keep[i])result.Add(points[i]);
  return result;
 }

 sealed class AStarNode(int gx,int gy,double z,double g,int parent)
 {
  public readonly int Gx=gx,Gy=gy;public readonly double Z=z;public double G=g;public int Parent=parent;public bool Closed;
 }

 static List<Point3D>? FindAStarPath(WorldRays region,Point3D start,Point3D goal)
 {
  var direct=FlatDist(start,goal);
  if(direct<10||direct>6500)return null;
  var cell=Math.Clamp(direct/28d,50,75);
  var pad=Math.Clamp(direct*.65,500,1350);
  double minX=Math.Min(start.X,goal.X)-pad,maxX=Math.Max(start.X,goal.X)+pad;
  double minY=Math.Min(start.Y,goal.Y)-pad,maxY=Math.Max(start.Y,goal.Y)+pad;
  Point3D World(int gx,int gy,double z)=>new(start.X+gx*cell,start.Y+gy*cell,z);
  var nodes=new List<AStarNode>(512){new(0,0,start.Z,0,-1)};
  var cellMap=new Dictionary<(int,int),List<int>>{[(0,0)]=[0]};
  var open=new PriorityQueue<int,double>();
  open.Enqueue(0,(goal-start).Length);
  (int Ox,int Oy)[] dirs=[(1,0),(-1,0),(0,1),(0,-1),(1,1),(1,-1),(-1,1),(-1,-1)];
  const int MaxExpansions=1600;
  var expanded=0;
  while(open.Count>0&&expanded<MaxExpansions)
  {
   var idx=open.Dequeue();
   var cur=nodes[idx];
   if(cur.Closed)continue;
   cur.Closed=true;expanded++;
   var curPos=World(cur.Gx,cur.Gy,cur.Z);
   if(FlatDist(curPos,goal)<=cell*1.45&&Math.Abs(curPos.Z-goal.Z)<=75&&SegmentWalkable(region,curPos,goal,0,out _))
   {
    var raw=new List<Point3D>{goal};
    for(var k=idx;k>=0;k=nodes[k].Parent)raw.Add(World(nodes[k].Gx,nodes[k].Gy,nodes[k].Z));
    raw.Reverse();raw[0]=start;
    return raw;
   }
   foreach(var (ox,oy) in dirs)
   {
    var ngx=cur.Gx+ox;var ngy=cur.Gy+oy;
    var nx=start.X+ngx*cell;var ny=start.Y+ngy*cell;
    if(nx<minX||nx>maxX||ny<minY||ny>maxY)continue;
    var fz=WalkableFloorZ(region,nx,ny,cur.Z,58,250);
    if(fz is not { } nz)continue;
    var dz=nz-cur.Z;
    if(dz>56||dz<-250)continue;
    var nextPos=new Point3D(nx,ny,nz);
    var seg=nextPos-curPos;var segLen=seg.Length;
    if(segLen<1)continue;
    var dir=seg/segLen;
    if(region.First(curPos+new Vector3D(0,0,72),dir,segLen) is not null)continue;
    if(region.First(curPos+new Vector3D(0,0,132),dir,segLen) is not null)continue;
    if(ox!=0&&oy!=0)
    {
     var flat=Math.Sqrt(seg.X*seg.X+seg.Y*seg.Y);
     var side=new Vector3D(-seg.Y/flat,seg.X/flat,0)*16;
     if(region.First(curPos+side+new Vector3D(0,0,95),dir,segLen) is not null)continue;
     if(region.First(curPos-side+new Vector3D(0,0,95),dir,segLen) is not null)continue;
    }
    if(region.First(new(nx,ny,nz+35),new(0,0,1),115) is not null)continue;
    var cost=cur.G+Math.Sqrt(seg.X*seg.X+seg.Y*seg.Y+dz*dz*1.5);
    var key=(ngx,ngy);
    if(!cellMap.TryGetValue(key,out var bucket))cellMap[key]=bucket=[];
    var existingIdx=-1;
    foreach(var bIdx in bucket)if(Math.Abs(nodes[bIdx].Z-nz)<110){existingIdx=bIdx;break;}
    if(existingIdx>=0)
    {
     var ex=nodes[existingIdx];
     if(ex.Closed||cost>=ex.G-1e-3)continue;
     ex.G=cost;ex.Parent=idx;
     open.Enqueue(existingIdx,cost+(goal-nextPos).Length);
    }
    else
    {
     var newIdx=nodes.Count;
     nodes.Add(new(ngx,ngy,nz,cost,idx));
     bucket.Add(newIdx);
     open.Enqueue(newIdx,cost+(goal-nextPos).Length);
    }
   }
  }
  return null;
 }

 // Greedy line-of-sight string-pulling with shoulder clearance so the path hugs corners cleanly without grid zigzags.
 static List<Point3D> StringPull(WorldRays region,IReadOnlyList<Point3D> raw)
 {
  if(raw.Count<=2)return [..raw];
  var pulled=new List<Point3D>{raw[0]};
  var anchor=0;
  while(anchor<raw.Count-1)
  {
   var next=anchor+1;
   for(var j=raw.Count-1;j>anchor+1;j--)
   {
    if(SegmentWalkable(region,raw[anchor],raw[j],22,out _)){next=j;break;}
   }
   pulled.Add(raw[next]);
   anchor=next;
  }
  return pulled;
 }

 static Point3D Lerp(Point3D a,Point3D b,double t)=>new(a.X+(b.X-a.X)*t,a.Y+(b.Y-a.Y)*t,a.Z+(b.Z-a.Z)*t);

 // GTA 6 Director RoundedPath: cuts each interior corner along its adjacent legs into a quadratic Bezier arc,
 // shrinking the cut automatically where a nearby wall or doorframe limits clearance.
 internal static List<Point3D> RoundCorners(WorldRays? region,IReadOnlyList<Point3D> corners,double curve)
 {
  var c=double.IsFinite(curve)?Math.Clamp(curve,0,1):0;
  if(c<=.01||corners.Count<3)return [..corners];
  var result=new List<Point3D>{corners[0]};
  void Push(Point3D p){if(FlatDist(result[^1],p)>2||Math.Abs(result[^1].Z-p.Z)>2)result.Add(p);}
  for(var i=1;i<corners.Count-1;i++)
  {
   var a=corners[i-1];var p=corners[i];var b=corners[i+1];
   var la=FlatDist(a,p);var lb=FlatDist(p,b);
   if(la<25||lb<25){Push(p);continue;}
   var hIn=Math.Atan2(p.Y-a.Y,p.X-a.X);var hOut=Math.Atan2(b.Y-p.Y,b.X-p.X);
   var turn=Math.Abs(CameraMath.Wrap((hOut-hIn)*180/Math.PI))*Math.PI/180;
   if(turn<6*Math.PI/180){Push(p);continue;}
   List<Point3D>? accepted=null;
   foreach(var tryCurve in new[]{c,c*.5})
   {
    var cutA=Math.Min(tryCurve*.5*la,140);var cutB=Math.Min(tryCurve*.5*lb,140);
    if(cutA<12||cutB<12)continue;
    var enter=Lerp(p,a,cutA/la);var leave=Lerp(p,b,cutB/lb);
    var pieces=Math.Clamp((int)Math.Ceiling(turn/(14*Math.PI/180)),2,10);
    var arc=new List<Point3D>(pieces+1);
    var ok=true;
    for(var s=0;s<=pieces;s++)
    {
     var t=(double)s/pieces;var u=1-t;
     var q=new Point3D(u*u*enter.X+2*u*t*p.X+t*t*leave.X,u*u*enter.Y+2*u*t*p.Y+t*t*leave.Y,u*u*enter.Z+2*u*t*p.Z+t*t*leave.Z);
     if(region is not null)
     {
      if(WalkableFloorZ(region,q.X,q.Y,q.Z,60,240) is { } fz)q=new(q.X,q.Y,fz);
      if(s>0&&!SegmentWalkable(region,arc[^1],q,0,out _)){ok=false;break;}
     }
     arc.Add(q);
    }
    if(ok){accepted=arc;break;}
   }
   if(accepted is not null)foreach(var q in accepted)Push(q);
   else Push(p);
  }
  Push(corners[^1]);
  if(result[^1]!=corners[^1])result[^1]=corners[^1];
  return result;
 }

 // Chord-window heading (GTA 6 Director AlongPath): looks +/-55 cm along the route so yaw turns smoothly into corners.
 internal static List<PlannedPoint> BuildGeometry(IReadOnlyList<Point3D> points,Vector3D? incomingDirection=null)
 {
  if(points.Count==0)return [];
  var dist=new double[points.Count];
  for(var i=1;i<points.Count;i++)dist[i]=dist[i-1]+FlatDist(points[i-1],points[i]);
  var total=dist[^1];
  if(points.Count==1||total<1e-3)
  {
   var y=incomingDirection is { } inc&&inc.X*inc.X+inc.Y*inc.Y>1e-6?YawDeg(inc.X,inc.Y):0;
   return [new(points[0],0,y)];
  }
  var firstFlat=new Vector3D(points[1].X-points[0].X,points[1].Y-points[0].Y,0);
  if(firstFlat.LengthSquared>1e-6)firstFlat.Normalize();
  var backDir=incomingDirection is { } prevDir&&prevDir.X*prevDir.X+prevDir.Y*prevDir.Y>1e-6?new Vector3D(prevDir.X,prevDir.Y,0):firstFlat;
  if(backDir.LengthSquared>1e-6)backDir.Normalize();
  var lastFlat=new Vector3D(points[^1].X-points[^2].X,points[^1].Y-points[^2].Y,0);
  if(lastFlat.LengthSquared>1e-6)lastFlat.Normalize();
  Point3D PosAt(double s)
  {
   if(s<=0)return points[0]+backDir*s;
   if(s>=total)return points[^1]+lastFlat*(s-total);
   var idx=0;while(idx+1<points.Count-1&&dist[idx+1]<=s)idx++;
   var span=dist[idx+1]-dist[idx];
   var u=span>1e-6?Math.Clamp((s-dist[idx])/span,0,1):0;
   return Lerp(points[idx],points[idx+1],u);
  }
  var half=Math.Min(ChordHalfCm,Math.Max(15d,total*.25));
  var result=new List<PlannedPoint>(points.Count);
  var fallbackYaw=YawDeg(firstFlat.X,firstFlat.Y);
  for(var i=0;i<points.Count;i++)
  {
   var b=PosAt(dist[i]-half);var f=PosAt(dist[i]+half);
   var dx=f.X-b.X;var dy=f.Y-b.Y;
   var yaw=dx*dx+dy*dy>1e-4?YawDeg(dx,dy):fallbackYaw;
   result.Add(new(points[i],dist[i],yaw));
   fallbackYaw=yaw;
  }
  return result;
 }

 internal static PlanResult Plan(WorldRays? rays,Point3D start,Point3D goal,double curve=DefaultCurve,Vector3D? incomingDirection=null)
 {
  var directDist=FlatDist(start,goal);
  if(directDist<5)return new([],0,false,false);
  if(rays is null)
  {
   var geom=BuildGeometry([start,goal],incomingDirection);
   return new(geom,geom[^1].DistanceCm,false,false);
  }
  var mid=Lerp(start,goal,.5);
  var regionRadius=Math.Clamp(directDist*.5+Math.Clamp(directDist*.65,500,1350),700,4800);
  var region=rays.Region(mid,regionRadius);
  if(SegmentWalkable(region,start,goal,14,out var directFloored))
  {
   var thinned=Thin3D(directFloored,3,3);
   var geom=BuildGeometry(thinned,incomingDirection);
   return new(geom,geom[^1].DistanceCm,false,false);
  }
  if(FindAStarPath(region,start,goal) is { } raw)
  {
   var pulled=StringPull(region,raw);
   var rounded=RoundCorners(region,pulled,curve);
   var grounded=new List<Point3D>{rounded[0]};
   for(var i=1;i<rounded.Count;i++)
   {
    var seg=GroundAlongDirect(region,rounded[i-1],rounded[i],45);
    for(var k=1;k<seg.Count;k++)grounded.Add(seg[k]);
   }
   var thinned=Thin3D(grounded,3,3);
   var geom=BuildGeometry(thinned,incomingDirection);
   return new(geom,geom[^1].DistanceCm,true,false);
  }
  var fallback=Thin3D(GroundAlongDirect(region,start,goal,45),3,3);
  var fbGeom=BuildGeometry(fallback,incomingDirection);
  return new(fbGeom,fbGeom[^1].DistanceCm,false,true);
 }

 // Extracts the selected actor's keyed movement path for the viewport overlay and path readout.
 internal static RouteSnapshot? InspectRoute(SceneKeyEditor editor,SceneKeyAnimation keys,SceneObject actor)
 {
  if(actor.Kind!="actor"||actor.Actor is not { } a)return null;
  var xId=ObjectKeyCatalog.Id(actor.Id,"x");var yId=ObjectKeyCatalog.Id(actor.Id,"y");var zId=ObjectKeyCatalog.Id(actor.Id,"z");
  var tx=editor.Track(xId);var ty=editor.Track(yId);var tz=editor.Track(zId);
  if(tx is null&&ty is null)return null;
  var keyTimes=new SortedSet<long>();
  if(tx is not null)foreach(var k in tx.Keys)keyTimes.Add(k.TimeMs);
  if(ty is not null)foreach(var k in ty.Keys)keyTimes.Add(k.TimeMs);
  if(tz is not null)foreach(var k in tz.Keys)keyTimes.Add(k.TimeMs);
  if(keyTimes.Count<2)return null;
  var startMs=keyTimes.Min;var endMs=keyTimes.Max;
  if(endMs<=startMs)return null;
  var crouchId=ObjectKeyCatalog.Id(actor.Id,"actor-crouch");
  Point3D At(double t){var p=SceneActors.Place(keys,actor,t);return new(p.X,p.Y,p.Z);}
  double CrouchAt(double t)=>keys.SampleProperty(crouchId,t) is { } v?v[0]:a.Crouch;
  double SpeedAt(double t){var p0=At(Math.Max(startMs,t-45));var p1=At(Math.Min(endMs,t+45));var dt=Math.Min(endMs,t+45)-Math.Max(startMs,t-45);return dt>1?FlatDist(p0,p1)/(dt/1000d):0;}

  // Dense visual samples along the span so Bezier curves and stairs draw accurately.
  var span=endMs-startMs;
  var stepMs=Math.Max(60d,span/200d);
  var sampleTimes=new SortedSet<long>(keyTimes);
  for(var t=(double)startMs+stepMs;t<endMs;t+=stepMs)sampleTimes.Add((long)Math.Round(t));
  var samples=new List<RouteSample>(sampleTimes.Count);
  var totalDist=0d;
  Point3D? prev=null;
  foreach(var t in sampleTimes)
  {
   var p=At(t);
   if(prev is { } last)totalDist+=FlatDist(last,p);
   samples.Add(new(t,p,SpeedAt(t),CrouchAt(t)));
   prev=p;
  }
  if(totalDist<2)return null;

  // Compact waypoint list for dots/labels: start, end, pause stops, and notable turns (not every stair micro-sample).
  var kList=keyTimes.ToArray();
  var kPos=kList.Select(t=>At(t)).ToArray();
  var waypoints=new List<Waypoint>();
  for(var i=0;i<kList.Length;i++)
  {
   var first=i==0;var last=i==kList.Length-1;
   var pause=!first&&!last&&(FlatDist(kPos[i-1],kPos[i])<2||FlatDist(kPos[i],kPos[i+1])<2);
   var corner=false;
   if(!first&&!last&&!pause)
   {
    var dIn=FlatDist(kPos[i-1],kPos[i]);var dOut=FlatDist(kPos[i],kPos[i+1]);
    if(dIn>10&&dOut>10)
    {
     var hIn=Math.Atan2(kPos[i].Y-kPos[i-1].Y,kPos[i].X-kPos[i-1].X);
     var hOut=Math.Atan2(kPos[i+1].Y-kPos[i].Y,kPos[i+1].X-kPos[i].X);
     var turnDeg=Math.Abs(CameraMath.Wrap((hOut-hIn)*180/Math.PI));
     corner=turnDeg>=22;
    }
   }
   if(first||last||pause||corner)
   {
    if(waypoints.Count>0&&!last&&FlatDist(waypoints[^1].Position,kPos[i])<35&&!pause&&!waypoints[^1].IsPause)continue;
    waypoints.Add(new(kList[i],kPos[i],first,last,pause));
   }
  }
  return new(samples,waypoints,startMs,endMs,totalDist);
 }
}
