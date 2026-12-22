using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;

namespace AdbDeck.Services;

/// <summary>
/// 같은 데이터 폴더로 앱이 두 번 뜨지 않게 한다 (두 개가 뜨면 같은 data.json 을 서로 덮어쓴다).
/// 두 번째 실행은 먼저 뜬 쪽에 신호만 보내고 끝나며, 먼저 뜬 쪽은 창을 앞으로 가져온다.
/// Windows 와 macOS 에서 같은 방식(이름 있는 뮤텍스 + 파이프)으로 동작한다.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private readonly string _name;
    private readonly Mutex? _mutex;
    private readonly CancellationTokenSource _stop = new();

    public SingleInstance()
    {
        // 잠금 이름은 데이터 폴더마다 다르다. 데이터 폴더를 따로 지정한 테스트 실행은 함께 뜰 수 있다.
        var folder = Path.GetFullPath(DataStore.ResolveFolder()).TrimEnd('\\', '/').ToLowerInvariant();
        _name = "AdbDeck-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(folder)), 0, 8);

        try
        {
            _mutex = new Mutex(initiallyOwned: true, _name, out bool isFirst);
            IsFirst = isFirst;
        }
        catch
        {
            // 잠금을 만들 수 없는 환경이면 중복 실행 방지 없이 그냥 실행한다.
            IsFirst = true;
        }
    }

    public bool IsFirst { get; }

    /// <summary>다른 실행이 신호를 보냈을 때. 백그라운드 스레드에서 발생한다.</summary>
    public event Action? ActivationRequested;

    /// <summary>먼저 뜬 쪽: 다음 실행이 보내는 신호를 기다린다.</summary>
    public void Listen()
    {
        _ = Task.Run(async () =>
        {
            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    using var server = new NamedPipeServerStream(_name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                    await server.WaitForConnectionAsync(_stop.Token);
                    ActivationRequested?.Invoke();
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch
                {
                    // 파이프를 열 수 없으면 창을 앞으로 가져오는 것만 포기한다.
                    try { await Task.Delay(2000, _stop.Token); } catch { return; }
                }
            }
        });
    }

    /// <summary>두 번째 실행: 먼저 뜬 쪽에 "창을 앞으로" 신호를 보낸다.</summary>
    public void SignalFirst()
    {
        try
        {
            using var client = new NamedPipeClientStream(".", _name, PipeDirection.Out);
            client.Connect(1500);
            client.WriteByte(1);
        }
        catch
        {
            // 신호를 못 보내도 중복 실행만 막으면 된다.
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        if (IsFirst)
        {
            try { _mutex?.ReleaseMutex(); } catch { }
        }
        _mutex?.Dispose();
    }
}
