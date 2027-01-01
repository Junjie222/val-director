using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Media.Media3D;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Desktop;

namespace ValorantMvm;

// Light glows, water and mist of a map, with made-up shaders, meshes and numbers. Run: the list and the numbers the shaders are fed.
// --verify-map-surfaces <new.json>: one sheet before and one behind a solid box, drawn on the graphics card.
static class MapSurfacesVerification
{
 const string Vertex="""
  #version 430 core
  #define F(x) uintBitsToFloat(x)
  layout(std140) uniform vB0{uvec4 vcb0[93];};layout(std140) uniform vB1{uvec4 vcb1[51];};uniform samplerBuffer vt1_x;layout(location=0) in vec4 a_0;out vec4 way0;
  void main(){vec3 p=F(vcb1[2].xyz)*a_0.x+F(vcb1[3].xyz)*a_0.y+F(vcb1[4].xyz)*a_0.z+F(vcb1[5].xyz)+F(vcb0[92].xyz);way0=vec4(texelFetch(vt1_x,gl_VertexID).xy,0.0,0.0);
   gl_Position=F(vcb0[0])*p.x+F(vcb0[1])*p.y+F(vcb0[2])*p.z+F(vcb0[3]);}
  """;
 // Colour of the look times the first own number of the placement. A look whose second row is 1 shows the distance of the solid world behind it.
 const string Pixel="""
  #version 430 core
  #define F(x) uintBitsToFloat(x)
  layout(std140) uniform pB0{uvec4 pcb0[153];};layout(std140) uniform pB1{uvec4 pcb1[51];};layout(std140) uniform pB2{uvec4 pcb2[2];};uniform sampler2D pt0_0,pt1_1;in vec4 way0;uniform vec4 uPixel;uniform sampler2D uScene;layout(location=0) out vec4 result;layout(location=1) out vec4 through;
  void main(){result=F(pcb2[0])*texture(pt0_0,way0.xy)*F(pcb1[39].x);
   if(F(pcb2[1].x)>0.5){vec2 at=vec2(gl_FragCoord.x,uPixel.x-gl_FragCoord.y)*F(pcb0[145].zw);float z=textureLod(pt1_1,at,0.0).r;float cm=1.0/(z*F(pcb0[87].z)-F(pcb0[87].w));result=vec4(abs(cm-F(pcb2[1].y))<3.0?vec3(0.0,1.0,0.0):vec3(1.0,0.0,0.0),1.0);}
   through=uPixel.w>1.5?vec4(result.rgb,1.0):vec4(uPixel.w>0.5?1.0:1.0-clamp(result.a,0.0,1.0));
   if(uPixel.z>0.5&&texelFetch(uScene,ivec2(gl_FragCoord.x,uPixel.x-gl_FragCoord.y),0).r>uPixel.y*gl_FragCoord.w)discard;}
  """;
 static object Put(string folder,string name,byte[] bytes){File.WriteAllBytes(Path.Combine(folder,name),bytes);return Convert.ToHexStringLower(SHA256.HashData(bytes));}
 static string Text(params float[] rows){var b=new byte[rows.Length*4];System.Buffer.BlockCopy(rows,0,b,0,b.Length);return Convert.ToBase64String(b);}
 // A flat square in the game's XZ plane, -1..1, facing the game's +Y.
 static byte[] Square()
 {
  var bytes=new List<byte>();foreach(var (x,z,u,v) in new[]{(-1f,-1f,0f,1f),(1f,-1f,1f,1f),(1f,1f,1f,0f),(-1f,1f,0f,0f)})foreach(var n in new[]{x,0,z,1,0,0,0,1,0,1,u,v})bytes.AddRange(BitConverter.GetBytes(n));
  foreach(var i in new uint[]{0,1,2,0,2,3})bytes.AddRange(BitConverter.GetBytes(i));return [..bytes];
 }
 static byte[] Dot(){var image=System.Windows.Media.Imaging.BitmapSource.Create(1,1,96,96,System.Windows.Media.PixelFormats.Bgra32,null,new byte[]{255,255,255,255},4);var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));using var s=new MemoryStream();encoder.Save(s);return s.ToArray();}
 static JsonObject List(string folder)
 {
  object[] placed(params (int Look,double X,double Y,double Z,double Wide,double High)[] rows)=>[..rows.Select(r=>new{look=r.Look,mesh=0,first=0,count=6,matrix=new[]{r.Wide,0,0,0,1,0,0,0,r.High,r.X,r.Y,r.Z},values=new double[MapSurfaces.CustomValues].Select((_,i)=>i==0?1.0:0).ToArray(),order=0,sort_offset=0.0,nearest=0.0,farthest=0.0})];
  object look(string blend,params float[] values)=>new{name="sheet",shader=0,blend,two_sided=true,hidden_by_solid=true,values=Text(values),pictures=new[]{new{file="dot.png",sha256=Put(folder,"dot.png",Dot()),srgb=true,clamp_u=true,clamp_v=true,nearest=false}}};
  return JsonSerializer.SerializeToNode(new
  {
   schema=MapSurfaces.Schema,codename="Test",
   shaders=new[]{new{vertex="a.vert",vertex_sha256=Put(folder,"a.vert",Encoding.UTF8.GetBytes(Vertex)),pixel="a.frag",pixel_sha256=Put(folder,"a.frag",Encoding.UTF8.GetBytes(Pixel)),moves=false,
    buffers=new[]{new{block="vB0",kind="view",rows=93},new{block="vB1",kind="primitive",rows=51},new{block="pB0",kind="view",rows=153},new{block="pB1",kind="primitive",rows=51},new{block="pB2",kind="material",rows=2}},
    slots=new object[]{new{name="vt1_x",kind="textureCoordinates",dimensions=1},new{name="pt0_0",kind="picture",picture=0,dimensions=2},new{name="pt1_1",kind="depth",dimensions=2}}}},
   looks=new[]{look("additive",4,0,0,0,0,0,0,0),look("translucent",0,0,2,.5f,0,0,0,0),look("premultiplied",0,0,0,0,1,350,0,0),look("multiplied",.2f,1.5f,.2f,1,0,0,0,0)},
   meshes=new[]{new{file="square.bin",sha256=Put(folder,"square.bin",Square()),vertices=4,indices=6,coordinate_sets=1,colours=false,low=new[]{-1.0,0,-1},high=new[]{1.0,0,1}}},
   // The box stands at X -85..85, Y -10..50 of the game (its front at 50) and Z 0..100; the camera looks at it from Y 400.
   draws=placed((0,40,100,75,15,10),(1,110,-60,30,60,15),(2,-50,100,75,10,10),(3,-130,100,30,10,10))
  })!.AsObject();
 }
 static MapSurfaces Read(JsonNode list,string folder)=>MapSurfaces.Read(Encoding.UTF8.GetBytes(list.ToJsonString()),folder,"Test");
 public static IReadOnlyList<string> Run()
 {
  var passed=new List<string>();void Check(bool ok,string name){if(!ok)throw new InvalidOperationException("Map surfaces: "+name);passed.Add(name);}
  var folder=Path.Combine(Path.GetTempPath(),"mvm-surfaces-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
  try
  {
   var list=List(folder);var read=Read(list,folder);Check(read.Shaders.Count==1&&read.Looks.Count==4&&read.Draws.Count==4&&read.Looks[1].Blend==MapSurfaces.Blend.Translucent,"a list is read as written");
   var (corners,triangles)=MapSurfaces.Geometry(read.Meshes[0]);Check(corners.Length==4*read.Meshes[0].Stride&&triangles.SequenceEqual(new uint[]{0,1,2,0,2,3}),"a mesh keeps its corners and triangles");
   void Refuse(string what,Action<JsonObject> change){var other=JsonNode.Parse(list.ToJsonString())!.AsObject();change(other);try{Read(other,folder);}catch(Exception e)when(LayerRows.Unreadable(e)){passed.Add("refused: "+what);return;}throw new InvalidOperationException("Map surfaces: accepted "+what);}
   Refuse("another map",o=>o["codename"]="Other");Refuse("a slot of a kind this program does not know",o=>o["shaders"]![0]!["slots"]![2]!["kind"]="sceneColour");Refuse("a buffer fed from a picture",o=>o["shaders"]![0]!["buffers"]![0]!["kind"]="depth");
   Refuse("a shader whose text changed",o=>o["shaders"]![0]!["pixel_sha256"]=new string('0',64));Refuse("too few shader values",o=>o["looks"]![0]!["values"]=Text(1,1,1,1));Refuse("a missing picture",o=>o["looks"]![0]!["pictures"]=new JsonArray());
   Refuse("a file outside the map's folder",o=>o["meshes"]![0]!["file"]="../square.bin");Refuse("triangles outside the mesh",o=>o["draws"]![0]!["count"]=9);Refuse("a blend this program does not know",o=>o["looks"]![0]!["blend"]="screen");
   // What the shaders are told puts a point of the world on the pixel where this program itself shows it.
   var pose=new CameraPose(120,-340,95,72,-14,0,83);int w=640,h=360;var view=GpuWorldRenderer.SurfaceView(pose,w,h,0);var place=new Point3D(410,520,60);
   var game=new[]{place.X,-place.Y,place.Z};var at=Enumerable.Range(0,3).Select(i=>game[i]+view[92*4+i]).ToArray();var clip=Enumerable.Range(0,4).Select(c=>at[0]*view[c]+at[1]*view[4+c]+at[2]*view[8+c]+view[12+c]).ToArray();
   var shown=PlayerTagsOverlay.Project(pose,w,h,place)!.Value;double px=(clip[0]/clip[3]*.5+.5)*w,py=(.5-clip[1]/clip[3]*.5)*h;Check(clip[3]>0&&Math.Abs(px-shown.X)<.01&&Math.Abs(py-shown.Y)<.01,$"a point lies where the program shows it ({px:0.00},{py:0.00} and {shown.X:0.00},{shown.Y:0.00})");
   Check(Math.Abs(clip[2]/clip[3]-GpuWorldRenderer.SurfaceNearCm/clip[3])<1e-6&&Math.Abs(1/(clip[2]/clip[3]*view[87*4+2]-view[87*4+3])-clip[3])<.1,"depth is nearest distance over distance, and the shader's own way back gives the distance");
   var home=Enumerable.Range(0,4).Select(c=>game[0]*view[80+c]+game[1]*view[84+c]+game[2]*view[88+c]+view[92+c]).ToArray();Check(home.Zip(clip).All(p=>Math.Abs(p.First-p.Second)<.02),"a place counted from the world's origin lands on the same pixel");
   var seen=Enumerable.Range(0,3).Select(c=>at[0]*view[112+c]+at[1]*view[116+c]+at[2]*view[120+c]).ToArray();var again=Enumerable.Range(0,3).Select(c=>seen[0]*view[128+c]+seen[1]*view[132+c]+seen[2]*view[136+c]).ToArray();Check(Math.Abs(seen[2]-clip[3])<.01&&again.Zip(at).All(p=>Math.Abs(p.First-p.Second)<.02),"the camera's axes work both ways");
   var from=Enumerable.Range(0,4).Select(c=>shown.X*view[240+c]+shown.Y*view[244+c]+clip[2]/clip[3]*view[248+c]+view[252+c]).ToArray();Check(Enumerable.Range(0,3).All(i=>Math.Abs(from[i]/from[3]-at[i])<.1),"a pixel and its depth lead back to the point: the way a mark on the ground finds where it lies");
   var square=read.Meshes[0];var near=read.Draws[0];Check(GpuWorldRenderer.SurfacePrimitive(near,square) is var own&&own[23*4+1]==100&&Math.Abs(own[23*4+3]-Math.Sqrt(15*15+10*10))<1e-3&&Math.Abs(own[22*4]-1/15f)<1e-6&&BitConverter.SingleToUInt32Bits(own[0])==0x8000u&&own[25*4+2]==1&&own[29*4]==-1&&own[30*4+2]==1,"a placement carries its place, its size and its own numbers");
   Check(Math.Abs(own[6*4]*(40+15)+own[9*4]-1)<1e-4&&Math.Abs(own[8*4+2]*(75+10)+own[9*4+2]-1)<1e-4,"a placement knows the way back into its mesh");
   var turned=near with{Matrix=[-1,0,0,0,1,0,0,0,1,0,0,0]};Check((BitConverter.SingleToUInt32Bits(GpuWorldRenderer.SurfacePrimitive(turned,square)[0])&0x40)!=0,"a mirrored placement says so");
   Check(GpuWorldRenderer.SurfaceShown(new(0,0,0),5,new(100,0,0),0,99)==false&&GpuWorldRenderer.SurfaceShown(new(0,0,0),5,new(100,0,0),0,101)&&!GpuWorldRenderer.SurfaceShown(new(0,0,0),5,new(100,0,0),150,0),"a surface has the distances the game draws it at");
   var clear=GpuWorldRenderer.SurfaceFog(null,0);var fog=GpuWorldRenderer.SurfaceFog(new(10,200,.75,300,50,(0,0,0),(0,0,0),"",""){InscatteringLinear=(.1f,.2f,.3f)},50);Check(clear[15]==1&&clear[4]==0&&fog[15]==.25f&&Math.Abs(fog[4]-.01)<1e-6&&fog[7]==300&&fog[14]==.3f,"no fog hides nothing, and the map's fog keeps its numbers");
   return passed;
  }
  finally{Directory.Delete(folder,true);}
 }
 internal static void RunGpu(string output)
 {
  output=Path.GetFullPath(output);if(File.Exists(output))throw new IOException("Result file must be new.");var folder=Path.Combine(Path.GetTempPath(),"mvm-surfaces-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
  var checks=new List<object>();var good=true;void Check(bool ok,string name){checks.Add(new{Passed=ok,Name=name});good&=ok;}
  try
  {
   var scenePath=Path.Combine(folder,"box.glb");File.WriteAllBytes(scenePath,ScreenPropsVerification.TestGlb());var scene=GltfScene.Load(scenePath,100,null,null);
   using var context=new NativeWindow(new NativeWindowSettings{StartVisible=false,StartFocused=false,ClientSize=new Vector2i(16,16),API=ContextAPI.OpenGL,APIVersion=new Version(4,6),Profile=ContextProfile.Core,Flags=ContextFlags.ForwardCompatible});context.MakeCurrent();
   var renderer=GpuWorldRenderer.ForMapPreview(scene);renderer.Initialize();const int w=640,h=360;
   var yaw=new[]{0,90,180,270}.First(y=>NativeStage.CameraBasis(new(0,0,0,CameraMath.Wrap(y),0,0,60)).Forward.Y>.99);var pose=new CameraPose(0,-400,50,CameraMath.Wrap(yaw),0,0,60);
   var before=MapRasterPreview.Draw(renderer,pose,w,h);renderer.LoadSurfaces(Read(List(folder),folder));
   var after=MapRasterPreview.Draw(renderer,pose,w,h);Check(renderer.LastMapSurfacesDrawn==4,$"all four sheets are drawn ({renderer.LastMapSurfacesDrawn})");
   int At(double x,double y,double z){var p=PlayerTagsOverlay.Project(pose,w,h,new Point3D(x,y,z))!.Value;return ((int)p.Y*w+(int)p.X)*4;}
   string Show(int i)=>$"{before[i+2]},{before[i+1]},{before[i]} -> {after[i+2]},{after[i+1]},{after[i]}";
   var glow=At(40,-100,75);Check(after[glow+2]>before[glow+2]+60&&after[glow+2]>2*after[glow],"a red light sheet lights the box behind it: "+Show(glow));
   var mirrored=At(-40,-100,25);Check(before.AsSpan(mirrored,3).SequenceEqual(after.AsSpan(mirrored,3)),"nothing changes on the other side: "+Show(mirrored));
   var hidden=At(70,-50,30);Check(before.AsSpan(hidden,3).SequenceEqual(after.AsSpan(hidden,3)),"the box hides the sheet behind it: "+Show(hidden));
   var beside=At(140,60,30);Check(after[beside]>after[beside+2]+15,"the same sheet shows beside the box: "+Show(beside));
   var distance=At(-50,-100,75);Check(after[distance+1]>after[distance+2]+60,"a sheet reads the distance of the solid world behind it: "+Show(distance));
   var tinted=At(-130,-100,30);Check(after[tinted+2]<before[tinted+2]-20&&after[tinted+1]>before[tinted+1]+5&&after[tinted]<before[tinted]-20,"a sheet that multiplies dims red and blue and brightens green: "+Show(tinted));
   Check(after.SequenceEqual(MapRasterPreview.Draw(renderer,pose,w,h)),"drawing again gives the same picture");
   Environment.SetEnvironmentVariable("MVM_MAP_SURFACES_OFF","1");try{Check(before.SequenceEqual(MapRasterPreview.Draw(renderer,pose,w,h)),"switched off, the picture is the one without them");}finally{Environment.SetEnvironmentVariable("MVM_MAP_SURFACES_OFF",null);}
   var error=GL.GetError();Check(error==ErrorCode.NoError,"no graphics error is left behind: "+error);
   foreach(var (name,px) in new[]{("before",before),("after",after)}){var image=System.Windows.Media.Imaging.BitmapSource.Create(w,h,96,96,System.Windows.Media.PixelFormats.Bgr32,null,px,w*4);var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));using var file=File.Create(Path.ChangeExtension(output,name+".png"));encoder.Save(file);}
  }
  finally{Directory.Delete(folder,true);File.WriteAllText(output,JsonSerializer.Serialize(new{Passed=good,Checks=checks},new JsonSerializerOptions{WriteIndented=true}));}
  if(!good)throw new InvalidOperationException("Map surfaces: a check failed; see "+output);
 }
}
