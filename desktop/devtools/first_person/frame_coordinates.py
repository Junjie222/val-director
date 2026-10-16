"""Original stdlib numeric validation. No renderer, game API or default eye/FOV/rig.

UE points are centimetres. The existing native diagnostic basis is (UE.y, UE.x,
UE.z). A basis conversion alone does not align an independently authored map.
"""
import math,sys
from pathlib import Path
PROJECT=Path(r'C:\Users\USER\Documents\code\01_My_Projects\WIP\Valorant-MVM')

def vector(value):
 if not isinstance(value,(list,tuple)) or len(value)!=3 or any(type(v) not in (int,float) or not math.isfinite(v) or abs(v)>1_000_000 for v in value):raise ValueError('Expected three finite coordinates within existing scene bounds')
 return tuple(float(v) for v in value)
def sub(a,b):return tuple(x-y for x,y in zip(a,b))
def dot(a,b):return sum(x*y for x,y in zip(a,b))
def cross(a,b):return (a[1]*b[2]-a[2]*b[1],a[2]*b[0]-a[0]*b[2],a[0]*b[1]-a[1]*b[0])
def unit(a):
 length=math.sqrt(dot(a,a))
 if length<1e-9:raise ValueError('Degenerate/collinear landmarks')
 return tuple(v/length for v in a)
def ue_to_native_cm(value):
 x,y,z=vector(value);return y,x,z
def packed_direction_native(yaw,pitch):
 if type(yaw) not in (int,float) or type(pitch) not in (int,float) or not math.isfinite(yaw) or not math.isfinite(pitch):raise ValueError('Expected finite packed movement angles')
 y,p=math.radians(yaw),math.radians(pitch)
 return ue_to_native_cm((math.cos(y)*math.cos(p),math.sin(y)*math.cos(p),math.sin(p)))
def basis(points):
 first=sub(points[1],points[0]);e1=unit(first);second=sub(points[2],points[0]);e2=unit(tuple(v-dot(second,e1)*u for v,u in zip(second,e1)));return (e1,e2,cross(e1,e2))
def validate_landmarks(world_points_cm,model_points_cm,world_map_id,model_map_id,tolerance_cm):
 """Fit first three corresponding landmarks, then validate at least one held out.

 Target scene units must be explicitly supplied as centimetres. No game/map
 landmarks are fabricated by this function. Returned residuals measure numeric
 correspondence only; real-frame/image and camera/rig validation are separate.
 """
 if not isinstance(world_map_id,str) or not world_map_id or world_map_id!=model_map_id:raise ValueError('Map identity must match the replay header and asset evidence')
 if len(world_points_cm)!=len(model_points_cm) or len(world_points_cm)<4:raise ValueError('Need three fit anchors plus at least one held-out landmark')
 if type(tolerance_cm) not in (int,float) or not math.isfinite(tolerance_cm) or tolerance_cm<=0:raise ValueError('Explicit positive tolerance in centimetres required')
 source=[ue_to_native_cm(p) for p in world_points_cm];target=[vector(p) for p in model_points_cm];a,b=basis(source),basis(target)
 if not any(abs(dot(sub(point,source[0]),a[2]))>1e-6 for point in source[3:]):raise ValueError('A non-coplanar held-out landmark is required to validate the vertical axis')
 scale=math.dist(target[0],target[1])/math.dist(source[0],source[1]);rotation=tuple(tuple(sum(b[k][i]*a[k][j] for k in range(3)) for j in range(3)) for i in range(3))
 def rotate(p):return tuple(dot(row,p) for row in rotation)
 shifted=rotate(source[0]);translation=tuple(t-scale*s for t,s in zip(target[0],shifted))
 def apply(p):return tuple(scale*x+y for x,y in zip(rotate(p),translation))
 errors=[math.dist(apply(p),q) for p,q in zip(source,target)];maximum=max(errors)
 return dict(passed=maximum<=tolerance_cm,map_id=world_map_id,scale=scale,rotation=rotation,translation_cm=translation,fit_anchors=3,held_out_landmarks=len(source)-3,errors_cm=errors,max_error_cm=maximum,rms_error_cm=math.sqrt(sum(e*e for e in errors)/len(errors)),tolerance_cm=tolerance_cm,real_frame_validated=False)
def first_person_gaps(evidence):
 required=('matching_authorized_map_scene','real_reference_landmark_validation','camera_eye_world_cm','validated_camera_world_rotation','world_horizontal_fov_degrees','posed_first_person_arms_and_weapon_rig','viewmodel_camera_relative_transform','viewmodel_projection_or_validated_pose_reference','same_time_replay_reference_frame')
 gaps=[name for name in required if evidence.get(name) is None or evidence.get(name) is False or evidence.get(name)=='' or evidence.get(name)==[]]
 for name in ('camera_eye_world_cm','validated_camera_world_rotation'):
  if name not in gaps:
   try:vector(evidence[name])
   except ValueError:gaps.append(name)
 name='world_horizontal_fov_degrees';value=evidence.get(name)
 if name not in gaps and (type(value) not in (int,float) or not math.isfinite(value) or not 0<value<180):gaps.append(name)
 name='real_reference_landmark_validation';value=evidence.get(name)
 if name not in gaps and (not isinstance(value,dict) or value.get('passed') is not True or value.get('real_frame_validated') is not True):gaps.append(name)
 return gaps
