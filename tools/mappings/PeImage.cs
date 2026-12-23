// Contains code under the MIT License, Copyright (c) 2026 Marcel K.; see LICENSE.txt in this folder.
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text;

namespace ValorantMappings;

// Anything the tables do not explain stops the run with this error; a partly understood file never becomes a mappings file.
sealed class UnknownLayoutException(string message) : Exception(message);

sealed record PeSection(string Name, ulong Address, uint VirtualSize, uint FileOffset, uint FileSize)
{
 internal bool Contains(ulong at) => at >= Address && at < Address + VirtualSize;
}

// A Win64 executable read as a plain file. It is never loaded as a module, never started, and no process is opened.
// Writes made by static initializers are kept in a small overlay, so the file itself is only ever read.
sealed unsafe class PeImage : IDisposable
{
 const uint OverlayPage = 4096;
 readonly MemoryMappedFile map; readonly MemoryMappedViewAccessor view; readonly byte* file; readonly long length;
 readonly Dictionary<ulong, byte[]> overlay = [];
 readonly List<PeSection> sections = [];
 readonly ulong imageBase, functionTable, relocations; readonly uint functionCount, relocationBytes;
 internal ulong EntryPoint { get; }
 internal PeSection Code { get; }
 internal PeSection ReadOnlyData { get; }
 internal PeSection Data { get; }

