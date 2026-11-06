using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Actual recorded cosmetic fixtures in the native studio. CPU weapon-body evidence is mandatory:
// an arms-only change against the world control cannot establish that the gun was reconstructed.
internal static class CosmeticGpuVerification
{
 const int Width=640,Height=360,Expected=62;
 const string BriefEquipKey="8148dfa51dbc9dd0a457";
 static readonly CompositionSettings Neutral=new(){PreviewEnabled=false,TracedPreview=false};
 static readonly JsonSerializerOptions Json=new(){WriteIndented=true};
 sealed record Tile(string Label,byte[] Pixels);
 sealed record Pickup(int Actor,int Player,long Time,string Key);
 sealed record Check(string Name,bool Passed);
 sealed class Audit(string root,string cpuFile)
 {
  internal readonly List<Check> Checks=[];internal readonly List<object> Rows=[];internal readonly List<object> Pickups=[];internal readonly List<string> ContactSheets=[];
  internal bool Complete;internal string? Failure,Gpu,Manifest;internal int ActualVisibleRows,RecordedDiagnosticRows,AuthoredInspectionRows;
  internal void Require(bool okay,string name){Checks.Add(new(name,okay));if(!okay)throw new InvalidDataException(name);}
  internal void Save()=>WriteJson(Path.Combine(root,"cosmetic-gpu-verification.json"),new{Passed=Complete&&Failure is null&&Rows.Count==Expected&&ActualVisibleRows+RecordedDiagnosticRows==Expected&&AuthoredInspectionRows==RecordedDiagnosticRows&&Checks.All(c=>c.Passed),Complete,Failure,Gpu,Width,Height,ExpectedRecordedTuples=Expected,ActualRows=Rows.Count,ActualVisibleRows,RecordedDiagnosticRows,AuthoredInspectionRows,CpuReport=cpuFile,CpuReportSha256=ProjectSession.Hash(cpuFile),CosmeticManifestSha256=Manifest,SourceCosmeticDataSha256=CosmeticData.DataSha256,SourceReplaySha256=ReplayClip.ExpectedReplaySha256,MatchDataSha256=MatchData.MatchDataSha256,TracksSha256=MatchData.TracksSha256,Composition=Neutral,Flags=Flags(),Checks,Rows,PickupActors=Pickups,ContactSheets,
   Scope="Actual offscreen native studio GPU readback of all 62 source-recorded cosmetic tuples at the CPU report's exact selected-player/timestamp fixtures, plus a carried weapon actor across owners in a third-person authored camera. Protocol's source-backed brief equip may be a recorded zero-visibility diagnostic; its separate explicitly authored native idle inspection is not recorded-frame appearance proof. All other tuples require actual visible first-person contribution. World controls measure first-person layer contribution; matching main/core receiver or blade geometry, including any source-authored arms-socket melee blade, is checked independently. Source asset basenames are evidence identifiers, not official consumer-facing skin names. Native shader graphs, palettes, custom FX and skin-specific animation graphs/phases remain partial; this is not a 1:1 game-pixel fidelity claim."});
 }
 sealed class EnvironmentValue(string name,string? value):IDisposable
 {readonly string? previous=Environment.GetEnvironmentVariable(name);internal void Apply()=>Environment.SetEnvironmentVariable(name,value);public void Dispose()=>Environment.SetEnvironmentVariable(name,previous);}
 static Dictionary<string,string?> Flags()=>new[]{"MVM_SOURCE_COLOUR_OFF","MVM_SOURCE_TEXTURES_OFF","MVM_SOURCE_LIGHTMAPS_OFF","MVM_SOURCE_MRA_OFF","MVM_SOURCE_FOG_OFF","MVM_ABILITIES_OFF","MVM_SHOT_EFFECTS_OFF","MVM_PLAYERS_OFF","MVM_PLAYERS_ONLY_GUID","MVM_PLAYER_GUNS_OFF","MVM_PROFILE_GPU_VIEWMODEL","MVM_RENDER_NO_VIEWMODEL","MVM_PROFILE_HIDE_VIEWMODEL","MVM_PROFILE_FREEZE_VIEWMODEL","MVM_GPU_EXPORT_SSAA"}.ToDictionary(x=>x,Environment.GetEnvironmentVariable);
 static void WriteJson(string file,object value)=>NativeStage.WriteAtomicFile(file,s=>JsonSerializer.Serialize(s,value,Json));
 static string Hash(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
 static string PoseHash(Model3DGroup model){using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);foreach(var point in model.Children.OfType<GeometryModel3D>().SelectMany(p=>((MeshGeometry3D)p.Geometry).Positions)){hash.AppendData(BitConverter.GetBytes(point.X));hash.AppendData(BitConverter.GetBytes(point.Y));hash.AppendData(BitConverter.GetBytes(point.Z));}return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();}
 static BitmapSource Bitmap(byte[] pixels){if(pixels.Length!=Width*Height*4)throw new InvalidDataException("Incomplete cosmetic GPU readback.");var bitmap=BitmapSource.Create(Width,Height,96,96,PixelFormats.Bgra32,null,pixels,Width*4);bitmap.Freeze();return bitmap;}
 static void Png(byte[] pixels,string file){var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(Bitmap(pixels)));NativeStage.WriteAtomicFile(file,encoder.Save);}
 static object Image(string root,string file,byte[] pixels)=>new{File=Path.GetRelativePath(root,file),Width,Height,PixelSha256=Hash(pixels),PngSha256=ProjectSession.Hash(file)};
 static (int Pixels,int LowerPixels,double MeanAbsoluteChannelDifference) Difference(byte[] a,byte[] b)
 {
  if(a.Length!=Width*Height*4||a.Length!=b.Length)throw new InvalidDataException("Cosmetic controls have different image dimensions.");var changed=0;var lower=0;long sum=0;
  for(var i=0;i<a.Length;i+=4){var d=Math.Abs(a[i]-b[i])+Math.Abs(a[i+1]-b[i+1])+Math.Abs(a[i+2]-b[i+2]);sum+=d;if(d>0){changed++;if(i/(Width*4)>=Height/2)lower++;}}
  return(changed,lower,sum/(double)(Width*Height*3));
 }
 static bool Detailed(byte[] pixels){var different=0;for(var i=4;i<pixels.Length;i+=4)if(pixels[i]!=pixels[0]||pixels[i+1]!=pixels[1]||pixels[i+2]!=pixels[2])different++;return different>1000;}
 static string Text(JsonElement node,string key)=>node.GetProperty(key).GetString()??throw new InvalidDataException("CPU cosmetic report is missing "+key+".");
 static bool Sha(string value)=>value.Length==64&&value.All(Uri.IsHexDigit);
 static string? OptionalText(JsonElement node,string key)=>node.TryGetProperty(key,out var value)&&value.ValueKind==JsonValueKind.String?value.GetString():null;
 static object? Descriptor(JsonElement entry,string key)=>entry.TryGetProperty(key,out var value)?value.Clone():null;
 static string AssetName(string path)=>path.Split('/').Last().Split('.')[0];
 static object Sources(JsonElement entry)
 {
  var tuple=entry.GetProperty("source_tuple");var skin=Text(tuple,"skin");return new{MainSkinName=AssetName(skin),MainSkinNameEvidence="Source primary-asset basename; official display name not resolved",Skin=skin,Level=Text(tuple,"level"),Chroma=Text(tuple,"chroma"),NativeSkinContext=Descriptor(entry,"native_skin_context"),NativeChromaContext=Descriptor(entry,"native_chroma_context"),SourcePackage=Descriptor(entry,"source_package"),MainRig=Descriptor(entry,"rig"),CoreRig=entry.TryGetProperty("core_rig",out var core)?Descriptor(core,"rig"):null,ThirdPersonRig=entry.TryGetProperty("third_person",out var third)?Descriptor(third,"rig"):null,AnimationCompatibility=Descriptor(entry,"animation_compatibility"),NativeFidelityLimits=Descriptor(entry,"fidelity_limits")};
 }
 static object Pose(PovRigAnimation.PoseInfo info)=>new{info.Agent,info.Weapon,info.State,info.ArmClip,info.GunClip,info.GunCoreClip,info.ArmFrame,info.GunFrame,info.ArmSubframe,info.GunSubframe,info.GunCoreSubframe,info.ArmParts,info.GunParts,info.GunMainParts,info.GunCoreParts,info.GunMainVertices,info.GunCoreVertices,NativeHandheldParts=info.NativeHandheldPartIndices.Length,info.NativeHandheldExpected,info.NativeHandheldVertices,info.NativeHandheldPartIndices,info.NativeClipRoute,info.NativeGunClipRoute,info.NativeGunCoreClipRoute,info.HasNativeRouteLibrary,info.ParkedAttachmentSockets,info.OmittedMaterialSlots,info.CosmeticKey,info.SpeedCmPerSecond,info.GaitCycle,info.ActiveFireImpulses,info.Muzzle,info.Evidence};
 static object Binding(CosmeticBinding binding)=>new{binding.ActorGuid,binding.OwnerGuid,binding.EquipStartMs,binding.EquipEndMs,binding.AppearanceObservedMs,binding.IdentityKey,binding.Status,binding.AssetTuple};
 static object Identity(StudioWindow w,ReplayFrame frame)=>new{frame.TimeMs,frame.Player,frame.PovCharacterGuid,SelectedPlayer=w.Project.SelectedPlayer,frame.Camera,WorldFov=frame.Camera.Fov,ViewmodelFov=w.Gpu.ViewmodelFov,frame.Equipment,frame.FirstPersonWeapon,Pov=frame.Pov.ToString(),frame.AnimationRule,frame.MotionEvidence,SceneSha256=w.Gpu.SourceScene.SourceSha256};
 static async Task<byte[]> Capture(StudioWindow w,ReplayFrame frame,bool firstPerson)
 {
  var pixels=await w.Gpu.CaptureExportFrameAsync(frame,Width,Height,CancellationToken.None,firstPerson,composition:Neutral).WaitAsync(TimeSpan.FromMinutes(2));
  if(w.GpuFailure is not null)throw new InvalidDataException("Cosmetic GPU capture failed: "+w.GpuFailure);if(pixels.Length!=Width*Height*4)throw new InvalidDataException("Incomplete cosmetic GPU frame.");return pixels;
 }
 static void ContactSheet(IReadOnlyList<Tile> tiles,string file)
 {
  const int columns=3,labelHeight=56;var rowCount=(tiles.Count+columns-1)/columns;var visual=new DrawingVisual();using(var dc=visual.RenderOpen())
  {
   dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(21,23,26)),null,new Rect(0,0,columns*Width,rowCount*(Height+labelHeight)));
   for(var i=0;i<tiles.Count;i++){var x=i%columns*Width;var y=i/columns*(Height+labelHeight);dc.DrawImage(Bitmap(tiles[i].Pixels),new Rect(x,y,Width,Height));var label=new FormattedText(tiles[i].Label,TimelineInk.Inv,FlowDirection.LeftToRight,new Typeface("Segoe UI"),13,Brushes.White,1){MaxTextWidth=Width-16,MaxLineCount=2,Trimming=TextTrimming.CharacterEllipsis};dc.DrawText(label,new Point(x+8,y+Height+6));}
  }
  var bitmap=new RenderTargetBitmap(columns*Width,rowCount*(Height+labelHeight),96,96,PixelFormats.Pbgra32);bitmap.Render(visual);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));NativeStage.WriteAtomicFile(file,encoder.Save);
 }
 static JsonElement[] ValidateCpu(JsonElement report,Audit audit,PovRigAnimation rigs)
 {
  audit.Require(report.GetProperty("Passed").GetBoolean()&&report.GetProperty("Unsupported").GetInt32()==0&&report.GetProperty("ExpectedRecordedTuples").GetInt32()==Expected&&report.GetProperty("ActualRows").GetInt32()==Expected,"CPU report is the new fixture-bearing schema with 62 supported recorded tuples");
  audit.Require(Text(report,"ManifestSha256")==rigs.CosmeticManifestHash&&Text(report,"SourceDataSha256")==CosmeticData.DataSha256,"CPU fixtures match the configured pinned cosmetic pack and recorded data");
  var rows=report.GetProperty("Rows").EnumerateArray().Select(x=>x.Clone()).ToArray();var keys=rows.Select(x=>Text(x,"Key")).ToArray();
  audit.Require(rows.Length==Expected&&keys.Distinct(StringComparer.Ordinal).Count()==Expected&&keys.ToHashSet(StringComparer.Ordinal).SetEquals(rigs.CosmeticEntries.Keys),"CPU report covers exactly the 62 configured recorded keys once each");
  audit.Require(rows.Count(r=>!r.GetProperty("ActualBodyExpectedVisible").GetBoolean())<=1&&rows.Where(r=>!r.GetProperty("ActualBodyExpectedVisible").GetBoolean()).All(r=>Text(r,"Key")==BriefEquipKey),"Only the pinned Protocol tuple can use the separately evidenced brief-equip visibility diagnostic");
  foreach(var row in rows)
  {
   var key=Text(row,"Key");var classification=Text(row,"Classification");audit.Require((classification is "complete_cpu_binding" or "partial")&&OptionalText(row,"Error") is null,key+" has a supported CPU classification");
   var handheld=row.GetProperty("NativeHandheldVertices").GetInt32();var handheldParts=row.GetProperty("NativeHandheldParts").GetInt32();var handheldExpected=row.GetProperty("NativeHandheldExpected").GetBoolean();
   audit.Require((handheld==0&&handheldParts==0||Text(row,"Weapon")=="Melee"&&handheld>0&&handheldParts>0)&&(!handheldExpected||handheld>=200&&row.GetProperty("VisibleNativeHandheldVertices").GetInt32()>=20),key+" native arms-socket melee blade is required independently when present in the source; gun accessories and sheaths cannot replace it");
   var actualVisible=row.GetProperty("ActualBodyExpectedVisible").GetBoolean();audit.Require(row.GetProperty("MainVertices").GetInt32()+row.GetProperty("CoreVertices").GetInt32()+handheld>=200&&(!actualVisible||row.GetProperty("VisibleBodyVertices").GetInt32()>=20)&&row.GetProperty("MainParts").GetInt32()+row.GetProperty("CoreParts").GetInt32()+handheldParts>0&&row.GetProperty("ArmParts").GetInt32()>0,key+" has native receiver/blade geometry, selected-agent arms and any required actual-phase body visibility");
   if(!actualVisible)
   {
    var start=row.GetProperty("RecordedStateStartMs").GetInt64();var end=row.GetProperty("RecordedStateEndMsExclusive").GetInt64();var age=row.GetProperty("ActualEquipAgeMs").GetInt64();var samples=row.GetProperty("RecordedFixtureSamples").GetInt32();
    audit.Require(key==BriefEquipKey&&row.GetProperty("ActorGuid").GetInt32()==9718&&row.GetProperty("Player").GetInt32()==3&&samples==21&&row.GetProperty("RecordedReadyingSamples").GetInt32()==samples&&row.GetProperty("MaximumRecordedEquipDurationMs").GetInt64()<=50&&end>start&&end-start<=50&&age>=0&&age<end-start&&row.GetProperty("TimeMs").GetInt64()==start+age&&(Text(row,"RecordedStateName") is "ReadyingState" or "EquipState")&&row.GetProperty("VisibleBodyVertices").GetInt32()<20,"Protocol diagnostic is restricted to its 21 actual brief equip samples and recorded actor9718/player3");
    audit.Require(row.GetProperty("AuthoredIdleFinite").GetBoolean()&&row.GetProperty("AuthoredIdleVisibleBodyVertices").GetInt32()>=20&&Sha(Text(row,"AuthoredIdlePoseSha256")),"Protocol has separate finite native-idle body evidence without relabeling its recorded equip pose");
   }
   audit.Require(row.GetProperty("Finite").GetBoolean()&&row.GetProperty("DeterministicReverseSeek").GetBoolean()&&row.GetProperty("PresentationIdempotent").GetBoolean()&&row.GetProperty("StableMaterialInstances").GetBoolean()&&row.GetProperty("PinnedFiles").GetInt32()>0&&Sha(Text(row,"PoseSha256")),key+" retains finite, pinned and deterministic CPU body and material proof");
   _=row.GetProperty("Player").GetInt32();_=row.GetProperty("CharacterGuid").GetInt32();_=row.GetProperty("TimeMs").GetInt64();_=row.GetProperty("ActorGuid").GetInt32();_=Text(row,"Agent");_=Text(row,"Weapon");_=Text(row,"IdentityKey");
  }
  return rows;
 }
 static async Task<object> AuthoredIdle(StudioWindow w,Audit audit,string root,string stem,JsonElement cpu,ReplayFrame context,PovRigAnimation rigs,byte[] actual,byte[] world)
 {
  var key=Text(cpu,"Key");var authored=rigs.Sample(context,"idle",0,true)??throw new InvalidDataException("Explicit native idle inspection pose is unavailable.");var info=authored.Info;
  audit.Require(key==BriefEquipKey&&authored.Model.IsFrozen&&info.CosmeticKey==key&&info.Agent==Text(cpu,"Agent")&&info.Weapon==Text(cpu,"Weapon")&&info.State=="idle"&&info.GunMainVertices+info.GunCoreVertices>=200&&PoseHash(authored.Model)==Text(cpu,"AuthoredIdlePoseSha256"),"Protocol authored idle inspection retains exact source geometry, own-agent arms and the independently pinned CPU pose");
  var before=w.Current;var beforeModel=w.Gpu.ViewmodelContent;var beforeFov=w.Gpu.ViewmodelFov;var pixels=await w.Gpu.CaptureAuthoredViewmodelInspectionAsync(context,authored.Model,beforeFov,Width,Height,CancellationToken.None,Neutral).WaitAsync(TimeSpan.FromMinutes(2));var delta=Difference(pixels,world);
  audit.Require(Detailed(pixels)&&delta.Pixels>100&&delta.LowerPixels>50,"Explicit authored native Protocol idle inspection visibly renders its appearance on the GPU");audit.Require(w.Current==before&&ReferenceEquals(w.Gpu.ViewmodelContent,beforeModel)&&w.Gpu.ViewmodelFov==beforeFov,"Authored source-idle inspection leaves the real recorded frame, displayed model and first-person FOV unchanged");var restored=await Capture(w,context,true);audit.Require(restored.SequenceEqual(actual),"An authored source-idle inspection restores byte-identical actual recorded equip GPU pixels");
  var folder=Path.Combine(root,"authored-native-idle-inspections");Directory.CreateDirectory(folder);var file=Path.Combine(folder,stem+"-AUTHORED-NATIVE-IDLE-NOT-RECORDED.png");Png(pixels,file);var sheet=Path.Combine(folder,stem+"-authored-inspection-contact.png");ContactSheet([new("AUTHORED SOURCE IDLE INSPECTION · NOT A RECORDED POSE\n"+key+" · source idle at 0 seconds · recorded context retained",pixels)],sheet);audit.ContactSheets.Add(Path.GetRelativePath(root,sheet));audit.AuthoredInspectionRows++;
  return new{EvidenceKind="explicit_authored_native_idle_inspection",IsRecordedPose=false,State="idle",Seconds=0,SceneContext=Identity(w,context),Pose=Pose(info),CpuPoseSha256=Text(cpu,"AuthoredIdlePoseSha256"),CpuVisibleBodyVertices=cpu.GetProperty("AuthoredIdleVisibleBodyVertices").GetInt32(),ChangedPixels=delta.Pixels,LowerHalfChangedPixels=delta.LowerPixels,delta.MeanAbsoluteChannelDifference,Image=Image(root,file,pixels),WorldControl=Image(root,Path.Combine(root,"world-controls",stem+"-world.png"),world),Limit="This source-authored idle is separate appearance inspection. It is not evidence that the replay reached idle, that this pose occurred at the context timestamp, or that the recorded brief equip showed a visible gun."};
 }
 static async Task FirstPerson(StudioWindow w,Audit audit,string root,JsonElement[] fixtures,PovRigAnimation rigs,MatchData match,CosmeticData cosmetics)
 {
  var folder=Path.Combine(root,"first-person");var controls=Path.Combine(root,"world-controls");Directory.CreateDirectory(folder);Directory.CreateDirectory(controls);var tiles=new List<Tile>();var page=1;w.SelectTab(1);
  for(var i=0;i<fixtures.Length;i++)
  {
   var cpu=fixtures[i];var key=Text(cpu,"Key");var player=cpu.GetProperty("Player").GetInt32();var time=cpu.GetProperty("TimeMs").GetInt64();audit.Require(player>=0&&player<match.Players.Count,key+" CPU fixture identifies a real player");var selected=match.Players[player];
   w.SelectPlayer(player);w.SetLens(103);w.SeekTo(time);var frame=w.Current??throw new InvalidDataException("Cosmetic frame is missing.");
   audit.Require(frame.TimeMs==time&&frame.Player==player&&frame.PovCharacterGuid==selected.CharacterGuid&&w.Project.SelectedPlayer==player&&selected.CharacterGuid==cpu.GetProperty("CharacterGuid").GetInt32()&&frame.Pov!=PovKind.None,key+" presents the exact requested player and recorded timestamp");
   var binding=cosmetics.At(player,time)??throw new InvalidDataException("Recorded cosmetic actor missing.");audit.Require(binding.AssetTuple?.Key==key&&binding.ActorGuid==cpu.GetProperty("ActorGuid").GetInt32()&&binding.IdentityKey==Text(cpu,"IdentityKey"),key+" preserves the recorded carried actor, appearance and exact tuple");
   var info=GeneralPovWeapon.PoseInfo(frame)??throw new InvalidDataException("Native cosmetic pose missing.");audit.Require(frame.FirstPersonWeapon&&info.CosmeticKey==key&&info.Agent==selected.AgentCodename&&info.Agent==Text(cpu,"Agent")&&info.Weapon==Text(cpu,"Weapon")&&info.ArmParts>0,key+" uses its own selected-agent arms and exact native weapon tuple");
   audit.Require(info.GunMainVertices+info.GunCoreVertices+info.NativeHandheldVertices>=200&&info.GunMainParts+info.GunCoreParts+info.NativeHandheldPartIndices.Length>0&&info.GunMainVertices==cpu.GetProperty("MainVertices").GetInt32()&&info.GunCoreVertices==cpu.GetProperty("CoreVertices").GetInt32()&&info.GunMainParts==cpu.GetProperty("MainParts").GetInt32()&&info.GunCoreParts==cpu.GetProperty("CoreParts").GetInt32()&&info.NativeHandheldExpected==cpu.GetProperty("NativeHandheldExpected").GetBoolean()&&info.NativeHandheldVertices==cpu.GetProperty("NativeHandheldVertices").GetInt32()&&info.NativeHandheldPartIndices.Length==cpu.GetProperty("NativeHandheldParts").GetInt32(),key+" GPU fixture independently matches CPU main/core geometry and any native arms-socket melee blade");
   audit.Require(frame.AnimationRule==GeneralPovWeapon.Rule&&w.Gpu.ViewmodelContent is Model3DGroup nativeModel&&ReferenceEquals(nativeModel,rigs.Sample(frame)?.Model)&&PoseHash(nativeModel)==Text(cpu,"PoseSha256")&&Math.Abs(w.Gpu.ViewmodelFov-cpu.GetProperty("ViewmodelFov").GetDouble())<.000001,key+" actual GPU viewmodel holds the exact verified CPU native pose and independent first-person lens");
   var actualVisible=cpu.GetProperty("ActualBodyExpectedVisible").GetBoolean();if(!actualVisible){var recorded=RecordedWeaponState.LoadBundled().At(player,time);audit.Require(recorded is{WeaponGuid:9718,MainState:{} state}&&state.Name==Text(cpu,"RecordedStateName")&&state.StartMs==cpu.GetProperty("RecordedStateStartMs").GetInt64()&&state.EndMsExclusive==cpu.GetProperty("RecordedStateEndMsExclusive").GetInt64()&&info.State=="equip"&&w.Gpu.ViewmodelContent is Model3DGroup actualModel&&PoseHash(actualModel)==Text(cpu,"PoseSha256"),"Protocol's actual displayed equip pose, actor and exact brief interval match the CPU and runtime recorded state");}
   var pixels=await Capture(w,frame,true);var identity=Identity(w,frame);var world=await Capture(w,frame,false);var delta=Difference(pixels,world);if(actualVisible)audit.Require(Detailed(pixels)&&delta.Pixels>100&&delta.LowerPixels>50,key+" visibly contributes a detailed first-person layer to actual GPU output");
   var stem=$"{i+1:00}-{key}";var image=Path.Combine(folder,stem+".png");var control=Path.Combine(controls,stem+"-world.png");Png(pixels,image);Png(world,control);var entry=rigs.CosmeticEntries[key];
   var authored=new Dictionary<string,object?>{["Status"]="pending"};audit.Rows.Add(new{Index=i+1,Key=key,Sources=Sources(entry),CpuClassification=Text(cpu,"Classification"),CpuReasons=cpu.GetProperty("Reasons").Clone(),ActualBodyExpectedVisible=actualVisible,ActualRecordedVisibilityProven=actualVisible,ActualPhaseVisibility=actualVisible?"actual recorded fixture requires visible body":"recorded brief equip diagnostic; no positive actual-frame visibility claim",RecordedPhaseEvidence=actualVisible?null:new{RecordedFixtureSamples=cpu.GetProperty("RecordedFixtureSamples").GetInt32(),RecordedReadyingSamples=cpu.GetProperty("RecordedReadyingSamples").GetInt32(),MaximumRecordedEquipDurationMs=cpu.GetProperty("MaximumRecordedEquipDurationMs").GetInt64(),RecordedStateName=Text(cpu,"RecordedStateName"),RecordedStateStartMs=cpu.GetProperty("RecordedStateStartMs").GetInt64(),RecordedStateEndMsExclusive=cpu.GetProperty("RecordedStateEndMsExclusive").GetInt64(),ActualEquipAgeMs=cpu.GetProperty("ActualEquipAgeMs").GetInt64()},CpuVisibleBodyVertices=cpu.GetProperty("VisibleBodyVertices").GetInt32(),CpuNativeHandheldExpected=cpu.GetProperty("NativeHandheldExpected").GetBoolean(),CpuVisibleNativeHandheldVertices=cpu.GetProperty("VisibleNativeHandheldVertices").GetInt32(),CpuPoseSha256=Text(cpu,"PoseSha256"),Frame=identity,RecordedBinding=Binding(binding),Pose=Pose(info),FirstPersonContributionPixels=delta.Pixels,LowerHalfContributionPixels=delta.LowerPixels,delta.MeanAbsoluteChannelDifference,Image=Image(root,image,pixels),WorldControl=Image(root,control,world),AuthoredNativeIdleInspection=actualVisible?null:authored});if(actualVisible)audit.ActualVisibleRows++;else{audit.RecordedDiagnosticRows++;authored["Evidence"]=await AuthoredIdle(w,audit,root,stem,cpu,frame,rigs,pixels,world);authored["Status"]="complete";}
   tiles.Add(new($"{i+1:00}  {AssetName(Text(entry.GetProperty("source_tuple"),"skin"))} · {selected.AgentName}\n{key} · P{player} · {time} ms · "+(actualVisible?$"actual visible {delta.Pixels} px":"RECORDED BRIEF EQUIP DIAGNOSTIC · body not visible"),pixels));
   if(tiles.Count==12||i==fixtures.Length-1){var sheet=Path.Combine(root,$"cosmetics-contact-{page++:00}.png");ContactSheet(tiles,sheet);audit.ContactSheets.Add(Path.GetRelativePath(root,sheet));tiles.Clear();}
   rigs.ClearPoseCacheForChecks();if((i+1)%4==0){GC.Collect();GC.WaitForPendingFinalizers();}
  }
 }
 static Pickup[] PickupFixtures(JsonElement report,MatchData match,CosmeticData cosmetics,RecordedPlayers source,PovRigAnimation rigs)
 {
  foreach(var actor in report.GetProperty("RecordedPickupActors").EnumerateArray().OrderByDescending(a=>a.GetProperty("ActorGuid").GetInt32()==22398))
  {
   var actorGuid=actor.GetProperty("ActorGuid").GetInt32();foreach(var group in actor.GetProperty("Owners").EnumerateArray().GroupBy(o=>Text(o,"Key"),StringComparer.Ordinal))
   {
    if(!rigs.CosmeticEntries.TryGetValue(group.Key,out var entry)||!entry.TryGetProperty("third_person",out var third)||!third.TryGetProperty("rig",out _))continue;var fixtures=new List<Pickup>();
    foreach(var owner in group.DistinctBy(o=>o.GetProperty("Player").GetInt32()))
    {
     var player=owner.GetProperty("Player").GetInt32();var start=owner.GetProperty("Time").GetInt64();var candidates=match.SampleTimes(player).Where(t=>t>=start&&t<=Math.Min(match.DurationMs,start+2000)).ToArray();
     foreach(var time in candidates.OrderBy(t=>Math.Abs(t-(start+750))))
     {
      var binding=cosmetics.At(player,time);if(binding?.ActorGuid!=actorGuid||binding.AssetTuple?.Key!=group.Key||source.AnimationAt(player,time) is not{IsDead:false})continue;var native=source.CosmeticForChecks(player,time);if(native.Key!=group.Key||native.Status!="native carried cosmetic"||native.Parts<=0)continue;fixtures.Add(new(actorGuid,player,time,group.Key));break;
     }
    }
    if(fixtures.Count>=2)return fixtures.Take(3).ToArray();
   }
  }
  throw new InvalidDataException("CPU report has no recorded picked-up actor with one native third-person tuple across at least two alive carriers.");
 }
 static CameraPose Orbit(RecordedPlayers.Instance instance,int angle)
 {
  var radians=angle*Math.PI/4;var center=new Point3D(instance.Root.X,instance.Root.Y,instance.Root.Z+95);var x=center.X+Math.Cos(radians)*260;var y=center.Y+Math.Sin(radians)*260;var z=center.Z+35;return new(x,y,z,Math.Atan2(center.X-x,center.Y-y)*180/Math.PI,Math.Atan2(center.Z-z,260)*180/Math.PI,0,55);
 }
 static async Task ThirdPerson(StudioWindow w,Audit audit,string root,JsonElement report,PovRigAnimation rigs,MatchData match,CosmeticData cosmetics)
 {
  var source=w.Gpu.PlayerSource??throw new InvalidDataException("Third-person source is unavailable.");var fixtures=PickupFixtures(report,match,cosmetics,source,rigs);audit.Require(fixtures.Select(f=>f.Player).Distinct().Count()>=2&&fixtures.Select(f=>f.Actor).Distinct().Count()==1&&fixtures.Select(f=>f.Key).Distinct(StringComparer.Ordinal).Count()==1,"Third-person pickup fixtures preserve the same recorded actor and key across distinct carriers");var folder=Path.Combine(root,"pickup-third-person");Directory.CreateDirectory(folder);var tiles=new List<Tile>();w.SelectTab(0);
  foreach(var fixture in fixtures)
  {
   var player=match.Players[fixture.Player];var binding=cosmetics.At(fixture.Player,fixture.Time)!;var instance=source.Sample(fixture.Time).Single(p=>p.Player==fixture.Player&&!p.IsDead);audit.Require(instance.CosmeticKey==fixture.Key&&instance.CosmeticStatus=="native carried cosmetic"&&instance.GunParts>0,"Picked-up actor "+fixture.Actor+" is selected natively on carrier "+fixture.Player);
   using var only=new EnvironmentValue("MVM_PLAYERS_ONLY_GUID",player.CharacterGuid.ToString(TimelineInk.Inv));only.Apply();w.SelectPlayer(fixture.Player);w.SeekTo(fixture.Time);byte[]? best=null,bestBody=null;ReplayFrame? bestFrame=null;var maximum=0;
   // Select an unobstructed authored view from fixed nearby angles; keep the same camera in every A/B pair.
   for(var angle=0;angle<8;angle++)
   {
    w.SetFreePoseForChecks(Orbit(instance,angle));var frame=w.Current??throw new InvalidDataException("Pickup free camera is missing.");audit.Require(frame.TimeMs==fixture.Time&&frame.PovCharacterGuid<0,"Third-person authored camera retains the exact recorded pickup timestamp without excluding its carrier");var present=await Capture(w,frame,false);audit.Require(w.Gpu.LastPlayerNativeCosmeticsDrawn==1&&w.Gpu.LastPlayerNativeCosmeticKeys.SequenceEqual(new[]{fixture.Key}),"The isolated carrier submits its exact native cosmetic key to the GPU");byte[] bodyOnly;using(var off=new EnvironmentValue("MVM_PLAYER_GUNS_OFF","1")){off.Apply();bodyOnly=await Capture(w,frame,false);audit.Require(w.Gpu.LastPlayerGunsDrawn==0&&w.Gpu.LastPlayerBodiesDrawn==1,"The gun-only control preserves the isolated posed body while removing its weapon submissions");}var changed=Difference(present,bodyOnly).Pixels;if(changed>maximum){maximum=changed;best=present;bestBody=bodyOnly;bestFrame=frame;}
   }
   audit.Require(best is not null&&bestBody is not null&&bestFrame is not null&&maximum>50,"Picked-up native third-person gun independently changes actual GPU output for carrier "+fixture.Player);w.SetFreePoseForChecks(bestFrame!.Camera);var verified=await Capture(w,bestFrame,false);audit.Require(verified.SequenceEqual(best!),"Selected third-person pickup camera is deterministic");audit.Require(w.Gpu.LastPlayerGuids.SequenceEqual(new[]{player.CharacterGuid})&&w.Gpu.LastPlayerGunsDrawn==1&&w.Gpu.LastPlayerNativeCosmeticsDrawn==1&&w.Gpu.LastPlayerNativeCosmeticKeys.SequenceEqual(new[]{fixture.Key}),"GPU submits only the isolated carrier's exact native pickup key");var submittedGuids=w.Gpu.LastPlayerGuids.ToArray();var submittedKeys=w.Gpu.LastPlayerNativeCosmeticKeys.ToArray();byte[] world;using(var off=new EnvironmentValue("MVM_PLAYERS_OFF","1")){off.Apply();world=await Capture(w,bestFrame,false);}var actorPixels=Difference(best!,world).Pixels;audit.Require(actorPixels>100,"The isolated pickup actor is visibly present in the authored scene");
   var file=Path.Combine(folder,$"actor-{fixture.Actor}-p{fixture.Player}-{fixture.Time}.png");var control=Path.Combine(folder,$"actor-{fixture.Actor}-p{fixture.Player}-{fixture.Time}-guns-off.png");var worldControl=Path.Combine(folder,$"actor-{fixture.Actor}-p{fixture.Player}-{fixture.Time}-players-off.png");Png(best!,file);Png(bestBody!,control);Png(world,worldControl);audit.Pickups.Add(new{fixture.Actor,fixture.Key,fixture.Player,TimeMs=fixture.Time,PlayerCharacterGuid=player.CharacterGuid,player.AgentName,RecordedBinding=Binding(binding),Sources=Sources(rigs.CosmeticEntries[fixture.Key]),Frame=Identity(w,bestFrame),instance.CosmeticStatus,instance.GunParts,GpuSubmittedPlayerGuids=submittedGuids,GpuSubmittedNativeCosmeticKeys=submittedKeys,GunContributionPixels=maximum,ActorContributionPixels=actorPixels,Image=Image(root,file,best!),GunsOffControl=Image(root,control,bestBody!),PlayersOffControl=Image(root,worldControl,world),Limit="Gun-only A/B removes carried gun geometry and its rendering/shadow contribution while retaining the posed body and camera. Source shader/palette/FX parity remains partial."});tiles.Add(new($"Actor {fixture.Actor} · {player.AgentName} P{fixture.Player} · {fixture.Time} ms\n{fixture.Key} · recorded owner {binding.OwnerGuid} · gun {maximum} px",best!));
  }
  var sheet=Path.Combine(root,"pickup-carriers-contact.png");ContactSheet(tiles,sheet);audit.ContactSheets.Add(Path.GetRelativePath(root,sheet));
 }
 internal static async Task RunAsync(string newDirectory,string cpuReportPath)
 {
  var root=Path.GetFullPath(newDirectory);var cpuFile=Path.GetFullPath(cpuReportPath);if(File.Exists(root)||Directory.Exists(root))throw new IOException("Cosmetic GPU evidence directory must be new.");if(!File.Exists(cpuFile))throw new FileNotFoundException("Supply the new CosmeticRigVerification verification.json with recorded fixtures.",cpuFile);if(!NativePlacement.Offscreen||Application.Current?.ShutdownMode!=ShutdownMode.OnExplicitShutdown)throw new InvalidOperationException("Cosmetic GPU verification requires MVM_OFFSCREEN=1 and OnExplicitShutdown.");Directory.CreateDirectory(root);
  using(var claim=new FileStream(Path.Combine(root,".audit-owner"),FileMode.CreateNew,FileAccess.Write,FileShare.None)){}
  var audit=new Audit(root,cpuFile);StudioWindow? window=null;var quality=RenderSettings.Quality;var size=RenderSettings.Size;var rate=RenderSettings.Rate;var composition=RenderSettings.CaptureComposition();var output=RenderSettings.OutputFolder;var open=RenderSettings.OpenFolderWhenDone;var keys=Keybinds.StorageFolder;var recoil=GeneralPovWeapon.CosmeticRecoilEnabled;
  var flags=new[]{new EnvironmentValue("MVM_PROFILE_GPU_VIEWMODEL","1"),new EnvironmentValue("MVM_GL_46","1"),new EnvironmentValue("MVM_RENDER_NO_VIEWMODEL",null),new EnvironmentValue("MVM_PROFILE_HIDE_VIEWMODEL",null),new EnvironmentValue("MVM_PROFILE_FREEZE_VIEWMODEL",null),new EnvironmentValue("MVM_PLAYERS_OFF",null),new EnvironmentValue("MVM_PLAYERS_ONLY_GUID",null),new EnvironmentValue("MVM_PLAYER_GUNS_OFF",null),new EnvironmentValue("MVM_GPU_EXPORT_SSAA","1")};foreach(var flag in flags)flag.Apply();
  try
  {
   using var json=JsonDocument.Parse(File.ReadAllBytes(cpuFile));PresentationBindings.Configure();var rigs=PovRigAnimation.LoadBundled();audit.Manifest=rigs.CosmeticManifestHash;audit.Require(rigs.CosmeticManifestPath is { } manifest&&ProjectSession.Hash(manifest)==rigs.CosmeticManifestHash,"Native cosmetic manifest is configured and still matches its pin");var fixtures=ValidateCpu(json.RootElement,audit,rigs);var match=MatchData.LoadBundled();var cosmetics=CosmeticData.LoadBundled();GeneralPovWeapon.CosmeticRecoilEnabled=false;
   window=await FidelityFrameVerification.Open(root);audit.Gpu=window.Gpu.GpuName;audit.Require(window.GpuFailure is null&&window.Gpu.ProfileGpuViewmodel,"Native studio has a live actual GPU viewmodel renderer");await FirstPerson(window,audit,root,fixtures,rigs,match,cosmetics);await ThirdPerson(window,audit,root,json.RootElement,rigs,match,cosmetics);audit.Complete=true;
  }
  catch(Exception error){audit.Failure=error.ToString();throw;}
  finally
  {
   try{window?.Close();}finally{try{audit.Save();}finally{GeneralPovWeapon.CosmeticRecoilEnabled=recoil;RenderSettings.Quality=quality;RenderSettings.Size=size;RenderSettings.Rate=rate;RenderSettings.RestoreComposition(composition);RenderSettings.OutputFolder=output;RenderSettings.OpenFolderWhenDone=open;Keybinds.StorageFolder=keys;foreach(var flag in flags.Reverse())flag.Dispose();}}
  }
 }
}
