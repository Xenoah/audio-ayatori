using AudioAyatori.Core.Models;

namespace AudioAyatori.Audio.Windows;

public sealed record AudioEndpointDescriptor(
    string Id,
    string Name,
    EndpointFlow Flow,
    bool IsDefault,
    bool IsVirtual)
{
    public EndpointUsage SupportedUsages =>
        EndpointRoutingPolicy.GetSupportedUsages(Flow);

    public string SupportedUsesLabel => Flow switch
    {
        EndpointFlow.Capture => "Capture",
        EndpointFlow.Render => "Loopback / Render",
        _ => string.Empty,
    };

    public bool Supports(NodeKind kind) =>
        EndpointRoutingPolicy.Supports(Flow, kind);
}
