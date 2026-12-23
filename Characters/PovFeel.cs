using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// VALORANT's shop categories plus Melee and Ability (an equipped ability's first-person hands).
public enum WeaponClass{Sidearm,Smg,Shotgun,Rifle,Sniper,Heavy,Melee,Ability}

// A rigid (or mirrored rigid) transform of viewmodel space (centimetres, x forward, y left, z up): p' = Cx*p.x + Cy*p.y + Cz*p.z + T.
// The columns are orthonormal, so normals transform by the same linear part and the inverse is the transpose.
public readonly record struct VmTransform(Vector3D Cx,Vector3D Cy,Vector3D Cz,Vector3D T)
{
 public static readonly VmTransform Identity=new(new(1,0,0),new(0,1,0),new(0,0,1),new(0,0,0));
 public static readonly VmTransform Mirror=new(new(1,0,0),new(0,-1,0),new(0,0,1),new(0,0,0));
 public bool IsIdentity=>this==Identity;
 public double Determinant=>Vector3D.DotProduct(Cx,Vector3D.CrossProduct(Cy,Cz));
 public bool Mirrored=>Determinant<0;
 public Point3D Apply(Point3D p)=>new(Cx.X*p.X+Cy.X*p.Y+Cz.X*p.Z+T.X,Cx.Y*p.X+Cy.Y*p.Y+Cz.Y*p.Z+T.Y,Cx.Z*p.X+Cy.Z*p.Y+Cz.Z*p.Z+T.Z);
 public Vector3D Apply(Vector3D v)=>Cx*v.X+Cy*v.Y+Cz*v.Z;
 // Transpose of the linear part: the inverse direction map (orthonormal columns).
 public Vector3D Back(Vector3D v)=>new(Vector3D.DotProduct(Cx,v),Vector3D.DotProduct(Cy,v),Vector3D.DotProduct(Cz,v));
 public VmTransform Inverse()=>new(Back(new(1,0,0)),Back(new(0,1,0)),Back(new(0,0,1)),-Back(T));
 public Point3D Unapply(Point3D p)=>(Point3D)Back(new Vector3D(p.X-T.X,p.Y-T.Y,p.Z-T.Z));
 // a∘b: b first.
 public static VmTransform Compose(VmTransform a,VmTransform b)=>new(a.Apply(b.Cx),a.Apply(b.Cy),a.Apply(b.Cz),(Vector3D)a.Apply((Point3D)b.T));
 public static VmTransform Translate(Vector3D t)=>Identity with{T=t};
 // Rotation in viewmodel space: roll right about +x, then muzzle up, then muzzle left (degrees).
 public static VmTransform Rotation(double yawLeft,double pitchUp,double rollRight)
 {
  static (double C,double S) Cs(double d){var r=d*Math.PI/180;return(Math.Cos(r),Math.Sin(r));}
  var (cy,sy)=Cs(yawLeft);var (cp,sp)=Cs(-pitchUp);var (cr,sr)=Cs(rollRight);
  Vector3D Rot(Vector3D v){var y1=v.Y*cr-v.Z*sr;var z1=v.Y*sr+v.Z*cr;var x2=v.X*cp+z1*sp;var z2=-v.X*sp+z1*cp;return new(x2*cy-y1*sy,x2*sy+y1*cy,z2);}
  return new(Rot(new(1,0,0)),Rot(new(0,1,0)),Rot(new(0,0,1)),new(0,0,0));
 }
 // Rotation r about the hinge h, then translation t.
 public static VmTransform About(Point3D h,VmTransform r,Vector3D t)=>r with{T=(Vector3D)h-r.Apply((Vector3D)h)+t};
 // WPF row-vector matrix (p' = p * M): the rows are the images of x, y, z and the offset row is T.
 public Matrix3D Matrix=>new(Cx.X,Cx.Y,Cx.Z,0,Cy.X,Cy.Y,Cy.Z,0,Cz.X,Cz.Y,Cz.Z,0,T.X,T.Y,T.Z,1);
}

// The per-frame result attached to a presented Player camera frame (null when POV feel is at its defaults): the authored viewmodel transform,
// the independent weapon FOV before camera-lens scaling (null = native), the reconstructed-kick scale, the class whose pivot applies and the shown pivot (viewport marker).
public sealed record PovFeelFrame(VmTransform Viewmodel,double? ViewmodelFov,double ViewmodelKick,WeaponClass Class,Point3D Pivot);

