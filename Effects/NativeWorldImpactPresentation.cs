using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Native source art is usable only after a caller supplies the exact material
// declaration and a per-shot weapon/projectile selector reference chain. The
// render-triangle contact is still reconstructed; it is never native collision.
internal sealed class NativeWorldImpactPresentation
{
 internal const string ManifestSha256="d7284ffc982ab0b9b56ff36cf8550e496bbc5a014019d62028dadcef5a318d06";
 internal const string DataSha256="9a1ca2f10a213087676667b165c382c174293fa94d8aec16b92568b848f95b94";
 internal const string BindingsSha256="b62fc00fae3d62e09a932761dff2a362087cae53716c7aa69b26f6a40440d669";
 internal const string SelectorPropertiesSha256="7ad287f8eb14defb49440cff7fea6d7846fde40632ce977b450afa29ff89268b";
 internal const string PhysicalPropertiesSha256="270e671da8badf23c2c88145da42e054c0d1f5b5000012cac3c62297daba3c23";
 internal const string SelectorPackage="/Game/Blueprints/Weapons/FXC_Impact_Gun_NoPen";
 internal const string ParticlePath="/Game/VFX/Environment_Impacts/Wood_NonPenning";
 internal const string PhysicalPackage="/Game/Environment/PhysicalMaterials/M_Wood";
 internal const string Evidence="Native Wood/NoPen CDO selection, Cascade sprite modules, source textures and distance curves. Contact comes from recorded firing-ray/static render-triangle intersection, not native collision; collision/body overrides are unverified. Distance scale uses the current render-camera distance; native activation-time viewer distance is unavailable. Source clock uses the firing timestamp; native activation clock, random stream and branch predicates beyond the supplied source proof remain unavailable. GreyTransmittance, dynamic graph inputs, depth fade, refraction, masked RDF and full shader graphs use the existing approximate material translation.";
 internal const string DecalUnsupported="Native MD_DeferredDecal/BLEND_Modulate2x/DBM_Modulate2x source metadata retained without geometry. Actual 128x128 Texture2D is SRGB=false, TC_EditorIcon, PF_B8G8R8A8; connected shader graph, resolved linear modulation color and native projection-axis/half-extent conventions remain unavailable. A generic alpha quad is not this decal.";
 internal static string DataDirectory=>Environment.GetEnvironmentVariable("MVM_NATIVE_WORLD_IMPACTS_DIR") is {Length:>0} p?p:Path.Combine(AppContext.BaseDirectory,"source-world-impacts");
 internal static bool Available=>File.Exists(Path.Combine(DataDirectory,"native-vfx.json"))&&File.Exists(Path.Combine(DataDirectory,"manifest.json"))&&File.Exists(Path.Combine(DataDirectory,"world-impact-bindings.json"));
 static readonly object bundledGate=new();static NativeWorldImpactPresentation? bundled;
 internal static NativeWorldImpactPresentation LoadBundled(){lock(bundledGate)return bundled??=new(DataDirectory);}
 internal enum Status{Ready,BranchUnavailable,SurfaceUnavailable,UnsupportedArt,BeforeStart,Expired}
 internal enum SourceRole{Weapon,Projectile,InheritedSource}
 internal sealed record PinnedSource(string Path,string Sha256);
 // These JSON pointers come from the source decoder, rather than guessed CDO names.
 // The identity row must join the recorded effect/weapon/time/fire-mode to its class.
 internal sealed record ShotClassSource(PinnedSource File,string ReplaySha256Pointer,string EffectIdPointer,string WeaponGuidPointer,string TimeMsPointer,string FireModePointer,string WeaponClassPointer);
 internal sealed record SourceReference(PinnedSource File,string PropertyPointer,SourceRole Role);
 internal sealed class BranchEvidence
 {
  internal ShotEvents.Shot Shot{get;} internal int Projectile{get;} internal string GunfireSha256{get;}
  internal string WeaponClass{get;} internal string Selector{get;} internal string Basis{get;}
  internal ShotClassSource IdentitySource{get;} internal IReadOnlyList<SourceReference> SourceChain{get;}
  BranchEvidence(ShotEvents.Shot shot,int projectile,string gunfire,string weapon,string selector,string basis,ShotClassSource identity,SourceReference[] chain)
  {Shot=shot;Projectile=projectile;GunfireSha256=gunfire;WeaponClass=weapon;Selector=selector;Basis=basis;IdentitySource=identity;SourceChain=Array.AsReadOnly(chain);}
  internal static bool TryCreate(ShotEvents.Shot shot,int projectile,ReplayPack replay,ShotClassSource identity,IReadOnlyList<SourceReference> references,string resolutionBasis,out BranchEvidence? evidence,out string diagnostic)
  {
   evidence=null;
   try
   {
    Need((uint)projectile<(uint)shot.BulletDirections.Count&&references.Count is >=2 and <=16&&!string.IsNullOrWhiteSpace(resolutionBasis),"bounded explicit per-shot source branch evidence");
    using var recorded=ReadSource(identity.File,32<<20);var row=recorded.RootElement;
    Need(At(row,identity.ReplaySha256Pointer).GetString()==replay.ReplaySha256&&At(row,identity.EffectIdPointer).GetInt32()==shot.EffectId&&At(row,identity.WeaponGuidPointer).GetInt32()==shot.WeaponGuid&&At(row,identity.TimeMsPointer).GetInt64()==shot.TimeMs&&At(row,identity.FireModePointer).GetString()==shot.FireMode,"recorded replay/effect/weapon/time/fire-mode identity");
    var weapon=ObjectPackage(At(row,identity.WeaponClassPointer).GetString())??throw new InvalidDataException("Exact native weapon class unavailable.");
    Need(weapon.StartsWith("/Game/",StringComparison.Ordinal)&&references[0].Role==SourceRole.Weapon&&references.Any(r=>r.Role==SourceRole.Projectile),"actual weapon and projectile source links");
    var expected=weapon;var chain=references.ToArray();var seen=new HashSet<string>(StringComparer.Ordinal);
    foreach(var link in chain)
    {
     using var document=ReadSource(link.File,4<<20);var root=document.RootElement;var package=Text(root,"Package");Need(package==expected&&seen.Add(package),"contiguous unique native weapon/projectile source chain");
     // An array member alone is not a native branch proof: its enum/index
     // association must be decoded before this direct-reference API can use it.
     var value=At(root,link.PropertyPointer,false);expected=ObjectPackage(value.ValueKind==JsonValueKind.String?value.GetString():NativeVfx.Text(value,"ObjectPath")??NativeVfx.Text(value,"AssetPathName"))??throw new InvalidDataException("Native branch reference is not a serialized object/class reference.");
    }
    Need(expected.StartsWith("/Game/Blueprints/Weapons/FXC_Impact_",StringComparison.Ordinal),"explicit native impact selector reference");
    evidence=new(shot,projectile,Hash(replay.GunfireSha256),weapon,expected,resolutionBasis,identity,chain);diagnostic="exact per-shot source reference chain; native runtime predicates remain the resolver's responsibility";return true;
   }
   catch(Exception error)when(SourceFailure(error)){diagnostic=error.Message;return false;}
  }
 }
 internal sealed class SurfaceEvidence
 {
  internal ShotSurfaceQueries.ReconstructedSurfaceContact Contact{get;} internal ShotSurfaceBindings.Binding Binding{get;}
  internal string SceneSha256{get;} internal string MaterialBindingsSha256{get;} internal string SelectorsSha256{get;} internal string EnumsSha256{get;}
  internal IReadOnlyList<PinnedSource> DeclarationChain{get;} internal string Basis{get;}
  SurfaceEvidence(ShotSurfaceQueries.ReconstructedSurfaceContact contact,ShotSurfaceBindings.Binding binding,ShotSurfaceBindings source,PinnedSource[] chain)
  {Contact=contact;Binding=binding;SceneSha256=source.SceneSha256;MaterialBindingsSha256=source.BindingsSha256!;SelectorsSha256=source.SelectorsSha256!;EnumsSha256=source.EnumsSha256!;DeclarationChain=Array.AsReadOnly(chain);Basis=chain.Length==1?"hash-pinned direct explicit PhysMaterial":"hash-pinned parent chain to first explicit nonnull PhysMaterial";}
  internal static bool TryCreate(ShotSurfaceQueries.ReconstructedSurfaceContact contact,ShotSurfaceBindings source,IReadOnlyList<PinnedSource> declarations,out SurfaceEvidence? evidence,out string diagnostic)
  {
   evidence=null;
   try
   {
    Need(source.BindingsSha256 is not null&&source.SelectorsSha256 is not null&&source.EnumsSha256 is not null,"pinned scene/material/selector/enum join");
    Need(contact.Material.SourceName is { } name&&source.Materials.ContainsKey(name),"exact source material name");var binding=source.Materials[contact.Material.SourceName!];
    Need(source.Primitives.TryGetValue((contact.Node,contact.Mesh,contact.Primitive),out var primitive)&&primitive.MaterialIndex==binding.MaterialIndex,"exact source primitive/material join");
    Need(contact.Material.SourcePackage==binding.SourcePackage&&contact.Material.DeclaredPhysicalMaterial==binding.PhysicalMaterial&&SurfaceLabel(contact.NativePhysSurface)==binding.NativeSurface,"contact and pinned material binding agree");
    Need(binding.NativeSurface=="Wood"&&binding.NativeSurfaceNumber==6&&binding.PhysicalSourcePropertiesSha256==PhysicalPropertiesSha256&&ObjectPackage(binding.PhysicalMaterial)==PhysicalPackage,"proven native Wood physical-property identity");
    Need(declarations.Count is >0 and <=16,"bounded material declaration chain");var expected=MaterialPackage(binding.SourcePackage);var pins=declarations.ToArray();var seen=new HashSet<string>(StringComparer.Ordinal);
    for(var index=0;index<pins.Length;index++)
    {
     using var document=ReadSource(pins[index],4<<20);var root=document.RootElement;var package=Text(root,"Package");Need(package==expected&&seen.Add(package),"contiguous unique material source chain");var properties=root.GetProperty("Properties");
     var declared=ObjectPackage(NativeVfx.Text(NativeVfx.Field(properties,"PhysMaterial"),"ObjectPath"));
     if(declared is not null){Need(declared==PhysicalPackage&&index==pins.Length-1,"first explicit nonnull physical declaration terminates the source chain");expected="";break;}
     expected=ObjectPackage(NativeVfx.Text(NativeVfx.Field(properties,"Parent"),"ObjectPath"))??throw new InvalidDataException("Material source chain has no explicit PhysMaterial or native parent.");
    }
    Need(expected=="","source parent chain reaches an explicit nonnull declaration");evidence=new(contact,binding,source,pins);diagnostic=evidence.Basis;return true;
   }
   catch(Exception error)when(SourceFailure(error)){diagnostic=error.Message;return false;}
  }
 }
 internal sealed record Request(ShotEvents.Shot Shot,int Projectile,ShotSurfaceQueries.ReconstructedSurfaceContact Contact,string SceneSha256,string GunfireSha256,SurfaceEvidence? Surface,BranchEvidence? Branch);
 internal sealed record DecalTextureSource(bool Srgb,string Compression,string PixelFormat,int Width,int Height,JsonElement Native);
 internal sealed record DecalSource(string NativeMaterial,string SourceTexture,DecalTextureSource Texture,string MaterialDomain,string Blend,string DecalBlend,double SizeCm,double HeightCm,double FadeInSeconds,double LifeSeconds,double FadeOutSeconds,double RotationBaseDeg,double RotationRangeDeg,JsonElement SelectionProperties,JsonElement InstanceProperties,JsonElement ParentProperties)
 {internal bool Rendered=>false;internal string Unsupported=>DecalUnsupported;}
 internal sealed record Frame(Status Status,IReadOnlyList<NativeSourceSpritePresentation.ParticleSprite> Particles,Point3D OriginCm,Vector3D Normal,double DistanceCm,double ParticleScale,double DecalScale,DecalSource? Decal,IReadOnlyList<string> Diagnostics);
 readonly NativeVfx vfx;readonly NativeSourceSpritePresentation sprites;
 readonly (double T,double V,string Mode,double Arrive,double Leave)[] particleCurve,decalCurve;
 internal DecalSource Decal{get;}
 internal long MaximumParticleLookbackMs{get;}
 internal int SystemCount=>vfx.SystemCount;
 internal int EnabledEmitterCount=>vfx.EmitterCount;
 internal NativeWorldImpactPresentation(string directory)
 {
  var root=Path.GetFullPath(directory);
  using var manifest=JsonDocument.Parse(Bundled(root,"manifest.json",ManifestSha256,4<<20));
  using var native=JsonDocument.Parse(Bundled(root,"native-vfx.json",DataSha256,4<<20));
  using var bindings=JsonDocument.Parse(Bundled(root,"world-impact-bindings.json",BindingsSha256,1<<20));
  Need(NativeVfx.Text(manifest.RootElement,"native-vfx.json")==DataSha256,"manifest source identity");
  var files=new Dictionary<string,string>(StringComparer.Ordinal);
  foreach(var entry in manifest.RootElement.GetProperty("files").EnumerateArray())
  {var file=Text(entry,"file");var sha=Hash(Text(entry,"sha256"));Need(!files.TryGetValue(file,out var old)||old==sha,"conflicting source file pins");files[file]=sha;}
  foreach(var file in native.RootElement.GetProperty("materials").EnumerateObject().SelectMany(m=>NativeVfx.Field(m.Value,"textures").EnumerateObject()).Select(t=>NativeVfx.Text(t.Value,"file")).Where(f=>f is not null).Distinct(StringComparer.Ordinal))
  {Need(files.TryGetValue(file!,out var sha),"source texture manifest entry");Bundled(root,file!,sha!,32<<20);}
  var source=bindings.RootElement;
  Need(Text(source,"schema")=="mvm-native-world-impact-art-1"&&Text(source,"sourceSelector")==SelectorPackage&&Text(source,"surface")=="EAresSurfaceType::Wood","literal source art key");
  Need(ObjectPackage(NativeVfx.Text(NativeVfx.Field(source.GetProperty("particle"),"ParticleSystem"),"ObjectPath"))==ParticlePath&&Text(source.GetProperty("particle"),"Orientation")=="EAresHitImpactParticleOrientation::Normal","native source particle and normal orientation");
  var curve=source.GetProperty("curves");particleCurve=ReadCurve(curve.GetProperty("/Game/VFX/Curves/HitImpactNoPenScaleDist_CURVE"));decalCurve=ReadCurve(curve.GetProperty("/Game/VFX/Curves/HitImpactNoPenWoodDecalScaleDist_CURVE"));
  using var selector=JsonDocument.Parse(Bundled(root,"native-source/selector-evidence/FXC_Impact_Gun_NoPen--0002--Default__FXC_Impact_Gun_NoPen_C.json",SelectorPropertiesSha256,1<<20));
  using var physical=JsonDocument.Parse(Bundled(root,"native-source/selector-evidence/M_Wood--0001--M_Wood.json",PhysicalPropertiesSha256,64<<10));
  Need(Text(selector.RootElement,"Package")==SelectorPackage&&Text(physical.RootElement,"Package")==PhysicalPackage,"native CDO package identities");
  using var instance=JsonDocument.Parse(Bundled(root,"native-source/world-wood-export-01/materials/ShooterGame/Content/VFX/Environment_Impacts/Decals/Wood_NoPen_Decal.properties.json","1300147d82921d9c6f9bd31680e5df0a648e2ef461305cd7bf43cffa04754712",1<<20));
  using var parent=JsonDocument.Parse(Bundled(root,"native-source/world-wood-export-01/materials/ShooterGame/Content/VFX/Materials/0_Decal_MAT.properties.json","7442e01bb375b01e733242a05cd775f676e19c4aabdd43ca2e72d88cc8cc9a00",1<<20));
  using var textureSource=JsonDocument.Parse(Bundled(root,"native-source/wood-decal-texture-properties-export-r1/metadata/ShooterGame/Content/VFX/Environment_Impacts/Decals/Textures/Wood_NoPen_Decal_TFX--0001--Wood_NoPen_Decal_TFX.json","1bccc9bee7ae776f70be0efeda511a2eb2c905b6cc22670435f975d5c99ab033",64<<10));
  var parentProperties=parent.RootElement.GetProperty("Properties");
  Need(Text(parentProperties,"MaterialDomain")=="EMaterialDomain::MD_DeferredDecal"&&Text(parentProperties,"BlendMode")=="EBlendMode::BLEND_Modulate2x"&&Text(parentProperties,"DecalBlendMode")=="EDecalBlendMode::DBM_Modulate2x","native deferred decal blend contract");
  var decal=source.GetProperty("decal");var material=ObjectPackage(NativeVfx.Text(decal.GetProperty("DecalMaterial"),"ObjectPath"))!;
  var texture=instance.RootElement.GetProperty("Properties").GetProperty("TextureParameterValues").EnumerateArray().Single(p=>NativeVfx.Text(p.GetProperty("ParameterInfo"),"Name")=="Emissive_Base");
  var textureData=textureSource.RootElement;var textureProperties=textureData.GetProperty("Properties");
  Need(Text(textureData,"Package")==ObjectPackage(NativeVfx.Text(texture.GetProperty("ParameterValue"),"ObjectPath"))&&textureProperties.GetProperty("SRGB").ValueKind==JsonValueKind.False&&Text(textureProperties,"CompressionSettings")=="TextureCompressionSettings::TC_EditorIcon"&&Text(textureData,"PixelFormat")=="PF_B8G8R8A8"&&textureData.GetProperty("SizeX").GetInt32()==128&&textureData.GetProperty("SizeY").GetInt32()==128,"actual native decal Texture2D sampling metadata");
  var sampling=new DecalTextureSource(false,"TC_EditorIcon","PF_B8G8R8A8",128,128,textureData.Clone());
  Decal=new(material,ObjectPackage(NativeVfx.Text(texture.GetProperty("ParameterValue"),"ObjectPath"))!,sampling,"MD_DeferredDecal","BLEND_Modulate2x","DBM_Modulate2x",NativeVfx.Num(decal,"DecalSize"),NativeVfx.Num(decal,"DecalHeight"),NativeVfx.Num(decal,"FadeInTime"),NativeVfx.Num(decal,"LifeSpan"),NativeVfx.Num(decal,"FadeOutTime"),NativeVfx.Num(decal,"RandomRotationAngleBase"),NativeVfx.Num(decal,"RandomRotationAngleRange"),decal.Clone(),instance.RootElement.Clone(),parent.RootElement.Clone());
  vfx=new(root);Need(vfx.SystemCount==1&&vfx.System(ParticlePath) is not null&&vfx.EmitterCount==9,"complete one-system native Wood bundle");sprites=new(vfx);
  double longest=0;
  foreach(var emitter in vfx.System(ParticlePath)!.Emitters)
  {
   Need(emitter.Kind=="sprite"&&emitter.Loops==1&&double.IsFinite(emitter.MaxLife)&&emitter.MaxLife>0,"finite one-shot sprite source");
   var bursts=NativeVfx.Field(emitter.Spawn,"BurstList");Need(bursts.ValueKind==JsonValueKind.Array&&bursts.GetArrayLength()>0,"native burst list");
   longest=Math.Max(longest,emitter.Delay+bursts.EnumerateArray().Max(b=>NativeVfx.Num(b,"Time"))+emitter.MaxLife);
  }
  MaximumParticleLookbackMs=(long)Math.Ceiling(longest*1000);
 }
 internal double EvaluateParticleDistanceScale(double distanceCm)=>Scale(particleCurve,distanceCm);
 internal double EvaluateDecalDistanceScale(double distanceCm)=>Scale(decalCurve,distanceCm);
 static double Scale((double T,double V,string Mode,double Arrive,double Leave)[] curve,double distance)
 {if(!double.IsFinite(distance)||distance<0)throw new ArgumentOutOfRangeException(nameof(distance));return NativeVfx.EvalCurve(curve,distance,1);}
 internal Frame Sample(Request request,long timeMs,Point3D eye)
 {
  ArgumentNullException.ThrowIfNull(request);var shot=request.Shot;var contact=request.Contact;
  if((uint)request.Projectile>=(uint)shot.BulletDirections.Count)throw new ArgumentOutOfRangeException(nameof(request));
  Need(Finite(eye)&&Finite(contact.PointCm)&&Finite(contact.Normal)&&contact.Normal.LengthSquared>1e-12,"finite contact and view");
  var distance=(eye-contact.PointCm).Length;var scale=EvaluateParticleDistanceScale(distance);var decalScale=EvaluateDecalDistanceScale(distance);
  var diagnostics=new List<string>{Evidence,DecalUnsupported};
  Frame Empty(Status status,string reason){diagnostics.Add(reason);return new(status,[],contact.PointCm,contact.Normal,distance,scale,decalScale,null,diagnostics.AsReadOnly());}
  if(request.Branch is not { } branch)return Empty(Status.BranchUnavailable,"native weapon/projectile branch unavailable; no default NoPen source pilot selected");
  if(!ReferenceEquals(branch.Shot,shot)||branch.Projectile!=request.Projectile||branch.GunfireSha256!=Hash(request.GunfireSha256))return Empty(Status.BranchUnavailable,"source branch evidence does not belong to this exact shot/projectile/replay");
  if(branch.Selector!=SelectorPackage)return Empty(Status.UnsupportedArt,"selected native source branch has no bundled art; Wood/NoPen was not substituted");
  if(request.Surface is not { } surface||!ReferenceEquals(surface.Contact,contact)||surface.SceneSha256!=Hash(request.SceneSha256))return Empty(Status.SurfaceUnavailable,"exact scene/primitive/source-property material evidence unavailable");
  if(surface.Binding.NativeSurface!="Wood"||surface.Binding.NativeSurfaceNumber!=6||surface.Binding.PhysicalSourcePropertiesSha256!=PhysicalPropertiesSha256)return Empty(Status.SurfaceUnavailable,"source physical surface does not match the literal native Wood art key");
  diagnostics.Add(surface.Basis+"; "+surface.Binding.PhysicalBindingBasis+"; native collision overrides unverified");diagnostics.Add("per-shot native source reference chain: "+branch.Basis);
  if(timeMs<shot.TimeMs)return Empty(Status.BeforeStart,"before the reconstructed source activation clock");
  if(timeMs-shot.TimeMs>=MaximumParticleLookbackMs)return Empty(Status.Expired,"outside the complete source particle burst window");
  var normal=contact.Normal;normal.Normalize();var frame=NativeSourceSpritePresentation.SourceFrame(normal,contact.PointCm,scale);
  var particles=sprites.Sample(vfx.System(ParticlePath)!,(timeMs-shot.TimeMs)/1000d,unchecked(shot.EffectId*397^request.Projectile),frame,scale,"world-impact:","reconstructed static render-triangle contact");
  if(vfx.System(ParticlePath)!.Emitters.Any(e=>e.Modules.Any(m=>NativeVfx.ModuleType(m)=="ParticleModuleParameterDynamic")))diagnostics.Add("native dynamic parameters retained; material-graph consumption unsupported");
  diagnostics.Add("native bAlwaysInWorldSpace constant/table acceleration transformed into the fixed impact source frame; scalar drag preserved");
  return new(Status.Ready,particles,contact.PointCm,normal,distance,scale,decalScale,Decal,diagnostics.AsReadOnly());
 }
 // No factory accepting only a surface label or a caller-supplied 'verified' flag.
 // Parse every exact source property file through the first explicit declaration.
 internal static bool TryProveSurface(ShotSurfaceQueries.ReconstructedSurfaceContact contact,ShotSurfaceBindings source,IReadOnlyList<PinnedSource> declarations,out SurfaceEvidence? evidence,out string diagnostic)
  =>SurfaceEvidence.TryCreate(contact,source,declarations,out evidence,out diagnostic);
 // The caller resolves any native firing-state predicates first, then supplies the
 // actual serialized reference paths. This verifies those paths and their per-shot
 // identity; it does not infer a branch from weapon display name or wallbang flags.
 internal static bool TryProveBranch(ShotEvents.Shot shot,int projectile,ReplayPack replay,ShotClassSource identity,IReadOnlyList<SourceReference> references,string resolutionBasis,out BranchEvidence? evidence,out string diagnostic)
  =>BranchEvidence.TryCreate(shot,projectile,replay,identity,references,resolutionBasis,out evidence,out diagnostic);
 static JsonElement At(JsonElement value,string pointer,bool allowArrayIndices=true)
 {
  Need(pointer.StartsWith('/')&&pointer.Length<=2048,"explicit bounded JSON pointer");
  foreach(var raw in pointer[1..].Split('/'))
  {
   var key=raw.Replace("~1","/",StringComparison.Ordinal).Replace("~0","~",StringComparison.Ordinal);
   if(value.ValueKind==JsonValueKind.Array&&int.TryParse(key,System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out var index)&&index>=0&&index<value.GetArrayLength())
   {Need(allowArrayIndices,"native source branch array index/enum association is unresolved");value=value[index];}
   else if(value.ValueKind==JsonValueKind.Object&&value.TryGetProperty(key,out var child))value=child;
   else throw new InvalidDataException("Native source JSON pointer is absent: "+pointer);
  }
  return value;
 }
 static (double T,double V,string Mode,double Arrive,double Leave)[] ReadCurve(JsonElement curve)
 {var keys=curve.GetProperty("Keys").EnumerateArray().Select(k=>(NativeVfx.Num(k,"Time"),NativeVfx.Num(k,"Value"),NativeVfx.Text(k,"InterpMode")??"RCIM_Linear",NativeVfx.Num(k,"ArriveTangent"),NativeVfx.Num(k,"LeaveTangent"))).OrderBy(k=>k.Item1).ToArray();Need(keys.Length>0&&keys.All(k=>double.IsFinite(k.Item1+k.Item2+k.Item4+k.Item5)),"finite native distance curve");return keys;}
 static string MaterialPackage(string path)=>path.StartsWith("ShooterGame/Content/",StringComparison.Ordinal)?"/Game/"+path[20..].Replace(".uasset","",StringComparison.Ordinal):ObjectPackage(path)!;
 static string? SurfaceLabel(string? value)=>value is { } text&&text.StartsWith("EAresSurfaceType::",StringComparison.Ordinal)?text[18..]:value;
 static string? ObjectPackage(string? path)=>path is null||path is "" or "None"?null:NativeVfx.Package(path);
 static string Text(JsonElement value,string name)=>NativeVfx.Text(value,name) is {Length:>0} text?text:throw new InvalidDataException("Native source text unavailable: "+name);
 static bool Finite(Point3D p)=>double.IsFinite(p.X)&&double.IsFinite(p.Y)&&double.IsFinite(p.Z);
 static bool Finite(Vector3D v)=>double.IsFinite(v.X)&&double.IsFinite(v.Y)&&double.IsFinite(v.Z);
 static bool SourceFailure(Exception error)=>error is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException;
 static string Hash(string value){Need(value.Length==64&&value.All(Uri.IsHexDigit),"source SHA-256");return value.ToLowerInvariant();}
 static void Need(bool value,string message){if(!value)throw new InvalidDataException("Native world-impact source is inconsistent: "+message);}
 static JsonDocument ReadSource(PinnedSource file,int maximumBytes)=>JsonDocument.Parse(ReadPinned(file.Path,file.Sha256,maximumBytes),new JsonDocumentOptions{MaxDepth=64});
 static byte[] Bundled(string root,string relative,string sha,int maximumBytes)
 {var path=Path.GetFullPath(Path.Combine(root,relative));Need(path.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase),"file escaped source bundle");return ReadPinned(path,sha,maximumBytes);}
 static byte[] ReadPinned(string path,string sha,int maximumBytes)
 {var hash=Hash(sha);using var file=File.OpenRead(path);Need(file.Length>0&&file.Length<=maximumBytes,"bounded pinned source file");var bytes=new byte[(int)file.Length];file.ReadExactly(bytes);Need(Convert.ToHexString(SHA256.HashData(bytes)).Equals(hash,StringComparison.OrdinalIgnoreCase),"source file changed: "+Path.GetFileName(path));return bytes;}
}

