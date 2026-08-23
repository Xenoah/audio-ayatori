namespace AudioAyatori.Core.Models;

/// <summary>
/// A persistable audio routing graph.
/// </summary>
public sealed record AudioProfile
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    public Guid Id { get; init; } = Guid.NewGuid();

    public string Name { get; init; } = "Untitled profile";

    public IReadOnlyList<AudioNode> Nodes { get; init; } = Array.Empty<AudioNode>();

    public IReadOnlyList<AudioConnection> Connections { get; init; } =
        Array.Empty<AudioConnection>();

    public static AudioProfile Create(string name) => new()
    {
        Name = name,
    };
}
