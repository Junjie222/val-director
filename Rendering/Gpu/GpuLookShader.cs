using System.Text;
using System.Windows.Media.Media3D;
using OpenTK.Graphics.OpenGL4;
using GlPixelFormat=OpenTK.Graphics.OpenGL4.PixelFormat;

namespace ValorantMvm;

// Runs the active look shader (LookShaders.cs) as two optional full-screen stages:
//  world: right after the map and its effects, before the gun is drawn, so the look can treat the map without touching the viewmodel;
//  final: after the grade and screen effects, over the whole frame.
// Both stages read the world depth captured at the world stage, so `depth`, `worldPos` and `normal` describe the map in either one.
// A path-traced frame gets both stages after its grade, with the distances its camera rays recorded; there the depth includes the gun.
// Programs are rebuilt when the file changes; a file that fails to compile leaves the last good programs in place.
sealed partial class GpuWorldRenderer
{
 enum LookStage{World,Final}
 sealed class LookProgram{public int Id;public readonly Dictionary<string,int> Locations=new(StringComparer.Ordinal);public int U(string name){if(!Locations.TryGetValue(name,out var l))Locations[name]=l=GL.GetUniformLocation(Id,name);return l;}}
 LookProgram? lookWorldProgram,lookFinalProgram;LookShaderFile? lookCompiledFile;int lookCompiledVersion=-1;
 int lookDepthProgram,lookTracedDepthProgram,lookVao,lookColorTex,lookColorFbo,lookDepthTex,lookDepthFbo,lookWidth,lookHeight;
 (float X,float Y,float Z) lookLight=(0,0,-1);bool lookDepthValid;
 internal int LookStagesDrawn {get;private set;}
 internal string? LastLookStages {get;private set;}

 // Everything a look file can use. Lines in the user's file are numbered from 1 in compile errors (#line).
 const string LookPrelude="""
  #version 410 core
  out vec4 outColor;
  uniform sampler2D uSceneTex,uDepthTex,uGunTex;
  uniform vec2 uResolution,uTan;uniform float uTime,uPixelScale;uniform vec3 uEye,uForward,uRight,uUp,uSunDir;uniform int uLinear,uGun;
  #define PI 3.14159265
  #define px (uPixelScale/uResolution)
  #define GUN_REACH 90.0
  float saturate(float x){return clamp(x,0.0,1.0);}
  vec3 saturate(vec3 x){return clamp(x,0.0,1.0);}
  float luma(vec3 c){return dot(c,vec3(0.2126,0.7152,0.0722));}
  vec3 toLinear(vec3 c){c=max(c,0.0);return mix(c/12.92,pow((c+0.055)/1.055,vec3(2.4)),step(vec3(0.04045),c));}
  vec3 toSrgb(vec3 c){c=clamp(c,0.0,1.0);return mix(c*12.92,1.055*pow(c,vec3(1.0/2.4))-0.055,step(vec3(0.0031308),c));}
  vec3 sceneRaw(vec2 uv){return texture(uSceneTex,uv).rgb;}
  vec3 scene(vec2 uv){vec3 c=sceneRaw(uv);return uLinear!=0?toSrgb(c):c;}
  float depth(vec2 uv){return texture(uDepthTex,uv).r;}
  bool isSky(vec2 uv){return depth(uv)>1e7;}
  vec3 viewRay(vec2 uv){vec2 n=uv*2.0-1.0;return uForward+uRight*(n.x*uTan.x)+uUp*(n.y*uTan.y);}
  vec3 viewDir(vec2 uv){return normalize(viewRay(uv));}
  vec3 worldPos(vec2 uv){return uEye+viewRay(uv)*min(depth(uv),1e6);}
  vec3 normal(vec2 uv){
   vec2 o=1.0/uResolution;vec3 p=worldPos(uv);
   vec3 l=p-worldPos(uv-vec2(o.x,0.0)),r=worldPos(uv+vec2(o.x,0.0))-p,d=p-worldPos(uv-vec2(0.0,o.y)),u=worldPos(uv+vec2(0.0,o.y))-p;
   vec3 dx=dot(l,l)<dot(r,r)?l:r,dy=dot(d,d)<dot(u,u)?d:u;vec3 n=cross(dx,dy);if(dot(n,n)<1e-12)return -uForward;n=normalize(n);return dot(n,uEye-p)<0.0?-n:n;}
  float gun(vec2 uv){return uGun==1?(texture(uGunTex,uv).r<1.0?1.0:0.0):uGun==2?(depth(uv)<GUN_REACH?1.0:0.0):0.0;}
  float hash(vec2 p){p=fract(p*vec2(123.34,456.21));p+=dot(p,p+45.32);return fract(p.x*p.y);}
  float noise(vec2 p){vec2 i=floor(p),f=fract(p);f=f*f*(3.0-2.0*f);return mix(mix(hash(i),hash(i+vec2(1,0)),f.x),mix(hash(i+vec2(0,1)),hash(i+vec2(1,1)),f.x),f.y);}
  """;
 const string LookDepthFragment="""
  #version 410 core
  uniform sampler2D uDepth;uniform float uNear,uFar;out vec4 outColor;
  void main(){float d=texelFetch(uDepth,ivec2(gl_FragCoord.xy),0).r;outColor=vec4(d>=1.0?1e9:2.0*uFar*uNear/((uFar+uNear)-(d*2.0-1.0)*(uFar-uNear)),0.0,0.0,1.0);}
  """;

