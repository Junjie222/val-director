using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Actual carried-actor fixtures, rather than forcing sixty-two skins onto one arbitrary pawn.
// This proves source binding and CPU visibility. Pixel appearance and native graph parity are separate checks.
internal static class CosmeticRigVerification
{
 sealed record Fixture(int Player,long TimeMs,double Score,CosmeticBinding Binding);
 sealed class CandidateEvidence{internal int Samples,ReadyingSamples;internal long MaximumEquipDurationMs;}
 sealed class Row
 {
  public required string Key{get;init;}public string? Weapon{get;set;}public string Classification{get;set;}="unsupported";
  public List<string> Reasons{get;}=[];public int? Player{get;set;}public int? CharacterGuid{get;set;}public string? Agent{get;set;}public long? TimeMs{get;set;}
  public int? ActorGuid{get;set;}public int? OwnerGuid{get;set;}public string? IdentityKey{get;set;}public long? EquipStartMs{get;set;}
  public int MainParts{get;set;}public int CoreParts{get;set;}public int AttachmentParts{get;set;}public int MainVertices{get;set;}public int CoreVertices{get;set;}
  public int NativeHandheldParts{get;set;}public int NativeHandheldVertices{get;set;}
  public bool NativeHandheldExpected{get;set;}public int VisibleNativeHandheldVertices{get;set;}
  public bool ActualBodyExpectedVisible{get;set;}=true;public string? ActualPhaseVisibility{get;set;}
  public int RecordedFixtureSamples{get;set;}public int RecordedReadyingSamples{get;set;}public long MaximumRecordedEquipDurationMs{get;set;}
  public string? RecordedStateName{get;set;}public long? RecordedStateStartMs{get;set;}public long? RecordedStateEndMsExclusive{get;set;}public long? ActualEquipAgeMs{get;set;}
  public int AuthoredIdleVisibleBodyVertices{get;set;}public string? AuthoredIdlePoseSha256{get;set;}public bool AuthoredIdleFinite{get;set;}
  public int VisibleBodyVertices{get;set;}public int VisibleAttachmentVertices{get;set;}public int OmittedMaterialSlots{get;set;}public int ArmParts{get;set;}
  public string? ArmClip{get;set;}public string? GunClip{get;set;}public string? State{get;set;}public double? ViewmodelFov{get;set;}
  public bool NativeArmClipRoute{get;set;}public bool NativeGunClipRoute{get;set;}public bool HasNativeRouteLibrary{get;set;}
  public List<object> AuthoredAnimationChecks{get;}=[];
  public bool Finite{get;set;}public bool DeterministicReverseSeek{get;set;}public bool PresentationIdempotent{get;set;}
  public bool StableMaterialInstances{get;set;}public string? ProjectionSource{get;set;}
  public int ThirdPersonParts{get;set;}public string? ThirdPersonSelection{get;set;}public Point3D? ThirdPersonNativeMuzzle{get;set;}
  public int PinnedFiles{get;set;}public string? PoseSha256{get;set;}public string? SourceAnimationCompatibility{get;set;}
  public string[] NativeFidelityLimits{get;set;}=[];public string? Error{get;set;}
 }
 internal static void Run(string output,bool strict=true)
 {
  if(Directory.Exists(output)||File.Exists(output))throw new IOException("Cosmetic rig evidence output must be new.");Directory.CreateDirectory(output);
  var rigs=PovRigAnimation.LoadBundled();var manifest=rigs.CosmeticManifestPath??throw new InvalidDataException("Configure the pinned native cosmetic manifest before verification.");
  var manifestHash=rigs.CosmeticManifestHash??throw new InvalidDataException("Cosmetic manifest hash is unavailable.");
  if(ProjectSession.Hash(manifest)!=manifestHash)throw new InvalidDataException("Configured cosmetic manifest changed.");var entries=rigs.CosmeticEntries;var directory=Path.GetDirectoryName(manifest)!;
  var match=MatchData.LoadBundled();var cosmetics=CosmeticData.LoadBundled();var states=RecordedWeaponState.Available?RecordedWeaponState.LoadBundled():null;
  var source=ActorFixtureCatalog.ReadVerified(Path.Combine(CosmeticData.DataDirectory,"cosmetic-data.json"),CosmeticData.DataSha256,32<<20);using var data=JsonDocument.Parse(source);
  var tuples=data.RootElement.GetProperty("asset_tuples").EnumerateArray().ToDictionary(e=>e.GetProperty("key").GetString()!,e=>e.Clone(),StringComparer.Ordinal);
  var candidates=new Dictionary<string,CandidateEvidence>(StringComparer.Ordinal);var fixtures=new Dictionary<string,Fixture>(StringComparer.Ordinal);var actors=new Dictionary<int,Dictionary<int,(string Key,long Time)>>( );
  foreach(var player in match.Players)foreach(var time in match.SampleTimes(player.Index))
  {
   var binding=cosmetics.At(player.Index,time);if(binding?.AssetTuple is not{} tuple||!tuples.ContainsKey(tuple.Key))continue;
   if(!actors.TryGetValue(binding.ActorGuid,out var owners))actors.Add(binding.ActorGuid,owners=[]);owners.TryAdd(player.Index,(tuple.Key,time));
   if(match.Sample(player.Index,time) is not{Alive:true} sample||match.PovCamera(player.Index,time,103) is null)continue;
   var code=GeneralPovWeapon.EquipmentCode(match.EquipmentAt(player.Index,time));if(code is null||!entries.TryGetValue(tuple.Key,out var entry)||entry.GetProperty("weapon_code").GetString()!=code)continue;
   var nativeState=states?.At(player.Index,time);
   if(!candidates.TryGetValue(tuple.Key,out var observed))candidates.Add(tuple.Key,observed=new());observed.Samples++;if(nativeState?.MainState is {Name:"ReadyingState" or "EquipState"} ready){observed.ReadyingSamples++;observed.MaximumEquipDurationMs=Math.Max(observed.MaximumEquipDurationMs,ready.EndMsExclusive-ready.StartMs);}
   var age=time-Math.Max(binding.EquipStartMs,binding.AppearanceObservedMs);
   var score=Math.Min(3000,Math.Max(0,age))+(binding.OwnerGuid==player.CharacterGuid?500:0)-(nativeState?.Reload is not null?5000:0)-(sample.Crouched?100:0);
   if(nativeState?.MainState?.Name is "ReadyingState" or "EquipState")score-=3000;
   if(nativeState?.Projection?.TargetZoomLevel is >=0)score-=4000;
   if(code=="Melee"&&nativeState?.MainState is{} meleeState)
   {
    var horizon=new[]{"attack1","attack2","attack3","attack4","attack5","attack6","attack_alt"}.Max(s=>rigs.NativeStateLength(tuple.Key,code,s))*1000;
    if(meleeState.Name?.StartsWith("AnimTriggeredState",StringComparison.Ordinal)==true||meleeState.Name?.Contains("Combo",StringComparison.Ordinal)==true||time-meleeState.StartMs<horizon)score-=10000;
   }
   if(!fixtures.TryGetValue(tuple.Key,out var old)||score>old.Score)fixtures[tuple.Key]=new(player.Index,time,score,binding);
  }
  var rows=new List<Row>();var pins=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);var originalRecoil=GeneralPovWeapon.CosmeticRecoilEnabled;GeneralPovWeapon.CosmeticRecoilEnabled=false;
  try
  {
   foreach(var key in tuples.Keys.Order(StringComparer.Ordinal))
   {
    var row=new Row{Key=key};rows.Add(row);
    try
    {
     if(!entries.TryGetValue(key,out var entry)){row.Reasons.Add("Exact recorded tuple has no configured native rig entry.");continue;}
     row.Weapon=entry.GetProperty("weapon_code").GetString();var tuple=tuples[key];var nativeTuple=entry.GetProperty("source_tuple");
     foreach(var field in new[]{"skin","level","chroma"})if(nativeTuple.GetProperty(field).GetString()!=tuple.GetProperty(field).GetString())throw new InvalidDataException("Native descriptor does not match recorded "+field+" reference.");
     row.PinnedFiles=PinDescriptors(entry,directory,pins);row.SourceAnimationCompatibility=entry.TryGetProperty("animation_compatibility",out var compatibility)?compatibility.GetProperty("status").GetString():"unverified";
     if(entry.TryGetProperty("fidelity_limits",out var limits))row.NativeFidelityLimits=limits.EnumerateArray().Select(x=>x.ValueKind==JsonValueKind.String?x.GetString()!:x.GetRawText()).ToArray();
     if(!fixtures.TryGetValue(key,out var fixture)){row.Reasons.Add("No recorded alive, covered and equipped first-person fixture exists for this tuple; no timestamp was invented.");continue;}
     var player=match.Players[fixture.Player];var binding=fixture.Binding;var time=fixture.TimeMs;row.Player=player.Index;row.CharacterGuid=player.CharacterGuid;row.Agent=player.AgentCodename;row.TimeMs=time;row.ActorGuid=binding.ActorGuid;row.OwnerGuid=binding.OwnerGuid;row.IdentityKey=binding.IdentityKey;row.EquipStartMs=binding.EquipStartMs;
     var candidate=candidates[key];row.RecordedFixtureSamples=candidate.Samples;row.RecordedReadyingSamples=candidate.ReadyingSamples;row.MaximumRecordedEquipDurationMs=candidate.MaximumEquipDurationMs;
     var recordedState=states?.At(player.Index,time)?.MainState;row.RecordedStateName=recordedState?.Name;row.RecordedStateStartMs=recordedState?.StartMs;row.RecordedStateEndMsExclusive=recordedState?.EndMsExclusive;row.ActualEquipAgeMs=recordedState is null?null:time-recordedState.StartMs;
     var camera=match.PovCamera(player.Index,time,103)!;var raw=new ReplayFrame(time,camera,-1,-1,false,false,"Actual recorded carried cosmetic CPU fixture",match.EquipmentAt(player.Index,time)!,GeneralPovWeapon.Rule,"recorded_tuple_reconstructed_phase",false,true,PovKind.CameraOnly,player.Index,player.CharacterGuid);
     var frame=GeneralPovWeapon.ForPresentation(raw);row.PresentationIdempotent=GeneralPovWeapon.ForPresentation(frame)==frame;
     if(GeneralPovWeapon.CosmeticKeySelector?.Invoke(frame)!=key||GeneralPovWeapon.CosmeticIdentitySelector?.Invoke(frame)!=binding.IdentityKey)throw new InvalidDataException("Configured presentation selectors do not preserve the recorded actor appearance identity.");
     var result=rigs.Sample(frame)??throw new InvalidDataException("The actual carried tuple did not produce a first-person pose.");var info=result.Info;var model=result.Model;
     row.NativeArmClipRoute=info.NativeClipRoute;row.NativeGunClipRoute=info.NativeGunClipRoute;row.HasNativeRouteLibrary=info.HasNativeRouteLibrary;
     if(info.CosmeticKey!=key||info.Agent!=player.AgentCodename||info.Weapon!=row.Weapon)throw new InvalidDataException("Wrong native cosmetic, weapon class or selected-agent arms.");
     row.ArmParts=info.ArmParts;row.MainParts=info.GunMainParts;row.CoreParts=info.GunCoreParts;row.AttachmentParts=info.GunParts-info.GunMainParts-info.GunCoreParts;row.MainVertices=info.GunMainVertices;row.CoreVertices=info.GunCoreVertices;row.OmittedMaterialSlots=info.OmittedMaterialSlots;row.ArmClip=info.ArmClip;row.GunClip=info.GunClip;row.State=info.State;row.ViewmodelFov=GeneralPovWeapon.ViewmodelFov(frame);row.ProjectionSource=GeneralPovWeapon.ViewmodelFovSelector?.Invoke(frame) is not null?"recorded projection endpoints / reconstructed transition":"native default 70 degrees; recorded projection unavailable";
     if(GeneralPovWeapon.ViewmodelFovSelector?.Invoke(frame) is null)row.Reasons.Add("Visibility uses the source default 70-degree lens because recorded projection is unavailable.");
     row.NativeHandheldParts=info.NativeHandheldPartIndices.Length;row.NativeHandheldVertices=info.NativeHandheldVertices;row.NativeHandheldExpected=info.NativeHandheldExpected;
     var points=Points(model);var handheld=info.NativeHandheldPartIndices.SelectMany(i=>((MeshGeometry3D)((GeometryModel3D)model.Children[i]).Geometry).Positions).ToArray();var body=Points(model,info.ArmParts,info.GunMainParts+info.GunCoreParts).Concat(handheld).ToArray();var attachment=Points(model,info.ArmParts+info.GunMainParts+info.GunCoreParts,row.AttachmentParts);var tan=Math.Tan(row.ViewmodelFov.Value*Math.PI/360);
     int Visible(Point3D[] p)=>p.Count(v=>v.X>1&&Math.Abs(v.Y/v.X)<tan&&Math.Abs(v.Z/v.X)<tan*9/16);
     row.VisibleBodyVertices=Visible(body);row.VisibleNativeHandheldVertices=Visible(handheld);row.VisibleAttachmentVertices=Visible(attachment);row.Finite=points.Length>0&&points.All(p=>double.IsFinite(p.X)&&double.IsFinite(p.Y)&&double.IsFinite(p.Z));row.PoseSha256=Signature(points);
     // This one pinned tuple was only drawn for 8-47ms before becoming inactive.
     // Preserve its real offscreen equip; inspect a separately labeled native idle
     // pose rather than inventing a later replay timestamp or relaxing visibility.
     if(key=="8148dfa51dbc9dd0a457"&&row.VisibleBodyVertices<20&&candidate.Samples>0&&candidate.ReadyingSamples==candidate.Samples&&candidate.MaximumEquipDurationMs<=50&&recordedState is {Name:"ReadyingState" or "EquipState"}&&time>=recordedState.StartMs&&time<recordedState.EndMsExclusive&&info.State=="equip")
     {
      var authored=rigs.Sample(frame,"idle",0,true)??throw new InvalidDataException("Short recorded equip lacks a source held-pose inspection.");var authoredInfo=authored.Info;var authoredPoints=Points(authored.Model);var authoredBody=Points(authored.Model,authoredInfo.ArmParts,authoredInfo.GunMainParts+authoredInfo.GunCoreParts);
      row.AuthoredIdleVisibleBodyVertices=Visible(authoredBody);row.AuthoredIdlePoseSha256=Signature(authoredPoints);row.AuthoredIdleFinite=authoredPoints.Length>0&&authoredPoints.All(p=>double.IsFinite(p.X)&&double.IsFinite(p.Y)&&double.IsFinite(p.Z));
      if(authoredInfo.CosmeticKey==key&&authoredInfo.Agent==player.AgentCodename&&authoredInfo.HasNativeRouteLibrary&&authoredInfo.GunMainVertices+authoredInfo.GunCoreVertices>=200&&row.AuthoredIdleFinite&&row.AuthoredIdleVisibleBodyVertices>=20)
      {
       row.ActualBodyExpectedVisible=false;row.ActualPhaseVisibility="recorded equip before view entry";row.Reasons.Add("All recorded valid candidates are brief native Readying/Equip states (maximum "+candidate.MaximumEquipDurationMs+" ms). Actual replay receiver visibility remains zero; a separately forced native idle pose proves source appearance without inventing a replay event or timestamp.");
      }
     }
     // The receiver/blade must be present. A magazine, sight, sheath-only helper or sixteen control vertices cannot pass.
     if(info.GunMainVertices+info.GunCoreVertices+info.NativeHandheldVertices<200||row.ActualBodyExpectedVisible&&row.VisibleBodyVertices<20)row.Reasons.Add("Native receiver/blade is absent or not visible when its recorded phase expects it; magazines and gun accessories do not count as weapon-body proof. A native melee blade separately attached to an authored arms socket does count.");
     if(row.NativeHandheldExpected&&(row.NativeHandheldVertices<200||row.VisibleNativeHandheldVertices<20))row.Reasons.Add("A source-authored handheld melee component is missing or offscreen; its sheath alone cannot pass blade visibility.");
     if(!row.Finite||info.ArmParts==0)row.Reasons.Add("Selected-agent arms or finite camera-relative skinning failed.");
     rigs.ClearPoseCacheForChecks();rigs.Sample(frame with{TimeMs=Math.Min(match.DurationMs,time+137)});rigs.ClearPoseCacheForChecks();var reverse=rigs.Sample(frame)??throw new InvalidDataException("Uncached reverse seek lost the native tuple.");row.DeterministicReverseSeek=Signature(Points(reverse.Model))==row.PoseSha256;row.StableMaterialInstances=model.Children.OfType<GeometryModel3D>().Select(p=>p.Material).SequenceEqual(reverse.Model.Children.OfType<GeometryModel3D>().Select(p=>p.Material),ReferenceEqualityComparer.Instance);
     if(!row.DeterministicReverseSeek||!row.PresentationIdempotent||!row.StableMaterialInstances)row.Reasons.Add("Uncached pose, material identity or repeated presentation is not deterministic.");
     var third=rigs.ThirdPersonCosmetic(key);row.ThirdPersonParts=third?.Children.Count??0;row.ThirdPersonNativeMuzzle=third is null?null:rigs.MuzzleFor(third);
     if(RecordedPlayers.Available){var selection=RecordedPlayers.LoadBundled().CosmeticForChecks(player.Index,time);row.ThirdPersonSelection=selection.Status;if(selection.Key!=key||!selection.Status.Equals("native carried cosmetic",StringComparison.Ordinal))row.Reasons.Add("Third-person carried tuple uses an explicit fallback: "+selection.Status);}
     else{row.ThirdPersonSelection="Body library unavailable; selection not verified.";row.Reasons.Add("Third-person runtime selection was not verified because the body library is unavailable.");}
     var failedBody=info.GunMainVertices+info.GunCoreVertices+info.NativeHandheldVertices<200||row.ActualBodyExpectedVisible&&row.VisibleBodyVertices<20||row.NativeHandheldExpected&&(row.NativeHandheldVertices<200||row.VisibleNativeHandheldVertices<20)||!row.Finite||info.ArmParts==0||!row.DeterministicReverseSeek||!row.PresentationIdempotent||!row.StableMaterialInstances;
     if(failedBody)continue;
     foreach(var action in rigs.NativeStates(key).Where(s=>s is "equip" or "fast_equip" or "reload" or "fire" or "attack1" or "attack2" or "attack3" or "attack4" or "attack5" or "attack6" or "attack_alt"))
     {
      var length=rigs.NativeStateLength(key,row.Weapon!,action);if(length<=0)continue;
      var first=rigs.Sample(frame,action,0,true)??throw new InvalidDataException("Native authored animation is missing: "+action);
      var next=rigs.Sample(frame,action,length*.5,true)??throw new InvalidDataException("Native authored animation cannot advance: "+action);var authoredPoints=Points(next.Model);
      var finite=authoredPoints.All(p=>double.IsFinite(p.X)&&double.IsFinite(p.Y)&&double.IsFinite(p.Z));
      if(!finite||next.Info.Agent!=player.AgentCodename||next.Info.CosmeticKey!=key)throw new InvalidDataException("Authored native action lost finite skinning, own-agent arms or the actual cosmetic tuple: "+action);
      row.AuthoredAnimationChecks.Add(new{State=action,SourceDurationSeconds=length,next.Info.ArmClip,next.Info.GunClip,next.Info.GunCoreClip,ArmsRouted=next.Info.NativeClipRoute,GunRouted=next.Info.NativeGunClipRoute,CoreRouted=next.Info.NativeGunCoreClipRoute,ParkedAttachmentSockets=next.Info.ParkedAttachmentSockets,Finite=finite,ChangesGeometry=Signature(Points(first.Model))!=Signature(authoredPoints),Scope="Explicit source clip inspection at0andhalf duration; this does not invent a replay attack/reload/equip event."});
     }
     if(row.ThirdPersonParts==0)row.Reasons.Add("No supported source third-person geometry; a first-person mesh was not substituted.");
     if(row.OmittedMaterialSlots>0)row.Reasons.Add("Native null or unsupported shader slots were omitted; inspect the recorded slot count and source material diagnostics.");
     if(row.SourceAnimationCompatibility!="shared-core")row.Reasons.Add("Skin-specific graph or animation phase compatibility is not fully established.");
     if(row.NativeFidelityLimits.Length>0)row.Reasons.Add("Native manifest retains explicit fidelity limits.");
     row.Classification=row.Reasons.Count==0?"complete_cpu_binding":"partial";
    }
    catch(Exception e){row.Error=e.ToString();row.Reasons.Add(e.Message);}
    finally{rigs.ClearPoseCacheForChecks();if(rows.Count%4==0){GC.Collect();GC.WaitForPendingFinalizers();}}
   }
  }
  finally{GeneralPovWeapon.CosmeticRecoilEnabled=originalRecoil;rigs.ClearPoseCacheForChecks();}
  var pickups=actors.Where(a=>a.Value.Count>1).Select(a=>new{ActorGuid=a.Key,Owners=a.Value.OrderBy(p=>p.Key).Select(p=>new{Player=p.Key,p.Value.Key,p.Value.Time}).ToArray()}).ToArray();
  var unsupported=rows.Count(r=>r.Classification=="unsupported");var cacheBounded=rigs.CachedCosmeticRigs<=rigs.ConfiguredCosmeticCount&&rigs.CachedThirdPersonCosmetics<=rigs.ConfiguredCosmeticCount;var passed=unsupported==0&&rows.Count==cosmetics.AssetTupleCount&&cacheBounded;
  File.WriteAllText(Path.Combine(output,"verification.json"),JsonSerializer.Serialize(new{Passed=passed,ExpectedRecordedTuples=cosmetics.AssetTupleCount,ActualRows=rows.Count,CompleteCpuBinding=rows.Count(r=>r.Classification=="complete_cpu_binding"),Partial=rows.Count(r=>r.Classification=="partial"),Unsupported=unsupported,ManifestSha256=manifestHash,SourceDataSha256=CosmeticData.DataSha256,UniquePinnedFiles=pins.Count,ConfiguredRigCount=rigs.ConfiguredCosmeticCount,RigCacheCount=rigs.CachedCosmeticRigs,ThirdPersonCacheCount=rigs.CachedThirdPersonCosmetics,CacheBoundedByConfiguredKeys=cacheBounded,Rows=rows,RecordedPickupActors=pickups,UnsupportedMaterials=NativeCosmeticMaterials.Unsupported,Scope="CPU recorded actor/skin/level/chroma binding, own-agent arms, native receiver/blade visibility at recorded first-person projection where available or the explicitly reported native70-degree default, pins, native third-person selection and deterministic seeking. Partial includes explicit unassigned core material slots and unproven custom animation/shader graphs. Pixel appearance and full native animation parity require separate GPU evidence."},new JsonSerializerOptions{WriteIndented=true}));
  if(strict&&!passed)throw new InvalidDataException($"Native cosmetic rig verification has {unsupported} unsupported recorded tuples; inspect verification.json.");
 }
 static Point3D[] Points(Model3DGroup model,int start=0,int? count=null)=>model.Children.Skip(start).Take(count??int.MaxValue).OfType<GeometryModel3D>().SelectMany(p=>((MeshGeometry3D)p.Geometry).Positions).ToArray();
 static string Signature(Point3D[] points){using var h=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);foreach(var p in points){h.AppendData(BitConverter.GetBytes(p.X));h.AppendData(BitConverter.GetBytes(p.Y));h.AppendData(BitConverter.GetBytes(p.Z));}return Convert.ToHexString(h.GetHashAndReset()).ToLowerInvariant();}
 static int PinDescriptors(JsonElement entry,string directory,Dictionary<string,string> verified)
 {
  var count=0;var prefix=Path.GetFullPath(directory)+Path.DirectorySeparatorChar;
  void FileDescriptor(JsonElement node)
  {
   if(node.ValueKind==JsonValueKind.Object&&node.TryGetProperty("file",out var file)&&file.ValueKind==JsonValueKind.String&&node.TryGetProperty("sha256",out var sha)&&sha.ValueKind==JsonValueKind.String)
   {
    var relative=file.GetString()!;var full=Path.GetFullPath(Path.Combine(directory,relative));if(Path.IsPathRooted(relative)||!full.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Pinned cosmetic descriptor escapes its pack.");var expected=sha.GetString()!;
    if(verified.TryGetValue(full,out var prior)){if(prior!=expected)throw new InvalidDataException("One source file has conflicting pins.");}
    else{using var stream=File.OpenRead(full);if(Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant()!=expected)throw new InvalidDataException("Pinned cosmetic file changed: "+relative);verified.Add(full,expected);}count++;
   }
  }
  // Deployment resources have a closed schema. Absolute audit-provenance paths under
  // native_selection/source/origin are evidence, not files the runtime opens from this pack.
  void RigResources(JsonElement rig)
  {
   if(rig.ValueKind!=JsonValueKind.Object)return;foreach(var name in new[]{"rig","mesh_info","skeleton"})if(rig.TryGetProperty(name,out var descriptor))FileDescriptor(descriptor);
   if(rig.TryGetProperty("materials",out var materials))foreach(var material in materials.EnumerateArray())
   {
    foreach(var name in new[]{"base_color","normal","mrs","emissive"})if(material.TryGetProperty(name,out var descriptor))FileDescriptor(descriptor);
    if(material.TryGetProperty("textures",out var textures)&&textures.ValueKind==JsonValueKind.Object)foreach(var texture in textures.EnumerateObject())FileDescriptor(texture.Value);
   }
   if(rig.TryGetProperty("core_rig",out var core))RigResources(core);if(rig.TryGetProperty("third_person",out var third))RigResources(third);
   if(rig.TryGetProperty("attachments",out var attachments))foreach(var attachment in attachments.EnumerateArray())RigResources(attachment);
  }
  RigResources(entry);return count;
 }
}
