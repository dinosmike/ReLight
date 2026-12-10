using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;

namespace ReLight.Core;

/// <summary>
/// Sends the strip colors to a WLED controller over the network with DDP (UDP port 4048).
/// Packet: 10-byte header, then R,G,B per LED; a long strip goes in several packets and the last
/// one carries the "push" flag, so WLED shows the whole frame at once. The last frame is repeated
/// every second: WLED goes back to its own effects when the computer goes quiet for a few seconds.
/// </summary>
public sealed class WledOutput : IDisposable
{
    public const int Port = 4048;
    const int MaxData = 1440;        // 480 LEDs per packet, well under the UDP size WLED reads
    const byte FlagVersion1 = 0x40, FlagPush = 0x01;
    const byte TypeRgb24 = 0x0B;     // RGB, 8 bits per channel
    const byte IdDisplay = 1;
    const int KeepAliveMs = 1000;

    readonly object _lock = new();
    readonly UdpClient _udp = new();
    readonly Timer _keepAlive;
    string? _host;
    IPEndPoint? _target;
    DateTime _nextResolve;
    byte[]? _last;
    DateTime _lastSent;
    byte _sequence;

    /// <summary>Tests: every packet sent, header included.</summary>
    internal event Action<byte[]>? PacketSent;

    public WledOutput() => _keepAlive = new Timer(_ => KeepAlive(), null, KeepAliveMs, KeepAliveMs);

    /// <summary>A WLED address is set and resolved: frames go out.</summary>
    public bool Active
    {
        get { lock (_lock) return _target != null; }
    }

    /// <summary>
    /// Follow the settings; cheap when nothing changed (called on every frame). A host name is
    /// looked up in the background, so a slow network never holds up the frames.
    /// </summary>
    public void Configure(bool enabled, string? host)
    {
        host = enabled ? host?.Trim() : null;
        lock (_lock)
        {
            if (host != _host)
            {
                _host = host;
                _target = null;
                _last = null;
                _nextResolve = default;
                if (string.IsNullOrEmpty(host)) return;
                if (host.All(c => char.IsDigit(c) || c == '.'))
                {
                    // Digits only: a full address or nothing ("192" would parse as 0.0.0.192 while it is being typed).
                    if (host.Split('.').Length == 4 && IPAddress.TryParse(host, out var ip)) _target = new IPEndPoint(ip, Port);
                    return;
                }
            }
            if (string.IsNullOrEmpty(host) || _target != null || _resolving || DateTime.UtcNow < _nextResolve) return;
            _resolving = true;
        }
        Task.Run(() =>
        {
            var target = Resolve(host);
            lock (_lock)
            {
                _resolving = false;
                _nextResolve = DateTime.UtcNow.AddSeconds(5); // a name that does not resolve yet: try again later
                if (_host == host) _target = target;
            }
        });
    }

    bool _resolving;

    static IPEndPoint? Resolve(string host)
    {
        try
        {
            var address = Dns.GetHostAddresses(host).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
            return address == null ? null : new IPEndPoint(address, Port);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>A frame was sent since the address was set (the keep-alive has something to repeat).</summary>
    public bool HasFrame
    {
        get { lock (_lock) return _last != null; }
    }

    /// <summary>Colors as R,G,B per LED, brightness already applied.</summary>
    public void Send(ReadOnlySpan<byte> rgb)
    {
        if (rgb.Length < 3) return;
        var frame = rgb.ToArray();
        lock (_lock)
        {
            if (_target == null) return;
            _last = frame;
            SendLocked(frame);
        }
    }

    void KeepAlive()
    {
        lock (_lock)
            if (_target != null && _last != null && DateTime.UtcNow - _lastSent >= TimeSpan.FromMilliseconds(KeepAliveMs - 100))
                SendLocked(_last);
    }

    void SendLocked(byte[] frame)
    {
        _sequence = (byte)(_sequence % 15 + 1); // 1..15; 0 means "no sequence" to the receiver
        foreach (var packet in BuildPackets(frame, _sequence))
        {
            PacketSent?.Invoke(packet);
            try { _udp.Send(packet, packet.Length, _target); }
            catch { } // no network for a moment: the next frame tries again
        }
        _lastSent = DateTime.UtcNow;
    }

    public static List<byte[]> BuildPackets(ReadOnlySpan<byte> rgb, byte sequence = 1)
    {
        var packets = new List<byte[]>();
        int length = rgb.Length / 3 * 3;
        for (int offset = 0; offset < length; offset += MaxData)
        {
            int size = Math.Min(MaxData, length - offset);
            var p = new byte[10 + size];
            p[0] = (byte)(FlagVersion1 | (offset + size == length ? FlagPush : 0));
            p[1] = sequence;
            p[2] = TypeRgb24;
            p[3] = IdDisplay;
            p[4] = (byte)(offset >> 24);
            p[5] = (byte)(offset >> 16);
            p[6] = (byte)(offset >> 8);
            p[7] = (byte)offset;
            p[8] = (byte)(size >> 8);
            p[9] = (byte)size;
            rgb.Slice(offset, size).CopyTo(p.AsSpan(10));
            packets.Add(p);
        }
        return packets;
    }

    public void Dispose()
    {
        _keepAlive.Dispose();
        lock (_lock) _target = null;
        _udp.Dispose();
    }

    // ---------- asking the controller about itself ----------

    public sealed record WledInfo(string Host, string Name, int LedCount);

    static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>Name and LED count from WLED's JSON API (/json/info); null when nothing answers in time.</summary>
    public static async Task<WledInfo?> AskAsync(string host, int timeoutMs = 2000)
    {
        using var cancel = new CancellationTokenSource(timeoutMs);
        try
        {
            using var response = await Http.GetAsync($"http://{host.Trim()}/json/info", cancel.Token);
            if (!response.IsSuccessStatusCode) return null;
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancel.Token));
            var root = json.RootElement;
            if (!root.TryGetProperty("leds", out var leds) || !leds.TryGetProperty("count", out var count)) return null;
            string name = root.TryGetProperty("name", out var n) ? n.GetString() ?? "WLED" : "WLED";
            return new WledInfo(host.Trim(), name, count.GetInt32());
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Looks for WLED controllers in the local network: asks every address of this computer's
    /// /24 networks at once, with a short timeout. Takes a couple of seconds.
    /// </summary>
    public static async Task<List<WledInfo>> FindAsync()
    {
        var hosts = new List<string>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            foreach (var a in nic.GetIPProperties().UnicastAddresses)
            {
                if (a.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                var b = a.Address.GetAddressBytes();
                if (b[0] == 169 && b[1] == 254) continue; // no DHCP: nothing to find there
                for (int i = 1; i < 255; i++)
                    if (i != b[3]) hosts.Add($"{b[0]}.{b[1]}.{b[2]}.{i}");
            }
        }
        using var gate = new SemaphoreSlim(128);
        var found = await Task.WhenAll(hosts.Distinct().Select(async h =>
        {
            await gate.WaitAsync();
            try { return await AskAsync(h, 800); } // a controller in the same room answers in a few ms
            finally { gate.Release(); }
        }));
        return found.OfType<WledInfo>().ToList();
    }
}
