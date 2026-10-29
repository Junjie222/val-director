using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Media.Media3D;
namespace ValorantMvm;
// --verify-native-isolation <baseline-bundle-dir> <new-dir> [<previous-build-exe>] (CPU, no GPU): evidence that the per-agent look audit
// leaves every other agent's native VFX as the previous build drew them. A child process of this exe (--native-isolation-signatures)
// evaluates the baseline - the previous bundle (MVM_NATIVE_VFX_DIR=<baseline>, g6) with MVM_AUDIT_OFF=1 - and this process the shipped
// bundle with the audit on; separate processes, so no static cache is shared. Both write the same frames: per non-audited part (source
// outside the audit scope) a signature of its vertices, indices, emission, alpha, flags, source, depth and full surface translation (key,
// pixels, parameters, screen-buff inputs), and per material a non-audited actor can reach its translation outside the audit context.
// Frames: every non-audited recorded world actor 100 ms after its spawn, at mid-life, 100 ms before its end and 1.5 s into its tail, from a
// camera 4 m away, for the recording player and one POV viewer of each team; every recorded Reyna Dismiss (world for her and an enemy, her
// POV); Iso's ultimate (arena camera, caster and victim POV and first-person hands on a fixed bone). With a previous build's exe (its own
// bundled g6), its --dump-native-vfx and this build's are compared at fixed times per non-audited source (part counts and bounds, HUD,
// Iso arena signature and POV sources, non-audited actor component data). Writes isolation.json (Passed, mismatches, coverage).
static class NativeVfxIsolation
{
 internal const string ChildFlag="--native-isolation-signatures";
 static readonly long[] DumpTimes=[50818,58000,90000,116000,168300,237500,243800,244500,522500,535000,645000,909500];
 static string Hex(byte[] b)=>Convert.ToHexString(SHA256.HashData(b));
 static string Text(object? o)=>JsonSerializer.Serialize(o);
 static string N(double d)=>d.ToString("R",System.Globalization.CultureInfo.InvariantCulture);
 // The full translation of a surface: what the renderer uploads (pixels, by material|key) and every parameter it reads.
 internal static string SurfaceSignature(NativeVfx vfx,NativeVfx.Surface? s)=>s is null?"null":Hex(Encoding.UTF8.GetBytes(string.Join("|",s.Key,s.Material,s.Blend,s.Shading,s.Width,s.Height,Hex(s.Bgra),N(s.Emissive),N(s.Opacity),N(s.Tint.X),N(s.Tint.Y),N(s.Tint.Z),s.LuminanceAlpha,s.TextureParameter,s.VertexColor,s.VertexAlpha,s.Fades,s.FlipColumns,s.FlipRows,s.TintVector,N(s.RimPower),N(s.RimMultiply),N(s.NearOffset),N(s.NearFade),Text(ScreenBuff(vfx,s.Material)))));
 // the screen-buff inputs with their texture files by content name (the bundle folder differs between bundles)
 static NativeVfx.ScreenBuffParameters? ScreenBuff(NativeVfx vfx,string material)=>vfx.ScreenBuff(material) is { } b?b with{TextureA=Path.GetFileName(b.TextureA),Flow=b.Flow is null?null:Path.GetFileName(b.Flow),ColorGradient=b.ColorGradient is null?null:Path.GetFileName(b.ColorGradient),AlphaGradient=b.AlphaGradient is null?null:Path.GetFileName(b.AlphaGradient)}:null;
 // A material's translation outside the audit context: SurfaceFor (meshes) and SpriteSurfaceFor (sprites, ribbons).
 internal static string MaterialSignature(NativeVfx vfx,string material)=>SurfaceSignature(vfx,vfx.SurfaceFor(material))+"/"+SurfaceSignature(vfx,vfx.SpriteSurfaceFor(material));
 // A part's signature in three pieces, so a mismatch says what differs: geometry (vertices incl. UVs and colour slots, indices), shading
 // (emission, alpha, flags, source, depth) and the surface translation.
 sealed record PartSig(string Geometry,string Shade,string Surface,string SurfaceKey,string ShadeInvariant){internal string All=>Geometry+Shade+Surface;}
 static PartSig PartSignature(NativeVfx vfx,NativeVfxScene.Part p,Dictionary<NativeVfx.Surface,string> surfaces)
 {
  if(!surfaces.TryGetValue(p.Surface,out var s))surfaces[p.Surface]=s=SurfaceSignature(vfx,p.Surface);
  var bytes=new byte[p.Vertices.Length*4+p.Indices.Length*4];Buffer.BlockCopy(p.Vertices,0,bytes,0,p.Vertices.Length*4);Buffer.BlockCopy(p.Indices,0,bytes,p.Vertices.Length*4,p.Indices.Length*4);
  return new(Hex(bytes),Hex(Encoding.UTF8.GetBytes(string.Join("|",N(p.Emission.X),N(p.Emission.Y),N(p.Emission.Z),N(p.Alpha),p.Additive,p.Lit,p.Kind,p.Source,N(p.Depth),p.VertexColor))),s,p.Surface.Key,Hex(Encoding.UTF8.GetBytes(string.Join("|",N(p.Emission.X),N(p.Emission.Y),N(p.Emission.Z),N(p.Alpha),p.Additive,p.Lit,p.Kind,p.Source,p.VertexColor))));
 }
 static bool Other(NativeVfxScene.Part p)=>!NativeVfxScene.AuditClass(p.Source.Split(' ')[0]);
 sealed record Sample(string Name,string Group,ReplayFrame Frame,bool World,bool Pov,bool Hands);
 static string AgentOf(string path){var i=path.IndexOf("/Characters/",StringComparison.Ordinal);if(i<0)return "";var rest=path[(i+12)..];var j=rest.IndexOf('/');return j<0?rest:rest[..j];}
 // The frames both processes evaluate (from the recorded data only; Iso's ult window from the bundle's recorded effects).
 static List<Sample> Samples(NativeVfx vfx,AbilityData data,MatchData match)
 {
  var list=new List<Sample>();var teamA=match.Players[0].Team;var viewers=new[]{-1,match.Players.First(p=>p.Team==teamA).CharacterGuid,match.Players.First(p=>p.Team!=teamA).CharacterGuid};
  ReplayFrame Frame(long t,Point3D at,int guid,int k){var az=(k*137%360)*Math.PI/180;var eye=new Point3D(at.X+Math.Cos(az)*400,at.Y+Math.Sin(az)*400,at.Z+250);return new ReplayFrame(t,ReynaKitVerification.LookAt(eye,new Point3D(at.X,at.Y,at.Z+40),80),0,0,false,false,"isolation"){Pov=guid>0?PovKind.CameraAndWeapon:PovKind.None,PovCharacterGuid=guid};}
  foreach(var o in data.WorldObjects.Where(o=>o.Kind is "world_object" or "projectile" or "ability_pawn"&&!NativeVfxScene.AuditClass(o.ClassPath)).OrderBy(o=>o.StartMs).ThenBy(o=>o.ActorGuid))
   foreach(var (label,t) in new[]{("spawn",o.StartMs+100),("mid",(o.StartMs+o.EndMsExclusive)/2),("end",Math.Max(o.StartMs,o.EndMsExclusive-100)),("tail",o.EndMsExclusive+1500)})
    for(var v=0;v<viewers.Length;v++)list.Add(new($"{o.ClassPath.Split('/')[^1]} #{o.ActorGuid} {label} {t} v{v}",AgentOf(o.ClassPath),Frame(t,o.LocationCm,viewers[v],o.ActorGuid),true,false,false));
  // Reyna's Dismiss: the third-person smoke puff (her own and an enemy view) and her camera-attached screen particles
  foreach(var e in data.EquipmentIntervals.Where(e=>e.ClassName=="Ability_Vampire_E_Escape"&&e.Player>=0&&e.Player<match.Players.Count).OrderBy(e=>e.StartMs))
  {
   var enemy=match.Players.First(p=>p.Team!=match.Players[e.Player].Team).CharacterGuid;var root=match.Sample(e.Player,e.StartMs) is {Alive:true} s?s.NativeRootCm:new Point3D();
   foreach(var (label,t) in new[]{("start",e.StartMs+200),("mid",(e.StartMs+e.EndMsExclusive)/2),("tail",e.EndMsExclusive+500)})
   {list.Add(new($"Reyna Dismiss p{e.Player} {label} {t} own",AgentOf("/Characters/Vampire/"),Frame(t,root,e.CharacterGuid,e.ActorGuid),true,true,false));list.Add(new($"Reyna Dismiss p{e.Player} {label} {t} enemy",AgentOf("/Characters/Vampire/"),Frame(t,root,enemy,e.ActorGuid),true,false,false));}
  }
  // Iso's ultimate: a camera inside the recorded arena (as --dump-native-vfx places it), the caster's and the victim's POV and hands
  if(NativeVfxScene.IsoUlt(vfx,data,match) is { } ult&&data.WorldObjects.FirstOrDefault(o=>o.ActorGuid==ult.ArenaGuid) is { } arena)
   foreach(var (label,t) in new[]{("before",ult.ArrivalMs-500),("arrival",ult.ArrivalMs+500),("mid",(ult.ArrivalMs+ult.DepartureMs)/2),("departure",ult.DepartureMs+200),("after",ult.DepartureMs+2000)})
   {
    var camera=new CameraPose(arena.LocationCm.X+600,arena.LocationCm.Y+600,arena.LocationCm.Z+400,225,-15,0,90);
    list.Add(new($"Iso ult arena {label} {t}","Sequoia",new ReplayFrame(t,camera,0,0,false,false,"isolation"){Pov=PovKind.None},true,false,false));
    foreach(var p in new[]{ult.Caster,ult.Victim}.Where(p=>p>=0))list.Add(new($"Iso ult p{p} {label} {t}","Sequoia",new ReplayFrame(t,camera,0,0,false,false,"isolation"){Pov=PovKind.CameraAndWeapon,PovCharacterGuid=match.Players[p].CharacterGuid},true,true,true));
   }
  return list;
 }
 // Child (and parent) side: the signatures of every sample and of every material a non-audited actor can reach.
 internal static void WriteSignatures(string file)
 {
  if(File.Exists(file))throw new IOException("Isolation signatures must be new.");var vfx=NativeVfx.LoadBundled();var data=AbilityData.LoadBundled();var match=MatchData.LoadBundled();var surfaces=new Dictionary<NativeVfx.Surface,string>(ReferenceEqualityComparer.Instance);
  var bone=Matrix3D.Identity;var samples=new List<object>();
  foreach(var s in Samples(vfx,data,match))
  {
   var parts=new List<NativeVfxScene.Part>();if(s.World)parts.AddRange(NativeVfxScene.World(s.Frame).Where(Other));if(s.Pov)parts.AddRange(NativeVfxScene.Pov(s.Frame));if(s.Hands)parts.AddRange(NativeVfxScene.PovHands(s.Frame,_=>bone));
   var signatures=parts.Select(p=>(p.Source,Sig:PartSignature(vfx,p,surfaces))).ToList();string Join(IEnumerable<string> x)=>Hex(Encoding.UTF8.GetBytes(string.Join("\n",x)));
   samples.Add(new{s.Name,s.Group,Parts=parts.Count,Hash=Join(signatures.Select(x=>x.Sig.All)),Sources=signatures.GroupBy(x=>x.Source).ToDictionary(g=>g.Key,g=>new{Count=g.Count(),Geometry=Join(g.Select(x=>x.Sig.Geometry)),Shade=Join(g.Select(x=>x.Sig.Shade)),ShadeInvariant=Join(g.Select(x=>x.Sig.ShadeInvariant)),Surface=Join(g.Select(x=>x.Sig.Surface)),Keys=g.Select(x=>x.Sig.SurfaceKey).Distinct().ToArray()})});
  }
  var other=vfx.MaterialReach().Other.OrderBy(m=>m,StringComparer.Ordinal).ToList();
  File.WriteAllText(file,JsonSerializer.Serialize(new{Bundle=File.Exists(Path.Combine(NativeVfx.DataDirectory,"BUNDLE-SOURCE.txt"))?File.ReadAllText(Path.Combine(NativeVfx.DataDirectory,"BUNDLE-SOURCE.txt")).Trim():Path.GetFileName(Path.GetFullPath(NativeVfx.DataDirectory).TrimEnd('\\','/')),NativeVfx.AuditOff,BuildSha256=ProjectSession.Hash(typeof(NativeVfxIsolation).Assembly.Location),Samples=samples,Materials=other.ToDictionary(m=>m,m=>MaterialSignature(vfx,m))},new JsonSerializerOptions{WriteIndented=true}));
 }
 static async Task<int> Run(string exe,IEnumerable<string> args,IReadOnlyDictionary<string,string?> env,TimeSpan limit)
 {
  var info=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Path.GetDirectoryName(exe)!};foreach(var a in args)info.ArgumentList.Add(a);foreach(var (k,v) in env)info.Environment[k]=v;
  using var process=Process.Start(info)??throw new IOException("Could not start "+exe);using var timeout=new CancellationTokenSource(limit);
  try{await process.WaitForExitAsync(timeout.Token);}catch(OperationCanceledException){process.Kill(true);throw new TimeoutException(exe+" timed out.");}return process.ExitCode;
 }
 public static async Task RunAsync(string baseline,string root,string? previousExe)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Isolation output must be new.");
  if(!File.Exists(Path.Combine(baseline,"native-vfx.json")))throw new FileNotFoundException("Baseline bundle not found.",baseline);
  if(NativeVfx.AuditOff||!NativeVfx.Available)throw new InvalidOperationException("Run with the shipped bundle and the audit on.");
  Directory.CreateDirectory(root);var checks=new List<string>();var stats=new Dictionary<string,object>();var passed=false;string? failure=null;void Require(bool ok,string label){if(!ok)throw new InvalidOperationException("Failed: "+label);checks.Add(label);}
  try
  {
   var exe=Environment.ProcessPath??throw new InvalidOperationException("No process path.");var baseFile=Path.Combine(root,"baseline-signatures.json");var currentFile=Path.Combine(root,"current-signatures.json");
   var watch=Stopwatch.StartNew();var code=await Run(exe,[ChildFlag,baseFile],new Dictionary<string,string?>{["MVM_NATIVE_VFX_DIR"]=Path.GetFullPath(baseline),["MVM_AUDIT_OFF"]="1",["MVM_NATIVE_VFX_OFF"]=null},TimeSpan.FromMinutes(40));
   Require(code==0&&File.Exists(baseFile),$"The baseline process (bundle {Path.GetFileName(Path.GetFullPath(baseline).TrimEnd('\\','/'))}, MVM_AUDIT_OFF=1) wrote its signatures");stats["BaselineSeconds"]=watch.Elapsed.TotalSeconds;
   watch.Restart();WriteSignatures(currentFile);stats["CurrentSeconds"]=watch.Elapsed.TotalSeconds;
   using var b=JsonDocument.Parse(File.ReadAllBytes(baseFile));using var c=JsonDocument.Parse(File.ReadAllBytes(currentFile));
   Require(b.RootElement.GetProperty("AuditOff").GetBoolean()&&!c.RootElement.GetProperty("AuditOff").GetBoolean()&&b.RootElement.GetProperty("BuildSha256").GetString()==c.RootElement.GetProperty("BuildSha256").GetString(),"Same build: the baseline with the audit off, the current process with it on");
   stats["Bundles"]=new{Baseline=b.RootElement.GetProperty("Bundle").GetString(),Current=c.RootElement.GetProperty("Bundle").GetString()};
   var bs=b.RootElement.GetProperty("Samples").EnumerateArray().ToList();var cs=c.RootElement.GetProperty("Samples").EnumerateArray().ToList();
   Require(bs.Select(x=>x.GetProperty("Name").GetString()).SequenceEqual(cs.Select(x=>x.GetProperty("Name").GetString())),$"Both processes evaluate the same {cs.Count} frames");
   var profile=NativeVfxIsolationProfile.Matches(baseline);var compatible=new List<object>();var addedSources=new SortedSet<string>(StringComparer.Ordinal);
   stats["CompatibilityProfile"]=profile?new{NativeVfxIsolationProfile.Name,NativeVfxIsolationProfile.BaselineSha,NativeVfxIsolationProfile.CurrentSha,NativeVfxIsolationProfile.AddedRoots,Note="Only added smoke/Reyna sources and the four equipment Dismiss orb socket transforms; no removed or changed shared-material exemptions"}:null!;
   var mismatches=new List<object>();var coverage=new Dictionary<string,(int Frames,int Parts)>(StringComparer.Ordinal);
   for(var i=0;i<cs.Count;i++)
   {
    // coverage by the agent whose actor drew each part (a frame sampled for one actor also holds every other live actor's parts)
    var x=bs[i];var y=cs[i];foreach(var g in y.GetProperty("Sources").EnumerateObject().GroupBy(o=>AgentOf(o.Name))){var n=g.Sum(o=>o.Value.GetProperty("Count").GetInt32());var (f,p)=coverage.GetValueOrDefault(g.Key);coverage[g.Key]=(f+1,p+n);}
    if(x.GetProperty("Hash").GetString()==y.GetProperty("Hash").GetString())continue;
    var xs=x.GetProperty("Sources").EnumerateObject().ToDictionary(o=>o.Name,o=>o.Value.GetRawText());var ys=y.GetProperty("Sources").EnumerateObject().ToDictionary(o=>o.Name,o=>o.Value.GetRawText());
    string What(string k){if(!xs.ContainsKey(k))return "only current";if(!ys.ContainsKey(k))return "only baseline";using var u=JsonDocument.Parse(xs[k]);using var v=JsonDocument.Parse(ys[k]);return string.Join(",",new[]{"Count","Geometry","Shade","ShadeInvariant","Surface","Keys"}.Where(f=>u.RootElement.GetProperty(f).GetRawText()!=v.RootElement.GetProperty(f).GetRawText()));}
    var different=xs.Keys.Union(ys.Keys).Where(k=>xs.GetValueOrDefault(k)!=ys.GetValueOrDefault(k)).ToList();
    var unexpected=new List<string>();foreach(var key in different)
    {
     var allowed=profile&&!xs.ContainsKey(key)&&ys.ContainsKey(key)&&NativeVfxIsolationProfile.Added(key);
     if(profile&&xs.TryGetValue(key,out var oldText)&&ys.TryGetValue(key,out var newText)){using var old=JsonDocument.Parse(oldText);using var now=JsonDocument.Parse(newText);allowed=NativeVfxIsolationProfile.SocketOnly(key,old.RootElement,now.RootElement);}
     if(allowed){compatible.Add(new{Frame=y.GetProperty("Name").GetString(),Source=key,Differs=What(key)});if(!xs.ContainsKey(key))addedSources.Add(key);}else unexpected.Add(key);
    }
    if(unexpected.Count>0)mismatches.Add(new{Frame=y.GetProperty("Name").GetString(),Differing=unexpected.Select(k=>new{Source=k,Differs=What(k)}).ToArray()});
   }
   stats["Frames"]=cs.Count;stats["Coverage"]=coverage.OrderBy(k=>k.Key,StringComparer.Ordinal).ToDictionary(k=>k.Key,k=>new{FramesWithParts=k.Value.Frames,k.Value.Parts});stats["FrameMismatches"]=mismatches;stats["IntendedIntegrationDifferences"]=compatible;
   Require(mismatches.Count==0,$"Every non-audited source outside the pinned integration profile in all {cs.Count} frames is byte-identical to the baseline ({coverage.Values.Sum(v=>v.Parts)} parts compared)");
   if(profile)Require(compatible.Count>0,"Pinned Studio2 compatibility profile records intended smoke/Reyna additions and equipment socket movement; unaffected sources remain exact");
   if(profile){var addedHash=Hex(Encoding.UTF8.GetBytes(string.Join("\n",addedSources))).ToLowerInvariant();stats["IntegratedAddedSources"]=new{Count=addedSources.Count,Sha256=addedHash,Sources=addedSources};Require(addedSources.Count==185&&addedHash=="8c4aaf6014d4ad3d441b17e2992744fec4f0d8619aaa367da871af3e15445503","The pinned compatibility frame corpus contains exactly its 185 intended new smoke/Reyna emitter source paths");}
   // Unchanged agents retain exact comparisons; smoke and Reyna additions are enumerated above only for the pinned integration pair.
   foreach(var agent in new[]{"Hunter","Sequoia","Vampire"}){var cov=coverage.GetValueOrDefault(agent);Require(cov.Parts>0,$"{agent}: its drawn non-audited parts were compared ({cov.Frames} frames, {cov.Parts} parts)");}
   if(profile)foreach(var agent in new[]{"Iris","Smonk","Wushu"}){var cov=coverage.GetValueOrDefault(agent);Require(cov.Parts>0,$"{agent}: integrated smoke parts are present in the historical frame corpus ({cov.Frames} frames, {cov.Parts} parts)");}
   var bm=b.RootElement.GetProperty("Materials").EnumerateObject().ToDictionary(o=>o.Name,o=>o.Value.GetString(),StringComparer.Ordinal);var cm=c.RootElement.GetProperty("Materials").EnumerateObject().ToDictionary(o=>o.Name,o=>o.Value.GetString(),StringComparer.Ordinal);
   var shared=cm.Keys.Where(bm.ContainsKey).ToList();var differ=shared.Where(m=>bm[m]!=cm[m]).ToList();
   stats["Materials"]=new{Compared=shared.Count,Differing=differ,OnlyCurrent=cm.Keys.Where(m=>!bm.ContainsKey(m)).ToArray(),OnlyBaseline=bm.Keys.Where(m=>!cm.ContainsKey(m)).ToArray()};
   Require(differ.Count==0&&shared.Count>0,$"Every material a non-audited actor can reach in both bundles translates byte-identically ({shared.Count} materials)");
   if(profile)Require(!bm.Keys.Except(cm.Keys).Any(),"The pinned integration bundle retains every baseline non-audited material");
   if(previousExe is not null)
   {
    Require(File.Exists(previousExe),"The previous build's exe exists");var previous=Path.Combine(root,"previous-dumps");var current=Path.Combine(root,"current-dumps");Directory.CreateDirectory(previous);Directory.CreateDirectory(current);
    stats["PreviousBuildSha256"]=ProjectSession.Hash(Path.ChangeExtension(previousExe,".dll"));var legacy=profile?new NativeVfxLegacyProfile(previousExe):null;var dumpMismatches=new List<object>();var sources=0;var hidden=new SortedSet<string>(StringComparer.Ordinal);
    foreach(var t in DumpTimes)
    {
     var pf=Path.Combine(previous,$"d{t}.json");var cf=Path.Combine(current,$"d{t}.json");
     var rc=await Run(previousExe,["--dump-native-vfx",pf,t.ToString(System.Globalization.CultureInfo.InvariantCulture)],new Dictionary<string,string?>{["MVM_NATIVE_VFX_DIR"]=null,["MVM_AUDIT_OFF"]=null,["MVM_NATIVE_VFX_OFF"]=null},TimeSpan.FromMinutes(10));
     Require(rc==0&&File.Exists(pf),$"Previous build dump at {t} ms");NativeVfxVerification.Dump(cf,t);
     using var pd=JsonDocument.Parse(File.ReadAllBytes(pf));using var cd=JsonDocument.Parse(File.ReadAllBytes(cf));
     if(legacy is not null)
     {
      var comparison=legacy.Compare(t,pd.RootElement,cd.RootElement);sources+=comparison.Sources;hidden.UnionWith(comparison.HiddenComponents);
      if(comparison.Mismatches.Length>0)dumpMismatches.Add(new{TimeMs=t,Unexpected=comparison.Mismatches});continue;
     }
     static bool Audited(string source)=>NativeVfxScene.AuditClass(source.Split(' ')[0]);
     Dictionary<string,string> Sources(JsonElement r)=>r.GetProperty("Sources").EnumerateArray().Where(s=>!Audited(s.GetProperty("Source").GetString()!)).ToDictionary(s=>s.GetProperty("Source").GetString()!,s=>string.Join("|",new[]{"Source","Count","Bounds"}.Select(k=>s.GetProperty(k).GetRawText())),StringComparer.Ordinal);
     // Iso: everything but the parts and notes of audited actors that the arena camera also sees (ArenaSignature/ArenaCameraParts cover
     // every part, so they are compared only when neither dump has an audited arena source)
     string Iso(JsonElement r)
     {
      var iso=r.GetProperty("Iso");if(iso.ValueKind!=JsonValueKind.Object)return iso.GetRawText();var audited=iso.GetProperty("ArenaSources").EnumerateArray().Any(x=>Audited(x.GetProperty("Source").GetString()!));
      return string.Join("\n",iso.EnumerateObject().Where(x=>x.Name is not("ArenaSignature" or "ArenaCameraParts")||!audited).Select(x=>x.Name+"="+(x.Name is "ArenaSources" or "ArenaNotes"?string.Join("|",x.Value.EnumerateArray().Where(v=>!Audited(v.ValueKind==JsonValueKind.String?v.GetString()!:v.GetProperty("Source").GetString()!)).Select(v=>v.GetRawText())):x.Value.GetRawText())))+(audited?"\n(audited arena parts)":"");
     }
     // non-audited actors' component data: a component whose bundle data differs must be one the scene does not draw (hidden)
     var hiddenData=new List<string>();var actorDiff=new List<string>();
     var pa=pd.RootElement.GetProperty("Actors").EnumerateArray().Where(a=>!NativeVfxScene.AuditClass(a.GetProperty("ClassPath").GetString()!)).ToDictionary(a=>a.GetProperty("ActorGuid").GetInt32());
     foreach(var a in cd.RootElement.GetProperty("Actors").EnumerateArray().Where(a=>!NativeVfxScene.AuditClass(a.GetProperty("ClassPath").GetString()!)))
     {
      var guid=a.GetProperty("ActorGuid").GetInt32();if(!pa.Remove(guid,out var pb)){actorDiff.Add($"#{guid} only current");continue;}if(a.GetRawText()==pb.GetRawText())continue;
      var ac=a.GetProperty("Components").EnumerateArray().ToList();var bc=pb.GetProperty("Components").EnumerateArray().ToList();
      if(ac.Count!=bc.Count||a.EnumerateObject().Where(x=>x.Name!="Components").Select(x=>x.Value.GetRawText()).SequenceEqual(pb.EnumerateObject().Where(x=>x.Name!="Components").Select(x=>x.Value.GetRawText()))==false){actorDiff.Add($"#{guid}");continue;}
      for(var k=0;k<ac.Count;k++)if(ac[k].GetRawText()!=bc[k].GetRawText()){var name=$"#{guid} {a.GetProperty("ClassPath").GetString()!.Split('/')[^1]} {ac[k].GetProperty("Name").GetString()}";if(!ac[k].GetProperty("Visible").GetBoolean()&&!bc[k].GetProperty("Visible").GetBoolean())hiddenData.Add(name);else actorDiff.Add(name);}
     }
     actorDiff.AddRange(pa.Keys.Select(g=>$"#{g} only previous"));
     var ps=Sources(pd.RootElement);var cs2=Sources(cd.RootElement);sources+=cs2.Count;hidden.UnionWith(hiddenData);
     var differing=ps.Keys.Union(cs2.Keys).Where(k=>ps.GetValueOrDefault(k)!=cs2.GetValueOrDefault(k)).ToList();
     var hud=pd.RootElement.GetProperty("Hud").GetRawText()==cd.RootElement.GetProperty("Hud").GetRawText();var iso=Iso(pd.RootElement)==Iso(cd.RootElement);var roots=pd.RootElement.GetProperty("IsoRoots").GetRawText()==cd.RootElement.GetProperty("IsoRoots").GetRawText();
     if(differing.Count>0||actorDiff.Count>0||!hud||!iso||!roots)dumpMismatches.Add(new{TimeMs=t,Sources=differing,Actors=actorDiff,Hud=hud,Iso=iso,IsoRoots=roots});
    }
    stats["PreviousBuildDumps"]=new{Times=DumpTimes,NonAuditedSources=sources,Mismatches=dumpMismatches,HiddenComponentDataChanged=hidden};
    if(legacy is not null)
    {
     stats["HistoricalCompatibilityProfile"]=legacy.Summary;
     Require(legacy.RejectsUnexpectedChanges(),"Pinned historical VFX profile rejects changed counts, unlisted sources and unapproved removals");
     Require(legacy.AllConsumed,"Every one of the261 exact frame/source compatibility records was observed; no expected replacement or new feature disappeared");
    }
    Require(dumpMismatches.Count==0&&sources>0,$"Against the previous build's own dumps (its g6 bundle) at {DumpTimes.Length} times: every non-audited source ({sources}; part counts and bounds), Reyna's HUD, Iso's arena and POV sources and every non-audited actor's drawn component data are identical outside the exact pinned integration records ({hidden.Count} hidden components carry newly bundled data)");
   }
   passed=true;
  }
  catch(Exception error){failure=error.Message;throw;}
  finally
  {
   File.WriteAllText(Path.Combine(root,"isolation.json"),JsonSerializer.Serialize(new{Passed=passed,Complete=passed,Failure=failure,BuildSha256=ProjectSession.Hash(typeof(NativeVfxIsolation).Assembly.Location),Baseline=Path.GetFullPath(baseline),PreviousExe=previousExe,Checks=checks,Stats=stats},new JsonSerializerOptions{WriteIndented=true}));
  }
 }
}
