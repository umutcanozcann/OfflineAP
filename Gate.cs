using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace OfflineAP;

public enum GateMode { Offline, Controlled }

public sealed record HostSnapshot(
    string Host, Verdict Verdict, string? Source, string? VirtualIp, bool Direct,
    DateTime FirstSeen, DateTime LastSeen, int Queries, int Connections,
    long BytesUp, long BytesDown, string Clients, string Ports);

public sealed record ConnRecord(
    DateTime Time, string Client, string Host, int Port, string Result,
    long BytesUp, long BytesDown, TimeSpan Duration)
{
    /// <summary>Bağlantı gerçek sunucuya aktarıldı mı (Result yalnız görüntülenir; dilden bağımsız durum budur).</summary>
    public bool Relayed { get; init; }
}

/// <summary>
/// Onay kapısı: her alan adına ayrı sanal IP (10.77.x.y) verir, cihazın o IP'ye açtığı TCP
/// bağlantısını kurala göre ya reddeder ya da PC üzerinden gerçek sunucuya aktarır.
/// PC'de IP yönlendirme kapalı kalır; dışarı çıkan tek şey onaylı aktarımlardır.
/// </summary>
public sealed class Gate : IDisposable
{
    private sealed class HostInfo
    {
        public required string Host;
        public string? VirtualIp;
        public bool Direct;      // DNS sorulmadan doğrudan IP'ye deneme
        public string? Ptr;      // doğrudan IP'nin ters DNS adı
        public DateTime FirstSeen, LastSeen;
        public int Queries, Connections;
        public long BytesUp, BytesDown;
        public readonly HashSet<string> Clients = new();
        public readonly SortedSet<int> Ports = new();
    }

    private readonly string _alias;
    private readonly string _serverIp;
    private readonly ConcurrentDictionary<string, HostInfo> _hosts = new();
    private readonly ConcurrentDictionary<string, string> _ipToHost = new();
    private readonly List<Socket> _listeners = new();
    private readonly SemaphoreSlim _assignLock = new(1, 1);
    private readonly ConcurrentQueue<ConnRecord> _records = new();
    private CancellationTokenSource _relayCts = new();
    private readonly CancellationTokenSource _stopCts = new();
    private int _nextIndex;

    private volatile RuleItem[] _rules = Array.Empty<RuleItem>();
    private volatile string[] _presets = Array.Empty<string>();
    private volatile GateMode _mode;

    public bool AutoDenyUnknown { get; set; }
    public int HoldSeconds { get; set; } = 30;
    public int[] Ports { get; set; } = { 80, 443, 5222, 5223, 5228, 8080, 8443 };
    public Func<string, string>? ClientLabel { get; set; }

    /// <summary>Açıkken "internet var mı" denetim adları bu PC'ye çözülür (ConnectivityProbe yanıtlar).</summary>
    public bool AnswerConnectivityChecks { get; set; }

    public event Action<string>? Log;

    public Gate(string adapterAlias, string serverIp, GateMode mode)
    {
        _alias = adapterAlias;
        _serverIp = serverIp;
        _mode = mode;
    }

    public GateMode Mode
    {
        get => _mode;
        set
        {
            if (_mode == value) return;
            _mode = value;
            if (value == GateMode.Offline)
            {
                // Açık tüm aktarımları hemen kes
                var old = Interlocked.Exchange(ref _relayCts, new CancellationTokenSource());
                old.Cancel();
                old.Dispose();
                Log?.Invoke(L.S("Mod: İNTERNETSİZ — açık aktarımlar kesildi, yeni istekler dışarı çıkmaz.",
                                "Mode: OFFLINE — open relays closed, new requests do not leave the PC."));
            }
            else
            {
                Log?.Invoke(L.S("Mod: KONTROLLÜ ÇIKIŞ — yalnız onaylı alan adları PC üzerinden aktarılır.",
                                "Mode: CONTROLLED EGRESS — only allowed domains are relayed through the PC."));
            }
        }
    }

