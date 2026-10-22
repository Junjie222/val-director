using System.Windows.Media;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Agent ability states that the replay records only as equipment intervals, kills, deaths and world actors.
// Reyna (codename Vampire):
//  Dismiss  = her recorded E equip interval (about 2.1 s: the intangible window). Recorded.
//  Empress  = starts at her recorded X activation; lasts 30 s, refreshed by each recorded kill, ended by her death or the round end.
//             Activation is recorded; the duration rule is the documented kit, so the window is inferred.
//  Devour   = recorded Q activation, then a 3 s heal (inferred duration).
//  Soul orbs and Leer eyes are recorded world actors (position and lifetime); their look is reconstructed, not native.
static class AgentKitStates
{
 internal const string Reyna="Vampire";
 internal sealed record Window(int Player,string Kind,long StartMs,long EndMs,bool Recorded)
 {internal bool Active(long t)=>t>=StartMs&&t<EndMs;}
 static readonly ReplayCache<IReadOnlyList<Window>> windows=new();
 internal static bool Enabled=>AbilityData.Available&&EffectSwitches.AgentStatesOn;
 internal static IReadOnlyList<Window> All()=>windows.Get(_=>Build(AbilityData.LoadBundled(),MatchData.LoadBundled()));
 internal static IReadOnlyList<Window> Build(AbilityData data,MatchData match)
 {
  var list=new List<Window>();
  foreach(var e in data.EquipmentIntervals)
  {
   if(e.Player<0||e.Player>=match.Players.Count||match.Players[e.Player].AgentCodename!=Reyna)continue;
   switch(e.ClassName)
   {
    case "Ability_Vampire_E_Escape":list.Add(new(e.Player,"dismiss",e.StartMs,e.EndMsExclusive,true));break;
    case "Ability_Vampire_Q_Heal":list.Add(new(e.Player,"devour",e.StartMs,e.EndMsExclusive+3000,false));break;
    case "Ability_Vampire_X_Frenzy":
    {
     var end=e.StartMs+30000;foreach(var k in match.Kills.Where(k=>k.Killer==e.Player&&k.TimeMs>e.StartMs).OrderBy(k=>k.TimeMs)){if(k.TimeMs>=end)break;end=k.TimeMs+30000;}
     var death=match.Kills.Where(k=>k.Victim==e.Player&&k.TimeMs>e.StartMs).Select(k=>k.TimeMs).DefaultIfEmpty(long.MaxValue).Min();var round=match.RoundAt(e.StartMs)?.EndMs??long.MaxValue;
     list.Add(new(e.Player,"empress",e.StartMs,Math.Min(end,Math.Min(death,round)),false));break;
    }
   }
  }
  return list.OrderBy(w=>w.StartMs).ToArray();
 }
 internal static Window? At(int player,string kind,long timeMs)=>Enabled?All().FirstOrDefault(w=>w.Player==player&&w.Kind==kind&&w.Active(timeMs)):null;
 // Third-person body look for the player at this time (null = normal).
 internal static string? BodyEffect(int player,long timeMs)=>At(player,"dismiss",timeMs) is not null?"reyna_dismiss":NativeVfxScene.IsoBodyDissolve(player,timeMs) is { } d?(d.Container==NativeVfxScene.IsoToArena?"iso_teleport_dissolve@":"iso_return_dissolve@")+(Math.Round(d.Age*60)/60).ToString("0.#####",System.Globalization.CultureInfo.InvariantCulture):null;
 // Third-person corpse look (null = normal): the recorded loser-kill death override of Iso's arena dissolves the captured player's corpse.
 internal static string? CorpseEffect(int player,long timeMs,long deathMs)=>NativeVfxScene.IsoLoserDissolveAge(player,timeMs,deathMs) is { } age?"iso_loser_dissolve@"+(Math.Round(age*60)/60).ToString("0.#####",System.Globalization.CultureInfo.InvariantCulture):null;
 // Recorded corpse relocation (null = the corpse stays where the player died): Iso's ForceCorpseAnim returns the loser's corpse to its return marker.
 internal static (System.Windows.Media.Media3D.Point3D NativeRootCm,double YawDeg,string Clip,long PoseAgeMs)? CorpseReturn(int player,long timeMs,long deathMs)=>NativeVfxScene.IsoCorpseReturn(player,timeMs,deathMs);
 // First-person screen tint for the POV owner: Dismiss is a strong violet wash with a dark rim; Empress a violet rim.
 internal static (Color Tint,float Center,float Edge)? Screen(ReplayFrame frame)
 {
  if(ScreenCore(frame) is not { } e)return null;var s=(float)EffectSwitches.Current.AgentStates.Strength;return s==1f?e:(e.Tint,Math.Min(1f,e.Center*s),Math.Min(1f,e.Edge*s));
 }
 static (Color Tint,float Center,float Edge)? ScreenCore(ReplayFrame frame)
 {
  // Superseded by the native owner effects when the native VFX bundle is present: this tint is a reconstruction.
  if(!Enabled||frame.PovCharacterGuid<=0||NativeVfxScene.Enabled)return null;var match=MatchData.LoadBundled();var player=match.IndexOfGuid(frame.PovCharacterGuid);if(player<0)return null;
  if(At(player,"dismiss",frame.TimeMs) is { } d){var age=(frame.TimeMs-d.StartMs)/250f;var fade=Math.Clamp(Math.Min(age,(d.EndMs-frame.TimeMs)/250f),0,1);return(Color.FromRgb(96,40,170),.32f*fade,.72f*fade);}
  if(At(player,"empress",frame.TimeMs) is not null)return(Color.FromRgb(150,40,210),0f,.38f);
  if(At(player,"devour",frame.TimeMs) is not null)return(Color.FromRgb(170,70,220),0f,.18f);
  return null;
 }
 static float ScreenAlpha((Color Tint,float Center,float Edge) e,double nx,double ny){var r=Math.Sqrt(nx*nx+ny*ny)/Math.Sqrt(2);var t=Math.Clamp((r-.25)/.75,0,1);t=t*t*(3-2*t);return (float)(e.Center+(e.Edge-e.Center)*t);}
 // Same formula as the GPU pass, for traced frames (top-down BGRA, in place).
 internal static void ApplyBgra(byte[] pixels,int width,int height,ReplayFrame frame)
 {
  ApplyScreen(pixels,width,height,Screen(frame));
 }
 // The tint itself; `Screen` is evaluated by the caller (the Rendered viewport runs this on a worker thread).
 internal static void ApplyScreen(byte[] pixels,int width,int height,(Color Tint,float Center,float Edge)? screen)
 {
  if(screen is not { } e)return;
  Parallel.For(0,height,y=>{var ny=(y+.5)*2/height-1;for(var x=0;x<width;x++){var a=ScreenAlpha(e,(x+.5)*2/width-1,ny);var i=(y*width+x)*4;pixels[i]=(byte)Math.Round(pixels[i]*(1-a)+e.Tint.B*a);pixels[i+1]=(byte)Math.Round(pixels[i+1]*(1-a)+e.Tint.G*a);pixels[i+2]=(byte)Math.Round(pixels[i+2]*(1-a)+e.Tint.R*a);}});
 }
 // Recorded Reyna world actors drawn as glowing spheres: soul orbs (Devour/Dismiss pickups) and Leer eyes.
 static RecordedPlayers.Part? orbPart,eyePart;
 static RecordedPlayers.Part Sphere(double radius,Color color,int rings=10,int segments=16)
 {
  var vertices=new List<float>();var indices=new List<int>();
  for(var r=0;r<=rings;r++){var v=r/(double)rings;var phi=v*Math.PI;for(var s=0;s<=segments;s++){var u=s/(double)segments;var theta=u*2*Math.PI;var n=new Vector3D(Math.Sin(phi)*Math.Cos(theta),Math.Sin(phi)*Math.Sin(theta),Math.Cos(phi));vertices.AddRange([(float)(n.X*radius),(float)(n.Y*radius),(float)(n.Z*radius),(float)n.X,(float)n.Y,(float)n.Z,(float)u,(float)v,0,0,0,-1]);}}
  for(var r=0;r<rings;r++)for(var s=0;s<segments;s++){var a=r*(segments+1)+s;var b=a+segments+1;indices.AddRange([a,b,a+1,a+1,b,b+1]);}
  var brush=new SolidColorBrush(color);brush.Freeze();var material=new EmissiveMaterial(brush);material.Freeze();
  return new RecordedPlayers.Part([..vertices],[..indices],material,false,false,true);
 }
 internal static IEnumerable<RecordedPlayers.Instance> WorldActors(AbilityData data,long timeMs)
 {
  if(!Enabled||Environment.GetEnvironmentVariable("MVM_REYNA_ACTORS_OFF")=="1")yield break;
  orbPart??=Sphere(11,Color.FromRgb(214,150,255));eyePart??=Sphere(22,Color.FromRgb(150,52,255));
  var native=NativeVfxScene.Enabled?NativeVfx.LoadBundled():null;
  foreach(var o in data.At(timeMs))
  {
   if(native?.ActorFor(o.ClassPath) is {Components.Length:>0})continue;
   if(o.ClassPath.Contains("Vampire_Q_Heal_HealPool",StringComparison.Ordinal))yield return new(o.ActorGuid,-1,o.LocationCm,0,[orbPart],1,0,o.ClassPath,"reyna_soul_orb_reconstructed");
   else if(o.ClassPath.Contains("Vampire_4_NearsightAOE_Source",StringComparison.Ordinal))yield return new(o.ActorGuid,-1,o.LocationCm,0,[eyePart],1,0,o.ClassPath,"reyna_leer_eye_reconstructed");
  }
 }
}
