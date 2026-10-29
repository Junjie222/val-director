using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;

namespace ValorantMvm;

// Source BasePistol S0 mesh and decoded asset poses. Replay movement selects a
// pose family; phase and material rendering remain approximations.
public sealed class BasePistolViewmodel
{
 const string ExpectedGeometrySha="c7429d43ab979277f5c97bf96b6487700f677c5bb22a47f520310dacf5c2f464";
 const string ExpectedDiffuseSha="9bff0922bb4347381e1c10fe5d77c1a6ce78707aa9df255c800e40600d709667";
 const string ExpectedObservationsSha="d7d7a785d1a3e75c611f7d77eaec776e7587c54e13ab754cba959d490c3faef7";
 const long PhaseAnchorMs=667211;
 sealed record Part(Point[] Uv,int[] Indices,Material Material);
 sealed record Sequence(string Name,int Count,double Fps,long Offset);
 readonly byte[] bytes;
 readonly Part[] parts;
 readonly Sequence[] sequences;
 readonly (long Time,bool Moving)[] movement;
 readonly (long Time,bool Held)[] crouch;
 readonly Dictionary<(int Sequence,int Frame),Model3DGroup> cache=new();
 readonly Queue<(int Sequence,int Frame)> cacheOrder=new();
 BasePistolViewmodel(byte[] data,Part[] meshes,Sequence[] clips,(long,bool)[] motion,(long,bool)[] held)
 {bytes=data;parts=meshes;sequences=clips;movement=motion;crouch=held;}
 static byte[] Verified(string path,string hash,int max)
 {
  using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
  if(stream.Length<32||stream.Length>max)throw new InvalidDataException("BasePistol asset outside validated size bounds.");
  var data=new byte[(int)stream.Length];stream.ReadExactly(data);
  if(Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant()!=hash)throw new InvalidDataException("BasePistol source asset changed.");
  return data;
 }
 static int Latest<T>(T[] rows,long time,Func<T,long> timeOf)
 {var lo=0;var hi=rows.Length;while(lo<hi){var mid=lo+(hi-lo)/2;if(timeOf(rows[mid])<=time)lo=mid+1;else hi=mid;}return lo-1;}
 public static BasePistolViewmodel Load(string directory,GltfScene scene)
 {
  var data=Verified(Path.Combine(directory,"basepistol-camera-poses.bin"),ExpectedGeometrySha,20*1024*1024);
  var diffuse=Verified(Path.Combine(directory,"basepistol-source-diffuse.png"),ExpectedDiffuseSha,8*1024*1024);
  var observed=Verified(Path.Combine(directory,"playback-observations.json"),ExpectedObservationsSha,2*1024*1024);
  using var imageStream=new MemoryStream(diffuse,false);
  var bitmap=new BitmapImage();bitmap.BeginInit();bitmap.CacheOption=BitmapCacheOption.OnLoad;bitmap.StreamSource=imageStream;bitmap.EndInit();bitmap.Freeze();
  var gunBrush=new ImageBrush(bitmap){TileMode=TileMode.Tile,Viewport=new Rect(0,0,1,1),ViewportUnits=BrushMappingMode.Absolute};gunBrush.Freeze();
  var gunMaterial=new DiffuseMaterial(gunBrush);gunMaterial.Freeze();
  var tritiumBrush=new SolidColorBrush(Color.FromRgb(117,205,198));tritiumBrush.Freeze();
  var tritiumMaterial=new EmissiveMaterial(tritiumBrush);tritiumMaterial.Freeze();
  if(scene.CameraRelativeModel.Children.Count!=3||scene.CameraRelativeModel.Children[0] is not GeometryModel3D arms||arms.Material is null)
   throw new InvalidDataException("Existing arm source material unavailable.");
  using var reader=new BinaryReader(new MemoryStream(data,false),Encoding.ASCII);
  if(Encoding.ASCII.GetString(reader.ReadBytes(8))!="MVMBP001"||reader.ReadUInt32()!=5||reader.ReadUInt32()!=3)
   throw new InvalidDataException("BasePistol pose schema mismatch.");
  var expectedVertices=new uint[]{7509,2937,126};var expectedIndices=new uint[]{36468,11166,336};
  var materials=new Material[]{arms.Material,gunMaterial,tritiumMaterial};var parts=new Part[3];
  for(var part=0;part<3;part++)
  {
   var count=reader.ReadUInt32();var indexCount=reader.ReadUInt32();
   if(count!=expectedVertices[part]||indexCount!=expectedIndices[part])throw new InvalidDataException("BasePistol mesh topology changed.");
   var uv=new Point[(int)count];for(var i=0;i<uv.Length;i++){var u=reader.ReadSingle();var v=reader.ReadSingle();if(!float.IsFinite(u)||!float.IsFinite(v))throw new InvalidDataException("BasePistol UV invalid.");uv[i]=new(u,v);}
   var indices=new int[(int)indexCount];for(var i=0;i<indices.Length;i++){var index=reader.ReadUInt32();if(index>=count)throw new InvalidDataException("BasePistol face invalid.");indices[i]=(int)index;}
   parts[part]=new(uv,indices,materials[part]);
  }
  var expected=new[]{("IdlePose",3),("WalkAdd",25),("RunAdd",19),("CrouchWalkAdd",25),("Fire",24)};
  var stride=checked(expectedVertices.Select(x=>(long)x).Sum()*12);var clips=new Sequence[5];
  for(var i=0;i<clips.Length;i++)
  {
   var count=reader.ReadUInt32();var fps=reader.ReadSingle();var width=reader.ReadByte();
   if(width<1||width>32)throw new InvalidDataException("BasePistol sequence name invalid.");
   var name=Encoding.ASCII.GetString(reader.ReadBytes(width));
   if(name!=expected[i].Item1||count!=expected[i].Item2||fps<1||fps>240)throw new InvalidDataException("BasePistol source sequence changed.");
   clips[i]=new(name,(int)count,fps,reader.BaseStream.Position);
   reader.BaseStream.Seek(checked(stride*count),SeekOrigin.Current);
  }
  if(reader.BaseStream.Position!=data.Length)throw new InvalidDataException("BasePistol pose binary tail invalid.");
  using var json=JsonDocument.Parse(observed);var root=json.RootElement;
  if(root.GetProperty("ReplaySha256").GetString()!=ReplayClip.ExpectedReplaySha256||root.GetProperty("ActorGuid").GetInt32()!=1510)throw new InvalidDataException("BasePistol observations mismatch.");
  var windows=root.GetProperty("SupportedSegments").EnumerateArray().ToArray();
  if(windows.Length!=16||windows[11].GetProperty("StartMs").GetInt64()!=667211||windows[13].GetProperty("EndMs").GetInt64()!=870500)
   throw new InvalidDataException("BasePistol replay windows changed.");
  var motion=root.GetProperty("MotionSamples").EnumerateArray().Select(x=>(Time:x.GetProperty("TimeMs").GetInt64(),Moving:x.GetProperty("MovingObserved").GetBoolean())).ToArray();
  var held=root.GetProperty("CrouchHeldEvents").EnumerateArray().Select(x=>(Time:x.GetProperty("TimeMs").GetInt64(),Held:x.GetProperty("Value").GetBoolean())).ToArray();
  if(motion.Length!=22420||held.Length!=194||motion[^1].Time!=1006827||held[^1].Time!=1006811||held[^1].Held||
     motion.Where((x,i)=>i>0&&x.Time<=motion[i-1].Time).Any()||held.Where((x,i)=>i>0&&x.Time<=held[i-1].Time).Any())
   throw new InvalidDataException("BasePistol observation samples changed.");
  return new BasePistolViewmodel(data,parts,clips,motion,held);
 }
 int Select(long time)
 {
  if(time is <667211 or >870500||time is >695527 and <859826)throw new InvalidDataException("BasePistol seek outside source-gated windows.");
  var index=Latest(movement,time,x=>x.Time);if(index<0)throw new InvalidDataException("BasePistol motion baseline missing.");
  var crouchIndex=Latest(crouch,time,x=>x.Time);if(crouchIndex<0)throw new InvalidDataException("BasePistol crouch baseline missing.");
  return movement[index].Moving?(crouch[crouchIndex].Held?3:1):0;
 }
 public string SequenceName(long time)=>"BasePistol"+sequences[Select(time)].Name+"Inferred";
 public int FrameIndex(long time)
 {var s=sequences[Select(time)];var frame=(long)Math.Floor((time-PhaseAnchorMs)*s.Fps/1000);return (int)((frame%s.Count+s.Count)%s.Count);}
 public Model3DGroup Sample(long time)=>Build(Select(time),FrameIndex(time));
 internal Model3DGroup SampleSourceSequence(string name,int frame)
 {var index=Array.FindIndex(sequences,x=>x.Name==name);if(index<0||frame<0||frame>=sequences[index].Count)throw new ArgumentOutOfRangeException(nameof(frame));return Build(index,frame);}
 Model3DGroup Build(int sequence,int frame)
 {
  var key=(sequence,frame);if(cache.TryGetValue(key,out var cached))return cached;
  var group=new Model3DGroup();var stride=parts.Sum(x=>x.Uv.Length*12L);
  using var reader=new BinaryReader(new MemoryStream(bytes,false));reader.BaseStream.Position=checked(sequences[sequence].Offset+frame*stride);
  foreach(var part in parts)
  {
   var points=new Point3D[part.Uv.Length];for(var i=0;i<points.Length;i++)
   {
    var x=reader.ReadSingle();var y=reader.ReadSingle();var z=reader.ReadSingle();
    if(!float.IsFinite(x)||!float.IsFinite(y)||!float.IsFinite(z)||Math.Max(Math.Abs(x),Math.Max(Math.Abs(y),Math.Abs(z)))>10)throw new InvalidDataException("BasePistol vertex outside bound.");
    points[i]=new(x*100d,-z*100d,y*100d);
   }
   var mesh=new MeshGeometry3D();var indices=part.Indices;
   for(var i=0;i<indices.Length;i+=3)
   {
    var normal=Vector3D.CrossProduct(points[indices[i+1]]-points[indices[i]],points[indices[i+2]]-points[indices[i]]);
    if(normal.LengthSquared<1e-16)continue;normal.Normalize();
    for(var j=0;j<3;j++){var k=indices[i+j];mesh.TriangleIndices.Add(mesh.Positions.Count);mesh.Positions.Add(points[k]);mesh.Normals.Add(normal);mesh.TextureCoordinates.Add(part.Uv[k]);}
   }
   mesh.Freeze();var model=new GeometryModel3D(mesh,part.Material);model.Freeze();group.Children.Add(model);
  }
  group.Freeze();cache[key]=group;cacheOrder.Enqueue(key);if(cacheOrder.Count>8)cache.Remove(cacheOrder.Dequeue());return group;
 }
}
