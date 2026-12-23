using System.IO;
using System.Numerics;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using ValorantMvm;

static class Program
{
 const BindingFlags All=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
 static readonly List<string> checks=[];
 static Type T(string name)=>typeof(CameraShot).Assembly.GetType("ValorantMvm."+name,true)!;
 static object? Call(MethodInfo method,object? owner,params object?[] args){try{return method.Invoke(owner,args);}catch(TargetInvocationException e)when(e.InnerException is not null){ExceptionDispatchInfo.Capture(e.InnerException).Throw();throw;}}
 static object? Run(string type,string method,object? owner,params object?[] args)=>Call(T(type).GetMethods(All).Single(m=>m.Name==method&&m.GetParameters().Length==args.Length),owner,args);
 static void Check(string name,bool okay){if(!okay)throw new InvalidDataException(name);checks.Add(name);}
 static bool Near(Vector3 a,Vector3 b)=>Vector3.Distance(a,b)<.0002f;
 static (Vector3 Forward,Vector3 Up) Basis(CameraPose p)
 {
  var b=((Vector3D Forward,Vector3D Up))Run("NativeStage","CameraBasis",null,p)!;
  return(new((float)b.Forward.X,(float)b.Forward.Y,(float)b.Forward.Z),new((float)b.Up.X,(float)b.Up.Y,(float)b.Up.Z));
 }
 static CameraShot Shot()=>new(){Id=Guid.NewGuid().ToString("D"),DemoId=new string('0',64),Name="Bone camera fixture",Keys=[Key(0),Key(42)]};
 static CameraKey Key(long time)=>new(){Id=Guid.NewGuid().ToString("D"),TimeMs=time,X=100,Y=-400,Z=300,Yaw=0,Pitch=-8,Roll=0,Fov=60};
 static ReplayFrame World(long t)=>new(t,new(100,-400,300,0,-8,0,60),-1,-1,false,false,"synthetic two-bone pose fixture; no original replay motion",FirstPersonWeapon:false);
 static BoneCameraFrame? Pose(int player,long t,string bone)
 {
  if(player!=0||bone!="Head"||t==999)return null;
  // Two hierarchical bone matrices with an animated parent rotation, then the actual body->world transform.
  var parent=Matrix4x4.CreateRotationY((float)t/400)*Matrix4x4.CreateTranslation(0,.1f,0);
  var child=Matrix4x4.CreateTranslation(0,(float)Math.Sin(t/30d)*.02f,0);
  var f=Run("RecordedPlayers","BoneWorldFrame",null,child*parent,new Point3D(100+t*7,-400,300),300d,0d)!;
  return (BoneCameraFrame)Run("BoneCameraPath","Adapt",null,f)!;
 }
 [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]internal static int Execute(string[] args)
 {
  if(args.Length!=4||args[0]!="cpu"||File.Exists(args[3]))return 2;
  var report=new Dictionary<string,object?>{["normal_app_opened"]=false,["window_visible"]=false,["checks"]=checks,["scope"]="Actual candidate camera/editor/project/audio/PNG export code; synthetic two-bone pose through production body-world transform; bounded NativeStage authored geometry. No full scene, game, Window or original replay animation loading."};var exit=1;
  try
  {
   Check("Loaded candidate assembly pin",Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(CameraShot).Assembly.Location))).ToLowerInvariant()==args[2]);
   var fallback=new CameraPose(10,20,30,33,14,-26,71);var a=new BoneCameraAttachment(0,"Head",1,2,3,17,29,-31,true);
   var shot=Shot();shot.BoneAttachment=a;shot.BoneFallback=fallback;var calls=new List<long>();
   BoneCameraFrame? Provider(int p,long t,string bone){calls.Add(t);return Pose(p,t,bone);}
   foreach(var time in new long[]{0,21,42,5,0,42,21})
   {
    var actual=BoneCameraPath.Sample(shot,time,fallback,Provider,out var attached);
    var basePose=new CameraPose(100,-400,300,0,-8,0,60);var basis=Basis(basePose);
    var view=BoneCamera.Evaluate(a,time,new(new(100,-400,300),basis.Forward,basis.Up,60),Provider);
    var reconstructed=Basis(actual);Check("Bone position/basis round trip at "+time,attached&&Near(new((float)actual.X,(float)actual.Y,(float)actual.Z),view.Position)&&Near(reconstructed.Forward,view.Forward)&&Near(reconstructed.Up,view.Up)&&actual.Fov==60);
   }
   Check("Provider receives exact scrub times",calls.Contains(5)&&calls.Contains(21));
   var saved=BoneCameraPath.Sample(shot,21,fallback,Pose);BoneCameraPath.Sample(shot,42,fallback,Pose);Check("Backward scrubbing is deterministic",BoneCameraPath.Sample(shot,21,fallback,Pose)==saved);
   foreach(var pitch in new float[]{-90,-89.999f,0,89.999f,90})foreach(var roll in new float[]{-179,0,89})
   {
    shot.BoneAttachment=a with{Pitch=pitch,Roll=roll};var actual=BoneCameraPath.Sample(shot,0,fallback,Pose);var b=Basis(new(100,-400,300,0,-8,0,60));var view=BoneCamera.Evaluate(shot.BoneAttachment,0,new(new(100,-400,300),b.Forward,b.Up,60),Pose);var r=Basis(actual);
    Check($"Vertical/rolled reconstruction {pitch}/{roll}",Near(r.Forward,view.Forward)&&Near(r.Up,view.Up));
   }
   shot.BoneAttachment=a with{FollowRotation=false};var only=BoneCameraPath.Sample(shot,0,fallback,Pose);var onlyBasis=Basis(only);
   foreach(var pitch in new float[]{-90,-89.999f,89.999f,90})foreach(var yaw in new float[]{0,35,-179})foreach(var roll in new float[]{-179,0,89})
   {
    var setting=a with{Pitch=pitch,Yaw=yaw,Roll=roll};shot.BoneAttachment=setting;
    BoneCameraFrame? Identity(int _,long __,string ___)=>new(Vector3.Zero,Vector3.UnitX,Vector3.UnitY,Vector3.UnitZ);
    var actual=BoneCameraPath.Sample(shot,0,fallback,Identity);var b=Basis(new(100,-400,300,0,-8,0,60));var view=BoneCamera.Evaluate(setting,0,new(Vector3.Zero,b.Forward,b.Up,60),Identity);var r=Basis(actual);
    Check($"World vertical reconstruction {pitch}/{yaw}/{roll}",Near(r.Forward,view.Forward)&&Near(r.Up,view.Up));
   }
   shot.BoneAttachment=a with{FollowRotation=false};
   var identity=new BoneCameraFrame(Vector3.Zero,Vector3.UnitX,Vector3.UnitY,Vector3.UnitZ);var baseBasis=Basis(new(100,-400,300,0,-8,0,60));var expected=BoneCamera.Evaluate(shot.BoneAttachment,0,new(Vector3.Zero,baseBasis.Forward,baseBasis.Up,60),(_,_,_)=>identity);
   Check("Position-only uses authored orientation with local angular offset",Near(onlyBasis.Forward,expected.Forward)&&Near(onlyBasis.Up,expected.Up));
   shot.BoneAttachment=a with{PlayerIndex=9};Check("Missing actor uses exact authored fallback",BoneCameraPath.Sample(shot,0,fallback,Pose)==new CameraPose(100,-400,300,0,-8,0,60));
   shot.BoneAttachment=a with{Bone="Absent"};Check("Missing bone uses exact authored fallback",BoneCameraPath.Sample(shot,0,fallback,Pose)==new CameraPose(100,-400,300,0,-8,0,60));
   shot.BoneAttachment=a;Check("Missing pose at exact time uses authored fallback",BoneCameraPath.Sample(shot,999,fallback,Pose)==new CameraPose(100,-400,300,0,-8,0,60));
   shot.Keys=[];Check("Empty attachment uses persisted fallback when pose disappears",BoneCameraPath.Sample(shot,999,fallback with{X=99},Pose)==fallback);
   shot.Keys=[Key(0)];Check("One key supplies FOV and missing-target fallback",BoneCameraPath.Sample(shot,999,fallback,Pose).Fov==60);
   var copied=CameraMath.CopyShot(shot);Check("Shot JSON retains target offsets mode and fallback",copied.BoneAttachment==a&&copied.BoneFallback==fallback);
   var legacy=Shot();Check("Old shot JSON omits new optional fields",!JsonSerializer.Serialize(legacy).Contains("BoneAttachment")&&!JsonSerializer.Serialize(legacy).Contains("BoneFallback"));
   foreach(var invalid in new[]{a with{X=float.NaN},a with{Pitch=91},a with{Bone=""},a with{PlayerIndex=-1},a with{Z=100001}})
   {
    shot.BoneAttachment=invalid;var refused=false;try{CameraMath.ValidateDraft(shot,1000);}catch(InvalidDataException){refused=true;}Check("Invalid attachment rejected: "+checks.Count,refused);
   }
   foreach(var json in new[]{"{\"Bone\":\"Head\"}","{\"PlayerIndex\":0}"}){var refused=false;try{JsonSerializer.Deserialize<BoneCameraAttachment>(json);}catch(JsonException){refused=true;}Check("Missing target field rejected "+checks.Count,refused);}
   shot=Shot();shot.BoneAttachment=a;shot.BoneFallback=fallback;
   var project=Run("CineProject","CreateNew",null,"Bone camera fixture",new string('0',64),"fixture.replay",DateTimeOffset.UtcNow)!;T("CineProject").GetProperty("Shots")!.SetValue(project,new List<CameraShot>{shot});
   Run("CineProjectStore","Validate",null,project,1000L);var bytes=(byte[])Run("CineProjectStore","Serialize",null,project)!;var options=(JsonSerializerOptions)T("CineProjectStore").GetField("Options",All)!.GetValue(null)!;var loaded=JsonSerializer.Deserialize(bytes,T("CineProject"),options)!;Run("CineProjectStore","Validate",null,loaded,1000L);var back=((List<CameraShot>)T("CineProject").GetProperty("Shots")!.GetValue(loaded)!)[0];
   Check("Full mvmcine save/load retains attachment and sampling",back.BoneAttachment==a&&back.BoneFallback==fallback&&BoneCameraPath.Sample(back,21,fallback,Pose)==BoneCameraPath.Sample(shot,21,fallback,Pose));
   var savedFile=Path.Combine(Path.GetDirectoryName(args[3])!,"bone-settings.mvmcine");File.WriteAllBytes(savedFile,bytes);var fromFile=Run("CineProjectStore","Read",null,savedFile,1000L)!;var savedShot=((List<CameraShot>)T("CineProject").GetProperty("Shots")!.GetValue(fromFile)!)[0];Check("Production project file reader retains attachment and fallback",savedShot.BoneAttachment==a&&savedShot.BoneFallback==fallback&&BoneCameraPath.Sample(savedShot,21,fallback,Pose)==BoneCameraPath.Sample(shot,21,fallback,Pose));
   var list=new List<CameraShot>{Shot()};var editor=T("CinematicShotEditor").GetConstructors(All).Single(c=>c.GetParameters().Length==5).Invoke([list,new string('0',64),1000L,(Func<long,ReplayFrame>)World,(Func<int,long,string,BoneCameraFrame?>)Pose]);
   Run("CinematicShotEditor","SetBoneAttachment",editor,a,fallback);Check("Editor attachment is one undoable edit",(int)T("CinematicShotEditor").GetProperty("UndoDepth")!.GetValue(editor)! ==1);
   Check("Editor preview uses shared exact-time sampler",Equals(Run("CinematicShotEditor","PathPose",editor,21L,fallback),BoneCameraPath.Sample(list[0],21,fallback,Pose)));
   Run("CinematicShotEditor","Undo",editor);Check("Undo restores manual camera",list[0].BoneAttachment is null);Run("CinematicShotEditor","Redo",editor);Check("Redo restores attachment",list[0].BoneAttachment==a);
   Run("CinematicShotEditor","SetBoneAttachment",editor,null,null);Check("Detach preserves keys",list[0].BoneAttachment is null&&list[0].Keys.Count==2);Run("CinematicShotEditor","Undo",editor);
   var audio=(Func<long,CameraPose?>)Run("NativeAudioCameraPath","Capture",null,list[0],fallback,(Func<int,long,string,BoneCameraFrame?>)Pose)!;var audioExpected=BoneCameraPath.Sample(list[0],21,fallback,Pose);list[0].BoneAttachment=a with{Bone="Absent"};Check("Audio freezes settings and agrees with preview",audio(21)==audioExpected&&audio(42)!=audio(0)&&audio(21)==audioExpected);
   PanelChecks(editor,fallback,Path.GetDirectoryName(args[3])!);
   var body=((Point3D Origin,Vector3D X,Vector3D Y,Vector3D Z))Run("RecordedPlayers","BoneWorldFrame",null,Matrix4x4.CreateTranslation(1,2,3),new Point3D(10,20,30),40d,90d)!;
   Check("Actual body frame maps glTF metres/root/yaw into native cm",(body.Origin-new Point3D(-290,-80,240)).Length<.0001&&(body.X-new Vector3D(0,-1,0)).Length<.0001&&(body.Y-new Vector3D(0,0,1)).Length<.0001);
   var source=RigFixture();
   var rigNames=(IReadOnlyList<string>)Run("RecordedPlayers","BoneNames",source,0)!;Check("Actual rig names are exposed without invented body parts",rigNames.SequenceEqual(new[]{"Root","Head"}));
   var immutable=false;try{((IList<string>)rigNames)[0]="Changed";}catch(NotSupportedException){immutable=true;}Check("Bone list cannot mutate the renderer's rig",immutable);
   Check("Actual source rejects missing player and missing bone",Run("RecordedPlayers","BoneFrameAt",source,-1,21L,"Head") is null&&Run("RecordedPlayers","BoneFrameAt",source,0,21L,"Missing") is null);
   BoneCameraFrame? SourcePose(int p,long t,string bone)=>(BoneCameraFrame?)Run("BoneCameraPath","From",null,source,p,t,bone);
   var sourceShot=Shot();sourceShot.BoneAttachment=new(0,"Head",0,0,0,0,-90,0);var at21=BoneCameraPath.Sample(sourceShot,21,fallback,SourcePose);BoneCameraPath.Sample(sourceShot,42,fallback,SourcePose);
   Check("Actual RecordedPlayers pose-cache path scrubs deterministically",BoneCameraPath.Sample(sourceShot,21,fallback,SourcePose)==at21&&Math.Abs(at21.X-247)<.001);
   if(Environment.GetEnvironmentVariable("MVM_R3_BASELINE") is {Length:>0}) LegacyChecks(args[1]); else report["skipped"]="Historical R3 binary parity: set MVM_R3_BASELINE to an independently retained R3 assembly. No binary is distributed in this repository.";ExportChecks(Path.GetDirectoryName(args[3])!,SourcePose);
   // Capturing while attached must store the pre-offset authored view, not compound the angular offset.
   Run("CinematicShotEditor","SetBoneAttachment",editor,a with{FollowRotation=false},fallback);var before=(CameraPose)Run("CinematicShotEditor","PathPose",editor,21L,fallback)!;
   Check("Editor exposes attachment-safe key capture",T("CinematicShotEditor").GetMethod("CaptureView",All) is not null);
   Run("CinematicShotEditor","CaptureView",editor,21L,before,true,fallback);Check("Capture while following does not double rotation offsets",Equals(Run("CinematicShotEditor","PathPose",editor,21L,fallback),before));
   Run("CinematicShotEditor","SetFollowedLens",editor,21L,45d,fallback);var lensed=(CameraPose)Run("CinematicShotEditor","PathPose",editor,21L,fallback)!;var beforeBasis=Basis(before);var lensedBasis=Basis(lensed);Check("Lens edits preserve the attachment and pre-offset orientation",lensed.Fov==45&&Near(beforeBasis.Forward,lensedBasis.Forward)&&Near(beforeBasis.Up,lensedBasis.Up));
   var keyAt21=list[0].Keys.Single(k=>k.TimeMs==21).Id;Run("CinematicShotEditor","ReplaceKeyView",editor,keyAt21,21L,lensed,true,fallback);Check("Replacing a key while following does not double rotation offsets",Equals(Run("CinematicShotEditor","PathPose",editor,21L,fallback),lensed));
   var empty=Shot();empty.Keys=[];var emptyList=new List<CameraShot>{empty};var emptyEditor=T("CinematicShotEditor").GetConstructors(All).Single(c=>c.GetParameters().Length==5).Invoke([emptyList,new string('0',64),1000L,(Func<long,ReplayFrame>)World,(Func<int,long,string,BoneCameraFrame?>)Pose]);
   Run("CinematicShotEditor","SetBoneAttachment",emptyEditor,a,fallback);Run("CinematicShotEditor","SetFollowedLens",emptyEditor,21L,80d,fallback);Check("Empty attached camera lens persists without creating unwanted keys",emptyList[0].Keys.Count==0&&emptyList[0].BoneFallback?.Fov==80&&((CameraPose)Run("CinematicShotEditor","PathPose",emptyEditor,21L,fallback)!).Fov==80);
   var affine=new BoneCameraFrame(new(10,20,30),new(2,0,0),new(1,1,0),new(0,0,3));
   var rigidFallback=new BoneCameraView(Vector3.Zero,Vector3.UnitY,Vector3.UnitZ,70);
   var scaledOkay=BoneCamera.TryEvaluate(new(0,"Head",1,2,3),0,rigidFallback,(_,_,_)=>affine,out var scaled);
   Check("Nonsingular scaled/sheared bone yields a rigid camera frame",scaledOkay&&Near(scaled.Position,new(11,22,33))&&Near(scaled.Forward,Vector3.UnitY)&&Near(scaled.Up,Vector3.UnitZ));
   var hierarchy=Matrix4x4.CreateScale(2,1,3)*Matrix4x4.CreateRotationZ(.7f)*Matrix4x4.CreateScale(1,.5f,2);
   var distorted=new BoneCameraFrame(Vector3.Zero,Vector3.TransformNormal(Vector3.UnitX,hierarchy),Vector3.TransformNormal(Vector3.UnitY,hierarchy),Vector3.TransformNormal(Vector3.UnitZ,hierarchy));
   Check("Rotating nonuniform hierarchy does not lose the bone attachment",BoneCamera.TryEvaluate(a,0,rigidFallback,(_,_,_)=>distorted,out var hierarchyView)&&MathF.Abs(Vector3.Dot(hierarchyView.Forward,hierarchyView.Up))<.0001f&&MathF.Abs(hierarchyView.Forward.Length()-1)<.0001f);
   report["status"]="passed";exit=0;
  }
  catch(Exception error){report["status"]="failed";report["error"]=error.ToString();Console.WriteLine(error);}
  report["count"]=checks.Count;File.WriteAllText(args[3],JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}));Console.WriteLine($"{checks.Count} bone integration checks; {report["status"]}");return exit;
 }
 static void PanelChecks(object editor,CameraPose fallback,string folder)
 {
  var targetType=T("BoneCameraPanel").GetNestedType("Target",BindingFlags.NonPublic)!;var targets=Array.CreateInstance(targetType,2);
  for(var i=0;i<2;i++)targets.SetValue(Activator.CreateInstance(targetType,All,null,[i,"Character "+i,null],null),i);
  var applied=new List<BoneCameraAttachment?>();var requests=new List<int>();
  Func<object,IReadOnlyList<string>> read=target=>{var i=(int)targetType.GetProperty("Index",All)!.GetValue(target)!;requests.Add(i);return i==0?new[]{"Head","R_Hand"}:new[]{"Pelvis","Chest"};};
  var asked=System.Linq.Expressions.Expression.Parameter(targetType);var names=System.Linq.Expressions.Expression.Lambda(typeof(Func<,>).MakeGenericType(targetType,typeof(IReadOnlyList<string>)),
   System.Linq.Expressions.Expression.Invoke(System.Linq.Expressions.Expression.Constant(read),System.Linq.Expressions.Expression.Convert(asked,typeof(object))),asked).Compile();
  var panel=(StackPanel)Activator.CreateInstance(T("BoneCameraPanel"),All,null,[targets,names,(Action<BoneCameraAttachment?>)(a=>{applied.Add(a);Run("CinematicShotEditor","SetBoneAttachment",editor,a,fallback);})],null)!;
  Check("Panel does not load rigs during construction",requests.Count==0);Run("BoneCameraPanel","Initialize",panel,0,null);
  var actor=(ComboBox)T("BoneCameraPanel").GetField("actors",All)!.GetValue(panel)!;var bones=(ComboBox)T("BoneCameraPanel").GetField("bones",All)!.GetValue(panel)!;var fields=(TextBox[])T("BoneCameraPanel").GetField("offsets",All)!.GetValue(panel)!;
  Check("Panel lists actual supplied bones",bones.Items.Cast<string>().SequenceEqual(new[]{"Head","R_Hand"}));fields[0].Text="12.5";Run("BoneCameraPanel","Commit",panel);Check("Apply sends selected actor/bone and edited offset",applied.Count==1&&applied[0] is {PlayerIndex:0,Bone:"Head",X:12.5f});
  Check("Panel tracks the active campath owning a draft",T("BoneCameraPanel").GetMethod("SetOwner",All) is not null);
  Run("BoneCameraPanel","SetOwner",panel,"first-shot");var setting=applied[0];Run("BoneCameraPanel","Sync",panel,setting,true,true,false);fields[0].Text="22";Run("BoneCameraPanel","Sync",panel,setting,true,true,false);Check("Playback refresh preserves uncommitted offset draft",fields[0].Text=="22");
  Run("BoneCameraPanel","SetOwner",panel,"second-shot");Run("BoneCameraPanel","Sync",panel,setting,true,true,false);Check("Switching campaths resets the prior campath's draft",fields[0].Text=="12.5");fields[0].Text="NaN";Run("BoneCameraPanel","Commit",panel);Check("Invalid UI draft does not commit",applied.Count==1);
  actor.SelectedIndex=1;Check("Changing character refreshes available bones",bones.Items.Cast<string>().SequenceEqual(new[]{"Pelvis","Chest"})&&requests.Last()==1);fields[0].Text="0";bones.SelectedItem="Chest";
  ((CheckBox)T("BoneCameraPanel").GetField("rotation",All)!.GetValue(panel)!).IsChecked=false;Run("BoneCameraPanel","Commit",panel);Check("UI commits position-only mode and changed target",applied[^1] is {PlayerIndex:1,Bone:"Chest",FollowRotation:false});
  Run("BoneCameraPanel","Sync",panel,setting,false,false,true);Check("Render lock disables attachment editor",!panel.IsEnabled);
  Run("BoneCameraPanel","SetOwner",panel,"layout-shot");Run("BoneCameraPanel","Sync",panel,setting,true,true,false);panel.Measure(new Size(330,double.PositiveInfinity));var height=Math.Ceiling(panel.DesiredSize.Height);panel.Arrange(new Rect(0,0,330,height));panel.UpdateLayout();var preview=new RenderTargetBitmap(330,(int)height,96,96,System.Windows.Media.PixelFormats.Pbgra32);var white=new System.Windows.Media.DrawingVisual();using(var draw=white.RenderOpen())draw.DrawRectangle(System.Windows.Media.Brushes.White,null,new Rect(0,0,330,height));preview.Render(white);preview.Render(panel);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(preview));using(var file=File.Create(Path.Combine(folder,"bone-panel-layout.png")))encoder.Save(file);Check("Attachment controls render in a bounded offscreen layout",height<650&&height>120);
 }
 static void LegacyChecks(string candidate)
 {
  var baseline=Path.GetFullPath(Environment.GetEnvironmentVariable("MVM_R3_BASELINE")!);
  Check("R3 baseline remains pinned",Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(baseline)))=="2FF2D3F85491987EBD9F7997F2092135D2A78F69C9D96953CBE17A914A681F22");
  var context=new AssemblyLoadContext("R3 camera comparison",true);var r3=context.LoadFromAssemblyPath(baseline);var type=r3.GetType("ValorantMvm.CameraShot",true)!;var sample=r3.GetType("ValorantMvm.CameraMath",true)!.GetMethod("Sample")!;
  foreach(var mode in Enum.GetValues<CameraInterpolation>())
  {
   var shot=Shot();shot.Interpolation=mode;shot.Keys=[Key(0),Key(100),Key(300)];shot.Keys[1].X=300;shot.Keys[1].Yaw=170;shot.Keys[2].X=-120;shot.Keys[2].Yaw=-170;var old=JsonSerializer.Deserialize(JsonSerializer.Serialize(shot),type)!;
   foreach(var t in new long[]{0,1,42,99,100,101,250,300,999})Check($"Manual {mode} sample unchanged at {t}",JsonSerializer.Serialize(CameraMath.Sample(shot,t))==JsonSerializer.Serialize(Call(sample,null,old,t)));
  }
  context.Unload();
 }
 static object RigFixture()
 {
  var matchType=typeof(MatchData);var trackType=matchType.GetNestedType("Track",BindingFlags.NonPublic)!;var dataType=matchType.GetNestedType("PlayerData",BindingFlags.NonPublic)!;
  var track=Activator.CreateInstance(trackType,All,null,[new[]{0,42,84},new uint[]{0,1,2},new[]{10000,39400,68800},new[]{40000,40000,40000},new[]{30000,30000,30000},new ushort[]{0,0,0},new ushort[]{0,0,0},new byte[]{2,0,0}],null)!;
  var data=Activator.CreateInstance(dataType,true)!;void Field(object owner,string name,object value)=>owner.GetType().GetField(name,All)!.SetValue(owner,value);
  Field(data,"Track",track);Field(data,"Alive",new (long,long)[]{(0,84)});Field(data,"Bands",new[]{new PovBand(0,84,PovKind.CameraOnly)});Field(data,"CrouchT",new long[]{0});Field(data,"CrouchV",new[]{false});Field(data,"EquipT",new long[]{0});Field(data,"EquipName",new[]{"BasePistol"});Field(data,"Shots",Array.Empty<long>());Field(data,"Possession",Array.Empty<(long,long,int)>());
  var rows=Array.CreateInstance(dataType,1);rows.SetValue(data,0);var roster=new[]{new MatchPlayer(0,100,200,"Fixture","Fixture",false,'A',false,true,0xffffffff,"Fixture player")};
  // MatchData now owns its replay scope. Keep this synthetic fixture on the original built-in scope;
  // no replay bytes or agent assets are loaded by obtaining the pack descriptor.
  var pack=T("ReplayPacks").GetProperty("Pearl",All)!.GetValue(null)!;
  var match=matchType.GetConstructors(All).Single(c=>c.GetParameters().Length==11&&c.GetParameters()[0].ParameterType==T("ReplayPack")).Invoke([pack,rows,60d,103d,84L,roster,new[]{new MatchRound(1,0,84)},Array.Empty<MatchKill>(),Array.Empty<MatchEvent>(),Array.Empty<MatchEvent>(),Array.Empty<ReplaySegment>()]);
  var source=System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(T("RecordedPlayers"));Field(source,"match",match);Field(source,"motion",Activator.CreateInstance(T("BodyMotion"),All,null,[match],null)!);
  var rigType=T("RecordedPlayers").GetNestedType("Rig",BindingFlags.NonPublic)!;var rig=Activator.CreateInstance(rigType,true)!;Field(rig,"Names",new[]{"Root","Head"});Field(rig,"Code","Fixture");
  var rigs=(System.Collections.IDictionary)Activator.CreateInstance(T("RecordedPlayers").GetField("rigs",All)!.FieldType)!;rigs.Add("Fixture",rig);Field(source,"rigs",rigs);
  var globals=new Dictionary<string,Matrix4x4[]>();Field(source,"boneGlobals",globals);Field(source,"boneGlobalOrder",new Queue<string>());
  foreach(var t in new long[]{0,21,42,84})
  {
   var state=Run("RecordedPlayers","AnimationAt",source,0,t)!;var key=(string)Run("RecordedPlayers","PoseKey",source,state)!;
   globals["Fixture:"+key]=[Matrix4x4.Identity,Matrix4x4.CreateRotationY(t/400f)*Matrix4x4.CreateTranslation(0,1.0015f,0)];
  }
  return source;
 }
 static void ExportChecks(string folder,Func<int,long,string,BoneCameraFrame?> provider)
 {
  var shot=Shot();shot.BoneAttachment=new(0,"Head",0,0,0,0,-90,0,true);var frozen=CameraMath.CopyShot(shot);var stageType=T("NativeStage");var stage=stageType.GetConstructors().Single(c=>c.GetParameters().Length==5).Invoke([Shot(),null,false,false,false]);var bitmap=new RenderTargetBitmap(320,240,96,96,System.Windows.Media.PixelFormats.Pbgra32);var render=stageType.GetMethods(All).Single(m=>m.Name=="RenderCleanFrame"&&m.GetParameters().Length==1&&m.GetParameters()[0].ParameterType==typeof(RenderTargetBitmap));var pixels=new List<byte[]>();var poses=new List<CameraPose>();
  Task<byte[]> Frame(ReplayFrame frame)
  {
   Check("Export camera matches replay-time preview at "+frame.TimeMs,frame.Camera==BoneCameraPath.Sample(frozen,frame.TimeMs,World(frame.TimeMs).Camera,provider));
   Call(stageType.GetMethod("SetPose",All)!,stage,frame.Camera,frame.TimeMs);Call(render,stage,bitmap);var data=new byte[320*240*4];bitmap.CopyPixels(data,320*4,0);pixels.Add(data);poses.Add(frame.Camera);shot.BoneAttachment=shot.BoneAttachment! with{Bone="Missing"};return Task.FromResult(data);
  }
  var info=new CampathRenderInfo("native_authored_stage_fixture","synthetic_two_bone_pose_fixture");T("CampathRenderInfo").GetProperty("BoneFrameAt",All)!.SetValue(info,provider);
  var dispatcher=Dispatcher.CurrentDispatcher;SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));var output=Path.Combine(folder,"bone-sequence");
  var task=(Task)Run("ReplaySequenceExport","RunCampathAsync",null,shot,(Func<long,ReplayFrame>)World,(Func<ReplayFrame,Task<byte[]>>)Frame,output,24,320,240,info,null,CancellationToken.None)!;
  if(!task.IsCompleted){var pump=new DispatcherFrame();_=task.ContinueWith(_=>dispatcher.BeginInvoke(()=>pump.Continue=false),TaskScheduler.Default);Dispatcher.PushFrame(pump);}task.GetAwaiter().GetResult();
  Check("Actual attached export commits two distinct camera frames",pixels.Count==2&&!pixels[0].SequenceEqual(pixels[1])&&poses[0]!=poses[1]);Check("Attached native-stage pixels contain visible varied geometry",pixels[0].Where((_,i)=>i%4!=3).Average(b=>(double)b)>8&&pixels[0].Where((_,i)=>i%4!=3).Distinct().Count()>16);
  using var proof=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output,"proof.json")));Check("Export proof identifies attachment and successful pose resolution",proof.RootElement.GetProperty("CameraMode").GetString()=="bone_attached_authored"&&proof.RootElement.GetProperty("Frames").EnumerateArray().All(f=>f.GetProperty("BoneCameraResolved").GetBoolean()));
  foreach(var f in proof.RootElement.GetProperty("Frames").EnumerateArray()){var i=f.GetProperty("Index").GetInt32();var file=Path.Combine(output,$"frame-{i:0000}.png");Check("Committed attached PNG hash matches proof "+i,Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))).ToLowerInvariant()==f.GetProperty("Sha256").GetString());}
  Check("Attached export leaves no partial files",!Directory.GetFiles(output).Any(f=>f.Contains(".partial",StringComparison.OrdinalIgnoreCase)));
 }
}

static class Bootstrap
{
 [STAThread]static int Main(string[] args)
 {
  if(args.Length!=4)return 2;
  var root=Path.GetDirectoryName(Path.GetFullPath(args[1]))!;
  AssemblyLoadContext.Default.Resolving+=(context,name)=>{var file=Path.Combine(root,name.Name+".dll");return File.Exists(file)?context.LoadFromAssemblyPath(file):null;};
  return Program.Execute(args);
 }
}

