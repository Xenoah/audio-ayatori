namespace AudioAyatori.Core.Models;

/// <summary>
/// A device endpoint or processing node in an audio routing graph.
/// </summary>
/// <param name="Id">Stable identifier used by connections.</param>
/// <param name="Name">User-visible node name.</param>
/// <param name="Kind">Node role and implied port direction.</param>
/// <param name="DeviceId">
/// Optional platform device identifier. It is normally set for Capture,
/// Loopback and Render nodes and omitted for Mixer nodes.
/// </param>
/// <param name="X">Horizontal position in the node editor.</param>
/// <param name="Y">Vertical position in the node editor.</param>
public sealed record AudioNode(
    Guid Id,
    string Name,
    NodeKind Kind,
    string? DeviceId = null,
    double X = 0d,
    double Y = 0d);
