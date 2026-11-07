using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
namespace ValorantMvm;

// Runs against the candidate's actual optional layers and native assets, never against another replay's timeline.
// No GPU context or scene window. Some native POV checks load substantial source rigs: use the normal host RAM guard.
static class HavenAgentPolishVerification
{
 internal static int Run(string output,string manifest)
 {
  output=Path.GetFullPath(output);if(File.Exists(output)||Directory.Exists(output))throw new IOException("Use a new Haven verification output directory.");Directory.CreateDirectory(output);
  var pack=ReplayPacks.ReadReplay(manifest);if(pack.ReplaySha256!="bd16ef1952fa90771513dca590873197b05d03986731677dff6a3b31ca480946")throw new InvalidDataException("Haven source replay identity changed.");
  ReplayPacks.Activate(pack);
  PresentationBindings.Reset();ReplayPacks.Activate(pack);
  if(AbilityData.Available&&GeneralPovWeapon.AbilitySelector is null)throw new InvalidDataException("Same-pack activation did not restore presentation bindings.");
  var reports=new List<object>();var passed=true;
  foreach(var name in new[]{"ReplayAbilityPresentationVerification","HavenJettVerification","CorpseContactVerification","FlowerBloomVerification","TimeCurveVerification","ColourWaveVerification","ClipHunterVerification","BloodVerification","BloodWhiteWorldVerification","RainLensVerification","StormCueVerification","HavenIsoPresentationVerification","HavenCloveVerification","HavenReynaVerification","HavenSovaVerification","HavenSovaMotionVerification","HavenOmenTimelineVerification","HavenOmenSmokeVerification","HavenChamberVerification","IsoArenaSquareVerification"})
  {
   var clock=Stopwatch.StartNew();string? error=null;var code=0;
   try
   {
    var type=typeof(HavenAgentPolishVerification).Assembly.GetType("ValorantMvm."+name,true)!;
    var flags=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
    var method=type.GetMethod("Run",flags,null,[typeof(string)],null)??type.GetMethod("Run",flags,null,Type.EmptyTypes,null)??throw new MissingMethodException(name,"Run(string) or Run()");
    if(method.Invoke(null,method.GetParameters().Length==0?[]:[Path.Combine(output,name)]) is int result)code=result;
   }
   catch(Exception failure){error=(failure is TargetInvocationException {InnerException:{ } inner}?inner:failure).ToString();code=1;}
   clock.Stop();if(code!=0)passed=false;reports.Add(new{Name=name,Passed=code==0,Seconds=clock.Elapsed.TotalSeconds,Error=error});
  }
  File.WriteAllText(Path.Combine(output,"haven-agent-polish-verification.json"),JsonSerializer.Serialize(new{Passed=passed,SourceReplaySha256=pack.ReplaySha256,NoGpu=true,OriginalActors=AbilityData.LoadBundled().WorldObjects.Count,PresentationActors=AbilityData.LoadBundled().PresentationWorldObjects.Count,Reports=reports},new JsonSerializerOptions{WriteIndented=true}));return passed?0:1;
 }
}
