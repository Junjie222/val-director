namespace ValorantMvm;

// Read-only lists for the whole-match health check (Verification/MatchHealthAudit.cs).
public sealed partial class MatchData
{
 internal IReadOnlyList<(long StartMs,string Name)> EquipmentChanges(int player){var p=P(player);return p.EquipT.Zip(p.EquipName,(t,n)=>(t,n)).ToArray();}
 // Every pawn this player had: one, or several when the recording replaced it.
 internal IReadOnlyList<int> CharacterGuids(int player)=>P(player).Generations is { } g?[..g.Select(x=>x.CharacterGuid)]:[Players[player].CharacterGuid];
 // The team that won a round, or a question mark. The field is Winner in newer match data and was WinnerInferred before that.
 static readonly System.Reflection.PropertyInfo winner=typeof(MatchRound).GetProperty("Winner")??typeof(MatchRound).GetProperty("WinnerInferred")!;
 internal static char WinnerOf(MatchRound round)=>winner.GetValue(round) is char team?team:'?';
}