    public void SetRules(IEnumerable<RuleItem> rules, IEnumerable<string> presets)
    {
        _rules = rules.Select(r => new RuleItem { Pattern = r.Pattern, Allow = r.Allow, Created = r.Created }).ToArray();
        _presets = presets.ToArray();
    }

    public (Verdict Verdict, string? Source) Evaluate(string host) => RuleEngine.Evaluate(host, _rules, _presets);

    // ---------------- DNS ----------------

    public async Task<DnsAnswer> ResolveAsync(string host, ushort qtype, IPAddress client)
    {
        var info = Touch(host, client.ToString(), isQuery: true);
        // Denetim adları her iki modda da yerelde yanıtlanır: dışarı aktarılmaz.
        if (AnswerConnectivityChecks && ConnectivityProbe.Answer(host, qtype, IPAddress.Parse(_serverIp)) is { } probe)
            return probe;
        if (_mode == GateMode.Offline) return new DnsAnswer(null, 30, true);

        var (verdict, _) = Evaluate(host);
        if (verdict == Verdict.Deny || (verdict == Verdict.Pending && AutoDenyUnknown))
            return new DnsAnswer(null, 30, true);
        if (qtype != DnsServer.TypeA)
            return new DnsAnswer(null, 60, false); // AAAA vb.: boş yanıt → IPv4 kullanılır

        var vip = await EnsureVirtualIpAsync(info);
        if (vip == null) return new DnsAnswer(null, 10, true);
        return new DnsAnswer(IPAddress.Parse(vip), verdict == Verdict.Allow ? 60u : 10u, false);
    }

    private HostInfo Touch(string host, string client, bool isQuery)
    {
        if (!_hosts.TryGetValue(host, out var info))
        {
            var created = new HostInfo { Host = host, FirstSeen = DateTime.Now };
            info = _hosts.GetOrAdd(host, created);
            if (ReferenceEquals(info, created))
            {
                string who = ClientLabel?.Invoke(client) ?? client;
                string state = Evaluate(host).Verdict switch
                {
                    Verdict.Allow => L.S("izinli", "allowed"),
                    Verdict.Deny => L.S("engelli", "blocked"),
                    _ => L.S("bekliyor", "pending"),
                };
                Log?.Invoke(L.S($"Yeni istek: {host} ← {who} [{state}]", $"New request: {host} ← {who} [{state}]"));
            }
        }
        lock (info)
        {
            info.LastSeen = DateTime.Now;
            if (isQuery) info.Queries++;
            info.Clients.Add(client);
        }
        return info;
    }

    private async Task<string?> EnsureVirtualIpAsync(HostInfo info)
    {
        if (info.VirtualIp != null) return info.VirtualIp;
        await _assignLock.WaitAsync();
        try
        {
            if (info.VirtualIp != null) return info.VirtualIp;
            int n = _nextIndex++;
            if (n >= 254 * 250) return null;
            string ip = $"10.77.{n / 254}.{n % 254 + 1}";

            var (code, output) = await Task.Run(() => HostedNetwork.Netsh(
                $"interface ipv4 add address name=\"{_alias}\" address={ip} mask=255.255.255.255 skipassource=true"));
            if (code != 0)
            {
                Log?.Invoke(L.S($"Sanal IP eklenemedi ({ip}): {output}", $"Could not add virtual IP ({ip}): {output}"));
                return null;
            }

            await StartListenersAsync(ip, info.Host);
            _ipToHost[ip] = info.Host;
            info.VirtualIp = ip;
            return ip;
        }
        finally
        {
            _assignLock.Release();
        }
    }

    // ---------------- TCP aktarım ----------------

    private async Task StartListenersAsync(string ip, string host)
    {
        var addr = IPAddress.Parse(ip);
        foreach (int port in Ports)
        {
            var sw = Stopwatch.StartNew();
            while (true)
            {
                var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                s.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                try
                {
                    s.Bind(new IPEndPoint(addr, port));
                    s.Listen(128);
                    lock (_listeners) _listeners.Add(s);
                    _ = AcceptLoopAsync(s, host, port);
                    break;
                }
                catch (SocketException ex) when (ex.SocketErrorCode == SocketError.AddressNotAvailable && sw.ElapsedMilliseconds < 3000)
                {
                    s.Dispose();
                    await Task.Delay(100); // adres arayüze henüz yerleşmedi
                }
                catch (SocketException ex)
                {
                    s.Dispose();
                    Log?.Invoke(L.S($"{ip}:{port} dinlenemedi ({host}): {ex.SocketErrorCode}",
                                    $"Could not listen on {ip}:{port} ({host}): {ex.SocketErrorCode}"));
                    break;
                }
            }
        }
    }

