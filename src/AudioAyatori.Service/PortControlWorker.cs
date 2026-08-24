using System.IO.Pipes;
using System.Text;
using AudioAyatori.DriverClient;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AudioAyatori.Service;

public sealed class PortControlWorker : BackgroundService
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);
    private readonly IPipeServerFactory _pipeServerFactory;
    private readonly CableControlService _control;
    private readonly ILogger<PortControlWorker> _logger;

    public PortControlWorker(
        IPipeServerFactory pipeServerFactory,
        CableControlService control,
        ILogger<PortControlWorker> logger)
    {
        _pipeServerFactory = pipeServerFactory;
        _control = control;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            using var pipe = _pipeServerFactory.Create();
            try
            {
                await pipe.WaitForConnectionAsync(stoppingToken).ConfigureAwait(false);
                using var requestTimeout = new CancellationTokenSource(RequestTimeout);
                using var requestCancellation = CancellationTokenSource.CreateLinkedTokenSource(
                    stoppingToken,
                    requestTimeout.Token);
                await ProcessConnectionAsync(pipe, requestCancellation.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (OperationCanceledException)
            {
                _logger.LogWarning("A port-control request exceeded the 15-second deadline.");
            }
            catch (IOException exception)
            {
                _logger.LogDebug(exception, "A port-control pipe client disconnected.");
            }
        }
    }

    private async Task ProcessConnectionAsync(
        NamedPipeServerStream pipe,
        CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(
            pipe,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true),
            detectEncodingFromByteOrderMarks: false,
            bufferSize: 1024,
            leaveOpen: true);
        await using var writer = new StreamWriter(
            pipe,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true),
            bufferSize: 1024,
            leaveOpen: true)
        {
            AutoFlush = true,
            NewLine = "\n",
        };

        PortControlResponse response;
        try
        {
            var requestJson = await ReadBoundedLineAsync(reader, cancellationToken)
                .ConfigureAwait(false);
            if (requestJson is null)
            {
                return;
            }

            var request = PortControlProtocol.DeserializeRequest(requestJson);
            response = await _control.ExecuteAsync(request, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (PortControlProtocolException exception)
        {
            response = PortControlResponse.Failure(Guid.Empty, exception.ErrorCode, exception.Message);
        }
        catch (DecoderFallbackException)
        {
            response = PortControlResponse.Failure(
                Guid.Empty,
                "invalid_encoding",
                "The request must be UTF-8.");
        }

        await writer.WriteLineAsync(PortControlProtocol.SerializeResponse(response))
            .ConfigureAwait(false);
    }

    private static async Task<string?> ReadBoundedLineAsync(
        StreamReader reader,
        CancellationToken cancellationToken)
    {
        var builder = new StringBuilder();
        var character = new char[1];
        while (builder.Length <= PortControlProtocol.MaximumMessageCharacters)
        {
            var read = await reader.ReadAsync(character.AsMemory(), cancellationToken)
                .ConfigureAwait(false);
            if (read == 0)
            {
                return builder.Length == 0 ? null : builder.ToString();
            }

            if (character[0] == '\n')
            {
                if (builder.Length > 0 && builder[^1] == '\r')
                {
                    builder.Length--;
                }

                return builder.ToString();
            }

            builder.Append(character[0]);
        }

        throw new PortControlProtocolException(
            "request_too_large",
            "The control request exceeds 16 KiB.");
    }
}
