using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using PrsMon.Infrastructure.Sync;

namespace PrsMon.Desktop;

public sealed class WifiSyncReceiver : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly IReadOnlyList<IPAddress> _bindAddresses;
    private readonly int _port;
    private readonly Func<WifiSyncRequest, Task<WifiSyncResponse>> _handler;
    private readonly Func<WifiPairingRequest, Task<WifiPairingResponse>> _pairingHandler;
    private readonly Func<WifiStatusRequest, Task<WifiStatusResponse>> _statusHandler;
    private readonly List<TcpListener> _listeners = new();
    private readonly List<Task> _acceptLoops = new();
    private readonly List<string> _bindingErrors = new();
    private CancellationTokenSource? _cts;

    public WifiSyncReceiver(
        IReadOnlyList<IPAddress> bindAddresses,
        int port,
        Func<WifiSyncRequest, Task<WifiSyncResponse>> handler,
        Func<WifiPairingRequest, Task<WifiPairingResponse>> pairingHandler,
        Func<WifiStatusRequest, Task<WifiStatusResponse>> statusHandler)
    {
        _bindAddresses = bindAddresses.Count > 0 ? bindAddresses : [IPAddress.Loopback];
        _port = port;
        _handler = handler;
        _pairingHandler = pairingHandler;
        _statusHandler = statusHandler;
    }

    public int Port => _port;
    public IReadOnlyList<IPAddress> BoundAddresses => _bindAddresses;
    public IReadOnlyList<string> BindingErrors => _bindingErrors;
    public int ActiveListenerCount => _listeners.Count;

    public void Start()
    {
        if (_listeners.Count > 0)
        {
            return;
        }

        _cts = new CancellationTokenSource();
        _bindingErrors.Clear();
        foreach (var address in _bindAddresses)
        {
            try
            {
                var listener = new TcpListener(address, _port);
                listener.Start();
                _listeners.Add(listener);
                _acceptLoops.Add(AcceptLoopAsync(listener, _cts.Token));
            }
            catch (SocketException ex)
            {
                _bindingErrors.Add($"{address}:{_port} - {ex.SocketErrorCode}");
            }
        }
    }

    public void Stop()
    {
        _cts?.Cancel();
        foreach (var listener in _listeners)
        {
            listener.Stop();
        }

        _listeners.Clear();
        _acceptLoops.Clear();
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var client = await listener.AcceptTcpClientAsync(cancellationToken);
                _ = Task.Run(() => HandleClientAsync(client, cancellationToken), CancellationToken.None);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                await Task.Delay(500, cancellationToken);
            }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken cancellationToken)
    {
        using (client)
        await using (var stream = client.GetStream())
        {
            WifiSyncResponse response;
            try
            {
                var requestBody = await ReadHttpBodyAsync(stream, cancellationToken);
                if (requestBody is null)
                {
                    response = new WifiSyncResponse(false, false, "Invalid HTTP request.");
                }
                else if (requestBody.Path == "/status")
                {
                    var statusRequest = JsonSerializer.Deserialize<WifiStatusRequest>(requestBody.Body, JsonOptions)
                        ?? new WifiStatusRequest(null, null);
                    var statusResponse = await _statusHandler(statusRequest);
                    await WriteHttpJsonAsync(stream, statusResponse, cancellationToken);
                    return;
                }
                else if (requestBody.Path == "/pair")
                {
                    var pairRequest = JsonSerializer.Deserialize<WifiPairingRequest>(requestBody.Body, JsonOptions);
                    WifiPairingResponse pairResponse;
                    if (pairRequest is null)
                    {
                        pairResponse = new WifiPairingResponse(false, "Invalid pairing request.");
                    }
                    else
                    {
                        pairResponse = await _pairingHandler(pairRequest);
                    }

                    await WriteHttpJsonAsync(stream, pairResponse, cancellationToken);
                    return;
                }
                else
                {
                    var request = JsonSerializer.Deserialize<WifiSyncRequest>(requestBody.Body, JsonOptions);
                    if (request is null)
                    {
                        response = new WifiSyncResponse(false, false, "Invalid sync request.");
                    }
                    else
                    {
                        response = await _handler(request);
                    }
                }
            }
            catch (Exception ex)
            {
                response = new WifiSyncResponse(false, false, ex.Message);
            }

            await WriteHttpJsonAsync(stream, response, cancellationToken);
        }
    }

    private static async Task<HttpRequestBody?> ReadHttpBodyAsync(Stream stream, CancellationToken cancellationToken)
    {
        using var headerBuffer = new MemoryStream();
        var last = new Queue<byte>(4);
        var one = new byte[1];

        while (true)
        {
            var read = await stream.ReadAsync(one, cancellationToken);
            if (read == 0)
            {
                return null;
            }

            headerBuffer.WriteByte(one[0]);
            last.Enqueue(one[0]);
            if (last.Count > 4)
            {
                last.Dequeue();
            }

            if (last.Count == 4 && last.SequenceEqual(new byte[] { 13, 10, 13, 10 }))
            {
                break;
            }
        }

        var headers = Encoding.ASCII.GetString(headerBuffer.ToArray());
        var firstLine = headers.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (firstLine is null)
        {
            return null;
        }

        var parts = firstLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || !string.Equals(parts[0], "POST", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var path = parts[1].TrimEnd('/');
        if (path.Length == 0)
        {
            path = "/";
        }

        if (path is not "/sync" and not "/pair" and not "/status")
        {
            return null;
        }

        var contentLength = 0;
        foreach (var line in headers.Split("\r\n", StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = line.IndexOf(':', StringComparison.Ordinal);
            if (separator <= 0)
            {
                continue;
            }

            var name = line[..separator].Trim();
            var value = line[(separator + 1)..].Trim();
            if (string.Equals(name, "Content-Length", StringComparison.OrdinalIgnoreCase))
            {
                _ = int.TryParse(value, out contentLength);
            }
        }

        if (contentLength <= 0)
        {
            return null;
        }

        var body = new byte[contentLength];
        var offset = 0;
        while (offset < contentLength)
        {
            var read = await stream.ReadAsync(body.AsMemory(offset, contentLength - offset), cancellationToken);
            if (read == 0)
            {
                return null;
            }

            offset += read;
        }

        return new HttpRequestBody(path, Encoding.UTF8.GetString(body));
    }

    private static async Task WriteHttpJsonAsync(
        Stream stream,
        object response,
        CancellationToken cancellationToken)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(response, response.GetType(), JsonOptions);
        var header = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(header, cancellationToken);
        await stream.WriteAsync(body, cancellationToken);
    }

    public void Dispose()
    {
        Stop();
        _cts?.Dispose();
    }
}

internal sealed record HttpRequestBody(string Path, string Body);
