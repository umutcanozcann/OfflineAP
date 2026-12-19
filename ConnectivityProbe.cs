using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace OfflineAP;

/// <summary>
/// İşletim sistemlerinin "internet var mı" denetimlerine yerel yanıt verir; böylece cihaz
/// "İnternet yok" uyarısı göstermez ve ağı bırakıp internetli bir ağa geçmeye çalışmaz.
/// DNS yalnız aşağıdaki denetim adlarını bu PC'ye çözer (diğer her ad yine çözülmez),
/// PC'nin 80 numaralı portundaki yanıtlayıcı beklenen içeriği döner. Dışarı hiçbir paket gitmez.
/// </summary>
public sealed class ConnectivityProbe : IDisposable
{
    /// <summary>Windows NCSI'nin DNS denetimi: dns.msftncsi.com bu adrese çözülmeli (trafik gitmez, yalnız yanıt karşılaştırılır).</summary>
    private static readonly IPAddress MsftNcsiDnsAddress = IPAddress.Parse("131.107.255.255");

    private static readonly HashSet<string> ProbeHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        // Windows (NCSI)
        "www.msftconnecttest.com", "msftconnecttest.com", "www.msftncsi.com",
        // Apple (iOS / macOS)
        "captive.apple.com", "www.appleiphonecell.com", "www.itools.info", "www.ibook.info",
        "www.airport.us", "www.thinkdifferent.us",
        // Android
        "connectivitycheck.gstatic.com", "connectivitycheck.android.com", "clients3.google.com",
        // Firefox, Linux
        "detectportal.firefox.com", "nmcheck.gnome.org", "network-test.debian.org",
    };

    private const string AppleSuccess = "<HTML><HEAD><TITLE>Success</TITLE></HEAD><BODY>Success</BODY></HTML>";

    private readonly IPAddress _ip;
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private readonly ConcurrentDictionary<string, byte> _logged = new();

    public event Action<string>? Log;

    public ConnectivityProbe(string serverIp) => _ip = IPAddress.Parse(serverIp);

    public bool IsRunning => _listener != null;

    /// <summary>Denetim adıysa DNS yanıtı; değilse null (normal kurala bırakılır).</summary>
    public static DnsAnswer? Answer(string host, ushort qtype, IPAddress serverIp)
    {
        bool ncsiDns = host.Equals("dns.msftncsi.com", StringComparison.OrdinalIgnoreCase);
        if (!ncsiDns && !ProbeHosts.Contains(host)) return null;
        if (qtype != DnsServer.TypeA) return new DnsAnswer(null, 300, false); // AAAA vb.: boş yanıt → IPv4 denenir
        return new DnsAnswer(ncsiDns ? MsftNcsiDnsAddress : serverIp, 300, false);
    }

    public void Start()
    {
        var l = new TcpListener(_ip, 80);
        l.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        l.Start();
        _listener = l;
        _cts = new CancellationTokenSource();
        _ = AcceptLoopAsync(l, _cts.Token);
        Log?.Invoke(L.S($"Bağlantı denetimi yanıtlayıcısı açık: {_ip}:80 — cihazlar 'internet var' görecek (dışarı çıkış yok).",
                        $"Connectivity check responder running: {_ip}:80 — devices will see 'internet available' (no egress)."));
    }

    public void Stop()
    {
        if (_listener == null) return;
        _cts?.Cancel();
        try { _listener.Stop(); } catch { }
        _listener = null;
        Log?.Invoke(L.S("Bağlantı denetimi yanıtlayıcısı kapatıldı.", "Connectivity check responder stopped."));
    }

    public void Dispose() => Stop();

    private async Task AcceptLoopAsync(TcpListener l, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient c;
            try { c = await l.AcceptTcpClientAsync(ct); }
            catch { return; }
            _ = HandleAsync(c, ct);
        }
    }

    private async Task HandleAsync(TcpClient c, CancellationToken ct)
    {
        using (c)
        {
            try
            {
                c.ReceiveTimeout = c.SendTimeout = 5000;
                var stream = c.GetStream();
                var buf = new byte[4096];
                int len = 0;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(5000);
                while (len < buf.Length)
                {
                    int n = await stream.ReadAsync(buf.AsMemory(len), timeout.Token);
                    if (n == 0) break;
                    len += n;
                    if (Encoding.ASCII.GetString(buf, 0, len).Contains("\r\n\r\n")) break;
                }
                string req = Encoding.ASCII.GetString(buf, 0, len);
                var lines = req.Split("\r\n");
                var first = lines[0].Split(' ');
                string path = first.Length > 1 ? first[1].Split('?')[0] : "/";
                string host = lines.FirstOrDefault(h => h.StartsWith("Host:", StringComparison.OrdinalIgnoreCase))?[5..].Trim() ?? "";
                host = host.Split(':')[0].ToLowerInvariant();

                var (status, body) = Respond(host, path);
                var bytes = Encoding.ASCII.GetBytes(body);
                string head = $"HTTP/1.1 {status}\r\nContent-Type: {(body.StartsWith('<') ? "text/html" : "text/plain")}\r\n"
                            + $"Content-Length: {bytes.Length}\r\nCache-Control: no-cache\r\nConnection: close\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(head), ct);
                if (bytes.Length > 0) await stream.WriteAsync(bytes, ct);

                string client = ((IPEndPoint)c.Client.RemoteEndPoint!).Address.ToString();
                if (_logged.TryAdd($"{client}|{host}{path}", 0))
                    Log?.Invoke(L.S($"Bağlantı denetimi yanıtlandı: {client} → {host}{path} ({status})",
                                    $"Connectivity check answered: {client} → {host}{path} ({status})"));
            }
            catch { }
        }
    }

    private static (string Status, string Body) Respond(string host, string path)
    {
        string p = path.ToLowerInvariant();
        if (p == "/connecttest.txt") return ("200 OK", "Microsoft Connect Test");
        if (p == "/ncsi.txt") return ("200 OK", "Microsoft NCSI");
        if (p == "/redirect") return ("200 OK", "");
        if (p is "/generate_204" or "/gen_204") return ("204 No Content", "");
        if (p == "/success.txt") return ("200 OK", "success\n");
        if (p == "/check_network_status.txt") return ("200 OK", "NetworkManager is online\n");
        if (host.Contains("debian")) return ("200 OK", "");
        if (p.StartsWith("/hotspot-detect") || p.StartsWith("/library/test/success") || IsAppleHost(host))
            return ("200 OK", AppleSuccess);
        return ("404 Not Found", "");
    }

    private static bool IsAppleHost(string host) =>
        host is "captive.apple.com" or "www.appleiphonecell.com" or "www.itools.info" or "www.ibook.info"
             or "www.airport.us" or "www.thinkdifferent.us";
}
