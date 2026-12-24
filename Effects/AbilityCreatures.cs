using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// The native animations of creatures an ability sends out (Gekko's Wingman and Thrash), whose exported mesh alone stands in its bind pose.
// source-vfx/creatures/creatures.json names a mesh's clips; creatures.bin holds one finished skinning matrix per frame and joint (UE axes, cm).
// Which clip plays is INFERRED from the recorded movement: the blueprint's state is not in the replay. A creature unpacks, runs while it moves
// (steps follow its speed) and, standing still, attacks, or plants or defuses when it stays longer. Without the file the bind pose remains.
// A copy without that folder uses the animations prepared on this PC (PreparedCharacters), each only for the very mesh file it was made for.
static class AbilityCreatures
{
 // Own: the clip's own matrices, where it does not lie in the rig's.
 internal sealed record Clip(int Frames,double Length,int Start,float[]? Own=null);
 internal sealed record Rig(string Id,int Joints,IReadOnlyDictionary<string,Clip> Clips,float[] Data,double Lower=0);
 internal readonly record struct Span(string State,double From,double To);
 internal sealed record Plan(Span[] Spans,double[] Steps);
 const double Step=.05,Blend=.12,Moving=40,Lunge=1500;
 static readonly object gate=new();static string? loadedFrom;static Dictionary<string,Rig> rigs=[];
 static readonly Dictionary<(string Mesh,int Seed,double Stop,string Source),(Rig Rig,Plan Plan)> plans=[];static (SpikeData?,SpikeLibrary?) spike;static readonly List<((string Mesh,int Seed,double Age,string Source) Key,NativeVfx.MeshData Mesh)> posed=[];
 static Dictionary<string,Rig> Rigs
 {
  get
  {
   lock(gate)
   {
    // Every set of the match can hold creatures; a mesh takes the first set's animations, then those made with the agents.
    IReadOnlyList<string> folders=EffectSets.FoldersOf("creatures/creatures.json");if(PreparedCharacters.Creatures is { } prepared)folders=[..folders,Path.GetDirectoryName(prepared)!];var key=string.Join('|',folders);if(key==loadedFrom)return rigs;loadedFrom=key;rigs=new(StringComparer.Ordinal);plans.Clear();posed.Clear();
    foreach(var root in folders)
     try{var folder=Path.Combine(root,"creatures");foreach(var (mesh,rig) in Load(folder,Path.Combine(folder,"creatures.json")))rigs.TryAdd(mesh,rig);}catch(Exception error)when(error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException){System.Diagnostics.Trace.TraceWarning("Creature animations are unavailable: {0}",error.Message);}
    return rigs;
   }
  }
 }
 internal static Dictionary<string,Rig> Load(string folder,string manifest)
 {
  if(new FileInfo(manifest).Length>1<<20)throw new InvalidDataException("The creature list is too large.");using var json=JsonDocument.Parse(File.ReadAllBytes(manifest));var root=json.RootElement;if(root.GetProperty("schema").GetString()!="mvm-ability-creatures-1")throw new InvalidDataException("Unknown creature list.");
  var binary=root.GetProperty("binary");var file=Path.Combine(folder,Path.GetFileName(binary.GetProperty("file").GetString()!));if(new FileInfo(file).Length>64<<20)throw new InvalidDataException("The creature animations are too large.");
  var bytes=File.ReadAllBytes(file);if(!Convert.ToHexString(SHA256.HashData(bytes)).Equals(binary.GetProperty("sha256").GetString(),StringComparison.OrdinalIgnoreCase)||bytes.Length%4!=0)throw new InvalidDataException("The creature animations do not match their list.");
  var data=new float[bytes.Length/4];Buffer.BlockCopy(bytes,0,data,0,bytes.Length);if(data.Any(v=>!float.IsFinite(v)||Math.Abs(v)>1000))throw new InvalidDataException("A creature pose is out of range.");var found=new Dictionary<string,Rig>(StringComparer.Ordinal);
  foreach(var r in root.GetProperty("rigs").EnumerateArray())
  {
   if(r.TryGetProperty("mesh_file",out var made)&&EffectSets.FolderOf("meshes/"+Path.GetFileName(made.GetString()!)) is null)continue;
   var joints=r.GetProperty("joints").GetInt32();if(joints is <1 or >256)throw new InvalidDataException("A creature has an invalid skeleton.");var clips=new Dictionary<string,Clip>(StringComparer.Ordinal);
   foreach(var c in r.GetProperty("clips").EnumerateObject())
   {
    var clip=new Clip(c.Value.GetProperty("frames").GetInt32(),c.Value.GetProperty("length").GetDouble(),c.Value.GetProperty("offset").GetInt32()/4);if(clip.Frames is <2 or >4096||clip.Length is not(>0 and <60)||clip.Start<0||clip.Start+(long)clip.Frames*joints*12>data.Length)throw new InvalidDataException("A creature clip is out of range.");clips.Add(c.Name,clip);
   }
   // lower_cm: how far the feet of a standing clip end above the floor its recorded path implies.
   var lower=r.TryGetProperty("lower_cm",out var l)?l.GetDouble():0;if(lower is not(>=0 and <=30))throw new InvalidDataException("A creature stands too far off its path.");
   if(!clips.ContainsKey("run")&&!clips.ContainsKey("idle"))throw new InvalidDataException("A creature has no run or idle clip.");found.Add(r.GetProperty("mesh").GetString()!,new(r.GetProperty("id").GetString()!,joints,clips,data,lower));
  }
  return found;
 }
 internal static bool Has(string mesh)=>Rigs.ContainsKey(mesh);
 // What a creature does over its life, from its path alone. `at` gives its position in cm at a second of its life.
 internal static Plan PlanFor(Rig rig,Func<double,Point3D> at,double life)
 {
  life=Math.Clamp(life,0,120);var n=(int)Math.Ceiling(life/Step)+1;var speed=new double[n];for(var i=0;i<n;i++){var a=Math.Max(0,i*Step-.04);var b=Math.Min(life,i*Step+.04);speed[i]=b-a<.01?0:(at(b)-at(a)).Length/(b-a);}
  var typical=speed.Where(v=>v is >Moving and <Lunge).Order().ToArray();var pace=typical.Length==0?600:typical[typical.Length/2];var steps=new double[n];for(var i=1;i<n;i++)steps[i]=steps[i-1]+(speed[i]>Moving?Step*Math.Clamp(speed[i]/pace,.4,1.7):0);
  var spans=new List<Span>();var intro=rig.Clips.TryGetValue("intro",out var unpack)?Math.Min(life,unpack.Length):0;if(intro>0)spans.Add(new("intro",0,intro));
  // A creature that never walks (a turret, a drone) has only an idle clip and keeps playing it on its way.
  if(typical.Length*Step<.3||!rig.Clips.ContainsKey("run")){spans.Add(new(rig.Clips.ContainsKey("idle")?"idle":"run",intro,life+1));return new([..spans],steps);}
  string Kind(int i)=>speed[i]>=Lunge&&rig.Clips.ContainsKey("attack")&&!rig.Clips.ContainsKey("attack_intro")?"attack":speed[i]>Moving?"run":"still";
  for(var i=(int)Math.Round(intro/Step);i<n;)
  {
   var kind=Kind(i);var j=i;while(j<n&&Kind(j)==kind)j++;double from=Math.Max(intro,i*Step),to=j>=n?life+1:j*Step;var length=Math.Min(life,to)-from;i=j;
   // A pause of a moment (a landing, a corner) does not interrupt the run; a lunge lasts to the end of the clip.
   if(kind=="still")kind=length<.2?"run":rig.Clips.ContainsKey("idle")?"idle":length>5.5&&rig.Clips.ContainsKey("defuse")?"defuse":length>1.6&&rig.Clips.ContainsKey("plant")?"plant":rig.Clips.ContainsKey("attack")?"attack":"run";
   else if(kind=="attack"&&length<.1)kind="run";
   if(kind is "attack" or "defuse"&&rig.Clips.TryGetValue(kind+"_intro",out var lead)){var turn=Math.Min(to,from+lead.Length);spans.Add(new(kind+"_intro",from,turn));from=turn;if(to<=from)continue;}
   if(spans.Count>0&&spans[^1].State==kind)spans[^1]=spans[^1] with{To=to};else spans.Add(new(kind,from,to));
  }
  return new([..spans],steps);
 }
 static void Sample(Rig rig,Plan plan,Span span,double t,Span<float> output)
 {
  var clip=rig.Clips[span.State];double s;if(span.State is "run" or SpikeCreature.Run){var x=Math.Clamp(t/Step,0,plan.Steps.Length-1.0001);var i=(int)Math.Max(0,x);var k=x-i;s=plan.Steps.Length<2?0:plan.Steps[i]*(1-k)+plan.Steps[i+1]*k;}else s=Math.Max(0,t-span.From);
  var loops=span.State is "run" or SpikeCreature.Run or "idle" or "defuse"||span.State=="attack"&&rig.Clips.ContainsKey("attack_intro");s=loops?s%clip.Length:Math.Min(s,clip.Length);
  var f=s/clip.Length*(clip.Frames-1);var a=Math.Clamp((int)f,0,clip.Frames-1);var b=Math.Min(clip.Frames-1,a+1);var w=(float)(f-a);var size=rig.Joints*12;var data=clip.Own??rig.Data;var p=data.AsSpan(clip.Start+a*size,size);var q=data.AsSpan(clip.Start+b*size,size);for(var i=0;i<size;i++)output[i]=p[i]+(q[i]-p[i])*w;
 }
 internal static float[] Matrices(Rig rig,Plan plan,double t)
 {
  var output=new float[rig.Joints*12];var i=Array.FindLastIndex(plan.Spans,s=>s.From<=t);if(i<0)i=0;Sample(rig,plan,plan.Spans[i],t,output);
  if(i>0&&t-plan.Spans[i].From<Blend){var before=new float[output.Length];Sample(rig,plan,plan.Spans[i-1],t,before);var w=(float)((t-plan.Spans[i].From)/Blend);w=w*w*(3-2*w);for(var k=0;k<output.Length;k++)output[k]=before[k]+(output[k]-before[k])*w;}
  if(rig.Lower>0)for(var k=11;k<output.Length;k+=12)output[k]-=(float)rig.Lower;
  return output;
 }
 // One creature's animations and plan, kept for the match; the recorded spike moves it where it carries, plants or defuses.
 static (Rig Rig,Plan Plan) Acts(string mesh,Rig rig,Func<double,Matrix3D> at,double life,int seed,string source)
 {
  var id=(mesh,seed,life,source);if(plans.TryGetValue(id,out var known))return known;if(plans.Count>64)plans.Clear();
  return plans[id]=SpikeCreature.With(mesh,rig,PlanFor(rig,s=>{var m=at(s);return new(m.OffsetX,m.OffsetY,m.OffsetZ);},life),seed,source,life);
 }
 static void Refresh(){var now=(SpikeData.LoadBundled(),SpikeLibrary.Load());if(ReferenceEquals(now.Item1,spike.Item1)&&ReferenceEquals(now.Item2,spike.Item2))return;spike=now;plans.Clear();posed.Clear();}
 // The finished matrices of a creature at an age; null without its animations.
 internal static float[]? JointsAt(string mesh,Func<double,Matrix3D> at,double age,double life,int seed,string source)
 {if(!Rigs.TryGetValue(mesh,out var rig))return null;lock(gate){Refresh();var (own,plan)=Acts(mesh,rig,at,life,seed,source);return Matrices(own,plan,Math.Clamp(age,0,life));}}
 internal static NativeVfx.MeshData Pose(NativeVfx.MeshData mesh,Func<double,Matrix3D> at,double age,double life,int seed,string source)
 {
  if(!Rigs.TryGetValue(mesh.Path,out var rig)||mesh.Sections.Any(s=>s.Joints is null||s.Weights is null))return mesh;
  lock(gate)
  {
   Refresh();var key=(mesh.Path,seed,age,source);foreach(var p in posed)if(p.Key==key)return p.Mesh;
   var (own,plan)=Acts(mesh.Path,rig,at,life,seed,source);
   var result=mesh with{Sections=[..mesh.Sections.Select(s=>Skin(s,Matrices(own,plan,Math.Clamp(age,0,life))))]};if(posed.Count>=8)posed.RemoveAt(0);posed.Add((key,result));return result;
  }
 }
 internal static NativeVfx.MeshSection Skin(NativeVfx.MeshSection s,float[] m)
 {
  var positions=new Point3D[s.Positions.Length];var normals=new Vector3D[positions.Length];
  for(var i=0;i<positions.Length;i++)
  {
   var p=s.Positions[i];var n=s.Normals[i];double x=0,y=0,z=0,nx=0,ny=0,nz=0;
   for(var k=0;k<4;k++)
   {
    double w=s.Weights![i*4+k];if(w<=0)continue;var o=s.Joints![i*4+k]*12;if(o+12>m.Length)continue;
    x+=w*(p.X*m[o]+p.Y*m[o+3]+p.Z*m[o+6]+m[o+9]);y+=w*(p.X*m[o+1]+p.Y*m[o+4]+p.Z*m[o+7]+m[o+10]);z+=w*(p.X*m[o+2]+p.Y*m[o+5]+p.Z*m[o+8]+m[o+11]);
    nx+=w*(n.X*m[o]+n.Y*m[o+3]+n.Z*m[o+6]);ny+=w*(n.X*m[o+1]+n.Y*m[o+4]+n.Z*m[o+7]);nz+=w*(n.X*m[o+2]+n.Y*m[o+5]+n.Z*m[o+8]);
   }
   positions[i]=new(x,y,z);var normal=new Vector3D(nx,ny,nz);if(normal.LengthSquared>1e-12)normal.Normalize();normals[i]=normal;
  }
  return s with{Positions=positions,Normals=normals};
 }
}
