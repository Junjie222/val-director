// Contains code under the MIT License, Copyright (c) 2026 Marcel K.; see LICENSE.txt in this folder.
namespace ValorantMappings;

// Finds the reflection tables the engine compiles into the executable and turns them into named classes, structs and enums.
// Unreal Engine 5.0 and later only. Every table is checked against the others; anything that does not fit stops the run.
sealed class MappingsReader
{
 // Property types as the engine numbers them in its generated tables, without the flag bits.
 const int KindByte = 0, KindArray = 22, KindMap = 23, KindSet = 24, KindStruct = 25, KindEnum = 30, KindOptional = 33, KindLast = 40;
 // The same types as the mappings file numbers them; 255 has no counterpart there.
 static readonly byte[] fileTypes = [0, 23, 22, 2, 21, 20, 19, 18, 2, 19, 3, 7, 1, 33, 14, 15, 17, 31, 4, 12, 5, 10, 8, 24, 25, 9, 6, 13, 32, 11, 26, 27, 7, 28, 255, 29, 30, 34, 255, 255, 255];
 const byte FileByte = 0, FileArray = 8, FileStruct = 9, FileMap = 24, FileSet = 25, FileEnum = 26, FileOptional = 28;
 const int NoName = -1, MaxCount = 0xFFFF, SuperArgument = 12, StorageArgument = 2;
 sealed record Layout(string Engine, int ArrayDim, bool ArrayDim16, int Reference, int StructProperties, int StructCount, bool StructCount16, int ClassCount, bool ClassCountPacked, int EnumCount, bool EnumCount16);
 static readonly Layout[] layouts =
 [
  new("5.0", 0x20, false, 0x28, 0x30, 0x38, false, 0x40, false, 0x28, false),
  new("5.1 to 5.2", 0x20, false, 0x40, 0x30, 0x38, false, 0x40, false, 0x28, false),
  new("5.3 or later", 0x30, true, 0x38, 0x20, 0x28, true, 0x38, true, 0x2C, true)
 ];
 const uint PropertyType = 0x18, StructOps = 0x10, StructName = 0x18, EnumName = 0x10, EnumValues = 0x20, ClassDependencies = 0x18, ClassDependencyCount = 0x38, ClassProperties = 0x28, PackageTypes = 0x08, PackageTypeCount = 0x10;
 enum Table { Struct, Enum, Class, Package }
 sealed record Batch(ulong Package, ulong[] Arrays, ulong[] Counts);
 sealed record ClassRecord(ulong Construct, ulong Getter, ulong Name);
 sealed record ClassInfo(int Name, ulong Parameters, ulong Construct, ulong Getter, string RegisteredName);
 readonly record struct TypeNode(byte Type, int Name = NoName);
 sealed record PropertyRow(int Index, int ArrayDim, int Name, TypeNode[] Types);
 sealed record StructRow(int Name, int Super, int IndexCount, List<PropertyRow> Properties);
 sealed record EnumRow(int Name, (ulong Value, int Name)[] Values);

 readonly PeImage image; readonly CodeAnalysis code; Layout? layout; string owner = "";
 readonly List<string> names = []; readonly Dictionary<string, int> nameIndex = new(StringComparer.Ordinal);
 readonly List<ClassRecord> classRecords = []; readonly List<(ulong Registrar, ulong Name)> single = []; readonly List<ulong> registeredStructs = [], registeredEnums = [];
 readonly HashSet<ulong> initialized = []; readonly List<ClassInfo> classes = []; readonly Dictionary<ulong, int> classOfFunction = [];
 readonly List<string> packages = []; readonly Dictionary<ulong, int> packageOfTable = []; readonly List<ulong> structQueue = []; readonly List<(ulong Table, int Package)> enumQueue = [];
 readonly Dictionary<(ulong, Table), ulong> tableOfFunction = []; readonly Dictionary<ulong, int> structNames = [], enumNames = []; readonly HashSet<string> usedEnumNames = new(StringComparer.Ordinal);
 readonly List<EnumRow> enums = []; readonly List<StructRow> structs = [];
 internal string Engine => layout?.Engine ?? "";
 internal int NameCount => names.Count;
 internal int EnumCount => enums.Count;
 internal int StructCount => structs.Count;

