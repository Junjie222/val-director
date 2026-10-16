using System.Text.Json;
using Replay.Valorant.Descriptors;
using Replay.Valorant.Descriptors.Agents;

if (args.Length != 1) throw new ArgumentException("Pass the existing replay export manifest.");
using var document = JsonDocument.Parse(File.ReadAllText(args[0]));
var observed = document.RootElement.GetProperty("net_field_export_groups")
    .EnumerateArray()
    .Single(row => row.GetProperty("path").GetString() ==
        "/Game/Characters/AggroBot/AggroBot_PC.AggroBot_PC_C");
var fields = observed.GetProperty("fields").EnumerateArray()
    .Select(field => field.GetProperty("name").GetString()).ToArray();
if (!fields.Contains("ReplicatedMovementMode") || !fields.Contains("bCrouchHeld"))
    throw new Exception("The recorded replay does not advertise the expected stance fields.");

var path = observed.GetProperty("path").GetString();
var descriptors = ValorantDescriptors.CreateCatalog().ExportGroupDescriptors
    .Where(descriptor => descriptor.Path == path).ToArray();
if (descriptors.Length != 1 || descriptors[0] is not GenericAgentDescriptor)
    throw new Exception($"Parser catalog has no unique generic agent descriptor for recorded path {path}.");

Console.WriteLine("PASS: recorded AggroBot actor path binds one generic agent descriptor with replay-advertised stance fields.");
