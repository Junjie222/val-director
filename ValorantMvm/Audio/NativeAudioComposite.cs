using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
namespace ValorantMvm;

// Deliberately narrow approval: this is not a generic weapon-family or cosmetic fallback.
sealed partial class NativeReplayAudioSession
{
 const string ApprovedClassicBridge="7b10d8c633c5da9b10d246ccc799fd08d4d1e505c4610d6ea5aba441db467cf5";
 const string CompositePolicy="source_component_normal13_delivery_v1",CosmeticUnknown="cosmetic_audio_execution_unverified";
 const string ClassicRawEvidence="25bc1adea38ff5fecf5043c82ad734cd2c70c87c0bfd289b19962dd93198b604";
 const uint ApprovedNormalEvent=493948809;
 sealed record CompositeSelection(int Index,uint Perspective,JsonElement Clip,JsonElement Membership,JsonElement Binding);

 static CompositeSourceState? LoadCompositeSource(JsonElement manifest,string root,string replay,CancellationToken token)
  =>manifest.TryGetProperty("composite_source",out var source)?new(source,root,replay,token):null;

 sealed class CompositeSourceState
 {
  readonly string root;readonly CancellationToken token;readonly JsonElement bridge,baseBridge,catalog,chain;
  readonly Dictionary<string,string> files=new(StringComparer.Ordinal);readonly Dictionary<string,string> references=new(StringComparer.Ordinal);
  readonly Dictionary<string,JsonElement> clips;readonly JsonElement[] rows,bindings;readonly HashSet<int> used=[];readonly HashSet<string> verifiedGraphs=new(StringComparer.Ordinal);
  bool verifiedSource;
  internal string CatalogRoot {get;}

