namespace Replay.Valorant.Descriptors.Agents.Aggrobot;

/// <summary>
/// Gekko
/// </summary>
public sealed class AggrobotAgentDescriptor : GenericAgentDescriptor
{
    public override string Path => "/Game/Characters/Aggrobot/Aggrobot_PC.Aggrobot_PC_C";
}

// The owned 13.08 replay advertises this capitalization in its export table.
// Keep the existing path registered for other replay builds.
public sealed class RecordedAggroBotAgentDescriptor : GenericAgentDescriptor
{
    public override string Path => "/Game/Characters/AggroBot/AggroBot_PC.AggroBot_PC_C";
}