 internal MappingsReader(PeImage image)
 {
  this.image = image; code = new(image);
  var initializers = Initializers(); foreach (var function in initializers) ApplyStores(function);
  ReadBatches(initializers); ReadSingleRegistrations(initializers);
  foreach (var (registrar, _) in single) if (FindTable(registrar, Table.Struct) != 0) registeredStructs.Add(registrar);
  layout = DetectLayout(); ClassifySingles();
  if (classRecords.Count == 0) throw Unknown("it registers no classes");
  CollectClasses();
  foreach (var registrar in registeredStructs) QueueStruct(Required(registrar, Table.Struct, "struct"));
  foreach (var registrar in registeredEnums) QueueEnum(Required(registrar, Table.Enum, "enum"));
  CollectPackageTypes(); ReadClasses();
  for (var i = 0; i < structQueue.Count; i++) ReadStruct(structQueue[i]);
  for (var i = 0; i < enumQueue.Count; i++) ReadEnum(enumQueue[i].Table, enumQueue[i].Package);
 }
 static UnknownLayoutException Unknown(string detail) => new($"This game version stores its type tables in a way this tool does not know: {detail}.");
 ulong Required(ulong function, Table kind, string what) { var table = FindTable(function, kind); return table != 0 ? table : throw Unknown($"the {what} function at 0x{function:x}{(owner.Length == 0 ? "" : " in " + owner)} has no {what} table"); }

 // The C++ startup code, which the entry point calls or jumps to, runs each table of static initializers with a first and a last address.
 List<ulong> Initializers()
 {
  if (!image.IsCode(image.EntryPoint)) return LongestCodeTable();
  var found = new List<ulong>();
  foreach (var startup in code.Analyze(image.EntryPoint).Calls) foreach (var call in code.Analyze(startup.Target).Calls)
  {
   ulong first = call.ConstantOrZero(0), last = call.ConstantOrZero(1);
   if (!image.IsReadOnlyData(first) || !image.IsReadOnlyData(last) || last <= first || (last - first) % 8 != 0) continue;
   var table = Pointers(first, (int)((last - first) / 8));
   if (table.All(entry => entry == 0 || image.IsCode(entry))) found.AddRange(table.Where(entry => entry != 0));
  }
  return found.Count > 0 ? found : throw Unknown("its startup code runs no table of static initializers");
 }
 // Some builds start outside the normal code section, which hides the startup code. The initializer table is still the longest
 // run of code pointers in the read-only data, with zeros between its parts.
 List<ulong> LongestCodeTable()
 {
  var slots = image.PointerSlots(image.ReadOnlyData); var runs = new List<(int First, int Count)>();
  for (int first = 0, i = 1; i <= slots.Count; i++) if (i == slots.Count || slots[i] - slots[i - 1] is var gap && (gap > 32 || gap % 8 != 0)) { runs.Add((first, i - first)); first = i; }
  foreach (var (first, count) in runs.OrderByDescending(r => r.Count).Take(8))
  {
   var table = Pointers(slots[first], (int)((slots[first + count - 1] + 8 - slots[first]) / 8));
   if (table.All(entry => entry == 0 || image.IsCode(entry))) return [.. table.Where(entry => entry != 0)];
  }
  throw Unknown("it has no table of static initializers");
 }
 ulong[] Pointers(ulong address, int count) { var values = new ulong[count]; image.Read(address, System.Runtime.InteropServices.MemoryMarshal.AsBytes(values.AsSpan())); return values; }
 // Tables with values known only at run time are filled by static initializers; their constant stores are applied to the overlay.
 void ApplyStores(ulong function) { foreach (var store in code.Analyze(function).Stores) image.Write(store.Address, store.Value, store.Size); }
 static bool IdentifierChar(int c) => c is '_' or >= '0' and <= '9' or >= 'A' and <= 'Z' or >= 'a' and <= 'z';
 bool IsWideName(ulong at) => image.IsReadOnlyData(at) && IdentifierChar(image.Read<ushort>(at));
 bool IsName(ulong at) => image.IsReadOnlyData(at) && IdentifierChar(image.Read<byte>(at));
 bool IsIdentifier(ulong at) => IsName(at) && image.Utf8(at).All(c => c == ':' || IdentifierChar(c));

