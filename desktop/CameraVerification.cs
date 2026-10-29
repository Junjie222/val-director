using System.Text.Json;
using System.Text.Json.Nodes;
namespace ValorantMvm;
static class CameraVerification
{
 public static void Run(ProjectSession fixtures,string root,Action<bool,string> check)
 {
  var demo=fixtures.Document.Demos.First(d=>d.Metadata.FileName=="harbor.vrf");
  var project=ProjectSession.Create(Path.Combine(root,"authoring","Manual camera.mvmproject"));project.Document.Demos.Add(demo);
  project.EditCamera(state=>state.Shots.Add(CameraMath.CreateShot(demo,"Synthetic authored test shot")));
  var shot=project.Document.Camera.Shots[0];var shotId=shot.Id;
  project.EditCamera(state=>{var keys=state.Shots[0].Keys;keys[0].Yaw=170;keys[0].Roll=-170;keys[0].Fov=60;keys[1].TimeMs=1000;keys[1].X=10;keys[1].Y=20;keys[1].Z=-10;keys[1].Yaw=-170;keys[1].Roll=170;keys[1].Pitch=20;keys[1].Fov=100;});
  shot=project.Document.Camera.Shots[0];var middle=CameraMath.Sample(shot,500);
  check(middle.X==5&&middle.Y==10&&middle.Z==-5&&middle.Fov==80&&middle.Pitch==10,"Hand-derived linear position/FOV/pitch midpoint");
  check(middle.Yaw==-180&&middle.Roll==-180,"Yaw and roll interpolate through the shortest wrapped arc");
  check(CameraMath.Sample(shot,0).Yaw==170&&CameraMath.Sample(shot,1000).Yaw==-170,"Exact keyframe orientations remain exact");
  check(CameraMath.Sample(shot,2000).X==10,"Seek after shot holds its final pose");
  check(CameraMath.Sample(shot,500)==middle&&CameraMath.Sample(shot,750).X==7.5&&CameraMath.Sample(shot,500)==middle,"Random seek order is deterministic");
  project.EditCamera(state=>state.Shots[0].Keys[1].Cut=true);shot=project.Document.Camera.Shots[0];
  check(CameraMath.Sample(shot,999).X==0&&CameraMath.Sample(shot,1000).X==10,"Explicit cut holds previous pose and jumps at the exact key time");
  project.UndoCamera();check(!project.Document.Camera.Shots[0].Keys[1].Cut,"Undo restores pre-cut authoring values");
  project.RedoCamera();check(project.Document.Camera.Shots[0].Keys[1].Cut,"Redo reapplies the cut");
  project.UndoCamera();project.EditCamera(state=>state.Shots[0].Name="Edited after undo");check(!project.CanRedoCamera,"New edit invalidates redo branch");
  void Refused(Action<CameraAuthoring> mutate,string name){var before=JsonSerializer.Serialize(project.Document.Camera);bool refused=false;try{project.EditCamera(mutate);}catch(InvalidDataException){refused=true;}check(refused&&JsonSerializer.Serialize(project.Document.Camera)==before,name);}
  Refused(s=>s.Shots[0].Keys[0].X=double.NaN,"Nonfinite position refused without changing history/data");
  Refused(s=>s.Shots[0].Keys[0].Z=1_000_001,"Unbounded manual position refused");
  Refused(s=>s.Shots[0].Keys[0].Fov=0,"Zero FOV refused");
  Refused(s=>s.Shots[0].Keys[0].Fov=180,"180-degree FOV refused");
  Refused(s=>s.Shots[0].Keys[0].Pitch=91,"Out-of-range pitch refused");
  Refused(s=>s.Shots[0].Keys[0].Yaw=181,"Out-of-range yaw refused");
  Refused(s=>s.Shots[0].Keys[0].TimeMs=-1,"Negative replay time refused");
  Refused(s=>s.Shots[0].Keys[1].TimeMs=demo.Metadata.DurationMs+1,"Key beyond associated replay duration refused");
  Refused(s=>s.Shots[0].Keys[1].TimeMs=0,"Duplicate key times refused");
  Refused(s=>s.Shots[0].Keys[0].TimeMs=2000,"Out-of-order keys refused");
  Refused(s=>s.Shots[0].Keys[0].Cut=true,"Meaningless first-key cut refused");
  Refused(s=>s.Shots[0].DemoId="missing","Unknown replay association refused");
  project.Save();var loaded=ProjectSession.Open(project.ManifestPath);check(loaded.Document.Camera.Shots[0].Id==shotId&&CameraMath.Sample(loaded.Document.Camera.Shots[0],500).Fov==80,"Authored shot IDs and sample values survive persistence round trip");
  check(!loaded.CanUndoCamera&&!loaded.CanRedoCamera,"Opening a project starts fresh in-memory history");
  var legacyPath=Path.Combine(root,"legacy","Legacy.mvmproject");Directory.CreateDirectory(Path.GetDirectoryName(legacyPath)!);
  var legacy=JsonNode.Parse(JsonSerializer.Serialize(loaded.Document))!.AsObject();legacy["SchemaVersion"]=1;legacy.Remove("Camera");legacy["CustomNote"]="Preserve me";File.WriteAllText(legacyPath,legacy.ToJsonString());var legacyHash=ProjectSession.Hash(legacyPath);
  var migrated=ProjectSession.Open(legacyPath);check(ProjectSession.Hash(legacyPath)==legacyHash&&migrated.Document.Camera.Shots.Count==0,"Version 1 loads with empty authoring without touching its original bytes");
  migrated.Save();var backups=Directory.GetFiles(Path.GetDirectoryName(legacyPath)!,"*.v1-backup.*");check(backups.Length==1&&ProjectSession.Hash(backups[0])==legacyHash,"Migration retains a byte-identical version 1 backup");
  check(ProjectSession.Open(legacyPath).Document.Extra!["CustomNote"].GetString()=="Preserve me","Unknown legacy project metadata is preserved through migration");
  var deleted=ProjectSession.Open(project.ManifestPath);File.Move(project.ManifestPath,project.ManifestPath+".removed");bool rejected=false;try{deleted.Save();}catch(IOException){rejected=true;}check(rejected&&!File.Exists(project.ManifestPath),"Deleted manifest is not silently recreated on save");
  var locked=ProjectSession.Create(Path.Combine(root,"locked","Locked.mvmproject"));Directory.CreateDirectory(locked.Root);using(var held=new FileStream(locked.ManifestPath+".lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None)){rejected=false;try{locked.Save();}catch(IOException){rejected=true;}check(rejected&&!File.Exists(locked.ManifestPath),"Concurrent cooperative writer lock refuses overwrite");}
  check(!Directory.GetFiles(project.Root,"*.tmp").Any(),"Save refusal leaves no generated temporary manifest");
  var oversized=ProjectSession.Create(Path.Combine(root,"oversized","Oversized.mvmproject"));oversized.Save();var retainedHash=ProjectSession.Hash(oversized.ManifestPath);oversized.Document.Extra=new(){["SyntheticOversizedNote"]=JsonSerializer.SerializeToElement(new string('x',4*1024*1024))};rejected=false;try{oversized.Save();}catch(InvalidDataException){rejected=true;}check(rejected&&ProjectSession.Hash(oversized.ManifestPath)==retainedHash&&!Directory.GetFiles(oversized.Root,"*.tmp").Any(),"Oversized save preserves readable prior manifest and removes its own temporary file");
  var uiSession=ProjectSession.Create(Path.Combine(root,"ui","UI authoring.mvmproject"));uiSession.Document.Demos.Add(demo);
  var detached=ProjectSession.Create(Path.Combine(root,"detached","Detached.mvmproject"));detached.Document.Demos.Add(demo);var supplied=CameraMath.CreateShot(demo,"External value");detached.EditCamera(state=>state.Shots.Add(supplied));supplied.Keys[0].X=999;check(detached.Document.Camera.Shots[0].Keys[0].X==0,"Committed authoring is detached from caller-owned mutable objects");
  var editor=new ShotEditor();editor.Attach(uiSession,demo.Id);
  ((System.Windows.Controls.Button)editor.FindName("NewShotButton")).RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
  check(uiSession.Document.Camera.Shots.Count==1&&uiSession.Document.Camera.Shots[0].Keys.Count==2,"Actual WPF new-shot handler creates two manual keys without a shown window");
  ((System.Windows.Controls.TextBox)editor.FindName("XField")).Text="125";check(editor.TryCommitDraft()&&uiSession.Document.Camera.Shots[0].Keys[0].X==125,"Actual WPF fields commit validated manual values");
  ((System.Windows.Controls.TextBox)editor.FindName("FovField")).Text="NaN";check(!editor.TryCommitDraft()&&uiSession.Document.Camera.Shots[0].Keys[0].Fov==90,"Actual WPF invalid draft remains uncommitted");
  var keyList=(System.Windows.Controls.DataGrid)editor.FindName("KeyList");keyList.SelectedIndex=1;check(keyList.SelectedIndex==0&&((System.Windows.Controls.TextBox)editor.FindName("FovField")).Text=="NaN","Invalid draft blocks key selection and retains typed text");
  ((System.Windows.Controls.TextBox)editor.FindName("FovField")).Text="75";check(editor.TryCommitDraft(),"Corrected WPF draft can be applied");keyList.SelectedIndex=1;
  ((System.Windows.Controls.TextBox)editor.FindName("XField")).Text="225";check(editor.TryCommitDraft()&&uiSession.Document.Camera.Shots[0].Keys[1].X==225,"Second keyframe editing keeps the first committed pose");
  ((System.Windows.Controls.Slider)editor.FindName("Timeline")).Value=2500;check(((System.Windows.Controls.TextBlock)editor.FindName("SampleOutput")).Text.Contains("XYZ 175, 0, 0"),"Native local timeline slider samples the two committed camera keys");
  var history=ProjectSession.Create(Path.Combine(root,"history","History.mvmproject"));history.Document.Demos.Add(demo);history.EditCamera(state=>state.Shots.Add(CameraMath.CreateShot(demo,"Initial")));for(var i=1;i<=110;i++){var name="Edit "+i;history.EditCamera(state=>state.Shots[0].Name=name);}for(var i=0;i<100;i++)history.UndoCamera();check(!history.CanUndoCamera&&history.Document.Camera.Shots[0].Name=="Edit 10","Undo retains the latest 100 edits with deterministic bounded history");
  fixtures.EditCamera(state=>{var example=CameraMath.CreateShot(demo,"Manual example - not game capture");example.Keys[0].X=100;example.Keys[0].Z=180;example.Keys[1].X=400;example.Keys[1].Z=220;example.Keys[1].Yaw=35;state.Shots.Add(example);state.SelectedShotId=example.Id;});
 }
}
