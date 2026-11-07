using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
namespace ValorantMvm;
// The Studio's error dialog: the message in plain words, "Copy details" (the message, the error chain, build, OS, GPU, replay and the last
// action, for a bug report) and OK. The crash variant also opens the saved report and closes the app. Off-screen (automation) it is shown
// without blocking, beside the other off-screen windows, and kept in LastForChecks.
sealed class ErrorDialog : Window
{
 internal static ErrorDialog? LastForChecks {get;private set;}
 internal string Message {get;}
 internal string DetailsText {get;}
 internal Button CopyButton {get;}
 internal Button OkButton {get;}
 internal Button? ReportButton {get;}
 internal ErrorDialog(string title,string message,string? details,string? reportPath=null)
 {
  Message=message;var now=DateTimeOffset.UtcNow;
  var lines=new List<string>{"Valorant Director · "+title,message,"","Time (UTC): "+CrashReporter.Utc(now),CrashReporter.EnvironmentLines(now)};
  if(reportPath is not null)lines.Add("Report: "+reportPath);if(details is not null){lines.Add("");lines.Add("Details:");lines.Add(details);}DetailsText=string.Join(Environment.NewLine,lines);
  Title=title;Width=480;SizeToContent=SizeToContent.Height;ResizeMode=ResizeMode.NoResize;ShowInTaskbar=false;
  Background=TryFindResource("Panel") as Brush??new SolidColorBrush(Color.FromRgb(28,28,28));Foreground=TryFindResource("Text") as Brush??Brushes.Gainsboro;
  var icon=new TextBlock{Text="",FontFamily=new FontFamily("Segoe MDL2 Assets"),FontSize=22,Foreground=new SolidColorBrush(Color.FromRgb(0xE5,0x57,0x5F)),VerticalAlignment=VerticalAlignment.Top,Margin=new(16,16,12,0)};
  var text=new StackPanel{Margin=new(0,14,18,0)};
  text.Children.Add(new TextBlock{Text=title,FontSize=14,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap});
  text.Children.Add(new TextBlock{Text=message,TextWrapping=TextWrapping.Wrap,Margin=new(0,6,0,0),MaxWidth=388,HorizontalAlignment=HorizontalAlignment.Left});
  var body=new DockPanel();DockPanel.SetDock(icon,Dock.Left);body.Children.Add(icon);body.Children.Add(text);
  CopyButton=new Button{Name="CopyDetails",Content="Copy details",MinWidth=104,ToolTip="Copy the message, error details, build, system and GPU information for a bug report"};
  OkButton=new Button{Name="CloseError",Content=reportPath is null?"OK":"Close app",MinWidth=90,IsDefault=true,IsCancel=true,Style=TryFindResource("Primary") as Style,Margin=new(0)};
  var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new(16,16,16,14)};
  if(reportPath is not null){ReportButton=new Button{Name="OpenReport",Content="Open report",MinWidth=104,ToolTip=reportPath};ReportButton.Click+=(s,e)=>CrashReporter.OpenReport(reportPath);buttons.Children.Add(ReportButton);}
  buttons.Children.Add(CopyButton);buttons.Children.Add(OkButton);
  CopyButton.Click+=(s,e)=>{CrashReporter.Copy(DetailsText);CopyButton.Content="Copied";};OkButton.Click+=(s,e)=>Close();
  Content=new StackPanel{Children={body,buttons}};StudioWindow.DarkTitle(this);
 }
 // Modal for the user (null once closed); off-screen it stays open without blocking and is returned.
 internal static ErrorDialog? Show(Window? owner,string title,string message,Exception? error)=>Show(owner,title,message,error?.ToString());
 internal static ErrorDialog? Show(Window? owner,string title,string message,string? details,string? reportPath=null)
 {
  var d=new ErrorDialog(title,message,details,reportPath);LastForChecks=d;
  if(owner is {IsLoaded:true})d.Owner=owner;d.WindowStartupLocation=d.Owner is null?WindowStartupLocation.CenterScreen:WindowStartupLocation.CenterOwner;
  if(NativePlacement.Offscreen){d.WindowStartupLocation=WindowStartupLocation.Manual;d.Left=NativePlacement.Left+80;d.Top=NativePlacement.Top+80;d.ShowActivated=false;d.Show();return d;}
  if(d.Owner is null)d.Topmost=true;d.ShowDialog();return null;
 }
 // The fatal-crash dialog (CrashReporter.CrashDialog): the app closes once it is dismissed.
 internal static bool ShowCrash(string reportPath,string summary,string? recoveryPath)
 {
  var message="Valorant Director hit an error it cannot recover from and has to close. "+(recoveryPath is null?"":"Your unsaved changes were kept in a recovered copy that the start screen offers next time. ")+"A report was saved: "+reportPath+Environment.NewLine+Environment.NewLine+summary;
  string? report;try{report=File.ReadAllText(reportPath);}catch(Exception error)when(error is IOException or UnauthorizedAccessException){report=null;}
  Show(null,"Valorant Director has to close",message,report,reportPath);return true;
 }
}
