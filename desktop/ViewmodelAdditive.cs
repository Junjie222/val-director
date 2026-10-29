using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Sparse observed movement/held-input selection; asset phase is a fixed-clock estimate.
// Decoded asset poses are full-weight Compact IdlePose reference compositions, not
// recorded replay bone motion or proof of native animation-state-machine weights.
public sealed class ViewmodelAdditive
{
 const string ExpectedGeometrySha="e0cc5e107625a31eaad12e64e2d75ac454b06f49578ad614fafe576f7b286b5a";
 const string ExpectedObservationsSha="d7d7a785d1a3e75c611f7d77eaec776e7587c54e13ab754cba959d490c3faef7";
 const long PhaseAnchorMs=48005;
 readonly byte[] bytes;
 readonly ViewmodelAnimation.PartTopology[] topology;
 readonly Sequence[] sequences;
 readonly (long Time,bool Moving)[] motion;
 readonly (long Time,bool Held)[] crouch;
 readonly ReplaySegment[] windows;
 readonly Dictionary<(int Sequence,int Frame),Model3DGroup> models=new();
 readonly Queue<(int Sequence,int Frame)> cacheOrder=new();
 sealed record Sequence(string Asset,int Count,double Fps,long Offset);
 ViewmodelAdditive(byte[] data,ViewmodelAnimation.PartTopology[] parts,Sequence[] clips,(long Time,bool Moving)[] movement,(long Time,bool Held)[] held,ReplaySegment[] supported)
 {bytes=data;topology=parts;sequences=clips;motion=movement;crouch=held;windows=supported;}
 static byte[] Verified(string path,string expected,int max)
 {
  using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
  if(stream.Length<32||stream.Length>max)throw new InvalidDataException("Additive playback data outside bounds.");
  var data=new byte[(int)stream.Length];stream.ReadExactly(data);
  if(!Convert.ToHexString(SHA256.HashData(data)).Equals(expected,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Additive playback data hash changed.");
  return data;
 }
 public static ViewmodelAdditive Load(string directory,ViewmodelAnimation firing)
 {
  var data=Verified(Path.Combine(directory,"additive-asset-poses.bin"),ExpectedGeometrySha,48*1024*1024);
  var observations=Verified(Path.Combine(directory,"playback-observations.json"),ExpectedObservationsSha,2*1024*1024);
  var parts=firing.Topology.ToArray();if(parts.Length!=3)throw new InvalidDataException("Unsupported additive mesh topology.");
  using var reader=new BinaryReader(new MemoryStream(data,false),Encoding.ASCII);
  if(Encoding.ASCII.GetString(reader.ReadBytes(8))!="MVMADD1\0"||reader.ReadUInt32()!=3||reader.ReadUInt32()!=3)throw new InvalidDataException("Unsupported additive geometry schema.");
  var count=Enumerable.Range(0,3).Select(_=>reader.ReadUInt32()).ToArray();
  if(!count.SequenceEqual(new uint[]{7509,4413,224})||!count.Select((value,i)=>value==(uint)(parts[i].Uv.Length)).All(x=>x))throw new InvalidDataException("Additive mesh vertex count mismatch.");
  var expected=new[]{("FP_Core_Compact_S0_IdleAdd",165,60.365852),
                     ("FP_Core_Luger_S0_WalkAdd",25,31.25),
                     ("FP_Core_Luger_S0_CrouchWalkAdd",25,31.25)};
  var stride=checked(count.Select(x=>(long)x).Sum()*12);var clips=new Sequence[3];
  for(var i=0;i<3;i++)
  {
   var width=reader.ReadUInt16();if(width<1||width>100)throw new InvalidDataException("Invalid additive sequence name length.");
   var name=Encoding.ASCII.GetString(reader.ReadBytes(width));var frames=reader.ReadUInt32();var fps=reader.ReadSingle();
   if(name!=expected[i].Item1||frames!=expected[i].Item2||Math.Abs(fps-expected[i].Item3)>.0001)throw new InvalidDataException("Additive sequence metadata mismatch.");
   clips[i]=new(name,(int)frames,fps,reader.BaseStream.Position);
   reader.BaseStream.Seek(checked(stride*frames),SeekOrigin.Current);
  }
  if(reader.BaseStream.Position!=data.Length)throw new InvalidDataException("Unexpected additive geometry tail.");
  using var json=JsonDocument.Parse(observations);var root=json.RootElement;
  if(root.GetProperty("SchemaVersion").GetInt32()!=1||root.GetProperty("ReplaySha256").GetString()!=ReplayClip.ExpectedReplaySha256||root.GetProperty("ActorGuid").GetInt32()!=1510)throw new InvalidDataException("Observation replay identity mismatch.");
  var windows=root.GetProperty("SupportedSegments").EnumerateArray().Select(row=>new ReplaySegment(row.GetProperty("StartMs").GetInt64(),row.GetProperty("EndMs").GetInt64())).ToArray();
  if(windows.Length<2||windows.Length>24||windows[0]!=new ReplaySegment(46927,54701)||windows.Where((window,i)=>window.EndMs<window.StartMs||(i>0&&window.StartMs<=windows[i-1].EndMs)).Any())throw new InvalidDataException("Observed Compact windows changed.");
  var movement=root.GetProperty("MotionSamples").EnumerateArray().Select(row=>(Time:row.GetProperty("TimeMs").GetInt64(),Moving:row.GetProperty("MovingObserved").GetBoolean())).ToArray();
  if(movement.Length!=22420||movement[0].Time!=windows[0].StartMs||movement[^1].Time!=windows[^1].EndMs||movement.Where((row,i)=>i>0&&row.Time<=movement[i-1].Time).Any()||movement.Any(row=>!windows.Any(window=>row.Time>=window.StartMs&&row.Time<=window.EndMs)))throw new InvalidDataException("Observed movement coverage changed.");
  var held=root.GetProperty("CrouchHeldEvents").EnumerateArray().Select(row=>(Time:row.GetProperty("TimeMs").GetInt64(),Held:row.GetProperty("Value").GetBoolean())).ToArray();
  if(held.Length!=194||held[0]!=(46919L,true)||held[^1]!=(1006811L,false)||held.Where((row,i)=>i>0&&row.Time<=held[i-1].Time).Any())throw new InvalidDataException("Observed crouch-held transitions changed.");
  return new ViewmodelAdditive(data,parts,clips,movement,held,windows);
 }
 static int Latest<T>(T[] rows,long time,Func<T,long> timeOf)
 {var low=0;var high=rows.Length;while(low<high){var mid=low+(high-low)/2;if(timeOf(rows[mid])<=time)low=mid+1;else high=mid;}return low-1;}
 int Select(long time)
 {
  if(!windows.Any(window=>time>=window.StartMs&&time<=window.EndMs))throw new InvalidDataException("Additive seek is outside supported Compact windows.");
  var moving=motion[Latest(motion,time,row=>row.Time)].Moving;
  var held=crouch[Latest(crouch,time,row=>row.Time)].Held;
  return moving?(held?2:1):0;
 }
 public bool CrouchHeld(long time)=>crouch[Latest(crouch,time,row=>row.Time)].Held;
 public bool MovingObserved(long time)=>motion[Latest(motion,time,row=>row.Time)].Moving;
 public string SequenceName(long time)=>Select(time) switch{0=>"CompactIdleAddInferred",1=>"CompactWalkAddInferred",_=>"CompactCrouchWalkAddInferred"};
 public int FrameIndex(long time)
 {var clip=sequences[Select(time)];var index=(long)Math.Floor((time-PhaseAnchorMs)*clip.Fps/1000);return (int)((index%clip.Count+clip.Count)%clip.Count);}
 public Model3DGroup Sample(long time)
 {
  var sequence=Select(time);var frame=FrameIndex(time);var key=(sequence,frame);
  if(models.TryGetValue(key,out var cached))return cached;
  var group=new Model3DGroup();var stride=topology.Sum(part=>part.Uv.Length*12L);
  using var reader=new BinaryReader(new MemoryStream(bytes,false));reader.BaseStream.Position=checked(sequences[sequence].Offset+frame*stride);
  foreach(var part in topology)
  {
   var points=new Point3D[part.Uv.Length];
   for(var i=0;i<points.Length;i++)
   {
    var x=reader.ReadSingle();var y=reader.ReadSingle();var z=reader.ReadSingle();
    if(!float.IsFinite(x)||!float.IsFinite(y)||!float.IsFinite(z)||Math.Max(Math.Abs(x),Math.Max(Math.Abs(y),Math.Abs(z)))>10)throw new InvalidDataException("Additive vertex outside supported bounds.");
    points[i]=new(x*100d,-z*100d,y*100d);
   }
   var mesh=new MeshGeometry3D();var indices=part.Indices;
   for(var i=0;i<indices.Length;i+=3)
   {
    var normal=Vector3D.CrossProduct(points[indices[i+1]]-points[indices[i]],points[indices[i+2]]-points[indices[i]]);
    if(normal.LengthSquared<1e-16)continue;normal.Normalize();
    for(var k=0;k<3;k++){var index=indices[i+k];mesh.TriangleIndices.Add(mesh.Positions.Count);mesh.Positions.Add(points[index]);mesh.Normals.Add(normal);mesh.TextureCoordinates.Add(part.Uv[index]);}
   }
   mesh.Freeze();var model=new GeometryModel3D(mesh,part.Source.Material){BackMaterial=part.Source.BackMaterial};model.Freeze();group.Children.Add(model);
  }
  group.Freeze();models[key]=group;cacheOrder.Enqueue(key);
  if(cacheOrder.Count>8)models.Remove(cacheOrder.Dequeue());
  return group;
 }
}
