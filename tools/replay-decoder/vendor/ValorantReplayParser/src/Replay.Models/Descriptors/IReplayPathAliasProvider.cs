namespace Replay.Models.Descriptors;

public interface IReplayPathAliasProvider
{
    string? GetAlternatePath(string path);

    /// <summary>
    /// The class name of a subobject that a replay names without its class, for families whose members are named after their
    /// class. The class itself is then looked up among the function tables of the replay.
    /// </summary>
    string? GetSubobjectClassName(string objectName) => null;
}
