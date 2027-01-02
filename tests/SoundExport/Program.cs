// The sound exporter without a game: a hand-built archive, a hand-built Wwise sound with one tone, mixing and the event list of a bank.
// Usage: SoundExport <new-results-folder>
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

if (args.Length != 1 || Directory.Exists(args[0])) { Console.Error.WriteLine("Usage: SoundExport <new-results-folder>"); return 2; }
var root = Path.GetFullPath(args[0]); Directory.CreateDirectory(root); var checks = new List<string>(); var failures = 0;
void Check(string name, bool passed) { checks.Add((passed ? "pass  " : "FAIL  ") + name); if (!passed) failures++; Console.WriteLine(checks[^1]); }
bool Refused(Action action) { try { action(); return false; } catch (InvalidDataException) { return true; } }

// ---- archive
var made = Archive.Make(out var plain, out var packed); var path = Path.Combine(root, "made-up.pak"); File.WriteAllBytes(path, made);
using (var pak = new PakEntries(path))
{
    var entries = pak.Walk().ToArray();
    Check("Every entry is found by its own header, also after padding", entries.Length == 6 && entries[2].Encrypted && entries.Count(e => e.Encrypted) == 1);
    Check("A header read a byte too early is not taken for an entry", entries[4].Size == 60 && entries[5].Size == 30_000 && pak.At(entries[4].Offset - 1) is { Size: 60 << 8 });
    Check("The entries of an earlier walk are found again by their places", pak.Walk(entries.Select(e => e.Offset)).Zip(entries).All(p => (p.First.Offset, p.First.Data, p.First.Size, p.First.Method, p.First.Encrypted) == (p.Second.Offset, p.Second.Data, p.Second.Size, p.Second.Method, p.Second.Encrypted)) && Refused(() => pak.Walk([entries[0].Offset + 1]).ToArray()));
    Check("A plain entry is read back", pak.Content(entries[0], Unpack).AsSpan().SequenceEqual(plain));
    Check("A packed entry is unpacked block by block", pak.Content(entries[1], Unpack).AsSpan().SequenceEqual(packed) && pak.Content(entries[1], Unpack, 1).AsSpan().SequenceEqual(packed.AsSpan(0, Archive.Block)));
    Check("Head reads only the requested prefix for plain entries and first block for packed", pak.Head(entries[0], Unpack, 16).AsSpan().SequenceEqual(plain.AsSpan(0, 16)) && pak.Head(entries[1], Unpack, 16).AsSpan().SequenceEqual(packed.AsSpan(0, Archive.Block)));
    Check("An encrypted entry is never opened", Refused(() => pak.Content(entries[2], Unpack)));
}
var listing = (byte[])made.Clone(); var names = listing.AsSpan(listing.Length - 160); names.Clear(); "Oodle"u8.CopyTo(names[32..]); File.WriteAllBytes(path + "1", listing);
using (var pak = new PakEntries(path + "1")) { var entries = pak.Walk().ToArray(); Check("An archive that lists 'not packed' first is read the same", entries.Length == 6 && pak.Content(entries[1], Unpack).AsSpan().SequenceEqual(packed)); }
var broken = (byte[])made.Clone(); BinaryPrimitives.WriteInt32LittleEndian(broken.AsSpan(broken.Length - 221 + 21), 12); File.WriteAllBytes(path + "2", broken);
Check("An archive of another format is refused", Refused(() => new PakEntries(path + "2").Dispose()));
File.WriteAllBytes(path + "3", made[..100]); Check("A cut archive is refused", Refused(() => new PakEntries(path + "3").Dispose()));
static byte[] Unpack(byte[] bytes, int size, string method) => method == "Oodle" ? [.. bytes.Select(b => (byte)(b ^ 0x5A))] : throw new InvalidDataException(method);

