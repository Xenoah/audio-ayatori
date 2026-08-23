using AudioAyatori.Core.Models;

namespace AudioAyatori.Audio.Windows;

/// <summary>
/// Pure mapping between a Windows endpoint's data flow and the graph roles
/// Audio Ayatori can open on that endpoint.
/// </summary>
public static class EndpointRoutingPolicy
{
    private static readonly string[] VirtualMarkers =
    [
        "virtual",
        "vb-audio",
        "vb audio",
        "cable input",
        "cable output",
        "voicemeeter",
        "audio ayatori",
        "audio-ayatori",
    ];

    public static EndpointUsage GetSupportedUsages(EndpointFlow flow) => flow switch
    {
        EndpointFlow.Capture => EndpointUsage.Capture,
        EndpointFlow.Render => EndpointUsage.Loopback | EndpointUsage.Render,
        _ => EndpointUsage.None,
    };

    public static EndpointFlow GetRequiredFlow(NodeKind kind) => kind switch
    {
        NodeKind.Capture => EndpointFlow.Capture,
        NodeKind.Loopback or NodeKind.Render => EndpointFlow.Render,
        _ => throw new ArgumentOutOfRangeException(
            nameof(kind),
            kind,
            "Mixer nodes do not bind to Windows audio endpoints."),
    };

    public static bool Supports(EndpointFlow flow, NodeKind kind)
    {
        var requiredUsage = kind switch
        {
            NodeKind.Capture => EndpointUsage.Capture,
            NodeKind.Loopback => EndpointUsage.Loopback,
            NodeKind.Render => EndpointUsage.Render,
            _ => EndpointUsage.None,
        };

        return requiredUsage != EndpointUsage.None &&
               (GetSupportedUsages(flow) & requiredUsage) == requiredUsage;
    }

    public static bool IsVirtualEndpoint(params string?[] labels)
    {
        foreach (var label in labels)
        {
            if (string.IsNullOrWhiteSpace(label))
            {
                continue;
            }

            foreach (var marker in VirtualMarkers)
            {
                if (label.Contains(marker, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }
}
