using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace PrsMon.Desktop;

public sealed class LanDiscoveryResponder : IDisposable
{
    public const int DiscoveryPort = 53982;
    public const string DiscoveryRequest = "PRSMON_DISCOVER_V1";

    private readonly IReadOnlyList<IPAddress> _bindAddresses;
    private readonly Func<IPAddress, string> _endpointFactory;
    private readonly List<UdpClient> _clients = new();
    private readonly List<Task> _listenTasks = new();
    private readonly List<string> _bindingErrors = new();
    private CancellationTokenSource? _cts;

    public IReadOnlyList<string> BindingErrors => _bindingErrors;
    public int ActiveResponderCount => _clients.Count;

    public LanDiscoveryResponder(IReadOnlyList<IPAddress> bindAddresses, Func<IPAddress, string> endpointFactory)
    {
        _bindAddresses = bindAddresses.Count > 0 ? bindAddresses : [IPAddress.Loopback];
        _endpointFactory = endpointFactory;
    }

    public void Start()
    {
        if (_clients.Count > 0)
        {
            return;
        }

        _cts = new CancellationTokenSource();
        _bindingErrors.Clear();
        foreach (var address in _bindAddresses)
        {
            try
            {
                var client = new UdpClient(AddressFamily.InterNetwork)
                {
                    EnableBroadcast = true
                };
                client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                client.Client.Bind(new IPEndPoint(address, DiscoveryPort));
                _clients.Add(client);
                _listenTasks.Add(ListenAsync(client, address, _cts.Token));
            }
            catch (SocketException ex)
            {
                _bindingErrors.Add($"{address}:{DiscoveryPort} - {ex.SocketErrorCode}");
            }
        }
    }

    public void Stop()
    {
        _cts?.Cancel();
        foreach (var client in _clients)
        {
            client.Dispose();
        }

        _clients.Clear();
        _listenTasks.Clear();
    }

    private async Task ListenAsync(UdpClient client, IPAddress bindAddress, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var result = await client.ReceiveAsync(cancellationToken);
                var request = Encoding.UTF8.GetString(result.Buffer).Trim();
                if (!string.Equals(request, DiscoveryRequest, StringComparison.Ordinal))
                {
                    continue;
                }

                var response = JsonSerializer.SerializeToUtf8Bytes(new LanDiscoveryResponse(
                    "PrsMon Desktop",
                    Environment.MachineName,
                    _endpointFactory(bindAddress)));
                await client.SendAsync(response, result.RemoteEndPoint, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                await Task.Delay(250, cancellationToken);
            }
        }
    }

    public void Dispose()
    {
        Stop();
        _cts?.Dispose();
    }
}

public sealed record LanDiscoveryResponse(
    string Service,
    string DeviceName,
    string Endpoint);