// ---- loose sounds, known by their size and their neighbours
var group = Enumerable.Range(0, 12).ToDictionary(i => $"{900 + i}", i => 5000L + i * 37); group["10"] = group["9"] = 7777; List<(int, long)> spots = [(3, 5000), (9000, 5037), .. group.Where(s => s.Key.Length == 3).Select((s, i) => (4000 + i * 3, s.Value)), (4037, 7777), (4041, 7777), (30_000, 7777)];
var match = SizeMatch.Find(group, spots, 60_000); Check("Loose sounds are found beside others of their gun, wherever else their size occurs", match.Count == 14 && match["900"] == 2 && match["901"] == 3 && match["911"] == 13);
Check("Two sounds of one size lie in the order of their names", match["10"] == 14 && match["9"] == 15);
Check("A size that is a byte off finds nothing", Enumerable.Range(1, 30).SelectMany(d => new[] { d, -d }).All(d => SizeMatch.Find(group.ToDictionary(s => s.Key, s => s.Value + d), spots, 60_000).Count == 0));
Check("Where one fits too many, none is taken", SizeMatch.Find(group, [.. spots, (4043, 7777)], 60_000) is { Count: 12 } fewer && !fewer.ContainsKey("9") && !fewer.ContainsKey("10"));
Check("A few neighbours are not enough", SizeMatch.Find(group, [.. spots.Where(s => s.Item1 is >= 4000 and < 4014)], 60_000).Count == 0 && SizeMatch.Find(group, [], 60_000).Count == 0 && SizeMatch.Needed(.1, 100) == 5 && SizeMatch.Needed(6, 5000) > 15);

// ---- decoder: blocks with a single spectral line, compared with the transform written out from the specification
const int n = 256, line = 21, packets = 9; var (file, height) = Tone.Make(n, line, packets); var tone = WwiseSound.Decode(file);
var expected = new double[n / 2 * (packets - 1)]; double Wave(int i) => height * Math.Cos(2 * Math.PI / n * (i + .5 + n / 4d) * (line + .5)); double Slope(int i) => Math.Sin(Math.PI / 2 * Math.Pow(Math.Sin((i + .5) / n * Math.PI), 2));
for (var t = 0; t < expected.Length; t++) { var i = t % (n / 2); expected[t] = Wave(n / 2 + i) * Slope(n / 2 - 1 - i) + Wave(i) * Slope(i); }
Check("A one-line sound decodes to the wave the specification gives", tone.Channels == 1 && tone.Rate == 48_000 && tone.Frames == expected.Length && height != 0 && expected.Zip(tone.Samples).All(p => Math.Abs(p.First - p.Second) < 1e-4 * Math.Max(1, Math.Abs(height))));
var parallelDecoded = new float[8][];
Parallel.For(0, parallelDecoded.Length, i => parallelDecoded[i] = WwiseSound.Decode(file).Samples);
Check("Parallel decoding with shared codebooks and pooled FFT buffers is bit-identical", parallelDecoded.All(s => s.AsSpan().SequenceEqual(tone.Samples)));
Check("A cut sound is refused, not read past its end", Refused(() => WwiseSound.Decode(file.AsMemory(0, file.Length - 40))));
var changed = (byte[])file.Clone(); BinaryPrimitives.WriteUInt16LittleEndian(changed.AsSpan(20), 0x3039); Check("Another codec is refused", Refused(() => WwiseSound.Decode(changed)));
var damaged = 0; var random = new Random(5); for (var i = 0; i < 300; i++) { var copy = (byte[])file.Clone(); for (var k = 0; k < 3; k++) copy[random.Next(20, copy.Length)] = (byte)random.Next(256); try { WwiseSound.Decode(copy); } catch (InvalidDataException) { } catch (Exception e) { damaged++; Console.WriteLine(e.GetType().Name); } }
Check("Damaged sounds end in a plain refusal", damaged == 0);

// ---- mixing
var click = new Sound([1, .5f, 0, 0], 1, 48_000); var pair = new Sound([.25f, -.25f, .25f, -.25f], 2, 48_000); var mix = SoundMix.Mix([(click, 1, 0, 0), (pair, 2, .001, 0)]);
Check("Layers start at their delay and keep their level", mix.Channels == 2 && mix.Frames == 50 && mix.Samples[0] == 1 && mix.Samples[1] == 1 && mix.Samples[96] == .5f && mix.Samples[97] == -.5f);
var octave = SoundMix.Mix([(new([.. Enumerable.Range(0, 4800).Select(i => (float)Math.Sin(i * .05))], 1, 48_000), 1, 0, 1200)]);
Check("Pitch by 1200 cents halves the length", Math.Abs(octave.Frames - 2400) <= 1 && Math.Abs(octave.Samples[100] - Math.Sin(200 * .05)) < .001);
Check("A level or delay out of range is refused", Refused(() => SoundMix.Mix([(click, 100, 0, 0)])) && Refused(() => SoundMix.Mix([(click, 1, -1, 0)])) && Refused(() => SoundMix.Mix([(click, double.NaN, 0, 0)])));
Check("A sound that plays once loses its silent end, one that repeats keeps its length", SoundMix.Mix([(click, 1, 0, 0)]).Frames == 2 && SoundMix.Mix([(click, 1, 0, 0)], true) is { Frames: 4 } round && round.Samples[1] == .5f && round.Samples[3] == 0);
var wave = SoundMix.Wave(pair); Check("A clip is written as float32", BinaryPrimitives.ReadInt16LittleEndian(wave.AsSpan(20)) == 3 && BinaryPrimitives.ReadInt32LittleEndian(wave.AsSpan(24)) == 48_000 && BinaryPrimitives.ReadInt32LittleEndian(wave.AsSpan(40)) == 16 && wave.Length == 60 && BinaryPrimitives.ReadSingleLittleEndian(wave.AsSpan(48)) == -.25f);
using var waveStream = new MemoryStream(); SoundMix.WriteWave(waveStream, pair);
Check("WriteWave produces byte-identical WAV output to Wave", waveStream.ToArray().AsSpan().SequenceEqual(wave));

