using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ValorantMvm;

// Skins prepared on this PC, with made-up folders: what counts as finished, what is shown when the recorded combination is not there, and what the
// skin list offers. No game files.
public static class PreparedCosmeticsVerification
{
 public static IReadOnlyList<string> Run()
 {
  var passed=new List<string>();void Check(bool ok,string name){if(!ok)throw new InvalidDataException(name);passed.Add(name);}
  const string gun="/Game/Equippables/Guns/Rifles/AK/Test/";string Asset(string name)=>gun+name+"/"+name+"_PrimaryAsset."+name+"_PrimaryAsset";
  CosmeticAssetTuple Tuple(string skin,int level,string chroma){var s=Asset("AK_"+skin);var l=$"{gun}{skin}/Levels/AK_{skin}_Lv{level}_PrimaryAsset";var c=$"{gun}{skin}/Chromas/{chroma}/AK_{skin}_{chroma}_PrimaryAsset";return new(PreparedCosmetics.Key(s,l,c),s,l,c);}
  var root=Directory.CreateTempSubdirectory("valorant-director-skins-").FullName;var packs=Path.Combine(root,"cosmetics");
  try
  {
   string Write(string folder,string key,object facts,params (string Name,string Text)[] files)
   {
    var at=Directory.CreateDirectory(Path.Combine(folder,key)).FullName;var rows=new List<object>();
    foreach(var (name,text) in files){var bytes=Encoding.UTF8.GetBytes(text);File.WriteAllBytes(Path.Combine(at,name),bytes);rows.Add(new{path=name,bytes=bytes.Length,sha256=Convert.ToHexStringLower(SHA256.HashData(bytes))});}
    var record=JsonSerializer.SerializeToNode(facts)!.AsObject();record["schema"]=PreparedCosmetics.Schema;record["kit"]=PreparedCosmetics.Kit;record["game_version"]="1.0";record["key"]=key;record["files"]=JsonSerializer.SerializeToNode(rows);File.WriteAllText(Path.Combine(at,PreparedCosmetics.Record),record.ToJsonString());return at;
   }
   object Facts(CosmeticAssetTuple t,string kind="skin",string weapon="AK",string name="Made-up Vandal")=>new{kind,weapon_code=weapon,source_tuple=new{skin=t.Skin,level=t.Level,chroma=t.Chroma},name,names=new{skin=name,chroma="Made-up Vandal (Red)"},default_chroma=t.Chroma[6..].Replace("_Red_","_Standard_").Replace("/Red/","/Standard/"),third_person=true,left_out=new[]{new{part="magazine",reason="made up"}}};
   var exact=Tuple("Glow",4,"Red");var standard=Tuple("Glow",4,"Standard");var low=Tuple("Glow",2,"Standard");var plain=Tuple("Standard",1,"Standard");var rigs=(PreparedCosmetics.Rigs,"{}");
   var first=Write(packs,exact.Key,Facts(exact),rigs);Write(packs,low.Key,Facts(low),rigs);Write(packs,plain.Key,Facts(plain,"default"));
   Write(packs,standard.Key,new{kind="skin"},rigs);Write(packs,"0123456789abcdef0123",Facts(exact),rigs);Directory.CreateDirectory(Path.Combine(packs,"library"));Directory.CreateDirectory(Path.Combine(packs,Tuple("Glow",3,"Red").Key));
   var charm="/Game/Equippables/Buddies/Test/Buddy_Test_PrimaryAsset";var charmLevel="/Game/Equippables/Buddies/Test/Buddy_Test_Lv1_PrimaryAsset";var hung=PreparedCosmetics.BuddyKey(charm,charmLevel);Write(packs,hung,new{kind="buddy",source=new{charm,level=charmLevel},name="Made-up buddy"},rigs);
   var (skins,buddies)=PreparedCosmetics.Scan([Path.Combine(root,"missing"),packs]);
   Check(skins.Keys.ToHashSet().SetEquals([exact.Key,low.Key,plain.Key]),"Only finished folders whose name fits their record are taken");
   Check(skins[exact.Key] is {Kind:"skin",Weapon:"AK",Name:"Made-up Vandal",Variant:"Made-up Vandal (Red)",DefaultVariant:false,ThirdPerson:true} s&&s.LeftOut.SequenceEqual(["magazine"])&&skins[low.Key].DefaultVariant&&skins[plain.Key].Kind=="default","Name, colours and the parts left out are read from the record");
   Check(buddies.Keys.SequenceEqual([hung])&&buddies[hung].Name=="Made-up buddy","Buddies are found by buddy and level");
   PreparedCosmetics.ValidateAsync(first,default).GetAwaiter().GetResult();passed.Add("A finished folder is accepted before it is added");
   bool Refused(){try{PreparedCosmetics.ValidateAsync(first,default).GetAwaiter().GetResult();return false;}catch(InvalidDataException){return true;}}
   File.WriteAllText(Path.Combine(first,"extra.png"),"x");Check(Refused(),"A file that is not listed is refused");File.Delete(Path.Combine(first,"extra.png"));File.WriteAllText(Path.Combine(first,PreparedCosmetics.Rigs),"[]");Check(Refused(),"A changed file is refused");
   var written=File.ReadAllText(Path.Combine(first,PreparedCosmetics.Record));File.WriteAllText(Path.Combine(first,PreparedCosmetics.Record),written.Replace($"\"kit\":{PreparedCosmetics.Kit}",$"\"kit\":{PreparedCosmetics.Kit-1}"));Check(PreparedCosmetics.Open(first) is null&&!PreparedCosmetics.Scan([packs]).Skins.ContainsKey(exact.Key),"A skin of an older kit does not count as here");File.WriteAllText(Path.Combine(first,PreparedCosmetics.Record),written);

   SkinChoice.Candidate Of(CosmeticAssetTuple t,bool colours)=>new(t.Key,t,colours);var other=Tuple("Other",4,"Red");
   Check(SkinChoice.Choose(exact,false,[Of(exact,false),Of(standard,true)]) is {Match:SkinMatch.Exact} a&&a.Key==exact.Key&&a.Note is null,"The recorded combination is shown where it is there");
   Check(SkinChoice.Choose(exact,false,[Of(low,true),Of(standard,true)]) is {Match:SkinMatch.StandardColours,Note:not null} b&&b.Key==standard.Key,"Then the same level in the standard colours, and it is said");
   Check(SkinChoice.Choose(exact,false,[Of(low,true),Of(Tuple("Glow",3,"Red"),false),Of(other,false)]) is {Match:SkinMatch.OtherLevel,Note:not null} c&&c.Key==Tuple("Glow",3,"Red").Key,"Then the highest level of the same skin");
   Check(SkinChoice.Choose(exact,false,[Of(Tuple("Glow",4,"Blue"),false)]) is {Match:SkinMatch.OtherColours},"Other colours of the same level are called that");
   Check(SkinChoice.Choose(exact,false,[Of(other,false)]) is {Key:null,Match:SkinMatch.Missing,Note:not null},"Another skin is never shown in its place");
   Check(SkinChoice.Choose(plain,false,[]) is {Key:null,Match:SkinMatch.PlainGun,Note:null}&&SkinChoice.Choose(exact,true,[]) is {Match:SkinMatch.PlainGun},"A plain gun is not a missing skin");
   Check(SkinChoice.Choose(plain,false,[new(plain.Key,plain,true)]) is {Match:SkinMatch.PlainGun,Note:null} own&&own.Key==plain.Key,"A plain gun prepared with its silencer is shown and stays a plain gun");
   var worn=skins[exact.Key];ShownSkin Said(PreparedCosmetics.Skin made,bool failed=false)=>SkinChoice.Honest(new(made.Key,SkinMatch.Exact),made,failed);
   Check(Said(worn with{LeftOut=["variant colours"]}) is {Match:SkinMatch.StandardColours,Note:not null} pale&&pale.Key==exact.Key&&Said(worn with{LeftOut=["variant colours"],DefaultVariant=true}).Match==SkinMatch.Exact&&Said(worn with{LeftOut=["moving effect meshes","magazine"]}).Match==SkinMatch.Exact,"A skin made without its colours is not called shown as recorded");
   var knife=worn with{Weapon="Melee",LeftOut=[],Hashes=new Dictionary<string,string>{[PreparedCosmetics.Rigs]="",[PreparedCosmetics.Clips]=""}};
   Check(Said(knife).Match==SkinMatch.Exact&&Said(knife,true) is {Match:SkinMatch.DefaultKnife,Note:not null} shownKnife&&shownKnife.Key==knife.Key&&Said(knife with{LeftOut=["animation: idle (arms)"]}).Match==SkinMatch.DefaultKnife&&Said(knife with{Hashes=worn.Hashes}).Match==SkinMatch.DefaultKnife&&Said(worn,true).Match==SkinMatch.Exact,"A knife that cannot be held its own way is said to be the default one in the hands");
   Check(PovRigAnimation.SaysHowItIsHeld(JsonSerializer.SerializeToElement(new{idle=new{arms="Hold"}}))&&!PovRigAnimation.SaysHowItIsHeld(JsonSerializer.SerializeToElement(new{idle=new{gun="Rest"},fire=new{arms="Swing"}}))&&!PovRigAnimation.SaysHowItIsHeld(null),"A knife needs an animation of the hands holding it");
   Check(SkinChoice.Told([Said(knife,true)])=="1 weapon skin in this match: 1 as the default knife in the hands, because its animations are not prepared.","The match says which knives are the default one");
   ShownSkin[] all=[new(exact.Key,SkinMatch.Exact),new(low.Key,SkinMatch.OtherLevel),new(null,SkinMatch.Missing),new(null,SkinMatch.PlainGun)];
   Check(SkinChoice.Told(all)=="3 weapon skins in this match: 1 shown as recorded, 1 in another version of the same skin, 1 as the plain gun, because it is not prepared on this PC."&&SkinChoice.Told([all[0]])=="1 weapon skin in this match: 1 shown as recorded."&&SkinChoice.Told([all[3]])is null,"The match says how its skins are shown");
   Check(PreparedCosmetics.LevelNumber("/Game/A/AK_FallenLv4_PrimaryAsset")==4&&PreparedCosmetics.LevelNumber("/Game/A/AK_Lv12_PrimaryAsset")==12&&PreparedCosmetics.LevelNumber("/Game/A/AK_PrimaryAsset")==0,"Both ways the game writes a level are read");

   var rows=new List<CinematicSkin>{new(low.Key,"AK","Brought by the app","Level 2","Default variant")};CinematicSkinCatalog.Prepared(skins.Values,rows);
   Check(rows.Count==2&&rows[0].Name=="Brought by the app"&&rows[1] is {Name:"Made-up Vandal",Level:"Level 4",Chroma:"Made-up Vandal (Red)",ThirdPerson:true},"The skin list offers prepared skins once and keeps the app's own entries");
  }
  finally{Directory.Delete(root,true);}
  Materials(Check);
  Check(CircleHipSightCompatibility.Find("another mesh",[],[],[],[],[],[]) is null,"The Circle sight rule applies to its own mesh only");
  foreach(var (name,code) in new[]{("AssaultRifle_AK","AK"),("AssaultRifle_ACR","Carbine"),("AssaultRifle_Burst","Burst"),("DS_Gun","DoubleSniper"),("LeverSniperRifle","Leversniper"),("SawedOffShotgun","Slim"),("SubMachineGun_MP5","MP5"),("Ability_Melee_Base","Melee")})
   Check(GeneralPovWeapon.EquipmentCode(name)==code,"A dropped weapon is known by its class: "+name);
  return passed;
 }
 // Weapon surfaces from made-up pictures: what glows, how strongly, and what stays dark.
 static void Materials(Action<bool,string> check)
 {
  NativeCosmeticMaterials.VerifyConstantRules();check(true,"The rules for surfaces without a picture hold");
  var root=Directory.CreateTempSubdirectory("valorant-director-materials-").FullName;
  try
  {
   object Picture(string name,int size,Func<int,int,(byte R,byte G,byte B)> at)
   {
    var pixels=new byte[size*size*4];for(var y=0;y<size;y++)for(var x=0;x<size;x++){var i=(y*size+x)*4;var (r,g,b)=at(x,y);(pixels[i],pixels[i+1],pixels[i+2],pixels[i+3])=(b,g,r,255);}
    var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(size,size,96,96,PixelFormats.Bgra32,null,pixels,size*4)));using(var file=File.Create(Path.Combine(root,name)))encoder.Save(file);
    return new{file=name,sha256=Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(root,name))))};
   }
   var albedo=Picture("albedo.png",4,(_,_)=>(100,110,120));var mrs=Picture("mrs.png",4,(_,_)=>(10,20,30));var marks=Picture("aem.png",4,(x,_)=>(200,(byte)(x<2?0:255),90));var small=Picture("small.png",2,(x,_)=>(200,(byte)(x<1?0:255),0));
   NativeCosmeticMaterials.Binding? Of(string name,object textures,object scalars,object? switches=null,object? colours=null)
   {
    var row=JsonSerializer.SerializeToElement(new{name,textures,native_parameters=new{BlendMode=0,Scalars=scalars,Switches=switches??new{},Colors=colours??new Dictionary<string,object>{["Emissive Color"]=new{R=0,G=.5,B=1}}}});
    return NativeCosmeticMaterials.Create(row,root) is { } made&&NativeCosmeticMaterials.TryGet(made,out var b)?b:null;
   }
   var strength=new Dictionary<string,object>{["Emissive Intensity"]=4};var glowing=Of("made-up glow",new{Albedo=albedo,MRS=mrs,AEM=marks},strength,new{UseDiffuseEmissive=true});
   check(glowing is{GlowLinear:{X:0,Y:2,Z:4},GlowTimesBase:true,AemFile:not null,Unlit:false},"A weapon surface glows with its colour times its strength");
   check(Of("made-up plain",new{Albedo=albedo,MRS=mrs,AEM=marks},new{}) is { } still&&still.GlowLinear==System.Numerics.Vector3.Zero,"Without a strength of its own it does not glow");
   check(Of("made-up dark part",new{AEM=marks},strength) is{GlowTimesBase:false,BaseColourFile:null} part&&part.ConstantBaseColourLinear==System.Numerics.Vector3.Zero&&part.GlowLinear.Z==4,"A part with only a glow picture is dark where it does not glow");
   var (pixels,width,height)=NativeCosmeticMaterials.SurfaceMasks(Path.Combine(root,"mrs.png"),Path.Combine(root,"aem.png"));
   check(width==4&&height==4&&pixels[2]==10&&pixels[1]==20&&pixels[0]==200&&pixels[3]==0&&pixels[4*2+3]==255,"Metal, roughness, occlusion and glow share one picture");
   var (scaled,_,_)=NativeCosmeticMaterials.SurfaceMasks(Path.Combine(root,"mrs.png"),Path.Combine(root,"small.png"));check(scaled[3]==0&&scaled[4*3+3]==255&&scaled[4+3] is >0 and <128,"A smaller glow picture is stretched over the surface");
   Picture("masked.png",4,(x,_)=>((byte)(x<1?255:0),0,(byte)(x<2?240:180)));var (shaded,_,_)=NativeCosmeticMaterials.SurfaceMasks(Path.Combine(root,"mrs.png"),Path.Combine(root,"masked.png"));check(shaded[0]==240&&shaded[4*3]==180,"A skin that keeps a mask in red and its shading in blue is not black");
   Picture("mask-only.png",4,(x,_)=>((byte)(x<1?255:0),0,20));var (free,_,_)=NativeCosmeticMaterials.SurfaceMasks(Path.Combine(root,"mrs.png"),Path.Combine(root,"mask-only.png"));check(free[0]==255&&free[4*3]==255,"Without shading in either place the surface is not shaded");
   var (bare,_,_)=NativeCosmeticMaterials.SurfaceMasks(null,Path.Combine(root,"aem.png"));check(bare[2]==0&&bare[1]>100&&bare[4*3+3]==255,"Without a metal picture the surface is plain and still glows");
   var (dull,_,_)=NativeCosmeticMaterials.SurfaceMasks(Path.Combine(root,"mrs.png"),null);check(dull[0]==255&&dull[3]==0,"Without a glow picture nothing glows and nothing is shaded");
   var (half,w,h)=NativeCosmeticMaterials.Halved([0,10,255,0, 4,20,255,100, 0,10,255,0, 4,20,255,100, 8,1,2,3, 8,1,2,3],2,3);check(w==1&&h==1&&half[0]==2&&half[1]==15&&half[2]==255&&half[3]==50,"The next smaller picture is the mean of two by two pixels, each channel by itself");
   var large=Picture("large.png",1024,(_,_)=>(9,8,7));int Held(string name)=>NativeCosmeticMaterials.Create(JsonSerializer.SerializeToElement(new{name,textures=new{Albedo=large},native_parameters=new{BlendMode=0}}),root) is System.Windows.Media.Media3D.DiffuseMaterial{Brush:System.Windows.Media.ImageBrush{ImageSource:BitmapSource image}} made&&NativeCosmeticMaterials.TryGet(made,out var b)?b!.Prepared?-image.PixelWidth:image.PixelWidth:0;
   check(Held("made-up large")==1024,"A picture the app brings is held whole");File.WriteAllText(Path.Combine(root,PreparedCosmetics.Record),"{}");check(Held("made-up large prepared")==-512,"A prepared skin's brush holds a small picture; the renderers read the file");
   var table=Picture("table.png",4,(_,y)=>y==1?((byte)255,(byte)0,(byte)0):((byte)0,(byte)0,(byte)255));
   check(Of("made-up table",new{LUTs=table},new Dictionary<string,object>{["Emissive Intensity Light"]=3,["LUT_Variant"]=1,["Number of Luts"]=4},null,new{}) is{UniformGlow:true} lit&&(lit.EmissionLinear-new System.Numerics.Vector3(3,0,0)).Length()<1e-3,"A glow from a colour table takes the look's own row");
   check(Of("made-up table with an alias",new{LUTs=table,PM_Diffuse=albedo},new Dictionary<string,object>{["Emissive Intensity Light"]=3,["LUT_Variant"]=1},null,new{}) is{UniformGlow:true,BaseColourFile:null},"The running order of a colour table is not a surface picture");

   var units=GpuWorldRenderer.SurfaceSamplers;check(units.Any(x=>x is{Sampler:"uMraTexture",Unit:3})&&units.Any(x=>x is{Sampler:"uNormalTexture",Unit:1})&&units.Select(x=>x.Unit).Distinct().Count()==units.Length,"Glow, metal and normals have a texture place of their own on every map");
   var held=NativeCosmeticMaterials.HeldGlow(new(40,20,0));bool Same(System.Numerics.Vector3 a,float x,float y,float z)=>(a-new System.Numerics.Vector3(x,y,z)).Length()<1e-3;check(Same(held,4,2,0)&&NativeCosmeticMaterials.HeldGlow(new(1,3,2))==new System.Numerics.Vector3(1,3,2),"A very strong glow keeps its colour and stays below white");
   check(GpuWorldRenderer.TraceSides(false,false)==0&&GpuWorldRenderer.TraceSides(true,false)==1&&GpuWorldRenderer.TraceSides(false,true)<.5f&&GpuWorldRenderer.TraceSides(true,true)>=.5f&&new[]{false,true}.All(s=>Math.Abs(GpuWorldRenderer.TraceSides(s,true)-.5f)>1&&Math.Abs(GpuWorldRenderer.TraceSides(s,false)-.5f)<1)&&
    GpuWorldRenderer.TraceSourceForChecks.Contains("abs(m.info.z-0.5)>1.0",StringComparison.Ordinal),"A traced picture holds a skin's masked glow as the viewport does, and leaves a map's glows alone");
   // One place of each kind: body, light, window, mark, small part.
   (byte R,byte G,byte B)[] kinds=[(0,0,255),(255,255,0),(0,255,255),(255,255,255),(255,0,255)];check(kinds.Select(k=>NativeCosmeticMaterials.TablePart(k.R,k.G,k.B)).SequenceEqual([0,2,3,4,5])&&NativeCosmeticMaterials.TablePart(20,230,10)==1&&NativeCosmeticMaterials.TablePart(0,0,0)==0,"A team gun's places are told apart by their colour in its place picture");
   var relief=Picture("relief.png",8,(x,_)=>(0,0,(byte)(x*36+3)));var places=Picture("places.png",8,(_,y)=>kinds[y%5]);var colours=Picture("colours.png",8,(x,y)=>((byte)(y*30),(byte)(x*30),0));
   var team=Of("made-up team gun",new{Albedo=relief,MRS=mrs,Tex_ID=places,RampTex=colours},new Dictionary<string,object>{["2_Emissive_Intensity"]=9},null,new Dictionary<string,object>{["2_Emissive Color"]=new{R=1,G=1,B=.5}});
   check(team is{BaseColourFile:not null,AemFile:not null,GlowTimesBase:false}&&Same(team.GlowLinear,4,4,2),"A team gun takes its colours from the team's table and its lights glow");
   var (drawn,_,_)=NativeCosmeticMaterials.Pixels(team!.BaseColourFile!);int At(int x,int y,int c)=>drawn[(y*8+x)*4+c];
   check(At(0,0,2)==0&&At(0,1,2)==60&&At(0,2,2)==90&&At(0,3,2)==120&&At(0,4,2)==150&&At(0,1,1)==0&&At(7,1,1)==210&&At(3,0,3)==255,"Every place takes its own row, and the relief says where in the row");
   var (lights,_,_)=NativeCosmeticMaterials.Pixels(team.AemFile!);check(lights[1]==0&&lights[(8*1)*4+1]==255&&lights[(8*2)*4+1]==0&&lights[2]==255,"Only the light strips glow");
   var pane=Of("made-up team window",new{Albedo=relief,RampTex=colours},new Dictionary<string,object>{["3_Lut_Gradient_Blend"]=1},null,new{});check(pane is not null,"The window of a team gun has a surface");
   var (glazed,_,_)=NativeCosmeticMaterials.Pixels(pane!.BaseColourFile!);check(glazed[2]==90&&glazed[8*7*4+2]==90&&glazed[7*4+1]==210,"A team gun's window takes the window row everywhere");
   check(NativeCosmeticMaterials.PictureKey(team.BaseColourFile)=="@table|relief.png|places.png|colours.png"&&NativeCosmeticMaterials.PictureKey(Path.Combine(root,"mrs.png"))=="mrs.png"&&NativeCosmeticMaterials.PictureKey(null)=="","A made picture is known by the pictures it is made from");
   var shade=Picture("shade.png",4,(x,_)=>((byte)(x<2?0:255),0,0));
   var mirror=Of("made-up mirror",new{AEM=shade,HDRI=table},new Dictionary<string,object>{["Metallic"]=1,["Roughness"]=.25},null,new Dictionary<string,object>{["Glass Tint 1"]=new{R=1,G=.8,B=.2},["AO Color 1"]=new{R=.2,G=0,B=0}});
   var (metal,_,_)=NativeCosmeticMaterials.Pixels(mirror!.BaseColourFile!);var (flat,_,_)=NativeCosmeticMaterials.Pixels(mirror.SpecularMasksFile!);
   check(mirror.GlowLinear==System.Numerics.Vector3.Zero&&metal[2]<metal[4*3+2]&&metal[4*3+2]>metal[4*3+1]&&metal[4*3+1]>metal[4*3]&&flat[2]==255&&flat[1]==64,"Mirror metal without a picture has its own colour in the open and its shade colour in the corners");
   var strip=Of("made-up strip",new{Albedo=albedo},new Dictionary<string,object>{["LED Emissive Base Intensity"]=2},null,new Dictionary<string,object>{["LED Emissive Color"]=new{R=0,G=1,B=.5}});
   check(strip is{UniformGlow:true,BaseColourFile:null}&&strip.EmissionLinear==new System.Numerics.Vector3(0,2,1),"A light strip shows its light, not the picture beside it");
   foreach(var role in new[]{"HDRI","Smokyness Texture","Flipbook","Glass UVdist","LightGlow","Alpha_Texture","Fade-In Mask","Noise","Dissolve","MainTexCaustics","AEM"})check(Of("made-up "+role,new Dictionary<string,object>{["PM_Diffuse"]=albedo,[role]=albedo},new{},null,new{}) is null,"No surface colour is taken from: "+role);
   // Clear plastic: how much it covers is in the red of its mask, which is then not metal.
   var covering=Picture("covering.png",4,(x,_)=>((byte)(x<2?0:255),60,40));
   NativeCosmeticMaterials.Binding? Shell(object textures,object scalars)
   {
    var row=JsonSerializer.SerializeToElement(new{name="made-up shell",textures,native_parameters=new{BlendMode=2,Scalars=scalars,Colors=new Dictionary<string,object>{["Albedo Tint"]=new{R=.5,G=.5,B=.5}}}});
    return NativeCosmeticMaterials.Create(row,root) is { } made&&NativeCosmeticMaterials.TryGet(made,out var b)?b:null;
   }
   var clear=Shell(new Dictionary<string,object>{["Albedo"]=albedo,["MRS"]=covering,["MRS (Plastic Opacity, Roughness, Specular)"]=covering},new Dictionary<string,object>{["Base Opacity"]=.5,["Opacity Fresnel Exponent"]=1});
   check(clear is{BlendMode:2,Opacity:1,TintLinear.X:.5f},"Clear plastic keeps its tint");var (shellPixels,_,_)=NativeCosmeticMaterials.Pixels(clear!.BaseColourFile!);var (shellMasks,_,_)=NativeCosmeticMaterials.Pixels(clear.SpecularMasksFile!);
   check(shellPixels[3] is >40 and <45&&shellPixels[4*3+3]==255&&shellPixels[2]==100&&shellMasks[4*3+2]==0&&shellMasks[4*3+1]==60,"Clear plastic covers as much as its mask says and is not metal");
   check(Shell(new{Albedo=albedo,MRS=covering},new Dictionary<string,object>{["Opacity Min"]=.5,["Opacity Max"]=.9}) is{Opacity:>.69f and <.71f}&&Shell(new{Albedo=albedo,MRS=covering},new Dictionary<string,object>{["Opacity Fresnel Exponent"]=1,["Opacity Fresnel Intensity"]=2}) is{Opacity:>.66f and <.67f}&&
    Shell(new{Albedo=albedo,MRS=covering},new{}) is{Opacity:1},"A see-through shell takes the mean of its limits or of its rim");
   // Flat cards: lettering and logos show their drawing, not the card.
   var stencil=Picture("stencil.png",4,(x,_)=>(200,0,(byte)(x<2?0:255)));var letters=Picture("letters.png",4,(_,y)=>y<2?((byte)0,(byte)0,(byte)0):((byte)255,(byte)255,(byte)255));var inks=Picture("inks.png",4,(x,_)=>x<2?((byte)255,(byte)255,(byte)255):((byte)128,(byte)128,(byte)128));
   byte[]? Card(string name,int blend,object textures,object? colours=null,string? shading=null,object? scalars=null)
   {
    var row=JsonSerializer.SerializeToElement(new{name,textures,native_parameters=new{BlendMode=blend,Scalars=scalars??new{},Colors=colours??new{},Properties=new{BasePropertyOverrides=new{ShadingModel=shading??"EMaterialShadingModel::MSM_DefaultLit"}}}});
    return NativeCosmeticMaterials.Create(row,root) is { } made&&NativeCosmeticMaterials.TryGet(made,out var b)&&b!.BaseColourFile is { } file?NativeCosmeticMaterials.Pixels(file).Bgra:null;
   }
   check(Card("made-up Decals",1,new{Albedo=albedo,AEM=stencil}) is { } decal&&decal[3]==0&&decal[4*3+3]==255&&decal[2]==100,"A decal is cut out along its outline");
   check(Card("made-up Body",1,new{Albedo=albedo,AEM=stencil}) is { } body&&body[3]==255&&Card("made-up Logo",1,new{Albedo=albedo,AEM=marks}) is { } whole&&whole[3]==255,"Other cut-out parts, and cards without an outline, keep their picture");
   check(Card("made-up badge",2,new{Albedo=albedo,AEM=stencil},null,"EMaterialShadingModel::MSM_Unlit") is { } badge&&badge[3]==0&&badge[4*3+3]==255&&Card("made-up badge",2,new{Albedo=albedo,AEM=stencil},null,"EMaterialShadingModel::MSM_Unlit",new Dictionary<string,object>{["Opacity"]=1}) is { } stated&&stated[3]==255,"A glowing logo without an opacity is cut out along its outline");
   var ink=new Dictionary<string,object>{["Color 01"]=new{R=1,G=0,B=0},["Color 02"]=new{R=0,G=1,B=0}};var lettering=new Dictionary<string,object>{["Albedo"]=albedo,["Decal Texture"]=letters,["Decal Color Mask"]=inks};
   check(Card("made-up lettering",1,lettering,ink) is { } text&&text[3]==0&&text[4*12+3]==255&&text[4*12+2]==255&&text[4*12+1]==0&&text[4*15+2]==0&&text[4*15+1]==255,"Lettering takes its two colours and leaves its black ground out");
   // A buddy's eyes: the first face of the sheet that shows, cut out by the mask that has a shape.
   var faces=Picture("faces.png",4,(x,y)=>((byte)(x*50),(byte)(y*50),7));var faceMask=Picture("face-mask.png",4,(x,_)=>((byte)(x==0?255:0),0,255));var gladMask=Picture("glad-mask.png",4,(x,_)=>(255,0,(byte)(x==0?0:255)));var grid=new Dictionary<string,object>{["Columns"]=2,["Rows"]=2};
   check(Card("made-up eyes",1,new Dictionary<string,object>{["Eye DF"]=faces,["Eye AEM"]=faceMask},null,null,grid) is{Length:16} look&&look[3]==255&&look[7]==0&&look[4+2]==50&&look[8+1]==50,"A buddy's eyes show one face of their sheet, without the card around it");
   var moods=new Dictionary<string,object>{["Happy DF"]=albedo,["Happy AEM"]=gladMask,["Sad DF"]=faces,["Sad AEM"]=faceMask};
   check(Card("made-up moods",2,moods,null,null,new Dictionary<string,object>(grid){["IsHappy"]=0}) is{Length:16} sad&&sad[0]==7&&Card("made-up moods",2,moods,null,null,new Dictionary<string,object>(grid){["IsHappy"]=1}) is{Length:16} glad&&glad[2]==100&&glad[3]==0&&glad[7]==255&&Card("made-up moods",2,moods,null,null,grid) is null,"The mood that is set chooses the sheet, and eyes without one stay out");
   // Smoke and outline layers: see-through, in the colour of their glow, shaped by their own picture.
   NativeCosmeticMaterials.Binding? Layer(object textures,object scalars,string colour)
   {
    var row=JsonSerializer.SerializeToElement(new{name="made-up layer",textures,native_parameters=new{BlendMode=2,Scalars=scalars,Colors=new Dictionary<string,object>{[colour]=new{R=4,G=2,B=0}},Properties=new{BasePropertyOverrides=new{ShadingModel="EMaterialShadingModel::MSM_Unlit"}}}});
    return NativeCosmeticMaterials.Create(row,root) is { } made&&NativeCosmeticMaterials.TryGet(made,out var b)?b:null;
   }
   var wisps=Picture("wisps.png",4,(x,y)=>((byte)(x<2?0:255),(byte)(y<2?0:255),0));int Shape(NativeCosmeticMaterials.Binding layer,int x,int y,int c)=>NativeCosmeticMaterials.Pixels(layer.BaseColourFile!).Bgra[(y*4+x)*4+c];
   var smoke=Layer(new{Alpha=wisps},new Dictionary<string,object>{["Tendril End - Power"]=10},"BaseColor");
   check(smoke is{BlendMode:2,Unlit:true,Opacity:1}&&smoke.TintLinear==System.Numerics.Vector3.One&&Shape(smoke,3,3,3)==255&&Shape(smoke,0,3,3)==0&&Shape(smoke,3,0,3)==0&&Shape(smoke,0,0,2)==255&&Shape(smoke,0,0,1)==188,"Smoke around a gun shows only its wisps, in its own colour");
   var drawn2=Layer(new{Alpha=wisps,Dissolve=albedo,PM_Diffuse=albedo},new Dictionary<string,object>{["Emissive"]=8},"BaseColor");check(drawn2 is not null&&Shape(drawn2,3,0,3)==255&&Shape(drawn2,0,3,3)==0,"A drawn outline is see-through beside its lines");
   var grey=Picture("veil.png",4,(_,_)=>(128,128,128));var veil=Layer(new{Alpha_Texture=grey,PM_Diffuse=grey},new Dictionary<string,object>{["Alpha_Power"]=2,["Alpha_Opacity"]=2},"Emissive_Color");check(veil is not null&&Shape(veil,1,1,3) is >125 and <131,"A veil takes its power and strength");
   check(Layer(new{Alpha=wisps,Noise=albedo},new{},"BaseColor")is null&&Layer(new{Noise=albedo},new Dictionary<string,object>{["Emissive"]=8},"BaseColor")is null,"A layer whose shape is not known stays out");
  }
  finally{Directory.Delete(root,true);}
 }
}
