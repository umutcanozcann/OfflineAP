using System.Collections.Concurrent;
using System.Net.NetworkInformation;

namespace OfflineAP;

/// <summary>
/// İstemci başına anlık hız ve bağlantı kalitesi.
/// Hız: DirectIpMonitor'ün ham soketinden (SIO_RCVALL) gelen her IPv4 paketinin uzunluğu, kaynak/hedef
/// istemci IP'sine göre sayılır. Yönlendirme kapalı olduğundan istemcinin tüm trafiği bu PC ile olur.
/// Kalite: Windows bu yayın yönteminde istasyon başına sinyal gücü vermez; bunun yerine (açıksa) saniyede
/// bir ping ile gecikme/kayıp ve her durumda "son paket kaç sn önce" kullanılır.
/// </summary>
public sealed class ClientStats : IDisposable
{
    public sealed class Counter
    {
        public long Down, Up;            // istemcinin indirdiği (PC → istemci) / yüklediği (istemci → PC) bayt
        public long LastSeenTicks;       // istemciden gelen son paket (UTC ticks)
        internal long PrevDown, PrevUp;
        public double DownRate, UpRate;  // bayt/sn (yumuşatılmış)
        internal readonly Queue<double?> Pings = new(); // ms; null = yanıtsız
        public int PingsSent;
        public int PingReplies;
    }

    public sealed record Snapshot(
        string Ip, double DownRate, double UpRate, long DownTotal, long UpTotal,
        double? SecondsSinceSeen, double? AvgRttMs, double? LossPct, int Samples, bool AnyReply, bool RecentDrop);

    private const int PingWindow = 20;
    private readonly ConcurrentDictionary<string, Counter> _byIp = new();
    private readonly uint _lanNet, _lanMask = 0xFFFFFF00, _self;
    private DateTime _lastTick = DateTime.UtcNow;
    private CancellationTokenSource? _pingCts;
    private Func<IReadOnlyCollection<string>>? _pingTargets;
    public long SeenDown, SeenUp; // çapraz kontrol: soketin saydığı toplam

