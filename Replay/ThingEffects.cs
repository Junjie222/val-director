using System.IO;
using System.Text.Json;
namespace ValorantMvm;

// The effects the game played on things in the world (layer "world_effects", mvm-world-effects-1): which one, on what and when, as recorded.
// How an effect looks is not part of it. EndMs: null for an effect that plays once.
sealed record ThingEffect(int ActorGuid,string Path,string ClassPath,long StartMs,long? EndMs);
sealed class ThingEffects
{
 internal const string Schema="mvm-world-effects-1";const int MaxRows=100000;const long EarlyMs=200,LateMs=1000;
 static readonly ThingEffects None=new([],0,null);
 readonly ILookup<int,ThingEffect> byActor;readonly HashSet<string> known;
 internal IReadOnlyList<ThingEffect> Rows {get;}internal int Skipped {get;}internal string? Problem {get;}
 ThingEffects(ThingEffect[] rows,int skipped,string? problem){Rows=rows;Skipped=skipped;Problem=problem;byActor=rows.ToLookup(r=>r.ActorGuid);known=rows.Select(r=>r.Path).ToHashSet(StringComparer.Ordinal);}
 static readonly ReplayCache<ThingEffects> cache=new();
 // Verification only: made-up effects in place of the replay's.
 internal static ThingEffects? CheckRows;
 internal static ThingEffects LoadBundled()=>CheckRows??cache.Get(LoadFor);
 internal static ThingEffects LoadFor(ReplayPack pack)
 {
  if(pack.WorldEffects is not { } layer)return None;
  try{return Read(LayerRows.File(layer.Path,layer.Sha256),pack.ReplaySha256);}catch(Exception e)when(LayerRows.Unreadable(e)){return new([],0,e.Message);}
 }
 // An actor number is used again later in a match, so class and time have to fit too.
 static bool Fits(ThingEffect e,AbilityData.Object o)=>e.StartMs>=o.StartMs-EarlyMs&&e.StartMs<=o.EndMsExclusive+LateMs&&e.ClassPath==NativeVfx.Package(o.ClassPath)!;
 internal IEnumerable<ThingEffect> For(AbilityData.Object o)=>byActor[o.ActorGuid].Where(e=>Fits(e,o));
 // The match says when this effect plays, so a thing without it did not play it.
 internal bool Knows(string path)=>known.Contains(NativeVfx.Package(path)!);
 internal static ThingEffects Read(byte[] json,string replaySha256)
 {
  using var doc=JsonDocument.Parse(json);var list=LayerRows.Root(doc,Schema,replaySha256).GetProperty("effects");if(list.GetArrayLength()>MaxRows)throw new InvalidDataException("too many effects on things");
  var rows=new List<ThingEffect>();var skipped=0;
  foreach(var e in list.EnumerateArray())
  {
   if(e.ValueKind!=JsonValueKind.Object||LayerRows.Text(e,"effect") is not { } path||LayerRows.Text(e,"class_path") is not { } owner||LayerRows.Ms(e,"actor_guid") is not { } guid||guid is <0 or >int.MaxValue||LayerRows.Ms(e,"start_ms") is not { } start||start<0){skipped++;continue;}
   var end=LayerRows.Ms(e,"end_ms");if(end is { } last&&last<start||end is null&&LayerRows.Text(e,"play")!="one_shot"){skipped++;continue;}
   if(path.Contains("/Characters/",StringComparison.Ordinal))rows.Add(new((int)guid,NativeVfx.Package(path)!,NativeVfx.Package(owner)!,start,end));
  }
  return new([..rows.OrderBy(r=>r.StartMs)],skipped,null);
 }
}