// ---- bank
using var bank = new MemoryStream(); void Part(string name, byte[] body) { bank.Write(Encoding.ASCII.GetBytes(name)); bank.Write(BitConverter.GetBytes(body.Length)); bank.Write(body); }
byte[] Item(byte kind, uint id, int extra) => [kind, .. BitConverter.GetBytes(4 + extra), .. BitConverter.GetBytes(id), .. new byte[extra]];
Part("BKHD", new byte[12]); Part("HIRC", [.. BitConverter.GetBytes(4), .. Item(2, 7, 9), .. Item(4, 11, 5), .. Item(5, 12, 0), .. Item(4, 13, 1)]);
Check("The events of a bank are listed", SoundMix.EventIds(bank.ToArray()).SequenceEqual([11u, 13u])); Check("A cut bank does not fail", SoundMix.EventIds(bank.ToArray()[..40]).Count <= 2);

File.WriteAllText(Path.Combine(root, "checks.json"), JsonSerializer.Serialize(checks)); return failures == 0 ? 0 : 1;

static class Archive
{
    internal const int Block = 64;
    internal static byte[] Make(out byte[] plain, out byte[] packed)
    {
        plain = [.. Encoding.ASCII.GetBytes("BKHD"), .. Enumerable.Range(0, 90).Select(i => (byte)i)]; packed = [.. Enumerable.Range(0, 150).Select(i => (byte)(i * 7 + 1))]; using var file = new MemoryStream();
        void Entry(byte[] content, int method, bool encrypted)
        {
            var start = file.Position; var blocks = method == 0 ? [] : content.Chunk(Block).Select(b => b.Select(x => (byte)(x ^ 0x5A)).ToArray()).ToArray(); var size = method == 0 ? content.Length : blocks.Sum(b => b.Length);
            var w = new BinaryWriter(file); w.Write(0L); w.Write((long)size); w.Write((long)content.Length); w.Write(method); w.Write(SHA1.HashData(method == 0 ? content : [.. blocks.SelectMany(b => b)]));
            if (method > 0) { w.Write(blocks.Length); var at = 48L + 4 + blocks.Length * 16 + 5; foreach (var b in blocks) { w.Write(at); w.Write(at + b.Length); at += b.Length; } }
            w.Write((byte)(encrypted ? 1 : 0)); w.Write(method > 0 ? Block : 0); if (method == 0) w.Write(content); else foreach (var b in blocks) w.Write(b);
        }
        Entry(plain, 0, false); Entry(packed, 1, false); file.Write(new byte[37]); Entry(new byte[48], 0, true); file.Write(new byte[2000]); Entry([.. Encoding.ASCII.GetBytes("RIFF"), .. new byte[80]], 0, false);
        // After padding, a small sound whose hash ends in zero: read one byte too early, its header looks valid and 256 times as large.
        var trap = new byte[60]; for (var n = 0; SHA1.HashData(trap)[^1] != 0; n++) BinaryPrimitives.WriteInt32LittleEndian(trap.AsSpan(8), n);
        file.Write(new byte[9]); Entry(trap, 0, false); Entry([.. Enumerable.Range(0, 30_000).Select(i => (byte)(i * 31 + 7))], 0, false);
        var end = file.Position; var footer = new byte[221]; BinaryPrimitives.WriteUInt32LittleEndian(footer.AsSpan(17), 0x5A6F12E1); BinaryPrimitives.WriteInt32LittleEndian(footer.AsSpan(21), 11); BinaryPrimitives.WriteInt64LittleEndian(footer.AsSpan(25), end); "Oodle"u8.CopyTo(footer.AsSpan(61));
        file.Write(new byte[16]); file.Write(footer); return file.ToArray();
    }
}

