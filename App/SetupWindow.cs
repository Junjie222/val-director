using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using static ValorantMvm.LoaderTheme;

namespace ValorantMvm;

// Home entry is optional. Existing prepared projects do not depend on completing setup.
sealed class SetupWindow : Window
{
 readonly StackPanel rows=new();readonly TextBlock status=Note("Checking available features…");readonly ReadinessSession session;
 readonly PhotographicSettings settings=new();readonly Button copyDiagnostics,locateBlender;string diagnostics="";bool closing,allowClose;
 internal SetupWindow(Window owner)
 {
  Owner=owner;Title="Setup";Width=620;MinWidth=580;MinHeight=340;MaxHeight=640;SizeToContent=SizeToContent.Height;WindowStartupLocation=WindowStartupLocation.CenterOwner;
  Background=InkB;Foreground=TextB;FontFamily=Body;FontSize=13;InheritanceBehavior=InheritanceBehavior.SkipToThemeNow;UseLayoutRounding=true;StudioWindow.DarkTitle(this);
  var page=new Grid{Margin=new Thickness(24)};
  page.RowDefinitions.Add(new(){Height=GridLength.Auto});page.RowDefinitions.Add(new(){Height=GridLength.Auto});page.RowDefinitions.Add(new(){Height=new GridLength(1,GridUnitType.Star)});page.RowDefinitions.Add(new(){Height=GridLength.Auto});
  page.Children.Add(new TextBlock{Text="Setup",FontFamily=Display,FontSize=28,Foreground=TextB,Margin=new Thickness(0,0,0,12)});
  status.Margin=new Thickness(0,0,0,12);Grid.SetRow(status,1);page.Children.Add(status);
  var features=new ScrollViewer{Content=rows,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};Grid.SetRow(features,2);page.Children.Add(features);
  var buttons=new DockPanel{LastChildFill=false};var close=Push("Close",Close);close.Margin=new Thickness(0);DockPanel.SetDock(close,Dock.Right);buttons.Children.Add(close);
  var actions=new StackPanel{Orientation=Orientation.Horizontal};actions.Children.Add(Push("Recheck",async()=>await RecheckAsync()));locateBlender=Push("Locate Blender",ChooseBlender);actions.Children.Add(locateBlender);copyDiagnostics=Push("Copy diagnostics",CopyDiagnostics);copyDiagnostics.IsEnabled=false;actions.Children.Add(copyDiagnostics);buttons.Children.Add(actions);
  var footer=new Border{BorderBrush=LineHiB,BorderThickness=new Thickness(0,1,0,0),Padding=new Thickness(0,16,0,0),Margin=new Thickness(0,16,0,0),Child=buttons};Grid.SetRow(footer,3);page.Children.Add(footer);Content=page;
  session=new(ReleaseReadiness.Default().SnapshotAsync);Loaded+=(_,_)=>Checking=RecheckAsync();Closing+=OnClosing;
 }
 // For --check-start: the first check and what it showed.
 internal Task? Checking {get;private set;}internal ReadinessSnapshot? Shown {get;private set;}
 async Task RecheckAsync()
 {
  if(closing)return;status.Text="Checking available features…";status.Visibility=Visibility.Visible;
  try{await session.RecheckAsync(snapshot=>{if(closing)return;ShowSnapshot(snapshot);});}
  catch(Exception error)when(error is IOException or UnauthorizedAccessException or TimeoutException or InvalidOperationException or ArgumentException){if(!closing){diagnostics="Setup check failed: "+error;copyDiagnostics.IsEnabled=true;status.Text="Check failed. Recheck or copy diagnostics.";}}
 }
 void ShowSnapshot(ReadinessSnapshot snapshot)
 {
  Shown=snapshot;status.Visibility=Visibility.Collapsed;rows.Children.Clear();diagnostics=string.Join(Environment.NewLine+Environment.NewLine,snapshot.Items.Select(item=>$"{item.Feature}: {item.State}\n{item.Explanation}\n{item.Diagnostics}".TrimEnd()));copyDiagnostics.IsEnabled=true;
  // Without the material pack Blender has no use here.
  locateBlender.Visibility=snapshot.Items.Any(i=>i is {Feature:"Photographic GPU stills",State:ReadinessState.Missing,NextAction:ReadinessAction.Instructions})?Visibility.Collapsed:Visibility.Visible;
  foreach(var item in snapshot.Items)
  {
   var row=new Grid{Margin=new Thickness(0,4,0,4)};row.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});row.ColumnDefinitions.Add(new(){Width=new GridLength(95)});row.ColumnDefinitions.Add(new(){Width=new GridLength(114)});row.RowDefinitions.Add(new(){Height=GridLength.Auto,MinHeight=34});row.RowDefinitions.Add(new(){Height=GridLength.Auto});
   row.Children.Add(new TextBlock{Text=item.Feature,Foreground=TextB,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,12,0)});
   var state=new TextBlock{Text=item.State.ToString(),Foreground=item.State==ReadinessState.Ready?MutedB:AccentB,VerticalAlignment=VerticalAlignment.Center};Grid.SetColumn(state,1);row.Children.Add(state);
   if(item.NextAction==ReadinessAction.PrepareMap){var prepare=Push("Prepare map",()=>{new MapPreparationWindow(this).ShowDialog();});prepare.Margin=new Thickness(0);prepare.HorizontalAlignment=HorizontalAlignment.Right;Grid.SetColumn(prepare,2);row.Children.Add(prepare);}
   if(item is {NextAction:ReadinessAction.ChooseFfmpeg,State:not ReadinessState.Ready}){var locate=Push("Locate ffmpeg",ChooseFfmpeg);locate.Margin=new Thickness(0);locate.HorizontalAlignment=HorizontalAlignment.Right;Grid.SetColumn(locate,2);row.Children.Add(locate);}
   if(item.State!=ReadinessState.Ready){var detail=Note(FailureSummary(item));detail.Margin=new Thickness(0,1,0,6);Grid.SetRow(detail,1);Grid.SetColumnSpan(detail,3);row.Children.Add(detail);}
   rows.Children.Add(row);
  }
 }
 static string FailureSummary(ReadinessItem item)=>item switch
 {
  {Feature:"Preparation workspace"}=>"Working folder is unavailable.",
  {Feature:"Map preparation",NextAction:ReadinessAction.PrepareMap}=>"VALORANT was not found. Choose its folder in Prepare map.",
  {Feature:"Map preparation",State:ReadinessState.Missing}=>"Map tools are not installed.",
  {Feature:"Map preparation",State:ReadinessState.Error,NextAction:ReadinessAction.Instructions}=>"The map tools are not complete. Unzip the download again.",
  {NextAction:ReadinessAction.ChooseFfmpeg}=>"Needs ffmpeg. MP4 (H.264) works without it.",
  {Feature:"Photographic GPU stills",NextAction:ReadinessAction.ChooseBlender}=>"Blender was not found.",
  {Feature:"Photographic GPU stills",State:ReadinessState.Unsupported}=>"No supported Cycles GPU was found.",
  _=>item.Explanation.Split(new[]{". "},2,StringSplitOptions.None)[0].TrimEnd('.')+"."
 };
 void CopyDiagnostics()
 {
  try{Clipboard.SetText(diagnostics);}
  catch(System.Runtime.InteropServices.ExternalException){status.Text="Could not copy diagnostics. Try again.";status.Visibility=Visibility.Visible;}
 }
 async void ChooseBlender()
 {
  if(closing)return;var dialog=new OpenFileDialog{Title="Locate Blender",Filter="Blender (blender.exe)|blender.exe",CheckFileExists=true,Multiselect=false};if(dialog.ShowDialog(this)!=true)return;
  try{settings.SaveBlender(dialog.FileName);await RecheckAsync();}
  catch(Exception error)when(error is IOException or UnauthorizedAccessException or ArgumentException){status.Text="The Blender location could not be saved: "+error.Message;status.Visibility=Visibility.Visible;}
 }
 async void ChooseFfmpeg()
 {
  if(closing||await FfmpegLocator.AskAsync(this) is not { } answer||closing)return;if(answer.Found)await RecheckAsync();else{status.Text=answer.Text;status.Visibility=Visibility.Visible;}
 }
 async void OnClosing(object? sender,CancelEventArgs args)
 {
  if(allowClose)return;args.Cancel=true;if(closing)return;closing=true;IsEnabled=false;status.Text="Stopping the dependency check…";status.Visibility=Visibility.Visible;
  await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
  try{await session.DisposeAsync();}catch(Exception error)when(error is IOException or InvalidOperationException or TimeoutException){}finally{allowClose=true;Close();}
 }
 static TextBlock Note(string text)=>new(){Text=text,TextWrapping=TextWrapping.Wrap,Foreground=MutedB,Style=new Style(typeof(TextBlock))};
 static Button Push(string label,Action click)
 {
  var button=new Button{Content=label,Foreground=TextB,Background=PanelB,BorderBrush=LineHiB,Padding=new Thickness(12,7,12,7),Margin=new Thickness(0,0,8,0),Style=new Style(typeof(Button))};button.Click+=(_,_)=>click();return button;
 }
}
