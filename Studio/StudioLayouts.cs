using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
namespace ValorantMvm;

// How the main window is arranged: the sizes of its panels, which of them are open or folded, the page on the right and the rows the
// timeline shows. It belongs to the user and not to a project. The defaults are what a new installation opens with.
sealed record StudioLayout
{
 internal const double MinLeft=180,MinRight=330,MinTimeline=184;
 public double Left {get;init;}=StudioWindow.LeftWidth;public double Right {get;init;}=StudioWindow.RightWidth;public double Timeline {get;init;}=237;
 public bool LeftShown {get;init;}=true;public bool LeftInPlayer {get;init;}=true;public bool RightShown {get;init;}=true;public bool PageFolded {get;init;}public string Page {get;init;}="look";
 public bool Moments {get;init;}public string[] Folded {get;init;}=[];
 public bool PlayerRows {get;init;}public bool CoverageRow {get;init;}public bool EventsRow {get;init;}public bool MomentsRow {get;init;}
 // Only the arrangement a window opens with uses it; choosing a layout never resizes the window itself.
 public bool Maximized {get;init;}
 internal static readonly StudioLayout Default=new();
 // A file edited by hand, or written on a larger screen, must not give a window nobody can use.
 internal StudioLayout Usable()
 {
  static double In(double value,double low,double high,double other)=>double.IsFinite(value)?Math.Clamp(value,low,high):other;
  return this with{Left=In(Left,MinLeft,1200,Default.Left),Right=In(Right,MinRight,1600,Default.Right),Timeline=In(Timeline,MinTimeline,2000,Default.Timeline),Page=Page??Default.Page,Folded=[..(Folded??[]).OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)]};
 }
 internal bool LooksLike(StudioLayout other)
 {
  static bool Near(double a,double b)=>Math.Abs(a-b)<1.5;
  return Near(Left,other.Left)&&Near(Right,other.Right)&&Near(Timeline,other.Timeline)&&Folded.Order(StringComparer.Ordinal).SequenceEqual(other.Folded.Order(StringComparer.Ordinal))&&
   (this with{Left=0,Right=0,Timeline=0,Folded=other.Folded,Maximized=false})==(other with{Left=0,Right=0,Timeline=0,Maximized=false});
 }
}

// The arrangement of the last window and the layouts saved by name, in layouts.json beside keybinds.json (which also gives checks their own
// folder). Without a usable file everything is at its default; an unusable file is set aside before a new one takes its place.
static class StudioLayouts
{
 internal sealed record Named(string Name,StudioLayout Layout);
 sealed record Document(string Format,int Version,StudioLayout? Last,Named[]? Saved);
 internal const string Format="mvm-studio-layouts",DefaultName="Default layout";internal const int Version=1,MaxName=60,MaxSaved=20;const int MaxBytes=256*1024;
 static readonly JsonSerializerOptions Json=new(){WriteIndented=true,PropertyNamingPolicy=JsonNamingPolicy.CamelCase,Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping};
 // busy: why the file could not be read just now. It is then read again at the next use and never written over.
 static string? loadedFrom,busy;static StudioLayout last=StudioLayout.Default;static List<Named> saved=[];static bool unusable;
 internal static string FilePath=>Path.Combine(Keybinds.StorageFolder,"layouts.json");
 internal static StudioLayout Last{get{Ensure();return last;}}
 internal static IReadOnlyList<Named> Saved{get{Ensure();return saved;}}
 internal static StudioLayout? Find(string name)=>Saved.FirstOrDefault(n=>Same(n.Name,name))?.Layout;
 static bool Same(string a,string b)=>string.Equals(a,b,StringComparison.OrdinalIgnoreCase);
 static void Ensure(){if(loadedFrom!=FilePath||busy is not null)Load();}
 internal static void Load()
 {
  void Empty(){last=StudioLayout.Default;saved=[];unusable=false;}
  var path=FilePath;if(loadedFrom!=path)Empty();loadedFrom=path;busy=null;
  try
  {
   if(!File.Exists(path)){Empty();return;}if(new FileInfo(path).Length>MaxBytes)throw new InvalidDataException("too large");
   var file=JsonSerializer.Deserialize<Document>(File.ReadAllBytes(path),Json);if(file is null||file.Format!=Format||file.Version!=Version)throw new InvalidDataException("not a layouts file of this version");
   Empty();last=(file.Last??StudioLayout.Default).Usable();saved=[..(file.Saved??[]).Where(n=>n is {Layout:not null}&&NameProblem(n.Name) is null).DistinctBy(n=>n.Name,StringComparer.OrdinalIgnoreCase).Take(MaxSaved).Select(n=>n with{Layout=n.Layout.Usable()})];
  }
  catch(Exception error)when(error is JsonException or InvalidDataException or NotSupportedException){Empty();unusable=true;}
  catch(Exception error)when(error is IOException or UnauthorizedAccessException){busy=error.Message;}
 }
 // Why a name cannot be used, or null.
 internal static string? NameProblem(string? name)=>string.IsNullOrWhiteSpace(name)?"Type a name for the layout.":name.Length>MaxName?$"A layout name has at most {MaxName} characters.":name.Any(char.IsControl)?"A layout name is one line of text.":Same(name.Trim(),DefaultName)?$"\"{DefaultName}\" is the built-in one. Choose another name.":null;
 // Each of these starts from the file as it is now, so that a second running copy does not lose what the first one saved. They return null
 // when the file holds the change, else why not.
 internal static string? KeepLast(StudioLayout layout){Load();if(busy is not null)return busy;layout=layout.Usable();if(File.Exists(FilePath)&&!unusable&&last.Maximized==layout.Maximized&&last.LooksLike(layout))return null;last=layout;return Write();}
 internal static string? Save(string name,StudioLayout layout)
 {
  name=name.Trim();if(NameProblem(name) is { } problem)return problem;Load();if(busy is not null)return busy;var at=saved.FindIndex(n=>Same(n.Name,name));if(at<0&&saved.Count>=MaxSaved)return $"There are already {MaxSaved} layouts. Delete one first.";
  var entry=new Named(name,layout.Usable() with{Maximized=false});if(at<0)saved.Add(entry);else saved[at]=entry;return Write();
 }
 internal static string? Delete(string name){Load();if(busy is not null)return busy;return saved.RemoveAll(n=>Same(n.Name,name))==0?null:Write();}
 static string? Write()
 {
  var path=FilePath;var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
  try
  {
   Directory.CreateDirectory(Path.GetDirectoryName(path)!);
   using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){stream.Write(JsonSerializer.SerializeToUtf8Bytes(new Document(Format,Version,last,[..saved]),Json));stream.Flush(true);}
   if(unusable&&File.Exists(path))File.Move(path,path+"."+DateTime.Now.ToString("yyyyMMdd-HHmmss",System.Globalization.CultureInfo.InvariantCulture)+".invalid",true);
   File.Move(temp,path,true);unusable=false;return null;
  }
  catch(Exception error)when(error is IOException or UnauthorizedAccessException or NotSupportedException){return error.Message;}
  finally{try{if(File.Exists(temp))File.Delete(temp);}catch(Exception error)when(error is IOException or UnauthorizedAccessException){}}
 }
}

