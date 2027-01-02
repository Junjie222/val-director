namespace ValorantMvm;
sealed record ObjectKeyField(string Id,string Label,double Min,double Max,SceneKeyKind Kind,Func<SceneObject,double[]> Read,Func<SceneObject,double[],SceneObject> Write);
static class ObjectKeyCatalog
{
 static ObjectKeyField F(string id,string label,double min,double max,Func<SceneObject,double> get,Func<SceneObject,double,SceneObject> set,SceneKeyKind kind=SceneKeyKind.Float)=>new(id,label,min,max,kind,o=>[get(o)],(o,v)=>set(o,v[0]));
 internal static readonly ObjectKeyField[] Fields=[
  F("visible","Visible",0,1,o=>o.Hidden?0:1,(o,v)=>o with{Hidden=v<.5},SceneKeyKind.Switch),
  F("opacity","Opacity",0,1,o=>o.Opacity,(o,v)=>o with{Opacity=Math.Clamp(v,0,1)}),
  F("shadows","Shadows",0,1,o=>o.Shadows?1:0,(o,v)=>o with{Shadows=v>=.5},SceneKeyKind.Switch),
  F("x","Position X",-1000000,1000000,o=>o.X,(o,v)=>o with{X=v}),F("y","Position Y",-1000000,1000000,o=>o.Y,(o,v)=>o with{Y=v}),F("z","Position Z",-1000000,1000000,o=>o.Z,(o,v)=>o with{Z=v}),
  F("yaw","Yaw",-180,180,o=>o.Yaw,(o,v)=>o with{Yaw=v},SceneKeyKind.Angle),F("pitch","Pitch",-180,180,o=>o.Pitch,(o,v)=>o with{Pitch=v},SceneKeyKind.Angle),F("roll","Roll",-180,180,o=>o.Roll,(o,v)=>o with{Roll=v},SceneKeyKind.Angle),
  F("sx","Scale X",.01,100,o=>o.ScaleX,(o,v)=>o with{ScaleX=v}),F("sy","Scale Y",.01,100,o=>o.ScaleY,(o,v)=>o with{ScaleY=v}),F("sz","Scale Z",.01,100,o=>o.ScaleZ,(o,v)=>o with{ScaleZ=v}),
  new("colour","Colour",0,1,SceneKeyKind.Colour,o=>[o.Red,o.Green,o.Blue],(o,v)=>o with{Red=v[0],Green=v[1],Blue=v[2]}),
  F("temperature","Temperature",0,40000,o=>o.Temperature,(o,v)=>o with{Temperature=v}),F("intensity","Intensity",0,1000,o=>o.Intensity,(o,v)=>o with{Intensity=v}),
  F("range","Range",10,100000,o=>o.RangeCm,(o,v)=>o with{RangeCm=v}),F("radius","Source radius",0,1000,o=>o.RadiusCm,(o,v)=>o with{RadiusCm=v}),
  F("width","Width",1,10000,o=>o.WidthCm,(o,v)=>o with{WidthCm=v}),F("height","Height",1,10000,o=>o.HeightCm,(o,v)=>o with{HeightCm=v}),
  F("inner","Inner cone",0,89,o=>o.InnerCone,(o,v)=>o with{InnerCone=v}),F("outer","Outer cone",.1,89,o=>o.OuterCone,(o,v)=>o with{OuterCone=v}),
  // Screen props: on/off is keyed as 1/0 (on while the keyed value is at least one half); the rest are the screen's look.
  S("screen-on","Screen on",0,1,s=>s.On?1:0,(s,v)=>s with{On=v>=.5}),S("screen-brightness","Brightness",0,50,s=>s.Brightness,(s,v)=>s with{Brightness=v}),
  S("screen-scanlines","Scanlines",0,1,s=>s.Scanlines,(s,v)=>s with{Scanlines=v}),S("screen-curvature","Curvature",0,1,s=>s.Curvature,(s,v)=>s with{Curvature=v}),
  S("screen-flicker","Flicker",0,1,s=>s.Flicker,(s,v)=>s with{Flicker=v}),S("screen-glow","Glow",0,1,s=>s.Glow,(s,v)=>s with{Glow=v}),
  S("screen-light","Light",0,4,s=>s.Light,(s,v)=>s with{Light=v}),
  S("screen-fit","Screen fit",0,ScreenSettings.Fits.Length-1,s=>Array.IndexOf(ScreenSettings.Fits,s.Fit),(s,v)=>s with{Fit=ScreenSettings.Fits[(int)v]},SceneKeyKind.Choice),
  // Spray groups and image sprays: the draw-on reveal (0 hidden, 1 complete) and the paint's opacity.
  P("paint-reveal","Reveal",0,1,p=>p.Reveal,(p,v)=>p with{Reveal=v}),P("paint-opacity","Paint opacity",0,1,p=>p.Opacity,(p,v)=>p with{Opacity=v}),
  P("paint-depth","Depth",1,500,p=>p.DepthCm,(p,v)=>p with{DepthCm=v}),
  F("paint-white-world","Show in white world",0,1,
   o=>o.Paint is { } p&&(o.Kind=="paint"?p.Strokes?.All(s=>s.WhiteWorld)==true:p.WhiteWorld)?1:0,
   (o,v)=>o.Paint is not { } p?o:o with{Paint=o.Kind=="paint"?p with{Strokes=p.Strokes?.Select(s=>s with{WhiteWorld=v>=.5}).ToArray()}:p with{WhiteWorld=v>=.5}},SceneKeyKind.Switch),
  // Actors: the aim pitch and the crouch weight (0 standing, 1 crouched).
  A("actor-pitch","Aim pitch",-89,89,a=>a.AimPitch,(a,v)=>a with{AimPitch=v}),A("actor-crouch","Crouch",0,1,a=>a.Crouch,(a,v)=>a with{Crouch=v}),
  A("actor-ads","Aim down sights",0,1,a=>a.Ads,(a,v)=>a with{Ads=v})];
 static readonly ActorSettings NoActor=new();
 static ObjectKeyField A(string id,string label,double min,double max,Func<ActorSettings,double> get,Func<ActorSettings,double,ActorSettings> set)=>F(id,label,min,max,o=>get(o.Actor??NoActor),(o,v)=>o.Actor is { } a?o with{Actor=set(a,v)}:o);
 static readonly PaintSettings NoPaint=new();
 static ObjectKeyField P(string id,string label,double min,double max,Func<PaintSettings,double> get,Func<PaintSettings,double,PaintSettings> set)=>F(id,label,min,max,o=>get(o.Paint??NoPaint),(o,v)=>o.Paint is { } p?o with{Paint=set(p,v)}:o);
 static readonly ScreenSettings NoScreen=new();
 static ObjectKeyField S(string id,string label,double min,double max,Func<ScreenSettings,double> get,Func<ScreenSettings,double,ScreenSettings> set,SceneKeyKind kind=SceneKeyKind.Float)=>F(id,label,min,max,o=>get(o.Screen??NoScreen),(o,v)=>o.Screen is { } s?o with{Screen=set(s,v)}:o,kind);
 public static string Id(string objectId,string field)=>"object."+objectId+"."+field;
 public static string? Target(string id){var p=id.Split('.');return p.Length==3&&p[0]=="object"&&Guid.TryParseExact(p[1],"D",out _)?p[1]:null;}
 public static SceneKeyChannel? Find(string id)
 {
  if(Target(id) is not { } target)return null;var field=Fields.FirstOrDefault(f=>f.Id==id.Split('.')[2]);if(field is null)return null;
  return new(id,field.Label+" · "+target[..4],"Scene objects",field.Kind,field.Min,field.Max,SceneKeyGate.None,"",s=>s.Objects?.FirstOrDefault(o=>o.Id==target) is { } o?field.Read(o):field.Read(new SceneObject()),(s,v)=>s.Objects is null?s:s with{Objects=s.Objects.Select(o=>o.Id==target?field.Write(o,v):o).ToArray()});
 }
}
