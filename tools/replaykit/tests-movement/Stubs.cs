using System.Text.Json;
namespace ValorantMvm;
internal record PackLayer(string Path,string Sha256,JsonElement Counts){internal int Count(string name)=>Counts.GetProperty(name).GetInt32();}
internal sealed class ReplayPack
{
 internal bool BuiltIn {get;init;}
 internal long DurationMs {get;init;}
 internal string ReplaySha256 {get;init;}="";
 internal string MatchDataSha256 {get;init;}="";
 internal string MatchDirectory {get;init;}="";
 internal PackLayer? MovementState {get;init;}
 internal string AbsentReason(string name)=>name;
}
internal static class ReplayPacks{internal static ReplayPack Active {get;}=new();internal static ReplayPack Pearl=>Active;}
internal static class CosmeticData{internal const string ReplaySha256="fixture";}
internal sealed class ReplayCache<T>{internal T Get(Func<ReplayPack,T> factory)=>factory(ReplayPacks.Active);}
internal sealed class MatchData
{
 internal sealed record Player(int CharacterGuid);
 internal Player[] Players {get;}=[];
 internal static MatchData LoadBundled()=>new();
}
