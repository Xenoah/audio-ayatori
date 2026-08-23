using AudioAyatori.Core.Models;

namespace AudioAyatori.Core.Validation;

/// <summary>
/// Validates graph structure independently from the Windows audio backend.
/// Disconnected nodes are warnings so a profile can be saved while it is being edited.
/// </summary>
public sealed class GraphValidator
{
    public GraphValidationResult Validate(AudioProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        var issues = new List<GraphValidationIssue>();

        ValidateProfile(profile, issues);
        var nodesById = ValidateNodes(profile.Nodes, issues);
        var usableConnections = ValidateConnections(profile.Connections, nodesById, issues);
        ValidateAcyclic(nodesById.Keys, usableConnections, issues);
        ValidateConnectivity(nodesById.Values, usableConnections, issues);

        return new GraphValidationResult(issues);
    }

    private static void ValidateProfile(
        AudioProfile profile,
        ICollection<GraphValidationIssue> issues)
    {
        if (profile.Id == Guid.Empty)
        {
            issues.Add(Error(
                GraphValidationCodes.EmptyProfileId,
                "The profile ID cannot be empty."));
        }

        if (string.IsNullOrWhiteSpace(profile.Name))
        {
            issues.Add(Error(
                GraphValidationCodes.EmptyProfileName,
                "The profile name cannot be empty."));
        }
    }

    private static IReadOnlyDictionary<Guid, AudioNode> ValidateNodes(
        IReadOnlyList<AudioNode> nodes,
        ICollection<GraphValidationIssue> issues)
    {
        var nodesById = new Dictionary<Guid, AudioNode>();

        foreach (var node in nodes)
        {
            if (node.Id == Guid.Empty)
            {
                issues.Add(Error(
                    GraphValidationCodes.EmptyNodeId,
                    $"Node '{node.Name}' has an empty ID.",
                    nodeId: node.Id));
            }

            if (!nodesById.TryAdd(node.Id, node))
            {
                issues.Add(Error(
                    GraphValidationCodes.DuplicateNodeId,
                    $"Node ID '{node.Id}' is used more than once.",
                    nodeId: node.Id));
            }

            if (string.IsNullOrWhiteSpace(node.Name))
            {
                issues.Add(Error(
                    GraphValidationCodes.EmptyNodeName,
                    $"Node '{node.Id}' must have a name.",
                    nodeId: node.Id));
            }
        }

        return nodesById;
    }

    private static IReadOnlyList<AudioConnection> ValidateConnections(
        IReadOnlyList<AudioConnection> connections,
        IReadOnlyDictionary<Guid, AudioNode> nodesById,
        ICollection<GraphValidationIssue> issues)
    {
        var connectionIds = new HashSet<Guid>();
        var endpointPairs = new HashSet<(Guid Source, Guid Target)>();
        var usableConnections = new List<AudioConnection>();

        foreach (var connection in connections)
        {
            if (connection.Id == Guid.Empty)
            {
                issues.Add(Error(
                    GraphValidationCodes.EmptyConnectionId,
                    "A connection has an empty ID.",
                    connectionId: connection.Id));
            }

            if (!connectionIds.Add(connection.Id))
            {
                issues.Add(Error(
                    GraphValidationCodes.DuplicateConnectionId,
                    $"Connection ID '{connection.Id}' is used more than once.",
                    connectionId: connection.Id));
            }

            var hasSource = nodesById.TryGetValue(connection.SourceNodeId, out var source);
            var hasTarget = nodesById.TryGetValue(connection.TargetNodeId, out var target);

            if (!hasSource)
            {
                issues.Add(Error(
                    GraphValidationCodes.MissingSourceNode,
                    $"Connection '{connection.Id}' references missing source node " +
                    $"'{connection.SourceNodeId}'.",
                    connectionId: connection.Id));
            }

            if (!hasTarget)
            {
                issues.Add(Error(
                    GraphValidationCodes.MissingTargetNode,
                    $"Connection '{connection.Id}' references missing target node " +
                    $"'{connection.TargetNodeId}'.",
                    connectionId: connection.Id));
            }

            if (!double.IsFinite(connection.GainDb))
            {
                issues.Add(Error(
                    GraphValidationCodes.InvalidGain,
                    $"Connection '{connection.Id}' has a non-finite gain.",
                    connectionId: connection.Id));
            }
            else if (connection.GainDb is < -120d or > 24d)
            {
                issues.Add(Error(
                    GraphValidationCodes.GainOutOfRange,
                    $"Connection '{connection.Id}' gain must be between -120 dB and +24 dB.",
                    connectionId: connection.Id));
            }

            if (connection.SourceNodeId == connection.TargetNodeId)
            {
                issues.Add(Error(
                    GraphValidationCodes.SelfConnection,
                    $"Connection '{connection.Id}' connects a node to itself.",
                    nodeId: connection.SourceNodeId,
                    connectionId: connection.Id));
            }

            if (!endpointPairs.Add((connection.SourceNodeId, connection.TargetNodeId)))
            {
                issues.Add(Error(
                    GraphValidationCodes.DuplicateConnection,
                    "Only one direct connection is allowed between the same two nodes.",
                    connectionId: connection.Id));
            }

            if (source is { Kind: NodeKind.Render })
            {
                issues.Add(Error(
                    GraphValidationCodes.InvalidSourcePort,
                    $"Render node '{source.Name}' has no output port.",
                    nodeId: source.Id,
                    connectionId: connection.Id));
            }

            if (target is { Kind: NodeKind.Capture or NodeKind.Loopback })
            {
                issues.Add(Error(
                    GraphValidationCodes.InvalidTargetPort,
                    $"{target.Kind} node '{target.Name}' has no input port.",
                    nodeId: target.Id,
                    connectionId: connection.Id));
            }

            if (hasSource && hasTarget && connection.SourceNodeId != connection.TargetNodeId)
            {
                usableConnections.Add(connection);
            }
        }

        return usableConnections;
    }

