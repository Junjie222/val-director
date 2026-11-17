using System.Reflection;
using System.Text;
using System.Text.Json;

var root=Path.GetFullPath(args.Single());Directory.CreateDirectory(root);var checks=new List<string>();
void Check(string text,bool pass){if(!pass)throw new InvalidDataException(text);checks.Add(text);Console.WriteLine("PASS "+text);}
try
{
 var type=Assembly.GetExecutingAssembly().GetType("ValorantMvm.PhotographicPlate");Check("Scene-linear photographic plate reader exists",type is not null);
 var read=type!.GetMethod("Read",BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic)!;
 string Fixture(string name,string magic="MVMPHOTO",int width=2,int height=2,float[]? pixels=null){var path=Path.Combine(root,name);using var writer=new BinaryWriter(File.Create(path));writer.Write(Encoding.ASCII.GetBytes(magic));writer.Write(width);writer.Write(height);foreach(var v in pixels??new float[]{2,0,0,1,0,3,0,1,0,0,4,1,.2f,.4f,.8f,1})writer.Write(v);return path;}
 object Read(string path,int width=2,int height=2)=>read.Invoke(null,new object[]{path,width,height})!;
 bool Reject(string file,int width=2,int height=2){try{Read(file,width,height);return false;}catch(TargetInvocationException e)when(e.InnerException is InvalidDataException){return true;}}
 var plate=Read(Fixture("valid.rgba32f"));var data=(float[])type.GetProperty("Rgba")!.GetValue(plate)!;
 Check("Linear radiance above one is preserved without a display transform",data[0]==2&&data[5]==3&&data[10]==4);
 Check("Top-down RGBA row order is retained",data[0]==2&&data[8]==0&&data[10]==4&&data[12]==.2f&&data[15]==1);
 Check("Wrong file magic is rejected",Reject(Fixture("bad-magic.rgba32f","BADPLATE")));
 Check("Mismatched dimensions are rejected",Reject(Fixture("bad-size.rgba32f"),4,2));
 Check("Truncated plate data is rejected",Reject(Fixture("short.rgba32f",pixels:new float[]{1,2,3,1})));
 Check("Non-finite radiance cannot reach the GPU",Reject(Fixture("nan.rgba32f",pixels:Enumerable.Repeat(float.NaN,16).ToArray())));
 Check("Oversized dimension headers fail before allocation",Reject(Fixture("huge.rgba32f",width:int.MaxValue,height:int.MaxValue)));
 File.WriteAllText(Path.Combine(root,"results.json"),JsonSerializer.Serialize(new{Passed=true,Checks=checks},new JsonSerializerOptions{WriteIndented=true}));return 0;
}
catch(Exception error){Console.Error.WriteLine(error);File.WriteAllText(Path.Combine(root,"error.txt"),error.ToString());return 1;}
