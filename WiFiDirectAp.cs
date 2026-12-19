using System.Net.NetworkInformation;
using Windows.Devices.WiFiDirect;
using Windows.Security.Credentials;

namespace OfflineAP;

/// <summary>
/// Hosted Network desteklemeyen kartlar için Wi-Fi Direct (otonom grup sahibi + legacy SSID)
/// ile yayın. Windows'un Mobil Etkin Nokta özelliğiyle aynı alt yapıyı kullanır, ancak
/// İnternet Paylaşımı (NAT) açılmaz. İstemci IP'sini Windows'un kendi DHCP'sinden
/// (SharedAccess, 192.168.137.1) alır; DNS ve onay kapısı uygulamanındır.
/// </summary>
public static class WiFiDirectAp
{
    public const string AdapterDescription = "Wi-Fi Direct Virtual Adapter";

    private static WiFiDirectAdvertisementPublisher? _publisher;
    private static WiFiDirectAdvertisementPublisherStatus _status = WiFiDirectAdvertisementPublisherStatus.Stopped;
    private static WiFiDirectError _lastError = WiFiDirectError.Success;

    // Windows her legacy istemci için ConnectionRequested üretir ve isteğin FromIdAsync ile kabul
    // edilmesini bekler; edilmezse istemciyi 2 dk sonra düşürür. FromIdAsync ise istemci IP'sini
    // Windows'un kendi DHCP'sinden (SharedAccess) alınca tamamlanır: o servis kapalıyken ya da
    // adresi başka bir DHCP verdiğinde 30 sn'de zaman aşımına düşer ve istemci yine atılır.
    private static WiFiDirectConnectionListener? _listener;
    private static readonly Dictionary<string, (WiFiDirectDevice Device, string Ip)> _clients = new();
    // Yayın boyunca kabul edilen tüm nesneler: Stop'ta kapatılır. Aynı istemci yeniden kabul edilince
    // eski nesne bağlıyken kapatılmaz (aynı eşin yeni bağlantısını da düşürebiliyor); koptuğunda kendisi kapanır.
    private static readonly List<WiFiDirectDevice> _allDevices = new();
    // Aynı istemci için çift ConnectionRequested gelebiliyor: kabuller sırayla yapılır.
    private static readonly SemaphoreSlim _acceptLock = new(1, 1);

    /// <summary>Teşhis satırları (bağlantı istekleri, durum değişiklikleri, adaptör inip kalkması).</summary>
    public static event Action<string>? Log;

    /// <summary>Kabul edilen istemci: MAC (küçük harf, iki noktalı) ve Windows'un verdiği IP.</summary>
    public static event Action<string, string>? ClientConnected;

    public static bool IsStarted => _status == WiFiDirectAdvertisementPublisherStatus.Started;
    public static string StatusText => _status.ToString();

    public static IReadOnlyList<string> ConnectedMacs()
    {
        lock (_clients) return _clients.Keys.ToList();
    }

    private static void StartListener()
    {
        _listener = new WiFiDirectConnectionListener();
        _listener.ConnectionRequested += OnConnectionRequested;
    }

    private static async void OnConnectionRequested(WiFiDirectConnectionListener sender, WiFiDirectConnectionRequestedEventArgs args)
    {
        // Durdurulmuş yayının dinleyicisinden gelen istek işlenmez (çift kabul olmasın).
        if (!ReferenceEquals(sender, _listener)) return;
        WiFiDirectConnectionRequest req;
        try { req = args.GetConnectionRequest(); }
        catch (Exception ex) { Log?.Invoke(L.S("Wi-Fi Direct bağlantı isteği alınamadı: ", "Could not read Wi-Fi Direct connection request: ") + ex.Message); return; }
        using (req) await AcceptAsync(req.DeviceInformation.Id, req.DeviceInformation.Name);
    }

    private static bool IsLive(string mac)
    {
        lock (_clients)
            return _clients.TryGetValue(mac, out var c) && IsConnected(c.Device);
    }

