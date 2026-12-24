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
   "@table"=>FromTable(Pixels(parts[1]),Pixels(parts[2]),Pixels(parts[3]),0),
   "@row"=>FromTable(Pixels(parts[1]),null,Pixels(parts[2]),int.Parse(parts[3],CultureInfo.InvariantCulture)),
   "@lights"=>Each(Pixels(parts[1]),(b,g,r)=>TablePart(r,g,b)==2?((byte)0,(byte)255,(byte)255):((byte)0,(byte)0,(byte)255)),
   "@mirror"=>Mirror(Pixels(parts[1]),Numbers(parts[2]),Numbers(parts[3])),
   "@even"=>Even(Pixels(parts[1]),Numbers(parts[2])),
   "@clear"=>Clear(Pixels(parts[1]),Pixels(parts[2]),Numbers(parts[3])),
   "@dull"=>Each(Pixels(parts[1]),(b,g,_)=>(b,g,(byte)0)),
   "@cut"=>CutBy(Pixels(parts[1]),Pixels(parts[2])),
   "@frame"=>Frame(Pixels(parts[1]),Pixels(parts[2]),Numbers(parts[3])),
   "@mark"=>Mark(Pixels(parts[1]),Pixels(parts[2]),Numbers(parts[3]),Numbers(parts[4])),
   "@shape"=>Shaped(Pixels(parts[1]),Numbers(parts[2]),parts[3],Numbers(parts[4])),
   _=>throw new InvalidDataException("Unknown picture recipe: "+parts[0])
  };
 }
 static (byte[],int,int) Each((byte[] Bgra,int Width,int Height) source,Func<byte,byte,byte,(byte B,byte G,byte R)> to)
 {
  var pixels=source.Bgra;for(var i=0;i<pixels.Length;i+=4){(pixels[i],pixels[i+1],pixels[i+2])=to(pixels[i],pixels[i+1],pixels[i+2]);pixels[i+3]=255;}return(pixels,source.Width,source.Height);
 }
 // Team guns: which row of the colour table a place takes, painted in full colours in the gun's own place picture: blue 0 body, green 1 display, yellow 2
 // light, cyan 3 window, white 4 mark, magenta 5 small parts.
 internal static int TablePart(int red,int green,int blue)=>(red>127,green>127,blue>127)switch{(false,true,false)=>1,(true,true,false)=>2,(false,true,true)=>3,(true,true,true)=>4,(true,false,_)=>5,_=>0};
 // The relief picture holds the edges in red and the place along the table's row in blue.
 static (byte[],int,int) FromTable((byte[] Bgra,int Width,int Height) relief,(byte[] Bgra,int Width,int Height)? places,(byte[] Bgra,int Width,int Height) table,int row)
 {
  var (pixels,width,height)=relief;
  for(var y=0;y<height;y++)for(var x=0;x<width;x++)
  {
   int i=(y*width+x)*4,part=row;if(places is{} kinds){var k=(y*kinds.Height/height*kinds.Width+x*kinds.Width/width)*4;part=TablePart(kinds.Bgra[k+2],kinds.Bgra[k+1],kinds.Bgra[k]);}
   var from=(part*table.Height/8*table.Width+pixels[i]*(table.Width-1)/255)*4;var edge=part is 0 or 5?pixels[i+2]/1020f:0;
   for(var c=0;c<3;c++){var v=table.Bgra[from+c];pixels[i+c]=(byte)MathF.Round(v+(255-v)*edge);}pixels[i+3]=255;
  }
  return(pixels,width,height);
 }
 // Mirror metal without a picture of its own: the metal's colour in the open, its shade colour where little light gets in (red of AEM).
 static (byte[],int,int) Mirror((byte[] Bgra,int Width,int Height) aem,Vector3 open,Vector3 shade)=>
  Each(aem,(_,_,r)=>{var c=Vector3.Lerp(shade*.35f,open,r/255f);return(Byte(Srgb(c.Z)),Byte(Srgb(c.Y)),Byte(Srgb(c.X)));});
 static (byte[],int,int) Even((byte[] Bgra,int Width,int Height) size,Vector3 rgb)=>Each(size,(_,_,_)=>(Byte(rgb.Z),Byte(rgb.Y),Byte(rgb.X)));
 // The picture at another size, each channel by itself.
 static byte[] Fit((byte[] Bgra,int Width,int Height) from,int width,int height)
 {
  if(from.Width==width&&from.Height==height)return from.Bgra;var to=new byte[width*height*4];
  for(var y=0;y<height;y++)for(var x=0;x<width;x++)for(var c=0;c<4;c++)to[(y*width+x)*4+c]=Sample(from.Bgra,from.Width,from.Height,x,y,width,height,c);
  return to;
 }
 // Clear plastic and glass: the red of the mask says how much each place covers (X scales it, Y is added everywhere).
 static (byte[],int,int) Clear((byte[] Bgra,int Width,int Height) picture,(byte[] Bgra,int Width,int Height) mask,Vector3 cover)
 {
  int width=Math.Max(picture.Width,mask.Width),height=Math.Max(picture.Height,mask.Height);var pixels=Fit(picture,width,height);var covers=Fit(mask,width,height);
  for(var i=0;i<pixels.Length;i+=4)pixels[i+3]=Byte(covers[i+2]/255f*cover.X+cover.Y);return(pixels,width,height);
 }
 // A card cut out by the blue of AEM. A blue that is dark everywhere is not a cut: the picture stays as it is.
 static (byte[],int,int) CutBy((byte[] Bgra,int Width,int Height) picture,(byte[] Bgra,int Width,int Height) aem)
 {
  var used=false;for(var i=0;i<aem.Bgra.Length&&!used;i+=4)used=aem.Bgra[i]>127;if(!used)return picture;
  int width=Math.Max(picture.Width,aem.Width),height=Math.Max(picture.Height,aem.Height);var pixels=Fit(picture,width,height);var cut=Fit(aem,width,height);
  for(var i=0;i<pixels.Length;i+=4)pixels[i+3]=Math.Min(pixels[i+3],cut[i]);return(pixels,width,height);
 }
 // The first picture of a sheet of them (X columns, Y rows), cut out by its AEM: by the blue, or by the red where the blue is full everywhere.
 static (byte[],int,int) Frame((byte[] Bgra,int Width,int Height) sheet,(byte[] Bgra,int Width,int Height) aem,Vector3 grid)
 {
  int width=Math.Max(1,sheet.Width/(int)grid.X),height=Math.Max(1,sheet.Height/(int)grid.Y),lane=2;for(var i=0;i<aem.Bgra.Length&&lane==2;i+=4)if(aem.Bgra[i]<128)lane=0;
  var marks=Fit(aem,sheet.Width,sheet.Height);var pixels=new byte[width*height*4];
  for(var y=0;y<height;y++)for(var x=0;x<width;x++){int from=(y*sheet.Width+x)*4,to=(y*width+x)*4;for(var c=0;c<3;c++)pixels[to+c]=sheet.Bgra[from+c];pixels[to+3]=marks[from+lane];}
  return(pixels,width,height);
 }
 // The eyes of a buddy: a sheet of faces with columns and rows, one sheet for each mood. Null where it is not told which sheet shows.
 static Binding? Eyes(Binding b,JsonElement m,string directory,JsonElement scalars)
 {
  if(b.BlendMode is not(1 or 2)||b.BaseColourFile is not null||Child(m,"textures")is not{ValueKind:JsonValueKind.Object}pictures)return null;
  float columns=Number(scalars,"Columns",0),rows=Number(scalars,"Rows",0);if(columns is <1 or >16||rows is <1 or >16)return null;
  var sheets=pictures.EnumerateObject().Select(x=>x.Name).Where(x=>x.EndsWith(" DF",StringComparison.Ordinal)).ToArray();
  if(sheets.Length>1&&Has(scalars,"IsHappy",out _)){var mood=Number(scalars,"IsHappy",0)>=.5f?"Happy DF":"Sad DF";sheets=[..sheets.Where(x=>x==mood)];}
  if(sheets is not[var sheet]||Pin(m,directory,sheet)is not{} faces||Pin(m,directory,sheet[..^2]+"AEM")is not{} shape)return null;
  return b with{BaseColourFile=$"@frame|{faces}|{shape}|{Numbers(new Vector3(MathF.Floor(columns),MathF.Floor(rows),0))}",Opacity=1,Evidence=b.Evidence+" Eyes: the first face of their sheet, cut out by its mask; blinking and changes of mood are left out. Best guess."};
 }
 // Lettering drawn in white on black, in the first colour where its colour picture is white and in the second where that is grey.
 static (byte[],int,int) Mark((byte[] Bgra,int Width,int Height) drawing,(byte[] Bgra,int Width,int Height) areas,Vector3 first,Vector3 second)
 {
  var (pixels,width,height)=drawing;var where=Fit(areas,width,height);var cut=false;for(var i=3;i<pixels.Length&&!cut;i+=4)cut=pixels[i]<128;
  for(var i=0;i<pixels.Length;i+=4)
  {
   if(!cut)pixels[i+3]=Math.Max(pixels[i],Math.Max(pixels[i+1],pixels[i+2]));
   var c=where[i+2] is >=64 and <160?second:first;(pixels[i],pixels[i+1],pixels[i+2])=(Byte(Srgb(c.Z)),Byte(Srgb(c.Y)),Byte(Srgb(c.X)));
  }
  return(pixels,width,height);
 }
 // Decals, logos, feathers and fur are flat cards whose outline is in AEM; other cut-out parts use its blue for something else. A see-through light with a
 // picture but no opacity of its own (the logo in a buddy) takes its outline from there too.
 static bool CardCutByAem(Binding b,JsonElement m,JsonElement scalars)=>b.BlendMode==1?new[]{"Decal","Logo","Feather","Fur_"}.Any(x=>b.Name.Contains(x,StringComparison.Ordinal)):
  b.BlendMode>=2&&b.Unlit&&Child(m,"textures")is{ValueKind:JsonValueKind.Object}pictures&&Has(pictures,"Albedo",out _)&&!pictures.EnumerateObject().Any(x=>x.Name.Contains("HDRI",StringComparison.OrdinalIgnoreCase))&&
  (scalars.ValueKind!=JsonValueKind.Object||!scalars.EnumerateObject().Any(x=>x.Name.Contains("Opacity",StringComparison.OrdinalIgnoreCase)));
 // One even colour whose shape is the product of the named channels: raised to a power (X) and times a strength (Y).
 static (byte[],int,int) Shaped((byte[] Bgra,int Width,int Height) mask,Vector3 rgb,string channels,Vector3 curve)
 {
  var pixels=mask.Bgra;byte r=Byte(Srgb(rgb.X)),g=Byte(Srgb(rgb.Y)),b=Byte(Srgb(rgb.Z));
  for(var i=0;i<pixels.Length;i+=4)
  {
   var shape=1f;foreach(var channel in channels)shape*=pixels[i+"BGRA".IndexOf(channel)]/255f;
   (pixels[i],pixels[i+1],pixels[i+2],pixels[i+3])=(b,g,r,Byte(MathF.Pow(shape,curve.X)*curve.Y));
  }
  return(pixels,mask.Width,mask.Height);
 }
 // Glowing layers around a skin whose shape one picture holds: a drawn outline, a packed smoke picture (wisps in red, both ends fading in green, the
 // outline in alpha) or a plain alpha picture. Anything else see-through stays out (ShapedByPictures).
 static Binding? ShapedGlow(Binding b,JsonElement m,string directory,JsonElement colours,JsonElement scalars)
 {
  if(b.BlendMode<2||!b.Unlit||b.BaseColourFile is not null)return null;
  Binding? With(string role,Vector3? colour,string channels,float power,float strength)
  {
   if(colour is not{} glow||Pin(m,directory,role)is not{} picture)return null;
   var most=Math.Max(glow.X,Math.Max(glow.Y,glow.Z));if(most<=0)return null;
   return b with{BaseColourFile=$"@shape|{picture}|{Numbers(glow/Math.Max(1,most))}|{channels}|{Numbers(new Vector3(power,strength,0))}",TintLinear=Vector3.One,Opacity=1,
    Evidence=b.Evidence+" Glowing layer in its own colour, shaped by its mask picture; its movement and its fading with the view are left out. Best guess."};
  }
  if(Has(scalars,"Tendril End - Power",out _))return With("Alpha",Colour(colours,"BaseColor"),"RGA",1,1);
  if(Has(scalars,"Emissive",out _))return With("Alpha",Colour(colours,"BaseColor"),"R",1,1);
  return With("Alpha_Texture",Colour(colours,"Emissive_Color"),"R",Math.Max(.01f,Number(scalars,"Alpha_Power",1)),Math.Max(0,Number(scalars,"Alpha_Opacity",1)));
 }
 // Materials whose surface has to be made first. Every other one comes back as it is.
 static Binding Made(Binding b,JsonElement m,string directory)
 {
  var p=Child(m,"native_parameters");var colours=Child(p,"Colors");var scalars=Child(p,"Scalars");
  if(b.BaseColourFile is{} relief&&Has(scalars,"2_Emissive_Intensity",out _)&&Pin(m,directory,"RampTex")is{} table&&Pin(m,directory,"Tex_ID")is{} kinds)
   return b with{BaseColourFile=$"@table|{relief}|{kinds}|{table}",AemFile="@lights|"+kinds,GlowLinear=HeldGlow((Colour(colours,"2_Emissive Color")??Vector3.One)*Math.Max(0,Number(scalars,"2_Emissive_Intensity",1))),GlowTimesBase=false,
    Evidence=b.Evidence+" Colours from the team's table, by the gun's own place picture; best guess. The picture behind the windows and the running lights are left out."};
  // The windows of a team gun are a part of their own, with the window row for every place.
  if(b.BaseColourFile is{} pane&&Has(scalars,"3_Lut_Gradient_Blend",out _)&&!Has(Child(m,"textures"),"Tex_ID",out _)&&Pin(m,directory,"RampTex")is{} rows)
   return b with{BaseColourFile=$"@row|{pane}|{rows}|3",Evidence=b.Evidence+" Window of a team gun in the colours of the team's table; best guess. The picture behind it is left out."};
  if(b.BaseColourFile is null&&b.AemFile is{} aem&&Colour(colours,"Glass Tint 1")is{} open&&Colour(colours,"AO Color 1")is{} shade)
   return b with{BaseColourFile=$"@mirror|{aem}|{Numbers(open*.8f)}|{Numbers(shade)}",SpecularMasksFile=$"@even|{aem}|{Numbers(new Vector3(Number(scalars,"Metallic",1),Number(scalars,"Roughness",.2f),.5f))}",SpecularPacking="MRS: made from the material's own numbers",
    GlowLinear=Vector3.Zero,Evidence=b.Evidence+" Mirror metal in its own colours; the room it mirrors in the game is left out."};
  // Here the red of MRS is not metal: the role says that it holds the opacity.
  if(b.BlendMode>=2&&b.BaseColourFile is{} shell&&b.SpecularMasksFile is{} covers&&Child(m,"textures")is{ValueKind:JsonValueKind.Object}roles&&
   roles.EnumerateObject().Any(x=>x.Name.StartsWith("MRS (",StringComparison.Ordinal)&&x.Name.Contains("Opacity",StringComparison.Ordinal)))
  {
   var rim=Math.Max(0,Number(scalars,"Base Opacity",1))*Rim(Number(scalars,"Opacity Fresnel Exponent",2));
   return b with{BaseColourFile=$"@clear|{shell}|{covers}|{Numbers(new Vector3(Math.Max(0,Number(scalars,"Opacity Mask Scale",1)),rim,0))}",SpecularMasksFile="@dull|"+covers,Opacity=Math.Clamp(Number(scalars,"Opacity",1),0,1),
    Evidence=b.Evidence+" Clear plastic: covers as much as its own mask says, plus the average of its rim; best guess. Refraction and the mirrored room are left out."};
  }
  if(b.BlendMode==1&&Colour(colours,"Color 01")is{} ink&&Pin(m,directory,"Decal Color Mask")is{} areas&&Pin(m,directory,"Decal Texture")is{} drawing)
   return b with{BaseColourFile=$"@mark|{drawing}|{areas}|{Numbers(ink)}|{Numbers(Colour(colours,"Color 02")??ink)}",TintLinear=Vector3.One,Evidence=b.Evidence+" Lettering in its own colours, cut out along its drawing; its wear is left out."};
  if(b.BaseColourFile is{} card&&b.AemFile is{} outline&&CardCutByAem(b,m,scalars))
   return b with{BaseColourFile=$"@cut|{card}|{outline}",Evidence=b.Evidence+" Cut out by the blue of AEM."};
  return Eyes(b,m,directory,scalars)??ShapedGlow(b,m,directory,colours,scalars)??b;
 }
}
