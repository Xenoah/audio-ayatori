namespace AudioAyatori.Core.Models;

/// <summary>
/// Describes the role and port direction of an audio graph node.
/// </summary>
public enum NodeKind
{
    Capture,
    Loopback,
    Mixer,
    Render,
}
