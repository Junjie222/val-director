using OpenTK.Graphics.OpenGL4;
using System.Windows.Media.Media3D;
using GlPixelFormat=OpenTK.Graphics.OpenGL4.PixelFormat;
namespace ValorantMvm;

// Screen props on the GPU: each screen's composed picture is a mipmapped texture (one for the live viewport, one for renders) on the
// glass part, drawn with the opaque textured-emission transport the Iso arena walls use (raster: texture x emission; path tracer:
// emission mode 2 from the glass). The tracer's world takes indirect light from the bake, so the glass alone would not light it: each
// screen also adds a soft area light over its glass in the picture's average colour (Light), sampled with shadows by the tracer and
// unshadowed in raster like the other scene lights. Objects without screens take none of these paths.
sealed partial class GpuWorldRenderer
{
 sealed class ScreenTexture{internal int Id,Width,Height;internal string? Key;}
 readonly Dictionary<(string Id,bool Live),ScreenTexture> screenTextures=[];
 readonly List<(SceneObjectPose Pose,ScreenRuntime.State State)> screenStates=[];
 bool liveScreens;(SceneObjectPose Pose,ScreenRuntime.State State)[] traceScreens=[];
 internal int LastScreens=>screenStates.Count;internal int ScreenUploads {get;private set;}
 // The screens of the last render-path draw (exports, traced) and of the last live viewport draw.
 (SceneObjectPose Pose,ScreenRuntime.State State)[] lastExactScreens=[],lastLiveScreens=[];
 internal IReadOnlyList<(SceneObjectPose Pose,ScreenRuntime.State State)> ScreenStatesForChecks=>lastExactScreens;internal IReadOnlyList<(SceneObjectPose Pose,ScreenRuntime.State State)> LiveScreenStatesForChecks=>lastLiveScreens;
 // The live viewport decodes at preview size without waiting; every other draw (exports, traced frames) decodes the exact frame.
 internal IDisposable UseLiveScreens()=>new LiveScreenScope(this);
 sealed class LiveScreenScope:IDisposable{GpuWorldRenderer? r;readonly bool previous;internal LiveScreenScope(GpuWorldRenderer renderer){r=renderer;previous=r.liveScreens;r.liveScreens=true;}public void Dispose(){if(r is null)return;r.liveScreens=previous;r=null;}}
 GpuMaterial? ScreenMaterial(SceneObjectPose pose,ScreenRuntime.State state)
 {
  var key=(pose.Object.Id,liveScreens);screenTextures.TryGetValue(key,out var tex);
  if(state.Picture is { } p)
  {
   if(tex is not null&&(tex.Width!=p.Width||tex.Height!=p.Height)){DeleteScreenTexture(tex);screenTextures.Remove(key);tex=null;}
   if(tex is null)
   {
    var id=GL.GenTexture();GL.BindTexture(TextureTarget.Texture2D,id);var levels=1+(int)Math.Floor(Math.Log2(Math.Max(p.Width,p.Height)));
    GL.TexStorage2D(TextureTarget2d.Texture2D,levels,SizedInternalFormat.Rgba8,p.Width,p.Height);
    GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapS,(int)TextureWrapMode.ClampToEdge);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapT,(int)TextureWrapMode.ClampToEdge);
    GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMinFilter,(int)TextureMinFilter.LinearMipmapLinear);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMagFilter,(int)TextureMagFilter.Linear);
    tex=new(){Id=id,Width=p.Width,Height=p.Height};screenTextures[key]=tex;
   }
   if(tex.Key!=state.Key){GL.BindTexture(TextureTarget.Texture2D,tex.Id);GL.TexSubImage2D(TextureTarget.Texture2D,0,0,0,p.Width,p.Height,GlPixelFormat.Bgra,PixelType.UnsignedByte,p.Bgra);GL.GenerateMipmap(GenerateMipmapTarget.Texture2D);tex.Key=state.Key;ScreenUploads++;}
  }
  else if(!state.Pending||tex?.Key is null)return null;// off, or nothing decoded yet: the plain glass
  var e=(float)state.Emission;
  return new GpuMaterial(tex!.Id,1,1,1,1,true,true,false,false,false){OpaqueAlpha=true,NativeParticle=true,NativeOpaqueTextureEmission=true,NativeEmission=new(e,e,e)};
 }
 void DeleteScreenTexture(ScreenTexture t){GL.Finish();if(handles.Remove(t.Id,out var handle))GL.Arb.MakeTextureHandleNonResident(handle);GL.DeleteTexture(t.Id);}
 void ReleaseScreenTextures(HashSet<string> active)
 {
  foreach(var k in screenTextures.Keys.Where(k=>!active.Contains(k.Id)).ToArray()){DeleteScreenTexture(screenTextures[k]);screenTextures.Remove(k);}
  if(screenTextures.Count==0&&screenStates.Count==0)return;ScreenRuntime.Forget(active);
 }
 // Screen lights, appended after the scene's own lights within the 16-light budget.
 int AppendScreenLights(int shader,int first,IReadOnlyList<(SceneObjectPose Pose,ScreenRuntime.State State)> screens)
 {
  var n=first;
  foreach(var (pose,state) in screens)
  {
   if(n>=SceneObjects.MaxLights)break;var s=pose.Object.Screen!;if(state.Picture is not { } p||s.Light<=0||state.Emission<=0)continue;
   var m=state.Model;var up=new Vector3D(0,0,1)-m.Normal*Vector3D.DotProduct(new(0,0,1),m.Normal);if(up.LengthSquared<1e-6)up=new(-1,0,0);up.Normalize();var right=Vector3D.CrossProduct(m.Normal,up);
   var t=pose.Transform;var pos=t.Transform(m.Centre+m.Normal*2);var f=t.Transform(m.Normal);var r=t.Transform(right*m.WidthCm);var u=t.Transform(up*m.HeightCm);var width=r.Length;var height=u.Length;f.Normalize();r.Normalize();u.Normalize();
   var peak=Math.Max(p.R,Math.Max(p.G,p.B));if(peak<=1e-5)continue;// Light power at one metre (the scene lights' unit): about 1 for a CRT at its default brightness showing a mid-grey picture.
   var power=s.Light*state.Emission*peak*(width*height/10000)*8*10000;
   void V(string name,double x,double y,double z,double w)=>GL.Uniform4(GL.GetUniformLocation(shader,name+"["+n+"]"),(float)x,(float)y,(float)z,(float)w);
   V("uObjA",pos.X,pos.Y,pos.Z,Math.Max(600,Math.Max(width,height)*8));V("uObjB",f.X,f.Y,f.Z,2);V("uObjC",p.R/peak,p.G/peak,p.B/peak,power);V("uObjD",r.X,r.Y,r.Z,width);V("uObjE",u.X,u.Y,u.Z,height);V("uObjF",1,0,5,pose.Object.Shadows?1:0);n++;
  }
  return n;
 }
}
