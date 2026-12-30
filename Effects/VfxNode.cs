using System.Text.Json;
namespace ValorantMvm;

// The settings of an emitter, read from the effect data once. A JsonElement looks a name up by comparing text and turns a number's text into a
// number on every use, and the evaluator asks for the same few hundred settings for every particle of every frame. A node keeps what was read:
// its members, items and numbers, and what the evaluator worked out from it. It answers as the JsonElement it stands for does.
internal readonly struct VfxNode
{
 sealed class Body(JsonElement source)
 {
  internal readonly JsonElement Source=source;internal readonly JsonValueKind Kind=source.ValueKind;
  internal readonly double Number=source.ValueKind==JsonValueKind.Number?source.GetDouble():0;
  internal string? Text;internal VfxProperty[]? Members;internal VfxNode[]? Items;internal double[]? Numbers;internal string? ModuleType;internal object? Worked;
 }
 readonly Body? body;
 VfxNode(JsonElement source)=>body=source.ValueKind==JsonValueKind.Undefined?null:new(source);
 public static implicit operator VfxNode(JsonElement source)=>new(source);
 internal JsonValueKind ValueKind=>body?.Kind??JsonValueKind.Undefined;
 internal JsonElement Source=>body?.Source??default;
 // Each of these is worked out completely before it is kept, so a second thread at worst does the same work again.
 VfxProperty[] Members=>body!.Members??=[..body.Source.EnumerateObject().Select(p=>new VfxProperty(string.Intern(p.Name),p.Value))];
 VfxNode[] Items=>body?.Items??(body is null?throw new InvalidOperationException("No value."):body.Items=[..body.Source.EnumerateArray().Select(v=>(VfxNode)v)]);
 // The numbers of a list, without a node for each.
 internal double[] Numbers=>body!.Numbers??=[..body.Source.EnumerateArray().Select(v=>v.GetDouble())];
 internal bool TryGetProperty(string name,out VfxNode value)
 {
  if(ValueKind!=JsonValueKind.Object)throw new InvalidOperationException("Not an object.");
  // the last of two members with one name counts, as in a JsonElement
  var members=Members;for(var i=members.Length-1;i>=0;i--)if(ReferenceEquals(members[i].Name,name)||members[i].Name==name){value=members[i].Value;return true;}
  value=default;return false;
 }
 internal VfxNode GetProperty(string name)=>TryGetProperty(name,out var value)?value:throw new KeyNotFoundException(name);
 internal VfxProperty[] EnumerateObject()=>ValueKind==JsonValueKind.Object?Members:throw new InvalidOperationException("Not an object.");
 internal VfxNode[] EnumerateArray()=>ValueKind==JsonValueKind.Array?Items:throw new InvalidOperationException("Not a list.");
 internal int GetArrayLength()=>ValueKind==JsonValueKind.Array?body!.Source.GetArrayLength():throw new InvalidOperationException("Not a list.");
 internal VfxNode this[int index]=>EnumerateArray()[index];
 internal double GetDouble()=>ValueKind==JsonValueKind.Number?body!.Number:throw new InvalidOperationException("Not a number.");
 internal string? GetString()=>ValueKind==JsonValueKind.String?body!.Text??=body.Source.GetString():Source.GetString();
 internal bool GetBoolean()=>ValueKind switch{JsonValueKind.True=>true,JsonValueKind.False=>false,_=>throw new InvalidOperationException("Not a yes or no.")};
 internal string GetRawText()=>Source.GetRawText();
 // The type of a particle module without its _Seeded suffix.
 internal string ModuleType
 {
  get{if(body is null)return "";return body.ModuleType??=string.Intern(NativeVfx.Text(this,"type") is { } t?t.EndsWith("_Seeded",StringComparison.Ordinal)?t[..^7]:t:"");}
 }
 // What the evaluator worked out from this node, kept beside it.
 internal T Worked<T>(Func<VfxNode,T> make)where T:class
 {if(body!.Worked is T made)return made;made=make(this);body.Worked=made;return made;}
}
internal readonly record struct VfxProperty(string Name,VfxNode Value);
// Particle systems turned into the frame of a hit or an impact, kept for as long as the system they come from; emptied when many have gathered.
internal sealed class TurnedSystems
{
 internal const int Most=256;readonly System.Runtime.CompilerServices.ConditionalWeakTable<NativeVfx.ParticleSystemData,Dictionary<System.Windows.Media.Media3D.Matrix3D,NativeVfx.ParticleSystemData>> made=new();
 internal NativeVfx.ParticleSystemData For(NativeVfx.ParticleSystemData system,System.Windows.Media.Media3D.Matrix3D frame,Func<NativeVfx.ParticleSystemData,System.Windows.Media.Media3D.Matrix3D,NativeVfx.ParticleSystemData> turn)
 {
  var own=made.GetValue(system,_=>[]);lock(own)if(own.TryGetValue(frame,out var known))return known;
  var result=turn(system,frame);lock(own){if(own.Count>=Most)own.Clear();own[frame]=result;}return result;
 }
}

