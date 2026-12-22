using System.Windows.Media.Media3D;
using OpenTK.Graphics.OpenGL4;
namespace ValorantMvm;

// Authoring guides use world coordinates and the scene depth buffer. They are deliberately absent from exports.
sealed partial class GpuWorldRenderer
{
 internal readonly record struct CampathLine(Point3D A,Point3D B,float R,float G,float BColor,float Alpha);
 readonly List<CampathLine> campathLines=[];int campathProgram,campathVao,campathVbo;bool campathUpload=true;
 int? campathSignature;
 internal int LastCampathLinesDrawn {get;private set;}
 internal bool SetCampaths(IReadOnlyList<CameraShot> shots,string activeShotId,int selectedKey)
 {
  var hash=new HashCode();hash.Add(activeShotId);hash.Add(selectedKey);
  foreach(var shot in shots.Take(64)){hash.Add(shot.Id);hash.Add(shot.Interpolation);hash.Add(shot.BoneAttachment);foreach(var k in shot.Keys){hash.Add(k.TimeMs);hash.Add(k.X);hash.Add(k.Y);hash.Add(k.Z);hash.Add(k.Yaw);hash.Add(k.Pitch);hash.Add(k.Roll);hash.Add(k.Fov);hash.Add(k.Cut);}}
  var signature=hash.ToHashCode();if(campathSignature==signature)return false;campathSignature=signature;
  campathLines.Clear();campathLines.AddRange(BuildCampathLines(shots,activeShotId,selectedKey));campathUpload=true;return true;
 }
 internal static IReadOnlyList<CampathLine> BuildCampathLines(IReadOnlyList<CameraShot> shots,string activeShotId,int selectedKey)
 {
  var result=new List<CampathLine>();
  foreach(var shot in shots.Take(64))
  {
   var active=shot.Id==activeShotId;float r=active?.12f:.45f,g=active?.85f:.55f,b=active?1f:.65f,a=active?.9f:.4f;
   Point3D Position(CameraPose p)=>new(p.X,p.Y,p.Z);
   void Line(Point3D x,Point3D y,float? alpha=null)=>result.Add(new(x,y,r,g,b,alpha??a));
   if(shot.Keys.Count>=2)
   {
    var first=shot.Keys[0].TimeMs;var last=shot.Keys[^1].TimeMs;var count=Math.Clamp(shot.Keys.Count*24,24,shot.BoneAttachment is null?2048:128);Point3D At(long t)=>Position(BoneCameraPath.Moved(shot,t,new(0,0,0,0,0,0,103),null,out _));var prior=At(first);
    for(var i=1;i<=count;i++){var next=At(first+(long)((last-first)*(double)i/count));Line(prior,next);prior=next;}
   }
   for(var i=0;i<Math.Min(shot.Keys.Count,1000);i++)
   {
    var key=shot.Keys[i];var pose=BoneCameraPath.Sample(shot,key.TimeMs,new(key.X,key.Y,key.Z,key.Yaw,key.Pitch,key.Roll,key.Fov));var origin=Position(pose);var basis=NativeStage.CameraBasis(pose);
    var right=Vector3D.CrossProduct(basis.Forward,basis.Up);right.Normalize();var distance=active&&i==selectedKey?48d:30d;
    var half=distance*Math.Tan(pose.Fov*Math.PI/360);var wide=half*OutputFraming.Scale;var center=origin+basis.Forward*distance;
    var corners=new[]{center+right*wide+basis.Up*(half*9/16),center-right*wide+basis.Up*(half*9/16),center-right*wide-basis.Up*(half*9/16),center+right*wide-basis.Up*(half*9/16)};
    for(var k=0;k<4;k++){Line(origin,corners[k]);Line(corners[k],corners[(k+1)%4]);}
    Line(origin-new Vector3D(5,0,0),origin+new Vector3D(5,0,0));Line(origin-new Vector3D(0,5,0),origin+new Vector3D(0,5,0));Line(origin-new Vector3D(0,0,5),origin+new Vector3D(0,0,5));
   }
  }
  return result;
 }
 const string CampathVertex="""
 #version 410 core
 layout(location=0) in vec3 p;layout(location=1) in vec4 c;
 uniform vec3 eye,fwd,right,up;uniform float tanH,tanV;out vec4 color;
 void main(){vec3 d=p-eye;float z=dot(d,fwd);gl_Position=vec4(dot(d,right)/tanH,dot(d,up)/tanV,1.00004*z-2.00004,z);color=c;}
 """;
 const string CampathFragment="""
 #version 410 core
 in vec4 color;out vec4 frag;void main(){frag=color;}
 """;
 internal void DrawCampaths(ReplayFrame frame,int width,int height)
 {
  LastCampathLinesDrawn=0;if(campathLines.Count==0)return;
  if(campathProgram==0)
  {
   campathProgram=Link(CampathVertex,CampathFragment);campathVao=GL.GenVertexArray();campathVbo=GL.GenBuffer();
   GL.BindVertexArray(campathVao);GL.BindBuffer(BufferTarget.ArrayBuffer,campathVbo);GL.EnableVertexAttribArray(0);GL.VertexAttribPointer(0,3,VertexAttribPointerType.Float,false,28,0);GL.EnableVertexAttribArray(1);GL.VertexAttribPointer(1,4,VertexAttribPointerType.Float,false,28,12);GL.BindVertexArray(0);
  }
  if(campathUpload)
  {
   var data=new float[campathLines.Count*14];var at=0;
   foreach(var line in campathLines)foreach(var p in new[]{line.A,line.B}){data[at++]=(float)p.X;data[at++]=(float)p.Y;data[at++]=(float)p.Z;data[at++]=line.R;data[at++]=line.G;data[at++]=line.BColor;data[at++]=line.Alpha;}
   GL.BindBuffer(BufferTarget.ArrayBuffer,campathVbo);GL.BufferData(BufferTarget.ArrayBuffer,data.Length*4,data,BufferUsageHint.DynamicDraw);campathUpload=false;
  }
  GL.UseProgram(campathProgram);int U(string name)=>GL.GetUniformLocation(campathProgram,name);
  var pose=frame.Camera;var basis=NativeStage.CameraBasis(pose);var right=Vector3D.CrossProduct(basis.Forward,basis.Up);right.Normalize();var tan=Math.Tan(pose.Fov*Math.PI/360);
  GL.Uniform3(U("eye"),(float)pose.X,(float)pose.Y,(float)pose.Z);GL.Uniform3(U("fwd"),(float)basis.Forward.X,(float)basis.Forward.Y,(float)basis.Forward.Z);GL.Uniform3(U("right"),(float)right.X,(float)right.Y,(float)right.Z);GL.Uniform3(U("up"),(float)basis.Up.X,(float)basis.Up.Y,(float)basis.Up.Z);GL.Uniform1(U("tanH"),(float)tan);GL.Uniform1(U("tanV"),(float)(tan*height/width));
  GL.Enable(EnableCap.DepthTest);GL.DepthMask(false);GL.Enable(EnableCap.Blend);GL.BlendFunc(BlendingFactor.SrcAlpha,BlendingFactor.OneMinusSrcAlpha);GL.LineWidth(1.5f);GL.BindVertexArray(campathVao);GL.DrawArrays(PrimitiveType.Lines,0,campathLines.Count*2);GL.BindVertexArray(0);GL.LineWidth(1);GL.DepthMask(true);GL.UseProgram(program);ResetDrawState();LastCampathLinesDrawn=campathLines.Count;
 }
}