// The authored viewmodel transform travels with the sampled model: a frozen wrapper group whose Transform is the feel transform, registered
// so identity lookups on the drawn model (muzzle sockets, arm bones) resolve the native model and map their result through the transform.
// One wrapper per (native model, transform), so redrawing the same frame reuses the renderer's mesh cache.
internal static class PovFeelModels
{
 sealed record Wrapped(Model3D Inner,VmTransform T);
 sealed class Last{public VmTransform T;public Model3DGroup? Wrapper;}
 static readonly ConditionalWeakTable<Model3D,Wrapped> wrappers=new();static readonly ConditionalWeakTable<Model3D,Last> last=new();static readonly object gate=new();
 internal static Model3DGroup Wrap(Model3D inner,VmTransform t)
 {
  lock(gate)
  {
   var l=last.GetOrCreateValue(inner);if(l.Wrapper is not null&&l.T==t)return l.Wrapper;
   var g=new Model3DGroup{Transform=new MatrixTransform3D(t.Matrix)};g.Children.Add(inner);g.Freeze();wrappers.AddOrUpdate(g,new(inner,t));l.T=t;l.Wrapper=g;return g;
  }
 }
 // The model a renderer draws for this frame: the native model, or its wrapper when the frame carries a non-identity feel transform.
 internal static Model3D? For(ReplayFrame frame,Model3D? model)=>model is not null&&frame.Feel is {Viewmodel:{IsIdentity:false} t}?Wrap(model,t):model;
 internal static Model3DGroup? For(ReplayFrame frame,Model3DGroup? model)=>model is not null&&frame.Feel is {Viewmodel:{IsIdentity:false} t}?Wrap(model,t):model;
 internal static bool TryUnwrap(Model3D model,out Model3D inner,out VmTransform t)
 {lock(gate){if(wrappers.TryGetValue(model,out var w)){inner=w.Inner;t=w.T;return true;}}inner=model;t=VmTransform.Identity;return false;}
 // A mirrored wrapper reverses triangle winding: the rasterizer flips each triangle's index order so back-face culling stays correct.
 internal static bool Mirrored(Model3D? model)=>model is not null&&TryUnwrap(model,out _,out var t)&&t.Mirrored;
 // A UE camera-space frame (x forward, y right, z up; rows = axes, offset row = origin) mapped through a viewmodel-space (y left) transform.
 internal static Matrix3D MapUe(Matrix3D m,VmTransform t)
 {
  Vector3D Axis(double x,double y,double z){var v=t.Apply(new Vector3D(x,-y,z));return new(v.X,-v.Y,v.Z);}
  var ax=Axis(m.M11,m.M12,m.M13);var ay=Axis(m.M21,m.M22,m.M23);var az=Axis(m.M31,m.M32,m.M33);var o=t.Apply(new Point3D(m.OffsetX,-m.OffsetY,m.OffsetZ));
  return new(ax.X,ax.Y,ax.Z,0,ay.X,ay.Y,ay.Z,0,az.X,az.Y,az.Z,0,o.X,-o.Y,o.Z,1);
 }
}