    private async Task AcceptLoopAsync(Socket listener, string host, int port)
    {
        while (!_stopCts.IsCancellationRequested)
        {
            Socket client;
            try { client = await listener.AcceptAsync(_stopCts.Token); }
            catch { return; }
            _ = HandleConnectionAsync(client, host, port);
        }
    }

    private async Task HandleConnectionAsync(Socket client, string host, int port)
    {
        var sw = Stopwatch.StartNew();
        string clientIp = (client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "?";
        var info = Touch(host, clientIp, isQuery: false);
        lock (info) { info.Ports.Add(port); info.Connections++; }

        long up = 0, down = 0;
        string result;
        bool relayed = false;
        using (client)
        {
            try
            {
                result = await DecideAsync(host);
                if (result == "")
                {
                    var relayToken = _relayCts.Token;
                    using var upstream = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                    using (var cts = CancellationTokenSource.CreateLinkedTokenSource(relayToken))
                    {
                        cts.CancelAfter(TimeSpan.FromSeconds(15));
                        try
                        {
                            await upstream.ConnectAsync(host, port, cts.Token); // ad çözümü PC'nin kendi DNS'iyle
                        }
                        catch (OperationCanceledException) when (!relayToken.IsCancellationRequested)
                        {
                            throw new TimeoutException(L.S("bağlantı zaman aşımı", "connection timed out"));
                        }
                    }

                    using var reg = relayToken.Register(() => { SafeClose(client); SafeClose(upstream); });
                    var t1 = PumpAsync(client, upstream, n => Interlocked.Add(ref up, n));
                    var t2 = PumpAsync(upstream, client, n => Interlocked.Add(ref down, n));
                    await Task.WhenAll(t1, t2);
                    relayed = true;
                    result = relayToken.IsCancellationRequested ? L.S("Aktarıldı (kesildi)", "Relayed (cut off)") : L.S("Aktarıldı", "Relayed");
                }
            }
            catch (Exception ex)
            {
                relayed = false;
                result = L.S("Bağlanamadı: ", "Connection failed: ") + (ex is SocketException se ? se.SocketErrorCode.ToString() : ex.Message);
            }
        }

        lock (info) { info.BytesUp += up; info.BytesDown += down; }
        var rec = new ConnRecord(DateTime.Now, ClientLabel?.Invoke(clientIp) ?? clientIp, host, port, result, up, down, sw.Elapsed) { Relayed = relayed };
        _records.Enqueue(rec);
        double secs = sw.Elapsed.TotalSeconds;
        Log?.Invoke(L.S($"Bağlantı: {rec.Client} → {host}:{port} — {result} (↑{up} B ↓{down} B, {secs:0.0} sn)",
                        $"Connection: {rec.Client} → {host}:{port} — {result} (↑{up} B ↓{down} B, {secs:0.0} s)"));
    }

    /// <summary>"" = aktar; aksi hâlde red gerekçesi.</summary>
    private async Task<string> DecideAsync(string host)
    {
        var deadline = DateTime.UtcNow.AddSeconds(HoldSeconds);
        while (true)
        {
            if (_mode == GateMode.Offline) return L.S("Reddedildi (internetsiz mod)", "Rejected (offline mode)");
            var (verdict, _) = Evaluate(host);
            if (verdict == Verdict.Allow) return "";
            if (verdict == Verdict.Deny) return L.S("Engellendi", "Blocked");
            if (AutoDenyUnknown) return L.S("Engellendi (listede yok)", "Blocked (not in list)");
            if (DateTime.UtcNow >= deadline) return L.S("Onay zaman aşımı", "Approval timed out");
            await Task.Delay(300, _stopCts.Token);
        }
    }

    private static async Task PumpAsync(Socket from, Socket to, Action<int> count)
    {
        var buf = new byte[16384];
        try
        {
            while (true)
            {
                int n = await from.ReceiveAsync(buf, SocketFlags.None);
                if (n == 0) break;
                await to.SendAsync(buf.AsMemory(0, n), SocketFlags.None);
                count(n);
            }
            to.Shutdown(SocketShutdown.Send);
        }
        catch
        {
            SafeClose(from);
            SafeClose(to);
        }
    }

    private static void SafeClose(Socket s)
    {
        try { s.Close(); } catch { }
    }

    // ---------------- Doğrudan IP denemeleri ----------------

    public void RecordDirectAttempt(string client, string ip, int port, string kind)
    {
        bool isNew = false;
        var info = _hosts.GetOrAdd(ip, h => { isNew = true; return new HostInfo { Host = h, FirstSeen = DateTime.Now, Direct = true }; });
        bool newPort;
        lock (info)
        {
            info.LastSeen = DateTime.Now;
            info.Connections++;
            info.Clients.Add(client);
            newPort = info.Ports.Add(port);
        }
        if (isNew)
        {
            string who = ClientLabel?.Invoke(client) ?? client;
            Log?.Invoke(L.S($"DNS'siz bağlantı denemesi: {who} → {ip}:{port}/{kind} (aktarılamaz)",
                            $"Connection attempt without DNS: {who} → {ip}:{port}/{kind} (cannot be relayed)"));
            _ = Task.Run(async () =>
            {
                try
                {
                    var e = await Dns.GetHostEntryAsync(ip);
                    lock (info) info.Ptr = e.HostName;
                    Log?.Invoke(L.S($"  {ip} ters DNS: {e.HostName}", $"  {ip} reverse DNS: {e.HostName}"));
                }
                catch { }
            });
        }
        else if (newPort)
        {
            string who = ClientLabel?.Invoke(client) ?? client;
            Log?.Invoke(L.S($"DNS'siz bağlantı denemesi: {who} → {ip}:{port}/{kind}",
                            $"Connection attempt without DNS: {who} → {ip}:{port}/{kind}"));
        }
    }

    // ---------------- Arayüz için ----------------

    public List<HostSnapshot> GetHosts()
    {
        var list = new List<HostSnapshot>();
        foreach (var h in _hosts.Values)
        {
            var (v, src) = Evaluate(h.Host);
            lock (h)
            {
                if (h.Direct) src = L.S("DNS'siz — aktarılamaz", "No DNS — cannot be relayed") + (h.Ptr != null ? " · " + h.Ptr : "");
                list.Add(new HostSnapshot(h.Host, v, src, h.VirtualIp, h.Direct, h.FirstSeen, h.LastSeen, h.Queries, h.Connections,
                    h.BytesUp, h.BytesDown,
                    string.Join(", ", h.Clients.Select(c => ClientLabel?.Invoke(c) ?? c)),
                    string.Join(",", h.Ports)));
            }
        }
        return list;
    }

    public void ClearHosts()
    {
        // Sanal IP'si olanlar eşlemede kalmalı (cihaz önbelleğinde olabilir); yalnız sayaçları sıfırla
        foreach (var h in _hosts.Values.ToList())
        {
            if (h.VirtualIp == null) _hosts.TryRemove(h.Host, out _);
            else lock (h) { h.Queries = 0; h.Connections = 0; h.BytesUp = 0; h.BytesDown = 0; h.Ports.Clear(); h.Clients.Clear(); }
        }
    }

    public List<ConnRecord> DrainRecords()
    {
        var list = new List<ConnRecord>();
        while (_records.TryDequeue(out var r)) list.Add(r);
        return list;
    }

    public void Dispose()
    {
        _stopCts.Cancel();
        _relayCts.Cancel();
        lock (_listeners)
        {
            foreach (var l in _listeners) SafeClose(l);
            _listeners.Clear();
        }
    }
}
