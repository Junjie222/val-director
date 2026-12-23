using System.Windows.Media;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Agent ability states from replay-scoped owner FXC play/stop edges where available. Older packs fall back to recorded equipment,
// kills/deaths and world actors; only those fallback state/variant/orb-link rules are inferred.
// Reyna (codename Vampire); native timers are the exported ability state components (checked against the bundle by --verify-reyna):
//  dismiss      = her recorded E equip interval. Native: buff state 1.5 s (InvisAndInvulnBuff / InvulnOnlyBuff), then UnequipDelay(Ult)
//                 0.6 s that runs FXC_Vampire_X_Escape_Deactivate(Ult); uncancelled intervals last 2083-2110 ms = 1.5 + 0.6 s.
//  dismiss_end  = the last 600 ms of the recorded interval (taking the deactivate state to end with the recorded unequip is inferred).
//                 Variant "invis" (InvisAndInvulnBuff, FXC_Vampire_E_Escape_Active) while Empress is active, else "invuln"
//                 (InvulnOnlyBuff, FXC_Vampire_E_Escape_Active_InvulnOnly): the documented kit (Dismiss also turns her invisible
//                 during Empress) plus the state names; the ability graph that chooses the state is not exported.
//  empress_cast = her recorded X equip interval (native TimedState_CastDelay 1.0 s runs FXC_Vampire_X_Frenzy_Cast). Recorded.
//  empress      = the recorded Frenzy_WorldPostProcess play/stop window (Haven starts it at cast start). Without those edges: from
//                 cast end, native 30 s buff, renewed by kills and ended by death/round end (inferred).
//  devour       = her recorded Q activation up to the recorded close of the soul orb it consumed: the HealPool_High alive at the cast
//                 that closes within 3.1 s of it (native 0.5 s cast + FullHealTime 2.0 s + 0.5 s tail) and is not taken by a Dismiss.
//                 Both edges are recorded; the cast-to-orb linkage is inferred. Without a unique matching orb: cast start + 3 s
//                 (inferred). Death/round boundaries cap inferred states. A replay-end bound never proves consumption.
//  Dismiss can link the unique soul orb whose recorded close equals her E start. Ambiguous closes remain unlinked.
//  Soul orbs and Leer eyes are recorded world actors (position and lifetime); with the native effects switched off (MVM_NATIVE_VFX_OFF=1) their look is reconstructed.
static class AgentKitStates
{
 internal const string Reyna="Vampire";
 internal const string ReynaE="/Game/Characters/Vampire/S0/Ability_E/",ReynaQ="/Game/Characters/Vampire/S0/Ability_Q/",ReynaX="/Game/Characters/Vampire/S0/Ability_X/";
 internal const string EscapeAbility="/Game/Characters/Vampire/S0/Ability_E/Ability_Vampire_E_Escape",HealAbility="/Game/Characters/Vampire/S0/Ability_Q/Ability_Vampire_Q_Heal",FrenzyAbility="/Game/Characters/Vampire/S0/Ability_X/Ability_Vampire_X_Frenzy",FrenzyBuff="/Game/Characters/Vampire/S0/Ability_X/Buff_Vampire_X_Frenzy";
 // Native ability state timers (exported TimerLength / DurationMagnitude); --verify-reyna checks them against the bundle.
 internal const long DismissBuffMs=1500,DismissUnequipMs=600,EmpressCastMs=1000,DevourUnequipMs=500,EmpressBuffMs=30000,OrbHealWindowMs=3100;
 internal sealed record Window(int Player,string Kind,long StartMs,long EndMs,bool Recorded,string? Variant=null,string Basis="",AbilityData.Object? Orb=null)
 {
  internal long? ActiveEndMs{get;init;}
  internal RecordedPawnSpan? OwnerPawn{get;init;}
  internal bool OwnerActiveAt(long timeMs)=>OwnerPawn?.Contains(timeMs)??true;
  internal bool Active(long t)=>t>=StartMs&&t<EndMs&&OwnerActiveAt(t);
 }
 internal static bool IsSoulOrb(AbilityData.Object o)=>o.ClassPath.EndsWith("/GameObject_Vampire_Q_Heal_HealPool_High",StringComparison.Ordinal);
 // Leer exports ally, enemy and enemy-already-blinded particle components together. They are perspective alternatives, not three
 // simultaneous eyes. Unknown teams use the base ally look (inferred); a blinded-recipient variant needs recorded hit-state proof.
 internal static bool LeerComponentVisible(string classPath,string component,bool? ally)
 {
  if(classPath!="/Game/Characters/Vampire/S0/Ability_4/GameObject_Vampire_4_NearsightAOE_Source")return true;
  if(component.StartsWith("ParticleSystemEnemyBlinded",StringComparison.Ordinal))return false;
  if(component.StartsWith("ParticleSystemEnemy",StringComparison.Ordinal))return ally==false;
  if(component.StartsWith("ParticleSystemAlly",StringComparison.Ordinal))return ally!=false;
  return true;
 }
 static readonly ReplayCache<IReadOnlyList<Window>> windows=new();
 internal static bool Enabled=>AbilityData.Available&&EffectSwitches.AgentStatesOn;
 internal static IReadOnlyList<Window> All()=>AllForPack(ReplayPacks.Active);
 internal static IReadOnlyList<Window> AllForPack(ReplayPack pack)=>windows.GetFor(pack,p=>
 {
  var effects=p.BuiltIn
   ?(NativeVfx.BundleAvailable?NativeVfx.LoadBundled().RecordedEffectsFor(p):null)
   :RecordedAbilityEffects.ForPresentation(p);
  return Build(AbilityData.LoadForPack(p),MatchData.LoadForPack(p),effects);
 });
 internal static IReadOnlyList<Window> Build(AbilityData data,MatchData match,IReadOnlyList<NativeVfx.RecordedEffect>? effects=null)
 {
  var list=new List<Window>();
  bool IsReyna(AbilityData.Equipment e)=>e.Player>=0&&e.Player<match.Players.Count&&match.Players[e.Player].AgentCodename==Reyna&&(!match.HasPawnBoundaries(e.Player)||match.RecordedPawnAt(e.Player,e.StartMs) is not null);
  var source=(effects??[]).Where(f=>f.Basis=="recorded"&&f.Kind is "play" or "oneshot"&&f.Path?.StartsWith("/Game/Characters/Vampire/",StringComparison.Ordinal)==true).ToArray();
  NativeVfx.RecordedEffect? Fx(AbilityData.Equipment e,params string[] paths)=>source.FirstOrDefault(f=>f.Player==e.Player&&f.CharacterGuid==e.CharacterGuid&&f.OwnerActiveAt(e.StartMs)&&f.TimeMs>=e.StartMs-5&&f.TimeMs<e.EndMsExclusive&&paths.Contains(f.Path,StringComparer.Ordinal));
  RecordedPawnSpan? EquipPawn(AbilityData.Equipment e)=>match.HasPawnBoundaries(e.Player)?match.RecordedPawnAt(e.Player,e.StartMs):null;
  long LimitEnd(RecordedPawnSpan? pawn,long end)=>pawn?.LimitEnd(end)??end;
  var orbs=data.PresentationWorldObjects.Where(IsSoulOrb).ToArray();var escapes=data.EquipmentIntervals.Where(e=>IsReyna(e)&&e.ClassName=="Ability_Vampire_E_Escape").ToArray();var consumed=new HashSet<int>();
  foreach(var e in data.EquipmentIntervals.Where(e=>IsReyna(e)&&e.ClassName=="Ability_Vampire_X_Frenzy"))
  {
   var cast=Fx(e,ReynaX+"FXC_Vampire_X_Frenzy_Cast");var frenzy=Fx(e,ReynaX+"FXC_Vampire_X_Frenzy_WorldPostProcess");
   var pawn=frenzy?.OwnerPawn??cast?.OwnerPawn??EquipPawn(e);var castEnd=cast?.StopMs??e.EndMsExclusive;
   list.Add(new(e.Player,"empress_cast",cast?.TimeMs??e.StartMs,LimitEnd(pawn,castEnd),true,Basis:cast?.StopMs is not null?"recorded Frenzy_Cast owner FXC play/stop edges":"recorded X equip interval (native CastDelay 1.0 s runs FXC_Vampire_X_Frenzy_Cast)"){OwnerPawn=pawn});
   if(frenzy?.StopMs is { } stop){list.Add(new(e.Player,"empress",frenzy.TimeMs,LimitEnd(pawn,OwnerEndMs(match,e.Player,frenzy.TimeMs,stop)),true,Basis:"recorded Frenzy_WorldPostProcess owner FXC play/stop edges"){OwnerPawn=pawn});continue;}
   var start=e.EndMsExclusive;var end=start+EmpressBuffMs;foreach(var k in match.Kills.Where(k=>k.Killer==e.Player&&k.TimeMs>start&&(pawn?.Contains(k.TimeMs)??true)).OrderBy(k=>k.TimeMs)){if(k.TimeMs>=end)break;end=k.TimeMs+EmpressBuffMs;}
   end=OwnerEndMs(match,e.Player,e.StartMs,end);
   list.Add(new(e.Player,"empress",start,LimitEnd(pawn,end),false,Basis:"inferred: recorded cast end + native 30 s buff, renewed by recorded kills (documented kit), ended by recorded death/round end"){OwnerPawn=pawn});
  }
  foreach(var e in escapes)
  {
   var active=Fx(e,ReynaE+"FXC_Vampire_E_Escape_Active",ReynaE+"FXC_Vampire_E_Escape_Active_InvulnOnly");var outro=Fx(e,ReynaE+"FXC_Vampire_X_Escape_Deactivate",ReynaE+"FXC_Vampire_X_Escape_DeactivateUlt");
   var pawn=active?.OwnerPawn??outro?.OwnerPawn??EquipPawn(e);var start=active?.TimeMs??e.StartMs;var observedEnd=OwnerEndMs(match,e.Player,start,outro?.StopMs??e.EndMsExclusive);var end=LimitEnd(pawn,observedEnd);
   if(end<=start)continue;
   var invis=active is not null?active.Path==ReynaE+"FXC_Vampire_E_Escape_Active":outro is not null?outro.Path==ReynaE+"FXC_Vampire_X_Escape_DeactivateUlt":list.Any(w=>w.Player==e.Player&&w.Kind=="empress"&&w.Active(e.StartMs));
   var candidates=orbs.Where(o=>o.EndRecorded&&o.StartMs<=e.StartMs&&Math.Abs(o.EndMsExclusive-e.StartMs)<=5&&(pawn?.Contains(o.EndMsExclusive)??true)&&!consumed.Contains(o.ActorGuid)).Take(2).ToArray();
   var orb=candidates.Length==1&&escapes.Count(x=>Math.Abs(x.StartMs-candidates[0].EndMsExclusive)<=5)==1?candidates[0]:null;if(orb is not null)consumed.Add(orb.ActorGuid);
   var split=Math.Clamp(active?.StopMs??outro?.TimeMs??Math.Max(start,observedEnd-DismissUnequipMs),start,end);var variant=invis?"invis":"invuln";
   list.Add(new(e.Player,"dismiss",start,end,true,variant,active is not null?"recorded Escape owner FXC variant and play/stop edges; pool linkage inferred":"recorded E equip interval; variant inferred from the Empress window (documented kit)",orb){ActiveEndMs=split,OwnerPawn=pawn});
   list.Add(new(e.Player,"dismiss_end",outro?.TimeMs??split,end,outro?.StopMs is not null,variant,outro?.StopMs is not null?"recorded Deactivate owner FXC play/stop edges":"inferred: last native UnequipDelay 0.6 s of the recorded interval",orb){OwnerPawn=pawn});
  }
  foreach(var e in data.EquipmentIntervals.Where(e=>IsReyna(e)&&e.ClassName=="Ability_Vampire_Q_Heal").OrderBy(e=>e.StartMs).ThenBy(e=>e.Player))
  {
   var heal=Fx(e,ReynaQ+"FXC_Vampire_Q_BloodPoolInUse");var pawn=heal?.OwnerPawn??EquipPawn(e);
   var orb=heal?.Context is { } context?orbs.FirstOrDefault(o=>o.ActorGuid==context&&o.StartMs<=heal.TimeMs&&!consumed.Contains(o.ActorGuid)):ConsumedOrb(orbs,escapes,e.StartMs,consumed,pawn);if(orb is not null)consumed.Add(orb.ActorGuid);
   var start=heal?.TimeMs??e.StartMs;var end=OwnerEndMs(match,e.Player,start,heal?.StopMs??(orb is null?e.StartMs+3000:Math.Max(e.EndMsExclusive,orb.EndMsExclusive)));
   list.Add(new(e.Player,"devour",start,LimitEnd(pawn,end),heal?.StopMs is not null,Basis:heal?.StopMs is not null?"recorded BloodPoolInUse owner FXC play/stop edges and effect-context pool GUID":orb is null?"inferred: recorded Q cast start + 3 s (no unique recorded soul orb close), capped by recorded death/round end":"recorded Q cast to the recorded close of the soul orb it consumed (linkage inferred), capped by recorded death/round end",Orb:orb){OwnerPawn=pawn});
  }
  foreach(var heal in source.Where(f=>f.Path==ReynaQ+"FXC_Vampire_Q_Heal_BloodPoolInUse_AutoActivate"&&f.StopMs is not null&&f.Player>=0&&f.Player<match.Players.Count&&match.Players[f.Player].AgentCodename==Reyna))
   list.Add(new(heal.Player,"devour_auto",heal.TimeMs,heal.LimitOwnerEnd(OwnerEndMs(match,heal.Player,heal.TimeMs,heal.StopMs!.Value)),true,Basis:"recorded Empress automatic-heal owner FXC play/stop and effect-context pool GUID; no Q cast invented",Orb:data.PresentationWorldObjects.FirstOrDefault(o=>o.ActorGuid==heal.Context)){OwnerPawn=heal.OwnerPawn});
  return list.Where(w=>w.EndMs>w.StartMs).OrderBy(w=>w.StartMs).ThenBy(w=>w.Kind,StringComparer.Ordinal).ToArray();
 }
 // States and character-attached particle tails cannot cross the owner's recorded death or the next round. Match round ends are
 // inclusive; kit windows are end-exclusive. Independent world-orb tails (player -1) retain their native lifetime.
 internal static long OwnerEndMs(MatchData match,int player,long startMs,long endMs)
 {
  if(player<0)return endMs;var death=match.Deaths.Where(k=>k.Victim==player&&k.TimeMs>=startMs).Select(k=>k.TimeMs).DefaultIfEmpty(long.MaxValue).Min();
  var round=match.RoundAt(startMs)?.EndMs??long.MaxValue;var roundEnd=round==long.MaxValue?round:round+1;return Math.Max(startMs,Math.Min(endMs,Math.Min(death,roundEnd)));
 }
 // The soul orb a Devour cast consumed: alive before the cast, closing within OrbHealWindowMs of it, not taken by a Dismiss.
 internal static AbilityData.Object? ConsumedOrb(IReadOnlyList<AbilityData.Object> orbs,IReadOnlyList<AbilityData.Equipment> escapes,long castMs,ISet<int>? consumed=null,RecordedPawnSpan? pawn=null)
 {
  var candidates=orbs.Where(o=>o.EndRecorded&&o.StartMs<=castMs-50&&o.EndMsExclusive>castMs&&o.EndMsExclusive<=castMs+OrbHealWindowMs&&(pawn?.Contains(o.EndMsExclusive)??true)&&consumed?.Contains(o.ActorGuid)!=true&&!escapes.Any(x=>Math.Abs(o.EndMsExclusive-x.StartMs)<=5)).Take(2).ToArray();
  return candidates.Length==1?candidates[0]:null;
 }
 // Soul orbs that close about OrbLifetimeDuration (3.0 s, native) after their recorded spawn with no Dismiss/Devour consuming them: the
 // pool's FXC_TimeOut (FXC_Vampire_HealPoolTimeExpire). The time-out reading is inferred from the native lifetime.
 internal static IReadOnlyList<AbilityData.Object> TimedOutOrbs(AbilityData data)
  =>TimedOutOrbs(data,All());
 internal static IReadOnlyList<AbilityData.Object> TimedOutOrbs(AbilityData data,IReadOnlyList<Window> states)
 {var used=states.Where(w=>w.Orb is not null).Select(w=>w.Orb!.ActorGuid).ToHashSet();return data.PresentationWorldObjects.Where(o=>IsSoulOrb(o)&&o.EndRecorded&&o.EndMsExclusive-o.StartMs is >=2950 and <=3100&&!used.Contains(o.ActorGuid)).ToArray();}
 internal static Window? At(int player,string kind,long timeMs)=>Enabled?All().FirstOrDefault(w=>w.Player==player&&w.Kind==kind&&w.Active(timeMs)):null;
 // Third-person body look for the player at this time (null = normal). InvulnOnly Dismiss swaps her body to the native
 // 3P_Vampire_E_FX after MaterialSwapDelay 0.15 s and removes it RemoveMaterialDelay 0.4 s after its buff state ends (native
 // container scalars); the Empress variant (FXC_Vampire_E_Escape_Active) has no mesh swap and hides her (HiddenTag VampInvis), drawn
 // here only for viewers on her team (that team rule is inferred).
 // Otherwise Iso's teleport/return dissolve.
 internal static string? BodyEffect(int player,long timeMs)
 {
  if(!Enabled||All().FirstOrDefault(w=>w.Player==player&&w.Kind=="dismiss"&&w.OwnerActiveAt(timeMs)&&timeMs>=w.StartMs&&timeMs<w.EndMs+400) is not { } d)return IsoBodyEffect(player,timeMs);var split=d.ActiveEndMs??Math.Max(d.StartMs,d.EndMs-DismissUnequipMs);
  if(d.Variant=="invis")return timeMs<split?"reyna_dismiss_hidden":null;
  return timeMs>=d.StartMs+150&&timeMs<split+400?"reyna_dismiss":null;
 }
 // Whether a recorded body is drawn for this frame's viewer (the POV player, else the recording player): the Empress Dismiss hides
 // Reyna from enemies.
 internal static bool VisibleTo(RecordedPlayers.Instance player,ReplayFrame frame)
 {
  if(player.Effect!="reyna_dismiss_hidden")return true;var match=MatchData.LoadBundled();var viewer=ViewerSide.Viewer(match,frame);
  return ViewerSide.Ally(match,viewer,player.Player);
 }
 static string? IsoBodyEffect(int player,long timeMs)=>NativeVfxScene.IsoBodyDissolve(player,timeMs) is { } d?(d.Container==NativeVfxScene.IsoToArena?"iso_teleport_dissolve@":"iso_return_dissolve@")+(Math.Round(d.Age*60)/60).ToString("0.#####",System.Globalization.CultureInfo.InvariantCulture):null;
 // Third-person corpse look (null = normal): the recorded loser-kill death override of Iso's arena dissolves the captured player's corpse.
 internal static string? CorpseEffect(int player,long timeMs,long deathMs)=>NativeVfxScene.IsoLoserDissolveAge(player,timeMs,deathMs) is { } age?"iso_loser_dissolve@"+(Math.Round(age*60)/60).ToString("0.#####",System.Globalization.CultureInfo.InvariantCulture):null;
 // Recorded corpse relocation (null = the corpse stays where the player died): Iso's ForceCorpseAnim returns the loser's corpse to its return marker.
 internal static (System.Windows.Media.Media3D.Point3D NativeRootCm,double YawDeg,string Clip,long PoseAgeMs)? CorpseReturn(int player,long timeMs,long deathMs)=>NativeVfxScene.IsoCorpseReturn(player,timeMs,deathMs);
 // First-person screen tint for the POV owner: Dismiss is a strong violet wash with a dark rim; Empress a violet rim.
 internal static (Color Tint,float Center,float Edge)? Screen(ReplayFrame frame)
 {
  if(ScreenCore(frame) is not { } e)return null;var s=(float)EffectSwitches.Drawn.AgentStates.Strength;return s==1f?e:(e.Tint,Math.Min(1f,e.Center*s),Math.Min(1f,e.Edge*s));
 }
 static (Color Tint,float Center,float Edge)? ScreenCore(ReplayFrame frame)
 {
  // Superseded by the native owner effects when the native VFX bundle is present: this tint is a reconstruction.
  if(!Enabled||frame.PovCharacterGuid<=0||NativeVfxScene.Enabled)return null;var match=MatchData.LoadBundled();var player=match.IndexOfGuid(frame.PovCharacterGuid);if(player<0)return null;
  if(At(player,"dismiss",frame.TimeMs) is { } d){var age=(frame.TimeMs-d.StartMs)/250f;var fade=Math.Clamp(Math.Min(age,(d.EndMs-frame.TimeMs)/250f),0,1);return(Color.FromRgb(96,40,170),.32f*fade,.72f*fade);}
  if(At(player,"empress",frame.TimeMs) is not null)return(Color.FromRgb(150,40,210),0f,.38f);
  if(At(player,"devour",frame.TimeMs) is not null)return(Color.FromRgb(170,70,220),0f,.18f);
  return null;
 }
 static float ScreenAlpha((Color Tint,float Center,float Edge) e,double nx,double ny){var r=Math.Sqrt(nx*nx+ny*ny)/Math.Sqrt(2);var t=Math.Clamp((r-.25)/.75,0,1);t=t*t*(3-2*t);return (float)(e.Center+(e.Edge-e.Center)*t);}
 // Everything laid over the finished picture of a player's own view, in order: the agent state tint, then a recorded flash.
 internal static (Color Tint,float Center,float Edge)[] ScreenLayers(ReplayFrame frame)
 {
  using var effects=EffectSwitches.ForFrame(frame.TimeMs);var tint=Screen(frame);var blind=PlayerBlinds.View(frame);
  return tint is null&&!blind.HasFlash?[]:[..tint is { } t?new[]{t}:[],..blind.HasFlash?new[]{(blind.Flash,blind.FlashCover,blind.FlashCover)}:[]];
 }
 // Same formula as the GPU pass, for traced frames (top-down BGRA, in place).
 internal static void ApplyBgra(byte[] pixels,int width,int height,ReplayFrame frame)=>ApplyScreen(pixels,width,height,ScreenLayers(frame));
 internal static void ApplyScreen(byte[] pixels,int width,int height,(Color Tint,float Center,float Edge)[] layers){foreach(var layer in layers)ApplyScreen(pixels,width,height,layer);}
 // The tint itself; `Screen` is evaluated by the caller (the Rendered viewport runs this on a worker thread).
 static void ApplyScreen(byte[] pixels,int width,int height,(Color Tint,float Center,float Edge) e)
 {
  Parallel.For(0,height,y=>{var ny=(y+.5)*2/height-1;for(var x=0;x<width;x++){var a=ScreenAlpha(e,(x+.5)*2/width-1,ny);var i=(y*width+x)*4;pixels[i]=(byte)Math.Round(pixels[i]*(1-a)+e.Tint.B*a);pixels[i+1]=(byte)Math.Round(pixels[i+1]*(1-a)+e.Tint.G*a);pixels[i+2]=(byte)Math.Round(pixels[i+2]*(1-a)+e.Tint.R*a);}});
 }
 // Recorded Reyna world actors drawn as glowing spheres: soul orbs (Devour/Dismiss pickups) and Leer eyes.
 static RecordedPlayers.Part? orbPart,eyePart;
 static RecordedPlayers.Part Sphere(double radius,Color color,int rings=10,int segments=16)
 {
  var vertices=new List<float>();var indices=new List<int>();
  for(var r=0;r<=rings;r++){var v=r/(double)rings;var phi=v*Math.PI;for(var s=0;s<=segments;s++){var u=s/(double)segments;var theta=u*2*Math.PI;var n=new Vector3D(Math.Sin(phi)*Math.Cos(theta),Math.Sin(phi)*Math.Sin(theta),Math.Cos(phi));vertices.AddRange([(float)(n.X*radius),(float)(n.Y*radius),(float)(n.Z*radius),(float)n.X,(float)n.Y,(float)n.Z,(float)u,(float)v,0,0,0,-1]);}}
  for(var r=0;r<rings;r++)for(var s=0;s<segments;s++){var a=r*(segments+1)+s;var b=a+segments+1;indices.AddRange([a,b,a+1,a+1,b,b+1]);}
  var brush=new SolidColorBrush(color);brush.Freeze();var material=new EmissiveMaterial(brush);material.Freeze();
  return new RecordedPlayers.Part([..vertices],[..indices],material,false,false,true);
 }
 internal static IEnumerable<RecordedPlayers.Instance> WorldActors(AbilityData data,long timeMs)
 {
  // Only when the game's own effects are switched off. An orb or eye whose effect is not prepared is named as missing instead of shown as a ball.
  if(!Enabled||Environment.GetEnvironmentVariable("MVM_REYNA_ACTORS_OFF")=="1"||Environment.GetEnvironmentVariable("MVM_NATIVE_VFX_OFF")!="1")yield break;
  orbPart??=Sphere(11,Color.FromRgb(214,150,255));eyePart??=Sphere(22,Color.FromRgb(150,52,255));
  foreach(var o in data.PresentationWorldObjects.Where(o=>o.Active(timeMs)))
  {
   if(IsSoulOrb(o))yield return new(o.ActorGuid,-1,o.LocationCm,0,[orbPart],1,0,o.ClassPath,"reyna_soul_orb_reconstructed");
   else if(o.ClassPath.Contains("Vampire_4_NearsightAOE_Source",StringComparison.Ordinal))yield return new(o.ActorGuid,-1,o.LocationCm,0,[eyePart],1,0,o.ClassPath,"reyna_leer_eye_reconstructed");
  }
 }
}
