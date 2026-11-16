using System.Text.Json.Serialization;
namespace ValorantMvm;

// Actors (Scene objects > Actor): a scene object of kind "actor" stands one of the loaded agent bodies on the map with a held gun. Its
// place and facing are the object's own keyable position and yaw; walking, running and the stride come from that keyed path. Shots,
// reloads, equips, jumps and a death are times the user sets. Nothing here is recorded: it is a staged performance built from the same
// native third-person clips the recorded players use, so the same limits apply (inferred graph, phase and blending).
// Clip is the death animation's clip name, or a preset animation's key (SceneActors.Presets); the other kinds carry none.
sealed record ActorAction(long TimeMs,string Kind,[property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? Clip=null);
sealed record ActorSettings
{
 public const int MaxShots=4000,MaxActions=400;public const string Reload="reload",Equip="equip",Jump="jump",Death="death",Play="play";
 public string Agent {get;init;}="";public string Weapon {get;init;}="AK";
 // The weapon's look: a cosmetic key from the skin catalog, or null for the default gun.
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public string? Skin {get;init;}
 // Keyable: the view pitch the upper body aims along (up is positive), the crouch weight (0 standing, 1 crouched) and how far the gun
 // is raised to the eye (0 hip, 1 aiming down sights; only weapons with that pose respond).
 public double AimPitch {get;init;}public double Crouch {get;init;}public double Ads {get;init;}
 // A muzzle flash and a tracer for each shot.
 public bool ShotEffects {get;init;}=true;
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<long>? Shots {get;init;}
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<ActorAction>? Actions {get;init;}
 static bool Code(string? s,int max=64)=>s is {Length:>0}&&s.Length<=max&&s.All(c=>char.IsAsciiLetterOrDigit(c)||c=='_');
 public void Validate()
 {
  if(!Code(Agent))throw new InvalidDataException("Choose an agent for the actor.");
  if(!Code(Weapon))throw new InvalidDataException("Choose a weapon for the actor.");
  if(Skin is not null&&(Skin.Length is 0 or >300||Skin.Any(char.IsControl)))throw new InvalidDataException("The actor's weapon skin is not a catalog key.");
  if(!double.IsFinite(AimPitch)||AimPitch is < -89 or >89)throw new InvalidDataException("Actor aim pitch must be within ±89°.");
  if(!double.IsFinite(Crouch)||Crouch is <0 or >1||!double.IsFinite(Ads)||Ads is <0 or >1)throw new InvalidDataException("Actor crouch and aim down sights must be 0–1.");
  if(Shots is { } s&&(s.Count>MaxShots||s.Any(t=>t<0||t>CineProjectStore.MaxTimeMs)||s.Zip(s.Skip(1)).Any(p=>p.Second<=p.First)))throw new InvalidDataException($"An actor holds up to {MaxShots} shots at increasing times.");
  if(Actions is { } a&&(a.Count>MaxActions||a.Any(x=>x is null||x.TimeMs<0||x.TimeMs>CineProjectStore.MaxTimeMs||x.Kind is not (Reload or Equip or Jump or Death or Play)||(x.Kind is Death or Play?!Code(x.Clip?.Replace('-','_'),96):x.Clip is not null))||a.Zip(a.Skip(1)).Any(p=>p.Second.TimeMs<=p.First.TimeMs)||a.Count(x=>x.Kind==Death)>1))
   throw new InvalidDataException($"An actor holds up to {MaxActions} reloads, equips, jumps and animations and one death, at increasing times.");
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
 internal sealed record Preset(string Key,string Label,string[] Clips,bool Additive=false,bool Full=false,bool HideWeapon=false,string? Weapon=null,double HoldSeconds=0);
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
 internal static string PresetName(string key)=>Presets.FirstOrDefault(p=>p.Key==key)?.Label??key;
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
 // strides taken so far along the keyed path.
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
 // `o` is the actor as evaluated at `time`. A still actor (no position keys, or outside them) has no motion.
 internal static Motion MotionAt(SceneKeyAnimation keys,SceneObject o,long time)
 {
  if(o.Actor is not { } a||Span(keys,o) is not { } span)return default;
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
 // The death that has happened by `time`, if any. Everything after it is ignored: the actor stays down.
 internal static ActorAction? DeathAt(IReadOnlyList<ActorAction>? actions,long time)=>actions?.FirstOrDefault(a=>a.Kind==ActorSettings.Death&&a.TimeMs<=time);
 // The actor as it is posed at `time`: `o` evaluated at `time`, or, after its death, as it stood at the moment it died (place, facing,
 // aim, crouch and travel), so a path keyed past the death does not drag the body along. At is the time those values belong to.
 internal static (SceneObject Shown,Motion Motion,long At) Evaluate(SceneKeyAnimation keys,SceneObject o,long time)
 {
  if(o.Actor is not { } a||DeathAt(a.Actions,time) is not { } death)return(o,MotionAt(keys,o,time),time);
  double V(string field,double fallback)=>Value(keys,o,field,fallback,death.TimeMs);
  var frozen=o with{X=V("x",o.X),Y=V("y",o.Y),Z=V("z",o.Z),Yaw=V("yaw",o.Yaw),Actor=a with{AimPitch=V("actor-pitch",a.AimPitch),Crouch=V("actor-crouch",a.Crouch),Ads=V("actor-ads",a.Ads)}};
  return(frozen,MotionAt(keys,frozen,death.TimeMs),death.TimeMs);
 }
 // A jump: 0.72 s in the air to a 64 cm apex, then the landing settles for 0.67 s (the landing clip's length). Presentation values.
 internal const double JumpMs=720,JumpApexCm=64,LandMs=667;
 internal readonly record struct Air(string Kind,long StartMs,long LandStartMs,double HeightCm,double VerticalCmPerSecond);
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
 // Adds an action; one at the same moment is replaced, and a new death replaces the old one.
 internal static ActorAction[] WithAction(IReadOnlyList<ActorAction>? actions,long time,string kind,string? clip=null)=>[..(actions??[]).Where(a=>a.TimeMs!=time&&!(kind==ActorSettings.Death&&a.Kind==ActorSettings.Death)).Append(new(time,kind,clip)).OrderBy(a=>a.TimeMs).Take(ActorSettings.MaxActions)];
 // The performance as a list: shots fired close together are one burst.
 internal sealed record Event(long TimeMs,string Label,IReadOnlyList<long> Shots,ActorAction? Action){public override string ToString()=>TimelineInk.Clock(TimeMs)+"   "+Label;}
 internal static List<Event> Events(ActorSettings a)
 {
  var list=new List<Event>();var gap=ShotIntervalMs(a.Weapon)*1.6;var run=new List<long>();
  void Flush(){if(run.Count>0){list.Add(new(run[0],run.Count==1?"Shot":$"Burst × {run.Count}",run.ToArray(),null));run.Clear();}}
  foreach(var s in a.Shots??[]){if(run.Count>0&&s-run[^1]>gap)Flush();run.Add(s);}Flush();
  foreach(var x in a.Actions??[])list.Add(new(x.TimeMs,x.Kind switch{ActorSettings.Reload=>"Reload",ActorSettings.Equip=>"Equip",ActorSettings.Jump=>"Jump",ActorSettings.Play=>PresetName(x.Clip??""),_=>"Death · "+DeathName(x.Clip??"")},[],x));
  list.Sort((p,q)=>p.TimeMs.CompareTo(q.TimeMs));return list;
 }
 internal static ActorSettings Without(ActorSettings a,Event e)
 {
  var shots=e.Shots.Count>0?a.Shots?.Where(s=>!e.Shots.Contains(s)).ToArray():a.Shots;var actions=e.Action is { } x?a.Actions?.Where(v=>v!=x).ToArray():a.Actions;
  return a with{Shots=shots is {Count:0}?null:shots,Actions=actions is {Count:0}?null:actions};
 }
}
