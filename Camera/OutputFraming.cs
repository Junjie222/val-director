namespace ValorantMvm;

// The shape of the rendered picture. A camera's field of view is always the one of a 16:9 frame; any other shape keeps that frame's
// height, so a vertical video shows the middle of the same view and an ultrawide one shows more at the sides. The Studio converts a
// frame once, when it is built for the viewport or an export; projects, keys and panels keep the 16:9 number.
static class OutputFraming
{
 internal const double Wide=16d/9;
 internal const int MinWidth=320,MinHeight=240,MaxSide=4096,MaxPixels=4096*2160;
 internal static readonly (string Label,double Aspect)[] Shapes=[("16:9 wide",16d/9),("9:16 vertical",9d/16),("1:1 square",1),("4:5 portrait",4d/5),("21:9 ultrawide",21.5/9)];
 internal static double Aspect=>(double)RenderSettings.ExportWidth/RenderSettings.ExportHeight;
 internal static double Scale=>ScaleOf(Aspect);
 // 1 for everything that is 16:9 within rounding, so those frames stay the very same objects.
 internal static double ScaleOf(double aspect){var s=aspect/Wide;return Math.Abs(s-1)<.01?1:s;}
 internal static double Fov(double fov,double scale)=>scale==1?fov:Math.Atan(Math.Tan(Math.Clamp(fov,.01,179)*Math.PI/360)*scale)*360/Math.PI;
 static CameraPose Apply(CameraPose pose,double scale)=>scale==1?pose:pose with{Fov=Fov(pose.Fov,scale)};
 static ReplayFrame Apply(ReplayFrame frame,double scale)=>scale==1?frame:frame with{Camera=Apply(frame.Camera,scale),AimCamera=frame.AimCamera is { } aim?Apply(aim,scale):null,RecordedPovCamera=frame.RecordedPovCamera is { } pov?Apply(pov,scale):null};
 internal static CameraPose ToOutput(CameraPose pose)=>Apply(pose,Scale);
 internal static ReplayFrame ToOutput(ReplayFrame frame)=>Apply(frame,Scale);
 internal static CameraPose FromOutput(CameraPose pose)=>Apply(pose,1/Scale);
 // A frame built for the project's output, shown in a picture of another shape (the Render window's preview, a photographic still).
 internal static ReplayFrame Reframe(ReplayFrame frame,int width,int height){var scale=ScaleOf((double)width/height)/Scale;return Math.Abs(scale-1)<.01?frame:Apply(frame,scale);}
 // The largest picture of the output's shape inside a box, in whole units.
 internal static (double Width,double Height) Fit(double width,double height)
 {
  if(Scale==1){var wide=Math.Max(16,Math.Min(width,height*16/9d));return(wide,wide*9/16);}
  var a=Aspect;var w=Math.Max(16,Math.Min(width,height*a));return(w,w/a);
 }
 internal static int ShapeOf(int width,int height){var a=(double)width/height;for(var i=0;i<Shapes.Length;i++)if(Math.Abs(a/Shapes[i].Aspect-1)<.03)return i;return -1;}
 // The size of another shape that is closest to the present one (1080p wide becomes 1080 x 1920).
 internal static (int Width,int Height) SizeFor(int shape,int width,int height)
 {
  var tier=Math.Min(width,height);var best=RenderSettings.Sizes.Where(s=>ShapeOf(s.Width,s.Height)==shape).OrderBy(s=>Math.Abs(Math.Min(s.Width,s.Height)-tier)).ThenBy(s=>s.Width*s.Height).First();
  return(best.Width,best.Height);
 }
 internal static bool Fits(int width,int height)=>width is >=16 and <=MaxSide&&height is >=16 and <=MaxSide&&(long)width*height<=MaxPixels;
 internal static string? Problem(int width,int height)=>
  width<MinWidth||height<MinHeight?$"The smallest size is {MinWidth} × {MinHeight}.":width>MaxSide||height>MaxSide?$"The longest side is {MaxSide} pixels.":(long)width*height>MaxPixels?"That is more than 4096 × 2160 pixels in total.":
  width%2!=0||height%2!=0?"Width and height must be even numbers.":null;
}
