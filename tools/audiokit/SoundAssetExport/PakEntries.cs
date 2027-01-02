// Walks the entries of one .pak file from the header in front of each entry. The archive's own list of names is encrypted and is not
// opened; an encrypted entry is passed over. So an entry is known by its content only: a sound bank by the id in its first bytes.
using System.Buffers;
using System.Buffers.Binary;
using System.Security.Cryptography;

sealed record PakEntry(long Offset, long Data, long Size, long Unpacked, int Method, (long Start, long End)[] Blocks, bool Encrypted, int BlockSize);

sealed class PakEntries : IDisposable
{
    const int Header = 53, MaxBlocks = 65_536, Window = 1 << 16; internal const long MaxEntry = 256L << 20;
    readonly FileStream file; readonly Microsoft.Win32.SafeHandles.SafeFileHandle handle; readonly long length;
    // What was read last. The walk goes through the archive once from front to back, so nearly everything it asks for is in here.
    readonly byte[] ahead = new byte[8 << 20]; long aheadAt; int aheadSize; readonly string[] methods; internal long End { get; } internal string Name { get; }
    internal PakEntries(string path)
    {
        file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 0, FileOptions.SequentialScan); handle = file.SafeFileHandle; length = file.Length; Name = Path.GetFileName(path);
        try
        {
            // The footer of format 11: key id, encrypted-list mark, magic, format, place and size of the list, its hash, five method names.
            const int size = 221; if (file.Length < size) throw new InvalidDataException("Not a readable archive: " + Name);
            var end = Read(file.Length - size, size); if (BinaryPrimitives.ReadUInt32LittleEndian(end.AsSpan(17)) != 0x5A6F12E1) throw new InvalidDataException("Not a readable archive: " + Name);
            var format = BinaryPrimitives.ReadInt32LittleEndian(end.AsSpan(21)); if (format != 11) throw new InvalidDataException($"{Name} has archive format {format}; this tool reads format 11.");
            End = BinaryPrimitives.ReadInt64LittleEndian(end.AsSpan(25)); if (End < 0 || End > file.Length - size) throw new InvalidDataException("Not a readable archive: " + Name);
            // Method 0 is always "not packed". Some archives list it, as an empty name, and some leave it out.
            string[] listed = [.. Enumerable.Range(0, 5).Select(i => System.Text.Encoding.ASCII.GetString(end, 61 + i * 32, 32).TrimEnd('\0'))]; methods = listed[0].Length == 0 ? listed : ["", .. listed];
        }
        catch { file.Dispose(); throw; }
    }
    public void Dispose() => file.Dispose();
    byte[] Read(long at, int size)
    {
        var bytes = new byte[size]; if (Seen(at, size) is { Length: > 0 } seen) { seen.CopyTo(bytes); return bytes; }
        for (var got = 0; got < size;) { var read = RandomAccess.Read(handle, bytes.AsSpan(got), at + got); if (read == 0) throw new EndOfStreamException(); got += read; }
        return bytes;
    }
    void ReadInto(long at, Span<byte> dest)
    {
        if (Seen(at, dest.Length) is { Length: > 0 } seen) { seen.CopyTo(dest); return; }
        for (var got = 0; got < dest.Length;) { var read = RandomAccess.Read(handle, dest[got..], at + got); if (read == 0) throw new EndOfStreamException(); got += read; }
    }
    // The bytes when they are in memory, or empty. Asking for some behind them reads on from there; asking for some in front leaves them as they are.
    ReadOnlySpan<byte> Seen(long at, int size)
    {
        if (at >= aheadAt && at + size <= aheadAt + aheadSize) return ahead.AsSpan((int)(at - aheadAt), size); if (size > ahead.Length || at + size > length || at < aheadAt) return default;
        aheadAt = at; aheadSize = 0; while (aheadSize < size || aheadSize < ahead.Length) { var read = RandomAccess.Read(handle, ahead.AsSpan(aheadSize), at + aheadSize); if (read == 0) break; aheadSize += read; }
        return aheadSize < size ? default : ahead.AsSpan(0, size);
    }
    internal string Method(PakEntry entry) => methods[entry.Method];

    internal IEnumerable<PakEntry> Walk()
    {
        for (long at = 0; at + Header < End;)
        {
            var entry = Whole(At(at), at) ?? Next(at + 1); if (entry is null) yield break;
            yield return entry; at = entry.Data + entry.Size;
        }
    }
    // The entries an earlier walk through this very file found, without comparing their bytes again.
    internal IEnumerable<PakEntry> Walk(IEnumerable<long> places) => places.Select(at => At(at) ?? throw new InvalidDataException("The archive changed: " + Name));
    // Entries may be aligned, and a header read a few bytes too early inside the padding can look valid with a wrong size. The header holds the
    // SHA-1 of the stored bytes, so only an entry whose bytes fit it counts.
    PakEntry? Whole(PakEntry? found, long at)
    {
        if (found is not { Size: <= MaxEntry } entry) return null; Span<byte> hash = stackalloc byte[20]; ReadInto(at + 28, hash); if (Fits(entry.Size, hash)) return entry;
        var padded = (entry.Size + 15) & ~15L; return entry.Encrypted && padded != entry.Size && entry.Data + padded <= End && Fits(padded, hash) ? entry : null;
        bool Fits(long size, ReadOnlySpan<byte> expected)
        {
            Span<byte> own = stackalloc byte[20]; if (size <= ahead.Length && Seen(entry.Data, (int)size) is { Length: > 0 } whole) { SHA1.HashData(whole, own); return own.SequenceEqual(expected); }
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA1); var from = entry.Data;
            var chunk = ArrayPool<byte>.Shared.Rent((int)Math.Min(1 << 20, size));
            try
            {
                while (size > 0) { var part = (int)Math.Min(chunk.Length, size); ReadInto(from, chunk.AsSpan(0, part)); sha.AppendData(chunk.AsSpan(0, part)); from += part; size -= part; }
            }
            finally { ArrayPool<byte>.Shared.Return(chunk); }
            return sha.GetHashAndReset().AsSpan().SequenceEqual(expected);
        }
    }
    // A header starts with eight zero bytes. Inside padding the same header also seems to begin up to seven bytes early, each time with 256 times the
    // size. So the smallest of them is compared first; the others would mean reading far into the archive for nothing.
    PakEntry? Next(long from)
    {
        for (var at = from; at + Header < End; at += Window)
        {
            var bytes = Read(at, (int)Math.Min(Window + 32, End - at)); var span = bytes.AsSpan();
            for (var i = 0; i < Math.Min(Window, bytes.Length - 28); i++)
            {
                if (!Zero(span, i)) continue; var first = at + i; var last = first; while (last < first + 7 && last + 1 - at + 16 <= bytes.Length && Zero(span, (int)(last + 1 - at))) last++;
                foreach (var entry in Enumerable.Range(0, (int)(last - first) + 1).Select(n => At(first + n)).OfType<PakEntry>().OrderBy(e => e.Size)) if (Whole(entry, entry.Offset) is not null) return entry;
                i += (int)(last - first);
            }
        }
        return null;
        static bool Zero(ReadOnlySpan<byte> span, int i) => span[i] == 0 && BinaryPrimitives.ReadInt64LittleEndian(span[i..]) == 0 && BinaryPrimitives.ReadInt64LittleEndian(span[(i + 8)..]) > 0;
    }
    internal PakEntry? At(long at)
    {
        if (at < 0 || at + Header > End) return null;
        var headLen = (int)Math.Min(Header + 4096, End - at);
        var seen = Seen(at, headLen);
        var h = seen.Length > 0 ? seen : Read(at, headLen).AsSpan();
        var size = BinaryPrimitives.ReadInt64LittleEndian(h[8..]); var unpacked = BinaryPrimitives.ReadInt64LittleEndian(h[16..]); var method = BinaryPrimitives.ReadInt32LittleEndian(h[24..]);
        if (BinaryPrimitives.ReadInt64LittleEndian(h) != 0 || size <= 0 || unpacked <= 0 || method < 0 || method >= methods.Length || method > 0 && methods[method].Length == 0 || size > End - at) return null;
        var next = 48; (long, long)[] blocks = [];
        if (method > 0)
        {
            var count = BinaryPrimitives.ReadInt32LittleEndian(h[48..]); if (count is < 1 or > MaxBlocks) return null; next = 52; var length = count * 16; if (next + length + 5 > h.Length) { if (at + next + length + 5 > End) return null; var ext = Seen(at, next + length + 5); h = ext.Length > 0 ? ext : Read(at, next + length + 5); }
            blocks = new (long, long)[count]; for (var i = 0; i < count; i++) { blocks[i] = (BinaryPrimitives.ReadInt64LittleEndian(h[(next + i * 16)..]), BinaryPrimitives.ReadInt64LittleEndian(h[(next + i * 16 + 8)..])); if (blocks[i].Item2 <= blocks[i].Item1 || i > 0 && blocks[i].Item1 < blocks[i - 1].Item2) return null; }
            next += length;
        }
        var flags = h[next]; var block = BinaryPrimitives.ReadInt32LittleEndian(h[(next + 1)..]); next += 5; if ((flags & ~3) != 0 || size > End - at - next) return null;
        if (method == 0 ? size != unpacked && (flags & 1) == 0 || block != 0 : block is < 1 or > 1 << 24 || blocks[0].Item1 != next || blocks[^1].Item2 > next + size + 16 || unpacked > (long)block * blocks.Length || unpacked <= (long)block * (blocks.Length - 1)) return null;
        return new(at, at + next, size, unpacked, method, blocks, (flags & 1) != 0, block);
    }
    internal byte[] Head(PakEntry entry, Func<byte[], int, string, byte[]> unpack, int maxBytes)
    {
        if (entry.Encrypted) throw new InvalidDataException("An encrypted entry is not opened."); if (entry.Unpacked > MaxEntry) throw new InvalidDataException("An entry is too large.");
        return entry.Method == 0 ? Read(entry.Data, (int)Math.Min(entry.Size, maxBytes)) : Content(entry, unpack, 1);
    }
    // The first bytes of an entry, or all of it. `unpack` turns (packed bytes, unpacked size, method name) into the unpacked bytes.
    internal byte[] Content(PakEntry entry, Func<byte[], int, string, byte[]> unpack, int blocks = int.MaxValue)
    {
        if (entry.Encrypted) throw new InvalidDataException("An encrypted entry is not opened."); if (entry.Unpacked > MaxEntry) throw new InvalidDataException("An entry is too large."); if (entry.Method == 0) return Read(entry.Data, (int)(blocks == int.MaxValue ? entry.Size : Math.Min(entry.Size, 65_536)));
        var count = Math.Min(blocks, entry.Blocks.Length); var output = new byte[Math.Min(entry.Unpacked, (long)count * entry.BlockSize)];
        for (var i = 0; i < count; i++) { var (start, end) = entry.Blocks[i]; var size = (int)Math.Min(entry.BlockSize, entry.Unpacked - (long)i * entry.BlockSize); var part = unpack(Read(entry.Offset + start, checked((int)(end - start))), size, methods[entry.Method]); if (part.Length != size) throw new InvalidDataException("An entry could not be unpacked."); part.CopyTo(output, (long)i * entry.BlockSize); }
        return output;
    }
}

