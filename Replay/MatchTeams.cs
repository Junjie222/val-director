namespace ValorantMvm;

// Unknown teams are an explicit replay-data state, never an invented ally/enemy assignment.
internal static class MatchTeams
{
 // A match holds 1 to 10 players: people leave early, and custom games start with fewer or with uneven teams.
 internal const int MaxPlayers=10;
 internal static bool CountValid(int players)=>players is >=1 and <=MaxPlayers;
 internal static bool Known(char team)=>team is 'A' or 'B';
 internal static bool RosterValid(IReadOnlyList<MatchPlayer> players,bool allowUnknown)
 {
  if(!CountValid(players.Count))return false;
  if(players.All(p=>Known(p.Team)))return true;
  return allowUnknown&&players.All(p=>p.Team=='?'&&!p.TeamInferred);
 }
 internal static bool? Relation(MatchPlayer first,MatchPlayer second)
 {
  if(first.Index==second.Index&&first.CharacterGuid==second.CharacterGuid)return true;
  return Known(first.Team)&&Known(second.Team)?first.Team==second.Team:null;
 }
}
