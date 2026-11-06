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
   Check(pearlCard.Title=="Pearl"&&pearlCard.Subtitle=="Owned replay · build 13.08"&&pearlCard.Facts.Take(5).SequenceEqual([("Length","16:56"),("Rounds","9"),("Players","10"),("Kills","70"),("First-person spans","175 s (16)")])&&pearlCard.DurationMs==0,"Pearl start-screen card uses the public map name and preserves the replay facts");
   var pearlSun=SceneKeyCatalog.RecordedSun();
   var pearlOwnerEffects=NativeVfxScene.OwnerEffects();var sharedVfx=NativeVfx.Available?NativeVfx.LoadBundled():null;
   // ---- Corrode through its pack
   ReplayPacks.Activate(corrode);Check(ReferenceEquals(ReplayPacks.Active,corrode),"Activating Corrode switches the replay-scoped loaders");
   var m=MatchData.LoadBundled();var rec=m.RecordingPlayer>=0?m.Players[m.RecordingPlayer]:null;
   Check(!ReferenceEquals(m,pearl)&&m.DurationMs==608669&&m.Rounds.Count==7&&m.Kills.Count==49&&m.Kills.Count(k=>k.Killer==k.Victim)==1&&m.TrackSamples==532153&&m.WeaponWindows.Count==0,"Corrode match data: 608,669 ms, 7 rounds, 49 kills (1 self-kill), 532,153 samples, 0 weapon windows");
   Check(rec is {CharacterGuid:984,AgentCodename:"Guide",Index:2}&&Math.Abs(m.EyeOffsetCm-67.1285)<1e-9&&m.PovHorizontalFov==103,"Corrode recording player is Skye #984 (the recording player); eye offset / FOV are the manifest convention");
   Check(m.Players.Select(p=>p.AgentCodename).SequenceEqual(["Clay","AggroBot","Guide","Vampire","Cable","Grenadier","Smonk","Deadeye","Vampire","Wushu"]),"Corrode roster in MatchData order");
   var arena=new Point3D(-50000,0,-49900);Check(map.Placeholder?map.PlayArea is null&&!MatchData.OutsidePlayArea(arena):map.PlayArea is not null&&MatchData.OutsidePlayArea(arena),map.Placeholder?"A map pack without a play area (the Rook placeholder) never claims a recorded position is off the map":"The Rook map pack carries a derived play area; a far-off position is off the map");facts["CorrodeSamplesOffMap"]=Enumerable.Range(0,10).Sum(p=>m.AliveIntervals(p).Sum(a=>Enumerable.Range(0,(int)((a.End-a.Start)/1000)+1).Count(k=>m.Sample(p,a.Start+k*1000L) is { } x&&MatchData.OutsidePlayArea(x.NativeRootCm))));
   Check(m.PossessedPawnAt(9,605000) is null,"Jett #1596's recorded pawn-0 possession after her pawn closed is not a pawn");
   var shots=ShotEvents.LoadBundled();Check(!ReferenceEquals(shots,pearlShots)&&shots.All.Count==701&&shots.ImpactCount==145&&shots.All.All(s=>s.TimeMs<=608669),"Corrode gunfire: 701 shots, 145 impacts, all inside the replay");
   var abilities=AbilityData.LoadBundled();Check(AbilityData.Available&&abilities.WorldObjects.Count==260&&abilities.EquipmentIntervals.Count==141&&abilities.RealmIntervals.Count==0&&!abilities.WorldObjects.Any(o=>o.Kind.StartsWith("iso_",StringComparison.Ordinal)),"Corrode abilities: 260 objects, 141 equipment intervals, no Iso realm (Iso layers inert)");
   Check(abilities.EquipmentIntervals.All(e=>m.Players[e.Player].CharacterGuid==e.CharacterGuid),"Corrode ability equipment uses the MatchData player indices");
   var nativeSun=SourceLighting.Load(map).SunDirectionNative;var expectedSun=(CameraMath.Wrap(Math.Atan2(-nativeSun.Y,-nativeSun.X)*180/Math.PI),Math.Asin(Math.Clamp(-nativeSun.Z,-1,1))*180/Math.PI);
   var openedSun=SceneKeyCatalog.OpenGate(new(),SceneKeyCatalog.Get("sun.elevation"));var nativeFog=SourceFog.Load(map);var openedFog=SceneKeyCatalog.OpenGate(new(),SceneKeyCatalog.Get("fog.density"));
   Check(Math.Abs(openedSun.SunAzimuth-expectedSun.Item1)<1e-8&&Math.Abs(openedSun.SunElevation-Math.Clamp(expectedSun.Item2,-10,90))<1e-8&&Math.Abs(openedFog.FogHeightCm-nativeFog.FogHeightCm)<1e-8&&Math.Abs(openedFog.FogRed-nativeFog.Inscattering.R)<1e-8,"First sun/fog keys start from the active Corrode map's recovered values after Pearl was cached");
   var corrodeOwnerEffects=NativeVfxScene.OwnerEffects();
   Check(!ReferenceEquals(pearlOwnerEffects,corrodeOwnerEffects)&&corrodeOwnerEffects.All(e=>(e.Player==-1&&e.Anchor=="orb"||e.Player>=0&&e.Player<m.Players.Count&&m.Players[e.Player].AgentCodename=="Vampire")&&e.StartMs<=m.DurationMs),"Owner VFX windows rebuild for the active replay and refer only to its Reyna players");
   Check(sharedVfx is null||sharedVfx.RecordedEffects.Count==0,"Pearl's pinned Iso recorded FXC timeline is absent while Corrode is active");
   Check(m.Kills.Any(k=>k.Killer==0&&k.Victim==0&&k.TimeMs==594681)&&!MatchMoments.Find(m).Any(x=>x.Round==6&&x.Player==0&&x.Kind==MomentKind.MultiKill),"Corrode R6 retains Raze's recorded self-kill but does not count it as a 2K offensive highlight");
   if(Environment.GetEnvironmentVariable("MVM_MULTI_REPLAY_CACHE_ONLY")=="1")return;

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
   RoutingCheck(Check,facts);GC.Collect();MraPairingCheck(root,Check,facts);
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
   var (startScreen,choice)=await LoaderPass(root,store,corrode,Check);facts["StartScreen"]=startScreen;
   var session=StudioStartup.CreateProject(store,choice.NewProjectFolder!,choice.NewProjectName!,choice.DemoPath);
   Check(session.Project.Demo.Sha256==CorrodeSha&&session.Project.Name==choice.NewProjectName,"The project created on the start screen for the Corrode replay is bound to its SHA-256");
   facts["Corrode"]=await StudioPass(root,"corrode",store,session,choice.DemoPath,Check,async()=>{await LoaderLaunch.FinishAsync();for(var i=0;i<60&&LoaderLaunch.IsOpen;i++)await Task.Delay(50);Check(!LoaderLaunch.IsOpen,"The start screen finishes once the Corrode studio draws its first frames");});
   // ---- switch back: Pearl
   var pearlSession=StudioStartup.CreateProject(store,store.ProjectsFolder,"Pearl after switch",ReplayPacks.Pearl.ReplayPath);
   Check(pearlSession.Project.Demo.Sha256==ReplayPacks.Pearl.ReplaySha256,"A new Pearl project is still bound to the first replay");
   facts["Pearl"]=await StudioPass(root,"pearl",store,pearlSession,ReplayPacks.Pearl.ReplayPath,Check,null);
   Check(SceneKeyCatalog.RecordedSun()==pearlSun,"Scene key sun defaults return to Pearl after switching back");
   Check(sharedVfx is null||sharedVfx.RecordedEffects.Count>0,"Pearl recorded Iso FXCs return after switching back");
   var again=MatchData.LoadBundled();Check(ReferenceEquals(ReplayPacks.Active,ReplayPacks.Pearl)&&again.Kills.Count==70&&again.TrackSamples==1030834,"Switching back reloads the first replay's own data");
  }
  finally
  {
   File.WriteAllText(Path.Combine(root,"multi-replay.json"),JsonSerializer.Serialize(new{Checks=checks,Count=checks.Count,Facts=facts},new JsonSerializerOptions{WriteIndented=true}));
  }
 }
 // The real start screen (own STA thread, off-screen) with the cards the app builds from its packs: Home, New project, the Corrode demo
 // chosen and named, Create (the LoaderChoice the app opens) and the loading page. The caller opens the studio and finishes the loader.
 static async Task<(object Facts,LoaderChoice Choice)> LoaderPass(string root,CineProjectStore store,ReplayPack corrode,Action<bool,string> Check)
 {
  var previous=LoaderLaunch.Store;LoaderLaunch.Store=store;var finished=false;
  try
  {
   var cards=StudioLauncher.Cards();var shown=LoaderLaunch.ShowAsync(cards,StudioLauncher.Inspect);await Task.Delay(1700);
   var home=Path.Combine(root,"start-screen-home.png");await LoaderLaunch.OnLoaderAsync(w=>{w.Capture(home);return 0;});
   var listed=await LoaderLaunch.OnLoaderAsync(w=>w.Demos.Select(d=>d.Title+" | "+string.Join(", ",d.Facts.Select(f=>f.Label+" "+f.Value))+(d.Supported?"":" | unsupported: "+d.UnsupportedReason)).ToArray());
   await LoaderLaunch.OnLoaderAsync(w=>{w.Press("new-project");return 0;});await Task.Delay(900);
   var page=await LoaderLaunch.OnLoaderAsync(w=>w.PageName);var created=Path.Combine(root,"start-screen-new-project.png");await LoaderLaunch.OnLoaderAsync(w=>{w.Capture(created);return 0;});
   Check(listed.Length==cards.Count&&cards.Count>=2&&listed.Any(t=>t=="Pearl")&&listed.Any(t=>t.StartsWith("Corrode",StringComparison.Ordinal))&&cards.All(c=>c.Supported)&&page=="new","The start screen lists both replays by public map name with facts derived from their packs, both openable");
   // choose the Corrode demo, name the project and create it
   var row=await LoaderLaunch.OnLoaderAsync(w=>w.Demos.Where(d=>d.Supported).Select((d,i)=>(d,i)).First(x=>string.Equals(Path.GetFullPath(x.d.Path),Path.GetFullPath(corrode.ReplayPath),StringComparison.OrdinalIgnoreCase)).i);
   const string name="Corrode start-screen check";
   await LoaderLaunch.OnLoaderAsync(w=>{w.Press("demo-row-"+row);w.SetField("name",name);return 0;});await Task.Delay(700);
   var chosen=Path.Combine(root,"start-screen-corrode-new-project.png");await LoaderLaunch.OnLoaderAsync(w=>{w.Capture(chosen);return 0;});
   await LoaderLaunch.OnLoaderAsync(w=>{w.Press("create");return 0;});var choice=await shown.WaitAsync(TimeSpan.FromSeconds(10));
   Check(choice is {ProjectPath:null,NewProjectName:name}&&string.Equals(Path.GetFullPath(choice.DemoPath),Path.GetFullPath(corrode.ReplayPath),StringComparison.OrdinalIgnoreCase)&&choice.NewProjectFolder==store.ProjectsFolder,"New project on the start screen: choosing the Corrode demo and pressing Create returns that demo, name and folder");
   LoaderLaunch.BeginLoading(name);await Task.Delay(600);var loading=Path.Combine(root,"start-screen-loading.png");var loadingPage=await LoaderLaunch.OnLoaderAsync(w=>{w.Capture(loading);return w.PageName;});
   Check(loadingPage=="loading","The start screen shows the loading page while the Corrode studio opens");finished=true;
   return (new{Listed=listed,ChosenRow=row,Choice=new{choice!.DemoPath,choice.NewProjectName,choice.NewProjectFolder},Shots=new[]{Path.GetFileName(home),Path.GetFileName(created),Path.GetFileName(chosen),Path.GetFileName(loading)}},choice);
  }
  finally{LoaderLaunch.Store=previous;if(!finished&&LoaderLaunch.IsOpen)await LoaderLaunch.OnLoaderAsync(w=>{w.Close();return 0;});}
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
 // Rook's "mra" layer re-pairs two-layer blends whose exported top-level textures mix layers (make_map_pack --pair-blend-mra): the loader
 // accepts a binding's "MraParameter" only when that layer's diffuse is the MI's PM_Diffuse. A tampered one-binding pack must be refused.
 static void MraPairingCheck(string root,Action<bool,string> Check,Dictionary<string,object?> facts)
 {
  var map=ReplayPacks.MapFor("Rook")!;if(map.Layer("mra") is not { } layer)return;
  using var doc=JsonDocument.Parse(File.ReadAllBytes(layer.Path));var paired=doc.RootElement.GetProperty("Bindings").EnumerateArray().Where(b=>b.TryGetProperty("MraParameter",out _)).Select(b=>b.Clone()).ToArray();
  if(paired.Length==0)return;
  var set=SourceMraBindings.Load(map);
  Check(set.FileByMaterial.Count==layer.Count(-1)&&paired.All(b=>set.FileByMaterial[b.GetProperty("Material").GetString()!]==b.GetProperty("MraFile").GetString()),$"Rook MRA: {paired.Length} two-layer blend materials use the MRA of their PM_Diffuse layer ({set.FileByMaterial.Count} bindings load)");
  facts["RookPairedMra"]=paired.Select(b=>new{Material=b.GetProperty("Material").GetString(),Parameter=b.GetProperty("MraParameter").GetString(),File=b.GetProperty("MraFile").GetString(),From=b.GetProperty("PairedFrom").GetString()}).ToArray();
  // tamper: name the other layer's MRA parameter for the first paired binding (its diffuse is not PM_Diffuse)
  var first=paired[0];var other=first.GetProperty("MraParameter").GetString()=="MRA A"?"MRA B":"MRA A";var dir=Path.Combine(root,"tampered-mra");Directory.CreateDirectory(dir);
  foreach(var f in new[]{first.GetProperty("MaterialFile").GetString()!,first.GetProperty("MraFile").GetString()!})File.Copy(Path.Combine(layer.Folder,f),Path.Combine(dir,f));
  var bad=JsonSerializer.Deserialize<Dictionary<string,JsonElement>>(first.GetRawText())!;bad["MraParameter"]=JsonSerializer.SerializeToElement(other);
  var manifest=Path.Combine(dir,"source-mra-bindings.json");File.WriteAllText(manifest,JsonSerializer.Serialize(new{SceneSha256=map.SceneSha256,Bindings=new[]{bad}}));
  var tampered=new MapPack{Codename="RookTamperedMra",Name="tampered",BuiltIn=false,Placeholder=false,ScenePath=map.ScenePath,SceneSha256=map.SceneSha256,Root=dir,
   Layers=JsonSerializer.SerializeToElement(new Dictionary<string,object>{["mra"]=new{file="source-mra-bindings.json",sha256=ProjectSession.Hash(manifest),count=1}})};
  var refused=false;try{SourceMraBindings.Load(tampered);}catch(InvalidDataException e){refused=e.Message.Contains("no longer meets the rule",StringComparison.Ordinal);}
  Check(refused,"An MRA binding that names a layer whose diffuse is not the MI's PM_Diffuse is refused");
 }
 static ReplayPack Copy(ReplayPack p,string? matchSha=null,double? eye=-1,int? kills=null)=>new()
 {
  Id=p.Id,Title=p.Title,ReplaySha256=p.ReplaySha256,ReplayBytes=p.ReplayBytes,Build=p.Build,DurationMs=p.DurationMs,MapCodename=p.MapCodename,MapName=p.MapName,ReplayPath=p.ReplayPath,BuiltIn=false,Root=p.Root,
  RecordingGuid=p.RecordingGuid,RecordingBasis=p.RecordingBasis,EyeOffsetCm=eye==-1?p.EyeOffsetCm:eye,PovFov=p.PovFov,ConventionBasis=p.ConventionBasis,MatchDirectory=p.MatchDirectory,MatchDataSha256=matchSha??p.MatchDataSha256,
  TracksSha256=p.TracksSha256,GunfireSha256=p.GunfireSha256,ManifestSha256=p.ManifestSha256,Counts=kills is { } k?p.Counts with{Kills=k}:p.Counts,Abilities=p.Abilities,Cosmetics=p.Cosmetics,WeaponState=p.WeaponState,Absent=p.Absent
 };
 // Opens the studio for one replay off-screen, draws the shot camera over the most crowded alive moment and the recording player's POV.
 static async Task<object> StudioPass(string root,string name,CineProjectStore store,CineProjectSession session,string replayPath,Action<bool,string> Check,Func<Task>? opened)
 {
  var openClock=System.Diagnostics.Stopwatch.StartNew();var w=await StudioLauncher.CreateAsync(replayPath,store,session);
  w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left;w.Top=NativePlacement.Top;w.Width=1600;w.Height=930;w.Show();
  try
  {
   for(var i=0;i<1200&&w.Gpu.RenderCallbacks<2&&w.GpuFailure is null;i++)await Task.Delay(50);
   Check(w.GpuFailure is null&&w.Gpu.RenderCallbacks>=2,name+": the studio draws its first GPU frames");var openSeconds=openClock.Elapsed.TotalSeconds;if(opened is not null)await opened();
   var match=w.MatchForChecks;Check(ReferenceEquals(match,MatchData.LoadBundled())&&w.Replay.ReplaySha256==ReplayPacks.Active.ReplaySha256,name+": the studio uses the active replay's match data");
   // A new project's playhead and the Info text are derived from the replay; the first replay keeps 7:40 and its original text.
   var openedMs=w.TimeMs;var info=w.InfoText;var home=match.RecordingPlayer>=0?match.RecordingPlayer:0;
   if(w.Replay.BuiltIn)Check(openedMs==460000&&info==PearlInfoText,name+": a new project opens at 7:40 and the Info text is the original first-replay text");
   else Check(openedMs==match.Kills.First(k=>k.Killer==home&&k.Victim!=home).TimeMs-3000&&info.StartsWith($"Recorded data, whole match (0:00–{TimelineInk.Clock(match.DurationMs)}): {match.Rounds.Count} rounds, 10 players, {match.Kills.Count} kills (1 self-kill).",StringComparison.Ordinal)&&!info.Contains("Miks",StringComparison.Ordinal)&&!info.Contains("Iso's",StringComparison.Ordinal)&&!info.Contains("B Site",StringComparison.Ordinal)&&info.Contains("Recording player: "+match.Players[home].Label,StringComparison.Ordinal),name+": a new project opens 3 s before the recording player's first kill; the Info text is derived (rounds, kills, self-kill, roster, map, recording player)");
   Check(w.Gpu.PlayersEnabled,name+": recorded players are enabled on this map");
   if(w.Replay.BuiltIn)Check(!ReplayPacks.MapFor(w.Replay)!.Has("sky_dome")&&!w.Gpu.SkyDomeLoaded&&!w.Gpu.LastSkyDomeDrawn,name+": no sky dome layer; the sky stays the flat background (the recovered cubemap only lights)");
   var mapPack=ReplayPacks.MapFor(w.Replay)!;Check(w.Gpu.SourceScene.TriangleCount<=mapPack.TriangleCap&&(w.Replay.BuiltIn?mapPack.TriangleCap==GltfScene.DefaultTriangleCap:true),$"{name}: the scene ({w.Gpu.SourceScene.TriangleCount:N0} triangles) fits its map's importer cap ({mapPack.TriangleCap:N0}; Pitt keeps 3,200,000)");Check(w.Gpu.SourceScene.SourceSha256==mapPack.SceneSha256&&w.Gpu.WorldModels==(mapPack.Leaves??w.Gpu.WorldModels),$"{name}: the studio draws the replay's map pack scene ({mapPack.Name}, {w.Gpu.WorldModels} world models)");
   // the moment (1 s grid) with the most alive players, then a shot camera 9 m above their centroid looking down at them
   var (time,alive)=Enumerable.Range(1,(int)(match.DurationMs/1000)-1).Select(s=>(T:(long)s*1000,A:Enumerable.Range(0,10).Select(p=>match.Sample(p,(long)s*1000)).Where(x=>x is {Alive:true}&&!MatchData.OutsidePlayArea(x.Value.NativeRootCm)).Select(x=>x!.Value.NativeRootCm).ToArray())).Where(x=>x.A.Length>0).OrderByDescending(x=>x.A.Length).ThenBy(x=>x.T).First();
   var cx=alive.Average(p=>p.X);var cy=alive.Average(p=>p.Y);var cz=alive.Average(p=>p.Z);var near=alive.OrderBy(p=>Math.Pow(p.X-cx,2)+Math.Pow(p.Y-cy,2)).First();
   var camera=new CameraPose(near.X-650,near.Y-650,near.Z+420,Math.Atan2(650,650)*180/Math.PI,-24,0,75);
   w.SelectTab(0);w.SeekTo(time);w.SetFreePoseForChecks(camera);await Settle(w);
   var shot=Path.Combine(root,name+"-shot-camera.png");await DollyVerification.CaptureAsync(w,shot);var bodies=w.Gpu.LastPlayerBodiesDrawn;
   Check(File.Exists(shot)&&bodies>0,name+": shot camera over recorded players draws player bodies");
   // a lit map: the same view's layer shares (mean sRGB with the sky-cubemap reflections, MRA or lightmaps off, and the Material view)
   Dictionary<string,double[]>? viewMeans=null;
   if(!w.Replay.BuiltIn&&!mapPack.Placeholder&&mapPack.HasSourceLighting)
   {
    var litView=await Grab(w);viewMeans=new(){["lit"]=MeanRgb(litView.Px)};SavePng(litView.Px,litView.W,litView.H,Path.Combine(root,name+"-shot-lit.png"));
    foreach(var layer in new[]{"MVM_SOURCE_IBL_OFF","MVM_SOURCE_MRA_OFF","MVM_SOURCE_LIGHTMAPS_OFF"}){var c=await Grab(w,layer,"1");viewMeans[layer]=MeanRgb(c.Px);SavePng(c.Px,c.W,c.H,Path.Combine(root,$"{name}-shot-{layer[11..].ToLowerInvariant()}.png"));}
    w.SetViewportMode(ViewportDisplayMode.Material);var mat=await Grab(w);viewMeans["material"]=MeanRgb(mat.Px);SavePng(mat.Px,mat.W,mat.H,Path.Combine(root,name+"-shot-material.png"));w.SetViewportMode(ViewportDisplayMode.Lit);await Settle(w);
   }
   // playback over the same view for 4 s (off-screen; the frame rate shares the GPU with the desktop and is a measurement, not a target)
   var startMs=w.TimeMs;var startFrames=w.Gpu.RenderCallbacks;var playClock=System.Diagnostics.Stopwatch.StartNew();w.TogglePlay();await Task.Delay(4000);w.StopPlayback();
   var played=new{FromMs=startMs,ToMs=w.TimeMs,Frames=w.Gpu.RenderCallbacks-startFrames,Seconds=Math.Round(playClock.Elapsed.TotalSeconds,2),Fps=Math.Round((w.Gpu.RenderCallbacks-startFrames)/playClock.Elapsed.TotalSeconds,1)};
   Check(!w.IsPlaying&&played.ToMs-played.FromMs>=1000&&played.Frames>=8,$"{name}: playback advances the replay and redraws ({played.Frames} frames in {played.Seconds} s, {played.ToMs-played.FromMs} ms of replay)");w.SeekTo(time);await Settle(w);
   // A real (non-placeholder) map of another replay: a high overview of the same moment, so the built map is visible around the players.
   string? overview=null;
   if(!w.Replay.BuiltIn&&!mapPack.Placeholder){w.SetFreePoseForChecks(new CameraPose(cx-2600,cy-2600,cz+2400,45,-32,0,80));await Settle(w);overview=Path.Combine(root,name+"-map-overview.png");await DollyVerification.CaptureAsync(w,overview);Check(File.Exists(overview)&&w.Gpu.LastWorldDrawn>0,name+": map overview draws the map pack's world");}
   // A real map with recovered lighting (Corrode with the Rook pack's mapkit layers): lighting, fight, ability and Rendered checks.
   var render=!w.Replay.BuiltIn&&!mapPack.Placeholder&&mapPack.HasSourceLighting?await CorrodeRenderPass(root,name,w,match,mapPack,Check):null;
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
    frame?.Equipment,frame?.MotionEvidence,Render=render,ShotLayerMeans=viewMeans,Playback=played,OpenSeconds=Math.Round(openSeconds,1),PeakWorkingSetMiB=System.Diagnostics.Process.GetCurrentProcess().PeakWorkingSet64>>20,SceneSha256=w.Gpu.SourceScene.SourceSha256,WorldModels=w.Gpu.WorldModels,w.Gpu.LastWorldDrawn,w.Gpu.SourceScene.TriangleCount,mapPack.TriangleCap,Map=mapPack.Name,mapPack.Placeholder,Overview=overview is null?null:Path.GetFileName(overview),w.Gpu.SourceSunEnabled,w.Gpu.SourceLightmapsEnabled,ReplayInfo=w.ReplayInfoText,Screenshots=new[]{Path.GetFileName(shot),Path.GetFileName(pov)}};
  }
  finally{w.AbortOpen();await Task.Delay(300);}
 }
 static CameraPose LookAt(Point3D from,Point3D to,double fov){var d=to-from;return new(from.X,from.Y,from.Z,Math.Atan2(d.X,d.Y)*180/Math.PI,Math.Atan2(d.Z,Math.Sqrt(d.X*d.X+d.Y*d.Y))*180/Math.PI,0,fov);}
 static void SavePng(byte[] px,int width,int height,string file){var image=System.Windows.Media.Imaging.BitmapSource.Create(width,height,96,96,System.Windows.Media.PixelFormats.Bgra32,null,px,width*4);image.Freeze();var png=new System.Windows.Media.Imaging.PngBitmapEncoder();png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));NativeStage.WriteAtomicFile(file,png.Save);}
 static double Luma(byte[] px,int i)=>.0722*px[i]+.7152*px[i+1]+.2126*px[i+2];
 static bool Differs(byte[] a,byte[] b,int i)=>Math.Abs(a[i]-b[i])+Math.Abs(a[i+1]-b[i+1])+Math.Abs(a[i+2]-b[i+2])>6;
 static double[] MeanRgb(byte[] px){double r=0,g=0,bl=0;for(var i=0;i<px.Length;i+=4){bl+=px[i];g+=px[i+1];r+=px[i+2];}var n=Math.Max(1,px.Length/4);return[Math.Round(r/n,1),Math.Round(g/n,1),Math.Round(bl/n,1)];}
 static double MeanLuma(byte[] px){var s=0.0;for(var i=0;i<px.Length;i+=4)s+=Luma(px,i);return s/Math.Max(1,px.Length/4);}
 static async Task<(byte[] Px,int W,int H)> Grab(StudioWindow w,string? env=null,string? value=null)
 {
  if(env is not null)Environment.SetEnvironmentVariable(env,value);
  try{await Settle(w);var c=await w.Gpu.CaptureGpuPixelsAsync().WaitAsync(TimeSpan.FromSeconds(30));return(c.Pixels,c.Width,c.Height);}finally{if(env is not null)Environment.SetEnvironmentVariable(env,null);}
 }
 // Corrode render checks (integration pass). Lighting: with the Rook pack's lightmaps on, the lit world differs from lightmaps-off over most
 // world pixels, and the lightmap-only view (MVM_LIGHTMAP_DEBUG=1: constant grey albedo) spreads between baked shade and sun. A fight (the
 // recording player's first kill), a recorded ability actor the shared VFX bundle resolves, the recording player's POV in that fight and
 // Rendered shading (progressive path trace with the pack's sun, sky, lamps and emissive) are captured for review.
 static async Task<object> CorrodeRenderPass(string root,string name,StudioWindow w,MatchData match,MapPack map,Action<bool,string> Check)
 {
  var facts=new Dictionary<string,object?>();
  Check(map.Has("lightmaps")&&w.Gpu.SourceSunEnabled&&w.Gpu.SourceLightmapsEnabled&&w.Gpu.LightmappedWorldModels>0&&w.Gpu.VolumeSamples>0,$"{name}: the map pack's sun, baked lightmaps ({w.Gpu.LightmappedWorldModels:N0} lightmapped world models, atlas {w.Gpu.LightmapAtlasSize.Width}x{w.Gpu.LightmapAtlasSize.Height}) and light volume ({w.Gpu.VolumeSamples:N0} samples) are on");
  facts["Layers"]=new{w.Gpu.LightmappedWorldModels,Atlas=new{w.Gpu.LightmapAtlasSize.Width,w.Gpu.LightmapAtlasSize.Height},w.Gpu.LightmapTextures,w.Gpu.VolumeSamples,w.Gpu.SourceVolumeEnabled};
  // ---- a fight: the recording player's first kill (else the first kill), over the killer's shoulder (the killer had a line of fire), 0.4 s before the kill
  var home=match.RecordingPlayer>=0?match.RecordingPlayer:0;var kill=match.Kills.FirstOrDefault(k=>k.Killer==home&&k.Victim!=home)??match.Kills.First(k=>k.Killer!=k.Victim);var t=kill.TimeMs-400;
  var a=match.Sample(kill.Killer,t)!.Value.NativeRootCm;var b=match.Sample(kill.Victim,t) is {Alive:true} v?v.NativeRootCm:a;
  var dir=new Vector3D(b.X-a.X,b.Y-a.Y,0);if(dir.Length<1)dir=new Vector3D(1,0,0);dir.Normalize();var side=new Vector3D(-dir.Y,dir.X,0);
  var fightPose=LookAt(a-dir*240+side*70+new Vector3D(0,0,210),b+new Vector3D(0,0,70),70);
  w.SelectTab(0);w.SeekTo(t);w.SetFreePoseForChecks(fightPose);
  var lit=await Grab(w);var bodies=w.Gpu.LastPlayerBodiesDrawn;var lightmapped=w.Gpu.LastLightmappedModelsDrawn;var drawn=w.Gpu.LastWorldDrawn;
  var fight=Path.Combine(root,name+"-fight.png");await DollyVerification.CaptureAsync(w,fight);SavePng(lit.Px,lit.W,lit.H,Path.Combine(root,name+"-fight-lit.png"));
  var exported=await w.Gpu.CaptureExportFrameAsync(w.Current!,1280,720,CancellationToken.None,false).WaitAsync(TimeSpan.FromSeconds(60));SavePng(exported,1280,720,Path.Combine(root,name+"-fight-export-1280x720.png"));
  Check(exported.Length==1280*720*4&&MeanLuma(exported)>20,$"{name}: the raster export path (the Render dialog's frames) renders the lit map at 1280x720 (mean luma {MeanLuma(exported):F0})");
  Check(bodies>=2&&lightmapped>0,$"{name}: a fight (kill at {TimelineInk.Clock(kill.TimeMs)}) draws killer and victim bodies on the lightmapped world ({bodies} bodies, {lightmapped:N0} lightmapped of {drawn:N0} world models drawn)");
  var debug=await Grab(w,"MVM_LIGHTMAP_DEBUG","1");var off=await Grab(w,"MVM_SOURCE_LIGHTMAPS_OFF","1");w.SetViewportMode(ViewportDisplayMode.Material);var material=await Grab(w);w.SetViewportMode(ViewportDisplayMode.Lit);await Settle(w);
  // each recovered layer's share of the fight view (mean sRGB of the whole view with that layer off; diagnostic, not a pass/fail rule)
  var contributions=new Dictionary<string,double[]>{["lit"]=MeanRgb(lit.Px),["lightmaps_off"]=MeanRgb(off.Px),["material"]=MeanRgb(material.Px)};
  foreach(var layer in new[]{"MVM_SOURCE_IBL_OFF","MVM_SOURCE_MRA_OFF","MVM_SOURCE_FOG_OFF","MVM_SOURCE_VOLUME_OFF"}){var c=await Grab(w,layer,"1");contributions[layer]=MeanRgb(c.Px);SavePng(c.Px,c.W,c.H,Path.Combine(root,$"{name}-fight-{layer[11..].ToLowerInvariant()}.png"));}
  facts["LayerMeans"]=contributions;
  SavePng(debug.Px,debug.W,debug.H,Path.Combine(root,name+"-fight-lightmap-only.png"));SavePng(off.Px,off.W,off.H,Path.Combine(root,name+"-fight-lightmaps-off.png"));SavePng(material.Px,material.W,material.H,Path.Combine(root,name+"-fight-material.png"));
  // world pixels the bake changes (lit differs from lightmaps-off), and their spread in the lightmap-only view
  var changed=new List<double>();var total=lit.Px.Length/4;for(var i=0;i<lit.Px.Length;i+=4)if(Differs(lit.Px,off.Px,i))changed.Add(Luma(debug.Px,i));changed.Sort();
  double Pct(double q)=>changed.Count==0?0:changed[(int)Math.Min(changed.Count-1,q*changed.Count)];var levels=changed.Select(x=>(int)x).Distinct().Count();
  facts["Fight"]=new{kill.TimeMs,Killer=match.Players[kill.Killer].Label,Victim=match.Players[kill.Victim].Label,kill.Weapon,Bodies=bodies,LightmappedDrawn=lightmapped,WorldDrawn=drawn,
   BakeChangedFraction=changed.Count/(double)total,LightmapOnlyLuma=new{P05=Pct(.05),P25=Pct(.25),P50=Pct(.5),P75=Pct(.75),P95=Pct(.95),Levels=levels},
   MeanLuma=new{Lit=MeanLuma(lit.Px),LightmapsOff=MeanLuma(off.Px),LightmapOnly=MeanLuma(debug.Px),Material=MeanLuma(material.Px)},Pose=fightPose,Shots=new[]{Path.GetFileName(fight),name+"-fight-lit.png",name+"-fight-lightmap-only.png",name+"-fight-lightmaps-off.png",name+"-fight-material.png"}};
  Check(changed.Count>total/5&&Pct(.95)>=Pct(.05)*1.6+4&&levels>=48,$"{name}: lighting is not flat: the bake changes {changed.Count*100.0/total:F0}% of the fight view and the lightmap-only view spans luma {Pct(.05):F0}..{Pct(.95):F0} ({levels} levels)");
  // ---- a recorded ability actor the shared native VFX bundle resolves, seen from about 5 m
  if(NativeVfx.Available&&AbilityData.Available)
  {
   var vfx=NativeVfx.LoadBundled();var abilities=AbilityData.LoadBundled();
   // a long-lived actor with an alive player 3..15 m away at that moment: the camera sits 1.9 m above that player (recorded walkable space)
   long At(AbilityData.Object o)=>o.StartMs+Math.Min(1000,(o.EndMsExclusive-o.StartMs)/2);
   Point3D? Near(AbilityData.Object o){var at=At(o);return Enumerable.Range(0,match.Players.Count).Select(p=>match.Sample(p,at)).Where(x=>x is {Alive:true}).Select(x=>x!.Value.NativeRootCm).Where(r=>(r-o.LocationCm).Length is >300 and <1500).OrderBy(r=>(r-o.LocationCm).Length).Cast<Point3D?>().FirstOrDefault();}
   var actor=abilities.WorldObjects.Where(o=>o.Kind is "world_object" or "ability_pawn"&&o.EndMsExclusive-o.StartMs>=1500&&vfx.ActorFor(o.ClassPath) is {Components.Length:>0}&&!MatchData.OutsidePlayArea(o.LocationCm)&&Near(o) is not null).OrderByDescending(o=>o.EndMsExclusive-o.StartMs).ThenBy(o=>o.StartMs).FirstOrDefault();
   if(actor is not null)
   {
    var at=At(actor);var target=actor.LocationCm+new Vector3D(0,0,40);w.SeekTo(at);w.SetFreePoseForChecks(LookAt(Near(actor)!.Value+new Vector3D(0,0,190),target,75));await Settle(w);await Settle(w);
    var parts=w.Gpu.LastNativeVfxParts;var sources=w.Gpu.LastNativeVfxSources.Distinct().Take(12).ToArray();var shot=Path.Combine(root,name+"-ability.png");await DollyVerification.CaptureAsync(w,shot);
    var owner=match.IndexOfGuid(actor.ContextCharacterGuid);
    facts["Ability"]=new{actor.ClassPath,actor.Kind,actor.StartMs,actor.EndMsExclusive,TimeMs=at,Owner=owner>=0?match.Players[owner].Label:"unowned",Parts=parts,Sources=sources,Shot=Path.GetFileName(shot)};
    Check(parts>0,$"{name}: a recorded ability actor ({actor.ClassPath.Split('/').Last()}) is drawn from the native VFX bundle ({parts} parts)");
   }
   else facts["Ability"]="no long-lived recorded ability actor resolves in the shared VFX bundle";
  }
  // ---- the recording player's POV in that fight
  w.SelectTab(1);w.SelectPlayer(home);w.SeekTo(t);await Settle(w);var f=w.Current;var pov=Path.Combine(root,name+"-fight-pov.png");await DollyVerification.CaptureAsync(w,pov);
  Check(f is {Pov:not PovKind.None}&&f.Player==home,$"{name}: the recording player's POV in the fight is shown ({f?.Equipment})");facts["FightPov"]=new{f?.Equipment,f?.FirstPersonWeapon,Shot=Path.GetFileName(pov)};
  // ---- Rendered shading: progressive path trace of the fight view (sun, sky, lamps and emissive from the map pack)
  w.SelectTab(0);w.SeekTo(t);w.SetFreePoseForChecks(fightPose);await Settle(w);
  var samples=StudioWindow.ViewportTraceSamples;StudioWindow.ViewportTraceSamples=64;var clock=System.Diagnostics.Stopwatch.StartNew();Exception? traceError=null;void Failed(Exception e)=>traceError=e;w.Gpu.ViewportTraceFailed+=Failed;
  try
  {
   w.SetViewportMode(ViewportDisplayMode.Rendered);w.RestartViewportTraceForChecks();Check(w.Gpu.ViewportTraceActive,$"{name}: Rendered shading starts a progressive trace on this map");
   for(var i=0;i<4800&&!w.Gpu.ViewportTraceDone&&w.GpuFailure is null&&traceError is null;i++)await Task.Delay(50);await Settle(w);if(traceError is not null)throw new InvalidDataException("Failed: Rendered shading on "+name+": "+traceError.Message);
   var traced=await w.Gpu.CaptureGpuPixelsAsync().WaitAsync(TimeSpan.FromSeconds(30));var rendered=Path.Combine(root,name+"-fight-rendered.png");await DollyVerification.CaptureAsync(w,rendered);SavePng(traced.Pixels,traced.Width,traced.Height,Path.Combine(root,name+"-fight-rendered-viewport.png"));
   var differ=0;for(var i=0;i<traced.Pixels.Length;i+=4)if(Differs(traced.Pixels,lit.Px,i))differ++;
   facts["Rendered"]=new{Samples=StudioWindow.ViewportTraceSamples,w.Gpu.ViewportTraceDone,w.Gpu.ViewportTraceShown,Seconds=clock.Elapsed.TotalSeconds,w.Gpu.TraceTriangles,w.Gpu.TraceBvhNodes,w.Gpu.TraceBuildMs,DifferFromLit=differ,MeanLuma=MeanLuma(traced.Pixels),Shots=new[]{Path.GetFileName(rendered),name+"-fight-rendered-viewport.png"}};
   Check(w.GpuFailure is null&&w.Gpu.ViewportTraceDone&&w.Gpu.ViewportTraceShown>=2&&differ>total/20,$"{name}: Rendered shading path-traces the map with its pack's lighting ({StudioWindow.ViewportTraceSamples} samples in {clock.Elapsed.TotalSeconds:F0} s, {w.Gpu.TraceTriangles:N0} triangles)");
   // the path-traced export path (Render dialog "High": 256 samples, denoised) at 960x540 for the same frame
   var exportClock=System.Diagnostics.Stopwatch.StartNew();var tracedExport=await w.Gpu.CapturePathTracedFrameAsync(w.Current!,960,540,256,viewmodel:false).WaitAsync(TimeSpan.FromMinutes(4));SavePng(tracedExport,960,540,Path.Combine(root,name+"-fight-traced-256spp.png"));
   facts["TracedExport"]=new{Width=960,Height=540,Samples=256,Seconds=Math.Round(exportClock.Elapsed.TotalSeconds,1),Denoised=Environment.GetEnvironmentVariable("MVM_TRACE_DENOISE")!="0",MeanLuma=MeanLuma(tracedExport),Shot=name+"-fight-traced-256spp.png"};
   Check(tracedExport.Length==960*540*4&&MeanLuma(tracedExport)>20,$"{name}: a path-traced export frame (960x540, 256 samples) renders the lit map in {exportClock.Elapsed.TotalSeconds:F0} s");
  }
  finally{w.Gpu.ViewportTraceFailed-=Failed;w.SetViewportMode(ViewportDisplayMode.Lit);StudioWindow.ViewportTraceSamples=samples;await Settle(w);}
  if(map.Has("sky_dome"))facts["SkyDome"]=await SkyDomePass(root,name,w,map,a,t,Check);
  return facts;
 }
 // --capture-map-views <new-dir> <replay pack id or SHA-256 prefix> <ms> [x,y,z,yaw,pitch,fov ...] (visual review of a map pack): opens the
 // studio off-screen on that replay in a sandbox project and writes, per camera, the Lit viewport, Lit with MVM_SKY_DOME_OFF, the Material
 // view and the raster export (1280x720); with MVM_CAPTURE_TRACED_SPP=<n> also a path-traced export (960x540, n samples). The first
 // camera is captured with the whole studio window too. Without cameras: the opening shot camera. views.json lists every file and mean.
 public static async Task CaptureViewsAsync(string root,string replay,long timeMs,IReadOnlyList<string> poses)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Map view capture output must be new.");if(!NativePlacement.Offscreen)throw new InvalidOperationException("Run with MVM_OFFSCREEN=1.");
  Directory.CreateDirectory(root);var pack=ReplayPacks.All.FirstOrDefault(p=>p.Id==replay||p.ReplaySha256.StartsWith(replay,StringComparison.OrdinalIgnoreCase))??throw new InvalidDataException("No replay pack "+replay);
  ReplayPacks.Activate(pack);var sandbox=Path.Combine(root,"sandbox");var store=new CineProjectStore(Path.Combine(sandbox,"Projects"),Path.Combine(sandbox,"recent-projects.json"));Keybinds.StorageFolder=Path.Combine(sandbox,"keybinds");
  RenderSettings.OutputFolder=Path.Combine(sandbox,"renders");RenderSettings.OpenFolderWhenDone=false;var session=StudioStartup.CreateProject(store,store.ProjectsFolder,"Map views",pack.ReplayPath);
  var w=await StudioLauncher.CreateAsync(pack.ReplayPath,store,session);w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left;w.Top=NativePlacement.Top;w.Width=1600;w.Height=930;w.Show();
  var views=new List<object>();
  try
  {
   for(var i=0;i<1200&&w.Gpu.RenderCallbacks<2&&w.GpuFailure is null;i++)await Task.Delay(50);if(w.GpuFailure is not null||w.Gpu.RenderCallbacks<2)throw new InvalidOperationException("The studio drew no GPU frames.");
   w.SelectTab(0);w.SeekTo(timeMs);await Settle(w);var inv=System.Globalization.CultureInfo.InvariantCulture;
   var cameras=poses.Count>0?poses.Select(p=>p.Split(',').Select(x=>double.Parse(x,inv)).ToArray()).Select(v=>v.Length==6?new CameraPose(v[0],v[1],v[2],v[3],v[4],0,v[5]):throw new FormatException("A camera is x,y,z,yaw,pitch,fov.")).ToArray():new[]{w.Current!.Camera};
   var spp=int.TryParse(Environment.GetEnvironmentVariable("MVM_CAPTURE_TRACED_SPP"),out var n)&&n>0?n:0;
   for(var k=0;k<cameras.Length;k++)
   {
    w.SelectTab(0);w.SeekTo(timeMs);w.SetFreePoseForChecks(cameras[k]);await Settle(w);string F(string s)=>Path.Combine(root,$"view{k}-{s}.png");
    if(k==0)await DollyVerification.CaptureAsync(w,F("studio"));
    var lit=await Grab(w);var domeDrawn=w.Gpu.LastSkyDomeDrawn;SavePng(lit.Px,lit.W,lit.H,F("lit"));var off=await Grab(w,"MVM_SKY_DOME_OFF","1");SavePng(off.Px,off.W,off.H,F("lit-sky-dome-off"));
    w.SetViewportMode(ViewportDisplayMode.Material);var mat=await Grab(w);SavePng(mat.Px,mat.W,mat.H,F("material"));w.SetViewportMode(ViewportDisplayMode.Lit);await Settle(w);
    var exported=await w.Gpu.CaptureExportFrameAsync(w.Current!,1280,720,CancellationToken.None,false).WaitAsync(TimeSpan.FromSeconds(60));SavePng(exported,1280,720,F("export-1280x720"));
    object? traced=null;
    if(spp>0){var clock=System.Diagnostics.Stopwatch.StartNew();var t=await w.Gpu.CapturePathTracedFrameAsync(w.Current!,960,540,spp,viewmodel:false).WaitAsync(TimeSpan.FromMinutes(10));SavePng(t,960,540,F($"traced-{spp}spp"));traced=new{Samples=spp,Seconds=Math.Round(clock.Elapsed.TotalSeconds,1),Mean=MeanRgb(t),SkyDomePixels=w.Gpu.LastSkyDomeBackgroundPixels};}
    var differ=0;for(var i=0;i<lit.Px.Length;i+=4)if(Differs(lit.Px,off.Px,i))differ++;
    views.Add(new{Camera=cameras[k],w.TimeMs,SkyDomeDrawn=domeDrawn,SkyDomePixels=differ,Lit=MeanRgb(lit.Px),SkyDomeOff=MeanRgb(off.Px),Material=MeanRgb(mat.Px),Export=MeanRgb(exported),Traced=traced,w.Gpu.LastPlayerBodiesDrawn,w.Gpu.LastWorldDrawn});
   }
  }
  finally
  {
   File.WriteAllText(Path.Combine(root,"views.json"),JsonSerializer.Serialize(new{Replay=pack.Id,Map=ReplayPacks.MapFor(pack)?.Name,TimeMs=timeMs,w.Gpu.SkyDomeLoaded,w.Gpu.SkyDomeTriangles,SkyDomeTexture=new{w.Gpu.SkyDomeTextureSize.Width,w.Gpu.SkyDomeTextureSize.Height},SkyDomeEmission=new[]{w.Gpu.SkyDomeEmission.R,w.Gpu.SkyDomeEmission.G,w.Gpu.SkyDomeEmission.B},Views=views},new JsonSerializerOptions{WriteIndented=true}));
   w.AbortOpen();await Task.Delay(300);
  }
 }
 // The map pack's sky dome (make_map_pack --sky-dome): loaded from the pack (mesh, full-resolution texture, emissive multiplier); a camera 25 m
 // above the fight aimed at the recorded sun sees the dome with its painted sun at the recorded sun direction (an independent check of the
 // dome's placement and texture orientation: the directional light and the painted sky are separate assets); the dome off restores the
 // flat background; the raster export and the path tracer (camera-miss background) both show it.
 static async Task<object> SkyDomePass(string root,string name,StudioWindow w,MapPack map,Point3D at,long time,Action<bool,string> Check)
 {
  var spec=map.Layers.GetProperty("sky_dome");var stated=spec.GetProperty("emissive_linear").EnumerateArray().Select(x=>(float)x.GetDouble()).ToArray();
  var statedTriangles=map.Layer("sky_dome","mesh")!.Int("triangles",-1)+(spec.TryGetProperty("additional",out var additional)?additional.EnumerateArray().Sum(part=>part.GetProperty("mesh").GetProperty("triangles").GetInt32()):0);
  Check(w.Gpu.SkyDomeLoaded&&w.Gpu.SkyDomeTriangles==statedTriangles&&w.Gpu.SkyDomeTextureSize==(map.Layer("sky_dome","texture")!.Int("width",-1),map.Layer("sky_dome","texture")!.Int("height",-1))&&new[]{w.Gpu.SkyDomeEmission.R,w.Gpu.SkyDomeEmission.G,w.Gpu.SkyDomeEmission.B}.SequenceEqual(stated),
   $"{name}: the map pack's sky dome loads ({w.Gpu.SkyDomeTriangles:N0} triangles, {w.Gpu.SkyDomeTextureSize.Width}x{w.Gpu.SkyDomeTextureSize.Height} source texture, emissive DiffuseColor x Brightness {stated[0]:F3}/{stated[1]:F3}/{stated[2]:F3})");
  var sun=SourceLighting.Load(map).SunDirectionNative;sun.Normalize();var eye=at+new Vector3D(0,0,2500);var pose=LookAt(eye,eye-sun*1000,90);
  w.SelectTab(0);w.SeekTo(time);w.SetFreePoseForChecks(pose);var lit=await Grab(w);var drawn=w.Gpu.LastSkyDomeDrawn;var off=await Grab(w,"MVM_SKY_DOME_OFF","1");
  SavePng(lit.Px,lit.W,lit.H,Path.Combine(root,name+"-sky-dome-sun.png"));SavePng(off.Px,off.W,off.H,Path.Combine(root,name+"-sky-dome-off.png"));
  var total=lit.Px.Length/4;var changed=0;for(var i=0;i<lit.Px.Length;i+=4)if(Differs(lit.Px,off.Px,i))changed++;
  // the painted sun: centroid of the brightest 0.2% of the view, as an angle from the view axis
  var lumas=new double[total];for(var i=0;i<total;i++)lumas[i]=Luma(lit.Px,i*4);var cut=lumas.OrderByDescending(x=>x).ElementAt(Math.Max(0,total/500-1));
  double sx=0,sy=0;var count=0;for(var i=0;i<total;i++)if(lumas[i]>=cut){sx+=i%lit.W;sy+=i/lit.W;count++;}sx/=count;sy/=count;
  var tanH=Math.Tan(pose.Fov*Math.PI/360);var tanV=tanH*lit.H/lit.W;var u=(sx+.5)/lit.W*2-1;var v=(sy+.5)/lit.H*2-1;var offAxis=Math.Atan(Math.Sqrt(u*u*tanH*tanH+v*v*tanV*tanV))*180/Math.PI;
  Check(drawn&&changed>total*9/10&&offAxis<3,$"{name}: looking at the recorded sun, the sky dome fills the view ({changed*100.0/total:F0}% of pixels differ from the flat background) and its painted sun lies {offAxis:F1} degrees from the recorded sun direction");
  var exported=await w.Gpu.CaptureExportFrameAsync(w.Current!,1280,720,CancellationToken.None,false).WaitAsync(TimeSpan.FromSeconds(60));SavePng(exported,1280,720,Path.Combine(root,name+"-sky-dome-export-1280x720.png"));
  var traced=await w.Gpu.CapturePathTracedFrameAsync(w.Current!,480,270,16,viewmodel:false).WaitAsync(TimeSpan.FromMinutes(4));var tracedPixels=w.Gpu.LastSkyDomeBackgroundPixels;
  Environment.SetEnvironmentVariable("MVM_SKY_DOME_OFF","1");byte[] tracedOff;try{tracedOff=await w.Gpu.CapturePathTracedFrameAsync(w.Current!,480,270,16,viewmodel:false).WaitAsync(TimeSpan.FromMinutes(4));}finally{Environment.SetEnvironmentVariable("MVM_SKY_DOME_OFF",null);}
  SavePng(traced,480,270,Path.Combine(root,name+"-sky-dome-traced-16spp.png"));SavePng(tracedOff,480,270,Path.Combine(root,name+"-sky-dome-traced-off-16spp.png"));
  Environment.SetEnvironmentVariable("MVM_SKY_DOME_OFF","1");byte[] exportedOff;try{exportedOff=await w.Gpu.CaptureExportFrameAsync(w.Current!,1280,720,CancellationToken.None,false).WaitAsync(TimeSpan.FromSeconds(60));}finally{Environment.SetEnvironmentVariable("MVM_SKY_DOME_OFF",null);}
  int Changed(byte[] x,byte[] y){var c=0;for(var i=0;i<x.Length;i+=4)if(Differs(x,y,i))c++;return c;}
  var exportedChanged=Changed(exported,exportedOff);var exportedTotal=exported.Length/4;var tracedChanged=Changed(traced,tracedOff);var tracedTotal=traced.Length/4;
  Check(exportedChanged>exportedTotal*9/10&&tracedPixels>tracedTotal*9/10&&tracedChanged>tracedTotal/2,$"{name}: the raster export ({exportedChanged*100.0/exportedTotal:F0}% of pixels) and the path tracer ({tracedChanged*100.0/tracedTotal:F0}%) show the sky dome too");
  await Settle(w);
  return new{Pose=pose,SunDirectionNative=new[]{sun.X,sun.Y,sun.Z},SunCentroidPx=new[]{Math.Round(sx,1),Math.Round(sy,1)},SunOffAxisDeg=Math.Round(offAxis,2),ChangedFraction=changed/(double)total,ExportChangedFraction=exportedChanged/(double)exportedTotal,TracedBackgroundPixels=tracedPixels,TracedChangedFraction=tracedChanged/(double)tracedTotal,
   Emission=stated,Shots=new[]{name+"-sky-dome-sun.png",name+"-sky-dome-off.png",name+"-sky-dome-export-1280x720.png",name+"-sky-dome-traced-16spp.png",name+"-sky-dome-traced-off-16spp.png"}};
 }
 // The Info text of the first replay before multi-replay support (StudioWindow.ShowInfo at a19fb4b), with its fixed counts.
 static string PearlInfoText=>$"Recorded data, whole match (0:00–{TimelineInk.Clock(1016006)}): 9 rounds, 10 players, 70 kills.\n\n"+
  "Player camera follows recorded aim, equipment, firing, reload and zoom states. Native rigs use the selected agent's own arms and the carried weapon's recorded skin, level and colour, including pickups. Animation blending, camera punch and some skin shaders remain reconstructed. Iso's ultimate hands and recorded world effects are supported; other ability effects remain incomplete. Dead players and gaps have no POV.\n\n"+
  "Shot camera: your own camera over recorded player positions, equipment and life events. Bodies use native locomotion, firing and death clips. Animation graph, phase, attachments and corpse lifetime are reconstructed.\n\n"+
  "Agent display names come from the recorded agent codenames; Miks is identified from the local cooked display-name string for Iris. Teams are inferred from spawn side and agree with every kill. Player names are not decoded. The crosshair is VALORANT's default (the player's own settings are not in the replay). Complex skin material effects, particle simulation and audio are incomplete. The map is a partial B Site extraction; paired native footage is still needed to assess exact visual parity.";
 static async Task Settle(StudioWindow w){var start=w.Gpu.RenderCallbacks;w.Gpu.Invalidate();for(var i=0;i<200&&w.Gpu.RenderCallbacks<start+3;i++)await Task.Delay(30);await Task.Delay(300);}
}
