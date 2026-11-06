namespace ValorantMvm;

// The flare's intermediate convolution maps; the final composite retains the viewport resolution.
static class InteractiveLensPreview
{
 internal static (int Width,int Height) FlareWorkSize((int Width,int Height) full,bool interacting)
 {
  const int maxMovingAxis=192;
  var longest=Math.Max(full.Width,full.Height);
  if(!interacting||longest<=maxMovingAxis)return full;
  var scale=maxMovingAxis/(double)longest;
  return(Math.Max(1,(int)Math.Round(full.Width*scale)),Math.Max(1,(int)Math.Round(full.Height*scale)));
 }
}
