using System.Text.Json;

namespace ValorantMvm;

// --verify-composition <new.json>: CPU-only grading, numeric drafts, preview requests and JSON checks.
// No scene, GPU, native window, user project or saved preference is opened or changed.
static class CompositionVerification
{
 static readonly JsonSerializerOptions Indented=new(){WriteIndented=true};
 static byte[] Solid(int width,int height,byte b,byte g,byte r,byte alpha=255)
 {
  var pixels=new byte[width*height*4];
  for(var i=0;i<pixels.Length;i+=4){pixels[i]=b;pixels[i+1]=g;pixels[i+2]=r;pixels[i+3]=alpha;}
  return pixels;
 }
 static bool SameAlpha(byte[] a,byte[] b)=>a.Length==b.Length&&Enumerable.Range(0,a.Length/4).All(i=>a[i*4+3]==b[i*4+3]);
 static bool Gray(byte[] p,int pixel)=>p[pixel*4]==p[pixel*4+1]&&p[pixel*4+1]==p[pixel*4+2];
 static int Spread(byte[] p,int pixel)=>Math.Max(p[pixel*4],Math.Max(p[pixel*4+1],p[pixel*4+2]))-Math.Min(p[pixel*4],Math.Min(p[pixel*4+1],p[pixel*4+2]));

