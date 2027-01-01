using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;
// --verify-pov-feel <new-dir> [cpu]: POV feel (Player view Motion / Weapon / Viewmodel).
// CPU: the settings table, storage and keyframe interpolation; the transform maths; the native look at the defaults (identical frames and
// models); determinism in any seek order; handheld noise and Weapon follows camera = off (steady-camera placement, screen motion against the
// world's), the look-sway spring (closed form against a numeric integration), walk bob on the reconstructed gait, the reconstructed-kick
// scales and the authored kick on recorded shots; proportional camera/weapon FOV and independent weapon adjustment, per-class pivot offsets and the mirror (sockets, bones, bounds);
// the per-class hinges measured on the decoded rigs.
// GPU (off-screen studio, sandboxed store and keybinds): controls, bypass key, scrub = render, native pixels unchanged at the defaults,
// deterministic exports, FOV independence against an independent first-person layer mask (with a bloom leakage control), class isolation in
// rendered pixels, a rendered follows-off frame, mirror correctness against a flipped native render (with a no-winding-fix control), raster
// and path-traced screenshots, render proofs and persistence.
static class PovFeelVerification
{
 static readonly CultureInfo Inv=CultureInfo.InvariantCulture;
 static IEnumerable<T> Find<T>(DependencyObject root)where T:DependencyObject{if(root is T t)yield return t;var n=VisualTreeHelper.GetChildrenCount(root);for(var i=0;i<n;i++)foreach(var c in Find<T>(VisualTreeHelper.GetChild(root,i)))yield return c;}
 static void SavePng(BitmapSource b,string file){var e=new PngBitmapEncoder();e.Frames.Add(BitmapFrame.Create(b));using var s=new FileStream(file,FileMode.CreateNew);e.Save(s);}
 static BitmapSource Bitmap(byte[] bgra,int w,int h){var b=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,bgra,w*4);b.Freeze();return b;}
 static bool Same(byte[] a,byte[] b,int i)=>a[i]==b[i]&&a[i+1]==b[i+1]&&a[i+2]==b[i+2];
 // Centroid (pixel units) and count of the pixels where a frame differs from its world-only frame: the drawn viewmodel layer.
 static (double X,double Y,int N) Layer(byte[] with,byte[] world,int w,int h){double sx=0,sy=0;var n=0;for(var y=0;y<h;y++)for(var x=0;x<w;x++){var i=(y*w+x)*4;if(Same(with,world,i))continue;sx+=x;sy+=y;n++;}return n==0?(double.NaN,double.NaN,0):(sx/n,sy/n,n);}
 static byte[] FlipX(byte[] p,int w,int h){var r=new byte[p.Length];for(var y=0;y<h;y++)for(var x=0;x<w;x++)System.Buffer.BlockCopy(p,(y*w+x)*4,r,(y*w+(w-1-x))*4,4);return r;}
 static double Mad(byte[] a,byte[] b){double s=0;var n=0;for(var i=0;i<a.Length;i+=4){s+=Math.Abs(a[i]-b[i])+Math.Abs(a[i+1]-b[i+1])+Math.Abs(a[i+2]-b[i+2]);n+=3;}return s/n;}
 static bool Lit(byte[] p,int i)=>p[i]+p[i+1]+p[i+2]>6;
 static (double IoU,double Mad,int Covered) Compare(byte[] a,byte[] b){int both=0,any=0;double s=0;var n=0;for(var i=0;i<a.Length;i+=4){var la=Lit(a,i);var lb=Lit(b,i);if(la&&lb)both++;if(la||lb){any++;s+=Math.Abs(a[i]-b[i])+Math.Abs(a[i+1]-b[i+1])+Math.Abs(a[i+2]-b[i+2]);n+=3;}}return(any==0?1:both/(double)any,n==0?0:s/n,any);}
 static double Median(IEnumerable<double> v){var a=v.Order().ToArray();return a.Length==0?double.NaN:a.Length%2==1?a[a.Length/2]:(a[a.Length/2-1]+a[a.Length/2])/2;}
 static SmoothView.Span Synth(Func<double,double> yaw,long a,long b,int step)
 {
  var t=new List<long>();for(var x=a;x<b;x+=step)t.Add(x);t.Add(b);var n=t.Count;var s=new SmoothView.Span{Start=a,End=b,T=t.ToArray(),X=new double[n],Y=new double[n],Z=new double[n],Yaw=new double[n],Pitch=new double[n],StartReason="synthetic",EndReason="synthetic"};
  for(var i=0;i<n;i++)s.Yaw[i]=yaw(t[i]/1000d);return s;
 }
 // Numeric reference for the look-sway spring: classic RK4 of weapon'' = w0^2 (aim - weapon) - 2 z w0 weapon' at 0.1 ms steps aligned with
 // the 8 ms aim samples (the piecewise-linear aim is smooth inside each step), starting at rest on the span's first sample.
 static double NumericLag(SmoothView.Span s,double tMs,PovFeel.Spring k)
 {
  const double h=1e-4;double w=s.Yaw[0],v=0;var n=(int)Math.Round((tMs-s.Start)/1000d/h);
  double Aim(double t)=>s.At(s.Yaw,s.Start+t*1000);(double,double) F(double t,double x,double y)=>(y,k.W0*k.W0*(Aim(t)-x)-2*k.Zeta*k.W0*y);
  for(var i=0;i<n;i++){var t=i*h;var (a1,b1)=F(t,w,v);var (a2,b2)=F(t+h/2,w+h/2*a1,v+h/2*b1);var (a3,b3)=F(t+h/2,w+h/2*a2,v+h/2*b2);var (a4,b4)=F(t+h,w+h*a3,v+h*b3);w+=h/6*(a1+2*a2+2*a3+a4);v+=h/6*(b1+2*b2+2*b3+b4);}
  return s.At(s.Yaw,tMs)-w;
 }
 // Weapon follows camera checks: a viewmodel point is placed in the world as the path tracer places it (pose + F x - R y + U z, cm, R = F x U);
 // screen positions are pixels from the centre of a 1280x720 frame (x right, y down), the world through the camera FOV, the viewmodel through
 // its own lens (GpuWorldRenderer.DrawViewmodel). None of these use PovFeel's maths.
 const double SW=1280,SH=720;
 static (Vector3D F,Vector3D R,Vector3D U) Axes(CameraPose c){var b=NativeStage.CameraBasis(c);var r=Vector3D.CrossProduct(b.Forward,b.Up);r.Normalize();return(b.Forward,r,b.Up);}
 static Point3D Place(CameraPose c,Point3D v){var (f,r,u)=Axes(c);return new Point3D(c.X,c.Y,c.Z)+f*v.X-r*v.Y+u*v.Z;}
 static Vector VmScreen(Point3D v,double fov){var t=Math.Tan(fov*Math.PI/360);return new(-v.Y/(v.X*t)*SW/2,-v.Z/(v.X*t*SH/SW)*SH/2);}
 static Vector WorldScreen(CameraPose c,Point3D q){var (f,r,u)=Axes(c);var d=q-new Point3D(c.X,c.Y,c.Z);var z=Vector3D.DotProduct(d,f);var t=Math.Tan(c.Fov*Math.PI/360);return new(Vector3D.DotProduct(d,r)/(z*t)*SW/2,-Vector3D.DotProduct(d,u)/(z*t*SH/SW)*SH/2);}
 // The world point the camera shows at screen position s (pixels from the centre), depth cm along the view axis.
 static Point3D Ray(CameraPose c,Vector s,double depth){var (f,r,u)=Axes(c);var t=Math.Tan(c.Fov*Math.PI/360);return new Point3D(c.X,c.Y,c.Z)+depth*(f+r*(s.X/(SW/2)*t)-u*(s.Y/(SH/2)*t*SH/SW));}
 internal static PovFeelSettings Showcase(PovFeelSettings s)=>s.With("Bob.Walk.Amount",2).With("Bob.Look.Amount",1.5).With("Bob.Look.Inertia",.6);
 public static async Task RunAsync(string root,bool cpuOnly=false)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("POV feel verification output must be new.");if(!cpuOnly&&!NativePlacement.Offscreen)throw new InvalidOperationException("Run with MVM_OFFSCREEN=1.");
  Directory.CreateDirectory(root);var checks=new List<string>();var stats=new Dictionary<string,object?>();var sw=System.Diagnostics.Stopwatch.StartNew();
  void Require(bool ok,string label){if(!ok)throw new InvalidOperationException("Failed: "+label);checks.Add(label);}
  void Write(bool passed,string? failure)=>File.WriteAllText(Path.Combine(root,"pov-feel-verification.json"),JsonSerializer.Serialize(new{Passed=passed,Failure=failure,Checks=checks,Stats=stats,Seconds=sw.Elapsed.TotalSeconds,
   Scope="POV feel is authored presentation layered on the recorded POV and the native first-person animation. Recorded inputs: shots, root travel (speed; the stride phase on it is PovMotion's reconstruction, inferred) and view-angle samples; the kick being scaled is the studio's reconstruction (native parameters on the recorded shots, timing inferred). Nothing here claims the game draws these effects; at the defaults every frame, model and pixel is the native one."},new JsonSerializerOptions{WriteIndented=true}));
  try
  {
   // ================= CPU =================
   var match=MatchData.LoadBundled();var clip=ReplayClip.Load(ReplayClip.DataDirectory);var sv=new SmoothView(match,clip);var feel=new PovFeel(match,sv);var rng=new Random(20261020);
   ReplayFrame Frame(int p,long t,double fov=103)=>GeneralPovWeapon.ForPresentation(clip.SeekPov(match,p,t,fov));
   var D=PovFeelSettings.Default;var P=PovFeelSettings.Parameters;
   // ---- settings table, storage, interpolation
   Require(P.Length==47&&P.Select(p=>p.Name).Distinct(StringComparer.Ordinal).Count()==P.Length&&P.All(p=>p.Min<p.Max&&p.Default>=p.Min&&p.Default<=p.Max)&&P.Count(p=>p.Name.StartsWith("Viewmodel.",StringComparison.Ordinal)&&p.Name.Count(c=>c=='.')==2)==24,$"{P.Length} named channels (24 class pivot axes), each with a range that holds its native default");
   Require(D.IsDefault&&!D.Active&&D.ToStored() is null&&PovFeelSettings.FromStored(null).Equals(D)&&D.Enabled,"The defaults are the native look: nothing stored, nothing active");
   var smooth=PovFeelSettings.NewProjectDefault;Require(!smooth.IsDefault&&smooth.Active&&smooth.ToStored() is {Count:2} smoothStored&&smoothStored.TryGetValue("Bob.Walk.Amount",out var smoothWalk)&&smoothWalk==.4&&smoothStored.TryGetValue("Bob.Look.Amount",out var smoothLook)&&smoothLook==.6&&PovFeelSettings.FromStored(smoothStored).Equals(smooth)&&smooth.With("Bob.Walk.Amount",0).With("Bob.Look.Amount",0).Equals(D),"New projects start with subtle native-like walk bob (40%) and look lag (60%); resetting both returns to the exact native pose");
   var all=D.With("Handheld.Amount",1.2).With("Handheld.Seed",7).With("Recoil.ViewKick",.5).With("Recoil.ViewmodelKick",1.6).With("Recoil.ExtraKick",1).With("Bob.Walk.Amount",1.5).With("Bob.Look.Amount",1.2).With("Viewmodel.Fov",88).With("Viewmodel.Hand",1).With("Viewmodel.Rifle.Forward",3).With("Viewmodel.Rifle.Up",-1.5).With("Viewmodel.Sidearm.Right",2);
   var stored=all.ToStored()!;var back=PovFeelSettings.FromStored(stored);
   Require(back.Equals(all)&&stored.Count==12&&stored.Keys.SequenceEqual(stored.Keys.Order(StringComparer.Ordinal)),"Only the 12 changed channels are stored, in ordinal order, and they read back exactly");
   int refused=0;foreach(var bad in new Dictionary<string,double>[]{new(){["Handheld.Amount"]=2.5},new(){["Viewmodel.Fov"]=double.NaN},new(){["Handheld.Seed"]=1.5},new(){["Bob.Walk.Speed"]=1},new(){["Viewmodel.Hand"]=-1}})try{PovFeelSettings.Validate(bad);}catch(InvalidDataException){refused++;}
   Require(refused==5,"Out-of-range, non-finite, fractional stepped and unknown channels are refused, not repaired");
   var a=D.With("Bob.Walk.Amount",.4).With("Viewmodel.Hand",0);var b=D.With("Bob.Walk.Amount",1.2).With("Viewmodel.Hand",1);
   Require(PovFeelSettings.Lerp(a,b,0).Equals(a)&&PovFeelSettings.Lerp(a,b,1).Equals(b)&&Math.Abs(PovFeelSettings.Lerp(a,b,.25).WalkAmount-.6)<1e-12&&!PovFeelSettings.Lerp(a,b,.49).LeftHanded&&PovFeelSettings.Lerp(a,b,.5).LeftHanded,"PovFeelSettings.Lerp interpolates every channel linearly, and the stepped ones (seed, hand, follow, enabled) switch at the midpoint (no key track calls it yet)");
   var cp=CineProject.CreateNew("Feel",ReplayClip.ExpectedReplaySha256,"demo.vrf",new DateTimeOffset(2026,10,20,0,0,0,TimeSpan.Zero));var plain=CineProjectStore.Serialize(cp);
   Require(!System.Text.Encoding.UTF8.GetString(plain).Contains("PovFeel",StringComparison.Ordinal)&&CineProjectStore.Parse(plain).PovFeel is null&&CineProjectStore.Serialize(CineProjectStore.Parse(plain)).SequenceEqual(plain),"A project that never used POV feel has no PovFeel field and re-serializes byte-identically");
   cp.PovFeel=stored;var reread=CineProjectStore.Parse(CineProjectStore.Serialize(cp)).PovFeel;Require(reread is not null&&PovFeelSettings.FromStored(reread).Equals(all),"POV feel channels round-trip through the project file");
   cp.PovFeel=new(){["Bob.Look.Response"]=40};var refusedProject=false;try{CineProjectStore.Validate(cp);}catch(InvalidDataException){refusedProject=true;}Require(refusedProject,"A project with an out-of-range POV feel channel is refused on load");
   // ---- transform maths
   double maxErr=0;
   for(var i=0;i<200;i++)
   {
    var r=VmTransform.About(new(rng.NextDouble()*40,rng.NextDouble()*20-10,rng.NextDouble()*20-10),VmTransform.Rotation(rng.NextDouble()*40-20,rng.NextDouble()*40-20,rng.NextDouble()*40-20),new(rng.NextDouble()*6-3,rng.NextDouble()*6-3,rng.NextDouble()*6-3));
    var m=i%2==0?r:VmTransform.Compose(VmTransform.Mirror,r);var p=new Point3D(rng.NextDouble()*50,rng.NextDouble()*30-15,rng.NextDouble()*30-15);
    maxErr=Math.Max(maxErr,(m.Matrix.Transform(p)-m.Apply(p)).Length);maxErr=Math.Max(maxErr,(m.Inverse().Apply(m.Apply(p))-p).Length);maxErr=Math.Max(maxErr,Math.Abs(Math.Abs(m.Determinant)-1));
    maxErr=Math.Max(maxErr,Math.Abs(Vector3D.DotProduct(m.Cx,m.Cy))+Math.Abs(Vector3D.DotProduct(m.Cy,m.Cz))+Math.Abs(Vector3D.DotProduct(m.Cx,m.Cz)));
    var ue=new Matrix3D(1,0,0,0,0,1,0,0,0,0,1,0,p.X,-p.Y,p.Z,1);var mapped=PovFeelModels.MapUe(ue,m);var expect=m.Apply(p);maxErr=Math.Max(maxErr,(new Point3D(mapped.OffsetX,-mapped.OffsetY,mapped.OffsetZ)-expect).Length);
   }
   var hinge=new Point3D(30,-8,-15);var about=VmTransform.About(hinge,VmTransform.Rotation(10,-5,20),new());
   Require(maxErr<1e-9&&(about.Apply(hinge)-hinge).Length<1e-12&&VmTransform.Mirror.Mirrored&&!VmTransform.Rotation(5,5,5).Mirrored&&VmTransform.Rotation(0,10,0).Apply(new Vector3D(1,0,0)).Z>0&&VmTransform.Rotation(10,0,0).Apply(new Vector3D(1,0,0)).Y>0&&VmTransform.Rotation(0,0,10).Apply(new Vector3D(0,0,1)).Y<0,
    $"Viewmodel transforms: rigid (or mirrored) and orthonormal, the WPF matrix and the UE-socket mapping agree with the maths ({maxErr:E1}), rotations fix their hinge; +pitch lifts the muzzle, +yaw turns it left, +roll tips the top right");
   // ---- classes
   var expectClass=new Dictionary<string,WeaponClass>{["BasePistol"]=WeaponClass.Sidearm,["Slim"]=WeaponClass.Sidearm,["AutoPistol"]=WeaponClass.Sidearm,["Luger"]=WeaponClass.Sidearm,["Revolver"]=WeaponClass.Sidearm,["Compact"]=WeaponClass.Sidearm,
    ["Vector"]=WeaponClass.Smg,["MP5"]=WeaponClass.Smg,["PumpShotgun"]=WeaponClass.Shotgun,["AutoShotgun"]=WeaponClass.Shotgun,["Burst"]=WeaponClass.Rifle,["AK"]=WeaponClass.Rifle,["Carbine"]=WeaponClass.Rifle,["BattleRifle"]=WeaponClass.Rifle,["DMR"]=WeaponClass.Rifle,
    ["Boltsniper"]=WeaponClass.Sniper,["Leversniper"]=WeaponClass.Sniper,["DoubleSniper"]=WeaponClass.Sniper,["LMG"]=WeaponClass.Heavy,["HMG"]=WeaponClass.Heavy,["Melee"]=WeaponClass.Melee};
   Require(expectClass.All(x=>PovFeel.ClassOf(x.Key)==x.Value)&&PovFeel.ClassOf((string?)null)==WeaponClass.Ability&&PovFeelSettings.Classes.Length==8,"VALORANT's weapon classes: Sidearm, SMG, Shotgun, Rifle, Sniper, Heavy, Melee, Ability, with every weapon code in its shop category");
   // ---- sample the match: POV frames with a drawn weapon
   var samples=new List<(int P,long T,ReplayFrame F)>();
   for(var p=0;p<match.Players.Count;p++)foreach(var sp in sv.Spans(p))for(var t=sp.Start+200;t<sp.End-200;t+=1500){var f=Frame(p,t);if(f.FirstPersonWeapon&&f.AnimationRule==GeneralPovWeapon.Rule)samples.Add((p,t,f));}
   stats["WeaponFrames"]=samples.Count;Require(samples.Count>300,$"{samples.Count} recorded POV frames with a drawn weapon across {match.Players.Count} players");
   // ---- native unchanged at the defaults
   var bypassed=all.With(PovFeelSettings.Enable,0);int identical=0,sameModel=0;
   foreach(var (p,t,f) in samples.Take(120))
   {
    if(ReferenceEquals(feel.Apply(f,p,D),f)&&ReferenceEquals(feel.Apply(f,p,bypassed),f)&&ReferenceEquals(PovFeel.ScaleViewKick(f,D),f)&&GeneralPovWeapon.ViewmodelFov(f)==GeneralPovWeapon.NativeViewmodelFov(f))identical++;
    var model=GeneralPovWeapon.Sample(f);if(model is not null&&ReferenceEquals(GeneralPovWeapon.SampleShown(f),model)&&ReferenceEquals(PovFeelModels.For(f,(Model3D)model),model))sameModel++;
   }
   Require(identical==120&&sameModel>=100,$"At the defaults (and when bypassed) POV feel returns the presented frame itself and the native model object at {identical} frames ({sameModel} with a sampled rig): old projects and renders are unchanged");
   // ---- determinism: forward, backward, shuffled on fresh instances
   var probes=Enumerable.Range(0,240).Select(_=>samples[rng.Next(samples.Count)]).Select(x=>(x.P,T:x.T+rng.Next(-700,700))).ToArray();
   var allOff=all.With("Handheld.WeaponFollows",0);
   (CameraPose,PovFeelFrame?,PovFeelFrame?) Shown(PovFeel pf,(int P,long T) x){var f=Frame(x.P,x.T);var r=pf.Apply(f,x.P,all);return(r.Camera,r.Feel,pf.Apply(f,x.P,allOff).Feel);}
   var forward=probes.Select(x=>Shown(feel,x)).ToArray();var backward=probes.Reverse().Select(x=>Shown(feel,x)).Reverse().ToArray();var fresh=new PovFeel(match,new SmoothView(match,clip));var shuffled=new (CameraPose,PovFeelFrame?,PovFeelFrame?)[probes.Length];foreach(var i in Enumerable.Range(0,probes.Length).OrderBy(_=>rng.Next()))shuffled[i]=Shown(fresh,probes[i]);
   var timer=System.Diagnostics.Stopwatch.StartNew();foreach(var x in probes)feel.Apply(Frame(x.P,x.T),x.P,all);stats["ApplyMicroseconds"]=timer.Elapsed.TotalMilliseconds*1000/probes.Length;
   Require(forward.SequenceEqual(backward)&&forward.SequenceEqual(shuffled),$"Deterministic and seekable: {probes.Length} frames (every effect on, with Weapon follows camera on and off) are bit-identical forward, backward and shuffled on a fresh instance (scrub = render)");
   // ---- handheld
   double hhMax=0,hhStep=0;var seedDiff=0d;for(long t=0;t<60000;t++){var v=PovFeel.Handheld(t/1000d,.5,1009);hhMax=Math.Max(hhMax,Math.Abs(v));if(t>0)hhStep=Math.Max(hhStep,Math.Abs(v-PovFeel.Handheld((t-1)/1000d,.5,1009)));seedDiff=Math.Max(seedDiff,Math.Abs(v-PovFeel.Handheld(t/1000d,.5,2018)));}
   var scaleErr=Enumerable.Range(0,500).Max(i=>Math.Abs(PovFeel.Handheld(i*.037,1,5)-PovFeel.Handheld(i*.074,.5,5)));
   var hh=D.With("Handheld.Amount",1);var probe=samples[samples.Count/2];var e0=feel.Evaluate(probe.F,probe.P,hh);var e1=feel.Evaluate(probe.F,probe.P,hh.With("Handheld.Amount",2));
   stats["Handheld"]=new{MaxUnitNoise=hhMax,MaxStepPerMs=hhStep,MaxSeedDifference=seedDiff,FrequencyScalingError=scaleErr};
   Require(hhMax<1.6&&hhStep<.01&&seedDiff>.5&&scaleErr<1e-12&&Math.Abs(e1.HhYaw-2*e0.HhYaw)<1e-12&&e0.KickShots==0&&e0.BobEnvelope==0,$"Handheld camera: closed-form 3-octave noise of replay time, bounded ({hhMax:0.00}), smooth ({hhStep:0.0000}/ms), seed-selectable, frequency is a pure time scale, amount is linear");
   // ---- Weapon follows camera = off: the weapon stays on the steady (unshaken) camera (placement and screens: Place, VmScreen, WorldScreen)
   // (a) Between re-expresses a point attached to one camera in another: the same world point, for any two poses
   double betweenErr=0;
   for(var i=0;i<300;i++)
   {
    CameraPose Pose()=>new(rng.NextDouble()*8000-4000,rng.NextDouble()*8000-4000,rng.NextDouble()*800-200,rng.NextDouble()*360-180,rng.NextDouble()*170-85,rng.NextDouble()*60-30,103);
    var pa=Pose();var pb=Pose();var v=new Point3D(rng.NextDouble()*60,rng.NextDouble()*40-20,rng.NextDouble()*40-20);betweenErr=Math.Max(betweenErr,(Place(pb,PovFeel.Between(pa,pb).Apply(v))-Place(pa,v)).Length);
   }
   // (b) position-only hand-held motion on recorded frames: the weapon stays where the steady camera holds it
   var posOnly=D.With("Handheld.Amount",2).With("Handheld.Rotation",0).With("Handheld.WeaponFollows",0);double posErr=0,posMoved=0;var posFrames=0;
   foreach(var (p,_,f) in samples.Take(150))
   {
    var r=feel.Apply(f,p,posOnly);if(r.Feel is not { } pf||r.Camera==f.Camera)continue;posFrames++;posMoved=Math.Max(posMoved,(new Point3D(r.Camera.X,r.Camera.Y,r.Camera.Z)-new Point3D(f.Camera.X,f.Camera.Y,f.Camera.Z)).Length);var g=PovFeel.Hinge(f);
    foreach(var v in new[]{g,g+new Vector3D(25,0,0),new Point3D(60,0,0)})posErr=Math.Max(posErr,(Place(r.Camera,pf.Viewmodel.Apply(v))-Place(f.Camera,v)).Length);
   }
   stats["WeaponFollowsOff"]=new{BetweenMaxErrorCm=betweenErr,PositionOnly=new{Frames=posFrames,MaxCameraMoveCm=posMoved,MaxWeaponErrorCm=posErr}};
   Require(betweenErr<1e-8&&posFrames>100&&posMoved>.5&&posErr<1e-8,$"Weapon follows camera off keeps the weapon on the steady camera: Between maps a point attached to one camera to the same world point in another ({betweenErr:E1} cm over 300 random pose pairs), and under position-only hand-held motion (camera moved up to {posMoved:0.00} cm) every weapon point stays at its steady world position ({posErr:E1} cm, {posFrames} recorded frames)");
   // (c) rotation-only hand-held motion: the weapon's screen motion against the world's. The world motion at a screen point is that of the
   // world point the steady camera showed there; controls: follows on (the weapon stays put on screen) and the weapon pinned to the steady
   // camera without the lens ratio (Between to the shown camera)
   var rotOn=D.With("Handheld.Amount",2).With("Handheld.Rotation",1);var rotOff=rotOn.With("Handheld.WeaponFollows",0);
   var centreRel=new List<double>();var centreShift=new List<double>();double[] sumMatched=new double[3],sumPinned=new double[3],sumWorld=new double[3];int[] count=new int[3];var rotFrames=0;
   foreach(var (p,t,_) in samples.Take(200))foreach(var cameraFov in new[]{80d,103d,120d})
   {
    var f=Frame(p,t,cameraFov);
    var onR=feel.Apply(f,p,rotOn);var offR=feel.Apply(f,p,rotOff);if(onR.Feel is not { } fon||offR.Feel is not { } foff||onR.Camera!=offR.Camera||offR.Camera==f.Camera)continue;rotFrames++;
    var held=f.Camera;var cam=offR.Camera;var fov=GeneralPovWeapon.ViewmodelFov(offR);var tv=Math.Tan(fov*Math.PI/360);var pinnedVm=PovFeel.Between(held,cam);
    // probes: the screen centre (kind 0), a ring at 30% of the half-frame (kind 1), the class grip and a point 25 cm ahead of it (kind 2)
    var points=new List<(Point3D V,int Kind)>{(new(60,0,0),0)};for(var q=0;q<8;q++){var ang=q*Math.PI/4;points.Add((new(60,-Math.Cos(ang)*.3*60*tv,Math.Sin(ang)*.3*60*tv*SH/SW),1));}var g=PovFeel.Hinge(f);points.Add((g,2));points.Add((g+new Vector3D(25,0,0),2));
    foreach(var (v0,kind) in points)
    {
     var v=fon.Viewmodel.Apply(v0);var s0=VmScreen(v,fov);var world=WorldScreen(cam,Ray(held,s0,1000))-s0;var shown=VmScreen(foff.Viewmodel.Apply(v0),fov)-s0;var pinned=VmScreen(pinnedVm.Apply(v),fov)-s0;
     if(kind==0&&world.Length>1){centreRel.Add((shown-world).Length/world.Length);centreShift.Add(world.Length);}
     sumMatched[kind]+=(shown-world).Length;sumPinned[kind]+=(pinned-world).Length;sumWorld[kind]+=world.Length;count[kind]++;
    }
   }
   double Mean(double[] x,int k)=>count[k]==0?double.NaN:x[k]/count[k];
   object Kind(int k)=>new{Points=count[k],MeanWorldShiftPx=Mean(sumWorld,k),MeanErrorPx=Mean(sumMatched,k),PinnedControlMeanErrorPx=Mean(sumPinned,k),FollowsOnControlMeanErrorPx=Mean(sumWorld,k)};
   var centreMedian=Median(centreRel);var centreMax=centreRel.Count==0?double.NaN:centreRel.Max();
   stats["WeaponFollowsOffScreen"]=new{Frames=rotFrames,CentreFrames=centreRel.Count,CentreMedianShiftPx=Median(centreShift),CentreMedianRelativeError=centreMedian,CentreMaxRelativeError=centreMax,Centre=Kind(0),Ring30=Kind(1),Weapon=Kind(2)};
   // exact to first order at the centre; off axis the two lenses (camera FOV, weapon FOV) bend motion differently, most at the grip
   Require(rotFrames>150&&centreRel.Count>100&&centreMax<.01&&Mean(sumMatched,1)<.1*Mean(sumWorld,1)&&Mean(sumMatched,1)<.25*Mean(sumPinned,1)&&Mean(sumMatched,2)<Mean(sumPinned,2)&&Mean(sumMatched,2)<.5*Mean(sumWorld,2),
    $"Weapon follows camera off moves the weapon with the world (rotation-only hand-held motion, {rotFrames} recorded frames at camera FOV 80°, 103° and 120°): at the screen centre its screen motion matches the world's to {centreMedian:P2} (median; max {centreMax:P2}); at 30% of the half-frame the mean error is {Mean(sumMatched,1):0.00} px of a {Mean(sumWorld,1):0.0} px world shift ({Mean(sumPinned,1):0.0} px without the lens ratio); on the grip, off axis where the lenses differ most, {Mean(sumMatched,2):0.0} px of {Mean(sumWorld,2):0.0} px ({Mean(sumPinned,2):0.0} px without the lens ratio)");
   // ---- look sway spring: closed form vs numeric integration, steady state, rest
   var k=PovFeel.LookSpring(4,.4);var ramp=Synth(t=>t<.5?10:10+200*(t-.5),0,3000,8);var wobble=Synth(t=>10+25*Math.Sin(2*Math.PI*.9*t)+4*Math.Sin(2*Math.PI*6*t),0,3000,8);double springErr=0;
   foreach(var s in new[]{ramp,wobble})foreach(var t in new[]{400d,520,560,700,1100,1700,2500,2999})springErr=Math.Max(springErr,Math.Abs(PovFeel.Lag(s,s.Yaw,t,k)-NumericLag(s,t,k)));
   var steady=PovFeel.Lag(ramp,ramp.Yaw,2900,k);var expectSteady=200*2*k.Zeta/k.W0;var rest=PovFeel.Lag(ramp,ramp.Yaw,450,k);
   stats["LookSpring"]=new{k.W0,k.Zeta,WindowS=k.Window,MaxErrorDegVsNumeric=springErr,SteadyLagDeg=steady,ExpectedSteadyLagDeg=expectSteady};
   Require(springErr<1e-6&&Math.Abs(steady-expectSteady)<1e-3&&rest==0,$"Look sway: the exact spring response to the recorded (piecewise-linear) aim matches an RK4 integration (0.1 ms steps) to {springErr:E1}°, reaches the analytic steady lag {expectSteady:0.00}° under a 200°/s turn and is zero at rest");
   // real spans: continuous lag, zero at every span start
   var lagSpan=sv.Spans(samples[0].P).OrderByDescending(x=>x.End-x.Start).First();double lagStep=0,lagMax=0,aimStep=0;double prev=0;for(var t=lagSpan.Start;t<=Math.Min(lagSpan.End,lagSpan.Start+20000);t++){var l=PovFeel.SoftLag(PovFeel.Lag(lagSpan,lagSpan.Yaw,t,k));if(t>lagSpan.Start){lagStep=Math.Max(lagStep,Math.Abs(l-prev));aimStep=Math.Max(aimStep,Math.Abs(lagSpan.At(lagSpan.Yaw,t)-lagSpan.At(lagSpan.Yaw,t-1)));}lagMax=Math.Max(lagMax,Math.Abs(l));prev=l;}
   var startsZero=Enumerable.Range(0,match.Players.Count).SelectMany(sv.Spans).All(x=>PovFeel.Lag(x,x.Yaw,x.Start,k)==0);
   stats["LookLagRecorded"]=new{Player=samples[0].P,lagSpan.Start,MaxStepDegPerMs=lagStep,MaxRecordedAimStepDegPerMs=aimStep,MaxLagDeg=lagMax};
   Require(startsZero&&lagStep<=aimStep*1.05+1e-9&&lagMax<=PovFeel.LagLimitDeg,$"On recorded aim the lag is continuous over 20 s at 1 ms: it never moves faster than the recorded aim itself ({lagStep:0.000} vs {aimStep:0.000}°/ms), is soft-limited to {PovFeel.LagLimitDeg}° (max {lagMax:0.0}°) and starts from rest at every span (deaths, rounds, cuts, teleports, snaps)");
   // ---- walk bob on the reconstructed gait (PovMotion: recorded root travel, assumed stride; inferred)
   var motion=new PovMotion(match);var walk=D.With("Bob.Walk.Amount",1);int standing=0,standingIdentity=0,running=0,runningBob=0,syncExact=0;double bobStep=0;
   foreach(var (p,t,f) in samples)
   {
    var plan=motion.Sample(p,t);var e=feel.Evaluate(f,p,walk);
    if(plan.IdleWeight>=1){standing++;if(e.BobEnvelope==0&&e.Intrinsic.IsIdentity)standingIdentity++;}
    if(plan.SpeedCmPerSecond>400&&e.Ads<.01){running++;if(e.BobEnvelope>.3)runningBob++;if(Math.Abs(e.BobPhase-2*Math.PI*plan.Cycle)<1e-9)syncExact++;}
   }
   var run=samples.FirstOrDefault(x=>motion.Sample(x.P,x.T).SpeedCmPerSecond>500);
   if(run.F is not null){VmTransform? last=null;for(var t=run.T-300;t<=run.T+300;t++){var f=Frame(run.P,t);if(!f.FirstPersonWeapon)continue;var e=feel.Evaluate(f,run.P,walk);var tip=PovFeel.Hinge(f)+new Vector3D(25,0,0);if(last is { } l)bobStep=Math.Max(bobStep,(e.Intrinsic.Apply(tip)-l.Apply(tip)).Length);last=e.Intrinsic;}}
   stats["WalkBob"]=new{StandingFrames=standing,StandingIdentity=standingIdentity,RunningFrames=running,RunningWithBob=runningBob,StepSyncExact=syncExact,MaxTranslationStepCmPerMs=bobStep};
   Require(standing>20&&standingIdentity==standing,$"Walk bob is exactly zero when the recording stands still ({standing} frames)");
   Require(running>20&&runningBob==running&&syncExact==running&&bobStep<.15,$"Running frames ({running}) bob from the recorded speed, exactly on PovMotion's reconstructed (inferred) stride phase at step sync 100%, continuously (a point 25 cm ahead of the grip moves at most {bobStep:0.000} cm per ms)");
   // ---- recoil: reconstructed-kick scales and the authored kick
   var shots=ShotEvents.LoadBundled();var recoil=new PovRecoil(PovRigAnimation.DataDirectory,match);int popFrames=0,popExact=0,punchFrames=0,punchExact=0,extraOn=0,extraOff=0,extraFrames=0;
   // every 5th recorded shot of every player, 40 ms after it (the reconstructed pop and punch are near their peak)
   foreach(var shot in Enumerable.Range(0,match.Players.Count).SelectMany(x=>shots.ForPlayer(x).Where((_,i)=>i%5==0)))
   {
    var p=shot.Shooter;var at=shot.TimeMs+40;if(sv.Find(p,at) is null)continue;var g=Frame(p,at);if(!g.FirstPersonWeapon||g.RecordedPovCamera is not { } rec)continue;

    var pop=g.Camera.Pitch-rec.Pitch;if(pop>1e-6){popFrames++;var half=PovFeel.ScaleViewKick(g,D.With("Recoil.ViewKick",.5));var none=PovFeel.ScaleViewKick(g,D.With("Recoil.ViewKick",0));if(Math.Abs(half.Camera.Pitch-rec.Pitch-pop/2)<1e-9&&none.Camera.Pitch==rec.Pitch&&half.Camera with{Pitch=0}==g.Camera with{Pitch=0})popExact++;}
    if(GeneralPovWeapon.EquipmentCode(g.Equipment) is { } code)
    {
     var plan=motion.Sample(p,at);var start=match.EquipmentStartAt(p,at);var one=recoil.Sample(p,at,code,plan.SegmentStartMs,start);
     if(one.Weapon!=System.Numerics.Matrix4x4.Identity){punchFrames++;var zero=recoil.Sample(p,at,code,plan.SegmentStartMs,start,0,0);var two=recoil.Sample(p,at,code,plan.SegmentStartMs,start,0,2);if(zero.Weapon==System.Numerics.Matrix4x4.Identity&&Math.Abs(two.Weapon.M41-2*one.Weapon.M41)<1e-6&&Math.Abs(two.Weapon.M42-2*one.Weapon.M42)<1e-6&&two.PitchDeg==one.PitchDeg)punchExact++;}
    }
    var extra=feel.Evaluate(g,p,D.With("Recoil.ExtraKick",1));if(PovFeel.ClassOf(g) is not (WeaponClass.Melee or WeaponClass.Ability)){extraFrames++;if(extra.KickShots>0&&extra.KickPitch>0)extraOn++;}
    var before=feel.Evaluate(Frame(p,shot.TimeMs-1),p,D.With("Recoil.ExtraKick",1));if(shots.LastForPlayer(p,shot.TimeMs-1,2000) is null&&before.KickShots==0)extraOff++;
   }
   stats["Recoil"]=new{PopFrames=popFrames,PopExact=popExact,PunchFrames=punchFrames,PunchExact=punchExact,ExtraFrames=extraFrames,ExtraOn=extraOn,ExtraOffBeforeFirstShot=extraOff};
   Require(popFrames>10&&popExact==popFrames,$"View kick scales the camera pop reconstructed from the recorded shots exactly (0% = recorded aim, 50% = half; {popFrames} shot frames); nothing else in the camera changes");
   Require(punchFrames>10&&punchExact==punchFrames,$"Viewmodel kick scales the reconstructed weapon punch exactly (0% = none, 200% = double) and leaves the camera pop alone ({punchFrames} shot frames)");
   Require(extraFrames>10&&extraOn>=extraFrames*.95&&extraOff>0,$"The authored extra kick fires on recorded shots ({extraOn}/{extraFrames} shot frames) and is zero 1 ms before a shot that follows 2 s without one ({extraOff})");
   var peak=Enumerable.Range(1,400).Max(i=>PovFeel.KickResponse(i/4000d,1));Require(Math.Abs(peak-1)<1e-3&&PovFeel.KickResponse(0,1)==0&&PovFeel.KickResponse(2,1)==0,"The extra kick is a normalized damped spring: zero at the shot, peak 1, back to exactly zero");
   // ---- camera FOV scales the world and weapon together; Weapon FOV remains a separate relative adjustment
   var fovProbe=samples.First(x=>GeneralPovWeapon.NativeViewmodelFov(x.F)==70&&Math.Abs(x.F.Camera.Fov-103)<1e-9);var wide=D.With("Viewmodel.Fov",100);var wf=feel.Apply(fovProbe.F,fovProbe.P,wide);
   Require(wf.Camera==fovProbe.F.Camera&&Math.Abs(GeneralPovWeapon.ViewmodelFov(wf)-100)<1e-9&&GeneralPovWeapon.ViewmodelFov(wf)==wf.Feel!.ViewmodelFov&&wf.Feel!.Viewmodel.IsIdentity,"At camera 103° the independent Weapon FOV 100° changes only the viewmodel lens and keeps the exact baseline framing");
   var lensPoint=new Point3D(60,-12,-8);var lensWorld=Place(fovProbe.F.Camera,lensPoint);var baseWorld=WorldScreen(fovProbe.F.Camera,lensWorld).Length;var baseWeapon=VmScreen(lensPoint,GeneralPovWeapon.ViewmodelFov(fovProbe.F)).Length;var baseWide=VmScreen(lensPoint,GeneralPovWeapon.ViewmodelFov(wf)).Length;
   var lensCases=new List<object>();var lensMatch=true;var independentRatio=Math.Tan(50*Math.PI/180)/Math.Tan(35*Math.PI/180);
   foreach(var cameraFov in new[]{40d,80d,90d,103d,120d,150d})
   {
    var f=Frame(fovProbe.P,fovProbe.T,cameraFov);var custom=feel.Apply(f,fovProbe.P,wide);var nativeLens=GeneralPovWeapon.ViewmodelFov(f);var customLens=GeneralPovWeapon.ViewmodelFov(custom);
    var worldScale=WorldScreen(f.Camera,lensWorld).Length/baseWorld;var weaponScale=VmScreen(lensPoint,nativeLens).Length/baseWeapon;var wideScale=VmScreen(lensPoint,customLens).Length/baseWide;var separateRatio=Math.Tan(customLens*Math.PI/360)/Math.Tan(nativeLens*Math.PI/360);
    lensMatch&=custom.Camera==f.Camera&&Math.Abs(weaponScale-worldScale)<1e-9&&Math.Abs(wideScale-worldScale)<1e-9&&Math.Abs(separateRatio-independentRatio)<1e-9;
    lensCases.Add(new{CameraFov=cameraFov,NativeWeaponFov=nativeLens,CustomWeaponFov=customLens,WorldScreenScale=worldScale,WeaponScreenScale=weaponScale,CustomScreenScale=wideScale});
   }
   stats["CameraWeaponFov"]=lensCases;Require(lensMatch,"Camera FOV 40°–150° changes a weapon point by the same screen scale as a world point, with both the default and custom weapon lens; Weapon FOV keeps its separate tangent ratio and never changes the camera");
   // A scoped native world/1P pair is deliberately different. The authored lens is stored before native world ADS;
   // multiplying by the final world FOV here would incorrectly zoom the weapon a second time.
   var savedVmLens=GeneralPovWeapon.ViewmodelFovSelector;
   try
   {
    GeneralPovWeapon.ViewmodelFovSelector=_=>45;var recordedLens=fovProbe.F.RecordedPovCamera??fovProbe.F.Camera;
    var scoped=fovProbe.F with{Camera=fovProbe.F.Camera with{Fov=50},RecordedPovCamera=recordedLens with{Fov=103},Feel=null};
    var scoped80=scoped with{Camera=scoped.Camera with{Fov=PresentationBindings.MapLens(80,50)},RecordedPovCamera=recordedLens with{Fov=80}};
    var nativeScoped=GeneralPovWeapon.ViewmodelFov(scoped);var narrowScoped=GeneralPovWeapon.ViewmodelFov(scoped80);var customScoped=feel.Apply(scoped,fovProbe.P,wide);var customScoped80=feel.Apply(scoped80,fovProbe.P,wide);
    var cameraRatio=Math.Tan(40*Math.PI/180)/Math.Tan(51.5*Math.PI/180);var nativeRatio=Math.Tan(narrowScoped*Math.PI/360)/Math.Tan(nativeScoped*Math.PI/360);var customRatio=Math.Tan(GeneralPovWeapon.ViewmodelFov(customScoped80)*Math.PI/360)/Math.Tan(GeneralPovWeapon.ViewmodelFov(customScoped)*Math.PI/360);
    Require(nativeScoped==45&&Math.Abs(nativeRatio-cameraRatio)<1e-9&&Math.Abs(customRatio-cameraRatio)<1e-9&&GeneralPovWeapon.ViewmodelFov(scoped80)==narrowScoped,"A scoped 50° world / 45° native weapon keeps the exact 45° lens at authored camera 103°; camera 80° scales native and custom weapon FOV once, without doubling recorded ADS or accumulating on repeat");
    stats["ScopedCameraWeaponFov"]=new{NativeWorldFov=50,NativeWeaponFov=nativeScoped,AuthoredCameraFov=80,ShownWorldFov=scoped80.Camera.Fov,ShownWeaponFov=narrowScoped,NativeTangentRatio=nativeRatio,CustomTangentRatio=customRatio,ExpectedTangentRatio=cameraRatio};
   }
   finally{GeneralPovWeapon.ViewmodelFovSelector=savedVmLens;}
   var zoomed=samples.FirstOrDefault(x=>GeneralPovWeapon.NativeViewmodelFov(x.F)<69);
   if(zoomed.F is not null){var zf=feel.Apply(zoomed.F,zoomed.P,wide);var n=GeneralPovWeapon.NativeViewmodelFov(zoomed.F);var ratio=Math.Tan(GeneralPovWeapon.ViewmodelFov(zf)*Math.PI/360)/Math.Tan(n*Math.PI/360);Require(Math.Abs(ratio-Math.Tan(50*Math.PI/180)/Math.Tan(35*Math.PI/180))<1e-9,$"Under recorded zoom ({n:0.#}° native) the weapon FOV keeps the recorded zoom ratio ({GeneralPovWeapon.ViewmodelFov(zf):0.#}°)");}
   // ---- per-class pivot offsets
   var rifle=samples.First(x=>PovFeel.ClassOf(x.F)==WeaponClass.Rifle);var pistol=samples.FirstOrDefault(x=>PovFeel.ClassOf(x.F)==WeaponClass.Sidearm);var off=D.With("Viewmodel.Rifle.Forward",4).With("Viewmodel.Rifle.Right",2.5).With("Viewmodel.Rifle.Up",-1);
   var rf=feel.Apply(rifle.F,rifle.P,off);var expectT=new Vector3D(4,-2.5,-1);
   Require((rf.Feel!.Viewmodel.T-expectT).Length<1e-12&&rf.Feel.Viewmodel.Cx==new Vector3D(1,0,0)&&rf.Camera==rifle.F.Camera&&(rf.Feel.Pivot-(PovFeel.Hinge(WeaponClass.Rifle)+expectT)).Length<1e-12,"A Rifle pivot offset moves a rifle viewmodel exactly Forward 4 / Right 2.5 / Up -1 cm (camera unchanged) and moves its pivot with it");
   if(pistol.F is not null)Require(feel.Apply(pistol.F,pistol.P,off).Feel!.Viewmodel.IsIdentity,"and leaves a sidearm untouched (each class keeps its own offsets)");
   Require(off.ResetClass(WeaponClass.Rifle).IsDefault&&!off.ResetClass(WeaponClass.Sidearm).IsDefault,"Reset class restores that class's native (0) pivot only");
   // ---- mirror: transform, sockets, bones, bounds
   var left=D.With("Viewmodel.Hand",1);var lf=feel.Apply(rifle.F,rifle.P,left);var nativeModel=GeneralPovWeapon.Sample(rifle.F)!;var shownModel=GeneralPovWeapon.SampleShown(lf)!;var rig=PovRigAnimation.LoadBundled();
   var muzzleN=GeneralPovWeapon.MuzzleFor(nativeModel);var muzzleM=GeneralPovWeapon.MuzzleFor(shownModel);var boneN=rig.ArmBoneUe(nativeModel,"R_WeaponPoint");var boneM=rig.ArmBoneUe(shownModel,"R_WeaponPoint");var bn=nativeModel.Bounds;var bm=shownModel.Bounds;
   Require(lf.Feel!.Viewmodel==VmTransform.Mirror&&!ReferenceEquals(nativeModel,shownModel)&&PovFeelModels.Mirrored(shownModel)&&ReferenceEquals(GeneralPovWeapon.SampleShown(lf),shownModel),"Left-handed: the viewmodel transform is the exact y mirror; the drawn model is a registered mirrored wrapper, reused for the same frame");
   Require(muzzleN is { } mn&&muzzleM is { } mm&&Math.Abs(mm.X-mn.X)<1e-9&&Math.Abs(mm.Y+mn.Y)<1e-9&&Math.Abs(mm.Z-mn.Z)<1e-9&&boneN is { } b0&&boneM is { } b1&&Math.Abs(b1.OffsetY+b0.OffsetY)<1e-9&&Math.Abs(b1.OffsetX-b0.OffsetX)<1e-9&&Math.Abs(b1.M12+b0.M12)<1e-9&&Math.Abs(bm.Y+bm.SizeY+bn.Y)<1e-6&&Math.Abs(bm.SizeY-bn.SizeY)<1e-6,
    $"The mirrored model's muzzle socket, arm bones and bounds are the native ones mirrored across the view axis (muzzle y {muzzleN?.Y:0.0} → {muzzleM?.Y:0.0} cm), so muzzle flashes and hand effects follow the left hand");
   // ---- hinges measured on the decoded rigs: R_WeaponPoint in idle, unfired, unscoped frames
   var hinges=new List<object>();var hingeOk=true;var abilityGripSamples=new List<object>();var abilityNativeOnly=true;
   foreach(var c in PovFeelSettings.Classes)
   {
    var pts=new List<Point3D>();
    foreach(var (p,t,f) in samples)
    {
     if(pts.Count>=40)break;if(PovFeel.ClassOf(f)!=c||motion.Sample(p,t).IdleWeight<.95||(GeneralPovWeapon.AdsSelector?.Invoke(f)??0)>0||shots.LastForPlayer(p,t,1500) is not null)continue;
     // Iso's ultimate plays one source clip without layered poses; its grip is measured with the single abilities below.
     if(c==WeaponClass.Ability&&GeneralPovWeapon.AbilitySelector?.Invoke(f) is not {Layered:not null})continue;
     if(GeneralPovWeapon.Sample(f) is not { } m||rig.ArmBoneUe(m,"R_WeaponPoint") is not { } bone)continue;pts.Add(new(bone.OffsetX,-bone.OffsetY,bone.OffsetZ));
     if(c==WeaponClass.Ability)
     {
      var request=GeneralPovWeapon.AbilitySelector?.Invoke(f);var wrapped=PovFeelModels.TryUnwrap(m,out _,out _);abilityNativeOnly&=!wrapped&&request is {Layered:not null};
      abilityGripSamples.Add(new{Player=p,TimeMs=t,f.Equipment,request?.LibraryWeapon,request?.State,request?.Evidence,Pose=GeneralPovWeapon.PoseInfo(f),Wrapped=wrapped,GripCm=new[]{bone.OffsetX,-bone.OffsetY,bone.OffsetZ}});
     }
    }
    var h=PovFeel.Hinge(c);var med=pts.Count==0?(Point3D?)null:new Point3D(Median(pts.Select(x=>x.X)),Median(pts.Select(x=>x.Y)),Median(pts.Select(x=>x.Z)));var dist=med is { } q?(q-h).Length:double.NaN;if(pts.Count>=5&&dist>4)hingeOk=false;
    hinges.Add(new{Class=PovFeel.Label(c),Frames=pts.Count,MeasuredCm=med is { } r?new[]{r.X,r.Y,r.Z}:null,UsedCm=new[]{h.X,h.Y,h.Z},DistanceCm=double.IsNaN(dist)?(double?)null:dist});
   }
   stats["Hinges"]=hinges;stats["AbilityGripSamples"]=abilityGripSamples;
   Require(abilityGripSamples.Count==40&&abilityNativeOnly,"Ability hinge calibration uses 40 recorded native EqP idle grips before any POV-feel wrapper transform");
   var single=new Dictionary<string,List<(bool Idle,Point3D Grip)>>(StringComparer.Ordinal);
   foreach(var (p,t,f) in samples)
   {
    if(PovFeel.ClassOf(f)!=WeaponClass.Ability||f.Equipment is not { } held||motion.Sample(p,t).IdleWeight<.95)continue;if(!single.TryGetValue(held,out var grips))single[held]=grips=[];if(grips.Count>=80)continue;
    if(GeneralPovWeapon.Sample(f) is not { } m||rig.ArmBoneUe(m,"R_WeaponPoint") is not { } bone)continue;grips.Add((GeneralPovWeapon.AbilitySelector?.Invoke(f)?.State=="idle",new(bone.OffsetX,-bone.OffsetY,bone.OffsetZ)));
   }
   var singleRows=single.Where(x=>x.Value.Count>0).Select(x=>{var idle=x.Value.Where(g=>g.Idle).ToList();var use=(idle.Count>=3?idle:x.Value).Select(g=>g.Grip).ToList();var m=new Point3D(Median(use.Select(g=>g.X)),Median(use.Select(g=>g.Y)),Median(use.Select(g=>g.Z)));var h=PovFeel.Hinge(WeaponClass.Ability,x.Key);return new{Equipment=x.Key,Frames=use.Count,Idle=idle.Count>=3,MeasuredCm=new[]{m.X,m.Y,m.Z},UsedCm=new[]{h.X,h.Y,h.Z},DistanceCm=(m-h).Length};}).ToList();
   stats["AbilityHinges"]=singleRows;
   Require(singleRows.Count>0&&singleRows.Where(x=>x.Frames>=3).All(x=>x.DistanceCm<=4),"Each recorded ability with three or more measured frames turns about a point within 4 cm of its own grip ("+string.Join(", ",singleRows.Where(x=>x.Frames>=3).Select(x=>$"{x.Equipment.Split(' ')[0]} {x.DistanceCm:0.0} cm"))+")");
   Require(hingeOk,"Each class's rotation hinge sits within 4 cm of the measured median R_WeaponPoint (right-hand weapon grip) of its idle native frames");
   // ---- the showcase moment: mid-strafe, turning, a rifle, not scoped, inside the recovered map
   var candidates=new List<(int P,long T,double Score)>();
   for(var p=0;p<match.Players.Count;p++)foreach(var sp in sv.Spans(p))for(var t=sp.Start+800;t<sp.End-800;t+=100)
   {
    var plan=motion.Sample(p,t);if(plan.SpeedCmPerSecond<380)continue;var f=Frame(p,t);if(!f.FirstPersonWeapon||PovFeel.ClassOf(f)!=WeaponClass.Rifle||(GeneralPovWeapon.AdsSelector?.Invoke(f)??0)>0||shots.LastForPlayer(p,t,600) is not null)continue;
    var (vx,vy)=SmoothView.Velocity(sp,t,60);var yaw=f.Camera.Yaw*Math.PI/180;var side=vx*Math.Cos(yaw)-vy*Math.Sin(yaw);var rate=(sp.At(sp.Yaw,t+30)-sp.At(sp.Yaw,t-30))/.06;
    if(Math.Abs(side)<300||Math.Abs(rate)<25||Math.Abs(rate)>220)continue;candidates.Add((p,t,Math.Abs(side)+2*Math.Abs(rate)));
   }
   // steady run pose only (no equip, inspection or reload clip on top), so the screenshots show bob and sway over the native run clip
   candidates.Sort((x,y)=>y.Score.CompareTo(x.Score));var picks=new List<(int P,long T,double Score)>();foreach(var c in candidates){if(picks.Any(x=>x.P==c.P&&Math.Abs(x.T-c.T)<=4000))continue;var pose=GeneralPovWeapon.PoseInfo(Frame(c.P,c.T));if(pose?.State!="move"||Enumerable.Range(-6,13).Any(i=>GeneralPovWeapon.PoseInfo(Frame(c.P,c.T+i*100))?.State is not ("move" or "idle")))continue;picks.Add(c);if(picks.Count>=12)break;}
   stats["StrafeCandidates"]=candidates.Count;Require(picks.Count>=3,$"The recording has mid-strafe, turning rifle moments for the screenshots ({candidates.Count} found)");
   if(cpuOnly){Write(true,"CPU checks only (no GPU part requested)");return;}
   Write(false,"CPU checks passed; GPU checks running");
   // ================= GPU / studio =================
   await StudioAsync(root,Require,stats,match,picks);
   Write(true,null);
  }
  catch(Exception error){Write(false,error.Message);throw;}
 }
 static async Task StudioAsync(string root,Action<bool,string> Require,Dictionary<string,object?> stats,MatchData match,List<(int P,long T,double Score)> picks)
 {
  var sandbox=Path.Combine(root,"sandbox");var store=new CineProjectStore(Path.Combine(sandbox,"Projects"),Path.Combine(sandbox,"recent-projects.json"));Keybinds.StorageFolder=Path.Combine(sandbox,"keybinds");
  RenderSettings.OutputFolder=Path.Combine(root,"renders");RenderSettings.OpenFolderWhenDone=false;RenderSettings.Size=0;RenderSettings.Quality=0;RenderSettings.Video=false;
  var session=StudioStartup.CreateProject(store,store.ProjectsFolder,"POV feel check",ReplayViewerLauncher.BundledReplay);
  var w=await StudioLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,store,session);RenderSettings.Video=false;RenderSettings.Size=0;RenderSettings.Quality=0;
  w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left;w.Top=NativePlacement.Top;w.Width=1600;w.Height=930;w.Show();
  async Task Settle(){var start=w.Gpu.RenderCallbacks;w.Gpu.Invalidate();for(var i=0;i<100&&w.Gpu.RenderCallbacks<start+2;i++)await Task.Delay(30);await Task.Delay(150);}
  void Press(Key key){var source=PresentationSource.FromVisual(w)!;w.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,source,0,key){RoutedEvent=Keyboard.PreviewKeyDownEvent});w.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,source,0,key){RoutedEvent=Keyboard.PreviewKeyUpEvent});}
  const int W=1280,H=720;
  Task<byte[]> Raster(ReplayFrame f,bool weapon=true)=>w.Gpu.CaptureExportFrameAsync(f,W,H,CancellationToken.None,includeFirstPersonOverlay:weapon);
  try
  {
   for(var i=0;i<400&&w.Gpu.RenderCallbacks<2;i++)await Task.Delay(50);Require(w.Gpu.RenderCallbacks>=2,"Studio presents GPU frames off-screen");
   w.SelectTab(1);w.ShowPropertySection("camera");w.UpdateLayout();foreach(var folded in Find<Expander>(w).Where(e=>e.Name.StartsWith("Pov",StringComparison.Ordinal)).ToArray())folded.IsExpanded=true;// the page opens with these folded
   w.UpdateLayout();var named=Find<FrameworkElement>(w).ToArray();
   string[] sections=["PovMotionSection","PovWeaponSection","PovViewmodelSection"];string[] fieldNames=["PovHandheldAmount","PovHandheldFrequency","PovHandheldRotation","PovHandheldSeed","PovViewKick","PovViewmodelKick","PovExtraKick","PovCameraShare","PovKickRecovery","PovWalkAmount","PovWalkSway","PovWalkTilt","PovWalkCadence","PovWalkStepSync","PovLookAmount","PovLookSway","PovLookTilt","PovLookResponse","PovLookInertia","PovWeaponFov","PovPivotForward","PovPivotRight","PovPivotUp"];
   var expanders=named.OfType<Expander>().ToArray();var fieldSet=named.OfType<ValueField>().Select(f=>f.Name).ToHashSet();
   Require(sections.All(s=>expanders.Any(e=>e.Name==s))&&expanders.Single(e=>e.Name=="PovMotionSection").Header?.ToString()=="Motion"&&expanders.Single(e=>e.Name=="PovWeaponSection").Header?.ToString()=="Weapon"&&expanders.Single(e=>e.Name=="PovViewmodelSection").Header?.ToString()=="Viewmodel"&&fieldNames.All(fieldSet.Contains)&&named.Any(e=>e.Name=="PovBobTabs")&&named.Any(e=>e.Name=="PovHand")&&named.Any(e=>e.Name=="PovPivotClass")&&named.Any(e=>e.Name=="PovShowPivot"),
    $"The Camera page has Motion, Weapon (Recoil; Weapon bob with Walk | Look tabs) and Viewmodel (weapon FOV, hand, per-class pivot) sections with {fieldNames.Length} value fields");
   Require(w.Properties.Ids.SequenceEqual(new[]{"camera","look","scene","objects","skins","overlays","sound"}),"Properties keeps its Camera, Look, World, Objects, Skins, Overlays and Sound pages");
   Require(w.Project.PovFeel is { } smoothStored&&smoothStored.Count==2&&PovFeelSettings.FromStored(smoothStored).Equals(PovFeelSettings.NewProjectDefault)&&w.FeelSettings.Active,"A new project starts with subtle POV feel: look lag and walk bob saved as two channels");
   w.SetPovFeelForChecks(PovFeelSettings.Default);await Settle();
   Require(w.Project.PovFeel is null&&w.FeelSettings.IsDefault,"Returning the feel controls to the native defaults removes the project field");
   var (sp,st,_)=picks[0];w.SelectTab(1);w.SelectPlayer(sp);w.SeekTo(st);await Settle();
   var native=w.Current!;Require(native.Feel is null&&w.FeelPanel.MotionReadoutText=="Handheld off"&&w.FeelPanel.WeaponReadoutText.StartsWith("Recoil 100%",StringComparison.Ordinal)&&w.FeelPanel.ViewmodelReadoutText.Contains("Holding Rifle",StringComparison.Ordinal),$"Defaults: the Player view frame has no feel layer and the readouts say so ({w.FeelPanel.ViewmodelReadoutText})");
   var nativePx=await Raster(native);var worldPx=await Raster(native,false);
   // controls write the project
   Require(!w.ModeChipText.Contains("POV FEEL",StringComparison.Ordinal)&&w.FeelPanel.FollowsHeldWeapon&&w.FeelPanel.SelectedClass==WeaponClass.Rifle,"The viewport chip has no POV FEEL tag at the defaults, and the pivot class list follows the held rifle");
   w.FeelPanel.FieldForChecks("PovWalkAmount").TypeForChecks("150");Require(w.Project.PovFeel is { } pf1&&pf1.Count==1&&pf1["Bob.Walk.Amount"]==1.5&&w.Dirty&&w.Current!.Feel is not null&&w.ModeChipText.EndsWith("· POV FEEL",StringComparison.Ordinal),"Typing Walk amount 150% stores one channel, the shown frame gains the feel layer and the viewport chip says POV FEEL");
   w.FeelPanel.SelectClassForChecks(WeaponClass.Sidearm);w.FeelPanel.FieldForChecks("PovPivotUp").TypeForChecks("2.5");Require(!w.FeelPanel.FollowsHeldWeapon&&w.Project.PovFeel!["Viewmodel.Sidearm.Up"]==2.5&&!w.Project.PovFeel.ContainsKey("Viewmodel.Rifle.Up"),"Picking Sidearm stops following the held weapon and its Up field edits only the Sidearm pivot");
   Find<Button>(w).Single(b=>b.Name=="PovResetClass").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));Find<CheckBox>(w).Single(c=>c.Name=="PovFollowHeld").IsChecked=true;await Settle();
   Require(!w.Project.PovFeel!.ContainsKey("Viewmodel.Sidearm.Up")&&w.FeelPanel.FollowsHeldWeapon&&w.FeelPanel.SelectedClass==WeaponClass.Rifle,"Reset class clears it; Follow held weapon returns the list to the held rifle");
   Require(w.FeelPanel.WeaponReadoutText.Contains("walk",StringComparison.OrdinalIgnoreCase)&&w.FeelPanel.WeaponReadoutText.Contains("cm/s",StringComparison.Ordinal),"The Weapon readout reports the live recorded speed and bob ("+w.FeelPanel.WeaponReadoutText+")");
   w.FeelPanel.SelectBobTabForChecks(1);Require(w.FeelPanel.BobTab==1&&Find<FrameworkElement>(w).Single(e=>e.Name=="PovLookPage").Visibility==Visibility.Visible&&Find<FrameworkElement>(w).Single(e=>e.Name=="PovWalkPage").Visibility==Visibility.Collapsed,"The Walk | Look tabs switch the bob page");
   w.FeelPanel.FieldForChecks("PovLookAmount").TypeForChecks("120");Require(w.Project.PovFeel!["Bob.Look.Amount"]==1.2&&w.FeelPanel.WeaponReadoutText.Contains("look lag",StringComparison.Ordinal),"Look amount writes its channel; the readout shows the live lag");
   Press(Key.G);Require(w.Project.PovFeel!["Enabled"]==0&&w.Current!.Feel is null&&w.FeelPanel.MotionReadoutText.StartsWith("Bypassed",StringComparison.Ordinal)&&Keybinds.Describe(KeyAction.TogglePovFeel)=="G",$"The rebindable POV feel key ({Keybinds.Describe(KeyAction.TogglePovFeel)}) bypasses it: the native frame returns, the settings stay");
   var bypassPx=await Raster(w.Current!);Require(bypassPx.SequenceEqual(nativePx),"The bypassed frame renders byte-identically to the native frame");
   Press(Key.G);Require(w.FeelSettings.Enabled&&w.Current!.Feel is not null&&!w.Project.PovFeel!.ContainsKey("Enabled"),"and G turns it back on");
   Find<Button>(w).Single(b=>b.Name=="PovResetBob").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
   Require(w.Project.PovFeel is null&&w.Current!.Feel is null,"Reset bob returns to the native defaults: the project field disappears again");
   var resetPx=await Raster(w.Current!);Require(resetPx.SequenceEqual(nativePx),"After a reset the frame renders byte-identically to the native frame (old projects and exports unchanged)");
   // scrub = render with every effect on
   var allOn=Showcase(PovFeelSettings.Default).With("Handheld.Amount",1).With("Recoil.ExtraKick",1).With("Viewmodel.Fov",82).With("Viewmodel.Rifle.Forward",2);w.SetPovFeelForChecks(allOn);await Settle();
   var mismatches=0;foreach(var dt in new long[]{-1500,-700,-120,-33,0,17,250,900,1600}){w.SeekTo(st+dt);if(!(w.Current==w.PovFrame(sp,st+dt)))mismatches++;}
   w.SeekTo(st-800);w.TogglePlay();await Task.Delay(500);w.StopPlayback();if(!(w.Current==w.PovFrame(sp,w.TimeMs)))mismatches++;
   Require(mismatches==0,"Scrubbing, playback and the render path give the same Player view frame (camera and feel layer) at every tested time");
   w.SeekTo(st);await Settle();var d1=await Raster(w.Current!);var d2=await Raster(w.PovFrame(sp,st));Require(d1.SequenceEqual(d2),"Two exports of the same frame with every effect on are byte-identical (deterministic)");
   Require(Math.Abs(w.Gpu.ViewmodelFov-GeneralPovWeapon.ViewmodelFov(w.Current!))<1e-9&&Math.Abs(w.Gpu.ViewmodelFov-82)<1e-9,$"The viewport draws the weapon at the authored weapon FOV ({w.Gpu.ViewmodelFov:0.#}°)");
   w.SetLens(90);await Settle();var weaponLens90=360/Math.PI*Math.Atan(Math.Tan(41*Math.PI/180)/Math.Tan(51.5*Math.PI/180));Require(Math.Abs(w.Gpu.ViewmodelFov-weaponLens90)<1e-9&&Math.Abs(w.Current!.Camera.Fov-90)<.5,"Changing the Player view FOV to 90° scales the authored 82° weapon lens by the same tangent ratio as the world");w.SetLens(103);await Settle();
   // ---- rendered checks at the showcase moment
   w.SetPovFeelForChecks(PovFeelSettings.Default);await Settle();
   var wideSettings=PovFeelSettings.Default.With("Viewmodel.Fov",100);
   w.SetPovFeelForChecks(wideSettings);await Settle();var wideF=w.Current!;Require(wideF.Camera==native.Camera,"Weapon FOV 100°: the camera (and so the world) is unchanged");
   var widePx=await Raster(wideF);var wideWorld=await Raster(wideF,false);Require(wideWorld.SequenceEqual(worldPx),"The world-only render is byte-identical at weapon FOV 100°");
   // An independent mask: each frame's first-person layer rendered alone on black and on white (export path, world drawn then cleared). Every
   // pixel the weapon FOV changes must lie in the native or the wide layer; a change leaking into the world (grading, bloom, world lens) fails.
   async Task<bool[]> Coverage(ReplayFrame f){var k=await w.Gpu.CaptureFirstPersonLayerForChecksAsync(f,W,H,0,CancellationToken.None);var white=await w.Gpu.CaptureFirstPersonLayerForChecksAsync(f,W,H,1,CancellationToken.None);var m=new bool[W*H];for(var i=0;i<m.Length;i++){var j=i*4;m[i]=k[j]!=0||k[j+1]!=0||k[j+2]!=0||white[j]!=255||white[j+1]!=255||white[j+2]!=255;}return m;}
   static (int Changed,int Outside) Leak(byte[] x,byte[] y,bool[] a,bool[] b){int changed=0,outside=0;for(var i=0;i<a.Length;i++){if(Same(x,y,i*4))continue;changed++;if(!a[i]&&!b[i])outside++;}return(changed,outside);}
   var nativeLayer=await Coverage(native);var wideLayer=await Coverage(wideF);var layerPx=nativeLayer.Zip(wideLayer).Count(x=>x.First||x.Second);
   var own=Leak(nativePx,worldPx,nativeLayer,nativeLayer);var fovLeak=Leak(widePx,nativePx,nativeLayer,wideLayer);
   var graded=RenderSettings.Composition with{ExposureEv=2,Bloom=1};var bloomLeak=Leak(await w.Gpu.CaptureExportFrameAsync(wideF,W,H,CancellationToken.None,true,null,graded),await w.Gpu.CaptureExportFrameAsync(native,W,H,CancellationToken.None,true,null,graded),nativeLayer,wideLayer);
   stats["WeaponFov"]=new{ChangedPixels=fovLeak.Changed,OutsideBothLayers=fovLeak.Outside,LayerUnionPixels=layerPx,NativeVsWorld=new{own.Changed,OutsideLayer=own.Outside},BloomControl=new{bloomLeak.Changed,OutsideBothLayers=bloomLeak.Outside}};
   Require(own.Changed>2000&&own.Outside==0,$"The first-person layer mask (the layer rendered alone on black and on white) holds every pixel where the native frame differs from its world-only frame ({own.Changed})");
   Require(fovLeak.Changed>2000&&fovLeak.Outside==0&&layerPx<W*H/2&&bloomLeak.Outside>0,$"Every pixel weapon FOV 100° changes ({fovLeak.Changed}) lies in the native or the wide first-person layer ({layerPx*100d/(W*H):0}% of the frame); the same test catches post-process leakage into the world (control, +2 EV with bloom: {bloomLeak.Outside} changed pixels outside both layers)");
   // class isolation in pixels
   w.SetPovFeelForChecks(PovFeelSettings.Default.With("Viewmodel.Sidearm.Forward",8).With("Viewmodel.Sniper.Up",-5));await Settle();var isoPx=await Raster(w.Current!);Require(w.Current!.Feel is not null&&isoPx.SequenceEqual(nativePx),"Sidearm and Sniper pivot offsets leave a rifle frame byte-identical");
   w.SetPovFeelForChecks(PovFeelSettings.Default.With("Viewmodel.Rifle.Forward",6).With("Viewmodel.Rifle.Up",3));await Settle();var rifPx=await Raster(w.Current!);var nLayer=Layer(nativePx,worldPx,W,H);var rLayer=Layer(rifPx,worldPx,W,H);
   stats["RiflePivot"]=new{NativeCentroid=new[]{nLayer.X,nLayer.Y},OffsetCentroid=new[]{rLayer.X,rLayer.Y}};Require(rLayer.Y<nLayer.Y-3,$"A Rifle pivot offset (Forward 6, Up 3 cm) raises the drawn rifle on screen (layer centroid y {nLayer.Y:0} → {rLayer.Y:0} px)");
   // Weapon follows camera off, rendered: same hand-held camera and world, only the weapon layer moves (with the world, measured on the CPU)
   var hhOn=PovFeelSettings.Default.With("Handheld.Amount",2).With("Handheld.Rotation",1);w.SetPovFeelForChecks(hhOn);await Settle();var onF=w.Current!;
   w.SetPovFeelForChecks(hhOn.With("Handheld.WeaponFollows",0));await Settle();var offF=w.Current!;
   var onWorld=await Raster(onF,false);var offWorld=await Raster(offF,false);var onPx=await Raster(onF);var offPx=await Raster(offF);var offAgain=await Raster(w.PovFrame(sp,st));
   var onL=Layer(onPx,onWorld,W,H);var offL=Layer(offPx,offWorld,W,H);
   // the world's screen motion at the follows-on layer centroid (CPU; the steady camera is the native one); the layer is clipped by the frame edge
   var at=new Vector(onL.X-W/2d,onL.Y-H/2d);var worldShift=WorldScreen(offF.Camera,Ray(native.Camera,at,1000))-at;
   stats["WeaponFollowsOffRender"]=new{HandheldDeg=new[]{offF.Camera.Yaw-native.Camera.Yaw,offF.Camera.Pitch-native.Camera.Pitch,offF.Camera.Roll-native.Camera.Roll},FollowsOnCentroid=new[]{onL.X,onL.Y},FollowsOffCentroid=new[]{offL.X,offL.Y},CentroidShiftPx=new[]{offL.X-onL.X,offL.Y-onL.Y},WorldShiftAtCentroidPx=new[]{worldShift.X,worldShift.Y},ChangedPixels=offPx.Where((_,i)=>i%4==0&&!Same(offPx,onPx,i)).Count()};
   Require(offF.Camera==onF.Camera&&onF.Camera!=native.Camera&&offWorld.SequenceEqual(onWorld)&&!offPx.SequenceEqual(onPx)&&offAgain.SequenceEqual(offPx),$"Weapon follows camera off, rendered: the hand-held camera and the world render are those of follows on, only the weapon layer moves (centroid {onL.X:0},{onL.Y:0} → {offL.X:0},{offL.Y:0} px), and a second export is byte-identical");
   // the drawn layer moves with the world: its centroid shift is close to the world's shift there (follows on, the control, would not move:
   // an error of the whole world shift); not exact, because the layer is clipped by the frame edge and the two lenses differ off axis
   var layerShift=new Vector(offL.X-onL.X,offL.Y-onL.Y);var shiftError=(layerShift-worldShift).Length;
   Require(worldShift.Length>2&&shiftError<.35*worldShift.Length,$"The rendered weapon layer moves with the world: centroid shift {layerShift.X:0.0},{layerShift.Y:0.0} px against the world's {worldShift.X:0.0},{worldShift.Y:0.0} px there (error {shiftError:0.0} px; follows on would be {worldShift.Length:0.0} px)");
   // mirror in pixels: the full frame and a viewmodel-only render against the flipped native render, with a no-winding-fix control
   w.SetPovFeelForChecks(PovFeelSettings.Default.With("Viewmodel.Hand",1));await Settle();var leftF=w.Current!;var leftPx=await Raster(leftF);var lLayer=Layer(leftPx,worldPx,W,H);
   stats["Mirror"]=new{NativeCentroidX=nLayer.X,LeftCentroidX=lLayer.X};Require(nLayer.X>W/2+40&&lLayer.X<W/2-40&&Math.Abs((W-1-lLayer.X)-nLayer.X)<60,$"Left-handed: the drawn weapon moves to the left half, mirroring the right-handed layer (centroid x {nLayer.X:0} → {lLayer.X:0} px)");
   var nativeModel=w.Gpu.ViewmodelContent is { } vmc&&PovFeelModels.TryUnwrap(vmc,out var inner,out _)?inner:null;Require(nativeModel is not null&&PovFeelModels.Mirrored(w.Gpu.ViewmodelContent),"The viewport draws the mirrored wrapper of the native model");
   var solo=await w.Gpu.CaptureViewmodelTransparencyForChecksAsync(nativeModel!,256,256,CancellationToken.None);var mirroredSolo=await w.Gpu.CaptureViewmodelTransparencyForChecksAsync(w.Gpu.ViewmodelContent!,256,256,CancellationToken.None);
   GpuWorldRenderer.ViewmodelWindingFix=false;byte[] controlSolo;try{controlSolo=await w.Gpu.CaptureViewmodelTransparencyForChecksAsync(w.Gpu.ViewmodelContent!,256,256,CancellationToken.None);}finally{GpuWorldRenderer.ViewmodelWindingFix=true;}
   var flipped=FlipX(solo,256,256);var good=Compare(mirroredSolo,flipped);var bad=Compare(controlSolo,flipped);
   static IEnumerable<GeometryModel3D> Parts(Model3D m)=>m is Model3DGroup g?g.Children.SelectMany(Parts):m is GeometryModel3D x?[x]:[];var parts=Parts(nativeModel!).ToArray();var culled=parts.Count(x=>x.BackMaterial is null);
   stats["MirrorSolo"]=new{WithFix=new{good.IoU,good.Mad,good.Covered},WithoutWindingFix=new{bad.IoU,bad.Mad,bad.Covered},Parts=parts.Length,BackFaceCulledParts=culled};
   SavePng(Bitmap(solo,256,256),Path.Combine(root,"mirror-native-solo.png"));SavePng(Bitmap(mirroredSolo,256,256),Path.Combine(root,"mirror-left-solo.png"));SavePng(Bitmap(controlSolo,256,256),Path.Combine(root,"mirror-left-no-winding-fix-solo.png"));
   Require(good.IoU>.97&&good.Mad<6&&(bad.Mad>good.Mad*2||bad.IoU<good.IoU-.03),$"Mirror correctness: the left-handed viewmodel equals the flipped right-handed render (coverage {good.IoU:P1}, mean error {good.Mad:0.0}/255) with winding, normals and lighting intact; without the winding fix it is visibly wrong ({bad.IoU:P1}, {bad.Mad:0.0}/255)");
   // ---- screenshots: default / walk bob + look sway mid-strafe / left-handed / wide weapon FOV, raster and path traced
   var shows=new (string Name,string Label,PovFeelSettings S)[]{("default","Default (native)",PovFeelSettings.Default),("bob-sway","Walk bob 200% + look sway 150%",Showcase(PovFeelSettings.Default)),("left-handed","Left-handed",PovFeelSettings.Default.With("Viewmodel.Hand",1)),("wide-fov","Weapon FOV 100°",PovFeelSettings.Default.With("Viewmodel.Fov",100))};
   var shotTime=st;var tiles=new List<(string Label,byte[] Raster,byte[] Traced)>();const int TW=960,TH=540;const int Spp=48;var traceTimes=new List<double>();
   foreach(var (name,label,s) in shows)
   {
    w.SetPovFeelForChecks(s);w.SeekTo(shotTime);await Settle();var f=w.Current!;
    var r=await w.Gpu.CaptureExportFrameAsync(f,TW,TH,CancellationToken.None,includeFirstPersonOverlay:true);CrosshairRaster.Draw(r,TW,TH,CrosshairStyle.ValorantDefault);
    var clock=System.Diagnostics.Stopwatch.StartNew();var tr=await w.Gpu.CapturePathTracedFrameAsync(f,TW,TH,Spp,null,true);traceTimes.Add(clock.Elapsed.TotalSeconds);CrosshairRaster.Draw(tr,TW,TH,CrosshairStyle.ValorantDefault);
    SavePng(Bitmap(r,TW,TH),Path.Combine(root,$"raster-{name}.png"));SavePng(Bitmap(tr,TW,TH),Path.Combine(root,$"traced-{name}.png"));tiles.Add((label,r,tr));
   }
   stats["Screenshots"]=new{Player=sp,match.Players[sp].Label,TimeMs=shotTime,Width=TW,Height=TH,TracedSamples=Spp,TraceSeconds=traceTimes};
   Require(!tiles[1].Raster.SequenceEqual(tiles[0].Raster)&&!tiles[1].Traced.SequenceEqual(tiles[0].Traced)&&!tiles[2].Traced.SequenceEqual(tiles[0].Traced)&&!tiles[3].Traced.SequenceEqual(tiles[0].Traced),"Bob/sway, left-handed and wide weapon FOV change both the raster and the path-traced viewmodel");
   w.SetPovFeelForChecks(PovFeelSettings.Default);await Settle();var tracedNative=await w.Gpu.CapturePathTracedFrameAsync(w.Current!,TW,TH,Spp,null,true);CrosshairRaster.Draw(tracedNative,TW,TH,CrosshairStyle.ValorantDefault);
   Require(tracedNative.SequenceEqual(tiles[0].Traced),"The path tracer is deterministic: a second default-settings trace is byte-identical");
   await SheetAsync(root,tiles,TW,TH,match.Players[sp].Label,shotTime);
   // ---- renders, proofs, persistence
   w.SetPovFeelForChecks(Showcase(PovFeelSettings.Default));await Settle();var pov=await w.RenderPovAsync(st-60,st+60,true);Require(pov is not null,"Player POV render with POV feel completes");
   using(var proof=JsonDocument.Parse(File.ReadAllText(Path.Combine(pov!,"proof.json")))){var e=proof.RootElement.GetProperty("PovFeel");Require(e.GetProperty("Kind").GetString()=="authored_pov_feel_presentation"&&e.GetProperty("Settings").GetProperty("Bob.Walk.Amount").GetDouble()==2&&!proof.RootElement.TryGetProperty("SmoothView",out _),"Its proof labels the frames authored POV feel and lists the changed channels");}
   var again=await w.RenderPovAsync(st-60,st+60,true);Require(again is not null&&Directory.GetFiles(pov!,"frame-*.png").Order().Select(File.ReadAllBytes).Zip(Directory.GetFiles(again!,"frame-*.png").Order().Select(File.ReadAllBytes)).All(x=>x.First.SequenceEqual(x.Second)),"Rendering the same range twice gives byte-identical PNGs");
   w.Timeline.SetWorkArea(new ReplayWorkArea(st-40,st+40),true);var area=await w.RenderSequenceAsync(false,true);Require(area is not null,"Work-area Player render (PNG sequence) with POV feel completes");
   using(var proof=JsonDocument.Parse(File.ReadAllText(Path.Combine(area!,"proof.json"))))Require(proof.RootElement.TryGetProperty("PovFeel",out _),"Its proof carries the POV feel label");
   Require(w.SaveProject(),"The project saves");var reopened=CineProjectStore.Read(session.PathName,match.DurationMs).PovFeel;Require(reopened is not null&&PovFeelSettings.FromStored(reopened).Equals(Showcase(PovFeelSettings.Default)),"POV feel channels persist in the saved project");
   // ---- studio screenshots: Properties with the POV feel sections and the pivot marker
   w.SetPovFeelForChecks(Showcase(PovFeelSettings.Default).With("Handheld.Amount",.6).With("Recoil.ViewmodelKick",1.4).With("Viewmodel.Fov",76));Find<CheckBox>(w).Single(c=>c.Name=="PovShowPivot").IsChecked=true;w.ProgressOverlay.Hide();w.SeekTo(st);w.Dispatch(KeyAction.FitTimeline);await Settle();
   var expectMarker=PivotMarker.Place(w.Current!.Feel!.Pivot,GeneralPovWeapon.ViewmodelFov(w.Current!),w.PivotMarkerForChecks.ActualWidth,w.PivotMarkerForChecks.ActualHeight);stats["PivotMarker"]=new{Position=w.PivotMarkerForChecks.Position?.ToString(Inv),w.PivotMarkerForChecks.OffFrame};
   Require(w.PivotMarkerForChecks.Position is { } pm&&expectMarker is { } em&&pm==em.At&&pm.X>w.PivotMarkerForChecks.ActualWidth/2,$"Show pivot marker draws the rifle's pivot right of centre with the viewmodel lens{(w.PivotMarkerForChecks.OffFrame?" (the grip is below the frame, so it is pinned to the edge with an arrow)":"")}");
   var scroller=Find<ScrollViewer>(w).Single(s=>s.Name=="PropertiesScroller");var motionSection=Find<Expander>(w).Single(e=>e.Name=="PovMotionSection");
   foreach(var e in Find<Expander>(w).Where(e=>e.Name is "CameraTransformSection" or "CameraNavigationSection"))e.IsExpanded=false;w.UpdateLayout();scroller.ScrollToVerticalOffset(motionSection.TranslatePoint(new Point(0,0),(UIElement)scroller.Content).Y-4);w.UpdateLayout();await Settle();
   await DollyVerification.CaptureAsync(w,Path.Combine(root,"studio-pov-feel-motion-weapon.png"));
   var viewSection=Find<Expander>(w).Single(e=>e.Name=="PovViewmodelSection");scroller.ScrollToVerticalOffset(viewSection.TranslatePoint(new Point(0,0),(UIElement)scroller.Content).Y-180);w.UpdateLayout();await Settle();
   await DollyVerification.CaptureAsync(w,Path.Combine(root,"studio-pov-feel-viewmodel.png"));
   w.SetPovFeelForChecks(PovFeelSettings.Default);await Settle();var offPov=await w.RenderPovAsync(st-30,st+30,true);
   using(var proof=JsonDocument.Parse(File.ReadAllText(Path.Combine(offPov!,"proof.json"))))Require(!proof.RootElement.TryGetProperty("PovFeel",out _),"With POV feel at the defaults the POV proof has no PovFeel block");
   Require(w.Current==GeneralPovWeapon.ForPresentation(w.ClipForChecks.SeekPov(match,sp,st,w.PlayerCameraFov)),"With POV feel at the defaults the Player view is the unchanged recorded presentation");
  }
  finally{w.AbortOpen();}
 }
 // Review sheet: raster (top) and path traced (bottom) at the same moment for the four configurations.
 static Task SheetAsync(string root,List<(string Label,byte[] Raster,byte[] Traced)> tiles,int tw,int th,string player,long t)
 {
  const double S=.5;var cw=tw*S;var ch=th*S;var width=(int)(20+tiles.Count*(cw+12));var height=(int)(60+2*(ch+40)+20);var v=new DrawingVisual();var ui=new Typeface("Segoe UI");
  FormattedText T(string s,double size,Brush brush)=>new(s,Inv,FlowDirection.LeftToRight,ui,size,brush,1);
  using(var dc=v.RenderOpen())
  {
   dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(24,24,24)),null,new Rect(0,0,width,height));var muted=new SolidColorBrush(Color.FromRgb(150,150,150));
   dc.DrawText(T($"POV feel · {player} · {t/1000d:0.000} s · mid-strafe rifle · raster (top) and path traced (bottom)",17,Brushes.Gainsboro),new Point(20,16));
   for(var i=0;i<tiles.Count;i++)
   {
    var x=20+i*(cw+12);dc.DrawText(T(tiles[i].Label,13,muted),new Point(x,48));dc.DrawImage(Bitmap(tiles[i].Raster,tw,th),new Rect(x,68,cw,ch));
    dc.DrawText(T(tiles[i].Label+" · traced",13,muted),new Point(x,68+ch+12));dc.DrawImage(Bitmap(tiles[i].Traced,tw,th),new Rect(x,68+ch+32,cw,ch));
   }
  }
  var bmp=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);bmp.Render(v);SavePng(bmp,Path.Combine(root,"pov-feel-review.png"));return Task.CompletedTask;
 }
}
