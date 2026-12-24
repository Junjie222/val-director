using System.Numerics;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using NVector3=System.Numerics.Vector3;
using NQuaternion=System.Numerics.Quaternion;

namespace ValorantMvm;

// CPU only, made-up pictures and a made-up part: what the drawing thread gets ready-made is the same as what it would have made itself,
// and nothing of it is kept longer than allowed.
static class FirstPlayVerification
{
 public static IReadOnlyList<string> Run()
 {
  var checks=new List<string>();void Require(bool ok,string name){if(!ok)throw new InvalidOperationException(name);checks.Add(name);}
  var folder=Path.Combine(Path.GetTempPath(),"mvm-first-play-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);PreparedPictures.Clear();
  try{Pictures(folder,Require);Rays(Require);PovRigAnimation.CheckPosing(Require);}
  finally{PreparedPictures.Clear();Directory.Delete(folder,true);}
  return checks;
 }
 static string Picture(string folder,string name,int seed)
 {
  var pixels=new byte[8*8*4];new Random(seed).NextBytes(pixels);var file=Path.Combine(folder,name);
  var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(8,8,96,96,PixelFormats.Bgra32,null,pixels,32)));using var stream=File.Create(file);encoder.Save(stream);return file;
 }
 // One large piece of a map against the same triangles as pieces of their own: skipping parts of the large one must never change an answer.
 static void Rays(Action<bool,string> require)
 {
  var random=new Random(9);double Any(double size)=>(random.NextDouble()*2-1)*size;var corners=new List<Point3D>();
  for(var i=0;i<700;i++){var at=new Point3D(Any(2000),Any(2000),Any(300));for(var k=0;k<3;k++)corners.Add(at+new Vector3D(Any(120),Any(120),i%5==0?0:Any(120)));}
  MeshGeometry3D Mesh(IEnumerable<Point3D> points){var list=points.ToArray();var mesh=new MeshGeometry3D{Positions=new(list),TriangleIndices=new(Enumerable.Range(0,list.Length))};mesh.Freeze();return mesh;}
  var whole=new WorldRays("made-up",[Mesh(corners)]);var single=new WorldRays("made-up",corners.Chunk(3).Select(Mesh));var same=true;var hits=0;
  for(var i=0;i<600;i++)
  {
   var from=new Point3D(Any(2200),Any(2200),Any(400));var way=i%3==0?new Vector3D(0,0,-1):new Vector3D(Any(1),Any(1),Any(.3));way.Normalize();var range=i%2==0?600:6000;
   var a=whole.Hit(from,way,range);var b=single.Hit(from,way,range);same&=a==b&&whole.First(from,way,range)==single.First(from,way,range)&&a?.Distance==whole.First(from,way,range);if(a is not null)hits++;
  }
  require(same&&hits>50,"A ray finds the same surface in one large piece as in its triangles one by one");
  // Every piece twice in the same place, the second time much later in the map's order: which of two equal hits is named must not depend on
  // how the pieces are grouped. Every fourth first copy does not stop a bullet, so there the second one is the answer.
  var pieces=corners.Chunk(3).Take(400).Select(Mesh).ToArray();
  var twice=WorldRays.Of("made-up",[..pieces.Select((m,i)=>(m,(string?)("first "+i),i%4!=0)),..pieces.Select((m,i)=>(m,(string?)("second "+i),true))]);
  var alone=pieces.Select((m,i)=>WorldRays.Of("made-up",[(m,(string?)((i%4!=0?"first ":"second ")+i),true)])).ToArray();var named=true;hits=0;
  for(var i=0;i<1500;i++)
  {
   var from=new Point3D(Any(2200),Any(2200),Any(400));var way=new Vector3D(Any(1),Any(1),Any(.3));way.Normalize();
   var nearest=alone.Select(r=>r.Wall(from,way,6000)).Where(h=>h is not null).OrderBy(h=>h!.Value.Distance).FirstOrDefault();
   named&=twice.Wall(from,way,6000)==nearest;if(nearest is not null)hits++;
  }
  require(named&&hits>50,"Of two surfaces in the same place a ray names the one that comes first in the map, and a bullet passes what does not stop it");
  require(new WorldRays("made-up",Array.Empty<MeshGeometry3D>()).First(new(0,0,0),new(0,0,-1),1000) is null,"A map without surfaces answers nothing");
 }
 static void Pictures(string folder,Action<bool,string> require)
 {
  var colour=Picture(folder,"colour.png",1);var normal=Picture(folder,"normal.png",2);var metal=Picture(folder,"metal.png",3);var marks=Picture(folder,"marks.png",4);
  PreparedPictures.Job[] jobs=[PreparedPictures.Base(colour,0,.3f),PreparedPictures.Base(colour,1,.3f),PreparedPictures.Base(colour,2,.3f),PreparedPictures.Normal(normal),PreparedPictures.Masks(metal,marks)];
  require(jobs.Select(j=>j.Key).Distinct().Count()==jobs.Length,"The same file for another use is another picture");
  var plain=jobs.Select(j=>j.Read()).ToArray();PreparedPictures.ReadTogether(jobs);
  require(PreparedPictures.Waiting==jobs.Length,"Pictures decoded together wait for the drawing thread");
  var taken=jobs.Select(PreparedPictures.Take).ToArray();
  require(taken.Zip(plain).All(p=>p.First.Width==8&&p.First.Height==8&&p.First.Bgra.AsSpan().SequenceEqual(p.Second.Bgra)),"A picture decoded ahead is the one the drawing thread would have decoded");
  require(PreparedPictures.Waiting==0&&PreparedPictures.Take(jobs[0]).Bgra.AsSpan().SequenceEqual(plain[0].Bgra),"A picture is given away once; asked for again it is decoded again");
  PreparedPictures.ReadAhead(jobs,CancellationToken.None,()=>false);
  require(PreparedPictures.Waiting==0,"Pictures the drawing thread already has are not decoded ahead again");
  PreparedPictures.Clear();PreparedPictures.ReadAhead(jobs,CancellationToken.None,()=>true);
  require(PreparedPictures.Waiting==0,"Nothing is decoded ahead while the user plays");
  PreparedPictures.ReadAhead(jobs,CancellationToken.None,()=>false);require(PreparedPictures.Waiting==jobs.Length,"Pictures are decoded ahead while the user does nothing");
  PreparedPictures.Clear();for(var i=0;i<PreparedPictures.Limit+5;i++)PreparedPictures.Offer(new("made-up-"+i,"normal"),plain[0]);
  require(PreparedPictures.Waiting==PreparedPictures.Limit,"Only a few pictures wait at a time");
  PreparedPictures.Clear();PreparedPictures.ReadTogether([jobs[0],PreparedPictures.Normal(Path.Combine(folder,"gone.png"))]);
  require(PreparedPictures.Waiting==1,"A picture that cannot be read is left for its own turn and stops no other");
  NativeCosmeticMaterials.Binding? none=null;require(!PreparedPictures.For(none).Any(),"A surface without pictures of its own asks for nothing");
 }
}

