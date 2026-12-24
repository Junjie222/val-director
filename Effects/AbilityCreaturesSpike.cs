using System.Numerics;
namespace ValorantMvm;

// A creature that has the spike (Gekko's Wingman): it runs with the spike held up and plants and defuses at the recorded times, not at those
// guessed from its path; the spike hangs on the socket its own class names, on the creature's skeleton. The run clip and that skeleton come
// with the prepared spike (SpikeLibrary); without them the creature moves as before and the spike is not drawn in its hands.
static class SpikeCreature
{
 internal const string Run="run_spike";
 // Hold: the bone of the spike in the creature's bind pose, glTF metres; RunClip is null when the clip does not fit the creature's animations.
 internal sealed record Carrier(int Joints,int Joint,Matrix4x4 Hold,AbilityCreatures.Clip? RunClip);
 // Recorded moments in seconds of the creature's life.
 internal sealed record Times((double From,double To)? Carry,IReadOnlyList<(double From,double To)> Plants,IReadOnlyList<(double From,double To)> Defuses){internal bool Any=>Carry is not null||Plants.Count+Defuses.Count>0;}
 internal static Times TimesOf(SpikeData spike,int guid,long startMs,double life)
 {
  (double,double) Span(long from,long to)=>(Math.Max(0,(from-startMs)/1000d),Math.Min(life,(to-startMs)/1000d));bool Lives((double From,double To) s)=>s.To>s.From;
  var carry=spike.Carried.Where(c=>c.CreatureGuid==guid).Select(c=>Span(c.StartMs,c.EndMs)).Where(Lives).ToArray();
  return new(carry.Length==0?null:(carry.Min(s=>s.Item1),carry.Max(s=>s.Item2)),spike.Plants.Where(p=>p.CreatureGuid==guid).Select(p=>Span(p.StartMs,p.EndMs)).Where(Lives).ToArray(),spike.Defuses.Where(d=>d.CreatureGuid==guid).Select(d=>Span(d.StartMs,d.EndMs)).Where(Lives).ToArray());
 }
 // The creature's rig and plan with what the replay recorded of the spike.
 internal static (AbilityCreatures.Rig Rig,AbilityCreatures.Plan Plan) With(string mesh,AbilityCreatures.Rig rig,AbilityCreatures.Plan plan,int guid,string source,double life)
 {
  if(!SpikeData.Available||SpikeLibrary.Off)return(rig,plan);var spike=SpikeData.LoadBundled();if(!spike.Carried.Any(c=>c.CreatureGuid==guid)&&!spike.Defuses.Any(d=>d.CreatureGuid==guid))return(rig,plan);
  if(AbilityData.LoadBundled().PresentationWorldObjects.FirstOrDefault(o=>o.ActorGuid==guid&&o.ClassPath==source&&Math.Abs((o.EndMsExclusive-o.StartMs)/1000d-life)<.002) is not { } actor)return(rig,plan);
  return Recorded(rig,plan,TimesOf(spike,guid,actor.StartMs,life),SpikeLibrary.Load()?.Carrier(mesh)?.RunClip);
 }
 // The recorded moves take the place of what was guessed for the same stop: a wait before one belongs to the run, and what is left of the stop
 // after it holds its last pose.
 internal static (AbilityCreatures.Rig Rig,AbilityCreatures.Plan Plan) Recorded(AbilityCreatures.Rig rig,AbilityCreatures.Plan plan,Times times,AbilityCreatures.Clip? run)
 {
  if(!times.Any||!rig.Clips.ContainsKey("run"))return(rig,plan);static bool Moving(string state)=>state is "run" or "intro";var moves=new List<AbilityCreatures.Span>();
  if(rig.Clips.ContainsKey("plant"))moves.AddRange(times.Plants.Select(p=>new AbilityCreatures.Span("plant",p.From,p.To)));
  if(rig.Clips.ContainsKey("defuse"))foreach(var (from,to) in times.Defuses)
  {var lead=rig.Clips.TryGetValue("defuse_intro",out var intro)?Math.Min(to,from+intro.Length):from;if(lead>from)moves.Add(new("defuse_intro",from,lead));if(to>lead)moves.Add(new("defuse",lead,to));}
  moves=[..moves.OrderBy(m=>m.From)];var spans=plan.Spans.Select(s=>!Moving(s.State)&&moves.Any(m=>m.From<s.To&&m.To>s.From)?s with{State="run"}:s).ToList();
  for(var i=0;i<moves.Count;i++)
  {
   var (m,next)=(moves[i],i+1<moves.Count?moves[i+1].From:double.MaxValue);foreach(var s in plan.Spans)if(!Moving(s.State)&&s.From<m.To&&s.To>m.To)m=m with{To=Math.Max(m.To,Math.Min(s.To,next))};
   Cut(spans,m.From,m.To);spans.Add(m);
  }
  if(times.Carry is { } carry&&run is not null)
  {
   rig=rig with{Clips=new Dictionary<string,AbilityCreatures.Clip>(rig.Clips,StringComparer.Ordinal){[Run]=run}};
   foreach(var s in spans.Where(s=>s.State=="run"&&s.From<carry.To&&s.To>carry.From).ToArray()){var held=new AbilityCreatures.Span(Run,Math.Max(s.From,carry.From),Math.Min(s.To,carry.To));Cut(spans,held.From,held.To);spans.Add(held);}
  }
  var joined=new List<AbilityCreatures.Span>();foreach(var s in spans.OrderBy(s=>s.From))if(joined.Count>0&&s.State is "run" or Run&&joined[^1].State==s.State)joined[^1]=joined[^1] with{To=s.To};else joined.Add(s);
  return(rig,plan with{Spans=[..joined]});
 }
 static void Cut(List<AbilityCreatures.Span> spans,double from,double to)
 {foreach(var s in spans.Where(s=>s.From<to&&s.To>from).ToArray()){spans.Remove(s);if(s.From<from)spans.Add(s with{To=from});if(s.To>to)spans.Add(s with{From=to});}}
 // ---- where the spike is ----
 // glTF metres (x forward, y up, z right) <-> Unreal's axes in centimetres (x forward, y right, z up), row vectors.
 internal static float[] Unreal(Matrix4x4 m)=>[m.M11,m.M13,m.M12,m.M31,m.M33,m.M32,m.M21,m.M23,m.M22,m.M41*100,m.M43*100,m.M42*100];
 internal static Matrix4x4 Gltf(ReadOnlySpan<float> m)=>new(m[0],m[2],m[1],0,m[6],m[8],m[7],0,m[3],m[5],m[4],0,m[9]/100,m[11]/100,m[10]/100,1);
 // The carrier's skeleton and its run with the spike, as finished matrices in the layout of the creature animations.
 internal static Carrier? Read(ThirdPersonAbilityAttachments.Rig rig,string bone,ThirdPersonAbilityAnimations.Clip run)
 {
  var node=Array.IndexOf(rig.Names,bone);var joint=node<0?-1:Array.IndexOf(rig.Joints,node);if(joint<0||!Matrix4x4.Invert(rig.InverseBind[joint],out var hold))return null;
  AbilityCreatures.Clip? clip=null;
  if(run.Frames is >=2 and <=4096&&run.Length>0&&!run.Additive)
  {
   var values=new List<float>(run.Frames*rig.Joints.Length*12);
   for(var f=0;f<run.Frames;f++)
   {
    var local=rig.Bind.ToArray();ThirdPersonAbilityAttachments.ApplyClip(rig,local,run,run.Rate>0?f/run.Rate:0,1);var globals=ThirdPersonAbilityAttachments.Globals(rig,local);
    for(var j=0;j<rig.Joints.Length;j++)values.AddRange(Unreal(rig.InverseBind[j]*globals[rig.Joints[j]]));
   }
   if(values.All(v=>float.IsFinite(v)&&Math.Abs(v)<=1000))clip=new(run.Frames,run.Length,0,[..values]);
  }
  return new(rig.Joints.Length,joint,hold,clip);
 }
}
