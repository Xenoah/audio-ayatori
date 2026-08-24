using System.IO.Pipes;
using System.Text;

namespace AudioAyatori.DriverClient;

public sealed class NamedPipePortControlClient : IPortControlClient
{
    private static readonly TimeSpan DefaultConnectionTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan DefaultResponseTimeout = TimeSpan.FromSeconds(15);
    private readonly string _pipeName;
    private readonly TimeSpan _connectionTimeout;
    private readonly TimeSpan _responseTimeout;

    public NamedPipePortControlClient(
        string pipeName = PortControlProtocol.PipeName,
        TimeSpan? connectionTimeout = null,
        TimeSpan? responseTimeout = null)
    {
        if (string.IsNullOrWhiteSpace(pipeName))
        {
            throw new ArgumentException("A pipe name is required.", nameof(pipeName));
        }

        _pipeName = pipeName;
        _connectionTimeout = connectionTimeout ?? DefaultConnectionTimeout;
        _responseTimeout = responseTimeout ?? DefaultResponseTimeout;
    }

    public async Task<VirtualCableInfo> CreateCableAsync(
        string name,
        CancellationToken cancellationToken = default)
    {
        var response = await SendAsync(PortControlRequest.Create(name), cancellationToken)
            .ConfigureAwait(false);
        return response.Ports.SingleOrDefault()
            ?? throw new PortControlException(
                "invalid_response",
                "The service created a cable but did not return its descriptor.");
    }

    public async Task<IReadOnlyList<VirtualCableInfo>> ListCablesAsync(
        CancellationToken cancellationToken = default)
    {
        var response = await SendAsync(PortControlRequest.List(), cancellationToken)
            .ConfigureAwait(false);
        return response.Ports;
    }

    public async Task RemoveCableAsync(
        Guid portId,
        CancellationToken cancellationToken = default)
    {
        _ = await SendAsync(PortControlRequest.Remove(portId), cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<PortControlResponse> SendAsync(
        PortControlRequest request,
        CancellationToken cancellationToken)
    {
        using var pipe = new NamedPipeClientStream(
            ".",
            _pipeName,
            PipeDirection.InOut,
            PipeOptions.Asynchronous);
        using var connectTimeout = new CancellationTokenSource(_connectionTimeout);
        using var connectCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            connectTimeout.Token);

        try
        {
            await pipe.ConnectAsync(connectCancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new PortControlException(
                "service_unavailable",
                "Audio Ayatori Control Serviceに接続できません。サービスが起動しているか確認してください。",
                exception);
        }
        catch (IOException exception)
        {
            throw new PortControlException(
                "service_unavailable",
                "Audio Ayatori Control Serviceに接続できません。",
                exception);
        }

        await using var writer = new StreamWriter(
            pipe,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true),
            bufferSize: 1024,
            leaveOpen: true)
        {
            AutoFlush = true,
            NewLine = "\n",
        };
        using var reader = new StreamReader(
            pipe,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true),
            detectEncodingFromByteOrderMarks: false,
            bufferSize: 1024,
            leaveOpen: true);
        using var responseTimeout = new CancellationTokenSource(_responseTimeout);
        using var responseCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            responseTimeout.Token);

        await writer.WriteLineAsync(PortControlProtocol.SerializeRequest(request))
            .ConfigureAwait(false);
        string? responseJson;
        try
        {
            responseJson = await reader.ReadLineAsync(responseCancellation.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new PortControlException(
                "service_timeout",
                "Audio Ayatori Control Serviceから時間内に応答がありませんでした。",
                exception);
        }
        if (responseJson is null)
        {
            throw new PortControlException(
                "connection_closed",
                "The control service closed the connection without a response.");
        }

        var response = PortControlProtocol.DeserializeResponse(responseJson);
        if (response.RequestId != request.RequestId)
        {
            throw new PortControlException(
                "request_mismatch",
                "The control response does not match the request.");
        }

        if (!response.Ok)
        {
            throw new PortControlException(
                response.ErrorCode ?? "operation_failed",
                response.Message ?? "The virtual-cable operation failed.");
        }

        return response;
    }
}

public sealed class PortControlException : Exception
{
    public PortControlException(string errorCode, string message)
        : base(message)
    {
        ErrorCode = errorCode;
    }

    public PortControlException(string errorCode, string message, Exception innerException)
        : base(message, innerException)
    {
        ErrorCode = errorCode;
    }

    public string ErrorCode { get; }
}