// Shared source evaluation/translation for stationary impact families. This is
// deliberately separate from branch selection and GPU projection. Consumers can
// use it for character hits as well; there is one NativeVfx simulation, not a
// second hand-written burst/module/atlas evaluator.
internal sealed class NativeSourceSpritePresentation
{
 internal sealed record ParticleSprite(NativeMuzzlePresentation.Sprite Sprite,double CameraOffsetCm,double[]? Dynamic);
 readonly NativeVfx vfx;readonly object sampleGate=new();readonly Dictionary<string,NativeMuzzlePresentation.Surface> surfaces=new(StringComparer.Ordinal);
 internal NativeSourceSpritePresentation(NativeVfx vfx){this.vfx=vfx;}
 internal IReadOnlyList<ParticleSprite> Sample(NativeVfx.ParticleSystemData source,double age,int seed,Matrix3D sourceFrame,double scale,string keyPrefix,string attachPoint)
 {
  Need(double.IsFinite(scale)&&scale>0,"positive finite source scale");var simulation=WorldAcceleration(source,sourceFrame);var particles=new List<ParticleSprite>();
  lock(sampleGate)using(NativeVfx.EnterAudit(false))using(EffectLooks.Classic())foreach(var particle in vfx.Evaluate(simulation,age,seed,frame:_=>sourceFrame))
  {
   if(particle.Surface is not { } s||particle.A<=.001)continue;var material=vfx.MaterialData(s.Material)!.Value;var key=keyPrefix+s.Material+"|"+s.Key;
   if(!surfaces.TryGetValue(key,out var surface))surfaces[key]=surface=new(key,s.Material,s.Blend,s.Width,s.Height,s.Bgra,s.Emissive,s.Opacity,material);
   var offset=particle.Position+(Vector3D)particle.Drift;var width=Math.Abs(particle.Size.X)*scale;var height=(particle.Alignment.EndsWith("PSA_Rectangle",StringComparison.Ordinal)||particle.Alignment.EndsWith("PSA_Velocity",StringComparison.Ordinal)?Math.Abs(particle.Size.Y):Math.Abs(particle.Size.X))*scale;
   if(width<=0||height<=0)continue;var velocity=particle.Emitter.LocalSpace?particle.Velocity:sourceFrame.Transform(particle.Velocity);
   var sprite=new NativeMuzzlePresentation.Sprite(surface,source.Path,particle.Emitter.Name,attachPoint,false,particle.Emitter.LocalSpace,particle.Alignment,particle.AxisLock,particle.Emitter.RotationDeg,new(offset.X*scale,-offset.Y*scale,offset.Z*scale),new(velocity.X,-velocity.Y,velocity.Z),width,height,particle.PivotU,particle.PivotV,particle.Rotation,particle.R*s.Emissive*s.Tint.X,particle.G*s.Emissive*s.Tint.Y,particle.B*s.Emissive*s.Tint.Z,Math.Clamp(particle.A*s.Opacity,0,1),particle.Columns,particle.Rows,particle.Frame,particle.Next,particle.FrameBlend,NativeVfx.Text(particle.Emitter.Required,"InterpolationMethod")??"PSUVIM_None",particle.FlipU,particle.FlipV,particle.Age,particle.Life,true);
   particles.Add(new(sprite,particle.CameraOffset,particle.Dynamic is null?null:(double[])particle.Dynamic.Clone()));
  }
  return particles.AsReadOnly();
 }
 internal static Matrix3D SourceFrame(Vector3D forward,Point3D origin,double scale)
 {
  Need(double.IsFinite(forward.LengthSquared)&&forward.LengthSquared>1e-12&&double.IsFinite(scale)&&scale>0,"finite fixed source frame");
  forward.Normalize();var right=Vector3D.CrossProduct(forward,Math.Abs(forward.Z)>.99?new(0,1,0):new(0,0,1));right.Normalize();var up=Vector3D.CrossProduct(right,forward);up.Normalize();
  Vector3D Ue(Vector3D value)=>new(value.X,-value.Y,value.Z);var x=Ue(forward)*scale;var y=Ue(right)*scale;var z=Ue(up)*scale;
  return new(x.X,x.Y,x.Z,0,y.X,y.Y,y.Z,0,z.X,z.Y,z.Z,0,origin.X,-origin.Y,origin.Z,1);
 }
 // The same impact is drawn for many frames, so its translated system is kept.
 internal static NativeVfx.ParticleSystemData WorldAcceleration(NativeVfx.ParticleSystemData source,Matrix3D sourceFrame){sourceFrame.OffsetX=sourceFrame.OffsetY=sourceFrame.OffsetZ=0;return turned.For(source,sourceFrame,TurnAcceleration);}
 static readonly TurnedSystems turned=new();
 static NativeVfx.ParticleSystemData TurnAcceleration(NativeVfx.ParticleSystemData source,Matrix3D sourceFrame)
 {
  var changed=false;sourceFrame.OffsetX=sourceFrame.OffsetY=sourceFrame.OffsetZ=0;Need(sourceFrame.HasInverse,"invertible source frame");sourceFrame.Invert();
  var emitters=source.Emitters.Select(emitter=>
  {
   var modules=emitter.Modules.Select(module=>
   {
    var type=NativeVfx.ModuleType(module);var properties=NativeVfx.Field(module,"properties");
    if(NativeVfx.Field(properties,"bAlwaysInWorldSpace").ValueKind!=JsonValueKind.True||type=="ParticleModuleAccelerationDrag")return module;
    if(type is not("ParticleModuleAcceleration" or "ParticleModuleAccelerationConstant"))return module;
    Need(emitter.RotationDeg.LengthSquared<1e-9,"world acceleration with nonzero emitter rotation needs dedicated translation");var copy=JsonNode.Parse(module.GetRawText())!;var acceleration=copy["properties"]!["Acceleration"]!;
    if(type=="ParticleModuleAccelerationConstant")
    {
     var value=sourceFrame.Transform(new Vector3D((double?)acceleration["X"]??0,(double?)acceleration["Y"]??0,(double?)acceleration["Z"]??0));acceleration["X"]=value.X;acceleration["Y"]=value.Y;acceleration["Z"]=value.Z;
    }
    else
    {
     var table=acceleration["Table"]!;var values=table["Values"]!.AsArray();var stride=(int?)table["EntryStride"]??3;Need((stride is 3 or 6)&&values.Count%stride==0,"vector acceleration distribution table");
     if(stride==6)
     {
      for(var row=0;row<values.Count;row+=stride)Need(Enumerable.Range(0,3).Count(axis=>Math.Abs((double)values[row+axis]!-(double)values[row+3+axis]!)>1e-9)<=1,"world acceleration with independently varying axes needs dedicated sampling");
      table["LockFlag"]=4;
     }
     for(var at=0;at<values.Count;at+=3){var value=sourceFrame.Transform(new Vector3D((double)values[at]!, (double)values[at+1]!, (double)values[at+2]!));values[at]=value.X;values[at+1]=value.Y;values[at+2]=value.Z;}
    }
    copy["properties"]!["bAlwaysInWorldSpace"]=false;changed=true;return JsonSerializer.SerializeToElement(copy);
   }).ToArray();return emitter with{Modules=modules};
  }).ToArray();return changed?source with{Emitters=emitters}:source;
 }
 static void Need(bool value,string message){if(!value)throw new InvalidDataException("Native source sprite translation is inconsistent: "+message);}
}
