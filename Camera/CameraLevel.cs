namespace ValorantMvm;
// Level view: the same camera with its roll at 0 and the project's default lens (CineProject.DefaultFov); position, yaw and pitch stay.
static class CameraLevel
{
 public static CameraPose Of(CameraPose p)=>p with{Roll=0,Fov=CineProject.DefaultFov};
 public static bool IsLevel(CameraPose p)=>p.Roll==0&&p.Fov==CineProject.DefaultFov;
}
