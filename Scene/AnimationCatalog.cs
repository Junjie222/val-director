using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
namespace ValorantMvm;

// Every animation an actor can play as one list: the actions, the preset animations, the deaths and the other whole third-person clips
// of the loaded library, each with a readable name, its length and what it was made for when that is not the actor's weapon or agent.
static class AnimationCatalog
{
 internal const string Reactions="Reactions",Handling="Weapon",Knife="Knife",Throws="Throws",Interactions="Actions",Idles="Idles",Deaths="Deaths";
 internal static readonly string[] Kinds=[Handling,Knife,Throws,Interactions,Idles,Reactions,Deaths];
 // Action is the ActorAction kind it becomes and Clip what that carries. For is null when the animation was made for this actor.
 internal sealed record Entry(string Action,string? Clip,string Label,string Kind,double Seconds,bool Loop=false,string? For=null)
 {
  internal string Id=>Clip is null?Action:Action+":"+Clip;internal bool Fits=>For is null;
  // Only a played clip can be held or repeated longer than it lasts.
  internal bool Stretches=>Action==ActorSettings.Play;
 }
 internal static bool IsClip(string key)=>key.StartsWith("TP_",StringComparison.Ordinal)||key.StartsWith("Core_",StringComparison.Ordinal);
 static readonly ConcurrentDictionary<string,SceneActors.Preset> made=new(StringComparer.Ordinal);
 // A library clip as a preset of its own. Clips that end in _UB move the upper body (their legs join where the library has them); the
 // rest move the whole body. The throws are empty-handed, and an agent's own ability clips put the gun away.
 internal static SceneActors.Preset Preset(string clip)=>made.GetOrAdd(clip,static c=>new(c,Read(c).Label,[c],Full:!c.EndsWith("_UB",StringComparison.Ordinal),HideWeapon:c.Contains("_Grenade_",StringComparison.Ordinal)||c.Contains("_S0_X_",StringComparison.Ordinal),Loop:Read(c).Loop));
 readonly record struct Name(string Label,string Kind,bool Loop,string? Weapon,string? Agent);
 static readonly Regex weaponClip=new(@"^TP_Core_([A-Za-z0-9]+)_S0_(.+?)(?:_UB)?$",RegexOptions.CultureInvariant),agentClip=new(@"^TP_([A-Za-z0-9]+)_S0_X_(.+?)(?:_UB)?$",RegexOptions.CultureInvariant),loose=new(@"^(?:TP_)?Core_(.+?)(?:_UB)?$",RegexOptions.CultureInvariant);
 static string Words(string code)
 {
  var text=Regex.Replace(Regex.Replace(code.Replace('_',' '),"(?<=[a-z])(?=[A-Z0-9])"," "),@"\b0(?=\d)","").Trim();return text.Length==0?code:char.ToUpper(text[0],CultureInfo.InvariantCulture)+text[1..].ToLowerInvariant();
 }
 static string Handled(string what)=>what switch{"EquipFast"=>"Fast equip","ReloadEmpty"=>"Reload from empty","FireZoomed"=>"Fire, scoped","CrouchIdle"=>"Crouched idle",_=>Words(what)};
 // "TP_Core_Melee_S0_Fury_Attack02_UB" reads "Fury attack 2", "TP_Core_Dmr_S0_Reload_UB" reads "Reload" made for the Guardian.
 static Name Read(string clip)
 {
  var idle=clip.Contains("Idle",StringComparison.Ordinal);var loop=idle||clip.Contains("_Loop",StringComparison.Ordinal);
  if(agentClip.Match(clip) is {Success:true} own)return new(own.Groups[2].Value switch{"Suppression_Death"=>"Knocked down",var w=>Words(w)},Interactions,loop,null,own.Groups[1].Value);
  if(weaponClip.Match(clip) is {Success:true} held)
  {
   var family=held.Groups[1].Value;var what=held.Groups[2].Value;var weapon=family switch{"Dmr"=>"DMR","Doublesniper"=>"DoubleSniper",_=>family};
   if(weapon!="Melee")return new(Handled(what),idle?Idles:Handling,loop,weapon,null);
   var style="";foreach(var s in new[]{"Aggressive_Staff","Aggressive","Fury","Macaron","Tactical"})if(what.StartsWith(s+"_",StringComparison.Ordinal)){style=s.Replace('_',' ');what=what[(s.Length+1)..];break;}
   var move=what switch{"Attack_Alt" or "Alt_Attack"=>"Heavy attack","Attack01_SideBlade"=>"Attack 1, side blade",_=>Handled(what)};
   return new(style.Length==0?"Knife "+char.ToLowerInvariant(move[0])+move[1..]:$"{style[..1]}{style[1..].ToLowerInvariant()} knife {char.ToLowerInvariant(move[0])}{move[1..]}",idle?Idles:Knife,loop,"Melee",null);
  }
  var rest=loose.Match(clip) is {Success:true} core?core.Groups[1].Value:clip;
  if(rest.StartsWith("Grenade_",StringComparison.Ordinal))return new(rest["Grenade_".Length..] switch{"Equip"=>"Ability in hand, equip","Idle"=>"Ability in hand, idle","CrouchIdle"=>"Ability in hand, crouched idle",var w=>Words(w)},idle?Idles:Throws,loop,null,null);
  return new(rest=="CrouchIdle"?"Rifle crouched idle":Words(rest),idle?Idles:Interactions,loop,null,null);
 }
 internal static string Label(string clip)=>Read(clip).Label;
 // Clips that make no useful action by themselves: one-frame poses, the throw variants for aiming steeply up or down, face-only clips,
 // landings and the parts of the preset sets.
 static bool Useful(string n)=>IsClip(n)&&!n.StartsWith("TP_Core_Death",StringComparison.Ordinal)&&!n.EndsWith("_LB",StringComparison.Ordinal)&&!n.Contains("Subtract",StringComparison.Ordinal)&&!n.Contains("IdlePose",StringComparison.Ordinal)&&!n.Contains("_Face_",StringComparison.Ordinal)&&!n.Contains("Jump",StringComparison.Ordinal)
  &&!Regex.IsMatch(n,"_[NS](45|90)(_|$)")&&!n.Contains("_OrbCollect_",StringComparison.Ordinal)&&!n.Contains("_DartRemoval_",StringComparison.Ordinal);
 // `clips` are the library's whole (not additive) clips with their lengths; `presets`, `deaths` and `seconds` what the bodies can play with this weapon.
 internal static Entry[] Build(string agent,string weapon,IEnumerable<(string Name,double Seconds)> clips,IEnumerable<SceneActors.Preset> presets,Func<string,double> presetSeconds,IEnumerable<string> presetClips,IEnumerable<(string Name,double Seconds)> deaths,Func<string,double> actionSeconds)
 {
  var list=new List<Entry>();foreach(var (action,label) in new[]{(ActorSettings.Reload,"Reload"),(ActorSettings.Equip,"Equip")})if(actionSeconds(action) is >0 and var length)list.Add(new(action,null,label,Handling,length));
  list.Add(new(ActorSettings.Jump,null,"Jump",Interactions,SceneActors.JumpSeconds));
  foreach(var p in presets)list.Add(new(ActorSettings.Play,p.Key,p.Label,p.Additive?Reactions:p.Key.StartsWith("knife",StringComparison.Ordinal)?Knife:p.Key.StartsWith("throw",StringComparison.Ordinal)?Throws:p.Key.StartsWith("equip",StringComparison.Ordinal)?Handling:Interactions,presetSeconds(p.Key)));
  var taken=presetClips.ToHashSet(StringComparer.Ordinal);
  foreach(var (name,seconds) in clips)
  {
   if(seconds<.2||!Useful(name)||taken.Contains(name))continue;var read=Read(name);if(read.Weapon==weapon&&read.Kind==Handling&&read.Label is "Reload" or "Equip" or "Fast equip")continue;
   var made=read.Agent is { } a&&a!=agent?AgentDisplayNames.Name(a):read.Weapon is { } w&&w!=weapon?SceneActors.WeaponName(w):null;list.Add(new(ActorSettings.Play,name,read.Label,read.Kind,seconds,read.Loop,made));
  }
  foreach(var (name,seconds) in deaths)list.Add(new(ActorSettings.Death,name,SceneActors.DeathName(name),Deaths,seconds));
  return[..list.OrderBy(e=>Array.IndexOf(Kinds,e.Kind)).ThenBy(e=>e.Fits?0:1).ThenBy(e=>e.For??"",StringComparer.Ordinal)];
 }
}
// The user's favourite and last used animations, kept for every project.
static class AnimationShelf
{
 internal sealed record Data(string[] Favourites,string[] Recent);
 const int Remembered=12;static Data? data;static string? file;
 internal static string? FileName{get=>file??(NativePlacement.Offscreen?Path.Combine(Path.GetTempPath(),$"vd-animations-{Environment.ProcessId}.json"):Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"VALORANT Movie Maker","animations.json"));set{file=value;data=null;}}
 static Data Now=>data??=Read();
 static Data Read(){try{if(new FileInfo(FileName!) is {Exists:true,Length:<200_000}&&JsonSerializer.Deserialize<Data>(File.ReadAllText(FileName!)) is {Favourites:{ } f,Recent:{ } r})return new([..f.Where(v=>v is {Length:>0 and <200}).Distinct().Take(400)],[..r.Where(v=>v is {Length:>0 and <200}).Distinct().Take(Remembered)]);}catch(Exception e)when(e is IOException or UnauthorizedAccessException or JsonException){}return new([],[]);}
 static void Write(Data next)
 {data=next;try{var target=FileName!;Directory.CreateDirectory(Path.GetDirectoryName(target)!);File.WriteAllText(target+".tmp",JsonSerializer.Serialize(next));File.Move(target+".tmp",target,true);}catch(Exception e)when(e is IOException or UnauthorizedAccessException){}}
 internal static IReadOnlyList<string> Recent=>Now.Recent;internal static bool IsFavourite(string id)=>Now.Favourites.Contains(id);
 internal static void Toggle(string id)=>Write(Now with{Favourites=IsFavourite(id)?[..Now.Favourites.Where(v=>v!=id)]:[..Now.Favourites,id]});
 internal static void Used(string id)=>Write(Now with{Recent=[..Now.Recent.Where(v=>v!=id).Prepend(id).Take(Remembered)]});
}
