using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// A replay-independent, immutable native character-hit source bundle. Selection-table entries,
// particle modules and scale curves are source data; the unavailable Blueprint predicates,
// normalized-damage input, random state and material graphs remain explicit reconstruction.
internal sealed class NativeHitPresentation
{
 internal const string Evidence="Native non-blood character-hit CDO tables, Cascade sprite modules, source art and distance/damage curves; viewer predicate, delivery clock, incoming-ray orientation, absent normalized-damage unity baseline and random stream are reconstructed. GreyTransmittance, dynamic material parameters, depth fade, refraction and full material graphs are approximated by the source texture/unlit-color translation.";
 // The prepared effects of the match's game version (hits/), else the app's own folder. Every file is checked against the folder's own list.
 const string SetFolder="hits";
 internal static string DataDirectory=>Environment.GetEnvironmentVariable("MVM_NATIVE_HIT_EFFECTS_DIR") is {Length:>0} p?p:EffectSets.FolderOf(SetFolder+"/native-vfx.json") is { } set?Path.Combine(set,SetFolder):Path.Combine(AppContext.BaseDirectory,"source-hit-effects");
 internal static bool Available=>Loaded().Value is not null;
 static readonly object bundledGate=new();static (string Folder,NativeHitPresentation? Value,Exception? Error)? bundled;
 // A folder that cannot be read leaves the plain hit marks on, and the reason in the trace.
 static (string Folder,NativeHitPresentation? Value,Exception? Error) Loaded()
 {
  lock(bundledGate)
  {
   var folder=DataDirectory;if(bundled is { } known&&known.Folder==folder)return known;
   if(!new[]{"native-vfx.json","manifest.json","confirmed-character-selector.json"}.All(f=>File.Exists(Path.Combine(folder,f))))return (bundled=(folder,null,null)).Value;
   try{return (bundled=(folder,new(folder),null)).Value;}
   catch(Exception error)when(error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException)
   {global::System.Diagnostics.Trace.TraceWarning("Prepared hit effects ignored: {0}",error.Message);return (bundled=(folder,null,error)).Value;}
  }
 }
 internal static NativeHitPresentation LoadBundled()=>Loaded() is {Value:{ } value}?value:throw new InvalidDataException("No hit effects are prepared.",Loaded().Error);
 internal sealed record Selection(string ParticlePath,string Table,string Regional,string Key,string DistanceCurve,string Orientation);
 internal sealed record HitSprite(NativeMuzzlePresentation.Sprite Sprite,double CameraOffsetCm,double[]? Dynamic);
 internal sealed record Frame(Selection? Selection,IReadOnlyList<HitSprite> Particles,Point3D OriginCm,Vector3D Normal,Vector3D Direction,double DistanceCm,double DistanceScale,double DamageScale,double Scale,long SourceTimeMs,string[] Diagnostics)
 {internal IReadOnlyList<NativeMuzzlePresentation.Sprite> Sprites=>Particles.Select(p=>p.Sprite).ToArray();}
 readonly NativeVfx vfx;readonly object sampleGate=new();
 readonly Dictionary<string,Selection> selections=new(StringComparer.Ordinal);
 readonly Dictionary<string,(double T,double V,string Mode,double Arrive,double Leave)[]> curves=new(StringComparer.Ordinal);
 readonly Dictionary<string,NativeMuzzlePresentation.Surface> surfaces=new(StringComparer.Ordinal);
 const string DamageCurve="/Game/Characters/_Core/Curve_HeadshotParticleScaleByNormalizedDamage";
 internal long MaximumLookbackMs {get;}
 internal int SystemCount=>vfx.SystemCount;
 internal int EnabledEmitterCount=>vfx.EmitterCount;
 internal int MaterialCount=>vfx.MaterialPaths.Count;
 internal int GreyTransmittanceMaterialCount {get;}
 internal int DynamicParameterModuleCount {get;}
 internal NativeHitPresentation(string directory)
 {
  var root=Path.GetFullPath(directory);var manifestBytes=Bounded(root,"manifest.json",16<<20);using var manifest=JsonDocument.Parse(manifestBytes);
  var files=new Dictionary<string,string>(StringComparer.Ordinal);
  foreach(var f in manifest.RootElement.GetProperty("files").EnumerateArray())
  {var file=f.GetProperty("file").GetString()!;var sha=f.GetProperty("sha256").GetString()!;Need(!files.TryGetValue(file,out var old)||old==sha,"conflicting source file pins");files[file]=sha;}
  var nativeBytes=Pinned(root,"native-vfx.json",NativeVfx.Text(manifest.RootElement,"native-vfx.json")??files.GetValueOrDefault("native-vfx.json")??"",16<<20);var selectorBytes=Pinned(root,"confirmed-character-selector.json",files.GetValueOrDefault("confirmed-character-selector.json")??"",1<<20);
  using var native=JsonDocument.Parse(nativeBytes);using var selector=JsonDocument.Parse(selectorBytes);
  var textureFiles=native.RootElement.GetProperty("materials").EnumerateObject().SelectMany(m=>NativeVfx.Field(m.Value,"textures").EnumerateObject()).Select(t=>NativeVfx.Text(t.Value,"file")).Where(f=>f is not null).Distinct(StringComparer.Ordinal);
  foreach(var f in textureFiles){Need(files.TryGetValue(f!,out var sha),"source texture manifest entry");Pinned(root,f!,sha!,32<<20);}
  vfx=new(root);
  foreach(var c in selector.RootElement.GetProperty("curves").EnumerateObject())
  {
   var keys=c.Value.GetProperty("Keys").EnumerateArray().Select(k=>(NativeVfx.Num(k,"Time"),NativeVfx.Num(k,"Value"),NativeVfx.Text(k,"InterpMode")??"RCIM_Linear",NativeVfx.Num(k,"ArriveTangent"),NativeVfx.Num(k,"LeaveTangent"))).OrderBy(k=>k.Item1).ToArray();
   Need(keys.Length>0&&keys.All(k=>double.IsFinite(k.Item1+k.Item2+k.Item4+k.Item5)),"finite native scale curve");curves.Add(c.Name,keys);
  }
  foreach(var table in new[]{"Non Blood Particles","Non-Blood 3P Particles"})foreach(var entry in selector.RootElement.GetProperty("selection_tables").GetProperty(table).EnumerateObject())
  {
   var path=NativeVfx.Package(NativeVfx.Text(entry.Value,"particle"));var distance=NativeVfx.Package(NativeVfx.Text(entry.Value,"distance_curve"));
   // A part whose effect was not made falls back to the body, a kill to the plain hit (Select).
   if(path is null||vfx.System(path) is not { } made||!OneShot(made)||distance is null||!curves.ContainsKey(distance))continue;
   var regional=entry.Name.StartsWith("Head",StringComparison.Ordinal)?"headshot":entry.Name.StartsWith("Leg",StringComparison.Ordinal)?"legshot":"normal";
   selections.Add(table+"|"+entry.Name,new(path,table,regional,entry.Name,distance,NativeVfx.Text(entry.Value,"orientation")??""));
  }
  Need(Select("normal",false,true) is not null&&Select("normal",false,false) is not null,"the plain body hit, in the shooter's view and in the others'");
  double longest=0;
  foreach(var path in selections.Values.Select(s=>s.ParticlePath).Distinct(StringComparer.Ordinal))foreach(var e in vfx.System(path)!.Emitters)longest=Math.Max(longest,e.Delay+NativeVfx.Field(e.Spawn,"BurstList").EnumerateArray().Max(b=>NativeVfx.Num(b,"Time"))+e.MaxLife);
  MaximumLookbackMs=(long)Math.Ceiling(longest*1000);
  GreyTransmittanceMaterialCount=vfx.MaterialPaths.Count(p=>NativeVfx.Text(vfx.MaterialData(p)!.Value,"blend")?.Contains("GreyTransmittance",StringComparison.Ordinal)==true);
  DynamicParameterModuleCount=vfx.SystemPaths.SelectMany(p=>vfx.System(p)!.Emitters).Sum(e=>e.Modules.Count(m=>NativeVfx.ModuleType(m)=="ParticleModuleParameterDynamic"));
 }
 // Finite one-shot sprites only: a hit has no end event that could stop anything else.
 static bool OneShot(NativeVfx.ParticleSystemData system)=>system.Emitters.Length>0&&system.Emitters.All(e=>e.Kind=="sprite"&&e.Loops==1&&double.IsFinite(e.MaxLife)&&e.MaxLife>0&&NativeVfx.Field(e.Spawn,"BurstList") is {ValueKind:JsonValueKind.Array} bursts&&bursts.GetArrayLength()>0);
 static void Need(bool value,string message){if(!value)throw new InvalidDataException("Native character-hit source is inconsistent: "+message);}
 static byte[] Bounded(string root,string relative,int limit)
 {
  var path=Path.GetFullPath(Path.Combine(root,relative));Need(path.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase),"file escaped source bundle");
  var info=new FileInfo(path);Need(info.Exists&&info.Length>0&&info.Length<=limit,"bounded source file "+relative);return File.ReadAllBytes(path);
 }
 static byte[] Pinned(string root,string relative,string sha,int limit)
 {
  var bytes=Bounded(root,relative,limit);Need(Convert.ToHexString(SHA256.HashData(bytes)).Equals(sha,StringComparison.OrdinalIgnoreCase),"hash "+relative);return bytes;
 }
 internal Selection Select(string regional,bool killed,bool shooterView)
 {
  var family=regional.Equals("headshot",StringComparison.OrdinalIgnoreCase)?"Head":regional.Equals("legshot",StringComparison.OrdinalIgnoreCase)?"Leg":"Body";
  var table=(shooterView?"Non Blood Particles":"Non-Blood 3P Particles")+"|";
  return (killed?selections.GetValueOrDefault(table+family+"Kill")??selections.GetValueOrDefault(table+"BodyKill"):null)??selections.GetValueOrDefault(table+family+"Damage")??selections.GetValueOrDefault(table+"BodyDamage")!;
 }
 internal double EvaluateDamageScale(double normalizedDamage)
 {if(!double.IsFinite(normalizedDamage))throw new ArgumentOutOfRangeException(nameof(normalizedDamage));return curves.TryGetValue(DamageCurve,out var curve)?NativeVfx.EvalCurve(curve,normalizedDamage,1):1;}
 internal double EvaluateDistanceScale(string regional,double distanceCm)
 {if(!double.IsFinite(distanceCm)||distanceCm<0)throw new ArgumentOutOfRangeException(nameof(distanceCm));return NativeVfx.EvalCurve(curves[Select(regional,false,true).DistanceCurve],distanceCm,1);}
 internal Frame Sample(ShotEvents.Shot shot,ShotEvents.Impact impact,long timeMs,Point3D eye,bool shooterView,double? normalizedDamage=null,Point3D? onBody=null)
 {
  var point=onBody??impact.PointCm;var selection=impact.VictimPlayer>=0?Select(impact.Regional,impact.Killed,shooterView):null;var distance=(eye-point).Length;
  var direction=ShotEvents.GetPaths(shot).FirstOrDefault(p=>p.Impacts.Contains(impact))?.Direction??shot.Direction;
  var distanceScale=selection is null?1:NativeVfx.EvalCurve(curves[selection.DistanceCurve],distance,1);
  var damageScale=impact.Regional.Equals("headshot",StringComparison.OrdinalIgnoreCase)?EvaluateDamageScale(normalizedDamage??1):1;
  var scale=distanceScale*damageScale;
  var diagnostics=new List<string>{"viewer branch inferred: active shooter POV selects Non Blood; other/free views select Non-Blood 3P (Blueprint bytecode unavailable)","orientation Direction inferred from the linked recorded attack vector; native damage-direction payload unavailable","attachment fixed at the recorded damage point; native bone-relative attachment payload unavailable","distance curve sampled from current render-camera distance on each seek; native activation-time viewer/scale unavailable","source clock uses the exported delivery timestamp; native activation timestamp unavailable","native random state unavailable: deterministic source-bounded particle stream","source texture/unlit-color material translation; GreyTransmittance, dynamic graph inputs, depth fade, refraction and full graph/LUT behavior not reproduced"};
  if(normalizedDamage is null&&impact.Regional.Equals("headshot",StringComparison.OrdinalIgnoreCase))diagnostics.Add("normalized-damage input unavailable: native curve unity endpoint baseline (1), no guessed damage divisor");
  if(selection is null||timeMs<shot.TimeMs||timeMs-shot.TimeMs>=MaximumLookbackMs)return new(selection,[],point,impact.Normal,direction,distance,distanceScale,damageScale,scale,shot.TimeMs,diagnostics.ToArray());
  var system=vfx.System(selection.ParticlePath)!;var sourceFrame=SourceFrame(direction,point,scale);var simulation=WorldAcceleration(system,sourceFrame);var particles=new List<HitSprite>();
  lock(sampleGate)using(NativeVfx.EnterAudit(false))using(EffectLooks.Classic())
  {
   foreach(var p in vfx.Evaluate(simulation,(timeMs-shot.TimeMs)/1000d,shot.EffectId,frame:_=>sourceFrame))
   {
    if(p.Surface is not{} s||p.A<=.001)continue;var material=vfx.MaterialData(s.Material)!.Value;var key="hit:"+s.Material+"|"+s.Key;
    if(!surfaces.TryGetValue(key,out var surface))surfaces[key]=surface=new(key,s.Material,s.Blend,s.Width,s.Height,s.Bgra,s.Emissive,s.Opacity,material);
    var offset=p.Position+(Vector3D)p.Drift;var width=Math.Abs(p.Size.X)*scale;var height=(p.Alignment.EndsWith("PSA_Rectangle",StringComparison.Ordinal)||p.Alignment.EndsWith("PSA_Velocity",StringComparison.Ordinal)?Math.Abs(p.Size.Y):Math.Abs(p.Size.X))*scale;
    if(width<=0||height<=0)continue;
    // World-space emitters store their birth-rotated velocity in world axes; local
    // emitters retain emitter axes for the projection's native velocity alignment.
    var velocity=p.Emitter.LocalSpace?p.Velocity:sourceFrame.Transform(p.Velocity);
    var sprite=new NativeMuzzlePresentation.Sprite(surface,selection.ParticlePath,p.Emitter.Name,"recorded damage point",false,p.Emitter.LocalSpace,p.Alignment,p.AxisLock,p.Emitter.RotationDeg,new(offset.X*scale,-offset.Y*scale,offset.Z*scale),new(velocity.X,-velocity.Y,velocity.Z),width,height,p.PivotU,p.PivotV,p.Rotation,p.R*s.Emissive*s.Tint.X,p.G*s.Emissive*s.Tint.Y,p.B*s.Emissive*s.Tint.Z,Math.Clamp(p.A*s.Opacity,0,1),p.Columns,p.Rows,p.Frame,p.Next,p.FrameBlend,NativeVfx.Text(p.Emitter.Required,"InterpolationMethod")??"PSUVIM_None",p.FlipU,p.FlipV,p.Age,p.Life,true);
    particles.Add(new(sprite,p.CameraOffset,p.Dynamic));
   }
  }
  if(system.Emitters.Any(e=>e.Modules.Any(m=>NativeVfx.ModuleType(m)=="ParticleModuleParameterDynamic")))diagnostics.Add("source ParticleModuleParameterDynamic values evaluated and retained; material-graph consumption unsupported");
  if(!ReferenceEquals(simulation,system))diagnostics.Add("source bAlwaysInWorldSpace acceleration tables transformed into the fixed impact birth frame");
  return new(selection,particles,point,impact.Normal,direction,distance,distanceScale,damageScale,scale,shot.TimeMs,diagnostics.ToArray());
 }
 // NativeVfx's generic module evaluator assumes emitter-frame acceleration. Preserve the
 // character hit modules' explicit world-space flag without changing the ability evaluator.
 // The same hit is drawn for many frames, so its translated system is kept.
 static NativeVfx.ParticleSystemData WorldAcceleration(NativeVfx.ParticleSystemData system,Matrix3D frame){frame.OffsetX=frame.OffsetY=frame.OffsetZ=0;return turned.For(system,frame,TurnAcceleration);}
 static readonly TurnedSystems turned=new();
 static NativeVfx.ParticleSystemData TurnAcceleration(NativeVfx.ParticleSystemData system,Matrix3D frame)
 {
  var changed=false;frame.OffsetX=frame.OffsetY=frame.OffsetZ=0;Need(frame.HasInverse,"invertible hit frame");frame.Invert();
  var emitters=system.Emitters.Select(e=>
  {
   var modules=e.Modules.Select(module=>
   {
    if(NativeVfx.ModuleType(module)!="ParticleModuleAcceleration")return module;var properties=NativeVfx.Field(module,"properties");
    if(NativeVfx.Field(properties,"bAlwaysInWorldSpace").ValueKind!=JsonValueKind.True)return module;
    Need(e.RotationDeg.LengthSquared<1e-9,"world acceleration with nonzero emitter rotation needs a dedicated translation");
    var copy=JsonNode.Parse(module.GetRawText())!;var table=copy["properties"]!["Acceleration"]!["Table"]!;var values=table["Values"]!.AsArray();var stride=(int?)table["EntryStride"]??3;
    Need((stride is 3 or 6)&&values.Count%stride==0,"vector acceleration distribution table");
    if(stride==6)
    {
     // These native gravity ranges vary on one source axis. Rotating their two
     // endpoints must retain one scalar variate, rather than create independent
     // random X/Y/Z forces in the impact frame.
     for(var row=0;row<values.Count;row+=stride)Need(Enumerable.Range(0,3).Count(axis=>Math.Abs((double)values[row+axis]!-(double)values[row+3+axis]!)>1e-9)<=1,"world acceleration with multiple independently varying axes needs dedicated sampling");
     table["LockFlag"]=4;
    }
    for(var i=0;i<values.Count;i+=3)
    {
     var value=frame.Transform(new Vector3D((double)values[i]!, (double)values[i+1]!, (double)values[i+2]!));
     values[i]=value.X;values[i+1]=value.Y;values[i+2]=value.Z;
    }
    copy["properties"]!["bAlwaysInWorldSpace"]=false;changed=true;return JsonSerializer.SerializeToElement(copy);
   }).ToArray();
   return e with{Modules=modules};
  }).ToArray();
  return changed?system with{Emitters=emitters}:system;
 }
 // The fixed owner transform in UE axes includes the native runtime scale.
 static Matrix3D SourceFrame(Vector3D forward,Point3D origin,double scale)
 {
  forward.Normalize();var right=Vector3D.CrossProduct(forward,Math.Abs(forward.Z)>.99?new(0,1,0):new(0,0,1));right.Normalize();var up=Vector3D.CrossProduct(right,forward);up.Normalize();
  Vector3D Ue(Vector3D v)=>new(v.X,-v.Y,v.Z);var x=Ue(forward)*scale;var y=Ue(right)*scale;var z=Ue(up)*scale;
  return new(x.X,x.Y,x.Z,0,y.X,y.Y,y.Z,0,z.X,z.Y,z.Z,0,origin.X,-origin.Y,origin.Z,1);
 }
}