 // The engine registers each generated file once: package, classes, count, structs, count, enums, count.
 void ReadBatches(List<ulong> initializers)
 {
  var candidates = new List<(ulong Target, int Shift, Batch Batch)>(); var values = new ulong[7];
  foreach (var initializer in initializers) foreach (var call in code.Analyze(initializer).Calls) for (var shift = 0; shift < 2; shift++)
  {
   var constant = true; for (var i = 0; i < 7 && constant; i++) { var value = call.Constant(shift + i); constant = value.HasValue; values[i] = value ?? 0; }
   if (constant && values[2] <= 4096 && values[4] <= 4096 && values[6] <= 4096 && image.IsReadOnlyData(values[0])) candidates.Add((call.Target, shift, new(values[0], [values[1], values[3], values[5]], [values[2], values[4], values[6]])));
  }
  var winner = candidates.Where(c => image.StartsWithUtf16(c.Batch.Package, "/Script/")).GroupBy(c => (c.Target, c.Shift)).MaxBy(g => g.Count())?.Key ?? throw Unknown("no registration of its script packages was found");
  var batches = candidates.Where(c => (c.Target, c.Shift) == winner).Select(c => c.Batch).ToArray();
  IEnumerable<ulong> Records(Batch batch, int array, int stride) { for (var i = 0UL; i < batch.Counts[array]; i++) yield return batch.Arrays[array] + i * (uint)stride; }
  bool ClassLayout(int stride, int name) => batches.All(b => Records(b, 0, stride).All(r => image.IsCode(image.Pointer(r)) && IsWideName(image.Pointer(r + (uint)name)) && (name != 0x10 || image.IsCode(image.Pointer(r + 8)))));
  var classLayout = new (int Stride, int Name)[] { (0x28, 0x10), (0x30, 0x10), (0x20, 0x08), (0x28, 0x08) }.Where(c => ClassLayout(c.Stride, c.Name)).Cast<(int Stride, int Name)?>().FirstOrDefault();
  var structStride = new[] { 0x28, 0x30 }.FirstOrDefault(stride => batches.All(b => Records(b, 1, stride).All(r => IsWideName(image.Pointer(r + 0x10)))));
  if (classLayout is not var (classStride, classNameAt) || structStride == 0) throw Unknown("its class or struct registration records have a new size");
  foreach (var batch in batches)
  {
   foreach (var record in Records(batch, 0, classStride)) { var construct = image.Pointer(record); classRecords.Add(new(construct, classNameAt == 0x10 ? image.Pointer(record + 8) : construct, image.Pointer(record + (uint)classNameAt))); }
   foreach (var record in Records(batch, 1, structStride)) registeredStructs.Add(image.Pointer(record));
   foreach (var record in Records(batch, 2, 0x20)) { if (!IsWideName(image.Pointer(record + 8))) throw Unknown($"the enum registration at 0x{record:x} has no name"); registeredEnums.Add(image.Pointer(record)); }
  }
 }
 // Types the engine registers one by one: a class (register, getter, package, name) or a struct or enum (register, package, name).
 void ReadSingleRegistrations(List<ulong> initializers)
 {
  foreach (var initializer in initializers) foreach (var call in code.Analyze(initializer).Calls) for (var package = 1; package < 5; package++)
  {
   ulong At(int index) => call.ConstantOrZero(index);
   if (!image.StartsWithUtf16(At(package), "/Script/")) continue;
   if (package >= 3 && IsWideName(At(package - 1)) && image.IsCode(At(package - 2)) && image.IsCode(At(package - 3))) { classRecords.Add(new(At(package - 3), At(package - 2), At(package - 1))); break; }
   if (!image.IsCode(At(package - 1))) continue;
   if (package == 1 && call.Constant(package + 1) is null) { single.Add((At(package - 1), 0)); break; }
   if (!IsWideName(At(package + 1))) continue;
   if (package >= 2 && image.IsCode(At(package - 2))) { classRecords.Add(new(At(package - 2), At(package - 1), At(package + 1))); break; }
   single.Add((At(package - 1), At(package + 1))); break;
  }
 }
 void ClassifySingles()
 {
  foreach (var (registrar, name) in single)
  {
   if (FindTable(registrar, Table.Struct) != 0) continue;
   if (FindTable(registrar, Table.Enum) != 0) { registeredEnums.Add(registrar); continue; }
   if (name == 0) throw Unknown($"the registration of 0x{registrar:x} names no type and has no struct or enum table");
   classRecords.Add(new(registrar, registrar, name));
  }
 }

