namespace OfflineAP;

public enum Verdict { Pending, Allow, Deny }

public sealed class RuleItem
{
    /// <summary>"ornek.com" yalnız o adı, "*.ornek.com" hem ornek.com'u hem tüm alt alan adlarını kapsar.</summary>
    public string Pattern { get; set; } = "";
    public bool Allow { get; set; }
    public DateTime Created { get; set; } = DateTime.Now;
}

/// <summary>
/// Hazır profil. <see cref="Name"/> ayarlarda saklanan anahtardır (ActivePresets, TunnelBlockName); değiştirilmez.
/// Ekranda <see cref="DisplayName"/> / <see cref="DisplayNote"/> gösterilir (geçerli dilde).
/// </summary>
public sealed record Preset(string Name, string[] Patterns, string Note, bool Allow = true)
{
    public string EnName { get; init; } = "";
    public string EnNote { get; init; } = "";

    public string DisplayName => L.S(Name, EnName.Length > 0 ? EnName : Name);
    public string DisplayNote => L.S(Note, EnNote.Length > 0 ? EnNote : Note);

    // CheckedListBox öğe metni
    public override string ToString() => DisplayName;
}

public static class Presets
{
    public const string TunnelBlockName = "ENGEL: Şifreli DNS ve gizlilik tünelleri";

    public static readonly Preset[] All =
    {
        new(TunnelBlockName,
            new[] { "*.nextdns.io", "dns.google", "dns.google.com", "*.cloudflare-dns.com", "one.one.one.one", "*.quad9.net",
                    "doh.opendns.com", "*.adguard-dns.com", "*.dns.adguard.com", "dns.controld.com",
                    "mask.icloud.com", "mask-h2.icloud.com", "mask-api.icloud.com", "*.3gppnetwork.org" },
            "Şifreli DNS (DoH/DoT), iCloud Özel Geçiş ve Wi-Fi arama. İzin verilirse cihaz alan adı sorgularını bu kapıyı " +
            "atlayarak yapar: istekler listeye düşmez ve uygulamalar yine de bağlanamaz. Açık kalması önerilir.",
            Allow: false)
        {
            EnName = "BLOCK: Encrypted DNS and privacy tunnels",
            EnNote = "Encrypted DNS (DoH/DoT), iCloud Private Relay and Wi-Fi calling. If allowed, the device resolves domain names " +
                     "bypassing this gate: requests don't appear in the list and apps still can't connect. Keeping it on is recommended.",
        },
        new("Android bağlantı kontrolü",
            new[] { "connectivitycheck.gstatic.com", "connectivitycheck.android.com", "clients3.google.com", "www.google.com" },
            "Android'in \"internet var\" demesi için. Onaylanmazsa telefon Wi-Fi'yi internetsiz sayar.")
        {
            EnName = "Android connectivity check",
            EnNote = "Lets Android report \"internet available\". If not allowed, the phone treats the Wi-Fi as having no internet.",
        },
        new("iPhone bağlantı kontrolü",
            new[] { "captive.apple.com", "www.appleiphonecell.com" },
            "iOS'un \"internet var\" demesi için.")
        {
            EnName = "iPhone connectivity check",
            EnNote = "Lets iOS report \"internet available\".",
        },
        new("Google anlık bildirim (FCM)",
            new[] { "mtalk.google.com", "mtalk4.google.com", "alt1-mtalk.google.com", "alt2-mtalk.google.com", "alt3-mtalk.google.com",
                    "alt4-mtalk.google.com", "alt5-mtalk.google.com", "alt6-mtalk.google.com", "alt7-mtalk.google.com", "alt8-mtalk.google.com",
                    "android.googleapis.com", "fcm.googleapis.com", "firebaseinstallations.googleapis.com" },
            "Android'de WhatsApp/Instagram bildirimleri bu kanaldan gelir.")
        {
            EnName = "Google push notifications (FCM)",
            EnNote = "On Android, WhatsApp/Instagram notifications arrive through this channel.",
        },
        new("Apple anlık bildirim (APNs)",
            new[] { "*.push.apple.com" },
            "iPhone'da uygulama bildirimleri bu kanaldan gelir.")
        {
            EnName = "Apple push notifications (APNs)",
            EnNote = "On iPhone, app notifications arrive through this channel.",
        },
        new("WhatsApp",
            new[] { "*.whatsapp.net", "*.whatsapp.com", "*.wa.me" },
            "Mesajlaşma (5222/443) ve medya (mmg / *.cdn.whatsapp.net).")
        {
            EnName = "WhatsApp",
            EnNote = "Messaging (5222/443) and media (mmg / *.cdn.whatsapp.net).",
        },
        new("Instagram",
            new[] { "*.instagram.com", "*.cdninstagram.com", "*.fbcdn.net", "graph.facebook.com", "b-graph.facebook.com",
                    "edge-mqtt.facebook.com", "gateway.facebook.com" },
            "Uygulama API'si, görsel/video CDN'i, oturum açma ve anlık mesaj/bildirim kanalı (edge-mqtt).")
        {
            EnName = "Instagram",
            EnNote = "App API, image/video CDN, sign-in and real-time messaging/notification channel (edge-mqtt).",
        },
    };
}

public static class RuleEngine
{
    public static bool Matches(string pattern, string host)
    {
        pattern = pattern.Trim().TrimEnd('.').ToLowerInvariant();
        if (pattern.StartsWith("*."))
        {
            var root = pattern[2..];
            return host == root || host.EndsWith("." + root, StringComparison.Ordinal);
        }
        return host == pattern;
    }

    /// <summary>
    /// En özgül eşleşen kural kazanır (uzun desen). Eşitlikte kullanıcı kuralı hazır profile,
    /// engel kararı izne üstün gelir.
    /// </summary>
    public static (Verdict Verdict, string? Source) Evaluate(string host, IEnumerable<RuleItem> userRules, IEnumerable<string> activePresets)
    {
        host = host.TrimEnd('.').ToLowerInvariant();
        var candidates = new List<(string Pattern, bool Allow, bool User, string Source)>();

        foreach (var r in userRules)
            if (Matches(r.Pattern, host))
                candidates.Add((r.Pattern, r.Allow, true, L.S("Kural: ", "Rule: ") + r.Pattern));

        var active = activePresets.ToHashSet();
        foreach (var p in Presets.All.Where(p => active.Contains(p.Name)))
            foreach (var pat in p.Patterns)
                if (Matches(pat, host))
                    candidates.Add((pat, p.Allow, false, L.S("Profil: ", "Preset: ") + p.DisplayName));

        if (candidates.Count == 0) return (Verdict.Pending, null);

        var best = candidates
            .OrderByDescending(c => Specificity(c.Pattern))
            .ThenByDescending(c => c.User)
            .ThenBy(c => c.Allow) // false (engel) önce
            .First();
        return (best.Allow ? Verdict.Allow : Verdict.Deny, best.Source);
    }

    private static int Specificity(string pattern) =>
        pattern.StartsWith("*.") ? pattern.Length : 100_000 + pattern.Length; // tam ad her zaman jokerden özgül
}
