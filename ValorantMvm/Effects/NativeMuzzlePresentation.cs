using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// A declared source sprite subset: source texture pixels, native burst counts and
// distribution/curve tables. This does not execute Cascade or the native shader graph.
internal sealed class NativeMuzzlePresentation
{
 internal const string MaterialManifestSha256="be5fa1ad743f653c1d30d679126e692e553de4ff73d505ace70d39bfe87844d5";
 internal sealed record Surface(string Key,string NativeMaterial,string NativeBlend,int Width,int Height,byte[] Bgra,double Emissive,double Opacity,JsonElement Native)
 {internal bool Rotate90=>Native.TryGetProperty("switches",out var switches)&&switches.TryGetProperty("Rotate90",out var rotate)&&rotate.ValueKind==JsonValueKind.True;}
 internal sealed record Sprite(Surface Surface,string NativeParticle,string NativeEmitter,string AttachPoint,bool AttachToVfxCamera,bool LocalSpace,string ScreenAlignment,string AxisLock,Vector3D EmitterRotationDeg,Point3D OffsetCm,Vector3D VelocityCmPerSecond,double WidthCm,double HeightCm,double PivotU,double PivotV,double RotationRadians,double Red,double Green,double Blue,double Alpha,int Columns,int Rows,int FrameIndex,int NextFrameIndex,double FrameBlend,string SubUvInterpolation,bool FlipU,bool FlipV,double AgeSeconds,double LifetimeSeconds,bool ReconstructedRandom);
 internal sealed record Frame(NativeMuzzleProfiles.Profile? Profile,IReadOnlyList<Sprite> Sprites,bool UsedBaseClassFallback,bool ReconstructedAccuracy,int UnsupportedEmitters,int MissingMaterials,string Evidence);
 readonly NativeMuzzleProfiles profiles;readonly Dictionary<string,Surface> surfaces;
 static readonly ReplayCache<NativeMuzzlePresentation> bundled=new();
 internal long MaximumBurstLookbackMs{get;}
 internal static bool Available=>NativeMuzzleProfiles.Available&&File.Exists(Path.Combine(NativeMuzzleProfiles.DataDirectory,"materials-manifest.json"));
 internal static NativeMuzzlePresentation LoadBundled()=>bundled.Get(_=>new(NativeMuzzleProfiles.DataDirectory,NativeMuzzleProfiles.LoadBundled()));
 static string? Text(JsonElement e,string n)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(n,out var p)&&p.ValueKind==JsonValueKind.String?p.GetString():null;
 static double Num(JsonElement e,string n,double fallback=0)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(n,out var p)&&p.ValueKind==JsonValueKind.Number?p.GetDouble():fallback;
 static bool Bool(JsonElement e,string n,bool fallback=false)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(n,out var p)&&p.ValueKind is JsonValueKind.True or JsonValueKind.False?p.GetBoolean():fallback;
 static JsonElement Props(JsonElement e)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty("properties",out var p)?p:e;
 static JsonElement Field(JsonElement e,string name)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(name,out var p)?p:default;
 static double[] V(double x,double y,double z)=>[x,y,z];
 static double Unit(int effect,int emitter,int particle,int stream)
 {uint value=unchecked((uint)effect*747796405u+(uint)emitter*2891336453u+(uint)particle*277803737u+(uint)stream*1597334677u+0x9e3779b9u);value^=value>>16;value*=0x7feb352du;value^=value>>15;value*=0x846ca68bu;value^=value>>16;return value/4294967296d;}
 // Op1 tables are linearly sampled using their authored time bias/scale. Op2 uses
 // deterministic source-bounded sampling; that random state is explicitly reconstructed.
 static double[]? Distribution(JsonElement property,string name,double time,double random,int width=1)
 {
  if(!property.TryGetProperty(name,out var d)||d.ValueKind!=JsonValueKind.Object||!d.TryGetProperty("Table",out var t)||!t.TryGetProperty("Values",out var raw))return null;
  var values=raw.EnumerateArray().Select(v=>v.GetDouble()).ToArray();var count=(int)Num(t,"EntryCount",1);var stride=(int)Num(t,"EntryStride",width);var op=(int)Num(t,"Op");if(count<=0||stride<width||values.Length<count*stride||op is not(1 or 2))return null;
  var index=Math.Clamp((time-Num(t,"TimeBias"))*Num(t,"TimeScale"),0,count-1);var i=(int)Math.Floor(index);var j=Math.Min(count-1,i+1);var f=index-i;var result=new double[width];var sub=(int)Num(t,"SubEntryStride",width);
  for(var axis=0;axis<width;axis++)
  {double Sample(int row){var a=values[row*stride+axis];return op==2&&sub+axis<stride?a+(values[row*stride+sub+axis]-a)*random:a;}result[axis]=Sample(i)+(Sample(j)-Sample(i))*f;}return result;
 }
 internal NativeMuzzlePresentation(string directory,NativeMuzzleProfiles source)
 {
  profiles=source;var bytes=File.ReadAllBytes(Path.Combine(directory,"materials-manifest.json"));if(bytes.Length>4<<20||Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()!=MaterialManifestSha256)throw new InvalidDataException("Native muzzle material manifest changed.");
  using var doc=JsonDocument.Parse(bytes);if(Text(doc.RootElement,"schema")!="mvm-native-effect-materials-1")throw new InvalidDataException("Native muzzle material schema changed.");surfaces=new(StringComparer.Ordinal);
  foreach(var m in doc.RootElement.GetProperty("materials").EnumerateArray())
  {
   if(Text(m,"file") is not{Length:>0} file)continue;var path=Path.GetFullPath(Path.Combine(directory,file));if(!path.StartsWith(Path.GetFullPath(directory)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Native sprite escaped its directory.");var image=File.ReadAllBytes(path);var hash=Text(m,"sha256")!;if(Convert.ToHexString(SHA256.HashData(image)).ToLowerInvariant()!=hash)throw new InvalidDataException("Native sprite changed.");
   using var stream=new MemoryStream(image,false);var decoder=BitmapDecoder.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);var bitmap=new FormatConvertedBitmap(decoder.Frames[0],PixelFormats.Bgra32,null,0);if(bitmap.PixelWidth>4096||bitmap.PixelHeight>4096)throw new InvalidDataException("Native sprite exceeds bounded decode.");var bgra=new byte[bitmap.PixelWidth*bitmap.PixelHeight*4];bitmap.CopyPixels(bgra,bitmap.PixelWidth*4,0);var scalar=m.GetProperty("scalars");
   var native=Text(m,"material_path")!;surfaces.Add(native,new(hash,native,Text(m,"blend")??"native_unknown",bitmap.PixelWidth,bitmap.PixelHeight,bgra,Num(scalar,"Emissive Mult",1),Num(scalar,"Opacity",1),m.Clone()));
  }
  double lookback=0;foreach(var particle in profiles.Particles)foreach(var e in particle.Emitters.Where(e=>e.Enabled!=false&&e.LifetimeSeconds is not null))
  {var native=e.Native;var required=Props(native.GetProperty("required"));var delay=Num(required,"EmitterDelay");var spawn=Props(native.GetProperty("spawn"));if(spawn.ValueKind==JsonValueKind.Object&&spawn.TryGetProperty("BurstList",out var bursts))foreach(var burst in bursts.EnumerateArray())lookback=Math.Max(lookback,delay+Num(burst,"Time")+e.LifetimeSeconds!.Max);}
  MaximumBurstLookbackMs=(long)Math.Ceiling(lookback*1000);
 }
 internal Frame Sample(int effectId,int weaponGuid,long shotTimeMs,long timeMs,NativeMuzzleProfiles.Perspective perspective,IReadOnlyDictionary<string,double>? nativeErrors=null,bool allowSourceBaseFallback=true,bool allowBaselineAccuracy=true)
 {
  var exact=profiles.ForShot(effectId,weaponGuid,shotTimeMs,perspective);var profile=exact;var fallback=false;var reconstructed=false;var unsupported=0;var missing=0;var result=new List<Sprite>();
  if(profile is {HasDecodedFxc:false}&&allowSourceBaseFallback){profile=profiles.BaseForShot(effectId,weaponGuid,shotTimeMs,perspective);fallback=true;}
  var age=(timeMs-shotTimeMs)/1000d;if(age<0||profile is null)return new(profile,result,fallback,false,0,0,"No active recorded shot.");
  foreach(var effect in profile.Effects)
  {
   double? error=nativeErrors is not null&&nativeErrors.TryGetValue(effect.ErrorType,out var known)?known:null;
   if(error is null){if(!allowBaselineAccuracy)continue;error=0;reconstructed=true;}if(effect.EvaluateStability(error)!=NativeMuzzleProfiles.Gate.Include)continue;
   if(effect.Particle is null){unsupported++;continue;}var emitterIndex=0;
   foreach(var emitter in effect.Particle.Emitters)
   {
    var index=emitterIndex++;if(emitter.Enabled==false)continue;var n=emitter.Native;var required=Props(n.GetProperty("required"));
    if(n.TryGetProperty("typedata",out var typedata)&&typedata.ValueKind==JsonValueKind.Object){unsupported++;continue;}
    if(emitter.MaterialPath is null||!surfaces.TryGetValue(emitter.MaterialPath,out var surface)){missing++;continue;}
    var spawn=Props(n.GetProperty("spawn"));if(spawn.ValueKind!=JsonValueKind.Object||!spawn.TryGetProperty("BurstList",out var bursts)){unsupported++;continue;}
    var modules=n.GetProperty("modules").EnumerateArray().Where(m=>!Props(m).TryGetProperty("bEnabled",out var en)||en.ValueKind!=JsonValueKind.False).ToArray();var particleIndex=0;
    foreach(var burst in bursts.EnumerateArray())
    {
     var count=(int)Num(burst,"Count");var low=(int)Num(burst,"CountLow",-1);if(low>=0&&low<count)count=low+(int)(Unit(effectId,index,particleIndex,0)*(count-low+1));
     var burstTime=Num(required,"EmitterDelay")+Num(burst,"Time");var localAge=age-burstTime;if(localAge<0)continue;
     for(var b=0;b<count;b++,particleIndex++)
     {
      double[]? life=null,size=null;var color=V(1,1,1);var alpha=1d;var location=V(0,0,0);var velocity=V(0,0,0);var rotation=0d;var pivotU=.5;var pivotV=.5;var axisLock="native_unlocked";var columns=Math.Max(1,(int)Num(required,"SubImages_Horizontal",1));var rows=Math.Max(1,(int)Num(required,"SubImages_Vertical",1));var subimage=0d;
      foreach(var module in modules)
      {
       var p=Props(module);var type=Text(module,"type");var random=Unit(effectId,index,particleIndex,1);
       if(type=="ParticleModuleLifetime")life=Distribution(p,"Lifetime",burstTime,random);
       else if(type=="ParticleModuleSize")size=Distribution(p,"StartSize",burstTime,Unit(effectId,index,particleIndex,2),3);
      }
      if(life is null||size is null||life[0]<=0){unsupported++;continue;}var lifetime=life[0];if(localAge>=lifetime)continue;var normalized=localAge/lifetime;
      foreach(var module in modules)
      {
       var p=Props(module);var type=Text(module,"type");var random=Unit(effectId,index,particleIndex,3);
       if(type=="ParticleModuleColor"){color=Distribution(p,"StartColor",burstTime,random,3)??color;alpha=Distribution(p,"StartAlpha",burstTime,random)?[0]??alpha;}
       else if(type=="ParticleModuleColorOverLife"){color=Distribution(p,"ColorOverLife",normalized,random,3)??color;alpha=Distribution(p,"AlphaOverLife",normalized,random)?[0]??alpha;}
       else if(type=="ParticleModuleColorScaleOverLife"){var c=Distribution(p,"ColorScaleOverLife",normalized,random,3);if(c is not null)for(var k=0;k<3;k++)color[k]*=c[k];alpha*=Distribution(p,"AlphaScaleOverLife",normalized,random)?[0]??1;}
       else if(type is "ParticleModuleSizeMultiplyLife" or "ParticleModuleSizeScale"){var scale=Distribution(p,type=="ParticleModuleSizeScale"?"SizeScale":"LifeMultiplier",normalized,random,3);if(scale is not null)for(var k=0;k<3;k++)if(Bool(p,new[]{"MultiplyX","MultiplyY","MultiplyZ"}[k],true))size[k]*=scale[k];}
       else if(type=="ParticleModuleLocation")location=Distribution(p,"StartLocation",burstTime,random,3)??location;
       else if(type=="ParticleModuleVelocity")velocity=Distribution(p,"StartVelocity",burstTime,random,3)??velocity;
       else if(type=="ParticleModuleRotation")rotation+=Distribution(p,"StartRotation",burstTime,random)?[0]??0;
       else if(type=="ParticleModuleRotationRate")rotation+=(Distribution(p,"StartRotationRate",burstTime,random)?[0]??0)*localAge;
       else if(type=="ParticleModuleSubUV")subimage=Distribution(p,"SubImageIndex",normalized,random)?[0]??0;
       else if(type=="ParticleModuleOrientationAxisLock")axisLock=Text(p,"LockAxisFlags")??axisLock;
       else if(type=="ParticleModulePivotOffset"){var pivot=Field(p,"PivotOffset");pivotU=Num(pivot,"X",.5);pivotV=Num(pivot,"Y",.5);}
      }
      var alignment=Text(required,"ScreenAlignment")??"EParticleScreenAlignment::PSA_Square";var width=Math.Abs(size[0]);var height=alignment.EndsWith("PSA_Rectangle",StringComparison.Ordinal)||alignment.EndsWith("PSA_Velocity",StringComparison.Ordinal)?Math.Abs(size[1]):width;if(width<=0||height<=0)continue;
      // UE particle locations and effect spawn translations are centimetres. Convert
      // once to viewer X,-Y,Z; root renderer supplies the actual named socket basis.
      var translation=Field(Field(effect.Native,"spawn_transform"),"Translation");var effectScale=Field(Field(effect.Native,"spawn_transform"),"Scale3D");
      var origin=required.TryGetProperty("EmitterOrigin",out var eo)?eo:default;var emitterRotation=required.TryGetProperty("EmitterRotation",out var er)?er:default;
      // Expose the same sampled constant velocity used for the offset. The source
      // subset does not integrate acceleration/drag or infer velocity growth.
      // Effect scale already applies only to sprite size, not offset or velocity.
      var velocityCmPerSecond=new Vector3D(velocity[0],-velocity[1],velocity[2]);
      if(alignment.EndsWith("PSA_Velocity",StringComparison.Ordinal)&&velocityCmPerSecond.LengthSquared<=1e-12){unsupported++;continue;}
      var offset=new Point3D(location[0]+velocity[0]*localAge+Num(translation,"X")+Num(origin,"X"),-location[1]-velocity[1]*localAge-Num(translation,"Y")-Num(origin,"Y"),location[2]+velocity[2]*localAge+Num(translation,"Z")+Num(origin,"Z"));width*=Math.Abs(Num(effectScale,"X",1));height*=Math.Abs(Num(effectScale,"Y",1));
      var interpolation=Text(required,"InterpolationMethod")??"EParticleSubUVInterpMethod::PSUVIM_None";var blendFrames=interpolation.EndsWith("PSUVIM_Linear_Blend",StringComparison.Ordinal);
      if(interpolation.EndsWith("PSUVIM_None",StringComparison.Ordinal)){columns=rows=1;subimage=0;}
      else if(interpolation.EndsWith("PSUVIM_Random",StringComparison.Ordinal))
      {
       // All pinned random emitters explicitly lock the spawn image for the entire
       // life (RandomImageTime=1). Do not invent a frame rate for unsupported modes.
       if(Num(required,"RandomImageTime",-1)!=1){unsupported++;continue;}subimage=Math.Floor(Unit(effectId,index,particleIndex,7)*columns*rows);
      }
      else if(!blendFrames&&!interpolation.EndsWith("PSUVIM_Linear",StringComparison.Ordinal)){unsupported++;continue;}
      var frame=Math.Clamp((int)Math.Floor(subimage),0,columns*rows-1);var nextFrame=blendFrames?Math.Min(frame+1,columns*rows-1):frame;var frameBlend=blendFrames?Math.Clamp(subimage-Math.Floor(subimage),0,1):0;
      var flipping=Text(required,"UVFlippingMode")??"";var flipU=false;var flipV=false;
      if(flipping.EndsWith("RandomFlipUOnly",StringComparison.Ordinal))flipU=Unit(effectId,index,particleIndex,8)<.5;
      else if(flipping.EndsWith("RandomFlipVOnly",StringComparison.Ordinal))flipV=Unit(effectId,index,particleIndex,9)<.5;
      else if(flipping.EndsWith("RandomFlipUVIndependent",StringComparison.Ordinal)){flipU=Unit(effectId,index,particleIndex,8)<.5;flipV=Unit(effectId,index,particleIndex,9)<.5;}
      else if(flipping.EndsWith("RandomFlipUV",StringComparison.Ordinal))flipU=flipV=Unit(effectId,index,particleIndex,8)<.5;
      result.Add(new(surface,effect.ParticlePath,emitter.Name,effect.AttachPoint,effect.AttachToVfxCamera,Bool(required,"bUseLocalSpace"),alignment,axisLock,new(Num(emitterRotation,"Pitch"),Num(emitterRotation,"Yaw"),Num(emitterRotation,"Roll")),offset,velocityCmPerSecond,width,height,pivotU,pivotV,rotation*2*Math.PI,color[0]*surface.Emissive,color[1]*surface.Emissive,color[2]*surface.Emissive,Math.Max(0,alpha*surface.Opacity),columns,rows,frame,nextFrame,frameBlend,interpolation,flipU,flipV,localAge,lifetime,true));
     }
    }
   }
  }
  return new(profile,result,fallback,reconstructed,unsupported,missing,"Native source sprite/burst/table subset; deterministic source-bounded random sampling and absent-error baseline are reconstructed; native shader/LUT/particle execution remains unreproduced.");
 }
}
