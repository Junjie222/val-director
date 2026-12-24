using System.IO;
using System.Text.Json;

namespace ValorantMvm;

internal static partial class NativeVfxScene
{
 readonly record struct RecordedComponent(int SourceRowIndex,string Name);
 sealed record RecordedWorldWindow(RecordedAbilityEffects.Effect Effect,NativeVfx.Hud Component,NativeVfx.ParticleSystemData System,long EndMs);
 sealed record RecordedWorldAssets(NativeVfx Bundle,string ManifestPin,RecordedWorldWindow[] Windows)
 {
  readonly HashSet<string> materialOmissions=new(StringComparer.Ordinal);
  internal void OmitMaterial(string part)
  {
   if(part.Length>512)part=part[..512];
   lock(materialOmissions)if(materialOmissions.Count<128&&materialOmissions.Add(part))
    System.Diagnostics.Trace.TraceWarning("Recorded world VFX omitted an unverified material: {0}",part);
  }
 }
 static readonly object recordedWorldGate=new();
 readonly record struct RecordedWorldConfig((string Directory,string Pin)? Assets,bool Invalid=false);
 static (ReplayPack Pack,string AppRoot,string? DataRoots,RecordedWorldConfig Config)? localRecordedWorld;
 static (ReplayPack Pack,string Directory,string Pin)? recordedWorldKey;
 static RecordedWorldAssets? recordedWorldAssets;
 static long recordedWorldRefreshRequest;
 internal enum RecordedWorldAssetStatus { Disabled,NeedsPlayers,Unconfigured,Pending,Unavailable,NoBindings,Bound }

 static bool RecordedWorldDisabled=>Environment.GetEnvironmentVariable("MVM_NATIVE_VFX_OFF")=="1"||
  Environment.GetEnvironmentVariable("MVM_ABILITIES_OFF")=="1"||Environment.GetEnvironmentVariable("MVM_RECORDED_KIT_VFX_OFF")=="1";

 static (string Directory,string Pin)? ReadLocalRecordedWorldSelection(string appRoot,string build)
 {
  if(!AutomaticReplayInventory.IsFullReplayBuild(build)||appRoot.StartsWith(@"\\",StringComparison.Ordinal))return null;
  return ReadRecordedWorldSelection(Path.Combine(appRoot,"packs"),build);
 }

 static string RecordedWorldLocalPath(string path)
 {
  if(!Path.IsPathFullyQualified(path))
   throw new InvalidDataException("Recorded VFX selection must use a fully qualified local path.");
  var full=Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
  if(full.StartsWith(@"\\",StringComparison.Ordinal))
   throw new InvalidDataException("Recorded VFX selection cannot use network or device paths.");
  if(full.AsSpan(Path.GetPathRoot(full)!.Length).Contains(':'))
   throw new InvalidDataException("Recorded VFX selection cannot use alternate data streams.");
  ReplayPreparationPaths.NoReparse(full);
  return full;
 }

 static (string Directory,string Pin)? ReadRecordedWorldSelection(string packsRoot,string build)
 {
  if(!AutomaticReplayInventory.IsFullReplayBuild(build))return null;
  var directory=ReplayPreparationPaths.Inside(RecordedWorldLocalPath(packsRoot),Path.Combine("recorded-vfx",build));
  try
  {
   using var json=ReplayPreparationPaths.ReadJson(Path.Combine(directory,"selection.json"),4096);
   var selection=json.RootElement;
   if(selection.ValueKind!=JsonValueKind.Object||selection.EnumerateObject().Count()!=3||
      NativeVfx.Text(selection,"schema")!="mvm-recorded-vfx-selection-1"||
      NativeVfx.Text(selection,"replay_build")!=build||
      NativeVfx.Text(selection,"manifest_sha256") is not { } pin||!ReplayPreparationPaths.IsSha(pin))
    throw new InvalidDataException("Recorded VFX selection must name this replay build and its asset manifest SHA-256.");
   return (directory,pin.ToLowerInvariant());
  }
  catch(FileNotFoundException){return null;}
  catch(DirectoryNotFoundException){return null;}
 }

 static RecordedWorldConfig? RecordedWorldOverride()
 {
  var directory=Environment.GetEnvironmentVariable("MVM_RECORDED_VFX_DIR");
  var pin=Environment.GetEnvironmentVariable("MVM_RECORDED_VFX_MANIFEST_SHA256");
  // An explicit diagnostic selection takes precedence as a pair.
  if(directory is null&&pin is null)return null;
  if(string.IsNullOrWhiteSpace(directory)||!ReplayPreparationPaths.IsSha(pin))return new(null,Invalid:true);
  try{return new((RecordedWorldLocalPath(directory),pin!.ToLowerInvariant()));}
  catch(Exception error)when(RecordedAssetFailure(error)){return new(null,Invalid:true);}
 }

