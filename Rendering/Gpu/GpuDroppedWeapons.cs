using System.IO;
using OpenTK.Graphics.OpenGL4;
namespace ValorantMvm;

// World geometry, independent of player/POV classification. All passes consume the same sampled CPU world vertices.
sealed partial class GpuWorldRenderer
{
 sealed class DroppedGpu
 {internal required GpuMesh Mesh;internal required float[] Vertices;internal required int[] Indices;}
 readonly Dictionary<(string Actor,int Part,string Asset),DroppedGpu> droppedGpu=[];
 readonly List<(RecordedDroppedWeapons.WorldPart Source,GpuMesh Mesh)> droppedParts=[];
 RecordedDroppedWeapons? recordedDroppedWeapons;ReplayPack? droppedPack;
 long droppedTime=long.MinValue;bool droppedWereEnabled;HiddenPlayers? droppedHidden;int droppedKeep=-1;
 IReadOnlyList<RecordedDroppedWeapons.WorldPart> droppedSample=[];
 IReadOnlyList<RecordedDroppedWeapons.WorldPart>? droppedTraceSource;
 List<(float[],int[],GpuMaterial,bool)> droppedTrace=[];
 bool HasDroppedReplayContext=>scene.MatchWorld||scene.ReplayAnimation is not null;
 internal bool DroppedWeaponsEnabled=>HasDroppedReplayContext&&recordedDroppedWeapons is not null&&Environment.GetEnvironmentVariable("MVM_DROPPED_WEAPONS_OFF")!="1";
 internal int DroppedWeaponGpuMeshCount=>droppedGpu.Count;
 internal int LastDroppedWeaponsDrawn {get;private set;}
 internal int LastDroppedWeaponPartsDrawn {get;private set;}
 internal int LastDroppedWeaponNativeCosmeticsDrawn {get;private set;}
 internal int LastDroppedWeaponFallbacks {get;private set;}
 internal int LastDroppedWeaponMissingMeshes=>recordedDroppedWeapons?.LastMissingMeshes??0;
 internal string DroppedWeaponPlacementEvidence=>RecordedDroppedWeapons.ComponentOffsetStatus;
 // Constructor-safe: data/asset access only, no GL calls.
 internal void InitializeDroppedWeapons()
 {
  recordedDroppedWeapons=null;droppedTime=long.MinValue;droppedTraceSource=null;
  recordedDroppedWeapons=RecordedDroppedWeapons.ForContext(scene.MatchWorld,scene.ReplayAnimation is not null,()=>
  {
   droppedPack=ReplayPacks.Active;if(!DroppedWeaponData.Available)return null;var data=DroppedWeaponData.LoadBundled();
   var provider=File.Exists(Path.Combine(AppContext.BaseDirectory,"source-players","players-manifest.json"))||PreparedCharacters.Body is not null?RecordedPlayers.LoadBundled():null;return new(data,provider is null?null:provider.WeaponPartsFor){Dress=provider is null?null:provider.WithBuddy};
  });
 }
 internal void PrepareDroppedWeapons(long time,ReplayFrame? frame=null)
 {
  if(!HasDroppedReplayContext)
  {
   if(droppedGpu.Count>0||droppedParts.Count>0)DisposeDroppedWeapons();LastDroppedWeaponsDrawn=LastDroppedWeaponPartsDrawn=LastDroppedWeaponNativeCosmeticsDrawn=LastDroppedWeaponFallbacks=0;return;
  }
  if(!ReferenceEquals(droppedPack,ReplayPacks.Active)){DisposeDroppedWeapons();InitializeDroppedWeapons();}
  var enabled=DroppedWeaponsEnabled;var hidden=frame?.Hidden;var keep=frame?.KeptGuid??-1;if(droppedTime==time&&droppedWereEnabled==enabled&&ReferenceEquals(droppedHidden,hidden)&&droppedKeep==keep)return;droppedTime=time;droppedWereEnabled=enabled;droppedHidden=hidden;droppedKeep=keep;
  droppedSample=enabled?recordedDroppedWeapons!.MeshesAt(time):[];droppedParts.Clear();
  // Weapons a hidden player dropped leave with them (PlayerVisibility.cs).
  if(frame is {Hidden:not null}&&droppedSample.Count>0)droppedSample=droppedSample.Where(p=>recordedDroppedWeapons!.DroppedByAt(p,time) is not int owner||!frame.HidesGuid(owner)).ToArray();
  var active=new HashSet<(string Actor,int Part,string Asset)>();
  foreach(var source in droppedSample)
  {
   var key=(source.ActorId,source.PartIndex,source.AssetKey);active.Add(key);var part=source.Part;var v=source.Vertices;var box=source.Bounds;
   var bounds=new GpuBounds((box.Min.X+box.Max.X)/2,(box.Min.Y+box.Max.Y)/2,(box.Min.Z+box.Max.Z)/2,(box.Max.X-box.Min.X)/2,(box.Max.Y-box.Min.Y)/2,(box.Max.Z-box.Min.Z)/2,false);
   if(!droppedGpu.TryGetValue(key,out var cached))
   {
    var vao=GL.GenVertexArray();var vb=GL.GenBuffer();var eb=GL.GenBuffer();GL.BindVertexArray(vao);GL.BindBuffer(BufferTarget.ArrayBuffer,vb);GL.BufferData(BufferTarget.ArrayBuffer,v.Length*sizeof(float),v,BufferUsageHint.DynamicDraw);GL.BindBuffer(BufferTarget.ElementArrayBuffer,eb);GL.BufferData(BufferTarget.ElementArrayBuffer,part.Indices.Length*sizeof(int),part.Indices,BufferUsageHint.StaticDraw);Attributes();GL.BindVertexArray(0);
    cached=new(){Mesh=new(vao,vb,eb,part.Indices.Length,PlayerMaterial(part),part.DoubleSided,bounds),Vertices=v,Indices=part.Indices};droppedGpu.Add(key,cached);
   }
   else
   {
    if(!ReferenceEquals(cached.Vertices,v)){GL.BindBuffer(BufferTarget.ArrayBuffer,cached.Mesh.VertexBuffer);GL.BufferData(BufferTarget.ArrayBuffer,v.Length*sizeof(float),v,BufferUsageHint.DynamicDraw);cached.Vertices=v;}
    if(!ReferenceEquals(cached.Indices,part.Indices)){GL.BindVertexArray(cached.Mesh.VertexArray);GL.BindBuffer(BufferTarget.ElementArrayBuffer,cached.Mesh.IndexBuffer);GL.BufferData(BufferTarget.ElementArrayBuffer,part.Indices.Length*sizeof(int),part.Indices,BufferUsageHint.StaticDraw);GL.BindVertexArray(0);cached.Indices=part.Indices;}
    cached.Mesh=cached.Mesh with{Indices=part.Indices.Length,Material=PlayerMaterial(part),DoubleSided=part.DoubleSided,Bounds=bounds};
   }
   droppedParts.Add((source,cached.Mesh));
  }
  foreach(var key in droppedGpu.Keys.Where(k=>!active.Contains(k)).ToArray()){var mesh=droppedGpu[key].Mesh;GL.DeleteVertexArray(mesh.VertexArray);GL.DeleteBuffer(mesh.VertexBuffer);GL.DeleteBuffer(mesh.IndexBuffer);droppedGpu.Remove(key);}
  // Materials are shared with carried/corpse weapons. Mesh pruning never deletes their textures.
  LastDroppedWeaponsDrawn=droppedSample.Select(p=>p.ActorId).Distinct(StringComparer.Ordinal).Count();LastDroppedWeaponPartsDrawn=droppedParts.Count;
  LastDroppedWeaponNativeCosmeticsDrawn=droppedSample.Where(p=>p.CosmeticStatus=="native carried cosmetic").Select(p=>p.ActorId).Distinct(StringComparer.Ordinal).Count();LastDroppedWeaponFallbacks=LastDroppedWeaponsDrawn-LastDroppedWeaponNativeCosmeticsDrawn;ResetDrawState();
 }
 void DrawDroppedWeapons(List<TranslucentDraw> translucent)
 {
  if(droppedParts.Count==0)return;var old=prepassDepthOnly;prepassDepthOnly=false;ClearPlayer();ResetDrawState();
  try{foreach(var (_,mesh) in droppedParts){if(mesh.Material.Blend)translucent.Add(new(mesh,mesh.Bounds,null,LayerWorld));else DrawMesh(mesh);}}
  finally{prepassDepthOnly=old;ClearPlayer();ResetDrawState();}
 }
 internal void DrawDroppedWeaponPrepass(ReplayFrame frame,bool alphaOn)
 {PrepareDroppedWeapons(frame.TimeMs,frame);GL.Uniform1(pActorEnabledLoc,0);foreach(var (_,mesh) in droppedParts)if(PrepassEligible(mesh,alphaOn))PrepassMesh(mesh,alphaOn);GL.Uniform1(pActorEnabledLoc,0);}
 // Invoke only for the regular dynamic shadow map, after the native bake-reference map's early return.
 internal void DrawDroppedWeaponShadows()
 {
  var alphaOn=Environment.GetEnvironmentVariable("MVM_SOURCE_ALPHA_OFF")!="1";
  GL.Uniform1(shActorEnabledLoc,0);foreach(var (_,mesh) in droppedParts){if(mesh.Material.Blend||alphaOn&&mesh.Material.SourceTranslucent)continue;var cut=alphaOn&&mesh.Material.AlphaTexture!=0&&!mesh.Material.SourceTranslucent;GL.Uniform1(shClipLoc,cut?mesh.Material.Clip:.01f);GL.Uniform1(shFlipVLoc,mesh.Material.FlipV?1:0);GL.Uniform1(shAlphaLoc,mesh.Material.A);GL.BindTexture(TextureTarget.Texture2D,cut?mesh.Material.AlphaTexture:mesh.Material.Texture);GL.BindVertexArray(mesh.VertexArray);GL.DrawElements(PrimitiveType.Triangles,mesh.Indices,DrawElementsType.UnsignedInt,0);LastShadowCastersDrawn++;}GL.Uniform1(shActorEnabledLoc,0);
 }
 List<(float[],int[],GpuMaterial,bool)> DroppedWeaponTraceParts(ReplayFrame frame)
 {
  PrepareDroppedWeapons(frame.TimeMs,frame);if(ReferenceEquals(droppedTraceSource,droppedSample))return droppedTrace;droppedTraceSource=droppedSample;droppedTrace=[];
  foreach(var (source,mesh) in droppedParts)
  {
   var v=source.Vertices;var w=new float[v.Length];for(var k=0;k<v.Length;k+=12){w[k]=v[k];w[k+1]=v[k+1];w[k+2]=v[k+2];w[k+3]=v[k+6];w[k+4]=v[k+3];w[k+5]=v[k+4];w[k+6]=v[k+5];w[k+7]=v[k+7];w[k+11]=-1;}droppedTrace.Add((w,source.Part.Indices,mesh.Material,source.Part.DoubleSided));
  }
  return droppedTrace;
 }
 // Call only with a live/current GL context, alongside renderer mesh cleanup.
 internal void DisposeDroppedWeapons()
 {foreach(var entry in droppedGpu.Values){GL.DeleteVertexArray(entry.Mesh.VertexArray);GL.DeleteBuffer(entry.Mesh.VertexBuffer);GL.DeleteBuffer(entry.Mesh.IndexBuffer);}droppedGpu.Clear();droppedParts.Clear();droppedTrace=[];droppedTraceSource=null;droppedSample=[];droppedTime=long.MinValue;}
}
