using System.Net;
using System.Net.Sockets;

namespace OfflineAP;

/// <summary>
/// AP arayüzüne gelen ve DNS kapısını atlayıp doğrudan dış IP'ye giden paketleri görür (SIO_RCVALL ham soket,
/// yönetici gerekir). Yalnız izler; paketler zaten PC'de yönlendirme kapalı olduğu için düşer.
/// </summary>
public sealed class DirectIpMonitor : IDisposable
{
    private readonly IPAddress _bindIp;
    private readonly uint _lanNet, _lanMask = 0xFFFFFF00;
    private readonly Action<string, string, int, string> _onAttempt; // (istemci, hedef IP, port, "TCP"/"UDP")
    private Socket? _socket;
    private volatile bool _running;

    public event Action<string>? Log;

    /// <summary>Her IPv4 paketi için (kaynak, hedef, IP toplam uzunluğu); filtrelerden önce, ham soket iş parçacığında.</summary>
    public Action<uint, uint, int>? PacketSeen { get; set; }

    public DirectIpMonitor(string bindIp, Action<string, string, int, string> onAttempt)
    {
        _bindIp = IPAddress.Parse(bindIp);
        _lanNet = ToUInt(_bindIp.GetAddressBytes()) & _lanMask;
        _onAttempt = onAttempt;
    }

    public void Start()
    {
        var s = new Socket(AddressFamily.InterNetwork, SocketType.Raw, ProtocolType.IP);
        s.Bind(new IPEndPoint(_bindIp, 0));
        s.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.HeaderIncluded, true);
        s.ReceiveBufferSize = 8 * 1024 * 1024; // hız sayacı yük altında paket kaçırmasın
        s.IOControl(IOControlCode.ReceiveAll, BitConverter.GetBytes(1), new byte[4]);
        _socket = s;
        _running = true;
        new Thread(Loop) { IsBackground = true, Name = "DirectIP" }.Start();
        Log?.Invoke(L.S("Doğrudan IP izleyicisi açık (DNS'siz bağlantı denemeleri listelenecek).",
                        "Direct IP monitor running (connection attempts without DNS will be listed)."));
    }

    public void Dispose()
    {
        _running = false;
        try { _socket?.Dispose(); } catch { }
        _socket = null;
    }

    private void Loop()
    {
        var buf = new byte[65535];
        while (_running)
        {
            int n;
            try { n = _socket!.Receive(buf); }
            catch when (!_running) { return; }
            catch { continue; }
            try { Inspect(buf, n); } catch { }
        }
    }

    private void Inspect(byte[] p, int n)
    {
        if (n < 20 || p[0] >> 4 != 4) return;
        int ihl = (p[0] & 0x0F) * 4;
        int proto = p[9];
        uint src = ToUInt(p.AsSpan(12, 4)), dst = ToUInt(p.AsSpan(16, 4));
        PacketSeen?.Invoke(src, dst, Math.Max(n, p[2] << 8 | p[3]));

        if ((src & _lanMask) != _lanNet) return;                 // yalnız AP'deki cihazlardan
        if ((dst & _lanMask) == _lanNet) return;                 // yerel ağ içi
        if ((dst & 0xFFFF0000) == 0x0A4D0000) return;            // 10.77.0.0/16: kapının sanal IP'leri
        if (dst >= 0xE0000000) return;                           // çoklu yayın / yayın
        if ((dst & 0xFFFF0000) == 0xA9FE0000) return;            // 169.254/16

        if (((p[6] & 0x1F) << 8 | p[7]) != 0) return;            // ilk parça dışındaki parçalar (port bilgisi yok)
        if (n < ihl + 4) return;
        int dport = p[ihl + 2] << 8 | p[ihl + 3];
        string kind;
        if (proto == 6)
        {
            if (n < ihl + 14) return;
            byte flags = p[ihl + 13];
            if ((flags & 0x02) == 0 || (flags & 0x10) != 0) return; // yalnız SYN (bağlantı başlangıcı)
            kind = "TCP";
        }
        else if (proto == 17)
        {
            kind = "UDP";
        }
        else return;

        _onAttempt(FromUInt(src), FromUInt(dst), dport, kind);
    }

    private static uint ToUInt(ReadOnlySpan<byte> b) => (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]);
    private static string FromUInt(uint v) => $"{v >> 24}.{(v >> 16) & 255}.{(v >> 8) & 255}.{v & 255}";
}
