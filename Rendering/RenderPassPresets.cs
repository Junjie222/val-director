namespace ValorantMvm;

// Recipes are only a simpler front end to existing passes. Opening the dialog never replaces a custom selection.
static class RenderPassPresets
{
 internal sealed record Entry(string Key,string Label,string Detail);
 internal static readonly Entry[] All=[
  new("none","None · final render only","The finished image or movie. No extra files are needed for normal rendering."),
  new("depth","Depth · for editing","Also save one 16-bit depth PNG per frame. Bright areas are farther from the camera."),
  new("layers","Separate editing layers","Also save the map, characters, first-person weapon and effects as four PNG layers for compositing."),
  new("custom","Custom","Your individual pass choices are preserved. Open Advanced to change them.")];
 static readonly string[] layerStreams=RenderPassNames.Stack.Select(l=>RenderPassNames.Key(l,RenderPass.Beauty)).ToArray();
 internal static string Match(RenderPassSettings settings)
 {
  if(settings.IsEmpty)return "none";
  if(settings.Streams.Length==1&&settings.Has(RenderLayer.Everything,RenderPass.Depth)&&!settings.DepthExr)return "depth";
  if(!settings.StraightAlpha&&settings.Streams.Length==layerStreams.Length&&layerStreams.All(s=>settings.Streams.Contains(s,StringComparer.Ordinal)))return "layers";
  return "custom";
 }
 internal static RenderPassSettings Apply(string key,RenderPassSettings current)=>key switch
 {
  "none"=>current with{Streams=[]},
  "depth"=>current with{Streams=[RenderPassNames.Key(RenderLayer.Everything,RenderPass.Depth)],DepthExr=false},
  "layers"=>current with{Streams=[..layerStreams],StraightAlpha=false},
  "custom"=>current,
  _=>throw new ArgumentOutOfRangeException(nameof(key))
 };
}
