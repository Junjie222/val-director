using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Authored asset poses with replay-anchored, explicitly inferred time maps.
// Oni2/Rogue source geometry is used in recovered effect windows; other Compact states retain a disclosed fallback.
public sealed class ReconstructionAnimation
{
 public const string ExpectedPoseSha256="e07457ea7e3b04f9112f848bfc5573526e5232a817460c5e1e1867dc64d2943f";
 const string ExpectedOni2DiffuseSha="56bffcc68d67232a8bcb8064d712148492f3cdfc609595c98486eaffb9b05ca7";
 const string ExpectedRogueDiffuseSha="5aa1158f25a134c3d99a587e3c19aa9e6b950dc69f364be72c1e227bcb3bea13";
 const string ExpectedDecalDiffuseSha="de95f69cfddeb7dea71ce051da3175e3e74fb6430e59e1b674c1cfc82db2fe6c";
 readonly byte[] data;
 readonly Sequence[] sequences;
 readonly System.Windows.Media.Media3D.Material[] materials;
 readonly Dictionary<(int,int,long),Model3DGroup> cached=new();
 readonly Queue<(int,int,long)> order=new();
 sealed record Part(int Id,Point[] Uv,int[] Indices,long FrameOffset,int Vertices);
 sealed record Sequence(string Name,int Frames,float Fps,Part[] Parts);
 ReconstructionAnimation(byte[] bytes,Sequence[] clips,System.Windows.Media.Media3D.Material[] sources){data=bytes;sequences=clips;materials=sources;}
 internal bool IsOniDiffuse(System.Windows.Media.Media3D.Material material)=>ReferenceEquals(materials[1],material);

