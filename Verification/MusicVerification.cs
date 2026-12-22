using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;

namespace ValorantMvm;

// The song under the edit: decoding, hits, movie time, the final mix, the timeline lane and the project record. No replay or renderer.
static class MusicVerification
{
 // A click track: a short low thump every `beat` seconds over a quiet tone.
 internal static void Clicks(string file,int rate,double seconds,double beat,double first=0,int channels=2)
 {
  var frames=(int)(seconds*rate);var bytes=new byte[44+frames*channels*2];var w=new BinaryWriter(new MemoryStream(bytes));w.Write("RIFF"u8);w.Write(bytes.Length-8);w.Write("WAVEfmt "u8);w.Write(16);w.Write((short)1);w.Write((short)channels);w.Write(rate);w.Write(rate*channels*2);w.Write((short)(channels*2));w.Write((short)16);w.Write("data"u8);w.Write(frames*channels*2);
  for(var i=0;i<frames;i++){var t=i/(double)rate;var since=t<first?9:(t-first)%beat;var v=.03*Math.Sin(2*Math.PI*440*t)+.75*Math.Exp(-since*28)*Math.Sin(2*Math.PI*90*since+.6);for(var c=0;c<channels;c++)w.Write((short)Math.Round(v*32767));}
  File.WriteAllBytes(file,bytes);
 }
 static byte[] Wave(short format,int bits,int rate,int channels,Func<int,int,double> at,int frames)
 {
  var align=channels*bits/8;var s=new MemoryStream();var w=new BinaryWriter(s);w.Write("RIFF"u8);w.Write(36+frames*align);w.Write("WAVEfmt "u8);w.Write(16);w.Write(format);w.Write((short)channels);w.Write(rate);w.Write(rate*align);w.Write((short)align);w.Write((short)bits);w.Write("data"u8);w.Write(frames*align);
  for(var i=0;i<frames;i++)for(var c=0;c<channels;c++){var v=at(i,c);if(format==3)w.Write((float)v);else if(bits==8)w.Write((byte)Math.Clamp(Math.Round(v*127)+128,0,255));else if(bits==16)w.Write((short)Math.Round(v*32767));else{var n=(int)Math.Round(v*8388607);w.Write((byte)n);w.Write((byte)(n>>8));w.Write((byte)(n>>16));}}
  return s.ToArray();
 }
 public static IReadOnlyList<string> Run()
 {
  var checks=new List<string>();void Require(bool okay,string name){if(!okay)throw new InvalidOperationException(name);checks.Add(name);}bool Refused(Action a){try{a();return false;}catch(Exception e)when(e is InvalidDataException or IOException){return true;}}
  var root=Path.Combine(Path.GetTempPath(),"vd-music-check-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);MusicFile.Folder=Path.Combine(root,"cache");string At(string name)=>Path.Combine(root,name);
  try
  {
   // ---- movie time agrees with the frames a render writes
   var rate=VideoFrameRate.Parse("60");var curve=TimeCurve.Ramp(TimeCurve.Ramp(null,12_000,0),20_000,2);FreezePoint[] held=[new(14_000,1.5,0),new(21_000,.5,90)];
   var plan=FrozenMoment.Build(TimeCurve.FrameTimes(curve,rate,10_000,24_000),held,rate,10_000,24_000);var clock=new MovieTime(curve,held);var zero=clock.Seconds(10_000);double worst=0;
   for(var i=0;i<plan.Times.Length;i++){var hold=plan.Held(i)?plan.Hold[i]*held[plan.Freeze[i]].Seconds:0;worst=Math.Max(worst,Math.Abs(clock.Seconds(plan.Times[i],hold)-zero-i/60d));}
   Require(worst<.03,$"Movie time follows ramps and frozen moments frame by frame ({worst*1000:0.0} ms at most)");
   Require(Math.Abs(new MovieTime(null,null,.5).Seconds(3000)-new MovieTime(null,null,.5).Seconds(1000)-4)<1e-9&&Math.Abs(new MovieTime(null,null).Seconds(3000)-3)<1e-9,"A constant clip speed stretches movie time");
   Require(Enumerable.Range(0,60).All(i=>{var s=clock.Seconds(9000)+i*.35;var back=clock.ReplayMs(s,9000,60_000);return Math.Abs(clock.Seconds(back)-s)<.002||held.Any(f=>Math.Abs(back-f.TimeMs)<1);}),"Movie time turns back into replay time, frozen moments included");
   var live=new MovieClock(curve,held,10_000);worst=0;for(var i=1;i<=900;i++){var stop=live.Advance(1000/60d);worst=Math.Max(worst,Math.Abs(clock.Seconds(stop.ReplayMs,stop.Freeze is { } f?stop.Hold*f.Seconds:0)-zero-i/60d));}Require(worst<.02,$"Playback and movie time stay together ({worst*1000:0.0} ms at most)");

   // ---- decoding
   Clicks(At("song.wav"),44_100,20,.5,.25);var song=MusicFile.Load(At("song.wav"),null);using(var read=ReplayAudioWave.Open(song.Wave))Require(read is {SampleRate:44_100,Channels:2,BitsPerSample:16}&&Math.Abs(song.Seconds-20)<.001&&song.Wave.StartsWith(MusicFile.Folder,StringComparison.OrdinalIgnoreCase),"A song becomes a WAV at its own sample rate in the cache");
   double Tone(int i,int c)=>.5*Math.Sin(i*2*Math.PI*300/48000)*(c==0?1:-.5);
   foreach(var (name,format,bits) in new[]{("float",(short)3,32),("8-bit",(short)1,8),("24-bit",(short)1,24)})
   {File.WriteAllBytes(At(name+".wav"),Wave(format,bits,48_000,2,Tone,24_000));using var read=ReplayAudioWave.Open(MusicFile.Load(At(name+".wav"),null).Wave);var off=Enumerable.Range(0,400).Max(i=>Math.Max(Math.Abs(read.Sample(i*50).Left-Tone(i*50,0)),Math.Abs(read.Sample(i*50).Right-Tone(i*50,1))));Require(read.Frames==24_000&&off<(bits==8?.012:.001),$"A {name} file keeps its samples and channels");}
   Require(MusicFile.Load(At("song.wav"),song.Sha256) is { } again&&again.Wave==song.Wave&&again.Hits.SequenceEqual(song.Hits)&&Directory.GetFiles(MusicFile.Folder).Length==4,"The same song is decoded once");
   Require(Refused(()=>MusicFile.Load(At("song.wav"),new string('a',64)))&&Refused(()=>MusicFile.Load(At("missing.mp3"),null)),"Another file in the song's place, or none, is refused");
   File.WriteAllText(At("words.mp3"),"not a song");Require(Refused(()=>MusicFile.Load(At("words.mp3"),null))&&!Directory.GetFiles(MusicFile.Folder,"*.partial*").Any(),"A file that is not a song is refused and leaves nothing behind");
   for(var i=0;i<9;i++){Clicks(At($"short{i}.wav"),8000,1,.5+i*.01);MusicFile.Load(At($"short{i}.wav"),null);}Require(Directory.GetFiles(MusicFile.Folder,"*.wav").Length==8,"The cache keeps the eight latest songs");
   var encoder=VideoExport.TryFindEncoder(AppContext.BaseDirectory,Environment.GetEnvironmentVariable("PATH"));
   if(encoder is not null)foreach(var (ext,args) in new[]{("mp3","-c:a libmp3lame -b:a 192k"),("m4a","-c:a aac -b:a 192k"),("flac","-c:a flac")})
   {
    using(var p=Process.Start(new ProcessStartInfo(encoder,$"-hide_banner -loglevel error -i \"{At("song.wav")}\" {args} \"{At("song."+ext)}\""){CreateNoWindow=true,UseShellExecute=false})!)p.WaitForExit();var other=MusicFile.Load(At("song."+ext),null);
    // An MP3 begins with the few hundredths of a second of silence its encoder put there.
    Require(Math.Abs(other.Seconds-20)<.12&&other.Hits.Length is >=38 and <=42&&song.Hits.Count(s=>other.Hits.Any(h=>h-s is >-.02 and <.06))>=38,$"{ext.ToUpperInvariant()} files play from the same place as the original ({other.Seconds:0.000} s, {other.Hits.Length} hits, {(other.Hits.Length==0?0:other.Hits[0]-song.Hits[0])*1000:0} ms)");
   }

   // ---- hits
   Require(song.Hits.Length is 39 or 40&&song.Hits.Select((h,i)=>Math.Abs(h-.25-i*.5)).Max()<.021,"Every beat of a click track is found where it is");
   Require(MusicFile.FindHits(new double[500]).Length==0&&MusicFile.FindHits([..Enumerable.Range(0,1000).Select(i=>1+i*.002)]).Length==0&&MusicFile.FindHits([]).Length==0,"Silence and a slow swell have no hits");
   Require(song.Peak(.25,.3)>.6&&song.Peak(.6,.7)<.2&&song.Peak(30,31)==0,"The waveform is loud on the beat and quiet between");

   // ---- the final mix
   song=MusicFile.Load(At("song.wav"),song.Sha256);Require(File.Exists(song.Wave),"A song that left the cache is decoded again");
   File.WriteAllBytes(At("game.wav"),Wave(3,32,48_000,2,(i,c)=>.4*Math.Sin(i*2*Math.PI*1000/48000),96_000));int n=0;
   (float[] L,MovieSound.Result Info) Mix(string? under,double underVolume,MovieSound.Song? over,double fadeIn,double fadeOut,long frames){var file=At($"mix{n++}.wav");var info=MovieSound.Render(under,underVolume,over,fadeIn,fadeOut,file,frames);var b=File.ReadAllBytes(file);return([..Enumerable.Range(0,(int)frames).Select(i=>BinaryPrimitives.ReadSingleLittleEndian(b.AsSpan(44+i*8)))],info);}
   var plain=Mix(At("game.wav"),1,null,0,0,96_000);Require(Enumerable.Range(0,96_000).All(i=>plain.L[i]==(float)(double)(float)(.4*Math.Sin(i*2*Math.PI*1000/48000))),"Without a song or a fade nothing changes");
   var faded=Mix(At("game.wav"),1,null,1,.5,96_000);Require(faded.L[0]==0&&faded.L.Skip(12_000).Take(48).Max(Math.Abs) is >.09f and <.12f&&faded.L.Skip(60_000).Take(48).Max(Math.Abs)>.39f&&Math.Abs(faded.L[^1])<.001f,"The sound fades in and out with the picture");
   var alone=Mix(null,1,new(song.Wave,.25,.8),0,0,96_000);float Loud(float[] l,double from,double to)=>l.Skip((int)(from*48000)).Take((int)((to-from)*48000)).Max(Math.Abs);Require(Loud(alone.L,0,.05)>.45&&Loud(alone.L,.5,.55)>.45&&Loud(alone.L,.35,.45)<.05&&alone.Info.Peak<.65,"A song starts at its place and its volume, at another sample rate");
   var late=Mix(null,1,new(song.Wave,-.5,.8),0,0,96_000);Require(late.L.Take(24_000).All(v=>v==0)&&Loud(late.L,.74,.8)>.45,"A song that starts later leaves silence before it");
   var end=Mix(null,1,new(song.Wave,19.5,1),0,0,96_000);Require(end.L.Skip(24_100).All(v=>v==0),"After the song there is silence");
   var both=Mix(At("game.wav"),.5,new(song.Wave,.35,.8),0,0,4800);Require(Math.Abs(Loud(both.L,0,.1)-.2)<.05,"The game's sounds are lowered under a song");
   File.WriteAllBytes(At("loud.wav"),Wave(3,32,48_000,1,(i,c)=>1.6*Math.Sin(i*2*Math.PI*200/48000),48_000));var hot=Mix(At("loud.wav"),1,new(song.Wave,0,1),0,0,48_000);Require(hot.Info.Peak is >.95 and <1&&MovieSound.Limit(.5)==.5&&MovieSound.Limit(-3)>-1&&MovieSound.Limit(.9)<.9,"Loud passages are rounded off below full scale");
   Require(Refused(()=>MovieSound.Render(null,1,null,0,0,At("mix0.wav"),10)),"A sound file is never overwritten");

   // ---- timeline
   var seq=new SequencerTimeline{ModifiersForChecks=ModifierKeys.None};seq.SetRange(0,60_000,true);seq.SetScopedKeys([],"Shot 1",-1,"shot");void Layout(){seq.Measure(new Size(1200,double.PositiveInfinity));seq.Arrange(new Rect(seq.DesiredSize));seq.UpdateLayout();}
   Layout();var height=seq.DesiredSize.Height;var music=new CineMusic{FilePath=At("song.wav"),StartMs=10_000,SongSeconds=1};var moves=new List<long>();long? tapped=null;seq.Scrub+=t=>tapped=t;var flat=new MovieTime(null,null);seq.MusicMoved+=at=>{moves.Add(at);music=music with{StartMs=at};seq.SetMusic(music,song,flat);};
   seq.SetMusic(music,song,flat);Layout();Require(seq.MusicLaneShown&&seq.DesiredSize.Height==height+SequencerTimeline.MusicHeight&&seq.RowsForChecks.Any(r=>r.Lane=="Music"),"The lane appears with a song");
   var hits=seq.MusicHitsForChecks;Require(hits.Length is 37 or 38&&Math.Abs(hits[0]-10_250)<=21&&Math.Abs(hits[^1]-28_750)<=21,"Hits sit at their replay times, without the part that was skipped");
   seq.DragMusicForChecks(seq.XForChecks(15_000),seq.XForChecks(21_000));Require(moves is [var to]&&Math.Abs(to-16_000)<60,"Dragging the lane moves the song");
   seq.DragMusicForChecks(seq.XForChecks(20_000),seq.XForChecks(20_000)+1);Require(moves.Count==1&&tapped is { } tap&&Math.Abs(tap-20_000)<80,"A click only moves the playhead");
   seq.Playhead=30_000;seq.DragMusicForChecks(seq.XForChecks(20_000),seq.XForChecks(34_000)+2);Require(moves[^1]==30_000,"The start of the song catches on the playhead");seq.Playhead=0;
   seq.SetMusic(music with{StartMs=10_000,SongSeconds=0},song,new(TimeCurve.Ramp(null,14_000,0),null));Require(seq.MusicHitsForChecks.Length is 39 or 40&&seq.MusicHitsForChecks.Zip(seq.MusicHitsForChecks.Skip(1)).Min(p=>p.Second-p.First)<250,"In slow motion the hits come closer together in the replay");
   seq.SetMusic(null,null,flat);Layout();Require(!seq.MusicLaneShown&&seq.DesiredSize.Height==height,"Removing the song removes the lane");

   // ---- project and panel
   var project=CineProject.CreateNew("Music",new string('a',64),@"C:\demo.vrf");string Text()=>System.Text.Encoding.UTF8.GetString(CineProjectStore.Serialize(project));Require(!Text().Contains("\"Music\":{",StringComparison.Ordinal)&&!Text().Contains("\"Music\": {",StringComparison.Ordinal),"A project without a song stores nothing about one");
   project.Music=new(){FilePath=@"C:\Music\song.mp3",Sha256=new string('b',64),StartMs=5000,SongSeconds=2.5,Volume=.6,GameVolume=.4};Require(project.Copy().Music==project.Music,"A song survives saving");
   foreach(var bad in new CineMusic[]{new(){FilePath="song.mp3"},new(){FilePath=@"C:\a.mp3",Volume=2},new(){FilePath=@"C:\a.mp3",StartMs=-1},new(){FilePath=@"C:\a.mp3",SongSeconds=double.NaN},new(){FilePath=@"C:\a.mp3",Sha256="x"}})Require(Refused(bad.Validate),"Out-of-range song settings are refused");
   CineMusic? kept=project.Music;var notes=new List<string>();var panel=new MusicPanel(()=>kept,(v,note,_)=>{kept=v;notes.Add(note);},_=>{},()=>{},()=>7777,()=>4000);TimelineVerification.Lay(panel,300);void Press(string name)=>Props.Logical(panel).OfType<System.Windows.Controls.Button>().First(b=>b.Name==name).RaiseEvent(new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
   Press("MusicAtPlayhead");Require(kept?.StartMs==7777,"The song can start at the playhead");Press("MusicAtWorkArea");Require(kept?.StartMs==4000&&kept.Volume==.6,"The song can start with the work area");Press("MusicRemove");Require(kept is null&&notes.Count==3,"The song can be removed");
   Require(AudioMix.Default.Under(1)==AudioMix.Default&&Math.Abs(AudioMix.Default.Under(.5).Gain(AudioFamily.Agents)-AudioMix.DefaultAgents/2)<1e-9,"The game volume scales every sound family");
  }
  finally{try{Directory.Delete(root,true);}catch(IOException){}}
  return checks;
 }
}
