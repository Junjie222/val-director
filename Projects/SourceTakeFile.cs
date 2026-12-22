using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
namespace ValorantMvm;

// A recorded take (.take.json, format "valorant-source-replay" 1), read once and strictly into plain rows. The importer and the editor's
// world camera share them. Rows keep the file's own units (metres, Y up, radians); Pose converts to the scene (centimetres, Z up, degrees).
sealed class SourceTakeFile
{
 internal const string Extension=".take.json",FormatId="valorant-source-replay";
 internal const long MaxBytes=160L<<20;internal const int MaxSeconds=3600,MaxRate=256,MaxBots=16;
 internal const double StandingEye=1.62,CrouchedEye=1.02;
 internal readonly record struct Bot(double X,double Y,double Z,double Yaw,double Pitch,double Health,bool Fired);
 internal sealed record ShotLine(double[] Start,double[] End,bool Impact);
 internal sealed record Mate(double X,double Y,double Z,double Yaw,bool Crouched);
 internal sealed class Frame
 {
  internal double X,Y,Z,Vy,Yaw,Pitch,EyeY,Stance;internal double? Health;
  internal bool Grounded,Crouched,Teleport,Shot,Alternate,Reloading,Equip,Inspect,Scoped,Practice;internal int Weapon=-1,BotWeapon=-1,BotCrouch;
  internal string? Skin,DeathZone;internal bool HasSkin;internal double? DeathYaw;internal ShotLine? Line;internal Mate? Boost;
  internal Bot[] Bots=[];internal string?[]? BotZones;internal double?[]? BotYaws,BotAges;
 }
 internal readonly record struct CameraKeyRow(double Seconds,double X,double Y,double Z,double Yaw,double Pitch,double Roll,double Fov);
 internal sealed record CameraEdit(IReadOnlyList<CameraKeyRow> Keys,string Interpolation,double? TrimIn,double? TrimOut);

 internal string Sha256 {get;private init;}="";internal long Bytes {get;private init;}
 internal string MapId {get;private init;}="";internal string? SceneSha256 {get;private init;}internal int Rate {get;private init;}
 internal string? Agent {get;private init;}internal IReadOnlyDictionary<int,string> Skins {get;private init;}=new Dictionary<int,string>();
 internal IReadOnlyList<Frame> Frames {get;private init;}=[];
 internal IReadOnlySet<int> JumpTicks {get;private init;}=new HashSet<int>();
 internal JsonElement? MapProps {get;private init;}internal CameraEdit? Edit {get;private init;}
 internal double Seconds=>(Frames.Count-1d)/Rate;

