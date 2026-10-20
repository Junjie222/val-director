using System.Text.Json;
using System.Windows;
using System.Windows.Media.Media3D;
namespace ValorantMvm;
// --verify-multi-replay <new-dir> (multi-replay pass): both replays load through their packs with their own counts, the bundled first
// replay keeps every pinned fact, layers a pack lacks switch off with the pack's reason, tampered or incomplete packs are refused, and the
// studio opens each replay off-screen (Corrode first, then Pearl after the switch) and draws its recorded players. Screenshots of both are
// written to the output folder. Sandboxed: never touches the user's projects, keybinds or layout.
static class MultiReplayVerification
{
 const string CorrodeSha="3ec1e1367e1ebc4678d44b42a2b132f0e18ef7566a9e71cb71eecec228fa19df";
 public static async Task RunAsync(string root)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Multi-replay verification output must be new.");if(!NativePlacement.Offscreen)throw new InvalidOperationException("Run with MVM_OFFSCREEN=1.");
  Directory.CreateDirectory(root);var checks=new List<string>();var facts=new Dictionary<string,object?>();
  void Check(bool ok,string label){if(!ok)throw new InvalidDataException("Failed: "+label);checks.Add(label);}
  void Refused(Action action,string label,string? contains=null){var refused=false;try{action();}catch(InvalidDataException error){refused=contains is null||error.Message.Contains(contains,StringComparison.Ordinal);}Check(refused,label);}
  try
  {
   // ---- discovery
   var packs=ReplayPacks.All;var corrode=packs.FirstOrDefault(p=>p.ReplaySha256==CorrodeSha)??throw new InvalidDataException("The Corrode replay pack (c3c0d9b3) was not found under "+string.Join("; ",ReplayPacks.Roots()));
   Check(ReferenceEquals(packs[0],ReplayPacks.Pearl)&&packs.Count>=2&&ReplayPacks.DiscoveryErrors.Count==0,"Discovery: the bundled first replay plus the Corrode pack, no manifest errors");
   var map=ReplayPacks.MapFor(corrode);Check(map is {Codename:"Rook"}&&!map.BuiltIn&&File.Exists(map.ScenePath),"The Corrode replay names map Rook and a Rook map pack exists");
   var agentCodes=ReplayPacks.Agents.SelectMany(a=>a.PlayerCodes).ToHashSet(StringComparer.Ordinal);var povCodes=ReplayPacks.Agents.SelectMany(a=>a.PovCodes).ToHashSet(StringComparer.Ordinal);
   Check(new[]{"Clay","Grenadier","Guide","Cable","Deadeye"}.All(c=>agentCodes.Contains(c)&&povCodes.Contains(c)),"Agent pack holds 3P bodies and 1P arms for Raze, KAY/O, Skye, Deadlock and Chamber");
   var rookPacks=ReplayPacks.Maps.Where(x=>x.Codename=="Rook").ToArray();Check(rookPacks.All(x=>x.Placeholder)?map!.Placeholder:!map!.Placeholder&&ReferenceEquals(map,rookPacks.First(x=>!x.Placeholder)),"A real Rook map pack, when present, replaces the placeholder of the same codename");
   facts["RookMapPacks"]=rookPacks.Select(x=>new{x.Placeholder,x.SceneSha256,x.Leaves,x.TriangleCap,x.PlayArea,Root=x.Root}).ToArray();
   facts["Packs"]=packs.Select(p=>new{p.Id,p.MapName,p.MapCodename,p.DurationMs,p.BuiltIn,Absent=p.Absent}).ToArray();facts["CorrodeMap"]=new{map!.Codename,map.Name,map.Placeholder,map.SceneSha256,map.Leaves,map.Note};
   // ---- Pearl (built in) keeps every pinned fact
   Check(ReferenceEquals(ReplayPacks.Active,ReplayPacks.Pearl),"The first replay is active by default");
   Check(MatchData.OutsidePlayArea(new Point3D(-50000,0,-49900))&&!MatchData.OutsidePlayArea(new Point3D(5000,0,500))&&!MatchData.OutsidePlayArea(new Point3D(21000,-16000,11000))&&MatchData.OutsidePlayArea(new Point3D(21000.5,0,0)),"Pearl play area is the measured Pitt box (Iso arena off the map)");
   var pearl=MatchData.LoadBundled();
   Check(pearl.DurationMs==1016006&&pearl.Rounds.Count==9&&pearl.Kills.Count==70&&pearl.TrackSamples==1030834&&pearl.WeaponWindows.Count==16&&pearl.Players[pearl.RecordingPlayer].CharacterGuid==1510,"Pearl match data: 1,016,006 ms, 9 rounds, 70 kills, 1,030,834 samples, 16 weapon windows, recording #1510");
   var pearlShots=ShotEvents.LoadBundled();Check(pearlShots.All.Count==1265&&pearlShots.ImpactCount==262,"Pearl gunfire: 1265 shots, 262 impacts");
   Check(AbilityData.Available&&AbilityData.LoadBundled().WorldObjects.Count==518&&CosmeticData.LoadBundled().AssetTupleCount==62&&CosmeticData.LoadBundled().WeaponCount==257,"Pearl abilities (518 objects) and cosmetics (62 tuples, 257 weapons)");
   Check(RecordedWeaponState.Available&&RecordedInspections.Available&&RecordedMovementState.Available&&NativeMuzzleProfiles.Available,"Pearl keeps weapon state, inspections, movement modes and native muzzle profiles");
   var pearlCard=StudioLauncher.Bundled();
   Check(pearlCard.Title=="Pearl (Pitt) · partial B Site"&&pearlCard.Subtitle=="Owned replay · build 13.08"&&pearlCard.Facts.Take(5).SequenceEqual([("Length","16:56"),("Rounds","9"),("Players","10"),("Kills","70"),("First-person spans","175 s (16)")])&&pearlCard.DurationMs==0,"Pearl start-screen card is unchanged (derived from its pack)");
   // ---- Corrode through its pack
   ReplayPacks.Activate(corrode);Check(ReferenceEquals(ReplayPacks.Active,corrode),"Activating Corrode switches the replay-scoped loaders");
   var m=MatchData.LoadBundled();var rec=m.RecordingPlayer>=0?m.Players[m.RecordingPlayer]:null;
   Check(!ReferenceEquals(m,pearl)&&m.DurationMs==608669&&m.Rounds.Count==7&&m.Kills.Count==49&&m.Kills.Count(k=>k.Killer==k.Victim)==1&&m.TrackSamples==532153&&m.WeaponWindows.Count==0,"Corrode match data: 608,669 ms, 7 rounds, 49 kills (1 self-kill), 532,153 samples, 0 weapon windows");
   Check(rec is {CharacterGuid:984,AgentCodename:"Guide",Index:2}&&Math.Abs(m.EyeOffsetCm-67.1285)<1e-9&&m.PovHorizontalFov==103,"Corrode recording player is Skye #984 (named by the user); eye offset / FOV are the manifest convention");
   Check(m.Players.Select(p=>p.AgentCodename).SequenceEqual(["Clay","AggroBot","Guide","Vampire","Cable","Grenadier","Smonk","Deadeye","Vampire","Wushu"]),"Corrode roster in MatchData order");
   var arena=new Point3D(-50000,0,-49900);Check(map.Placeholder?map.PlayArea is null&&!MatchData.OutsidePlayArea(arena):map.PlayArea is not null&&MatchData.OutsidePlayArea(arena),map.Placeholder?"A map pack without a play area (the Rook placeholder) never claims a recorded position is off the map":"The Rook map pack carries a derived play area; a far-off position is off the map");facts["CorrodeSamplesOffMap"]=Enumerable.Range(0,10).Sum(p=>m.AliveIntervals(p).Sum(a=>Enumerable.Range(0,(int)((a.End-a.Start)/1000)+1).Count(k=>m.Sample(p,a.Start+k*1000L) is { } x&&MatchData.OutsidePlayArea(x.NativeRootCm))));
   Check(m.PossessedPawnAt(9,605000) is null,"Jett #1596's recorded pawn-0 possession after her pawn closed is not a pawn");
   var shots=ShotEvents.LoadBundled();Check(!ReferenceEquals(shots,pearlShots)&&shots.All.Count==701&&shots.ImpactCount==145&&shots.All.All(s=>s.TimeMs<=608669),"Corrode gunfire: 701 shots, 145 impacts, all inside the replay");
   var abilities=AbilityData.LoadBundled();Check(AbilityData.Available&&abilities.WorldObjects.Count==260&&abilities.EquipmentIntervals.Count==141&&abilities.RealmIntervals.Count==0&&!abilities.WorldObjects.Any(o=>o.Kind.StartsWith("iso_",StringComparison.Ordinal)),"Corrode abilities: 260 objects, 141 equipment intervals, no Iso realm (Iso layers inert)");
   Check(abilities.EquipmentIntervals.All(e=>m.Players[e.Player].CharacterGuid==e.CharacterGuid),"Corrode ability equipment uses the MatchData player indices");
   // Ability world actors the shared native VFX bundle can draw on this replay (the bundle is content; new agents need a rebundle).
   if(NativeVfx.Available)
   {
    var vfx=NativeVfx.LoadBundled();var world=abilities.WorldObjects.Where(o=>o.Kind is "world_object" or "projectile" or "ability_pawn").ToArray();
    var drawable=world.Where(o=>vfx.ActorFor(o.ClassPath) is {Components.Length:>0}&&(o.Kind!="projectile"||NativeVfxScene.ImpactFor(abilities,o) is not null)).ToArray();
    string Agent(int guid)=>m.IndexOfGuid(guid) is var i&&i>=0?m.Players[i].AgentName:"unowned";
    facts["CorrodeVfx"]=new{WorldActors=world.Length,Drawable=drawable.Length,ByAgent=drawable.GroupBy(o=>Agent(o.ContextCharacterGuid)).ToDictionary(g=>g.Key,g=>g.Count()),Note="world actors whose class resolves in the current shared VFX bundle (projectiles also need a recorded impact actor)"};
    Check(drawable.Length>0,"Corrode: the shared native VFX bundle resolves recorded ability actors of the returning agents");
   }
   var cosmetics=CosmeticData.LoadBundled();Check(cosmetics.AssetTupleCount==52&&cosmetics.WeaponCount==170&&cosmetics.CharacterGuids.SequenceEqual(m.Players.Select(p=>p.CharacterGuid))&&cosmetics.DurationMs==608669,"Corrode cosmetics: 52 tuples, 170 weapons, roster in MatchData order");
   var states=RecordedWeaponState.LoadBundled();var equipped=Enumerable.Range(0,10).Count(p=>states.At(p,60000) is not null);Check(RecordedWeaponState.Available&&equipped>0,"Corrode weapon state answers for equipped players");
   Check(!RecordedInspections.Available&&!RecordedMovementState.Available&&!NativeMuzzleProfiles.Available&&!NativeMuzzlePresentation.Available,"Fail-soft: Corrode inspections, movement modes and native muzzle profiles are off (not regenerated)");
   Refused(()=>RecordedInspections.LoadBundled(),"An absent layer refuses with its pack reason",corrode.AbsentReason("inspections"));
   Check(corrode.Absent.ContainsKey("first_person_clip")&&!corrode.HasFirstPersonClip,"No owned first-person clip for Corrode (stated in its pack)");
   var players=RecordedPlayers.LoadBundled();Check(players.AgentCount==13,"Body rigs follow the roster: 8 bundled agents plus 5 from the agent pack");
   var pov=PovRigAnimation.LoadBundled();Check(pov.AgentCount==13&&m.Players.All(p=>pov.AgentCodes.Contains(p.AgentCodename)),"1P arms exist for every Corrode roster agent");
   var corrodeCard=StudioLauncher.Card(corrode);
   Check(corrodeCard.Supported&&corrodeCard.Title.StartsWith("Corrode (Rook)",StringComparison.Ordinal)&&corrodeCard.Facts.Take(5).SequenceEqual([("Length","10:08"),("Rounds","7"),("Players","10"),("Kills","49"),("First-person spans","none (no owned clip)")])&&corrodeCard.DurationMs==608669,"Corrode start-screen card is derived from its pack");
   facts["CorrodeCard"]=new{corrodeCard.Title,corrodeCard.Subtitle,Facts=corrodeCard.Facts.Select(f=>f.Label+": "+f.Value).ToArray()};
   // ---- generic map-layer routing (CPU): a pack that is NOT built in, whose layers name the very files of the built-in Pitt table, must
   // decode exactly the data the built-in loaders decode. This exercises the code path any future map pack uses (Rook has no layers yet).
   RoutingCheck(Check,facts);GC.Collect();
   // ---- refusals and fail-soft discovery
   var badHash=Copy(corrode,matchSha:new string('0',64));Refused(()=>MatchData.Load(corrode.MatchDirectory,badHash),"A changed match-data pin is refused");
   var noConvention=Copy(corrode,eye:null);Refused(()=>MatchData.Load(corrode.MatchDirectory,noConvention),"Corrode match data without a recorded or manifest eye offset is refused","eye_offset_cm");
   var wrongCounts=Copy(corrode,kills:48);Refused(()=>MatchData.Load(corrode.MatchDirectory,wrongCounts),"A manifest kill count that disagrees with the data is refused");
   Refused(()=>MatchData.Load(corrode.MatchDirectory,ReplayPacks.Pearl),"Corrode files under the first replay's pins are refused");
   Refused(()=>AbilityData.Load(corrode.Abilities! with{Counts=JsonDocument.Parse("{\"objects\":259}").RootElement.Clone()},corrode),"An ability count mismatch is refused");
   var badRoot=Path.Combine(root,"bad-pack-root");Directory.CreateDirectory(Path.Combine(badRoot,"broken"));File.WriteAllText(Path.Combine(badRoot,"broken","replay-manifest.json"),"{\"schema\":\"mvm-replay-pack-1\",\"layers\":{}}");
   File.WriteAllText(Path.Combine(badRoot,"broken","map-manifest.json"),"{\"schema\":\"mvm-map-pack-1\",\"codename\":\"Escape\",\"name\":\"x\",\"scene\":{\"file\":\"../../outside.glb\",\"sha256\":\""+new string('a',64)+"\"}}");
   Directory.CreateDirectory(Path.Combine(badRoot,"badbox"));File.WriteAllText(Path.Combine(badRoot,"badbox","map-manifest.json"),"{\"schema\":\"mvm-map-pack-1\",\"codename\":\"BadBox\",\"name\":\"x\",\"scene\":{\"file\":\"scene.glb\",\"sha256\":\""+new string('b',64)+"\"},\"play_area\":{\"min_cm\":[1,0,0],\"max_cm\":[0,1,1]}}");
   Directory.CreateDirectory(Path.Combine(badRoot,"badcap"));File.WriteAllText(Path.Combine(badRoot,"badcap","map-manifest.json"),"{\"schema\":\"mvm-map-pack-1\",\"codename\":\"BadCap\",\"name\":\"x\",\"scene\":{\"file\":\"scene.glb\",\"sha256\":\""+new string('c',64)+"\",\"triangle_cap\":9000000}}");
   var oldRoots=Environment.GetEnvironmentVariable("MVM_DATA_ROOTS");
   try
   {
    Environment.SetEnvironmentVariable("MVM_DATA_ROOTS",string.IsNullOrEmpty(oldRoots)?badRoot:oldRoots+";"+badRoot);ReplayPacks.Rediscover();
    var errors=ReplayPacks.DiscoveryErrors;Check(errors.Count==4&&errors.Any(e=>e.Contains("play_area",StringComparison.Ordinal))&&errors.Any(e=>e.Contains("triangle_cap",StringComparison.Ordinal))&&ReplayPacks.All.Any(p=>p.ReplaySha256==CorrodeSha)&&!ReplayPacks.Maps.Any(x=>x.Codename is "Escape" or "BadBox" or "BadCap"),"Malformed, escaping, inverted-play-area or over-cap pack manifests are reported and skipped; valid packs still load");
    facts["DiscoveryErrors"]=errors;
   }
   finally{Environment.SetEnvironmentVariable("MVM_DATA_ROOTS",oldRoots);ReplayPacks.Rediscover();}
   corrode=ReplayPacks.All.Single(p=>p.ReplaySha256==CorrodeSha);ReplayPacks.Activate(corrode);
   // ---- studio: Corrode
   var sandbox=Path.Combine(root,"sandbox");var store=new CineProjectStore(Path.Combine(sandbox,"Projects"),Path.Combine(sandbox,"recent-projects.json"));Keybinds.StorageFolder=Path.Combine(sandbox,"keybinds");
   RenderSettings.OutputFolder=Path.Combine(sandbox,"renders");RenderSettings.OpenFolderWhenDone=false;
   facts["StartScreen"]=await LoaderPass(root,store,Check);
   var session=StudioStartup.CreateProject(store,store.ProjectsFolder,"Corrode multi-replay check",corrode.ReplayPath);
   Check(session.Project.Demo.Sha256==CorrodeSha,"A new project for the Corrode replay is bound to its SHA-256");
   facts["Corrode"]=await StudioPass(root,"corrode",store,session,corrode.ReplayPath,Check);
   // ---- switch back: Pearl
   var pearlSession=StudioStartup.CreateProject(store,store.ProjectsFolder,"Pearl after switch",ReplayPacks.Pearl.ReplayPath);
   Check(pearlSession.Project.Demo.Sha256==ReplayPacks.Pearl.ReplaySha256,"A new Pearl project is still bound to the first replay");
   facts["Pearl"]=await StudioPass(root,"pearl",store,pearlSession,ReplayPacks.Pearl.ReplayPath,Check);
   var again=MatchData.LoadBundled();Check(ReferenceEquals(ReplayPacks.Active,ReplayPacks.Pearl)&&again.Kills.Count==70&&again.TrackSamples==1030834,"Switching back reloads the first replay's own data");
  }
  finally
  {
   File.WriteAllText(Path.Combine(root,"multi-replay.json"),JsonSerializer.Serialize(new{Checks=checks,Count=checks.Count,Facts=facts},new JsonSerializerOptions{WriteIndented=true}));
  }
 }
 // The real start screen (own STA thread, off-screen) with the cards the app builds from its packs: Home and New project.
 static async Task<object> LoaderPass(string root,CineProjectStore store,Action<bool,string> Check)
 {
  var previous=LoaderLaunch.Store;LoaderLaunch.Store=store;
  try
  {
   var cards=StudioLauncher.Cards();var shown=LoaderLaunch.ShowAsync(cards,StudioLauncher.Inspect);await Task.Delay(1700);
   var home=Path.Combine(root,"start-screen-home.png");await LoaderLaunch.OnLoaderAsync(w=>{w.Capture(home);return 0;});
   var listed=await LoaderLaunch.OnLoaderAsync(w=>w.Demos.Select(d=>d.Title+" | "+string.Join(", ",d.Facts.Select(f=>f.Label+" "+f.Value))+(d.Supported?"":" | unsupported: "+d.UnsupportedReason)).ToArray());
   await LoaderLaunch.OnLoaderAsync(w=>{w.Press("new-project");return 0;});await Task.Delay(900);
   var page=await LoaderLaunch.OnLoaderAsync(w=>w.PageName);var created=Path.Combine(root,"start-screen-new-project.png");await LoaderLaunch.OnLoaderAsync(w=>{w.Capture(created);return 0;});
   Check(listed.Length==cards.Count&&cards.Count>=2&&listed.Any(t=>t.StartsWith("Pearl (Pitt)",StringComparison.Ordinal))&&listed.Any(t=>t.StartsWith("Corrode (Rook)",StringComparison.Ordinal))&&cards.All(c=>c.Supported)&&page=="new","The start screen lists both replays with titles and facts derived from their packs, both openable");
   await LoaderLaunch.OnLoaderAsync(w=>{w.Close();return 0;});var outcome=await shown.WaitAsync(TimeSpan.FromSeconds(10));for(var i=0;i<40&&LoaderLaunch.IsOpen;i++)await Task.Delay(50);
   Check(outcome is null&&!LoaderLaunch.IsOpen,"Closing the start screen ends its pass cleanly");
   return new{Listed=listed,Shots=new[]{Path.GetFileName(home),Path.GetFileName(created)}};
  }
  finally{LoaderLaunch.Store=previous;}
 }
 static void RoutingCheck(Action<bool,string> Check,Dictionary<string,object?> facts)
 {
  var routed=new MapPack{Codename="PittRoutingCheck",Name="Pearl routing check",BuiltIn=false,Placeholder=false,ScenePath=ReplayPacks.Pitt.ScenePath,SceneSha256=ReplayPacks.Pitt.SceneSha256,Leaves=9271,Root=AppContext.BaseDirectory,Layers=MapPack.PittLayers()};
  string[] kinds=["sun","fog","ibl","lightmaps","volume","mra","normals","alpha","textures","colour","alpha_textures","lamps","emissive"];
  Check(kinds.All(routed.Has)&&!routed.BuiltIn,"Generic map pack: all 13 layer kinds resolve to pinned files inside the pack folder");
  Check(SourceLighting.Load(routed)==SourceLighting.Load()&&SourceFog.Load(routed)==SourceFog.Load()&&SourceLightmaps.SkyRadiance(routed)==SourceLightmaps.SkyRadiance(),"Generic route: sun, sky radiance and height fog decode exactly as the built-in loaders");
  var iblA=SourceIbl.Load(routed);var iblB=SourceIbl.Load();Check(iblA.FaceSize==SourceIbl.Face&&iblA.Rgb.AsSpan().SequenceEqual(iblB.Rgb)&&iblA.Sh9.AsSpan().SequenceEqual(iblB.Sh9)&&iblA.MeanIrradianceLuminance==iblB.MeanIrradianceLuminance,"Generic route: the sky cubemap and its SH9 irradiance are identical");
  Check(GpuWorldRenderer.ReadVolumeSamples(routed).AsSpan().SequenceEqual(GpuWorldRenderer.ReadVolumeSamples(ReplayPacks.Pitt)),"Generic route: the light volume samples are identical");
  {var a=SourceLightmaps.Load(routed,routed.SceneSha256);var b=SourceLightmaps.Load(routed.SceneSha256);Check(a.Width==b.Width&&a.Height==b.Height&&a.Levels.Length==b.Levels.Length&&a.Levels.Zip(b.Levels).All(x=>x.First.AsSpan().SequenceEqual(x.Second))&&a.Coefficients.AsSpan().SequenceEqual(b.Coefficients)&&a.Uv.AsSpan().SequenceEqual(b.Uv)&&a.Primitives.Count==b.Primitives.Count&&a.Nodes.Count==b.Nodes.Count,"Generic route: lightmap atlas, coefficients, UVs and node bindings are identical");}
  {var a=SourceMraBindings.Load(routed);var b=SourceMraBindings.Load();Check(a.FileByMaterial.Count==353&&a.FileByMaterial.OrderBy(x=>x.Key,StringComparer.Ordinal).SequenceEqual(b.FileByMaterial.OrderBy(x=>x.Key,StringComparer.Ordinal))&&a.Textures.Count==b.Textures.Count&&a.Textures.All(t=>b.Textures[t.Key].Rgb.AsSpan().SequenceEqual(t.Value.Rgb)),"Generic route: 353 MRA bindings and their decoded textures are identical");}
  {var a=SourceNormalBindings.Load(routed);var b=SourceNormalBindings.Load();Check(a.Count==7&&a.Zip(b).All(x=>x.First.Material==x.Second.Material&&x.First.NormalSha256==x.Second.NormalSha256&&x.First.Bgra.AsSpan().SequenceEqual(x.Second.Bgra)),"Generic route: the 7 normal bindings (names from the manifest) are identical");}
  {var a=SourceAlphaBindings.Load(routed);var b=SourceAlphaBindings.Load();Check(a.Count==86&&a.OrderBy(x=>x.Key,StringComparer.Ordinal).SequenceEqual(b.OrderBy(x=>x.Key,StringComparer.Ordinal)),"Generic route: 82 + 4 additional alpha bindings are identical");}
  {var a=SourceTextureBindings.Materials(routed);var b=SourceTextureBindings.Materials();Check(a.Count==b.Count&&a.OrderBy(x=>x.Key,StringComparer.Ordinal).SequenceEqual(b.OrderBy(x=>x.Key,StringComparer.Ordinal)),"Generic route: hi-res, colour and alpha texture bindings are identical");facts["RoutedTextureBindings"]=a.Count;}
  Check(routed.Layer("lamps")!.Path==Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"source-lights","pitt-lights.bin"))&&routed.Layer("emissive")!.Sha256==GpuWorldRenderer.EmissiveSha256,"Generic route: tracer lamps and emissive name the same pinned files");
  var corrodeMap=ReplayPacks.MapFor("Rook")!;var rookLayers=kinds.Where(corrodeMap.Has).ToArray();facts["RookLayers"]=rookLayers;
  Check(rookLayers.All(k=>File.Exists(corrodeMap.Layer(k,k=="sun"?"sun":null)!.Path))&&(rookLayers.Length>0||!corrodeMap.HasSourceLighting),rookLayers.Length==0?"The Rook pack has no lighting/material layers yet: it renders flat (base colour); the tracer refuses with a clear reason":"Every Rook layer resolves to a file inside its pack");
 }
 static ReplayPack Copy(ReplayPack p,string? matchSha=null,double? eye=-1,int? kills=null)=>new()
 {
  Id=p.Id,Title=p.Title,ReplaySha256=p.ReplaySha256,ReplayBytes=p.ReplayBytes,Build=p.Build,DurationMs=p.DurationMs,MapCodename=p.MapCodename,MapName=p.MapName,ReplayPath=p.ReplayPath,BuiltIn=false,Root=p.Root,
  RecordingGuid=p.RecordingGuid,RecordingBasis=p.RecordingBasis,EyeOffsetCm=eye==-1?p.EyeOffsetCm:eye,PovFov=p.PovFov,ConventionBasis=p.ConventionBasis,MatchDirectory=p.MatchDirectory,MatchDataSha256=matchSha??p.MatchDataSha256,
  TracksSha256=p.TracksSha256,GunfireSha256=p.GunfireSha256,ManifestSha256=p.ManifestSha256,Counts=kills is { } k?p.Counts with{Kills=k}:p.Counts,Abilities=p.Abilities,Cosmetics=p.Cosmetics,WeaponState=p.WeaponState,Absent=p.Absent
 };
 // Opens the studio for one replay off-screen, draws the shot camera over the most crowded alive moment and the recording player's POV.
 static async Task<object> StudioPass(string root,string name,CineProjectStore store,CineProjectSession session,string replayPath,Action<bool,string> Check)
 {
  var w=await StudioLauncher.CreateAsync(replayPath,store,session);
  w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left;w.Top=NativePlacement.Top;w.Width=1600;w.Height=930;w.Show();
  try
  {
   for(var i=0;i<1200&&w.Gpu.RenderCallbacks<2&&w.GpuFailure is null;i++)await Task.Delay(50);
   Check(w.GpuFailure is null&&w.Gpu.RenderCallbacks>=2,name+": the studio draws its first GPU frames");
   var match=w.MatchForChecks;Check(ReferenceEquals(match,MatchData.LoadBundled())&&w.Replay.ReplaySha256==ReplayPacks.Active.ReplaySha256,name+": the studio uses the active replay's match data");
   // A new project's playhead and the Info text are derived from the replay; the first replay keeps 7:40 and its original text.
   var openedMs=w.TimeMs;var info=w.InfoText;var home=match.RecordingPlayer>=0?match.RecordingPlayer:0;
   if(w.Replay.BuiltIn)Check(openedMs==460000&&info==PearlInfoText,name+": a new project opens at 7:40 and the Info text is the original first-replay text");
   else Check(openedMs==match.Kills.First(k=>k.Killer==home&&k.Victim!=home).TimeMs-3000&&info.StartsWith($"Recorded data, whole match (0:00–{TimelineInk.Clock(match.DurationMs)}): {match.Rounds.Count} rounds, 10 players, {match.Kills.Count} kills (1 self-kill).",StringComparison.Ordinal)&&!info.Contains("Miks",StringComparison.Ordinal)&&!info.Contains("Iso's",StringComparison.Ordinal)&&!info.Contains("B Site",StringComparison.Ordinal)&&info.Contains("Recording player: "+match.Players[home].Label,StringComparison.Ordinal),name+": a new project opens 3 s before the recording player's first kill; the Info text is derived (rounds, kills, self-kill, roster, map, recording player)");
   Check(w.Gpu.PlayersEnabled,name+": recorded players are enabled on this map");
   var mapPack=ReplayPacks.MapFor(w.Replay)!;Check(w.Gpu.SourceScene.TriangleCount<=mapPack.TriangleCap&&(w.Replay.BuiltIn?mapPack.TriangleCap==GltfScene.DefaultTriangleCap:true),$"{name}: the scene ({w.Gpu.SourceScene.TriangleCount:N0} triangles) fits its map's importer cap ({mapPack.TriangleCap:N0}; Pitt keeps 3,200,000)");Check(w.Gpu.SourceScene.SourceSha256==mapPack.SceneSha256&&w.Gpu.WorldModels==(mapPack.Leaves??w.Gpu.WorldModels),$"{name}: the studio draws the replay's map pack scene ({mapPack.Name}, {w.Gpu.WorldModels} world models)");
   // the moment (1 s grid) with the most alive players, then a shot camera 9 m above their centroid looking down at them
   var (time,alive)=Enumerable.Range(1,(int)(match.DurationMs/1000)-1).Select(s=>(T:(long)s*1000,A:Enumerable.Range(0,10).Select(p=>match.Sample(p,(long)s*1000)).Where(x=>x is {Alive:true}&&!MatchData.OutsidePlayArea(x.Value.NativeRootCm)).Select(x=>x!.Value.NativeRootCm).ToArray())).Where(x=>x.A.Length>0).OrderByDescending(x=>x.A.Length).ThenBy(x=>x.T).First();
   var cx=alive.Average(p=>p.X);var cy=alive.Average(p=>p.Y);var cz=alive.Average(p=>p.Z);var near=alive.OrderBy(p=>Math.Pow(p.X-cx,2)+Math.Pow(p.Y-cy,2)).First();
   var camera=new CameraPose(near.X-650,near.Y-650,near.Z+420,Math.Atan2(650,650)*180/Math.PI,-24,0,75);
   w.SelectTab(0);w.SeekTo(time);w.SetFreePoseForChecks(camera);await Settle(w);
   var shot=Path.Combine(root,name+"-shot-camera.png");await DollyVerification.CaptureAsync(w,shot);var bodies=w.Gpu.LastPlayerBodiesDrawn;
   Check(File.Exists(shot)&&bodies>0,name+": shot camera over recorded players draws player bodies");
   // A real (non-placeholder) map of another replay: a high overview of the same moment, so the built map is visible around the players.
   string? overview=null;
   if(!w.Replay.BuiltIn&&!mapPack.Placeholder){w.SetFreePoseForChecks(new CameraPose(cx-2600,cy-2600,cz+2400,45,-32,0,80));await Settle(w);overview=Path.Combine(root,name+"-map-overview.png");await DollyVerification.CaptureAsync(w,overview);Check(File.Exists(overview)&&w.Gpu.LastWorldDrawn>0,name+": map overview draws the map pack's world");}
   var rec=match.RecordingPlayer>=0?match.RecordingPlayer:0;var povTime=match.AliveIntervals(rec).Select(a=>(a.Start+a.End)/2).FirstOrDefault(t=>match.PovKindAt(rec,t)!=PovKind.None);
   w.SelectTab(1);w.SelectPlayer(rec);w.SeekTo(povTime);await Settle(w);var frame=w.Current;
   var pov=Path.Combine(root,name+"-player-pov.png");await DollyVerification.CaptureAsync(w,pov);
   Check(frame is {Pov:not PovKind.None}&&frame.Player==rec&&File.Exists(pov),name+": the recording player's recorded POV is shown");
   // Corrode: a close 3P look and the 1P view of every agent added by the agent pack (visual review; KAY/O's face is known to bake dark).
   var gallery=new List<object>();
   if(!w.Replay.BuiltIn)foreach(var player in match.Players.Where(p=>p.AgentCodename is "Clay" or "Grenadier" or "Guide" or "Cable" or "Deadeye"))
   {
    var t=match.AliveIntervals(player.Index).Select(a=>a.Start+Math.Min(30000,(a.End-a.Start)/2)).First(x=>match.Sample(player.Index,x) is {Alive:true}&&match.PovKindAt(player.Index,x)!=PovKind.None);
    var s=match.Sample(player.Index,t)!.Value;var yaw=s.ViewYawDeg*Math.PI/180;var fx=Math.Cos(yaw);var fy=-Math.Sin(yaw);var cx3=s.NativeRootCm.X+fx*260;var cy3=s.NativeRootCm.Y+fy*260;
    w.SelectTab(0);w.SeekTo(t);w.SetFreePoseForChecks(new CameraPose(cx3,cy3,s.NativeRootCm.Z+35,Math.Atan2(s.NativeRootCm.X-cx3,s.NativeRootCm.Y-cy3)*180/Math.PI,-4,0,60));await Settle(w);
    var third=Path.Combine(root,$"{name}-agent-{player.AgentCodename}-3p.png");await DollyVerification.CaptureAsync(w,third);var bodiesHere=w.Gpu.LastPlayerBodiesDrawn;
    w.SelectTab(1);w.SelectPlayer(player.Index);w.SeekTo(t);await Settle(w);var f=w.Current;var first=Path.Combine(root,$"{name}-agent-{player.AgentCodename}-1p.png");await DollyVerification.CaptureAsync(w,first);
    Check(bodiesHere>0&&f is {Pov:not PovKind.None},$"{name}: {player.AgentName} ({player.AgentCodename}) body drawn in 3P and its recorded POV shown");
    gallery.Add(new{player.Label,player.AgentCodename,TimeMs=t,BodiesDrawn=bodiesHere,FirstPersonWeapon=f?.FirstPersonWeapon,f?.Equipment,Arms=GeneralPovWeapon.PoseInfo(f!)?.Agent,Shots=new[]{Path.GetFileName(third),Path.GetFileName(first)}});
   }
   return new{OpenedAtMs=openedMs,InfoText=info,Gallery=gallery,TimeMs=time,AlivePlayers=alive.Length,Camera=camera,BodiesDrawn=bodies,w.Gpu.LastPlayerGunsDrawn,PovTimeMs=povTime,PovPlayer=match.Players[rec].Label,PovKind=frame?.Pov.ToString(),FirstPersonWeapon=frame?.FirstPersonWeapon,
    frame?.Equipment,frame?.MotionEvidence,SceneSha256=w.Gpu.SourceScene.SourceSha256,WorldModels=w.Gpu.WorldModels,w.Gpu.LastWorldDrawn,w.Gpu.SourceScene.TriangleCount,mapPack.TriangleCap,Map=mapPack.Name,mapPack.Placeholder,Overview=overview is null?null:Path.GetFileName(overview),w.Gpu.SourceSunEnabled,w.Gpu.SourceLightmapsEnabled,ReplayInfo=w.ReplayInfoText,Screenshots=new[]{Path.GetFileName(shot),Path.GetFileName(pov)}};
  }
  finally{w.AbortOpen();await Task.Delay(300);}
 }
 // The Info text of the first replay before this pass (StudioWindow.ShowInfo at a19fb4b), with its fixed counts.
 static string PearlInfoText=>$"Recorded data, whole match (0:00–{TimelineInk.Clock(1016006)}): 9 rounds, 10 players, 70 kills.\n\n"+
  "Player camera follows recorded aim, equipment, firing, reload and zoom states. Native rigs use the selected agent's own arms and the carried weapon's recorded skin, level and colour, including pickups. Animation blending, camera punch and some skin shaders remain reconstructed. Iso's ultimate hands and recorded world effects are supported; other ability effects remain incomplete. Dead players and gaps have no POV.\n\n"+
  "Shot camera: your own camera over recorded player positions, equipment and life events. Bodies use native locomotion, firing and death clips. Animation graph, phase, attachments and corpse lifetime are reconstructed.\n\n"+
  "Agent display names come from the recorded agent codenames; Miks is identified from the local cooked display-name string for Iris. Teams are inferred from spawn side and agree with every kill. Player names are not decoded. The crosshair is VALORANT's default (the player's own settings are not in the replay). Complex skin material effects, particle simulation and audio are incomplete. The map is a partial B Site extraction; paired native footage is still needed to assess exact visual parity.";
 static async Task Settle(StudioWindow w){var start=w.Gpu.RenderCallbacks;w.Gpu.Invalidate();for(var i=0;i<200&&w.Gpu.RenderCallbacks<start+3;i++)await Task.Delay(30);await Task.Delay(300);}
}
