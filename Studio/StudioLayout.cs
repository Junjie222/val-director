using System.Windows;
using System.Windows.Controls;
namespace ValorantMvm;
// What the main window shows and when. The rule: only what applies to the camera in use; everything else stays in the menus and the search.
sealed partial class StudioWindow
{
 internal const double LeftWidth=228,RightWidth=400;double leftWidth=LeftWidth,rightWidth=RightWidth;bool outlinerInPlayer=true,hintClean;Button undoButton=null!,redoButton=null!,leftPanelButton=null!,rightPanelButton=null!;SidePart playersPart=null!,campathsPart=null!,objectsPart=null!,keysPart=null!;internal SidePart PlayersPart=>playersPart;internal SidePart KeysPart=>keysPart;readonly SelectionTitle cameraOwner=new("CameraOwner");
 void ToggleOutliner(){if(tab==0)outlinerShown=!outlinerShown;else outlinerInPlayer=!outlinerInPlayer;SyncPanelSizes();}
 void ToggleSettings(){if(propertiesShown&&properties.Collapsed){properties.Collapsed=false;return;}propertiesShown=!propertiesShown;SyncPanelSizes();}
 // Whose settings the Camera page shows: the active campath, or the player (or added actor) the Player camera is on.
 void SyncCameraOwner(MatchRound? round)
 {
  if(tab==0){var n=editor.Active.Keys.Count;cameraOwner.Show(editor.Active.Name,n==0?"No keys yet":Plural(n,"key"),0xFFF0A330);return;}
  if(SelectedActor is { } actor){var row=sandboxFeed is { } sb&&sb.IndexOfActor(actor.Id) is var i and >=0?sb.Players[i]:null;cameraOwner.Show(actor.Name,row is null?"Added actor":$"{row.Kills}/{row.Deaths} in this clip",row?.ColorArgb??0xFF64A995);return;}
  var p=match.Players[player];var side=round is not null&&MatchTeams.Known(round.Attackers)&&MatchTeams.Known(p.Team)?round.Attackers==p.Team?" · attacks":" · defends":"";
  cameraOwner.Show($"{TimelineInk.Agent(p.Label)} {TimelineInk.Tag(p.Label)}".Trim(),(MatchTeams.Known(p.Team)?match.TeamName(p.Team):"Team unknown")+side+(p.IsRecordingPlayer?" · recorded this match":""),TimelineInk.TeamColor(p.Team));
 }
 internal ContextMenu ShadingMenu()
 {
  var menu=new ContextMenu();
  foreach(var choice in ViewportDisplayModes.Choices){var c=choice;var item=new MenuItem{Header=c.Label,ToolTip=c.Detail,Name="Shading"+c.Mode,IsCheckable=true,IsChecked=project.ViewportMode==c.Mode};item.Click+=(s,e)=>Act(()=>SetViewportMode(c.Mode));menu.Items.Add(item);}
  return menu;
 }
 void SyncShading()=>shadingLabel.Text=ViewportDisplayModes.Choices.First(c=>c.Mode==project.ViewportMode).Label+" ▾";
 static readonly string[] ShotSections=["CameraTransformSection","CameraNavigationSection","CameraPathSection","BoneCameraSection","LookAtSection"];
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
  objectsOutliner.Visibility=If(objectList.Items.Count>0);interp.IsEnabled=keys>=2;keysPart.Title="Keys of "+editor.Active.Name;if(cinematicButton is not null)cinematicButton.Visibility=If(tab==0&&keys>=2);if(graphButton is not null)graphButton.Visibility=If(tab==0&&(keys>=2||graphOn));
  foreach(var part in new[]{playersPart,campathsPart,objectsPart,keysPart})part.Update();
  modeChip.Visibility=Visibility.Collapsed;viewportTip.Margin=new(0);
  var tip=tab!=0?"":flyMode||followPath?viewportTip.Text:keys==0&&!playing?$"Hold right mouse and press W A S D to fly · {Keybinds.Describe(KeyAction.AddKey)} adds a camera key":"";
  if(viewportTip.Text!=tip)viewportTip.Text=tip;hint.Visibility=If(tip.Length>0&&(!uiHidden||flyMode));
 }
}
