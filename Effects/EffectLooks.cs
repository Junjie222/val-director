using System.IO;
using System.Text.Json;

namespace ValorantMvm;

// How the installed game itself draws the materials of an ability (section "looks" of an agent's native-vfx.json, mvm-effect-looks-1): its own
// small shader, translated on this PC by the map tools, with the numbers and pictures the material feeds it. This program ships none of them.
// A material without a look, or a way of drawing the tools do not fully know, keeps the older translation from its parameters.
// MVM_GAME_LOOKS_OFF=1 leaves them all out.
sealed class EffectLooks
{
 internal const string Schema="mvm-effect-looks-1";
 // What a material is drawn on. The first shader of the first three is made for them and takes plain corners and particles.
 internal enum Way{Sprite,Mesh,Trail,Plain}
 internal static Way WayOf(string kind)=>kind switch{"mesh"=>Way.Mesh,"ribbon" or "beam"=>Way.Trail,_=>Way.Sprite};
 internal const int CornerFloats=22,ParticleFloats=40;const int MostPrograms=4096,MostRows=4096,MostPictures=32,MostText=4<<20;
 internal sealed record Program(Way Way,string VertexFile,string PixelFile,IReadOnlyList<MapSurfaces.Buffer> Buffers,IReadOnlyList<MapSurfaces.Slot> Slots,bool Moves){internal string Key=>Path.GetFileName(VertexFile)+"|"+Path.GetFileName(PixelFile);}
 internal sealed record Variant(string Parameter,double[] Colour,float[] Values,IReadOnlyList<Follows>? Open=null);
 // A number of the material that follows from what the game's code sets while an ability runs, as the steps that make it (letters c and p: the
 // middle and the radius of a patch on the ground; d: the numbers of its particle; w: when a wall began to open or to go in seconds, how fast that
 // runs along it, how much of it is there, and 1 while it opens).
 internal readonly record struct Step(Sum Do,double Number,int Input);internal enum Sum{Number,Input,Sin,Cos,Sqrt,Rcp,Saturate,Abs,Floor,Ceil,Frac,Fractional,Sign,Add,Sub,Mul,Div,Min,Max,Fmod}
 internal sealed record Follows(int At,Step[] Steps)
 {
  internal const int Most=64;
  // Runs on eight inputs: the place (four numbers), then the particle's numbers. An impossible step gives 0, as in the game.
  internal double Of(ReadOnlySpan<double> inputs)
  {
   Span<double> s=stackalloc double[Most];var n=0;
   foreach(var step in Steps)
   {
    if(step.Do==Sum.Number){s[n++]=step.Number;continue;}if(step.Do==Sum.Input){s[n++]=inputs[step.Input];continue;}
    if(step.Do>=Sum.Add){var b=s[--n];var a=s[n-1];var r=step.Do switch{Sum.Add=>a+b,Sum.Sub=>a-b,Sum.Mul=>a*b,Sum.Div=>a/b,Sum.Min=>Math.Min(a,b),Sum.Max=>Math.Max(a,b),_=>a%b};s[n-1]=double.IsFinite(r)?r:0;continue;}
    var v=s[n-1];var one=step.Do switch{Sum.Sin=>Math.Sin(v),Sum.Cos=>Math.Cos(v),Sum.Sqrt=>Math.Sqrt(v),Sum.Rcp=>1/v,Sum.Saturate=>Math.Clamp(v,0,1),Sum.Abs=>Math.Abs(v),Sum.Floor=>Math.Floor(v),Sum.Ceil=>Math.Ceiling(v),Sum.Frac=>v-Math.Floor(v),Sum.Fractional=>v-Math.Truncate(v),_=>Math.Sign(v)};s[n-1]=double.IsFinite(one)?one:0;
   }
   return s[0];
  }
  internal static Follows Read(int at,JsonElement steps)
  {
   var list=new List<Step>();var held=0;
   foreach(var e in steps.EnumerateArray())
   {
    if(e.ValueKind==JsonValueKind.Number){list.Add(new(Sum.Number,e.GetDouble(),0));held++;}
    else if(e.GetString() is {Length:2} name&&name[0] is 'c' or 'p' or 'd' or 'w'&&name[1] is >='0' and <='3'){list.Add(new(Sum.Input,0,(name[0]=='d'?4:0)+name[1]-'0'));held++;}
    else{if(!Enum.TryParse<Sum>(e.GetString(),true,out var sum)||!Enum.IsDefined(sum)||sum<=Sum.Input||int.TryParse(e.GetString(),out _))throw new InvalidDataException("unknown step in the ability looks: "+e.GetString());list.Add(new(sum,0,0));if(sum>=Sum.Add)held--;if(held<1)throw new InvalidDataException("bad steps in the ability looks");}
    if(list.Count>Most)throw new InvalidDataException("too many steps in the ability looks");
   }
   return held==1?new(at,[..list]):throw new InvalidDataException("bad steps in the ability looks");
  }
 }
 // Variants: the same material with one colour of its own set by the particle system, for friends or for the other team.
 internal sealed record Look(string Material,Program?[] Ways,MapSurfaces.Blend Blend,bool TwoSided,bool HiddenBySolid,float[] Values,MapSurfaces.Picture[] Pictures)
 {
  internal IReadOnlyList<Variant> Variants{get;init;}=[];internal IReadOnlyList<Follows> Open{get;init;}=[];
  // A mark on the ground: its mesh is the box it is thrown through, onto whatever solid lies inside.
  internal bool Ground{get;init;}
  // Whether the game's code sets this one of the first four inputs.
  internal bool Takes(int input)=>Open.Any(f=>f.Steps.Any(s=>s.Do==Sum.Input&&s.Input==input));
  // The numbers with a patch's middle and radius and its particle's numbers filled in.
  internal float[] With(ReadOnlySpan<double> place,ReadOnlySpan<double> particle)
  {
   Span<double> inputs=stackalloc double[8];for(var i=0;i<4;i++){inputs[i]=i<place.Length?place[i]:0;inputs[4+i]=i<particle.Length?particle[i]:0;}
   var values=(float[])Values.Clone();foreach(var f in Open){var v=(float)f.Of(inputs);values[f.At]=float.IsFinite(v)?v:0;}return values;
  }
  internal Look Tinted(string parameter,double r,double g,double b)
  {foreach(var v in Variants)if(v.Parameter.Equals(parameter,StringComparison.OrdinalIgnoreCase)&&Math.Abs(v.Colour[0]-r)+Math.Abs(v.Colour[1]-g)+Math.Abs(v.Colour[2]-b)<1e-3)return tinted.GetValue(v,x=>this with{Values=x.Values,Variants=[],Open=x.Open??Open});return this;}
  static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Variant,Look> tinted=new();
 }
 // Set by the renderer when the graphics driver cannot run these shaders; a program that would not start is named and its looks are not used.
 internal static bool Unsupported;static readonly System.Collections.Concurrent.ConcurrentDictionary<string,string> broken=new(StringComparer.Ordinal);
 internal static IReadOnlyDictionary<string,string> Broken=>broken;internal static void Break(Program program,string why)=>broken.TryAdd(program.Key,why);
 // A look whose pictures cannot be read.
 internal static void Break(Look look,string why)=>broken.TryAdd(look.Material,why);
 // What parts made from the looks depend on: changes when a look falls out.
 internal static int State=>On?broken.Count:-1;
 internal static bool On=>!Unsupported&&!classicOnly&&Environment.GetEnvironmentVariable("MVM_GAME_LOOKS_OFF")!="1";
 // Parts asked for inside this scope use the older translation: what is held in the hands has its own field of view and depth.
 [ThreadStatic] static bool classicOnly;internal static Scope Classic(bool when=true){var before=classicOnly;classicOnly|=when;return new(before);}internal readonly struct Scope(bool before):IDisposable{public void Dispose()=>classicOnly=before;}
 readonly Dictionary<string,Look> looks=new(StringComparer.Ordinal);
 internal int Count=>looks.Count;internal IEnumerable<Look> All=>looks.Values;
 internal Look? For(string? material,Way way)=>material is not null&&looks.TryGetValue(material,out var look)&&look.Ways[(int)way] is { } program&&!broken.ContainsKey(program.Key)&&!broken.ContainsKey(material)?look:null;
 // Whether the tools gave this material that way at all, whatever this PC can draw.
 internal bool Has(string? material,Way way)=>material is not null&&looks.TryGetValue(material,out var look)&&look.Ways[(int)way] is not null;
 // The looks of one agent's file; the first file that describes a material wins, as for everything else in it. `file` finds a stored file by name.
 internal void Read(JsonElement root,Func<string,string> file)
 {
  if(root.GetProperty("schema").GetString()!=Schema)throw new InvalidDataException("the ability looks belong to another version");
  static bool Yes(JsonElement e,string name)=>e.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.True;
  static T Kind<T>(string? text) where T:struct,Enum=>Enum.TryParse<T>(text,true,out var v)&&Enum.IsDefined(v)?v:throw new InvalidDataException("unknown word in the ability looks: "+text);
  static int Whole(JsonElement e,int low,int high){var n=e.GetInt32();return n>=low&&n<=high?n:throw new InvalidDataException("number out of range in the ability looks");}
  static float[] Floats(string text){var bytes=Convert.FromBase64String(text);if(bytes.Length%16!=0||bytes.Length>MostRows*16)throw new InvalidDataException("bad shader values");var n=new float[bytes.Length/4];Buffer.BlockCopy(bytes,0,n,0,bytes.Length);return n.All(float.IsFinite)?n:throw new InvalidDataException("bad shader values");}
  var programs=root.GetProperty("programs").EnumerateArray().Select(e=>new Program(Kind<Way>(e.GetProperty("way").GetString()),file(Named(e.GetProperty("vertex").GetString()!)),file(Named(e.GetProperty("pixel").GetString()!)),
   [..e.GetProperty("buffers").EnumerateArray().Select(b=>new MapSurfaces.Buffer(b.GetProperty("block").GetString()!,Kind<MapSurfaces.Source>(b.GetProperty("kind").GetString()),Whole(b.GetProperty("rows"),1,MostRows)))],
   [..e.GetProperty("slots").EnumerateArray().Select(s=>new MapSurfaces.Slot(s.GetProperty("name").GetString()!,Kind<MapSurfaces.Source>(s.GetProperty("kind").GetString()),s.TryGetProperty("picture",out var p)?Whole(p,0,MostPictures-1):-1,Whole(s.GetProperty("dimensions"),1,4)))],Yes(e,"moves"))).ToArray();
  if(programs.Length>MostPrograms)throw new InvalidDataException("too many ability shaders");foreach(var p in programs)MapSurfaces.Check(p.Buffers,p.Slots);
  foreach(var m in root.GetProperty("materials").EnumerateObject())
  {
   if(looks.ContainsKey(m.Name))continue;var e=m.Value;var ways=new Program?[4];
   foreach(var w in e.GetProperty("ways").EnumerateObject()){var way=Kind<Way>(w.Name);var program=programs[Whole(w.Value,0,programs.Length-1)];if(program.Way!=way)throw new InvalidDataException("an ability look uses another way's shader");ways[(int)way]=program;}
   var pictures=e.GetProperty("pictures").EnumerateArray().Select(p=>new MapSurfaces.Picture(file(Named(p.GetProperty("file").GetString()!)),Sha(p.GetProperty("file").GetString()!),Yes(p,"srgb"),Kind<MapSurfaces.Edge>(p.GetProperty("across").GetString()),Kind<MapSurfaces.Edge>(p.GetProperty("down").GetString()),Yes(p,"nearest"),Yes(p,"around"))).ToArray();
   var values=Floats(e.GetProperty("values").GetString()!);IReadOnlyList<Follows>? Opened(JsonElement of,int size)=>of.TryGetProperty("open",out var all)?[..all.EnumerateObject().Select(x=>Follows.Read(int.TryParse(x.Name,out var at)&&at>=0&&at<size?at:throw new InvalidDataException("number out of range in the ability looks"),x.Value))]:null;
   var variants=e.TryGetProperty("variants",out var list)?list.EnumerateArray().Select(v=>new Variant(v.GetProperty("parameter").GetString()!,[..v.GetProperty("colour").EnumerateArray().Select(c=>c.GetDouble())],Floats(v.GetProperty("values").GetString()!),Opened(v,values.Length))).ToArray():[];
   foreach(var p in ways.OfType<Program>())if(p.Slots.Any(s=>s.Lacks(pictures))||p.Buffers.Any(b=>b.Kind==MapSurfaces.Source.Material&&(b.Rows*4>values.Length||variants.Any(v=>b.Rows*4>v.Values.Length))))throw new InvalidDataException("an ability look lacks a picture or a number");
   if(variants.Any(v=>v.Colour.Length!=3))throw new InvalidDataException("bad colour in the ability looks");
   looks[m.Name]=new(m.Name,ways,Kind<MapSurfaces.Blend>(e.GetProperty("blend").GetString()),Yes(e,"two_sided"),Yes(e,"hidden_by_solid"),values,pictures){Variants=variants,Open=Opened(e,values.Length)??[],Ground=Yes(e,"ground")};
  }
 }
 // Files are named by their content ("shaders/<sha>.frag"), so the name is the check.
 static string Named(string name)=>Sha(name).Length==64&&!name.Contains("..",StringComparison.Ordinal)&&!Path.IsPathRooted(name)?name:throw new InvalidDataException("bad file name in the ability looks");
 static string Sha(string name){var s=Path.GetFileNameWithoutExtension(name);return s.Length==64&&s.All(char.IsAsciiHexDigitLower)?s:throw new InvalidDataException("bad file name in the ability looks");}
 internal static string Text(string path)
 {if(new FileInfo(path).Length>MostText)throw new InvalidDataException("an ability shader is too large");return System.Text.Encoding.UTF8.GetString(LayerRows.File(path,Sha(path)));}
}

internal sealed partial class NativeVfx
{
 readonly EffectLooks looks=new();internal EffectLooks Looks=>looks;
 // How the game draws this material that way; null when that is not known or switched off.
 internal EffectLooks.Look? LookFor(string? material,EffectLooks.Way way)=>EffectLooks.On&&!DepthOnly(material)?looks.For(material,way):null;
 // A material that only fills the depth (the card behind Sage's wall) is never a picture.
 internal static bool DepthOnly(string? material)=>material?.EndsWith("/Occluder",StringComparison.Ordinal)==true;
 }