 bool IsTable(ulong at, Table kind)
 {
  if (!image.IsData(at)) return false;
  ulong Field(uint offset) => image.Pointer(at + offset);
  bool CodeOrNull(uint offset) => Field(offset) is var value && (value == 0 || image.IsCode(value));
  switch (kind)
  {
   case Table.Package: return image.IsReadOnlyData(Field(0)) && image.Utf8(Field(0)).StartsWith("/Script/", StringComparison.Ordinal);
   case Table.Struct: return image.IsCode(Field(0)) && CodeOrNull(8) && CodeOrNull(StructOps) && IsIdentifier(Field(StructName));
   case Table.Enum:
   {
    if (layout is null || !image.IsCode(Field(0)) || !CodeOrNull(8) || !IsIdentifier(Field(EnumName)) || !IsIdentifier(Field(EnumValues - 8))) return false;
    var values = Field(EnumValues); var count = CountOfEnum(at);
    // An enum without values has no value array; other tables have other data there.
    if (count is < 0 or >= MaxCount || (count == 0 ? values != 0 : !image.IsData(values))) return false;
    for (var i = 0; i < count; i++) if (!IsIdentifier(image.Pointer(values + (uint)i * 16))) return false;
    // The outer of an enum is its package; the outer of a delegate can be a class.
    return FindTable(Field(0), Table.Package) != 0;
   }
   default:
   {
    if (layout is null || !image.IsCode(Field(0))) return false;
    var dependencies = Field(ClassDependencies); var count = image.Read<uint>(at + ClassDependencyCount); if (layout.ClassCountPacked) count &= 0xF;
    if (count is 0 or > 255 || !image.IsData(dependencies) || Pointers(dependencies, (int)count).Any(d => !image.IsCode(d))) return false;
    var properties = PropertyCountOfClass(at); return properties <= MaxCount && (properties == 0 || image.IsData(Field(ClassProperties)));
   }
  }
 }
 int CountOfEnum(ulong at) => layout!.EnumCount16 ? image.Read<short>(at + (uint)layout.EnumCount) : image.Read<int>(at + (uint)layout.EnumCount);
 // 5.3 packs the dependency, function, property and interface counts into one word.
 uint PropertyCountOfClass(ulong at) { var value = image.Read<uint>(at + (uint)layout!.ClassCount); return layout.ClassCountPacked ? value >> 15 & 0x7FF : value; }
 uint Count(ulong at, bool count16) => count16 ? image.Read<ushort>(at) : image.Read<uint>(at);

