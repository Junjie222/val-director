using System.Numerics;
using System.Windows.Media;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// What a player sees while aiming: where the sight sits, the picture of a scope, and the moments a check takes its pictures at. Made-up guns and times.
public static class AimViewVerification
{
 public static IReadOnlyList<string> Run()
 {
  var lines=new List<string>();void Require(bool ok,string name){if(!ok)throw new InvalidDataException(name);lines.Add(name);}
  // ---- the sight line
  var sight=new Vector3(.2f,-.031f,.012f);Vector3 At(double ads)=>Vector3.Transform(sight,AimView.Onto(sight,ads));
  Require(At(1) is{X:.2f,Y:0,Z:0}&&At(0)==sight&&Math.Abs(At(.5).Y+.0155f)<1e-6&&At(.5).X==.2f,"The sight comes to the middle of the picture in step with the aim, at its own distance");
  var beside=new AimView.Line(new Point3D(20,.5,0),false,"made up");Require(beside.Off(90) is>.0124 and<.0126&&beside.Off(15) is>.09&&new AimView.Line(new Point3D(20,0,0),false,"").Off(70)==0&&new AimView.Line(null,false,"").Off(70) is null&&new AimView.Line(new Point3D(-3,0,0),false,"").Off(70) is null,"How far a sight is off counts more through a narrow lens; a gun without an aiming point has no number");
  // ---- which guns have a scope, and from when
  Require(new[]{"BattleRifle","Leversniper","DoubleSniper","Boltsniper",HavenChamber.TourDeForce}.All(AimView.IsScoped)&&!new[]{"AK","Carbine","Burst","DMR","MP5","Vector","LMG","HMG","BasePistol",HavenChamber.Headhunter,"",null}.Any(AimView.IsScoped),"Five guns have a scope; the others keep their sight in view");
  Require(!AimView.Scoped("Boltsniper",.8)&&AimView.Scoped("Boltsniper",.9)&&AimView.Scoped("BattleRifle",.8)&&!AimView.Scoped("BattleRifle",.7)&&!AimView.Scoped("AK",1)&&AimView.Scoped("NewRifle",.6,.6)&&!AimView.Scoped("BattleRifle",.8,.85),"The scope picture comes late in the zoom, and only for those guns");
  // ---- the scope picture
  foreach(var fov in new[]{5d,15,41.2,70})
  {
   var ring=AimView.Ring(fov);bool Dark(double x,double y)=>PovSightVerification.Ray(ring,fov,(int)(960+x*960),(int)(540+y*960)).Length>0;
   Require(AimView.Middle(ring,fov).Covered==0&&!Dark(0,.45)&&!Dark(.45,0)&&Dark(.6,0)&&Dark(.999,0)&&Dark(.999,.56)&&Dark(-.999,-.56)&&Dark(0,.55),"The view through a scope is open in the middle and dark to the corners at "+fov.ToString(System.Globalization.CultureInfo.InvariantCulture)+" degrees");
   Require(PovSightVerification.Ray(ring,fov,960,540+(int)(960*1.7)).Length>0,"The dark reaches past an upright picture too");
  }
  // ---- what covers the middle
  static GeometryModel3D Plate(double x,double half,Color colour,double beside=0){var mesh=new MeshGeometry3D{Positions=[new(x,beside-half,-half),new(x,beside+half,-half),new(x,beside+half,half),new(x,beside-half,half)],TriangleIndices=[0,1,2,0,2,3]};return new(mesh,new DiffuseMaterial(new SolidColorBrush(colour)));}
  static Model3DGroup Of(params GeometryModel3D[] parts){var g=new Model3DGroup();foreach(var p in parts)g.Children.Add(p);return g;}
  Require(AimView.Middle(Of(Plate(30,5,Colors.White),Plate(12,5,Colors.White)),50) is{Rays:9,Covered:9,NearestCm:12},"A lens that hides the target is found, with its distance");
  Require(AimView.Middle(Of(Plate(12,5,Color.FromArgb(90,255,255,255))),50) is{Covered:0,NearestCm:null}&&AimView.Middle(Of(Plate(12,1,Colors.White,4)),50).Covered==0&&AimView.Middle(Of(Plate(-12,5,Colors.White)),50).Covered==0,"See-through glass, a part beside the middle and one behind the eye cover nothing");
  var moved=Of(Plate(12,1,Colors.White,4));moved.Transform=new TranslateTransform3D(0,-4,0);Require(AimView.Middle(moved,50).Covered==9,"A moved gun is looked at where it is shown");
  // ---- the match check
  var log=new HealthLog();SightRules.Look(log,1000,0,"Agent","Warden",.002,new(9,0,null));Require(log.Rows().Length==0,"A sight on the crosshair with a clear view is right");
  SightRules.Look(log,2000,0,"Agent","Warden",.03,new(9,4,8.5));SightRules.Look(log,3000,0,"Agent","Warden",.03,new(9,4,8.5));SightRules.Look(log,4000,0,"Agent","Ghost",null,new(9,0,null));
  Require(log.Rows().Select(r=>(r.Rule,r.Subject)).Order().SequenceEqual([("sight-cover","Warden"),("sight-line","Warden")]),"A sight beside the crosshair and a covered view are one fault each for a gun");
  // ---- a gun an ability gives: its own aiming point, zoom and aimed hands
  using(var given=System.Text.Json.JsonDocument.Parse("""{"rig":{"code":"MadeGun","sight":{"bone":"Rail","translation_ue_cm":[-5,1,4]}},"bare":{"code":"Bow"},"broken":{"sight":{"bone":"Rail","translation_ue_cm":[1,2]}},"zoom_levels":[{"world_fov":41.2,"first_person_fov":5}]}""")))
  {
   var root=given.RootElement;Require(PovRigAnimation.OwnSight(root.GetProperty("rig")) is{Bone:"Rail",Point:{X:-.05f,Y:.04f,Z:.01f}}&&PovRigAnimation.OwnSight(root.GetProperty("bare")) is null&&PovRigAnimation.OwnSight(root.GetProperty("broken")) is null,"The gun of an ability names its aiming point; a bow and an incomplete entry have none");
   Require(RecordedAim.ReadLevels(root) is[var step]&&step==new RecordedAim.Lens(41.2,5)&&RecordedAim.ReadLevels(root.GetProperty("bare")).Length==0,"and how far it zooms");
  }
  AbilityViewmodels.Pose held=new("ref","idle",0,null,null,null,null,0,true,null,[],[],"idle","made up");var aimed=AbilityViewmodels.WithAim(held,new Dictionary<string,string>{["arms_reference"]="ref",["arms_aim"]="up",["arms_aim_walk"]="up_walk"});
  Require(aimed is{ArmsAim:"up",ArmsAimWalk:"up_walk",ArmsAimRun:null,ArmsIdle:"idle"}&&AbilityViewmodels.WithAim(held,new Dictionary<string,string>{["arms_reference"]="ref"}).ArmsAim is null,"Its hands come up to the eye only where the game has that pose");
  // ---- the dot
  var dot=CrosshairRaster.Sprite(1920,1080,CrosshairStyle.ScopeDot);Require(dot is{Width:4,Height:4,X:958,Y:538,LinePx:16,OutlinePx:0}&&dot.Pixels.Span[2]>150&&dot.Pixels.Span[0]==0,"The dot of a scope is small, red and in the middle");
  Moments(Require);return lines;
 }
 static void Moments(Action<bool,string> require)
 {
  AimMoments.Aim Aim(string gun,int level,long from,long to,int player=0)=>new(player,gun,"/Game/Test/"+gun,level,from,to);IReadOnlyList<AimMoments.Moment> Of(AimMoments.Aim[] aims,long[]? shots=null,Func<int,long,long,bool>? busy=null)=>AimMoments.Of(aims,_=>shots??[],busy??((_,_,_)=>false));
  require(Of([Aim("A",1,1000,1700),Aim("A",1,5000,9000),Aim("A",2,9000,10000)]) is[{Gun:"A",Level:1,TimeMs:7250,AimedMs:5000},{Level:2,TimeMs:9750}],"One moment for each gun and zoom step, in the longest aim; a short one is not taken");
  require(Of([Aim("A",1,0,5000)],[600,3000]) is[{TimeMs:2050}]&&Of([Aim("A",1,0,2000)],[700,1200,1700]).Count==0,"A moment stays clear of shots");
  require(Of([Aim("A",1,0,5000),Aim("A",1,10000,12000,1)],null,(player,_,_)=>player==0) is[{Player:1,TimeMs:11250}],"A moment stays clear of reloads and draws");
 }
}
