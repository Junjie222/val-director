using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;

namespace ValorantMvm;

// Source AK S0 mesh and decoded asset poses. Replay movement selects a
// pose family; phase and material rendering remain approximations.
public sealed class AkViewmodel
{
 const string ExpectedGeometrySha="a7f2f9617a12ffb8cf15425befe848fa7534e95e90c8fcb153c594ddf1c65e97";
 const string ExpectedDiffuseSha="02c3465d7c5fa5153ab849c697c08cbda28f6dc20244b37996d0b46e70d8407d";
 const string ExpectedReflexDiffuseSha="7ffcdba85e1b58b2661aa659e290acfd208d9c8a88a06c10b88bf0e6ab087172";
 const string ExpectedObservationsSha="d7d7a785d1a3e75c611f7d77eaec776e7587c54e13ab754cba959d490c3faef7";
 const long PhaseAnchorMs=458759;
 sealed record Part(Point[] Uv,int[] Indices,Material Material);
 sealed record Sequence(string Name,int Count,double Fps,long Offset);
 readonly byte[] bytes;
 readonly Part[] parts;
 readonly Sequence[] sequences;
 readonly (long Time,bool Moving)[] movement;
 readonly (long Time,bool Held)[] crouch;
 readonly long[] shots;
 readonly Dictionary<(int Sequence,int Frame),Model3DGroup> cache=new();
 readonly Queue<(int Sequence,int Frame)> cacheOrder=new();
 AkViewmodel(byte[] data,Part[] meshes,Sequence[] clips,(long,bool)[] motion,(long,bool)[] held,long[] sourceShots)
 {bytes=data;parts=meshes;sequences=clips;movement=motion;crouch=held;shots=sourceShots;}
 static byte[] Verified(string path,string hash,int max)
 {
  using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
  if(stream.Length<32||stream.Length>max)throw new InvalidDataException("AK asset outside validated size bounds.");
  var data=new byte[(int)stream.Length];stream.ReadExactly(data);
  if(Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant()!=hash)throw new InvalidDataException("AK source asset changed.");
  return data;
 }
 static int Latest<T>(T[] rows,long time,Func<T,long> timeOf)
 {var lo=0;var hi=rows.Length;while(lo<hi){var mid=lo+(hi-lo)/2;if(timeOf(rows[mid])<=time)lo=mid+1;else hi=mid;}return lo-1;}
 public static AkViewmodel Load(string directory,GltfScene scene,IReadOnlyList<long> shotTimes)
 {
  var data=Verified(Path.Combine(directory,"ak-camera-poses.bin"),ExpectedGeometrySha,20*1024*1024);
  var diffuse=Verified(Path.Combine(directory,"ak-source-diffuse.png"),ExpectedDiffuseSha,8*1024*1024);
  var reflexDiffuse=Verified(Path.Combine(directory,"ak-reflex-diffuse.png"),ExpectedReflexDiffuseSha,8*1024*1024);
  var observed=Verified(Path.Combine(directory,"playback-observations.json"),ExpectedObservationsSha,2*1024*1024);
  using var imageStream=new MemoryStream(diffuse,false);
  var bitmap=new BitmapImage();bitmap.BeginInit();bitmap.CacheOption=BitmapCacheOption.OnLoad;bitmap.StreamSource=imageStream;bitmap.EndInit();bitmap.Freeze();
  var gunBrush=new ImageBrush(bitmap){TileMode=TileMode.Tile,Viewport=new Rect(0,0,1,1),ViewportUnits=BrushMappingMode.Absolute};gunBrush.Freeze();
  var gunMaterial=new DiffuseMaterial(gunBrush);gunMaterial.Freeze();
  using var reflexImageStream=new MemoryStream(reflexDiffuse,false);
  var reflexBitmap=new BitmapImage();reflexBitmap.BeginInit();reflexBitmap.CacheOption=BitmapCacheOption.OnLoad;reflexBitmap.StreamSource=reflexImageStream;reflexBitmap.EndInit();reflexBitmap.Freeze();
  var reflexBrush=new ImageBrush(reflexBitmap){TileMode=TileMode.Tile,Viewport=new Rect(0,0,1,1),ViewportUnits=BrushMappingMode.Absolute};reflexBrush.Freeze();
  var reflexMaterial=new DiffuseMaterial(reflexBrush);reflexMaterial.Freeze();
  var tritiumMaterial=new DiffuseMaterial(new SolidColorBrush(Color.FromRgb(255,102,0)));tritiumMaterial.Freeze();
  if(scene.CameraRelativeModel.Children.Count!=3||scene.CameraRelativeModel.Children[0] is not GeometryModel3D arms||arms.Material is null)
   throw new InvalidDataException("Existing arm source material unavailable.");
  using var reader=new BinaryReader(new MemoryStream(data,false),Encoding.ASCII);
  if(Encoding.ASCII.GetString(reader.ReadBytes(8))!="MVMAK001"||reader.ReadUInt32()!=5||reader.ReadUInt32()!=4)
   throw new InvalidDataException("AK pose schema mismatch.");
  var expectedVertices=new uint[]{7509,6326,85,687};var expectedIndices=new uint[]{36468,23451,216,1893};
  var materials=new Material[]{arms.Material,gunMaterial,tritiumMaterial,reflexMaterial};var parts=new Part[4];
  for(var part=0;part<parts.Length;part++)
  {
   var count=reader.ReadUInt32();var indexCount=reader.ReadUInt32();
   if(count!=expectedVertices[part]||indexCount!=expectedIndices[part])throw new InvalidDataException("AK mesh topology changed.");
   var uv=new Point[(int)count];for(var i=0;i<uv.Length;i++){var u=reader.ReadSingle();var v=reader.ReadSingle();if(!float.IsFinite(u)||!float.IsFinite(v))throw new InvalidDataException("AK UV invalid.");uv[i]=new(u,v);}
   var indices=new int[(int)indexCount];for(var i=0;i<indices.Length;i++){var index=reader.ReadUInt32();if(index>=count)throw new InvalidDataException("AK face invalid.");indices[i]=(int)index;}
   parts[part]=new(uv,indices,materials[part]);
  }
  var expected=new[]{("IdlePose",2),("WalkAdd",28),("RunAdd",19),("Fire",16)};
  var stride=checked(expectedVertices.Select(x=>(long)x).Sum()*12);var clips=new Sequence[4];
  for(var i=0;i<clips.Length;i++)
  {
   var count=reader.ReadUInt32();var fps=reader.ReadSingle();var width=reader.ReadByte();
   if(width<1||width>32)throw new InvalidDataException("AK sequence name invalid.");
   var name=Encoding.ASCII.GetString(reader.ReadBytes(width));
   if(name!=expected[i].Item1||count!=expected[i].Item2||fps<1||fps>240)throw new InvalidDataException("AK source sequence changed.");
   clips[i]=new(name,(int)count,fps,reader.BaseStream.Position);
   reader.BaseStream.Seek(checked(stride*count),SeekOrigin.Current);
  }
  if(reader.BaseStream.Position!=data.Length)throw new InvalidDataException("AK pose binary tail invalid.");
  using var json=JsonDocument.Parse(observed);var root=json.RootElement;
  if(root.GetProperty("ReplaySha256").GetString()!=ReplayClip.ExpectedReplaySha256||root.GetProperty("ActorGuid").GetInt32()!=1510)throw new InvalidDataException("AK observations mismatch.");
  var windows=root.GetProperty("SupportedSegments").EnumerateArray().ToArray();
  if(windows.Length!=16||windows[4].GetProperty("StartMs").GetInt64()!=458759||windows[7].GetProperty("EndMs").GetInt64()!=530097||windows[12].GetProperty("StartMs").GetInt64()!=800139||windows[15].GetProperty("EndMs").GetInt64()!=1006827)
   throw new InvalidDataException("AK replay windows changed.");
  var motion=root.GetProperty("MotionSamples").EnumerateArray().Select(x=>(Time:x.GetProperty("TimeMs").GetInt64(),Moving:x.GetProperty("MovingObserved").GetBoolean())).ToArray();
  var held=root.GetProperty("CrouchHeldEvents").EnumerateArray().Select(x=>(Time:x.GetProperty("TimeMs").GetInt64(),Held:x.GetProperty("Value").GetBoolean())).ToArray();
  if(motion.Length!=22420||held.Length!=194||motion[^1].Time!=1006827||held[^1].Time!=1006811||held[^1].Held||
     motion.Where((x,i)=>i>0&&x.Time<=motion[i-1].Time).Any()||held.Where((x,i)=>i>0&&x.Time<=held[i-1].Time).Any())
   throw new InvalidDataException("AK observation samples changed.");
  var expectedShots=new long[]{462783,462885,521194,521538,525060,525303,528265,1005306,1005603,1005705};
  if(!shotTimes.SequenceEqual(expectedShots))throw new InvalidDataException("AK source shot times changed.");
  return new AkViewmodel(data,parts,clips,motion,held,expectedShots);
 }
 static readonly ReplaySegment[] AkWindows=[new(458759,470228),new(474136,485011),new(495074,504001),new(519311,530097),new(800139,807166),new(980914,992313),new(1000134,1006827)];
 long ActiveShot(long time)
 {long found=-1;foreach(var shot in shots){if(shot>time)break;found=shot;}return found>=0&&time<found+317?found:-1;}
 public bool IsFiring(long time)=>AkWindows.Any(w=>w.StartMs<=time&&time<=w.EndMs)&&ActiveShot(time)>=0;
 int Select(long time)
 {
  if(!AkWindows.Any(w=>w.StartMs<=time&&time<=w.EndMs))throw new InvalidDataException("AK seek outside source-gated windows.");
  if(ActiveShot(time)>=0)return 3;
  var index=Latest(movement,time,x=>x.Time);if(index<0)throw new InvalidDataException("AK motion baseline missing.");
  return movement[index].Moving?1:0;
 }
 public string SequenceName(long time)=>"AK"+sequences[Select(time)].Name+"Inferred";
 public int FrameIndex(long time)
 {var selected=Select(time);var s=sequences[selected];var anchor=selected==3?ActiveShot(time):PhaseAnchorMs;
  var frame=(long)Math.Floor((time-anchor)*s.Fps/1000);return selected==3?Math.Min(s.Count-1,(int)frame):(int)((frame%s.Count+s.Count)%s.Count);}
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
    if(!float.IsFinite(x)||!float.IsFinite(y)||!float.IsFinite(z)||Math.Max(Math.Abs(x),Math.Max(Math.Abs(y),Math.Abs(z)))>10)throw new InvalidDataException("AK vertex outside bound.");
    points[i]=new(x*100d,-z*100d,y*100d);
   }
   // The S0 reflex optic and its tritium dot only show while aiming in game; the replay carries no ADS state, so they are
   // hidden unless MVM_AK_SHOW_OPTIC=1 (vertices are still read to keep the frame stream aligned).
   if(!ReferenceEquals(part,parts[0])&&!ReferenceEquals(part,parts[1])&&Environment.GetEnvironmentVariable("MVM_AK_SHOW_OPTIC")!="1")continue;
   var mesh=SmoothNormals.Build(points,part.Indices,part.Uv);
   mesh.Freeze();var model=new GeometryModel3D(mesh,part.Material);model.Freeze();group.Children.Add(model);
  }
  group.Freeze();cache[key]=group;cacheOrder.Enqueue(key);if(cacheOrder.Count>8)cache.Remove(cacheOrder.Dequeue());return group;
 }
}
