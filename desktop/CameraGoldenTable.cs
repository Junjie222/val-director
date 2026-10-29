using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
namespace ValorantMvm;
// Deterministic Linear/EaseInOut sampling fixtures. The same file is linked into the out-of-tree golden tool, which samples the
// BASE build's CameraMath by reflection; ShotEditorVerification samples the current build and must reproduce the base bits.
// No app types are referenced so both sides build the identical shot JSON and the identical bit table.
static class CameraGoldenTable
{
 // From the unchanged dolly-pass base build (work-shots/golden-base, DLL SHA-256 16c37380...8c34) and cross-checked against the
 // Studio reference DLL; see evidence-shots/golden-base-table.json.
 public const string BaseSha256="a818b65ea0858b58dbfe8fb306fa869afdf78c0b7c53d5676f29a73882a524a7";public const int BaseRows=2500;
 sealed record K(long T,double X,double Y,double Z,double Yaw,double Pitch,double Roll,double Fov,bool Cut);
 sealed class Lcg(ulong seed){ulong s=seed;public double Next(){s=s*6364136223846793005UL+1442695040888963407UL;return (s>>11)*(1.0/9007199254740992.0);}}
 static string Id(int shot,int key)=>$"00000000-0000-4000-8000-{shot:000000}{key:000000}";
 static string Json(int index,string name,string? mode,IReadOnlyList<K> keys)
 {
  var keyObjects=keys.Select((k,i)=>new{Id=Id(index,i),TimeMs=k.T,k.X,k.Y,k.Z,k.Yaw,k.Pitch,k.Roll,k.Fov,k.Cut}).ToArray();
  return mode is null?JsonSerializer.Serialize(new{Id=Id(index,999999),Name=name,DemoId="golden",Keys=keyObjects})
   :JsonSerializer.Serialize(new{Id=Id(index,999999),Name=name,DemoId="golden",Keys=keyObjects,Interpolation=mode});
 }
 static long[] Times(IReadOnlyList<K> keys,Lcg random,int extra)
 {
  var set=new SortedSet<long>{0,1,86_400_000,-1,86_400_001};
  for(var i=0;i<keys.Count;i++){set.Add(keys[i].T);set.Add(keys[i].T-1);set.Add(keys[i].T+1);if(i>0){set.Add((keys[i].T+keys[i-1].T)/2);set.Add(keys[i-1].T+(keys[i].T-keys[i-1].T)/3);}}
  var last=keys.Count>0?keys[^1].T:1000;for(var i=0;i<extra;i++)set.Add((long)(random.Next()*(last+2000)));set.Add(last+2000);
  return set.ToArray();
 }
 public static IReadOnlyList<(string Name,string ShotJson,long[] Times)> Fixtures()
 {
  var list=new List<(string,string,long[])>();var random=new Lcg(0x5EED_D011_0000_0001UL);var index=0;
  void Add(string name,IReadOnlyList<K> keys,int extra)
  {
   var times=Times(keys,random,extra);
   foreach(var mode in new string?[]{null,"Linear","EaseInOut"})list.Add(($"{name}/{mode??"default"}",Json(index++,name,mode,keys),times));
  }
  Add("quality-3key",[new(0,0,0,0,170,0,170,60,false),new(1000,100,50,20,-170,20,-170,100,false),new(2000,200,0,0,170,-20,170,50,false)],0);
  var dense=new List<long>();for(long t=0;t<=2000;t+=7)dense.Add(t);list.Add(("quality-3key/dense-ease",Json(index++,"quality-3key","EaseInOut",[new(0,0,0,0,170,0,170,60,false),new(1000,100,50,20,-170,20,-170,100,false),new(2000,200,0,0,170,-20,170,50,false)]),dense.ToArray()));
  Add("two-key",[new(100,0,-5,12.5,-90,-30,0,30,false),new(5100,1000,2500.25,-7,90,60,-179.5,120,false)],40);
  Add("cuts",[new(250,1,2,3,10,5,0,70,false),new(1250,40,-20,8,100,-10,45,90,false),new(1900,-300,60,9,-120,30,-45,50,true),new(3200,0,0,0,179,0,90,110,false),new(3201,5,5,5,-179,1,-90,111,true),new(9000,1e5,-1e5,250,0,-89,180,20,false)],60);
  Add("wrap-extremes",[new(0,-1e6,1e6,-1e6,180,90,-180,0.001,false),new(500,1e6,-1e6,1e6,-180,-90,180,179.999,false),new(1500,0.1,-0.1,1e-9,179.999,45.5,-179.999,90,false),new(2600,-0.1,0.1,-1e-9,-179.999,-45.5,179.999,1,false),new(2601,3,4,5,0,0,0,179,false),new(7777,3,4,5,180,90,180,90,false)],60);
  var lcgKeys=new List<K>();long time=1234;
  for(var i=0;i<48;i++){lcgKeys.Add(new(time,(random.Next()*2-1)*1e6,(random.Next()*2-1)*5e4,(random.Next()*2-1)*3e3,(random.Next()*2-1)*180,(random.Next()*2-1)*90,(random.Next()*2-1)*180,0.5+random.Next()*179,i>0&&random.Next()<0.15));time+=1+(long)(random.Next()*4000);}
  Add("lcg-48",lcgKeys,240);
  Add("one-key",[new(10,1,2,3,4,5,6,70,false)],0);
  return list;
 }
 static string Bits(double value)=>BitConverter.DoubleToInt64Bits(value).ToString("x16",CultureInfo.InvariantCulture);
 // sample(shotJson,time) returns X,Y,Z,Yaw,Pitch,Roll,Fov or throws; the exception type is part of the table.
 public static (string Sha256,int Rows,string Table) Compute(Func<string,long,double[]> sample)
 {
  var rows=new StringBuilder();var count=0;
  foreach(var (name,json,times) in Fixtures())foreach(var time in times)
  {
   string cell;try{var p=sample(json,time);if(p.Length!=7)throw new InvalidOperationException("Sampler must return seven channels.");cell=string.Join(",",p.Select(Bits));}
   catch(Exception error)when(error is not InvalidOperationException){cell="throw:"+error.GetType().Name;}
   rows.Append(name).Append('|').Append(time.ToString(CultureInfo.InvariantCulture)).Append('|').Append(cell).Append('\n');count++;
  }
  var table=rows.ToString();return (Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(table))).ToLowerInvariant(),count,table);
 }
}
