namespace ValorantMvm;

sealed partial class StudioWindow
{
 CinematicSkinPanel? skinPanel;
 readonly List<List<CineSkinOverride>?> skinUndo=[],skinRedo=[];
 internal void ChooseSkin(string weapon,string? key)
 {
  if(rendering)return;
  if(key is not null&&!CinematicSkinCatalog.All.Any(s=>s.Weapon==weapon&&s.Key==key))throw new InvalidDataException("This skin is not available for that weapon.");
  EditSkins(CinematicSkins.Set(project.SkinOverrides,player,weapon,key));
  Note(key is null?"Recorded skin restored.":CinematicSkins.WeaponName(weapon)+" skin set for "+match.Players[player].Label+".");
 }
 void ResetPlayerSkins()
 {
  if(rendering)return;var remaining=project.SkinOverrides?.Where(s=>s.Player!=player).ToList();EditSkins(remaining is {Count:>0}?remaining:null);Note("Recorded skins restored for this player.");
 }
 static List<CineSkinOverride>? CopySkins(List<CineSkinOverride>? list)=>list is null?null:[..list];
 void EditSkins(List<CineSkinOverride>? next)
 {
  if((project.SkinOverrides??[]).SequenceEqual(next??[]))return;
  skinUndo.Add(CopySkins(project.SkinOverrides));if(skinUndo.Count>UndoOrderLimit)skinUndo.RemoveAt(0);skinRedo.Clear();NoteUndoable(4);
  project.SkinOverrides=next;dirty=true;skinPanel?.Sync();Refresh();
 }
 void UndoSkins()
 {
  if(skinUndo.Count==0)return;skinRedo.Add(CopySkins(project.SkinOverrides));project.SkinOverrides=skinUndo[^1];skinUndo.RemoveAt(skinUndo.Count-1);dirty=true;skinPanel?.Sync();Refresh();Note("Weapon skin choice undone.");
 }
 void RedoSkins()
 {
  if(skinRedo.Count==0)return;skinUndo.Add(CopySkins(project.SkinOverrides));project.SkinOverrides=skinRedo[^1];skinRedo.RemoveAt(skinRedo.Count-1);dirty=true;skinPanel?.Sync();Refresh();Note("Weapon skin choice restored.");
 }
 ReplayFrame WithCinematicSkin(ReplayFrame frame,int who)=>WithWorldSkins(CinematicSkins.Apply(frame,who,project.SkinOverrides));
 // Every frame the studio draws carries the choices for held third-person weapons and the hidden players (StudioPlayerVisibility.cs).
 // No choices leaves the frame untouched.
 ReplayFrame WithWorldSkins(ReplayFrame frame)=>ReferenceEquals(frame.WorldSkins,project.SkinOverrides)&&ReferenceEquals(frame.Hidden,hiddenPlayers)?frame:frame with{WorldSkins=project.SkinOverrides,Hidden=hiddenPlayers};
}
