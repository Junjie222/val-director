using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
namespace ValorantMvm;

// Draft fields commit together as one undoable campath edit. Playback refreshes never overwrite a draft.
sealed class BoneCameraPanel : StackPanel
{
 internal sealed record Target(int Index,string Label,string? ActorId=null);
 readonly ComboBox actors=new(){Name="BoneCameraActor",DisplayMemberPath="Label",IsTextSearchEnabled=true},bones=new(){Name="BoneCameraBone",IsTextSearchEnabled=true,MaxDropDownHeight=300};
 readonly CheckBox rotation=new(){Name="BoneCameraFollowRotation",Content="Follow bone rotation",IsChecked=true,Margin=new(8,4,0,4)};
 readonly TextBox[] offsets=new TextBox[6];readonly TextBlock status=new(){Name="BoneCameraStatus",TextWrapping=TextWrapping.Wrap,Margin=new(8,4,8,6),FontSize=11};
 IReadOnlyList<Target> targets;readonly Func<Target,IReadOnlyList<string>> names;readonly Action<BoneCameraAttachment?> apply;
 string[] available=[];BoneCameraAttachment? shown;bool synced,syncing,savedTargetMissing;string? owner;
 internal void SetOwner(string shotId){if(owner==shotId)return;owner=shotId;synced=false;}
 public BoneCameraPanel(IReadOnlyList<Target> targets,Func<Target,IReadOnlyList<string>> names,Action<BoneCameraAttachment?> apply)
 {
  Name="BoneCameraPanel";this.targets=targets;this.names=names;this.apply=apply;actors.ItemsSource=targets;
  Props.Row(this,"Character",actors,"Character whose evaluated body rig supplies the attachment");Props.Row(this,"Bone / body part",bones,"Actual bones in this character's rig; type to search the list");
  actors.SelectionChanged+=(s,e)=>{if(!syncing)LoadBones(null);};
  string[] labels=["X (cm)","Y (cm)","Z (cm)","Yaw (degrees)","Pitch (degrees)","Roll (degrees)"];
  for(var r=0;r<2;r++)
  {
   var fields=new UniformGrid{Rows=1};for(var i=r*3;i<r*3+3;i++){var box=new TextBox{Name="BoneCameraOffset"+i,Text="0",MinWidth=0,Margin=new(0,0,i%3==2?0:3,0),ToolTip=labels[i]+". Attach uses all six fields."};offsets[i]=box;fields.Children.Add(box);}
   Props.Row(this,r==0?"Offset":"Rotation",fields,r==0?"X, Y and Z in centimetres along the body part's own axes. Move the lens outside the body with it.":"Yaw, pitch and roll in degrees. With Follow bone rotation off, the camera keys turn the camera.");
  }
  Children.Add(rotation);
  var buttons=new StackPanel{Orientation=Orientation.Horizontal,Margin=new(8,4,8,2)};
  var attach=new Button{Name="ApplyBoneCamera",Content="Attach",Padding=new(8,3,8,3)};attach.Click+=(s,e)=>Commit();buttons.Children.Add(attach);
  var detach=new Button{Name="DetachBoneCamera",Content="Detach",Padding=new(8,3,8,3),Margin=new(6,0,0,0)};detach.Click+=(s,e)=>apply(null);buttons.Children.Add(detach);Children.Add(buttons);Children.Add(status);
 }
 Target? FindTarget(BoneCameraAttachment a)=>a.ActorId is not null?targets.FirstOrDefault(t=>t.ActorId==a.ActorId):targets.FirstOrDefault(t=>t.ActorId is null&&t.Index==a.PlayerIndex);
 internal void SetTargets(IReadOnlyList<Target> next)
 {
  if(targets.Count==next.Count&&targets.SequenceEqual(next))return;
  var prev=actors.SelectedItem as Target;var prevBone=bones.SelectedItem as string;
  targets=next;synced=false;
  syncing=true;try
  {
   actors.ItemsSource=targets;
   if(shown is { } a){actors.SelectedItem=FindTarget(a);LoadBones(a.Bone);savedTargetMissing=actors.SelectedItem is null||!available.Contains(a.Bone,StringComparer.Ordinal);}
   else if(prev is not null)
   {
    actors.SelectedItem=(prev.ActorId is not null?targets.FirstOrDefault(t=>t.ActorId==prev.ActorId):targets.FirstOrDefault(t=>t.ActorId is null&&t.Index==prev.Index))??targets.FirstOrDefault();
    if(actors.SelectedItem is not null)LoadBones(prevBone);
   }
  }finally{syncing=false;}
 }
 internal void Initialize(int preferredPlayer,string? preferredActorId=null)
 {
  if(actors.SelectedItem is Target current&&targets.Contains(current))return;
  actors.SelectedItem=(preferredActorId is not null?targets.FirstOrDefault(t=>t.ActorId==preferredActorId):null)??targets.FirstOrDefault(t=>t.Index==preferredPlayer)??targets.FirstOrDefault();
 }
 void LoadBones(string? wanted)
 {
  available=[];bones.ItemsSource=null;
  if(actors.SelectedItem is not Target target)return;
  try{available=names(target).ToArray();bones.ItemsSource=available;if(wanted is not null&&available.Contains(wanted,StringComparer.Ordinal))bones.SelectedItem=wanted;else bones.SelectedItem=available.FirstOrDefault(n=>n.Equals("Head",StringComparison.OrdinalIgnoreCase))??available.FirstOrDefault();status.Text=available.Length==0?"No rig bones are available for this character.":wanted is not null&&!available.Contains(wanted,StringComparer.Ordinal)?$"Saved bone '{wanted}' is unavailable. Choose another and press Attach.":"";}
  catch(Exception error){status.Text="Bone list unavailable: "+error.Message;}
 }
 internal void Sync(BoneCameraAttachment? attachment,bool following,bool resolved,bool locked)
 {
  IsEnabled=!locked;
  if(!synced||shown!=attachment)
  {
   syncing=true;try
   {
    shown=attachment;synced=true;
    if(attachment is {} a)
    {
     actors.SelectedItem=FindTarget(a);LoadBones(a.Bone);savedTargetMissing=actors.SelectedItem is null||!available.Contains(a.Bone,StringComparer.Ordinal);
     float[] values=[a.X,a.Y,a.Z,a.Yaw,a.Pitch,a.Roll];for(var i=0;i<6;i++)offsets[i].Text=values[i].ToString("R",CultureInfo.InvariantCulture);rotation.IsChecked=a.FollowRotation;
    }
    else{savedTargetMissing=false;for(var i=0;i<6;i++)offsets[i].Text="0";rotation.IsChecked=true;}
   }finally{syncing=false;}
  }
  if(attachment is not null)status.Text=savedTargetMissing?$"Saved target '{attachment.Bone}' is unavailable. Select a replacement and Apply; the camera uses its authored fallback.":!following?"Attachment saved. Enable Follow campath to preview it.":resolved?$"Following {attachment.Bone} at the replay time.":"Target has no usable bone pose here; using the authored camera fallback.";
  else if(actors.SelectedItem is null)status.Text="Expand this section to choose a character and a rig bone.";
 }
 internal void Commit()
 {
  try
  {
   if(actors.SelectedItem is not Target target||bones.SelectedItem is not string bone||!available.Contains(bone,StringComparer.Ordinal))throw new InvalidDataException("Choose an available character and rig bone.");
   var v=new float[6];for(var i=0;i<6;i++)if(!float.TryParse(offsets[i].Text,NumberStyles.Float,CultureInfo.InvariantCulture,out v[i]))throw new InvalidDataException("Offsets must be finite numbers (use a dot for decimals).");
   var attachment=new BoneCameraAttachment(target.Index,bone,v[0],v[1],v[2],v[3],v[4],v[5],rotation.IsChecked==true,target.ActorId);BoneCamera.Validate(attachment);apply(attachment);
  }catch(InvalidDataException error){status.Text=error.Message;}
 }
}
