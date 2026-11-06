using System.Text.Json;
namespace ValorantMvm;

// Clip hunter (HunterIndex.cs, MomentsHunter.cs) on the active replay: a row per kill, stable values, honest dashes, sorting and filters.
internal static class ClipHunterVerification
{
 internal static int Run(string output)
 {
  Directory.CreateDirectory(output);var checks=new List<string>();var stats=new Dictionary<string,object?>();
  void Need(bool value,string why){if(!value)throw new InvalidDataException("Clip hunter failed: "+why);checks.Add(why);}
  var match=MatchData.LoadBundled();ShotEvents? shots=null;try{shots=ShotEvents.LoadBundled();}catch(InvalidDataException){}
  var rows=HunterIndex.Build(match,shots);Need(rows.Length==match.Kills.Count,$"A row for every recorded kill ({rows.Length})");
  Need(HunterIndex.Build(match,shots).SequenceEqual(rows),"Rows are identical when rebuilt");
  Need(rows.Zip(rows.Skip(1)).All(p=>p.First.TimeMs<=p.Second.TimeMs),"Rows are in replay order");
  stats["MaxDistance"]=rows.Max(r=>r.DistanceM);stats["MaxFlick"]=rows.Max(r=>r.FlickDegPerS);stats["MinAmmo"]=rows.Min(r=>r.AmmoLeft);
  Need(rows.All(r=>r.DistanceM is null or >= 0 and <= 150)&&rows.All(r=>r.FlickDegPerS is null or >= 0)&&rows.All(r=>r.AmmoLeft is null or >= 0),$"Values are in range or missing, never invented (max distance {stats["MaxDistance"]}, max flick {stats["MaxFlick"]}, min ammo {stats["MinAmmo"]})");
  var withShot=rows.Count(r=>r.AmmoLeft is not null);stats["Kills"]=rows.Length;stats["WithShot"]=withShot;stats["WithFlick"]=rows.Count(r=>r.FlickDegPerS is not null);stats["WithDistance"]=rows.Count(r=>r.DistanceM is not null);
  stats["Weapons"]=rows.GroupBy(r=>r.Weapon).ToDictionary(g=>g.Key,g=>new{Count=g.Count(),WithAmmo=g.Count(r=>r.AmmoLeft is not null)});
  Need(rows.Where(r=>r.StreakInRound>1).All(r=>r.SinceLastKillMs>=0),"Multi-kill rows carry the gap to the killer's previous kill");
  stats["TopFlick"]=rows.Where(r=>r.FlickDegPerS is not null).OrderByDescending(r=>r.FlickDegPerS).Take(5).Select(r=>new{r.TimeMs,r.Killer,r.FlickDegPerS,r.Weapon}).ToArray();
  // Panel: sorting, dashes last, filters and the jump event.
  var panel=new MomentsPanel();panel.SetMoments(match,MatchMoments.For(match));panel.SetHunterForChecks(true,"Dist",true,[]);
  var shown=panel.HunterShown;Need(shown.Count==rows.Length,"The hunter view lists every kill");
  var known=shown.TakeWhile(r=>r.DistanceM is not null).ToArray();Need(known.Zip(known.Skip(1)).All(p=>p.First.DistanceM>=p.Second.DistanceM)&&shown.Skip(known.Length).All(r=>r.DistanceM is null),"Sorting by distance puts the longest first and missing values last");
  panel.SetHunterForChecks(true,"Time",false,["Head"]);Need(panel.HunterShown.All(r=>r.Headshot)&&panel.HunterShown.Count==rows.Count(r=>r.Headshot),"The Head chip keeps exactly the headshots");
  // A picture of the panel (sorted by flick, all kills) for review, rendered off-screen at Outliner width.
  {
   panel.SetHunterForChecks(true,"Flick",true,[]);var host=new System.Windows.Controls.Border{Width=330,Height=620,Background=Props.Ink("Panel",0xFF1E2227),Child=panel};
   host.Measure(new System.Windows.Size(330,620));host.Arrange(new System.Windows.Rect(0,0,330,620));host.UpdateLayout();
   var bmp=new System.Windows.Media.Imaging.RenderTargetBitmap(330,620,96,96,System.Windows.Media.PixelFormats.Pbgra32);bmp.Render(host);var enc=new System.Windows.Media.Imaging.PngBitmapEncoder();enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
   using(var file=File.Create(Path.Combine(output,"clip-hunter-panel.png")))enc.Save(file);host.Child=null;panel.SetHunterForChecks(true,"Time",false,["Head"]);
  }
  HunterRow? jumped=null;panel.KillActivated+=r=>jumped=r;panel.ActivateHunterRowForChecks(0);Need(jumped==panel.HunterShown[0],"Clicking a row asks the studio to jump to that kill");
  MomentsPanelReset();
  File.WriteAllText(Path.Combine(output,"clip-hunter-verification.json"),JsonSerializer.Serialize(new{Passed=true,Checks=checks,Stats=stats},new JsonSerializerOptions{WriteIndented=true}));return 0;
  static void MomentsPanelReset(){var p=new MomentsPanel();p.SetHunterForChecks(false,"Time",false,[]);}
 }
}
