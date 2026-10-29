using System.Text;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;
namespace ValorantMvm;
// Recovered asset poses, with phase reconstructed from a recorded firing event.
// No recorded replay bone transforms or game animation-state-machine claim.
public sealed class ViewmodelAnimation
{
 readonly Model3DGroup[] frames;readonly Model3DGroup idleBase;
 internal sealed record PartTopology(Point[] Uv,int[] Indices,GeometryModel3D Source);
 internal IReadOnlyList<PartTopology> Topology {get;}
 readonly long[] shotTimes;
 public long ShotTimeMs=>shotTimes[0];
 public double FramesPerSecond {get;}
 public int DurationMs {get;}
 public int FrameCount=>frames.Length;
 ViewmodelAnimation(Model3DGroup[] poses,Model3DGroup basePose,long[] shots,double fps,int duration,PartTopology[] topology){frames=poses;idleBase=basePose;shotTimes=shots;FramesPerSecond=fps;DurationMs=duration;Topology=topology;}
 long ActiveShot(long time){var found=-1L;foreach(var shot in shotTimes){if(shot>time)break;found=shot;}return found>=0&&time<found+DurationMs?found:-1;}
 public bool IsFiring(long time)=>ActiveShot(time)>=0;
 public int FrameIndex(long time){var shot=ActiveShot(time);return shot>=0?Math.Min(FrameCount-1,(int)Math.Floor((time-shot)*FramesPerSecond/1000)):0;}
 public string SequenceName(long time)=>IsFiring(time)?"CompactFire":"CompactIdleBaseFallback";
 public Model3DGroup Sample(long time)=>IsFiring(time)?frames[FrameIndex(time)]:idleBase;
 public static ViewmodelAnimation Load(string path,GltfScene scene,long shotTime)=>Load(path,scene,new long[]{shotTime});
 public static ViewmodelAnimation Load(string path,GltfScene scene,IReadOnlyList<long> shotTimes)
 {
  byte[] bytes;using(var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read)){if(file.Length<28||file.Length>16*1024*1024)throw new InvalidDataException("Animation data exceeds the supported size.");bytes=new byte[(int)file.Length];file.ReadExactly(bytes);}
  if(Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()!=ReplayClip.ExpectedAnimationSha256)throw new InvalidDataException("Recovered animation data changed. Restore this build's playback-data folder.");
  using var reader=new BinaryReader(new MemoryStream(bytes,false),Encoding.UTF8);
  if(Encoding.ASCII.GetString(reader.ReadBytes(8))!="MVMANIM2"||reader.ReadUInt32()!=22||reader.ReadUInt32()!=3)throw new InvalidDataException("Unsupported animation data schema.");
  var fps=reader.ReadSingle();var duration=reader.ReadUInt32();if(reader.ReadUInt32()!=1)throw new InvalidDataException("Unsupported idle-base pose count.");
  if(Math.Abs(fps-62.857143)>.0001||duration!=350||shotTimes.Count<1||shotTimes[0]!=50841||shotTimes.Count>16||shotTimes.Where((t,i)=>i>0&&t<=shotTimes[i-1]).Any()||scene.CameraRelativeModel.Children.Count!=3)throw new InvalidDataException("Unsupported paired firing sequence or source shots.");
  var poses=Enumerable.Range(0,23).Select(_=>new Model3DGroup()).ToArray();var expectedVertices=new[]{7509,4413,224};var expectedIndices=new[]{36468,15231,480};var topology=new PartTopology[3];
  for(var part=0;part<3;part++)
  {
   var count=reader.ReadUInt32();var indexCount=reader.ReadUInt32();if(count!=expectedVertices[part]||indexCount!=expectedIndices[part])throw new InvalidDataException("Animation topology changed.");
   var uv=new Point[(int)count];for(var i=0;i<uv.Length;i++){var u=reader.ReadSingle();var v=reader.ReadSingle();if(!float.IsFinite(u)||!float.IsFinite(v))throw new InvalidDataException("Invalid animation UV.");uv[i]=new(u,v);}
   var indices=new int[(int)indexCount];for(var i=0;i<indices.Length;i++){var index=reader.ReadUInt32();if(index>=count)throw new InvalidDataException("Animation triangle index is invalid.");indices[i]=(int)index;}
   var source=(GeometryModel3D)scene.CameraRelativeModel.Children[part];
   topology[part]=new PartTopology(uv,indices,source);
   for(var frame=0;frame<23;frame++)
   {
    var points=new Point3D[(int)count];for(var i=0;i<points.Length;i++){var x=reader.ReadSingle();var y=reader.ReadSingle();var z=reader.ReadSingle();if(!float.IsFinite(x)||!float.IsFinite(y)||!float.IsFinite(z)||Math.Max(Math.Abs(x),Math.Max(Math.Abs(y),Math.Abs(z)))>10)throw new InvalidDataException("Animation position exceeds supported bounds.");points[i]=new(x*100d,-z*100d,y*100d);}
    var mesh=new MeshGeometry3D();for(var i=0;i<indices.Length;i+=3)
    {
     var normal=Vector3D.CrossProduct(points[indices[i+1]]-points[indices[i]],points[indices[i+2]]-points[indices[i]]);if(normal.LengthSquared<1e-16)continue;normal.Normalize();
     for(var k=0;k<3;k++){var index=indices[i+k];mesh.TriangleIndices.Add(mesh.Positions.Count);mesh.Positions.Add(points[index]);mesh.Normals.Add(normal);mesh.TextureCoordinates.Add(uv[index]);}
    }
    mesh.Freeze();var model=new GeometryModel3D(mesh,source.Material){BackMaterial=source.BackMaterial};model.Freeze();poses[frame].Children.Add(model);
   }
  }
  if(reader.BaseStream.Position!=bytes.Length)throw new InvalidDataException("Unexpected trailing animation data.");foreach(var pose in poses)pose.Freeze();return new(poses[..22],poses[22],shotTimes.ToArray(),fps,(int)duration,topology);
 }
}