 public static void Run(string outputPath)
 {
  if(File.Exists(outputPath)||Directory.Exists(outputPath))throw new IOException("Composition verification output must be a new JSON file.");
  var checks=new List<object>();
  void Check(bool okay,string name,object? detail=null)
  {
   if(!okay)throw new InvalidDataException("Check failed: "+name+(detail is null?"":" "+JsonSerializer.Serialize(detail)));
   checks.Add(new{Name=name,Passed=true,Detail=detail});
  }
  void Refused<T>(Action action,string name) where T:Exception
  {
   try{action();}catch(T){Check(true,name);return;}
   Check(false,name,"not refused");
  }

  var neutral=new CompositionSettings();neutral.Validate();
  Check(neutral.ExposureEv==0&&neutral.Temperature==0&&neutral.Tint==0&&neutral.Contrast==1&&neutral.Saturation==1&&neutral.Bloom==0&&neutral.Vignette==0&&neutral.LetterboxAspect==0&&!neutral.HasImageEffects,
   "Defaults have a neutral image grade and no letterbox");
  Check(!neutral.DepthOfField&&neutral.AutoFocus&&neutral.FocusDistanceCm==1000&&neutral.ApertureFStop==2.8&&neutral.PreviewEnabled&&!neutral.TracedPreview&&neutral.PreviewSamples==16,
   "Defaults retain autofocus, a 1000 cm focus distance and f/2.8 with live colour preview; traced preview is opt-in");

  // Reproduce the former Enter -> rounded display -> blur precision loss without a native window.
  (string Name,double Min,double Max,string Text,double Value)[] preciseDrafts=
  [
   ("Exposure",-4,4,"0.04",.04),
   ("Aperture",.4,32,"2.85",2.85),
   ("Focus distance in metres",.1,1000,"12.345",12.345)
  ];
  foreach(var sample in preciseDrafts)
  {
   var draft=new NumericSettingDraft(sample.Min,sample.Max);draft.Refresh(sample.Min);draft.Edit(sample.Text);
   Check(draft.IsDirty&&draft.Text==sample.Text,sample.Name+" retains the complete edited draft");
   draft.Refresh(sample.Max);
   Check(draft.IsDirty&&draft.Text==sample.Text,sample.Name+" preserves a valid uncommitted draft during an external refresh");
   Check(draft.TryCommit(out var committed)&&committed==sample.Value&&!draft.IsDirty&&draft.Error is null&&draft.Text==sample.Text,
    sample.Name+" commits without display quantization and clears draft/error state");
   draft.Refresh(committed);
   Check(draft.TryCommit(out var recommitted)&&recommitted==sample.Value&&draft.Text==sample.Text,
    sample.Name+" survives commit, refresh and blur-style recommit without precision loss");
   foreach(var bound in new[]{sample.Min,sample.Max})
   {
    draft.Edit(bound.ToString("R",System.Globalization.CultureInfo.InvariantCulture));
    Check(draft.TryCommit(out var accepted)&&accepted==bound,sample.Name+" accepts its inclusive "+(bound==sample.Min?"lower":"upper")+" bound");
   }
  }
  var invalidDraft=new NumericSettingDraft(-4,4);invalidDraft.Refresh(.04);
  foreach(var invalid in new[]{"abc","99","NaN","Infinity","-Infinity","-4.01","4.01"})
  {
   invalidDraft.Edit(invalid);
   Check(!invalidDraft.TryCommit(out _)&&invalidDraft.IsDirty&&invalidDraft.Text==invalid&&!string.IsNullOrWhiteSpace(invalidDraft.Error),
    "Invalid numeric draft remains editable with an error: "+invalid);
   invalidDraft.Refresh(1);
   Check(invalidDraft.IsDirty&&invalidDraft.Text==invalid&&!string.IsNullOrWhiteSpace(invalidDraft.Error),
    "An external refresh preserves the invalid numeric draft and its error: "+invalid);
   invalidDraft.Refresh(.04,force:true);
   Check(!invalidDraft.IsDirty&&invalidDraft.Text=="0.04"&&invalidDraft.Error is null,
    "An explicit forced refresh resets the invalid draft and clears its error: "+invalid);
  }
  invalidDraft.Edit("0.125");invalidDraft.Refresh(.04,force:true);
  Check(!invalidDraft.IsDirty&&invalidDraft.Text=="0.04"&&invalidDraft.Error is null,"An explicit forced refresh also discards a valid uncommitted numeric draft");
  invalidDraft.Edit("abc");invalidDraft.TryCommit(out _);invalidDraft.Edit("1.2500");Check(invalidDraft.TryCommit(out var normalized)&&normalized==1.25&&invalidDraft.Text=="1.25"&&!invalidDraft.IsDirty&&invalidDraft.Error is null,
   "A corrected numeric draft commits as invariant roundtrip text and clears an earlier validation error");

  (string Name,double Min,double Max,Func<double,CompositionSettings> Set)[] ranges=
  [
   ("ExposureEv",-4,4,v=>neutral with{ExposureEv=v}),
   ("Temperature",-1,1,v=>neutral with{Temperature=v}),
   ("Tint",-1,1,v=>neutral with{Tint=v}),
   ("Contrast",0,2,v=>neutral with{Contrast=v}),
   ("Saturation",0,2,v=>neutral with{Saturation=v}),
   ("Bloom",0,2,v=>neutral with{Bloom=v}),
   ("Vignette",0,1,v=>neutral with{Vignette=v}),
   ("LetterboxAspect",1,3,v=>neutral with{LetterboxAspect=v}),
   ("FocusDistanceCm",10,100000,v=>neutral with{FocusDistanceCm=v}),
   ("ApertureFStop",.4,32,v=>neutral with{ApertureFStop=v})
  ];
  foreach(var range in ranges)
  {
   range.Set(range.Min).Validate();range.Set(range.Max).Validate();
   Check(true,range.Name+" accepts both inclusive bounds",new{range.Min,range.Max});
   Refused<InvalidDataException>(()=>range.Set(range.Min-.01).Validate(),range.Name+" rejects below its lower bound");
   Refused<InvalidDataException>(()=>range.Set(range.Max+.01).Validate(),range.Name+" rejects above its upper bound");
   Refused<InvalidDataException>(()=>range.Set(double.NaN).Validate(),range.Name+" rejects NaN");
   Refused<InvalidDataException>(()=>range.Set(double.PositiveInfinity).Validate(),range.Name+" rejects positive infinity");
   Refused<InvalidDataException>(()=>range.Set(double.NegativeInfinity).Validate(),range.Name+" rejects negative infinity");
  }
  (neutral with{LetterboxAspect=0}).Validate();Check(true,"Letterbox aspect zero disables bars");
  (neutral with{PreviewSamples=4}).Validate();(neutral with{PreviewSamples=64}).Validate();Check(true,"Preview sample count accepts 4 and 64");
  Refused<InvalidDataException>(()=>(neutral with{PreviewSamples=3}).Validate(),"Preview sample count rejects 3");
  Refused<InvalidDataException>(()=>(neutral with{PreviewSamples=65}).Validate(),"Preview sample count rejects 65");
  var effects=new[]{neutral with{ExposureEv=.5},neutral with{Temperature=.5},neutral with{Tint=.5},neutral with{Contrast=.5},neutral with{Saturation=.5},neutral with{Bloom=.5},neutral with{Vignette=.5},neutral with{LetterboxAspect=2.39}};
  Check(effects.All(s=>s.HasImageEffects),"Each of the eight image controls activates image processing");

  var authored=new CompositionSettings{ExposureEv=1.25,Temperature=-.3,Tint=.2,Contrast=1.4,Saturation=.7,Bloom=.6,Vignette=.35,LetterboxAspect=2.39,DepthOfField=true,AutoFocus=false,FocusDistanceCm=3456.75,ApertureFStop=1.8,PreviewEnabled=false,TracedPreview=false,PreviewSamples=48};
  authored.Validate();var json=JsonSerializer.Serialize(authored,Indented);var restored=JsonSerializer.Deserialize<CompositionSettings>(json)??throw new InvalidDataException("Composition JSON deserialized to null.");restored.Validate();
  Check(restored==authored,"Every image, lens and preview setting survives JSON serialization",restored);
  Check(!json.Contains("HasImageEffects",StringComparison.Ordinal),"The derived image-effects flag is not serialized");
  var empty=JsonSerializer.Deserialize<CompositionSettings>("{}")??throw new InvalidDataException("Empty composition JSON deserialized to null.");empty.Validate();
  Check(empty==neutral,"An empty JSON object retains all neutral and preview defaults");
  Refused<InvalidDataException>(()=>JsonSerializer.Deserialize<CompositionSettings>("{\"ExposureEv\":5}")!.Validate(),"An out-of-range value loaded from JSON is refused by validation");

  // A requested preview snapshots the same full look/lens state used by final output, with bounded CPU-described work.
  var previewSource=authored with{PreviewEnabled=true,TracedPreview=true};
  var previewSamples=new[]{0,64,128,256,16};
  for(var quality=0;quality<previewSamples.Length;quality++)
  {
   var request=RenderPreviewRequest.Create(previewSource,quality,3840,2160);
   Check(typeof(EventArgs).IsAssignableFrom(typeof(RenderPreviewRequest))&&request.Quality==quality&&request.Samples==previewSamples[quality]&&request.Width==1280&&request.Height==720,
    "Preview quality "+quality+" uses its bounded sample count and caps a 4K request at 1280 by 720");
   Check(request.Composition==previewSource&&!ReferenceEquals(request.Composition,previewSource),
    "Preview quality "+quality+" captures an independent record-equal snapshot of every grade, lens and preview field");
  }
  (int Width,int Height,int ExpectedWidth,int ExpectedHeight)[] previewSizes=
  [
   (640,360,640,360),(1280,720,1280,720),(2560,1080,1280,540),(1080,1920,405,720),(16,16,16,16)
  ];
  foreach(var dimensions in previewSizes)
  {
   var request=RenderPreviewRequest.Create(previewSource,2,dimensions.Width,dimensions.Height);
   Check(request.Width==dimensions.ExpectedWidth&&request.Height==dimensions.ExpectedHeight&&request.Width<=dimensions.Width&&request.Height<=dimensions.Height,
    "Preview preserves aspect ratio without upscaling "+dimensions.Width+" by "+dimensions.Height);
  }
  var snapshot=RenderPreviewRequest.Create(previewSource,1,640,360);var captured=snapshot.Composition;
  previewSource=previewSource with{ExposureEv=-2,DepthOfField=false,AutoFocus=true,FocusDistanceCm=10,ApertureFStop=32,PreviewEnabled=false,TracedPreview=false,PreviewSamples=4};
  Check(snapshot.Composition==captured&&snapshot.Composition==(authored with{PreviewEnabled=true,TracedPreview=true}),
   "Later grade, focus and legacy preview edits cannot alter an existing preview request snapshot");
  Refused<ArgumentNullException>(()=>RenderPreviewRequest.Create(null!,1,640,360),"A preview request refuses null composition");
  Refused<InvalidDataException>(()=>RenderPreviewRequest.Create(neutral with{ExposureEv=5},1,640,360),"A preview request validates its captured composition");
  foreach(var invalidQuality in new[]{-1,5})Refused<ArgumentOutOfRangeException>(()=>RenderPreviewRequest.Create(neutral,invalidQuality,640,360),"A preview request refuses quality "+invalidQuality);
  foreach(var dimensions in new[]{(Width:0,Height:360),(Width:-1,Height:360),(Width:640,Height:0),(Width:640,Height:-1),(Width:15,Height:16),(Width:16,Height:15),(Width:16385,Height:16)})
   Refused<ArgumentOutOfRangeException>(()=>RenderPreviewRequest.Create(neutral,1,dimensions.Width,dimensions.Height),"A preview request refuses unsupported dimensions "+dimensions.Width+" by "+dimensions.Height);

  // This frame covers every byte value in each channel, including non-opaque alpha.
  const int width=16,height=16;var source=new byte[width*height*4];
  for(var i=0;i<width*height;i++){source[i*4]=(byte)(i*73);source[i*4+1]=(byte)(255-i);source[i*4+2]=(byte)i;source[i*4+3]=(byte)(i*29);}
  var original=(byte[])source.Clone();var unchanged=CompositionProcessor.ApplyBgra(source,width,height,neutral);
  Check(unchanged.SequenceEqual(original),"Neutral processing is byte-identical across all 256 channel and alpha values");
  Check(!ReferenceEquals(unchanged,source)&&source.SequenceEqual(original),"Neutral processing returns an independent buffer and leaves its input untouched");
  var lensOnly=neutral with{DepthOfField=true,AutoFocus=false,FocusDistanceCm=10,ApertureFStop=.4,PreviewEnabled=false,TracedPreview=false,PreviewSamples=64};
  Check(!lensOnly.HasImageEffects&&CompositionProcessor.ApplyBgra(source,width,height,lensOnly).SequenceEqual(source),"Lens and preview settings do not blur or grade a finished CPU image");

  var gray=Solid(1,1,128,128,128,73);var bright=CompositionProcessor.ApplyBgra(gray,1,1,neutral with{ExposureEv=1});var dark=CompositionProcessor.ApplyBgra(gray,1,1,neutral with{ExposureEv=-1});
  Check(Gray(bright,0)&&bright[0] is >=173 and <=179&&Gray(dark,0)&&dark[0] is >=89 and <=96,
   "Exposure changes linear light: sRGB midgray becomes about 176 at +1 EV and 92 at -1 EV",new{PlusOne=bright[0],MinusOne=dark[0]});
  Check(bright[3]==73&&dark[3]==73,"Exposure preserves alpha");
  var endpoints=new byte[]{0,0,0,11,255,255,255,22};var exposed=CompositionProcessor.ApplyBgra(endpoints,2,1,neutral with{ExposureEv=4});
  Check(exposed[0]==0&&exposed[1]==0&&exposed[2]==0&&exposed[4]==255&&exposed[5]==255&&exposed[6]==255&&SameAlpha(exposed,endpoints),"Exposure leaves black black and clamps bright output to white without changing alpha");
  var warm=CompositionProcessor.ApplyBgra(gray,1,1,neutral with{Temperature=1});var cold=CompositionProcessor.ApplyBgra(gray,1,1,neutral with{Temperature=-1});
  Check(warm[2]>gray[2]&&warm[0]<gray[0]&&cold[2]<gray[2]&&cold[0]>gray[0],"Positive temperature warms red/blue and negative temperature cools them (BGRA channel order)",new{Warm=warm,Cold=cold});
  var magenta=CompositionProcessor.ApplyBgra(gray,1,1,neutral with{Tint=1});var green=CompositionProcessor.ApplyBgra(gray,1,1,neutral with{Tint=-1});
  Check(magenta[2]>magenta[1]&&magenta[0]>magenta[1]&&green[1]>green[2]&&green[1]>green[0],"Positive tint shifts toward magenta and negative tint toward green");

  var ramp=new byte[]{48,48,48,42,200,200,200,99};var contrast=CompositionProcessor.ApplyBgra(ramp,2,1,neutral with{Contrast=2});
  Check(Gray(contrast,0)&&Gray(contrast,1)&&contrast[0]<ramp[0]&&contrast[4]>ramp[4]&&SameAlpha(contrast,ramp),"Increased contrast darkens shadows and brightens highlights while preserving neutral color and alpha");
  var flattened=CompositionProcessor.ApplyBgra(new byte[]{20,70,180,31,230,150,40,63},2,1,neutral with{Contrast=0});
  Check(Gray(flattened,0)&&Gray(flattened,1)&&flattened[0]==flattened[4]&&flattened[0] is >=116 and <=120,"Zero contrast resolves every channel to the 0.18 linear-light pivot",new{PivotSrgb=flattened[0]});
  var primaries=new byte[]{0,0,255,41,0,255,0,82,255,0,0,123};var monochrome=CompositionProcessor.ApplyBgra(primaries,3,1,neutral with{Saturation=0});
  Check(Gray(monochrome,0)&&Gray(monochrome,1)&&Gray(monochrome,2)&&monochrome[4]>monochrome[0]&&monochrome[0]>monochrome[8],"Zero saturation uses Rec.709 luminance: green is brighter than red, which is brighter than blue",new{Red=monochrome[0],Green=monochrome[4],Blue=monochrome[8]});
  Check(SameAlpha(monochrome,primaries),"Desaturation preserves alpha");
  var muted=new byte[]{64,88,112,154};var saturated=CompositionProcessor.ApplyBgra(muted,1,1,neutral with{Saturation=2});
  Check(Spread(saturated,0)>Spread(muted,0)&&saturated[2]>saturated[0],"Increased saturation expands the channel spread without swapping red and blue");

  var low=Solid(9,9,40,40,40,119);var lowBloom=CompositionProcessor.ApplyBgra(low,9,9,neutral with{Bloom=2});
  Check(lowBloom.SequenceEqual(low),"Bloom leaves an image below its bright-pass threshold unchanged");
  var impulse=Solid(9,9,0,0,0,127);var center=(4*9+4)*4;impulse[center]=impulse[center+1]=impulse[center+2]=255;var halo=CompositionProcessor.ApplyBgra(impulse,9,9,neutral with{Bloom=1});
  var litNeighbors=Enumerable.Range(0,81).Count(i=>i!=40&&(halo[i*4]>0||halo[i*4+1]>0||halo[i*4+2]>0));
  Check(litNeighbors>0&&halo[center]==255&&halo[center+1]==255&&halo[center+2]==255&&SameAlpha(halo,impulse),"A bright isolated pixel adds a bloom halo to its neighbors and retains alpha",new{LitNeighbors=litNeighbors});
  Check(Enumerable.Range(0,81).All(i=>Gray(halo,i)),"A neutral white bloom source produces a neutral halo");

  var field=Solid(17,17,128,128,128,93);var vignette=CompositionProcessor.ApplyBgra(field,17,17,neutral with{Vignette=1});var middle=(8*17+8)*4;var topMiddle=8*4;
  Check(vignette[middle]==128&&vignette[0]<vignette[topMiddle]&&vignette[topMiddle]<vignette[middle],"Vignette keeps the optical center unchanged and darkens the edges and corners");
  Check(vignette[0]==vignette[(17-1)*4]&&vignette[0]==vignette[(17*16)*4]&&vignette[0]==vignette[(17*17-1)*4]&&SameAlpha(vignette,field),"Vignette is symmetric and preserves alpha");

  var square=Solid(20,20,32,72,128,61);var letterbox=CompositionProcessor.ApplyBgra(square,20,20,neutral with{LetterboxAspect=2});
  var barsOkay=true;var interiorOkay=true;
  for(var y=0;y<20;y++)for(var x=0;x<20;x++)
  {
   var i=(y*20+x)*4;
   if(y<5||y>=15)barsOkay&=letterbox[i]==0&&letterbox[i+1]==0&&letterbox[i+2]==0&&letterbox[i+3]==255;
   else interiorOkay&=letterbox[i]==square[i]&&letterbox[i+1]==square[i+1]&&letterbox[i+2]==square[i+2]&&letterbox[i+3]==square[i+3];
  }
  Check(barsOkay&&interiorOkay,"A 2:1 letterbox on a square frame writes five opaque black rows above and below an untouched ten-row picture");
  Check(CompositionProcessor.ApplyBgra(square,20,20,neutral with{LetterboxAspect=1}).SequenceEqual(square),"A matching letterbox aspect leaves the whole picture intact");
  var wide=Solid(20,10,32,72,128,61);
  Check(CompositionProcessor.ApplyBgra(wide,20,10,neutral with{LetterboxAspect=1}).SequenceEqual(wide),"An aspect narrower than the source adds no top/bottom bars or pillarbox");

  var combined=authored with{LetterboxAspect=0};var graded=CompositionProcessor.ApplyBgra(source,width,height,combined);var repeated=CompositionProcessor.ApplyBgra(source,width,height,combined);
  Check(graded.Length==source.Length&&!ReferenceEquals(graded,source)&&!graded.SequenceEqual(source)&&SameAlpha(graded,source),"Combined exposure, white balance, contrast, saturation, bloom and vignette change RGB in a new buffer while preserving every alpha byte");
  Check(graded.SequenceEqual(repeated)&&source.SequenceEqual(original),"Repeated combined processing is deterministic and never modifies the input");
  var withBars=CompositionProcessor.ApplyBgra(source,width,height,authored);
  Check(withBars.SequenceEqual(CompositionProcessor.ApplyBgra(source,width,height,authored))&&source.SequenceEqual(original),"Combined grading and letterbox are deterministic and leave their input untouched");

  Refused<ArgumentNullException>(()=>CompositionProcessor.ApplyBgra(null!,1,1,neutral),"A null pixel buffer is refused");
  Refused<ArgumentNullException>(()=>CompositionProcessor.ApplyBgra(gray,1,1,null!),"Null settings are refused");
  Refused<ArgumentException>(()=>CompositionProcessor.ApplyBgra([],0,1,neutral),"Zero width is refused");
  Refused<ArgumentException>(()=>CompositionProcessor.ApplyBgra([],1,0,neutral),"Zero height is refused");
  Refused<ArgumentException>(()=>CompositionProcessor.ApplyBgra([],-1,1,neutral),"Negative dimensions are refused");
  Refused<ArgumentException>(()=>CompositionProcessor.ApplyBgra(new byte[3],1,1,neutral),"An incomplete BGRA pixel is refused");
  Refused<ArgumentException>(()=>CompositionProcessor.ApplyBgra(new byte[8],1,1,neutral),"A buffer larger than the declared frame is refused");
  Refused<InvalidDataException>(()=>CompositionProcessor.ApplyBgra(gray,1,1,neutral with{ExposureEv=5}),"Processing validates settings before applying an invalid grade");

  Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
  using var output=new FileStream(outputPath,FileMode.CreateNew,FileAccess.Write,FileShare.None);
  JsonSerializer.Serialize(output,new{Passed=true,CheckCount=checks.Count,Checks=checks,Scope="CPU-only composition settings, numeric draft validation/precision, immutable bounded preview requests, JSON and BGRA image processing. GPU preview execution, path-traced lens effects and native control routing are not exercised."},Indented);
 }
}
