using System.Collections.Frozen;
using AudioAyatori.Core.Models;

namespace AudioAyatori.Core.Validation;

/// <summary>
/// Identifies directed cycles and answers whether a proposed edge would close one.
/// The result is UI-independent so editors can preview unsafe connection targets.
/// </summary>
public static class GraphCycleAnalyzer
{
    public static GraphCycleAnalysis Analyze(AudioProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        var outgoing = BuildOutgoing(profile.Connections);
        var nodeIds = new HashSet<Guid>();
        var connectionIds = new HashSet<Guid>();

        foreach (var connection in profile.Connections)
        {
            if (connection.SourceNodeId != connection.TargetNodeId &&
                !CanReach(connection.TargetNodeId, connection.SourceNodeId, outgoing))
            {
                continue;
            }

            connectionIds.Add(connection.Id);
            nodeIds.Add(connection.SourceNodeId);
            nodeIds.Add(connection.TargetNodeId);
        }

        return new GraphCycleAnalysis(
            nodeIds.ToFrozenSet(),
            connectionIds.ToFrozenSet());
    }

    public static bool WouldCreateCycle(
        AudioProfile profile,
        Guid sourceNodeId,
        Guid targetNodeId)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return sourceNodeId == targetNodeId ||
            CanReach(
                targetNodeId,
                sourceNodeId,
                BuildOutgoing(profile.Connections));
    }

    private static IReadOnlyDictionary<Guid, Guid[]> BuildOutgoing(
        IReadOnlyList<AudioConnection> connections) =>
        connections
            .GroupBy(connection => connection.SourceNodeId)
            .ToDictionary(
                group => group.Key,
                group => group.Select(connection => connection.TargetNodeId).ToArray());

    private static bool CanReach(
        Guid startNodeId,
        Guid targetNodeId,
        IReadOnlyDictionary<Guid, Guid[]> outgoing)
    {
        var pending = new Stack<Guid>();
        var visited = new HashSet<Guid>();
        pending.Push(startNodeId);

        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (!visited.Add(current))
            {
                continue;
            }

            if (current == targetNodeId)
            {
                return true;
            }

            if (!outgoing.TryGetValue(current, out var targets))
            {
                continue;
            }

            foreach (var target in targets)
            {
                pending.Push(target);
            }
        }

        return false;
    }
}

public sealed record GraphCycleAnalysis(
    IReadOnlySet<Guid> NodeIds,
    IReadOnlySet<Guid> ConnectionIds)
{
    public bool HasCycles => ConnectionIds.Count > 0;
}
