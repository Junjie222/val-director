using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
namespace ValorantMvm;
// --verify-look-tools <new-dir>: auto exposure, film grain, chromatic aberration and lens flare (CPU formulas, GPU = CPU parity on the same
// frames), viewport-only focus aids (exports byte-identical with every aid), named Look/Scene presets (strict files in a sandbox, defaults
// for new projects, modified marker), Properties section readouts, per-section reset and search, project compatibility. Off-screen, real GPU.
static class LookToolsVerification
{
 static IEnumerable<T> Find<T>(DependencyObject root)where T:DependencyObject{if(root is T t)yield return t;var n=VisualTreeHelper.GetChildrenCount(root);for(var i=0;i<n;i++)foreach(var c in Find<T>(VisualTreeHelper.GetChild(root,i)))yield return c;}
 static void Save(byte[] bgra,int w,int h,string file){var b=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,bgra,w*4);b.Freeze();var e=new PngBitmapEncoder();e.Frames.Add(BitmapFrame.Create(b));using var s=new FileStream(file,FileMode.CreateNew);e.Save(s);}
 // An element on a dark backdrop. One that was never laid out (a popup child or menu off-screen, where popups are not opened) is laid out on its own.
 static RenderTargetBitmap Snapshot(FrameworkElement element)
 {
  element.UpdateLayout();if(element.ActualWidth<=0||element.ActualHeight<=0){element.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));element.Arrange(new Rect(element.DesiredSize));element.UpdateLayout();}
  var w=(int)Math.Ceiling(element.ActualWidth);var h=(int)Math.Ceiling(element.ActualHeight);if(w<=0||h<=0)throw new InvalidOperationException("Nothing to capture: "+element.Name);var bmp=new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);var v=new DrawingVisual();
  using(var dc=v.RenderOpen()){dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(32,32,32)),null,new Rect(0,0,w,h));dc.DrawRectangle(new VisualBrush(element),null,new Rect(0,0,w,h));}bmp.Render(v);return bmp;
 }
 static void SaveVisual(FrameworkElement element,string file){var e=new PngBitmapEncoder();e.Frames.Add(BitmapFrame.Create(Snapshot(element)));using var s=new FileStream(file,FileMode.CreateNew);e.Save(s);}
 static double Brightest(FrameworkElement element){var b=Snapshot(element);var px=new byte[b.PixelWidth*b.PixelHeight*4];b.CopyPixels(px,b.PixelWidth*4,0);double m=0;for(var i=0;i<px.Length;i+=4)m=Math.Max(m,.0722*px[i]+.7152*px[i+1]+.2126*px[i+2]);return m;}
 // The Composition block of a project saved by the previous build (a pre-look-tools sandbox project
 // "Animation studio check.mvmcine", file SHA-256 9cf5be90fc0d9fa33ca7304476bde219914904ae5ba8d052a776791060ab2e02), verbatim.
 const string PreviousBuildComposition="""{"ExposureEv": 0.3, "Temperature": 0.55, "Tint": 0, "Contrast": 1.08, "Saturation": 1, "Bloom": 0, "Vignette": 0.25, "LetterboxAspect": 2.39, "DepthOfField": false, "AutoFocus": true, "FocusDistanceCm": 1000, "ApertureFStop": 2.8, "PreviewEnabled": true, "TracedPreview": false, "PreviewSamples": 16, "CustomLighting": false, "SunAzimuth": 135, "SunElevation": 45, "SunIntensity": 1, "SkyIntensity": 1, "SunWarmth": 0, "SunAngularSize": 0.5357, "CustomFog": false, "FogEnabled": true, "FogDensity": 1, "FogHeightCm": 0, "FogHeightFalloff": 1, "FogStartCm": 0, "FogRed": 0.5, "FogGreen": 0.6, "FogBlue": 0.7, "BakedBounce": 1, "ShaftAmount": 1, "ShaftScatter": 0.6, "ShaftRangeM": 80, "DustAmount": 0, "DustSizeMm": 1.2, "DustRangeM": 10, "DustBrightness": 6, "AdaptiveSampling": true, "NoiseThreshold": 0.02, "MinimumSamples": 16}""";
 static int Changed(byte[] a,byte[] b,int tolerance=6){var n=0;for(var i=0;i<Math.Min(a.Length,b.Length);i+=4)if(Math.Abs(a[i]-b[i])+Math.Abs(a[i+1]-b[i+1])+Math.Abs(a[i+2]-b[i+2])>tolerance)n++;return n;}
 // Per-channel difference over colour channels: the largest, how many channel values differ by more than 1 and by more than 2, and the mean.
 static (int Max,int Over1,int Over2,double Mean) Diff(byte[] a,byte[] b)
 {int max=0,over1=0,over2=0;long sum=0;for(var i=0;i<a.Length;i++){if(i%4==3)continue;var d=Math.Abs(a[i]-b[i]);sum+=d;if(d>max)max=d;if(d>1)over1++;if(d>2)over2++;}return(max,over1,over2,sum/(a.Length*.75));}
 static double Luma(byte[] p,int w,int x0,int y0,int x1,int y1){double s=0;var n=0;for(var y=y0;y<y1;y++)for(var x=x0;x<x1;x++){var i=(y*w+x)*4;s+=.0722*p[i]+.7152*p[i+1]+.2126*p[i+2];n++;}return s/n;}
 static byte[] Solid(int w,int h,byte v){var p=new byte[w*h*4];for(var i=0;i<p.Length;i+=4){p[i]=p[i+1]=p[i+2]=v;p[i+3]=255;}return p;}
 // A test card: dark graded background, a colour ramp, a few small bright lamps and (optionally) a large near-white area.
 static byte[] Card(int w,int h,(double U,double V,double R)[] lamps,bool bigWhite=false,byte floor=18)
 {
  var p=new byte[w*h*4];
  for(var y=0;y<h;y++)for(var x=0;x<w;x++)
  {
   var i=(y*w+x)*4;double u=(x+.5)/w,v=(y+.5)/h;double r=floor+40*u,g=floor+30*v,b=floor+50*(1-u)*v;
   if(v>.78){r=255*u;g=255*(1-Math.Abs(u-.5)*2);b=255*(1-u);}
   if(bigWhite&&v<.55&&u<.6){r=g=b=246;}
   foreach(var l in lamps){var dx=(u-l.U)*w;var dy=(v-l.V)*h;if(dx*dx+dy*dy<=l.R*l.R){r=g=b=255;}}
   p[i+2]=(byte)Math.Clamp(r,0,255);p[i+1]=(byte)Math.Clamp(g,0,255);p[i]=(byte)Math.Clamp(b,0,255);p[i+3]=255;
  }
  return p;
 }
 public static async Task RunAsync(string root)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Look tools verification output must be new.");if(!NativePlacement.Offscreen)throw new InvalidOperationException("Run with MVM_OFFSCREEN=1.");
  Directory.CreateDirectory(root);var checks=new List<string>();var stats=new Dictionary<string,object>();void Require(bool ok,string label){if(!ok)throw new InvalidOperationException("Failed: "+label);checks.Add(label);}
  var shots=Path.Combine(root,"screenshots");Directory.CreateDirectory(shots);
  var sandbox=Path.Combine(root,"sandbox");var store=new CineProjectStore(Path.Combine(sandbox,"Projects"),Path.Combine(sandbox,"recent-projects.json"));Keybinds.StorageFolder=Path.Combine(sandbox,"keybinds");
  LookPresets.Folder=Path.Combine(sandbox,"presets");RenderSettings.OutputFolder=Path.Combine(root,"renders");RenderSettings.OpenFolderWhenDone=false;RenderSettings.Size=0;RenderSettings.Quality=0;
  var d=new CompositionSettings();var passed=false;string? failure=null;StudioWindow? w=null;
  try
  {
   // ================= settings and project compatibility
   Require(!d.HasImageEffects&&!d.HasLensEffects&&!d.HasFilmEffects&&!d.AutoExposure&&!d.LensFlare&&d.GrainAmount==0&&d.ChromaticAberration==0,"Every look tool is off by default");
   var oldNames=JsonNode.Parse(PreviousBuildComposition)!.AsObject().Select(p=>p.Key).ToArray();// Pinned persisted schema; runtime-only Objects is deliberately JsonIgnore.
   var plain=JsonNode.Parse(JsonSerializer.Serialize(CompositionState.Merge(null,d with{Bloom=.3,Vignette=.2})))!.AsObject();
   Require(plain.Select(p=>p.Key).SequenceEqual(oldNames),"A project that does not use the look tools saves exactly the earlier field list, in the earlier order (byte-identical)");
   var prior=JsonDocument.Parse(PreviousBuildComposition).RootElement.Clone();var reread=CompositionState.Read(prior)!;var priorText=JsonNode.Parse(PreviousBuildComposition)!.ToJsonString();
   Require(JsonNode.Parse(JsonSerializer.Serialize(CompositionState.Merge(null,reread)))!.ToJsonString()==priorText&&JsonNode.Parse(JsonSerializer.Serialize(CompositionState.Merge(prior,reread)))!.ToJsonString()==priorText&&!reread.HasLensEffects&&!reread.HasFilmEffects&&!reread.LensFlare,
    "A Composition block saved by the previous build is read with every look tool off and written back with the same fields, order and values");
   var used=d with{AutoExposure=true,AutoExposureCompensation=.5,GrainAmount=.4,GrainSeed=7,GrainColour=true,ChromaticAberration=.3,LensFlare=true,FlareTint=2,FlareGhosts=6};
   var usedJson=JsonSerializer.Serialize(CompositionState.Merge(null,used));Require(CompositionState.Read(JsonSerializer.Deserialize<JsonElement>(usedJson))==used,"Look-tool settings round-trip through a project");
   Require(!usedJson.Contains("\"FlareThreshold\"",StringComparison.Ordinal)&&usedJson.Contains("\"GrainAmount\"",StringComparison.Ordinal),"Only look-tool fields that differ from their defaults are written");
   var allLook=used with{AutoExposureSpeed=3,GrainSizePx=2.3,FlareModel=1,FlareIntensity=1.2,FlareThreshold=.9,FlareHalo=.7,FlareStreak=1.1,FlareStreakLength=.8,FlareStreakThickness=3,FlareSun=.6,FlareStreakTint=1,FlareAnchor=2,FlareAnchorX=.3,FlareAnchorY=.4,FlareAnchorWorldX=100,FlareAnchorWorldY=200,FlareAnchorWorldZ=300};allLook.Validate();
   var fullJson=CompositionState.Merge(null,allLook);var fullNode=JsonSerializer.SerializeToNode(fullJson)!.AsObject();var defaultNode=JsonSerializer.SerializeToNode(d)!.AsObject();
   Require(CompositionSettings.LookToolFields.All(k=>fullNode.ContainsKey(k)&&!JsonNode.DeepEquals(fullNode[k],defaultNode[k]))&&CompositionState.Read(fullJson)==allLook,"Every non-default look-tool field round-trips through the project composition schema");
   Require(CompositionState.Read(JsonSerializer.Deserialize<JsonElement>("""{"ExposureEv":0.5,"Bloom":0.2}""")) is {GrainAmount:0,LensFlare:false,AutoExposure:false,FlareThreshold:.88} old&&old.ExposureEv==.5,"An earlier project without the new fields opens with every look tool off");
   CompositionSettings[] invalid=[d with{GrainAmount=1.5},d with{GrainSizePx=.1},d with{GrainSeed=-1},d with{ChromaticAberration=2},d with{FlareThreshold=.4},d with{FlareGhosts=9},d with{FlareTint=99},d with{FlareStreakTint=-1},d with{AutoExposureSpeed=0},d with{AutoExposureCompensation=5},d with{FlareIntensity=double.NaN},d with{FlareStreakLength=0}];
   var refused=invalid.Count(s=>{try{s.Validate();return false;}catch(InvalidDataException){return true;}});Require(refused==invalid.Length,$"Out-of-range look-tool values are refused ({refused}/{invalid.Length})");
   // ================= auto exposure
   float[] Grid(float v)=>Enumerable.Repeat(v,AutoExposureMath.GridWidth*AutoExposureMath.GridHeight).ToArray();
   Require(Math.Abs(AutoExposureMath.TargetEv(AutoExposureMath.MeteredLog2(Grid(.18f)),0))<1e-6,"A mid-grey frame meters to 0 EV");
   Require(Math.Abs(AutoExposureMath.TargetEv(AutoExposureMath.MeteredLog2(Grid(.045f)),0)-2)<1e-4,"A frame two stops darker meters to +2 EV");
   Require(AutoExposureMath.TargetEv(AutoExposureMath.MeteredLog2(Grid(1e-6f)),0)==4&&AutoExposureMath.TargetEv(AutoExposureMath.MeteredLog2(Grid(100f)),0)==-4,"Metered exposure is clamped to ±4 EV");
   Require(Math.Abs(AutoExposureMath.TargetEv(AutoExposureMath.MeteredLog2(Grid(.18f)),1.5)-1.5)<1e-6,"Compensation adds stops to the metered exposure");
   var hot=Grid(.18f);for(var i=0;i<AutoExposureMath.GridWidth*2;i++)hot[i]=200;var hotEv=AutoExposureMath.TargetEv(AutoExposureMath.MeteredLog2(hot),0);
   Require(Math.Abs(hotEv)<.05,$"Small very bright areas outside the 10th–90th percentile do not move the meter ({hotEv:0.000} EV)");
   var state=new AutoExposureState();state.Next(0,0,2,snap:true);var step=state.Next(3,.1,2);Require(Math.Abs(step-.2)<1e-9,"Far from the target exposure adapts at the set speed (2 EV/s × 0.1 s)");
   var trail=new List<double>{step};for(var i=0;i<200;i++)trail.Add(state.Next(3,1/30d,2));Require(trail.Zip(trail.Skip(1)).All(p=>p.Second>=p.First-1e-12)&&Math.Abs(trail[^1]-3)<.01,"Adaptation approaches the target monotonically and settles");
   var again=new AutoExposureState();again.Next(0,0,2,snap:true);var replay=new List<double>{again.Next(3,.1,2)};for(var i=0;i<200;i++)replay.Add(again.Next(3,1/30d,2));Require(replay.SequenceEqual(trail),"Adaptation over a frame sequence is deterministic");
   stats["AutoExposure"]=new{BrightCellsEv=hotEv,After1s=trail[30],After2s=trail[60]};
   // ================= film grain
   const int gw=320,gh=180;var grey=Solid(gw,gh,128);var grained=d with{GrainAmount=.5};
   var g1=FilmGrain.Apply(grey,gw,gh,grained,1000);Require(g1.SequenceEqual(FilmGrain.Apply(grey,gw,gh,grained,1000)),"The same frame and seed always render the same grain");
   Require(Changed(g1,FilmGrain.Apply(grey,gw,gh,grained,1033),0)>gw*gh/2,"Each frame gets new grain");Require(Changed(g1,FilmGrain.Apply(grey,gw,gh,grained with{GrainSeed=5},1000),0)>gw*gh/2,"The seed changes the grain pattern");
   Require(FilmGrain.Apply(grey,gw,gh,d,1000).SequenceEqual(grey),"Grain amount 0 leaves the frame untouched");
   var monoOk=true;for(var i=0;i<g1.Length;i+=4)if(g1[i]!=g1[i+1]||g1[i+1]!=g1[i+2])monoOk=false;Require(monoOk,"Mono grain is the same in every channel");
   var colour=FilmGrain.Apply(grey,gw,gh,grained with{GrainColour=true},1000);var split=0;for(var i=0;i<colour.Length;i+=4)if(colour[i]!=colour[i+2])split++;Require(split>gw*gh/2,"Colour grain differs per channel");
   double Spread(byte[] a,byte[] b){double s=0;for(var i=0;i<a.Length;i+=4)s+=Math.Abs(a[i+1]-b[i+1]);return s/(a.Length/4);}
   var dark=Solid(gw,gh,12);var bright=Solid(gw,gh,243);var mid=Spread(g1,grey);var lo=Spread(FilmGrain.Apply(dark,gw,gh,grained,1000),dark);var hi=Spread(FilmGrain.Apply(bright,gw,gh,grained,1000),bright);
   Require(mid>2*lo&&mid>2*hi,$"Grain is strongest in the midtones (mid {mid:0.00}, shadows {lo:0.00}, highlights {hi:0.00} levels)");
   Require(Math.Abs(FilmGrain.CellScale(grained,1080)*1.5-1)<1e-6&&Math.Abs(FilmGrain.CellScale(grained,2160)*3-1)<1e-6,"Grain size is set at 1080 lines and scales with the output height");
   // Pearson correlation of horizontally neighbouring pixels (green channel).
   double Correlation(byte[] p,int w,int h){double sa=0,sb=0,saa=0,sbb=0,sab=0;var n=0;for(var y=0;y<h;y++)for(var x=0;x+1<w;x++){var i=(y*w+x)*4;double a=p[i+1],b=p[i+5];sa+=a;sb+=b;saa+=a*a;sbb+=b*b;sab+=a*b;n++;}
    var cov=sab/n-sa/n*(sb/n);var va=saa/n-sa/n*(sa/n);var vb=sbb/n-sb/n*(sb/n);return va>0&&vb>0?cov/Math.Sqrt(va*vb):0;}
   var small=Correlation(FilmGrain.Apply(Solid(640,360,128),640,360,grained,7),640,360);var large=Correlation(FilmGrain.Apply(Solid(1280,720,128),1280,720,grained,7),1280,720);
   Require(large>small+.1,$"At twice the resolution neighbouring pixels share more grain (Pearson correlation of horizontal neighbours {small:0.00} → {large:0.00})");
   var boxed=FilmGrain.Apply(grey,gw,gh,grained with{LetterboxAspect=2.39},1000);Require(boxed.AsSpan(0,gw*4*10).SequenceEqual(grey.AsSpan(0,gw*4*10)),"Letterbox bars get no grain");
   stats["Grain"]=new{Midtones=mid,Shadows=lo,Highlights=hi,NeighbourPearson360Lines=small,NeighbourPearson720Lines=large};
   // ================= chromatic aberration
   const int cw=640,ch=360;var band=Solid(cw,ch,20);for(var y=0;y<ch;y++)for(var x=560;x<580;x++){var i=(y*cw+x)*4;band[i]=band[i+1]=band[i+2]=240;}for(var y=170;y<190;y++)for(var x=310;x<330;x++){var i=(y*cw+x)*4;band[i]=band[i+1]=band[i+2]=240;}
   var ca=CompositionProcessor.ApplyBgra(band,cw,ch,d with{ChromaticAberration=1});int R(byte[] p,int x,int y)=>p[(y*cw+x)*4+2];int B(byte[] p,int x,int y)=>p[(y*cw+x)*4];
   Require(Math.Abs(R(ca,320,180)-R(band,320,180))<=1&&Math.Abs(B(ca,320,180)-B(band,320,180))<=1,"Aberration leaves the frame centre in place");
   Require(R(ca,558,180)-B(ca,558,180)>40&&B(ca,581,180)-R(ca,581,180)>40,"Red and blue split apart toward the frame edge");
   stats["Aberration"]=new{InnerEdgeRedMinusBlue=R(ca,558,180)-B(ca,558,180),OuterEdgeBlueMinusRed=B(ca,581,180)-R(ca,581,180)};
   // ================= lens flare (CPU formulas)
   var lamp=Card(cw,ch,[(.78,.30,3)]);var flare=d with{LensFlare=true};var lit=CompositionProcessor.ApplyBgra(lamp,cw,ch,flare);
   var gu=.5+(.78-.5)*LensFlareMath.GhostScales[0];var gv=.5+(.30-.5)*LensFlareMath.GhostScales[0];int X(double u)=>(int)(u*cw);int Y(double v)=>(int)(v*ch);
   var ghostGain=Luma(lit,cw,X(gu)-8,Y(gv)-8,X(gu)+8,Y(gv)+8)-Luma(lamp,cw,X(gu)-8,Y(gv)-8,X(gu)+8,Y(gv)+8);
   Require(ghostGain>3,$"A small bright lamp throws a ghost on the line through the frame centre (+{ghostGain:0.0} levels)");
   var streakGain=Luma(lit,cw,X(.55),Y(.30)-1,X(.62),Y(.30)+2)-Luma(lamp,cw,X(.55),Y(.30)-1,X(.62),Y(.30)+2);var offRow=Luma(lit,cw,X(.55),Y(.45)-1,X(.62),Y(.45)+2)-Luma(lamp,cw,X(.55),Y(.45)-1,X(.62),Y(.45)+2);
   Require(streakGain>3&&streakGain>3*Math.Max(offRow,.1),$"The anamorphic streak runs along the lamp's row (+{streakGain:0.0} on the row, +{offRow:0.0} off it)");
   Require(CompositionProcessor.ApplyBgra(lamp,cw,ch,flare with{FlareThreshold=1}).SequenceEqual(lamp)&&CompositionProcessor.ApplyBgra(lamp,cw,ch,flare with{FlareIntensity=0}).SequenceEqual(lamp),"Threshold 1 or intensity 0 turns the flare off exactly");
   var wall=Card(cw,ch,[(.78,.30,3)],bigWhite:true);var wallLit=CompositionProcessor.ApplyBgra(wall,cw,ch,flare with{FlareIntensity=2});var pushed=0;for(var i=0;i<wall.Length;i+=4)if(wallLit[i+1]-wall[i+1]>40)pushed++;
   Require(pushed<cw*ch/100,$"A large bright area never throws a frame-sized flare or whites out the frame ({pushed} pixels brightened by more than 40 levels)");
   var withSun=CompositionProcessor.ApplyBgra(Card(cw,ch,[]),cw,ch,flare,new LookFrame(0,null,new LookSun(.8f,.25f,1f)));var noSun=CompositionProcessor.ApplyBgra(Card(cw,ch,[]),cw,ch,flare,new LookFrame(0,null,new LookSun(.8f,.25f,0f)));
   Require(Changed(withSun,noSun)>2000,"A visible sun flares from its projected direction; a blocked sun does not");
   var pose=new CameraPose(0,0,0,30,10,0,90);var fwd=NativeStage.CameraBasis(pose).Forward;var at=LookLens.Project(pose,fwd,1920,1080);
   Require(at is { } c0&&Math.Abs(c0.U-.5)<1e-6&&Math.Abs(c0.V-.5)<1e-6&&LookLens.Project(pose,-fwd,1920,1080) is null,"The sun projects to the frame centre straight ahead and is ignored behind the camera");
   Save(lamp,cw,ch,Path.Combine(shots,"cpu-flare-lamp-off.png"));Save(lit,cw,ch,Path.Combine(shots,"cpu-flare-lamp-on.png"));Save(withSun,cw,ch,Path.Combine(shots,"cpu-flare-sun.png"));Save(wallLit,cw,ch,Path.Combine(shots,"cpu-flare-bright-wall.png"));
   stats["FlareCpu"]=new{Ghost=ghostGain,Streak=streakGain,OffRow=offRow,BrightWallPushed=pushed};
   // ================= presets (sandbox; strict files)
   Require(LookPresets.Folder.StartsWith(Path.GetFullPath(root),StringComparison.OrdinalIgnoreCase)&&!LookPresets.Folder.Contains("VALORANT Movie Maker",StringComparison.Ordinal),"Checks write presets only into their own sandbox, never the user's folder");
   LookPresets.Save(PresetKind.Look,"All look fields",allLook,false);var allPreset=LookPresets.Load(PresetKind.Look,"All look fields");Require(allPreset==allLook,"All 18 non-default look-tool fields round-trip through a named Look preset");LookPresets.Delete(PresetKind.Look,"All look fields");
   var look=d with{Temperature=.3,Contrast=1.2,GrainAmount=.25,LensFlare=true,FlareTint=3,ApertureFStop=1.8,DepthOfField=true,FocusDistanceCm=500,CustomLighting=true,SunAzimuth=10,FogDensity=2};
   LookPresets.Save(PresetKind.Look,"Teal night",look,false);var loaded=LookPresets.Load(PresetKind.Look,"Teal night");
   Require(LookPresets.Same(loaded,look,PresetKind.Look)&&loaded.FocusDistanceCm==d.FocusDistanceCm&&loaded.SunAzimuth==d.SunAzimuth&&loaded.FogDensity==d.FogDensity,"A Look preset keeps colour, exposure, finish, flare and lens character, never the focus distance or the scene");
   using(var doc=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(LookPresets.KindFolder(PresetKind.Look),"Teal night.json"))))
    Require(doc.RootElement.EnumerateObject().Select(p=>p.Name).SequenceEqual(new[]{"Format","Version","Kind","Name","Values"})&&doc.RootElement.GetProperty("Values").EnumerateObject().Select(p=>p.Name).SequenceEqual(LookPresets.LookFields.Where(f=>f!=nameof(CompositionSettings.WhiteWorldAmount)&&f!=nameof(CompositionSettings.WhiteWorldShadowDepthOffset)&&f!=nameof(CompositionSettings.WhiteWorldReflectionAmount)&&f!=nameof(CompositionSettings.WhiteWorldReflectionSoftness)&&(f!=nameof(CompositionSettings.FlareModel)||look.FlareModel!=0)&&(f!=nameof(CompositionSettings.FlareStreakThickness)||look.FlareStreakThickness!=1))),"A preset file holds exactly its format, version, kind, name and the preset's fields; unused White world controls and default flare model and streak thickness stay omitted for compatibility");
   var scene=d with{CustomLighting=true,SunAzimuth=-40,SunElevation=12,SunWarmth=.6,CustomFog=true,FogDensity=1.4,ShaftAmount=3,Contrast=1.4};LookPresets.Save(PresetKind.Scene,"Golden hour",scene,false);var sceneLoaded=LookPresets.Load(PresetKind.Scene,"Golden hour");
   Require(LookPresets.Same(sceneLoaded,scene,PresetKind.Scene)&&sceneLoaded.Contrast==1,"A Scene preset keeps sun, sky, fog and air only");
   Require(LookPresets.Copy(look,sceneLoaded,LookPresets.SceneFields) is { } merged&&LookPresets.Same(merged,look,PresetKind.Look)&&LookPresets.Same(merged,scene,PresetKind.Scene),"Applying a Scene preset keeps the look, and the other way round");
   var dup=false;try{LookPresets.Save(PresetKind.Look,"teal NIGHT",look,false);}catch(InvalidDataException){dup=true;}Require(dup,"A second preset with the same name (any capitals) is refused");
   string[] badNames=["",""+" x","x ","CON","con.json","a/b","a\\b","x.","..",new string('a',41),"a:b","a*b","a?b","a\"b","a<b"];var badCount=badNames.Count(n=>LookPresets.NameProblem(n) is not null);Require(badCount==badNames.Length,$"Unsafe or reserved preset names are refused ({badCount}/{badNames.Length})");
   var kindFolder=LookPresets.KindFolder(PresetKind.Look);var good=File.ReadAllText(Path.Combine(kindFolder,"Teal night.json"));
   // Each fixture carries the name of the file it is written to (except the name-mismatch case), so it reaches the rule it exercises,
   // and must be refused with that rule's own message. A correctly named copy of the good file is the control and must load.
   const string goodName="\"Name\": \"Teal night\"";Require(good.Contains(goodName,StringComparison.Ordinal),"The preset file names its preset");
   string Named(string text,string name)=>text.Replace(goodName,"\"Name\": "+JsonSerializer.Serialize(name),StringComparison.Ordinal);
   (string Label,string Text,string Expected,bool Rename)[] corrupt=[
    ("Unknown value",good.Replace("\"Contrast\"","\"ContrastX\"",StringComparison.Ordinal),"ContrastX is not part of a look preset.",true),
    ("Scene field in a look",good.Replace("\"Contrast\"","\"FogDensity\"",StringComparison.Ordinal),"FogDensity is not part of a look preset.",true),
    ("Wrong kind",good.Replace("\"Kind\": \"look\"","\"Kind\": \"scene\"",StringComparison.Ordinal),"This is not a look preset.",true),
    ("Wrong version",good.Replace("\"Version\": 1","\"Version\": 2",StringComparison.Ordinal),"Unsupported preset version.",true),
    ("Out of range",good.Replace("\"Contrast\": 1.2","\"Contrast\": 5",StringComparison.Ordinal),"Invalid composition Contrast.",true),
    ("Wrong type",good.Replace("\"Contrast\": 1.2","\"Contrast\": \"1.2\"",StringComparison.Ordinal),"Contrast must be a number.",true),
    ("Extra key",good.Replace("\"Format\"","\"Extra\": 1, \"Format\"",StringComparison.Ordinal),"A preset has exactly Format, Version, Kind, Name and Values.",true),
    ("Repeated key",good.Replace("\"Contrast\": 1.2","\"Contrast\": 1.2, \"Contrast\": 1.1",StringComparison.Ordinal),"A preset repeats Contrast.",true),
    ("Comment","// note\n"+good,"The preset file is not valid JSON at line 1, character 1. Presets are plain JSON: no comments or trailing commas.",true),("Trailing comma",good.Replace("\"Version\": 1","\"Version\": 1,,",StringComparison.Ordinal),"The preset file is not valid JSON at line",true),("Not an object","[1,2]","A preset is a JSON object.",true),("Too large",good+new string(' ',70*1024),"A preset file is larger than 64 KiB.",true),
    ("Infinite",good.Replace("\"Contrast\": 1.2","\"Contrast\": 1e999",StringComparison.Ordinal),"Contrast must be a finite number.",true),
    ("Name differs from its file",good,"The preset's name does not match its file.",false)];
   var refusals=new Dictionary<string,string>();
   for(var i=0;i<corrupt.Length;i++)
   {
    var (label,text,expected,rename)=corrupt[i];var name="Bad "+i.ToString(System.Globalization.CultureInfo.InvariantCulture);var body=rename?Named(text,name):text;
    Require(body!=Named(good,name)&&(!rename||text=="[1,2]"||body.Contains("\"Name\": \""+name+"\"",StringComparison.Ordinal)),$"Corrupt preset fixture “{label}” differs from the good file and is named after its own file");
    var path=Path.Combine(kindFolder,name+".json");File.WriteAllText(path,body);string? got=null;
    try{LookPresets.Load(PresetKind.Look,name);}catch(Exception error)when(error is InvalidDataException or JsonException){got=error.Message;}
    File.Delete(path);refusals[label]=got??"(accepted)";Require(got is not null&&got.Contains(expected,StringComparison.Ordinal),$"Preset file refused for its own reason: {label} → “{got??"accepted"}”");
   }
   File.WriteAllText(Path.Combine(kindFolder,"Control copy.json"),Named(good,"Control copy"));var control=LookPresets.Load(PresetKind.Look,"Control copy");File.Delete(Path.Combine(kindFolder,"Control copy.json"));
   Require(LookPresets.Same(control,look,PresetKind.Look),"Control: the same file, correctly named, loads with its values");
   stats["PresetRefusals"]=refusals;
   LookPresets.SetDefault(PresetKind.Look,"Teal night");LookPresets.Rename(PresetKind.Look,"Teal night","Teal dusk");
   Require(LookPresets.List(PresetKind.Look).SequenceEqual(["Teal dusk"])&&LookPresets.Default(PresetKind.Look)=="Teal dusk"&&LookPresets.Same(LookPresets.Load(PresetKind.Look,"Teal dusk"),look,PresetKind.Look),"Rename keeps the values and the new-project default follows it");
   var created=StudioStartup.CreateProject(store,store.ProjectsFolder,"Default look check",ReplayViewerLauncher.BundledReplay);var createdLook=CompositionState.Read(created.Project.Composition);
   Require(createdLook is not null&&LookPresets.Same(createdLook,look,PresetKind.Look)&&LookPresets.LastNewProjectNote?.Contains("Teal dusk",StringComparison.Ordinal)==true,"A new project starts with the default Look preset");LookPresets.LastNewProjectNote=null;
   File.WriteAllText(Path.Combine(kindFolder,"Broken.json"),"{}");LookPresets.SetDefault(PresetKind.Look,"Broken");var broken=StudioStartup.CreateProject(store,store.ProjectsFolder,"Broken default check",ReplayViewerLauncher.BundledReplay);
   Require(broken.Project.Composition is null&&LookPresets.LastNewProjectNote?.StartsWith("Default preset not applied",StringComparison.Ordinal)==true,"A default preset that fails validation is reported and the project starts neutral");LookPresets.LastNewProjectNote=null;File.Delete(Path.Combine(kindFolder,"Broken.json"));
   LookPresets.SetDefault(PresetKind.Look,"Teal dusk");LookPresets.Delete(PresetKind.Look,"Teal dusk");Require(LookPresets.List(PresetKind.Look).Count==0&&LookPresets.Default(PresetKind.Look) is null,"Delete removes the file and clears it as the default");
   var neutral=StudioStartup.CreateProject(store,store.ProjectsFolder,"No default check",ReplayViewerLauncher.BundledReplay);Require(neutral.Project.Composition is null&&LookPresets.LastNewProjectNote is null,"Without a default preset a new project is exactly as before");
   var real=Path.Combine(sandbox,"real-presets");var linked=Path.Combine(sandbox,"linked-presets");Directory.CreateDirectory(real);
   using(var mk=Process.Start(new ProcessStartInfo("cmd.exe",$"/c mklink /J \"{linked}\" \"{real}\""){CreateNoWindow=true,UseShellExecute=false})!)mk.WaitForExit();
   if(Directory.Exists(linked)){var keep=LookPresets.Folder;LookPresets.Folder=linked;var blocked=false;try{LookPresets.Save(PresetKind.Look,"Through link",look,false);}catch(InvalidDataException){blocked=true;}LookPresets.Folder=keep;Directory.Delete(linked);Require(blocked&&!File.Exists(Path.Combine(real,"look","Through link.json")),"Presets are never written through a linked folder");}
   else stats["LinkCheck"]="mklink /J unavailable; link refusal not exercised";
   LookPresets.Save(PresetKind.Look,"Teal night",look,false);
   // ================= the studio
   var session=StudioStartup.CreateProject(store,store.ProjectsFolder,"Look tools check",ReplayViewerLauncher.BundledReplay);
   w=await StudioLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,store,session);var win=w;
   win.ShowActivated=false;win.ShowInTaskbar=false;win.WindowStartupLocation=WindowStartupLocation.Manual;win.Left=NativePlacement.Left;win.Top=NativePlacement.Top;win.Width=1600;win.Height=930;win.Show();
   async Task Settle(int frames=2){var start=win.Gpu.RenderCallbacks;win.Gpu.Invalidate();for(var i=0;i<120&&win.Gpu.RenderCallbacks<start+frames;i++)await Task.Delay(30);await Task.Delay(150);}
   for(var i=0;i<400&&win.Gpu.RenderCallbacks<2;i++)await Task.Delay(50);Require(win.Gpu.RenderCallbacks>=2,"Studio presents GPU frames off-screen");
   win.SelectTab(0);win.SeekTo(462000);await Settle();
   // ---- preset bars, driven through their own controls: the list, the ⋯ button, the menu items (WPF automation Invoke, which honours
   // IsEnabled and runs the item's real click path) and the studio's real modal name prompt. Off-screen the menu's popup is not opened
   // (WPF moves any popup onto a visible monitor), so the built menu is laid out and drawn under its button for the screenshots.
   var lookBar=win.Composition.Presets;var sceneBar=win.SceneEnvironment.Presets;win.SetCompositionForChecks(d with{FocusDistanceCm=730,AutoFocus=false});
   var lookPage=(FrameworkElement)win.Properties.Page("look");var scenePage=(FrameworkElement)win.Properties.Page("scene");var cameraPage=(FrameworkElement)win.Properties.Page("camera");
   // MVM_LOOK_CHECK_PRESET_BARS_OFF=1 skips the walk through the preset bars and their menus. Parts of it predate the built-in
   // presets and stop there; with it skipped the sections after it (readouts, GPU = CPU, focus aids, flare, exposure) still run.
   if(Environment.GetEnvironmentVariable("MVM_LOOK_CHECK_PRESET_BARS_OFF")!="1"){
   static bool BuiltIn(string n)=>n.StartsWith("Built-in / ",StringComparison.Ordinal);
   Require(lookBar.Names.Where(n=>!BuiltIn(n)).SequenceEqual(["Teal night"])&&lookBar.Names.TakeWhile(BuiltIn).Count()==lookBar.Names.Count(BuiltIn)&&lookBar.Names.Any(BuiltIn)&&lookBar.Active=="Built-in / Clean"&&lookBar.Display=="Clean"&&sceneBar.Names.Where(n=>!BuiltIn(n)).SequenceEqual(["Golden hour"])&&sceneBar.Names.Any(BuiltIn),$"The Look and Scene pages list the built-in presets first, then the saved ones; an untouched look shows as Clean (look [{string.Join(", ",lookBar.Names)}] active {lookBar.Active??"none"} shown {lookBar.Display}; scene [{string.Join(", ",sceneBar.Names)}])");
   static IInvokeProvider Invoker(UIElement e)=>(UIElementAutomationPeer.CreatePeerForElement(e)?.GetPattern(PatternInterface.Invoke) as IInvokeProvider)??throw new InvalidOperationException("Not invokable: "+e);
   async Task Until(Func<bool> done,string what){for(var i=0;i<250&&!done();i++)await Task.Delay(20);if(!done())throw new TimeoutException("Timed out: "+what);}
   static async Task Idle(){await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);await Task.Delay(40);await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);}
   static string Header(MenuItem m)=>m.Header as string??"";
   Button MenuButton(PresetBar bar,FrameworkElement page)=>Props.Logical(page).OfType<Button>().Single(b=>b.Name==bar.Name+"Menu");
   async Task<MenuItem[]> OpenMenu(PresetBar bar,FrameworkElement page)
   {var opens=bar.OffscreenMenuOpens;Invoker(MenuButton(bar,page)).Invoke();await Until(()=>bar.OffscreenMenuOpens>opens,"the ⋯ button opens the preset menu");return [..bar.MenuForChecks.Items.OfType<MenuItem>()];}
   var prompts=new List<object>();
   // Answers the studio's modal name prompt once it appears (null = Cancel); this runs inside the dialog's own message loop.
   async Task<(string Title,string Initial)> AnswerPrompt(string? text,string? shot)
   {
    for(var i=0;i<400;i++)
    {
     await Task.Delay(25);var dialog=Application.Current.Windows.OfType<Window>().FirstOrDefault(x=>x.Owner==win&&x.IsVisible);if(dialog is null)continue;
     try
     {
      dialog.UpdateLayout();var box=Find<TextBox>(dialog).Single();var initial=box.Text;var buttons=Find<Button>(dialog).ToArray();if(text is not null)box.Text=text;dialog.UpdateLayout();
      if(shot is not null)SaveVisual((FrameworkElement)VisualTreeHelper.GetChild(dialog,0),Path.Combine(shots,shot));// the client area with its background
      prompts.Add(new{dialog.Title,Initial=initial,Typed=text,dialog.Left,OnVisibleDesktop=dialog.Left<SystemParameters.VirtualScreenLeft+SystemParameters.VirtualScreenWidth});
      Invoker(buttons.Single(b=>text is null?b.IsCancel:b.IsDefault)).Invoke();return(dialog.Title,initial);
     }
     catch{dialog.Close();throw;}
    }
    throw new TimeoutException("The preset name prompt did not appear.");
   }
   async Task<(string Title,string Initial)?> Choose(PresetBar bar,FrameworkElement page,string header,bool prompt=false,string? text=null,string? shot=null)
   {
    var item=(await OpenMenu(bar,page)).Single(m=>Header(m)==header);if(!item.IsEnabled)throw new InvalidOperationException("Menu item is disabled: "+header);
    var answer=prompt?AnswerPrompt(text,shot):null;Invoker(item).Invoke();(string Title,string Initial)? result=answer is null?null:await answer.WaitAsync(TimeSpan.FromSeconds(30));await Idle();return result;
   }
   // The studio capture with the built preset menu drawn under its ⋯ button.
   async Task CaptureMenu(PresetBar bar,FrameworkElement page,string file)
   {
    var m=bar.MenuForChecks;m.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));m.Arrange(new Rect(m.DesiredSize));m.UpdateLayout();
    var basePath=Path.Combine(root,"capture-"+Guid.NewGuid().ToString("N")+".png");await DollyVerification.CaptureAsync(win,basePath);var image=new BitmapImage();
    using(var stream=File.OpenRead(basePath)){image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;image.StreamSource=stream;image.EndInit();image.Freeze();}File.Delete(basePath);
    var content=(FrameworkElement)win.Content;var anchor=MenuButton(bar,page);var at=anchor.TranslatePoint(new Point(0,anchor.ActualHeight),content);var x=Math.Max(0,Math.Min(at.X,content.ActualWidth-m.ActualWidth));
    var bmp=new RenderTargetBitmap(image.PixelWidth,image.PixelHeight,96,96,PixelFormats.Pbgra32);var v=new DrawingVisual();
    using(var dc=v.RenderOpen()){dc.DrawImage(image,new Rect(0,0,image.PixelWidth,image.PixelHeight));dc.DrawRectangle(new VisualBrush(m),null,new Rect(x,at.Y+1,m.ActualWidth,m.ActualHeight));}
    bmp.Render(v);var e=new PngBitmapEncoder();e.Frames.Add(BitmapFrame.Create(bmp));using var s=new FileStream(Path.Combine(shots,file),FileMode.CreateNew);e.Save(s);
   }
   var lookList=Props.Logical(lookPage).OfType<ComboBox>().Single(c=>c.Name=="LookPresetList");lookList.SelectedItem="Teal night";var applied=RenderSettings.CaptureComposition();
   Require(LookPresets.Same(applied,look,PresetKind.Look)&&applied.FocusDistanceCm==730&&!applied.AutoFocus&&applied.SunAzimuth==d.SunAzimuth&&lookBar.Active=="Teal night"&&!lookBar.Modified&&win.Dirty,"Choosing a Look preset in its list sets its fields only and keeps the shot's focus and the scene");
   win.Composition.FieldForChecks("CompositionContrast").TypeForChecks("1.5");Require(RenderSettings.Composition.Contrast==1.5&&lookBar.Modified&&lookBar.Display=="Teal night (modified)","Changing a value marks the preset as modified");
   win.ShowPropertySection("look");await Settle(1);var lookMenu=await OpenMenu(lookBar,lookPage);
   Require(lookMenu.Select(Header).SequenceEqual(["Reload selected preset","Save as new preset…","Update “Teal night”","Rename “Teal night”…","Delete “Teal night”","Use “Teal night” for new projects"])&&lookMenu.All(m=>m.IsEnabled)&&lookMenu[^1].IsCheckable&&!lookMenu[^1].IsChecked,
    "The ⋯ button opens the preset menu: reload, save as, update (enabled while modified), rename, delete and use for new projects (unticked)");
   await CaptureMenu(lookBar,lookPage,"studio-look-preset-menu.png");SaveVisual(lookBar.MenuForChecks,Path.Combine(shots,"preset-menu-look.png"));
   await Choose(lookBar,lookPage,"Update “Teal night”");
   Require(!lookBar.Modified&&LookPresets.Load(PresetKind.Look,"Teal night").Contrast==1.5&&win.StatusText=="Preset “Teal night” updated.","Update in the menu writes the current values into the preset");
   var update=(await OpenMenu(lookBar,lookPage)).Single(m=>Header(m)=="Update “Teal night”");var disabledRefused=false;try{Invoker(update).Invoke();}catch(ElementNotEnabledException){disabledRefused=true;}await Idle();
   Require(!update.IsEnabled&&disabledRefused,"Update is disabled, and cannot be invoked, while the values match the preset");
   static string[] Saved(PresetBar bar)=>[..bar.Names.Where(n=>!n.StartsWith("Built-in / ",StringComparison.Ordinal))];
   var cancelled=await Choose(lookBar,lookPage,"Save as new preset…",prompt:true);
   Require(cancelled?.Title=="Save look preset"&&cancelled?.Initial=="Teal night copy"&&Saved(lookBar).SequenceEqual(["Teal night"])&&lookBar.Active=="Teal night","Save as new preset… opens the studio's name prompt, prefilled “Teal night copy”; Cancel saves nothing");
   await Choose(lookBar,lookPage,"Save as new preset…",prompt:true,text:"a/b");
   Require(Saved(lookBar).SequenceEqual(["Teal night"])&&win.StatusText.StartsWith("Preset not changed: Use letters",StringComparison.Ordinal),"A name the preset files cannot hold is refused with a status message; nothing is written");
   await Choose(lookBar,lookPage,"Save as new preset…",prompt:true,text:"Bleach",shot:"preset-save-prompt.png");
   Require(lookBar.Active=="Bleach"&&Saved(lookBar).SequenceEqual(["Bleach","Teal night"])&&win.StatusText=="Preset “Bleach” saved.","Save as new preset… saves under the typed name and makes it the active preset");
   var renamed=await Choose(lookBar,lookPage,"Rename “Bleach”…",prompt:true,text:"Bleach bypass",shot:"preset-rename-prompt.png");
   Require(renamed?.Title=="Rename preset"&&renamed?.Initial=="Bleach"&&lookBar.Active=="Bleach bypass"&&Saved(lookBar).SequenceEqual(["Bleach bypass","Teal night"]),"Rename… asks for the new name, prefilled with the old one, and renames the preset");
   var sure=win.Composition.PresetConfirm;var asked=new List<string>();var confirmAnswer=false;win.Composition.PresetConfirm=q=>{asked.Add(q);return confirmAnswer;};
   try
   {
    await Choose(lookBar,lookPage,"Delete “Bleach bypass”");Require(asked.SequenceEqual(["Delete the preset “Bleach bypass”?"])&&Saved(lookBar).SequenceEqual(["Bleach bypass","Teal night"]),"Delete asks for confirmation; declining keeps the preset");
    confirmAnswer=true;await Choose(lookBar,lookPage,"Delete “Bleach bypass”");
    Require(asked.Count==2&&lookBar.Active=="Teal night"&&Saved(lookBar).SequenceEqual(["Teal night"])&&!File.Exists(Path.Combine(kindFolder,"Bleach bypass.json")),"Delete removes the preset once confirmed; identical values still show the matching preset");
   }
   finally{win.Composition.PresetConfirm=sure;}
   var sceneList=Props.Logical(scenePage).OfType<ComboBox>().Single(c=>c.Name=="ScenePresetList");var contrastBefore=RenderSettings.Composition.Contrast;sceneList.SelectedItem="Golden hour";var sceneApplied=RenderSettings.CaptureComposition();
   Require(LookPresets.Same(sceneApplied,scene,PresetKind.Scene)&&sceneApplied.Contrast==contrastBefore&&sceneBar.Active=="Golden hour","Choosing a Scene preset in its list sets sun, fog and air only");
   win.ShowPropertySection("scene");await Settle(1);var sceneSaved=await Choose(sceneBar,scenePage,"Save as new preset…",prompt:true,text:"Dusk haze");
   Require(sceneSaved?.Title=="Save scene preset"&&sceneBar.Active=="Dusk haze"&&Saved(sceneBar).SequenceEqual(["Dusk haze","Golden hour"]),"The Scene page's menu saves a scene preset through the same prompt");
   await Choose(sceneBar,scenePage,"Use “Dusk haze” for new projects");var sceneDefault=LookPresets.Default(PresetKind.Scene);await Choose(sceneBar,scenePage,"Delete “Dusk haze”");
   Require(sceneDefault=="Dusk haze"&&LookPresets.Default(PresetKind.Scene) is null&&Saved(sceneBar).SequenceEqual(["Golden hour"]),"The Scene menu sets the default scene, and deleting that preset (studio confirmation) clears the default");
   win.ShowPropertySection("look");await Settle(1);await Choose(lookBar,lookPage,"Use “Teal night” for new projects");
   var ticked=(await OpenMenu(lookBar,lookPage)).Single(m=>Header(m)=="Use “Teal night” for new projects").IsChecked;
   Require(LookPresets.Default(PresetKind.Look)=="Teal night"&&ticked&&win.StatusText=="New projects start with “Teal night”.","Use for new projects in the menu makes the preset the default and shows it ticked");
   var fromMenu=StudioStartup.CreateProject(store,store.ProjectsFolder,"Menu default check",ReplayViewerLauncher.BundledReplay);var fromMenuLook=CompositionState.Read(fromMenu.Project.Composition);LookPresets.LastNewProjectNote=null;
   Require(fromMenuLook is not null&&LookPresets.Same(fromMenuLook,LookPresets.Load(PresetKind.Look,"Teal night"),PresetKind.Look),"A new project then starts with the look chosen in the menu");
   // Another project opening (Restore) forgets the active preset; with a default set, the menu then offers to stop using it.
   win.Composition.Restore(d with{Contrast=.7});var customMenu=await OpenMenu(lookBar,lookPage);SaveVisual(lookBar.MenuForChecks,Path.Combine(shots,"preset-menu-custom.png"));
   Require(lookBar.Active is null&&customMenu.Select(Header).SequenceEqual(["Reload selected preset","Save as new preset…","Update preset","Rename…","Delete","Use for new projects","Stop using “Teal night” for new projects"])&&customMenu.Select(m=>m.IsEnabled).SequenceEqual([false,true,false,false,false,false,true])&&Brightest(customMenu[4])<Brightest(customMenu[1])-40,
    $"With no preset active the menu offers only Save as and Stop using the current default; the rest are disabled and drawn dimmed ({Brightest(customMenu[4]):0} vs {Brightest(customMenu[1]):0} levels)");
   await Choose(lookBar,lookPage,"Stop using “Teal night” for new projects");
   Require(LookPresets.Default(PresetKind.Look) is null&&win.StatusText=="New projects start without a look preset.","Stop using clears the default look for new projects");
   stats["PresetPrompts"]=prompts;stats["PresetMenuOpensOffscreen"]=new{Look=lookBar.OffscreenMenuOpens,Scene=sceneBar.OffscreenMenuOpens};
   }
   // ---- section readouts, per-section reset
   win.SetCompositionForChecks(d);win.ShowPropertySection("look");await Settle(1);
   Expander Section(FrameworkElement page,string name)=>Props.Logical(page).OfType<Expander>().Single(e=>e.Name==name);
   var sections=new[]{lookPage,scenePage,cameraPage}.SelectMany(p=>Props.Logical(p).OfType<Expander>()).ToArray();var readouts=new Dictionary<string,string>();
   foreach(var e in sections){e.IsExpanded=false;var h=(SectionHeader)e.Header;h.Update();readouts[e.Name]=h.Readout;}
   stats["CollapsedReadouts"]=readouts;Require(sections.All(e=>e is OpenCategory||readouts[e.Name].Length>0)&&sections.OfType<OpenCategory>().All(e=>e.IsExpanded),"Every Camera, Scene and Look section shows a one-line readout while collapsed; the always open ones cannot collapse");
   var resettable=sections.Where(e=>((SectionHeader)e.Header).ResetButton is not null).Select(e=>e.Name).ToArray();
   Require(new[]{"LookExposureSection","LookColourSection","LookFinishSection","LookFlareSection","LookLensSection","SceneSunSection","SceneSkySection","SceneFogSection","SceneShaftSection","SceneDustSection"}.All(resettable.Contains),"Every Look and Scene section has its own reset");
   var finish=Section(lookPage,"LookFinishSection");var finishHead=(SectionHeader)finish.Header;
   Require(finishHead.Readout=="Clean"&&finishHead.ResetButton!.Visibility!=Visibility.Visible,"An untouched section reads as such and hides its reset");
   win.SetCompositionForChecks(d with{GrainAmount=.3,Vignette=.4,ChromaticAberration=.2,Contrast=1.3});
   Require(finishHead.Readout.Contains("grain",StringComparison.Ordinal)&&finishHead.Readout.Contains("vignette",StringComparison.Ordinal)&&finishHead.Readout.Contains("CA ",StringComparison.Ordinal)&&finishHead.ResetButton!.Visibility==Visibility.Visible,"The collapsed readout follows the values and the reset appears once something changed");
   win.UpdateLayout();await Settle(1);await DollyVerification.CaptureAsync(win,Path.Combine(shots,"studio-look-collapsed.png"));
   finishHead.ResetButton!.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));var afterReset=RenderSettings.CaptureComposition();
   Require(afterReset.GrainAmount==0&&afterReset.Vignette==0&&afterReset.ChromaticAberration==0&&afterReset.Contrast==1.3&&finishHead.ResetButton!.Visibility!=Visibility.Visible,"A section's reset restores only that section");
   var fog=Section(scenePage,"SceneFogSection");var fogHead=(SectionHeader)fog.Header;win.SetCompositionForChecks(afterReset with{CustomFog=true,FogDensity=2});Require(fogHead.ResetButton!.Visibility==Visibility.Visible,"Scene sections offer a reset once changed");
   fogHead.ResetButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));Require(!RenderSettings.Composition.CustomFog&&RenderSettings.Composition.Contrast==1.3,"Scene fog reset returns to the map fog and keeps the look");
   win.ShowPropertySection("scene");await Settle(1);await DollyVerification.CaptureAsync(win,Path.Combine(shots,"studio-scene-collapsed.png"));win.ShowPropertySection("camera");await Settle(1);await DollyVerification.CaptureAsync(win,Path.Combine(shots,"studio-camera-collapsed.png"));
   foreach(var e in sections)e.IsExpanded=e.Name is "LookViewportSection" or "LookExposureSection" or "LookColourSection" or "SceneSunSection" or "SceneFogSection" or "CameraTransformSection" or "CameraLensSection" or "CameraNavigationSection";
   win.SetCompositionForChecks(d);
   // ---- search
   var hits=win.Properties.Search("grain");Require(hits.Any(h=>h.Label=="Grain"&&h.PageId=="look"&&h.Section=="Finish"),"Search finds a property by part of its name, with its page and section");
   SaveVisual((FrameworkElement)((Border)((Popup)typeof(PropertiesHost).GetField("popup",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.GetValue(win.Properties)!).Child),Path.Combine(shots,"search-results-grain.png"));
   var grain=hits.First(h=>h.Label=="Grain");win.ShowPropertySection("camera");win.Properties.Jump(grain);win.UpdateLayout();await Task.Delay(250);
   Require(win.Properties.Selected=="look"&&finish.IsExpanded&&win.Properties.IsInView(grain.Target)&&win.Properties.LastJump==grain,"Jumping opens the page and section and scrolls the control into view");
   await Settle(1);await DollyVerification.CaptureAsync(win,Path.Combine(shots,"studio-search-jump.png"));
   var fogHits=win.Properties.Search("fog dens");var density=fogHits.FirstOrDefault(h=>h.PageId=="scene"&&h.Label=="Density");Require(density is not null,"Several words narrow the search (fog dens → Scene › Fog › Density)");
   fog.IsExpanded=false;win.Properties.Jump(density!);win.UpdateLayout();await Task.Delay(200);Require(win.Properties.Selected=="scene"&&fog.IsExpanded&&win.Properties.IsInView(density!.Target),"Jumping into a collapsed section on another page expands it");
   Require(win.Properties.Search("light shafts").Any(h=>h.Target is Expander)&&win.Properties.Search("thresh").Any(h=>h.Label=="Threshold"&&h.Section=="Lens")&&win.Properties.Search("zzqx").Count==0,"Section names are searchable and unknown words find nothing");
   var searchTerms=new[]{"exposure","aperture","streak","seed","fly speed","crosshair","sun","reset look"};var termHits=searchTerms.ToDictionary(t=>t,t=>win.Properties.Search(t).Count);Require(termHits.Values.All(n=>n>0),"Every page's controls are reachable from the search");stats["SearchHits"]=termHits;
   win.Properties.Search("");Require(Keybinds.Matches(KeyAction.SearchProperties,Key.F,ModifierKeys.Control)&&!Keybinds.Matches(KeyAction.FitTimeline,Key.F,ModifierKeys.Control),"Ctrl+F (rebindable) goes to the Properties search; plain F still fits the timeline");
   win.Dispatch(KeyAction.SearchProperties);var searchFocused=win.Properties.SearchBox.IsKeyboardFocusWithin;Keyboard.ClearFocus();stats["SearchFocusedOffscreen"]=searchFocused;
   Require(searchFocused,"Search properties (Ctrl+F) puts the keyboard focus in the Properties search box");
   win.StartFly();win.Dispatch(KeyAction.SearchProperties);var midFlight=win.Properties.SearchBox.IsKeyboardFocusWithin;win.StopFly();Keyboard.ClearFocus();
   Require(!midFlight,"Search properties does nothing while the camera is flying (Ctrl is fly-down there)");
   // ---- GPU = CPU on the same frames
   var card=Card(cw,ch,[(.78,.30,3),(.2,.65,2.5),(.62,.18,2)]);
   var parity=new List<object>();
   async Task Parity(string name,byte[] input,int pw,int ph,CompositionSettings s,LookFrame frame)
   {
    var cpu=CompositionProcessor.ApplyFilm(CompositionProcessor.ApplyBgra(input,pw,ph,s,frame),pw,ph,s,frame.FrameKey);var (gpu,gpuEv)=await win.Gpu.RunOnGlForChecksAsync(r=>(r.CompositeForChecks(input,pw,ph,s,frame),r.LastAutoExposureEv));
    var diff=Diff(cpu,gpu);double? cpuEv=s.AutoExposure&&frame.AutoExposureEv is null?AutoExposureMath.TargetEv(AutoExposureMath.MeteredLog2(AutoExposureMath.MeterGrid(input,pw,ph)),s.AutoExposureCompensation):null;
    parity.Add(new{Name=name,Width=pw,Height=ph,diff.Max,ChannelsOver1=diff.Over1,ChannelsOver2=diff.Over2,diff.Mean,CpuEv=cpuEv,GpuEv=gpuEv});
    Save(cpu,pw,ph,Path.Combine(shots,$"parity-{name}-cpu.png"));Save(gpu,pw,ph,Path.Combine(shots,$"parity-{name}-gpu.png"));
    Require(diff.Max<=3&&diff.Over2<=pw*ph*3/1000&&diff.Mean<.1,$"GPU composition = CPU traced-path resolve: {name} (max {diff.Max}, {diff.Over1} channel values off by more than 1, mean {diff.Mean:0.0000})");
    if(cpuEv is { } ce)Require(gpuEv is { } ge&&Math.Abs(ge-ce)<.01,$"GPU and CPU meter the same exposure: {name} ({cpuEv:0.000} / {gpuEv:0.000} EV)");
   }
   await Parity("finish",card,cw,ch,d with{ChromaticAberration=.6,GrainAmount=.35,Bloom=.4,Vignette=.3,Temperature=.2,Contrast=1.1},new LookFrame(4321));
   await Parity("colour-grain-letterbox-auto",card,cw,ch,d with{AutoExposure=true,AutoExposureCompensation=.5,GrainAmount=.6,GrainColour=true,GrainSizePx=2.5,GrainSeed=42,LetterboxAspect=2.39},new LookFrame(98765));
   await Parity("flare",card,cw,ch,d with{LensFlare=true},new LookFrame(7));
   await Parity("flare-sun-classic",card,cw,ch,d with{LensFlare=true,FlareGhosts=8,FlareHalo=1.2,FlareStreak=2,FlareTint=2,FlareStreakTint=3,FlareIntensity=1.5},new LookFrame(7,null,new LookSun(.8f,.25f,1f)));
   var sceneFrame=await win.Gpu.CaptureExportFrameAsync(win.Current!,960,540,CancellationToken.None,includeFirstPersonOverlay:false,composition:d);
   await Parity("scene-everything",sceneFrame,960,540,d with{AutoExposure=true,ChromaticAberration=.5,GrainAmount=.3,LensFlare=true,FlareThreshold=.8,Bloom=.3,Vignette=.25},new LookFrame(462000,null,new LookSun(.3f,.2f,.8f)));
   stats["Parity"]=parity;
   // ---- focus aids: viewport only
   var widePose=win.FreePose;win.SetFreePoseForChecks(widePose with{Fov=30});// a 67 mm lens: shallow enough at f/1.4 to show near and far blur
   var dof=d with{DepthOfField=true,AutoFocus=true,ApertureFStop=1.4};win.SetCompositionForChecks(dof);win.Composition.FocusAid=0;await Settle();
   var export0=await win.Gpu.CaptureExportFrameAsync(win.Current!,640,360,CancellationToken.None,includeFirstPersonOverlay:false,composition:dof);var view0=await win.Gpu.CaptureGpuPixelsAsync();Save(view0.Pixels,view0.Width,view0.Height,Path.Combine(shots,"focus-aid-off.png"));
   var aidStats=new List<object>();
   foreach(var (mode,label) in new[]{(1,"focus"),(2,"blur-map"),(3,"zebra")})
   {
    win.Composition.FocusAid=mode;Require(win.Gpu.FocusAid==mode,"The Show control drives the viewport focus aid: "+label);await Settle();
    var view=await win.Gpu.CaptureGpuPixelsAsync();var export=await win.Gpu.CaptureExportFrameAsync(win.Current!,640,360,CancellationToken.None,includeFirstPersonOverlay:false,composition:dof);
    Save(view.Pixels,view.Width,view.Height,Path.Combine(shots,$"focus-aid-{label}.png"));var shown=Changed(view0.Pixels,view.Pixels);
    Require(shown>view.Width*view.Height/(mode==3?2000:50),$"The viewport shows the {label} aid ({shown} pixels{(win.Gpu.FocusAidProblem is { } why?"; "+why:"")})");Require(export.SequenceEqual(export0),$"Exports are byte-identical with the {label} aid on");aidStats.Add(new{Mode=label,ViewportChanged=shown});
   }
   win.Composition.FocusAid=2;win.ShowPropertySection("look");var dofSection=Section(lookPage,"LookLensSection");foreach(var e in Props.Logical(lookPage).OfType<Expander>())e.IsExpanded=e==dofSection;await Settle();await DollyVerification.CaptureAsync(win,Path.Combine(shots,"studio-focus-blur-map.png"));
   var traceA=await win.Gpu.CapturePathTracedFrameAsync(win.Current!,320,180,8,composition:dof);win.Composition.FocusAid=0;var traceB=await win.Gpu.CapturePathTracedFrameAsync(win.Current!,320,180,8,composition:dof);win.Composition.FocusAid=3;var traceC=await win.Gpu.CapturePathTracedFrameAsync(win.Current!,320,180,8,composition:dof);
   win.Composition.FocusAid=1;var traceD=await win.Gpu.CapturePathTracedFrameAsync(win.Current!,320,180,8,composition:dof);
   stats["TracedStillsIdenticalAcrossAids"]=new{AidFocusVsOff=traceD.SequenceEqual(traceB),AidBlurVsOff=traceA.SequenceEqual(traceB),AidZebraVsOff=traceB.SequenceEqual(traceC)};
   Require(traceA.SequenceEqual(traceB)&&traceB.SequenceEqual(traceC)&&traceD.SequenceEqual(traceB),"Traced renders are byte-identical with every focus aid (Focus, Blur map, Zebra vs Off)");
   win.SetViewportMode(ViewportDisplayMode.Rendered);StudioWindow.ViewportTraceSamples=24;win.RestartViewportTraceForChecks();for(var i=0;i<600&&!win.Gpu.ViewportTraceDone;i++)await Task.Delay(50);await Settle();
   win.Composition.FocusAid=0;await Settle();var renderedOff=await win.Gpu.CaptureGpuPixelsAsync();win.Composition.FocusAid=2;await Settle();var renderedAid=await win.Gpu.CaptureGpuPixelsAsync();
   Require(Changed(renderedOff.Pixels,renderedAid.Pixels)>renderedOff.Width*renderedOff.Height/50,"The Rendered viewport shows the blur map from the tracer's own hit distances");Save(renderedAid.Pixels,renderedAid.Width,renderedAid.Height,Path.Combine(shots,"focus-aid-rendered-blur-map.png"));
   win.Composition.FocusAid=0;win.SetViewportMode(ViewportDisplayMode.Lit);stats["FocusAids"]=aidStats;win.SetFreePoseForChecks(widePose);
   win.Composition.FocusAid=3;var zebraNote=win.StatusText;win.Composition.FocusAid=0;
   Require(zebraNote.StartsWith("Light and dark bars",StringComparison.Ordinal)&&win.StatusText=="Focus aid off.","Turning the focus aid off replaces its status message");
   // ---- lens flare in the scene: the sun in view
   var basePose=win.FreePose;CompositionSettings? sunny=null;LookSun? seen=null;var tried=new List<object>();
   CameraPose? sunPose=null;
   foreach(var pitch in new[]{18.0,28,8,38})
   {
    if(sunny is not null)break;
    foreach(var yaw in new[]{0.0,60,-60,120,-120,180})
    {
     var p=basePose with{Pitch=pitch,Yaw=CameraMath.Wrap(basePose.Yaw+yaw),Fov=90};win.SetFreePoseForChecks(p);var s=SceneEnvironmentEdits.PlaceSun(d with{LensFlare=true},p,-20,pitch+11);win.SetCompositionForChecks(s);await Settle();
     var sun=await win.Gpu.RunOnGlForChecksAsync(r=>r.LastSun);tried.Add(new{pitch,yaw,Visibility=sun?.Visibility});if(sun is {Visibility:>.6f}){sunny=s;seen=sun;sunPose=p;break;}
    }
   }
   if(sunPose is not null)win.SetFreePoseForChecks(sunPose);
   // The sun probe tests the depth buffer. Translucent glass writes none, so "unblocked" means by opaque or alpha-tested geometry only.
   stats["SunSearch"]=tried;Require(sunny is not null,"A camera pose is found where the sun probe sees no opaque geometry in front of the sun (translucent glass writes no depth and is not tested)");
   win.SetCompositionForChecks(sunny! with{LensFlare=false});await Settle();var flareOff=await win.Gpu.CaptureGpuPixelsAsync();win.SetCompositionForChecks(sunny!);await Settle();var flareOn=await win.Gpu.CaptureGpuPixelsAsync();
   Save(flareOff.Pixels,flareOff.Width,flareOff.Height,Path.Combine(shots,"viewport-flare-off.png"));Save(flareOn.Pixels,flareOn.Width,flareOn.Height,Path.Combine(shots,"viewport-flare-on.png"));
   Require(Changed(flareOff.Pixels,flareOn.Pixels)>2000,$"The sun in view, unblocked by opaque geometry, flares in the live viewport (probe visibility {seen!.Value.Visibility:0.00})");
   var flareExport=await win.Gpu.CaptureExportFrameAsync(win.Current!,960,540,CancellationToken.None,includeFirstPersonOverlay:false,composition:sunny);Save(flareExport,960,540,Path.Combine(shots,"export-flare-raster.png"));
   var lensSection=Section(lookPage,"LookFlareSection");lensSection.IsExpanded=true;finish.IsExpanded=true;win.ShowPropertySection("look");lensSection.BringIntoView();await Settle();await DollyVerification.CaptureAsync(win,Path.Combine(shots,"studio-lens-flare.png"));
   var anamorphic=CompositionPanel.FlarePresets.Single(p=>p.Name=="Anamorphic").Apply(sunny!);win.SetCompositionForChecks(anamorphic);await Settle();var ana=await win.Gpu.CaptureGpuPixelsAsync();Save(ana.Pixels,ana.Width,ana.Height,Path.Combine(shots,"viewport-flare-anamorphic.png"));
   var tracedLook=sunny! with{GrainAmount=.3,ChromaticAberration=.5,Vignette=.3};var plainTrace=await win.Gpu.CapturePathTracedFrameAsync(win.Current!,640,360,24,composition:sunny! with{LensFlare=false});var finishedTrace=await win.Gpu.CapturePathTracedFrameAsync(win.Current!,640,360,24,composition:tracedLook);
   Save(plainTrace,640,360,Path.Combine(shots,"traced-plain.png"));Save(finishedTrace,640,360,Path.Combine(shots,"traced-flare-grain-aberration.png"));Require(Changed(plainTrace,finishedTrace)>5000,"Traced frames get the flare, grain and aberration on the CPU resolve");
   stats["Flare"]=new{SunVisibility=seen.Value.Visibility,SunU=seen.Value.U,SunV=seen.Value.V,ViewportChanged=Changed(flareOff.Pixels,flareOn.Pixels),TracedChanged=Changed(plainTrace,finishedTrace)};
   // ---- cost, measured once off-screen on this machine: the live GL callback (it now waits for the sun probe and the exposure meter
   // read-back) and the CPU look resolve that the Rendered viewport runs on each refresh while it accumulates samples.
   var costs=new List<object>();
   async Task Cost(string name,CompositionSettings s)
   {
    win.SetCompositionForChecks(s);await Settle(3);var cpu=new List<double>();var gpuMs=new List<double>();
    for(var i=0;i<30;i++){var start=win.Gpu.RenderCallbacks;win.Gpu.Invalidate();for(var j=0;j<300&&win.Gpu.RenderCallbacks<=start;j++)await Task.Delay(2);cpu.Add(win.Gpu.LastCpuDrawSubmissionMs);gpuMs.Add(win.Gpu.LastGpuFrameMs);}
    cpu.Sort();gpuMs.Sort();costs.Add(new{Name=name,CallbackMsMedian=cpu[15],CallbackMsP90=cpu[27],GpuMsMedian=gpuMs[15]});
   }
   await Cost("look tools off",sunny! with{LensFlare=false});await Cost("lens flare (sun probe)",sunny!);await Cost("auto exposure (meter)",sunny! with{LensFlare=false,AutoExposure=true});
   await Cost("flare, auto exposure, grain, aberration",sunny! with{AutoExposure=true,GrainAmount=.3,ChromaticAberration=.4});
   var resolveCosts=new List<object>();
   foreach(var (rw,rh) in new[]{(flareOn.Width,flareOn.Height),(1600,900)})
   {
    var input=Card(rw,rh,[(.78,.30,3),(.2,.65,2.5)]);var frame=new LookFrame(462000,null,new LookSun(.3f,.2f,.8f));
    double Median(CompositionSettings s){var t=new List<double>();for(var i=0;i<6;i++){var sw=Stopwatch.StartNew();var o=CompositionProcessor.ApplyBgra(input,rw,rh,s,frame);if(s.HasFilmEffects)o=CompositionProcessor.ApplyFilm(o,rw,rh,s,frame.FrameKey);t.Add(sw.Elapsed.TotalMilliseconds);}t.Sort();return t[3];}
    resolveCosts.Add(new{Width=rw,Height=rh,LookToolsOffMs=Median(sunny! with{LensFlare=false}),FlareGrainAberrationMs=Median(sunny! with{GrainAmount=.3,ChromaticAberration=.4})});
   }
   // The Rendered view with flare, grain and aberration on: its CPU look runs on a worker thread, the UI thread only reads the trace back.
   win.SetCompositionForChecks(sunny! with{GrainAmount=.3,ChromaticAberration=.4});win.SetViewportMode(ViewportDisplayMode.Rendered);win.Gpu.ResetViewportResolveStats();win.RestartViewportTraceForChecks();
   for(var i=0;i<600&&!win.Gpu.ViewportTraceDone;i++)await Task.Delay(50);await Settle();var renderedLook=await win.Gpu.CaptureGpuPixelsAsync();Save(renderedLook.Pixels,renderedLook.Width,renderedLook.Height,Path.Combine(shots,"rendered-view-flare-grain-aberration.png"));
   var renderedResolve=new{Refreshes=win.Gpu.ViewportResolves,OnUiThread=win.Gpu.ViewportResolvesOnUiThread,UiThreadMaxMs=win.Gpu.MaxViewportResolveUiMs,WorkerMaxMs=win.Gpu.MaxViewportResolveWorkerMs,Shown=win.Gpu.ViewportTraceShown,Done=win.Gpu.ViewportTraceDone};
   win.SetViewportMode(ViewportDisplayMode.Lit);await Settle();
   Require(renderedResolve.Refreshes>=2&&renderedResolve.OnUiThread==0&&renderedResolve.Done&&renderedResolve.Shown>=2,$"The Rendered view's CPU look runs on a worker thread, never the UI thread ({renderedResolve.Refreshes} refreshes; UI part ≤ {renderedResolve.UiThreadMaxMs:0.0} ms, worker ≤ {renderedResolve.WorkerMaxMs:0.0} ms)");
   stats["Cost"]=new{Note="One off-screen run on this host; callback = CPU time of one live viewport refresh, including GPU waits; GPU = timer query over the live draw",LiveViewport=costs,RenderedViewportCpuResolve=resolveCosts,RenderedViewportRefreshes=renderedResolve};
   Require(costs.Count==4&&resolveCosts.Count==2,"The live-viewport and CPU-resolve costs of the look tools are measured (Stats.Cost)");
   // ---- auto exposure in the studio, live and in sequences
   win.SetFreePoseForChecks(basePose);var dim=d with{ExposureEv=-3};win.SetCompositionForChecks(dim);await Settle();var manual=await win.Gpu.CaptureGpuPixelsAsync();
   win.SetCompositionForChecks(dim with{AutoExposure=true});await Settle(3);var auto=await win.Gpu.CaptureGpuPixelsAsync();var liveEv=win.Gpu.LiveAutoExposureEv;
   await Task.Delay(450);var shownEv=win.Composition.FieldForChecks("CompositionExposure").Value;var exposureHead=(SectionHeader)Section(lookPage,"LookExposureSection").Header;exposureHead.Update();
   var meteredText=liveEv is { } lev?"Auto "+Math.Round(lev,2).ToString("+0.00;-0.00;0",System.Globalization.CultureInfo.InvariantCulture)+" EV":"(none)";
   stats["MeteredExposureShown"]=new{LiveEv=liveEv,Field=shownEv,Readout=exposureHead.Readout};
   Require(liveEv is not null&&Math.Abs(shownEv-Math.Round(liveEv.Value,2))<1e-9&&exposureHead.Readout==meteredText&&!win.Composition.FieldForChecks("CompositionExposure").IsEnabled,$"With auto exposure on, the greyed Exposure field and the section readout show the metered exposure ({shownEv:0.00} EV, “{exposureHead.Readout}”)");
   Require(liveEv is >=-4 and <=4&&Luma(auto.Pixels,auto.Width,0,0,auto.Width,auto.Height)>Luma(manual.Pixels,manual.Width,0,0,manual.Width,manual.Height)+10,$"Auto exposure replaces a dark manual exposure in the live viewport ({liveEv:0.00} EV)");
   var sequenceRuns=new List<byte[][]>();
   for(var run=0;run<2;run++)
   {
    win.Gpu.BeginExposureSequence(1/30d);var frames=new List<byte[]>();
    try{foreach(var t in new long[]{462000,462033,462067}){win.SeekTo(t);var frame=win.Current!;frames.Add(await win.Gpu.CaptureExportFrameAsync(frame,480,270,CancellationToken.None,includeFirstPersonOverlay:false,composition:dim with{AutoExposure=true,AutoExposureSpeed=1}));}}
    finally{win.Gpu.EndExposureSequence();}sequenceRuns.Add([..frames]);
   }
   Require(sequenceRuns[0].Zip(sequenceRuns[1]).All(p=>p.First.SequenceEqual(p.Second)),"An auto-exposed sequence renders byte-identically every time");
   win.SetCompositionForChecks(dim);await Task.Delay(450);Require(win.Composition.FieldForChecks("CompositionExposure").Value==-3&&win.Composition.FieldForChecks("CompositionExposure").IsEnabled,"With auto exposure off again, the Exposure field shows the manual exposure");
   // Adaptation across a real brightness change inside an exported sequence: two frames looking at the floor, then a cut to the sky.
   var seqFrame=win.Current!;var floorPose=basePose with{Pitch=-75};var skyPose=basePose with{Pitch=65};var adapting=dim with{AutoExposure=true,AutoExposureSpeed=2};
   async Task<double> ExportEv(CameraPose p){await win.Gpu.CaptureExportFrameAsync(seqFrame with{Camera=p},480,270,CancellationToken.None,includeFirstPersonOverlay:false,composition:adapting);return win.Gpu.LastExportExposureEv??double.NaN;}
   var floorEv=await ExportEv(floorPose);var skyEv=await ExportEv(skyPose);var cutEvs=new List<double>();
   win.Gpu.BeginExposureSequence(1/30d);try{foreach(var p in new[]{floorPose,floorPose,skyPose,skyPose,skyPose})cutEvs.Add(await ExportEv(p));}finally{win.Gpu.EndExposureSequence();}
   var expectedEvs=new List<double>{floorEv};foreach(var target in new[]{floorEv,skyEv,skyEv,skyEv})expectedEvs.Add(AutoExposureMath.Adapt(expectedEvs[^1],target,1/30d,2));
   stats["SequenceCut"]=new{FloorStillEv=floorEv,SkyStillEv=skyEv,SequenceEv=cutEvs,Expected=expectedEvs};
   Require(Math.Abs(floorEv-skyEv)>.5,$"The floor and the sky meter differently in exported stills ({floorEv:0.00} vs {skyEv:0.00} EV)");
   Require(cutEvs.Zip(expectedEvs).All(p=>Math.Abs(p.First-p.Second)<1e-9)&&Math.Min(floorEv,skyEv)<cutEvs[2]&&cutEvs[2]<Math.Max(floorEv,skyEv)&&Math.Abs(cutEvs[4]-skyEv)<Math.Abs(cutEvs[2]-skyEv),
    $"Across a cut from the floor to the sky an exported sequence adapts at the set speed instead of snapping ({string.Join(" → ",cutEvs.Select(v=>v.ToString("0.000",System.Globalization.CultureInfo.InvariantCulture)))} EV; still {skyEv:0.000})");
   win.SetCompositionForChecks(d with{GrainAmount=.4});var grainA=await win.Gpu.CaptureExportFrameAsync(win.Current!,480,270,CancellationToken.None,includeFirstPersonOverlay:false,composition:d with{GrainAmount=.4});var grainB=await win.Gpu.CaptureExportFrameAsync(win.Current!,480,270,CancellationToken.None,includeFirstPersonOverlay:false,composition:d with{GrainAmount=.4});
   Require(grainA.SequenceEqual(grainB),"Grained exports are deterministic");
   // ---- the Look page with the new controls, for review
   if(sunPose is not null)win.SetFreePoseForChecks(sunPose);win.SetCompositionForChecks(sunny! with{GrainAmount=.2,ChromaticAberration=.25,Vignette=.2});win.ShowPropertySection("look");foreach(var e in Props.Logical(lookPage).OfType<Expander>())e.IsExpanded=e.Name is "LookFinishSection" or "LookFlareSection";await Settle();
   await DollyVerification.CaptureAsync(win,Path.Combine(shots,"studio-look-finish-lens.png"));
   foreach(var e in Props.Logical(lookPage).OfType<Expander>())e.IsExpanded=e.Name is "LookExposureSection";await Settle();await DollyVerification.CaptureAsync(win,Path.Combine(shots,"studio-look-exposure.png"));
   // Disabled fields read as disabled: grey fill, dim value and a dimmed label (Compensation with auto exposure off, Focus distance with autofocus on).
   var compensation=win.Composition.FieldForChecks("CompositionAutoExposureCompensation");var focusField=win.Composition.FieldForChecks("CompositionFocusDistance");static TextBlock RowLabel(FrameworkElement f)=>((Grid)f.Parent).Children.OfType<TextBlock>().First();
   var exposureSection=Section(lookPage,"LookExposureSection");var dofSection2=Section(lookPage,"LookLensSection");foreach(var e in Props.Logical(lookPage).OfType<Expander>())e.IsExpanded=e==exposureSection||e==dofSection2;
   win.SetCompositionForChecks(d with{DepthOfField=true,AutoFocus=true});await Settle(1);
   var disabledLook=(Enabled:compensation.IsEnabled||focusField.IsEnabled,Value:Math.Max(Brightest(compensation),Brightest(focusField)),Label:Math.Max(RowLabel(compensation).Opacity,RowLabel(focusField).Opacity));
   SaveVisual(exposureSection,Path.Combine(shots,"exposure-auto-off-disabled.png"));SaveVisual(dofSection2,Path.Combine(shots,"lens-autofocus-disabled.png"));
   win.SetCompositionForChecks(d with{DepthOfField=true,AutoFocus=false,AutoExposure=true});await Settle(1);await Task.Delay(450);// the greyed Exposure field shows the metered exposure
   var enabledLook=(Enabled:compensation.IsEnabled&&focusField.IsEnabled,Value:Math.Min(Brightest(compensation),Brightest(focusField)),Label:Math.Min(RowLabel(compensation).Opacity,RowLabel(focusField).Opacity));
   SaveVisual(exposureSection,Path.Combine(shots,"exposure-auto-on-enabled.png"));SaveVisual(dofSection2,Path.Combine(shots,"lens-manual-focus-enabled.png"));
   stats["DisabledFields"]=new{DisabledValueBrightest=disabledLook.Value,EnabledValueBrightest=enabledLook.Value,DisabledLabelOpacity=disabledLook.Label,EnabledLabelOpacity=enabledLook.Label};
   Require(!disabledLook.Enabled&&enabledLook.Enabled&&disabledLook.Value<140&&enabledLook.Value>200&&disabledLook.Label<.6&&enabledLook.Label==1,$"Disabled fields are greyed out: value text {disabledLook.Value:0} vs {enabledLook.Value:0} levels, label opacity {disabledLook.Label:0.00} vs {enabledLook.Label:0.00}");
   // ---- Player camera (POV). The first-person viewmodel pass clears depth for the gun, so the sun probe and the raster focus aid read the
   // world depth captured right before it. A sun behind opaque world geometry must not flare, live or exported, and must agree with the traced
   // frame (which records its own sky hits); a sun in open sky still flares.
   win.SetCompositionForChecks(d);win.SelectTab(1);win.SeekTo(462000);await Settle();var pov=win.Current!;
   Require(win.Tab==1&&pov.FirstPersonWeapon&&!win.Gpu.AuthoredCamera,"Player camera at 7:42 shows the recorded POV with the first-person weapon");
   var povTried=new List<object>();(CompositionSettings S,LookSun Sun)? sunBlocked=null,sunOpen=null;var gunCovered=0;
   foreach(var el in new[]{-6.0,2,10,20,32})foreach(var yaw in new[]{-40.0,-25,-10,10,25,40})
   {
    var s=SceneEnvironmentEdits.PlaceSun(d with{LensFlare=true},pov.Camera,yaw,pov.Camera.Pitch+el);win.SetCompositionForChecks(s);await Settle();
    var (sun,world)=await win.Gpu.RunOnGlForChecksAsync(r=>(r.LastSun,r.LastWorldSun));povTried.Add(new{Yaw=yaw,Elevation=el,U=sun?.U,V=sun?.V,World=world?.Visibility,PastGun=sun?.Visibility});
    if(sun is not { } v||world is not { } wv||LookLens.EdgeFade(v.U,v.V)<1)continue;if(wv.Visibility>.6f&&v.Visibility<.1f)gunCovered++;
    if(sunBlocked is null&&wv.Visibility<.02f)sunBlocked=(s,v);else if(sunOpen is null&&v.Visibility>.6f)sunOpen=(s,v);
   }
   stats["PovSunSearch"]=povTried;
   Require(sunBlocked is not null,"Player camera: a sun placed on screen behind opaque world geometry reads as blocked live (the probe reads the world depth, not the depth the gun pass clears)");
   Require(sunOpen is not null,"Player camera: a sun placed in open sky reads as visible live");
   var (bs,bsun)=sunBlocked!.Value;var (os,osun)=sunOpen!.Value;
   win.SetCompositionForChecks(bs);await Settle();var bLive=await win.Gpu.CaptureGpuPixelsAsync();Save(bLive.Pixels,bLive.Width,bLive.Height,Path.Combine(shots,"pov-sun-blocked-live.png"));
   var bExport=await win.Gpu.CaptureExportFrameAsync(pov,960,540,CancellationToken.None,includeFirstPersonOverlay:true,composition:bs);var bExportSun=win.Gpu.LastExportSun;
   var bNoSun=await win.Gpu.CaptureExportFrameAsync(pov,960,540,CancellationToken.None,includeFirstPersonOverlay:true,composition:bs with{FlareSun=0});
   var bNoGun=await win.Gpu.CaptureExportFrameAsync(pov,960,540,CancellationToken.None,includeFirstPersonOverlay:false,composition:bs);
   var bTraced=await win.Gpu.CapturePathTracedFrameAsync(pov,640,360,16,viewmodel:true,composition:bs);var bTracedSun=win.Gpu.LastTracedSun;
   Save(bExport,960,540,Path.Combine(shots,"pov-sun-blocked-export.png"));Save(bTraced,640,360,Path.Combine(shots,"pov-sun-blocked-traced.png"));
   win.SetCompositionForChecks(os);await Settle();var oLive=await win.Gpu.CaptureGpuPixelsAsync();Save(oLive.Pixels,oLive.Width,oLive.Height,Path.Combine(shots,"pov-sun-open-live.png"));
   var oExport=await win.Gpu.CaptureExportFrameAsync(pov,960,540,CancellationToken.None,includeFirstPersonOverlay:true,composition:os);var oExportSun=win.Gpu.LastExportSun;
   var oNoSun=await win.Gpu.CaptureExportFrameAsync(pov,960,540,CancellationToken.None,includeFirstPersonOverlay:true,composition:os with{FlareSun=0});
   var oTraced=await win.Gpu.CapturePathTracedFrameAsync(pov,640,360,16,viewmodel:true,composition:os);var oTracedSun=win.Gpu.LastTracedSun;
   Save(oExport,960,540,Path.Combine(shots,"pov-sun-open-export.png"));Save(oTraced,640,360,Path.Combine(shots,"pov-sun-open-traced.png"));
   var passQuality=RenderSettings.Quality;RenderSettings.Quality=1;
   try
   {
    var traceLook=os with{AutoExposure=true,ChromaticAberration=.2,GrainAmount=.2};
    var traceMain=await win.Gpu.CapturePathTracedFrameAsync(pov,640,360,RenderSettings.Samples,viewmodel:true,composition:traceLook);
    var tracePass=await win.Gpu.CapturePassesAsync(pov,640,360,new(),CancellationToken.None,true,composition:traceLook);
    Require(traceMain.SequenceEqual(tracePass.Layers[RenderLayer.Everything].Beauty!),"Traced Everything pass preserves the ordinary frame's visible-sun flare, exposure, aberration and grain");
   }
   finally{RenderSettings.Quality=passQuality;}
   var gunPixels=Changed(bExport,bNoGun);var blockedFlare=Changed(bExport,bNoSun);var openFlare=Changed(oExport,oNoSun);
   stats["PovSun"]=new{Blocked=new{Live=bsun.Visibility,Export=bExportSun?.Visibility,Traced=bTracedSun?.Visibility,bsun.U,bsun.V,FlarePixels=blockedFlare},Open=new{Live=osun.Visibility,Export=oExportSun?.Visibility,Traced=oTracedSun?.Visibility,osun.U,osun.V,FlarePixels=openFlare},
    GunPixels=gunPixels,SearchPlacementsCoveredByGunOnly=gunCovered};
   Require(gunPixels>5000,$"The Player-camera export draws the first-person weapon, whose pass clears depth ({gunPixels} pixels)");
   Require(bExportSun is {Visibility:<.02f}&&blockedFlare<=100,$"A sun behind opaque geometry does not flare in a Player-camera export (probe {bExportSun?.Visibility:0.000}; {blockedFlare} pixels differ from the same export with Sun 0)");
   Require(bTracedSun is {Visibility:<.1f}&&Math.Abs(bTracedSun.Value.Visibility-bsun.Visibility)<.1f,$"Raster and traced Player-camera frames agree the sun behind the wall is blocked (raster {bsun.Visibility:0.000}, traced {bTracedSun?.Visibility:0.000})");
   Require(oExportSun is {Visibility:>.6f}&&openFlare>2000,$"A sun in open sky still flares in a Player-camera export (probe {oExportSun?.Visibility:0.000}; {openFlare} pixels)");
   // Both see it; the traced share can be lower where the sky is seen through translucent glass (no depth in raster, partial hits traced).
   Require(osun.Visibility>.6f&&oTracedSun is {Visibility:>.5f},$"Raster and traced Player-camera frames both see the sun in open sky (raster {osun.Visibility:0.000}, traced {oTracedSun?.Visibility:0.000})");
   // The gun itself covers the sun: the POV camera pitched up into open sky and the sun placed behind the gun. The world probe sees the sun,
   // the probe after the viewmodel pass removes what the gun covers, and the traced frame (which traces the gun) agrees.
   var skyward=pov with{Camera=pov.Camera with{Pitch=55}};LookSun? gunWorld=null,gunPast=null;CompositionSettings? gunSettings=null;var gunTried=new List<object>();
   foreach(var el in new[]{-20.0,-28,-36})foreach(var yaw in new[]{12.0,22,32})
   {
    var s=SceneEnvironmentEdits.PlaceSun(d with{LensFlare=true},skyward.Camera,yaw,skyward.Camera.Pitch+el);await win.Gpu.CaptureExportFrameAsync(skyward,640,360,CancellationToken.None,includeFirstPersonOverlay:true,composition:s);
    var world=win.Gpu.LastExportWorldSun;var past=win.Gpu.LastExportSun;gunTried.Add(new{Yaw=yaw,Elevation=el,U=past?.U,V=past?.V,World=world?.Visibility,PastGun=past?.Visibility});
    if(gunSettings is null&&world is {Visibility:>.6f}&&past is {Visibility:<.2f}){gunSettings=s;gunWorld=world;gunPast=past;}
   }
   stats["PovGunSearch"]=gunTried;
   Require(gunSettings is not null,"Player camera pitched into the sky: a sun behind the first-person gun is seen by the world probe and removed by the probe after the viewmodel pass");
   var gunTrace=await win.Gpu.CapturePathTracedFrameAsync(skyward,640,360,16,viewmodel:true,composition:gunSettings);var gunTraced=win.Gpu.LastTracedSun;var gunExport=await win.Gpu.CaptureExportFrameAsync(skyward,960,540,CancellationToken.None,includeFirstPersonOverlay:true,composition:gunSettings);
   Save(gunExport,960,540,Path.Combine(shots,"pov-sun-behind-gun-export.png"));Save(gunTrace,640,360,Path.Combine(shots,"pov-sun-behind-gun-traced.png"));
   stats["PovSunBehindGun"]=new{World=gunWorld?.Visibility,PastGun=gunPast?.Visibility,Traced=gunTraced?.Visibility,gunPast?.U,gunPast?.V};
   Require(gunTraced is {Visibility:<.3f},$"The traced frame, which traces the gun, agrees the gun covers the sun (raster {gunPast?.Visibility:0.000} past the gun of {gunWorld?.Visibility:0.000} in the world, traced {gunTraced?.Visibility:0.000})");
   // The raster focus aid in the Player camera reads the same world depth: the crosshair distance and the share of open sky match the traced
   // frame, not a buffer cleared to the far plane everywhere but the gun.
   win.SeekTo(462000);// the exports above left the live viewport on the skyward camera
   var povDof=d with{DepthOfField=true,AutoFocus=true};win.SetCompositionForChecks(povDof);win.Composition.FocusAid=2;await Settle();
   var (aidFocus,rasterSky,aidProblem)=await win.Gpu.RunOnGlForChecksAsync(r=>(r.LastFocusAidFocusCm,r.WorldDepthSkyFractionForChecks(),r.FocusAidProblem));var povAid=await win.Gpu.CaptureGpuPixelsAsync();
   Save(povAid.Pixels,povAid.Width,povAid.Height,Path.Combine(shots,"pov-focus-blur-map.png"));win.Composition.FocusAid=0;await Settle();
   await win.Gpu.CapturePathTracedFrameAsync(pov,640,360,8,viewmodel:true,composition:povDof);var (tracedFocus,tracedSky)=await win.Gpu.RunOnGlForChecksAsync(r=>(r.TraceFocusCm,r.TracedSkyFractionForChecks()));
   stats["PovFocusAid"]=new{RasterFocusCm=aidFocus,TracedFocusCm=tracedFocus,RasterSkyFraction=rasterSky,TracedSkyFraction=tracedSky};
   Require(aidProblem is null&&aidFocus is not null&&tracedFocus>0&&Math.Abs(aidFocus.Value-tracedFocus)<=.15*tracedFocus,$"Player camera: the raster focus aid focuses on the world at the crosshair, like the tracer ({aidFocus:0} vs {tracedFocus:0} cm)");
   Require(Math.Abs(rasterSky-tracedSky)<.08,$"Player camera: the raster focus aid's depth has the traced frame's share of open sky ({rasterSky:0.000} vs {tracedSky:0.000}), not a buffer cleared everywhere but the gun");
   win.SetCompositionForChecks(d);win.SelectTab(0);await Settle();
   win.SetCompositionForChecks(d);win.SetFreePoseForChecks(basePose);passed=true;
  }
  catch(Exception error){failure=error.ToString();throw;}
  finally
  {
   File.WriteAllText(Path.Combine(root,"look-tools-verification.json"),JsonSerializer.Serialize(new{Passed=passed,Complete=passed,Failure=failure,BuildSha256=ProjectSession.Hash(typeof(LookToolsVerification).Assembly.Location),Checks=checks,CheckCount=checks.Count,Stats=stats,
    Scope="Off-screen native studio with the real GPU renderer. Lens flare, grain, aberration and auto exposure are authored image effects; VALORANT's maps do not turn a lens flare on (Pitt and Corrode post-process volumes record LensFlareIntensity 0 without its override flag, so the native state rests on engine defaults that were not checked) and pin exposure (AutoExposureMin/MaxBrightness 1)."},new JsonSerializerOptions{WriteIndented=true}));
   if(w is not null){w.StopPlayback();w.AbortOpen();}
  }
 }
}
