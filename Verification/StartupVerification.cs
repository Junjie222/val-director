using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;

namespace ValorantMvm;

// --verify-startup <new-dir>: the fast-start importer and renderer preparation against the legacy (MVM_STARTUP_LEGACY=1)
// code, in one process and without GL. Every bundled GLB (replay scene, actor 968's nine poses, every scene fixture,
// including the ones that must be refused) loads both ways: geometry (bitwise), bounds, counts, material sharing, brushes,
// texture pixels, the GPU-only bindings and GpuLeafSource must match exactly, and a refused file must be refused with the
// same message. Also checked: top-down world matrices vs SharpGLTF Node.WorldMatrix (bitwise), the parallel leaf
// conversion vs a sequential one (bytewise; the world VBO/EBO hash must match between both imports), texture sharing counts.
static class StartupVerification
{
 static bool Same(double a,double b)=>BitConverter.DoubleToInt64Bits(a)==BitConverter.DoubleToInt64Bits(b);
 static bool Same(Rect3D a,Rect3D b)=>a.IsEmpty==b.IsEmpty&&(a.IsEmpty||Same(a.X,b.X)&&Same(a.Y,b.Y)&&Same(a.Z,b.Z)&&Same(a.SizeX,b.SizeX)&&Same(a.SizeY,b.SizeY)&&Same(a.SizeZ,b.SizeZ));
 static readonly Dictionary<BitmapSource,string> pixelHashes=new(ReferenceEqualityComparer.Instance);
 static string PixelHash(BitmapSource source)
 {
  if(pixelHashes.TryGetValue(source,out var known))return known;
  var bitmap=source.Format==PixelFormats.Bgra32?source:new FormatConvertedBitmap(source,PixelFormats.Bgra32,null,0);var pixels=new byte[bitmap.PixelWidth*bitmap.PixelHeight*4];bitmap.CopyPixels(pixels,bitmap.PixelWidth*4,0);
  return pixelHashes[source]=$"{bitmap.PixelWidth}x{bitmap.PixelHeight}:{Convert.ToHexString(SHA256.HashData(pixels))}";
 }
 static Brush? BrushOf(Material material)=>material switch{DiffuseMaterial d=>d.Brush,EmissiveMaterial e=>e.Brush,_=>null};
 static List<string> Compare(GltfScene a,GltfScene b)
 {
  var issues=new List<string>();void Check(bool ok,string what){if(!ok&&issues.Count<25)issues.Add(what);}
  Check(a.SourceSha256==b.SourceSha256,"sha");Check(a.Name==b.Name,"name");Check(a.ScopeNote==b.ScopeNote,"scope note");Check(Same(a.Bounds,b.Bounds),"bounds");
  Check(a.TriangleCount==b.TriangleCount,$"triangles {a.TriangleCount}/{b.TriangleCount}");Check(a.CameraRelativeTriangleCount==b.CameraRelativeTriangleCount,"camera-relative triangles");
  Check(a.TexturedMaterials==b.TexturedMaterials,$"textured materials {a.TexturedMaterials}/{b.TexturedMaterials}");Check(a.PeakVertexReuseCache==b.PeakVertexReuseCache,$"peak reuse {a.PeakVertexReuseCache}/{b.PeakVertexReuseCache}");
  var map=new Dictionary<Material,Material>(ReferenceEqualityComparer.Instance);var reverse=new Dictionary<Material,Material>(ReferenceEqualityComparer.Instance);
  void Pair(Material? x,Material? y,string where)
  {
   if(x is null||y is null){Check(x is null&&y is null,where+" material presence");return;}
   if(map.TryGetValue(x,out var known))Check(ReferenceEquals(known,y),where+" material sharing");else{Check(!reverse.ContainsKey(y),where+" material sharing");map[x]=y;reverse[y]=x;}
  }
  void Group(Model3DGroup x,Model3DGroup y,string name)
  {
   Check(x.Children.Count==y.Children.Count,$"{name} leaves {x.Children.Count}/{y.Children.Count}");
   for(var i=0;i<Math.Min(x.Children.Count,y.Children.Count);i++)
   {
    var gx=(GeometryModel3D)x.Children[i];var gy=(GeometryModel3D)y.Children[i];var mx=(MeshGeometry3D)gx.Geometry;var my=(MeshGeometry3D)gy.Geometry;var where=$"{name}[{i}]";
    Check(mx.Positions.Count==my.Positions.Count&&mx.Normals.Count==my.Normals.Count&&mx.TextureCoordinates.Count==my.TextureCoordinates.Count&&mx.TriangleIndices.Count==my.TriangleIndices.Count,where+" counts");
    if(mx.Positions.Count==my.Positions.Count)for(var k=0;k<mx.Positions.Count;k++){var p=mx.Positions[k];var q=my.Positions[k];if(!Same(p.X,q.X)||!Same(p.Y,q.Y)||!Same(p.Z,q.Z)){Check(false,where+" position "+k);break;}}
    if(mx.Normals.Count==my.Normals.Count)for(var k=0;k<mx.Normals.Count;k++){var p=mx.Normals[k];var q=my.Normals[k];if(!Same(p.X,q.X)||!Same(p.Y,q.Y)||!Same(p.Z,q.Z)){Check(false,where+" normal "+k);break;}}
    if(mx.TextureCoordinates.Count==my.TextureCoordinates.Count)for(var k=0;k<mx.TextureCoordinates.Count;k++){var p=mx.TextureCoordinates[k];var q=my.TextureCoordinates[k];if(!Same(p.X,q.X)||!Same(p.Y,q.Y)){Check(false,where+" uv "+k);break;}}
    if(mx.TriangleIndices.Count==my.TriangleIndices.Count)for(var k=0;k<mx.TriangleIndices.Count;k++)if(mx.TriangleIndices[k]!=my.TriangleIndices[k]){Check(false,where+" index "+k);break;}
    Check(mx.IsFrozen&&my.IsFrozen&&gx.IsFrozen&&gy.IsFrozen,where+" frozen");
    Pair(gx.Material,gy.Material,where);Check((gx.BackMaterial is null)==(gy.BackMaterial is null)&&ReferenceEquals(gx.BackMaterial,gx.Material)==ReferenceEquals(gy.BackMaterial,gy.Material),where+" back material");
    var hx=a.GpuLeafSource.TryGetValue(gx,out var sx);var hy=b.GpuLeafSource.TryGetValue(gy,out var sy);Check(hx==hy&&(!hx||sx.Node==sy.Node&&sx.Mesh==sy.Mesh&&sx.Primitive==sy.Primitive&&sx.Source.AsSpan().SequenceEqual(sy.Source)),where+" leaf source");
   }
  }
  Group(a.Model,b.Model,"world");Group(a.CameraRelativeModel,b.CameraRelativeModel,"camera-relative");Group(a.ReplayBoltModel,b.ReplayBoltModel,"bolt");
  Check(a.GpuLeafSource.Count==b.GpuLeafSource.Count,"leaf source count");
  foreach(var (x,y) in map)
  {
   Check(x.GetType()==y.GetType(),"material type");var bx=BrushOf(x);var by=BrushOf(y);Check(bx?.GetType()==by?.GetType()&&bx is not null&&Same(bx.Opacity,by!.Opacity),"brush type/opacity");
   if(bx is SolidColorBrush cx&&by is SolidColorBrush cy)Check(cx.Color==cy.Color&&cx.Color.ScA.Equals(cy.Color.ScA)&&cx.Color.ScR.Equals(cy.Color.ScR)&&cx.Color.ScG.Equals(cy.Color.ScG)&&cx.Color.ScB.Equals(cy.Color.ScB),"solid colour");
   if(bx is ImageBrush ix&&by is ImageBrush iy)Check(ix.TileMode==iy.TileMode&&ix.Viewport==iy.Viewport&&ix.ViewportUnits==iy.ViewportUnits&&ix.ImageSource is BitmapSource px&&iy.ImageSource is BitmapSource py&&PixelHash(px)==PixelHash(py),"image brush / texture pixels");
   Check(a.GpuUnlitPosterMaterials.Contains(x)==b.GpuUnlitPosterMaterials.Contains(y)&&a.GpuBlendMaterials.Contains(x)==b.GpuBlendMaterials.Contains(y)&&a.GpuWallPanelNormalMaterials.Contains(x)==b.GpuWallPanelNormalMaterials.Contains(y)&&a.GpuOpaqueAlphaMaterials.Contains(x)==b.GpuOpaqueAlphaMaterials.Contains(y)&&a.GpuMaskCutoff.GetValueOrDefault(x).Equals(b.GpuMaskCutoff.GetValueOrDefault(y)),"material sets");
   var ax=a.GpuSourceAlpha.TryGetValue(x,out var kx);var ay=b.GpuSourceAlpha.TryGetValue(y,out var ky);Check(ax==ay&&(!ax||kx.Translucent==ky.Translucent&&kx.Clip.Equals(ky.Clip)&&PixelHash(kx.Bitmap)==PixelHash(ky.Bitmap)),"source alpha binding/pixels");
   var tx=a.GpuSourceTexture.TryGetValue(x,out var vx);var ty=b.GpuSourceTexture.TryGetValue(y,out var vy);Check(tx==ty&&(!tx||vx==vy),"source texture binding");
   var nx=a.GpuSourceNormalMaterials.TryGetValue(x,out var sx);var ny=b.GpuSourceNormalMaterials.TryGetValue(y,out var sy);Check(nx==ny&&sx==sy,"source normal binding");
   var mx=a.GpuSourceMaterialNames.TryGetValue(x,out var qx);var my=b.GpuSourceMaterialNames.TryGetValue(y,out var qy);Check(mx==my&&qx==qy,"source material name");
  }
  Check(a.GpuUnlitPosterMaterials.Count==b.GpuUnlitPosterMaterials.Count&&a.GpuBlendMaterials.Count==b.GpuBlendMaterials.Count&&a.GpuWallPanelNormalMaterials.Count==b.GpuWallPanelNormalMaterials.Count&&a.GpuOpaqueAlphaMaterials.Count==b.GpuOpaqueAlphaMaterials.Count&&a.GpuSourceAlpha.Count==b.GpuSourceAlpha.Count&&a.GpuSourceTexture.Count==b.GpuSourceTexture.Count&&a.GpuSourceNormalMaterials.Count==b.GpuSourceNormalMaterials.Count&&a.GpuSourceMaterialNames.Count==b.GpuSourceMaterialNames.Count&&a.GpuMaskCutoff.Count==b.GpuMaskCutoff.Count,"binding counts");
  return issues;
 }
 static (GltfScene? Scene,string? Error,double Ms) Try(Func<GltfScene> load){var clock=Stopwatch.StartNew();try{var scene=load();return(scene,null,clock.Elapsed.TotalMilliseconds);}catch(Exception error){return(null,error.GetType().Name+": "+error.Message,clock.Elapsed.TotalMilliseconds);}}
 // World texture uploads the renderer makes: per material before, per distinct bitmap / hi-res key now.
 static object TextureCounts(GltfScene scene)
 {
  var materials=scene.Model.Children.OfType<GeometryModel3D>().Select(m=>m.Material).Where(m=>m is not null&&BrushOf(m) is ImageBrush{ImageSource:BitmapSource}).Distinct(ReferenceEqualityComparer.Instance).Cast<Material>().ToList();
  var bitmaps=materials.Select(m=>((ImageBrush)BrushOf(m)!).ImageSource).Distinct(ReferenceEqualityComparer.Instance).Count();
  var alpha=materials.Where(scene.GpuSourceAlpha.ContainsKey).ToList();var alphaBitmaps=alpha.Select(m=>scene.GpuSourceAlpha[m].Bitmap).Distinct(ReferenceEqualityComparer.Instance).Count();
  var hiFiles=SourceTextureBindings.Materials().Values.ToHashSet(StringComparer.Ordinal);var hi=materials.Where(m=>scene.GpuSourceTexture.TryGetValue(m,out var t)&&hiFiles.Contains(t.File)).ToList();
  var hiKeys=hi.SelectMany(m=>{var t=scene.GpuSourceTexture[m];return scene.GpuSourceAlpha.ContainsKey(m)?new[]{(t.File,t.Color,t.Mode,t.Cutoff,false),(t.File,t.Color,t.Mode,t.Cutoff,true)}:new[]{(t.File,t.Color,t.Mode,t.Cutoff,false)};}).ToList();
  return new{WorldTexturedMaterials=materials.Count,BaseColorUploadsBefore=materials.Count,BaseColorUploadsNow=bitmaps,AlphaUploadsBefore=alpha.Count,AlphaUploadsNow=alphaBitmaps,HiResUploadsBefore=hiKeys.Count,HiResUploadsNow=hiKeys.Distinct().Count()};
 }
 // No bundled GLB nests nodes, so a small three-level hierarchy (rotation, non-uniform scale, a mirrored leaf, with and
 // without NORMAL) exercises the top-down parent matrices. Written into the output folder.
 static string WriteHierarchyFixture(string folder)
 {
  static float[] Q(double x,double y,double z,double w){var l=Math.Sqrt(x*x+y*y+z*z+w*w);return[(float)(x/l),(float)(y/l),(float)(z/l),(float)(w/l)];}
  static string F(float[] v)=>"["+string.Join(",",v.Select(x=>x.ToString("R",System.Globalization.CultureInfo.InvariantCulture)))+"]";
  var bin=new List<byte>();void Add(params float[] values){foreach(var v in values)bin.AddRange(BitConverter.GetBytes(v));}
  Add(0,0,0,1,0,0,0,1,0,1,1,.5f);Add(0,0,1,0,.6f,.8f,.6f,0,.8f,.48f,.6f,.64f);foreach(var i in new uint[]{0,1,2,1,3,2})bin.AddRange(BitConverter.GetBytes(i));
  var json="{\"asset\":{\"version\":\"2.0\"},\"scene\":0,\"scenes\":[{\"nodes\":[0,3]}],\"nodes\":["+
   "{\"children\":[1],\"rotation\":"+F(Q(.1,.2,.3,.9))+",\"scale\":[2,3,4],\"translation\":[1,2,3]},"+
   "{\"children\":[2],\"rotation\":"+F(Q(-.4,.1,.2,.7))+",\"translation\":[5,-6,7],\"scale\":[1.5,0.5,1.25]},"+
   "{\"mesh\":0,\"scale\":[1,-1,1],\"translation\":[0.25,0.5,0.75]},{\"mesh\":1,\"rotation\":"+F(Q(.3,-.2,.1,.8))+"}],"+
   "\"meshes\":[{\"primitives\":[{\"attributes\":{\"POSITION\":0},\"indices\":2}]},{\"primitives\":[{\"attributes\":{\"POSITION\":0,\"NORMAL\":1},\"indices\":2}]}],"+
   "\"buffers\":[{\"byteLength\":120}],\"bufferViews\":[{\"buffer\":0,\"byteOffset\":0,\"byteLength\":48,\"target\":34962},{\"buffer\":0,\"byteOffset\":48,\"byteLength\":48,\"target\":34962},{\"buffer\":0,\"byteOffset\":96,\"byteLength\":24,\"target\":34963}],"+
   "\"accessors\":[{\"bufferView\":0,\"componentType\":5126,\"count\":4,\"type\":\"VEC3\",\"min\":[0,0,0],\"max\":[1,1,0.5]},{\"bufferView\":1,\"componentType\":5126,\"count\":4,\"type\":\"VEC3\"},{\"bufferView\":2,\"componentType\":5125,\"count\":6,\"type\":\"SCALAR\"}]}";
  var jsonBytes=System.Text.Encoding.UTF8.GetBytes(json).ToList();while(jsonBytes.Count%4!=0)jsonBytes.Add((byte)' ');
  var glb=new List<byte>();void U(uint v)=>glb.AddRange(BitConverter.GetBytes(v));
  U(0x46546c67);U(2);U((uint)(12+8+jsonBytes.Count+8+bin.Count));U((uint)jsonBytes.Count);U(0x4e4f534a);glb.AddRange(jsonBytes);U((uint)bin.Count);U(0x004e4942);glb.AddRange(bin);
  var path=Path.Combine(folder,"synthetic-hierarchy.glb");File.WriteAllBytes(path,glb.ToArray());return path;
 }
 // Hand-built GLBs for the triangle cap, error order and shared-accessor (sparse cache) paths of the fast importer.
 sealed class Glb
 {
  readonly List<byte> bin=[];readonly List<string> views=[],accessors=[];
  static string F(double v)=>((float)v).ToString("R",System.Globalization.CultureInfo.InvariantCulture);
  int View(byte[] data,int target){while(bin.Count%4!=0)bin.Add(0);views.Add($"{{\"buffer\":0,\"byteOffset\":{bin.Count},\"byteLength\":{data.Length},\"target\":{target}}}");bin.AddRange(data);return views.Count-1;}
  internal int Floats(float[] values,int width,bool minMax)
  {
   var data=new byte[values.Length*4];Buffer.BlockCopy(values,0,data,0,data.Length);var view=View(data,34962);var count=values.Length/width;var range="";
   if(minMax){var min=new float[width];var max=new float[width];for(var c=0;c<width;c++){min[c]=float.MaxValue;max[c]=float.MinValue;for(var i=0;i<count;i++){min[c]=Math.Min(min[c],values[i*width+c]);max[c]=Math.Max(max[c],values[i*width+c]);}}range=$",\"min\":[{string.Join(",",min.Select(v=>F(v)))}],\"max\":[{string.Join(",",max.Select(v=>F(v)))}]";}
   accessors.Add($"{{\"bufferView\":{view},\"componentType\":5126,\"count\":{count},\"type\":\"{(width==3?"VEC3":"VEC4")}\"{range}}}");return accessors.Count-1;
  }
  internal int Indices(IEnumerable<int> values){var list=values.Select(v=>(ushort)v).ToArray();var data=new byte[list.Length*2];Buffer.BlockCopy(list,0,data,0,data.Length);var view=View(data,34963);accessors.Add($"{{\"bufferView\":{view},\"componentType\":5123,\"count\":{list.Length},\"type\":\"SCALAR\"}}");return accessors.Count-1;}
  internal static string Primitive(int position,int? normal=null,int? indices=null,int? color=null)=>$"{{\"attributes\":{{\"POSITION\":{position}{(normal is { } n?$",\"NORMAL\":{n}":"")}{(color is { } c?$",\"COLOR_0\":{c}":"")}}}{(indices is { } i?$",\"indices\":{i}":"")}}}";
  internal string Write(string folder,string name,IReadOnlyList<string> meshes,IReadOnlyList<(int Mesh,string Extra)> nodes)
  {
   while(bin.Count%4!=0)bin.Add(0);
   var json="{\"asset\":{\"version\":\"2.0\"},\"scene\":0,\"scenes\":[{\"nodes\":["+string.Join(",",Enumerable.Range(0,nodes.Count))+"]}],\"nodes\":["+string.Join(",",nodes.Select(n=>$"{{\"mesh\":{n.Mesh}{n.Extra}}}"))+"],"+
    "\"meshes\":["+string.Join(",",meshes.Select(m=>"{\"primitives\":["+m+"]}"))+"],\"buffers\":[{\"byteLength\":"+bin.Count+"}],\"bufferViews\":["+string.Join(",",views)+"],\"accessors\":["+string.Join(",",accessors)+"]}";
   var jsonBytes=System.Text.Encoding.UTF8.GetBytes(json).ToList();while(jsonBytes.Count%4!=0)jsonBytes.Add((byte)' ');
   var glb=new List<byte>();void U(uint v)=>glb.AddRange(BitConverter.GetBytes(v));
   U(0x46546c67);U(2);U((uint)(12+8+jsonBytes.Count+8+bin.Count));U((uint)jsonBytes.Count);U(0x4e4f534a);glb.AddRange(jsonBytes);U((uint)bin.Count);U(0x004e4942);glb.AddRange(bin);
   var path=Path.Combine(folder,name+".glb");File.WriteAllBytes(path,glb.ToArray());return path;
  }
 }
 const string Cap="InvalidDataException: Scene exceeds 3.2 million triangles.",Bounds="InvalidDataException: Transformed scene positions exceed supported bounds.";
 // name, path, the refusal both importers must give (null: must load identically; "same": either, but the same), and a
 // check on the fast importer's (jobs, scheduled in parallel, built inline, sparse) bookkeeping.
 static List<(string Name,string Path,string? Expect,Func<(int Jobs,int Scheduled,int Inline,int Sparse),bool> Stats,string StatsRule)> WriteCapFixtures(string folder)
 {
  var list=new List<(string,string,string?,Func<(int Jobs,int Scheduled,int Inline,int Sparse),bool>,string)>();
  string At(int i)=>$",\"translation\":[{i*2},0,0]";
  // Mesh "a": 100,000 copies of one triangle (with NORMAL); "b": vertex colours (structural refusal); "c": one triangle whose
  // position leaves the supported bounds at scale 100 (geometry refusal); "d": 50,000 triangles plus 50,000 index-degenerate
  // ones, so the index count / 3 bound overestimates if SharpGLTF drops the degenerate ones.
  (Glb Glb,string A,string B,string C,string D) Meshes()
  {
   var g=new Glb();var tri=g.Floats([0,0,0,1,0,0,0,1,0],3,true);var up=g.Floats([0,0,1,0,0,1,0,0,1],3,false);
   var a=Glb.Primitive(tri,up,g.Indices(Enumerable.Range(0,300_000).Select(i=>i%3)));
   var b=Glb.Primitive(tri,up,null,g.Floats([1,0,0,1,0,1,0,1,0,0,1,1],4,false));
   var c=Glb.Primitive(g.Floats([0,0,0,20000,0,0,0,1,0],3,true));
   var d=Glb.Primitive(tri,up,g.Indices(Enumerable.Range(0,100_000).SelectMany(i=>i<50_000?new[]{0,1,2}:new[]{0,0,1})));
   return(g,a,b,c,d);
  }
  void Add(string name,Func<int,int> meshOf,int count,string? expect,Func<(int Jobs,int Scheduled,int Inline,int Sparse),bool> stats,string rule)
  {var m=Meshes();var nodes=Enumerable.Range(0,count).Select(i=>(meshOf(i),At(i))).ToList();list.Add((name,m.Glb.Write(folder,name,[m.A,m.B,m.C,m.D],nodes),expect,stats,rule));}
  Add("cap-instanced-40x100k",_=>0,40,Cap,s=>s.Jobs==40&&s.Scheduled==33&&s.Inline==0,"40 jobs, only 33 built (cap crossed by the 33rd)");
  Add("cap-then-vertex-colors",i=>i<33?0:1,34,Cap,s=>s.Jobs==33&&s.Scheduled==33,"structural refusal of node 33 comes after the cap");
  Add("geometry-then-vertex-colors",i=>i==0?2:1,2,Bounds,s=>s.Jobs==1,"node 0's geometry refusal comes before node 1's structural one");
  Add("cap-exact-then-geometry",i=>i<32?0:2,33,Cap,s=>s.Scheduled==33,"3,200,000 then one more triangle: cap before its positions");
  Add("under-cap-then-geometry",i=>i<31?0:2,32,Bounds,s=>s.Scheduled==32,"3,100,000 then the geometry refusal");
  Add("degenerate-indices-40",_=>3,40,"same",s=>s.Jobs==40&&s.Scheduled==33,"bound passes the cap at job 33; any job it skipped or stopped is rebuilt inline");
  // One 20,000-vertex accessor shared by 64 two-triangle primitives (sparse caches; half without NORMAL) and one primitive
  // using 10,000 triangles of it (dense), on a plain and a mirrored node.
  {
   var g=new Glb();var grid=new float[20_000*3];var normals=new float[20_000*3];for(var v=0;v<20_000;v++){grid[v*3]=v%200*.05f;grid[v*3+1]=v/200*.05f;grid[v*3+2]=(v*7%13)*.01f;normals[v*3+1]=.6f;normals[v*3+2]=.8f;}
   var position=g.Floats(grid,3,true);var normal=g.Floats(normals,3,false);var primitives=new List<string>();
   primitives.Add(Glb.Primitive(position,normal,g.Indices(Enumerable.Range(0,5_000).SelectMany(k=>{var b=k/99*200+k%99;return new[]{b,b+1,b+200,b+1,b+201,b+200};}))));
   for(var k=0;k<64;k++){var b=k*311%(20_000-202);primitives.Add(Glb.Primitive(position,k%2==0?normal:null,g.Indices([b,b+1,b+200,b+1,b+201,b+200])));}
   list.Add(("sparse-shared-accessor",g.Write(folder,"sparse-shared-accessor",[string.Join(",",primitives)],[(0,""),(0,",\"scale\":[1,-1,1],\"translation\":[0,0,5]")]),null,s=>s.Jobs==130&&s.Sparse==128&&s.Inline==0,"128 of 130 primitives use the sparse caches"));
  }
  return list;
 }
 public static async Task RunAsync(string output)
 {
  if(Directory.Exists(output)||File.Exists(output))throw new IOException("Startup verification output must be new.");
  if(GltfScene.StartupLegacy)throw new InvalidOperationException("Run --verify-startup without MVM_STARTUP_LEGACY (it calls both paths itself).");
  Directory.CreateDirectory(output);var results=new List<object>();var failures=new List<string>();var clock=Stopwatch.StartNew();
  var scenePath=Path.Combine(ReplayClip.DataDirectory,"B Site Replay Slice.glb");object? replay=null;
  await Task.Run(()=>
  {
   // Replay scene: fast (cold), legacy, compare, leaf conversion of both, fast again (warm) for timing.
   var fast=Try(()=>GltfScene.LoadForStartupCheck(scenePath,100,false));var build=GltfScene.LastFastBuild;var legacy=Try(()=>GltfScene.LoadForStartupCheck(scenePath,100,true));
   if(build.Scheduled!=build.Jobs||build.Inline!=0)failures.Add($"replay scene was not built in one parallel pass: {build}");
   if(fast.Scene is null||legacy.Scene is null)throw new InvalidDataException($"Replay scene failed to load: fast={fast.Error} legacy={legacy.Error}");
   var issues=Compare(legacy.Scene,fast.Scene);var leavesFast=GpuWorldRenderer.CheckLeafConversion(fast.Scene);var leavesLegacy=GpuWorldRenderer.CheckLeafConversion(legacy.Scene);
   var counts=TextureCounts(fast.Scene);var distinct=fast.Scene.DistinctBaseColorBitmaps;var matrices=GltfScene.CompareWorldMatrices(scenePath);
   if(issues.Count>0)failures.Add("replay scene: "+string.Join("; ",issues));if(!leavesFast.Identical||!leavesLegacy.Identical||leavesFast.Sha256!=leavesLegacy.Sha256)failures.Add("replay scene leaf conversion differs");if(matrices.Mismatches>0)failures.Add("replay scene matrices differ");
   legacy=(null,null,legacy.Ms);fast=(null,null,fast.Ms);GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
   var warm=Try(()=>GltfScene.LoadForStartupCheck(scenePath,100,false));var warmLegacy=Try(()=>GltfScene.LoadForStartupCheck(scenePath,100,true));
   replay=new{File=Path.GetFileName(scenePath),Identical=issues.Count==0,Issues=issues,FastColdMs=fast.Ms,LegacyMs=legacy.Ms,FastWarmMs=warm.Ms,LegacyWarmMs=warmLegacy.Ms,
    WorldLeaves=leavesFast.Leaves,LightmappedLeaves=leavesFast.Lightmapped,LeafConversionParallelEqualsSequential=leavesFast.Identical&&leavesLegacy.Identical,WorldVertexIndexSha256Fast=leavesFast.Sha256,WorldVertexIndexSha256Legacy=leavesLegacy.Sha256,
    leavesFast.MaxError,FastJobs=build.Jobs,FastScheduled=build.Scheduled,FastInline=build.Inline,FastSparse=build.Sparse,MatrixNodes=matrices.Nodes,MatrixMismatches=matrices.Mismatches,MatrixMaxDepth=matrices.MaxDepth,DistinctBaseColorBitmaps=distinct,Textures=counts};
   GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
  });
  // Actor 968: the nine pose GLBs loaded with one shared texture cache (as the app does) against legacy single loads.
  var actorRoot=Path.Combine(AppContext.BaseDirectory,"source-actor");var actorFiles=new[]{"smonk-idle-frame0-static.glb"}.Concat(RecordedSecondActor.RunFrameNumbers.Select(n=>$"smonk-run-{n:00}.glb")).ToArray();
  var share=new GltfScene.TextureShare();var actorResults=new List<object>();
  await Task.Run(()=>{foreach(var file in actorFiles)
  {
   var path=Path.Combine(actorRoot,file);var fast=Try(()=>GltfScene.LoadForStartupCheck(path,100,false,share));var legacy=Try(()=>GltfScene.LoadForStartupCheck(path,100,true));
   var issues=fast.Scene is not null&&legacy.Scene is not null?Compare(legacy.Scene,fast.Scene):[$"load failed fast={fast.Error} legacy={legacy.Error}"];var m=GltfScene.CompareWorldMatrices(path);
   if(issues.Count>0||m.Mismatches>0)failures.Add(file+": "+string.Join("; ",issues));
   actorResults.Add(new{File=file,Identical=issues.Count==0,Issues=issues,FastMs=fast.Ms,LegacyMs=legacy.Ms,MatrixNodes=m.Nodes,MatrixMismatches=m.Mismatches,MatrixMaxDepth=m.MaxDepth});
  }});
  var actor=RecordedSecondActor.LoadBundled();await actor.MeshesLoaded;var bundledShare=RecordedSecondActor.LastTextureShare;
  if(actor.Model.Model.Children.Count!=5||actor.RunModels.Count!=8||bundledShare.Decoded+bundledShare.Reused!=27)failures.Add($"bundled actor load changed (decoded {bundledShare.Decoded}, reused {bundledShare.Reused})");
  // Scene fixtures: identical output, or the same refusal.
  var fixtures=new List<object>();
  var hierarchy=WriteHierarchyFixture(output);
  await Task.Run(()=>{foreach(var path in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory,"scene-fixtures"),"*.glb").Order(StringComparer.Ordinal).Append(hierarchy))
  {
   var fast=Try(()=>GltfScene.LoadForStartupCheck(path,100,false));var legacy=Try(()=>GltfScene.LoadForStartupCheck(path,100,true));
   List<string> issues=fast.Scene is not null&&legacy.Scene is not null?Compare(legacy.Scene,fast.Scene):fast.Error==legacy.Error?[]:[$"refusal differs: fast={fast.Error} legacy={legacy.Error}"];
   (int Nodes,int Mismatches,int MaxDepth)? m=null;try{m=GltfScene.CompareWorldMatrices(path);}catch(Exception){}
   if(issues.Count>0||m?.Mismatches>0)failures.Add(Path.GetFileName(path)+": "+string.Join("; ",issues));
   if(path==hierarchy&&(legacy.Scene is null||fast.Scene is null||m?.MaxDepth!=2||m?.Nodes!=4))failures.Add($"hierarchy fixture not exercised: legacy={legacy.Error} fast={fast.Error} depth={m?.MaxDepth}");
   fixtures.Add(new{File=Path.GetFileName(path),Loaded=legacy.Scene is not null,Identical=issues.Count==0,Refusal=legacy.Error,Issues=issues,MatrixNodes=m?.Nodes,MatrixMismatches=m?.Mismatches,MatrixMaxDepth=m?.MaxDepth});
  }});
  // Triangle cap / error order / sparse caches: same refusal (or identical scene), the cap enforced before work is built.
  var capFixtures=new List<object>();var capFolder=Path.Combine(output,"cap-fixtures");Directory.CreateDirectory(capFolder);
  await Task.Run(()=>{foreach(var (name,path,expect,stats,rule) in WriteCapFixtures(capFolder))
  {
   GC.Collect();var allocated=GC.GetTotalAllocatedBytes(true);var fast=Try(()=>GltfScene.LoadForStartupCheck(path,100,false));var build=GltfScene.LastFastBuild;var fastAllocated=GC.GetTotalAllocatedBytes(true)-allocated;
   GC.Collect();allocated=GC.GetTotalAllocatedBytes(true);var legacy=Try(()=>GltfScene.LoadForStartupCheck(path,100,true));var legacyAllocated=GC.GetTotalAllocatedBytes(true)-allocated;
   List<string> issues=fast.Scene is not null&&legacy.Scene is not null?Compare(legacy.Scene,fast.Scene):fast.Error==legacy.Error?[]:[$"refusal differs: fast={fast.Error} legacy={legacy.Error}"];
   if(expect is null&&(fast.Scene is null||legacy.Scene is null))issues.Add($"must load: fast={fast.Error} legacy={legacy.Error}");
   if(expect is not null and not "same"&&legacy.Error!=expect)issues.Add($"legacy refusal is not the expected one: {legacy.Error}");
   if(!stats(build))issues.Add($"fast build bookkeeping {build} breaks: {rule}");
   if(issues.Count>0)failures.Add(name+": "+string.Join("; ",issues));
   capFixtures.Add(new{File=name+".glb",Bytes=new FileInfo(path).Length,Loaded=legacy.Scene is not null,Triangles=legacy.Scene?.TriangleCount,Identical=issues.Count==0,Refusal=legacy.Error,FastRefusal=fast.Error,Issues=issues,
    FastJobs=build.Jobs,FastScheduled=build.Scheduled,FastInline=build.Inline,FastSparse=build.Sparse,Rule=rule,FastMs=fast.Ms,LegacyMs=legacy.Ms,FastAllocatedMB=Math.Round(fastAllocated/1048576d,1),LegacyAllocatedMB=Math.Round(legacyAllocated/1048576d,1)});
  }});
  var report=new{Schema="mvm-startup-verification-2",Passed=failures.Count==0,Failures=failures,ProcessorCount=Environment.ProcessorCount,Seconds=clock.Elapsed.TotalSeconds,
   Note="Fast vs legacy importer in one process (no GL). Replay scene Skip validation applies only to its pinned SHA-256; every other file is read Strict by both paths.",
   ReplayScene=replay,Actor=actorResults,BundledActorTextureShare=new{bundledShare.Decoded,bundledShare.Reused},Fixtures=fixtures,CapFixtures=capFixtures};
  File.WriteAllText(Path.Combine(output,"startup-verification.json"),JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}));
  if(failures.Count>0)throw new InvalidDataException("Startup verification failed: "+string.Join(" | ",failures.Take(5)));
 }
}
