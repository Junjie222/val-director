using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

internal static class HavenSovaMotionVerification
{
 internal static int Run(string output)
 {
  Directory.CreateDirectory(output);var checks=new Dictionary<string,bool>();
  void Check(bool ok,string name)=>checks[name]=ok;
  var a=new HavenSovaMotion.Sample(1000,new Point3D(10,20,30),170,30);
  var b=new HavenSovaMotion.Sample(1100,new Point3D(110,220,330),-170,-20);
  HavenSovaMotion.Sample[] track=[a,b];var middle=HavenSovaMotion.At(track,1050);
  Check((middle.Position-new Point3D(60,120,180)).Length<1e-9,"recorded_drone_root_interpolates_in_source_centimetres");
  Check(Math.Abs(Math.Abs(middle.YawDeg)-180)<1e-9,"drone_yaw_interpolates_the_short_arc");
  Check(HavenSovaMotion.At(track,-100).Position==a.Position&&HavenSovaMotion.At(track,9000).Position==b.Position,"drone_track_clamps_without_velocity_extrapolation");
  var later=b with{TimeMs=1500};
  Check(HavenSovaMotion.At([a,later],1499).Position==a.Position&&HavenSovaMotion.At([a,later],1500).Position==b.Position,"movement_gaps_over_250ms_cut_at_next_recorded_observation");
  Check(HavenSovaMotion.At(track,1050)==middle&&HavenSovaMotion.At(track,1000)==a&&HavenSovaMotion.At(track,1100)==b,"reverse_seek_is_stateless_and_exact_samples_are_preserved");
  var transform=HavenSovaMotion.Transform(a);var pitched=HavenSovaMotion.Transform(a with{ViewPitchDeg=89});
  Check(transform==pitched,"decoded_view_pitch_does_not_invent_native_drone_body_tilt");
  Check(transform.Transform(new Point3D())==a.Position,"source_drone_root_translation_is_preserved");
  var forward=HavenSovaMotion.Transform(a with{YawDeg=90}).Transform(new Vector3D(1,0,0));
  Check((forward-new Vector3D(0,1,0)).Length<1e-9,"source_UE_yaw_rotates_X_forward_toward_Y");
  var camera=HavenSovaMotion.Camera(a,103);
  Check(camera.X==10&&camera.Y==-20&&camera.Z==30,"drone_camera_uses_recorded_root_with_one_UE_handedness_flip");
  Check(camera.Yaw==-100&&camera.Pitch==30&&camera.Roll==0&&camera.Fov==103,"drone_camera_keeps_recorded_view_and_requested_lens");
  var wrappedCamera=HavenSovaMotion.Camera(a with{YawDeg=350,ViewPitchDeg=350},65);
  Check(wrappedCamera.Yaw==80&&wrappedCamera.Pitch==-10&&wrappedCamera.Z==a.Position.Z,"drone_camera_wraps_angles_without_primary_player_eye_height");
  var playerFrame=new ReplayFrame(162000,new CameraPose(1,2,3,4,5,0,103),13,47,true,false,"idle body source camera","Ability_Hunter_E_DeployDrone","pov_camera_only","recorded_camera",false,true,PovKind.CameraOnly,3,914);
  var droneFrame=HavenSovaMotion.WithPovCamera(playerFrame,5874,camera);
  Check(droneFrame.Camera==camera&&droneFrame.RecordedPovCamera==camera&&droneFrame.AimCamera==camera&&!droneFrame.FirstPersonWeapon&&droneFrame.Pov==PovKind.CameraOnly,"possessed_drone_reconstruction_sets_camera_and_omits_the_viewmodel");
  Check(droneFrame.Player==3&&droneFrame.PovCharacterGuid==914&&droneFrame.Magazine==13&&droneFrame.Reserve==47&&droneFrame.Equipment==playerFrame.Equipment,"drone_view_preserves_selected_player_and_recorded_inventory");
  Check(droneFrame.MotionEvidence==HavenSovaMotion.PovCameraBasis&&HavenSovaMotion.IsDronePov(droneFrame),"drone_view_labels_the_zero_eye_offset_reconstruction");
  Check(playerFrame.PovBodyGuid==914&&playerFrame.IsOwnPovOf(914)&&!playerFrame.IsOwnPovOf(1016),"ordinary_player_POV_keeps_its_recorded_body_exclusion");
  Check(droneFrame.PovBodyGuid==-1&&!droneFrame.IsOwnPovOf(914)&&!droneFrame.IsOwnPovOf(5874)&&droneFrame.PovCharacterGuid==914,"possessed_drone_camera_does_not_hide_the_remote_player_body_or_change_player_identity");
  Check(ReferenceEquals(HavenSovaMotion.WithPovCamera(droneFrame,5874,camera),droneFrame),"reapplying_the_same_drone_camera_is_idempotent");
  Check(!HavenSovaMotion.IsDronePov(droneFrame with{FirstPersonWeapon=true})&&(droneFrame with{FirstPersonWeapon=true}).PovBodyGuid==914,"a_drone_rule_with_a_held_viewmodel_is_not_treated_as_remote_body_POV");
  var worldFrame=playerFrame with{Pov=PovKind.None};
  Check(ReferenceEquals(HavenSovaMotion.WithPovCamera(worldFrame,5874,camera),worldFrame)&&ReferenceEquals(HavenSovaMotion.WithPovCamera(playerFrame,null,camera),playerFrame)&&ReferenceEquals(HavenSovaMotion.WithPovCamera(playerFrame,5874,null),playerFrame),"body_freecam_unpossessed_and_missing_motion_views_remain_unchanged");
  var droneActor=new AbilityData.Object(5874,HavenSovaMotion.DroneClass,HavenSovaMotion.DroneClass,"ability_pawn",161350,167640,true,default,0,0);
  Check(HavenSovaMotion.HideOwnDrone(droneFrame,droneActor,5874)&&!HavenSovaMotion.HideOwnDrone(droneFrame,droneActor with{ActorGuid=8586},5874)&&!HavenSovaMotion.HideOwnDrone(playerFrame,droneActor,5874)&&!HavenSovaMotion.HideOwnDrone(droneFrame with{Pov=PovKind.None},droneActor,5874),"only_the_current_possessed_drone_is_hidden_in_its_reconstructed_POV");
  const string replay="bd16ef1952fa90771513dca590873197b05d03986731677dff6a3b31ca480946";
  byte[] Bytes(object value)=>JsonSerializer.SerializeToUtf8Bytes(value);
  string Hash(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
  object Motion(object[] samples,string classPath=HavenSovaMotion.DroneClass)=>new{schema="mvm-ability-motion-1",source_replay_sha256=replay,duration_ms=2000,tracks=new[]{new{actor_guid=5874,class_path=classPath,samples}}};
  object Row(long time,double x=10)=>new{time_ms=time,location_source_cm=new[]{x,20d,30d},rotation_source_deg=new{yaw=170d},recorded_view_pitch_deg=30d};
  var valid=Bytes(Motion([Row(1000),Row(1100,110)]));
  try{var data=HavenSovaMotion.Read(valid,Hash(valid),replay,2000,1,2);Check(data.Tracks.Count==1&&data.Tracks[5874].Length==2,"motion_loader_keeps_recorded_track_and_sample_counts");}catch(Exception){Check(false,"motion_loader_keeps_recorded_track_and_sample_counts");}
  bool Reject(byte[] bytes,string? hash=null,string? identity=null,long duration=2000,int tracks=1,int samples=2)
  {try{HavenSovaMotion.Read(bytes,hash??Hash(bytes),identity??replay,duration,tracks,samples);return false;}catch(Exception e)when(e is InvalidDataException or JsonException or InvalidOperationException or KeyNotFoundException or FormatException){return true;}}
  Check(Reject(valid,new string('0',64)),"motion_hash_change_is_rejected");
  Check(Reject(valid,identity:new string('1',64)),"another_replay_cannot_supply_Haven_drone_motion");
  Check(Reject(valid,duration:3000),"motion_duration_must_match_the_active_replay");
  Check(Reject(valid,tracks:2)&&Reject(valid,samples:3),"motion_manifest_counts_are_rederived");
  Check(Reject(Bytes(Motion([Row(1100),Row(1000)]))),"decreasing_motion_timestamps_are_rejected");
  Check(Reject(Bytes(Motion([Row(1000),Row(1000)]))),"duplicate_motion_timestamps_are_rejected");
  const string Knife="/Game/Characters/Test/S0/Ability_Q/Projectile_Test_Q";
  HavenSovaMotion.Data Load(object value,int rows){var bytes=Bytes(value);return HavenSovaMotion.Read(bytes,Hash(bytes),replay,2000,1,rows);}
  AbilityData.Object Actor(string classPath,string kind)=>new(5874,classPath,classPath,kind,1000,1500,true,new(10,20,30),170,0);
  var other=Load(Motion([Row(1000),Row(1100)],Knife),2);
  Check(HavenSovaMotion.PathIn(other,Actor(HavenSovaMotion.DroneClass,"ability_pawn")) is null&&HavenSovaMotion.PathIn(other,Actor(Knife,"projectile")) is not null,"motion_is_not_bound_to_another_native_class");
  object Rows(object[] rows)=>new{schema=HavenSovaMotion.CompactSchema,source_replay_sha256=replay,duration_ms=2000,tracks=new[]{new{actor_guid=5874,class_path=Knife,source="replicated_movement",rows}}};
  var flight=Load(Rows([new object?[]{1000,0,0,100,90,45},new object?[]{1100,0,100,200,90,45}]),2);var half=HavenSovaMotion.PathIn(flight,Actor(Knife,"projectile"))!(.05);
  Check(Math.Abs(half.OffsetY-50)<1e-9&&Math.Abs(half.OffsetZ-150)<1e-9&&Math.Abs(half.M12-Math.Sqrt(.5))<1e-9&&Math.Abs(half.M13-Math.Sqrt(.5))<1e-9,"a_recorded_projectile_flies_and_points_as_recorded");
  var plain=Load(Rows([new object?[]{1000,0,0,0,null,null},new object?[]{1100,-100,0,0,null,null},new object?[]{1200,-100,0,0,null,null}]),3).Tracks[5874];
  Check(plain.All(s=>Math.Abs(Math.Abs(s.YawDeg)-180)<1e-9&&s.ViewPitchDeg is null),"without_a_recorded_angle_an_actor_looks_where_it_goes");
  Check(HavenSovaMotion.PathIn(Load(Rows([new object?[]{1000,0,0,0,0,0}]),1),Actor(Knife,"projectile")) is null,"a_single_observation_is_no_flight");
  var late=Load(Rows([new object?[]{1100,110,20,30,0,0},new object?[]{1200,210,20,30,0,0}]),2);Check(HavenSovaMotion.Flight(Actor(Knife,"projectile") with{LocationCm=new(10,-20,30)},late) is [{TimeMs:1000},{TimeMs:1100},_]&&Math.Abs(HavenSovaMotion.PathIn(late,Actor(Knife,"projectile") with{LocationCm=new(10,-20,30)})!(.05).OffsetX-60)<1e-9&&HavenSovaMotion.Path(Actor(Knife,"projectile"),late) is null,"a_flight_starts_at_the_spawn_when_the_first_row_comes_later");
  Check(Reject(Bytes(Rows([new object?[]{1100,0,0,0,0,0},new object?[]{1000,0,0,0,0,0}])))&&Reject(Bytes(Rows([new object?[]{1000,0,0},new object?[]{1100,0,0}]))),"unordered_or_short_movement_rows_are_rejected");
  const string motionHash="e7999a44501fe034321ee5aede47abe01efa6c04d8799235ec4ad5b991fcabe9";
  var fixture=Environment.GetEnvironmentVariable("MVM_SOVA_MOTION_FIXTURE");var fixtureSource=fixture is null?"not requested":"explicit fixture";
  var active=ReplayPacks.Active;
  if(!active.BuiltIn&&active.ReplaySha256==replay)
  {
   Check(active.AbilityMotion is not null,"active_Haven_pack_declares_the_recorded_drone_motion_layer");
   if(active.AbilityMotion is { } layer)
   {
    Check(layer.Sha256==motionHash&&active.DurationMs==2012411&&layer.Count("tracks")==18&&layer.Count("samples")==13524,"active_Haven_motion_layer_pins_the_actual_18_tracks_and_13524_samples");
    fixture=layer.Path;fixtureSource="active Haven ability_motion layer";
   }
  }
  if(fixture is not null)
  {
   if(new FileInfo(fixture).Length is not (>0 and <(8<<20)))throw new InvalidDataException("Sova motion fixture exceeds its bounded source-layer size.");
   var bytes=File.ReadAllBytes(fixture);var actual=HavenSovaMotion.Read(bytes,motionHash,replay,2012411,18,13524);
   Check(actual.Tracks.Count==18&&actual.Tracks.Values.Sum(x=>x.Length)==13524,"all_18_recorded_Haven_drones_keep_13524_actual_samples");
   Check(actual.Tracks.Values.All(x=>x.Length>1&&x.Zip(x.Skip(1)).All(pair=>pair.First.TimeMs<pair.Second.TimeMs)),"all_actual_drone_tracks_have_strict_recorded_clocks");
  }
  var passed=checks.Values.All(x=>x);File.WriteAllText(Path.Combine(output,"haven-sova-motion-verification.json"),JsonSerializer.Serialize(new{Passed=passed,Checks=checks,ActualRecordedMotion=fixtureSource,Scope="CPU source-motion and presentation binding only. Root, yaw and view pitch recorded; short-gap interpolation inferred; zero-eye-offset camera reconstruction explicit. No invented body pitch, GPU or native-scene acceptance."},new JsonSerializerOptions{WriteIndented=true}));
  foreach(var item in checks)Console.WriteLine((item.Value?"PASS ":"FAIL ")+item.Key);
  if(!passed)throw new InvalidOperationException("Sova motion verification failed: "+string.Join(", ",checks.Where(x=>!x.Value).Select(x=>x.Key)));
  return 0;
 }
}
