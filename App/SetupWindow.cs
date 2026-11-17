using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using static ValorantMvm.LoaderTheme;

namespace ValorantMvm;

// Home entry is optional. Existing prepared projects do not depend on completing setup.
sealed class SetupWindow : Window
{
 readonly StackPanel rows=new();readonly TextBlock status=Note("Checking available features…");readonly ReadinessSession session;
 readonly PhotographicSettings settings=new();bool closing,allowClose;
 internal SetupWindow(Window owner)
 {
  Owner=owner;Title="Setup";Width=760;Height=720;MinWidth=620;MinHeight=500;WindowStartupLocation=WindowStartupLocation.CenterOwner;
  Background=InkB;Foreground=TextB;FontFamily=Body;FontSize=13;InheritanceBehavior=InheritanceBehavior.SkipToThemeNow;UseLayoutRounding=true;StudioWindow.DarkTitle(this);
  var page=new StackPanel{Margin=new Thickness(28)};
  page.Children.Add(new TextBlock{Text="Setup",FontFamily=Display,FontSize=28,Foreground=TextB,Margin=new Thickness(0,0,0,12)});
  page.Children.Add(Note("Check which features are available on this PC. Prepared projects and native stills do not need Blender or preparation tools. This check does not render, extract assets or download anything."));
  status.Margin=new Thickness(0,16,0,10);page.Children.Add(status);page.Children.Add(rows);
  var buttons=new WrapPanel{Margin=new Thickness(0,18,0,0)};buttons.Children.Add(Push("Recheck",async()=>await RecheckAsync()));buttons.Children.Add(Push("Locate Blender",ChooseBlender));buttons.Children.Add(Push("Close",Close));page.Children.Add(buttons);
  Content=new ScrollViewer{Content=page,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
  session=new(ReleaseReadiness.Default().SnapshotAsync);Loaded+=async(_,_)=>await RecheckAsync();Closing+=OnClosing;
 }
 async Task RecheckAsync()
 {
  if(closing)return;status.Text="Checking available features…";
  try{await session.RecheckAsync(snapshot=>{if(closing)return;ShowSnapshot(snapshot);});}
  catch(Exception error)when(error is IOException or UnauthorizedAccessException or TimeoutException or InvalidOperationException or ArgumentException){if(!closing)status.Text="Setup could not finish this check. Recheck or review your configured locations. "+error.Message;}
 }
 void ShowSnapshot(ReadinessSnapshot snapshot)
 {
  status.Text=snapshot.NativeStillsAvailable?"Prepared projects and native stills remain available. Optional features are listed below.":"Studio's startup check found a graphics requirement that needs attention.";rows.Children.Clear();
  foreach(var item in snapshot.Items)
  {
   var section=new StackPanel{Margin=new Thickness(0,12,0,0)};
   section.Children.Add(new TextBlock{Text=item.Feature+" · "+item.State,FontSize=15,Foreground=item.State==ReadinessState.Ready?TextB:AccentB,FontWeight=FontWeights.SemiBold});
   var explanation=Note(item.Explanation);explanation.Margin=new Thickness(0,5,0,7);section.Children.Add(explanation);
   section.Children.Add(Push(item.NextAction switch{ReadinessAction.ChooseBlender=>"Locate Blender",ReadinessAction.PrepareMap=>"Prepare map",ReadinessAction.Recheck=>"Recheck",_=>"Instructions"},()=>Act(item)));
   if(!string.IsNullOrWhiteSpace(item.Diagnostics))section.Children.Add(new Expander{Header="Diagnostic details",Foreground=MutedB,Content=new TextBox{Text=item.Diagnostics,IsReadOnly=true,TextWrapping=TextWrapping.Wrap,Background=PanelB,Foreground=MutedB,BorderThickness=new Thickness(0),Padding=new Thickness(8),Style=new Style(typeof(TextBox))},Margin=new Thickness(0,6,0,0)});
   rows.Children.Add(section);
  }
 }
 async void Act(ReadinessItem item)
 {
  if(item.NextAction==ReadinessAction.ChooseBlender){ChooseBlender();return;}
  if(item.NextAction==ReadinessAction.PrepareMap){new MapPreparationWindow(this).ShowDialog();return;}
  if(item.NextAction==ReadinessAction.Recheck){await RecheckAsync();return;}
  var text=item.Feature switch
  {
   "Map preparation"=>"This build does not include complete map preparation tools. Use already prepared maps, or obtain a qualified map preparation bundle for this Studio version. Prepare map checks the installed bundle against your exact local executable, mappings and native map before preparation.",
   "Preparation workspace"=>"Preparation writes to your local application data folder by default. For another local disk, set MVM_WORKSPACE_ROOT to an absolute writable folder separate from the application, game and asset folders, then restart. It must not be a drive root, network folder or redirected folder. Correct an existing environment override before rechecking.",
   "Photographic GPU stills"=>"Locate an installed 64-bit Blender with Cycles. In Blender, enable a supported NVIDIA OPTIX or CUDA device in Preferences > System > Cycles Render Devices. Recheck here to see the actual backend and device findings. This photographic backend currently requires GPU rendering. Native stills remain available. MVM_BLENDER_EXE overrides your saved selection; MVM_PHOTOGRAPHIC_WORK controls working storage. Restore photographic renderer/material files from the matching application bundle when missing or damaged.",
   _=>"Restore the matching application bundle when tools or their SHA-256 pins are missing or changed. Existing prepared projects do not require new preparation. Review diagnostic details and the Home startup notices for storage, encoder or graphics requirements."
  };
  MessageBox.Show(this,text,"Setup instructions",MessageBoxButton.OK,MessageBoxImage.Information);
 }
 async void ChooseBlender()
 {
  if(closing)return;var dialog=new OpenFileDialog{Title="Locate Blender",Filter="Blender (blender.exe)|blender.exe",CheckFileExists=true,Multiselect=false};if(dialog.ShowDialog(this)!=true)return;
  try{settings.SaveBlender(dialog.FileName);await RecheckAsync();}
  catch(Exception error)when(error is IOException or UnauthorizedAccessException or ArgumentException){status.Text="The Blender location could not be saved: "+error.Message;}
 }
 async void OnClosing(object? sender,CancelEventArgs args)
 {
  if(allowClose)return;args.Cancel=true;if(closing)return;closing=true;IsEnabled=false;status.Text="Stopping the dependency check…";
  try{await session.DisposeAsync();}catch(Exception error)when(error is IOException or InvalidOperationException or TimeoutException){}finally{allowClose=true;Close();}
 }
 static TextBlock Note(string text)=>new(){Text=text,TextWrapping=TextWrapping.Wrap,Foreground=MutedB,Style=new Style(typeof(TextBlock))};
 static Button Push(string label,Action click)
 {
  var button=new Button{Content=label,Foreground=TextB,Background=PanelB,BorderBrush=LineHiB,Padding=new Thickness(14,7,14,7),Margin=new Thickness(0,0,8,0),Style=new Style(typeof(Button))};button.Click+=(_,_)=>click();return button;
 }
}