 // The traced frame's own record: summed ray distances, hits and sky samples per pixel, stored from the top.
 const string LookTracedDepthFragment="""
  #version 410 core
  uniform sampler2D uAux,uAux2,uBack;uniform vec2 uTan,uTarget;out vec4 outColor;
  void main(){vec2 uv=gl_FragCoord.xy/uTarget;ivec2 size=textureSize(uAux,0);ivec2 t=clamp(ivec2(int(uv.x*float(size.x)),int((1.0-uv.y)*float(size.y))),ivec2(0),size-1);
   float hits=texelFetch(uAux2,t,0).a;vec2 n=uv*2.0-1.0;
   outColor=vec4(hits<=0.0||texelFetch(uBack,t,0).r>hits?1e9:max(texelFetch(uAux,t,0).a/hits/sqrt(1.0+dot(n*uTan,n*uTan)),0.1),0.0,0.0,1.0);}
  """;

 static string LookSource(LookShaderFile file,LookStage stage)
 {
  var b=new StringBuilder(LookPrelude).Append('\n');
  foreach(var p in file.Params)b.Append("uniform ").Append(p.Colour?"vec3 ":"float ").Append(p.Name).Append(";\n");
  b.Append(stage==LookStage.World?"#define STAGE_WORLD 1\n":"#define STAGE_FINAL 1\n");
  b.Append("#line 1\n").Append(file.Source).Append('\n');
  b.Append("#line 100000\nvoid main(){vec2 uv=gl_FragCoord.xy/uResolution;vec4 raw=texture(uSceneTex,uv);vec3 r=").Append(stage==LookStage.World?"world":"final").Append("(uv);");
  // Scene-linear frames: the look works in display values; whatever lies above display white is kept.
  if(stage==LookStage.World)b.Append("if(uGun==2&&gun(uv)>0.5){outColor=raw;return;}");
  b.Append("if(uLinear!=0)r=raw.rgb-min(raw.rgb,vec3(1.0))+toLinear(saturate(r));else r=saturate(r);outColor=vec4(r,raw.a);}\n");
  return b.ToString();
 }

