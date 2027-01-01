using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using static ValorantMvm.LoaderTheme;
namespace ValorantMvm;

// What the editor asks for when it hands over to a play session: its map, the spot its camera shows and the agent.
sealed record PlayRequest(string? MapCodename,PlayStart? Start,string? Agent);

// The Play yourself page, and the takes it leaves behind.
sealed partial class LoaderWindow
{
 IReadOnlyList<MapPack> playMaps=[];MapPack? playMap;string? playAgent,playExe;PlayRequest? playRequest;string? playError;Border? playMapHost,playTakesHost;StackPanel? playPanel,playColumn,playMapBlock;
 readonly List<Action> playMarks=[];
 internal Task? PlayLoading {get;private set;}internal Task? TakesLoading {get;private set;}internal IReadOnlyList<TakeInfo> TakesShown {get;private set;}=[];
 internal string PlayStatusText {get;private set;}="";
 // The running session outlives this window: opening a take closes Home while val-sim may still run.
 static PlaySession? session;static readonly HashSet<string> freshTakes=new(StringComparer.OrdinalIgnoreCase);

 internal void ShowPlay(PlayRequest? request=null)
 {
  if(busy)return;playRequest=request;playError=null;Navigate(BuildPlay(),"play");PlayLoading=LoadPlayAsync();LoadTakes(playTakesHost!);
 }
 FrameworkElement BuildPlay()
 {
  named.Clear();var left=new StackPanel{Margin=new(0,0,0,24)};
  // Takes from the session that just ended come first; older ones wait below the maps.
  playMapHost=new Border{MinHeight=92,Padding=new(12)};playTakesHost=new Border();playColumn=left;playMapBlock=new StackPanel{Children={Section("Play yourself",out _),playMapHost}};playColumn.Children.Add(playMapBlock);playColumn.Children.Insert(freshTakes.Count>0?playColumn.Children.Count-1:playColumn.Children.Count,playTakesHost);
  playPanel=new StackPanel();var root=Page(null,left,playPanel,320);FillPlayPanel();return root;
 }
 async Task LoadPlayAsync()
 {
  var request=playRequest;IReadOnlyList<MapPack> maps=[];string? exe=null,last=null,agent=null,problem=null;
  try{await Task.Run(()=>{maps=PlayYourself.PlayableMaps();exe=PlayYourself.FindPlayer();last=PlayYourself.Setting("map");agent=PlayYourself.Setting("agent");});}
  catch(Exception error)when(error is IOException or UnauthorizedAccessException or InvalidDataException){problem="The maps could not be read. "+error.Message;}
  if(closed||PageName!="play"||playMapHost is null)return;
  playMaps=maps;playExe=exe;playError=problem;playAgent=request?.Agent??agent;
  var wanted=request?.MapCodename??last;playMap=maps.FirstOrDefault(m=>m.Codename==wanted)??(request?.MapCodename is null?maps.FirstOrDefault():null);
  if(request?.MapCodename is not null&&playMap is null&&playError is null)playError="This recording's map can't be played yet. Prepare it again, or choose another map.";
  FillPlayMaps();FillPlayPanel();
 }
 // Playing on a map is a separate program. Until it is out the page announces it.
 internal static string NoPlayer=>PlayYourself.Released?"val-sim, the program that runs the map, is not included in this version. If you have it, choose it here.":"val-sim lets you play the map yourself. It is not out yet.";
 void FillPlayMaps()
 {
  playMarks.Clear();if(playMapHost is null)return;
  if(playMaps.Count==0&&playExe is null){playMapHost.Child=PlayYourself.Released?Empty("Not in this version","Playing a map yourself needs val-sim, which is not part of this download. Everything else in Director works without it."):Empty("Coming soon","val-sim lets you play a map yourself, record a take and film it here.");return;}
  if(playMaps.Count==0)
  {
   var none=new StackPanel();none.Children.Add(Empty("No maps yet","Prepare a map from your game first. It takes a few minutes and stays on this PC."));
   var prepare=Secondary("Prepare map",null,"play-prepare");prepare.HorizontalAlignment=HorizontalAlignment.Left;prepare.Margin=new(0,10,0,0);prepare.Click+=()=>{Prepare(new MapPreparationWindow(this));PlayLoading=LoadPlayAsync();};none.Children.Add(prepare);playMapHost.Child=none;return;
  }
  var grid=new CardGrid{MinItemWidth=140,Gap=6};
  for(var i=0;i<playMaps.Count;i++){var tile=MapTile(playMaps[i],i);grid.Children.Add(tile);}
  playMapHost.Child=grid;
 }
 Pressable MapTile(MapPack map,int index)
 {
  var bg=Live(Raised);var border=Live(LineHi);var name=Txt(map.Name,12,TextB);name.VerticalAlignment=VerticalAlignment.Center;name.Margin=new(10,0,10,0);
  var tile=new Pressable{Height=30,Background=bg,BorderBrush=border,BorderThickness=new(1),CornerRadius=new(3),Child=name,ToolTip=map.Name};
  void Mark(){var on=ReferenceEquals(playMap,map);bg.Color=Rgb(on?Picked:tile.Hot?RaisedHi:Raised);border.Color=Rgb(tile.IsKeyboardFocused?Accent:on?Picked:LineHi);}
  tile.Restyle=_=>Mark();playMarks.Add(Mark);Mark();
  // A camera spot only makes sense on the map it was taken from.
  tile.Click+=()=>{playMap=map;if(playRequest is {Start:not null} r&&r.MapCodename!=map.Codename)playRequest=r with{Start=null};playError=null;foreach(var mark in playMarks)mark();FillPlayPanel();};
  return Reg(tile,"play-map-"+index);
 }
 void FillPlayPanel()
 {
  if(playPanel is not { } panel)return;panel.Children.Clear();foreach(var key in named.Keys.Where(k=>k.StartsWith("play-agent-",StringComparison.Ordinal)||k is "play-start" or "play-locate" or "play-spawn").ToArray())named.Remove(key);
  void Heading(string text,double top)=>panel.Children.Add(At(Txt(text,12,MutedB),0,top,0,4));
  Heading("Map",0);panel.Children.Add(Txt(playMap?.Name??"None",13,playMap is null?MutedB:TextB,FontWeights.SemiBold));
  if(playRequest?.Start is not null)
  {
   Heading("Start",14);panel.Children.Add(Txt("Where your camera was",12,TextB));
   var spawn=Link("Use the normal spawn",null,"play-spawn");spawn.Click+=()=>{playRequest=playRequest! with{Start=null};FillPlayPanel();};panel.Children.Add(spawn);
  }
  Heading("Agent",14);var chips=new WrapPanel{Margin=new(0,0,-6,0)};
  Pressable Chip(string? code,string text)
  {
   var on=playAgent==code;var bg=Live(on?Picked:Raised);var chip=new Pressable{Background=bg,CornerRadius=new(3),Padding=new(8,3,8,4),Margin=new(0,0,4,4),Child=Txt(text,12,TextB)};
   chip.Restyle=s=>bg.Color=Rgb(on?Picked:s.Hot||s.IsKeyboardFocused?RaisedHi:Raised);
   chip.Click+=()=>{playAgent=code;FillPlayPanel();};return Reg(chip,"play-agent-"+(code??"any"));
  }
  chips.Children.Add(Chip(null,"Any"));foreach(var (code,name) in AgentDisplayNames.All)chips.Children.Add(Chip(code,name));panel.Children.Add(chips);
  var running=session is {State:PlayState.Starting or PlayState.Playing};
  var soon=playExe is null&&!PlayYourself.Released;var play=Primary(soon?"Coming soon":"Play","play-start",soon?null:"Enter");play.Margin=new(0,16,0,0);play.IsEnabled=!running&&playMap is not null&&playExe is not null;play.Click+=StartPlay;panel.Children.Add(play);
  var (text,bad)=playError is { } error?(error,true):running?(session!.State==PlayState.Playing?$"Playing on {session.Map.Name}. Your takes appear here when you come back.":$"Starting val-sim on {session.Map.Name}…",false):
   session is {State:PlayState.Failed} failed?(failed.Message.Length>0?failed.Message:"val-sim could not start.",true):playExe is null?(NoPlayer,false):("",false);
  PlayStatusText=text;if(text.Length>0){var line=Txt(text,12,bad?DangerB:MutedB,null,double.PositiveInfinity,true);line.Margin=new(0,10,0,0);panel.Children.Add(line);}
  if(playExe is null&&!running&&PlayYourself.Released){var locate=Link("Locate val-sim",null,"play-locate");locate.Margin=new(0,4,0,0);locate.Click+=LocatePlayer;panel.Children.Add(locate);}
  var browseTake=Link("Open a .take.json file…",null,"play-browse-take");browseTake.Margin=new(0,10,0,0);browseTake.Click+=BrowseTake;panel.Children.Add(browseTake);
 }
 void BrowseTake()
 {
  var dialog=new Microsoft.Win32.OpenFileDialog{Title="Open recorded take",Filter="Recorded takes (*.take.json)|*.take.json|All files (*.*)|*.*",InitialDirectory=Directory.Exists(PlayYourself.TakesFolder)?PlayYourself.TakesFolder:LinkPaths.Documents};
  if(dialog.ShowDialog(this)==true)_=OpenTakeAsync(dialog.FileName);
 }
 void LocatePlayer()
 {
  var dialog=new Microsoft.Win32.OpenFileDialog{Title="Locate val-sim",Filter="val-sim|"+PlayYourself.PlayerExe+";"+PlayYourself.OldPlayerExe+"|Programs (*.exe)|*.exe"};if(dialog.ShowDialog(this)!=true)return;
  try{PlayYourself.ChoosePlayer(dialog.FileName);playExe=dialog.FileName;playError=null;FillPlayMaps();}catch(Exception error)when(error is IOException or InvalidDataException or UnauthorizedAccessException){playError=error.Message;}
  FillPlayPanel();
 }
 async void StartPlay()
 {
  if(playMap is not { } map||playExe is not { } exe||session is {State:PlayState.Starting or PlayState.Playing})return;
  var agent=playAgent;var start=playRequest?.Start;playError=null;
  try
  {
   // Reading the pack folders touches the disk, so the start runs off the UI thread.
   var started=await Task.Run(()=>{PlayYourself.Save("map",map.Codename);PlayYourself.Save("agent",agent);return PlayYourself.Start(exe,map,start,agent);});
   session?.Dispose();session=started;started.Changed+=OnPlayChanged;freshTakes.Clear();
  }
  catch(Exception error)when(error is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException){playError="val-sim could not start. "+error.Message;}
  FillPlayPanel();
 }
 static void OnPlayChanged(PlaySession changed)
 {
  // Runs on a pool thread; the start screen may have been closed and reopened since the session began.
  if(!LoaderLaunch.IsOpen)return;
  try{_=LoaderLaunch.OnLoaderAsync(w=>{w.PlayChanged(changed);return 0;});}catch(InvalidOperationException){}
 }
 void PlayChanged(PlaySession changed)
 {
  if(closed||!ReferenceEquals(session,changed))return;foreach(var take in changed.NewTakes)freshTakes.Add(take);
  if(PageName=="play")
  {
   FillPlayPanel();
   if(playTakesHost is { } host&&playColumn is { } column&&playMapBlock is { } maps){if(freshTakes.Count>0&&column.Children.IndexOf(host)>column.Children.IndexOf(maps)){column.Children.Remove(host);column.Children.Insert(column.Children.IndexOf(maps),host);}LoadTakes(host);}
  }
  if(changed.State is PlayState.Closed or PlayState.Failed&&!NativePlacement.Offscreen){if(WindowState==WindowState.Minimized)WindowState=WindowState.Normal;Activate();}
 }
 // Another start of the app landed here, perhaps with a file. A window that is busy loading only comes forward.
 internal void BringForward(string? path)
 {
  if(closed)return;if(WindowState==WindowState.Minimized)WindowState=WindowState.Normal;Activate();if(path is not null&&!busy)OpenFile(path);
 }
 // ---------- takes ----------
 void LoadTakes(Border target)=>TakesLoading=LoadTakesAsync(target);
 async Task LoadTakesAsync(Border target)
 {
  IReadOnlyList<TakeInfo> takes;try{takes=await Task.Run(()=>PlayYourself.Takes());}catch(Exception error)when(error is IOException or UnauthorizedAccessException){takes=[];}
  if(closed||target!=playTakesHost||PageName!="play")return;
  TakesShown=takes;foreach(var key in named.Keys.Where(k=>k.StartsWith("take-",StringComparison.Ordinal)).ToArray())named.Remove(key);
  if(takes.Count==0){target.Child=null;return;}
  var stack=new StackPanel();var head=Section("Your takes",out var count);count.Text=takes.Count==1?"1 take":$"{takes.Count} takes";stack.Children.Add(head);
  for(var i=0;i<takes.Count;i++)stack.Children.Add(TakeRow(takes[i],i));
  var links=new WrapPanel{Margin=new(4,6,0,12)};var folder=Link("Open folder",null,"take-folder");folder.Click+=()=>{try{Process.Start(new ProcessStartInfo(PlayYourself.TakesFolder){UseShellExecute=true})?.Dispose();}catch(Exception error)when(error is IOException or System.ComponentModel.Win32Exception){}};links.Children.Add(folder);stack.Children.Add(links);
  target.Child=stack;
 }
 Pressable TakeRow(TakeInfo take,int index)
 {
  var fresh=freshTakes.Contains(take.Path);var bg=Live(Ink);var grid=new Grid{Margin=new(12,8,12,9)};grid.ColumnDefinitions.Add(new());grid.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
  var length=TimeSpan.FromSeconds(take.Seconds);grid.Children.Add(new StackPanel{Margin=new(0,0,16,0),Children={Txt(take.Name,12,TextB,FontWeights.SemiBold),At(Txt($"{take.MapName}  ·  {(int)length.TotalMinutes}:{length.Seconds:00}  ·  {Ago(new DateTimeOffset(take.ModifiedUtc))}",11.5,MutedB),0,2)}});
  var state=Txt(fresh?"New":"",12,ReadyB);state.VerticalAlignment=VerticalAlignment.Center;Grid.SetColumn(state,1);grid.Children.Add(state);
  var row=new Pressable{Background=bg,BorderBrush=DividerB,BorderThickness=new(0,0,0,1),Child=grid,ToolTip="Film this take"};row.Restyle=s=>bg.Color=Rgb(s.Hot||s.IsKeyboardFocused?Header:Ink);
  row.Click+=()=>{freshTakes.Remove(take.Path);_=OpenTakeAsync(take.Path);};return Reg(row,"take-"+index);
 }
}
