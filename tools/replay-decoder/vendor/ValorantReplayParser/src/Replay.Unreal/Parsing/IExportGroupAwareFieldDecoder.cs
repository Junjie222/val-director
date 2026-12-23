using Replay.Models.Net;

namespace Replay.Unreal.Parsing;

/// <summary>A decoder of a nested layout that takes its handles from the replay's own field table.</summary>
internal interface IExportGroupAwareFieldDecoder
{
    IFieldDecoder ResolveForGroup(NetFieldExportGroup group, uint handle);
}
