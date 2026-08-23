using AudioAyatori.Core.Models;
using AudioAyatori.Core.Validation;

namespace AudioAyatori.Core.Compilation;

/// <summary>
/// Flattens a validated DAG into source-to-render routes. Gain is additive in
/// decibels and mute is propagated with logical OR across each path.
/// </summary>
public sealed class GraphCompiler
{
    private readonly GraphValidator _validator;

    public GraphCompiler()
        : this(new GraphValidator())
    {
    }

    public GraphCompiler(GraphValidator validator)
    {
        _validator = validator ?? throw new ArgumentNullException(nameof(validator));
    }

    public CompiledGraph Compile(AudioProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        var validationResult = _validator.Validate(profile);
        if (!validationResult.IsValid)
        {
            throw new GraphCompilationException(validationResult);
        }

        var nodesById = profile.Nodes.ToDictionary(node => node.Id);
        var outgoing = profile.Connections
            .GroupBy(connection => connection.SourceNodeId)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<AudioConnection>)group.ToArray());
        var routes = new List<CompiledAudioRoute>();

        foreach (var source in profile.Nodes.Where(IsSource))
        {
            FlattenFrom(
                source,
                source,
                nodesById,
                outgoing,
                new[] { source.Id },
                Array.Empty<Guid>(),
                gainDb: 0d,
                muted: false,
                routes);
        }

        var routesByRender = routes
            .GroupBy(route => route.RenderNodeId)
            .ToDictionary(group => group.Key, group => group.ToArray());
        var renderMixes = profile.Nodes
            .Where(node => node.Kind == NodeKind.Render)
            .Select(render => new CompiledRenderMix(
                render.Id,
                routesByRender.GetValueOrDefault(render.Id) ??
                Array.Empty<CompiledAudioRoute>()))
            .ToArray();

        return new CompiledGraph(profile.Id, routes, renderMixes);
    }

    private static void FlattenFrom(
        AudioNode source,
        AudioNode current,
        IReadOnlyDictionary<Guid, AudioNode> nodesById,
        IReadOnlyDictionary<Guid, IReadOnlyList<AudioConnection>> outgoing,
        IReadOnlyList<Guid> nodePath,
        IReadOnlyList<Guid> connectionPath,
        double gainDb,
        bool muted,
        ICollection<CompiledAudioRoute> routes)
    {
        if (current.Kind == NodeKind.Render)
        {
            routes.Add(new CompiledAudioRoute(
                source.Id,
                source.Kind,
                current.Id,
                nodePath,
                connectionPath,
                gainDb,
                muted));
            return;
        }

        if (!outgoing.TryGetValue(current.Id, out var nextConnections))
        {
            return;
        }

        foreach (var connection in nextConnections)
        {
            var target = nodesById[connection.TargetNodeId];
            FlattenFrom(
                source,
                target,
                nodesById,
                outgoing,
                Append(nodePath, target.Id),
                Append(connectionPath, connection.Id),
                gainDb + connection.GainDb,
                muted || connection.Muted,
                routes);
        }
    }

    private static Guid[] Append(IReadOnlyList<Guid> values, Guid value)
    {
        var result = new Guid[values.Count + 1];
        for (var index = 0; index < values.Count; index++)
        {
            result[index] = values[index];
        }

        result[^1] = value;
        return result;
    }

    private static bool IsSource(AudioNode node) =>
        node.Kind is NodeKind.Capture or NodeKind.Loopback;
}
