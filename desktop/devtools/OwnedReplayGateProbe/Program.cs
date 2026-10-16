using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Replay.Encoding.Compression;
using Replay.Encoding.PayloadEncryption;
using Replay.Models.Events;
using Replay.Models.Replay;
using Replay.Valorant;

if(args.Length!=2||File.Exists(args[1]))return 2;
var source=Path.GetFullPath(args[0]);var hash=Hash(source);var sink=new CountingSink();var decompressor=new RejectDecompression();
var constructor=typeof(ValorantReplayReader).GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic).Single(c=>c.GetParameters().Length==6&&c.GetParameters()[0].ParameterType==typeof(IOodleDecompressor));
var reader=(ValorantReplayReader)constructor.Invoke(new object?[]{decompressor,null,sink,null,null,null});
ValorantReplayMetadata metadata;long metadataEnd;
using(var stream=File.OpenRead(source)){metadata=reader.ReadMetadata(stream);metadataEnd=stream.Position;}
if(metadata.ReplayVersion.Branch!="++Ares-Core+release-13.08"||metadata.FullParseSupportStatus!=ValorantReplaySupportStatus.UnsupportedVersion)throw new Exception("Expected owned 13.08 metadata with unsupported full parse.");
var registryRejected=false;try{PayloadTransformRegistry.CreateDefault().GetRequired(metadata.ReplayVersion.Branch);}catch(UnsupportedPayloadTransformVersionException){registryRejected=true;}
Exception? rejected=null;long fullReadEnd;
using(var stream=File.OpenRead(source)){try{reader.Read(stream);}catch(Exception error){rejected=error;}fullReadEnd=stream.Position;}
var descriptorFallback=new VersionedDefinition<string>("baseline").From(new ReplayReleaseVersion(13,5),"13.05 definition").Resolve(new ReplayReleaseVersion(13,8));
if(!registryRejected||rejected is null||!rejected.Message.Contains(metadata.FullParseUnsupportedReason!,StringComparison.Ordinal)||fullReadEnd!=metadataEnd||decompressor.Calls!=0||sink.Count!=0||Hash(source)!=hash)throw new Exception("Unsupported-branch gate did not fail closed before payload handling.");
var evidence=new{Passed=true,ParserCommit="68a248da82c5e33f887149f4684bfc1368c5af3c",OwnedSourceSha256=hash,SourceBytes=new FileInfo(source).Length,Branch=metadata.ReplayVersion.Branch,Support=metadata.FullParseSupportStatus.ToString(),Reason=metadata.FullParseUnsupportedReason,RegistryRejected=registryRejected,FullReadExceptionType=rejected.GetType().FullName,FullReadException=rejected.Message,MetadataStreamPosition=metadataEnd,FullReadStreamPosition=fullReadEnd,DecompressorCalls=decompressor.Calls,GameplayEventsEmitted=sink.Count,PayloadDispatched=false,OriginalPreserved=true,DescriptorFallback=descriptorFallback,DescriptorFallbackDoesNotEstablish13_08Support=true,Limits="Source-derived fail-closed regression only; no 13.08 transform or descriptor validation, no payload decode, no game interaction."};
File.WriteAllText(args[1],JsonSerializer.Serialize(evidence,new JsonSerializerOptions{WriteIndented=true}));Console.WriteLine(JsonSerializer.Serialize(evidence));return 0;
static string Hash(string path){using var stream=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();}
sealed class CountingSink:IReplayEventSink{public int Count;public void Emit(ReplayEvent replayEvent)=>Count++;}
sealed class RejectDecompression:IOodleDecompressor{public int Calls;public ReadOnlyMemory<byte> Decompress(ReadOnlySpan<byte> compressed,int size){Calls++;throw new Exception("Payload decompression must not be reached in this unsupported-branch test.");}}
