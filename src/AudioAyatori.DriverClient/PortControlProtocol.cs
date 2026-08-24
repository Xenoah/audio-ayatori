using System.Text.Json;
using System.Text.Json.Serialization;

namespace AudioAyatori.DriverClient;

public static class PortControlProtocol
{
    public const string PipeName = "AudioAyatori.PortControl.v1";
    public const int MaximumMessageCharacters = 16 * 1024;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static PortControlRequest DeserializeRequest(string json)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > MaximumMessageCharacters)
        {
            throw new PortControlProtocolException(
                "invalid_request",
                "The control request is empty or too large.");
        }

        try
        {
            return JsonSerializer.Deserialize<PortControlRequest>(json, SerializerOptions)
                ?? throw new PortControlProtocolException(
                    "invalid_request",
                    "The control request is empty.");
        }
        catch (JsonException exception)
        {
            throw new PortControlProtocolException(
                "invalid_json",
                "The control request is not valid JSON.",
                exception);
        }
    }

    public static PortControlResponse DeserializeResponse(string json)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > MaximumMessageCharacters)
        {
            throw new PortControlProtocolException(
                "invalid_response",
                "The control service returned an empty or oversized response.");
        }

        try
        {
            return JsonSerializer.Deserialize<PortControlResponse>(json, SerializerOptions)
                ?? throw new PortControlProtocolException(
                    "invalid_response",
                    "The control service returned an empty response.");
        }
        catch (JsonException exception)
        {
            throw new PortControlProtocolException(
                "invalid_response",
                "The control service returned invalid JSON.",
                exception);
        }
    }

    public static string SerializeRequest(PortControlRequest request) =>
        JsonSerializer.Serialize(request, SerializerOptions);

    public static string SerializeResponse(PortControlResponse response) =>
        JsonSerializer.Serialize(response, SerializerOptions);
}

public sealed record PortControlRequest
{
    public Guid RequestId { get; init; }

    public string? Operation { get; init; }

    public string? Name { get; init; }

    public int? SampleRate { get; init; }

    public int? Channels { get; init; }

    public Guid? PortId { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? UnrecognizedProperties { get; init; }

    public static PortControlRequest Create(string name) => new()
    {
        RequestId = Guid.NewGuid(),
        Operation = "create",
        Name = name,
        SampleRate = 48_000,
        Channels = 2,
    };

    public static PortControlRequest List() => new()
    {
        RequestId = Guid.NewGuid(),
        Operation = "list",
    };

    public static PortControlRequest Remove(Guid portId) => new()
    {
        RequestId = Guid.NewGuid(),
        Operation = "remove",
        PortId = portId,
    };
}

public sealed record PortControlResponse
{
    public Guid RequestId { get; init; }

    public bool Ok { get; init; }

    public string? ErrorCode { get; init; }

    public string? Message { get; init; }

    public IReadOnlyList<VirtualCableInfo> Ports { get; init; } = [];

    public static PortControlResponse Success(
        Guid requestId,
        IReadOnlyList<VirtualCableInfo>? ports = null,
        string? message = null) => new()
    {
        RequestId = requestId,
        Ok = true,
        Message = message,
        Ports = ports ?? [],
    };

    public static PortControlResponse Failure(
        Guid requestId,
        string errorCode,
        string message) => new()
    {
        RequestId = requestId,
        Ok = false,
        ErrorCode = errorCode,
        Message = message,
    };
}

public sealed class PortControlProtocolException : Exception
{
    public PortControlProtocolException(string errorCode, string message)
        : base(message)
    {
        ErrorCode = errorCode;
    }

    public PortControlProtocolException(string errorCode, string message, Exception innerException)
        : base(message, innerException)
    {
        ErrorCode = errorCode;
    }

    public string ErrorCode { get; }
}
