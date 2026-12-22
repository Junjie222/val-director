namespace ValorantMvm;

// One immutable preview command, independent of the live global grade and of later edits in a Render dialog.
sealed class RenderPreviewRequest : EventArgs
{
 public CompositionSettings Composition {get;}
 public int Quality {get;}
 public int Width {get;}
 public int Height {get;}
 public int Samples {get;}
 public string Description=>$"{RenderSettings.Qualities[Quality].Label} · {Width} × {Height}"+(Samples==0?" · raster":$" · {Samples} samples");
 RenderPreviewRequest(CompositionSettings composition,int quality,int width,int height,int samples)
 {Composition=composition with{};Quality=quality;Width=width;Height=height;Samples=samples;}
 public static RenderPreviewRequest Create(CompositionSettings composition,int quality,int width,int height,int? sampleBudget=null)
 {
  RenderSettings.ValidateSampleBudget(sampleBudget);ArgumentNullException.ThrowIfNull(composition);composition.Validate();if(quality<0||quality>=RenderSettings.Qualities.Length)throw new ArgumentOutOfRangeException(nameof(quality));if(width is <16 or >16384||height is <16 or >16384)throw new ArgumentOutOfRangeException(nameof(width));
  var scale=Math.Min(1,Math.Sqrt(1280d*720/((double)width*height)));var w=(int)Math.Round(width*scale);var h=(int)Math.Round(height*scale);if(w<16||h<16)throw new ArgumentException("The preview aspect ratio is too wide or tall.");return new(composition,quality,w,h,quality==0?0:sampleBudget??Math.Min(256,quality==2?128:RenderSettings.Qualities[quality].Samples));
 }
}