internal sealed partial class PovRigAnimation
{
 // A made-up part of two bones: large enough that its vertices are posed in several ranges at once.
 internal static void CheckPosing(Action<bool,string> require)
 {
  const int count=6000;var random=new Random(5);float Any()=>(float)(random.NextDouble()*2-1);
  var positions=new NVector3[count];var normals=new NVector3[count];var uv=new System.Windows.Point[count];var joints=new int[count*4];var weights=new float[count*4];
  for(var i=0;i<count;i++)
  {
   positions[i]=new(Any(),Any(),Any());normals[i]=NVector3.Normalize(new(Any(),Any(),2));uv[i]=new(Any(),Any());
   joints[i*4+1]=1;weights[i*4]=i<count/2?1:.25f;weights[i*4+1]=1-weights[i*4];
  }
  for(var i=count-300;i<count;i++){weights[i*4]=0;weights[i*4+1]=1;}
  var material=new DiffuseMaterial(System.Windows.Media.Brushes.Gray);material.Freeze();
  var part=new Primitive(positions,normals,uv,joints,weights,Enumerable.Range(0,count).ToArray(),material,false);
  var still=new Trs(NQuaternion.Identity,NVector3.Zero,NVector3.One);
  var rig=new Rig{Name="made-up",Names=["Root","Lid"],Parents=[-1,0],Joints=[0,1],Bind=[still,still],InverseBind=[Matrix4x4.Identity,Matrix4x4.Identity],Parts=[part]};
  Matrix4x4[] pose=[Matrix4x4.CreateTranslation(.1f,.2f,.3f),Matrix4x4.CreateRotationY(.7f)*Matrix4x4.CreateTranslation(0,1,0)];var outer=Matrix4x4.CreateRotationX(.2f);
  MeshGeometry3D Posed(string[]? hidden=null,IReadOnlySet<int>? cut=null){var model=new Model3DGroup();Skin(model,rig,pose,outer,hidden,cut);return(MeshGeometry3D)((GeometryModel3D)model.Children.Single()).Geometry;}
  var first=Posed();var right=true;
  for(var i=0;i<count;i++)
  {
   var point=NVector3.Transform(positions[i],pose[0]*outer)*weights[i*4]+NVector3.Transform(positions[i],pose[1]*outer)*weights[i*4+1];
   right&=(first.Positions[i]-Native(point)).Length<.01;
  }
  require(right&&first.Positions.Count==count&&first.Normals.Count==count,"Every vertex of a large part is posed by its own bones, whichever range it falls in");
  require(first.TriangleIndices.SequenceEqual(part.Indices)&&first.TextureCoordinates.SequenceEqual(uv),"A posed part keeps its triangles and texture coordinates");
  var second=Posed();require(ReferenceEquals(first.TriangleIndices,second.TriangleIndices)&&ReferenceEquals(first.TextureCoordinates,second.TextureCoordinates),"Two poses of one part share what never changes");
  require(Posed(["Lid"]).TriangleIndices.SequenceEqual(part.Indices.Take(count-300)),"A hidden bone takes away exactly the triangles that hang on it alone");
  require(Posed(cut:new HashSet<int>{0,2}).TriangleIndices.SequenceEqual(part.Indices.Where(i=>i/3 is not (0 or 2))),"Chosen triangles are left out and the others stay in order");
  require(Posed().TriangleIndices.Count==count,"Leaving triangles out of one pose does not change the next");
  positions[count-1]=new(50,0,0);var refused=false;try{Posed();}catch(InvalidDataException error){refused=error.Message.Contains("vertex="+(count-1),StringComparison.Ordinal);}
  require(refused,"A vertex that leaves the allowed space refuses the pose and is named");
 }
}
