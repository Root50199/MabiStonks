using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace TuanTimer;

internal sealed record DiscoveryResult(IReadOnlyList<Uri> Addresses, IReadOnlyList<string> Errors);

internal static class Discovery
{
    private const int DiscoveryPort = 8318;
    private const string Probe = "AIRGETLAM_DISCOVER_V2";
    private const string Reply = "AIRGETLAM_SERVICE_V2 ";

    public static async Task<DiscoveryResult> FindAsync()
    {
        var networks = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses
                .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && a.IPv4Mask != null)
                .Select(a => (n.Name, a.Address, Mask: a.IPv4Mask!)))
            .Where(n => !n.Address.Equals(IPAddress.Any) && !n.Address.ToString().StartsWith("169.254.", StringComparison.Ordinal))
            .ToArray();
        if (networks.Length == 0) return new DiscoveryResult([], ["No active IPv4 LAN interface found."]);
        var results = await Task.WhenAll(networks.Select(n => Scan(n.Name, n.Address, Broadcast(n.Address, n.Mask), DiscoveryPort)));
        return new DiscoveryResult(results.SelectMany(r => r.Addresses).Distinct().OrderBy(a => a.ToString()).ToArray(),
            results.SelectMany(r => r.Errors).ToArray());
    }

    private static IPAddress Broadcast(IPAddress address, IPAddress mask)
    {
        var ip = address.GetAddressBytes();
        var bits = mask.GetAddressBytes();
        return new IPAddress(ip.Select((b, i) => (byte)(b | ~bits[i])).ToArray());
    }

    internal static async Task<DiscoveryResult> Scan(string name, IPAddress local, IPAddress target, int port)
    {
        var found = new HashSet<Uri>();
        try
        {
            using var client = new UdpClient(new IPEndPoint(local, 0));
            client.EnableBroadcast = true;
            var data = Encoding.ASCII.GetBytes(Probe);
            await client.SendAsync(data, new IPEndPoint(target, port));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try
            {
                while (true)
                {
                    var message = await client.ReceiveAsync(timeout.Token);
                    if (message.RemoteEndPoint.Port != port || message.Buffer.Length > 64) continue;
                    var text = Encoding.ASCII.GetString(message.Buffer);
                    if (!text.StartsWith(Reply, StringComparison.Ordinal) ||
                        !int.TryParse(text.AsSpan(Reply.Length), out int companionPort) ||
                        companionPort is < 1 or > 65535) continue;
                    found.Add(new UriBuilder("http", message.RemoteEndPoint.Address.ToString(), companionPort).Uri);
                }
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                return new DiscoveryResult(found.ToArray(), []);
            }
        }
        catch (SocketException ex)
        {
            return new DiscoveryResult(found.ToArray(), [$"{name}: {ex.Message}"]);
        }
    }
}
