using System.Globalization;
using System.Text.Json;
using System.Windows.Media.Media3D;
namespace ValorantMvm;
// --verify-native-vfx <new-dir> coverage (also part of "all"): Cascade evaluator coverage, CPU only. Synthetic emitters (bundle-form
// JSON, no assets) pin each module's semantics at a known age; the bundled recorded systems show the effect on known emitters; a survey
// of every enabled emitter in the systems recorded actors and owner effects use states, per module type, whether the evaluator applies
// it, whether it only feeds the (unexported) material graph, or whether it is not translated, weighted by recorded systems and instances.
static class NativeVfxCoverageVerification
{
 static string F(double v)=>v.ToString("R",CultureInfo.InvariantCulture);
 static string Const(params double[] v)=>$"{{\"Table\":{{\"Values\":[{string.Join(",",v.Select(F))}],\"Op\":1,\"EntryCount\":1,\"EntryStride\":{v.Length}}}}}";
 // a two-entry curve over relative time 0..1
 static string Ramp(double[] a,double[] b)=>$"{{\"Table\":{{\"Values\":[{string.Join(",",a.Concat(b).Select(F))}],\"Op\":1,\"EntryCount\":2,\"EntryStride\":{a.Length},\"TimeScale\":1.0,\"TimeBias\":0.0}}}}";
 // one entry holding min and max (Op 2 uniform, Op 3 extremes), optional vector lock flag
 static string Range(double[] lo,double[] hi,int lockFlag=-1,int op=2)=>$"{{\"Table\":{{\"Values\":[{string.Join(",",lo.Concat(hi).Select(F))}],\"Op\":{op},\"EntryCount\":1,\"EntryStride\":{lo.Length*2},\"SubEntryStride\":{lo.Length}{(lockFlag>=0?$",\"LockFlag\":{lockFlag}":"")}}}}}";
 static string Module(string type,string props)=>$"{{\"type\":\"ParticleModule{type}\",\"properties\":{{{props}}}}}";
 static string Emitter(string name,string modules,int burst=1,double delay=0,bool local=true,string extra="",string? typedata=null)
  =>$"{{\"emitter\":\"{name}\",\"required\":{{\"type\":\"ParticleModuleRequired\",\"properties\":{{\"bUseLocalSpace\":{(local?"true":"false")},\"EmitterDuration\":4.0,\"EmitterLoops\":1,\"EmitterDelay\":{F(delay)}{(extra.Length>0?","+extra:"")}}}}},\"spawn\":{{\"type\":\"ParticleModuleSpawn\",\"properties\":{{\"Rate\":{Const(0)},\"BurstList\":[{{\"Count\":{burst},\"CountLow\":-1,\"Time\":0.0}}]}}}},\"typedata\":{typedata??"null"},\"modules\":[{modules}]}}";
 static NativeVfx.ParticleSystemData Sys(params string[] emitters)=>NativeVfx.Synthetic("/Verification/Coverage","["+string.Join(",",emitters)+"]");
 static JsonElement Json(string json)=>JsonDocument.Parse(json).RootElement;
 internal static void Run(NativeVfx vfx,AbilityData data,Action<bool,string> require,Dictionary<string,object> stats)
 {
  // results are attached up front so a failing run still reports what it measured
  const int seed=4242;var results=new Dictionary<string,object>();stats["Coverage"]=results;
  List<NativeVfx.Particle> At(NativeVfx.ParticleSystemData s,double age,bool? ally=null,Func<double,Matrix3D>? frame=null)=>vfx.Evaluate(s,age,seed,ally:ally,frame:frame);
  static bool Near(double a,double b,double tol)=>Math.Abs(a-b)<=tol;
  string Life(double v)=>Module("Lifetime","\"Lifetime\":"+Const(v));
  // Iso arena outro relies on receivers which themselves generate death events. Preserve this through the broader evaluator merge.
  var chainRoot=Emitter("ChainRoot",Life(1)+","+Module("Location","\"StartLocation\":"+Const(10,0,0))+","+Module("Velocity","\"StartVelocity\":"+Const(0,0,100))+","+Module("EventGenerator","\"Events\":[{\"Type\":\"EPET_Death\",\"CustomName\":\"First\"}]"));
  string Receive(string name)=>Module("EventReceiverSpawn","\"EventGeneratorType\":\"EPET_Death\",\"EventName\":\""+name+"\",\"SpawnCount\":"+Const(1)+",\"bInheritVelocity\":true,\"InheritVelocityScale\":"+Const(.5,.5,.5));
  var chainMiddle=Emitter("ChainMiddle",Life(1)+","+Receive("First")+","+Module("EventGenerator","\"Events\":[{\"Type\":\"EPET_Death\",\"CustomName\":\"Second\"}]"),burst:0);
  var chainEnd=Emitter("ChainEnd",Life(2)+","+Receive("Second"),burst:0);var chain=Sys(chainRoot,chainMiddle,chainEnd);
  var chainParticles=At(chain,2.5).Where(p=>p.Emitter.Name=="ChainEnd").ToArray();At(chain,.1);var chainAgain=At(chain,2.5).Where(p=>p.Emitter.Name=="ChainEnd").ToArray();
  results["EventChain"]=new{Count=chainParticles.Length,Particles=chainParticles.Select(p=>new{p.Position,p.Velocity,p.Id}).ToArray()};
  require(chainParticles.Length==1&&(chainParticles[0].Position-new Point3D(10,0,162.5)).Length<.01&&Math.Abs(chainParticles[0].Velocity.Z-25)<1e-6&&chainParticles.Select(p=>(p.Id,p.Position)).SequenceEqual(chainAgain.Select(p=>(p.Id,p.Position))),"Event receivers generate chained death events with inherited position and velocity, deterministic after reverse seek");
  // (a) VelocityOverLifetime: scales the spawn velocity every step (60 Hz from birth) or, Absolute, sets it
  var scaled=At(Sys(Emitter("Scale",Life(2)+","+Module("Velocity","\"StartVelocity\":"+Const(0,100,0))+","+Module("VelocityOverLifetime","\"VelOverLife\":"+Const(.5,.5,.5)))),1).Single();
  var ramped=At(Sys(Emitter("Ramp",Life(2)+","+Module("Velocity","\"StartVelocity\":"+Const(0,100,0))+","+Module("VelocityOverLifetime","\"VelOverLife\":"+Ramp([0,0,0],[1,1,1])))),1).Single();
  var absolute=At(Sys(Emitter("Absolute",Life(2)+","+Module("Velocity","\"StartVelocity\":"+Const(0,100,0))+","+Module("VelocityOverLifetime","\"VelOverLife\":"+Const(0,0,30)+",\"Absolute\":true"))),1).Single();
  results["VelocityOverLifetime"]=new{ConstantHalf=scaled.Position.Y,RampY=ramped.Position.Y,Absolute=new{absolute.Position.Y,absolute.Position.Z}};
  require(Near(scaled.Position.Y,50,1e-6)&&ramped.Position.Y>=25&&ramped.Position.Y<=25.6&&Near(absolute.Position.Y,0,1e-9)&&Near(absolute.Position.Z,30,1e-6),
   "VelocityOverLifetime: 100 cm/s scaled by 0.5 travels 50 cm in 1 s; a 0->1 ramp over a 2 s life travels the integral 25 cm (+ one 60 Hz step); Absolute sets the velocity");
  // (b) AccelerationOverLifetime: velocity += A(t)*dt
  var fall=At(Sys(Emitter("Fall",Life(2)+","+Module("AccelerationOverLifetime","\"AccelOverLife\":"+Const(0,0,-600)))),1).Single();
  results["AccelerationOverLifetime"]=new{fall.Position.Z,VelocityZ=fall.Velocity.Z};
  require(fall.Position.Z<=-300&&fall.Position.Z>=-306&&Near(fall.Velocity.Z,-600,1e-6),"AccelerationOverLifetime: -600 cm/s² from rest falls 300 cm in 1 s (+ one 60 Hz step) and ends at -600 cm/s");
  // (c) AttractorPoint: strength along the unit direction, read by distance; Velocity only unless bAffectBaseVelocity
  string Pull(double range,bool affectBase)=>Emitter("Pull",Life(2)+","+Module("Location","\"StartLocation\":"+Const(200,0,0))+","+Module("AttractorPoint","\"Position\":"+Const(0,0,0)+",\"Range\":"+Const(range)+",\"Strength\":"+Const(1000)+(affectBase?",\"bAffectBaseVelocity\":true":"")));
  var nudged=At(Sys(Pull(1000,false)),.5).Single();var pulled=At(Sys(Pull(1000,true)),.5).Single();var outside=At(Sys(Pull(100,false)),.5).Single();
  results["AttractorPoint"]=new{VelocityOnlyX=nudged.Position.X,BaseVelocityX=pulled.Position.X,OutOfRangeX=outside.Position.X};
  require(nudged.Position.X>191.5&&nudged.Position.X<191.8&&pulled.Position.X>69&&pulled.Position.X<76&&Near(outside.Position.X,200,1e-9),
   "AttractorPoint: 1000 cm/s² pulls only the per-step velocity (200 -> 191.7 cm in 0.5 s), with bAffectBaseVelocity it accumulates (-> about 75 cm), and nothing beyond Range");
  // (d) SizeScaleBySpeed: speed*SpeedScale per axis within [1, MaxScale]
  var stretched=At(Sys(Emitter("Speed",Life(2)+","+Module("Size","\"StartSize\":"+Const(10,10,10))+","+Module("Velocity","\"StartVelocity\":"+Const(0,300,0))+","+Module("SizeScaleBySpeed","\"SpeedScale\":{\"X\":0.01,\"Y\":0.01},\"MaxScale\":{\"X\":2.0,\"Y\":5.0}"))),.5).Single();
  results["SizeScaleBySpeed"]=new{stretched.Size.X,stretched.Size.Y,stretched.Size.Z};
  require(Near(stretched.Size.X,20,1e-9)&&Near(stretched.Size.Y,30,1e-9)&&Near(stretched.Size.Z,10,1e-9),"SizeScaleBySpeed: 300 cm/s at 0.01 per cm/s scales size by 3, X clamped to its MaxScale 2");
  // (e) MeshRotationRateOverLife: sets the mesh rotation rate (turns/s) or scales the spawn rate
  const string mesh="{\"type\":\"ParticleModuleTypeDataMesh\",\"properties\":{\"Mesh\":{\"ObjectPath\":\"/Verification/Mesh.Mesh\"}}}";
  var spun=At(Sys(Emitter("Spin",Life(2)+","+Module("MeshRotationRateOverLife","\"RotRate\":"+Const(0,0,.5)),typedata:mesh)),1).Single();
  var scaledSpin=At(Sys(Emitter("SpinScale",Life(2)+","+Module("MeshRotationRate","\"StartRotationRate\":"+Const(0,0,1))+","+Module("MeshRotationRateOverLife","\"RotRate\":"+Const(.25,.25,.25)+",\"bScaleRotRate\":true"),typedata:mesh)),1).Single();
  results["MeshRotationRateOverLife"]=new{SetYaw=spun.MeshRotationDeg.Y,ScaledYaw=scaledSpin.MeshRotationDeg.Y};
  require(spun.Emitter.Kind=="mesh"&&Near(spun.MeshRotationDeg.Y,180,1e-6)&&Near(scaledSpin.MeshRotationDeg.Y,90,1e-6),"MeshRotationRateOverLife: 0.5 turn/s about Z yaws 180° in 1 s; bScaleRotRate 0.25 of a 1 turn/s spawn rate yaws 90°");
  // (f) seeded variants behave as their base modules (own reconstructed stream)
  var seeded=At(Sys(Emitter("Seeded",Module("Lifetime_Seeded","\"RandomSeedInfo\":{\"RandomSeeds\":[1]},\"Lifetime\":"+Range([1],[2]))+","+Module("Size_Seeded","\"RandomSeedInfo\":{\"RandomSeeds\":[0]},\"StartSize\":"+Range([5,5,5],[9,9,9],4))+","+Module("Color_Seeded","\"StartColor\":"+Range([0,0,0],[1,1,1],-1,3)+",\"StartAlpha\":"+Const(.5))+","+Module("LocationPrimitiveSphere_Seeded","\"StartRadius\":"+Const(13)+",\"StartLocation\":"+Const(0,0,0)),burst:64)),.5);
  results["Seeded"]=new{Count=seeded.Count,MinSize=seeded.Min(p=>p.Size.X),MaxSize=seeded.Max(p=>p.Size.X),MinLife=seeded.Min(p=>p.Life),MaxLife=seeded.Max(p=>p.Life),MaxRadius=seeded.Max(p=>((Vector3D)p.Position).Length)};
  require(seeded.Count==64&&seeded.All(p=>p.Size.X is>=5 and<=9&&p.Size.X==p.Size.Z&&p.Life is>=1 and<=2&&((Vector3D)p.Position).Length<=13+1e-9&&(p.R,p.G,p.B) is (0,0,0) or (1,1,1))&&seeded.Select(p=>p.Size.X).Distinct().Count()>32&&seeded.Any(p=>p.R==0)&&seeded.Any(p=>p.R==1),
   "Seeded variants (Lifetime/Size/Color/LocationPrimitiveSphere _Seeded) apply as their base modules: sizes 5-9 locked XYZ, lives 1-2 s, Op 3 colours at either extreme, within the 13 cm sphere");
  // (g) UVFlippingMode: fixed and per-particle random flips, mirrored within the sub-image
  const string sub="\"SubImages_Horizontal\":2,\"SubImages_Vertical\":1,\"InterpolationMethod\":\"EParticleSubUVInterpMethod::PSUVIM_Linear\"";
  string Flip(string mode,int burst)=>Emitter("Flip",Life(2)+","+Module("Size","\"StartSize\":"+Const(10,10,10))+","+Module("SubUV","\"SubImageIndex\":"+Const(1)),burst,extra:sub+",\"UVFlippingMode\":\"EParticleUVFlipMode::"+mode+"\"");
  var fixedU=At(Sys(Flip("FlipUOnly",8)),.5);var none=At(Sys(Flip("None",1)),.5).Single();var random=At(Sys(Flip("RandomFlipUVIndependent",400)),.5);
  double U0(NativeVfx.Particle p)=>NativeVfxScene.Sprite(p,Matrix3D.Identity,new Point3D(0,0,0),new NativeVfxScene.View(new Point3D(-100,0,0),new(1,0,0),new(0,1,0),new(0,0,1)),1)!.Value.Vertices[6];
  var fu=random.Count(p=>p.FlipU)/(double)random.Count;var fv=random.Count(p=>p.FlipV)/(double)random.Count;
  results["UVFlip"]=new{FixedU=fixedU.All(p=>p.FlipU&&!p.FlipV),RandomFlipU=fu,RandomFlipV=fv,Combinations=random.Select(p=>(p.FlipU,p.FlipV)).Distinct().Count(),FlippedCornerU=U0(fixedU[0]),UnflippedCornerU=U0(none)};
  require(fixedU.All(p=>p.FlipU&&!p.FlipV)&&!none.FlipU&&!none.FlipV&&fu is>.4 and<.6&&fv is>.4 and<.6&&random.Select(p=>(p.FlipU,p.FlipV)).Distinct().Count()==4&&Near(U0(fixedU[0]),1,1e-6)&&Near(U0(none),.5,1e-6),
   "UVFlippingMode: FlipUOnly mirrors U within the sub-image (corner u 0.5 -> 1.0 in the second of two frames), RandomFlipUVIndependent flips U and V about half the time each, independently");
  // (h) distributions: lock flags, Op 3 extremes, unbaked Distribution objects (constant, curves with constant/linear/Hermite keys,
  // uniform, particle parameter fallback)
  double[] D(string dist,double time,double r,int width)=>NativeVfx.Dist(Json("{\"V\":"+dist+"}"),"V",time,r,width)!;
  var samples=Enumerable.Range(1,19).Select(i=>i/20d).ToArray();
  var xz=samples.Select(r=>D(Range([0,0,0],[1,1,1],2),0,r,3)).ToArray();var xyz=samples.Select(r=>D(Range([0,0,0],[1,1,1],4),0,r,3)).ToArray();var free=samples.Select(r=>D(Range([0,0,0],[1,1,1],0),0,r,3)).ToArray();
  var extremes=samples.Select(r=>D(Range([1,2,3],[7,8,9],-1,3),0,r,3)).ToArray();
  string Resolved(string type,string props)=>$"{{\"Distribution\":{{\"ObjectPath\":\"/Verification/D.1\"}},\"Resolved\":{{\"Type\":\"{type}\",\"Properties\":{props}}}}}";
  var curve=Resolved("DistributionFloatConstantCurve","{\"ConstantCurve\":{\"Points\":[{\"InVal\":0.0,\"OutVal\":0.0,\"InterpMode\":\"EInterpCurveMode::CIM_Linear\"},{\"InVal\":0.76,\"OutVal\":3.1}]}}");
  var hermite=Resolved("DistributionFloatConstantCurve","{\"ConstantCurve\":{\"Points\":[{\"InVal\":0.0,\"OutVal\":0.0,\"LeaveTangent\":2.0,\"InterpMode\":\"EInterpCurveMode::CIM_CurveAuto\"},{\"InVal\":1.0,\"OutVal\":1.0,\"ArriveTangent\":0.0}]}}");
  var held=Resolved("DistributionFloatConstantCurve","{\"ConstantCurve\":{\"Points\":[{\"InVal\":0.0,\"OutVal\":5.0,\"InterpMode\":\"EInterpCurveMode::CIM_Constant\"},{\"InVal\":1.0,\"OutVal\":9.0}]}}");
  var vectorCurve=Resolved("DistributionVectorConstantCurve","{\"ConstantCurve\":{\"Points\":[{\"InVal\":0.0,\"OutVal\":{\"X\":0,\"Y\":10,\"Z\":0}},{\"InVal\":2.0,\"OutVal\":{\"X\":2,\"Y\":10,\"Z\":-4}}]}}");
  var parameter=Resolved("DistributionFloatParticleParameter","{\"ParameterName\":\"Wobble\",\"Constant\":0.5,\"MinOutput\":10.0,\"MaxOutput\":20.0}");
  var direct=Resolved("DistributionFloatParticleParameter","{\"ParameterName\":\"Wobble\",\"MaxInput\":5000.0,\"MaxOutput\":5000.0,\"ParamMode\":\"DistributionParamMode::DPM_Direct\"}");
  var baked="{\"Table\":{\"Values\":[4.0],\"Op\":1,\"EntryCount\":1,\"EntryStride\":1},\"Distribution\":{\"ObjectPath\":\"/Verification/D.1\"},\"Resolved\":{\"Type\":\"DistributionFloatConstant\",\"Properties\":{\"Constant\":9.0}}}";
  var dist=new{Curve=D(curve,.38,.5,1)[0],Hermite=D(hermite,.5,.5,1)[0],Held=D(held,.9,.5,1)[0],VectorCurve=D(vectorCurve,1,.5,3),Constant=D(Resolved("DistributionFloatConstant","{\"Constant\":2.0}"),0,.5,1)[0],ConstantDefault=D(Resolved("DistributionFloatConstant","null"),0,.5,1)[0],
   VectorConstant=D(Resolved("DistributionVectorConstant","{\"Constant\":{\"X\":1.0,\"Y\":2.0,\"Z\":3.0}}"),0,.5,3),Uniform=D(Resolved("DistributionFloatUniform","{\"Min\":2.0,\"Max\":4.0}"),0,.5,1)[0],Parameter=D(parameter,0,.5,1)[0],Direct=D(direct,0,.5,1)[0],Baked=D(baked,0,.5,1)[0]};
  results["Distributions"]=dist;
  require(xz.All(v=>v[0]==v[2])&&xz.Any(v=>v[1]!=v[0])&&xyz.All(v=>v[0]==v[1]&&v[1]==v[2])&&free.Any(v=>v[2]!=v[0]),"Vector lock flags: XZ shares one random value between X and Z only, XYZ locks all axes, none leaves them independent");
  require(extremes.All(v=>v is [1,2,3] or [7,8,9])&&extremes.Any(v=>v[0]==1)&&extremes.Any(v=>v[0]==7),"Op 3 (RDO_Extreme) tables give either the min or the max vector, never a value in between");
  require(Near(dist.Curve,1.55,1e-9)&&Near(dist.Hermite,.75,1e-9)&&Near(dist.Held,5,1e-9)&&dist.VectorCurve is [1,10,-2]&&dist.Constant==2&&dist.ConstantDefault==0&&dist.VectorConstant is [1,2,3]&&dist.Uniform==3&&Near(dist.Parameter,15,1e-9)&&dist.Direct==0&&dist.Baked==4,
   "Unbaked distributions evaluate their Distribution object: linear, Hermite (stored tangents) and constant curve keys, vector curves, constants (class default 0), uniform ranges, particle parameters by their Constant fallback and ParamMode; a baked table still wins");
  // (i) LocationEmitter / LocationEmitterDirect
  var lead=Emitter("Lead",Life(0)+","+Module("Location","\"StartLocation\":"+Const(10,20,30))+","+Module("Velocity","\"StartVelocity\":"+Const(0,0,100)),burst:3);
  var follow=Emitter("Follow",Life(0)+","+Module("LocationEmitter","\"EmitterName\":\"Lead\""),burst:2,delay:.5);
  var direct2=Emitter("Direct",Life(0)+","+Module("Location","\"StartLocation\":"+Const(500,0,0))+","+Module("LocationEmitterDirect","\"EmitterName\":\"Lead\""),burst:4,delay:.25);
  var linked=At(Sys(lead,follow,direct2),1);var leaders=linked.Where(p=>p.Emitter.Name=="Lead").ToList();var followers=linked.Where(p=>p.Emitter.Name=="Follow").ToList();var directs=linked.Where(p=>p.Emitter.Name=="Direct").ToList();
  results["LocationEmitter"]=new{Lead=leaders.Select(p=>p.Position+p.Drift).ToArray(),Follow=followers.Select(p=>p.Position+p.Drift).ToArray(),Direct=directs.Select(p=>p.Position+p.Drift).ToArray()};
  require(leaders.Count==3&&leaders.All(p=>(p.Position-new Point3D(10,20,130)).Length<1e-6)&&followers.Count==2&&followers.All(p=>(p.Position-new Point3D(10,20,80)).Length<1e-6)
   &&directs.Count==4&&directs.Count(p=>(p.Position-new Point3D(10,20,130)).Length<1e-6)==3&&directs.Count(p=>(p.Position-new Point3D(500,0,0)).Length<1e-6)==1,
   "LocationEmitter spawns on the source emitter's live particles (where they were at the spawn: z 80 at 0.5 s); LocationEmitterDirect keeps each particle on its source particle (z 130 at 1 s), the extra one keeps its own location");
  // (j) VelocityInheritParent: the owner's velocity at spawn, scaled, into the emitter frame for local space
  Matrix3D Owner(double s,double yaw){var m=new Matrix3D();m.Rotate(new Quaternion(new Vector3D(0,0,1),yaw));m.Translate(new Vector3D(200*s,0,0));return m;}
  string Inherit(bool local)=>Emitter("Inherit",Life(2)+","+Module("VelocityInheritParent","\"Scale\":"+Const(.5,.5,.5)),delay:.5,local:local);
  var world=At(Sys(Inherit(false)),1,frame:s=>Owner(s,0)).Single();var turned=At(Sys(Inherit(true)),1,frame:s=>Owner(s,90)).Single();var noFrame=At(Sys(Inherit(false)),1).Single();
  var worldTurned=At(Sys(Inherit(false)),1,frame:s=>Owner(s,90)).Single();var worldTurnedPlaced=Owner(.5,90).Transform(worldTurned.Velocity);
  results["VelocityInheritParent"]=new{World=world.Velocity,Local=turned.Velocity,WorldYawedBirthFrame=worldTurned.Velocity,WorldYawedPlaced=worldTurnedPlaced,WithoutOwnerPath=noFrame.Velocity};
  require((world.Velocity-new Vector3D(100,0,0)).Length<1e-6&&Near(world.Position.X,50,1e-6)&&(turned.Velocity-new Vector3D(0,-100,0)).Length<1e-6&&(worldTurned.Velocity-new Vector3D(0,-100,0)).Length<1e-6&&(worldTurnedPlaced-new Vector3D(100,0,0)).Length<1e-6&&noFrame.Velocity.Length<1e-9,
   "VelocityInheritParent: half of a 200 cm/s owner velocity at spawn, in the emitter frame at spawn (a yawed owner's local-space frame, or a world-space particle's birth frame that places it back along world +X)");
  // (k) TeamColor on the bundled Gekko blob sphere and Miks trail: the relation colour replaces the TeamColor tint parameter
  const string blob="/Game/Characters/AggroBot/S0/VFX/PS_E/AggroBot_E_BlobDeath_VFX",trail="/Game/Characters/Iris/S0/VFX/C/Iris_C_ConcussTrail_PS";
  NativeVfx.Emitter Teamed(string system,string emitter)=>vfx.System(system)!.Emitters.First(x=>x.Name==emitter&&x.Modules.Any(m=>NativeVfx.ModuleType(m)=="ParticleModuleTeamColor"));
  Vector3D? Tint(string system,string emitter,bool? ally){var e=Teamed(system,emitter);return NativeVfx.TeamTint(e,vfx.SurfaceFor(e.Material),ally)?.Tint;}
  var sphere=Teamed(blob,"Sphere");var drawn=Enumerable.Range(0,80).Select(i=>vfx.Evaluate(new(blob,[sphere],0),i*.05,seed,ally:false).FirstOrDefault()).FirstOrDefault(p=>p is not null);
  var trails=vfx.System(trail)!.Emitters.Where(x=>x.Name=="LongTrail").ToArray();
  var team=new{BlobParameter=vfx.SurfaceFor(sphere.Material)?.TintParameter,BlobAlly=Tint(blob,"Sphere",true),BlobEnemy=Tint(blob,"Sphere",false),BlobUnknown=Tint(blob,"Sphere",null),BlobEvaluatedEnemy=drawn?.Surface?.Tint,
   FakeLightParameter=vfx.SurfaceFor(Teamed(blob,"FakeLight").Material)?.TintParameter,FakeLightAlly=Tint(blob,"FakeLight",true),FakeLightEnemy=Tint(blob,"FakeLight",false),
   TrailParameters=trails.Select(x=>vfx.SurfaceFor(x.Material)?.TintParameter).ToArray(),Trail02Ally=NativeVfx.TeamTint(trails[1],vfx.SurfaceFor(trails[1].Material),true)?.Tint,Trail02Enemy=NativeVfx.TeamTint(trails[1],vfx.SurfaceFor(trails[1].Material),false)?.Tint};
  results["TeamColor"]=team;
  static bool Same(Vector3D? a,double r,double g,double b)=>a is { } v&&Near(v.X,r,1e-6)&&Near(v.Y,g,1e-6)&&Near(v.Z,b,1e-6);
  require(team.BlobParameter=="TeamColor"&&Same(team.BlobAlly,.046875,.260999,1)&&Same(team.BlobEnemy,1,.078125,.078125)&&Same(team.BlobUnknown,1,1,1)&&Same(team.BlobEvaluatedEnemy,1,.078125,.078125)
   &&team.FakeLightParameter=="DecalColor"&&team.FakeLightAlly==team.FakeLightEnemy&&team.TrailParameters is ["SecondaryColor","TeamColor"]&&Same(team.Trail02Ally,1,1,1)&&Same(team.Trail02Enemy,5,.04263,0),
   "TeamColor writes BaseColor (ally) or DefaultEnemyColor (enemy) into the TeamColor tint (Gekko's blob sphere, Miks's second trail, also through Evaluate); an unknown relation keeps the material default; a material tinted by another parameter is untouched");
  // (l) unbaked distributions in the bundle: Gekko trail sub-image (constant 2) and Reyna's orb embers sub-image curve (0 -> 3.1 over 0.76)
  JsonElement ModuleOf(string system,string emitter,string type)=>vfx.System(system)!.Emitters.First(x=>x.Name==emitter).Modules.First(m=>NativeVfx.ModuleType(m)==type).GetProperty("properties");
  var resolvedCount=0;void Count(JsonElement x){if(x.ValueKind==JsonValueKind.Object){if(x.TryGetProperty("Resolved",out _))resolvedCount++;foreach(var p in x.EnumerateObject())Count(p.Value);}else if(x.ValueKind==JsonValueKind.Array)foreach(var v in x.EnumerateArray())Count(v);}
  using(var bundle=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(NativeVfx.DataDirectory,"native-vfx.json"))))Count(bundle.RootElement.GetProperty("particles"));
  var gooFrame=NativeVfx.Dist(ModuleOf("/Game/Characters/AggroBot/S0/VFX/PS_X/Aggrobot_X_idleTrail","Trail","ParticleModuleSubUV"),"SubImageIndex",.3,.5)?[0];
  var embers=NativeVfx.Dist(ModuleOf("/Game/Characters/Vampire/S0/VFX/Ability_C/Vampire_C_Orb_Projectile","Embers","ParticleModuleSubUV"),"SubImageIndex",.38,.5)?[0];
  // (m) recorded emitters: Gekko's reclaim-orb triangles (seeded modules, Op 3 colour), Sova's bolt-impact rotator (velocity over life),
  // Thrash's implosion sparks (attractor) and burst shells (acceleration over life); each against itself without the module
  NativeVfx.Emitter Em(string system,string name)=>vfx.System(system)!.Emitters.First(x=>x.Name==name);
  NativeVfx.Emitter Without(NativeVfx.Emitter e,string type)=>e with{Modules=e.Modules.Where(m=>NativeVfx.ModuleType(m)!=type).ToArray()};
  var tri=Em(blob,"TriFloat");var triLive=vfx.Evaluate(new(blob,[tri],0),.6,seed);
  var colours=new[]{(0.006049,0.071306,0.093059),(0.022662,0.251759,0.328125)};
  const string impact="/Game/Characters/Hunter/S0/VFX/Ability_E/Hunter_Q_BoltImpact_VFX";var rotor=vfx.System(impact)!.Emitters.First(x=>x.Name=="RotatorScale"&&x.Modules.Any(m=>NativeVfx.ModuleType(m)=="ParticleModuleVelocityOverLifetime"));
  var rotorNow=vfx.Evaluate(new(impact,[rotor],0),.5,seed).Single();var rotorPlain=vfx.Evaluate(new(impact,[Without(rotor,"ParticleModuleVelocityOverLifetime")],0),.5,seed).Single();
  var vol=rotor.Modules.First(m=>NativeVfx.ModuleType(m)=="ParticleModuleVelocityOverLifetime").GetProperty("properties");var velocity=rotor.Modules.First(m=>NativeVfx.ModuleType(m)=="ParticleModuleVelocity").GetProperty("properties");
  var startY=rotorPlain.Position.Y-.5*(NativeVfx.Dist(velocity,"StartVelocity",0,.5,3)![1]);double reference=startY;for(var k=0;k<5000;k++){var tau=(k+.5)*.0001;reference+=NativeVfx.Dist(velocity,"StartVelocity",0,.5,3)![1]*NativeVfx.Dist(vol,"VelOverLife",tau/rotorNow.Life,.5,3)![1]*.0001;}
  const string bubbles="/Game/Characters/AggroBot/S0/VFX/PS_C/Aggrobot_C_ExplodeBubbles";var sparks=Em(bubbles,"Tri radianite");var shell=Em(bubbles,"MOsh explode 01");
  double Mean(IEnumerable<NativeVfx.Particle> ps)=>ps.Select(p=>((Vector3D)(p.Position+p.Drift)).Length).DefaultIfEmpty(0).Average();
  var sparksNow=vfx.Evaluate(new(bubbles,[sparks],0),2.75,seed);var sparksPlain=vfx.Evaluate(new(bubbles,[Without(sparks,"ParticleModuleAttractorPoint")],0),2.75,seed);
  var shellNow=vfx.Evaluate(new(bubbles,[shell],0),3.3,seed).Single();var shellPlain=vfx.Evaluate(new(bubbles,[Without(shell,"ParticleModuleAccelerationOverLifetime")],0),3.3,seed).Single();
  vfx.Evaluate(new(bubbles,[sparks],0),2.9,seed);vfx.Evaluate(new(bubbles,[sparks],0),2.6,seed);var replay=vfx.Evaluate(new(bubbles,[sparks],0),2.75,seed);
  results["Recorded"]=new{ResolvedDistributions=resolvedCount,GekkoTrailSubImage=gooFrame,ReynaEmbersSubImageAt038=embers,TriFloat=new{Count=triLive.Count,MinSize=triLive.Select(p=>p.Size.X).DefaultIfEmpty().Min(),MaxSize=triLive.Select(p=>p.Size.X).DefaultIfEmpty().Max(),MaxRadius=triLive.Select(p=>((Vector3D)p.Position).Length).DefaultIfEmpty().Max()},
   BoltRotator=new{SteppedY=rotorNow.Position.Y,ReferenceY=reference,WithoutModuleY=rotorPlain.Position.Y},ThrashSparks=new{Count=sparksNow.Count,MeanRadius=Mean(sparksNow),MeanRadiusWithoutAttractor=Mean(sparksPlain)},ThrashShell=new{Z=shellNow.Position.Z,VelocityZ=shellNow.Velocity.Z,WithoutModuleZ=shellPlain.Position.Z},ReseekIdentical=replay.Select(p=>p.Position).SequenceEqual(sparksNow.Select(p=>p.Position))};
  require(resolvedCount>0&&gooFrame==2&&embers is { } em&&Near(em,1.55,1e-9),"The bundle carries the unbaked distributions' Distribution objects (Resolved): Gekko's trail sub-image is its constant 2, Reyna's orb embers follow their 0 -> 3.1 curve");
  require(triLive.Count==15&&triLive.All(p=>p.Size.X is>=9.1 and<=26&&colours.Any(c=>Near(p.R,c.Item1,1e-9)&&Near(p.G,c.Item2,1e-9)&&Near(p.B,c.Item3,1e-9))&&((Vector3D)p.Position).Length<=13+Math.Sqrt(3)+1e-6),
   "Gekko's reclaim-orb triangles (all _Seeded modules) now have their native sizes 9.1-26 cm, one of the two Op 3 extreme colours and start inside the 13 cm seeded sphere (plus the 1 cm orbit)");
  require(Math.Abs(rotorNow.Position.Y-reference)<.25&&Math.Abs(rotorNow.Position.Y-rotorPlain.Position.Y)>1,"Sova's bolt-impact rotator follows its VelocityOverLifetime curve (within one 60 Hz step of a 0.1 ms reference integral), not the unscaled spawn velocity");
  require(sparksNow.Count>0&&Mean(sparksNow)<Mean(sparksPlain)*.8&&shellNow.Position.Z<shellPlain.Position.Z&&shellNow.Velocity.Z<-1,"Thrash's sparks are pulled toward the attractor point and its burst shells fall under their AccelerationOverLifetime curve");
  require(replay.Select(p=>p.Position).SequenceEqual(sparksNow.Select(p=>p.Position)),"Stepped emitters are deterministic and seekable: re-seeking after other times gives identical particles");
  // (o) sprites as UE4's sprite vertex factory spans them: camera-plane facing for PSA_Square/Rectangle, position facing for
  // PSA_FacingCameraPosition, unmirrored texture, rotation toward screen-down, pivot offsets, axis locks and velocity alignment
  var cam=new NativeVfxScene.View(new Point3D(-300,0,0),new(1,0,0),new(0,1,0),new(0,0,1));
  NativeVfx.Particle Sprite1(string extra,string modules="")=>At(Sys(Emitter("S",Life(2)+","+Module("Size","\"StartSize\":"+Const(20,40,20))+(modules.Length>0?","+modules:""),extra:extra)),.5).Single();
  Point3D[] Corners(NativeVfx.Particle p,Point3D center){var v=NativeVfxScene.Sprite(p,Matrix3D.Identity,center,cam,1)!.Value.Vertices;return Enumerable.Range(0,4).Select(i=>new Point3D(v[i*12],v[i*12+1],v[i*12+2])).ToArray();}
  static Vector3D Dir(Point3D a,Point3D b){var d=b-a;d.Normalize();return d;}
  static bool Same3(Vector3D a,Vector3D b,double tol=1e-6)=>(a-b).Length<=tol;
  const string align="\"ScreenAlignment\":\"EParticleScreenAlignment::";
  var square=Corners(Sprite1(align+"PSA_Square\""),new(0,200,0));var facingPos=Corners(Sprite1(align+"PSA_FacingCameraPosition\""),new(0,200,0));var centred=Corners(Sprite1(align+"PSA_Square\""),new(0,0,0));
  var rotatedSprite=Corners(Sprite1(align+"PSA_Square\"",Module("Rotation","\"StartRotation\":"+Const(.25))),new(0,0,0));
  var pivoted=Corners(Sprite1(align+"PSA_Square\"",Module("PivotOffset","\"PivotOffset\":{\"X\":0.0,\"Y\":-0.5}")),new(0,0,0));var rectangle=Corners(Sprite1(align+"PSA_Rectangle\""),new(0,0,0));
  var negativeX=Corners(Sprite1(align+"PSA_Square\"",Module("OrientationAxisLock","\"LockAxisFlags\":\"EParticleAxisLock::EPAL_NEGATIVE_X\"")),new(0,0,0));
  var rotateZ=Corners(Sprite1(align+"PSA_Square\"",Module("OrientationAxisLock","\"LockAxisFlags\":\"EParticleAxisLock::EPAL_ROTATE_Z\"")),new(0,0,0));
  var upward=Corners(Sprite1(align+"PSA_Velocity\"",Module("Velocity","\"StartVelocity\":"+Const(0,0,100))),new(0,0,0));var diagonal=Corners(Sprite1(align+"PSA_Velocity\"",Module("Velocity","\"StartVelocity\":"+Const(100,0,100))),new(0,0,0));
  var toCam=new Point3D(-300,0,0)-new Point3D(0,200,0);toCam.Normalize();
  results["Sprites"]=new{SquareRight=Dir(square[0],square[1]),FacingPositionRight=Dir(facingPos[0],facingPos[1]),TopLeft=centred[0],RotatedRight=Dir(rotatedSprite[0],rotatedSprite[1]),PivotMinZ=pivoted.Min(c=>c.Z),PivotMaxZ=pivoted.Max(c=>c.Z),RectangleWidth=(rectangle[1]-rectangle[0]).Length,RectangleHeight=(rectangle[3]-rectangle[0]).Length,
   NegativeX=new{Right=Dir(negativeX[0],negativeX[1]),Down=Dir(negativeX[0],negativeX[3])},RotateZ=new{Right=Dir(rotateZ[0],rotateZ[1]),Down=Dir(rotateZ[0],rotateZ[3])},Velocity=new{Right=Dir(upward[0],upward[1]),Down=Dir(upward[0],upward[3]),DiagonalDown=Dir(diagonal[0],diagonal[3])}};
  require(Same3(Dir(square[0],square[1]),new(0,1,0))&&Same3(Dir(square[0],square[3]),new(0,0,-1))&&Math.Abs(Vector3D.DotProduct(Dir(facingPos[0],facingPos[1]),toCam))<1e-6&&Dir(facingPos[0],facingPos[1]).X<-.5,
   "Sprites: PSA_Square keeps the camera's right/up off-axis (view-plane facing); PSA_FacingCameraPosition turns toward the camera position");
  require(centred[0].Y<0&&centred[0].Z>0&&Same3(Dir(rotatedSprite[0],rotatedSprite[1]),new(0,0,-1))&&Math.Abs(pivoted.Min(c=>c.Z))<1e-6&&Math.Abs(pivoted.Max(c=>c.Z)-20)<1e-6&&Math.Abs((rectangle[1]-rectangle[0]).Length-20)<1e-6&&Math.Abs((rectangle[3]-rectangle[0]).Length-40)<1e-6,
   "Sprites: texture top-left on screen top-left (not mirrored), a quarter-turn rotation points the texture's right toward screen-down, PivotOffset Y -0.5 lifts the sprite onto the particle, PSA_Rectangle uses SizeX by SizeY");
  require(Same3(Dir(negativeX[0],negativeX[1]),new(0,-1,0))&&Same3(Dir(negativeX[0],negativeX[3]),new(0,0,1))&&Same3(Dir(rotateZ[0],rotateZ[1]),new(0,0,1))&&Same3(Dir(rotateZ[0],rotateZ[3]),new(0,1,0))
   &&Same3(Dir(upward[0],upward[1]),new(0,1,0))&&Same3(Dir(upward[0],upward[3]),new(0,0,-1))&&Same3(Dir(diagonal[0],diagonal[3]),new(-Math.Sqrt(.5),0,-Math.Sqrt(.5))),
   "Sprites: EPAL_NEGATIVE_X negates both locked axes, EPAL_ROTATE_Z runs the texture's right along the axis and turns about it, PSA_Velocity aligns the texture's up with the (unprojected) velocity");
  // (p) camera-facing mesh particles (TypeDataMesh CameraFacingOption, bFaceCameraDirectionRatherThanPosition, bApplyParticleRotationAsSpin)
  string MeshTd(string props)=>"{\"type\":\"ParticleModuleTypeDataMesh\",\"properties\":{\"Mesh\":{\"ObjectPath\":\"/Verification/Mesh.Mesh\"},\"bCameraFacing\":true"+props+"}}";
  NativeVfx.Particle MeshP(string props,string modules="")=>At(Sys(Emitter("M",Life(2)+(modules.Length>0?","+modules:""),typedata:MeshTd(props))),.5).Single();
  (Vector3D X,Vector3D Y,Vector3D Z) Axes(NativeVfx.Particle p,Point3D center,NativeVfxScene.View view){var m=NativeVfxScene.MeshOrientation(p,Matrix3D.Identity,center,view);return(new(m.M11,m.M12,m.M13),new(m.M21,m.M22,m.M23),new(m.M31,m.M32,m.M33));}
  string Facing(string option)=>",\"CameraFacingOption\":\"EMeshCameraFacingOptions::"+option+"\"";var at=new Point3D(0,200,0);
  var zUp=Axes(MeshP(Facing("XAxisFacing_ZUp")),at,cam);var negYUp=Axes(MeshP(Facing("XAxisFacing_NegativeYUp")),at,cam);var byDirection=Axes(MeshP(Facing("XAxisFacing_ZUp")+",\"bFaceCameraDirectionRatherThanPosition\":true"),at,cam);
  var velocityAligned=Axes(MeshP(Facing("VelocityAligned_ZAxisFacing"),Module("Velocity","\"StartVelocity\":"+Const(0,0,100))),at,cam);
  var locked=Axes(MeshP(Facing("LockedAxis_NegativeZAxisFacing")+",\"AxisLockOption\":\"EParticleAxisLock::EPAL_Z\""),at,cam);
  var spinning=Axes(MeshP(Facing("XAxisFacing_ZUp")+",\"bApplyParticleRotationAsSpin\":true",Module("Rotation","\"StartRotation\":"+Const(.25))),at,cam);var unspun=Axes(MeshP(Facing("XAxisFacing_ZUp"),Module("Rotation","\"StartRotation\":"+Const(.25))),at,cam);
  var above=new NativeVfxScene.View(new Point3D(0,0,300),new(0,0,-1),new(0,1,0),new(1,0,0));var noUp=Axes(MeshP(Facing("XAxisFacing_NoUp")),new(0,0,0),above);
  var flat=At(Sys(Emitter("Flat",Life(2)+","+Module("MeshRotation","\"StartRotation\":"+Const(0,0,.25)),typedata:"{\"type\":\"ParticleModuleTypeDataMesh\",\"properties\":{\"Mesh\":{\"ObjectPath\":\"/Verification/Mesh.Mesh\"}}}")),.5).Single();var flatX=NativeVfxScene.MeshOrientation(flat,Matrix3D.Identity,at,cam);
  static object Basis((Vector3D X,Vector3D Y,Vector3D Z) a)=>new{X=new[]{a.X.X,a.X.Y,a.X.Z},Y=new[]{a.Y.X,a.Y.Y,a.Y.Z},Z=new[]{a.Z.X,a.Z.Y,a.Z.Z}};
  results["MeshFacing"]=new{ZUp=Basis(zUp),NegativeYUp=Basis(negYUp),ByDirection=Basis(byDirection),VelocityAligned=Basis(velocityAligned),LockedNegativeZ=Basis(locked),Spin=Basis(spinning),NoSpinFlag=Basis(unspun),NoUp=Basis(noUp),NotFacingX=new[]{flatX.M11,flatX.M12,flatX.M13}};
  require(Same3(zUp.X,toCam)&&Same3(zUp.Z,new(0,0,1))&&Same3(negYUp.X,toCam)&&Same3(negYUp.Y,new(0,0,-1))&&Same3(byDirection.X,new(-1,0,0))&&Same3(velocityAligned.X,new(0,0,1))&&Same3(velocityAligned.Z,toCam)&&Same3(locked.X,new(0,0,1))&&Same3(locked.Z,-toCam),
   "Camera-facing mesh particles: XAxisFacing_ZUp/NegativeYUp turn X toward the camera with Z/-Y up, bFaceCameraDirectionRatherThanPosition faces against the view direction, VelocityAligned keeps X on the velocity and LockedAxis on the lock axis with the named axis toward (negative: away from) the camera");
  require(Same3(spinning.X,toCam)&&Same3(spinning.Y,new(0,0,-1))&&Same3(unspun.Z,new(0,0,1))&&Same3(noUp.X,new(0,0,1))&&Same3(noUp.Y,new(0,1,0))&&Same3(new(flatX.M11,flatX.M12,flatX.M13),new(0,1,0)),
   "Camera-facing mesh particles: bApplyParticleRotationAsSpin rolls about X by the sprite rotation (ignored without it), XAxisFacing_NoUp takes the shortest turn, non-facing meshes keep their MeshRotation");
  var scaledEmitter=Matrix3D.Identity;scaledEmitter.Scale(new(1.2,1.2,1.2));scaledEmitter.Rotate(new Quaternion(new Vector3D(0,0,1),-180));
  var scaledOrientation=NativeVfxScene.MeshOrientation(flat,scaledEmitter,at,cam);var axisLengths=new[]{new Vector3D(scaledOrientation.M11,scaledOrientation.M12,scaledOrientation.M13).Length,new Vector3D(scaledOrientation.M21,scaledOrientation.M22,scaledOrientation.M23).Length,new Vector3D(scaledOrientation.M31,scaledOrientation.M32,scaledOrientation.M33).Length};
  results["MeshEmitterScale"]=new{EmitterUniformScale=1.2,OrientationAxisLengths=axisLengths};
  require(axisLengths.All(n=>Math.Abs(n-1)<1e-9),"Non-facing mesh orientation removes emitter scale already applied to particle size, preserving Sova's native 1.2 component scale exactly once");
  // (q) MaxDrawCount: sprite/mesh emitters draw at most that many particles (UE defaults: bUseMaxDrawCount true, 500)
  var drawLimited=At(Sys(Emitter("Limit",Life(0),burst:5,extra:"\"MaxDrawCount\":2")),1);var undrawn=NativeVfxScene.Undrawn(drawLimited);
  var unlimited=Sys(Emitter("Unlimited",Life(0),extra:"\"MaxDrawCount\":2,\"bUseMaxDrawCount\":false")).Emitters[0];var plain=Sys(Emitter("Plain",Life(0))).Emitters[0];
  results["MaxDrawCount"]=new{Live=drawLimited.Count,Undrawn=undrawn.Count,Default=NativeVfx.MaxDrawCount(plain),Disabled=NativeVfx.MaxDrawCount(unlimited)};
  require(drawLimited.Count==5&&undrawn.Count==3&&NativeVfx.MaxDrawCount(drawLimited[0].Emitter)==2&&NativeVfx.MaxDrawCount(plain)==500&&NativeVfx.MaxDrawCount(unlimited)==int.MaxValue,"MaxDrawCount 2 draws two of five live particles; the default limit is 500 and bUseMaxDrawCount false removes it");
  // (r) LocationDirect: the particle sits on Location(t) + LocationOffset (through the owner's current transform for world space)
  string Direct(bool local)=>Emitter("Direct",Life(1)+","+Module("LocationDirect","\"Location\":"+Ramp([0,0,0],[0,0,100])+",\"LocationOffset\":"+Const(10,0,0)+",\"ScaleFactor\":"+Const(1,1,1)),local:local);
  var directLocal=At(Sys(Direct(true)),.5).Single();var directWorld=At(Sys(Direct(false)),.5,frame:s=>Owner(s,0)).Single();
  results["LocationDirect"]=new{Local=directLocal.Position,LocalVelocity=directLocal.Velocity,WorldInBirthFrame=directWorld.Position};
  require(Same3((Vector3D)directLocal.Position,new(10,0,50))&&Math.Abs(directLocal.Velocity.Z-100)<1e-6&&Same3((Vector3D)directWorld.Position,new(110,0,50)),"LocationDirect: halfway through life the particle is at Location(0.5) + offset = (10,0,50) moving 100 cm/s; a world-space one follows the owner's current transform (+100 cm)");
  // (s) SourceMovement: world-space particles move by SourceMovementScale times the owner's movement; local-space ones do not
  string Source(bool local)=>Emitter("Source",Life(2)+","+Module("SourceMovement","\"SourceMovementScale\":"+Const(.5,.5,.5)),local:local);
  var movedWorld=At(Sys(Source(false)),1,frame:s=>Owner(s,0)).Single();var movedLocal=At(Sys(Source(true)),1,frame:s=>Owner(s,0)).Single();
  results["SourceMovement"]=new{World=movedWorld.Position,Local=movedLocal.Position};
  require(Same3((Vector3D)movedWorld.Position,new(100,0,0),1e-6)&&Same3((Vector3D)movedLocal.Position,new(0,0,0)),"SourceMovement: a world-space particle moves half of the owner's 200 cm in 1 s; a local-space one is unaffected");
  // (t) LocationWorldOffset: the offset stays in world space when the owner is turned
  var worldOffset=At(Sys(Emitter("WorldOffset",Life(2)+","+Module("LocationWorldOffset","\"StartLocation\":"+Const(100,0,0)),local:false)),.5,frame:s=>Owner(0,90)).Single();var placedOffset=Owner(0,90).Transform(worldOffset.Position);
  results["LocationWorldOffset"]=new{BirthFrame=worldOffset.Position,World=placedOffset};
  require(Same3((Vector3D)placedOffset,new(100,0,0))&&Same3((Vector3D)worldOffset.Position,new(0,-100,0)),"LocationWorldOffset: +100 cm X in world stays +X when the owner is yawed 90° (emitter frame -Y)");
  // (u) LocationPrimitiveTriangle: points inside the isosceles triangle (apex +Height/2, base half-width Height*tan(Angle/2)), Thickness on Z
  string Triangle(double thickness)=>Emitter("Tri",Life(2)+","+Module("LocationPrimitiveTriangle","\"StartOffset\":"+Const(-30,0,0)+",\"Height\":"+Const(50)+",\"Angle\":"+Const(20)+",\"Thickness\":"+Const(thickness)),burst:200);
  var flatTri=At(Sys(Triangle(0)),.5);var thickTri=At(Sys(Triangle(10)),.5);var halfBase=50*Math.Tan(10*Math.PI/180);
  bool Inside(NativeVfx.Particle p)=>p.Position.X>=-55-1e-9&&p.Position.X<=-5+1e-9&&Math.Abs(p.Position.Y)<=halfBase*(-5-p.Position.X)/50+1e-9;
  results["LocationPrimitiveTriangle"]=new{Count=flatTri.Count,MinX=flatTri.Min(p=>p.Position.X),MaxX=flatTri.Max(p=>p.Position.X),MaxY=flatTri.Max(p=>Math.Abs(p.Position.Y)),ThickZ=new{Min=thickTri.Min(p=>p.Position.Z),Max=thickTri.Max(p=>p.Position.Z)}};
  require(flatTri.Count==200&&flatTri.All(p=>Inside(p)&&p.Position.Z==0)&&thickTri.All(p=>Inside(p)&&Math.Abs(p.Position.Z)<=5)&&thickTri.Max(p=>p.Position.Z)>2&&flatTri.Max(p=>Math.Abs(p.Position.Y))>2,
   "LocationPrimitiveTriangle: 200 spawns fall inside the 50 cm, 20° triangle offset -30 cm on X, flat with Thickness 0 and within ±5 cm on Z with Thickness 10");
  // (v) rotation-rate multipliers over life (sprite and mesh): the spawn rate times the curve, integrated in 60 Hz steps
  var rateLife=At(Sys(Emitter("RateLife",Life(2)+","+Module("RotationRate","\"StartRotationRate\":"+Const(1))+","+Module("RotationRateMultiplyLife","\"LifeMultiplier\":"+Ramp([0],[2])))),1).Single();
  var meshLife=At(Sys(Emitter("MeshLife",Life(2)+","+Module("MeshRotationRate","\"StartRotationRate\":"+Const(0,0,1))+","+Module("MeshRotationRateMultiplyLife","\"LifeMultiplier\":"+Const(.5,.5,.5)),typedata:mesh)),1).Single();
  results["RotationRateMultiplyLife"]=new{SpriteTurns=rateLife.Rotation/(2*Math.PI),MeshYaw=meshLife.MeshRotationDeg.Y};
  require(rateLife.Rotation/(2*Math.PI) is>.5 and<.51&&Math.Abs(meshLife.MeshRotationDeg.Y-180)<1e-6,"RotationRateMultiplyLife: 1 turn/s scaled by a 0 -> 2 ramp over a 2 s life turns 0.5 turns in 1 s (+ one 60 Hz step); MeshRotationRateMultiplyLife 0.5 halves a 1 turn/s yaw to 180°");
  // (w) MeshMaterial: per-section mesh material overrides (before bOverrideMaterial and the mesh's own materials)
  var meshMaterial=Sys(Emitter("MeshMaterial",Life(2)+","+Module("MeshMaterial","\"MeshMaterials\":[{\"ObjectPath\":\"/Verification/A_MI.0\"},null]"),typedata:mesh)).Emitters[0];
  results["MeshMaterial"]=new{Section0=NativeVfx.MeshMaterialOverride(meshMaterial,0),Section1=NativeVfx.MeshMaterialOverride(meshMaterial,1),Section2=NativeVfx.MeshMaterialOverride(meshMaterial,2)};
  require(NativeVfx.MeshMaterialOverride(meshMaterial,0)=="/Verification/A_MI"&&NativeVfx.MeshMaterialOverride(meshMaterial,1) is null&&NativeVfx.MeshMaterialOverride(meshMaterial,2) is null,"MeshMaterial: the first section takes the module's first material; a null or missing entry keeps the emitter or mesh material");
  // (x) size modules in Cascade's update order: SizeMultiplyLife multiplies the current size, SizeScale resets it to BaseSize*scale
  string SizeModule=Module("Size","\"StartSize\":"+Const(10,10,10));string Multiply=Module("SizeMultiplyLife","\"LifeMultiplier\":"+Const(2,2,2));string Scale=Module("SizeScale","\"SizeScale\":"+Const(3,3,3));
  double SizeOf(params string[] modules)=>At(Sys(Emitter("Sizes",Life(2)+","+string.Join(",",modules))),.5).Single().Size.X;
  var sizes=new{MultiplyThenScale=SizeOf(SizeModule,Multiply,Scale),ScaleThenMultiply=SizeOf(SizeModule,Scale,Multiply),ScaleBeforeSize=SizeOf(Scale,SizeModule),NoSizeModule=SizeOf(Multiply)};
  results["SizeOrder"]=sizes;
  require(sizes.MultiplyThenScale==30&&sizes.ScaleThenMultiply==60&&sizes.ScaleBeforeSize==30&&sizes.NoSizeModule==2,"Size modules: SizeScale scales BaseSize (a preceding SizeMultiplyLife is discarded, a following one multiplies), its module position before Size does not matter, a particle without Size is 1 cm");
  // (y) ParticleModuleParameterDynamic: the four per-particle values (UserSet over relative time, spawn-time-only, emitter time, velocity)
  string DynParam(string name,string method,string value,string extra="")=>$"{{\"ParamName\":\"{name}\",\"ValueMethod\":\"EEmitterDynamicParameterValue::EDPV_{method}\",\"ParamValue\":{value}{extra}}}";
  var dynModule=Json("{\"DynamicParams\":["+DynParam("AnimPhase","UserSet",Ramp([0],[1]))+","+DynParam("Held","UserSet",Ramp([2],[4]),",\"bSpawnTimeOnly\":true")+","+DynParam("Clock","UserSet",Ramp([0],[10]),",\"bUseEmitterTime\":true")+","+DynParam("Speed","VelocityX",Const(.5))+"]}");
  var magModule=Json("{\"DynamicParams\":["+DynParam("Mag","VelocityMag",Const(3))+","+DynParam("ScaledMag","VelocityMag",Const(3),",\"bScaleVelocityByParamValue\":true")+"]}");
  var dynValues=NativeVfx.DynamicValues(dynModule,.25,.1,.6,new(40,0,0),_=>.5);var magValues=NativeVfx.DynamicValues(magModule,.25,.1,.6,new(0,30,40),_=>.5);
  var dynParticle=At(Sys(Emitter("Dyn",Life(2)+","+Module("ParameterDynamic",dynModule.GetRawText()[1..^1]))),.5).Single();var plainParticle=At(Sys(Emitter("NoDyn",Life(2))),.5).Single();
  results["DynamicParameters"]=new{Values=dynValues,Velocity=magValues,EvaluatedAtQuarterLife=dynParticle.Dynamic,WithoutModule=plainParticle.Dynamic};
  require(Near(dynValues[0],.25,1e-12)&&Near(dynValues[1],2,1e-12)&&Near(dynValues[2],6,1e-9)&&Near(dynValues[3],20,1e-12)&&Near(magValues[0],50,1e-9)&&Near(magValues[1],150,1e-9)&&dynParticle.Dynamic is { } dp&&Near(dp[0],.25,1e-12)&&Near(dp[1],2,1e-12)&&Near(dp[2],5,1e-9)&&dp[3]==0&&plainParticle.Dynamic is null,
   "ParameterDynamic: UserSet follows relative time (0.25), bSpawnTimeOnly holds the spawn value (2), bUseEmitterTime reads the emitter time (6), VelocityX is the velocity times ParamValue (20), VelocityMag scales only with bScaleVelocityByParamValue; particles carry the values, none without the module");
  // (z) material FlipBook: the sheet grid (Rows/Columns parameters, or inferred from empty image borders) and the recorded Gekko goo
  static byte[] Sheet(int w,int h,int c,int r,int radius,int skip=-1){var px=new byte[w*h*4];for(var j=0;j<r;j++)for(var i=0;i<c;i++){if(j*c+i==skip)continue;var cx=(i+.5)*w/c;var cy=(j+.5)*h/r;for(var y=0;y<h;y++)for(var x=0;x<w;x++)if((x+.5-cx)*(x+.5-cx)+(y+.5-cy)*(y+.5-cy)<=radius*radius)px[(y*w+x)*4+3]=255;}return px;}
  static int[]? G((int Columns,int Rows)? g)=>g is { } x?[x.Columns,x.Rows]:null;
  var grids=new{Square4=G(NativeVfx.SheetGrid(256,256,Sheet(256,256,4,4,24))),Tall3=G(NativeVfx.SheetGrid(300,600,Sheet(300,600,3,3,40))),LastEmpty2=G(NativeVfx.SheetGrid(128,128,Sheet(128,128,2,2,24,3))),SingleDisc=G(NativeVfx.SheetGrid(256,256,Sheet(256,256,1,1,30))),Opaque=G(NativeVfx.SheetGrid(64,64,Enumerable.Repeat((byte)255,64*64*4).ToArray()))};
  var gooTop=Em(blob,"FlipbookGooTop");var gooBot=Em(blob,"FlipbookGooBot");var burst=Em(bubbles,"MOsh explode 01");var sparkle=Em(bubbles,"Tri radianite");
  var topSurface=vfx.SpriteSurfaceFor(gooTop.Material);var botSurface=vfx.SpriteSurfaceFor(gooBot.Material);var burstSurface=vfx.SpriteSurfaceFor(burst.Material);
  var burstFrames=new List<(double Rel,double Phase,int Frame,int Columns)>();for(var k=0;k<80;k++){var age=3+k*.01;foreach(var q in vfx.Evaluate(new(bubbles,[burst],0),age,seed))burstFrames.Add((q.Age/q.Life,q.Dynamic![0],q.Frame,q.Columns));}
  const string gooTrail="/Game/Characters/AggroBot/S0/VFX/PS_Q/Aggrobot_Q_gooTrail";var ownSub=vfx.System(gooTrail)?.Emitters.FirstOrDefault(x=>x.Name=="Trail"&&x.Kind=="sprite");
  var ownSubParticle=ownSub is null?null:Enumerable.Range(1,60).Select(k=>vfx.Evaluate(new(gooTrail,[ownSub],0),k*.05,seed).FirstOrDefault()).FirstOrDefault(q=>q is not null);
  results["MaterialFlipbook"]=new{Grids=grids,GooTop=new{topSurface?.Flipbook,topSurface?.TextureParameter},GooBottom=new{botSurface?.Flipbook,botSurface?.TextureParameter},MoshBurst=new{burstSurface?.Flipbook,burstSurface?.TextureParameter,Samples=burstFrames.Count,FirstFrame=burstFrames.Select(x=>x.Frame).DefaultIfEmpty(-1).Min(),LastFrame=burstFrames.Select(x=>x.Frame).DefaultIfEmpty(-1).Max()},
   SparkleFlipbook=vfx.SpriteSurfaceFor(sparkle.Material)?.Flipbook,OwnSubImages=ownSubParticle is null?null:new{ownSubParticle.Columns,ownSubParticle.Rows,MaterialFlipbook=ownSubParticle.Surface?.Flipbook}};
  require(grids.Square4 is [4,4]&&grids.Tall3 is [3,3]&&grids.LastEmpty2 is [2,2]&&grids.SingleDisc is null&&grids.Opaque is null,
   "Sheet grid inference: 4x4 and 3x3 (tall images) sheets are found from their empty image borders, a trailing empty image is allowed, a single centred disc or an opaque texture gives no grid");
  require(topSurface?.Flipbook is {Slot:1,Columns:3,Rows:3,GridFromParameters:true}&&topSurface.TextureParameter.EndsWith("T_Gekko_Moco_Test",StringComparison.Ordinal)&&botSurface?.Flipbook is {Slot:0,Columns:4,Rows:4,GridFromParameters:false}&&botSurface.TextureParameter.EndsWith("Aggrobot_slimeFlipbook",StringComparison.Ordinal)
   &&burstSurface?.Flipbook is {Slot:0,Columns:4,Rows:4,GridFromParameters:false}&&vfx.SpriteSurfaceFor(sparkle.Material)?.Flipbook is null,
   "Recorded FlipBook materials: Gekko's reclaim goo top sheet (AnimPhase in slot 1, Rows/Columns 3x3, its UV sheet rather than the matcap), the goo bottom and Mosh burst sheets (slot 0, 4x4 inferred); a material without FlipBook has none");
  require(burstFrames.Count>=20&&burstFrames.All(x=>x.Columns==4&&x.Frame==Math.Clamp((int)Math.Floor(x.Phase*16),0,15)&&Math.Abs(x.Phase-.99*x.Rel)<1e-9)&&burstFrames.Min(x=>x.Frame)==0&&burstFrames.Max(x=>x.Frame)>=14&&(ownSubParticle is null||ownSubParticle.Columns==2&&ownSubParticle.Rows==2),
   "Mosh burst sprites step through their 16 sheet images by AnimPhase (0 -> 0.99 over life, image floor(phase x 16)); an emitter with its own sub-images keeps them");
  // (aa) EventGenerator -> EventReceiverSpawn: death events spawn SpawnCount particles where each generator particle died (inheriting a
  // scaled velocity), spawn events every Frequency-th spawn, names and types filter, nothing before the events
  var generator=Emitter("Gen",Life(1)+","+Module("Location","\"StartLocation\":"+Const(10,0,0))+","+Module("Velocity","\"StartVelocity\":"+Const(0,0,100))+","+
   Module("EventGenerator","\"Events\":[{\"Type\":\"EParticleEventType::EPET_Death\",\"Frequency\":0,\"CustomName\":\"Pop\"},{\"Type\":\"EParticleEventType::EPET_Spawn\",\"Frequency\":2,\"CustomName\":\"Born\"}]"),burst:3);
  var onDeath=Emitter("OnDeath",Life(2)+","+Module("EventReceiverSpawn","\"EventGeneratorType\":\"EParticleEventType::EPET_Death\",\"EventName\":\"Pop\",\"SpawnCount\":"+Const(2)+",\"bInheritVelocity\":true,\"InheritVelocityScale\":"+Const(.5,.5,.5)),burst:0);
  var onSpawn=Emitter("OnSpawn",Life(2)+","+Module("EventReceiverSpawn","\"EventName\":\"Born\",\"SpawnCount\":"+Const(1)),burst:0);
  var wrongName=Emitter("WrongName",Life(2)+","+Module("EventReceiverSpawn","\"EventName\":\"Other\",\"SpawnCount\":"+Const(1)),burst:0);
  var eventSystem=Sys(generator,onDeath,onSpawn,wrongName);var early=At(eventSystem,.5);var late=At(eventSystem,1.5);At(eventSystem,.2);var lateAgain=At(eventSystem,1.5);
  List<NativeVfx.Particle> Of(List<NativeVfx.Particle> ps,string name)=>ps.Where(q=>q.Emitter.Name==name).ToList();
  results["EventReceiverSpawn"]=new{Early=new{Generator=Of(early,"Gen").Count,OnDeath=Of(early,"OnDeath").Count,OnSpawn=Of(early,"OnSpawn").Count},Late=new{Generator=Of(late,"Gen").Count,OnDeath=Of(late,"OnDeath").Select(q=>q.Position).ToArray(),OnSpawn=Of(late,"OnSpawn").Select(q=>q.Position).ToArray(),WrongName=Of(late,"WrongName").Count}};
  require(Of(early,"Gen").Count==3&&Of(early,"OnDeath").Count==0&&Of(early,"OnSpawn").Count==1&&Of(late,"Gen").Count==0&&Of(late,"OnDeath").Count==6&&Of(late,"OnDeath").All(q=>(q.Position-new Point3D(10,0,125)).Length<1e-3&&Math.Abs(q.Velocity.Z-50)<1e-6)
   &&Of(late,"OnSpawn").Count==1&&(Of(late,"OnSpawn")[0].Position-new Point3D(10,0,0)).Length<1e-9&&Of(late,"WrongName").Count==0&&late.Select(q=>q.Position).SequenceEqual(lateAgain.Select(q=>q.Position)),
   "EventReceiverSpawn: three generator deaths at (10,0,100) spawn 2 particles each that inherit half the 100 cm/s (z 125 half a second later), the every-2nd spawn event spawns one at the spawn point, another event name spawns nothing, none before the events, re-seeking repeats them");
  // (n) survey: every module type of every enabled emitter in the systems recorded actors and owner effects use, weighted by recorded
  // systems and instances; and every emitter that is not drawn, with the reason
  var recorded=new Dictionary<string,int>(StringComparer.Ordinal);
  foreach(var o in data.WorldObjects.Where(o=>o.Kind is "world_object" or "projectile" or "ability_pawn"))if(vfx.ActorFor(o.ClassPath) is { } actor)
   foreach(var c in actor.Components.Where(c=>c.Visible&&c.Type=="ParticleSystemComponent"&&c.Particle is not null))recorded[c.Particle!]=recorded.GetValueOrDefault(c.Particle!)+1;
  foreach(var container in NativeVfxScene.OwnerEffectContainers)if(vfx.ActorFor(container) is { } fx)
  {
   var uses=Math.Max(1,data.EquipmentIntervals.Count(e=>container.EndsWith(e.ClassName.Replace("Ability_","FXC_")+"_Active",StringComparison.Ordinal)));
   foreach(var h in fx.HudParticles.Where(h=>h.Camera&&h.Socket is null))recorded[h.Particle]=recorded.GetValueOrDefault(h.Particle)+uses;
   foreach(var k in new[]{"SmokePuffTemplate","SmokePuffTemplate_FOE"})if(fx.Templates.TryGetValue(k,out var s))recorded[s]=recorded.GetValueOrDefault(s)+uses;
  }
  var table=new Dictionary<string,(string Status,HashSet<string> Systems,int Emitters,int Instances)>(StringComparer.Ordinal);var kinds=new Dictionary<string,int>(StringComparer.Ordinal);var emitters=0;
  var notDrawn=new Dictionary<string,(int Emitters,int Instances,HashSet<string> Systems)>(StringComparer.Ordinal);
  var dynamicRows=new Dictionary<string,(int Emitters,int Instances)>(StringComparer.Ordinal);var unread=new Dictionary<string,int>(StringComparer.Ordinal);
  foreach(var (path,instances) in recorded)
  {
   if(vfx.System(path) is not { } system)continue;var receivers=system.Emitters.Any(e=>e.Modules.Any(m=>(NativeVfx.Text(m,"type")??"").StartsWith("ParticleModuleEventReceiver",StringComparison.Ordinal)));
   foreach(var e in system.Emitters)
   {
    emitters++;kinds[e.Kind]=kinds.GetValueOrDefault(e.Kind)+1;
    if(e.Kind=="unsupported")
    {
     var td=NativeVfx.Field(e.TypeData,"properties");var decal=td.ValueKind==JsonValueKind.Object&&td.TryGetProperty("bIsDecal",out var d)&&d.ValueKind==JsonValueKind.True;var tdType=NativeVfx.Text(e.TypeData,"type")??"";
     var reason=tdType=="ParticleModuleTypeDataMesh"?$"mesh {NativeVfx.Package(NativeVfx.Text(NativeVfx.Field(td,"Mesh"),"ObjectPath"))} not exported"+(decal?" (VALORANT bIsDecal particle decal: projected onto scene depth, not drawable as a mesh)":""):$"type data {tdType} not drawn";
     if(!notDrawn.TryGetValue(reason,out var row))row=(0,0,new HashSet<string>(StringComparer.Ordinal));row.Systems.Add(path);notDrawn[reason]=(row.Emitters+1,row.Instances+instances,row.Systems);
    }
    foreach(var type in e.Modules.Select(m=>NativeVfx.Text(m,"type")??"").Distinct())
    {
     var baseType=type.EndsWith("_Seeded",StringComparison.Ordinal)?type[..^7]:type;
     var status=NativeVfx.EvaluatedModules.Contains(baseType)?"evaluated":NativeVfx.MaterialFedModules.TryGetValue(baseType,out var fed)?"evaluated, material-fed: "+fed:NativeVfx.NoEffectModules.TryGetValue(baseType,out var why)?"no effect here: "+why:baseType=="ParticleModuleEventGenerator"?(receivers?"evaluated (spawn and death events)":"no effect here: no event receiver in the system"):"not translated";
     if(!table.TryGetValue(type,out var row))row=(status,new HashSet<string>(StringComparer.Ordinal),0,0);row.Systems.Add(path);table[type]=(status,row.Systems,row.Emitters+1,row.Instances+instances);
    }
    // dynamic parameters: which slots the translated material reads (a FlipBook phase) and which only the unexported graph reads
    if(e.Modules.LastOrDefault(m=>NativeVfx.ModuleType(m)=="ParticleModuleParameterDynamic") is {ValueKind:JsonValueKind.Object} dyn)
    {
     var book=e.Kind=="sprite"&&NativeVfx.Num(e.Required,"SubImages_Horizontal",1)*NativeVfx.Num(e.Required,"SubImages_Vertical",1)<=1?vfx.SurfaceFor(e.Material)?.Flipbook:null;var names=NativeVfx.Field(NativeVfx.Field(dyn,"properties"),"DynamicParams") is {ValueKind:JsonValueKind.Array} a?a.EnumerateArray().Select(x=>NativeVfx.Text(x,"ParamName")??"").ToArray():[];
     var key=book is null?"material graph only":book.GridFromParameters?"FlipBook phase (grid from Rows/Columns)":"FlipBook phase (grid inferred from the sheet)";var r2=dynamicRows.GetValueOrDefault(key);dynamicRows[key]=(r2.Emitters+1,r2.Instances+instances);
     for(var i=0;i<names.Length&&i<4;i++)if(book is null||i!=book.Slot){var n=names[i];if(n.Length>0&&!n.StartsWith("Param",StringComparison.Ordinal)&&n!="None")unread[n]=unread.GetValueOrDefault(n)+instances;}
    }
   }
  }
  var survey=table.OrderBy(x=>x.Value.Status=="evaluated").ThenByDescending(x=>x.Value.Instances).ThenBy(x=>x.Key,StringComparer.Ordinal).Select(x=>new{Module=x.Key,x.Value.Status,Systems=x.Value.Systems.Count,EmitterUses=x.Value.Emitters,RecordedInstanceUses=x.Value.Instances}).ToArray();
  var untranslated=survey.Where(x=>x.Status=="not translated").Select(x=>x.Module).ToArray();var undrawnRows=notDrawn.OrderByDescending(x=>x.Value.Instances).Select(x=>new{Reason=x.Key,x.Value.Emitters,RecordedInstanceUses=x.Value.Instances,Systems=x.Value.Systems.Count}).ToArray();
  var weighted=table.Values.Sum(x=>x.Instances);var evaluated=table.Values.Where(x=>x.Status=="evaluated").Sum(x=>x.Instances);
  var materialFed=table.Values.Where(x=>x.Status.StartsWith("evaluated, material-fed",StringComparison.Ordinal)).Sum(x=>x.Instances);
  var dynamicSurvey=new{Emitters=dynamicRows.ToDictionary(x=>x.Key,x=>new{x.Value.Emitters,RecordedInstanceUses=x.Value.Instances}),GraphOnlyParameters=unread.OrderByDescending(x=>x.Value).ThenBy(x=>x.Key,StringComparer.Ordinal).Select(x=>new{Parameter=x.Key,RecordedInstanceUses=x.Value}).ToArray()};
  results["Survey"]=new{RecordedSystems=recorded.Count,RecordedInstances=recorded.Values.Sum(),EnabledEmitters=emitters,EmitterKinds=kinds,ModuleUsesWeighted=weighted,EvaluatedUsesWeighted=evaluated,MaterialFedUsesWeighted=materialFed,Modules=survey,NotTranslated=untranslated,NotDrawn=undrawnRows,DynamicParameters=dynamicSurvey};
  require(recorded.Count>=30&&untranslated.Length==0&&notDrawn.Keys.All(k=>k.Contains("bIsDecal",StringComparison.Ordinal)),
   $"Coverage survey: every module of every enabled emitter in the {recorded.Count} recorded systems is evaluated or has no effect here (stated reason); the only emitters not drawn are VALORANT particle decals ({kinds.GetValueOrDefault("unsupported")} emitters, ParticleCube not exported)");
 }
}
