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
 public static RenderPreviewRequest Create(CompositionSettings composition,int quality,int width,int height)
 {
  ArgumentNullException.ThrowIfNull(composition);composition.Validate();if(quality is <0 or >3)throw new ArgumentOutOfRangeException(nameof(quality));if(width is <16 or >16384||height is <16 or >16384)throw new ArgumentOutOfRangeException(nameof(width));
  var scale=Math.Min(1,Math.Min(1280d/width,720d/height));var w=(int)Math.Round(width*scale);var h=(int)Math.Round(height*scale);if(w<16||h<16)throw new ArgumentException("The preview aspect ratio is too wide or tall.");return new(composition,quality,w,h,quality switch{0=>0,1=>64,2=>128,_=>256});
 }
}
