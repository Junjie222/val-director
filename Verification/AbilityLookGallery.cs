using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Desktop;

namespace ValorantMvm;

// --gallery-ability-looks <folder of one agent's effects> <new-dir> [part of a name]. Looks only, never a claim about likeness: every shader of
// the set is given to the graphics card, then every particle system stands alone on a plain floor at three ages, on the left as translated from
// the material's parameters, on the right with the game's own shader. Writes sheet-NN.png and gallery.json. The pictures show game artwork: they
// stay on this PC.
static class AbilityLookGallery
{
 const int Wide=256,High=192,Rows=8;static readonly double[] ages=[.12,.45,1.2];
 internal static void Run(string set,string output,string? only)
 {
  set=Path.GetFullPath(set);output=Path.GetFullPath(output);if(Directory.Exists(output)||File.Exists(output))throw new IOException("Gallery output must be new.");Directory.CreateDirectory(output);
  Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_DIR",set);var vfx=new NativeVfx([new EffectSets.Source(set,"native-vfx.json",null,null,"")]);
  var floor=Path.Combine(output,"floor.glb");File.WriteAllBytes(floor,ScreenPropsVerification.TestGlb());var scene=GltfScene.Load(floor,4000,null,null);File.Delete(floor);
  using var context=new NativeWindow(new NativeWindowSettings{StartVisible=false,StartFocused=false,ClientSize=new Vector2i(16,16),API=ContextAPI.OpenGL,APIVersion=new Version(4,6),Profile=ContextProfile.Core,Flags=ContextFlags.ForwardCompatible});context.MakeCurrent();
  var renderer=GpuWorldRenderer.ForMapPreview(scene);renderer.Initialize();
  var programs=vfx.Looks.All.SelectMany(l=>l.Ways).OfType<EffectLooks.Program>().DistinctBy(p=>p.Key).ToArray();var refused=programs.Where(p=>!renderer.Runs(p)).Select(p=>new{Way=p.Way.ToString(),Pixel=p.PixelFile,Why=EffectLooks.Broken.GetValueOrDefault(p.Key)}).ToArray();
  var rows=new List<object>();var pictures=new List<(string Name,byte[]?[] Cells)>();var sheets=0;
  void Flush(){if(pictures.Count==0)return;Sheet(Path.Combine(output,$"sheet-{++sheets:00}.png"),pictures);pictures.Clear();}
  foreach(var path in vfx.SystemPaths.Where(p=>only is null||p.Contains(only,StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal))
  {
   var system=vfx.System(path)!;var name=path[(path.LastIndexOf('/')+1)..];
   try
   {
    // The floor's top is at the middle of its box; the effect stands on it, seen from the front and a little above, from as far as it is large.
    var foot=new Point3D(0,800,4000);var far=new NativeVfxScene.View(new(foot.X-600,foot.Y,foot.Z+300),new(1,0,0),new(0,1,0),new(0,0,1));
    var reach=ages.SelectMany(a=>NativeVfxScene.Alone(vfx,system,foot,a,far)).Select(p=>NativeVfxScene.PartReach(p,foot)).Where(double.IsFinite).DefaultIfEmpty(0).Max();if(reach<=0){rows.Add(new{System=path,Seen="nothing at these ages"});continue;}
    reach=Math.Clamp(reach,15,1500);var pose=Look(foot,reach);var view=NativeVfxScene.View.Of(pose);var cells=new byte[]?[6];var light=new double[6];int drawn=0,older=0;
    for(var k=0;k<3;k++)
    {
     var bare=MapRasterPreview.Draw(renderer,pose,Wide,High,(long)(ages[k]*1000));
     byte[] With(IReadOnlyList<NativeVfxScene.Part> parts)=>MapRasterPreview.Draw(renderer,pose,Wide,High,(long)(ages[k]*1000),f=>renderer.DrawLoneVfx(f,Wide,High,parts));
     IReadOnlyList<NativeVfxScene.Part> old;using(EffectLooks.Classic())old=NativeVfxScene.Alone(vfx,system,foot,ages[k],view);var now=NativeVfxScene.Alone(vfx,system,foot,ages[k],view);
     cells[k]=With(old);cells[k+3]=With(now);light[k]=Change(bare,cells[k]!);light[k+3]=Change(bare,cells[k+3]!);drawn+=now.Count(p=>p.Game is not null);older+=now.Count(p=>p.Game is null);
    }
    pictures.Add((name,cells));rows.Add(new{System=path,ReachCm=Math.Round(reach),Sheet=sheets+1,Row=pictures.Count,PartsWithGameLook=drawn,PartsWithout=older,ChangeOld=light[..3].Select(x=>Math.Round(x,2)),ChangeNew=light[3..].Select(x=>Math.Round(x,2))});if(pictures.Count==Rows)Flush();
   }
   catch(Exception e)when(e is InvalidOperationException or IOException or InvalidDataException or ArgumentException or KeyNotFoundException or FormatException){rows.Add(new{System=path,Error=e.Message});}
  }
  Flush();File.WriteAllText(Path.Combine(output,"gallery.json"),JsonSerializer.Serialize(new{Materials=vfx.Looks.Count,Programs=programs.Length,Refused=refused,Systems=rows},new JsonSerializerOptions{WriteIndented=true}));
 }
 // Mean change of a colour number, 0-255, over the whole picture.
 static double Change(byte[] a,byte[] b){long sum=0;for(var i=0;i<a.Length;i++)if(i%4!=3)sum+=Math.Abs(a[i]-b[i]);return sum/(a.Length*.75);}
 static CameraPose Look(Point3D foot,double reach)
 {
  // Native axes: the game's with Y turned round. The camera stands back along the game's -X.
  var yaw=Enumerable.Range(0,4).Select(k=>k*90d).First(y=>NativeStage.CameraBasis(new(0,0,0,CameraMath.Wrap(y),0,0,60)).Forward.X>.99);var back=reach*2.3+20;
  return new(foot.X-back,-foot.Y,foot.Z+reach*.35+back*.22,CameraMath.Wrap(yaw),-12,0,50);
 }
 static void Sheet(string file,IReadOnlyList<(string Name,byte[]?[] Cells)> rows)
 {
  const int Bar=18;var visual=new DrawingVisual();using(var d=visual.RenderOpen())
  {
   d.DrawRectangle(Brushes.Black,null,new(0,0,Wide*6+12,(High+Bar)*rows.Count));
   for(var r=0;r<rows.Count;r++)
   {
    d.DrawText(new FormattedText(rows[r].Name+"   (left: before, right: the game's shader)",System.Globalization.CultureInfo.InvariantCulture,FlowDirection.LeftToRight,new Typeface("Segoe UI"),12,Brushes.White,1),new(4,r*(High+Bar)+1));
    for(var k=0;k<6;k++)if(rows[r].Cells[k] is { } px)d.DrawImage(BitmapSource.Create(Wide,High,96,96,PixelFormats.Bgr32,null,px,Wide*4),new(k*Wide+(k>2?12:0),r*(High+Bar)+Bar,Wide,High));
   }
  }
  var target=new RenderTargetBitmap(Wide*6+12,(High+Bar)*rows.Count,96,96,PixelFormats.Pbgra32);target.Render(visual);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(target));NativeStage.WriteAtomicFile(file,encoder.Save);
 }
}
internal static partial class NativeVfxScene
{
 // One particle system standing still at a point of the game's world, `age` seconds after it began.
 internal static IReadOnlyList<Part> Alone(NativeVfx vfx,NativeVfx.ParticleSystemData system,Point3D foot,double age,View view)
 {
  var parts=new List<Part>();var at=Matrix3D.Identity;at.Translate((Vector3D)foot);AddSystem(parts,vfx,system,new(_=>at,age,double.PositiveInfinity,1,system.Path,_=>foot+new Vector3D(0,300,60),true),view,false,true);
  return [..parts.OrderByDescending(p=>p.Depth).ThenBy(p=>p.Order)];
 }
 // How far a part goes from a point; its corners are in the program's own axes.
 internal static double PartReach(Part part,Point3D from){var v=part.Vertices;double most=0;for(var i=0;i+2<v.Length;i+=12)most=Math.Max(most,(new Point3D(v[i],-v[i+1],v[i+2])-from).Length);return most;}
}
