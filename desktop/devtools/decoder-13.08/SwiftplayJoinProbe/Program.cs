using System.Reflection;
using System.Text.Json;
using Replay.Encoding.Net;
using Replay.Models.Descriptors;
using Replay.Models.Events;
using Replay.Valorant.Descriptors;
using Replay.Valorant.GameState;
if(args.Length!=1||File.Exists(args[0]))return 2;
const string path="/Game/GameModes/_Development/Swiftplay_EndOfRoundCredits/Swiftplay_EoRCredits_PlayerState.Swiftplay_EoRCredits_PlayerState_C";
var checks=new List<string>();void Check(bool value,string name){if(!value)throw new Exception(name);checks.Add(name);}
var descriptor=ValorantDescriptors.CreateCatalog().ExportGroupDescriptors.SingleOrDefault(d=>d.Path==path);Check(descriptor is not null,"Exact observed Swiftplay path is registered");
Check(descriptor!.Fields.Count==2&&descriptor.Fields.Select(f=>f.ExportName).Order().SequenceEqual(new[]{"PossessedCharacter","SpawnedCharacter"}),"Only the two declared character references are added");
Check(descriptor.Fields.All(f=>f.Handle is null),"Bindings follow declared names, not borrowed Bomb handles");
var type=typeof(BombPlayerStateDescriptor).Assembly.GetType("Replay.Valorant.Combat.ValorantShotEventEnricher")!;var collected=new Collector();var enricher=(IReplayEventSink)Activator.CreateInstance(type,BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic,null,new object[]{collected,new NetGuidCache()},null)!;
Dictionary<uint,uint> Joins()=>(Dictionary<uint,uint>)type.GetField("_characterByPlayerState",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(enricher)!;
ExportGroupDescriptor Payload(uint spawned,uint possessed,params string[] decoded){var p=(ExportGroupDescriptor)descriptor.CreatePayloadInstance();p.GetType().GetProperty("SpawnedCharacter")!.SetValue(p,spawned);p.GetType().GetProperty("PossessedCharacter")!.SetValue(p,possessed);foreach(var name in decoded)p.MarkDecoded(name);return p;}
void Emit(uint actor,object payload)=>enricher.Emit(new ExportGroupReceived(0,0,actor,actor,1,true,false,0,path,ExportGroupKind.Actor,ExportCategory.Gunplay|ExportCategory.Inventory,0,0,null,null,null,0,0,true,payload,0,[]));
Emit(17,Payload(42,0,"SpawnedCharacter"));Check(Joins().GetValueOrDefault(17u)==42,"Observed SpawnedCharacter creates the player-state join");
Emit(17,Payload(0,43,"PossessedCharacter"));Check(Joins().GetValueOrDefault(17u)==43,"Observed possession updates the same join");
Emit(17,Payload(99,0,"SpawnedCharacter","PossessedCharacter"));Check(!Joins().ContainsKey(17),"Decoded zero possession clears instead of falling back to spawned pawn");
Emit(17,Payload(100,200));Check(!Joins().ContainsKey(17),"Unobserved defaults/property values cannot create a join");
var bomb=new BombPlayerStateDescriptor{SpawnedCharacter=88};bomb.MarkDecoded("SpawnedCharacter");Emit(18,bomb);Check(Joins().GetValueOrDefault(18u)==88,"Existing Bomb player-state behavior remains intact");
Check(collected.Events==5,"Original events are forwarded once each");
File.WriteAllText(args[0],JsonSerializer.Serialize(new{Passed=true,Checks=checks,Scope="Original synthetic semantic regression for exact Swiftplay schema; actual wire and replay validation are separate."},new JsonSerializerOptions{WriteIndented=true}));Console.WriteLine(JsonSerializer.Serialize(new{Passed=true,Checks=checks.Count}));return 0;
sealed class Collector:IReplayEventSink{public int Events;public void Emit(ReplayEvent value)=>Events++;}
