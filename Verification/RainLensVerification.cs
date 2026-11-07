using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
namespace ValorantMvm;

// Rain on lens (LensRain.cs, Scene > Weather > Rain on lens).
// Run (CPU/WPF, no GL): the settings and their saving, the drop model (rain-driven landing, size, beading, running, drying after the rain
// stops, determinism by replay time), the refraction pass on 8- and 16-bit frames, the Scene keys and the Weather rows.
// --verify-rain-lens <new-dir>
static partial class RainLensVerification
{
 static byte[] Gradient(int w,int h){var p=new byte[w*h*4];for(var y=0;y<h;y++)for(var x=0;x<w;x++){var i=(y*w+x)*4;var v=(byte)Math.Clamp(255-y*255/(h-1),0,255);p[i]=(byte)(x*255/(w-1));p[i+1]=v;p[i+2]=(byte)(255-v/2);p[i+3]=255;}return p;}
 static int Changed(byte[] a,byte[] b){var n=0;for(var i=0;i<a.Length;i+=4)if(a[i]!=b[i]||a[i+1]!=b[i+1]||a[i+2]!=b[i+2])n++;return n;}
 internal static int Run(string output)
 {
  output=Path.GetFullPath(output);if(Directory.Exists(output)||File.Exists(output))throw new IOException("Use a new rain-on-lens verification output directory.");Directory.CreateDirectory(output);
  var checks=new List<string>();var stats=new JsonObject();void Check(bool ok,string name){if(!ok)throw new InvalidDataException("Rain on lens failed: "+name);checks.Add(name);}
  var savedKeys=RenderSettings.SceneKeys;var savedComposition=RenderSettings.CaptureComposition();var savedOff=Environment.GetEnvironmentVariable("MVM_RAIN_LENS_OFF");Environment.SetEnvironmentVariable("MVM_RAIN_LENS_OFF",null);
  try
  {
   RenderSettings.SceneKeys=SceneKeyAnimation.Empty;var d=new CompositionSettings();
   // ---- settings: off by default, saved only when used, ranges
   Check(!d.RainLens&&d.RainLensAmount==.5&&d.RainLensDropSize==1&&!d.RainLensActive&&!d.HasFinishEffects,"Rain on lens is off by default");
   var rain=AtmosphereModel.WeatherLook(d,1);Check(!rain.RainLensActive&&rain.Raining,"The weather looks do not turn rain on the lens on");
   var lens=rain with{RainLens=true};Check(lens.RainLensActive&&lens.HasFinishEffects&&!(lens with{Weather=0}).RainLensActive,"Rain on lens acts only while the weather is on");
   var plain=JsonNode.Parse(JsonSerializer.Serialize(CompositionState.Merge(null,rain)))!.AsObject();
   Check(!plain.ContainsKey(nameof(CompositionSettings.RainLens))&&!plain.ContainsKey(nameof(CompositionSettings.RainLensAmount))&&!plain.ContainsKey(nameof(CompositionSettings.RainLensDropSize)),"A project without rain on the lens saves no new field (byte-identical project files)");
   var used=JsonNode.Parse(JsonSerializer.Serialize(CompositionState.Merge(null,lens with{RainLensAmount=.8})))!.AsObject();
   Check(used.ContainsKey(nameof(CompositionSettings.RainLens))&&used.ContainsKey(nameof(CompositionSettings.RainLensAmount))&&!used.ContainsKey(nameof(CompositionSettings.RainLensDropSize)),"Only the rain-on-lens values that differ from the defaults are saved");
   Check(CompositionState.Read(JsonSerializer.Deserialize<JsonElement>(JsonSerializer.Serialize(CompositionState.Merge(null,lens with{RainLensAmount=.8,RainLensDropSize=2.5}))))==lens with{RainLensAmount=.8,RainLensDropSize=2.5},"Rain on lens round-trips through the project file");
   static bool Accepted(CompositionSettings s){try{s.Validate();return true;}catch(InvalidDataException){return false;}}
   Check(!Accepted(d with{RainLensAmount=1.01})&&!Accepted(d with{RainLensAmount=-.01})&&!Accepted(d with{RainLensDropSize=.2})&&!Accepted(d with{RainLensDropSize=3.1})&&Accepted(d with{RainLensAmount=1,RainLensDropSize=3})&&Accepted(d with{RainLensAmount=0,RainLensDropSize=.25}),"Amount 0-1 and drop size 0.25-3 are enforced");
   Check(LookPresets.SceneFields.Contains(nameof(CompositionSettings.RainLens))&&LookPresets.SceneFields.Contains(nameof(CompositionSettings.RainLensDropSize))&&!LookPresets.LookFields.Contains(nameof(CompositionSettings.RainLens)),"Rain on lens belongs to Scene presets");
   var reset=AtmosphereModel.ResetWeather(lens with{RainLensAmount=.9,RainLensDropSize=2});Check(!reset.RainLens&&reset.RainLensAmount==d.RainLensAmount&&reset.RainLensDropSize==d.RainLensDropSize,"Reset weather turns rain on the lens off and restores its values");
   Check(d.WithAtmosphereOf(lens with{RainLensAmount=.9}) is {RainLens:true,RainLensAmount:.9},"Resets that keep the atmosphere keep rain on the lens");
   Check(AtmosphereModel.WeatherReadout(lens).Contains("lens",StringComparison.Ordinal)&&!AtmosphereModel.WeatherReadout(rain).Contains("lens",StringComparison.Ordinal),"The Weather readout mentions drops on the lens");
   // ---- the drop model
   const double aspect=16/9d;
   int Count(CompositionSettings s,double ms)=>LensRain.Drops(s,ms,aspect).Count(x=>x.Kind==0);
   double Mean(Func<double,int> f){var n=0;for(var t=20000;t<80000;t+=1370)n+=f(t);return n/44d;}
   var at=31234.0;var drops=LensRain.Drops(lens,at,aspect);stats["DropsAt31s"]=drops.Length;
   Check(drops.Length>0&&drops.All(x=>float.IsFinite(x.X0)&&float.IsFinite(x.Y1)&&x.Radius>0&&x.Alpha>0&&x.Alpha<=1),"Drops are on the lens while it rains");
   Check(LensRain.Drops(lens,at,aspect).SequenceEqual(drops),"The same replay time always gives the same drops (seeded by time, no wall clock)");
   Check(!LensRain.Drops(lens,at+500,aspect).SequenceEqual(drops),"The drops change as replay time moves");
   Check(LensRain.Drops(lens with{RainLens=false},at,aspect).Length==0&&LensRain.Drops(lens with{Weather=0},at,aspect).Length==0&&LensRain.Drops(lens with{RainIntensity=0},at,aspect).Length==0,"No drops when rain on the lens, the weather or the rain is off");
   var light=Mean(t=>Count(lens with{RainIntensity=.2},t));var heavy=Mean(t=>Count(lens with{RainIntensity=1},t));var few=Mean(t=>Count(lens with{RainIntensity=1,RainLensAmount=.15},t));var many=Mean(t=>Count(lens with{RainIntensity=1,RainLensAmount=1},t));
   stats["MeanDropsLight"]=light;stats["MeanDropsHeavy"]=heavy;stats["MeanDropsAmount015"]=few;stats["MeanDropsAmount1"]=many;
   Check(light>=1&&heavy>light*2.5,"Heavier rain lands more drops");Check(many>few*3,"Amount sets how many drops reach the lens");
   double Radius(CompositionSettings s){var r=new List<double>();for(var t=20000;t<80000;t+=1370)r.AddRange(LensRain.Drops(s,t,aspect).Where(x=>x.Kind==0).Select(x=>(double)x.Radius));return r.Count==0?0:r.Average();}
   var small=Radius(lens with{RainLensDropSize=.5});var big=Radius(lens with{RainLensDropSize=2});stats["MeanRadiusSize05"]=small;stats["MeanRadiusSize2"]=big;
   Check(small>0&&big>small*3,"Drop size scales the drops");
   Check(drops.All(x=>x.Kind==0?x.Radius<.08f:x.Radius<.03f),"Drops are small dots on the lens (under 8 % of the frame height)");
   // Runners leave a trail and move down the glass; the satellite dots of a splash appear around a fresh drop.
   var runs=new List<(LensRain.Drop A,LensRain.Drop B)>();for(var t=20000;t<80000&&runs.Count<5;t+=250){var a=LensRain.Drops(lens with{RainIntensity=1,RainLensAmount=1},t,aspect);var b=LensRain.Drops(lens with{RainIntensity=1,RainLensAmount=1},t+200,aspect);foreach(var tr in a.Where(x=>x.Kind==1))if(b.FirstOrDefault(x=>x.Kind==1&&x.Slot==tr.Slot&&x.LandedS==tr.LandedS) is {Radius:>0} next)runs.Add((tr,next));}
   Check(runs.Count>0&&runs.All(r=>r.A.Y1>r.A.Y0&&r.B.Y1>r.A.Y1&&r.B.Y0==r.A.Y0),"Some drops run down the lens, leaving a trail from where they landed");
   var fresh=Enumerable.Range(0,400).Select(i=>LensRain.Drops(lens with{RainIntensity=1,RainLensAmount=1},20000+i*37,aspect)).SelectMany(x=>x).Where(x=>x.Kind==2).ToArray();
   Check(fresh.Length>0&&fresh.All(x=>x.Radius<.02f),"Fresh drops splash small satellite dots");
   var beads=Enumerable.Range(0,60).Select(i=>LensRain.Drops(lens,20000+i*1000,aspect)).SelectMany(x=>x).Where(x=>x.Kind==0).GroupBy(x=>(x.Slot,x.LandedS)).ToArray();
   var lasting=beads.Count(g=>g.Count()>=2);stats["DropsSeenOnTwoSeconds"]=lasting;Check(lasting>0,"Some drops bead and stay on the lens for seconds");
   // Every drop landed while it was raining, at or before this frame, and lives a bounded time.
   Check(drops.All(x=>x.LandedS<=at/1000&&x.LandedS>at/1000-LensRain.MaxLifeS),"Each drop landed before this frame and dries within the longest lifetime");
   // ---- drying: rain keyed off mid-shot. The glass dries; drops do not vanish at the cut and no new drops land.
   const long off=40000;
   RenderSettings.Composition=lens with{RainIntensity=1,RainLensAmount=1};
   RenderSettings.SceneKeys=new SceneKeyAnimation([new SceneKeyTrack{Property="rain.intensity",Keys=[new SceneKey{TimeMs=10000,Value=[1],Ease=SceneKeyEase.Hold},new SceneKey{TimeMs=off,Value=[0],Ease=SceneKeyEase.Hold},new SceneKey{TimeMs=200000,Value=[0],Ease=SceneKeyEase.Hold}]}]);
   CompositionSettings At(double ms)=>RenderSettings.CompositionAt((long)ms);
   var beforeOff=LensRain.Drops(At(off-1),off-1,aspect);var after=new[]{50,500,1500,3000,5000,7500}.Select(ms=>LensRain.Drops(At(off+ms),off+ms,aspect)).ToArray();
   int Main(LensRain.Drop[] x)=>x.Count(y=>y.Kind==0);double Wet(LensRain.Drop[] x)=>x.Where(y=>y.Kind==0).Sum(y=>(double)y.Alpha*y.Radius*y.Radius);
   stats["DryingDrops"]=new JsonArray(after.Select(x=>(JsonNode)Main(x)).Prepend(Main(beforeOff)).ToArray());stats["DryingWetArea"]=new JsonArray(after.Select(x=>(JsonNode)Wet(x)).Prepend(Wet(beforeOff)).ToArray());
   Check(At(off+50).RainIntensity==0&&Main(beforeOff)>10,"Keyed rain stops at the cut with many drops on the lens");
   Check(Main(after[0])>=Main(beforeOff)*.8,"Turning the rain off does not clear the lens (drops are still there just after)");
   Check(after.SelectMany(x=>x).All(x=>x.LandedS<off/1000d),"No drop lands after the rain stops");
   Check(Wet(after[1])<Wet(beforeOff)&&Wet(after[2])<Wet(after[1])&&Wet(after[3])<Wet(after[2])&&Wet(after[4])<Wet(after[3]),"The lens dries out steadily after the rain stops");Check(Main(after[3])>0,"The lens is still wet three seconds after the rain stops");
   Check(Main(after[^1])==0,"The lens is dry several seconds after the rain stops");
   // Once the rain is off no new drops knock the old ones off: those left dry more slowly than they would in the rain.
   RenderSettings.SceneKeys=SceneKeyAnimation.Empty;var steady=LensRain.Drops(lens with{RainIntensity=1,RainLensAmount=1},off+1500,aspect).Where(x=>x.LandedS<off/1000d&&x.Kind==0).ToArray();
   Check(Wet(after[2])>steady.Sum(y=>(double)y.Alpha*y.Radius*y.Radius),"Without new rain the drops left on the lens dry more slowly than in the rain");
   RenderSettings.Composition=savedComposition;
   // ---- the pass: refraction, determinism, untouched pixels, off = byte-identical
   const int w=320,h=180;var image=Gradient(w,h);
   Check(LensRain.Apply(image,w,h,rain,(long)at).SequenceEqual(image)&&CompositionProcessor.ApplyFilm(image,w,h,rain,(long)at).SequenceEqual(image),"Without rain on the lens the finish leaves the frame byte-identical");
   var grained=rain with{GrainAmount=.4};Check(CompositionProcessor.ApplyFilm(image,w,h,grained,(long)at).SequenceEqual(FilmGrain.Apply(image,w,h,grained,(long)at)),"Without rain on the lens the finish is exactly the film grain");
   var shaded=CompositionProcessor.ApplyFilm(image,w,h,lens,(long)at);var changed=Changed(image,shaded);stats["ChangedPixels320"]=changed;
   Check(changed>50&&changed<w*h/4,"Rain on the lens changes the pixels under the drops and leaves the rest");
   Check(CompositionProcessor.ApplyFilm(image,w,h,lens,(long)at).SequenceEqual(shaded),"The pass renders the same bytes every time");
   Check(image.SequenceEqual(Gradient(w,h)),"The pass never writes into its input");
   Environment.SetEnvironmentVariable("MVM_RAIN_LENS_OFF","1");var hatch=CompositionProcessor.ApplyFilm(image,w,h,lens,(long)at);Environment.SetEnvironmentVariable("MVM_RAIN_LENS_OFF",null);
   Check(hatch.SequenceEqual(image),"MVM_RAIN_LENS_OFF=1 draws no drops");
   // One big drop over a top-bright/bottom-dark picture shows it upside down (a water bead is a tiny ball lens), with a highlight at the top left.
   var one=new LensRain.Drop(.5f*w/h,.5f,.5f*w/h,.5f,.12f,1,0,0,0);var lensed=LensRain.Shade(image,w,h,[one]);
   int G(byte[] p,int x,int y)=>p[(y*w+x)*4+1];var cx=w/2;var cy=h/2;var r=(int)(.12*h);
   Check(G(lensed,cx,cy-r/2)<G(lensed,cx,cy+r/2)&&G(image,cx,cy-r/2)>G(image,cx,cy+r/2),"The picture inside a drop is refracted upside down");
   Check(G(lensed,cx,cy-2*r)==G(image,cx,cy-2*r)&&G(lensed,cx+2*r,cy)==G(image,cx+2*r,cy),"Pixels outside the drop are untouched");
   var grey=new byte[w*h*4];for(var i=0;i<grey.Length;i++)grey[i]=(byte)(i%4==3?255:110);var bead=LensRain.Shade(grey,w,h,[one]);
   var hx=cx-(int)(.35*r);var hy=cy-(int)(.42*r);var rimX=cx-(int)(.93*r);stats["GreyBead"]=new JsonArray(G(bead,hx,hy),G(bead,cx,cy),G(bead,rimX,cy));
   Check(G(bead,hx,hy)>G(bead,cx,cy)+40&&G(bead,rimX,cy)<G(bead,cx,cy)-10,"A drop has a highlight at its top left and a darker rim");
   // Letterbox bars get no drops.
   var boxed=LensRain.Shade(image,w,h,[new LensRain.Drop(.5f*w/h,.02f,.5f*w/h,.02f,.05f,1,0,0,0)],w/(2.39*h));Check(boxed.AsSpan(0,w*4*10).SequenceEqual(image.AsSpan(0,w*4*10)),"Letterbox bars get no drops");
   // Resolution independent: the same drops cover the same share of the frame at 720p and 1080p.
   var c720=Changed(Gradient(1280,720),LensRain.Apply(Gradient(1280,720),1280,720,lens,(long)at))/(1280d*720);var c1080=Changed(Gradient(1920,1080),LensRain.Apply(Gradient(1920,1080),1920,1080,lens,(long)at))/(1920d*1080);
   stats["Coverage720"]=c720;stats["Coverage1080"]=c1080;Check(c720>0&&Math.Abs(c720-c1080)<c720*.25,"The drops are the same at every output size");
   // 16-bit display frames (deep exports) take the same pass.
   var deep=new ushort[w*h*4];for(var i=0;i<w*h;i++){deep[i*4]=(ushort)(image[i*4+2]*257);deep[i*4+1]=(ushort)(image[i*4+1]*257);deep[i*4+2]=(ushort)(image[i*4]*257);deep[i*4+3]=65535;}
   var deepShaded=CompositionProcessor.ApplyFilm(deep,w,h,lens,(long)at);var worst=0;for(var i=0;i<w*h;i++){worst=Math.Max(worst,Math.Abs(deepShaded[i*4]/257-shaded[i*4+2]));worst=Math.Max(worst,Math.Abs(deepShaded[i*4+1]/257-shaded[i*4+1]));}
   stats["Deep16WorstLevel"]=worst;Check(worst<=3&&deepShaded[3]==65535,"16-bit frames get the same drops (within 3 levels of the 8-bit pass), alpha kept");
   Check(CompositionProcessor.ApplyFilm(deep,w,h,rain,(long)at).SequenceEqual(deep),"16-bit frames without rain on the lens are untouched");
   // GPU upload: eight floats a drop, in drawing order.
   var packed=LensRain.Pack(drops);Check(packed.Length==drops.Length*LensRain.Stride&&packed[0]==drops[0].X0&&packed[4]==drops[0].Radius&&packed[6]==drops[0].Kind,"Drops pack eight floats each for the viewport pass");
   Check(drops.Select(x=>x.Kind).SequenceEqual(drops.Select(x=>x.Kind).OrderBy(k=>k==1?0:k==2?1:2)),"Trails draw first, then splash dots, then the drops over them");
   // ---- Scene keys: Amount and Drop size are keyable under the rain switch and the lens switch
   var amount=SceneKeyCatalog.Find("rain.lens-amount");var size=SceneKeyCatalog.Find("rain.lens-size");
   Check(amount is {Min:0,Max:1,Gate:SceneKeyGate.Rain}&&size is {Min:.25,Max:3,Gate:SceneKeyGate.Rain},"Amount and Drop size are scene-key channels with the settings' ranges");
   Check(!SceneKeyCatalog.GateOpen(rain,amount!)&&SceneKeyCatalog.GateOpen(lens,amount!)&&!SceneKeyCatalog.GateOpen(lens with{Weather=0},size!)&&SceneKeyCatalog.GateNote(rain,amount!)=="Rain on lens is off","Lens keys act only with rain on the lens and the weather on");
   Check(SceneKeyCatalog.OpenGate(d,amount!) is {RainLens:true,Weather:1}&&SceneKeyCatalog.OpenGate(d,SceneKeyCatalog.Get("rain.intensity")) is {RainLens:false},"Keying a lens value turns rain on the lens (and the weather) on; other rain keys do not");
   Check(SceneKeyCatalog.CopyGates(d,lens).RainLens,"The lens switch is undone with the key that opened it");
   Check(amount!.Write(lens,[.25]).RainLensAmount==.25&&size!.Read(lens with{RainLensDropSize=2})[0]==2,"The channels read and write the settings");
   // ---- Weather rows (real panel, CPU)
   var model=rain;var panel=new SceneEnvironmentPanel(()=>new CameraPose(0,0,0,0,0,0,90),()=>model,v=>model=v);
   IEnumerable<DependencyObject> Walk(DependencyObject root){yield return root;foreach(var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())foreach(var nested in Walk(child))yield return nested;}
   var toggle=Walk(panel).OfType<CheckBox>().SingleOrDefault(c=>c.Name=="SceneRainLens");
   Check(toggle is not null&&toggle.ToolTip is string tip&&tip.Length>20&&!Walk(panel).OfType<TextBlock>().Any(t=>t.Text.Contains("lens",StringComparison.OrdinalIgnoreCase)&&t.Text.Length>60),"Weather has a 'Rain on lens' switch with a tooltip (no help text)");
   var order=Walk(panel).OfType<FrameworkElement>().Select(e=>e.Name).Where(n=>n is "SceneSplashes" or "SceneRainLens" or "SceneRainLensAmount" or "SceneRainLensDropSize" or "SceneLightning").ToList();
   Check(order.SequenceEqual(["SceneSplashes","SceneRainLens","SceneRainLensAmount","SceneRainLensDropSize","SceneLightning"]),"The lens rows sit under the rain rows, before lightning");
   model=d;panel.Refresh();toggle!.IsChecked=true;Check(model is {RainLens:true,Weather:1},"Turning rain on the lens on turns the weather on");
   toggle.IsChecked=false;Check(model is {RainLens:false,Weather:1},"Turning it off leaves the weather on");
   Check(panel.FieldForChecks("SceneRainLensAmount").TypeForChecks("0.8")&&model is {RainLens:true,RainLensAmount:.8},"Editing Amount turns rain on the lens on");
   Check(panel.FieldForChecks("SceneRainLensDropSize").TypeForChecks("1.7")&&model.RainLensDropSize==1.7&&!panel.FieldForChecks("SceneRainLensDropSize").TypeForChecks("4"),"Drop size takes 0.25-3");
   Check(panel.Keys.ToggleForChecks("rain.lens-amount") is not null&&panel.Keys.ToggleForChecks("rain.lens-size") is not null,"Amount and Drop size have key toggles");
   File.WriteAllText(Path.Combine(output,"rain-lens-cpu.json"),JsonSerializer.Serialize(new{Passed=true,Checks=checks,Stats=stats},new JsonSerializerOptions{WriteIndented=true}));
   return 0;
  }
  finally{RenderSettings.SceneKeys=savedKeys;RenderSettings.RestoreComposition(savedComposition);Environment.SetEnvironmentVariable("MVM_RAIN_LENS_OFF",savedOff);}
 }
}
