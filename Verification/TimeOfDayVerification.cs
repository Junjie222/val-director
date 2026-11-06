using System.Text.Json;
namespace ValorantMvm;
// --verify-time-of-day <new.json>: CPU only. The Sky time-of-day buttons (Day, Dusk, Night, Dark day) set light, sky and clouds but never
// touch exposure: auto exposure and its compensation stay exactly as the user left them.
static class TimeOfDayVerification
{
 public static void Run(string output)
 {
  if(File.Exists(output)||Directory.Exists(output))throw new IOException("Output must be new.");
  var passed=new List<string>();void Check(bool ok,string name){if(!ok)throw new InvalidOperationException("Check failed: "+name);passed.Add(name);}
  var start=new CompositionSettings{CustomLighting=true,SunAzimuth=120,SunElevation=50};
  foreach(var (auto,comp) in new[]{(false,0.0),(true,0.0),(false,1.5),(true,-3.0)})
   for(var k=0;k<AtmosphereModel.Times.Length;k++)
   {
    var before=start with{AutoExposure=auto,AutoExposureCompensation=comp};var after=AtmosphereModel.TimeOfDay(before,k);
    Check(after.AutoExposure==auto&&after.AutoExposureCompensation==comp,$"{AtmosphereModel.Times[k]} keeps auto exposure {(auto?"on":"off")} at {comp:+0.0;-0.0;0} EV");
   }
  Check(AtmosphereModel.TimeOfDay(start,2) is {NightActive:true,Night:1,CustomLighting:true},"Night still turns the moon on with a night sky");
  Check(AtmosphereModel.TimeOfDay(start,1) is {Clouds:true,SunElevation:3},"Dusk still sets a low sun with clouds");
  File.WriteAllText(output,JsonSerializer.Serialize(new{Passed=true,Checks=passed},new JsonSerializerOptions{WriteIndented=true}));
 }
}