internal sealed partial class NativeVfx
{
 // A lookup table of a distribution as Dist reads it.
 sealed class DistTable
 {
  internal readonly double[]? Values;internal readonly bool Unbaked,HasCount;internal readonly VfxNode Resolved;internal readonly double? Lock,Stride,Sub;internal readonly int Count,Op;internal readonly double Bias,Scale;
  internal DistTable(VfxNode d)
  {
   var t=Field(d,"Table");var raw=Field(t,"Values");if(raw.ValueKind==JsonValueKind.Array&&raw.GetArrayLength()>0)Values=raw.Numbers;Resolved=Field(d,"Resolved");
   double? Set(string name)=>Field(t,name) is {ValueKind:JsonValueKind.Number} v?v.GetDouble():null;
   HasCount=t.ValueKind==JsonValueKind.Object&&t.TryGetProperty("EntryCount",out _);Unbaked=Values is null||Set("EntryCount")<=0;Lock=Set("LockFlag");Stride=Set("EntryStride");Sub=Set("SubEntryStride");
   Count=(int)(Set("EntryCount")??1);Op=(int)(Set("Op")??1);Bias=Set("TimeBias")??0;Scale=Set("TimeScale")??0;
  }
 }
 // The births of a spawn rate, integrated over emitter time in steps of 1/120 s. What had been counted when a step begins does not depend on the
 // particles' seed or on how long the emitter has run, so it is kept: an effect that has run for a while starts at the step its oldest living
 // particle can come from instead of at its beginning.
 internal const double RateStep=1/120d;internal const int MostRateSteps=20000;
 internal sealed class RateSteps(VfxNode spawn)
 {
  internal sealed record Known(int Length,double[] Rate,double[] Counted,long[] Next);
  volatile Known known=new(0,[],[],[]);
  internal double At(double seconds)=>(Dist(spawn,"Rate",seconds,.5)?[0]??0)*(Dist(spawn,"RateScale",seconds,.5)?[0]??1);
  // The rate, the count and the next particle's number at the start of the steps 0 to last.
  internal Known Until(int last)
  {
   if(known.Length>last)return known;
   lock(this)
   {
    var k=known;if(k.Length>last)return k;var size=Math.Min(MostRateSteps+1,Math.Max(last+1,Math.Max(64,k.Length*2)));double[] rate=new double[size],counted=new double[size];var next=new long[size];
    Array.Copy(k.Rate,rate,k.Length);Array.Copy(k.Counted,counted,k.Length);Array.Copy(k.Next,next,k.Length);var from=k.Length;if(from==0){rate[0]=Math.Max(0,At(0));from=1;}
    for(var s=from;s<size;s++)
    {
     var a=(s-1)*RateStep;var b=s*RateStep;rate[s]=Math.Max(0,At(b));var seg=(rate[s-1]+rate[s])*.5*(b-a);var n=next[s-1];while(n+1<=counted[s-1]+seg)n++;
     counted[s]=counted[s-1]+seg;next[s]=n;
    }
    return known=new(size,rate,counted,next);
   }
  }
 }
}
