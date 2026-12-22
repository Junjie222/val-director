// Contains code under the MIT License, Copyright (c) 2026 Marcel K.; see LICENSE.txt in this folder.
namespace ValorantMappings;

enum Op : byte { Other, Call, Jump, Branch, Return, Trap, Push, Pop, Add, Subtract, Or, And, Xor, Lea, Move, VectorXor, VectorMove, VectorLowMove, ZeroUpper, ZeroAll }
enum OperandKind : byte { None, Register, Vector, Memory, Immediate, Unmodelled }

// Size is in bits. A memory operand without an index register and with a known base is the only kind the analysis can place.
struct Operand
{
 internal const int NoBase = -1, InstructionPointer = 16;
 internal OperandKind Kind; internal bool HighByte, Indexed; internal int Number, Size, Base; internal long Displacement; internal ulong Immediate;
}

// Just enough x64: exact lengths, the operands of the moves and simple arithmetic compilers use to set up call arguments and
// tables, and which registers everything else overwrites. It does not name, print or validate the remaining instructions.
sealed class X64Decoder
{
 readonly byte[] bytes = new byte[15]; int available, position; bool bad;
 int rex, vectorSize, opsize, prefix, vvvv, mod, reg, rm; bool vex, evex, address32; Operand memory;
 internal int Length { get; private set; }
 internal Op Op { get; private set; }
 internal Operand A, B, Stored;
 internal bool HasTarget, HasStored, Legacy, SameRegisters;
 internal ulong Target; internal uint RegisterWrites, VectorWrites;

 internal bool Decode(ReadOnlySpan<byte> code, ulong address)
 {
  available = Math.Min(code.Length, 15); if (available == 0) return false;
  code[..available].CopyTo(bytes); position = 0; bad = false; rex = 0; vex = evex = address32 = false; vectorSize = 128; vvvv = 0;
  Op = Op.Other; A = default; B = default; Stored = default; HasTarget = HasStored = SameRegisters = false; RegisterWrites = VectorWrites = 0; Target = 0;
  bool wide16 = false; int repeat = 0; int opcode;
  while (true)
  {
   opcode = Next(); if (bad) return false;
   if (opcode is 0x66) { wide16 = true; rex = 0; } else if (opcode is 0x67) { address32 = true; rex = 0; } else if (opcode is 0xF2 or 0xF3) { repeat = opcode; rex = 0; }
   else if (opcode is 0xF0 or 0x2E or 0x36 or 0x3E or 0x26 or 0x64 or 0x65) rex = 0; else if (opcode >> 4 == 4) rex = opcode; else break;
  }
  prefix = repeat == 0xF3 ? 2 : repeat == 0xF2 ? 3 : wide16 ? 1 : 0; opsize = (rex & 8) != 0 ? 64 : wide16 ? 16 : 32;
  var relative = 0;
  switch (opcode)
  {
   case 0xC5: { var b = Next(); vex = true; rex = (~b >> 5) & 4; vvvv = ~b >> 3 & 15; vectorSize = (b & 4) != 0 ? 256 : 128; prefix = VexPrefix(b); opsize = 32; TwoByte(Next(), ref relative); break; }
   case 0xC4: { var b = Next(); var c = Next(); vex = true; rex = (~b >> 5 & 7) | (c >> 7 << 3); vvvv = ~c >> 3 & 15; vectorSize = (c & 4) != 0 ? 256 : 128; prefix = VexPrefix(c); opsize = (c & 0x80) != 0 ? 64 : 32; Map(b & 31, ref relative); break; }
   case 0x62: Evex(); break;
   case 0x0F: { var second = Next(); if (second is 0x38) Map(2, ref relative); else if (second is 0x3A) Map(3, ref relative); else TwoByte(second, ref relative); break; }
   default: OneByte(opcode, ref relative); break;
  }
  if (bad) return false;
  Length = position; Legacy = !vex && !evex;
  if (relative != 0)
  {
   Target = address + (uint)position + (ulong)(relative == 1 ? (sbyte)bytes[position - 1] : BitConverter.ToInt32(bytes, position - 4)); HasTarget = true;
  }
  return true;
 }
 static int VexPrefix(int b) => (b & 3) switch { 1 => 1, 2 => 2, 3 => 3, _ => 0 };
 int Next() { if (position >= available) { bad = true; return 0; } return bytes[position++]; }
 void Skip(int count) { position += count; if (position > available) { bad = true; position = available; } }

