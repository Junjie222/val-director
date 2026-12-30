using System.Windows.Media.Media3D;

namespace ValorantMvm;

// What the live picture's motion blur needs: where the camera and the players were one step earlier, and how much of that step the shutter sees.
// The shutter is open for the same real time whatever the frame rate, a sixtieth of a second at strength 1. The camera and the replay time move on
// their own beat, so each keeps its last step for a moment; a picture drawn twice keeps its blur, and one that stands still has none.
sealed class LiveMotion
{
 // Moved: how far each player went in the same Seconds as the camera.
 internal sealed record Step(CameraPose From,CameraPose To,double Seconds,IReadOnlyList<(Point3D Root,Vector3D Moved)> Players);
 const double StillMs=70,LongestMs=200,CutCm=300;const long CutReplayMs=1000;internal const int MaxPlayers=12;
 // One value that changes now and then: the change before the last picture and the real time it took.
 sealed class Beat<T> where T:class
 {
  internal T? Now,Before;internal double Seconds;double arrived,seen;
  internal bool Moves(double clock)=>Before is not null&&clock-arrived<StillMs;
  internal void Set(T value,bool same,bool cut,double clock)
  {
   if(Now is not null&&same){seen=clock;return;}
   // After a pause the movement began when the old picture was last seen, not when it came up.
   var elapsed=clock-(seen-arrived<StillMs?arrived:seen);Before=Now is not null&&!cut&&elapsed is >0 and <=LongestMs?Now:null;Seconds=elapsed/1000;Now=value;arrived=seen=clock;
  }
  internal void Clear()=>Now=Before=null;
 }
 readonly Beat<CameraPose> camera=new();readonly Beat<IReadOnlyDictionary<int,Point3D>> players=new();long replayMs;
 internal void Reset(){camera.Clear();players.Clear();}
 // null = nothing to blur: the first picture, a still one, a cut or a jump along the timeline.
 internal Step? Next(CameraPose now,long timeMs,double clockMs,IReadOnlyDictionary<int,Point3D> roots)
 {
  var jump=Math.Abs(timeMs-replayMs)>CutReplayMs||camera.Now is { } from&&new Vector3D(now.X-from.X,now.Y-from.Y,now.Z-from.Z).Length>CutCm;
  players.Set(roots,players.Now is not null&&timeMs==replayMs,jump,clockMs);camera.Set(now,camera.Now==now&&!jump,jump,clockMs);replayMs=timeMs;
  var turned=camera.Moves(clockMs);var walked=players.Moves(clockMs);if(!turned&&!walked)return null;
  var seconds=turned?camera.Seconds:players.Seconds;var scale=walked?seconds/players.Seconds:0;
  var moved=walked?players.Now!.Where(p=>players.Before!.TryGetValue(p.Key,out var old)&&(p.Value-old).Length<=CutCm).Select(p=>(p.Value,(p.Value-players.Before![p.Key])*scale)).Where(p=>p.Item2.Length>.01).Take(MaxPlayers).ToArray():[];
  if(!turned&&moved.Length==0)return null;return new(turned?camera.Before!:now,now,seconds,moved);
 }
 internal static double Share(double strength,double seconds)=>strength/(60*Math.Max(seconds,.001));
 // The farthest one side of the blur reaches, in pixels.
 internal static double Reach(int height)=>Math.Min(64,Math.Max(18,.045*height));
 // How far the shown surface `distance` cm ahead moved on the screen during the step, in pixels (y up). The shader does the same per pixel.
 internal static (double X,double Y) Moved(Step s,double u,double v,double distance,int width,int height)
 {
  var (f,r,up)=Axes(s.To);var (f0,r0,up0)=Axes(s.From);var tan=Math.Tan(s.To.Fov*Math.PI/360);var tanV=tan*height/width;
  var p=(f+r*((u*2-1)*tan)+up*((v*2-1)*tanV))*distance+new Vector3D(s.To.X-s.From.X,s.To.Y-s.From.Y,s.To.Z-s.From.Z);
  var z=Vector3D.DotProduct(p,f0);if(z<=1)return(0,0);return((u-(Vector3D.DotProduct(p,r0)/(z*tan)*.5+.5))*width,(v-(Vector3D.DotProduct(p,up0)/(z*tanV)*.5+.5))*height);
 }
 internal static (Vector3D Forward,Vector3D Right,Vector3D Up) Axes(CameraPose c){var b=NativeStage.CameraBasis(c);var r=Vector3D.CrossProduct(b.Forward,b.Up);r.Normalize();return(b.Forward,r,b.Up);}
}
