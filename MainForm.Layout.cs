using System.Net.NetworkInformation;

namespace OfflineAP;

/// <summary>Cihaz listesindeki durum (görünen metin dile göre <see cref="MainForm.StateText"/> ile üretilir).</summary>
public enum ClientState { None, Connected, Left, Leased, Silent, Cut }

/// <summary>Kart düzeni (B, 06.12.2026): üst şerit, Ağ ve Erişim kartları, cihaz listesi ve alt sekmeler.</summary>
public sealed partial class MainForm
{
    /// <summary>Önizleme modu: örnek verili arayüzü bu PNG'ye çizer ve çıkar.</summary>
    public static string? PreviewPath { get; set; }

    /// <summary>Önizlemede açıldıktan sonra dili değiştir (menü yolunun denemesi).</summary>
    public static bool PreviewSwitchLanguage { get; set; }

    /// <summary>Bu kadar saniye cihazdan paket gelmezse "Sessiz" gösterilir (Windows ayrılmayı bildirmiyor).</summary>
    private const double SilentAfter = 30;

    private const int ColMac = 0, ColName = 1, ColIp = 2, ColState = 3, ColQuality = 4, ColRtt = 5, ColLoss = 6,
                      ColDown = 7, ColUp = 8, ColSeen = 9, ColTotal = 10, ColSince = 11;

    internal static string StateText(ClientState s) => s switch
    {
        ClientState.Connected => L.S("Bağlı", "Connected"),
        ClientState.Left => L.S("Ayrıldı", "Left"),
        ClientState.Leased => L.S("IP verildi", "IP leased"),
        ClientState.Silent => L.S("Sessiz", "Silent"),
        ClientState.Cut => L.S("Kesik", "Dropped"),
        _ => "",
    };