    private static bool IsConnected(WiFiDirectDevice d)
    {
        try { return d.ConnectionStatus == WiFiDirectConnectionStatus.Connected; } catch { return false; }
    }

    private static async Task AcceptAsync(string id, string name)
    {
        // Kimlik: "WiFiDirect#02:00:00:00:00:01_LegacyPendingRequest"
        var m = System.Text.RegularExpressions.Regex.Match(id, "(?:[0-9A-Fa-f]{2}:){5}[0-9A-Fa-f]{2}");
        string mac = (m.Success ? m.Value : name).ToLowerInvariant();
        string already = IsLive(mac) ? L.S(" (bu cihaz zaten bağlı görünüyor)", " (this device already appears connected)") : "";
        Log?.Invoke(L.S($"Wi-Fi Direct bağlantı isteği: {mac}{already}", $"Wi-Fi Direct connection request: {mac}{already}"));

        await _acceptLock.WaitAsync();
        try
        {
            for (int deneme = 1; ; deneme++)
            {
                try
                {
                    var dev = await WiFiDirectDevice.FromIdAsync(id);
                    if (dev == null) throw new InvalidOperationException(L.S("FromIdAsync boş döndü.", "FromIdAsync returned null."));
                    Register(mac, dev);
                    return;
                }
                catch (Exception ex)
                {
                    if (IsLive(mac))
                    {
                        // Aynı istemcinin ikinci isteği: ilki kabul edilmiş, bağlantı sürüyor.
                        Log?.Invoke(L.S($"Yinelenen bağlantı isteği atlandı ({mac}): cihaz zaten bağlı ({ex.Message}).",
                                        $"Duplicate connection request skipped ({mac}): device already connected ({ex.Message})."));
                        return;
                    }
                    if (deneme >= 3)
                    {
                        Log?.Invoke(L.S($"UYARI: Wi-Fi Direct bağlantısı kabul edilemedi ({mac}, {deneme} deneme): {ex.Message} "
                                        + "— Windows bu cihazı kısa süre sonra düşürür (SharedAccess servisi çalışıyor mu?).",
                                        $"WARNING: Wi-Fi Direct connection could not be accepted ({mac}, {deneme} attempts): {ex.Message} "
                                        + "— Windows will drop this device shortly (is the SharedAccess service running?)."));
                        return;
                    }
                    Log?.Invoke(L.S($"Wi-Fi Direct kabulü {deneme}. denemede olmadı ({mac}): {ex.Message} — 1 sn sonra yeniden.",
                                    $"Wi-Fi Direct accept failed on attempt {deneme} ({mac}): {ex.Message} — retrying in 1 s."));
                    await Task.Delay(1000);
                }
            }
        }
        finally { _acceptLock.Release(); }
    }

    private static void Register(string mac, WiFiDirectDevice dev)
    {
        var pairs = dev.GetConnectionEndpointPairs();
        string ip = pairs.Count > 0 ? pairs[0].RemoteHostName.CanonicalName : "";
        lock (_clients)
        {
            _clients[mac] = (dev, ip);   // eski nesne bağlıysa kapatılmaz; koptuğunda kendi olayıyla kapanır
            _allDevices.Add(dev);
        }
        dev.ConnectionStatusChanged += (d, _) =>
        {
            var st = d.ConnectionStatus;
            if (st != WiFiDirectConnectionStatus.Disconnected) { Log?.Invoke(L.S($"Wi-Fi Direct durum: {mac} → {st}", $"Wi-Fi Direct status: {mac} → {st}")); return; }
            bool current;
            lock (_clients)
            {
                current = _clients.TryGetValue(mac, out var cur) && ReferenceEquals(cur.Device, d);
                if (current) _clients.Remove(mac);
                _allDevices.Remove(d);
            }
            Log?.Invoke(current ? L.S($"Cihaz ayrıldı: {mac}", $"Device disconnected: {mac}")
                                : L.S($"Wi-Fi Direct: {mac} için eski bağlantı nesnesi kapandı.", $"Wi-Fi Direct: old connection object for {mac} closed."));
            try { d.Dispose(); } catch { }
        };
        string ipText = ip.Length > 0 ? ip : L.S("IP bilinmiyor", "IP unknown");
        Log?.Invoke(L.S($"Cihaz bağlandı: {mac} → {ipText}", $"Device connected: {mac} → {ipText}"));
        ClientConnected?.Invoke(mac, ip);
    }

