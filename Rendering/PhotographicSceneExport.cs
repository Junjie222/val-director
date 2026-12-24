using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;

namespace ValorantMvm;

// A posed, CPU-only interchange snapshot for the optional photographic still renderer. No GL objects or BVH are created.
// Geometry is streamed to an external buffer; the JSON holds accessors, never millions of numeric vertex values.
static class PhotographicSceneExport
{
 internal sealed record Result(string Directory,string Gltf,string Metadata,int Meshes,long Vertices,long Triangles,int Materials,bool HasViewmodel);
 internal sealed record MaterialSnapshot(Material Material,BitmapSource? Normal,BitmapSource? Mra,BitmapSource? Alpha,bool AlphaTranslucent,float AlphaClip,bool Mask,float Cutoff);
 readonly record struct Vertex(Point3D P,Vector3D N,Point Uv);
 sealed record MeshJob(string Name,int Count,Func<int,Vertex> Vertex,int IndexCount,Func<int,int> Index,MaterialSnapshot Surface,string Role,string? Source,bool Double,bool Blend,bool Opaque,double Opacity,bool Reverse);
 sealed record Snapshot(GltfScene Scene,ReplayFrame Frame,CompositionSettings Composition,List<MeshJob> Meshes,bool HasViewmodel,string ReplaySha,List<string> Warnings);
 static readonly JsonSerializerOptions Json=new(){WriteIndented=true,DefaultIgnoreCondition=JsonIgnoreCondition.WhenWritingNull};
 internal static Point3D GltfPoint(Point3D p)=>new(p.X*.01,p.Z*.01,-p.Y*.01);
 internal static Vector3D GltfNormal(Vector3D n)=>new(n.X,n.Z,-n.Y);
 internal static Point3D PlayerPoint(Point3D p,Point3D root,double yaw)
 {var a=-yaw*Math.PI/180;var c=Math.Cos(a);var s=Math.Sin(a);return new(root.X+c*p.X-s*p.Y,root.Y+s*p.X+c*p.Y,root.Z+p.Z);}
 internal static Vector3D ViewmodelRemap(Vector3D p,double worldFov,double viewmodelFov)
 {var k=Math.Tan(worldFov*Math.PI/360)/Math.Tan(viewmodelFov*Math.PI/360);return new(p.X,p.Y*k,p.Z*k);}
 static byte[] Pixels(BitmapSource b){var image=b.Format==PixelFormats.Bgra32?b:new FormatConvertedBitmap(b,PixelFormats.Bgra32,null,0);var p=new byte[checked(image.PixelWidth*image.PixelHeight*4)];image.CopyPixels(p,image.PixelWidth*4,0);return p;}
 static BitmapSource Bitmap(int width,int height,byte[] p){var b=BitmapSource.Create(width,height,96,96,PixelFormats.Bgra32,null,p,width*4);b.Freeze();return b;}
 static BitmapSource? FrozenBitmap(BitmapSource? original){if(original is null||original.IsFrozen)return original;var copy=original.CloneCurrentValue();copy.Freeze();return copy;}
 // Capture all WPF payloads and identity-keyed metadata on their owning thread. Never freeze the editor's live objects.
 internal static MaterialSnapshot CaptureMaterial(GltfScene scene,Material original)
 {
  var material=original.IsFrozen?original:original.CloneCurrentValue();if(!material.IsFrozen)material.Freeze();
  CharacterMaterials.TryGet(original,out var surface);scene.GpuSourceAlpha.TryGetValue(original,out var alpha);var mask=scene.GpuMaskCutoff.TryGetValue(original,out var cutoff);
  return new(material,FrozenBitmap(surface?.Normal),FrozenBitmap(surface?.Mra),FrozenBitmap(alpha.Bitmap),alpha.Translucent,alpha.Clip,mask,cutoff);
 }
 internal static BitmapSource OrmBitmap(BitmapSource mra)
 {var p=Pixels(mra);for(var i=0;i<p.Length;i+=4){(p[i],p[i+2])=(p[i+2],p[i]);p[i+3]=255;}return Bitmap(mra.PixelWidth,mra.PixelHeight,p);}
 static BitmapSource OpenBitmap(string file){using var f=File.OpenRead(file);var b=new PngBitmapDecoder(f,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];if(b.PixelWidth is <1 or >8192||b.PixelHeight is <1 or >8192)throw new InvalidDataException("Photographic source texture exceeds its decode limit.");b.Freeze();return b;}
 static double Linear(byte b){var x=b/255d;return x<=.04045?x/12.92:Math.Pow((x+.055)/1.055,2.4);}

