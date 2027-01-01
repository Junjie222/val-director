using System.Text.RegularExpressions;

namespace ValorantMvm;

// How far the reading of one match is, as a share of the whole. The shares are the measured times of 18 finished reads (13 to 39 MB):
// they hardly change with the length of the match. Only the first long step counts its own percentage; the others are timed against the pace so far.
sealed class ReplayPreparationProgress(long bytes, DateTime started)
{
 static readonly (string Stage, double Share)[] Steps =
 [
  ("metadata", .005), ("decode", .22), ("envelope", .005), ("build_match", .22), ("validate_match", .12), ("build_weapon_state", .08), ("build_recorded_effects", .06),
  ("build_movement_state", .07), ("build_typed_abilities", .03), ("build_ability_layer", .04), ("build_layers", .12), ("build_cosmetics", .02), ("stage_pack", .01)
 ];
 internal const double DefaultSecondsPerMegabyte = 3.2;
 string stage = ""; double before, share, counted, shown, pace = Math.Max(20, bytes / 1048576d * DefaultSecondsPerMegabyte); DateTime since;
 internal void Report(string next, string message, DateTime now)
 {
  if (next != stage)
  {
   shown = At(now); stage = next; var index = Array.FindIndex(Steps, s => s.Stage == next);
   if (index >= 0)
   {
    before = Steps.Take(index).Sum(s => s.Share); share = Steps[index].Share; since = now; counted = 0;
    // Once a good part is done, this PC's own speed says more than the size of the file.
    if (before > .2 && (now - started).TotalSeconds is > 1 and var elapsed) pace = elapsed / before;
   }
   else if (next is "flat_map" or "validating" or "ready") { before = .99; share = 0; }
  }
  if (Regex.Match(message, @": (\d{1,3})%$") is { Success: true } match) counted = Math.Min(1, int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) / 100d);
 }
 // Never goes back and never says 100 before the match is really ready.
 internal double At(DateTime now)
 {
  var part = 0d;
  if (share > 0) { var time = Math.Max(0, (now - since).TotalSeconds) / (share * pace); part = stage == "decode" ? counted : time < .8 ? time : 1 - .2 * Math.Exp(-(time - .8) / .2); }
  return shown = Math.Clamp(before + share * part, shown, .99);
 }
 // Estimated seconds left at this PC's measured pace. It drops as stages finish and never becomes negative.
 internal double RemainingSeconds(DateTime now)
 {
  var seconds = pace * (1 - At(now));
  return double.IsFinite(seconds) ? Math.Max(0, seconds) : 0;
 }
 internal static string WithoutPercent(string message) => Regex.Replace(message, @": \d{1,3}%$", "");
}
