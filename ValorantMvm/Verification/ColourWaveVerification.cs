using System.Text.Json;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// CPU fixtures for the colour wave (ColourWaves.cs): saved settings, resets and the pure wave function. Stills cover the shaders.
internal static class ColourWaveVerification
{
 internal static int Run(string output)
 {
  Directory.CreateDirectory(output);var checks=new List<string>();
  void Need(bool value,string why){if(!value)throw new InvalidDataException("Colour wave failed: "+why);checks.Add(why);}
  var plain=new CompositionSettings();Need(!CompositionState.Merge(null,plain).GetRawText().Contains("ColourWave",StringComparison.Ordinal),"An untouched project writes no colour wave fields");
  var used=plain with{ColourWave=true,ColourWaveMode=1,ColourWaveRest=.3,ColourWaveSpeed=12,ColourWaveReachM=60,ColourWaveSoftnessM=4,ColourWaveHoldS=5,ColourWaveGlow=1.5};
  Need(CompositionState.Read(CompositionState.Merge(null,used))==used,"Colour wave settings round-trip through the project");
  foreach(var (bad,name) in new[]{(plain with{ColourWaveMode=2},"mode"),(plain with{ColourWaveRest=1.2},"rest"),(plain with{ColourWaveSpeed=0},"speed"),(plain with{ColourWaveReachM=500},"reach"),(plain with{ColourWaveGlow=-1},"glow"),(plain with{ColourWaveSoftnessM=double.NaN},"softness")})
  {var refused=false;try{bad.Validate();}catch(InvalidDataException){refused=true;}Need(refused,"An invalid colour wave "+name+" is refused");}
  Need(SceneEnvironmentEdits.PreserveEnvironment(used,new CompositionSettings()).ColourWaveMode==1&&SceneEnvironmentEdits.ResetSun(used).ColourWaveReachM==60,"Reset look and Reset sun keep the colour wave");
  var reset=SceneEnvironmentPanel.ResetMoments(used with{Flowers=true,FlowerReachM=4});Need(reset.ColourWave&&reset.Flowers&&reset.ColourWaveReachM==plain.ColourWaveReachM&&reset.FlowerReachM==plain.FlowerReachM,"Reset moment effects keeps both effects on and restores their other defaults");
  Need(LookPresets.SceneFields.Contains(nameof(CompositionSettings.ColourWave))&&!LookPresets.LookFields.Contains(nameof(CompositionSettings.ColourWave)),"The colour wave belongs to Scene presets");
  var c=plain with{ColourWave=true};var o=new Point3D(100,200,300);var life=ColourWaves.LifeS(c);
  Need(ColourWaves.At(c,o,-.01) is null&&ColourWaves.At(c,o,life) is null,"No wave before the kill or after it fades");
  Need(ColourWaves.At(c,o,.1) is {RadiusCm:0} early&&early.Strength>0&&early.Strength<1,"The picture starts draining at the kill, before the front moves");
  var radii=Enumerable.Range(0,200).Select(i=>ColourWaves.At(c,o,i*life/200)?.RadiusCm??-1).Where(r=>r>=0).ToArray();
  Need(radii.Zip(radii.Skip(1)).All(p=>p.Second>=p.First)&&radii.Max()==c.ColourWaveReachM*100,"The front only grows, up to Reach");
  Need(ColourWaves.At(c,o,1.7)==ColourWaves.At(c,o,1.7),"The wave is a pure function of time");
  Need(ColourWaves.At(c,o,1)!.Value.Strength==1&&ColourWaves.At(c with{ColourWaveRest=.4},o,1)!.Value.Strength is > .59 and < .61,"Rest saturation sets how grey the drained part gets");
  Need(ColourWaves.At(c,o,life-.5)!.Value.Strength<ColourWaves.At(c,o,1)!.Value.Strength,"The picture fades back to normal at the end");
  var many=Enumerable.Range(0,12).Select(i=>new ColourWaves.Wave(o,i,10,1,0,0)).ToArray();var u=ColourWaves.Uniforms(many);Need(u.Count==ColourWaves.MaxWaves&&u.A.Length==32,"At most 8 waves reach the shaders");
  Need(ColourWaves.Uniforms([]).Count==0,"No waves means a zero count, which skips all shader work");
  File.WriteAllText(Path.Combine(output,"colour-wave-verification.json"),JsonSerializer.Serialize(new{Passed=true,Checks=checks},new JsonSerializerOptions{WriteIndented=true}));return 0;
 }
}
