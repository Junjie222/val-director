using System.Diagnostics;
using System.Text.Json;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// CPU only, made-up data: the settings of an effect are read once, and an effect that has run for long costs no more than a new one. Every value
// must stay what the plain way of working it out gives, to the last bit.
static class NativeVfxSpeedVerification
{
 public static IReadOnlyList<string> Run()
 {
  var checks=new List<string>();void Require(bool ok,string name){if(!ok)throw new InvalidOperationException(name);checks.Add(name);}
  Nodes(Require);Births(Require);LongRunning(Require);Turned(Require);return checks;
 }
 static void Nodes(Action<bool,string> require)
 {
  using var json=JsonDocument.Parse("""{"type":"ParticleModuleSize_Seeded","a":1.25,"b":{"X":-3,"Y":1e-3},"list":[1,2.5,"three",null],"yes":true,"no":false,"twice":1,"twice":2,"none":null}""");var source=json.RootElement;VfxNode node=source;
  static bool Same(JsonElement e,VfxNode n)=>e.ValueKind==n.ValueKind&&e.ValueKind switch
  {
   JsonValueKind.Object=>e.EnumerateObject().Select(p=>p.Name).SequenceEqual(n.EnumerateObject().Select(p=>p.Name))&&e.EnumerateObject().All(p=>n.TryGetProperty(p.Name,out var v)&&Same(e.GetProperty(p.Name),v)),
   JsonValueKind.Array=>e.GetArrayLength()==n.GetArrayLength()&&e.EnumerateArray().Zip(n.EnumerateArray()).All(p=>Same(p.First,p.Second)),
   JsonValueKind.Number=>BitConverter.DoubleToInt64Bits(e.GetDouble())==BitConverter.DoubleToInt64Bits(n.GetDouble()),JsonValueKind.String=>e.GetString()==n.GetString(),JsonValueKind.True or JsonValueKind.False=>e.GetBoolean()==n.GetBoolean(),_=>true
  };
  require(Same(source,node)&&NativeVfx.Num(node,"twice")==2&&NativeVfx.Text(node,"missing") is null&&NativeVfx.Field(node,"missing").ValueKind==JsonValueKind.Undefined,"A kept setting reads as it stands in the data, also a name that stands there twice");
  require(NativeVfx.ModuleType(node)=="ParticleModuleSize"&&NativeVfx.ModuleType(default)==""&&default(VfxNode).ValueKind==JsonValueKind.Undefined,"A module's type leaves out that it is seeded");
  bool Fails(Action work){try{work();return false;}catch(InvalidOperationException){return true;}catch(KeyNotFoundException){return true;}}
  require(Fails(()=>node.GetDouble())&&Fails(()=>node.GetProperty("missing"))&&Fails(()=>node.EnumerateArray())&&Fails(()=>node.GetProperty("a").GetString())&&Fails(()=>node.GetProperty("a").TryGetProperty("X",out _)),"A setting read as something it is not is refused");
 }
 const string Constant="""{"Table":{"Values":[%]}}""";
 static string Rate(string values,int count,double scale)=>"{\"Table\":{\"Values\":["+values+"],\"EntryCount\":"+count+",\"EntryStride\":1,\"Op\":1,\"TimeScale\":"+scale.ToString(System.Globalization.CultureInfo.InvariantCulture)+",\"TimeBias\":0}}";
 static NativeVfx.ParticleSystemData Made(string rate,double duration,int loops,double life,string bursts="")=>NativeVfx.Synthetic("/Test/Made","[{\"emitter\":\"Made\",\"required\":{\"type\":\"ParticleModuleRequired\",\"properties\":{\"bUseLocalSpace\":true,\"EmitterDuration\":"+duration.ToString(System.Globalization.CultureInfo.InvariantCulture)+",\"EmitterLoops\":"+loops+"}},\"spawn\":{\"type\":\"ParticleModuleSpawn\",\"properties\":{\"Rate\":"+rate+",\"RateScale\":"+Constant.Replace("%","1")+bursts+"}},\"typedata\":null,\"modules\":[{\"type\":\"ParticleModuleLifetime\",\"properties\":{\"Lifetime\":"+Constant.Replace("%",life.ToString(System.Globalization.CultureInfo.InvariantCulture))+"}},{\"type\":\"ParticleModuleVelocity\",\"properties\":{\"StartVelocity\":{\"Table\":{\"Values\":[-5,-6,-7,8,9,10]}}}}]}]");
 // The births of the loop a system age falls in, counted step by step from its beginning.
 static List<double> Plain(NativeVfx.Emitter e,double age,double life)
 {
  var births=new List<double>();var once=double.IsPositiveInfinity(e.Duration);var lastLoop=once?0:(int)Math.Floor(age/e.Duration);if(e.Loops>0)lastLoop=Math.Min(lastLoop,e.Loops-1);var firstLoop=once?0:Math.Max(0,(int)Math.Floor((age-life)/e.Duration)-1);
  for(var loop=firstLoop;loop<=lastLoop;loop++)
  {
   var from=once?0:loop*e.Duration;var within=Math.Min(age-from,e.Duration);if(within<0)continue;var start=Math.Max(0,within-life);double R(double f)=>Math.Max(0,(NativeVfx.Dist(e.Spawn,"Rate",f,.5)?[0]??0)*(NativeVfx.Dist(e.Spawn,"RateScale",f,.5)?[0]??1));
   const double dt=1/120d;var steps=(int)Math.Min(20000,Math.Ceiling(within/dt));double counted=0;long next=0;var ra=R(0);
   for(var s=0;s<steps;s++){var a=s*dt;var b=Math.Min(within,(s+1)*dt);var rb=R(b);var seg=(ra+rb)*.5*(b-a);while(next+1<=counted+seg){var need=next+1-counted;var tt=seg<=0?a:a+(b-a)*need/seg;if(tt>within)break;if(tt>=start&&age-(from+tt)<life)births.Add(from+tt);next++;}counted+=seg;ra=rb;}
  }
  return births;
 }
 static NativeVfx? Evaluator;
 static NativeVfx Vfx=>Evaluator??=NativeVfx.EmptyForChecks();
 static void Births(Action<bool,string> require)
 {
  var random=new Random(7);var compared=0;
  foreach(var (rate,duration,loops,life) in new[]{(Constant.Replace("%","37"),0d,0,.8),(Rate("0,90,10,55",4,1.5),2d,0,.7),(Rate("120,0",2,.25),4d,3,1.9),(Rate("3,3,40",3,.1),20d,1,5d),(Constant.Replace("%","0"),1d,0,1d)})
  {
   var system=Made(rate,duration,loops,life);var ages=Enumerable.Range(0,60).Select(_=>random.NextDouble()*40).Concat([0,1/120d,2/120d,1,2,4,12,33]).ToArray();
   foreach(var age in ages)
   {
    var live=Vfx.Evaluate(system,age,99);var plain=Plain(system.Emitters[0],age,life);var mine=live.Select(p=>age-p.Age).ToArray();var ageOf=plain.Select(b=>age-b).ToArray();
    if(live.Count!=plain.Count||!live.Select(p=>BitConverter.DoubleToInt64Bits(p.Age)).SequenceEqual(ageOf.Select(BitConverter.DoubleToInt64Bits)))throw new InvalidOperationException($"Births differ at {age:R} s: {live.Count} and {plain.Count}");
    compared+=live.Count;
   }
  }
  require(compared>3000,"Particles are born at exactly the times a count from the effect's beginning gives, at any age and in any order of asking");
 }
 static void LongRunning(Action<bool,string> require)
 {
  var system=Made(Rate("60,80",2,.01),0,0,.5);double Best(double age){var best=double.MaxValue;for(var round=0;round<7;round++){var clock=Stopwatch.StartNew();for(var k=0;k<40;k++)if(Vfx.Evaluate(system,age+k*1e-3,5).Count is <20 or >60)throw new InvalidOperationException("An unexpected number of particles");best=Math.Min(best,clock.Elapsed.TotalMilliseconds);}return best;}
  foreach(var age in new[]{166.4,166.9,700,2500.3}){var ages=Vfx.Evaluate(Made(Constant.Replace("%","40"),0,0,.5),age,5).Select(p=>p.Age).Order().ToArray();require(ages.Length is >=19 and <=21&&ages.Zip(ages.Skip(1)).All(p=>Math.Abs(p.Second-p.First-.025)<1e-6),$"An effect without an end still runs after {age} s");}
  Best(1);Best(150);var early=Best(1);var late=Best(150);require(late<early*4+1,$"An effect that has run for 150 s takes about as long as one of 1 s ({late:0.00} and {early:0.00} ms)");
 }
 static void Turned(Action<bool,string> require)
 {
  var one=Made(Constant.Replace("%","5"),1,1,1);var two=Made(Constant.Replace("%","6"),1,1,1);var kept=new TurnedSystems();var made=0;NativeVfx.ParticleSystemData Turn(NativeVfx.ParticleSystemData s,Matrix3D m){made++;return s with{Path=s.Path+m.M11};}
  var a=Matrix3D.Identity;var b=a;b.Scale(new Vector3D(2,2,2));var first=kept.For(one,a,Turn);
  require(ReferenceEquals(first,kept.For(one,a,Turn))&&made==1&&!ReferenceEquals(first,kept.For(one,b,Turn))&&made==2&&!ReferenceEquals(first,kept.For(two,a,Turn))&&made==3,"The settings of a hit are turned once for each direction and effect");
  for(var i=0;i<TurnedSystems.Most+5;i++){var m=a;m.Scale(new Vector3D(i+3,1,1));kept.For(one,m,Turn);}var before=made;kept.For(one,a,Turn);require(made==before+1,"Kept hits never grow without end");
 }
}
