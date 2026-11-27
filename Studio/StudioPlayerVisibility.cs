namespace ValorantMvm;

// Player visibility in the Studio (PlayerVisibility.cs): the player strip's context menu edits project.HiddenPlayers through the editor
// history (undo source 5), and every frame the studio draws or renders carries the matching HiddenPlayers object.
sealed partial class StudioWindow
{
 readonly List<List<int>?> visibilityUndo=[],visibilityRedo=[];
 HiddenPlayers? hiddenPlayers;
 internal IReadOnlyList<int> HiddenPlayersForChecks=>project.HiddenPlayers??[];
 internal void SetPlayerVisibility(int index,PlayerVisibility.Command command)
 {
  if(replay.SourceMap is not null||rendering||index<0||index>=match.Players.Count)return;
  var next=PlayerVisibility.Apply(project.HiddenPlayers,command,index,match.Players.Count);if(PlayerVisibility.Same(project.HiddenPlayers,next))return;
  visibilityUndo.Add(project.HiddenPlayers is null?null:[..project.HiddenPlayers]);if(visibilityUndo.Count>UndoOrderLimit)visibilityUndo.RemoveAt(0);visibilityRedo.Clear();NoteUndoable(5);
  ApplyHidden(next);
  var label=match.Players[index].Label;Note(command switch{PlayerVisibility.Command.ShowOnly=>"Showing only "+label+".",PlayerVisibility.Command.Hide=>label+" hidden.",PlayerVisibility.Command.Show=>label+" shown.",_=>"All players shown."});
 }
 void ApplyHidden(List<int>? next){project.HiddenPlayers=next;SyncHidden();SyncMatchFeed();dirty=true;Refresh();}
 // Rebuilds the frame object and the strip's dimming from the project (load, edit, undo).
 void SyncHidden(){hiddenPlayers=PlayerVisibility.For(project.HiddenPlayers,match);if(sandboxFeed is null)strip.SetHidden(project.HiddenPlayers);}
 void UndoVisibility()
 {if(visibilityUndo.Count==0)return;visibilityRedo.Add(project.HiddenPlayers is null?null:[..project.HiddenPlayers]);var back=visibilityUndo[^1];visibilityUndo.RemoveAt(visibilityUndo.Count-1);ApplyHidden(back);Note("Player visibility undone.");}
 void RedoVisibility()
 {if(visibilityRedo.Count==0)return;visibilityUndo.Add(project.HiddenPlayers is null?null:[..project.HiddenPlayers]);var next=visibilityRedo[^1];visibilityRedo.RemoveAt(visibilityRedo.Count-1);ApplyHidden(next);Note("Player visibility restored.");}
 void ClearVisibilityHistory(){visibilityUndo.Clear();visibilityRedo.Clear();}
 // Player tags follow visibility: a hidden player has no tag in the viewport either.
 IReadOnlyList<(string Label,System.Windows.Media.Media3D.Point3D NativeHeadCm,uint Argb)> VisibleTags(long t)=>match.Tags(t,-1,hiddenPlayers?.Indexes);
}
