using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;
// --verify-scene-keys <new-dir>: animated Scene/Look keys. CPU: endpoint and single-key holds, eases, hold steps,
// auto tangents, wrapped angles with turn direction, OKLab colour, the project format (omitted when unused,
// strict refusal) and the editor (undo, drag merge, retime collisions). Real GPU, off-screen studio: key toggles on every Scene/Look
// row, a day-to-dusk look, an exposure punch on a recorded ultimate keyed through the Look panel, a rack focus from Jett to her
// victim in the path tracer, per-frame sampling in raster and traced capture and in a rendered work area, timeline lanes, undo order,
// save/reopen. Sandboxed project store and keybinds.
static class SceneKeysVerification
{
 // Logical tree: collapsed sections and hidden Properties pages still hold their rows.
 static IEnumerable<T> Find<T>(DependencyObject root)where T:DependencyObject{if(root is T t)yield return t;foreach(var c in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())foreach(var d in Find<T>(c))yield return d;}
 static int Changed(byte[] a,byte[] b){var n=0;for(var i=0;i<Math.Min(a.Length,b.Length);i+=4)if(Math.Abs(a[i]-b[i])+Math.Abs(a[i+1]-b[i+1])+Math.Abs(a[i+2]-b[i+2])>6)n++;return n;}
 static double Luma(byte[] bgra){double sum=0;var n=0;for(var i=0;i<bgra.Length;i+=16){sum+=.0722*bgra[i]+.7152*bgra[i+1]+.2126*bgra[i+2];n++;}return sum/Math.Max(1,n);}
 static double Warmth(byte[] bgra){double sum=0;var n=0;for(var i=0;i<bgra.Length;i+=16){sum+=bgra[i+2]-bgra[i];n++;}return sum/Math.Max(1,n);}
 static void Save(byte[] bgra,int w,int h,string file){var b=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,bgra,w*4);b.Freeze();var e=new PngBitmapEncoder();e.Frames.Add(BitmapFrame.Create(b));using var s=new FileStream(file,FileMode.CreateNew);e.Save(s);}
 static byte[] LoadPng(string file){var d=new PngBitmapDecoder(new Uri(file),BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);var f=new FormatConvertedBitmap(d.Frames[0],PixelFormats.Bgra32,null,0);var px=new byte[f.PixelWidth*f.PixelHeight*4];f.CopyPixels(px,f.PixelWidth*4,0);return px;}
 static SceneKey K(long t,double v,string ease=SceneKeyEase.Linear,string? turn=null)=>new(){TimeMs=t,Value=[v],Ease=ease,Turn=turn};
 static SceneKeyAnimation A(string id,params SceneKey[] keys)=>new([new SceneKeyTrack{Property=id,Keys=[..keys]}]);
 static bool Near(double a,double b,double tol=1e-6)=>Math.Abs(a-b)<=tol;
 public static async Task RunAsync(string root)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Scene keys verification output must be new.");if(!NativePlacement.Offscreen)throw new InvalidOperationException("Run with MVM_OFFSCREEN=1.");
  Directory.CreateDirectory(root);var checks=new List<string>();var stats=new Dictionary<string,object>();var shots=new List<string>();void Require(bool ok,string label){if(!ok)throw new InvalidOperationException("Failed: "+label);checks.Add(label);}
  var passed=false;string? failure=null;StudioWindow? w=null;
  try
  {
   // ================= CPU: sampling (endpoint holds and SceneKeyframeMath interpolation)
   var b=new CompositionSettings();
   Require(SceneKeyCatalog.All.Length-MovementKeyCatalog.All.Length-EffectKeyCatalog.All.Length is 123&&SceneKeyCatalog.All.Select(c=>c.Id).Distinct().Count()==SceneKeyCatalog.All.Length,$"Scene key catalog contains 123 Scene/Look properties plus movement and effect channels, each with a unique id (found {SceneKeyCatalog.All.Length-MovementKeyCatalog.All.Length-EffectKeyCatalog.All.Length})");
   bool Accepted(CompositionSettings s){try{s.Validate();s.EffectKeys?.Validate();return true;}catch(InvalidDataException){return false;}}
   var full=MovementKeyCatalog.Attach(b,SmoothViewSettings.Default,PovFeelSettings.Default) with{EffectKeys=EffectSwitches.Current};
   // Just outside a range: the next whole number where a property counts, except that a letterbox below 1 is off and an actor number has no upper end.
   IEnumerable<double> Past(SceneKeyChannel c){var whole=c.Kind==SceneKeyKind.Choice;if(c.Id!="look.letterbox")yield return c.Min-(whole?1:Math.Max(1e-9,Math.Abs(c.Min)*1e-9));if(c.Max<int.MaxValue)yield return c.Max+(whole?1:Math.Max(1e-9,Math.Abs(c.Max)*1e-9));}
   var rangeMisses=SceneKeyCatalog.All.Where(c=>!c.Id.StartsWith("pov.",StringComparison.Ordinal)&&!c.Id.StartsWith("smooth.",StringComparison.Ordinal)&&c.Kind!=SceneKeyKind.Switch).Where(c=>!new[]{c.Min,c.Max}.All(v=>{var arr=Enumerable.Repeat(v,c.Components).ToArray();var s=c.Write(full,arr);return Accepted(s)&&c.Same(c.Read(s),arr);})||Past(c).Any(v=>Accepted(c.Write(full,Enumerable.Repeat(v,c.Components).ToArray())))).Select(c=>c.Id).ToArray();
   var switches=SceneKeyCatalog.All.Where(c=>c.Kind==SceneKeyKind.Switch).ToArray();var switchMisses=switches.Where(c=>!new[]{0d,1d}.All(v=>{var s=c.Write(c.Write(full,[1-v]),[v]);return Accepted(s)&&c.Read(s)[0]==v;})).Select(c=>c.Id).ToArray();stats["SwitchMisses"]=switchMisses;
   Require(switches.Count(c=>!MovementKeyCatalog.IsMovement(c.Id)&&!EffectKeyCatalog.IsEffect(c.Id))==17&&switchMisses.Length==0,"The on/off switches are channels of their own: each writes and reads both states and leaves valid settings"+(switchMisses.Length==0?"":" (not "+string.Join(", ",switchMisses)+")"));
   stats["RangeMisses"]=rangeMisses;Require(rangeMisses.Length==0,"Every property's range is exactly the range CompositionSettings accepts: both ends are accepted and round-trip, and a value just past either end is refused"+(rangeMisses.Length==0?"":" (not "+string.Join(", ",rangeMisses)+")"));
   var lin=A("look.exposure",K(1000,0),K(3000,2));
   Require(ReferenceEquals(SceneKeyAnimation.Empty.Sample(b,5),b)&&lin.Sample(b with{ExposureEv=-3},999).ExposureEv==0&&lin.Sample(b,3001).ExposureEv==2,"An unanimated property keeps its baseline; animated properties hold the first value before the keys and the last value after them");
   Require(lin.Sample(b,1000).ExposureEv==0&&Near(lin.Sample(b,2000).ExposureEv,1)&&lin.Sample(b,3000).ExposureEv==2&&Near(lin.Sample(b,2500.5).ExposureEv,1.5005),"Linear keys interpolate exactly, inclusive of both end keys");
   var single=A("look.exposure",K(2000,3));Require(single.Sample(b,1999).ExposureEv==3&&single.Sample(b,2000).ExposureEv==3&&single.Sample(b,2500).ExposureEv==3,"A single key holds its authored value before, at and after its time");
   var ease=A("look.exposure",K(0,0,SceneKeyEase.Ease),K(1000,1,SceneKeyEase.Ease));Require(Near(ease.Sample(b,250).ExposureEv,.15625)&&Near(ease.Sample(b,500).ExposureEv,.5),"Ease in / out is the flat-handle cubic (smoothstep: 0.15625 at a quarter)");
   var easeIn=A("look.exposure",K(0,0),K(1000,1,SceneKeyEase.EaseIn));var easeOut=A("look.exposure",K(0,0,SceneKeyEase.EaseOut),K(1000,1));
   Require(Near(easeIn.Sample(b,250).ExposureEv,.296875)&&Near(easeOut.Sample(b,250).ExposureEv,.109375)&&Near(easeIn.Sample(b,250).ExposureEv,1-easeOut.Sample(b,750).ExposureEv),"Ease in flattens only the arrival and ease out only the departure; they mirror each other (a linear side stays linear)");
   var hold=A("look.exposure",K(0,0,SceneKeyEase.Hold),K(1000,1));Require(hold.Sample(b,999).ExposureEv==0&&hold.Sample(b,1000).ExposureEv==1,"Hold steps at the next key");
   var smooth=A("look.exposure",K(0,0,SceneKeyEase.Smooth),K(1000,1,SceneKeyEase.Smooth),K(3000,1.5,SceneKeyEase.Smooth));
   double S(double t)=>smooth.Sample(b,t).ExposureEv;var dl=(S(1000)-S(999.9))/.1;var dr=(S(1000.1)-S(1000))/.1;var dm=3*(1000+2000)/((2*2000+1000)/(1/1000d)+(2000+2*1000)/(.5/2000d));
   Require(Math.Abs(dl-dr)<1e-5&&Math.Abs(dl-dm)<1e-5,"Smooth (auto Bezier) keys have one slope through a key: the weighted harmonic mean of the two segment slopes");stats["SmoothSlope"]=new{Left=dl,Right=dr,Monotone=dm};
   var plateau=A("look.exposure",K(0,0,SceneKeyEase.Smooth),K(1000,1,SceneKeyEase.Smooth),K(2000,1,SceneKeyEase.Smooth),K(3000,.2,SceneKeyEase.Smooth));
   Require(Enumerable.Range(0,3001).Select(t=>plateau.Sample(b,t).ExposureEv).All(v=>v>=-1e-9&&v<=1+1e-9)&&Enumerable.Range(1000,1001).All(t=>Math.Abs(plateau.Sample(b,t).ExposureEv-1)<1e-9),"A smooth curve never swings past its keys and holds level between two equal keys");
   var angle=A("sun.azimuth",K(0,170),K(1000,-170));Require(Near(angle.Sample(b,250).SunAzimuth,175)&&Near(Math.Abs(angle.Sample(b,500).SunAzimuth),180)&&Near(angle.Sample(b,750).SunAzimuth,-175),"Sun direction turns the shortest way across ±180°");
   var up=A("sun.azimuth",K(0,10,SceneKeyEase.Linear,SceneKeyEase.Increasing),K(1000,20));var down=A("sun.azimuth",K(0,10,SceneKeyEase.Linear,SceneKeyEase.Decreasing),K(1000,20));
   Require(Near(up.Sample(b,500).SunAzimuth,15)&&Near(down.Sample(b,500).SunAzimuth,-165),"A key can turn the sun the long way (decreasing: 10° → 20° passes −165°)");
   var fog=new SceneKeyAnimation([new SceneKeyTrack{Property="fog.colour",Keys=[new(){TimeMs=0,Value=[1,1,1],Ease=SceneKeyEase.Linear},new(){TimeMs=1000,Value=[0,0,0],Ease=SceneKeyEase.Linear}]}]);var mid=fog.Sample(b,500);
   stats["OklabGreyMid"]=new[]{mid.FogRed,mid.FogGreen,mid.FogBlue};Require(Near(mid.FogRed,.3885,2e-3)&&Near(mid.FogGreen,mid.FogRed,1e-6)&&Near(mid.FogBlue,mid.FogRed,1e-6),"Fog colour blends in OKLab (white to black passes sRGB 0.389 at the middle, not 0.5)");
   var clamp=A("sun.elevation",K(0,-10,SceneKeyEase.Smooth),K(500,90,SceneKeyEase.Smooth),K(1000,-10,SceneKeyEase.Smooth));Require(Enumerable.Range(0,101).All(i=>{var v=clamp.Sample(b,i*10).SunElevation;return v>=-10&&v<=90;}),"Smooth handles never push a value past its property's range");
   Require(!SceneKeyCatalog.GateOpen(b,SceneKeyCatalog.Get("sun.warmth"))&&SceneKeyCatalog.GateOpen(SceneKeyCatalog.OpenGate(b,SceneKeyCatalog.Get("sun.warmth")),SceneKeyCatalog.Get("sun.warmth"))&&!SceneKeyCatalog.GateOpen(b,SceneKeyCatalog.Get("lens.focus")),"Sun/fog keys follow their switches; animating opens the switch; focus keys need manual focus");
   var fogDensity=SceneKeyCatalog.Get("fog.density");var mapFog=b with{CustomFog=false,FogEnabled=true};
   Require(!SceneKeyCatalog.GateOpen(mapFog,fogDensity)&&SceneKeyCatalog.GateNote(mapFog,fogDensity)=="Custom fog is off: the map's own fog is used"&&!SceneKeyCatalog.GateOpen(b with{CustomFog=true,FogEnabled=false},fogDensity)&&SceneKeyCatalog.GateNote(b with{CustomFog=true,FogEnabled=false},fogDensity)=="Fog is off"&&SceneKeyCatalog.GateOpen(SceneKeyCatalog.OpenGate(mapFog,fogDensity),fogDensity),
    "Fog keys act only on the custom fog: with the map's own fog (Scene › Reset fog) or fog off they are gated and say which; animating a fog property opens the custom fog");
   var opened=SceneKeyCatalog.OpenGate(b,SceneKeyCatalog.Get("sun.warmth"));var recorded=SceneKeyCatalog.RecordedSun();var dir=GpuWorldRenderer.EnvironmentSunDirection(opened,new Vector3D(0,0,-1));var native=SourceLighting.Load().SunDirectionNative;
   Require(Vector3D.DotProduct(dir,native)>.99999,"Animating a sun property starts the custom sun exactly at the recorded sun");stats["RecordedSun"]=new{recorded.Azimuth,recorded.Elevation};
   // ================= CPU: editor
   {
    var gateStore=b;var warmth=SceneKeyCatalog.Get("sun.warmth");var openedSun=SceneKeyCatalog.OpenGate(gateStore,warmth);gateStore=openedSun;var gateEd=new SceneKeyEditor();
    var putGate=gateEd.Put([("sun.warmth",[.5])],1000,null,null,new SceneGateChange(b,openedSun,()=>gateStore,s=>gateStore=s));gateEd.Undo();var closed=gateStore==b&&!gateEd.IsAnimated("sun.warmth");gateEd.Redo();var reopened=gateStore==openedSun&&gateEd.IsAnimated("sun.warmth");
    gateStore=gateStore with{SunIntensity=2};gateEd.Undo();var laterWins=gateStore.CustomLighting&&gateStore.SunIntensity==2&&!gateEd.IsAnimated("sun.warmth");
    Require(putGate&&closed&&reopened&&laterWins,"Undoing the key that opened the custom sun closes it and puts the sun values back; Redo opens it again; a later edit of the sun is kept");
   }
   var ed=new SceneKeyEditor{MaxTimeMs=MatchData.ExpectedDurationMs};
   Require(ed.Put([("look.exposure",[0.0])],1000)&&ed.Put([("look.exposure",[1.0])],2000)&&ed.Track("look.exposure")!.Keys.Count==2&&ed.Edits==2,"Put adds keys (each its own undo step)");
   var g1=("drag",1);ed.Put([("look.exposure",[1.2])],2000,null,g1);ed.Put([("look.exposure",[1.4])],2000,null,g1);ed.Put([("look.exposure",[1.6])],2000,null,g1);
   Require(ed.Edits==3&&ed.KeyAt("look.exposure",2000)!.Value[0]==1.6&&ed.KeyAt("look.exposure",2000)!.Ease==SceneKeyEase.Default,"One drag is one undo step; a re-keyed key keeps its ease");
   ed.Undo();Require(ed.KeyAt("look.exposure",2000)!.Value[0]==1,"Undo restores the value before the drag");ed.Redo();Require(ed.KeyAt("look.exposure",2000)!.Value[0]==1.6,"Redo reapplies it");
   var keysBefore=SceneKeyTracks.Signature(ed.Tracks);var editsBefore=ed.Edits;var g2=("drag",2);ed.Put([("look.exposure",[.5])],1500,null,g2);ed.Put([("look.exposure",[.7])],1500,null,g2);var draggedIn=ed.KeyAt("look.exposure",1500) is not null&&ed.Edits==editsBefore+1;
   Require(draggedIn&&ed.CancelGesture(g2)&&SceneKeyTracks.Signature(ed.Tracks)==keysBefore&&ed.Edits==editsBefore&&!ed.CancelGesture(g2),"A cancelled drag puts the keys back and withdraws its undo step");
   ed.Undo();var g3=("drag",3);ed.Put([("look.exposure",[.2])],1000,null,g3);var redoCleared=!ed.CanRedo;ed.CancelGesture(g3);
   Require(redoCleared&&ed.CanRedo&&ed.KeyAt("look.exposure",1000)!.Value[0]==0&&ed.Redo()&&ed.KeyAt("look.exposure",2000)!.Value[0]==1.6,"A cancelled drag also gives back the redo step it had cleared");
   var probe=new ValueField("CancelProbe",0,1,.01,2);probe.SetValue(.25);var model=.25;probe.ValueChanged+=v=>model=v;probe.DragForChecks([.5,.75],true);
   Require(model==.25&&probe.Value==.25,"A field whose owner does not handle cancels (the Render dialog's sampling fields) gets its value from before the drag back as an ordinary edit");
   Require(!ed.Move("look.exposure",2000,1000)&&ed.LastMessage.Contains("already has a key",StringComparison.Ordinal)&&ed.Move("look.exposure",2000,2500)&&ed.KeyAt("look.exposure",2500) is not null,"Retiming onto another key of the same property is refused; otherwise it moves");
   ed.DeleteKey("look.exposure",1000);ed.DeleteKey("look.exposure",2500);Require(!ed.IsAnimated("look.exposure")&&ed.Export() is null,"Deleting the last key stops animating the property (nothing is exported)");
   Require(SceneKeyCatalog.Look("Twilight",40).All(v=>{var c=SceneKeyCatalog.Get(v.Id);return v.Value.Length==c.Components&&v.Value.All(x=>x>=c.Min&&x<=c.Max);}),"Time-of-day looks key valid values only");
   // ================= CPU: project format
   var sha=ReplayClip.ExpectedReplaySha256;var plain=CineProject.CreateNew("Plain",sha,@"C:\Replays\owned.vrf",new DateTimeOffset(2026,10,21,0,0,0,TimeSpan.Zero));var plainBytes=CineProjectStore.Serialize(plain);
   Require(!Encoding.UTF8.GetString(plainBytes).Contains("SceneKeys",StringComparison.Ordinal)&&CineProjectStore.Serialize(CineProjectStore.Parse(plainBytes)).AsSpan().SequenceEqual(plainBytes),"A project without scene keys writes no SceneKeys field and round-trips byte-identically");
   var keyed=plain.Copy();keyed.SceneKeys=[new(){Property="look.exposure",Keys=[K(1000,0,SceneKeyEase.EaseOut),K(2000,1.5)]},new(){Property="sun.azimuth",Keys=[K(1000,10,SceneKeyEase.Linear,SceneKeyEase.Decreasing),K(3000,20)]}];var keyedBytes=CineProjectStore.Serialize(keyed);
   Require(CineProjectStore.Serialize(CineProjectStore.Parse(keyedBytes)).AsSpan().SequenceEqual(keyedBytes),"A project with scene keys round-trips byte-identically");
   static byte[] Mutate(byte[] good,Action<JsonObject> change){var node=JsonNode.Parse(good)!.AsObject();change(node);return Encoding.UTF8.GetBytes(node.ToJsonString());}
   static JsonObject Key0(JsonObject r,int t=0,int k=0)=>r["SceneKeys"]![t]!["Keys"]![k]!.AsObject();
   var refused=new List<string>();
   foreach(var (name,bytes) in new (string,byte[])[]{("unknown property",Mutate(keyedBytes,r=>r["SceneKeys"]![0]!["Property"]="look.future")),("duplicate property",Mutate(keyedBytes,r=>r["SceneKeys"]![1]!["Property"]="look.exposure")),
    ("keys out of order",Mutate(keyedBytes,r=>Key0(r)["TimeMs"]=5000)),("value out of range",Mutate(keyedBytes,r=>Key0(r)["Value"]=new JsonArray(9.0))),("wrong component count",Mutate(keyedBytes,r=>Key0(r)["Value"]=new JsonArray(1.0,2.0))),
    ("unknown ease",Mutate(keyedBytes,r=>Key0(r)["Ease"]="bounce")),("turn on a non-angle",Mutate(keyedBytes,r=>Key0(r)["Turn"]="increasing")),("empty list",Mutate(keyedBytes,r=>r["SceneKeys"]=new JsonArray())),("empty track",Mutate(keyedBytes,r=>r["SceneKeys"]![0]!["Keys"]=new JsonArray())),
    ("unknown key field",Mutate(keyedBytes,r=>Key0(r)["Tension"]=1)),("key past the match",Mutate(keyedBytes,r=>r["SceneKeys"]![1]!["Keys"]![1]!["TimeMs"]=CineProjectStore.MaxTimeMs+1))})
   {try{CineProjectStore.Parse(bytes);}catch(InvalidDataException error){refused.Add(name+": "+error.Message);continue;}throw new InvalidOperationException("Failed: refused: "+name);}
   Require(refused.Count==11,"Invalid scene keys are refused, never repaired (unknown or duplicate property, order, range, components, ease, turn, empty, unknown field, time)");stats["Refusals"]=refused;
   if(Environment.GetEnvironmentVariable("MVM_SCENE_KEYS_CPU_ONLY")=="1"){passed=true;return;}// development shortcut: sampling, editor and format only
   // ================= GPU studio
   var sandbox=Path.Combine(root,"sandbox");var store=new CineProjectStore(Path.Combine(sandbox,"Projects"),Path.Combine(sandbox,"recent-projects.json"));Keybinds.StorageFolder=Path.Combine(sandbox,"keybinds");
   RenderSettings.OutputFolder=Path.Combine(root,"renders");RenderSettings.OpenFolderWhenDone=false;RenderSettings.Size=0;RenderSettings.Quality=0;
   var session=StudioStartup.CreateProject(store,store.ProjectsFolder,"Scene keys check",ReplayViewerLauncher.BundledReplay);var initialBytes=File.ReadAllBytes(session.PathName);
   w=await StudioLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,store,session);
   w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left;w.Top=NativePlacement.Top;w.Width=1600;w.Height=930;w.Show();
   var win=w;async Task Settle(){var start=win.Gpu.RenderCallbacks;win.Gpu.Invalidate();for(var i=0;i<100&&win.Gpu.RenderCallbacks<start+2;i++)await Task.Delay(30);await Task.Delay(150);}
   async Task Shot(string name){await Settle();var path=Path.Combine(root,name+".png");await DollyVerification.CaptureAsync(win,path);shots.Add(path);}
   int vw=0,vh=0;async Task<byte[]> View(long t){win.SeekTo(t);await Settle();var c=await win.Gpu.CaptureGpuPixelsAsync();vw=c.Width;vh=c.Height;return c.Pixels;}
   for(var i=0;i<400&&w.Gpu.RenderCallbacks<2;i++)await Task.Delay(50);Require(w.Gpu.RenderCallbacks>=2,"Studio presents GPU frames off-screen");
   var match=MatchData.LoadBundled();var scene=w.SceneEnvironment;var look=w.Composition;
   // ---- key toggles on every animatable row
   var sceneToggles=Find<KeyToggle>(scene).ToArray();var lookToggles=Find<KeyToggle>(look).ToArray();
   var shown=scene.Keys.TogglesForChecks.Concat(look.Keys.TogglesForChecks).Where(t=>sceneToggles.Contains(t.Toggle)||lookToggles.Contains(t.Toggle)).Select(t=>t.Id).ToArray();var animatable=SceneKeyCatalog.All.Select(c=>c.Id).Where(id=>!MovementKeyCatalog.IsMovement(id)&&!EffectKeyCatalog.IsEffect(id)).ToArray();
   var unshown=animatable.Except(shown).ToArray();var twice=shown.GroupBy(id=>id).Where(g=>g.Count()>1).Select(g=>g.Key).ToArray();
   var astray=sceneToggles.Concat(lookToggles).Count(t=>!(t.Parent is Grid g&&Grid.GetColumn(t)==2&&g.ColumnDefinitions.Count==3||t.Parent is StackPanel{Parent:SectionHeader}));
   Require(unshown.Length==0&&twice.Length==0&&astray==0,$"Every animatable Scene and Look property has one key toggle, in its row's right-hand column or beside its section's header switch (none: {string.Join(", ",unshown)}; twice: {string.Join(", ",twice)}; {astray} outside the key column)");
   Require(sceneToggles.Concat(lookToggles).All(t=>t.Mark==KeyMark.None)&&w.Timeline.SceneLaneCountForChecks==0&&!w.Dirty,"A new project has nothing animated and no Scene keys lane");
   Require(Find<FrameworkElement>(scene).Any(e=>e.Name=="SceneKeysSection")&&!Find<TextBlock>(scene).Any(t=>t.Text.Length>140),"The Scene page opens with a compact Scene keys section (status, Key all, Remove all, Time of day) and no help-text block");
   var scroller=Find<ScrollViewer>(w).FirstOrDefault(s=>s.Name=="TimelineScroller");
   void ShowLanes(bool top=false){w.UpdateLayout();if(scroller is not null&&w.Timeline.LaneForChecks("Scene") is { } lane)scroller.ScrollToVerticalOffset(Math.Max(0,top?lane.Top-2:lane.Top-SequencerTimeline.RulerHeight-60));}
   var t0=462000L;var t1=t0+8000;var tm=(t0+t1)/2;var startPose=w.FreePose;
   // ---- exposure punch on a recorded ultimate, keyed through the Look panel like a user
   var ult=match.Events.Where(e=>e.Kind==MatchEventKind.Ultimate&&(e.TimeMs+3000<t0||e.TimeMs-3000>t1+2000)).OrderBy(e=>Math.Abs(e.TimeMs-t0)).First();var u=ult.TimeMs;w.ShowPropertySection("look");
   var expo=look.FieldForChecks("CompositionExposure");var expoKey=look.Keys.ToggleForChecks("look.exposure");
   w.SeekTo(u-500);expoKey.ClickForChecks();Require(w.SceneKeys.Track("look.exposure") is {Keys.Count:1}&&expoKey.Mark==KeyMark.OnKey&&w.Dirty,"Clicking ◇ animates Exposure with a first key, marked as an ordinary authored key");
   w.SeekTo(u);Require(expo.TypeForChecks("1.5")&&w.SceneKeys.KeyAt("look.exposure",u)!.Value[0]==1.5&&RenderSettings.Composition.ExposureEv==0&&expoKey.Mark==KeyMark.OnKey&&expo.KeyState==KeyMark.OnKey,"Typing a value into an animated field keys it at the playhead and leaves the Look value alone");
   w.SeekTo(u+900);Require(expoKey.Mark==KeyMark.Outside&&expo.Value==1.5&&expo.KeyState==KeyMark.Between,"After the last key Exposure holds that key's value with an animated tint");expoKey.ClickForChecks();Require(w.SceneKeys.Track("look.exposure")!.Keys.Count==3&&expoKey.Mark==KeyMark.OnKey&&w.SceneKeys.KeyAt("look.exposure",u+900)!.Value[0]==1.5,"Clicking ◇ keys the held value shown there");Require(expo.TypeForChecks("0")&&w.SceneKeys.KeyAt("look.exposure",u+900)!.Value[0]==0,"An explicit return key closes the exposure punch");
   Require(w.SceneKeys.SetEase("look.exposure",u-500,SceneKeyEase.Linear)&&w.SceneKeys.SetEase("look.exposure",u,SceneKeyEase.EaseOut),"Keys take an ease from the key menu (linear attack, eased release)");
   w.SeekTo(u+200);Require(expo.KeyState==KeyMark.Between&&expo.Value>0&&expo.Value<1.5,"Between keys the Look page shows the animated value");
   w.SeekTo(u);w.Timeline.Fit(u-1500,u+1900);ShowLanes();await Shot("studio-look-exposure-punch");
   double[] punchTimes=[u-500,u-250,u,u+450,u+900];var punch=new List<double>();foreach(var t in punchTimes){var px=await View((long)t);punch.Add(Luma(px));if(t==u)Save(px,vw,vh,Path.Combine(root,"exposure-punch-2-ultimate.png"));if(t==u-500)Save(px,vw,vh,Path.Combine(root,"exposure-punch-1-before.png"));if(t==u+450)Save(px,vw,vh,Path.Combine(root,"exposure-punch-3-release.png"));}
   stats["ExposurePunch"]=new{Ultimate=new{ult.TimeMs,Player=match.Players[ult.Player].Label,ult.Label},Times=punchTimes,Luma=punch};
   Require(punch[1]>punch[0]&&punch[2]>punch[1]&&punch[2]>punch[3]&&punch[3]>punch[4],"The viewport brightens into the recorded ultimate and settles back");
   // rendered work area: every frame samples the keys; the proof records them
   RenderSettings.Video=false;RenderSettings.CustomFrameRate="10";w.Timeline.SetWorkArea(new ReplayWorkArea(u-500,u+900),true);var output=await w.RenderSequenceAsync(true,false);
   Require(output is not null&&File.Exists(Path.Combine(output,"proof.json")),"A work-area PNG sequence renders across the punch");
   var proof=JsonNode.Parse(File.ReadAllText(Path.Combine(output!,"proof.json")))!.AsObject();var frames=Directory.GetFiles(output!,"frame-*.png").Order().ToArray();var frameLuma=frames.Select(f=>Luma(LoadPng(f))).ToArray();
   var peak=Array.IndexOf(frameLuma,frameLuma.Max());var times=proof["FrameTimesMs"]!.AsArray().Select(n=>n!.GetValue<long>()).ToArray();
   stats["PunchRender"]=new{Frames=frames.Length,Luma=frameLuma,PeakAt=times[peak],Output=output};
   Require(proof["SceneKeys"] is JsonArray {Count:1}&&proof["SceneKeySampling"] is not null&&Math.Abs(times[peak]-u)<=100&&frameLuma[0]<frameLuma[peak]&&frameLuma[^1]<frameLuma[peak],"The rendered frames follow the punch (brightest at the ultimate) and the proof records the keys");w.ProgressOverlay.Hide();
   // ---- day to dusk (time-of-day looks keyed at two moments)
   w.ShowPropertySection("scene");
   {
    var preGate=RenderSettings.Composition;var gateOff=await View(t0);var warmKey=scene.Keys.ToggleForChecks("sun.warmth");warmKey.ClickForChecks();var gateOpened=RenderSettings.Composition.CustomLighting&&w.SceneKeys.IsAnimated("sun.warmth");var gateOn=await View(t0);
    double mean=0;for(var i=0;i<gateOff.Length;i+=4)mean+=(Math.Abs(gateOff[i]-gateOn[i])+Math.Abs(gateOff[i+1]-gateOn[i+1])+Math.Abs(gateOff[i+2]-gateOn[i+2]))/3d;mean/=gateOff.Length/4;
    stats["SunGateOpen"]=new{Note="Lit viewport at the same moment: recorded map sun vs. custom sun opened at the recorded sun (one key, no effect yet)",ChangedPixels=Changed(gateOff,gateOn),Pixels=gateOff.Length/4,MeanAbsRgb=mean,LumaRecorded=Luma(gateOff),LumaOpened=Luma(gateOn)};
    w.UndoAny();var closedAgain=!w.SceneKeys.IsAnimated("sun.warmth")&&RenderSettings.Composition==preGate;w.RedoAny();var openedAgain=RenderSettings.Composition.CustomLighting&&w.SceneKeys.IsAnimated("sun.warmth");w.UndoAny();
    Require(!preGate.CustomLighting&&gateOpened&&closedAgain&&openedAgain&&RenderSettings.Composition==preGate,"Edit › Undo of the first sun key also turns the custom sun it opened back off with the earlier values; Redo opens it again");
   }
   w.SeekTo(t0);Require(scene.Keys.KeyLook("Midday"),"Midday look keyed at the playhead");w.SeekTo(t1);Require(scene.Keys.KeyLook("Twilight"),"Twilight look keyed 8 s later");
   Require(w.SceneKeys.Tracks.Count==8&&w.SceneKeys.Tracks.All(t=>t.Keys.Any(k=>k.TimeMs==t0)&&t.Keys.Any(k=>k.TimeMs==t1))&&w.SceneKeys.Tracks.Where(t=>t.Property!="look.exposure").All(t=>t.Keys.Count==2),"Eight properties (sun, sky, fog, exposure, saturation) each have a day and a dusk key; Exposure keeps its punch keys too");
   Require(RenderSettings.Composition.CustomLighting&&RenderSettings.Composition.CustomFog&&RenderSettings.Composition.ExposureEv==0&&w.Dirty,"Keying turns the custom sun and fog on; the Look value itself is unchanged");
   w.SeekTo(tm);await Settle();var elevationField=scene.FieldForChecks("SceneSunElevation");var dayEl=w.SceneKeys.KeyAt("sun.elevation",t0)!.Value[0];
   Require(elevationField.Value<dayEl&&elevationField.Value>2&&elevationField.KeyState==KeyMark.Between&&scene.Keys.ToggleForChecks("sun.elevation").Mark==KeyMark.Between,"Between keys the Scene page shows the interpolated value with the animated tint");
   w.SeekTo(t0);Require(scene.Keys.ToggleForChecks("sun.elevation").Mark==KeyMark.OnKey&&elevationField.KeyState==KeyMark.OnKey&&elevationField.Value==dayEl,"On a key the toggle is filled and the field shows the key's value");
   w.SeekTo(t0-1000);Require(scene.Keys.ToggleForChecks("sun.elevation").Mark==KeyMark.Outside&&elevationField.KeyState==KeyMark.Between&&elevationField.Value==dayEl,"Before the first key the toggle has a dim outline and the animated field holds the first key's value");
   Require(w.Timeline.SceneLaneCountForChecks==8&&w.Timeline.SceneTimesForChecks.Contains(t0)&&w.Timeline.SceneTimesForChecks.Contains(t1),"The timeline shows a Scene keys lane with one lane per animated property");
   var day=await View(t0);var dusk=await View(t1);var between=await View(tm);var before=await View(t0-1000);
   Save(day,vw,vh,Path.Combine(root,"day-to-dusk-1-day.png"));Save(between,vw,vh,Path.Combine(root,"day-to-dusk-2-mid.png"));Save(dusk,vw,vh,Path.Combine(root,"day-to-dusk-3-dusk.png"));
   var lumas=new[]{Luma(before),Luma(day),Luma(between),Luma(dusk)};stats["DayToDusk"]=new{T0=t0,T1=t1,Luma=lumas,Warmth=new[]{Warmth(day),Warmth(between),Warmth(dusk)},ChangedDayDusk=Changed(day,dusk)};
   Require(lumas[1]>lumas[2]&&lumas[2]>lumas[3]&&Changed(day,dusk)>5000,"The live viewport darkens from day through the middle to dusk");
   w.SeekTo(tm);w.Timeline.Fit(t0-2000,t1+3000);ShowLanes();await Shot("studio-scene-day-to-dusk");
   // export paths sample the keys at each frame's time (raster)
   var frameMid=w.Current!;var keyedExport=await w.Gpu.CaptureExportFrameAsync(frameMid,640,360,CancellationToken.None);var explicitExport=await w.Gpu.CaptureExportFrameAsync(frameMid,640,360,CancellationToken.None,composition:RenderSettings.CompositionAt(frameMid.TimeMs));var baseExport=await w.Gpu.CaptureExportFrameAsync(frameMid,640,360,CancellationToken.None,composition:RenderSettings.Composition);
   Require(keyedExport.AsSpan().SequenceEqual(explicitExport)&&Changed(keyedExport,baseExport)>2000,"A raster export frame samples the keys at its own time (identical to the explicitly sampled grade, unlike the Scene value)");
   // traced
   var tracedDay=await w.Gpu.CapturePathTracedFrameAsync(w.Current! with{TimeMs=t0},400,225,24);var tracedDusk=await w.Gpu.CapturePathTracedFrameAsync(w.Current! with{TimeMs=t1},400,225,24);
   var tracedDuskExplicit=await w.Gpu.CapturePathTracedFrameAsync(w.Current! with{TimeMs=t1},400,225,24,composition:RenderSettings.CompositionAt(t1));
   Save(tracedDay,400,225,Path.Combine(root,"day-to-dusk-traced-day.png"));Save(tracedDusk,400,225,Path.Combine(root,"day-to-dusk-traced-dusk.png"));
   stats["DayToDuskTraced"]=new{Changed=Changed(tracedDay,tracedDusk),LumaDay=Luma(tracedDay),LumaDusk=Luma(tracedDusk),ExplicitDiff=Changed(tracedDusk,tracedDuskExplicit)};
   Require(Changed(tracedDay,tracedDusk)>5000&&Luma(tracedDay)>Luma(tracedDusk)&&Changed(tracedDusk,tracedDuskExplicit)<tracedDusk.Length/4/50,"The path tracer samples the keys at the frame's time too (dusk darker than day; same as the explicitly sampled grade)");
   // ---- rack focus from Jett to her victim (path traced depth of field)
   var jett=match.Kills.Where(k=>match.Players[k.Killer].AgentName=="Jett"&&match.Sample(k.Killer,k.TimeMs-1500) is {Alive:true}&&match.Sample(k.Victim,k.TimeMs-1500) is {Alive:true}).OrderBy(k=>Math.Abs(k.TimeMs-t0)).FirstOrDefault()??match.Kills.First();
   var kt=jett.TimeMs-200;var a0=kt-700;var ja=MatchData.TagAnchorCm(match.Sample(jett.Killer,a0)!.Value);var va=MatchData.TagAnchorCm(match.Sample(jett.Victim,kt)!.Value);var toVictim=va-ja;toVictim.Normalize();var side=Vector3D.CrossProduct(toVictim,new Vector3D(0,0,1));side.Normalize();
   var cam=ja-toVictim*260+side*90+new Vector3D(0,0,30);var camPose=ReynaKitVerification.LookAt(cam,ja+(va-ja)*.35,50);
   var near=(ja-cam).Length;var far=(va-cam).Length;w.SelectTab(0);w.SetFreePoseForChecks(camPose);
   var lens=look;var dofOn=Find<CheckBox>(lens).First(c=>c.Name=="CompositionDepthOfField");var autoBox=Find<CheckBox>(lens).First(c=>c.Name=="CompositionAutoFocus");dofOn.IsChecked=true;autoBox.IsChecked=false;
   var aperture=look.FieldForChecks("CompositionAperture");Require(aperture.TypeForChecks("1.4")&&!RenderSettings.Composition.AutoFocus&&RenderSettings.Composition.DepthOfField,"Depth of field on with manual focus");
   var focus=look.FieldForChecks("CompositionFocusDistance");var focusKey=look.Keys.ToggleForChecks("lens.focus");
   w.SeekTo(a0);Require(focus.TypeForChecks((near/100).ToString("0.00",System.Globalization.CultureInfo.InvariantCulture)),"Focus set on Jett");focusKey.ClickForChecks();
   w.SeekTo(kt);Require(focus.TypeForChecks((far/100).ToString("0.00",System.Globalization.CultureInfo.InvariantCulture))&&w.SceneKeys.Track("lens.focus") is {Keys.Count:2},"Rack: focus keyed on Jett, then on her victim");
   var nearShot=await w.Gpu.CapturePathTracedFrameAsync(w.Current! with{TimeMs=a0},480,270,48);var nearFocus=w.Gpu.TraceFocusCm;var midShot=await w.Gpu.CapturePathTracedFrameAsync(w.Current! with{TimeMs=(a0+kt)/2},480,270,48);var midFocus=w.Gpu.TraceFocusCm;var farShot=await w.Gpu.CapturePathTracedFrameAsync(w.Current! with{TimeMs=kt},480,270,48);var farFocus=w.Gpu.TraceFocusCm;
   Save(nearShot,480,270,Path.Combine(root,"rack-focus-1-jett.png"));Save(midShot,480,270,Path.Combine(root,"rack-focus-2-mid.png"));Save(farShot,480,270,Path.Combine(root,"rack-focus-3-victim.png"));
   var keyedNear=w.SceneKeys.KeyAt("lens.focus",a0)!.Value[0];var keyedFar=w.SceneKeys.KeyAt("lens.focus",kt)!.Value[0];
   stats["RackFocus"]=new{Kill=new{jett.TimeMs,Killer=match.Players[jett.Killer].Label,Victim=match.Players[jett.Victim].Label},NearCm=near,FarCm=far,TracerFocusCm=new[]{nearFocus,midFocus,farFocus},Changed=Changed(nearShot,farShot)};
   Require(Near(nearFocus,keyedNear,.01)&&Near(farFocus,keyedFar,.01)&&midFocus>nearFocus&&midFocus<farFocus&&Changed(nearShot,farShot)>1500,"The path tracer focuses at the keyed distance of each frame (Jett, between, her victim)");
   w.SeekTo((a0+kt)/2);w.Timeline.Fit(a0-1500,kt+1500);w.ShowSceneProperty("lens.focus");ShowLanes();await Shot("studio-look-rack-focus");
   // ---- timeline: retime all keys at a moment; refused collisions keep the keys
   var before2=w.SceneKeys.Tracks.Sum(t=>t.Keys.Count);w.Timeline.DragSceneKeyForChecks(null,t1,t1+1000);
   Require(w.SceneKeys.Tracks.Where(t=>t.Property is not ("look.exposure" or "lens.focus")).All(t=>t.Keys[^1].TimeMs==t1+1000)&&w.SceneKeys.Tracks.Sum(t=>t.Keys.Count)==before2,"Dragging a Scene keys diamond retimes every key at that moment");
   w.Timeline.DragSceneKeyForChecks("look.exposure",u,u-500);Require(w.SceneKeys.KeyAt("look.exposure",u) is not null&&w.StatusText.Contains("already has a key",StringComparison.Ordinal),"Dragging onto another key of the same property is refused");
   // ---- undo order: campath and scene-key edits undo in the order made
   var campathKeys=w.Editor.Active.Keys.Count;w.SeekTo(t0+500);w.AddKey();Require(w.Editor.Active.Keys.Count==campathKeys+1,"A campath key is added");w.SeekTo(t0+600);w.Dispatch(KeyAction.KeyScene);var keyedAll=w.SceneKeys.Tracks.All(t=>t.Keys.Any(k=>k.TimeMs==t0+600));
   Require(keyedAll&&Keybinds.Describe(KeyAction.KeyScene)=="Ctrl+K","Ctrl+K (rebindable) keys every animated property at the playhead");
   w.UndoAny();Require(w.SceneKeys.Tracks.All(t=>t.Keys.All(k=>k.TimeMs!=t0+600))&&w.Editor.Active.Keys.Count==campathKeys+1,"Undo first removes the scene keys (the latest edit)");
   w.UndoAny();Require(w.Editor.Active.Keys.Count==campathKeys,"then the campath key");w.RedoAny();w.RedoAny();Require(w.Editor.Active.Keys.Count==campathKeys+1&&w.SceneKeys.Tracks.All(t=>t.Keys.Any(k=>k.TimeMs==t0+600)),"Redo restores both in order");
   w.UndoAny();w.UndoAny();
   System.Windows.Input.Keyboard.ClearFocus();w.SeekTo(t0+700);var campathBefore=w.Editor.Active.Keys.Count;var ctrlK=w.KeyDownForChecks(System.Windows.Input.Key.K,System.Windows.Input.ModifierKeys.Control);
   var ctrlKeyed=w.SceneKeys.Tracks.All(t=>t.Keys.Any(k=>k.TimeMs==t0+700))&&w.Editor.Active.Keys.Count==campathBefore;w.UndoAny();var plainK=w.KeyDownForChecks(System.Windows.Input.Key.K,System.Windows.Input.ModifierKeys.None);
   var plainKeyed=w.Editor.Active.Keys.Count==campathBefore+1&&w.SceneKeys.Tracks.All(t=>t.Keys.All(k=>k.TimeMs!=t0+700));w.UndoAny();
   Require(ctrlK&&ctrlKeyed&&plainK&&plainKeyed&&Keybinds.Fired(System.Windows.Input.Key.K,System.Windows.Input.ModifierKeys.Control).SequenceEqual([KeyAction.KeyScene])&&w.Editor.Active.Keys.Count==campathBefore,
    "Through the studio's key handler Ctrl+K keys only the scene properties and K alone adds only a campath key");
   // ---- save and reopen
   var exported=SceneKeyTracks.Signature(w.SceneKeys.Tracks);Require(w.SaveProject(),"Project saves");var saved=CineProjectStore.Read(session.PathName);
   Require(saved.SceneKeys is {Count:9}&&SceneKeyTracks.Signature(saved.SceneKeys)==exported&&!Encoding.UTF8.GetString(initialBytes).Contains("SceneKeys",StringComparison.Ordinal),"The saved project carries the scene keys (the original, unkeyed file had none)");
   w.SwitchTo(store.Open(session.PathName,match.DurationMs));Require(SceneKeyTracks.Signature(w.SceneKeys.Tracks)==exported&&!w.SceneKeys.CanUndo&&!w.Dirty&&w.Timeline.SceneLaneCountForChecks==9,"Reopening restores every key and lane (with a fresh undo history)");
   // ---- cancelled drags (right-click or Esc) leave nothing behind: no value, key, undo step or unsaved change
   var escSource=PresentationSource.FromVisual(w)!;void Esc(){w.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,escSource,0,System.Windows.Input.Key.Escape){RoutedEvent=System.Windows.Input.Keyboard.PreviewKeyDownEvent});}
   w.SeekTo(tm);var cancelKeys=SceneKeyTracks.Signature(w.SceneKeys.Tracks);var cancelOrder=w.UndoOrderForChecks;var cancelLook=RenderSettings.Composition;var expoShown=expo.Value;
   var active=expo.DragActiveForChecks([expoShown+.4,expoShown+.8,expoShown+1.2]);var keyedMidDrag=w.SceneKeys.KeyAt("look.exposure",tm) is not null&&w.Dirty;Esc();
   Require(active&&keyedMidDrag&&!DragCancel.Active&&SceneKeyTracks.Signature(w.SceneKeys.Tracks)==cancelKeys&&w.UndoOrderForChecks==cancelOrder&&!w.Dirty&&Near(expo.Value,expoShown)&&RenderSettings.Composition==cancelLook&&w.StatusText.Contains("cancelled",StringComparison.Ordinal),
    "Esc during a drag on an animated field removes the key it was making: no key, undo step or unsaved change remains");
   var bloom=look.FieldForChecks("CompositionBloom");bloom.DragForChecks([.5,.9],true);
   Require(RenderSettings.Composition==cancelLook&&bloom.Value==cancelLook.Bloom&&!w.SceneKeys.IsAnimated("look.bloom")&&!w.Dirty,"Right-click during a drag on a plain Look field puts its value back");
   var sunMap=Find<SunPlacementMap>(scene).Single();sunMap.DragForChecks([(20,30),(40,35)],true);var fogPicker=Find<ColorField>(scene).Single(c=>c.Name=="SceneFogColour");fogPicker.PickForChecks([Color.FromRgb(200,40,40),Color.FromRgb(40,200,40)],true);
   Require(SceneKeyTracks.Signature(w.SceneKeys.Tracks)==cancelKeys&&RenderSettings.Composition==cancelLook&&w.UndoOrderForChecks==cancelOrder&&!w.Dirty,"Cancelling a sun-map drag (keyed elevation, plain direction) or a fog colour pick restores the sun, the fog and their keys");
   w.Timeline.HoldSceneDragForChecks(null,t0,t0+700);var holding=w.Timeline.DraggingForChecks;Esc();
   Require(holding&&!w.Timeline.DraggingForChecks&&!w.Timeline.LeftUpForChecks(t0+700)&&SceneKeyTracks.Signature(w.SceneKeys.Tracks)==cancelKeys&&!w.Dirty,"Esc during a timeline key drag leaves every key where it was");
   var area=w.Timeline.WorkArea;var trimTo=area.StartMs+(area.EndMs-area.StartMs)/2;w.Timeline.Fit(area.StartMs-1000,area.EndMs+1000);var holdX=w.Timeline.XForChecks(area.StartMs);w.Timeline.HoldWorkStartForChecks(trimTo);var held=new{Area=w.Timeline.WorkArea,Project=w.Project.WorkArea,Dragging=w.Timeline.DraggingForChecks,w.Dirty,DragActive=DragCancel.Active};var trimmed=w.Timeline.WorkArea.StartMs==trimTo&&w.Project.WorkArea==w.Timeline.WorkArea&&w.Dirty;Esc();
   stats["WorkAreaCancel"]=new{Area=area,TrimTo=trimTo,HoldX=holdX,View=new[]{w.Timeline.ViewStart,w.Timeline.ViewEnd},Held=held,After=w.Timeline.WorkArea,Project=w.Project.WorkArea,w.Dirty,Dragging=w.Timeline.DraggingForChecks,Status=w.StatusText};
   Require(trimmed&&!w.Timeline.DraggingForChecks&&w.Timeline.WorkArea==area&&w.Project.WorkArea==area&&!w.Dirty,"After reopening, a work-area trim reaches the open project; Esc during the trim puts it back and leaves the project saved");
   expo.DragForChecks([expoShown+.6],false);Require(w.SceneKeys.KeyAt("look.exposure",tm) is not null&&w.Dirty&&w.UndoOrderForChecks.Undo==cancelOrder.Undo+1,"A released drag still keys the property (one undo step)");w.UndoAny();
   Require(SceneKeyTracks.Signature(w.SceneKeys.Tracks)==cancelKeys,"and Undo removes it");
   {
    w.Timeline.Fit(t0-2000,t1+3000);w.SeekTo(t0+500);w.AddKey();var pressKeys=w.Editor.Active.Keys.Count;var pressScene=SceneKeyTracks.Signature(w.SceneKeys.Tracks);var pressTime=w.TimeMs;
    bool PressThenRightClick(string lane,long ms){var r=w.Timeline.LaneForChecks(lane)!.Value;var p=new Point(w.Timeline.XForChecks(ms),r.Top+r.Height/2);var pressed=w.Timeline.PressForChecks(p)&&w.Timeline.PressPendingForChecks;var withdrawn=w.Timeline.RightClickForChecks(p)&&!w.Timeline.DraggingForChecks&&!DragCancel.Active;return pressed&&withdrawn&&!w.Timeline.LeftUpForChecks(ms);}
    var dirtyBeforePress=w.Dirty;var campathPress=PressThenRightClick("Keys",t0+500);var dirtyAfterCampath=w.Dirty;var scenePress=PressThenRightClick("Scene",t0);
    stats["PressRightClick"]=new{DirtyBefore=dirtyBeforePress,CampathPress=campathPress,DirtyAfterCampathPress=dirtyAfterCampath,ScenePress=scenePress,DirtyAfterScenePress=w.Dirty,Status=w.StatusText};
    Require(dirtyBeforePress&&campathPress&&dirtyAfterCampath&&scenePress&&w.Dirty&&w.Editor.Active.Keys.Count==pressKeys&&SceneKeyTracks.Signature(w.SceneKeys.Tracks)==pressScene&&w.TimeMs==pressTime,
     "Unsaved project: pressing a campath key or a scene key and right-clicking before it moves withdraws the press (no click, nothing changed) and the project stays unsaved");
    w.UndoAny();
   }
   async Task<(double PanelMs,double Advanced,double Gpu)> PlaybackCost()
   {
    var sw=System.Diagnostics.Stopwatch.StartNew();for(var i=0;i<60;i++){w.Composition.Refresh();w.SceneEnvironment.Refresh();}var panelMs=sw.Elapsed.TotalMilliseconds/60;
    w.SeekTo(t0-1000);await Settle();var f0=w.PlaybackFramesForChecks;var g0=w.Gpu.RenderCallbacks;var clock=System.Diagnostics.Stopwatch.StartNew();w.TogglePlay();await Task.Delay(3000);w.TogglePlay();var secs=clock.Elapsed.TotalSeconds;
    return (panelMs,(w.PlaybackFramesForChecks-f0)/secs,(w.Gpu.RenderCallbacks-g0)/secs);
   }
   var keyedCost=await PlaybackCost();
   // ---- no keys: frames identical to the Scene value
   w.SceneKeys.RemoveAll();await Settle();var plainCost=await PlaybackCost();
   stats["PlaybackCost"]=new{Note="Off-screen studio, 3 s of 1x playback from 1 s before the day keys; panel time = Scene + Look page refresh (what every playback frame adds while anything is animated)",WithKeys=new{PanelRefreshMs=keyedCost.PanelMs,AdvancedPerSecond=keyedCost.Advanced,GpuFramesPerSecond=keyedCost.Gpu},WithoutKeys=new{PanelRefreshMs=plainCost.PanelMs,AdvancedPerSecond=plainCost.Advanced,GpuFramesPerSecond=plainCost.Gpu}};
   Require(keyedCost.Advanced>0&&plainCost.Advanced>0&&!w.IsPlaying,"Playback runs with and without keys; its frame rates and the per-frame panel refresh cost are recorded");var frame=w.Current!;Require(ReferenceEquals(RenderSettings.CompositionAt(frame.TimeMs),RenderSettings.Composition),"With nothing animated every renderer gets the Scene/Look object itself");
   var plainExport=await w.Gpu.CaptureExportFrameAsync(frame,640,360,CancellationToken.None);var plainExplicit=await w.Gpu.CaptureExportFrameAsync(frame,640,360,CancellationToken.None,composition:RenderSettings.Composition);
   Require(plainExport.AsSpan().SequenceEqual(plainExplicit)&&w.Timeline.SceneLaneCountForChecks==0,"Without keys an export frame is byte-identical to the Scene/Look grade and the lane is gone");
   w.UndoAny();Require(w.SceneKeys.Tracks.Count==9,"Remove all is undoable");
   w.SetFreePoseForChecks(startPose);w.ShowPropertySection("scene");w.SeekTo(tm);w.Timeline.Fit(t0-2000,t1+3000);ShowLanes(true);await Shot("studio-timeline-scene-lanes");
   // ---- resets act on the Scene/Look values and never add keys; keys behind a switch a reset turns off are dimmed and say why
   void Click(DependencyObject panel,string name)=>Find<Button>(panel).Single(x=>x.Name==name).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
   var resetKeys=SceneKeyTracks.Signature(w.SceneKeys.Tracks);Click(scene,"SceneFogSectionReset");var fogToggle=scene.Keys.ToggleForChecks("fog.density");
   Require(SceneKeyTracks.Signature(w.SceneKeys.Tracks)==resetKeys&&!RenderSettings.Composition.CustomFog&&fogToggle.Gated&&(fogToggle.ToolTip as string??"").Contains("Custom fog is off",StringComparison.Ordinal)&&w.Timeline.SceneLaneGatedForChecks("fog.density"),
    "Reset fog returns to the map's own fog without adding keys; the fog keys stay, dimmed on the timeline, and ◇ says why");
   Click(scene,"SceneSunSectionReset");Click(look,"CompositionReset");
   Require(SceneKeyTracks.Signature(w.SceneKeys.Tracks)==resetKeys&&!RenderSettings.Composition.CustomLighting&&w.Timeline.SceneLaneGatedForChecks("sun.elevation")&&!w.Timeline.SceneLaneGatedForChecks("look.exposure"),"Reset sun and Reset look add no keys either; the sun keys wait behind the custom sun switch");
   // ---- combined undo: each history keeps 100 steps; entries whose step was dropped are skipped, so Undo reaches the other history at once
   w.SeekTo(t0+400);var undoCampath=w.Editor.Active.Keys.Count;w.AddKey();for(var i=0;i<SceneKeyEditor.UndoLimit+20;i++)w.SceneKeys.Put([("look.vignette",[(i%50)/100d])],t0+(i%2)*3000);
   for(var i=0;i<SceneKeyEditor.UndoLimit;i++)w.UndoAny();var sceneDrained=!w.SceneKeys.CanUndo;w.UndoAny();
   Require(sceneDrained&&w.Editor.Active.Keys.Count==undoCampath,$"After more than {SceneKeyEditor.UndoLimit} scene-key edits, Undo goes on to the campath key made before them (no 'Nothing to undo' in between)");
   passed=true;
  }
  catch(Exception error){failure=error.ToString();throw;}
  finally
  {
   File.WriteAllText(Path.Combine(root,"scene-keys.json"),JsonSerializer.Serialize(new{Passed=passed,Checks=checks.Count,Names=checks,Failure=failure,Stats=stats,Screenshots=shots},new JsonSerializerOptions{WriteIndented=true}));
   w?.AbortOpen();
  }
 }
}
