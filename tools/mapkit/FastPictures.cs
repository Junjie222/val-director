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
/// one that this run has already written is taken from there, and the PNG is packed quickly. Same places, names and pixels as the library's own.</summary>
static class FastPictures
{
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> Written = new(StringComparer.OrdinalIgnoreCase);
    public static readonly SKPngEncoderOptions Packing = new(SKPngEncoderFilterFlags.Paeth, 4); // a third of the time of the usual setting for 8 % larger files
    public const int AtOnce = 4;

    public static void AddTo(ExportSession session, UObject obj, string folder)
    {
        if (obj is UTexture2D picture) { session.Add(new Picture(picture, folder)); return; }
        foreach (var material in Materials(obj))
        {
            var parameters = new CMaterialParams2();
            try { material.GetParams(parameters, EMaterialDepth.TopLayerOnly); } catch (Exception) { continue; } // the library's own try says what is wrong with it
            foreach (var texture in parameters.Textures.Values.OfType<UTexture2D>()) session.Add(new Picture(texture, folder));
        }
    }

    static IEnumerable<UMaterialInterface> Materials(UObject obj)
    {
        if (obj is UMaterialInterface own) { yield return own; yield break; }
        var slots = obj switch { USkeletalMesh mesh => mesh.Materials, UStaticMesh mesh => mesh.Materials, _ => null };
        foreach (var slot in slots ?? []) if (slot?.TryLoad<UMaterialInterface>(out var material) == true) yield return material;
    }

    sealed class Picture(UTexture2D texture, string folder) : ExporterBase(texture)
    {
        protected override IReadOnlyList<ExportFile> BuildExportFiles(CancellationToken ct = default)
        {
            var path = Path.Combine(folder, SavePath) + ".png";
            if (Written.ContainsKey(path)) return [new ExportFile("png", File.ReadAllBytes(path))];
            ct.ThrowIfCancellationRequested();
            var decoded = texture.DecodeMip(texture.GetFirstMipIndex(), ETexturePlatform.DesktopMobile) ?? throw new InvalidDataException("Failed to decode texture");
            using var bitmap = decoded.ToSkBitmap(); using var pixels = bitmap.PeekPixels(); using var data = pixels.Encode(Packing);
            var file = new ExportFile("png", data.ToArray()); Written.TryAdd(path, 0); return [file];
        }
    }
}
