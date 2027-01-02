using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse_Conversion;
using CUE4Parse_Conversion.Exporters;
using CUE4Parse_Conversion.Options;
using CUE4Parse_Conversion.Textures;
using SkiaSharp;

/// <summary>The pictures of a model or material, put into its session before the model asks for them: they are decoded at the same time,
/// one that this run (or an earlier job in the same batch) has already written is reused from disk without re-decoding, and the PNG is packed
/// with zlib level 1 + filter None (100% standard valid PNG, identical decoded pixels).</summary>
static class FastPictures
{
    static readonly ConcurrentDictionary<string, string> WrittenBySavePath = new(StringComparer.OrdinalIgnoreCase);
    static readonly ConcurrentDictionary<string, (string RelativePng, string DiskPath)> WrittenByObjectPath = new(StringComparer.OrdinalIgnoreCase);

    public static readonly SKPngEncoderOptions Packing = new(SKPngEncoderFilterFlags.NoFilters, 1);
    public static readonly int AtOnce = Math.Clamp(Environment.ProcessorCount, 4, 12);

    static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    static readonly byte[] IendChunk = [0x00, 0x00, 0x00, 0x00, 0x49, 0x45, 0x4E, 0x44, 0xAE, 0x42, 0x60, 0x82];
    static readonly uint[] CrcTable = BuildCrcTable();
    static readonly Vector128<byte> BgraToRgbaMask = Vector128.Create((byte)2, 1, 0, 3, 6, 5, 4, 7, 10, 9, 8, 11, 14, 13, 12, 15);

    const int MaxPooledStreamCapacity = 4 * 1024 * 1024;
    [ThreadStatic] static MemoryStream? t_idatStream;
    [ThreadStatic] static MemoryStream? t_pngStream;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateHardLinkW(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);

