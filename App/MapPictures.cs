using System.IO;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// One picture of each map for the start screen, drawn by this app from the map that was prepared here and kept on this PC.
// The map tools take the game's own picture of each map when they run. Without one, the editor makes it the first time a match on that map is open
// (StudioWindow.EnsureMapPicture): the empty map from above.
static class MapPictures
{
 internal const int Width=960,Height=540;const double Fov=46,Pitch=-36;
 // Automation never writes to the user's own folder; it names one.
 internal static string? Folder {get;set;}=Environment.GetEnvironmentVariable("MVM_MAP_PICTURES") is {Length:>0} named?named:NativePlacement.Offscreen?null:Path.Combine(LinkPaths.Local,"VALORANT Movie Maker","map-pictures");
 internal static string? PathOf(string? map)
 {
  if(Folder is not { } folder||map is null)return null;var name=string.Concat(map.Where(char.IsAsciiLetterOrDigit));return name.Length==0?null:Path.Combine(folder,name+".png");
 }
 // A picture that is there stays: it may be the game's own picture of the map.
 internal static bool Missing(string picture)=>!File.Exists(picture);
 internal static bool Wanted=>Folder is not null&&MapPreparationPlan.Maps.Any(m=>Missing(PathOf(m.Name)!));
 // The game's own pictures, read from the installed game by the map tools, made smaller and kept on this PC.
 internal static void SaveGamePictures(string exported)
 {
  if(Folder is null)return;
  foreach(var (name,_) in MapPreparationPlan.Maps)
  {
   var from=Path.Combine(exported,MapPreparationPlan.PictureAsset(name).Replace('/',Path.DirectorySeparatorChar)+".png");if(!File.Exists(from))continue;
   var picture=new BitmapImage();picture.BeginInit();picture.CacheOption=BitmapCacheOption.OnLoad;picture.DecodePixelWidth=Width;picture.UriSource=new Uri(from);picture.EndInit();picture.Freeze();
   var to=PathOf(name)!;Directory.CreateDirectory(Path.GetDirectoryName(to)!);var part=to+".partial";
   var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(picture));using(var file=new FileStream(part,FileMode.Create,FileAccess.Write,FileShare.None))encoder.Save(file);File.Move(part,to,true);
  }
 }
 // From a corner above the ground the players of this match used. The scene's own bounds would not do: they hold the far scenery too.
 internal static CameraPose? View(IReadOnlyList<Point3D> roots)
 {
  if(roots.Count<20)return null;
  double At(Func<Point3D,double> axis,double part){var sorted=roots.Select(axis).Order().ToArray();return sorted[(int)Math.Round(part*(sorted.Length-1))];}
  double x0=At(p=>p.X,.03),x1=At(p=>p.X,.97),y0=At(p=>p.Y,.03),y1=At(p=>p.Y,.97),z=At(p=>p.Z,.5);
  var radius=Math.Sqrt((x1-x0)*(x1-x0)+(y1-y0)*(y1-y0))/2;if(!double.IsFinite(radius)||radius<500)return null;
  // Across the short side, a little off its middle, so the length of the map fills the width of the picture.
  var yaw=x1-x0>y1-y0?20.0:70.0;var turn=yaw*Math.PI/180;var tilt=Pitch*Math.PI/180;var away=radius*.92/Math.Tan(Fov*Math.PI/360);
  return new((x0+x1)/2-Math.Sin(turn)*Math.Cos(tilt)*away,(y0+y1)/2-Math.Cos(turn)*Math.Cos(tilt)*away,z-Math.Sin(tilt)*away,yaw,Pitch,0,Fov);
 }
}
