// Decodes the game's Wwise sounds (Wwise Vorbis and plain PCM) to float samples, following the public Vorbis I specification.
// Wwise leaves out the Ogg container, the standard headers and the code books; the books come from packed_codebooks_aoTuV_603.bin
// (see CODEBOOKS-LICENSE.txt). Any other codec is refused by name.
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;

sealed record Sound(float[] Samples, int Channels, int Rate) { internal int Frames => Samples.Length / Channels; }

static class WwiseSound
{
    const int MaxFrames = 48_000 * 120;
    internal static Sound Decode(ReadOnlyMemory<byte> file)
    {
        try { return Read(file); }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentOutOfRangeException or OverflowException) { throw new InvalidDataException("The sound is damaged.", e); }
    }
    static Sound Read(ReadOnlyMemory<byte> file)
    {
        var b = file.Span; if (b.Length < 12 || !b[..4].SequenceEqual("RIFF"u8) || !b.Slice(8, 4).SequenceEqual("WAVE"u8)) throw new InvalidDataException("This is not a sound file.");
        ReadOnlyMemory<byte> format = default, data = default;
        for (long at = 12; at + 8 <= b.Length;)
        {
            var size = BinaryPrimitives.ReadUInt32LittleEndian(b[((int)at + 4)..]); var body = at + 8; if (size > b.Length - body) throw new InvalidDataException("The sound is cut off.");
            var name = b.Slice((int)at, 4); if (name.SequenceEqual("fmt "u8)) format = file.Slice((int)body, (int)size); else if (name.SequenceEqual("data"u8)) data = file.Slice((int)body, (int)size);
            at = body + size + (size & 1);
        }
        if (format.Length < 16 || data.IsEmpty) throw new InvalidDataException("The sound has no format or no data.");
        var f = format.Span; int tag = U16(f, 0), channels = U16(f, 2), rate = I32(f, 4);
        if (channels is < 1 or > 8 || rate is < 8000 or > 192_000) throw new InvalidDataException("The sound has an unknown number of channels or sample rate.");
        if (tag == 0xFFFF && format.Length == 0x42) return new Vorbis(f, data, channels, rate).Decode(MaxFrames);
        if (tag is 1 or 0xFFFE && U16(f, 14) == 16)
        {
            var samples = new float[data.Length / 2 / channels * channels];
            if (BitConverter.IsLittleEndian)
            {
                var src = MemoryMarshal.Cast<byte, short>(data.Span[..(samples.Length * 2)]);
                for (var i = 0; i < samples.Length; i++) samples[i] = src[i] / 32768f;
            }
            else
            {
                for (var i = 0; i < samples.Length; i++) samples[i] = BinaryPrimitives.ReadInt16LittleEndian(data.Span[(i * 2)..]) / 32768f;
            }
            return samples.Length > 0 ? new(samples, channels, rate) : throw new InvalidDataException("The sound is empty.");
        }
        throw new InvalidDataException($"This sound uses a codec this tool does not read (0x{tag:x4}).");
    }
    internal static int U16(ReadOnlySpan<byte> b, int at) => BinaryPrimitives.ReadUInt16LittleEndian(b[at..]);
    internal static int I32(ReadOnlySpan<byte> b, int at) => BinaryPrimitives.ReadInt32LittleEndian(b[at..]);
}

// Bits of a packet, lowest first. Reading past the end gives zeros and sets Ended, as the specification asks.
struct Bits(ReadOnlyMemory<byte> data)
{
    int at; internal bool Ended { get; private set; } internal readonly int Position => at;
    internal uint Read(int count)
    {
        var span = data.Span;
        if (at + count > span.Length * 8) { Ended = true; at = span.Length * 8; return 0; }
        var bytePos = at >> 3;
        if (bytePos + 8 <= span.Length)
        {
            var value = (uint)(BinaryPrimitives.ReadUInt64LittleEndian(span[bytePos..]) >> (at & 7));
            at += count;
            return count == 32 ? value : value & ((1u << count) - 1);
        }
        uint result = 0;
        for (var got = 0; got < count;) { var shift = at & 7; var take = Math.Min(8 - shift, count - got); result |= (uint)(span[at >> 3] >> shift & (1 << take) - 1) << got; got += take; at += take; }
        return result;
    }
    internal bool Flag() => Read(1) != 0;
    // The next `count` bits without moving on; missing ones are zero.
    internal readonly uint Peek(int count)
    {
        var span = data.Span; var from = at; var bytePos = from >> 3;
        if (bytePos + 8 <= span.Length)
        {
            var value = (uint)(BinaryPrimitives.ReadUInt64LittleEndian(span[bytePos..]) >> (from & 7));
            return count == 32 ? value : value & ((1u << count) - 1);
        }
        uint result = 0;
        for (var got = 0; got < count && from >> 3 < span.Length;) { var shift = from & 7; var take = Math.Min(8 - shift, count - got); result |= (uint)(span[from >> 3] >> shift & (1 << take) - 1) << got; got += take; from += take; }
        return result;
    }
    internal void Skip(int count) { at += count; if (at > data.Length * 8) { Ended = true; at = data.Length * 8; } }
}