    static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }

    static uint UpdateCrc(uint crc, ReadOnlySpan<byte> data)
    {
        var table = CrcTable;
        for (var i = 0; i < data.Length; i++) crc = table[(crc ^ data[i]) & 0xFF] ^ (crc >> 8);
        return crc;
    }

    static string NormalizeKey(string path) => path.Replace('\\', '/').TrimStart('/');

    public static void LinkOrCopy(string sourcePath, string destPath)
    {
        var dir = Path.GetDirectoryName(destPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        if (File.Exists(destPath)) File.Delete(destPath);
        if (OperatingSystem.IsWindows() && CreateHardLinkW(destPath, sourcePath, IntPtr.Zero)) return;
        File.Copy(sourcePath, destPath, overwrite: true);
    }

    public static void RecordWritten(string? objectPath, string relativePngUnderExport, string diskPath)
    {
        var normRel = NormalizeKey(relativePngUnderExport);
        var saveKey = normRel.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? normRel[..^4] : normRel;
        WrittenBySavePath[saveKey] = diskPath;
        if (!string.IsNullOrWhiteSpace(objectPath))
            WrittenByObjectPath[objectPath] = (normRel, diskPath);
    }

    public static void RecordResults(string exportFolder, IReadOnlyList<ExportResult> results)
    {
        var baseFull = Path.GetFullPath(exportFolder);
        foreach (var result in results)
        {
            if (!result.Success || result.DiskFilePaths is null) continue;
            foreach (var raw in result.DiskFilePaths)
            {
                if (!raw.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) continue;
                var full = Path.GetFullPath(raw);
                if (!File.Exists(full)) continue;
                var rel = NormalizeKey(Path.GetRelativePath(baseFull, full));
                if (rel.StartsWith("..", StringComparison.Ordinal)) continue;
                RecordWritten(result.ObjectPath, rel, full);
            }
        }
    }

    public static bool TryLinkCached(string objectPath, string exportFolder, out string linkedFullPath)
    {
        linkedFullPath = "";
        if (!WrittenByObjectPath.TryGetValue(objectPath, out var entry) || !File.Exists(entry.DiskPath)) return false;
        var baseFull = Path.GetFullPath(exportFolder);
        var dest = Path.GetFullPath(Path.Combine(baseFull, entry.RelativePng.Replace('/', Path.DirectorySeparatorChar)));
        var prefix = baseFull.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!dest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
        LinkOrCopy(entry.DiskPath, dest);
        linkedFullPath = dest;
        return true;
    }

    public static string SavePathOf(UTexture2D texture) => NormalizeKey(new PathProbe(texture).ExposedSavePath);

    public static void AddTo(ExportSession session, UObject obj, string folder)
    {
        if (obj is UTexture2D picture) { session.Add(new Picture(picture, folder)); return; }
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var material in Materials(obj))
        {
            var parameters = new CMaterialParams2();
            try { material.GetParams(parameters, EMaterialDepth.TopLayerOnly); } catch (Exception) { continue; } // the library's own try says what is wrong with it
            foreach (var texture in parameters.Textures.Values.OfType<UTexture2D>())
            {
                if (seen.Add(texture.GetPathName())) session.Add(new Picture(texture, folder));
            }
        }
    }

    static IEnumerable<UMaterialInterface> Materials(UObject obj)
    {
        if (obj is UMaterialInterface own) { yield return own; yield break; }
        var slots = obj switch { USkeletalMesh mesh => mesh.Materials, UStaticMesh mesh => mesh.Materials, _ => null };
        foreach (var slot in slots ?? []) if (slot?.TryLoad<UMaterialInterface>(out var material) == true) yield return material;
    }

    /// <summary>Encodes an SKPixmap as a standard PNG with filter None and zlib level 1 (Fastest), preserving exact decoded pixels.</summary>
    public static byte[] EncodePng(SKPixmap pixels)
    {
        var width = pixels.Width;
        var height = pixels.Height;
        if (width <= 0 || height <= 0) throw new InvalidDataException("Invalid image dimensions.");
        var colorType = pixels.ColorType;
        var alphaType = pixels.AlphaType;
        var span = pixels.GetPixelSpan();
        var srcStride = pixels.RowBytes;

        if (colorType == SKColorType.Bgra8888 && alphaType == SKAlphaType.Unpremul)
            return EncodeRawPng(span, width, height, srcStride, pngColorType: 6, swapBgra: true);
        if (colorType == SKColorType.Bgra8888 && alphaType == SKAlphaType.Opaque)
            return EncodeRawPng(span, width, height, srcStride, pngColorType: 2, swapBgra: true);
        if (colorType == SKColorType.Rgba8888 && alphaType == SKAlphaType.Unpremul)
            return EncodeRawPng(span, width, height, srcStride, pngColorType: 6, swapBgra: false);
        if (colorType == SKColorType.Rgba8888 && alphaType == SKAlphaType.Opaque)
            return EncodeRawPng(span, width, height, srcStride, pngColorType: 2, swapBgra: false);
        if (colorType == SKColorType.Gray8)
            return EncodeRawPng(span, width, height, srcStride, pngColorType: 0, swapBgra: false);

        using var fallback = pixels.Encode(Packing) ?? throw new InvalidDataException("Failed to encode PNG.");
        return fallback.ToArray();
    }

    /// <summary>Encodes tight BGRA8888 unpremultiplied pixels directly to standard PNG bytes.</summary>
    public static byte[] EncodePngBgra(ReadOnlySpan<byte> bgra, int width, int height)
    {
        if (width <= 0 || height <= 0 || bgra.Length < width * height * 4)
            throw new InvalidDataException("Invalid BGRA image buffer.");
        return EncodeRawPng(bgra, width, height, width * 4, pngColorType: 6, swapBgra: true);
    }

    /// <summary>Writes tight BGRA8888 unpremultiplied pixels directly to a PNG file without an intermediate SKImage copy.</summary>
    public static void WritePngBgra(string path, byte[] bgra, int width, int height)
    {
        if (width <= 0 || height <= 0 || bgra.Length < width * height * 4)
            throw new InvalidDataException("Invalid BGRA image buffer.");
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
        WriteRawPng(fs, bgra.AsSpan(0, width * height * 4), width, height, width * 4, pngColorType: 6, swapBgra: true);
    }

    static byte[] EncodeRawPng(ReadOnlySpan<byte> src, int width, int height, int srcStride, byte pngColorType, bool swapBgra)
    {
        var outStream = RentStream(ref t_pngStream, Math.Max(4096, width * height));
        try
        {
            WriteRawPng(outStream, src, width, height, srcStride, pngColorType, swapBgra);
            return outStream.ToArray();
        }
        finally
        {
            ReturnStream(ref t_pngStream, outStream);
        }
    }

    static void WriteRawPng(Stream destination, ReadOnlySpan<byte> src, int width, int height, int srcStride, byte pngColorType, bool swapBgra)
    {
        int outChannels = pngColorType switch { 6 => 4, 2 => 3, 0 => 1, _ => throw new InvalidDataException("Unsupported PNG color type.") };
        int outRowBytes = width * outChannels;
        int filteredRowBytes = outRowBytes + 1;

        // Compress all filtered scanlines into a pooled MemoryStream so we know exact IDAT length & CRC32.
        var idat = RentStream(ref t_idatStream, Math.Max(4096, (height * filteredRowBytes) / 2));
        int rowsPerChunk = Math.Clamp(65536 / Math.Max(1, filteredRowBytes), 1, height);
        byte[] chunkBuf = ArrayPool<byte>.Shared.Rent(rowsPerChunk * filteredRowBytes);
        try
        {
            using (var zlib = new ZLibStream(idat, CompressionLevel.Fastest, leaveOpen: true))
            {
                int y = 0;
                while (y < height)
                {
                    int batchRows = Math.Min(rowsPerChunk, height - y);
                    int dstOffset = 0;
                    for (int r = 0; r < batchRows; r++)
                    {
                        var srcRow = src.Slice((y + r) * srcStride, srcStride);
                        chunkBuf[dstOffset] = 0; // PNG filter 0 (None)
                        var dstRow = chunkBuf.AsSpan(dstOffset + 1, outRowBytes);
                        PackRow(srcRow, dstRow, width, pngColorType, swapBgra);
                        dstOffset += filteredRowBytes;
                    }
                    zlib.Write(chunkBuf, 0, dstOffset);
                    y += batchRows;
                }
            }

            // Write PNG signature + IHDR + IDAT + IEND.
            destination.Write(PngSignature);

            Span<byte> ihdr = stackalloc byte[4 + 4 + 13 + 4];
            BinaryPrimitives.WriteUInt32BigEndian(ihdr[0..4], 13);
            ihdr[4] = (byte)'I'; ihdr[5] = (byte)'H'; ihdr[6] = (byte)'D'; ihdr[7] = (byte)'R';
            BinaryPrimitives.WriteInt32BigEndian(ihdr[8..12], width);
            BinaryPrimitives.WriteInt32BigEndian(ihdr[12..16], height);
            ihdr[16] = 8; // bit depth
            ihdr[17] = pngColorType;
            ihdr[18] = 0; // deflate
            ihdr[19] = 0; // adaptive filter method 0
            ihdr[20] = 0; // no interlace
            uint ihdrCrc = ~UpdateCrc(0xFFFFFFFFu, ihdr[4..21]);
            BinaryPrimitives.WriteUInt32BigEndian(ihdr[21..25], ihdrCrc);
            destination.Write(ihdr);

            if (!idat.TryGetBuffer(out var idatSeg)) throw new InvalidOperationException("Pooled IDAT buffer inaccessible.");
            var idatSpan = idatSeg.AsSpan();
            Span<byte> idatHeader = stackalloc byte[8];
            BinaryPrimitives.WriteUInt32BigEndian(idatHeader[0..4], (uint)idatSpan.Length);
            idatHeader[4] = (byte)'I'; idatHeader[5] = (byte)'D'; idatHeader[6] = (byte)'A'; idatHeader[7] = (byte)'T';
            destination.Write(idatHeader);
            destination.Write(idatSpan);
            uint idatCrc = ~UpdateCrc(UpdateCrc(0xFFFFFFFFu, idatHeader[4..8]), idatSpan);
            Span<byte> crcBytes = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(crcBytes, idatCrc);
            destination.Write(crcBytes);

            destination.Write(IendChunk);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunkBuf);
            ReturnStream(ref t_idatStream, idat);
        }
    }

    static void PackRow(ReadOnlySpan<byte> srcRow, Span<byte> dstRow, int width, byte pngColorType, bool swapBgra)
    {
        if (pngColorType == 6)
        {
            int byteLen = width * 4;
            if (!swapBgra)
            {
                srcRow[..byteLen].CopyTo(dstRow);
                return;
            }
            int i = 0;
            if (Vector128.IsHardwareAccelerated)
            {
                var mask = BgraToRgbaMask;
                int simdEnd = byteLen - 16;
                for (; i <= simdEnd; i += 16)
                {
                    var v = Vector128.Create(srcRow.Slice(i, 16));
                    Vector128.Shuffle(v, mask).CopyTo(dstRow.Slice(i, 16));
                }
            }
            for (; i < byteLen; i += 4)
            {
                dstRow[i] = srcRow[i + 2];
                dstRow[i + 1] = srcRow[i + 1];
                dstRow[i + 2] = srcRow[i];
                dstRow[i + 3] = srcRow[i + 3];
            }
            return;
        }
        if (pngColorType == 2)
        {
            int s = 0, d = 0;
            if (swapBgra)
            {
                for (int x = 0; x < width; x++, s += 4, d += 3)
                {
                    dstRow[d] = srcRow[s + 2];
                    dstRow[d + 1] = srcRow[s + 1];
                    dstRow[d + 2] = srcRow[s];
                }
            }
            else
            {
                for (int x = 0; x < width; x++, s += 4, d += 3)
                {
                    dstRow[d] = srcRow[s];
                    dstRow[d + 1] = srcRow[s + 1];
                    dstRow[d + 2] = srcRow[s + 2];
                }
            }
            return;
        }
        // Gray8
        srcRow[..width].CopyTo(dstRow);
    }

    static MemoryStream RentStream(ref MemoryStream? slot, int initialHint)
    {
        var ms = slot;
        if (ms is not null)
        {
            slot = null;
            ms.SetLength(0);
            return ms;
        }
        return new MemoryStream(Math.Min(initialHint, MaxPooledStreamCapacity));
    }

    static void ReturnStream(ref MemoryStream? slot, MemoryStream ms)
    {
        if (ms.Capacity <= MaxPooledStreamCapacity && slot is null)
        {
            ms.SetLength(0);
            slot = ms;
        }
        else
        {
            ms.Dispose();
        }
    }

    /// <summary>Decodes raw BC7 blocks into tight BGRA8888 unpremultiplied bytes directly via AssetRipper, avoiding CUE4Parse's managed BC7 R/B swap.</summary>
    public static byte[]? DecodeBc7Bgra(byte[]? data, int width, int height)
    {
        if (data is null || width is < 1 or > 16384 || height is < 1 or > 16384 || data.Length < (width + 3) / 4 * ((height + 3) / 4) * 16) return null;
        AssetRipper.TextureDecoder.Bc.Bc7.Decompress<AssetRipper.TextureDecoder.Rgb.Formats.ColorBGRA<byte>, byte>(data, width, height, out byte[] bgra);
        return bgra;
    }

    /// <summary>Verifies that our fast PNG encoder produces valid PNGs with byte-for-byte identical decoded pixels.</summary>
    public static bool SelfTest()
    {
        foreach (var (w, h) in new[] { (1, 1), (3, 5), (17, 13), (64, 32) })
        {
            var bgra = new byte[w * h * 4];
            for (var i = 0; i < bgra.Length; i++) bgra[i] = (byte)((i * 37 + 13) & 0xFF);
            var encoded = EncodePngBgra(bgra, w, h);
            using var ms = new MemoryStream(encoded);
            using var codec = SKCodec.Create(ms);
            if (codec is null || codec.Info.Width != w || codec.Info.Height != h) return false;
            var got = new byte[w * h * 4];
            var dstInfo = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Unpremul);
            var handle = GCHandle.Alloc(got, GCHandleType.Pinned);
            try
            {
                if (codec.GetPixels(dstInfo, handle.AddrOfPinnedObject()) != SKCodecResult.Success) return false;
            }
            finally { handle.Free(); }
            if (!got.AsSpan().SequenceEqual(bgra)) return false;

            // Also test SKPixmap path with Opaque alpha type (RGB color type 2) -> decoded A must be 255 and RGB identical.
            using var opaqueBmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque));
            Marshal.Copy(bgra, 0, opaqueBmp.GetPixels(), bgra.Length);
            using var opaquePx = opaqueBmp.PeekPixels();
            var opaqueEncoded = EncodePng(opaquePx);
            using var oms = new MemoryStream(opaqueEncoded);
            using var ocodec = SKCodec.Create(oms);
            if (ocodec is null) return false;
            var ogot = new byte[w * h * 4];
            var ohandle = GCHandle.Alloc(ogot, GCHandleType.Pinned);
            try
            {
                if (ocodec.GetPixels(dstInfo, ohandle.AddrOfPinnedObject()) != SKCodecResult.Success) return false;
            }
            finally { ohandle.Free(); }
            for (var i = 0; i < bgra.Length; i += 4)
                if (ogot[i] != bgra[i] || ogot[i + 1] != bgra[i + 1] || ogot[i + 2] != bgra[i + 2] || ogot[i + 3] != 255) return false;
        }
        // Verify BC7 decode + PNG encode preserves Red in the red channel (no R/B channel swap).
        var redBlock = new byte[16];
        BitConverter.GetBytes(0x40UL | 0x3FFFUL << 7 | 0x3FFFUL << 49).CopyTo(redBlock, 0); // mode 6 opaque red block
        if (DecodeBc7Bgra(redBlock, 4, 4) is not { } bc7Bgra || bc7Bgra[0] != 0 || bc7Bgra[1] != 0 || bc7Bgra[2] != 254 || bc7Bgra[3] != 254) return false;
        if (DecodeBc7Bgra(redBlock, 8, 4) is not null) return false;
        var bc7Png = EncodePngBgra(bc7Bgra, 4, 4);
        using (var bms = new MemoryStream(bc7Png))
        using (var bcodec = SKCodec.Create(bms))
        {
            if (bcodec is null || bcodec.Info.Width != 4 || bcodec.Info.Height != 4) return false;
            var rgba = new byte[4 * 4 * 4];
            var rgbaInfo = new SKImageInfo(4, 4, SKColorType.Rgba8888, SKAlphaType.Unpremul);
            var bhandle = GCHandle.Alloc(rgba, GCHandleType.Pinned);
            try
            {
                if (bcodec.GetPixels(rgbaInfo, bhandle.AddrOfPinnedObject()) != SKCodecResult.Success) return false;
            }
            finally { bhandle.Free(); }
            if (rgba[0] != 254 || rgba[1] != 0 || rgba[2] != 0 || rgba[3] != 254) return false;
        }
        return true;
    }

    sealed class PathProbe(UTexture2D texture) : ExporterBase(texture)
    {
        public string ExposedSavePath => SavePath;
        protected override IReadOnlyList<ExportFile> BuildExportFiles(CancellationToken ct = default) => [];
    }

    sealed class Picture(UTexture2D texture, string folder) : ExporterBase(texture)
    {
        protected override IReadOnlyList<ExportFile> BuildExportFiles(CancellationToken ct = default)
        {
            var key = NormalizeKey(SavePath);
            if (WrittenBySavePath.TryGetValue(key, out var existing) && File.Exists(existing))
                return [new ExportFile("png", File.ReadAllBytes(existing))];
            var localPath = Path.Combine(folder, SavePath) + ".png";
            if (File.Exists(localPath))
                return [new ExportFile("png", File.ReadAllBytes(localPath))];
            ct.ThrowIfCancellationRequested();
            if (texture.Format == EPixelFormat.PF_BC7 && texture.GetFirstMip() is { } bc7Mip
                && DecodeBc7Bgra(bc7Mip.BulkData?.Data, bc7Mip.SizeX, bc7Mip.SizeY) is { } bc7Bgra)
            {
                return [new ExportFile("png", EncodePngBgra(bc7Bgra, bc7Mip.SizeX, bc7Mip.SizeY))];
            }
            var decoded = texture.DecodeMip(texture.GetFirstMipIndex(), ETexturePlatform.DesktopMobile) ?? throw new InvalidDataException("Failed to decode texture");
            using var bitmap = decoded.ToSkBitmap();
            using var pixels = bitmap.PeekPixels();
            var pngBytes = EncodePng(pixels);
            return [new ExportFile("png", pngBytes)];
        }
    }
}
