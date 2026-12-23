using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// The plain grey body and arms for an agent this PC has no assets for. The shape is another agent's; it makes no claim about the missing one.
internal static class ReplayStandInRig
{
 internal const string Code="Sequoia";
 // A copy without the bundled agents takes the shape of any agent prepared on this PC, that one first.
 internal static IEnumerable<(string Code,string Root,JsonElement Entry)> Shapes(string build,Func<AgentPack,IEnumerable<JsonElement>> rows)=>
  ReplayPacks.AgentsForBuild(build).Concat(ReplayPacks.AgentsForOtherBuilds(build)).SelectMany(pack=>rows(pack).Select(entry=>(Code:entry.GetProperty("code").GetString()!,pack.Root,Entry:entry))).OrderByDescending(shape=>shape.Code==Code);
 internal const string None="No agent is prepared on this PC, so the players of this match cannot be drawn.";
 internal static readonly Material Grey=Create();
 static Material Create(){var brush=new SolidColorBrush(Color.FromRgb(150,150,150));brush.Freeze();var material=new DiffuseMaterial(brush);material.Freeze();return material;}
 // A damaged agent pack leaves its agent grey; it does not stop the match.
 internal static bool Unusable(Exception error)=>error is InvalidDataException or IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException or NotSupportedException;
}
