namespace ValorantMvm;

// Unknown teams are an explicit replay-data state, never an invented ally/enemy assignment.
internal static class MatchTeams
{
 // A match holds 1 to 10 players: people leave early, and custom games start with fewer or with uneven teams.
 internal const int MaxPlayers=10;
 internal static bool CountValid(int players)=>players is >=1 and <=MaxPlayers;
 internal static bool Known(char team)=>team is 'A' or 'B';
 // status = team_evidence.status of an import (recorded, inferred, unavailable; null = none written). A player may stay '?' next to known
 // teams only when the evidence lists them in unresolved_players.
 internal static bool RosterValid(IReadOnlyList<MatchPlayer> players,string? status,IReadOnlyCollection<int> unresolved)
 {
  if(!CountValid(players.Count)||players.Any(p=>!Known(p.Team)&&(p.Team!='?'||p.TeamInferred)))return false;
  var open=players.Where(p=>!Known(p.Team)).Select(p=>p.Index).ToArray();if(open.Length==0)return true;
  return status=="unavailable"?open.Length==players.Count:status is "recorded" or "inferred"&&open.Length<players.Count&&open.SequenceEqual(unresolved.Order());
 }
 internal static bool? Relation(MatchPlayer first,MatchPlayer second)
 {
  if(first.Index==second.Index&&first.CharacterGuid==second.CharacterGuid)return true;
  return Known(first.Team)&&Known(second.Team)?first.Team==second.Team:null;
 }
 // The one rule for every look that has an ally and an enemy version: an unknown relation (unknown team, or a free camera without a player)
 // is drawn like the viewer's own team. Sounds do not use it: an ally-only or enemy-only sound stays silent when the relation is unknown.
 internal static bool LooksAllied(bool? relation)=>relation??true;
}