 static LookProgram LinkLook(string fragment)
 {
  var v=GL.CreateShader(ShaderType.VertexShader);GL.ShaderSource(v,MotionBlurVertex);GL.CompileShader(v);
  var f=GL.CreateShader(ShaderType.FragmentShader);GL.ShaderSource(f,fragment);GL.CompileShader(f);
  try
  {
   GL.GetShader(f,ShaderParameter.CompileStatus,out var ok);if(ok==0)throw new InvalidOperationException(LookErrors(GL.GetShaderInfoLog(f)));
   var id=GL.CreateProgram();GL.AttachShader(id,v);GL.AttachShader(id,f);GL.LinkProgram(id);GL.GetProgram(id,GetProgramParameterName.LinkStatus,out var linked);
   if(linked==0){var log=GL.GetProgramInfoLog(id);GL.DeleteProgram(id);throw new InvalidOperationException(LookErrors(log));}
   return new LookProgram{Id=id};
  }
  finally{GL.DeleteShader(v);GL.DeleteShader(f);}
 }

 // Driver logs read "0(12) : error ..." (NVIDIA) or "ERROR: 0:12: ..." (AMD/Intel); keep them short and in the file's own line numbers.
 static string LookErrors(string log)
 {
  var lines=log.Split('\n',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries).Where(l=>l.Contains("error",StringComparison.OrdinalIgnoreCase)).Take(6).ToArray();
  var text=string.Join("\n",lines.Length>0?lines:[log.Trim()]);
  text=System.Text.RegularExpressions.Regex.Replace(text,@"(?:ERROR:\s*)?\d+[:(](\d+)\)?\s*:?\s*(?:error\s*\w*\s*:?)?\s*","line $1: ",System.Text.RegularExpressions.RegexOptions.IgnoreCase);
  return text.Replace("line 100000: ","main: ");
 }

 void EnsureLookPrograms()
 {
  if(lookCompiledVersion==LookShaders.SourceVersion)return;
  lookCompiledVersion=LookShaders.SourceVersion;var file=LookShaders.Current;
  if(file is null){DeleteLookPrograms();lookCompiledFile=null;return;}
  if(!file.HasWorld&&!file.HasFinal){LookShaders.ReportCompile($"{file.Name}.glsl has neither vec3 world(vec2 uv) nor vec3 final(vec2 uv).");return;}
  LookProgram? world=null,final=null;
  try
  {
   if(file.HasWorld)world=LinkLook(LookSource(file,LookStage.World));
   if(file.HasFinal)final=LinkLook(LookSource(file,LookStage.Final));
  }
  catch(InvalidOperationException error)
  {
   if(world is not null)GL.DeleteProgram(world.Id);
   LookShaders.ReportCompile($"{file.Name}.glsl: "+error.Message);return;// the last good programs stay on screen
  }
  DeleteLookPrograms();lookWorldProgram=world;lookFinalProgram=final;lookCompiledFile=file;LookShaders.ReportCompile(null);
 }

 void DeleteLookPrograms()
 {
  if(lookWorldProgram is { } w)GL.DeleteProgram(w.Id);if(lookFinalProgram is { } f)GL.DeleteProgram(f.Id);lookWorldProgram=lookFinalProgram=null;
 }

