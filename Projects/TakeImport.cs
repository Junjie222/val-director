using System.IO;
using System.Runtime.InteropServices;
namespace ValorantMvm;

// Turns a recorded take into an editable project: the runner, its weapon handling and shots, and every bot become captured actors on the
// timeline. The take stays unchanged beside the project, because the editor's world camera still reads it.
static class TakeImport
{
 internal const double MaxClipSeconds=900;internal const long ClipStartMs=5000;
 const double RunnerStepMs=15,BotStepMs=31,CrouchSeconds=.15,AdsRampMs=120;const int RunnerSamples=44_000;const string BoostName="Boost teammate";
 internal sealed record Result(string ProjectPath,bool Existing,string? Note);
 internal readonly record struct Pose(double X,double Y,double Z,double Vy,double Yaw,double Pitch,double EyeY,double Crouch,bool Grounded,bool Crouched,int Weapon);
 readonly record struct Row(double Dt,double X,double Y,double Z,double Yaw,double Pitch,double EyeZ,double Crouch);
 sealed record Combat(List<ActorEquipment> Equipment,List<long> Shots,List<ActorShotTracer> Tracers,List<ActorPovEvent> Events,List<ActorAction> Actions,List<SceneKey> Ads);

 // Weapon slots of the take format. Slots without a gun here borrow the closest one, so a take always holds something sensible.
 static readonly string?[] slots=["AK","Revolver",null,null,null,null,null,null,null,null,null,null,"Melee","Carbine","BasePistol","MP5","Boltsniper","Boltsniper","Compact","Luger","Slim","Burst","DMR","Leversniper","LMG","BattleRifle",
  "AutoPistol","Vector","PumpShotgun","AutoShotgun","DoubleSniper","HMG"];
 internal static string WeaponCode(int slot,string fallback="AK")=>slot<0?fallback:slot<slots.Length?slots[slot]??fallback:slot switch
 {
  >=33 and <=42 or >=74=>"Melee",32 or 45 or 46 or 48 or 49=>"BasePistol",47 or 71=>"AutoPistol",44 or 50=>"Revolver",43 or 58 or 59=>"Boltsniper",57=>"Leversniper",51 or 52 or 56=>"Carbine",
  >=60 and <=66=>"MP5",>=67 and <=70=>"PumpShotgun",72 or 73=>"LMG",_=>"AK"
 };
 static readonly string[] allies=["Wushu","Thorne","Smonk","Hunter","Iris","Vampire","Sequoia","AggroBot"],enemies=["Vampire","Smonk","Thorne","Wushu","Sequoia","Hunter","Iris","AggroBot"];
 internal static string BotAgent(int index,bool enemyOnly,string playerAgent)
 {
  if(enemyOnly)return enemies[index%enemies.Length];if(index>=4)return enemies[(index-4)%enemies.Length];
  var pool=allies.Where(a=>a!=playerAgent).ToArray();return pool[index%pool.Length];
 }