 static Operand Register(int number, int size) => new() { Kind = OperandKind.Register, Number = number, Size = size };
 static Operand Vector(int number, int size) => new() { Kind = OperandKind.Vector, Number = number, Size = size };
 // Without a REX prefix the byte registers 4 to 7 are AH, CH, DH and BH.
 Operand Byte(int number) => rex == 0 && !vex && number is >= 4 and < 8 ? new() { Kind = OperandKind.Register, Number = number - 4, Size = 8, HighByte = true } : Register(number, 8);
 Operand General(int number, int size) => size == 8 ? Byte(number) : Register(number, size);
 Operand RegOf(int size) => General(reg, size);
 Operand RmOf(int size) { if (mod == 3) return General(rm, size); var m = memory; m.Size = size; return m; }
 Operand VectorRm(int size) { if (mod == 3) return Vector(rm, size); var m = memory; m.Size = size; return m; }
 Operand Immediate(int count)
 {
  if (position + count > available) { bad = true; return default; }
  long value = count switch { 1 => (sbyte)bytes[position], 2 => BitConverter.ToInt16(bytes, position), 4 => BitConverter.ToInt32(bytes, position), _ => BitConverter.ToInt64(bytes, position) };
  position += count; return new() { Kind = OperandKind.Immediate, Immediate = (ulong)value, Size = count * 8 };
 }
 int ImmediateSize => opsize == 16 ? 2 : 4;
 void Write(in Operand operand)
 {
  if (operand.Kind == OperandKind.Register) RegisterWrites |= 1u << operand.Number;
  else if (operand.Kind == OperandKind.Vector) VectorWrites |= 1u << operand.Number;
  else if (operand.Kind == OperandKind.Memory) { Stored = operand; HasStored = true; }
 }
 void WriteRegister(int number) => RegisterWrites |= 1u << number;
 void ModRm()
 {
  var b = Next(); mod = b >> 6; reg = (b >> 3 & 7) | (rex & 4) << 1; rm = b & 7;
  if (mod == 3) { rm |= (rex & 1) << 3; return; }
  memory = new() { Kind = OperandKind.Memory, Base = Operand.NoBase };
  var displacement = mod == 1 ? 1 : mod == 2 ? 4 : 0;
  if (rm == 4)
  {
   var sib = Next(); var index = (sib >> 3 & 7) | (rex & 2) << 2; memory.Indexed = index != 4;
   if ((sib & 7) == 5 && mod == 0) displacement = 4; else memory.Base = (sib & 7) | (rex & 1) << 3;
  }
  else if (rm == 5 && mod == 0) { memory.Base = Operand.InstructionPointer; displacement = 4; }
  else memory.Base = rm | (rex & 1) << 3;
  if (displacement == 1) memory.Displacement = (sbyte)Next(); else if (displacement == 4) memory.Displacement = (int)(uint)Immediate(4).Immediate;
 }
 void Two(Op op, Operand a, Operand b, bool write = true) { Op = op; A = a; B = b; if (write) Write(a); }

