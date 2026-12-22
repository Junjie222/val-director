using System.Security.Cryptography;

namespace ValorantMappings;

sealed record MappingsResult(byte[] File, string ExecutableSha256, string MappingsSha256, string Engine, int Names, int Enums, int Structs);

// One call: installed executable in, mappings file bytes out. Reads the file on disk only; nothing is started, loaded or attached to.
static class MappingsGenerator
{
 internal const string ExecutableName = "VALORANT-Win64-Shipping.exe";
 internal static MappingsResult Generate(string executable)
 {
  string source; using (var stream = new FileStream(executable, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan)) source = Convert.ToHexStringLower(SHA256.HashData(stream));
  using var image = new PeImage(executable); var reader = new MappingsReader(image); var file = reader.Write();
  return new(file, source, Convert.ToHexStringLower(SHA256.HashData(file)), reader.Engine, reader.NameCount, reader.EnumCount, reader.StructCount);
 }
}
