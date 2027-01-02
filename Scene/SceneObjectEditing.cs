namespace ValorantMvm;

// Scrub rates use displayed units, independent of the complete native-space validation range.
static class SceneObjectEditing
{
 internal static ValueField Field(string id,double min,double max)
 {
  var position=id is "x" or "y" or "z";var scale=id is "sx" or "sy" or "sz";
  var unit=position||id is "range" or "radius" or "width" or "height" or "paint-depth"?"cm":id=="temperature"?"K":"";
  var field=new ValueField("Object_"+id.Replace('-','_'),min,max,id=="temperature"?100:scale?.01:.1,position?1:id=="temperature"?0:2,unit);
  field.DragUnitsPerPixel=id switch
  {
   "x" or "y" or "z" or "width" or "height"=>1,
   "yaw" or "pitch" or "roll" or "radius"=>.5,
   "sx" or "sy" or "sz"=>.01,
   "temperature"=>100,
   "intensity"=>.05,
   "range"=>5,
   "inner" or "outer"=>.25,
   "screen-brightness" or "screen-light"=>.05,
   "paint-depth"=>.5,
   "opacity" or "paint-reveal" or "paint-opacity" or "actor-crouch" or "actor-ads"=>.005,
   "actor-pitch"=>.25,
   "screen-on" or "screen-scanlines" or "screen-curvature" or "screen-flicker" or "screen-glow"=>.005,
   _=>.1
  };
  return field;
 }
}
