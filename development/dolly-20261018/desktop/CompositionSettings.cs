using System.Text.Json.Serialization;

namespace ValorantMvm;

// A frame's grading is shared by the live GPU pass and the traced BGRA resolve. DOF is a camera lens setting;
// it is evaluated by the path tracer against the scene, never approximated by blurring the finished image.
sealed record CompositionSettings
{
 public double ExposureEv {get;init;}
 public double Temperature {get;init;}
 public double Tint {get;init;}
 public double Contrast {get;init;}=1;
 public double Saturation {get;init;}=1;
 public double Bloom {get;init;}
 public double Vignette {get;init;}
 public double LetterboxAspect {get;init;}
 public bool DepthOfField {get;init;}
 public bool AutoFocus {get;init;}=true;
 public double FocusDistanceCm {get;init;}=1000;
 public double ApertureFStop {get;init;}=2.8;
 public bool PreviewEnabled {get;init;}=true;
 public bool TracedPreview {get;init;}// Legacy preference retained for project round trips. Rendering a preview is an explicit command.
 public int PreviewSamples {get;init;}=16;
 public bool CustomLighting {get;init;}
 public double SunAzimuth {get;init;}=135;
 public double SunElevation {get;init;}=45;
 public double SunIntensity {get;init;}=1;
 public double SkyIntensity {get;init;}=1;
 public double SunWarmth {get;init;}
 public double SunAngularSize {get;init;}=.5357;
 public bool CustomFog {get;init;}
 public bool FogEnabled {get;init;}=true;
 public double FogDensity {get;init;}=1;
 public double FogHeightCm {get;init;}
 public double FogHeightFalloff {get;init;}=1;
 public double FogStartCm {get;init;}
 public double FogRed {get;init;}=.5;
 public double FogGreen {get;init;}=.6;
 public double FogBlue {get;init;}=.7;
 // Relight: share of the map's baked light (bounce, sky, lamps) kept when the user's sun replaces the recorded sun.
 public double BakedBounce {get;init;}=1;
 // Volumetric sun shafts (path traced): density multiplier, forward scattering and range from the camera.
 public double ShaftAmount {get;init;}=1;
 public double ShaftScatter {get;init;}=.6;
 public double ShaftRangeM {get;init;}=80;
 // Sunlit dust motes (path traced): a procedural, seeded particle field around the camera. 0 = off.
 public double DustAmount {get;init;}
 public double DustSizeMm {get;init;}=1.2;
 public double DustRangeM {get;init;}=10;
 public double DustBrightness {get;init;}=6;
 public bool AdaptiveSampling {get;init;}=true;
 public double NoiseThreshold {get;init;}=.02;
 public int MinimumSamples {get;init;}=16;
 [JsonIgnore] public bool HasImageEffects=>ExposureEv!=0||Temperature!=0||Tint!=0||Contrast!=1||Saturation!=1||Bloom!=0||Vignette!=0||LetterboxAspect!=0;
 public void Validate()
 {
  static void Range(double v,double min,double max,string name){if(!double.IsFinite(v)||v<min||v>max)throw new InvalidDataException("Invalid composition "+name+".");}
  Range(ExposureEv,-4,4,nameof(ExposureEv));Range(Temperature,-1,1,nameof(Temperature));Range(Tint,-1,1,nameof(Tint));Range(Contrast,0,2,nameof(Contrast));Range(Saturation,0,2,nameof(Saturation));Range(Bloom,0,2,nameof(Bloom));Range(Vignette,0,1,nameof(Vignette));
  if(LetterboxAspect!=0)Range(LetterboxAspect,1,3,nameof(LetterboxAspect));Range(FocusDistanceCm,10,100000,nameof(FocusDistanceCm));Range(ApertureFStop,.4,32,nameof(ApertureFStop));if(PreviewSamples is <4 or >64)throw new InvalidDataException("Invalid composition preview samples.");
  Range(SunAzimuth,-180,180,nameof(SunAzimuth));Range(SunElevation,-10,90,nameof(SunElevation));Range(SunIntensity,0,8,nameof(SunIntensity));Range(SkyIntensity,0,4,nameof(SkyIntensity));Range(SunWarmth,-1,1,nameof(SunWarmth));Range(SunAngularSize,.1,10,nameof(SunAngularSize));
  Range(FogDensity,0,5,nameof(FogDensity));Range(FogHeightCm,-100000,100000,nameof(FogHeightCm));Range(FogHeightFalloff,0,4,nameof(FogHeightFalloff));Range(FogStartCm,0,100000,nameof(FogStartCm));Range(FogRed,0,1,nameof(FogRed));Range(FogGreen,0,1,nameof(FogGreen));Range(FogBlue,0,1,nameof(FogBlue));
  Range(BakedBounce,0,1,nameof(BakedBounce));Range(ShaftAmount,0,20,nameof(ShaftAmount));Range(ShaftScatter,0,.95,nameof(ShaftScatter));Range(ShaftRangeM,5,300,nameof(ShaftRangeM));
  Range(DustAmount,0,5,nameof(DustAmount));Range(DustSizeMm,.2,10,nameof(DustSizeMm));Range(DustRangeM,1,40,nameof(DustRangeM));Range(DustBrightness,0,40,nameof(DustBrightness));
  Range(NoiseThreshold,.001,.1,nameof(NoiseThreshold));if(MinimumSamples is <8 or >128)throw new InvalidDataException("Minimum samples must be 8–128.");
 }
}

