namespace ValorantMvm;

// Whose side a team-coloured effect is shown from: the viewed player's, in the free camera the recording player's. An effect whose owner or
// viewer is unknown (two players of one agent that the recording does not tell apart, a match without teams) has the ally look.
static class ViewerSide
{
 internal static int Viewer(MatchData match,ReplayFrame frame)=>frame.PovCharacterGuid>0?match.IndexOfGuid(frame.PovCharacterGuid):match.RecordingPlayer;
 internal static bool Ally(MatchData match,int viewer,int owner)=>NativeVfxScene.ViewerAllyOverride??match.SameTeam(viewer,owner)??true;
 internal static bool Ally(MatchData match,ReplayFrame frame,int owner)=>Ally(match,Viewer(match,frame),owner);
}