def project_landmark(point_scene_cm,eye_scene_cm,rotation_yaw_pitch_roll_deg,horizontal_fov_deg,width,height):
 """Existing native camera convention, with all pose/lens inputs explicit.

 This projects a numeric landmark; it does not infer eye from actor origin or
 claim that replay packed angles equal the rendered first-person camera pose.
 """
 point,eye=vector(point_scene_cm),vector(eye_scene_cm);yaw,pitch,roll=vector(rotation_yaw_pitch_roll_deg)
 if type(horizontal_fov_deg) not in (int,float) or not math.isfinite(horizontal_fov_deg) or not 0<horizontal_fov_deg<180:raise ValueError('Explicit measured horizontal FOV required')
 if type(width) is not int or type(height) is not int or not 1<=width<=8192 or not 1<=height<=8192:raise ValueError('Explicit reference viewport dimensions required')
 y,p,r=map(math.radians,(yaw,pitch,roll));forward=(math.sin(y)*math.cos(p),math.cos(y)*math.cos(p),math.sin(p));up=(-math.sin(y)*math.sin(p),-math.cos(y)*math.sin(p),math.cos(p));right=cross(forward,up)
 up=tuple(math.cos(r)*a+math.sin(r)*b for a,b in zip(up,right));right=cross(forward,up);relative=sub(point,eye);depth=dot(relative,forward)
 if depth<=0:raise ValueError('Landmark is behind the camera or on its plane')
 focal=width/(2*math.tan(math.radians(horizontal_fov_deg)/2))
 return dict(x=width/2+focal*dot(relative,right)/depth,y=height/2-focal*dot(relative,up)/depth,depth_cm=depth)
def validate_reference_pixels(landmarks_scene_cm,pixels,eye_scene_cm,rotation_yaw_pitch_roll_deg,horizontal_fov_deg,width,height,tolerance_pixels):
 """Compare explicit landmark projections with a caller's real-frame picks.

 Reference provenance is a separate obligation. Synthetic test pixels never
 make real_frame_validated true. No automatic camera or FOV fit is performed.
 """
 if len(landmarks_scene_cm)!=len(pixels) or len(pixels)<4:raise ValueError('Four or more corresponding reference landmarks required')
 if type(tolerance_pixels) not in (int,float) or not math.isfinite(tolerance_pixels) or tolerance_pixels<=0:raise ValueError('Explicit positive pixel tolerance required')
 errors=[];projected=[]
 for landmark,pixel in zip(landmarks_scene_cm,pixels):
  if not isinstance(pixel,(list,tuple)) or len(pixel)!=2 or any(type(v) not in (int,float) or not math.isfinite(v) for v in pixel):raise ValueError('Expected finite reference pixel pair')
  result=project_landmark(landmark,eye_scene_cm,rotation_yaw_pitch_roll_deg,horizontal_fov_deg,width,height);projected.append(result);errors.append(math.dist((result['x'],result['y']),pixel))
 return dict(passed=max(errors)<=tolerance_pixels,errors_pixels=errors,max_error_pixels=max(errors),projected=projected,tolerance_pixels=tolerance_pixels,real_frame_validated=False)
def read_map_header(path):
 """Read only the audited v7/header19 envelope; hash-bind it, never decode payload.

 LevelNamesAndTimes follows UEVersion in the pinned header schema. Encryption
 material is skipped and never retained. The frozen metadata reader is unchanged.
 """
 sys.path.insert(0,str(PROJECT));from demo_inventory import _Reader,read_metadata
 path=Path(path);metadata=read_metadata(path)
 with path.open('rb') as stream:
  r=_Reader(stream,path.stat().st_size);r.skip(8);custom=r.number('i');r.skip(custom*20);r.skip(12);r.string();r.flag();r.number('q');r.flag();r.flag();r.skip(r.number('i'))
  for _ in range(256):
   kind=r.number('I');size=r.number('i');start=stream.tell()
   if size<0 or start+size>r.end:raise ValueError('Invalid chunk span')
   if kind==1:raise ValueError('Replay data precedes header')
   if kind!=0:r.skip(size);continue
   if size>16*1024*1024:raise ValueError('Header exceeds 16 MiB budget')
   h=_Reader(stream,start+size)
   if h.number('I')!=0x2cf5a13d or h.number('I')!=19:raise ValueError('Unsupported header envelope')
   count=h.number('i')
   if not 0<=count<=1024:raise ValueError('Invalid header custom-version count')
   h.skip(count*20);h.skip(28);h.skip(10);branch=h.string();h.skip(h.number('I'));h.skip(12);count=h.number('i')
   if not 0<=count<=1024:raise ValueError('Invalid level count')
   levels=[dict(path=h.string(),time_ms=h.number('I')) for _ in range(count)]
   if branch!=metadata['branch']:raise ValueError('Header branch inconsistent')
   return dict(file=path.name,source_sha256=metadata['source_sha256'],branch=branch,levels=levels,header_only=True,payload_decoded=False,header_level_array_end_offset=stream.tell())
 raise ValueError('Header not found within scan budget')
