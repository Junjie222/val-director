using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Screen props (ScreenProps.cs and friends), CPU/WPF only: the built-in models, the user's own .glb with its screen part, saving
// (projects without screens keep their bytes, with them round-trip), media copied next to the project and hash-checked, frame-accurate
// video sampling at render times through ffmpeg (test videos generated here), the CRT composition, keys and the screen sound mix.
// --verify-screen-props <new-dir>
static partial class ScreenPropsVerification
{
 static readonly List<string> checks=[];static readonly JsonObject stats=[];
 static void Check(bool ok,string name){if(!ok)throw new InvalidDataException("Screen props failed: "+name);checks.Add(name);}
 static void Refuses(Action a,string name){try{a();}catch(InvalidDataException){checks.Add(name);return;}throw new InvalidDataException("Screen props failed (accepted): "+name);}
 internal static int Run(string output)
 {
  output=Path.GetFullPath(output);if(Directory.Exists(output)||File.Exists(output))throw new IOException("Use a new screen props output directory.");Directory.CreateDirectory(output);
  var savedFolder=ScreenMedia.ProjectFolder;var passed=false;
  try
  {
   ScreenMedia.CacheFolder=Path.Combine(output,"cache");
   ModelChecks();CustomModelChecks(output);PersistenceChecks(output);MediaChecks(output);VideoChecks(output);CompositionChecks(output);AudioChecks(output);
   passed=true;return 0;
  }
  finally
  {
   ScreenMedia.ProjectFolder=savedFolder;
   File.WriteAllText(Path.Combine(output,"verification.json"),JsonSerializer.Serialize(new{Passed=passed,Count=checks.Count,Checks=checks,Stats=stats,Ffmpeg=VideoExport.TryFindEncoder(AppContext.BaseDirectory,Environment.GetEnvironmentVariable("PATH"))},new JsonSerializerOptions{WriteIndented=true}));
  }
 }
 // ---- models
 static IEnumerable<(Point3D P,Vector3D N,double U,double V)> Verts(RecordedPlayers.Part p){var v=p.Vertices;for(var k=0;k<v.Length;k+=12)yield return(new(v[k],v[k+1],v[k+2]),new(v[k+3],v[k+4],v[k+5]),v[k+6],v[k+7]);}
 static bool Sound(RecordedPlayers.Part p)
 {
  var v=p.Vertices;if(v.Length==0||v.Length%12!=0||p.Indices.Length%3!=0||p.Indices.Any(i=>i<0||i>=v.Length/12)||v.Any(x=>!float.IsFinite(x)))return false;
  if(Verts(p).Any(x=>Math.Abs(x.N.Length-1)>1e-3))return false;
  // Every triangle is wound counter-clockwise about its outward (vertex) normal, so back-face culling keeps it.
  for(var t=0;t<p.Indices.Length;t+=3){Point3D P(int i)=>new(v[p.Indices[t+i]*12],v[p.Indices[t+i]*12+1],v[p.Indices[t+i]*12+2]);Vector3D N(int i)=>new(v[p.Indices[t+i]*12+3],v[p.Indices[t+i]*12+4],v[p.Indices[t+i]*12+5]);var f=Vector3D.CrossProduct(P(1)-P(0),P(2)-P(0));if(f.LengthSquared<1e-12)continue;if(Vector3D.DotProduct(f,N(0)+N(1)+N(2))<=0)return false;}
  return true;
 }
 static void ModelChecks()
 {
  foreach(var (id,aspect,minParts) in new[]{(ScreenSettings.Crt,4/3d,6),(ScreenSettings.Flat,16/9d,3),(ScreenSettings.Panel,16/9d,2)})
  {
   var m=ScreenModels.BuiltIn(id);Check(ReferenceEquals(m,ScreenModels.BuiltIn(id)),$"{id}: the model is built once and shared");
   Check(m.Parts.Length>=minParts&&m.Parts.All(Sound),$"{id}: {m.Parts.Length} parts of finite, indexed, outward-wound triangles");
   Check(m.ScreenParts.Length==1&&m.PartNames[m.ScreenParts[0]]=="Screen"&&Math.Abs(m.Aspect-aspect)<1e-9,$"{id}: one screen part, aspect {aspect:0.###}");
   var glass=Verts(m.Parts[m.ScreenParts[0]]).ToArray();
   Check(glass.Min(x=>x.U)==0&&glass.Max(x=>x.U)==1&&glass.Min(x=>x.V)==0&&glass.Max(x=>x.V)==1,$"{id}: the screen's UVs span the picture");
   Check(glass.Average(x=>x.N.X)>.9,$"{id}: the screen faces local +X");
   Check(glass.Where(x=>x.U==0).All(x=>x.P.Y<0)&&glass.Where(x=>x.U==1).All(x=>x.P.Y>0)&&glass.Where(x=>x.V==0).Min(x=>x.P.Z)>glass.Where(x=>x.V==1).Max(x=>x.P.Z),$"{id}: media reads left to right and top to bottom from the front (viewer's right is +Y)");
   var w=glass.Max(x=>x.P.Y)-glass.Min(x=>x.P.Y);var h=glass.Max(x=>x.P.Z)-glass.Min(x=>x.P.Z);Check(Math.Abs(w/h-aspect)<.02&&Math.Abs(m.WidthCm-w)<.5&&Math.Abs(m.HeightCm-h)<.5,$"{id}: the glass is {w:0.#} x {h:0.#} cm");
   stats[id+"Triangles"]=m.Parts.Sum(p=>p.Indices.Length/3);
  }
  var crt=ScreenModels.BuiltIn(ScreenSettings.Crt);var g=Verts(crt.Parts[3]).ToArray();var centre=g.OrderBy(x=>Math.Abs(x.U-.5)+Math.Abs(x.V-.5)).First();var corner=g.First(x=>x.U==0&&x.V==0);
  Check(centre.P.X-corner.P.X>2,"CRT: the tube glass is curved (its centre bulges 2.4 cm)");Check(crt.PartNames.SequenceEqual(["Cabinet","Back","Bezel","Screen","Buttons","Knobs"]),"CRT: cabinet, back, bezel, screen, buttons and knobs");
  Check(crt.Parts[4].Vertices.Length/12>=4*24&&crt.Parts[5].Vertices.Length/12>=2*48,"CRT: four buttons and two knobs");
  var all=crt.Parts.SelectMany(Verts).ToArray();Check(all.Min(x=>x.P.Z)==0&&all.Max(x=>x.P.Z)is >50 and <60&&all.Max(x=>x.P.Y)-all.Min(x=>x.P.Y) is >60 and <70,"CRT: a 64 cm wide, 54 cm tall set standing on its origin");
  Check(all.Where(x=>x.P.X<-20).Max(x=>Math.Abs(x.P.Y))<all.Where(x=>x.P.X>20).Max(x=>Math.Abs(x.P.Y)),"CRT: the cabinet tapers to the back");
  var panel=ScreenModels.BuiltIn(ScreenSettings.Panel).Parts.SelectMany(Verts).ToArray();Check(Math.Abs(panel.Min(x=>x.P.Z)+panel.Max(x=>x.P.Z))<1e-6,"Panel: centred on its origin (it floats)");
  Check(ScreenModels.PartId("material:Display")&&ScreenModels.PartId("part:3")&&!ScreenModels.PartId("part:03")&&!ScreenModels.PartId("part:-1")&&!ScreenModels.PartId("Display"),"Screen part ids are material:<name> or part:<n>");
 }
 // ---- the user's own model: a GLB written here (cabinet "Body" + a 1.6 x 0.9 m "Display" whose UVs run mirrored on purpose)
 internal static byte[] TestGlb(bool mirrorUv=true)
 {
  var pos=new List<float>();var nrm=new List<float>();var uv=new List<float>();var bodyIx=new List<ushort>();var dispIx=new List<ushort>();
  void Quad(List<ushort> ix,float[] a,float[] b,float[] c,float[] d,float[] n,float[][]? t=null){var s=(ushort)(pos.Count/3);foreach(var p in new[]{a,b,c,d}){pos.AddRange(p);nrm.AddRange(n);}foreach(var q in t??[[0,0],[1,0],[1,1],[0,1]])uv.AddRange(q);ix.AddRange([s,(ushort)(s+1),(ushort)(s+2),s,(ushort)(s+2),(ushort)(s+3)]);}
  float x0=-.85f,x1=.85f,y0=0,y1=1,z0=-.1f,z1=.5f;
  Quad(bodyIx,[x0,y0,z1],[x1,y0,z1],[x1,y1,z1],[x0,y1,z1],[0,0,1]);Quad(bodyIx,[x1,y0,z0],[x0,y0,z0],[x0,y1,z0],[x1,y1,z0],[0,0,-1]);
  Quad(bodyIx,[x1,y0,z1],[x1,y0,z0],[x1,y1,z0],[x1,y1,z1],[1,0,0]);Quad(bodyIx,[x0,y0,z0],[x0,y0,z1],[x0,y1,z1],[x0,y1,z0],[-1,0,0]);
  Quad(bodyIx,[x0,y1,z1],[x1,y1,z1],[x1,y1,z0],[x0,y1,z0],[0,1,0]);Quad(bodyIx,[x0,y0,z0],[x1,y0,z0],[x1,y0,z1],[x0,y0,z1],[0,-1,0]);
  // glTF +Z faces the viewer: u runs -X→+X unless mirrored, v runs top→bottom.
  float[][] t=mirrorUv?[[1,1],[0,1],[0,0],[1,0]]:[[0,1],[1,1],[1,0],[0,0]];Quad(dispIx,[-.8f,.05f,.51f],[.8f,.05f,.51f],[.8f,.95f,.51f],[-.8f,.95f,.51f],[0,0,1],t);
  var bin=new MemoryStream();void Put<T>(List<T> l,Action<BinaryWriter,T> w){using var bw=new BinaryWriter(bin,Encoding.UTF8,true);foreach(var x in l)w(bw,x);while(bin.Length%4!=0)bin.WriteByte(0);}
  var views=new JsonArray();var accessors=new JsonArray();
  void View(long offset,long length,int? target){var v=new JsonObject{["buffer"]=0,["byteOffset"]=offset,["byteLength"]=length};if(target is { } tg)v["target"]=tg;views.Add(v);}
  long o0=bin.Length;Put(pos,(w,x)=>w.Write(x));View(o0,pos.Count*4,34962);long o1=bin.Length;Put(nrm,(w,x)=>w.Write(x));View(o1,nrm.Count*4,34962);long o2=bin.Length;Put(uv,(w,x)=>w.Write(x));View(o2,uv.Count*4,34962);
  long o3=bin.Length;Put(bodyIx,(w,x)=>w.Write(x));View(o3,bodyIx.Count*2,34963);long o4=bin.Length;Put(dispIx,(w,x)=>w.Write(x));View(o4,dispIx.Count*2,34963);
  var count=pos.Count/3;var min=new JsonArray(x0,y0,z0);var max=new JsonArray(x1,y1,.51f);
  accessors.Add(new JsonObject{["bufferView"]=0,["componentType"]=5126,["count"]=count,["type"]="VEC3",["min"]=min,["max"]=max});accessors.Add(new JsonObject{["bufferView"]=1,["componentType"]=5126,["count"]=count,["type"]="VEC3"});accessors.Add(new JsonObject{["bufferView"]=2,["componentType"]=5126,["count"]=count,["type"]="VEC2"});
  accessors.Add(new JsonObject{["bufferView"]=3,["componentType"]=5123,["count"]=bodyIx.Count,["type"]="SCALAR"});accessors.Add(new JsonObject{["bufferView"]=4,["componentType"]=5123,["count"]=dispIx.Count,["type"]="SCALAR"});
  JsonObject Prim(int ix,int mat)=>new(){["attributes"]=new JsonObject{["POSITION"]=0,["NORMAL"]=1,["TEXCOORD_0"]=2},["indices"]=ix,["material"]=mat};
  var gltf=new JsonObject{["asset"]=new JsonObject{["version"]="2.0"},["scene"]=0,["scenes"]=new JsonArray(new JsonObject{["nodes"]=new JsonArray(0)}),["nodes"]=new JsonArray(new JsonObject{["mesh"]=0,["name"]="Monitor"}),
   ["meshes"]=new JsonArray(new JsonObject{["name"]="Monitor",["primitives"]=new JsonArray(Prim(3,0),Prim(4,1))}),
   ["materials"]=new JsonArray(new JsonObject{["name"]="Body",["pbrMetallicRoughness"]=new JsonObject{["baseColorFactor"]=new JsonArray(.2,.2,.22,1)}},new JsonObject{["name"]="Display",["pbrMetallicRoughness"]=new JsonObject{["baseColorFactor"]=new JsonArray(0,0,0,1)}}),
   ["buffers"]=new JsonArray(new JsonObject{["byteLength"]=bin.Length}),["bufferViews"]=views,["accessors"]=accessors};
  var json=Encoding.UTF8.GetBytes(gltf.ToJsonString());var jsonPad=(4-json.Length%4)%4;var binBytes=bin.ToArray();
  var glb=new MemoryStream();using(var w=new BinaryWriter(glb,Encoding.UTF8,true)){w.Write(0x46546C67u);w.Write(2u);w.Write((uint)(12+8+json.Length+jsonPad+8+binBytes.Length));w.Write((uint)(json.Length+jsonPad));w.Write(0x4E4F534Au);w.Write(json);for(var i=0;i<jsonPad;i++)w.Write((byte)' ');w.Write((uint)binBytes.Length);w.Write(0x004E4942u);w.Write(binBytes);}
  return glb.ToArray();
 }
 static void CustomModelChecks(string output)
 {
  var folder=Path.Combine(output,"model-project");Directory.CreateDirectory(folder);var source=Path.Combine(output,"monitor.glb");File.WriteAllBytes(source,TestGlb());
  var (rel,sha)=ScreenMedia.ImportModel(source,folder);Check(rel=="screen-models/"+sha+".glb"&&File.Exists(Path.Combine(folder,"screen-models",sha+".glb")),"Your model is copied next to the project as screen-models/<sha256>.glb");
  var path=ScreenMedia.Resolve(rel,sha,folder)!;var m=ScreenModels.LoadGlb(path,sha);
  Check(m.Materials.SequenceEqual(["Body","Display"])&&m.Parts.Length==2&&m.PartNames[1].StartsWith("Display · Monitor",StringComparison.Ordinal),"The model lists its materials and parts");
  Check(SceneObjectsPanel.GuessScreenPart(m)=="material:Display","A material named like a screen is chosen first");
  var bounds=m.Parts.SelectMany(Verts).ToArray();Check(Math.Abs(bounds.Min(x=>x.P.Z))<1e-3&&Math.Abs(bounds.Max(x=>x.P.Z)-100)<1e-3&&Math.Abs(bounds.Max(x=>x.P.X)+bounds.Min(x=>x.P.X))<1e-3,"glTF metres become native centimetres, Z up, pivot at the bottom centre");
  foreach(var id in new[]{"material:Display","part:1"})
  {
   var s=ScreenModels.Custom(m,sha,id);var glass=Verts(s.Parts[s.ScreenParts[0]]).ToArray();var right=Vector3D.CrossProduct(new Vector3D(0,0,1),s.Normal);
   Check(s.ScreenParts.SequenceEqual([1])&&Math.Abs(s.Aspect-16/9d)<.01&&Math.Abs(s.WidthCm-160)<.5&&Math.Abs(s.HeightCm-90)<.5,$"{id}: the screen is 160 x 90 cm (16:9) from its geometry");
   Check(Vector3D.DotProduct(s.Normal,new Vector3D(0,-1,0))>.99,$"{id}: it faces native -Y (glTF +Z)");
   var left=glass.OrderBy(x=>Vector3D.DotProduct((Vector3D)x.P,right)).First();var rightmost=glass.OrderBy(x=>Vector3D.DotProduct((Vector3D)x.P,right)).Last();var top=glass.OrderByDescending(x=>x.P.Z).First();
   Check(left.U==0&&rightmost.U==1&&top.V==0,$"{id}: mirrored UVs are turned so the media reads left to right, top down, from the front");
  }
  var straight=Path.Combine(output,"monitor-straight.glb");File.WriteAllBytes(straight,TestGlb(false));var (rel2,sha2)=ScreenMedia.ImportModel(straight,folder);var s2=ScreenModels.Custom(ScreenModels.LoadGlb(ScreenMedia.Resolve(rel2,sha2,folder)!,sha2),sha2,"material:Display");
  Check(Verts(s2.Parts[1]).Zip(Verts(ScreenModels.Custom(m,sha,"material:Display").Parts[1])).All(p=>Math.Abs(p.First.U-p.Second.U)<1e-6&&Math.Abs(p.First.V-p.Second.V)<1e-6),"Straight and mirrored UVs end up the same way round");
  Refuses(()=>ScreenModels.Custom(m,sha,"material:Nope"),"A screen part that is not in the model is refused");Refuses(()=>ScreenModels.LoadGlb(path,new string('0',64)),"A model whose bytes do not match its hash is refused");
  // Click-to-pick: rays from in front hit the display, from above the cabinet.
  var placed=SceneObjects.Local(new SceneObject{Kind="screen",X=500,Y=200,Z=10,Yaw=30,Screen=ScreenSettings.For(ScreenSettings.Custom)});var front=placed.Transform(new Point3D(0,-300,50));var at=placed.Transform(new Point3D(0,0,50));var ray=at-front;ray.Normalize();
  Check(SceneObjectsPanel.Raycast(m.Parts,placed,front,ray)==1,"Picking in the viewport: a ray at the screen picks the display part");
  var above=placed.Transform(new Point3D(0,0,300));var down=placed.Transform(new Point3D(0,0,0))-above;down.Normalize();Check(SceneObjectsPanel.Raycast(m.Parts,placed,above,down)==0,"Picking in the viewport: a ray at the top picks the cabinet");
  Check(SceneObjectsPanel.Raycast(m.Parts,placed,front,-ray)==-1,"Picking in the viewport: a ray away from the model picks nothing");
  ScreenMedia.ProjectFolder=folder;var custom=ScreenSettings.For(ScreenSettings.Custom) with{ModelFile=rel,ModelSha256=sha,ScreenPart="part:1"};Check(ScreenModels.For(custom).Problem is null&&ScreenModels.For(custom).Model.ScreenParts.SequenceEqual([1]),"A screen object uses its copied model");
  var gone=custom with{ModelFile="screen-models/"+new string('b',64)+".glb",ModelSha256=new string('b',64)};var fallback=ScreenModels.For(gone);Check(fallback.Problem is not null&&ReferenceEquals(fallback.Model,ScreenModels.BuiltIn(ScreenSettings.Flat)),"A missing own model shows the flat screen and says so");
  stats["CustomModelTriangles"]=m.Parts.Sum(p=>p.Indices.Length/3);
 }
 // ---- saving
 static readonly string[] HeadObjectFields=["Id","Name","Kind","Hidden","X","Y","Z","Yaw","Pitch","Roll","ScaleX","ScaleY","ScaleZ","Attachment","Player","Red","Green","Blue","Temperature","Intensity","RangeCm","RadiusCm","WidthCm","HeightCm","InnerCone","OuterCone","Shadows"];
 static void PersistenceChecks(string output)
 {
  var light=JsonNode.Parse(JsonSerializer.Serialize(new SceneObject{Name="Rim"}))!.AsObject();Check(light.Select(p=>p.Key).SequenceEqual(HeadObjectFields),"Lights and props save exactly the fields they saved before (no Screen, no IsLight)");
  var p=CineProject.CreateNew("Screens",new string('a',64),"",new DateTimeOffset(2026,11,7,0,0,0,TimeSpan.Zero));var empty=CineProjectStore.Serialize(p);
  p.SceneObjects=[new SceneObject{Name="Rim",X=5}];var withLight=CineProjectStore.Serialize(p);Check(!Encoding.UTF8.GetString(withLight).Contains("\"Screen\":",StringComparison.Ordinal)&&CineProjectStore.Serialize(CineProjectStore.Parse(withLight)).SequenceEqual(withLight),"A project with lights and no screens round-trips byte for byte");
  p.SceneObjects=null;Check(CineProjectStore.Serialize(p).SequenceEqual(empty),"Removing every object restores the empty project's bytes");
  // The user's own projects (copies) re-save to exactly their bytes.
  var mine=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),"VALORANT Movie Maker","Projects");var copies=Path.Combine(output,"user-project-copies");Directory.CreateDirectory(copies);int same=0,total=0;var differ=new JsonArray();
  if(Directory.Exists(mine))foreach(var file in Directory.GetFiles(mine,"*.mvmcine"))
  {
   var copy=Path.Combine(copies,Path.GetFileName(file));File.Copy(file,copy);var bytes=File.ReadAllBytes(copy);CineProject parsed;try{parsed=CineProjectStore.Parse(bytes);}catch(InvalidDataException){continue;}total++;
   var again=CineProjectStore.Serialize(parsed);if(again.SequenceEqual(bytes))same++;else differ.Add(Path.GetFileName(file));Check(!Encoding.UTF8.GetString(again).Contains("\"Screen\"",StringComparison.Ordinal),$"{Path.GetFileName(file)}: no screen field appears");
  }
  stats["UserProjectCopies"]=total;stats["UserProjectsByteIdentical"]=same;stats["UserProjectsDiffering"]=differ;Check(total==0||same==total,$"The user's {total} projects (copies) re-save byte for byte");
  // A screen round-trips; only what is set is written.
  var media="screen-media/"+new string('c',64)+".mp4";var screen=new SceneObject{Kind="screen",Name="CRT TV",Screen=ScreenSettings.For(ScreenSettings.Crt) with{Media=media,MediaSha256=new string('c',64),MediaName="clip.mp4",StartMs=12345,Speed=1.5,Fit=ScreenSettings.FillMode,Brightness=3,Audio=true,Volume=.5}};
  p.SceneObjects=[screen];var bytesWith=CineProjectStore.Serialize(p);var back=CineProjectStore.Parse(bytesWith);Check(back.SceneObjects![0]==screen,"A screen and all its settings survive save and reopen");
  var node=JsonNode.Parse(bytesWith)!["SceneObjects"]![0]!["Screen"]!.AsObject();Check(!node.ContainsKey("ModelFile")&&!node.ContainsKey("ScreenPart")&&!node.ContainsKey("IsImage")&&node["Media"]!.GetValue<string>()==media,"A built-in screen saves no model file or part");
  Check(CineProjectStore.Serialize(back).SequenceEqual(bytesWith),"A project with a screen re-saves byte for byte");
  void Bad(Func<ScreenSettings,ScreenSettings> f,string name)=>Refuses(()=>SceneObjects.Validate([screen with{Screen=f(screen.Screen!)}]),name);
  Bad(s=>s with{Media="C:/x/"+new string('c',64)+".mp4"},"Rooted media paths are refused");Bad(s=>s with{Media="screen-media/../"+new string('c',64)+".mp4"},"Media paths that escape the project are refused");
  Bad(s=>s with{Media="screen-media/"+new string('d',64)+".mp4"},"Media whose file name is not its hash is refused");Bad(s=>s with{Media="screen-media/"+new string('c',64)+".exe"},"Unknown media types are refused");
  Bad(s=>s with{MediaName=null},"Media without its name is refused");Bad(s=>s with{Model="hologram"},"Unknown screen models are refused");Bad(s=>s with{Model=ScreenSettings.Custom},"An own model without its file and part is refused");
  Bad(s=>s with{Speed=0},"Speed 0 is refused");Bad(s=>s with{Brightness=51},"Brightness above 50 is refused");Bad(s=>s with{Scanlines=1.5},"Scanlines above 1 are refused");Bad(s=>s with{Fit="zoom"},"Unknown fits are refused");Bad(s=>s with{StartMs=90_000_000},"A start more than a day away is refused");
  Refuses(()=>SceneObjects.Validate([screen with{Kind="point"}]),"Screen settings on a light are refused");Refuses(()=>SceneObjects.Validate([screen with{Screen=null}]),"A screen without settings is refused");
  Check(Enumerable.Range(0,20).Select(i=>screen with{Id=Guid.NewGuid().ToString("D")}).Concat(Enumerable.Range(0,16).Select(i=>new SceneObject{Name="L"})).ToArray() is var many&&Accepts(many),"Screens do not count against the 16-light budget");
  // Keys: on/off and brightness.
  var ed=new SceneKeyEditor();var on=ObjectKeyCatalog.Id(screen.Id,"screen-on");var bright=ObjectKeyCatalog.Id(screen.Id,"screen-brightness");ed.Put([(on,[1d]),(bright,[1d])],1000);ed.Put([(on,[0d]),(bright,[5d])],3000);ed.SetEase(bright,null,SceneKeyEase.Linear);ed.SetEase(on,null,SceneKeyEase.Linear);
  var baseline=new CompositionSettings{Objects=[screen]};ScreenSettings At(long t)=>ed.Animation.Sample(baseline,t).Objects![0].Screen!;
  Check(At(1500).On&&!At(2500).On&&At(3500) is {On:true},"Power keys switch the screen where the keyed value crosses one half (the base value outside the keys)");Check(Math.Abs(At(2000).Brightness-3)<1e-9,"Brightness keys interpolate");
  p.SceneKeys=ed.Export();var reopened=CineProjectStore.Parse(CineProjectStore.Serialize(p));Check(reopened.SceneKeys!.Count==2,"Screen keys save with the project");
  Check(SceneKeyCatalog.Find(on) is {Group:"Scene objects"}&&SceneKeyCatalog.Find(ObjectKeyCatalog.Id(screen.Id,"screen-glow")) is not null,"Screen power, brightness and CRT look are keyable channels");
 }
 static bool Accepts(SceneObject[] list){try{SceneObjects.Validate(list);return true;}catch(InvalidDataException){return false;}}
 // ---- media next to the project
 static void MediaChecks(string output)
 {
  var folder=Path.Combine(output,"media-project");Directory.CreateDirectory(folder);var image=Path.Combine(output,"poster.png");WritePng(image,Poster(200,100),200,100);var before=ProjectSession.Hash(image);
  var (rel,sha)=ScreenMedia.ImportMedia(image,folder);Check(rel==$"screen-media/{sha}.png"&&sha==before&&ProjectSession.Hash(image)==before,"Media is copied next to the project under its hash; the original is untouched");
  var again=ScreenMedia.ImportMedia(image,folder);Check(again==(rel,sha)&&Directory.GetFiles(Path.Combine(folder,"screen-media")).Length==1,"Adding the same media again reuses the copy");
  Check(ScreenMedia.Resolve(rel,sha,folder)==Path.Combine(folder,"screen-media",sha+".png"),"The copy resolves inside the project folder");
  Check(ScreenMedia.Resolve("../"+rel,sha,folder) is null&&ScreenMedia.Resolve(Path.Combine(folder,rel),sha,folder) is null&&ScreenMedia.Resolve("screen-media\\"+sha+".png",sha,folder) is null,"Escaping, rooted and backslash paths never resolve");
  Refuses(()=>ScreenMedia.ImportMedia(Path.Combine(output,"poster.txt").Also(f=>File.WriteAllText(f,"x")),folder),"Unsupported media types are refused");
  var other=Path.Combine(output,"other-project");var obj=new SceneObject{Kind="screen",Name="S",Screen=ScreenSettings.For(ScreenSettings.Flat) with{Media=rel,MediaSha256=sha,MediaName="poster.png"}};
  Check(ScreenMedia.CarryTo([obj],folder,other)==1&&ScreenMedia.Resolve(rel,sha,other) is not null&&ScreenMedia.CarryTo([obj],folder,other)==0,"Save as… carries the media into the new project folder once");
  // A changed copy no longer resolves: the screen shows the "media missing" card.
  ScreenMedia.ProjectFolder=other;var copy=ScreenMedia.Resolve(rel,sha)!;var s=obj.Screen!;
  var good=ScreenRuntime.Source(s,0,false);Check(good.Status.Contains("image",StringComparison.Ordinal)&&good.W==200&&good.H==100,"An image plays as a still");
  File.WriteAllBytes(copy,[..File.ReadAllBytes(copy),0]);File.SetLastWriteTimeUtc(copy,DateTime.UtcNow.AddMinutes(1));var bad=ScreenRuntime.Source(s,0,false);
  var none=ScreenRuntime.Source(s with{Media=null,MediaSha256=null,MediaName=null},0,false);
  Check(bad.Key=="missing"&&bad.Status.StartsWith("Media missing",StringComparison.Ordinal)&&none.Key=="none","A changed or missing file shows the 'media missing' card; no media shows 'no media'");
  var cardMissing=ScreenMedia.Placeholder(true);var cardNone=ScreenMedia.Placeholder(false);Check(!cardMissing.Px.SequenceEqual(cardNone.Px)&&cardMissing.Px.Where((b,i)=>i%4==2).Count(b=>b>200)>1000,"The two placeholder cards differ and are visibly bright (bars and caption)");
  WritePng(Path.Combine(output,"placeholder-missing.png"),cardMissing.Px,cardMissing.W,cardMissing.H);WritePng(Path.Combine(output,"placeholder-none.png"),cardNone.Px,cardNone.W,cardNone.H);
 }
 static T Also<T>(this T value,Action<T> act){act(value);return value;}
 internal static byte[] Poster(int w,int h){var p=new byte[w*h*4];for(var y=0;y<h;y++)for(var x=0;x<w;x++){var i=(y*w+x)*4;p[i]=(byte)(x*255/(w-1));p[i+1]=(byte)(y*255/(h-1));p[i+2]=(byte)(x<w/2?230:30);p[i+3]=255;}return p;}
 internal static void WritePng(string path,byte[] px,int w,int h){var b=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,px,w*4);var e=new PngBitmapEncoder();e.Frames.Add(BitmapFrame.Create(b));using var f=new FileStream(path,FileMode.CreateNew);e.Save(f);}
}
