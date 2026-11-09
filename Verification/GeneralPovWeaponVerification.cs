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
  // The census is emitted from current native base PrimaryAssets, not the guns that happened to occur in one replay.
  var povRoot=PovRigAnimation.DataDirectory;
  using var manifest=JsonDocument.Parse(ActorFixtureCatalog.ReadVerified(Path.Combine(povRoot,"pov-manifest.json"),PovRigAnimation.ManifestSha256,16<<20));
  var census=manifest.RootElement.TryGetProperty("base_weapon_catalog",out var catalogPin);string? catalogSha=null;
  var classes=new List<(string Name,string Code,string Category,string[] Aliases)>();
  if(census)
  {
   var catalogPath=ReplayPacks.Inside(povRoot,catalogPin.GetProperty("file").GetString()!);catalogSha=catalogPin.GetProperty("sha256").GetString();
   using var catalog=JsonDocument.Parse(ActorFixtureCatalog.ReadVerified(catalogPath,catalogSha!,1<<20));var inventory=catalog.RootElement;
   Check(inventory.GetProperty("schema").GetString()=="mvm-native-base-weapon-catalog/1"&&inventory.GetProperty("current_native_roster_census_complete").GetBoolean(),"Current native base-weapon census is complete and pinned");
   foreach(var c in inventory.GetProperty("weapons").EnumerateArray())classes.Add((c.GetProperty("name").GetString()!,c.GetProperty("code").GetString()!,c.GetProperty("category").GetString()!,c.GetProperty("aliases").EnumerateArray().Select(a=>a.GetString()!).ToArray()));
  }
  else
  {
   // No roster census is staged: cover exactly the classes the pinned static manifest ships. The report records
   // CensusComplete=false, so this run never stands in for whole-roster coverage.
   using var staged=JsonDocument.Parse(ActorFixtureCatalog.ReadVerified(Path.Combine(GeneralPovWeapon.DataDirectory,"weapons-manifest.json"),GeneralPovWeapon.ManifestSha256,1<<20));
   foreach(var w in staged.RootElement.GetProperty("weapons").EnumerateArray()){var staticCode=w.GetProperty("code").GetString()!;classes.Add((staticCode,staticCode,staticCode=="Melee"?"Melee":"Gun",new[]{staticCode,w.GetProperty("class_path").GetString()!.Split('/')[^1]}));}
  }
  Check(classes.Count>0&&classes.Select(c=>c.Code).Distinct().Count()==classes.Count,"Native base types are unique; cosmetics and abilities are not counted as base guns");
  Check(classes.Count(c=>c.Category=="Melee")==1,"Exactly one base melee class is covered");
  var match=MatchData.LoadBundled();var library=PovRigAnimation.LoadBundled();
  var person=match.Players.First(p=>match.AliveIntervals(p.Index).Any(a=>a.End-a.Start>2000));var interval=match.AliveIntervals(person.Index).First(a=>a.End-a.Start>2000);var time=interval.Start+1000;
  ReplayFrame Frame(string equipment)=>new(time,new(0,0,0,0,0,0,103),-1,-1,false,false,"synthetic all-base-weapon compatibility fixture",equipment,"pov_camera_only","synthetic_fixture",false,false,PovKind.CameraOnly,person.Index,person.CharacterGuid);
  var rows=new List<object>();var cells=new List<(string Label,Model3DGroup Model)>();
  foreach(var item in classes)
  {
   var name=item.Name;var code=item.Code;
   foreach(var alias in item.Aliases)
    Check(GeneralPovWeapon.EquipmentCode(alias)==code&&GeneralPovWeapon.EquipmentCode(alias+" (cosmetic unverified)")==code,alias+" maps to only its source native class "+code);
   Check(GeneralPovWeapon.Supports(name),name+" has a registered static weapon");
   var raw=GeneralPovWeapon.GetModel(code);Check(raw is {Children.Count:>0}&&raw.IsFrozen&&!raw.Bounds.IsEmpty,code+" has its hash-verified third-person base model");
   var frame=Frame(name);var pose=library.Sample(frame,"idle",0)??throw new InvalidDataException(code+" has no native own-agent arms plus base weapon idle");
   Check(pose.Info.Agent==person.AgentCodename&&pose.Info.Weapon==code&&pose.Info.ArmParts>0&&pose.Info.GunParts>0,code+" selects matching agent arms and the correct gun/melee geometry");
   var gunPoints=pose.Model.Children.Skip(pose.Info.ArmParts).SelectMany(p=>Points(p,Transform3D.Identity)).ToArray();
   var fov=GeneralPovWeapon.ViewmodelFov(frame);var tanH=Math.Tan(fov*Math.PI/360);var tanV=tanH*9/16;
   var visible=gunPoints.Count(p=>p.X>.05&&p.X<1000&&Math.Abs(p.Y/p.X)<tanH&&Math.Abs(p.Z/p.X)<tanV);
   Check(gunPoints.Length>100&&gunPoints.All(p=>double.IsFinite(p.X)&&double.IsFinite(p.Y)&&double.IsFinite(p.Z))&&visible>=50&&visible>gunPoints.Length*.05,code+" has finite gun geometry visible in its native POV lens, independently of visible arms");
   var grip=library.HeldGunInRightHand(person.AgentCodename,code);
   Check(code=="Melee"||grip is not null,code+" has its own finite native gun-to-right-hand registration (melee retains its existing R_WeaponPoint socket)");
   var states=new List<object>();
   foreach(var state in new[]{"idle","move","equip","fire","reload","ads_idle","unknown_native_action_fixture"})
   {
    var sample=library.Sample(frame,state,.1)??throw new InvalidDataException(code+" disappeared when optional state "+state+" was unavailable");
    Check(sample.Info.Weapon==code&&sample.Info.GunParts>0,code+" remains its own visible base weapon in "+state);
    states.Add(new{State=state,NativeArmsStatePresent=library.States(code).Contains(state),sample.Info.ArmClip,sample.Info.GunClip,Evidence="Absent optional state keeps matching base/idle presentation; no native action fidelity claim"});
   }
   var repeat=library.Sample(frame,"idle",0)!.Value;
   Check(Points(pose.Model,Transform3D.Identity).SequenceEqual(Points(repeat.Model,Transform3D.Identity)),code+" returns identical native geometry after reverse state seek");
   rows.Add(new{Name=name,Code=code,Category=item.Category,GunVertices=gunPoints.Length,VisibleGunVertices=visible,NativeViewmodelFov=fov,States=states,pose.Info.Evidence});cells.Add((name,pose.Model));
  }
  foreach(var equipment in new[]{"Ability_Smonk_E_MapTargetSmokeV2","Ability_Sequoia_4_Wave","BombEquippable","Bomb_Defuser","Equippable_Unarmed","unknown",""})
   Check(GeneralPovWeapon.EquipmentCode(equipment) is null&&!GeneralPovWeapon.Supports(equipment),equipment+" cannot reuse a stale last gun");
  var dead=Frame(classes[0].Name) with{Pov=PovKind.None};
  Check(library.Sample(dead) is null,"No POV means no invented held weapon");
  // Actual observations stay separate from synthetic all-type coverage, and retain ability-state suppression.
  using var matchJson=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(MatchData.DataDirectory,"match-data.json")));
  var observed=new List<object>();
  foreach(var player in matchJson.RootElement.GetProperty("players").EnumerateArray())
  foreach(var equipment in player.GetProperty("equipment").EnumerateArray().GroupBy(e=>e[2].GetString()).Select(g=>g.First()))
  {
   var label=equipment[2].GetString()!;var code=GeneralPovWeapon.EquipmentCode(label);if(code is null)continue;
   var at=equipment[0].GetInt64();var index=player.GetProperty("index").GetInt32();if(match.PovKindAt(index,at)==PovKind.None||match.PovCamera(index,at,103) is not{} camera)continue;
   var frame=new ReplayFrame(at,camera,-1,-1,false,false,"actual recorded equipment observation",label,"pov_camera_only","recorded_camera",false,false,PovKind.CameraOnly,index,player.GetProperty("character_guid").GetInt32());
   if(GeneralPovWeapon.AbilitySelector?.Invoke(frame) is not null)continue;
   var actual=library.Sample(frame);Check(actual is{} p&&p.Info.Weapon==code&&p.Info.GunParts>0,"Actual replay "+label+" remains its correct weapon for player "+index);
   observed.Add(new{Player=index,TimeMs=at,Label=label,Code=code,actual!.Value.Info.GunParts});
  }
  var image=Path.Combine(root,"all-base-weapons-native-idle.png");Sheet(cells,image);
  Check(File.Exists(image)&&new FileInfo(image).Length>1000,"Every current base class and melee receives an offscreen representative contact-sheet cell");
  File.WriteAllText(Path.Combine(root,"verification.json"),JsonSerializer.Serialize(new{Passed=true,Checks=checks,CensusComplete=census,BaseGunCount=classes.Count(c=>c.Category!="Melee"),MeleeCount=1,Rows=rows,ActualReplayObservations=observed,ContactSheet=Path.GetFileName(image),CatalogSha256=catalogSha,PovManifestSha256=PovRigAnimation.ManifestSha256,StaticManifestSha256=GeneralPovWeapon.ManifestSha256,Scope=(census?"Pinned current native roster":"Staged static-manifest classes only (no roster census; other base guns are not covered)")+", production base rig/idle and exact-class static model loading, native grip registration, optional-state no-empty-hands and offscreen WPF rendering. Synthetic all-type coverage is distinct from recorded observations. Generic third-person body motion, optional action clips, exact cosmetics and shaders may remain inferred or unavailable. Not live-game or GPU parity proof."},new JsonSerializerOptions{WriteIndented=true}));
 }
 static IEnumerable<Point3D> Points(Model3D node,Transform3D outer)
 {
  var transform=new Transform3DGroup();transform.Children.Add(node.Transform);transform.Children.Add(outer);
  if(node is GeometryModel3D{Geometry:MeshGeometry3D mesh})foreach(var point in mesh.Positions)yield return transform.Transform(point);
  else if(node is Model3DGroup group)foreach(var child in group.Children)foreach(var point in Points(child,transform))yield return point;
 }
 static void Sheet(IReadOnlyList<(string Label,Model3DGroup Model)> cells,string path)
 {
  const int w=384,h=240,cols=3;var rows=(cells.Count+cols-1)/cols;var sheet=new DrawingVisual();using(var dc=sheet.RenderOpen())
  {
   dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(28,29,32)),null,new Rect(0,0,w*cols,h*rows));
   for(var i=0;i<cells.Count;i++)
   {
    var cell=cells[i];var view=new Viewport3D{Width=w,Height=216,ClipToBounds=true,Camera=new PerspectiveCamera(new(0,0,0),new(1,0,0),new(0,0,1),70){NearPlaneDistance=.05,FarPlaneDistance=1000}};
    var world=new Model3DGroup();world.Children.Add(new AmbientLight(Color.FromRgb(140,140,140)));world.Children.Add(new DirectionalLight(Color.FromRgb(160,160,160),new(-1,1,-1)));world.Children.Add(cell.Model);view.Children.Add(new ModelVisual3D{Content=world});
    view.Measure(new(w,216));view.Arrange(new Rect(0,0,w,216));view.UpdateLayout();var bmp=new RenderTargetBitmap(w,216,96,96,PixelFormats.Pbgra32);bmp.Render(view);
    var x=(i%cols)*w;var y=(i/cols)*h;dc.DrawImage(bmp,new Rect(x,y+24,w,216));var text=new FormattedText(cell.Label+" - inferred pose",System.Globalization.CultureInfo.InvariantCulture,FlowDirection.LeftToRight,new Typeface("Segoe UI"),13,Brushes.Gainsboro,1);dc.DrawText(text,new(x+12,y+4));
    dc.DrawLine(new Pen(new SolidColorBrush(Color.FromRgb(75,77,81)),1),new(x,y+h),new(x+w,y+h));
   }
  }
  var result=new RenderTargetBitmap(w*cols,h*rows,96,96,PixelFormats.Pbgra32);result.Render(sheet);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(result));NativeStage.WriteAtomicFile(path,encoder.Save);
 }
}
