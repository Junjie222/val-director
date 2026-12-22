namespace ValorantMvm;

// Output sizes other than 16:9: the framing rule, the size list, typed sizes in projects and the delivery presets.
public static class OutputFramingVerification
{
 public static IReadOnlyList<string> Run()
 {
  var passed=new List<string>();void Check(bool ok,string name){if(!ok)throw new InvalidDataException(name);passed.Add(name);}
  static bool Fails(Action action){try{action();return false;}catch(Exception error)when(error is ArgumentException or InvalidDataException){return true;}}
  var (size,custom,folder)=(RenderSettings.Size,RenderSettings.CustomSize,LookPresets.Folder);var root=Path.Combine(Path.GetTempPath(),"vd-framing-"+Guid.NewGuid().ToString("N"));
  try
  {
   var pose=new CameraPose(1,2,3,4,5,6,103);var frame=new ReplayFrame(1000,pose,0,0,false,false,"check"){AimCamera=pose with{Yaw=9},RecordedPovCamera=pose};
   static double Vertical(double fov,double aspect)=>2*Math.Atan(Math.Tan(fov*Math.PI/360)/aspect)*180/Math.PI;var tall=Vertical(103,16d/9);
   foreach(var row in new[]{0,1,2,3}){RenderSettings.Size=row;if(!ReferenceEquals(OutputFraming.ToOutput(frame),frame)||!ReferenceEquals(OutputFraming.ToOutput(pose),pose))throw new InvalidDataException("A 16:9 frame changed.");}
   passed.Add("Every 16:9 size leaves frames untouched");
   foreach(var row in Enumerable.Range(4,RenderSettings.Sizes.Length-4))
   {
    RenderSettings.Size=row;var shown=OutputFraming.ToOutput(frame);if(Math.Abs(Vertical(shown.Camera.Fov,OutputFraming.Aspect)-tall)>1e-9)throw new InvalidDataException("The picture height changed for "+RenderSettings.SizeLabel);
    if(shown.Camera with{Fov=103}!=pose||shown.AimCamera!.Yaw!=9||shown.AimCamera.Fov!=shown.Camera.Fov||shown.RecordedPovCamera!.Fov!=shown.Camera.Fov)throw new InvalidDataException("Only the field of view may change.");
    if(Math.Abs(OutputFraming.FromOutput(shown.Camera).Fov-103)>1e-9)throw new InvalidDataException("The stored field of view does not come back.");if(shown.Camera.Fov is <=0 or >=180)throw new InvalidDataException("Field of view out of range.");
   }
   passed.Add("Every other size keeps the height of the 16:9 view and gives the stored lens back");
   RenderSettings.SetSize(1080,1920);var weapon=GeneralPovWeapon.CameraScaledViewmodelFov(frame,70);var scaled=GeneralPovWeapon.CameraScaledViewmodelFov(OutputFraming.ToOutput(frame),70);
   Check(Math.Abs(Vertical(scaled,1080d/1920)-Vertical(weapon,16d/9))<1e-6,"The weapon keeps its size in a vertical picture");
   var limits=SmoothView.DeviationLimitsDeg(103);var half=OutputFraming.ToOutput(pose).Fov/2;Check(limits.Yaw<half&&limits.Yaw>.5*half,"A smoothed view keeps the aim inside a vertical picture");
   RenderSettings.Size=1;Check(Math.Abs(SmoothView.DeviationLimitsDeg(103).Yaw-.6*51.5)<1e-9,"The 16:9 smoothing limit is unchanged");
   var still=OutputFraming.Reframe(frame,1080,1350);Check(Math.Abs(Vertical(still.Camera.Fov,.8)-tall)<1e-9&&ReferenceEquals(OutputFraming.Reframe(frame,1280,720),frame),"A picture of another shape than the project's is reframed, the same shape is not");
   RenderSettings.SetSize(1080,1920);Check(ReferenceEquals(OutputFraming.Reframe(OutputFraming.ToOutput(frame),540,960) is { } same&&same.Camera.Fov==OutputFraming.ToOutput(frame).Camera.Fov?frame:null,frame),"A smaller picture of the project's shape is not converted twice");
   var fit=OutputFraming.Fit(1200,800);Check(fit.Height==800&&Math.Abs(fit.Width-450)<1e-9,"The viewport takes the output's shape");RenderSettings.Size=1;fit=OutputFraming.Fit(1200,800);Check(fit.Width==1200&&fit.Height==675,"The 16:9 viewport is unchanged");
   Check(RenderSettings.Sizes.Take(4).Select(s=>(s.Width,s.Height)).SequenceEqual([(1280,720),(1920,1080),(2560,1440),(3840,2160)])&&RenderSettings.Sizes.All(s=>OutputFraming.Problem(s.Width,s.Height) is null),"Saved size numbers keep their meaning and every size can be rendered");
   Check(OutputFraming.SizeFor(1,1920,1080)==(1080,1920)&&OutputFraming.SizeFor(0,1080,1920)==(1920,1080)&&OutputFraming.SizeFor(1,3840,2160)==(2160,3840)&&OutputFraming.SizeFor(3,1920,1080)==(1080,1350)&&OutputFraming.SizeFor(4,1920,1080)==(2560,1080),"Changing the shape keeps the resolution class");
   Check(Enumerable.Range(0,OutputFraming.Shapes.Length).All(i=>RenderSettings.Sizes.Any(s=>OutputFraming.ShapeOf(s.Width,s.Height)==i))&&RenderSettings.Sizes.All(s=>OutputFraming.ShapeOf(s.Width,s.Height)>=0),"Every shape has a size and every size a shape");
   RenderSettings.SetSize(1500,1000);Check(RenderSettings.CustomSize==(1500,1000)&&RenderSettings.ExportWidth==1500&&RenderSettings.SizeLabel=="1500 × 1000","A typed size is used as it is");
   RenderSettings.SetSize(2560,1440);Check(RenderSettings.CustomSize is null&&RenderSettings.Size==2,"A typed size from the list picks that row");RenderSettings.SetSize(1500,1000);RenderSettings.Size=0;Check(RenderSettings.ExportWidth==1280,"Picking a row ends the typed size");
   Check(Fails(()=>RenderSettings.CustomSize=(1501,1000))&&Fails(()=>RenderSettings.CustomSize=(200,1000))&&Fails(()=>RenderSettings.CustomSize=(4096,4096))&&Fails(()=>RenderSettings.CustomSize=(5000,500))&&RenderSettings.ExportWidth==1280,"Odd, tiny and oversized sizes are refused");
   var preview=RenderPreviewRequest.Create(new(),0,1080,1920);Check(preview.Width<preview.Height&&preview.Width*preview.Height<=1280*720+2000&&RenderPreviewRequest.Create(new(),0,1920,1080) is {Width:1280,Height:720}&&RenderPreviewRequest.Create(new(),0,3840,2160) is {Width:1280,Height:720},"Preview frames have the output's shape");
   var project=CineProject.CreateNew("Sizes",new string('a',64),"check.vrf");var plain=System.Text.Encoding.UTF8.GetString(CineProjectStore.Serialize(project));Check(!plain.Contains("CustomWidth",StringComparison.Ordinal),"Projects without a typed size keep their exact fields");
   Directory.CreateDirectory(root);var file=Path.Combine(root,"sizes.mvmcine");project.Render.CustomWidth=1500;project.Render.CustomHeight=1000;File.WriteAllBytes(file,CineProjectStore.Serialize(project));var read=CineProjectStore.Read(file);Check(read.Render is {CustomWidth:1500,CustomHeight:1000},"A typed size is saved with the project");
   project.Render.CustomHeight=null;Check(Fails(()=>{File.WriteAllBytes(file,CineProjectStore.Serialize(project));CineProjectStore.Read(file);}),"Half a typed size is refused");
   // presets
   LookPresets.Folder=Path.Combine(root,"presets");foreach(var p in DeliveryPreset.Included)p.Validate();Check(DeliveryPreset.Included.Select(p=>p.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()==DeliveryPreset.Included.Length&&DeliveryPreset.Saved().Count==0,"The included presets are valid and nothing is saved at first");
   DeliveryPreset.Save(new("My reels",1080,1920,"30","h265","full",3,500,8,270));DeliveryPreset.Save(new("Archive",3840,2160,"24","prores4444"));Check(DeliveryPreset.Saved().Select(p=>p.Name).SequenceEqual(["Archive","My reels"])&&DeliveryPreset.Saved()[1]==new DeliveryPreset("My reels",1080,1920,"30","h265","full",3,500,8,270),"Saved presets come back complete and sorted");
   DeliveryPreset.Save(new("my reels",1080,1920,"60","h264"));Check(DeliveryPreset.Saved().Count==2&&DeliveryPreset.Saved()[1].FrameRate=="60","Saving under the same name replaces the preset");DeliveryPreset.Delete("MY REELS");Check(DeliveryPreset.Saved().Count==1,"A saved preset can be deleted");
   Check(Fails(()=>DeliveryPreset.Save(new("Square",1080,1080,"60","h264")))&&Fails(()=>DeliveryPreset.Save(new("bad/name",1080,1080,"60","h264")))&&Fails(()=>DeliveryPreset.Save(new("Bad",1081,1080,"60","h264")))&&Fails(()=>DeliveryPreset.Save(new("Bad",1080,1080,"0","h264")))&&Fails(()=>DeliveryPreset.Save(new("Bad",1080,1080,"60","gif")))&&DeliveryPreset.Saved().Count==1,"Unusable presets are refused");
   var stored=Path.Combine(LookPresets.Folder,"render.json");File.WriteAllText(stored,"{broken");Check(Fails(()=>DeliveryPreset.Saved())&&Fails(()=>DeliveryPreset.Save(new("Later",1080,1080,"60","h264")))&&File.ReadAllText(stored)=="{broken","A damaged preset file is reported and never overwritten");
  }
  finally{RenderSettings.Size=size;RenderSettings.CustomSize=custom;LookPresets.Folder=folder;if(Directory.Exists(root))Directory.Delete(root,true);}
  return passed;
 }
}
