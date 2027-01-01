using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Media.Media3D;

namespace ValorantMvm;

// The game's own look of ability materials, with a made-up shader, picture and numbers: the list, its refusals, the team colours and the numbers
// a particle hands to its shader. CPU only; --gallery-ability-looks draws them.
static class AbilityLooksVerification
{
 static string Values(params float[] n){var b=new byte[n.Length*4];System.Buffer.BlockCopy(n,0,b,0,b.Length);return Convert.ToBase64String(b);}
 public static IReadOnlyList<string> Run()
 {
  var passed=new List<string>();void Check(bool ok,string name){if(!ok)throw new InvalidOperationException("Ability looks: "+name);passed.Add(name);}
  var folder=Path.Combine(Path.GetTempPath(),"mvm-looks-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
  try
  {
   string Put(string sub,string ending,string text){var bytes=Encoding.UTF8.GetBytes(text);var name=$"{sub}/{Convert.ToHexStringLower(SHA256.HashData(bytes))}{ending}";Directory.CreateDirectory(Path.Combine(folder,sub));File.WriteAllBytes(Path.Combine(folder,name),bytes);return name;}
   var vertex=Put("shaders",".vert","first");var pixel=Put("shaders",".frag","second");var picture=Put("textures",".png","picture");const string fire="/Game/Characters/Alpha/S0/VFX/MI_Fire";
   var list=JsonSerializer.SerializeToNode(new
   {
    schema=EffectLooks.Schema,
    programs=new[]{new{way="sprite",vertex,pixel,moves=true,buffers=new[]{new{block="vB0",kind="view",rows=93},new{block="pB2",kind="material",rows=1}},slots=new object[]{new{name="pt0_0",kind="picture",dimensions=2,picture=0},new{name="pt1_1",kind="depth",dimensions=2}}}},
    materials=new Dictionary<string,object>{[fire]=new{ways=new{sprite=0},blend="additive",two_sided=true,hidden_by_solid=true,values=Values(1,2,3,4),pictures=new[]{new{file=picture,srgb=true,across="mirror",down="clamp",nearest=false}},
     variants=new[]{new{parameter="TeamColor",colour=new[]{0d,1,0},values=Values(0,1,0,1)},new{parameter="TeamColor",colour=new[]{1d,0,0},values=Values(1,0,0,1)}}}}
   })!.AsObject();
   EffectLooks Read(JsonNode n){var looks=new EffectLooks();looks.Read(JsonDocument.Parse(n.ToJsonString()).RootElement,name=>Path.Combine(folder,name));return looks;}
   var read=Read(list);var look=read.For(fire,EffectLooks.Way.Sprite);
   Check(read.Count==1&&look is{Blend:MapSurfaces.Blend.Additive,TwoSided:true,HiddenBySolid:true}&&look.Values.SequenceEqual(new[]{1f,2,3,4})&&look.Pictures[0] is{Across:MapSurfaces.Edge.Mirror,Down:MapSurfaces.Edge.Clamp,Srgb:true},"a list is read as written");
   Check(read.For(fire,EffectLooks.Way.Mesh) is null&&!read.Has(fire,EffectLooks.Way.Trail)&&read.For("/Game/Other",EffectLooks.Way.Sprite) is null&&read.For(null,EffectLooks.Way.Sprite) is null,"a way or a material that is not in the list has no look");
   Check(NativeVfx.DepthOnly("/Game/Characters/Alpha/S0/VFX/Occluder")&&!NativeVfx.DepthOnly("/Game/Characters/Alpha/S0/VFX/Occluder_Glow")&&!NativeVfx.DepthOnly(fire)&&!NativeVfx.DepthOnly(null),"a material that only fills the depth is never a picture");
   Check(look!.Tinted("teamcolor",1,0,0).Values.SequenceEqual(new[]{1f,0,0,1})&&ReferenceEquals(look.Tinted("TeamColor",1,0,0),look.Tinted("TeamColor",1,0,0))&&ReferenceEquals(look.Tinted("TeamColor",.5,0,0),look),"a team colour takes its own numbers, once made, and an unknown one keeps the material's");
   var bare=new NativeVfx.Surface("made up","made up","BLEND_Translucent","MSM_Unlit",1,1,[255,255,255,255],1,1,new(1,1,1),false,"made up");
   NativeVfxScene.Part A(string name,MapSurfaces.Blend? blend,bool lit=false,bool decal=false)=>new([],[],bare,new(1,1,1),1,false,lit,"made up",name,0){Game=blend is { } b?new(look with{Blend=b},EffectLooks.Way.Mesh,null,null,null,new float[EffectLooks.ParticleFloats],Matrix3D.Identity,1,decal):null};
   var runs=GpuWorldRenderer.LookRuns([A("far glow",MapSurfaces.Blend.Additive),A("old smoke",null),A("ice",MapSurfaces.Blend.Solid),A("mark",MapSurfaces.Blend.Solid,decal:true),A("gadget",null,lit:true),A("near glow",MapSurfaces.Blend.Additive)]);
   Check(string.Join("|",runs.Select(r=>string.Join(",",r.Select(p=>p.Source))))=="gadget|ice|far glow|old smoke|mark,near glow","solid things come first, so they hide what is see-through behind them");
   Check(EffectLooks.Text(Path.Combine(folder,pixel))=="second","a shader is read by the name of its content");File.WriteAllText(Path.Combine(folder,pixel),"changed");
   var caught=false;try{EffectLooks.Text(Path.Combine(folder,pixel));}catch(Exception e)when(LayerRows.Unreadable(e)){caught=true;}Check(caught,"a shader whose text changed is refused");
   void Refuse(string what,Action<JsonObject,JsonObject> change){var other=JsonNode.Parse(list.ToJsonString())!.AsObject();change(other["programs"]![0]!.AsObject(),other["materials"]![fire]!.AsObject());try{Read(other);}catch(Exception e)when(LayerRows.Unreadable(e)){passed.Add("refused: "+what);return;}throw new InvalidOperationException("Ability looks: accepted "+what);}
   Refuse("a shader of another way",(p,m)=>p["way"]="mesh");Refuse("a file name that is not its content",(p,m)=>p["pixel"]="shaders/a.frag");Refuse("a file outside the set",(p,m)=>p["pixel"]="../"+pixel);Refuse("a picture that is not there",(p,m)=>m["pictures"]=new JsonArray());
   Refuse("a flat picture where six faces are read",(p,m)=>p["slots"]![0]!["kind"]="around");Refuse("six faces where a flat picture is read",(p,m)=>m["pictures"]![0]!["around"]=true);
   // A round picture of 4 pixels: the faces one after the other, each with its three sizes.
   byte[] Faces(uint side,uint sizes,int bytes){var head=new uint[37];head[0]=0x20534444;head[1]=124;head[3]=head[4]=side;head[7]=sizes;head[21]=0x30315844;head[32]=87;head[33]=3;head[34]=4;head[35]=1;var file=new byte[SurfaceAround.Head+bytes];System.Buffer.BlockCopy(head,0,file,0,SurfaceAround.Head);return file;}
   var (_,parts)=SurfaceAround.Read(Faces(4,3,6*84));Check(parts.Count==18&&parts[4] is{Face:1,Size:1,Side:2,Bytes:16}&&parts[4].At==SurfaceAround.Head+84+64,"the six faces of a round picture lie one after the other");
   foreach(var (side,sizes,bytes) in new(uint,uint,int)[]{(4,3,6*84-1),(4,3,6*84+1),(4,4,6*84),(0,1,0),(4,uint.MaxValue,0)}){var no=false;try{SurfaceAround.Read(Faces(side,sizes,bytes));}catch(InvalidDataException){no=true;}Check(no,$"a round picture that is not whole is refused ({side}, {sizes}, {bytes})");}
   var one=Faces(4,3,(4*2+2+1)*4);one[12]=2;one[136]=0;var (_,face)=SurfaceAround.Read(one,true);Check(SurfaceAround.Is(one)&&face.Count==3&&face[1] is{Side:2,High:1,Bytes:8}&&face[2] is{Side:1,High:1},"a flat picture with a wide range of light is one face, wide and high as it is");
   foreach(var (file,asked,what) in new[]{(one,false,"a flat picture where six faces belong"),(Faces(4,3,6*84),true,"six faces where a flat picture belongs")}){var no=false;try{SurfaceAround.Read(file,asked);}catch(InvalidDataException){no=true;}Check(no,"refused: "+what);}
   Refuse("too few numbers",(p,m)=>p["buffers"]![1]!["rows"]=2);Refuse("too few numbers for one team",(p,m)=>m["variants"]![1]!["values"]=Values());Refuse("a blend this program does not know",(p,m)=>m["blend"]="screen");Refuse("a slot this program cannot fill",(p,m)=>p["slots"]![1]!["kind"]="sceneColour");
   var again=JsonNode.Parse(list.ToJsonString())!;again["schema"]="mvm-effect-looks-9";var newer=false;try{Read(again);}catch(Exception e)when(LayerRows.Unreadable(e)){newer=true;}Check(newer,"a list of another version is refused");
   using(EffectLooks.Classic())Check(!EffectLooks.On,"what is held in the hands uses the older translation");Check(EffectLooks.On,"and only there");
   var broken=read.For(fire,EffectLooks.Way.Sprite)!.Ways[0]!;EffectLooks.Break(broken,"made up");Check(read.For(fire,EffectLooks.Way.Sprite) is null&&read.Has(fire,EffectLooks.Way.Sprite),"a shader the graphics card does not take gives way to the older translation");
   // One particle of a made-up system: 30 wide, 20 high, red, halfway through its life, going up.
   string Const(params double[] v)=>$"{{\"Table\":{{\"Values\":[{string.Join(",",v.Select(x=>x.ToString("R",System.Globalization.CultureInfo.InvariantCulture)))}],\"Op\":1,\"EntryCount\":1,\"EntryStride\":{v.Length}}}}}";string Module(string type,string props)=>$"{{\"type\":\"ParticleModule{type}\",\"properties\":{{{props}}}}}";
   var system=NativeVfx.Synthetic("/Verification/Look","[{\"emitter\":\"One\",\"required\":{\"type\":\"ParticleModuleRequired\",\"properties\":{\"bUseLocalSpace\":true,\"EmitterDuration\":4.0,\"EmitterLoops\":1}},\"spawn\":{\"type\":\"ParticleModuleSpawn\",\"properties\":{\"Rate\":"+Const(0)+",\"BurstList\":[{\"Count\":1,\"CountLow\":-1,\"Time\":0.0}]}},\"typedata\":null,\"modules\":["+
    Module("Lifetime","\"Lifetime\":"+Const(2))+","+Module("Velocity","\"StartVelocity\":"+Const(0,0,10))+","+Module("Size","\"StartSize\":"+Const(30,20,1))+","+Module("Color","\"StartColor\":"+Const(1,0,0)+",\"StartAlpha\":"+Const(.5))+"]}]");
   var set=Encoding.UTF8.GetBytes("{\"schema\":\"mvm-native-vfx-1\",\"actors\":{},\"particles\":{},\"materials\":{},\"meshes\":{},\"looks\":{\"schema\":\"of a later version\"}}");File.WriteAllBytes(Path.Combine(folder,"native-vfx.json"),set);
   var particle=new NativeVfx([new EffectSets.Source(folder,"native-vfx.json",Convert.ToHexStringLower(SHA256.HashData(set)),"Alpha","++Ares-Core+release-13.11")]).Evaluate(system,1,7).Single();passed.Add("an effect set whose looks cannot be read keeps its effects");var turned=new Matrix3D(0,1,0,0,-1,0,0,0,0,0,1,0,5,6,7,1);var n=NativeVfxScene.ParticleNumbers(particle,Matrix3D.Identity,turned,new(1,2,3),15,30,20);
   Check(n.Length==EffectLooks.ParticleFloats&&n[12]==1&&n[13]==0&&Math.Abs(n[15]-.5)<1e-6&&n[16]==1&&n[20]==1&&n[23]==15&&n[24]==30&&n[25]==20&&Math.Abs(n[26]-.5)<.02&&Math.Abs(n[30]-1)<1e-6&&Math.Abs(n[31]-10)<1e-4&&n[32]==1&&n[34]==0,"a particle hands over its colour, size, age and speed in the shader's order");
   Check(GpuWorldRenderer.Mirrored(NativeVfxScene.ParticleNumbers(particle,new Matrix3D(-1,0,0,0,0,1,0,0,0,0,1,0,0,0,0,1),turned,default,1,1,1))&&!GpuWorldRenderer.Mirrored(n),"a mirrored particle says so");
   // The engine's noise, read the way the game's shaders read it: never past 1, the same again after 15 steps, 0 at every point of the grid.
   var noise=EngineNoise.Volume();
   double Noise(double x,double y,double z)
   {
    double Part(double v)=>(v/15-Math.Floor(v/15))*15;double[] at=[Part(x),Part(y),Part(z)],p=[..at.Select(v=>{var f=v-Math.Floor(v);return Math.Floor(v)+f*f*f*(f*(f*6-15)+10);})];var sum=new double[4];
    for(var k=0;k<8;k++){double share=1;int[] g=new int[3];for(var a=0;a<3;a++){var low=Math.Min((int)Math.Floor(p[a]),14);var f=p[a]-low;var up=(k>>a&1)==1;g[a]=low+(up?1:0);share*=up?f:1-f;}var o=((g[2]*16+g[1])*16+g[0])*4;for(var c=0;c<4;c++)sum[c]+=share*noise[o+c]/255.0;}
    return at[0]*(sum[0]*512/255-1)+at[1]*(sum[1]*512/255-1)+at[2]*(sum[2]*512/255-1)-(sum[3]*255-127);
   }
   var numbers=new Random(3);var most=0.0;var spread=0.0;for(var k=0;k<4000;k++){double x=numbers.NextDouble()*15,y=numbers.NextDouble()*15,z=numbers.NextDouble()*15;var v=Noise(x,y,z);most=Math.Max(most,Math.Abs(v));spread+=v*v/4000;if(Math.Abs(v-Noise(x+15,y,z-15))>1e-3)most=99;}
   Check(noise.Length==16*16*16*4&&most is >.5 and <1.1&&spread is >.02 and <.2,"the noise volume reads as the engine's noise");Check(Math.Abs(Noise(3,7,14))<1e-3&&Math.Abs(Noise(14.9999999,2.5,3.5)-Noise(.0000001,2.5,3.5))<1e-3,"the noise has no seam where it starts again");
   Check(EngineNoise.Flat() is{Length:128*128*4} flat&&flat.Chunk(4).All(q=>q[3]==255&&q.Take(3).Count(v=>v==136)==1),"every direction of the flat noise points to an edge");
   // Fine slopes are a part of the language some graphics drivers only allow when it is asked for.
   bool Own(string blend,string picture){using var made=JsonDocument.Parse($$"""{"blend":"EBlendMode::{{blend}}","textures":{"{{picture}}":{"file":"textures/a.png"} } }""");return NativeVfx.OwnColours(made.RootElement);}
   Check(Own("BLEND_Opaque","Albedo")&&Own("BLEND_Masked","Albedo")&&!Own("BLEND_Translucent","Albedo")&&!Own("BLEND_Opaque","MRAE"),"a solid thing with a colour picture of its own takes no other colour as its tint");
   const string plain="#version 430 core\nvoid main(){}";Check(GpuWorldRenderer.WithSlopes(plain)==plain&&GpuWorldRenderer.WithSlopes(plain.Replace("{}","{dFdxCoarse(1.0);}")).StartsWith("#version 430 core\n#extension GL_ARB_derivative_control",StringComparison.Ordinal),"a shader that measures slopes asks for them");
   return passed;
  }
  finally{Directory.Delete(folder,true);}
 }
}