sealed class CodeBook
{
    const int Fast = 12;
    internal int Dimensions { get; } internal int Entries { get; } readonly int[] fast = new int[1 << Fast]; readonly (uint Code, int Length, int Entry)[] slow; readonly float[]? values;
    static readonly byte[] library = Load();
    static readonly int tableOffset = WwiseSound.I32(library, library.Length - 4);
    static readonly CodeBook?[] libraryCache = new CodeBook?[(library.Length - tableOffset) / 4 - 1];
    static byte[] Load()
    {
        using var stream = typeof(CodeBook).Assembly.GetManifestResourceStream("codebooks") ?? throw new InvalidOperationException("The code books are missing from this build."); var bytes = new byte[stream.Length]; stream.ReadExactly(bytes); return bytes;
    }
    internal static CodeBook FromLibrary(int id)
    {
        if ((uint)id >= (uint)libraryCache.Length) throw new InvalidDataException("The sound names an unknown code book.");
        var cached = Volatile.Read(ref libraryCache[id]);
        if (cached is not null) return cached;
        var from = WwiseSound.I32(library, tableOffset + id * 4);
        var created = new CodeBook(new Bits(library.AsMemory(from, WwiseSound.I32(library, tableOffset + id * 4 + 4) - from)));
        return Interlocked.CompareExchange(ref libraryCache[id], created, null) ?? created;
    }
    CodeBook(Bits r)
    {
        Dimensions = (int)r.Read(4); Entries = (int)r.Read(14); var lengths = new int[Entries];
        if (r.Flag()) { var length = (int)r.Read(5) + 1; for (var entry = 0; entry < Entries; length++) { var run = (int)r.Read(Log(Entries - entry)); if (entry + run > Entries || length > 32) throw new InvalidDataException("A code book is damaged."); while (run-- > 0) lengths[entry++] = length; } }
        else { var size = (int)r.Read(3); var sparse = r.Flag(); for (var i = 0; i < Entries; i++) if (!sparse || r.Flag()) lengths[i] = (int)r.Read(size) + 1; }
        // Each code word is the lowest one still free at its length.
        var free = new uint[33]; var used = lengths.Count(l => l > 0); var slowList = new List<(uint Code, int Length, int Entry)>();
        for (var i = 0; i < Entries; i++)
        {
            var length = lengths[i]; if (length == 0) continue; var word = free[length]; if (length < 32 && word >> length != 0) throw new InvalidDataException("A code book is damaged.");
            var code = 0u; for (var bit = 0; bit < length; bit++) if ((word >> bit & 1) != 0) code |= 1u << length - 1 - bit;
            if (used == 1) for (var at = 0; at < fast.Length; at++) fast[at] = i << 6 | length;
            else if (length <= Fast) for (var at = (int)code; at < fast.Length; at += 1 << length) fast[at] = i << 6 | length; else slowList.Add((code, length, i));
            for (var j = length; j > 0; j--) { if ((free[j] & 1) != 0) { free[j] = j == 1 ? free[j] + 1 : free[j - 1] << 1; break; } free[j]++; }
            for (var j = length + 1; j < 33 && free[j] >> 1 == word; j++) { word = free[j]; free[j] = free[j - 1] << 1; }
        }
        slow = [.. slowList];
        if (r.Flag())
        {
            float low = Real(r.Read(32)), step = Real(r.Read(32)); var bits = (int)r.Read(4) + 1; var sum = r.Flag(); var count = 1; while (Power(count + 1, Dimensions) <= Entries) count++;
            var steps = new float[count]; for (var i = 0; i < count; i++) steps[i] = r.Read(bits); values = new float[Entries * Dimensions];
            for (var i = 0; i < Entries; i++) { var last = 0f; long divide = 1; for (var d = 0; d < Dimensions; d++) { var v = steps[i / divide % count] * step + low + last; values[i * Dimensions + d] = v; if (sum) last = v; divide *= count; } }
        }
        if (r.Ended) throw new InvalidDataException("A code book is damaged.");
    }
    static long Power(long value, int times) { long result = 1; while (times-- > 0) { result *= value; if (result > int.MaxValue) break; } return result; }
    static float Real(uint x) { double m = x & 0x1FFFFF; if ((x & 0x80000000) != 0) m = -m; return (float)(m * Math.Pow(2, (int)((x & 0x7FE00000) >> 21) - 788)); }
    internal static int Log(int value) { var bits = 0; while (value > 0) { bits++; value >>= 1; } return bits; }
    // The next entry number, or -1 at the end of the packet.
    internal int Next(ref Bits r)
    {
        var word = r.Peek(32); var hit = fast[word & (1 << Fast) - 1]; if (hit != 0) { r.Skip(hit & 63); return r.Ended ? -1 : hit >> 6; }
        foreach (var (code, length, entry) in slow) if ((length == 32 ? word : word & (1u << length) - 1) == code) { r.Skip(length); return r.Ended ? -1 : entry; }
        r.Skip(int.MaxValue / 2); return -1;
    }
    internal ReadOnlySpan<float> Values(int entry) => values.AsSpan(entry * Dimensions, Dimensions);
    internal bool HasValues => values is not null;
}

