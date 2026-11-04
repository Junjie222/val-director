using System.Text.Json.Nodes;
using OpenTK.Graphics.OpenGL4;
namespace ValorantMvm;

static partial class AtmosphereVerification
{
 static async Task ReviewChecks(StudioWindow w,Func<Task> settle,Action<bool,string> require,JsonObject stats)
 {
  var results=new List<(bool Ok,string Label)>();void Check(bool ok,string label)=>results.Add((ok,label));
  var lightning=SceneKeyCatalog.Get("rain.lightning");var clear=new CompositionSettings{Weather=1};var keyed=SceneKeyCatalog.OpenGate(clear,lightning);
  Check(!SceneKeyCatalog.GateOpen(clear,lightning)&&keyed.Lightning&&SceneKeyCatalog.GateOpen(keyed,lightning),"Keying lightning enables the flashes and an off lightning switch gates its strength keys");
  var gateState=keyed;var gateChange=new SceneGateChange(clear,keyed,()=>gateState,v=>gateState=v);gateChange.Revert();var restored=gateState==clear;gateChange.Reapply();
  Check(restored&&gateState==keyed,"Undo and redo restore the lightning switch together with its first key");
  var probes=await w.Gpu.RunOnGlForChecksAsync(r=>r.AtmosphereShaderReviewForChecks());
  stats["ShaderReview"]=new JsonArray([..probes.Select(p=>(JsonNode)new JsonObject{["Name"]=p.Name,["Actual"]=p.Actual,["Expected"]=p.Expected})]);
  foreach(var p in probes)Check(Math.Abs(p.Actual-p.Expected)<Math.Max(1e-5,Math.Abs(p.Expected)*.03),p.Name);
  w.SelectTab(1);w.SeekTo(710000);await settle();var pose=w.Current!.Camera with{Pitch=-75};w.SelectTab(0);w.SetFreePoseForChecks(pose);w.SeekTo(710000);await settle();
  var prior=Environment.GetEnvironmentVariable("MVM_SOURCE_LIGHTMAPS_OFF");
  try
  {
   Environment.SetEnvironmentVariable("MVM_SOURCE_LIGHTMAPS_OFF","1");var d=new CompositionSettings{Weather=1,RainIntensity=0,Wetness=0,Puddles=0};
   var dry=await w.Gpu.CaptureExportFrameAsync(w.Current!,640,360,CancellationToken.None,false,null,d);
   var wet=await w.Gpu.CaptureExportFrameAsync(w.Current!,640,360,CancellationToken.None,false,null,d with{Weather=1,RainIntensity=0,Wetness=1,Puddles=0});
   var changed=Changed(dry,wet,640,360,.3,1,9);stats["UnbakedWetChanged"]=changed;
   Check(changed>.15,"Raster wet film changes exposed static geometry when source lightmaps are disabled");
   w.SelectTab(1);w.SeekTo(270000);await settle();pose=w.Current!.Camera with{Pitch=-10};w.SelectTab(0);w.SetFreePoseForChecks(pose);w.SeekTo(270000);await settle();
   dry=await w.Gpu.CaptureExportFrameAsync(w.Current!,640,360,CancellationToken.None,false,null,d);
   wet=await w.Gpu.CaptureExportFrameAsync(w.Current!,640,360,CancellationToken.None,false,null,d with{Wetness=1});
   changed=Changed(dry,wet,640,360,.55,1,9);stats["UnbakedShelteredChanged"]=changed;Check(changed<.05,"Unbaked sheltered flooring stays dry in raster output");
  }
  finally{Environment.SetEnvironmentVariable("MVM_SOURCE_LIGHTMAPS_OFF",prior);}
  stats["ReviewResults"]=new JsonArray([..results.Select(p=>(JsonNode)new JsonObject{["Passed"]=p.Ok,["Check"]=p.Label})]);
  var failures=results.Where(p=>!p.Ok).Select(p=>p.Label).ToArray();require(failures.Length==0,"Atmosphere review regressions: "+(failures.Length==0?"all GPU probes and unbaked wet film pass":string.Join("; ",failures)));
  foreach(var p in results)require(p.Ok,p.Label);
 }
}

