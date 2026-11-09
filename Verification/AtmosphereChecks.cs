using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Media3D;
namespace ValorantMvm;
// --verify-atmosphere <new-dir>. CPU: defaults off, ranges, the project format (unused fields not written, old projects open with the
// atmosphere off), Scene presets, resets, keys and gates, the lightning clock, the rain lattice and the cloud drift. Real GPU, off-screen
// studio on the bundled replay: determinism and seek = render (raster and traced), unused values change nothing, clouds and moving cloud
// shadows, dry under cover (cover map), wet film and puddles, ripples over time, night relight keeping the lamps, lightning, rain and
// splashes in both renderers, raster/traced sky agreement, the Sky (Sun & Sky | Clouds) and Weather panels, keys and save/reopen, and
// raster and traced stills of a clear day, clouds with shadows, dusk, a moonlit night and heavy rain on a wet street.
static partial class AtmosphereVerification
{
 static IEnumerable<T> Find<T>(DependencyObject root)where T:DependencyObject{if(root is T t)yield return t;foreach(var c in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())foreach(var d in Find<T>(c))yield return d;}
 static double Luma(byte[] p,int w,int h,double y0,double y1){double sum=0;var n=0;for(var y=(int)(y0*h);y<(int)(y1*h);y+=2)for(var x=0;x<w;x+=2){var i=(y*w+x)*4;sum+=.0722*p[i]+.7152*p[i+1]+.2126*p[i+2];n++;}return sum/Math.Max(1,n);}
 // Share of pixels in a band whose colour differs by more than `threshold` (sum of channel differences); sign: +1 brighter only, -1 darker only, 0 either.
 static double Changed(byte[] a,byte[] b,int w,int h,double y0,double y1,int threshold,int sign=0)
 {
  var n=0;var c=0;for(var y=(int)(y0*h);y<(int)(y1*h);y++)for(var x=0;x<w;x++){var i=(y*w+x)*4;var d=b[i]+b[i+1]+b[i+2]-a[i]-a[i+1]-a[i+2];var diff=Math.Abs(b[i]-a[i])+Math.Abs(b[i+1]-a[i+1])+Math.Abs(b[i+2]-a[i+2]);n++;if(diff>threshold&&(sign==0||Math.Sign(d)==sign))c++;}
  return c/(double)Math.Max(1,n);
 }
 static JsonNode Round(double v)=>JsonValue.Create(Math.Round(v,5))!;
 public static async Task RunAsync(string root)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Atmosphere verification output must be new.");if(!NativePlacement.Offscreen)throw new InvalidOperationException("Run with MVM_OFFSCREEN=1.");
  Directory.CreateDirectory(root);var shotsDir=Path.Combine(root,"screenshots");Directory.CreateDirectory(shotsDir);
  var checks=new List<string>();var stats=new JsonObject();var shots=new JsonArray();void Require(bool ok,string label){if(!ok)throw new InvalidOperationException("Failed: "+label);checks.Add(label);}
  var passed=false;string? failure=null;StudioWindow? w=null;var clock=Stopwatch.StartNew();
  try
  {
   // ================= CPU: settings, project format, presets, resets, keys
   var d=new CompositionSettings();var down=new Vector3D(0,0,-1);
   Require(!d.AtmosphereActive&&!d.Clouds&&d.Weather==0&&d.Night==0&&!d.Lightning&&AtmosphereModel.Frame(d,462000,down,false)==AtmosphereFrame.Off,"Every atmosphere effect is off by default; an untouched project's frames carry no atmosphere");
   bool Accepted(CompositionSettings s){try{s.Validate();return true;}catch(InvalidDataException){return false;}}
   Require(!Accepted(d with{CloudCoverage=1.01})&&!Accepted(d with{Weather=2})&&!Accepted(d with{CloudBaseM=49})&&!Accepted(d with{Night=-.01})&&!Accepted(d with{RainWind=20.5})&&!Accepted(d with{LightningSeed=100000})&&!Accepted(d with{MoonSize=8.5})
    &&Accepted(d with{CloudCoverage=1,Weather=1,Night=1,RainWind=20,LightningSeed=99999,CloudBaseM=5000,MoonSize=.5}),"Atmosphere values outside their ranges are refused; both ends of each range are accepted");
   var oldNames=typeof(CompositionSettings).GetProperties().Where(p=>p.CanWrite&&p.GetCustomAttributes(typeof(System.Text.Json.Serialization.JsonIgnoreAttribute),true).Length==0).Select(p=>p.Name).Except(CompositionSettings.OptionalFields).ToArray();
   var plain=JsonNode.Parse(JsonSerializer.Serialize(CompositionState.Merge(null,d with{Bloom=.3})))!.AsObject();
   Require(plain.Select(p=>p.Key).SequenceEqual(oldNames)&&!CompositionSettings.AtmosphereFields.Any(plain.ContainsKey),"A project that does not use the atmosphere saves exactly the earlier Composition fields, in the earlier order (byte-identical)");
   var used=d with{Clouds=true,CloudCoverage=.7,Weather=1,Puddles=.9,Night=.5,CustomLighting=true,Lightning=true,LightningSeed=42};var usedJson=JsonSerializer.Serialize(CompositionState.Merge(null,used));
   Require(CompositionState.Read(JsonSerializer.Deserialize<JsonElement>(usedJson))==used&&usedJson.Contains("\"CloudCoverage\"",StringComparison.Ordinal)&&!usedJson.Contains("\"CloudBaseM\"",StringComparison.Ordinal)&&!usedJson.Contains("\"RainWind\"",StringComparison.Ordinal),
    "Atmosphere settings round-trip through a project; only values that differ from their defaults are written");
   Require(CompositionState.Read(JsonSerializer.Deserialize<JsonElement>("""{"ExposureEv":0.5,"CustomLighting":true}""")) is {Clouds:false,Weather:0,Night:0,Lightning:false} old&&old.ExposureEv==.5,"An earlier project without the atmosphere fields opens with the atmosphere off");
   Require(CompositionSettings.AtmosphereFields.All(LookPresets.SceneFields.Contains)&&!CompositionSettings.AtmosphereFields.Any(LookPresets.LookFields.Contains),"Scene presets carry every atmosphere value; Look presets none");
   var parsed=LookPresets.Parse(PresetKind.Scene,"Storm night",LookPresets.Serialize(PresetKind.Scene,"Storm night",used));
   Require(CompositionSettings.AtmosphereFields.All(f=>Equals(typeof(CompositionSettings).GetProperty(f)!.GetValue(parsed),typeof(CompositionSettings).GetProperty(f)!.GetValue(used))),"A Scene preset round-trips clouds, night and weather");
   var applied=LookPresets.Copy(d with{Bloom=.4},parsed,LookPresets.SceneFields);Require(applied.Clouds&&applied.Weather==1&&applied.LightningSeed==42&&applied.Bloom==.4,"Applying a Scene preset sets the atmosphere and leaves the Look alone");
   Require(SceneEnvironmentEdits.PreserveEnvironment(used,new CompositionSettings()).Clouds&&SceneEnvironmentEdits.ResetFog(used).Weather==1&&SceneEnvironmentEdits.ResetSun(used) is {Clouds:true,Weather:1,Night:0,CustomLighting:false},
    "Reset look and Reset fog keep the atmosphere; Reset sun keeps clouds and weather and ends the night with the custom light");
   var atmKeys=SceneKeyCatalog.All.Where(c=>c.Id is "sky.night" or "sky.stars"||c.Id.StartsWith("clouds.",StringComparison.Ordinal)||c.Id.StartsWith("rain.",StringComparison.Ordinal)).ToArray();
   Require(atmKeys.Count(c=>c.Mirrors.Length>0)==16,"16 keyable atmosphere properties name the control they mirror; later additions without a counterpart name none");stats["Keyable"]=new JsonArray([..atmKeys.Select(c=>(JsonNode)c.Id)]);
   var cov=SceneKeyCatalog.Get("clouds.coverage");
   Require(!SceneKeyCatalog.GateOpen(d,cov)&&SceneKeyCatalog.GateOpen(SceneKeyCatalog.OpenGate(d,cov),cov)&&SceneKeyCatalog.GateNote(d,cov)=="Clouds are off"&&SceneKeyCatalog.OpenGate(d,SceneKeyCatalog.Get("rain.puddles")).Weather==1&&SceneKeyCatalog.GateNote(d,SceneKeyCatalog.Get("rain.puddles"))=="Weather is off",
    "Cloud and rain keys follow the Clouds and Weather switches; keying one turns its switch on");
   static SceneKey K(long t,double v)=>new(){TimeMs=t,Value=[v],Ease=SceneKeyEase.Linear};
   List<SceneKeyTrack> tracks=[new(){Property="clouds.coverage",Keys=[K(1000,.2),K(3000,.8)]},new(){Property="clouds.direction",Keys=[K(1000,170),K(3000,-170)]},new(){Property="rain.puddles",Keys=[K(1000,0),K(3000,1)]}];
   var mid=new SceneKeyAnimation(tracks).Sample(d with{Clouds=true,Weather=1},2000);
   Require(Math.Abs(mid.CloudCoverage-.5)<1e-9&&Math.Abs(Math.Abs(mid.CloudWindDirection)-180)<1e-9&&Math.Abs(mid.Puddles-.5)<1e-9,"Keyed coverage and puddles interpolate; the wind direction turns the short way across ±180°");
   var proj=CineProject.CreateNew("Atmosphere",ReplayClip.ExpectedReplaySha256,@"C:\Replays\owned.vrf",new DateTimeOffset(2026,10,22,0,0,0,TimeSpan.Zero));proj.SceneKeys=tracks;proj.Composition=CompositionState.Merge(null,used);
   var projBytes=CineProjectStore.Serialize(proj);Require(CineProjectStore.Serialize(CineProjectStore.Parse(projBytes)).AsSpan().SequenceEqual(projBytes),"A project with atmosphere settings and atmosphere keys round-trips byte-identically");
   // ---- lightning clock, rain lattice and cloud drift (absolute time, no accumulated state)
   var storm=d with{Weather=1,Lightning=true,LightningInterval=9,LightningStrength=1.5,LightningSeed=7};var other=storm with{LightningSeed=8};
   double[] Flashes(CompositionSettings s)=>[..Enumerable.Range(0,6000).Select(i=>AtmosphereModel.Lightning(s,i*.01).Flash)];
   var f1=Flashes(storm);var f2=Flashes(storm);var events=Enumerable.Range(1,f1.Length-1).Count(i=>f1[i]>0&&f1[i-1]==0);
   Require(f1.SequenceEqual(f2)&&events is >=5 and <=21&&!f1.SequenceEqual(Flashes(other))&&f1.Count(v=>v>0)<f1.Length/4,"Lightning is a function of replay time and seed: the same storm every time, several strokes per minute, a different seed strikes elsewhere in time");
   stats["LightningStrokesPerMinute"]=events;var flashPeak=Array.IndexOf(f1,f1.Max())*.01;var flashDark=Enumerable.Range(0,f1.Length).First(i=>i*.01>flashPeak+2&&f1[i]==0)*.01;
   var rainFrame=AtmosphereModel.Frame(d with{Weather=1,RainIntensity=.8,RainWind=4},500000,down,false);var cell=AtmosphereRain.CellCm(rainFrame.Rain);
   var camA=new CameraPose(1000,2000,300,0,0,0,90);var camB=camA with{X=1100,Y=1950};var la=AtmosphereRain.Lattice(rainFrame,cell,camA,500000);var lb=AtmosphereRain.Lattice(rainFrame,cell,camB,500000);
   var later=AtmosphereRain.Lattice(rainFrame,cell,camA,500100);static double P(AtmosphereRain.Window l,int id,double c,double frac,int move)=>(id+move)*c+frac;
   var dz=P(later,5,cell.Z,later.Frac.Z,later.Move.Z)-P(la,5,cell.Z,la.Frac.Z,la.Move.Z);var dx=P(later,5,cell.X,later.Frac.X,later.Move.X)-P(la,5,cell.X,la.Frac.X,la.Move.X);
   Require(la.Move==lb.Move&&la.Frac==lb.Frac&&la.Base!=lb.Base&&Math.Abs(dz-rainFrame.RainFallZ*.1)<1e-6&&Math.Abs(dx-rainFrame.RainFallX*.1)<1e-6,"A rain drop's position depends only on its cell and the replay time: the camera picks which cells are drawn, and 0.1 s later every drop has fallen exactly its velocity x 0.1 s");
   var cloudFrame=AtmosphereModel.Frame(d with{Clouds=true,CloudCoverage=.5,CloudWindSpeed=10,CloudWindDirection=30},300000,down,false);var cloudLater=AtmosphereModel.Frame(d with{Clouds=true,CloudCoverage=.5,CloudWindSpeed=10,CloudWindDirection=30},310000,down,false);
   var drift=Enumerable.Range(0,50).Max(i=>{var x=i*731.0;var y=i*-517.0;return Math.Abs(AtmosphereModel.CloudDensity(cloudFrame,x,y)-AtmosphereModel.CloudDensity(cloudLater,x+(cloudLater.CloudOffsetX-cloudFrame.CloudOffsetX),y+(cloudLater.CloudOffsetY-cloudFrame.CloudOffsetY)));});
   var moved=Math.Sqrt(Math.Pow(cloudLater.CloudOffsetX-cloudFrame.CloudOffsetX,2)+Math.Pow(cloudLater.CloudOffsetY-cloudFrame.CloudOffsetY,2));
   Require(drift<2e-3&&Math.Abs(moved-10000)<1,"Clouds drift rigidly with the wind: 10 m/s for 10 s moves the whole pattern (and its shadows) 100 m");
   if(Environment.GetEnvironmentVariable("MVM_ATMOSPHERE_CPU_ONLY")=="1"){passed=true;return;}
   // ================= GPU studio
   var (win,settle,store,session)=await OpenStudio(root,"Atmosphere check");w=win;const int W=960,H=540;var r=w.Gpu.Renderer!;
   if(Environment.GetEnvironmentVariable("MVM_ATMOSPHERE_REVIEW_ONLY")=="1"){await ReviewChecks(w,settle,Require,stats);passed=true;return;}
   async Task<ReplayFrame> At(long t,double pitch,double? yaw=null){w.SelectTab(1);w.SeekTo(t);await settle();var p=w.Current!.Camera with{Pitch=pitch};if(yaw is { } y)p=p with{Yaw=y};w.SelectTab(0);w.SetFreePoseForChecks(p);w.SeekTo(t);await settle();return w.Current!;}
   async Task<ReplayFrame> AtPose(long t,CameraPose pose){w.SelectTab(0);w.SetFreePoseForChecks(pose);w.SeekTo(t);await settle();return w.Current!;}
   Task<byte[]> R(ReplayFrame f,CompositionSettings s)=>w.Gpu.CaptureExportFrameAsync(f,W,H,CancellationToken.None,false,null,s);
   Task<byte[]> T(ReplayFrame f,CompositionSettings s,int spp)=>w.Gpu.CapturePathTracedFrameAsync(f,W,H,spp,null,false,s);
   void Shot(byte[] px,string name,string what){var path=Path.Combine(shotsDir,name+".png");Save(px,W,H,path);shots.Add(new JsonObject{["File"]=Path.GetRelativePath(root,path),["What"]=what});}
   var street=await At(710000,-14);var plaza=await At(190000,12);var nightPose=await At(470000,10);
   stats["Poses"]=new JsonObject{["Street"]=$"{street.TimeMs} {street.Camera}",["Plaza"]=$"{plaza.TimeMs} {plaza.Camera}",["Night"]=$"{nightPose.TimeMs} {nightPose.Camera}"};
   var rain=d with{Clouds=true,CloudCoverage=.9,Weather=1,RainIntensity=.9,RainWind=3,Wetness=1,Puddles=.65,Ripples=1.2,Splashes=.8};
   // ---- determinism and seek = render
   var s1=await R(street,rain);var s2=await R(street,rain);_=await R(plaza,rain);var s3=await R(street,rain);
   Require(s1.AsSpan().SequenceEqual(s2)&&s1.AsSpan().SequenceEqual(s3),"Raster: the same frame renders byte-identically, also after rendering another time and place in between (seek = render)");
   var t1=await T(street,rain,16);_=await T(plaza,rain,4);var t2=await T(street,rain,16);Require(t1.AsSpan().SequenceEqual(t2),"Path traced: the same frame and samples render byte-identically after another frame in between");
   // ---- unused values change nothing
   var plainDay=await R(plaza,d);var unused=await R(plaza,d with{CloudCoverage=.9,CloudWindSpeed=40,Wetness=.1,Puddles=1,RainIntensity=1,Stars=1,MoonSize=5,Night=1,Lightning=true});
   Require(plainDay.AsSpan().SequenceEqual(unused),"Atmosphere values whose switch is off (clouds off, weather off, night without the custom light) leave the frame byte-identical");
   var plainTrace=await T(plaza,d,4);var unusedTrace=await T(plaza,d with{CloudCoverage=.9,CloudWindSpeed=40,Wetness=.1,Puddles=1,RainIntensity=1,Stars=1,MoonSize=5,Night=1,Lightning=true},4);
   Require(plainTrace.AsSpan().SequenceEqual(unusedTrace),"Path traced: unused atmosphere values with every switch off leave the frame byte-identical");
   // ---- clouds and cloud shadows
   var clouds=d with{Clouds=true,CloudCoverage=.55,CloudShadows=.9};var cl=await R(plaza,clouds);var noShadow=await R(plaza,clouds with{CloudShadows=0});
   var skyChange=Changed(plainDay,cl,W,H,0,.22,24);var shadowChange=Changed(noShadow,cl,W,H,.55,1,12);var shadowDark=Changed(noShadow,cl,W,H,.55,1,12,-1);
   stats["Clouds"]=new JsonObject{["SkyChanged"]=Round(skyChange),["GroundChangedByShadows"]=Round(shadowChange),["GroundDarkenedByShadows"]=Round(shadowDark),["GroundLumaLit"]=Round(Luma(noShadow,W,H,.55,1)),["GroundLumaShadowed"]=Round(Luma(cl,W,H,.55,1))};
   Require(skyChange>.08,"Clouds are drawn into the sky");Require(shadowChange>.03&&shadowDark>shadowChange*.9,"Cloud shadows darken the sunlit ground (and only darken it)");
   var plazaLater=await AtPose(194000,plaza.Camera);var clLater=await R(plazaLater,clouds);var drifted=Changed(cl,clLater,W,H,0,.22,24);stats["Clouds"]!["SkyChangedAfter4s"]=Round(drifted);
   Require(drifted>.005,"Four seconds later the clouds have drifted (same view)");
   // ---- weather: dry under cover, wet film, puddles, ripples, rain, splashes
   // An interior under an opaque roof: the first recorded camera (looking slightly down) whose cover map finds a roof above it.
   ReplayFrame? covered=null;foreach(var t in new long[]{270000,590000,510000,790000,350000,910000}){var f=await At(t,-10);_=await R(f,rain);if(r.CoverHeightForChecks(f.Camera.X,f.Camera.Y)>f.Camera.Z+50){covered=f;break;}}
   Require(covered is not null,"A recorded camera stands under an opaque roof (cover map)");var arcade=covered!;stats["Poses"]!["Covered"]=$"{arcade.TimeMs} {arcade.Camera}";
   var dryArcade=await R(arcade,rain with{Wetness=0,Puddles=0});var wetArcade=await R(arcade,rain);var coveredHeight=r.CoverHeightForChecks(arcade.Camera.X,arcade.Camera.Y);var arcadeChange=Changed(dryArcade,wetArcade,W,H,.55,1,18);
   var dryStreet=await R(street,d);var wetStreet=await R(street,d with{Weather=1,RainIntensity=0,Wetness=1,Puddles=0});var streetCovered=r.CoverHeightForChecks(street.Camera.X,street.Camera.Y);var openHeight=streetCovered;
   stats["Cover"]=new JsonObject{["ArcadeEyeZ"]=Round(arcade.Camera.Z),["ArcadeCoverZ"]=Round(coveredHeight),["StreetEyeZ"]=Round(street.Camera.Z),["StreetCoverZ"]=double.IsNegativeInfinity(openHeight)?"open":Round(openHeight),["CoverRenders"]=r.CoverRenders,["ArcadeFloorChanged"]=Round(arcadeChange)};
   Require(coveredHeight>arcade.Camera.Z&&(double.IsNegativeInfinity(openHeight)||openHeight<street.Camera.Z),"The top-down cover map finds a roof above the arcade camera and open sky above the street camera");
   var wetDark=Luma(dryStreet,W,H,.66,1)-Luma(wetStreet,W,H,.66,1);var wetChanged=Changed(dryStreet,wetStreet,W,H,.66,1,9);stats["Wet"]=new JsonObject{["StreetLumaDry"]=Round(Luma(dryStreet,W,H,.66,1)),["StreetLumaWet"]=Round(Luma(wetStreet,W,H,.66,1)),["StreetChanged"]=Round(wetChanged)};
   var down75=await AtPose(street.TimeMs,street.Camera with{Pitch=-75});var overcast=SceneKeyCatalog.OpenGate(d,SceneKeyCatalog.Get("sun.intensity")) with{SunIntensity=0};var dryDown=await R(down75,overcast);var wetDown=await R(down75,overcast with{Weather=1,RainIntensity=0,Wetness=1,Puddles=0});var downDark=Luma(dryDown,W,H,.3,1)-Luma(wetDown,W,H,.3,1);
   stats["Wet"]!["LookingDownLumaDry"]=Round(Luma(dryDown,W,H,.3,1));stats["Wet"]!["LookingDownLumaWet"]=Round(Luma(wetDown,W,H,.3,1));
   Require(wetChanged>.25,"The wet film changes the open street at grazing angles (smoother, more reflective film)");
   Require(arcadeChange<.05&&arcadeChange<wetChanged/8,$"Under cover the floor stays dry: the wet film and puddles of heavy rain change {arcadeChange:P1} of the covered arcade floor (only its edge toward the open arch), against {wetChanged:P0} of the open street");Require(downDark>1,"Seen from above with no direct sun (little reflection, no highlight) the wet street is darker: the darker wet albedo");
   // Puddles and ripples in the museum square, where flat open ground fills the lower frame.
   var square=await At(462000,-15);var squareLater=await AtPose(462300,square.Camera);var wetOnly=d with{Weather=1,RainIntensity=0,Wetness=.9,Puddles=0};var puddled=wetOnly with{Puddles=.8};
   var puddleOff=await R(square,wetOnly);var puddleOn=await R(square,puddled);var puddleShare=Changed(puddleOff,puddleOn,W,H,.55,1,12);
   var raining=puddled with{RainIntensity=.8,Ripples=1.5};var calm=await R(square,raining with{Ripples=0});var rippled=await R(square,raining);var rippleShare=Changed(calm,rippled,W,H,.55,1,6);
   var dryNow=await R(square,d);var dryLater=await R(squareLater,d);var puddleLater=await R(squareLater,puddled);var baseMoves=Changed(dryNow,dryLater,W,H,.55,1,6);
   var ripple=Changed(puddleOn,puddleLater,W,H,.55,1,6)-baseMoves;stats["Puddles"]=new JsonObject{["Pose"]=$"{square.TimeMs} {square.Camera}",["GroundChanged"]=Round(puddleShare),["RippledPixels"]=Round(rippleShare),["RippleChangeAfter300ms"]=Round(ripple),["DryChangeAfter300ms"]=Round(baseMoves)};
   Require(puddleShare is >.03 and <.85,"Puddles cover part of the open flat ground, not all of it");Require(rippleShare>.005,"In the rain, drop ripples bend the puddle surface (same frame, ripples off against on)");Require(ripple>.003,"The ripples animate over replay time (beyond what the replay itself changes)");
   var noRain=await R(street,rain with{RainIntensity=0});var rainParticles=r.LastRainParticles;var streaks=Changed(noRain,s1,W,H,0,.6,10);stats["Rain"]=new JsonObject{["StreakPixels"]=Round(streaks),["Particles"]=rainParticles,["SplashCells"]=r.LastSplashCells};
   Require(streaks>.01&&rainParticles>1000,"Rain streaks are drawn (raster)");
   var tNoRain=await T(street,rain with{RainIntensity=0},16);var tStreaks=Changed(tNoRain,t1,W,H,0,.6,14);stats["Rain"]!["TracedStreakPixels"]=Round(tStreaks);Require(tStreaks>.01,"Rain streaks and splashes are traced too");
   // ---- night relight keeps the lamps; its sky share follows Map bounce
   var moon=AtmosphereModel.TimeOfDay(d,2) with{SunAzimuth=CameraMath.Wrap(SceneEnvironmentEdits.CameraAzimuth(nightPose.Camera)-18),SunElevation=24,AutoExposure=false,AutoExposureCompensation=0};
   var night=await R(nightPose,moon);Environment.SetEnvironmentVariable("MVM_ATMOSPHERE_NIGHT_LAMPS_OFF","1");byte[] noLamps;try{noLamps=await R(nightPose,moon);}finally{Environment.SetEnvironmentVariable("MVM_ATMOSPHERE_NIGHT_LAMPS_OFF",null);}
   var brighter=Changed(noLamps,night,W,H,.3,1,6,1);var darker=Changed(noLamps,night,W,H,.3,1,6,-1);var fullBake=await R(nightPose,moon with{BakedBounce=1});
   stats["Night"]=new JsonObject{["LampLitPixels"]=Round(brighter),["DarkerWithLamps"]=Round(darker),["Lamps"]=r.LampGridLamps,["LumaNight"]=Round(Luma(night,W,H,.3,1)),["LumaWithoutLamps"]=Round(Luma(noLamps,W,H,.3,1)),["LumaFullBake"]=Round(Luma(fullBake,W,H,.3,1))};
   Require(r.LampGridLamps>0&&brighter>.004&&darker<.0005,"At night the map lamps keep their baked light: lamp-lit surfaces stay brighter than with the lamps scaled like the sky, and nothing gets darker");
   Require(Luma(fullBake,W,H,.3,1)>Luma(night,W,H,.3,1)*1.3,"The bake's sky share follows Map bounce at night");
   // ---- lightning
   var stormFrame=d with{Clouds=true,CloudCoverage=.9,Weather=1,RainIntensity=.0,Wetness=.5,Lightning=true,LightningInterval=9,LightningStrength=1.5,LightningSeed=7};
   var peakFrame=await AtPose((long)Math.Round(flashPeak*1000),plaza.Camera);var darkFrame=await AtPose((long)Math.Round(flashDark*1000),plaza.Camera);var flashOn=await R(peakFrame,stormFrame);var flashOff=await R(darkFrame,stormFrame);
   stats["Lightning"]=new JsonObject{["PeakS"]=Round(flashPeak),["DarkS"]=Round(flashDark),["SkyLumaFlash"]=Round(Luma(flashOn,W,H,0,.2)),["SkyLumaDark"]=Round(Luma(flashOff,W,H,0,.2))};
   Require(Luma(flashOn,W,H,0,.2)>Luma(flashOff,W,H,0,.2)+6,"A lightning stroke lights the sky at its seeded time");
   // ---- raster and traced agree on the sky
   var tCl=await T(plaza,clouds,16);var skyDiff=Math.Abs(Luma(tCl,W,H,0,.12)-Luma(cl,W,H,0,.12));stats["SkyAgreement"]=Round(skyDiff);Require(skyDiff<14,"The traced sky and the raster sky are the same sky (mean sky luma within 14 levels)");
   var tPuddleOff=await T(square,wetOnly,24);var tPuddleOn=await T(square,puddled,24);var tPuddle=Changed(tPuddleOff,tPuddleOn,W,H,.55,1,14);
   stats["Puddles"]!["TracedGroundChanged"]=Round(tPuddle);Require(tPuddle>.03,"Traced puddles change the ground (true reflections)");
   // ---- timings
   var sw=Stopwatch.StartNew();for(var i=0;i<4;i++)_=await R(street,d);var plainMs=sw.Elapsed.TotalMilliseconds/4;sw.Restart();for(var i=0;i<4;i++)_=await R(street,rain);var rainMs=sw.Elapsed.TotalMilliseconds/4;
   stats["RasterStillMs"]=new JsonObject{["Plain"]=Round(plainMs),["HeavyRain"]=Round(rainMs),["Size"]=$"{W}x{H} (2x2 supersampled export)"};
   await PanelChecks(w,settle,store,session,Require,stats,shots,shotsDir,root);
   // ================= stills: raster and traced
   const int Spp=128;
   async Task Pair(ReplayFrame f,CompositionSettings s,string name,string what){Shot(await R(f,s),name+"-raster",what+" (raster)");Shot(await T(f,s,Spp),name+"-traced",what+$" (path traced, {Spp} spp)");}
   // Ground-level shots (from higher up the path tracer also sees Pearl's backdrop meshes above the dome, which the raster fog hides).
   var square18=await AtPose(190000,plaza.Camera with{Pitch=16});var street16=await AtPose(190000,plaza.Camera with{Pitch=8});
   var clear=AtmosphereModel.TimeOfDay(d,0) with{SunAzimuth=CameraMath.Wrap(SceneEnvironmentEdits.CameraAzimuth(square18.Camera)+130),SunElevation=45,Clouds=true,CloudCoverage=.12,CloudSoftness=.35};
   await Pair(square18,clear,"1-clear-day","Clear day: Day look with a few clouds");
   await Pair(street16,clouds with{CustomLighting=true,SunAzimuth=CameraMath.Wrap(SceneEnvironmentEdits.CameraAzimuth(street16.Camera)+130),SunElevation=35,CloudCoverage=.5,CloudShadows=1},"2-clouds-shadows","Clouds with their shadows moving over the streets");
   var duskPose=await At(830000,6);var dusk=AtmosphereModel.TimeOfDay(d,1) with{SunAzimuth=CameraMath.Wrap(SceneEnvironmentEdits.CameraAzimuth(duskPose.Camera)+22)};
   await Pair(duskPose,dusk,"3-dusk","Dusk look: low warm sun toward the camera, glowing horizon");
   await Pair(nightPose,AtmosphereModel.TimeOfDay(d,2) with{SunAzimuth=CameraMath.Wrap(SceneEnvironmentEdits.CameraAzimuth(nightPose.Camera)-18),SunElevation=24},"4-moonlit-night","Moonlit night: moon light, night sky, stars, lamps kept, auto exposure");
   await Pair(street,AtmosphereModel.WeatherLook(d,2) with{Lightning=false,Puddles=.7},"5-heavy-rain-street","Heavy rain: wet street, puddles with reflections, ripples, streaks and splashes");
   await ReviewChecks(w,settle,Require,stats);
   passed=true;
  }
  catch(Exception error){failure=error.ToString();throw;}
  finally
  {
   var evidence=new JsonObject{["Passed"]=passed,["BuildSha256"]=ProjectSession.Hash(typeof(AtmosphereVerification).Assembly.Location),["CheckCount"]=checks.Count,["Checks"]=new JsonArray([..checks.Select(c=>(JsonNode)c)]),["Stats"]=stats,["Screenshots"]=shots,["Seconds"]=Round(clock.Elapsed.TotalSeconds),["Failure"]=failure};
   File.WriteAllText(Path.Combine(root,"atmosphere-verification.json"),evidence.ToJsonString(new JsonSerializerOptions{WriteIndented=true}));w?.Close();
  }
 }
}