 void OneByte(int op, ref int relative)
 {
  if (op < 0x40)
  {
   var form = op & 7; var size = (form & 1) != 0 ? opsize : 8; if (form > 5) { bad = true; return; }
   Operand a, b;
   if (form < 4) { ModRm(); a = form < 2 ? RmOf(size) : RegOf(size); b = form < 2 ? RegOf(size) : RmOf(size); }
   else { a = Register(0, size); b = Immediate(form == 4 ? 1 : ImmediateSize); }
   Arithmetic(op >> 3, a, b); return;
  }
  switch (op)
  {
   case >= 0x50 and <= 0x57: Op = Op.Push; break;
   case >= 0x58 and <= 0x5F: Op = Op.Pop; WriteRegister((op & 7) | (rex & 1) << 3); break;
   case 0x63: ModRm(); Write(RegOf(opsize)); break;
   case 0x68: Op = Op.Push; Skip(ImmediateSize); break;
   case 0x6A: Op = Op.Push; Skip(1); break;
   case 0x69: ModRm(); Skip(ImmediateSize); Write(RegOf(opsize)); break;
   case 0x6B: ModRm(); Skip(1); Write(RegOf(opsize)); break;
   case >= 0x6C and <= 0x6F: WriteRegister(op < 0x6E ? 7 : 6); if (prefix >= 2) WriteRegister(1); break;
   case >= 0x70 and <= 0x7F: Op = Op.Branch; relative = 1; Skip(1); break;
   case 0x80 or 0x81 or 0x83: { ModRm(); var a = RmOf(op == 0x80 ? 8 : opsize); Arithmetic(reg & 7, a, Immediate(op == 0x81 ? ImmediateSize : 1)); break; }
   case 0x84 or 0x85: ModRm(); break;
   case 0x86 or 0x87: { ModRm(); var size = op == 0x86 ? 8 : opsize; Write(RmOf(size)); Write(RegOf(size)); break; }
   case 0x88 or 0x89: { ModRm(); var size = op == 0x88 ? 8 : opsize; Two(Op.Move, RmOf(size), RegOf(size)); break; }
   case 0x8A or 0x8B: { ModRm(); var size = op == 0x8A ? 8 : opsize; Two(Op.Move, RegOf(size), RmOf(size)); break; }
   case 0x8C: ModRm(); Two(Op.Move, RmOf(mod == 3 ? opsize : 16), new() { Kind = OperandKind.Unmodelled, Size = 16 }); break;
   case 0x8D: ModRm(); if (mod == 3) { bad = true; break; } Two(Op.Lea, RegOf(opsize), RmOf(opsize)); break;
   case 0x8E: ModRm(); break;
   case 0x8F: ModRm(); if ((reg & 7) != 0) { bad = true; break; } Op = Op.Pop; Write(RmOf(opsize == 32 ? 64 : opsize)); break;
   case 0x90: if ((rex & 1) != 0) { WriteRegister(0); WriteRegister(8); } break;
   case >= 0x91 and <= 0x97: WriteRegister(0); WriteRegister((op & 7) | (rex & 1) << 3); break;
   case 0x98 or 0x9F: WriteRegister(0); break;
   case 0x99: WriteRegister(2); break;
   case 0x9B or 0x9C or 0x9D or 0x9E: break;
   case 0xA0 or 0xA1: Skip(address32 ? 4 : 8); WriteRegister(0); break;
   case 0xA2 or 0xA3: Skip(address32 ? 4 : 8); break;
   case 0xA4 or 0xA5: StringStore(op == 0xA4 ? 8 : opsize); WriteRegister(6); WriteRegister(7); Repeat(); break;
   case 0xA6 or 0xA7: WriteRegister(6); WriteRegister(7); Repeat(); break;
   case 0xA8: Skip(1); break;
   case 0xA9: Skip(ImmediateSize); break;
   case 0xAA or 0xAB: StringStore(op == 0xAA ? 8 : opsize); WriteRegister(7); Repeat(); break;
   case 0xAC or 0xAD: WriteRegister(0); WriteRegister(6); Repeat(); break;
   case 0xAE or 0xAF: WriteRegister(7); Repeat(); break;
   case >= 0xB0 and <= 0xB7: { var a = Byte((op & 7) | (rex & 1) << 3); Two(Op.Move, a, Immediate(1)); break; }
   case >= 0xB8 and <= 0xBF: Two(Op.Move, Register((op & 7) | (rex & 1) << 3, opsize), Immediate(opsize / 8)); break;
   case 0xC0 or 0xC1: ModRm(); Skip(1); Write(RmOf(op == 0xC0 ? 8 : opsize)); break;
   case >= 0xD0 and <= 0xD3: ModRm(); Write(RmOf((op & 1) == 0 ? 8 : opsize)); break;
   case 0xC2 or 0xCA: Op = Op.Return; Skip(2); break;
   case 0xC3 or 0xCB: Op = Op.Return; break;
   case 0xC6 or 0xC7:
   {
    ModRm(); if ((reg & 7) != 0) { if ((reg & 7) != 7 || mod != 3) bad = true; else Skip(op == 0xC6 ? 1 : ImmediateSize); break; }
    var a = RmOf(op == 0xC6 ? 8 : opsize); Two(Op.Move, a, Immediate(op == 0xC6 ? 1 : ImmediateSize)); break;
   }
   case 0xC8: Skip(3); WriteRegister(5); break;
   case 0xC9: WriteRegister(5); break;
   case 0xCC: Op = Op.Trap; break;
   case 0xCD: Skip(1); break;
   case 0xCF: break;
   case 0xD7: WriteRegister(0); break;
   case >= 0xD8 and <= 0xDF: Float(op); break;
   case >= 0xE0 and <= 0xE2: Op = Op.Branch; relative = 1; Skip(1); WriteRegister(1); break;
   case 0xE3: Op = Op.Branch; relative = 1; Skip(1); break;
   case 0xE4 or 0xE5: Skip(1); WriteRegister(0); break;
   case 0xE6 or 0xE7: Skip(1); break;
   case 0xE8: Op = Op.Call; relative = 4; Skip(4); break;
   case 0xE9: Op = Op.Jump; relative = 4; Skip(4); break;
   case 0xEB: Op = Op.Jump; relative = 1; Skip(1); break;
   case 0xEC or 0xED: WriteRegister(0); break;
   case 0xEE or 0xEF or 0xF1 or 0xF4 or 0xF5: break;
   case >= 0xF8 and <= 0xFD: break;
   case 0xF6 or 0xF7:
   {
    ModRm(); var size = op == 0xF6 ? 8 : opsize; var kind = reg & 7;
    if (kind < 2) Skip(op == 0xF6 ? 1 : ImmediateSize); else if (kind < 4) Write(RmOf(size)); else { WriteRegister(0); if (op == 0xF7) WriteRegister(2); }
    break;
   }
   case 0xFE: ModRm(); if ((reg & 7) > 1) bad = true; else Write(RmOf(8)); break;
   case 0xFF:
   {
    ModRm(); var kind = reg & 7;
    if (kind < 2) Write(RmOf(opsize)); else if (kind < 4) Op = Op.Call; else if (kind < 6) Op = Op.Jump; else if (kind == 6) Op = Op.Push; else bad = true;
    break;
   }
   default: bad = true; break;
  }
 }
 void Repeat() { if (prefix >= 2) WriteRegister(1); }
 void StringStore(int size) { Stored = new() { Kind = OperandKind.Memory, Base = 7, Size = size }; HasStored = true; }
 void Arithmetic(int kind, Operand a, Operand b) => Two(kind switch { 0 => Op.Add, 1 => Op.Or, 4 => Op.And, 5 => Op.Subtract, 6 => Op.Xor, _ => Op.Other }, a, b, kind != 7);
 void Float(int op)
 {
  ModRm(); var kind = reg & 7;
  if (mod == 3) { if (op == 0xDF && kind == 4 && (rm & 7) == 0) WriteRegister(0); return; }
  var size = (op, kind) switch { (0xD9, 2 or 3) => 32, (0xD9, 6) => 224, (0xD9, 7) => 16, (0xDB, 1 or 2 or 3) => 32, (0xDB, 7) => 80, (0xDD, 1 or 2 or 3) => 64, (0xDD, 6) => 864, (0xDD, 7) => 16, (0xDF, 1 or 2 or 3) => 16, (0xDF, 6) => 80, (0xDF, 7) => 64, _ => 0 };
  if (size != 0) Write(RmOf(size));
 }

