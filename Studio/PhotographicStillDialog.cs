using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ValorantMvm;

sealed class PhotographicStillDialog : Window
{
 internal sealed record Selection(int Width,int Height,int Samples,string Folder,bool SoftFill,bool IsProof=false,bool? OpenFolder=null)
 {
  internal Selection AsProof(){var size=PhotographicRequest.ProofSize(Width,Height);return this with{Width=size.Width,Height=size.Height,Samples=32,IsProof=true};}
 }
 internal Selection? Selected {get;private set;}
 internal PhotographicStillDialog(Window owner)
 {
  Owner=owner;Title="Photographic still";Width=540;SizeToContent=SizeToContent.Height;ResizeMode=ResizeMode.NoResize;WindowStartupLocation=WindowStartupLocation.CenterOwner;ShowInTaskbar=false;Background=(Brush)Application.Current.FindResource("Panel");StudioWindow.DarkTitle(this);
  var body=new StackPanel{Margin=new(20)};Content=body;
  body.Children.Add(new TextBlock{Text="Photographic materials",FontSize=21,Foreground=(Brush)Application.Current.FindResource("Text"),Margin=new(0,0,0,8)});
  body.Children.Add(Props.Note("A reworked still using skin scattering, fabric shading and scanned map surfaces. Character designs, poses and map geometry stay recognizable."));
  var size=new ComboBox{Name="PhotographicResolution",ItemsSource=RenderSettings.Sizes.Select(s=>s.Label).ToArray(),SelectedIndex=RenderSettings.Size};Props.Row(body,"Resolution",size);
  var samples=new ComboBox{Name="PhotographicSamples",IsEditable=true,ItemsSource=new[]{"32","64","128","256","512","1024"},Text="128"};Props.Row(body,"Samples",samples);
  body.Children.Add(Props.Note("Start with 64–128 samples to judge the new materials. This still uses Blender/Cycles; its timing differs from the original renderer."));
  var fill=new CheckBox{Name="PhotographicSoftFill",Content="Soft camera fill",IsChecked=false,Margin=new(6,8,0,8),ToolTip="Optional extra light beside the camera. Leave off to keep the scene's authored lighting."};body.Children.Add(fill);
  var folder=new TextBox{Name="PhotographicFolder",Text=RenderSettings.OutputFolder};Props.Row(body,"Folder",folder);
  body.Children.Add(Props.Note("Still PNG output. Your MVM scene effects, depth of field and Look are applied after the photographic materials."));
  var message=Props.Note("");body.Children.Add(message);
  var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new(0,14,0,0)};body.Children.Add(actions);
  actions.Children.Add(new Button{Content="Cancel",IsCancel=true,MinWidth=90});var render=new Button{Name="PhotographicRenderConfirm",Content="Render still",MinWidth=120,IsDefault=true,Style=(Style)Application.Current.FindResource("Primary")};actions.Children.Add(render);
  render.Click+=(_,_)=>
  {
   if(!int.TryParse(samples.Text,NumberStyles.Integer,CultureInfo.InvariantCulture,out var count)||count is <1 or >65536){message.Text="Samples must be a whole number from 1 to 65536.";samples.Focus();return;}
   if(CineProjectStore.FolderProblem(folder.Text.Trim()) is { } problem){message.Text=problem;folder.Focus();return;}
   var dimensions=RenderSettings.Sizes[Math.Clamp(size.SelectedIndex,0,RenderSettings.Sizes.Length-1)];Selected=new(dimensions.Width,dimensions.Height,count,folder.Text.Trim(),fill.IsChecked==true);DialogResult=true;
  };
 }
}
