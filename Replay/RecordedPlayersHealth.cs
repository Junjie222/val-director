using System.Numerics;
using System.Windows.Media.Media3D;
using NQuaternion=System.Numerics.Quaternion;
using NVector3=System.Numerics.Vector3;
namespace ValorantMvm;

// Read-only answers for the whole-match health check (Verification/MatchHealthAudit.cs). Nothing here changes what is drawn.
internal sealed partial class RecordedPlayers
{
 readonly Dictionary<string,string> bodyRoots=new(StringComparer.Ordinal);
 // Where each drawn agent body came from.
 internal string BodySource(string agent)
 {
  if(!rigs.TryGetValue(agent,out var rig))return "missing";
  if(rig.Primitives.Length>0&&rig.Primitives.All(p=>ReferenceEquals(p.Appearance.Material,ReplayStandInRig.Grey)))return "grey stand-in";
  return SourceOf(bodyRoots.GetValueOrDefault(agent));
 }
 internal static string SourceOf(string? root)
 {
  if(root is null)return "unknown";var build=ReplayPacks.Active.Build;static bool Same(string a,string b)=>string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)),Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),StringComparison.OrdinalIgnoreCase);
  if(ReplayPacks.AgentsForBuild(build).FirstOrDefault(p=>Same(p.Root,root)) is { } own)return own.ReplayBuilds is not null?"this game version":MadeFrom(own.Root) is { } made?made==build?"this game version":"another game version":"pack without a game version";
  return ReplayPacks.AgentsForOtherBuilds(build).Any(p=>Same(p.Root,root))?"another game version":"bundled";
 }
 // Agents made on this PC lie in <set>/agents/<name>; the list of the whole set names the game version they were made from.
 static readonly System.Collections.Concurrent.ConcurrentDictionary<string,string?> madeFrom=new(StringComparer.OrdinalIgnoreCase);
 internal static string? MadeFrom(string root)=>madeFrom.GetOrAdd(root,static folder=>
 {
  try{var list=Path.Combine(Path.GetFullPath(Path.Combine(folder,"..","..")),PreparedCharacters.Manifest);if(!File.Exists(list))return null;using var doc=System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(list));return doc.RootElement.TryGetProperty("game_version",out var version)?version.GetString():null;}
  catch(Exception e)when(e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException){return null;}
 });
 internal IEnumerable<string> GunCodes=>weapons.Keys;
 // The gun whose third-person hold and movements this gun borrows, or null when it has its own.
 internal string? BorrowedHold(string code){if(code is "" or "Melee")return null;var family=Family(code);var own=code switch{"DMR"=>"Dmr","DoubleSniper"=>"Doublesniper",_=>code};return family==own?null:family;}
 internal string? FireClipName(string code)=>FireClip(code)?.Name;
 internal bool HasWeaponClip(string code,string action)=>clips.ContainsKey($"TP_Core_{(code=="Compact"?"Compact":Family(code))}_S0_{action}_UB");
 internal static readonly string[] HealthLimbs=["L_Shoulder","R_Shoulder","L_Elbow","R_Elbow","L_Hand","R_Hand","L_Hip","R_Hip","L_Knee","R_Knee"];
 // LimbTurnDeg = the largest turn of an arm or leg joint from the model's built-in pose; LimbAngles = that turn for every limb joint.
 // GunBasis = how the gun got its place; the hands are measured against the box around the drawn gun and against the gun's own hold.
 internal sealed record HealthPose(double LimbTurnDeg,double[] LimbAngles,double LeastScale,double MostScale,string GunBasis,double? RightHandCm,double? SupportHandCm,Vector3D? Barrel,Point3D? Pelvis,Point3D Drawn);
 readonly System.Runtime.CompilerServices.ConditionalWeakTable<Part[],object> gunBoxes=new();
 Rect3D GunBox(Part[] parts)=>(Rect3D)gunBoxes.GetValue(parts,p=>{var box=Rect3D.Empty;foreach(var part in p)for(var i=0;i+11<part.Vertices.Length;i+=12)box.Union(new Point3D(part.Vertices[i],part.Vertices[i+1],part.Vertices[i+2]));return box;});
 internal HealthPose? HealthPoseAt(int player,long time)
 {
  if(player<0||player>=match.Players.Count||AnimationAt(player,time) is not { } state||!rigs.TryGetValue(match.Players[player].AgentCodename,out var rig))return null;
  var global=GlobalsAt(rig,state);var angles=new List<double>();double least=double.MaxValue,most=0;
  foreach(var name in HealthLimbs)
  {
   var i=Array.IndexOf(rig.Names,name);if(i<0)continue;var parent=rig.Parents[i];var local=parent>=0&&Matrix4x4.Invert(global[parent],out var inverse)?global[i]*inverse:global[i];
   if(!Matrix4x4.Decompose(local,out _,out var turn,out _))continue;
   angles.Add(2*Math.Acos(Math.Clamp(Math.Abs(NQuaternion.Dot(NQuaternion.Normalize(turn),NQuaternion.Normalize(rig.Bind[i].Rotation))),0,1))*180/Math.PI);
   foreach(var axis in new[]{NVector3.UnitX,NVector3.UnitY,NVector3.UnitZ}){var length=NVector3.TransformNormal(axis,global[i]).Length();least=Math.Min(least,length);most=Math.Max(most,length);}
  }
  var root=PresentationRoot(state);Point3D? At(string bone){var i=Array.IndexOf(rig.Names,bone);return i<0?null:BoneWorldFrame(global[i],root,root.Z,state.Sample.ViewYawDeg).Origin;}
  var basis="";double? right=null,support=null;Vector3D? barrel=null;
  if(!state.IsDead&&!state.HideEquippable&&state.Weapon.Length>0&&WeaponFor(state).Parts is { } gun)
  {
   var grip=HeldGripSocket(rig,state,global);
   var measured=NativeHold(state)&&HoldRelationFor(state.Weapon) is not null&&Array.IndexOf(rig.Names,"R_Hand")>=0;
   basis=grip is not null?measured?"measured hold":"first-person grip":Array.IndexOf(rig.Names,"R_WeaponMaster")>=0||Array.IndexOf(rig.Names,"R_WeaponPoint")>=0?"weapon bone":"body origin";
   var socket=HeldWeaponSocket(rig,state,global);barrel=BoneWorldFrame(socket,root,root.Z,state.Sample.ViewYawDeg).X;
   var hand=Array.IndexOf(rig.Names,"R_Hand");var left=Array.IndexOf(rig.Names,"L_Hand");
   if(state.Weapon!="Melee"&&Matrix4x4.Invert(socket,out var intoGun))
   {
    var box=GunBox(gun);if(hand>=0&&!box.IsEmpty){var wrist=Native(NVector3.Transform(global[hand].Translation,intoGun),100);right=HealthRules.ToBox(new(wrist.X,wrist.Y,wrist.Z),box);}
    if(measured&&left>=0&&HoldRelationFor(state.Weapon) is { } hold)support=NVector3.Distance(global[left].Translation,(hold.LeftInGun*socket).Translation)*100;
   }
  }
  return new(angles.Count==0?double.NaN:angles.Max(),[..angles],angles.Count==0?1:least,angles.Count==0?1:most,basis,right,support,barrel,At("Pelvis"),root);
 }
 // The main joints of the drawn body in the world, hips first. Empty when no body is shown.
 internal Point3D[] HealthJoints(int player,long time)
 {
  if(player<0||player>=match.Players.Count||AnimationAt(player,time) is not { } state||!rigs.TryGetValue(match.Players[player].AgentCodename,out var rig))return[];
  var global=GlobalsAt(rig,state);var root=PresentationRoot(state);return[..new[]{"Pelvis","Spine1","Neck","Head","L_Hand","R_Hand","L_Knee","R_Knee","L_Foot","R_Foot"}.Select(n=>Array.IndexOf(rig.Names,n)).Where(i=>i>=0).Select(i=>BoneWorldFrame(global[i],root,root.Z,state.Sample.ViewYawDeg).Origin)];
 }
 // The distance from a world point to a named bone of the drawn body (the line from the bone to its next joints), and where the point lies
 // from there in the body's own directions (x front, y left, z up). Null when that bone or body is not there.
 internal (double DistanceCm,Vector3D BodyOffset)? HealthBoneDistance(int player,long time,string bone,Point3D point)
 {
  if(player<0||player>=match.Players.Count||AnimationAt(player,time) is not { } state||!rigs.TryGetValue(match.Players[player].AgentCodename,out var rig))return null;
  var index=Array.FindIndex(rig.Names,n=>n.Equals(bone,StringComparison.OrdinalIgnoreCase));if(index<0)return null;
  var global=GlobalsAt(rig,state);var root=PresentationRoot(state);Point3D Origin(int i)=>BoneWorldFrame(global[i],root,root.Z,state.Sample.ViewYawDeg).Origin;
  var from=Origin(index);var best=(point-from).Length;var offset=point-from;
  for(var i=0;i<rig.Parents.Length;i++)
  {
   // Only real skeleton joints: weapon and helper bones can sit anywhere.
   if(rig.Parents[i]!=index||rig.Core[i]<0||rig.Names[i].Contains("Weapon",StringComparison.OrdinalIgnoreCase)||rig.Names[i].Contains("IK",StringComparison.Ordinal))continue;
   var to=Origin(i);var d=to-from;if(d.Length>60)continue;var t=d.LengthSquared<1e-9?0:Math.Clamp(Vector3D.DotProduct(point-from,d)/d.LengthSquared,0,1);var near=from+d*t;var length=(point-near).Length;if(length<best){best=length;offset=point-near;}
  }
  var yaw=state.Sample.ViewYawDeg*Math.PI/180;var c=Math.Cos(yaw);var s=Math.Sin(yaw);
  return(best,new(c*offset.X-s*offset.Y,s*offset.X+c*offset.Y,offset.Z));
 }
}