 internal static async Task<Result> ExportAsync(string replay,string project,string output,long timeMs,CameraPose? overrideCamera=null,int width=960,int height=960,int samples=64,CancellationToken cancellation=default)
 {
  var film=CineProjectStore.Read(project);var pack=ReplayPacks.ForSha(ProjectSession.Hash(replay))??throw new InvalidDataException("The replay has no prepared data pack.");ReplayPacks.Activate(pack);
  var map=ReplayPacks.MapFor(pack)??throw new InvalidDataException("The replay has no prepared map.");var scene=await ReplayViewerLauncher.LoadMapSceneAsync(map);cancellation.ThrowIfCancellationRequested();
  var clip=ReplayClip.MatchOnly(map,replay);var match=MatchData.LoadBundled();
  var frame=film.SelectedPlayer>=0?GeneralPovWeapon.ForPresentation(clip.SeekPov(match,film.SelectedPlayer,timeMs,film.PlayerCameraFov)):pack.BuiltIn?clip.Seek(timeMs):clip.SeekWorld(match,timeMs);
  frame=frame with{Camera=overrideCamera??frame.Camera,WorldSkins=film.SkinOverrides,Hidden=PlayerVisibility.For(film.HiddenPlayers,match)};
  var composition=(CompositionState.Read(film.Composition)??new CompositionSettings()) with{Objects=SceneObjects.Copy(film.SceneObjects)};var keys=new SceneKeyAnimation(film.SceneKeys??[]);
  var shown=keys.Sample(composition,timeMs);
  if(film.ActiveTab==CineProject.TabPlayer&&shown.Objects?.FirstOrDefault(o=>o.Id==film.SelectedActorId&&!o.Hidden&&o.Actor is not null) is { } actor)
  {
   var world=clip.SeekWorld(match,timeMs) with{WorldSkins=film.SkinOverrides,Hidden=frame.Hidden};
   frame=SceneActors.View(world,actor,keys,overrideCamera??SceneActors.CameraFor(actor,film.Shots,timeMs,film.PlayerCameraFov));
   var feelSettings=PovFeelSettings.FromStored(film.PovFeel);
   if(feelSettings.Active&&frame.Pov!=PovKind.None)frame=new PovFeel(match,new SmoothView(match,clip)).Apply(frame,-1,feelSettings);
  }
  return await ExportLoadedAsync(scene,match,frame,shown,keys,output,width,height,samples,cancellation);
 }