    private void BuildLayout()
    {
        BackColor = Theme.Page;
        Font = Theme.Body;

        // ---------- Üst şerit ----------
        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Top, Height = 64, BackColor = Theme.Card, ColumnCount = 5, RowCount = 1,
            Padding = new Padding(14, 0, 14, 0),
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 44));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var logo = new PictureBox { Size = new Size(32, 32), SizeMode = PictureBoxSizeMode.Zoom, Anchor = AnchorStyles.Left };
        try { if (Environment.ProcessPath is { } exe) logo.Image = Icon.ExtractAssociatedIcon(exe)?.ToBitmap(); } catch { }
        var titles = new Panel { Size = new Size(250, 44), Anchor = AnchorStyles.Left };
        titles.Controls.Add(new Label { Text = "OfflineAP", Font = Theme.Big, AutoSize = true, Location = new Point(0, 0), ForeColor = Theme.Text });
        string build = BuildStamp.Split('/').Last().Trim();
        titles.Controls.Add(L.Text(new Label { Font = Theme.Small, AutoSize = true, Location = new Point(1, 25), ForeColor = Theme.Muted },
            $"İnternetsiz Wi-Fi erişim noktası · sürüm {build}", $"Offline Wi-Fi access point · build {build}"));
        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Right, Margin = new Padding(0) };
        _btnStart.FlatAppearance.BorderSize = 0;
        _btnStop.FlatAppearance.BorderColor = Theme.Border;
        buttons.Controls.AddRange(new Control[] { _btnStart, _btnStop });
        _btnStart.EnabledChanged += (_, _) => { _btnStart.BackColor = _btnStart.Enabled ? Theme.Accent : Theme.GrayBg; _btnStart.ForeColor = _btnStart.Enabled ? Color.White : Theme.Muted; };
        _btnStop.EnabledChanged += (_, _) => _btnStop.ForeColor = _btnStop.Enabled ? Theme.Text : Theme.Muted;
        header.Controls.Add(logo, 0, 0);
        header.Controls.Add(titles, 1, 0);
        header.Controls.Add(_lblState, 2, 0);
        header.Controls.Add(_lblInfo, 3, 0);
        header.Controls.Add(buttons, 4, 0);
        header.Paint += (_, e) => { using var p = new Pen(Theme.Border); e.Graphics.DrawLine(p, 0, header.Height - 1, header.Width, header.Height - 1); };
        _lblState.Set(L.S("○ Kapalı", "○ Off"), Theme.GrayBg, Theme.GrayFg);

        // ---------- Ağ kartı ----------
        var net = new Card("") { Dock = DockStyle.Fill };
        L.Bind(() => net.Title = L.S("Ağ", "Network"));
        var nt = Grid(2);
        _txtSsid.Width = _txtKey.Width = 220;
        _txtIp.Width = 140;
        _cbBackend.Width = 220;
        foreach (var t in new Control[] { _txtSsid, _txtKey, _txtIp, _cbBackend }) { t.Font = Theme.Body; t.Margin = new Padding(0, 3, 6, 3); }
        _chkShowKey.Font = Theme.Body;
        AddRow(nt, "Ağ adı", "Network name", _txtSsid);
        AddRow(nt, "Şifre", "Password", Flow(_txtKey, _chkShowKey));
        AddRow(nt, "PC IP", "PC IP", _txtIp);
        AddRow(nt, "Yayın yöntemi", "Broadcast method", _cbBackend);
        AddRow(nt, "Bant", "Band", Flow(_chk24, _chk5));
        net.Controls.Add(nt);

        // ---------- Erişim kartı ----------
        var acc = new Card("") { Dock = DockStyle.Fill };
        L.Bind(() => acc.Title = L.S("Erişim", "Access"));
        var at = Grid(2);
        _rbOffline.Font = _rbControlled.Font = Theme.Body;
        AddRow(at, "Mod", "Mode", Flow(_rbOffline, _rbControlled));
        var toggles = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Dock = DockStyle.Top, Margin = new Padding(0, 4, 0, 0) };
        toggles.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        toggles.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        foreach (var t in new ToggleSwitch[] { _chkInbound, _chkMdns, _chkFake, _chkPing, _chkStopOnExit })
        {
            t.Width = 250;
            t.Anchor = AnchorStyles.Left;
            toggles.Controls.Add(t);
        }
        at.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        at.Controls.Add(toggles, 0, at.RowCount);
        at.SetColumnSpan(toggles, 2);
        at.RowCount++;
        acc.Controls.Add(at);

        // ---------- Kontrollü çıkış ayrıntıları (yalnız o modda) ----------
        _cardControlled = new Card("") { Dock = DockStyle.Top, Height = 48, Margin = new Padding(6) };
        _chkAutoDeny.Font = _numHold.Font = _txtPorts.Font = Theme.Body;
        var cf = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
        cf.Controls.AddRange(new Control[]
        {
            Caption("Kontrollü çıkış:", "Controlled access:"), _chkAutoDeny,
            Caption("Onay bekleme (sn)", "Approval wait (s)"), _numHold,
            Caption("Aktarılan portlar", "Relayed ports"), _txtPorts,
        });
        _cardControlled.Controls.Add(cf);

        // ---------- Cihazlar + sekmeler ----------
        BuildClientColumns();
        var tabs = new TabControl { Dock = DockStyle.Fill, Font = Theme.Body, Padding = new Point(14, 5) };
        _tabClients = new TabPage("") { BackColor = Theme.Card };
        _tabClients.Controls.Add(_lvClients);
        _tabClients.Controls.Add(L.Text(new Label
        {
            Dock = DockStyle.Bottom, Height = 24, ForeColor = Theme.Muted, Font = Theme.Small, TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(4, 0, 0, 0), BackColor = Theme.Card,
        }, "* Deneysel: \"↑ Yükleme\" hızı ve \"Sessiz\" durumu henüz güvenilir değil (cihazlardan gelen trafik tam sayılmıyor).",
           "* Experimental: \"↑ Upload\" speed and the \"Silent\" status are not reliable yet (traffic from devices is not fully counted)."));
        tabs.TabPages.Add(_tabClients);
        tabs.TabPages.Add(BuildRequestsTab());
        tabs.TabPages.Add(BuildRulesTab());
        tabs.TabPages.Add(BuildConnectionsTab());
        var tabLog = L.Tab(new TabPage(), "Günlük", "Log");
        tabLog.Controls.Add(_txtLog);
        tabs.TabPages.Add(tabLog);
        var bottom = new Card("") { Dock = DockStyle.Fill, Padding = new Padding(8) };
        bottom.Controls.Add(tabs);

        // ---------- Gövde ----------
        var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3, Padding = new Padding(8, 6, 8, 4), BackColor = Theme.Page };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 46));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 54));
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, 226));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        body.Controls.Add(net, 0, 0);
        body.Controls.Add(acc, 1, 0);
        body.Controls.Add(_cardControlled, 0, 1);
        body.SetColumnSpan(_cardControlled, 2);
        body.Controls.Add(bottom, 0, 2);
        body.SetColumnSpan(bottom, 2);

        var statusStrip = new StatusStrip { BackColor = Theme.Page };
        statusStrip.Items.Add(_status);

        Controls.Add(body);
        Controls.Add(_lblInternet);
        Controls.Add(header);
        Controls.Add(statusStrip);
        BuildLanguageMenu(); // en üstte (son eklenen üst yerleşimli denetim)
    }

    private static TableLayoutPanel Grid(int cols)
    {
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = cols, AutoSize = false };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 124));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        return t;
    }

    private static void AddRow(TableLayoutPanel t, string tr, string en, Control c)
    {
        int r = t.RowCount;
        t.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        t.Controls.Add(Caption(tr, en), 0, r);
        c.Anchor = AnchorStyles.Left;
        t.Controls.Add(c, 1, r);
        t.RowCount = r + 1;
    }

    private static Label Caption(string tr, string en) => L.Text(new Label
    {
        AutoSize = true, ForeColor = Theme.Muted, Font = Theme.Body, Anchor = AnchorStyles.Left,
        Margin = new Padding(0, 7, 8, 0),
    }, tr, en);

    private static FlowLayoutPanel Flow(params Control[] cs)
    {
        var f = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        foreach (var c in cs) { c.Margin = new Padding(0, 3, 10, 3); f.Controls.Add(c); }
        return f;
    }

    private void UpdateControlledVisibility()
    {
        if (_cardControlled != null) _cardControlled.Visible = _rbControlled.Checked;
    }

    // ---------------- Cihaz listesi ----------------

    private void BuildClientColumns()
    {
        void Col(string tr, string en, int w, HorizontalAlignment a = HorizontalAlignment.Left) =>
            L.Column(_lvClients.Columns.Add("", w, a), tr, en);
        Col("MAC", "MAC", 126);
        Col("Cihaz", "Device", 64);
        Col("IP", "IP", 112);
        Col("Durum *", "Status *", 86);
        Col("Bağlantı kalitesi", "Link quality", 160);
        Col("Gecikme", "Latency", 60, HorizontalAlignment.Right);
        Col("Kayıp", "Loss", 46, HorizontalAlignment.Right);
        Col("↓ İndirme", "↓ Download", 88, HorizontalAlignment.Right);
        Col("↑ Yükleme *", "↑ Upload *", 84, HorizontalAlignment.Right);
        Col("Son paket", "Last packet", 82, HorizontalAlignment.Right);
        Col("Toplam ↓ / ↑", "Total ↓ / ↑", 98, HorizontalAlignment.Right);
        Col("Bağlandı", "Connected", 74);
        _lvClients.SmallImageList = new ImageList { ImageSize = new Size(1, 28) }; // satır yüksekliği
        Theme.DoubleBuffer(_lvClients);
        _lvClients.DrawColumnHeader += (_, e) => e.DrawDefault = true;
        _lvClients.DrawItem += (_, _) => { };
        _lvClients.DrawSubItem += DrawClientCell;
    }

    private void DrawClientCell(object? sender, DrawListViewSubItemEventArgs e)
    {
        if (e.Item == null || e.SubItem == null) return;
        var g = e.Graphics;
        var r = e.Bounds;
        bool sel = e.Item.Selected;
        using (var bg = new SolidBrush(sel ? Color.FromArgb(229, 239, 250) : Theme.Card)) g.FillRectangle(bg, r);
        using (var line = new Pen(Color.FromArgb(238, 238, 241))) g.DrawLine(line, r.Left, r.Bottom - 1, r.Right, r.Bottom - 1);

        var fg = e.Item.ForeColor == Color.Gray ? Theme.Muted : Theme.Text;
        if (e.ColumnIndex == ColQuality && e.SubItem.Tag is int score)
        {
            var bar = new Rectangle(r.X + 6, r.Y + r.Height / 2 - 4, 56, 8);
            using (var back = new SolidBrush(Color.FromArgb(232, 232, 236))) g.FillRectangle(back, bar);
            Color c = score >= 60 ? Color.FromArgb(46, 160, 90) : score >= 35 ? Color.FromArgb(214, 150, 30) : Color.FromArgb(206, 60, 60);
            using (var fill = new SolidBrush(c)) g.FillRectangle(fill, new Rectangle(bar.X, bar.Y, Math.Max(2, bar.Width * score / 100), bar.Height));
            TextRenderer.DrawText(g, e.SubItem.Text, Theme.Body, new Rectangle(bar.Right + 6, r.Y, r.Width - bar.Width - 14, r.Height), fg,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
            return;
        }
        if (e.ColumnIndex == ColState)
        {
            var (pb, pf) = e.SubItem.Tag switch
            {
                ClientState.Connected => (Theme.GreenBg, Theme.GreenFg),
                ClientState.Silent => (Theme.AmberBg, Theme.AmberFg),
                ClientState.Cut => (Theme.RedBg, Theme.RedFg),
                _ => (Theme.GrayBg, Theme.GrayFg),
            };
            var sz = TextRenderer.MeasureText(e.SubItem.Text, Theme.Small);
            var pr = new Rectangle(r.X + 4, r.Y + (r.Height - 20) / 2, sz.Width + 12, 20);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var b = new SolidBrush(pb)) using (var path = Theme.Round(pr, 9)) g.FillPath(b, path);
            TextRenderer.DrawText(g, e.SubItem.Text, Theme.Small, pr, pf, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }
        var align = _lvClients.Columns[e.ColumnIndex].TextAlign == HorizontalAlignment.Right ? TextFormatFlags.Right : TextFormatFlags.Left;
        var font = e.ColumnIndex is ColDown or ColUp ? new Font("Segoe UI Semibold", 9.75f) : Theme.Body;
        TextRenderer.DrawText(g, e.SubItem.Text, font, new Rectangle(r.X + 6, r.Y, r.Width - 12, r.Height), fg,
            align | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        if (!ReferenceEquals(font, Theme.Body)) font.Dispose();
    }

    private void RefreshClients()
    {
        bool known = _lastStatus.ClientListKnown;
        var connected = _lastStatus.ClientMacs.ToHashSet();
        List<string> macs;
        lock (_leases) macs = connected.Union(_leases.Keys).OrderBy(m => m).ToList();

        _lvClients.BeginUpdate();
        foreach (var stale in _clientItems.Keys.Except(macs).ToList())
        {
            _lvClients.Items.Remove(_clientItems[stale]);
            _clientItems.Remove(stale);
        }
        foreach (var mac in macs)
        {
            if (!_clientItems.TryGetValue(mac, out var item))
            {
                item = new ListViewItem(mac) { Name = mac };
                for (int i = 1; i <= ColSince; i++) item.SubItems.Add("");
                _clientItems[mac] = item;
                _lvClients.Items.Add(item);
            }
            DhcpLease? lease;
            lock (_leases) _leases.TryGetValue(mac, out lease);
            Set(item, ColName, lease?.HostName ?? "");
            Set(item, ColIp, lease?.Ip ?? "—");
            var state = known ? (connected.Contains(mac) ? ClientState.Connected : ClientState.Left) : ClientState.Leased;
            item.Tag = state; // temel durum; istatistik "Sessiz/Kesik" diye inceltebilir
            Set(item, ColState, StateText(state), state);
            Set(item, ColSince, lease?.Time.ToString("HH:mm:ss") ?? "");
            var color = known && !connected.Contains(mac) ? Color.Gray : Theme.Text;
            if (item.ForeColor != color) item.ForeColor = color;
        }
        _lvClients.EndUpdate();
        UpdateClientStats();
    }

    private static void Set(ListViewItem item, int col, string text, object? tag = null)
    {
        var s = item.SubItems[col];
        if (s.Text != text) s.Text = text;
        if (!Equals(s.Tag, tag)) s.Tag = tag;
    }

    private static string Ago(double sec) =>
        sec < 1 ? L.S("şimdi", "now")
        : sec < 90 ? L.S($"{sec:0} sn", $"{sec:0} s")
        : L.S($"{sec / 60:0} dk", $"{sec / 60:0} min");

    /// <summary>Saniyede bir: hız, kalite, son paket sütunları ve sekme başlığındaki toplam.</summary>
    private void UpdateClientStats()
    {
        var st = _stats;
        st?.Tick();
        double totalDown = 0, totalUp = 0;
        int live = 0;
        foreach (var (mac, item) in _clientItems)
        {
            string ip = item.SubItems[ColIp].Text;
            var s = st != null && ip.Length > 1 ? st.Get(ip, create: false) : null;
            var baseState = item.Tag is ClientState bs ? bs : ClientState.None;
            // Windows Wi-Fi Direct'te ayrılmayı bildirmez: "Bağlı" yalnız yakın zamanda paket gelmişse gösterilir.
            DhcpLease? lease;
            lock (_leases) _leases.TryGetValue(mac, out lease);
            double sinceConnect = lease != null ? (DateTime.Now - lease.Time).TotalSeconds : 0;
            string pingOff = L.S("ping kapalı", "ping off"), measuring = L.S("ölçülüyor…", "measuring…");
            if (s == null)
            {
                Set(item, ColQuality, st == null ? "" : _chkPing.Checked ? measuring : pingOff);
                foreach (int c in new[] { ColRtt, ColLoss, ColDown, ColUp, ColTotal }) Set(item, c, "");
                Set(item, ColSeen, st != null ? "—" : "");
                var st0 = baseState == ClientState.Connected && st != null && sinceConnect > SilentAfter ? ClientState.Silent : baseState;
                Set(item, ColState, StateText(st0), st0);
                continue;
            }
            totalDown += s.DownRate; totalUp += s.UpRate;
            if (baseState == ClientState.Connected) live++;
            var q = ClientStats.Quality(s);
            if (q is { } qq) Set(item, ColQuality, $"{qq.Label} ({qq.Score})", qq.Score);
            else if (!_chkPing.Checked) Set(item, ColQuality, pingOff);
            else if (s.Samples >= 3 && !s.AnyReply) Set(item, ColQuality, L.S("ping yanıtı yok", "no ping reply"));
            else Set(item, ColQuality, measuring);
            Set(item, ColRtt, s.AvgRttMs is { } rtt && s.AnyReply ? $"{rtt:0} ms" : "—");
            Set(item, ColLoss, s.LossPct is { } loss && s.AnyReply ? L.S($"%{loss:0}", $"{loss:0}%") : "—");
            Set(item, ColDown, ClientStats.Rate(s.DownRate));
            Set(item, ColUp, ClientStats.Rate(s.UpRate));
            Set(item, ColSeen, s.SecondsSinceSeen is { } sec ? Ago(sec) : "—");
            Set(item, ColTotal, $"{ClientStats.Size(s.DownTotal)} / {ClientStats.Size(s.UpTotal)}");
            // Durum inceltmesi: bağlı görünüp yanıt vermeyen cihaz.
            var state = baseState;
            if (baseState == ClientState.Connected)
            {
                double age = s.SecondsSinceSeen ?? sinceConnect;
                if (_chkPing.Checked && s.RecentDrop) state = ClientState.Cut;
                else if (age > SilentAfter) state = ClientState.Silent;
            }
            Set(item, ColState, StateText(state), state);
            if (state is ClientState.Silent or ClientState.Cut) live--;
        }
        if (_tabClients != null)
        {
            int n = _clientItems.Count;
            string t = (st != null ? L.S($"Cihazlar ({Math.Max(0, live)} etkin / {n})", $"Devices ({Math.Max(0, live)} active / {n})")
                                   : L.S($"Cihazlar ({n})", $"Devices ({n})"))
                     + (st != null ? $"   ↓ {ClientStats.Rate(totalDown)}   ↑ {ClientStats.Rate(totalUp)}" : "");
            if (_tabClients.Text != t) _tabClients.Text = t;
        }
        SpeedCrossCheck();
    }

    private void ApplyPing()
    {
        var st = _stats;
        if (st == null) return;
        if (_chkPing.Checked && !st.PingEnabled)
        {
            st.StartPing(() =>
            {
                lock (_leases)
                    return _leases.Values.Where(l => l.Ip.Length > 0 && _lastStatus.ClientMacs.Contains(l.Mac)).Select(l => l.Ip).ToList();
            });
            AppendLog(L.S("Gecikme ölçümü açık: bağlı cihazlara saniyede bir ping gönderiliyor.",
                          "Latency check on: pinging connected devices once per second."));
        }
        else if (!_chkPing.Checked && st.PingEnabled)
        {
            st.StopPing();
            AppendLog(L.S("Gecikme ölçümü kapatıldı.", "Latency check off."));
        }
    }

    // ---------------- Hız sayacı çapraz kontrolü ----------------
    // Ham soketin saydığı bayt, adaptörün kendi sayaçlarıyla dakikada bir karşılaştırılır (≥1 MB trafik varsa
    // günlüğe yazılır). Soket giden paketleri görmüyorsa ya da kaçırıyorsa burada açıkça görünür.
    private DateTime _speedCheckAt;
    private long _scSockDown, _scSockUp, _scNicSent, _scNicRecv;

    private void ResetSpeedCheck()
    {
        _speedCheckAt = DateTime.UtcNow;
        _scSockDown = _scSockUp = 0;
        (_scNicSent, _scNicRecv) = NicBytes();
    }

    private (long Sent, long Recv) NicBytes()
    {
        try
        {
            if (_adapterAlias == null || !int.TryParse(_adapterAlias, out int idx)) return (0, 0);
            var nic = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => HostedNetwork.IndexOf(n) == idx);
            if (nic == null) return (0, 0);
            var s = nic.GetIPStatistics();
            return (s.BytesSent, s.BytesReceived);
        }
        catch { return (0, 0); }
    }

    private void SpeedCrossCheck()
    {
        var st = _stats;
        if (st == null || (DateTime.UtcNow - _speedCheckAt).TotalSeconds < 60) return;
        long sd = Interlocked.Read(ref st.SeenDown), su = Interlocked.Read(ref st.SeenUp);
        var (ns, nr) = NicBytes();
        long dSock = sd - _scSockDown, uSock = su - _scSockUp, dNic = ns - _scNicSent, uNic = nr - _scNicRecv;
        if (_scNicSent > 0 && (dNic > 1_000_000 || uNic > 1_000_000))
        {
            string Pct(long a, long b) => b > 0 ? L.S($"%{100.0 * a / b:0}", $"{100.0 * a / b:0}%") : "—";
            string sD = ClientStats.Size(dSock), nD = ClientStats.Size(dNic), sU = ClientStats.Size(uSock), nU = ClientStats.Size(uNic);
            AppendLog(L.S(
                $"Hız sayacı denetimi (60 sn): cihazlara giden soket {sD} / adaptör {nD} ({Pct(dSock, dNic)}), cihazlardan gelen soket {sU} / adaptör {nU} ({Pct(uSock, uNic)}).",
                $"Speed counter check (60 s): to devices socket {sD} / adapter {nD} ({Pct(dSock, dNic)}), from devices socket {sU} / adapter {nU} ({Pct(uSock, uNic)})."));
        }
        _speedCheckAt = DateTime.UtcNow;
        _scSockDown = sd; _scSockUp = su; _scNicSent = ns; _scNicRecv = nr;
    }

    // ---------------- Önizleme ----------------

    private void RunPreview()
    {
        _lblState.Set(L.S("● Yayında", "● Broadcasting"), Theme.GreenBg, Theme.GreenFg);
        _lblInfo.Text = L.S("OfflineAP  ·  5 GHz  ·  kanal 36  ·  2 cihaz  ·  192.168.137.1", "OfflineAP  ·  5 GHz  ·  channel 36  ·  2 devices  ·  192.168.137.1");
        UpdateInternetLabel(Array.Empty<string>());
        _btnStart.Enabled = false; _btnStop.Enabled = true;
        var rows = new (string[] Cells, ClientState State, int Score)[]
        {
            (new[] { "02:5a:11:3c:7e:01", "", "192.168.137.12", "", L.S("ping kapalı", "ping off"), "—", "—", "38.4 Mb/" + L.S("sn", "s"), "1.2 Mb/" + L.S("sn", "s"), L.S("şimdi", "now"), "2.31 GB / 84.2 MB", "09:59:27" }, ClientState.Connected, -1),
            (new[] { "02:5a:11:3c:7e:02", "iPhone", "192.168.137.34", "", L.S("Çok iyi (94)", "Very good (94)"), "3 ms", L.S("%0", "0%"), "0", "0.4 kb/" + L.S("sn", "s"), Ago(2), "12.4 MB / 3.1 MB", "09:59:40" }, ClientState.Connected, 94),
            (new[] { "02:5a:11:3c:7e:03", "", "192.168.137.56", "", L.S("Zayıf (28)", "Poor (28)"), "41 ms", L.S("%15", "15%"), "0", "0", Ago(47), "1.2 MB / 0.4 MB", "10:21:05" }, ClientState.Silent, 28),
        };
        _lvClients.BeginUpdate();
        foreach (var (cells, state, score) in rows)
        {
            var it = new ListViewItem(cells[0]);
            for (int c = 1; c < cells.Length; c++) it.SubItems.Add(cells[c]);
            it.SubItems[ColState].Text = StateText(state);
            it.SubItems[ColState].Tag = state;
            if (score >= 0) it.SubItems[ColQuality].Tag = score;
            _lvClients.Items.Add(it);
        }
        _lvClients.EndUpdate();
        if (_tabClients != null) _tabClients.Text = L.S("Cihazlar (2 etkin / 3)", "Devices (2 active / 3)") + "   ↓ 38.4 Mb/" + L.S("sn", "s") + "   ↑ 1.2 Mb/" + L.S("sn", "s");
        AppendLog(L.S("Önizleme: örnek veriler.", "Preview: sample data."));
        if (PreviewSwitchLanguage) ChangeLanguage(L.IsEn ? Lang.Tr : Lang.En); // menüden dil değiştirmenin denemesi
        BeginInvoke(async () =>
        {
            await Task.Delay(400);
            try
            {
                using var bmp = new Bitmap(Width, Height);
                DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height));
                bmp.Save(PreviewPath!, System.Drawing.Imaging.ImageFormat.Png);
            }
            catch { }
            Close();
        });
    }
}