  internal CompositeSourceState(JsonElement source,string root,string replay,CancellationToken token)
  {
   this.root=root;this.token=token;var approval=source.GetProperty("bridge");
   if(Pin(Text(approval,"sha256"))!=ApprovedClassicBridge)throw Bad("composite_bridge_pin_mismatch");
   bridge=Json(ReadPinned(root,Text(approval,"file"),ApprovedClassicBridge,MaxJsonBytes,token));
   if(Text(bridge,"schema")!="native-classic-audio-source-bridge/1"||Pin(Text(bridge,"source_replay_sha256"))!=Pin(replay)||Text(bridge,"source_class")!="BasePistol"||!bridge.GetProperty("source_chain_closed").GetBoolean()||!bridge.GetProperty("observed_container_join").GetBoolean()||!bridge.GetProperty("cosmetic_state_join").GetBoolean()||bridge.GetProperty("cosmetic_audio_execution_verified").ValueKind!=JsonValueKind.Null)throw Bad("Composite approval does not match the observed source scope.");
   rows=bridge.GetProperty("observed_rows").EnumerateArray().Select(v=>v.Clone()).ToArray();bindings=bridge.GetProperty("bindings").EnumerateArray().Select(v=>v.Clone()).ToArray();
   if(rows.Length!=13||bindings.Length!=13||bridge.GetProperty("observed_bridge_revision").GetInt32()!=2)throw Bad("Composite approval is not the exact thirteen-row bridge.");
   var map=source.GetProperty("artifact_map");if(map.ValueKind!=JsonValueKind.Array||map.GetArrayLength()>512)throw Bad("composite_artifact_map_invalid");
   foreach(var item in map.EnumerateArray())
   {
    var key=Key(Text(item,"source_path"));var file=Text(item,"file");_ =Inside(root,file);
    if(files.TryGetValue(key,out var existing)){if(Inside(root,existing)!=Inside(root,file))throw Bad("composite_artifact_map_invalid");}else files.Add(key,file);
   }
   CollectReferences(bridge);
   baseBridge=Json(ReadReference(bridge.GetProperty("base_source_bridge"),MaxJsonBytes));CollectReferences(baseBridge);
   catalog=Json(ReadReference(bridge.GetProperty("composite_catalog"),MaxJsonBytes));CatalogRoot=Path.GetDirectoryName(Mapped(ReferencePath(bridge.GetProperty("composite_catalog"))))!;
   if(Text(baseBridge,"schema")!="native-classic-audio-source-bridge/1"||!baseBridge.GetProperty("source_chain_closed").GetBoolean()||Text(baseBridge,"source_class")!="BasePistol"||Text(catalog,"schema")!="native-replay-audio-bank/1")throw Bad("Composite source/catalog schema differs from the approved bridge.");
   foreach(var item in catalog.GetProperty("clips").EnumerateArray())
   {Pair(item,"encoded_path","encoded_sha256");Pair(item,"composite_graph_path","composite_graph_sha256");Pair(item,"pcm_path","pcm_file_sha256");}
   foreach(var item in catalog.GetProperty("native_event_composite_memberships").EnumerateArray())
   {Pair(item,"source_event_metadata_path","source_event_metadata_sha256");Pair(item,"source_graph_path","source_graph_sha256");}
   if(files.Keys.Any(key=>!references.ContainsKey(key))||references.Keys.Any(key=>!files.ContainsKey(key)))throw Bad("composite_artifact_map_invalid");
   var proof=Json(ReadReference(bridge.GetProperty("observed_proof"),MaxJsonBytes));var proofRows=proof.GetProperty("rows").EnumerateArray().ToArray();
   if(Pin(Text(proof,"source_replay_sha256"))!=Pin(replay)||proofRows.Length!=13||!rows.Zip(proofRows).All(pair=>Same(pair.First,pair.Second)))throw Bad("Composite recorded proof differs from the approved observations.");
   ReadReference(bridge.GetProperty("composite_freeze_pins"),MaxJsonBytes);ReadReference(bridge.GetProperty("native_skin_metadata_export"),MaxJsonBytes);ReadReference(bridge.GetProperty("exact_recorded_skin_root_job"),MaxJsonBytes);
   var chains=baseBridge.GetProperty("chains").EnumerateArray().Where(c=>c.GetProperty("native_event_id").GetUInt32()==ApprovedNormalEvent).ToArray();if(chains.Length!=1)throw Bad("Composite Normal source chain is ambiguous.");chain=chains[0].Clone();
   clips=catalog.GetProperty("clips").EnumerateArray().ToDictionary(c=>Text(c,"clip_id"),c=>c.Clone(),StringComparer.Ordinal);
   for(var i=0;i<13;i++)if(bindings[i].GetProperty("observed_row_index").GetInt32()!=i||!bindings[i].GetProperty("observed_container_join").GetBoolean()||!bindings[i].GetProperty("cosmetic_state_join").GetBoolean()||bindings[i].GetProperty("base_component_native_event_id").GetUInt32()!=ApprovedNormalEvent)throw Bad("Composite observed binding is outside the approved source component.");
  }

