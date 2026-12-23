using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

static class CinematicSkinsVerification
{
 internal static void Run(string output)
 {
  if(Directory.Exists(output))throw new IOException("Use a new skin verification directory.");Directory.CreateDirectory(output);var checks=new List<string>();
  void Check(bool ok,string text){if(!ok)throw new InvalidDataException(text);checks.Add(text);}
  void Reject(Action action,string text){try{action();}catch(InvalidDataException){checks.Add(text);return;}throw new InvalidDataException(text);}
  var catalog=CinematicSkinCatalog.All;Check(catalog.Count>=50&&catalog.Count(s=>s.Weapon=="Melee")>=10,"Recovered gun and knife catalogs are available");
  Check(catalog.Select(s=>s.Key).Distinct().Count()==catalog.Count,"Catalog skin identities are unique");
  var stock=new CinematicSkin("old-stock","Melee","Fan","Level 3","Standard",true){NativeMeleeTuple=("FAN","LV3","STANDARD")};
  var prepared=stock with{Key="melee:0011223344556677",ThirdPerson=false};
  var otherLevel=stock with{Key="level-one",NativeMeleeTuple=("FAN","LV1","STANDARD")};
  var otherColor=stock with{Key="blue",NativeMeleeTuple=("FAN","LV3","BLUE")};
  var legacy=stock with{Key="legacy-family-only",NativeMeleeTuple=null};
  var merged=CinematicSkinCatalog.IndexRows([stock,otherLevel,otherColor,legacy,prepared]);
  Check(merged.Rows.Count==4&&merged.Rows.Any(r=>r.Key==prepared.Key&&r.ThirdPerson)&&
   merged.Aliases.GetValueOrDefault(stock.Key)==prepared.Key&&merged.Aliases.GetValueOrDefault(prepared.Key[6..])==prepared.Key&&
   merged.ThirdPersonFallbacks.GetValueOrDefault(prepared.Key)==stock.Key,"Exact recorded tuples select the prepared appearance and retain the bundled third-person model");
  Check(new[]{otherLevel.Key,otherColor.Key,legacy.Key}.All(k=>merged.Rows.Any(r=>r.Key==k)&&!merged.Aliases.ContainsKey(k)),
   "Melee upgrades, chromas and incomplete legacy identities stay distinct");
  var knife=catalog.First(s=>s.Weapon=="Melee");var rifle=catalog.First(s=>s.Weapon=="AK");var options=new[]{knife,rifle};
  var frame=new ReplayFrame(460000,new(0,0,0,0,0,0,103),17,59,true,false,"verification",Equipment:"Melee",Player:0);
  Check(ReferenceEquals(CinematicSkins.Apply(frame,0,null,options),frame),"No override preserves the original frame instance");
  var originalSword=frame with{Equipment="MeleeOni2V3"};Check(ReferenceEquals(CinematicSkins.Apply(originalSword,0,null,options),originalSword),"Original recorder sword playback stays unchanged without an override");
  var selections=CinematicSkins.Set(null,0,"Melee",knife.Key);selections=CinematicSkins.Set(selections,0,"AK",rifle.Key);
  var changed=CinematicSkins.Apply(frame,0,selections,options);Check(changed.AuthoredCosmeticKey==knife.Key,"Chosen knife applies to this player's melee POV");
  Check((changed with{AuthoredCosmeticKey=null})==frame,"Skin choice does not change camera, ammo, weapon or event state");
  Check(CinematicSkins.Apply(frame,1,selections,options).AuthoredCosmeticKey is null,"Skin choices do not leak to another player");
  Check(CinematicSkins.Apply(frame with{Equipment="Vandal"},0,selections,options).AuthoredCosmeticKey==rifle.Key,"Weapon aliases select the correct per-class appearance");
  Check(CinematicSkins.Apply(frame with{Equipment="MeleeOni2V3"},0,selections,options).AuthoredCosmeticKey==knife.Key,"Original recorder knife clip also accepts an authored knife");
  Check(CinematicSkins.Apply(frame with{Equipment="Ability_Q_Test"},0,selections,options).AuthoredCosmeticKey is null,"Ability equipment is never replaced by a weapon skin");
  Check(CinematicSkins.Apply(frame with{Pov=PovKind.None},0,selections,options).AuthoredCosmeticKey is null,"Dead or absent POV does not add a weapon layer");
  Check(CinematicSkins.Apply(frame,0,[new(0,"Melee",rifle.Key)],options).AuthoredCosmeticKey is null,"A rifle skin cannot replace a knife");
  Check(CinematicSkins.Apply(frame,0,[new(0,"Melee","unavailable")],options).AuthoredCosmeticKey is null,"Missing saved assets fall back to recorded appearance");
  Check(CinematicSkins.Set(CinematicSkins.Set(null,0,"Melee",knife.Key),0,"Melee",null) is null,"Reset omits empty authored state");
  Reject(()=>CinematicSkins.Validate([new(0,"Melee",knife.Key),new(0,"Melee",knife.Key)]),"Duplicate player/weapon rows rejected");
  Reject(()=>CinematicSkins.Validate([new(-1,"Melee",knife.Key)]),"Invalid player rejected");Reject(()=>CinematicSkins.Validate([new(0,"not-a-weapon",knife.Key)]),"Invalid weapon rejected");Reject(()=>CinematicSkins.Validate([new(0,"Melee","../outside")]),"Project skin keys cannot contain file paths");
  var project=CineProject.CreateNew("Skin verification",new string('a',64),"verified.vrf");var before=CineProjectStore.Serialize(project);
  Check(!Encoding.UTF8.GetString(before).Contains("SkinOverrides",StringComparison.Ordinal),"Old projects omit untouched skin state");
  project.SkinOverrides=selections;var reopened=CineProjectStore.Parse(CineProjectStore.Serialize(project));Check(reopened.SkinOverrides!.SequenceEqual(selections!),"Player and weapon skin choices survive project save/reopen");
  reopened.SkinOverrides=[new(0,"Melee","unavailable")];var missing=CineProjectStore.Parse(CineProjectStore.Serialize(reopened));Check(missing.SkinOverrides![0].CosmeticKey=="unavailable","Unavailable saved choice is retained instead of silently deleted");
  project.SkinOverrides=null;Check(CineProjectStore.Serialize(project).SequenceEqual(before),"Clearing skin choices restores original project bytes");
  var captured=new ActorSettings {Weapon="Melee",Skin=knife.Key,EquipmentChanges=[new(100,"AK"),new(200,"Melee",knife.Key)]};
  var replacement=catalog.First(s=>s.Weapon=="Melee"&&s.Key!=knife.Key).Key;
  var edited=captured with{SkinOverrides=CinematicSkins.Set(null,0,"Melee",replacement)};
  Check(edited.EquippedAt(200).Skin==replacement&&edited.EquippedAt(100).Skin is null&&
   (edited with{SkinOverrides=null}).EquippedAt(200).Skin==knife.Key,"Actor skin follows recorded weapon switches and restores the original");
  var player=0;List<CineSkinOverride>? stored=null;var edits=0;CinematicSkinPanel? panel=null;
  panel=new(()=>player,()=>"Player "+player,()=>stored,(weapon,key)=>{stored=CinematicSkins.Set(stored,player,weapon,key);edits++;panel?.Sync();},()=>{stored=null;edits++;panel?.Sync();});
  panel.Sync();Check(edits==0,"Constructing and refreshing picker does not edit the project");
  var all=Walk(panel).OfType<FrameworkElement>().ToArray();Check(all.All(e=>string.IsNullOrEmpty(e.Name)||!e.Name.Any(char.IsWhiteSpace)),"Picker control names are valid WPF identifiers");
  foreach(var name in new[]{"CinematicSkinsSection","CinematicSkinSearch","CinematicSkinWeapon","CinematicSkinList","CinematicSkinChoice","CinematicSkinVariant","CinematicSkinStatus","CinematicSkinRecorded","CinematicSkinResetPlayer","CinematicSkinHint"})Check(all.Count(e=>e.Name==name)==1,"Browser control present once: "+name);
  (ToggleButton Button,CinematicSkinPanel.SkinRow Row)[] Rows()=>Walk(panel!).OfType<ToggleButton>().Where(b=>b.Tag is CinematicSkinPanel.SkinRow).Select(b=>(b,(CinematicSkinPanel.SkinRow)b.Tag)).ToArray();
  void Click(string skinWeapon,string skinName)=>Rows().First(r=>r.Row.Weapon==skinWeapon&&r.Row.Name==skinName).Button.RaiseEvent(new RoutedEventArgs(ToggleButton.ClickEvent));
  (ToggleButton Button,CinematicSkinPanel.SkinRow Row)[] Marked()=>Rows().Where(r=>r.Button.IsChecked==true).ToArray();
  var searchBox=all.OfType<TextBox>().Single(e=>e.Name=="CinematicSkinSearch");var weaponBox=all.OfType<ComboBox>().Single(e=>e.Name=="CinematicSkinWeapon");var variantBox=all.OfType<ComboBox>().Single(e=>e.Name=="CinematicSkinVariant");var statusText=all.OfType<TextBlock>().Single(e=>e.Name=="CinematicSkinStatus");var listPanel=all.OfType<StackPanel>().Single(e=>e.Name=="CinematicSkinChoice");
  var weaponCodes=catalog.Select(s=>s.Weapon).Distinct().ToArray();var skinGroups=catalog.GroupBy(s=>(s.Weapon,s.Name)).ToArray();
  Check(Rows().Count(r=>r.Row.Key is not null)==skinGroups.Length&&Rows().Count(r=>r.Row.Name==CinematicSkinPanel.Recorded)==weaponCodes.Length,"Browser lists every skin once plus one recorded row per weapon");
  Check(skinGroups.All(g=>Rows().Single(r=>r.Row.Weapon==g.Key.Weapon&&r.Row.Name==g.Key.Name).Row.Variants==g.Count()),"Each browser row shows its true variant count");
  Check(Marked().Length==weaponCodes.Length&&Marked().All(r=>r.Row.Name==CinematicSkinPanel.Recorded),"With no choices every weapon is marked recorded");
  var term=catalog.First(s=>s.Name.Length>3).Name[..4].ToUpperInvariant();searchBox.Text=term;Check(Rows().Length>0&&Rows().All(r=>r.Row.Name.Contains(term,StringComparison.OrdinalIgnoreCase)||CinematicSkins.WeaponName(r.Row.Weapon).Contains(term,StringComparison.OrdinalIgnoreCase)||catalog.Any(s=>s.Weapon==r.Row.Weapon&&s.Name==r.Row.Name&&s.Variant.Contains(term,StringComparison.OrdinalIgnoreCase))),"Search filters the browser, ignoring case");
  searchBox.Text=CinematicSkins.WeaponName(rifle.Weapon);Check(Rows().Any(r=>r.Row.Weapon==rifle.Weapon&&r.Row.Key is not null)&&Rows().Where(r=>r.Row.Key is not null).All(r=>r.Row.Weapon==rifle.Weapon||r.Row.Name.Contains(CinematicSkins.WeaponName(rifle.Weapon),StringComparison.OrdinalIgnoreCase)),"Search finds a weapon's skins by weapon name");
  searchBox.Text="zzznomatchzzz";Check(Rows().Length==0&&listPanel.Children.OfType<TextBlock>().Any(t=>t.Text==CinematicSkinPanel.NoMatches),"A search with no matches says so");searchBox.Text="";Check(Rows().Length==skinGroups.Length+weaponCodes.Length,"Clearing the search restores the full list");
  all.OfType<Button>().Single(e=>e.Name=="CinematicSkinKnives").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
  Check(Rows().All(r=>r.Row.Weapon=="Melee")&&Rows().Length>1,"Knives shortcut filters directly to melee choices");
  void FilterWeapon(string? code)=>weaponBox.SelectedItem=weaponBox.Items.Cast<CinematicSkinPanel.WeaponChoice>().First(w=>code is null?w.Code.Length==0:w.Code==code);
  FilterWeapon("Melee");Check(Rows().All(r=>r.Row.Weapon=="Melee")&&Rows().Length==skinGroups.Count(g=>g.Key.Weapon=="Melee")+1,"Weapon filter shows only that weapon");FilterWeapon(null);Check(Rows().Length==skinGroups.Length+weaponCodes.Length,"All weapons shows every group");
  Check(edits==0,"Searching and filtering do not edit the project");
  Click("Melee",knife.Name);Check(stored?.Single().CosmeticKey==catalog.First(s=>s.Weapon=="Melee"&&s.Name==knife.Name).Key,"Selecting a knife row in the real WPF browser authors its key");
  Check(Marked().Single(r=>r.Row.Weapon=="Melee").Row.Name==knife.Name&&Marked().Count(r=>r.Row.Name==CinematicSkinPanel.Recorded)==weaponCodes.Length-1,"Current selection is marked for that weapon only");Check(statusText.Text.Contains(knife.Name,StringComparison.Ordinal),"Status names the current selection");
  var clicked=edits;Click("Melee",knife.Name);Check(edits==clicked&&Marked().Single(r=>r.Row.Weapon=="Melee").Row.Name==knife.Name,"Clicking the marked row again changes nothing and keeps it marked");
  var multi=catalog.GroupBy(s=>(s.Weapon,s.Name)).FirstOrDefault(g=>g.Count()>1);if(multi is not null)
  {
   Click(multi.Key.Weapon,multi.Key.Name);var other=multi.Skip(1).First();Check(variantBox.IsEnabled&&variantBox.Items.Count==multi.Count(),"Variant choice lists the selected skin's variants");variantBox.SelectedItem=other;Check(stored!.Single(s=>s.Weapon==multi.Key.Weapon).CosmeticKey==other.Key,"Choosing a variant authors that variant's key");Check(Marked().Single(r=>r.Row.Weapon==multi.Key.Weapon).Row.Name==multi.Key.Name&&statusText.Text.Contains(other.Variant,StringComparison.Ordinal),"The row stays marked and the status names the variant");
   stored=CinematicSkins.Set(stored,player,multi.Key.Weapon,null);panel.Sync();
  }
  var povOnly=skinGroups.FirstOrDefault(g=>g.All(s=>!s.ThirdPerson))?.First();if(povOnly is not null)
  {
   var row=Rows().Single(r=>r.Row.Weapon==povOnly.Weapon&&r.Row.Name==povOnly.Name).Row;Check(!row.ThirdPerson&&CinematicSkinPanel.RowDetail(row).Contains(CinematicSkinPanel.PovOnly,StringComparison.Ordinal),"A skin with no third-person model is tagged in the browser");
   var saved=stored;Click(povOnly.Weapon,povOnly.Name);Check(statusText.Text.Contains("recorded look",StringComparison.Ordinal),"The status explains the third-person fallback");stored=saved;panel.Sync();
  }
  var withThird=skinGroups.First(g=>g.All(s=>s.ThirdPerson)).First();Click(withThird.Weapon,withThird.Name);Check(!statusText.Text.Contains("recorded look",StringComparison.Ordinal),"A skin with a third-person model does not show the fallback note");Check(all.OfType<TextBlock>().Single(e=>e.Name=="CinematicSkinHint").Text.Contains("world views",StringComparison.Ordinal),"The hint describes third-person behaviour");
  var beforeUndo=stored;var chosen=withThird.Name;stored=CinematicSkins.Set(stored,player,withThird.Weapon,null);panel.Sync();Check(Marked().Any(r=>r.Row.Weapon==withThird.Weapon&&r.Row.Name==CinematicSkinPanel.Recorded),"Removing a choice from outside (undo) updates the mark");stored=beforeUndo;panel.Sync();Check(Marked().Any(r=>r.Row.Weapon==withThird.Weapon&&r.Row.Name==chosen),"Restoring a choice from outside (redo) updates the mark");
  player=1;var total=edits;panel.Sync();Check(Marked().All(r=>r.Row.Name==CinematicSkinPanel.Recorded)&&edits==total,"Changing players refreshes choices without editing or leakage");
  stored=[new(1,"Melee","unavailable")];panel.Sync();Check(Marked().Single(r=>r.Row.Weapon=="Melee").Row.Name==CinematicSkinPanel.Missing,"Unavailable saved selection is marked, not hidden");
  Click("Melee",CinematicSkinPanel.Missing);Check(stored!.Single().CosmeticKey=="unavailable"&&statusText.Text.Contains("unavailable",StringComparison.Ordinal),"Unavailable saved selection is explained in the picker and clicking it keeps it");
  Click("Melee",knife.Name);Click("Melee",CinematicSkinPanel.Recorded);Check(stored is null,"The recorded row clears the choice");
  stored=[new(1,"Melee","unavailable")];panel.Sync();
  var reset=all.OfType<Button>().Single(e=>e.Name=="CinematicSkinRecorded");reset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Check(stored is null,"Use recorded clears the unavailable saved choice");
  stored=[new(1,"Melee",knife.Key),new(1,"AK",rifle.Key)];panel.Sync();all.OfType<Button>().Single(e=>e.Name=="CinematicSkinResetPlayer").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Check(stored is null&&Marked().All(r=>r.Row.Name==CinematicSkinPanel.Recorded),"Reset player restores every weapon's recorded mark");
  var baseFrame=frame with{Pov=PovKind.None};var listA=CinematicSkins.Set(null,0,"Melee",knife.Key);Check((baseFrame with{WorldSkins=listA})!=baseFrame&&(baseFrame with{WorldSkins=null})==baseFrame,"A changed skin choice is a different frame; no choice is the same frame");Check(CinematicSkins.Resolve(null,0,"Melee",options) is null&&CinematicSkins.Resolve(listA,1,"Melee",options) is null&&CinematicSkins.Resolve(listA,0,"AK",options) is null&&CinematicSkins.Resolve(listA,0,"Melee",options)==knife.Key,"Skin resolution is per player and weapon");
  // CPU-only native pose checks. They evaluate the same skinned models drawn by raster and traced POV rendering.
  PresentationBindings.Configure();var match=MatchData.LoadBundled();var rig=PovRigAnimation.LoadBundled();
  var poseFrame=frame with{PovCharacterGuid=match.Players[0].CharacterGuid};var poseRows=new List<object>();
  // Every skin on every agent's arms: a pose that leaves its bounds would stop the picture for that player.
  var broken=new List<string>();var seenArms=new HashSet<string>(StringComparer.Ordinal);
  foreach(var who in match.Players)
  {
   if(!seenArms.Add(who.AgentCodename))continue;
   foreach(var s in catalog){try{foreach(var second in new[]{0d,.4,.9})_=rig.Sample(CinematicSkins.Apply(poseFrame with{PovCharacterGuid=who.CharacterGuid,Equipment=s.Weapon},who.Index,[new(who.Index,s.Weapon,s.Key)]),"idle",second,true);}catch(InvalidDataException error){broken.Add($"{who.AgentCodename} {s.Weapon} {s.Name} {s.Variant} {s.Key}: {error.Message[..Math.Min(110,error.Message.Length)]}");}rig.ClearPoseCacheForChecks();}
  }
  File.WriteAllLines(output+".poses.txt",broken);Check(broken.Count==0,$"Every skin poses on every agent's arms ({broken.Count} fail: {string.Join(" | ",broken.Take(6))})");
  foreach(var choice in catalog.Where(s=>s.Weapon=="Melee").Concat(catalog.Where(s=>s.Weapon=="AK").Take(2)))
  {
   var source=poseFrame with{Equipment=choice.Weapon};var selected=CinematicSkins.Apply(source,0,[new(0,choice.Weapon,choice.Key)]);
   var posed=rig.Sample(selected,"idle",0,true)??throw new InvalidDataException("No authored pose for "+choice.Name);
   Check(posed.Info.CosmeticKey==choice.Key&&posed.Info.Weapon==choice.Weapon,"Native rig selected: "+choice.Name+" / "+choice.Key);
   var points=Points(posed.Model).ToArray();Check(points.Length>0&&points.All(p=>double.IsFinite(p.X)&&double.IsFinite(p.Y)&&double.IsFinite(p.Z)),"Finite native geometry: "+choice.Name+" / "+choice.Key);
   var hash=Signature(points);rig.ClearPoseCacheForChecks();_=rig.Sample(selected with{TimeMs=selected.TimeMs+137},"idle",.25,true);rig.ClearPoseCacheForChecks();var repeated=rig.Sample(selected,"idle",0,true)!.Value;
   Check(Signature(Points(repeated.Model))==hash,"Reverse seek retains authored pose: "+choice.Name+" / "+choice.Key);
   poseRows.Add(new{choice.Key,choice.Name,choice.Weapon,Vertices=points.Length,PoseSha256=hash,posed.Info.ArmClip,posed.Info.GunClip});
  }
  var sameAgent=match.Players.GroupBy(p=>p.AgentCodename).FirstOrDefault(g=>g.Count()>1);
  if(sameAgent is not null)
  {
   var oldState=GeneralPovWeapon.WeaponStateSelector;try
   {
    GeneralPovWeapon.WeaponStateSelector=null;rig.ClearPoseCacheForChecks();var players=sameAgent.Take(2).ToArray();
    var a=poseFrame with{Player=players[0].Index,PovCharacterGuid=players[0].CharacterGuid,AuthoredCosmeticKey=knife.Key};
    var b=a with{Player=players[1].Index,PovCharacterGuid=players[1].CharacterGuid};
    var first=rig.Sample(a,"idle",0,true)!.Value;var second=rig.Sample(b,"idle",0,true)!.Value;
    Check(!ReferenceEquals(first.Model,second.Model),"Same-agent players using the same skin have separate pose cache entries");
   }
   finally{GeneralPovWeapon.WeaponStateSelector=oldState;}
  }
  // Held third-person weapons, CPU only: raster and traced world views draw these same instances.
  var thirdMismatch=catalog.Where(c=>c.ThirdPerson!=(rig.ThirdPersonCosmetic(c.Key) is not null)).Select(c=>c.Key).ToArray();Check(thirdMismatch.Length==0,"Catalog third-person flag matches the native model for every skin");
  var thirdFixtures=new List<object>();
  if(RecordedPlayers.Available)
  {
   var carried=RecordedPlayers.LoadBundled();
   (int Player,long Time,CinematicSkin Skin)? Find(bool third)
   {
    foreach(var p in match.Players)for(long t=0;t<match.DurationMs;t+=2500)if(carried.AnimationAt(p.Index,t) is {IsDead:false,Weapon.Length:>0} state)
    {var recorded=carried.CosmeticForChecks(p.Index,t).Key;var skin=catalog.FirstOrDefault(c=>c.Weapon==state.Weapon&&c.ThirdPerson==third&&c.Key!=recorded);if(skin is not null)return(p.Index,t,skin);}
    return null;
   }
   static bool SameParts(IEnumerable<RecordedPlayers.Part> a,IEnumerable<RecordedPlayers.Part> b)=>a.Select(p=>p.Vertices).SequenceEqual(b.Select(p=>p.Vertices),new FloatsEqual());
   var hit=Find(true)??throw new InvalidDataException("No held weapon has a third-person skin to test.");var at=hit.Time;var who=hit.Player;
   var plain=carried.Sample(at);var plainOne=plain.Single(p=>p.Player==who);var chosenSkins=CinematicSkins.Set(null,who,hit.Skin.Weapon,hit.Skin.Key);
   var over=carried.Sample(at,-1,chosenSkins);var overOne=over.Single(p=>p.Player==who);
   Check(overOne.CosmeticKey==hit.Skin.Key&&overOne.CosmeticStatus=="native carried cosmetic"&&overOne.GunParts>0&&carried.LastCosmeticKeys.Contains(hit.Skin.Key),"A chosen skin replaces the held third-person weapon when its model exists");
   Check(!SameParts(plainOne.Parts.Skip(plainOne.BodyParts),overOne.Parts.Skip(overOne.BodyParts)),"The chosen skin changes the held weapon geometry");
   Check(SameParts(plainOne.Parts.Take(plainOne.BodyParts),overOne.Parts.Take(overOne.BodyParts)),"The chosen skin leaves the body pose untouched");
   Check(over.Where(p=>p.Player!=who).All(p=>{var b=plain.Single(x=>x.Player==p.Player);return b.CosmeticKey==p.CosmeticKey&&b.CosmeticStatus==p.CosmeticStatus;}),"A chosen skin does not reach other players' held weapons");
   Check(carried.Sample(at,-1,CinematicSkins.Set(null,(who+1)%match.Players.Count,hit.Skin.Weapon,hit.Skin.Key)).Single(p=>p.Player==who).CosmeticKey==plainOne.CosmeticKey,"Another player's choice leaves this player recorded");
   var otherWeapon=catalog.First(c=>c.Weapon!=hit.Skin.Weapon);Check(carried.Sample(at,-1,CinematicSkins.Set(null,who,otherWeapon.Weapon,otherWeapon.Key)).Single(p=>p.Player==who).CosmeticKey==plainOne.CosmeticKey,"A choice for another weapon leaves the held weapon recorded");
   Check(carried.Sample(at,-1,[new(who,hit.Skin.Weapon,"unavailable")]).Single(p=>p.Player==who).CosmeticKey==plainOne.CosmeticKey,"An unavailable saved key keeps the recorded held weapon");
   var noThird=Find(false);if(noThird is { } pov)
   {
    var povPlain=carried.Sample(pov.Time).Single(p=>p.Player==pov.Player);var povOver=carried.Sample(pov.Time,-1,CinematicSkins.Set(null,pov.Player,pov.Skin.Weapon,pov.Skin.Key)).Single(p=>p.Player==pov.Player);
    Check(povOver.CosmeticKey==povPlain.CosmeticKey&&povOver.CosmeticStatus==povPlain.CosmeticStatus&&SameParts(povPlain.Parts,povOver.Parts),"A skin without a third-person model keeps the recorded held weapon exactly");thirdFixtures.Add(new{Fallback=pov.Skin.Key,pov.Player,pov.Time,povPlain.CosmeticStatus});
   }
   var droppedManifest=Path.Combine(AppContext.BaseDirectory,"source-players","weapons","weapons-manifest.json");
   if(File.Exists(droppedManifest))
   {
    using var index=JsonDocument.Parse(File.ReadAllBytes(droppedManifest));var classPath=index.RootElement.GetProperty("weapons").EnumerateArray().Where(e=>Path.GetFileNameWithoutExtension(e.GetProperty("file").GetString())==hit.Skin.Weapon&&e.TryGetProperty("class_path",out _)).Select(e=>e.GetProperty("class_path").GetString()).FirstOrDefault();
    if(classPath is not null){_=carried.Sample(at);var a=carried.WeaponPartsFor(classPath,plainOne.CosmeticKey);_=carried.Sample(at,-1,chosenSkins);var b=carried.WeaponPartsFor(classPath,plainOne.CosmeticKey);Check(a.Key==b.Key&&a.Status==b.Status&&ReferenceEquals(a.Parts,b.Parts),"Dropped weapons stay recorded while a skin is chosen");}
   }
   var restored=carried.Sample(at);var restoredOne=restored.Single(p=>p.Player==who);Check(restoredOne.CosmeticKey==plainOne.CosmeticKey&&restoredOne.CosmeticStatus==plainOne.CosmeticStatus&&SameParts(plainOne.Parts,restoredOne.Parts),"Clearing the choice restores the recorded player exactly");
   thirdFixtures.Add(new{Applied=hit.Skin.Key,hit.Player,hit.Time,Recorded=plainOne.CosmeticKey});
  }
  File.WriteAllText(Path.Combine(output,"verification.json"),JsonSerializer.Serialize(new{Passed=true,Checks=checks.Count,Details=checks,Catalog=catalog.Count,Knives=catalog.Count(c=>c.Weapon=="Melee"),ThirdPersonSkins=catalog.Count(c=>c.ThirdPerson),PovOnlySkins=catalog.Where(c=>!c.ThirdPerson).Select(c=>c.Weapon+" / "+c.Name).ToArray(),ThirdPersonFixtures=thirdFixtures,Poses=poseRows,GpuTested=false},new JsonSerializerOptions{WriteIndented=true}));
  Console.WriteLine($"PASS {checks.Count} cinematic skin checks; {poseRows.Count} native CPU poses.");
 }
 sealed class FloatsEqual:IEqualityComparer<float[]>{public bool Equals(float[]? a,float[]? b)=>a is not null&&b is not null&&a.AsSpan().SequenceEqual(b);public int GetHashCode(float[] v)=>v.Length;}
 static IEnumerable<DependencyObject> Walk(DependencyObject node){yield return node;foreach(var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())foreach(var e in Walk(child))yield return e;}
 static IEnumerable<Point3D> Points(Model3D model)
 {
  if(model is GeometryModel3D{Geometry:MeshGeometry3D mesh})foreach(var p in mesh.Positions)yield return model.Transform.Transform(p);
  if(model is Model3DGroup group)foreach(var child in group.Children)foreach(var p in Points(child))yield return model.Transform.Transform(p);
 }
 static string Signature(IEnumerable<Point3D> points)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join(";",points.Select(p=>FormattableString.Invariant($"{p.X:R},{p.Y:R},{p.Z:R}"))))));
}