// Editable text is a draft until commit. Refreshes may update the model without discarding a partial or invalid entry.
sealed class NumericSettingDraft(double min,double max)
{
 public string Text {get;private set;}="";
 public bool IsDirty {get;private set;}
 public string? Error {get;private set;}
 public void Edit(string text){Text=text;IsDirty=true;Error=null;}
 public void Refresh(double modelValue,bool force=false)
 {if(!force&&IsDirty)return;Text=modelValue.ToString("R",System.Globalization.CultureInfo.InvariantCulture);IsDirty=false;Error=null;}
 public bool TryCommit(out double value)
 {
  if(!double.TryParse(Text,System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out value)||!double.IsFinite(value)||value<min||value>max)
  {Error=string.Create(System.Globalization.CultureInfo.InvariantCulture,$"Enter a number from {min} to {max}.");return false;}
  Text=value.ToString("R",System.Globalization.CultureInfo.InvariantCulture);IsDirty=false;Error=null;return true;
 }
}

static class CompositionProcessor
{
 static readonly double[] Linear=Enumerable.Range(0,256).Select(i=>{var c=i/255d;return c<=.04045?c/12.92:Math.Pow((c+.055)/1.055,2.4);}).ToArray();
 static byte Srgb(double c){c=Math.Clamp(c,0,1);return (byte)Math.Clamp((int)Math.Round(255*(c<=.0031308?c*12.92:1.055*Math.Pow(c,1/2.4)-.055)),0,255);}
 internal static (double R,double G,double B) Grade(byte r,byte g,byte b,CompositionSettings s)
 {
  var exposure=Math.Pow(2,s.ExposureEv);var red=Linear[r]*exposure*Math.Pow(2,s.Temperature*.45+s.Tint*.2);var green=Linear[g]*exposure*Math.Pow(2,-s.Tint*.35);var blue=Linear[b]*exposure*Math.Pow(2,-s.Temperature*.45+s.Tint*.2);
  red=Math.Max(0,(red-.18)*s.Contrast+.18);green=Math.Max(0,(green-.18)*s.Contrast+.18);blue=Math.Max(0,(blue-.18)*s.Contrast+.18);var l=.2126*red+.7152*green+.0722*blue;
  return (Math.Max(0,l+(red-l)*s.Saturation),Math.Max(0,l+(green-l)*s.Saturation),Math.Max(0,l+(blue-l)*s.Saturation));
 }
 // Render-pass layers: premultiplied top-down BGRA graded as straight colour (unpremultiply, grade, premultiply), with colour above
 // alpha treated as additive light (grade(light) - grade(black)). Vignette and letterbox as ApplyBgra (bars become transparent);
 // bloom is a whole-frame effect and stays on the Everything and World passes only.
 internal static byte[] ApplyPremultipliedBgra(byte[] pixels,int width,int height,CompositionSettings settings)
 {
  ArgumentNullException.ThrowIfNull(pixels);settings.Validate();if(width<=0||height<=0||pixels.Length!=checked(width*height*4))throw new ArgumentException("Composition needs one complete BGRA frame.");
  var output=(byte[])pixels.Clone();if(!settings.HasImageEffects)return output;var barHalf=settings.LetterboxAspect>0?Math.Min(1,width/(settings.LetterboxAspect*height)):1;var black=Grade(0,0,0,settings);
  Parallel.For(0,height,y=>
  {
   var ny=(y+.5)*2/height-1;
   for(var x=0;x<width;x++)
   {
    var i=(y*width+x)*4;if(Math.Abs(ny)>barHalf){output[i]=output[i+1]=output[i+2]=output[i+3]=0;continue;}
    var nx=(x+.5)*2/width-1;var shade=Math.Clamp(1-settings.Vignette*(nx*nx+ny*ny)*.6,0,1);int a=pixels[i+3];var result=new double[3];
    if(a>0)
    {
     static byte Straight(byte c,int a)=>(byte)Math.Min(255,(Math.Min((int)c,a)*255+a/2)/a);
     var g=Grade(Straight(pixels[i+2],a),Straight(pixels[i+1],a),Straight(pixels[i],a),settings);result[0]=Encode(g.R*shade)*a/255d;result[1]=Encode(g.G*shade)*a/255d;result[2]=Encode(g.B*shade)*a/255d;
    }
    // light above the alpha (glows): graded as light over black
    int er=Math.Max(0,pixels[i+2]-a),eg=Math.Max(0,pixels[i+1]-a),eb=Math.Max(0,pixels[i]-a);
    if(er+eg+eb>0){var g=Grade((byte)er,(byte)eg,(byte)eb,settings);result[0]+=Math.Max(0,Encode(g.R*shade)-Encode(black.R*shade));result[1]+=Math.Max(0,Encode(g.G*shade)-Encode(black.G*shade));result[2]+=Math.Max(0,Encode(g.B*shade)-Encode(black.B*shade));}
    output[i+2]=(byte)Math.Clamp(Math.Round(result[0]),0,255);output[i+1]=(byte)Math.Clamp(Math.Round(result[1]),0,255);output[i]=(byte)Math.Clamp(Math.Round(result[2]),0,255);
   }
  });return output;
 }
 static double Encode(double c){c=Math.Clamp(c,0,1);return 255*(c<=.0031308?c*12.92:1.055*Math.Pow(c,1/2.4)-.055);}
 // Top-down BGRA; the input remains untouched. A neutral grade is byte-identical, including alpha.
 public static byte[] ApplyBgra(byte[] pixels,int width,int height,CompositionSettings settings)
 {
  ArgumentNullException.ThrowIfNull(pixels);ArgumentNullException.ThrowIfNull(settings);settings.Validate();if(width<=0||height<=0||pixels.Length!=checked(width*height*4))throw new ArgumentException("Composition needs one complete BGRA frame.");
  var output=(byte[])pixels.Clone();if(!settings.HasImageEffects)return output;var bloomStep=Math.Max(1,(int)Math.Floor(Math.Min(width,height)*.006));var barHalf=settings.LetterboxAspect>0?Math.Min(1,width/(settings.LetterboxAspect*height)):1;
  Parallel.For(0,height,y=>
  {
   var ny=(y+.5)*2/height-1;
   for(var x=0;x<width;x++)
   {
    var i=(y*width+x)*4;if(Math.Abs(ny)>barHalf){output[i]=output[i+1]=output[i+2]=0;output[i+3]=255;continue;}
    var c=Grade(pixels[i+2],pixels[i+1],pixels[i],settings);var red=c.R;var green=c.G;var blue=c.B;
    if(settings.Bloom>0)
    {
     double br=0,bg=0,bb=0;
     for(var oy=-1;oy<=1;oy++)for(var ox=-1;ox<=1;ox++)
     {
      var xx=Math.Clamp(x+ox*bloomStep,0,width-1);var yy=Math.Clamp(y+oy*bloomStep,0,height-1);var j=(yy*width+xx)*4;var t=Grade(pixels[j+2],pixels[j+1],pixels[j],settings);var weight=(ox==0?2:1)*(oy==0?2:1)/16d;var l=.2126*t.R+.7152*t.G+.0722*t.B;var bright=Math.Max(0,l-.65)/Math.Max(l,.00001);br+=t.R*bright*weight;bg+=t.G*bright*weight;bb+=t.B*bright*weight;
     }
     red+=br*settings.Bloom*.8;green+=bg*settings.Bloom*.8;blue+=bb*settings.Bloom*.8;
    }
    var nx=(x+.5)*2/width-1;var shade=Math.Clamp(1-settings.Vignette*(nx*nx+ny*ny)*.6,0,1);output[i+2]=Srgb(red*shade);output[i+1]=Srgb(green*shade);output[i]=Srgb(blue*shade);
   }
  });return output;
 }
}
