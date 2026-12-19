using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace OfflineAP;

/// <summary>Bant için değiştirilen sürücü ayarlarının ilk değerleri (yayın kapanınca geri yazılır).</summary>
public sealed record BandBackup(string Adapter, string Keyword, string? ModeValue, string? GoOn5Value);

/// <summary>
/// Yayının 2.4 / 5 GHz bandını sürücünün gelişmiş ayarlarıyla sınırlar. Wi-Fi Direct API'si bant seçtirmiyor;
/// kanal sürücünün izin verdiği bantlardan Windows tarafından seçiliyor. Realtek sürücülerinde:
///  - "Wireless Mode" (WirelessMode): 8 Otomatik, 16 b/g/n (yalnız 2.4), 64 a/n/ac (yalnız 5)…
///  - gizli "WdiGOon5GHzBandSupported": 0 iken Wi-Fi Direct grup sahibi 5 GHz'e hiç çıkmıyor.
/// Değerler yayından önce yazılır, yayın kapanınca ilk değerlere döndürülür. Yazmak adaptörü yeniden başlatır.
/// </summary>
public static class BandControl
{
    private const string GoOn5Keyword = "WdiGOon5GHzBandSupported";

    public sealed record ModeOption(string Value, string Display, bool Has24, bool Has5, int Tokens);

    public sealed record Info(string Adapter, string Description, string Keyword, string CurrentValue,
                              IReadOnlyList<ModeOption> Options, string? GoOn5Value)
    {
        public ModeOption? Only24 => Options.Where(o => o.Has24 && !o.Has5).MaxBy(o => o.Tokens);
        public ModeOption? Only5 => Options.Where(o => o.Has5 && !o.Has24).MaxBy(o => o.Tokens);
        public string DisplayOf(string? value) => Options.FirstOrDefault(o => o.Value == value)?.Display ?? value ?? "?";
    }

    /// <summary>Wireless Mode ayarı olan ilk fiziksel Wi-Fi kartı; yoksa null.</summary>
    public static Info? Query()
    {
        const string cmd =
            "$r = @(); " +
            "foreach ($n in @(Get-NetAdapter -Physical | Where-Object { $_.PhysicalMediaType -like '*802.11*' })) { " +
            "  $p = Get-NetAdapterAdvancedProperty -Name $n.Name -ErrorAction SilentlyContinue | " +
            "       Where-Object { $_.RegistryKeyword -like '*WirelessMode*' -or $_.DisplayName -eq 'Wireless Mode' } | Select-Object -First 1; " +
            "  if (-not $p) { continue }; " +
            "  $g = Get-NetAdapterAdvancedProperty -Name $n.Name -AllProperties -RegistryKeyword '" + GoOn5Keyword + "' -ErrorAction SilentlyContinue; " +
            "  $r += [pscustomobject]@{ Name = $n.Name; Desc = $n.InterfaceDescription; Keyword = $p.RegistryKeyword; " +
            "    Value = [string]($p.RegistryValue | Select-Object -First 1); " +
            "    Values = @($p.ValidRegistryValues | ForEach-Object { [string]$_ }); Displays = @($p.ValidDisplayValues | ForEach-Object { [string]$_ }); " +
            "    Go5 = $(if ($g) { [string]($g.RegistryValue | Select-Object -First 1) } else { $null }) } }; " +
            "ConvertTo-Json -InputObject @($r) -Depth 4 -Compress";
        var (_, output) = HostedNetwork.PowerShell(cmd);
        int start = output.IndexOf('[');
        if (start < 0) return null;
        try
        {
            using var doc = JsonDocument.Parse(output[start..]);
            foreach (var a in doc.RootElement.EnumerateArray())
            {
                var values = a.GetProperty("Values").EnumerateArray().Select(v => v.GetString() ?? "").ToList();
                var displays = a.GetProperty("Displays").EnumerateArray().Select(v => v.GetString() ?? "").ToList();
                var options = new List<ModeOption>();
                for (int i = 0; i < Math.Min(values.Count, displays.Count); i++)
                    options.Add(Classify(values[i], displays[i]));
                string? go5 = a.TryGetProperty("Go5", out var g) && g.ValueKind == JsonValueKind.String ? g.GetString() : null;
                return new Info(a.GetProperty("Name").GetString() ?? "", a.GetProperty("Desc").GetString() ?? "",
                                a.GetProperty("Keyword").GetString() ?? "", a.GetProperty("Value").GetString() ?? "", options, go5);
            }
        }
        catch { }
        return null;
    }

