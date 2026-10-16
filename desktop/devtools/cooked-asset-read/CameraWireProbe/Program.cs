using System.Diagnostics;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using Replay.Encoding.Archives;
using Replay.Models.Descriptors;
using Replay.Models.Events;
using Replay.Valorant;
using Replay.Valorant.Descriptors;
using Replay.Unreal.Parsing;
if(args.Length!=2||File.Exists(args[1]))return 2;
if(args[0]=="--self-test")
{
 var checks=0;void Check(bool v,string n){if(!v)throw new Exception(n);checks++;}
 foreach(var test in new[]{(Hex:"0000CE42",Bits:32,Float:(double?)103),(Hex:"E6BA01",Bits:19,Float:(double?)null),(Hex:"41F7FBCB01",Bits:35,Float:(double?)null)})
 {
  using var archive=new BitArchiveReader(Convert.FromHexString(test.Hex),test.Bits);FieldDecodeContext context=new();
  var wire=(Wire)new WireDecoder().Decode(ref context,archive).ObjectValue!;
  Check(wire.Bits==test.Bits&&wire.Hex==test.Hex&&archive.AtEnd,"Exact opaque field bits and boundary");Check(wire.Float32LittleEndianCandidate==test.Float,"Only explicit 32-bit candidate interpretation");
 }
 using(var archive=new BitArchiveReader(new byte[129],1025)){FieldDecodeContext context=new();var refused=false;try{new WireDecoder().Decode(ref context,archive);}catch(Exception){refused=true;}Check(refused&&archive.BitPosition==0,"Oversized field refused before consumption");}
 var selfEvidence=new{Passed=true,Synthetic=true,Checks=checks,Meaning="Lossless 19/32/35-bit capture, field boundary and budget gates. Numeric candidate is never effective camera FOV."};File.WriteAllText(args[1],JsonSerializer.Serialize(selfEvidence,new JsonSerializerOptions{WriteIndented=true}));Console.WriteLine(JsonSerializer.Serialize(selfEvidence));return 0;
}
Process.GetCurrentProcess().PriorityClass=ProcessPriorityClass.BelowNormal;
string Hash(string file){using var s=File.OpenRead(file);return Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant();}
var hash=Hash(args[0]);var sink=new CameraSink();var catalog=ValorantDescriptors.CreateCatalog();catalog.Add(new ZoomWire());catalog.Add(new ControlCache());
var reader=new ValorantReplayReader(eventSink:sink,descriptorCatalog:catalog,parseProfile:new ParseProfile{EnabledCategories=ExportCategory.All,CaptureDiagnosticFields=true});
using var input=File.OpenRead(args[0]);var result=reader.Read(input);
if(Hash(args[0])!=hash||result.Status.ToString()!="Completed"||result.PacketStats.MalformedPacketCount!=0||result.PacketStats.PartialErrorCount!=0||result.TotalDiagnosticCount!=0||result.SuppressedDiagnosticCount!=0)throw new Exception("Wire audit did not pass transport/source gates");
var report=new{SourceSha256=hash,ParserCommit="e86ec408f2b89ea7ddca88ffae03113781d7c482",NarrowExtension="Opaque capture of the nine declared zoom fields and four SetRotation parameters; no guessed numeric codec",result.PacketStats,result.TotalDiagnosticCount,result.SuppressedDiagnosticCount,sink.ZoomUpdates,sink.RotationCalls,sink.Records,sink.NearCandidate,EffectiveCameraEye=(object?)null,EffectiveCameraFov=(double?)null,RenderedCameraRotation=(object?)null,Meaning="Actual populated wire values, if present, are separate from declarations. Float32 interpretations are labelled candidates. Component/control RPCs do not establish rendered selected-player POV.",OriginalReplayUnchanged=true};
File.WriteAllText(args[1],JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}));Console.WriteLine(JsonSerializer.Serialize(new{sink.ZoomUpdates,sink.RotationCalls,NearCandidate=sink.NearCandidate.Count,EffectiveCameraFov=(double?)null}));return 0;
sealed record Wire(int Bits,string Hex,double? Float32LittleEndianCandidate);
sealed class WireDecoder:IFieldDecoder
{
 public DecodedFieldValue Decode(ref FieldDecodeContext context,FBitArchive archive)
 {
  var bits=checked((int)archive.BitsRemaining);if(bits>1024)throw new Exception("Camera wire field budget exceeded");var data=archive.ReadBits(bits);double? f=null;
  if(bits==32){var value=BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(data.Span));if(float.IsFinite(value))f=value;}
  return DecodedFieldValue.FromObject(new Wire(bits,Convert.ToHexString(data.Span),f));
 }
}
sealed class ZoomWire:ExportGroupDescriptor<ZoomWire>
{
 public override string Path=>"/Script/ShooterGame.ZoomMultiplierComponent";public override ExportCategory Categories=>ExportCategory.Gunplay;public override ExportGroupKind Kind=>ExportGroupKind.Component;
 public Wire? SourceFov{get;set;}public Wire? SourceFov1P{get;set;}public Wire? SourceZoomLevel{get;set;}public Wire? TargetFov{get;set;}public Wire? TargetFov1P{get;set;}public Wire? TargetZoomLevel{get;set;}public Wire? TotalTransitionTimeDuration{get;set;}public Wire? CooldownOption{get;set;}public Wire? TransitionState{get;set;}
 protected override void Configure(){AddProperty(x=>x.SourceFov).Decode(new WireDecoder());AddProperty(x=>x.SourceFov1P).Decode(new WireDecoder());AddProperty(x=>x.SourceZoomLevel).Decode(new WireDecoder());AddProperty(x=>x.TargetFov).Decode(new WireDecoder());AddProperty(x=>x.TargetFov1P).Decode(new WireDecoder());AddProperty(x=>x.TargetZoomLevel).Decode(new WireDecoder());AddProperty(x=>x.TotalTransitionTimeDuration).Decode(new WireDecoder());AddProperty(x=>x.CooldownOption).Decode(new WireDecoder());AddProperty(x=>x.TransitionState).Decode(new WireDecoder());}
}
sealed class RotationWire:ExportGroupDescriptor<RotationWire>
{
 public const string ExportPath="/Game/Characters/States/PossessableActorComponent.PossessableActorComponent_C:SetRotation";
 public override string Path=>ExportPath;public override ExportCategory Categories=>ExportCategory.Agent;public override FieldStreamGrammar Grammar=>FieldStreamGrammar.FunctionParameters;
 public Wire? InControlRotation{get;set;}public Wire? ClearPossessingController{get;set;}public Wire? PossessingController{get;set;}public Wire? OriginalPawn{get;set;}
 protected override void Configure(){AddProperty(x=>x.InControlRotation).Decode(new WireDecoder());AddProperty(x=>x.ClearPossessingController).Decode(new WireDecoder());AddProperty(x=>x.PossessingController).Decode(new WireDecoder());AddProperty(x=>x.OriginalPawn).Decode(new WireDecoder());}
}
sealed class ControlCache:ClassNetCacheDescriptor<ControlCache>
{
 public override string Path=>"/Game/Characters/States/PossessableActorComponent.PossessableActorComponent_C_ClassNetCache";
 protected override void Configure()=>AddFunction<RotationWire>("SetRotation",RotationWire.ExportPath,ExportCategory.Agent);
}
sealed class CameraSink:IReplayEventSink
{
 public long ZoomUpdates,RotationCalls;public readonly List<object> Records=[],NearCandidate=[];
 public void Emit(ReplayEvent value)
 {
  IReadOnlyList<DecodedReplayField>? fields=null;object? details=null;
  if(value is ExportGroupReceived group&&group.Payload is ZoomWire){ZoomUpdates++;fields=group.DiagnosticFields;details=new{Kind="zoom component",group.ActorNetGuid,group.ObjectNetGuid,group.OuterNetGuid,group.ObjectPath,group.ClassPath,group.OuterPath};}
  else if(value is RpcReceived rpc&&rpc.Payload is RotationWire){RotationCalls++;fields=rpc.DiagnosticFields;details=new{Kind="possessable control RPC",rpc.ActorNetGuid,rpc.ObjectNetGuid,rpc.ClassPath};}
  if(fields is null)return;
  var record=new{TimeMs=(long)Math.Round(value.TimeSeconds*1000d,MidpointRounding.AwayFromZero),value.PacketId,Details=details,Fields=fields.Select(f=>new{f.Name,Wire=f.Value.ObjectValue}).ToArray(),EffectivePovVerified=false};
  if(Records.Count<128)Records.Add(record);if(Math.Abs(record.TimeMs-50841)<=1000){if(NearCandidate.Count>=128)throw new Exception("Camera observation budget exceeded");NearCandidate.Add(record);}
 }
}
