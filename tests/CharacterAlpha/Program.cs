using System.Collections;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;

// CPU only: loads one character appearance GLB through the production loader and reports how a named material's alpha is treated.
// Usage: CharacterAlpha <app.dll> <appearance.glb> <material-name> <opaque|masked>
// "opaque" expects the native blend mode (no cut-out, every texel fully opaque); "masked" is the control run with
// MVM_NATIVE_BLEND_OVERRIDES_OFF=1, which must still show the exported cut-out so the check can tell the two apart.
static class Program
{
 [STAThread]
 static int Main(string[] args)
 {
  if(args.Length!=4||args[3] is not ("opaque" or "masked")){Console.Error.WriteLine("Usage: CharacterAlpha <app.dll> <appearance.glb> <material-name> <opaque|masked>");return 2;}
  var dll=Path.GetFullPath(args[0]);const BindingFlags All=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static|BindingFlags.Instance;
  AssemblyLoadContext.Default.Resolving+=(_,name)=>{var p=Path.Combine(Path.GetDirectoryName(dll)!,name.Name+".dll");return File.Exists(p)?AssemblyLoadContext.Default.LoadFromAssemblyPath(p):null;};
  var assembly=AssemblyLoadContext.Default.LoadFromAssemblyPath(dll);var type=assembly.GetType("ValorantMvm.GltfScene",true)!;
  var load=type.GetMethods(All).Single(m=>m.Name=="Load"&&m.GetParameters().Length==3);
  var scene=load.Invoke(null,[Path.GetFullPath(args[1]),100d,"check"])!;
  object Get(string name)=>type.GetProperty(name,All)!.GetValue(scene)!;
  Material? found=null;foreach(DictionaryEntry entry in (IDictionary)Get("GpuSourceMaterialNames"))if(args[2].Equals(entry.Value))found=(Material)entry.Key;
  if(found is null){Console.Error.WriteLine("FAIL material not found: "+args[2]);return 1;}
  bool In(string set)=>Get(set) is IDictionary keyed?keyed.Contains(found):((IEnumerable)Get(set)).Cast<object>().Any(m=>ReferenceEquals(m,found));
  var opaqueSet=In("GpuOpaqueAlphaMaterials");var masked=In("GpuMaskCutoff");var blended=In("GpuBlendMaterials");
  var bitmap=(BitmapSource)((ImageBrush)((DiffuseMaterial)found).Brush).ImageSource;var converted=new FormatConvertedBitmap(bitmap,PixelFormats.Bgra32,null,0);
  var pixels=new byte[converted.PixelWidth*converted.PixelHeight*4];converted.CopyPixels(pixels,converted.PixelWidth*4,0);
  long clear=0;for(var i=3;i<pixels.Length;i+=4)if(pixels[i]<255)clear++;var share=clear*100d/(pixels.Length/4);
  Console.WriteLine($"{args[2]}: opaque={opaqueSet} masked={masked} blended={blended} texels below full alpha={share:0.00}%");
  var ok=args[3]=="opaque"?opaqueSet&&!masked&&!blended&&clear==0:masked&&!opaqueSet&&clear>0;
  Console.WriteLine((ok?"PASS ":"FAIL ")+(args[3]=="opaque"?"the material loads opaque, as its native blend mode says":"control: without the override the exported cut-out is still present"));
  return ok?0:1;
 }
}
