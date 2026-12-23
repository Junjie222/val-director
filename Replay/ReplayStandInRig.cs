using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// The plain grey body and arms for an agent this PC has no assets for. The shape is a bundled agent's; it makes no claim about the missing one.
internal static class ReplayStandInRig
{
 internal const string Code="Sequoia";
 internal static readonly Material Grey=Create();
 static Material Create(){var brush=new SolidColorBrush(Color.FromRgb(150,150,150));brush.Freeze();var material=new DiffuseMaterial(brush);material.Freeze();return material;}
 // A damaged agent pack leaves its agent grey; it does not stop the match.
 internal static bool Unusable(Exception error)=>error is InvalidDataException or IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException or NotSupportedException;
}
