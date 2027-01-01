using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
namespace ValorantMvm;
// What the main window shows and when. The rule: only what applies to the camera in use; everything else stays in the menus and the search.
sealed partial class StudioWindow
{
 internal const double LeftWidth=228,RightWidth=360;double leftWidth=LeftWidth,rightWidth=RightWidth;bool outlinerInPlayer=true,hintClean;Button undoButton=null!,redoButton=null!,leftPanelButton=null!,rightPanelButton=null!;SidePart playersPart=null!,campathsPart=null!,objectsPart=null!,keysPart=null!;internal SidePart PlayersPart=>playersPart;internal SidePart KeysPart=>keysPart;readonly SelectionTitle cameraOwner=new("CameraOwner");
 void ToggleOutliner(){if(tab==0)outlinerShown=!outlinerShown;else outlinerInPlayer=!outlinerInPlayer;FitPanels();}
 internal void ToggleSettings(){propertiesShown=!propertiesShown;FitPanels();}
 // Whose settings the Camera page shows: the active campath, or the player (or added actor) the Player view is on.
 void SyncCameraOwner(MatchRound? round)
 {
  if(tab==0){var n=editor.Active.Keys.Count;cameraOwner.Show(editor.Active.Name,n==0?"No keys yet":Plural(n,"key"),0xFFF0A330);return;}
  if(SelectedActor is { } actor){var row=sandboxFeed is { } sb&&sb.IndexOfActor(actor.Id) is var i and >=0?sb.Players[i]:null;cameraOwner.Show(actor.Name,row is null?"Added actor":$"{row.Kills}/{row.Deaths} in this clip",row?.ColorArgb??0xFF64A995);return;}
  var p=match.Players[player];var side=round is not null&&MatchTeams.Known(round.Attackers)&&MatchTeams.Known(p.Team)?round.Attackers==p.Team?" · attacks":" · defends":"";
  cameraOwner.Show($"{TimelineInk.Agent(p.Label)} {TimelineInk.Tag(p.Label)}".Trim(),(MatchTeams.Known(p.Team)?match.TeamName(p.Team):"Team unknown")+side+(p.IsRecordingPlayer?" · recorded this match":""),TimelineInk.TeamColor(p.Team));
 }
 void SyncShading()=>shading.Selected=Array.FindIndex(ViewportDisplayModes.Choices,v=>v.Mode==project.ViewportMode);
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
  if(!propertiesShown){propertiesShown=true;FitPanels();}
  for(DependencyObject? at=target;at is not null;at=LogicalTreeHelper.GetParent(at))
   if(at is Expander{Name:{ } name}&&ShotSections.Contains(name)){SetTab(0);return;}
   else if(at is FrameworkElement{Name:"SmoothViewSection" or "PovMotionSection" or "PovWeaponSection" or "PovViewmodelSection" or "MovementPresetHost" or "BlindsRow"} or FrameworkElement{Name:"PlayerViewHost"}){SetTab(1);return;}
 }
 // The Cameras part: the player's own view first, then every camera of the project. The row that is lit is the one the viewer shows.
 sealed class CameraRow
 {
  static readonly Brush Lit=TimelineInk.B(0xFF1C4A82),LitLine=TimelineInk.B(0xFFB9CDE4);
  readonly Border bar=new(){Width=3,CornerRadius=new(1.5),Margin=new(8,5,0,5)};readonly TextBlock name=new(){FontSize=12,TextTrimming=TextTrimming.CharacterEllipsis},line=new(){FontSize=11,TextTrimming=TextTrimming.CharacterEllipsis};
  internal DockPanel Row {get;}=new(){Cursor=Cursors.Hand,Margin=new(4,1,4,1)};internal string Name=>name.Text;internal string Line=>line.Text;internal bool IsLit {get;private set;}
  internal CameraRow(string glyph,string tip)
  {
   Row.ToolTip=tip;DockPanel.SetDock(bar,Dock.Left);Row.Children.Add(bar);var icon=Glyph(glyph);icon.FontSize=12;icon.Margin=new(8,0,9,0);icon.VerticalAlignment=VerticalAlignment.Center;DockPanel.SetDock(icon,Dock.Left);Row.Children.Add(icon);
   Row.Children.Add(new StackPanel{Margin=new(0,3,6,4),Children={name,line}});
  }
  internal void Show(string text,string detail,uint argb,bool lit){if(name.Text!=text)name.Text=text;if(line.Text!=detail)line.Text=detail;bar.Background=TimelineInk.B(argb);IsLit=lit;Row.Background=lit?Lit:Brushes.Transparent;name.FontWeight=lit?FontWeights.SemiBold:FontWeights.Normal;line.Foreground=lit?LitLine:Props.Muted;}
 }
 readonly CameraRow playerRow=new("\uE77B","Look through the selected player's eyes. Pick the player in the list below.");internal bool PlayerViewLit=>playerRow.IsLit;internal string PlayerViewLine=>playerRow.Line;internal FrameworkElement PlayerViewRow=>playerRow.Row;
 StackPanel CameraList()
 {
  playerRow.Row.Name="PlayerViewRow";playerRow.Row.MouseLeftButtonDown+=(s,e)=>{Act(()=>SetTab(1));e.Handled=true;};SyncPlayerRow();return new(){Name="CameraRows",Margin=new(0,3,0,4),Children={playerRow.Row,campaths}};
 }
 void SyncPlayerRow()
 {
  if(SelectedActor is { } actor){playerRow.Show("Player view",actor.Name,0xFF64A995,tab==1);return;}
  var p=match.Players[player];playerRow.Show("Player view",$"{TimelineInk.Agent(p.Label)} {TimelineInk.Tag(p.Label)}".Trim(),TimelineInk.TeamColor(p.Team),tab==1);
 }
 // A click on a camera both picks it and looks through it.
 internal void OpenCamera(string id){if(rendering)return;if(id!=editor.Active.Id){editor.Select(id);selectedKeyId=null;}SetTab(0);}
 internal void NewCamera(){if(rendering)return;editor.NewShot();SetTab(0);}
 // Cheap; runs with the readouts.
 void SyncWhatShows()
 {
  static Visibility If(bool shown)=>shown?Visibility.Visible:Visibility.Collapsed;var keys=editor.Active.Keys.Count;
  interp.IsEnabled=keys>=2;keysPart.Title="Keys of "+editor.Active.Name;if(cinematicButton is not null)cinematicButton.IsEnabled=keys>=2||editor.Active.BoneAttachment is not null;if(graphButton is not null)graphButton.Visibility=If(tab==0&&(keys>=2||graphOn));
  SyncPlayerRow();
  foreach(var part in new[]{playersPart,campathsPart,objectsPart,keysPart})part.Update();
  var tip=tab!=0?"":flyMode||followPath?viewportTip.Text:"";
  if(viewportTip.Text!=tip)viewportTip.Text=tip;viewportTip.Visibility=If(tip.Length>0);hint.Visibility=If(!uiHidden||flyMode);
  // The name on the picture is the lit row of the Cameras list.
  var name=tab==0?editor.Active.Name:"Player view";var line=(tab==0?"":playerRow.Line+"  ·  ")+$"{ShownCamera.Fov:0}°";if(chipName.Text!=name)chipName.Text=name;if(chipLine.Text!=line)chipLine.Text=line;
  var help=tab==0?$"Right mouse + W A S D flies  ·  {Keybinds.Describe(KeyAction.AddKey)} adds a key  ·  {Keybinds.Describe(KeyAction.PlayPause)} plays":$"{Keybinds.Describe(KeyAction.PlayPause)} plays  ·  Right mouse starts a free camera from here";if(keyHelp.Text!=help)keyHelp.Text=help;
 }
 readonly TextBlock chipName=new(){FontSize=11.5,FontWeight=FontWeights.SemiBold,Foreground=Brushes.White},chipLine=new(){FontSize=11.5,Foreground=TimelineInk.B(0xFFB8B8B8),Margin=new(10,0,0,0)},keyHelp=new(){Name="KeyHelp",FontSize=11.5,Foreground=Props.Muted,VerticalAlignment=VerticalAlignment.Center,Margin=new(16,0,12,0)};
 // The bar at the bottom: what just happened, the keys that matter now, and what this match lacks.
 Border StatusBar()
 {
  readout.FontSize=11;readout.Foreground=Props.Muted;readout.Visibility=Visibility.Collapsed;status.FontSize=11.5;status.Foreground=Props.Ink("Text",0xFFE6E6E6);status.VerticalAlignment=VerticalAlignment.Center;status.Margin=new(12,0,0,0);status.TextTrimming=TextTrimming.CharacterEllipsis;
  var bar=new DockPanel{Name="StatusBar"};foreach(var e in new FrameworkElement[]{gapsLine,keyHelp,readout}){DockPanel.SetDock(e,Dock.Right);bar.Children.Add(e);}bar.Children.Add(status);
  return new Border{Child=bar,Height=26,Background=Props.Ink("PanelHeader",0xFF262626),BorderBrush=Props.Ink("Divider",0xFF0A0A0A),BorderThickness=new(0,1,0,0)};
 }
 // "Round 4 of 9"; the score and the sides stay in the tooltip and on the timeline.
 static string ShortRound(string text)=>text.StartsWith("Round ",StringComparison.Ordinal)&&text.IndexOf(" · ",StringComparison.Ordinal) is var cut and >0?text[..cut]:text;
}
