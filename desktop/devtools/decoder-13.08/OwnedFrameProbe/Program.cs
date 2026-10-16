using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Replay.Models.Descriptors;
using Replay.Models.Events;
using Replay.Valorant;
using Replay.Valorant.Combat;
using Replay.Valorant.GameState;
using Replay.Valorant.Movement;
if(args.Length!=2||File.Exists(args[1]))return 2;
using var process=Process.GetCurrentProcess();process.PriorityClass=ProcessPriorityClass.BelowNormal;
var source=Path.GetFullPath(args[0]);var hash=Hash(source);var sink=new FrameSink();var timer=Stopwatch.StartNew();
var reader=new ValorantReplayReader(eventSink:sink,parseProfile:new ParseProfile{EnabledCategories=ExportCategory.All,CaptureDiagnosticFields=false});
using var input=File.OpenRead(source);var result=reader.Read(input);timer.Stop();
if(result.Status.ToString()!="Completed"||result.PacketStats.MalformedPacketCount!=0||result.PacketStats.PartialErrorCount!=0||result.TotalDiagnosticCount!=0||result.SuppressedDiagnosticCount!=0||Hash(source)!=hash||sink.Candidate is null)throw new Exception("Owned frame feed did not pass transport/source/candidate gates");
process.Refresh();var evidence=new{SchemaVersion=1,Passed=true,SourceSha256=hash,SourceBytes=new FileInfo(source).Length,SourceFile=Path.GetFileName(source),ParserCommit="e86ec408f2b89ea7ddca88ffae03113781d7c482",LocalPatch="Two named Swiftplay character references and shot-enricher join; source diff recorded separately",Branch=result.Metadata.ReplayVersion.Branch,Map=result.Metadata.ReplayHeader.LevelNamesAndTimes.Select(v=>new{v.LevelName,v.TimeInMs}),Status=result.Status.ToString(),result.PacketStats,result.TotalDiagnosticCount,result.SuppressedDiagnosticCount,sink.MovementCount,sink.ShotCount,sink.BoundGunShots,sink.SwiftplayUpdates,sink.MaximumBufferedSamples,Candidate=sink.Candidate,FollowingCandidateSamples=sink.CandidateSamples,CandidateBoundaryEvents=sink.CandidateBoundaryEvents,Seconds=timer.Elapsed.TotalSeconds,PeakWorkingSetBytes=process.PeakWorkingSet64,FrozenUiChanged=false,FirstPersonFrameRendered=false,Missing=new[]{"Matching authorized map and first-person arms/gun rig","Verified camera eye, world/viewmodel lens, camera-relative rig pose and same-time POV landmark validation"},Scope="Actual owned replay traversal with bounded actor sample rings; no game, native client routine, source replay modification or public upload. Actor origin/firing effect are not asserted to be camera eye."};
File.WriteAllText(args[1],JsonSerializer.Serialize(evidence,new JsonSerializerOptions{WriteIndented=true}));Console.WriteLine(JsonSerializer.Serialize(new{Passed=true,sink.MovementCount,sink.ShotCount,sink.BoundGunShots,sink.SwiftplayUpdates,Seconds=timer.Elapsed.TotalSeconds,FirstPersonFrameRendered=false}));return 0;
static string Hash(string path){using var file=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant();}
sealed class FrameSink:IReplayEventSink,IRemoteCharacterMovementSink
{
 readonly Dictionary<uint,uint> characters=[];readonly Dictionary<uint,Selection> selections=[];readonly Dictionary<uint,Queue<RemoteCharacterMovementReceived>> rings=[];readonly Dictionary<uint,string?> classes=[];
 public long MovementCount,ShotCount,BoundGunShots,SwiftplayUpdates;public int MaximumBufferedSamples;public object? Candidate;public readonly List<object> CandidateSamples=[];public readonly List<object> CandidateBoundaryEvents=[];uint candidateGuid;long candidateTime;
 static long Ms(float value)=>(long)Math.Round(value*1000d,MidpointRounding.AwayFromZero);
 public void Emit(ReplayEvent value)
 {
  if(Candidate is not null&&Ms(value.TimeSeconds)>=candidateTime&&Ms(value.TimeSeconds)<=candidateTime+1000)
  {
   object? boundary=value switch
   {
    ActorSpawned spawned when spawned.ActorNetGuid==candidateGuid => new{type="actor_spawned",actor_net_guid=spawned.ActorNetGuid,time_ms=Ms(spawned.TimeSeconds),packet_id=spawned.PacketId,replication_class_path=spawned.ReplicationClassPath},
    ActorClosed closed when closed.ActorNetGuid==candidateGuid => new{type="actor_closed",actor_net_guid=closed.ActorNetGuid,time_ms=Ms(closed.TimeSeconds),packet_id=closed.PacketId,reason=closed.Reason.ToString().ToLowerInvariant()},
    RpcReceived rpc when rpc.WasDecoded&&rpc.ClassPath=="/Game/GameModes/Bomb/BombGameState.BombGameState_C"&&(rpc.FunctionName is "ClientResetRound" or "ClientRoundStart") => new{type="rpc_received",was_decoded=true,class_path=rpc.ClassPath,function_name=rpc.FunctionName,time_ms=Ms(rpc.TimeSeconds),packet_id=rpc.PacketId},
    _ => null
   };
   if(boundary is not null){if(CandidateBoundaryEvents.Count>=512)throw new Exception("Candidate boundary budget exceeded");CandidateBoundaryEvents.Add(boundary);}
  }
  switch(value)
  {
   case ActorSpawned spawned:classes[spawned.ActorNetGuid]=spawned.ReplicationClassPath;break;
   case ActorClosed closed when closed.Reason.ToString()=="Destroyed":selections.Remove(closed.ActorNetGuid);rings.Remove(closed.ActorNetGuid);break;
   case ExportGroupReceived group when group.Payload is SwiftplayCharacterStateDescriptor state:
    SwiftplayUpdates++;if(state.HasDecoded(nameof(state.PossessedCharacter)))SetCharacter(group.ActorNetGuid,state.PossessedCharacter);else if(state.HasDecoded(nameof(state.SpawnedCharacter)))SetCharacter(group.ActorNetGuid,state.SpawnedCharacter);break;
   case ExportGroupReceived group when group.Payload is BombPlayerStateDescriptor state:
    if(state.HasDecoded(nameof(state.PossessedCharacter)))SetCharacter(group.ActorNetGuid,state.PossessedCharacter);else if(state.HasDecoded(nameof(state.SpawnedCharacter)))SetCharacter(group.ActorNetGuid,state.SpawnedCharacter);break;
   case ExportGroupReceived group when group.Payload is AresInventoryDescriptor inventory:
    var character=inventory.HasDecoded(nameof(inventory.Character))&&inventory.Character!=0?inventory.Character:group.ActorNetGuid;
    if(inventory.HasDecoded(nameof(inventory.CurrentEquippable)))selections[character]=new(inventory.CurrentEquippable,Ms(group.TimeSeconds),group.PacketId);else if(inventory.HasDecoded(nameof(inventory.NewCurrentEquippable)))selections[character]=new(inventory.NewCurrentEquippable,Ms(group.TimeSeconds),group.PacketId);break;
   case RemoteCharacterMovementReceived movement:EmitRemoteCharacterMovement(movement);break;
   case ValorantShotReceived shot:
    ShotCount++;ObserveShot(shot);break;
  }
 }
 void SetCharacter(uint state,uint character){if(character==0)characters.Remove(state);else characters[state]=character;}
 public void EmitRemoteCharacterMovement(RemoteCharacterMovementReceived movement)
 {
  if(movement.Move.ErrorSentinel)throw new Exception("Movement error sentinel observed");MovementCount++;var guid=movement.ShooterCharacterNetGuidValue;if(!rings.TryGetValue(guid,out var queue)){if(rings.Count>=512)throw new Exception("Actor ring budget exceeded");rings[guid]=queue=new();}queue.Enqueue(movement);while(queue.Count>64)queue.Dequeue();MaximumBufferedSamples=Math.Max(MaximumBufferedSamples,rings.Values.Sum(q=>q.Count));
  if(Candidate is not null&&guid==candidateGuid&&Ms(movement.TimeSeconds)>=candidateTime&&Ms(movement.TimeSeconds)<=candidateTime+1000&&CandidateSamples.Count<512)CandidateSamples.Add(Pose(movement));
 }
 void ObserveShot(ValorantShotReceived received)
 {
  var shot=received.Shot;if(shot.FiringPlayerState is not uint state||!characters.TryGetValue(state,out var character)||shot.Equippable is null||!selections.TryGetValue(character,out var selected)||selected.Guid!=shot.Equippable.NetGuid)return;
  var weapon=shot.Equippable;if(weapon.Category.ToString() is "Unknown" or "Ability" or "Melee" or "Bomb" or "Unarmed")return;BoundGunShots++;
  if(Candidate is not null||!rings.TryGetValue(character,out var queue))return;var time=Ms(received.TimeSeconds);var movement=queue.OrderBy(m=>Math.Abs(Ms(m.TimeSeconds)-time)).ThenByDescending(m=>m.PacketId).FirstOrDefault();if(movement is null||Math.Abs(Ms(movement.TimeSeconds)-time)>40)return;
  candidateGuid=character;candidateTime=time;Candidate=new{TimeMs=time,received.PacketId,CharacterGuid=character,PlayerStateGuid=state,ActorClass=classes.GetValueOrDefault(character),SelectedEquippable=selected,Weapon=weapon,Movement=Pose(movement),MovementTimeDeltaMs=Ms(movement.TimeSeconds)-time,FiringEffectLocation=shot.Location,FiringEffectRotation=shot.Rotation,shot.FireMode,shot.AmmoRemaining,shot.NumProjectiles,shot.AttackVectors,CameraEyeWorldCm=(object?)null,WorldFov=(double?)null,ViewmodelPose=(object?)null,Meaning="Observed actor/weapon/firing facts; not a complete camera pose or rig frame"};
 }
 static object Pose(RemoteCharacterMovementReceived movement)=>new{TimeMs=Ms(movement.TimeSeconds),movement.PacketId,movement.UpdateIndex,movement.MoveIndex,ActorGuid=movement.ShooterCharacterNetGuidValue,PositionCm=movement.Move.Position,NativeCm=new{X=movement.Move.Position.Y,Y=movement.Move.Position.X,Z=movement.Move.Position.Z},ReplicatedYaw=movement.Move.Yaw,ReplicatedPitch=movement.Move.Pitch,movement.Move.RawYaw,movement.Move.RawPitch,movement.Move.Timestamp,movement.Move.MovementState,movement.Move.MoveType,movement.Move.Velocity,movement.Move.ErrorSentinel,ActualCameraPoseVerified=false};
 sealed record Selection(uint Guid,long TimeMs,int PacketId);
}
