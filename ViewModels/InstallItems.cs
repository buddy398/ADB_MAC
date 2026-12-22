using Avalonia.Media;
using AdbDeck.Infrastructure;
using AdbDeck.Services;

namespace AdbDeck.ViewModels;

/// <summary>APK 설치 화면의 파일 한 줄.</summary>
public sealed class ApkFileItem
{
    public ApkFileItem(FileInfo file, ApkManifest? manifest)
    {
        FullPath = file.FullName;
        FileName = file.Name;
        Size = file.Length;
        Modified = file.LastWriteTime;
        Manifest = manifest;
    }

    public string FullPath { get; }
    public string FileName { get; }
    public long Size { get; }
    public DateTime Modified { get; }
    public ApkManifest? Manifest { get; }

    public string? Package => Manifest?.Package;

    /// <summary>패키지명 · 버전. 매니페스트를 못 읽으면 안내 문구.</summary>
    public string PackageText
    {
        get
        {
            if (Manifest == null) return "패키지 정보를 읽지 못했습니다";
            var version = Manifest.VersionName?.Trim();
            if (string.IsNullOrEmpty(version)) return Manifest.VersionCode is { } c ? $"{Manifest.Package} · ({c})" : Manifest.Package;
            return Manifest.VersionCode is { } code
                ? $"{Manifest.Package} · v{version} ({code})"
                : $"{Manifest.Package} · v{version}";
        }
    }

    public string FileText => $"{FormatSize(Size)} · {Modified:yyyy-MM-dd HH:mm}";

    /// <summary>설치 전후에 따로 하는 일이 있으면 그 요약 (예: 서비스 중지 → 대기 …).</summary>
    public string HooksText => InstallHooks.For(Package)?.Summary ?? "";

    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024 * 1024):0.0} GB",
        >= 1024L * 1024 => $"{bytes / (1024.0 * 1024):0.0} MB",
        >= 1024 => $"{bytes / 1024.0:0} KB",
        _ => $"{bytes} B",
    };
}

/// <summary>설치 진행 목록의 장비 한 줄.</summary>
public sealed class InstallTargetItem : ObservableObject
{
    private string _status = "대기";
    private IBrush _statusBrush = Palette.Muted;
    private bool _isDone;

    public InstallTargetItem(DeviceItem device)
    {
        Serial = device.Serial;
        Name = device.DisplayName;
    }

    public string Serial { get; }
    public string Name { get; }

    public string Status { get => _status; private set => Set(ref _status, value); }
    public IBrush StatusBrush { get => _statusBrush; private set => Set(ref _statusBrush, value); }
    public bool IsDone { get => _isDone; private set => Set(ref _isDone, value); }

    public void Step(string text)
    {
        Status = text;
        StatusBrush = Palette.Info;
    }

    public void Succeed(string text = "완료")
    {
        Status = text;
        StatusBrush = Palette.Ok;
        IsDone = true;
    }

    public void Fail(string text)
    {
        Status = text;
        StatusBrush = Palette.Error;
        IsDone = true;
    }
}

/// <summary>설치 전후 단계 하나: adb 인자(장비 지정 제외) 또는 대기 시간.</summary>
public sealed record InstallStep(string Label, string[]? Args = null, int WaitSeconds = 0, bool IsLaunch = false);

/// <summary>
/// 특정 앱을 설치할 때 앞뒤로 더 하는 일. 패키지명은 APK 안에서 읽은 값으로 고른다.
/// 앞 단계는 실패해도 설치를 계속한다 (처음 설치하는 장비는 멈출 서비스가 없다).
/// </summary>
public sealed record InstallHooks(string Summary, InstallStep[] Before, InstallStep[] After)
{
    public static InstallHooks? For(string? package)
    {
#if !DISTRIBUTION   // 사내 앱 전용 절차는 배포판에 넣지 않는다.
        if (package == "com.bitkit.agent") return BitkitAgent;
#endif
        return null;
    }

#if !DISTRIBUTION
    private static readonly InstallHooks BitkitAgent = new(
        "agent 설치 절차: 서비스 중지 → 6초 대기 → 설치 → 기본 홈 지정 → 실행",
        new[]
        {
            new InstallStep("서비스 중지", new[] { "shell", "am stopservice com.bitkit.agent/.service.AgentService" }),
            new InstallStep("서비스 종료 대기", WaitSeconds: 6),
        },
        new[]
        {
            new InstallStep("기본 홈 지정", new[] { "shell", "cmd role add-role-holder --user 0 android.app.role.HOME com.bitkit.agent" }),
            new InstallStep("앱 실행", new[] { "shell", "am start -n com.bitkit.agent/.MainActivity" }, IsLaunch: true),
        });
#endif
}
