// Contains code under the MIT License, Copyright (c) 2026 Marcel K.; see LICENSE.txt in this folder.
using System.Runtime.CompilerServices;

namespace ValorantMappings;

// Arguments of one call as far as they are constants; index 4 and up are the stack arguments.
sealed record CallSite(ulong Target, uint Known, ulong[] Values)
{
 internal ulong? Constant(int index) => (Known >> index & 1) != 0 ? Values[index] : null;
 internal ulong ConstantOrZero(int index) => Constant(index) ?? 0;
}
readonly record struct StaticStore(ulong Address, ulong Value, int Size);
sealed record FunctionAnalysis(CallSite[] Calls, ulong[] CodeReferences, StaticStore[] Stores);

// Follows one function's instructions and remembers which registers and stack slots hold constants. Nothing is executed.
sealed class CodeAnalysis(PeImage image)
{
 enum Kind : byte { Unknown, Constant, Stack }
 readonly record struct Value(Kind Kind, ulong Number);
 const int MaxInstructions = 0x40000, MaxArguments = 16, StackPointer = 4, StackBelow = 0x4000, StackAbove = 0x200, Lanes = 8, LowLanes = 2;
 static readonly int[] argumentRegisters = [1, 2, 8, 9], volatileRegisters = [0, 1, 2, 8, 9, 10, 11];
 readonly X64Decoder decoder = new(); readonly Dictionary<ulong, FunctionAnalysis> known = [];
 readonly List<(ulong Begin, ulong End)> covered = []; readonly Stack<ulong> pending = new();
 readonly Value[] registers = new Value[16], stack = new Value[(StackBelow + StackAbove) / 8], vectors = new Value[32 * Lanes]; long stackPointer;

 bool Decode(ulong address) { var bytes = image.CodeBytes(address, 15); return !bytes.IsEmpty && decoder.Decode(bytes, address); }
 bool Target(out ulong target) { target = decoder.Target; return decoder.HasTarget && image.IsCode(target); }

 // Follows the control flow from the entry, so a function split into fragments or with code after a return is read whole.
 void Traverse(ulong function)
 {
  covered.Clear(); pending.Clear(); pending.Push(function); var budget = MaxInstructions;
  while (pending.Count > 0 && budget > 0)
  {
   var address = pending.Pop(); int low = 0, high = covered.Count;
   while (low < high) { var middle = (low + high) / 2; if (covered[middle].Begin <= address) low = middle + 1; else high = middle; }
   if (low > 0 && covered[low - 1].End > address) continue;
   var limit = low == covered.Count ? ulong.MaxValue : covered[low].Begin; var begin = address;
   while (address < limit && budget > 0 && Decode(address))
   {
    budget--; address += (uint)decoder.Length;
    if (decoder.Op is Op.Return or Op.Trap) break;
    var direct = Target(out var target);
    if (decoder.Op == Op.Jump) { if (direct && (target == function || !image.IsFunctionStart(target))) pending.Push(target); break; }
    if (decoder.Op == Op.Branch && direct) pending.Push(target);
   }
   if (address > begin) covered.Insert(low, (begin, address));
  }
 }

 internal FunctionAnalysis Analyze(ulong function)
 {
  if (known.TryGetValue(function, out var done)) return done;
  Traverse(function); var calls = new List<CallSite>(); var references = new List<ulong>(); var stores = new List<StaticStore>(); ulong previousEnd = 0;
  foreach (var (begin, end) in covered)
  {
   if (begin != previousEnd) { Array.Clear(registers); Array.Clear(stack); Array.Clear(vectors); stackPointer = 0; }
   previousEnd = end;
   for (var address = begin; address < end && Decode(address); address += (uint)decoder.Length) Step(address, calls, references, stores);
  }
  return known[function] = new([.. calls], [.. references], [.. stores]);
 }

