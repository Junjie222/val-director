using OpenTK.Graphics.OpenGL4;
namespace ValorantMvm;
// Authored moment effects (FlowerBloom.cs) on the effects layer. World-space parts, one mesh per firing; a settled firing keeps the same
// arrays, so it costs no uploads. Raster, shadows and the tracer read the same parts at the same time.
sealed partial class GpuWorldRenderer
{
 sealed class MomentGpu{internal required GpuMesh Mesh;internal float[] Source=[];internal int[] Indices=[];}
 readonly Dictionary<string,MomentGpu> momentGpu=[];readonly List<(RecordedPlayers.Part Part,GpuMesh Mesh)> momentParts=[];
 internal int LastMomentTriangles {get;private set;}
 // Grass-ground patches set for this frame (FlowerBloom.Turf); props and dropped weapons are drawn with none.
 int turfCount,bloodCount;(int Count,float[] A,float[] B) bloodUniforms=(0,[],[]);float[] bloodLook=[0,0,.5f,1];
 static FlowerBloom.Settings? BloomSettings(CompositionSettings settings)=>FlowerBloom.From(settings);
 void PrepareMoments(CompositionSettings settings,long time)
 {
  momentParts.Clear();var active=new HashSet<string>();var triangles=0;
  foreach(var (key,part) in FlowerBloom.Parts(BloomSettings(settings),time))
  {
   active.Add(key);
   if(!momentGpu.TryGetValue(key,out var cached))
   {
    var vao=GL.GenVertexArray();var vb=GL.GenBuffer();var eb=GL.GenBuffer();GL.BindVertexArray(vao);GL.BindBuffer(BufferTarget.ArrayBuffer,vb);GL.BindBuffer(BufferTarget.ElementArrayBuffer,eb);Attributes();GL.BindVertexArray(0);
    cached=new(){Mesh=new(vao,vb,eb,0,MaterialFor(part.Material),true,new(0,0,0,0,0,0,true))};momentGpu.Add(key,cached);
   }
   var mesh=cached.Mesh;
   if(!ReferenceEquals(cached.Source,part.Vertices))
   {
    var v=part.Vertices;GL.BindBuffer(BufferTarget.ArrayBuffer,mesh.VertexBuffer);GL.BufferData(BufferTarget.ArrayBuffer,v.Length*sizeof(float),v,BufferUsageHint.DynamicDraw);
    float x0=float.MaxValue,y0=float.MaxValue,z0=float.MaxValue,x1=float.MinValue,y1=float.MinValue,z1=float.MinValue;for(var k=0;k<v.Length;k+=12){x0=Math.Min(x0,v[k]);y0=Math.Min(y0,v[k+1]);z0=Math.Min(z0,v[k+2]);x1=Math.Max(x1,v[k]);y1=Math.Max(y1,v[k+1]);z1=Math.Max(z1,v[k+2]);}
    mesh=mesh with{Bounds=v.Length==0?new(0,0,0,0,0,0,true):new((x0+x1)/2d,(y0+y1)/2d,(z0+z1)/2d,(x1-x0)/2d,(y1-y0)/2d,(z1-z0)/2d,false)};cached.Source=v;
   }
   if(!ReferenceEquals(cached.Indices,part.Indices)){GL.BindVertexArray(mesh.VertexArray);GL.BindBuffer(BufferTarget.ElementArrayBuffer,mesh.IndexBuffer);GL.BufferData(BufferTarget.ElementArrayBuffer,part.Indices.Length*sizeof(int),part.Indices,BufferUsageHint.DynamicDraw);GL.BindVertexArray(0);cached.Indices=part.Indices;}
   mesh=mesh with{Indices=part.Indices.Length};cached.Mesh=mesh;momentParts.Add((part,mesh));triangles+=part.Indices.Length/3;
  }
  foreach(var key in momentGpu.Keys.Where(k=>!active.Contains(k)).ToArray()){var m=momentGpu[key].Mesh;GL.DeleteVertexArray(m.VertexArray);GL.DeleteBuffer(m.VertexBuffer);GL.DeleteBuffer(m.IndexBuffer);momentGpu.Remove(key);}
  LastMomentTriangles=triangles;if(active.Count>0||momentGpu.Count>0)ResetDrawState();
 }
 void DrawMoments()
 {
  if(momentParts.Count==0)return;var old=prepassDepthOnly;prepassDepthOnly=false;ClearPlayer();ResetDrawState();try{foreach(var (_,mesh) in momentParts)DrawMesh(mesh);}finally{prepassDepthOnly=old;ResetDrawState();}
 }
 void DrawMomentShadows()
 {
  GL.Uniform1(shActorEnabledLoc,0);foreach(var (_,m) in momentParts){GL.Uniform1(shClipLoc,.01f);GL.Uniform1(shFlipVLoc,m.Material.FlipV?1:0);GL.Uniform1(shAlphaLoc,m.Material.A);GL.BindTexture(TextureTarget.Texture2D,m.Material.Texture);GL.BindVertexArray(m.VertexArray);GL.DrawElements(PrimitiveType.Triangles,m.Indices,DrawElementsType.UnsignedInt,0);LastShadowCastersDrawn++;}
 }
 List<(float[],int[],GpuMaterial,bool)> MomentTraceParts(CompositionSettings settings,long time)
 {
  var result=new List<(float[],int[],GpuMaterial,bool)>();
  foreach(var (_,part) in FlowerBloom.Parts(BloomSettings(settings),time))
  {
   var v=part.Vertices;var w=new float[v.Length];for(var k=0;k<v.Length;k+=12){w[k]=v[k];w[k+1]=v[k+1];w[k+2]=v[k+2];w[k+3]=v[k+6];w[k+4]=v[k+3];w[k+5]=v[k+4];w[k+6]=v[k+5];w[k+7]=v[k+7];w[k+11]=-1;}
   result.Add((w,part.Indices,MaterialFor(part.Material),true));
  }
  return result;
 }
}