 // A type's construct function passes its table as the second argument, and can build it first.
 void CollectTables(ulong function, Table kind, List<ulong> found)
 {
  if (initialized.Add(function)) ApplyStores(function);
  foreach (var call in code.Analyze(function).Calls) { var table = call.ConstantOrZero(1); if (!found.Contains(table) && IsTable(table, kind)) found.Add(table); }
 }
 ulong FindTable(ulong function, Table kind)
 {
  function = code.FollowThunks(function); if (tableOfFunction.TryGetValue((function, kind), out var known)) return known;
  var found = new List<ulong>(); CollectTables(function, kind, found);
  if (found.Count == 0 && kind is Table.Struct or Table.Enum && found.Count == 0) foreach (var callee in code.Analyze(function).CodeReferences) CollectTables(code.FollowThunks(callee), kind, found);
  if (found.Count > 1) throw Unknown($"the function at 0x{function:x} points to {found.Count} tables of one kind");
  return tableOfFunction[(function, kind)] = found.Count == 0 ? 0 : found[0];
 }
 int PackageOf(ulong table)
 {
  var package = FindTable(image.Pointer(table), Table.Package); if (package == 0) throw Unknown($"the type table at 0x{table:x} belongs to no package");
  if (packageOfTable.TryGetValue(package, out var index)) return index;
  packages.Add(image.Utf8(image.Pointer(package))); return packageOfTable[package] = packages.Count - 1;
 }
 // Packages also list structs that nothing registers.
 void CollectPackageTypes()
 {
  foreach (var table in packageOfTable.Keys.Order().ToArray())
  {
   var types = image.Pointer(table + PackageTypes); var count = image.Read<uint>(table + PackageTypeCount);
   if (count > MaxCount || count > 0 && !image.IsData(types)) throw Unknown($"the package table at 0x{table:x} lists {count} types");
   foreach (var function in Pointers(types, (int)count))
    if (FindTable(function, Table.Struct) is not 0 and var structTable) QueueStruct(structTable); else if (FindTable(function, Table.Enum) is not 0 and var enumTable) QueueEnum(enumTable);
  }
 }

 Layout DetectLayout()
 {
  var sample = registeredStructs.Select(r => FindTable(r, Table.Struct)).Where(t => t != 0).Take(256).ToArray(); Layout? best = null; var most = 0L;
  foreach (var candidate in layouts) { var score = sample.Sum(table => Score(candidate, table)); if (score > most) { most = score; best = candidate; } }
  return best ?? throw Unknown("its property tables match no supported engine version");
 }
 long Score(Layout candidate, ulong table)
 {
  var properties = image.Pointer(table + (uint)candidate.StructProperties); var count = Count(table + (uint)candidate.StructCount, candidate.StructCount16);
  if (count > MaxCount || count > 0 && !image.IsData(properties)) return 0;
  for (var i = 0U; i < count; i++)
  {
   var property = image.Pointer(properties + 8 * i); if (!image.IsData(property) || !IsName(image.Pointer(property))) return 0;
   var kind = image.Read<byte>(property + PropertyType) & 0x3F; var arrayDim = Count(property + (uint)candidate.ArrayDim, candidate.ArrayDim16);
   if (arrayDim is 0 or > MaxCount || kind == KindStruct && !image.IsCode(image.Pointer(property + (uint)candidate.Reference))) return 0;
  }
  return 1 + count;
 }

