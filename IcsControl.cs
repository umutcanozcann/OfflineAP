using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace OfflineAP;

/// <summary>
/// Wi-Fi Direct yayınında Windows, SharedAccess servisini yalnız DHCP sunucusu olarak devreye
/// sokar: sanal adaptöre kapsam adresini (192.168.137.1) verir ve istemcilere bu ağdan adres
/// dağıtır. Bu modda paylaşım (NAT), IP yönlendirme ve DNS vekili AÇILMAZ. Servis durdurulmamalı:
/// Windows istemcinin adresini bu DHCP'den öğrenemezse bağlantıyı kabul etmez ve cihazı düşürür.
/// (Paylaşım/NAT'ı açan, Mobil Etkin Nokta'dır; o açıkken bu yayın zaten başlatılamaz.)
/// </summary>
public static class IcsControl
{
    private const string Service = "SharedAccess";
    private static readonly string KeyPath = $@"SYSTEM\CurrentControlSet\Services\{Service}";

    private static (int ExitCode, string Output) Sc(string args)
    {
        var enc = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
        var psi = new ProcessStartInfo("sc.exe", args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = enc,
            StandardErrorEncoding = enc,
        };
        using var p = Process.Start(psi)!;
        string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, Regex.Replace(output.Trim(), @"\s+", " "));
    }

    public static bool IsRunning()
    {
        var (_, output) = Sc($"query {Service}");
        // "STATE : 4 RUNNING" / "START_PENDING" — ikisi de açık sayılır
        var m = Regex.Match(output, @"STATE\s*:\s*(\d+)");
        return m.Success && m.Groups[1].Value is "2" or "4";
    }

    /// <summary>Windows'un adaptöre verdiği ve DHCP'sinin dağıttığı ağın adresi (varsayılan 192.168.137.1).</summary>
    public static string ScopeAddress()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(KeyPath + @"\Parameters");
            if (k?.GetValue("ScopeAddress") is string s && s.Length > 0) return s;
        }
        catch { }
        return "192.168.137.1";
    }

    /// <summary>
    /// Yayın AÇILMADAN ÖNCE çağrılır. Servis devre dışıysa (eski sürümler yayın boyunca öyle
    /// bırakıyordu) elle başlatılabilir yapar; Windows yayın açılınca servisi kendisi başlatır.
    /// </summary>
    public static string EnsureAvailable()
    {
        int start;
        using (var k = Registry.LocalMachine.OpenSubKey(KeyPath))
            start = k?.GetValue("Start") is int v ? v : 3;
        if (start != 4) return "";

        var (code, output) = Sc($"config {Service} start= demand");
        return code == 0
            ? L.S($"{Service} servisi devre dışıydı; elle başlatılabilir yapıldı (Windows DHCP'si için gerekli).",
                  $"{Service} service was disabled; set to manual start (required for Windows DHCP).")
            : L.S($"UYARI: {Service} servisi devre dışı ve açılamadı -> {code} {output}. Cihazlar IP alamaz ve düşer.",
                  $"WARNING: {Service} service is disabled and could not be enabled -> {code} {output}. Devices will not get an IP and will drop.");
    }
}
