using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

internal static partial class RelightProduction
{
 internal static bool GATE_RELIGHT=true;
 internal static int uRelightSeam=3;
 internal static float dot(Vector3 a,Vector3 b)=>Vector3.Dot(a,b);
 internal static float max(float a,float b)=>MathF.Max(a,b);
 internal static Vector3 max(Vector3 a,Vector3 b)=>Vector3.Max(a,b);
 internal static float min(float a,float b)=>MathF.Min(a,b);
 internal static float smoothstep(float a,float b,float x){var t=Math.Clamp((x-a)/(b-a),0,1);return t*t*(3-2*t);}
 internal static float clamp(float x,float lo,float hi)=>Math.Clamp(x,lo,hi);
}

internal static class Program
{
 static bool Near(float a,float b,float eps=2e-6f)=>float.IsFinite(a)&&MathF.Abs(a-b)<=eps;
 static bool Near(Vector3 a,Vector3 b,float eps=2e-6f)=>Near(a.X,b.X,eps)&&Near(a.Y,b.Y,eps)&&Near(a.Z,b.Z,eps);
 static Vector3 Old(Vector3 lm,float sun,float vis)
 {
  var lum=Vector3.Dot(lm,new(.2126f,.7152f,.0722f));
  return lm*(lum>1e-5f?Math.Clamp((lum-Vector3.Dot(new(sun),new(.2126f,.7152f,.0722f))*vis)/lum,0,1):0);
 }
 public static int Main(string[] args)
 {
  var checks=new List<object>();var failed=0;
  void Check(string name,bool passed,object? details=null){checks.Add(new{Name=name,Passed=passed,Details=details});if(!passed){failed++;Console.WriteLine("FAIL: "+name);}}
  float V(float lum,float ambient,float sun,float live,float low,float high,float reach)=>RelightProduction.traceRelightVisibility(lum,ambient,sun,live,low,high,reach);
  Vector3 R(Vector3 lm,Vector3 ambient,float sun,float vis)=>RelightProduction.traceBakedRemainder(lm,ambient,new(sun),1,vis);
  var edge=R(new(.4f),new(.12f),.8f,1);
  Check("Baked-shadow/live-sun mismatch retains ambient rather than a black outline",Near(edge,new(.12f)),new{Actual=edge.X,Expected=.12f});
  var floor=R(new(.5f,.3f,.2f),new(.2f,.16f,.12f),1,1);
  Check("Directional baked ambient floor survives independently in all colour channels",floor.X>=.2f&&floor.Y>=.16f&&floor.Z>=.12f);
  Check("Contact shading retains thirty percent of the bake even with no directional floor",Near(R(new(.4f),Vector3.Zero,1,1),new(.12f)));
  Check("A zero recorded-sun contribution preserves the original bake",Near(R(new(.7f,.4f,.2f),Vector3.Zero,0,1),new(.7f,.4f,.2f)));
  Check("A dark bake and no ambient stays finite and black",Near(R(Vector3.Zero,Vector3.Zero,1,1),Vector3.Zero));
  RelightProduction.uRelightSeam=2;
  Check("Bake shadow limits direct-sun removal despite a fully lit geometric ray",Near(V(.4f,.1f,.8f,1,.2f,1.1f,1),.25f));
  Check("Bright bake near an occluded ray removes stale direct sun within reachable sun",Near(V(1.2f,.2f,.8f,0,.3f,1.4f,1),.75f));
  Check("A fully covered neighbourhood cannot infer source sun from brightness",Near(V(1.2f,.2f,.8f,0,.3f,1.4f,0),0));
  Check("Zero source irradiance preserves measured visibility",Near(V(.4f,.1f,0,.37f,.2f,1,1),.37f));
  RelightProduction.uRelightSeam=3;
  Check("Ambient dip floor limits source subtraction at contact edges",Near(V(.6f,.1f,.5f,1,.5f,.9f,1),.48f));
  // Legacy and no-custom-sun controls cover colours, black texels, visibilities,
  // low-light threshold boundaries and many source-sun strengths.
  var parity=0;var cases=0;
  foreach(var custom in new[]{false,true})foreach(var mode in new[]{0,1,2,3})
  {
   if(custom&&mode!=0)continue;
   RelightProduction.GATE_RELIGHT=custom;RelightProduction.uRelightSeam=mode;
   foreach(var lm in new[]{Vector3.Zero,new Vector3(.000001f),new Vector3(.4f),new Vector3(.8f,.3f,.1f)})
   foreach(var sun in new[]{0f,.2f,.8f,2f})foreach(var vis in new[]{0f,.25f,1f})
   {
    cases++;if(R(lm,new(.8f),sun,vis).Equals(Old(lm,sun,vis)))parity++;
    Check($"Legacy/no-custom-sun visibility is unchanged ({custom}/{mode}/{cases})",Near(V(.4f,.1f,sun,vis,.2f,1,1),vis));
   }
  }
  Check("Disabling custom-sun relighting or the seam guard exactly preserves legacy arithmetic",parity==cases,new{Passed=parity,Total=cases});
  RelightProduction.GATE_RELIGHT=true;
  RelightProduction.uRelightSeam=1;
  Check("Seam diagnostic mode zeroes no more than bake permits",Near(V(.4f,.1f,.8f,1,.2f,1.1f,1),.25f));
  RelightProduction.uRelightSeam=2;
  Check("Reach guard prevents unsupported bright-bake subtraction",Near(V(1.2f,.2f,.8f,0,.3f,1.4f,0),0));
  RelightProduction.uRelightSeam=3;
  var random=new Random(521558);var finite=true;var preserves=true;
  for(var i=0;i<10000;i++)
  {
   var lm=new Vector3((float)random.NextDouble()*3,(float)random.NextDouble()*3,(float)random.NextDouble()*3);
   var ambient=lm*(float)random.NextDouble();var sun=(float)random.NextDouble()*3;var live=(float)random.NextDouble();
   var v=V(Vector3.Dot(lm,new(.2126f,.7152f,.0722f)),Vector3.Dot(ambient,new(.2126f,.7152f,.0722f)),sun,live,0,3,live);
   var r=R(lm,ambient,sun,v);
   finite&=float.IsFinite(v)&&v>=0&&v<=1&&float.IsFinite(r.X)&&float.IsFinite(r.Y)&&float.IsFinite(r.Z);
   preserves&=r.X>=ambient.X-2e-6f&&r.Y>=ambient.Y-2e-6f&&r.Z>=ambient.Z-2e-6f&&r.X>=lm.X*.3f-2e-6f&&r.Y>=lm.Y*.3f-2e-6f&&r.Z>=lm.Z*.3f-2e-6f;
  }
  Check("Ten thousand finite fixtures keep visibility valid and lighting finite",finite);
  Check("Ten thousand fixtures retain ambient and bounded contact illumination",preserves);
  // The sky share: a surface keeps the sky's light, the sun leaves with its own colour, and a texel too dim for sun and sky together was never sunlit.
  RelightProduction.uRelightSeam=4;var Y=new Vector3(.2126f,.7152f,.0722f);var warm=new Vector3(1.25f,.95f,.8f);var unit=Vector3.Dot(warm,Y);
  Vector3 Sky(Vector3 lm,float facing,float vis=1)=>RelightProduction.traceBakedRemainder(lm,Vector3.Zero,warm*facing,facing,vis);
  float Share(Vector3 lm,Vector3 rest)=>Vector3.Dot(rest,Y)/Vector3.Dot(lm,Y);
  var sunlit=warm+new Vector3(.35f,.55f,.52f);var faced=Sky(sunlit,1);
  Check("A sunlit surface that faced the sun is left with its own sky light",Near(Vector3.Dot(faced,Y),Vector3.Dot(sunlit,Y)-unit,2e-3f),new{Left=Vector3.Dot(faced,Y)});
  Check("What stays has the colour of the shade, not of the sun",Near(faced.Z/faced.X,.52f/.35f,.02f),new{faced.X,faced.Y,faced.Z});
  Check("A wall as bright as the grazing sun alone keeps nearly all of its light",Share(new(.38f),Sky(new(.38f),.35f))>.85f,new{Share=Share(new(.38f),Sky(new(.38f),.35f))});
  Check("Shade darker than the sky's light is untouched",Near(Sky(new(.2f,.3f,.3f),.35f),new(.2f,.3f,.3f)));
  Check("Nothing changes where no sun reached",Near(Sky(sunlit,1,0),sunlit));
  var steps=true;var before=Vector3.Dot(Sky(new(.01f),.35f),Y);for(var v=.02f;v<2;v+=.01f){var now=Vector3.Dot(Sky(new(v),.35f),Y);steps&=now>=before-1e-5f&&now-before<.0101f;before=now;}
  Check("No jump at any brightness",steps);
  RelightProduction.uRelightSeam=4;var jump=0f;var last=V(.3f,0,.35f,1,.3f,.3f,1);for(var v=.301f;v<.6f;v+=.001f){var now=V(v,0,.35f,1,v,v,1);jump=MathF.Max(jump,MathF.Abs(now-last));last=now;}
  Check("The visibility removed has no step where an even wall passes the sun's brightness",jump<.02f,new{Jump=jump});
  var bounded=true;
  for(var i=0;i<10000;i++)
  {
   var lm=new Vector3((float)random.NextDouble()*3+1e-4f,(float)random.NextDouble()*3+1e-4f,(float)random.NextDouble()*3+1e-4f);var facing=(float)random.NextDouble();var r=RelightProduction.traceBakedRemainder(lm,Vector3.Zero,warm*(facing*2),facing,(float)random.NextDouble());
   bounded&=r.X<=lm.X*1.0001f&&r.Y<=lm.Y*1.0001f&&r.Z<=lm.Z*1.0001f&&r.X>=0&&r.Y>=0&&r.Z>=0&&Vector3.Dot(r,Y)>=Vector3.Dot(lm,Y)*.2999f;
  }
  Check("Ten thousand coloured fixtures never gain light and keep the sky share",bounded);
  var source=File.ReadAllText(args[1]);
  // These are call-site checks in addition to numerical production-body tests:
  // both hybrid integrations must use the same corrected remainder arithmetic.
  var main=source.IndexOf("vec3 LMp=baked(",StringComparison.Ordinal);
  var coat=source.IndexOf("// White-world floor coat:",StringComparison.Ordinal);
  var coatEnd=source.IndexOf("if(uHybrid&&lmHit){",coat,StringComparison.Ordinal);
  Check("Main hybrid lighting calls the tested remainder helper",main>=0&&source.Substring(main,Math.Min(3000,source.Length-main)).Contains("traceBakedRemainder(",StringComparison.Ordinal));
  Check("White-floor reflection uses the same tested remainder helper",coat>=0&&coatEnd>=0&&source.Substring(coat,main>coat?main-coat:3000).Contains("traceBakedRemainder(",StringComparison.Ordinal));
  Check("No old unbounded main-hybrid subtraction remains",!Regex.IsMatch(source,@"float keep=lumLM>1e-5\?clamp\(\(lumLM-dot\(sunU,Y\)\*vOpaque\)/lumLM,0\.0,1\.0\):0\.0;"));
  var result=new{Passed=failed==0,Failed=failed,Checks=checks.Count,SourceSha256=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(args[1]))).ToLowerInvariant(),Scope="CPU execution of mechanically translated actual production GLSL helpers plus hybrid call-site checks; no GPU, full scene, or pixel-fidelity claim",Results=checks};
  File.WriteAllText(Path.Combine(args[0],"results.json"),JsonSerializer.Serialize(result,new JsonSerializerOptions{WriteIndented=true}));
  Console.WriteLine($"Trace relight arithmetic: {checks.Count-failed}/{checks.Count} passed");return failed==0?0:1;
 }
}
