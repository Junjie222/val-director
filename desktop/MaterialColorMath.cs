namespace ValorantMvm;
static class MaterialColorMath
{
 // glTF base-color texels are sRGB; material factors multiply linear RGB.
 internal static byte[] TintTable(double factor)
 {
  if(!double.IsFinite(factor)||factor<0||factor>1)throw new InvalidDataException("Base-color factor must be within0..1.");
  var table=new byte[256];for(var value=0;value<256;value++)
  {
   if(factor==1){table[value]=(byte)value;continue;}
   var srgb=value/255d;var linear=(srgb<=.04045?srgb/12.92:Math.Pow((srgb+.055)/1.055,2.4))*factor;
   var encoded=linear<=.0031308?linear*12.92:1.055*Math.Pow(linear,1/2.4)-.055;
   table[value]=(byte)Math.Clamp(Math.Round(encoded*255,MidpointRounding.AwayFromZero),0,255);
  }
  return table;
 }
}
