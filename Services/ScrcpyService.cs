using System.Diagnostics;
using AdbDeck.Models;

namespace AdbDeck.Services;

/// <summary>장비별 scrcpy 프로세스를 띄우고 종료를 추적한다.</summary>
public sealed class ScrcpyService
{
    private readonly Dictionary<string, Process> _running = new();
    private readonly HashSet<Process> _stoppedByUser = new();
    private readonly SynchronizationContext _ui = SynchronizationContext.Current ?? new SynchronizationContext();

    public string? ScrcpyPath { get; set; }

    public bool IsAvailable => ScrcpyPath != null && File.Exists(ScrcpyPath);

    /// <summary>(serial, 오류 메시지 또는 null). UI 스레드에서 호출된다.</summary>
    public event Action<string, string?>? Exited;

    public bool IsRunning(string serial)
    {
        lock (_running) return _running.ContainsKey(serial);
    }

    public void Start(string serial, string title, AppSettings settings, string? adbPath)
    {
        if (!IsAvailable) throw new InvalidOperationException("scrcpy 를 찾을 수 없습니다. 설정에서 경로를 지정하세요.");
        if (IsRunning(serial)) return;

        var psi = new ProcessStartInfo(ScrcpyPath!)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(ScrcpyPath)!,
        };
        // scrcpy 가 자체 번들 adb 로 서버를 재시작해 다른 연결이 끊기지 않도록 같은 adb 를 쓰게 한다.
        if (adbPath != null) psi.Environment["ADB"] = adbPath;

        psi.ArgumentList.Add("--serial=" + serial);
        psi.ArgumentList.Add("--window-title=" + title);
        if (settings.ScrcpyMaxSize > 0) psi.ArgumentList.Add("--max-size=" + settings.ScrcpyMaxSize);
        if (settings.ScrcpyBitRate > 0) psi.ArgumentList.Add($"--video-bit-rate={settings.ScrcpyBitRate}M");
        if (settings.ScrcpyMaxFps > 0) psi.ArgumentList.Add("--max-fps=" + settings.ScrcpyMaxFps);
        if (settings.ScrcpyStayAwake) psi.ArgumentList.Add("--stay-awake");
        if (settings.ScrcpyTurnScreenOff) psi.ArgumentList.Add("--turn-screen-off");
        if (settings.ScrcpyAlwaysOnTop) psi.ArgumentList.Add("--always-on-top");
        if (settings.ScrcpyNoAudio) psi.ArgumentList.Add("--no-audio");
        if (settings.ScrcpyShowTouches) psi.ArgumentList.Add("--show-touches");
        foreach (var extra in ProcessRunner.SplitArguments(settings.ScrcpyExtraArgs))
            psi.ArgumentList.Add(extra);

        var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        var tail = new Queue<string>();
        void Collect(string? line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            lock (tail)
            {
                tail.Enqueue(line.Trim());
                while (tail.Count > 30) tail.Dequeue();
            }
        }
        process.OutputDataReceived += (_, e) => Collect(e.Data);
        process.ErrorDataReceived += (_, e) => Collect(e.Data);
        process.Exited += (_, _) =>
        {
            int code = -1;
            try { code = process.ExitCode; } catch { }

            bool stopped;
            lock (_running)
            {
                if (_running.TryGetValue(serial, out var current) && ReferenceEquals(current, process))
                    _running.Remove(serial);
                stopped = _stoppedByUser.Remove(process);
            }

            string? error = null;
            if (code != 0 && !stopped)
            {
                lock (tail)
                {
                    var errors = tail.Where(l => l.Contains("ERROR", StringComparison.OrdinalIgnoreCase)).ToList();
                    var lines = errors.Count > 0 ? errors : tail.ToList();
                    error = lines.Count > 0
                        ? string.Join("\n", lines.TakeLast(3))
                        : $"scrcpy 가 종료 코드 {code} 로 끝났습니다.";
                }
            }
            process.Dispose();
            _ui.Post(_ => Exited?.Invoke(serial, error), null);
        };

        lock (_running) _running[serial] = process;
        try
        {
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
        }
        catch
        {
            lock (_running) _running.Remove(serial);
            process.Dispose();
            throw;
        }
    }

    public void Stop(string serial)
    {
        Process? process;
        lock (_running)
        {
            if (!_running.TryGetValue(serial, out process)) return;
            _stoppedByUser.Add(process);
        }
        try { process.Kill(entireProcessTree: true); } catch { }
    }
}
