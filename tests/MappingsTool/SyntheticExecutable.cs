using System.Buffers.Binary;
using System.Text;

// Builds a tiny but complete Win64 executable image with hand-made type tables. It is only ever read as a file, never started.
sealed class SyntheticExecutable
{
 const ulong Base = 0x140000000; const int Page = 0x4000, Headers = 0x400;
 readonly byte[] text = new byte[Page], readOnly = new byte[Page], data = new byte[Page]; int code, constants, variables; readonly List<(int Slot, string Label)> fixes = []; readonly Dictionary<string, ulong> labels = []; readonly List<int> functions = [];
 internal bool HideEntryPoint;
 internal void Function(string label) { while (code % 16 != 0) text[code++] = 0xCC; labels[label] = Base + 0x1000 + (uint)code; functions.Add(code); }
 internal void Emit(params byte[] bytes) { bytes.CopyTo(text, code); code += bytes.Length; }
 // An instruction that ends in a 32-bit relative address of the label.
 internal void Relative(string label, params byte[] opcode) { Emit(opcode); fixes.Add((code, label)); code += 4; }
 internal void Constant(string label, params object[] values) => constants = Place(label, readOnly, constants, 0x1000 + Page, values);
 internal void Variable(string label, params object[] values) => variables = Place(label, data, variables, 0x1000 + 2 * Page, values);
 readonly List<(byte[] Section, int At, string Label)> pointers = [];
 int Place(string label, byte[] section, int at, int rva, object[] values)
 {
  at = (at + 15) & ~15; labels[label] = Base + (uint)(rva + at);
  foreach (var value in values)
   switch (value)
   {
    case string target: pointers.Add((section, at, target)); at += 8; break;
    case byte one: section[at++] = one; break;
    case short two: BinaryPrimitives.WriteInt16LittleEndian(section.AsSpan(at), two); at += 2; break;
    case int four: BinaryPrimitives.WriteInt32LittleEndian(section.AsSpan(at), four); at += 4; break;
    case long eight: BinaryPrimitives.WriteInt64LittleEndian(section.AsSpan(at), eight); at += 8; break;
    case byte[] raw: raw.CopyTo(section, at); at += raw.Length; break;
   }
  return at;
 }
 internal static byte[] Wide(string value) => Encoding.Unicode.GetBytes(value + "\0");
 internal static byte[] Narrow(string value) => Encoding.ASCII.GetBytes(value + "\0");
 internal void Write(string path)
 {
  foreach (var (slot, label) in fixes) BinaryPrimitives.WriteInt32LittleEndian(text.AsSpan(slot), (int)((long)labels[label] - (long)(Base + 0x1000 + (uint)slot + 4)));
  foreach (var (section, at, label) in pointers) BinaryPrimitives.WriteUInt64LittleEndian(section.AsSpan(at), labels[label]);
  var unwind = (constants + 15) & ~15; readOnly[unwind] = 1; var table = unwind + 16;
  for (var i = 0; i < functions.Count; i++) { var end = i + 1 < functions.Count ? functions[i + 1] : code; foreach (var (offset, value) in new[] { (0, 0x1000 + functions[i]), (4, 0x1000 + end), (8, 0x1000 + Page + unwind) }) BinaryPrimitives.WriteInt32LittleEndian(readOnly.AsSpan(table + i * 12 + offset), value); }
  // One relocation block per page that holds pointers in the read-only data.
  var relocations = table + functions.Count * 12; relocations = (relocations + 3) & ~3; var next = relocations;
  foreach (var page in pointers.Where(p => p.Section == readOnly).GroupBy(p => p.At >> 12).OrderBy(g => g.Key))
  {
   var entries = page.Select(p => (ushort)(0xA000 | p.At & 0xFFF)).Order().ToList(); if (entries.Count % 2 != 0) entries.Add(0);
   BinaryPrimitives.WriteInt32LittleEndian(readOnly.AsSpan(next), 0x1000 + Page + (page.Key << 12)); BinaryPrimitives.WriteInt32LittleEndian(readOnly.AsSpan(next + 4), 8 + entries.Count * 2); next += 8;
   foreach (var entry in entries) { BinaryPrimitives.WriteUInt16LittleEndian(readOnly.AsSpan(next), entry); next += 2; }
  }
  var file = new byte[Headers + 3 * Page]; void U16(int at, int v) => BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(at), (ushort)v); void U32(int at, int v) => BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(at), v);
  U16(0, 0x5A4D); U32(0x3C, 0x80); U32(0x80, 0x4550); U16(0x84, 0x8664); U16(0x86, 3); U16(0x94, 240); U16(0x98, 0x20B);
  U32(0x98 + 16, HideEntryPoint ? 0x1000 + Page : (int)(labels["entry"] - Base)); BinaryPrimitives.WriteUInt64LittleEndian(file.AsSpan(0x98 + 24), Base);
  U32(0x98 + 112 + 24, 0x1000 + Page + table); U32(0x98 + 112 + 28, functions.Count * 12); U32(0x98 + 112 + 40, 0x1000 + Page + relocations); U32(0x98 + 112 + 44, next - relocations);
  var sections = new[] { (".text", text), (".rdata", readOnly), (".data", data) };
  for (var i = 0; i < 3; i++) { var at = 0x98 + 240 + 40 * i; Encoding.ASCII.GetBytes(sections[i].Item1).CopyTo(file, at); U32(at + 8, Page); U32(at + 12, 0x1000 + i * Page); U32(at + 16, Page); U32(at + 20, Headers + i * Page); sections[i].Item2.CopyTo(file, Headers + i * Page); }
  File.WriteAllBytes(path, file);
 }

 // One script package with a root class, a child class, two structs and an enum, laid out the way the engine's 5.3 generator does.
 internal static SyntheticExecutable Sample(bool brokenStruct = false)
 {
  var x = new SyntheticExecutable();
  x.Function("entry"); x.Relative("startup", 0xE8); x.Emit(0xC3);
  x.Function("startup"); x.Relative("initializersEnd", 0x48, 0x8D, 0x15); x.Relative("initializers", 0x48, 0x8D, 0x0D); x.Relative("runTable", 0xE8); x.Emit(0xC3);
  x.Function("runTable"); x.Emit(0xC3);
  // RegisterCompiledInInfo(package, classes, 2, structs, 2, enums, 1); the last three arguments go to the stack.
  x.Function("initialize"); x.Emit(0x48, 0x83, 0xEC, 0x48, 0xC7, 0x44, 0x24, 0x30, 1, 0, 0, 0); x.Relative("enumRecords", 0x48, 0x8D, 0x05); x.Emit(0x48, 0x89, 0x44, 0x24, 0x28, 0xC7, 0x44, 0x24, 0x20, 2, 0, 0, 0);
  x.Relative("structRecords", 0x4C, 0x8D, 0x0D); x.Emit(0x41, 0xB8, 2, 0, 0, 0); x.Relative("classRecords", 0x48, 0x8D, 0x15); x.Relative("scriptName", 0x48, 0x8D, 0x0D); x.Relative("register", 0xE8); x.Emit(0x48, 0x83, 0xC4, 0x48, 0xC3);
  // Fills the array size of one property at run time through a vector register: movups xmm0,[constant]; movups [table],xmm0.
  x.Function("fillTable"); x.Relative("lateValues", 0x0F, 0x10, 0x05); x.Relative("lateTable", 0x0F, 0x11, 0x05); x.Emit(0xC3);
  x.Function("register"); x.Emit(0xC3); x.Function("construct"); x.Emit(0xC3);
  foreach (var (name, table) in new[] { ("package", "packageTable"), ("root", "rootTable"), ("child", "childTable"), ("small", "smallTable"), ("big", "bigTable"), ("mode", "modeTable") })
  { x.Function(name); x.Relative(table, 0x48, 0x8D, 0x15); x.Relative("storage", 0x48, 0x8D, 0x0D); x.Relative("construct", 0xE8); x.Emit(0xC3); }
  // The getters are thunks: xor ecx,ecx; jmp.
  foreach (var name in new[] { "root", "child" }) { x.Function(name + "Getter"); x.Emit(0x31, 0xC9); x.Relative(name + "Body", 0xE9); x.Function(name + "Body"); x.Emit(0xC3); }
  x.Variable("storage", 0L);
  x.Constant("initializers", "initialize", 0L, "fillTable"); x.Constant("initializersEnd", 0L);
  x.Constant("scriptName", Wide("/Script/Sample")); x.Constant("scriptNarrow", Narrow("/Script/Sample"));
  foreach (var name in new[] { "UThing", "UThingChild", "Small", "Big", "EMode" }) { x.Constant("w:" + name, Wide(name)); x.Constant("n:" + name, Narrow(name)); }
  foreach (var name in new[] { "Count", "Items", "Mode", "Part", "Grid", "EMode::First", "EMode::Second" }) x.Constant("n:" + name, Narrow(name));
  x.Constant("classRecords", "root", "rootGetter", "w:UThing", 0L, 0L, "child", "childGetter", "w:UThingChild", 0L, 0L);
  x.Constant("structRecords", "small", 0L, "w:Small", 0L, 0L, "big", 0L, "w:Big", 0L, 0L); x.Constant("enumRecords", "mode", "w:EMode", 0L, 0L);
  x.Constant("packageTable", "scriptNarrow", 0L, 0, 0);
  // Property: name, unused, flags, type, size at 0x30, reference at 0x38.
  object[] Property(string name, byte type, short size = 1, object? reference = null) => ["n:" + name, 0L, 0L, type, (byte)0, (short)0, 0, 0L, 0L, size, (short)0, 0, reference ?? 0L];
  x.Constant("p:count", Property("Count", 3)); x.Constant("p:items", Property("Items", 22)); x.Constant("p:itemsInner", Property("Items", 10)); x.Constant("p:mode", Property("Mode", 30, 1, "mode")); x.Constant("p:modeInner", Property("Mode", 0));
  x.Constant("p:part", Property("Part", (byte)(brokenStruct ? 39 : 25), 1, "small")); x.Variable("p:grid", Property("Grid", 11, 0));
  // The grid's array size (300) is only written by the initializer above.
  x.Constant("lateValues", (short)300, (short)0, 0, 0L);
  x.labels["lateTable"] = x.labels["p:grid"] + 0x30;
  x.Constant("smallProperties", "p:count"); x.Constant("childProperties", "p:modeInner", "p:mode");
  // Container properties are followed by their inner property when the table is read backwards.
  x.Constant("bigProperties", "p:itemsInner", "p:items", "p:part", "p:grid");
  x.Constant("smallTable", "package", 0L, 0L, "n:Small", "smallProperties", (short)1, (short)0, 0); x.Constant("bigTable", "package", "small", 0L, "n:Big", "bigProperties", (short)4, (short)0, 0);
  x.Constant("modeValues", "n:EMode::First", 0L, "n:EMode::Second", 5L); x.Constant("modeTable", "package", 0L, "n:EMode", "n:EMode", "modeValues", 0, (short)2, (short)0);
  x.Constant("rootDependencies", "package"); x.Constant("childDependencies", "root", "package");
  x.Constant("rootTable", "root", 0L, 0L, "rootDependencies", 0L, 0L, 0L, 1); x.Constant("childTable", "child", 0L, 0L, "childDependencies", 0L, "childProperties", 0L, 2 | 2 << 15);
  return x;
 }
}
