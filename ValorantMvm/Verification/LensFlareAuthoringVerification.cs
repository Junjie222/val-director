using System.Text.Json;

namespace ValorantMvm;

// Asset-free CPU checks for the optional Classic response and the independent vertical streak spread.
static class LensFlareAuthoringVerification
{
 internal static void Run(string output)
 {
  Directory.CreateDirectory(output);var checks=new List<string>();var failures=new List<string>();
  void Require(bool value,string name){if(value)checks.Add(name);else failures.Add(name);}
  CompositionSettings Settings(int model,double thickness=1,double exposure=0)=>CompositionState.Read(JsonSerializer.SerializeToElement(new{LensFlare=true,FlareModel=model,FlareStreakThickness=thickness,ExposureEv=exposure,FlareGhosts=5,FlareHalo=.5,FlareStreak=.8,FlareSun=1}))!;
  const int width=384,height=216;var lamp=new byte[width*height*4];
  for(var y=0;y<height;y++)for(var x=0;x<width;x++){var k=(y*width+x)*4;var value=Math.Abs(x-299)<=2&&Math.Abs(y-65)<=2?(byte)160:(byte)0;lamp[k]=lamp[k+1]=lamp[k+2]=value;lamp[k+3]=255;}
  var current=CompositionProcessor.ApplyBgra(lamp,width,height,Settings(0));var classic=CompositionProcessor.ApplyBgra(lamp,width,height,Settings(1));
  int LitAway(byte[] pixels)=>Enumerable.Range(0,width*height).Count(p=>Math.Abs(p%width-299)>10&&pixels[p*4+1]>1);
  Require(LitAway(classic)>100,"Classic produces a visible flare from an ordinary isolated light at neutral exposure.");
  Require(LitAway(current)==0,"The existing model retains its high-light source threshold at neutral exposure.");
  var darker=CompositionProcessor.ApplyBgra(lamp,width,height,Settings(1,exposure:-2));var brighter=CompositionProcessor.ApplyBgra(lamp,width,height,Settings(1,exposure:2));var same=true;
  for(var y=0;y<height;y++)for(var x=0;x<width;x++)if(Math.Abs(x-299)>10||Math.Abs(y-65)>10){var k=(y*width+x)*4;for(var c=0;c<3;c++)if(darker[k+c]!=classic[k+c]||brighter[k+c]!=classic[k+c])same=false;}
  Require(same&&LitAway(classic)>100,"Classic flare light away from its source is identical across -2, 0 and +2 exposure stops.");
  var black=new byte[width*height*4];for(var i=3;i<black.Length;i+=4)black[i]=255;var sun=new LookFrame(0,null,new LookSun(.78f,.3f,1));
  var sunClassic=CompositionProcessor.ApplyBgra(black,width,height,Settings(1),sun);var sunCurrent=CompositionProcessor.ApplyBgra(black,width,height,Settings(0),sun);
  Require(sunClassic.Where((_,i)=>i%4!=3).Sum(v=>(long)v)>sunCurrent.Where((_,i)=>i%4!=3).Sum(v=>(long)v),"Classic authored sun strength is not reduced by the current model's threshold fade.");
  Require(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(sunCurrent))=="2A4C02B0AB47A2A33A13AF2F3772E771266C90B67C47B24C22308B36FB94D773","The existing model's default sun fixture remains byte-identical to its pre-change output.");
  var nativeLamp=new ushort[lamp.Length];for(var i=0;i<lamp.Length;i+=4){nativeLamp[i]=(ushort)(lamp[i+2]*257);nativeLamp[i+1]=(ushort)(lamp[i+1]*257);nativeLamp[i+2]=(ushort)(lamp[i]*257);nativeLamp[i+3]=65535;}
  var nativeClassic=DeepLook.Compose(nativeLamp,width,height,Settings(1),LookFrame.None);var nativeDark=DeepLook.Compose(nativeLamp,width,height,Settings(1,exposure:-2),LookFrame.None);var nativeBright=DeepLook.Compose(nativeLamp,width,height,Settings(1,exposure:2),LookFrame.None);var nativeSame=true;var parity=true;
  for(var y=0;y<height;y++)for(var x=0;x<width;x++){var k=(y*width+x)*4;for(var c=0;c<3;c++){if(Math.Abs(x-299)>10||Math.Abs(y-65)>10)if(nativeDark[k+c]!=nativeClassic[k+c]||nativeBright[k+c]!=nativeClassic[k+c])nativeSame=false;if(Math.Abs((nativeClassic[k+c]*255+32767)/65535-classic[k+2-c])>1)parity=false;}}
  Require(nativeSame,"Native16 Classic flare light is also identical across exposure changes.");
  Require(parity,"Native16 and display8 Classic finishing agree within one display8 code value.");
  foreach(var model in new[]{0,1})foreach(var thick in new[]{.1,1d,8})
  {
   var s=Settings(model,thick);var maps=LensFlareMath.Compute(width,height,(_,_)=> (0f,0f,0f),s,new LookSun(.78f,.3f,1));
   Require(new[]{maps.Bright,maps.Source,maps.Ghost,maps.Streak}.All(m=>m.All(float.IsFinite))&&float.IsFinite(maps.Budget),$"Model {model}, thickness {thick}: all intermediate maps stay finite beside black regions.");
  }
  var thin=LensFlareMath.Compute(width,height,(_,_)=> (0f,0f,0f),Settings(1,.1),new LookSun(.78f,.3f,1));var thickMap=LensFlareMath.Compute(width,height,(_,_)=> (0f,0f,0f),Settings(1,8),new LookSun(.78f,.3f,1));
  static double Spread(LensFlareMath.Maps m){double sum=0,first=0,second=0;for(var y=0;y<m.WorkHeight;y++)for(var x=0;x<m.WorkWidth;x++){var value=m.Streak[(y*m.WorkWidth+x)*4+1];sum+=value;first+=y*value;second+=y*y*value;}return second/sum-Math.Pow(first/sum,2);}
  Require(Spread(thickMap)>Spread(thin)*2,"Streak thickness widens the vertical light distribution independently of streak length.");
  Require(thin.Ghost.SequenceEqual(thickMap.Ghost)&&thin.Source.SequenceEqual(thickMap.Source),"Streak thickness leaves ghosts and detected light sources unchanged.");
  var old=CompositionState.Read(JsonSerializer.Deserialize<JsonElement>("{\"LensFlare\":true}"))!;var oldJson=CompositionState.Merge(null,old).GetRawText();
  Require(!oldJson.Contains("FlareModel",StringComparison.Ordinal)&&!oldJson.Contains("FlareStreakThickness",StringComparison.Ordinal),"Opening and saving an older look adds neither new default field.");
  var authored=CompositionState.Merge(null,Settings(1,3));var restored=CompositionState.Read(authored)!;
  Require(authored.TryGetProperty("FlareModel",out var modelField)&&modelField.GetInt32()==1&&authored.TryGetProperty("FlareStreakThickness",out var thicknessField)&&thicknessField.GetDouble()==3&&CompositionState.Merge(null,restored).GetRawText()==authored.GetRawText(),"Classic model and non-default thickness survive project JSON round trips.");
  foreach(var bad in new[]{"{\"FlareModel\":2}","{\"FlareStreakThickness\":0}","{\"FlareStreakThickness\":9}"}){var refused=false;try{CompositionState.Read(JsonSerializer.Deserialize<JsonElement>(bad));}catch(InvalidDataException){refused=true;}Require(refused,"Invalid flare authoring settings are refused: "+bad);}
  Require(InteractiveLensPreview.FlareWorkSize((480,270),true)==(192,108)&&InteractiveLensPreview.FlareWorkSize((480,270),false)==(480,270),"The moving flare maps remain capped at 192px and idle maps restore full quality.");
  foreach(var model in new[]{0,1})
  {
   var disabled=CompositionProcessor.ApplyBgra(lamp,width,height,Settings(model) with{FlareThreshold=1});Require(disabled.SequenceEqual(lamp),$"Model {model}: threshold 1 preserves the exact off behavior.");
   Require(CompositionProcessor.ApplyBgra(black,width,height,Settings(model)).SequenceEqual(black),$"Model {model}: a black frame without an authored light stays black and finite.");
  }
  File.WriteAllText(Path.Combine(output,"lens-flare-authoring-verification.json"),JsonSerializer.Serialize(new{Complete=failures.Count==0,CpuOnly=true,Width=width,Height=height,PeakWorkingSetBytes=System.Diagnostics.Process.GetCurrentProcess().PeakWorkingSet64,CurrentSunSha256=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(sunCurrent)),Checks=checks,Failures=failures,ThinVariance=Spread(thin),ThickVariance=Spread(thickMap)},new JsonSerializerOptions{WriteIndented=true}));
  if(failures.Count>0)throw new InvalidDataException(string.Join("\n",failures));
 }
}