sealed partial class StudioWindow
{
 // The picture always keeps some room between the two side panels.
 const double PictureRoom=240;Expander momentsSection=null!;readonly MenuItem layoutsMenu=new(){Header="Layouts",Name="LayoutsMenu"};bool keepsLayout,maximized;(string Name,StudioLayout Shown)? chosen;
 internal MenuItem LayoutsMenuForChecks=>layoutsMenu;
 SidePart[] SideParts=>[campathsPart,keysPart,playersPart,objectsPart];
 internal StudioLayout CurrentLayout()
 {
  ReadPanelWidths();
  return new StudioLayout{Left=leftWidth,Right=rightWidth,Timeline=timelinePanelHeight,LeftShown=outlinerShown,LeftInPlayer=outlinerInPlayer,RightShown=propertiesShown,PageFolded=properties.Collapsed,Page=properties.Selected,Moments=momentsSection.IsExpanded,
   Folded=[..SideParts.Where(p=>p.Folded).Select(p=>p.Id),..PlayersList.Teams.Select(t=>"Team"+t).Where(SideFolds.Is)],PlayerRows=seq.PlayersExpanded,CoverageRow=seq.CoverageVisible,EventsRow=seq.AllKillsVisible,MomentsRow=seq.MomentsVisible,Maximized=maximized}.Usable();
 }
 internal void ApplyLayout(StudioLayout layout,bool folds=true)
 {
  if(uiHidden)ToggleUi();layout=layout.Usable();outlinerShown=layout.LeftShown;outlinerInPlayer=layout.LeftInPlayer;propertiesShown=layout.RightShown;momentsSection.IsExpanded=layout.Moments;
  if(folds){foreach(var part in SideParts)part.Folded=layout.Folded.Contains(part.Id);foreach(var team in PlayersList.Teams)strip.Fold(team,layout.Folded.Contains("Team"+team));}
  properties.Select(layout.Page);properties.Collapsed=layout.PageFolded;seq.PlayersExpanded=layout.PlayerRows;seq.CoverageVisible=layout.CoverageRow;seq.AllKillsVisible=layout.EventsRow;seq.MomentsVisible=layout.MomentsRow;
  leftWidth=layout.Left;rightWidth=layout.Right;timelinePanelHeight=layout.Timeline;FitPanelWidths();ShowPanelSizes();if(IsLoaded)UpdateLayout();
 }
 // Side panels that were arranged in a larger window give way until the picture has its room.
 void FitPanelWidths()
 {
  var room=(Content is FrameworkElement{ActualWidth:>0} root?root.ActualWidth:Width-20)-8-PictureRoom;var left=tab==0?outlinerShown:outlinerInPlayer;var right=propertiesShown&&!properties.Collapsed;
  if(right)rightWidth=Math.Clamp(rightWidth,StudioLayout.MinRight,Math.Max(StudioLayout.MinRight,room-(left?StudioLayout.MinLeft:0)));if(left)leftWidth=Math.Clamp(leftWidth,StudioLayout.MinLeft,Math.Max(StudioLayout.MinLeft,room-(right?rightWidth:0)));
 }
 // A panel that opens may have been arranged in a larger window while it was hidden or folded.
 void FitPanels(){ReadPanelWidths();FitPanelWidths();ShowPanelSizes();}
 // Called once the window is the user's: a maximised window opens maximised again (it could not be shown that way, because it opens behind
 // the start screen without taking the focus), and from here on closing it keeps its arrangement. Maximising brings a window to the front,
 // so while the user is in another program it waits until they come back.
 internal void TakeOverLayout()
 {
  if(!IsLoaded||keepsLayout)return;keepsLayout=true;maximized=WindowState==WindowState.Maximized||StudioLayouts.Last.Maximized&&!NativePlacement.Offscreen;Closing+=(s,e)=>{if(!e.Cancel||checkpointClosePending)KeepLayout();};
  void Arrange(){UpdateLayout();ApplyLayout(StudioLayouts.Last,false);}
  void Follow()=>StateChanged+=(s,e)=>{if(WindowState!=WindowState.Minimized)maximized=WindowState==WindowState.Maximized;};
  void Maximize(){WindowState=WindowState.Maximized;Arrange();Follow();}
  if(!maximized){Arrange();Follow();return;}if(IsActive){Maximize();return;}
  Arrange();void Back(object? s,EventArgs e){Activated-=Back;Maximize();}Activated+=Back;
 }
 internal void KeepLayout()=>StudioLayouts.KeepLast(CurrentLayout());
 void FillLayouts()
 {
  layoutsMenu.Items.Clear();var now=CurrentLayout();
  MenuItem Entry(string header,Action action,StudioLayout? layout=null){var m=new MenuItem{Header=header.Replace("_","__"),IsCheckable=layout is not null,IsChecked=layout is not null&&(layout.LooksLike(now)||chosen is { } c&&c.Name==header&&c.Shown.LooksLike(now))};m.Click+=(s,e)=>Act(action);return m;}
  layoutsMenu.Items.Add(Entry(StudioLayouts.DefaultName,()=>UseLayout(StudioLayouts.DefaultName,StudioLayout.Default),StudioLayout.Default));
  foreach(var saved in StudioLayouts.Saved){var named=saved;layoutsMenu.Items.Add(Entry(named.Name,()=>UseLayout(named.Name,named.Layout),named.Layout));}
  layoutsMenu.Items.Add(new Separator());layoutsMenu.Items.Add(Entry("Save layout as…",SaveLayoutAs));
  if(StudioLayouts.Saved.Count==0)return;var delete=new MenuItem{Header="Delete layout"};foreach(var saved in StudioLayouts.Saved){var name=saved.Name;delete.Items.Add(Entry(name,()=>{if(!NativePlacement.Offscreen&&MessageBox.Show(this,$"Delete the layout \"{name}\"?","Delete layout",MessageBoxButton.OKCancel,MessageBoxImage.Question)!=MessageBoxResult.OK)return;var problem=StudioLayouts.Delete(name);RefillLayouts();status.Text=problem is null?$"Deleted the layout \"{name}\".":"The layouts could not be saved: "+problem;}));}layoutsMenu.Items.Add(delete);
 }
 // The clicked entry is still closing its menu.
 void RefillLayouts()=>Dispatcher.BeginInvoke(FillLayouts);
 // In a small window a layout from a large one shows with narrower panels and is still the chosen one.
 void UseLayout(string name,StudioLayout layout){ApplyLayout(layout);chosen=(name,CurrentLayout());status.Text=$"Layout: {name}";}
 void SaveLayoutAs()
 {
  var layout=CurrentLayout();var free="My layout";for(var n=2;StudioLayouts.Find(free) is not null;n++)free="My layout "+n;
  if(Prompt("Save layout","Layout name",free,"Save")?.Trim() is not { } name)return;if(StudioLayouts.NameProblem(name) is { } wrong){status.Text=wrong;return;}
  if(StudioLayouts.Find(name) is not null&&!NativePlacement.Offscreen&&MessageBox.Show(this,$"Replace the layout \"{name}\" with how the window looks now?","Save layout",MessageBoxButton.OKCancel,MessageBoxImage.Question)!=MessageBoxResult.OK)return;
  var problem=StudioLayouts.Save(name,layout);chosen=null;RefillLayouts();status.Text=problem is null?$"Saved the layout \"{name}\". It is under View > Layouts.":"The layout could not be saved: "+problem;
 }
}
