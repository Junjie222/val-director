using System.Text.Json;
namespace ValorantMvm;

// CPU fixtures for blood (BloodFx.cs) on the active replay: saved settings, resets, placement and the pure decal timeline.
internal static class BloodVerification
{
 internal static int Run(string output)
 {
  Directory.CreateDirectory(output);var checks=new List<string>();var stats=new Dictionary<string,object>();
  void Need(bool value,string why){if(!value)throw new InvalidDataException("Blood failed: "+why);checks.Add(why);}
  var plain=new CompositionSettings();Need(!CompositionState.Merge(null,plain).GetRawText().Contains("Blood",StringComparison.Ordinal),"An untouched project writes no blood fields");
  var used=plain with{Blood=true,BloodAmount=2,BloodHoldS=45};Need(CompositionState.Read(CompositionState.Merge(null,used))==used,"Blood settings round-trip through the project");
  foreach(var (bad,name) in new[]{(plain with{BloodAmount=3.5},"amount"),(plain with{BloodHoldS=-1},"hold")}){var refused=false;try{bad.Validate();}catch(InvalidDataException){refused=true;}Need(refused,"An invalid blood "+name+" is refused");}
  Need(SceneEnvironmentEdits.PreserveEnvironment(used,new CompositionSettings()).BloodAmount==2&&SceneEnvironmentPanel.ResetMoments(used) is {Blood:true,BloodAmount:1},"Reset look keeps blood; Reset moment effects keeps it on and restores the defaults");
  if(!BloodFx.TestOnly)Need(BloodFx.Active(plain,500_000).Count==0,"Off by default: no decals");
  if(WorldRays.Current is not null)
  {
   var match=MatchData.LoadBundled();var on=plain with{Blood=true};var k=match.Kills.OrderBy(x=>x.TimeMs).Skip(match.Kills.Count/2).First();
   Need(BloodFx.Active(on,k.TimeMs-1).All(d=>d.Centre!=default)&&BloodFx.Active(on,k.TimeMs+3000).Count>0,"A kill leaves blood decals after it");
   var a=BloodFx.Active(on,k.TimeMs+2500);var b=BloodFx.Active(on,k.TimeMs+2500);Need(a.SequenceEqual(b),"Decals are a pure function of time");
   Need(BloodFx.Active(on,k.TimeMs+(long)(BloodFx.LifeS(on)*1000)+5000).All(d=>d.Strength<=1),"Decals fade out after the hold");
   var busiest=match.Kills.Select(x=>BloodFx.Active(on,x.TimeMs+1000).Count).Max();stats["MostDecals"]=busiest;Need(busiest<=BloodFx.MaxDecals,"At most 16 decals reach the shaders");
  }
  var u=BloodFx.Uniforms(Enumerable.Range(0,30).Select(i=>new BloodFx.Decal(new(i,0,0),new(0,0,1),10,i%2,1)).ToArray());Need(u.Count==BloodFx.MaxDecals&&u.A.Length==64,"The shader arrays are capped at 16");
  File.WriteAllText(Path.Combine(output,"blood-verification.json"),JsonSerializer.Serialize(new{Passed=true,Checks=checks,Stats=stats},new JsonSerializerOptions{WriteIndented=true}));return 0;
 }
}
