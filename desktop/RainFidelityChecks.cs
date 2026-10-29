using OpenTK.Graphics.OpenGL4;

namespace ValorantMvm;

sealed partial class GpuWorldRenderer
{
 // Asset-free, one-pixel probes of the production shared GLSL. These check optical and coverage invariants; real saved-work-area
 // captures are still required for the subjective appearance and the native world/weapon occlusion.
 internal (string Name,double Actual,double Expected)[] RainShaderReviewForChecks()
 {
  const string fragment="""
  #version 330 core
  uniform int uRainProbe;uniform vec4 uRainProbeValue;out vec4 outColor;
  ATMOSPHERE
  RAIN_LIGHTS
  void main(){
   vec4 v=uRainProbeValue;float answer=0.0;
   if(uRainProbe==0)answer=atmRainRadius(v.x);
   if(uRainProbe==1)answer=atmRainWidth(v.x,v.y,v.z);
   if(uRainProbe==2)answer=atmRainShape(v.xy);
   if(uRainProbe==3)answer=atmRainProfile(v.x).x;
   if(uRainProbe==4)answer=atmRainProfile(v.x).y;
   if(uRainProbe==5)answer=atmRainRadiance(vec3(0.0),normalize(v.xyz)).r;
   if(uRainProbe==6)answer=atmRainObjectRadiance(vec3(0.0),normalize(v.xyz)).r;
   outColor=vec4(answer,0.0,0.0,1.0);}
  """;
  var p=AtmProgram(AtmSkyVertex,fragment);var colourProgram=0;var framebuffer=GL.GenFramebuffer();var texture=GL.GenTexture();var vao=GL.GenVertexArray();
  GL.GetInteger(GetPName.DrawFramebufferBinding,out var draw);GL.GetInteger(GetPName.ReadFramebufferBinding,out var read);var viewport=new int[4];GL.GetInteger(GetPName.Viewport,viewport);
  var blending=GL.IsEnabled(EnableCap.Blend);var depth=GL.IsEnabled(EnableCap.DepthTest);var culling=GL.IsEnabled(EnableCap.CullFace);var results=new List<(string,double,double)>();
  try
  {
   GL.BindTexture(TextureTarget.Texture2D,texture);GL.TexImage2D(TextureTarget.Texture2D,0,PixelInternalFormat.Rgba32f,1,1,0,OpenTK.Graphics.OpenGL4.PixelFormat.Rgba,PixelType.Float,IntPtr.Zero);
   GL.BindFramebuffer(FramebufferTarget.Framebuffer,framebuffer);GL.FramebufferTexture2D(FramebufferTarget.Framebuffer,FramebufferAttachment.ColorAttachment0,TextureTarget.Texture2D,texture,0);GL.DrawBuffer(DrawBufferMode.ColorAttachment0);GL.ReadBuffer(ReadBufferMode.ColorAttachment0);
   GL.Viewport(0,0,1,1);GL.Disable(EnableCap.Blend);GL.Disable(EnableCap.DepthTest);GL.Disable(EnableCap.CullFace);GL.UseProgram(p);GL.BindVertexArray(vao);
   int L(string n)=>GL.GetUniformLocation(p,n);
   double Sample(int mode,float x,float y=0,float z=0)
   {GL.Uniform1(L("uRainProbe"),mode);GL.Uniform4(L("uRainProbeValue"),x,y,z,0f);GL.DrawArrays(PrimitiveType.Triangles,0,3);var pixel=new float[4];GL.ReadPixels(0,0,1,1,OpenTK.Graphics.OpenGL4.PixelFormat.Rgba,PixelType.Float,pixel);return pixel[0];}
   void Near(string label,double actual,double expected)=>results.Add((label,actual,expected));
   Near("Smallest falling drop has a 1.3 mm diameter",Sample(0,0)*20,1.3);Near("Largest falling drop has a 4.9 mm diameter",Sample(0,1)*20,4.9);
   foreach(var size in new[]{0f,.5f,1f})
   {
    var radius=.065+.18*size*size;var near=Sample(1,size,100,.002f);var far=Sample(1,size,1500,.002f);
    Near($"Water width coverage conserves area for size {size}",far*Math.Min(1,radius/far),radius);
    Near($"Near water keeps a subpixel footprint for size {size}",near,Math.Max(radius,100*.002*.65));
   }
   Near("Smallest exposure trail uses 35 percent of the base streak",Sample(3,0),.35);Near("Largest exposure trail uses 115 percent of the base streak",Sample(3,1),1.15);
   Near("Smallest drop remains translucent",Sample(4,0),.5);Near("Largest drop remains translucent",Sample(4,1),.92);
   var peak=0d;var valid=true;
   for(var y=-1f;y<=1.001f;y+=.2f)for(var x=-1f;x<=1.001f;x+=.2f)
   {var value=Sample(2,x,y);valid&=double.IsFinite(value)&&value>=-1e-6&&value<=1.000001;peak=Math.Max(peak,value);Near("Rain silhouette is symmetric across the droplet",value,Sample(2,-x,y));}
   Near("Water shape has finite bounded coverage",valid?1:0,1);Near("Water silhouette retains a visible compact head",peak>.5?1:0,1);
   Near("A drop head is denser than its exposure tail",Sample(2,0,.45f)>Sample(2,0,-.6f)?1:0,1);Near("Trail starts transparently",Sample(2,0,-1),0);Near("Trail ends transparently",Sample(2,0,1),0);
   GL.Uniform4(L("uAtmSky"),1f,1f,0f,0f);GL.Uniform4(L("uAtmWet"),1f,0f,0f,1f);GL.Uniform3(L("uAtmLight"),0f,0f,1f);GL.Uniform3(L("uAtmLightColor"),.03f,.04f,.05f);GL.Uniform1(L("uAtmLampsOn"),0);GL.Uniform4(L("uAtmFlash"),0f,0f,1f,0f);
   var front=Sample(5,0,0,1);var back=Sample(5,0,0,-1);Near("Backlit water catches a stronger light response",back>front*2?1:0,1);Near("Night falling water remains finite and visible",back>.04&&back<.1?1:0,1);
   GL.Uniform1(L("uObjectLights"),0);Near("Zero authored lights add zero falling-water radiance",Sample(6,0,0,-1),0);
   GL.Uniform1(L("uObjectLights"),1);GL.Uniform4(L("uObjA[0]"),0f,0f,100f,1000f);GL.Uniform4(L("uObjB[0]"),0f,0f,-1f,1f);GL.Uniform4(L("uObjC[0]"),1f,1f,1f,10000f);GL.Uniform4(L("uObjF[0]"),.9f,.8f,0f,0f);
   Near("Downward spotlight illuminates falling water inside its cone",Sample(6,0,0,-1),Math.Pow(1-Math.Pow(100d/1000,4),2)/(100*100+1)*10000*1.85*.02);
   GL.Uniform4(L("uObjB[0]"),0f,0f,-1f,2f);GL.Uniform4(L("uObjD[0]"),1f,0f,0f,200f);GL.Uniform4(L("uObjE[0]"),0f,1f,0f,200f);
   Near("Rectangle light samples its centre for falling water",Sample(6,0,0,-1),Math.Pow(1-Math.Pow(100d/1000,4),2)/(100*100+1)*10000*1.85*.02);
   GL.Uniform4(L("uObjB[0]"),1f,0f,0f,1f);Near("Spotlight does not illuminate rain outside its cone",Sample(6,0,0,-1),0);
   GL.Uniform4(L("uObjB[0]"),0f,0f,-1f,1f);GL.Uniform4(L("uObjA[0]"),0f,0f,100f,50f);Near("Spotlight does not illuminate rain beyond its range",Sample(6,0,0,-1),0);
   const string colourVertex="""
   #version 330 core
   out vec2 vUv;out float vAlpha;out vec3 vColor;
   void main(){vec2 p=vec2((gl_VertexID<<1)&2,gl_VertexID&2);gl_Position=vec4(p*2.0-1.0,0.0,1.0);vUv=vec2(0.0,0.45);vAlpha=1.0;vColor=vec3(0.04);}
   """;
   colourProgram=AtmProgram(colourVertex,AtmRainFragment);GL.UseProgram(colourProgram);
   foreach(var hdr in new[]{false,true})
   {
    GL.Uniform1(GL.GetUniformLocation(colourProgram,"uAtmHdr"),hdr?1:0);GL.DrawArrays(PrimitiveType.Triangles,0,3);var pixel=new float[4];GL.ReadPixels(0,0,1,1,OpenTK.Graphics.OpenGL4.PixelFormat.Rgba,PixelType.Float,pixel);
    Near(hdr?"Production rain fragment keeps HDR radiance linear":"Production rain fragment encodes display rain once",pixel[0]/pixel[3],hdr?.04:1.055*Math.Pow(.04,1/2.4)-.055);
   }
   return results.ToArray();
  }
  finally
  {
   GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,draw);GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer,read);GL.Viewport(viewport[0],viewport[1],viewport[2],viewport[3]);if(blending)GL.Enable(EnableCap.Blend);if(depth)GL.Enable(EnableCap.DepthTest);if(culling)GL.Enable(EnableCap.CullFace);
   GL.DeleteFramebuffer(framebuffer);GL.DeleteTexture(texture);GL.DeleteVertexArray(vao);GL.DeleteProgram(p);if(colourProgram!=0)GL.DeleteProgram(colourProgram);GL.ActiveTexture(TextureUnit.Texture0);GL.UseProgram(program);ResetDrawState();
  }
 }
}
