/// <summary>A picture of six faces as a DDS file (the DX10 kind). The game keeps size after size, each with its six faces; the file wants face after face.
/// Some give the height of one face, others that of all six on top of each other. A flat picture with a wide range of light is kept the same way, as one face.</summary>
static class CubePicture
{
    public sealed record Mip(int Width, int Height, byte[] Data);
    // What the file calls the format, and the bytes of one block of 4 x 4 pixels or of one pixel.
    static (uint Code, int Bytes, bool Blocks)? Format(string name) => name switch
    {
        "PF_FloatRGBA" => (10, 8, false), "PF_B8G8R8A8" => (87, 4, false), "PF_R8G8B8A8" => (28, 4, false), "PF_FloatR11G11B10" or "PF_FloatRGB" => (26, 4, false),
        "PF_DXT1" => (71, 8, true), "PF_DXT3" => (74, 16, true), "PF_DXT5" => (77, 16, true), "PF_BC6H" => (95, 16, true), "PF_BC7" => (98, 16, true), _ => null
    };
    static int FaceBytes((uint Code, int Bytes, bool Blocks) format, int side, int high) => format.Blocks ? (side + 3) / 4 * ((high + 3) / 4) * format.Bytes : side * high * format.Bytes;

    public static byte[] Flat(string format, IReadOnlyList<Mip> mips)
    {
        var known = Format(format) ?? throw new InvalidDataException("picture kept as " + format);
        if (mips.Count == 0) throw new InvalidDataException("picture without its pixels");
        for (var m = 0; m < mips.Count; m++)
        {
            int side = Math.Max(1, mips[0].Width >> m), high = Math.Max(1, mips[0].Height >> m);
            if (side > 4096 || high > 4096 || mips[m].Width != side || mips[m].Height != high || mips[m].Data.Length != FaceBytes(known, side, high)) throw new InvalidDataException($"picture of an unexpected size ({mips[m].Width} x {mips[m].Height}, {mips[m].Data.Length} bytes)");
        }
        return Written(known, mips, 1, mips[0].Height);
    }

    public static byte[] File(string format, IReadOnlyList<Mip> mips)
    {
        var known = Format(format) ?? throw new InvalidDataException("round picture kept as " + format);
        if (mips.Count == 0) throw new InvalidDataException("round picture without its faces");
        for (var m = 0; m < mips.Count; m++)
        {
            var side = Math.Max(1, mips[0].Width >> m);
            if (side > 4096 || mips[m].Width != side || mips[m].Height != side && mips[m].Height != 6 * side || mips[m].Data.Length != 6 * FaceBytes(known, side, side)) throw new InvalidDataException($"round picture of an unexpected size ({mips[m].Width} x {mips[m].Height}, {mips[m].Data.Length} bytes)");
        }
        return Written(known, mips, 6, mips[0].Width);
    }

    static byte[] Written((uint Code, int Bytes, bool Blocks) known, IReadOnlyList<Mip> mips, int faces, int high)
    {
        using var stream = new MemoryStream(); using var file = new BinaryWriter(stream);
        void Words(params uint[] words) { foreach (var word in words) file.Write(word); }
        var top = (uint)mips[0].Width; Words(0x20534444, 124, 0x1007 | 0x20000 | (known.Blocks ? 0x80000u : 8u), (uint)high, top, known.Blocks ? (uint)FaceBytes(known, (int)top, high) : top * (uint)known.Bytes, 1, (uint)mips.Count); Words(new uint[11]);
        Words(32, 4, 0x30315844, 0, 0, 0, 0, 0); Words(0x401008, faces == 6 ? 0xFE00u : 0, 0, 0, 0); Words(known.Code, 3, faces == 6 ? 4u : 0, 1, 0);
        for (var face = 0; face < faces; face++) for (var m = 0; m < mips.Count; m++) { var bytes = mips[m].Data.Length / faces; file.Write(mips[m].Data, face * bytes, bytes); }
        file.Flush(); return stream.ToArray();
    }

    public static bool Checks()
    {
        Mip Made(int side, int high = 1) => new(side, side * high, Enumerable.Range(0, 6).SelectMany(face => Enumerable.Repeat((byte)(face * 16 + side), side * side * 4)).ToArray());
        bool Refused(Action what) { try { what(); return false; } catch (InvalidDataException) { return true; } }
        var made = File("PF_B8G8R8A8", [Made(2), Made(1)]);
        var wide = Flat("PF_FloatRGBA", [new(4, 2, new byte[64]), new(2, 1, new byte[16]), new(1, 1, new byte[8])]);
        return wide.Length == 148 + 88 && wide[12] == 2 && wide[16] == 4 && wide[136] == 0 && Refused(() => Flat("PF_FloatRGBA", [new(4, 2, new byte[63])])) && made.Length == 148 + 6 * 20 && made[148] == 2 && made[148 + 16] == 1 && made[148 + 20] == 18 && made[^1] == 81 && File("PF_B8G8R8A8", [Made(2, 6), Made(1, 6)]).AsSpan().SequenceEqual(made) && Refused(() => File("PF_B8G8R8A8", [Made(2, 3)])) && Refused(() => File("PF_B8G8R8A8", [Made(4), Made(1)])) && Refused(() => File("PF_ASTC_4x4", [Made(2)])) && Refused(() => File("PF_DXT1", []));
    }
}
