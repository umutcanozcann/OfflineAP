using System.Globalization;

namespace OfflineAP;

public enum Lang { Tr, En }

/// <summary>
/// İki dilli metin (Türkçe / English). Her metin çağrıldığı yerde iki diliyle birlikte yazılır:
/// <c>L.S("Başlat", "Start")</c>, biçimli metin için <c>L.S($"Cihaz bağlandı: {mac}", $"Device connected: {mac}")</c>.
/// Kalıcı denetim metinleri (düğme, etiket, sekme, sütun başlığı, ipucu) <see cref="Bind"/> ile kaydedilir;
/// menüden dil değişince hepsi yeniden yazılır. Zamanlayıcıyla yenilenen metinler bir sonraki yenilemede değişir.
/// Günlüğe yazılmış satırlar yazıldıkları dilde kalır.
/// </summary>
public static class L
{
    public static Lang Current { get; private set; } = Lang.Tr;
    public static bool IsEn => Current == Lang.En;
    public static string Code => Current == Lang.En ? "en" : "tr";

    /// <summary>Dil değişip bütün kayıtlı metinler yeniden yazıldıktan sonra.</summary>
    public static event Action? Changed;

    private static readonly List<Action> Appliers = new();

    public static string S(string tr, string en) => Current == Lang.En ? en : tr;

    /// <summary>Ayar dosyasındaki kod ("tr"/"en"); yoksa Windows'un arayüz dili (Türkçe değilse İngilizce).</summary>
    public static void Init(string? code) =>
        Current = code == "en" ? Lang.En
                : code == "tr" ? Lang.Tr
                : CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "tr" ? Lang.Tr : Lang.En;

    public static void Set(Lang lang)
    {
        if (lang == Current) return;
        Current = lang;
        foreach (var a in Appliers.ToArray()) { try { a(); } catch { } }
        Changed?.Invoke();
    }

    /// <summary>Metni şimdi uygular ve dil değişince yeniden uygulanmak üzere kaydeder.</summary>
    public static void Bind(Action apply)
    {
        apply();
        Appliers.Add(apply);
    }

    /// <summary>Denetimin Text'ini iki dilli bağlar; denetimi geri döndürür (satır içi kullanım için).</summary>
    public static T Text<T>(T control, string tr, string en) where T : Control
    {
        Bind(() => control.Text = S(tr, en));
        return control;
    }

    public static TabPage Tab(TabPage page, string tr, string en)
    {
        Bind(() => page.Text = S(tr, en));
        return page;
    }

    public static ColumnHeader Column(ColumnHeader header, string tr, string en)
    {
        Bind(() => header.Text = S(tr, en));
        return header;
    }

    public static ToolStripItem Item(ToolStripItem item, string tr, string en)
    {
        Bind(() => item.Text = S(tr, en));
        return item;
    }

    public static void Tip(ToolTip tip, Control control, string tr, string en) =>
        Bind(() => tip.SetToolTip(control, S(tr, en)));
}
