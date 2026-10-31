namespace ValorantMvm;

// Unknown teams are an explicit replay-data state, never an invented ally/enemy assignment.
internal static class MatchTeams
{
 internal static bool Known(char team)=>team is 'A' or 'B';
 internal static bool RosterValid(IReadOnlyList<MatchPlayer> players,bool allowUnknown)
 {
  if(players.Count!=10)return false;
  if(players.All(p=>Known(p.Team)))return players.Count(p=>p.Team=='A')==5&&players.Count(p=>p.Team=='B')==5;
  return allowUnknown&&players.All(p=>p.Team=='?'&&!p.TeamInferred);
 }
 internal static bool? Relation(MatchPlayer first,MatchPlayer second)
 {
  if(first.Index==second.Index&&first.CharacterGuid==second.CharacterGuid)return true;
  return Known(first.Team)&&Known(second.Team)?first.Team==second.Team:null;
 }
}
