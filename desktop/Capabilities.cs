namespace ValorantMvm;
public enum IntegrationStatus { NotImplemented, MetadataOnly, KnownOfflineBranch }
public sealed record Capability(IntegrationStatus Status,string Summary,string Guidance);
public static class Capabilities
{
 public static readonly Capability NativeReplay=new(IntegrationStatus.NotImplemented,"Native playback is not connected","Use the game's normal Career replay buttons. This app does not launch or select native playback yet.");
 public static readonly Capability Camera=new(IntegrationStatus.NotImplemented,"Camera control is not connected","Absolute pose, FOV and replay clock readback/setters are not established. No deterministic dolly action can be offered yet.");
 public static Capability Offline(DemoMetadata metadata)=>metadata.ParserKnown
  ?new(IntegrationStatus.KnownOfflineBranch,"Known offline branch","This is an audited parser branch, not verified native playback or complete gameplay reconstruction.")
  :new(IntegrationStatus.MetadataOnly,"Metadata only","The header is readable, but no payload transform is available for this branch in the pinned parser.");
}