 internal static Task<Result> ExportLoadedAsync(GltfScene scene,MatchData? match,ReplayFrame frame,CompositionSettings composition,SceneKeyAnimation keys,string output,int width=960,int height=960,int samples=64,CancellationToken cancellation=default,Action<double>? progress=null)
 {
  output=Path.GetFullPath(output);if(Directory.Exists(output)||File.Exists(output))throw new IOException("Photographic scene output must be a new directory.");
  if(width is <16 or >16384||height is <16 or >16384||samples is <1 or >65536)throw new ArgumentOutOfRangeException(nameof(width));cancellation.ThrowIfCancellationRequested();
  // Capture posed arrays and frozen WPF geometry on the caller's thread before the file writer moves to a worker.
  var jobs=new List<MeshJob>();var warnings=new List<string>{"Cycles supplies the material plate; MVM applies its native sky, surface overlays, props, VFX, lens, atmosphere and Look afterward. Native-only props/VFX do not contribute Cycles shadows or reflections; baked-lightmap illumination is not transported."};
  var capturedMaterials=new Dictionary<Material,MaterialSnapshot>(ReferenceEqualityComparer.Instance);
  MaterialSnapshot Capture(Material original){if(!capturedMaterials.TryGetValue(original,out var captured)){captured=CaptureMaterial(scene,original);capturedMaterials.Add(original,captured);}return captured;}
  string? Source(Material m)=>scene.GpuSourceMaterialNames.TryGetValue(m,out var n)?n:CharacterMaterials.TryGet(m,out var s)?s?.Name:NativeCosmeticMaterials.TryGet(m,out var native)?native?.Name:GltfScene.SourceNameOf(m);
  void AddModel(Model3D node,Matrix3D outer,string role,bool viewmodel=false,double vmFov=68.5,bool mirrored=false)
  {
   var transform=node.Transform.Value;transform.Append(outer);
   if(node is Model3DGroup group){foreach(var child in group.Children)AddModel(child,transform,role,viewmodel,vmFov,mirrored);return;}
   if(node is not GeometryModel3D {Geometry:MeshGeometry3D original,Material: { } material} model||original.Positions.Count==0||original.TriangleIndices.Count==0)return;
   var mesh=original.IsFrozen?original:original.CloneCurrentValue();if(!mesh.IsFrozen)mesh.Freeze();var m=Capture(material);
   var normal=transform;normal.OffsetX=normal.OffsetY=normal.OffsetZ=0;if(!normal.HasInverse)throw new InvalidDataException("A photographic mesh has a singular transform.");normal.Invert();
   var basis=NativeStage.CameraBasis(frame.Camera);var right=Vector3D.CrossProduct(basis.Forward,basis.Up);right.Normalize();var k=Math.Tan(frame.Camera.Fov*Math.PI/360)/Math.Tan(vmFov*Math.PI/360);
   Vertex Read(int i)
   {
    var p=transform.Transform(mesh.Positions[i]);var src=mesh.Normals.Count==mesh.Positions.Count?mesh.Normals[i]:new Vector3D(0,0,1);
    // Inverse transpose of the composed world transform, including non-uniform prop/POV scaling.
    var n=new Vector3D(src.X*normal.M11+src.Y*normal.M12+src.Z*normal.M13,src.X*normal.M21+src.Y*normal.M22+src.Z*normal.M23,src.X*normal.M31+src.Y*normal.M32+src.Z*normal.M33);
    if(viewmodel){var offset=basis.Forward*p.X-right*(p.Y*k)+basis.Up*(p.Z*k);p=new(frame.Camera.X+offset.X,frame.Camera.Y+offset.Y,frame.Camera.Z+offset.Z);n=basis.Forward*n.X-right*(n.Y/k)+basis.Up*(n.Z/k);}
    if(n.LengthSquared>1e-20)n.Normalize();return new(p,n,mesh.TextureCoordinates.Count==mesh.Positions.Count?mesh.TextureCoordinates[i]:default);
   }
   var sourceName=Source(material);var meshRole=viewmodel&&sourceName?.Contains("FP_",StringComparison.Ordinal)==true?"character":role;
   jobs.Add(new(meshRole+"_"+jobs.Count,mesh.Positions.Count,Read,mesh.TriangleIndices.Count,i=>mesh.TriangleIndices[i],m,meshRole,sourceName,model.BackMaterial is not null||viewmodel,scene.GpuBlendMaterials.Contains(material),scene.GpuOpaqueAlphaMaterials.Contains(material),1,viewmodel?mirrored:transform.Determinant<0));
  }
  AddModel(scene.Model,Matrix3D.Identity,"world");
  if(match is not null&&RecordedPlayers.Available)
  {
   WorldRays.Bind(scene);var players=RecordedPlayers.LoadBundled();var instances=players.Sample(frame.TimeMs,frame.PovBodyGuid,frame.WorldSkins).Where(p=>!frame.HidesPlayer(p.Player)&&!(p.Effect=="reyna_dismiss_hidden"&&!AgentKitStates.VisibleTo(p,frame))).ToList();
   if(!SceneActors.Off&&composition.Objects is { } objects)for(var slot=0;slot<objects.Count;slot++){var o=objects[slot];if(o.Kind!="actor"||o.Hidden||o.Id==frame.ActorView?.Id)continue;var (shown,motion,_)=SceneActors.Evaluate(keys,o,frame.TimeMs);if(players.Actor(slot,shown,frame.TimeMs,motion) is { } actor)instances.Add(actor.Instance);}
   if(SpikePresentation.World(frame) is { } spike)instances.Add(spike);
   foreach(var player in instances)
   {
    if(frame.PovBodyGuid<=0&&GpuWorldRenderer.CameraInsidePlayer(player,frame.Camera))continue;
    for(var partIndex=0;partIndex<player.Parts.Count;partIndex++)
    {
     var part=player.Parts[partIndex];var source=part.Vertices;var a=-player.Yaw*Math.PI/180;var c=Math.Cos(a);var s=Math.Sin(a);
     Vertex Read(int i){var k=i*12;var n=new Vector3D(c*source[k+3]-s*source[k+4],s*source[k+3]+c*source[k+4],source[k+5]);if(n.LengthSquared>1e-20)n.Normalize();return new(PlayerPoint(new(source[k],source[k+1],source[k+2]),player.Root,player.Yaw),n,new(source[k+6],source[k+7]));}
     jobs.Add(new($"player_{player.Guid}_{partIndex}",source.Length/12,Read,part.Indices.Length,i=>part.Indices[i],Capture(part.Material),partIndex<player.BodyParts?"character":"weapon",Source(part.Material),part.DoubleSided,part.Blend,part.OpaqueAlpha,player.Opacity,false));
    }
   }
  }
  var hasViewmodel=false;
  if(frame.FirstPersonWeapon&&Environment.GetEnvironmentVariable("MVM_RENDER_NO_VIEWMODEL")!="1"&&Environment.GetEnvironmentVariable("MVM_TRACE_VIEWMODEL_OFF")!="1")
  {
   if(PovFeelModels.For(frame,GeneralPovWeapon.Sample(frame,scene)) is { } model){var before=jobs.Count;AddModel(model,Matrix3D.Identity,"weapon",true,GeneralPovWeapon.ViewmodelFov(frame),PovFeelModels.Mirrored(model));hasViewmodel=jobs.Count>before;}
   else warnings.Add("This frame's first-person viewmodel was unavailable; no substitute gun geometry was invented.");
  }
  var replaySha=match is null?"":ReplayPacks.Active.ReplaySha256;var snapshot=new Snapshot(scene,frame,composition,jobs,hasViewmodel,replaySha,warnings);
  return Task.Run(()=>Write(snapshot,output,width,height,samples,cancellation,progress),cancellation);
 }

