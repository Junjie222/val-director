using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using ValorantMvm;

if(args.Length==3&&args[0]=="--actual")
{
 var matchFile=Path.GetFullPath(args[1]);var layerFile=Path.GetFullPath(args[2]);
 var mb=File.ReadAllBytes(matchFile);var lb=File.ReadAllBytes(layerFile);
 using var md=JsonDocument.Parse(mb);using var ld=JsonDocument.Parse(lb);
 var m=md.RootElement;var l=ld.RootElement;var rs=l.GetProperty("raw_fields").EnumerateArray().ToArray();
 string Hash(byte[] b)=>Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant();
 using var count=JsonDocument.Parse("{\"rows\":"+rs.Length+"}");
 var actualPack=new ReplayPack{DurationMs=m.GetProperty("duration_ms").GetInt64(),ReplaySha256=m.GetProperty("source_replay_sha256").GetString()!,MatchDataSha256=Hash(mb),MatchDirectory=Path.GetDirectoryName(matchFile)!};
 var roster=m.GetProperty("players").EnumerateArray().Select(p=>p.GetProperty("character_guid").GetInt32()).ToArray();
 var actual=RecordedMovementState.Load(new PackLayer(layerFile,Hash(lb),count.RootElement.Clone()),actualPack,roster);
 var owners=new Dictionary<int,int>();
 foreach(var player in l.GetProperty("players").EnumerateArray())foreach(var span in player.GetProperty("actor_generations").EnumerateArray())owners.Add(span.GetProperty("character_guid").GetInt32(),player.GetProperty("index").GetInt32());
 foreach(var row in rs){var actor=row.GetProperty("actor").GetInt32();var o=actual.At(owners[actor],row.GetProperty("time_ms").GetInt64());if(o?.CharacterGuid!=actor||o.RawMode!=row.GetProperty("mode_raw").GetInt32())throw new Exception("Actual source observation lookup differs");}
 Console.WriteLine("Actual movement loader verified "+rs.Length+" observations across "+owners.Count+" canonical pawns; replay "+actualPack.ReplaySha256);return;
}