  internal bool TrySelect(JsonElement entry,JsonElement raw,string eventId,int rate,List<NativeAudioDiagnostic> diagnostics,out CompositeSelection? selected,out string reject)
  {
   selected=null;reject="composite_observation_mismatch";
   if(!entry.TryGetProperty("composite_observed_row_index",out var number)||!number.TryGetInt32(out var index)||index is <0 or >=13){reject="composite_unobserved_row";return false;}
   var observed=rows[index];var binding=bindings[index];
   if(!raw.TryGetProperty("native_event_reference",out var reference)||reference.ValueKind!=JsonValueKind.Object)return false;
   if(reference.TryGetProperty("kind",out var kind)&&kind.GetString()=="validated_vo_event_object"){reject="composite_vo_reference_forbidden";return false;}
   if(!reference.TryGetProperty("kind",out kind)||kind.GetString()!="validated_effect_container_object"||reference.GetProperty("guid").GetUInt32()!=observed.GetProperty("container_guid").GetUInt32()||Text(reference,"package_map_path")!=Text(observed,"container_path"))return false;
   if(!raw.TryGetProperty("source_component_observed_row_index",out var rawIndex)||rawIndex.GetInt32()!=index||!raw.TryGetProperty("source_component_bridge_sha256",out var rawPin)||rawPin.GetString()!=ApprovedClassicBridge||!raw.TryGetProperty("source_component_observation",out var observation)||!Same(observation,observed))return false;
   if(!raw.TryGetProperty("evidence_kind",out var evidence)||evidence.GetString()!="recorded_replay_effect_rpc"||!raw.TryGetProperty("function_family",out var family)||family.GetString()!="replay_effect")return false;
   var origin=raw.GetProperty("source");
   if(origin.GetProperty("packet_id").GetInt64()!=observed.GetProperty("packet_id").GetInt64()||origin.GetProperty("actor_guid").GetUInt32()!=observed.GetProperty("global_actor_guid").GetUInt32()||origin.GetProperty("object_guid").GetUInt32()!=observed.GetProperty("global_object_guid").GetUInt32()||Text(origin,"function_name")!="ReplayPlayContinuousEffectAtLocation"||raw.GetProperty("delivery_time_ms").GetInt64()!=observed.GetProperty("delivery_time_ms").GetInt64()||raw.GetProperty("delivery_time_seconds").GetDouble()!=observed.GetProperty("delivery_time_seconds").GetDouble())return false;
   if(origin.GetProperty("raw_record_index").GetInt64()!=observed.GetProperty("raw_record_index").GetInt64()||origin.GetProperty("packet_ordinal").GetInt32()!=0||Text(origin,"packet_ordinal_scope")!="pinned_first100s_r2_selected_rpc_dataset"||Pin(Text(origin,"raw_evidence_sha256"))!=ClassicRawEvidence||Text(origin,"function_path")!="/Script/ShooterGame.ReplayEffectComponent:ReplayPlayContinuousEffectAtLocation"||Text(origin,"class_net_cache_path")!="/Script/ShooterGame.ReplayEffectComponent_ClassNetCache"||origin.GetProperty("function_handle").ValueKind!=JsonValueKind.Null)return false;
   if(new[]{"audio_start_ms","audio_stop_ms","audible_start_sample","audible_stop_sample","selected_media_id"}.Any(key=>!raw.TryGetProperty(key,out var value)||value.ValueKind!=JsonValueKind.Null))return false;
   if(!entry.TryGetProperty("native_media_id",out var media)||media.ValueKind!=JsonValueKind.Null||new[]{"wwise_event_id","sound_bank_id","media_id"}.Any(key=>reference.TryGetProperty(key,out var value)&&value.ValueKind!=JsonValueKind.Null)){reject="composite_media_id_forbidden";return false;}
   if(entry.TryGetProperty("cosmetic_audio_execution_verified",out var execution)&&execution.ValueKind!=JsonValueKind.Null){reject="unsupported_fidelity_status";return false;}
   if(!diagnostics.Any(d=>d.EventId==eventId&&d.Code==CosmeticUnknown)){reject="composite_required_diagnostic_missing";return false;}
   var start=checked((long)decimal.Round(observed.GetProperty("delivery_time_ms").GetInt64()*(decimal)rate/1000,0,MidpointRounding.AwayFromZero));
   if(Text(entry,"composite_policy_id")!=CompositePolicy||entry.GetProperty("start_frame").GetInt64()!=start||entry.TryGetProperty("stop_frame",out var stop)&&stop.ValueKind!=JsonValueKind.Null||entry.GetProperty("clip_offset_frames").GetInt64()!=0||Text(entry,"loop_mode")!="one_shot"||entry.GetProperty("gain_left").GetDouble()!=1||entry.GetProperty("gain_right").GetDouble()!=1||entry.GetProperty("pitch_ratio").GetDouble()!=1){reject="composite_policy_mismatch";return false;}
   reject="composite_clip_not_approved";var perspective=entry.GetProperty("perspective_state_id").GetUInt32();var clipId=Text(entry,"clip_id");
   if(entry.GetProperty("native_event_id").GetUInt32()!=ApprovedNormalEvent||!binding.GetProperty("candidate_composite_clip_ids_by_perspective").TryGetProperty(perspective.ToString(CultureInfo.InvariantCulture),out var allowed)||allowed.GetString()!=clipId||!clips.TryGetValue(clipId,out var clip))return false;
   var member=catalog.GetProperty("native_event_composite_memberships").EnumerateArray().Where(m=>Text(m,"clip_id")==clipId&&m.GetProperty("native_event_id").GetUInt32()==ApprovedNormalEvent&&m.GetProperty("perspective_state_id").GetUInt32()==perspective).ToArray();
   if(member.Length!=1||Text(clip,"sample_origin")!="NativeEventComposite"||Text(clip,"encoded_format")!="WwiseBankComposite"||clip.GetProperty("native_media_id").ValueKind!=JsonValueKind.Null||clip.GetProperty("selected_media_ids").ValueKind!=JsonValueKind.Null||clip.GetProperty("native_event_id").GetUInt32()!=ApprovedNormalEvent||clip.GetProperty("perspective_group_id").GetUInt32()!=3838734001||clip.GetProperty("perspective_state_id").GetUInt32()!=perspective)return false;
   if(used.Contains(index)){reject="duplicate_composite_observed_row";return false;}
   selected=new(index,perspective,clip,member[0].Clone(),binding);reject="";return true;
  }

