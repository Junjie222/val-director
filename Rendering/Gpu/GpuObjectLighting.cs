using OpenTK.Graphics.OpenGL4;
using System.Windows.Media.Media3D;
namespace ValorantMvm;
sealed partial class GpuWorldRenderer
{
 const string ObjectLightGlsl="""
 uniform int uObjectLights;
 uniform vec4 uObjA[16],uObjB[16],uObjC[16],uObjD[16],uObjE[16],uObjF[16];
 // A=position/range, B=forward/type, C=linear colour/power, D=right/width, E=up/height, F=cone cosines/radius/shadows.
 void objectSample(int i,vec3 p,vec2 q,out vec3 L,out float dist,out vec3 energy){
  vec3 lp=uObjA[i].xyz;float type=uObjB[i].w;
  if(type>1.5)lp+=uObjD[i].xyz*(q.x-.5)*uObjD[i].w+uObjE[i].xyz*(q.y-.5)*uObjE[i].w;
  else if(q.x>=0.0){float z=q.x*2.0-1.0,phi=q.y*6.2831853,r=sqrt(max(0.0,1.0-z*z));lp+=vec3(r*cos(phi),r*sin(phi),z)*uObjF[i].z;}
  vec3 dv=lp-p;float d2=dot(dv,dv);dist=sqrt(d2);L=dv/max(dist,1e-4);float range=uObjA[i].w;
  float win=clamp(1.0-pow(d2/(range*range),2.0),0.0,1.0);float att=win*win/(d2+uObjF[i].z*uObjF[i].z+1.0);
  if(type>.5&&type<1.5){float cone=clamp((dot(-L,uObjB[i].xyz)-uObjF[i].y)/max(uObjF[i].x-uObjF[i].y,1e-4),0.0,1.0);att*=cone*cone;}
  if(type>1.5)att*=max(dot(-L,uObjB[i].xyz),0.0);
  energy=uObjC[i].rgb*uObjC[i].w*att;
 }
 """;
 const string ObjectRasterGlsl="""
 vec3 objectLighting(vec3 base,vec3 n,vec3 p,vec3 V,float metal,float rough){
  vec3 result=vec3(0);for(int i=0;i<uObjectLights;i++){
   int count=uObjB[i].w>1.5?4:1;
   for(int j=0;j<count;j++){
    vec2 q=count==1?vec2(-1):vec2((j&1)==0?.25:.75,j<2?.25:.75);vec3 L,energy;float dist;objectSample(i,p,q,L,dist,energy);
    float nl=max(dot(n,L),0.0),nv=max(dot(n,V),1e-4);if(nl<=0.0)continue;vec3 H=normalize(L+V);float nh=max(dot(n,H),0.0),vh=max(dot(V,H),0.0);
    float a=max(rough*rough,.0016),a2=a*a,d=nh*nh*(a2-1.0)+1.0,D=a2/(3.14159265*d*d),k=(rough+1.0)*(rough+1.0)/8.0;
    float G=nv/(nv*(1.0-k)+k)*nl/(nl*(1.0-k)+k);vec3 F0=mix(vec3(.04),base,metal),F=F0+(1.0-F0)*pow(1.0-vh,5.0);
    result+=(base*(1.0-metal)/3.14159265+D*G*F/max(4.0*nv*nl,1e-4))*energy*nl/float(count);
   }
  }return result;
 }
 """;
 // Screen props add their own area light after the scene's lights (GpuScreenProps.cs); the tracer passes the screens of its own frame.
 void SetObjectLights(int shader,CompositionSettings settings,long time,IReadOnlyList<(SceneObjectPose Pose,ScreenRuntime.State State)>? screens=null)
 {
  var lights=SceneObjects.At(settings,time).Where(o=>o.Object.IsLight&&o.Object.Intensity>0).Take(SceneObjects.MaxLights).ToArray();var count=lights.Length;if((screens??screenStates).Count>0)count=AppendScreenLights(shader,count,screens??screenStates);GL.Uniform1(GL.GetUniformLocation(shader,"uObjectLights"),count);
  for(var i=0;i<lights.Length;i++)
  {
   var p=lights[i];var o=p.Object;var pos=p.Position;var f=p.Direction(new(1,0,0));var r=p.Direction(new(0,1,0));var u=p.Direction(new(0,0,1));var c=SceneObjects.Colour(o);static float Linear(double v)=>(float)(v<=.04045?v/12.92:Math.Pow((v+.055)/1.055,2.4));
   void V(string name,double x,double y,double z,double w)=>GL.Uniform4(GL.GetUniformLocation(shader,name+"["+i+"]"),(float)x,(float)y,(float)z,(float)w);
   V("uObjA",pos.X,pos.Y,pos.Z,o.RangeCm);V("uObjB",f.X,f.Y,f.Z,o.Kind=="rect"?2:o.Kind=="spot"?1:0);V("uObjC",Linear(c.R),Linear(c.G),Linear(c.B),o.Intensity*Math.Clamp(o.Opacity,0,1)*10000);V("uObjD",r.X,r.Y,r.Z,o.WidthCm*o.ScaleY);V("uObjE",u.X,u.Y,u.Z,o.HeightCm*o.ScaleZ);V("uObjF",Math.Cos(Math.Min(o.InnerCone,o.OuterCone)*Math.PI/180),Math.Cos(o.OuterCone*Math.PI/180),o.RadiusCm,o.Shadows?1:0);
  }
 }
}
