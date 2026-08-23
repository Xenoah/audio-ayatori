namespace AudioAyatori.Core.Validation;

/// <summary>
/// Stable machine-readable codes emitted by <see cref="GraphValidator"/>.
/// </summary>
public static class GraphValidationCodes
{
    public const string EmptyProfileId = "profile.id.empty";
    public const string EmptyProfileName = "profile.name.empty";
    public const string EmptyNodeId = "node.id.empty";
    public const string DuplicateNodeId = "node.id.duplicate";
    public const string EmptyNodeName = "node.name.empty";
    public const string EmptyConnectionId = "connection.id.empty";
    public const string DuplicateConnectionId = "connection.id.duplicate";
    public const string MissingSourceNode = "connection.source.missing";
    public const string MissingTargetNode = "connection.target.missing";
    public const string InvalidSourcePort = "connection.source.port.invalid";
    public const string InvalidTargetPort = "connection.target.port.invalid";
    public const string SelfConnection = "connection.self";
    public const string DuplicateConnection = "connection.duplicate";
    public const string InvalidGain = "connection.gain.invalid";
    public const string GainOutOfRange = "connection.gain.out-of-range";
    public const string Cycle = "graph.cycle";
    public const string IsolatedNode = "node.isolated";
    public const string SourceNotConnected = "source.not-connected";
    public const string RenderNotConnected = "render.not-connected";
    public const string MixerInputMissing = "mixer.input.missing";
    public const string MixerOutputMissing = "mixer.output.missing";
}
