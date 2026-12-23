using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ValorantMvm;

// Kill feed timing and drawing, captions, fades and gun outlines. No replay, renderer or Studio window.
static class TitlesVerification
{
 public static IReadOnlyList<string> Run()
 {
  var checks=new List<string>();void Require(bool okay,string name){if(!okay)throw new InvalidOperationException(name);checks.Add(name);}
  static FeedKill Kill(long ms,int killer,string? gun="AK",bool headshot=false,bool wall=false)=>new(ms,killer,"Sova",0xFFE05A5A,"Reyna",0xFF3CB8B0,gun,"Vandal",headshot,wall);
  var kills=new[]{Kill(1000,0),Kill(2000,1),Kill(2500,0),Kill(20000,0)};long F=FrameTitles.FeedMs;
  Require(FrameTitles.RowsAt(kills,999).Length==0&&FrameTitles.RowsAt(kills,1000).Length==1&&FrameTitles.RowsAt(kills,2500).Select(r=>r.Kill.TimeMs).SequenceEqual([1000L,2000,2500]),"A kill appears at its recorded time, newest last");
  Require(FrameTitles.RowsAt(kills,1000+F-1).Length==3&&FrameTitles.RowsAt(kills,1000+F).Length==2&&FrameTitles.RowsAt(kills,15000).Length==0,"A row leaves after its time");
  Require(FrameTitles.RowsAt(kills,3000,0).Select(r=>r.Kill.TimeMs).SequenceEqual([1000L,2500])&&FrameTitles.RowsAt(kills,3000,1).Length==1,"The feed can show one player's kills only");
  Require(FrameTitles.RowsAt(kills,3000).Select(r=>r.Top).SequenceEqual([0d,1,2]),"Rows stack without gaps");
  double worst=0,last=1;for(var ms=1000+F-1000;ms<1000+F;ms+=4){var top=FrameTitles.RowsAt(kills,ms).First(r=>r.Kill.TimeMs==2000).Top;worst=Math.Max(worst,last-top);if(top>last+1e-9)worst=99;last=top;}Require(last<.01&&worst<.05,"The rows below slide up while the oldest one leaves");
  var many=Enumerable.Range(0,12).Select(i=>Kill(i*100,i)).ToArray();Require(FrameTitles.RowsAt(many,1200).Length==FrameTitles.MaxRows&&FrameTitles.RowsAt(many,1200)[^1].Kill.TimeMs==1100,"At most six rows show, the newest ones");
  Require(FrameTitles.RowsAt(kills,1000)[0].Alpha is >0 and <.3&&FrameTitles.RowsAt(kills,1500)[0].Alpha==1,"A row fades in quickly");

  // A made-up gun: a long barrel to +X with a grip below its rear end.
  static (float[],int[]) Box(float x0,float x1,float z0,float z1){float[] V(float x,float z)=>[x,0,z,0,0,0,0,0,0,0,0,0];return([..V(x0,z0),..V(x1,z0),..V(x1,z1),..V(x0,z1)],[0,1,2,0,2,3]);}
  var outline=GunSilhouette.Build([Box(0,80,0,10),Box(5,20,-25,0)])!;byte Alpha(int x,int y){var p=new byte[4];outline.CopyPixels(new Int32Rect(x,y,1,1),p,4,0);return p[3];}
  Require(outline.PixelWidth==384&&Math.Abs(outline.PixelHeight-384*35d/80)<4&&Alpha(380,20)==255&&Alpha(300,140)==0&&Alpha(60,140)==255&&Alpha(60,20)==255&&Alpha(200,20)==255,"A gun outline is upright with its muzzle to the right, and shared edges leave no seam");
  Require(GunSilhouette.Build([])is null,"No mesh gives no outline");

  var titles=new FrameTitles(code=>code=="AK"?outline:null);var on=new CineTitles{KillFeed=true};var rows=FrameTitles.RowsAt([Kill(1000,0,headshot:true),Kill(1100,1,null,wall:true)],2000);
  var wide=titles.Picture(1920,1080,on,rows,0)!;Require(wide.X+wide.Width is >1880 and <=1896&&wide.Y is >24 and <=32&&wide.Height is >70 and <90&&wide.Width is >180 and <420,"The feed sits in the top right corner of a 1080p frame");
  Require(ReferenceEquals(wide,titles.Picture(1920,1080,on,rows,0)),"An unchanged feed is not drawn again");
  var big=titles.Picture(3840,2160,on,rows,0)!;Require(Math.Abs(big.Width-wide.Width*2)<12&&Math.Abs(big.Height-wide.Height*2)<12,"A 4K frame gets the same layout at twice the size");
  var tall=titles.Picture(1080,1920,on,rows,0)!;Require(Math.Abs(tall.Width-wide.Width)<4&&tall.X>0&&tall.X+tall.Width<=1080,"A vertical frame keeps a readable feed inside the picture");
  Require(titles.Picture(1920,1080,on,[],0) is null&&titles.Picture(1920,1080,CineTitles.None,rows,0) is null,"Nothing is drawn without kills or with the feed off");
  var place=Enumerable.Range(0,CineTitles.Places.Length).Select(i=>titles.Picture(1920,1080,new(){Caption="Round four",CaptionPlace=i},[],0)!).ToArray();
  Require(place[0].X<90&&place[0].Y>900&&Math.Abs(place[1].X+place[1].Width/2-960)<4&&Math.Abs(place[2].Y+place[2].Height/2-540)<14&&place[3].X<90&&place[3].Y<110&&place[4].Y<110,"A caption goes where it is told");
  var wordy=titles.Picture(1280,720,new(){Caption=new string('W',CineTitles.MaxCaption),CaptionSize=3,CaptionPlace=1},[],0)!;Require(wordy.X>=20&&wordy.X+wordy.Width<=1260,"A long caption shrinks to fit the frame");

  // Laid over a frame: 8-bit, 16-bit and scene-linear agree.
  var frame=new byte[64*36*4];Array.Fill(frame,(byte)80);var sprite=new byte[]{128,128,128,128,0,0,0,0,200,200,200,255,0,0,0,255};CrosshairRaster.Blend(frame,64,36,sprite,63,35,2,2);Require(frame[^4]==(byte)(128+(80*127+127)/255)&&frame[^8]==80,"A picture that leaves the frame is clipped");
  var deep=DeepFrame.Display([..Enumerable.Repeat((ushort)(80*257),64*36*4)],64,36);DeepOverlays.Blend(deep,sprite,63,35,2,2);Require(Math.Abs(deep.Rgba16![^4]/257d-frame[^4])<1,"A 16-bit frame gets the same picture");
  FrameTitles.Fade(frame,.5);Require(frame[0]==40&&frame[3]==80,"A fade darkens colour and leaves coverage alone");var linear=DeepFrame.SceneLinear([1f,1,1,1],1,1);FrameTitles.Fade(linear,.5);Require(Math.Abs(linear.Linear![0]-.214)<.001&&linear.Linear[3]==1,"A scene-linear fade follows the same curve");

  var fades=new CineTitles{FadeIn=1,FadeOut=.5};Require(fades.Light(0,121,60)==0&&fades.Light(30,121,60)==.5&&fades.Light(60,121,60)==1&&fades.Light(90,121,60)==1&&fades.Light(105,121,60)==.5&&fades.Light(120,121,60)==0,"Fades run from black to black over their seconds");
  Require(Math.Abs(fades.Light(20,31,60)-1)<1e-9&&fades.Light(30,31,60)==0&&CineTitles.None.Light(0,100,60)==1&&fades.Light(0,1,60)==1,"Fades longer than the clip are shortened together, and one frame never fades");
  Require(CineTitles.CleanCaption("  a\tb\r\n ")=="ab"&&CineTitles.CleanCaption(new string('x',500)).Length==CineTitles.MaxCaption,"Captions are one line of bounded length");
  foreach(var bad in new CineTitles[]{new(){KillFeedSize=9},new(){CaptionPlace=7},new(){FadeIn=-1},new(){Caption="a\nb"},new(){CaptionSize=double.NaN}}){var refused=false;try{bad.Validate();}catch(InvalidDataException){refused=true;}Require(refused,"Out-of-range titles are refused");}

  var folder=Path.Combine(Path.GetTempPath(),"vd-fade-check-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
  try
  {
   var tone=Path.Combine(folder,"tone.wav");using(var file=File.Create(tone))using(var w=new BinaryWriter(file)){const int Frames=96_000;w.Write("RIFF"u8);w.Write(36+Frames*4);w.Write("WAVEfmt "u8);w.Write(16);w.Write((short)1);w.Write((short)2);w.Write(48_000);w.Write(48_000*4);w.Write((short)4);w.Write((short)16);w.Write("data"u8);w.Write(Frames*4);for(var i=0;i<Frames*2;i++)w.Write((short)16_000);}
   var faded=Path.Combine(folder,"faded.wav");MovieSound.Render(tone,1,.5,faded,96_000);using var heard=ReplayAudioWave.Open(faded);double At(long f)=>heard.Sample(f).Left;var full=16_000/32768d;
   Require(At(0)==0&&Math.Abs(At(24_000)-full/2)<.01&&Math.Abs(At(60_000)-full)<.001&&Math.Abs(At(95_999))<.001,"The sound fades in and out with the picture");
  }
  finally{Directory.Delete(folder,true);}
  var old=System.Text.Json.Nodes.JsonNode.Parse(CineProjectStore.Serialize(CineProject.CreateNew("Old",new string('a',64),@"C:\demo.vrf")))!;old["Music"]=new System.Text.Json.Nodes.JsonObject{["FilePath"]=@"C:\song.mp3",["Volume"]=.8};var opened=System.Text.Json.JsonSerializer.Deserialize<CineProject>(old.ToJsonString(),CineProjectStore.Options)!;
  Require(opened.Name=="Old"&&!System.Text.Encoding.UTF8.GetString(CineProjectStore.Serialize(opened)).Contains("song.mp3",StringComparison.Ordinal),"A project saved with a song still opens, without the song");
  var project=CineProject.CreateNew("Titles",new string('a',64),@"C:\demo.vrf");Require(!System.Text.Encoding.UTF8.GetString(CineProjectStore.Serialize(project)).Contains("\"Titles\":{",StringComparison.Ordinal),"A project without titles stores nothing about them");project.Titles=new(){KillFeed=true,Caption="Ace",FadeOut=1.5};Require(project.Copy().Titles==project.Titles,"Titles survive saving and opening");

  CineTitles held=CineTitles.None;var notes=new List<string>();var panel=new TitlesPanel(()=>held,(v,note,_)=>{held=v;notes.Add(note);},_=>{});TimelineVerification.Lay(panel,300);var feed=Props.Logical(panel).OfType<System.Windows.Controls.CheckBox>().First(c=>c.Name=="KillFeedToggle");feed.IsChecked=true;panel.Sync();panel.TypeForChecks("  Match point ");panel.Sync();
  Require(held is {KillFeed:true,Caption:"Match point"}&&notes.Count==2,"The panel turns the feed on and sets the caption");
  return checks;
 }
}
