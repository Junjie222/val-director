using System.Collections;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Numerics;
using System.Reflection;
using System.Runtime.Loader;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace ValorantMvm;

// CPU-only integration checks against an explicitly supplied candidate. No windows or GPU work.
static class NativeDeathVerification
{
 const BindingFlags Flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static|BindingFlags.Instance;
 static object? Get(object? value,string name)=>value?.GetType().GetProperty(name,Flags)?.GetValue(value)??value?.GetType().GetField(name,Flags)?.GetValue(value);
 static object? Call(object? value,Type type,string name,params object?[] arguments)
 {try{return type.GetMethods(Flags).Single(m=>m.Name==name&&m.GetParameters().Length==arguments.Length&&m.GetParameters().Zip(arguments).All(p=>p.Second is null||p.First.ParameterType.IsInstanceOfType(p.Second))).Invoke(value,arguments);}catch(TargetInvocationException e){throw e.InnerException!;}}
 internal static int Run(string app,string output)
 {
  app=Path.GetFullPath(app);output=Path.GetFullPath(output);Directory.CreateDirectory(output);
  AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY",app+Path.DirectorySeparatorChar);
  AssemblyLoadContext.Default.Resolving+=(context,name)=>File.Exists(Path.Combine(app,name.Name+".dll"))?context.LoadFromAssemblyPath(Path.Combine(app,name.Name+".dll")):null;
  var assemblyFile=Path.GetFullPath(Environment.GetEnvironmentVariable("MVM_DEATH_TEST_ASSEMBLY")??Path.Combine(app,"VALORANT-MVM-Dolly-Trial.dll"));var assembly=AssemblyLoadContext.Default.LoadFromAssemblyPath(assemblyFile);Type T(string name)=>assembly.GetType("ValorantMvm."+name)!;
  var checks=new List<object>();var failures=0;void Check(bool passed,string name,object? evidence=null){checks.Add(new{Passed=passed,Name=name,Evidence=evidence});if(!passed)failures++;Console.WriteLine((passed?"PASS ":"FAIL ")+name);}
  var packs=(IEnumerable)T("ReplayPacks").GetProperty("All",Flags)!.GetValue(null)!;
  if(Environment.GetEnvironmentVariable("MVM_DEATH_TEST_DATA_ROOT") is {Length:>0} deathRoot)
   foreach(var pack in packs.Cast<object>())
   {
    var sha=(string)Get(pack,"ReplaySha256")!;var name=sha.StartsWith("bd16ef19",StringComparison.Ordinal)?"haven":sha.StartsWith("c3c0d9b3",StringComparison.Ordinal)?"corrode":(bool)Get(pack,"BuiltIn")!?"pearl":null;var property=pack.GetType().GetProperty("Deaths",Flags);if(name is null||property is null)continue;var file=Path.Combine(deathRoot,name,"death-data.json");if(!File.Exists(file))file=Path.Combine(deathRoot,name+"-full","death-data.json");var layer=Activator.CreateInstance(T("PackLayer"),Flags,null,new object?[]{file,ProjectHash(file),default(JsonElement)},null)!;property.SetValue(pack,layer);
   }
  var haven=packs.Cast<object>().Single(p=>((string)Get(p,"ReplaySha256")!).StartsWith("bd16ef19",StringComparison.Ordinal));Call(null,T("ReplayPacks"),"Activate",haven);
  var source=PoseSource(assembly,app,haven);SubmissionFixture(source,assembly,app);
  foreach(var fixture in new[]{(Time:65220L,Victim:9,Clip:"TP_Core_Death_Head_Front_LG"),(Time:71787L,Victim:4,Clip:"TP_Core_Death_Head_Front_SM"),(Time:75101L,Victim:3,Clip:"TP_Core_Death_Belly_Front_SM")})
  {
   var state=Call(source,T("RecordedPlayers"),"AnimationAt",fixture.Victim,fixture.Time)!;
   Check((string)Get(state,"DeathClip")! ==fixture.Clip,"Exact recorded montage selects "+fixture.Clip,new{fixture.Time,Actual=Get(state,"DeathClip")});
   Check(((string?)Get(state,"DeathEvidence"))?.StartsWith("recorded native montage",StringComparison.Ordinal)==true,"Native selection exposes recorded evidence at "+fixture.Time);
   var hidden=Call(source,T("RecordedPlayers"),"AnimationAt",fixture.Victim,fixture.Time+100L)!;
   Check(Get(hidden,"HideEquippable") is true,"Native HideEquippable is active at recorded death +100 ms for "+fixture.Clip);
   var submissions=((IEnumerable)Call(source,T("RecordedPlayers"),"Sample",fixture.Time+100L,-1)!).Cast<object>().Single(p=>(int)Get(p,"Player")! ==fixture.Victim);var later=((IEnumerable)Call(source,T("RecordedPlayers"),"Sample",fixture.Time+2100L,-1)!).Cast<object>().Single(p=>(int)Get(p,"Player")! ==fixture.Victim);
   var laterGuns=(int)Get(later,"GunParts")!;Check((int)Get(submissions,"GunParts")! ==0&&Get(submissions,"IsDead") is true,laterGuns>0?"Actual supported carried-gun submission obeys native hide state for "+fixture.Clip:"Unsupported carried equippable stays absent during native death for "+fixture.Clip,new{HiddenGunParts=Get(submissions,"GunParts"),AfterNotifyGunParts=laterGuns,Weapon=Get(hidden,"Weapon")});
   if(fixture.Victim==4)Check(laterGuns>0,"The recorded Ghost fixture positively submits carried geometry after the native hide interval");
   var poses=new List<float[]>();for(var frame=0;frame<=48;frame++){var time=fixture.Time+(long)Math.Round(frame*1000/24d);poses.Add((float[])Call(source,T("RecordedPlayers"),"CorePoseForChecks",fixture.Victim,time,true,null)!);}
   Check(poses.All(p=>p.Length==1210&&p.All(float.IsFinite))&&poses.Zip(poses.Skip(1)).Any(p=>!p.First.SequenceEqual(p.Second)),"Every 24 fps native death pose is finite and articulated for "+fixture.Clip);
   var before=poses[12];_=Call(source,T("RecordedPlayers"),"CorePoseForChecks",fixture.Victim,fixture.Time+1800L,true,null);var again=(float[])Call(source,T("RecordedPlayers"),"CorePoseForChecks",fixture.Victim,fixture.Time+500L,true,null)!;
   Check(before.SequenceEqual(again),"Native death pose survives backward seek for "+fixture.Clip);
   var errors=CompareNativePose(source,T("RecordedPlayers"),app,fixture.Victim,fixture.Time,fixture.Clip,poses);
   Check(errors.ComparedFrames>30&&errors.PositionCm<.01&&errors.AngleDegrees<.1&&errors.Scale<.0001&&errors.RootCm<.01,"Every full-weight 24 fps pose matches the recorded montage's referenced sequence for "+fixture.Clip,new{errors.ComparedFrames,errors.PositionCm,errors.AngleDegrees,errors.Scale,errors.RootCm});
  }
  foreach(var flag in new[]{"MVM_NATIVE_VFX_OFF","MVM_ISO_ULT_NATIVE_OFF"})
  {var prior=Environment.GetEnvironmentVariable(flag);try{Environment.SetEnvironmentVariable(flag,"1");var state=Call(source,T("RecordedPlayers"),"AnimationAt",9,65220L)!;Check((string)Get(state,"DeathClip")! =="TP_Core_Death_Head_Front_LG","Native death montage selection remains independent of "+flag);}finally{Environment.SetEnvironmentVariable(flag,prior);}}
  var loader=assembly.GetType("ValorantMvm.NativeDeathData");Check(loader is not null,"Candidate contains pinned per-replay native death loader");
  if(loader is not null)
  {
   var match=Call(null,T("MatchData"),"LoadBundled")!;var data=Call(null,loader,"Load",haven,match)!;var exact=Call(data,loader,"AtDeath",9,65220L)!;
   Check((string)Get(exact,"MontageObjectPath")! =="/Game/Characters/_Core/Death/3P/Anims/TP_Core_Death_Head_Front_LG_Montage.TP_Core_Death_Head_Front_LG_Montage","Loader retains exact full native object path");
   var layer=Get(haven,"Deaths")!;var path=(string)Get(layer,"Path")!;var raw=File.ReadAllText(path);var memberwise=typeof(object).GetMethod("MemberwiseClone",Flags)!;
   object WithLayer(string file,string sha){var copy=memberwise.Invoke(haven,null)!;var next=Activator.CreateInstance(layer.GetType(),Flags,null,new object?[]{file,sha,default(JsonElement)},null)!;copy.GetType().GetProperty("Deaths",Flags)!.SetValue(copy,next);return copy;}
   bool Refused(object pack){try{_=Call(null,loader,"Load",pack,match);return false;}catch(InvalidDataException){return true;}}
   Check(Refused(WithLayer(path,new string('0',64))),"Changed native death pin is refused");
   var changed=JsonNode.Parse(raw)!;changed["source_replay_sha256"]=new string('0',64);var wrongReplay=Path.Combine(output,"wrong-replay.json");File.WriteAllText(wrongReplay,changed.ToJsonString());Check(Refused(WithLayer(wrongReplay,ProjectHash(wrongReplay))),"Hash-valid death metadata from another replay is refused");
   changed=JsonNode.Parse(raw)!;changed["records"]![1]=changed["records"]![0]!.DeepClone();var duplicate=Path.Combine(output,"duplicate-death.json");File.WriteAllText(duplicate,changed.ToJsonString());Check(Refused(WithLayer(duplicate,ProjectHash(duplicate))),"Ambiguous duplicate native death identities are refused");
   var missing=memberwise.Invoke(haven,null)!;missing.GetType().GetProperty("Deaths",Flags)!.SetValue(missing,null);var absent=Call(null,loader,"Load",missing,match)!;Check(Call(absent,loader,"AtDeath",9,65220L) is null,"Absent optional death layer yields honest missing evidence");
   changed=JsonNode.Parse(raw)!;const string wrongPath="/Game/Unknown/TP_Core_Death_Head_Front_LG_Montage.TP_Core_Death_Head_Front_LG_Montage";changed["records"]![0]!["montage_object_path"]=wrongPath;changed["records"]![0]!["exact_native_asset_match"]=false;var unresolvedFile=Path.Combine(output,"unresolved-native-identity.json");File.WriteAllText(unresolvedFile,changed.ToJsonString());var unresolvedData=Call(null,loader,"Load",WithLayer(unresolvedFile,ProjectHash(unresolvedFile)),match)!;var nativeField=T("RecordedPlayers").GetField("nativeDeaths",Flags)!;nativeField.SetValue(source,unresolvedData);var unknown=Call(source,T("RecordedPlayers"),"AnimationAt",9,65220L)!;
   Check(((string)Get(unknown,"DeathEvidence")!).StartsWith("inferred fallback:",StringComparison.Ordinal)&&((string)Get(unknown,"DeathEvidence")!).Contains(wrongPath,StringComparison.Ordinal),"An unbundled full object path never becomes a recorded match through its shared basename");nativeField.SetValue(source,data);
   // Release the large actual motion timeline before loading another replay; identity/cache checks do not need mesh/pose state.
   source=null!;match=null!;data=null!;GC.Collect();GC.WaitForPendingFinalizers();var active=T("ReplayPacks").GetField("active",Flags)!;var pearl=packs.Cast<object>().Single(p=>(bool)Get(p,"BuiltIn")!);active.SetValue(null,pearl);var pearlData=Call(null,loader,"LoadBundled")!;Check(Call(pearlData,loader,"AtDeath",9,65220L) is null,"Pearl never reuses Haven native death identity");active.SetValue(null,haven);var reloaded=Call(null,loader,"LoadBundled")!;Check((string)Get(Call(reloaded,loader,"AtDeath",9,65220L),"MontageObjectPath")! ==(string)Get(exact,"MontageObjectPath")!,"Native death cache rebinds after replay switch");
   using var library=JsonDocument.Parse(File.ReadAllText(Path.Combine(app,"source-players","clips-library.json")));var clips=library.RootElement.GetProperty("clips").EnumerateArray().ToArray();var native=library.RootElement.GetProperty("montages").EnumerateArray().Single(m=>m.GetProperty("name").GetString()=="TP_Core_Death_Head_Front_SM_Montage");var edited=JsonNode.Parse(native.GetRawText())!;edited["rateScale"]=.5;edited["lengthSeconds"]=1;var segment=edited["slots"]![0]!["segments"]![0]!;segment["startPos"]=.2;segment["animStartTime"]=.3;segment["animEndTime"]=1.1;segment["playRate"]=2;segment["loopingCount"]=2;edited["notifies"]=JsonSerializer.SerializeToNode(new[]{new{name="NotifyState_HideEquippable_C",timeSeconds=.1,durationSeconds=.2}});using var synthetic=JsonDocument.Parse(edited.ToJsonString());var montage=Call(null,T("NativeDeathMontage"),"Parse",synthetic.RootElement,clips)!;
   var sampled=Call(montage,T("NativeDeathMontage"),"At",.8d)!;Check(Math.Abs((double)Get(sampled,"SequenceSeconds")!-.7)<1e-6,"Native segment start, trim, play rate and montage rate determine sampled sequence time");
   Check(Get(Call(montage,T("NativeDeathMontage"),"At",.1d),"SegmentStarted") is false&&Get(Call(montage,T("NativeDeathMontage"),"At",.4d),"SegmentStarted") is true,"A delayed native segment does not replace the living anchor pose before its authored start");
   var notDelivered=Call(montage,T("NativeDeathMontage"),"At",-.001d)!;Check(Get(notDelivered,"SegmentStarted") is false&&Get(notDelivered,"HideEquippable") is false,"A future fatal RPC never activates its pose or zero-time notify before delivery");
   var repeated=Call(montage,T("NativeDeathMontage"),"At",1.6d)!;Check(Math.Abs((double)Get(repeated,"SequenceSeconds")!-.7)<1e-6,"Native segment loopingCount repeats only its authored trimmed range");
   var held=Call(montage,T("NativeDeathMontage"),"At",3d)!;Check(Math.Abs((double)Get(held,"SequenceSeconds")!-1.1)<1e-6&&Get(held,"HasNativeLoop") is true,"Corpse tail holds authored segment end while exposing native loop metadata");
   Check(Get(Call(montage,T("NativeDeathMontage"),"At",.199d),"HideEquippable") is false&&Get(Call(montage,T("NativeDeathMontage"),"At",.2d),"HideEquippable") is true&&Get(Call(montage,T("NativeDeathMontage"),"At",.601d),"HideEquippable") is false,"HideEquippable boundaries use absolute montage time independently of pose cache");
   var nativePreRoll=library.RootElement.GetProperty("montages").EnumerateArray().Single(m=>m.GetProperty("name").GetString()=="TP_Core_Death_BodyN_Small_Montage");var preRollAccepted=false;try{var preRoll=Call(null,T("NativeDeathMontage"),"Parse",nativePreRoll,clips)!;preRollAccepted=Get(Call(preRoll,T("NativeDeathMontage"),"At",0d),"HideEquippable") is true;}catch(InvalidDataException){}Check(preRollAccepted,"Authored negative-time BodyN_Small hide state without _C remains active at montage zero");
  }
  File.WriteAllText(Path.Combine(output,"verification.json"),JsonSerializer.Serialize(new{Passed=failures==0,Failed=failures,Checks=checks,CandidateSha256=ProjectHash(assemblyFile),ExcludedPreRollForOlderCandidateDiagnostic=Environment.GetEnvironmentVariable("MVM_DEATH_TEST_SKIP_PREROLL_DIAGNOSTIC")=="1",Scope="CPU actual candidate native selection/metadata, attachment submissions on tiny geometry, finite every-frame poses and post-blend reference sequence comparison; no native mesh appearance, physics or game-pixel fidelity claim."},new JsonSerializerOptions{WriteIndented=true}));return failures==0?0:1;
 }
 static string ProjectHash(string path){using var input=File.OpenRead(path);return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(input));}
 // Tiny untextured geometry isolates the production montage attachment branch. Independent recorded-drop state stays absent here.
 static void SubmissionFixture(object source,Assembly assembly,string app)
 {
  var type=source.GetType();void Set(string name,object value)=>type.GetField(name,Flags)!.SetValue(source,value);var rigType=type.GetNestedType("Rig",Flags)!;var rigs=(IDictionary)Activator.CreateInstance(type.GetField("rigs",Flags)!.FieldType)!;var coreNames=(string[])Get(source,"coreNames")!;var coreBind=(Array)Get(source,"coreBind")!;
  var players=((IEnumerable)Get(Get(source,"match"),"Players")!).Cast<object>();foreach(var code in players.Select(p=>(string)Get(p,"AgentCodename")!).Distinct())
  {
   var rig=Activator.CreateInstance(rigType,Flags,null,[],null)!;void R(string name,object value)=>rigType.GetField(name,Flags)!.SetValue(rig,value);var names=new[]{"Skeleton","Root","R_WeaponMaster","R_WeaponPoint"};var map=names.Select(n=>Array.IndexOf(coreNames,n)).ToArray();var bind=Array.CreateInstance(type.GetNestedType("Trs",Flags)!,4);for(var i=0;i<4;i++)bind.SetValue(coreBind.GetValue(map[i]),i);
   R("Code",code);R("Names",names);R("Parents",new[]{-1,0,1,1});R("Core",map);R("Bind",bind);R("Joints",Array.Empty<int>());R("InverseBind",Array.Empty<Matrix4x4>());R("Modes",Enumerable.Repeat("Animation",4).ToArray());R("Face",new bool[4]);R("Primitives",Array.CreateInstance(type.GetNestedType("Primitive",Flags)!,0));rigs.Add(code,rig);
  }
  Set("rigs",rigs);foreach(var name in new[]{"boneGlobals","boneGlobalOrder"})Set(name,Activator.CreateInstance(type.GetField(name,Flags)!.FieldType)!);
  var partType=type.GetNestedType("Part",Flags)!;var vertices=new float[36];vertices[12]=1;vertices[25]=1;var part=Activator.CreateInstance(partType,Flags,null,new object?[]{vertices,new[]{0,1,2},new System.Windows.Media.Media3D.DiffuseMaterial(System.Windows.Media.Brushes.White),false,false,false},null)!;var parts=Array.CreateInstance(partType,1);parts.SetValue(part,0);var weapons=(IDictionary)Activator.CreateInstance(type.GetField("weapons",Flags)!.FieldType)!;foreach(var file in Directory.EnumerateFiles(Path.Combine(app,"source-players","weapons"),"*.glb"))weapons.Add(Path.GetFileNameWithoutExtension(file),parts);Set("weapons",weapons);
 }
 static (double PositionCm,double AngleDegrees,double Scale,double RootCm,int ComparedFrames) CompareNativePose(object source,Type type,string app,int victim,long time,string expectedClip,IReadOnlyList<float[]> poses)
 {
  using var doc=JsonDocument.Parse(File.ReadAllText(Path.Combine(app,"source-players","clips-library.json")));var clip=doc.RootElement.GetProperty("clips").EnumerateArray().Single(c=>c.GetProperty("name").GetString()==expectedClip);var offset=clip.GetProperty("byteOffset").GetInt64();var frames=clip.GetProperty("frameCount").GetInt32();var rate=clip.GetProperty("keyRateHz").GetSingle();var keyed=clip.GetProperty("keyedBones").GetString()!;
  using var mapped=MemoryMappedFile.CreateFromFile(Path.Combine(app,"source-players","clips-library.bin"),FileMode.Open,null,0,MemoryMappedFileAccess.Read);using var data=mapped.CreateViewAccessor(0,0,MemoryMappedFileAccess.Read);
  float Read(int frame,int bone,int channel)=>data.ReadSingle(offset+(frame*121L+bone)*40+channel*4);
  (Quaternion Q,Vector3 T,Vector3 S) Sample(int bone,float seconds){var at=Math.Clamp(seconds*rate,0,frames-1);var a=(int)at;var b=Math.Min(a+1,frames-1);var alpha=at-a;Quaternion Q(int f)=>Quaternion.Normalize(new(Read(f,bone,0),Read(f,bone,2),Read(f,bone,1),-Read(f,bone,3)));Vector3 V(int f,int c)=>new(Read(f,bone,c),Read(f,bone,c+2),Read(f,bone,c+1));return(Quaternion.Normalize(Quaternion.Slerp(Q(a),Q(b),alpha)),Vector3.Lerp(V(a,4),V(b,4),alpha)*.01f,Vector3.Lerp(V(a,7),V(b,7),alpha));}
  var position=0d;var angle=0d;var scale=0d;var root=0d;var compared=0;
  for(var frame=0;frame<poses.Count;frame++)
  {
   var age=(long)Math.Round(frame*1000/24d);var state=Call(source,type,"AnimationAt",victim,time+age)!;var weight=Get(state,"DeathBlendWeight") is double nativeWeight?nativeWeight:age>=110?1:0;if(weight<.999999)continue;compared++;var actual=poses[frame];for(var bone=0;bone<121;bone++)if(keyed[bone]=='1')
   {
    var expected=Sample(bone,age/1000f);var k=bone*10;var q=Quaternion.Normalize(new(actual[k],actual[k+1],actual[k+2],actual[k+3]));angle=Math.Max(angle,2*Math.Acos(Math.Min(1,Math.Abs(Quaternion.Dot(q,expected.Q))))*180/Math.PI);if(bone>1)position=Math.Max(position,Vector3.Distance(new(actual[k+4],actual[k+5],actual[k+6]),expected.T)*100);scale=Math.Max(scale,Vector3.Distance(new(actual[k+7],actual[k+8],actual[k+9]),expected.S));
   }
   var travelled=(Vector3)Call(source,type,"DeathRootMotion",state)!;root=Math.Max(root,Vector3.Distance(travelled,Sample(0,age/1000f).T-Sample(0,0).T)*100);
  }
  return(position,angle,scale,root,compared);
 }
 // Hydrate the actual candidate's pose sampler with its real pinned inputs. Rig meshes/textures are not used by these CPU checks.
 static object PoseSource(Assembly assembly,string app,object pack)
 {
  Type T(string name)=>assembly.GetType("ValorantMvm."+name)!;var type=T("RecordedPlayers");var source=RuntimeHelpers.GetUninitializedObject(type);void Set(string name,object? value)=>type.GetField(name,Flags)!.SetValue(source,value);
  var match=Call(null,T("MatchData"),"LoadBundled")!;Set("match",match);Set("motion",Activator.CreateInstance(T("BodyMotion"),Flags,null,new[]{match},null));Set("shots",Call(null,T("ShotEvents"),"LoadBundled"));
  var kills=((IEnumerable)Get(match,"Kills")!).Cast<object>().ToArray();var killType=T("MatchKill");var deaths=Array.CreateInstance(killType.MakeArrayType(),10);for(var player=0;player<10;player++){var selected=kills.Where(k=>(int)Get(k,"Victim")! ==player).ToArray();var row=Array.CreateInstance(killType,selected.Length);for(var i=0;i<selected.Length;i++)row.SetValue(selected[i],i);deaths.SetValue(row,player);}Set("deaths",deaths);
  using(var manifest=JsonDocument.Parse(File.ReadAllText(Path.Combine(app,"source-players","players-manifest.json"))))foreach(var key in new[]{"clips_json","clips_bin"}){var pinned=manifest.RootElement.GetProperty(key);var file=Path.Combine(app,"source-players",pinned.GetProperty("file").GetString()!);if(!ProjectHash(file).Equals(pinned.GetProperty("sha256").GetString(),StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Pose test refuses changed native source "+key);}
  using var document=JsonDocument.Parse(File.ReadAllText(Path.Combine(app,"source-players","clips-library.json")));var library=document.RootElement;var bones=library.GetProperty("skeleton").GetProperty("bones").EnumerateArray().ToArray();var names=bones.Select(b=>b.GetProperty("name").GetString()!).ToArray();var parents=bones.Select(b=>b.GetProperty("parent").GetInt32()).ToArray();Set("coreNames",names);Set("coreParents",parents);var upper=new bool[names.Length];for(var i=0;i<upper.Length;i++)for(var j=i;j>=0;j=parents[j])if(names[j] is "Spine1" or "MasterWeaponAim"){upper[i]=true;break;}Set("upperBones",upper);
  var bind=Array.CreateInstance(type.GetNestedType("Trs",Flags)!,bones.Length);for(var i=0;i<bones.Length;i++)bind.SetValue(Call(null,type,"UeTrs",bones[i]),i);Set("coreBind",bind);
  var bytes=File.ReadAllBytes(Path.Combine(app,"source-players","clips-library.bin"));var floats=new float[bytes.Length/4];Buffer.BlockCopy(bytes,0,floats,0,bytes.Length);Set("clipData",floats);bytes=[];
  var jsonClips=library.GetProperty("clips").EnumerateArray().ToArray();var clips=(IDictionary)Activator.CreateInstance(type.GetField("clips",Flags)!.FieldType)!;var clipType=type.GetNestedType("Clip",Flags)!;var index=Array.CreateInstance(clipType,jsonClips.Length);
  for(var i=0;i<jsonClips.Length;i++)
  {
   var c=jsonClips[i];var unsafeBones=c.GetProperty("additiveUnreliableBones").GetString()??new string('0',names.Length);var degenerate=c.GetProperty("degenerateBones").GetString()??new string('0',names.Length);unsafeBones=new string(unsafeBones.Select((x,j)=>x=='1'||degenerate[j]=='1'?'1':'0').ToArray());var reference=c.GetProperty("refPoseClipIndex");var clip=Activator.CreateInstance(clipType,Flags,null,new object?[]{c.GetProperty("name").GetString()!,c.GetProperty("byteOffset").GetInt32()/4,c.GetProperty("frameCount").GetInt32(),c.GetProperty("sequenceLengthSeconds").GetSingle(),c.GetProperty("keyRateHz").GetSingle(),c.GetProperty("keyedBones").GetString()!,c.GetProperty("isAdditive").GetBoolean(),c.GetProperty("additiveAnimType").GetString()!,reference.ValueKind==JsonValueKind.Number?reference.GetInt32():-1,c.GetProperty("refFrameIndex").GetInt32(),unsafeBones},null)!;clips.Add(c.GetProperty("name").GetString()!,clip);index.SetValue(clip,i);
  }
  Set("clips",clips);Set("clipIndex",index);foreach(var name in new[]{"defaultScaleFaults","aimClips"})Set(name,Activator.CreateInstance(type.GetField(name,Flags)!.FieldType));Call(source,type,"IdentifyDefaultScaleFaults");
  if(type.GetField("nativeDeaths",Flags) is { } native)native.SetValue(source,Call(null,T("NativeDeathData"),"Load",pack,match));
  if(type.GetField("deathMontages",Flags) is { } montages)
  {
   if(Environment.GetEnvironmentVariable("MVM_DEATH_TEST_SKIP_PREROLL_DIAGNOSTIC")=="1"){var subset=JsonNode.Parse(library.GetRawText())!;subset["montages"]=new JsonArray(library.GetProperty("montages").EnumerateArray().Where(m=>m.GetProperty("name").GetString()!="TP_Core_Death_BodyN_Small_Montage").Select(m=>JsonNode.Parse(m.GetRawText())).ToArray());using var diagnostic=JsonDocument.Parse(subset.ToJsonString());montages.SetValue(source,Call(null,T("NativeDeathMontage"),"ReadLibrary",diagnostic.RootElement));}
   else montages.SetValue(source,Call(null,T("NativeDeathMontage"),"ReadLibrary",library));
  }
  return source;
 }
}