  internal bool Commit(int index)=>used.Add(index);
  internal void VerifySources(CompositeSelection selection)
  {
   if(!verifiedSource)
   {
    var firing=Metadata(chain.GetProperty("source_firing_state"));var audio=Metadata(chain.GetProperty("source_audio_component"));var native=Metadata(chain.GetProperty("source_ak_event"));var bank=baseBridge.GetProperty("source_bank");
    if(Text(firing,"Type")!="FiringStateComponent"||Text(audio,"Type")!="Comp_FXC_Gun_Firing_Audio_C"||Text(native,"Type")!="AkAudioEvent"||Text(native,"Name")!="Play_Wp_Gun_Pistol_Tier1_Fire_Normal")throw Bad("Composite source CDO/event types differ from the approved chain.");
    var container=Package(Text(rows[0],"container_path"));var weapon=Text(rows[0].GetProperty("weapon_spawn"),"ReplicationClassPath");
    if(Package(Text(firing.GetProperty("Outer"),"ObjectPath"))!=weapon||Package(Text(audio.GetProperty("Outer"),"ObjectPath"))!=container||!firing.GetProperty("Properties").GetProperty("StateEffects").EnumerateArray().Any(e=>Package(Text(e.GetProperty("Effect").GetProperty("EffectType"),"ObjectPath"))==container))throw Bad("Composite firing CDO does not select the observed container.");
    var eventPackage=Text(native,"Package");
    if(!HasObjectPackage(audio.GetProperty("Properties").GetProperty("Gun Shot Sound FX"),eventPackage))throw Bad("Composite audio component does not select the pinned native event.");
    var language=native.GetProperty("EventCookedData").GetProperty("EventLanguageMap").EnumerateArray().Where(l=>Text(l.GetProperty("Key"),"LanguageName")=="SFX").ToArray();
    if(language.Length!=1||language[0].GetProperty("Value").GetProperty("EventId").GetUInt32()!=ApprovedNormalEvent||!SourceIds(language[0].GetProperty("Value"),"SoundBankId").Contains(bank.GetProperty("native_soundbank_id").GetUInt32()))throw Bad("Composite event/bank source membership is not closed.");
    VerifySkinRoots();ReadReference(bank,MaxSourceBankBytes);verifiedSource=true;
   }
   var clip=selection.Clip;var id=Text(clip,"clip_id");if(verifiedGraphs.Contains(id))return;
   var membership=selection.Membership;var bankRef=baseBridge.GetProperty("source_bank");
   if(clip.GetProperty("native_soundbank_id").GetUInt32()!=bankRef.GetProperty("native_soundbank_id").GetUInt32()||Pin(Text(clip,"encoded_sha256"))!=Pin(Text(bankRef,"sha256"))||Pin(Text(clip,"composite_graph_sha256"))!=Pin(Text(membership,"source_graph_sha256"))||Text(clip,"composite_graph_path")!=Text(membership,"source_graph_path")||Pin(Text(membership,"source_event_metadata_sha256"))!=Pin(Text(chain.GetProperty("source_ak_event"),"sha256")))throw Bad("Composite catalog source pins differ from the approved chain.");
   var branches=chain.GetProperty("perspective_pcm_branches").EnumerateArray().Where(b=>Text(b,"clip_id")==id&&b.GetProperty("perspective_state_id").GetUInt32()==selection.Perspective).ToArray();
   if(branches.Length!=1||Pin(Text(branches[0],"source_graph_sha256"))!=Pin(Text(clip,"composite_graph_sha256"))||!UInts(clip,"native_source_media_ids").SetEquals(UInts(membership,"native_source_media_ids"))||!UInts(clip,"native_source_media_ids").SetEquals(UInts(branches[0],"native_source_media_ids")))throw Bad("Composite perspective/media membership differs from its source bridge.");
   var graphBytes=ReadPinned(CatalogRoot,Text(clip,"composite_graph_path"),Text(clip,"composite_graph_sha256"),MaxJsonBytes,token);var graph=Encoding.UTF8.GetString(graphBytes);
   var graphMedia=Regex.Matches(graph,@"##([0-9]+)\.wem\b").Select(m=>uint.Parse(m.Groups[1].Value,CultureInfo.InvariantCulture)).ToHashSet();
   if(!graphMedia.SetEquals(UInts(clip,"native_source_media_ids"))||!Regex.IsMatch(graph,@"CAkEvent\[[0-9]+\]\s+493948809\b")||!graph.Contains("[3838734001="+selection.Perspective.ToString(CultureInfo.InvariantCulture)+"]",StringComparison.Ordinal))throw Bad("Composite TXTP does not prove the selected event/perspective/media set.");
   var eventMetadata=Json(ReadPinned(CatalogRoot,Text(membership,"source_event_metadata_path"),Text(membership,"source_event_metadata_sha256"),MaxJsonBytes,token));
   if(!Same(eventMetadata,Metadata(chain.GetProperty("source_ak_event"))))throw Bad("Composite catalog event metadata differs from its source CDO chain.");
   var frozen=bridge.GetProperty("deferred_frozen_PCM_pins").EnumerateArray().Where(p=>Text(p,"path")==Text(clip,"pcm_path")).ToArray();
   if(frozen.Length!=1||Pin(Text(frozen[0],"sha256"))!=Pin(Text(clip,"pcm_file_sha256")))throw Bad("Composite PCM lacks the approved same-byte pin.");
   // The bank-relative alias must resolve to the same original bank bytes, not just advertise its hash.
   var alias=Inside(CatalogRoot,Text(clip,"encoded_path"));if(!string.Equals(alias,Mapped(ReferencePath(bankRef)),StringComparison.OrdinalIgnoreCase))ReadPinned(CatalogRoot,Text(clip,"encoded_path"),Text(clip,"encoded_sha256"),MaxSourceBankBytes,token);
   verifiedGraphs.Add(id);
  }

