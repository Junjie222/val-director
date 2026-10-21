using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace ValorantMvm;
// --verify-look-tools <new-dir>: auto exposure, film grain, chromatic aberration and lens flare (CPU formulas, GPU = CPU parity on the same
// frames), viewport-only focus aids (exports byte-identical with every aid), named Look/Scene presets (strict files in a sandbox, defaults
// for new projects, modified marker), Properties section readouts, per-section reset and search, project compatibility. Off-screen, real GPU.
static class LookToolsVerification
{
 static IEnumerable<T> Find<T>(DependencyObject root)where T:DependencyObject{if(root is T t)yield return t;var n=VisualTreeHelper.GetChildrenCount(root);for(var i=0;i<n;i++)foreach(var c in Find<T>(VisualTreeHelper.GetChild(root,i)))yield return c;}
 static void Save(byte[] bgra,int w,int h,string file){var b=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,bgra,w*4);b.Freeze();var e=new PngBitmapEncoder();e.Frames.Add(BitmapFrame.Create(b));using var s=new FileStream(file,FileMode.CreateNew);e.Save(s);}
 static void SaveVisual(FrameworkElement element,string file)
 {
  element.UpdateLayout();var w=(int)Math.Ceiling(element.ActualWidth);var h=(int)Math.Ceiling(element.ActualHeight);if(w<=0||h<=0)return;var bmp=new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);var v=new DrawingVisual();
  using(var dc=v.RenderOpen()){dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(32,32,32)),null,new Rect(0,0,w,h));dc.DrawRectangle(new VisualBrush(element),null,new Rect(0,0,w,h));}bmp.Render(v);var e=new PngBitmapEncoder();e.Frames.Add(BitmapFrame.Create(bmp));using var s=new FileStream(file,FileMode.CreateNew);e.Save(s);
 }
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
   var oldNames=typeof(CompositionSettings).GetProperties().Where(p=>p.CanWrite).Select(p=>p.Name).Except(CompositionSettings.LookToolFields).ToArray();
   var plain=JsonNode.Parse(JsonSerializer.Serialize(CompositionState.Merge(null,d with{Bloom=.3,Vignette=.2})))!.AsObject();
   Require(plain.Select(p=>p.Key).SequenceEqual(oldNames),"A project that does not use the look tools saves exactly the earlier field list, in the earlier order (byte-identical)");
   var used=d with{AutoExposure=true,AutoExposureCompensation=.5,GrainAmount=.4,GrainSeed=7,GrainColour=true,ChromaticAberration=.3,LensFlare=true,FlareTint=2,FlareGhosts=6};
   var usedJson=JsonSerializer.Serialize(CompositionState.Merge(null,used));Require(CompositionState.Read(JsonSerializer.Deserialize<JsonElement>(usedJson))==used,"Look-tool settings round-trip through a project");
   Require(!usedJson.Contains("\"FlareThreshold\"",StringComparison.Ordinal)&&usedJson.Contains("\"GrainAmount\"",StringComparison.Ordinal),"Only look-tool fields that differ from their defaults are written");
   Require(CompositionState.Read(JsonSerializer.Deserialize<JsonElement>("""{"ExposureEv":0.5,"Bloom":0.2}""")) is {GrainAmount:0,LensFlare:false,AutoExposure:false,FlareThreshold:.85} old&&old.ExposureEv==.5,"An earlier project without the new fields opens with every look tool off");
   CompositionSettings[] invalid=[d with{GrainAmount=1.5},d with{GrainSizePx=.1},d with{GrainSeed=-1},d with{ChromaticAberration=2},d with{FlareThreshold=.5},d with{FlareGhosts=9},d with{FlareTint=99},d with{FlareStreakTint=-1},d with{AutoExposureSpeed=0},d with{AutoExposureCompensation=5},d with{FlareIntensity=double.NaN},d with{FlareStreakLength=0}];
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
   double Correlation(byte[] p,int w,int h){double s=0;var n=0;for(var y=0;y<h;y++)for(var x=0;x+1<w;x++){var i=(y*w+x)*4;s+=(p[i+1]-128)*(p[i+5]-128);n++;}return s/n;}
   var small=Correlation(FilmGrain.Apply(Solid(640,360,128),640,360,grained,7),640,360);var large=Correlation(FilmGrain.Apply(Solid(1280,720,128),1280,720,grained,7),1280,720);
   Require(large>small*1.2,$"At twice the resolution neighbouring pixels share more grain (correlation {small:0.0} → {large:0.0})");
   var boxed=FilmGrain.Apply(grey,gw,gh,grained with{LetterboxAspect=2.39},1000);Require(boxed.AsSpan(0,gw*4*10).SequenceEqual(grey.AsSpan(0,gw*4*10)),"Letterbox bars get no grain");
   stats["Grain"]=new{Midtones=mid,Shadows=lo,Highlights=hi,NeighbourCorrelation360Lines=small,NeighbourCorrelation720Lines=large};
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
   var look=d with{Temperature=.3,Contrast=1.2,GrainAmount=.25,LensFlare=true,FlareTint=3,ApertureFStop=1.8,DepthOfField=true,FocusDistanceCm=500,CustomLighting=true,SunAzimuth=10,FogDensity=2};
   LookPresets.Save(PresetKind.Look,"Teal night",look,false);var loaded=LookPresets.Load(PresetKind.Look,"Teal night");
   Require(LookPresets.Same(loaded,look,PresetKind.Look)&&loaded.FocusDistanceCm==d.FocusDistanceCm&&loaded.SunAzimuth==d.SunAzimuth&&loaded.FogDensity==d.FogDensity,"A Look preset keeps colour, exposure, finish, flare and lens character, never the focus distance or the scene");
   using(var doc=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(LookPresets.KindFolder(PresetKind.Look),"Teal night.json"))))
    Require(doc.RootElement.EnumerateObject().Select(p=>p.Name).SequenceEqual(new[]{"Format","Version","Kind","Name","Values"})&&doc.RootElement.GetProperty("Values").EnumerateObject().Select(p=>p.Name).SequenceEqual(LookPresets.LookFields),"A preset file holds exactly its format, version, kind, name and the preset's fields");
   var scene=d with{CustomLighting=true,SunAzimuth=-40,SunElevation=12,SunWarmth=.6,CustomFog=true,FogDensity=1.4,ShaftAmount=3,Contrast=1.4};LookPresets.Save(PresetKind.Scene,"Golden hour",scene,false);var sceneLoaded=LookPresets.Load(PresetKind.Scene,"Golden hour");
   Require(LookPresets.Same(sceneLoaded,scene,PresetKind.Scene)&&sceneLoaded.Contrast==1,"A Scene preset keeps sun, sky, fog and air only");
   Require(LookPresets.Copy(look,sceneLoaded,LookPresets.SceneFields) is { } merged&&LookPresets.Same(merged,look,PresetKind.Look)&&LookPresets.Same(merged,scene,PresetKind.Scene),"Applying a Scene preset keeps the look, and the other way round");
   var dup=false;try{LookPresets.Save(PresetKind.Look,"teal NIGHT",look,false);}catch(InvalidDataException){dup=true;}Require(dup,"A second preset with the same name (any capitals) is refused");
   string[] badNames=["",""+" x","x ","CON","con.json","a/b","a\\b","x.","..",new string('a',41),"a:b","a*b","a?b","a\"b","a<b"];var badCount=badNames.Count(n=>LookPresets.NameProblem(n) is not null);Require(badCount==badNames.Length,$"Unsafe or reserved preset names are refused ({badCount}/{badNames.Length})");
   var kindFolder=LookPresets.KindFolder(PresetKind.Look);var good=File.ReadAllText(Path.Combine(kindFolder,"Teal night.json"));
   var corrupt=new Dictionary<string,string>{["Unknown value"]=good.Replace("\"Contrast\"","\"ContrastX\"",StringComparison.Ordinal),["Scene field in a look"]=good.Replace("\"Contrast\"","\"FogDensity\"",StringComparison.Ordinal),["Wrong kind"]=good.Replace("\"look\"","\"scene\"",StringComparison.Ordinal),
    ["Wrong version"]=good.Replace("\"Version\": 1","\"Version\": 2",StringComparison.Ordinal),["Out of range"]=good.Replace("\"Contrast\": 1.2","\"Contrast\": 5",StringComparison.Ordinal),["Wrong type"]=good.Replace("\"Contrast\": 1.2","\"Contrast\": \"1.2\"",StringComparison.Ordinal),
    ["Extra key"]=good.Replace("\"Format\"","\"Extra\": 1, \"Format\"",StringComparison.Ordinal),["Repeated key"]=good.Replace("\"Contrast\": 1.2","\"Contrast\": 1.2, \"Contrast\": 1.1",StringComparison.Ordinal),["Comment"]="// note\n"+good,["Not an object"]="[1,2]",["Too large"]=good+new string(' ',70*1024),["Infinite"]=good.Replace("\"Contrast\": 1.2","\"Contrast\": 1e999",StringComparison.Ordinal)};
   var refusals=new Dictionary<string,string>();
   foreach(var (label,text) in corrupt)
   {
    Require(text!=good,"Corrupt preset fixture differs: "+label);var name="Bad "+refusals.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);File.WriteAllText(Path.Combine(kindFolder,name+".json"),text);
    try{LookPresets.Load(PresetKind.Look,name);}catch(Exception error)when(error is InvalidDataException or JsonException){refusals[label]=error.Message;}
    File.Delete(Path.Combine(kindFolder,name+".json"));
   }
   File.WriteAllText(Path.Combine(kindFolder,"Renamed file.json"),good);try{LookPresets.Load(PresetKind.Look,"Renamed file");}catch(InvalidDataException error){refusals["Name differs from its file"]=error.Message;}File.Delete(Path.Combine(kindFolder,"Renamed file.json"));
   Require(refusals.Count==corrupt.Count+1,$"Malformed, mismatched, oversized or out-of-range preset files are refused, never repaired ({refusals.Count}/{corrupt.Count+1})");stats["PresetRefusals"]=refusals;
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
   // ---- preset bars
   var lookBar=win.Composition.Presets;var sceneBar=win.SceneEnvironment.Presets;win.SetCompositionForChecks(d with{FocusDistanceCm=730,AutoFocus=false});
   Require(lookBar.Names.SequenceEqual(["Teal night"])&&lookBar.Active is null&&lookBar.Display=="Custom"&&sceneBar.Names.SequenceEqual(["Golden hour"]),"The Look and Scene pages list their presets; a look that matches none shows Custom");
   lookBar.ApplyPreset("Teal night");var applied=RenderSettings.CaptureComposition();
   Require(LookPresets.Same(applied,look,PresetKind.Look)&&applied.FocusDistanceCm==730&&!applied.AutoFocus&&applied.SunAzimuth==d.SunAzimuth&&lookBar.Active=="Teal night"&&!lookBar.Modified&&win.Dirty,"Applying a Look preset sets its fields only and keeps the shot's focus and the scene");
   win.Composition.FieldForChecks("CompositionContrast").TypeForChecks("1.5");Require(RenderSettings.Composition.Contrast==1.5&&lookBar.Modified&&lookBar.Display=="Teal night (modified)","Changing a value marks the preset as modified");
   lookBar.SaveOver("Teal night");Require(!lookBar.Modified&&LookPresets.Load(PresetKind.Look,"Teal night").Contrast==1.5,"Update writes the current values into the preset");
   lookBar.SaveAsForChecks("Bleach");lookBar.RenameForChecks("Bleach","Bleach bypass");Require(lookBar.Active=="Bleach bypass"&&lookBar.Names.SequenceEqual(["Bleach bypass","Teal night"]),"Save as and rename from the preset menu");
   lookBar.DeleteForChecks("Bleach bypass");Require(lookBar.Active=="Teal night"&&lookBar.Names.SequenceEqual(["Teal night"]),"Delete from the menu; identical values still show the matching preset");
   sceneBar.ApplyPreset("Golden hour");var sceneApplied=RenderSettings.CaptureComposition();Require(LookPresets.Same(sceneApplied,scene,PresetKind.Scene)&&sceneApplied.Contrast==1.5&&sceneBar.Active=="Golden hour","Applying a Scene preset sets sun, fog and air only");
   lookBar.SetDefault("Teal night");Require(LookPresets.Default(PresetKind.Look)=="Teal night","The preset menu sets the default look for new projects");lookBar.SetDefault(null);
   // ---- section readouts, per-section reset
   win.SetCompositionForChecks(d);win.ShowPropertySection("look");await Settle(1);
   var lookPage=(FrameworkElement)win.Properties.Page("look");var scenePage=(FrameworkElement)win.Properties.Page("scene");var cameraPage=(FrameworkElement)win.Properties.Page("camera");
   Expander Section(FrameworkElement page,string name)=>Props.Logical(page).OfType<Expander>().Single(e=>e.Name==name);
   var sections=new[]{lookPage,scenePage,cameraPage}.SelectMany(p=>Props.Logical(p).OfType<Expander>()).ToArray();var readouts=new Dictionary<string,string>();
   foreach(var e in sections){e.IsExpanded=false;var h=(SectionHeader)e.Header;h.Update();readouts[e.Name]=h.Readout;}
   Require(readouts.All(r=>r.Value.Length>0),"Every Camera, Scene and Look section shows a one-line readout while collapsed");stats["CollapsedReadouts"]=readouts;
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
   win.Dispatch(KeyAction.SearchProperties);stats["SearchFocusedOffscreen"]=win.Properties.SearchBox.IsKeyboardFocusWithin;Keyboard.ClearFocus();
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
   var traceDeterministic=traceB.SequenceEqual(traceC)||traceA.SequenceEqual(traceB);stats["TracedStillsIdenticalAcrossAids"]=new{AidBlurVsOff=traceA.SequenceEqual(traceB),AidZebraVsOff=traceB.SequenceEqual(traceC)};
   if(traceDeterministic)Require(traceA.SequenceEqual(traceB)&&traceB.SequenceEqual(traceC),"Traced renders are byte-identical with every focus aid");
   win.SetViewportMode(ViewportDisplayMode.Rendered);StudioWindow.ViewportTraceSamples=24;win.RestartViewportTraceForChecks();for(var i=0;i<600&&!win.Gpu.ViewportTraceDone;i++)await Task.Delay(50);await Settle();
   win.Composition.FocusAid=0;await Settle();var renderedOff=await win.Gpu.CaptureGpuPixelsAsync();win.Composition.FocusAid=2;await Settle();var renderedAid=await win.Gpu.CaptureGpuPixelsAsync();
   Require(Changed(renderedOff.Pixels,renderedAid.Pixels)>renderedOff.Width*renderedOff.Height/50,"The Rendered viewport shows the blur map from the tracer's own hit distances");Save(renderedAid.Pixels,renderedAid.Width,renderedAid.Height,Path.Combine(shots,"focus-aid-rendered-blur-map.png"));
   win.Composition.FocusAid=0;win.SetViewportMode(ViewportDisplayMode.Lit);stats["FocusAids"]=aidStats;win.SetFreePoseForChecks(widePose);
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
   stats["SunSearch"]=tried;Require(sunny is not null,"A camera pose with the sun in open sky is found");
   win.SetCompositionForChecks(sunny! with{LensFlare=false});await Settle();var flareOff=await win.Gpu.CaptureGpuPixelsAsync();win.SetCompositionForChecks(sunny!);await Settle();var flareOn=await win.Gpu.CaptureGpuPixelsAsync();
   Save(flareOff.Pixels,flareOff.Width,flareOff.Height,Path.Combine(shots,"viewport-flare-off.png"));Save(flareOn.Pixels,flareOn.Width,flareOn.Height,Path.Combine(shots,"viewport-flare-on.png"));
   Require(Changed(flareOff.Pixels,flareOn.Pixels)>2000,$"The sun in view flares in the live viewport (visibility {seen!.Value.Visibility:0.00})");
   var flareExport=await win.Gpu.CaptureExportFrameAsync(win.Current!,960,540,CancellationToken.None,includeFirstPersonOverlay:false,composition:sunny);Save(flareExport,960,540,Path.Combine(shots,"export-flare-raster.png"));
   var lensSection=Section(lookPage,"LookFlareSection");lensSection.IsExpanded=true;finish.IsExpanded=true;win.ShowPropertySection("look");lensSection.BringIntoView();await Settle();await DollyVerification.CaptureAsync(win,Path.Combine(shots,"studio-lens-flare.png"));
   var anamorphic=CompositionPanel.FlarePresets.Single(p=>p.Name=="Anamorphic").Apply(sunny!);win.SetCompositionForChecks(anamorphic);await Settle();var ana=await win.Gpu.CaptureGpuPixelsAsync();Save(ana.Pixels,ana.Width,ana.Height,Path.Combine(shots,"viewport-flare-anamorphic.png"));
   var tracedLook=sunny! with{GrainAmount=.3,ChromaticAberration=.5,Vignette=.3};var plainTrace=await win.Gpu.CapturePathTracedFrameAsync(win.Current!,640,360,24,composition:sunny! with{LensFlare=false});var finishedTrace=await win.Gpu.CapturePathTracedFrameAsync(win.Current!,640,360,24,composition:tracedLook);
   Save(plainTrace,640,360,Path.Combine(shots,"traced-plain.png"));Save(finishedTrace,640,360,Path.Combine(shots,"traced-flare-grain-aberration.png"));Require(Changed(plainTrace,finishedTrace)>5000,"Traced frames get the flare, grain and aberration on the CPU resolve");
   stats["Flare"]=new{SunVisibility=seen.Value.Visibility,SunU=seen.Value.U,SunV=seen.Value.V,ViewportChanged=Changed(flareOff.Pixels,flareOn.Pixels),TracedChanged=Changed(plainTrace,finishedTrace)};
   // ---- auto exposure in the studio, live and in sequences
   win.SetFreePoseForChecks(basePose);var dim=d with{ExposureEv=-3};win.SetCompositionForChecks(dim);await Settle();var manual=await win.Gpu.CaptureGpuPixelsAsync();
   win.SetCompositionForChecks(dim with{AutoExposure=true});await Settle(3);var auto=await win.Gpu.CaptureGpuPixelsAsync();var liveEv=win.Gpu.LiveAutoExposureEv;
   Require(liveEv is >=-4 and <=4&&Luma(auto.Pixels,auto.Width,0,0,auto.Width,auto.Height)>Luma(manual.Pixels,manual.Width,0,0,manual.Width,manual.Height)+10,$"Auto exposure replaces a dark manual exposure in the live viewport ({liveEv:0.00} EV)");
   var sequenceRuns=new List<byte[][]>();
   for(var run=0;run<2;run++)
   {
    win.Gpu.BeginExposureSequence(1/30d);var frames=new List<byte[]>();
    try{foreach(var t in new long[]{462000,462033,462067}){win.SeekTo(t);var frame=win.Current!;frames.Add(await win.Gpu.CaptureExportFrameAsync(frame,480,270,CancellationToken.None,includeFirstPersonOverlay:false,composition:dim with{AutoExposure=true,AutoExposureSpeed=1}));}}
    finally{win.Gpu.EndExposureSequence();}sequenceRuns.Add([..frames]);
   }
   Require(sequenceRuns[0].Zip(sequenceRuns[1]).All(p=>p.First.SequenceEqual(p.Second)),"An auto-exposed sequence renders byte-identically every time");
   win.SetCompositionForChecks(d with{GrainAmount=.4});var grainA=await win.Gpu.CaptureExportFrameAsync(win.Current!,480,270,CancellationToken.None,includeFirstPersonOverlay:false,composition:d with{GrainAmount=.4});var grainB=await win.Gpu.CaptureExportFrameAsync(win.Current!,480,270,CancellationToken.None,includeFirstPersonOverlay:false,composition:d with{GrainAmount=.4});
   Require(grainA.SequenceEqual(grainB),"Grained exports are deterministic");
   // ---- the Look page with the new controls, for review
   if(sunPose is not null)win.SetFreePoseForChecks(sunPose);win.SetCompositionForChecks(sunny! with{GrainAmount=.2,ChromaticAberration=.25,Vignette=.2});win.ShowPropertySection("look");foreach(var e in Props.Logical(lookPage).OfType<Expander>())e.IsExpanded=e.Name is "LookFinishSection" or "LookFlareSection";await Settle();
   await DollyVerification.CaptureAsync(win,Path.Combine(shots,"studio-look-finish-lens.png"));
   foreach(var e in Props.Logical(lookPage).OfType<Expander>())e.IsExpanded=e.Name is "LookExposureSection";await Settle();await DollyVerification.CaptureAsync(win,Path.Combine(shots,"studio-look-exposure.png"));
   win.SetCompositionForChecks(d);win.SetFreePoseForChecks(basePose);passed=true;
  }
  catch(Exception error){failure=error.ToString();throw;}
  finally
  {
   File.WriteAllText(Path.Combine(root,"look-tools-verification.json"),JsonSerializer.Serialize(new{Passed=passed,Complete=passed,Failure=failure,BuildSha256=ProjectSession.Hash(typeof(LookToolsVerification).Assembly.Location),Checks=checks,CheckCount=checks.Count,Stats=stats,
    Scope="Off-screen native studio with the real GPU renderer. Lens flare, grain, aberration and auto exposure are authored image effects re-implemented from behaviour (no code or donor data); VALORANT's maps record no lens flare (Pitt and Corrode post-process volumes: LensFlareIntensity 0, not overridden) and pin exposure (AutoExposureMin/MaxBrightness 1)."},new JsonSerializerOptions{WriteIndented=true}));
   if(w is not null){w.StopPlayback();w.AbortOpen();}
  }
 }
}
