using Replay.Models.Descriptors;
using Replay.Models.Net;
using Replay.Unreal.Parsing;

namespace Replay.Valorant.GameState;

/// <summary>
/// The voice lines the server had played: every agent and the two announcers have a component of their own class over the
/// same two functions. The handles come from the replay. Nothing else is read from these tables, so they never end an export.
/// </summary>
public sealed class VoiceLineClassNetCacheDescriptor : ClassNetCacheDescriptor<VoiceLineClassNetCacheDescriptor>
{
    public const string ClassPath = "/Game/Audio/VOComponent/BaseVOComponent.BaseVOComponent_C";
    public override string Path => ClassPath + "_ClassNetCache";
    public override bool Optional => true;
    public override bool OptionalFraming => true;

    protected override void Configure()
    {
        AddFunction<VoiceLineToAllParameters>("TriggerVOLineToAll", VoiceLineToAllParameters.ExportPath, ExportCategory.Effects);
        AddFunction<VoiceLineToTeamParameters>("TriggerVOLineToTeam", VoiceLineToTeamParameters.ExportPath, ExportCategory.Effects);
    }
}

/// <summary>A flag or a range that is not in the payload has its zero value: a replay leaves those out.</summary>
public sealed class VoiceLineToAllParameters : ExportGroupDescriptor<VoiceLineToAllParameters>, IDecodedPayloadEventEmitter
{
    public const string ExportPath = VoiceLineClassNetCacheDescriptor.ClassPath + ":TriggerVOLineToAll";
    public override string Path => ExportPath;
    public override ExportCategory Categories => ExportCategory.Effects;
    public override ExportGroupKind Kind => ExportGroupKind.ClassNetCache;
    public override FieldStreamGrammar Grammar => FieldStreamGrammar.FunctionParameters;
    public override bool Optional => true;
    public NetObjectReference? Event { get; set; }
    public bool? ToSelf { get; set; }
    public bool? ToAllies { get; set; }
    public bool? ToEnemies { get; set; }
    public double? StartRange { get; set; }
    public double? InitialDelay { get; set; }

    /// <summary>The name of the component that speaks; it tells the two announcers apart.</summary>
    public string? Component { get; set; }

    protected override void Configure()
    {
        AddProperty(x => x.Event).ObjectNetGuid();
        AddProperty(x => x.ToSelf).Bool();
        AddProperty(x => x.ToAllies).Bool();
        AddProperty(x => x.ToEnemies).Bool();
        AddProperty("Must Be in Range to Start", x => x.StartRange).Double();
        AddProperty(x => x.InitialDelay).Double();
    }

    public void EmitDecodedEvents(ref FieldDecodeContext context)
    {
        if (context.NetGuidCache is not { } names || !names.TryGetPath(context.ObjectNetGuid.Value, out var name)) return;
        Component = name;
        MarkDecoded(nameof(Component));
    }
}

public sealed class VoiceLineToTeamParameters : ExportGroupDescriptor<VoiceLineToTeamParameters>, IDecodedPayloadEventEmitter
{
    public const string ExportPath = VoiceLineClassNetCacheDescriptor.ClassPath + ":TriggerVOLineToTeam";
    public override string Path => ExportPath;
    public override ExportCategory Categories => ExportCategory.Effects;
    public override ExportGroupKind Kind => ExportGroupKind.ClassNetCache;
    public override FieldStreamGrammar Grammar => FieldStreamGrammar.FunctionParameters;
    public override bool Optional => true;
    public NetObjectReference? Event { get; set; }
    public bool? ToSelf { get; set; }
    public bool? ToAllies { get; set; }
    public bool? ToSpecificAllies { get; set; }
    public double? StartRange { get; set; }
    public double? InitialDelay { get; set; }

    /// <inheritdoc cref="VoiceLineToAllParameters.Component"/>
    public string? Component { get; set; }

    protected override void Configure()
    {
        AddProperty(x => x.Event).ObjectNetGuid();
        AddProperty(x => x.ToSelf).Bool();
        AddProperty(x => x.ToAllies).Bool();
        AddProperty(x => x.ToSpecificAllies).Bool();
        AddProperty("MustBeInRangeToStart", x => x.StartRange).Double();
        AddProperty(x => x.InitialDelay).Double();
    }

    public void EmitDecodedEvents(ref FieldDecodeContext context)
    {
        if (context.NetGuidCache is not { } names || !names.TryGetPath(context.ObjectNetGuid.Value, out var name)) return;
        Component = name;
        MarkDecoded(nameof(Component));
    }
}

/// <summary>How fast the planted spike beeps from now on: 0 normal, 1 fast, 2 faster, 3 fastest, 4 about to go off, 5 stopped.</summary>
public sealed class TimedBombClassNetCacheDescriptor : ClassNetCacheDescriptor<TimedBombClassNetCacheDescriptor>
{
    public override string Path => TimedBombDescriptor.ExportPath + "_ClassNetCache";
    public override bool Optional => true;
    public override bool OptionalFraming => true;

    protected override void Configure() =>
        AddFunction<MulticastBeepParameters>("MulticastBeep", MulticastBeepParameters.ExportPath, ExportCategory.GameState);
}

public sealed class MulticastBeepParameters : ExportGroupDescriptor<MulticastBeepParameters>
{
    public const string ExportPath = "/Game/GameModes/Bomb/PlantedBomb.PlantedBomb_C:MulticastBeep";
    public override string Path => ExportPath;
    public override ExportCategory Categories => ExportCategory.GameState;
    public override ExportGroupKind Kind => ExportGroupKind.ClassNetCache;
    public override FieldStreamGrammar Grammar => FieldStreamGrammar.FunctionParameters;
    public override bool Optional => true;
    public byte? BombTickState { get; set; }
    protected override void Configure() => AddProperty(x => x.BombTickState).EnumRemainingBits();
}