 static RecordedWorldConfig ReadRecordedWorldConfiguration(string root,string build)
 {
  try
  {
   if(!AutomaticReplayInventory.IsFullReplayBuild(build))return new(null);
   // The app-local receipt is authoritative, including a malformed receipt: never silently fall back.
   if(ReadLocalRecordedWorldSelection(root,build) is { } local)return new(local);
   var localRoot=RecordedWorldLocalPath(Path.Combine(root,"packs"));
   (string Directory,string Pin)? selected=null;
   foreach(var assetRoot in ReplayPacks.AssetRoots(root).Select(RecordedWorldLocalPath)
    .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
   {
    if(assetRoot.Equals(localRoot,StringComparison.OrdinalIgnoreCase))continue;
    if(ReadRecordedWorldSelection(assetRoot,build) is not { } candidate)continue;
    // Equal manifest pins at different locations can still have different/missing payloads.
    if(selected is not null)throw new InvalidDataException("Multiple external recorded VFX selections match this replay build.");
    selected=candidate;
   }
   return new(selected);
  }
  catch(Exception error)when(RecordedAssetFailure(error))
  {
   System.Diagnostics.Trace.TraceWarning("Recorded world VFX selection unavailable: {0}",error.Message);
   return new(null,Invalid:true);
  }
 }

 // Poll only exact-build receipts, not a recursive asset tree or unpinned VFX metadata.
 internal static string[] RecordedWorldSelectionFiles(string assetRoot)
 {
  try
  {
   var root=ReplayPreparationPaths.Inside(RecordedWorldLocalPath(assetRoot),"recorded-vfx");
   if(!Directory.Exists(root))return [];
   var options=new EnumerationOptions{AttributesToSkip=FileAttributes.System};
   return Directory.EnumerateDirectories(root,"*",options)
    .Where(path=>AutomaticReplayInventory.IsFullReplayBuild(Path.GetFileName(path))&&!LinkPaths.IsLink(path))
    .Select(path=>ReplayPreparationPaths.Inside(path,"selection.json")).Order(StringComparer.OrdinalIgnoreCase).ToArray();
  }
  catch(Exception error)when(RecordedAssetFailure(error)){return [];}
 }

 static RecordedWorldConfig RecordedWorldConfiguration(ReplayPack pack)
 {
  if(RecordedWorldOverride() is { } configured)return configured;
  var root=AppContext.BaseDirectory;
  var dataRoots=Environment.GetEnvironmentVariable("MVM_DATA_ROOTS");
  lock(recordedWorldGate)
  {
   if(localRecordedWorld is { } cached&&ReferenceEquals(cached.Pack,pack)&&cached.AppRoot==root&&cached.DataRoots==dataRoots)return cached.Config;
   var config=ReadRecordedWorldConfiguration(root,pack.Build);
   localRecordedWorld=(pack,root,dataRoots,config);
   return config;
  }
 }

 internal static async Task<bool> RefreshRecordedWorldAsync(ReplayPack pack,Func<bool> canPublish)
 {
  var selection=ReplayPacks.ActiveSelection;
  if(!ReferenceEquals(selection.Pack,pack)||pack.BuiltIn||pack.RecordedEffects is not { } layer)return false;
  var request=Interlocked.Increment(ref recordedWorldRefreshRequest);
  var root=AppContext.BaseDirectory;
  var dataRoots=Environment.GetEnvironmentVariable("MVM_DATA_ROOTS");
  (RecordedWorldConfig Config,bool Local) ReadConfiguration()=>RecordedWorldOverride() is { } configured
   ?(configured,false):(ReadRecordedWorldConfiguration(root,pack.Build),true);
  var candidate=await Task.Run(()=>
  {
   var config=ReadConfiguration();
   var assets=config.Config.Assets is { } selected?LoadRecordedWorldAssets(pack,layer,selected.Directory,selected.Pin):null;
   return (Configuration:config.Config,config.Local,Assets:assets,Unchanged:config==ReadConfiguration());
  });
  if(!candidate.Unchanged||!canPublish())return false;
  lock(recordedWorldGate)
  {
   if(request!=Volatile.Read(ref recordedWorldRefreshRequest)||ReplayPacks.ActiveSelection!=selection||
      root!=AppContext.BaseDirectory||dataRoots!=Environment.GetEnvironmentVariable("MVM_DATA_ROOTS")||
      RecordedWorldOverride()!=(candidate.Local?(RecordedWorldConfig?)null:candidate.Configuration))return false;
   localRecordedWorld=candidate.Local?(pack,root,dataRoots,candidate.Configuration):null;
   // An unchanged verified bundle can keep its warmed mesh and material caches.
   if(candidate.Configuration.Assets is { } key&&candidate.Assets is { } verified&&SameRecordedWorldKey(pack,key.Directory,key.Pin))
    recordedWorldAssets??=verified;
   else recordedWorldAssets=candidate.Assets;
   recordedWorldKey=candidate.Configuration.Assets is { } selected?(pack,selected.Directory,selected.Pin):null;
   return true;
  }
 }

 internal static void RediscoverRecordedWorld(bool retryOnly=false)
 {
  lock(recordedWorldGate)
  {
   // Inventory changes invalidate selection discovery and any in-flight publication, even with a warm bundle.
   Interlocked.Increment(ref recordedWorldRefreshRequest);
   localRecordedWorld=null;
   if(retryOnly&&recordedWorldAssets is not null)return;
   recordedWorldKey=null;
   recordedWorldAssets=null;
  }
 }

 static bool SameRecordedWorldKey(ReplayPack pack,string directory,string pin)=>recordedWorldKey is { } key&&
  ReferenceEquals(key.Pack,pack)&&key.Directory==directory&&key.Pin==pin;

 // The Info panel reports the local selection and existing raster catalog without opening a bundle or sampling a particle.
 internal static (RecordedWorldAssetStatus Status,int Bindings) RecordedWorldStatus(ReplayPack pack)
 {
  if(!ReferenceEquals(ReplayPacks.Active,pack)||pack.BuiltIn||
     pack.RecordedEffects is not { } layer||!File.Exists(layer.Path))return (RecordedWorldAssetStatus.Unavailable,0);
  if(RecordedWorldDisabled||!EffectSwitches.AbilitiesOn)return (RecordedWorldAssetStatus.Disabled,0);
  if(!RecordedPlayers.Available)return (RecordedWorldAssetStatus.NeedsPlayers,0);
  var selection=RecordedWorldConfiguration(pack);
  if(selection.Assets is not { } config)return (selection.Invalid?RecordedWorldAssetStatus.Unavailable:RecordedWorldAssetStatus.Unconfigured,0);
  lock(recordedWorldGate)
  {
   if(!SameRecordedWorldKey(pack,config.Directory,config.Pin))return (RecordedWorldAssetStatus.Pending,0);
   if(recordedWorldAssets is not { } assets)return (RecordedWorldAssetStatus.Unavailable,0);
   return assets.Windows.Length==0?(RecordedWorldAssetStatus.NoBindings,0):(RecordedWorldAssetStatus.Bound,assets.Windows.Length);
  }
 }

 internal static IReadOnlyList<Part> RasterWorld(ReplayFrame frame)
 {
  if(!EffectSwitches.AbilitiesOn)return [];
  var (pack,version)=ReplayPacks.ActiveSelection;
  var shared=Enabled;
  var parts=SampleRecordedWorld(frame,pack,shared,out var claimed);
  if(ReplayPacks.ActiveSelection.Version!=version)return [];
  // Append to the same buffer so the two routes share the primitive group order.
  if(shared)AddVersionedWorld(parts,frame,pack,null,claimed);
  else AddUnsharedWorld(parts,frame,pack);
  AddSpikeEffects(parts,frame,null);
  return ReplayPacks.ActiveSelection.Version==version?Sorted(parts):[];
 }

 // MVM_PINNED_WORLD_ACTORS_OFF=1: the pinned per-build pack draws only its recorded player effects, as before.
 static readonly bool pinnedActorsOff=Environment.GetEnvironmentVariable("MVM_PINNED_WORLD_ACTORS_OFF")=="1";
 static bool PinnedActorsConfigured(ReplayPack pack)=>!pinnedActorsOff&&AbilityData.Available&&!pack.BuiltIn&&pack.RecordedEffects is { } layer&&File.Exists(layer.Path)&&
  RecordedPlayers.Available&&!RecordedWorldDisabled&&RecordedWorldConfiguration(pack).Assets is not null;
 // True when world actors can be drawn for the active replay by any route (whole shared bundle, a scoped claim or the pinned pack).
 internal static bool WorldActorsPossible=>Enabled||ScopedEnabled||PinnedActorsConfigured(ReplayPacks.Active)||SmokesByNameOn;
 // Recorded world actors (smoke zones, projectiles, ability pawns) of the classes the pinned per-build pack carries, drawn from
 // that pack's own assets. The pack is exported from the replay's own game build and declares it, so no cross-build claim is
 // involved. Parts keep the pack's pin, like its recorded player effects. Returns the pack's bundle when it could be read.
 static NativeVfx? AddPinnedWorldActors(List<Part> parts,ReplayFrame frame,ReplayPack pack,ICollection<string>? notes=null)
 {
  if(!PinnedActorsConfigured(pack)||pack.RecordedEffects is not { } layer||RecordedWorldConfiguration(pack).Assets is not { } config)return null;
  var assets=GetRecordedWorldAssets(pack,layer,config.Directory,config.Pin);
  if(assets is null||!ReferenceEquals(ReplayPacks.Active,pack))return null;
  var first=parts.Count;
  try
  {
   AddSharedWorld(parts,frame,notes,null,true,assets.Bundle);
   var kept=first;
   for(var i=first;i<parts.Count;i++)if(parts[i].Surface.PinnedTexture)parts[kept++]=parts[i] with{RecordedAssetPin=assets.ManifestPin};
   parts.RemoveRange(kept,parts.Count-kept);
   return assets.Bundle;
  }
  catch(Exception error)when(RecordedAssetFailure(error))
  {
   parts.RemoveRange(first,parts.Count-first);
   System.Diagnostics.Trace.TraceWarning("Pinned world actors skipped: {0}",error.Message);
   return null;
  }
 }

 // The pinned-only route is retained for callers that isolate this asset path.
 internal static IReadOnlyList<Part> RecordedWorld(ReplayFrame frame)
  =>Enabled?[]:Sorted(SampleRecordedWorld(frame,ReplayPacks.Active,false,out _));

 static List<Part> SampleRecordedWorld(ReplayFrame frame,ReplayPack pack,bool shared,out HashSet<RecordedComponent>? claimed)
 {
  claimed=null;
  if(pack.BuiltIn||pack.RecordedEffects is not { } layer||!File.Exists(layer.Path)||
     !RecordedPlayers.Available||RecordedWorldDisabled||RecordedWorldConfiguration(pack).Assets is not { } config)return [];
  var assets=GetRecordedWorldAssets(pack,layer,config.Directory,config.Pin);
  if(assets is null||assets.Windows.Length==0||!ReferenceEquals(ReplayPacks.Active,pack))return [];
  var sharedKit=shared?KitCatalogFor(pack):null;
  try
  {
   var parts=new List<Part>();
   HashSet<RecordedComponent>? emitted=null;
   var time=frame.TimeMs;
   var view=View.Of(frame.Camera);
   var match=MatchData.LoadForPack(pack);
   var povOwner=frame.Pov!=PovKind.None&&frame.PovBodyGuid>0?match.IndexOfGuid(frame.PovBodyGuid):-1;
   var keep=SourceFilter;
   using var auditOff=NativeVfx.CacheAuditOff();
   // Both bundles can draw on one raster frame. Keep the shared bundle's paused-frame cache in that case.
   using var particleScope=BeginParticleSamples(frame,assets.Bundle,cache:!shared);
   foreach(var window in assets.Windows)
   {
    var fx=window.Effect;
    if(fx.OwnerPawn is not { } pawn||time<fx.TimeMs||time>=window.EndMs||
       fx.Player==povOwner||frame.HidesPlayer(fx.Player)||match.RecordedPawnAt(fx.Player,time)!=pawn||
       sharedKit?.ReservedForDedicatedRoute(fx.Path)==true)continue;
    if(!ReferenceEquals(ReplayPacks.Active,pack))return [];
    var bone=window.Component.AttachPoint!;
    if(RecordedPlayers.LoadBundled().BoneFrameUe(fx.Player,time,bone) is not { } pose)continue;
    var transform=EmitterLocal(window.Component);transform.Append(pose);
    var age=(time-fx.TimeMs)/1000d;
    var stopAge=(window.EndMs-fx.TimeMs)/1000d;
    var source=$"{fx.Path} / {window.Component.Component} / player {fx.Player}";
    var first=parts.Count;
    AddSystem(parts,assets.Bundle,window.System,new(_=>transform,age,stopAge,
     unchecked((fx.EffectId??0)*7919+fx.Player*31+Stable(window.Component.Component)),source),view,false,omitMaterial:assets.OmitMaterial);
    var kept=first;
    for(var i=first;i<parts.Count;i++)
    {
     var part=parts[i];
     if(part.Surface.PinnedTexture&&(keep is null||keep(part.Source)))
      parts[kept++]=part with{RecordedAssetPin=assets.ManifestPin};
    }
    parts.RemoveRange(kept,parts.Count-kept);
    // The row index is scoped to this active pack's validated effects layer.
    // A material rejection, missing pose or empty emitter frame leaves the shared component eligible.
    if(shared&&kept>first)(emitted??=[]).Add(new(fx.SourceRowIndex,window.Component.Component));
   }
   if(!ReferenceEquals(ReplayPacks.Active,pack))return [];
   claimed=emitted;
   return parts;
  }
  catch(Exception error)when(RecordedAssetFailure(error))
  {
   lock(recordedWorldGate)if(ReferenceEquals(recordedWorldAssets,assets))recordedWorldAssets=null;
   System.Diagnostics.Trace.TraceWarning("Recorded world VFX disabled: {0}",error.Message);
   return [];
  }
 }

 static RecordedWorldAssets? GetRecordedWorldAssets(ReplayPack pack,PackLayer layer,string directory,string pin)
 {
  lock(recordedWorldGate)
  {
   if(SameRecordedWorldKey(pack,directory,pin))return recordedWorldAssets;
   recordedWorldKey=(pack,directory,pin);
   recordedWorldAssets=null;
   return recordedWorldAssets=LoadRecordedWorldAssets(pack,layer,directory,pin);
  }
 }

 static RecordedWorldAssets? LoadRecordedWorldAssets(ReplayPack pack,PackLayer layer,string directory,string pin)
 {
  try
  {
   var bundle=NativeVfx.LoadRecordedAssets(directory,pin,pack.Build,out _);
   var match=MatchData.LoadForPack(pack);
   var windows=new List<RecordedWorldWindow>();
   foreach(var effect in RecordedAbilityEffects.LoadWithMatch(layer,pack,match).Effects)
   {
    if(effect.Kind!="play"||effect.Basis!="recorded"||effect.OwnerPawn is not { } pawn||effect.StopMs is not { } stop||
       bundle.ActorFor(effect.Path) is not { } actor||actor.Path!=effect.Path||actor.Alliance.Length!=0)continue;
    var end=pawn.LimitEnd(AgentKitStates.OwnerEndMs(match,effect.Player,effect.TimeMs,stop));
    if(end<=effect.TimeMs)continue;
    foreach(var component in actor.HudParticles)
    {
     if(!component.ExplicitActivation||!component.StartActive||component.Camera||component.CosmeticMesh||component.Duration is not null||
        component.Key!="EmitterTemplate3P"||component.Perspective!="3P"||
        component.Socket is not null||string.IsNullOrEmpty(component.AttachPoint)||
        bundle.System(component.Particle) is not {Emitters.Length:>0} system)continue;
     var kept=RecordedWorldEmitters(system);if(kept.Length==0)continue;
     windows.Add(new(effect,component,kept.Length==system.Emitters.Length?system:system with{Emitters=kept},end));
    }
   }
   return new(bundle,pin.ToLowerInvariant(),[..windows]);
  }
  catch(Exception error)when(RecordedAssetFailure(error))
  {
   System.Diagnostics.Trace.TraceWarning("Recorded world VFX unavailable: {0}",error.Message);
   return null;
  }
 }

 // MVM_RECORDED_VFX_WHOLE_SYSTEMS=1: the earlier rule (a system draws only when every emitter can be placed by this route, and
 // modules without an effect here count as unknown).
 static readonly bool wholeSystemsOnly=Environment.GetEnvironmentVariable("MVM_RECORDED_VFX_WHOLE_SYSTEMS")=="1";
 // The emitters of a system this route can place on a recorded owner. An emitter it cannot place (world space, an unknown module,
 // or one that needs the owner's velocity, team or travel) is left out rather than approximated, and so is an emitter that only
 // spawns from a left-out emitter's events. The system then draws without them; each such system is named once in the trace.
 internal static NativeVfx.Emitter[] RecordedWorldEmitters(NativeVfx.ParticleSystemData system)
 {
  var kept=system.Emitters.Where(RecordedWorldEmitter).ToList();
  if(wholeSystemsOnly)return kept.Count==system.Emitters.Length?[..kept]:[];
  for(var changed=true;changed;)
  {
   var generated=kept.SelectMany(e=>e.Generates??[]).Select(g=>g.Name).ToHashSet(StringComparer.Ordinal);
   var next=kept.Where(e=>e.Receives is null||generated.Contains(e.Receives.Name)).ToList();changed=next.Count!=kept.Count;kept=next;
  }
  if(kept.Count!=system.Emitters.Length)
   System.Diagnostics.Trace.TraceInformation("Recorded world VFX {0}: drawing {1} of {2} emitters; left out: {3}",system.Path,kept.Count,system.Emitters.Length,string.Join(", ",system.Emitters.Except(kept).Select(e=>e.Name)));
  return [..kept];
 }
 static bool RecordedWorldEmitter(NativeVfx.Emitter emitter)
 {
  if(!emitter.LocalSpace||emitter.Kind is not ("sprite" or "mesh"))return false;
  foreach(var module in emitter.Modules)
  {
   var type=NativeVfx.ModuleType(module);
   var known=NativeVfx.EvaluatedModules.Contains(type)||!wholeSystemsOnly&&(NativeVfx.NoEffectModules.ContainsKey(type)||NativeVfx.MaterialFedModules.ContainsKey(type)||type=="ParticleModuleEventGenerator");
   if(!known||
      type is "ParticleModuleTeamColor" or "ParticleModuleSpawnPerUnit" or "ParticleModuleVelocityInheritParent" or
       "ParticleModuleSourceMovement" or "ParticleModuleLocationWorldOffset" or "ParticleModuleOrbit")return false;
  }
  return true;
 }

 // An absent assignment can defer to the next source. A present but unresolved assignment cannot.
 static bool RecordedMaterialReference(JsonElement value,out string? material)
 {
  material=NativeVfx.Package(NativeVfx.Text(value,"ObjectPath"));
  return value.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)&&
   !(material is null&&NativeVfx.Text(value,"ObjectName")=="None");
 }

