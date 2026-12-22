using System.Diagnostics;
using System.Text;

namespace AdbDeck.Services;

public sealed record ProcResult(int ExitCode, string StdOut, string StdErr)
{
    public bool Ok => ExitCode == 0;

    /// <summary>표준 출력과 오류를 합친 텍스트.</summary>
    public string Text
    {
        get
        {
            var o = StdOut.Trim();
            var e = StdErr.Trim();
            if (o.Length == 0) return e;
            return e.Length == 0 ? o : o + "\n" + e;
        }
    }
}

public static class ProcessRunner
{
    /// <summary>프로세스를 실행하고 출력을 모아서 돌려준다.</summary>
    public static async Task<ProcResult> RunAsync(string exe, IEnumerable<string> args, int timeoutMs = 15000, CancellationToken ct = default)
    {
        var psi = CreateStartInfo(exe);
        foreach (var a in args) psi.ArgumentList.Add(a);

        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(timeoutMs);
        try
        {
            int code = await RunCoreAsync(psi,
                line => { lock (stdout) stdout.AppendLine(line); },
                line => { lock (stderr) stderr.AppendLine(line); },
                timeout.Token);
            return new ProcResult(code, Snapshot(stdout), Snapshot(stderr));
        }
        catch (OperationCanceledException)
        {
            ct.ThrowIfCancellationRequested();
            return new ProcResult(-2, Snapshot(stdout), "응답 시간이 초과되었습니다.");
        }
        catch (Exception ex)
        {
            return new ProcResult(-1, "", ex.Message);
        }
    }

    /// <summary>인자 목록을 넘겨 실행하고, 출력 줄을 실시간으로 콜백한다 (셸 스크립트 실행용).</summary>
    public static async Task<int> RunStreamingAsync(string exe, IEnumerable<string> args, Action<string> onLine, CancellationToken ct)
    {
        var psi = CreateStartInfo(exe);
        foreach (var a in args) psi.ArgumentList.Add(a);
        try
        {
            return await RunCoreAsync(psi, onLine, onLine, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            onLine("실행 실패: " + ex.Message);
            return -1;
        }
    }

    /// <summary>명령줄 문자열을 그대로 넘겨 실행하고, 출력 줄을 실시간으로 콜백한다.</summary>
    public static async Task<int> RunStreamingAsync(string exe, string rawArguments, Action<string> onLine, CancellationToken ct)
    {
        var psi = CreateStartInfo(exe);
        psi.Arguments = rawArguments;
        try
        {
            return await RunCoreAsync(psi, onLine, onLine, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            onLine("실행 실패: " + ex.Message);
            return -1;
        }
    }

    private static ProcessStartInfo CreateStartInfo(string exe) => new(exe)
    {
        UseShellExecute = false,
        CreateNoWindow = true,
        RedirectStandardInput = true,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        StandardOutputEncoding = Encoding.UTF8,
        StandardErrorEncoding = Encoding.UTF8,
    };

    private static async Task<int> RunCoreAsync(ProcessStartInfo psi, Action<string> onOut, Action<string> onErr, CancellationToken ct)
    {
        using var process = new Process { StartInfo = psi };
        process.Start();
        // 입력을 기다리며 멈추지 않도록 표준 입력을 바로 닫는다 (예: 인자 없는 adb shell).
        try { process.StandardInput.Close(); } catch { }

        using var registration = ct.Register(() =>
        {
            try { process.Kill(entireProcessTree: true); } catch { }
        });

        var pumps = Task.WhenAll(
            PumpAsync(process.StandardOutput, onOut),
            PumpAsync(process.StandardError, onErr));

        await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        // adb 서버가 파이프 핸들을 물고 남아 있을 수 있어 무한정 기다리지 않는다.
        await Task.WhenAny(pumps, Task.Delay(1500, CancellationToken.None)).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return process.ExitCode;
    }

    private static async Task PumpAsync(StreamReader reader, Action<string> onLine)
    {
        try
        {
            string? line;
            while ((line = await reader.ReadLineAsync().ConfigureAwait(false)) != null)
                onLine(line);
        }
        catch
        {
            // 프로세스가 강제 종료되면 스트림이 닫히면서 예외가 날 수 있다.
        }
    }

    private static string Snapshot(StringBuilder sb)
    {
        lock (sb) return sb.ToString();
    }

    /// <summary>따옴표를 고려해 명령줄 문자열을 인자 목록으로 나눈다.</summary>
    public static List<string> SplitArguments(string text)
    {
        var result = new List<string>();
        var current = new StringBuilder();
        bool inQuotes = false, hasToken = false;
        foreach (char c in text)
        {
            if (c == '"')
            {
                inQuotes = !inQuotes;
                hasToken = true;
            }
            else if (char.IsWhiteSpace(c) && !inQuotes)
            {
                if (hasToken)
                {
                    result.Add(current.ToString());
                    current.Clear();
                    hasToken = false;
                }
            }
            else
            {
                current.Append(c);
                hasToken = true;
            }
        }
        if (hasToken) result.Add(current.ToString());
        return result;
    }
}
