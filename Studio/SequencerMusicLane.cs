using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
namespace ValorantMvm;

// The timeline's Music lane: the song's waveform, stretched where a speed ramp changes how much replay passes per second, with a tick on every
// hit. Drag it to move the song; keys, the work area and other dragged things catch on the hits.
sealed partial class SequencerTimeline
{
 internal const double MusicHeight=40;internal event Action<long>? MusicMoved;internal Func<long,ContextMenu?>? MusicMenu {get;set;}
 CineMusic? music;MusicFile? musicFile;MovieTime musicClock=new(null,null);long? musicShown;string? musicProblem;(long[] At,CineMusic Of,MovieTime Clock)? musicHits;
 internal bool MusicLaneShown=>music is not null;internal CineMusic? MusicForChecks=>music;
 // `file` is null while the song is being read, or when it cannot be.
 internal void SetMusic(CineMusic? value,MusicFile? file,MovieTime clock,string? problem=null)
 {
  var lane=music is null!=(value is null);music=value;musicFile=file;musicClock=clock;musicProblem=problem;musicShown=null;musicHits=null;if(lane)InvalidateMeasure();InvalidateVisual();
 }
 CineMusic ShownMusic=>musicShown is { } at?music! with{StartMs=at}:music!;
 // Replay times of the hits, up to a sensible number of them.
 long[] MusicHits
 {
  get
  {
   if(music is null||musicFile is not { } file)return[];var m=ShownMusic;if(musicHits is { } known&&known.Of==m&&ReferenceEquals(known.Clock,musicClock))return known.At;
   var zero=musicClock.Seconds(m.StartMs)-m.SongSeconds;var last=musicClock.Seconds(Max);var at=new List<long>();double from=m.StartMs;foreach(var hit in file.Hits){if(hit<m.SongSeconds)continue;if(zero+hit>=last)break;from=musicClock.ReplayMs(zero+hit,from,Max);at.Add((long)Math.Round(from));}
   musicHits=([..at],m,musicClock);return musicHits.Value.At;
  }
 }
 void DrawMusic(DrawingContext dc,Row row,double w)
 {
  var m=ShownMusic;var from=Math.Max(HeaderWidth,X(m.StartMs));var mid=row.Top+row.Height/2;if(from>w)return;var moving=musicShown is not null;
  if(musicFile is not { } file){Mid(dc,T(musicProblem??"Reading the song…",11,musicProblem is null?Label:B(0xFFE0A0A0),false,Math.Max(20,w-from-12)),from+6,mid);return;}
  var end=w;var half=row.Height/2-4;var shape=new StreamGeometry();var up=new List<Point>();double Song(double x)=>musicClock.Song(m,Ms(x));
  for(var x=Math.Floor(from);x<=w;x+=2){var a=Song(Math.Max(x,from));if(a>=file.Seconds){end=x;break;}var b=Math.Max(a+.01,Song(x+2));up.Add(new(x,Math.Max(.5,file.Peak(a,b)*half*(.35+.65*m.Volume))));}
  dc.DrawRoundedRectangle(B(moving?0x505F8FD8u:0x305F8FD8u),null,new Rect(from,row.Top+2,Math.Max(2,end-from),row.Height-4),2,2);
  if(up.Count>1)
  {
   using(var g=shape.Open()){g.BeginFigure(new(up[0].X,mid-up[0].Y),true,true);for(var i=1;i<up.Count;i++)g.LineTo(new(up[i].X,mid-up[i].Y),false,false);for(var i=up.Count-1;i>=0;i--)g.LineTo(new(up[i].X,mid+up[i].Y),false,false);}
   shape.Freeze();dc.DrawGeometry(B(moving?0xFFA9C8FFu:0xFF7FA6E6u),null,shape);
  }
  // Hits are drawn once they are far enough apart to aim at.
  var hits=MusicHits;int first=Array.BinarySearch(hits,(long)ViewStart),stop=Array.BinarySearch(hits,(long)ViewEnd);if(first<0)first=~first;if(stop<0)stop=~stop;if(stop-first>0&&(stop-first)*7<Width2)for(var i=first;i<stop;i++)dc.DrawRectangle(B(0xFFE8F0FF),null,new Rect(Math.Round(X(hits[i])),row.Top+2,1,5));
  dc.DrawRectangle(B(0xFFD6E4FF),null,new Rect(Math.Round(from),row.Top+2,1.5,row.Height-4));if(from>HeaderWidth-1&&X(m.StartMs)>=HeaderWidth){var name=T(musicFile.Source is { } s?System.IO.Path.GetFileNameWithoutExtension(s):"",10,B(0xFFF2F6FF),false,Math.Max(10,Math.Min(260,end-from-8)));dc.DrawText(name,new(from+5,row.Top+3));}
 }
 void DrawMusicHeader(DrawingContext dc,Row row){var mid=row.Top+row.Height/2;Mid(dc,Icon("\uEC4F",11,Label),10,mid);Mid(dc,T("Music",12,Text),30,mid);}
 string[]? DescribeMusic(Point p)
 {
  if(music is null)return null;var name=music.Name;if(musicProblem is not null)return [name,musicProblem,"Right-click to choose another file"];if(p.X<HeaderWidth)return ["Music",name,"In every movie render; edit it under Overlays › Music"];
  var at=musicClock.Song(music,Ms(p.X));if(at<0||p.X<X(music.StartMs))return ["Music",$"Starts at {TimelineInk.Clock(music.StartMs)}"];return [name,musicFile is { } f&&at>=f.Seconds?"The song is over here":$"{TimelineInk.Clock((long)Math.Round(at*1000))} into the song","Drag sideways to move it · left Alt turns snapping off"];
 }
 bool MusicDown(Point p,int clicks)
 {
  if(RowAt(p.Y) is not {Kind:Lane.Music}||p.X<HeaderWidth||musicFile is null||clicks!=1||p.X<X(music!.StartMs)-4||musicClock.Song(music,Ms(p.X))>musicFile.Seconds)return false;
  ClearKeySelection();ClearSceneSelection();downAt=p;gesture=Gesture.PendingMusic;if(PointerForChecks is null)CaptureMouse();return true;
 }
 // The song's own hits do not hold it back while it moves: only its start snaps.
 void DragMusic(Point p)
 {
  if(gesture==Gesture.PendingMusic){if(Math.Abs(p.X-downAt.X)<=ClickSlop)return;gesture=Gesture.DragMusic;BeginCancellable();Cursor=Cursors.SizeWE;}
  musicShown=DragTime(X(music!.StartMs)+p.X-downAt.X);hover=null;InvalidateVisual();RenderOverlay();
 }
 internal void DragMusicForChecks(double fromX,double toX){var y=Rows().First(r=>r.Kind==Lane.Music).Top+12;var saved=PointerForChecks;PointerForChecks=()=>new(fromX,y);try{LeftDown(new(fromX,y),1);PointerForChecks=()=>new(toX,y);DragMusic(new(toX,y));LeftUp(new(toX,y));}finally{PointerForChecks=saved;}}
 internal long[] MusicHitsForChecks=>MusicHits;
}
