using System.Reflection;
using System.IO;
using System.Runtime.Loader;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Xml.Linq;

static class Program
{
 const BindingFlags All=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static|BindingFlags.Instance;
 [STAThread]
 static int Main(string[] args)
 {
  RenderOptions.ProcessRenderMode=System.Windows.Interop.RenderMode.SoftwareOnly;
  var dll=Path.GetFullPath(args[0]);var theme=Path.GetFullPath(args[1]);var output=Path.GetFullPath(args[2]);Directory.CreateDirectory(output);var checks=new List<string>();
  void Check(string label,bool value){if(!value)throw new InvalidDataException(label);checks.Add(label);Console.WriteLine("PASS "+label);}
  Window? owner=null;
  try
  {
   AssemblyLoadContext.Default.Resolving+=(_,name)=>{var path=Path.Combine(Path.GetDirectoryName(dll)!,name.Name+".dll");return File.Exists(path)?AssemblyLoadContext.Default.LoadFromAssemblyPath(path):null;};
   var assembly=AssemblyLoadContext.Default.LoadFromAssemblyPath(dll);var type=assembly.GetType("ValorantMvm.RenderDialog",true)!;var request=type.GetProperty("PhotographicRequested",All);
   Check("Render dialog exposes a separate photographic request",request is not null);
   // Load the real theme into a base WPF Application; never run the production app startup or create a GPU viewport.
   var application=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};var doc=XDocument.Load(theme);XNamespace ns="http://schemas.microsoft.com/winfx/2006/xaml/presentation";
   var resources=new XElement(ns+"ResourceDictionary",new XAttribute(XNamespace.Xmlns+"x","http://schemas.microsoft.com/winfx/2006/xaml"),doc.Root!.Element(ns+"Application.Resources")!.Elements());
   application.Resources=(ResourceDictionary)XamlReader.Parse(resources.ToString());
   owner=new Window{ShowActivated=false,ShowInTaskbar=false,Left=-24000,Top=-24000,Width=1000,Height=800,WindowStartupLocation=WindowStartupLocation.Manual};owner.Show();
   var settings=assembly.GetType("ValorantMvm.RenderSettings",true)!;
   string Settings()=>JsonSerializer.Serialize(new[]{"Quality","CustomSampleBudget","Size","OutputFolder"}.Select(name=>settings.GetProperty(name,All)?.GetValue(null)??settings.GetField(name,All)?.GetValue(null)).ToArray());
   Window Make(bool available)
   {
    var ctor=type.GetConstructors(All).Single();var values=ctor.GetParameters().Select(p=>p.HasDefaultValue?p.DefaultValue:null).ToArray();
    foreach(var p in ctor.GetParameters())values[p.Position]=p.Name switch{"owner"=>owner,"shotLabel"=>"Test campath","shotDurationMs"=>1000L,"windowLabel"=>"Test player","windowDurationMs"=>1000L,"photographicAvailable"=>available,_=>values[p.Position]};
    var window=(Window)ctor.Invoke(values);window.ShowActivated=false;window.ShowInTaskbar=false;window.WindowStartupLocation=WindowStartupLocation.Manual;window.Left=-24000;window.Top=-24000;return window;
   }
   static IEnumerable<T> Find<T>(DependencyObject node)where T:DependencyObject{for(var i=0;i<VisualTreeHelper.GetChildrenCount(node);i++){var child=VisualTreeHelper.GetChild(node,i);if(child is T found)yield return found;foreach(var nested in Find<T>(child))yield return nested;}}
   var dialog=Make(true);Exception? inputFailure=null;var before=Settings();var cancelledPreview=0;EventHandler cancel=(_,_)=>cancelledPreview++;type.GetEvent("PreviewCancelRequested")!.AddEventHandler(dialog,cancel);
   dialog.Loaded+=(_,_)=>dialog.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>
   {
    try
    {
     dialog.UpdateLayout();var quality=Find<ComboBox>(dialog).Single(c=>c.Name=="RenderQuality");var imageFormat=Find<ComboBox>(dialog).Single(c=>c.Name=="RenderStillFormat");imageFormat.SelectedIndex=1;var photoRow=quality.Items.Cast<object>().Select((value,index)=>(value,index)).Where(x=>x.value.ToString()=="Photographic / realistic still").ToArray();Check("Photographic renderer appears in the existing Quality dropdown",photoRow.Length==1);quality.SelectedIndex=photoRow.Single().index;dialog.UpdateLayout();
     Check("Photographic quality starts at 128 samples",Find<ComboBox>(dialog).Single(c=>c.Name=="RenderSamples").Text=="128");
     Check("Photographic quality selects current frame and disables unsupported movie targets",Find<RadioButton>(dialog).Single(c=>c.Name=="RenderTargetStill").IsChecked==true&&!Find<RadioButton>(dialog).Single(c=>c.Name=="RenderTargetShot").IsEnabled&&!Find<RadioButton>(dialog).Single(c=>c.Name=="RenderTargetPov").IsEnabled);
     Check("Photographic quality does not offer a misleading native frame preview",!Find<Button>(dialog).Single(c=>c.Name=="CompositionRenderPreview").IsEnabled);
     quality.SelectedIndex=1;Check("Returning to native quality restores the chosen image format and native controls",imageFormat.SelectedIndex==1&&imageFormat.IsEnabled&&Find<Button>(dialog).Single(c=>c.Name=="CompositionRenderPreview").IsEnabled&&!Find<TextBlock>(dialog).Single(c=>c.Name=="CompositionPreviewStatus").Text.Contains("photographic",StringComparison.OrdinalIgnoreCase));quality.SelectedIndex=photoRow.Single().index;
     var root=(FrameworkElement)dialog.Content;var bounds=new Rect(0,0,root.ActualWidth,root.ActualHeight);var drawing=new DrawingVisual();using(var painter=drawing.RenderOpen()){painter.DrawRectangle(dialog.Background,null,bounds);painter.DrawRectangle(new VisualBrush(root),null,bounds);}var image=new RenderTargetBitmap((int)Math.Ceiling(bounds.Width),(int)Math.Ceiling(bounds.Height),96,96,PixelFormats.Pbgra32);image.Render(drawing);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(image));using(var file=new FileStream(Path.Combine(output,"render-dialog.png"),FileMode.CreateNew))png.Save(file);
     var go=Find<Button>(dialog).Single(c=>c.Name=="RenderConfirm");Find<ComboBox>(dialog).Single(c=>c.Name=="RenderSamples").Text="invalid";go.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Check("Photographic output validates its sample count before closing",dialog.IsVisible&&!(bool)request!.GetValue(dialog)!);
     Find<ComboBox>(dialog).Single(c=>c.Name=="RenderSamples").Text="64";Find<TextBox>(dialog).Single(c=>c.Name=="RenderFrameRate").Text="invalid disabled clip rate";Find<ComboBox>(dialog).Single(c=>c.Name=="RenderResolution").SelectedIndex=1;Find<TextBox>(dialog).Single(c=>c.Name=="RenderOutputFolder").Text=output;Find<CheckBox>(dialog).Single(c=>c.Name=="RenderPhotographicSoftFill").IsChecked=false;
     go.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    catch(Exception error){inputFailure=error;dialog.Close();}
   }));
   var result=dialog.ShowDialog();if(inputFailure is not null)throw inputFailure;
   Check("The normal Render button accepts photographic quality",result==true&&(bool)request!.GetValue(dialog)!);
   var selection=type.GetProperty("PhotographicSettings",All)!.GetValue(dialog)!;var selectedType=selection.GetType();Check("Photographic handoff carries the same samples, folder and fill selection",(int)selectedType.GetProperty("Samples")!.GetValue(selection)! ==64&&(string)selectedType.GetProperty("Folder")!.GetValue(selection)! ==output&&!(bool)selectedType.GetProperty("SoftFill")!.GetValue(selection)!);
   Check("Photographic handoff does not validate or commit native render drafts",Settings()==before);
   Check("Closing the native dialog cancels its preview",cancelledPreview==1);
   var proofDialog=Make(true);proofDialog.Loaded+=(_,_)=>proofDialog.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>
   {
    try
    {
     var q=Find<ComboBox>(proofDialog).Single(c=>c.Name=="RenderQuality");q.SelectedIndex=q.Items.Count-1;proofDialog.UpdateLayout();
     var proofButton=Find<Button>(proofDialog).Single(c=>c.Name=="RenderProof");Check("Proof action is visible for photographic quality",proofButton.IsVisible&&proofButton.IsEnabled);
     Find<ComboBox>(proofDialog).Single(c=>c.Name=="RenderSamples").Text="512";Find<TextBox>(proofDialog).Single(c=>c.Name=="RenderOutputFolder").Text=output;
     proofButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    catch(Exception error){inputFailure=error;proofDialog.Close();}
   }));
   var proofResult=proofDialog.ShowDialog();if(inputFailure is not null)throw inputFailure;Check("Proof accepts the normal photographic dialog",proofResult==true);
   var proofSelection=type.GetProperty("PhotographicSettings",All)!.GetValue(proofDialog)!;
   Check("Proof handoff is bounded and uses 32 samples",(int)selectedType.GetProperty("Samples")!.GetValue(proofSelection)! ==32&&(int)selectedType.GetProperty("Width")!.GetValue(proofSelection)!<=960&&(int)selectedType.GetProperty("Height")!.GetValue(proofSelection)!<=540&&(bool)selectedType.GetProperty("IsProof")!.GetValue(proofSelection)!);
   Check("Proof preserves full quality settings",Settings()==before);
   var legacy=Make(false);legacy.Loaded+=(_,_)=>legacy.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{try{Check("Legacy viewers do not expose an unsupported photographic quality",!Find<ComboBox>(legacy).Single(c=>c.Name=="RenderQuality").Items.Cast<object>().Any(value=>value.ToString()=="Photographic / realistic still"));}catch(Exception error){inputFailure=error;}finally{legacy.Close();}}));legacy.ShowDialog();if(inputFailure is not null)throw inputFailure;
   File.WriteAllText(Path.Combine(output,"results.json"),JsonSerializer.Serialize(new{Passed=true,Checks=checks},new JsonSerializerOptions{WriteIndented=true}));return 0;
  }
  catch(Exception error){Console.Error.WriteLine(error);File.WriteAllText(Path.Combine(output,"error.txt"),error.ToString());return 1;}
  finally{owner?.Close();}
 }
}
