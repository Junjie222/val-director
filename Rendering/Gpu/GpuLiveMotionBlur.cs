using System.Windows.Media.Media3D;
using OpenTK.Graphics.OpenGL4;

namespace ValorantMvm;

// Motion blur of the live picture (Look > Viewport). Runs on the finished world before the gun is drawn, so the gun and hands stay sharp.
// 1. movement of every pixel on the screen, from its depth, the camera's last step and the steps of the players standing there;
// 2. the largest movement around each block of pixels, so a moving edge also spreads over what is still beside it;
// 3. samples along the movement, in linear light, weighed by depth so a sharp thing in front does not smear into the background.
// Renders have their own motion blur made of real in-between moments (GpuMotionBlur.cs) and never use this one.
sealed partial class GpuWorldRenderer
{
 const string LiveMotionFragment="""
  uniform sampler2D uDepth;uniform ivec2 uSize;uniform vec2 uTan;uniform float uNear,uFar,uShare,uReach;
  uniform vec3 uF,uR,uU,uF0,uR0,uU0,uMoved,uEye;uniform int uPlayers;uniform vec3 uPlayer[12],uPlayerMoved[12];
  void main(){ivec2 at=ivec2(gl_FragCoord.xy);float d=texelFetch(uDepth,at,0).r;bool sky=d>=1.0;float away=sky?1e6:2.0*uFar*uNear/((uFar+uNear)-(d*2.0-1.0)*(uFar-uNear));
   vec2 uv=gl_FragCoord.xy/vec2(uSize),n=uv*2.0-1.0;vec3 p=(uF+uR*(n.x*uTan.x)+uU*(n.y*uTan.y))*away;vec3 before=p+uMoved;
   if(!sky)for(int i=0;i<uPlayers;i++){vec3 o=p+uEye-uPlayer[i];if(dot(o.xy,o.xy)<2500.0&&o.z>4.0&&o.z<215.0){before-=uPlayerMoved[i];break;}}
   float z=dot(before,uF0);vec2 v=vec2(0.0);
   if(z>1.0){vec2 old=vec2(dot(before,uR0),dot(before,uU0))/(z*uTan)*0.5+0.5;v=(uv-old)*vec2(uSize)*0.5*uShare;float l=length(v);if(l>uReach)v*=uReach/l;}
   outColor=vec4(v,log2(max(away,1.0)),1.0);}
  """;
 const string LiveMotionMaxFragment="""
  uniform sampler2D uMotion;uniform ivec2 uSize;uniform int uBlock,uAround;
  void main(){ivec2 middle=ivec2(gl_FragCoord.xy)*uBlock+uBlock/2;vec2 most=vec2(0.0);float best=0.0;
   for(int y=-8;y<=8;y++)for(int x=-8;x<=8;x++){vec2 v=texelFetch(uMotion,clamp(middle+ivec2(x,y)*uAround/8,ivec2(0),uSize-1),0).xy;float l=dot(v,v);if(l>best){best=l;most=v;}}
   outColor=vec4(most,0.0,1.0);}
  """;
 const string LiveMotionGatherFragment="""
  uniform sampler2D uColour,uMotion,uMost;uniform ivec2 uSize;uniform int uBlock;
  float cone(float d,float l){return clamp(1.0-d/max(l,0.5),0.0,1.0);}
  float covers(float d,float l){return 1.0-smoothstep(0.95*l,1.05*l+0.01,d);}
  void main(){ivec2 at=ivec2(gl_FragCoord.xy);vec4 c=texelFetch(uColour,at,0);vec2 most=texelFetch(uMost,at/uBlock,0).xy;
   if(dot(most,most)<0.25){outColor=c;return;}
   vec4 own=texelFetch(uMotion,at,0);float l=length(own.xy);vec2 mine=l<0.5?most:own.xy;float noise=fract(52.9829189*fract(dot(gl_FragCoord.xy,vec2(0.06711056,0.00583715))));
   float weight=1.0/max(l,0.5);vec3 sum=c.rgb*c.rgb*weight;
   for(int i=0;i<24;i++){float t=(float(i)+noise)/12.0-1.0;vec2 o=t*((i&2)==0?most:mine);ivec2 q=clamp(ivec2(gl_FragCoord.xy+o),ivec2(0),uSize-1);if(q==at)continue;
    vec4 there=texelFetch(uMotion,q,0);float d=length(o),k=length(there.xy);float front=clamp(1.0+(own.z-there.z)*20.0,0.0,1.0),behind=clamp(1.0+(there.z-own.z)*20.0,0.0,1.0);
    float w=front*cone(d,k)+behind*cone(d,l)+2.0*covers(d,k)*covers(d,l);vec3 s=texelFetch(uColour,q,0).rgb;sum+=s*s*w;weight+=w;}
   outColor=vec4(sqrt(sum/weight),c.a);}
  """;
 readonly LiveMotion liveMotion=new();
 // True when the picture was blurred; the view then needs one more frame once the movement has ended.
 internal bool LastLiveMotionBlur {get;private set;}
 internal void ResetLiveMotion(){liveMotion.Reset();LastLiveMotionBlur=false;}
 internal void ApplyLiveMotionBlur(int width,int height,ReplayFrame frame,double strength,double clockMs)
 {
  LastLiveMotionBlur=false;if(strength<=0||width<=0||height<=0){liveMotion.Reset();return;}
  var roots=new Dictionary<int,Point3D>();if(recordedPlayers is not null)foreach(var p in PlayersAt(frame))roots[p.Guid]=p.Root;
  if(liveMotion.Next(frame.Camera,frame.TimeMs,clockMs,roots) is { } step)DrawLiveMotionBlur(width,height,step,strength);
 }
 internal void DrawLiveMotionBlur(int width,int height,LiveMotion.Step step,double strength)=>Guarded(width,height,draw=>
 {
  if(!CopyDepth(draw,width,height))return;var colour=RasterColourCopy(draw,width,height,FrameDepth.Display8);var reach=LiveMotion.Reach(height);const int block=16;
  int U(int program,string name)=>GL.GetUniformLocation(program,name);void V(int program,string name,Vector3D v)=>GL.Uniform3(U(program,name),(float)v.X,(float)v.Y,(float)v.Z);
  var motion=Target("live-motion",width,height,PixelInternalFormat.Rgba16f);var most=Target("live-motion-most",(width+block-1)/block,(height+block-1)/block,PixelInternalFormat.Rgba16f);
  var p=FxProgram("live-motion",LiveMotionFragment);GL.UseProgram(p);var (f,r,up)=LiveMotion.Axes(step.To);var (f0,r0,up0)=LiveMotion.Axes(step.From);var tan=Math.Tan(step.To.Fov*Math.PI/360);
  V(p,"uF",f);V(p,"uR",r);V(p,"uU",up);V(p,"uF0",f0);V(p,"uR0",r0);V(p,"uU0",up0);V(p,"uMoved",new(step.To.X-step.From.X,step.To.Y-step.From.Y,step.To.Z-step.From.Z));V(p,"uEye",new(step.To.X,step.To.Y,step.To.Z));
  GL.Uniform2(U(p,"uSize"),width,height);GL.Uniform2(U(p,"uTan"),(float)tan,(float)(tan*height/width));GL.Uniform1(U(p,"uNear"),1f);GL.Uniform1(U(p,"uFar"),WorldFarCm);GL.Uniform1(U(p,"uShare"),(float)LiveMotion.Share(strength,step.Seconds));GL.Uniform1(U(p,"uReach"),(float)reach);
  GL.Uniform1(U(p,"uPlayers"),step.Players.Count);for(var i=0;i<step.Players.Count;i++){V(p,$"uPlayer[{i}]",(Vector3D)step.Players[i].Root);V(p,$"uPlayerMoved[{i}]",step.Players[i].Moved);}
  Pass(p,motion,("uDepth",depthCopyTexture));
  p=FxProgram("live-motion-most",LiveMotionMaxFragment);GL.UseProgram(p);GL.Uniform2(U(p,"uSize"),width,height);GL.Uniform1(U(p,"uBlock"),block);GL.Uniform1(U(p,"uAround"),(int)Math.Ceiling(reach)+block/2);Pass(p,most,("uMotion",motion.Texture));
  p=FxProgram("live-motion-gather",LiveMotionGatherFragment);GL.UseProgram(p);GL.Uniform2(U(p,"uSize"),width,height);GL.Uniform1(U(p,"uBlock"),block);
  Pass(p,new FxTarget{Framebuffer=draw,Width=width,Height=height},("uColour",colour),("uMotion",motion.Texture),("uMost",most.Texture));LastLiveMotionBlur=true;
 },copyColour:false);
}
