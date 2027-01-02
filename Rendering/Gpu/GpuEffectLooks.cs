using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media.Media3D;
using OpenTK.Graphics.OpenGL4;

namespace ValorantMvm;

// Draws the ability parts that carry the game's own shader (NativeVfxGame.cs) into the same two pictures as the map's light sheets: their light
// and what still comes through. One draw per run of particles that share a look and a mesh. The picture is laid over the finished frame, or
// handed to the path tracer with the map's sheets.
sealed partial class GpuWorldRenderer
{
 sealed record EffectMesh(int VertexArray,int[] Buffers,int Indices);
 sealed record EffectBatch(EffectLooks.Look Look,EffectLooks.Program Program,SurfaceProgram Use,EffectMesh Mesh,int First,int Indices,int FromParticle,int Particles,int Primitive,bool Decal,bool Front,bool Mirrored,bool Flat,float Strength,int Values=-1);
 readonly Dictionary<string,int> effectProgramIds=new(StringComparer.Ordinal);readonly Dictionary<EffectLooks.Program,SurfaceProgram> effectPrograms=new(ReferenceEqualityComparer.Instance);
 readonly Dictionary<MapSurfaces.Picture,int> effectPictures=[];readonly Dictionary<EffectLooks.Look,int> effectValues=new(ReferenceEqualityComparer.Instance);readonly Dictionary<NativeVfx.MeshSection,EffectMesh> effectMeshes=new(ReferenceEqualityComparer.Instance);
 EffectMesh? effectSquare,effectLine;int effectParticles,effectPrimitives,effectFade,effectOwn;NativeVfx? effectBundle;IReadOnlyList<NativeVfxScene.Part> traceEffectParts=[];bool? effectsPossible;
 internal int LastEffectLookParts {get;private set;}internal int LastEffectLookDraws {get;private set;}
 // Asked before any part is made, so that a graphics driver that cannot run these shaders gets the older translation from the start.
 void EffectLooksReady(){if(effectsPossible is not null)return;GL.GetInteger(GetPName.MajorVersion,out int major);GL.GetInteger(GetPName.MinorVersion,out int minor);effectsPossible=major*10+minor>=43;if(effectsPossible==false)EffectLooks.Unsupported=true;}
 SurfaceProgram? EffectProgram(EffectLooks.Program p)
 {
  if(effectPrograms.TryGetValue(p,out var known))return known;
  try
  {
   var shader=new MapSurfaces.Shader("","",p.Buffers,p.Slots,p.Moves);if(!effectProgramIds.TryGetValue(p.Key,out var id)){id=LinkSurface(shader with{Vertex=EffectLooks.Text(p.VertexFile),Pixel=EffectLooks.Text(p.PixelFile)}).Id;effectProgramIds[p.Key]=id;}
   return effectPrograms[p]=new(id,shader,GL.GetUniformLocation(id,"uPixel"),GL.GetUniformLocation(id,"uTurned"),GL.GetUniformLocation(id,"uStrength"));
  }
  catch(Exception e)when(e is InvalidOperationException||LayerRows.Unreadable(e)){EffectLooks.Break(p,e.Message);return null;}
 }
 // Tries every shader and picture these parts need; false when one of them fell out, and the parts have to be made again without it.
 bool EffectLooksRun(IReadOnlyList<NativeVfxScene.Part> parts)
 {
  var before=EffectLooks.Broken.Count;if(parts.All(p=>p.Game is null))return true;EffectSetIs();
  foreach(var (look,way) in parts.Where(p=>p.Game is not null).Select(p=>(p.Game!.Look,p.Game.Way)).Distinct())
  {
   if(look.Ways[(int)way] is not { } program||EffectProgram(program) is null)continue;
   try{foreach(var picture in look.Pictures)if(!effectPictures.ContainsKey(picture))effectPictures[picture]=UploadSurfacePicture(picture,DecodeSurfacePicture(picture));}
   catch(Exception e)when(LayerRows.Unreadable(e)||e is NotSupportedException or ArgumentException){EffectLooks.Break(look,e.Message);}
  }
  return EffectLooks.Broken.Count==before;
 }
 // Parts made from this frame, made once more when the first try showed that this PC cannot draw one of their looks.
 IReadOnlyList<NativeVfxScene.Part> RunnableParts(Func<IReadOnlyList<NativeVfxScene.Part>> make){var parts=make();return EffectLooksRun(parts)?parts:make();}
 void EffectSetIs(){if(MatchEffects is { } now&&!ReferenceEquals(now,effectBundle)){DropEffectSet();effectBundle=now;}}
 // Looks only: whether the graphics card takes this program.
 internal bool Runs(EffectLooks.Program program){EffectLooksReady();return EffectProgram(program) is not null;}
 EffectMesh EffectMeshOf(float[]? corners,int[]? triangles)
 {
  var array=GL.GenVertexArray();GL.BindVertexArray(array);int own=GL.GenBuffer(),elements=GL.GenBuffer();GL.BindBuffer(BufferTarget.ArrayBuffer,own);if(corners is not null)GL.BufferData(BufferTarget.ArrayBuffer,corners.Length*4,corners,BufferUsageHint.StaticDraw);
  int at=0,location=0;foreach(var n in new[]{3,3,4,4,4,4}){GL.EnableVertexAttribArray(location);GL.VertexAttribPointer(location++,n,VertexAttribPointerType.Float,false,EffectLooks.CornerFloats*4,at*4);at+=n;}
  GL.BindBuffer(BufferTarget.ArrayBuffer,effectParticles);for(var k=0;k<10;k++){GL.EnableVertexAttribArray(location);GL.VertexAttribPointer(location,4,VertexAttribPointerType.Float,false,EffectLooks.ParticleFloats*4,k*16);GL.VertexAttribDivisor(location++,1);}
  GL.BindBuffer(BufferTarget.ElementArrayBuffer,elements);if(triangles is not null)GL.BufferData(BufferTarget.ElementArrayBuffer,triangles.Length*4,triangles,BufferUsageHint.StaticDraw);GL.BindVertexArray(0);return new(array,[own,elements],triangles?.Length??0);
 }
 // The square's u runs right and its v down; seen from its front its corners go round clockwise.
 static float[] SquareCorners()
 {
  var rows=new List<float>();foreach(var (x,y) in new[]{(0f,0f),(1f,0f),(1f,1f),(0f,1f)})rows.AddRange([x,y,0,1,0,0,0,0,1,1,x,y,x,y,1,1,1,1,0,0,0,0]);return [..rows];
 }
 internal static bool Mirrored(ReadOnlySpan<float> p)=>Vector3D.DotProduct(Vector3D.CrossProduct(new(p[0],p[1],p[2]),new(p[4],p[5],p[6])),new(p[8],p[9],p[10]))<0;
 List<EffectBatch> EffectBatches(IReadOnlyList<NativeVfxScene.Part> parts)
 {
  var batches=new List<EffectBatch>();EffectSetIs();
  if(effectParticles==0){effectParticles=GL.GenBuffer();effectPrimitives=GL.GenBuffer();effectFade=GL.GenBuffer();effectOwn=GL.GenBuffer();GL.BindBuffer(BufferTarget.UniformBuffer,effectFade);GL.BufferData(BufferTarget.UniformBuffer,SurfaceFadeRows*16,new float[SurfaceFadeRows*4].Select((_,i)=>i==1?1f:0f).ToArray(),BufferUsageHint.StaticDraw);}
  effectSquare??=EffectMeshOf(SquareCorners(),[0,1,2,0,2,3]);effectLine??=EffectMeshOf(null,null);GL.GetInteger(GetPName.UniformBufferOffsetAlignment,out int step);
  var particles=new List<float>();var primitives=new List<float>();var own=new List<float>();var corners=new List<float>();var triangles=new List<int>();NativeVfxScene.GamePart? last=null;var lastPrimitive=0;Matrix3D? lastOwner=null;
  // One thing's numbers serve all its parts, so they hold the farthest any of them reaches.
  var reaches=new Dictionary<Matrix3D,double>();foreach(var part in parts)if(part.Game is { } g)reaches[g.Owner]=Math.Max(reaches.GetValueOrDefault(g.Owner),g.Reach);
  foreach(var part in parts)
  {
   if(part.Game is not { } g||g.Look.Ways[(int)g.Way] is not { } program||EffectProgram(program) is not { } use)continue;var solid=g.Way is EffectLooks.Way.Mesh or EffectLooks.Way.Plain;var mirrored=solid&&Mirrored(g.Particle);var at=particles.Count/EffectLooks.ParticleFloats;particles.AddRange(g.Particle);LastEffectLookParts++;
   var placed=program.Buffers.Any(b=>b.Kind is MapSurfaces.Source.Primitive or MapSurfaces.Source.Indirect);
   if(batches.Count>0&&last is not null&&g.Corners is null&&last.Corners is null&&ReferenceEquals(last.Values,g.Values)&&ReferenceEquals(last.Look,g.Look)&&last.Way==g.Way&&ReferenceEquals(last.Section,g.Section)&&last.Decal==g.Decal&&last.Front==g.Front&&last.Strength==g.Strength&&batches[^1].Mirrored==mirrored&&(!placed||last.Owner==g.Owner))
   {batches[^1]=batches[^1] with{Particles=batches[^1].Particles+1};last=g;continue;}
   if(placed&&lastOwner!=g.Owner){while(primitives.Count*4%step!=0)primitives.Add(0);lastPrimitive=primitives.Count*4;lastOwner=g.Owner;primitives.AddRange(EffectPrimitive(g.Owner,reaches[g.Owner]));primitives.AddRange(IndirectAt(g.Owner));}
   var (mesh,first,count)=(effectSquare,0,6);
   var values=-1;if(g.Values is {Length:>0} numbers){while(own.Count*4%step!=0)own.Add(0);values=own.Count*4;own.AddRange(numbers);}
   if(g.Corners is not null){var from=corners.Count/EffectLooks.CornerFloats;first=triangles.Count;count=g.Triangles!.Length;corners.AddRange(g.Corners!);triangles.AddRange(g.Triangles.Select(t=>t+from));mesh=effectLine;}
   else if(g.Section is { } section){if(!effectMeshes.TryGetValue(section,out var found))effectMeshes[section]=found=EffectMeshOf(NativeVfxScene.GameCorners(section),section.Indices);(mesh,count)=(found,found.Indices);}
   batches.Add(new(g.Look,program,use,mesh,first,count,at,1,lastPrimitive,g.Decal,g.Front,mirrored,!solid||g.Corners is not null,g.Strength,values));last=g;
  }
  if(batches.Count==0)return batches;
  static void Stream<T>(BufferTarget target,int buffer,List<T> rows,int size) where T:struct{GL.BindBuffer(target,buffer);GL.BufferData(target,rows.Count*size,CollectionsMarshal.AsSpan(rows).ToArray(),BufferUsageHint.StreamDraw);}
  GL.BindVertexArray(0);Stream(BufferTarget.ArrayBuffer,effectParticles,particles,4);if(primitives.Count>0){while(primitives.Count*4%step!=0)primitives.Add(0);Stream(BufferTarget.UniformBuffer,effectPrimitives,primitives,4);}
  if(own.Count>0)Stream(BufferTarget.UniformBuffer,effectOwn,own,4);
  if(corners.Count>0){GL.BindVertexArray(effectLine.VertexArray);Stream(BufferTarget.ArrayBuffer,effectLine.Buffers[0],corners,4);Stream(BufferTarget.ElementArrayBuffer,effectLine.Buffers[1],triangles,4);GL.BindVertexArray(0);}
  // Pictures and numbers of a look are kept from its first use on.
  foreach(var look in batches.Select(b=>b.Look).Distinct())
  {
   foreach(var picture in look.Pictures)if(!effectPictures.ContainsKey(picture))effectPictures[picture]=UploadSurfacePicture(picture,DecodeSurfacePicture(picture));
   if(!effectValues.ContainsKey(look)){var id=GL.GenBuffer();GL.BindBuffer(BufferTarget.UniformBuffer,id);var values=look.Values.Length>0?look.Values:new float[4];GL.BufferData(BufferTarget.UniformBuffer,values.Length*4,values,BufferUsageHint.StaticDraw);effectValues[look]=id;}
  }
  return batches;
 }
 // What a shader may ask about the thing it belongs to: where the effect stands, how it is turned and how far it reaches.
 internal static float[] EffectPrimitive(Matrix3D owner,double reach)
 {
  double r=Math.Max(reach,1);return SurfacePrimitive(new(0,0,0,3,[owner.M11,owner.M12,owner.M13,owner.M21,owner.M22,owner.M23,owner.M31,owner.M32,owner.M33,owner.OffsetX,owner.OffsetY,owner.OffsetZ],new float[MapSurfaces.CustomValues],0,0,0,0),new("","",3,3,1,false,[-r,-r,-r],[r,r,r]));
 }
 // The map's kept light where a thing stands, without a direction: the first number of each colour times half the whole of the engine's flat part.
 readonly Dictionary<(int,int,int),float[]> effectLight=[];
 float[] IndirectAt(Matrix3D owner)
 {
  var rows=new float[SurfaceIndirectRows*4];if(volume is null)return rows;var key=((int)Math.Round(owner.OffsetX/50),(int)Math.Round(owner.OffsetY/50),(int)Math.Round(owner.OffsetZ/50));
  if(!effectLight.TryGetValue(key,out var sh)){if(effectLight.Count>4096)effectLight.Clear();effectLight[key]=sh=SampleVolume(key.Item1*50,-key.Item2*50,key.Item3*50+50);}
  var flat=(float)Math.Sqrt(Math.PI);for(var c=0;c<3;c++)rows[13*4+c]=Math.Max(sh[c]*flat,0);rows[13*4+3]=1;return rows;
 }
 static bool ReadsBehind(IReadOnlyList<MapSurfaces.Slot> slots)=>slots.Any(s=>s.Kind==MapSurfaces.Source.Behind);
 void DrawEffectBatches(List<EffectBatch> batches,int height)
 {
  EffectLooks.Look? lastLook=null;SurfaceProgram? lastUse=null;
  // Solid things first, with a depth of their own: they hide each other and what is see-through behind them.
  static bool Solid(EffectBatch b)=>b.Look.Blend==MapSurfaces.Blend.Solid&&!b.Decal;var solids=batches.Any(Solid);
  if(solids){batches=[..batches.Where(Solid),..batches.Where(b=>!Solid(b))];var hadSolids=surfaceSolids;surfaceSolids=true;GL.DepthMask(true);if(!hadSolids)GL.ClearBuffer(ClearBuffer.Depth,0,new float[]{0});GL.DepthFunc(DepthFunction.Gequal);}
  foreach(var b in batches)
  {
   if(solids){if(b.Decal)GL.Disable(EnableCap.DepthTest);else GL.Enable(EnableCap.DepthTest);GL.DepthMask(Solid(b));}
   if(!ReferenceEquals(lastUse,b.Use))GL.UseProgram(b.Use.Id);
   GL.Uniform4(b.Use.PixelLoc,(float)height,SurfaceNearCm,b.Look.HiddenBySolid&&!b.Decal&&!b.Front?1f:0f,SheetThrough(b.Look.Blend));SheetBlend(b.Look.Blend);
   // Light that is added gets weaker as a whole; a covering part loses cover below full strength and gains light above it.
   if(b.Use.StrengthLoc>=0){var s=b.Strength;var cover=Math.Min(s,1f);GL.Uniform2(b.Use.StrengthLoc,b.Look.Blend switch{MapSurfaces.Blend.Additive or MapSurfaces.Blend.Premultiplied=>s,MapSurfaces.Blend.Multiplied=>1f,_=>Math.Max(s,1f)},cover);}
   // A ground mark's box is drawn by its far sides, so it is there once whether the camera is outside or in it.
   if(!b.Decal&&(b.Look.TwoSided||b.Flat))GL.Disable(EnableCap.CullFace);else{GL.Enable(EnableCap.CullFace);GL.CullFace(b.Decal?TriangleFace.Front:TriangleFace.Back);}
   GL.FrontFace(b.Mirrored?FrontFaceDirection.Cw:FrontFaceDirection.Ccw);if(b.Use.TurnedLoc>=0)GL.Uniform1(b.Use.TurnedLoc,b.Mirrored||b.Flat?1:0);
   for(var k=0;k<b.Program.Buffers.Count;k++)
   {
    var wanted=b.Program.Buffers[k];var (buffer,at)=wanted.Kind switch{MapSurfaces.Source.View=>(surfaceView,0),MapSurfaces.Source.Fog=>(surfaceFog,0),MapSurfaces.Source.Primitive=>(effectPrimitives,b.Primitive),MapSurfaces.Source.Indirect=>(effectPrimitives,b.Primitive+SurfacePrimitiveRows*16),MapSurfaces.Source.Sun=>(surfaceLight,0),MapSurfaces.Source.Mirrored=>(surfaceLight,SurfaceSunRows*16),MapSurfaces.Source.Material=>b.Values>=0?(effectOwn,b.Values):(effectValues[b.Look],0),_=>(effectFade,0)};
    GL.BindBufferRange(BufferRangeTarget.UniformBuffer,k,buffer,at,wanted.Rows*16);
   }
   if(!ReferenceEquals(lastUse,b.Use)||!ReferenceEquals(lastLook,b.Look))for(var t=0;t<b.Program.Slots.Count;t++)
   {
    var slot=b.Program.Slots[t];GL.ActiveTexture(TextureUnit.Texture1+t);
    switch(slot.Kind)
    {
     case MapSurfaces.Source.Picture:GL.BindTexture(TextureTarget.Texture2D,effectPictures[b.Look.Pictures[slot.Picture]]);break;
     case MapSurfaces.Source.Around:GL.BindTexture(TextureTarget.TextureCubeMap,effectPictures[b.Look.Pictures[slot.Picture]]);break;
     case MapSurfaces.Source.SkyAround:GL.BindTexture(TextureTarget.TextureCubeMap,skyCubeTexture);break;
     case MapSurfaces.Source.Depth:GL.BindTexture(TextureTarget.Texture2D,surfaceDepthTex);break;
     case MapSurfaces.Source.Behind:GL.BindTexture(TextureTarget.Texture2D,surfaceBehindLightTex);break;
     case MapSurfaces.Source.NoVolumetricFog:GL.BindTexture(TextureTarget.Texture3D,surfaceNothing3D);break;
     case MapSurfaces.Source.NoiseVolume:GL.BindTexture(TextureTarget.Texture3D,surfaceNoise.Volume);break;
     case MapSurfaces.Source.NoiseFlat:GL.BindTexture(TextureTarget.Texture2D,surfaceNoise.Flat);break;
     default:GL.BindTexture(TextureTarget.Texture2D,surfaceNothing2D);break;
    }
   }
   GL.BindVertexArray(b.Mesh.VertexArray);GL.DrawElementsInstancedBaseInstance(PrimitiveType.Triangles,b.Indices,DrawElementsType.UnsignedInt,(IntPtr)(b.First*4),b.Particles,b.FromParticle);LastEffectLookDraws++;lastLook=b.Look;lastUse=b.Use;
  }
  if(solids){GL.Disable(EnableCap.DepthTest);GL.DepthMask(false);GL.DepthFunc(DepthFunction.Lequal);}
 }
 // The parts with the game's shader over the finished frame. A part fixed to the camera has nothing solid in front of it and no fog.
 void DrawEffectLooks(ReplayFrame frame,int width,int height,IReadOnlyList<NativeVfxScene.Part> own,bool pov)
 {
  if(layerMask is {Data:true}||activeDisplayMode!=ViewportDisplayMode.Lit)return;var environment=sceneComposition??RenderSettings.CompositionAt(frame.TimeMs);
  SheetLight(environment);LaySheets(frame.Camera,width,height,frame.TimeMs,!pov&&SourceFogEnabled&&sourceFog is not null&&!realmLightingForFrame?EnvironmentFog(environment,sourceFog):null,!pov,1,false,pov?[..own.Select(p=>NativeVfxScene.BeforeCamera(p,frame.Camera))]:own);
 }
 // Both kinds of parts from far to near: solid ones first, then each run of one kind in turn. Every run of the game's shaders costs a pass over
 // the whole picture, so beyond a few the older parts go first together.
 internal const int MostLookRuns=8;
 internal static List<List<NativeVfxScene.Part>> LookRuns(IReadOnlyList<NativeVfxScene.Part> parts)
 {
  static bool Older(NativeVfxScene.Part p)=>p.Game is null&&(p.Lit||p.Shell);static bool Own(NativeVfxScene.Part p)=>p.Game is {Decal:false,Look.Blend:MapSurfaces.Blend.Solid};
  var solid=parts.Where(Older).ToList();var own=parts.Where(Own).ToList();var runs=new List<List<NativeVfxScene.Part>>();if(solid.Count>0)runs.Add(solid);if(own.Count>0)runs.Add(own);var from=runs.Count;
  foreach(var p in parts)if(!Older(p)&&!Own(p)){if(runs.Count==from||runs[^1][0].Game is null!=(p.Game is null))runs.Add([]);runs[^1].Add(p);}
  if(runs.Skip(from).Count(r=>r[0].Game is not null)<=MostLookRuns)return runs;
  var rest=runs.Skip(from).SelectMany(r=>r).ToArray();runs.RemoveRange(from,runs.Count-from);runs.Add([..rest.Where(p=>p.Game is null)]);runs.Add([..rest.Where(p=>p.Game is not null)]);runs.RemoveAll(r=>r.Count==0);return runs;
 }
 void DrawVfxRuns(ReplayFrame frame,int width,int height,IReadOnlyList<NativeVfxScene.Part> parts,bool pov,Action classic)
 {foreach(var run in LookRuns(parts))if(run[0].Game is not null)DrawEffectLooks(frame,width,height,run,pov);else{classic();DrawNativeVfxParts(run);}}
 // What belongs to the loaded effect set. Programs stay: another match's agents use the same ones.
 void DropEffectSet()
 {
  foreach(var m in effectMeshes.Values){GL.DeleteVertexArray(m.VertexArray);foreach(var b in m.Buffers)GL.DeleteBuffer(b);}effectMeshes.Clear();foreach(var v in effectValues.Values)GL.DeleteBuffer(v);effectValues.Clear();foreach(var t in effectPictures.Values)GL.DeleteTexture(t);effectPictures.Clear();effectPrograms.Clear();
 }
 void DisposeEffectLooks()
 {
  DropEffectSet();effectBundle=null;foreach(var id in effectProgramIds.Values)GL.DeleteProgram(id);effectProgramIds.Clear();foreach(var m in new[]{effectSquare,effectLine})if(m is not null){GL.DeleteVertexArray(m.VertexArray);foreach(var b in m.Buffers)GL.DeleteBuffer(b);}effectSquare=effectLine=null;
  foreach(var b in new[]{effectParticles,effectPrimitives,effectFade,effectOwn})if(b!=0)GL.DeleteBuffer(b);effectParticles=effectPrimitives=effectFade=effectOwn=0;
 }
}