 int Name(string name) { if (nameIndex.TryGetValue(name, out var index)) return index; names.Add(name); return nameIndex[name] = names.Count - 1; }
 int QueueStruct(ulong table) { if (structNames.TryGetValue(table, out var known)) return known; structQueue.Add(table); return structNames[table] = Name(image.Utf8(image.Pointer(table + StructName))); }
 int QueueEnum(ulong table)
 {
  if (enumNames.TryGetValue(table, out var known)) return known;
  var index = enumNames[table] = Name(image.Utf8(image.Pointer(table + EnumName))); enumQueue.Add((table, PackageOf(table))); return index;
 }
 int? FindClass(ulong function) => classOfFunction.TryGetValue(code.FollowThunks(function), out var index) ? index : null;
 // A class is known by its construct function and by its getter; the same class can register twice.
 void CollectClasses()
 {
  foreach (var record in classRecords)
  {
   var construct = code.FollowThunks(record.Construct); if (classOfFunction.ContainsKey(construct)) continue;
   var registered = image.Utf16(record.Name); var name = Name(registered[1..]); var table = FindTable(construct, Table.Class);
   classOfFunction[construct] = classes.Count; classOfFunction.TryAdd(code.FollowThunks(record.Getter), classes.Count); classes.Add(new(name, table, construct, record.Getter, registered));
  }
 }
 static string BodyName(string registered) { var name = registered[1..]; return name.StartsWith("DEPRECATED_", StringComparison.Ordinal) ? name["DEPRECATED_".Length..] : name; }
 // The getter passes package and unprefixed class name to the shared class constructor, through at most two functions.
 CallSite? ClassBody(ulong function, string name, int depth)
 {
  var calls = code.Analyze(function).Calls;
  foreach (var call in calls) if (call.Constant(0) is { } package && call.Constant(1) is { } text && image.StartsWithUtf16(package, "/Script/") && image.IsReadOnlyData(text) && image.Utf16(text) == name) return call;
  if (depth < 2) foreach (var call in calls) if (image.IsCode(call.Target) && ClassBody(code.FollowThunks(call.Target), name, depth + 1) is { } body) return body;
  return null;
 }
 CallSite? ClassBody(ClassInfo info) => ClassBody(code.FollowThunks(info.Getter), BodyName(info.RegisteredName), 0);
 // The first dependency of a class with a table is its super; a class without one names its super in the shared constructor call.
 ulong SharedConstructor()
 {
  var votes = new Dictionary<ulong, int>(); var seen = 0; var agree = 0;
  foreach (var info in classes)
  {
   if (seen == 256) break; if (info.Parameters == 0 || FindClass(image.Pointer(image.Pointer(info.Parameters + ClassDependencies))) is not { } super || ClassBody(info) is not { } body) continue;
   seen++; votes[body.Target] = votes.GetValueOrDefault(body.Target) + 1; if (FindClass(body.ConstantOrZero(SuperArgument)) == super) agree++;
  }
  if (seen == 0 || agree * 2 < seen) throw Unknown("its classes do not show where a class names its super class");
  return votes.MaxBy(v => v.Value).Key;
 }
 int IntrinsicSuper(int index, ref ulong shared)
 {
  var info = classes[index]; var body = ClassBody(info);
  if (body is not null && shared == 0) shared = SharedConstructor();
  if (body is not null && body.Target == shared)
  {
   var getter = body.ConstantOrZero(SuperArgument);
   return FindClass(getter) ?? ClassOfBody(getter, shared) ?? throw Unknown($"the super class of {info.RegisteredName} is not registered");
  }
  var construct = IntrinsicConstruct(code.FollowThunks(info.Construct), code.FollowThunks(info.Getter), 0) ?? throw Unknown($"the class {info.RegisteredName} is never constructed");
  var supers = code.Analyze(construct).CodeReferences.Select(FindClass).Where(c => c is { } found && found != index).Distinct().ToArray();
  return supers.Length == 1 ? supers[0]!.Value : throw Unknown($"the class {info.RegisteredName} has {supers.Length} super classes");
 }
 // A class can have a second getter; both pass the same storage address.
 int? ClassOfBody(ulong getter, ulong shared)
 {
  var body = code.Analyze(code.FollowThunks(getter)).Calls.FirstOrDefault(c => c.Target == shared);
  if (body?.Constant(StorageArgument) is not { } storage || body.Constant(1) is not { } text || !image.IsReadOnlyData(text)) return null;
  var name = image.Utf16(text); var found = classes.FindIndex(info => BodyName(info.RegisteredName) == name && ClassBody(info)?.Constant(StorageArgument) == storage); return found < 0 ? null : found;
 }
 ulong? IntrinsicConstruct(ulong function, ulong getter, int depth)
 {
  var callees = code.Analyze(function).CodeReferences.Select(code.FollowThunks).ToArray(); if (callees.Contains(getter)) return function;
  if (depth < 2) foreach (var callee in callees) if (IntrinsicConstruct(callee, getter, depth + 1) is { } construct) return construct;
  return null;
 }

