using OpenTK.Graphics.OpenGL4;
using System.Windows.Media.Media3D;
namespace ValorantMvm;
sealed partial class GpuWorldRenderer
{
 sealed class ObjectGpu
 {
  internal required GpuMesh Mesh;internal required float[] Source,World;internal required int[] Indices;internal Matrix3D Transform;
  internal bool Matches(RecordedPlayers.Part part,Matrix3D transform)=>ReferenceEquals(Source,part.Vertices)&&Transform==transform;
 }
 NativePropCatalog? props;readonly Dictionary<(string,int),ObjectGpu> objectGpu=[];readonly List<(SceneObjectPose Pose,RecordedPlayers.Part Part,float[] World,GpuMesh Mesh)> objectParts=[];
 readonly HashSet<Material> objectMaterials=new(ReferenceEqualityComparer.Instance);
 internal int SceneObjectMeshCount=>objectGpu.Count;internal int SceneObjectOwnedMaterialCount=>objectMaterials.Count;internal int LastSceneProps {get;private set;}
 internal int LastRecordedMapProps {get;private set;}
 internal int SceneObjectVertexUpdates {get;private set;}internal int SceneObjectIndexUploads {get;private set;}
 GpuMaterial ObjectMaterial(RecordedPlayers.Part part,float opacity=1f){if(!materials.ContainsKey(part.Material))objectMaterials.Add(part.Material);return PlayerMaterial(part,opacity);}
 void ReleaseObjectMaterials(HashSet<Material> used)
 {
  var stale=objectMaterials.Where(m=>!used.Contains(m)).ToArray();if(stale.Length==0)return;GL.Finish();
  foreach(var m in stale)
  {
   var gpu=materials[m];materials.Remove(m);objectMaterials.Remove(m);foreach(var k in playerMaterialVariants.Keys.Where(k=>ReferenceEquals(k.Material,m)).ToArray())playerMaterialVariants.Remove(k);
   foreach(var tex in new[]{gpu.Texture,gpu.AlphaTexture}.Where(t=>t!=0&&t!=whiteTexture).Distinct())
   {if(materials.Values.Any(v=>v.Texture==tex||v.AlphaTexture==tex))continue;if(handles.Remove(tex,out var handle))GL.Arb.MakeTextureHandleNonResident(handle);GL.DeleteTexture(tex);foreach(var k in bitmapTextures.Where(p=>p.Value==tex).Select(p=>p.Key).ToArray())bitmapTextures.Remove(k);foreach(var k in alphaBitmapTextures.Where(p=>p.Value==tex).Select(p=>p.Key).ToArray())alphaBitmapTextures.Remove(k);}
  }
 }
 static float[] ObjectVertices(RecordedPlayers.Part part,Matrix3D transform)
 {
  var normal=transform;normal.OffsetX=normal.OffsetY=normal.OffsetZ=0;normal.Invert();normal=new(normal.M11,normal.M21,normal.M31,0,normal.M12,normal.M22,normal.M32,0,normal.M13,normal.M23,normal.M33,0,0,0,0,1);
  var v=(float[])part.Vertices.Clone();for(var k=0;k<v.Length;k+=12){var p=transform.Transform(new Point3D(v[k],v[k+1],v[k+2]));var n=normal.Transform(new Vector3D(v[k+3],v[k+4],v[k+5]));if(n.LengthSquared>0)n.Normalize();v[k]=(float)p.X;v[k+1]=(float)p.Y;v[k+2]=(float)p.Z;v[k+3]=(float)n.X;v[k+4]=(float)n.Y;v[k+5]=(float)n.Z;}return v;
 }
 // Orbs, breakable parts, level walls and doors of the match (MatchMapObjects.cs), as they stood at this time.
 MapObjectAssets? mapObjectAssets;internal int LastMatchMapObjects {get;private set;}
 (SceneObjectPose Pose,MapObjectAsset Asset)[] MatchObjectsAt(long time)
 {
  if(mapPreview||scene.SourceMap is null){LastMatchMapObjects=0;return [];}
  mapObjectAssets??=MapObjectAssets.Shared(scene.SourceMap);(SceneObjectPose Pose,MapObjectAsset Asset)[] shown=mapObjectAssets.Count==0?[]:[..MatchMapObjects.LoadBundled().At(time,mapObjectAssets).Where(o=>mapObjectAssets.Load(o.Asset) is not null)];
  LastMatchMapObjects=shown.Length;return shown;
 }
 void PrepareObjects(CompositionSettings settings,long time)
 {
  objectParts.Clear();screenStates.Clear();var active=new HashSet<(string,int)>();var objects=SceneObjects.At(settings,time).Where(p=>p.Object.Kind is "prop" or "screen").ToArray();LastSceneProps=objects.Count(p=>p.Object.Kind=="prop");
  var recorded=scene.SourceMap==null||mapPreview?null:ReplayPacks.Active.MapProps;
  var mapObjects=recorded!=null&&recorded.SceneSha256==scene.SourceSha256?recorded.At(time).ToArray():[];
  LastRecordedMapProps=mapObjects.Length;var changing=MatchObjectsAt(time);
  foreach(var pose in objects.Concat(mapObjects).Concat(changing.Select(o=>o.Pose)))
  {
   ScreenRuntime.State? screen=null;RecordedPlayers.Part[] parts;
   if(pose.Object.Kind=="screen"){screen=ScreenRuntime.Evaluate(pose.Object,time,liveScreens);screenStates.Add((pose,screen));parts=screen.Model.Parts;}
   else if(pose.Object.Id.StartsWith("captured-map/",StringComparison.Ordinal))parts=recorded!.Load(pose.Object.Asset!);
   else if(pose.Object.Id.StartsWith(MatchMapObjects.IdPrefix,StringComparison.Ordinal))parts=mapObjectAssets!.Load(changing.First(o=>ReferenceEquals(o.Pose,pose)).Asset)!;
   else{props??=new(scene);parts=props.Load(pose.Object.Asset!);}
   for(var i=0;i<parts.Length;i++)
   {
    var part=parts[i];var key=(pose.Object.Id,i);active.Add(key);
    if(!objectGpu.TryGetValue(key,out var cached))
    {
     var vao=GL.GenVertexArray();var vb=GL.GenBuffer();var eb=GL.GenBuffer();GL.BindVertexArray(vao);GL.BindBuffer(BufferTarget.ArrayBuffer,vb);GL.BindBuffer(BufferTarget.ElementArrayBuffer,eb);Attributes();GL.BindVertexArray(0);
     cached=new(){Mesh=new(vao,vb,eb,0,ObjectMaterial(part),part.DoubleSided,new(0,0,0,0,0,0,true)),Source=[],World=[],Indices=[]};objectGpu.Add(key,cached);
    }
    var mesh=cached.Mesh;
    // A free-camera move does not change prop geometry. Animated/attached props
    // invalidate by their exact evaluated transform; asset swaps by source array.
    if(!cached.Matches(part,pose.Transform))
    {
     var v=ObjectVertices(part,pose.Transform);GL.BindBuffer(BufferTarget.ArrayBuffer,mesh.VertexBuffer);GL.BufferData(BufferTarget.ArrayBuffer,v.Length*sizeof(float),v,BufferUsageHint.DynamicDraw);SceneObjectVertexUpdates++;
     var min=new Point3D(double.MaxValue,double.MaxValue,double.MaxValue);var max=new Point3D(double.MinValue,double.MinValue,double.MinValue);for(var k=0;k<v.Length;k+=12){min=new(Math.Min(min.X,v[k]),Math.Min(min.Y,v[k+1]),Math.Min(min.Z,v[k+2]));max=new(Math.Max(max.X,v[k]),Math.Max(max.Y,v[k+1]),Math.Max(max.Z,v[k+2]));}
     mesh=mesh with{Bounds=v.Length==0?new(0,0,0,0,0,0,true):new((min.X+max.X)/2,(min.Y+max.Y)/2,(min.Z+max.Z)/2,(max.X-min.X)/2,(max.Y-min.Y)/2,(max.Z-min.Z)/2,false)};
     cached.Source=part.Vertices;cached.Transform=pose.Transform;cached.World=v;
    }
    if(!ReferenceEquals(cached.Indices,part.Indices))
    {
     GL.BindVertexArray(mesh.VertexArray);GL.BindBuffer(BufferTarget.ElementArrayBuffer,mesh.IndexBuffer);GL.BufferData(BufferTarget.ElementArrayBuffer,part.Indices.Length*sizeof(int),part.Indices,BufferUsageHint.StaticDraw);GL.BindVertexArray(0);cached.Indices=part.Indices;SceneObjectIndexUploads++;
    }
    var opacity=(float)Math.Clamp(pose.Object.Opacity,0,1);
    var glass=screen is not null&&screen.Model.IsScreen(i)?ScreenMaterial(pose,screen):null;
    if(glass is { } g&&opacity<0.999f)glass=g with{A=g.A*opacity,Blend=true};
    mesh=mesh with{Indices=part.Indices.Length,Material=glass??ObjectMaterial(part,opacity),DoubleSided=part.DoubleSided};cached.Mesh=mesh;objectParts.Add((pose,part,cached.World,mesh));
   }
  }
  foreach(var key in objectGpu.Keys.Where(k=>!active.Contains(k)).ToArray()){var m=objectGpu[key].Mesh;GL.DeleteVertexArray(m.VertexArray);GL.DeleteBuffer(m.VertexBuffer);GL.DeleteBuffer(m.IndexBuffer);objectGpu.Remove(key);}ReleaseObjectMaterials(new(objectParts.Select(p=>p.Part.Material),ReferenceEqualityComparer.Instance));if(screenTextures.Count>0||screenStates.Count>0)ReleaseScreenTextures([..screenStates.Select(s=>s.Pose.Object.Id)]);if(liveScreens)lastLiveScreens=[..screenStates];else lastExactScreens=[..screenStates];ResetDrawState();
 }
 void DrawSceneObjects(List<TranslucentDraw> translucent)
 {
  if(objectParts.Count==0)return;var old=prepassDepthOnly;prepassDepthOnly=false;ClearPlayer();ResetDrawState();try{foreach(var (_,_,_,mesh) in objectParts)if(mesh.Material.Blend)translucent.Add(new(mesh,mesh.Bounds));else DrawMesh(mesh);}finally{prepassDepthOnly=old;ResetDrawState();}
 }
 void DrawObjectShadows()
 {
  GL.Uniform1(shActorEnabledLoc,0);foreach(var (pose,_,_,m) in objectParts){if(!pose.Object.Shadows||m.Material.Blend)continue;GL.Uniform1(shClipLoc,.01f);GL.Uniform1(shFlipVLoc,m.Material.FlipV?1:0);GL.Uniform1(shAlphaLoc,m.Material.A);GL.BindTexture(TextureTarget.Texture2D,m.Material.Texture);GL.BindVertexArray(m.VertexArray);GL.DrawElements(PrimitiveType.Triangles,m.Indices,DrawElementsType.UnsignedInt,0);LastShadowCastersDrawn++;}
 }
 List<(float[],int[],GpuMaterial,bool)> ObjectTraceParts(CompositionSettings settings,long time)
 {
  PrepareObjects(settings,time);traceScreens=[..screenStates];var result=new List<(float[],int[],GpuMaterial,bool)>();foreach(var (_,part,v,m) in objectParts){var w=new float[v.Length];for(var k=0;k<v.Length;k+=12){w[k]=v[k];w[k+1]=v[k+1];w[k+2]=v[k+2];w[k+3]=v[k+6];w[k+4]=v[k+3];w[k+5]=v[k+4];w[k+6]=v[k+5];w[k+7]=v[k+7];w[k+11]=-1;}result.Add((w,part.Indices,m.Material,part.DoubleSided));}return result;
 }
}