    /// <summary>"IEEE 802.11a/n/ac" → 5 GHz; "IEEE 802.11b/g/n" → 2.4 GHz; "Auto" → ikisi.</summary>
    private static ModeOption Classify(string value, string display)
    {
        string s = display.ToLowerInvariant().Replace("ieee", "").Replace("802.11", "").Replace(" ", "");
        if (s.Contains("auto") || s.Contains("otomatik")) return new ModeOption(value, display, true, true, 99);
        var tokens = s.Split('/', ',', '+', '&').Where(t => t.Length > 0).ToList();
        bool has24 = tokens.Contains("b") || tokens.Contains("g");
        bool has5 = tokens.Contains("a") || tokens.Contains("ac");
        return new ModeOption(value, display, has24, has5, tokens.Count);
    }

    /// <summary>
    /// Seçimi sürücüye yazar. İkisi de seçiliyse kaydedilmiş ilk değerlere döner (sürücünün kendi ayarı).
    /// İlk değişiklikte eski değerler settings.BandRestore'a kaydedilir.
    /// </summary>
    public static async Task<string> ApplyAsync(bool b24, bool b5, AppSettings settings)
    {
        if (b24 && b5) return await RestoreAsync(settings);

        var info = await Task.Run(Query);
        if (info == null)
            return L.S("Bant: kartın sürücüsünde \"Wireless Mode\" ayarı yok, bant seçilemiyor (Windows seçer).",
                       "Band: the adapter's driver has no \"Wireless Mode\" setting; band cannot be selected (Windows chooses).");
        var target = b5 ? info.Only5 : info.Only24;
        string ghz = b5 ? "5" : "2.4";
        if (target == null)
            return L.S($"Bant: {ghz} GHz'e sınırlayan bir ayar yok ({info.Description}); bant değiştirilmedi.",
                       $"Band: no driver setting limits to {ghz} GHz ({info.Description}); band unchanged.");

        bool needGo = b5 && info.GoOn5Value != null && info.GoOn5Value != "1";
        bool needMode = info.CurrentValue != target.Value;
        // 2.4'e geçerken grup sahibi 5 GHz izni önceki değerine döner (kayıt varsa)
        string? goBack = !b5 && settings.BandRestore?.GoOn5Value is { } orig && info.GoOn5Value != orig ? orig : null;
        if (!needGo && !needMode && goBack == null)
            return L.S($"Bant: yalnız {ghz} GHz zaten ayarlı ({target.Display}).",
                       $"Band: {ghz} GHz only is already set ({target.Display}).");

        if (settings.BandRestore == null)
        {
            settings.BandRestore = new BandBackup(info.Adapter, info.Keyword, info.CurrentValue, info.GoOn5Value);
            settings.Save();
        }

        var sb = new StringBuilder();
        if (needGo || goBack != null)
            sb.AppendLine(SetProperty(info.Adapter, GoOn5Keyword, needGo ? "1" : goBack!, hidden: true, restart: !needMode));
        if (needMode)
            sb.AppendLine(SetProperty(info.Adapter, info.Keyword, target.Value, hidden: false, restart: true));
        sb.AppendLine(await WaitForAdapterAsync(info.Adapter));
        sb.Append(L.S($"Bant: yalnız {ghz} GHz — {info.Description}: {info.DisplayOf(info.CurrentValue)} → {target.Display}",
                      $"Band: {ghz} GHz only — {info.Description}: {info.DisplayOf(info.CurrentValue)} → {target.Display}")
                + (needGo ? L.S(", Wi-Fi Direct 5 GHz izni açıldı", ", Wi-Fi Direct 5 GHz enabled") : ""));
        return sb.ToString().Trim();
    }

