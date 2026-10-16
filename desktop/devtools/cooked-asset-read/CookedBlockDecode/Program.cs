using System.Diagnostics;
using Replay.Encoding.Compression;
if(args.Length!=3||File.Exists(args[1]))return 2;
try
{
 Process.GetCurrentProcess().PriorityClass=ProcessPriorityClass.BelowNormal;
 var size=int.Parse(args[2]);
 if(size<=0||size>1024*1024||new FileInfo(args[0]).Length>1024*1024)return 3;
 var bytes=File.ReadAllBytes(args[0]);
 var decoded=new OozSharpOodleDecompressor().Decompress(bytes,size);
 using var output=new FileStream(args[1],FileMode.CreateNew,FileAccess.Write,FileShare.None);
 output.Write(decoded.Span);return 0;
}
catch(Exception error){Console.Error.WriteLine(error.GetBaseException().Message);return 1;}
