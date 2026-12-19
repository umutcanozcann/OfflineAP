using System.Diagnostics;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.RegularExpressions;

namespace OfflineAP;

public sealed record HostedStatus(bool Started, string StatusText, string Channel, IReadOnlyList<string> ClientMacs,
    bool ClientListKnown = true);

/// <summary>netsh wlan hostednetwork + sanal adaptör IP / yönlendirme / güvenlik duvarı ayarları.</summary>
public static class HostedNetwork
{
    public const string FirewallRuleName = "OfflineAP - Allow All Inbound";
    private const string AdapterDescription = "Hosted Network Virtual Adapter";

    public static (int ExitCode, string Output) Netsh(string args)
    {
        var enc = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
        var psi = new ProcessStartInfo("netsh", args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = enc,
            StandardErrorEncoding = enc,
        };
        var sw = Stopwatch.StartNew();
        using var p = Process.Start(psi)!;
        string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit();
        // Açılış/kapanış zaman zaman ~40 sn sürüyor; hangi komutun beklettiği günlükte görünsün.
        string slow = sw.Elapsed.TotalSeconds >= 2
            ? L.S($" [{sw.Elapsed.TotalSeconds:0.0} sn sürdü]", $" [took {sw.Elapsed.TotalSeconds:0.0} s]")
            : "";
        return (p.ExitCode, output.Trim() + slow);
    }

    public static bool IsSupported()
    {
        var (_, output) = Netsh("wlan show drivers");
        var m = Regex.Match(output, @"Hosted network supported\s*:\s*(\w+)", RegexOptions.IgnoreCase);
        return !m.Success || m.Groups[1].Value.Equals("Yes", StringComparison.OrdinalIgnoreCase);
    }

    public static (bool Ok, string Output) Configure(string ssid, string key)
    {
        var (code, output) = Netsh($"wlan set hostednetwork mode=allow ssid=\"{ssid}\" key=\"{key}\" keyUsage=persistent");
        return (code == 0, output);
    }

    public static (bool Ok, string Output) Start()
    {
        var (code, output) = Netsh("wlan start hostednetwork");
        return (code == 0, output);
    }

    public static (bool Ok, string Output) Stop()
    {
        var (code, output) = Netsh("wlan stop hostednetwork");
        return (code == 0, output);
    }

    public static HostedStatus QueryStatus()
    {
        var (_, output) = Netsh("wlan show hostednetwork");
        string status = Regex.Match(output, @"^\s*Status\s*:\s*(.+)$", RegexOptions.Multiline).Groups[1].Value.Trim();
        string channel = Regex.Match(output, @"^\s*Channel\s*:\s*(.+)$", RegexOptions.Multiline).Groups[1].Value.Trim();
        var macs = Regex.Matches(output, @"^\s*((?:[0-9a-f]{2}:){5}[0-9a-f]{2})\s+\S", RegexOptions.Multiline | RegexOptions.IgnoreCase)
            .Select(m => m.Groups[1].Value.ToLowerInvariant())
            .ToList();
        bool started = status.Equals("Started", StringComparison.OrdinalIgnoreCase);
        return new HostedStatus(started, status.Length > 0 ? status : "?", channel, macs);
    }

    /// <summary>NDIS filtre modülleri gerçek adaptörle aynı açıklamayı taşır ama IP arayüzü değildir.</summary>
    public static bool IsFilterPseudoInterface(NetworkInterface nic) =>
        nic.Description.Contains("LightWeight Filter", StringComparison.OrdinalIgnoreCase)
        || nic.Description.Contains("WFP Native MAC Layer", StringComparison.OrdinalIgnoreCase)
        || nic.Description.Contains("QoS Packet Scheduler", StringComparison.OrdinalIgnoreCase)
        || nic.Name.Contains("-WFP Native MAC Layer", StringComparison.OrdinalIgnoreCase);

