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
        file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 0, FileOptions.None); handle = file.SafeFileHandle; length = file.Length; Name = Path.GetFileName(path);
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
    internal byte[] ReadDirect(long at, int size)
    {
        var bytes = new byte[size];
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
        var head = entry.Method == 0 ? Read(entry.Data, (int)Math.Min(entry.Size, maxBytes)) : Content(entry, unpack, 1);
        if (head.Length >= 4 && head.AsSpan(0, 4).SequenceEqual("RIFF"u8) && !IsWwiseWem(head, entry.Unpacked)) return [];
        return head;
    }
    internal byte[] HeadDirect(PakEntry entry, Func<byte[], int, string, byte[]> unpack, int maxBytes)
    {
        if (entry.Encrypted) throw new InvalidDataException("An encrypted entry is not opened."); if (entry.Unpacked > MaxEntry) throw new InvalidDataException("An entry is too large.");
        var head = entry.Method == 0 ? ReadDirect(entry.Data, (int)Math.Min(entry.Size, maxBytes)) : ContentDirect(entry, unpack, 1);
        if (head.Length >= 4 && head.AsSpan(0, 4).SequenceEqual("RIFF"u8) && !IsWwiseWem(head, entry.Unpacked)) return [];
        return head;
    }
    // Verifies a RIFF entry is a readable Wwise .wem (WAVE container with Wwise Vorbis 0xFFFF or 16-bit PCM fmt chunk) so non-audio RIFFs never pollute size matching.
    internal static bool IsWwiseWem(ReadOnlySpan<byte> head, long unpacked)
    {
        if (head.Length < 36 || !head[..4].SequenceEqual("RIFF"u8) || !head.Slice(8, 4).SequenceEqual("WAVE"u8)) return false;
        var riffSize = BinaryPrimitives.ReadUInt32LittleEndian(head[4..]);
        if (riffSize < 28 || (long)riffSize > unpacked) return false;
        for (var at = 12; at + 8 <= head.Length;)
        {
            var size = BinaryPrimitives.ReadUInt32LittleEndian(head[(at + 4)..]);
            var body = at + 8;
            if (head.Slice(at, 4).SequenceEqual("fmt "u8))
            {
                if (size < 16 || body + 16 > head.Length) return false;
                var tag = BinaryPrimitives.ReadUInt16LittleEndian(head[body..]);
                var channels = BinaryPrimitives.ReadUInt16LittleEndian(head[(body + 2)..]);
                var rate = BinaryPrimitives.ReadInt32LittleEndian(head[(body + 4)..]);
                var bits = BinaryPrimitives.ReadUInt16LittleEndian(head[(body + 14)..]);
                if (channels is < 1 or > 8 || rate is < 8000 or > 192_000) return false;
                return (tag == 0xFFFF && size == 0x42) || (tag is 1 or 0xFFFE && bits == 16);
            }
            var step = (long)body + size + (size & 1);
            if (step <= at || step > head.Length) return false;
            at = (int)step;
        }
        return false;
    }
    // The first bytes of an entry, or all of it. `unpack` turns (packed bytes, unpacked size, method name) into the unpacked bytes.
    internal byte[] Content(PakEntry entry, Func<byte[], int, string, byte[]> unpack, int blocks = int.MaxValue)
    {
        if (entry.Encrypted) throw new InvalidDataException("An encrypted entry is not opened."); if (entry.Unpacked > MaxEntry) throw new InvalidDataException("An entry is too large."); if (entry.Method == 0) return Read(entry.Data, (int)(blocks == int.MaxValue ? entry.Size : Math.Min(entry.Size, 65_536)));
        var count = Math.Min(blocks, entry.Blocks.Length); var output = new byte[Math.Min(entry.Unpacked, (long)count * entry.BlockSize)];
        for (var i = 0; i < count; i++) { var (start, end) = entry.Blocks[i]; var size = (int)Math.Min(entry.BlockSize, entry.Unpacked - (long)i * entry.BlockSize); var part = unpack(Read(entry.Offset + start, checked((int)(end - start))), size, methods[entry.Method]); if (part.Length != size) throw new InvalidDataException("An entry could not be unpacked."); part.CopyTo(output, (long)i * entry.BlockSize); }
        return output;
    }
    internal byte[] ContentDirect(PakEntry entry, Func<byte[], int, string, byte[]> unpack, int blocks = int.MaxValue)
    {
        if (entry.Encrypted) throw new InvalidDataException("An encrypted entry is not opened."); if (entry.Unpacked > MaxEntry) throw new InvalidDataException("An entry is too large."); if (entry.Method == 0) return ReadDirect(entry.Data, (int)(blocks == int.MaxValue ? entry.Size : Math.Min(entry.Size, 65_536)));
        var count = Math.Min(blocks, entry.Blocks.Length); var output = new byte[Math.Min(entry.Unpacked, (long)count * entry.BlockSize)];
        for (var i = 0; i < count; i++) { var (start, end) = entry.Blocks[i]; var size = (int)Math.Min(entry.BlockSize, entry.Unpacked - (long)i * entry.BlockSize); var part = unpack(ReadDirect(entry.Offset + start, checked((int)(end - start))), size, methods[entry.Method]); if (part.Length != size) throw new InvalidDataException("An entry could not be unpacked."); part.CopyTo(output, (long)i * entry.BlockSize); }
        return output;
    }

    internal SliceReader CreateSliceReader(int bufferBytes = 4 << 20) => new(this, bufferBytes);

    // Per-worker reader with its own sequential read-ahead buffer over the shared lock-free SafeFileHandle,
    // allowing one large .pak to be walked, SHA-1 verified, and unpacked across many CPU cores in a single pass.
    internal sealed class SliceReader : IDisposable
    {
        readonly PakEntries owner;
        readonly byte[] ahead;
        readonly int aheadCap;
        long aheadAt;
        int aheadSize;

        internal SliceReader(PakEntries owner, int bufferBytes)
        {
            this.owner = owner;
            aheadCap = bufferBytes;
            ahead = ArrayPool<byte>.Shared.Rent(bufferBytes);
        }

        public void Dispose() => ArrayPool<byte>.Shared.Return(ahead);

        ReadOnlySpan<byte> Seen(long at, int size)
        {
            if (at >= aheadAt && at + size <= aheadAt + aheadSize) return ahead.AsSpan((int)(at - aheadAt), size);
            if (size > aheadCap || at + size > owner.length || at < aheadAt) return default;
            aheadAt = at; aheadSize = 0;
            while (aheadSize < size || aheadSize < aheadCap)
            {
                var read = RandomAccess.Read(owner.handle, ahead.AsSpan(aheadSize, aheadCap - aheadSize), at + aheadSize);
                if (read == 0) break;
                aheadSize += read;
            }
            return aheadSize < size ? default : ahead.AsSpan(0, size);
        }

        byte[] Read(long at, int size)
        {
            var bytes = new byte[size];
            if (Seen(at, size) is { Length: > 0 } seen) { seen.CopyTo(bytes); return bytes; }
            for (var got = 0; got < size;) { var read = RandomAccess.Read(owner.handle, bytes.AsSpan(got), at + got); if (read == 0) throw new EndOfStreamException(); got += read; }
            return bytes;
        }

        void ReadInto(long at, Span<byte> dest)
        {
            if (Seen(at, dest.Length) is { Length: > 0 } seen) { seen.CopyTo(dest); return; }
            for (var got = 0; got < dest.Length;) { var read = RandomAccess.Read(owner.handle, dest[got..], at + got); if (read == 0) throw new EndOfStreamException(); got += read; }
        }

        bool IsZeroPadding(long at, int len)
        {
            var seen = Seen(at, len);
            if (seen.Length == len) return seen.IndexOfAnyExcept((byte)0) < 0;
            Span<byte> tmp = stackalloc byte[2048];
            ReadInto(at, tmp[..len]);
            return tmp[..len].IndexOfAnyExcept((byte)0) < 0;
        }

        internal PakEntry? At(long at)
        {
            if (at < 0 || at + Header > owner.End) return null;
            var headLen = (int)Math.Min(Header + 4096, owner.End - at);
            var seen = Seen(at, headLen);
            var h = seen.Length > 0 ? seen : Read(at, headLen).AsSpan();
            var size = BinaryPrimitives.ReadInt64LittleEndian(h[8..]); var unpacked = BinaryPrimitives.ReadInt64LittleEndian(h[16..]); var method = BinaryPrimitives.ReadInt32LittleEndian(h[24..]);
            if (BinaryPrimitives.ReadInt64LittleEndian(h) != 0 || size <= 0 || unpacked <= 0 || method < 0 || method >= owner.methods.Length || method > 0 && owner.methods[method].Length == 0 || size > owner.End - at) return null;
            var next = 48; (long, long)[] blocks = [];
            if (method > 0)
            {
                var count = BinaryPrimitives.ReadInt32LittleEndian(h[48..]); if (count is < 1 or > MaxBlocks) return null; next = 52; var len = count * 16; if (next + len + 5 > h.Length) { if (at + next + len + 5 > owner.End) return null; var ext = Seen(at, next + len + 5); h = ext.Length > 0 ? ext : Read(at, next + len + 5); }
                blocks = new (long, long)[count]; for (var i = 0; i < count; i++) { blocks[i] = (BinaryPrimitives.ReadInt64LittleEndian(h[(next + i * 16)..]), BinaryPrimitives.ReadInt64LittleEndian(h[(next + i * 16 + 8)..])); if (blocks[i].Item2 <= blocks[i].Item1 || i > 0 && blocks[i].Item1 < blocks[i - 1].Item2) return null; }
                next += len;
            }
            var flags = h[next]; var block = BinaryPrimitives.ReadInt32LittleEndian(h[(next + 1)..]); next += 5; if ((flags & ~3) != 0 || size > owner.End - at - next) return null;
            if (method == 0 ? size != unpacked && (flags & 1) == 0 || block != 0 : block is < 1 or > 1 << 24 || blocks[0].Item1 != next || blocks[^1].Item2 > next + size + 16 || unpacked > (long)block * blocks.Length || unpacked <= (long)block * (blocks.Length - 1)) return null;
            return new(at, at + next, size, unpacked, method, blocks, (flags & 1) != 0, block);
        }

        PakEntry? Whole(PakEntry? found, long at)
        {
            if (found is not { Size: <= MaxEntry } entry) return null;
            Span<byte> hash = stackalloc byte[20]; ReadInto(at + 28, hash);
            if (Fits(entry.Size, hash)) return entry;
            var padded = (entry.Size + 15) & ~15L;
            return entry.Encrypted && padded != entry.Size && entry.Data + padded <= owner.End && Fits(padded, hash) ? entry : null;
            bool Fits(long size, ReadOnlySpan<byte> expected)
            {
                Span<byte> own = stackalloc byte[20];
                if (size <= aheadCap && Seen(entry.Data, (int)size) is { Length: > 0 } whole) { SHA1.HashData(whole, own); return own.SequenceEqual(expected); }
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

        PakEntry? Next(long from, long limit)
        {
            var candidates = new PakEntry[8];
            var scratch = ArrayPool<byte>.Shared.Rent(Window + 32);
            try
            {
                for (var at = from; at < limit && at + Header < owner.End; at += Window)
                {
                    var len = (int)Math.Min(Window + 32, owner.End - at);
                    ReadInto(at, scratch.AsSpan(0, len));
                    var span = scratch.AsSpan(0, len);
                    var maxI = (int)Math.Min(Math.Min(Window, len - 28), limit - at);
                    for (var i = 0; i < maxI; i++)
                    {
                        if (!Zero(span, i)) continue;
                        var first = at + i;
                        var last = first;
                        while (last < first + 7 && last + 1 < limit && last + 1 - at + 16 <= len && Zero(span, (int)(last + 1 - at))) last++;
                        var count = 0;
                        for (var n = 0; n <= (int)(last - first); n++)
                        {
                            if (At(first + n) is { } e)
                            {
                                var pos = count++;
                                while (pos > 0 && candidates[pos - 1].Size > e.Size) { candidates[pos] = candidates[pos - 1]; pos--; }
                                candidates[pos] = e;
                            }
                        }
                        for (var c = 0; c < count; c++)
                            if (Whole(candidates[c], candidates[c].Offset) is not null) return candidates[c];
                        i += (int)(last - first);
                    }
                }
                return null;
            }
            finally { ArrayPool<byte>.Shared.Return(scratch); }
            static bool Zero(ReadOnlySpan<byte> span, int i) => span[i] == 0 && BinaryPrimitives.ReadInt64LittleEndian(span[i..]) == 0 && BinaryPrimitives.ReadInt64LittleEndian(span[(i + 8)..]) > 0;
        }

        internal IEnumerable<(PakEntry Entry, byte[]? Head)> WalkRangeWithHeads(long start, long limit)
        {
            aheadAt = start; aheadSize = 0;
            long peekAt = -1;
            PakEntry? peekEntry = null;
            byte[]? peekHead = null;
            var peekBuf = ArrayPool<byte>.Shared.Rent(2048 + 128);
            try
            {
                for (long at = start; at < limit && at + Header < owner.End;)
                {
                    PakEntry? cand = null;
                    byte[]? candHead = null;
                    if (peekEntry is not null && peekAt == at)
                    {
                        cand = peekEntry;
                        candHead = peekHead;
                        peekEntry = null;
                        peekHead = null;
                    }
                    else
                    {
                        var aligned = (at + 2047) & ~2047L;
                        var padLen = aligned > at && aligned < limit && aligned + Header < owner.End ? (int)(aligned - at) : 0;
                        var want = (int)Math.Min(padLen + 128, owner.End - at);
                        var got = ReadDirectSpan(at, peekBuf.AsSpan(0, want));
                        cand = TryParseHeaderDirect(peekBuf.AsSpan(0, got), at);
                        if (cand is not null)
                        {
                            candHead = TryExtractExactRiffHead(peekBuf.AsSpan(0, got), cand);
                        }
                        else if (padLen > 0 && got >= padLen + Header && peekBuf.AsSpan(0, padLen).IndexOfAnyExcept((byte)0) < 0)
                        {
                            var alignedCand = TryParseHeaderDirect(peekBuf.AsSpan(padLen, got - padLen), aligned);
                            if (alignedCand is not null)
                            {
                                at = aligned;
                                cand = alignedCand;
                                candHead = TryExtractExactRiffHead(peekBuf.AsSpan(padLen, got - padLen), alignedCand);
                            }
                        }
                    }

                    // Fast path for uncompressed Wwise RIFF .wem entries: exact RIFF length + valid Wwise header +
                    // valid successor PakEntry header proves the entry boundary without reading/hashing the audio body.
                    if (cand is not null && candHead is not null)
                    {
                        var next = cand.Data + cand.Size;
                        if (next < owner.End)
                        {
                            var nextAligned = (next + 2047) & ~2047L;
                            var nextPad = nextAligned > next && nextAligned + Header <= owner.End ? (int)(nextAligned - next) : 0;
                            var nextWant = (int)Math.Min(nextPad + 128, owner.End - next);
                            var nextGot = ReadDirectSpan(next, peekBuf.AsSpan(0, nextWant));
                            var nextCand = TryParseHeaderDirect(peekBuf.AsSpan(0, nextGot), next);
                            if (nextCand is not null)
                            {
                                if (next < limit) { peekAt = next; peekEntry = nextCand; peekHead = TryExtractExactRiffHead(peekBuf.AsSpan(0, nextGot), nextCand); }
                                yield return (cand, candHead);
                                at = next;
                                continue;
                            }
                            if (nextPad > 0 && nextGot >= nextPad + Header && peekBuf.AsSpan(0, nextPad).IndexOfAnyExcept((byte)0) < 0)
                            {
                                var nextAlignedCand = TryParseHeaderDirect(peekBuf.AsSpan(nextPad, nextGot - nextPad), nextAligned);
                                if (nextAlignedCand is not null)
                                {
                                    if (nextAligned < limit) { peekAt = nextAligned; peekEntry = nextAlignedCand; peekHead = TryExtractExactRiffHead(peekBuf.AsSpan(nextPad, nextGot - nextPad), nextAlignedCand); }
                                    yield return (cand, candHead);
                                    at = nextAligned;
                                    continue;
                                }
                            }
                        }
                    }

                    var entry = Whole(cand ?? At(at), at);
                    if (entry is null)
                    {
                        var aligned = (at + 2047) & ~2047L;
                        if (aligned > at && aligned < limit && aligned + Header < owner.End && IsZeroPadding(at, (int)(aligned - at)))
                            entry = Whole(At(aligned), aligned);
                    }
                    entry ??= Next(at + 1, limit);
                    if (entry is null || entry.Offset >= limit) yield break;
                    yield return (entry, null);
                    at = entry.Data + entry.Size;
                }
            }
            finally { ArrayPool<byte>.Shared.Return(peekBuf); }
        }

        int ReadDirectSpan(long at, Span<byte> dest)
        {
            if (at >= aheadAt && at + dest.Length <= aheadAt + aheadSize)
            {
                ahead.AsSpan((int)(at - aheadAt), dest.Length).CopyTo(dest);
                return dest.Length;
            }
            var got = 0;
            while (got < dest.Length)
            {
                var read = RandomAccess.Read(owner.handle, dest[got..], at + got);
                if (read == 0) break;
                got += read;
            }
            return got;
        }

        PakEntry? TryParseHeaderDirect(ReadOnlySpan<byte> h, long at)
        {
            if (h.Length < Header || at < 0 || at + Header > owner.End) return null;
            if (BinaryPrimitives.ReadInt64LittleEndian(h) != 0) return null;
            var size = BinaryPrimitives.ReadInt64LittleEndian(h[8..]);
            var unpacked = BinaryPrimitives.ReadInt64LittleEndian(h[16..]);
            var method = BinaryPrimitives.ReadInt32LittleEndian(h[24..]);
            if (size <= 0 || unpacked <= 0 || method < 0 || method >= owner.methods.Length || method > 0 && owner.methods[method].Length == 0 || size > owner.End - at) return null;
            var next = 48; (long, long)[] blocks = [];
            if (method > 0)
            {
                var count = BinaryPrimitives.ReadInt32LittleEndian(h[48..]);
                if (count is < 1 or > MaxBlocks) return null;
                next = 52; var len = count * 16;
                if (next + len + 5 > h.Length)
                {
                    if (at + next + len + 5 > owner.End) return null;
                    var ext = owner.ReadDirect(at, next + len + 5);
                    return TryParseHeaderDirect(ext, at);
                }
                blocks = new (long, long)[count];
                for (var i = 0; i < count; i++)
                {
                    blocks[i] = (BinaryPrimitives.ReadInt64LittleEndian(h[(next + i * 16)..]), BinaryPrimitives.ReadInt64LittleEndian(h[(next + i * 16 + 8)..]));
                    if (blocks[i].Item2 <= blocks[i].Item1 || i > 0 && blocks[i].Item1 < blocks[i - 1].Item2) return null;
                }
                next += len;
            }
            var flags = h[next]; var block = BinaryPrimitives.ReadInt32LittleEndian(h[(next + 1)..]); next += 5;
            if ((flags & ~3) != 0 || size > owner.End - at - next) return null;
            if (method == 0 ? size != unpacked && (flags & 1) == 0 || block != 0 : block is < 1 or > 1 << 24 || blocks[0].Item1 != next || blocks[^1].Item2 > next + size + 16 || unpacked > (long)block * blocks.Length || unpacked <= (long)block * (blocks.Length - 1)) return null;
            return new(at, at + next, size, unpacked, method, blocks, (flags & 1) != 0, block);
        }

        static byte[]? TryExtractExactRiffHead(ReadOnlySpan<byte> buf, PakEntry entry)
        {
            if (entry.Method != 0 || entry.Encrypted || entry.Unpacked is < 64 or > MaxEntry) return null;
            var dataOff = (int)(entry.Data - entry.Offset);
            if (dataOff + 64 > buf.Length) return null;
            var head = buf.Slice(dataOff, 64);
            if (!head[..4].SequenceEqual("RIFF"u8)) return null;
            if ((long)BinaryPrimitives.ReadUInt32LittleEndian(head[4..]) + 8 != entry.Unpacked) return null;
            if (!IsWwiseWem(head, entry.Unpacked)) return null;
            return head.ToArray();
        }

        internal IEnumerable<PakEntry> WalkRange(long start, long limit)
        {
            foreach (var (entry, _) in WalkRangeWithHeads(start, limit)) yield return entry;
        }

        internal IEnumerable<PakEntry> WalkOffsets(IReadOnlyList<long> places, int fromIndex, int toIndex)
        {
            if (fromIndex < toIndex) { aheadAt = places[fromIndex]; aheadSize = 0; }
            for (var i = fromIndex; i < toIndex; i++)
                yield return At(places[i]) ?? throw new InvalidDataException("The archive changed: " + owner.Name);
        }

        internal byte[] Head(PakEntry entry, Func<byte[], int, string, byte[]> unpack, int maxBytes)
        {
            if (entry.Encrypted) throw new InvalidDataException("An encrypted entry is not opened."); if (entry.Unpacked > MaxEntry) throw new InvalidDataException("An entry is too large.");
            var head = entry.Method == 0 ? Read(entry.Data, (int)Math.Min(entry.Size, maxBytes)) : Content(entry, unpack, 1);
            if (head.Length >= 4 && head.AsSpan(0, 4).SequenceEqual("RIFF"u8) && !IsWwiseWem(head, entry.Unpacked)) return [];
            return head;
        }

        internal byte[] Content(PakEntry entry, Func<byte[], int, string, byte[]> unpack, int blocks = int.MaxValue)
        {
            if (entry.Encrypted) throw new InvalidDataException("An encrypted entry is not opened."); if (entry.Unpacked > MaxEntry) throw new InvalidDataException("An entry is too large."); if (entry.Method == 0) return Read(entry.Data, (int)(blocks == int.MaxValue ? entry.Size : Math.Min(entry.Size, 65_536)));
            var count = Math.Min(blocks, entry.Blocks.Length); var output = new byte[Math.Min(entry.Unpacked, (long)count * entry.BlockSize)];
            for (var i = 0; i < count; i++) { var (start, end) = entry.Blocks[i]; var size = (int)Math.Min(entry.BlockSize, entry.Unpacked - (long)i * entry.BlockSize); var part = unpack(Read(entry.Offset + start, checked((int)(end - start))), size, owner.methods[entry.Method]); if (part.Length != size) throw new InvalidDataException("An entry could not be unpacked."); part.CopyTo(output, (long)i * entry.BlockSize); }
            return output;
        }

        internal byte[] ContentFromHead(PakEntry entry, byte[] head, Func<byte[], int, string, byte[]> unpack)
        {
            if (head.Length == entry.Unpacked) return head;
            if (entry.Method == 0 || entry.Blocks.Length <= 1 || head.Length != Math.Min(entry.BlockSize, entry.Unpacked))
                return Content(entry, unpack);
            var output = new byte[entry.Unpacked];
            head.CopyTo(output, 0);
            for (var i = 1; i < entry.Blocks.Length; i++)
            {
                var (start, end) = entry.Blocks[i];
                var size = (int)Math.Min(entry.BlockSize, entry.Unpacked - (long)i * entry.BlockSize);
                var part = unpack(Read(entry.Offset + start, checked((int)(end - start))), size, owner.methods[entry.Method]);
                if (part.Length != size) throw new InvalidDataException("An entry could not be unpacked.");
                part.CopyTo(output, (long)i * entry.BlockSize);
            }
            return output;
        }
    }
}

// Finds sounds that lie in an archive without a name. A bank states the exact size of each sound it plays, and the sounds of one gun or shoe lie
// side by side. So a sound is an entry of its size that has enough others of its group around it: so many that chance would hardly do it once in
// a hundred archives. Where several entries fit, nothing is taken, unless exactly as many sounds of the group have that size; those lie in the
// order of their names. Small groups also match tight side-by-side pairs or unique exact sizes inside a proven archive.
static class SizeMatch
{
    const int Near = 50, TightNear = 24, ClusterNear = 250;
    const long SafeUniqueMinBytes = 65_536;
    // all: size of each sound of the group. spots: place and size of the archive's sounds. Returns the index of the spot for each sound.
    internal static Dictionary<string, int> Find(IReadOnlyDictionary<string, long> all, IReadOnlyList<(int Place, long Size)> spots, int entries)
    {
        var found = new Dictionary<string, int>();
        var bySize = all.GroupBy(s => s.Value).ToDictionary(g => g.Key, g => g.Select(s => s.Key).Order(StringComparer.Ordinal).ToArray());
        var own = Enumerable.Range(0, spots.Count).Where(i => bySize.ContainsKey(spots[i].Size)).OrderBy(i => spots[i].Place).ToArray();
        if (own.Length == 0) return found;
        var spotCount = new Dictionary<long, int>();
        foreach (var i in own) spotCount[spots[i].Size] = spotCount.GetValueOrDefault(spots[i].Size) + 1;

        // Tier 1: Cluster match (Poisson < 1%, minimum 2 distinct group neighbors -> recovers 3..5-sound groups like plain/skin kill banners).
        var need = Needed(own.Length * (2 * Near + 1d) / Math.Max(entries, 1), own.Length);
        var fits = new Dictionary<long, List<int>>();
        var from = 0;
        for (var n = 0; n < own.Length; n++)
        {
            var (place, size) = spots[own[n]];
            while (spots[own[from]].Place < place - Near) from++;
            var others = new HashSet<long>();
            for (var k = from; k < own.Length && spots[own[k]].Place <= place + Near; k++)
                if (spots[own[k]].Size != size) others.Add(spots[own[k]].Size);
            if (others.Count < need) continue;
            if (!fits.TryGetValue(size, out var list)) fits[size] = list = [];
            list.Add(own[n]);
        }
        foreach (var (size, places) in fits)
            if (bySize[size].Length == places.Count)
                for (var i = 0; i < places.Count; i++) found[bySize[size][i]] = places[i];

        // Tier 2: Tight pair match for small groups whose unique-size entries sit right next to another rare group sound in the same pak.
        if (entries >= 1000 && bySize.Count >= 2)
        {
            var tightFrom = 0;
            for (var n = 0; n < own.Length; n++)
            {
                var (place, size) = spots[own[n]];
                while (spots[own[tightFrom]].Place < place - TightNear) tightFrom++;
                if (bySize[size].Length != 1 || spotCount[size] != 1 || found.ContainsKey(bySize[size][0])) continue;
                var paired = false;
                for (var k = tightFrom; k < own.Length && spots[own[k]].Place <= place + TightNear; k++)
                {
                    var otherSize = spots[own[k]].Size;
                    if (otherSize != size && spotCount[otherSize] <= 2) { paired = true; break; }
                }
                if (paired) found[bySize[size][0]] = own[n];
            }
        }

        // Tier 3: Safe unique exact-size match: either near a cluster already proven in this pak, or a large (>= 64 KiB) unique sound
        // in a proven pak / all-unique group (avoids small-size cross-pak collisions with localized VO archives).
        var matchedPlaces = found.Values.Select(i => spots[i].Place).ToArray();
        var provenPak = matchedPlaces.Length > 0;
        var allUnique = !provenPak && entries >= 1000 && bySize.All(kv => kv.Value.Length == 1 && spotCount.GetValueOrDefault(kv.Key) == 1);
        foreach (var i in own)
        {
            var (place, size) = spots[i];
            if (bySize[size].Length != 1 || spotCount[size] != 1 || found.ContainsKey(bySize[size][0])) continue;
            var nearCluster = provenPak && matchedPlaces.Any(p => Math.Abs(p - place) <= ClusterNear);
            if (nearCluster || (size >= SafeUniqueMinBytes && (provenPak || allUnique))) found[bySize[size][0]] = i;
        }
        return found;
    }
    // The smallest count that chance reaches near any of the spots in less than one of a hundred cases (Poisson), and at least two.
    internal static int Needed(double mean, int spots)
    {
        var term = Math.Exp(-mean); var tail = 1 - term; var k = 1; while (tail * spots > .01 && k < 200) { term *= mean / k; tail -= term; k++; } return Math.Max(2, k);
    }
}
