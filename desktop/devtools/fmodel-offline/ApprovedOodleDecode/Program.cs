using System.Diagnostics;
using OodleSharp;
if(args.Length!=3||File.Exists(args[1]))return 2;
try
{
 Process.GetCurrentProcess().PriorityClass=ProcessPriorityClass.BelowNormal;
 var size=int.Parse(args[2]);if(size<=0||size>1024*1024||new FileInfo(args[0]).Length>1024*1024)return 3;
 var source=File.ReadAllBytes(args[0]);var destination=new byte[size];
 if(!OodleDecompressor.TryDecompress(source,destination,out var written)||written!=size){Console.Error.WriteLine($"Approved managed decoder returned {written}, expected {size}");return 1;}
 using var output=new FileStream(args[1],FileMode.CreateNew,FileAccess.Write,FileShare.None);output.Write(destination);Console.WriteLine($"Decoded {source.Length} to {written} bytes with approved bundled OodleSharp");return 0;
}
catch(Exception error){Console.Error.WriteLine(error.GetBaseException().Message);return 1;}
