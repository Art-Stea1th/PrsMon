using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace PrsMon.Mobile.Services;

public sealed class DesktopDiscoveryClient
{
    private const int DiscoveryPort = 53982;
    private const string DiscoveryRequest = "PRSMON_DISCOVER_V1";
    private static readonly TimeSpan DiscoveryTimeout = TimeSpan.FromSeconds(2);

    public async Task<DiscoveredDesktop?> DiscoverAsync(CancellationToken cancellationToken = default)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(DiscoveryTimeout);

        using var client = new UdpClient(AddressFamily.InterNetwork)
        {
            EnableBroadcast = true
        };

        var request = Encoding.UTF8.GetBytes(DiscoveryRequest);
        await client.SendAsync(request, new IPEndPoint(IPAddress.Broadcast, DiscoveryPort), timeoutCts.Token);

        while (!timeoutCts.IsCancellationRequested)
        {
            UdpReceiveResult result;
            try
            {
                result = await client.ReceiveAsync(timeoutCts.Token);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            try
            {
                var response = JsonSerializer.Deserialize<DiscoveredDesktop>(
                    result.Buffer,
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (response is not null
                    && string.Equals(response.Service, "PrsMon Desktop", StringComparison.Ordinal)
                    && Uri.TryCreate(response.Endpoint, UriKind.Absolute, out _))
                {
                    return response;
                }
            }
            catch
            {
                // Ignore unrelated UDP traffic on the discovery port.
            }
        }

        return null;
    }
}

public sealed record DiscoveredDesktop(
    string Service,
    string DeviceName,
    string Endpoint);
