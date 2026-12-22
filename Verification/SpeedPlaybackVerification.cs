using System.IO;
using System.Windows;
using System.Windows.Input;
namespace ValorantMvm;

// CPU-only checks of speed ramps and frozen moments outside the renderer: the playback clock against the render's frame plan, the
// ramp-following sound, the edits behind the timeline's Speed lane, and the lane itself through its mouse path.
static class SpeedPlaybackVerification
{
 public static IReadOnlyList<string> Run()
 {
  var checks=new List<string>();void Require(bool okay,string name){if(!okay)throw new InvalidOperationException(name);checks.Add(name);}
  bool Refused(Action a){try{a();return false;}catch(InvalidDataException){return true;}}
  Clock(Require);Sound(Require);Edits(Require,Refused);Lane(Require);return checks;
 }
 static void Clock(Action<bool,string> Require)
 {
  const long K=500_000;var rate=VideoFrameRate.Parse("60");var frame=1000d/60;
  var flat=new MovieClock(null,null,K);for(var i=0;i<600;i++)flat.Advance(frame);Require(Math.Abs(flat.Current.ReplayMs-(K+10_000))<1e-6,"Without a ramp the clock is real time");
  foreach(var recipe in new[]{0,1,2})
  {
   var curve=TimeCurve.Ramp(null,K,recipe);var plan=TimeCurve.FrameTimes(curve,rate,K-1500,K+2000);var clock=new MovieClock(curve,null,K-1500);double worst=0;
   foreach(var t in plan){worst=Math.Max(worst,Math.Abs(clock.Current.ReplayMs-t));clock.Advance(frame);}
   Require(worst<4,$"{TimeCurve.Recipes[recipe]}: playback stays within 4 ms of the render's frame plan (worst {worst:0.0} ms)");
  }
  var snap=TimeCurve.Ramp(null,K,0);var whole=new MovieClock(snap,null,K-1000);whole.Advance(3000);var parts=new MovieClock(snap,null,K-1000);for(var i=0;i<3000;i++)parts.Advance(1);
  Require(Math.Abs(whole.Current.ReplayMs-parts.Current.ReplayMs)<1.5,"The clock does not depend on how often it is stepped");
  FreezePoint[] held=[new(K,2,90),new(K+500,1,0)];var f=new MovieClock(null,held,K-100);var stop=f.Advance(100);Require(stop.TimeMs==K&&stop.Freeze is null,"The clock reaches a frozen moment on time");
  stop=f.Advance(500);Require(stop.TimeMs==K&&stop.Freeze==held[0]&&Math.Abs(stop.Hold-.25)<1e-9,"A frozen moment stands still and reports its progress");
  stop=f.Advance(1600);Require(stop.Freeze is null&&stop.TimeMs==K+100,"After the hold the replay goes on from the same moment");
  stop=f.Advance(5000);Require(stop.TimeMs==K+100+4000,"One long step passes the second hold for exactly its length");
  Require(new MovieClock(null,held,K+1).Advance(499.5).Freeze==held[1],"A run that starts after a frozen moment does not go back to it");
  Require(new MovieClock(null,held,K).Advance(10).Freeze==held[0],"A run that starts on a frozen moment holds it, as a render does");
  var both=FrozenMoment.Build(TimeCurve.FrameTimes(snap,rate,K-900,K+1100),held,rate,K-900,K+1100);var movie=new MovieClock(snap,held,K-900);double far=0;foreach(var t in both.Times){far=Math.Max(far,Math.Abs(movie.Current.ReplayMs-t));movie.Advance(frame);}
  Require(far<40,$"A ramp with frozen moments stays within two frames of the render's plan (worst {far:0.0} ms)");
 }
 static void Sound(Action<bool,string> Require)
 {
  var root=Path.Combine(Path.GetTempPath(),"speed-sound-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
  try
  {
   void Tone(string path,double hz,int seconds)
   {
    using var w=new BinaryWriter(File.Create(path));var n=48_000*seconds;w.Write("RIFF"u8);w.Write(36+n*2);w.Write("WAVEfmt "u8);w.Write(16);w.Write((short)1);w.Write((short)1);w.Write(48_000);w.Write(96_000);w.Write((short)2);w.Write((short)16);w.Write("data"u8);w.Write(n*2);
    for(var i=0;i<n;i++)w.Write((short)(16000*Math.Sin(2*Math.PI*hz*i/48_000)));
   }
   (double Hz,double Loud) Measure(ReplayAudioWave wave,double from,double to){var a=(long)(from*48_000);var b=(long)(to*48_000);var cross=0;var last=wave.Sample(a).Left;double sum=0;for(var i=a+1;i<b;i++){var s=wave.Sample(i).Left;if(last<0&&s>=0)cross++;last=s;sum+=s*s;}return(cross/(to-from),Math.Sqrt(sum/(b-a)));}
   var tone=Path.Combine(root,"tone.wav");Tone(tone,400,4);var quiet=Path.Combine(root,"quiet.wav");Tone(quiet,1000,4);
   var same=AudioWarp.Render(tone,null,Path.Combine(root,"same.wav"),null,[],10_000,96_000);using(var w=ReplayAudioWave.Open(same.WavePath)){var m=Measure(w,.5,1.5);Require(w.Frames==96_000&&Math.Abs(m.Hz-400)<=1&&m.Loud>.3,"At real speed the sound passes through unchanged");}
   TimeCurvePoint[] half=[new(0,.5)];AudioWarp.Render(tone,null,Path.Combine(root,"half.wav"),half,[],10_000,96_000);using(var w=ReplayAudioWave.Open(Path.Combine(root,"half.wav")))Require(Math.Abs(Measure(w,.5,1.5).Hz-200)<=1,"At half speed the pitch halves");
   AudioWarp.Render(tone,quiet,Path.Combine(root,"slow.wav"),half,[],10_000,96_000);using(var w=ReplayAudioWave.Open(Path.Combine(root,"slow.wav")))Require(Math.Abs(Measure(w,.5,1.5).Hz-500)<=2,"Below real time the mix without gunfire is heard");
   TimeCurvePoint[] twice=[new(0,2)];AudioWarp.Render(tone,quiet,Path.Combine(root,"fast.wav"),twice,[],10_000,48_000);using(var w=ReplayAudioWave.Open(Path.Combine(root,"fast.wav")))Require(Math.Abs(Measure(w,.25,.75).Hz-800)<=4,"Above real time the full mix is heard, pitched up");
   AudioWarp.Render(tone,null,Path.Combine(root,"held.wav"),null,[new(10_500,1,0)],10_000,96_000);using(var w=ReplayAudioWave.Open(Path.Combine(root,"held.wav")))Require(Measure(w,.1,.45).Loud>.3&&Measure(w,.6,1.45).Loud<1e-4&&Measure(w,1.55,1.95).Loud>.3,"A frozen moment is silent and the sound comes back after it");
   var rate=VideoFrameRate.Parse("30");var planned=AudioWarp.PlannedFreezes([new(100,1,0),new(9_000,.99,0),new(20_000,1,0)],rate,5_000,15_000);Require(planned.Length==1&&Math.Abs(planned[0].Seconds-1)<1e-9,"The sound holds exactly the frames the plan holds, inside the rendered range only");
   var refused=false;try{AudioWarp.Render(tone,null,same.WavePath,null,[],0,100);}catch(IOException){refused=true;}Require(refused&&Directory.GetFiles(root,"*.partial-*").Length==0,"An existing file is never replaced and nothing partial is left");
  }
  finally{Directory.Delete(root,true);}
 }
 static void Edits(Action<bool,string> Require,Func<Action,bool> Refused)
 {
  var c=TimeCurve.Ramp(TimeCurve.Ramp(null,10_000,0),20_000,2);var copy=c.ToArray();
  var slower=SpeedEdits.SetSpeed(c,1,.1);Require(slower[1].Speed==.1&&slower[2].Speed==.1&&slower[0].Speed==1&&slower[3].Speed==1&&slower[5].Speed==c[5].Speed,"Changing a slow stretch keeps it flat and leaves the other ramp alone");
  Require(SpeedEdits.SetSpeed(c,3,.5)[4].Speed==1,"The 1x points between two ramps move on their own");
  Require(SpeedEdits.Ramp(c,2)==(0,3)&&SpeedEdits.Ramp(c,4)==(4,7),"A ramp runs from its 1x point to the next one");
  var moved=SpeedEdits.Shift(c,0,3,500,60_000);Require(moved[0].TimeMs==c[0].TimeMs+500&&moved[3].TimeMs==c[3].TimeMs+500&&moved[4]==c[4],"A whole ramp moves together");
  var pushed=SpeedEdits.Shift(c,0,3,900_000,60_000);Require(pushed[3].TimeMs==c[4].TimeMs-1&&pushed[1].TimeMs-pushed[0].TimeMs==c[1].TimeMs-c[0].TimeMs,"It stops at the next ramp and keeps its shape");
  Require(SpeedEdits.Shift(c,0,0,-900_000,60_000)[0].TimeMs==0&&SpeedEdits.Shift(c,7,7,900_000,60_000)[7].TimeMs==60_000,"Points stay inside the replay");
  Require(SpeedEdits.Delete(c,0,7) is null&&SpeedEdits.Delete(TimeCurve.Ramp(null,10_000,0),1,2) is null&&SpeedEdits.Delete(c,0,3)!.Length==4,"What is left at 1x is no curve at all");
  Require(SpeedEdits.Add(c,15_000,.7).Length==9&&SpeedEdits.Add(null,5,1).Length==1&&Refused(()=>SpeedEdits.SetSpeed(c,0,9)),"Points can be added anywhere and a speed out of range is refused");
  FreezePoint[] f=[new(100,1,0),new(200,2,90)];Require(SpeedEdits.MoveFreeze(f,0,900,1000)[0].TimeMs==199&&SpeedEdits.MoveFreeze(f,1,5000,1000)[1].TimeMs==1000&&SpeedEdits.DeleteFreeze([f[0]],0) is null&&SpeedEdits.SetFreeze(f,1,3,180)[1]==new FreezePoint(200,3,180),"Frozen moments move between their neighbours and can be changed and deleted");
  Require(c.SequenceEqual(copy)&&SpeedEdits.Snap(.21)==.2&&SpeedEdits.Snap(1.05)==1,"Edits never change their input, and drags stop at round speeds");
 }
 static void Lane(Action<bool,string> Require)
 {
  var seq=new SequencerTimeline{ModifiersForChecks=ModifierKeys.None};seq.SetRange(0,60_000,true);seq.SetScopedKeys([],"Shot 1",-1,"shot");
  void Layout(){seq.Measure(new Size(1200,double.PositiveInfinity));seq.Arrange(new Rect(seq.DesiredSize));seq.UpdateLayout();}
  Layout();Require(!seq.SpeedLaneShown&&seq.RowsForChecks.All(r=>r.Lane!="Speed"),"Without a ramp there is no Speed lane");var plain=seq.DesiredSize.Height;
  TimeCurvePoint[]? curve=TimeCurve.Ramp(null,20_000,2);FreezePoint[]? freezes=[new(40_000,1,0)];var edits=0;var note="";seq.TimeCurve=curve;seq.Freezes=freezes;seq.SpeedEdited+=(c,f,n)=>{edits++;note=n;seq.TimeCurve=curve=c;seq.Freezes=freezes=f;};
  Layout();Require(seq.SpeedLaneShown&&seq.DesiredSize.Height==plain+SequencerTimeline.SpeedHeight,"The lane appears with the first ramp");
  var p=seq.SpeedPointForChecks(1,1)!.Value;var before=curve;seq.DragSpeedForChecks(p,new Point(p.X+1,p.Y+40));Require(edits==1&&curve![1].Speed==.05&&curve[2].Speed==.05&&curve[1].TimeMs==before[1].TimeMs,"A drag down slows the stretch and never changes its time");
  p=seq.SpeedPointForChecks(1,3)!.Value;before=curve;seq.DragSpeedForChecks(p,new Point(p.X+30,p.Y+8));Require(edits==2&&curve![3].TimeMs>before[3].TimeMs&&curve[3].Speed==1,"A drag sideways retimes a point and never changes its speed");
  seq.ModifiersForChecks=ModifierKeys.Shift;p=seq.SpeedPointForChecks(1,2)!.Value;before=curve;seq.DragSpeedForChecks(p,new Point(p.X-40,p.Y));seq.ModifiersForChecks=ModifierKeys.None;var d=curve![0].TimeMs-before[0].TimeMs;Require(edits==3&&d<0&&curve.Zip(before).All(x=>x.First.TimeMs-x.Second.TimeMs==d&&x.First.Speed==x.Second.Speed),"Shift moves the whole ramp");
  p=seq.SpeedPointForChecks(2,0)!.Value;seq.DragSpeedForChecks(p,new Point(p.X+50,p.Y));Require(edits==4&&freezes![0].TimeMs>40_000&&note=="Frozen moment moved.","A frozen moment drags sideways");
  p=seq.SpeedPointForChecks(1,1)!.Value;seq.ClickForChecks(p);Require(edits==4&&seq.SpeedSelected,"A click only selects");
  seq.PressForChecks(p);Require(seq.RightClickForChecks(p)&&edits==4,"Right-click during a press changes nothing");
  Require(seq.DeleteSelectedSpeed()&&edits==5&&curve!.Length==3&&!seq.SpeedSelected&&!seq.DeleteSelectedSpeed(),"Delete removes the selected point once");
  var menu=seq.SpeedMenuForChecks(seq.SpeedPointForChecks(1,1)!.Value)!;Require(menu.Items.OfType<System.Windows.Controls.MenuItem>().Select(m=>m.Header as string).Contains("Delete ramp"),"A point's menu can delete its whole ramp");
  Require(seq.SpeedMenuForChecks(new Point(400,5)) is null&&seq.SpeedMenuForChecks(seq.SpeedPointForChecks(2,0)!.Value)!.Items.OfType<System.Windows.Controls.MenuItem>().Any(m=>m.Header as string=="Hold"),"A frozen moment's menu sets its hold");
 }
}
