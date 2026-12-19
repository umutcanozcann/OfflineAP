using System.Text.RegularExpressions;

namespace OfflineAP;

public sealed partial class MainForm : Form
{
    private readonly TextBox _txtSsid = new() { Width = 180 };
    private readonly TextBox _txtKey = new() { Width = 180, UseSystemPasswordChar = true };
    private readonly CheckBox _chkShowKey = L.Text(new CheckBox { AutoSize = true, Margin = new Padding(3, 6, 3, 0) }, "Göster", "Show");
    private readonly TextBox _txtIp = new() { Width = 110 };
    private readonly ComboBox _cbBackend = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 215 };
    private bool _backendItemsSync; // dil değişince öğeler yeniden yazılırken SelectedIndexChanged yan etkisi çalışmasın
    private readonly ToggleSwitch _chkInbound = L.Text(new ToggleSwitch(), "PC'ye tam erişim (güvenlik duvarı)", "Full access to this PC (firewall)");
    private readonly ToggleSwitch _chkStopOnExit = L.Text(new ToggleSwitch(), "Çıkışta yayını kapat", "Stop broadcast on exit");
    private readonly ToggleSwitch _chkMdns = L.Text(new ToggleSwitch(), "AirPlay / yansıtma (mDNS)", "AirPlay / mirroring (mDNS)");
    private readonly ToggleSwitch _chkFake = L.Text(new ToggleSwitch(), "\"İnternet var\" yanıtı", "\"Internet available\" reply");
    private readonly ToggleSwitch _chkPing = L.Text(new ToggleSwitch(), "Gecikme ölçümü (ping)", "Latency check (ping)");
    private ConnectivityProbe? _probe;
    private ClientStats? _stats;
    private readonly ToggleSwitch _chk24 = new() { Text = "2.4 GHz", Width = 112 };
    private readonly ToggleSwitch _chk5 = new() { Text = "5 GHz", Width = 90 };
    private readonly ToolTip _tip = new();
    private bool _bandSync;
    private bool _bandSupported; // kartta hem yalnız-2.4 hem yalnız-5 ayarı var
    private readonly Button _btnStart = L.Text(new Button
    {
        Size = new Size(104, 34), FlatStyle = FlatStyle.Flat, BackColor = Theme.Accent, ForeColor = Color.White,
        Font = new Font("Segoe UI Semibold", 10f), Margin = new Padding(6, 0, 0, 0),
    }, "Başlat", "Start");
    private readonly Button _btnStop = L.Text(new Button
    {
        Size = new Size(104, 34), FlatStyle = FlatStyle.Flat, BackColor = Color.White, Enabled = false,
        Font = new Font("Segoe UI", 10f), Margin = new Padding(6, 0, 0, 0),
    }, "Durdur", "Stop");

    private readonly RadioButton _rbOffline = L.Text(new RadioButton { AutoSize = true, Margin = new Padding(3, 6, 3, 0) }, "İnternetsiz", "Offline");
    private readonly RadioButton _rbControlled = L.Text(new RadioButton { AutoSize = true, Margin = new Padding(3, 6, 12, 0) }, "Kontrollü çıkış (onaylı)", "Controlled access (approval)");
    private readonly CheckBox _chkAutoDeny = L.Text(new CheckBox { AutoSize = true, Margin = new Padding(3, 6, 12, 0) },
        "Kural/profilde olmayanları bekletmeden engelle", "Block anything not in rules/profiles without waiting");
    private readonly NumericUpDown _numHold = new() { Minimum = 0, Maximum = 300, Width = 50 };
    private readonly TextBox _txtPorts = new() { Width = 190 };

    private readonly Pill _lblState = new() { Margin = new Padding(14, 0, 8, 0), Anchor = AnchorStyles.Left };
    private readonly Label _lblInfo = new() { AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, ForeColor = Theme.Muted, Font = Theme.Body };
    private readonly Label _lblInternet = new() { Dock = DockStyle.Top, Height = 30, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(14, 0, 8, 0), Font = Theme.Body };

    private readonly ListView _lvClients = new()
    {
        Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, GridLines = false, OwnerDraw = true,
        BorderStyle = BorderStyle.None, Font = Theme.Body,
    };
    private readonly Dictionary<string, ListViewItem> _clientItems = new();
    private TabPage? _tabClients;
    private Card? _cardControlled;
    private readonly TextBox _txtLog = new()
    {
        Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
        Font = new Font("Consolas", 9f), BackColor = SystemColors.Window, BorderStyle = BorderStyle.None,
    };
    private readonly ToolStripStatusLabel _status = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly System.Windows.Forms.Timer _pollTimer = new() { Interval = 3000 };
    private readonly System.Windows.Forms.Timer _uiTimer = new() { Interval = 1000 };

    private readonly AppSettings _settings = AppSettings.Load();
    private readonly Dictionary<string, DhcpLease> _leases = new();
    private DhcpServer? _dhcp;
    private DnsServer? _dns;
    private Gate? _gate;
    private DirectIpMonitor? _directMon;
    private string? _adapterAlias;
    private string? _activeIp; // yayındaki PC adresi; Wi-Fi Direct'te Windows belirler (192.168.137.1)
    private HostedStatus _lastStatus = new(false, "?", "", Array.Empty<string>());
    private bool _busy, _polling;

    public MainForm()
    {
        L.Bind(() => Text = L.S($"OfflineAP — sürüm {BuildStamp}", $"OfflineAP — version {BuildStamp}"));
        Width = 1180;
        Height = 820;
        MinimumSize = new Size(980, 640);
        StartPosition = FormStartPosition.CenterScreen;
        BuildLayout();

        // Seçim sıraya göredir (0 = Hosted Network, 1 = Wi-Fi Direct); dil değişince yalnız görünen metin yenilenir.
        L.Bind(() =>
        {
            _backendItemsSync = true;
            try
            {
                int sel = _cbBackend.SelectedIndex;
                _cbBackend.Items.Clear();
                _cbBackend.Items.AddRange(new object[] { "Hosted Network (netsh)", L.S("Wi-Fi Direct (deneysel)", "Wi-Fi Direct (experimental)") });
                if (sel >= 0) _cbBackend.SelectedIndex = sel;
            }
            finally { _backendItemsSync = false; }
        });
        _cbBackend.SelectedIndex = _settings.Backend == ApBackend.WiFiDirect ? 1 : 0;
        ApRadio.Backend = _settings.Backend;

        _txtSsid.Text = _settings.Ssid;
        _txtKey.Text = _settings.Key;
        _txtIp.Text = _settings.ServerIp;
        _chkInbound.Checked = _settings.AllowAllInbound;
        _chkStopOnExit.Checked = _settings.StopOnExit;
        _chkMdns.Checked = _settings.AllowMdns;
        _chkFake.Checked = _settings.FakeConnectivity;
        L.Tip(_tip, _chkFake,
            "Windows / iPhone / Android'in internet denetimlerine bu PC yerelde yanıt verir: cihaz \"İnternet yok\" demez\n"
            + "ve ağı bırakıp başka ağa geçmez. Dışarı hiçbir şey çıkmaz.\n"
            + "Wi-Fi Direct'te cihazın DNS'i elle 192.168.137.1 yapılmalı (Windows DHCP'si DNS bildirmiyor).\n"
            + "Dikkat: el konulan cihaz kendini çevrimiçi sanınca uygulamalar eşitleme dener (hepsi başarısız olur).",
            "This PC answers the internet checks of Windows / iPhone / Android locally: the device does not report \"No internet\"\n"
            + "and does not drop the network for another one. Nothing goes out.\n"
            + "With Wi-Fi Direct, set the device's DNS manually to 192.168.137.1 (Windows DHCP does not announce DNS).\n"
            + "Caution: once the seized device believes it is online, apps try to sync (all attempts fail).");
        _chk24.Checked = _settings.Band24 || !_settings.Band5;
        _chk5.Checked = _settings.Band5;
        L.Tip(_tip, _chkMdns,
            "İşaretliyken PC, AP ağında mDNS ile görünür (iPhone yansıtma listesinde uxplay çıkar).\n"
            + "Kapalıyken PC adını el konulan cihaza hiç duyurmaz. İnternet çıkışı açmaz.",
            "When on, this PC is visible on the AP network via mDNS (uxplay appears in the iPhone mirroring list).\n"
            + "When off, the PC name is never announced to the seized device. Does not open internet access.");
        const string bandTipTr = "Yayın bandı kartın sürücü ayarıyla (Wireless Mode) sınırlanır.\n"
                               + "Yayın açıkken değiştirilirse yayın yeniden başlatılır; kapanınca sürücü eski ayarına döner.";
        const string bandTipEn = "The broadcast band is limited through the adapter's driver setting (Wireless Mode).\n"
                               + "Changing it while broadcasting restarts the broadcast; on stop the driver returns to its previous setting.";
        L.Tip(_tip, _chk24, bandTipTr, bandTipEn);
        L.Tip(_tip, _chk5, bandTipTr, bandTipEn);
        try { if (Environment.ProcessPath is { } exePath) Icon = Icon.ExtractAssociatedIcon(exePath); } catch { }
        _rbOffline.Checked = _settings.Mode == GateMode.Offline;
        _rbControlled.Checked = _settings.Mode == GateMode.Controlled;
        _chkAutoDeny.Checked = _settings.AutoDenyUnknown;
        _numHold.Value = Math.Clamp(_settings.HoldSeconds, 0, 300);
        _txtPorts.Text = _settings.GatePorts;
        _chkPing.Checked = _settings.PingClients;
        L.Tip(_tip, _chkPing,
            "Açıkken bağlı her cihaza saniyede bir ping atılır: gecikme, kayıp ve kalite puanı gösterilir.\n"
            + "Cihaza yeni trafik gönderir; el konulan cihazda kapalı tutmak daha temizdir.\n"
            + "Windows'un güvenlik duvarı ping'e yanıt vermiyorsa \"yanıt yok\" görünür.\n"
            + "Not: Windows bu yayın yönteminde cihaz başına sinyal gücü vermez.",
            "When on, every connected device is pinged once a second: latency, loss and a quality score are shown.\n"
            + "This sends new traffic to the device; keeping it off is cleaner for a seized device.\n"
            + "If a Windows firewall does not answer ping, \"no reply\" is shown.\n"
            + "Note: Windows does not report per-device signal strength with this broadcast method.");
        L.Tip(_tip, _chkInbound, "Bağlanan cihazların bu PC'deki tüm servislere erişimine izin verir (güvenlik duvarı kuralı).",
            "Allows connected devices to reach every service on this PC (firewall rule).");
        L.Tip(_tip, _chkStopOnExit, "Program kapanınca yayın durdurulur ve sürücü ayarları geri yüklenir.",
            "When the program closes, the broadcast is stopped and driver settings are restored.");
        // Banner metni yalnız yoklamada/ayar değişince yazılıyor; dil değişince hemen yenilensin.
        L.Changed += () => UpdateInternetLabel(null);
        _chkPing.CheckedChanged += (_, _) => { SaveSettings(); ApplyPing(); };
        _rbControlled.CheckedChanged += (_, _) => UpdateControlledVisibility();

        _chkShowKey.CheckedChanged += (_, _) => _txtKey.UseSystemPasswordChar = !_chkShowKey.Checked;
        _cbBackend.SelectedIndexChanged += async (_, _) =>
        {
            if (_backendItemsSync) return;
            ApRadio.Backend = _cbBackend.SelectedIndex == 1 ? ApBackend.WiFiDirect : ApBackend.HostedNetwork;
            SaveSettings();
            AppendLog(L.S("Yayın yöntemi: ", "Broadcast method: ") + ApRadio.BackendName);
            await PollAsync();
        };
        _btnStart.Click += async (_, _) => await StartApAsync();
        _btnStop.Click += async (_, _) => await StopApAsync();
        _pollTimer.Tick += async (_, _) => await PollAsync();
        _uiTimer.Tick += (_, _) => { RefreshGateViews(); UpdateClientStats(); };
        _rbControlled.CheckedChanged += (_, _) => ApplyGateOptions();
        _chkAutoDeny.CheckedChanged += (_, _) => ApplyGateOptions();
        _numHold.ValueChanged += (_, _) => ApplyGateOptions();
        _txtPorts.Leave += (_, _) => ApplyGateOptions();
        _chk24.CheckedChanged += async (_, _) => await OnBandChangedAsync(_chk24);
        _chk5.CheckedChanged += async (_, _) => await OnBandChangedAsync(_chk5);
        _chkFake.CheckedChanged += (_, _) =>
        {
            SaveSettings();
            if (_gate != null) _gate.AnswerConnectivityChecks = _chkFake.Checked;
            if (_activeIp != null && _lastStatus.Started) ApplyProbe(_activeIp);
        };
        _chkMdns.CheckedChanged += async (_, _) =>
        {
            SaveSettings();
            if (!_lastStatus.Started || _busy) return;
            bool allow = _chkMdns.Checked;
            AppendLog(await TimedAsync(L.S("Duyuru engeli", "Announcement block"), () => HostedNetwork.BlockPcAnnouncements(allow)));
        };

        Load += async (_, _) =>
        {
            LoadRulesUi();
            UpdateControlledVisibility();
            ActiveControl = null;
            if (PreviewPath != null) { RunPreview(); return; }
            WiFiDirectAp.Log += msg => { try { BeginInvoke(() => AppendLog(msg)); } catch { } };
            WiFiDirectAp.ClientConnected += (mac, ip) =>
            {
                try { BeginInvoke(() => { lock (_leases) _leases[mac] = new DhcpLease(mac, ip, "", DateTime.Now); RefreshClients(); }); } catch { }
            };
            if (_txtKey.Text.Length == 0) AskForPassword(firstRun: true);
            await InitAsync();
            _pollTimer.Start();
            _uiTimer.Start();
            if (AutoStart && !_lastStatus.Started) await StartApAsync();
        };
        FormClosing += OnFormClosing;
    }

    private async Task InitAsync()
    {
        // Hangi dosyanın çalıştığı günlükten görülebilsin (eski sürümü açma karışıklığı yaşandı).
        string exe = Environment.ProcessPath ?? "?";
        var buildTime = File.Exists(exe) ? File.GetLastWriteTime(exe).ToString("dd.MM.yyyy HH:mm") : "?";
        AppendLog(L.S($"OfflineAP sürüm {BuildStamp} · çalışan dosya: {exe} · dosya tarihi: {buildTime}",
                      $"OfflineAP version {BuildStamp} · running file: {exe} · file date: {buildTime}"));

        bool hostedOk = await Task.Run(HostedNetwork.IsSupported);
        if (!hostedOk)
        {
            AppendLog(L.S("UYARI: Wi-Fi sürücüsü Hosted Network desteklemiyor (netsh wlan show drivers → No). "
                        + "Yayın yöntemini \"Wi-Fi Direct\" seçin.",
                          "WARNING: The Wi-Fi driver does not support Hosted Network (netsh wlan show drivers → No). "
                        + "Choose \"Wi-Fi Direct\" as the broadcast method."));
            if (ApRadio.Backend == ApBackend.HostedNetwork)
            {
                _cbBackend.SelectedIndex = 1; // olay, yöntemi Wi-Fi Direct'e alır ve ayarı kaydeder
            }
        }

        var band = await Task.Run(BandControl.Query);
        if (band == null)
        {
            _chk24.Enabled = _chk5.Enabled = false;
            // Sonra kaydedilen bağ, yapıcıdaki bant ipucunun üstüne yazar (dil değişiminde de).
            const string noBandTr = "Kartın sürücüsünde \"Wireless Mode\" ayarı yok; bandı Windows seçer.";
            const string noBandEn = "The adapter's driver has no \"Wireless Mode\" setting; Windows picks the band.";
            L.Tip(_tip, _chk24, noBandTr, noBandEn);
            L.Tip(_tip, _chk5, noBandTr, noBandEn);
            AppendLog(L.S("Bant denetimi: kartın sürücüsünde \"Wireless Mode\" ayarı yok; bandı Windows seçer.",
                          "Band control: the adapter's driver has no \"Wireless Mode\" setting; Windows picks the band."));
        }
        else
        {
            AppendLog(L.S($"Bant denetimi: {band.Description} · Wireless Mode = {band.DisplayOf(band.CurrentValue)}",
                          $"Band control: {band.Description} · Wireless Mode = {band.DisplayOf(band.CurrentValue)}")
                    + (band.GoOn5Value != null ? $" · WdiGOon5GHzBandSupported = {band.GoOn5Value}" : "")
                    + L.S($" · yalnız 2.4: {band.Only24?.Display ?? "yok"} · yalnız 5: {band.Only5?.Display ?? "yok"}",
                          $" · 2.4 only: {band.Only24?.Display ?? "none"} · 5 only: {band.Only5?.Display ?? "none"}"));
            if (band.Only5 == null || band.Only24 == null)
            {
                // Tek bantlı kart (ör. AR9271): seçim anlamsız
                _bandSync = true;
                _chk24.Checked = band.Only24 != null || band.Only5 == null;
                _chk5.Checked = band.Only5 != null && band.Only24 == null;
                _bandSync = false;
                _chk24.Enabled = _chk5.Enabled = false;
            }
            else _bandSupported = true;
        }

        await PollAsync();
        if (!_lastStatus.Started && _settings.BandRestore != null)
            AppendLog(L.S("Önceki oturumdan kalan bant ayarı: ", "Band setting left from the previous session: ") + await BandControl.RestoreAsync(_settings));
        if (_lastStatus.Started)
        {
            // Önceden başlatılmış AP varsa devral
            AppendLog(L.S("Çalışan bir erişim noktası bulundu, devralınıyor.", "A running access point was found; taking it over."));
            await StartApAsync(takeOver: true);
        }
    }

    private async Task StartApAsync(bool takeOver = false)
    {
        if (_busy) return;
        string ssid = _txtSsid.Text.Trim(), key = _txtKey.Text, ip = _txtIp.Text.Trim();
        if (!ValidateInputs(ssid, key, ip)) return;
        key = _txtKey.Text; // şifre doğrulama sırasında sorulmuş olabilir
        if (ParsePorts(_txtPorts.Text) is not { } ports) return;

        SaveSettings();
        SetBusy(true, L.S("Başlatılıyor…", "Starting…"));
        try
        {
            bool wfd = ApRadio.Backend == ApBackend.WiFiDirect;
            if (!takeOver)
            {
                // Bant sürücüye yayından önce yazılır: yazmak kartı yeniden başlatır.
                if (_bandSupported || _settings.BandRestore != null)
                    AppendLog(await BandControl.ApplyAsync(_chk24.Checked, _chk5.Checked, _settings));
                // Güvenlik duvarı kuralları yayın açılmadan kurulur: adaptör yeni açılırken komutlar ~40 sn bekletiliyor.
                bool mdns = _chkMdns.Checked;
                AppendLog(await TimedAsync(L.S("Duyuru engeli", "Announcement block"), () => HostedNetwork.BlockPcAnnouncements(mdns)));
                if (wfd)
                {
                    // İstemci IP'sini Windows'un DHCP'si (SharedAccess) verir; servis açılabilir olmalı.
                    AppendLog(await Task.Run(IcsControl.EnsureAvailable));
                    string scope = IcsControl.ScopeAddress();
                    bool allow = _chkInbound.Checked;
                    AppendLog(await TimedAsync(L.S("Güvenlik duvarı", "Firewall"), () => HostedNetwork.ConfigureFirewall(scope, allow)));
                }

                var (okStart, outStart) = await ApRadio.StartAsync(ssid, key);
                AppendLog(outStart);
                if (!okStart) { Fail(ApRadio.StartFailedMessage); return; }
            }

            var nic = await ApRadio.WaitForAdapterAsync(TimeSpan.FromSeconds(15));
            AppendLog(L.S("Adaptör adayları:", "Adapter candidates:") + Environment.NewLine
                    + HostedNetwork.DescribeCandidates(ApRadio.Backend == ApBackend.WiFiDirect
                        ? WiFiDirectAp.AdapterDescription : "Hosted Network Virtual Adapter"));
            if (nic == null) { Fail(ApRadio.AdapterNotFoundMessage); return; }
            // netsh'e arayüz numarası veriyoruz: ad Türkçe/yıldızlı olabiliyor ve adaptör yeniden oluşunca değişebiliyor.
            int idx = HostedNetwork.IndexOf(nic);
            string target = idx > 0 ? idx.ToString() : nic.Name;
            _adapterAlias = target;
            AppendLog(L.S($"Adaptör: {nic.Name} ({nic.Description}) · arayüz no: {idx} · adresler: {HostedNetwork.CurrentAddresses(idx)}",
                          $"Adapter: {nic.Name} ({nic.Description}) · interface no: {idx} · addresses: {HostedNetwork.CurrentAddresses(idx)}"));

            // Kart bant değişikliğiyle yeniden başladıysa adaptör yeni adla gelmiş olabilir: kural onu kapsamalı.
            string apName = nic.Name;
            if (!await Task.Run(() => HostedNetwork.AnnouncementRuleCovers(apName)))
            {
                bool mdnsNow = _chkMdns.Checked;
                AppendLog(L.S($"Duyuru engeli yayın adaptörünü ({apName}) kapsamıyor — yeniden kuruluyor.",
                              $"The announcement block does not cover the broadcast adapter ({apName}) — reapplying."));
                AppendLog(await TimedAsync(L.S("Duyuru engeli (yeniden)", "Announcement block (retry)"), () => HostedNetwork.BlockPcAnnouncements(mdnsNow)));
                if (!await Task.Run(() => HostedNetwork.AnnouncementRuleCovers(apName)))
                    AppendLog(L.S($"UYARI: Duyuru engeli {apName} adaptörüne kurulamadı; PC adı AP ağına duyurulabilir.",
                                  $"WARNING: The announcement block could not be applied to adapter {apName}; the PC name may be announced on the AP network."));
            }

            bool inbound = _chkInbound.Checked;
            if (wfd)
            {
                // Adres Windows'undur: SharedAccess adaptöre kapsam adresini verir ve DHCP'sini ona bağlar.
                // Adresi değiştirmek o DHCP'yi, dolayısıyla bağlantı kabulünü bozar (cihazlar düşer).
                ip = IcsControl.ScopeAddress();
                if (!await HostedNetwork.WaitForAddressAsync(idx, ip, TimeSpan.FromSeconds(20)))
                {
                    Fail(L.S($"Windows adaptöre {ip} adresini vermedi (mevcut: {HostedNetwork.CurrentAddresses(idx)}).\n\n"
                           + "SharedAccess (Internet Connection Sharing) servisi çalışmıyor olabilir; cihazlar IP alamaz.",
                             $"Windows did not assign {ip} to the adapter (current: {HostedNetwork.CurrentAddresses(idx)}).\n\n"
                           + "The SharedAccess (Internet Connection Sharing) service may not be running; devices cannot get an IP."));
                    return;
                }
                string adr = ip;
                AppendLog(await TimedAsync(L.S("Eski adres temizliği", "Old address cleanup"), () => HostedNetwork.RemoveOtherAddresses(idx, adr)));
                AppendLog(await TimedAsync(L.S("Adaptör ayarı", "Adapter setup"), () => HostedNetwork.ConfigureAdapter(target, adr, inbound, setAddress: false, firewall: takeOver)));
            }
            else
            {
                AppendLog(await Task.Run(() => HostedNetwork.ConfigureAdapter(target, ip, inbound)));

                if (!await HostedNetwork.WaitForAddressAsync(idx, ip, TimeSpan.FromSeconds(8)))
                {
                    AppendLog(L.S($"{ip} adresi oturmadı, adaptör yeniden çözülüp denenecek. Mevcut: {HostedNetwork.CurrentAddresses(idx)}",
                                  $"Address {ip} did not settle; resolving the adapter again and retrying. Current: {HostedNetwork.CurrentAddresses(idx)}"));
                    var again = await ApRadio.WaitForAdapterAsync(TimeSpan.FromSeconds(10));
                    if (again != null)
                    {
                        idx = HostedNetwork.IndexOf(again);
                        target = idx > 0 ? idx.ToString() : again.Name;
                        _adapterAlias = target;
                        AppendLog(L.S($"Adaptör (2. deneme): {again.Name} · arayüz no: {idx}",
                                      $"Adapter (2nd attempt): {again.Name} · interface no: {idx}"));
                    }
                    AppendLog(await Task.Run(() => HostedNetwork.ConfigureAdapter(target, ip, inbound)));
                    if (!await HostedNetwork.WaitForAddressAsync(idx, ip, TimeSpan.FromSeconds(8)))
                    {
                        // Son çare: Windows'un adaptöre verdiği adresi devral (çoğunlukla 192.168.137.1).
                        string? mevcut = HostedNetwork.FirstUsableAddress(idx);
                        if (mevcut == null)
                        {
                            Fail(L.S($"Adaptöre {ip} adresi verilemedi ve adaptörde kullanılabilir adres yok "
                                   + $"(mevcut: {HostedNetwork.CurrentAddresses(idx)}).\n\nGünlükteki netsh satırları nedeni yazar.",
                                     $"Could not assign {ip} to the adapter, and the adapter has no usable address "
                                   + $"(current: {HostedNetwork.CurrentAddresses(idx)}).\n\nThe netsh lines in the log show the reason."));
                            return;
                        }
                        AppendLog(L.S($"UYARI: {ip} verilemedi; adaptörün kendi adresi devralınıyor: {mevcut}. "
                                    + "DHCP, DNS ve kapı bu adres üzerinden çalışacak.",
                                      $"WARNING: Could not assign {ip}; taking over the adapter's own address: {mevcut}. "
                                    + "DHCP, DNS and the gate will use this address."));
                        ip = mevcut;
                        _txtIp.Text = ip;
                        AppendLog(await Task.Run(() => HostedNetwork.ConfigureAdapter(target, ip, inbound)));
                    }
                }
            }
            _activeIp = ip;
            AppendLog(L.S($"Adaptör adresi hazır: {HostedNetwork.CurrentAddresses(idx)}",
                          $"Adapter address ready: {HostedNetwork.CurrentAddresses(idx)}"));

            StopServices();

            if (wfd)
            {
                AppendLog(L.S($"DHCP: adresleri Windows (SharedAccess) {ip} ağından dağıtıyor; programın DHCP'si bu yöntemde çalışmaz.",
                              $"DHCP: Windows (SharedAccess) hands out addresses on the {ip} network; the app's own DHCP does not run with this method."));
                // Windows DHCP'si DNS sunucusu bildirmiyor: cihaz hiçbir ad sormaz, onay kapısı devreye giremez.
                if (_rbControlled.Checked)
                    AppendLog(L.S("UYARI: Kontrollü çıkış Wi-Fi Direct yönteminde çalışmaz (Windows DHCP'si cihaza DNS sunucusu "
                                + "bildirmiyor). Ağ internetsiz çalışacak; onay için Hosted Network destekli bir kart gerekir.",
                                  "WARNING: Controlled access does not work with Wi-Fi Direct (Windows DHCP does not announce a DNS server "
                                + "to the device). The network will run offline; approval needs an adapter that supports Hosted Network."));
            }
            else
            {
                _dhcp = new DhcpServer(ip, _settings.PoolStart, _settings.PoolEnd);
                _dhcp.Log += msg => BeginInvoke(() => AppendLog(msg));
                _dhcp.LeaseGranted += lease => BeginInvoke(() => { lock (_leases) _leases[lease.Mac] = lease; RefreshClients(); });
                try
                {
                    await _dhcp.StartAsync(TimeSpan.FromSeconds(10));
                }
                catch (Exception ex)
                {
                    string code = ex is System.Net.Sockets.SocketException se ? $" [{se.SocketErrorCode}]" : "";
                    AppendLog(L.S("DHCP başlatılamadı: ", "DHCP could not start: ") + ex.Message + code
                            + L.S(" (67 numaralı portu başka bir program kullanıyor olabilir)", " (another program may be using port 67)"));
                    MessageBox.Show(this, L.S("DHCP sunucusu başlatılamadı, cihazlar IP alamayacak.\n\n",
                                              "The DHCP server could not start; devices will not get an IP.\n\n") + ex.Message + code,
                        "OfflineAP", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }

            _gate = new Gate(target, ip, _rbControlled.Checked ? GateMode.Controlled : GateMode.Offline)
            {
                AutoDenyUnknown = _chkAutoDeny.Checked,
                HoldSeconds = (int)_numHold.Value,
                Ports = ports,
                ClientLabel = ClientLabel,
                AnswerConnectivityChecks = _chkFake.Checked,
            };
            _gate.SetRules(_settings.Rules, _settings.ActivePresets);
            _gate.Log += msg => BeginInvoke(() => AppendLog(msg));

            _dns = new DnsServer(ip, _gate.ResolveAsync);
            _dns.Log += msg => BeginInvoke(() => AppendLog(msg));
            try
            {
                _dns.Start();
            }
            catch (Exception ex)
            {
                AppendLog(L.S("DNS başlatılamadı: ", "DNS could not start: ") + ex.Message
                        + L.S(" — alan adı istekleri görülemeyecek.", " — domain name requests will not be visible."));
            }
            ApplyProbe(ip);
            if (_chkFake.Checked && wfd)
                AppendLog(L.S($"Not: Wi-Fi Direct'te cihazın DNS'i elle {ip} yapılmazsa 'internet var' yanıtı cihaza ulaşmaz.",
                              $"Note: with Wi-Fi Direct, the 'internet available' reply does not reach the device unless its DNS is set manually to {ip}."));

            _directMon = new DirectIpMonitor(ip, (client, dst, port, kind) => _gate?.RecordDirectAttempt(client, dst, port, kind));
            _directMon.Log += msg => BeginInvoke(() => AppendLog(msg));
            var stats = new ClientStats(ip);
            _stats = stats;
            _directMon.PacketSeen = stats.OnPacket;
            ResetSpeedCheck();
            ApplyPing();
            try
            {
                _directMon.Start();
            }
            catch (Exception ex)
            {
                AppendLog(L.S("Doğrudan IP izleyicisi açılamadı: ", "Direct IP monitor could not start: ") + ex.Message);
                _directMon.Dispose();
                _directMon = null;
            }

            AppendLog(L.S("Erişim noktası hazır. Mod: ", "Access point ready. Mode: ")
                    + (_gate.Mode == GateMode.Controlled ? L.S("KONTROLLÜ ÇIKIŞ", "CONTROLLED ACCESS") : L.S("İNTERNETSİZ", "OFFLINE")));
        }
        catch (Exception ex)
        {
            Fail(L.S("Hata: ", "Error: ") + ex.Message);
        }
        finally
        {
            SetBusy(false, "");
            await PollAsync();
        }
    }

    /// <summary>Kutuya göre bağlantı denetimi yanıtlayıcısını (PC :80) açar ya da kapatır.</summary>
    private void ApplyProbe(string ip)
    {
        if (!_chkFake.Checked) { _probe?.Dispose(); _probe = null; return; }
        if (_probe != null) return;
        var probe = new ConnectivityProbe(ip);
        probe.Log += msg => { try { BeginInvoke(() => AppendLog(msg)); } catch { } };
        try
        {
            probe.Start();
            _probe = probe;
        }
        catch (Exception ex)
        {
            AppendLog(L.S($"UYARI: Bağlantı denetimi yanıtlayıcısı açılamadı ({ip}:80): {ex.Message} — 80 numaralı portu başka bir program kullanıyor olabilir.",
                          $"WARNING: The connectivity check responder could not start ({ip}:80): {ex.Message} — another program may be using port 80."));
        }
    }

    private void StopServices()
    {
        _probe?.Dispose();
        _probe = null;
        _stats?.Dispose();
        _stats = null;
        _directMon?.Dispose();
        _directMon = null;
        _dns?.Dispose();
        _dns = null;
        _gate?.Dispose();
        _gate = null;
        _dhcp?.Dispose();
        _dhcp = null;
    }

    private async Task StopApAsync(bool restoreBand = true)
    {
        if (_busy) return;
        SetBusy(true, L.S("Durduruluyor…", "Stopping…"));
        try
        {
            StopServices();
            AppendLog(await Task.Run(CleanupAdapterAddresses));
            // Kurallar yayın kapanmadan silinir: adaptör inerken güvenlik duvarı komutları ~40 sn bekletiliyor.
            AppendLog(await Task.Run(HostedNetwork.RemoveFirewallRule));
            var (_, output) = await Task.Run(ApRadio.Stop);
            AppendLog(output);
            if (restoreBand) AppendLog(await BandControl.RestoreAsync(_settings));
            lock (_leases) _leases.Clear();
            _hostItems.Clear();
            _lvHosts.Items.Clear();
        }
        finally
        {
            SetBusy(false, "");
            await PollAsync();
        }
    }

    /// <summary>
    /// Kapının sanal IP'lerini adaptörden temizler; adaptör inmeden (yayın durmadan) önce çağrılır.
    /// Wi-Fi Direct'te adres Windows'undur: sıfırlanmaz, yalnız fazlalıklar silinir.
    /// </summary>
    /// <summary>Adımı arka planda çalıştırır; 2 sn'yi aşarsa süresini sonuca ekler (yavaş açılış teşhisi).</summary>
    private static async Task<string> TimedAsync(string name, Func<string> step)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        string result = await Task.Run(step);
        return sw.Elapsed.TotalSeconds < 2 ? result
            : (result + Environment.NewLine + L.S($"({name} {sw.Elapsed.TotalSeconds:0.0} sn sürdü)", $"({name} took {sw.Elapsed.TotalSeconds:0.0} s)")).Trim();
    }

    private string CleanupAdapterAddresses()
    {
        if (_adapterAlias == null) return "";
        string ip = _activeIp ?? _txtIp.Text.Trim();
        if (ApRadio.Backend != ApBackend.WiFiDirect) return HostedNetwork.ResetAdapterAddresses(_adapterAlias, ip);
        return int.TryParse(_adapterAlias, out int idx) ? HostedNetwork.RemoveOtherAddresses(idx, ip) : "";
    }

    /// <summary>Bant kutusu değişti: en az biri açık kalır; yayın açıksa yeni bantla yeniden başlatılır.</summary>
    private async Task OnBandChangedAsync(CheckBox sender)
    {
        if (_bandSync) return;
        if (!_chk24.Checked && !_chk5.Checked)
        {
            _bandSync = true;
            sender.Checked = true;
            _bandSync = false;
            _status.Text = L.S("En az bir bant açık olmalı.", "At least one band must stay on.");
            return;
        }
        SaveSettings();
        string secim = _chk24.Checked && _chk5.Checked ? L.S("2.4 + 5 GHz (sürücü ayarı)", "2.4 + 5 GHz (driver setting)")
                     : _chk5.Checked ? L.S("yalnız 5 GHz", "5 GHz only") : L.S("yalnız 2.4 GHz", "2.4 GHz only");
        if (_lastStatus.Started && !_busy)
        {
            AppendLog(L.S($"Bant seçimi: {secim} — yayın yeniden başlatılıyor (bağlı cihazlar kısa süre kopar).",
                          $"Band selection: {secim} — restarting the broadcast (connected devices drop briefly)."));
            await StopApAsync(restoreBand: false);
            await StartApAsync();
        }
        else
        {
            AppendLog(L.S($"Bant seçimi: {secim} — yayın başlatılınca uygulanacak.",
                          $"Band selection: {secim} — will apply when the broadcast starts."));
        }
    }

    private void ApplyGateOptions()
    {
        var mode = _rbControlled.Checked ? GateMode.Controlled : GateMode.Offline;
        var ports = ParsePorts(_txtPorts.Text, quiet: true);
        if (_gate != null)
        {
            _gate.Mode = mode;
            _gate.AutoDenyUnknown = _chkAutoDeny.Checked;
            _gate.HoldSeconds = (int)_numHold.Value;
            if (ports != null) _gate.Ports = ports; // yeni alan adlarına uygulanır
        }
        SaveSettings();
        UpdateInternetLabel(null);
    }

    private async Task PollAsync()
    {
        if (_polling) return;
        _polling = true;
        try
        {
            var status = await Task.Run(ApRadio.QueryStatus);
            var forwarding = await Task.Run(HostedNetwork.InterfacesWithForwarding);
            _lastStatus = status;

            bool wfd = ApRadio.Backend == ApBackend.WiFiDirect;
            bool dhcpOn = _dhcp?.IsRunning == true;
            string dhcpText = wfd ? "Windows" : dhcpOn ? L.S("açık", "on") : L.S("KAPALI", "OFF");
            if (status.Started) _lblState.Set(L.S("● Yayında", "● Broadcasting"), Theme.GreenBg, Theme.GreenFg);
            else _lblState.Set(L.S("○ Kapalı", "○ Off"), Theme.GrayBg, Theme.GrayFg);
            string band = _chk24.Checked && _chk5.Checked ? "2.4 + 5 GHz" : _chk5.Checked ? "5 GHz" : "2.4 GHz";
            string chanText = status.Channel.Length > 0 ? L.S("  ·  kanal ", "  ·  channel ") + status.Channel : "";
            int devCount = status.ClientMacs.Count;
            string devText = L.S($"{devCount} cihaz", devCount == 1 ? "1 device" : $"{devCount} devices");
            string dnsText = _dns == null ? L.S("  ·  DNS kapalı", "  ·  DNS off") : "";
            string dhcpOffText = !wfd && !dhcpOn ? L.S("  ·  DHCP kapalı", "  ·  DHCP off") : "";
            _lblInfo.Text = status.Started
                ? $"{_txtSsid.Text}  ·  {band}{chanText}  ·  {devText}  ·  {_activeIp ?? _txtIp.Text}{dnsText}{dhcpOffText}"
                : L.S($"Durum: {status.StatusText}", $"Status: {status.StatusText}");
            UpdateInternetLabel(forwarding);

            if (wfd && status.Started)
            {
                WiFiDirectAp.TraceAdapter();
                // Bekçi: bu yayında Windows paylaşım (NAT) açmaz ve yönlendirme kapalı kalır. Yine de
                // bir şey yönlendirmeyi açarsa erişim noktası arayüzünde hemen kapat (uyarı etikette kalır).
                string fw = string.Join(", ", forwarding);
                if (forwarding.Count > 0 && _adapterAlias != null)
                {
                    string alias = _adapterAlias;
                    if (fw != _lastForwardingWarned)
                        AppendLog(L.S($"UYARI: IP yönlendirme açılmış ({fw}) — erişim noktası arayüzünde kapatılıyor.",
                                      $"WARNING: IP forwarding was turned on ({fw}) — disabling it on the access point interface."));
                    string res = await Task.Run(() => HostedNetwork.DisableForwarding(alias));
                    if (fw != _lastForwardingWarned) AppendLog(res);
                }
                _lastForwardingWarned = fw;
            }

            if (!_busy)
            {
                _btnStart.Enabled = !status.Started || (wfd ? _gate == null : !dhcpOn);
                _btnStop.Enabled = status.Started;
            }
            RefreshClients();
        }
        catch (Exception ex)
        {
            _status.Text = L.S("Durum okunamadı: ", "Could not read status: ") + ex.Message;
        }
        finally
        {
            _polling = false;
        }
    }

    private IReadOnlyList<string>? _lastForwarding;
    private string _lastForwardingWarned = "";

    private void UpdateInternetLabel(IReadOnlyList<string>? forwarding)
    {
        if (forwarding != null) _lastForwarding = forwarding;
        var fw = _lastForwarding ?? Array.Empty<string>();
        if (fw.Count > 0)
        {
            _lblInternet.Text = L.S("UYARI: IP yönlendirme açık arayüzler var: ", "WARNING: Interfaces with IP forwarding on: ") + string.Join(", ", fw);
            _lblInternet.ForeColor = Theme.RedFg; _lblInternet.BackColor = Theme.RedBg;
        }
        else if (_rbControlled.Checked)
        {
            _lblInternet.Text = L.S("KONTROLLÜ ÇIKIŞ: IP yönlendirme kapalı; yalnız onaylı alan adları bu PC üzerinden aktarılıyor.",
                                    "CONTROLLED ACCESS: IP forwarding off; only approved domains are relayed through this PC.");
            _lblInternet.ForeColor = Theme.AmberFg; _lblInternet.BackColor = Theme.AmberBg;
        }
        else
        {
            _lblInternet.Text = L.S("İNTERNETSİZ: IP yönlendirme kapalı, DNS hiçbir adı çözmüyor, hiçbir şey aktarılmıyor.",
                                    "OFFLINE: IP forwarding off, DNS resolves no names, nothing is relayed.");
            _lblInternet.ForeColor = Theme.GreenFg; _lblInternet.BackColor = Theme.GreenBg;
        }
    }

    /// <summary>IP → "192.168.50.101 (iPhone)"; arka plan thread'lerinden çağrılır.</summary>
    private string ClientLabel(string ip)
    {
        DhcpLease? lease;
        lock (_leases) lease = _leases.Values.FirstOrDefault(l => l.Ip == ip);
        return lease != null && lease.HostName.Length > 0 ? $"{ip} ({lease.HostName})" : ip;
    }

    private bool ValidateInputs(string ssid, string key, string ip)
    {
        if (key.Length == 0 && AskForPassword(firstRun: false)) key = _txtKey.Text;
        string? err = null;
        if (ssid.Length is < 1 or > 32 || ssid.Contains('"'))
            err = L.S("Ağ adı 1-32 karakter olmalı ve tırnak içermemeli.", "Network name must be 1-32 characters and contain no quotes.");
        else if (key.Length is < 8 or > 63 || key.Contains('"'))
            err = L.S("Şifre 8-63 karakter olmalı ve tırnak içermemeli.", "Password must be 8-63 characters and contain no quotes.");
        else if (!Regex.IsMatch(ip, @"^(\d{1,3})\.(\d{1,3})\.(\d{1,3})\.(\d{1,3})$") ||
                 ip.Split('.').Any(o => int.Parse(o) > 255) || ip.EndsWith(".0") || ip.EndsWith(".255") || ip.StartsWith("10.77."))
            err = L.S("Geçerli bir IPv4 adresi girin (ör. 192.168.50.1). 10.77.x.x sanal IP'lere ayrılmıştır.",
                      "Enter a valid IPv4 address (e.g. 192.168.50.1). 10.77.x.x is reserved for virtual IPs.");
        if (err != null) MessageBox.Show(this, err, "OfflineAP", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        return err == null;
    }

    private int[]? ParsePorts(string text, bool quiet = false)
    {
        var parts = text.Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries);
        var list = new List<int>();
        foreach (var p in parts)
        {
            if (!int.TryParse(p, out int n) || n is < 1 or > 65535)
            {
                if (!quiet) MessageBox.Show(this, L.S($"Geçersiz port: {p}", $"Invalid port: {p}"), "OfflineAP", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return null;
            }
            if (n != 53 && n != 67 && !list.Contains(n)) list.Add(n);
        }
        return list.ToArray();
    }

    private void SaveSettings()
    {
        _settings.Ssid = _txtSsid.Text.Trim();
        _settings.Key = _txtKey.Text;
        _settings.ServerIp = _txtIp.Text.Trim();
        _settings.Backend = ApRadio.Backend;
        _settings.AllowAllInbound = _chkInbound.Checked;
        _settings.StopOnExit = _chkStopOnExit.Checked;
        _settings.Mode = _rbControlled.Checked ? GateMode.Controlled : GateMode.Offline;
        _settings.AutoDenyUnknown = _chkAutoDeny.Checked;
        _settings.HoldSeconds = (int)_numHold.Value;
        _settings.GatePorts = _txtPorts.Text.Trim();
        _settings.AllowMdns = _chkMdns.Checked;
        _settings.FakeConnectivity = _chkFake.Checked;
        _settings.PingClients = _chkPing.Checked;
        _settings.Band24 = _chk24.Checked;
        _settings.Band5 = _chk5.Checked;
        _settings.Save();
    }

    private void SetBusy(bool busy, string text)
    {
        _busy = busy;
        _status.Text = text;
        _btnStart.Enabled = !busy;
        _btnStop.Enabled = !busy;
        _txtSsid.Enabled = _txtKey.Enabled = _txtIp.Enabled = _chkInbound.Enabled = _chkMdns.Enabled = !busy;
        _chk24.Enabled = _chk5.Enabled = !busy && _bandSupported;
        UseWaitCursor = busy;
    }

    private void Fail(string message)
    {
        AppendLog(message);
        MessageBox.Show(this, message, "OfflineAP", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }

    private void AppendLog(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        var sb = new System.Text.StringBuilder();
        foreach (var line in text.Replace("\r", "").Split('\n'))
            if (line.Trim().Length > 0)
                sb.Append($"{DateTime.Now:HH:mm:ss}  {line.Trim()}{Environment.NewLine}");
        _txtLog.AppendText(sb.ToString());
        try { File.AppendAllText(LogFilePath, sb.ToString()); } catch { }
        // Ağ paylaşımından uzaktan okunabilsin diye: klasör varsa günlüğün bir kopyası oraya da yazılır.
        try { if (Directory.Exists(MirrorLogDir)) File.AppendAllText(Path.Combine(MirrorLogDir, "offlineap.log"), sb.ToString()); } catch { }
    }

    public const string BuildStamp = "2026-12-19 / 22";

    /// <summary>--baslat: açılışta yayını kendiliğinden başlatır (uzaktan/otomatik deneyler için).</summary>
    public static bool AutoStart { get; set; }

    /// <summary>Bu klasör elle oluşturulursa günlük oraya da kopyalanır (ör. paylaşılan D: sürücüsü).</summary>
    private const string MirrorLogDir = @"D:\OfflineAP-gunluk";

    private static readonly string LogFilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OfflineAP", "offlineap.log");

    private void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (PreviewPath != null) return; // önizleme: hiçbir ayar/yayın işlemi yapılmaz
        SaveSettings();
        _pollTimer.Stop();
        _uiTimer.Stop();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        StopServices();
        if (_chkStopOnExit.Checked && _lastStatus.Started)
        {
            AppendLog(CleanupAdapterAddresses());
            AppendLog(HostedNetwork.RemoveFirewallRule());
            AppendLog(ApRadio.Stop().Output);
            // Task.Run içinde: arayüz iş parçacığı beklerken devamlar ona gönderilmesin (kilitlenme).
            try { AppendLog(Task.Run(() => BandControl.RestoreAsync(_settings)).GetAwaiter().GetResult()); }
            catch (Exception ex) { AppendLog(L.S("UYARI: Bant ayarı geri yüklenemedi: ", "WARNING: Band setting could not be restored: ") + ex.Message); }
        }
        AppendLog(L.S($"Program kapandı ({sw.Elapsed.TotalSeconds:0.0} sn).", $"Program closed ({sw.Elapsed.TotalSeconds:0.0} s)."));
    }

    private static Label MakeLabel(string text) =>
        new() { Text = text, AutoSize = true, Margin = new Padding(6, 7, 2, 0) };

    private static Label MakeHeader(string text) =>
        new() { Text = text, Dock = DockStyle.Top, Height = 22, TextAlign = ContentAlignment.MiddleLeft, BackColor = SystemColors.ControlLight, Padding = new Padding(4, 0, 0, 0) };
}
