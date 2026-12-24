using System.IO;
using System.Windows.Media.Media3D;
using NMatrix=System.Numerics.Matrix4x4;
using NQuaternion=System.Numerics.Quaternion;
namespace ValorantMvm;

// Dedicated world-object sampling. The recorded actor transform is exact at samples; interpolation and tail holds are labelled.
sealed class RecordedDroppedWeapons
{
 internal const string ComponentOffsetStatus="reconstructed mesh placement; native pickup mesh/component offset unverified";
 internal sealed record Pose(DroppedWeaponData.Actor Actor,int EquippableGuid,Point3D NativePosition,Quaternion Rotation,Vector3D Scale,Matrix3D Transform,string PoseEvidence,int SourcePacketId,long SourceIndex,string PlacementStatus);
 internal sealed record Bounds(Point3D Min,Point3D Max);
 internal sealed record WorldPart(string ActorId,int PartIndex,string AssetKey,Pose Pose,RecordedPlayers.Part Part,float[] Vertices,Bounds Bounds,string CosmeticStatus);
 sealed class CachedActor
 {
  internal required string ClassPath;internal string? CosmeticKey;internal required string AssetKey;internal required string Status;internal required RecordedPlayers.Part[] Parts;
  internal Matrix3D Transform;internal WorldPart[] World=[];
 }
 readonly DroppedWeaponData data;
 readonly Func<string,string?,(RecordedPlayers.Part[]? Parts,string? Key,string Status)>? weaponParts;
 // Adds what a gun wears (its buddy) to its parts: weapon id, time, parts.
 internal Func<int,long,RecordedPlayers.Part[],RecordedPlayers.Part[]>? Dress {get;init;}
 readonly Dictionary<string,CachedActor> activeMeshes=new(StringComparer.Ordinal);
 long poseTime=long.MinValue,meshTime=long.MinValue;IReadOnlyList<Pose> poses=[];IReadOnlyList<WorldPart> meshes=[];
 internal int ActiveActorCacheCount=>activeMeshes.Count;
 internal int LastMissingMeshes {get;private set;}
 internal RecordedDroppedWeapons(DroppedWeaponData source,Func<string,string?,(RecordedPlayers.Part[]? Parts,string? Key,string Status)>? provider=null){data=source;weaponParts=provider;}
 internal static RecordedDroppedWeapons? ForContext(bool matchWorld,bool hasReplayAnimation,Func<RecordedDroppedWeapons?> load)=>matchWorld||hasReplayAnimation?load():null;
 internal static Point3D Native(Point3D ue)=>new(ue.X,-ue.Y,ue.Z);
 // FRotator basis in UE (X forward/Y right/Z up), conjugated by the application's Y reflection.
 internal static Quaternion RotationQuaternion(DroppedWeaponData.Rotator r)
 {
  var p=r.Pitch*Math.PI/180;var y=r.Yaw*Math.PI/180;var a=r.Roll*Math.PI/180;var cp=Math.Cos(p);var sp=Math.Sin(p);var cy=Math.Cos(y);var sy=Math.Sin(y);var cr=Math.Cos(a);var sr=Math.Sin(a);
  var m=new NMatrix((float)(cp*cy),(float)(-cp*sy),(float)sp,0,(float)(cr*sy-sr*sp*cy),(float)(sr*sp*sy+cr*cy),(float)(sr*cp),0,(float)(-cr*sp*cy-sr*sy),(float)(cr*sp*sy-sr*cy),(float)(cr*cp),0,0,0,0,1);
  var q=NQuaternion.Normalize(NQuaternion.CreateFromRotationMatrix(m));return new(q.X,q.Y,q.Z,q.W);
 }
 internal static Quaternion InterpolateRotation(DroppedWeaponData.Rotator a,DroppedWeaponData.Rotator b,double alpha)
 {var qa=RotationQuaternion(a);var qb=RotationQuaternion(b);return Quaternion.Slerp(qa,qb,Math.Clamp(alpha,0,1),true);}
 internal static Matrix3D PoseTransform(Point3D native,Quaternion rotation,Vector3D scale)
 {var m=Matrix3D.Identity;m.Scale(scale);m.Rotate(rotation);m.Translate(new(native.X,native.Y,native.Z));return m;}
 internal static Matrix3D ActorTransform(Point3D ue,DroppedWeaponData.Rotator rotation,Vector3D scale)=>PoseTransform(Native(ue),RotationQuaternion(rotation),scale);
 static bool ValidScale(Vector3D s)=>double.IsFinite(s.X)&&double.IsFinite(s.Y)&&double.IsFinite(s.Z)&&Math.Abs(s.X)>1e-8&&Math.Abs(s.Y)>1e-8&&Math.Abs(s.Z)>1e-8;
 internal IReadOnlyList<Pose> PosesAt(long time)
 {
  if(time==poseTime)return poses;poseTime=time;var result=new List<Pose>();
  if(time<0||time>data.CoverageEndMs){poses=[];return poses;}
  foreach(var actor in data.All)
  {
   if(!actor.PoseFieldsComplete||!actor.AliveAt(time)||actor.EquippableAt(time) is not >0||actor.Spawn?.Scale is not {} scale||!ValidScale(scale))continue;
   var samples=actor.Samples;var lo=0;var hi=samples.Count;while(lo<hi){var mid=(lo+hi)>>1;if(samples[mid].Observation.TimeMs<=time)lo=mid+1;else hi=mid;}if(lo==0)continue;
   var left=samples[lo-1];if(left.UeLocation is not {} position||left.Rotation is not {} rotation)continue;
   var quaternion=RotationQuaternion(rotation);var evidence=actor.Kind=="ground"&&left.Observation.TimeMs<time?"held recorded ground spawn pose":"recorded source pose";
   if(actor.Kind=="projectile"&&left.Observation.TimeMs<time)
   {
    if(lo<samples.Count&&samples[lo].UeLocation is {} next&&samples[lo].Rotation is {} nextRotation)
    {
     var rightIndex=lo;while(rightIndex+1<samples.Count&&samples[rightIndex+1].Observation.TimeMs==samples[lo].Observation.TimeMs)rightIndex++;
     var right=samples[rightIndex];next=right.UeLocation!.Value;nextRotation=right.Rotation!.Value;var span=right.Observation.TimeMs-left.Observation.TimeMs;
     if(span>0){var alpha=(time-left.Observation.TimeMs)/(double)span;position=new(position.X+(next.X-position.X)*alpha,position.Y+(next.Y-position.Y)*alpha,position.Z+(next.Z-position.Z)*alpha);quaternion=InterpolateRotation(rotation,nextRotation,alpha);evidence="interpolated recorded samples";}
    }
    else evidence="held last observed pose; later motion unrecorded";
   }
   var native=Native(position);result.Add(new(actor,actor.EquippableAt(time)!.Value,native,quaternion,scale,PoseTransform(native,quaternion,scale),evidence,left.Observation.PacketId,left.Observation.SourceIndex,ComponentOffsetStatus));
  }
  poses=Array.AsReadOnly(result.ToArray());return poses;
 }
 // Player visibility: the character GUID that last held this pickup (null when unrecorded; such a pickup stays visible).
 internal int? DroppedByAt(WorldPart part,long time)=>data.DroppedByAt(part.Pose.Actor,time);
 internal IReadOnlyList<WorldPart> MeshesAt(long time)
 {
  if(time==meshTime)return meshes;meshTime=time;var sampled=PosesAt(time);var active=new HashSet<string>(sampled.Select(p=>p.Actor.Id),StringComparer.Ordinal);foreach(var id in activeMeshes.Keys.Where(k=>!active.Contains(k)).ToArray())activeMeshes.Remove(id);
  LastMissingMeshes=0;var result=new List<WorldPart>();
  foreach(var pose in sampled)
  {
   var actor=pose.Actor;if(actor.WeaponClassPath is not {} classPath||weaponParts is null){LastMissingMeshes++;continue;}
   var key=actor.Appearance.Key;
   if(!activeMeshes.TryGetValue(actor.Id,out var cached)||cached.ClassPath!=classPath||cached.CosmeticKey!=key)
   {
    var selected=weaponParts(classPath,key);if(selected.Parts is not {Length:>0} parts){LastMissingMeshes++;continue;}
    if(Dress is not null&&actor.EquippableAt(time) is { } weapon)parts=Dress(weapon,time,parts);
    cached=new(){ClassPath=classPath,CosmeticKey=key,AssetKey=data.ReplaySha256+"|"+classPath+"|"+(key??"default")+"|"+selected.Status,Status=selected.Status,Parts=parts};activeMeshes[actor.Id]=cached;
   }
   if(cached.World.Length==0||cached.Transform!=pose.Transform)
   {
    cached.Transform=pose.Transform;cached.World=cached.Parts.Select((part,index)=>{var vertices=TransformVertices(part.Vertices,pose.Transform);return new WorldPart(actor.Id,index,cached.AssetKey,pose,part,vertices,BoundsOf(vertices),cached.Status);}).ToArray();
   }
   else if(cached.World.Any(p=>p.Pose!=pose))cached.World=cached.World.Select(p=>p with{Pose=pose}).ToArray();
   result.AddRange(cached.World);
  }
  meshes=Array.AsReadOnly(result.ToArray());return meshes;
 }
 internal static float[] TransformVertices(float[] vertices,Matrix3D transform)
 {
  if(vertices.Length%12!=0||!transform.HasInverse)throw new InvalidDataException("Dropped weapon geometry/transform is unsupported.");
  var normal=transform;normal.OffsetX=normal.OffsetY=normal.OffsetZ=0;normal.Invert();normal=new(normal.M11,normal.M21,normal.M31,0,normal.M12,normal.M22,normal.M32,0,normal.M13,normal.M23,normal.M33,0,0,0,0,1);
  var result=(float[])vertices.Clone();for(var k=0;k<result.Length;k+=12)
  {
   var p=transform.Transform(new Point3D(vertices[k],vertices[k+1],vertices[k+2]));var n=normal.Transform(new Vector3D(vertices[k+3],vertices[k+4],vertices[k+5]));if(n.LengthSquared>0)n.Normalize();
   if(!double.IsFinite(p.X)||!double.IsFinite(p.Y)||!double.IsFinite(p.Z)||!double.IsFinite(n.X)||!double.IsFinite(n.Y)||!double.IsFinite(n.Z))throw new InvalidDataException("Dropped weapon has nonfinite transformed geometry.");
   result[k]=(float)p.X;result[k+1]=(float)p.Y;result[k+2]=(float)p.Z;result[k+3]=(float)n.X;result[k+4]=(float)n.Y;result[k+5]=(float)n.Z;
  }
  return result;
 }
 internal static Bounds BoundsOf(float[] vertices)
 {
  if(vertices.Length==0||vertices.Length%12!=0)throw new InvalidDataException("Dropped weapon bounds need vertices.");var min=new Point3D(double.PositiveInfinity,double.PositiveInfinity,double.PositiveInfinity);var max=new Point3D(double.NegativeInfinity,double.NegativeInfinity,double.NegativeInfinity);
  for(var k=0;k<vertices.Length;k+=12){min=new(Math.Min(min.X,vertices[k]),Math.Min(min.Y,vertices[k+1]),Math.Min(min.Z,vertices[k+2]));max=new(Math.Max(max.X,vertices[k]),Math.Max(max.Y,vertices[k+1]),Math.Max(max.Z,vertices[k+2]));}return new(min,max);
 }
}