  void VerifySkinRoots()
  {
   var paths=new HashSet<string>(StringComparer.Ordinal);
   foreach(var record in bridge.GetProperty("skin_source_inspection").GetProperty("metadata_records").EnumerateArray())
   {
    var metadata=Json(ReadReference(record.GetProperty("source_file"),MaxJsonBytes));if(metadata.ValueKind==JsonValueKind.Array&&metadata.GetArrayLength()==1)metadata=metadata[0];
    if(Text(metadata,"Type")!=Text(record,"type")||Text(metadata,"Name")!=Text(record,"name"))throw Bad("Recorded skin root metadata differs from its source pin.");
    paths.Add(Text(record,"package")+"."+Text(record,"name"));
   }
   foreach(var row in rows)foreach(var reference in row.GetProperty("resolved_recorded_weapon_references").EnumerateArray())if(!paths.Contains(Text(reference,"path")))throw Bad("Recorded weapon/cosmetic tuple lacks a pinned inspected source root.");
  }
  JsonElement Metadata(JsonElement reference)
  {
   var value=Json(ReadReference(reference,MaxJsonBytes));if(value.ValueKind==JsonValueKind.Array&&value.GetArrayLength()==1)value=value[0];
   if(reference.TryGetProperty("metadata",out var embedded)&&!Same(value,embedded))throw Bad("Composite source metadata differs from the approved embedded evidence.");return value;
  }
  void Pair(JsonElement value,string path,string pin){if(value.TryGetProperty(path,out var file)&&file.ValueKind==JsonValueKind.String)AddReference(file.GetString()!,Text(value,pin));}
  void CollectReferences(JsonElement value)
  {
   if(value.ValueKind==JsonValueKind.Object)
   {
    if(value.TryGetProperty("sha256",out var hash)&&hash.ValueKind==JsonValueKind.String){if(value.TryGetProperty("path",out var path)&&path.ValueKind==JsonValueKind.String)AddReference(path.GetString()!,hash.GetString()!);else if(value.TryGetProperty("file",out var file)&&file.ValueKind==JsonValueKind.String)AddReference(file.GetString()!,hash.GetString()!);}
    foreach(var property in value.EnumerateObject())CollectReferences(property.Value);
   }
   else if(value.ValueKind==JsonValueKind.Array)foreach(var item in value.EnumerateArray())CollectReferences(item);
  }
  void AddReference(string path,string hash){path=Key(path);hash=Pin(hash);if(references.TryGetValue(path,out var current)&&current!=hash)throw Bad("Ambiguous composite source reference pin.");references[path]=hash;}
  string Mapped(string original)=>files.TryGetValue(Key(original),out var relative)?Inside(root,relative):throw Bad("composite_artifact_map_invalid");
  byte[] ReadReference(JsonElement reference,int max)
  {
   var original=ReferencePath(reference);if(!files.TryGetValue(Key(original),out var relative))throw Bad("composite_artifact_map_invalid");return ReadPinned(root,relative,Text(reference,"sha256"),max,token);
  }
  static string ReferencePath(JsonElement value)=>value.TryGetProperty("path",out _)?Text(value,"path"):Text(value,"file");
  static string Key(string value)=>value.Replace('\\','/');
 }