 void Step(ulong address, List<CallSite> calls, List<ulong> references, List<StaticStore> stores)
 {
  var d = decoder; ref var a = ref d.A; ref var b = ref d.B;
  switch (d.Op)
  {
   case Op.Call or Op.Jump:
    if (Target(out var target) && (d.Op == Op.Call || image.IsFunctionStart(target))) { calls.Add(Site(target)); references.Add(target); }
    if (d.Op == Op.Call) ForgetVolatile();
    return;
   case Op.Push: stackPointer -= 8; return;
   case Op.Pop: stackPointer += 8; Forget(); return;
   case Op.Subtract or Op.Add or Op.Or when a.Kind == OperandKind.Register && b.Kind == OperandKind.Immediate:
   {
    if (a.Number == StackPointer && d.Op != Op.Or) { stackPointer += d.Op == Op.Subtract ? -(long)b.Immediate : (long)b.Immediate; return; }
    var value = Source(a); if (value.Kind != Kind.Constant) break;
    WriteRegister(a, new(Kind.Constant, d.Op == Op.Or ? value.Number | b.Immediate : d.Op == Op.Add ? value.Number + b.Immediate : value.Number - b.Immediate)); return;
   }
   case Op.Lea:
    if (b.Base == Operand.InstructionPointer) { var place = address + (uint)d.Length + (ulong)b.Displacement; if (image.IsCode(place) && !image.IsData(place)) references.Add(place); }
    WriteRegister(a, AddressOf(b, address)); return;
   case Op.Move:
   {
    var value = Source(b); if (a.Kind == OperandKind.Register) { WriteRegister(a, value); return; }
    WriteMemory(a, value); Constant(a, address, value, stores); return;
   }
   case Op.Xor when a.Kind == OperandKind.Register && b.Kind == OperandKind.Register && a.Number == b.Number && a.HighByte == b.HighByte: WriteRegister(a, new(Kind.Constant, 0)); return;
   case Op.VectorXor when d.SameRegisters: { Span<Value> zero = stackalloc Value[Lanes]; zero.Fill(new(Kind.Constant, 0)); WriteVector(a.Number, a.Size, a.Size, zero); return; }
   case Op.ZeroUpper or Op.ZeroAll: for (var vector = 0; vector < 32; vector++) vectors.AsSpan(vector * Lanes + (d.Op == Op.ZeroAll ? 0 : LowLanes), d.Op == Op.ZeroAll ? Lanes : Lanes - LowLanes).Fill(new(Kind.Constant, 0)); return;
   // The compiler clears a stack argument with `and qword ptr [rsp+N], 0`.
   case Op.And when a.Kind == OperandKind.Memory && b.Kind == OperandKind.Immediate && b.Immediate == 0: WriteMemory(a, new(Kind.Constant, 0)); return;
   case Op.VectorMove or Op.VectorLowMove: MoveVector(a, b, address, stores); return;
  }
  Forget();
 }

