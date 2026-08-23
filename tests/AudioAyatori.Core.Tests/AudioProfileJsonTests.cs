using AudioAyatori.Core.Models;
using AudioAyatori.Core.Serialization;

namespace AudioAyatori.Core.Tests;

public sealed class AudioProfileJsonTests
{
    [Fact]
    public void SerializeAndDeserialize_RoundTripsProfileAndStringEnums()
    {
        var source = new AudioNode(
            Guid.NewGuid(),
            "Desktop",
            NodeKind.Loopback,
            "device-1",
            X: 120.5d,
            Y: -42.25d);
        var render = new AudioNode(Guid.NewGuid(), "Cable", NodeKind.Render, "device-2");
        var connection = new AudioConnection(
            Guid.NewGuid(),
            source.Id,
            render.Id,
            GainDb: -2.25d,
            Muted: true);
        var profile = new AudioProfile
        {
            Id = Guid.NewGuid(),
            Name = "Streaming",
            Nodes = new[] { source, render },
            Connections = new[] { connection },
        };

        var json = AudioProfileJson.Serialize(profile);
        var restored = AudioProfileJson.Deserialize(json);

        Assert.Contains("\"kind\": \"loopback\"", json);
        Assert.Equal(profile.Id, restored.Id);
        Assert.Equal(profile.Name, restored.Name);
        Assert.Equal(profile.Nodes.ToArray(), restored.Nodes.ToArray());
        Assert.Equal(profile.Connections.ToArray(), restored.Connections.ToArray());
        Assert.Equal(120.5d, restored.Nodes[0].X);
        Assert.Equal(-42.25d, restored.Nodes[0].Y);
    }
}
