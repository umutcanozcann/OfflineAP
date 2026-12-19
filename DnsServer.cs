using System.Net;
using System.Net.Sockets;
using System.Text;

namespace OfflineAP;

/// <summary>DNS sorusuna verilecek yanıt: A kaydı (IPv4) ya da NXDOMAIN / boş yanıt.</summary>
public sealed record DnsAnswer(IPAddress? Address, uint Ttl, bool NxDomain);

/// <summary>
/// Minimal UDP DNS sunucusu. Hiçbir soruyu dışarıya iletmez; her yanıtı Resolver belirler.
/// AAAA ve diğer türler boş (NOERROR) döner, istemci IPv4'e düşer.
/// </summary>
public sealed class DnsServer : IDisposable
{
    public const ushort TypeA = 1;

    private readonly IPAddress _bindIp;
    private readonly Func<string, ushort, IPAddress, Task<DnsAnswer>> _resolver;
    private Socket? _socket;
    private volatile bool _running;

    public event Action<string>? Log;

    public DnsServer(string bindIp, Func<string, ushort, IPAddress, Task<DnsAnswer>> resolver)
    {
        _bindIp = IPAddress.Parse(bindIp);
        _resolver = resolver;
    }

    public void Start()
    {
        var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        // Windows İnternet Paylaşımı (SharedAccess) 0.0.0.0:53'ü tutuyor; özgül adres bizde kalır
        s.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        s.Bind(new IPEndPoint(_bindIp, 53));
        _socket = s;
        _running = true;
        new Thread(Loop) { IsBackground = true, Name = "DNS" }.Start();
        Log?.Invoke(L.S($"DNS sunucusu dinliyor: {_bindIp}:53", $"DNS server listening: {_bindIp}:53"));
    }

    public void Stop()
    {
        if (!_running) return;
        _running = false;
        _socket?.Dispose();
        _socket = null;
        Log?.Invoke(L.S("DNS sunucusu durduruldu.", "DNS server stopped."));
    }

    public void Dispose() => Stop();

    private void Loop()
    {
        var buf = new byte[1500];
        while (_running)
        {
            int len;
            EndPoint remote = new IPEndPoint(IPAddress.Any, 0);
            try { len = _socket!.ReceiveFrom(buf, ref remote); }
            catch when (!_running) { return; }
            catch (SocketException) { continue; } // ICMP port unreachable vb.
            var data = buf.AsSpan(0, len).ToArray();
            var ep = (IPEndPoint)remote;
            _ = Task.Run(() => HandleAsync(data, ep));
        }
    }

    private async Task HandleAsync(byte[] q, IPEndPoint client)
    {
        try
        {
            if (q.Length < 12) return;
            int qdcount = q[4] << 8 | q[5];
            if ((q[2] & 0x80) != 0 || qdcount != 1) return; // yanıt ya da çoklu soru
            int pos = 12;
            string? name = ReadName(q, ref pos);
            if (name == null || pos + 4 > q.Length) return;
            ushort qtype = (ushort)(q[pos] << 8 | q[pos + 1]);
            int questionEnd = pos + 4;

            DnsAnswer answer;
            if (name.EndsWith(".arpa", StringComparison.OrdinalIgnoreCase) || !name.Contains('.'))
                answer = new DnsAnswer(null, 60, true); // ters sorgu, tek etiketli ad → yok
            else
                answer = await _resolver(name.ToLowerInvariant(), qtype, client.Address);

            var resp = BuildResponse(q, questionEnd, qtype, answer);
            _socket?.SendTo(resp, client);
        }
        catch (Exception ex)
        {
            Log?.Invoke(L.S("DNS hatası: ", "DNS error: ") + ex.Message);
        }
    }

    private static string? ReadName(byte[] d, ref int pos)
    {
        var sb = new StringBuilder();
        while (pos < d.Length)
        {
            int l = d[pos++];
            if (l == 0) return sb.ToString();
            if ((l & 0xC0) != 0 || pos + l > d.Length) return null; // soru bölümünde sıkıştırma beklenmez
            if (sb.Length > 0) sb.Append('.');
            sb.Append(Encoding.ASCII.GetString(d, pos, l));
            pos += l;
        }
        return null;
    }

    private static byte[] BuildResponse(byte[] q, int questionEnd, ushort qtype, DnsAnswer a)
    {
        bool withA = qtype == TypeA && a.Address != null && !a.NxDomain;
        var r = new List<byte>(questionEnd + 16);
        r.Add(q[0]); r.Add(q[1]);                            // ID
        r.Add((byte)(0x80 | (q[2] & 0x79) | 0x04));          // QR=1, opcode ve RD korunur, AA=1
        r.Add((byte)(0x80 | (a.NxDomain ? 3 : 0)));          // RA=1, RCODE
        r.Add(0); r.Add(1);                                  // QDCOUNT
        r.Add(0); r.Add((byte)(withA ? 1 : 0));              // ANCOUNT
        r.Add(0); r.Add(0); r.Add(0); r.Add(0);              // NSCOUNT, ARCOUNT
        r.AddRange(q.AsSpan(12, questionEnd - 12).ToArray()); // soru
        if (withA)
        {
            r.Add(0xC0); r.Add(0x0C);                        // ad → sorudaki ada işaretçi
            r.Add(0); r.Add(1); r.Add(0); r.Add(1);          // A, IN
            r.Add((byte)(a.Ttl >> 24)); r.Add((byte)(a.Ttl >> 16)); r.Add((byte)(a.Ttl >> 8)); r.Add((byte)a.Ttl);
            r.Add(0); r.Add(4);
            r.AddRange(a.Address!.GetAddressBytes());
        }
        return r.ToArray();
    }
}
