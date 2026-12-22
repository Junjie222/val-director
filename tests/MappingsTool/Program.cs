using System.Text;
using ValorantMappings;

// MappingsTool <new folder>                       synthetic checks, no game files
// MappingsTool --lengths <dll> <dumpbin listing>  compares instruction starts with a disassembly listing of the same file
if (args is ["--lengths", var binary, var listing]) return Compare(binary, listing);
var root = Path.GetFullPath(args.Single()); if (Directory.Exists(root)) throw new IOException("Use a new folder."); Directory.CreateDirectory(root); var failures = 0;
void Check(string name, bool ok) { if (!ok) failures++; Console.WriteLine((ok ? "PASS " : "FAIL ") + name); }
var decoder = new X64Decoder();
bool Length(int expected, string hex) => decoder.Decode(Convert.FromHexString(hex.Replace(" ", "")), 0x1000) && decoder.Length == expected;
foreach (var (hex, note) in new[]
{
 ("90", "nop"), ("C3", "ret"), ("48 83 EC 28", "sub rsp,imm8"), ("48 81 EC 00 01 00 00", "sub rsp,imm32"), ("48 8D 0D 10 20 30 40", "lea rip"), ("48 8B 84 24 80 00 00 00", "mov disp32 sib"), ("48 B8 01 02 03 04 05 06 07 08", "mov imm64"),
 ("66 B8 01 02", "mov ax,imm16"), ("C7 44 24 20 01 00 00 00", "mov stack,imm32"), ("66 C7 44 24 20 01 00", "mov stack,imm16"), ("F6 44 24 20 01", "test imm8"), ("F7 C1 01 00 00 00", "test imm32"), ("48 F7 D8", "neg"), ("0F 1F 84 00 00 00 00 00", "long nop"),
 ("66 0F 1F 44 00 00", "nop 6"), ("0F 85 00 01 00 00", "jne rel32"), ("0F B6 C1", "movzx"), ("0F BA E0 05", "bt imm8"), ("66 0F 6F 05 00 00 00 00", "movdqa rip"), ("F3 0F 7F 44 24 20", "movdqu stack"), ("66 0F 3A 0F C1 08", "palignr"), ("66 0F 38 00 C1", "pshufb"),
 ("C5 F8 10 05 00 00 00 00", "vmovups rip"), ("C4 E2 7D 18 05 00 00 00 00", "vbroadcastss"), ("C4 E3 7D 39 C1 01", "vextracti128"), ("C5 F8 77", "vzeroupper"), ("62 F1 7C 48 10 05 00 00 00 00", "evex vmovups"), ("62 F3 7D 48 3B C1 01", "evex extract"), ("F0 48 0F B1 0A", "lock cmpxchg"), ("DD 5C 24 08", "fstp"), ("65 48 8B 04 25 58 00 00 00", "mov gs")
}) Check("Length of " + note, Length(hex.Count(c => c == ' ') + 1, hex));
Check("A cut instruction is refused", !decoder.Decode([0x48, 0x8D, 0x0D, 0x10], 0));
Check("Relative target", decoder.Decode([0xE8, 0x10, 0, 0, 0], 0x1000) && decoder.HasTarget && decoder.Target == 0x1015);
Check("Short backward jump", decoder.Decode([0xEB, 0xFE], 0x1000) && decoder.Target == 0x1000);
Check("Division overwrites its result registers", decoder.Decode([0x48, 0xF7, 0xF9], 0) && decoder.RegisterWrites == 0b101);
Check("A compare overwrites nothing", decoder.Decode([0x48, 0x39, 0xC8], 0) && decoder.RegisterWrites == 0 && !decoder.HasStored);
Check("A high byte register belongs to its full register", decoder.Decode([0xB4, 0x01], 0) && decoder.A is { Number: 0, HighByte: true });

