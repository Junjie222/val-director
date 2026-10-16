using System.Text.Json;
using System.Text.Json.Serialization;
namespace ValorantMvm;
public sealed class CameraKey
{
 [JsonRequired] public string Id {get;set;}="";
 [JsonRequired] public long TimeMs {get;set;}
 [JsonRequired] public double X {get;set;}
 [JsonRequired] public double Y {get;set;}
 [JsonRequired] public double Z {get;set;}
 [JsonRequired] public double Yaw {get;set;}
 [JsonRequired] public double Pitch {get;set;}
 [JsonRequired] public double Roll {get;set;}
 [JsonRequired] public double Fov {get;set;}=90;
 [JsonRequired] public bool Cut {get;set;}
 [JsonIgnore] public string TimeLabel=>$"{TimeMs/1000d:0.000} s";
 [JsonIgnore] public string Transition=>Cut?"Cut into key":"Continuous into key";
 [JsonIgnore] public string PoseLabel=>$"{X:0.##}, {Y:0.##}, {Z:0.##}";
}
public enum CameraInterpolation { Linear=0,EaseInOut=1 }
public sealed class CameraShot
{
 [JsonRequired] public string Id {get;set;}="";
 [JsonRequired] public string Name {get;set;}="";
 [JsonRequired] public string DemoId {get;set;}="";
 [JsonRequired] public List<CameraKey> Keys {get;set;}=[];
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
 [JsonConverter(typeof(JsonStringEnumConverter<CameraInterpolation>))]
 public CameraInterpolation Interpolation {get;set;}=CameraInterpolation.Linear;
}
public sealed class CameraAuthoring
{
 [JsonRequired] public List<CameraShot> Shots {get;set;}=[];
 public string? SelectedShotId {get;set;}
 public CameraAuthoring Copy()=>JsonSerializer.Deserialize<CameraAuthoring>(JsonSerializer.Serialize(this))!;
}
public sealed record CameraPose(double X,double Y,double Z,double Yaw,double Pitch,double Roll,double Fov);
public static class CameraMath
{
 public static CameraShot CreateShot(DemoEntry demo,string name)
 {
  if(demo.Metadata.DurationMs<1)throw new InvalidDataException("Replay needs a positive duration to author a shot.");
  return new(){Id=Guid.NewGuid().ToString("D"),Name=name,DemoId=demo.Id,Keys=[new(){Id=Guid.NewGuid().ToString("D"),TimeMs=0},new(){Id=Guid.NewGuid().ToString("D"),TimeMs=Math.Min(5000,demo.Metadata.DurationMs)}]};
 }
 public static void Validate(CameraAuthoring state,IReadOnlyList<DemoEntry> demos)
 {
  if(state is null||state.Shots is null||state.Shots.Count>1000)throw new InvalidDataException("Invalid camera shot collection.");
  var ids=new HashSet<string>();var keyIds=new HashSet<string>();
  foreach(var shot in state.Shots)
  {
   if(shot is null||!Guid.TryParse(shot.Id,out _)||!ids.Add(shot.Id)||string.IsNullOrWhiteSpace(shot.Name)||shot.Name.Length>128||shot.Keys is null||shot.Keys.Count<2||shot.Keys.Count>10000||!Enum.IsDefined(shot.Interpolation))throw new InvalidDataException("Each shot needs a unique ID, name, supported interpolation and at least two keys.");
   var demo=demos.FirstOrDefault(d=>d.Id==shot.DemoId)??throw new InvalidDataException("Shot replay is absent from this project.");
   long previous=-1;
   foreach(var key in shot.Keys)
   {
    if(key is null||!Guid.TryParse(key.Id,out _)||!keyIds.Add(key.Id)||key.TimeMs<0||key.TimeMs>86_400_000||key.TimeMs>demo.Metadata.DurationMs||key.TimeMs<=previous)throw new InvalidDataException("Key times must be unique, increasing and within replay duration (maximum 24 hours).");
    if(previous<0&&key.Cut)throw new InvalidDataException("The first key cannot cut from an absent key.");
    ValidatePose(Pose(key));
    previous=key.TimeMs;
   }
  }
  if(state.SelectedShotId is not null&&!ids.Contains(state.SelectedShotId))throw new InvalidDataException("Selected shot is absent.");
 }
 static bool FiniteBounded(double value,double maximum)=>double.IsFinite(value)&&Math.Abs(value)<=maximum;
 public static void ValidatePose(CameraPose pose)
 {
  if(!FiniteBounded(pose.X,1_000_000)||!FiniteBounded(pose.Y,1_000_000)||!FiniteBounded(pose.Z,1_000_000))throw new InvalidDataException("Position must be finite and within +/- 1,000,000 manual units.");
  if(!FiniteBounded(pose.Yaw,180)||!FiniteBounded(pose.Roll,180)||!FiniteBounded(pose.Pitch,90))throw new InvalidDataException("Yaw/roll must be within +/-180 degrees; pitch within +/-90.");
  if(!double.IsFinite(pose.Fov)||pose.Fov<=0||pose.Fov>=180)throw new InvalidDataException("FOV must be finite and strictly between 0 and 180 degrees.");
 }
 public static CameraShot CopyShot(CameraShot shot)=>JsonSerializer.Deserialize<CameraShot>(JsonSerializer.Serialize(shot))!;
 static CameraPose Pose(CameraKey key)=>new(key.X,key.Y,key.Z,key.Yaw,key.Pitch,key.Roll,key.Fov);
 public static double Wrap(double angle)=>((angle+180)%360+360)%360-180;
 public static CameraPose Sample(CameraShot shot,long timeMs)
 {
  if(timeMs<0||timeMs>86_400_000)throw new InvalidDataException("Local sample time must be between 0 and 24 hours.");
  if(shot.Keys.Count<2)throw new InvalidDataException("A shot needs two keys.");
  if(!Enum.IsDefined(shot.Interpolation))throw new InvalidDataException("Camera interpolation mode is unsupported.");
  if(timeMs<=shot.Keys[0].TimeMs)return Pose(shot.Keys[0]);
  for(var i=1;i<shot.Keys.Count;i++)
  {
   var b=shot.Keys[i];var a=shot.Keys[i-1];
   if(timeMs==b.TimeMs)return Pose(b);
   if(timeMs<b.TimeMs)
   {
    if(b.Cut)return Pose(a);
    var weight=(double)(timeMs-a.TimeMs)/(b.TimeMs-a.TimeMs);
    if(shot.Interpolation==CameraInterpolation.EaseInOut)weight=weight*weight*(3-2*weight);
    double Linear(double start,double end)=>start+(end-start)*weight;
    double Angle(double start,double end)=>Wrap(start+Wrap(end-start)*weight);
    return new(Linear(a.X,b.X),Linear(a.Y,b.Y),Linear(a.Z,b.Z),Angle(a.Yaw,b.Yaw),Linear(a.Pitch,b.Pitch),Angle(a.Roll,b.Roll),Linear(a.Fov,b.Fov));
   }
  }
  return Pose(shot.Keys[^1]);
 }
}