// POV feel settings: one flat table of named scalars (so a future key track can interpolate them, Lerp below; none drives them yet), each with a range and a
// native default. Stored in the project as the non-default entries only; a project that never touched them has no field at all.
internal sealed class PovFeelSettings:IEquatable<PovFeelSettings>
{
 internal sealed record Parameter(string Name,double Min,double Max,double Default,bool Stepped=false);
 internal static readonly WeaponClass[] Classes=Enum.GetValues<WeaponClass>();
 internal const int HAmount=0,HFrequency=1,HRotation=2,HSeed=3,HWeaponFollows=4,RView=5,RViewmodel=6,RExtra=7,RShare=8,RRecovery=9,
  WAmount=10,WSway=11,WTilt=12,WCadence=13,WSync=14,LAmount=15,LSway=16,LTilt=17,LResponse=18,LInertia=19,VFov=20,VHand=21,VOffsets=22;
 internal static readonly Parameter[] Parameters=Build();
 static Parameter[] Build()
 {
  var list=new List<Parameter>{new("Handheld.Amount",0,2,0),new("Handheld.Frequency",.05,3,.5),new("Handheld.Rotation",0,1,.75),new("Handheld.Seed",0,99,0,true),new("Handheld.WeaponFollows",0,1,1,true),
   new("Recoil.ViewKick",0,2,1),new("Recoil.ViewmodelKick",0,2,1),new("Recoil.ExtraKick",0,2,0),new("Recoil.CameraShare",0,1,.25),new("Recoil.Recovery",.25,4,1),
   new("Bob.Walk.Amount",0,2,0),new("Bob.Walk.Sway",0,2,1),new("Bob.Walk.Tilt",0,2,1),new("Bob.Walk.Cadence",.5,2,1),new("Bob.Walk.StepSync",0,1,1),
   new("Bob.Look.Amount",0,2,0),new("Bob.Look.Sway",0,2,1),new("Bob.Look.Tilt",0,2,1),new("Bob.Look.Response",1,10,4),new("Bob.Look.Inertia",0,1,.4),
   new("Viewmodel.Fov",40,120,NativeViewmodelFov),new("Viewmodel.Hand",0,1,0,true)};
  foreach(var c in Classes)foreach(var axis in new[]{"Forward","Right","Up"})list.Add(new($"Viewmodel.{c}.{axis}",-30,30,0));
  list.Add(new("Enabled",0,1,1,true));
  return list.ToArray();
 }
 internal const double NativeViewmodelFov=70;internal const int Enable=VOffsets+24;
 static readonly Dictionary<string,int> index=Parameters.Select((p,i)=>(p.Name,i)).ToDictionary(x=>x.Name,x=>x.i,StringComparer.Ordinal);
 readonly double[] values;
 PovFeelSettings(double[] v){values=v;}
 internal static readonly PovFeelSettings Default=new(Parameters.Select(p=>p.Default).ToArray());
 internal double this[int i]=>values[i];
 internal double this[string name]=>values[Index(name)];
 internal static int Index(string name)=>index.TryGetValue(name,out var i)?i:throw new InvalidDataException("Unknown POV feel setting: "+name);
 internal static int OffsetIndex(WeaponClass c,int axis)=>VOffsets+(int)c*3+axis;
 internal PovFeelSettings With(int i,double value){var p=Parameters[i];Check(p,value);if(values[i]==value)return this;var v=(double[])values.Clone();v[i]=value;return new(v);}
 internal PovFeelSettings With(string name,double value)=>With(Index(name),value);
 internal PovFeelSettings ResetClass(WeaponClass c){var r=this;for(var a=0;a<3;a++)r=r.With(OffsetIndex(c,a),0);return r;}
 internal PovFeelSettings ResetRange(int first,int last){var v=(double[])values.Clone();for(var i=first;i<=last;i++)v[i]=Parameters[i].Default;return new(v);}
 static void Check(Parameter p,double v){if(!double.IsFinite(v)||v<p.Min||v>p.Max||p.Stepped&&v!=Math.Round(v))throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture,$"POV feel setting {p.Name} is out of range ({p.Min} to {p.Max}{(p.Stepped?", whole steps":"")})."));}
 internal bool IsDefault=>Equals(Default);
 public bool Equals(PovFeelSettings? other)=>other is not null&&values.AsSpan().SequenceEqual(other.values);
 public override bool Equals(object? obj)=>Equals(obj as PovFeelSettings);
 public override int GetHashCode(){var h=new HashCode();foreach(var v in values)h.Add(v);return h.ToHashCode();}
 // Interpolation for a future key track (not called by the studio yet): linear on every scalar, stepped settings (seed, weapon follows,
 // hand, enabled) switch at the midpoint.
 internal static PovFeelSettings Lerp(PovFeelSettings a,PovFeelSettings b,double t){t=Math.Clamp(t,0,1);var v=new double[a.values.Length];for(var i=0;i<v.Length;i++)v[i]=Parameters[i].Stepped?(t<.5?a.values[i]:b.values[i]):a.values[i]+(b.values[i]-a.values[i])*t;return new(v);}
 internal SortedDictionary<string,double>? ToStored(){var d=new SortedDictionary<string,double>(StringComparer.Ordinal);for(var i=0;i<values.Length;i++)if(values[i]!=Parameters[i].Default)d[Parameters[i].Name]=values[i];return d.Count==0?null:d;}
 internal static PovFeelSettings FromStored(IReadOnlyDictionary<string,double>? stored)
 {
  if(stored is null)return Default;var v=Parameters.Select(p=>p.Default).ToArray();
  foreach(var (name,value) in stored){var i=Index(name);Check(Parameters[i],value);v[i]=value;}return new(v);
 }
 internal static void Validate(IReadOnlyDictionary<string,double>? stored)=>FromStored(stored);
 // ---- typed views
 internal double HandheldAmount=>values[HAmount];internal double HandheldFrequency=>values[HFrequency];internal double HandheldRotation=>values[HRotation];internal int HandheldSeed=>(int)values[HSeed];internal bool WeaponFollows=>values[HWeaponFollows]>=.5;
 internal double ViewKick=>values[RView];internal double ViewmodelKick=>values[RViewmodel];internal double ExtraKick=>values[RExtra];internal double CameraShare=>values[RShare];internal double Recovery=>values[RRecovery];
 internal double WalkAmount=>values[WAmount];internal double WalkSway=>values[WSway];internal double WalkTilt=>values[WTilt];internal double Cadence=>values[WCadence];internal double StepSync=>values[WSync];
 internal double LookAmount=>values[LAmount];internal double LookSway=>values[LSway];internal double LookTilt=>values[LTilt];internal double LookResponseHz=>values[LResponse];internal double LookInertia=>values[LInertia];
 internal double WeaponFov=>values[VFov];internal bool LeftHanded=>values[VHand]>=.5;
 internal Vector3D Offset(WeaponClass c)=>new(values[OffsetIndex(c,0)],values[OffsetIndex(c,1)],values[OffsetIndex(c,2)]);
 internal bool HasOffset(WeaponClass c)=>Offset(c)!=new Vector3D();
 // Enabled is the bypass (rebindable toggle): off shows the native look while keeping every other setting.
 internal bool Enabled=>values[Enable]>=.5;
 internal bool Active=>Enabled&&!IsDefault;
}