// Writes a sound the way Wwise does: no Ogg container, a short setup packet that names library code books, then one packet for each block.
static class Tone
{
    sealed class Writer
    {
        readonly List<bool> bits = []; internal Writer Put(uint value, int count) { for (var i = 0; i < count; i++) bits.Add((value >> i & 1) != 0); return this; }
        internal byte[] Bytes() { var bytes = new byte[(bits.Count + 7) / 8]; for (var i = 0; i < bits.Count; i++) if (bits[i]) bytes[i / 8] |= (byte)(1 << i % 8); return bytes; }
    }
    // The code word of an entry, found by reading every short word.
    static (uint Word, int Length)? Code(CodeBook book, int entry)
    {
        for (uint word = 0; word < 1 << 16; word++) { var bits = new Bits(BitConverter.GetBytes(word)); if (book.Next(ref bits) == entry && bits.Position <= 16) return (word & (1u << bits.Position) - 1, bits.Position); }
        return null;
    }
    internal static (byte[] File, double Height) Make(int n, int line, int packets)
    {
        for (var id = 0; id < 590; id++)
        {
            var book = CodeBook.FromLibrary(id); if (!book.HasValues || book.Dimensions is not (1 or 2 or 4 or 8)) continue; int d = book.Dimensions, zero = -1, one = -1;
            for (var e = 0; e < book.Entries; e++) { var v = book.Values(e).ToArray(); if (v.All(x => x == 0)) zero = e; else if (v.Select((x, i) => x != 0 == (i == line % d)).All(x => x)) one = e; }
            if (zero < 0 || one < 0 || Code(book, zero) is not { } still || Code(book, one) is not { } loud || Code(book, 0) is not { } group) continue;
            var setup = new Writer().Put(0, 8).Put((uint)id, 10);                                                    // one code book, for groups and values
            setup.Put(0, 6).Put(0, 5).Put(0, 2).Put((uint)CodeBook.Log(n / 2) - 1, 4);                              // one floor with its two end points
            setup.Put(0, 6).Put(1, 2).Put(0, 24).Put((uint)n / 2, 24).Put((uint)d - 1, 24).Put(0, 6).Put(0, 8).Put(1, 3).Put(0, 1).Put(0, 8); // one residue, one class, one pass
            setup.Put(0, 6).Put(0, 1).Put(0, 1).Put(0, 2).Put(0, 8).Put(0, 8).Put(0, 8);                            // one mapping
            setup.Put(0, 6).Put(0, 1).Put(0, 8);                                                                     // one mode with short blocks
            var block = new Writer().Put(1, 1).Put(255, 8).Put(255, 8);
            for (var part = 0; part < n / 2 / d; part++) { if (part % d == 0) block.Put(group.Word, group.Length); var (word, length) = part == line / d ? loud : still; block.Put(word, length); }
            using var data = new MemoryStream(); void Packet(byte[] bytes) { data.Write(BitConverter.GetBytes((ushort)bytes.Length)); data.Write(bytes); }
            Packet(setup.Bytes()); var first = (int)data.Length; for (var i = 0; i < packets; i++) Packet(block.Bytes());
            var format = new byte[0x42]; var f = format.AsSpan(); BinaryPrimitives.WriteUInt16LittleEndian(f, 0xFFFF); BinaryPrimitives.WriteUInt16LittleEndian(f[2..], 1); BinaryPrimitives.WriteInt32LittleEndian(f[4..], 48_000);
            BinaryPrimitives.WriteInt32LittleEndian(f[0x18..], n / 2 * (packets - 1)); BinaryPrimitives.WriteInt32LittleEndian(f[0x28..], 0); BinaryPrimitives.WriteInt32LittleEndian(f[0x2C..], first); f[0x40] = f[0x41] = (byte)(CodeBook.Log(n) - 1);
            using var file = new MemoryStream(); var w = new BinaryWriter(file); w.Write("RIFF"u8); w.Write(4 + 8 + format.Length + 8 + (int)data.Length); w.Write("WAVEfmt "u8); w.Write(format.Length); w.Write(format); w.Write("data"u8); w.Write((int)data.Length); w.Write(data.ToArray());
            return (file.ToArray(), book.Values(one)[line % d]);
        }
        throw new InvalidOperationException("No code book of the library has the entries this test needs.");
    }
}
