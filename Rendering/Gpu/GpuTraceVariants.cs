using System.Diagnostics;
using OpenTK.Graphics.OpenGL4;

namespace ValorantMvm;

// Render speed. Each traced sample runs a program compiled for the features it can reach: dust, sunbeams, atmosphere, white world,
// placed lights, relight and the material kinds present this frame. A feature that is off compiles out instead of being skipped by a
// uniform, so the values and the random sequence are unchanged and the image is byte-identical; the NVIDIA compiler simply produces a
// much faster program from the smaller source (measured about 2x on top of the shared traversal stack).
// MVM_TRACE_SPECIALIZE=0 keeps one program with every feature behind uniforms.
// A variant is looked up by its defines (TraceVariantKey); the kernel source is composed only when one is compiled. With
// ARB/KHR_parallel_shader_compile the driver compiles in the background and the GL thread polls for completion between UI frames instead
// of blocking; MVM_TRACE_PARALLEL_COMPILE=0 compiles in place as before. The live Rendered viewport also draws with an already compiled
// wider variant (fewer features compiled out) while the exact one compiles; exports always wait for the exact variant.
sealed partial class GpuWorldRenderer
{
 internal readonly record struct TraceFeatures(bool Dust,bool Shafts,bool Atmosphere,bool WhiteWorld,bool ObjectLights,bool Relight,int MaterialKinds,bool LowNoise);
 // Prefix = sampling, sky dome, pass and adaptive defines; Off = compiled-out bits in TraceOffNames order.
 internal readonly record struct TraceVariantKey(string Prefix,int Off,bool LowNoise);
 static readonly string[] TraceOffNames=["MVM_NO_DUST","MVM_NO_SHAFT","MVM_NO_ATMOSPHERE","MVM_NO_WHITE","MVM_NO_OBJECTS","MVM_NO_RELIGHT","MVM_NO_SMOKE","MVM_NO_FX78","MVM_NO_PARTICLES","MVM_PACKED_ONLY"];
 internal const int TracePackedOnlyBit=1<<9;
 // Material kinds as MatRecord writes them at float 12 (kind 9 = native smoke). Kinds 0-4 and 10 are world surfaces and always compiled.
 internal static int TraceKindBit(float kind)=>kind is >=0 and <31&&kind==MathF.Floor(kind)?1<<(int)kind:-1;// an unknown kind keeps every kind compiled
 internal static int TraceOffBits(TraceFeatures f,bool specialize,bool packedTriangles)
 {
  if(!specialize)return 0;var bits=0;var i=0;void B(bool off){if(off)bits|=1<<i;i++;}
  B(!f.Dust);B(!f.Shafts);B(!f.Atmosphere);B(!f.WhiteWorld);B(!f.ObjectLights);B(!f.Relight);B((f.MaterialKinds&(1<<9))==0);B((f.MaterialKinds&(3<<7))==0);B((f.MaterialKinds&(3<<5))==0);B(packedTriangles);return bits;
 }
 static string TraceOffDefines(int off,bool lowNoise)
 {
  var d=new System.Text.StringBuilder("\n");for(var i=0;i<TraceOffNames.Length;i++)if((off>>i&1)!=0)d.Append("#define ").Append(TraceOffNames[i]).Append('\n');
  if(lowNoise)d.Append("#define MVM_LOW_NOISE\n");return d.ToString();
 }
 internal static string TraceFeatureDefines(TraceFeatures f,bool specialize,bool packedTriangles)=>TraceOffDefines(TraceOffBits(f,specialize,packedTriangles),f.LowNoise);
 // A compiled variant can draw a frame that needs `need` when it compiles out nothing the frame reaches and shares every other define.
 internal static bool TraceVariantCovers(TraceVariantKey have,TraceVariantKey need)=>have.Prefix==need.Prefix&&have.LowNoise==need.LowNoise&&(have.Off&~need.Off)==0;
 internal static string ComposeTraceSource(TraceVariantKey key)=>TraceCommon+key.Prefix+TraceOffDefines(key.Off,key.LowNoise)+TraceShaderSource;
 // Checks: the source the previous build composed on every sample, to prove a key composes the same program.
 internal static string PerSampleTraceSourceForChecks(string prefix,TraceFeatures f,bool specialize,bool packedTriangles)=>TraceCommon+prefix+TraceFeatureDefines(f,specialize,packedTriangles)+TraceShaderSource;
 // Every atmosphere uniform the trace kernel reads is zero or off unless one of these holds.
 internal static bool TraceAtmosphereReachable(AtmosphereFrame a)=>a.Active||a.Night>0||a.Flash>0||a.Rain>0||a.Wetness>0||a.Wet||a.RainOn;
 // The count SetObjectLights uploads as uObjectLights (screens that may light count too; a black picture adds none).
 internal static int ObjectLightCount(CompositionSettings settings,long time)=>Math.Min(SceneObjects.MaxLights,SceneObjects.At(settings,time).Count(o=>o.Object.IsLight&&o.Object.Intensity>0||o.Object.Screen is {On:true,Light:>0,Brightness:>0}));
 internal static string TraceSourceForChecks=>TraceCommon+TraceShaderSource;
 sealed class TraceVariantBuild(int shader,int program,string defines)
 {public int Shader=shader;public readonly int Program=program;public readonly string Defines=defines;public bool Ready;public readonly Stopwatch Clock=Stopwatch.StartNew();}
 int traceMaterialKinds,traceWorldMaterialKinds;string traceVariantDefines="";double traceCompileMs;bool traceParallelCompile,traceParallelSupported;TraceVariantBuild? traceChunkVariant;
 readonly Dictionary<TraceVariantKey,TraceVariantBuild> traceVariants=[];
 // Checks: compiles started, sources composed, the longest single GL-thread stall a variant compile caused, and the background compile time.
 internal int TraceVariantCompiles {get;private set;}internal double MaxTraceCompileStallMs {get;private set;}internal double TraceCompileWallMs {get;private set;}internal int TraceFallbackSamples {get;private set;}internal int TraceVariantWaits {get;private set;}
 internal bool TraceParallelCompile=>traceParallelCompile;
 internal string[] TraceVariantsForChecks=>[..traceVariants.Select(p=>$"{(p.Value.Ready?"ready":"compiling")} {p.Key.Prefix.Length}:{p.Key.Prefix.GetHashCode():X8} off={p.Key.Off:X} low={p.Key.LowNoise}")];
 // Checks: an unused constant in the variant prefix (8 hex digits) gives fresh keys and defeats the driver's shader cache, so a check sees
 // a cold compile; the wide flag draws every sample with the wide variant the live viewport falls back to.
 internal static string? TraceVariantSaltForChecks;internal static bool WideTraceVariantForChecks;
 // MVM_TRACE_SEED=<uint>: check-only random-sequence salt, to measure seed noise (two renders that differ only in their samples).
 static string TraceSeedSalt=>uint.TryParse(Environment.GetEnvironmentVariable("MVM_TRACE_SEED"),out var salt)&&salt!=0?$"#define MVM_SEED_SALT {salt}u\n":"";
 static string TraceVariantSalt=>TraceVariantSaltForChecks is { } salt?$"const uint mvmCheckSalt=0x{salt[..8]}u;\n":"";
 internal bool SetParallelCompileForChecks(bool on){var old=traceParallelCompile;traceParallelCompile=on&&traceParallelSupported;return old;}
 internal void ResetTraceCompileStatsForChecks(){TraceVariantCompiles=0;MaxTraceCompileStallMs=TraceCompileWallMs=0;TraceFallbackSamples=TraceVariantWaits=0;}
 // Checks: traversal defaults of the previous build (stack descent, stack shadow rays, near culling) as a same-process control.
 internal (bool Register,bool RegisterShadow,bool NearCull) SetTraceTraversalForChecks(bool register,bool registerShadow,bool nearCull)
 {var old=(traceRegisterTraversal,traceRegisterShadow,traceNearCull);traceRegisterTraversal=traceFastBvh&&register;traceRegisterShadow=traceFastBvh&&registerShadow;traceNearCull=traceFastBvh&&nearCull;return old;}
 void StartParallelCompile(HashSet<string> extensions)
 {
  traceParallelSupported=extensions.Contains("GL_ARB_parallel_shader_compile")||extensions.Contains("GL_KHR_parallel_shader_compile");
  traceParallelCompile=traceParallelSupported&&Environment.GetEnvironmentVariable("MVM_TRACE_PARALLEL_COMPILE")!="0";
  if(!traceParallelCompile)return;
  if(extensions.Contains("GL_ARB_parallel_shader_compile"))GL.Arb.MaxShaderCompilerThreads(0xFFFFFFFFu);else GL.Khr.MaxShaderCompilerThreads(0xFFFFFFFFu);
 }
 TraceVariantBuild StartVariant(TraceVariantKey key)
 {
  var clock=Stopwatch.StartNew();var source=ComposeTraceSource(key);
  var defines=string.Join(',',source.Split('\n').Where(l=>l.StartsWith("#define MVM_",StringComparison.Ordinal)).Select(l=>l[8..].Trim()));
  var s=GL.CreateShader(ShaderType.ComputeShader);GL.ShaderSource(s,source);GL.CompileShader(s);var p=GL.CreateProgram();GL.AttachShader(p,s);GL.LinkProgram(p);
  var build=new TraceVariantBuild(s,p,defines);traceVariants[key]=build;TraceVariantCompiles++;Stall(clock);return build;
 }
 void Stall(Stopwatch clock){var ms=clock.Elapsed.TotalMilliseconds;traceCompileMs+=ms;MaxTraceCompileStallMs=Math.Max(MaxTraceCompileStallMs,ms);}
 // True when the program can be used. Without wait, a background compile that is still running returns false at once.
 bool VariantReady(TraceVariantKey key,TraceVariantBuild build,bool wait)
 {
  if(build.Ready)return true;
  const int CompletionStatus=0x91B1;// GL_COMPLETION_STATUS_ARB/KHR
  if(!wait&&traceParallelCompile){GL.GetProgram(build.Program,(GetProgramParameterName)CompletionStatus,out int done);if(done==0)return false;}
  var clock=Stopwatch.StartNew();
  try
  {
   GL.GetShader(build.Shader,ShaderParameter.CompileStatus,out var ok);if(ok==0)throw new InvalidOperationException("Path tracer shader rejected: "+GL.GetShaderInfoLog(build.Shader));
   GL.GetProgram(build.Program,GetProgramParameterName.LinkStatus,out var linked);if(linked==0)throw new InvalidOperationException("Path tracer program rejected: "+GL.GetProgramInfoLog(build.Program));
  }
  catch{traceVariants.Remove(key);GL.DeleteShader(build.Shader);GL.DeleteProgram(build.Program);throw;}
  finally{Stall(clock);}
  GL.DeleteShader(build.Shader);build.Shader=0;build.Ready=true;TraceCompileWallMs+=build.Clock.Elapsed.TotalMilliseconds;return true;
 }
 // The program for this sample, or null while it compiles (the caller retries on a later UI frame). A chunked sample keeps its program.
 TraceVariantBuild? TraceVariant(TraceVariantKey key,bool interactive)
 {
  if(interactive&&traceChunkRow>0&&traceChunkVariant is {Ready:true} pinned)return pinned;
  if(!traceVariants.TryGetValue(key,out var build))build=StartVariant(key);
  if(VariantReady(key,build,!traceParallelCompile))return build;
  TraceVariantWaits++;if(!interactive)return null;
  TraceVariantBuild? wider=null;var widerBits=-1;
  foreach(var (k,v) in traceVariants.ToArray())
  {
   var bits=System.Numerics.BitOperations.PopCount((uint)k.Off);
   if(bits>widerBits&&TraceVariantCovers(k,key)&&VariantReady(k,v,false)){wider=v;widerBits=bits;}
  }
  if(wider is not null)TraceFallbackSamples++;return wider;
 }
 // The live viewport prepares one wide variant (only packed triangles compiled out) in the background, so turning on a feature or
 // scrubbing into a smoke, ability or particle window draws at once while its own variant compiles.
 void PrepareWideTraceVariant(TraceVariantKey key)
 {
  if(!traceParallelCompile||key.Off==0)return;var wide=key with{Off=key.Off&TracePackedOnlyBit};
  if(!traceVariants.ContainsKey(wide))StartVariant(wide);
 }
}
