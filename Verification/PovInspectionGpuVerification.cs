using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Actual native studio captures at CPU-verified recorded fixtures. This runner is invoked
// exclusively by the GPU audit process; it never substitutes authored inspection poses.
internal static class PovInspectionGpuVerification
{
 const int Width=640,Height=360,ExpectedRoutes=23;
 const string DefaultCpuReport=@"inspection-audit\cpu-motion-r5\verification.json";
 const string CircleKey="3edcba769f808f6c4dd9";
 static readonly CompositionSettings Neutral=new(){PreviewEnabled=false,TracedPreview=false};
 static readonly JsonSerializerOptions Json=new(){WriteIndented=true};
 sealed record Check(string Name,bool Passed);
 sealed record Tile(string Label,byte[] Pixels);
 sealed record Delta(int ChangedPixels,int LowerHalfChangedPixels,double MeanAbsoluteChannelDifference);
 sealed record Fixture(string Package,int Player,int Actor,long Time,long Next,long Effect,long Start,long End,JsonElement Cpu);
 sealed record Captured(ReplayFrame Frame,PovRigAnimation.PoseInfo Info,double ViewmodelFov,string PoseSha256,int Vertices,int Triangles,byte[] Pixels,CosmeticBinding Binding);
 sealed class EnvironmentValue(string name,string? value):IDisposable
 {
  readonly string? previous=Environment.GetEnvironmentVariable(name);
  internal void Apply()=>Environment.SetEnvironmentVariable(name,value);
  public void Dispose()=>Environment.SetEnvironmentVariable(name,previous);
 }
 sealed class Audit(string root,string cpuFile)
 {
  internal readonly List<Check> Checks=[];internal readonly List<object> Rows=[],CircleRows=[];internal readonly List<string> ContactSheets=[];
  internal bool Complete,CosmeticRecoilEnabled;internal string? Failure,Gpu,SceneSha256,CosmeticManifestSha256;
  internal void Check(bool condition,string label)=>Checks.Add(new(label,condition));
  internal void Require(bool condition,string label){Check(condition,label);if(!condition)throw new InvalidDataException(label);}
  internal void Save()=>WriteJson(Path.Combine(root,"inspection-gpu-verification.json"),new{Passed=Complete&&Failure is null&&Rows.Count==ExpectedRoutes&&CircleRows.Count==4&&Checks.All(c=>c.Passed),Complete,Failure,Gpu,SceneSha256,CosmeticManifestSha256,Width,Height,ExpectedPoseRoutes=ExpectedRoutes,ActualPoseRoutes=Rows.Count,CpuReport=cpuFile,CpuReportSha256=File.Exists(cpuFile)?ProjectSession.Hash(cpuFile):null,PovManifestSha256=PovRigAnimation.ManifestSha256,InspectionDataSha256=RecordedInspections.DataSha256,WeaponStateDataSha256=RecordedWeaponState.DataSha256,SourceReplaySha256=ReplayClip.ExpectedReplaySha256,MatchDataSha256=MatchData.MatchDataSha256,TracksSha256=MatchData.TracksSha256,CosmeticRecoilEnabled,Composition=Neutral,Flags=Flags(),Checks,Rows,Circle=CircleRows,ContactSheets,
   Scope="Actual offscreen native studio GPU readback at all 23 CPU-verified recorded inspection package fixtures. Each route captures its real player/weapon/time, +5ms, and inspection-disabled controls at both times. Signed on-minus-off image changes isolate inspection contribution from ordinary camera/world motion. Native source clips, sections, material bindings, first-person FOV and recorded actor identity are retained. Local montage playheads, Fan resume/queue/speed, TimeModifier, shader graph parity and comparison with game pixels remain unverified; phase and interruption blending are explicitly reconstructed. Circle hip compatibility is a separately labeled index-only rendering adjustment, including82 source-pinned Root-weighted upright-post triangles outside inspections; settled ADS uses the native recorded Reflex accessory and source visibility gate."});
 }
 static Dictionary<string,string?> Flags()=>new[]{"MVM_PROFILE_GPU_VIEWMODEL","MVM_GL_46","MVM_GPU_EXPORT_SSAA","MVM_RENDER_NO_VIEWMODEL","MVM_PROFILE_HIDE_VIEWMODEL","MVM_PROFILE_FREEZE_VIEWMODEL","MVM_NATIVE_INSPECT_OFF","MVM_NATIVE_SIGHT_COMPAT_OFF","MVM_PLAYERS_OFF","MVM_PLAYERS_ONLY_GUID","MVM_PLAYER_GUNS_OFF","MVM_SOURCE_COLOUR_OFF","MVM_SOURCE_TEXTURES_OFF","MVM_SOURCE_LIGHTMAPS_OFF","MVM_SOURCE_MRA_OFF","MVM_SOURCE_FOG_OFF","MVM_ABILITIES_OFF","MVM_SHOT_EFFECTS_OFF"}.ToDictionary(n=>n,Environment.GetEnvironmentVariable);
 static void WriteJson(string file,object value)=>NativeStage.WriteAtomicFile(file,s=>JsonSerializer.Serialize(s,value,Json));
 static string Hash(byte[] pixels)=>Convert.ToHexString(SHA256.HashData(pixels)).ToLowerInvariant();
 static string Text(JsonElement row,string key)=>row.GetProperty(key).GetString()??throw new InvalidDataException("Inspection CPU fixture is missing "+key);
 static Point3D[] Points(Model3DGroup model)=>model.Children.OfType<GeometryModel3D>().SelectMany(p=>((MeshGeometry3D)p.Geometry).Positions).ToArray();
 static int Triangles(Model3DGroup model)=>model.Children.OfType<GeometryModel3D>().Sum(p=>((MeshGeometry3D)p.Geometry).TriangleIndices.Count/3);
 static string PoseHash(Model3DGroup model)
 {
  using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);foreach(var part in model.Children.OfType<GeometryModel3D>()){var mesh=(MeshGeometry3D)part.Geometry;foreach(var p in mesh.Positions){hash.AppendData(BitConverter.GetBytes(p.X));hash.AppendData(BitConverter.GetBytes(p.Y));hash.AppendData(BitConverter.GetBytes(p.Z));}foreach(var i in mesh.TriangleIndices)hash.AppendData(BitConverter.GetBytes(i));}return Convert.ToHexString(hash.GetHashAndReset());
 }
 static object Pose(PovRigAnimation.PoseInfo p)=>new{p.Agent,p.Weapon,p.State,p.ArmClip,p.GunClip,p.GunCoreClip,p.ArmFrame,p.GunFrame,p.ArmSubframe,p.GunSubframe,p.GunCoreSubframe,p.ArmParts,p.GunParts,p.GunMainParts,p.GunCoreParts,p.GunMainVertices,p.GunCoreVertices,p.NativeHandheldExpected,p.NativeHandheldVertices,p.NativeHandheldPartIndices,p.NativeClipRoute,p.NativeGunClipRoute,p.NativeGunCoreClipRoute,p.HasNativeRouteLibrary,p.CosmeticKey,p.ActiveFireImpulses,p.SpeedCmPerSecond,p.GaitCycle,p.Muzzle,p.InspectionEffectId,p.InspectionPackage,p.InspectionManualPhaseInferred,p.InspectionPhaseStartMs,p.InspectionOutgoingEffectIds,p.CosmeticPostActionClip,p.SightCompatibilityApplied,p.SightCompatibilityOmittedTriangles,p.SightCompatibilityRigidTriangles,p.SightAccessoryParts,p.ParkedAttachmentSockets,p.OmittedMaterialSlots,p.Evidence};
 static object Frame(Captured c)=>new{c.Frame.TimeMs,c.Frame.Player,c.Frame.PovCharacterGuid,c.Frame.Equipment,c.Frame.Camera,c.Frame.RecordedPovCamera,c.Frame.FirstPersonWeapon,Pov=c.Frame.Pov.ToString(),c.Frame.AnimationRule,c.Frame.AnimationConfidence,c.Frame.MotionEvidence,WorldFov=c.Frame.Camera.Fov,c.ViewmodelFov,c.PoseSha256,c.Vertices,c.Triangles,RecordedBinding=new{c.Binding.ActorGuid,c.Binding.OwnerGuid,c.Binding.EquipStartMs,c.Binding.EquipEndMs,c.Binding.AppearanceObservedMs,c.Binding.IdentityKey,c.Binding.Status,c.Binding.AssetTuple},SourcePose=Pose(c.Info)};
 static BitmapSource Bitmap(byte[] pixels)
 {
  if(pixels.Length!=Width*Height*4)throw new InvalidDataException("Incomplete inspection GPU readback.");var bitmap=BitmapSource.Create(Width,Height,96,96,PixelFormats.Bgra32,null,pixels,Width*4);bitmap.Freeze();return bitmap;
 }
 static void Png(byte[] pixels,string file){var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(Bitmap(pixels)));NativeStage.WriteAtomicFile(file,encoder.Save);}
 static object Image(string root,string file,byte[] pixels)=>new{File=Path.GetRelativePath(root,file),Width,Height,PixelSha256=Hash(pixels),PngSha256=ProjectSession.Hash(file)};
 static Delta Difference(byte[] a,byte[] b)
 {
  if(a.Length!=Width*Height*4||b.Length!=a.Length)throw new InvalidDataException("Inspection controls differ in size.");var count=0;var lower=0;long sum=0;for(var i=0;i<a.Length;i+=4){var d=Math.Abs(a[i]-b[i])+Math.Abs(a[i+1]-b[i+1])+Math.Abs(a[i+2]-b[i+2]);sum+=d;if(d>0){count++;if(i/(Width*4)>=Height/2)lower++;}}return new(count,lower,sum/(double)(Width*Height*3));
 }
 static Delta ContributionChange(byte[] a,byte[] offA,byte[] b,byte[] offB)
 {
  if(new[]{a,offA,b,offB}.Any(p=>p.Length!=Width*Height*4))throw new InvalidDataException("Inspection temporal controls differ in size.");var count=0;var lower=0;long sum=0;for(var i=0;i<a.Length;i+=4){var d=0;for(var c=0;c<3;c++)d+=Math.Abs((a[i+c]-offA[i+c])-(b[i+c]-offB[i+c]));sum+=d;if(d>0){count++;if(i/(Width*4)>=Height/2)lower++;}}return new(count,lower,sum/(double)(Width*Height*3));
 }
 static bool Detailed(byte[] pixels){var count=0;for(var i=4;i<pixels.Length;i+=4)if(pixels[i]!=pixels[0]||pixels[i+1]!=pixels[1]||pixels[i+2]!=pixels[2])count++;return count>1000;}
 static void Filmstrip(IReadOnlyList<Tile> tiles,string file,int columns)
 {
  const int labelHeight=56;var rows=(tiles.Count+columns-1)/columns;var visual=new DrawingVisual();using(var dc=visual.RenderOpen()){dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(21,23,26)),null,new Rect(0,0,columns*Width,rows*(Height+labelHeight)));for(var i=0;i<tiles.Count;i++){var x=i%columns*Width;var y=i/columns*(Height+labelHeight);dc.DrawImage(Bitmap(tiles[i].Pixels),new Rect(x,y,Width,Height));var label=new FormattedText(tiles[i].Label,TimelineInk.Inv,FlowDirection.LeftToRight,new Typeface("Segoe UI"),13,Brushes.White,1){MaxTextWidth=Width-16,MaxLineCount=2,Trimming=TextTrimming.CharacterEllipsis};dc.DrawText(label,new Point(x+8,y+Height+6));}}var bitmap=new RenderTargetBitmap(columns*Width,rows*(Height+labelHeight),96,96,PixelFormats.Pbgra32);bitmap.Render(visual);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));NativeStage.WriteAtomicFile(file,encoder.Save);
 }
 static Fixture[] ValidateCpu(JsonElement cpu,Audit audit)
 {
  audit.Require(cpu.GetProperty("Passed").GetBoolean()&&cpu.GetProperty("Failures").GetArrayLength()==0&&cpu.GetProperty("GeometryRoutes").GetInt32()==ExpectedRoutes,"A passing final CPU inspection report covers all 23 pose routes");
  audit.Require(Text(cpu,"ManifestSha256")==PovRigAnimation.ManifestSha256&&cpu.GetProperty("RecordedEffects").GetInt32()==398&&cpu.GetProperty("RecordedStartGroups").GetInt32()==300,"CPU fixtures match this pinned POV manifest and recorded inspect dataset");
  using var manifest=JsonDocument.Parse(ActorFixtureCatalog.ReadVerified(Path.Combine(PovRigAnimation.DataDirectory,"pov-manifest.json"),PovRigAnimation.ManifestSha256,16<<20));var packages=manifest.RootElement.GetProperty("native_inspect_routes").EnumerateArray().Where(r=>r.GetProperty("pose_event").GetBoolean()).Select(r=>Text(r,"effect_package")).ToHashSet(StringComparer.Ordinal);
  var fixtures=cpu.GetProperty("Rows").EnumerateArray().Where(r=>r.TryGetProperty("Package",out var p)&&p.ValueKind==JsonValueKind.String).Select(r=>new Fixture(Text(r,"Package"),r.GetProperty("Player").GetInt32(),r.GetProperty("WeaponActor").GetInt32(),r.GetProperty("TimeMs").GetInt64(),r.GetProperty("NextMs").GetInt64(),r.GetProperty("EffectId").GetInt64(),r.GetProperty("StartMs").GetInt64(),r.GetProperty("EndMsExclusive").GetInt64(),r.Clone())).ToArray();
  audit.Require(fixtures.Length==ExpectedRoutes&&fixtures.Select(f=>f.Package).Distinct(StringComparer.Ordinal).Count()==ExpectedRoutes&&packages.SetEquals(fixtures.Select(f=>f.Package)),"CPU fixtures cover each of the exact 23 native pose-bearing packages once");
  foreach(var f in fixtures)audit.Require(f.Player is >=0 and <10&&f.Actor>0&&f.Time>=f.Start&&f.Next==f.Time+5&&f.Next<f.End&&Text(f.Cpu,"PoseSha256").Length==64,"CPU fixture has an actual recorded +5ms interval: "+f.Package);
  return fixtures;
 }
 static async Task<Captured> Capture(StudioWindow w,Audit audit,PovRigAnimation rigs,MatchData match,CosmeticData cosmetics,int player,long time,int actor)
 {
  w.SelectPlayer(player);w.SetLens(103);w.SeekTo(time);var frame=w.Current??throw new InvalidDataException("Inspection GPU frame is missing.");audit.Require(frame.TimeMs==time&&frame.Player==player&&frame.PovCharacterGuid==match.Players[player].CharacterGuid&&w.Project.SelectedPlayer==player&&frame.Pov!=PovKind.None&&frame.FirstPersonWeapon,"GPU frame preserves actual selected player/time/POV at "+player+" / "+time);
  var binding=cosmetics.At(player,time)??throw new InvalidDataException("Recorded inspect weapon binding is missing.");audit.Require(binding.ActorGuid==actor&&binding.AssetTuple is not null,"GPU inspection retains recorded carried actor "+actor+" at "+time);
  var sample=rigs.Sample(frame)??throw new InvalidDataException("Inspection source pose is unavailable.");var model=sample.Model;var info=sample.Info;var points=Points(model);audit.Require(info.Agent==match.Players[player].AgentCodename&&info.CosmeticKey==binding.AssetTuple!.Key&&info.ArmParts>0&&info.GunParts>0&&points.All(p=>double.IsFinite(p.X)&&double.IsFinite(p.Y)&&double.IsFinite(p.Z)),"GPU inspection uses the owning agent, exact native tuple and finite source geometry at "+time);
  var pixels=await w.Gpu.CaptureExportFrameAsync(frame,Width,Height,CancellationToken.None,true,composition:Neutral).WaitAsync(TimeSpan.FromMinutes(2));audit.Require(w.GpuFailure is null&&pixels.Length==Width*Height*4,"Actual GPU inspection readback completes at "+time);audit.Require(ReferenceEquals(w.Gpu.ViewmodelContent,model)&&Math.Abs(w.Gpu.ViewmodelFov-GeneralPovWeapon.ViewmodelFov(frame))<1e-6,"GPU submits the exact sampled native inspection geometry and source first-person lens at "+time);
  return new(frame,info,w.Gpu.ViewmodelFov,PoseHash(model),points.Length,Triangles(model),pixels,binding);
 }
 static async Task Routes(StudioWindow w,Audit audit,string root,Fixture[] fixtures,PovRigAnimation rigs,MatchData match,CosmeticData cosmetics)
 {
  var folder=Path.Combine(root,"routes");Directory.CreateDirectory(folder);var overview=new List<Tile>();var page=1;w.SelectTab(1);
  for(var i=0;i<fixtures.Length;i++)
  {
   var f=fixtures[i];Environment.SetEnvironmentVariable("MVM_NATIVE_INSPECT_OFF",null);var actual=await Capture(w,audit,rigs,match,cosmetics,f.Player,f.Time,f.Actor);var next=await Capture(w,audit,rigs,match,cosmetics,f.Player,f.Next,f.Actor);
   audit.Require(actual.Info.InspectionPackage==f.Package&&next.Info.InspectionPackage==f.Package&&actual.Info.InspectionEffectId==f.Effect&&next.Info.InspectionEffectId==f.Effect,"GPU inspection selection matches the exact CPU native effect: "+f.Package);audit.Require(actual.PoseSha256.Equals(Text(f.Cpu,"PoseSha256"),StringComparison.OrdinalIgnoreCase),"GPU geometry matches the final CPU source-pose hash: "+f.Package);
   Captured off,offNext;using(var toggle=new EnvironmentValue("MVM_NATIVE_INSPECT_OFF","1")){toggle.Apply();off=await Capture(w,audit,rigs,match,cosmetics,f.Player,f.Time,f.Actor);offNext=await Capture(w,audit,rigs,match,cosmetics,f.Player,f.Next,f.Actor);}
   audit.Require(off.Info.InspectionEffectId is null&&off.Info.InspectionPackage is null&&offNext.Info.InspectionEffectId is null&&actual.Frame.Camera==off.Frame.Camera&&next.Frame.Camera==offNext.Frame.Camera&&actual.ViewmodelFov==off.ViewmodelFov&&next.ViewmodelFov==offNext.ViewmodelFov,"Inspection-disabled controls retain the exact two cameras, lenses and carried actors: "+f.Package);
   var delta=Difference(actual.Pixels,off.Pixels);var deltaNext=Difference(next.Pixels,offNext.Pixels);var temporal=ContributionChange(actual.Pixels,off.Pixels,next.Pixels,offNext.Pixels);audit.Check(Detailed(actual.Pixels)&&Detailed(next.Pixels)&&delta.ChangedPixels>20&&deltaNext.ChangedPixels>20,"Inspection visibly changes actual GPU pixels at both recorded times: "+f.Package+" ("+delta.ChangedPixels+", "+deltaNext.ChangedPixels+")");audit.Check(actual.PoseSha256!=next.PoseSha256&&temporal.ChangedPixels>0,"Five millisecond source motion visibly changes inspection-only GPU contribution: "+f.Package+" ("+temporal.ChangedPixels+" pixels)");
   var stem=$"{i+1:00}-p{f.Player}-{f.Time}";var a=Path.Combine(folder,stem+"-inspect.png");var b=Path.Combine(folder,stem+"-inspect-plus5ms.png");var c=Path.Combine(folder,stem+"-inspect-off.png");var d=Path.Combine(folder,stem+"-inspect-off-plus5ms.png");Png(actual.Pixels,a);Png(next.Pixels,b);Png(off.Pixels,c);Png(offNext.Pixels,d);var strip=Path.Combine(folder,stem+"-filmstrip.png");Filmstrip([new("ACTUAL INSPECT · P"+f.Player+" · "+f.Time+" ms\n"+f.Package.Split('/').Last(),actual.Pixels),new("ACTUAL INSPECT +5 ms · "+f.Next+" ms\n"+temporal.ChangedPixels+" inspection contribution pixels changed",next.Pixels),new("INSPECT DISABLED · same recorded time/camera\n"+delta.ChangedPixels+" on/off pixels",off.Pixels),new("INSPECT DISABLED +5 ms · same recorded time/camera",offNext.Pixels)],strip,2);audit.ContactSheets.Add(Path.GetRelativePath(root,strip));
   audit.Rows.Add(new{Index=i+1,f.Package,f.Player,WeaponActor=f.Actor,EffectId=f.Effect,StartMs=f.Start,EndMsExclusive=f.End,TimeMs=f.Time,NextMs=f.Next,CpuPoseSha256=Text(f.Cpu,"PoseSha256"),Actual=Frame(actual),Next=Frame(next),InspectionDisabled=Frame(off),InspectionDisabledNext=Frame(offNext),InspectionContribution=delta,InspectionContributionNext=deltaNext,InspectionContributionChangeOver5Ms=temporal,RawFrameDifference=Difference(actual.Pixels,next.Pixels),Image=Image(root,a,actual.Pixels),NextImage=Image(root,b,next.Pixels),DisabledControl=Image(root,c,off.Pixels),DisabledNextControl=Image(root,d,offNext.Pixels),Filmstrip=Path.GetRelativePath(root,strip)});
   overview.Add(new($"{i+1:00} · {match.Players[f.Player].AgentName} · {f.Time} ms\n{f.Package.Split('/').Last()}",actual.Pixels));if(overview.Count==12||i==fixtures.Length-1){var file=Path.Combine(root,$"inspection-overview-{page++:00}.png");Filmstrip(overview,file,3);audit.ContactSheets.Add(Path.GetRelativePath(root,file));overview.Clear();}rigs.ClearPoseCacheForChecks();
  }
 }
 static async Task Circle(StudioWindow w,Audit audit,string root,PovRigAnimation rigs,MatchData match,CosmeticData cosmetics)
 {
  const int player=3,actor=5782;var folder=Path.Combine(root,"circle-sight");Directory.CreateDirectory(folder);var tiles=new List<Tile>();
  foreach(var probe in new[]{(Name:"hip",Time:273900L),(Name:"gate-before",Time:273947L),(Name:"gate-after",Time:273948L),(Name:"ads",Time:274080L)})
  {
   Environment.SetEnvironmentVariable("MVM_NATIVE_SIGHT_COMPAT_OFF",null);var actual=await Capture(w,audit,rigs,match,cosmetics,player,probe.Time,actor);audit.Require(actual.Info.CosmeticKey==CircleKey,"Circle sight fixture retains recorded actor5782 and exact v2 native tuple at "+probe.Time);var beforeGate=probe.Name is "hip" or "gate-before";audit.Check(actual.Info.SightCompatibilityApplied==beforeGate&&(beforeGate?actual.Info.SightAccessoryParts==0:actual.Info.SightAccessoryParts>0),"Recorded Circle Reflex .25 visibility gate selects the expected native accessory state at "+probe.Time);
   var file=Path.Combine(folder,probe.Name+"-native.png");Png(actual.Pixels,file);object? control=null;tiles.Add(new($"Circle P3 · {probe.Name} · {probe.Time} ms\nnative accessory parts {actual.Info.SightAccessoryParts}; hip compatibility {actual.Info.SightCompatibilityApplied}",actual.Pixels));
   if(probe.Name is "hip" or "ads")
   {
    Captured off;using(var toggle=new EnvironmentValue("MVM_NATIVE_SIGHT_COMPAT_OFF","1")){toggle.Apply();off=await Capture(w,audit,rigs,match,cosmetics,player,probe.Time,actor);}audit.Require(actual.Frame.Camera==off.Frame.Camera&&actual.ViewmodelFov==off.ViewmodelFov&&actual.Info.Muzzle==off.Info.Muzzle,"Circle compatibility control preserves its exact camera, native muzzle and FOV at "+probe.Time);var difference=Difference(actual.Pixels,off.Pixels);var nativeTriangles=off.Triangles-actual.Triangles;
    if(probe.Name=="hip"){audit.Check(actual.Info.SightCompatibilityOmittedTriangles is >200 and <400&&nativeTriangles==actual.Info.SightCompatibilityOmittedTriangles&&actual.Vertices==off.Vertices,"Circle hip compatibility changes only the evidenced sight-subtree and source-bounded upright-post triangle indices");audit.Check(difference.ChangedPixels>0,"Circle hip compatibility visibly changes actual GPU pixels");}
    else audit.Check(actual.Pixels.SequenceEqual(off.Pixels)&&actual.PoseSha256==off.PoseSha256&&actual.Info.SightAccessoryParts>0,"Settled recorded ADS is GPU-identical with the hip compatibility toggle off and retains native Reflex geometry");
    var controlFile=Path.Combine(folder,probe.Name+"-compatibility-off.png");Png(off.Pixels,controlFile);control=new{Frame=Frame(off),Difference=difference,TriangleDifference=nativeTriangles,Image=Image(root,controlFile,off.Pixels)};tiles.Add(new($"Circle {probe.Name} · COMPATIBILITY OFF · same recorded camera\n{difference.ChangedPixels} changed pixels",off.Pixels));
   }
   audit.CircleRows.Add(new{Probe=probe.Name,Player=player,WeaponActor=actor,TimeMs=probe.Time,NativeVisibilityThreshold=.25,NativeZoomTransitionSeconds=.15,Frame=Frame(actual),Image=Image(root,file,actual.Pixels),CompatibilityOffControl=control});
  }
  var sheet=Path.Combine(folder,"circle-hip-gate-ads-filmstrip.png");Filmstrip(tiles,sheet,3);audit.ContactSheets.Add(Path.GetRelativePath(root,sheet));
 }
 internal static Task RunAsync(string newDirectory)=>RunAsync(newDirectory,Environment.GetEnvironmentVariable("MVM_INSPECTION_GPU_CPU_REPORT")??DefaultCpuReport);
 internal static async Task RunAsync(string newDirectory,string cpuReportPath)
 {
  var root=Path.GetFullPath(newDirectory);var cpu=Path.GetFullPath(cpuReportPath);if(File.Exists(root)||Directory.Exists(root))throw new IOException("Inspection GPU evidence directory must be new.");if(!File.Exists(cpu))throw new FileNotFoundException("Supply the passing final PovInspectionVerification report.",cpu);if(!NativePlacement.Offscreen||Application.Current?.ShutdownMode!=ShutdownMode.OnExplicitShutdown)throw new InvalidOperationException("Inspection GPU verification requires MVM_OFFSCREEN=1 and OnExplicitShutdown.");Directory.CreateDirectory(root);using(var claim=new FileStream(Path.Combine(root,".audit-owner"),FileMode.CreateNew,FileAccess.Write,FileShare.None)){}
  var audit=new Audit(root,cpu);StudioWindow? window=null;var quality=RenderSettings.Quality;var size=RenderSettings.Size;var rate=RenderSettings.Rate;var composition=RenderSettings.CaptureComposition();var output=RenderSettings.OutputFolder;var open=RenderSettings.OpenFolderWhenDone;var keys=Keybinds.StorageFolder;var recoil=GeneralPovWeapon.CosmeticRecoilEnabled;
  var flags=new[]{new EnvironmentValue("MVM_PROFILE_GPU_VIEWMODEL","1"),new EnvironmentValue("MVM_GL_46","1"),new EnvironmentValue("MVM_GPU_EXPORT_SSAA","1"),new EnvironmentValue("MVM_RENDER_NO_VIEWMODEL",null),new EnvironmentValue("MVM_PROFILE_HIDE_VIEWMODEL",null),new EnvironmentValue("MVM_PROFILE_FREEZE_VIEWMODEL",null),new EnvironmentValue("MVM_PLAYERS_OFF",null),new EnvironmentValue("MVM_PLAYERS_ONLY_GUID",null),new EnvironmentValue("MVM_PLAYER_GUNS_OFF",null),new EnvironmentValue("MVM_NATIVE_INSPECT_OFF",null),new EnvironmentValue("MVM_NATIVE_SIGHT_COMPAT_OFF",null)};foreach(var flag in flags)flag.Apply();
  try
  {
   using var report=JsonDocument.Parse(File.ReadAllBytes(cpu));PresentationBindings.Configure();var fixtures=ValidateCpu(report.RootElement,audit);var rigs=PovRigAnimation.LoadBundled();var match=MatchData.LoadBundled();var cosmetics=CosmeticData.LoadBundled();audit.CosmeticRecoilEnabled=report.RootElement.TryGetProperty("CosmeticRecoilEnabled",out var cpuRecoil)?cpuRecoil.GetBoolean():false;GeneralPovWeapon.CosmeticRecoilEnabled=audit.CosmeticRecoilEnabled;window=await FidelityFrameVerification.Open(root);GeneralPovWeapon.CosmeticRecoilEnabled=audit.CosmeticRecoilEnabled;audit.Gpu=window.Gpu.GpuName;audit.SceneSha256=window.Gpu.SourceScene.SourceSha256;audit.CosmeticManifestSha256=rigs.CosmeticManifestHash;audit.Require(window.GpuFailure is null&&window.Gpu.ProfileGpuViewmodel,"Native studio exposes the actual GPU viewmodel capture path");await Routes(window,audit,root,fixtures,rigs,match,cosmetics);await Circle(window,audit,root,rigs,match,cosmetics);audit.Complete=true;if(audit.Checks.Any(c=>!c.Passed))throw new InvalidDataException("Inspection GPU checks failed; inspect inspection-gpu-verification.json.");
  }
  catch(Exception error){audit.Failure=error.ToString();throw;}
  finally
  {
   try{window?.Close();}finally{try{audit.Save();}finally{GeneralPovWeapon.CosmeticRecoilEnabled=recoil;RenderSettings.Quality=quality;RenderSettings.Size=size;RenderSettings.Rate=rate;RenderSettings.RestoreComposition(composition);RenderSettings.OutputFolder=output;RenderSettings.OpenFolderWhenDone=open;Keybinds.StorageFolder=keys;foreach(var flag in flags.Reverse())flag.Dispose();}}
  }
 }
}