 CallSite Site(ulong target)
 {
  Span<Value> arguments = stackalloc Value[MaxArguments]; uint mask = 0; var last = 0;
  for (var i = 0; i < MaxArguments; i++) { arguments[i] = i < 4 ? registers[argumentRegisters[i]] : Load(stackPointer + 0x20 + 8 * (i - 4)); if (arguments[i].Kind == Kind.Constant) { mask |= 1u << i; last = i + 1; } }
  var values = new ulong[last]; for (var i = 0; i < last; i++) values[i] = arguments[i].Kind == Kind.Constant ? arguments[i].Number : 0;
  return new(target, mask, values);
 }
 void ForgetVolatile()
 {
  foreach (var register in volatileRegisters) registers[register] = default;
  // Calls keep the low halves of vector registers 6 to 15.
  for (var vector = 0; vector < 32; vector++) { var keep = vector is >= 6 and < 16 ? LowLanes : 0; vectors.AsSpan(vector * Lanes + keep, Lanes - keep).Clear(); }
 }
 void Forget()
 {
  if (decoder.HasStored) WriteMemory(decoder.Stored, default);
  for (var i = 0; i < 16; i++) if ((decoder.RegisterWrites >> i & 1) != 0) SetRegister(i, default);
  if (decoder.VectorWrites != 0) for (var i = 0; i < 32; i++) if ((decoder.VectorWrites >> i & 1) != 0) vectors.AsSpan(i * Lanes, Lanes).Clear();
 }
 Value GetRegister(int number) => number == StackPointer ? new(Kind.Stack, (ulong)stackPointer) : registers[number];
 void SetRegister(int number, Value value) { if (number != StackPointer) registers[number] = value; }
 static ulong Mask(int bits) => bits >= 64 ? ulong.MaxValue : (1UL << bits) - 1;
 static bool Slot(long offset, out int slot) { slot = (int)((offset + StackBelow) / 8); return offset % 8 == 0 && offset is >= -StackBelow and < StackAbove; }
 Value Load(long offset) => Slot(offset, out var slot) ? stack[slot] : default;
 void Save(long offset, int bytes, Value value)
 {
  var aligned = offset % 8 == 0 && bytes is 8 or 4;
  for (var at = offset & ~7L; at < offset + bytes; at += 8) if (Slot(at, out var slot)) stack[slot] = aligned && at == offset ? value : default;
 }
 bool StackOffset(in Operand memory, out long offset)
 {
  offset = 0; if (memory.Indexed || memory.Base is Operand.NoBase or Operand.InstructionPointer) return false;
  var value = GetRegister(memory.Base); if (value.Kind != Kind.Stack) return false;
  offset = (long)value.Number + memory.Displacement; return true;
 }
 Value AddressOf(in Operand memory, ulong address)
 {
  if (memory.Indexed) return default;
  if (memory.Base == Operand.InstructionPointer) return new(Kind.Constant, address + (uint)decoder.Length + (ulong)memory.Displacement);
  if (memory.Base == Operand.NoBase) return new(Kind.Constant, (ulong)memory.Displacement);
  var value = GetRegister(memory.Base); return value.Kind == Kind.Unknown ? default : new(value.Kind, value.Number + (ulong)memory.Displacement);
 }
 Value Source(in Operand source)
 {
  if (source.Kind == OperandKind.Immediate) return new(Kind.Constant, source.Immediate);
  if (source.Kind == OperandKind.Memory) return source.Size == 64 && StackOffset(source, out var offset) ? Load(offset) : default;
  if (source.Kind != OperandKind.Register || source.HighByte) return default;
  var value = GetRegister(source.Number);
  if (value.Kind == Kind.Stack && source.Size != 64) return default;
  return value.Kind == Kind.Constant ? new(Kind.Constant, value.Number & Mask(source.Size)) : value;
 }
 // A write to an 8-bit or 16-bit register keeps the upper bits; a 32-bit write zero-extends.
 void WriteRegister(in Operand target, Value value)
 {
  if (target.Size < 32 || value.Kind == Kind.Stack && target.Size != 64) { SetRegister(target.Number, default); return; }
  SetRegister(target.Number, value.Kind == Kind.Constant ? new(Kind.Constant, value.Number & Mask(target.Size)) : value);
 }
 void WriteMemory(in Operand target, Value value)
 {
  if (!StackOffset(target, out var offset)) return;
  Save(offset, target.Size / 8, value.Kind == Kind.Constant ? new(Kind.Constant, value.Number & Mask(target.Size)) : value);
 }
 void Constant(in Operand target, ulong address, Value value, List<StaticStore> stores)
 {
  if (value.Kind != Kind.Constant || target.Kind != OperandKind.Memory || target.Size > 64) return;
  var place = AddressOf(target, address); if (place.Kind == Kind.Constant && image.IsWritableData(place.Number)) stores.Add(new(place.Number, value.Number & Mask(target.Size), target.Size / 8));
 }
 static Value MaskLane(Value lane, int bits) => bits >= 64 ? lane : lane.Kind == Kind.Constant ? new(Kind.Constant, lane.Number & Mask(bits)) : default;
 static int LanesIn(int bits) => (bits + 63) / 64;
 [SkipLocalsInit]
 void MoveVector(in Operand a, in Operand b, ulong address, List<StaticStore> stores)
 {
  Span<Value> lanes = stackalloc Value[Lanes]; lanes.Clear();
  if (b.Kind == OperandKind.Vector) vectors.AsSpan(b.Number * Lanes, Lanes).CopyTo(lanes);
  else if (b.Kind == OperandKind.Register) lanes[0] = Source(b);
  else if (StackOffset(b, out var offset)) for (var i = 0; i < LanesIn(b.Size); i++) lanes[i] = MaskLane(Load(offset + 8 * i), b.Size - 64 * i);
  else
  {
   var from = AddressOf(b, address); var count = b.Size / 8; Span<byte> raw = stackalloc byte[64]; raw.Clear();
   if (from.Kind == Kind.Constant && image.IsReadOnlyData(from.Number) && image.IsReadOnlyData(from.Number + (uint)count - 1))
   { image.Read(from.Number, raw[..count]); for (var i = 0; i < LanesIn(b.Size); i++) lanes[i] = new(Kind.Constant, BitConverter.ToUInt64(raw[(8 * i)..])); }
  }
  if (a.Kind == OperandKind.Vector) { WriteVector(a.Number, a.Size, b.Kind == OperandKind.Vector ? a.Size : b.Size, lanes); return; }
  if (a.Kind == OperandKind.Register) { WriteRegister(a, lanes[0]); return; }
  for (var i = 0; i < LanesIn(a.Size); i++)
  {
   var part = a; part.Size = Math.Min(64, a.Size - 64 * i); part.Displacement += 8 * i; var lane = MaskLane(lanes[i], part.Size);
   WriteMemory(part, lane); Constant(part, address, lane, stores);
  }
 }
 // The newer encodings clear a vector register above what they write; the older ones keep everything above 128 bits.
 void WriteVector(int number, int targetBits, int sourceBits, ReadOnlySpan<Value> lanes)
 {
  var written = LanesIn(sourceBits); var cleared = decoder.Legacy ? Math.Max(LanesIn(targetBits), LowLanes) : Lanes; var target = vectors.AsSpan(number * Lanes, Lanes);
  for (var i = 0; i < Lanes; i++) if (i < written) target[i] = MaskLane(lanes[i], sourceBits - 64 * i); else if (i < cleared) target[i] = new(Kind.Constant, 0);
 }

 // A thunk only sets registers to constants before it jumps on.
 internal ulong FollowThunks(ulong function)
 {
  for (var thunk = 0; thunk < 4; thunk++)
  {
   var address = function; var setup = 0; bool decoded;
   while ((decoded = Decode(address)) && decoder.Op != Op.Jump && setup < 2 && SetsConstant()) { address += (uint)decoder.Length; setup++; }
   if (!decoded || decoder.Op != Op.Jump || !Target(out var target)) return function;
   function = target;
  }
  return function;
 }
 bool SetsConstant() => decoder.A.Kind == OperandKind.Register && (decoder.Op == Op.Move && decoder.B.Kind == OperandKind.Immediate || decoder.Op == Op.Xor && decoder.B.Kind == OperandKind.Register && decoder.A.Number == decoder.B.Number);
}
