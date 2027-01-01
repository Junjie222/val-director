using System.Runtime.CompilerServices;
namespace ValorantMvm;

// A thing often carries its effect twice, once in each team's colours, and its script shows the one that fits who is looking.
sealed partial class NativeVfx
{
 static readonly ConditionalWeakTable<Component[],(HashSet<string> Friend,HashSet<string> Foe)[]> twins=new();
 // Whether this part is the other team's version of one that stands beside it. The names of the parts, or of their systems, say which is
 // which; with nobody's side known the friendly one stays.
 internal static bool OtherSide(Component[] all,Component part,bool? ally)
 {
  if(all.Length<2||part.Particle is null)return false;var pair=twins.GetValue(all,Twins)[0];return(ally==false?pair.Friend:pair.Foe).Contains(part.Name);
 }
 static (HashSet<string> Friend,HashSet<string> Foe)[] Twins(Component[] all)
 {
  var friend=new HashSet<string>(StringComparer.Ordinal);var foe=new HashSet<string>(StringComparer.Ordinal);var parts=all.Where(c=>c.Visible&&c.Particle is not null).ToArray();
  static string Stem(string name)=>TeamWord().Replace(name.Replace("_GEN_VARIABLE","",StringComparison.Ordinal),"").Replace("_","",StringComparison.Ordinal).Replace(" ","",StringComparison.Ordinal);
  static bool Pair(string theirs,string ours)=>FoeWord().IsMatch(theirs)&&!FoeWord().IsMatch(ours)&&Stem(theirs)==Stem(ours);
  foreach(var a in parts)foreach(var b in parts)if(!ReferenceEquals(a,b)&&(Pair(a.Name,b.Name)||Pair(LastName(a.Particle!),LastName(b.Particle!)))){foe.Add(a.Name);friend.Add(b.Name);}
  return [(friend,foe)];
 }
}
