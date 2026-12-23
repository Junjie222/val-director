namespace ValorantMvm;

// Aiming down sights from the recorded zoom state edges of the held gun, for the player's own view and the third-person body alike.
// The edges are recorded. The blend times (150 ms in, 120 ms out) are an estimate: these states carry no transition length.
internal static class RecordedAim
{
 internal const double InMs=150,OutMs=120;
 // A gun's own zoom steps, from the prepared gun library: horizontal degrees for the world and for the hands and gun.
 internal sealed record Lens(double WorldFov,double? FirstPersonFov);
 internal static bool AtLevel(RecordedWeaponState.State? zoom)=>zoom?.Name?.StartsWith("ZoomStateLevel",StringComparison.Ordinal)==true;
 // A queued step has been asked for but has not begun: the step before it still holds.
 static bool Queued(RecordedWeaponState.State zoom)=>zoom.Name?.StartsWith("BufferedZoomLevel",StringComparison.Ordinal)==true;
 internal static int LevelOf(RecordedWeaponState.State? zoom)=>AtLevel(zoom)&&int.TryParse(zoom!.Name!.AsSpan("ZoomStateLevel".Length),System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out var level)&&level>0?level:0;
 internal static double? Fraction(RecordedWeaponState states,int player,long timeMs)=>player<0?null:Fraction(t=>states.At(player,t),timeMs);
 // 0 from the hip, 1 aimed. Null when the replay holds no zoom state for the gun in hand.
 internal static double? Fraction(Func<long,RecordedWeaponState.Sample?> at,long timeMs)
 {
  if(at(timeMs) is not {ZoomState:{ } zoom} now)return null;
  RecordedWeaponState.State? Before(RecordedWeaponState.State s)=>s.StartMs>0&&at(s.StartMs-1) is { } b&&b.WeaponGuid==now.WeaponGuid?b.ZoomState:null;
  bool Aimed(RecordedWeaponState.State s){for(var i=0;i<8&&Queued(s);i++){if(Before(s) is not { } b)return false;s=b;}return AtLevel(s);}
  // The first state of the unbroken run around s, looking back no further than the blend needs.
  RecordedWeaponState.State First(RecordedWeaponState.State s,bool aimed,double enough,long from){while(from-s.StartMs<enough&&Before(s) is { } b&&b.StartMs<s.StartMs&&Aimed(b)==aimed)s=b;return s;}
  if(Aimed(zoom))return BodyMotion.Smooth(0,InMs,timeMs-First(zoom,true,InMs,timeMs).StartMs);
  var hip=First(zoom,false,OutMs,timeMs);if(timeMs-hip.StartMs>=OutMs||Before(hip) is not { } last||!Aimed(last))return 0;
  return BodyMotion.Smooth(0,InMs,hip.StartMs-First(last,true,InMs,hip.StartMs).StartMs)*(1-BodyMotion.Smooth(0,OutMs,timeMs-hip.StartMs));
 }
 // The step the view is in, or was last in while it opens up again.
 internal static int Level(Func<long,RecordedWeaponState.Sample?> at,long timeMs)
 {
  var time=timeMs;var gun=at(timeMs)?.WeaponGuid;
  for(var i=0;i<16&&time>=0&&at(time) is {ZoomState:{ } zoom} now&&now.WeaponGuid==gun;i++){if(LevelOf(zoom) is >0 and var level)return level;if(timeMs-zoom.StartMs>OutMs)return 0;time=zoom.StartMs-1;}
  return 0;
 }
 // "zoom_levels":[{"world_fov":n,"first_person_fov":n}] on a gun's row; anything unreadable leaves that gun unzoomed.
 internal static Lens[] ReadLevels(System.Text.Json.JsonElement gun)
 {
  if(gun.ValueKind!=System.Text.Json.JsonValueKind.Object||!gun.TryGetProperty("zoom_levels",out var rows)||rows.ValueKind!=System.Text.Json.JsonValueKind.Array)return [];
  static double? Degrees(System.Text.Json.JsonElement row,string name)=>row.ValueKind==System.Text.Json.JsonValueKind.Object&&row.TryGetProperty(name,out var v)&&v.ValueKind==System.Text.Json.JsonValueKind.Number&&v.GetDouble() is >1 and <175 and var d?d:null;
  var levels=rows.EnumerateArray().Select(r=>Degrees(r,"world_fov") is { } world?new Lens(world,Degrees(r,"first_person_fov")):null).ToArray();
  return levels.Length is >0 and <=8&&levels.All(l=>l is not null)?levels.OfType<Lens>().ToArray():[];
 }
 // What guns do where the replay holds the lens: the view is 103 degrees divided by the zoom, and the lens for hands and gun belongs to the zoom,
 // whatever the gun. Best guess where this replay or the prepared gun does not say it. A gun that cannot aim is not listed.
 static readonly Dictionary<string,double[]> zooms=new(StringComparer.Ordinal)
 {["AK"]=[1.25],["Carbine"]=[1.25],["Burst"]=[1.25],["DMR"]=[1.5],["BattleRifle"]=[2],["MP5"]=[1.15],["Vector"]=[1.15],["HMG"]=[1.15],["LMG"]=[1.15],["Leversniper"]=[3.5],["DoubleSniper"]=[3.5],["Boltsniper"]=[2.5,5],[HavenChamber.Headhunter]=[1.5],[HavenChamber.TourDeForce]=[2.5]};
 internal static double? HandsFov(double? worldFov)
  =>worldFov is not >0?null:(103/worldFov.Value) switch{>.99 and <1.01=>70,>1.14 and <1.16=>60,>1.24 and <1.26=>55.2,>1.49 and <1.51=>25,>1.99 and <2.01=>15,>2.49 and <10=>5,_=>null};
 // The lens for hands and gun goes from 70 to 15 or 5 degrees where the game looks through the scope (Warden, Marshal, Outlaw, Operator, Tour
 // de Force). Drawn with it, the back of the scope's glass filled the view; the scope's own frame is a screen picture no set holds. So the
 // gun leaves the view near the end of the zoom, and the enlarged view stays clear (best guess: at 20 degrees).
 internal static bool ThroughScope(double handsFov)=>handsFov<20;
 internal static Lens[] Usual(string code)=>zooms.TryGetValue(code,out var steps)?[..steps.Select(z=>new Lens(103/z,HandsFov(103/z)))]:[];
 // Where the replay holds no lens: every gun a player looked down the sights of, by weapon code.
 internal static IEnumerable<string> AimedGuns(RecordedWeaponState states,MatchData match)
 {
  for(var player=0;player<match.Players.Count;player++)foreach(var held in states.EquippedIntervals(player))
   if(states.ZoomStates(held.WeaponGuid).FirstOrDefault(z=>AtLevel(z)&&z.StartMs<held.EndMsExclusive&&z.EndMsExclusive>held.StartMs) is { } aimed&&GeneralPovWeapon.EquipmentCode(match.EquipmentAt(player,Math.Max(aimed.StartMs,held.StartMs))) is { } code)yield return code;
 }
 // own: a gun's zoom steps from the prepared library. A gun without any keeps its view while its sights come up.
 internal static string Note(IEnumerable<string> aimed,Func<string,Lens[]> own)
 {
  var still=aimed.Distinct(StringComparer.Ordinal).Where(code=>own(code).Length==0&&Usual(code).Length==0).Select(CinematicSkins.WeaponName).Order(StringComparer.Ordinal).ToArray();
  return "Aiming zooms in by each gun's usual zoom: this replay was prepared without the recorded one."+(still.Length==0?"":still.Length==1?$" The {still[0]} does not zoom, because its zoom is not known.":$" The {string.Join(", ",still[..^1])} and {still[^1]} do not zoom, because their zoom is not known.");
 }
 internal static double Toward(double from,double to,double fraction)=>from+(to-from)*Math.Clamp(fraction,0,1);
}