sealed partial class GpuWorldRenderer
{
 // Isolate the production shared GLSL in a one-pixel float target. Rain keeps only one seeded drop, at a known fractional cell
 // position, so a ray's answer can be compared with the independent single-segment contribution rather than a broad pixel count.
 internal (string Name,double Actual,double Expected)[] AtmosphereShaderReviewForChecks()
 {
  const string fragment="""
  #version 330 core
  uniform vec3 uEye,uProbeRay;uniform int uProbeMode;out vec4 outColor;
  ATMOSPHERE
  RAIN_LIGHTS
  uint pcg(uint v){uint s=v*747796405u+2891336453u;uint w=((s>>((s>>28u)+4u))^s)*277803737u;return (w>>22u)^w;}
  TRACE
   // Fixed size .5 below: uRainStreak is scaled by the reciprocal length profile, retaining the 100 cm cross-cell test segment.
   float singleDrop(){vec3 axis=normalize(uAtmFall.xyz),p=vec3(95.0,50.0,50.0),d=normalize(uProbeRay);float len=100.0;
   vec3 a=p-axis*len*.5,w=uEye-a;float b=dot(d,axis),s=clamp((dot(w,axis)-b*dot(w,d))/(1.0-b*b),0.0,len);vec3 c=a+axis*s;float tm=dot(c-uEye,d);
   float dist=length(p-uEye),width=max(.11,dist*uRainPixel*.65),dist2=dot(uEye+d*tm-c,uEye+d*tm-c);
   // The independent ray/segment solve tests cell coverage; the separate rain-shape probes cover its optical profile.
   float alpha=.85*(.45+.55*uAtmWet.w)*min(1.0,.11/width)*smoothstep(25.0,140.0,dist)*.71;
   return atmRainRadiance(p,normalize(uEye-p)).r*atmRainShape(vec2(sqrt(max(dist2,0.0))/width,s/len*2.0-1.0))*alpha;}
  void main(){float value=uProbeMode==0?atmOpenSky(uEye,vec3(0.0,0.0,1.0)):uProbeMode==1?atmRainStreaks(uEye,normalize(uProbeRay),500.0).r:singleDrop();outColor=vec4(value,0.0,0.0,1.0);}
  """;
  var rain=AtmosphereTraceGlsl.Replace("ivec3 id=j-uRainMove;uint h=","ivec3 id=j-uRainMove;if(any(notEqual(id,ivec3(0))))continue;uint h=",StringComparison.Ordinal)
   .Replace("vec3 jit=vec3(atmRnd(h),atmRnd(pcg(h+1u)),atmRnd(pcg(h+2u)));float size=atmRnd(pcg(h+3u));","vec3 jit=vec3(.95,.5,.5);float size=.5;",StringComparison.Ordinal);
  var probe=AtmProgram(AtmSkyVertex,fragment.Replace("TRACE",rain,StringComparison.Ordinal));var framebuffer=GL.GenFramebuffer();var texture=GL.GenTexture();var depth=GL.GenTexture();var vao=GL.GenVertexArray();
  GL.GetInteger(GetPName.DrawFramebufferBinding,out var draw);GL.GetInteger(GetPName.ReadFramebufferBinding,out var read);var viewport=new int[4];GL.GetInteger(GetPName.Viewport,viewport);
  var blending=GL.IsEnabled(EnableCap.Blend);var depthTest=GL.IsEnabled(EnableCap.DepthTest);var culling=GL.IsEnabled(EnableCap.CullFace);var found=new List<(string,double,double)>();
  try
  {
   GL.BindTexture(TextureTarget.Texture2D,texture);GL.TexImage2D(TextureTarget.Texture2D,0,PixelInternalFormat.Rgba32f,1,1,0,OpenTK.Graphics.OpenGL4.PixelFormat.Rgba,PixelType.Float,IntPtr.Zero);
   GL.BindFramebuffer(FramebufferTarget.Framebuffer,framebuffer);GL.FramebufferTexture2D(FramebufferTarget.Framebuffer,FramebufferAttachment.ColorAttachment0,TextureTarget.Texture2D,texture,0);GL.DrawBuffer(DrawBufferMode.ColorAttachment0);GL.ReadBuffer(ReadBufferMode.ColorAttachment0);
   GL.ActiveTexture(TextureUnit.Texture15);GL.BindTexture(TextureTarget.Texture2D,depth);GL.TexImage2D(TextureTarget.Texture2D,0,PixelInternalFormat.DepthComponent32f,1,1,0,OpenTK.Graphics.OpenGL4.PixelFormat.DepthComponent,PixelType.Float,new float[]{1});
   GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMinFilter,(int)TextureMinFilter.Nearest);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMagFilter,(int)TextureMagFilter.Nearest);
   GL.Viewport(0,0,1,1);GL.Disable(EnableCap.Blend);GL.Disable(EnableCap.DepthTest);GL.Disable(EnableCap.CullFace);GL.UseProgram(probe);GL.BindVertexArray(vao);
   int L(string n)=>GL.GetUniformLocation(probe,n);void V(string n,float x,float y,float z)=>GL.Uniform3(L(n),x,y,z);
   GL.Uniform1(L("uAtmCoverOn"),1);GL.Uniform4(L("uAtmCoverRect"),0f,0f,100f,100f);GL.Uniform2(L("uAtmCoverZ"),0f,20000f);
   double Sample(int mode,float x,float y,float z){GL.Uniform1(L("uProbeMode"),mode);V("uEye",x,y,z);GL.DrawArrays(PrimitiveType.Triangles,0,3);var pixel=new float[4];GL.ReadPixels(0,0,1,1,OpenTK.Graphics.OpenGL4.PixelFormat.Rgba,PixelType.Float,pixel);return pixel[0];}
   foreach(var (x,y,name) in new[]{(-100f,50f,"west"),(200f,50f,"east"),(50f,-100f,"south"),(50f,200f,"north")})found.Add(("Unknown shelter outside "+name+" cover boundary stays dry",Sample(0,x,y,100),0));
   found.Add(("Known open cover texel remains exposed",Sample(0,50,50,100),1));found.Add(("Known roof cover texel shelters a lower surface",Sample(0,50,50,-21000),0));
   GL.Uniform1(L("uAtmCoverOn"),0);GL.Uniform4(L("uAtmCoverRect"),-10000f,-10000f,20000f,20000f);GL.Uniform4(L("uAtmSky"),0f,0f,.999f,0f);GL.Uniform4(L("uAtmView"),1f,1f,1f,0f);
   GL.Uniform4(L("uAtmWet"),1f,0f,1f,1f);GL.Uniform4(L("uAtmFall"),0f,0f,-1000f,0f);V("uAtmLight",0,0,1);V("uAtmLightColor",1,1,1);
    GL.Uniform3(L("uRainBase"),-2,-2,-2);GL.Uniform3(L("uRainDims"),5,5,5);V("uRainCell",100,100,100);V("uRainHalf",10000,10000,10000);GL.Uniform1(L("uRainStreak"),100f/.75f);GL.Uniform1(L("uRainDensity"),1f);GL.Uniform1(L("uRainPixel"),.0001f);
   V("uProbeRay",.2f,.1f,1);var ray=System.Numerics.Vector3.Normalize(new(.2f,.1f,1));var origin=new System.Numerics.Vector3(95,50,50)-ray*200;
    var reference=Sample(2,origin.X,origin.Y,origin.Z);found.Add(("Cross-cell rain reference exercises a visible drop",reference>1e-8?1:0,1));found.Add(("Traced rain counts one seeded drop once across adjacent cells",Sample(1,origin.X,origin.Y,origin.Z),reference));
    GL.Uniform4(L("uAtmFall"),1000f,0f,-1000f,0f);V("uProbeRay",0,0,1);origin=new(123,50,-150);reference=Sample(2,origin.X,origin.Y,origin.Z);found.Add(("Wind-slanted rain reference exercises a visible drop",reference>1e-8?1:0,1));found.Add(("Traced wind-slanted rain includes a drop from the adjacent lateral cell",Sample(1,origin.X,origin.Y,origin.Z),reference));
   return found.ToArray();
  }
  finally
  {
   GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,draw);GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer,read);GL.Viewport(viewport[0],viewport[1],viewport[2],viewport[3]);if(blending)GL.Enable(EnableCap.Blend);if(depthTest)GL.Enable(EnableCap.DepthTest);if(culling)GL.Enable(EnableCap.CullFace);
   GL.DeleteFramebuffer(framebuffer);GL.DeleteTexture(texture);GL.DeleteTexture(depth);GL.DeleteVertexArray(vao);GL.DeleteProgram(probe);GL.ActiveTexture(TextureUnit.Texture0);GL.UseProgram(program);ResetDrawState();
  }
 }
}
