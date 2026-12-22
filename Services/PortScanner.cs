using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace AdbDeck.Services;

public sealed record ScanHit(string Ip, int Port, bool IsAdb);

/// <summary>PC 의 IPv4 주소 하나. Address 는 "10.10.203.119/24", Range 는 그 대역의 스캔 범위.</summary>
public sealed record LocalAddress(string Address, string Range);

/// <summary>PC 의 네트워크 어댑터 하나.</summary>
public sealed record LocalNetwork(string Name, string Mode, IReadOnlyList<LocalAddress> Addresses, string Gateway, string Dns);

/// <summary>IP 범위 × 포트 목록을 TCP 로 두드려 ADB 포트가 열린 장비를 찾는다.</summary>
public static class PortScanner
{
    public const int MaxHosts = 65536;
    public const int MaxPorts = 10000;

    private static readonly char[] Separators = { ',', ';', ' ', '\t', '\r', '\n' };

    /// <summary>끝의 한두 옥텟을 x 나 * 로 쓴 표기. 예: 192.168.0.x, 192.168.*.*</summary>
    private static readonly System.Text.RegularExpressions.Regex WildcardPattern = new(
        @"^(\d{1,3})\.(\d{1,3})\.(\d{1,3}|[xX*])\.[xX*]$");

    /// <summary>
    /// 지원 형식: 192.168.0.10 / 192.168.0.1-254 / 192.168.0.1-192.168.1.254 / 192.168.0.0/24 /
    /// 192.168.0.x (또는 *) / 192.168.x.x. 여러 개는 쉼표나 공백으로 구분한다.
    /// </summary>
    public static List<IPAddress> ParseHosts(string text)
    {
        var result = new List<IPAddress>();
        var seen = new HashSet<uint>();
        foreach (var rawToken in (text ?? "").Split(Separators, StringSplitOptions.RemoveEmptyEntries))
        {
            // 범위 구분은 "-" 와 "~" 둘 다 받는다 (192.168.0.1~254).
            var token = rawToken.Replace('~', '-');
            uint from, to;
            if (token.Contains('/'))
            {
                var parts = token.Split('/');
                if (parts.Length != 2 || !TryIp(parts[0], out var ip) || !int.TryParse(parts[1], out var bits) || bits is < 16 or > 32)
                    throw new FormatException($"CIDR 형식이 올바르지 않습니다: {token} (/16 ~ /32 지원)");
                uint mask = uint.MaxValue << (32 - bits);
                uint network = ip & mask, broadcast = network | ~mask;
                (from, to) = bits >= 31 ? (network, broadcast) : (network + 1, broadcast - 1);
            }
            else if (token.Contains('-'))
            {
                var parts = token.Split('-');
                if (parts.Length != 2 || !TryIp(parts[0], out from))
                    throw new FormatException($"IP 범위 형식이 올바르지 않습니다: {token}");
                if (byte.TryParse(parts[1], out var last)) to = (from & 0xFFFFFF00) | last;
                else if (!TryIp(parts[1], out to))
                    throw new FormatException($"IP 범위 형식이 올바르지 않습니다: {token}");
                if (to < from) (from, to) = (to, from);
            }
            else if (WildcardPattern.Match(token) is { Success: true } wild)
            {
                // 192.168.0.x / 192.168.0.* → 그 /24 전체, 192.168.x.x / 192.168.*.* → 그 /16 전체
                bool wholeB = !char.IsDigit(wild.Groups[3].Value[0]);
                var third = wholeB ? "0" : wild.Groups[3].Value;
                if (!TryIp($"{wild.Groups[1].Value}.{wild.Groups[2].Value}.{third}.0", out var network))
                    throw new FormatException($"IP 형식이 올바르지 않습니다: {token}");
                (from, to) = wholeB ? (network + 1, network + 0xFFFE) : (network + 1, network + 254);
            }
            else
            {
                if (!TryIp(token, out from))
                    throw new FormatException($"IP 형식이 올바르지 않습니다: {token}");
                to = from;
            }

            if ((long)to - from + 1 > MaxHosts)
                throw new FormatException($"범위가 너무 큽니다: {token} (최대 {MaxHosts:N0}개)");

            for (uint v = from; ; v++)
            {
                if (seen.Add(v)) result.Add(ToIp(v));
                if (v == to) break;
            }
            if (result.Count > MaxHosts)
                throw new FormatException($"대상 IP가 너무 많습니다 (최대 {MaxHosts:N0}개).");
        }

        if (result.Count == 0)
            throw new FormatException("IP 범위를 입력하세요. 예: 192.168.0.1-254");
        return result;
    }