sealed class Vorbis
{
    sealed record Floor(int[] Partitions, int[] Dimensions, int[] SubBits, int[] Master, int[][] Books, int Multiplier, int[] X, int[] Order, int[] Low, int[] High);
    sealed record Residue(int Type, int Begin, int End, int Size, int Classes, int ClassBook, int[,] Books);
    sealed record Mapping(int[] Magnitude, int[] Angle, int[] Mux, int[] Floors, int[] Residues);
    readonly ReadOnlyMemory<byte> data; readonly int channels, rate, total, first; readonly int[] sizes; readonly CodeBook[] books; readonly Floor[] floors; readonly Residue[] residues; readonly Mapping[] mappings; readonly (bool Long, int Mapping)[] modes; readonly bool shortened; readonly int modeBits;

    internal Vorbis(ReadOnlySpan<byte> format, ReadOnlyMemory<byte> data, int channels, int rate)
    {
        const int at = 0x18; this.data = data; this.channels = channels; this.rate = rate; total = WwiseSound.I32(format, at); var signal = WwiseSound.I32(format, at + 4);
        // These four marks name files whose packets keep the full Vorbis packet header.
        shortened = signal is not (0x4A or 0x4B or 0x69 or 0x70); var setup = WwiseSound.I32(format, at + 0x10); first = WwiseSound.I32(format, at + 0x14); sizes = [1 << format[at + 0x28], 1 << format[at + 0x29]];
        if (sizes[0] is < 64 or > 8192 || sizes[1] < sizes[0] || sizes[1] > 8192 || total <= 0 || setup < 0 || first < 0 || first >= data.Length) throw new InvalidDataException("The sound's header is damaged.");
        var r = new Bits(Packet(setup, out _)); books = new CodeBook[r.Read(8) + 1]; for (var i = 0; i < books.Length; i++) books[i] = CodeBook.FromLibrary((int)r.Read(10));
        floors = new Floor[r.Read(6) + 1]; for (var i = 0; i < floors.Length; i++) floors[i] = ReadFloor(ref r);
        residues = new Residue[r.Read(6) + 1];
        for (var i = 0; i < residues.Length; i++)
        {
            int type = (int)r.Read(2), begin = (int)r.Read(24), end = (int)r.Read(24), size = (int)r.Read(24) + 1, classes = (int)r.Read(6) + 1, book = Book(r.Read(8)); var cascade = new int[classes]; var use = new int[classes, 8];
            for (var c = 0; c < classes; c++) { cascade[c] = (int)r.Read(3); if (r.Flag()) cascade[c] |= (int)r.Read(5) << 3; }
            for (var c = 0; c < classes; c++) for (var pass = 0; pass < 8; pass++) use[c, pass] = (cascade[c] >> pass & 1) != 0 ? Book(r.Read(8)) : -1;
            if (type > 2 || end < begin) throw new InvalidDataException("The sound's header is damaged."); residues[i] = new(type, begin, end, size, classes, book, use);
        }
        mappings = new Mapping[r.Read(6) + 1];
        for (var i = 0; i < mappings.Length; i++)
        {
            var parts = r.Flag() ? (int)r.Read(4) + 1 : 1; var pairs = r.Flag() ? (int)r.Read(8) + 1 : 0; int[] magnitude = new int[pairs], angle = new int[pairs]; var bits = CodeBook.Log(channels - 1);
            for (var p = 0; p < pairs; p++) { magnitude[p] = (int)r.Read(bits); angle[p] = (int)r.Read(bits); if (magnitude[p] == angle[p] || magnitude[p] >= channels || angle[p] >= channels) throw new InvalidDataException("The sound's header is damaged."); }
            if (r.Read(2) != 0) throw new InvalidDataException("The sound's header is damaged."); var mux = new int[channels]; if (parts > 1) for (var c = 0; c < channels; c++) mux[c] = (int)r.Read(4);
            int[] floor = new int[parts], residue = new int[parts]; for (var p = 0; p < parts; p++) { r.Read(8); floor[p] = (int)r.Read(8); residue[p] = (int)r.Read(8); if (floor[p] >= floors.Length || residue[p] >= residues.Length) throw new InvalidDataException("The sound's header is damaged."); }
            mappings[i] = new(magnitude, angle, mux, floor, residue);
        }
        modes = new (bool, int)[r.Read(6) + 1]; for (var i = 0; i < modes.Length; i++) { modes[i] = (r.Flag(), (int)r.Read(8)); if (modes[i].Mapping >= mappings.Length) throw new InvalidDataException("The sound's header is damaged."); }
        modeBits = CodeBook.Log(modes.Length - 1); if (r.Ended) throw new InvalidDataException("The sound's header is cut off.");
    }
    int Book(uint number) => number < books.Length ? (int)number : throw new InvalidDataException("The sound's header is damaged.");
    ReadOnlyMemory<byte> Packet(int at, out int next)
    {
        if (at + 2 > data.Length) throw new InvalidDataException("The sound is cut off."); var size = WwiseSound.U16(data.Span, at); next = at + 2 + size; return next <= data.Length ? data.Slice(at + 2, size) : throw new InvalidDataException("The sound is cut off.");
    }
    Floor ReadFloor(ref Bits r)
    {
        var partitions = new int[r.Read(5)]; for (var i = 0; i < partitions.Length; i++) partitions[i] = (int)r.Read(4); var classes = partitions.Length == 0 ? 0 : partitions.Max() + 1;
        int[] dimensions = new int[classes], bits = new int[classes], master = new int[classes]; var sub = new int[classes][];
        for (var c = 0; c < classes; c++) { dimensions[c] = (int)r.Read(3) + 1; bits[c] = (int)r.Read(2); if (bits[c] > 0) master[c] = Book(r.Read(8)); sub[c] = new int[1 << bits[c]]; for (var k = 0; k < sub[c].Length; k++) { var book = (int)r.Read(8) - 1; sub[c][k] = book < 0 ? -1 : Book((uint)book); } }
        var multiplier = (int)r.Read(2) + 1; var range = (int)r.Read(4); var x = new List<int> { 0, 1 << range }; foreach (var c in partitions) for (var k = 0; k < dimensions[c]; k++) x.Add((int)r.Read(range));
        int[] low = new int[x.Count], high = new int[x.Count]; high[0] = 1; if (x.Distinct().Count() != x.Count) throw new InvalidDataException("The sound's header is damaged.");
        for (var i = 2; i < x.Count; i++) { low[i] = 0; high[i] = 1; for (var j = 0; j < i; j++) { if (x[j] < x[i] && x[j] > x[low[i]]) low[i] = j; if (x[j] > x[i] && x[j] < x[high[i]]) high[i] = j; } }
        return new(partitions, dimensions, bits, master, sub, multiplier, [.. x], [.. Enumerable.Range(0, x.Count).OrderBy(i => x[i])], low, high);
    }