 static bool RecordedNamedMaterial(NativeVfx.Emitter emitter,int slot,out string? material)
 {
  material=null;
  var names=NativeVfx.Field(emitter.Required,"NamedMaterialOverrides");
  if(names.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)return false;
  if(names.ValueKind!=JsonValueKind.Array)return true;
  if(slot>=names.GetArrayLength())return false;
  var name=names[slot];
  if(name.ValueKind==JsonValueKind.Null||name.ValueKind==JsonValueKind.String&&name.GetString()=="None")return false;
  if(name.ValueKind==JsonValueKind.String&&emitter.NamedMaterials is { } resolved&&slot<resolved.Length)material=resolved[slot];
  return true;
 }

 static string? RecordedRequiredMaterial(NativeVfx.Emitter emitter)=>
  RecordedMaterialReference(NativeVfx.Field(emitter.Required,"Material"),out var material)?material:
  RecordedNamedMaterial(emitter,0,out _)?null:emitter.Material;

 static string? RecordedSpriteMaterial(NativeVfx.Emitter emitter)=>
  RecordedNamedMaterial(emitter,0,out var material)?material:RecordedRequiredMaterial(emitter);

 static string? RecordedMeshMaterial(NativeVfx.Emitter emitter,NativeVfx.MeshData mesh,int section,int slot)
 {
  foreach(var module in emitter.Modules)
  {
   if(NativeVfx.ModuleType(module)!="ParticleModuleMeshMaterial")continue;
   var materials=NativeVfx.Field(NativeVfx.Field(module,"properties"),"MeshMaterials");
   if(materials.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)continue;
   if(materials.ValueKind!=JsonValueKind.Array)return null;
   if(section<materials.GetArrayLength()&&RecordedMaterialReference(materials[section],out var material))return material;
  }
  if(RecordedNamedMaterial(emitter,slot,out var named))return named;
  return NativeVfx.Field(NativeVfx.Field(emitter.TypeData,"properties"),"bOverrideMaterial").ValueKind switch
  {
   JsonValueKind.True=>RecordedRequiredMaterial(emitter),
   JsonValueKind.False or JsonValueKind.Undefined=>slot<mesh.Slots.Length?mesh.Slots[slot]:null,
   _=>null
  };
 }

 static bool RecordedAssetFailure(Exception error)=>error is IOException or InvalidDataException or UnauthorizedAccessException or
  ArgumentException or FormatException or NotSupportedException or InvalidOperationException or KeyNotFoundException or JsonException;
}
