
using System.Text.Json;
namespace ValorantMvm;
internal static class CampathTimingVerification
{
 // Pure CPU fixtures: this runner needs no WPF window, replay assets or GL context.
 public static object Run()
 {
var checks=0;
void Check(bool ok,string message){if(!ok)throw new Exception(message);checks++;}
void Near(double a,double b,double epsilon,string label)=>Check(Math.Abs(a-b)<=epsilon,$"{label}: {a:R} vs {b:R}");
Check(Enum.IsDefined(typeof(CameraInterpolation),3),"Cinematic mode absent");
var motions=new List<object>();
foreach(var cadence in new[]{new[]{1d/120},new[]{1d/60},new[]{1d/30},new[]{.1},new[]{.2},new[]{.013,.247,.021,.169,.05}}){double x=0,v=0,t=0;int i=0;while(t<2-1e-10){var dt=Math.Min(cadence[i++%cadence.Length],2-t);var p=CameraMotion.Integrate(v,600,dt);x+=p.Displacement;v=p.Velocity;t+=dt;}Near(x,1150+50*Math.Exp(-24),1e-8,"Frame independent fly distance");Near(v,600*(1-Math.Exp(-24)),1e-8,"Frame independent velocity");motions.Add(new{Cadence=cadence,Distance=x,Velocity=v});}
CameraKey Key(long t,double x,double y=0,double yaw=0,double pitch=0,double roll=0,double fov=90)=>new(){Id=Guid.NewGuid().ToString("D"),TimeMs=t,X=x,Y=y,Yaw=yaw,Pitch=pitch,Roll=roll,Fov=fov};
CameraShot Shot(params CameraKey[] keys)=>new(){Id=Guid.NewGuid().ToString("D"),Name="Fixture",DemoId="demo",Interpolation=CameraInterpolation.Cinematic,Keys=keys.ToList()};
var two=Shot(Key(1000,0,yaw:170),Key(3000,1000,yaw:-170));
for(long t=1000;t<=3000;t+=5){var u=(t-1000)/2000d;var ease=u*u*(3-2*u);var p=CameraMath.Sample(two,t);Near(p.X,1000*ease,1e-8,"Two-key clamped cubic matches ease, key clock unchanged");Near(CameraMath.Wrap(p.Yaw-170),20*ease,1e-4,"Quaternion short wrap with endpoint ease");}
Near(CameraMath.Sample(two,1001).X,.00074975,1e-9,"Endpoint starts at rest");Near(CameraMath.Sample(two,2000).X,500,1e-10,"Midpoint at real one second");
var uneven=Shot(Key(0,0,0,0,15,20,80),Key(700,200,120,70,-10,30,90),Key(2600,900,-300,120,30,-5,95),Key(3100,1000,-280,170,-15,10,80),Key(6000,400,600,-150,0,0,100));
CameraMath.ValidateDraft(uneven,6000);
foreach(var k in uneven.Keys){var p=CameraMath.Sample(uneven,k.TimeMs);Check(p==new CameraPose(k.X,k.Y,k.Z,k.Yaw,k.Pitch,k.Roll,k.Fov),"Exact keys");}
foreach(var k in uneven.Keys.Skip(1).SkipLast(1)){var a=CameraMath.Sample(uneven,k.TimeMs-1);var b=CameraMath.Sample(uneven,k.TimeMs);var c=CameraMath.Sample(uneven,k.TimeMs+1);Near((b.X-a.X),(c.X-b.X),.02,"Uneven-time C1 position");Near(CameraMath.Wrap(b.Yaw-a.Yaw),CameraMath.Wrap(c.Yaw-b.Yaw),.01,"Uneven-time C1 spherical rotation");}
for(long t=0;t<=6000;t+=7)CameraMath.ValidatePose(CameraMath.Sample(uneven,t));
var before=CameraMath.Sample(uneven,1500);uneven.Keys[2].X+=123;Check(CameraMath.Sample(uneven,1500)!=before,"Cache invalidates in-place edit");
var serialized=JsonSerializer.Serialize(uneven);var loaded=JsonSerializer.Deserialize<CameraShot>(serialized)!;Check(CameraMath.Sample(loaded,1500)==CameraMath.Sample(uneven,1500),"Cinematic JSON round-trip");
uneven.Keys[1].Cut=true;try{CameraMath.ValidateDraft(uneven,6000);throw new Exception("Cut accepted");}catch(InvalidDataException){checks++;}uneven.Keys[1].Cut=false;
var pan=Shot(Key(0,0,yaw:0,pitch:20,roll:35),Key(2000,0,yaw:100,pitch:-30,roll:-15));var midpoint=CameraMath.Sample(pan,1000);Check(Math.Abs(midpoint.Pitch+5)>.1||Math.Abs(midpoint.Roll-10)>.1,"Compound rotation is spherical rather than axiswise");
// Independent renderer-basis reconstruction, checked against the known pole
// quaternion. Euler yaw and roll individually become undefined at pitch +/-90.
var pole=Shot(Key(0,0,yaw:0,pitch:80,roll:0),Key(2000,0,yaw:180,pitch:80,roll:180));
var polePose=CameraMath.Sample(pole,1000);
static (double[] Forward,double[] Up) Basis(CameraPose p)
{
 var yaw=p.Yaw*Math.PI/180;var pitch=p.Pitch*Math.PI/180;var roll=p.Roll*Math.PI/180;
 double[] f=[Math.Sin(yaw)*Math.Cos(pitch),Math.Cos(yaw)*Math.Cos(pitch),Math.Sin(pitch)];
 double[] u=[-Math.Sin(yaw)*Math.Sin(pitch),-Math.Cos(yaw)*Math.Sin(pitch),Math.Cos(pitch)];
 double[] cross=[f[1]*u[2]-f[2]*u[1],f[2]*u[0]-f[0]*u[2],f[0]*u[1]-f[1]*u[0]];
 return(f,Enumerable.Range(0,3).Select(i=>u[i]*Math.Cos(roll)+cross[i]*Math.Sin(roll)).ToArray());
}
var poleBasis=Basis(polePose);
// Standard XYZ quaternion (.5,.5,-.5,.5) rotates +X to +Z, +Z to -Y.
Near(poleBasis.Forward[2],1,1e-10,"Pole forward reconstructs quaternion");
Near(poleBasis.Up[1],-1,1e-10,"Pole up reconstructs quaternion");
// Also exercise both poles and their approach/departure against the independent
// System.Numerics spherical interpolation and rotated canonical camera axes.
static System.Numerics.Quaternion Rotation(CameraKey k)
{
 var radians=(float)(Math.PI/180);
 return System.Numerics.Quaternion.CreateFromAxisAngle(System.Numerics.Vector3.UnitZ,(float)(90-k.Yaw)*radians)
  *System.Numerics.Quaternion.CreateFromAxisAngle(System.Numerics.Vector3.UnitY,(float)-k.Pitch*radians)
  *System.Numerics.Quaternion.CreateFromAxisAngle(System.Numerics.Vector3.UnitX,(float)k.Roll*radians);
}
foreach(var pitch in new[]{-80d,80d})
{
 var crossing=Shot(Key(0,0,yaw:0,pitch:pitch,roll:0),Key(2000,0,yaw:180,pitch:pitch,roll:180));
 for(long t=0;t<=2000;t+=5)
 {
  var u=t/2000d;var q=System.Numerics.Quaternion.Slerp(Rotation(crossing.Keys[0]),Rotation(crossing.Keys[1]),(float)(u*u*(3-2*u)));
  var expectedForward=System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitX,q);var expectedUp=System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitZ,q);
  var actual=Basis(CameraMath.Sample(crossing,t));
  Near(actual.Forward[0],expectedForward.X,2e-6,"Pole path forward X");Near(actual.Forward[1],expectedForward.Y,2e-6,"Pole path forward Y");Near(actual.Forward[2],expectedForward.Z,2e-6,"Pole path forward Z");
  Near(actual.Up[0],expectedUp.X,2e-6,"Pole path up X");Near(actual.Up[1],expectedUp.Y,2e-6,"Pole path up Y");Near(actual.Up[2],expectedUp.Z,2e-6,"Pole path up Z");
 }
}
var oldModes=new Dictionary<string,object>();foreach(var mode in new[]{CameraInterpolation.Linear,CameraInterpolation.EaseInOut,CameraInterpolation.Spline,CameraInterpolation.Cinematic}){two.Interpolation=mode;double peak=0;for(long t=1000;t<3000;t++)peak=Math.Max(peak,(CameraMath.Sample(two,t+1).X-CameraMath.Sample(two,t).X)*1000);oldModes[mode.ToString()]=new{PeakCmS=peak,StartCmS=(CameraMath.Sample(two,1001).X-CameraMath.Sample(two,1000).X)*1000};}
return new{Checks=checks,Motions=motions,TwoKeySpeed=oldModes,CompoundRotationMidpoint=midpoint,Note="CPU source checks only; no GPU/app/native acceptance. Cinematic has deliberate endpoint ease (peak 1.5x mean on two keys), not a global slowdown."};
 }
}

