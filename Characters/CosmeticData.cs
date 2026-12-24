using System.Security.Cryptography;
using System.Text.Json;
namespace ValorantMvm;

public sealed record CosmeticAssetTuple(string Key,string Skin,string Level,string Chroma);
public sealed record CosmeticReference(int NetGuid,string? Path,long ObservedMs,int Packet,int WireLine);
public sealed record CosmeticAttachment(int Index,CosmeticReference Asset);
public sealed record CosmeticBinding(int ActorGuid,CosmeticAssetTuple? AssetTuple,CosmeticReference? SkinReference,
 CosmeticReference? LevelReference,CosmeticReference? ChromaReference,CosmeticReference? Charm,CosmeticReference? CharmLevel,
 IReadOnlyList<CosmeticAttachment> Attachments,int? OwnerGuid,long EquipStartMs,long EquipEndMs,long AppearanceObservedMs,string IdentityKey,string Status)
{
 public bool HasResolvedAppearance=>AssetTuple is not null;
 public bool CharmObserved=>Charm is not null;
}

// Offline observed weapon-actor properties, joined through the player's recorded inventory reference.
// SelectedV2 loadouts do not override a carried/picked-up weapon. Missing fields carry only earlier observations;
// explicit reference zero stays a known clear. Asset tuple identity does not establish exact animation state/phase.
public sealed class CosmeticData
{
 public const string DataSha256="f9c5880dfa295b1fb21aeda360109a2dd0a253b084c6d232cc9726f1722fc85f";
 public const string ReplaySha256="a7d26c1ed2a01dcc16070b87085a10a76ff4de0b2a0c5be4368b7e1582ba143c";
 // Content folder (cosmetic-manifest.json + library). The recorded cosmetic-data.json is per replay (ReplayPack.Cosmetics).
 public static string DataDirectory=>Path.Combine(AppContext.BaseDirectory,"source-cosmetics");
 public static bool Available=>ReplayPacks.Active.Cosmetics is { } layer&&File.Exists(layer.Path);
 sealed record Equip(long Start,long End,int Actor);
 sealed record Appearance(long Time,int Packet,CosmeticAssetTuple? Tuple,CosmeticReference? Skin,CosmeticReference? Level,
  CosmeticReference? Chroma,CosmeticReference? Charm,CosmeticReference? CharmLevel,CosmeticAttachment[] Attachments,string Identity);
 sealed record Owner(long Time,int Guid);
 sealed record Weapon(long Spawn,long Close,Appearance[] Appearances,Owner[] Owners);
 readonly Equip[][] equipment;readonly Dictionary<int,Weapon> weapons;readonly int[] characterGuids;
 // Every resolved carried-appearance tuple in the replay, earliest first (the playback prewarm list).
 public IReadOnlyList<CosmeticAssetTuple> TuplesByFirstUse()=>weapons.Values.SelectMany(w=>w.Appearances.Where(a=>a.Tuple is not null).Select(a=>(a.Time,Tuple:a.Tuple!))).GroupBy(x=>x.Tuple.Key,StringComparer.Ordinal).OrderBy(g=>g.Min(x=>x.Time)).Select(g=>g.First().Tuple).ToArray();
 // Every buddy that hung on a gun, each once, earliest first.
 public IReadOnlyList<(string Charm,string Level)> BuddiesByFirstUse()=>weapons.Values.SelectMany(w=>w.Appearances).Where(a=>a is{Charm.Path:{Length:>0},CharmLevel.Path:{Length:>0}}).OrderBy(a=>a.Time).Select(a=>(a.Charm!.Path!,a.CharmLevel!.Path!)).Distinct().ToArray();
 public IReadOnlyList<string> TupleKeysByFirstUse()=>TuplesByFirstUse().Select(t=>t.Key).ToArray();
 public CosmeticAssetTuple? Tuple(string? key)=>key is null?null:(tuples??=TuplesByFirstUse().ToDictionary(t=>t.Key,StringComparer.Ordinal)).GetValueOrDefault(key);Dictionary<string,CosmeticAssetTuple>? tuples;
 public long DurationMs{get;}public int WeaponCount=>weapons.Count;public int AssetTupleCount{get;}public IReadOnlyList<int> CharacterGuids=>characterGuids;
 CosmeticData(Equip[][] eq,Dictionary<int,Weapon> w,int[] chars,long duration,int tupleCount){equipment=eq;weapons=w;characterGuids=chars;DurationMs=duration;AssetTupleCount=tupleCount;}
 static readonly ReplayCache<CosmeticData> bundled=new();
 public static CosmeticData LoadBundled()=>bundled.Get(p=>p.BuiltIn?Load(DataDirectory):Load(p.Cosmetics??throw new InvalidDataException("This replay has no recorded cosmetics: "+p.AbsentReason("cosmetics")),p));
 static void Require(bool v,string message){if(!v)throw new InvalidDataException("Recorded cosmetics are inconsistent: "+message);}
 public static CosmeticData Load(string directory)=>Load(new PackLayer(Path.Combine(directory,"cosmetic-data.json"),DataSha256,default),ReplayPacks.Pearl);
 internal static CosmeticData Load(PackLayer layer,ReplayPack pack)
 {
  var bytes=File.ReadAllBytes(layer.Path);
  Require(bytes.Length>2&&bytes.Length<(32<<20)&&Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()==layer.Sha256,"source file hash");
  using var doc=JsonDocument.Parse(bytes);return Parse(doc.RootElement,pack,layer);
 }
 static CosmeticReference? Ref(JsonElement fields,string key)
 {
  if(!fields.TryGetProperty(key,out var f))return null;
  return new(f.GetProperty("guid").GetInt32(),f.GetProperty("path").GetString(),f.GetProperty("observed_ms").GetInt64(),
   f.GetProperty("packet").GetInt32(),f.GetProperty("wire_line").GetInt32());
 }
 // Pearl keeps its fixed counts (62 tuples, 257 weapons, roster index 8 = #1510); another replay re-derives them from its pack and
 // requires the roster to be its match roster in MatchData order.
 static CosmeticData Parse(JsonElement root,ReplayPack pack,PackLayer layer)
 {
  var builtIn=pack.BuiltIn;
  Require(root.GetProperty("schema").GetString()=="mvm-source-cosmetics-1"&&root.GetProperty("source_replay_sha256").GetString()==(builtIn?ReplaySha256:pack.ReplaySha256),"schema/replay identity");
  var duration=root.GetProperty("duration_ms").GetInt64();Require(duration==(builtIn?1016006:pack.DurationMs),"duration");
  var tuples=root.GetProperty("asset_tuples").EnumerateArray().Select(t=>new CosmeticAssetTuple(t.GetProperty("key").GetString()!,t.GetProperty("skin").GetString()!,
   t.GetProperty("level").GetString()!,t.GetProperty("chroma").GetString()!)).ToDictionary(t=>t.Key,StringComparer.Ordinal);
  Require((builtIn?tuples.Count==62:tuples.Count==layer.Count("asset_tuples"))&&tuples.Values.All(t=>t.Skin.StartsWith("/Game/",StringComparison.Ordinal)&&t.Level.StartsWith("/Game/",StringComparison.Ordinal)&&t.Chroma.StartsWith("/Game/",StringComparison.Ordinal)),"resolved source tuples");
  var ps=root.GetProperty("players").EnumerateArray().ToArray();var count=builtIn?10:pack.Counts.Players;Require(MatchTeams.CountValid(count)&&ps.Length==count,"player count");var eq=new Equip[count][];var chars=new int[count];
  for(var i=0;i<count;i++)
  {
   Require(ps[i].GetProperty("index").GetInt32()==i,"player index order");chars[i]=ps[i].GetProperty("character_guid").GetInt32();
   eq[i]=ps[i].GetProperty("equipment_intervals").EnumerateArray().Select(e=>new Equip(e.GetProperty("start_ms").GetInt64(),e.GetProperty("end_ms").GetInt64(),e.GetProperty("actor_guid").GetInt32())).ToArray();
   Require(eq[i].All(e=>e.Start<=e.End&&e.Start>=0&&e.End<=duration)&&eq[i].Zip(eq[i].Skip(1)).All(p=>p.First.End+1==p.Second.Start),"closed, ordered equipment intervals");
  }
  Require(chars.Distinct().Count()==count&&(builtIn?chars[8]==1510:layer.Counts.TryGetProperty("roster",out var roster)&&roster.EnumerateArray().Select(x=>x.GetInt32()).SequenceEqual(chars)),"character identities");
  var weapons=new Dictionary<int,Weapon>();
  foreach(var w in root.GetProperty("weapons").EnumerateArray())
  {
   var actor=w.GetProperty("actor_guid").GetInt32();var spawn=w.GetProperty("spawn_ms").GetInt64();var close=w.GetProperty("close_ms").GetInt64();
   var states=w.GetProperty("appearance_states").EnumerateArray().Select(a=>
   {
    var f=a.GetProperty("fields");CosmeticAssetTuple? tuple=null;if(a.TryGetProperty("asset_tuple_key",out var k))Require(tuples.TryGetValue(k.GetString()!,out tuple),"appearance tuple exists");
    var skin=Ref(f,"skin");var level=Ref(f,"level");var chroma=Ref(f,"chroma");var charm=Ref(f,"charm");var charmLevel=Ref(f,"charm_level");var attachments=new List<CosmeticAttachment>();
    if(f.TryGetProperty("attachments",out var at))
    {
     foreach(var u in at.GetProperty("resolved_items").EnumerateArray())
     {
      if(u.ValueKind==JsonValueKind.Null)continue;var av=u.GetProperty("value");if(!av.TryGetProperty("guid",out var ag))continue;
      attachments.Add(new(u.GetProperty("index").GetInt32(),new(ag.GetInt32(),av.GetProperty("path").GetString(),u.GetProperty("observed_ms").GetInt64(),u.GetProperty("packet").GetInt32(),u.GetProperty("wire_line").GetInt32())));
     }
    }
    Require(tuple is null||skin?.Path==tuple.Skin&&level?.Path==tuple.Level&&chroma?.Path==tuple.Chroma,"tuple is backed by the observed weapon references");
    var identity=(tuple?.Key??"unresolved")+"|charm:"+(charm is null?"unobserved":charm.NetGuid+":"+charm.Path)+"|level:"+(charmLevel is null?"unobserved":charmLevel.NetGuid+":"+charmLevel.Path)+"|attachments:"+string.Join(";",attachments.Select(t=>t.Index+":"+t.Asset.NetGuid+":"+t.Asset.Path));
    return new Appearance(a.GetProperty("time_ms").GetInt64(),a.GetProperty("packet").GetInt32(),tuple,skin,level,chroma,charm,charmLevel,attachments.ToArray(),identity);
   }).ToArray();
   var owners=w.GetProperty("owner_updates").EnumerateArray().Select(o=>new Owner(o.GetProperty("time_ms").GetInt64(),o.GetProperty("guid").GetInt32())).ToArray();
   Require(states.Length>0&&states.Zip(states.Skip(1)).All(p=>p.First.Time<=p.Second.Time)&&owners.Zip(owners.Skip(1)).All(p=>p.First.Time<=p.Second.Time),"appearance and ownership update order");
   Require(states.All(s=>s.Time>=spawn)&&close>spawn,"weapon lifetime");weapons.Add(actor,new(spawn,close,states,owners));
  }
  Require(builtIn?weapons.Count==257:weapons.Count==layer.Count("weapons"),"recorded weapon actor count");return new(eq,weapons,chars,duration,tuples.Count);
 }
 static int Last<T>(T[] a,long t,Func<T,long> time){var lo=0;var hi=a.Length;while(lo<hi){var m=(lo+hi)>>1;if(time(a[m])<=t)lo=m+1;else hi=m;}return lo-1;}
 public CosmeticBinding? At(int player,long timeMs)
 {
  if(player<0||player>=equipment.Length)throw new ArgumentOutOfRangeException(nameof(player));if(timeMs<0||timeMs>DurationMs)return null;
  var es=equipment[player];var ei=Last(es,timeMs,e=>e.Start);if(ei<0||timeMs>es[ei].End)return null;var e=es[ei];if(e.Actor==0)return null;
  CosmeticBinding Missing(string status)=>new(e.Actor,null,null,null,null,null,null,Array.Empty<CosmeticAttachment>(),null,e.Start,e.End,-1,"unresolved:"+e.Actor,status);
  if(!weapons.TryGetValue(e.Actor,out var w))return Missing("Recorded equipped ability or unsupported object; no substitute cosmetic");
  if(timeMs<w.Spawn||timeMs>=w.Close)return Missing("Recorded weapon is outside its actor lifetime");
  var ai=Last(w.Appearances,timeMs,a=>a.Time);if(ai<0)return Missing("Appearance has not been observed yet");var a=w.Appearances[ai];
  var oi=Last(w.Owners,timeMs,o=>o.Time);int? owner=oi<0?null:w.Owners[oi].Guid;
  return new(e.Actor,a.Tuple,a.Skin,a.Level,a.Chroma,a.Charm,a.CharmLevel,a.Attachments,owner,e.Start,e.End,a.Time,a.Identity,
   a.Tuple is null?"Recorded unresolved appearance":"Recorded weapon skin, level and chroma; animation phase remains reconstructed");
 }
 // The charm and its level on one weapon actor, held or on the ground.
 public (string Charm,string Level)? CharmAt(int weaponGuid,long timeMs)=>weapons.TryGetValue(weaponGuid,out var w)&&Last(w.Appearances,timeMs,a=>a.Time) is>=0 and var i&&w.Appearances[i] is{Charm.Path:{ } charm,CharmLevel.Path:{ } level}?(charm,level):null;
 // The level of the skin on one gun, or null for a plain or unknown gun. A gun has the skin it was first seen with from the start.
 public string? SkinLevelAt(int weaponGuid,long timeMs)=>weapons.TryGetValue(weaponGuid,out var w)&&w.Appearances.Length>0&&w.Appearances[Math.Max(0,Last(w.Appearances,timeMs,a=>a.Time))].Tuple is { } tuple&&!PreparedCosmetics.IsPlainGun(tuple)?tuple.Level:null;
 public int? EquipmentGuidAt(int player,long timeMs)=>At(player,timeMs)?.ActorGuid;
}
