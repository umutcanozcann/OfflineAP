namespace OfflineAP;

/// <summary>Dil menüsü (Türkçe / English) ve dil değişince arayüzün yenilenmesi.</summary>
public sealed partial class MainForm
{
    private ToolStripMenuItem? _miTr, _miEn;

    private void BuildLanguageMenu()
    {
        var menu = new MenuStrip { Dock = DockStyle.Top, BackColor = Theme.Card, Font = Theme.Body, Padding = new Padding(8, 2, 0, 2) };
        // Menü başlığı her iki dilde de okunabilsin diye sabit: "Dil / Language".
        var lang = new ToolStripMenuItem("Dil / Language");
        _miTr = new ToolStripMenuItem("Türkçe") { CheckOnClick = false };
        _miEn = new ToolStripMenuItem("English") { CheckOnClick = false };
        _miTr.Click += (_, _) => ChangeLanguage(Lang.Tr);
        _miEn.Click += (_, _) => ChangeLanguage(Lang.En);
        lang.DropDownItems.AddRange(new ToolStripItem[] { _miTr, _miEn });

        var help = L.Item(new ToolStripMenuItem(), "Yardım", "Help") as ToolStripMenuItem;
        var about = L.Item(new ToolStripMenuItem(), "Hakkında", "About");
        about.Click += (_, _) => MessageBox.Show(this,
            L.S($"OfflineAP — internetsiz / kontrollü Wi-Fi erişim noktası\nSürüm {BuildStamp}",
                $"OfflineAP — offline / controlled Wi-Fi access point\nBuild {BuildStamp}"),
            "OfflineAP", MessageBoxButtons.OK, MessageBoxIcon.Information);
        help!.DropDownItems.Add(about);

        menu.Items.AddRange(new ToolStripItem[] { lang, help });
        MainMenuStrip = menu;
        Controls.Add(menu);
        UpdateLanguageChecks();
    }

    private void UpdateLanguageChecks()
    {
        if (_miTr != null) _miTr.Checked = L.Current == Lang.Tr;
        if (_miEn != null) _miEn.Checked = L.Current == Lang.En;
    }

    private void ChangeLanguage(Lang lang)
    {
        if (lang == L.Current) return;
        L.Set(lang);                 // kayıtlı bütün denetim metinleri yeniden yazılır
        _settings.Language = L.Code;
        _settings.Save();
        UpdateLanguageChecks();
        // Zamanlayıcıyla yenilenen ve listelerde duran metinler hemen yenilensin.
        UpdateInternetLabel(null);
        RefreshClients();
        RelocalizeGateViews();
        if (PreviewPath == null) _ = PollAsync();
        AppendLog(L.S("Arayüz dili: Türkçe", "Interface language: English"));
    }
}