if(args.Length!=1)throw new ArgumentException("Explicit new output folder required.");
var folder=Path.GetFullPath(args[0]);if(Directory.Exists(folder))throw new ArgumentException("Output must be new.");Directory.CreateDirectory(folder);
string Sha(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
void Need(bool ok,string message){if(!ok)throw new Exception(message);}
JsonObject Span(int actor,int start,int end)=>new(){["character_guid"]=actor,["start_ms"]=start,["end_ms"]=end};
var players=new JsonArray();
for(var i=0;i<10;i++)players.Add(new JsonObject{["index"]=i,["character_guid"]=100+i,["actor_generations"]=i==0?new JsonArray(Span(100,0,99),Span(999,200,1000)):new JsonArray(Span(100+i,0,1000))});
var match=new JsonObject{["players"]=players};var matchBytes=JsonSerializer.SerializeToUtf8Bytes(match);File.WriteAllBytes(Path.Combine(folder,"match-data.json"),matchBytes);
JsonObject Row(int actor,int time,int mode,int line)=>new(){["actor"]=actor,["time_ms"]=time,["mode_raw"]=mode,["packet"]=line,["line"]=line};
var rows=new JsonArray(Row(100,10,1,1),Row(100,90,3,2),Row(999,220,131,3),Row(999,250,1,4),Row(999,260,1,5));
var root=new JsonObject{["schema"]="mvm-recorded-movement-modes-2",["source_replay_sha256"]="fixture",["match_data_sha256"]=Sha(matchBytes),["duration_ms"]=1000,["mode_packing_validated"]=false,["players"]=players.DeepClone(),["raw_fields"]=rows};
var pack=new ReplayPack{DurationMs=1000,ReplaySha256="fixture",MatchDataSha256=Sha(matchBytes),MatchDirectory=folder};
RecordedMovementState Load(JsonObject value){var bytes=JsonSerializer.SerializeToUtf8Bytes(value);var path=Path.Combine(folder,"layer.json");File.WriteAllBytes(path,bytes);using var counts=JsonDocument.Parse("{\"rows\":"+value["raw_fields"]!.AsArray().Count+"}");return RecordedMovementState.Load(new PackLayer(path,Sha(bytes),counts.RootElement.Clone()),pack,Enumerable.Range(100,10).ToArray());}
void Reject(Action action){try{action();}catch(InvalidDataException){return;}throw new Exception("Expected rejection");}
var state=Load(root);
Need(state.At(0,9)==null,"no state before observation");
Need(state.At(0,10)?.RawMode==1,"first observation boundary");
Need(state.At(0,10)!.IsStandardWalkingCandidate&&!state.At(0,10)!.IsStandardFallingCandidate&&!state.At(0,10)!.NativePackingValidated,"raw1 remains unverified walking candidate");
Need(state.At(0,90)!.IsStandardFallingCandidate&&!state.At(0,90)!.IsStandardWalkingCandidate&&!state.At(0,90)!.NativePackingValidated,"raw3 remains unverified falling candidate");
Need(state.At(0,89)?.RawMode==1&&state.At(0,90)?.RawMode==3,"transition boundary");
Need(state.At(0,99)?.RawMode==3&&state.At(0,100)==null,"generation closed boundary");
Need(state.At(0,199)==null&&state.At(0,200)==null&&state.At(0,219)==null,"gap and new pawn before observation");
Need(state.At(0,220)?.CharacterGuid==999&&state.At(0,220)?.RawMode==131&&!state.At(0,220)!.IsStandardFallingCandidate,"unknown native byte preserved");
Need(state.At(0,249)?.RawMode==131&&state.At(0,250)?.RawMode==1&&state.At(0,1000)?.RawMode==1&&state.At(0,1001)==null,"replacement transition/end");
Need(state.At(1,500)==null,"unobserved player stays unknown");
Need(state.At(0,270)?.StartMs==250,"repeated mode preserves original edge within generation");
var bad=(JsonObject)root.DeepClone();bad["players"]![0]!["actor_generations"]![1]!["start_ms"]=99;Reject(()=>Load(bad));
bad=(JsonObject)root.DeepClone();bad["raw_fields"]![0]!["time_ms"]=150;Reject(()=>Load(bad));
bad=(JsonObject)root.DeepClone();bad["raw_fields"]![1]!["line"]=1;Reject(()=>Load(bad));
bad=(JsonObject)root.DeepClone();bad["raw_fields"]!.AsArray().Add(Row(100,10,3,6));Reject(()=>Load(bad));
var legacy=new JsonObject{["schema"]="mvm-recorded-movement-modes-1",["source_replay_sha256"]="fixture",["mode_packing_validated"]=false,["raw_fields"]=new JsonArray(Enumerable.Range(0,10).Select(i=>(JsonNode)Row(100+i,0,1,i+1)).ToArray())};
Need(Load(legacy).At(0,500)?.RawMode==1,"legacy v1 loading");
Need(Load(legacy).At(0,500)!.IsStandardWalkingCandidate&&!Load(legacy).At(0,500)!.NativePackingValidated,"v1 candidate semantics preserved");
var small=(JsonObject)root.DeepClone();while(small["players"]!.AsArray().Count>3)small["players"]!.AsArray().RemoveAt(3);
var smallBytes=JsonSerializer.SerializeToUtf8Bytes(new JsonObject{["players"]=small["players"]!.DeepClone()});var smallFolder=Path.Combine(folder,"three");Directory.CreateDirectory(smallFolder);File.WriteAllBytes(Path.Combine(smallFolder,"match-data.json"),smallBytes);small["match_data_sha256"]=Sha(smallBytes);
var smallPack=new ReplayPack{DurationMs=1000,ReplaySha256="fixture",MatchDataSha256=Sha(smallBytes),MatchDirectory=smallFolder};
RecordedMovementState LoadSmall(JsonObject value,int count){var bytes=JsonSerializer.SerializeToUtf8Bytes(value);var path=Path.Combine(smallFolder,"layer.json");File.WriteAllBytes(path,bytes);using var counts=JsonDocument.Parse("{\"rows\":"+value["raw_fields"]!.AsArray().Count+"}");return RecordedMovementState.Load(new PackLayer(path,Sha(bytes),counts.RootElement.Clone()),smallPack,Enumerable.Range(100,count).ToArray());}
Need(LoadSmall(small,3).At(0,250)?.RawMode==1,"three-player match loads");Reject(()=>LoadSmall(small,4));
var few=(JsonObject)legacy.DeepClone();while(few["raw_fields"]!.AsArray().Count>2)few["raw_fields"]!.AsArray().RemoveAt(2);
Need(LoadSmall(few,3).At(1,500)?.RawMode==1&&LoadSmall(few,3).At(2,500)==null,"a player without a recorded mode stays unknown");Reject(()=>LoadSmall(few,1));
Console.WriteLine("Movement v1/v2 source-loader checks passed.");
