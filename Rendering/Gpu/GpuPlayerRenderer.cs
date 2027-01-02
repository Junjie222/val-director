using System.Windows.Media.Media3D;
using OpenTK.Graphics.OpenGL4;
namespace ValorantMvm;

sealed partial class GpuWorldRenderer
{
 RecordedPlayers? recordedPlayers;
 internal bool PlayersEnabled=>recordedPlayers is not null&&Environment.GetEnvironmentVariable("MVM_PLAYERS_OFF")!="1";
 internal int LastPlayerBodiesDrawn {get;private set;}
 internal int LastPlayerGunsDrawn {get;private set;}
 internal IReadOnlyList<int> LastPlayerGuids {get;private set;}=[];
 internal int LastPlayerNativeCosmeticsDrawn {get;private set;}
 internal IReadOnlyList<string> LastPlayerNativeCosmeticKeys {get;private set;}=[];
 static bool PlayerGunsEnabled=>Environment.GetEnvironmentVariable("MVM_PLAYER_GUNS_OFF")!="1";
 internal RecordedPlayers? PlayerSource=>recordedPlayers;
 readonly Dictionary<(int Guid,int Part),PlayerGpu> playerGpu=[];
 readonly Dictionary<(Material Material,bool Blend,bool Opaque,bool Double,int Fade,string? Effect),GpuMaterial> playerMaterialVariants=[];
 readonly Dictionary<Material,(int Normal,int Mra)> characterMaterialTextures=new(ReferenceEqualityComparer.Instance);
 readonly Dictionary<int,(Point3D Root,float[] Sh)> playerVolumeSamples=[];
 internal int PlayerVolumeSearches {get;private set;}internal int PlayerBoundsBuilds {get;private set;}
 static readonly float[] playerNormalToWorld=[1,0,0,0,1,0,0,0,1];
 float[] PlayerVolume(RecordedPlayers.Instance player)
 {
  // Opaque and translucent parts use the same recovered lighting at the same
  // exact root. Avoid searching the complete light volume again for each part.
  if(playerVolumeSamples.TryGetValue(player.Guid,out var cached)&&cached.Root==player.Root)return cached.Sh;
  var sh=SampleVolume(player.Root.X,player.Root.Y,player.Root.Z+90);playerVolumeSamples[player.Guid]=(player.Root,sh);PlayerVolumeSearches++;return sh;
 }
 GpuMaterial CharacterMaterial(Material source,GpuMaterial result)
 {
  if(!CharacterMaterials.TryGet(source,out var optional)||optional is not { } surface)return result;
  if(!characterMaterialTextures.TryGetValue(source,out var textures))
  {
   textures=(surface.Normal is { } normal?BitmapTexture(normal):0,surface.Mra is { } mra?BitmapTexture(mra):0);characterMaterialTextures.Add(source,textures);ResetDrawState();
  }
  return result with{NormalMapped=textures.Normal!=0||result.NormalMapped,NormalTexture=textures.Normal!=0?textures.Normal:result.NormalTexture,MraTexture=textures.Mra!=0?textures.Mra:result.MraTexture};
 }
 sealed class PlayerGpu
 {
  internal required GpuMesh Mesh;internal required float[] Vertices;internal required int[] Indices;
  internal int VertexCapacity,IndexCapacity;
  internal float[]? BoundsVertices;internal Point3D BoundsRoot;internal double BoundsYaw;internal GpuBounds WorldBounds;
 }
 sealed record TranslucentDraw(GpuMesh Mesh,GpuBounds Bounds,RecordedPlayers.Instance? Player=null,int Group=LayerWorld);
 long playersTime=long.MinValue;int playersExclude=int.MinValue;bool playersStates,playersHip;IReadOnlyList<CineSkinOverride>? playersSkins;HiddenPlayers? playersHidden;int playersPovGuid=int.MinValue;IReadOnlyList<RecordedPlayers.Instance> sampledPlayers=[];
 internal void InitializePlayers(){if(RecordedPlayers.Available)recordedPlayers=RecordedPlayers.LoadBundled();}
 IReadOnlyList<RecordedPlayers.Instance> PlayersAt(ReplayFrame frame)
 {
  if(!PlayersEnabled)return [];
  var povGuid=frame.KeptGuid;
  if(playersTime!=frame.TimeMs||playersExclude!=frame.PovBodyGuid||playersStates!=AgentKitStates.Enabled||playersHip!=RecordedPlayers.ThirdPersonAdsOff||!ReferenceEquals(playersSkins,frame.WorldSkins)||!ReferenceEquals(playersHidden,frame.Hidden)||playersPovGuid!=povGuid)
  {
   playersTime=frame.TimeMs;playersExclude=frame.PovBodyGuid;playersStates=AgentKitStates.Enabled;playersHip=RecordedPlayers.ThirdPersonAdsOff;playersSkins=frame.WorldSkins;playersHidden=frame.Hidden;playersPovGuid=povGuid;
   IReadOnlySet<int>? skip=frame.Hidden is { } h?(povGuid>0?h.Indexes.Where(i=>h.GuidOf(i)!=povGuid).ToHashSet():h.Indexes):null;
   sampledPlayers=recordedPlayers!.Sample(frame.TimeMs,frame.PovBodyGuid,frame.WorldSkins,skip);BuildTogether(sampledPlayers.SelectMany(p=>p.Parts).Select(p=>p.Material));
  }
  // A free camera begins at the recording POV. Keep a body from enclosing the eye while
  // the camera is inside its capsule; re-evaluate at the same replay time while flying.
  var selected=frame.PovBodyGuid>0?sampledPlayers:sampledPlayers.Where(p=>!CameraInsidePlayer(p,frame.Camera)).ToArray();
  // Reyna's Empress Dismiss hides her from enemy viewers (AgentKitStates.VisibleTo).
  if(selected.Any(p=>p.Effect=="reyna_dismiss_hidden"))selected=selected.Where(p=>AgentKitStates.VisibleTo(p,frame)).ToArray();
  // Hidden players (PlayerVisibility.cs) leave with body, held weapon/ability and corpse; their own POV keeps them.
  if(frame.Hidden is not null)selected=selected.Where(p=>!frame.HidesPlayer(p.Player)).ToArray();
  // Authored actors (Scene objects > Actor) are drawn, shadowed and traced exactly as the recorded bodies.
  if(ActorsAt(frame) is {Count:>0} actors)selected=[..selected,..actors.Select(a=>a.Instance).Where(p=>frame.PovBodyGuid>0||!CameraInsidePlayer(p,frame.Camera))];
  // So is the spike where it lies or stands.
  if(SpikePresentation.World(frame) is { } spike)selected=[..selected,spike];
  // Offscreen acceptance can isolate a specific corpse from nearby living actors.
  return int.TryParse(Environment.GetEnvironmentVariable("MVM_PLAYERS_ONLY_GUID"),out var only)?selected.Where(p=>p.Guid==only).ToArray():selected;
 }
 internal static bool CameraInsidePlayer(RecordedPlayers.Instance player,CameraPose camera)
 {var dx=camera.X-player.Root.X;var dy=camera.Y-player.Root.Y;return dx*dx+dy*dy<=50*50&&camera.Z>=player.Root.Z-10&&camera.Z<=player.Root.Z+210;}
 GpuMaterial PlayerMaterial(RecordedPlayers.Part part,float opacity=1,string? effect=null)
 {
  var step=(int)Math.Round(Math.Clamp(opacity,0,1)*64);var key=(part.Material,part.Blend,part.OpaqueAlpha,part.DoubleSided,step,effect);
  if(playerMaterialVariants.TryGetValue(key,out var cached))return cached;
  var measureClock=FreecamMeasure.Active?System.Diagnostics.Stopwatch.StartNew():null;try{return PlayerMaterialCore(part,opacity,effect,key,step);}finally{if(measureClock is not null){FreecamMeasure.MaterialBuilds++;FreecamMeasure.MaterialMs+=measureClock.Elapsed.TotalMilliseconds;}}
 }
 GpuMaterial PlayerMaterialCore(RecordedPlayers.Part part,float opacity,string? effect,(Material Material,bool Blend,bool OpaqueAlpha,bool DoubleSided,int Step,string? Effect) key,int step)
 {
  var fade=step/64f;var known=materials.ContainsKey(part.Material);var material=CharacterMaterial(part.Material,MaterialFor(part.Material));var result=material with{A=material.A*fade,Blend=part.Blend||material.Blend||fade<1,OpaqueAlpha=(part.OpaqueAlpha||material.OpaqueAlpha)&&fade>=1};
  // Reyna Dismiss: the native 3P_Vampire_E_FX translation (GpuNativeFx.cs); without the native bundle, the older violet tint.
  if(effect=="reyna_dismiss"&&DismissFx() is not null)result=result with{Blend=true,OpaqueAlpha=false,Emissive=true,FxMode=1};
  else if(effect=="reyna_dismiss")result=result with{R=result.R*.78f,G=result.G*.42f,B=Math.Min(1f,result.B*1.05f+.12f),A=result.A*.36f,Blend=true,OpaqueAlpha=false};
  // Iso dissolves (GpuNativeFx.SetIsoDissolve): teleport to the arena, return from it, and the loser-kill corpse, each on its container's own
  // DissolveTimeline; the effect string carries the timeline age, quantised to 1/60 s.
  else if(NativeVfxScene.IsoDissolveEffect(effect) is { } iso&&NativeVfxScene.IsoDissolve(iso.Container) is not null)
   result=result with{Blend=true,OpaqueAlpha=false,FxMode=3,FxAge=iso.Age,FxMaterial=iso.Container};
  playerMaterialVariants.Add(key,result);if(!known)ResetDrawState();return result;
 }
 GpuMesh PlayerMesh(RecordedPlayers.Instance instance,int index)
 {
  var part=instance.Parts[index];var key=(instance.Guid,index);
  if(!playerGpu.TryGetValue(key,out var cached))
  {
   var vao=GL.GenVertexArray();var vbo=GL.GenBuffer();var ebo=GL.GenBuffer();GL.BindVertexArray(vao);GL.BindBuffer(BufferTarget.ArrayBuffer,vbo);GL.BufferData(BufferTarget.ArrayBuffer,part.Vertices.Length*sizeof(float),part.Vertices,BufferUsageHint.DynamicDraw);GL.BindBuffer(BufferTarget.ElementArrayBuffer,ebo);GL.BufferData(BufferTarget.ElementArrayBuffer,part.Indices.Length*sizeof(int),part.Indices,BufferUsageHint.StaticDraw);Attributes();GL.BindVertexArray(0);
   var mesh=new GpuMesh(vao,vbo,ebo,part.Indices.Length,PlayerMaterial(part,instance.Opacity,instance.Effect),part.DoubleSided,new(0,0,100,120,120,180,false));playerGpu.Add(key,cached=new(){Mesh=mesh,Vertices=part.Vertices,Indices=part.Indices,VertexCapacity=part.Vertices.Length,IndexCapacity=part.Indices.Length});
  }
  else
  {
   if(!ReferenceEquals(cached.Vertices,part.Vertices))
   {
    GL.BindBuffer(BufferTarget.ArrayBuffer,cached.Mesh.VertexBuffer);
    if(part.Vertices.Length<=cached.VertexCapacity)
    {
     // Orphan dynamic VBO before upload so the OpenGL driver never stalls waiting on the previous frame's draw.
     GL.BufferData(BufferTarget.ArrayBuffer,cached.VertexCapacity*sizeof(float),IntPtr.Zero,BufferUsageHint.DynamicDraw);
     GL.BufferSubData(BufferTarget.ArrayBuffer,IntPtr.Zero,part.Vertices.Length*sizeof(float),part.Vertices);
    }
    else{GL.BufferData(BufferTarget.ArrayBuffer,part.Vertices.Length*sizeof(float),part.Vertices,BufferUsageHint.DynamicDraw);cached.VertexCapacity=part.Vertices.Length;}
    cached.Vertices=part.Vertices;
   }
   if(!ReferenceEquals(cached.Indices,part.Indices))
   {
    GL.BindVertexArray(cached.Mesh.VertexArray);GL.BindBuffer(BufferTarget.ElementArrayBuffer,cached.Mesh.IndexBuffer);
    if(part.Indices.Length<=cached.IndexCapacity)GL.BufferSubData(BufferTarget.ElementArrayBuffer,IntPtr.Zero,part.Indices.Length*sizeof(int),part.Indices);
    else{GL.BufferData(BufferTarget.ElementArrayBuffer,part.Indices.Length*sizeof(int),part.Indices,BufferUsageHint.StaticDraw);cached.IndexCapacity=part.Indices.Length;}
    GL.BindVertexArray(0);cached.Indices=part.Indices;
   }
   cached.Mesh=cached.Mesh with{Indices=part.Indices.Length,Material=PlayerMaterial(part,instance.Opacity,instance.Effect),DoubleSided=part.DoubleSided};
  }
  return cached.Mesh;
 }
 static (float C,float S) PlayerAngle(RecordedPlayers.Instance player){var a=-player.Yaw*Math.PI/180;return((float)Math.Cos(a),(float)Math.Sin(a));}
 GpuBounds PlayerWorldBounds(RecordedPlayers.Instance player,int index)
 {
  var part=player.Parts[index];var cached=playerGpu[(player.Guid,index)];
  if(ReferenceEquals(cached.BoundsVertices,part.Vertices)&&cached.BoundsRoot==player.Root&&cached.BoundsYaw==player.Yaw)return cached.WorldBounds;
  var bounds=ComputePlayerWorldBounds(player,part);cached.BoundsVertices=part.Vertices;cached.BoundsRoot=player.Root;cached.BoundsYaw=player.Yaw;cached.WorldBounds=bounds;PlayerBoundsBuilds++;return bounds;
 }
 static GpuBounds ComputePlayerWorldBounds(RecordedPlayers.Instance player,RecordedPlayers.Part part)
 {
  if(part.Vertices.Length==0)return new(0,0,0,0,0,0,true);
  var (c,s)=PlayerAngle(player);double minX=double.PositiveInfinity,minY=minX,minZ=minX,maxX=double.NegativeInfinity,maxY=maxX,maxZ=maxX;
  for(var k=0;k<part.Vertices.Length;k+=12)
  {
   var x=c*part.Vertices[k]-s*part.Vertices[k+1]+player.Root.X;var y=s*part.Vertices[k]+c*part.Vertices[k+1]+player.Root.Y;var z=part.Vertices[k+2]+player.Root.Z;
   minX=Math.Min(minX,x);minY=Math.Min(minY,y);minZ=Math.Min(minZ,z);maxX=Math.Max(maxX,x);maxY=Math.Max(maxY,y);maxZ=Math.Max(maxZ,z);
  }
  return new((minX+maxX)*.5,(minY+maxY)*.5,(minZ+maxZ)*.5,(maxX-minX)*.5,(maxY-minY)*.5,(maxZ-minZ)*.5,false);
 }
 void UsePlayer(RecordedPlayers.Instance player)
 {
  var (c,s)=PlayerAngle(player);GL.Uniform1(actorEnabledLoc,1);GL.Uniform3(actorOriginLoc,(float)player.Root.X,(float)player.Root.Y,(float)player.Root.Z);GL.Uniform1(actorCosLoc,c);GL.Uniform1(actorSinLoc,s);
  if(SourceVolumeEnabled)UseVolume(PlayerVolume(player),playerNormalToWorld);
 }
 void ClearPlayer(){GL.Uniform1(actorEnabledLoc,0);if(volume is not null)GL.Uniform1(volumeLitLoc,0);}
 void DrawTranslucent(TranslucentDraw draw)
 {
  try{if(draw.Player is { } player)UsePlayer(player);else ClearPlayer();DrawMesh(draw.Mesh);}finally{ClearPlayer();}
 }
 void DrawPlayers(ReplayFrame frame,List<TranslucentDraw> translucent)
 {
  LastPlayerBodiesDrawn=LastPlayerGunsDrawn=LastPlayerNativeCosmeticsDrawn=0;LastPlayerGuids=[];LastPlayerNativeCosmeticKeys=[];SetFxTime(frame.TimeMs/1000d);var players=PlayersAt(frame);if(players.Count==0)return;
  var nativeKeys=new HashSet<string>(StringComparer.Ordinal);
  var guids=new List<int>();GL.UseProgram(program);ResetDrawState();GL.Uniform1(actorEnabledLoc,1);
  try
  {
   foreach(var player in players)
   {
    UsePlayer(player);
    for(var i=0;i<player.Parts.Count;i++){if(!PlayerGunsEnabled&&i>=player.BodyParts)continue;var mesh=PlayerMesh(player,i);if(mesh.Material.Blend)translucent.Add(new(mesh,PlayerWorldBounds(player,i),player,LayerPlayers));else DrawMesh(mesh);}
    LastPlayerBodiesDrawn++;if(PlayerGunsEnabled&&player.GunParts>0){LastPlayerGunsDrawn++;if(player.CosmeticStatus=="native carried cosmetic"){LastPlayerNativeCosmeticsDrawn++;if(player.CosmeticKey is { } key)nativeKeys.Add(key);}}guids.Add(player.Guid);
   }
  }
  finally{ClearPlayer();GL.DepthMask(true);ResetDrawState();}
  LastPlayerGuids=guids;LastPlayerNativeCosmeticKeys=nativeKeys.Order(StringComparer.Ordinal).ToArray();
 }
 // Called while the existing sun-shadow program and texture unit zero are bound.
 internal void DrawPlayerShadows(ReplayFrame frame,bool alphaOn)
 {
  foreach(var player in PlayersAt(frame).Where(p=>p.Effect!="reyna_dismiss"&&NativeVfxScene.IsoDissolveEffect(p.Effect) is null))
  {
   var (c,s)=PlayerAngle(player);GL.Uniform1(shActorEnabledLoc,1);GL.Uniform3(shActorOriginLoc,(float)player.Root.X,(float)player.Root.Y,(float)player.Root.Z);GL.Uniform1(shActorCosLoc,c);GL.Uniform1(shActorSinLoc,s);
   for(var i=0;i<player.Parts.Count;i++){if(!PlayerGunsEnabled&&i>=player.BodyParts)continue;var mesh=PlayerMesh(player,i);if(mesh.Material.Blend)continue;GL.Uniform1(shClipLoc,.01f);GL.Uniform1(shFlipVLoc,mesh.Material.FlipV?1:0);GL.Uniform1(shAlphaLoc,mesh.Material.A);GL.BindTexture(TextureTarget.Texture2D,mesh.Material.Texture);GL.BindVertexArray(mesh.VertexArray);GL.DrawElements(PrimitiveType.Triangles,mesh.Indices,DrawElementsType.UnsignedInt,0);LastShadowCastersDrawn++;}
  }
  GL.Uniform1(shActorEnabledLoc,0);
 }
 internal void DrawPlayerPrepass(ReplayFrame frame,bool alphaOn)
 {
  foreach(var player in PlayersAt(frame))
  {
   var (c,s)=PlayerAngle(player);GL.Uniform1(pActorEnabledLoc,1);GL.Uniform3(pActorOriginLoc,(float)player.Root.X,(float)player.Root.Y,(float)player.Root.Z);GL.Uniform1(pActorCosLoc,c);GL.Uniform1(pActorSinLoc,s);
   for(var i=0;i<player.Parts.Count;i++){if(!PlayerGunsEnabled&&i>=player.BodyParts)continue;var mesh=PlayerMesh(player,i);if(PrepassEligible(mesh,alphaOn))PrepassMesh(mesh,alphaOn);}
  }
  GL.Uniform1(pActorEnabledLoc,0);
 }
 // The path tracer receives the same skinned vertices, materials and attachment as raster preview/export.
 List<(float[],int[],GpuMaterial,bool)> PlayerTraceParts(ReplayFrame frame)
 {
  var parts=new List<(float[],int[],GpuMaterial,bool)>();var players=PlayersAt(frame);LastPlayerBodiesDrawn=players.Count;LastPlayerGunsDrawn=players.Count(x=>x.GunParts>0);LastPlayerGuids=players.Select(x=>x.Guid).ToArray();
  foreach(var player in players)
  {
   var (c,s)=PlayerAngle(player);foreach(var part in player.Parts.Take(PlayerGunsEnabled?player.Parts.Count:player.BodyParts))
   {
    var v=part.Vertices;var w=new float[v.Length];for(var k=0;k<v.Length;k+=12){var x=v[k];var y=v[k+1];var nx=v[k+3];var ny=v[k+4];w[k]=c*x-s*y+(float)player.Root.X;w[k+1]=s*x+c*y+(float)player.Root.Y;w[k+2]=v[k+2]+(float)player.Root.Z;w[k+3]=v[k+6];w[k+4]=c*nx-s*ny;w[k+5]=s*nx+c*ny;w[k+6]=v[k+5];w[k+7]=v[k+7];w[k+11]=-1;}
    parts.Add((w,part.Indices,PlayerMaterial(part,player.Opacity,player.Effect),part.DoubleSided));
   }
  }
  return parts;
 }
 // Builds the GPU materials (textures, variants) of prewarmed weapon cosmetics, `budget` per call and more while 25 ms have not passed (their pictures
 // are mostly decoded already, PreparedPictures), on the GL thread while the
 // Studio is idle, so playback does not build them (measured 90-160 ms each) the first time a skin appears. Returns false when none remain.
 internal bool PrewarmPlayerMaterials(int budget)
 {
  if(recordedPlayers is null)return false;var built=0;var clock=System.Diagnostics.Stopwatch.StartNew();
  foreach(var part in recordedPlayers.PrewarmedWeaponParts())
  {
   var key=(part.Material,part.Blend,part.OpaqueAlpha,part.DoubleSided,64,(string?)null);if(playerMaterialVariants.ContainsKey(key))continue;
   if(built>=budget&&clock.ElapsedMilliseconds>=25)return true;PlayerMaterial(part);built++;
  }
  return false;
 }
 internal void DisposePlayers()
 {
  foreach(var entry in playerGpu.Values){GL.DeleteVertexArray(entry.Mesh.VertexArray);GL.DeleteBuffer(entry.Mesh.VertexBuffer);GL.DeleteBuffer(entry.Mesh.IndexBuffer);}
  playerGpu.Clear();playerVolumeSamples.Clear();
  if(characterMaterialTextures.Count>0)
  {
   var textures=new HashSet<int>();
   foreach(var (normal,mra) in characterMaterialTextures.Values){if(normal!=0&&normal!=whiteTexture)textures.Add(normal);if(mra!=0&&mra!=whiteTexture)textures.Add(mra);}
   var anyResident=false;
   foreach(var tex in textures)if(handles.ContainsKey(tex)){anyResident=true;break;}
   if(anyResident)GL.Finish();
   foreach(var tex in textures)
   {
    if(handles.Remove(tex,out var handle))GL.Arb.MakeTextureHandleNonResident(handle);
    GL.DeleteTexture(tex);
    foreach(var k in bitmapTextures.Where(p=>p.Value==tex).Select(p=>p.Key).ToArray())bitmapTextures.Remove(k);
   }
   characterMaterialTextures.Clear();
  }
  playerMaterialVariants.Clear();
 }
}
