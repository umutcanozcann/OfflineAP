using System.Net;
using System.Net.Sockets;
using System.Text;

namespace OfflineAP;

public sealed record DhcpLease(string Mac, string Ip, string HostName, DateTime Time);

/// <summary>Tek alt ağ için minimal DHCP sunucusu (DISCOVER/REQUEST). Ağ geçidi = bu PC; PC yönlendirme yapmaz.</summary>
public sealed class DhcpServer : IDisposable
{
    private const uint LeaseSeconds = 86400;
    private static readonly byte[] MagicCookie = { 99, 130, 83, 99 };

    private readonly IPAddress _serverIp;
    private readonly string _prefix;
    private readonly int _poolStart, _poolEnd;
    private readonly Dictionary<string, string> _leases = new();
    private Socket? _socket;
    private Thread? _thread;
    private volatile bool _running;

    public event Action<string>? Log;
    public event Action<DhcpLease>? LeaseGranted;

    public DhcpServer(string serverIp, int poolStart, int poolEnd)
    {
        _serverIp = IPAddress.Parse(serverIp);
        _prefix = serverIp[..(serverIp.LastIndexOf('.') + 1)];
        _poolStart = poolStart;
        _poolEnd = poolEnd;
        LoadLeases();
    }

    // Kiralar yeniden başlatmada korunur; yoksa cihazlara başka cihazın eski adresi verilebilir (IP çakışması)
    private static readonly string LeaseFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OfflineAP", "leases.json");

