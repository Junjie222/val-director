using System.Text.Json;

namespace ValorantMvm;

// Uses the production camera editor, sidebar binding, value history and global ordering without constructing a window or GPU.
static class SidebarUndoVerification
{
 public static string[] Run()
 {
  var checks=new List<string>();void Require(bool ok,string text){if(!ok)throw new InvalidOperationException("Sidebar undo: "+text);checks.Add(text);}
  var order=new EditorHistoryOrder();var keys=new SceneKeyEditor{MaxTimeMs=1000};var shots=new List<CameraShot>();
  var camera=new CinematicShotEditor(shots,new string('a',64),1000,_=>throw new InvalidOperationException("History verification must not request a rendered frame."));
  var values=MovementKeyCatalog.Attach(new CompositionSettings{Objects=[new SceneObject()]},SmoothViewSettings.Default,PovFeelSettings.Default);
  var effects=EffectSwitches.Default;var audio=AudioMix.Default;long time=100;var rows=new SceneKeyRows(()=>values,s=>values=s);rows.Bind(new(keys,()=>time,_=>{}));
  var seenKeys=0;var seenCamera=0;
  keys.Changed+=()=>{if(keys.Edits>seenKeys)order.Record(1);else if(keys.Edits<seenKeys)order.Withdraw();seenKeys=keys.Edits;};
  camera.Changed+=()=>{if(camera.Edits!=seenCamera){seenCamera=camera.Edits;order.Record(0);}};
  void Undo(){var source=order.TakeUndo(s=>s==1?keys.CanUndo:camera.CanUndo);if(source==1)keys.Undo();else if(source==0)camera.Undo();}
  void Redo(){var source=order.TakeRedo(s=>s==1?keys.CanRedo:camera.CanRedo);if(source==1)keys.Redo();else if(source==0)camera.Redo();}
  string State()=>JsonSerializer.Serialize(new{Shots=camera.Shots,Values=values,Objects=values.Objects,Smooth=values.MovementKeys!.Smooth,Feel=values.MovementKeys.Feel.ToStored(),Effects=effects,Audio=audio});
  var states=new List<string>{State()};void Remember()=>states.Add(State());
  Require(!rows.Apply(s=>s with{Objects=SceneObjects.Copy(s.Objects)})&&keys.Edits==0,"An unchanged object copy does not enter history");
  camera.Capture(100,new(1,2,3,10,20,0,90));Remember();camera.Capture(200,new(4,5,6,20,30,0,100));Remember();
  var campath=JsonSerializer.Serialize(camera.Shots);
  rows.Apply(s=>s with{CustomLighting=true,SunIntensity=3});Remember();
  rows.Apply(s=>s with{LensFlare=true,FlareIntensity=1.5,FlareModel=1,FlareStreakThickness=2});Remember();
  rows.Apply(s=>s with{Objects=[s.Objects![0] with{X=120}]});Remember();
  rows.Apply(s=>s with{Objects=[s.Objects![0] with{Y=-35}]});Remember();
  rows.Apply(s=>s with{Objects=[s.Objects![0] with{Z=250}]});Remember();
  rows.Apply(s=>s with{MovementKeys=s.MovementKeys! with{Smooth=s.MovementKeys.Smooth with{Enabled=true,Tightness=.6}}});Remember();
  rows.Apply(s=>s with{MovementKeys=s.MovementKeys! with{Feel=s.MovementKeys.Feel.With(PovFeelSettings.HAmount,.35)}});Remember();
  keys.ChangeValue(effects,effects with{Muzzle=new(false,.5)},v=>effects=v,"Effects updated.");Remember();
  keys.ChangeValue(audio,audio with{Weapons=new(true,.6)},v=>audio=v,"Sound levels updated.");Remember();
  for(var i=states.Count-2;i>=0;i--){Undo();Require(State()==states[i],"Chronological undo restores edit "+i+" exactly");if(i>=2)Require(JsonSerializer.Serialize(camera.Shots)==campath,"Sidebar undo "+i+" preserves both camera keys");}
  Require(camera.Active.Keys.Count==0&&order.Undo.Count==0,"Camera keys undo only after all sidebar changes");
  for(var i=1;i<states.Count;i++){Redo();Require(State()==states[i],"Chronological redo restores edit "+i+" exactly");}
  Require(JsonSerializer.Serialize(camera.Shots)==campath,"Full redo preserves camera key identity, timing and poses");
  var before=State();var editCount=keys.Edits;var drag=new object();rows.Apply(s=>s with{SunIntensity=4},drag);rows.Apply(s=>s with{SunIntensity=5},drag);
  Require(keys.Edits==editCount+1,"A baseline slider drag records one step");Undo();Require(State()==before,"One undo restores the baseline drag start");Redo();Require(values.SunIntensity==5,"One redo restores the baseline drag end");
  Undo();var redoCount=order.Redo.Count;var cancellation=new object();rows.Apply(s=>s with{SunIntensity=6},cancellation);rows.Apply(s=>s with{SunIntensity=7},cancellation);rows.CancelGesture(cancellation);
  Require(State()==before&&order.Redo.Count==redoCount&&keys.CanRedo,"Cancelled baseline drag restores values and global redo");Redo();Require(values.SunIntensity==5,"Redo after cancellation restores the previous committed drag");
  var audioBefore=audio;var audioDrag=new object();editCount=keys.Edits;keys.ChangeValue(audio,audio with{Weapons=new(true,.8)},v=>audio=v,"Sound levels updated.",audioDrag);keys.ChangeValue(audio,audio with{Weapons=new(true,1.2)},v=>audio=v,"Sound levels updated.",audioDrag);
  Require(keys.Edits==editCount+1,"Audio drag records one shared step");Undo();Require(audio==audioBefore,"Audio undo restores the initial gain");Redo();Require(audio.Weapons.Strength==1.2,"Audio redo restores the final gain");
  keys.Put([("look.exposure",[0d])],100);keys.Put([("look.exposure",[1d])],200);time=150;var mixedBefore=State();var keyBefore=SceneKeyTracks.Signature(keys.Tracks);editCount=keys.Edits;var mixed=new object();
  rows.Apply(s=>s with{SunIntensity=2,ExposureEv=2},mixed);rows.Apply(s=>s with{SunIntensity=2.5,ExposureEv=2.5},mixed);
  Require(keys.Edits==editCount+1,"Mixed animated and baseline drag records one step");Undo();Require(State()==mixedBefore&&SceneKeyTracks.Signature(keys.Tracks)==keyBefore,"Undo restores mixed baseline and keys together");Redo();Require(values.SunIntensity==2.5&&keys.KeyAt("look.exposure",150)!.Value[0]==2.5,"Redo restores mixed baseline and keys together");
  var cancelState=State();var cancelKeys=SceneKeyTracks.Signature(keys.Tracks);var cancelMixed=new object();rows.Apply(s=>s with{SunIntensity=1,ExposureEv=1},cancelMixed);rows.CancelGesture(cancelMixed);
  Require(State()==cancelState&&SceneKeyTracks.Signature(keys.Tracks)==cancelKeys,"Cancel restores mixed baseline and keys together");
  Undo();Require(order.Redo.Count>0,"Undo creates a redo branch");rows.ApplyToValues(s=>s with{FogDensity=.75});Require(order.Redo.Count==0,"A new sidebar edit invalidates chronological redo");
  Require(Keybinds.IsGlobalCommand(KeyAction.Undo)&&Keybinds.IsGlobalCommand(KeyAction.Redo),"Undo and redo remain global with selectors, sliders and buttons focused");
  return [..checks];
 }
}
