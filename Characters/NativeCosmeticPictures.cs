using System.Globalization;
using System.Numerics;
using System.Text.Json;
namespace ValorantMvm;

// Pictures a weapon material makes from several others, made here once. They go by a recipe in place of a file name: "@kind|part|part…" (no file name holds a '|').
internal static partial class NativeCosmeticMaterials
{
 // A light brighter than this only turns white in the picture; its colour is kept and its strength held.
 internal const float BrightestGlow=4;
 internal static Vector3 HeldGlow(Vector3 glow){var most=Math.Max(glow.X,Math.Max(glow.Y,glow.Z));return most>BrightestGlow?glow*(BrightestGlow/most):glow;}
 internal static string PictureKey(string? file)=>file is null?"":file.StartsWith('@')?string.Join('|',file.Split('|').Select(Path.GetFileName)):Path.GetFileName(file);
 static string Numbers(Vector3 v)=>string.Create(CultureInfo.InvariantCulture,$"{v.X:R},{v.Y:R},{v.Z:R}");
 static Vector3 Numbers(string text){var v=text.Split(',');return new(float.Parse(v[0],CultureInfo.InvariantCulture),float.Parse(v[1],CultureInfo.InvariantCulture),float.Parse(v[2],CultureInfo.InvariantCulture));}
 static (byte[] Bgra,int Width,int Height) Compose(string recipe)
 {
  var parts=recipe.Split('|');
  return parts[0]switch
  {
   "@table"=>FromTable(Pixels(parts[1]),Pixels(parts[2]),Pixels(parts[3])),
   "@lights"=>Each(Pixels(parts[1]),(b,g,r)=>TablePart(r,g,b)==2?((byte)0,(byte)255,(byte)255):((byte)0,(byte)0,(byte)255)),
   "@mirror"=>Mirror(Pixels(parts[1]),Numbers(parts[2]),Numbers(parts[3])),
   "@even"=>Even(Pixels(parts[1]),Numbers(parts[2])),
   _=>throw new InvalidDataException("Unknown picture recipe: "+parts[0])
  };
 }
 static (byte[],int,int) Each((byte[] Bgra,int Width,int Height) source,Func<byte,byte,byte,(byte B,byte G,byte R)> to)
 {
  var pixels=source.Bgra;for(var i=0;i<pixels.Length;i+=4){(pixels[i],pixels[i+1],pixels[i+2])=to(pixels[i],pixels[i+1],pixels[i+2]);pixels[i+3]=255;}return(pixels,source.Width,source.Height);
 }
 // Team guns: which row of the colour table a place takes, told from its metal, roughness and specular: 0 body metal, 2 light, 3 window, 4 mark, 5 trigger and small parts.
 internal static int TablePart(int metal,int rough,int specular)=>metal>=80?rough>150?4:0:metal>=20?5:rough>200&&specular<100?2:specular>150||rough<100?3:5;
 // The relief picture holds the edges in red and the place along the table's row in blue.
 static (byte[],int,int) FromTable((byte[] Bgra,int Width,int Height) relief,(byte[] Bgra,int Width,int Height) kinds,(byte[] Bgra,int Width,int Height) table)
 {
  var (pixels,width,height)=relief;
  for(var y=0;y<height;y++)for(var x=0;x<width;x++)
  {
   int i=(y*width+x)*4,k=(y*kinds.Height/height*kinds.Width+x*kinds.Width/width)*4,part=TablePart(kinds.Bgra[k+2],kinds.Bgra[k+1],kinds.Bgra[k]);
   var from=(part*table.Height/8*table.Width+pixels[i]*(table.Width-1)/255)*4;var edge=part is 0 or 5?pixels[i+2]/1020f:0;
   for(var c=0;c<3;c++){var v=table.Bgra[from+c];pixels[i+c]=(byte)MathF.Round(v+(255-v)*edge);}pixels[i+3]=255;
  }
  return(pixels,width,height);
 }
 // Mirror metal without a picture of its own: the metal's colour in the open, its shade colour where little light gets in (red of AEM).
 static (byte[],int,int) Mirror((byte[] Bgra,int Width,int Height) aem,Vector3 open,Vector3 shade)=>
  Each(aem,(_,_,r)=>{var c=Vector3.Lerp(shade*.35f,open,r/255f);return(Byte(Srgb(c.Z)),Byte(Srgb(c.Y)),Byte(Srgb(c.X)));});
 static (byte[],int,int) Even((byte[] Bgra,int Width,int Height) size,Vector3 rgb)=>Each(size,(_,_,_)=>(Byte(rgb.Z),Byte(rgb.Y),Byte(rgb.X)));
 // Materials whose surface has to be made first. Every other one comes back as it is.
 static Binding Made(Binding b,JsonElement m,string directory)
 {
  var p=Child(m,"native_parameters");var colours=Child(p,"Colors");var scalars=Child(p,"Scalars");
  if(b.BaseColourFile is{} relief&&b.SpecularMasksFile is{} kinds&&Has(scalars,"2_Emissive_Intensity",out _)&&Pin(m,directory,"RampTex")is{} table)
   return b with{BaseColourFile=$"@table|{relief}|{kinds}|{table}",AemFile="@lights|"+kinds,GlowLinear=HeldGlow((Colour(colours,"2_Emissive Color")??Vector3.One)*Math.Max(0,Number(scalars,"2_Emissive_Intensity",1))),GlowTimesBase=false,
    Evidence=b.Evidence+" Colours from the team's table, by what each place is made of; best guess. The picture behind the windows and the running lights are left out."};
  if(b.BaseColourFile is null&&b.AemFile is{} aem&&Colour(colours,"Glass Tint 1")is{} open&&Colour(colours,"AO Color 1")is{} shade)
   return b with{BaseColourFile=$"@mirror|{aem}|{Numbers(open*.8f)}|{Numbers(shade)}",SpecularMasksFile=$"@even|{aem}|{Numbers(new Vector3(Number(scalars,"Metallic",1),Number(scalars,"Roughness",.2f),.5f))}",SpecularPacking="MRS: made from the material's own numbers",
    GlowLinear=Vector3.Zero,Evidence=b.Evidence+" Mirror metal in its own colours; the room it mirrors in the game is left out."};
  return b;
 }
}
