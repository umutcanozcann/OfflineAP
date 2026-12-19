using System.Text.Json;

namespace OfflineAP;

public sealed class AppSettings
{
    public string Ssid { get; set; } = "OfflineAP";
    /// <summary>Boşsa ilk açılışta (ya da ilk başlatmada) kullanıcıdan istenir; sabit varsayılan şifre yoktur.</summary>
    public string Key { get; set; } = "";
    public string ServerIp { get; set; } = "192.168.50.1";
    public int PoolStart { get; set; } = 100;
    public int PoolEnd { get; set; } = 199;
    public bool AllowAllInbound { get; set; } = true;
    public bool StopOnExit { get; set; } = true;

    public ApBackend Backend { get; set; } = ApBackend.HostedNetwork;
    public GateMode Mode { get; set; } = GateMode.Offline;
    public bool AutoDenyUnknown { get; set; }
    public int HoldSeconds { get; set; } = 30;
    public string GatePorts { get; set; } = "80,443,5222,5223,5228,8080,8443";
    public List<RuleItem> Rules { get; set; } = new();
    public List<string> ActivePresets { get; set; } = new() { Presets.TunnelBlockName };
    public bool TunnelPresetOffered { get; set; } // eski ayar dosyalarında engel profilini bir kez açmak için

    /// <summary>UDP 5353 (mDNS) duyuru engelinden çıkarılır: AirPlay/ekran yansıtma alıcısı görünsün.</summary>
    public bool AllowMdns { get; set; }

    /// <summary>"İnternet var mı" denetimlerine yerel yanıt (varsayılan kapalı: el konulan cihaz kendini çevrimiçi sanmasın).</summary>
    public bool FakeConnectivity { get; set; }

    /// <summary>Bağlı cihazlara saniyede bir ping (gecikme/kalite ölçümü). Varsayılan kapalı: el konulan cihaza ek trafik gitmesin.</summary>
    public bool PingClients { get; set; }

    /// <summary>Arayüz dili: "tr" ya da "en"; boşsa Windows'un arayüz dili kullanılır.</summary>
    public string? Language { get; set; }

    public bool Band24 { get; set; } = true;
    public bool Band5 { get; set; } = true;

    /// <summary>Bant için değiştirilen sürücü ayarlarının ilk değerleri; yayın kapanınca geri yazılır (boşsa değişiklik yok).</summary>
    public BandBackup? BandRestore { get; set; }

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OfflineAP", "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
                if (!s.TunnelPresetOffered)
                {
                    if (!s.ActivePresets.Contains(Presets.TunnelBlockName)) s.ActivePresets.Add(Presets.TunnelBlockName);
                    s.TunnelPresetOffered = true;
                    s.Save();
                }
                return s;
            }
        }
        catch { }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
}