    private static string? _lastAdapterState;

    /// <summary>Yoklamada çağrılır: sanal adaptör inip kalkıyorsa günlüğe yazar.</summary>
    public static void TraceAdapter()
    {
        var nic = FindAdapter();
        // Karşılaştırma dilden bağımsız anahtarla yapılır ("" = adaptör yok); görüntü metni ayrıca üretilir.
        string state = nic == null ? "" : $"{nic.Name} no={HostedNetwork.IndexOf(nic)} {nic.OperationalStatus}";
        if (state != _lastAdapterState)
        {
            if (_lastAdapterState != null)
            {
                string from = _lastAdapterState.Length > 0 ? _lastAdapterState : L.S("yok", "none");
                string to = state.Length > 0 ? state : L.S("yok", "none");
                Log?.Invoke(L.S($"Wi-Fi Direct adaptörü değişti: {from} → {to}", $"Wi-Fi Direct adapter changed: {from} → {to}"));
            }
            _lastAdapterState = state;
        }
    }

    public static async Task<(bool Ok, string Output)> StartAsync(string ssid, string key, TimeSpan timeout)
    {
        Stop();
        StartListener();

        var publisher = new WiFiDirectAdvertisementPublisher();
        publisher.Advertisement.IsAutonomousGroupOwnerEnabled = true;
        publisher.Advertisement.ListenStateDiscoverability = WiFiDirectAdvertisementListenStateDiscoverability.Normal;

        var legacy = publisher.Advertisement.LegacySettings;
        legacy.IsEnabled = true;                       // normal telefon/bilgisayarlar da bağlanabilsin
        legacy.Ssid = ssid;
        legacy.Passphrase = new PasswordCredential { Password = key };

        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        publisher.StatusChanged += (_, args) =>
        {
            if (args.Status != _status || args.Error != WiFiDirectError.Success)
                Log?.Invoke(L.S($"Wi-Fi Direct yayın durumu: {_status} → {args.Status} (hata: {args.Error})",
                                $"Wi-Fi Direct broadcast status: {_status} → {args.Status} (error: {args.Error})"));
            _status = args.Status;
            _lastError = args.Error;
            if (args.Status == WiFiDirectAdvertisementPublisherStatus.Started) started.TrySetResult(true);
            else if (args.Status is WiFiDirectAdvertisementPublisherStatus.Aborted
                                 or WiFiDirectAdvertisementPublisherStatus.Stopped) started.TrySetResult(false);
        };

        _publisher = publisher;
        try
        {
            publisher.Start();
        }
        catch (Exception ex)
        {
            _publisher = null;
            return (false, L.S("Wi-Fi Direct yayını başlatılamadı: ", "Could not start Wi-Fi Direct broadcast: ") + ex.Message);
        }

        var done = await Task.WhenAny(started.Task, Task.Delay(timeout));
        if (done != started.Task)
            return (false, L.S($"Wi-Fi Direct yayını zaman aşımına uğradı (durum: {_status}).",
                               $"Wi-Fi Direct broadcast timed out (status: {_status})."));

        if (!started.Task.Result)
        {
            string neden = _lastError switch
            {
                WiFiDirectError.RadioNotAvailable => L.S("Wi-Fi radyosu kapalı ya da kart Wi-Fi Direct desteklemiyor.",
                                                         "Wi-Fi radio is off or the adapter does not support Wi-Fi Direct."),
                WiFiDirectError.ResourceInUse => L.S("Kart başka bir yayın/bağlantı için kullanımda (Mobil Etkin Nokta açık olabilir).",
                                                     "Adapter is in use by another broadcast/connection (Mobile Hotspot may be on)."),
                WiFiDirectError.Success => L.S("Sürücü isteği reddetti: kart Wi-Fi Direct otonom grup sahibi modunu desteklemiyor "
                                               + "ya da kart o sırada başka bir yayında (Hosted Network / Mobil Etkin Nokta) kullanılıyor.",
                                               "The driver rejected the request: the adapter does not support Wi-Fi Direct autonomous group owner mode "
                                               + "or is currently used by another broadcast (Hosted Network / Mobile Hotspot)."),
                _ => L.S("Bilinmeyen hata: ", "Unknown error: ") + _lastError,
            };
            Stop();
            return (false, L.S($"Wi-Fi Direct yayını açılmadı (durum: {_status}). ", $"Wi-Fi Direct broadcast did not start (status: {_status}). ") + neden);
        }

        return (true, L.S($"Wi-Fi Direct yayını başladı (SSID: {ssid}).", $"Wi-Fi Direct broadcast started (SSID: {ssid})."));
    }

