using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using static ValorantMvm.LoaderTheme;
using Rectangle=System.Windows.Shapes.Rectangle;
namespace ValorantMvm;

// What the editor asks for when it hands over to a play session: its map, the spot its camera shows and the agent.
sealed record PlayRequest(string? MapCodename,PlayStart? Start,string? Agent);

// The Play yourself page, and the takes it leaves behind on Home.
sealed partial class LoaderWindow
{
 IReadOnlyList<MapPack> playMaps=[];MapPack? playMap;string? playAgent,playExe;PlayRequest? playRequest;string? playError;Border? playMapHost,playTakesHost,homeTakesHost;StackPanel? playPanel,playColumn;
 readonly List<Action> playMarks=[];
 internal Task? PlayLoading {get;private set;}internal Task? TakesLoading {get;private set;}internal IReadOnlyList<TakeInfo> TakesShown {get;private set;}=[];
 internal string PlayStatusText {get;private set;}="";
 // The running session outlives this window: opening a take closes Home while Strafe Studio may still run.
 static PlaySession? session;static readonly HashSet<string> freshTakes=new(StringComparer.OrdinalIgnoreCase);

 internal void ShowPlay(PlayRequest? request=null)
 {
  if(busy)return;playRequest=request;playError=null;Navigate(BuildPlay(),"play",1);PlayLoading=LoadPlayAsync();LoadTakes(playTakesHost!,true);
 }
 FrameworkElement BuildPlay()
 {
  named.Clear();var root=new Grid{Margin=new(64,26,64,0)};root.ColumnDefinitions.Add(new());root.ColumnDefinitions.Add(new(){Width=new(56)});root.ColumnDefinitions.Add(new(){Width=new(340)});
  var left=new StackPanel{Margin=new(0,0,16,36)};var back=Link("Back","\uE72B","back");back.Click+=GoHome;left.Children.Add(Rise(back,0,0));
  var over=Label("Play yourself",11,AccentB,0.3);over.Margin=new(0,28,0,0);left.Children.Add(Rise(over,60,10));
  var head=Heading("Choose a map",58);head.Margin=new(0,16,0,0);left.Children.Add(Rise(head,100,16));
  var about=Txt("Run the map, record a take, then film it here.",14,MutedB);about.Margin=new(0,18,0,28);left.Children.Add(Rise(about,150,10));
  // Takes from the session that just ended come first; older ones wait below the maps.
  playMapHost=new Border{MinHeight=92,Margin=new(0,0,0,34)};playTakesHost=new Border{Margin=new(0,0,0,26)};playColumn=left;playColumn.Children.Add(playMapHost);playColumn.Children.Insert(freshTakes.Count>0?playColumn.Children.Count-1:playColumn.Children.Count,playTakesHost);
  root.Children.Add(new ScrollViewer{Content=left,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Focusable=false});
  playPanel=new StackPanel();var side=Rise(new Border{Background=PanelB,BorderBrush=LineB,BorderThickness=new(1),CornerRadius=new(2),Padding=new(26,24,26,26),VerticalAlignment=VerticalAlignment.Top,Margin=new(0,62,0,0),Child=playPanel},220,0);
  Grid.SetColumn(side,2);root.Children.Add(side);FillPlayPanel();return root;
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
 // Playing on a map is a separate program. A download without it says so before anything is prepared for it.
 internal const string NoPlayer="Strafe Studio, the program that runs the map, is not included in this version. If you have it, choose it here.";
 void FillPlayMaps()
 {
  playMarks.Clear();if(playMapHost is null)return;
  if(playMaps.Count==0&&playExe is null){playMapHost.Child=Rise(Empty("\uE7FC","Not in this version","Playing a map yourself needs Strafe Studio, which is not part of this download. Everything else in Director works without it."),60);return;}
  if(playMaps.Count==0)
  {
   var none=new StackPanel();none.Children.Add(Empty("\uE707","No maps yet","Prepare a map from your game first. It takes a few minutes and stays on this PC."));
   var prepare=Secondary("Prepare map","\uE707","play-prepare",null,46);prepare.Width=210;prepare.HorizontalAlignment=HorizontalAlignment.Left;prepare.Margin=new(0,10,0,0);prepare.Click+=()=>{new MapPreparationWindow(this).ShowDialog();PlayLoading=LoadPlayAsync();};none.Children.Add(prepare);playMapHost.Child=Rise(none,60);return;
  }
  var grid=new CardGrid{MinItemWidth=150,Gap=12};
  for(var i=0;i<playMaps.Count;i++){var tile=MapTile(playMaps[i],i);grid.Children.Add(Rise(tile,i*35));}
  playMapHost.Child=grid;
 }
 Pressable MapTile(MapPack map,int index)
 {
  var bg=Live(Surface);var border=Live(Line);var ink=Live(Muted);var under=Underline(2,AccentB);
  var name=new Tracked(map.Name,19,0.04,FontWeights.Bold,FontStretches.Condensed,ink){Fit=true,Margin=new(16,0,12,14),VerticalAlignment=VerticalAlignment.Bottom,HorizontalAlignment=HorizontalAlignment.Left};
  var tile=new Pressable{Height=72,Background=bg,BorderBrush=border,BorderThickness=new(1),CornerRadius=new(2),Child=new Grid{Children={name,under}},ToolTip=map.Name};
  void Mark(){var on=ReferenceEquals(playMap,map);Motion.Tint(bg,on?Rgb(0x10151C):tile.Hot?Rgb(Raised):Rgb(Surface),160);Motion.Tint(border,on?Rgb(Accent,0x90):tile.IsKeyboardFocused?Rgb(Accent):tile.Hot?Rgb(0x343B45):Rgb(Line),160);Motion.Tint(ink,on||tile.Hot?Rgb(Text):Rgb(Muted),160);Slide(under,on);}
  tile.Restyle=_=>Mark();playMarks.Add(Mark);Mark();
  // A camera spot only makes sense on the map it was taken from.
  tile.Click+=()=>{playMap=map;if(playRequest is {Start:not null} r&&r.MapCodename!=map.Codename)playRequest=r with{Start=null};playError=null;foreach(var mark in playMarks)mark();FillPlayPanel();};
  return Reg(tile,"play-map-"+index);
 }
 void FillPlayPanel()
 {
  if(playPanel is not { } panel)return;panel.Children.Clear();foreach(var key in named.Keys.Where(k=>k.StartsWith("play-agent-",StringComparison.Ordinal)||k is "play-start" or "play-locate" or "play-spawn").ToArray())named.Remove(key);
  void Head(string text,double top){var l=Label(text,9,DimB,0.26);l.HorizontalAlignment=HorizontalAlignment.Left;l.Margin=new(0,top,0,12);panel.Children.Add(l);}
  Head("Map",0);panel.Children.Add(Txt(playMap?.Name??"None",19,playMap is null?MutedB:TextB,FontWeights.SemiBold));
  if(playRequest?.Start is not null)
  {
   Head("Start",24);panel.Children.Add(Txt("Where your camera was",13.5,TextB));
   var spawn=Link("Use the normal spawn",null,"play-spawn",10);spawn.Click+=()=>{playRequest=playRequest! with{Start=null};FillPlayPanel();};panel.Children.Add(spawn);
  }
  Head("Agent",24);var chips=new WrapPanel{Margin=new(0,0,-6,0)};
  Pressable Chip(string? code,string text)
  {
   var on=playAgent==code;var bg=Live(on?0x17222F:Well);var border=Live(on?Accent:Line,on?(byte)0xA0:(byte)0xFF);var chip=new Pressable{Background=bg,BorderBrush=border,BorderThickness=new(1),CornerRadius=new(2),Padding=new(9,5,9,6),Margin=new(0,0,6,6),Child=Txt(text,12,on?TextB:MutedB)};
   chip.Restyle=s=>{Motion.Tint(bg,on?Rgb(0x17222F):s.Hot?Rgb(Raised):Rgb(Well),120);Motion.Tint(border,on?Rgb(Accent,0xA0):s.IsKeyboardFocused?Rgb(Accent):s.Hot?Rgb(0x343B45):Rgb(Line),120);};
   chip.Click+=()=>{playAgent=code;FillPlayPanel();};return Reg(chip,"play-agent-"+(code??"any"));
  }
  chips.Children.Add(Chip(null,"Any"));foreach(var (code,name) in AgentDisplayNames.All)chips.Children.Add(Chip(code,name));panel.Children.Add(chips);
  var running=session is {State:PlayState.Starting or PlayState.Playing};
  var play=Primary("Play","play-start","Enter");play.Margin=new(0,24,0,0);play.IsEnabled=!running&&playMap is not null&&playExe is not null;play.Click+=StartPlay;panel.Children.Add(play);
  var (text,bad)=playError is { } error?(error,true):running?(session!.State==PlayState.Playing?$"Playing on {session.Map.Name}. Your takes appear here when you come back.":$"Starting Strafe Studio on {session.Map.Name}…",false):
   session is {State:PlayState.Failed} failed?(failed.Message.Length>0?failed.Message:"Strafe Studio could not start.",true):playExe is null?(NoPlayer,false):("",false);
  PlayStatusText=text;if(text.Length>0){var line=Txt(text,12.5,bad?Solid(Danger,0xE0):MutedB,null,double.PositiveInfinity,true);line.Margin=new(0,14,0,0);panel.Children.Add(line);}
  if(playExe is null&&!running){var locate=Link("Locate Strafe Studio",null,"play-locate",10);locate.Margin=new(0,4,0,0);locate.Click+=LocatePlayer;panel.Children.Add(locate);}
 }
 void LocatePlayer()
 {
  var dialog=new Microsoft.Win32.OpenFileDialog{Title="Locate Strafe Studio",Filter="Strafe Studio|"+PlayYourself.PlayerExe+"|Programs (*.exe)|*.exe"};if(dialog.ShowDialog(this)!=true)return;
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
  catch(Exception error)when(error is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException){playError="Strafe Studio could not start. "+error.Message;}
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
   if(playTakesHost is { } host&&playColumn is { } column&&playMapHost is { } maps){if(freshTakes.Count>0&&column.Children.IndexOf(host)>column.Children.IndexOf(maps)){column.Children.Remove(host);column.Children.Insert(column.Children.IndexOf(maps),host);}LoadTakes(host,false);}
  }
  else if(PageName=="home"&&homeTakesHost is { } home)LoadTakes(home,false);
  if(changed.State is PlayState.Closed or PlayState.Failed&&!NativePlacement.Offscreen){if(WindowState==WindowState.Minimized)WindowState=WindowState.Normal;Activate();}
 }
 // Another start of the app landed here, perhaps with a file. A window that is busy loading only comes forward.
 internal void BringForward(string? path)
 {
  if(closed)return;if(WindowState==WindowState.Minimized)WindowState=WindowState.Normal;Activate();if(path is not null&&!busy)OpenFile(path);
 }
 // ---------- takes ----------
 void LoadTakes(Border target,bool animate)=>TakesLoading=LoadTakesAsync(target,animate);
 async Task LoadTakesAsync(Border target,bool animate)
 {
  IReadOnlyList<TakeInfo> takes;try{takes=await Task.Run(()=>PlayYourself.Takes());}catch(Exception error)when(error is IOException or UnauthorizedAccessException){takes=[];}
  if(closed||(target!=playTakesHost||PageName!="play")&&(target!=homeTakesHost||PageName!="home"))return;
  TakesShown=takes;foreach(var key in named.Keys.Where(k=>k.StartsWith("take-",StringComparison.Ordinal)).ToArray())named.Remove(key);
  if(takes.Count==0){target.Child=null;return;}
  var home=target==homeTakesHost;var stack=new StackPanel();var head=Section(home?"03":"—","Your takes",out var count);count.Text=takes.Count==1?"1 take":$"{takes.Count} takes";stack.Children.Add(head);
  var shown=home?takes.Take(3).ToArray():[..takes];for(var i=0;i<shown.Length;i++){var row=TakeRow(shown[i],i);stack.Children.Add(animate?Rise(row,120+i*45):row);}
  var links=new WrapPanel{Margin=new(0,2,0,0)};if(takes.Count>shown.Length){var all=Link("All takes",null,"take-all");all.Margin=new(0,0,26,0);all.Click+=()=>ShowPlay();links.Children.Add(all);}
  var folder=Link("Open folder",null,"take-folder");folder.Click+=()=>{try{Process.Start(new ProcessStartInfo(PlayYourself.TakesFolder){UseShellExecute=true})?.Dispose();}catch(Exception error)when(error is IOException or System.ComponentModel.Win32Exception){}};links.Children.Add(folder);stack.Children.Add(links);
  target.Child=stack;
 }
 Pressable TakeRow(TakeInfo take,int index)
 {
  var fresh=freshTakes.Contains(take.Path);var bg=Live(Surface);var border=Live(Line);var shift=new TranslateTransform();
  var grid=new Grid{Margin=new(18,13,18,13)};grid.ColumnDefinitions.Add(new(){Width=GridLength.Auto});grid.ColumnDefinitions.Add(new());grid.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
  var icon=Glyph("\uE7FC",16,fresh?AccentB:MutedB);icon.VerticalAlignment=VerticalAlignment.Center;grid.Children.Add(icon);
  var texts=new StackPanel{Margin=new(16,0,16,0)};Grid.SetColumn(texts,1);texts.Children.Add(Txt(take.Name,14,TextB,FontWeights.SemiBold));
  var length=TimeSpan.FromSeconds(take.Seconds);var sub=Txt($"{take.MapName}  ·  {(int)length.TotalMinutes}:{length.Seconds:00}  ·  {Ago(new DateTimeOffset(take.ModifiedUtc))}",12,MutedB);sub.Margin=new(0,2,0,0);texts.Children.Add(sub);grid.Children.Add(texts);
  var go=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};Grid.SetColumn(go,2);
  if(fresh)go.Children.Add(new Border{BorderBrush=Solid(Accent,0x66),BorderThickness=new(1),CornerRadius=new(2),Padding=new(8,5,8,5),Margin=new(0,0,16,0),Child=Label("New",8.5,AccentB,0.24)});
  var film=Label("Film it",10,TextB,0.22);film.VerticalAlignment=VerticalAlignment.Center;go.Children.Add(film);var arrow=Glyph("\uE72A",10,TextB);arrow.Margin=new(8,0,0,0);arrow.RenderTransform=shift;go.Children.Add(arrow);grid.Children.Add(go);
  var under=Underline(2,AccentB);var row=new Pressable{Background=bg,BorderBrush=border,BorderThickness=new(1),CornerRadius=new(2),Margin=new(0,0,0,8),Child=new Grid{Children={grid,under}},ToolTip=take.Path};
  row.Restyle=s=>{Motion.Tint(bg,s.Hot?Rgb(Raised):Rgb(Surface),180);Motion.Tint(border,s.IsKeyboardFocused?Rgb(Accent):s.Hot?Rgb(0x343B45):Rgb(Line),180);Slide(under,s.Hot);Motion.Run(shift,TranslateTransform.XProperty,s.Hot?4:0,280,Motion.Soft);};
  row.Click+=()=>{freshTakes.Remove(take.Path);_=OpenTakeAsync(take.Path);};return Reg(row,"take-"+index);
 }
}
