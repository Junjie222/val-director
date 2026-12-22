using System.Reflection;
using System.Diagnostics;
using System.Text.Json;
using ValorantMvm;

if(args.FirstOrDefault()=="--background")
{
 Console.WriteLine("MVM_PHOTO_PROGRESS {\"stage\":\"render\",\"sample\":1,\"total\":64}");await Task.Delay(TimeSpan.FromSeconds(30));return 0;
}
if(args.FirstOrDefault() is "--render" or "--cancel")
{
 using var cancellation=args[0]=="--cancel"?new CancellationTokenSource(TimeSpan.FromMilliseconds(400)):new CancellationTokenSource();
 try{var result=await PhotographicRender.RunAsync(args[1],args[2],int.Parse(args[3]),p=>Console.WriteLine($"{p.Stage} {p.Sample}/{p.Total}"),cancellation.Token,args[4],args[5],args[6]);Console.WriteLine(result.Output);return args[0]=="--cancel"?1:0;}
 catch(OperationCanceledException)when(args[0]=="--cancel"){Console.WriteLine("PASS cancellation stops the owned Blender process");return 0;}
}

var output=Path.GetFullPath(args.Single());Directory.CreateDirectory(output);var checks=new List<object>();var failed=0;
void Check(string name,bool pass){checks.Add(new{Name=name,Passed=pass});Console.WriteLine((pass?"PASS ":"FAIL ")+name);if(!pass)failed++;}
var savedWork=Environment.GetEnvironmentVariable("MVM_PHOTOGRAPHIC_WORK");
try
{
 Environment.SetEnvironmentVariable("MVM_PHOTOGRAPHIC_WORK",null);Check("Renderer work defaults to user data rather than the installed application",PhotographicRender.WorkRoot==Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"VALORANT Movie Maker","photographic-work"));
 Environment.SetEnvironmentVariable("MVM_PHOTOGRAPHIC_WORK",output);Check("Renderer and storage share the explicit workspace",PhotographicRender.WorkRoot==output);
 Environment.SetEnvironmentVariable("MVM_PHOTOGRAPHIC_WORK"," ");Check("Blank renderer override falls back to user data",PhotographicRender.WorkRoot==Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"VALORANT Movie Maker","photographic-work"));
}
finally{Environment.SetEnvironmentVariable("MVM_PHOTOGRAPHIC_WORK",savedWork);}
var type=Assembly.GetExecutingAssembly().GetType("ValorantMvm.PhotographicRender");Check("Photographic process backend exists",type is not null);
if(type is not null)
{
 const BindingFlags flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static;
 object? Call(string name,params object?[] values)=>type.GetMethod(name,flags)!.Invoke(null,values);
 var progress=Call("ParseProgress","MVM_PHOTO_PROGRESS {\"stage\":\"render\",\"sample\":12,\"total\":128}",128)!;
 Check("Machine-readable renderer progress is decoded",(int)progress.GetType().GetProperty("Sample")!.GetValue(progress)! ==12);
 var deviceProgress=Call("ParseProgress","MVM_PHOTO_PROGRESS {\"stage\":\"rendering\",\"sample\":0,\"total\":32,\"device\":{\"backend\":\"OPTIX\",\"devices\":[\"fixture GPU\"],\"hardwareAccelerated\":true}}",32)!;
 var device=deviceProgress.GetType().GetProperty("Device")?.GetValue(deviceProgress);
 Check("Rendering progress retains actual backend and device findings",device is JsonElement captured&&captured.GetProperty("backend").GetString()=="OPTIX"&&captured.GetProperty("hardwareAccelerated").GetBoolean());
 Check("Cycles sample progress is decoded",Call("ParseProgress","Fra:1 | Sample 4/64",64) is not null);
 Check("Unrelated or malformed output cannot interrupt a render",Call("ParseProgress","MVM_PHOTO_PROGRESS broken",128) is null&&Call("ParseProgress","Loading assets",128) is null);
 var work=Path.Combine(output,"scene with spaces");Directory.CreateDirectory(work);var image=Path.Combine(output,"photo & portrait.png");
 var start=(ProcessStartInfo)Call("CreateStartInfo","C:/Program Files/Blender Foundation/Blender 5.1/blender.exe","C:/work/my script.py",work,image,Path.Combine(output,"material pack"),128)!;
 Check("Python failures propagate through Blender's exit code",start.ArgumentList.Contains("--python-exit-code")&&start.ArgumentList.Contains("1"));
 Check("Paths with spaces and shell characters remain literal process arguments",start.ArgumentList.Contains(image)&&start.ArgumentList.Contains(work)&&!start.UseShellExecute&&start.Arguments.Length==0);
 Check("Background renderer does not create a visible console",start.CreateNoWindow&&start.WindowStyle==ProcessWindowStyle.Hidden);
 var programs=Path.Combine(output,"programs");foreach(var version in new[]{"Blender 4.5","Blender 5.1"}){Directory.CreateDirectory(Path.Combine(programs,"Blender Foundation",version));File.WriteAllText(Path.Combine(programs,"Blender Foundation",version,"blender.exe"),"");}
 Check("Newest installed Blender is found without shell commands",((string?)Call("DiscoverBlender",programs))?.Contains("Blender 5.1")==true);
 var configured=Path.Combine(output,"explicit.exe");File.WriteAllText(configured,"");Check("Explicit Blender executable takes precedence",(string?)Call("FindBlender",configured,programs)==configured);
 var fixture=Path.Combine(output,"owned-process");Directory.CreateDirectory(fixture);File.WriteAllText(Path.Combine(fixture,"scene.gltf"),"{}");File.WriteAllText(Path.Combine(fixture,"scene.json"),"{}");File.WriteAllText(Path.Combine(fixture,"manifest.json"),"{}");var script=Path.Combine(fixture,"fixture.py");File.WriteAllText(script,"");var host=Path.Combine(AppContext.BaseDirectory,"PhotographicRender.exe");
 using(var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5)))
 {
  var watch=Stopwatch.StartNew();var rejected=false;
  try{await PhotographicRender.RunAsync(fixture,Path.Combine(output,"fault-must-not-exist.png"),64,p=>{if(p.Stage!="process-started")throw new IOException("Intentional callback failure");},timeout.Token,script,fixture,host);}
  catch(IOException){rejected=watch.Elapsed<TimeSpan.FromSeconds(4);}
  catch(OperationCanceledException){}
  Check("Failed progress callback stops owned renderer without waiting for its pipes",rejected);
 }
 using(var cancel=new CancellationTokenSource(TimeSpan.FromMilliseconds(150)))
 {
  int? child=null;DateTime? childStarted=null;var stopped=false;try{await PhotographicRender.RunAsync(fixture,Path.Combine(output,"cancel-must-not-exist.png"),64,p=>{if(p.ProcessId is not null){child=p.ProcessId;childStarted=p.ProcessStartedUtc;}},cancel.Token,script,fixture,host);}catch(OperationCanceledException){stopped=true;}
  var retired=false;if(child is { } pid){try{using var process=Process.GetProcessById(pid);retired=process.HasExited||process.StartTime.ToUniversalTime()!=childStarted;}catch(ArgumentException){retired=true;}}
  Check("Cancellation exposes and retires the owned process identity",child is not null&&retired);
  Check("Cancellation stops the owned renderer and never reports a completed image",stopped&&!File.Exists(Path.Combine(output,"cancel-must-not-exist.png")));
 }
}
File.WriteAllText(Path.Combine(output,"results.json"),JsonSerializer.Serialize(new{Passed=failed==0,Failed=failed,Checks=checks.Count,Results=checks},new JsonSerializerOptions{WriteIndented=true}));return failed==0?0:1;
