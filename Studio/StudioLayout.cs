using System.Windows;
using System.Windows.Controls;
namespace ValorantMvm;
// What the main window shows and when. The rule: only what applies to the camera in use; everything else stays in the menus and the search.
sealed partial class StudioWindow
{
 internal const double LeftWidth=228,RightWidth=400;double leftWidth=LeftWidth,rightWidth=RightWidth;bool outlinerInPlayer,hintClean;
 void ToggleOutliner(){if(tab==0)outlinerShown=!outlinerShown;else outlinerInPlayer=!outlinerInPlayer;SyncPanelSizes();}
 internal ContextMenu ShadingMenu()
 {
  var menu=new ContextMenu();
  foreach(var choice in ViewportDisplayModes.Choices){var c=choice;var item=new MenuItem{Header=c.Label,ToolTip=c.Detail,Name="Shading"+c.Mode,IsCheckable=true,IsChecked=project.ViewportMode==c.Mode};item.Click+=(s,e)=>Act(()=>SetViewportMode(c.Mode));menu.Items.Add(item);}
  return menu;
 }
 void SyncShading()=>shadingLabel.Text=ViewportDisplayModes.Choices.First(c=>c.Mode==project.ViewportMode).Label+" ▾";
 static readonly string[] ShotSections=["CameraTransformSection","CameraNavigationSection","BoneCameraSection","LookAtSection"];
 // The Camera page lists the settings of the camera in use.
 void SyncCameraKind()
 {
  foreach(var section in Props.Logical(cameraPageRoot).OfType<Expander>())if(ShotSections.Contains(section.Name))section.Visibility=tab==0?Visibility.Visible:Visibility.Collapsed;
  SyncPlayerView();
 }
 // A search result on the other camera's settings switches to that camera.
 void RevealSetting(FrameworkElement target)
 {
  for(DependencyObject? at=target;at is not null;at=LogicalTreeHelper.GetParent(at))
   if(at is Expander{Name:{ } name}&&ShotSections.Contains(name)){SetTab(0);return;}
   else if(at is FrameworkElement{Name:"SmoothViewSection" or "PovMotionSection" or "PovWeaponSection" or "PovViewmodelSection" or "MovementPresetHost" or "BlindsRow"} or FrameworkElement{Name:"PlayerViewHost"}){SetTab(1);return;}
 }
 // Cheap; runs with the readouts.
 void SyncWhatShows()
 {
  static Visibility If(bool shown)=>shown?Visibility.Visible:Visibility.Collapsed;var keys=editor.Active.Keys.Count;
  objectsOutliner.Visibility=If(objectList.Items.Count>0);interpRow.Visibility=If(keys>=2);if(cinematicButton is not null)cinematicButton.Visibility=If(tab==0&&keys>=2);if(graphButton is not null)graphButton.Visibility=If(tab==0&&(keys>=2||graphOn));
  modeChip.Visibility=Visibility.Collapsed;viewportTip.Margin=new(0);
  var tip=tab!=0?"":flyMode||followPath?viewportTip.Text:keys==0&&!playing?$"Hold right mouse and press W A S D to fly · {Keybinds.Describe(KeyAction.AddKey)} adds a camera key":"";
  if(viewportTip.Text!=tip)viewportTip.Text=tip;hint.Visibility=If(tip.Length>0&&(!uiHidden||flyMode));
 }
}
