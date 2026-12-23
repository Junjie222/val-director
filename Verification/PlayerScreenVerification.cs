using System.Text;
using System.Text.Json;
namespace ValorantMvm;

// CPU only, made-up data: the flash and nearsight layer, how the two look over time, and their switch. No replay, game data, window or
// installed preview is read.
static class PlayerScreenVerification
{
 static readonly string replay=new('a',64),other=new('c',64);
 static byte[] Json(object value)=>JsonSerializer.SerializeToUtf8Bytes(value);
 static readonly string Leer="/Game/Characters/Vampire/S0/Ability_4/Projectile_X",Paranoia="/Game/Characters/Wraith/S0/Ability_Q/Projectile_X",Flare="/Game/Characters/Phoenix/S0/Ability_E/Projectile_X";
 static bool Refused(Action a){try{a();return false;}catch(Exception e)when(LayerRows.Unreadable(e)){return true;}}
 static bool Near(double a,double b,double tolerance=1e-6)=>Math.Abs(a-b)<=tolerance;
 public static IReadOnlyList<string> Run()
 {
  var checks=new List<string>();void Check(bool ok,string name){if(!ok)throw new InvalidOperationException("Player screen check failed: "+name);checks.Add(name);}
  Blinds(Check);return checks;
 }
 static void Blinds(Action<bool,string> check)
 {
  PlayerBlinds Read(string sha,params object[] rows)=>PlayerBlinds.Read(Json(new{schema=PlayerBlinds.Schema,source_replay_sha256=sha,blinds=rows}),replay,60_000,3);
  var layer=Read(replay,new{player=1,start_ms=9000,end_ms=11000,kind="nearsight",actor_class=Paranoia,cause="x"},new{player=1,start_ms=1000,end_ms=3000,kind="flash",actor_class=Flare},new{player=0,start_ms=59_000,end_ms=70_000,kind="flash",actor_class=(string?)null});
  check(layer.Rows.Count==3&&layer.Skipped==0&&layer.Rows[0].Kind==BlindKind.Flash&&layer.Rows[^1].EndMs==60_000,"Blinds load in time order and end with the match");
  check(layer.At(1,2000).Single().Kind==BlindKind.Flash&&!layer.At(0,2000).Any()&&!layer.At(1,3000).Any()&&!layer.At(1,8999).Any()&&!layer.At(7,2000).Any()&&!layer.At(-1,2000).Any(),"A blind belongs to its player and its time only");
  var odd=Read(replay,new{player=5,start_ms=1,end_ms=2,kind="flash"},new{player=0,start_ms=5,end_ms=5,kind="flash"},new{player=0,start_ms=5,end_ms=9,kind="stun"},"text",new{player=0,start_ms="1",end_ms=9,kind="flash"},new{player=2,start_ms=10,end_ms=20,kind="nearsight"});
  check(odd.Rows.Count==1&&odd.Skipped==5,"An unknown player, an empty time, another kind and a malformed row are left out and counted; the rest still loads");
  check(Refused(()=>Read(other))&&Refused(()=>PlayerBlinds.Read(Json(new{schema="mvm-blinds-9",source_replay_sha256=replay,blinds=Array.Empty<int>()}),replay,1,1))&&Refused(()=>PlayerBlinds.Read("{"u8.ToArray(),replay,1,1))&&Refused(()=>PlayerBlinds.Read(Json(new{schema=PlayerBlinds.Schema,source_replay_sha256=replay}),replay,1,1)),"A layer of another replay, another version or a damaged file is refused as a whole");
  var flash=new PlayerBlind(0,1000,3000,BlindKind.Flash,Flare);double Cover(double t)=>BlindLook.View([flash],t,1).FlashCover;
  check(Cover(999)==0&&Cover(1000)==1&&Cover(2000)==1&&Cover(2475)is>.92 and<.96&&Cover(2950)is>.3 and<.4&&Cover(2999)is>0 and<.02&&Cover(3000)==0,"A flash is white at once, clears along the game's curves and is gone at its recorded end");
  var falling=Enumerable.Range(0,1900).Select(i=>Cover(1100+i)).ToArray();check(falling.Zip(falling.Skip(1)).All(p=>p.First>=p.Second-1e-6),"The white only gets weaker after it hit");
  var glance=new PlayerBlind(0,0,120,BlindKind.Flash,"");check(Enumerable.Range(0,120).Select(t=>BlindLook.FlashCover(glance,t)).All(v=>v is>=0 and<=1)&&BlindLook.FlashCover(glance,120)==0,"A very short flash stays inside its time");
  check(Near(BlindLook.View([flash],1100,.5).FlashCover,Cover(1100)*.5,1e-3)&&BlindLook.View([flash],1100,2).FlashCover<=1&&BlindLook.View([flash,glance with{EndMs=5000}],1100,1).FlashCover<=1,"Strength scales the flash, and two flashes never add up past white");
  var leer=new PlayerBlind(0,1000,3000,BlindKind.Nearsight,Leer);var omen=leer with{Cause=Paranoia};BlindView View(PlayerBlind b,double t)=>BlindLook.View([b],t,1);
  var full=View(leer,2000);check(full is{NearAmount:1,NearInnerCm:500,NearOuterCm:700,HasFlash:false},"Nearsight closes at the game's own distances");
  check(View(leer,1030)is{NearAmount:>0 and<1,NearInnerCm:>500}&&View(leer,1000).NearOuterCm>View(leer,1050).NearOuterCm,"It closes in from further away");
  check(View(leer,3100).HasNear&&!View(leer,3301).HasNear&&View(omen,3700).HasNear&&!View(omen,3751).HasNear&&PlayerBlinds.Read(Json(new{schema=PlayerBlinds.Schema,source_replay_sha256=replay,blinds=new[]{new{player=0,start_ms=1000,end_ms=3000,kind="nearsight",actor_class=Paranoia}}}),replay,9000,1).At(0,3700).Any(),"It clears after its recorded end, faster for Leer than for Paranoia");
  check(full.Near.R>full.Near.B&&View(omen,2000).Near is var purple&&purple.B>purple.R&&View(leer with{Cause=""},2000).HasNear,"Leer is red, Paranoia is purple, and an unknown cause is still dark");
  var pose=new CameraPose(0,0,0,0,0,0,90);ReplayFrame Frame(PovKind pov,int player=0)=>new(2000,pose,-1,-1,false,false,"check",Pov:pov){Player=player};
  check(PlayerBlinds.Applies(Frame(PovKind.CameraAndWeapon))&&PlayerBlinds.Applies(Frame(PovKind.CameraOnly))&&!PlayerBlinds.Applies(Frame(PovKind.None))&&!PlayerBlinds.Applies(Frame(PovKind.CameraAndWeapon,-1)),"Only a player's own view is blinded, never a free camera");
  // The switch: on by default, stored only when changed, keyed like the other effects.
  check(EffectSwitches.Default.Blinds is{Enabled:true,Strength:1}&&EffectSwitches.ForProject(EffectSwitches.Default)is null&&EffectSwitches.ForProject(EffectSwitches.Default with{Blinds=new(false)})is{Blinds.Enabled:false},"The switch is on by default and a changed one is kept in the project");
  var saved=JsonSerializer.Deserialize<EffectSwitches>(Encoding.UTF8.GetBytes("""{"Muzzle":{"Enabled":false,"Strength":1}}"""))!;check(saved.Blinds.IsDefault&&!saved.Muzzle.Enabled,"A project from before this switch opens with it on");
  var id=EffectKeyCatalog.Id(EffectSwitches.BlindsIndex,false);var keys=new SceneKeyAnimation([new SceneKeyTrack{Property=id,Keys=[new(){TimeMs=0,Value=[1],Ease=SceneKeyEase.Hold},new(){TimeMs=1000,Value=[0],Ease=SceneKeyEase.Hold}]}]);
  check(id.StartsWith(EffectKeyCatalog.BlindsPrefix,StringComparison.Ordinal)&&SceneKeyCatalog.All.Any(c=>c.Id==id)&&keys.SampleEffects(EffectSwitches.Default,500)is{Blinds.Enabled:true}&&keys.SampleEffects(EffectSwitches.Default,1500)is{Blinds.Enabled:false,Muzzle.Enabled:true},"The switch can be keyed on its own");
 }
}