    public ClientStats(string serverIp)
    {
        var b = System.Net.IPAddress.Parse(serverIp).GetAddressBytes();
        _self = (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]);
        _lanNet = _self & _lanMask;
    }

    /// <summary>Ham soket iş parçacığından her paket için çağrılır; ayırma (allocation) yapmaz.</summary>
    public void OnPacket(uint src, uint dst, int len)
    {
        bool srcLan = (src & _lanMask) == _lanNet && src != _self;
        bool dstLan = (dst & _lanMask) == _lanNet && dst != _self;
        if (srcLan)
        {
            var c = Get(src);
            Interlocked.Add(ref c.Up, len);
            Interlocked.Add(ref SeenUp, len);
            Interlocked.Exchange(ref c.LastSeenTicks, DateTime.UtcNow.Ticks);
        }
        else if (dstLan)
        {
            var c = Get(dst);
            Interlocked.Add(ref c.Down, len);
            Interlocked.Add(ref SeenDown, len);
        }
    }

    private readonly ConcurrentDictionary<uint, Counter> _byKey = new();
    private Counter Get(uint ip) => _byKey.GetOrAdd(ip, k =>
    {
        var c = new Counter();
        _byIp[$"{k >> 24}.{(k >> 16) & 255}.{(k >> 8) & 255}.{k & 255}"] = c;
        return c;
    });

    private Counter Get(string ip)
    {
        var p = ip.Split('.');
        if (p.Length != 4) return _byIp.GetOrAdd(ip, _ => new Counter());
        uint k = (uint)(int.Parse(p[0]) << 24 | int.Parse(p[1]) << 16 | int.Parse(p[2]) << 8 | int.Parse(p[3]));
        return Get(k);
    }

    /// <summary>Arayüz zamanlayıcısından (≈1 sn) çağrılır: hızları hesaplar.</summary>
    public void Tick()
    {
        var now = DateTime.UtcNow;
        double dt = Math.Max(0.2, (now - _lastTick).TotalSeconds);
        _lastTick = now;
        foreach (var c in _byIp.Values)
        {
            long d = Interlocked.Read(ref c.Down), u = Interlocked.Read(ref c.Up);
            double dr = (d - c.PrevDown) / dt, ur = (u - c.PrevUp) / dt;
            c.PrevDown = d; c.PrevUp = u;
            // Hafif yumuşatma: ani sıçramalar okunabilir kalsın, durma da 2-3 sn'de sıfıra insin.
            c.DownRate = c.DownRate * 0.35 + dr * 0.65;
            c.UpRate = c.UpRate * 0.35 + ur * 0.65;
            if (c.DownRate < 1) c.DownRate = 0;
            if (c.UpRate < 1) c.UpRate = 0;
        }
    }

    public Snapshot? Get(string ip, bool create)
    {
        Counter? c = create ? Get(ip) : _byIp.GetValueOrDefault(ip);
        if (c == null) return null;
        long seen = Interlocked.Read(ref c.LastSeenTicks);
        double? since = seen == 0 ? null : (DateTime.UtcNow - new DateTime(seen, DateTimeKind.Utc)).TotalSeconds;
        double?[] pings;
        lock (c.Pings) pings = c.Pings.ToArray();
        int n = pings.Length;
        var ok = pings.Where(p => p.HasValue).Select(p => p!.Value).ToList();
        double? rtt = ok.Count > 0 ? ok.Average() : null;
        double? loss = n > 0 ? 100.0 * (n - ok.Count) / n : null;
        bool recentDrop = n >= 3 && pings.Skip(n - 3).All(p => !p.HasValue) && c.PingReplies > 0;
        return new Snapshot(ip, c.DownRate, c.UpRate, Interlocked.Read(ref c.Down), Interlocked.Read(ref c.Up),
                            since, rtt, loss, n, c.PingReplies > 0, recentDrop);
    }

    public bool PingEnabled => _pingCts != null;

    /// <summary>Saniyede bir ping (yalnız açıkken). Hedefler her turda yeniden sorulur.</summary>
    public void StartPing(Func<IReadOnlyCollection<string>> targets)
    {
        StopPing();
        _pingTargets = targets;
        var cts = new CancellationTokenSource();
        _pingCts = cts;
        _ = Task.Run(async () =>
        {
            using var ping = new Ping();
            while (!cts.IsCancellationRequested)
            {
                var start = DateTime.UtcNow;
                foreach (var ip in _pingTargets?.Invoke() ?? Array.Empty<string>())
                {
                    if (cts.IsCancellationRequested) break;
                    double? ms = null;
                    try
                    {
                        var r = await ping.SendPingAsync(ip, 800);
                        if (r.Status == IPStatus.Success) ms = Math.Max(0.5, r.RoundtripTime);
                    }
                    catch { }
                    var c = Get(ip);
                    lock (c.Pings)
                    {
                        c.Pings.Enqueue(ms);
                        while (c.Pings.Count > PingWindow) c.Pings.Dequeue();
                    }
                    c.PingsSent++;
                    if (ms.HasValue) c.PingReplies++;
                }
                var wait = TimeSpan.FromSeconds(1) - (DateTime.UtcNow - start);
                if (wait > TimeSpan.Zero) { try { await Task.Delay(wait, cts.Token); } catch { } }
            }
        });
    }

    public void StopPing()
    {
        _pingCts?.Cancel();
        _pingCts = null;
        foreach (var c in _byIp.Values) lock (c.Pings) c.Pings.Clear();
    }

    public void Dispose() => StopPing();

    /// <summary>0–100 kalite puanı ve etiket; ölçüm yoksa null.</summary>
    public static (int Score, string Label)? Quality(Snapshot s)
    {
        if (s.Samples >= 3 && s.AnyReply && s.AvgRttMs is { } rtt && s.LossPct is { } loss)
        {
            if (s.RecentDrop) return (5, L.S("Kesik", "Dropped"));
            double score = 100 - loss * 1.6 - Math.Clamp((rtt - 8) * 0.6, 0, 45);
            int sc = (int)Math.Round(Math.Clamp(score, 0, 100));
            string lbl = sc >= 80 ? L.S("Çok iyi", "Excellent") : sc >= 60 ? L.S("İyi", "Good") : sc >= 35 ? L.S("Orta", "Fair") : L.S("Zayıf", "Poor");
            return (sc, lbl);
        }
        return null;
    }

    public static string Rate(double bytesPerSec)
    {
        double bits = bytesPerSec * 8;
        if (bits < 1) return "0";
        if (bits < 1_000_000) return L.S($"{bits / 1000:0.#} kb/sn", $"{bits / 1000:0.#} kb/s");
        return L.S($"{bits / 1_000_000:0.0} Mb/sn", $"{bits / 1_000_000:0.0} Mb/s");
    }

    public static string Size(long bytes) =>
        bytes < 1024 ? $"{bytes} B" : bytes < 1024 * 1024 ? $"{bytes / 1024.0:0.#} KB"
        : bytes < 1024L * 1024 * 1024 ? $"{bytes / 1048576.0:0.#} MB" : $"{bytes / 1073741824.0:0.##} GB";
}