 internal PeImage(string path)
 {
  length = new FileInfo(path).Length;
  if (length is < 4096 or > 1L << 30) throw new UnknownLayoutException("The file is too small or too large to be the game executable.");
  map = MemoryMappedFile.CreateFromFile(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read), null, 0, MemoryMappedFileAccess.Read, HandleInheritability.None, false);
  view = map.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
  byte* start = null; view.SafeMemoryMappedViewHandle.AcquirePointer(ref start); file = start + view.PointerOffset;
  try
  {
   var pe = FileValue<uint>(0x3C);
   if (FileValue<ushort>(0) != 0x5A4D || FileValue<uint>(pe) != 0x4550 || FileValue<ushort>(pe + 4) != 0x8664 || FileValue<ushort>(pe + 24) != 0x20B) throw new UnknownLayoutException("The file is not a 64-bit Windows executable.");
   var count = FileValue<ushort>(pe + 6); var optional = FileValue<ushort>(pe + 20);
   imageBase = FileValue<ulong>(pe + 24 + 24); EntryPoint = imageBase + FileValue<uint>(pe + 24 + 16);
   functionTable = imageBase + FileValue<uint>(pe + 24 + 112 + 8 * 3); functionCount = FileValue<uint>(pe + 24 + 112 + 8 * 3 + 4) / 12;
   relocations = imageBase + FileValue<uint>(pe + 24 + 112 + 8 * 5); relocationBytes = FileValue<uint>(pe + 24 + 112 + 8 * 5 + 4);
   for (var i = 0; i < count; i++)
   {
    long at = pe + 24 + optional + 40L * i; var raw = FileBytes(at, 8); var end = raw.IndexOf((byte)0);
    sections.Add(new(Encoding.ASCII.GetString(end < 0 ? raw : raw[..end]), imageBase + FileValue<uint>(at + 12), FileValue<uint>(at + 8), FileValue<uint>(at + 20), FileValue<uint>(at + 16)));
   }
   PeSection Named(string name) => sections.LastOrDefault(s => s.Name == name && s.VirtualSize != 0) ?? throw new UnknownLayoutException($"The executable has no {name} section.");
   Code = Named(".text"); ReadOnlyData = Named(".rdata"); Data = Named(".data");
   if (functionCount == 0) throw new UnknownLayoutException("The executable has no function table.");
  }
  catch { Dispose(); throw; }
 }

 internal bool IsCode(ulong at) => Code.Contains(at);
 internal bool IsData(ulong at) => ReadOnlyData.Contains(at) || Data.Contains(at);
 internal bool IsReadOnlyData(ulong at) => ReadOnlyData.Contains(at);
 internal bool IsWritableData(ulong at) => Data.Contains(at);

 ReadOnlySpan<byte> FileBytes(long offset, int count) => offset >= 0 && count >= 0 && offset + count <= length ? new(file + offset, count) : throw new UnknownLayoutException($"The executable has no data at file offset 0x{offset:x}.");
 T FileValue<T>(long offset) where T : unmanaged => MemoryMarshal.Read<T>(FileBytes(offset, sizeof(T)));

 // Code is never overlaid, so the decoder can look at the mapped bytes directly.
 internal ReadOnlySpan<byte> CodeBytes(ulong address, int max)
 {
  if (!Code.Contains(address)) return default;
  var within = address - Code.Address; var available = (long)Math.Min(Code.VirtualSize, Code.FileSize) - (long)within;
  return available <= 0 ? default : FileBytes(Code.FileOffset + (long)within, (int)Math.Min(max, available));
 }
 internal void Read(ulong address, Span<byte> target)
 {
  ReadSections(address, target);
  if (overlay.Count == 0) return;
  for (var page = address / OverlayPage; page * OverlayPage < address + (uint)target.Length; page++)
  {
   if (!overlay.TryGetValue(page, out var bytes)) continue;
   var begin = Math.Max(address, page * OverlayPage); var end = Math.Min(address + (uint)target.Length, (page + 1) * OverlayPage);
   bytes.AsSpan((int)(begin - page * OverlayPage), (int)(end - begin)).CopyTo(target[(int)(begin - address)..]);
  }
 }
 void ReadSections(ulong address, Span<byte> target)
 {
  while (!target.IsEmpty)
  {
   var section = sections.Find(s => s.Contains(address)) ?? throw new UnknownLayoutException($"The address 0x{address:x} is outside the executable.");
   var within = address - section.Address; var count = (int)Math.Min((ulong)target.Length, section.VirtualSize - within);
   // The part of a section past its file data is zero when the image loads.
   if (within < section.FileSize) { count = (int)Math.Min((ulong)count, section.FileSize - within); FileBytes(section.FileOffset + (long)within, count).CopyTo(target); }
   else target[..count].Clear();
   target = target[count..]; address += (uint)count;
  }
 }
 internal T Read<T>(ulong address) where T : unmanaged { Span<byte> bytes = stackalloc byte[sizeof(T)]; Read(address, bytes); return MemoryMarshal.Read<T>(bytes); }
 internal ulong Pointer(ulong address) => Read<ulong>(address);
 internal void Write(ulong address, ulong value, int size)
 {
  Span<byte> bytes = stackalloc byte[8]; MemoryMarshal.Write(bytes, in value);
  for (var i = 0; i < size; i++, address++)
  {
   if (!Data.Contains(address)) throw new UnknownLayoutException($"A static initializer writes outside the writable data at 0x{address:x}.");
   var page = address / OverlayPage;
   if (!overlay.TryGetValue(page, out var copy))
   {
    copy = new byte[OverlayPage]; var begin = Math.Max(page * OverlayPage, Data.Address); var end = Math.Min((page + 1) * OverlayPage, Data.Address + Data.VirtualSize);
    ReadSections(begin, copy.AsSpan((int)(begin - page * OverlayPage), (int)(end - begin))); overlay[page] = copy;
   }
   copy[address % OverlayPage] = bytes[i];
  }
 }

 // Names keep their UTF-8 bytes one per char, so comparing, cutting and writing them never re-encodes anything.
 internal string Utf8(ulong address)
 {
  Span<byte> chunk = stackalloc byte[128]; var text = new StringBuilder();
  while (text.Length < 4096)
  {
   var available = Remaining(address, chunk.Length); Read(address, chunk[..available]);
   var end = chunk[..available].IndexOf((byte)0); text.Append(Encoding.Latin1.GetString(chunk[..(end < 0 ? available : end)]));
   if (end >= 0) return text.ToString();
   if (available < chunk.Length) break;
   address += (uint)available;
  }
  throw new UnknownLayoutException($"The text at 0x{address:x} has no end.");
 }
 internal string Utf16(ulong address)
 {
  var text = new StringBuilder();
  for (; text.Length < 4096; address += 2) { var unit = Read<char>(address); if (unit == 0) return Encoding.Latin1.GetString(Encoding.UTF8.GetBytes(text.ToString())); text.Append(unit); }
  throw new UnknownLayoutException($"The text at 0x{address:x} has no end.");
 }
 int Remaining(ulong address, int wanted) { var section = sections.Find(s => s.Contains(address)) ?? throw new UnknownLayoutException($"The address 0x{address:x} is outside the executable."); return (int)Math.Min((ulong)wanted, section.Address + section.VirtualSize - address); }
 internal bool StartsWithUtf16(ulong address, string prefix)
 {
  if (!ReadOnlyData.Contains(address) || !ReadOnlyData.Contains(address + (uint)prefix.Length * 2)) return false;
  Span<char> units = stackalloc char[prefix.Length]; Read(address, MemoryMarshal.AsBytes(units)); return units.SequenceEqual(prefix);
 }
 // Every address in a section that the loader would relocate, which is every place that holds an absolute pointer.
 internal List<ulong> PointerSlots(PeSection section)
 {
  var slots = new List<ulong>(); ulong at = relocations, end = relocations + relocationBytes;
  while (at + 8 <= end)
  {
   var page = Read<uint>(at); var size = Read<uint>(at + 4); if (size < 8 || at + size > end) throw new UnknownLayoutException("The executable has a damaged relocation table.");
   var entries = new ushort[(size - 8) / 2]; Read(at + 8, MemoryMarshal.AsBytes(entries.AsSpan()));
   foreach (var entry in entries) if (entry >> 12 == 10 && imageBase + page + (entry & 0xFFFu) is var slot && section.Contains(slot)) slots.Add(slot);
   at += size;
  }
  slots.Sort(); return slots;
 }
 // The function table is sorted by start address. A chained entry is a fragment of a function, not the start of one.
 internal bool IsFunctionStart(ulong address)
 {
  if (address < imageBase) return false;
  var rva = address - imageBase; uint low = 0, high = functionCount;
  while (low < high) { var middle = low + (high - low) / 2; if (Read<uint>(functionTable + middle * 12UL) < rva) low = middle + 1; else high = middle; }
  if (low == functionCount) return false;
  var entry = functionTable + low * 12UL;
  return Read<uint>(entry) == rva && (Read<byte>(imageBase + Read<uint>(entry + 8)) >> 3 & 4) == 0;
 }
 public void Dispose() { if (file != null) view.SafeMemoryMappedViewHandle.ReleasePointer(); view.Dispose(); map.Dispose(); }
}
