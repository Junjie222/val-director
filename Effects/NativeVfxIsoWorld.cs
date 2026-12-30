using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using Vector3=System.Numerics.Vector3;
namespace ValorantMvm;

// Iso's arena, its covers, his shield and his orb from the effects prepared on this PC, for copies without the app's own Iso meshes
// (AbilityPresentation.IsoAssets). Native: the classes' mesh components with their transforms, the wall and shield frame meshes of the
// particle systems, material parameters and textures. The game's material graphs are not exported, so every material is one still picture
// or one plain colour made from its parameters; a material nothing can be read from (the additive fog ring) is left out. The arena, the
// covers and the frame are solid meshes drawn like the players, with real depth; the orb and the sparks are particles.
internal static partial class NativeVfxScene
{
 internal const string IsoShieldEffect="/Game/Characters/Sequoia/S0/Ability_E/WreckingBall/FXC_Sequoia_E_Shield",IsoWall="Wall Background",IsoFrame="FrameAll";
 internal static bool IsoKind(AbilityData.Object o)=>o.Kind is "iso_arena" or "iso_cover" or "iso_orb" or "iso_shield";
 // null = this recorded object of Iso can be drawn, else the reason (EffectCoverage).
 internal static string? WhyIsoNotDrawn(NativeVfx vfx,AbilityData.Object o)=>AbilityPresentation.IsoAssets||o.Kind switch
 {
  "iso_arena"=>IsoArenaParts(vfx,o.ClassPath).Length>0,"iso_cover"=>IsoCoverParts(vfx).Length>0,"iso_shield"=>IsoShieldParts(vfx).Length>0,
  _=>vfx.ActorFor(o.ClassPath) is { } orb&&orb.Components.Any(c=>IsoParticle(c)&&IsoShaped(vfx,c.Particle) is not null)
 }?null:EffectCoverage.NotInData;
 static bool IsoParticle(NativeVfx.Component c)=>c.Type=="ParticleSystemComponent"&&c.Visible;
 sealed class IsoSet
 {
  internal readonly object Gate=new();internal readonly Dictionary<string,RecordedPlayers.Part[]> Parts=new(StringComparer.Ordinal);
  internal readonly Dictionary<string,(Material Material,bool Translucent)?> Looks=new(StringComparer.Ordinal);internal readonly Dictionary<string,NativeVfx.ParticleSystemData?> Shaped=new(StringComparer.Ordinal);
 }
 static readonly ConditionalWeakTable<NativeVfx,IsoSet> isoSets=new();
 // A mesh or picture that is missing or unreadable leaves its own part out, never the frame.
 static bool IsoUnreadable(Exception e)=>e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or FormatException or NotSupportedException or ArgumentException or InvalidOperationException or IndexOutOfRangeException or SharpGLTF.Validation.ModelException;
 static RecordedPlayers.Part[] IsoKept(NativeVfx vfx,string key,Func<IEnumerable<RecordedPlayers.Part[]>> make)
 {
  var set=isoSets.GetOrCreateValue(vfx);
  lock(set.Gate){if(!set.Parts.TryGetValue(key,out var parts))set.Parts[key]=parts=[..make().SelectMany(p=>p)];return parts;}
 }
 internal static RecordedPlayers.Part[] IsoArenaParts(NativeVfx vfx,string classPath)=>IsoKept(vfx,"arena "+classPath,()=>vfx.ActorFor(classPath) is { } arena?arena.Components
  .Where(c=>c.Visible&&c.Type!="ParticleSystemComponent"&&c.Mesh is not null&&!c.Mesh.StartsWith("/Game/TEMPASSETS/",StringComparison.Ordinal)).Select(c=>IsoMesh(vfx,c.Mesh,c.Materials,IsoLocal(arena,c))):[]);
 internal static RecordedPlayers.Part[] IsoCoverParts(NativeVfx vfx)=>IsoKept(vfx,"cover",()=>vfx.ActorFor(IsoWallVfx) is { } wall?wall.Components
  .Where(IsoParticle).Select(c=>IsoEmitterMesh(vfx,c.Particle,IsoWall,IsoLocal(wall,c))):[]);
 // The frame about the wearer's feet, where the container puts it.
 internal static RecordedPlayers.Part[] IsoShieldParts(NativeVfx vfx)=>IsoKept(vfx,"shield",()=>IsoWorn(vfx).Select(h=>IsoEmitterMesh(vfx,h.Particle,IsoFrame,Trs(h.EmitterOffset,h.EmitterRotation,h.EmitterScale??new(1,1,1)))));
 static IEnumerable<NativeVfx.Hud> IsoWorn(NativeVfx vfx)=>vfx.ActorFor(IsoShieldEffect)?.HudParticles.Where(h=>h.Perspective=="3P")??[];
 static Matrix3D IsoLocal(NativeVfx.Actor actor,NativeVfx.Component c,int depth=0)
 {var m=Trs(c.Location,c.RotationDeg,c.Scale);if(depth<8&&c.Parent is { } p&&actor.Components.FirstOrDefault(x=>x.Name==p) is { } parent)m.Append(IsoLocal(actor,parent,depth+1));return m;}
 // The mesh of one emitter as its first particle stands a second after the start.
 static RecordedPlayers.Part[] IsoEmitterMesh(NativeVfx vfx,string? system,string emitter,Matrix3D at)
 {
  if(vfx.System(system) is not { } data)return [];var parts=new List<RecordedPlayers.Part>();
  foreach(var e in data.Emitters.Where(e=>e.Name==emitter&&e.Kind=="mesh"&&e.Mesh is not null))
  {
   NativeVfx.Particle? p;try{p=vfx.Evaluate(data with{Emitters=[e]},1,1).FirstOrDefault();}catch(Exception error)when(IsoUnreadable(error)){continue;}if(p is null)continue;
   var world=new Matrix3D();world.Scale(p.Size);world.Append(Trs((Vector3D)(p.Position+p.Drift),p.MeshRotationDeg,new(1,1,1)));world.Append(at);
   parts.AddRange(IsoMesh(vfx,e.Mesh,e.NamedMaterials??[],world,NativeVfx.Flag(NativeVfx.Field(e.TypeData,"properties").Source,"bOverrideMaterial",false)?e.Material:null));
  }
  return [..parts];
 }
 static RecordedPlayers.Part[] IsoMesh(NativeVfx vfx,string? path,string?[] materials,Matrix3D world,string? every=null)
 {
  NativeVfx.MeshData? mesh;try{mesh=vfx.Mesh(path);}catch(Exception error)when(IsoUnreadable(error)){return [];}if(mesh is null)return [];
  // A mesh squashed to a plane (the ground) has no inverse: it faces up.
  var normals=world;normals.OffsetX=normals.OffsetY=normals.OffsetZ=0;var flat=!normals.HasInverse;if(!flat){normals.Invert();normals=Transpose(normals);}var parts=new List<RecordedPlayers.Part>();
  foreach(var section in mesh.Sections)
  {
   var own=section.Slot<mesh.Slots.Length?mesh.Slots[section.Slot]:null;var material=section.Slot<materials.Length&&materials[section.Slot] is { } over?over:every??own;
   if(IsoLook(vfx,material) is not { } look)continue;var v=new float[section.Positions.Length*12];
   for(var i=0;i<section.Positions.Length;i++)
   {
    var p=world.Transform(section.Positions[i]);var n=flat?new Vector3D(0,0,1):normals.Transform(section.Normals[i]);if(n.LengthSquared>1e-12)n.Normalize();var k=i*12;
    v[k]=(float)p.X;v[k+1]=(float)p.Y;v[k+2]=(float)p.Z;v[k+3]=(float)n.X;v[k+4]=(float)n.Y;v[k+5]=(float)n.Z;v[k+6]=(float)section.Uvs[i].X;v[k+7]=(float)section.Uvs[i].Y;v[k+11]=-1;
   }
   parts.Add(new(Native(v),section.Indices,look.Material,true,look.Translucent,!look.Translucent));
  }
  return [..parts];
 }
 static (Material Material,bool Translucent)? IsoLook(NativeVfx vfx,string? path)
 {
  if(path is null||vfx.MaterialData(path) is not { } m)return null;var looks=isoSets.GetOrCreateValue(vfx).Looks;if(looks.TryGetValue(path,out var known))return known;
  (Material,bool)? look;try{look=IsoReadLook(vfx,m);}catch(Exception error)when(IsoUnreadable(error)){look=null;}
  looks[path]=look;return look;
 }
 static (Material,bool)? IsoReadLook(NativeVfx vfx,JsonElement m)
 {
  Vector3? Named(string name)=>NativeVfx.Color(m,name,out _) is { } c?new((float)c.X,(float)c.Y,(float)c.Z):null;Vector3? First(params string[] names)=>names.Select(Named).FirstOrDefault(c=>c is not null);
  string? Texture(string name,bool ending=false)
  {
   var all=NativeVfx.Field(m,"textures");if(!ending)return vfx.TexturePath(m,name);if(all.ValueKind!=JsonValueKind.Object)return null;
   foreach(var t in all.EnumerateObject())if(NativeVfx.Package(NativeVfx.Text(t.Value,"path"))?.EndsWith("/"+name,StringComparison.Ordinal)==true)return vfx.TexturePath(m,t.Name);return null;
  }
  (Material,bool) Lit(Brush brush,Vector3 light,bool textured,string role,float opacity=1,bool translucent=false){var material=new EmissiveMaterial(brush);material.Freeze();return(IsoNativeMaterials.Bind(material,new(light,textured,role,opacity,translucent)),translucent);}
  var blend=NativeVfx.Text(m,"blend")??"";if(blend.Contains("Additive",StringComparison.Ordinal)||blend.Contains("Modulate",StringComparison.Ordinal))return null;
  if(blend.Contains("Translucent",StringComparison.Ordinal))
  {
   // The shield's frame: its line mask in the frame's colour. The water: its colour at the opacity of its middle.
   if(Named("InnerFrameColor") is { } frame&&Texture("OpacityBig") is { } mask)
   {var (w,h,px)=IsoPixels(vfx,mask);for(var i=0;i<px.Length;i+=4){px[i+3]=(byte)Math.Round(.0722*px[i]+.7152*px[i+1]+.2126*px[i+2]);px[i]=px[i+1]=px[i+2]=255;}return Lit(IsoBrush(w,h,px),frame,true,"shield frame",1,true);}
   return Named("Water Color") is { } water?Lit(Brushes.White,water,true,"water",(float)Math.Clamp(NativeVfx.Scalar(m,"Center Opacity ","Center Opacity")??.5,0,1),true):null;
  }
  if(Named("Main Pattern Dark Color") is { } dark&&Named("Main Pattern Bright Color") is { } bright&&Named("Background Color") is { } ground&&Texture("SEQ_X_Floor",true) is { } floor)
  {
   // Packed masks: G is the ground's gradient, R x B the flower lines.
   var (w,h,px)=IsoPixels(vfx,floor);var (brush,scale)=IsoPainted(w,h,i=>Vector3.Lerp(Vector3.Lerp(dark,ground,px[i+1]/255f),bright,px[i+2]/255f*(px[i]/255f)));return Lit(brush,new(scale),true,"floor");
  }
  if(Named("Dark Color") is { } low&&Named("Bright Color") is { } high&&Texture("SEQ_Wall_Background_Patterns_T",true) is { } relief)
  {
   var (w,h,px)=IsoPixels(vfx,relief);const int size=1024;var strength=(float)Math.Clamp(NativeVfx.Scalar(m,"Background Emissive")??.6,0,1);
   var (brush,scale)=IsoPainted(size,size,i=>{var x=i/4%size*2*w/size%w;var y=i/4/size*2*h/size%h;return Vector3.Lerp(low,high,px[(y*w+x)*4+1]/255f)*strength;});return Lit(brush,new(scale),true,"wall");
  }
  if(Texture("Texture") is { } picture)
  {var (w,h,px)=IsoPixels(vfx,picture);for(var i=3;i<px.Length;i+=4)px[i]=255;return Lit(IsoBrush(w,h,px),NativeVfx.Scalar(m,"Gradients") is >0&&Named("Tint") is { } tint?tint:Vector3.One,true,"rock");}
  if(First("Radial Gradient Color","CurveColor1","Water Color","Color") is not { } plain)return null;
  return Lit(IsoPlain(plain),plain,false,"realm plain colour");
 }
 static Brush IsoPlain(Vector3 c){var brush=new SolidColorBrush(Color.FromScRgb(1,Math.Clamp(c.X,0,1),Math.Clamp(c.Y,0,1),Math.Clamp(c.Z,0,1)));brush.Freeze();return brush;}
 static (int W,int H,byte[] Bgra) IsoPixels(NativeVfx vfx,string path)
 {
  using var stream=vfx.OpenTexture(path);var source=new FormatConvertedBitmap(BitmapDecoder.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0],PixelFormats.Bgra32,null,0);
  if(source.PixelWidth>4096||source.PixelHeight>4096)throw new InvalidDataException("Iso's texture is too large.");var px=new byte[source.PixelWidth*source.PixelHeight*4];source.CopyPixels(px,source.PixelWidth*4,0);return(source.PixelWidth,source.PixelHeight,px);
 }
 static Brush IsoBrush(int w,int h,byte[] bgra){var bitmap=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,bgra,w*4);bitmap.Freeze();var brush=new ImageBrush(bitmap);brush.Freeze();return brush;}
 // Linear light painted into an sRGB picture; Scale brings back light above white. `at` gets the pixel's byte offset.
 static (Brush Brush,float Scale) IsoPainted(int w,int h,Func<int,Vector3> at)
 {
  var px=new byte[w*h*4];var scale=1f;for(var i=0;i<px.Length;i+=4){var c=at(i);scale=Math.Max(scale,Math.Max(c.X,Math.Max(c.Y,c.Z)));}
  var encode=new byte[4097];for(var i=0;i<encode.Length;i++){var c=i/4096d;encode[i]=(byte)Math.Round((c<=.0031308?12.92*c:1.055*Math.Pow(c,1/2.4)-.055)*255);}byte E(float v)=>encode[(int)Math.Round(Math.Clamp(v/scale,0,1)*4096)];
  for(var i=0;i<px.Length;i+=4){var c=at(i);px[i]=E(c.Z);px[i+1]=E(c.Y);px[i+2]=E(c.X);px[i+3]=255;}return(IsoBrush(w,h,px),scale);
 }
 // The sprites of a system whose own picture has a shape. The others get theirs from the unexported graph and would be plain cards.
 internal static NativeVfx.ParticleSystemData? IsoShaped(NativeVfx vfx,string? path)
 {
  if(vfx.System(path) is not { } system)return null;var kept=isoSets.GetOrCreateValue(vfx).Shaped;lock(kept)if(kept.TryGetValue(path!,out var known))return known;
  bool Shape(NativeVfx.Emitter e)
  {
   if(e.Kind!="sprite")return false;NativeVfx.Surface? s;try{s=vfx.SpriteSurfaceFor(e.Material);}catch(Exception error)when(IsoUnreadable(error)){return false;}
   if(s is null||s.TextureParameter.Length==0||s.TextureParameter.StartsWith("__referenced__",StringComparison.Ordinal))return false;int low=255,high=0;
   for(var i=0;i+3<s.Bgra.Length;i+=4){var v=s.LuminanceAlpha||s.Additive?Math.Max(s.Bgra[i],Math.Max(s.Bgra[i+1],s.Bgra[i+2]))*s.Bgra[i+3]/255:s.Bgra[i+3];low=Math.Min(low,v);high=Math.Max(high,v);}return low<32&&high>=64;
  }
  var shaped=system.Emitters.Where(Shape).ToArray();var result=shaped.Length==0?null:system with{Emitters=shaped};lock(kept)kept[path!]=result;return result;
 }
 // The player a recorded shield is on: alive, visible, and not the one the picture is seen through.
 static (int Player,PlayerSample Now)? IsoWearer(MatchData match,ReplayFrame frame,AbilityData.Object shield)
 {
  if(shield.ContextCharacterGuid==frame.PovCharacterGuid)return null;var player=match.IndexOfGuid(shield.ContextCharacterGuid);
  return player<0||frame.HidesPlayer(player)||match.Sample(player,frame.TimeMs) is not {Alive:true} now?null:(player,now);
 }
 // The particles of Iso's orb at its recorded place, and the sparks of his shield around its wearer.
 static void AddIsoWorld(List<Part> parts,NativeVfx vfx,AbilityData data,MatchData match,ReplayFrame frame,Point3D eye,ICollection<string>? notes)
 {
  if(AbilityPresentation.IsoAssets)return;var t=frame.TimeMs;bool On(string name)=>Environment.GetEnvironmentVariable(name)!="1";
  foreach(var o in data.At(t))
  {
   var age=(t-o.StartMs)/1000d;
   if(o.Kind=="iso_orb"&&On("MVM_ABILITY_ORBS_OFF")&&!frame.HidesPlayer(PlayerVisibility.OwnerOf(o))&&vfx.ActorFor(o.ClassPath) is { } orb)
    foreach(var c in orb.Components.Where(IsoParticle))
    {
     if(IsoShaped(vfx,c.Particle) is not { } system)continue;var m=IsoLocal(orb,c);m.Append(IsoAt(o.LocationCm,o.YawDeg));
     AddSystem(parts,vfx,system,new(_=>m,age,double.PositiveInfinity,o.ActorGuid,o.ClassPath+" / "+c.Name),eye,false,Ally(o,frame));notes?.Add($"{o.ClassPath} #{o.ActorGuid}: recorded place and time; sprites without a readable picture are left out");
    }
   if(o.Kind=="iso_shield"&&On("MVM_ABILITY_SHIELDS_OFF")&&IsoWearer(match,frame,o) is { } worn)
    foreach(var h in IsoWorn(vfx))
    {
     if(IsoShaped(vfx,h.Particle) is not { } system)continue;var local=Trs(h.EmitterOffset,h.EmitterRotation,h.EmitterScale??new(1,1,1));
     Matrix3D Follow(double s){var x=match.Sample(worn.Player,o.StartMs+(long)Math.Round(s*1000)) is {Alive:true} now?now:worn.Now;var r=x.NativeRootCm;var m=local;m.Append(IsoAt(new(r.X,r.Y,r.Z-RecordedSecondActor.CapsuleHalfHeightCm),x.ViewYawDeg));return m;}
     AddSystem(parts,vfx,system,new(Follow,age,double.PositiveInfinity,o.ActorGuid,IsoShieldEffect+" / player "+worn.Player),eye,false,AllyOf(match,worn.Player,frame));
    }
  }
 }
 // The frame of every shield a player wears now, for the depth-tested mesh path.
 internal static IEnumerable<RecordedPlayers.Instance> IsoShields(NativeVfx vfx,AbilityData data,ReplayFrame frame)
 {
  if(!data.At(frame.TimeMs).Any(x=>x.Kind=="iso_shield"))yield break;var parts=IsoShieldParts(vfx);if(parts.Length==0)yield break;var match=MatchData.LoadBundled();
  foreach(var o in data.At(frame.TimeMs).Where(x=>x.Kind=="iso_shield"))if(IsoWearer(match,frame,o) is { } worn)
  {var r=worn.Now.NativeRootCm;yield return new(o.ActorGuid,-1,new(r.X,r.Y,r.Z-RecordedSecondActor.CapsuleHalfHeightCm),worn.Now.ViewYawDeg,parts,parts.Length,0,o.ClassPath,"iso_shield_prepared_frame");}
 }
}
