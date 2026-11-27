using System.Globalization;
namespace ValorantMvm;

// Readable choices keep their exact clock. Typing a decimal is still a literal custom rate.
static class RenderFrameRatePresets
{
 internal sealed record Entry(string Display,string Clock)
 {
  internal string Label=>Display+" FPS";
  internal VideoFrameRate Rate=>VideoFrameRate.Parse(Clock);
 }
 internal static readonly Entry[] All=[new("24","24"),new("25","25"),new("30","30"),new("48","48"),new("50","50"),new("60","60"),new("120","120"),new("240","240"),new("300","300"),new("480","480"),new("600","600"),new("1000","1000"),new("23.976","24000/1001"),new("29.97","30000/1001"),new("59.94","60000/1001")];
 internal static string Display(VideoFrameRate rate)=>All.FirstOrDefault(p=>p.Rate==rate)?.Display??rate.Value.ToString("0.######",CultureInfo.InvariantCulture);
}