    public static NetworkInterface? FindAdapter() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.Description.Contains(AdapterDescription, StringComparison.OrdinalIgnoreCase))
            .Where(n => !IsFilterPseudoInterface(n) && IndexOf(n) > 0)
            .OrderByDescending(n => n.OperationalStatus == OperationalStatus.Up)
            .FirstOrDefault();

    public static async Task<NetworkInterface?> WaitForAdapterAsync(TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            var nic = FindAdapter();
            if (nic != null && nic.OperationalStatus == OperationalStatus.Up) return nic;
            await Task.Delay(500);
        }
        return FindAdapter();
    }

    /// <summary>Teşhis için: açıklaması eşleşen tüm arayüzler, numarası ve durumuyla.</summary>
    public static string DescribeCandidates(string descriptionPart) =>
        string.Join(Environment.NewLine, NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.Description.Contains(descriptionPart, StringComparison.OrdinalIgnoreCase))
            .Select(n => L.S($"  aday: no={IndexOf(n)} durum={n.OperationalStatus} "
                             + $"{(IsFilterPseudoInterface(n) ? "[filtre, elendi] " : "")}ad=\"{n.Name}\"",
                             $"  candidate: index={IndexOf(n)} status={n.OperationalStatus} "
                             + $"{(IsFilterPseudoInterface(n) ? "[filter, skipped] " : "")}name=\"{n.Name}\"")));

    /// <summary>netsh'e verilecek arayüz numarası; ad Türkçe/yıldızlı olabildiği ve ICS sonrası değişebildiği için.</summary>
    public static int IndexOf(NetworkInterface nic)
    {
        try { return nic.GetIPProperties().GetIPv4Properties()?.Index ?? -1; }
        catch { return -1; }
    }

    private static NetworkInterface? ByIndex(int index) =>
        NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => IndexOf(n) == index);

    /// <summary>Adres gerçekten adaptöre oturana kadar bekler (ICS adresi geri alabiliyor).</summary>
    public static async Task<bool> WaitForAddressAsync(int index, string ip, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var nic = ByIndex(index);
            if (nic != null && nic.GetIPProperties().UnicastAddresses.Any(a => a.Address.ToString() == ip))
                return true;
            await Task.Delay(500);
        }
        return false;
    }

    /// <summary>Adaptördeki ilk kullanılabilir IPv4 adresi (169.254.x.x sayılmaz).</summary>
    public static string? FirstUsableAddress(int index) =>
        ByIndex(index)?.GetIPProperties().UnicastAddresses
            .Select(a => a.Address)
            .Where(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
            .Select(a => a.ToString())
            .FirstOrDefault(s => !s.StartsWith("169.254.", StringComparison.Ordinal));

    /// <summary>
    /// Adaptörde <paramref name="keep"/> dışındaki IPv4 adreslerini siler: önceki oturumdan kalan
    /// sabit adres ve kapının 10.77.x sanal adresleri. Wi-Fi Direct'te adres Windows'undur
    /// (SharedAccess DHCP'si ona bağlı), bu yüzden "set address" ile sıfırlamak yerine tek tek silinir.
    /// </summary>
    public static string RemoveOtherAddresses(int index, string keep)
    {
        var nic = ByIndex(index);
        if (nic == null) return "";
        var extra = nic.GetIPProperties().UnicastAddresses
            .Where(a => a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
            .Select(a => a.Address.ToString())
            .Where(a => a != keep && !a.StartsWith("169.254.", StringComparison.Ordinal))
            .ToList();
        if (extra.Count == 0) return "";
        int failed = 0;
        foreach (var a in extra)
            if (Netsh($"interface ipv4 delete address name=\"{index}\" address={a}").ExitCode != 0) failed++;
        string list = string.Join(", ", extra.Take(4)) + (extra.Count > 4 ? ", …" : "");
        return L.S($"Adaptörden {extra.Count} eski adres silindi ({list})", $"Removed {extra.Count} old address(es) from the adapter ({list})")
             + (failed > 0 ? L.S($" — {failed} tanesi silinemedi", $" — {failed} could not be removed") : "");
    }

    public static string CurrentAddresses(int index)
    {
        var nic = ByIndex(index);
        if (nic == null) return L.S("(adaptör yok)", "(no adapter)");
        var list = nic.GetIPProperties().UnicastAddresses
            .Where(a => a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
            .Select(a => a.Address.ToString());
        return string.Join(", ", list);
    }

    /// <param name="setAddress">false: adres Windows'undur (Wi-Fi Direct), dokunulmaz.</param>
    /// <param name="firewall">false: kurallar <see cref="ConfigureFirewall"/> ile yayından önce kuruldu.</param>
    public static string ConfigureAdapter(string alias, string ip, bool allowInbound, bool setAddress = true, bool firewall = true)
    {
        var sb = new StringBuilder();
        void Run(string args)
        {
            var (code, output) = Netsh(args);
            sb.AppendLine($"netsh {args} -> {code}{(output.Length > 0 ? " " + output : "")}");
        }

        // Sabit IP, ağ geçidi YOK
        if (setAddress)
            Run($"interface ipv4 set address name=\"{alias}\" source=static address={ip} mask=255.255.255.0");
        // Bu arayüzden başka ağa yönlendirme (internet) kapalı
        Run($"interface ipv4 set interface interface=\"{alias}\" forwarding=disabled");
        Run($"interface ipv6 set interface interface=\"{alias}\" forwarding=disabled");

        // Sanal IP'ler (onay kapısı) beklemeden kullanılabilsin
        Run($"interface ipv4 set interface interface=\"{alias}\" dadtransmits=0");

        if (firewall) sb.AppendLine(ConfigureFirewall(ip, allowInbound));
        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// Gelen bağlantı kuralları. Adaptör yeni açılırken ya da kapanırken güvenlik duvarı komutları
    /// ~40 sn bekletiliyor (laptopta ölçüldü); Wi-Fi Direct'te bu yüzden yayın açılmadan önce çağrılır.
    /// </summary>
    public static string ConfigureFirewall(string ip, bool allowInbound)
    {
        var sb = new StringBuilder();
        void Run(string args)
        {
            var (code, output) = Netsh(args);
            sb.AppendLine($"netsh {args} -> {code}{(output.Length > 0 ? " " + output : "")}");
        }

        Run($"advfirewall firewall delete rule name=\"{FirewallRuleName}\"");
        Run($"advfirewall firewall delete rule name=\"{ServicesRuleName}\"");
        if (allowInbound)
            Run($"advfirewall firewall add rule name=\"{FirewallRuleName}\" dir=in action=allow localip={ip} profile=any");
        // Uygulamanın kendi DHCP/DNS/aktarım dinleyicileri (yalnız AP adresleri)
        string exe = Environment.ProcessPath ?? "";
        Run($"advfirewall firewall add rule name=\"{ServicesRuleName}\" dir=in action=allow program=\"{exe}\" localip={ip},{VirtualNet} profile=any");
        return sb.ToString().TrimEnd();
    }

    public static string DisableForwarding(string alias)
    {
        var (c4, o4) = Netsh($"interface ipv4 set interface interface=\"{alias}\" forwarding=disabled");
        var (c6, o6) = Netsh($"interface ipv6 set interface interface=\"{alias}\" forwarding=disabled");
        return L.S($"Yönlendirme kapatıldı -> {c4} {o4} / {c6} {o6}", $"Forwarding disabled -> {c4} {o4} / {c6} {o6}");
    }

    public const string ServicesRuleName = "OfflineAP - Services";
    public const string AnnouncementsRuleName = "OfflineAP - PC duyurulari engel";
    public const string RawSocketRuleName = "OfflineAP - Ham soket";
    public const string VirtualNet = "10.77.0.0/16";

    /// <summary>
    /// PC'nin AP ağına kendini duyurmasını (adını ve servislerini telefona bildiren NetBIOS, SSDP,
    /// WS-Discovery, mDNS, LLMNR yayınları) yalnız sanal AP adaptörlerinde engeller. Kural yayın
    /// AÇILMADAN önce kurulur: adaptör yeni açılırken güvenlik duvarı komutları ~40 sn bekletiliyor ve
    /// telefon o arada bağlanabiliyor. Sanal adaptörler kalıcıdır (yayın kapalıyken "Disconnected" durur)
    /// ve başka bir iş için kullanılmaz. netsh arayüz adıyla kural kuramadığı için PowerShell kullanılır.
    /// allowMdns: UDP 5353 engellenmez — iPhone AirPlay/ekran yansıtma alıcısını (uxplay) mDNS ile bulur.
    /// </summary>
    public static string BlockPcAnnouncements(bool allowMdns)
    {
        string ports = allowMdns ? "137,138,1900,3702,5355" : "137,138,1900,3702,5353,5355";
        string cmd =
            $"Remove-NetFirewallRule -DisplayName '{AnnouncementsRuleName}' -ErrorAction SilentlyContinue; " +
            "$a = @(Get-NetAdapter -IncludeHidden | Where-Object { $_.InterfaceDescription -like '*Wi-Fi Direct Virtual Adapter*' " +
            "-or $_.InterfaceDescription -like '*Hosted Network Virtual Adapter*' } | ForEach-Object Name); " +
            "if ($a.Count -eq 0) { 'yok'; exit }; " +
            $"New-NetFirewallRule -DisplayName '{AnnouncementsRuleName}' -Direction Outbound -Action Block " +
            $"-Protocol UDP -RemotePort {ports} -InterfaceAlias $a -Profile Any -ErrorAction Stop | Out-Null; " +
            "'ok ' + ($a -join ', ')";
        try
        {
            var (_, output) = PowerShell(cmd);
            // "ok …" / "yok" betiğin kendi çıktı anahtarlarıdır; karşılaştırma dile bağlı değildir.
            if (output.StartsWith("ok ", StringComparison.Ordinal))
                return L.S($"PC'nin AP ağına ad/servis duyuruları engellendi ({output[3..]})",
                           $"PC name/service announcements to the AP network blocked ({output[3..]})")
                     + (allowMdns
                         ? L.S(" — mDNS (UDP 5353) AÇIK: AirPlay/yansıtma alıcısı görünür.",
                               " — mDNS (UDP 5353) OPEN: AirPlay/mirroring receiver stays visible.")
                         : ".");
            if (output == "yok")
                return L.S("UYARI: Sanal AP adaptörü bulunamadı; PC'nin ad/servis duyuruları engellenemedi.",
                           "WARNING: Virtual AP adapter not found; PC name/service announcements could not be blocked.");
            return L.S("UYARI: PC duyurularını engelleyen kural kurulamadı: ",
                       "WARNING: Could not create the firewall rule blocking PC announcements: ") + Regex.Replace(output, @"\s+", " ");
        }
        catch (Exception ex)
        {
            return L.S("UYARI: PC duyurularını engelleyen kural kurulamadı: ",
                       "WARNING: Could not create the firewall rule blocking PC announcements: ") + ex.Message;
        }
    }

    /// <summary>
    /// Duyuru engeli kuralı bu arayüzü kapsıyor mu? Bant değişince kart yeniden başlar ve Windows Wi-Fi Direct
    /// adaptörlerini yeni adlarla oluşturur; yayından önce kurulan kural yeni adaptörü kapsamayabilir.
    /// </summary>
    public static bool AnnouncementRuleCovers(string alias)
    {
        var (_, output) = PowerShell(
            $"(Get-NetFirewallRule -DisplayName '{AnnouncementsRuleName}' -ErrorAction SilentlyContinue | " +
            "Get-NetFirewallInterfaceFilter).InterfaceAlias");
        return output.Replace("\r", "").Split('\n').Any(l => l.Trim().Equals(alias, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>PowerShell komutu çalıştırır; komut kodlanarak verilir (tırnak/kaçış sorunu olmaz), çıktı UTF-8 okunur.</summary>
    public static (int ExitCode, string Output) PowerShell(string command)
    {
        string full = "[Console]::OutputEncoding = [Text.Encoding]::UTF8; $ProgressPreference = 'SilentlyContinue'; " + command;
        string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(full));
        var psi = new ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        using var proc = Process.Start(psi)!;
        var err = proc.StandardError.ReadToEndAsync();
        string output = proc.StandardOutput.ReadToEnd();
        proc.WaitForExit();
        return (proc.ExitCode, (output + err.Result).Trim());
    }

    public static string RemoveFirewallRule()
    {
        var (c1, o1) = Netsh($"advfirewall firewall delete rule name=\"{FirewallRuleName}\"");
        var (c2, o2) = Netsh($"advfirewall firewall delete rule name=\"{ServicesRuleName}\"");
        var (c3, o3) = Netsh($"advfirewall firewall delete rule name=\"{AnnouncementsRuleName}\"");
        Netsh($"advfirewall firewall delete rule name=\"{RawSocketRuleName}\"");
        Netsh($"advfirewall firewall delete rule name=\"{RawSocketRuleName} (test)\"");
        return L.S($"Güvenlik duvarı kuralları silindi -> {c1} {o1} / {c2} {o2} / {c3} {o3}",
                   $"Firewall rules removed -> {c1} {o1} / {c2} {o2} / {c3} {o3}");
    }

    /// <summary>Sanal IP'leri temizler: adaptörde yalnız AP adresi kalır.</summary>
    public static string ResetAdapterAddresses(string alias, string ip)
    {
        var (code, output) = Netsh($"interface ipv4 set address name=\"{alias}\" source=static address={ip} mask=255.255.255.0");
        return L.S($"Sanal IP'ler temizlendi -> {code} {output}", $"Virtual IPs cleared -> {code} {output}");
    }

    /// <summary>Makinede herhangi bir arayüzde IPv4 yönlendirme açık mı?</summary>
    public static IReadOnlyList<string> InterfacesWithForwarding() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.Supports(NetworkInterfaceComponent.IPv4))
            .Where(n =>
            {
                try { return n.GetIPProperties().GetIPv4Properties()?.IsForwardingEnabled == true; }
                catch { return false; }
            })
            .Select(n => n.Name)
            .ToList();
}