 void TwoByte(int op, ref int relative)
 {
  switch (op)
  {
   case 0x05: WriteRegister(1); WriteRegister(11); return;
   case 0x06 or 0x07 or 0x08 or 0x09 or 0x0E or 0x30 or 0x34 or 0x35 or 0xAA: return;
   case 0x0B: Op = Op.Trap; return;
   case 0x31 or 0x32 or 0x33: WriteRegister(0); WriteRegister(2); return;
   case 0x37: WriteRegister(0); WriteRegister(3); WriteRegister(1); return;
   case 0x77: if (vex) { Op = vectorSize == 256 ? Op.ZeroAll : Op.ZeroUpper; } return;
   case 0xA2: WriteRegister(0); WriteRegister(1); WriteRegister(2); WriteRegister(3); return;
   case 0xA0 or 0xA8: Op = Op.Push; return;
   case 0xA1 or 0xA9: Op = Op.Pop; return;
   case >= 0x80 and <= 0x8F when !vex: Op = Op.Branch; relative = 4; Skip(4); return;
   case >= 0xC8 and <= 0xCF: WriteRegister((op & 7) | (rex & 1) << 3); return;
   case 0x04 or 0x0A or 0x0C or 0x24 or 0x25 or 0x26 or 0x27 or 0x36 or 0x39 or (>= 0x3A and <= 0x3F): bad = true; return;
  }
  ModRm();
  var scalar = prefix == 2 ? 32 : 64; var mmx = !vex && prefix == 0;
  switch (op)
  {
   case 0x00: if ((reg & 7) < 2) Write(RmOf(mod == 3 ? opsize : 16)); break;
   case 0x01:
    if (mod != 3) { if ((reg & 7) is 0 or 1) Write(RmOf(80)); else if ((reg & 7) == 4) Write(RmOf(16)); }
    else { if ((reg & 7) == 4) Write(RmOf(opsize)); if ((reg & 7) == 2 && (rm & 7) == 0) { WriteRegister(0); WriteRegister(2); } if ((reg & 7) == 7 && (rm & 7) == 1) { WriteRegister(0); WriteRegister(1); WriteRegister(2); } }
    break;
   case 0x02 or 0x03: Write(RegOf(opsize)); break;
   case 0x0D or (>= 0x18 and <= 0x1F): if (op == 0x1E && prefix == 2 && mod == 3 && (reg & 7) == 1) Write(RmOf(opsize)); break;
   case 0x0F: Skip(1); break;
   case 0x10 or 0x11 or 0x28 or 0x29 or 0x6F or 0x7F: Moves(op, scalar); break;
   case 0x12 or 0x14 or 0x15 or 0x16: Write(Vector(reg, 128)); break;
   case 0x13 or 0x17: Write(VectorRm(64)); break;
   case 0x20 or 0x21: mod = 3; Write(Register(rm, 64)); break;
   case 0x22 or 0x23: break;
   case 0x2A: Write(Vector(reg, 128)); break;
   case 0x2B or 0xE7: Write(VectorRm(op == 0xE7 && mmx ? 64 : vectorSize)); break;
   case 0x2C or 0x2D: if (prefix >= 2) Write(RegOf(opsize)); break;
   case 0x2E or 0x2F: break;
   case >= 0x40 and <= 0x4F: if (vex) break; Write(RegOf(opsize)); break;
   case 0x50 or 0xD7: Write(RegOf(32)); break;
   case 0x57 when prefix < 2: case 0xEF when !mmx:
    Two(Op.VectorXor, Vector(reg, vectorSize), VectorRm(vectorSize)); SameRegisters = mod == 3 && reg == rm && (!vex || vvvv == reg); break;
   case >= 0x51 and <= 0x5F: Write(Vector(reg, vectorSize)); break;
   case 0x6E: if (mmx) break; Two(Op.VectorLowMove, Vector(reg, 128), RmOf(opsize == 64 ? 64 : 32)); break;
   case 0x7E:
    if (prefix == 2) { if (mod == 3) Write(Vector(reg, 128)); else Two(Op.VectorLowMove, Vector(reg, 128), VectorRm(64)); }
    else if (mmx) Write(RmOf(opsize == 64 ? 64 : 32)); else Two(Op.VectorLowMove, RmOf(opsize == 64 ? 64 : 32), Vector(reg, 128));
    break;
   case 0xD6: if (mod == 3) Write(Vector(rm, 128)); else Two(Op.VectorLowMove, VectorRm(64), Vector(reg, 128)); break;
   case 0x70 or 0xC2 or 0xC6: Skip(1); if (!(mmx && op == 0x70)) Write(Vector(reg, vectorSize)); break;
   case 0x71 or 0x72 or 0x73: Skip(1); if (!mmx) Write(Vector(vex ? vvvv : rm, vectorSize)); break;
   case 0x78 or 0x79: break;
   case 0x90: if (!vex) Write(RmOf(8)); break;
   case 0x91: Write(RmOf(vex ? 64 : 8)); break;
   case 0x92: if (!vex) Write(RmOf(8)); break;
   case 0x93: Write(vex ? RegOf(32) : RmOf(8)); break;
   case 0x98 or 0x99 when vex: break;
   case >= 0x94 and <= 0x9F: Write(RmOf(8)); break;
   case 0xA3: break;
   case 0xA4 or 0xAC: Skip(1); Write(RmOf(opsize)); break;
   case 0xA5 or 0xAB or 0xAD or 0xB3 or 0xBB: Write(RmOf(opsize)); break;
   case 0xAE:
    if (mod == 3) { if (prefix == 2 && (reg & 7) < 2) Write(RmOf(opsize)); }
    else if ((reg & 7) is 0 or 4 or 6) Write(RmOf(4096)); else if ((reg & 7) == 3) Write(RmOf(32));
    break;
   case 0xAF or 0xB2 or 0xB4 or 0xB5 or 0xB6 or 0xB7 or 0xBC or 0xBD or 0xBE or 0xBF: Write(RegOf(opsize)); break;
   case 0xB0 or 0xB1: Write(RmOf(op == 0xB0 ? 8 : opsize)); WriteRegister(0); break;
   case 0xB8: if (prefix != 2) bad = true; else Write(RegOf(opsize)); break;
   case 0xB9 or 0xFF: break;
   case 0xBA: Skip(1); if ((reg & 7) < 4) bad = true; else if ((reg & 7) > 4) Write(RmOf(opsize)); break;
   case 0xC0 or 0xC1: { var size = op == 0xC0 ? 8 : opsize; Write(RmOf(size)); Write(RegOf(size)); break; }
   case 0xC3: Write(RmOf(opsize)); break;
   case 0xC4: Skip(1); if (!mmx) Write(Vector(reg, 128)); break;
   case 0xC5: Skip(1); Write(RegOf(32)); break;
   case 0xC7:
    if (mod == 3) { if ((reg & 7) >= 6) Write(RmOf(opsize)); }
    else if ((reg & 7) == 1) { Write(RmOf(opsize == 64 ? 128 : 64)); WriteRegister(0); WriteRegister(2); } else if ((reg & 7) is 4 or 5) Write(RmOf(4096)); else if ((reg & 7) == 7) Write(RmOf(64));
    break;
   case 0xF7: Stored = new() { Kind = OperandKind.Memory, Base = 7, Size = mmx ? 64 : 128 }; HasStored = true; break;
   case (>= 0x60 and <= 0x76) or (>= 0x7C and <= 0x7D) or >= 0xD0: if (!mmx) Write(Vector(reg, vectorSize)); break;
   default: bad = true; break;
  }
 }
 // Whole registers move with no prefix or 66 (F3 for the unaligned integer form); F3 and F2 move the low 32 or 64 bits.
 void Moves(int op, int scalar)
 {
  var store = op is 0x11 or 0x29 or 0x7F; var integer = op is 0x6F or 0x7F;
  if (integer && prefix is 0 or 3) { if (prefix == 0 && store && mod != 3) Write(RmOf(64)); return; }
  if (integer || prefix < 2)
  {
   if (store) Two(Op.VectorMove, VectorRm(vectorSize), Vector(reg, vectorSize)); else Two(Op.VectorMove, Vector(reg, vectorSize), VectorRm(vectorSize));
   return;
  }
  if (mod == 3) { Write(Vector(store ? rm : reg, 128)); return; }
  if (store) Two(Op.VectorLowMove, VectorRm(scalar), Vector(reg, 128)); else Two(Op.VectorLowMove, Vector(reg, 128), VectorRm(scalar));
 }
 void Map(int map, ref int relative)
 {
  if (map == 1) { TwoByte(Next(), ref relative); return; }
  if (map is not (2 or 3)) { bad = true; return; }
  var op = Next(); ModRm(); var mmx = !vex && prefix == 0;
  if (map == 3)
  {
   Skip(1);
   if (op is 0x14 or 0x15 or 0x16 or 0x17) Write(RmOf(mod == 3 ? 64 : op == 0x14 ? 8 : op == 0x15 ? 16 : opsize == 64 ? 64 : 32));
   else if (op is 0x60 or 0x62) Write(Vector(0, 128)); else if (op is 0x61 or 0x63) WriteRegister(1);
   else if (vex && op is 0x19 or 0x39) Write(VectorRm(128)); else if (vex && op == 0x1D) Write(VectorRm(vectorSize / 2));
   else if (vex && op == 0xF0) Write(RegOf(opsize)); else if (!mmx) Write(Vector(reg, vectorSize));
   return;
  }
  if (op is 0xF0 or 0xF1 && !vex) { if (prefix == 3) Write(RegOf(opsize)); else if (op == 0xF0) Write(RegOf(opsize)); else Write(RmOf(opsize)); return; }
  if (vex && op is 0xF2 or 0xF5 or 0xF6 or 0xF7) { Write(RegOf(opsize)); if (op == 0xF6) WriteRegister(vvvv); return; }
  if (vex && op == 0xF3) { WriteRegister(vvvv); return; }
  if (op == 0xF6 && !vex) { Write(RegOf(opsize)); return; }
  if (op == 0xF9) { Write(RmOf(opsize)); return; }
  if (op is 0x17 or 0x80 or 0x81 or 0x82 or 0xF8 || vex && op is 0x0E or 0x0F) return;
  if (vex && op is 0x2E or 0x2F or 0x8E) { Write(VectorRm(vectorSize)); return; }
  if (vex && op is >= 0x90 and <= 0x93) Write(Vector(vvvv, vectorSize));
  if (!mmx || op >= 0xC8) Write(Vector(reg, vectorSize));
 }
 // Only lengths and overwritten registers: a masked move is never treated as a known value.
 void Evex()
 {
  var a = Next(); var b = Next(); var c = Next(); evex = true; rex = (~a >> 5 & 7) | (b >> 7 << 3); prefix = VexPrefix(b); opsize = (b & 0x80) != 0 ? 64 : 32; vectorSize = (c >> 5 & 3) switch { 0 => 128, 1 => 256, _ => 512 };
  var map = a & 7; var op = Next(); ModRm(); var high = (~a & 0x10) != 0 ? 16 : 0; var destination = (reg & 15) | high; var source = mod == 3 ? (rm & 15) | ((rex & 2) << 3) : 0;
  Operand Target() => mod == 3 ? Vector(source, vectorSize) : RmOf(vectorSize);
  if (map == 3) { Skip(1); if (op is >= 0x14 and <= 0x17) Write(RmOf(64)); else if (op is 0x19 or 0x1B or 0x39 or 0x3B or 0x1D) Write(Target()); else Write(Vector(destination, vectorSize)); return; }
  if (map == 1)
  {
   if (op is 0x70 or 0x71 or 0x72 or 0x73 or 0xC2 or 0xC4 or 0xC5 or 0xC6) Skip(1);
   if (op is 0x2C or 0x2D or 0x78 or 0x79 or 0xC5 && prefix != 0) Write(RegOf(opsize));
   if (op is 0x11 or 0x13 or 0x17 or 0x29 or 0x2B or 0x7F or 0xD6 or 0xE7) { Write(Target()); return; }
   if (op == 0x7E && prefix == 1) { Write(RmOf(opsize)); return; }
   if (op is 0x71 or 0x72 or 0x73) VectorWrites = uint.MaxValue; else Write(Vector(destination, vectorSize));
   return;
  }
  if (map is not (2 or 5 or 6)) { bad = true; return; }
  if (map == 2 && prefix == 2 && op is >= 0x10 and <= 0x35) Write(Target());
  Write(Vector(destination, vectorSize));
 }
}