 static byte[] Verified(string path,string hash,int maximum)
 {
  using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
  if(input.Length<32||input.Length>maximum)throw new InvalidDataException("Reconstruction source data outside bounds.");
  var bytes=new byte[(int)input.Length];input.ReadExactly(bytes);
  if(!Convert.ToHexString(SHA256.HashData(bytes)).Equals(hash,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Reconstruction asset data changed.");
  return bytes;
 }

 public static ReconstructionAnimation Load(string directory,GltfScene scene)
 {
  var bytes=Verified(Path.Combine(directory,"reconstruction-cosmetic-poses.bin"),ExpectedPoseSha256,60*1024*1024);
  static System.Windows.Media.Media3D.Material Diffuse(string path,string sha,int width,int height)
  {
   var encoded=Verified(path,sha,8*1024*1024);
   using var stream=new MemoryStream(encoded,false);
   var decoder=BitmapDecoder.Create(stream,BitmapCreateOptions.None,BitmapCacheOption.OnLoad);
   if(decoder.Frames.Count!=1||decoder.Frames[0].PixelWidth!=width||decoder.Frames[0].PixelHeight!=height)throw new InvalidDataException("Recovered cosmetic diffuse changed.");
   var converted=new FormatConvertedBitmap(decoder.Frames[0],PixelFormats.Bgra32,null,0);
   var stride=converted.PixelWidth*4;var pixels=new byte[stride*converted.PixelHeight];converted.CopyPixels(pixels,stride,0);
   var bitmap=BitmapSource.Create(width,height,96,96,PixelFormats.Bgra32,null,pixels,stride);bitmap.Freeze();
   var brush=new ImageBrush(bitmap){TileMode=TileMode.Tile,Viewport=new Rect(0,0,1,1),ViewportUnits=BrushMappingMode.RelativeToBoundingBox};brush.Freeze();
   var material=new DiffuseMaterial(brush);material.Freeze();return material;
  }
  static System.Windows.Media.Media3D.Material Solid(Color color,bool emissive=false)
  {
   var brush=new SolidColorBrush(color);brush.Freeze();System.Windows.Media.Media3D.Material material=emissive?new EmissiveMaterial(brush):new DiffuseMaterial(brush);material.Freeze();return material;
  }
  if(scene.CameraRelativeModel.Children.Count!=3)throw new InvalidDataException("Compact source topology changed.");
  var material=new System.Windows.Media.Media3D.Material[6];
  material[0]=((GeometryModel3D)scene.CameraRelativeModel.Children[0]).Material;
  material[1]=Diffuse(Path.Combine(directory,"oni2-v3-diffuse.png"),ExpectedOni2DiffuseSha,2048,2048);
  material[2]=Solid(Color.FromRgb(220,225,255),true);
  material[3]=Diffuse(Path.Combine(directory,"rogue-standard-diffuse.png"),ExpectedRogueDiffuseSha,2048,2048);
  material[4]=Diffuse(Path.Combine(directory,"rogue-decals-diffuse.png"),ExpectedDecalDiffuseSha,512,512);
  material[5]=Solid(Color.FromArgb(170,55,65,85));
  using var reader=new BinaryReader(new MemoryStream(bytes,false),Encoding.ASCII);
  if(Encoding.ASCII.GetString(reader.ReadBytes(8))!="MVMRECO1"||reader.ReadUInt32()!=1||reader.ReadUInt32()!=2)throw new InvalidDataException("Reconstruction pose format changed.");
  var clips=new Sequence[2];
  for(var s=0;s<2;s++)
  {
   var width=reader.ReadByte();if(width<1||width>32)throw new InvalidDataException("Invalid asset sequence name.");
   var name=Encoding.ASCII.GetString(reader.ReadBytes(width));var frames=(int)reader.ReadUInt32();var fps=reader.ReadSingle();var count=(int)reader.ReadUInt32();
   if(name!=(s==0?"Oni2Equip":"RogueReload")||frames!=(s==0?108:153)||count!=(s==0?3:5)||fps<30||fps>90)throw new InvalidDataException("Authored pose sequence metadata changed.");
   var parts=new Part[count];
   for(var part=0;part<count;part++)
   {
    var id=(int)reader.ReadUInt32();var vertices=(int)reader.ReadUInt32();var indices=(int)reader.ReadUInt32();
    var expectedId=(s==0?new[]{0,1,2}:new[]{0,3,4,5,4})[part];
    var expectedVertices=(s==0?new[]{7509,10568,122}:new[]{7509,8870,16,48,4})[part];
    if(id!=expectedId||vertices!=expectedVertices||indices<3||indices>100000||indices%3!=0)throw new InvalidDataException("Reconstruction mesh topology changed.");
    var uv=new Point[vertices];for(var i=0;i<vertices;i++){var u=reader.ReadSingle();var v=reader.ReadSingle();if(!float.IsFinite(u)||!float.IsFinite(v))throw new InvalidDataException("Invalid reconstruction UV.");uv[i]=new(u,v);}
    var triangles=new int[indices];for(var i=0;i<indices;i++){var index=reader.ReadUInt32();if(index>=vertices)throw new InvalidDataException("Invalid reconstruction triangle index.");triangles[i]=(int)index;}
    var offset=reader.BaseStream.Position;reader.BaseStream.Seek(checked((long)frames*vertices*12),SeekOrigin.Current);
    if(reader.BaseStream.Position>bytes.Length)throw new InvalidDataException("Reconstruction frames truncated.");
    parts[part]=new(id,uv,triangles,offset,vertices);
   }
   clips[s]=new(name,frames,fps,parts);
  }
  if(reader.BaseStream.Position!=bytes.Length)throw new InvalidDataException("Unexpected reconstruction pose data.");
  return new(bytes,clips,material);
 }

 // Continuous position within source frames. The replay supplies effect boundaries,
 // but not montage play rate or bone poses; this phase is deliberately inferred.
 public double FramePhase(ReplayFrame frame)
 {
  var selected=ReconstructionRules.ForRule(frame.AnimationRule);
  if(selected is null)return 0;
  if(frame.AnimationRule=="oni2_idle_hold")return sequences[0].Frames-1;
  var count=frame.AnimationRule=="rogue_reload_rescaled"?sequences[1].Frames:sequences[0].Frames;
  if(frame.TimeMs<selected.StartMs||frame.TimeMs>selected.EndMs)throw new InvalidDataException("Pose time is outside its observed effect window.");
  return (frame.TimeMs-selected.StartMs)*(count-1d)/(selected.EndMs-selected.StartMs);
 }
 public int FrameIndex(ReplayFrame frame)=>Math.Min(frame.AnimationRule=="rogue_reload_rescaled"?sequences[1].Frames-1:sequences[0].Frames-1,(int)Math.Floor(FramePhase(frame)));
 public string SequenceName(ReplayFrame frame)=>frame.AnimationRule switch
 {
  "oni2_equip_rescaled"=>"Oni2Equip / APPROXIMATE PHASE",
  "oni2_idle_hold"=>"Oni2Equip final pose hold / APPROXIMATE",
  "rogue_reload_rescaled"=>"RogueLv3-linked CompactReload / APPROXIMATE PHASE",
  "compact_reequip_fallback"=>"Compact base pull-up / VERY LOW CONFIDENCE",
  "compact_recovery_fallback"=>"Compact base hold / VERY LOW CONFIDENCE",
  _=>"Compact source additive / INFERRED PHASE"
 };
 public Model3DGroup Sample(ReplayFrame frame,ViewmodelAnimation firing,ViewmodelAdditive additive)
 {
  if(!frame.Reconstructed)throw new InvalidDataException("Reconstruction pose requires the opt-in preview mode.");
  if(frame.AnimationRule is "oni2_equip_rescaled" or "oni2_idle_hold")return Pose(0,FramePhase(frame));
  if(frame.AnimationRule=="rogue_reload_rescaled")return Pose(1,FramePhase(frame));
  if(frame.AnimationRule=="compact_reequip_fallback")
  {
   var span=58026d-57272d;var progress=Math.Clamp((frame.TimeMs-57272d)/span,0,1);
   var group=new Model3DGroup{Transform=new TranslateTransform3D(0,0,-30*(1-progress))};
   group.Children.Add(firing.Sample(frame.TimeMs));group.Freeze();return group;
  }
  if(frame.AnimationRule=="compact_recovery_fallback")return firing.Sample(frame.TimeMs);
  // Recorded movement continues for seven milliseconds after the supported
  // Compact additive window and before the observed Oni2 equip begins.
  // Hold the last source pose; do not sample an unsupported additive time.
  if(frame.AnimationRule=="compact_source_inferred"&&frame.TimeMs is >=54702 and <=54708)return additive.Sample(54701);
  return firing.IsFiring(frame.TimeMs)?firing.Sample(frame.TimeMs):additive.Sample(frame.TimeMs);
 }
 Model3DGroup Pose(int index,double phase)
 {
  var sequence=sequences[index];var frame=(int)Math.Floor(phase);if(frame<0||frame>=sequence.Frames)throw new InvalidDataException("Source pose phase outside recovered frames.");
  var blend=frame==sequence.Frames-1?0d:phase-frame;
  var key=(index,frame,BitConverter.DoubleToInt64Bits(blend));if(cached.TryGetValue(key,out var result))return result;
  var group=new Model3DGroup();
  // The source-derived Oni2 candidate includes near-camera vertices that crop
  // the sword during this inferred equip phase. Move the complete pose forward
  // together for preview framing; keep its authored geometry and timing intact.
  if(index==0)group.Transform=new TranslateTransform3D(20,0,0);
  using var reader=new BinaryReader(new MemoryStream(data,false));
  foreach(var part in sequence.Parts)
  {
   reader.BaseStream.Position=checked(part.FrameOffset+(long)frame*part.Vertices*12);
   var points=new Point3D[part.Vertices];
   for(var i=0;i<points.Length;i++)
   {
    var x=reader.ReadSingle();var y=reader.ReadSingle();var z=reader.ReadSingle();
    if(!float.IsFinite(x)||!float.IsFinite(y)||!float.IsFinite(z)||Math.Max(Math.Abs(x),Math.Max(Math.Abs(y),Math.Abs(z)))>10)throw new InvalidDataException("Reconstruction pose vertex out of bounds.");
    points[i]=new(x*100d,-z*100d,y*100d);
   }
   if(blend>0)
   {
    reader.BaseStream.Position=checked(part.FrameOffset+(long)(frame+1)*part.Vertices*12);
    for(var i=0;i<points.Length;i++)
    {
     var x=reader.ReadSingle();var y=reader.ReadSingle();var z=reader.ReadSingle();
     if(!float.IsFinite(x)||!float.IsFinite(y)||!float.IsFinite(z)||Math.Max(Math.Abs(x),Math.Max(Math.Abs(y),Math.Abs(z)))>10)throw new InvalidDataException("Next reconstruction pose vertex out of bounds.");
     var prior=points[i];points[i]=new(prior.X+(x*100d-prior.X)*blend,prior.Y+(-z*100d-prior.Y)*blend,prior.Z+(y*100d-prior.Z)*blend);
    }
   }
   var mesh=SmoothNormals.Build(points,part.Indices,part.Uv);
   mesh.Freeze();var model=new GeometryModel3D(mesh,materials[part.Id]){BackMaterial=materials[part.Id]};model.Freeze();group.Children.Add(model);
  }
  group.Freeze();cached[key]=group;order.Enqueue(key);if(order.Count>8)cached.Remove(order.Dequeue());return group;
 }
}
