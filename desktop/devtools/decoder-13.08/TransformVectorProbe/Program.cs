using System.Text.Json;
using Replay.Encoding.Archives;
using Replay.Encoding.PayloadEncryption;
if(args.Length!=2||File.Exists(args[1]))return 2;
using var data=JsonDocument.Parse(File.ReadAllText(args[0]));var payload=Convert.FromHexString(data.RootElement.GetProperty("payload_hex").GetString()!);var checks=0;var cases=0;
void Check(bool value,string name){if(!value)throw new Exception(name);checks++;}
foreach(var vector in data.RootElement.GetProperty("vectors").EnumerateArray())
{
 var branch=vector.GetProperty("branch").GetString()!;var bits=vector.GetProperty("bits").GetInt32();var seed=vector.GetProperty("seed").GetUInt32();var expected=vector.GetProperty("expected_hex").GetString();var transform=PayloadTransformRegistry.CreateDefault().GetRequired(branch);var bytes=transform.GetOutputByteCount(bits);
 using var remaining=new BitArchiveReader(payload,bits);using var explicitInput=new BitArchiveReader(payload,bits);var a=Enumerable.Repeat((byte)0xa5,bytes+3).ToArray();var b=(byte[])a.Clone();transform.Apply(remaining,seed,a);transform.Apply(explicitInput,bits,seed,b);
 Check(Convert.ToHexString(a.AsSpan(0,bytes))==expected,branch+" remaining vector "+bits);Check(Convert.ToHexString(b.AsSpan(0,bytes))==expected,branch+" explicit vector "+bits);Check(a.AsSpan(bytes).ToArray().All(x=>x==0xa5)&&b.AsSpan(bytes).ToArray().All(x=>x==0xa5),"Output canaries");Check(remaining.AtEnd&&explicitInput.AtEnd,"Input consumed exactly");cases++;
}
foreach(var vector in data.RootElement.GetProperty("unaligned_vectors").EnumerateArray())
{
 var bits=vector.GetProperty("bits").GetInt32();var seed=vector.GetProperty("seed").GetUInt32();var expected=vector.GetProperty("expected_hex").GetString();const int prefix=3;var framed=new byte[(prefix+bits+8+7)/8];
 for(var bit=0;bit<bits+8;bit++){var value=bit<bits?(payload[bit/8]>>(bit&7))&1:(0xa7>>(bit-bits))&1;var destination=prefix+bit;framed[destination/8]|=(byte)(value<<(destination&7));}
 using var input=new BitArchiveReader(framed,prefix+bits+8);input.SkipBits(prefix);var transform=PayloadTransformRegistry.CreateDefault().GetRequired("++Ares-Core+release-13.08");var output=new byte[transform.GetOutputByteCount(bits)];transform.Apply(input,bits,seed,output);Check(Convert.ToHexString(output)==expected,"Unaligned vector "+bits);Check(input.BitPosition==prefix+bits,"Unaligned exact boundary");Check(input.ReadBitsToUInt64(8)==0xa7&&input.AtEnd,"Following bits preserved");
}
foreach(var invalid in new[]{(Bits:-1,Size:1),(Bits:65,Size:8),(Bits:65,Size:9)})
{
 using var input=new BitArchiveReader(new byte[8],64);var output=Enumerable.Repeat((byte)0xa5,invalid.Size).ToArray();var refused=false;try{PayloadTransformRegistry.CreateDefault().GetRequired("++Ares-Core+release-13.08").Apply(input,invalid.Bits,0,output);}catch(ArchiveReadException){refused=true;}
 Check(refused&&input.BitPosition==0&&output.All(x=>x==0xa5),"Invalid payload fails before mutation");
}
foreach(var branch in new[]{"++Ares-Core+release-13.07","++Ares-Core+release-13.09","++Ares-Core+release-13.08.1","++ares-core+release-13.08","release-13.08","++Ares-Core+release-china-13.08"})
{var refused=false;try{PayloadTransformRegistry.CreateDefault().GetRequired(branch);}catch(UnsupportedPayloadTransformVersionException){refused=true;}Check(refused,"Exact version gating "+branch);}
var evidence=new{Passed=true,ParserCommit="e86ec408f2b89ea7ddca88ffae03113781d7c482",GoldenVectors=cases,UnalignedVectors=data.RootElement.GetProperty("unaligned_vectors").GetArrayLength(),Assertions=checks,Scope="Original console harness using existing parser libraries and no new test packages; reviewed upstream vectors include legacy and 13.08 boundaries, seeds, canaries, invalid inputs and exact branch refusal. No native client routine or game was executed. NUnit suite unavailable from existing local cache; not claimed as a full NUnit run."};
File.WriteAllText(args[1],JsonSerializer.Serialize(evidence,new JsonSerializerOptions{WriteIndented=true}));Console.WriteLine(JsonSerializer.Serialize(evidence));return 0;