// POV feel (Player camera Properties: Motion / Weapon / Viewmodel). Authored presentation layered on top of the recorded POV and the
// native first-person animation; every default is the native look and nothing is written back as recorded data. Stateless and seekable:
// a frame's feel depends only on (player, time, settings) and the recorded data, so scrubbing, playback, stills and exports agree.
// Inputs: handheld = closed-form gradient noise of replay time; recoil = the recorded shots (a scale of the studio's reconstructed kick:
// native kick parameters on the recorded shots, timing inferred; plus an optional authored kick); walk bob = speed of the recorded root travel
// on PovMotion's reconstructed (inferred) stride phase (assumed 300 cm stride; the clock the native run clips play on); look sway = recorded
// view-angle velocity through a damped spring, evaluated exactly (closed form) over the recorded view span (Smooth View's spans,
// which reset at deaths, round starts, coverage cuts, teleports and view snaps).
internal sealed class PovFeel
{
 internal const double RunSpeedCmS=675,LagLimitDeg=10,FreeStrideHz=1.8;
 internal const string Note="POV feel is authored presentation on top of the recorded POV and the native first-person animation: handheld camera noise, scaled reconstructed kick, optional authored kick, walk bob from recorded speed on the reconstructed (inferred) stride phase, look sway from recorded view-angle velocity, weapon FOV, handedness mirror and per-class pivot offsets.";
 readonly MatchData match;readonly SmoothView spans;PovMotion? motion;readonly object gate=new();
 internal PovFeel(MatchData match,SmoothView spans){this.match=match;this.spans=spans;}
 PovMotion Motion(){lock(gate)return motion??=new PovMotion(match);}
 // ---- classes and hinges
 internal static WeaponClass ClassOf(ReplayFrame f)=>GeneralPovWeapon.AbilitySelector?.Invoke(f) is not null?WeaponClass.Ability:ClassOf(GeneralPovWeapon.EquipmentCode(f.Equipment)??f.Equipment);
 internal static WeaponClass ClassOf(string? code)=>code switch
 {
  "BasePistol" or "Compact" or "Luger" or "Revolver" or "Slim" or "AutoPistol"=>WeaponClass.Sidearm,"MP5" or "Vector"=>WeaponClass.Smg,"AutoShotgun" or "PumpShotgun"=>WeaponClass.Shotgun,
  "AK" or "Carbine" or "Burst" or "BattleRifle" or "DMR"=>WeaponClass.Rifle,"Boltsniper" or "Leversniper" or "DoubleSniper"=>WeaponClass.Sniper,"LMG" or "HMG"=>WeaponClass.Heavy,"Melee"=>WeaponClass.Melee,
  _=>code is null?WeaponClass.Ability:code.Contains("Shotgun",StringComparison.OrdinalIgnoreCase)?WeaponClass.Shotgun:code.Contains("Sniper",StringComparison.OrdinalIgnoreCase)?WeaponClass.Sniper:code.Contains("Pistol",StringComparison.OrdinalIgnoreCase)?WeaponClass.Sidearm:code.Contains("Rifle",StringComparison.OrdinalIgnoreCase)?WeaponClass.Rifle:WeaponClass.Ability
 };
 internal static string Label(WeaponClass c)=>c switch{WeaponClass.Smg=>"SMG",_=>c.ToString()};
 // Hinge of the authored rotations (viewmodel cm): the median right-hand weapon grip (R_WeaponPoint) of the native rigs in idle, unfired,
 // unscoped frames of this recording, rounded to 0.5 cm (--verify-pov-feel re-measures it). The recording has no shotgun frames, so Shotgun
 // uses the Rifle grip (inferred); Heavy rests on one measured frame. Sidearms, knives and ability hands are held out at arm's length.
 // Every ability is held differently, so the measured ones have their own point; the others use the ability median (inferred for them).
 internal static Point3D Hinge(WeaponClass c)=>c switch
 {
  WeaponClass.Sidearm=>new(54.5,-17.5,-15.5),WeaponClass.Smg=>new(35,-13,-20.5),WeaponClass.Shotgun=>new(27,-13.5,-19),WeaponClass.Rifle=>new(27,-13.5,-19),WeaponClass.Sniper=>new(24,-14.5,-18.5),
  WeaponClass.Heavy=>new(24.5,-8,-17.5),WeaponClass.Melee=>new(58,-23.5,-21),_=>new(36.5,-20,-12.5)
 };
 static readonly (string Equipment,Point3D Grip)[] abilityHinges=[("Ability_Hunter_Q_RevealBolt_Signature",new(36.5,-20,-12.5)),("Ability_Aggrobot_X_RollyExplosion",new(71,-27.5,-13.5)),("Ability_X_Sequoia_ArenaLineCapture",new(50.5,-18.5,-13.5)),
  ("Ability_Wushu_X_Dagger_Production",new(50.5,-17,-15)),("Ability_Smonk_E_MapTargetSmokeV2",new(58,-29.5,-20.5)),("Ability_E_Aggrobot_DiscTurret",new(68.5,-21.5,-3)),("Ability_Iris_E_MT_Smoke_Production",new(17,0,-35))];
 internal static Point3D Hinge(ReplayFrame f)=>Hinge(ClassOf(f),f.Equipment);
 internal static Point3D Hinge(WeaponClass c,string? equipment)
 {
  if(c==WeaponClass.Ability&&equipment is not null)foreach(var (name,grip) in abilityHinges)if(equipment.StartsWith(name,StringComparison.Ordinal))return grip;
  return Hinge(c);
 }
 // Authored extra-kick strength per class (Melee and abilities never fire a recorded gun shot).
 static double KickScale(WeaponClass c)=>c switch{WeaponClass.Sidearm=>.75,WeaponClass.Smg=>.55,WeaponClass.Shotgun=>1.5,WeaponClass.Sniper=>1.8,WeaponClass.Heavy=>.9,WeaponClass.Melee or WeaponClass.Ability=>0,_=>1};
 // ---- closed-form noise (1D gradient noise, quintic fade, C2), deterministic for a seed
 internal static double Hash(long i,int seed)
 {unchecked{var x=(ulong)i*0x9E3779B97F4A7C15UL^(ulong)(uint)seed*0xC2B2AE3D27D4EB4FUL;x^=x>>30;x*=0xBF58476D1CE4E5B9UL;x^=x>>27;x*=0x94D049BB133111EBUL;x^=x>>31;return(x>>11)*(2.0/(1UL<<53))-1;}}
 internal static double Gradient(double x,int seed){var i=(long)Math.Floor(x);var f=x-i;var u=f*f*f*(f*(f*6-15)+10);var a=Hash(i,seed)*f;var b=Hash(i+1,seed)*(f-1);return 2*(a+(b-a)*u);}
 // Three octaves at f, 2.17f, 4.73f: drift, sway and tremble of a held camera. About unit RMS-scale.
 internal static double Handheld(double seconds,double hz,int seed)=>(Gradient(seconds*hz,seed)+.42*Gradient(seconds*hz*2.17+17.3,seed+101)+.17*Gradient(seconds*hz*4.73+41.9,seed+211))/1.1;
 // ---- look sway: exact response of the lag e = aim - weapon of a damped spring (weapon'' = w0^2 (aim - weapon) - 2 z w0 weapon') to
 // the recorded aim, which is piecewise linear between recorded samples. e(t) = sum_i v_i * integral of K over segment i, K = G' + 2zw0 G,
 // G(t) = exp(-z w0 t) sin(wd t)/wd; integral of K from a to b = G(b) - G(a) + (2z/w0)(K(a) - K(b)). Rest before the span starts.
 internal readonly record struct Spring(double W0,double Zeta)
 {
  double S=>Zeta*W0;double Wd=>W0*Math.Sqrt(1-Zeta*Zeta);
  internal double G(double t)=>Math.Exp(-S*t)*Math.Sin(Wd*t)/Wd;
  internal double K(double t)=>Math.Exp(-S*t)*(Math.Cos(Wd*t)+S/Wd*Math.Sin(Wd*t));
  internal double Integral(double a,double b)=>G(b)-G(a)+2*Zeta/W0*(K(a)-K(b));
  // exp(-18) truncation: the neglected tail is below 1e-6 degrees for any recorded turn rate
  internal double Window=>18/S;
 }
 internal static Spring LookSpring(double responseHz,double inertia)=>new(2*Math.PI*Math.Clamp(responseHz,.5,20),Math.Clamp(.95-.8*Math.Clamp(inertia,0,1),.1,.95));
 internal static double Lag(SmoothView.Span s,double[] angle,double tMs,Spring k)=>Lag(s.T,angle,tMs,k);
 internal static double Lag(long[] times,double[] angle,double tMs,Spring k)
 {
  if(times.Length<2||tMs<=times[0])return 0;var t=Math.Min(tMs,(double)times[^1]);var from=t-k.Window*1000;var lo=0;var hi=times.Length-1;
  while(hi-lo>1){var mid=(lo+hi)>>1;if(times[mid]<=from)lo=mid;else hi=mid;}
  double e=0;
  for(var i=lo;i+1<times.Length&&times[i]<t;i++)
  {
   var a=times[i];var b=times[i+1];if(b<=a)continue;var v=(angle[i+1]-angle[i])/((b-a)/1000d);if(v==0)continue;
   var tauLo=(t-Math.Min(b,t))/1000d;var tauHi=(t-a)/1000d;if(tauLo>=k.Window)continue;e+=v*k.Integral(tauLo,Math.Min(tauHi,k.Window));
  }
  return e;
 }
 internal static double SoftLag(double e)=>LagLimitDeg*Math.Tanh(e/LagLimitDeg);
 // ---- authored kick: one damped impulse per recorded shot of the current weapon class, bounded stacking.
 internal static double KickResponse(double age,double recovery){var w0=2*Math.PI*7*recovery;const double z=.42;var s=z*w0;var wd=w0*Math.Sqrt(1-z*z);if(age<=0||age*s>9)return 0;var peak=Math.Atan(wd/s)/wd;return Math.Exp(-s*age)*Math.Sin(wd*age)/(Math.Exp(-s*peak)*Math.Sin(wd*peak));}
 internal readonly record struct Components(WeaponClass Class,double Ads,double HhYaw,double HhPitch,double HhRoll,double HhForward,double HhRight,double HhUp,
  int KickShots,double KickBack,double KickPitch,double KickYaw,double KickRoll,double KickCameraPitch,double KickCameraRoll,
  double BobEnvelope,double BobPhase,double SpeedCmS,double StridePhase,double LagYaw,double LagPitch,VmTransform Intrinsic,VmTransform Extrinsic,double NativeViewmodelFov,double? ViewmodelFov,Point3D Pivot);
 internal Components Evaluate(ReplayFrame f,int player,PovFeelSettings s)
 {
  var c=ClassOf(f);var ads=Math.Clamp(f.ActorView?.Ads??GeneralPovWeapon.AdsSelector?.Invoke(f)??0,0,1);var seconds=f.TimeMs/1000d;
  // handheld (camera)
  double hy=0,hp=0,hr=0,hf=0,hri=0,hu=0;
  if(s.HandheldAmount>0)
  {
   var rot=s.HandheldAmount*s.HandheldRotation/.75;var pos=s.HandheldAmount*(1-s.HandheldRotation)/.25;var seed=s.HandheldSeed*1009;var hz=s.HandheldFrequency;
   hp=rot*.55*Handheld(seconds,hz,seed+1);hy=rot*.75*Handheld(seconds,hz,seed+2);hr=rot*.40*Handheld(seconds,hz,seed+3);
   hf=pos*.30*Handheld(seconds,hz,seed+4);hri=pos*1.0*Handheld(seconds,hz,seed+5);hu=pos*.80*Handheld(seconds,hz,seed+6);
  }
  // authored kick from recorded or captured-actor shots
  double back=0,kp=0,ky=0,kr=0;var shots=0;
  var strength=s.ExtraKick*KickScale(c);
  if(strength>0&&GeneralPovWeapon.EquipmentCode(f.Equipment) is { } code)
  {
   var horizon=(long)Math.Ceiling(9/(2*Math.PI*7*s.Recovery*.42)*1000);
   if(f.ActorView is {RecentShots:{Length:>0} actorShots})
   {
    var seedBase=actorShots.Length>0?Math.Abs(f.ActorView.Id.GetHashCode())%97:0;
    for(var i=0;i<actorShots.Length;i++)
    {
     var shotMs=actorShots[i];if(shotMs>f.TimeMs||shotMs<f.TimeMs-horizon)continue;
     var h=KickResponse((f.TimeMs-shotMs)/1000d,s.Recovery);if(h==0)continue;shots++;
     var roll=Hash(shotMs,seedBase*7+13)>=0?1:-1;var lean=Gradient(shotMs/600d,seedBase*31+5)>=0?1:-1;
     back+=h;kp+=h;ky+=h*lean;kr+=h*roll;
    }
    static double Cap(double x)=>2.5*Math.Tanh(x/2.5);back=strength*1.4*Cap(back);kp=strength*2.0*Cap(kp);ky=strength*.5*Cap(ky);kr=strength*2.4*Cap(kr);
   }
   else if(player>=0&&match.Sample(player,f.TimeMs) is{Alive:true})
   {
    var list=ShotEvents.LoadBundled().ForPlayer(player);
    var lo=0;var hi=list.Count;while(lo<hi){var mid=(lo+hi)>>1;if(list[mid].TimeMs<f.TimeMs-horizon)lo=mid+1;else hi=mid;}
    for(var i=lo;i<list.Count&&list[i].TimeMs<=f.TimeMs;i++)
    {
     var shot=list[i];if(GeneralPovWeapon.EquipmentCode(shot.Weapon)!=code)continue;var h=KickResponse((f.TimeMs-shot.TimeMs)/1000d,s.Recovery);if(h==0)continue;shots++;
     var roll=Hash(shot.TimeMs,player*7+13)>=0?1:-1;var lean=Gradient(shot.TimeMs/600d,player*31+5)>=0?1:-1;
     back+=h;kp+=h;ky+=h*lean;kr+=h*roll;
    }
    static double Cap(double x)=>2.5*Math.Tanh(x/2.5);back=strength*1.4*Cap(back);kp=strength*2.0*Cap(kp);ky=strength*.5*Cap(ky);kr=strength*2.4*Cap(kr);
   }
  }
  // walk bob (recorded or captured-actor speed/stride phase) and look sway (recorded view-angle velocity)
  double env=0,phase=0,speed=0,stride=0,lagY=0,lagP=0;var keep=1-.85*ads;
  if(s.WalkAmount>0&&f.FirstPersonWeapon)
  {
   if(f.ActorView is { } actorView)
   {
    speed=actorView.Speed;stride=2*Math.PI*actorView.Cycle;var moving=actorView.MoveWeight;
    env=s.WalkAmount*moving*(.35+.65*Math.Min(1,speed/RunSpeedCmS))*(1-.3*actorView.Crouch)*keep;
    phase=s.Cadence*(s.StepSync*stride+(1-s.StepSync)*2*Math.PI*FreeStrideHz*seconds);
   }
   else if(player>=0)
   {
    var plan=Motion().Sample(player,f.TimeMs);speed=plan.SpeedCmPerSecond;stride=2*Math.PI*plan.Cycle;var moving=Math.Clamp(1-plan.IdleWeight,0,1);
    env=s.WalkAmount*moving*(.35+.65*Math.Min(1,speed/RunSpeedCmS))*(1-.3*plan.CrouchWeight)*keep;
    phase=s.Cadence*(s.StepSync*stride+(1-s.StepSync)*2*Math.PI*FreeStrideHz*seconds);
   }
  }
  if(s.LookAmount>0&&f.FirstPersonWeapon)
  {
   var k=LookSpring(s.LookResponseHz,s.LookInertia);
   if(f.ActorView is {Track:{Count:>1} track})
   {
    lagY=SoftLag(Lag(track.TimesMs,track.CameraYaw,f.TimeMs,k));
    lagP=SoftLag(Lag(track.TimesMs,track.CameraPitch,f.TimeMs,k));
   }
   else if(player>=0&&spans.Find(player,f.TimeMs) is { } span)
   {
    lagY=SoftLag(Lag(span,span.Yaw,f.TimeMs,k));
    lagP=SoftLag(Lag(span,span.Pitch,f.TimeMs,k));
   }
  }
  // intrinsic (weapon-space) transform: walk bob + authored kick about the class hinge, then the class pivot offset
  var hinge=Hinge(c,f.Equipment);var off=s.Offset(c);var offsetVm=new Vector3D(off.X,-off.Y,off.Z);
  double sinP=Math.Sin(phase),dip=(1-Math.Cos(2*phase))/2;
  var bobT=new Vector3D(-.15*dip*env*s.WalkSway,-.55*sinP*env*s.WalkSway,-.40*dip*env*s.WalkSway);
  var bobYaw=-.6*Math.Sin(phase-.5)*env*s.WalkTilt;var bobPitch=.5*Math.Sin(2*phase)*env*s.WalkTilt;var bobRoll=1.4*sinP*env*s.WalkTilt;
  var intrinsic=VmTransform.About(hinge,VmTransform.Rotation(bobYaw+ky,bobPitch+kp,bobRoll+kr),bobT+new Vector3D(-back,0,.1*kp)+offsetVm);
  // extrinsic (screen-space, after the handedness mirror): look sway about the mirrored hinge
  var la=s.LookAmount*keep;var shownHinge=s.LeftHanded?new Point3D(hinge.X+offsetVm.X,-(hinge.Y+offsetVm.Y),hinge.Z+offsetVm.Z):hinge+offsetVm;
  var extrinsic=la>0?VmTransform.About(shownHinge,VmTransform.Rotation(.30*lagY*la*s.LookTilt,-.30*lagP*la*s.LookTilt,.25*lagY*la*s.LookTilt),new Vector3D(0,.08*lagY*la*s.LookSway,-.08*lagP*la*s.LookSway)):VmTransform.Identity;
  var native=GeneralPovWeapon.NativeViewmodelFov(f);double? fov=s.WeaponFov==PovFeelSettings.NativeViewmodelFov?null:2*Math.Atan(Math.Tan(native*Math.PI/360)*Math.Tan(s.WeaponFov*Math.PI/360)/Math.Tan(PovFeelSettings.NativeViewmodelFov*Math.PI/360))*180/Math.PI;
  var share=s.CameraShare;
  return new(c,ads,hy,hp,hr,hf,hri,hu,shots,back,kp,ky,kr,share*kp*.5,share*kr*.4,env,phase,speed,stride,lagY,lagP,intrinsic,extrinsic,native,fov,shownHinge);
 }
 // The reconstructed camera kick (ForPresentation's pitch pop on the recorded shots) scaled, before Smooth View sees the presented frame.
 internal static ReplayFrame ScaleViewKick(ReplayFrame f,PovFeelSettings s)
 {
  if(s.ViewKick==1||f.Pov==PovKind.None||f.RecordedPovCamera is not { } r||f.Camera.Pitch==r.Pitch)return f;
  return f with{Camera=f.Camera with{Pitch=Math.Clamp(r.Pitch+(f.Camera.Pitch-r.Pitch)*s.ViewKick,-89.9,89.9)}};
 }
 // Camera feel (authored kick share, handheld) on the shown camera, and the viewmodel transform for every renderer.
 internal ReplayFrame Apply(ReplayFrame f,int player,PovFeelSettings s)=>Apply(f,player,s,out _);
 internal ReplayFrame Apply(ReplayFrame f,int player,PovFeelSettings s,out Components e)
 {
  e=default;if(!s.Active||f.Pov==PovKind.None)return f;e=Evaluate(f,player,s);var before=f.Camera;var cam=before;
  if(e.KickCameraPitch!=0||e.KickCameraRoll!=0)cam=cam with{Pitch=Math.Clamp(cam.Pitch+e.KickCameraPitch,-89.9,89.9),Roll=CameraMath.Wrap(cam.Roll+e.KickCameraRoll)};
  var held=cam;
  if(s.HandheldAmount>0)
  {
   var b=NativeStage.CameraBasis(held);var right=Vector3D.CrossProduct(b.Forward,b.Up);right.Normalize();var d=b.Forward*e.HhForward+right*e.HhRight+b.Up*e.HhUp;
   cam=cam with{X=cam.X+d.X,Y=cam.Y+d.Y,Z=cam.Z+d.Z,Yaw=CameraMath.Wrap(cam.Yaw+e.HhYaw),Pitch=Math.Clamp(cam.Pitch+e.HhPitch,-89.9,89.9),Roll=CameraMath.Wrap(cam.Roll+e.HhRoll)};
  }
  var vm=VmTransform.Compose(e.Extrinsic,s.LeftHanded?VmTransform.Compose(VmTransform.Mirror,e.Intrinsic):e.Intrinsic);
  // Weapon follows camera off: the weapon stays on the steady (unshaken) view, so it moves on screen with the world. The viewmodel has its
  // own lens, so yaw and pitch are scaled by the lens ratio (the world's screen motion, exact at the centre, first order elsewhere); roll and
  // position keep the weapon on the steady camera exactly (--verify-pov-feel measures both).
  if(!s.WeaponFollows&&cam!=held)
  {
   var k=Math.Tan(GeneralPovWeapon.CameraScaledViewmodelFov(f,e.ViewmodelFov??e.NativeViewmodelFov)*Math.PI/360)/Math.Tan(Math.Clamp(cam.Fov,1,175)*Math.PI/360);
   vm=VmTransform.Compose(Between(held,cam with{Yaw=CameraMath.Wrap(held.Yaw+e.HhYaw*k),Pitch=Math.Clamp(held.Pitch+e.HhPitch*k,-89.9,89.9)}),vm);
  }
  var feel=new PovFeelFrame(vm,e.ViewmodelFov,s.ViewmodelKick,e.Class,e.Pivot);
  var note=string.Create(CultureInfo.InvariantCulture,$"; POV feel (authored presentation{(s.HandheldAmount>0?$": handheld {s.HandheldAmount*100:0}% at {s.HandheldFrequency:0.##} Hz":"")}{(s.ViewKick!=1||s.ViewmodelKick!=1?$"; reconstructed kick view {s.ViewKick*100:0}%, viewmodel {s.ViewmodelKick*100:0}%":"")}{(e.KickShots>0?$"; authored kick on {e.KickShots} recorded shot(s)":"")}{(e.BobEnvelope>0?$"; walk bob from recorded speed {e.SpeedCmS:0} cm/s on the reconstructed stride":"")}{(s.LookAmount>0?$"; look sway from recorded view velocity":"")}{(e.ViewmodelFov is { } vf?$"; weapon FOV {vf:0.#}°":"")}{(s.LeftHanded?"; left-handed mirror":"")}{(s.HasOffset(e.Class)?$"; {Label(e.Class)} pivot offset":"")})");
  // AimCamera is Smooth View's: the crosshair stays at the screen centre like the in-game HUD unless Smooth View marks the recorded aim.
  return f with{Camera=cam,Feel=feel,MotionEvidence=f.MotionEvidence+note};
 }
 // Maps viewmodel coordinates of camera a into camera b (same world point): keeps the weapon on the camera a it was attached to.
 internal static VmTransform Between(CameraPose a,CameraPose b)
 {
  static (Vector3D F,Vector3D L,Vector3D U) Axes(CameraPose p){var x=NativeStage.CameraBasis(p);var r=Vector3D.CrossProduct(x.Forward,x.Up);r.Normalize();return(x.Forward,-r,x.Up);}
  var (fa,la,ua)=Axes(a);var (fb,lb,ub)=Axes(b);Vector3D In(Vector3D v)=>new(Vector3D.DotProduct(v,fb),Vector3D.DotProduct(v,lb),Vector3D.DotProduct(v,ub));
  return new(In(fa),In(la),In(ua),In(new(a.X-b.X,a.Y-b.Y,a.Z-b.Z)));
 }
}
