// An FPackageIndex numeric import slot belongs to its original package instance.
// GetStaticMesh can return an inherited blueprint-template index, so a level's
// import map is usable only when it is exactly that index's owner. Foreign owner
// contexts use the existing Owner.ResolvePackageIndex-based path fallback.
internal static class BindingContextPolicy
{
    internal static bool CanUseEnclosingImportTable(object? referenceOwner, object? enclosingPackage) =>
        referenceOwner is not null && ReferenceEquals(referenceOwner, enclosingPackage);
}