 void EnsureLookTargets(int width,int height)
 {
  if(lookVao==0)lookVao=GL.GenVertexArray();
  int Program(string fragment){var v=Compile(ShaderType.VertexShader,MotionBlurVertex);var f=Compile(ShaderType.FragmentShader,fragment);var id=GL.CreateProgram();GL.AttachShader(id,v);GL.AttachShader(id,f);GL.LinkProgram(id);GL.DeleteShader(v);GL.DeleteShader(f);return id;}
  if(lookDepthProgram==0)lookDepthProgram=Program(LookDepthFragment);if(lookTracedDepthProgram==0)lookTracedDepthProgram=Program(LookTracedDepthFragment);
  if(lookColorTex!=0&&lookWidth==width&&lookHeight==height)return;
  if(lookColorTex!=0){GL.DeleteTexture(lookColorTex);GL.DeleteTexture(lookDepthTex);GL.DeleteFramebuffer(lookColorFbo);GL.DeleteFramebuffer(lookDepthFbo);}
  int Target(PixelInternalFormat format,GlPixelFormat layout,out int fbo)
  {
   var tex=GL.GenTexture();GL.BindTexture(TextureTarget.Texture2D,tex);GL.TexImage2D(TextureTarget.Texture2D,0,format,width,height,0,layout,PixelType.Float,IntPtr.Zero);
   GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMinFilter,(int)TextureMinFilter.Linear);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMagFilter,(int)TextureMagFilter.Linear);
   GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapS,(int)TextureWrapMode.ClampToEdge);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapT,(int)TextureWrapMode.ClampToEdge);
   fbo=GL.GenFramebuffer();GL.BindFramebuffer(FramebufferTarget.Framebuffer,fbo);GL.FramebufferTexture2D(FramebufferTarget.Framebuffer,FramebufferAttachment.ColorAttachment0,TextureTarget.Texture2D,tex,0);return tex;
  }
  lookColorTex=Target(PixelInternalFormat.Rgba16f,GlPixelFormat.Rgba,out lookColorFbo);lookDepthTex=Target(PixelInternalFormat.R32f,GlPixelFormat.Red,out lookDepthFbo);
  lookWidth=width;lookHeight=height;lookDepthValid=false;
 }

 // The world stage. Call after the map, its effects and the camera blur, before the viewmodel. `linear` = the frame is scene-linear.
 internal void ApplyLookWorld(int width,int height,ReplayFrame frame,double pixelScale=1,bool linear=false)
 {
  LookStagesDrawn=0;LastLookStages=null;
  if(LookShaders.Current is null&&lookCompiledFile is null)return;
  EnsureLookPrograms();if(lookCompiledFile is null||width<=0||height<=0)return;
  Guarded(width,height,draw=>
  {
   EnsureLookTargets(width,height);
   // World depth as distance along the view (cm); the sky reads 1e9.
   lookDepthValid=CopyDepth(draw,width,height);
   GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,lookDepthFbo);GL.Viewport(0,0,width,height);
   if(lookDepthValid)
   {
    GL.UseProgram(lookDepthProgram);GL.BindVertexArray(lookVao);GL.ActiveTexture(TextureUnit.Texture0);GL.BindTexture(TextureTarget.Texture2D,depthCopyTexture);
    GL.Uniform1(GL.GetUniformLocation(lookDepthProgram,"uDepth"),0);GL.Uniform1(GL.GetUniformLocation(lookDepthProgram,"uNear"),1f);GL.Uniform1(GL.GetUniformLocation(lookDepthProgram,"uFar"),WorldFarCm);
    GL.DrawArrays(PrimitiveType.Triangles,0,3);
   }
   else{GL.ClearColor(1e9f,0,0,1);GL.Clear(ClearBufferMask.ColorBufferBit);}
   GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,draw);
   if(lookWorldProgram is { } program)RunLook(program,draw,width,height,frame,pixelScale,linear,0);
  },copyColour:false);
  if(lookWorldProgram is not null){LookStagesDrawn++;LastLookStages="world";}
 }

 // The final stage. Call after the grade and screen effects. `gunDrawn` lets gun(uv) find the viewmodel from the depth it left.
 internal void ApplyLookFinal(int width,int height,ReplayFrame frame,bool gunDrawn,double pixelScale=1,bool linear=false)
 {
  if(lookCompiledFile is null||lookFinalProgram is not { } program||lookColorTex==0||lookWidth!=width||lookHeight!=height)return;
  Guarded(width,height,draw=>
  {
   var gun=gunDrawn&&CopyDepth(draw,width,height);
   RunLook(program,draw,width,height,frame,pixelScale,linear,gun?1:0);
  },copyColour:false);
  LookStagesDrawn++;LastLookStages=LastLookStages is null?"final":LastLookStages+"+final";
 }

 // Both stages over a finished path-traced picture in the bound framebuffer. `gun`: the traced scene has the first-person weapon in it.
 internal void ApplyLookTraced(int width,int height,ReplayFrame frame,CompositionSettings composition,bool gun,bool linear=false)
 {
  LookStagesDrawn=0;LastLookStages=null;if(LookShaders.Current is null&&lookCompiledFile is null)return;
  EnsureLookPrograms();if(lookCompiledFile is null||width<=0||height<=0||traceW<=0||auxTex==0)return;
  if(SourceSunEnabled&&sourceLight is { } light){var sun=EnvironmentSunDirection(composition,light.SunDirectionNative);lookLight=((float)sun.X,(float)sun.Y,(float)sun.Z);}
  Guarded(width,height,draw=>
  {
   EnsureLookTargets(width,height);var tan=Math.Tan(frame.Camera.Fov*Math.PI/360);
   GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,lookDepthFbo);GL.Viewport(0,0,width,height);GL.UseProgram(lookTracedDepthProgram);GL.BindVertexArray(lookVao);
   foreach(var (unit,name,texture) in new[]{(0,"uAux",auxTex),(1,"uAux2",aux2Tex),(2,"uBack",accumBgTex)}){GL.ActiveTexture(TextureUnit.Texture0+unit);GL.BindTexture(TextureTarget.Texture2D,texture);GL.Uniform1(GL.GetUniformLocation(lookTracedDepthProgram,name),unit);}
   GL.Uniform2(GL.GetUniformLocation(lookTracedDepthProgram,"uTan"),(float)tan,(float)(tan*height/width));GL.Uniform2(GL.GetUniformLocation(lookTracedDepthProgram,"uTarget"),(float)width,(float)height);GL.DrawArrays(PrimitiveType.Triangles,0,3);
   GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,draw);
   if(lookWorldProgram is { } world){RunLook(world,draw,width,height,frame,1,linear,gun?2:0);LookStagesDrawn++;LastLookStages="world";}
   if(lookFinalProgram is { } final){RunLook(final,draw,width,height,frame,1,linear,gun?2:0);LookStagesDrawn++;LastLookStages=LastLookStages is null?"final":"world+final";}
  },copyColour:false);
 }
 // The same for a traced picture that already left the GPU (rows from the top): it goes up, through both stages and back in its own format.
 internal T[] ApplyLookTraced<T>(T[] pixels,int width,int height,GlPixelFormat layout,PixelType type,ReplayFrame frame,CompositionSettings composition,bool gun,bool linear=false) where T:struct
 {
  if(LookShaders.Current is null&&lookCompiledFile is null)return pixels;var row=width*4;if(pixels.Length!=row*height)throw new ArgumentException("A traced picture needs one complete frame.",nameof(pixels));
  static T[] Flip(T[] source,int row,int height){var turned=new T[source.Length];for(var y=0;y<height;y++)Array.Copy(source,y*row,turned,(height-1-y)*row,row);return turned;}
  GL.GetInteger(GetPName.DrawFramebufferBinding,out var draw);GL.GetInteger(GetPName.ReadFramebufferBinding,out var read);GL.ActiveTexture(TextureUnit.Texture0);GL.GetInteger(GetPName.TextureBinding2D,out var bound);int texture=0,framebuffer=0;
  try
  {
   texture=GL.GenTexture();GL.BindTexture(TextureTarget.Texture2D,texture);GL.TexImage2D(TextureTarget.Texture2D,0,PixelInternalFormat.Rgba32f,width,height,0,layout,type,Flip(pixels,row,height));
   GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMinFilter,(int)TextureMinFilter.Nearest);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMagFilter,(int)TextureMagFilter.Nearest);
   framebuffer=GL.GenFramebuffer();GL.BindFramebuffer(FramebufferTarget.Framebuffer,framebuffer);GL.FramebufferTexture2D(FramebufferTarget.Framebuffer,FramebufferAttachment.ColorAttachment0,TextureTarget.Texture2D,texture,0);
   ApplyLookTraced(width,height,frame,composition,gun,linear);if(LookStagesDrawn==0)return pixels;
   GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer,framebuffer);GL.ReadBuffer(ReadBufferMode.ColorAttachment0);var result=new T[pixels.Length];GL.ReadPixels(0,0,width,height,layout,type,result);return Flip(result,row,height);
  }
  finally{GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,draw);GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer,read);GL.ActiveTexture(TextureUnit.Texture0);GL.BindTexture(TextureTarget.Texture2D,bound);if(framebuffer!=0)GL.DeleteFramebuffer(framebuffer);if(texture!=0)GL.DeleteTexture(texture);}
 }

 void RunLook(LookProgram program,int draw,int width,int height,ReplayFrame frame,double pixelScale,bool linear,int gun)
 {
  // The frame so far, as the look's input.
  GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer,draw);GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,lookColorFbo);
  GL.BlitFramebuffer(0,0,width,height,0,0,width,height,ClearBufferMask.ColorBufferBit,BlitFramebufferFilter.Nearest);
  GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,draw);GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer,draw);GL.Viewport(0,0,width,height);
  GL.UseProgram(program.Id);GL.BindVertexArray(lookVao);
  GL.ActiveTexture(TextureUnit.Texture0);GL.BindTexture(TextureTarget.Texture2D,lookColorTex);GL.Uniform1(program.U("uSceneTex"),0);
  GL.ActiveTexture(TextureUnit.Texture1);GL.BindTexture(TextureTarget.Texture2D,lookDepthTex);GL.Uniform1(program.U("uDepthTex"),1);
  GL.ActiveTexture(TextureUnit.Texture2);GL.BindTexture(TextureTarget.Texture2D,gun==1?depthCopyTexture:lookDepthTex);GL.Uniform1(program.U("uGunTex"),2);
  var camera=frame.Camera;var (forward,up)=NativeStage.CameraBasis(camera);var right=Vector3D.CrossProduct(forward,up);right.Normalize();var tanH=Math.Tan(camera.Fov*Math.PI/360);
  GL.Uniform2(program.U("uResolution"),(float)width,(float)height);GL.Uniform2(program.U("uTan"),(float)tanH,(float)(tanH*height/width));
  GL.Uniform1(program.U("uTime"),(float)(frame.TimeMs/1000));GL.Uniform1(program.U("uPixelScale"),(float)Math.Max(1,pixelScale));
  GL.Uniform3(program.U("uEye"),(float)camera.X,(float)camera.Y,(float)camera.Z);GL.Uniform3(program.U("uForward"),(float)forward.X,(float)forward.Y,(float)forward.Z);
  GL.Uniform3(program.U("uRight"),(float)right.X,(float)right.Y,(float)right.Z);GL.Uniform3(program.U("uUp"),(float)up.X,(float)up.Y,(float)up.Z);
  var sun=new Vector3D(-lookLight.X,-lookLight.Y,-lookLight.Z);if(sun.LengthSquared>0)sun.Normalize();GL.Uniform3(program.U("uSunDir"),(float)sun.X,(float)sun.Y,(float)sun.Z);
  GL.Uniform1(program.U("uLinear"),linear?1:0);GL.Uniform1(program.U("uGun"),gun);
  foreach(var p in lookCompiledFile!.Params)
  {
   var loc=program.U(p.Name);if(loc<0)continue;var v=LookShaders.ValueOf(p);
   if(p.Colour)GL.Uniform3(loc,(float)v[0],(float)v[1],(float)v[2]);else GL.Uniform1(loc,(float)v[0]);
  }
  GL.DrawArrays(PrimitiveType.Triangles,0,3);
 }
}
