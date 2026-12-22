using System.Text.Json;
using System.Text.Json.Serialization;
namespace ValorantMvm;
public sealed class CameraKey
{
 [JsonRequired] public string Id {get;set;}="";
 [JsonRequired] public long TimeMs {get;set;}
 [JsonRequired] public double X {get;set;}
 [JsonRequired] public double Y {get;set;}
 [JsonRequired] public double Z {get;set;}
 [JsonRequired] public double Yaw {get;set;}
 [JsonRequired] public double Pitch {get;set;}
 [JsonRequired] public double Roll {get;set;}
 [JsonRequired] public double Fov {get;set;}=90;
 [JsonRequired] public bool Cut {get;set;}
 [JsonIgnore] public string TimeLabel=>$"{TimeMs/1000d:0.000} s";
 [JsonIgnore] public string Transition=>Cut?"Cut into key":"Continuous into key";
 [JsonIgnore] public string PoseLabel=>$"{X:0.##}, {Y:0.##}, {Z:0.##}";
}
// Spline (Dolly pass): centripetal Catmull-Rom position traversed with a monotone C1 time map (it can swing past keys on sharp turns:
// 73 cm past a 1,000 cm leg in the hairpin check; clamped only to +/-1e6); yaw/roll shortest-arc and pitch/FOV monotone cubic (PCHIP, clamped per segment, no overshoot).
// Linear/EaseInOut sampling is bit-identical to the base build.
public enum CameraInterpolation { Linear=0,EaseInOut=1,Spline=2,Cinematic=3 }
public sealed class CameraShot
{
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public string? PovActorId {get;set;}
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public BoneCameraAttachment? BoneAttachment {get;set;}
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public CameraPose? BoneFallback {get;set;}
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public CameraLookAt? LookAt {get;set;}
 [JsonRequired] public string Id {get;set;}="";
 [JsonRequired] public string Name {get;set;}="";
 [JsonRequired] public string DemoId {get;set;}="";
 [JsonRequired] public List<CameraKey> Keys {get;set;}=[];
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
 [JsonConverter(typeof(JsonStringEnumConverter<CameraInterpolation>))]
 public CameraInterpolation Interpolation {get;set;}=CameraInterpolation.Linear;
}
public sealed class CameraAuthoring
{
 [JsonRequired] public List<CameraShot> Shots {get;set;}=[];
 public string? SelectedShotId {get;set;}
 public CameraAuthoring Copy()=>JsonSerializer.Deserialize<CameraAuthoring>(JsonSerializer.Serialize(this))!;
}
public sealed record CameraPose(double X,double Y,double Z,double Yaw,double Pitch,double Roll,double Fov);
public static class CameraMath
{
 public static CameraShot CreateShot(DemoEntry demo,string name)
 {
  if(demo.Metadata.DurationMs<1)throw new InvalidDataException("Replay needs a positive duration to author a shot.");
  return new(){Id=Guid.NewGuid().ToString("D"),Name=name,DemoId=demo.Id,Keys=[new(){Id=Guid.NewGuid().ToString("D"),TimeMs=0},new(){Id=Guid.NewGuid().ToString("D"),TimeMs=Math.Min(5000,demo.Metadata.DurationMs)}]};
 }
 public static void Validate(CameraAuthoring state,IReadOnlyList<DemoEntry> demos)
 {
  if(state is null||state.Shots is null||state.Shots.Count>1000)throw new InvalidDataException("Invalid camera shot collection.");
  var ids=new HashSet<string>();var keyIds=new HashSet<string>();
  foreach(var shot in state.Shots)
  {
   BoneCamera.Validate(shot?.BoneAttachment);shot?.LookAt?.Validate();
   if(shot?.BoneFallback is {} fallback)ValidatePose(fallback);
   if(shot is null||!Guid.TryParse(shot.Id,out _)||!ids.Add(shot.Id)||string.IsNullOrWhiteSpace(shot.Name)||shot.Name.Length>128||shot.Keys is null||shot.Keys.Count<2||shot.Keys.Count>10000||!Enum.IsDefined(shot.Interpolation))throw new InvalidDataException("Each shot needs a unique ID, name, supported interpolation and at least two keys.");
   var demo=demos.FirstOrDefault(d=>d.Id==shot.DemoId)??throw new InvalidDataException("Shot replay is absent from this project.");
   long previous=-1;
   foreach(var key in shot.Keys)
   {
    if(key is null||!Guid.TryParse(key.Id,out _)||!keyIds.Add(key.Id)||key.TimeMs<0||key.TimeMs>86_400_000||key.TimeMs>demo.Metadata.DurationMs||key.TimeMs<=previous)throw new InvalidDataException("Key times must be unique, increasing and within replay duration (maximum 24 hours).");
    if(previous<0&&key.Cut)throw new InvalidDataException("The first key cannot cut from an absent key.");
    ValidatePose(Pose(key));
    previous=key.TimeMs;
   }
  }
  if(state.SelectedShotId is not null&&!ids.Contains(state.SelectedShotId))throw new InvalidDataException("Selected shot is absent.");
 }
 static bool FiniteBounded(double value,double maximum)=>double.IsFinite(value)&&Math.Abs(value)<=maximum;
 public static void ValidatePose(CameraPose pose)
 {
  if(!FiniteBounded(pose.X,1_000_000)||!FiniteBounded(pose.Y,1_000_000)||!FiniteBounded(pose.Z,1_000_000))throw new InvalidDataException("Position must be finite and within +/- 1,000,000 manual units.");
  if(!FiniteBounded(pose.Yaw,180)||!FiniteBounded(pose.Roll,180)||!FiniteBounded(pose.Pitch,90))throw new InvalidDataException("Yaw/roll must be within +/-180 degrees; pitch within +/-90.");
  if(!double.IsFinite(pose.Fov)||pose.Fov<=0||pose.Fov>=180)throw new InvalidDataException("FOV must be finite and strictly between 0 and 180 degrees.");
 }
 public static CameraShot CopyShot(CameraShot shot)=>JsonSerializer.Deserialize<CameraShot>(JsonSerializer.Serialize(shot))!;
 static CameraPose Pose(CameraKey key)=>new(key.X,key.Y,key.Z,key.Yaw,key.Pitch,key.Roll,key.Fov);
 public static double Wrap(double angle)=>((angle+180)%360+360)%360-180;
 public static CameraPose Sample(CameraShot shot,long timeMs)
 {
  if(shot.Keys.Count<2)throw new InvalidDataException("A shot needs two keys.");
  return BoneCameraPath.Sample(shot,timeMs,new(0,0,0,0,0,0,103));
 }
 internal static CameraPose SampleUnattached(CameraShot shot,long timeMs)=>SampleUnattached(shot,(double)timeMs);
 internal static CameraPose SampleUnattached(CameraShot shot,double timeMs)
 {
  if(!double.IsFinite(timeMs)||timeMs<0||timeMs>86_400_000)throw new InvalidDataException("Local sample time must be between 0 and 24 hours.");
  if(shot.Keys.Count<2)throw new InvalidDataException("A shot needs two keys.");
  if(!Enum.IsDefined(shot.Interpolation))throw new InvalidDataException("Camera interpolation mode is unsupported.");
  if(timeMs<=shot.Keys[0].TimeMs)return Pose(shot.Keys[0]);
  if(shot.Interpolation==CameraInterpolation.Cinematic)return CinematicCamera.Sample(shot,timeMs);
  if(shot.Interpolation==CameraInterpolation.Spline)return SampleSpline(shot.Keys,timeMs);
  for(var i=1;i<shot.Keys.Count;i++)
  {
   var b=shot.Keys[i];var a=shot.Keys[i-1];
   if(timeMs==b.TimeMs)return Pose(b);
   if(timeMs<b.TimeMs)
   {
    if(b.Cut)return Pose(a);
    var weight=(timeMs-a.TimeMs)/(b.TimeMs-a.TimeMs);
    if(shot.Interpolation==CameraInterpolation.EaseInOut)weight=weight*weight*(3-2*weight);
    double Linear(double start,double end)=>start+(end-start)*weight;
    double Angle(double start,double end)=>Wrap(start+Wrap(end-start)*weight);
    return new(Linear(a.X,b.X),Linear(a.Y,b.Y),Linear(a.Z,b.Z),Angle(a.Yaw,b.Yaw),Linear(a.Pitch,b.Pitch),Angle(a.Roll,b.Roll),Linear(a.Fov,b.Fov));
   }
  }
  return Pose(shot.Keys[^1]);
 }
 // Editable campath (0..1000 keys, whole match). Validate stays the strict project rule (>= 2 keys). Hard cuts survive only on
 // keys loaded from older Linear/EaseInOut takes; Spline campaths and first keys never cut.
 public static void ValidateDraft(CameraShot shot,long maxMs)
 {
  BoneCamera.Validate(shot?.BoneAttachment);shot?.LookAt?.Validate();
  if(shot?.BoneFallback is {} fallback)ValidatePose(fallback);
  if(maxMs<0||maxMs>86_400_000)throw new InvalidDataException("Campath range must be within 0-24 hours.");
  if(shot is null||!Guid.TryParse(shot.Id,out _)||string.IsNullOrWhiteSpace(shot.Name)||shot.Name.Length>128||shot.Keys is null||shot.Keys.Count>1000||!Enum.IsDefined(shot.Interpolation))
   throw new InvalidDataException("A campath needs an ID, a name of at most 128 characters, a supported interpolation and at most 1,000 keys.");
  var ids=new HashSet<string>();long previous=-1;
  foreach(var key in shot.Keys)
  {
   if(key is null||!Guid.TryParse(key.Id,out _)||!ids.Add(key.Id))throw new InvalidDataException("Each campath key needs its own unique ID.");
   if(key.TimeMs<0||key.TimeMs>maxMs||key.TimeMs<=previous)throw new InvalidDataException($"Campath key times must be strictly increasing and within 0-{maxMs} ms.");
   if(key.Cut&&(previous<0||shot.Interpolation is CameraInterpolation.Spline or CameraInterpolation.Cinematic))throw new InvalidDataException("Hard cuts are kept only on keys loaded from older Linear/Ease takes, never on a first key or a spline/cinematic campath.");
   ValidatePose(Pose(key));previous=key.TimeMs;
  }
 }
 // Local and stateless: segment j..j+1 uses keys j-1..j+2 of the same cut-free run (a Cut key starts a new run, like Linear).
 static CameraPose SampleSpline(List<CameraKey> keys,double timeMs)
 {
  var last=keys.Count-1;if(timeMs>=keys[last].TimeMs)return Pose(keys[last]);
  int lo=1,hi=last;while(lo<hi){var mid=lo+(hi-lo)/2;if(keys[mid].TimeMs<timeMs)lo=mid+1;else hi=mid;}
  var b=keys[lo];if(b.TimeMs==timeMs)return Pose(b);var j=lo-1;var a=keys[j];if(b.Cut)return Pose(a);
  bool prev=j>0&&!a.Cut,next=j+2<=last&&!keys[j+2].Cut;var p0=prev?keys[j-1]:a;var p3=next?keys[j+2]:b;
  double t0=p0.TimeMs,t1=a.TimeMs,t2=b.TimeMs,t3=p3.TimeMs,t=timeMs;
  double Monotone(double v0,double v1,double v2,double v3)=>Pchip(t0,t1,t2,t3,v0,v1,v2,v3,prev,next,t,true);
  double Angle(Func<CameraKey,double> f){var v1=f(a);var v2=v1+Wrap(f(b)-v1);var v0=prev?v1-Wrap(v1-f(p0)):0;var v3=next?v2+Wrap(f(p3)-v2):0;return Wrap(Monotone(v0,v1,v2,v3));}
  // Centripetal (alpha 0.5) Catmull-Rom; missing neighbours are reflected phantoms. Knots are local (k1=0).
  double[] P(CameraKey k)=>[k.X,k.Y,k.Z];var q1=P(a);var q2=P(b);
  double[] q0=prev?P(p0):[2*q1[0]-q2[0],2*q1[1]-q2[1],2*q1[2]-q2[2]],q3=next?P(p3):[2*q2[0]-q1[0],2*q2[1]-q1[1],2*q2[2]-q1[2]];
  static double Knot(double[] u,double[] v)=>Math.Max(Math.Sqrt(Math.Sqrt((v[0]-u[0])*(v[0]-u[0])+(v[1]-u[1])*(v[1]-u[1])+(v[2]-u[2])*(v[2]-u[2]))),1e-4);
  var k1=0d;var k2=Knot(q1,q2);var k0=-Knot(q0,q1);var k3=k2+Knot(q2,q3);
  // Monotone C1 time -> curve-parameter map, so speed does not jump at keys (plain secant at run ends).
  var tau=Pchip(t0,t1,t2,t3,k0,k1,k2,k3,prev,next,t,false);var u=Math.Clamp(tau/k2,0,1);
  double u2=u*u,u3=u2*u,h00=2*u3-3*u2+1,h10=u3-2*u2+u,h01=-2*u3+3*u2,h11=u3-u2;
  var linear=(t-t1)/(t2-t1);var position=new double[3];
  for(var c=0;c<3;c++)
  {
   var m1=(q1[c]-q0[c])/(k1-k0)-(q2[c]-q0[c])/(k2-k0)+(q2[c]-q1[c])/(k2-k1);var m2=(q2[c]-q1[c])/(k2-k1)-(q3[c]-q1[c])/(k3-k1)+(q3[c]-q2[c])/(k3-k2);
   var value=h00*q1[c]+h10*(k2-k1)*m1+h01*q2[c]+h11*(k2-k1)*m2;
   position[c]=double.IsFinite(value)?Math.Clamp(value,-1_000_000,1_000_000):q1[c]+(q2[c]-q1[c])*linear;
  }
  return new(position[0],position[1],position[2],Angle(k=>k.Yaw),Math.Clamp(Monotone(p0.Pitch,a.Pitch,b.Pitch,p3.Pitch),-90,90),Angle(k=>k.Roll),Monotone(p0.Fov,a.Fov,b.Fov,p3.Fov));
 }
 // Monotone cubic (PCHIP, Fritsch-Carlson with Butland's end/slope rule) derivatives on segment v1..v2, clamped to the segment range.
 static double Pchip(double t0,double t1,double t2,double t3,double v0,double v1,double v2,double v3,bool prev,bool next,double t,bool shapedEnds)
 {
  static double Interior(double hl,double hr,double sl,double sr){if(sl==0||sr==0||(sl>0)!=(sr>0))return 0;double w1=2*hr+hl,w2=hr+2*hl;return (w1+w2)/(w1/sl+w2/sr);}
  static double End(double h,double hn,double s,double sn){var d=((2*h+hn)*s-h*sn)/(h+hn);if(s==0||(d>0)!=(s>0))return 0;if((s>0)!=(sn>0)&&Math.Abs(d)>Math.Abs(3*s))return 3*s;return d;}
  double h1=t2-t1,s1=(v2-v1)/h1,h0=t1-t0,h2=t3-t2,s0=prev?(v1-v0)/h0:0,s2=next?(v3-v2)/h2:0;
  var d1=prev?Interior(h0,h1,s0,s1):next&&shapedEnds?End(h1,h2,s1,s2):s1;var d2=next?Interior(h1,h2,s1,s2):prev&&shapedEnds?End(h1,h0,s1,s0):s1;
  var u=(t-t1)/h1;double u2=u*u,u3=u2*u;var value=(2*u3-3*u2+1)*v1+(u3-2*u2+u)*h1*d1+(-2*u3+3*u2)*v2+(u3-u2)*h1*d2;
  return double.IsFinite(value)?Math.Clamp(value,Math.Min(v1,v2),Math.Max(v1,v2)):v1+(v2-v1)*u;
 }
}
