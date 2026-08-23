namespace AudioAyatori.Core.Models;

/// <summary>
/// A directed edge between two audio nodes.
/// </summary>
/// <param name="Id">Stable identifier for editing and diagnostics.</param>
/// <param name="SourceNodeId">Node whose output feeds this connection.</param>
/// <param name="TargetNodeId">Node receiving this connection.</param>
/// <param name="GainDb">Gain applied by this edge, in decibels.</param>
/// <param name="Muted">Whether this edge silences every route that uses it.</param>
public sealed record AudioConnection(
    Guid Id,
    Guid SourceNodeId,
    Guid TargetNodeId,
    double GainDb = 0d,
    bool Muted = false);
