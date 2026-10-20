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
  const int seed=4242;var results=new Dictionary<string,object>();
  List<NativeVfx.Particle> At(NativeVfx.ParticleSystemData s,double age,bool? ally=null,Func<double,Matrix3D>? frame=null)=>vfx.Evaluate(s,age,seed,ally:ally,frame:frame);
  static bool Near(double a,double b,double tol)=>Math.Abs(a-b)<=tol;
  string Life(double v)=>Module("Lifetime","\"Lifetime\":"+Const(v));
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
  double U0(NativeVfx.Particle p)=>NativeVfxScene.Sprite(p,Matrix3D.Identity,new Point3D(0,0,0),new Point3D(-100,0,0),1)!.Value.Vertices[6];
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
  results["VelocityInheritParent"]=new{World=world.Velocity,Local=turned.Velocity,WithoutOwnerPath=noFrame.Velocity};
  require((world.Velocity-new Vector3D(100,0,0)).Length<1e-6&&Near(world.Position.X,50,1e-6)&&(turned.Velocity-new Vector3D(0,-100,0)).Length<1e-6&&noFrame.Velocity.Length<1e-9,
   "VelocityInheritParent: half of a 200 cm/s owner velocity at spawn (world space), turned into the emitter frame for a local-space emitter of a yawed owner");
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
  // (n) survey: every module type of every enabled emitter in the systems recorded actors and owner effects use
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
  foreach(var (path,instances) in recorded)
  {
   if(vfx.System(path) is not { } system)continue;var receivers=system.Emitters.Any(e=>e.Modules.Any(m=>(NativeVfx.Text(m,"type")??"").StartsWith("ParticleModuleEventReceiver",StringComparison.Ordinal)));
   foreach(var e in system.Emitters)
   {
    emitters++;kinds[e.Kind]=kinds.GetValueOrDefault(e.Kind)+1;
    foreach(var type in e.Modules.Select(m=>NativeVfx.Text(m,"type")??"").Distinct())
    {
     var baseType=type.EndsWith("_Seeded",StringComparison.Ordinal)?type[..^7]:type;
     var status=NativeVfx.EvaluatedModules.Contains(baseType)?"evaluated":baseType=="ParticleModuleParameterDynamic"?"material-level (dynamic parameters feed the unexported material graph)":baseType=="ParticleModuleEventGenerator"&&!receivers?"no effect (no event receiver in the system)":"not translated";
     if(!table.TryGetValue(type,out var row))row=(status,new HashSet<string>(StringComparer.Ordinal),0,0);row.Systems.Add(path);table[type]=(status,row.Systems,row.Emitters+1,row.Instances+instances);
    }
   }
  }
  var survey=table.OrderBy(x=>x.Value.Status=="evaluated").ThenByDescending(x=>x.Value.Systems.Count).ThenBy(x=>x.Key,StringComparer.Ordinal).Select(x=>new{Module=x.Key,x.Value.Status,Systems=x.Value.Systems.Count,EmitterUses=x.Value.Emitters,RecordedInstanceUses=x.Value.Instances}).ToArray();
  var untranslated=survey.Where(x=>x.Status=="not translated").Select(x=>x.Module).ToArray();
  results["Survey"]=new{RecordedSystems=recorded.Count,EnabledEmitters=emitters,EmitterKinds=kinds,Modules=survey,NotTranslated=untranslated};
  require(recorded.Count>=30&&kinds.GetValueOrDefault("unsupported")==0&&untranslated.All(x=>x is "ParticleModuleLocationBoneSocket" or "ParticleModulePreciseLifetime"),
   "Coverage survey: every enabled emitter of the recorded systems is a drawn kind (no Beam/AnimTrail/unsupported type data); only LocationBoneSocket (needs the animated skeleton) and VALORANT's PreciseLifetime remain untranslated");
  stats["Coverage"]=results;
 }
}
