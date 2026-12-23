namespace ValorantMvm;

// Read-only lists for the whole-match health check (Verification/MatchHealthAudit.cs).
public sealed partial class MatchData
{
 internal IReadOnlyList<(long StartMs,string Name)> EquipmentChanges(int player){var p=P(player);return p.EquipT.Zip(p.EquipName,(t,n)=>(t,n)).ToArray();}
 // Every pawn this player had: one, or several when the recording replaced it.
 internal IReadOnlyList<int> CharacterGuids(int player)=>P(player).Generations is { } g?[..g.Select(x=>x.CharacterGuid)]:[Players[player].CharacterGuid];
}
