using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
namespace ValorantMvm;
public partial class MainWindow : Window
{
 readonly ObservableCollection<DemoEntry> demos=[];
 ProjectSession? session; bool busy; bool refreshing;
 public MainWindow(ProjectSession? initial=null,bool preview=false)
 {
  InitializeComponent();Library.ItemsSource=demos;session=initial;CameraEditor.Changed+=UpdateProjectTitle;CameraEditor.CanMutate=()=>!busy;CameraEditor.ExportBusyChanged+=value=>{busy=value;Refresh();};Refresh();
  if(preview)Status.Text="Offscreen preview of the actual WPF workspace · public fixture metadata";
  Closing+=(s,e)=>{if(!CameraEditor.TryCommitDraft()){e.Cancel=true;return;}if(!busy&&session?.Dirty==true&&MessageBox.Show(this,"This project has unsaved changes. Close without saving?","Unsaved project",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)e.Cancel=true;if(busy)e.Cancel=true;};
 }
 bool CanLeave()=>CameraEditor.TryCommitDraft()&&(session?.Dirty!=true||MessageBox.Show(this,"Discard unsaved project changes? Imported media will remain intact.","Change project",MessageBoxButton.YesNo,MessageBoxImage.Question)==MessageBoxResult.Yes);
 void LibrarySizeChanged(object sender,SizeChangedEventArgs args)
 {if(Library.Columns.Count>0)Library.Columns[0].Width=new DataGridLength(Math.Max(200,args.NewSize.Width-210));}
 void Refresh()
 {
  refreshing=true;demos.Clear();if(session is not null)foreach(var entry in session.Document.Demos)demos.Add(entry);
  ProjectName.Text=session is null?"Demo library":session.Document.Name+(session.Dirty?" · unsaved":" · saved");
  CountLabel.Text=$"{demos.Count} demo{(demos.Count==1?"":"s")}";
  EmptyState.Visibility=demos.Count==0?Visibility.Visible:Visibility.Collapsed;
  SaveButton.IsEnabled=session is not null&&!busy;ImportButton.IsEnabled=!busy;
  CancelExportButton.Visibility=CameraEditor.IsExporting?Visibility.Visible:Visibility.Collapsed;
  Library.SelectedItem=demos.FirstOrDefault(d=>d.Id==session?.Document.SelectedDemoId)??demos.FirstOrDefault();
  refreshing=false;UpdateInspector();CameraEditor.Attach(session,(Library.SelectedItem as DemoEntry)?.Id);
 }
 void UpdateInspector()
 {
  if(Library.SelectedItem is not DemoEntry demo){SelectedName.Text="Choose a demo from your collection.";MetadataLine.Text="No replay selected";ParserLine.Text="Metadata appears after import.";MediaLine.Text="";return;}
  SelectedName.Text=demo.DisplayName;MetadataLine.Text=$"{demo.DurationLabel}\nBuild {demo.BuildLabel}   Format {demo.Metadata.ReplayVersion}";
  var reference=demo.Metadata.Branch=="++Ares-Core+release-13.08"?"Matches the last inspected client branch; native loading is unverified.":"Differs from the last inspected client branch; native loading is unverified.";
  ParserLine.Text="METADATA ONLY · replay copy and timeline header"+"\n"+demo.SupportLabel+"\n"+reference;
  MediaLine.Text=session!.MediaPresent(demo)?$"Project copy present\nSHA-256 {demo.Id[..12]}…": "Project copy missing. Restore the media file from your backup.";
 }
 void SelectionChanged(object sender,SelectionChangedEventArgs args)
 {if(!refreshing&&session is not null&&Library.SelectedItem is DemoEntry demo){session.Select(demo.Id);ProjectName.Text=session.Document.Name+(session.Dirty?" · unsaved":" · saved");}UpdateInspector();if(!refreshing)CameraEditor.Attach(session,(Library.SelectedItem as DemoEntry)?.Id);}
 void UpdateProjectTitle()=>ProjectName.Text=session is null?"Demo library":session.Document.Name+(session.Dirty?" - unsaved":" - saved");
 void CancelExport(object sender,RoutedEventArgs args){CameraEditor.CancelCurrentExport();Status.Text="Canceling export. Completed frames are retained.";}
 void PublicDiagnostics(object sender,RoutedEventArgs args){if(busy)return;try{new ActorDiagnosticWindow{Owner=this}.Show();}catch(Exception error){Status.Text="Public diagnostic view unavailable: "+error.Message;}}
 public void ShowAuthoring()=>WorkspaceTabs.SelectedIndex=1;
 void MinimizeWindow(object sender,RoutedEventArgs args)=>WindowState=WindowState.Minimized;
 void MaximizeWindow(object sender,RoutedEventArgs args)=>WindowState=WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized;
 void CloseWindow(object sender,RoutedEventArgs args)=>Close();
 bool CreateProject()
 {
  if(!CanLeave())return false;
  var picker=new SaveFileDialog{Title="Create a local film project",Filter="MVM project (*.mvmproject)|*.mvmproject",DefaultExt=".mvmproject",FileName="Untitled film.mvmproject",OverwritePrompt=true};
  if(picker.ShowDialog(this)!=true)return false;
  var candidate=ProjectSession.Create(picker.FileName);candidate.Save();session=candidate;Refresh();Status.Text="Project created. Import a downloaded replay to collect it here.";return true;
 }
 void NewProject(object sender,RoutedEventArgs args){if(busy)return;try{CreateProject();}catch(Exception error){Status.Text=error.Message;}}
 void OpenProject(object sender,RoutedEventArgs args)
 {
  if(busy||!CanLeave())return;
  var picker=new OpenFileDialog{Title="Open a local film project",Filter="MVM project (*.mvmproject)|*.mvmproject"};if(picker.ShowDialog(this)!=true)return;
  try{session=ProjectSession.Open(picker.FileName);Refresh();Status.Text="Project loaded. Missing media is reported in the selected-demo inspector.";}catch(Exception error){Status.Text="Could not open project: "+error.Message;}
 }
 void SaveProject(object sender,RoutedEventArgs args){if(busy||session is null||!CameraEditor.TryCommitDraft())return;try{session.Save();Refresh();Status.Text="Project saved atomically. Original replay files are unchanged.";}catch(Exception error){Status.Text=error.Message;}}
 async void ImportDemo(object sender,RoutedEventArgs args)
 {
  if(busy)return;
  try
  {
   if(!CameraEditor.TryCommitDraft())return;
   if(session is null&&!CreateProject())return;
   var picker=new OpenFileDialog{Title="Import a downloaded replay",Filter="VALORANT replay (*.vrf)|*.vrf",Multiselect=false};if(picker.ShowDialog(this)!=true)return;
   busy=true;Refresh();Status.Text="Reading bounded metadata and checking the replay hash…";
   var metadata=await new InventoryService().ReadAsync(picker.FileName);
   var existed=session!.Document.Demos.Any(d=>d.Id==metadata.Sha256);
   await session.ImportAsync(picker.FileName,metadata);session.Save();
   Status.Text=existed?"This replay is already in the project. No duplicate copy was made.":"Imported replay metadata and a verified local copy. Match actors were not decoded; your original remains in place.";
  }
  catch(Exception error){Status.Text="Import stopped: "+error.Message;}
  finally{busy=false;Refresh();}
 }
 async void ImportScene(object sender,RoutedEventArgs args)
 {
  if(busy)return;
  try
  {
   if(!CameraEditor.TryCommitDraft())return;if(session is null&&!CreateProject())return;
   var picker=new OpenFileDialog{Title="Import an authorized self-contained static GLB scene",Filter="Static glTF binary (*.glb)|*.glb"};if(picker.ShowDialog(this)!=true)return;
   if(!double.TryParse(CameraEditor.SceneScaleField.Text,System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out var scale))throw new InvalidDataException("Enter a positive scene scale. 100 maps glTF metres to scene units resembling centimetres.");
   busy=true;CameraEditor.IsEnabled=false;Refresh();Status.Text="Validating static scene and verifying a local project copy.";
   await session!.ImportSceneAsync(picker.FileName,scale);session.Save();CameraEditor.RefreshScene();ShowAuthoring();Status.Text="Scene imported. Frame scene, then Preview scene to play an editable manual path.";
  }
  catch(Exception error){Status.Text="Scene import stopped: "+error.Message;}
  finally{busy=false;CameraEditor.IsEnabled=true;Refresh();}
 }
 void ShowGuidance(object sender,RoutedEventArgs args)
 {
  MessageBox.Show(this,"Native replay handoff is not connected.\n\nUse VALORANT's normal Career replay buttons to view an eligible replay. This app does not launch a game, replace replay files or call undocumented client APIs.\n\nA matching build label alone does not prove a disk file can be opened by the current client. Camera pose/FOV/time control needs a supported controller before dolly can be added.","Native replay guidance",MessageBoxButton.OK,MessageBoxImage.Information);
 }
}

