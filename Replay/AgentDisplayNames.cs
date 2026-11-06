using System.Text.RegularExpressions;

namespace ValorantMvm;

// Presentation names for the agent identities already supported by the bundled body/POV assets.
// Match/replay files and native codenames remain unchanged. Iris's cooked UIData resolves to Miks;
// the other mappings retain the existing match builders' inferred-name convention.
static class AgentDisplayNames
{
 static readonly IReadOnlyDictionary<string,string> names=new Dictionary<string,string>(StringComparer.Ordinal)
 {
  ["AggroBot"]="Gekko",["Hunter"]="Sova",["Iris"]="Miks",["Sequoia"]="Iso",["Thorne"]="Sage",
  ["Vampire"]="Reyna",["Wushu"]="Jett",["Smonk"]="Clove",["Wraith"]="Omen",["Clay"]="Raze",
  ["Grenadier"]="KAY/O",["Guide"]="Skye",["Cable"]="Deadlock",["Deadeye"]="Chamber"
 };
 static readonly Regex reference=new(@"(?<![\p{L}\p{N}_])("+string.Join("|",names.Keys.Select(Regex.Escape))+@")(?= #[0-9]+\b)",RegexOptions.CultureInvariant);
 internal static MatchPlayer Normalize(MatchPlayer player)
 {
  if(!names.TryGetValue(player.AgentCodename,out var name)||
   !string.IsNullOrWhiteSpace(player.AgentName)&&!string.Equals(player.AgentName,player.AgentCodename,StringComparison.Ordinal))return player;
  var label=player.Label;
  if(label.StartsWith(player.AgentName+" · ",StringComparison.Ordinal)||label.StartsWith(player.AgentName+" #",StringComparison.Ordinal))
   label=name+label[player.AgentName.Length..];
  return player with{AgentName=name,AgentNameInferred=player.AgentCodename!="Iris",Label=label};
 }
 // Only an agent reference followed by its numeric character GUID is presentation text. Native asset paths,
 // animation identifiers and custom player nicknames are never treated as replaceable agent tokens.
 internal static string References(string label)=>reference.Replace(label,match=>names[match.Value]);
}