    private void LoadLeases()
    {
        try
        {
            if (!File.Exists(LeaseFile)) return;
            var saved = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(LeaseFile));
            if (saved == null) return;
            foreach (var (mac, ip) in saved)
                if (ip.StartsWith(_prefix)) _leases[mac] = ip; // alt ağ değiştiyse eski kiralar geçersiz
        }
        catch { }
    }

    private void SaveLeases()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LeaseFile)!);
            File.WriteAllText(LeaseFile, System.Text.Json.JsonSerializer.Serialize(_leases));
        }
        catch { }
    }

    public bool IsRunning => _running;

    public async Task StartAsync(TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { EnableBroadcast = true };
            // GlassWire (0.0.0.0:67), SharedAccess/Hyper-V gibi servisler de 67'yi tutabiliyor; paylaşımlı bağlan
            s.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            try
            {
                s.Bind(new IPEndPoint(_serverIp, 67));
                _socket = s;
                break;
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.AddressNotAvailable && DateTime.UtcNow < deadline)
            {
                s.Dispose();
                await Task.Delay(500); // IP adaptöre henüz atanmamış olabilir
            }
            catch
            {
                s.Dispose();
                throw;
            }
        }

        _running = true;
        _thread = new Thread(Loop) { IsBackground = true, Name = "DHCP" };
        _thread.Start();
        Log?.Invoke(L.S($"DHCP sunucusu dinliyor: {_serverIp}:67 (havuz {_prefix}{_poolStart}-{_poolEnd})",
                        $"DHCP server listening: {_serverIp}:67 (pool {_prefix}{_poolStart}-{_poolEnd})"));
    }

    public void Stop()
    {
        if (!_running) return;
        _running = false;
        _socket?.Dispose();
        _socket = null;
        Log?.Invoke(L.S("DHCP sunucusu durduruldu.", "DHCP server stopped."));
    }

    public void Dispose() => Stop();

    private void Loop()
    {
        var buf = new byte[4096];
        while (_running)
        {
            int len;
            try
            {
                EndPoint remote = new IPEndPoint(IPAddress.Any, 0);
                len = _socket!.ReceiveFrom(buf, ref remote);
            }
            catch when (!_running) { return; }
            catch (Exception ex)
            {
                Log?.Invoke(L.S("DHCP alma hatası: ", "DHCP receive error: ") + ex.Message);
                continue;
            }

            try { Handle(buf.AsSpan(0, len).ToArray()); }
            catch (Exception ex) { Log?.Invoke(L.S("DHCP işleme hatası: ", "DHCP processing error: ") + ex.Message); }
        }
    }

    private void Handle(byte[] req)
    {
        if (req.Length < 240 || req[0] != 1 || !req.AsSpan(236, 4).SequenceEqual(MagicCookie)) return;

        var opts = ParseOptions(req);
        if (!opts.TryGetValue(53, out var typeOpt) || typeOpt.Length == 0) return;
        byte type = typeOpt[0];
        string mac = string.Join(":", req.Skip(28).Take(6).Select(b => b.ToString("x2")));
        string host = opts.TryGetValue(12, out var h) ? Encoding.ASCII.GetString(h) : "";

        switch (type)
        {
            case 1: // DISCOVER
            {
                var ip = IpFor(mac, opts.TryGetValue(50, out var pref) ? new IPAddress(pref).ToString() : null);
                if (ip == null) { Log?.Invoke(L.S($"Havuz dolu, {mac} reddedildi.", $"Pool full, {mac} rejected.")); return; }
                Send(BuildReply(req, 2, ip));
                Log?.Invoke($"OFFER {ip} -> {mac} {host}");
                break;
            }
            case 3: // REQUEST
            {
                if (opts.TryGetValue(54, out var sid) && !new IPAddress(sid).Equals(_serverIp)) return; // başka sunucu seçilmiş
                string? wanted = opts.TryGetValue(50, out var w) ? new IPAddress(w).ToString()
                               : req.AsSpan(12, 4).SequenceEqual(new byte[4]) ? null : new IPAddress(req.AsSpan(12, 4)).ToString();
                var ip = IpFor(mac, wanted);
                if (ip == null || (wanted != null && wanted != ip))
                {
                    Send(BuildReply(req, 6, "0.0.0.0"));
                    Log?.Invoke($"NAK {wanted} -> {mac}");
                    return;
                }
                Send(BuildReply(req, 5, ip));
                Log?.Invoke($"ACK {ip} -> {mac} {host}");
                LeaseGranted?.Invoke(new DhcpLease(mac, ip, host, DateTime.Now));
                break;
            }
        }
    }

    /// <summary>Cihazın mevcut kirası; yoksa istediği adres (havuzda ve boşsa); yoksa ilk boş adres.</summary>
    private string? IpFor(string mac, string? preferred)
    {
        lock (_leases)
        {
            if (_leases.TryGetValue(mac, out var ip)) return ip;
            var used = _leases.Values.ToHashSet();
            if (preferred != null && preferred.StartsWith(_prefix) && !used.Contains(preferred) && preferred != _serverIp.ToString()
                && int.TryParse(preferred[_prefix.Length..], out int pn) && pn >= _poolStart && pn <= _poolEnd)
            {
                _leases[mac] = preferred;
                SaveLeases();
                return preferred;
            }
            for (int n = _poolStart; n <= _poolEnd; n++)
            {
                var candidate = _prefix + n;
                if (candidate != _serverIp.ToString() && !used.Contains(candidate))
                {
                    _leases[mac] = candidate;
                    SaveLeases();
                    return candidate;
                }
            }
            return null;
        }
    }

    private void Send(byte[] packet) =>
        _socket?.SendTo(packet, new IPEndPoint(IPAddress.Broadcast, 68));

    private byte[] BuildReply(byte[] req, byte msgType, string yiaddr)
    {
        var p = new List<byte>(300) { 2, 1, 6, 0 };
        p.AddRange(req.AsSpan(4, 4).ToArray());                 // xid
        p.AddRange(new byte[2]);                                // secs
        p.AddRange(req.AsSpan(10, 2).ToArray());                // flags
        p.AddRange(new byte[4]);                                // ciaddr
        p.AddRange(IPAddress.Parse(yiaddr).GetAddressBytes());  // yiaddr
        p.AddRange(_serverIp.GetAddressBytes());                // siaddr
        p.AddRange(new byte[4]);                                // giaddr
        p.AddRange(req.AsSpan(28, 16).ToArray());               // chaddr
        p.AddRange(new byte[192]);                              // sname + file
        p.AddRange(MagicCookie);

        void Opt(byte code, byte[] value) { p.Add(code); p.Add((byte)value.Length); p.AddRange(value); }
        Opt(53, new[] { msgType });
        Opt(54, _serverIp.GetAddressBytes());
        if (msgType != 6)
        {
            Opt(51, BitConverter.GetBytes(LeaseSeconds).Reverse().ToArray());
            Opt(1, new byte[] { 255, 255, 255, 0 });
            Opt(3, _serverIp.GetAddressBytes()); // ağ geçidi = bu PC (yönlendirme kapalı → internet yok)
            Opt(6, _serverIp.GetAddressBytes()); // DNS = uygulamanın DNS'i (hiçbir soruyu dışarı iletmez)
        }
        p.Add(255);
        while (p.Count < 300) p.Add(0);
        return p.ToArray();
    }

    private static Dictionary<byte, byte[]> ParseOptions(byte[] data)
    {
        var opts = new Dictionary<byte, byte[]>();
        int i = 240;
        while (i < data.Length)
        {
            byte code = data[i];
            if (code == 255) break;
            if (code == 0) { i++; continue; }
            if (i + 1 >= data.Length) break;
            int len = data[i + 1];
            if (i + 2 + len > data.Length) break;
            opts[code] = data.AsSpan(i + 2, len).ToArray();
            i += 2 + len;
        }
        return opts;
    }
}
