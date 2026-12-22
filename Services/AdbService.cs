using System.Text.RegularExpressions;
using AdbDeck.Models;

namespace AdbDeck.Services;

public sealed class AdbService
{
    public string? AdbPath { get; set; }

    public bool IsAvailable => AdbPath != null && File.Exists(AdbPath);

    public Task<ProcResult> RunAsync(IEnumerable<string> args, int timeoutMs = 15000, CancellationToken ct = default)
        => IsAvailable
            ? ProcessRunner.RunAsync(AdbPath!, args, timeoutMs, ct)
            : Task.FromResult(new ProcResult(-1, "", "adb 를 찾을 수 없습니다."));

    /// <summary>사용자가 입력한 명령줄을 그대로 adb 에 넘기고 출력을 실시간으로 받는다.</summary>
    public Task<int> RunStreamingAsync(string rawArguments, Action<string> onLine, CancellationToken ct)
        => ProcessRunner.RunStreamingAsync(AdbPath!, rawArguments, onLine, ct);

    public async Task<string?> GetVersionAsync()
    {
        var r = await RunAsync(new[] { "version" }, 8000);
        var m = Regex.Match(r.StdOut, @"^Version\s+(\S+)", RegexOptions.Multiline);
        if (m.Success) return m.Groups[1].Value;
        m = Regex.Match(r.StdOut, @"version\s+(\S+)", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value : null;
    }

    /// <summary>adb devices -l 결과. 실행에 실패하면 null.</summary>
    public async Task<List<AdbDeviceInfo>?> GetDevicesAsync()
    {
        var r = await RunAsync(new[] { "devices", "-l" }, 15000);
        if (!r.Ok && !r.StdOut.Contains("List of devices")) return null;

        var list = new List<AdbDeviceInfo>();
        bool started = false;
        foreach (var raw in r.StdOut.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("List of devices")) { started = true; continue; }
            if (!started || line.Length == 0 || line.StartsWith('*')) continue;

            var m = Regex.Match(line, @"^(\S+)\s+(\S+)(.*)$");
            if (!m.Success) continue;
            var model = Regex.Match(m.Groups[3].Value, @"\bmodel:(\S+)");
            list.Add(new AdbDeviceInfo(
                m.Groups[1].Value,
                m.Groups[2].Value,
                model.Success ? model.Groups[1].Value.Replace('_', ' ') : null));
        }
        return list;
    }

    public async Task<(bool Ok, string Message)> ConnectAsync(string address, CancellationToken ct = default)
    {
        var r = await RunAsync(new[] { "connect", address }, 20000, ct);
        var text = r.Text;
        bool ok = text.Contains("connected to", StringComparison.OrdinalIgnoreCase)
                  && !text.Contains("failed", StringComparison.OrdinalIgnoreCase)
                  && !text.Contains("cannot", StringComparison.OrdinalIgnoreCase);
        return (ok, text.Length == 0 ? "응답이 없습니다." : text);
    }

    public async Task<string> DisconnectAsync(string serial)
        => (await RunAsync(new[] { "disconnect", serial }, 10000)).Text;

    public async Task<(bool Ok, string Message)> PairAsync(string address, string code)
    {
        var r = await RunAsync(new[] { "pair", address, code }, 20000);
        var text = r.Text;
        return (text.Contains("Successfully paired", StringComparison.OrdinalIgnoreCase),
                text.Length == 0 ? "응답이 없습니다." : text);
    }

    public async Task<DeviceDetails?> GetDetailsAsync(string serial)
    {
        const string script =
            "echo mf=$(getprop ro.product.manufacturer); " +
            "echo model=$(getprop ro.product.model); " +
            "echo rel=$(getprop ro.build.version.release); " +
            "echo sdk=$(getprop ro.build.version.sdk); " +
            "echo bat=$(dumpsys battery 2>/dev/null | grep -m 1 level); " +
            "echo ip=$(ip -f inet addr show 2>/dev/null | grep inet)";
        var r = await RunAsync(new[] { "-s", serial, "shell", script }, 10000);
        if (!r.Ok) return null;

        var map = new Dictionary<string, string>();
        foreach (var raw in r.StdOut.Split('\n'))
        {
            var line = raw.Trim();
            int eq = line.IndexOf('=');
            if (eq > 0) map[line[..eq]] = line[(eq + 1)..].Trim();
        }
        if (map.Count == 0) return null;

        int? battery = null;
        var bm = Regex.Match(map.GetValueOrDefault("bat", ""), @"(\d+)");
        if (bm.Success && int.TryParse(bm.Groups[1].Value, out var level)) battery = level;

        return new DeviceDetails(
            map.GetValueOrDefault("mf", ""),
            map.GetValueOrDefault("model", ""),
            map.GetValueOrDefault("rel", ""),
            map.GetValueOrDefault("sdk", ""),
            battery,
            FirstLanAddress(map.GetValueOrDefault("ip", "")));
    }

    /// <summary>USB 장비를 TCP/IP 대기 모드로 바꾼다.</summary>
    public async Task<(bool Ok, string Message)> EnableTcpIpAsync(string serial, int port)
    {
        var r = await RunAsync(new[] { "-s", serial, "tcpip", port.ToString() }, 15000);
        var text = r.Text;
        return (r.Ok && !text.Contains("error", StringComparison.OrdinalIgnoreCase), text);
    }

    /// <summary>adb mdns services 결과에서 (이름, 서비스 유형, 주소)를 뽑는다.</summary>
    public async Task<(List<(string Name, string Service, string Ip, int Port)> Items, string Raw)> GetMdnsServicesAsync()
    {
        var r = await RunAsync(new[] { "mdns", "services" }, 15000);
        var items = new List<(string, string, string, int)>();
        foreach (Match m in Regex.Matches(r.StdOut, @"^(\S+)\s+(_adb\S*)\s+(\d{1,3}(?:\.\d{1,3}){3}):(\d+)", RegexOptions.Multiline))
            items.Add((m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value, int.Parse(m.Groups[4].Value)));
        return (items, r.Text);
    }

    private static string? FirstLanAddress(string text)
    {
        foreach (Match m in Regex.Matches(text, @"inet\s+(\d{1,3}(?:\.\d{1,3}){3})"))
        {
            var ip = m.Groups[1].Value;
            if (!ip.StartsWith("127.")) return ip;
        }
        return null;
    }
}
