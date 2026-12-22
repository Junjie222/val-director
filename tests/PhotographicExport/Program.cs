using System.Collections;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;

static class Program
{
 const BindingFlags All=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static|BindingFlags.Instance;
 [STAThread]
 static int Main(string[] args)
 {
  if(args.Length!=2){Console.Error.WriteLine("PhotographicExport <app-dll> <new-output-directory>");return 2;}
  var dll=Path.GetFullPath(args[0]);var output=Path.GetFullPath(args[1]);if(Directory.Exists(output))throw new IOException("Use a new output folder.");Directory.CreateDirectory(output);
  AssemblyLoadContext.Default.Resolving+=(_,name)=>{var p=Path.Combine(Path.GetDirectoryName(dll)!,name.Name+".dll");return File.Exists(p)?AssemblyLoadContext.Default.LoadFromAssemblyPath(p):null;};
  var checks=new List<string>();
  void Check(string name,bool value){if(!value)throw new InvalidDataException(name);checks.Add(name);Console.WriteLine("PASS "+name);}
  try
  {
   var assembly=AssemblyLoadContext.Default.LoadFromAssemblyPath(dll);Type T(string name)=>assembly.GetType("ValorantMvm."+name,true)!;
   var exporter=assembly.GetType("ValorantMvm.PhotographicSceneExport");Check("CPU photographic scene exporter exists",exporter is not null);
   object? Invoke(string name,params object?[] a)=>exporter!.GetMethod(name,All)!.Invoke(null,a);
   var axis=(Point3D)Invoke("GltfPoint",new Point3D(100,200,300))!;Check("Centimetres Z-up convert to glTF metres Y-up",axis==new Point3D(1,3,-2));
   var normal=(Vector3D)Invoke("GltfNormal",new Vector3D(0,0,1))!;Check("Normal axes rotate without a handedness reflection",normal==new Vector3D(0,1,0));
   var placed=(Point3D)Invoke("PlayerPoint",new Point3D(100,0,50),new Point3D(1000,2000,300),90d)!;
   Check("Player pose uses GPU negative yaw and recorded root once",(placed-new Point3D(1000,1900,350)).Length<1e-8);
   var scaled=(Vector3D)Invoke("ViewmodelRemap",new Vector3D(10,20,30),90d,Math.Atan(.5)*360/Math.PI)!;
   Check("Viewmodel FOV remaps only lateral and vertical coordinates",(scaled-new Vector3D(10,40,60)).Length<1e-8);
   var source=new byte[]{160,80,40,123};var mra=BitmapSource.Create(1,1,96,96,PixelFormats.Bgra32,null,source,4);mra.Freeze();
   var orm=(BitmapSource)Invoke("OrmBitmap",mra)!;var bytes=new byte[4];orm.CopyPixels(bytes,4,0);
   Check("Linear MRA transports into glTF ORM without gamma or source alpha",bytes.AsSpan().SequenceEqual(new byte[]{40,80,160,255}));

   var scene=Activator.CreateInstance(T("GltfScene"))!;var models=(Model3DGroup)T("GltfScene").GetProperty("Model")!.GetValue(scene)!;
   var pixels=new byte[]{20,40,80,255};var bitmap=BitmapSource.Create(1,1,96,96,PixelFormats.Bgra32,null,pixels,4);bitmap.Freeze();
   var material=new DiffuseMaterial(new ImageBrush(bitmap));material.Freeze();
   var geometry=new MeshGeometry3D{Positions=new Point3DCollection{new(100,200,300),new(200,200,300),new(100,300,300)},
    Normals=new Vector3DCollection{new(0,0,1),new(0,0,1),new(0,0,1)},TextureCoordinates=new PointCollection{new(0,0),new(1,0),new(0,1)},TriangleIndices=new Int32Collection{0,1,2}};
   var model=new GeometryModel3D(geometry,material);model.Freeze();models.Children.Add(model);
   var reflected=geometry.CloneCurrentValue();reflected.Normals=new Vector3DCollection{new(1,1,0),new(1,1,0),new(1,1,0)};
   var second=new GeometryModel3D(reflected,material){Transform=new ScaleTransform3D(-1,2,1)};second.Freeze();models.Children.Add(second);models.Freeze();
   var names=(IDictionary)T("GltfScene").GetProperty("GpuSourceMaterialNames",All)!.GetValue(scene)!;names.Add(material,"Concrete_fixture");
   var surfaceType=T("CharacterMaterials").GetNestedType("Surface",All)!;var surface=Activator.CreateInstance(surfaceType,All,null,new object?[]{"Concrete_fixture",null,mra},null)!;
   var surfaces=T("CharacterMaterials").GetField("surfaces",All)!.GetValue(null)!;surfaces.GetType().GetMethod("Add")!.Invoke(surfaces,new[]{material,surface});
   var camera=Activator.CreateInstance(T("CameraPose"),new object[]{0d,0d,150d,0d,0d,0d,60d})!;
   var ctor=T("ReplayFrame").GetConstructors().Single();var parameters=ctor.GetParameters();var arguments=parameters.Select(p=>p.HasDefaultValue?p.DefaultValue:p.ParameterType.IsValueType?Activator.CreateInstance(p.ParameterType):null).ToArray();
   for(var i=0;i<parameters.Length;i++)arguments[i]=parameters[i].Name switch{"TimeMs"=>1234L,"Camera"=>camera,"Magazine" or "Reserve"=>-1,"MotionEvidence"=>"CPU fixture","FirstPersonWeapon"=>false,_=>arguments[i]};
   var frame=ctor.Invoke(arguments);var settings=Activator.CreateInstance(T("CompositionSettings"),true)!;
   foreach(var (property,value) in new (string,object)[]{("CustomLighting",true),("SunIntensity",0d),("SkyIntensity",0d),("SunWarmth",.42d),("Temperature",.33d),("BlurStrength",3d),("DepthOfField",true),("GrainAmount",.5d),("LensFlare",true),("ShaftAmount",1d)})T("CompositionSettings").GetProperty(property)!.SetValue(settings,value);
   var keys=T("SceneKeyAnimation").GetField("Empty",All)!.GetValue(null)!;
   using var ownedStore=(IDisposable)Activator.CreateInstance(T("PhotographicStorage"),All,null,new object?[]{Path.Combine(output,"owned-work"),"export-fixture","export-session"},null)!;
   using var ownedJob=(IDisposable)T("PhotographicStorage").GetMethod("CreateJob",All)!.Invoke(ownedStore,null)!;
   var target=(string)ownedJob.GetType().GetProperty("SceneDirectory",All)!.GetValue(ownedJob)!;var task=(Task)Invoke("ExportLoadedAsync",scene,null,frame,settings,keys,target,64,64,8,CancellationToken.None,null)!;task.GetAwaiter().GetResult();
   Check("Owned photographic job exports a real CPU scene",File.Exists(Path.Combine(target,"scene.gltf")));
   using var document=JsonDocument.Parse(File.ReadAllText(Path.Combine(target,"scene.gltf")));var root=document.RootElement;
   Check("Streamed external binary exists with recorded exact byte length",new FileInfo(Path.Combine(target,"scene.bin")).Length==root.GetProperty("buffers")[0].GetProperty("byteLength").GetInt64());
   var primitive=root.GetProperty("meshes")[0].GetProperty("primitives")[0];var accessors=root.GetProperty("accessors");var p=accessors[primitive.GetProperty("attributes").GetProperty("POSITION").GetInt32()];
   Check("POSITION accessor includes correct converted bounds",p.GetProperty("min").EnumerateArray().Select(x=>x.GetDouble()).SequenceEqual(new[]{1d,3d,-3d})&&p.GetProperty("max").EnumerateArray().Select(x=>x.GetDouble()).SequenceEqual(new[]{2d,3d,-2d}));
   var mirrored=root.GetProperty("meshes")[1].GetProperty("primitives")[0];var views=root.GetProperty("bufferViews");long Offset(int accessor)=>views[accessors[accessor].GetProperty("bufferView").GetInt32()].GetProperty("byteOffset").GetInt64();
   using(var binary=new BinaryReader(File.OpenRead(Path.Combine(target,"scene.bin"))))
   {
    binary.BaseStream.Position=Offset(mirrored.GetProperty("indices").GetInt32());Check("Reflected geometry reverses triangle winding exactly once",new[]{binary.ReadUInt32(),binary.ReadUInt32(),binary.ReadUInt32()}.SequenceEqual(new uint[]{0,2,1}));
    binary.BaseStream.Position=Offset(mirrored.GetProperty("attributes").GetProperty("NORMAL").GetInt32());var n=new Vector3D(binary.ReadSingle(),binary.ReadSingle(),binary.ReadSingle());var expected=new Vector3D(-1,0,-.5);expected.Normalize();Check("Nonuniform geometry transforms normals by inverse transpose",(n-expected).Length<1e-6);
   }
   var mat=root.GetProperty("materials")[0];Check("World source name and role remain available to photographic material classification",mat.GetProperty("extras").GetProperty("mvmRole").GetString()=="world"&&mat.GetProperty("extras").GetProperty("mvmSourceName").GetString()=="Concrete_fixture");
   string TextureFile(int index)=>Path.Combine(target,root.GetProperty("images")[root.GetProperty("textures")[index].GetProperty("source").GetInt32()].GetProperty("uri").GetString()!.Replace('/',Path.DirectorySeparatorChar));
   var bc=mat.GetProperty("pbrMetallicRoughness").GetProperty("baseColorTexture").GetProperty("index").GetInt32();using(var stream=File.OpenRead(TextureFile(bc))){var b=new PngBitmapDecoder(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];var value=new byte[4];new FormatConvertedBitmap(b,PixelFormats.Bgra32,null,0).CopyPixels(value,4,0);Check("Imported tinted base-colour bytes are exported once without double tint",value.AsSpan().SequenceEqual(pixels));}
   var mr=mat.GetProperty("pbrMetallicRoughness").GetProperty("metallicRoughnessTexture").GetProperty("index").GetInt32();using(var stream=File.OpenRead(TextureFile(mr))){var b=new PngBitmapDecoder(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];var value=new byte[4];new FormatConvertedBitmap(b,PixelFormats.Bgra32,null,0).CopyPixels(value,4,0);Check("Exported ORM PNG preserves tested linear channels",value.AsSpan().SequenceEqual(new byte[]{40,80,160,255}));}
   using var metadata=JsonDocument.Parse(File.ReadAllText(Path.Combine(target,"scene.json")));Check("Metadata carries fixed replay time, camera and explicit format",metadata.RootElement.GetProperty("schema").GetString()=="mvm-photographic-scene-1"&&metadata.RootElement.GetProperty("source").GetProperty("timeMs").GetInt64()==1234);
   var lighting=metadata.RootElement.GetProperty("lighting");
   Check("Owner zero-sun composition stays zero through Cycles calibration",lighting.GetProperty("sunStrength").GetDouble()==0);
   Check("Owner zero-sky composition stays zero through Cycles calibration",lighting.GetProperty("skyStrength").GetDouble()==0);
   Check("Owner authored sun warmth survives photographic metadata",Math.Abs(lighting.GetProperty("sunWarmth").GetDouble()-.42)<1e-9);
   Check("Photographic plate requests the native MVM finish",metadata.RootElement.GetProperty("render").GetProperty("nativeFinish").GetBoolean());
   var look=metadata.RootElement.GetProperty("look");Check("Authored grade and film controls survive photographic metadata",Math.Abs(look.GetProperty("Temperature").GetDouble()-.33)<1e-9&&look.GetProperty("GrainAmount").GetDouble()==.5&&look.GetProperty("LensFlare").GetBoolean());
   Check("Authored lens and shafts remain available to the native finish",look.GetProperty("DepthOfField").GetBoolean()&&look.GetProperty("BlurStrength").GetDouble()==3&&look.GetProperty("ShaftAmount").GetDouble()==1);
   // A live Studio may own mutable auxiliary bitmaps even when its base material is frozen.
   // Exercise the real worker export rather than only an already-frozen interchange fixture.
   var liveAlpha=new WriteableBitmap(1,1,96,96,PixelFormats.Bgra32,null);liveAlpha.WritePixels(new Int32Rect(0,0,1,1),new byte[]{0,0,0,96},4,0);
   var alphaMap=(IDictionary)T("GltfScene").GetProperty("GpuSourceAlpha",All)!.GetValue(scene)!;alphaMap[material]=((BitmapSource)liveAlpha,false,.25f);
   var mutableTarget=Path.Combine(output,"mutable-studio-channels");var mutableTask=(Task)Invoke("ExportLoadedAsync",scene,null,frame,settings,keys,mutableTarget,64,64,8,CancellationToken.None,null)!;mutableTask.GetAwaiter().GetResult();
   Check("Live dispatcher-owned source alpha exports successfully on the worker",File.Exists(Path.Combine(mutableTarget,"scene.gltf")));
   Check("Export capture does not freeze the live Studio alpha bitmap",!liveAlpha.IsFrozen);
   using var mutableDocument=JsonDocument.Parse(File.ReadAllText(Path.Combine(mutableTarget,"scene.gltf")));var mutableRoot=mutableDocument.RootElement;var mutableMaterial=mutableRoot.GetProperty("materials")[0];var mutableTexture=mutableMaterial.GetProperty("pbrMetallicRoughness").GetProperty("baseColorTexture").GetProperty("index").GetInt32();var mutableImage=mutableRoot.GetProperty("textures")[mutableTexture].GetProperty("source").GetInt32();
   using(var stream=File.OpenRead(Path.Combine(mutableTarget,mutableRoot.GetProperty("images")[mutableImage].GetProperty("uri").GetString()!.Replace('/',Path.DirectorySeparatorChar)))){var b=new PngBitmapDecoder(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];var value=new byte[4];new FormatConvertedBitmap(b,PixelFormats.Bgra32,null,0).CopyPixels(value,4,0);Check("Captured source alpha bytes and cutoff survive worker export",value[3]==96&&Math.Abs(mutableMaterial.GetProperty("alphaCutoff").GetDouble()-.25)<1e-6);}
   // Cloning a mutable MaterialGroup changes its identity. Surface and alpha bindings must
   // be captured from the original, and their dispatcher-owned bitmaps must be copied too.
   WriteableBitmap LiveBitmap(byte[] value){var image=new WriteableBitmap(1,1,96,96,PixelFormats.Bgra32,null);image.WritePixels(new Int32Rect(0,0,1,1),value,4,0);return image;}
   var groupScene=Activator.CreateInstance(T("GltfScene"))!;var groupModels=(Model3DGroup)T("GltfScene").GetProperty("Model")!.GetValue(groupScene)!;
   var liveBase=LiveBitmap(new byte[]{23,61,147,255});var liveNormal=LiveBitmap(new byte[]{209,113,241,255});var liveMra=LiveBitmap(new byte[]{181,67,13,255});var groupAlpha=LiveBitmap(new byte[]{0,0,0,112});
   var liveBrush=new ImageBrush(liveBase);var liveDiffuse=new DiffuseMaterial(liveBrush);var liveGroup=new MaterialGroup();liveGroup.Children.Add(liveDiffuse);
   groupModels.Children.Add(new GeometryModel3D(geometry,liveGroup){BackMaterial=liveGroup});
   var groupNames=(IDictionary)T("GltfScene").GetProperty("GpuSourceMaterialNames",All)!.GetValue(groupScene)!;groupNames.Add(liveGroup,"Mutable_group_fixture");
   var groupSurface=Activator.CreateInstance(surfaceType,All,null,new object?[]{"Mutable_group_fixture",liveNormal,liveMra},null)!;surfaces.GetType().GetMethod("Add")!.Invoke(surfaces,new[]{liveGroup,groupSurface});
   var groupAlphaMap=(IDictionary)T("GltfScene").GetProperty("GpuSourceAlpha",All)!.GetValue(groupScene)!;groupAlphaMap[liveGroup]=((BitmapSource)groupAlpha,false,.25f);
   var groupMaskMap=(IDictionary)T("GltfScene").GetProperty("GpuMaskCutoff",All)!.GetValue(groupScene)!;groupMaskMap[liveGroup]=.25f;
   // An independent all-opaque texture makes a lost explicit mask binding observable.
   var maskBrush=new ImageBrush(liveBase);var maskOnlyMaterial=new DiffuseMaterial(maskBrush);groupModels.Children.Add(new GeometryModel3D(geometry,maskOnlyMaterial));groupNames.Add(maskOnlyMaterial,"Explicit_mask_fixture");groupMaskMap[maskOnlyMaterial]=.375f;
   var ownerThread=Environment.CurrentManagedThreadId;var workerThread=ownerThread;
   var groupTarget=Path.Combine(output,"mutable-material-group");var groupTask=(Task)Invoke("ExportLoadedAsync",groupScene,null,frame,settings,keys,groupTarget,64,64,8,CancellationToken.None,(Action<double>)(_=>workerThread=Environment.CurrentManagedThreadId))!;groupTask.GetAwaiter().GetResult();
   Check("Mutable material group exports through the real worker",workerThread!=ownerThread&&File.Exists(Path.Combine(groupTarget,"scene.gltf")));
   Check("Capture preserves mutable source material hierarchy",!liveGroup.IsFrozen&&!liveDiffuse.IsFrozen&&!liveBrush.IsFrozen&&!maskOnlyMaterial.IsFrozen&&!maskBrush.IsFrozen);
   Check("Capture preserves mutable source base and auxiliary bitmaps",!liveBase.IsFrozen&&!liveNormal.IsFrozen&&!liveMra.IsFrozen&&!groupAlpha.IsFrozen);
   using var groupDocument=JsonDocument.Parse(File.ReadAllText(Path.Combine(groupTarget,"scene.gltf")));var groupRoot=groupDocument.RootElement;var groupMaterial=groupRoot.GetProperty("materials").EnumerateArray().Single(x=>x.GetProperty("name").GetString()=="Mutable_group_fixture");var groupPbr=groupMaterial.GetProperty("pbrMetallicRoughness");
   Check("Mutable material source name and double-sided flag survive identity change",groupMaterial.GetProperty("extras").GetProperty("mvmSourceName").GetString()=="Mutable_group_fixture"&&groupMaterial.GetProperty("extras").GetProperty("mvmRole").GetString()=="world"&&groupMaterial.GetProperty("doubleSided").GetBoolean());
   byte[] GroupTexture(int index)
   {
    var image=groupRoot.GetProperty("textures")[index].GetProperty("source").GetInt32();var file=Path.Combine(groupTarget,groupRoot.GetProperty("images")[image].GetProperty("uri").GetString()!.Replace('/',Path.DirectorySeparatorChar));using var stream=File.OpenRead(file);var imageSource=new PngBitmapDecoder(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];var value=new byte[4];new FormatConvertedBitmap(imageSource,PixelFormats.Bgra32,null,0).CopyPixels(value,4,0);return value;
   }
   Check("Mutable base colour and original-identity recovered alpha survive capture",GroupTexture(groupPbr.GetProperty("baseColorTexture").GetProperty("index").GetInt32()).AsSpan().SequenceEqual(new byte[]{23,61,147,112}));
   Check("Mutable normal channel preserves its original bytes",GroupTexture(groupMaterial.GetProperty("normalTexture").GetProperty("index").GetInt32()).AsSpan().SequenceEqual(new byte[]{209,113,241,255}));
   var groupOrm=groupPbr.GetProperty("metallicRoughnessTexture").GetProperty("index").GetInt32();Check("Mutable MRA becomes ORM with its original surface binding",GroupTexture(groupOrm).AsSpan().SequenceEqual(new byte[]{13,67,181,255})&&groupMaterial.GetProperty("occlusionTexture").GetProperty("index").GetInt32()==groupOrm&&groupPbr.GetProperty("metallicFactor").GetDouble()==1&&groupPbr.GetProperty("roughnessFactor").GetDouble()==1);
   Check("Mutable recovered alpha retains MASK mode and source cutoff",groupMaterial.GetProperty("alphaMode").GetString()=="MASK"&&Math.Abs(groupMaterial.GetProperty("alphaCutoff").GetDouble()-.25)<1e-6);
   var explicitMask=groupRoot.GetProperty("materials").EnumerateArray().Single(x=>x.GetProperty("name").GetString()=="Explicit_mask_fixture");Check("Original-identity explicit mask survives an all-opaque base texture",explicitMask.GetProperty("alphaMode").GetString()=="MASK"&&Math.Abs(explicitMask.GetProperty("alphaCutoff").GetDouble()-.375)<1e-6&&!explicitMask.GetProperty("doubleSided").GetBoolean());
   liveBrush.Opacity=.75;liveBase.WritePixels(new Int32Rect(0,0,1,1),new byte[]{1,2,3,255},4,0);liveNormal.WritePixels(new Int32Rect(0,0,1,1),new byte[]{4,5,6,255},4,0);liveMra.WritePixels(new Int32Rect(0,0,1,1),new byte[]{7,8,9,255},4,0);groupAlpha.WritePixels(new Int32Rect(0,0,1,1),new byte[]{0,0,0,44},4,0);
   Check("Editor material and bitmaps remain writable after worker export",liveBrush.Opacity==.75&&!liveGroup.IsFrozen&&!liveBase.IsFrozen&&!liveNormal.IsFrozen&&!liveMra.IsFrozen&&!groupAlpha.IsFrozen);
   // A frozen decoder frame still retains a dispatcher-owned decoder for its metadata.
   // Native PNG surface channels must be encoded from pixels without touching that decoder.
   BitmapFrame DecodedPng(byte[] value)
   {
    var image=BitmapSource.Create(1,1,96,96,PixelFormats.Bgra32,null,value,4);image.Freeze();var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));using var stream=new MemoryStream();encoder.Save(stream);stream.Position=0;var decoded=new PngBitmapDecoder(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];decoded.Freeze();return decoded;
   }
   var decodedNormal=DecodedPng(new byte[]{211,119,239,255});var decodedMra=DecodedPng(new byte[]{179,71,17,255});
   Check("OnLoad decoded PNG surface fixtures are frozen on the caller",decodedNormal.IsFrozen&&decodedMra.IsFrozen);
   var decodedScene=Activator.CreateInstance(T("GltfScene"))!;var decodedModels=(Model3DGroup)T("GltfScene").GetProperty("Model")!.GetValue(decodedScene)!;var decodedMaterial=new DiffuseMaterial(new ImageBrush(bitmap));decodedMaterial.Freeze();var decodedModel=new GeometryModel3D(geometry,decodedMaterial);decodedModel.Freeze();decodedModels.Children.Add(decodedModel);decodedModels.Freeze();
   var decodedNames=(IDictionary)T("GltfScene").GetProperty("GpuSourceMaterialNames",All)!.GetValue(decodedScene)!;decodedNames.Add(decodedMaterial,"Decoded_native_surface_fixture");var decodedSurface=Activator.CreateInstance(surfaceType,All,null,new object?[]{"Decoded_native_surface_fixture",decodedNormal,decodedMra},null)!;surfaces.GetType().GetMethod("Add")!.Invoke(surfaces,new[]{decodedMaterial,decodedSurface});
   workerThread=ownerThread;var decodedTarget=Path.Combine(output,"frozen-decoder-channels");var decodedTask=(Task)Invoke("ExportLoadedAsync",decodedScene,null,frame,settings,keys,decodedTarget,64,64,8,CancellationToken.None,(Action<double>)(_=>workerThread=Environment.CurrentManagedThreadId))!;decodedTask.GetAwaiter().GetResult();
   Check("Frozen decoded PNG channels export through the real worker",workerThread!=ownerThread&&File.Exists(Path.Combine(decodedTarget,"scene.gltf")));
   using var decodedDocument=JsonDocument.Parse(File.ReadAllText(Path.Combine(decodedTarget,"scene.gltf")));var decodedRoot=decodedDocument.RootElement;var decodedOutputMaterial=decodedRoot.GetProperty("materials")[0];var decodedPbr=decodedOutputMaterial.GetProperty("pbrMetallicRoughness");
   byte[] DecodedTexture(int index)
   {
    var image=decodedRoot.GetProperty("textures")[index].GetProperty("source").GetInt32();var file=Path.Combine(decodedTarget,decodedRoot.GetProperty("images")[image].GetProperty("uri").GetString()!.Replace('/',Path.DirectorySeparatorChar));using var stream=File.OpenRead(file);var imageSource=new PngBitmapDecoder(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];var value=new byte[4];new FormatConvertedBitmap(imageSource,PixelFormats.Bgra32,null,0).CopyPixels(value,4,0);return value;
   }
   Check("Frozen decoded normal PNG preserves its pixels across worker encoding",DecodedTexture(decodedOutputMaterial.GetProperty("normalTexture").GetProperty("index").GetInt32()).AsSpan().SequenceEqual(new byte[]{211,119,239,255}));
   Check("Frozen decoded MRA PNG preserves its linear ORM channels",DecodedTexture(decodedPbr.GetProperty("metallicRoughnessTexture").GetProperty("index").GetInt32()).AsSpan().SequenceEqual(new byte[]{17,71,179,255}));
   Check("Decoded native surface binding keeps its source name",decodedOutputMaterial.GetProperty("name").GetString()=="Decoded_native_surface_fixture"&&decodedNormal.IsFrozen&&decodedMra.IsFrozen);
   var finishedImage=Path.Combine(output,"final-user-render.png");File.WriteAllText(finishedImage,"user output");var finishedReceipt=finishedImage+".photographic.json";File.WriteAllText(finishedReceipt,JsonSerializer.Serialize(new{complete=true,output=finishedImage}));
   ownedJob.GetType().GetMethod("Complete",All)!.Invoke(ownedJob,new object[]{finishedReceipt});var ownedDirectory=(string)ownedJob.GetType().GetProperty("Directory",All)!.GetValue(ownedJob)!;ownedJob.Dispose();
   var cleaned=T("PhotographicStorage").GetMethod("CleanupCompleted",All)!.Invoke(ownedStore,new object[]{new[]{ownedDirectory}})!;
   Check("Completed owned scene cleanup preserves the external final render and its receipt",(int)cleaned.GetType().GetProperty("Deleted")!.GetValue(cleaned)! ==1&&!Directory.Exists(ownedDirectory)&&File.ReadAllText(finishedImage)=="user output"&&File.Exists(finishedReceipt));
   File.WriteAllText(Path.Combine(output,"verification.json"),JsonSerializer.Serialize(new{Passed=true,Checks=checks},new JsonSerializerOptions{WriteIndented=true}));return 0;
  }
  catch(Exception e){var error=e is TargetInvocationException{InnerException:not null} x?x.InnerException!:e;Console.Error.WriteLine(error);File.WriteAllText(Path.Combine(output,"verification.json"),JsonSerializer.Serialize(new{Passed=false,Checks=checks,Error=error.ToString()},new JsonSerializerOptions{WriteIndented=true}));return 1;}
 }
}
