namespace ValorantMvm;

// What one screen shows at a replay time: its model, the composed picture (null while off) and its emission. Renders decode the exact
// media frame at render size; the live viewport decodes smaller in the background (Pending while nothing of that size is decoded yet).
static class ScreenRuntime
{
 public const int LiveWidth=512,RenderWidth=1024;
 internal sealed record State(ScreenModel Model,ScreenImage.Picture? Picture,double Emission,string Key,string Status,bool Pending,long MediaFrame);
 static readonly Dictionary<(string,bool),(string Key,ScreenImage.Picture Picture)> composed=[];
 internal static int Compositions {get;private set;}
 internal static void Forget(IEnumerable<string> keep){lock(composed)foreach(var k in composed.Keys.Where(k=>!keep.Contains(k.Item1)).ToArray())composed.Remove(k);}
 // The source picture: the media frame, an image, or a placeholder card (no media chosen / missing or changed / unreadable).
 internal static (byte[]? Px,int W,int H,string Key,string Status,long Frame) Source(ScreenSettings s,long time,bool live)
 {
  if(s.Media is null){var c=ScreenMedia.Placeholder(false);return(c.Px,c.W,c.H,"none","No media",0);}
  var path=ScreenMedia.Resolve(s.Media,s.MediaSha256);
  if(path is null){var c=ScreenMedia.Placeholder(true);return(c.Px,c.W,c.H,"missing","Media missing: "+s.MediaName,0);}
  try
  {
   if(s.IsImage){var side=live?ScreenMedia.PreviewSide:ScreenMedia.RenderSide*2;var i=ScreenMedia.Image(path,side);return(i.Px,i.W,i.H,s.MediaSha256+":"+side,s.MediaName+" · image",0);}
   var v=ScreenMedia.Probe(path);var frame=ScreenTiming.FrameAt(s,time,v.FpsNumerator,v.FpsDenominator,v.Frames);var size=live?ScreenMedia.PreviewSide:ScreenMedia.RenderSide;var (w,h)=v.Size(size);
   var px=v.Frame(frame,size,!live);return(px,w,h,s.MediaSha256+":"+size+":"+frame+(px is null?":pending":""),$"{s.MediaName} · frame {frame+1}/{v.Frames}",frame);
  }
  catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or NotSupportedException or FileFormatException)
  {var c=ScreenMedia.Placeholder(true);return(c.Px,c.W,c.H,"error","Media unreadable: "+e.Message,0);}
 }
 internal static State Evaluate(SceneObject o,long time,bool live)
 {
  var s=o.Screen!;var (model,problem)=ScreenModels.For(s);
  if(!s.On||s.Brightness<=0)return new(model,null,0,"off",problem??"Off",false,0);
  var src=Source(s,time,live);var emission=ScreenImage.Emission(s,time);
  if(src.Px is null)return new(model,null,emission,src.Key,"Decoding…",true,src.Frame);
  var width=live?LiveWidth:RenderWidth;var timeKey=s.Flicker>0?":"+time:"";
  var key=$"{src.Key}|{model.Aspect:R}|{s.Fit}|{s.Scanlines:R}|{s.Curvature:R}|{s.Flicker:R}|{s.Glow:R}|{width}{timeKey}";
  lock(composed)if(composed.TryGetValue((o.Id,live),out var hit)&&hit.Key==key)return new(model,hit.Picture,emission,key,problem??src.Status,false,src.Frame);
  var picture=ScreenImage.Compose(src.Px,src.W,src.H,s,model.Aspect,width,time);Compositions++;lock(composed)composed[(o.Id,live)]=(key,picture);
  return new(model,picture,emission,key,problem??src.Status,false,src.Frame);
 }
}