 // ---------- creating the project ----------
 // Opens the project already made from this take in that folder, or writes a new one with its own copy of the take beside it.
 internal static Result Import(CineProjectStore store,string takePath,DateTimeOffset? now=null)
 {
  takePath=Path.GetFullPath(takePath);var take=SourceTakeFile.Read(takePath);
  // A project from an earlier import opens even when its map has been prepared again since: it names the exact scene it needs.
  return Existing(store.ProjectsFolder,takePath,take.Sha256) is { } known?new(known,true,null):Import(store,takePath,take,SourceTakeSession.FindMap(take),now);
 }
 static string? Existing(string folder,string takePath,string sha)
 {
  var stem=ProjectName(takePath);
  for(var i=1;i<1000;i++){var path=CineProjectStore.ProjectPath(folder,i==1?stem:$"{stem} {i}");if(!File.Exists(path))return null;if(SameTake(path,sha))return path;}
  return null;
 }
 internal static Result Import(CineProjectStore store,string takePath,SourceTakeFile take,MapPack map,DateTimeOffset? now=null)
 {
  var folder=store.ProjectsFolder;var stem=ProjectName(takePath);
  for(var i=1;i<1000;i++)
  {
   var name=i==1?stem:$"{stem} {i}";var path=CineProjectStore.ProjectPath(folder,name);
   if(File.Exists(path)){if(SameTake(path,take.Sha256))return new(path,true,null);continue;}
   var copy=Path.ChangeExtension(path,SourceTakeFile.Extension);var own=string.Equals(copy,takePath,StringComparison.OrdinalIgnoreCase);
   if(!own&&File.Exists(copy)&&CineProjectStore.HashFile(copy)!=take.Sha256)continue;
   var session=store.Create(folder,name,take.Sha256,copy);var note=Fill(session.Project,take,map.Codename,map.SceneSha256,map.ManifestPath);
   Directory.CreateDirectory(folder);var written=!own&&!File.Exists(copy);
   try
   {
    if(written){var pending=copy+"."+Guid.NewGuid().ToString("N")+".tmp";try{File.Copy(takePath,pending);if(CineProjectStore.HashFile(pending)!=take.Sha256)throw new IOException("The recording changed while it was being copied. Try again.");File.Move(pending,copy);}finally{if(File.Exists(pending))File.Delete(pending);}}
    session.Save(now);
   }
   catch{if(written&&!File.Exists(path)&&File.Exists(copy))try{File.Delete(copy);}catch(Exception e)when(e is IOException or UnauthorizedAccessException){}throw;}
   return new(path,false,note);
  }
  throw new IOException("Too many projects use this take's name. Rename the take and open it again.");
 }
 static bool SameTake(string projectPath,string sha)
 {try{var p=CineProjectStore.Read(projectPath);return p.Demo.SourceTake is not null&&p.Demo.Sha256==sha;}catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException){return false;}}
 internal static string ProjectName(string takePath)
 {
  var name=Path.GetFileName(takePath);if(SourceTakeFile.IsTake(name))name=name[..^SourceTakeFile.Extension.Length];
  name=string.Join(' ',string.Concat(name.Select(c=>char.IsControl(c)||Path.GetInvalidFileNameChars().Contains(c)?' ':c)).Split(' ',StringSplitOptions.RemoveEmptyEntries));
  if(name.Length>70)name=name[..70];name=name.Trim(' ','.');return CineProjectStore.NameProblem(name) is null?name:"Take";
 }
 // The part of a take one project holds: all of it, or its marked part, or its last quarter of an hour.
 internal static (double In,double Out,string? Note) Clip(SourceTakeFile take)
 {
  var end=take.Seconds;if(end<=MaxClipSeconds)return(0,end,null);
  var from=Math.Clamp(take.Edit?.TrimIn??0,0,end);var to=Math.Clamp(take.Edit?.TrimOut??end,0,end);
  if(to-from is >.05 and <=MaxClipSeconds)return(from,to,"Only the marked part of this long recording was imported.");
  return(end-MaxClipSeconds,end,"Only the last 15 minutes of this recording were imported.");
 }
 internal static string? Fill(CineProject project,SourceTakeFile take,string mapCode,string sceneSha256,string? manifest=null)
 {
  var (inSeconds,outSeconds,note)=Clip(take);var binding=new SourceTakeBinding(take.MapId,mapCode,sceneSha256,ClipStartMs,inSeconds,outSeconds,manifest is {Length:<=1024}?manifest:null);binding.Validate();
  project.Demo.SourceTake=binding;var agent=take.Agent??"Wushu";
  var runner=Runner(take,binding,agent,out var ads);var objects=new List<SceneObject>{runner};objects.AddRange(Bots(take,binding,agent));if(Teammate(take,binding,agent) is { } mate)objects.Add(mate);
  project.SceneObjects=objects;var keyed=new List<SceneKeyTrack>();if(ads.Count>1)keyed.Add(new(){Property=ObjectKeyCatalog.Id(runner.Id,"actor-ads"),Keys=ads});
  // The boost teammate only stands there while the runner climbs.
  if(objects[^1] is {Name:BoostName,Actor.Track:{ } climb} helper)
  {
   SceneKey Shown(long ms,bool on)=>new(){TimeMs=ms,Value=[on?1:0],Ease=SceneKeyEase.Hold};var until=climb.Decode().EndMs;var keys=new List<SceneKey>{Shown(climb.StartMs,true)};
   if(climb.StartMs>binding.StartMs)keys.Insert(0,Shown(binding.StartMs,false));if(until<binding.EndMs)keys.Add(Shown(until,false));
   if(keys.Count>1)keyed.Add(new(){Property=ObjectKeyCatalog.Id(helper.Id,"visible"),Keys=keys});
  }
  if(keyed.Count>0)project.SceneKeys=keyed;
  project.HiddenPlayers=[0];project.SelectedActorId=runner.Id;project.SelectedPlayer=-1;
  // Marks saved with the take become the work area; the whole clip stays on the timeline.
  long At(double s)=>binding.StartMs+SourceTakeFile.Ms(Math.Clamp(s,inSeconds,outSeconds)-inSeconds);
  var area=(Start:At(take.Edit?.TrimIn??inSeconds),End:At(take.Edit?.TrimOut??outSeconds));if(area.End-area.Start<50)area=(binding.StartMs,binding.EndMs);
  project.WorkArea=new(area.Start,area.End);project.PlayheadMs=area.Start;
  var path=Campath(take,binding,project.Demo.Sha256);project.Shots=[path];project.ActiveShotId=path.Id;project.ActiveTab=path.Keys.Count>0?CineProject.TabShot:CineProject.TabPlayer;
  return note;
 }

 // ---------- sampling ----------
 internal static Pose Sample(IReadOnlyList<SourceTakeFile.Frame> frames,double tick)
 {
  tick=Math.Clamp(tick,0,frames.Count-1);var near=Math.Round(tick);if(Math.Abs(tick-near)<1e-6)tick=near;
  var i=(int)Math.Floor(tick);var mix=tick-i;var a=frames[i];var b=frames[Math.Min(i+1,frames.Count-1)];if(b.Teleport)mix=0;
  double L(double p,double q)=>p+(q-p)*mix;var turn=Math.IEEERemainder(b.Yaw-a.Yaw,2*Math.PI);
  return new(L(a.X,b.X),L(a.Y,b.Y),L(a.Z,b.Z),L(a.Vy,b.Vy),a.Yaw+turn*mix,L(a.Pitch,b.Pitch),L(a.EyeY,b.EyeY),L(a.Stance,b.Stance),a.Grounded,a.Crouched,a.Weapon);
 }
 readonly record struct Ticks(int First,int Last,double In,double Out,long StartMs,long EndMs,int Rate)
 {
  internal long Dt(int tick)=>Math.Clamp(SourceTakeFile.Ms((double)tick/Rate-In),0,EndMs-StartMs);
  internal long Ms(int tick)=>StartMs+Dt(tick);
 }
 static Ticks Range(SourceTakeFile take,SourceTakeBinding b)=>new(Math.Max(0,(int)Math.Floor(b.InSeconds*take.Rate)),Math.Min(take.Frames.Count-1,(int)Math.Ceiling(b.OutSeconds*take.Rate)),b.InSeconds,b.OutSeconds,b.StartMs,b.EndMs,take.Rate);
 // Every step of the clip at its own millisecond, plus a held sample right before each teleport so nobody flies through a portal.
 // Priority marks the steps that must survive thinning: shots, landings, stance and weapon changes.
 static List<(long Dt,Pose Pose,bool Priority)> Samples(SourceTakeFile take,Ticks t)
 {
  var frames=take.Frames;var at=new SortedDictionary<long,(double Tick,bool Priority)>{[0]=(t.In*t.Rate,true)};var length=t.EndMs-t.StartMs;var near=new HashSet<int>();
  for(var i=t.First;i<=t.Last;i++)if(frames[i].Shot)foreach(var offset in (ReadOnlySpan<int>)[-1,0,2,5,9])near.Add(i+offset);
  for(var i=(int)Math.Ceiling(t.In*t.Rate);i<=t.Out*t.Rate;i++)
  {
   var dt=t.Dt(i);var f=frames[i];
   if(f.Teleport&&dt>1&&dt<=length)at[dt-1]=((t.In+(dt-1)/1000d)*t.Rate,true);
   if(dt>0&&dt<length)at[dt]=(i,near.Contains(i)||take.JumpTicks.Contains(i)||f.Teleport||f.Equip||f.Inspect);
  }
  at[length]=(t.Out*t.Rate,true);
  var rows=at.Select(p=>(Dt:p.Key,Pose:Sample(frames,p.Value.Tick),p.Value.Priority)).ToList();
  for(var i=1;i<rows.Count;i++)
  {
   var (p,q)=(rows[i-1],rows[i]);
   if(p.Pose.Grounded!=q.Pose.Grounded||p.Pose.Crouched!=q.Pose.Crouched||p.Pose.Weapon!=q.Pose.Weapon||!q.Pose.Grounded&&p.Pose.Vy>0&&q.Pose.Vy<=0){rows[i-1]=p with{Priority=true};rows[i]=q with{Priority=true};}
  }
  return rows;
 }
 static List<(long Dt,Pose Pose,bool Priority)> Thin(List<(long Dt,Pose Pose,bool Priority)> rows,double stepMs,int limit)
 {
  if(rows.Count<=2)return rows;
  for(;;stepMs*=1.5)
  {
   var kept=new List<(long Dt,Pose Pose,bool Priority)>{rows[0]};var last=rows[0].Dt;
   for(var i=1;i<rows.Count-1;i++)if(rows[i].Priority||rows[i].Dt-last>=stepMs){kept.Add(rows[i]);last=rows[i].Dt;}
   kept.Add(rows[^1]);if(kept.Count<=limit)return kept;
   if(stepMs>1000)return[..kept.Where((_,i)=>i==0||i==kept.Count-1||i%(kept.Count/limit+1)==0)];
  }
 }
 static ActorMotionTrack Encode(long startMs,List<Row> rows,bool eye)
 {
  var stride=eye?8:6;var values=new float[rows.Count*stride];var previous=-1f;
  for(var i=0;i<rows.Count;i++)
  {
   var r=rows[i];var o=i*stride;var dt=i==0?0:Math.Max(previous+.5f,(float)r.Dt);previous=dt;
   values[o]=dt;values[o+1]=(float)r.X;values[o+2]=(float)r.Y;values[o+3]=(float)r.Z;values[o+4]=(float)r.Yaw;values[o+5]=(float)r.Pitch;
   if(eye){values[o+6]=(float)r.EyeZ;values[o+7]=(float)Math.Clamp(r.Crouch,0,1);}
  }
  return new(startMs,rows.Count,stride,Convert.ToBase64String(MemoryMarshal.AsBytes(values.AsSpan())));
 }

 // ---------- the runner ----------
 static SceneObject Runner(SourceTakeFile take,SourceTakeBinding binding,string agent,out List<SceneKey> ads)
 {
  var t=Range(take,binding);var samples=Samples(take,t);var combat=Fight(take,t);ads=combat.Ads;
  var step=Math.Max(RunnerStepMs,(t.EndMs-t.StartMs)/(double)RunnerSamples);
  var rows=Thin(samples,step,RunnerSamples).Select(s=>{var p=s.Pose;var (x,y,z)=SourceTakeFile.Scene(p.X,p.Y,p.Z);return new Row(s.Dt,x,y,z,SourceTakeFile.BodyYaw(p.Yaw),SourceTakeFile.ViewPitch(p.Pitch),p.EyeY*100,p.Crouch);}).ToList();
  var first=rows[0];var gun=combat.Equipment[0];var air=Airborne(samples,take,t);
  return new(){Kind="actor",Name="You",X=first.X,Y=first.Y,Z=first.Z,Yaw=first.Yaw,Actor=new()
  {
   Agent=agent,Weapon=gun.Weapon,Skin=gun.Skin,EquipmentChanges=combat.Equipment.Count>1?combat.Equipment:null,AimPitch=first.Pitch,Crouch=first.Crouch,Ads=combat.Ads.Count>0?combat.Ads[0].Value[0]:0,
   Airborne=air.Count>0?air:null,Shots=combat.Shots.Count>0?combat.Shots:null,ShotTracers=combat.Tracers.Count>0?combat.Tracers:null,Actions=combat.Actions.Count>0?combat.Actions:null,
   PovEvents=combat.Events.Count>0?combat.Events:null,Track=Encode(t.StartMs,rows,true)
  }};
 }
 // Time off the ground. A bunnyhop is closed at touchdown with a short beat before the next jump, so the body visibly lands.
 static List<ActorAirborne> Airborne(List<(long Dt,Pose Pose,bool Priority)> samples,SourceTakeFile take,Ticks t)
 {
  var spans=new List<ActorAirborne>();var bounces=take.JumpTicks.Where(i=>i>=t.First&&i<=t.Last).Select(t.Dt).ToHashSet();
  long? start=null;long apex=0,reopen=long.MinValue;double peak=0;Pose? before=null;
  void Close(long end)
  {
   if(start is not { } s||end-s<40)return;var from=spans.Count>0?Math.Max(s,spans[^1].EndMs):s;if(end-from<40)return;
   spans.Add(new(from,Math.Clamp(apex,from,end-1),end));
  }
  foreach(var (dt,pose,_) in samples)
  {
   var ms=t.StartMs+dt;
   if(pose.Grounded){Close(ms);start=null;reopen=long.MinValue;}
   else if(start is { } s&&ms-s>=120&&before is { } b&&(b.Vy<=-.4&&pose.Vy>=.8||bounces.Contains(dt)&&b.Vy<0)){Close(Math.Max(s+40,ms-20));start=null;reopen=ms+55;}
   else if(start is null){if(ms>=reopen){start=apex=ms;peak=pose.Y;}}
   else if(pose.Y>peak){apex=ms;peak=pose.Y;}
   before=pose;
  }
  Close(t.EndMs+1);return spans;
 }
 static bool Alive(SourceTakeFile.Frame f)=>f.Health is not <=0;
 static Combat Fight(SourceTakeFile take,Ticks t)
 {
  var frames=take.Frames;var equipment=new List<ActorEquipment>();var shots=new List<long>();var tracers=new List<ActorShotTracer>();var events=new List<ActorPovEvent>();var actions=new SortedDictionary<long,ActorAction>();var ads=new List<SceneKey>();
  void Act(long ms,string kind,string? clip=null){if(actions.Count<ActorSettings.MaxActions-20)actions.TryAdd(ms,new(ms,kind,clip));}
  void Note(long ms,string kind){if(events.Count<ActorSettings.MaxPovEvents&&!(events.Count>0&&events[^1].TimeMs==ms&&events[^1].Kind==kind))events.Add(new(ms,kind));}
  string? Worn(SourceTakeFile.Frame f)=>f.HasSkin?f.Skin:take.Skins.GetValueOrDefault(f.Weapon);
  // An inspect that began shortly before the clip is still playing at its first frame.
  for(var i=t.First-1;i>=Math.Max(0,t.First-6*t.Rate);i--)
  {
   var f=frames[i];if(f.Weapon!=frames[t.First].Weapon||f.Equip||f.Shot||f.Reloading)break;
   if(f.Inspect){Note(Math.Max(0,t.StartMs+(long)Math.Floor(((double)i/t.Rate-t.In)*1000+.5)),ActorSettings.Inspect);break;}
  }
  (string Code,string? Skin)? held=null;var reload=-1;var reloading=false;var combo=0;var alive=true;
  void EndReload(long ms){if(reload>=0)events[reload]=events[reload] with{EndMs=Math.Max(events[reload].TimeMs+1,ms)};reload=-1;}
  for(var i=t.First;i<=t.Last;i++)
  {
   var f=frames[i];var ms=t.Ms(i);var gun=(Code:WeaponCode(f.Weapon,held?.Code??"AK"),Skin:Worn(f));var switched=held is { } h&&h!=gun;
   if(held is null||switched)
   {
    var when=equipment.Count>0?Math.Max(ms,equipment[^1].TimeMs+1):ms;equipment.Add(new(when,gun.Code,gun.Skin));held=gun;
   }
   var living=Alive(f);
   if(living!=alive||i==t.First&&!living){if(living)Act(ms,ActorSettings.Respawn);else{EndReload(ms);reloading=false;actions[ms]=new(ms,ActorSettings.Death,DeathClip(f.DeathZone,f.DeathYaw,f.Yaw,0));}}
   alive=living;if(!living)continue;
   if(switched||f.Equip){EndReload(ms);reloading=false;Note(ms,ActorSettings.Equip);if(switched)Act(ms,ActorSettings.Equip);}
   if(f.Reloading&&!reloading){Note(ms,ActorSettings.Reload);if(events.Count>0&&events[^1] is {Kind:ActorSettings.Reload} started&&started.TimeMs==ms){reload=events.Count-1;events[reload]=started with{EndMs=t.EndMs};}Act(ms,ActorSettings.Reload);}
   else if(!f.Reloading&&reloading)EndReload(ms);
   reloading=f.Reloading;if(f.Inspect)Note(ms,ActorSettings.Inspect);
   if(f.Shot)
   {
    EndReload(ms);
    if(gun.Code=="Melee"){Note(ms,f.Alternate?ActorSettings.AttackAlt:ActorSettings.Attack);combo=combo%4+1;Act(ms,ActorSettings.Play,"knife-"+combo);}
    else if((shots.Count==0||ms>shots[^1])&&shots.Count<ActorSettings.MaxShots)
    {
     shots.Add(ms);
     if(f.Line is { } line)
     {
      static double Tenth(double v)=>Math.Round(v,1);var a=SourceTakeFile.Scene(line.Start[0],line.Start[1],line.Start[2]);var b=SourceTakeFile.Scene(line.End[0],line.End[1],line.End[2]);
      tracers.Add(new(ms,Tenth(a.X),Tenth(a.Y),Tenth(a.Z),Tenth(b.X),Tenth(b.Y),Tenth(b.Z),line.Impact));
     }
    }
   }
  }
  // Sights: a short ramp at every change, held in between.
  var sights=frames[t.First].Scoped;var changes=new List<(long Ms,bool On)>();for(var i=t.First+1;i<=t.Last;i++)if(frames[i].Scoped!=sights)changes.Add((t.Ms(i),sights=frames[i].Scoped));
  static SceneKey Key(long ms,bool on)=>new(){TimeMs=ms,Value=[on?1:0],Ease=SceneKeyEase.Linear};
  if(frames[t.First].Scoped||changes.Count>0)
  {
   ads.Add(Key(t.StartMs,frames[t.First].Scoped));
   for(var c=0;c<changes.Count&&ads.Count+2<=SceneKeyTracks.MaxKeys;c++)
   {
    var (ms,on)=changes[c];var next=c+1<changes.Count?changes[c+1].Ms-1:t.EndMs;if(ms<=ads[^1].TimeMs||next<=ms)continue;
    ads.Add(Key(ms,!on));ads.Add(Key(Math.Min(ms+(long)AdsRampMs,next),on));
   }
  }
  return new(equipment,shots,tracers,events,[..actions.Values],ads);
 }
 // The fall that fits a hit: where it landed and which side the bullet came from.
 internal static string DeathClip(string? zone,double? bulletYaw,double bodyYaw,int variant)
 {
  if(zone=="leg")return "TP_Core_Death_Leg_Front_LG";
  var side="Front";
  if(bulletYaw is { } b){var turn=CameraMath.Wrap((b-bodyYaw)*SourceTakeFile.Degrees);side=Math.Abs(turn)>=135?"Front":Math.Abs(turn)<=45?"Back":turn>0?"Right":"Left";}
  return zone=="body"?$"TP_Core_Death_Body_{side}_SM":side=="Front"&&variant%2==1?"TP_Core_Death_Headshot01":$"TP_Core_Death_Head_{side}_SM";
 }

 // ---------- bots ----------
 static IEnumerable<SceneObject> Bots(SourceTakeFile take,SourceTakeBinding binding,string playerAgent)
 {
  var t=Range(take,binding);var frames=take.Frames;var count=0;var practice=false;
  for(var i=t.First;i<=t.Last;i++){count=Math.Max(count,frames[i].Bots.Length);practice|=frames[i].Practice;}
  var enemyOnly=practice||count<=5;
  for(var b=0;b<count;b++)
  {
   var rows=new List<Row>();var shots=new List<long>();var actions=new SortedDictionary<long,ActorAction>();var alive=true;var known=false;var crouch=0d;var crouches=false;var gun=-1;double lastDt=double.NegativeInfinity;Row? previous=null;
   for(var i=t.First;i<=t.Last;i++)
   {
    var f=frames[i];if(b>=f.Bots.Length)continue;var bot=f.Bots[b];var dt=t.Dt(i);var ms=t.StartMs+dt;var living=bot.Health>0;var reborn=false;
    if(gun<0)gun=f.BotWeapon;
    if(!known&&!living||known&&alive&&!living)
    {
     var when=known?ms:FellAt(take,t,i,b);
     // The hit zone and direction can arrive a step after the health does.
     string? zone=null;double? yaw=null;for(var k=i;k<=Math.Min(t.Last,i+4)&&(zone is null||yaw is null);k++){zone??=b<frames[k].BotZones?.Length?frames[k].BotZones![b]:null;yaw??=b<frames[k].BotYaws?.Length?frames[k].BotYaws![b]:null;}
     if(actions.Count<ActorSettings.MaxActions)actions[when]=new(when,ActorSettings.Death,DeathClip(zone??"head",yaw,bot.Yaw,b));
    }
    else if(known&&!alive&&living){reborn=true;if(actions.Count<ActorSettings.MaxActions)actions.TryAdd(ms,new(ms,ActorSettings.Respawn));}
    alive=living;known=true;
    var down=(f.BotCrouch>>b&1)!=0;crouches|=down;crouch=i==t.First?down?1:0:Math.Clamp(crouch+(down?1:-1)/(CrouchSeconds*t.Rate),0,1);
    if(living&&bot.Fired&&(shots.Count==0||ms>shots[^1])&&shots.Count<ActorSettings.MaxShots)shots.Add(ms);
    var (x,y,z)=SourceTakeFile.Scene(bot.X,bot.Y,bot.Z);var row=new Row(dt,x,y,z,SourceTakeFile.BodyYaw(bot.Yaw),SourceTakeFile.ViewPitch(bot.Pitch),z+162-60*crouch,crouch);
    // A bot that reappears somewhere else jumps there instead of sliding across the map.
    if(previous is { } p&&(reborn||Math.Abs(p.X-x)+Math.Abs(p.Y-y)+Math.Abs(p.Z-z)>300)&&dt>rows[^1].Dt+1){if(rows[^1].Dt<dt-1)rows.Add(p with{Dt=dt-1});rows.Add(row);lastDt=dt;}
    else if(rows.Count==0||i==t.Last||living&&bot.Fired||dt-lastDt>=BotStepMs){if(rows.Count>0&&rows[^1].Dt==dt)rows[^1]=row;else rows.Add(row);lastDt=dt;}
    previous=row;
   }
   if(rows.Count==0)continue;if(rows.Count==1)rows.Add(rows[0] with{Dt=Math.Max(1,t.EndMs-t.StartMs)});
   rows=Simplify(rows);var first=rows[0];var agent=BotAgent(b,enemyOnly,playerAgent);var label=AgentDisplayNames.Name(agent);
   yield return new(){Kind="actor",Name=practice?$"Practice Bot {b+1} ({label})":enemyOnly?$"Enemy Bot {b+1} ({label})":b>=4?$"Enemy Bot {b-3} ({label})":$"Ally Bot {b+1} ({label})",X=first.X,Y=first.Y,Z=first.Z,Yaw=first.Yaw,
    Actor=new(){Agent=agent,Weapon=WeaponCode(gun),IsBot=true,AimPitch=first.Pitch,Crouch=first.Crouch,Shots=shots.Count>0?shots:null,Actions=actions.Count>0?[..actions.Values]:null,Track=Encode(t.StartMs,rows,crouches)}};
  }
 }
 // When a bot that is already down at the clip's first step fell; before the recording began only its age is known.
 static long FellAt(SourceTakeFile take,Ticks t,int tick,int bot)
 {
  for(var i=tick;i>0;i--)if(bot<take.Frames[i-1].Bots.Length&&take.Frames[i-1].Bots[bot].Health>0)return Math.Max(0,t.StartMs+(long)Math.Floor(((double)i/t.Rate-t.In)*1000+.5));
  var age=bot<take.Frames[0].BotAges?.Length?take.Frames[0].BotAges![bot]??1.2:1.2;return Math.Max(0,t.StartMs-SourceTakeFile.Ms(t.In+age));
 }
 // Drops samples a straight line between their neighbours already reproduces (3 mm, 0.3 degrees), so standing bots cost nothing.
 static List<Row> Simplify(List<Row> rows)
 {
  var kept=new List<Row>{rows[0]};var from=0;var still=true;static bool Same(Row p,Row q)=>p with{Dt=0}==q with{Dt=0};
  for(var i=1;i<rows.Count-1;i++)
  {
   var a=rows[from];var b=rows[i+1];still&=Same(rows[i],a);if(still&&Same(b,a))continue;var straight=still||i-from<64;
   for(var k=from+1;straight&&k<=i;k++)
   {
    var r=rows[k];var mix=(r.Dt-a.Dt)/(b.Dt-a.Dt);double L(double p,double q)=>p+(q-p)*mix;
    straight=Math.Abs(L(a.X,b.X)-r.X)<.3&&Math.Abs(L(a.Y,b.Y)-r.Y)<.3&&Math.Abs(L(a.Z,b.Z)-r.Z)<.3&&Math.Abs(CameraMath.Wrap(a.Yaw+CameraMath.Wrap(b.Yaw-a.Yaw)*mix-r.Yaw))<.3&&Math.Abs(L(a.Pitch,b.Pitch)-r.Pitch)<.3&&Math.Abs(L(a.Crouch,b.Crouch)-r.Crouch)<.02;
   }
   if(!straight){kept.Add(rows[i]);from=i;still=true;}
  }
  kept.Add(rows[^1]);return kept;
 }
 // The teammate the runner climbs on for a boost.
 static SceneObject? Teammate(SourceTakeFile take,SourceTakeBinding binding,string playerAgent)
 {
  var t=Range(take,binding);var rows=new List<Row>();long start=0;double last=double.NegativeInfinity;
  for(var i=t.First;i<=t.Last;i++)
  {
   if(take.Frames[i].Boost is not { } m)continue;var dt=t.Dt(i);if(rows.Count==0)start=dt;else if(dt-last<BotStepMs&&i<t.Last)continue;
   var (x,y,z)=SourceTakeFile.Scene(m.X,m.Y,m.Z);var crouch=m.Crouched?1:0;last=dt;rows.Add(new(dt-start,x,y,z,SourceTakeFile.BodyYaw(m.Yaw),0,z+162-60*crouch,crouch));
  }
  if(rows.Count==0)return null;if(rows.Count==1)rows.Add(rows[0] with{Dt=1});var first=rows[0];
  return new(){Kind="actor",Name=BoostName,X=first.X,Y=first.Y,Z=first.Z,Yaw=first.Yaw,Actor=new(){Agent=BotAgent(0,false,playerAgent),Weapon="Melee",IsBot=true,Crouch=first.Crouch,Track=Encode(t.StartMs+start,Simplify(rows),true)}};
 }

 // Camera keys set while the take was made become the first campath. Lenses are vertical there and horizontal here.
 static CameraShot Campath(SourceTakeFile take,SourceTakeBinding binding,string demo)
 {
  var shot=new CameraShot{Id=Guid.NewGuid().ToString("D"),Name="Campath 1",DemoId=demo,Interpolation=CameraInterpolation.Cinematic};
  if(take.Edit is not {Keys.Count:>=2} edit)return shot;var keys=new List<CameraKey>();
  foreach(var k in edit.Keys.Where(k=>k.Seconds>=binding.InSeconds-1e-6&&k.Seconds<=binding.OutSeconds+1e-6))
  {
   var ms=Math.Min(binding.EndMs,binding.StartMs+SourceTakeFile.Ms(Math.Max(0,k.Seconds-binding.InSeconds)));if(keys.Count>0&&ms<=keys[^1].TimeMs)continue;var (x,y,z)=SourceTakeFile.Scene(k.X,k.Y,k.Z);
   keys.Add(new(){Id=Guid.NewGuid().ToString("D"),TimeMs=ms,X=x,Y=y,Z=z,Yaw=SourceTakeFile.CameraYaw(k.Yaw),Pitch=SourceTakeFile.ViewPitch(k.Pitch),Roll=CameraMath.Wrap(-k.Roll*SourceTakeFile.Degrees),
    Fov=Math.Clamp(2*Math.Atan(Math.Tan(k.Fov*Math.PI/360)*16/9)*SourceTakeFile.Degrees,10,150)});
  }
  if(keys.Count>=2){shot.Keys=keys;shot.Interpolation=edit.Interpolation switch{"linear"=>CameraInterpolation.Linear,"ease"=>CameraInterpolation.EaseInOut,_=>CameraInterpolation.Cinematic};}
  return shot;
 }
}
