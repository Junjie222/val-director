using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

internal static class GeneralPovWeaponVerification
{
 internal static void Run(string root)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Weapon verification output must be new.");
  Directory.CreateDirectory(root);var checks=new List<string>();void Check(bool ok,string label){if(!ok)throw new InvalidDataException("Failed: "+label);checks.Add(label);}
  var classes=new(string Equipment,string Code)[]{("Vandal","AK"),("Classic","BasePistol"),("Compact Pistol","Compact"),("Phantom","Carbine"),("Bulldog","Burst"),("Warden","BattleRifle"),("LightMachineGun","LMG"),("DMR","DMR"),("Ghost","Luger"),("Sheriff","Revolver"),("Shorty","Slim"),("Operator","Boltsniper"),("Marshal","Leversniper"),("Spectre","MP5"),("Ability_Melee_Base","Melee")};
  ReplayFrame Frame(string equipment)=>new(200000,new(0,0,0,0,0,0,103),-1,-1,false,false,"recorded POV camera only",equipment,"pov_camera_only","recorded_camera",false,false,PovKind.CameraOnly,0,658);
  var rows=new List<object>();var cells=new List<(string Label,Model3DGroup Model)>();
  foreach(var (equipment,code) in classes)
  {
   Check(GeneralPovWeapon.EquipmentCode(equipment)==code&&GeneralPovWeapon.EquipmentCode(equipment+" (cosmetic unverified)")==code&&GeneralPovWeapon.Supports(equipment),equipment+" selects only its matching manifest class "+code);
   var raw=GeneralPovWeapon.GetModel(code);Check(raw is not null&&raw.Children.Count>0&&raw.IsFrozen,code+" has a frozen, hash-verified source model");
   var f=Frame(equipment);var shown=GeneralPovWeapon.ForPresentation(f);Check(shown.FirstPersonWeapon&&shown.AnimationRule==GeneralPovWeapon.Rule&&shown.Pov==f.Pov&&shown.Camera==f.Camera&&shown.Magazine==-1&&shown.Reserve==-1&&shown.Player==f.Player&&shown.PovCharacterGuid==f.PovCharacterGuid,code+" presentation adds the weapon while keeping source POV, camera, identity and unknown ammo");
   Check(shown.MotionEvidence.Contains("reconstructed",StringComparison.Ordinal)&&shown.MotionEvidence.Contains("unverified",StringComparison.Ordinal),code+" reconstruction and unverified skin/hands/phase are explicit");
   var pose=GeneralPovWeapon.Sample(shown)??throw new InvalidDataException(code+" has no presentation model");
   Check(ReferenceEquals(pose,GeneralPovWeapon.Sample(shown))&&ReferenceEquals(raw,GeneralPovWeapon.GetModel(code)),code+" reuses cached immutable geometry across seeks");
   var bounds=pose.Bounds;var points=Points(pose,Transform3D.Identity).ToArray();var tanH=Math.Tan(103*Math.PI/360);var tanV=tanH*9/16;
   var visible=points.Count(p=>p.X>.05&&p.X<1000&&Math.Abs(p.Y/p.X)<tanH&&Math.Abs(p.Z/p.X)<tanV);
   Check(!bounds.IsEmpty&&points.Length>100&&visible>=50&&visible>points.Length*.05,code+" places source geometry inside the 103-degree 16:9 POV frustum ("+visible+"/"+points.Length+" vertices)");
   var rawPoints=Points(raw!,Transform3D.Identity).ToArray();var rawMaxX=rawPoints.Max(p=>p.X);var rawMinX=rawPoints.Min(p=>p.X);
   Check(code=="Melee"?rawMaxX>0&&rawMinX<0:rawMaxX>10&&rawMaxX>rawMinX,code+" source forward axis is +X; local model stays in centimetres");
   Check(GeneralPovWeapon.SequenceName(shown)==code+"DefaultPoseReconstructed",code+" reports a reconstructed class pose sequence");
   rows.Add(new{Equipment=equipment,Code=code,Vertices=points.Length,VisibleVertices=visible,Bounds=new{bounds.X,bounds.Y,bounds.Z,bounds.SizeX,bounds.SizeY,bounds.SizeZ},RawForwardMinCm=rawMinX,RawForwardMaxCm=rawMaxX});
   cells.Add((equipment=="Ability_Melee_Base"?"Melee":equipment,pose));
  }
  foreach(var equipment in new[]{"Ability_E_Aggrobot_DiscTurret","BombEquippable","Bomb_Defuser","Equippable_Unarmed","unknown",""})
  {var f=Frame(equipment);Check(!GeneralPovWeapon.Supports(equipment)&&GeneralPovWeapon.Sample(f) is null&&GeneralPovWeapon.ForPresentation(f)==f,equipment+" never substitutes a gun");}
  var dead=Frame("Vandal") with{Pov=PovKind.None};Check(ReferenceEquals(dead,GeneralPovWeapon.ForPresentation(dead)),"Dead / no-POV frames keep no weapon, despite the last equipment identity");
  var strict=Frame("AK") with{FirstPersonWeapon=true,Pov=PovKind.CameraAndWeapon,AnimationRule="strict_segmented",Magazine=24,Reserve=50};Check(ReferenceEquals(strict,GeneralPovWeapon.ForPresentation(strict)),"Strict original recorder frame remains exactly the same object");
  // Exercise the source-pose APIs without loading the map or opening any window. Loaders only use these source materials.
  var clip=ReplayClip.Load(ReplayClip.DataDirectory);var original=new GltfScene();var matte=new DiffuseMaterial(Brushes.Gray);matte.Freeze();
  for(var i=0;i<3;i++){var part=new GeometryModel3D{Material=matte};part.Freeze();original.CameraRelativeModel.Children.Add(part);}
  original.ReplayAnimation=ViewmodelAnimation.Load(clip.AnimationDataPath,original,clip.ShotTimesMs);
  original.ReplayBasePistol=BasePistolViewmodel.Load(ReplayClip.DataDirectory,original);original.ReplayAk=AkViewmodel.Load(ReplayClip.DataDirectory,original,clip.AkShotTimesMs);
  foreach(var equipment in new[]{"Vandal","Classic","Compact Pistol"})
  {
   var f=GeneralPovWeapon.ForPresentation(Frame(equipment));var model=GeneralPovWeapon.Sample(f,original);var code=GeneralPovWeapon.EquipmentCode(equipment);
   Check(model is {Children.Count:>0}&&model.IsFrozen&&!model.Bounds.IsEmpty&&GeneralPovWeapon.SequenceName(f)==code+"DefaultPoseReconstructed",equipment+" uses its matching original camera rig at 200 s without a recorder-window seek");
   var sourcePoints=Points(model!,Transform3D.Identity).ToArray();var tanH=Math.Tan(103*Math.PI/360);var tanV=tanH*9/16;
   Check(sourcePoints.Count(p=>p.X>.05&&p.X<1000&&Math.Abs(p.Y/p.X)<tanH&&Math.Abs(p.Z/p.X)<tanV)>100,equipment+" original camera rig remains visible inside the 103-degree POV frustum");
  }
  var image=Path.Combine(root,"reconstructed-weapons-103fov.png");Sheet(cells,image);Check(File.Exists(image)&&new FileInfo(image).Length>1000,"All 15 inferred raw gun placements render to a CPU contact sheet with no windows");
  File.WriteAllText(Path.Combine(root,"verification.json"),JsonSerializer.Serialize(new{Passed=true,Checks=checks,ManifestSha256=GeneralPovWeapon.ManifestSha256,Rows=rows,ContactSheet=Path.GetFileName(image),ContactSheetSha256=ProjectSession.Hash(image),Scope="CPU model and presentation verification; default-class source bind meshes and placement inferred; no live GPU or game proof."},new JsonSerializerOptions{WriteIndented=true}));
 }
 static IEnumerable<Point3D> Points(Model3D node,Transform3D outer)
 {
  var transform=new Transform3DGroup();transform.Children.Add(node.Transform);transform.Children.Add(outer);
  if(node is GeometryModel3D{Geometry:MeshGeometry3D mesh})foreach(var point in mesh.Positions)yield return transform.Transform(point);
  else if(node is Model3DGroup group)foreach(var child in group.Children)foreach(var point in Points(child,transform))yield return point;
 }
 static void Sheet(IReadOnlyList<(string Label,Model3DGroup Model)> cells,string path)
 {
  const int w=384,h=240,cols=3;var sheet=new DrawingVisual();using(var dc=sheet.RenderOpen())
  {
   dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(28,29,32)),null,new Rect(0,0,w*cols,h*5));
   for(var i=0;i<cells.Count;i++)
   {
    var cell=cells[i];var view=new Viewport3D{Width=w,Height=216,ClipToBounds=true,Camera=new PerspectiveCamera(new(0,0,0),new(1,0,0),new(0,0,1),103){NearPlaneDistance=.05,FarPlaneDistance=1000}};
    var world=new Model3DGroup();world.Children.Add(new AmbientLight(Color.FromRgb(140,140,140)));world.Children.Add(new DirectionalLight(Color.FromRgb(160,160,160),new(-1,1,-1)));world.Children.Add(cell.Model);view.Children.Add(new ModelVisual3D{Content=world});
    view.Measure(new(w,216));view.Arrange(new Rect(0,0,w,216));view.UpdateLayout();var bmp=new RenderTargetBitmap(w,216,96,96,PixelFormats.Pbgra32);bmp.Render(view);
    var x=(i%cols)*w;var y=(i/cols)*h;dc.DrawImage(bmp,new Rect(x,y+24,w,216));var text=new FormattedText(cell.Label+" - inferred pose",System.Globalization.CultureInfo.InvariantCulture,FlowDirection.LeftToRight,new Typeface("Segoe UI"),13,Brushes.Gainsboro,1);dc.DrawText(text,new(x+12,y+4));
    dc.DrawLine(new Pen(new SolidColorBrush(Color.FromRgb(75,77,81)),1),new(x,y+h),new(x+w,y+h));
   }
  }
  var result=new RenderTargetBitmap(w*cols,h*5,96,96,PixelFormats.Pbgra32);result.Render(sheet);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(result));NativeStage.WriteAtomicFile(path,encoder.Save);
 }
}
