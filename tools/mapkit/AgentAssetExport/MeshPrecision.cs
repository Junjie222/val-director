using System.Numerics;
using System.Text.Json;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Objects.Core.Math;
using SharpGLTF.Schema2;
using SharpGLTF.Transforms;

internal static class MeshPrecision
{
    public static async Task Export(UStaticMesh mesh, string path, Func<Task> convert)
    {
        var lod = mesh.RenderData?.LODs?.FirstOrDefault();
        var vertices = lod?.PositionVertexBuffer?.Verts;
        var sections = lod?.Sections;
        if (lod is null || lod.SkipLod || vertices is null || vertices.Length == 0 || sections is null)
            throw new InvalidDataException("Expected renderable LOD0 positions for geometry rebasing.");

        var origin = new FVector(Center(vertices.Select(v => v.X)), Center(vertices.Select(v => v.Y)), Center(vertices.Select(v => v.Z)));
        if (origin.X == 0 && origin.Y == 0 && origin.Z == 0)
            throw new InvalidDataException("Geometry rebase origin is zero.");
        var original = (FVector[])vertices.Clone();
        try
        {
            // This provider runs one object at a time. Restore its cached native positions even on converter failure.
            for (var i = 0; i < vertices.Length; i++)
            {
                var v = original[i];
                vertices[i] = new FVector((double)v.X - origin.X, (double)v.Y - origin.Y, (double)v.Z - origin.Z);
            }
            await convert();
        }
        finally
        {
            Array.Copy(original, vertices, vertices.Length);
        }

        var model = ModelRoot.Load(path);
        if (model.LogicalNodes.Count != 1 || model.LogicalMeshes.Count != 1 ||
            model.LogicalNodes[0].Mesh != model.LogicalMeshes[0] || model.LogicalNodes[0].LocalMatrix != Matrix4x4.Identity)
            throw new InvalidDataException("Expected one transform-free mesh node in the rebased export.");
        var primitives = model.LogicalMeshes[0].Primitives;
        if (!primitives.Select(p => p.IndexAccessor.Count / 3).SequenceEqual(sections.Select(s => s.NumTriangles)))
            throw new InvalidDataException("Geometry rebasing did not preserve the exact LOD0 section triangle counts.");

        var node = model.LogicalNodes[0];
        node.LocalTransform = new AffineTransform(Quaternion.Identity, new Vector3(origin.X / 100, origin.Z / 100, origin.Y / 100));
        node.Extras = JsonSerializer.SerializeToNode(new { mvmMeshOriginUECm = new[] { origin.X, origin.Y, origin.Z } });
        var temporary = Path.ChangeExtension(path, ".rebased.glb");
        model.SaveGLB(temporary);
        File.Move(temporary, path, overwrite: true);
    }

    private static float Center(IEnumerable<float> coordinates)
    {
        var min = float.PositiveInfinity;
        var max = float.NegativeInfinity;
        foreach (var value in coordinates)
        {
            if (!float.IsFinite(value) || MathF.Abs(value) > 1e8f)
                throw new InvalidDataException("Native position is outside the precision export budget.");
            min = MathF.Min(min, value);
            max = MathF.Max(max, value);
        }
        return (float)Math.Round(((double)min + max) / 2);
    }
}