 static string Package(string value){var at=value.LastIndexOf('.');return at<0?value:value[..at];}
 static bool HasObjectPackage(JsonElement value,string package)
 {
  if(value.ValueKind==JsonValueKind.Object){if(value.TryGetProperty("ObjectPath",out var path)&&path.ValueKind==JsonValueKind.String&&Package(path.GetString()!)==package)return true;return value.EnumerateObject().Any(p=>HasObjectPackage(p.Value,package));}
  return value.ValueKind==JsonValueKind.Array&&value.EnumerateArray().Any(v=>HasObjectPackage(v,package));
 }
 static bool Same(JsonElement a,JsonElement b)
 {
  if(a.ValueKind!=b.ValueKind)return false;
  if(a.ValueKind==JsonValueKind.Object){var left=a.EnumerateObject().OrderBy(p=>p.Name,StringComparer.Ordinal).ToArray();var right=b.EnumerateObject().OrderBy(p=>p.Name,StringComparer.Ordinal).ToArray();return left.Length==right.Length&&left.Zip(right).All(p=>p.First.Name==p.Second.Name&&Same(p.First.Value,p.Second.Value));}
  if(a.ValueKind==JsonValueKind.Array){var left=a.EnumerateArray().ToArray();var right=b.EnumerateArray().ToArray();return left.Length==right.Length&&left.Zip(right).All(p=>Same(p.First,p.Second));}
  return a.ValueKind switch{JsonValueKind.String=>a.GetString()==b.GetString(),JsonValueKind.Number=>a.GetDouble()==b.GetDouble(),JsonValueKind.True or JsonValueKind.False or JsonValueKind.Null=>true,_=>false};
 }
}
