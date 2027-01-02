using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Native-space centimetres, Z up. Props use their recovered local mesh axes; lights emit along local +X.
sealed record SceneObject
{
 public string Id {get;init;}=Guid.NewGuid().ToString("D");public string Name {get;init;}="Point light";public string Kind {get;init;}="point";
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public string? Asset {get;init;}
 public bool Hidden {get;init;}public double Opacity {get;init;}=1;public double X {get;init;}public double Y {get;init;}public double Z {get;init;}public double Yaw {get;init;}public double Pitch {get;init;}public double Roll {get;init;}
 public double ScaleX {get;init;}=1;public double ScaleY {get;init;}=1;public double ScaleZ {get;init;}=1;
 public string Attachment {get;init;}="world";public int Player {get;init;}=-1;
 public double Red {get;init;}=1;public double Green {get;init;}=1;public double Blue {get;init;}=1;public double Temperature {get;init;}
 public double Intensity {get;init;}=4;public double RangeCm {get;init;}=1500;public double RadiusCm {get;init;}=5;public double WidthCm {get;init;}=100;public double HeightCm {get;init;}=100;
 public double InnerCone {get;init;}=20;public double OuterCone {get;init;}=40;public bool Shadows {get;init;}=true;
 // Screen props only (ScreenProps.cs); never written for lights and props, so their saved form is unchanged.
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public ScreenSettings? Screen {get;init;}
 // Spray groups ("paint") and image sprays ("decal") only (SprayPaint.cs).
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public PaintSettings? Paint {get;init;}
 // Actors only (SceneActors.cs): the agent, held weapon, aim, crouch and the authored shots and reloads.
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public ActorSettings? Actor {get;init;}
 [JsonIgnore] public bool IsLight=>Kind is "point" or "spot" or "rect";
 public override string ToString()=>(Hidden?"○ ":"● ")+Name;
}
sealed record SceneObjectPose(SceneObject Object,Matrix3D Transform)
{
 public Point3D Position=>Transform.Transform(new Point3D());
 public Vector3D Direction(Vector3D v){var n=Transform.Transform(v);if(n.LengthSquared>0)n.Normalize();return n;}
}
static class SceneObjects
{
 public const int MaxObjects=64,MaxLights=16;
 public static void Validate(IReadOnlyList<SceneObject>? list)
 {
  if(list is null)return;if(list.Any(x=>x is null))throw new InvalidDataException("Scene objects cannot be null.");if(list.Count>MaxObjects||list.Count(x=>x.IsLight)>MaxLights)throw new InvalidDataException("A scene supports 64 objects and 16 lights.");
  var ids=new HashSet<string>(StringComparer.Ordinal);
  foreach(var o in list)
  {
   if(o is null||!Guid.TryParseExact(o.Id,"D",out _)||!ids.Add(o.Id))throw new InvalidDataException("Scene objects need unique GUID ids.");
   if(string.IsNullOrWhiteSpace(o.Name)||o.Name.Length>80||o.Name.Any(char.IsControl))throw new InvalidDataException("Object names need 1–80 characters.");
   if(o.Kind is not ("point" or "spot" or "rect" or "prop" or "screen" or "paint" or "decal" or "actor"))throw new InvalidDataException("Unknown scene object kind.");
   if(o.Kind=="prop"&&!AssetId(o.Asset)||o.Kind!="prop"&&o.Asset is not null)throw new InvalidDataException("Choose a native prop from the catalog.");
   if((o.Kind=="screen")!=(o.Screen is not null))throw new InvalidDataException("Only screen objects carry screen settings.");o.Screen?.Validate();
   if(SprayPaint.IsPaint(o)!=(o.Paint is not null))throw new InvalidDataException("Only spray groups and image sprays carry paint.");o.Paint?.Validate(o.Kind);
   if(SprayPaint.IsPaint(o)&&o.Attachment!="world")throw new InvalidDataException("Paint stays on the map: it cannot be attached to a player.");
   if((o.Kind=="actor")!=(o.Actor is not null))throw new InvalidDataException("Only actors carry actor settings.");o.Actor?.Validate();
   if(o.Kind=="actor"&&o.Attachment!="world")throw new InvalidDataException("An actor stands on the map: it cannot be attached to a player.");
   if(o.Kind=="paint"&&(o.X,o.Y,o.Z,o.Yaw,o.Pitch,o.Roll,o.ScaleX,o.ScaleY,o.ScaleZ)!=(0,0,0,0,0,0,1,1,1))throw new InvalidDataException("A spray group's strokes are in map space; it has no transform.");
   if(o.Attachment is not ("world" or "root" or "head")||o.Player is < -1 or >63||o.Attachment!="world"&&o.Player<0)throw new InvalidDataException("Choose a recorded player for the attachment.");
   foreach(var f in ObjectKeyCatalog.Fields){var v=f.Read(o);if(v.Any(x=>!double.IsFinite(x)||x<f.Min||x>f.Max))throw new InvalidDataException($"{o.Name}: {f.Label} is out of range.");}
   if(o.Temperature!=0&&o.Temperature<1000)throw new InvalidDataException("Temperature must be 0 (colour) or 1000–40000 K.");
   if(o.InnerCone>o.OuterCone)throw new InvalidDataException("Inner cone must fit inside the outer cone.");
  }
 }
 internal static bool AssetId(string? id)=>id is {Length:>2 and <=512}&&!id.Any(char.IsControl)&&!id.Contains('\\')&&!id.Contains("..",StringComparison.Ordinal)&&!id.StartsWith('/')&&id.IndexOf(':') is var c&&c>0&&c==id.LastIndexOf(':')&&id[..c] is "vfx" or "weapon" or "native" or "map";
 public static SceneObject[] Copy(IEnumerable<SceneObject>? list)=>list?.Select(o=>o with{}).ToArray()??[];
 public static SceneObject Duplicate(SceneObject o)=>o with{Id=Guid.NewGuid().ToString("D"),Name=(o.Name.Length>73?o.Name[..73]:o.Name)+" copy"};
 public static Matrix3D Local(SceneObject o)
 {var m=Matrix3D.Identity;m.Scale(new(o.ScaleX,o.ScaleY,o.ScaleZ));m.Rotate(new Quaternion(new Vector3D(1,0,0),o.Roll));m.Rotate(new Quaternion(new Vector3D(0,1,0),-o.Pitch));m.Rotate(new Quaternion(new Vector3D(0,0,1),o.Yaw));m.Translate(new(o.X,o.Y,o.Z));return m;}
 // No history: gaps, death and missing roster entries hide the attachment. Head follows the recorded view yaw/pitch at the measured
 // eye offset (a head anchor, not a claim that this replay records animated Head bone transforms).
 public static SceneObjectPose? Evaluate(SceneObject o,long time,Func<int,long,PlayerSample?> sample,double eyeOffset=60)
 {
  if(o.Hidden||o.Opacity<=0.001)return null;var m=Local(o);if(o.Attachment=="world")return new(o,m);
  if(sample(o.Player,time) is not {Alive:true} p)return null;var a=Matrix3D.Identity;
  if(o.Attachment=="head")a.Rotate(new Quaternion(new Vector3D(0,1,0),-p.ViewPitchDeg));a.Rotate(new Quaternion(new Vector3D(0,0,1),-p.ViewYawDeg));
  a.Translate(new(p.NativeRootCm.X,p.NativeRootCm.Y,p.NativeRootCm.Z+(o.Attachment=="head"?eyeOffset-(p.Crouched?20:0):0)));m.Append(a);return new(o,m);
 }
 public static SceneObjectPose[] At(CompositionSettings s,long time)
 {
  if(s.Objects is not {Count:>0})return [];MatchData? match=null;
  PlayerSample? Sample(int p,long t){match??=MatchData.LoadBundled();return p>=0&&p<match.Players.Count?match.Sample(p,t):null;}
  var eye=s.Objects.Any(o=>o.Attachment=="head")?(match=MatchData.LoadBundled()).EyeOffsetCm:60;
  return [..s.Objects.Select(o=>Evaluate(o,time,Sample,eye)).OfType<SceneObjectPose>()];
 }
 public static (double R,double G,double B) Colour(SceneObject o)
 {
  if(o.Temperature==0)return(o.Red,o.Green,o.Blue);var t=o.Temperature/100;
  return (Math.Clamp(t<=66?255:329.698727446*Math.Pow(t-60,-.1332047592),0,255)/255,Math.Clamp(t<=66?99.4708025861*Math.Log(t)-161.1195681661:288.1221695283*Math.Pow(t-60,-.0755148492),0,255)/255,Math.Clamp(t>=66?255:t<=19?0:138.5177312231*Math.Log(t-10)-305.0447927307,0,255)/255);
 }
}