 void ReadClasses()
 {
  var shared = 0UL;
  for (var index = 0; index < classes.Count; index++)
  {
   var info = classes[index]; int? super; List<PropertyRow> properties = []; var slots = 0;
   if (info.Parameters != 0)
   {
    var first = image.Pointer(image.Pointer(info.Parameters + ClassDependencies)); super = FindClass(first);
    if (super is null && FindTable(first, Table.Package) == 0) throw Unknown($"the first dependency of {info.RegisteredName} is neither a class nor a package");
    (properties, slots) = ReadProperties(image.Pointer(info.Parameters + ClassProperties), PropertyCountOfClass(info.Parameters), info.RegisteredName);
   }
   else super = IntrinsicSuper(index, ref shared);
   structs.Add(new(info.Name, super is { } parent && parent != index ? classes[parent].Name : NoName, slots, properties));
  }
 }
 void ReadStruct(ulong table)
 {
  var name = structNames[table]; owner = names[name]; var super = image.Pointer(table + 8); var superName = super == 0 ? NoName : QueueStruct(Required(super, Table.Struct, "struct"));
  var (properties, slots) = ReadProperties(image.Pointer(table + (uint)layout!.StructProperties), Count(table + (uint)layout.StructCount, layout.StructCount16), names[name]); structs.Add(new(name, superName, slots, properties));
 }
 // The engine adds properties in reverse table order; an inner property follows its container in that order.
 (List<PropertyRow> Properties, int Slots) ReadProperties(ulong table, uint count, string name)
 {
  owner = name; if (count > MaxCount) throw Unknown($"{name} has {count} properties");
  var pointers = Pointers(table, (int)count); var next = pointers.Length; var rows = new List<PropertyRow>(); var types = new List<TypeNode>();
  while (next > 0)
  {
   var entry = pointers[--next]; var property = Name(image.Utf8(image.Pointer(entry))); var arrayDim = Count(entry + (uint)layout!.ArrayDim, layout.ArrayDim16);
   if (arrayDim is 0 or > MaxCount) throw Unknown($"a property of {name} has the array size {arrayDim}");
   types.Clear(); ReadType(entry, pointers, ref next, types, 0); TypeNode[] type = [.. types];
   // The mappings file holds at most 255 elements per row; further rows of the same property hold the rest.
   for (var rest = (int)arrayDim; rest > 0; rest -= 255) rows.Add(new(0, Math.Min(rest, 255), property, type));
  }
  rows.Reverse(); var index = 0; for (var i = 0; i < rows.Count; i++) { rows[i] = rows[i] with { Index = index }; index += rows[i].ArrayDim; }
  return index <= MaxCount ? (rows, index) : throw Unknown($"{name} has {index} property slots");
 }
 void ReadType(ulong property, ulong[] pointers, ref int next, List<TypeNode> types, int depth)
 {
  var kind = image.Read<byte>(property + PropertyType) & 0x3F; var type = kind <= KindLast ? fileTypes[kind] : (byte)255; if (type == 255 || depth > 16) throw Unknown($"a property of {owner} has the unknown type {kind}");
  var reference = image.Pointer(property + (uint)layout!.Reference);
  // A byte with an enum behind it is stored as that enum.
  if (kind == KindByte && reference != 0) { types.Add(new(FileEnum, QueueEnum(Required(reference, Table.Enum, "enum")))); types.Add(new(FileByte)); return; }
  types.Add(new(type, kind == KindStruct ? QueueStruct(Required(reference, Table.Struct, "struct")) : kind == KindEnum ? QueueEnum(Required(reference, Table.Enum, "enum")) : NoName));
  var parent = image.Utf8(image.Pointer(property)); var children = kind == KindMap ? 2 : kind is KindArray or KindSet or KindEnum or KindOptional ? 1 : 0;
  for (var i = 0; i < children; i++)
  {
   if (next == 0) throw Unknown($"the property {parent} in {owner} has no inner property");
   var child = pointers[--next]; var valid = kind == KindEnum ? (image.Read<byte>(child + PropertyType) & 0x3F) <= 7 : image.Utf8(image.Pointer(child)).StartsWith(parent, StringComparison.Ordinal);
   if (!valid) throw Unknown($"the property {parent} in {owner} has an inner property that does not belong to it"); ReadType(child, pointers, ref next, types, depth + 1);
  }
 }

