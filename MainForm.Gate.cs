using System.Text;

namespace OfflineAP;

public sealed partial class MainForm
{
    // ---------------- İstekler ----------------
    private readonly ListView _lvHosts = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, GridLines = true, MultiSelect = true };
    private readonly Dictionary<string, ListViewItem> _hostItems = new();
    private readonly CheckBox _chkPendingOnly = new() { AutoSize = true };

    // ---------------- Kurallar ----------------
    // Öğeler Preset nesneleridir: ekranda DisplayName (ToString), ayarlarda Name (anahtar) kullanılır.
    private readonly CheckedListBox _clbPresets = new() { Dock = DockStyle.Fill, CheckOnClick = true, IntegralHeight = false };
    private readonly Label _lblPresetInfo = new() { Dock = DockStyle.Bottom, Height = 110, Padding = new Padding(4), ForeColor = Color.DimGray };
    private readonly ListView _lvRules = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, GridLines = true, MultiSelect = true };
    private readonly TextBox _txtRule = new() { Width = 240 };
    private bool _loadingPresets;

    // ---------------- Bağlantılar ----------------
    private readonly ListView _lvConns = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, GridLines = true };
    private readonly List<ConnRecord> _allRecords = new();
    private const int MaxConnRows = 5000;

    private TabPage BuildRequestsTab()
    {
        var page = L.Tab(new TabPage(), "İstekler (onay)", "Requests (approval)");
        L.Column(_lvHosts.Columns.Add("", 260), "Alan adı", "Domain");
        L.Column(_lvHosts.Columns.Add("", 80), "Durum", "Status");
        L.Column(_lvHosts.Columns.Add("", 170), "Karar kaynağı", "Decision source");
        L.Column(_lvHosts.Columns.Add("", 170), "Cihaz", "Device");
        L.Column(_lvHosts.Columns.Add("", 80), "Portlar", "Ports");
        L.Column(_lvHosts.Columns.Add("", 50, HorizontalAlignment.Right), "Sorgu", "Queries");
        L.Column(_lvHosts.Columns.Add("", 60, HorizontalAlignment.Right), "Bağlantı", "Conns");
        L.Column(_lvHosts.Columns.Add("", 75, HorizontalAlignment.Right), "Gönderilen", "Sent");
        L.Column(_lvHosts.Columns.Add("", 75, HorizontalAlignment.Right), "Alınan", "Received");
        L.Column(_lvHosts.Columns.Add("", 70), "Son görülme", "Last seen");

        var tools = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(2) };
        var btnAllow = L.Text(new Button { AutoSize = true, BackColor = Color.Honeydew }, "İzin ver", "Allow");
        var btnAllowSub = L.Text(new Button { AutoSize = true, BackColor = Color.Honeydew }, "Alt alan adlarıyla izin ver", "Allow with subdomains");
        var btnDeny = L.Text(new Button { AutoSize = true, BackColor = Color.MistyRose }, "Engelle", "Block");
        var btnDenySub = L.Text(new Button { AutoSize = true, BackColor = Color.MistyRose }, "Alt alan adlarıyla engelle", "Block with subdomains");
        var btnRemove = L.Text(new Button { AutoSize = true }, "Kuralı kaldır", "Remove rule");
        var btnClear = L.Text(new Button { AutoSize = true }, "Listeyi temizle", "Clear list");
        L.Text(_chkPendingOnly, "Yalnız bekleyenler", "Pending only");
        _chkPendingOnly.Margin = new Padding(12, 7, 3, 0);
        tools.Controls.AddRange(new Control[] { btnAllow, btnAllowSub, btnDeny, btnDenySub, btnRemove, btnClear, _chkPendingOnly });

        btnAllow.Click += (_, _) => RuleFromSelection(allow: true, subdomains: false);
        btnAllowSub.Click += (_, _) => RuleFromSelection(allow: true, subdomains: true);
        btnDeny.Click += (_, _) => RuleFromSelection(allow: false, subdomains: false);
        btnDenySub.Click += (_, _) => RuleFromSelection(allow: false, subdomains: true);
        btnRemove.Click += (_, _) => RemoveRulesForSelection();
        btnClear.Click += (_, _) => { _gate?.ClearHosts(); _hostItems.Clear(); _lvHosts.Items.Clear(); };
        _chkPendingOnly.CheckedChanged += (_, _) => { _hostItems.Clear(); _lvHosts.Items.Clear(); RefreshGateViews(); };

        var menu = new ContextMenuStrip();
        L.Item(menu.Items.Add("", null, (_, _) => RuleFromSelection(true, false)), "İzin ver", "Allow");
        L.Item(menu.Items.Add("", null, (_, _) => RuleFromSelection(true, true)), "Alt alan adlarıyla izin ver", "Allow with subdomains");
        L.Item(menu.Items.Add("", null, (_, _) => RuleFromSelection(false, false)), "Engelle", "Block");
        L.Item(menu.Items.Add("", null, (_, _) => RuleFromSelection(false, true)), "Alt alan adlarıyla engelle", "Block with subdomains");
        L.Item(menu.Items.Add("", null, (_, _) => RemoveRulesForSelection()), "Kuralı kaldır", "Remove rule");
        menu.Items.Add(new ToolStripSeparator());
        L.Item(menu.Items.Add("", null, (_, _) =>
        {
            var hosts = SelectedHosts();
            if (hosts.Count > 0) Clipboard.SetText(string.Join(Environment.NewLine, hosts));
        }), "Alan adını kopyala", "Copy domain");
        _lvHosts.ContextMenuStrip = menu;

        var hint = L.Text(new Label
        {
            Dock = DockStyle.Bottom, Height = 34, ForeColor = Color.DimGray, Padding = new Padding(4, 2, 4, 2),
        },
            "Sarı = onay bekliyor (bağlantı \"Onay bekleme\" süresince tutulur), yeşil = izinli, kırmızı = engelli, gri = DNS sormadan doğrudan IP'ye deneme (aktarılamaz). " +
            "\"Alt alan adlarıyla\" seçeneği ör. scontent-ist1-1.cdninstagram.com için *.cdninstagram.com kuralı ekler.",
            "Yellow = awaiting approval (the connection is held for the \"Approval wait\" time), green = allowed, red = blocked, grey = direct IP attempt without DNS (cannot be relayed). " +
            "\"With subdomains\" adds e.g. a *.cdninstagram.com rule for scontent-ist1-1.cdninstagram.com.");
        page.Controls.Add(_lvHosts);
        page.Controls.Add(tools);
        page.Controls.Add(hint);
        return page;
    }

    private TabPage BuildRulesTab()
    {
        var page = L.Tab(new TabPage(), "Kurallar ve profiller", "Rules and presets");

        foreach (var p in Presets.All) _clbPresets.Items.Add(p);
        _clbPresets.ItemCheck += (_, e) =>
        {
            if (_loadingPresets) return;
            var preset = (Preset)_clbPresets.Items[e.Index];
            bool on = e.NewValue == CheckState.Checked;
            BeginInvoke(() =>
            {
                _settings.ActivePresets = _clbPresets.CheckedItems.Cast<Preset>().Select(p => p.Name).ToList();
                PushRules();
                AppendLog(L.S($"Profil {(on ? "açıldı" : "kapatıldı")}: {preset.DisplayName}",
                              $"Preset {(on ? "enabled" : "disabled")}: {preset.DisplayName}"));
            });
        };
        _clbPresets.SelectedIndexChanged += (_, _) => UpdatePresetInfo();

        var left = L.Text(new GroupBox { Dock = DockStyle.Left, Width = 330, Padding = new Padding(6) },
            "Hazır profiller (işaretli = etkin)", "Presets (checked = active)");
        left.Controls.Add(_clbPresets);
        left.Controls.Add(_lblPresetInfo);

        L.Column(_lvRules.Columns.Add("", 300), "Desen", "Pattern");
        L.Column(_lvRules.Columns.Add("", 80), "Karar", "Decision");
        L.Column(_lvRules.Columns.Add("", 140), "Eklenme", "Added");

        var tools = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(2) };
        var btnAddAllow = L.Text(new Button { AutoSize = true, BackColor = Color.Honeydew }, "İzin kuralı ekle", "Add allow rule");
        var btnAddDeny = L.Text(new Button { AutoSize = true, BackColor = Color.MistyRose }, "Engel kuralı ekle", "Add block rule");
        var btnDel = L.Text(new Button { AutoSize = true }, "Seçili kuralları sil", "Delete selected rules");
        var lblPattern = L.Text(new Label { AutoSize = true, Margin = new Padding(6, 7, 2, 0) }, "Desen:", "Pattern:");
        tools.Controls.AddRange(new Control[] { lblPattern, _txtRule, btnAddAllow, btnAddDeny, btnDel });
        btnAddAllow.Click += (_, _) => AddRuleFromTextBox(true);
        btnAddDeny.Click += (_, _) => AddRuleFromTextBox(false);
        btnDel.Click += (_, _) =>
        {
            var pats = _lvRules.SelectedItems.Cast<ListViewItem>().Select(i => i.Text).ToHashSet();
            _settings.Rules.RemoveAll(r => pats.Contains(r.Pattern));
            PushRules();
        };

        var right = L.Text(new GroupBox { Dock = DockStyle.Fill, Padding = new Padding(6) },
            "Kendi kurallarınız (profillere göre önceliklidir)", "Your rules (take precedence over presets)");
        var hint = L.Text(new Label { Dock = DockStyle.Bottom, Height = 34, ForeColor = Color.DimGray },
            "\"ornek.com\" yalnız o adı, \"*.ornek.com\" ornek.com ve tüm alt alan adlarını kapsar. " +
            "En özgül desen kazanır; eşitlikte engel izne üstün gelir.",
            "\"example.com\" matches only that name, \"*.example.com\" matches example.com and all its subdomains. " +
            "The most specific pattern wins; on a tie, block beats allow.");
        right.Controls.Add(_lvRules);
        right.Controls.Add(tools);
        right.Controls.Add(hint);

        page.Controls.Add(right);
        page.Controls.Add(left);
        return page;
    }

    private TabPage BuildConnectionsTab()
    {
        var page = L.Tab(new TabPage(), "Bağlantı kaydı", "Connection log");
        L.Column(_lvConns.Columns.Add("", 130), "Zaman", "Time");
        L.Column(_lvConns.Columns.Add("", 170), "Cihaz", "Device");
        L.Column(_lvConns.Columns.Add("", 250), "Alan adı", "Domain");
        L.Column(_lvConns.Columns.Add("", 50, HorizontalAlignment.Right), "Port", "Port");
        L.Column(_lvConns.Columns.Add("", 190), "Sonuç", "Result");
        L.Column(_lvConns.Columns.Add("", 80, HorizontalAlignment.Right), "Gönderilen", "Sent");
        L.Column(_lvConns.Columns.Add("", 80, HorizontalAlignment.Right), "Alınan", "Received");
        L.Column(_lvConns.Columns.Add("", 70, HorizontalAlignment.Right), "Süre", "Duration");

        var tools = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(2) };
        var btnCsv = L.Text(new Button { AutoSize = true }, "CSV olarak kaydet…", "Save as CSV…");
        var btnClear = L.Text(new Button { AutoSize = true }, "Temizle", "Clear");
        tools.Controls.AddRange(new Control[] { btnCsv, btnClear });
        btnCsv.Click += (_, _) => ExportCsv();
        btnClear.Click += (_, _) => { _allRecords.Clear(); _lvConns.Items.Clear(); };

        page.Controls.Add(_lvConns);
        page.Controls.Add(tools);
        return page;
    }

    // ---------------- Kural işlemleri ----------------

    private void LoadRulesUi()
    {
        _loadingPresets = true;
        for (int i = 0; i < _clbPresets.Items.Count; i++)
            _clbPresets.SetItemChecked(i, _settings.ActivePresets.Contains(((Preset)_clbPresets.Items[i]).Name));
        _loadingPresets = false;
        RefreshRulesList();
    }

    private void UpdatePresetInfo()
    {
        _lblPresetInfo.Text = _clbPresets.SelectedItem is Preset p
            ? p.DisplayNote + Environment.NewLine + string.Join("   ", p.Patterns)
            : "";
    }

    /// <summary>Dil değişince profil adlarını yeniden yazar; işaretler ayarlardaki anahtarlardan (Name) geri yüklenir.</summary>
    private void RelocalizePresets()
    {
        _loadingPresets = true;
        try
        {
            int selected = _clbPresets.SelectedIndex;
            _clbPresets.BeginUpdate();
            _clbPresets.Items.Clear();
            foreach (var p in Presets.All) _clbPresets.Items.Add(p);
            for (int i = 0; i < _clbPresets.Items.Count; i++)
                _clbPresets.SetItemChecked(i, _settings.ActivePresets.Contains(((Preset)_clbPresets.Items[i]).Name));
            if (selected >= 0 && selected < _clbPresets.Items.Count) _clbPresets.SelectedIndex = selected;
            _clbPresets.EndUpdate();
        }
        finally
        {
            _loadingPresets = false;
        }
        UpdatePresetInfo();
    }

    private void PushRules()
    {
        _gate?.SetRules(_settings.Rules, _settings.ActivePresets);
        SaveSettings();
        RefreshRulesList();
        RefreshGateViews();
    }

    private void RefreshRulesList()
    {
        _lvRules.BeginUpdate();
        _lvRules.Items.Clear();
        foreach (var r in _settings.Rules.OrderBy(r => r.Pattern.TrimStart('*', '.')))
        {
            var item = new ListViewItem(r.Pattern) { BackColor = r.Allow ? Color.Honeydew : Color.MistyRose };
            item.SubItems.Add(r.Allow ? L.S("İzin", "Allow") : L.S("Engel", "Block"));
            item.SubItems.Add(r.Created.ToString("dd.MM.yyyy HH:mm"));
            _lvRules.Items.Add(item);
        }
        _lvRules.EndUpdate();
    }

    private void SetRule(string pattern, bool allow)
    {
        pattern = pattern.Trim().TrimEnd('.').ToLowerInvariant();
        if (pattern.Length == 0) return;
        _settings.Rules.RemoveAll(r => r.Pattern == pattern);
        _settings.Rules.Add(new RuleItem { Pattern = pattern, Allow = allow, Created = DateTime.Now });
        AppendLog(L.S($"Kural: {(allow ? "İZİN" : "ENGEL")} {pattern}", $"Rule: {(allow ? "ALLOW" : "BLOCK")} {pattern}"));
    }

    private void AddRuleFromTextBox(bool allow)
    {
        var text = _txtRule.Text.Trim();
        if (text.Length == 0 || text.Contains(' ') || (text.Contains('*') && !text.StartsWith("*.")))
        {
            MessageBox.Show(this,
                L.S("Desen \"ornek.com\" ya da \"*.ornek.com\" biçiminde olmalı.", "The pattern must be in the form \"example.com\" or \"*.example.com\"."),
                "OfflineAP", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        SetRule(text, allow);
        _txtRule.Clear();
        PushRules();
    }

    private List<string> SelectedHosts() => _lvHosts.SelectedItems.Cast<ListViewItem>().Select(i => i.Text).ToList();

    private void RuleFromSelection(bool allow, bool subdomains)
    {
        var hosts = SelectedHosts();
        if (hosts.Count == 0) return;
        foreach (var h in hosts)
            SetRule(subdomains ? "*." + BaseDomain(h) : h, allow);
        PushRules();
    }

    private void RemoveRulesForSelection()
    {
        var hosts = SelectedHosts();
        int removed = _settings.Rules.RemoveAll(r => hosts.Any(h => RuleEngine.Matches(r.Pattern, h)));
        if (removed > 0)
        {
            AppendLog(L.S($"{removed} kural kaldırıldı.", $"{removed} rule(s) removed."));
            PushRules();
        }
        else if (hosts.Count > 0)
        {
            MessageBox.Show(this,
                L.S("Seçili adlara uyan kendi kuralınız yok. Karar bir hazır profilden geliyorsa \"Kurallar ve profiller\" sekmesinden profili kapatın.",
                    "None of your own rules match the selected names. If the decision comes from a preset, turn the preset off on the \"Rules and presets\" tab."),
                "OfflineAP", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    /// <summary>scontent-ist1-1.cdninstagram.com → cdninstagram.com; x.y.com.tr → y.com.tr</summary>
    private static string BaseDomain(string host)
    {
        var labels = host.TrimEnd('.').Split('.');
        if (labels.Length <= 2) return host;
        string tld = labels[^1], second = labels[^2];
        bool twoPartSuffix = tld.Length == 2 && second is "com" or "net" or "org" or "gov" or "edu" or "co" or "ac" or "gen" or "bel" or "k12" or "web" or "biz" or "info" or "av" or "dr" or "pol" or "tsk";
        int take = twoPartSuffix ? 3 : 2;
        return string.Join('.', labels[^take..]);
    }

    // ---------------- Görünüm yenileme ----------------

    /// <summary>
    /// Dil değişiminden sonra çağrılır: profil adları/notu, kural listesi, bağlantı kaydı satırları ve
    /// istek satırları geçerli dilde yeniden yazılır. Gate.cs'nin ürettiği metinler (bağlantı sonucu,
    /// DNS'siz kaynak metni) üretildikleri dilde kalır.
    /// </summary>
    private void RelocalizeGateViews()
    {
        RelocalizePresets();
        RefreshRulesList();

        // Bağlantı kaydı: kayıtlardan yeniden kur (en yeni üstte, en çok MaxConnRows satır)
        _lvConns.BeginUpdate();
        _lvConns.Items.Clear();
        int start = Math.Max(0, _allRecords.Count - MaxConnRows);
        for (int i = _allRecords.Count - 1; i >= start; i--)
            _lvConns.Items.Add(MakeConnItem(_allRecords[i]));
        _lvConns.EndUpdate();

        // İstek satırları: RefreshGateViews her yenilemede bütün alt öğeleri (durum, kaynak) SetSub ile yeniden
        // yazar; satırlar yerinde güncellenir, seçim korunur.
        RefreshGateViews();
    }

    private void RefreshGateViews()
    {
        if (_gate == null) return;

        var hosts = _gate.GetHosts();
        bool pendingOnly = _chkPendingOnly.Checked;
        int pending = 0;
        _lvHosts.BeginUpdate();
        foreach (var h in hosts)
        {
            if (h.Verdict == Verdict.Pending && !h.Direct) pending++;
            bool visible = !pendingOnly || h.Verdict == Verdict.Pending || h.Direct;
            _hostItems.TryGetValue(h.Host, out var item);
            if (!visible)
            {
                if (item != null) { _lvHosts.Items.Remove(item); _hostItems.Remove(h.Host); }
                continue;
            }
            if (item == null)
            {
                item = new ListViewItem(h.Host);
                for (int i = 1; i < _lvHosts.Columns.Count; i++) item.SubItems.Add("");
                _hostItems[h.Host] = item;
                _lvHosts.Items.Insert(0, item);
            }
            SetSub(item, 1, h.Direct ? L.S("Doğrudan IP", "Direct IP") : h.Verdict switch
            {
                Verdict.Allow => L.S("İzinli", "Allowed"),
                Verdict.Deny => L.S("Engelli", "Blocked"),
                _ => L.S("Bekliyor", "Pending"),
            });
            SetSub(item, 2, h.Source ?? "—");
            SetSub(item, 3, h.Clients);
            SetSub(item, 4, h.Ports);
            SetSub(item, 5, h.Queries.ToString());
            SetSub(item, 6, h.Connections.ToString());
            SetSub(item, 7, FormatBytes(h.BytesUp));
            SetSub(item, 8, FormatBytes(h.BytesDown));
            SetSub(item, 9, h.LastSeen.ToString("HH:mm:ss"));
            var color = h.Direct ? Color.Gainsboro : h.Verdict switch { Verdict.Allow => Color.Honeydew, Verdict.Deny => Color.MistyRose, _ => Color.LightYellow };
            if (item.BackColor != color) item.BackColor = color;
        }
        _lvHosts.EndUpdate();

        var records = _gate.DrainRecords();
        if (records.Count > 0)
        {
            _allRecords.AddRange(records);
            _lvConns.BeginUpdate();
            foreach (var r in records)
                _lvConns.Items.Insert(0, MakeConnItem(r));
            while (_lvConns.Items.Count > MaxConnRows) _lvConns.Items.RemoveAt(_lvConns.Items.Count - 1);
            _lvConns.EndUpdate();
        }

        if (!_busy)
            _status.Text = pending > 0 ? L.S($"Onay bekleyen alan adı: {pending}", $"Domains awaiting approval: {pending}") : "";
    }

    private static ListViewItem MakeConnItem(ConnRecord r)
    {
        var item = new ListViewItem(r.Time.ToString("dd.MM.yyyy HH:mm:ss"));
        item.SubItems.Add(r.Client);
        item.SubItems.Add(r.Host);
        item.SubItems.Add(r.Port.ToString());
        item.SubItems.Add(r.Result);
        item.SubItems.Add(FormatBytes(r.BytesUp));
        item.SubItems.Add(FormatBytes(r.BytesDown));
        item.SubItems.Add(L.S($"{r.Duration.TotalSeconds:0.0} sn", $"{r.Duration.TotalSeconds:0.0} s"));
        if (!r.Relayed) item.ForeColor = Color.Firebrick; // Result yalnız görüntü metni; durum Relayed alanından
        return item;
    }

    private static void SetSub(ListViewItem item, int index, string text)
    {
        if (item.SubItems[index].Text != text) item.SubItems[index].Text = text;
    }

    private static string FormatBytes(long b) =>
        b < 1024 ? $"{b} B" : b < 1024 * 1024 ? $"{b / 1024.0:0.0} KB" : $"{b / 1048576.0:0.0} MB";

    private void ExportCsv()
    {
        if (_allRecords.Count == 0)
        {
            MessageBox.Show(this, L.S("Kayıt yok.", "No records."), "OfflineAP", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        using var dlg = new SaveFileDialog { Filter = "CSV (*.csv)|*.csv", FileName = $"OfflineAP_baglantilar_{DateTime.Now:yyyyMMdd_HHmmss}.csv" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        static string Q(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";
        var sb = new StringBuilder();
        sb.AppendLine(L.S("Zaman;Cihaz;Alan adı;Port;Sonuç;Gönderilen (bayt);Alınan (bayt);Süre (sn)",
                          "Time;Device;Domain;Port;Result;Sent (bytes);Received (bytes);Duration (s)"));
        foreach (var r in _allRecords)
            sb.AppendLine(string.Join(";", Q(r.Time.ToString("dd.MM.yyyy HH:mm:ss")), Q(r.Client), Q(r.Host), r.Port,
                Q(r.Result), r.BytesUp, r.BytesDown, r.Duration.TotalSeconds.ToString("0.0")));
        File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(true));
        AppendLog(L.S($"Bağlantı kaydı dışa aktarıldı: {dlg.FileName} ({_allRecords.Count} satır)",
                      $"Connection log exported: {dlg.FileName} ({_allRecords.Count} rows)"));
    }
}