    /// <summary>지원 형식: 5555 / 5555,5556 / 37000-44000</summary>
    public static List<int> ParsePorts(string text)
    {
        var result = new SortedSet<int>();
        foreach (var token in (text ?? "").Split(Separators, StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = token.Split('-');
            if (parts.Length is < 1 or > 2 || !TryPort(parts[0], out var from))
                throw new FormatException($"포트 형식이 올바르지 않습니다: {token}");
            int to = from;
            if (parts.Length == 2 && !TryPort(parts[1], out to))
                throw new FormatException($"포트 형식이 올바르지 않습니다: {token}");
            if (to < from) (from, to) = (to, from);
            for (int p = from; p <= to; p++) result.Add(p);
            if (result.Count > MaxPorts)
                throw new FormatException($"포트가 너무 많습니다 (최대 {MaxPorts:N0}개).");
        }

        if (result.Count == 0)
            throw new FormatException("포트를 입력하세요. 예: 5555");
        return result.ToList();
    }

    /// <summary>
    /// 이 PC 의 연결된 네트워크 어댑터별 IPv4 주소·게이트웨이·DNS.
    /// 각 주소에는 그 대역을 스캔할 때 쓸 범위 문자열이 함께 들어 있다.
    /// 장비가 있을 가능성이 높은 어댑터(실제 유선/무선, 게이트웨이 있음)가 앞에 온다.
    /// </summary>
    public static List<LocalNetwork> GetLocalNetworks()
    {
        NetworkInterface[] nics;
        try
        {
            nics = NetworkInterface.GetAllNetworkInterfaces();
        }
        catch
        {
            // 네트워크 정보를 읽지 못해도 스캔 자체는 직접 입력으로 가능하다.
            return new List<LocalNetwork>();
        }

        var found = new List<(LocalNetwork Network, int Score)>();
        foreach (var nic in nics)
        {
            // 어댑터 하나를 읽다 실패해도 (VPN·가상 어댑터 등) 나머지는 보여 준다.
            try
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;

                var properties = nic.GetIPProperties();
                var addresses = new List<LocalAddress>();
                foreach (var address in properties.UnicastAddresses)
                {
                    if (address.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    var b = address.Address.GetAddressBytes();
                    if (b[0] == 127 || (b[0] == 169 && b[1] == 254)) continue;
                    addresses.Add(new LocalAddress(
                        $"{address.Address}/{address.PrefixLength}",
                        RangeFor(b, address.PrefixLength)));
                }
                if (addresses.Count == 0) continue;

                // DHCP 여부는 .NET 이 Windows 에서만 알려 준다. 다른 운영체제에서는 표시를 생략한다.
                bool? dhcp = null;
                if (OperatingSystem.IsWindows())
                {
                    try { dhcp = properties.GetIPv4Properties()?.IsDhcpEnabled; } catch { }
                }

                var network = new LocalNetwork(
                    nic.Name,
                    dhcp switch { true => "DHCP (자동)", false => "고정 IP", _ => "" },
                    addresses,
                    JoinIPv4(() => properties.GatewayAddresses.Select(g => g.Address)),
                    JoinIPv4(() => properties.DnsAddresses));
                found.Add((network, Score(nic, network)));
            }
            catch
            {
            }
        }

        // 처음 실행할 때 스캔 범위를 맨 앞 어댑터로 채우므로, 가상 어댑터가 앞에 오지 않게 한다.
        return found.OrderByDescending(f => f.Score).Select(f => f.Network).ToList();
    }

    private static readonly string[] VirtualMarkers =
    {
        "virtual", "hyper-v", "vethernet", "vmware", "virtualbox", "vbox", "tap-", "tap ", "vpn", "wan miniport",
        "bluetooth", "npcap", "loopback", "docker", "wsl", "zerotier", "tailscale", "wireguard", "openvpn",
        "fortinet", "anyconnect", "pangp", "utun", "bridge",
    };

    /// <summary>장비가 붙어 있을 가능성. 실제 유선 > 무선, 게이트웨이가 있으면 가산, 가상·VPN 은 감산.</summary>
    private static int Score(NetworkInterface nic, LocalNetwork network)
    {
        int score = 0;
        string text;
        try { text = (nic.Name + " " + nic.Description).ToLowerInvariant(); } catch { text = nic.Name.ToLowerInvariant(); }
        if (VirtualMarkers.Any(text.Contains)) score -= 10;
        if (nic.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet
            or NetworkInterfaceType.FastEthernetT or NetworkInterfaceType.FastEthernetFx) score += 3;
        else if (nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211) score += 2;
        if (network.Gateway is not ("없음" or "알 수 없음")) score += 4;
        return score;
    }

    /// <summary>
    /// 범위 안의 IP 가 하나라도 이 PC 의 네트워크 대역에 들어 있는지. 네트워크 정보를 모르면 true.
    /// 다른 대역을 스캔하려는 실수(무선·가상 어댑터 대역이 저장된 경우 등)를 알려 주는 데 쓴다.
    /// </summary>
    public static bool AnyInLocalNetworks(IReadOnlyList<IPAddress> hosts, IEnumerable<LocalNetwork> networks)
    {
        var subnets = new List<(uint Net, uint Mask)>();
        foreach (var network in networks)
            foreach (var address in network.Addresses)
            {
                var parts = address.Address.Split('/');
                if (parts.Length != 2 || !TryIp(parts[0], out var ip) || !int.TryParse(parts[1], out var bits) || bits is < 1 or > 32)
                    continue;
                uint mask = uint.MaxValue << (32 - bits);
                subnets.Add((ip & mask, mask));
            }
        if (subnets.Count == 0) return true;

        foreach (var host in hosts)
        {
            var b = host.GetAddressBytes();
            uint v = (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]);
            foreach (var (net, mask) in subnets)
                if ((v & mask) == net) return true;
        }
        return false;
    }