 internal static bool IsTake(string path)=>path.EndsWith(Extension,StringComparison.OrdinalIgnoreCase);
 internal static SourceTakeFile Read(string path)
 {
  using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
  if(stream.Length is <=0 or >MaxBytes)throw new InvalidDataException("This recording is empty or larger than 160 MB.");
  var bytes=new byte[stream.Length];stream.ReadExactly(bytes);return Parse(bytes);
 }
 // Map and length only, for lists: walks the file without keeping any frame.
 internal static (string MapId,double Seconds) Glance(string path)
 {
  byte[] bytes;using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read)){if(stream.Length is <=0 or >MaxBytes)throw new InvalidDataException("This recording is empty or larger than 160 MB.");bytes=new byte[stream.Length];stream.ReadExactly(bytes);}
  try
  {
   var text=bytes.AsSpan();if(text.StartsWith((ReadOnlySpan<byte>)[0xEF,0xBB,0xBF]))text=text[3..];
   var reader=new Utf8JsonReader(text,new JsonReaderOptions{MaxDepth=32});var frames=0;var rate=0;string? map=null,format=null;reader.Read();
   while(reader.Read()&&reader.TokenType==JsonTokenType.PropertyName)
   {
    var name=reader.GetString();reader.Read();
    if(name=="frames"&&reader.TokenType==JsonTokenType.StartArray){while(reader.Read()&&reader.TokenType!=JsonTokenType.EndArray){reader.Skip();frames++;}}
    else if(name=="tickRate"&&reader.TokenType==JsonTokenType.Number)rate=reader.GetInt32();else if(name=="mapId"&&reader.TokenType==JsonTokenType.String)map=reader.GetString();else if(name=="format"&&reader.TokenType==JsonTokenType.String)format=reader.GetString();
    else reader.Skip();
   }
   return format==FormatId&&map is not null&&map.StartsWith("local-",StringComparison.Ordinal)&&map.Length>6&&rate is >=1 and <=MaxRate&&frames>1?(map,(frames-1d)/rate):throw Invalid("This file is not a recorded take.");
  }
  catch(Exception error)when(error is JsonException or FormatException or InvalidOperationException){throw new InvalidDataException("This recording is damaged or incomplete.",error);}
 }
 internal static SourceTakeFile Parse(byte[] bytes)
 {
  try{return ParseCore(bytes);}
  catch(Exception error)when(error is JsonException or FormatException or InvalidOperationException or KeyNotFoundException)
  {throw new InvalidDataException("This recording is damaged or incomplete.",error);}
 }
 static SourceTakeFile ParseCore(byte[] bytes)
 {
  var text=bytes.AsSpan();if(text.StartsWith((ReadOnlySpan<byte>)[0xEF,0xBB,0xBF]))text=text[3..];
  var reader=new Utf8JsonReader(text,new JsonReaderOptions{MaxDepth=32});
  if(!reader.Read()||reader.TokenType!=JsonTokenType.StartObject)throw Invalid("This file is not a recorded take.");
  // One frame is parsed at a time, so a long recording never needs a document tree over the whole file.
  var head=new Dictionary<string,JsonElement>(StringComparer.Ordinal);var frames=new List<Frame>();var seen=false;
  while(reader.Read()&&reader.TokenType==JsonTokenType.PropertyName)
  {
   var name=reader.GetString()!;if(!reader.Read())throw Invalid("This recording is damaged or incomplete.");
   if(name!="frames"){using var part=JsonDocument.ParseValue(ref reader);head[name]=part.RootElement.Clone();continue;}
   if(seen||reader.TokenType!=JsonTokenType.StartArray)throw Invalid("This recording has no usable movement.");seen=true;
   while(reader.Read()&&reader.TokenType!=JsonTokenType.EndArray)
   {
    if(frames.Count>MaxSeconds*MaxRate)throw Invalid("This recording is longer than an hour.");
    using var row=JsonDocument.ParseValue(ref reader);frames.Add(ReadFrame(row.RootElement,frames.Count));
   }
  }
  string? Text(string key)=>head.TryGetValue(key,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString():null;
  if(Text("format")!=FormatId||!head.TryGetValue("version",out var version)||version.ValueKind!=JsonValueKind.Number||version.GetInt32()!=1)throw Invalid("This file is not a recorded take, or it comes from a newer version.");
  var rate=head.TryGetValue("tickRate",out var r)&&r.ValueKind==JsonValueKind.Number?r.GetInt32():0;
  if(rate is <1 or >MaxRate||frames.Count<2||frames.Count>(long)MaxSeconds*rate+1)throw Invalid("This recording has no usable movement.");
  var map=Text("mapId");if(map is not {Length:>6 and <=70}||!map.StartsWith("local-",StringComparison.Ordinal)||!map.All(c=>char.IsAsciiLetterOrDigit(c)||c=='-'))throw Invalid("This recording names no known map.");
  var scene=Text("sceneSha256");if(scene is not null&&!Digest(scene))throw Invalid("This recording's map version is invalid.");
  var agent=Text("agentCode");if(agent is not null&&!Code(agent))agent=null;
  var skins=new Dictionary<int,string>();
  if(head.TryGetValue("weaponSkins",out var worn)&&worn.ValueKind==JsonValueKind.Object)
   foreach(var skin in worn.EnumerateObject())if(int.TryParse(skin.Name,System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out var slot)&&SkinKey(skin.Value) is { } key)skins[slot]=key;
  var jumps=new HashSet<int>();
  if(head.TryGetValue("events",out var events)&&events.ValueKind==JsonValueKind.Array)
   foreach(var e in events.EnumerateArray())if(e.ValueKind==JsonValueKind.Object&&e.TryGetProperty("tick",out var tick)&&tick.TryGetInt32(out var at)&&e.TryGetProperty("type",out var type)&&type.GetString() is "jump" or "bhop" or "jumpbug" or "edgebug")jumps.Add(at);
  return new(){Sha256=Convert.ToHexStringLower(SHA256.HashData(bytes)),Bytes=bytes.Length,MapId=map,SceneSha256=scene,Rate=rate,Agent=agent,Skins=skins,Frames=frames,JumpTicks=jumps,
   MapProps=head.TryGetValue("mapProps",out var props)&&props.ValueKind==JsonValueKind.Array&&props.GetArrayLength()>0?props:null,Edit=head.TryGetValue("edit",out var edit)?ReadEdit(edit):null};
 }
 static InvalidDataException Invalid(string message)=>new(message);
 internal static bool Digest(string s)=>s.Length==64&&s.All(c=>c is >='0' and <='9' or >='a' and <='f');
 internal static bool Code(string s)=>s.Length is >0 and <=64&&s.All(c=>char.IsAsciiLetterOrDigit(c)||c=='_');
 static string? SkinKey(JsonElement v)=>v.ValueKind==JsonValueKind.String&&v.GetString() is {Length:>0 and <=300} s&&!s.Any(char.IsControl)?s:null;
 static bool Flag(JsonElement f,string key)=>f.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.True;
 static double? Optional(JsonElement f,string key,double limit)
 {
  if(!f.TryGetProperty(key,out var v)||v.ValueKind!=JsonValueKind.Number)return null;
  var n=v.GetDouble();return double.IsFinite(n)&&Math.Abs(n)<=limit?n:throw Invalid($"This recording holds an impossible value ({key}).");
 }
 static double Number(JsonElement f,string key,double limit)=>Optional(f,key,limit)??throw Invalid($"This recording is missing {key}.");
 static double[]? Point(JsonElement f,string key)
 {
  if(!f.TryGetProperty(key,out var v)||v.ValueKind!=JsonValueKind.Array||v.GetArrayLength()!=3)return null;
  var p=v.EnumerateArray().Select(n=>n.GetDouble()).ToArray();return p.All(n=>double.IsFinite(n)&&Math.Abs(n)<=10000)?p:null;
 }
 static Frame ReadFrame(JsonElement f,int index)
 {
  if(f.ValueKind!=JsonValueKind.Object)throw Invalid($"This recording is damaged at step {index}.");
  var crouched=Flag(f,"crouched");var y=Number(f,"y",10000);
  var frame=new Frame{X=Number(f,"x",10000),Y=y,Z=Number(f,"z",10000),Vy=Optional(f,"vy",10000)??0,Yaw=Number(f,"yaw",1e6),Pitch=Number(f,"pitch",2),Crouched=crouched,
   EyeY=Optional(f,"eyeY",10010)??y+(crouched?CrouchedEye:StandingEye),Stance=Math.Clamp(Optional(f,"stanceBlend",10)??(crouched?1:0),0,1),Health=Optional(f,"health",1e6),
   Grounded=Flag(f,"grounded"),Teleport=Flag(f,"teleport"),Shot=Flag(f,"shot"),Alternate=Flag(f,"secondaryShot"),Reloading=Flag(f,"reloading"),Equip=Flag(f,"equip"),Inspect=Flag(f,"inspect"),
   Scoped=Flag(f,"scoped"),Practice=Flag(f,"practiceBots"),Weapon=(int)(Optional(f,"weapon",10000)??-1),BotWeapon=(int)(Optional(f,"botWeapon",10000)??-1),BotCrouch=(int)(Optional(f,"botCrouch",65535)??0),
   DeathZone=f.TryGetProperty("deathZone",out var zone)&&zone.ValueKind==JsonValueKind.String?zone.GetString():null,DeathYaw=Optional(f,"deathYaw",1e6)};
  if(f.TryGetProperty("skin",out var skin)){frame.HasSkin=true;frame.Skin=SkinKey(skin);}
  if(f.TryGetProperty("tracer",out var line)&&line.ValueKind==JsonValueKind.Object&&Point(line,"start") is { } from&&Point(line,"end") is { } to)
   frame.Line=new(from,to,line.TryGetProperty("impact",out var hit)&&hit.ValueKind is not (JsonValueKind.False or JsonValueKind.Null));
  if(f.TryGetProperty("boostTeammate",out var mate)&&mate.ValueKind==JsonValueKind.Object)
   frame.Boost=new(Number(mate,"x",10000),Number(mate,"y",10000),Number(mate,"z",10000),Number(mate,"yaw",1e6),Flag(mate,"crouched"));
  if(f.TryGetProperty("bots",out var bots)&&bots.ValueKind==JsonValueKind.Array)
  {
   if(bots.GetArrayLength()>MaxBots)throw Invalid("This recording holds more bots than a take supports.");
   frame.Bots=bots.EnumerateArray().Select(b=>
   {
    if(b.ValueKind!=JsonValueKind.Array||b.GetArrayLength()<7)throw Invalid($"This recording is damaged at step {index}.");
    var v=new double[6];for(var i=0;i<6;i++){v[i]=b[i].GetDouble();if(!double.IsFinite(v[i])||Math.Abs(v[i])>(i==3?1e6:10000))throw Invalid($"This recording is damaged at step {index}.");}
    return new Bot(v[0],v[1],v[2],v[3],v[4],v[5],b[6].ValueKind==JsonValueKind.True);
   }).ToArray();
   T[]? Row<T>(string key,Func<JsonElement,T> read)=>f.TryGetProperty(key,out var row)&&row.ValueKind==JsonValueKind.Array&&row.GetArrayLength()==frame.Bots.Length?[..row.EnumerateArray().Select(read)]:null;
   static double? Maybe(JsonElement v)=>v.ValueKind==JsonValueKind.Number&&double.IsFinite(v.GetDouble())?v.GetDouble():null;
   frame.BotZones=Row("botDeathZones",v=>v.ValueKind==JsonValueKind.String?v.GetString():null);frame.BotYaws=Row("botDeathYaws",Maybe);
   frame.BotAges=Row("botDeathElapsed",Maybe)??Row("botDeathAges",Maybe);
  }
  return frame;
 }
 // The marks and camera keys saved with a take. Anything unusable is left out: the recording itself never depends on them.
 static CameraEdit? ReadEdit(JsonElement e)
 {
  if(e.ValueKind!=JsonValueKind.Object)return null;
  double? Mark(string key)=>e.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.Number&&double.IsFinite(v.GetDouble())&&v.GetDouble()>=0?v.GetDouble():null;
  var keys=new List<CameraKeyRow>();
  if(e.TryGetProperty("cameraKeys",out var rows)&&rows.ValueKind==JsonValueKind.Array)
   foreach(var k in rows.EnumerateArray().Take(256))
   {
    if(k.ValueKind!=JsonValueKind.Object)continue;
    double N(string key,double fallback)=>k.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.Number&&double.IsFinite(v.GetDouble())?v.GetDouble():fallback;
    var at=N("t",-1);if(at<0||Math.Abs(N("x",0))>10000||Math.Abs(N("y",0))>10000||Math.Abs(N("z",0))>10000)continue;
    keys.Add(new(at,N("x",0),N("y",0),N("z",0),N("yaw",0),N("pitch",0),N("roll",0),Math.Clamp(N("fov",70),8,150)));
   }
  keys.Sort((a,b)=>a.Seconds.CompareTo(b.Seconds));
  return new(keys,e.TryGetProperty("interpolation",out var mode)&&mode.ValueKind==JsonValueKind.String?mode.GetString()!:"smooth",Mark("trimIn"),Mark("trimOut"));
 }

 // ---------- units ----------
 internal const double Degrees=180/Math.PI;
 internal static double BodyYaw(double yaw)=>CameraMath.Wrap(yaw*Degrees+90);
 internal static double CameraYaw(double yaw)=>CameraMath.Wrap(-yaw*Degrees);
 internal static double ViewPitch(double pitch)=>Math.Clamp(pitch*Degrees,-89,89);
 internal static (double X,double Y,double Z) Scene(double x,double y,double z)=>(x*100,-z*100,y*100);
 internal static long Ms(double seconds)=>(long)Math.Floor(seconds*1000+.5);
}