    private static void ValidateAcyclic(
        IEnumerable<Guid> nodeIds,
        IReadOnlyList<AudioConnection> connections,
        ICollection<GraphValidationIssue> issues)
    {
        var adjacency = nodeIds.ToDictionary(id => id, _ => new List<Guid>());
        foreach (var connection in connections)
        {
            adjacency[connection.SourceNodeId].Add(connection.TargetNodeId);
        }

        var states = adjacency.Keys.ToDictionary(id => id, _ => VisitState.Unvisited);
        foreach (var nodeId in adjacency.Keys)
        {
            if (states[nodeId] == VisitState.Unvisited &&
                ContainsCycle(nodeId, adjacency, states, out var cycleNodeId))
            {
                issues.Add(Error(
                    GraphValidationCodes.Cycle,
                    $"The graph contains a directed cycle through node '{cycleNodeId}'.",
                    nodeId: cycleNodeId));
                return;
            }
        }
    }

    private static bool ContainsCycle(
        Guid nodeId,
        IReadOnlyDictionary<Guid, List<Guid>> adjacency,
        IDictionary<Guid, VisitState> states,
        out Guid cycleNodeId)
    {
        states[nodeId] = VisitState.Visiting;

        foreach (var targetId in adjacency[nodeId])
        {
            if (states[targetId] == VisitState.Visiting)
            {
                cycleNodeId = targetId;
                return true;
            }

            if (states[targetId] == VisitState.Unvisited &&
                ContainsCycle(targetId, adjacency, states, out cycleNodeId))
            {
                return true;
            }
        }

        states[nodeId] = VisitState.Visited;
        cycleNodeId = Guid.Empty;
        return false;
    }

    private static void ValidateConnectivity(
        IEnumerable<AudioNode> nodes,
        IReadOnlyList<AudioConnection> connections,
        ICollection<GraphValidationIssue> issues)
    {
        var incoming = connections
            .GroupBy(connection => connection.TargetNodeId)
            .ToDictionary(group => group.Key, group => group.Count());
        var outgoing = connections
            .GroupBy(connection => connection.SourceNodeId)
            .ToDictionary(group => group.Key, group => group.Count());

        foreach (var node in nodes)
        {
            var incomingCount = incoming.GetValueOrDefault(node.Id);
            var outgoingCount = outgoing.GetValueOrDefault(node.Id);

            if (incomingCount == 0 && outgoingCount == 0)
            {
                issues.Add(Warning(
                    GraphValidationCodes.IsolatedNode,
                    $"Node '{node.Name}' is isolated.",
                    node.Id));
                continue;
            }

            switch (node.Kind)
            {
                case NodeKind.Capture or NodeKind.Loopback when outgoingCount == 0:
                    issues.Add(Warning(
                        GraphValidationCodes.SourceNotConnected,
                        $"Source node '{node.Name}' does not feed any node.",
                        node.Id));
                    break;
                case NodeKind.Render when incomingCount == 0:
                    issues.Add(Warning(
                        GraphValidationCodes.RenderNotConnected,
                        $"Render node '{node.Name}' has no input.",
                        node.Id));
                    break;
                case NodeKind.Mixer:
                    if (incomingCount == 0)
                    {
                        issues.Add(Warning(
                            GraphValidationCodes.MixerInputMissing,
                            $"Mixer '{node.Name}' has no input.",
                            node.Id));
                    }

                    if (outgoingCount == 0)
                    {
                        issues.Add(Warning(
                            GraphValidationCodes.MixerOutputMissing,
                            $"Mixer '{node.Name}' has no output.",
                            node.Id));
                    }

                    break;
            }
        }
    }

    private static GraphValidationIssue Error(
        string code,
        string message,
        Guid? nodeId = null,
        Guid? connectionId = null) =>
        new(GraphIssueSeverity.Error, code, message, nodeId, connectionId);

    private static GraphValidationIssue Warning(
        string code,
        string message,
        Guid? nodeId = null) =>
        new(GraphIssueSeverity.Warning, code, message, nodeId);

    private enum VisitState
    {
        Unvisited,
        Visiting,
        Visited,
    }
}