    /// <summary>
    /// 게이트웨이·DNS 는 운영체제에 따라 .NET 이 읽지 못할 수 있다. 그 항목만 "알 수 없음"으로 두고
    /// 어댑터의 IP 는 그대로 보여 준다.
    /// </summary>
    private static string JoinIPv4(Func<IEnumerable<IPAddress>> read)
    {
        try
        {
            var list = read()
                .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any))
                .Select(a => a.ToString())
                .Distinct()
                .ToList();
            return list.Count > 0 ? string.Join(", ", list) : "없음";
        }
        catch
        {
            return "알 수 없음";
        }
    }

    /// <summary>주소가 속한 대역의 스캔 범위. /24 보다 넓은 대역은 너무 커지므로 주소가 있는 /24 만 잡는다.</summary>
    private static string RangeFor(byte[] b, int prefix)
    {
        if (prefix is >= 25 and <= 30)
        {
            int size = 1 << (32 - prefix);
            int network = b[3] / size * size;
            return $"{b[0]}.{b[1]}.{b[2]}.{network + 1}-{network + size - 2}";
        }
        if (prefix >= 31) return $"{b[0]}.{b[1]}.{b[2]}.{b[3]}";
        return $"{b[0]}.{b[1]}.{b[2]}.1-254";
    }

    public static async Task ScanAsync(
        IReadOnlyList<IPAddress> hosts,
        IReadOnlyList<int> ports,
        int timeoutMs,
        int concurrency,
        Action<ScanHit> onHit,
        IProgress<int>? progress,
        CancellationToken ct)
    {
        long total = (long)hosts.Count * ports.Count;
        int step = (int)Math.Max(1, total / 200);
        int done = 0;

        IEnumerable<(IPAddress Ip, int Port)> Targets()
        {
            foreach (var port in ports)
                foreach (var host in hosts)
                    yield return (host, port);
        }

        var options = new ParallelOptions { MaxDegreeOfParallelism = concurrency, CancellationToken = ct };
        await Parallel.ForEachAsync(Targets(), options, async (target, token) =>
        {
            var hit = await ProbeAsync(target.Ip, target.Port, timeoutMs, token).ConfigureAwait(false);
            if (hit != null) onHit(hit);
            int n = Interlocked.Increment(ref done);
            if (n % step == 0 || n == total) progress?.Report(n);
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// ICMP ping 에 응답하는 호스트를 찾는다. ADB 포트는 닫혀 있지만 네트워크에는 붙어 있는 장비를
    /// 보여 주기 위한 것으로, 이 PC 자신의 주소는 제외한다.
    /// </summary>
    public static async Task PingAsync(
        IEnumerable<IPAddress> hosts,
        int timeoutMs,
        int concurrency,
        Action<string> onAlive,
        CancellationToken ct)
    {
        var own = GetOwnAddresses();
        var options = new ParallelOptions { MaxDegreeOfParallelism = concurrency, CancellationToken = ct };
        await Parallel.ForEachAsync(hosts.Where(h => !own.Contains(h.ToString())), options, async (host, token) =>
        {
            try
            {
                using var ping = new Ping();
                var send = ping.SendPingAsync(host, TimeSpan.FromMilliseconds(timeoutMs), cancellationToken: token);
                // ping 자체 시간 제한에 더해 상한을 한 번 더 둔다 (응답 대기가 길어지는 환경 대비).
                if (await WithinAsync(send, timeoutMs + 500, token).ConfigureAwait(false) && send.Result.Status == IPStatus.Success)
                    onAlive(host.ToString());
                token.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // ping 이 막힌 환경에서는 그냥 응답 없음으로 본다.
            }
        }).ConfigureAwait(false);
    }

    private static HashSet<string> GetOwnAddresses()
    {
        var own = new HashSet<string>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                foreach (var address in nic.GetIPProperties().UnicastAddresses)
                    if (address.Address.AddressFamily == AddressFamily.InterNetwork)
                        own.Add(address.Address.ToString());
        }
        catch
        {
            // 읽지 못하면 제외 없이 진행한다.
        }
        return own;
    }

    private static async Task<ScanHit?> ProbeAsync(IPAddress ip, int port, int timeoutMs, CancellationToken ct)
    {
        // 제한 시간이 지나면 기다리지 않고 소켓을 닫는다 (using). 취소 신호에만 맡기면, 보안 프로그램
        // (방화벽·백신·NAC)이 연결 시도를 붙잡고 있는 PC 에서 시도 하나가 수십 초씩 남아
        // 스캔이 멈춘 것처럼 보이고 [중지] 도 그만큼 늦어진다.
        using var client = new TcpClient(AddressFamily.InterNetwork);
        var connect = client.ConnectAsync(ip, port, ct).AsTask();
        if (!await WithinAsync(connect, timeoutMs, ct).ConfigureAwait(false))
        {
            ct.ThrowIfCancellationRequested();
            return null;
        }

        // 포트가 열려 있으면 ADB 연결 패킷을 보내 실제로 adbd 인지 확인한다.
        bool isAdb = false;
        try
        {
            var handshake = HandshakeAsync(client.GetStream(), ct);
            if (await WithinAsync(handshake, Math.Max(timeoutMs, 800), ct).ConfigureAwait(false))
                isAdb = handshake.Result;
        }
        catch
        {
            // 응답을 못 받아도 포트가 열린 것은 결과로 남긴다.
        }
        ct.ThrowIfCancellationRequested();
        return new ScanHit(ip.ToString(), port, isAdb);
    }

    private static async Task<bool> HandshakeAsync(NetworkStream stream, CancellationToken ct)
    {
        await stream.WriteAsync(BuildConnectPacket(), ct).ConfigureAwait(false);
        var buffer = new byte[24];
        int read = 0;
        while (read < 4)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(read), ct).ConfigureAwait(false);
            if (n == 0) break;
            read += n;
        }
        return read >= 4 && Encoding.ASCII.GetString(buffer, 0, 4) is "CNXN" or "AUTH" or "STLS";
    }

    /// <summary>
    /// 작업이 제한 시간 안에 성공하면 true. 시간 초과·실패·취소는 false 이고, 남은 작업은 기다리지 않는다
    /// (호출한 쪽이 소켓 등을 닫아 끝내며, 그때 나는 예외는 여기서 받아 버린다).
    /// </summary>
    private static async Task<bool> WithinAsync(Task task, int timeoutMs, CancellationToken ct)
    {
        if (!task.IsCompleted)
        {
            using var timer = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var delay = Task.Delay(timeoutMs, timer.Token);
            await Task.WhenAny(task, delay).ConfigureAwait(false);
            timer.Cancel();
        }
        if (task.IsCompletedSuccessfully) return true;
        _ = task.ContinueWith(static t => _ = t.Exception, CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return false;
    }

    /// <summary>ADB 프로토콜의 CNXN 메시지 (헤더 24바이트 + 페이로드).</summary>
    private static byte[] BuildConnectPacket()
    {
        const uint command = 0x4E584E43; // "CNXN"
        var payload = Encoding.ASCII.GetBytes("host::features=shell_v2,cmd\0");
        uint checksum = 0;
        foreach (var b in payload) checksum += b;

        var packet = new byte[24 + payload.Length];
        void Put(int offset, uint value) => BitConverter.TryWriteBytes(packet.AsSpan(offset, 4), value);
        Put(0, command);
        Put(4, 0x01000001);            // 프로토콜 버전
        Put(8, 256 * 1024);            // 최대 페이로드
        Put(12, (uint)payload.Length);
        Put(16, checksum);
        Put(20, command ^ 0xFFFFFFFF);
        payload.CopyTo(packet, 24);
        return packet;
    }

    public static uint ToUInt(string ip) => TryIp(ip, out var v) ? v : 0;

    private static bool TryIp(string text, out uint value)
    {
        value = 0;
        var parts = text.Trim().Split('.');
        if (parts.Length != 4) return false;
        foreach (var part in parts)
        {
            if (!byte.TryParse(part, out var b)) return false;
            value = (value << 8) | b;
        }
        return true;
    }

    private static bool TryPort(string text, out int port)
        => int.TryParse(text.Trim(), out port) && port is >= 1 and <= 65535;

    private static IPAddress ToIp(uint v)
        => new(new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v });
}