 // The engine adds a MAX value unless one exists or another enum of the package already uses that name.
 void ReadEnum(ulong table, int package)
 {
  var name = names[enumNames[table]]; var values = image.Pointer(table + EnumValues); var count = CountOfEnum(table); if (count is < 0 or >= MaxCount) throw Unknown($"the enum {name} has {count} values");
  var rows = new List<(string Full, ulong Value)>(count); for (var i = 0; i < count; i++) rows.Add((image.Utf8(image.Pointer(values + (uint)i * 16)), image.Pointer(values + (uint)i * 16 + 8)));
  var regular = rows.All(r => !r.Full.Contains("::", StringComparison.Ordinal)); string Full(string item) => regular || item.Contains("::", StringComparison.Ordinal) ? item : name + "::" + item;
  bool Contains(string item) => rows.Any(r => r.Full.Equals(item, StringComparison.OrdinalIgnoreCase));
  var scope = packages[package] + "\n"; var max = Full(Prefix(rows, name) + "_MAX");
  if (!Contains(Full("MAX")) && !Contains(max) && !usedEnumNames.Contains((scope + max).ToLowerInvariant())) rows.Add((max, (ulong)((rows.Count == 0 ? 0 : rows.Max(r => (long)r.Value)) + 1)));
  foreach (var (full, _) in rows) usedEnumNames.Add((scope + full).ToLowerInvariant());
  enums.Add(new(enumNames[table], [.. rows.Select(r => (r.Value, Name(r.Full.LastIndexOf("::", StringComparison.Ordinal) is >= 0 and var at ? r.Full[(at + 2)..] : r.Full)))]));
 }
 // The longest common start of the value names, cut before its last underscore.
 static string Prefix(List<(string Full, ulong Value)> rows, string name)
 {
  if (rows.Count == 0) return name;
  var prefix = rows[0].Full; foreach (var (full, _) in rows.Skip(1)) { var same = 0; while (same < prefix.Length && same < full.Length && prefix[same] == full[same]) same++; prefix = prefix[..same]; }
  var underscore = prefix.LastIndexOf('_'); return underscore > 0 ? prefix[..underscore] : name;
 }

 // Uncompressed mappings file, version 4 (explicit enum values), without package versioning.
 internal byte[] Write()
 {
  using var body = new MemoryStream(4 << 20); using var writer = new BinaryWriter(body); writer.Write((uint)names.Count);
  foreach (var name in names) { writer.Write((ushort)name.Length); writer.Write(System.Text.Encoding.Latin1.GetBytes(name)); }
  writer.Write((uint)enums.Count);
  foreach (var row in enums) { writer.Write(row.Name); writer.Write((ushort)row.Values.Length); foreach (var (value, name) in row.Values) { writer.Write(value); writer.Write(name); } }
  writer.Write((uint)structs.Count);
  foreach (var row in structs)
  {
   writer.Write(row.Name); writer.Write(row.Super); writer.Write((ushort)row.IndexCount); writer.Write((ushort)row.Properties.Count);
   foreach (var property in row.Properties) { writer.Write((ushort)property.Index); writer.Write((byte)property.ArrayDim); writer.Write(property.Name); WriteType(writer, property.Types, 0); }
  }
  writer.Flush(); var file = new byte[16 + body.Length]; using var header = new BinaryWriter(new MemoryStream(file));
  header.Write((ushort)0x30C4); header.Write((byte)4); header.Write(0); header.Write((byte)0); header.Write((uint)body.Length); header.Write((uint)body.Length); header.Write(body.GetBuffer(), 0, (int)body.Length); return file;
 }
 static int WriteType(BinaryWriter writer, TypeNode[] types, int at)
 {
  var node = types[at++]; writer.Write(node.Type);
  switch (node.Type)
  {
   case FileEnum: at = WriteType(writer, types, at); writer.Write(node.Name); return at;
   case FileStruct: writer.Write(node.Name); return at;
   case FileArray or FileSet or FileOptional: return WriteType(writer, types, at);
   case FileMap: return WriteType(writer, types, WriteType(writer, types, at));
   default: return at;
  }
 }
}
