using AudioAyatori.Core.Compilation;
using AudioAyatori.Core.Models;
using AudioAyatori.Core.Validation;

namespace AudioAyatori.Core.Tests;

public sealed class GraphValidatorTests
{
    [Fact]
    public void Validate_RejectsDirectedCycle()
    {
        var capture = Node("Capture", NodeKind.Capture);
        var firstMixer = Node("First", NodeKind.Mixer);
        var secondMixer = Node("Second", NodeKind.Mixer);
        var render = Node("Render", NodeKind.Render);
        var profile = Profile(
            new[] { capture, firstMixer, secondMixer, render },
            new[]
            {
                Connection(capture, firstMixer),
                Connection(firstMixer, secondMixer),
                Connection(secondMixer, firstMixer),
                Connection(secondMixer, render),
            });

        var result = new GraphValidator().Validate(profile);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, issue => issue.Code == GraphValidationCodes.Cycle);
        var exception = Assert.Throws<GraphCompilationException>(
            () => new GraphCompiler().Compile(profile));
        Assert.Contains(
            exception.ValidationResult.Errors,
            issue => issue.Code == GraphValidationCodes.Cycle);
    }

    [Fact]
    public void CycleAnalyzer_ReturnsOnlyNodesAndConnectionsInsideCycle()
    {
        var capture = Node("Capture", NodeKind.Capture);
        var firstMixer = Node("First", NodeKind.Mixer);
        var secondMixer = Node("Second", NodeKind.Mixer);
        var render = Node("Render", NodeKind.Render);
        var intoCycle = Connection(capture, firstMixer);
        var firstHalf = Connection(firstMixer, secondMixer);
        var secondHalf = Connection(secondMixer, firstMixer);
        var outOfCycle = Connection(secondMixer, render);
        var profile = Profile(
            new[] { capture, firstMixer, secondMixer, render },
            new[] { intoCycle, firstHalf, secondHalf, outOfCycle });

        var analysis = GraphCycleAnalyzer.Analyze(profile);

        Assert.True(analysis.HasCycles);
        Assert.True(new HashSet<Guid> { firstMixer.Id, secondMixer.Id }
            .SetEquals(analysis.NodeIds));
        Assert.True(new HashSet<Guid> { firstHalf.Id, secondHalf.Id }
            .SetEquals(analysis.ConnectionIds));
    }

    [Fact]
    public void CycleAnalyzer_RecognizesCandidateThatClosesExistingPath()
    {
        var firstMixer = Node("First", NodeKind.Mixer);
        var secondMixer = Node("Second", NodeKind.Mixer);
        var render = Node("Render", NodeKind.Render);
        var profile = Profile(
            new[] { firstMixer, secondMixer, render },
            new[]
            {
                Connection(firstMixer, secondMixer),
                Connection(secondMixer, render),
            });

        Assert.True(GraphCycleAnalyzer.WouldCreateCycle(
            profile,
            secondMixer.Id,
            firstMixer.Id));
        Assert.False(GraphCycleAnalyzer.WouldCreateCycle(
            profile,
            firstMixer.Id,
            render.Id));
    }

    [Fact]
    public void Validate_RejectsConnectionsAgainstPortDirection()
    {
        var capture = Node("Capture", NodeKind.Capture);
        var render = Node("Render", NodeKind.Render);
        var profile = Profile(
            new[] { capture, render },
            new[] { Connection(render, capture) });

        var result = new GraphValidator().Validate(profile);

        Assert.False(result.IsValid);
        Assert.Contains(
            result.Errors,
            issue => issue.Code == GraphValidationCodes.InvalidSourcePort);
        Assert.Contains(
            result.Errors,
            issue => issue.Code == GraphValidationCodes.InvalidTargetPort);
    }

    [Fact]
    public void Validate_ReportsIsolatedNodesAsWarningsWithoutBlockingSaveOrCompile()
    {
        var capture = Node("Unassigned microphone", NodeKind.Capture);
        var profile = Profile(new[] { capture }, Array.Empty<AudioConnection>());

        var result = new GraphValidator().Validate(profile);

        Assert.True(result.IsValid);
        Assert.Contains(
            result.Warnings,
            issue => issue.Code == GraphValidationCodes.IsolatedNode);
        Assert.Empty(new GraphCompiler().Compile(profile).Routes);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(-121d)]
    [InlineData(25d)]
    public void Validate_RejectsUnsafeConnectionGain(double gainDb)
    {
        var capture = Node("Capture", NodeKind.Capture);
        var render = Node("Render", NodeKind.Render);
        var connection = new AudioConnection(
            Guid.NewGuid(),
            capture.Id,
            render.Id,
            gainDb);

        var result = new GraphValidator().Validate(Profile(
            new[] { capture, render },
            new[] { connection }));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, issue =>
            issue.Code is GraphValidationCodes.InvalidGain or
                GraphValidationCodes.GainOutOfRange);
    }

    private static AudioNode Node(string name, NodeKind kind) =>
        new(Guid.NewGuid(), name, kind);

    private static AudioConnection Connection(AudioNode source, AudioNode target) =>
        new(Guid.NewGuid(), source.Id, target.Id);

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
