using System.Windows.Media.Media3D;
namespace ValorantMvm;
static partial class SceneObjectsVerification
{
 static void DirtyGestureChecks(StudioWindow w)
 {
  var ui=w.ObjectPanel;ui.Add("point");var baseline=ui.Selected!;
  Check(w.SaveProject()&&!w.Dirty,"object gesture fixture saves a clean project");
  var token=new object();ui.Move(new Vector3D(45,0,0),token);Check(w.Dirty&&Math.Abs(ui.Selected!.X-baseline.X-45)<1e-6,"object drag dirties project and moves object");ui.Cancel(token);
  Check(ui.Selected==baseline&&!w.Dirty,"cancelled moved object gesture restores values and clean project");
  ui.Cancel(new object());Check(!w.Dirty&&ui.Selected==baseline,"cancel without object movement preserves clean project");
  ui.Edit(o=>o with{Name="Unsaved name"});var dirtyBaseline=ui.Selected;token=new object();ui.Move(new Vector3D(0,20,0),token);ui.Cancel(token);
  Check(w.Dirty&&ui.Selected==dirtyBaseline,"cancelled object gesture preserves pre-existing unsaved edits");
  ui.Delete();Check(w.SaveProject()&&!w.Dirty,"gesture fixture clears authored objects");
 }
 static async Task EditorChecks(StudioWindow w,NativePropCatalog catalog,string root)
 {
  w.SetCompositionForChecks(RenderSettings.Composition with{Objects=[]});w.ObjectPanel.ProjectChanged();var ui=w.ObjectPanel;ui.Add("point");var id=ui.SelectedId!;Check(RenderSettings.Composition.Objects is {Count:1},"editor adds and selects native scene light");ui.Edit(o=>o with{Name="Attached key",X=30,Y=20,Z=40});Check(ui.Selected is {Name:"Attached key",X:30},"editor numeric transform and rename modify scene");
  ui.Keys.ToggleForChecks(ObjectKeyCatalog.Id(id,"intensity")).ClickForChecks();
  Check(w.SceneKeys.Tracks.Any(t=>t.Property==ObjectKeyCatalog.Id(id,"intensity")),"object key diamond adds a real shared scene track");
  w.SceneKeys.Put([(ObjectKeyCatalog.Id(id,"intensity"),[3d])],462000);w.SceneKeys.Put([(ObjectKeyCatalog.Id(id,"intensity"),[9d])],463000);Check(w.SceneKeys.Tracks.Any(t=>t.Property==ObjectKeyCatalog.Id(id,"intensity")),"object light property appears in existing scene-key tracks");
  ui.Duplicate();Check(RenderSettings.Composition.Objects!.Count==2&&w.SceneKeys.Tracks.Count(t=>ObjectKeyCatalog.Target(t.Property) is not null)==2,"editor duplicate copies animation with new target id");ui.Edit(o=>o with{Hidden=true});Check(ui.Selected!.Hidden,"editor hide changes object render visibility");ui.Delete();Check(RenderSettings.Composition.Objects!.Count==1&&w.SceneKeys.Tracks.Count(t=>ObjectKeyCatalog.Target(t.Property) is not null)==1,"editor delete removes copied object and keys");ui.Select(id);var token=new object();var x=ui.Selected!.X;ui.Move(new Vector3D(45,0,0),token);Check(Math.Abs(ui.Selected.X-x-45)<1e-6,"viewport gizmo movement uses world centimetres");ui.Cancel(token);Check(Math.Abs(ui.Selected.X-x)<1e-6,"cancelled gizmo restores object position");
  ui.Add("prop",catalog.Entries.Single(e=>e.Id=="native:spike"));w.Properties.Select("objects");ui.BringIntoView();w.Refresh();await Task.Delay(300);await DollyVerification.CaptureAsync(w,Path.Combine(root,"scene-objects-editor.png"));Check(w.SaveProject(),"object editor saves project through normal studio command");var reopened=CineProjectStore.Read(w.Session!.PathName);Check(reopened.SceneObjects is {Count:2}&&reopened.SceneKeys!.Any(t=>t.Property==ObjectKeyCatalog.Id(id,"intensity")),"studio save/reopen preserves props lights and scene keys");
  RenderSettings.OutputFolder=Path.Combine(root,"exports");RenderSettings.Video=false;RenderSettings.CustomFrameRate="2";w.Timeline.SetWorkArea(new ReplayWorkArea(462000,463000),true);var output=await w.RenderSequenceAsync(true,false);Check(output is not null,"authored scene objects export through work-area sequence");var proof=System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(output!,"proof.json")))!;Check(proof["SceneObjects"] is System.Text.Json.Nodes.JsonArray{Count:2}&&proof["SceneKeys"] is System.Text.Json.Nodes.JsonArray{Count:1},"sequence proof preserves native objects and key sampling");w.ProgressOverlay.Hide();
  var store=new CineProjectStore(Path.Combine(root,"switch-projects"),Path.Combine(root,"switch-recent.json"));var empty=StudioStartup.CreateProject(store,store.ProjectsFolder,"Empty",ReplayViewerLauncher.BundledReplay);w.SwitchTo(empty);Check(RenderSettings.Composition.Objects is {Count:0}&&w.SceneKeys.Tracks.Count==0,"project switch clears objects and animation");await ExportEntryChecks(w,root);w.Refresh();await Task.Delay(250);await w.Gpu.CaptureExportFrameAsync(w.Current!,640,360,CancellationToken.None,false);Check(w.Gpu.Renderer!.SceneObjectMeshCount==0,"empty project releases prop vertex buffers");
 }
}
