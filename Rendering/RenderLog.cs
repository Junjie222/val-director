using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ValorantMvm;

// A render records the current unsaved state before GPU work starts. This is separate from delivery proofs: their established
// contracts stay intact, and a cancelled/failed render still leaves its settings. Assets are referenced, never embedded here.
sealed class RenderLog
{
 static readonly JsonSerializerOptions options=new(){WriteIndented=true};
 static readonly Lazy<object> build=new(()=>
 {
  var assembly=typeof(RenderLog).Assembly;var path=assembly.Location;
  return new{Assembly=assembly.GetName().Name,Version=assembly.GetName().Version?.ToString(),ModuleId=assembly.ManifestModule.ModuleVersionId,
   Sha256=File.Exists(path)?Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant():null,
   Runtime=System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription};
 });
 readonly JsonObject document;readonly JsonArray frames=new(),states=new();readonly Stopwatch clock=Stopwatch.StartNew();
 string? previousState;long lastCheckpointMs;
 public string PathName {get;}
 public string? Problem {get;private set;}
 RenderLog(string path,object settings)
 {
  PathName=Path.GetFullPath(path);if(File.Exists(PathName))throw new IOException("A render log already exists: "+PathName);
  document=new(){["Format"]="mvm-render-log-1",["Status"]="rendering",["Complete"]=false,["StartedUtc"]=DateTimeOffset.UtcNow,
   ["Build"]=Freeze(build.Value),["Settings"]=Freeze(settings),["EnvironmentOverrides"]=Freeze(EnvironmentOverrides()),
   ["CompositionStates"]=states,["Frames"]=frames,["CompletedFrames"]=0,
   ["Units"]="World and focus distances are centimetres; camera angles and horizontal FOV are degrees; replay time is milliseconds.",
   ["FrameSettings"]="Each frame references its evaluated CompositionStates entry. Settings.Project is the unsaved editor snapshot at render start, independent of later project saves. Null measured values were not available; they are not inferred from the image."};
  Write();
 }
 public static RenderLog Start(string path,object settings)=>new(path,settings);
 static JsonNode? Freeze(object? value)=>value is null?null:JsonSerializer.SerializeToNode(value);
 // Only switches explicitly consumed by the production renderers. Never collect arbitrary MVM_* variables: future integrations
 // may use that namespace for credentials or unrelated configuration. New render overrides must be opted in here deliberately.
 static readonly string[] renderOverrides=[
  "MVM_ABILITIES_OFF","MVM_ABILITY_COVERS_OFF","MVM_ABILITY_ORBS_OFF","MVM_ABILITY_POV_FX_OFF","MVM_ABILITY_POV_OFF","MVM_ABILITY_REALM_OFF","MVM_ABILITY_SHIELDS_OFF","MVM_ISO_PREPARED",
  "MVM_ACTOR_ROOT_AS_FEET","MVM_ACTOR_STATIC_POSE","MVM_AGENT_STATES_OFF","MVM_AK_SHOW_OPTIC","MVM_AUDIT_OFF",
  "MVM_ATMOSPHERE_DEBUG","MVM_ATMOSPHERE_NIGHT_LAMPS_OFF","MVM_ATMOSPHERE_OFF","MVM_ATMOSPHERE_TRACE_LAMPS_OFF",
  "MVM_CIRCLE_RIGID_SIGHT_COMPAT_OFF","MVM_EXPORT_PATHTRACE","MVM_EXPORT_SPP","MVM_GL_41","MVM_GL_46","MVM_GPU_ANISO_OFF","MVM_GPU_BATCH_OFF",
  "MVM_GPU_DISABLE_FRUSTUM_CULL","MVM_GPU_EXPORT_SSAA","MVM_GPU_HARDWARE_WPF","MVM_GPU_LEGACY_FLIP_V",
  "MVM_GPU_MSAA","MVM_GPU_NO_MIPMAPS","MVM_GPU_PREPASS","MVM_LIGHTMAP_DEBUG","MVM_MOVIE_LEGACY",
  "MVM_ISO_NATIVE_COVER_WALL","MVM_ISO_NATIVE_MATERIALS_OFF","MVM_ISO_ULT_NATIVE_OFF","MVM_JETT_FRESNEL_RIM",
  "MVM_NATIVE_INSPECT_OFF","MVM_NATIVE_MUZZLES_OFF","MVM_NATIVE_SIGHT_COMPAT_OFF","MVM_NATIVE_SMOKES_OFF","MVM_NATIVE_VFX_OFF","MVM_PLAYER_GUNS_OFF","MVM_PLAYERS_OFF","MVM_PLAYERS_ONLY_GUID",
  "MVM_PROFILE_FLAT_SHADER","MVM_PROFILE_FREEZE_VIEWMODEL","MVM_PROFILE_GL_CONTINUOUS","MVM_PROFILE_GPU_VIEWMODEL",
  "MVM_PROFILE_HIDE_VIEWMODEL","MVM_PROFILE_SKIP_WORLD","MVM_RELIGHT_OFF","MVM_RENDER_NO_VIEWMODEL","MVM_REYNA_ACTORS_OFF","MVM_REYNA_KIT_VFX_OFF","MVM_REYNA_TAR_OFF",
  "MVM_SHOT_EFFECTS_OFF","MVM_SKY_DOME_OFF","MVM_VFX_UNTRANSLATED_ON","MVM_SMOKE_LINEAR_BLEND_OFF","MVM_SOURCE_ACTOR_968",
  "MVM_SOURCE_ALPHA_OFF","MVM_SOURCE_COLOUR_OFF","MVM_SOURCE_FOG_OFF","MVM_SOURCE_IBL_OFF",
  "MVM_SOURCE_LIGHTMAPS_OFF","MVM_SOURCE_MRA_OFF","MVM_SOURCE_NORMALS_OFF","MVM_SOURCE_SHADOWS_OFF",
  "MVM_SOURCE_SUN_OFF","MVM_SOURCE_SURFACE_ALPHA_OFF","MVM_SOURCE_TEXTURES_OFF","MVM_SOURCE_VOLUME_OFF",
  "MVM_TRACE_ACTOR_OFF","MVM_TRACE_ADAPTIVE_OFF","MVM_TRACE_NOISE","MVM_TRACE_TRANSPORT_EVENTS","MVM_TRACE_BLOOM","MVM_TRACE_CULL_FLIP","MVM_TRACE_DEBUG_GREY",
  "MVM_TRACE_DENOISE","MVM_TRACE_FAST_BVH","MVM_TRACE_FOCUS_CM","MVM_TRACE_FOG_TINT","MVM_TRACE_FSTOP",
  "MVM_TRACE_GI","MVM_TRACE_GLASS_SHADOWS","MVM_TRACE_LAMPS_OFF","MVM_TRACE_LOCAL_STACK","MVM_TRACE_LOOK","MVM_TRACE_NEAR_CULL","MVM_TRACE_PACKED_TRIANGLES","MVM_TRACE_REGISTER_SHADOW","MVM_TRACE_REGISTER_TRAVERSAL","MVM_TRACE_SPECIALIZE",
  "MVM_TRACE_SHAFTS","MVM_TRACE_SHAFTS_G","MVM_TRACE_SHAFTS_MAX","MVM_TRACE_SHAFTS_ONLY",
  "MVM_TRACE_SKY_INDIRECT","MVM_TRACE_SKY_SCALE","MVM_TRACE_SKY_TINT","MVM_TRACE_SUN_ANGLE",
  "MVM_TRACE_SUN_INDIRECT","MVM_TRACE_SUN_SCALE","MVM_TRACE_SUN_TINT","MVM_TRACE_VIEWMODEL_OFF",
  "MVM_VFX_ALPHA_WRITE","MVM_VFX_DEPTH_SORT","MVM_VFX_FULL_MASK_OFF","MVM_VFX_HDR_COVERAGE_ALL","MVM_VFX_HDR_COVERAGE_OFF","MVM_VFX_KILL_ON_DEACTIVATE_OFF","MVM_VFX_REQUIRED_GATE","MVM_VIEWMODEL_FLAT_NORMALS","MVM_WALLPANEL_NORMAL_OFF","MVM_WALL_HITS_OFF"];
 static SortedDictionary<string,string> EnvironmentOverrides()
 {
  var result=new SortedDictionary<string,string>(StringComparer.Ordinal);
  foreach(var name in renderOverrides)if(Environment.GetEnvironmentVariable(name) is { } value)result[name]=value;
  return result;
 }
 public void Frame(int index,long timeMs,object frame,object composition,object? measurements=null)
 {
  var state=Freeze(composition)!;var text=state.ToJsonString();
  if(previousState!=text){states.Add(state);previousState=text;}
  frames.Add(new JsonObject{["Index"]=index,["TimeMs"]=timeMs,["CompositionState"]=states.Count-1,["Frame"]=Freeze(frame),["Measurements"]=Freeze(measurements)});
  document["CompletedFrames"]=frames.Count;
  // Keep useful progress if the process exits unexpectedly without writing the full growing log for every video frame.
  if(frames.Count==1||clock.ElapsedMilliseconds-lastCheckpointMs>=2000)Checkpoint();
 }
 public void Finish(string status,string? output=null,object? result=null,Exception? error=null)
 {
  document["Status"]=status;document["Complete"]=status=="complete";document["FinishedUtc"]=DateTimeOffset.UtcNow;
  document["ElapsedSeconds"]=clock.Elapsed.TotalSeconds;document["Output"]=output;
  document["Result"]=Freeze(result);if(error is not null)document["Error"]=new JsonObject{["Type"]=error.GetType().Name,["Message"]=error.Message};Checkpoint();
 }
 void Checkpoint()
 {
  try{Write();lastCheckpointMs=clock.ElapsedMilliseconds;Problem=null;}
  catch(Exception error)when(error is IOException or UnauthorizedAccessException){Problem="Render settings log could not be updated: "+error.Message;}
 }
 void Write()
 {
  Directory.CreateDirectory(Path.GetDirectoryName(PathName)!);var temp=PathName+"."+Guid.NewGuid().ToString("N")+".tmp";
  try{using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){JsonSerializer.Serialize(file,document,options);file.Flush(true);}File.Move(temp,PathName,true);}
  finally{if(File.Exists(temp))File.Delete(temp);}
 }
}
