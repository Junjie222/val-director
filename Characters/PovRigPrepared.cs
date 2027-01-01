using System.Text.Json;
using System.Windows.Media.Media3D;
using Matrix4x4=System.Numerics.Matrix4x4;
namespace ValorantMvm;

// Skins prepared on this PC (PreparedCosmetics) in the first-person library. A skin's rig is read when it is first shown, its clips come with it, and
// the clips and rigs of the last dozen skins stay in memory. A prepared skin that cannot be read is left out with its reason and the plain gun is
// shown; it never stops the picture.
internal sealed partial class PovRigAnimation
{
 internal const int PreparedBankLimit=12;
 sealed record PreparedBank(IReadOnlyList<Clip> Clips,JsonElement? Routes,IReadOnlyDictionary<string,double> Lengths);
 readonly System.Collections.Concurrent.ConcurrentDictionary<string,PreparedCosmetics.Skin> preparedSkins=new(StringComparer.Ordinal);
 internal readonly System.Collections.Concurrent.ConcurrentDictionary<string,string> PreparedFailures=new(StringComparer.Ordinal);
 readonly System.Collections.Concurrent.ConcurrentDictionary<string,PreparedBank> preparedBanks=new(StringComparer.Ordinal);readonly LinkedList<string> recentPrepared=new();
 readonly Dictionary<string,WeakReference<float[]>> preparedBuffers=new(StringComparer.Ordinal);readonly Dictionary<string,SightModel?> preparedSights=new(StringComparer.Ordinal);
 internal int PreparedBankCount=>preparedBanks.Count;
 static bool Unreadable(Exception error)=>error is InvalidDataException or IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException or NotSupportedException or IndexOutOfRangeException or OverflowException;
 // True where the key is a skin prepared on this PC that is in use here. A skin the app brings under the same key keeps its own files.
 bool EnsurePrepared(string? key)
 {
  if(key is null)return false;if(cosmeticGuns.ContainsKey(key))return preparedSkins.ContainsKey(key);
  if(PreparedFailures.ContainsKey(key)||PreparedCosmetics.Find(key) is not {Kind:"skin"} skin)return false;
  lock(gate)
  {
   if(cosmeticGuns.ContainsKey(key))return preparedSkins.ContainsKey(key);
   try
   {
    using var json=JsonDocument.Parse(ActorFixtureCatalog.ReadVerified(Path.Combine(skin.Directory,PreparedCosmetics.Rigs),skin.Hashes[PreparedCosmetics.Rigs],16<<20));var rows=json.RootElement.GetProperty("variants");
    if(json.RootElement.GetProperty("schema").GetString()!="mvm-cosmetic-rigs-1"||rows.GetArrayLength()!=1||rows[0].GetProperty("key").GetString()!=key||rows[0].GetProperty("weapon_code").GetString()!=skin.Weapon||rows[0].GetProperty("rig").ValueKind!=JsonValueKind.Object)throw new InvalidDataException("The prepared skin's model list has another form.");
    preparedSkins[key]=skin;cosmeticGuns[key]=(skin.Weapon,rows[0].Clone(),skin.Directory,"Skin prepared on this PC from the installed game; animation phase reconstructed");return true;
   }
   catch(Exception error)when(Unreadable(error)){PreparedFailures[key]=error.Message;shown.Clear();return false;}
  }
 }
 // Takes a prepared skin out of use for this session; what is shown for it is chosen again without it.
 void DropPrepared(string key,string reason)
 {
  lock(gate){if(!preparedSkins.TryRemove(key,out _))return;PreparedFailures[key]=reason;cosmeticGuns.TryRemove(key,out _);nativeClipRoutes.TryRemove(key,out _);preparedBanks.TryRemove(key,out _);recentPrepared.Remove(key);cosmeticRigCache.Remove(key);thirdPersonCache.Remove(key);preparedSights.Remove(key);cache.Clear();order.Clear();shown.Clear();}
 }
 void EnsurePreparedBank(string? key)
 {
  if(!EnsurePrepared(key))return;
  lock(gate)
  {
   if(preparedBanks.ContainsKey(key!)){if(recentPrepared.Last?.Value!=key){recentPrepared.Remove(key!);recentPrepared.AddLast(key!);}return;}
   if(!preparedSkins.TryGetValue(key!,out var skin))return;
   while(recentPrepared.Count>=PreparedBankLimit){var old=recentPrepared.First!.Value;recentPrepared.RemoveFirst();preparedBanks.TryRemove(old,out _);nativeClipRoutes.TryRemove(old,out _);cosmeticRigCache.Remove(old);preparedSights.Remove(old);}
   PreparedBank bank;try{bank=ReadPreparedBank(skin);}catch(Exception error)when(Unreadable(error)){PreparedFailures[key+" animations"]=error.Message;bank=new([],null,new Dictionary<string,double>());}
   if(skin.Weapon=="Melee"&&!SaysHowItIsHeld(bank.Routes))PreparedFailures.TryAdd(key+" animations","No animation says how this knife is held.");
   preparedBanks[key!]=bank;recentPrepared.AddLast(key!);if(bank.Routes is { } routes)nativeClipRoutes[key!]=(skin.Weapon,routes,"Clips prepared with this skin from its own classes");
  }
 }
 internal static bool SaysHowItIsHeld(JsonElement? states)=>states is { } s&&s.TryGetProperty("idle",out var idle)&&idle.TryGetProperty("arms",out _);
 float[] PreparedBuffer(string directory,JsonElement row)
 {
  var sha=row.GetProperty("sha256").GetString()!;if(preparedBuffers.TryGetValue(sha,out var weak)&&weak.TryGetTarget(out var held))return held;
  var bytes=File.ReadAllBytes(Pin(row,directory));if(bytes.Length is 0 or >64<<20||bytes.Length%4!=0)throw new InvalidDataException("A prepared clip file has an unknown form.");
  var floats=new float[bytes.Length/4];Buffer.BlockCopy(bytes,0,floats,0,bytes.Length);preparedBuffers[sha]=new(floats);return floats;
 }
 static Clip PreparedClip(JsonElement c,float[] buffer,int first)
 {
  string? Text(string name)=>c.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString():null;var bones=c.GetProperty("bones").EnumerateArray().Select(x=>x.GetString()!).ToArray();
  var clip=new Clip(c.GetProperty("name").GetString()!,c.GetProperty("target").GetString()!,c.GetProperty("weapon").GetString()!,c.GetProperty("state").GetString()!,c.GetProperty("byte_offset").GetInt32()/4,c.GetProperty("frames").GetInt32(),c.GetProperty("length").GetDouble(),c.GetProperty("rate").GetDouble(),bones,c.GetProperty("keyed").GetString()!,c.GetProperty("reliable").GetString()!,c.TryGetProperty("additive",out var ad)&&ad.ValueKind==JsonValueKind.True,Text("reference"),c.TryGetProperty("reference_frame",out var rf)?rf.GetInt32():0,Text("slot"),Text("additive_type"),buffer){FromSourceMelee=true,Standalone=true};
  if(clip.Frames<1||clip.Frames>8192||bones.Length is <1 or >1024||clip.Keyed.Length!=bones.Length||clip.Reliable.Length!=bones.Length||clip.Offset<first||clip.Offset+(long)clip.Frames*bones.Length*10>buffer.Length||!double.IsFinite(clip.Rate)||clip.Rate<0||clip.Rate>1000||!double.IsFinite(clip.Length)||clip.Length<0)throw new InvalidDataException("A prepared clip's bounds are invalid: "+clip.Name);
  return clip;
 }
 // An additive clip needs its own reference pose from the same folder; without it the clip is left out and the plain gun's stays.
 List<Clip> WithReferences(List<Clip> bank)
 {
  foreach(var clip in bank.Where(c=>c.Additive))clip.SourceReference=bank.FirstOrDefault(c=>c.Target==clip.Target&&c.Name==clip.Reference&&c!=clip);
  bank.RemoveAll(c=>c.Additive&&c.SourceReference is null);foreach(var clip in bank.Where(c=>c.Additive))clip.ScaleFaults=DoubledScale(clip,clip.SourceReference!);
  foreach(var clip in bank.Where(c=>c.Name.EndsWith("_Frame0",StringComparison.Ordinal)))clip.ScaleFaults??=bank.FirstOrDefault(c=>c.Target==clip.Target&&c.Name==clip.Name[..^7])?.ScaleFaults;
  return bank;
 }
 PreparedBank ReadPreparedBank(PreparedCosmetics.Skin skin)
 {
  if(!skin.Hashes.TryGetValue(PreparedCosmetics.Clips,out var sha))return new([],null,new Dictionary<string,double>());
  using var json=JsonDocument.Parse(ActorFixtureCatalog.ReadVerified(Path.Combine(skin.Directory,PreparedCosmetics.Clips),sha,16<<20));var r=json.RootElement;
  if(r.GetProperty("schema").GetString()!="mvm-prepared-clips-1"||r.GetProperty("weapon_code").GetString()!=skin.Weapon)throw new InvalidDataException("The prepared skin's animation list has another form.");
  var bank=WithReferences(r.GetProperty("clips").EnumerateArray().Select(c=>PreparedClip(c,PreparedBuffer(skin.Directory,c),0)).ToList());
  var states=new Dictionary<string,Dictionary<string,string>>(StringComparer.Ordinal);var lengths=new Dictionary<string,double>(StringComparer.Ordinal);
  foreach(var state in r.GetProperty("states").EnumerateObject())foreach(var target in state.Value.EnumerateObject())
   if(target.Name is "arms" or "gun" or "gun_core"&&bank.FirstOrDefault(c=>c.Target==target.Name&&c.Name==target.Value.GetString()) is { } clip)
   {
    if(!states.TryGetValue(state.Name,out var targets))states[state.Name]=targets=new(StringComparer.Ordinal);targets[target.Name]=clip.Name;lengths[state.Name]=Math.Max(lengths.GetValueOrDefault(state.Name),clip.Length);
   }
  return new(bank,states.Count==0?null:JsonSerializer.SerializeToElement(states),lengths);
 }
 // The skin's own zoom sight; null where it uses the gun's.
 SightModel? PreparedSight(string? key)
 {
  if(key is null||!preparedSkins.TryGetValue(key,out var skin)||!skin.Hashes.TryGetValue(PreparedCosmetics.Sights,out var sha))return null;if(preparedSights.TryGetValue(key,out var cached))return cached;
  try
  {
   using var json=JsonDocument.Parse(ActorFixtureCatalog.ReadVerified(Path.Combine(skin.Directory,PreparedCosmetics.Sights),sha,16<<20));var r=json.RootElement;if(r.GetProperty("schema").GetString()!="mvm-pov-sights-1")throw new InvalidDataException("The prepared skin's sight has another form.");
   var buffer=PreparedBuffer(skin.Directory,r.GetProperty("animation_binary"));var bank=WithReferences(r.GetProperty("clips").EnumerateArray().Select(c=>PreparedClip(c,buffer,4)).ToList());
   return preparedSights[key]=ReadSight(key+" sight",r.GetProperty("sights")[0],skin.Directory,name=>bank.First(c=>c.Target=="sight"&&c.Name==name));
  }
  catch(Exception error)when(Unreadable(error)){PreparedFailures[key+" sight"]=error.Message;return preparedSights[key]=null;}
 }
 // Buddies: parts on the gun's own Gun_Buddy bone, with the ring some skins bring for it. The recorded match says which buddy a gun wears;
 // its small pendulum swing is inferred from the recorded look change, gait and recoil. It stays fixed when the player is still.
 internal const string BuddyBone="Gun_Buddy";
 internal sealed record BuddySocket(Matrix4x4 At,string? Skin);
 readonly Dictionary<string,Attachment[]> buddies=new(StringComparer.Ordinal);readonly Dictionary<string,Attachment?> buddyRings=new(StringComparer.Ordinal);
 static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Model3D,BuddySocket> buddySockets=new();
 static void RegisterBuddySocket(Model3DGroup model,Rig rig,Matrix4x4[] pose,string? skin){if(Array.IndexOf(rig.Names,BuddyBone) is>=0 and var bone)buddySockets.AddOrUpdate(model,new(pose[bone],skin));}
 internal static BuddySocket? BuddySocketOf(Model3D model)=>buddySockets.TryGetValue(model,out var socket)?socket:null;
 Attachment[] BuddyParts(string key)
 {
  if(buddies.TryGetValue(key,out var cached))return cached;if(PreparedCosmetics.FindBuddy(key) is not { } buddy)return [];
  try
  {
   using var json=JsonDocument.Parse(ActorFixtureCatalog.ReadVerified(Path.Combine(buddy.Directory,PreparedCosmetics.Rigs),buddy.Hashes[PreparedCosmetics.Rigs],16<<20));var r=json.RootElement;if(r.GetProperty("schema").GetString()!="mvm-buddy-1")throw new InvalidDataException("The prepared buddy has another form.");
   return buddies[key]=r.GetProperty("parts").EnumerateArray().Select((row,i)=>new Attachment(BuddyBone,null,ReadRig(key+" buddy "+i,row,buddy.Directory,true),false,SocketTransform(row),null,true)).ToArray();
  }
  catch(Exception error)when(Unreadable(error)){PreparedFailures[key]=error.Message;return buddies[key]=[];}
 }
 Attachment? BuddyRing(string? skin)
 {
  if(skin is null||!preparedSkins.ContainsKey(skin)||!cosmeticGuns.TryGetValue(skin,out var source)||!source.Entry.TryGetProperty("buddy_mount",out var row)||row.ValueKind!=JsonValueKind.Object)return null;if(buddyRings.TryGetValue(skin,out var cached))return cached;
  try{return buddyRings[skin]=new(BuddyBone,null,ReadRig(skin+" buddy mount",row,source.Directory,true),false,Matrix4x4.Identity,null,true);}catch(Exception error)when(Unreadable(error)){PreparedFailures[skin+" buddy mount"]=error.Message;return buddyRings[skin]=null;}
 }
 int AddBuddy(Model3DGroup model,string key,string? skin,Matrix4x4 at,Matrix4x4? swing=null)
 {
  var parts=BuddyParts(key);if(parts.Length==0)return 0;var count=0;
  var place=at;if(swing is { } turn&&turn!=Matrix4x4.Identity){var pin=at.Translation;place=at*Matrix4x4.CreateTranslation(-pin)*turn*Matrix4x4.CreateTranslation(pin);}
  foreach(var part in BuddyRing(skin) is { } ring?[ring,..parts]:parts){Skin(model,part.Rig,World(part.Rig,part.Rig.Bind),part.SocketTransform*place);count+=part.Rig.Parts.Length;}return count;
 }
 // Small gun-buddy swing in camera space: opposite the recorded look rate, plus a gentle stride swing while moving. No physics state is carried
 // between frames, so seek and render stay deterministic; the bounds keep the charm from crossing the weapon.
 Matrix4x4 BuddySwing(ReplayFrame frame,int player)
 {
  double yawRate=0,pitchRate=0,speed=0,cycle=0;
  if(frame.ActorView is { } actor){speed=actor.Speed;cycle=actor.Cycle;}
  else if(player>=0&&player<match.Players.Count)
  {
   var now=match.Sample(player,frame.TimeMs);var earlier=Math.Max(0,frame.TimeMs-60);
   if(now is {Alive:true} n&&earlier<frame.TimeMs&&match.Sample(player,earlier) is {Alive:true} before)
   {
    var seconds=(frame.TimeMs-earlier)/1000d;yawRate=CameraMath.Wrap(n.ViewYawDeg-before.ViewYawDeg)/seconds;pitchRate=(n.ViewPitchDeg-before.ViewPitchDeg)/seconds;
   }
   var plan=motion.Sample(player,frame.TimeMs);speed=plan.SpeedCmPerSecond;cycle=plan.Cycle;
  }
  var walking=Math.Clamp(speed/450d,0,1);
  var side=-Math.Clamp(yawRate*.012,-6d,6d)+Math.Sin(cycle*2*Math.PI)*2.2*walking;
  var front=Math.Clamp(pitchRate*.01,-4d,4d)+Math.Sin(cycle*4*Math.PI)*1.2*walking;
  if(!double.IsFinite(side)||!double.IsFinite(front)||Math.Abs(side)<1e-4&&Math.Abs(front)<1e-4)return Matrix4x4.Identity;
  return Matrix4x4.CreateRotationX((float)(side*Math.PI/180))*Matrix4x4.CreateRotationY((float)(front*Math.PI/180));
 }
 // The buddy on a third-person gun, in that gun's own space; null where the buddy is not prepared.
 internal Model3DGroup? ThirdPersonBuddy(string key,BuddySocket socket)
 {
  lock(gate){var model=new Model3DGroup();if(AddBuddy(model,key,socket.Skin,socket.At)==0)return null;model.Freeze();return model;}
 }
 // What is shown for a recorded skin, once per combination.
 readonly System.Collections.Concurrent.ConcurrentDictionary<string,ShownSkin> shown=new(StringComparer.Ordinal);int shownRevision=-1;
 internal ShownSkin Shown(CosmeticAssetTuple tuple)
 {
  // A skin's animations are only read when it is first held, so what they lack is asked each time.
  var said=ShownAs(tuple);return said.Key is { } key&&(preparedSkins.ContainsKey(key)||!cosmeticGuns.ContainsKey(key))&&PreparedCosmetics.Find(key) is { } made?SkinChoice.Honest(said,made,PreparedFailures.ContainsKey(key+" animations")):said;
 }
 ShownSkin ShownAs(CosmeticAssetTuple tuple)
 {
  var revision=PreparedCosmetics.Revision;if(shownRevision!=revision){shown.Clear();shownRevision=revision;}
  return shown.GetOrAdd(tuple.Key,_=>
  {
   if(cosmeticGuns.ContainsKey(tuple.Key))return SkinChoice.Itself(tuple);var there=new List<SkinChoice.Candidate>();
   foreach(var (key,row) in cosmeticGuns)if(!preparedSkins.ContainsKey(key)&&!sourceMeleeKeys.Contains(key)&&Tuple(key,row.Entry) is { } own)there.Add(new(key,own,own.Chroma.EndsWith("_Standard_PrimaryAsset",StringComparison.OrdinalIgnoreCase)));
   foreach(var (key,skin) in PreparedCosmetics.All)if(skin is {Kind:"skin",Tuple:{ } own}&&!PreparedFailures.ContainsKey(key)&&!there.Any(c=>c.Key==key))there.Add(new(key,own,skin.DefaultVariant));
   return SkinChoice.Choose(tuple,PreparedCosmetics.Find(tuple.Key) is {Kind:"default"},there);
  });
  static CosmeticAssetTuple? Tuple(string key,JsonElement entry)=>entry.TryGetProperty("source_tuple",out var t)&&t.ValueKind==JsonValueKind.Object&&t.TryGetProperty("skin",out var s)&&t.TryGetProperty("level",out var l)&&t.TryGetProperty("chroma",out var c)&&s.ValueKind==JsonValueKind.String&&l.ValueKind==JsonValueKind.String&&c.ValueKind==JsonValueKind.String?new(key,s.GetString()!,l.GetString()!,c.GetString()!):null;
 }
 internal (Model3DGroup Model,PoseInfo Info)? Sample(ReplayFrame frame,string? forceState=null,double? forceSeconds=null,bool useRecordedCosmetic=false)
 {
  try{return SampleRig(frame,forceState,forceSeconds,useRecordedCosmetic);}
  catch(Exception error)when(GeneralPovWeapon.CosmeticKey(frame) is { } key&&preparedSkins.ContainsKey(key)&&Unreadable(error)){DropPrepared(key,error.Message);return SampleRig(frame,forceState,forceSeconds,useRecordedCosmetic);}
 }
 internal Model3DGroup? ThirdPersonCosmetic(string? key)
 {
  key=CinematicSkinCatalog.CanonicalKey(key);EnsurePrepared(key);
  try{return ThirdPersonRig(key);}
  catch(Exception error)when(key is not null&&preparedSkins.ContainsKey(key)&&Unreadable(error)){DropPrepared(key,error.Message);return null;}
 }
}