    /// <summary>Kayıtlı ilk değerleri geri yazar (yayın kapanınca / program kapanınca / açılışta artık kalmışsa).</summary>
    public static async Task<string> RestoreAsync(AppSettings settings)
    {
        var b = settings.BandRestore;
        if (b == null) return "";
        var info = await Task.Run(Query);
        var sb = new StringBuilder();
        if (info != null && info.Adapter == b.Adapter)
        {
            bool modeDiff = b.ModeValue != null && info.CurrentValue != b.ModeValue;
            bool goDiff = b.GoOn5Value != null && info.GoOn5Value != b.GoOn5Value;
            if (goDiff) sb.AppendLine(SetProperty(b.Adapter, GoOn5Keyword, b.GoOn5Value!, hidden: true, restart: !modeDiff));
            if (modeDiff) sb.AppendLine(SetProperty(b.Adapter, b.Keyword, b.ModeValue!, hidden: false, restart: true));
            if (goDiff || modeDiff)
            {
                sb.AppendLine(await WaitForAdapterAsync(b.Adapter));
                sb.Append(L.S($"Bant: sürücünün ilk ayarı geri yüklendi ({info.DisplayOf(b.ModeValue)}",
                              $"Band: driver's original setting restored ({info.DisplayOf(b.ModeValue)}")
                        + (b.GoOn5Value != null ? $", {GoOn5Keyword}={b.GoOn5Value}" : "") + ").");
            }
        }
        else
        {
            sb.Append(L.S($"UYARI: Bant ayarı geri yüklenemedi: {b.Adapter} kartı bulunamadı (takılı değil mi?). Kart takılınca program yeniden dener.",
                          $"WARNING: Band setting could not be restored: adapter {b.Adapter} not found (unplugged?). The program will retry when it is plugged in."));
            return sb.ToString();
        }
        settings.BandRestore = null;
        settings.Save();
        return sb.ToString().Trim();
    }

    private static string SetProperty(string adapter, string keyword, string value, bool hidden, bool restart)
    {
        string cmd = $"Set-NetAdapterAdvancedProperty -Name '{adapter.Replace("'", "''")}' -RegistryKeyword '{keyword}' "
                   + $"-RegistryValue '{value}'{(hidden ? " -AllProperties" : "")}{(restart ? "" : " -NoRestart")} -ErrorAction Stop; 'ok'";
        var sw = Stopwatch.StartNew();
        var (_, output) = HostedNetwork.PowerShell(cmd);
        return output.TrimEnd().EndsWith("ok", StringComparison.Ordinal)
            ? L.S($"{keyword} = {value} yazıldı ({sw.Elapsed.TotalSeconds:0.0} sn)",
                  $"{keyword} = {value} written ({sw.Elapsed.TotalSeconds:0.0} s)")
            : L.S($"UYARI: {keyword} = {value} yazılamadı: {output}",
                  $"WARNING: could not write {keyword} = {value}: {output}");
    }

    /// <summary>Yazma kartı yeniden başlatır; radyo hazır olmadan Wi-Fi Direct yayını açılamaz.</summary>
    private static async Task<string> WaitForAdapterAsync(string adapter)
    {
        var sw = Stopwatch.StartNew();
        await Task.Delay(2000);
        while (sw.Elapsed < TimeSpan.FromSeconds(25))
        {
            var (_, s) = HostedNetwork.PowerShell($"(Get-NetAdapter -Name '{adapter.Replace("'", "''")}' -ErrorAction SilentlyContinue).Status");
            s = s.Trim();
            if (s is "Up" or "Disconnected")
            {
                await Task.Delay(2000);
                return L.S($"Kart hazır ({s}, {sw.Elapsed.TotalSeconds:0} sn).", $"Adapter ready ({s}, {sw.Elapsed.TotalSeconds:0} s).");
            }
            await Task.Delay(1000);
        }
        return L.S("UYARI: Kart 25 sn içinde hazır olmadı; yayın açılamayabilir.",
                   "WARNING: Adapter not ready within 25 s; the access point may fail to start.");
    }
}
