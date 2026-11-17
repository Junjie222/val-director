using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;

namespace ValorantMvm;

// Scene-linear Rec.709, straight RGBA, top-down. Display transforms belong to the native finishing pass.
sealed record PhotographicPlate(int Width,int Height,float[] Rgba)
{
 internal static PhotographicPlate Read(string path,int expectedWidth,int expectedHeight)
 {
  using var stream=File.OpenRead(path);Span<byte> header=stackalloc byte[16];if(stream.Length<16)throw new InvalidDataException("Photographic plate header is incomplete.");stream.ReadExactly(header);
  if(!header[..8].SequenceEqual("MVMPHOTO"u8))throw new InvalidDataException("Photographic plate format is unsupported.");
  var width=BinaryPrimitives.ReadInt32LittleEndian(header[8..12]);var height=BinaryPrimitives.ReadInt32LittleEndian(header[12..16]);
  if(width is <1 or >16384||height is <1 or >16384||width!=expectedWidth||height!=expectedHeight)throw new InvalidDataException("Photographic plate dimensions differ from the selected image.");
  var bytes=(long)width*height*16;if(bytes>int.MaxValue||stream.Length!=16+bytes)throw new InvalidDataException("Photographic plate data is incomplete or too large.");
  var data=new byte[(int)bytes];stream.ReadExactly(data);var rgba=new float[checked(width*height*4)];
  if(BitConverter.IsLittleEndian)MemoryMarshal.Cast<byte,float>(data).CopyTo(rgba);else for(var i=0;i<rgba.Length;i++)rgba[i]=BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(i*4,4));
  if(rgba.Any(v=>!float.IsFinite(v)))throw new InvalidDataException("Photographic plate contains non-finite colour values.");
  return new(width,height,rgba);
 }
}
