using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// CPU-only checks. No GL context, app window, renderer, archive reader or native asset loader is required.
static class DroppedWeaponVerification
{
 [StructLayout(LayoutKind.Sequential)]struct HostMemory{public uint Length,Load;public ulong TotalPhysical,AvailablePhysical,TotalPage,AvailablePage,TotalVirtual,AvailableVirtual,Extended;}
 [DllImport("kernel32.dll",SetLastError=true)]static extern bool GlobalMemoryStatusEx(ref HostMemory status);
 internal static object RunCpu(string repositoryRoot,string outputDirectory)
 {
  var clock=Stopwatch.StartNew();var minimumAvailable=ulong.MaxValue;
  void Budget(bool start=false){var memory=new HostMemory{Length=(uint)Marshal.SizeOf<HostMemory>()};if(!GlobalMemoryStatusEx(ref memory))throw new InvalidOperationException("Host memory unavailable.");minimumAvailable=Math.Min(minimumAvailable,memory.AvailablePhysical);if(memory.AvailablePhysical<(start?1000UL:400UL)*1024*1024||Process.GetCurrentProcess().WorkingSet64>(600L<<20)||clock.Elapsed.TotalSeconds>30)throw new InvalidOperationException("Dropped weapon CPU resource guard refused.");}
  Budget(true);Directory.CreateDirectory(outputDirectory);var checks=new List<string>();
  void Check(bool value,string label){Budget();if(!value)throw new InvalidDataException("Dropped weapon CPU check failed: "+label);checks.Add(label);}
  bool Near(double a,double b)=>Math.Abs(a-b)<1e-6;
  void Point(Point3D a,Point3D b,string label)=>Check(Near(a.X,b.X)&&Near(a.Y,b.Y)&&Near(a.Z,b.Z),label);
  var staticLoads=0;var staticSource=RecordedDroppedWeapons.ForContext(false,false,()=>{staticLoads++;throw new InvalidOperationException("Static maps must not hydrate replay libraries");});Check(staticSource is null&&staticLoads==0,"static map never invokes replay/body/weapon loader");
  var zero=new Point3D();var one=new Vector3D(1,1,1);
  Point(RecordedDroppedWeapons.ActorTransform(new(100,200,300),new(0,0,0),one).Transform(zero),new(100,-200,300),"UE centimetres convert Y exactly once");
  Point(RecordedDroppedWeapons.ActorTransform(zero,new(0,90,0),one).Transform(new Point3D(1,0,0)),new(0,-1,0),"full yaw follows reflected native axes");
  Point(RecordedDroppedWeapons.ActorTransform(zero,new(90,0,0),one).Transform(new Point3D(1,0,0)),new(0,0,1),"pitch is not discarded");
  Point(RecordedDroppedWeapons.ActorTransform(zero,new(0,0,90),one).Transform(new Point3D(0,1,0)),new(0,0,1),"roll is not discarded or confused with ping box");
  var wrap=RecordedDroppedWeapons.InterpolateRotation(new(0,359,0),new(0,1,0),.5);var wrapMatrix=RecordedDroppedWeapons.PoseTransform(zero,wrap,one);
  Point(wrapMatrix.Transform(new Point3D(1,0,0)),new(1,0,0),"quaternion interpolation crosses yaw wrap by shortest arc");
  var vertices=new float[]{0,0,0,0,0,1,0,0,0,0,0,-1,0,2,0,0,0,1,1,1,0,0,0,-1};
  var transformed=RecordedDroppedWeapons.TransformVertices(vertices,RecordedDroppedWeapons.ActorTransform(new(10,20,30),new(0,0,90),one));
  var bounds=RecordedDroppedWeapons.BoundsOf(transformed);Check(Near(bounds.Min.X,10)&&Near(bounds.Max.X,10)&&Near(bounds.Min.Y,-20)&&Near(bounds.Max.Y,-20)&&Near(bounds.Min.Z,30)&&Near(bounds.Max.Z,32),"transformed geometry bounds include full roll");
  var packs=new[]{("haven","bd16ef1952fa90771513dca590873197b05d03986731677dff6a3b31ca480946","383ddeac05c48247aacdaed7c555cdd022592f3dce362462341fd7c2dcec1217",2012411L,572,2302),("pearl","a7d26c1ed2a01dcc16070b87085a10a76ff4de0b2a0c5be4368b7e1582ba143c","dc84d5771b1520fa39ae87cceaabfe2ca13165b7af01636dc8babe93a87fb81c",1016006L,273,1095),("corrode","3ec1e1367e1ebc4678d44b42a2b132f0e18ef7566a9e71cb71eecec228fa19df","7bf944d23edfb16d949a762c59b14d150c9b9c8c8a81804ac7d65ee2910a5869",608669L,194,813)};
  foreach(var (name,replay,match,duration,count,movement) in packs)
  {
   var path=Path.Combine(repositoryRoot,".local","fidelity-native-20261023","drop","layers-r2",name,"dropped-weapons.json");var hash=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
   var layer=new PackLayer(path,hash,default);var data=DroppedWeaponData.LoadPinned(layer,replay,match,duration,name=="pearl");Check(data.All.Count==count&&data.All.Sum(a=>a.Samples.Count(s=>s.Kind=="replicated_movement"))==movement,name+" pinned full source counts");
   var source=new RecordedDroppedWeapons(data);var atEnd=source.PosesAt(duration+1);Check(atEnd.Count==0,name+" cannot draw beyond source coverage");
   var loads=0;Check(RecordedDroppedWeapons.ForContext(true,false,()=>{loads++;return source;})==source&&loads==1,name+" match world explicitly enables recorded drop source");
   bool Refused(Action action){try{action();return false;}catch(InvalidDataException){return true;}}
   Check(Refused(()=>DroppedWeaponData.LoadPinned(layer with{Sha256=new string('0',64)},replay,match,duration,false)),name+" changed pin refused");
   Check(Refused(()=>DroppedWeaponData.LoadPinned(layer,new string('0',64),match,duration,false)),name+" wrong replay identity refused");
   Check(Refused(()=>DroppedWeaponData.LoadPinned(layer,replay,new string('0',64),duration,false)),name+" wrong match identity refused");
   if(name!="haven")continue;
   var projectile=data.All.Single(a=>a.ActorGuid==3018);var ground=data.All.Single(a=>a.ActorGuid==3050);
   var at3970=source.PosesAt(3970).Single(p=>p.Actor.Id==projectile.Id);Check(at3970.SourcePacketId==1996,"same millisecond chooses last recorded source sample");
   var at4363=source.PosesAt(4363);Check(at4363.All(p=>p.Actor.Id!=projectile.Id)&&at4363.Any(p=>p.Actor.Id==ground.Id),"exclusive projectile close and inclusive ground spawn");
   var earlier=source.PosesAt(4059).Single(p=>p.Actor.Id==projectile.Id);source.PosesAt(80000);var seek=source.PosesAt(4059).Single(p=>p.Actor.Id==projectile.Id);Point(earlier.NativePosition,seek.NativePosition,"backward seek has no motion history");
   Check(ReferenceEquals(source.PosesAt(4059),source.PosesAt(4059)),"same replay time reuses immutable CPU pose cache");
   var between=source.PosesAt(4100).Single(p=>p.Actor.Id==projectile.Id);Check(between.PoseEvidence=="interpolated recorded samples","between-sample interpolation is labelled");
   var held=source.PosesAt(4350).Single(p=>p.Actor.Id==projectile.Id);Check(held.PoseEvidence=="held last observed pose; later motion unrecorded","tail hold does not invent ballistic motion");
   var providerCalls=0;var part=new RecordedPlayers.Part(vertices,[0,1],new DiffuseMaterial(System.Windows.Media.Brushes.White),false,false,false);
   var meshed=new RecordedDroppedWeapons(data,(classPath,key)=>{providerCalls++;return([part],key,key is null?"default fallback: exact cosmetic unavailable":"native carried cosmetic");});
   var firstMesh=meshed.MeshesAt(4500);var firstGround=firstMesh.Single(p=>p.ActorId==ground.Id);var beforeCalls=providerCalls;
   var sameGround=meshed.MeshesAt(4600).Single(p=>p.ActorId==ground.Id);Check(ReferenceEquals(firstGround.Vertices,sameGround.Vertices)&&providerCalls==beforeCalls,"static ground mesh and native asset lookup reused across playback frames");
   Check(ReferenceEquals(meshed.MeshesAt(4600),meshed.MeshesAt(4600)),"paused freecam reuses full world mesh frame");
   meshed.MeshesAt(4316);var heldMesh=meshed.MeshesAt(4350).Single(p=>p.ActorId==projectile.Id);Check(heldMesh.Pose.PoseEvidence=="held last observed pose; later motion unrecorded","vertex reuse does not retain stale pose evidence");
   var afterClose=meshed.MeshesAt(45056);Check(afterClose.All(p=>p.ActorId!=projectile.Id&&p.ActorId!=ground.Id)&&meshed.ActiveActorCacheCount<=afterClose.Select(p=>p.ActorId).Distinct().Count(),"closed actor CPU mesh cache entries evicted on seek and round transition");
   Check(!data.HasObservedDrop(1816,1522,65220,65220)&&data.HasObservedDrop(1816,1522,65220,65805),"persistent corpse hide waits for observed matching owner and never future owner");
   Check(!data.HasObservedDrop(1816,99999,65220,70000),"different pawn cannot suppress corpse weapon");
   using(var inventory=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(repositoryRoot,".local","preview","app","packs","haven-20261023","replays","bd16ef19","source-weapon-state","weapon-state-data.json"))))
   {
    var native=inventory.RootElement;Check(native.GetProperty("source_replay_sha256").GetString()==data.ReplaySha256,"orphan regression uses same replay native inventory");
    var owner=native.GetProperty("players").EnumerateArray().Single(p=>p.GetProperty("character_guid").GetInt32()==1320);var interval=owner.GetProperty("equipment_intervals").EnumerateArray().Single(e=>e.GetProperty("start_ms").GetInt64()<=450430&&e.GetProperty("end_ms").GetInt64()>=450430);
    Check(interval.GetProperty("actor_guid").GetInt32()==8026&&interval.GetProperty("start_ms").GetInt64()==450212&&interval.GetProperty("end_ms").GetInt64()==450430,"actual Haven 1320 held 8026 in recorded pre-fatal interval");
    var proof=new DroppedWeaponData.HeldInventoryProof(8026,1320,450430);Check(!data.HasObservedDrop(8026,1320,450431,451632),"actual orphan lacks later LastOwner proof");
    Check(data.HasObservedDropFromHeldInventory(8026,1320,450431,451632,proof),"actual orphan corpse gun remains hidden after native 1.2 second notify expires");
    Check(!data.HasObservedDropFromHeldInventory(8026,1320,450431,451632,proof with{SampleTimeMs=450431}),"future inventory proof refused");
    Check(!data.HasObservedDropFromHeldInventory(8026,1320,450431,451632,proof with{SampleTimeMs=450212}),"stale inventory proof before a possible change refused");
    Check(!data.HasObservedDropFromHeldInventory(8026,1320,450431,451632,proof with{EquippableGuid=7984}),"changed held equippable proof refused");
    Check(!data.HasObservedDropFromHeldInventory(8026,1320,450431,451632,proof with{OwnerGuid=914}),"changed inventory owner proof refused");
    Check(!data.HasObservedDropFromHeldInventory(8026,1320,450431,450430,proof),"held inventory does not make the drop exist before source spawn");
   }
   var node=JsonNode.Parse(File.ReadAllText(path))!.AsObject();node["duration_ms"]=duration+1;var wrong=Path.Combine(outputDirectory,"wrong-duration.json");File.WriteAllText(wrong,node.ToJsonString());var wrongHash=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(wrong))).ToLowerInvariant();
   Check(Refused(()=>DroppedWeaponData.LoadPinned(new(wrong,wrongHash,default),replay,match,duration,false)),"repinned malformed duration refused");
  }
  Budget();var report=new{Schema="mvm-dropped-weapon-cpu-verification-1",Passed=true,CheckCount=checks.Count,Checks=checks,ElapsedSeconds=clock.Elapsed.TotalSeconds,PeakWorkingSetBytes=Process.GetCurrentProcess().PeakWorkingSet64,MinimumHostAvailablePhysicalBytes=minimumAvailable,Limit="CPU data/transform/pin evidence only; no GL or native visual acceptance; 600MiB process,400MiB host floor,30second run budget"};File.WriteAllText(Path.Combine(outputDirectory,"dropped-weapons-cpu.json"),JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}));return report;
 }
}
