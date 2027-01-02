using System.Buffers.Binary;
using System.Runtime.InteropServices;

// The parts of an export that need no game reader: mixing the layers of a clip, writing it, and listing the events of a sound bank.
static class SoundMix
{
    const int Rate = 48_000;
    // Layers at 48 kHz, each with its level, start and pitch. One layer in stereo makes the clip stereo; a mono layer is on both sides.
    // whole: a sound that repeats keeps its silent end, which is part of its length.
    internal static Sound Mix((Sound Sound, double Gain, double Delay, double Cents)[] layers, bool whole = false)
    {
        var channels = layers.Any(l => l.Sound.Channels > 1) ? 2 : 1; var frames = 0L; var plan = new List<(Sound Sound, float Gain, long Start, double Step, long Count)>();
        foreach (var (sound, gain, delay, cents) in layers)
        {
            if (!double.IsFinite(gain) || gain is < 0 or > 64 || !double.IsFinite(delay) || delay is < 0 or > 30 || !double.IsFinite(cents) || Math.Abs(cents) > 4800) throw new InvalidDataException("A layer's level, start or pitch is not valid.");
            var step = sound.Rate / (double)Rate * Math.Pow(2, cents / 1200); var start = (long)Math.Round(delay * Rate); var count = (long)Math.Ceiling(sound.Frames / step); plan.Add((sound, (float)gain, start, step, count)); frames = Math.Max(frames, start + count);
        }
        if (frames > Rate * 120L) throw new InvalidDataException("A clip is too long."); var output = new float[frames * channels];
        foreach (var (sound, gain, start, step, count) in plan)
        {
            var s = sound.Samples; var n = sound.Channels;
            if (step == 1)
            {
                if (channels == n)
                {
                    var dstBase = start * channels;
                    var totalSamples = count * channels;
                    for (long k = 0; k < totalSamples; k++) output[dstBase + k] += s[k] * gain;
                }
                else
                {
                    for (var c = 0; c < channels; c++)
                    {
                        var from = Math.Min(c, n - 1);
                        for (long i = 0; i < count; i++) output[(start + i) * channels + c] += s[i * n + from] * gain;
                    }
                }
            }
            else
            {
                var soundFrames = sound.Frames;
                for (var c = 0; c < channels; c++)
                {
                    var from = Math.Min(c, n - 1);
                    for (long i = 0; i < count; i++)
                    {
                        var at = i * step; var k = (int)at; var t = (float)(at - k);
                        float a = At(k - 1), b = At(k), d = At(k + 1), e = At(k + 2);
                        var v = b + .5f * t * (d - a + t * (2 * a - 5 * b + 4 * d - e + t * (3 * (b - d) + e - a)));
                        output[(start + i) * channels + c] += v * gain;
                        float At(int f) => f >= 0 && f < soundFrames ? s[f * n + from] : 0;
                    }
                }
            }
        }
        // The silent end of a sound that plays once is not kept.
        var end = output.Length; while (!whole && end > channels && Math.Abs(output[end - 1]) < 1e-5f) end--; end = (end + channels - 1) / channels * channels;
        return new(end == output.Length ? output : output[..end], channels, Rate);
    }
    static void WriteHeader(Span<byte> b, Sound sound)
    {
        var dataBytes = sound.Samples.Length * 4;
        "RIFF"u8.CopyTo(b); BinaryPrimitives.WriteInt32LittleEndian(b[4..], 36 + dataBytes); "WAVEfmt "u8.CopyTo(b[8..]); BinaryPrimitives.WriteInt32LittleEndian(b[16..], 16); BinaryPrimitives.WriteInt16LittleEndian(b[20..], 3);
        BinaryPrimitives.WriteInt16LittleEndian(b[22..], (short)sound.Channels); BinaryPrimitives.WriteInt32LittleEndian(b[24..], sound.Rate); BinaryPrimitives.WriteInt32LittleEndian(b[28..], sound.Rate * sound.Channels * 4); BinaryPrimitives.WriteInt16LittleEndian(b[32..], (short)(sound.Channels * 4)); BinaryPrimitives.WriteInt16LittleEndian(b[34..], 32);
        "data"u8.CopyTo(b[36..]); BinaryPrimitives.WriteInt32LittleEndian(b[40..], dataBytes);
    }
    internal static byte[] Wave(Sound sound)
    {
        var bytes = new byte[44 + sound.Samples.Length * 4]; var b = bytes.AsSpan();
        WriteHeader(b, sound);
        if (BitConverter.IsLittleEndian) MemoryMarshal.AsBytes(sound.Samples.AsSpan()).CopyTo(b[44..]);
        else for (var i = 0; i < sound.Samples.Length; i++) BinaryPrimitives.WriteSingleLittleEndian(b[(44 + i * 4)..], sound.Samples[i]);
        return bytes;
    }
    internal static void WriteWave(Stream stream, Sound sound)
    {
        if (!BitConverter.IsLittleEndian) { stream.Write(Wave(sound)); return; }
        Span<byte> header = stackalloc byte[44];
        WriteHeader(header, sound);
        stream.Write(header);
        stream.Write(MemoryMarshal.AsBytes(sound.Samples.AsSpan()));
    }
    // The ids of the events a bank holds: its objects of type 4.
    internal static List<uint> EventIds(byte[] bank)
    {
        var ids = new List<uint>();
        for (long at = 0; at + 8 <= bank.Length;)
        {
            var size = BinaryPrimitives.ReadUInt32LittleEndian(bank.AsSpan((int)at + 4)); var end = Math.Min(bank.Length, at + 8 + size);
            if (bank.AsSpan((int)at, 4).SequenceEqual("HIRC"u8))
                for (var p = at + 12; p + 9 <= end; p += 5 + BinaryPrimitives.ReadUInt32LittleEndian(bank.AsSpan((int)p + 1))) if (bank[p] == 4) ids.Add(BinaryPrimitives.ReadUInt32LittleEndian(bank.AsSpan((int)p + 5)));
            at = at + 8 + size;
        }
        return ids;
    }
}
