using System.Text.Json.Serialization;
namespace ValorantMvm;

// Actors (Scene objects > Actor): a scene object of kind "actor" stands one of the loaded agent bodies on the map with a held gun. Its
// place and facing are the object's own keyable position and yaw; walking, running and the stride come from that keyed path. Shots,
// reloads and equips are times the user sets. Nothing here is recorded: it is a staged performance built from the same native
// third-person clips the recorded players use, so the same limits apply (inferred graph, phase and blending).
sealed record ActorAction(long TimeMs,string Kind);
sealed record ActorSettings
{
 public const int MaxShots=4000,MaxActions=400;public const string Reload="reload",Equip="equip";
 public string Agent {get;init;}="";public string Weapon {get;init;}="AK";
 // Keyable: the view pitch the upper body aims along (up is positive) and the crouch weight (0 standing, 1 crouched).
 public double AimPitch {get;init;}public double Crouch {get;init;}
 // A muzzle flash and a tracer for each shot.
 public bool ShotEffects {get;init;}=true;
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<long>? Shots {get;init;}
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<ActorAction>? Actions {get;init;}
 static bool Code(string? s)=>s is {Length:>0 and <=64}&&s.All(c=>char.IsAsciiLetterOrDigit(c)||c=='_');
 public void Validate()
 {
  if(!Code(Agent))throw new InvalidDataException("Choose an agent for the actor.");
  if(!Code(Weapon))throw new InvalidDataException("Choose a weapon for the actor.");
  if(!double.IsFinite(AimPitch)||AimPitch is < -89 or >89)throw new InvalidDataException("Actor aim pitch must be within ±89°.");
  if(!double.IsFinite(Crouch)||Crouch is <0 or >1)throw new InvalidDataException("Actor crouch must be 0–1.");
  if(Shots is { } s&&(s.Count>MaxShots||s.Any(t=>t<0||t>CineProjectStore.MaxTimeMs)||s.Zip(s.Skip(1)).Any(p=>p.Second<=p.First)))throw new InvalidDataException($"An actor holds up to {MaxShots} shots at increasing times.");
  if(Actions is { } a&&(a.Count>MaxActions||a.Any(x=>x is null||x.TimeMs<0||x.TimeMs>CineProjectStore.MaxTimeMs||x.Kind is not (Reload or Equip))||a.Zip(a.Skip(1)).Any(p=>p.Second.TimeMs<=p.First.TimeMs)))throw new InvalidDataException($"An actor holds up to {MaxActions} reloads and equips at increasing times.");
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
 // The shots of a burst starting at `start`, merged into the existing list in time order (an existing shot at the same time is kept once).
 internal static long[] WithShots(IReadOnlyList<long>? shots,long start,int count,long intervalMs)
 {var set=new SortedSet<long>(shots??[]);for(var i=0;i<count;i++)set.Add(start+i*intervalMs);return [..set.Take(ActorSettings.MaxShots)];}
 internal static ActorAction[] WithAction(IReadOnlyList<ActorAction>? actions,long time,string kind)=>[..(actions??[]).Where(a=>a.TimeMs!=time).Append(new(time,kind)).OrderBy(a=>a.TimeMs).Take(ActorSettings.MaxActions)];
}
