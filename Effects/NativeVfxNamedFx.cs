using System.Text.RegularExpressions;
namespace ValorantMvm;

// Effects whose class starts its particle systems from its script: the class names them, but no fixed part of it says where and when each one
// plays. They start with the effect, at its middle (best guess), and the names tell the two teams' versions apart.
sealed partial class NativeVfx
{
 internal const string NamedStart="named",NamedOutro="named-outro";
 // Seen only by the player who does it, held in the hand or on a gun, pointed at something else, or put on a player: the middle of the effect
 // is the wrong place for all of these.
 [GeneratedRegex("1P|HUD|Preview|Debug|Target|Telegraph|Equip|Beam|Icon|Trail|Tendril|SmokeEffect|GlowingHands|CharacterImpact|Fragile_Hit|TurretFire|Impact_Base|HitConfirm|Damage$|OverlappingPatch|Cooldown|LaserFire|Propeller|Turbine|_Eye|Hat|Robot|Reclaim|Absorber|NewParticleSystem|Invalid|TEMP_",RegexOptions.CultureInvariant)]
 private static partial Regex Elsewhere();
 [GeneratedRegex("FOE|Foe|foe|Enemy|enemy",RegexOptions.CultureInvariant)]private static partial Regex FoeWord();
 [GeneratedRegex("FOE|Foe|foe|Enemy|enemy|Friendly|friendly|Friend|friend|ALLY|Ally|ally",RegexOptions.CultureInvariant)]private static partial Regex TeamWord();
 [GeneratedRegex("[_ ]*(?:[0-9]+[LR]?)?$",RegexOptions.CultureInvariant)]private static partial Regex NumberEnd();
 static string LastName(string path){var end=path[(path.LastIndexOf('/')+1)..];var dot=end.IndexOf('.',StringComparison.Ordinal);return dot<0?end:end[..dot];}
 // The system for a side. A named start without the friendly version is not shown to a friend in the enemy's colours.
 internal static string? Side(FxcSpawner sp,bool? ally)=>sp.Type.StartsWith(NamedStart,StringComparison.Ordinal)&&sp.Ally is null&&ally!=false?null:ally==true?sp.Ally??sp.Enemy:sp.Enemy??sp.Ally;
 // Effects a class starts from its script and the match does not record, because every player's own game starts them: what a thrown thing looks
 // like in the air, how it goes off, and what a standing thing shows all along. The names say which is which (best guess); all others wait
 // for a recorded start, so nothing is shown that may not have happened.
 [GeneratedRegex("HUD|Warning|Feedback|[Cc]onfirm|Target|Audio|1P|1p|SFX|Timer|Recall|Pickup|Reclaim|Bounce|Stick|Stuck|Detect|Destroyed|Death|TimeOut|TimedOut|Expire|Fizzle|Cosmetic|Speed|PreExplo|Impact|Stop|Portal|Killed|Victim|InstigatorOnly|Nearsight|Reveal",RegexOptions.CultureInvariant)]private static partial Regex NeedsRecord();
 [GeneratedRegex("ProjectileLoop|ProjectileFlying|ProjectileActive|Projectile_Travel|SemtexProjectile|_Projectile(_|$)",RegexOptions.CultureInvariant)]private static partial Regex InFlight();
 [GeneratedRegex("Explosion|Explode",RegexOptions.CultureInvariant)]private static partial Regex GoesOff();
 [GeneratedRegex("(InWorld|Active|PassiveVisual)Loop|IdleCore|SmokeDome$|EndPointMarker",RegexOptions.CultureInvariant)]private static partial Regex AllAlong();
 internal static (string Effect,bool AtEnd)[] ScriptStarts(string classPath,IEnumerable<string> effects)
 {
  var name=LastName(classPath);var cut=name.IndexOf('_',StringComparison.Ordinal);var kind=cut<0?"":name[..cut].ToLowerInvariant();var rest=cut<0?"":name[(cut+1)..];var list=new List<(string,bool)>();
  if(kind is not("projectile" or "gameobject" or "zone" or "patch" or "pawn"))return [];
  foreach(var effect in effects)
  {
   var e=LastName(effect);if(!e.StartsWith("FXC_",StringComparison.Ordinal))continue;if(kind!="projectile"&&e[4..]==rest){list.Add((effect,false));continue;}if(NeedsRecord().IsMatch(e))continue;
   if(kind!="projectile"){if(AllAlong().IsMatch(e))list.Add((effect,false));}else if(InFlight().IsMatch(e))list.Add((effect,false));else if(GoesOff().IsMatch(e))list.Add((effect,true));
  }
  return [..list];
 }
 // templates: the class's named slots with their systems. script: the systems only its script names.
 internal static FxcSpawner[] NamedStarts(string effectPath,IEnumerable<(string Slot,string System)> templates,IEnumerable<string> script)
 {
  if(Elsewhere().IsMatch(LastName(effectPath)))return [];
  var found=new List<(string Stem,bool Foe,string System)>();var slotted=new HashSet<string>(StringComparer.Ordinal);
  void Add(string name,string system,bool foe)
  {
   var stem=NumberEnd().Replace(TeamWord().Replace(name,"").Replace("__","_",StringComparison.Ordinal).Trim('_',' '),"").Trim('_',' ');
   if(!found.Contains((stem,foe,system)))found.Add((stem,foe,system));
  }
  foreach(var (slot,system) in templates)
  {
   slotted.Add(system);if(Elsewhere().IsMatch(slot)||Elsewhere().IsMatch(LastName(system)))continue;
   Add(slot,system,TeamWord().IsMatch(slot)?FoeWord().IsMatch(slot):FoeWord().IsMatch(LastName(system)));
  }
  foreach(var system in script)if(!slotted.Contains(system)&&!Elsewhere().IsMatch(LastName(system)))Add(LastName(system),system,FoeWord().IsMatch(LastName(system)));
  var starts=new List<FxcSpawner>();
  foreach(var group in found.GroupBy(f=>f.Stem,StringComparer.Ordinal))
  {
   // Several systems of one name are choices the script makes (a wall of two or three parts): which one is not known.
   var ally=group.Where(g=>!g.Foe).Select(g=>g.System).ToArray();var foe=group.Where(g=>g.Foe).Select(g=>g.System).ToArray();
   // Where only the friendly one says so, the other is the enemy's.
   if(foe.Length==0&&ally.Length==2&&ally.Count(s=>TeamWord().IsMatch(LastName(s)))==1){foe=[..ally.Where(s=>!TeamWord().IsMatch(LastName(s)))];ally=[..ally.Except(foe)];}
   if(ally.Length>1||foe.Length>1)continue;
   starts.Add(new(group.Key,group.Key.Contains("Outro",StringComparison.Ordinal)||ally.Concat(foe).Any(s=>LastName(s).Contains("Outro",StringComparison.Ordinal))?NamedOutro:NamedStart,ally.FirstOrDefault(),foe.FirstOrDefault(),null,default,default,new(1,1,1)));
  }
  return [..starts];
 }
}
