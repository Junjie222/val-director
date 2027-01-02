using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using static ValorantMvm.LoaderTheme;
namespace ValorantMvm;

// The start screen's Setup page: what this PC can do and what is missing, with the chosen line's details and action on the right.
// It is optional; prepared projects open without it.
sealed partial class LoaderWindow
{
 // The words on the page for each check; the checks keep their own names (--check-start and Copy details use those). Needed ones first,
 // the others are extras that nothing else depends on.
 sealed record SetupWords(string Name,string Gives,string Icon,bool Needed);
 static readonly (string Feature,SetupWords Words)[] setupWords=
 [
  ("Native stills",new("Pictures and movies","Draws your matches, stills and MP4 movies","\uE8B9",true)),
  ("Preparation workspace",new("Working folder","Room for the files a map or match needs while it is made","\uED25",true)),
  ("Replay preparation",new("Reading replays","Turns a downloaded match into a scene","\uE768",true)),
  ("Map preparation",new("Maps, agents and guns","Made once on this PC from your own VALORANT","\uE707",true)),
  ("H.265 and ProRes movies",new("H.265 and ProRes movies","More movie formats, and videos on screens in the scene","\uE714",false)),
  ("Photographic GPU stills",new("Realistic pictures","Stills with Blender's materials and light","\uE706",false))
 ];
 static SetupWords WordsFor(string feature)=>setupWords.FirstOrDefault(w=>w.Feature==feature).Words??new(feature,"Found when Director started","\uE7BA",true);
 ReadinessSession? setupSession;StackPanel? setupRows,setupPanel,setupFacts;TextBlock? setupStatus,setupTitle,setupNote,setupMark;Border? setupBadge,setupContinueHost;Pressable? setupCopy,setupUpdates;string setupDiagnostics="",setupChosen="";bool setupPicked,setupFresh;int setupRun;
 readonly List<(ReadinessItem Item,Pressable Row,Action Mark)> setupLines=[];
 // For --check-start: the check that is running and what it showed.
 internal Task? SetupChecking {get;private set;}internal ReadinessSnapshot? SetupShown {get;private set;}
 internal void ShowSetup()
 {
  if(busy)return;Navigate(BuildSetup(),"setup");setupFresh=false;setupSession=new(SnapshotSetupAsync);SetupChecking=RecheckSetupAsync();
 }
 readonly Dictionary<string,ReadinessItem> setupSeen=new(StringComparer.Ordinal);
 // Each line gets its answer when it is known; the slow checks do not hold up the others.
 Task<ReadinessSnapshot> SnapshotSetupAsync(CancellationToken stop)
 {
  var run=setupRun;return ReleaseReadiness.Default().SnapshotAsync(stop,setupFresh,item=>Dispatcher.BeginInvoke(()=>{if(closed||run!=setupRun||setupSession is null)return;setupSeen[item.Feature]=item;if(SetupShown is null)SetupRows();}));
 }
 void CheckSetupAgain(){setupFresh=true;SetupShown=null;setupSeen.Clear();SetSetupContinue(false);SetupHead("Checking this PC","This can take a minute","\uE895",MutedB,RaisedB);SetupRows();SetupChecking=RecheckSetupAsync();}
 void SetSetupContinue(bool primary)
 {
  if(setupContinueHost is not { } continueHost)return;
  named.Remove("setup-continue");
  var button=primary?Primary("Go to Demos","setup-continue"):Secondary("Go to Demos",null,"setup-continue");
  button.ToolTip="Open Demos to view and prepare your replays";
  button.Click+=()=>ShowTab("demos");
  continueHost.Child=button;
 }
 void SetupHead(string title,string note,string mark,System.Windows.Media.SolidColorBrush ink,System.Windows.Media.SolidColorBrush behind)
 {
  if(setupTitle is null||setupNote is null||setupMark is null||setupBadge is null)return;setupTitle.Text=title;setupNote.Text=note;setupMark.Text=mark;setupMark.Foreground=ink;setupBadge.Background=behind;
 }
 internal void ShowSetupForChecks(ReadinessSnapshot snapshot){Navigate(BuildSetup(),"setup");foreach(var item in snapshot.Items)setupSeen[item.Feature]=item;FillSetup(SetupShown=snapshot);}
 // The check runs programs of its own; leaving the page stops them.
 void LeaveSetup()
 {
  if(setupSession is not { } session)return;setupSession=null;_=End();
  async Task End(){try{await session.DisposeAsync();}catch(Exception error)when(error is IOException or InvalidOperationException or TimeoutException){}}
 }
 FrameworkElement BuildSetup()
 {
  named.Clear();setupChosen="";setupPicked=false;if(SetupShown is null)setupSeen.Clear();var root=new Grid{Background=ContentB};root.ColumnDefinitions.Add(new());root.ColumnDefinitions.Add(new(){Width=new(320)});var main=new DockPanel();root.Children.Add(main);
  // How it stands, in one line, with the check beside it.
  setupMark=Glyph("\uE895",15,MutedB);setupMark.HorizontalAlignment=HorizontalAlignment.Center;setupBadge=new Border{Width=36,Height=36,CornerRadius=new(18),Background=RaisedB,Child=setupMark,Margin=new(0,0,14,0)};
  setupTitle=Txt("Checking this PC",15,TextB,FontWeights.SemiBold);setupNote=At(Txt("This takes a few seconds",12,MutedB),0,2);var again=Secondary("Check again",null,"setup-check");again.VerticalAlignment=VerticalAlignment.Center;again.ToolTip="Looks at every file again instead of only the changed ones";again.Click+=CheckSetupAgain;
  setupContinueHost=new Border{Margin=new(8,0,0,0),VerticalAlignment=VerticalAlignment.Center};SetSetupContinue(false);
  var headActions=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center,Children={again,setupContinueHost}};
  DockPanel.SetDock(setupBadge,Dock.Left);DockPanel.SetDock(headActions,Dock.Right);var head=new Border{Background=InkB,BorderBrush=DividerB,BorderThickness=new(0,0,0,1),Child=new DockPanel{Margin=new(20,16,20,16),Children={setupBadge,headActions,new StackPanel{VerticalAlignment=VerticalAlignment.Center,Children={setupTitle,setupNote}}}}};
  DockPanel.SetDock(head,Dock.Top);main.Children.Add(head);
  setupStatus=Txt("",11.5,DimB);var version=Txt("Version "+AppVersion.Text,11.5,DimB);setupStatus.VerticalAlignment=version.VerticalAlignment=VerticalAlignment.Center;version.Margin=new(12,0,0,0);DockPanel.SetDock(version,Dock.Right);
  var foot=new Border{Height=28,Background=InkB,BorderBrush=DividerB,BorderThickness=new(0,1,0,0),Child=new DockPanel{Margin=new(20,0,12,0),Children={version,setupStatus}}};DockPanel.SetDock(foot,Dock.Bottom);main.Children.Add(foot);
  setupRows=new StackPanel{Margin=new(0,4,0,12)};main.Children.Add(new ScrollViewer{Content=setupRows,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Focusable=false});
  setupPanel=new StackPanel();setupFacts=new StackPanel{Margin=new(0,22,0,0)};var tools=new StackPanel{Margin=new(0,12,0,0)};setupCopy=Wide(Secondary("Copy details",null,"setup-copy"),0,CopySetup);setupCopy.ToolTip="What each check found, to send with a question";
  var report=Wide(Secondary("Report a bug",null,"setup-report"),8,()=>CrashReporter.OpenReport(AppVersion.IssuesPage));report.ToolTip="Opens the issue tracker in your browser. Copy details first to include them.";
  setupUpdates=Wide(Secondary("Check for updates",null,"updates"),8,()=>_=CheckOrInstallUpdateAsync());RefreshUpdateButton();tools.Children.Add(setupCopy);tools.Children.Add(report);tools.Children.Add(setupUpdates);setupCopy.IsEnabled=SetupShown is not null;
  var side=new Border{Background=InkB,BorderBrush=DividerB,BorderThickness=new(1,0,0,0),Child=new ScrollViewer{Content=new StackPanel{Margin=new(16),Children={setupPanel,setupFacts,tools}},VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Focusable=false}};Grid.SetColumn(side,1);root.Children.Add(side);
  _=FillPcAsync(setupFacts);if(SetupShown is { } last)FillSetup(last);else SetupRows();return root;
 }
 // This PC, as the help pages ask for it.
 async Task FillPcAsync(StackPanel facts)
 {
  var (card,memory)=await Task.Run(()=>
  {
   DisplayCard? best=null;try{best=PcChecks.Cards().OrderByDescending(c=>c.DedicatedBytes).FirstOrDefault();}catch(Exception error)when(error is COMException or DllNotFoundException or EntryPointNotFoundException or InvalidCastException){}
   return(best,HostMemory.Read());
  });
  if(closed||setupFacts!=facts)return;var lines=new List<(string,string,System.Windows.Media.Brush)>();
  if(card is { } found){lines.Add(("Graphics card",found.Name.Replace("NVIDIA ","").Replace("(TM)","").Replace("(R)",""),TextB));lines.Add(("Graphics memory",Gigabytes((ulong)found.DedicatedBytes),TextB));}
  if(memory is { } ram)lines.Add(("Memory",$"{Gigabytes(ram.Total)}, {Gigabytes(ram.Available)} free",TextB));
  if(lines.Count==0)return;facts.Children.Add(At(Txt("This PC",12,TextB,FontWeights.SemiBold),0,0,0,8));Facts(facts,lines);
  static string Gigabytes(ulong bytes)=>Math.Round(bytes/1073741824d)<1?"under 1 GB":$"{Math.Round(bytes/1073741824d):0} GB";
 }
 internal string? SetupHeadline=>setupTitle?.Text;
 void SetupNote(string text){if(setupStatus is not null)setupStatus.Text=text;}
 async Task RecheckSetupAsync()
 {
  if(setupSession is not { } session)return;setupRun++;SetupNote("Checking");
  try{await session.RecheckAsync(snapshot=>{if(closed||setupSession!=session)return;SetupShown=snapshot;setupSeen.Clear();foreach(var item in snapshot.Items)setupSeen[item.Feature]=item;FillSetup(snapshot);});}
  catch(Exception error)when(error is IOException or UnauthorizedAccessException or TimeoutException or InvalidOperationException or ArgumentException){if(setupSession==session){setupDiagnostics=CrashReporter.RedactPaths(CrashReporter.SystemSummary()+Environment.NewLine+Environment.NewLine+"Setup check failed: "+error);if(setupCopy is not null)setupCopy.IsEnabled=true;SetupNote("");SetSetupContinue(false);SetupHead("The check did not finish","Check again, or copy the details","\uE7BA",AmberB,Solid(Amber,0x24));}}
 }
 void FillSetup(ReadinessSnapshot snapshot)
 {
  SetupNote("");var body=string.Join(Environment.NewLine+Environment.NewLine,snapshot.Items.Select(item=>$"{WordsFor(item.Feature).Name}: {SetupState(item).Text}\n{SetupText(item)}\n{item.Diagnostics}".TrimEnd()));
  setupDiagnostics=CrashReporter.RedactPaths(CrashReporter.SystemSummary()+Environment.NewLine+Environment.NewLine+body);if(setupCopy is not null)setupCopy.IsEnabled=true;
  var open=snapshot.Items.Where(i=>WordsFor(i.Feature).Needed&&i.State!=ReadinessState.Ready&&!NoMapTools(i)).ToArray();var spare=snapshot.Items.Count(i=>!WordsFor(i.Feature).Needed&&i.State!=ReadinessState.Ready);var blocked=open.Any(i=>i.State is ReadinessState.Error or ReadinessState.Unsupported&&!i.TimedOut);
  var note=open.Length>0?string.Join(", ",open.Select(i=>WordsFor(i.Feature).Name)):snapshot.Items.Any(NoMapTools)?"New maps cannot be made with this copy":spare==0?"Everything is set up":spare==1?"One extra is not set up":$"{spare} extras are not set up";
  SetSetupContinue(open.Length==0);
  if(open.Length==0)SetupHead("Ready to use",note,"\uE73E",ReadyB,Solid(Ready,0x24));
  else SetupHead(open.All(i=>i.TimedOut)?"The check did not finish":open.Length==1?"One thing needs a look":$"{open.Length} things need a look",note,"\uE7BA",blocked?DangerB:AmberB,Solid(blocked?Danger:Amber,0x24));
  SetupRows();
 }
 // Without the tools the maps that are already here work as before, so this is a limit of the copy and not a fault.
 static bool NoMapTools(ReadinessItem item)=>item is {Feature:"Map preparation",State:ReadinessState.Missing,NextAction:ReadinessAction.Instructions};
 // A line whose check has not answered yet says so.
 void SetupRows()
 {
  if(setupRows is not { } rows)return;var focused=setupLines.Any(l=>l.Row.IsKeyboardFocused);rows.Children.Clear();setupLines.Clear();
  var features=setupWords.Select(w=>w.Feature).Concat(setupSeen.Keys.Where(k=>setupWords.All(w=>w.Feature!=k))).Where(f=>SetupShown is null||setupSeen.ContainsKey(f)).ToArray();
  foreach(var needed in new[]{true,false})
  {
   var group=features.Where(f=>WordsFor(f).Needed==needed).ToArray();if(group.Length==0)continue;rows.Children.Add(At(Txt(needed?"Needed for matches":"Extras",12,MutedB,FontWeights.SemiBold),20,rows.Children.Count==0?12:20,0,6));
   foreach(var feature in group){var known=setupSeen.GetValueOrDefault(feature);rows.Children.Add(SetupLine(known??new(feature,ReadinessState.Missing,"",ReadinessAction.Recheck),known is null));}
  }
  // The line that needs something is shown first, until another one is chosen.
  if((!setupPicked||!setupSeen.ContainsKey(setupChosen))&&setupSeen.Count>0)
   setupChosen=setupSeen.Values.Where(i=>WordsFor(i.Feature).Needed&&i.State!=ReadinessState.Ready).OrderBy(NoMapTools).Select(i=>i.Feature).FirstOrDefault()??(setupSeen.ContainsKey("Map preparation")?"Map preparation":setupSeen.Keys.First());
  if(setupSeen.ContainsKey(setupChosen))ChooseSetup(setupChosen);else{setupChosen="";setupPanel?.Children.Clear();}
  if(focused)setupLines.FirstOrDefault(l=>l.Item.Feature==setupChosen).Row?.Focus();
 }
 static (string Text,System.Windows.Media.SolidColorBrush Ink) SetupState(ReadinessItem item)=>item switch
 {
  {State:ReadinessState.Ready}=>("Ready",ReadyB),{TimedOut:true}=>("Not finished",AmberB),{State:ReadinessState.Error}=>("Problem",DangerB),{State:ReadinessState.Unsupported}=>("Not supported",WordsFor(item.Feature).Needed?DangerB:MutedB),
  _=>NoMapTools(item)?("Not in this copy",MutedB):WordsFor(item.Feature).Needed?("Needs a look",AmberB):("Not set up",MutedB)
 };
 Pressable SetupLine(ReadinessItem item,bool checking)
 {
  var words=WordsFor(item.Feature);var (state,ink)=checking?("Checking",DimB):SetupState(item);var bg=Live(Header,0);var tileB=Live(Raised);
  var icon=Glyph(words.Icon,15,TextB);icon.HorizontalAlignment=HorizontalAlignment.Center;var tile=new Border{Width=36,Height=36,CornerRadius=new(4),Background=tileB,Child=icon,Margin=new(0,0,14,0)};
  var mark=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center,Margin=new(16,0,0,0)};mark.Children.Add(new System.Windows.Shapes.Ellipse{Width=7,Height=7,Fill=ink,Margin=new(0,1,7,0),VerticalAlignment=VerticalAlignment.Center});var word=Txt(state,12,ink);mark.Children.Add(word);
  DockPanel.SetDock(tile,Dock.Left);DockPanel.SetDock(mark,Dock.Right);var gives=At(Txt(words.Gives,12,MutedB),0,2);
  var row=new Pressable{Height=58,Background=bg,BorderBrush=RowLineB,BorderThickness=new(0,0,0,1),Child=new DockPanel{Margin=new(20,0,20,0),Children={tile,mark,new StackPanel{VerticalAlignment=VerticalAlignment.Center,Children={Txt(words.Name,13,TextB,FontWeights.SemiBold),gives}}}},Cursor=System.Windows.Input.Cursors.Arrow,IsHitTestVisible=!checking,Focusable=!checking};
  void Mark(){var on=setupChosen==item.Feature;bg.Color=on?Rgb(Picked):row.Hot||row.IsKeyboardFocused?Rgb(Header):Rgb(Header,0);tileB.Color=on?Rgb(White,0x1C):Rgb(Raised);gives.Foreground=on?TextB:MutedB;word.Foreground=on?TextB:ink;}
  row.Restyle=_=>Mark();row.Click+=()=>{setupPicked=true;ChooseSetup(item.Feature);};setupLines.Add((item,row,Mark));return Reg(row,"setup-row-"+(setupLines.Count-1));
 }
 void MoveSetup(int step)
 {
  if(setupChosen.Length==0||setupLines.Count==0)return;var at=setupLines.FindIndex(l=>l.Item.Feature==setupChosen);var next=setupLines[Math.Clamp(at+step,0,setupLines.Count-1)];var focus=setupLines.Any(l=>l.Row.IsKeyboardFocused);
  if(!setupSeen.ContainsKey(next.Item.Feature))return;setupPicked=true;ChooseSetup(next.Item.Feature);next.Row.BringIntoView();if(focus)next.Row.Focus();
 }
 void ChooseSetup(string feature)
 {
  setupChosen=feature;foreach(var line in setupLines)line.Mark();if(setupPanel is not { } panel||setupLines.FirstOrDefault(l=>l.Item.Feature==feature).Item is not { } item)return;
  panel.Children.Clear();foreach(var key in new[]{"setup-prepare","setup-tools-guide","setup-ffmpeg","setup-blender","setup-workspace","setup-workspace-open","setup-workspace-reset"})named.Remove(key);var (state,ink)=SetupState(item);
  panel.Children.Add(Txt(WordsFor(feature).Name,13,TextB,FontWeights.SemiBold));panel.Children.Add(At(Txt(state,12,ink),0,2,0,9));panel.Children.Add(Txt(SetupText(item),12,TextB,null,double.PositiveInfinity,true));
  if(SetupPlace(item) is { } place){var text=At(Txt(place,11.5,MutedB,null,double.PositiveInfinity,true),0,8);panel.Children.Add(text);}
  var ready=item.State==ReadinessState.Ready;Pressable Act(string label,string name)=>ready?Secondary(label,null,name):Primary(label,name);
  if(item.Feature=="Preparation workspace")
  {
   panel.Children.Add(Wide(Act("Choose folder…","setup-workspace"),14,ChooseWorkspace));
   if(SetupPlace(item) is { } currentFolder)panel.Children.Add(Wide(Secondary("Open folder",null,"setup-workspace-open"),8,()=>_=RevealAsync(currentFolder)));
   if(PreparationStorage.SavedChoice() is not null&&string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("MVM_WORKSPACE_ROOT")))
    panel.Children.Add(Wide(Secondary("Use default folder",null,"setup-workspace-reset"),8,ResetWorkspace));
  }
  else if(item.NextAction==ReadinessAction.PrepareMap)panel.Children.Add(Wide(Act("Prepare map","setup-prepare"),14,()=>Prepare(new MapPreparationWindow(this))));
  else if(item.Feature=="Replay preparation"&&!ready)panel.Children.Add(Wide(Act("Open the building guide","setup-tools-guide"),14,()=>CrashReporter.OpenReport(AppVersion.BuildingPage)));
  else if(item.NextAction==ReadinessAction.ChooseFfmpeg&&!ready)panel.Children.Add(Wide(Act("Locate ffmpeg","setup-ffmpeg"),14,ChooseFfmpeg));
  // Without the material pack Blender has no use here.
  else if(item.Feature=="Photographic GPU stills"&&item is not {State:ReadinessState.Missing,NextAction:ReadinessAction.Instructions})panel.Children.Add(Wide(Act("Locate Blender","setup-blender"),14,ChooseBlender));
 }
 // Where the thing was found, when a check says so.
 static string? SetupPlace(ReadinessItem item)=>item.State!=ReadinessState.Ready?null:item.Diagnostics.Split('\n').Select(l=>l.Trim()).Select(l=>l.StartsWith("Blender: ",StringComparison.Ordinal)?l[9..]:l).FirstOrDefault(l=>l.Length>3&&char.IsAsciiLetter(l[0])&&l[1]==':'&&l[2] is '\\' or '/');
 static string SetupText(ReadinessItem item)=>item switch
 {
  {TimedOut:true}=>"This PC was too busy to finish the check in time. Nothing is known to be wrong. Check again when less is running.",
  {Feature:"Native stills",State:ReadinessState.Ready}=>"This PC can draw matches and save stills and MP4 movies.",
  {Feature:"Preparation workspace",State:ReadinessState.Ready}=>"Prepared maps, agents, skins, sounds and read replays are stored here. Choose any folder outside the app folder (such as another drive).",
  {Feature:"Preparation workspace"}=>"Director cannot write to its working folder. Choose a folder on a drive with free space.",
  {Feature:"Replay preparation",State:ReadinessState.Ready}=>"Downloaded matches appear under Demos. Choose Read replay on any match to read it.",
  {Feature:"Replay preparation"}=>File.Exists(Path.Combine(AppContext.BaseDirectory,"replay-tools","preparation-tools.json"))
   ?"The replay tools are present but did not pass their check. Download the full build again, or make a fresh build with tools/Build-Release.ps1."
   :"This copy of Director has no replay tools. A plain source build does not include them, so demos cannot be opened yet. Make a full build with tools/Build-Release.ps1 (see the building guide), or use a release zip.",
  {Feature:"Map preparation",State:ReadinessState.Ready}=>"VALORANT was found on this PC. A map is made once and then used by every match on it.",
  {Feature:"Map preparation",NextAction:ReadinessAction.PrepareMap}=>"VALORANT was not found on this PC. Choose its folder in Prepare map.",
  {Feature:"Map preparation",State:ReadinessState.Missing}=>"The maps, agents and guns you already have keep working. New ones need the full download of Director, which brings the tools for it.",
  {Feature:"Map preparation",State:ReadinessState.Error,NextAction:ReadinessAction.Instructions}=>"The map tools are not complete. Unzip the download again.",
  {Feature:"H.265 and ProRes movies",State:ReadinessState.Ready}=>"H.265 and ProRes can be chosen when you render.",
  {NextAction:ReadinessAction.ChooseFfmpeg}=>"Needs ffmpeg, a free program. MP4 (H.264) works without it.",
  {Feature:"Photographic GPU stills",State:ReadinessState.Ready}=>"Blender was found and can use this graphics card.",
  {Feature:"Photographic GPU stills",NextAction:ReadinessAction.ChooseBlender}=>"Blender was not found. Install it, or show Director where it is.",
  {Feature:"Photographic GPU stills",State:ReadinessState.Unsupported}=>"Blender cannot use this graphics card. All other stills and movies work.",
  {Feature:"Photographic GPU stills",State:ReadinessState.Error}=>"Blender did not answer as expected. All other stills and movies work.",
  _=>item.Explanation
 };
 void CopySetup(){try{Clipboard.SetText(setupDiagnostics);SetupNote("Details copied.");FlashCopied(setupCopy);}catch(ExternalException){SetupNote("The details could not be copied. Try again.");}}
 async void ChooseBlender()
 {
  var dialog=new OpenFileDialog{Title="Locate Blender",Filter="Blender (blender.exe)|blender.exe",CheckFileExists=true,Multiselect=false};if(dialog.ShowDialog(this)!=true||PageName!="setup")return;
  try{new PhotographicSettings().SaveBlender(dialog.FileName);await(SetupChecking=RecheckSetupAsync());}
  catch(Exception error)when(error is IOException or UnauthorizedAccessException or ArgumentException){SetupNote("The Blender location could not be saved: "+error.Message);}
 }
 async void ChooseFfmpeg()
 {
  if(await FfmpegLocator.AskAsync(this) is not { } answer||closed||PageName!="setup")return;if(answer.Found)await(SetupChecking=RecheckSetupAsync());else SetupNote(answer.Text);
 }
 void RefreshUpdateButton()
 {
  if(setupUpdates is not { } button)return;
  var label=button.Child is Panel panel?panel.Children.OfType<TextBlock>().LastOrDefault():null;
  if(AutoUpdater.Installing)
  {
   button.IsEnabled=false;
   if(label is not null)label.Text="Updating…";
   button.ToolTip=string.IsNullOrWhiteSpace(AutoUpdater.StatusText)?"Installing update…":AutoUpdater.StatusText;
   if(!string.IsNullOrWhiteSpace(AutoUpdater.StatusText))SetupNote(AutoUpdater.StatusText);
   return;
  }
  button.IsEnabled=true;
  if(AutoUpdater.Current is { } ready)
  {
   if(label is not null)label.Text=AutoUpdater.CanSelfInstall?$"Update to {ready.Tag}":$"Download {ready.Tag}";
   button.ToolTip=AutoUpdater.CanSelfInstall?"Download, verify and install the latest build automatically":"Opens the release page in your browser";
  }
  else
  {
   if(label is not null)label.Text="Check for updates";
   button.ToolTip="Checks GitHub for a newer release of Valorant Director";
  }
 }
 async Task CheckOrInstallUpdateAsync()
 {
  if(AutoUpdater.Installing)return;
  if(AutoUpdater.Current is { } ready)
  {
   SetupNote("Starting update…");
   RefreshUpdateButton();
   var err=await AutoUpdater.InstallAsync(ready);
   if(closed)return;
   if(err is not null){SetupNote(err);RefreshUpdateButton();}
   else Close();
   return;
  }
  if(setupUpdates is { } button)button.IsEnabled=false;
  SetupNote("Checking GitHub for updates…");
  var (found,message)=await AutoUpdater.CheckNowAsync();
  if(closed)return;
  RefreshUpdateButton();
  SetupNote(found is not null?$"{message} — click {(AutoUpdater.CanSelfInstall?$"Update to {found.Tag}":$"Download {found.Tag}")} to install.":message);
 }
 async void ChooseWorkspace()
 {
  var current=PreparationStorage.AvailableRoot(AppContext.BaseDirectory);
  var dialog=new OpenFolderDialog{Title="Choose working & cache folder (outside the app folder)",InitialDirectory=current is not null&&Directory.Exists(current)?current:""};
  if(dialog.ShowDialog(this)!=true||closed||PageName!="setup")return;
  try
  {
   var target=PreparationStorage.LocalPath(dialog.FolderName);
   PreparationStorage.Disjoint(target,AppContext.BaseDirectory);
   var moved=false;
   var stoppedImport=false;
   try
   {
    if(current is not null&&!Same(current,target)&&PreparationStorage.HasCachedData(current))
    {
     var answer=MessageBox.Show(this,$"Existing prepared maps, agents, skins, and replays were found in:\n{current}\n\nMove them to the new folder so you don't have to prepare them again?","Move cached files?",MessageBoxButton.YesNoCancel,MessageBoxImage.Question);
     if(answer==MessageBoxResult.Cancel||closed||PageName!="setup")return;
     if(answer==MessageBoxResult.Yes)
     {
      SetupNote("Moving cached maps and replays…");
      AutomaticReplayImport.Stop();stoppedImport=true;
      await Task.Run(()=>PreparationStorage.MigrateWorkspace(current,target,msg=>Dispatcher.BeginInvoke(()=>SetupNote(msg))));
      moved=true;
     }
    }
    PreparationStorage.SaveChoice(AppContext.BaseDirectory,target);
    AutomaticReplayImport.Restart(Application.Current);stoppedImport=false;
    ReplayPacks.Rediscover();
    await(SetupChecking=RecheckSetupAsync());
    SetupNote(moved?"Cached files moved and working folder saved.":"Working folder saved. New map preparations use it right away.");
   }
   finally{if(stoppedImport)AutomaticReplayImport.Start(Application.Current);}
  }
  catch(Exception error)when(error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException)
  {SetupNote("Could not use that folder: "+error.Message);}
 }
 async void ResetWorkspace()
 {
  try
  {
   var current=PreparationStorage.AvailableRoot(AppContext.BaseDirectory);
   var defaultRoot=Path.Combine(LinkPaths.Local,"VALORANT Movie Maker","workspace");
   var moved=false;
   var stoppedImport=false;
   try
   {
    if(current is not null&&!Same(current,defaultRoot)&&PreparationStorage.HasCachedData(current))
    {
     var answer=MessageBox.Show(this,$"Existing prepared maps, agents, skins, and replays were found in:\n{current}\n\nMove them back to the default folder?\n{defaultRoot}","Move cached files?",MessageBoxButton.YesNoCancel,MessageBoxImage.Question);
     if(answer==MessageBoxResult.Cancel||closed||PageName!="setup")return;
     if(answer==MessageBoxResult.Yes)
     {
      SetupNote("Moving cached maps and replays…");
      AutomaticReplayImport.Stop();stoppedImport=true;
      await Task.Run(()=>PreparationStorage.MigrateWorkspace(current,defaultRoot,msg=>Dispatcher.BeginInvoke(()=>SetupNote(msg))));
      moved=true;
     }
    }
    PreparationStorage.SaveChoice(AppContext.BaseDirectory,null);
    AutomaticReplayImport.Restart(Application.Current);stoppedImport=false;
    ReplayPacks.Rediscover();
    await(SetupChecking=RecheckSetupAsync());
    SetupNote(moved?"Cached files moved and reset to the default working folder.":"Reset to the default working folder.");
   }
   finally{if(stoppedImport)AutomaticReplayImport.Start(Application.Current);}
  }
  catch(Exception error)when(error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException)
  {SetupNote("Could not reset the working folder: "+error.Message);}
 }
}
