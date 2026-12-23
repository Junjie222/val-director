using Replay.Encoding.Archives;
using Replay.Models.Descriptors;
using Replay.Models.Net;
using Replay.Models.Replay;
using Replay.Unreal.Parsing;

namespace Replay.Valorant.Descriptors;

/// <summary>
/// A replicated array of object references. RepLayout numbers the element directly after its array, so the element
/// handle follows from the handle the replay gives the array.
/// </summary>
internal sealed class ObjectReferenceArrayDecoder : IFieldDecoder, IExportGroupAwareFieldDecoder
{
    private readonly IFieldDecoder? _array;

    public ObjectReferenceArrayDecoder()
    {
    }

    private ObjectReferenceArrayDecoder(uint elementHandle) =>
        _array = RepLayoutArrayDecoders.DynamicArray(
            new VersionedDefinition<ReplicatedObjectReference>(new(elementHandle, "Element")));

    public IFieldDecoder ResolveForGroup(NetFieldExportGroup group, uint handle) =>
        new ObjectReferenceArrayDecoder(handle + 1);

    public DecodedFieldValue Decode(ref FieldDecodeContext context, FBitArchive archive)
    {
        var value = (_array ?? throw new InvalidOperationException("The array has no field table yet.")).Decode(ref context, archive);
        // An element without a reference means the numbering is not the expected one.
        if (((ReplicatedObjectReference?[])value.ObjectValue!).Any(element => element is { NetGuid: null }))
            throw new ArchiveReadException(ArchiveErrorCode.InvalidData, nameof(ObjectReferenceArrayDecoder),
                archive.Position, archive.Length, 0, "An array element carries no object reference.");
        return value;
    }
}
