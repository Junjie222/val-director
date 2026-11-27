using System.Runtime.CompilerServices;
namespace ValorantMvm;

// Whole-path timing: real key milliseconds are spline knots,
// with rest at the two path endpoints, not an ease/restart at every key.
// Position/FOV use a clamped cubic spline; rotations use spherical Bezier
// segments with time-weighted quaternion tangents. Existing Spline is unchanged.
internal static class CinematicCamera
{
 sealed class CacheEntry {public Compiled? Path;}
 static readonly ConditionalWeakTable<CameraShot,CacheEntry> cache=new();
 public static CameraPose Sample(CameraShot shot,long timeMs)=>Sample(shot,(double)timeMs);
 public static CameraPose Sample(CameraShot shot,double timeMs)
 {
  var entry=cache.GetValue(shot,_=>new());lock(entry)
  {
   if(entry.Path is null||!entry.Path.Matches(shot.Keys))entry.Path=new(shot.Keys);
   return entry.Path.Sample(timeMs);
  }
 }
 sealed class Compiled
 {
  readonly CameraKey[] keys;readonly double[][] values,second;readonly Q[] rotations;readonly V[] tangents;
  readonly double minFov,maxFov;
  public Compiled(List<CameraKey> source)
  {
   keys=source.Select(k=>new CameraKey{TimeMs=k.TimeMs,X=k.X,Y=k.Y,Z=k.Z,Yaw=k.Yaw,Pitch=k.Pitch,Roll=k.Roll,Fov=k.Fov,Cut=k.Cut}).ToArray();
   values=[keys.Select(k=>k.X).ToArray(),keys.Select(k=>k.Y).ToArray(),keys.Select(k=>k.Z).ToArray(),keys.Select(k=>k.Fov).ToArray()];
   second=values.Select(SecondDerivatives).ToArray();minFov=values[3].Min();maxFov=values[3].Max();
   rotations=new Q[keys.Length];tangents=new V[keys.Length];
   for(var i=0;i<keys.Length;i++){rotations[i]=Q.From(keys[i]);if(i>0&&Q.Dot(rotations[i-1],rotations[i])<0)rotations[i]=rotations[i]*-1;}
   for(var i=1;i+1<keys.Length;i++)
   {
    double previous=keys[i].TimeMs-keys[i-1].TimeMs,next=keys[i+1].TimeMs-keys[i].TimeMs;
    var back=(rotations[i].Inverse()*rotations[i-1]).Log()*(-1/previous);
    var ahead=(rotations[i].Inverse()*rotations[i+1]).Log()*(1/next);
    tangents[i]=(back*next+ahead*previous)*(1/(previous+next));
   }
  }
  public bool Matches(List<CameraKey> source)
  {
   if(source.Count!=keys.Length)return false;
   for(var i=0;i<keys.Length;i++){var a=keys[i];var b=source[i];if(a.TimeMs!=b.TimeMs||a.X!=b.X||a.Y!=b.Y||a.Z!=b.Z||a.Yaw!=b.Yaw||a.Pitch!=b.Pitch||a.Roll!=b.Roll||a.Fov!=b.Fov||a.Cut!=b.Cut)return false;}
   return true;
  }
  // Solve the standard tridiagonal C2 cubic system with first derivatives zero
  // at the first/last key. Interior knot times are never eased or retimed.
  double[] SecondDerivatives(double[] v)
  {
   var n=keys.Length;var diagonal=new double[n];var upper=new double[n];var rhs=new double[n];
   double H(int i)=>keys[i+1].TimeMs-keys[i].TimeMs;
   var first=H(0);diagonal[0]=2*first;upper[0]=first;rhs[0]=6*(v[1]-v[0])/first;
   for(var i=1;i<n;i++)
   {
    var previous=H(i-1);double lower=previous;
    if(i==n-1){diagonal[i]=2*previous;rhs[i]=-6*(v[i]-v[i-1])/previous;}
    else{var next=H(i);diagonal[i]=2*(previous+next);upper[i]=next;rhs[i]=6*((v[i+1]-v[i])/next-(v[i]-v[i-1])/previous);}
    var factor=lower/diagonal[i-1];diagonal[i]-=factor*upper[i-1];rhs[i]-=factor*rhs[i-1];
   }
   var result=new double[n];result[^1]=rhs[^1]/diagonal[^1];for(var i=n-2;i>=0;i--)result[i]=(rhs[i]-upper[i]*result[i+1])/diagonal[i];return result;
  }
  public CameraPose Sample(double time)
  {
   static CameraPose Pose(CameraKey k)=>new(k.X,k.Y,k.Z,k.Yaw,k.Pitch,k.Roll,k.Fov);
   if(time<=keys[0].TimeMs)return Pose(keys[0]);if(time>=keys[^1].TimeMs)return Pose(keys[^1]);
   int lo=1,hi=keys.Length-1;while(lo<hi){var m=(lo+hi)/2;if(keys[m].TimeMs<time)lo=m+1;else hi=m;}
   if(keys[lo].TimeMs==time)return Pose(keys[lo]);var j=lo-1;
   double span=keys[lo].TimeMs-keys[j].TimeMs,u=(time-keys[j].TimeMs)/span,left=1-u;
   double Curve(int c)=>left*values[c][j]+u*values[c][lo]+((left*left*left-left)*second[c][j]+(u*u*u-u)*second[c][lo])*span*span/6;
   var a=rotations[j];var d=rotations[lo];var b=a*Q.Exp(tangents[j]*(span/3));var c=d*Q.Exp(tangents[lo]*(-span/3));
   var ab=Q.Slerp(a,b,u);var bc=Q.Slerp(b,c,u);var cd=Q.Slerp(c,d,u);
   var q=Q.Slerp(Q.Slerp(ab,bc,u),Q.Slerp(bc,cd,u),u);
   var angles=q.Angles();return new(Math.Clamp(Curve(0),-1e6,1e6),Math.Clamp(Curve(1),-1e6,1e6),Math.Clamp(Curve(2),-1e6,1e6),angles.Yaw,angles.Pitch,angles.Roll,Math.Clamp(Curve(3),minFov,maxFov));
  }
 }
 readonly record struct V(double X,double Y,double Z)
 {
  public static V operator +(V a,V b)=>new(a.X+b.X,a.Y+b.Y,a.Z+b.Z);
  public static V operator *(V a,double s)=>new(a.X*s,a.Y*s,a.Z*s);
  public double Length=>Math.Sqrt(X*X+Y*Y+Z*Z);
 }
 readonly record struct Q(double W,double X,double Y,double Z)
 {
  public static Q operator *(Q a,double s)=>new(a.W*s,a.X*s,a.Y*s,a.Z*s);
  public static Q operator +(Q a,Q b)=>new(a.W+b.W,a.X+b.X,a.Y+b.Y,a.Z+b.Z);
  public static Q operator *(Q a,Q b)=>new(a.W*b.W-a.X*b.X-a.Y*b.Y-a.Z*b.Z,a.W*b.X+a.X*b.W+a.Y*b.Z-a.Z*b.Y,a.W*b.Y-a.X*b.Z+a.Y*b.W+a.Z*b.X,a.W*b.Z+a.X*b.Y-a.Y*b.X+a.Z*b.W);
  public static double Dot(Q a,Q b)=>a.W*b.W+a.X*b.X+a.Y*b.Y+a.Z*b.Z;
  Q Unit()=>this*(1/Math.Sqrt(Math.Max(Dot(this,this),1e-24)));
  public Q Inverse()=>new Q(W,-X,-Y,-Z)*(1/Math.Max(Dot(this,this),1e-24));
  public V Log(){var q=Unit();var length=Math.Sqrt(q.X*q.X+q.Y*q.Y+q.Z*q.Z);return length<1e-12?default:new V(q.X,q.Y,q.Z)*(Math.Atan2(length,q.W)/length);}
  public static Q Exp(V v){var angle=v.Length;if(angle<1e-12)return new Q(1,v.X,v.Y,v.Z).Unit();var s=Math.Sin(angle)/angle;return new(Math.Cos(angle),v.X*s,v.Y*s,v.Z*s);}
  public static Q Slerp(Q a,Q b,double u)
  {
   a=a.Unit();b=b.Unit();var dot=Dot(a,b);if(dot<0){b=b*-1;dot=-dot;}if(dot>.9995)return (a*(1-u)+b*u).Unit();
   var theta=Math.Acos(Math.Clamp(dot,-1,1));return (a*(Math.Sin((1-u)*theta)/Math.Sin(theta))+b*(Math.Sin(u*theta)/Math.Sin(theta))).Unit();
  }
  public static Q From(CameraKey k)
  {
   // NativeStage: yaw zero faces +Y, positive pitch looks up, positive roll
   // rotates the up vector about forward. Convert to the standard XYZ frame.
   const double half=Math.PI/360;double cr=Math.Cos(k.Roll*half),sr=Math.Sin(k.Roll*half),cp=Math.Cos(-k.Pitch*half),sp=Math.Sin(-k.Pitch*half),cy=Math.Cos((90-k.Yaw)*half),sy=Math.Sin((90-k.Yaw)*half);
   return new Q(cr*cp*cy+sr*sp*sy,sr*cp*cy-cr*sp*sy,cr*sp*cy+sr*cp*sy,cr*cp*sy-sr*sp*cy).Unit();
  }
  public (double Yaw,double Pitch,double Roll) Angles()
  {
   var q=Unit();const double degrees=180/Math.PI;
   var forwardX=2*(q.W*q.W+q.X*q.X)-1;var forwardY=2*(q.X*q.Y+q.W*q.Z);var forwardZ=2*(q.X*q.Z-q.W*q.Y);
   var horizontal=Math.Sqrt(forwardX*forwardX+forwardY*forwardY);
   // At a pole atan2(0,0) cannot determine yaw and roll independently. Choose
   // roll zero and recover their combined rotation from the other matrix axis,
   // preserving the actual orientation (and therefore the rendered up vector).
   var yaw=horizontal<1e-10?Math.Atan2(2*(q.W*q.Z-q.X*q.Y),1-2*(q.X*q.X+q.Z*q.Z)):Math.Atan2(forwardY,forwardX);
   var roll=horizontal<1e-10?0:Math.Atan2(2*(q.Y*q.Z+q.W*q.X),2*(q.W*q.W+q.Z*q.Z)-1);
   return (CameraMath.Wrap(90-yaw*degrees),Math.Atan2(forwardZ,horizontal)*degrees,CameraMath.Wrap(roll*degrees));
  }
 }
}
