using Avalonia.Media;
using AdbDeck.Infrastructure;

namespace AdbDeck.ViewModels;

public enum ScanSource
{
    /// <summary>포트가 열려 있고 ADB 응답까지 확인됨.</summary>
    Adb,
    /// <summary>포트는 열려 있지만 ADB 응답은 확인하지 못함.</summary>
    OpenPort,
    Mdns,
    MdnsPairing,
    /// <summary>ping 에는 응답하지만 ADB 포트가 닫혀 있음.</summary>
    Alive,
}

/// <summary>입력 예시 한 개: 입력 칸에 들어갈 글자와 그 뜻.</summary>
public sealed record ScanExample(string Text, string Description);

/// <summary>스캔으로 찾은 장비 카드.</summary>
public sealed class ScanResultItem : ObservableObject
{
    private bool _isRegistered;
    private bool _isBusy;

    /// <param name="port">ADB 포트. 포트가 닫힌 장비(Alive)는 0.</param>
    public ScanResultItem(string ip, int port, ScanSource source, string name = "")
    {
        Ip = ip;
        Port = port;
        Source = source;
        Name = name;
    }

    public string Ip { get; }
    public int Port { get; }
    public ScanSource Source { get; }

    /// <summary>mDNS 서비스 이름 또는 안내 문구.</summary>
    public string Name { get; }

    public string Address => Port > 0 ? $"{Ip}:{Port}" : Ip;

    public string SourceText => Source switch
    {
        ScanSource.Adb => "ADB 확인됨",
        ScanSource.Mdns => "mDNS",
        ScanSource.MdnsPairing => "mDNS 페어링 대기",
        ScanSource.Alive => "응답 있음 · ADB 포트 닫힘",
        _ => "포트 열림",
    };

    public IBrush SourceBrush => Source switch
    {
        ScanSource.Adb => Palette.Ok,
        ScanSource.Mdns => Palette.Info,
        ScanSource.MdnsPairing => Palette.Warn,
        ScanSource.Alive => Palette.Warn,
        _ => Palette.Muted,
    };

    public IBrush SourceBackBrush => Source switch
    {
        ScanSource.Adb => Palette.OkBack,
        ScanSource.Mdns => Palette.InfoBack,
        ScanSource.MdnsPairing => Palette.WarnBack,
        ScanSource.Alive => Palette.WarnBack,
        _ => Palette.MutedBack,
    };

    /// <summary>페어링 포트와 포트가 닫힌 장비는 adb connect 대상이 아니다.</summary>
    public bool CanConnect => Source is not (ScanSource.MdnsPairing or ScanSource.Alive);

    /// <summary>연결·추가 버튼을 보여 줄지.</summary>
    public bool ShowActions => Source != ScanSource.Alive;

    /// <summary>이미 장비 목록에 들어 있는지.</summary>
    public bool IsRegistered
    {
        get => _isRegistered;
        set { if (Set(ref _isRegistered, value)) OnPropertyChanged(nameof(CanAdd)); }
    }

    public bool IsBusy
    {
        get => _isBusy;
        set { if (Set(ref _isBusy, value)) OnPropertyChanged(nameof(IsIdle)); }
    }

    public bool IsIdle => !IsBusy;
    public bool CanAdd => CanConnect && !IsRegistered;
}