(string[] Names, string Text) Read(byte[] file)
{
 using var reader = new BinaryReader(new MemoryStream(file)); if (reader.ReadUInt16() != 0x30C4 || reader.ReadByte() != 4) return ([], ""); reader.BaseStream.Position = 16;
 var names = new string[reader.ReadUInt32()]; for (var i = 0; i < names.Length; i++) names[i] = Encoding.Latin1.GetString(reader.ReadBytes(reader.ReadUInt16())); var text = new StringBuilder(); string Name(int index) => index < 0 ? "-" : names[index];
 string Type() { var type = reader.ReadByte(); return type switch { 26 => "enum(" + Type() + "," + Name(reader.ReadInt32()) + ")", 9 => "struct(" + Name(reader.ReadInt32()) + ")", 8 or 25 or 28 => type + "(" + Type() + ")", 24 => "map(" + Type() + "," + Type() + ")", _ => type.ToString() }; }
 for (var n = reader.ReadUInt32(); n > 0; n--) { text.Append("enum " + Name(reader.ReadInt32()) + ":"); for (var v = reader.ReadUInt16(); v > 0; v--) { var value = reader.ReadUInt64(); text.Append(" " + Name(reader.ReadInt32()) + "=" + value); } text.Append('\n'); }
 for (var n = reader.ReadUInt32(); n > 0; n--) { text.Append(Name(reader.ReadInt32()) + " < " + Name(reader.ReadInt32()) + " " + reader.ReadUInt16() + ":"); for (var p = reader.ReadUInt16(); p > 0; p--) { var index = reader.ReadUInt16(); var count = reader.ReadByte(); var name = Name(reader.ReadInt32()); text.Append($" {index}+{count} {name}={Type()}"); } text.Append('\n'); }
 return reader.BaseStream.Position == file.Length ? (names, text.ToString()) : ([], "trailing bytes");
}
const string expected = "enum EMode: First=0 Second=5 EMode_MAX=6\nThing < - 0:\nThingChild < Thing 1: 0+1 Mode=enum(0,EMode)\nSmall < - 1: 0+1 Count=2\nBig < Small 302: 0+1 Items=8(3) 1+1 Part=struct(Small) 2+45 Grid=7 47+255 Grid=7\n";
foreach (var hidden in new[] { false, true })
{
 var path = Path.Combine(root, hidden ? "hidden-entry.exe" : "sample.exe"); var sample = SyntheticExecutable.Sample(); sample.HideEntryPoint = hidden; sample.Write(path); var before = File.ReadAllBytes(path);
 try
 {
  var result = MappingsGenerator.Generate(path); var (_, text) = Read(result.File); if (text != expected) Console.WriteLine(text);
  Check((hidden ? "Hidden entry point: " : "") + "classes, structs, enums, containers and run-time array size", text == expected);
  Check("Engine layout is recognised", result.Engine == "5.3 or later"); Check("The executable is unchanged", before.AsSpan().SequenceEqual(File.ReadAllBytes(path)));
 }
 catch (UnknownLayoutException error) { Console.WriteLine(error.Message); Check("Sample is read", false); }
}
void Refuses(string name, byte[] bytes, string part) { var path = Path.Combine(root, Guid.NewGuid().ToString("N") + ".exe"); File.WriteAllBytes(path, bytes); try { MappingsGenerator.Generate(path); Check(name, false); } catch (UnknownLayoutException error) { Check(name, error.Message.Contains(part, StringComparison.OrdinalIgnoreCase)); } }
Refuses("A file that is not an executable is refused", new byte[8192], "not a 64-bit Windows executable");
var broken = Path.Combine(root, "broken-source.exe"); SyntheticExecutable.Sample(brokenStruct: true).Write(broken); Refuses("An unknown property type is refused, not skipped", File.ReadAllBytes(broken), "unknown type 39");
var plain = File.ReadAllBytes(Path.Combine(root, "sample.exe")); var marker = plain.AsSpan().IndexOf(Encoding.Unicode.GetBytes("/Script/")); plain[marker + 2] = (byte)'X'; Refuses("An executable without script packages is refused", plain, "script packages");
Console.WriteLine(failures == 0 ? "all passed" : failures + " failed"); return failures == 0 ? 0 : 1;

static int Compare(string binary, string listing)
{
 // Every listed row counts as a boundary; rows without an instruction name are bytes the listing could not decode. Only the main code section is read.
 using var image = new PeImage(binary); var decoder = new X64Decoder(); long count = 0, wrong = 0; var pattern = new System.Text.RegularExpressions.Regex(@"^  ([0-9A-F]{16}): (?:[0-9A-F]{2} ?)+(?:\s+(\S+))?");
 var rows = File.ReadLines(listing).Select(line => pattern.Match(line)).Where(m => m.Success).Select(m => (At: Convert.ToUInt64(m.Groups[1].Value, 16), Name: m.Groups[2].Value)).ToArray();
 for (var i = 0; i + 1 < rows.Length; i++)
 {
  var (at, name) = rows[i]; if (name is "" or "??" or "db" or "int" || rows[i + 1].Name is "" or "??") continue;
  var length = rows[i + 1].At - at; if (length > 15) continue; var bytes = image.CodeBytes(at, 15); if (bytes.Length < 15) continue; count++;
  if (!decoder.Decode(bytes, at) || (ulong)decoder.Length != length) { if (wrong++ < 40) Console.WriteLine($"{at:X} {name}: listed {length}, decoded {decoder.Length}"); }
 }
 Console.WriteLine($"{count} instructions, {wrong} differ"); return count > 0 && wrong == 0 ? 0 : 1;
}
