namespace ValorantMvm;

// Read-only lists for the whole-match health check (Verification/MatchHealthAudit.cs).
public sealed partial class MatchData
{
 internal IReadOnlyList<(long StartMs,string Name)> EquipmentChanges(int player){var p=P(player);return p.EquipT.Zip(p.EquipName,(t,n)=>(t,n)).ToArray();}
 internal int CharacterGuidAt(int player,long time)=>RecordedPawnAt(player,time)?.CharacterGuid??Players[player].CharacterGuid;
}