// Finds sounds that lie in an archive without a name. A bank states the exact size of each sound it plays, and the sounds of one gun or shoe lie
// side by side. So a sound is an entry of its size that has enough others of its group around it: so many that chance would hardly do it once in
// a hundred archives. Where several entries fit, nothing is taken, unless exactly as many sounds of the group have that size; those lie in the
// order of their names.
static class SizeMatch
{
    const int Near = 40;
    // all: size of each sound of the group. spots: place and size of the archive's sounds. Returns the index of the spot for each sound.
    internal static Dictionary<string, int> Find(IReadOnlyDictionary<string, long> all, IReadOnlyList<(int Place, long Size)> spots, int entries)
    {
        var found = new Dictionary<string, int>(); var bySize = all.GroupBy(s => s.Value).ToDictionary(g => g.Key, g => g.Select(s => s.Key).Order(StringComparer.Ordinal).ToArray());
        var own = Enumerable.Range(0, spots.Count).Where(i => bySize.ContainsKey(spots[i].Size)).OrderBy(i => spots[i].Place).ToArray(); if (own.Length == 0) return found;
        var need = Needed(own.Length * (2 * Near + 1d) / Math.Max(entries, 1), own.Length); var fits = new Dictionary<long, List<int>>(); var from = 0;
        for (var n = 0; n < own.Length; n++)
        {
            var (place, size) = spots[own[n]]; while (spots[own[from]].Place < place - Near) from++; var others = new HashSet<long>();
            for (var k = from; k < own.Length && spots[own[k]].Place <= place + Near; k++) if (spots[own[k]].Size != size) others.Add(spots[own[k]].Size);
            if (others.Count < need) continue; if (!fits.TryGetValue(size, out var list)) fits[size] = list = []; list.Add(own[n]);
        }
        foreach (var (size, places) in fits) if (bySize[size].Length == places.Count) for (var i = 0; i < places.Count; i++) found[bySize[size][i]] = places[i];
        return found;
    }
    // The smallest count that chance reaches near any of the spots in less than one of a hundred cases (Poisson), and at least five.
    internal static int Needed(double mean, int spots)
    {
        var term = Math.Exp(-mean); var tail = 1 - term; var k = 1; while (tail * spots > .01 && k < 200) { term *= mean / k; tail -= term; k++; } return Math.Max(5, k);
    }
}
