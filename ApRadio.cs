using System.Net.NetworkInformation;

namespace OfflineAP;

public enum ApBackend
{
    HostedNetwork,
    WiFiDirect,
}

/// <summary>Yayın yöntemini (Hosted Network / Wi-Fi Direct) tek arayüz altında toplar.</summary>
public static class ApRadio
{
    public static ApBackend Backend { get; set; } = ApBackend.HostedNetwork;

    public static string BackendName => Backend == ApBackend.WiFiDirect ? "Wi-Fi Direct" : "Hosted Network";

    /// <summary>Sürücü bu yöntemi destekliyor mu? Wi-Fi Direct ancak başlatınca belli olur.</summary>
    public static bool IsSupported() => Backend != ApBackend.HostedNetwork || HostedNetwork.IsSupported();

    public static async Task<(bool Ok, string Output)> StartAsync(string ssid, string key)
    {
        if (Backend == ApBackend.WiFiDirect)
            return await WiFiDirectAp.StartAsync(ssid, key, TimeSpan.FromSeconds(15));

        var (okCfg, outCfg) = await Task.Run(() => HostedNetwork.Configure(ssid, key));
        if (!okCfg) return (false, outCfg);
        var (okStart, outStart) = await Task.Run(HostedNetwork.Start);
        return (okStart, (outCfg + Environment.NewLine + outStart).Trim());
    }

    public static (bool Ok, string Output) Stop() =>
        Backend == ApBackend.WiFiDirect ? WiFiDirectAp.Stop() : HostedNetwork.Stop();

    public static HostedStatus QueryStatus()
    {
        if (Backend != ApBackend.WiFiDirect) return HostedNetwork.QueryStatus();

        return new HostedStatus(WiFiDirectAp.IsStarted, WiFiDirectAp.StatusText, "", WiFiDirectAp.ConnectedMacs());
    }

    public static Task<NetworkInterface?> WaitForAdapterAsync(TimeSpan timeout) =>
        Backend == ApBackend.WiFiDirect
            ? WiFiDirectAp.WaitForAdapterAsync(timeout)
            : HostedNetwork.WaitForAdapterAsync(timeout);

    public static string AdapterNotFoundMessage => Backend == ApBackend.WiFiDirect
        ? L.S("Wi-Fi Direct sanal adaptörü bulunamadı.", "Wi-Fi Direct virtual adapter not found.")
        : L.S("Hosted Network sanal adaptörü bulunamadı.", "Hosted Network virtual adapter not found.");

    public static string StartFailedMessage => Backend == ApBackend.WiFiDirect
        ? L.S("Wi-Fi Direct yayını başlatılamadı. Kart bu modu desteklemiyor olabilir; Mobil Etkin Nokta açıksa kapatın.",
              "Could not start the Wi-Fi Direct access point. The adapter may not support this mode; turn off Mobile Hotspot if it is on.")
        : L.S("Erişim noktası başlatılamadı. Wi-Fi kartı takılı ve açık mı? (Sürücü Hosted Network desteklemiyorsa Wi-Fi Direct yöntemini seçin.)",
              "Could not start the access point. Is the Wi-Fi adapter plugged in and enabled? (If the driver does not support Hosted Network, choose the Wi-Fi Direct method.)");
}