    internal Sound Decode(int most)
    {
        if (total > most) throw new InvalidDataException("The sound is too long."); var output = new float[checked(total * channels)]; var written = 0; float[][]? before = null; int beforeFrom = 0; var beforeLong = false; var started = false;
        for (var at = first; at + 2 <= data.Length && written < total;)
        {
            var packet = Packet(at, out at); if (packet.IsEmpty) continue; var r = new Bits(packet); if (!shortened && r.Flag()) continue; var mode = (int)r.Read(modeBits); if (mode >= modes.Length) throw new InvalidDataException("The sound is damaged.");
            var isLong = modes[mode].Long; var n = sizes[isLong ? 1 : 0]; bool leftLong = isLong && beforeLong, rightLong = false;
            if (isLong)
            {
                if (!shortened) { leftLong = r.Flag(); rightLong = r.Flag(); }
                else if (at + 2 <= data.Length && Packet(at, out _) is { IsEmpty: false } following) { var peek = new Bits(following); var next = (int)peek.Read(modeBits); rightLong = next < modes.Length && modes[next].Long; }
            }
            var block = Block(ref r, n, mappings[modes[mode].Mapping]);
            int small = sizes[0], leftFrom = isLong && !leftLong ? (n - small) / 4 : 0, leftSize = isLong && !leftLong ? small / 2 : n / 2, rightFrom = isLong && !rightLong ? (3 * n - small) / 4 : n / 2, from = started ? leftFrom : n / 2;
            var slope = started ? Slope(leftSize) : null;
            for (var c = 0; c < channels; c++)
            {
                var now = block[c];
                if (started)
                {
                    var prev = before![c];
                    for (var i = 0; i < leftSize; i++) now[leftFrom + i] = now[leftFrom + i] * slope![i] + (beforeFrom + i < prev.Length ? prev[beforeFrom + i] * slope![leftSize - 1 - i] : 0);
                }
                for (var i = from; i < rightFrom && written + i - from < total; i++) output[(written + i - from) * channels + c] = now[i];
            }
            written = Math.Min(total, written + rightFrom - from); before = block; beforeFrom = rightFrom; beforeLong = isLong; started = true;
        }
        if (!started) throw new InvalidDataException("The sound is empty."); return new(written == total ? output : output[..(written * channels)], channels, rate);
    }
    static readonly ConcurrentDictionary<int, float[]> slopes = new();
    static float[] Slope(int size) => slopes.GetOrAdd(size, static s =>
    {
        var arr = new float[s];
        for (var k = 0; k < s; k++) { var a = Math.Sin((k + .5) / s * Math.PI / 2); arr[k] = (float)Math.Sin(Math.PI / 2 * a * a); }
        return arr;
    });
    static readonly int[] ranges = [256, 128, 86, 64];
    float[][] Block(ref Bits r, int n, Mapping mapping)
    {
        var heights = new int[channels][];
        for (var c = 0; c < channels; c++) heights[c] = ReadHeights(ref r, floors[mapping.Floors[mapping.Mux[c]]])!;
        var spectrum = new float[channels][]; for (var c = 0; c < channels; c++) spectrum[c] = new float[n / 2]; var silent = heights.Select(h => h is null).ToArray();
        for (var p = 0; p < mapping.Magnitude.Length; p++) if (!silent[mapping.Magnitude[p]] || !silent[mapping.Angle[p]]) silent[mapping.Magnitude[p]] = silent[mapping.Angle[p]] = false;
        for (var part = 0; part < mapping.Residues.Length; part++)
        {
            var mine = Enumerable.Range(0, channels).Where(c => mapping.Mux[c] == part).ToArray(); if (mine.Length > 0) ReadResidue(ref r, residues[mapping.Residues[part]], [.. mine.Select(c => spectrum[c])], [.. mine.Select(c => silent[c])], n / 2);
        }
        for (var p = mapping.Magnitude.Length - 1; p >= 0; p--)
        {
            var ms = spectrum[mapping.Magnitude[p]]; var an = spectrum[mapping.Angle[p]];
            for (var i = 0; i < ms.Length; i++) { float m = ms[i], a = an[i]; if (m > 0) { if (a > 0) an[i] = m - a; else { an[i] = m; ms[i] = m + a; } } else if (a > 0) an[i] = m + a; else { an[i] = m; ms[i] = m - a; } }
        }
        var result = new float[channels][];
        for (var c = 0; c < channels; c++) if (heights[c] is { } h) { Draw(floors[mapping.Floors[mapping.Mux[c]]], h, spectrum[c]); result[c] = Transform.Of(n).Inverse(spectrum[c]); } else result[c] = new float[n];
        return result;
    }
    // The packed heights of the noise floor, or null when this channel is silent.
    int[]? ReadHeights(ref Bits r, Floor floor)
    {
        if (!r.Flag()) return null; var y = new int[floor.X.Length]; var range = ranges[floor.Multiplier - 1]; var bits = CodeBook.Log(range - 1); y[0] = (int)r.Read(bits); y[1] = (int)r.Read(bits); var at = 2;
        foreach (var c in floor.Partitions)
        {
            var chosen = floor.SubBits[c] > 0 ? books[floor.Master[c]].Next(ref r) : 0; if (chosen < 0) return null;
            for (var k = 0; k < floor.Dimensions[c]; k++) { var book = floor.Books[c][chosen & (1 << floor.SubBits[c]) - 1]; chosen >>= floor.SubBits[c]; var value = book < 0 ? 0 : books[book].Next(ref r); if (value < 0) return null; y[at++] = value; }
        }
        return r.Ended ? null : y;
    }
    static int Point(int x0, int y0, int x1, int y1, int x) { var dy = y1 - y0; var off = Math.Abs(dy) * (x - x0) / (x1 - x0); return dy < 0 ? y0 - off : y0 + off; }
    // Loudness steps of the floor: 256 even steps in decibels up to 1.
    static readonly float[] loudness = [.. Enumerable.Range(0, 256).Select(i => (float)Math.Pow(10, -7 + 7 * (i + 1) / 256d))];
    static void Draw(Floor floor, int[] packed, float[] spectrum)
    {
        var range = ranges[floor.Multiplier - 1]; var y = (int[])packed.Clone(); var used = new bool[y.Length]; used[0] = used[1] = true;
        for (var i = 2; i < y.Length; i++)
        {
            int low = floor.Low[i], high = floor.High[i], guess = Point(floor.X[low], y[low], floor.X[high], y[high], floor.X[i]), value = packed[i], above = range - guess, room = Math.Min(above, guess) * 2;
            if (value == 0) { y[i] = guess; continue; }
            used[low] = used[high] = used[i] = true;
            y[i] = value >= room ? above > guess ? value - guess + guess : guess - value + above - 1 : (value & 1) != 0 ? guess - (value + 1) / 2 : guess + value / 2;
        }
        int fromX = 0, fromY = Math.Clamp(y[0] * floor.Multiplier, 0, 255);
        foreach (var i in floor.Order.Skip(1)) if (used[i]) { var toY = Math.Clamp(y[i] * floor.Multiplier, 0, 255); Line(fromX, fromY, floor.X[i], toY, spectrum); fromX = floor.X[i]; fromY = toY; }
        for (var x = fromX; x < spectrum.Length; x++) spectrum[x] *= loudness[fromY];
    }
    static void Line(int x0, int y0, int x1, int y1, float[] spectrum)
    {
        int dy = y1 - y0, wide = x1 - x0, step = dy / wide, sign = dy < 0 ? step - 1 : step + 1, rest = Math.Abs(dy) - Math.Abs(step) * wide, y = y0, error = 0;
        for (var x = x0; x < x1 && x < spectrum.Length; x++) { if (x > x0) { error += rest; if (error >= wide) { error -= wide; y += sign; } else y += step; } spectrum[x] *= loudness[y]; }
    }
    void ReadResidue(ref Bits r, Residue residue, float[][] vectors, bool[] silent, int half)
    {
        var joined = residue.Type == 2; if (joined && silent.All(s => s)) return; var lanes = joined ? 1 : vectors.Length; var limit = joined ? half * vectors.Length : half; int begin = Math.Min(residue.Begin, limit), end = Math.Min(residue.End, limit); var book = books[residue.ClassBook];
        var parts = (end - begin) / residue.Size; if (parts <= 0) return; var classes = new int[lanes, parts + book.Dimensions];
        for (var pass = 0; pass < 8; pass++)
            for (var part = 0; part < parts;)
            {
                if (pass == 0) for (var lane = 0; lane < lanes; lane++) if (joined || !silent[lane]) { var word = book.Next(ref r); if (word < 0) return; for (var k = book.Dimensions - 1; k >= 0; k--) { classes[lane, part + k] = word % residue.Classes; word /= residue.Classes; } }
                for (var k = 0; k < book.Dimensions && part < parts; k++, part++)
                    for (var lane = 0; lane < lanes; lane++)
                    {
                        if (!joined && silent[lane]) continue; var use = residue.Books[classes[lane, part], pass]; if (use < 0) continue; var values = books[use]; if (!values.HasValues) throw new InvalidDataException("The sound is damaged."); var at = begin + part * residue.Size;
                        if (residue.Type == 0) { var step = residue.Size / values.Dimensions; for (var i = 0; i < step; i++) { var entry = values.Next(ref r); if (entry < 0) return; var v = values.Values(entry); for (var d = 0; d < v.Length; d++) vectors[lane][at + i + d * step] += v[d]; } }
                        else for (var i = 0; i < residue.Size;) { var entry = values.Next(ref r); if (entry < 0) return; var v = values.Values(entry); for (var d = 0; d < v.Length && i < residue.Size; d++, i++) if (joined) vectors[(at + i) % vectors.Length][(at + i) / vectors.Length] += v[d]; else vectors[lane][at + i] += v[d]; }
                    }
            }
    }
}

