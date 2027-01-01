using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace ValorantMvm;
// --capture-editor <new-dir> [width height]: pictures of the whole editor and of every settings page with the built-in match, but without its
// map, a window or the graphics card, so it is light enough to run beside a game. The viewer stays empty.
static class EditorPictures
{
 internal static void Run(string root,double width=1600,double height=900)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Editor pictures must go to a new folder.");Directory.CreateDirectory(root);
  var sandbox=Path.Combine(root,"sandbox");var store=new CineProjectStore(Path.Combine(sandbox,"Projects"),Path.Combine(sandbox,"recent-projects.json"));Keybinds.StorageFolder=Path.Combine(sandbox,"keybinds");
  RenderOptions.ProcessRenderMode=System.Windows.Interop.RenderMode.SoftwareOnly;
  var pack=ReplayPacks.Pearl;ReplayPacks.Activate(pack);var match=MatchData.LoadBundled();var project=CineProject.CreateNew("My first film",pack.ReplaySha256,pack.ReplayPath);
  var w=new StudioWindow(ReplayClip.MatchOnly(ReplayPacks.MapFor(pack)!,"pictures"),match,new GltfScene{MatchWorld=true},store,null,project){Width=width+16,Height=height+39};
  var content=(FrameworkElement)w.Content;content.Width=width;content.Height=height;
  void Fit(){for(var i=0;i<2;i++){content.Measure(new Size(width,height));content.Arrange(new Rect(0,0,width,height));content.UpdateLayout();w.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.Background);}}
  void Shot(string name){Fit();var image=new RenderTargetBitmap((int)width,(int)height,96,96,PixelFormats.Pbgra32);var ground=new DrawingVisual();using(var dc=ground.RenderOpen())dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(21,21,21)),null,new(0,0,width,height));image.Render(ground);image.Render(content);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(image));using var file=new FileStream(Path.Combine(root,name+".png"),FileMode.CreateNew);png.Save(file);}
  try
  {
   Fit();w.SeekTo(462000);w.SelectTab(0);w.ShowPropertySection("camera");Shot("01-camera-empty");
   w.SeekTo(460000);w.AddKey();w.SeekTo(463500);w.AddKey();w.SeekTo(467000);w.AddKey();w.SeekTo(462000);Shot("02-camera");
   w.SelectTab(1);Shot("03-player-view");w.SelectTab(0);
   var n=4;foreach(var page in w.PropertySectionsForChecks.Where(p=>p!="camera")){w.ShowPropertySection(page);Shot($"{n++:00}-{page}");}
   // The smallest window and a full screen.
   w.ShowPropertySection("camera");foreach(var (name,wide,high) in new[]{("10-small",1084d,661d),("11-large",1920d,1010d)}){(width,height)=(wide,high);w.Width=wide+16;w.Height=high+39;content.Width=wide;content.Height=high;Shot(name);}
  }
  finally{w.Close();}
 }
}
