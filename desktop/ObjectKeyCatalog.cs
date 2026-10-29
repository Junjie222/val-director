namespace ValorantMvm;
sealed record ObjectKeyField(string Id,string Label,double Min,double Max,SceneKeyKind Kind,Func<SceneObject,double[]> Read,Func<SceneObject,double[],SceneObject> Write);
static class ObjectKeyCatalog
{
 static ObjectKeyField F(string id,string label,double min,double max,Func<SceneObject,double> get,Func<SceneObject,double,SceneObject> set,SceneKeyKind kind=SceneKeyKind.Float)=>new(id,label,min,max,kind,o=>[get(o)],(o,v)=>set(o,v[0]));
 internal static readonly ObjectKeyField[] Fields=[
  F("x","Position X",-1000000,1000000,o=>o.X,(o,v)=>o with{X=v}),F("y","Position Y",-1000000,1000000,o=>o.Y,(o,v)=>o with{Y=v}),F("z","Position Z",-1000000,1000000,o=>o.Z,(o,v)=>o with{Z=v}),
  F("yaw","Yaw",-180,180,o=>o.Yaw,(o,v)=>o with{Yaw=v},SceneKeyKind.Angle),F("pitch","Pitch",-180,180,o=>o.Pitch,(o,v)=>o with{Pitch=v},SceneKeyKind.Angle),F("roll","Roll",-180,180,o=>o.Roll,(o,v)=>o with{Roll=v},SceneKeyKind.Angle),
  F("sx","Scale X",.01,100,o=>o.ScaleX,(o,v)=>o with{ScaleX=v}),F("sy","Scale Y",.01,100,o=>o.ScaleY,(o,v)=>o with{ScaleY=v}),F("sz","Scale Z",.01,100,o=>o.ScaleZ,(o,v)=>o with{ScaleZ=v}),
  new("colour","Colour",0,1,SceneKeyKind.Colour,o=>[o.Red,o.Green,o.Blue],(o,v)=>o with{Red=v[0],Green=v[1],Blue=v[2]}),
  F("temperature","Temperature",0,40000,o=>o.Temperature,(o,v)=>o with{Temperature=v}),F("intensity","Intensity",0,1000,o=>o.Intensity,(o,v)=>o with{Intensity=v}),
  F("range","Range",10,100000,o=>o.RangeCm,(o,v)=>o with{RangeCm=v}),F("radius","Source radius",0,1000,o=>o.RadiusCm,(o,v)=>o with{RadiusCm=v}),
  F("width","Width",1,10000,o=>o.WidthCm,(o,v)=>o with{WidthCm=v}),F("height","Height",1,10000,o=>o.HeightCm,(o,v)=>o with{HeightCm=v}),
  F("inner","Inner cone",0,89,o=>o.InnerCone,(o,v)=>o with{InnerCone=v}),F("outer","Outer cone",.1,89,o=>o.OuterCone,(o,v)=>o with{OuterCone=v})];
 public static string Id(string objectId,string field)=>"object."+objectId+"."+field;
 public static string? Target(string id){var p=id.Split('.');return p.Length==3&&p[0]=="object"&&Guid.TryParseExact(p[1],"D",out _)?p[1]:null;}
 public static SceneKeyChannel? Find(string id)
 {
  if(Target(id) is not { } target)return null;var field=Fields.FirstOrDefault(f=>f.Id==id.Split('.')[2]);if(field is null)return null;
  return new(id,field.Label+" · "+target[..4],"Scene objects",field.Kind,field.Min,field.Max,SceneKeyGate.None,"",s=>s.Objects?.FirstOrDefault(o=>o.Id==target) is { } o?field.Read(o):field.Read(new SceneObject()),(s,v)=>s.Objects is null?s:s with{Objects=s.Objects.Select(o=>o.Id==target?field.Write(o,v):o).ToArray()});
 }
}
