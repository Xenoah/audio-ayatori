using System.Text.Json.Serialization;

namespace AudioAyatori.DriverClient;

public enum VirtualCableState : uint
{
    Unknown = 0,
    Initializing = 1,
    Ready = 2,
    Removing = 3,
}

public sealed record VirtualCableDefinition(
    Guid PortId,
    string Name,
    int SampleRate = 48_000,
    int Channels = 2);

public sealed record VirtualCableInfo(
    Guid PortId,
    string Name,
    int SampleRate,
    int Channels,
    VirtualCableState State,
    uint ActiveRenderStreams,
    uint ActiveCaptureStreams)
{
    [JsonIgnore]
    public string FormatLabel => $"{SampleRate / 1000d:0.#} kHz / {Channels} ch";

    [JsonIgnore]
    public string StateLabel => State switch
    {
        VirtualCableState.Initializing => "初期化中",
        VirtualCableState.Ready => "使用可能",
        VirtualCableState.Removing => "削除中",
        _ => "状態不明",
    };

    [JsonIgnore]
    public string ActivityLabel =>
        $"render {ActiveRenderStreams} / capture {ActiveCaptureStreams}";
}