// The inverse transform of a block of n samples, through one complex Fourier transform of the same length.
sealed class Transform
{
    static readonly Dictionary<int, Transform> made = [];
    readonly int n; readonly double[] beforeRe, beforeIm, afterRe, afterIm, turnRe, turnIm; readonly int[] order;
    internal static Transform Of(int n) { lock (made) return made.TryGetValue(n, out var t) ? t : made[n] = new(n); }
    Transform(int n)
    {
        this.n = n; var half = n / 2; var shift = .5 + half / 2d; (beforeRe, beforeIm) = Turns(half, k => Math.PI * shift * k / half); (afterRe, afterIm) = Turns(n, i => Math.PI * (i + shift) / (2 * half)); (turnRe, turnIm) = Turns(half, k => 2 * Math.PI * k / n);
        order = new int[n]; for (int i = 1, j = 0; i < n; i++) { var bit = n >> 1; for (; (j & bit) != 0; bit >>= 1) j ^= bit; j ^= bit; order[i] = j; }
    }
    static (double[], double[]) Turns(int count, Func<int, double> angle) => ([.. Enumerable.Range(0, count).Select(i => Math.Cos(angle(i)))], [.. Enumerable.Range(0, count).Select(i => Math.Sin(angle(i)))]);
    internal float[] Inverse(float[] spectrum)
    {
        var pool = ArrayPool<double>.Shared;
        var re = pool.Rent(n);
        var im = pool.Rent(n);
        try
        {
            Array.Clear(re, 0, n);
            Array.Clear(im, 0, n);
            for (var k = 0; k < spectrum.Length; k++) { var o = order[k]; re[o] = spectrum[k] * beforeRe[k]; im[o] = spectrum[k] * beforeIm[k]; }
            for (var size = 2; size <= n; size *= 2)
            {
                int half = size / 2, step = n / size;
                for (var from = 0; from < n; from += size) for (int i = from, t = 0; i < from + half; i++, t += step)
                { double xr = re[i + half] * turnRe[t] - im[i + half] * turnIm[t], xi = re[i + half] * turnIm[t] + im[i + half] * turnRe[t]; re[i + half] = re[i] - xr; im[i + half] = im[i] - xi; re[i] += xr; im[i] += xi; }
            }
            var output = new float[n]; for (var i = 0; i < n; i++) output[i] = (float)(re[i] * afterRe[i] - im[i] * afterIm[i]); return output;
        }
        finally
        {
            pool.Return(re);
            pool.Return(im);
        }
    }
}