    public static (bool Ok, string Output) Stop()
    {
        var l = _listener;
        _listener = null;
        if (l != null) { try { l.ConnectionRequested -= OnConnectionRequested; } catch { } }
        // Nesneler kilit DIŞINDA kapatılır: Windows kapatmada takılırsa kilit sonsuza dek tutulup
        // program kapanamıyordu (06.12.2026, sürüm 17).
        List<WiFiDirectDevice> devices;
        lock (_clients)
        {
            devices = _allDevices.ToList();
            _allDevices.Clear();
            _clients.Clear();
        }
        _lastAdapterState = null;

        var p = _publisher;
        _publisher = null;
        _status = WiFiDirectAdvertisementPublisherStatus.Stopped;
        if (p == null && devices.Count == 0) return (true, L.S("Wi-Fi Direct yayını zaten kapalı.", "Wi-Fi Direct broadcast is already off."));

        string? error = null;
        var work = Task.Run(() =>
        {
            foreach (var d in devices) { try { d.Dispose(); } catch { } }
            try { p?.Stop(); } catch (Exception ex) { error = ex.Message; }
        });
        if (!work.Wait(StopTimeout))
            return (false, L.S($"UYARI: Wi-Fi Direct durdurma {StopTimeout.TotalSeconds:0} sn'de bitmedi — Windows yanıt vermiyor. "
                               + "Yayın kapanmazsa USB Wi-Fi kartını çıkarıp takın.",
                               $"WARNING: Wi-Fi Direct stop did not finish within {StopTimeout.TotalSeconds:0} s — Windows is not responding. "
                               + "If the broadcast does not stop, unplug and replug the USB Wi-Fi adapter."));
        return error == null ? (true, L.S("Wi-Fi Direct yayını durduruldu.", "Wi-Fi Direct broadcast stopped."))
                             : (false, L.S("Wi-Fi Direct durdurulamadı: ", "Could not stop Wi-Fi Direct: ") + error);
    }

    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(8);

    /// <summary>
    /// GO modundaki sanal adaptör. NDIS filtre sözde-arayüzleri ("… -WFP Native MAC Layer
    /// LightWeight Filter-0000") aynı açıklamayı taşıyor ama IP arayüzü değil; elenmeleri şart.
    /// </summary>
    public static NetworkInterface? FindAdapter() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.Description.Contains(AdapterDescription, StringComparison.OrdinalIgnoreCase))
            .Where(n => !HostedNetwork.IsFilterPseudoInterface(n) && HostedNetwork.IndexOf(n) > 0)
            .OrderBy(n => n.OperationalStatus == OperationalStatus.Up ? 1 : 0)
            .ThenBy(n => n.Description, StringComparer.OrdinalIgnoreCase)
            .LastOrDefault();

    public static async Task<NetworkInterface?> WaitForAdapterAsync(TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var nic = FindAdapter();
            if (nic != null && nic.OperationalStatus == OperationalStatus.Up) return nic;
            await Task.Delay(500);
        }
        return FindAdapter();
    }
}