 // Source map channels are file-backed and hash-pinned. Keep only descriptors; decode a PNG when its material is exported.
 sealed class WorldChannels
 {
  readonly Dictionary<string,(string Path,string Hash)> normals=new(StringComparer.Ordinal),mra=new(StringComparer.Ordinal);
  internal WorldChannels(GltfScene scene,List<string> warnings)
  {
   if(scene.SourceMap is not { } map)return;
   foreach(var kind in new[]{"normals","mra"})
   {
    var layer=map.Layer(kind);if(layer is null)continue;
    if(ProjectSession.Hash(layer.Path)!=layer.Sha256)throw new InvalidDataException("Photographic map surface manifest changed.");
    using var doc=JsonDocument.Parse(File.ReadAllText(layer.Path));if(doc.RootElement.GetProperty("SceneSha256").GetString()!=scene.SourceSha256)throw new InvalidDataException("Photographic map surface manifest targets another scene.");
    foreach(var row in doc.RootElement.GetProperty("Bindings").EnumerateArray())
    {
     var file=row.GetProperty(kind=="normals"?"NormalFile":"MraFile").GetString()!;if(file!=Path.GetFileName(file))throw new InvalidDataException("Photographic surface file escapes its pinned layer.");
     var name=row.GetProperty("Material").GetString()!;var hash=row.GetProperty(kind=="normals"?"NormalSha256":"MraSha256").GetString()!;
     (kind=="normals"?normals:mra).Add(name,(Path.Combine(layer.Folder,file),hash));
    }
   }
   if(map.Has("normals"))warnings.Add("World normal green-channel inversion is an authored DirectX-to-glTF convention inference; the native map shader convention is unverified.");
  }
  internal BitmapSource? Read(string? name,bool normal)
  {
   if(name is null||!(normal?normals:mra).TryGetValue(name,out var record))return null;if(ProjectSession.Hash(record.Path)!=record.Hash)throw new InvalidDataException("Photographic source surface texture changed.");
   var image=OpenBitmap(record.Path);if(!normal)return image;var pixels=Pixels(image);for(var i=0;i<pixels.Length;i+=4){pixels[i+1]=(byte)(255-pixels[i+1]);pixels[i+3]=255;}return Bitmap(image.PixelWidth,image.PixelHeight,pixels);
  }
 }
 static IEnumerable<Material> Flatten(Material material)=>material is MaterialGroup group?group.Children.SelectMany(Flatten):[material];
 static Result Write(Snapshot snapshot,string output,int width,int height,int samples,CancellationToken cancellation,Action<double>? progress)
 {
  if(Directory.Exists(output)||File.Exists(output))throw new IOException("Photographic scene output must be new.");Directory.CreateDirectory(output);Directory.CreateDirectory(Path.Combine(output,"textures"));
  var views=new List<object>();var accessors=new List<object>();var meshes=new List<object>();var nodes=new List<object>();var materials=new List<Dictionary<string,object>>();var images=new List<object>();var textures=new List<object>();var extensions=new HashSet<string>(StringComparer.Ordinal);
  var materialIds=new Dictionary<(Material,string,bool,bool,bool,double),int>();var textureIds=new Dictionary<BitmapSource,int>(ReferenceEqualityComparer.Instance);var world=new WorldChannels(snapshot.Scene,snapshot.Warnings);
  int Image(BitmapSource bitmap)
  {
   if(textureIds.TryGetValue(bitmap,out var existing))return existing;cancellation.ThrowIfCancellationRequested();var index=images.Count;var file=$"textures/texture-{index:D4}.png";
   // Frozen BitmapFrameDecode pixels are shareable, but BitmapFrame.Create also reads its UI-owned decoder metadata.
   // Texture interchange needs pixel data only; encode a detached source created on this worker.
   var detached=Bitmap(bitmap.PixelWidth,bitmap.PixelHeight,Pixels(bitmap));var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(detached));using(var f=new FileStream(Path.Combine(output,file.Replace('/',Path.DirectorySeparatorChar)),FileMode.CreateNew))encoder.Save(f);
   images.Add(new{uri=file});textures.Add(new{sampler=0,source=index});textureIds.Add(bitmap,index);return index;
  }
  int MaterialFor(MeshJob mesh)
  {
   var surface=mesh.Surface;var key=(surface.Material,mesh.Role,mesh.Double,mesh.Blend,mesh.Opaque,mesh.Opacity);if(materialIds.TryGetValue(key,out var id))return id;
   var leaves=Flatten(surface.Material).ToArray();var diffuse=leaves.OfType<DiffuseMaterial>().FirstOrDefault();var emissive=leaves.OfType<EmissiveMaterial>().FirstOrDefault();var brush=diffuse?.Brush??emissive?.Brush;var bitmap=(brush as ImageBrush)?.ImageSource as BitmapSource;var colour=(brush as SolidColorBrush)?.Color??Colors.White;
   var factor=bitmap is null?new[]{Linear(colour.R),Linear(colour.G),Linear(colour.B),colour.A/255d*mesh.Opacity*(brush?.Opacity??1)}:new[]{1d,1d,1d,mesh.Opacity*(brush?.Opacity??1)};
   SourceMeleeMaterials.TryGet(surface.Material,out var melee);
   if(melee is not null)factor=[Math.Min(1f,melee.Tint.X),Math.Min(1f,melee.Tint.Y),Math.Min(1f,melee.Tint.Z),melee.Opacity*mesh.Opacity];
   if(bitmap is not null&&surface.Alpha is { } recovered)
   {
    var p=Pixels(bitmap);var a=Pixels(recovered);if(bitmap.PixelWidth!=recovered.PixelWidth||bitmap.PixelHeight!=recovered.PixelHeight)throw new InvalidDataException("Recovered source alpha dimensions differ from the imported base colour.");for(var k=3;k<p.Length;k+=4)p[k]=a[k];bitmap=Bitmap(bitmap.PixelWidth,bitmap.PixelHeight,p);
   }
   var pbr=new Dictionary<string,object>{{"baseColorFactor",factor},{"metallicFactor",0d},{"roughnessFactor",.7d}};if(bitmap is not null)pbr["baseColorTexture"]=new{index=Image(bitmap)};
   var source=mesh.Source;
   var normal=surface.Normal??(mesh.Role=="world"?world.Read(source,true):null);var mra=surface.Mra??(mesh.Role=="world"?world.Read(source,false):null);
   var result=new Dictionary<string,object>{{"name",source??mesh.Role+"_material_"+materials.Count},{"pbrMetallicRoughness",pbr},{"doubleSided",mesh.Double},{"extras",new{mvmRole=mesh.Role,mvmSourceName=source??"unavailable"}}};
   if(normal is not null)result["normalTexture"]=new{index=Image(normal)};
   if(mra is not null){var index=Image(OrmBitmap(mra));pbr["metallicFactor"]=1d;pbr["roughnessFactor"]=1d;pbr["metallicRoughnessTexture"]=new{index};result["occlusionTexture"]=new{index};}
   var blend=mesh.Blend||mesh.Opacity<1||factor[3]<1;var mask=surface.Mask;var cutoff=surface.Cutoff;
   if(melee is not null){blend|=melee.Blend;mask|=melee.MaskClip>0;if(melee.MaskClip>0)cutoff=melee.MaskClip;}
   if(!mesh.Opaque&&bitmap is not null&&!blend&&!mask){var p=Pixels(bitmap);if(Enumerable.Range(0,p.Length/4).Any(i=>p[i*4+3]!=255))mask=true;}
   if(surface.Alpha is not null){blend|=surface.AlphaTranslucent;mask|=!surface.AlphaTranslucent;cutoff=surface.AlphaClip;}
   if(blend)result["alphaMode"]="BLEND";else if(mask){result["alphaMode"]="MASK";result["alphaCutoff"]=cutoff>0?cutoff:.5f;}else result["alphaMode"]="OPAQUE";
   if(diffuse is null&&emissive is not null){extensions.Add("KHR_materials_unlit");result["extensions"]=new Dictionary<string,object>{{"KHR_materials_unlit",new{}}};}
   if(melee is not null&&melee.Emission.LengthSquared()>0)
   {
    var e=melee.Emission;
    var strength=Math.Max(1f,Math.Max(e.X,Math.Max(e.Y,e.Z)));
    result["emissiveFactor"]=new[]{e.X/strength,e.Y/strength,e.Z/strength};
    if(melee.EmissionMask is {} coverage)result["emissiveTexture"]=new{index=Image(coverage)};
    if(strength>1){extensions.Add("KHR_materials_emissive_strength");result["extensions"]=new Dictionary<string,object>{{"KHR_materials_emissive_strength",new{emissiveStrength=strength}}};}
   }
   id=materials.Count;materials.Add(result);materialIds.Add(key,id);return id;
  }
  long vertices=0,triangles=0;var binary=Path.Combine(output,"scene.bin");
  using(var stream=new FileStream(binary,FileMode.CreateNew,FileAccess.Write,FileShare.None,1<<20))using(var writer=new BinaryWriter(stream))
  {
   int View(long start,int target){var id=views.Count;views.Add(new{buffer=0,byteOffset=start,byteLength=stream.Position-start,target});return id;}
   int Access(int view,int count,string type,int component=5126,object? min=null,object? max=null){var id=accessors.Count;accessors.Add(new{bufferView=view,byteOffset=0,componentType=component,count,type,min,max});return id;}
   for(var meshIndex=0;meshIndex<snapshot.Meshes.Count;meshIndex++)
   {
    cancellation.ThrowIfCancellationRequested();var mesh=snapshot.Meshes[meshIndex];if(mesh.IndexCount%3!=0)throw new InvalidDataException("Photographic mesh indices are not triangles.");int material;try{material=MaterialFor(mesh);}catch(Exception error){throw new InvalidDataException($"Photographic material export failed for {mesh.Name} ({mesh.Role}, {mesh.Source??"unnamed"}): {error.Message}",error);}var start=stream.Position;var min=new[]{float.PositiveInfinity,float.PositiveInfinity,float.PositiveInfinity};var max=new[]{float.NegativeInfinity,float.NegativeInfinity,float.NegativeInfinity};
    void Coordinate(float value,int axis){if(!float.IsFinite(value))throw new InvalidDataException("Photographic vertex is not finite.");writer.Write(value);min[axis]=Math.Min(min[axis],value);max[axis]=Math.Max(max[axis],value);}
    for(var i=0;i<mesh.Count;i++){var p=GltfPoint(mesh.Vertex(i).P);Coordinate((float)p.X,0);Coordinate((float)p.Y,1);Coordinate((float)p.Z,2);}
    var position=Access(View(start,34962),mesh.Count,"VEC3",min:min,max:max);start=stream.Position;
    for(var i=0;i<mesh.Count;i++){var n=GltfNormal(mesh.Vertex(i).N);writer.Write((float)n.X);writer.Write((float)n.Y);writer.Write((float)n.Z);}var normal=Access(View(start,34962),mesh.Count,"VEC3");start=stream.Position;
    for(var i=0;i<mesh.Count;i++){var uv=mesh.Vertex(i).Uv;writer.Write((float)uv.X);writer.Write((float)uv.Y);}var texture=Access(View(start,34962),mesh.Count,"VEC2");start=stream.Position;
    for(var i=0;i<mesh.IndexCount;i++){var at=mesh.Reverse?(i%3) switch{1=>i+1,2=>i-1,_=>i}:i;var index=mesh.Index(at);if(index<0||index>=mesh.Count)throw new InvalidDataException("Photographic triangle index exceeds its mesh.");writer.Write((uint)index);}var indices=Access(View(start,34963),mesh.IndexCount,"SCALAR",5125);
    meshes.Add(new{name=mesh.Name,primitives=new[]{new{attributes=new Dictionary<string,int>{{"POSITION",position},{"NORMAL",normal},{"TEXCOORD_0",texture}},indices,material,mode=4}},extras=new{mvmRole=mesh.Role,mvmSourceName=mesh.Source}});nodes.Add(new{name=mesh.Name,mesh=meshes.Count-1});vertices+=mesh.Count;triangles+=mesh.IndexCount/3;progress?.Invoke((meshIndex+1d)/Math.Max(1,snapshot.Meshes.Count));
   }
   writer.Flush();stream.Flush(true);
  }
  var gltf=Path.Combine(output,"scene.gltf");File.WriteAllText(gltf,JsonSerializer.Serialize(new{asset=new{version="2.0",generator="MVM photographic posed CPU export"},buffers=new[]{new{uri="scene.bin",byteLength=new FileInfo(binary).Length}},bufferViews=views,accessors,materials,images,textures,samplers=new[]{new{magFilter=9729,minFilter=9987,wrapS=10497,wrapT=10497}},meshes,nodes,scenes=new[]{new{nodes=Enumerable.Range(0,nodes.Count).ToArray()}},scene=0,extensionsUsed=extensions.Count>0?extensions.ToArray():null},Json));
  var frame=snapshot.Frame;var settings=snapshot.Composition;var basis=NativeStage.CameraBasis(frame.Camera);var toward=new Vector3D(-.5,-.5,1);var tint=GpuWorldRenderer.EnvironmentSunTint(settings);var sunRgb=new[]{tint.R,tint.G,tint.B};var skyRgb=new[]{1d,1d,1d};
  if(snapshot.Scene.SourceMap is { } map){var native=SourceLighting.Load(map);toward=-GpuWorldRenderer.EnvironmentSunDirection(settings,native.SunDirectionNative);sunRgb[0]*=native.SunTint.R;sunRgb[1]*=native.SunTint.G;sunRgb[2]*=native.SunTint.B;skyRgb=new[]{(double)native.SkyTint.R,native.SkyTint.G,native.SkyTint.B};}toward.Normalize();
  var metadata=Path.Combine(output,"scene.json");File.WriteAllText(metadata,JsonSerializer.Serialize(new
  {
   schema="mvm-photographic-scene-1",scene="scene.gltf",source=new{sceneSha256=snapshot.Scene.SourceSha256,replaySha256=snapshot.ReplaySha,timeMs=frame.TimeMs,posedGeometry=true},
   coordinates=new{geometry="glTF metres Y-up: MVM(x,z,-y)/100",camera="MVM right-handed Z-up metres; glTF import into Blender restores these axes"},
   camera=new{position=new[]{frame.Camera.X*.01,frame.Camera.Y*.01,frame.Camera.Z*.01},forward=new[]{basis.Forward.X,basis.Forward.Y,basis.Forward.Z},up=new[]{basis.Up.X,basis.Up.Y,basis.Up.Z},horizontalFovDegrees=frame.Camera.Fov,depthOfField=settings.DepthOfField,autoFocus=settings.AutoFocus,focusDistance=settings.FocusDistanceCm*.01,fStop=settings.ApertureFStop,blurStrength=settings.BlurStrength},
   render=new{width,height,samples,seed=0,nativeFinish=true},
   lighting=new{towardSun=new[]{toward.X,toward.Y,toward.Z},sunRgb,skyRgb,sunStrength=3d*(settings.CustomLighting?settings.SunIntensity:1),skyStrength=.5*(settings.CustomLighting?settings.SkyIntensity:1),sunWarmth=settings.CustomLighting?settings.SunWarmth:.25,sunAngularSizeDegrees=settings.CustomLighting?settings.SunAngularSize:.5357,calibration="Cycles material lighting: sun 3 times authored intensity; sky 0.5 times authored intensity; native source sun RGB. MVM sky and effects are applied in the native finish."},
   look=settings,geometry=new{meshes=meshes.Count,vertices,triangles,materials=materials.Count,hasViewmodel=snapshot.HasViewmodel},limitations=snapshot.Warnings
  },Json));
  return new(output,gltf,metadata,meshes.Count,vertices,triangles,materials.Count,snapshot.HasViewmodel);
 }
}
