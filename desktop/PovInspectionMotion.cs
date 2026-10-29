using System.Text.Json;
namespace ValorantMvm;

// A deterministic montage clock over decoded native sections/segments. Recorded FXC
// edges select a pose; they do not establish the unrecorded native montage playhead.
internal static class PovInspectionMotion
{
 internal sealed record Pose(string Clip,double Seconds,double Weight,bool ManualStartInferred,string Evidence);
 internal sealed record Segment(string Clip,double Start,double Duration,double Rate,int Loops);
 internal sealed record Section(string Name,double Start,string? Next);
 internal sealed class Target
 {
  internal required Segment[] Segments;internal required Section[] Sections;internal required double Length,Rate,BlendIn,BlendOut;
  internal required bool StopOnDestroy,ManualStart;internal string Evidence="",Slot="";internal double StopBlendOut;
  internal Pose? At(double age,double duration)
  {
   if(!double.IsFinite(age)||age<0||Rate<=0)return null;var stopped=age>=duration;var weight=BlendIn>0?Math.Clamp(age/BlendIn,0,1):1d;
   if(stopped&&StopOnDestroy){if(StopBlendOut<=0||age-duration>=StopBlendOut)return null;weight*=1-Math.Clamp((age-duration)/StopBlendOut,0,1);}
   var mapped=Clock(age*Rate);if(mapped is null)return null;
   // A terminal section completes even when a later FXC Stop is still pending.
   // Source cycles alone loop; an active effect never loops a finite montage.
   if(mapped.Value.Terminal&&BlendOut>0)weight*=Math.Clamp(mapped.Value.Remaining/Rate/BlendOut,0,1);
   var time=mapped.Value.Time;
   foreach(var segment in Segments)
   {
    var span=segment.Duration/Math.Abs(segment.Rate)*segment.Loops;if(time<segment.Start||time>=segment.Start+span)continue;
    var local=(time-segment.Start)*Math.Abs(segment.Rate);if(segment.Loops>1)local%=segment.Duration;local=Math.Clamp(local,0,segment.Duration);
    if(segment.Rate<0)local=segment.Duration-local;
    return weight<=1e-8?null:new(segment.Clip,local,weight,ManualStart,Evidence+"; replay observation-edge phase reconstructed; native captured StartTime/TimeModifier and manual state are not a recovered playhead"+(stopped&&!StopOnDestroy?"; source StopOnDestroy=false continues until replacement/proven interruption; unrecorded force-stop byte remains unknown":""));
   }
   return null;
  }
  (double Time,double Remaining,bool Terminal)? Clock(double elapsed)
  {
   if(Sections.Length==0)return elapsed<Length?(elapsed,Length-elapsed,true):null;
   var current=0;var remaining=elapsed;var visits=new Dictionary<int,double>();
   for(var step=0;step<4096;step++)
   {
    var section=Sections[current];var end=current+1<Sections.Length?Sections[current+1].Start:Length;var span=end-section.Start;if(span<=1e-9)return null;
    if(visits.TryGetValue(current,out var previous))
    {
     var cycle=previous-remaining;if(cycle<=1e-9)return null;remaining%=cycle;visits.Clear();
    }
    else visits.Add(current,remaining);
    var terminal=section.Next is null||section.Next.Equals("None",StringComparison.OrdinalIgnoreCase);
    if(remaining<span)return(section.Start+remaining,span-remaining,terminal);
    remaining-=span;if(terminal)return null;var next=Array.FindIndex(Sections,s=>s.Name==section.Next);if(next<0)throw new InvalidDataException("Native inspect section references a missing successor: "+section.Next);current=next;
   }
   throw new InvalidDataException("Native inspect section traversal exceeded its bound.");
  }
 }
 internal static Target Read(JsonElement value,Func<string,double?> clipLength)
 {
  double Number(string name,double fallback)=>value.TryGetProperty(name,out var n)&&n.ValueKind==JsonValueKind.Number?n.GetDouble():fallback;
  bool Flag(string name,bool fallback)=>value.TryGetProperty(name,out var n)&&n.ValueKind is JsonValueKind.True or JsonValueKind.False?n.GetBoolean():fallback;
  var segments=value.GetProperty("segments").EnumerateArray().Select(s=>
  {
   var clip=s.GetProperty("clip").GetString()!;var length=clipLength(clip)??throw new InvalidDataException("Native inspection references an absent clip: "+clip);
   var start=s.GetProperty("start_seconds").GetDouble();var rate=s.TryGetProperty("play_rate",out var p)?p.GetDouble():1;var loops=s.TryGetProperty("loop_count",out p)?p.GetInt32():1;
   if(!double.IsFinite(start)||start<0||!double.IsFinite(length)||length<=0||!double.IsFinite(rate)||Math.Abs(rate)<1e-8||Math.Abs(rate)>100||loops<1||loops>10000)throw new InvalidDataException("Native inspection segment bounds are invalid.");
   return new Segment(clip,start,length,rate,loops);
  }).OrderBy(s=>s.Start).ToArray();
  var sections=value.TryGetProperty("sections",out var rawSections)?rawSections.EnumerateArray().Select(s=>new Section(s.GetProperty("name").GetString()!,s.GetProperty("start_seconds").GetDouble(),s.TryGetProperty("next",out var next)&&next.ValueKind==JsonValueKind.String?next.GetString():null)).OrderBy(s=>s.Start).ToArray():[];
  var result=new Target{Segments=segments,Sections=sections,Length=Number("length_seconds",segments.Select(s=>s.Start+s.Duration/Math.Abs(s.Rate)*s.Loops).DefaultIfEmpty(0).Max()),Rate=Number("play_rate",1),BlendIn=Number("blend_in_seconds",0),BlendOut=Number("blend_out_seconds",0),StopOnDestroy=Flag("stop_on_effect_destroy",true),ManualStart=Flag("manual_start",false),Evidence=value.TryGetProperty("evidence",out var e)?e.ToString():"Typed native inspect component/montage binding"};
  result.Slot=value.TryGetProperty("slot_name",out var slot)&&slot.ValueKind==JsonValueKind.String?slot.GetString()!:"";
  if(value.TryGetProperty("component_flags",out var flags)&&flags.TryGetProperty("stop_blend_out_seconds",out var stop)&&stop.ValueKind==JsonValueKind.Number)result.StopBlendOut=stop.GetDouble();
  if(value.TryGetProperty("stop_force_policy",out var force)&&force.TryGetProperty("native_equippable_stop_blend_seconds",out var gunStop)&&gunStop.ValueKind==JsonValueKind.Number)result.StopBlendOut=gunStop.GetDouble();
  if(!value.TryGetProperty("blend_in_seconds",out var knownIn)||knownIn.ValueKind!=JsonValueKind.Number||!value.TryGetProperty("blend_out_seconds",out var knownOut)||knownOut.ValueKind!=JsonValueKind.Number)result.Evidence+="; missing montage blend fields use zero-weight-duration fallback, inferred";
  if(segments.Length==0||result.Length<=0||!double.IsFinite(result.Length)||!double.IsFinite(result.Rate)||result.Rate<=0||result.Rate>100||result.BlendIn<0||result.BlendOut<0||result.StopBlendOut<0||!double.IsFinite(result.StopBlendOut)||!double.IsFinite(result.BlendIn)||!double.IsFinite(result.BlendOut)||sections.Any(s=>s.Start<0||s.Start>=result.Length)||sections.Select(s=>s.Name).Distinct(StringComparer.Ordinal).Count()!=sections.Length)throw new InvalidDataException("Native inspection montage bounds are invalid.");
  return result;
 }
}
