using System.Text.Json;
namespace ValorantMvm;

// CPU fixtures for storm cues (AtmosphereModel.Lightning with LightningCue, StormCues) on the active replay's recorded kills.
internal static class StormCueVerification
{
 internal static int Run(string output)
 {
  Directory.CreateDirectory(output);var checks=new List<string>();var stats=new Dictionary<string,object>();
  void Need(bool value,string why){if(!value)throw new InvalidDataException("Storm cues failed: "+why);checks.Add(why);}
  var plain=new CompositionSettings();Need(!CompositionState.Merge(null,plain).GetRawText().Contains("LightningCue",StringComparison.Ordinal),"An untouched project writes no lightning cue");
  var storm=plain with{Weather=1,Lightning=true,LightningStrength=1.5,LightningInterval=9};
  var timer=Enumerable.Range(0,4000).Select(i=>AtmosphereModel.Lightning(storm,i*.05)).ToArray();
  Need(storm.LightningCue==0&&timer.Any(f=>f.Flash>0),"Timer mode still strikes on its interval");
  Need(CompositionState.Read(CompositionState.Merge(null,storm with{LightningCue=2}))==storm with{LightningCue=2},"The cue round-trips through the project");
  {var refused=false;try{(plain with{LightningCue=4}).Validate();}catch(InvalidDataException){refused=true;}Need(refused,"An unknown cue is refused");}
  Need(AtmosphereModel.ResetWeather(storm with{LightningCue=3}).LightningCue==0&&SceneEnvironmentEdits.PreserveEnvironment(storm with{LightningCue=3},new CompositionSettings()).LightningCue==3,"Reset weather clears the cue; Reset look keeps it");
  var match=MatchData.LoadBundled();var every=StormCues.Times(1);var heads=StormCues.Times(2);var multi=StormCues.Times(3);stats["Kills"]=every.Length;stats["Headshots"]=heads.Length;stats["Multi"]=multi.Length;
  Need(every.Length==match.Kills.Select(k=>k.TimeMs).Distinct().Count()&&heads.Length==match.Kills.Where(k=>k.Headshot).Select(k=>k.TimeMs).Distinct().Count()&&multi.All(every.Contains),"Cue lists come straight from the recorded kills");
  var cued=storm with{LightningCue=1};
  // An isolated kill: no other kill within 3 s either side.
  var lone=every.First(t=>every.All(o=>o==t||Math.Abs(o-t)>3000));stats["Lone"]=lone;
  Need(AtmosphereModel.Lightning(cued,(lone+70)/1000d).Flash>0,"A strike starts just after the kill");
  Need(AtmosphereModel.Lightning(cued,(lone-500)/1000d).Flash==0&&AtmosphereModel.Lightning(cued,(lone+2000)/1000d).Flash==0,"No strike before the kill or long after it");
  Need(AtmosphereModel.Lightning(cued,(lone+130)/1000d)==AtmosphereModel.Lightning(cued,(lone+130)/1000d),"Strikes are a pure function of time");
  var headOnly=storm with{LightningCue=2};var nonHead=every.First(t=>!heads.Contains(t)&&every.All(o=>o==t||Math.Abs(o-t)>3000));
  Need(AtmosphereModel.Lightning(headOnly,(nonHead+70)/1000d).Flash==0,"Headshot cues ignore other kills");
  File.WriteAllText(Path.Combine(output,"storm-cue-verification.json"),JsonSerializer.Serialize(new{Passed=true,Checks=checks,Stats=stats},new JsonSerializerOptions{WriteIndented=true}));return 0;
 }
}
