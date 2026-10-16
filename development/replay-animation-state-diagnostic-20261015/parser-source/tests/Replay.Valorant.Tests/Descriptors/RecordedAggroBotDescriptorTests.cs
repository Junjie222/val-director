using Replay.Valorant.Descriptors;
using Replay.Valorant.Descriptors.Agents;

namespace Replay.Valorant.Tests.Descriptors;

[TestFixture]
public sealed class RecordedAggroBotDescriptorTests
{
    [Test]
    public void CatalogBindsTheExactCharacterPathAdvertisedByOwned1308Replay()
    {
        const string observed = "/Game/Characters/AggroBot/AggroBot_PC.AggroBot_PC_C";
        var matches = ValorantDescriptors.CreateCatalog().ExportGroupDescriptors
            .Where(descriptor => descriptor.Path == observed)
            .ToArray();

        Assert.That(matches, Has.Length.EqualTo(1));
        Assert.That(matches[0], Is.InstanceOf<GenericAgentDescriptor>());
        Assert.That(matches[0].Fields.Select(field => field.Name),
            Does.Contain("ReplicatedMovementMode"));
        Assert.That(matches[0].Fields.Select(field => field.Name),
            Does.Contain("bCrouchHeld"));
    }
}
