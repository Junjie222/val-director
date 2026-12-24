using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace ValorantMvm;

// Asset-free project/settings and actual WPF dialog checks; never starts a GPU viewport.
static class CustomSamplingVerification
{
 static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
 {
  yield return parent;
  foreach(var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
   foreach(var item in Descendants(child))yield return item;
 }
 static T Control<T>(RenderDialog dialog,string name) where T:FrameworkElement=>Descendants(dialog).OfType<T>().Single(c=>c.Name==name);
 public static void Run(string root)
 {
  root=Path.GetFullPath(root);if(Directory.Exists(root)||File.Exists(root))throw new IOException("Verification output must be new.");Directory.CreateDirectory(root);
  var checks=new List<string>();void Check(bool ok,string name){if(!ok)throw new InvalidDataException(name);checks.Add(name);}
  var oldQuality=RenderSettings.Quality;var oldBudget=RenderSettings.CustomSampleBudget;var oldSize=RenderSettings.Size;var oldRate=RenderSettings.CustomFrameRate;var oldSpeed=RenderSettings.Speed;
  var oldFolder=RenderSettings.OutputFolder;var oldOpen=RenderSettings.OpenFolderWhenDone;var oldComposition=RenderSettings.CaptureComposition();var oldPasses=RenderSettings.Passes;
  var oldTrace=Environment.GetEnvironmentVariable("MVM_EXPORT_PATHTRACE");var oldSpp=Environment.GetEnvironmentVariable("MVM_EXPORT_SPP");Window? owner=null;
  try
  {
   Environment.SetEnvironmentVariable("MVM_EXPORT_PATHTRACE",null);Environment.SetEnvironmentVariable("MVM_EXPORT_SPP",null);RenderSettings.CustomSampleBudget=null;
   var legacy=CineProject.CreateNew("Custom samples",new string('a',64),Path.Combine(root,"owned.vrf"),new DateTimeOffset(2026,11,1,0,0,0,TimeSpan.Zero));
   var legacyBytes=CineProjectStore.Serialize(legacy);Check(!System.Text.Encoding.UTF8.GetString(legacyBytes).Contains("SampleBudget",StringComparison.Ordinal),"Absent custom sample budgets omit the field in legacy projects.");
   var defaults=new[]{0,64,256,1024,16};
   for(var id=0;id<defaults.Length;id++){RenderSettings.Quality=id;Check(RenderSettings.Samples==defaults[id],$"Null custom budget preserves stable quality ID {id}.");}
   foreach(var budget in new[]{1,2,4,8,16,65536})
   {
    var project=legacy.Copy();project.Render.Quality=4;project.Render.SampleBudget=budget;project.Render.Size=3;project.Render.FrameRate="300";project.Render.Speed=.5;
    var bytes=CineProjectStore.Serialize(project);var path=Path.Combine(root,$"samples-{budget}.mvmcine");File.WriteAllBytes(path,bytes);var read=CineProjectStore.Read(path);
    Check(read.Render.SampleBudget==budget&&read.Render.Quality==4&&read.Render.Size==3&&read.Render.FrameRate=="300"&&read.Render.Speed==.5&&CineProjectStore.Serialize(read).AsSpan().SequenceEqual(bytes),$"Custom {budget} samples round trips without changing quality, resolution, fps or speed.");
    RenderSettings.Quality=4;RenderSettings.CustomSampleBudget=budget;Check(RenderSettings.Samples==budget,$"Export settings use the exact {budget}-sample budget.");
    var request=RenderPreviewRequest.Create(new(),4,3840,2160,budget);Check(request.Samples==budget&&request.Width==1280&&request.Height==720,$"Preview uses the exact {budget}-sample budget.");
    RenderSettings.Quality=0;Check(RenderSettings.Samples==0&&RenderPreviewRequest.Create(new(),0,1920,1080,budget).Samples==0,"Fast remains raster with zero traced samples.");
   }
   foreach(var invalid in new[]{0,-1,65537,int.MaxValue})
   {
    var rejected=false;try{RenderSettings.CustomSampleBudget=invalid;}catch(ArgumentOutOfRangeException){rejected=true;}Check(rejected,$"Global settings reject sample budget {invalid}.");
    var project=legacy.Copy();project.Render.SampleBudget=invalid;rejected=false;try{CineProjectStore.Validate(project);}catch(InvalidDataException){rejected=true;}Check(rejected,$"Project validation rejects sample budget {invalid}.");
    rejected=false;try{RenderPreviewRequest.Create(new(),4,1280,720,invalid);}catch(ArgumentOutOfRangeException){rejected=true;}Check(rejected,$"Preview rejects sample budget {invalid}.");
   }
   RenderSettings.OutputFolder=Path.Combine(root,"renders");Directory.CreateDirectory(RenderSettings.OutputFolder);RenderSettings.OpenFolderWhenDone=false;RenderSettings.Size=3;RenderSettings.CustomFrameRate="300";RenderSettings.Speed=.5;RenderSettings.Passes=new();
   RenderSettings.Quality=4;RenderSettings.CustomSampleBudget=null;RenderSettings.RestoreComposition(new(){AdaptiveSampling=false});
   owner=new Window{Width=1,Height=1,ShowActivated=false,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.Manual,Left=-20000,Top=-20000};owner.Show();
   RenderDialog Dialog()=>new(owner,"Shot",1000,"Work area",1000,allowBoth:true,initial:RenderDialog.Target.Window){ShowActivated=false,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.Manual,Left=-20000,Top=-20000};
   foreach(var budget in new[]{1,2,4,8})
   {
    var dialog=Dialog();try
    {
     var samples=Control<ComboBox>(dialog,"RenderSamples");samples.Text=budget.ToString();Check(dialog.CreatePreviewRequest().Samples==budget,$"WPF draft preview uses {budget} samples.");
     Check(Descendants(dialog).OfType<TextBlock>().Any(t=>t.Text.Contains($"{budget} samples/frame",StringComparison.Ordinal)&&t.Text.Contains("600 frames",StringComparison.Ordinal)),"WPF estimate uses the custom budget while retaining 4K, 300 fps and half speed.");
     Exception? failure=null;dialog.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>{try{
      dialog.UpdateLayout();samples.ApplyTemplate();var editable=samples.Template.FindName("PART_EditableTextBox",samples) as TextBox;
      Check(editable is not null&&editable.Visibility==Visibility.Visible&&editable.Text==budget.ToString(),"Loaded editable sample field displays the actual active budget.");
      var field=editable!;field.Text=(budget+1).ToString();Check(dialog.CreatePreviewRequest().Samples==budget+1,"Typing directly into the visible sample field updates the render budget.");field.Text=budget.ToString();
      Check(!Control<ComboBox>(dialog,"RenderQuality").Items.Cast<string>().Any(x=>x.Contains("samples",StringComparison.Ordinal)),"Quality selector does not advertise a stale preset sample count.");
      Check(Descendants(dialog).OfType<TextBlock>().Any(t=>t.Text.Contains($"ACTIVE: {budget} samples per frame",StringComparison.Ordinal)),"Custom override is explicitly labelled with the active budget.");
      Control<Button>(dialog,"RenderConfirm").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}catch(Exception error){failure=error;dialog.Close();}}));
     var confirmed=dialog.ShowDialog();if(failure is not null)throw new InvalidDataException("Loaded sample field regression.",failure);Check(confirmed==true,$"Custom {budget} samples confirms through the actual WPF Render button.");
     Check(RenderSettings.CustomSampleBudget==budget&&RenderSettings.Samples==budget&&RenderSettings.Quality==4&&RenderSettings.Size==3&&RenderSettings.CustomFrameRate=="300"&&RenderSettings.Speed==.5,$"Confirming {budget} samples preserves other output choices.");
    }finally{dialog.Close();}
   }
   var cancel=Dialog();try
   {
    Control<ComboBox>(cancel,"RenderSamples").Text="1";
    cancel.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>cancel.DialogResult=false));
    Check(cancel.ShowDialog()!=true&&RenderSettings.CustomSampleBudget==8,"Canceling the modal dialog does not leak its custom sample draft.");
   }finally{cancel.Close();}
   var presets=Dialog();try
   {
    var samples=Control<ComboBox>(presets,"RenderSamples");var quality=Control<ComboBox>(presets,"RenderQuality");
    foreach(var id in new[]{1,2,3,4}){samples.Text="2";quality.SelectedIndex=RenderSettings.QualityDisplayRow(id);Check(presets.CreatePreviewRequest().Quality==id&&int.Parse(samples.Text)==defaults[id],$"Selecting quality {id} restores that preset budget without changing its stable ID.");}
    samples.Text="4";Control<Button>(presets,"RenderSamplesReset").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Check(samples.Text=="16","Preset reset restores Cinematic Lite's sixteen samples.");
    samples.Text="0";Control<Button>(presets,"CompositionRenderPreview").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Check(Control<TextBlock>(presets,"CompositionPreviewStatus").Text.Contains("whole number",StringComparison.Ordinal),"The preview button rejects invalid sample text.");
    quality.SelectedIndex=RenderSettings.QualityDisplayRow(0);Check(!samples.IsEnabled&&presets.CreatePreviewRequest().Samples==0,"Fast disables the Samples control and previews raster.");
   }finally{presets.Close();}
   using(var match=new ReplayRosterVerification.Sample("AB",[]))
   {
    var before=ReplayPacks.Active;RenderSettings.Quality=4;ReplayPacks.Activate(match.ReadFlat());var flat=Dialog();
    try{Check(Control<ComboBox>(flat,"RenderQuality").Items.Count==1&&flat.CreatePreviewRequest().Quality==0&&Descendants(flat).OfType<TextBlock>().Any(t=>t.Text.Contains(RenderSettings.TracingProblem!,StringComparison.Ordinal)),"On a flat map the Render window offers Fast only and says why.");}
    finally{flat.Close();ReplayPacks.Activate(before);}
   }
   File.WriteAllText(Path.Combine(root,"verification.json"),JsonSerializer.Serialize(new{Complete=true,AssetFree=true,GpuRendered=false,Checks=checks},new JsonSerializerOptions{WriteIndented=true}));
  }
  finally
  {
   owner?.Close();RenderSettings.Quality=oldQuality;RenderSettings.CustomSampleBudget=oldBudget;RenderSettings.Size=oldSize;RenderSettings.CustomFrameRate=oldRate;RenderSettings.Speed=oldSpeed;RenderSettings.OutputFolder=oldFolder;RenderSettings.OpenFolderWhenDone=oldOpen;RenderSettings.RestoreComposition(oldComposition);RenderSettings.Passes=oldPasses;
   Environment.SetEnvironmentVariable("MVM_EXPORT_PATHTRACE",oldTrace);Environment.SetEnvironmentVariable("MVM_EXPORT_SPP",oldSpp);
  }
 }
}
