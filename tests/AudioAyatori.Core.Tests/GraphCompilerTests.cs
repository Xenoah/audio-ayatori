using AudioAyatori.Core.Compilation;
using AudioAyatori.Core.Models;

namespace AudioAyatori.Core.Tests;

public sealed class GraphCompilerTests
{
    [Fact]
    public void Compile_FlattensOneSourceBranchedToMultipleRenders()
    {
        var source = Node("Microphone", NodeKind.Capture);
        var headphones = Node("Headphones", NodeKind.Render);
        var recorder = Node("Recorder", NodeKind.Render);
        var profile = Profile(
            new[] { source, headphones, recorder },
            new[]
            {
                Connection(source, headphones),
                Connection(source, recorder),
            });

        var compiled = new GraphCompiler().Compile(profile);

        Assert.Equal(2, compiled.Routes.Count);
        Assert.Contains(compiled.Routes, route =>
            route.SourceNodeId == source.Id && route.RenderNodeId == headphones.Id);
        Assert.Contains(compiled.Routes, route =>
            route.SourceNodeId == source.Id && route.RenderNodeId == recorder.Id);
        Assert.All(compiled.RenderMixes, mix => Assert.Single(mix.Inputs));
    }

    [Fact]
    public void Compile_GroupsMultipleSourcesAsOneRenderMix()
    {
        var microphone = Node("Microphone", NodeKind.Capture);
        var desktop = Node("Desktop", NodeKind.Loopback);
        var mixer = Node("Broadcast mix", NodeKind.Mixer);
        var render = Node("Virtual output", NodeKind.Render);
        var profile = Profile(
            new[] { microphone, desktop, mixer, render },
            new[]
            {
                Connection(microphone, mixer),
                Connection(desktop, mixer),
                Connection(mixer, render),
            });

        var compiled = new GraphCompiler().Compile(profile);

        var renderMix = Assert.Single(compiled.RenderMixes);
        Assert.True(renderMix.RequiresMixing);
        Assert.Equal(2, renderMix.Inputs.Count);
        Assert.Contains(renderMix.Inputs, route => route.SourceNodeId == microphone.Id);
        Assert.Contains(renderMix.Inputs, route => route.SourceNodeId == desktop.Id);
        Assert.All(renderMix.Inputs, route => Assert.Equal(2, route.ConnectionPath.Count));
    }

    [Fact]
    public void Compile_AddsPathGainsAndPropagatesMute()
    {
        var source = Node("Microphone", NodeKind.Capture);
        var mixer = Node("Mixer", NodeKind.Mixer);
        var render = Node("Speakers", NodeKind.Render);
        var profile = Profile(
            new[] { source, mixer, render },
            new[]
            {
                Connection(source, mixer, gainDb: -6d),
                Connection(mixer, render, gainDb: 1.5d, muted: true),
            });

        var route = Assert.Single(new GraphCompiler().Compile(profile).Routes);

        Assert.Equal(-4.5d, route.GainDb, precision: 10);
        Assert.True(route.Muted);
        Assert.Equal(new[] { source.Id, mixer.Id, render.Id }, route.NodePath);
    }

    private static AudioNode Node(string name, NodeKind kind) =>
        new(Guid.NewGuid(), name, kind);

    private static AudioConnection Connection(
        AudioNode source,
        AudioNode target,
        double gainDb = 0d,
        bool muted = false) =>
        new(Guid.NewGuid(), source.Id, target.Id, gainDb, muted);

    private static AudioProfile Profile(
        IReadOnlyList<AudioNode> nodes,
        IReadOnlyList<AudioConnection> connections) =>
        new()
        {
            Id = Guid.NewGuid(),
            Name = "Test",
            Nodes = nodes,
            Connections = connections,
        };
}
